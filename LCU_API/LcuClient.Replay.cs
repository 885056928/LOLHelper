using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace LCU_API;

public sealed partial class LcuClient
{
    /// <summary>仅响应用户选中的场次。下载请求成功只说明客户端已接收，必须等到本局允许观看。</summary>
    public async Task WatchReplayAsync(MatchRecord match, PlayerProfile owner, Action<string> status, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(match.GameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.Puuid);
        status("正在检查录像和客户端版本…");
        var version = match.GameVersion;
        if (string.IsNullOrWhiteSpace(version))
        {
            // 旧版战绩未保存补丁号，按原对局编号补读，不能用当前版本代替。
            var game = await ReadAsync($"/lol-match-history/v1/games/{match.GameId}", "读取录像版本", token);
            if (LcuJson.Number(game!.Value, "gameId") != match.GameId)
            {
                throw new InvalidDataException("录像版本与所选场次不符。");
            }
            version = LcuJson.Text(game.Value, "gameVersion");
        }
        await CheckReplayAsync(owner, version, token);
        var state = await ReadReplayStateAsync(match.GameId, token);
        if (state != "watch")
        {
            if (state is not ("checking" or "downloading"))
            {
                await SendReplayActionAsync(match.GameId, "download", token);
            }
            status("等待客户端下载录像，最长 60 秒。切换场次或取消可停止等待。");
            await WaitForReplayAsync(match.GameId, token);
        }

        // 等待期间可能切换账号、进入对局或在客户端打开了其他录像。
        await CheckReplayAsync(owner, version, token);
        status("正在启动回放…");
        await SendReplayActionAsync(match.GameId, "watch", token);
    }

    /// <summary>诊断只读配置及指定场次的元数据，不触发下载或播放。</summary>
    public async Task<string> ProbeReplayAsync(long gameId, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(gameId);
        var config = (await ReadAsync("/lol-replays/v1/configuration", "读取回放配置", token))!.Value;
        if (LcuJson.Get(config, "isReplaysEnabled").ValueKind != JsonValueKind.True)
        {
            return "Disabled";
        }
        try
        {
            return await ReadReplayStateAsync(gameId, token) switch
            {
                "" => "NoMetadata",
                "watch" => "Ready",
                "checking" or "downloading" => "Pending",
                _ => "Other"
            };
        }
        catch (InvalidOperationException)
        {
            return "Unavailable";
        }
    }

    private async Task CheckReplayAsync(PlayerProfile owner, string version, CancellationToken token)
    {
        var config = (await ReadAsync("/lol-replays/v1/configuration", "读取回放配置", token))!.Value;
        if (LcuJson.Get(config, "isReplaysEnabled").ValueKind != JsonValueKind.True)
        {
            throw new InvalidOperationException("当前客户端未启用回放。");
        }
        if (LcuJson.Get(config, "isPlayingReplay").ValueKind == JsonValueKind.True)
        {
            throw new InvalidOperationException("请先退出正在观看的回放。");
        }
        if (LcuJson.Get(config, "isPlayingGame").ValueKind == JsonValueKind.True ||
            await GetPhaseAsync(token) is not ("None" or "Lobby" or "EndOfGame"))
        {
            throw new InvalidOperationException("请在结束对局并退出匹配后观看回放。");
        }
        // 同一补丁的热更新可能改变构建号，只比较前两段。缺少版本时保留客户端自身的判断。
        var game = ReplayPatch(version);
        var client = ReplayPatch(LcuJson.Text(config, "gameVersion"));
        if (game is not null && client is not null && game != client)
        {
            throw new InvalidOperationException($"本局版本 {game} 与客户端 {client} 不兼容。");
        }
        if ((await GetCurrentProfileAsync(token)).Puuid != owner.Puuid)
        {
            throw new InvalidOperationException("账号已切换，已停止回放请求。");
        }
    }

    private static Version? ReplayPatch(string value)
    {
        var parts = value.Split('.', '+');
        return parts.Length >= 2 && Version.TryParse($"{parts[0]}.{parts[1]}", out var patch) ? patch : null;
    }

    private async Task<string> ReadReplayStateAsync(long id, CancellationToken token)
    {
        try
        {
            var metadata = (await ReadAsync($"/lol-replays/v1/metadata/{id}", "查询录像状态", token))!.Value;
            if (LcuJson.Number(metadata, "gameId") != id)
            {
                throw new InvalidDataException("客户端返回了其他场次的录像状态。");
            }
            var state = LcuJson.Text(metadata, "state");
            if (state is "incompatible" or "lost" or "expired")
            {
                throw new InvalidOperationException("该场录像已过期、丢失或版本不兼容。");
            }
            return state;
        }
        catch (LcuApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // 首次请求下载前通常没有本地元数据。
            return "";
        }
    }

    private async Task WaitForReplayAsync(long id, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        try
        {
            while (true)
            {
                try
                {
                    // checking 状态的 downloadProgress 可能不是百分比，只认明确的就绪信号。
                    var state = await ReadReplayStateAsync(id, timeout.Token);
                    if (state == "watch")
                    {
                        return;
                    }
                }
                catch (LcuApiException ex) when ((int)ex.StatusCode >= 500)
                {
                    System.Diagnostics.Debug.WriteLine("客户端暂时无法查询录像状态：" + ex.StatusCode);
                }
                await Task.Delay(TimeSpan.FromSeconds(1), timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new TimeoutException("等待录像超时，该场录像可能已过期或暂不可用。");
        }
    }

    private async Task SendReplayActionAsync(long id, string action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var response = await _client.PostAsJsonAsync($"/lol-replays/v1/rofls/{id}/{action}", new { componentType = "string" }, token);
        if (response.StatusCode != HttpStatusCode.NoContent)
        {
            throw new LcuApiException(response.StatusCode, action == "watch" ? "请求观看回放" : "请求下载录像");
        }
    }
}

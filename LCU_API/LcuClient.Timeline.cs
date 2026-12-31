using System.Net.Http.Headers;
using System.Text.Json;

namespace LCU_API;

public sealed partial class LcuClient
{
    /// <summary>仅在打开复盘时读取本人当前账号可访问的战绩。详细服务不可用则使用本机时间线。</summary>
    public async Task<MatchTimeline> GetTimelineAsync(PlayerProfile owner, MatchRecord match, IReadOnlyList<MatchPlayer> players, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(match.GameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.Puuid);
        if ((await GetCurrentProfileAsync(token)).Puuid != owner.Puuid)
        {
            throw new InvalidOperationException("账号已切换，请重新打开复盘。");
        }

        var platform = match.PlatformId;
        try
        {
            if (string.IsNullOrEmpty(platform))
            {
                // 旧版历史没有保存区服。只从同一局的详情补读，不根据玩家名称推断大区。
                var detail = await ReadAsync($"/lol-match-history/v1/games/{match.GameId}", "读取对局区服", token);
                if (LcuJson.Number(detail!.Value, "gameId") == match.GameId)
                {
                    platform = LcuJson.Text(detail.Value, "platformId").ToUpperInvariant();
                }
            }
            // 登录凭据只能用于已知官方战绩服务，禁止把响应或本地缓存中的任意字符串用作主机。
            var host = platform switch
            {
                "HN1" or "HN10" or "BGP2" => platform.ToLowerInvariant() + "-k8s-sgp.lol.qq.com",
                "NJ100" or "GZ100" or "CQ100" or "TJ100" or "TJ101" => platform.ToLowerInvariant() + "-sgp.lol.qq.com",
                _ => null
            };
            if (host is not null)
            {
                var auth = await ReadAsync("/entitlements/v1/token", "读取战绩服务授权", token);
                var subject = LcuJson.Text(auth!.Value, "subject");
                if (subject.Length > 0 && subject != owner.Puuid)
                {
                    throw new InvalidOperationException("战绩服务账号已切换，请重新打开复盘。");
                }
                var access = LcuJson.Text(auth.Value, "accessToken");
                if (!string.IsNullOrWhiteSpace(access))
                {
                    var url = $"https://{host}:21019/match-history-query/v1/products/lol/{platform}_{match.GameId}/";
                    var details = await ReadTimelinePartAsync(url + "DETAILS", access, token);
                    var summary = default(JsonElement);
                    if (match.QueueId is 400 or 420 or 430 or 440 or 480 or 490 or 700)
                    {
                        try
                        {
                            summary = await ReadTimelinePartAsync(url + "SUMMARY", access, token);
                        }
                        catch (Exception ex) when (CanFallBack(ex, token))
                        {
                            System.Diagnostics.Debug.WriteLine("分路摘要暂不可用：" + ex.GetType().Name);
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    return MatchTimeline.Parse(details, match.GameId, platform, players, true, summary);
                }
            }
        }
        catch (Exception ex) when (CanFallBack(ex, token))
        {
            System.Diagnostics.Debug.WriteLine("详细时间线暂不可用：" + ex.GetType().Name);
        }

        token.ThrowIfCancellationRequested();
        var local = await ReadAsync($"/lol-match-history/v1/game-timelines/{match.GameId}", "读取客户端时间线", token);
        return MatchTimeline.Parse(local!.Value, match.GameId, platform, players, false);
    }

    private static bool CanFallBack(Exception exception, CancellationToken token)
    {
        return !token.IsCancellationRequested && exception is HttpRequestException or OperationCanceledException
            or JsonException or InvalidDataException or LcuApiException;
    }

    private async Task<JsonElement> ReadTimelinePartAsync(string url, string access, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await _resourceClient.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return document.RootElement.Clone();
    }
}

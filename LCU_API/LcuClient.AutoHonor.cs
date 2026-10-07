using System.Net.Http.Json;
using System.Text.Json;

namespace LCU_API;

public sealed partial class LcuClient
{
    private const string HonorBallotPath = "/lol-honor-v2/v1/ballot";
    private static readonly TimeSpan HonorWaitLimit = TimeSpan.FromSeconds(30);

    /// <summary>结算后优先点赞组队好友，再随机选择其他真实队友，最后提交票单。</summary>
    /// <remarks>沿用串行监控；每次写入前复核身份、阶段与本局票单，未知结果不重发。</remarks>
    public async Task<AutoHonorResult> CheckAndHonorAsync(Func<bool> isEnabled, string phase, string puuid, CancellationToken token = default)
    {
        var state = _autoHonor;
        state.BindAccount(puuid);
        if (phase is not ("PreEndOfGame" or "EndOfGame"))
        {
            state.WaitingSince = null;
            return new("", true);
        }
        if (!isEnabled()) return new("", true);
        if (string.IsNullOrWhiteSpace(puuid)) return new("自动点赞：等待账号信息。", false);

        // 游戏阶段与票单可能晚于结算事件到达；按真实轮询等待，最多占用三十秒，不阻塞下一局。
        state.WaitingSince ??= state.Clock.GetTimestamp();
        bool Expired() => state.Clock.GetElapsedTime(state.WaitingSince!.Value) >= HonorWaitLimit;
        AutoHonorResult TimedOut() => new("自动点赞等待超时，本局停止自动处理，请在客户端确认。", true);
        JsonElement? session;
        try { session = await ReadAsync("/lol-gameflow/v1/session", "读取点赞对局", token, allowMissing: true); }
        catch (Exception ex) when ((ex is not OperationCanceledException || !token.IsCancellationRequested) && Expired()) { return TimedOut(); }
        var gameId = session is null ? 0 : LcuJson.Number(LcuJson.Get(session.Value, "gameData"), "gameId");
        if (gameId <= 0) return Expired() ? TimedOut() : new("自动点赞：等待本局信息。", false);
        if (state.GameId != gameId)
        {
            var waitingSince = state.GameId == 0 ? state.WaitingSince : state.Clock.GetTimestamp();
            state.ObserveGame(gameId);
            state.WaitingSince = waitingSince;
        }
        if (state.Completed) return new("本局自动点赞已提交。", true);
        if (Expired()) return TimedOut();
        // 单请求超时不能代替整段流程截止时间，避免多个串行读取累计超时后仍继续写入。
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(HonorWaitLimit - state.Clock.GetElapsedTime(state.WaitingSince!.Value));
        token = deadline.Token;

        var ballot = await ReadAsync(HonorBallotPath, "读取点赞票单", token, allowMissing: true);
        if (ballot is null || LcuJson.Number(ballot.Value, "gameId") == 0)
            return state.Attempted.Count > 0 || state.SubmitAttempted
                ? new("本局点赞环节已结束。", true) : new("自动点赞：等待客户端票单。", false);
        if (LcuJson.Number(ballot.Value, "gameId") != gameId) return new("自动点赞：等待本局票单更新。", false);
        if (!ValidHonorBallot(ballot.Value)) return new("自动点赞：客户端票单格式不支持，请在客户端处理。", false);
        if (state.Failed) return new("自动点赞结果未确认，本局不重复提交，请在客户端确认。", false);

        // 结算房间包含组队成员在结算、离开和准备状态下的名单，优先级仅取与可点赞队友的交集。
        var party = await ReadAsync("/lol-lobby/v2/party/eog-status", "读取结算组队成员", token, allowMissing: true);
        if (party is null || new[] { "eogPlayers", "leftPlayers", "readyPlayers" }.Any(key => LcuJson.Get(party.Value, key).ValueKind != JsonValueKind.Array))
            return new("自动点赞：等待结算组队名单。", false);
        var friends = new[] { "eogPlayers", "leftPlayers", "readyPlayers" }
            .SelectMany(key => LcuJson.Array(party.Value, key))
            .Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet();
        var ordered = HonorCandidates(ballot.Value, puuid).OrderBy(_ => Random.Shared.Next())
            .OrderByDescending(x => friends.Contains(x)).ToArray();
        foreach (var target in ordered)
        {
            if (state.Attempted.Contains(target)) continue;
            var latest = await ReadAsync(HonorBallotPath, "复核点赞票单", token, allowMissing: true);
            if (latest is null || LcuJson.Number(latest.Value, "gameId") != gameId || !ValidHonorBallot(latest.Value)) return new("点赞票单已改变，等待客户端更新。", false);
            var honored = HonoredPlayers(latest.Value);
            if (honored.Contains(target)) continue;
            if (!HasHonorQuota(latest.Value, honored.Union(state.Attempted).Count())) break;
            if (!HonorCandidates(latest.Value, puuid).Contains(target)) continue;
            if (!await VerifyHonorContextAsync(isEnabled, gameId, puuid, token)) return new("", false);
            if (Expired()) return TimedOut();
            token.ThrowIfCancellationRequested();
            // 先记尝试再写入：超时、取消和断连均不能证明服务端没有收到请求。
            state.Attempted.Add(target);
            state.Failed = true;
            using var response = await _client.PostAsJsonAsync("/lol-honor/v1/honor", new { honorType = "HEART", recipientPuuid = target }, token);
            if (!response.IsSuccessStatusCode) throw new LcuApiException(response.StatusCode, "自动点赞队友");
            state.Failed = false;
        }

        var finalBallot = await ReadAsync(HonorBallotPath, "复核提交点赞票单", token, allowMissing: true);
        if (finalBallot is null || LcuJson.Number(finalBallot.Value, "gameId") != gameId || !ValidHonorBallot(finalBallot.Value)) return new("点赞票单已改变，等待客户端更新。", false);
        var knownHonors = HonoredPlayers(finalBallot.Value).Union(state.Attempted).ToHashSet();
        if (HasHonorQuota(finalBallot.Value, knownHonors.Count) && HonorCandidates(finalBallot.Value, puuid).Any(x => !knownHonors.Contains(x)))
            return new("自动点赞：队友名单已更新，等待复核。", false);
        if (knownHonors.Count == 0) return new("本局没有可点赞队友或可用名额。", true);
        if (!await VerifyHonorContextAsync(isEnabled, gameId, puuid, token)) return new("", false);
        if (Expired()) return TimedOut();
        token.ThrowIfCancellationRequested();
        state.SubmitAttempted = state.Failed = true;
        // 新版 honor 仅选择对象，ballot 才提交整张票单；成功后才允许自动返回房间。
        using var submitted = await _client.PostAsync("/lol-honor/v1/ballot", null, token);
        if (!submitted.IsSuccessStatusCode) throw new LcuApiException(submitted.StatusCode, "提交自动点赞票单");
        state.Failed = false;
        state.Completed = true;
        return new("本局自动点赞已提交。", true);
    }

    private static string[] HonorCandidates(JsonElement ballot, string self)
        => LcuJson.Array(ballot, "eligibleAllies")
            .Where(x => LcuJson.Get(x, "botPlayer").ValueKind == JsonValueKind.False)
            .Select(x => LcuJson.Text(x, "puuid"))
            .Where(x => !string.IsNullOrWhiteSpace(x) && x != self).Distinct().ToArray();

    private static HashSet<string> HonoredPlayers(JsonElement ballot)
        => LcuJson.Array(ballot, "honoredPlayers").Select(x => LcuJson.Text(x, "recipientPuuid"))
            .Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet();

    private static bool ValidHonorBallot(JsonElement ballot)
        => LcuJson.Get(ballot, "eligibleAllies").ValueKind == JsonValueKind.Array &&
           LcuJson.Get(ballot, "honoredPlayers").ValueKind == JsonValueKind.Array &&
           LcuJson.Get(LcuJson.Get(ballot, "votePool"), "votes").ValueKind == JsonValueKind.Number &&
           LcuJson.Get(LcuJson.Get(ballot, "votePool"), "votes").TryGetInt32(out var votes) && votes >= 0;

    private static bool HasHonorQuota(JsonElement ballot, int used)
        => LcuJson.Number(LcuJson.Get(ballot, "votePool"), "votes") > used;

    private async Task<bool> VerifyHonorContextAsync(Func<bool> isEnabled, long gameId, string puuid, CancellationToken token)
    {
        var profile = await GetCurrentProfileAsync(token);
        var session = await ReadAsync("/lol-gameflow/v1/session", "复核点赞对局", token, allowMissing: true);
        var phase = await GetPhaseAsync(token);
        return profile.Puuid == puuid && session is not null && LcuJson.Number(LcuJson.Get(session.Value, "gameData"), "gameId") == gameId &&
            phase is "PreEndOfGame" or "EndOfGame" && isEnabled();
    }
}

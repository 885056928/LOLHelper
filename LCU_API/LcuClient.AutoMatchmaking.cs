using System.Net;
using System.Text.Json;

namespace LCU_API;

public sealed partial class LcuClient
{
    private static readonly TimeSpan NextMatchDelay = TimeSpan.FromSeconds(10);

    /// <summary>结算结束返回房间，房间内等待十秒并复核权限和就绪条件后开始匹配。</summary>
    /// <remarks>沿用宿主串行监控，不创建后台任务；写入前再次检查开关，未知结果不盲目重发。</remarks>
    public async Task<string> CheckAndStartNextAsync(Func<bool> isEnabled, string phase, string puuid, CancellationToken token = default)
    {
        var state = _autoMatchmaking;
        state.BindAccount(puuid);
        state.ObservePhase(phase);
        if (!isEnabled()) { state.CancelCountdown(); return ""; }
        if (string.IsNullOrWhiteSpace(puuid)) return "自动开始：等待账号信息。";
        if (phase == "EndOfGame")
        {
            if (state.ReturnAttempted) return state.Result;
            var profile = await ReadAsync("/lol-summoner/v1/current-summoner", "复核返回房间的账号", token);
            if (LcuJson.Text(profile!.Value, "puuid") != puuid || await GetPhaseAsync(token) != "EndOfGame" || !isEnabled()) return "";
            token.ThrowIfCancellationRequested();
            state.ReturnAttempted = true;
            state.ReturnUncertain = true;
            state.Result = "自动返回房间结果未确认，请在客户端查看；本次不重复提交。";
            using var response = await _client.PostAsync("/lol-lobby/v2/play-again", null, token);
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode is >= 400 and < 500 && response.StatusCode != HttpStatusCode.RequestTimeout)
                    state.ReturnUncertain = false;
                throw new LcuApiException(response.StatusCode, "自动返回房间");
            }
            state.ReturnUncertain = false;
            return state.Result = "已请求返回房间，进入房间后等待10秒开始匹配。";
        }
        if (phase != "Lobby") return phase switch
        {
            "WaitingForStats" or "PreEndOfGame" => "自动开始：等待结算完成。",
            "Matchmaking" => "自动开始：正在匹配。",
            "InProgress" or "GameStart" or "Reconnect" => "自动开始：等待本局结束。",
            "None" => "自动开始：等待进入房间。",
            _ => ""
        };

        var lobby = await ReadAsync("/lol-lobby/v2/lobby", "读取房间开局条件", token, allowMissing: true);
        if (lobby is null) { state.CancelCountdown(); return "自动开始：等待房间数据。"; }
        var room = RoomKey(lobby.Value);
        if (string.IsNullOrEmpty(room)) { state.CancelCountdown(); return "自动开始：房间信息不完整，等待客户端更新。"; }
        state.ObserveRoom(room);
        var remaining = NextMatchDelay - state.Clock.GetElapsedTime(state.LobbySince!.Value);
        if (remaining > TimeSpan.Zero) return $"自动开始：{Math.Ceiling(remaining.TotalSeconds):0}秒后检查匹配条件。";
        var blocked = LobbyBlockReason(lobby.Value, puuid);
        if (blocked.Length > 0)
        {
            state.ObservedBlocked = true;
            return blocked;
        }
        var search = await ReadAsync("/lol-lobby/v2/lobby/matchmaking/search-state", "读取匹配状态", token, allowMissing: true);
        var searchBlock = SearchBlockReason(search);
        if (searchBlock.Length > 0)
        {
            if (search is not null && LcuJson.Text(search.Value, "searchState") is not ("Searching" or "Found"))
                state.ObservedBlocked = true;
            return searchBlock;
        }
        if (state.SearchAttempted)
        {
            // 明确的 4xx 拒绝只有在观察到不可开局→恢复就绪后才重试，超时/5xx 不按此规则重发。
            if (!state.SearchRejected || !state.ObservedBlocked) return state.Result;
            state.SearchAttempted = state.SearchRejected = state.ObservedBlocked = false;
        }
        // 房主、队员和阶段可能在读取时改变；发送前重读实际房间，不能依赖倒计时开始时的快照。
        var latestLobby = await ReadAsync("/lol-lobby/v2/lobby", "复核房间开局条件", token, allowMissing: true);
        if (latestLobby is null) { state.CancelCountdown(); return "自动开始：等待房间数据。"; }
        if (RoomKey(latestLobby.Value) != room) { state.CancelCountdown(); return "自动开始：房间已改变，重新等待10秒。"; }
        blocked = LobbyBlockReason(latestLobby.Value, puuid);
        if (blocked.Length > 0) { state.ObservedBlocked = true; return blocked; }
        if (await GetPhaseAsync(token) != "Lobby" || !isEnabled()) return "";
        // 开关可能在异步读取期间先关闭再打开，必须仍满足当前倒计时，不能沿用旧的十秒等待。
        if (state.Room != room || state.LobbySince is not { } since || state.Clock.GetElapsedTime(since) < NextMatchDelay) return "";
        token.ThrowIfCancellationRequested();
        state.SearchAttempted = true;
        state.SearchUncertain = true;
        state.ObservedBlocked = false;
        state.Result = "自动匹配结果未确认，请在客户端查看；本次不重复提交。";
        using var started = await _client.PostAsync("/lol-lobby/v2/lobby/matchmaking/search", null, token);
        if (!started.IsSuccessStatusCode)
        {
            state.SearchRejected = (int)started.StatusCode is >= 400 and < 500 && started.StatusCode != HttpStatusCode.RequestTimeout;
            if (state.SearchRejected)
            {
                state.SearchUncertain = false;
                state.Result = "客户端拒绝自动匹配；等待开局条件恢复，或在客户端手动开始。";
            }
            throw new LcuApiException(started.StatusCode, "自动开始匹配");
        }
        state.SearchUncertain = false;
        return state.Result = "已自动开始匹配。";
    }

    private static string RoomKey(JsonElement lobby)
    {
        var party = LcuJson.Text(lobby, "partyId");
        var queue = LcuJson.Number(LcuJson.Get(lobby, "gameConfig"), "queueId");
        return string.IsNullOrWhiteSpace(party) ? "" : $"{party}:{queue}";
    }

    private static string LobbyBlockReason(JsonElement lobby, string puuid)
    {
        var member = LcuJson.Get(lobby, "localMember");
        var config = LcuJson.Get(lobby, "gameConfig");
        if (LcuJson.Text(member, "puuid") != puuid) return "自动开始：账号信息发生变化，等待重新读取。";
        if (LcuJson.Get(config, "isCustom").ValueKind != JsonValueKind.False || LcuJson.Number(config, "queueId") <= 0)
            return "自动开始：当前房间不支持自动匹配。";
        if (LcuJson.Get(member, "isLeader").ValueKind != JsonValueKind.True) return "自动开始：你不是房主，等待房主开始对局。";
        // 各模式的成员 ready 字段语义不同，使用客户端汇总开局条件，不能自行替队友准备。
        if (LcuJson.Get(lobby, "canStartActivity").ValueKind != JsonValueKind.True ||
            LcuJson.Get(member, "allowedStartActivity").ValueKind != JsonValueKind.True)
            return "自动开始：等待队伍就绪，请检查准备状态、位置选择或匹配限制。";
        return "";
    }

    private static string SearchBlockReason(JsonElement? search)
    {
        if (search is null) return "自动开始：等待匹配状态。";
        var status = LcuJson.Text(search.Value, "searchState");
        if (status is "Searching" or "Found") return "自动开始：已经进入匹配，等待客户端更新。";
        var errors = LcuJson.Get(search.Value, "errors");
        var penalty = LcuJson.Number(LcuJson.Get(search.Value, "lowPriorityData"), "penaltyTimeRemaining");
        if (penalty > 0) return $"自动开始：匹配限制剩余{penalty:0}秒，等待限制结束。";
        if (errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            return "自动开始：客户端报告匹配限制，请在客户端查看原因。";
        return status is "Invalid" or "Canceled" ? "" : "自动开始：匹配服务暂不可用，等待状态恢复。";
    }
}

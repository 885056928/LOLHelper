namespace LCU_API;

/// <summary>由监控生命周期持有倒计时与写入状态，重连不能丢失未确认的操作。</summary>
public sealed class AutoMatchmakingState(TimeProvider? clock = null)
{
    internal TimeProvider Clock { get; } = clock ?? TimeProvider.System;
    internal string Phase { get; private set; } = "";
    internal string Room { get; private set; } = "";
    internal long? LobbySince { get; private set; }
    internal bool ReturnAttempted { get; set; }
    internal bool ReturnUncertain { get; set; }
    internal bool SearchAttempted { get; set; }
    internal bool SearchUncertain { get; set; }
    internal bool SearchRejected { get; set; }
    internal bool ObservedBlocked { get; set; }
    internal string Result { get; set; } = "";
    private string _account = "";

    /// <summary>账号变化清除上个账号的状态；账号标识只保留在内存。</summary>
    public void BindAccount(string puuid)
    {
        if (_account == puuid) return;
        _account = puuid;
        Phase = "";
        Room = "";
        ReturnAttempted = SearchAttempted = SearchRejected = ObservedBlocked = false;
        ReturnUncertain = SearchUncertain = false;
        Result = "";
        CancelCountdown();
    }

    /// <summary>关闭开关或断连时取消计时，但不能据此重发结果不确定的请求。</summary>
    public void CancelCountdown() => LobbySince = null;

    internal void ObservePhase(string phase)
    {
        if (Phase == phase) return;
        Phase = phase;
        Room = "";
        // None 或队列切换不能证明旧写入未生效；只有观察到后续实际流程才能解除未知结果。
        if (phase is "Lobby" or "Matchmaking" or "ReadyCheck" or "ChampSelect" or "GameStart" or "InProgress")
            ReturnUncertain = false;
        if (phase is "Matchmaking" or "ReadyCheck" or "ChampSelect" or "GameStart" or "InProgress" or "EndOfGame")
            SearchUncertain = false;
        if (!ReturnUncertain) ReturnAttempted = false;
        if (!SearchUncertain) SearchAttempted = SearchRejected = ObservedBlocked = false;
        if (!ReturnUncertain && !SearchUncertain) Result = "";
        CancelCountdown();
    }

    internal void ObserveRoom(string room)
    {
        if (Room != room)
        {
            Room = room;
            if (!SearchUncertain)
            {
                SearchAttempted = SearchRejected = ObservedBlocked = false;
                Result = "";
            }
            CancelCountdown();
        }
        LobbySince ??= Clock.GetTimestamp();
    }
}

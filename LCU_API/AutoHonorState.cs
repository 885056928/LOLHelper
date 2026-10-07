namespace LCU_API;

/// <summary>监控生命周期持有本局点赞状态，重连和切换开关不能触发重复提交。</summary>
public sealed class AutoHonorState(TimeProvider? clock = null)
{
    internal TimeProvider Clock { get; } = clock ?? TimeProvider.System;
    internal long? WaitingSince { get; set; }
    internal long GameId { get; private set; }
    internal HashSet<string> Attempted { get; } = [];
    internal bool SubmitAttempted { get; set; }
    internal bool Completed { get; set; }
    internal bool Failed { get; set; }
    private string _account = "";

    /// <summary>账号变化后清除旧账号的票单状态。</summary>
    public void BindAccount(string puuid)
    {
        if (_account == puuid) return;
        _account = puuid;
        ObserveGame(0);
    }

    internal void ObserveGame(long gameId)
    {
        if (GameId == gameId && gameId != 0) return;
        GameId = gameId;
        WaitingSince = null;
        Attempted.Clear();
        SubmitAttempted = Completed = Failed = false;
    }
}

/// <summary>点赞等待期间禁止自动返回房间，避免跳过尚未提交的票单。</summary>
public sealed record AutoHonorResult(string Message, bool CanReturnToLobby);

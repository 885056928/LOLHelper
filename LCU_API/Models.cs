namespace LCU_API;

public sealed record PlayerProfile(long SummonerId, string Puuid, string Name, int Level, int ProfileIconId)
{
    public long? XpSinceLastLevel { get; init; }
    public long? XpUntilNextLevel { get; init; }
    public int? PercentCompleteForNextLevel { get; init; }
}
public sealed record MatchRecord(long GameId, DateTimeOffset StartedAt, int ChampionId, string ChampionName,
    int QueueId, string Mode, bool? Win, int Kills, int Deaths, int Assists, int CreepScore, int DurationSeconds)
{
    public IReadOnlyList<int> ItemIds { get; init; } = [];
    public IReadOnlyList<int> SpellIds { get; init; } = [];
    public IReadOnlyList<int> PerkIds { get; init; } = [];
    public IReadOnlyList<int> MasteryIds { get; init; } = [];
    public IReadOnlyList<int> AugmentIds { get; init; } = [];
    public string Result => Win switch { true => "胜", false => "负", _ => "未知" };
    public string Kda => $"{Kills} / {Deaths} / {Assists}";
    public string StartedAtText => StartedAt.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm");
    public string DurationText => $"{DurationSeconds / 60:00}:{DurationSeconds % 60:00}";
}

public sealed record RosterMember(string Team, int Slot, long SummonerId, string Puuid, string Name,
    int ChampionId, bool IsAnonymous);

public sealed record MatchPlayer(string Team, int TeamId, string Name, bool IsSelf, MatchRecord Record,
    int? DamageToChampions, int? GoldEarned)
{
    public string DisplayName => Name + (IsSelf ? "（本人）" : "");
}

public sealed record MatchDetails(long GameId, IReadOnlyList<MatchPlayer> Players);

public sealed class LcuConnection(int processId, int port, string token)
{
    public int ProcessId { get; } = processId;
    // lockfile 的服务进程可能没有窗口；窗口锚点需要保留对应的 LeagueClientUx 进程。
    public int ClientWindowProcessId { get; init; } = processId;
    public int Port { get; } = port;
    internal string Token { get; } = token;
    public override string ToString() => $"LCU 本机连接 :{Port}";
}

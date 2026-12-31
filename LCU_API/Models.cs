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
    public string GameVersion { get; init; } = "";
    public string PlatformId { get; init; } = "";
    public IReadOnlyList<int> ItemIds { get; init; } = [];
    public IReadOnlyList<int> SpellIds { get; init; } = [];
    public IReadOnlyList<int> PerkIds { get; init; } = [];
    public IReadOnlyList<int> MasteryIds { get; init; } = [];
    public IReadOnlyList<int> AugmentIds { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public int? LeaguePointsDelta { get; init; }
    public string PointsText => LeaguePointsDelta is int points ? $"{points:+0;-0;0} LP" : "";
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
    // 老版本详情不包含这些字段，缺失时不把未知统计当成 0。
    public string? Puuid { get; init; }
    public int? ParticipantId { get; init; }
    public int? DamageTaken { get; init; }
    public int? TotalHeal { get; init; }
    public int? AllyShielding { get; init; }
    public int? VisionScore { get; init; }
    public int? TurretDamage { get; init; }
    public int? CrowdControlSeconds { get; init; }
    // 旧快照用 0 同时表示缺失和真实零值；不能据此补算占比。新快照另存原始字段是否存在。
    public bool HasKills { get; init; } = Record.Kills > 0;
    public bool HasDeaths { get; init; } = Record.Deaths > 0;
    public bool HasAssists { get; init; } = Record.Assists > 0;
    public bool HasCreepScore { get; init; } = Record.CreepScore > 0;
    public string DisplayName => Name + (IsSelf ? "（本人）" : "");
}

public sealed record MatchDetails(long GameId, IReadOnlyList<MatchPlayer> Players)
{
    public string? RefreshNotice { get; init; }
}

public sealed record PlayerRanks(string Solo, string Flex, int? SoloPoints, int? FlexPoints)
{
    public string Summary => $"单双排  {WithPoints(Solo, SoloPoints)}    /    灵活排位  {WithPoints(Flex, FlexPoints)}";

    private static string WithPoints(string label, int? points)
    {
        return points.HasValue ? $"{label} · {points} LP" : label;
    }
}

public sealed class LcuConnection(int processId, int port, string token)
{
    public int ProcessId { get; } = processId;
    // lockfile 的服务进程可能没有窗口；窗口锚点需要保留对应的 LeagueClientUx 进程。
    public int ClientWindowProcessId { get; init; } = processId;
    public int Port { get; } = port;
    internal string Token { get; } = token;
    public override string ToString() => $"LCU 本机连接 :{Port}";
}

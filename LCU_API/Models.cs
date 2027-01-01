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
    public string TeamPosition { get; init; } = "";
    public int? DamageToChampions { get; init; }
    public bool HasLanes => QueueId is 400 or 420 or 430 or 440 or 480 or 490 or 700;
    public IReadOnlyList<int> ItemIds { get; init; } = [];
    public IReadOnlyList<int> SpellIds { get; init; } = [];
    public IReadOnlyList<int> PerkIds { get; init; } = [];
    public IReadOnlyList<int> MasteryIds { get; init; } = [];
    public IReadOnlyList<int> AugmentIds { get; init; } = [];
    // 旧摘要没有字段存在标记。非零记录仍视为已知，新记录从接口保留真实零值。
    public bool HasKills { get; init; } = Kills > 0;
    public bool HasDeaths { get; init; } = Deaths > 0;
    public bool HasAssists { get; init; } = Assists > 0;
    public bool HasCreepScore { get; init; } = CreepScore > 0;
    [System.Text.Json.Serialization.JsonIgnore]
    public int? LeaguePointsDelta { get; init; }

    internal bool MatchesSummary(MatchRecord incoming)
    {
        return GameId == incoming.GameId && QueueId == incoming.QueueId &&
            (ChampionId <= 0 || incoming.ChampionId <= 0 || ChampionId == incoming.ChampionId) &&
            (PlatformId.Length == 0 || incoming.PlatformId.Length == 0 || PlatformId == incoming.PlatformId);
    }

    /// <summary>只补充同一玩家同一场的缺项，不拼接两套装备或推测缺失的胜点。</summary>
    public MatchRecord CompleteFrom(MatchRecord incoming)
    {
        if (!MatchesSummary(incoming))
        {
            return this;
        }

        var updated = this with
        {
            StartedAt = StartedAt == DateTimeOffset.MinValue ? incoming.StartedAt : StartedAt,
            DurationSeconds = DurationSeconds > 0 ? DurationSeconds : Math.Max(0, incoming.DurationSeconds),
            Win = Win ?? incoming.Win,
            ChampionId = ChampionId > 0 ? ChampionId : incoming.ChampionId,
            ChampionName = ChampionId <= 0 && incoming.ChampionId > 0 ? incoming.ChampionName : ChampionName,
            Kills = HasKills || Kills > 0 ? Kills : Math.Max(0, incoming.Kills),
            HasKills = HasKills || incoming.HasKills || incoming.Kills > 0,
            Deaths = HasDeaths || Deaths > 0 ? Deaths : Math.Max(0, incoming.Deaths),
            HasDeaths = HasDeaths || incoming.HasDeaths || incoming.Deaths > 0,
            Assists = HasAssists || Assists > 0 ? Assists : Math.Max(0, incoming.Assists),
            HasAssists = HasAssists || incoming.HasAssists || incoming.Assists > 0,
            CreepScore = HasCreepScore || CreepScore > 0 ? CreepScore : Math.Max(0, incoming.CreepScore),
            HasCreepScore = HasCreepScore || incoming.HasCreepScore,
            PlatformId = PlatformId.Length == 0 ? incoming.PlatformId : PlatformId,
            GameVersion = GameVersion.Length == 0 ? incoming.GameVersion : GameVersion,
            TeamPosition = TeamPosition.Length == 0 ? incoming.TeamPosition : TeamPosition,
            DamageToChampions = DamageToChampions ?? incoming.DamageToChampions,
            ItemIds = PreferComplete(ItemIds, incoming.ItemIds),
            SpellIds = PreferComplete(SpellIds, incoming.SpellIds),
            PerkIds = PreferComplete(PerkIds, incoming.PerkIds),
            MasteryIds = PreferComplete(MasteryIds, incoming.MasteryIds),
            AugmentIds = PreferComplete(AugmentIds, incoming.AugmentIds),
            LeaguePointsDelta = LeaguePointsDelta ?? incoming.LeaguePointsDelta
        };
        return updated == this ? this : updated;
    }

    private static IReadOnlyList<int> PreferComplete(IReadOnlyList<int> saved, IReadOnlyList<int> incoming)
    {
        // 装备可以重复，七个空槽不算七件装备。只有新列表包含原有项目时才整套替换。
        if (incoming.Count(id => id > 0) <= saved.Count(id => id > 0))
        {
            return saved;
        }
        var remaining = incoming.ToList();
        foreach (var id in saved)
        {
            if (id > 0 && !remaining.Remove(id))
            {
                return saved;
            }
        }
        return incoming;
    }

    public string PointsText => LeaguePointsDelta is int points ? $"{points:+0;-0;0} LP" : "";
    public string Result => Win switch { true => "胜", false => "负", _ => "未知" };
    public string Kda => $"{Kills} / {Deaths} / {Assists}";
    public string StartedAtText => StartedAt.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm");
    public string DurationText => $"{DurationSeconds / 60:00}:{DurationSeconds % 60:00}";
}

public sealed record RosterMember(string Team, int Slot, long SummonerId, string Puuid, string Name,
    int ChampionId, bool IsAnonymous)
{
    public string AssignedPosition { get; init; } = "";
}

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

    public MatchRecord? PersonalRecord(string owner)
    {
        // 详情也可能来自其他玩家的战绩。仅在本人身份唯一且无冲突时回填。
        var self = Players.Where(p => p.IsSelf).ToArray();
        if (self.Length != 1 || self[0].Record.GameId != GameId ||
            !string.IsNullOrWhiteSpace(self[0].Puuid) && self[0].Puuid != owner)
        {
            return null;
        }
        return self[0].Record;
    }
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

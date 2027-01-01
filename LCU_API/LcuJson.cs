using System.Text.Json;

namespace LCU_API;

public static class LcuJson
{
    public static IReadOnlyList<MatchRecord> ParseHistory(JsonElement root, string puuid, long summonerId = 0, bool recentOnly = true)
    {
        var games = Get(root, "games");
        if (games.ValueKind == JsonValueKind.Object) games = Get(games, "games");
        if (games.ValueKind != JsonValueKind.Array)
            throw new JsonException("战绩响应缺少 games 数组。");
        var result = new List<MatchRecord>();
        foreach (var game in games.EnumerateArray())
        {
            var participants = Array(game, "participants");
            var identities = Array(game, "participantIdentities");
            var identity = identities.FirstOrDefault(x =>
                Text(Get(x, "player"), "puuid") == puuid ||
                (summonerId > 0 && Number(Get(x, "player"), "summonerId") == summonerId));
            var participantId = Number(identity, "participantId");
            var participant = participants.FirstOrDefault(x => participantId > 0 && Number(x, "participantId") == participantId);
            // 历史列表常仅返回查询者本人；完整十人数据必须按身份匹配，不能取第一名玩家。
            if (participant.ValueKind == JsonValueKind.Undefined && participants.Length == 1 && identities.Length == 0)
                participant = participants[0];
            if (participant.ValueKind == JsonValueKind.Undefined)
                throw new JsonException("无法确定战绩中查询玩家的统计归属。");
            result.Add(ParseMatchRecord(game, participant));
        }
        var ordered = result.OrderByDescending(x => x.StartedAt).DistinctBy(x => x.GameId);
        // 个人页需要分页保留全部返回记录；队伍分析沿用最近十五局限制。
        return (recentOnly ? ordered.Take(15) : ordered).ToArray();
    }

    /// <summary>解析历史对局的公开全员数据；按参与者编号匹配身份，不依赖数组顺序。</summary>
    public static MatchDetails ParseMatchDetails(JsonElement root, string ownPuuid, long ownSummonerId = 0)
    {
        if (Get(root, "participants").ValueKind != JsonValueKind.Array)
            throw new JsonException("对局详情缺少 participants 数组。");
        var participants = Array(root, "participants");
        var identities = Array(root, "participantIdentities");
        if (participants.Any(x => Number(x, "participantId") <= 0) ||
            participants.Select(x => Number(x, "participantId")).Distinct().Count() != participants.Length ||
            identities.Select(x => Number(x, "participantId")).Distinct().Count() != identities.Length)
            throw new JsonException("对局参与者编号无效或重复。");
        bool IsSelf(JsonElement player) => (!string.IsNullOrWhiteSpace(ownPuuid) && Text(player, "puuid") == ownPuuid) ||
            (ownSummonerId > 0 && Number(player, "summonerId") == ownSummonerId);
        var ownIdentity = identities.FirstOrDefault(x => IsSelf(Get(x, "player")));
        var ownParticipantId = Number(ownIdentity, "participantId");
        var ownTeamId = Number(participants.FirstOrDefault(x => Number(x, "participantId") == ownParticipantId), "teamId");
        var players = participants.Select(participant =>
        {
            var identity = identities.FirstOrDefault(x => Number(x, "participantId") == Number(participant, "participantId"));
            var player = Get(identity, "player");
            var teamId = (int)Number(participant, "teamId");
            // 自己不在该场记录时保留实际队伍标签，不能把任意一方称为队友。
            var team = ownTeamId > 0 && teamId > 0 ? teamId == ownTeamId ? "队友" : "对手" :
                teamId == 100 ? "蓝方" : teamId == 200 ? "红方" : $"队伍 {teamId}";
            var name = RiotName(player);
            var stats = Get(participant, "stats");
            var record = ParseMatchRecord(root, participant);
            return new MatchPlayer(team, teamId, string.IsNullOrWhiteSpace(name) ? "身份未提供" : name, IsSelf(player),
                record,
                record.DamageToChampions, OptionalStat(stats, "goldEarned"))
            {
                ParticipantId = OptionalStat(participant, "participantId"),
                Puuid = string.IsNullOrWhiteSpace(Text(player, "puuid")) ? null : Text(player, "puuid"),
                DamageTaken = OptionalStat(stats, "totalDamageTaken"),
                TotalHeal = OptionalStat(stats, "totalHeal"),
                AllyShielding = OptionalStat(stats, "totalDamageShieldedOnTeammates"),
                VisionScore = OptionalStat(stats, "visionScore"),
                TurretDamage = OptionalStat(stats, "damageDealtToTurrets"),
                CrowdControlSeconds = OptionalStat(stats, "timeCCingOthers"),
                HasKills = record.HasKills,
                HasDeaths = record.HasDeaths,
                HasAssists = record.HasAssists,
                HasCreepScore = record.HasCreepScore
            };
        }).OrderBy(x => x.TeamId).ToArray();
        return new MatchDetails(Number(root, "gameId"), players);
    }

    // 部分客户端以数字字符串返回统计。非法值和缺失字段均不参与统计。
    internal static int? OptionalStat(JsonElement stats, string key)
    {
        var value = OptionalNonNegativeNumber(stats, key);
        return value is <= int.MaxValue ? (int)value : null;
    }

    private static string ReadPosition(JsonElement participant)
    {
        var position = Text(participant, "teamPosition");
        if (position is "TOP" or "JUNGLE" or "MIDDLE" or "BOTTOM" or "UTILITY")
        {
            return position;
        }
        // 旧版战绩把下路双人组记在同一条线上，必须有明确的角色才能区分下路和辅助。
        var timeline = Get(participant, "timeline");
        var lane = Text(timeline, "lane");
        return (lane, Text(timeline, "role")) switch
        {
            ("TOP" or "MIDDLE" or "JUNGLE", _) => lane,
            ("BOTTOM", "DUO_CARRY") => "BOTTOM",
            ("BOTTOM", "DUO_SUPPORT") => "UTILITY",
            _ => ""
        };
    }

    private static MatchRecord ParseMatchRecord(JsonElement game, JsonElement participant)
    {
        var stats = Get(participant, "stats");
        if (stats.ValueKind != JsonValueKind.Object) throw new JsonException("战绩缺少玩家统计。");
        bool? win = Get(stats, "win").ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
        var creation = Number(game, "gameCreation");
        var startedAt = creation > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(creation) : DateTimeOffset.MinValue;
        if (creation == 0 && DateTimeOffset.TryParse(Text(game, "gameCreationDate"), out var date)) startedAt = date;
        var championId = (int)Number(participant, "championId");
        var queueId = (int)Number(game, "queueId");
        return new MatchRecord(Number(game, "gameId"), startedAt, championId, $"英雄 {championId}", queueId,
            QueueName(queueId, Text(game, "gameMode")), win, (int)Number(stats, "kills"), (int)Number(stats, "deaths"),
            (int)Number(stats, "assists"), (int)(Number(stats, "totalMinionsKilled") + Number(stats, "neutralMinionsKilled")),
            (int)Number(game, "gameDuration"))
        {
            TeamPosition = ReadPosition(participant),
            DamageToChampions = OptionalStat(stats, "totalDamageDealtToChampions"),
            HasKills = OptionalStat(stats, "kills").HasValue,
            HasDeaths = OptionalStat(stats, "deaths").HasValue,
            HasAssists = OptionalStat(stats, "assists").HasValue,
            HasCreepScore = OptionalStat(stats, "totalMinionsKilled").HasValue,
            GameVersion = Text(game, "gameVersion"),
            PlatformId = Text(game, "platformId").ToUpperInvariant(),
            // 空装备槽保留原位置；缺少字段时保留空集合，界面明确表示接口未提供。
            ItemIds = Enumerable.Range(0, 7).Any(i => Get(stats, "item" + i).ValueKind != JsonValueKind.Undefined)
                ? Enumerable.Range(0, 7).Select(i => (int)Number(stats, "item" + i)).ToArray() : [],
            SpellIds = new[] { (int)Number(participant, "spell1Id"), (int)Number(participant, "spell2Id") }.Where(x => x > 0).ToArray(),
            PerkIds = Enumerable.Range(0, 6).Select(i => (int)Number(stats, "perk" + i))
                .Concat(new[] { (int)Number(stats, "perkPrimaryStyle"), (int)Number(stats, "perkSubStyle") })
                .Concat(Enumerable.Range(0, 3).Select(i => (int)Number(stats, "statPerk" + i)))
                .Concat(Array(participant, "runes").Select(x => (int)Number(x, "runeId"))).Where(x => x > 0).Distinct().ToArray(),
            MasteryIds = Array(participant, "masteries").Select(x => (int)Number(x, "masteryId")).Where(x => x > 0).ToArray(),
            AugmentIds = Enumerable.Range(1, 6).Select(i => (int)Number(stats, "playerAugment" + i)).Where(x => x > 0).ToArray()
        };
    }

    // 仅在游戏中读取本局英雄。选人早期的 gameflow 可能残留上一场选择，不能据此补全匿名名单。
    internal static int MayhemChampion(JsonElement game, PlayerProfile owner)
    {
        var team = Array(game, "teamOne").Concat(Array(game, "teamTwo")).Where(IsMine).ToArray();
        if (team.Length > 1)
        {
            return 0;
        }
        if (team.Length == 1 && OptionalStat(team[0], "championId") is > 0 and int id)
        {
            return id;
        }
        var selections = Array(game, "playerChampionSelections").Where(IsMine).ToArray();
        return selections.Length == 1 ? OptionalStat(selections[0], "championId") ?? 0 : 0;

        bool IsMine(JsonElement player)
        {
            var puuid = Text(player, "puuid");
            var summoner = Number(player, "summonerId");
            return !string.IsNullOrWhiteSpace(puuid) ? puuid == owner.Puuid &&
                (summoner <= 0 || owner.SummonerId <= 0 || summoner == owner.SummonerId) :
                owner.SummonerId > 0 && summoner == owner.SummonerId;
        }
    }

    public static IReadOnlyList<RosterMember> ParseRoster(JsonElement root, string phase, string ownPuuid, long ownSummonerId = 0)
    {
        var result = new List<RosterMember>();
        var selecting = phase == "ChampSelect";
        var data = selecting ? root : Get(root, "gameData");
        foreach (var (property, team) in selecting
                     ? new[] { ("myTeam", "队友") }
                     : new[] { ("teamOne", "蓝方"), ("teamTwo", "红方") })
        {
            var slot = 0;
            foreach (var member in Array(data, property))
            {
                var id = Number(member, "summonerId");
                var puuid = Text(member, "puuid");
                var name = RiotName(member);
                var visibility = Text(member, "nameVisibilityType");
                var self = (!string.IsNullOrWhiteSpace(ownPuuid) && puuid == ownPuuid) || (ownSummonerId > 0 && id == ownSummonerId);
                // 匿名会话可能仍携带内部标识；没有公开身份时不得据此查询其战绩。
                var hidden = selecting && !self && !visibility.Equals("VISIBLE", StringComparison.OrdinalIgnoreCase);
                hidden |= id == 0 && string.IsNullOrWhiteSpace(puuid);
                result.Add(new RosterMember(team, selecting ? (int)Number(member, "cellId") : slot,
                    hidden ? 0 : id, hidden ? "" : puuid, hidden ? "身份未公开" : name,
                    (int)Number(member, "championId"), hidden)
                {
                    AssignedPosition = hidden ? "" : Text(member, "assignedPosition").ToUpperInvariant()
                });
                slot++;
            }
        }
        if (!selecting)
        {
            // 部分会话仅提供召唤师 ID；无法确定本人时保留蓝/红方标签，不猜测队友归属。
            var ownTeam = result.FirstOrDefault(x => (!string.IsNullOrWhiteSpace(ownPuuid) && x.Puuid == ownPuuid) ||
                (ownSummonerId > 0 && x.SummonerId == ownSummonerId))?.Team;
            if (ownTeam is not null)
                result = result.Select(x => x with { Team = x.Team == ownTeam ? "队友" : "对手" }).ToList();
        }
        return result;
    }

    public static PlayerProfile ParseProfile(JsonElement root) => new(Number(root, "summonerId"), Text(root, "puuid"),
        RiotName(root), (int)Number(root, "summonerLevel"), (int)Number(root, "profileIconId"))
    {
        // 缺失经验与真实零经验必须区分，不能把旧客户端未提供的字段显示成 0%。
        XpSinceLastLevel = OptionalNonNegativeNumber(root, "xpSinceLastLevel"),
        XpUntilNextLevel = OptionalNonNegativeNumber(root, "xpUntilNextLevel"),
        PercentCompleteForNextLevel = OptionalNonNegativeNumber(root, "percentCompleteForNextLevel") is { } percent && percent <= 100 ? (int)percent : null
    };

    private static long? OptionalNonNegativeNumber(JsonElement root, string name)
    {
        var value = Get(root, name);
        if ((value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) ||
            (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out number)))
            return number >= 0 ? number : null;
        return null;
    }

    public static string RiotName(JsonElement root)
    {
        var name = Text(root, "gameName");
        if (string.IsNullOrWhiteSpace(name)) name = Text(root, "displayName");
        if (string.IsNullOrWhiteSpace(name)) name = Text(root, "summonerName");
        var tag = Text(root, "tagLine");
        return string.IsNullOrWhiteSpace(tag) || name.Contains('#') ? name : name + "#" + tag;
    }

    public static string QueueName(int id, string fallback = "") => id switch
    {
        0 => "训练模式", 400 => "征召匹配", 420 => "单双排位", 430 => "匹配模式", 440 => "灵活排位", 450 => "极地大乱斗",
        490 => "快速模式", 700 => "冠军杯赛", 900 => "无限乱斗", 1020 => "克隆大作战", 1100 => "单人排位",
        1160 => "双人排位", 1400 => "魔典大作战", 1700 => "斗魂竞技场", 1900 => "无限火力", 2400 => "海克斯大乱斗", 4310 => "经典模式",
        // gameMode 可能是 KIWI 等内部代号；未收录模式按指定规则只显示编号。
        1710 => "斗魂竞技场", 480 => "快速模式", _ => id.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    internal static JsonElement Get(JsonElement root, string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) ? value : default;
    internal static string Text(JsonElement root, string name) => Get(root, name).ValueKind == JsonValueKind.String ? Get(root, name).GetString() ?? "" : "";
    internal static long Number(JsonElement root, string name)
    {
        var value = Get(root, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number :
            value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out number) ? number : 0;
    }
    internal static JsonElement[] Array(JsonElement root, string name) => Get(root, name).ValueKind == JsonValueKind.Array ? Get(root, name).EnumerateArray().ToArray() : [];
}

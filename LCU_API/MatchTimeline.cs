using System.Text.Json;
using System.Text.Json.Serialization;
using static LCU_API.LcuJson;

namespace LCU_API;

public sealed record TimelinePlayer(int? Gold, int? Experience, int? Minions)
{
    // 老缓存和部分客户端帧没有坐标，保留未知状态，避免把缺失位置画到基地。
    public int? X { get; init; }
    public int? Y { get; init; }
}
public sealed record TimelineFrame(int Time, IReadOnlyDictionary<int, TimelinePlayer> Players);

public sealed record TimelineEvent(int Time, string Kind, int Actor)
{
    public int Victim { get; init; }
    public int[] Assists { get; init; } = [];
    public int? X { get; init; }
    public int? Y { get; init; }
    public int Team { get; init; }
    public int Item { get; init; }
    public int Before { get; init; }
    public int After { get; init; }
    public int Skill { get; init; }
    public string Detail { get; init; } = "";
    public string Lane { get; init; } = "";
}

public sealed record MatchTimeline(long GameId, string Platform, bool Detailed, IReadOnlyList<TimelineFrame> Frames,
    IReadOnlyList<TimelineEvent> Events, IReadOnlyDictionary<int, string> Positions)
{
    [JsonIgnore]
    public string Notice { get; init; } = "";

    /// <summary>仅保留复盘使用的帧及事件。所有时间戳均为自对局开始以来的毫秒数。</summary>
    internal static MatchTimeline Parse(JsonElement root, long id, string platform, IReadOnlyList<MatchPlayer> players,
        bool detailed, JsonElement summary = default)
    {
        var data = Unwrap(root, id, platform);
        var mapping = MapParticipants(data, players);
        int Local(int participant)
        {
            return mapping.GetValueOrDefault(participant, participant);
        }

        var frames = new List<TimelineFrame>();
        var events = new List<TimelineEvent>();
        foreach (var frame in LcuJson.Array(data, "frames"))
        {
            var samples = new Dictionary<int, TimelinePlayer>();
            var entries = Get(frame, "participantFrames");
            if (entries.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in entries.EnumerateObject())
                {
                    int.TryParse(entry.Name, out var key);
                    AddPlayer(entry.Value, key);
                }
            }
            else if (entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in entries.EnumerateArray())
                {
                    AddPlayer(entry, 0);
                }
            }

            void AddPlayer(JsonElement entry, int key)
            {
                var participant = Local(OptionalStat(entry, "participantId") ?? key);
                if (participant <= 0)
                {
                    return;
                }
                var cs = OptionalStat(entry, "minionsKilled") + OptionalStat(entry, "jungleMinionsKilled");
                var position = Get(entry, "position");
                var sample = new TimelinePlayer(OptionalStat(entry, "totalGold"), OptionalStat(entry, "xp"), cs)
                {
                    X = OptionalStat(position, "x"),
                    Y = OptionalStat(position, "y")
                };
                if (!samples.TryAdd(participant, sample))
                {
                    throw new JsonException("时间线帧含重复参与者。");
                }
            }

            if (OptionalStat(frame, "timestamp") is int time && samples.Count > 0)
            {
                frames.Add(new TimelineFrame(time, samples));
            }
            foreach (var item in LcuJson.Array(frame, "events"))
            {
                var kind = Text(item, "type");
                if (OptionalStat(item, "timestamp") is not int stamp || kind is not ("CHAMPION_KILL" or "ELITE_MONSTER_KILL"
                    or "BUILDING_KILL" or "TURRET_PLATE_DESTROYED" or "ITEM_PURCHASED" or "ITEM_SOLD" or "ITEM_UNDO"
                    or "ITEM_DESTROYED" or "SKILL_LEVEL_UP" or "WARD_PLACED" or "WARD_KILL" or "LEVEL_UP" or "GAME_END"))
                {
                    continue;
                }
                var actor = kind switch
                {
                    "WARD_PLACED" => "creatorId",
                    "SKILL_LEVEL_UP" or "LEVEL_UP" or "ITEM_PURCHASED" or "ITEM_SOLD" or "ITEM_UNDO" or "ITEM_DESTROYED" => "participantId",
                    _ => "killerId"
                };
                var position = Get(item, "position");
                events.Add(new TimelineEvent(stamp, kind, Local(OptionalStat(item, actor) ?? 0))
                {
                    Victim = Local(OptionalStat(item, "victimId") ?? 0),
                    Assists = LcuJson.Array(item, "assistingParticipantIds").Where(x => x.ValueKind == JsonValueKind.Number &&
                        x.TryGetInt32(out var n) && n > 0).Select(x => Local(x.GetInt32())).Distinct().ToArray(),
                    X = OptionalStat(position, "x"), Y = OptionalStat(position, "y"),
                    Team = OptionalStat(item, kind switch
                    {
                        "ELITE_MONSTER_KILL" => "killerTeamId", "GAME_END" => "winningTeam", _ => "teamId"
                    }) ?? 0,
                    Item = OptionalStat(item, "itemId") ?? 0,
                    Before = OptionalStat(item, "beforeId") ?? 0,
                    After = OptionalStat(item, "afterId") ?? 0,
                    Skill = OptionalStat(item, "skillSlot") ?? 0,
                    Lane = Text(item, "laneType"),
                    Detail = kind switch
                    {
                        "ELITE_MONSTER_KILL" => Text(item, "monsterSubType") is { Length: > 0 } sub ? sub : Text(item, "monsterType"),
                        "BUILDING_KILL" => Text(item, "buildingType"),
                        "WARD_PLACED" or "WARD_KILL" => Text(item, "wardType"),
                        "LEVEL_UP" => OptionalStat(item, "level")?.ToString() ?? "",
                        _ => ""
                    }
                });
            }
        }
        if (events.Count == 0 && !frames.Any(x => x.Players.Values.Any(p => p.Gold.HasValue)))
        {
            throw new InvalidDataException("该局未提供可用的时间线。");
        }
        var positions = new Dictionary<int, string>();
        if (summary.ValueKind == JsonValueKind.Object)
        {
            try
            {
                var stats = Unwrap(summary, id, platform);
                var ids = MapParticipants(stats, players);
                foreach (var p in LcuJson.Array(stats, "participants"))
                {
                    var lane = Text(p, "teamPosition");
                    if (OptionalStat(p, "participantId") is int slot && slot > 0 && lane is "TOP" or "JUNGLE" or "MIDDLE" or "BOTTOM" or "UTILITY")
                    {
                        // 摘要可能没有公开身份，此时沿用详细时间线已校正的参与者编号。
                        var target = Text(p, "puuid").Length == 0 ? Local(slot) : ids.GetValueOrDefault(slot, Local(slot));
                        positions[target] = lane;
                    }
                }
            }
            catch (JsonException)
            {
                // 分路摘要不匹配时仍保留已核实的逐帧数据。
                positions.Clear();
            }
        }
        return new MatchTimeline(id, platform, detailed, frames.OrderBy(x => x.Time).DistinctBy(x => x.Time).ToArray(),
            events.OrderBy(x => x.Time).ToArray(), positions);
    }

    private static JsonElement Unwrap(JsonElement root, long id, string platform)
    {
        var data = Get(root, "json").ValueKind == JsonValueKind.Object ? Get(root, "json") : root;
        var matchId = Text(Get(root, "metadata"), "matchId");
        if (Get(root, "gameId").ValueKind != JsonValueKind.Undefined && Number(root, "gameId") != id ||
            Get(data, "gameId").ValueKind != JsonValueKind.Undefined && Number(data, "gameId") != id ||
            matchId.Length > 0 && !string.Equals(matchId, $"{platform}_{id}", StringComparison.OrdinalIgnoreCase))
        {
            throw new JsonException("时间线与所选场次不符。");
        }
        return data;
    }

    private static Dictionary<int, int> MapParticipants(JsonElement data, IReadOnlyList<MatchPlayer> players)
    {
        var result = new Dictionary<int, int>();
        foreach (var p in LcuJson.Array(data, "participants"))
        {
            if (OptionalStat(p, "participantId") is not int slot || slot <= 0)
            {
                continue;
            }
            var puuid = Text(p, "puuid");
            var player = puuid.Length > 0 ? players.FirstOrDefault(x => x.Puuid == puuid) : null;
            // 以双方都公开的身份校正编号，身份冲突时不得把击杀或装备归给另一个人。
            var local = player?.ParticipantId ?? slot;
            var known = players.FirstOrDefault(x => x.ParticipantId == local);
            if (puuid.Length > 0 && !string.IsNullOrWhiteSpace(known?.Puuid) && known.Puuid != puuid ||
                result.ContainsValue(local) || !result.TryAdd(slot, local))
            {
                throw new JsonException("时间线参与者与所选详情不一致。");
            }
        }
        return result;
    }
}

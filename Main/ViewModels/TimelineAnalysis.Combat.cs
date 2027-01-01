using LCU_API;

namespace Main.ViewModels;

public sealed record DeathInfo(int Number, string Kind, int? X, int? Y, int MapSize)
{
    public bool Mapped => MapSize > 0 && X > 0 && X <= MapSize && Y > 0 && Y <= MapSize;
    // 示意图留出两侧标记半径，游戏坐标原点位于左下。
    public double Left => Mapped ? 140d * X!.Value / MapSize : 0;
    public double Top => Mapped ? 140d * (1 - (double)Y!.Value / MapSize) : 0;
}

internal static partial class TimelineAnalysis
{
    private const int FightRadius = 2500;
    private const int ChainGap = 20000;
    private const int MinimumKills = 3;
    private const int AfterFight = 90000;
    private const int RiftSize = 15000;
    private const int BridgeSize = 12800;

    private static bool HasCoordinates(int? x, int? y)
    {
        return x > 0 && y > 0;
    }

    /// <summary>保留同时活跃的交战，按最近质心归并。每次击杀最多属于一场，异地事件不截断已有交战。</summary>
    internal static List<List<TimelineEvent>> FindFights(MatchTimeline data)
    {
        var active = new List<List<TimelineEvent>>();
        var fights = new List<List<TimelineEvent>>();
        foreach (var kill in data.Events.Where(e => e.Kind == "CHAMPION_KILL" && HasCoordinates(e.X, e.Y)))
        {
            active.RemoveAll(group => kill.Time - group[^1].Time > ChainGap);
            List<TimelineEvent>? nearest = null;
            double limit = FightRadius * FightRadius;
            foreach (var group in active)
            {
                var dx = kill.X!.Value - group.Average(e => (double)e.X!.Value);
                var dy = kill.Y!.Value - group.Average(e => (double)e.Y!.Value);
                var distance = dx * dx + dy * dy;
                if (distance <= limit)
                {
                    nearest = group;
                    limit = distance;
                }
            }
            if (nearest is null)
            {
                nearest = [];
                active.Add(nearest);
            }
            nearest.Add(kill);
            if (nearest.Count == MinimumKills)
            {
                fights.Add(nearest);
            }
        }
        return fights.OrderBy(f => f[0].Time).ToList();
    }

    private static void AddFights(List<ReviewEvent> rows, List<List<TimelineEvent>> fights, List<ReviewEvent> resources,
        Dictionary<int, MatchPlayer> members, MatchPlayer focus, int selected, IReadOnlyList<GoldPoint> gold)
    {
        foreach (var fight in fights)
        {
            var start = fight[0].Time;
            var end = fight[^1].Time;
            var kills = fight.Count(k => k.Actor == selected);
            var deaths = fight.Count(k => k.Victim == selected);
            var assists = fight.Count(k => k.Assists.Contains(selected));
            var involved = kills + deaths + assists > 0;
            var ids = fight.SelectMany(k => k.Assists.Append(k.Actor).Append(k.Victim)).ToHashSet();
            string Roster(int side)
            {
                var names = members.Where(m => m.Value.TeamId == side && ids.Contains(m.Key)).Select(m => Champion(m.Value)).ToArray();
                return names.Length == 0 ? "未提供" : string.Join("、", names);
            }

            var result = "结果未知";
            if (focus.TeamId is 100 or 200 && fight.All(k => members.GetValueOrDefault(k.Victim)?.TeamId is 100 or 200))
            {
                var own = fight.Count(k => members[k.Victim].TeamId == focus.TeamId);
                result = (fight.Count - 2 * own) switch { > 0 => "占优", < 0 => "吃亏", _ => "持平" };
            }
            var note = involved ? $"所选英雄 {kills} 杀 {deaths} 死 {assists} 助" : "无直接参战记录";
            var location = Location((int)fight.Average(e => e.X!.Value), (int)fight.Average(e => e.Y!.Value),
                focus.Record.QueueId, "交战中心");
            var lines = new List<string> { note + " · " + location, $"蓝方 {Roster(100)} · 红方 {Roster(200)}" };
            // 只展示交战前后真实采样区间的变化，不把整段经济归因给这场战斗。
            var before = gold.LastOrDefault(p => p.Time < start && start - p.Time <= Minute);
            var after = gold.FirstOrDefault(p => p.Time >= end && p.Time - end <= Minute);
            if (before is not null && after is not null)
            {
                lines.Add($"{Clock(before.Time)}–{Clock(after.Time)} 蓝方相对经济变化 {after.Gap - before.Gap:+#,0;-#,0;0}");
            }
            lines.AddRange(resources.Where(r => r.Time > end && r.Time - end <= AfterFight)
                .Select(r => $"战后 {r.Stamp} {r.Text}"));
            rows.Add(new ReviewEvent(start, "团战", $"至 {Clock(end)} · 己方交换{result} · {Exchanges(fight, members)}",
                string.Join("\n", lines), Related: involved) { FightResult = result, Importance = fight.Count });
        }
    }

    internal static int ObjectiveWinner(TimelineEvent e, IReadOnlyDictionary<int, MatchPlayer> members)
    {
        // 建筑的 teamId 表示损失方，野怪的 killerTeamId 表示获得方。缺字段时只采信可核实的击杀者。
        var actorTeam = members.GetValueOrDefault(e.Actor)?.TeamId ?? 0;
        if (e.Team is not (100 or 200))
        {
            return e.Team == 0 && actorTeam is 100 or 200 ? actorTeam : 0;
        }
        var side = e.Kind == "ELITE_MONSTER_KILL" ? e.Team : 300 - e.Team;
        return actorTeam is 100 or 200 && actorTeam != side ? 0 : side;
    }

    private static ReviewEvent DescribeDeath(ReviewEvent row, int number, TimelineEvent death, MatchPlayer player,
        MatchTimeline data, Dictionary<int, MatchPlayer> members, List<List<TimelineEvent>> fights)
    {
        var fight = fights.FirstOrDefault(group => group.Any(k => ReferenceEquals(k, death)));
        var queue = player.Record.QueueId;
        var rift = player.Record.HasLanes;
        var mapSize = rift ? RiftSize : queue is 450 or 2400 ? BridgeSize : 0;
        var tags = new List<string>();
        var details = new List<string> { row.Detail };
        var knownSide = player.TeamId is 100 or 200;
        var opponents = death.Assists.Append(death.Actor).Distinct()
            .Count(id => knownSide && members.GetValueOrDefault(id)?.TeamId == 300 - player.TeamId);
        var nearbyMonster = rift && HasCoordinates(death.X, death.Y) && data.Events.Any(e =>
            e.Kind == "ELITE_MONSTER_KILL" && Math.Abs(e.Time - death.Time) <= 30000 && HasCoordinates(e.X, e.Y) &&
            Math.Pow((double)e.X!.Value - death.X!.Value, 2) + Math.Pow((double)e.Y!.Value - death.Y!.Value, 2) <= FightRadius * FightRadius);
        if (fight is not null)
        {
            tags.Add("团战阵亡");
            details.Add($"所属团战 {Clock(fight[0].Time)}–{Clock(fight[^1].Time)} · {Exchanges(fight, members)}");
        }
        if (nearbyMonster)
        {
            tags.Add("资源争夺附近");
        }
        if (rift && death.Time < 14 * Minute && fight is null && !nearbyMonster)
        {
            if (opponents == 1 && death.Actor > 0 && death.Assists.Length == 0)
            {
                tags.Add("对线期单杀");
            }
            else if (opponents >= 2)
            {
                tags.Add("疑似被抓");
            }
        }
        if (knownSide && mapSize > 0 && HasCoordinates(death.X, death.Y) && death.X <= mapSize && death.Y <= mapSize &&
            NearbyAllies(data, death, player, members) is int allies)
        {
            if (allies == 0)
            {
                tags.Add("疑似孤立");
            }
            if (opponents > allies + 1)
            {
                tags.Add("疑似少打多");
            }
            details.Add($"2500 码内估计有 {allies} 名队友 · 敌方直接参与 {opponents} 人");
        }
        if (tags.Count == 0)
        {
            tags.Add(opponents > 1 ? "多人参与" : opponents == 1 ? "单人参与" : "来源未明");
        }
        var changes = new List<string>();
        var lost = 0;
        foreach (var e in data.Events.Where(e => e.Time > death.Time && e.Time - death.Time <= Minute &&
            e.Kind is "ELITE_MONSTER_KILL" or "BUILDING_KILL" or "TURRET_PLATE_DESTROYED"))
        {
            var winner = ObjectiveWinner(e, members);
            var outcome = !knownSide || winner == 0 ? "归属未知 " : winner == player.TeamId ? "取得" : "丢失";
            if (knownSide && winner != 0 && winner != player.TeamId)
            {
                lost += e.Detail is "BARON_NASHOR" or "ELDER_DRAGON" ? 3 : 1;
            }
            changes.Add($"{Clock(e.Time)} {outcome}{Lane(e.Lane)}{Objective(e)}");
        }
        details.Add("随后 60 秒 · " + (changes.Count == 0 ? "未记录资源变动" : string.Join("、", changes)));
        return row with
        {
            Importance = 2 * lost + (fight is null ? 0 : 1),
            Death = new DeathInfo(number, tags[0], death.X, death.Y, mapSize),
            Text = $"#{number} {string.Join(" · ", tags)}　{row.Text}",
            Detail = string.Join("\n", details)
        };
    }

    private static int? NearbyAllies(MatchTimeline data, TimelineEvent death, MatchPlayer player, Dictionary<int, MatchPlayer> members)
    {
        // 分钟帧只能近似位置。缺少任一队友或采样跨越缺口时，不能据此判定孤立或人数劣势。
        var before = data.Frames.LastOrDefault(f => f.Time <= death.Time);
        var after = data.Frames.FirstOrDefault(f => f.Time >= death.Time);
        var allies = members.Where(m => m.Value.TeamId == player.TeamId && m.Key != death.Victim).ToArray();
        const int expectedAllies = 4;
        if (before is null || after is null || after.Time - before.Time > Minute || allies.Length != expectedAllies)
        {
            return null;
        }
        var fraction = after.Time == before.Time ? 0 : (double)(death.Time - before.Time) / (after.Time - before.Time);
        var count = 0;
        foreach (var ally in allies)
        {
            if (!before.Players.TryGetValue(ally.Key, out var a) || !after.Players.TryGetValue(ally.Key, out var b) ||
                !HasCoordinates(a.X, a.Y) || !HasCoordinates(b.X, b.Y))
            {
                return null;
            }
            var dx = a.X!.Value + (b.X!.Value - a.X.Value) * fraction - death.X!.Value;
            var dy = a.Y!.Value + (b.Y!.Value - a.Y.Value) * fraction - death.Y!.Value;
            if (dx * dx + dy * dy <= FightRadius * FightRadius)
            {
                count++;
            }
        }
        return count;
    }
}

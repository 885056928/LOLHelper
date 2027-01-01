using LCU_API;

namespace Main.Diagnostics;

internal static class TimelineDemo
{
    internal static MatchTimeline Create(MatchRecord match)
    {
        // 演示帧只用于离线界面与自检，既不写入战绩库，也不发送给模型。
        var frames = new List<TimelineFrame>();
        for (var minute = 0; minute <= match.DurationSeconds / 60; minute++)
        {
            var trend = minute switch
            {
                < 7 => minute * 24,
                < 12 => 150 - (minute - 6) * 120,
                < 19 => -450 + (minute - 11) * 157,
                < 24 => 650 - (minute - 18) * 235,
                _ => -525 + (minute - 23) * (match.Win == true ? 240 : -70)
            };
            var players = new Dictionary<int, TimelinePlayer>();
            for (var id = 1; id <= 10; id++)
            {
                var gold = 500 + (330 + id % 5 * 20) * minute + (id <= 5 ? trend : 0);
                players.Add(id, new TimelinePlayer(gold, 500 * minute + id * 10, minute * 6 + id));
            }
            frames.Add(new TimelineFrame(minute * 60000, players));
        }
        TimelineEvent[] events =
        [
            new(8000, "ITEM_PURCHASED", 1) { Item = 1056 },
            new(18000, "SKILL_LEVEL_UP", 1) { Skill = 1 },
            new(82000, "SKILL_LEVEL_UP", 1) { Skill = 3 },
            new(158000, "WARD_PLACED", 1),
            new(281000, "ITEM_PURCHASED", 1) { Item = 3020 },
            new(379000, "CHAMPION_KILL", 1) { Victim = 6, Assists = [2], X = 7330, Y = 7600 },
            new(583000, "CHAMPION_KILL", 7) { Victim = 2, Assists = [6, 8], X = 8850, Y = 5200 },
            new(591000, "CHAMPION_KILL", 6) { Victim = 1, Assists = [7], X = 9300, Y = 4900 },
            new(596000, "CHAMPION_KILL", 3) { Victim = 7, Assists = [5], X = 9100, Y = 5050 },
            new(620000, "ELITE_MONSTER_KILL", 8) { Detail = "FIRE_DRAGON", Team = 200, X = 9866, Y = 4414 },
            new(820000, "ITEM_PURCHASED", 1) { Item = 3118 },
            new(916000, "BUILDING_KILL", 1) { Team = 200, Lane = "MID_LANE", Detail = "TOWER_BUILDING" },
            new(1230000, "CHAMPION_KILL", 9) { Victim = 1, X = 5200, Y = 11100 },
            new(1260000, "ELITE_MONSTER_KILL", 7) { Team = 200, Detail = "BARON_NASHOR", X = 5007, Y = 10471 }
        ];
        var lanes = new[] { "MIDDLE", "JUNGLE", "UTILITY", "BOTTOM", "TOP" };
        var sample = events.Where(x => x.Time <= match.DurationSeconds * 1000);
        if (match.QueueId is 450 or 2400)
        {
            sample = sample.Where(x => x.Kind is not ("WARD_PLACED" or "ELITE_MONSTER_KILL"));
        }
        return new MatchTimeline(match.GameId, "", true, frames, sample.ToArray(),
            Enumerable.Range(1, 10).ToDictionary(x => x, x => lanes[(x - 1) % 5])) { Notice = "演示数据" };
    }
}

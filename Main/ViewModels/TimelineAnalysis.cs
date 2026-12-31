using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed record GoldPoint(int Time, long Blue, long Red)
{
    public long Gap => Blue - Red;
    public string Label => $"{TimelineAnalysis.Clock(Time)}    蓝方 {Blue:N0}    红方 {Red:N0}    差值 {Gap:+#,0;-#,0;0}";
}

public sealed record ReviewEvent(int Time, string Category, string Text, string Detail = "", int ItemId = 0, bool Related = false)
{
    public string Stamp => TimelineAnalysis.Clock(Time);
}

/// <summary>仅使用本局实测帧，分路、经济或坐标缺失时不从最终战绩倒推。</summary>
internal static class TimelineAnalysis
{
    internal const int Minute = 60000;

    internal static string Clock(int time)
    {
        return $"{time / Minute:00}:{time / 1000 % 60:00}";
    }

    internal static IReadOnlyList<GoldPoint> Economy(MatchTimeline timeline, IReadOnlyList<MatchPlayer> players)
    {
        var blue = players.Where(p => p.TeamId == 100).ToArray();
        var red = players.Where(p => p.TeamId == 200).ToArray();
        var points = new List<GoldPoint>();
        if (blue.Length == 0 || red.Length == 0 || blue.Length + red.Length != players.Count ||
            players.Any(p => p.ParticipantId is not > 0) || players.Select(p => p.ParticipantId).Distinct().Count() != players.Count)
        {
            return points;
        }
        foreach (var frame in timeline.Frames)
        {
            if (frame.Players.Count != players.Count ||
                players.Any(p => !frame.Players.TryGetValue(p.ParticipantId!.Value, out var value) || value.Gold is null))
            {
                continue;
            }
            long Gold(MatchPlayer player)
            {
                return frame.Players[player.ParticipantId!.Value].Gold!.Value;
            }
            points.Add(new GoldPoint(frame.Time, blue.Sum(Gold), red.Sum(Gold)));
        }
        return points;
    }

    internal static IReadOnlyList<ReviewEvent> Analyze(MatchTimeline timeline, IReadOnlyList<MatchPlayer> players,
        MatchPlayer focus, IReadOnlyList<GoldPoint> gold)
    {
        var result = new List<ReviewEvent>();
        var members = players.Where(p => p.ParticipantId > 0).ToDictionary(p => p.ParticipantId!.Value);
        var selected = focus.ParticipantId ?? -1;
        string Name(int id)
        {
            if (!members.TryGetValue(id, out var player))
            {
                return id > 0 ? $"参与者 {id}" : "其他来源";
            }
            var side = player.TeamId switch { 100 => "蓝", 200 => "红", _ => "队伍未知" };
            return $"{side}·{Champion(player)}";
        }

        var purchases = new List<TimelineEvent>();
        var kills = new List<TimelineEvent>();
        var resources = new List<ReviewEvent>();
        foreach (var e in timeline.Events)
        {
            var mine = e.Actor == selected;
            switch (e.Kind)
            {
                case "CHAMPION_KILL":
                    kills.Add(e);
                    var assist = e.Assists.Length > 0 ? "助攻 " + string.Join("、", e.Assists.Select(Name)) : "";
                    var place = e.X is int x && e.Y is int y ? DeathLocation(x, y, focus.Record.QueueId) : "位置未提供";
                    var action = e.Victim == selected ? "阵亡" : mine ? "击杀" : e.Assists.Contains(selected) ? "助攻" : "击杀";
                    result.Add(new ReviewEvent(e.Time, action, $"{Name(e.Actor)} 击杀 {Name(e.Victim)}",
                        (place + "    " + assist).TrimEnd(), Related: mine || e.Victim == selected || e.Assists.Contains(selected)));
                    break;
                case "ELITE_MONSTER_KILL":
                case "BUILDING_KILL":
                case "TURRET_PLATE_DESTROYED":
                    var objective = Objective(e);
                    var side = e.Team switch { 100 => "蓝方", 200 => "红方", _ => "" };
                    // 建筑事件的 teamId 属于被摧毁方，野怪的 killerTeamId 属于获得方。
                    var text = e.Kind == "ELITE_MONSTER_KILL" ? $"{side}取得{objective}" :
                        $"{side}{Lane(e.Lane)}{objective}被摧毁";
                    var resource = new ReviewEvent(e.Time, "资源", text, e.Actor > 0 ? Name(e.Actor) : "",
                        Related: mine || e.Assists.Contains(selected));
                    resources.Add(resource);
                    result.Add(resource);
                    break;
                case "ITEM_PURCHASED" or "ITEM_SOLD" or "ITEM_DESTROYED" when mine && e.Item > 0:
                    purchases.Add(e);
                    break;
                case "ITEM_UNDO" when mine:
                    // 撤销只回退最近一笔相同物品的对应操作，不误删重复购买的消耗品。
                    var undo = purchases.FindLastIndex(x => x.Kind == "ITEM_PURCHASED" && x.Item == e.Before ||
                        x.Kind == "ITEM_SOLD" && x.Item == e.After);
                    if (undo >= 0)
                    {
                        purchases.RemoveAt(undo);
                    }
                    break;
                case "SKILL_LEVEL_UP" when mine && e.Skill is >= 1 and <= 4:
                    result.Add(new ReviewEvent(e.Time, "加点", "QWER"[e.Skill - 1].ToString(), Related: true));
                    break;
                case "LEVEL_UP" when mine && e.Detail.Length > 0:
                    result.Add(new ReviewEvent(e.Time, "等级", $"升至 {e.Detail} 级", Related: true));
                    break;
                case "GAME_END":
                    result.Add(new ReviewEvent(e.Time, "结束", e.Team switch { 100 => "蓝方获胜", 200 => "红方获胜", _ => "对局结束" }));
                    break;
                case "WARD_PLACED" or "WARD_KILL" when mine:
                    result.Add(new ReviewEvent(e.Time, "视野", e.Kind == "WARD_PLACED" ? "放置守卫" : "排除守卫", Related: true));
                    break;
            }
        }
        foreach (var item in purchases)
        {
            var name = GameIconCatalog.Find("items", item.Item)?.Name ?? $"装备 {item.Item}";
            var action = item.Kind switch { "ITEM_SOLD" => "卖出", "ITEM_DESTROYED" => "消耗或合成", _ => "购买" };
            result.Add(new ReviewEvent(item.Time, "装备", $"{action} · {name}", ItemId: item.Item, Related: true));
        }
        AddFights(result, kills, resources, members, selected);
        AddTurns(result, gold, kills, resources, members);
        AddLane(result, timeline, focus, players);
        return result.OrderBy(x => x.Time).ToArray();
    }

    internal static string Champion(MatchPlayer player)
    {
        return GameIconCatalog.ChampionName(player.Record.ChampionId, $"英雄 {player.Record.ChampionId}");
    }

    private static string DeathLocation(int x, int y, int queue)
    {
        // 区域只作方位提示，原始坐标始终保留，其他地图不套用峡谷尺度。
        var region = "";
        if (queue is 450 or 2400)
        {
            var progress = ((double)x + y) / (2 * 12800);
            region = progress switch
            {
                < 0.12 => "蓝方基地", < 0.3 => "蓝方塔区", < 0.5 => "蓝方半桥",
                < 0.7 => "红方半桥", < 0.88 => "红方塔区", _ => "红方基地"
            };
        }
        else if (queue is 400 or 420 or 430 or 440 or 480 or 490 or 700)
        {
            const int river = 14800;
            var sum = (long)x + y;
            region = (x, y) switch
            {
                _ when Math.Pow(x - 9866d, 2) + Math.Pow(y - 4414d, 2) <= 1000 * 1000 => "小龙坑",
                _ when Math.Pow(x - 5007d, 2) + Math.Pow(y - 10471d, 2) <= 1000 * 1000 => "大龙坑",
                (<= 3000, <= 3000) => "蓝方基地",
                (>= 11800, >= 11800) => "红方基地",
                (<= 2000, _) or (_, >= 12800) => "上路",
                (_, <= 2000) or (>= 12800, _) => "下路",
                _ when Math.Abs(x - y) <= 1300 => "中路",
                _ when Math.Abs(sum - river) <= 1300 => x < y ? "上半河道" : "下半河道",
                _ => sum < river ? "蓝方野区" : "红方野区"
            };
        }
        return (region.Length > 0 ? $"约在{region} · " : "") + $"阵亡坐标 ({x}, {y})";
    }

    private static string Lane(string lane)
    {
        return lane switch
        {
            "TOP" or "TOP_LANE" => "上路", "MID_LANE" or "MIDDLE" => "中路", "BOTTOM" or "BOT_LANE" => "下路",
            "JUNGLE" => "打野", "UTILITY" => "辅助", _ => ""
        };
    }

    private static string Objective(TimelineEvent e)
    {
        if (e.Kind == "TURRET_PLATE_DESTROYED")
        {
            return "镀层";
        }
        return e.Detail switch
        {
            "BARON_NASHOR" => "纳什男爵", "RIFTHERALD" => "峡谷先锋", "HORDE" => "虚空巢虫", "ATAKHAN" => "厄塔汗",
            "FIRE_DRAGON" => "炼狱亚龙", "WATER_DRAGON" => "海洋亚龙", "AIR_DRAGON" => "云端亚龙",
            "EARTH_DRAGON" => "山脉亚龙", "ELDER_DRAGON" => "远古巨龙", "CHEMTECH_DRAGON" => "炼金科技亚龙",
            "HEXTECH_DRAGON" => "海克斯科技亚龙", "DRAGON" => "小龙", "TOWER_BUILDING" => "防御塔",
            "INHIBITOR_BUILDING" => "水晶", _ => e.Kind == "BUILDING_KILL" ? "建筑" : "史诗野怪"
        };
    }

    private static void AddLane(List<ReviewEvent> rows, MatchTimeline data, MatchPlayer player, IReadOnlyList<MatchPlayer> players)
    {
        if (player.ParticipantId is not int id || !data.Positions.TryGetValue(id, out var lane) ||
            player.Record.QueueId is not (400 or 420 or 430 or 440 or 480 or 490 or 700))
        {
            return;
        }
        var pair = players.Where(p => p.TeamId > 0 && p.ParticipantId is int n && data.Positions.GetValueOrDefault(n) == lane).ToArray();
        if (pair.Length != 2 || pair[0].TeamId == pair[1].TeamId || !pair.Contains(player))
        {
            return;
        }
        var opponent = pair.First(p => p.TeamId != player.TeamId);
        foreach (var frame in data.Frames.Where(f => f.Time == 5 * Minute || f.Time == 10 * Minute || f.Time == 14 * Minute))
        {
            if (!frame.Players.TryGetValue(id, out var me) || !frame.Players.TryGetValue(opponent.ParticipantId!.Value, out var them))
            {
                continue;
            }
            var differences = new List<string>();
            void Compare(string label, int? own, int? other)
            {
                if (own.HasValue && other.HasValue)
                {
                    differences.Add($"{label} {own.Value - other.Value:+0;-0;0}");
                }
            }
            Compare("经济", me.Gold, them.Gold);
            Compare("经验", me.Experience, them.Experience);
            Compare("补刀", me.Minions, them.Minions);
            if (differences.Count > 0)
            {
                rows.Add(new ReviewEvent(frame.Time, "对线", $"{Lane(lane)}对位 · {Champion(opponent)}",
                    string.Join("    ", differences), Related: true));
            }
        }
    }

    private static void AddFights(List<ReviewEvent> rows, List<TimelineEvent> kills, List<ReviewEvent> resources,
        Dictionary<int, MatchPlayer> members, int selected)
    {
        // 相邻击杀间隔不超过 20 秒，且距当前交战中心不超过 2500 码。没有坐标时不把异地击杀合成团战。
        const int maxGap = 20000;
        const int radius = 2500;
        var fight = new List<TimelineEvent>();
        foreach (var kill in kills.Where(k => k.X.HasValue && k.Y.HasValue))
        {
            if (fight.Count > 0)
            {
                var dx = kill.X!.Value - fight.Average(k => (double)k.X!.Value);
                var dy = kill.Y!.Value - fight.Average(k => (double)k.Y!.Value);
                if (kill.Time - fight[^1].Time > maxGap || dx * dx + dy * dy > radius * radius)
                {
                    Finish();
                    fight.Clear();
                }
            }
            fight.Add(kill);
        }
        Finish();

        void Finish()
        {
            if (fight.Count < 3)
            {
                return;
            }
            var end = fight[^1].Time;
            var involved = fight.Any(x => x.Actor == selected || x.Victim == selected || x.Assists.Contains(selected));
            var after = resources.Where(r => r.Time > end && r.Time - end <= 90000).Select(r => r.Text);
            var note = involved ? "有击杀、助攻或阵亡记录" : "无直接参战记录";
            rows.Add(new ReviewEvent(fight[0].Time, "团战", $"至 {Clock(end)} · {Exchanges(fight, members)}",
                string.Join("    ", new[] { note }.Concat(after.Select(x => "战后 " + x))), Related: involved));
        }
    }

    private static void AddTurns(List<ReviewEvent> rows, IReadOnlyList<GoldPoint> points, List<TimelineEvent> kills,
        List<ReviewEvent> resources, Dictionary<int, MatchPlayer> members)
    {
        // 只比较确实相隔两分钟的采样，最多选三段互不重叠、经济差变化至少 1500 的区间。
        var byTime = points.ToDictionary(p => p.Time);
        var windows = points.Where(p => byTime.ContainsKey(p.Time + 2 * Minute))
            .Select(p => (Start: p, End: byTime[p.Time + 2 * Minute]))
            .OrderByDescending(w => Math.Abs(w.End.Gap - w.Start.Gap));
        var used = new List<int>();
        foreach (var (start, end) in windows)
        {
            var swing = end.Gap - start.Gap;
            if (used.Count >= 3 || Math.Abs(swing) < 1500)
            {
                break;
            }
            if (used.Any(x => Math.Abs(start.Time - x) < 2 * Minute))
            {
                continue;
            }
            used.Add(start.Time);
            var detail = Exchanges(kills.Where(k => k.Time > start.Time && k.Time <= end.Time), members);
            var objectives = resources.Where(r => r.Time > start.Time && r.Time <= end.Time).Select(r => r.Text);
            rows.Add(new ReviewEvent(start.Time, "转折", $"至 {Clock(end.Time)} · {(swing > 0 ? "蓝方" : "红方")}相对经济提升 {Math.Abs(swing):N0}",
                string.Join("    ", new[] { detail }.Concat(objectives))));
        }
    }

    private static string Exchanges(IEnumerable<TimelineEvent> events, Dictionary<int, MatchPlayer> members)
    {
        var teams = events.Select(e => members.GetValueOrDefault(e.Victim)?.TeamId).ToArray();
        return teams.Any(t => t is not (100 or 200)) ? $"共 {teams.Length} 次阵亡" :
            $"蓝方阵亡 {teams.Count(t => t == 100)} · 红方阵亡 {teams.Count(t => t == 200)}";
    }
}

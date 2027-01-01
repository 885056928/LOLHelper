using LCU_API;

namespace Main.ViewModels;

internal sealed record ScorePart(string Name, double Value, int Weight, string Metrics)
{
    public string Label => $"{Name} {Value:0.#}";
}

public sealed partial class MatchStatsViewModel
{
    #region 方法
    internal static Dictionary<MatchPlayer, PlayerScore> ReviewScores(IReadOnlyList<MatchTeamViewModel> teams,
        MatchTimeline? timeline, AssistantSettings settings, bool byPosition)
    {
        var scores = new Dictionary<MatchPlayer, PlayerScore>(ReferenceEqualityComparer.Instance);
        var players = teams.SelectMany(t => t.Players).ToArray();
        var aram = players.FirstOrDefault()?.Record.QueueId is 450 or 2400;
        // 整局使用同一比较方法，避免将对位分和原有队内分放在一起评选 MVP。
        if (!byPosition || timeline is null || !CanCompare(teams, timeline, aram))
        {
            ScoreTeams(teams, CreateWeights(aram ? settings.AramWeights : settings.RiftWeights), scores);
            return scores;
        }

        var members = players.ToDictionary(p => p.ParticipantId!.Value);
        var laneFrame = aram ? null : timeline.Frames.Last(f => LaneSample(f, players));
        var fights = TimelineAnalysis.FindFights(timeline);
        var objectives = timeline.Events.Where(e => e.Kind is "ELITE_MONSTER_KILL" or "BUILDING_KILL").ToArray();
        double? Participation(MatchPlayer p)
        {
            return p.HasKills && p.HasAssists ? (double)p.Record.Kills + p.Record.Assists : null;
        }
        double? Fighting(MatchPlayer p)
        {
            return fights.Count == 0 ? null : fights.Count(group =>
                group.Any(e => e.Actor == p.ParticipantId || e.Assists.Contains(p.ParticipantId!.Value)));
        }
        double? Resources(MatchPlayer p)
        {
            return objectives.Length == 0 ? null : objectives.Count(e => TimelineAnalysis.ObjectiveWinner(e, members) == p.TeamId &&
                (e.Actor == p.ParticipantId || e.Assists.Contains(p.ParticipantId!.Value)));
        }

        foreach (var team in teams)
        {
            var group = team.Players;
            for (var index = 0; index < group.Count; index++)
            {
                var player = group[index];
                var lane = aram ? "" : TimelineAnalysis.Position(timeline, player);
                var opponent = aram ? null : players.Single(p => p.TeamId != player.TeamId && TimelineAnalysis.Position(timeline, p) == lane);
                var parts = new List<ScorePart>();
                // 同位置双方按相对差比较，避免用全队补刀或输出均值评价辅助。大乱斗沿用本队标准化。
                void Add(string name, int weight, string metrics, params Func<MatchPlayer, double?>[] selectors)
                {
                    if (weight == 0)
                    {
                        return;
                    }
                    var values = new List<double>();
                    foreach (var select in selectors)
                    {
                        if (opponent is null)
                        {
                            var z = Standardize(group.Select(select).ToArray());
                            if (z is not null)
                            {
                                values.Add(Math.Clamp(50 + 20 * z[index], 0, 100));
                            }
                        }
                        else if (select(player) is double own && select(opponent) is double other && Math.Abs(own) + Math.Abs(other) > 0)
                        {
                            values.Add(50 + 50 * (own - other) / (Math.Abs(own) + Math.Abs(other)));
                        }
                    }
                    if (values.Count > 0)
                    {
                        parts.Add(new ScorePart(name, values.Average(), weight, metrics));
                    }
                }

                if (aram)
                {
                    Add("团战", 45, "击杀助攻、团战击杀或助攻场次、英雄伤害", Participation, Fighting, p => p.DamageToChampions);
                    Add("生存", 30, "较少阵亡、承伤", p => p.HasDeaths ? -p.Record.Deaths : null, p => p.DamageTaken);
                    Add("发育", 25, "伤害与金币比", p => p.GoldEarned > 0 ? (double?)p.DamageToChampions / p.GoldEarned : null);
                }
                else
                {
                    // 顺序为对线、发育、团战、资源、生存、支援。权重只用于本局复盘，不覆盖用户保存的基础权重。
                    var (laning, growth, combat, objective, survival, support) = lane switch
                    {
                        "TOP" => (30, 15, 15, 20, 20, 0),
                        "JUNGLE" => (10, 15, 20, 30, 10, 15),
                        "MIDDLE" => (25, 15, 25, 10, 10, 15),
                        "BOTTOM" => (20, 20, 30, 10, 20, 0),
                        _ => (10, 5, 25, 10, 10, 40)
                    };
                    var frame = laneFrame!;
                    TimelinePlayer Sample(MatchPlayer p)
                    {
                        return frame.Players[p.ParticipantId!.Value];
                    }
                    Add("对线", laning, $"{TimelineAnalysis.Clock(frame.Time)} 经济、经验、补刀",
                        p => Sample(p).Gold, p => Sample(p).Experience, p => Sample(p).Minions);
                    Add("发育", growth, "终局金币、补刀", p => p.GoldEarned, p => p.HasCreepScore ? p.Record.CreepScore : null);
                    Add("团战", combat, "击杀助攻、团战击杀或助攻场次、英雄伤害", Participation, Fighting, p => p.DamageToChampions);
                    Add("资源", objective, "野怪与建筑直接参与、对塔伤害", Resources, p => p.TurretDamage);
                    Add("生存", survival, lane == "TOP" ? "较少阵亡、承伤" : "较少阵亡",
                        p => p.HasDeaths ? -p.Record.Deaths : null, p => lane == "TOP" ? p.DamageTaken : null);
                    Add("支援", support, "视野、控制时长、队友护盾", p => p.VisionScore, p => p.CrowdControlSeconds, p => p.AllyShielding);
                }
                if (parts.Count == 0)
                {
                    continue;
                }
                var total = parts.Sum(x => x.Weight);
                var score = Math.Round(parts.Sum(x => x.Value * x.Weight) / total, 1);
                var mode = aram ? "大乱斗" : TimelineAnalysis.Lane(lane);
                var basis = aram ? "大乱斗 · 队内标准化" : $"{mode} · 对位 {TimelineAnalysis.Champion(opponent!)} · 双方持平为 50 分";
                var lines = parts.Select(x => $"{x.Name} {100d * x.Weight / total:0.#}% · {x.Metrics}");
                scores[player] = new PlayerScore(score, "", basis + "\n" + string.Join("\n", lines)) { Mode = mode, Parts = parts };
            }
        }
        AssignAwards(teams, scores);
        return scores;
    }

    private static bool LaneSample(TimelineFrame frame, IReadOnlyList<MatchPlayer> players)
    {
        return frame.Time is 5 * TimelineAnalysis.Minute or 10 * TimelineAnalysis.Minute or 14 * TimelineAnalysis.Minute &&
            players.All(p => frame.Players.TryGetValue(p.ParticipantId!.Value, out var sample) && sample.Gold > 0);
    }

    private static bool CanCompare(IReadOnlyList<MatchTeamViewModel> teams, MatchTimeline timeline, bool aram)
    {
        var players = teams.SelectMany(t => t.Players).ToArray();
        if (teams.Count != 2 || teams.Any(t => t.Players.Count != 5) || players.Any(p => p.TeamId is not (100 or 200) || p.ParticipantId is not > 0) ||
            players.Select(p => p.ParticipantId).Distinct().Count() != players.Length)
        {
            return false;
        }
        if (aram)
        {
            return timeline.Events.Any(e => e.Kind == "CHAMPION_KILL");
        }
        return players.All(p => p.Record.HasLanes) && timeline.Frames.Any(f => LaneSample(f, players)) &&
            teams.All(t => t.Players.Select(p => TimelineAnalysis.Position(timeline, p)).ToHashSet()
                .SetEquals(["TOP", "JUNGLE", "MIDDLE", "BOTTOM", "UTILITY"]));
    }
    #endregion
}

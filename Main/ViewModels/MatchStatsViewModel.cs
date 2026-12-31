using LCU_API;

namespace Main.ViewModels;

public sealed record ContributionRow(MatchPlayer Player, string Participation, string DamageShare, string GoldShare,
    string Value, double BarWidth, PlayerNotebookViewModel? Notebook)
{
    public bool CanEdit => Notebook is not null;
    public string Score { get; init; } = "—";
    public string Award { get; init; } = "";
    public string ScoreHint { get; init; } = "";
}

public sealed record ContributionTeam(MatchTeamViewModel Team, IReadOnlyList<ContributionRow> Rows);

public sealed partial class MatchStatsViewModel : ObservableObject
{
    public MatchStatsViewModel(MatchDetailsViewModel details)
    {
        _details = details;
        ResetWeightsCommand = new RelayCommand(ResetWeights);
        LoadWeights(_details.SettingsOwner?.Preferences ?? AssistantSettings.Defaults);
    }

    #region 属性
    private readonly MatchDetailsViewModel _details;
    private string _metric = "英雄伤害";
    public string Title => _details.Title;
    public IReadOnlyList<string> Metrics { get; } =
        ["英雄伤害", "承伤", "金币", "治疗", "队友护盾", "视野", "对塔伤害", "控制秒数", "分均伤害", "分均经济", "分均补刀", "伤害/金币", "综合评分"];
    public string Metric
    {
        get => _metric;
        set
        {
            if (value is not null && Set(ref _metric, value))
            {
                UpdateChart();
            }
        }
    }
    public IReadOnlyList<ContributionTeam> Teams { get; private set; } = [];
    public string Legend { get; private set; } = "";
    #endregion

    #region 命令
    #endregion

    #region 方法
    private void UpdateChart()
    {
        // 两队使用同一标尺。个人占比只在本队分母完整且非零时展示。
        var maximum = _details.Players.Select(MetricValue).DefaultIfEmpty().Max();
        var teams = new List<ContributionTeam>();
        foreach (var team in _details.Teams)
        {
            var members = team.Players;
            var totals = TeamTotals(team);
            var rows = new List<ContributionRow>();
            foreach (var player in members.OrderByDescending(MetricValue))
            {
                var value = MetricValue(player);
                var title = value?.ToString(Metric.StartsWith("分均") || Metric is "伤害/金币" or "综合评分" ? "0.##" : "N0") ?? "—";
                rows.Add(new ContributionRow(player,
                    Participation(player, totals.Kills),
                    Share(player.DamageToChampions, totals.Damage), Share(player.GoldEarned, totals.Gold),
                    title, maximum > 0 && value.HasValue ? value.Value / maximum.Value : 0,
                    _details.CreateNotebook(player))
                {
                    Score = _scores.TryGetValue(player, out var score) ? score.Value.ToString("0.0") : "—",
                    Award = score?.Award ?? "",
                    ScoreHint = score?.Hint ?? "本队可比较的数据不足或所有有效权重为零"
                });
            }
            teams.Add(new ContributionTeam(team, rows));
        }
        Teams = teams;
        Legend = maximum.HasValue ? $"按{Metric}降序 · 全场同一刻度" : $"本场未提供可用的{Metric}数据";
        OnPropertyChanged(nameof(Teams));
        OnPropertyChanged(nameof(Legend));
    }

    internal static (long Kills, long Damage, long? Gold) TeamTotals(MatchTeamViewModel team)
    {
        var members = team.Players;
        var knownTeam = members.All(p => p.TeamId > 0);
        var kills = knownTeam && members.All(p => p.HasKills) ? members.Sum(p => (long)p.Record.Kills) : 0;
        var damage = knownTeam && members.All(p => p.DamageToChampions.HasValue)
            ? members.Sum(p => (long)p.DamageToChampions!.Value) : 0;
        return (kills, damage, knownTeam ? team.GoldEarned : null);
    }

    internal static string Participation(MatchPlayer player, long kills)
    {
        return player.HasAssists ? Share((long)player.Record.Kills + player.Record.Assists, kills) : "—";
    }

    internal static string Share(long? value, long? total)
    {
        if (total is not > 0 || value is null || value > total)
        {
            return "—";
        }
        return $"{value * 100d / total:0.#}%";
    }

    private double? MetricValue(MatchPlayer player)
    {
        var record = player.Record;
        var minutes = record.DurationSeconds / 60d;
        return Metric switch
        {
            "综合评分" => _scores.TryGetValue(player, out var score) ? score.Value : null,
            "英雄伤害" => player.DamageToChampions,
            "承伤" => player.DamageTaken,
            "金币" => player.GoldEarned,
            "治疗" => player.TotalHeal,
            "队友护盾" => player.AllyShielding,
            "视野" => player.VisionScore,
            "对塔伤害" => player.TurretDamage,
            "控制秒数" => player.CrowdControlSeconds,
            "分均伤害" when minutes > 0 => player.DamageToChampions / minutes,
            "分均经济" when minutes > 0 => player.GoldEarned / minutes,
            "分均补刀" when minutes > 0 && player.HasCreepScore => record.CreepScore / minutes,
            "伤害/金币" when player.GoldEarned > 0 => (double?)player.DamageToChampions / player.GoldEarned,
            _ => null
        };
    }
    #endregion
}

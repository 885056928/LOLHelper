using System.Windows.Input;
using LCU_API;

namespace Main.ViewModels;

public sealed class ScoreWeight : ObservableObject
{
    internal ScoreWeight(string name, int value, Action? changed, params Func<MatchPlayer, double?>[] metrics)
    {
        Name = name;
        _value = value;
        _changed = changed;
        Metrics = metrics;
    }

    #region 属性
    private readonly Action? _changed;
    private int _value;
    internal IReadOnlyList<Func<MatchPlayer, double?>> Metrics { get; }
    public string Name { get; }
    public int Value
    {
        get => _value;
        set
        {
            if (Set(ref _value, Math.Clamp(value, 0, 100)))
            {
                _changed?.Invoke();
            }
        }
    }
    #endregion

    #region 命令
    #endregion

    #region 方法
    #endregion
}

public sealed partial class MatchStatsViewModel
{
    #region 属性
    internal sealed record PlayerScore(double Value, string Award, string Hint)
    {
        public string Mode { get; init; } = "基础";
        public IReadOnlyList<ScorePart> Parts { get; init; } = [];
    }
    private readonly Dictionary<MatchPlayer, PlayerScore> _scores = new(ReferenceEqualityComparer.Instance);
    public IReadOnlyList<ScoreWeight> Weights { get; private set; } = [];
    private bool IsAram => _details.Players.FirstOrDefault()?.Record.QueueId is 450 or 2400;
    public bool CanSaveWeights => _details.SettingsOwner is not null;
    public string ScoringHint => "仅按本队终局数据比较，50 分为队内均值，每个标准差折算 20 分。参团看击杀与助攻，生存看较少阵亡，支援看控制、视野和队友护盾。\n某项有缺失或全队相同则跳过，其他权重按比例分配。胜方最高为 MVP，败方最高为 SVP。并列或胜负不明确时不授予。";
    #endregion

    #region 命令
    public ICommand ResetWeightsCommand { get; }
    #endregion

    #region 方法
    private void ResetWeights(object? parameter)
    {
        LoadWeights(AssistantSettings.Defaults);
    }

    internal async Task SaveWeightsAsync()
    {
        if (_details.SettingsOwner is { } owner)
        {
            var settings = owner.Preferences;
            var weights = Weights.Select(w => w.Value).ToArray();
            await owner.SavePreferencesAsync(IsAram ? settings with { AramWeights = weights } : settings with { RiftWeights = weights });
        }
    }

    private void LoadWeights(AssistantSettings settings)
    {
        // 两套权重分别保存，不改写历史终局数据。
        var values = IsAram ? settings.AramWeights : settings.RiftWeights;
        Weights = CreateWeights(values, CalculateScores);
        OnPropertyChanged(nameof(Weights));
        CalculateScores();
    }

    private static ScoreWeight[] CreateWeights(int[] values, Action? changed = null)
    {
        return
        [
            new ScoreWeight("参团", values[0], changed, p => p.HasKills && p.HasAssists ? (double)p.Record.Kills + p.Record.Assists : null),
            new ScoreWeight("输出", values[1], changed, p => p.DamageToChampions),
            new ScoreWeight("生存", values[2], changed, p => p.HasDeaths ? -p.Record.Deaths : null),
            new ScoreWeight("承伤", values[3], changed, p => p.DamageTaken),
            new ScoreWeight("经济", values[4], changed, p => p.GoldEarned),
            new ScoreWeight("支援", values[5], changed, p => p.CrowdControlSeconds, p => p.VisionScore, p => p.AllyShielding),
            new ScoreWeight("推塔", values[6], changed, p => p.TurretDamage)
        ];
    }

    private void CalculateScores()
    {
        _scores.Clear();
        ScoreTeams(_details.Teams, Weights, _scores);
        UpdateChart();
    }

    // 历史查询按当前保存的权重重算，与战报共用并列、缺项及胜负判定。
    internal static string PersonalAward(IReadOnlyList<MatchPlayer> players, AssistantSettings settings)
    {
        var self = players.Single(p => p.IsSelf);
        var teams = players.GroupBy(p => p.TeamId).Select(g => new MatchTeamViewModel(g.ToArray())).ToArray();
        var values = self.Record.QueueId is 450 or 2400 ? settings.AramWeights : settings.RiftWeights;
        var scores = new Dictionary<MatchPlayer, PlayerScore>(ReferenceEqualityComparer.Instance);
        ScoreTeams(teams, CreateWeights(values), scores);
        return scores.GetValueOrDefault(self)?.Award ?? "";
    }

    private static void ScoreTeams(IReadOnlyList<MatchTeamViewModel> teams, IReadOnlyList<ScoreWeight> weights,
        Dictionary<MatchPlayer, PlayerScore> scoresByPlayer)
    {
        foreach (var team in teams)
        {
            var players = team.Players;
            if (players.Count < 2 || players.Any(x => x.TeamId <= 0))
            {
                continue;
            }
            var components = new List<(ScoreWeight Weight, double[] Values)>();
            foreach (var weight in weights.Where(x => x.Value > 0))
            {
                // 同一分项内先分别标准化不同单位的指标，防止护盾数值淹没视野和控制。
                var columns = weight.Metrics.Select(metric => Standardize(players.Select(metric).ToArray())).OfType<double[]>().ToArray();
                if (columns.Length > 0)
                {
                    var values = Enumerable.Range(0, players.Count).Select(i => columns.Average(column => column[i])).ToArray();
                    components.Add((weight, values));
                }
            }
            var total = components.Sum(x => x.Weight.Value);
            if (total == 0)
            {
                continue;
            }
            var scores = new double[players.Count];
            for (var i = 0; i < players.Count; i++)
            {
                var weighted = components.Sum(x => x.Values[i] * x.Weight.Value) / total;
                scores[i] = Math.Round(Math.Clamp(50 + 20 * weighted, 0, 100), 1);
            }
            for (var i = 0; i < players.Count; i++)
            {
                var lines = components.Select(x =>
                    $"{x.Weight.Name}  {100d * x.Weight.Value / total:0.#}%    {20 * x.Values[i] * x.Weight.Value / total:+0.0;-0.0;0.0} 分");
                var hint = "队内基准 50 分 · 有效权重与加减分\n" + string.Join("\n", lines);
                scoresByPlayer[players[i]] = new PlayerScore(scores[i], "", hint);
            }
        }
        AssignAwards(teams, scoresByPlayer);
    }

    private static void AssignAwards(IReadOnlyList<MatchTeamViewModel> teams, Dictionary<MatchPlayer, PlayerScore> scores)
    {
        if (teams.Count != 2 || teams[0].Players.Count != teams[1].Players.Count ||
            !teams.Any(x => x.Win == true) || !teams.Any(x => x.Win == false) ||
            teams.Any(t => t.Players.Any(p => p.TeamId <= 0)))
        {
            return;
        }
        foreach (var team in teams)
        {
            if (!team.Players.All(scores.ContainsKey))
            {
                continue;
            }
            var best = team.Players.Max(p => scores[p].Value);
            var winners = team.Players.Where(p => scores[p].Value == best).ToArray();
            if (winners.Length == 1)
            {
                var first = winners[0];
                scores[first] = scores[first] with { Award = team.Win == true ? "MVP" : "SVP" };
            }
        }
    }

    private static double[]? Standardize(double?[] values)
    {
        // 旧版本缺少的统计不作为真实零值，整队只比较每个人都提供的数据。
        if (values.Any(x => !x.HasValue))
        {
            return null;
        }
        var mean = values.Average()!.Value;
        var deviations = values.Select(x => x!.Value - mean).ToArray();
        var deviation = Math.Sqrt(deviations.Average(x => x * x));
        return deviation > 0 ? deviations.Select(x => x / deviation).ToArray() : null;
    }
    #endregion
}

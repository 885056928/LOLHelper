using System.Runtime.CompilerServices;
using System.Windows.Input;
using LCU_API;

namespace Main.ViewModels;

internal sealed record PersonalMetric(string Name, string Value, string Coverage, string? Hint = null);
public sealed record TrendPoint(MatchRecord Match, double? Value, string Label);

internal sealed class PerformanceGroup
{
    internal PerformanceGroup(string name, MatchRecord[] games, int total, int championId = 0)
    {
        Name = name;
        ChampionId = championId;
        Count = games.Length;
        Wins = games.Count(m => m.Win == true);
        Losses = games.Count(m => m.Win == false);
        var known = games.Where(HasKda).ToArray();
        Kda = known.Length == 0 ? "—" : PlayerRowViewModel.FormatKda(known);
        KdaSamples = known.Length;
        AverageKda = known.Length == 0 ? "暂无完整 KDA" :
            $"场均击杀 {known.Average(m => m.Kills):0.#}   死亡 {known.Average(m => m.Deaths):0.#}   助攻 {known.Average(m => m.Assists):0.#}";
        Hint = $"{name}   ·   占比 {(total > 0 ? Count * 100d / total : 0):0.#}%\n" +
            $"胜负 {Samples}/{Count} 局    KDA {known.Length}/{Count} 局\n{AverageKda}";
    }

    public string Name { get; }
    public int ChampionId { get; }
    public int Count { get; }
    public int Wins { get; }
    public int Losses { get; }
    public int Samples => Wins + Losses;
    public double? Rate => Samples == 0 ? null : Wins * 100d / Samples;
    public double Fraction => Rate.GetValueOrDefault() / 100;
    public string RateText => Rate.HasValue ? $"{Rate:0.#}%" : "—";
    public string Results => $"{Wins} 胜 {Losses} 负";
    public string Kda { get; }
    public int KdaSamples { get; }
    public string AverageKda { get; }
    public string Hint { get; }

    internal static bool HasKda(MatchRecord game)
    {
        return game.HasKills && game.HasDeaths && game.HasAssists;
    }
}

internal sealed partial class PersonalStatsViewModel : ObservableObject
{
    internal PersonalStatsViewModel(IEnumerable<MatchRecord> history, PlayerProfile? owner = null,
        MatchHistoryDatabase? database = null, bool demo = false, MainViewModel? main = null)
    {
        _main = main;
        _demo = demo;
        _owner = owner;
        _database = database;
        Title = demo ? "演示 · 个人数据分析" : "个人数据分析";
        _history = history.Where(x => x.GameId > 0).OrderByDescending(x => x.StartedAt)
            .ThenByDescending(x => x.GameId).DistinctBy(x => x.GameId).ToArray();
        Modes = ["全部模式", .. _history.Select(x => x.Mode).Distinct().Order()];
        Champions = new Dictionary<int, string> { [0] = "全部英雄" };
        foreach (var match in _history.Where(x => x.ChampionId > 0).DistinctBy(x => x.ChampionId).OrderBy(x => x.ChampionName))
        {
            Champions.Add(match.ChampionId, match.ChampionName);
        }
        ResetCommand = new RelayCommand(Reset);
        Rebuild();
    }

    #region 属性
    private readonly MainViewModel? _main;
    private readonly bool _demo;
    private readonly PlayerProfile? _owner;
    private readonly MatchHistoryDatabase? _database;
    private MatchRecord[] _history;
    private IReadOnlyDictionary<long, PersonalPerformance> _details = new Dictionary<long, PersonalPerformance>();
    private MatchRecord[] _games = [];
    private MatchRecord[] _dated = [];
    private PerformanceGroup[] _champions = [];
    private int _limit = 100;
    private int _mode;
    private int _champion;
    private int _minimum;
    private int _sort;
    private int _group;
    private int _rankedQueue = 420;
    private string _status = "";
    private const int RollingWindow = 10;
    private static readonly TimeSpan Beijing = TimeSpan.FromHours(8);
    private static readonly string[] Days = ["周一", "周二", "周三", "周四", "周五", "周六", "周日"];
    internal static readonly (string Code, string Name)[] Lanes =
        [("TOP", "上路"), ("JUNGLE", "打野"), ("MIDDLE", "中路"), ("BOTTOM", "下路"), ("UTILITY", "辅助")];

    public string Title { get; }
    public IReadOnlyList<string> Modes { get; }
    public Dictionary<int, string> Champions { get; }
    public Dictionary<int, string> Limits { get; } = new()
    {
        [10] = "最近 10 局", [30] = "最近 30 局", [50] = "最近 50 局", [100] = "最近 100 局", [0] = "全部场次"
    };
    public Dictionary<int, string> Minimums { get; } = new() { [0] = "全部样本", [3] = "至少 3 局", [5] = "至少 5 局", [10] = "至少 10 局" };
    public IReadOnlyList<string> Sorts { get; } = ["按场次", "按胜率"];
    public IReadOnlyList<string> Groups { get; } = ["分路", "每日", "每周", "星期", "时段"];
    public Dictionary<int, string> RankedQueues { get; } = new() { [420] = "单双排", [440] = "灵活排" };
    public int Limit { get => _limit; set => Change(ref _limit, value); }
    public int Mode { get => _mode; set => Change(ref _mode, value); }
    public int Champion { get => _champion; set => Change(ref _champion, value); }
    public int Minimum { get => _minimum; set => Change(ref _minimum, value); }
    public int Sort { get => _sort; set => Change(ref _sort, value); }
    public int Group { get => _group; set => Change(ref _group, value); }
    public int RankedQueue { get => _rankedQueue; set => Change(ref _rankedQueue, value); }

    public IReadOnlyList<PersonalMetric> Metrics { get; private set; } = [];
    public IReadOnlyList<PerformanceGroup> Heroes { get; private set; } = [];
    public IReadOnlyList<PerformanceGroup> Breakdown { get; private set; } = [];
    public IReadOnlyList<TrendPoint> Rates { get; private set; } = [];
    public IReadOnlyList<TrendPoint> Points { get; private set; } = [];
    public string Scope { get; private set; } = "";
    public string Streaks { get; private set; } = "";
    public string PointSummary { get; private set; } = "";
    public string GroupSummary { get; private set; } = "";
    public string HeroHint => Heroes.Count == 0 ? "没有符合条件的英雄记录" : "";
    public string Status { get => _status; private set => Set(ref _status, value); }
    #endregion

    #region 命令
    public ICommand ResetCommand { get; }
    #endregion

    #region 方法
    internal async Task LoadAsync(CancellationToken token)
    {
        if (_database is null || _owner is null || _history.Length == 0)
        {
            return;
        }
        Status = "正在读取本地详情…";
        var data = await _database.ReadPersonalPerformanceAsync(_owner, _history, token);
        token.ThrowIfCancellationRequested();
        if (data is null)
        {
            Status = "本地详情读取失败，仅显示战绩列表统计。";
            return;
        }
        _details = data;
        _history = _history.Select(m => data.TryGetValue(m.GameId, out var detail) ? detail.Record : m)
            .OrderByDescending(x => x.StartedAt).ThenByDescending(x => x.GameId).ToArray();
        Status = "";
        Rebuild();
    }

    private void Reset(object? parameter)
    {
        _mode = _champion = _sort = _minimum = _group = 0;
        _limit = 100;
        _rankedQueue = 420;
        foreach (var name in new[] { nameof(Mode), nameof(Champion), nameof(Sort), nameof(Minimum), nameof(Group), nameof(Limit) })
        {
            OnPropertyChanged(name);
        }
        Rebuild();
    }

    private void Change(ref int field, int value, [CallerMemberName] string? name = null)
    {
        if (value < 0 || !Set(ref field, value, name))
        {
            return;
        }
        switch (name)
        {
            case nameof(Sort):
            case nameof(Minimum):
                RankHeroes();
                break;
            case nameof(Group):
                GroupGames();
                break;
            case nameof(RankedQueue):
                BuildPoints();
                break;
            default:
                Rebuild();
                break;
        }
    }

    private void Rebuild()
    {
        // 先限定模式和英雄再截取场次。没有可信时间的旧战绩只参与总量，不进入时序统计。
        _games = _history.Where(x => (Mode == 0 || x.Mode == Modes[Mode]) && (Champion == 0 || x.ChampionId == Champion))
            .Take(Limit == 0 ? _history.Length : Limit).ToArray();
        _dated = _games.Where(m => m.StartedAt != DateTimeOffset.MinValue).ToArray();
        Scope = _games.Length == 0 ? "暂无符合条件的本地战绩" : _dated.Length == 0 ? "未提供时间" :
            $"{_dated[^1].StartedAt.ToOffset(Beijing):yyyy.MM.dd} — {_dated[0].StartedAt.ToOffset(Beijing):yyyy.MM.dd}";
        var total = new PerformanceGroup("合计", _games, _games.Length);
        var participation = _games.Select(m => _details.GetValueOrDefault(m.GameId)?.Participation).OfType<double>().ToArray();
        var averageDuration = _games.Where(m => m.DurationSeconds > 0).Select(m => m.DurationSeconds).ToArray();
        var seconds = averageDuration.Length == 0 ? 0 : (int)Math.Round(averageDuration.Average());
        var damage = _games.Select(x => x.DamageToChampions).OfType<int>().ToArray();
        var cs = _games.Where(m => m.HasCreepScore).Select(m => m.CreepScore).ToArray();
        string Coverage(int count)
        {
            return $"有效 {count} / {total.Count} 局";
        }
        Metrics =
        [
            new("对局场次", total.Count.ToString(), $"本地共 {_history.Length} 局"),
            new("胜率", total.RateText, total.Results, Coverage(total.Samples)),
            new("综合 KDA", total.Kda, Coverage(total.KdaSamples), total.AverageKda),
            new("场均补刀", cs.Length == 0 ? "—" : cs.Average().ToString("0.#"), Coverage(cs.Length)),
            new("场均时长", seconds == 0 ? "—" : $"{seconds / 60:00}:{seconds % 60:00}", Coverage(averageDuration.Length)),
            new("场均英雄伤害", damage.Length == 0 ? "—" : damage.Average().ToString("N0"), Coverage(damage.Length)),
            new("平均参团率", participation.Length == 0 ? "—" : $"{participation.Average():0.#}%", Coverage(participation.Length),
                "从已保存的队伍详情计算，缺少成员或全队零击杀的场次不计入平均值。")
        ];
        _champions = _games.Where(m => m.ChampionId > 0).GroupBy(m => m.ChampionId)
            .Select(g => new PerformanceGroup(g.First().ChampionName, g.ToArray(), total.Count, g.Key)).ToArray();
        RankHeroes();
        GroupGames();
        BuildRates();
        if (!_games.Any(m => m.QueueId == _rankedQueue))
        {
            _rankedQueue = _games.Any(m => m.QueueId == 440) ? 440 : 420;
        }
        OnPropertyChanged(nameof(RankedQueue));
        BuildPoints();
        OnPropertyChanged(nameof(Metrics));
        OnPropertyChanged(nameof(Scope));
    }

    private void RankHeroes()
    {
        var available = _champions.Where(h => h.Samples >= Minimum);
        Heroes = (Sort == 1
            ? available.OrderByDescending(h => h.Rate).ThenByDescending(h => h.Samples)
            : available.OrderByDescending(h => h.Count).ThenByDescending(h => h.Rate))
            .ThenBy(h => h.ChampionId).ToArray();
        OnPropertyChanged(nameof(Heroes));
        OnPropertyChanged(nameof(HeroHint));
    }

    private void GroupGames()
    {
        PerformanceGroup Row(string name, IEnumerable<MatchRecord> games)
        {
            return new PerformanceGroup(name, games.ToArray(), _games.Length);
        }
        DateTime Date(MatchRecord match)
        {
            return match.StartedAt.ToOffset(Beijing).DateTime;
        }
        int Weekday(MatchRecord match)
        {
            return ((int)Date(match).DayOfWeek + 6) % 7;
        }
        // 周一为一周的第一天，按周首日期分组，跨年仍属于同一周。
        Breakdown = Group switch
        {
            0 => Lanes.Select(lane => Row(lane.Name, _games.Where(m => m.HasLanes && m.TeamPosition == lane.Code))).ToArray(),
            1 => _dated.GroupBy(m => Date(m).Date).Select(g => Row(g.Key.ToString("yyyy-MM-dd"), g)).ToArray(),
            2 => _dated.GroupBy(m => Date(m).Date.AddDays(-Weekday(m))).Select(g => Row(g.Key.ToString("yyyy-MM-dd") + " 起", g)).ToArray(),
            3 => Days.Select((day, i) => Row(day, _dated.Where(m => Weekday(m) == i))).ToArray(),
            _ => Enumerable.Range(0, 6).Select(i => Row($"{4 * i:00}:00 – {4 * i + 4:00}:00",
                _dated.Where(m => Date(m).Hour / 4 == i))).ToArray()
        };
        var laned = _games.Count(m => m.HasLanes);
        GroupSummary = Group switch
        {
            0 when laned == 0 => "当前范围无峡谷对局",
            0 => $"峡谷分路已知 {Breakdown.Sum(x => x.Count)} / {laned} 局",
            _ when _dated.Length == 0 => "暂无有效对局时间",
            _ => $"北京时间   ·   {_dated.Length} / {_games.Length} 局"
        };
        OnPropertyChanged(nameof(Breakdown));
        OnPropertyChanged(nameof(GroupSummary));
    }

    private void BuildRates()
    {
        var points = new List<TrendPoint>();
        var longestWin = 0;
        var longestLoss = 0;
        var run = 0;
        var wins = 0;
        var losses = 0;
        // 从旧到新计算滚动窗口。未知结果占用一场，既不计负也不跨过它连接连胜。
        for (var i = _dated.Length - 1; i >= 0; i--)
        {
            var game = _dated[i];
            run = game.Win switch { true => Math.Max(0, run) + 1, false => Math.Min(0, run) - 1, _ => 0 };
            longestWin = Math.Max(longestWin, run);
            longestLoss = Math.Max(longestLoss, -run);
            wins += game.Win == true ? 1 : 0;
            losses += game.Win == false ? 1 : 0;
            if (i + RollingWindow < _dated.Length)
            {
                var removed = _dated[i + RollingWindow].Win;
                wins -= removed == true ? 1 : 0;
                losses -= removed == false ? 1 : 0;
            }
            double? rate = wins + losses == 0 ? null : wins * 100d / (wins + losses);
            points.Add(new TrendPoint(game, rate, rate is null ? "胜负未知" : $"{wins} 胜 {losses} 负   {rate:0.#}%"));
        }
        var current = run == 0 ? "—" : $"{Math.Abs(run)} {(run > 0 ? "胜" : "负")}";
        Streaks = longestWin + longestLoss == 0 ? "暂无可统计的连续记录" :
            $"当前连续 {current}     最长连胜 {longestWin} 局     最长连败 {longestLoss} 局";
        Rates = points;
        OnPropertyChanged(nameof(Rates));
        OnPropertyChanged(nameof(Streaks));
    }

    private void BuildPoints()
    {
        long net = 0;
        var count = 0;
        var points = new List<TrendPoint>();
        foreach (var game in _dated.Reverse().Where(m => m.QueueId == RankedQueue))
        {
            // 仅累计本队列实收的通知。缺失值留空，真实 0 LP 仍是一个有效样本。
            if (game.LeaguePointsDelta is int delta)
            {
                net += delta;
                count++;
                points.Add(new TrendPoint(game, net, $"本局 {delta:+#;-#;0} LP    累计 {net:+#;-#;0}"));
            }
            else
            {
                points.Add(new TrendPoint(game, null, "未记录胜点"));
            }
        }
        Points = points;
        PointSummary = $"已记录 {count} / {points.Count} 局     净变化 " + (count == 0 ? "—" : $"{net:+#;-#;0} LP");
        OnPropertyChanged(nameof(Points));
        OnPropertyChanged(nameof(PointSummary));
    }
    #endregion
}

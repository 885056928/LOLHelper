using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed record AugmentUsage(int First, int Second, string Name, IReadOnlyList<MatchRecord> Games)
{
    public IReadOnlyList<int> Icons => Second > 0 ? [First, Second] : [First];
    public int Wins { get; } = Games.Count(x => x.Win == true);
    public int Losses { get; } = Games.Count(x => x.Win == false);
    public int Samples => Wins + Losses;
    public double? Rate => Samples == 0 ? null : 100d * Wins / Samples;
    public string RateText => Rate.HasValue ? $"{Rate:0.#}%" : "—";
    public string Results => $"{Wins} 胜  {Losses} 负";
    public IReadOnlyList<string> PatchResults
    {
        get
        {
            // 只比较当前筛选样本内能核对补丁的场次，未知版本不并入最新一版。
            var patches = Games.GroupBy(m => AugmentStatsViewModel.PatchOf(m.GameVersion))
                .Where(g => g.Key.Length > 0).ToArray();
            if (patches.Length < 2)
            {
                return [];
            }
            return patches.Select(group =>
            {
                var row = new AugmentUsage(First, Second, Name, group.ToArray());
                return $"{group.Key}    {row.Results}    {row.RateText}";
            }).ToArray();
        }
    }
}

public sealed class AugmentStatsViewModel : ObservableObject
{
    public AugmentStatsViewModel(IEnumerable<MatchRecord> history)
    {
        _history = MayhemHistory(history);
        Patches = ["全部版本", .. _history.Select(m => PatchOf(m.GameVersion)).Where(p => p.Length > 0).Distinct()];
        Champions = new Dictionary<int, string> { [0] = "全部英雄" };
        foreach (var game in _history.Where(x => x.ChampionId > 0).DistinctBy(x => x.ChampionId).OrderBy(x => x.ChampionName))
        {
            Champions.Add(game.ChampionId, game.ChampionName);
        }
        Rebuild();
    }

    #region 属性
    private readonly MatchRecord[] _history;
    private int _champion;
    private int _patch;
    public IReadOnlyList<string> Patches { get; }
    public int Patch { get => _patch; set => ChangeFilter(ref _patch, value); }
    private int _limit;
    private int _mode;
    private int _sort;
    private int _minimum;
    private string _search = "";
    private AugmentUsage? _selected;

    public Dictionary<int, string> Champions { get; }
    public Dictionary<int, string> Limits { get; } = new() { [0] = "全部场次", [30] = "最近 30 局", [100] = "最近 100 局" };
    public Dictionary<int, string> Minimums { get; } = new() { [0] = "全部样本", [3] = "至少 3 局", [5] = "至少 5 局", [10] = "至少 10 局" };
    public IReadOnlyList<string> Modes { get; } = ["单个强化", "双强化组合"];
    public IReadOnlyList<string> Sorts { get; } = ["按场次", "按胜率"];
    public int Champion { get => _champion; set => ChangeFilter(ref _champion, value); }
    public int Limit { get => _limit; set => ChangeFilter(ref _limit, value); }
    public int Mode { get => _mode; set => ChangeFilter(ref _mode, value); }
    public int Sort { get => _sort; set => ChangeFilter(ref _sort, value); }
    public int Minimum { get => _minimum; set => ChangeFilter(ref _minimum, value); }
    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                FilterRows();
            }
        }
    }
    private AugmentUsage[] _all = [];
    public IReadOnlyList<AugmentUsage> Rows { get; private set; } = [];
    public AugmentUsage? Selected { get => _selected; set => Set(ref _selected, value); }
    public string Summary { get; private set; } = "";
    public string EmptyHint => Rows.Count > 0 ? "" : _history.Length == 0
        ? "本地尚无海克斯大乱斗战绩" : "没有符合条件的强化记录";
    #endregion

    #region 命令
    #endregion

    #region 方法
    private void ChangeFilter(ref int field, int value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (value < 0 || !Set(ref field, value, name))
        {
            return;
        }
        if (name is nameof(Minimum) or nameof(Sort))
        {
            FilterRows();
        }
        else
        {
            Rebuild();
        }
    }

    internal static MatchRecord[] MayhemHistory(IEnumerable<MatchRecord> history)
    {
        // 只取本人海克斯大乱斗，排除斗魂竞技场等也会返回强化字段的模式。
        return history.Where(x => x.QueueId == 2400 && x.GameId > 0)
            .OrderByDescending(x => x.StartedAt).DistinctBy(x => x.GameId).ToArray();
    }

    internal static string PatchOf(string version)
    {
        return Version.TryParse(version.Split('+')[0], out var parsed) ? $"{parsed.Major}.{parsed.Minor}" : "";
    }

    private void Rebuild()
    {
        var games = _history.Where(x => (Champion == 0 || x.ChampionId == Champion) &&
                (Patch == 0 || PatchOf(x.GameVersion) == Patches[Patch]))
            .Take(Limit == 0 ? _history.Length : Limit).ToArray();
        _all = CollectUsage(games, Mode == 1, out var covered);
        var wins = games.Count(x => x.Win == true);
        var known = games.Count(x => x.Win.HasValue);
        var rate = known > 0 ? $"{100d * wins / known:0.#}%" : "—";
        Summary = $"范围内 {games.Length} 局    ·    胜率 {rate}（{wins} 胜 {known - wins} 负）    ·    有{(Mode == 0 ? "强化" : "组合")}记录 {covered} 局";
        OnPropertyChanged(nameof(Summary));
        FilterRows();
    }

    // 历史统计和本局推荐共用相同的去重、组合及有效样本口径。
    internal static AugmentUsage[] CollectUsage(IEnumerable<MatchRecord> games, bool pairs, out int covered)
    {
        var usages = new Dictionary<(int First, int Second), List<MatchRecord>>();
        covered = 0;
        foreach (var game in games)
        {
            // 每局的同一强化只计一次，先排序再取两两组合，避免交换顺序产生两份样本。
            var ids = game.AugmentIds.Where(id => id > 0).Distinct().Order().ToArray();
            if (ids.Length < (pairs ? 2 : 1))
            {
                continue;
            }
            covered++;
            for (var i = 0; i < ids.Length; i++)
            {
                if (!pairs)
                {
                    AddGame(ids[i], 0, game);
                    continue;
                }
                for (var j = i + 1; j < ids.Length; j++)
                {
                    AddGame(ids[i], ids[j], game);
                }
            }
        }
        void AddGame(int first, int second, MatchRecord game)
        {
            if (!usages.TryGetValue((first, second), out var records))
            {
                records = [];
                usages.Add((first, second), records);
            }
            records.Add(game);
        }

        return usages.Select(pair => new AugmentUsage(pair.Key.First, pair.Key.Second,
            AugmentName(pair.Key.First) + (pair.Key.Second > 0 ? " + " + AugmentName(pair.Key.Second) : ""), pair.Value)).ToArray();
    }

    internal static string AugmentName(int id)
    {
        return GameIconCatalog.Find("augments", id)?.Name ?? $"强化 {id}";
    }

    private void FilterRows()
    {
        var terms = Search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var rows = _all.Where(x => x.Samples >= Minimum &&
            terms.All(term => int.TryParse(term, out var id) ? id > 0 && (id == x.First || id == x.Second)
                : x.Name.Contains(term, StringComparison.OrdinalIgnoreCase)));
        var sorted = Sort == 1 ? rows.OrderByDescending(x => x.Rate).ThenByDescending(x => x.Samples)
            : rows.OrderByDescending(x => x.Games.Count).ThenByDescending(x => x.Rate);
        Rows = sorted.ThenBy(x => x.First).ThenBy(x => x.Second).ToArray();
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(EmptyHint));
        Selected = Rows.FirstOrDefault();
    }
    #endregion
}

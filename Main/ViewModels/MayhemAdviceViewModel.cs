using System.Windows.Input;
using LCU_API;
using Main.Assets;
using Main.Overlay;

namespace Main.ViewModels;

public sealed record MayhemOption(int Id, string Name, string Tier, bool HeroPick, bool Confirmed,
    string Personal, string Champion, string Partner, AugmentUsage? Pair)
{
    public bool PairPick => Pair?.Samples >= MayhemAdviceViewModel.MinimumSamples && Pair.Rate >= MayhemAdviceViewModel.PairThreshold;
    public string Badge => Confirmed ? "已记录" : HeroPick && PairPick ? "英雄 + 搭配" : HeroPick ? "★ 英雄推荐" : PairPick ? "搭配推荐" : "";
    public string Combination => Pair is null ? "—" : $"{Partner} · {MayhemAdviceViewModel.Describe(Pair)}";
    public string Hint => $"{Name}  ·  ID {Id}  ·  全局 {Tier}\n个人 {Personal}    本英雄 {Champion}" +
        (HeroPick ? "\nOP.GG 当前英雄推荐" : "") +
        (Pair is null ? "" : $"\n与 {Partner} 搭配  {MayhemAdviceViewModel.Describe(Pair)}");
    public string OverlayPair => Pair is null ? "" : $"{(PairPick ? "★搭配" : "组合")} {MayhemAdviceViewModel.Describe(Pair)}";
}

public sealed class MayhemAdviceViewModel : ObservableObject
{
    internal MayhemAdviceViewModel(long gameId, int championId, IEnumerable<MatchRecord> history,
        IEnumerable<int>? confirmed = null)
    {
        GameId = gameId;
        ChampionId = championId;
        if (confirmed is not null)
        {
            _confirmed.AddRange(confirmed);
        }
        ConfirmCommand = new RelayCommand(Confirm);
        RemoveCommand = new RelayCommand(Remove);
        UpdateHistory(history);
    }

    #region 属性
    internal const int MinimumSamples = 5;
    internal const int PairThreshold = 60;
    // 与战绩中 playerAugment1 至 playerAugment6 的槽位数一致。
    private const int MaxChoices = 6;
    private readonly List<int> _confirmed = [];
    private readonly Dictionary<int, string> _names = [];
    private readonly Dictionary<int, MayhemOption> _options = [];
    private MatchRecord[] _history = [];
    private Dictionary<int, AugmentUsage> _personal = [];
    private Dictionary<int, AugmentUsage> _champion = [];
    private Dictionary<(int, int), AugmentUsage> _pairs = [];
    private MayhemRankingResult? _ranking;
    private MayhemChampionRecommendations? _recommendations;
    private int[] _lastIds = [];
    private string _search = "";
    private string _status = "等待当前版本的全局榜单";
    private string _coverage = "";
    internal IReadOnlyList<int> ConfirmedIds => _confirmed;
    internal long GameId { get; }
    internal int ChampionId { get; }
    internal string Patch => _ranking?.Rankings.Patch ?? "";
    public string ChampionName => ChampionId > 0 ? GameIconCatalog.ChampionName(ChampionId, $"英雄 {ChampionId}") : "本人英雄未确认";
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Coverage { get => _coverage; private set => Set(ref _coverage, value); }
    public string RuleText => $"仅统计本版本已知胜负，少于 {MinimumSamples} 局只显示场次。搭配推荐要求与已选强化共同出现至少 {MinimumSamples} 局、胜率 ≥ {PairThreshold}%。";
    public bool CanConfirm => _confirmed.Count < MaxChoices;
    public string ChoiceHint => _confirmed.Count == 0 ? "尚未记录，请在游戏中选定后手动确认。" :
        _confirmed.Count >= MaxChoices ? "已记录全部槽位，点击已选项可撤销。" : "点击已选项可撤销，仅对当前对局有效。";
    public string EmptyHint => Rows.Count == 0 ? "暂无可匹配的强化" : "";
    public bool HasCards => LastCards.Count > 0;
    public IReadOnlyList<MayhemOption> LastCards { get; private set; } = [];
    public IReadOnlyList<MayhemOption> Selected { get; private set; } = [];
    public IReadOnlyList<MayhemOption> Rows { get; private set; } = [];
    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                Filter();
            }
        }
    }
    #endregion

    #region 命令
    public ICommand ConfirmCommand { get; }
    public ICommand RemoveCommand { get; }
    #endregion

    #region 方法
    internal static string Describe(AugmentUsage? usage)
    {
        return usage is null || usage.Samples == 0 ? "—" :
            usage.Samples < MinimumSamples ? $"{usage.Samples} 局" : $"{usage.RateText} / {usage.Samples} 局";
    }

    internal void UpdateHistory(IEnumerable<MatchRecord> history)
    {
        _history = AugmentStatsViewModel.MayhemHistory(history).Where(m => m.GameId != GameId).ToArray();
        if (_ranking is not null)
        {
            BuildStats();
        }
    }

    internal static bool Fresh(DateTimeOffset checkedAt, DateTimeOffset now)
    {
        return checkedAt <= now && now - checkedAt < TimeSpan.FromDays(1);
    }

    internal void Start(MayhemRankingResult ranking, string patch, DateTimeOffset now)
    {
        if (ranking.IsStale || ranking.Rankings.Patch != patch || !Fresh(ranking.CheckedAt, now))
        {
            Stop();
            throw new InvalidOperationException("排行未更新到当前游戏版本，请重新读取。");
        }
        _ranking = ranking;
        _recommendations = null;
        _lastIds = [];
        _names.Clear();
        foreach (var item in ranking.Rankings.Augments)
        {
            _names[item.AugmentId] = string.IsNullOrWhiteSpace(item.Name)
                ? AugmentStatsViewModel.AugmentName(item.AugmentId) : item.Name;
        }
        // 本地图鉴可能比全局榜多收录一些强化。允许手动记录，缺失的梯队不作推断。
        foreach (var icon in GameIconCatalog.Entries.Where(i => i.Category == "augments"))
        {
            if (int.TryParse(icon.Id, out var id) && id > 0)
            {
                _names.TryAdd(id, icon.Name);
            }
        }
        foreach (var id in _confirmed)
        {
            _names.TryAdd(id, AugmentStatsViewModel.AugmentName(id));
        }
        Status = ChampionId > 0 ? "正在读取英雄推荐…" : "本人英雄未确认，仅显示全局榜和个人数据";
        BuildStats();
    }

    internal void ApplyRecommendations(MayhemChampionRecommendations? data, DateTimeOffset now)
    {
        if (_ranking is null)
        {
            return;
        }
        _recommendations = data is not null && ChampionId > 0 && data.ChampionId == ChampionId &&
            data.Patch == Patch && Fresh(data.CheckedAt, now) ? data : null;
        if (_recommendations is not null)
        {
            foreach (var id in _recommendations.AugmentIds.Where(id => id > 0))
            {
                _names.TryAdd(id, AugmentStatsViewModel.AugmentName(id));
            }
        }
        Status = _recommendations is null ? "英雄推荐缺失或已过期，保留全局榜和个人数据" : "已匹配当前英雄推荐";
        Rebuild();
    }

    internal void CheckFreshness(DateTimeOffset now)
    {
        if (_ranking is not null && !Fresh(_ranking.CheckedAt, now))
        {
            Stop();
            throw new InvalidOperationException("全局榜已过期，请重新读取。");
        }
        if (_recommendations is not null && !Fresh(_recommendations.CheckedAt, now))
        {
            ApplyRecommendations(null, now);
        }
    }

    internal void Stop()
    {
        // 暂停识别时撤下所有评级，手工确认的选择由本局对象保留，结束对局即释放。
        _ranking = null;
        _recommendations = null;
        _lastIds = [];
        _options.Clear();
        Selected = [];
        OnPropertyChanged(nameof(Selected));
        Status = "暂无可用的当前版本榜单";
        Coverage = "";
        BindCards();
        Filter();
    }

    private void BuildStats()
    {
        var games = _history.Where(m => AugmentStatsViewModel.PatchOf(m.GameVersion) == Patch).ToArray();
        _personal = AugmentStatsViewModel.CollectUsage(games, false, out var covered).ToDictionary(u => u.First);
        _champion = AugmentStatsViewModel.CollectUsage(games.Where(m => ChampionId > 0 && m.ChampionId == ChampionId),
            false, out var heroCovered).ToDictionary(u => u.First);
        _pairs = AugmentStatsViewModel.CollectUsage(games, true, out _).ToDictionary(u => (u.First, u.Second));
        Coverage = $"版本 {Patch}  ·  有强化记录 {covered} 局  ·  本英雄 {heroCovered} 局";
        Rebuild();
    }

    private void Rebuild()
    {
        if (_ranking is null)
        {
            return;
        }
        var ranks = _ranking.Rankings.Augments.ToDictionary(x => x.AugmentId);
        _options.Clear();
        foreach (var (id, name) in _names)
        {
            // 每个候选只取与某个已选强化的最佳双项记录，不把重叠局数相加。
            var pair = _confirmed.Select(other => _pairs.GetValueOrDefault((Math.Min(id, other), Math.Max(id, other))))
                .OfType<AugmentUsage>().Where(u => u.Samples > 0)
                .OrderByDescending(u => u.Samples >= MinimumSamples ? u.Rate : null)
                .ThenByDescending(u => u.Samples).FirstOrDefault();
            var partner = pair is null ? "" : _names[pair.First == id ? pair.Second : pair.First];
            _options[id] = new MayhemOption(id, name, ranks.TryGetValue(id, out var rank) ? $"T{rank.Tier}" : "未知",
                _recommendations?.AugmentIds.Contains(id) == true, _confirmed.Contains(id),
                Describe(_personal.GetValueOrDefault(id)), Describe(_champion.GetValueOrDefault(id)), partner, pair);
        }
        Selected = _confirmed.Where(_options.ContainsKey).Select(id => _options[id]).ToArray();
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(ChoiceHint));
        OnPropertyChanged(nameof(CanConfirm));
        BindCards();
        Filter();
    }

    private void Filter()
    {
        var term = Search.Trim();
        Rows = _options.Values.Where(o => !o.Confirmed && (term.Length == 0 ||
                o.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || o.Id.ToString() == term))
            .OrderByDescending(o => o.PairPick).ThenByDescending(o => o.HeroPick)
            .ThenByDescending(o => o.PairPick ? o.Pair!.Rate : null).ToArray();
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(EmptyHint));
    }

    private void Confirm(object? parameter)
    {
        if (parameter is MayhemOption option && CanConfirm &&
            _options.TryGetValue(option.Id, out var current) && !current.Confirmed)
        {
            _confirmed.Add(option.Id);
            Rebuild();
        }
    }

    private void Remove(object? parameter)
    {
        if (parameter is MayhemOption option && _ranking is not null && _confirmed.Remove(option.Id))
        {
            Rebuild();
        }
    }

    internal MayhemOption? Find(int id)
    {
        return _options.GetValueOrDefault(id);
    }

    internal void ObserveCards(IReadOnlyList<AugmentCard> cards)
    {
        // 切出游戏后仍可核对上次识别。刷新中的槽位立即清空，消失和刷新都不代表已选择。
        var ids = cards.Select(c => c.IsPending ? 0 : c.Id).ToArray();
        if (!_lastIds.SequenceEqual(ids))
        {
            _lastIds = ids;
            BindCards();
        }
    }

    private void BindCards()
    {
        LastCards = _lastIds.Select(Find).OfType<MayhemOption>().ToArray();
        OnPropertyChanged(nameof(LastCards));
        OnPropertyChanged(nameof(HasCards));
    }
    #endregion
}

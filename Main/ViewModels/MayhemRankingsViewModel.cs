using System.Windows.Input;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed record MayhemRankingRow(int Rank, int IconId, string Category, string Name, string Tier, string Detail, bool IsPinned = false)
{
    public string RankText => Rank > 0 ? Rank.ToString() : "—";
}

public sealed class MayhemRankingsViewModel : ObservableObject
{
    public MayhemRankingsViewModel()
    {
        ShowChampionsCommand = new RelayCommand(ExecuteShowChampions);
        ShowAugmentsCommand = new RelayCommand(ExecuteShowAugments);
        PreviousPageCommand = new RelayCommand(ExecutePreviousPage);
        NextPageCommand = new RelayCommand(ExecuteNextPage);
        RetryCommand = new RelayCommand(ExecuteRetry);
        ClearSearchCommand = new RelayCommand(ExecuteClearSearch);
    }

    #region 属性
    private AramMayhemRankings? _rankings;
    private bool _showChampions = true;
    private int _page;
    private const int PageSize = 10;
    private string _searchTerm = "";
    private string _status = "正在读取当前版本排行榜…";
    private string _version = "海克斯大乱斗";
    private bool _isLoading;
    private IReadOnlyList<MayhemRankingRow> _filtered = [];
    private int _selectedChampionId;
    private HashSet<int> _recommendedIds = [];
    private string _recommendationState = "尚未选择英雄 · 显示全局排名";
    public event EventHandler? RetryRequested;
    public bool ShowChampions => _showChampions;
    public bool ShowAugments => !_showChampions;
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public bool CanRetry => !IsLoading;
    public bool HasSearch => !string.IsNullOrWhiteSpace(SearchTerm);
    public string SearchTerm
    {
        get => _searchTerm;
        set
        {
            if (!Set(ref _searchTerm, value)) return;
            _page = 0;
            RebuildRows();
            OnPropertyChanged(nameof(HasSearch));
        }
    }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string VersionText { get => _version; private set => Set(ref _version, value); }
    public int SelectedChampionId => _selectedChampionId;
    public string SelectionText => SelectedChampionId > 0 ? "当前英雄：" + ChampionName : "尚未选择英雄";
    private string ChampionName => _rankings?.Champions.FirstOrDefault(x => x.ChampionId == SelectedChampionId)?.Name ??
        GameIconCatalog.Find("champions", SelectedChampionId)?.Name ?? $"英雄 {SelectedChampionId}";
    public string RecommendationState { get => _recommendationState; private set => Set(ref _recommendationState, value); }
    public string Ordering => ShowChampions ? SelectedChampionId > 0 ? "当前英雄置顶 · 保留全局名次" : "按 OP.GG 英雄排名" :
        _recommendedIds.Count > 0 ? "英雄推荐在前 · 其他在后 · 组内按全局排名" : "全局榜 · 梯队优先，同梯队按登场率排序";
    public IReadOnlyList<MayhemRankingRow> Rows => _filtered.Skip(_page * PageSize).Take(PageSize).ToArray();
    public bool CanPreviousPage => _page > 0;
    public bool CanNextPage => (_page + 1) * PageSize < _filtered.Count;
    public string PageText => $"{_page + 1} / {Math.Max(1, (_filtered.Count + PageSize - 1) / PageSize)} · {_filtered.Count} 项";
    public string EmptyText => _filtered.Count > 0 ? "" : IsLoading ? "正在加载…" : _rankings is null ? "排行榜暂不可用，请重新读取。" : "没有符合搜索条件的条目";
    #endregion

    #region 命令
    public ICommand ShowChampionsCommand { get; }
    public ICommand ShowAugmentsCommand { get; }
    public ICommand PreviousPageCommand { get; }
    public ICommand NextPageCommand { get; }
    public ICommand RetryCommand { get; }
    public ICommand ClearSearchCommand { get; }
    #endregion

    #region 方法
    public void BeginLoading()
    {
        IsLoading = true;
        Status = "正在读取当前版本排行榜…";
        NotifyState();
    }

    public void Apply(MayhemRankingResult result, string gameVersion)
    {
        _rankings = result.Rankings;
        _recommendedIds.Clear();
        RecommendationState = SelectedChampionId > 0 ? "正在读取当前英雄的强化推荐…" : "尚未选择英雄 · 显示全局排名";
        var version = System.Version.Parse(gameVersion.Split('+')[0]);
        var current = $"{version.Major}.{version.Minor}";
        VersionText = $"游戏 {current} · 榜单 {result.Rankings.Patch}";
        Status = (result.Rankings.Patch == current ? "" : "版本不同，请参考使用。") + result.Message +
            " · " + result.CheckedAt.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm");
        IsLoading = false;
        _page = 0;
        RebuildRows();
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(Ordering));
        NotifyState();
    }

    public void Fail(string message)
    {
        IsLoading = false;
        Status = "排行榜读取失败：" + message;
        if (SelectedChampionId > 0) FailRecommendations("排行榜读取失败。");
        NotifyState();
    }

    public void Clear()
    {
        _rankings = null;
        _selectedChampionId = 0;
        _recommendedIds.Clear();
        RecommendationState = "尚未选择英雄 · 显示全局排名";
        _page = 0;
        IsLoading = false;
        VersionText = "海克斯大乱斗";
        Status = "等待读取排行榜";
        RebuildRows();
        NotifyState();
        OnPropertyChanged(nameof(SelectedChampionId));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(Ordering));
    }

    public void SelectChampion(int championId)
    {
        if (_selectedChampionId == championId) return;
        _selectedChampionId = championId;
        // 更换英雄先清空旧推荐与筛选，再归位到第一页；等待期间仍保留全局榜和当前英雄。
        _recommendedIds.Clear();
        _page = 0;
        _searchTerm = "";
        RecommendationState = championId > 0 ? "正在读取当前英雄的强化推荐…" : "尚未选择英雄 · 显示全局排名";
        RebuildRows();
        OnPropertyChanged(nameof(SelectedChampionId));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(Ordering));
        OnPropertyChanged(nameof(SearchTerm));
        OnPropertyChanged(nameof(HasSearch));
    }

    public void ApplyRecommendations(MayhemChampionRecommendations recommendations)
    {
        if (recommendations.ChampionId != SelectedChampionId || recommendations.Patch != _rankings?.Patch) return;
        _recommendedIds = recommendations.AugmentIds.ToHashSet();
        RecommendationState = $"{ChampionName} 推荐 {_recommendedIds.Count} 项 · 其余保留全局榜";
        _page = 0;
        RebuildRows();
        OnPropertyChanged(nameof(Ordering));
    }

    public void FailRecommendations(string message)
    {
        _recommendedIds.Clear();
        RecommendationState = "英雄推荐不可用：" + message + (_rankings is null ? " 等待读取全局榜。" : " 显示全局榜。");
        RebuildRows();
        OnPropertyChanged(nameof(Ordering));
    }

    private void RebuildRows()
    {
        IEnumerable<MayhemRankingRow> rows = [];
        if (_rankings is not null && ShowChampions)
        {
            rows = _rankings.Champions.OrderByDescending(x => x.ChampionId == SelectedChampionId).ThenBy(x => x.Rank)
                .Select(x => new MayhemRankingRow(x.Rank, x.ChampionId, "champions", x.Name, $"T{x.Tier}",
                    x.ChampionId == SelectedChampionId ? $"当前英雄 · 全局第{x.Rank}名" : "英雄", x.ChampionId == SelectedChampionId));
            if (SelectedChampionId > 0 && !_rankings.Champions.Any(x => x.ChampionId == SelectedChampionId))
                rows = new[] { new MayhemRankingRow(0, SelectedChampionId, "champions", ChampionName, "—", "当前英雄 · 未收录排名", true) }.Concat(rows);
        }
        else if (_rankings is not null)
        {
            rows = _rankings.Augments.OrderByDescending(x => _recommendedIds.Contains(x.AugmentId)).ThenBy(x => x.Rank)
                .Select(x => new MayhemRankingRow(x.Rank, x.AugmentId, "augments",
                    string.IsNullOrWhiteSpace(x.Name) ? GameIconCatalog.Find("augments", x.AugmentId)?.Name ?? $"名称未收录 · ID {x.AugmentId}" : x.Name,
                    x.Tier == 0 ? "OP" : $"T{x.Tier}", (_recommendedIds.Contains(x.AugmentId) ? "英雄推荐 · " : _recommendedIds.Count > 0 ? "其他 · " : "") +
                    $"登场率 {x.Popularity:0.##}%", _recommendedIds.Contains(x.AugmentId)));
            var unknown = _recommendedIds.Where(id => !_rankings.Augments.Any(x => x.AugmentId == id))
                .Select(id => new MayhemRankingRow(0, id, "augments", GameIconCatalog.Find("augments", id)?.Name ?? $"名称未收录 · ID {id}", "—", "英雄推荐 · 未收录全局排名", true));
            rows = rows.Where(x => x.IsPinned).Concat(unknown).Concat(rows.Where(x => !x.IsPinned));
        }
        var term = SearchTerm.Trim();
        _filtered = rows.Where(x => term.Length == 0 || x.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || x.IconId.ToString().Contains(term)).ToArray();
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(CanPreviousPage));
        OnPropertyChanged(nameof(CanNextPage));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void SetCategory(bool champions)
    {
        if (_showChampions == champions) return;
        _showChampions = champions;
        _page = 0;
        RebuildRows();
        OnPropertyChanged(nameof(ShowChampions));
        OnPropertyChanged(nameof(ShowAugments));
        OnPropertyChanged(nameof(Ordering));
    }

    private void ExecuteShowChampions(object? parameter) => SetCategory(true);
    private void ExecuteShowAugments(object? parameter) => SetCategory(false);
    private void ExecutePreviousPage(object? parameter)
    {
        if (!CanPreviousPage) return;
        _page--;
        RebuildRows();
    }
    private void ExecuteNextPage(object? parameter)
    {
        if (!CanNextPage) return;
        _page++;
        RebuildRows();
    }
    private void ExecuteRetry(object? parameter)
    {
        if (CanRetry) RetryRequested?.Invoke(this, EventArgs.Empty);
    }
    private void ExecuteClearSearch(object? parameter) => SearchTerm = "";
    #endregion
}

using System.Windows.Input;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed record MayhemRankingRow(int Rank, int IconId, string Category, string Name, string Tier, string Detail);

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
    public string Ordering => ShowChampions ? "按 OP.GG 英雄排名" : "梯队优先 · 同梯队按登场率排序";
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
        var version = System.Version.Parse(gameVersion.Split('+')[0]);
        var current = $"{version.Major}.{version.Minor}";
        VersionText = $"游戏 {current} · 榜单 {result.Rankings.Patch}";
        Status = (result.Rankings.Patch == current ? "" : "版本不同，请参考使用。") + result.Message +
            " · " + result.CheckedAt.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm");
        IsLoading = false;
        _page = 0;
        RebuildRows();
        NotifyState();
    }

    public void Fail(string message)
    {
        IsLoading = false;
        Status = "排行榜读取失败：" + message;
        NotifyState();
    }

    public void Clear()
    {
        _rankings = null;
        _page = 0;
        IsLoading = false;
        VersionText = "海克斯大乱斗";
        Status = "等待读取排行榜";
        RebuildRows();
        NotifyState();
    }

    private void RebuildRows()
    {
        IEnumerable<MayhemRankingRow> rows = _rankings is null ? [] : ShowChampions
            ? _rankings.Champions.Select(x => new MayhemRankingRow(x.Rank, x.ChampionId, "champions", x.Name, $"T{x.Tier}", "英雄"))
            : _rankings.Augments.Select(x => new MayhemRankingRow(x.Rank, x.AugmentId, "augments",
                string.IsNullOrWhiteSpace(x.Name) ? GameIconCatalog.Find("augments", x.AugmentId)?.Name ?? $"名称未收录 · ID {x.AugmentId}" : x.Name,
                x.Tier == 0 ? "OP" : $"T{x.Tier}", $"登场率 {x.Popularity:0.##}%"));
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

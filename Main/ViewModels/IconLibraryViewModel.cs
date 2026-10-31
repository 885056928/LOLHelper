using System.Collections.ObjectModel;
using System.Windows.Input;
using Main.Assets;

namespace Main.ViewModels;

public sealed class IconLibraryViewModel : ObservableObject
{
    #region 属性
    private const int PageSize = 60;
    private string _category = "champions";
    private string _searchTerm = "";
    private int _page;
    private int _total;
    private GameIcon? _selectedIcon;
    public IReadOnlyDictionary<string, string> Categories { get; } = new Dictionary<string, string>(GameIconCatalog.CategoryLabels) { ["all"] = "全部分类" };
    public ObservableCollection<GameIcon> Icons { get; } = [];
    public string Category { get => _category; set { if (Set(ref _category, value)) { _page = 0; Refresh(); } } }
    public string SearchTerm { get => _searchTerm; set { if (Set(ref _searchTerm, value)) { _page = 0; Refresh(); } } }
    public bool HasSearch => !string.IsNullOrEmpty(SearchTerm);
    public bool CanPrevious => _page > 0;
    public bool CanNext => (_page + 1) * PageSize < _total;
    public string Summary => $"本地已收录 {GameIconCatalog.Entries.Count} 张 · 当前 {_total} 张 · 第 {_page + 1}/{Math.Max(1, (_total + PageSize - 1) / PageSize)} 页";
    public string EmptyText => GameIconCatalog.Entries.Count == 0 ? "本地图标目录未找到，请保留程序的 Assets 文件夹。" : "没有匹配的图标，可清除搜索或切换分类。";
    public GameIcon? SelectedIcon
    {
        get => _selectedIcon;
        set
        {
            if (!Set(ref _selectedIcon, value)) return;
            OnPropertyChanged(nameof(SelectedTitle));
            OnPropertyChanged(nameof(SelectedInfo));
            OnPropertyChanged(nameof(SelectedDescription));
        }
    }
    public string SelectedTitle => SelectedIcon?.DisplayName ?? "选择图标查看完整说明";
    public string SelectedInfo => SelectedIcon is { } icon ? $"{icon.CategoryLabel} · ID {icon.Id}" : "悬停可看提示，点击或使用方向键选择图标。";
    public string SelectedDescription => SelectedIcon?.Explanation ?? "当前没有选中的图标。";
    #endregion

    #region 命令
    public ICommand ClearSearchCommand { get; }
    public ICommand PreviousCommand { get; }
    public ICommand NextCommand { get; }
    #endregion

    #region 方法
    public IconLibraryViewModel()
    {
        ClearSearchCommand = new RelayCommand(_ => SearchTerm = "");
        PreviousCommand = new RelayCommand(_ => { if (_page > 0) { _page--; Refresh(); } });
        NextCommand = new RelayCommand(_ => { if ((_page + 1) * PageSize < _total) { _page++; Refresh(); } });
        Refresh();
    }

    private void Refresh()
    {
        // 本地搜索即时过滤；每页限制图标数量，避免一次创建数千个图片控件。
        var matches = GameIconCatalog.Entries.Where(x => (Category == "all" || x.Category == Category) &&
            (x.Name.Contains(SearchTerm.Trim(), StringComparison.OrdinalIgnoreCase) || x.Id.Contains(SearchTerm.Trim(), StringComparison.OrdinalIgnoreCase))).ToArray();
        _total = matches.Length;
        Icons.Clear();
        foreach (var icon in matches.Skip(_page * PageSize).Take(PageSize)) Icons.Add(icon);
        // 分类或筛选变化后只保留当前页面中的选择，避免仍显示上一张图标的说明。
        SelectedIcon = Icons.FirstOrDefault();
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasSearch));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CanPrevious));
        OnPropertyChanged(nameof(CanNext));
    }

    internal void ReloadCatalog()
    {
        _page = 0;
        Refresh();
    }
    #endregion
}

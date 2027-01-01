using System.Windows.Input;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed partial class MainViewModel
{
    #region 属性
    private const string AllModes = "全部模式";
    private const string AllResults = "全部结果";
    private string _historySearch = "";
    private string _historyMode = AllModes;
    private string _historyResult = AllResults;
    private int _historyDays;
    private IList<MatchRecord> _filteredMatches = Array.Empty<MatchRecord>();

    public IReadOnlyList<string> HistoryModes { get; private set; } = [AllModes];
    public IReadOnlyList<string> HistoryResults { get; } = [AllResults, "胜", "负", "未知"];
    public IReadOnlyDictionary<int, string> HistoryPeriods { get; } = new Dictionary<int, string>
    {
        [0] = "全部时间", [1] = "今天", [7] = "近 7 天", [30] = "近 30 天", [90] = "近 90 天"
    };

    public string HistorySearch
    {
        get => _historySearch;
        set
        {
            if (Set(ref _historySearch, value))
            {
                ApplyHistoryFilters();
            }
        }
    }

    public string HistoryMode
    {
        get => _historyMode;
        set
        {
            // 重建模式选项时，忽略下拉框短暂回写的空值。
            if (value is not null && Set(ref _historyMode, value))
            {
                ApplyHistoryFilters();
            }
        }
    }

    public string HistoryResult
    {
        get => _historyResult;
        set
        {
            if (value is not null && Set(ref _historyResult, value))
            {
                ApplyHistoryFilters();
            }
        }
    }

    public int HistoryDays
    {
        get => _historyDays;
        set
        {
            if (HistoryPeriods.ContainsKey(value) && Set(ref _historyDays, value))
            {
                ApplyHistoryFilters();
            }
        }
    }

    public bool HasHistoryFilters => HistoryDays != 0 || HistoryResult != AllResults ||
        HistoryMode != AllModes || !string.IsNullOrWhiteSpace(HistorySearch);
    public bool NoHistoryResults => PersonalMatches.Count > 0 && _filteredMatches.Count == 0;
    #endregion

    #region 命令
    public ICommand ResetHistoryFiltersCommand { get; }
    #endregion

    #region 方法
    private void ResetHistoryFilters(object? parameter)
    {
        ClearHistoryFilters();
        ApplyHistoryFilters();
    }

    private void ClearHistoryFilters()
    {
        // 一次清空所有条件，避免中间结果反复触发详情读取。
        Set(ref _historySearch, "", nameof(HistorySearch));
        Set(ref _historyMode, AllModes, nameof(HistoryMode));
        Set(ref _historyResult, AllResults, nameof(HistoryResult));
        Set(ref _historyDays, 0, nameof(HistoryDays));
    }

    private void ApplyHistoryFilters()
    {
        RebuildHistoryResults();
        _personalPage = 0;
        UpdatePersonalPage();
        SelectedPersonalMatch = PersonalPageMatches.FirstOrDefault();
    }

    private void RebuildHistoryResults()
    {
        // 筛选只作用于战绩页，概览、队伍分析和增量同步始终使用完整集合。
        _filteredMatches = PersonalMatches;
        if (HasHistoryFilters)
        {
            var terms = HistorySearch.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            // 时间范围按界面显示的北京时间自然日计算，避免系统时区影响午夜边界。
            var beijing = TimeSpan.FromHours(8);
            var tomorrow = new DateTimeOffset(DateTimeOffset.UtcNow.ToOffset(beijing).Date.AddDays(1), beijing);
            var start = tomorrow.AddDays(-HistoryDays);
            _filteredMatches = PersonalMatches.Where(match =>
                (HistoryMode == AllModes || match.Mode == HistoryMode) &&
                (HistoryResult == AllResults || match.Result == HistoryResult) &&
                (HistoryDays == 0 || match.StartedAt >= start && match.StartedAt < tomorrow) &&
                terms.All(term => MatchesHistoryTerm(match, term))).ToList();
        }
        OnPropertyChanged(nameof(HasHistoryFilters));
        OnPropertyChanged(nameof(NoHistoryResults));
        OnPropertyChanged(nameof(DetailsHint));
    }

    internal static bool MatchesHistoryTerm(MatchRecord match, string term)
    {
        // 与资料库使用相同的分类查找，空装备槽不参与数字检索。
        if (int.TryParse(term, out var id))
        {
            return id > 0 && (match.ChampionId == id || match.ItemIds.Contains(id) || match.AugmentIds.Contains(id));
        }
        return match.ChampionName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            GameIconCatalog.ChampionName(match.ChampionId, "").Contains(term, StringComparison.OrdinalIgnoreCase) ||
            match.ItemIds.Any(item => GameIconCatalog.Find("items", item)?.Name.Contains(term, StringComparison.OrdinalIgnoreCase) == true) ||
            match.AugmentIds.Any(augment => GameIconCatalog.Find("augments", augment)?.Name.Contains(term, StringComparison.OrdinalIgnoreCase) == true);
    }
    #endregion
}

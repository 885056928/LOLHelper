using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using LCU_API;

namespace Main.ViewModels;

public sealed class PlayerRowViewModel : ObservableObject
{
    #region 属性
    private const int HistoryPageSize = 6;
    private int _historyPage;
    private int? _level;
    private string _name;
    private string _champion = "尚未选择";
    private bool _isSelected;
    private string _historyState;
    private PlayerRanks? _ranks;
    private string _rankStatus = "等待读取段位";
    private string _pairLabel = "";
    private string _pairHint = "";
    private PlayerNotebookViewModel? _notebook;
    public PlayerNotebookViewModel? Notebook { get => _notebook; internal set => Set(ref _notebook, value); }
    public string PairLabel { get => _pairLabel; internal set => Set(ref _pairLabel, value); }
    public string PairHint { get => _pairHint; internal set => Set(ref _pairHint, value); }
    public string RecentTag
    {
        get
        {
            if (Member.IsAnonymous || Matches.Count == 0)
            {
                return "";
            }
            // 只根据已公开的近期战绩给出可复核的描述，避免按单场表现推断玩家水平。
            var count = Matches.Count(x => x.ChampionId == Member.ChampionId && x.ChampionId > 0);
            return count >= 5 ? $"常用本英雄 · {count} 局" : "全部模式 · 最近15局";
        }
    }
    public RosterMember Member { get; private set; }
    public string Key => Member.Team + ":" + Member.Slot;
    public string Name { get => _name; set { if (Set(ref _name, value)) OnPropertyChanged(nameof(Initial)); } }
    public string Initial => StringInfo.GetNextTextElement(Name);
    public string Team => Member.Team;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public string Champion { get => _champion; set => Set(ref _champion, Main.Assets.GameIconCatalog.ChampionName(Member.ChampionId, value)); }
    public string HistoryState { get => _historyState; set => Set(ref _historyState, value); }
    public ObservableCollection<MatchRecord> Matches { get; } = [];
    public string Summary => Matches.Count == 0 ? "暂无可用战绩" : Summarize(Matches);
    public int? Level { get => _level; set { if (Set(ref _level, value)) OnPropertyChanged(nameof(LevelText)); } }
    public string LevelText => Level is > 0 ? $"等级 {Level}" : Member.IsAnonymous ? "身份未公开" : "等待读取资料";
    // 翻页只改变展示范围；统计始终使用全部已读取战绩，未知胜负不作为败局。
    public string RankText => Member.IsAnonymous ? "段位未公开" : _rankStatus;
    public string RankHint => _ranks?.Summary ?? RankText;
    public string WinRateText => Matches.Count(x => x.Win is not null) is var known && known > 0
        ? (Matches.Count(x => x.Win == true) * 100.0 / known).ToString("0", CultureInfo.InvariantCulture) + "%" : "—";
    public string KdaText => Matches.Count == 0 ? "—" : FormatKda(Matches);
    public string StreakText
    {
        get
        {
            var result = Matches.FirstOrDefault()?.Win;
            // 未知结果中断连续胜负，不能跳过它拼成连胜标签。
            if (result is null) return "";
            var count = Matches.TakeWhile(x => x.Win == result).Count();
            return count >= 2 ? $"{count}连{(result == true ? "胜" : "败")}" : "";
        }
    }
    public bool HasStreak => StreakText.Length > 0;
    public IReadOnlyList<int> HistoryChampionIds => Matches.Select(x => x.ChampionId).ToArray();
    public IReadOnlyList<MatchRecord> PageMatches => Matches.Skip(_historyPage * HistoryPageSize).Take(HistoryPageSize).ToArray();
    public int HistoryPageCount => Math.Max(1, (Matches.Count + HistoryPageSize - 1) / HistoryPageSize);
    public string HistoryPageText => $"{_historyPage + 1} / {HistoryPageCount}";
    public bool CanPreviousHistoryPage => _historyPage > 0;
    public bool CanNextHistoryPage => _historyPage + 1 < HistoryPageCount;
    #endregion

    #region 命令
    public ICommand PreviousHistoryPageCommand { get; }
    public ICommand NextHistoryPageCommand { get; }
    #endregion

    #region 方法
    public PlayerRowViewModel(RosterMember member)
    {
        Member = member;
        _name = string.IsNullOrWhiteSpace(member.Name) ? "正在读取玩家…" : member.Name;
        _historyState = member.IsAnonymous ? "身份未公开，无法查询战绩" : "正在读取最近15局…";
        PreviousHistoryPageCommand = new RelayCommand(_ => MoveHistoryPage(-1));
        NextHistoryPageCommand = new RelayCommand(_ => MoveHistoryPage(1));
    }

    public void UpdateMember(RosterMember value, string championName)
    {
        var changedChampion = Member.ChampionId != value.ChampionId;
        Member = value;
        OnPropertyChanged(nameof(Member));
        if (changedChampion)
        {
            OnPropertyChanged(nameof(RecentTag));
        }
        Champion = championName;
    }
    public void SetRanks(PlayerRanks? ranks, string unavailable = "段位暂不可用")
    {
        _ranks = ranks;
        // 卡片保留两种排位的分段，完整胜点放在悬停说明中。
        _rankStatus = ranks is null ? unavailable : $"单双 {ranks.Solo}    灵活 {ranks.Flex}";
        OnPropertyChanged(nameof(RankText));
        OnPropertyChanged(nameof(RankHint));
    }

    public void SetHistory(IReadOnlyList<MatchRecord> matches)
    {
        Matches.Clear();
        // 战绩使用该场英雄 ID，与玩家当前选择的英雄分别解析。
        foreach (var match in matches) Matches.Add(match with { ChampionName = Main.Assets.GameIconCatalog.ChampionName(match.ChampionId, match.ChampionName) });
        HistoryState = matches.Count == 0 ? "没有可用的历史记录" : $"已读取 {matches.Count} 局 · 全部模式";
        OnPropertyChanged(nameof(Summary));
        _historyPage = 0;
        foreach (var property in new[] { nameof(WinRateText), nameof(KdaText), nameof(StreakText), nameof(HasStreak), nameof(HistoryChampionIds), nameof(RecentTag) })
            OnPropertyChanged(property);
        NotifyHistoryPage();
    }
    private void MoveHistoryPage(int offset)
    {
        var next = _historyPage + offset;
        if (next < 0 || next >= HistoryPageCount) return;
        _historyPage = next;
        NotifyHistoryPage();
    }
    private void NotifyHistoryPage()
    {
        OnPropertyChanged(nameof(PageMatches));
        OnPropertyChanged(nameof(HistoryPageText));
        OnPropertyChanged(nameof(CanPreviousHistoryPage));
        OnPropertyChanged(nameof(CanNextHistoryPage));
    }
    // 概览和队伍卡片均按总击杀与助攻除以总死亡统计，零死亡单独标记。
    internal static string FormatKda(IReadOnlyCollection<MatchRecord> matches)
    {
        var deaths = matches.Sum(x => x.Deaths);
        return deaths == 0 ? "完美" : (matches.Sum(x => x.Kills + x.Assists) / (double)deaths).ToString("0.00", CultureInfo.InvariantCulture);
    }

    public static string Summarize(IEnumerable<MatchRecord> history)
    {
        var matches = history.ToArray();
        var wins = matches.Count(x => x.Win == true);
        var losses = matches.Count(x => x.Win == false);
        var count = wins + losses;
        var rate = count == 0 ? "—" : (wins * 100.0 / count).ToString("0", CultureInfo.InvariantCulture) + "%";
        var kda = FormatKda(matches);
        var unknown = matches.Length - count;
        return $"{wins} 胜 {losses} 负 · 胜率 {rate} · KDA {kda}" + (unknown > 0 ? $" · {unknown} 局未知" : "");
    }
    #endregion
}

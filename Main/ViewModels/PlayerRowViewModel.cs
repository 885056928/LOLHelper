using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using LCU_API;

namespace Main.ViewModels;

public sealed class PlayerRowViewModel : ObservableObject
{
    public PlayerRowViewModel(RosterMember member)
    {
        Member = member;
        _name = string.IsNullOrWhiteSpace(member.Name) ? "正在读取玩家…" : member.Name;
        _historyState = member.IsAnonymous ? "身份未公开，无法查询战绩" : "正在读取最近15局…";
        PreviousHistoryPageCommand = new RelayCommand(_ => MoveHistoryPage(-1));
        NextHistoryPageCommand = new RelayCommand(_ => MoveHistoryPage(1));
    }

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
    private PlayerTagRules _rules = new();
    public PlayerNotebookViewModel? Notebook
    {
        get => _notebook;
        internal set
        {
            if (Set(ref _notebook, value))
            {
                RefreshTags();
            }
        }
    }
    public string PairLabel { get => _pairLabel; internal set => Set(ref _pairLabel, value); }
    public string PairHint { get => _pairHint; internal set => Set(ref _pairHint, value); }
    public string RecentTag { get; private set; } = "";
    public string TagHint { get; private set; } = "";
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
            if (result is null || Member.IsAnonymous || !_rules.Streak)
            {
                return "";
            }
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

    public void UpdateMember(RosterMember value, string championName)
    {
        var changed = Member.ChampionId != value.ChampionId || Member.AssignedPosition != value.AssignedPosition ||
            Member.IsAnonymous != value.IsAnonymous;
        Member = value;
        OnPropertyChanged(nameof(Member));
        if (changed)
        {
            RefreshTags();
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
        foreach (var match in matches)
        {
            Matches.Add(match with { ChampionName = Main.Assets.GameIconCatalog.ChampionName(match.ChampionId, match.ChampionName) });
        }
        HistoryState = matches.Count == 0 ? "没有可用的历史记录" : $"已读取 {matches.Count} 局 · 全部模式";
        OnPropertyChanged(nameof(Summary));
        _historyPage = 0;
        foreach (var property in new[] { nameof(WinRateText), nameof(KdaText), nameof(HistoryChampionIds) })
        {
            OnPropertyChanged(property);
        }
        RefreshTags();
        NotifyHistoryPage();
    }

    internal void ApplyTagRules(PlayerTagRules rules)
    {
        _rules = rules;
        RefreshTags();
    }

    internal void RefreshTags()
    {
        var tags = new List<(string Name, string Evidence)>();
        var recent = Matches.Take(15).ToArray();
        if (!Member.IsAnonymous)
        {
            if (_rules.Encounters && Notebook is { Encounters.Count: >= 3 } book)
            {
                var allies = book.Encounters.Where(e => e.SameTeam && e.Mine.Win.HasValue).ToArray();
                var enemies = book.Encounters.Where(e => !e.SameTeam && e.Mine.Win.HasValue).ToArray();
                var relation = allies.Length >= 5 && allies.Count(e => e.Mine.Win == true) >= allies.Length * 0.7
                    ? "黄金搭档" : enemies.Length >= 5 && enemies.Count(e => e.Mine.Win == false) >= enemies.Length * 0.7
                    ? "历史劲敌" : "老熟人";
                tags.Add((relation, book.Summary));
            }
            var hero = recent.Where(m => m.ChampionId > 0 && m.ChampionId == Member.ChampionId).ToArray();
            if (_rules.Champion && hero.Length >= 5)
            {
                var known = hero.Count(m => m.Win.HasValue);
                var wins = hero.Count(m => m.Win == true);
                tags.Add((known >= 5 && wins >= known * 0.7 ? "本英雄高胜率" : "常用本英雄",
                    $"最近 {recent.Length} 局中使用 {hero.Length} 次，{wins} 胜 {known - wins} 负"));
            }
            // 近期状态要求连续十场有明确结果，不能跳过未知场次向前凑样本。
            if (_rules.Form && recent.Length >= 10 && recent.Take(10).All(m => m.Win.HasValue))
            {
                var wins = recent.Take(10).Count(m => m.Win == true);
                if (wins >= 7 || wins <= 3)
                {
                    tags.Add((wins >= 7 ? "状态火热" : "近期低迷", $"最近 10 局 {wins} 胜 {10 - wins} 负"));
                }
            }
            var positions = PersonalStatsViewModel.Lanes;
            if (_rules.Position && positions.Any(x => x.Code == Member.AssignedPosition))
            {
                var lanes = recent.Where(m => m.HasLanes && positions.Any(x => x.Code == m.TeamPosition)).ToArray();
                var common = lanes.GroupBy(m => m.TeamPosition).MaxBy(g => g.Count());
                if (common is not null && common.Count() >= 5 && common.Count() * 2 > lanes.Length && common.Key != Member.AssignedPosition)
                {
                    var usual = positions.First(x => x.Code == common.Key).Name;
                    var current = positions.First(x => x.Code == Member.AssignedPosition).Name;
                    tags.Add(("非常用分路", $"已知分路 {lanes.Length} 局中 {common.Count()} 局为{usual}，本局分配{current}"));
                }
            }
            if (_rules.Mode && recent.Length >= 10)
            {
                var ranked = recent.Count(m => m.QueueId is 420 or 440);
                var aram = recent.Count(m => m.QueueId is 450 or 2400);
                if (Math.Max(ranked, aram) * 3 >= recent.Length * 2)
                {
                    tags.Add((ranked > aram ? "排位常客" : "常玩大乱斗", $"最近 {recent.Length} 局中 {Math.Max(ranked, aram)} 局"));
                }
            }
        }
        // 窄卡片只显示两项，所有命中依据均可在悬停时查看。
        RecentTag = tags.Count > 0 ? string.Join(" · ", tags.Take(2).Select(t => t.Name)) :
            Member.IsAnonymous || recent.Length == 0 ? "" : $"全部模式 · 最近{recent.Length}局";
        TagHint = tags.Count == 0 ? RecentTag : string.Join("\n", tags.Select(t => $"{t.Name}  {t.Evidence}"));
        if (HasStreak)
        {
            TagHint += $"\n{StreakText}  从最新一局起，未知结果中断连续记录";
        }
        OnPropertyChanged(nameof(RecentTag));
        OnPropertyChanged(nameof(TagHint));
        OnPropertyChanged(nameof(StreakText));
        OnPropertyChanged(nameof(HasStreak));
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

using System.Collections.ObjectModel;
using System.Globalization;
using LCU_API;

namespace Main.ViewModels;

public sealed class PlayerRowViewModel(RosterMember member) : ObservableObject
{
    #region 属性
    private string _name = string.IsNullOrWhiteSpace(member.Name) ? "正在读取玩家…" : member.Name;
    private string _champion = "尚未选择";
    private bool _isSelected;
    private string _historyState = member.IsAnonymous ? "身份未公开，无法查询战绩" : "正在读取最近15局…";
    public RosterMember Member { get; private set; } = member;
    public string Key => Member.Team + ":" + Member.Slot;
    public string Name { get => _name; set { if (Set(ref _name, value)) OnPropertyChanged(nameof(Initial)); } }
    public string Initial => StringInfo.GetNextTextElement(Name);
    public string Team => Member.Team;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public string Champion { get => _champion; set => Set(ref _champion, Main.Assets.GameIconCatalog.ChampionName(Member.ChampionId, value)); }
    public string HistoryState { get => _historyState; set => Set(ref _historyState, value); }
    public ObservableCollection<MatchRecord> Matches { get; } = [];
    public string Summary => Matches.Count == 0 ? "暂无可用战绩" : Summarize(Matches);
    #endregion

    #region 方法
    public void UpdateMember(RosterMember value, string championName)
    {
        Member = value;
        OnPropertyChanged(nameof(Member));
        Champion = championName;
    }
    public void SetHistory(IReadOnlyList<MatchRecord> matches)
    {
        Matches.Clear();
        // 战绩使用该场英雄 ID，与玩家当前选择的英雄分别解析。
        foreach (var match in matches) Matches.Add(match with { ChampionName = Main.Assets.GameIconCatalog.ChampionName(match.ChampionId, match.ChampionName) });
        HistoryState = matches.Count == 0 ? "没有可用的历史记录" : $"已读取 {matches.Count} 局 · 全部模式";
        OnPropertyChanged(nameof(Summary));
    }
    public static string Summarize(IEnumerable<MatchRecord> history)
    {
        var matches = history.ToArray();
        var wins = matches.Count(x => x.Win == true);
        var losses = matches.Count(x => x.Win == false);
        var count = wins + losses;
        var rate = count == 0 ? "—" : (wins * 100.0 / count).ToString("0", CultureInfo.InvariantCulture) + "%";
        var deaths = matches.Sum(x => x.Deaths);
        var kda = deaths == 0 ? "完美" : ((matches.Sum(x => x.Kills + x.Assists)) / (double)deaths).ToString("0.00", CultureInfo.InvariantCulture);
        var unknown = matches.Length - count;
        return $"{wins} 胜 {losses} 负 · 胜率 {rate} · KDA {kda}" + (unknown > 0 ? $" · {unknown} 局未知" : "");
    }
    #endregion
}

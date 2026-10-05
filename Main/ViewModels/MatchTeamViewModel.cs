using LCU_API;

namespace Main.ViewModels;

/// <summary>所选历史对局的一支队伍，汇总只使用该组实际返回的玩家数据。</summary>
public sealed class MatchTeamViewModel(IReadOnlyList<MatchPlayer> players)
{
    #region 属性
    public IReadOnlyList<MatchPlayer> Players { get; } = players;
    public string Name => Players.FirstOrDefault()?.Team ?? "队伍未提供";
    // 缺失或相互矛盾的胜负不能推断为胜方或败方。
    public bool? Win => Players.Count > 0 && Players.All(x => x.Record.Win == true) ? true :
        Players.Count > 0 && Players.All(x => x.Record.Win == false) ? false : null;
    public string Result => Win switch { true => "胜方", false => "败方", _ => "未知" };
    public string Kda => $"{Players.Sum(x => (long)x.Record.Kills)} / {Players.Sum(x => (long)x.Record.Deaths)} / {Players.Sum(x => (long)x.Record.Assists)}";
    // 少一名玩家的金币都不能作为完整总数；真实的零值则保留。
    public long? GoldEarned => Players.Count > 0 && Players.All(x => x.GoldEarned.HasValue) ? Players.Sum(x => (long)x.GoldEarned!.Value) : null;
    #endregion

    #region 命令
    #endregion

    #region 方法
    #endregion
}

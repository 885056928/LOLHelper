using System.Collections.ObjectModel;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed class MatchDetailsViewModel(MatchRecord match, PlayerProfile? self, bool demo = false) : ObservableObject
{
    #region 属性
    private bool _isLoading;
    private string _state = "正在读取该场对局的全员详情…";
    private IReadOnlyList<MatchTeamViewModel> _teams = [];
    public string StartedAtText => match.StartedAtText;
    public string Mode => match.Mode;
    public string DurationText => match.DurationText;
    public string KillSummary => Teams.Count == 2 ? $"{Teams[0].Players.Sum(x => x.Record.Kills)} / {Teams[1].Players.Sum(x => x.Record.Kills)}" : "未提供";
    public IReadOnlyList<MatchTeamViewModel> Teams { get => _teams; private set => Set(ref _teams, value); }
    public string Title => $"{match.Mode} · {match.StartedAtText} · {match.DurationText}";
    public string SourceHint => demo ? "演示数据：不连接客户端。" : "该场历史对局的公开数据；包含双方玩家的最终配置。";
    public string State { get => _state; private set => Set(ref _state, value); }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public ObservableCollection<MatchPlayer> Players { get; } = [];
    #endregion

    #region 命令
    #endregion

    #region 方法
    public async Task LoadAsync(CancellationToken token)
    {
        IsLoading = true;
        try
        {
            MatchDetails details;
            if (demo)
            {
                // 演示全员详情单独生成，并明确标注；不会补进真实接口缺失的字段。
                details = new MatchDetails(match.GameId, Enumerable.Range(0, 10).Select(i =>
                    new MatchPlayer(i < 5 ? "队友" : "对手", i < 5 ? 100 : 200, i == 0 ? self?.Name ?? "演示玩家1#演示" : $"演示玩家{i + 1}#演示", i == 0,
                        // 本人的演示配置必须与左侧所选战绩一致，不能显示相反胜负或另一份 KDA。
                        i == 0 ? match : match with { ChampionId = new[] { 103, 64, 89, 145, 516 }[i % 5], Kills = 4 + i,
                            Deaths = 2 + i % 4, Assists = 8 + i, Win = i < 5 ? match.Win : match.Win is { } win ? !win : null },
                        12500 + i * 1800, 11000 + i * 650)).ToArray());
            }
            else
            {
                var connection = await LcuConnectionDiscovery.DiscoverAsync(token);
                if (connection is null) { State = "客户端未连接。请登录客户端后重新打开本局详情。"; return; }
                // 每份历史详情独立拥有连接，嵌入页切换与窗口关闭都由宿主取消并等待释放。
                using var api = new LcuClient(connection);
                var profile = self ?? await api.GetCurrentProfileAsync(token);
                details = await api.GetMatchDetailsAsync(match.GameId, profile, token);
            }
            token.ThrowIfCancellationRequested();
            Players.Clear();
            foreach (var player in details.Players)
                Players.Add(player with { Record = player.Record with
                    { ChampionName = GameIconCatalog.Find("champions", player.Record.ChampionId)?.Name ?? player.Record.ChampionName } });
            // 依照接口真实 TeamId 分组，包含本人的队伍优先，不固定为蓝方或猜测双方人数。
            Teams = Players.GroupBy(x => x.TeamId).OrderByDescending(x => x.Any(p => p.IsSelf)).ThenBy(x => x.Key)
                .Select(x => new MatchTeamViewModel(x.ToArray())).ToArray();
            OnPropertyChanged(nameof(KillSummary));
            State = Players.Count == 0 ? "该场对局未提供玩家详情。" : $"已读取 {Players.Count} 名玩家 · 悬停图标查看说明";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 关闭窗口主动取消后不再写入界面状态。
        }
        catch (Exception ex)
        {
            State = MainViewModel.FriendlyError(ex) + " 可重新读取或重新打开本局详情重试。";
        }
        finally { IsLoading = false; }
    }
    #endregion
}

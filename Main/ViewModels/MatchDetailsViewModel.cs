using System.Collections.ObjectModel;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed class MatchDetailsViewModel(MatchRecord match, PlayerProfile? self, bool demo = false) : ObservableObject
{
    #region 属性
    private bool _isLoading;
    private string _state = "正在读取该场对局的全员详情…";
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
                    new MatchPlayer(i < 5 ? "队友" : "对手", i < 5 ? 100 : 200, $"演示玩家{i + 1}#演示", i == 0,
                        match with { ChampionId = new[] { 103, 64, 89, 145, 516 }[i % 5], Kills = 4 + i,
                            Deaths = 2 + i % 4, Assists = 8 + i, Win = i < 5 }, 12500 + i * 1800, 11000 + i * 650)).ToArray());
            }
            else
            {
                var connection = await LcuConnectionDiscovery.DiscoverAsync(token);
                if (connection is null) { State = "客户端未连接。请登录客户端后重新打开本局详情。"; return; }
                // 详情窗口拥有自己的连接和取消令牌，关闭时等待释放，不受主界面阶段切换影响。
                using var api = new LcuClient(connection);
                var profile = self ?? await api.GetCurrentProfileAsync(token);
                details = await api.GetMatchDetailsAsync(match.GameId, profile, token);
            }
            token.ThrowIfCancellationRequested();
            Players.Clear();
            foreach (var player in details.Players)
                Players.Add(player with { Record = player.Record with
                    { ChampionName = GameIconCatalog.Find("champions", player.Record.ChampionId)?.Name ?? player.Record.ChampionName } });
            State = Players.Count == 0 ? "该场对局未提供玩家详情。" : $"已读取 {Players.Count} 名玩家 · 悬停图标查看说明 · 可横向滚动查看更多统计";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 关闭窗口主动取消后不再写入界面状态。
        }
        catch (Exception ex)
        {
            State = MainViewModel.FriendlyError(ex) + " 关闭后重新打开本局详情可重试。";
        }
        finally { IsLoading = false; }
    }
    #endregion
}

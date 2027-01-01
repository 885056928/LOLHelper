using System.Collections.ObjectModel;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed class MatchDetailsViewModel(MatchRecord match, PlayerProfile? self, bool demo = false,
    MatchHistoryDatabase? database = null, bool offline = false, bool refresh = false) : ObservableObject
{
    #region 属性
    private bool _isLoading;
    private string _state = "正在读取该场对局的全员详情…";
    private IReadOnlyList<MatchTeamViewModel> _teams = [];
    public bool HasPlayers => Players.Count > 0;
    internal MainViewModel? SettingsOwner { get; init; }
    internal Action<MatchRecord>? CompletePersonalRecord { get; init; }
    internal bool Demo => demo;
    internal string ReviewOwner => self?.Puuid ?? "";
    internal bool CanRefreshTimeline => !demo && self is not null;
    public string StartedAtText => match.StartedAtText;
    public string Mode => match.Mode;
    public string DurationText => match.DurationText;
    public string KillSummary => Teams.Count == 2 ? $"{Teams[0].Players.Sum(x => x.Record.Kills)} / {Teams[1].Players.Sum(x => x.Record.Kills)}" : "未提供";
    public IReadOnlyList<MatchTeamViewModel> Teams { get => _teams; private set => Set(ref _teams, value); }
    public string Title => $"{(demo ? "演示 · " : "")}{match.Mode} · {match.StartedAtText} · {match.DurationText}";
    public string SourceHint => demo ? "演示数据：不连接客户端。" : "该场历史对局的公开数据；包含双方玩家的最终配置。";
    public string State { get => _state; private set => Set(ref _state, value); }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public ObservableCollection<MatchPlayer> Players { get; } = [];
    #endregion

    #region 命令
    #endregion

    #region 方法
    internal static MatchDetails CreateDemoDetails(MatchRecord match, PlayerProfile? self)
    {
        // 演示全员详情单独生成，并明确标注；不会补进真实接口缺失的字段。
        return new MatchDetails(match.GameId, Enumerable.Range(0, 10).Select(i =>
            new MatchPlayer(i < 5 ? "队友" : "对手", i < 5 ? 100 : 200, i == 0 ? self?.Name ?? "演示玩家1#演示" : $"演示玩家{i + 1}#演示", i == 0,
                // 本人的演示配置必须与左侧所选战绩一致，不能显示相反胜负或另一份 KDA。
                i == 0 ? match : match with { ChampionId = new[] { 103, 64, 89, 145, 516 }[i % 5], Kills = 4 + i,
                    Deaths = 2 + i % 4, Assists = 8 + i, Win = i < 5 ? match.Win : match.Win is { } win ? !win : null },
                12500 + (i * 7 % 10) * 1800, 11000 + (i * 3 % 10) * 650)
            {
                ParticipantId = i + 1, Puuid = "demo-" + i, DamageTaken = 8000 + (i * 9 % 10) * 3000,
                TotalHeal = i * 870, AllyShielding = i % 3 * 540, VisionScore = 10 + i * 3,
                TurretDamage = i * 320, CrowdControlSeconds = 5 + i * 3
            }).ToArray());
    }

    public async Task LoadAsync(CancellationToken token)
    {
        IsLoading = true;
        try
        {
            MatchDetails details;
            if (demo)
            {
                details = CreateDemoDetails(match, self);
            }
            else
            {
                var result = database is not null && self is not null
                    ? await database.GetDetailsAsync(self, match.GameId, offline ? null : FetchDetailsAsync, token, refresh)
                    : offline ? null : await FetchDetailsAsync(token);
                if (result is null)
                {
                    State = database?.Warning ?? "本地尚未保存本局详情，连接客户端后可读取。";
                    return;
                }
                details = result;
            }
            token.ThrowIfCancellationRequested();
            if (!demo && self is not null && details.PersonalRecord(self.Puuid) is { } personal)
            {
                UpdateSummary(personal);
                CompletePersonalRecord?.Invoke(personal);
            }
            Players.Clear();
            foreach (var player in details.Players)
                Players.Add(player with { Record = player.Record with
                    { ChampionName = GameIconCatalog.Find("champions", player.Record.ChampionId)?.Name ?? player.Record.ChampionName } });
            // 依照接口真实 TeamId 分组，包含本人的队伍优先，不固定为蓝方或猜测双方人数。
            Teams = Players.GroupBy(x => x.TeamId).OrderByDescending(x => x.Any(p => p.IsSelf)).ThenBy(x => x.Key)
                .Select(x => new MatchTeamViewModel(x.ToArray())).ToArray();
            OnPropertyChanged(nameof(KillSummary));
            OnPropertyChanged(nameof(HasPlayers));
            State = details.RefreshNotice ?? (Players.Count == 0 ? "该场对局未提供玩家详情。" : $"已读取 {Players.Count} 名玩家 · 悬停图标查看说明");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 关闭窗口主动取消后不再写入界面状态。
        }
        catch (Exception ex)
        {
            State = MainViewModel.FriendlyError(ex) + " 可重新读取或重新打开本局详情重试。";
        }
        finally
        {
            IsLoading = false;
        }
    }

    internal void UpdateSummary(MatchRecord updated)
    {
        var merged = match.CompleteFrom(updated);
        if (merged == match)
        {
            return;
        }
        match = merged;
        OnPropertyChanged(nameof(StartedAtText));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(Title));
    }

    internal PlayerNotebookViewModel? CreateNotebook(MatchPlayer player)
    {
        if (player.IsSelf || string.IsNullOrWhiteSpace(player.Puuid) || string.IsNullOrWhiteSpace(self?.Puuid) ||
            self.Puuid == player.Puuid || !demo && database is null)
        {
            return null;
        }
        var book = new PlayerNotebookViewModel(demo ? null : database, self.Puuid, player.Puuid, player.Name);
        if (demo)
        {
            book.Apply(PlayerNote.Empty, [new Encounter(match, player.Record, player.TeamId == 100)]);
        }
        return book;
    }

    internal async Task<MatchTimeline?> LoadTimelineAsync(bool reload, CancellationToken token)
    {
        if (demo)
        {
            return Diagnostics.TimelineDemo.Create(match);
        }
        if (self is null)
        {
            return null;
        }
        var source = Players.FirstOrDefault()?.Record is { PlatformId.Length: > 0 } record ? record : match;
        async Task<MatchTimeline> FetchAsync(CancellationToken ct)
        {
            var connection = await LcuConnectionDiscovery.DiscoverAsync(ct);
            if (connection is null)
            {
                throw new System.Net.Http.HttpRequestException("客户端未连接。");
            }
            using var api = new LcuClient(connection);
            var timeline = await api.GetTimelineAsync(self, source, Players, ct);
            // 独立详情在断线、重连期间仍可打开，落盘前再次核实读取所属的账号。
            if ((await api.GetCurrentProfileAsync(ct)).Puuid != self.Puuid)
            {
                throw new InvalidOperationException("账号已切换，请重新打开复盘。");
            }
            return timeline;
        }

        // 离线恢复的详情可能在客户端重连后仍然显示；仅显式重读时再尝试连接。
        var cacheOnly = offline && !reload;
        if (database is not null)
        {
            return await database.GetTimelineAsync(self, source, cacheOnly ? null : FetchAsync, reload, token);
        }
        return cacheOnly ? null : await FetchAsync(token);
    }

    private async Task<MatchDetails> FetchDetailsAsync(CancellationToken token)
    {
        var connection = await LcuConnectionDiscovery.DiscoverAsync(token);
        if (connection is null) throw new System.Net.Http.HttpRequestException("客户端未连接。");
        // 详情窗口独立持有连接，重新核对身份，避免切换账号后把新响应写进旧账号的缓存。
        using var api = new LcuClient(connection);
        var current = await api.GetCurrentProfileAsync(token);
        if (self is not null && current.Puuid != self.Puuid)
            throw new InvalidOperationException("客户端账号已切换。");
        return await api.GetMatchDetailsAsync(match.GameId, current, token);
    }
    #endregion
}

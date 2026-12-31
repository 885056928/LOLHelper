using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed partial class MainViewModel
{
    #region 方法
    internal async Task RestoreHistoryAsync(CancellationToken token)
    {
        if (_historyDatabase is null || _demo) return;
        var owner = await _historyDatabase.ReadLastProfileAsync(token);
        if (owner is null)
        {
            if (_historyDatabase.Warning is { } warning) PersonalState = warning;
            return;
        }
        var history = await _historyDatabase.ReadHistoryAsync(owner, owner, token);
        token.ThrowIfCancellationRequested();
        // 离线身份只用于复盘，不能绑定自动接受、点赞或排队状态。
        _historyOwner = owner;
        ProfileName = owner.Name;
        ProfileLevel = $"等级 {owner.Level}";
        ShowPersonalHistory(history);
        ShowOfflineStatus();
    }

    private void ShowOfflineStatus()
    {
        PersonalState = _historyDatabase?.Warning ?? $"离线 · 本地 {PersonalCount} 局 · 连接客户端后同步";
        OnPropertyChanged(nameof(DetailsHint));
    }

    private async Task SetConnectedProfileAsync(PlayerProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Puuid)) throw new System.Text.Json.JsonException("登录账号缺少 PUUID。");
        var changed = _historyOwner?.Puuid != profile.Puuid;
        if (changed)
        {
            HistoryAccountChanging?.Invoke(this, EventArgs.Empty);
            SelectedPersonalMatch = null;
            await StopPersonalDetailsAsync();
            ClearHistoryFilters();
            PersonalMatches.Clear();
            NotifyPersonalSummary();
            PersonalState = "正在读取个人战绩…";
            Rank = "等待读取段位";
        }
        _historyOwner = profile;
        ApplyProfile(profile);
        // 若离线时选中了未保存的场次，重连后按原选择继续读取。
        if (!changed && SelectedPersonalMatch is not null && PersonalDetails?.Players.Count is not > 0)
            ReloadPersonalDetails();
    }

    private void ShowPersonalHistory(IReadOnlyList<MatchRecord> history)
    {
        var selectedGameId = SelectedPersonalMatch?.GameId;
        PersonalMatches.Clear();
        // 同步请求可能早于结算完成，保留已经核实的本局和稍后到达的胜点。
        if (ReportMatch is { } report && !history.Any(x => x.GameId == report.GameId))
        {
            history = history.Append(report).OrderByDescending(x => x.StartedAt).ToArray();
        }
        foreach (var match in history)
        {
            PersonalMatches.Add(match with
            {
                ChampionName = GameIconCatalog.ChampionName(match.ChampionId, match.ChampionName),
                LeaguePointsDelta = match.GameId == _reportGame.Id ? _reportPoints ?? match.LeaguePointsDelta : match.LeaguePointsDelta
            });
        }
        NotifyPersonalSummary(selectedGameId);
    }

    private async Task LoadPlayerHistoryAsync(LcuClient api, PlayerRowViewModel row, PlayerProfile player, CancellationToken token)
    {
        var owner = _profile!;
        if (player.Puuid == owner.Puuid && PersonalMatches.Count > 0)
        {
            row.SetHistory(RecentPersonalMatches);
        }
        else if (_historyDatabase is null || player.Puuid == owner.Puuid)
        {
            var history = await api.GetHistoryAsync(player, token);
            token.ThrowIfCancellationRequested();
            row.SetHistory(history);
        }
        else
        {
            // 名单可见且身份解析成功后才查历史，不能从旧记录反推匿名玩家。
            var cached = await _historyDatabase.ReadHistoryAsync(owner, player, token);
            token.ThrowIfCancellationRequested();
            if (cached.Count > 0)
            {
                row.SetHistory(cached);
                NotifyTeamLabels();
            }
            var history = await _historyDatabase.SyncAsync(api, owner, player, cached, token);
            token.ThrowIfCancellationRequested();
            if (cached.Count == 0 || !ReferenceEquals(history, cached)) row.SetHistory(history);
        }
        NotifyTeamLabels();
    }
    #endregion
}

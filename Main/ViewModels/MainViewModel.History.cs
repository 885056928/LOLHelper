using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed partial class MainViewModel
{
    #region 方法
    internal AdvancedHistoryViewModel CreateAdvancedHistory()
    {
        return new AdvancedHistoryViewModel(PersonalMatches, _historyOwner, _demo ? null : _historyDatabase, Preferences, _demo);
    }

    internal PersonalStatsViewModel CreatePersonalStats()
    {
        // 分析使用打开时的完整列表，不受战绩页搜索和当前页码影响。
        return new PersonalStatsViewModel(PersonalMatches, _historyOwner, _demo ? null : _historyDatabase, _demo, this);
    }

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

    private Action<MatchRecord> CreateHistoryUpdater(string? owner)
    {
        // 详情窗口可以跨越账号切换，回填前重新检查归属。
        return match =>
        {
            if (owner is not null && _historyOwner?.Puuid == owner)
            {
                CompletePersonalHistory(match);
            }
        };
    }

    private void CompletePersonalHistory(MatchRecord match)
    {
        var saved = PersonalMatches.FirstOrDefault(x => x.GameId == match.GameId);
        if (saved is null)
        {
            return;
        }
        var updated = saved.CompleteFrom(match);
        if (updated != saved)
        {
            PersonalMatches[PersonalMatches.IndexOf(saved)] = updated with
            {
                ChampionName = GameIconCatalog.ChampionName(updated.ChampionId, updated.ChampionName)
            };
            if (saved.StartedAt != updated.StartedAt)
            {
                ShowPersonalHistory(PersonalMatches.OrderByDescending(x => x.StartedAt).ThenByDescending(x => x.GameId).ToArray());
            }
            else
            {
                NotifyPersonalSummary();
            }
        }
    }

    private void ShowPersonalHistory(IReadOnlyList<MatchRecord> history)
    {
        var selectedGameId = SelectedPersonalMatch?.GameId;
        // 请求在途时详情或胜点可能已补齐，保留这些较晚到达的字段。
        var latest = PersonalMatches.ToDictionary(x => x.GameId);
        PersonalMatches.Clear();
        // 同步请求可能早于结算完成，保留已经核实的本局和稍后到达的胜点。
        if (ReportMatch is { } report && !history.Any(x => x.GameId == report.GameId))
        {
            history = history.Append(report).OrderByDescending(x => x.StartedAt).ToArray();
        }
        foreach (var item in history)
        {
            var match = latest.TryGetValue(item.GameId, out var saved) ? saved.CompleteFrom(item) : item;
            PersonalMatches.Add(match with
            {
                ChampionName = GameIconCatalog.ChampionName(match.ChampionId, match.ChampionName),
                LeaguePointsDelta = match.LeaguePointsDelta ?? (match.GameId == _reportGame.Id ? _reportPoints : null)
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

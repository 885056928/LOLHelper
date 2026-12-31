using System.Windows.Input;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed partial class MainViewModel
{
    #region 属性
    private (long Id, int Queue) _reportGame;
    private int? _reportPoints;
    private CancellationTokenSource? _reportCancellation;
    internal Task ReportTask { get; private set; } = Task.CompletedTask;
    private bool _reportVisible;
    private MatchRecord? _reportMatch;
    private string _reportShares = "";
    private string _reportStatus = "";

    public bool ReportVisible { get => _reportVisible; private set => Set(ref _reportVisible, value); }
    public MatchRecord? ReportMatch { get => _reportMatch; private set => Set(ref _reportMatch, value); }
    public string ReportShares { get => _reportShares; private set => Set(ref _reportShares, value); }
    public string ReportStatus { get => _reportStatus; private set => Set(ref _reportStatus, value); }
    #endregion

    #region 命令
    public ICommand OpenReportCommand { get; }
    public ICommand DismissReportCommand { get; }
    #endregion

    #region 方法
    private void DismissReport(object? parameter)
    {
        ReportVisible = false;
    }

    private void OpenReport(object? parameter)
    {
        if (PersonalMatches.FirstOrDefault(x => x.GameId == ReportMatch?.GameId) is { } match)
        {
            ReportVisible = false;
            OpenRecentMatch(match);
        }
    }

    internal async Task ObserveReportAsync(LcuClient api, PlayerProfile owner, string phase, CancellationToken token)
    {
        if (phase is "GameStart" or "InProgress" or "Reconnect")
        {
            if (api.CurrentGame.Id > 0 && _reportGame.Id != api.CurrentGame.Id)
            {
                await StopReportAsync();
                _reportGame = api.CurrentGame;
            }
            else if (api.CurrentGame.Queue > 0 && _reportGame.Queue == 0)
            {
                _reportGame = api.CurrentGame;
            }
            return;
        }
        if (_reportGame.Id == 0 || _reportCancellation is not null ||
            phase is not ("WaitingForStats" or "PreEndOfGame" or "EndOfGame" or "Lobby" or "Matchmaking"))
        {
            return;
        }
        // 结算常常晚于自动返回大厅。任务跟随对局和登录账号，跨阶段继续，不占用自动操作的串行循环。
        _reportCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        ReportTask = CollectReportAsync(api, owner, _reportCancellation.Token);
    }

    internal async Task StopReportAsync()
    {
        if (_reportCancellation is not null)
        {
            _reportCancellation.Cancel();
            await ReportTask;
            _reportCancellation.Dispose();
            _reportCancellation = null;
        }
        _reportGame = default;
        _reportPoints = null;
        ReportVisible = false;
        ReportMatch = null;
        ReportShares = "";
        ReportStatus = "";
    }

    private async Task CollectReportAsync(LcuClient api, PlayerProfile owner, CancellationToken token)
    {
        var (id, queue) = _reportGame;
        var saved = true;
        const int attempts = 20;
        try
        {
            for (var attempt = 1; attempt <= attempts; attempt++)
            {
                if (queue is 420 or 440 && !_reportPoints.HasValue)
                {
                    _reportPoints = PersonalMatches.FirstOrDefault(x => x.GameId == id && x.QueueId == queue)?.LeaguePointsDelta
                        ?? await ReadReportPointsAsync(api, id, queue, token);
                    token.ThrowIfCancellationRequested();
                    if (_reportPoints is int points)
                    {
                        if (_historyDatabase is not null)
                        {
                            saved &= await _historyDatabase.SaveLeaguePointsAsync(owner, id, points, token);
                        }
                        token.ThrowIfCancellationRequested();
                        if (PersonalMatches.Any(x => x.GameId == id && x.LeaguePointsDelta != points))
                        {
                            ShowPersonalHistory(PersonalMatches.ToArray());
                        }
                    }
                }
                if (ReportMatch is { QueueId: 2400, AugmentIds.Count: 0 } early)
                {
                    // 结算列表和详情可能先后补回强化。先看正在同步的列表，缺失时复用战报重试预算。
                    // 战报已经展示，不重新弹出被用户关闭的窗口。
                    var completed = PersonalMatches.FirstOrDefault(x => x.GameId == id && x.AugmentIds.Count > 0)
                        ?? await ReadReportMatchAsync(api, owner, id, queue, token);
                    token.ThrowIfCancellationRequested();
                    if (completed is not null)
                    {
                        ReportMatch = early.CompleteFrom(completed);
                        CompletePersonalHistory(completed);
                    }
                }
                if (ReportMatch is null)
                {
                    var match = await ReadReportMatchAsync(api, owner, id, queue, token);
                    token.ThrowIfCancellationRequested();
                    // 极少数对局只返回个人列表，重试结束仍可展示同一局的基础战报。
                    if (match is null && attempt == attempts)
                    {
                        match = PersonalMatches.FirstOrDefault(x => x.GameId == id && (queue == 0 || x.QueueId == queue));
                        ReportShares = "客户端未提供队伍贡献数据";
                    }
                    if (match is not null)
                    {
                        queue = match.QueueId;
                        if (_historyDatabase is not null)
                        {
                            saved &= await _historyDatabase.SaveReportMatchAsync(owner, match, token);
                        }
                        token.ThrowIfCancellationRequested();
                        ReportMatch = match with { ChampionName = GameIconCatalog.ChampionName(match.ChampionId, match.ChampionName) };
                        CompletePersonalHistory(match);
                        ReportVisible = true;
                        _refreshRequested = true;
                    }
                }

                var waiting = queue is 420 or 440 && !_reportPoints.HasValue;
                if (ReportMatch is { } report)
                {
                    if (report.LeaguePointsDelta != _reportPoints)
                    {
                        ReportMatch = report with { LeaguePointsDelta = _reportPoints };
                    }
                    if (!PersonalMatches.Any(x => x.GameId == id))
                    {
                        ShowPersonalHistory(PersonalMatches.ToArray());
                    }
                    var pointsState = waiting ? (attempt < attempts ? " · 等待胜点" : " · 胜点未提供") : "";
                    var missingAugments = report is { QueueId: 2400, AugmentIds.Count: 0 };
                    var augmentState = missingAugments ? (attempt < attempts ? " · 等待强化" : " · 强化未提供") : "";
                    ReportStatus = $"{report.Mode} · {report.DurationText}{pointsState}{augmentState}" + (saved ? "" : " · 本地保存失败");
                    if (!waiting && !missingAugments)
                    {
                        return;
                    }
                }
                if (attempt < attempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), token);
                }
            }
            // 重试预算耗尽后安排一次常规列表同步，后续由重连或手动刷新继续补齐。
            _refreshRequested = true;
            if (ReportMatch is null)
            {
                Notice = "客户端尚未提供本局完整战报，请稍后刷新个人战绩。";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 切换账号、进入下一局或退出时，不再发布上一局的结果。
        }
        catch (Exception ex)
        {
            Notice = "赛后战报读取失败：" + FriendlyError(ex);
        }
    }

    internal async Task RecoverReportAsync(LcuClient api, PlayerProfile owner, CancellationToken token)
    {
        if (_historyDatabase is null || !ReportTask.IsCompleted || _historyOwner?.Puuid != owner.Puuid)
        {
            return;
        }
        // 通知只保留当前一条。重连或手动刷新时只核对最近一场排位，不能从段位差推算。
        var match = PersonalMatches.FirstOrDefault(x => x.QueueId is 420 or 440);
        if (match is not { GameId: > 0, LeaguePointsDelta: null })
        {
            return;
        }
        var points = await ReadReportPointsAsync(api, match.GameId, match.QueueId, token);
        token.ThrowIfCancellationRequested();
        if (points is not int delta || !ReportTask.IsCompleted)
        {
            return;
        }
        // 列表请求在途时可能已经换号，同场玩家的胜点不能混用。
        if ((await api.GetCurrentProfileAsync(token)).Puuid != owner.Puuid ||
            !await _historyDatabase.SaveLeaguePointsAsync(owner, match.GameId, delta, token))
        {
            return;
        }
        token.ThrowIfCancellationRequested();
        CompletePersonalHistory(match with { LeaguePointsDelta = delta });
        if (_reportGame.Id == match.GameId && ReportMatch is { } report)
        {
            _reportPoints = delta;
            ReportMatch = report with { LeaguePointsDelta = delta };
            ReportStatus = $"{report.Mode} · {report.DurationText} · 胜点已补齐";
        }
    }

    private static async Task<int?> ReadReportPointsAsync(LcuClient api, long id, int queue, CancellationToken token)
    {
        try
        {
            return await api.GetLeaguePointsDeltaAsync(id, queue, token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine("胜点通知暂不可用：" + ex.GetType().Name);
            return null;
        }
    }

    private async Task<MatchRecord?> ReadReportMatchAsync(LcuClient api, PlayerProfile owner, long id, int queue, CancellationToken token)
    {
        try
        {
            var details = _historyDatabase is null ? await api.GetMatchDetailsAsync(id, owner, token)
                : await _historyDatabase.GetDetailsAsync(owner, id, ct => api.GetMatchDetailsAsync(id, owner, ct), token, refresh: true);
            token.ThrowIfCancellationRequested();
            var self = details?.PersonalRecord(owner.Puuid) is not null ? details.Players.Single(x => x.IsSelf) : null;
            if (self is null || self.Record.StartedAt == DateTimeOffset.MinValue || !self.Record.Win.HasValue ||
                self.Record.ChampionId <= 0 || queue != 0 && self.Record.QueueId != queue)
            {
                return null;
            }
            var team = new MatchTeamViewModel(details!.Players.Where(p => p.TeamId == self.TeamId).ToArray());
            var totals = MatchStatsViewModel.TeamTotals(team);
            ReportShares = $"参团 {MatchStatsViewModel.Participation(self, totals.Kills)}    伤害 {MatchStatsViewModel.Share(self.DamageToChampions, totals.Damage)}    经济 {MatchStatsViewModel.Share(self.GoldEarned, totals.Gold)}";
            return self.Record;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine("本局详情尚未就绪：" + ex.GetType().Name);
            return null;
        }
    }
    #endregion
}

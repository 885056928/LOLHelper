using LCU_API;

namespace Main.ViewModels;

public sealed partial class MainViewModel
{
    #region 属性
    private bool _isMayhemRankingAvailable;
    private CancellationTokenSource? _rankingCancellation;
    private Task _rankingTask = Task.CompletedTask;
    private bool _rankingLoadedForSelection;
    private bool _rankingRefreshRequested;
    public MayhemRankingsViewModel MayhemRankings { get; } = new();
    public int ClientProcessId { get; private set; }
    public event EventHandler? ClientWindowObserved;
    public bool IsMayhemRankingAvailable
    {
        get => _isMayhemRankingAvailable;
        private set => Set(ref _isMayhemRankingAvailable, value);
    }
    #endregion

    #region 方法
    private void RequestMayhemRankingRefresh(object? sender, EventArgs e) => _rankingRefreshRequested = true;

    internal void ApplyMayhemSelection(bool isMayhemSelection)
    {
        IsMayhemRankingAvailable = IsInChampionSelect && isMayhemSelection;
        if (!IsMayhemRankingAvailable) MayhemRankings.Clear();
    }

    private async Task ObserveMayhemRankingsAsync(LcuClient api, bool isMayhemSelection, int championId, CancellationToken token)
    {
        ApplyMayhemSelection(isMayhemSelection);
        var championChanged = MayhemRankings.SelectedChampionId != championId;
        if (IsMayhemRankingAvailable) MayhemRankings.SelectChampion(championId);
        ClientWindowObserved?.Invoke(this, EventArgs.Empty);
        if (!IsMayhemRankingAvailable)
        {
            await StopMayhemRankingsAsync();
            return;
        }
        if (_rankingLoadedForSelection && !_rankingRefreshRequested && !championChanged) return;
        var force = _rankingRefreshRequested;
        await StopMayhemRankingsAsync();
        _rankingLoadedForSelection = true;
        _rankingRefreshRequested = false;
        _rankingCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        // 排行榜有独立的取消与等待所有权，不排在200局战绩后面，也不阻塞自动接受的监控循环。
        _rankingTask = LoadMayhemRankingsAsync(api, force, championId, _rankingCancellation.Token);
    }

    private async Task LoadMayhemRankingsAsync(LcuClient api, bool force, int championId, CancellationToken token)
    {
        MayhemRankings.BeginLoading();
        try
        {
            var version = await api.GetGameVersionAsync(token);
            var result = await api.GetMayhemRankingsAsync(version, LcuClient.MayhemRankingDirectory, force, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_api, api) || !IsMayhemRankingAvailable) return;
            MayhemRankings.Apply(result, version);
            if (championId > 0)
            {
                try
                {
                    var patch = Version.Parse(version.Split('+')[0]);
                    if (result.Rankings.Patch != $"{patch.Major}.{patch.Minor}" || result.IsStale)
                        throw new InvalidOperationException("榜单尚未同步当前版本。");
                    var champion = result.Rankings.Champions.FirstOrDefault(x => x.ChampionId == championId)
                        ?? throw new InvalidOperationException("当前英雄尚未收录。");
                    var recommendations = await api.GetMayhemChampionRecommendationsAsync(champion, result.Rankings.Patch, LcuClient.MayhemRankingDirectory, force, token);
                    token.ThrowIfCancellationRequested();
                    if (ReferenceEquals(_api, api) && IsMayhemRankingAvailable) MayhemRankings.ApplyRecommendations(recommendations);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    token.ThrowIfCancellationRequested();
                    if (MayhemRankings.SelectedChampionId == championId) MayhemRankings.FailRecommendations(FriendlyError(ex));
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 更换英雄、离开选人或关闭应用后，不发布旧任务的结果。
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_api, api) && IsMayhemRankingAvailable) MayhemRankings.Fail(FriendlyError(ex));
        }
    }

    private async Task StopMayhemRankingsAsync()
    {
        if (_rankingCancellation is not null) await _rankingCancellation.CancelAsync();
        await _rankingTask;
        _rankingCancellation?.Dispose();
        _rankingCancellation = null;
        _rankingTask = Task.CompletedTask;
        _rankingLoadedForSelection = false;
    }
    #endregion
}

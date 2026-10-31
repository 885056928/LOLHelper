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

    internal void ApplyMayhemSelection(bool awaitingChampion)
    {
        IsMayhemRankingAvailable = IsInChampionSelect && awaitingChampion;
        if (!IsMayhemRankingAvailable) MayhemRankings.Clear();
    }

    private async Task ObserveMayhemRankingsAsync(LcuClient api, bool awaitingChampion, CancellationToken token)
    {
        ApplyMayhemSelection(awaitingChampion);
        ClientWindowObserved?.Invoke(this, EventArgs.Empty);
        if (!IsMayhemRankingAvailable)
        {
            await StopMayhemRankingsAsync();
            return;
        }
        if (_rankingLoadedForSelection && !_rankingRefreshRequested) return;
        var force = _rankingRefreshRequested;
        await StopMayhemRankingsAsync();
        _rankingLoadedForSelection = true;
        _rankingRefreshRequested = false;
        _rankingCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        // 排行榜有独立的取消与等待所有权，不排在200局战绩后面，也不阻塞自动接受的监控循环。
        _rankingTask = LoadMayhemRankingsAsync(api, force, _rankingCancellation.Token);
    }

    private async Task LoadMayhemRankingsAsync(LcuClient api, bool force, CancellationToken token)
    {
        MayhemRankings.BeginLoading();
        try
        {
            var version = await api.GetGameVersionAsync(token);
            var result = await api.GetMayhemRankingsAsync(version, LcuClient.MayhemRankingDirectory, force, token);
            token.ThrowIfCancellationRequested();
            if (ReferenceEquals(_api, api) && IsMayhemRankingAvailable) MayhemRankings.Apply(result, version);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 选定英雄、离开选人或关闭应用后，不发布旧窗口的结果。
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

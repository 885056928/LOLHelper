namespace Main.ViewModels;

public sealed partial class MainViewModel
{
    #region 属性
    private bool _augmentOverlayEnabled = true;
    private bool _isMayhemGame;
    private MayhemAdviceViewModel? _mayhemAdvice;
    public MayhemAdviceViewModel? MayhemAdvice
    {
        get => _mayhemAdvice;
        private set => Set(ref _mayhemAdvice, value);
    }
    internal string ObservedPatch => AugmentStatsViewModel.PatchOf(_gameVersion ?? "");
    private string _augmentOverlayStatus = "强化评级：等待海克斯对局；需无边框窗口和Windows中文OCR";
    public bool AugmentOverlayEnabled
    {
        get => _augmentOverlayEnabled;
        set
        {
            if (Set(ref _augmentOverlayEnabled, value)) AugmentOverlayStatus = value ? "强化评级：等待识别" : "强化评级：已关闭";
        }
    }
    public bool IsMayhemGame { get => _isMayhemGame; private set => Set(ref _isMayhemGame, value); }
    public string AugmentOverlayStatus { get => _augmentOverlayStatus; internal set => Set(ref _augmentOverlayStatus, value); }
    #endregion
    #region 方法
    private void ResetAugmentOverlayGame(bool reconnecting = false)
    {
        IsMayhemGame = false;
        if (!reconnecting)
        {
            MayhemAdvice = null;
        }
    }

    internal void ApplyMayhemGame(long gameId, int queue, int championId)
    {
        if (queue != 2400)
        {
            ResetAugmentOverlayGame();
            return;
        }
        // 只有同一对局才保留手工确认项。缺少编号时仅开启原有全局评级。
        if (gameId <= 0)
        {
            MayhemAdvice = null;
        }
        else if (MayhemAdvice?.GameId != gameId || MayhemAdvice.ChampionId != championId)
        {
            var previous = MayhemAdvice;
            MayhemAdvice = new MayhemAdviceViewModel(gameId, championId, PersonalMatches,
                previous?.GameId == gameId ? previous.ConfirmedIds : []);
        }
        IsMayhemGame = true;
    }

    private async Task ObserveAugmentOverlayGameAsync(CancellationToken token)
    {
        if (_phase is not ("InProgress" or "Reconnect"))
        {
            return;
        }
        try
        {
            var api = _api!;
            var game = api.CurrentGame;
            if (game.Id > 0)
            {
                ApplyMayhemGame(game.Id, game.Queue, api.CurrentMayhemChampionId);
                return;
            }
            var queue = await api.GetCurrentQueueIdAsync(token);
            token.ThrowIfCancellationRequested();
            ApplyMayhemGame(0, queue, 0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            ResetAugmentOverlayGame();
            AugmentOverlayStatus = "强化评级：模式读取失败，等待重试。";
            System.Diagnostics.Debug.WriteLine("强化评级模式读取失败：" + ex.GetType().Name);
        }
    }
    #endregion
}

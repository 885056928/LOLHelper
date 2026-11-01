namespace Main.ViewModels;

public sealed partial class MainViewModel
{
    #region 属性
    private bool _augmentOverlayEnabled = true;
    private bool _isMayhemGame;
    private int _overlayQueueId;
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
    private void ResetAugmentOverlayGame()
    {
        IsMayhemGame = false;
        _overlayQueueId = 0;
    }

    private async Task ObserveAugmentOverlayGameAsync(CancellationToken token)
    {
        if (_phase is not ("InProgress" or "Reconnect")) return;
        try
        {
            if (_overlayQueueId == 0) _overlayQueueId = await _api!.GetCurrentQueueIdAsync(token);
            token.ThrowIfCancellationRequested();
            IsMayhemGame = _overlayQueueId == 2400;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            IsMayhemGame = false;
            AugmentOverlayStatus = "强化评级：模式读取失败，等待重试。";
            System.Diagnostics.Debug.WriteLine("强化评级模式读取失败：" + ex.GetType().Name);
        }
    }
    #endregion
}

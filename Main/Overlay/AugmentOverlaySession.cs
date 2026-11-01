using System.ComponentModel;
using LCU_API;
using Main.ViewModels;
using Main.Views;

namespace Main.Overlay;

/// <summary>负责游戏画面的只读识别与显示；不注入游戏，不发送按键或选择操作。</summary>
internal sealed class AugmentOverlaySession
{
    public AugmentOverlaySession(MainViewModel model) => _model = model;

    private readonly MainViewModel _model;
    private readonly AugmentOverlayWindow _window = new();
    private CancellationTokenSource? _session;
    private bool _closed;
    private bool _blocked;
    private AugmentSelectionTracker? _selection;
    private GameFrameBounds? _observedBounds;
    private bool Eligible => _model.AugmentOverlayEnabled && _model.IsMayhemGame;

    public void Hide()
    {
        _selection?.Reset();
        _observedBounds = null;
        if (!_closed) _window.Hide();
    }

    internal void CheckForeground(GameFrameBounds? current)
    {
        // 前台事件会排队；回到同一个游戏窗口后到达的旧事件不能再次隐藏刚更新的标签。
        if (current is null || current != _observedBounds) Hide();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.AugmentOverlayEnabled) or nameof(MainViewModel.IsMayhemGame)) _blocked = false;
        if (!Eligible)
        {
            Hide();
            _session?.Cancel();
        }
    }

    public async Task RunAsync(CancellationToken token)
    {
        _model.PropertyChanged += OnModelChanged;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            do
            {
                if (!Eligible) { _blocked = false; continue; }
                if (_blocked) continue;
                _session = CancellationTokenSource.CreateLinkedTokenSource(token);
                var active = _session.Token;
                try
                {
                    _model.AugmentOverlayStatus = "强化评级：准备当前版本排行和中文识别…";
                    var connection = await LcuConnectionDiscovery.DiscoverAsync(active) ?? throw new InvalidOperationException("客户端连接不可用。");
                    AramMayhemRankings rankings;
                    using (var api = new LcuClient(connection))
                    {
                        var version = await api.GetGameVersionAsync(active);
                        var result = await api.GetMayhemRankingsAsync(version, LcuClient.MayhemRankingDirectory, token: active);
                        var patch = Version.Parse(version.Split('+')[0]);
                        if (result.IsStale || result.Rankings.Patch != $"{patch.Major}.{patch.Minor}")
                            throw new InvalidOperationException("排行未更新到当前游戏版本，请在排行榜重新读取后重开强化评级。");
                        rankings = result.Rankings;
                    }
                    var matcher = new AugmentCardMatcher(rankings);
                    _selection = new AugmentSelectionTracker(matcher);
                    await using var worker = new AugmentOcrWorker();
                    using var foreground = new GameOverlayNative.ForegroundWatcher(() =>
                    {
                        // 切出游戏立即撤下标签；排队的回调在窗口结束后也不得重新访问已关闭窗口。
                        _window.Dispatcher.InvokeAsync(() => CheckForeground(GameOverlayNative.ForegroundGame()));
                    });
                    do
                    {
                        active.ThrowIfCancellationRequested();
                        var bounds = GameOverlayNative.ForegroundGame();
                        if (bounds is null)
                        {
                            Hide();
                            _model.AugmentOverlayStatus = "强化评级：等待游戏前台窗口";
                            continue;
                        }
                        if (_observedBounds is not null && _observedBounds != bounds) Hide();
                        var frame = await worker.ReadAsync(new { bounds.X, bounds.Y, bounds.Width, bounds.Height, bounds.DpiAwareness, WindowHandle = bounds.Handle.ToInt64() }, active);
                        active.ThrowIfCancellationRequested();
                        // OCR期间可能切出、移动窗口或换分辨率，旧画面结果必须丢弃。
                        if (!Eligible || GameOverlayNative.ForegroundGame() != bounds) { Hide(); continue; }
                        var cards = _selection.Update(frame);
                        if (cards.Count == 3)
                        {
                            _window.ShowCards(bounds, frame, cards);
                            _observedBounds = bounds;
                            _model.AugmentOverlayStatus = cards.Any(x => x.IsPending) ? "强化评级：刷新中的卡片显示…，其他评级保持" :
                                "强化评级：已显示3张卡片 · " + rankings.Patch + "全局榜";
                        }
                        else
                        {
                            Hide();
                            _model.AugmentOverlayStatus = "强化评级：等待三张可识别的强化卡片";
                        }
                    } while (await timer.WaitForNextTickAsync(active));
                }
                catch (OperationCanceledException) when (active.IsCancellationRequested)
                {
                    // 阶段、开关或主窗口退出取消后，await using先释放自有OCR进程。
                }
                catch (Exception ex)
                {
                    _blocked = true;
                    _model.AugmentOverlayStatus = "强化评级暂停：" + ex.Message + " 关闭再开启可重试。";
                }
                finally
                {
                    Hide();
                    _session.Dispose();
                    _session = null;
                }
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 主窗口拥有并等待本任务，退出不是识别故障。
        }
        finally
        {
            _model.PropertyChanged -= OnModelChanged;
            _closed = true;
            _window.Close();
        }
    }
}

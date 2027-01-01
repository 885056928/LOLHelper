using System.Windows;
using System.Windows.Interop;
using Main.Overlay;
using Main.ViewModels;

namespace Main.Views;

public partial class AugmentOverlayWindow : Window
{
    public AugmentOverlayWindow()
    {
        InitializeComponent();
        DataContext = _model;
        SourceInitialized += OnSourceInitialized;
    }

    private readonly AugmentOverlayViewModel _model = new();
    private GameFrameBounds? _shownBounds;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = GameOverlayNative.GetWindowLongPtr(handle, GameOverlayNative.ExtendedStyle).ToInt64();
        GameOverlayNative.SetWindowLongPtr(handle, GameOverlayNative.ExtendedStyle, new IntPtr(style | GameOverlayNative.TransparentNoActivate));
        // WPF的IsHitTestVisible只处理托管事件；原生样式与命中测试同时保证点击能穿过窗口。
        HwndSource.FromHwnd(handle)?.AddHook(HandleMessage);
    }

    private IntPtr HandleMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0084) { handled = true; return new IntPtr(-1); }
        if (message == 0x0021) { handled = true; return new IntPtr(3); }
        return IntPtr.Zero;
    }

    internal void ShowCards(GameFrameBounds bounds, OcrFrame frame, IReadOnlyList<AugmentCard> cards,
        MayhemAdviceViewModel? advice = null)
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var toDip = HwndSource.FromHwnd(handle)?.CompositionTarget?.TransformFromDevice.M11 ?? 1;
        var scale = bounds.Width / (double)frame.Width * toDip;
        // 依据实际卡槽间距缩小标签，避免高 DPI 或小窗口下互相遮挡。识别中不保留上一张的推荐。
        var spacing = cards.Zip(cards.Skip(1), (a, b) => Math.Abs(b.MarkerCenter.X - a.MarkerCenter.X))
            .DefaultIfEmpty(frame.Width).Min() * scale;
        var factor = Math.Min(1, spacing * 0.9 / 164);
        _model.SetLabels(cards.Select(card =>
        {
            var option = card.IsPending ? null : advice?.Find(card.Id);
            var width = option is null ? 76 : 164 * factor;
            var height = option is null ? 46 : 84 * factor;
            var left = Math.Clamp(card.MarkerCenter.X * scale - width / 2, 0, Math.Max(0, bounds.Width * toDip - width));
            var top = Math.Clamp(card.MarkerCenter.Y * scale - height / 2, 0, Math.Max(0, bounds.Height * toDip - height));
            return new AugmentTierLabel(left, top, card.TierText, option, width, height);
        }).ToArray());
        if (_shownBounds != bounds || !IsVisible)
        {
            GameOverlayNative.SetWindowPos(handle, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010);
            _shownBounds = bounds;
        }
        if (!IsVisible) Show();
    }
}

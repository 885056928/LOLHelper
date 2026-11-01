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

    internal void ShowCards(GameFrameBounds bounds, OcrFrame frame, IReadOnlyList<AugmentCard> cards)
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var toDip = HwndSource.FromHwnd(handle)?.CompositionTarget?.TransformFromDevice.M11 ?? 1;
        var scale = bounds.Width / (double)frame.Width * toDip;
        _model.SetLabels(cards.Select(x => new AugmentTierLabel(x.MarkerCenter.X * scale - 38, x.MarkerCenter.Y * scale - 23, x.TierText)).ToArray());
        if (_shownBounds != bounds || !IsVisible)
        {
            GameOverlayNative.SetWindowPos(handle, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010);
            _shownBounds = bounds;
        }
        if (!IsVisible) Show();
    }
}

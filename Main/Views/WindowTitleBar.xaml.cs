using System.Windows;
using System.Windows.Controls;

namespace Main.Views;

/// <summary>共享标题栏只处理窗口视图操作，关闭仍经过宿主已有的异步清理流程。</summary>
public partial class WindowTitleBar : UserControl
{
    public WindowTitleBar() => InitializeComponent();

    public static readonly DependencyProperty TitleMarginProperty = DependencyProperty.Register(nameof(TitleMargin), typeof(Thickness),
        typeof(WindowTitleBar), new PropertyMetadata(new Thickness(180, 0, 180, 0)));
    // 窄型排行榜使用较小左侧留白；其他窗口保持原有标题位置。
    public Thickness TitleMargin { get => (Thickness)GetValue(TitleMarginProperty); set => SetValue(TitleMarginProperty, value); }

    private void OnPin(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window) window.Topmost = !window.Topmost;
    }

    private void OnMinimize(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window) window.WindowState = WindowState.Minimized;
    }

    private void OnMaximize(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window)
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();
}

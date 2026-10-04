using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Main.Views;

public partial class MatchDetailsView : UserControl
{
    // 读取生命周期由页面或窗口持有；共享视图只转交宿主的重试命令。
    public static readonly DependencyProperty RetryCommandProperty = DependencyProperty.Register(
        nameof(RetryCommand), typeof(ICommand), typeof(MatchDetailsView));
    public ICommand? RetryCommand { get => (ICommand?)GetValue(RetryCommandProperty); set => SetValue(RetryCommandProperty, value); }
    public MatchDetailsView() => InitializeComponent();
}

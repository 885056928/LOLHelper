using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace Main.Views;

public partial class MatchHistoryView : UserControl
{
    public static readonly DependencyProperty MatchesProperty = DependencyProperty.Register(nameof(Matches), typeof(IEnumerable), typeof(MatchHistoryView));
    public IEnumerable? Matches { get => (IEnumerable?)GetValue(MatchesProperty); set => SetValue(MatchesProperty, value); }
    public MatchHistoryView() => InitializeComponent();

    // 创建与关闭详情窗口属于视图行为，数据读取及状态由详情 ViewModel 负责。
    private void OnShowDetails(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LCU_API.MatchRecord match } && Window.GetWindow(this) is { } host &&
            host.DataContext is ViewModels.MainViewModel model)
        {
            // 历史详情独立于选人阶段；分析窗口自动关闭时仍能继续阅读已打开的历史对局。
            var owner = host is AnalysisWindow && Application.Current.MainWindow is MainWindow main ? main : host;
            new MatchDetailsWindow(model.CreateMatchDetails(match)) { Owner = owner }.ShowDialog();
        }
    }
}

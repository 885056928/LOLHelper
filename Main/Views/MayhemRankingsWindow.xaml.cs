using System.Windows;
using System.Windows.Input;
using Main.ViewModels;

namespace Main.Views;

public partial class MayhemRankingsWindow : Window
{
    public MayhemRankingsWindow(MayhemRankingsViewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }

    // 清除搜索后的焦点归还属于视图行为，搜索与分页状态仍由 ViewModel 管理。
    private void OnClearSearch(object sender, RoutedEventArgs e) => SearchBox.Focus();
    private void OnCloseCommand(object sender, ExecutedRoutedEventArgs e) => Close();
}

using System.Windows;
using System.Windows.Controls;

namespace Main.Views;

public partial class IconLibraryView : UserControl
{
    public IconLibraryView() => InitializeComponent();

    private void OnIconChanged(object sender, SelectionChangedEventArgs e)
    {
        // 更换条目后从说明开头阅读，避免沿用前一位英雄的技能滚动位置。
        Description?.ScrollToTop();
    }

    // 焦点属于纯视图行为，过滤和清除逻辑仍由 ViewModel 命令负责。
    private void OnClearSearch(object sender, RoutedEventArgs e) => SearchBox.Focus();
}

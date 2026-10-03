using System.Windows;
using System.Windows.Controls;

namespace Main.Views;

public partial class IconLibraryView : UserControl
{
    public IconLibraryView() => InitializeComponent();
    // 焦点属于纯视图行为，过滤和清除逻辑仍由 ViewModel 命令负责。
    private void OnClearSearch(object sender, RoutedEventArgs e) => SearchBox.Focus();
}

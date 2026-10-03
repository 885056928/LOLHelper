using System.Windows;
using System.Windows.Input;
using Main.ViewModels;

namespace Main.Views;

public partial class AnalysisWindow : Window
{
    public AnalysisWindow(MainViewModel model)
    {
        InitializeComponent();
        // 与主窗口共享数据和命令；此窗口只负责展示，不再启动第二套接口监控。
        DataContext = model;
    }

    private void OnCloseCommand(object sender, ExecutedRoutedEventArgs e) => Close();
}

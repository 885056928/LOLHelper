using System.Windows;
using System.Windows.Input;
using System.ComponentModel;
using Main.ViewModels;

namespace Main.Views;

public partial class AnalysisWindow : Window
{
    private readonly MainViewModel _model;
    private bool? _selectingLayout;
    public AnalysisWindow(MainViewModel model)
    {
        InitializeComponent();
        // 与主窗口共享数据和命令；此窗口只负责展示，不再启动第二套接口监控。
        DataContext = model;
        _model = model;
        UpdateStageLayout();
        model.PropertyChanged += OnPhaseChanged;
        Closed += (_, _) => model.PropertyChanged -= OnPhaseChanged;
    }

    private void OnPhaseChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsInChampionSelect)) UpdateStageLayout();
    }

    private void UpdateStageLayout()
    {
        if (_selectingLayout == _model.IsInChampionSelect) return;
        _selectingLayout = _model.IsInChampionSelect;
        // 只在单队/双队布局切换时调整窗口高度，正常游戏阶段轮询不会覆盖用户手动调整的尺寸。
        MinHeight = _model.IsInChampionSelect ? 500 : 680;
        Height = _model.IsInChampionSelect ? 540 : 940;
    }

    private void OnCloseCommand(object sender, ExecutedRoutedEventArgs e) => Close();
}

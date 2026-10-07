using System.ComponentModel;
using System.Windows;
using Main.ViewModels;

namespace Main;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly MainViewModel _viewModel;
    private Task _monitor = Task.CompletedTask;
    private bool _closing;
    private bool _closeRequested;
    private readonly bool _demo;
    private Views.AnalysisWindow? _analysisWindow;

    public MainWindow(MainViewModel viewModel, bool demo = false)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        _demo = demo;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.PropertyChanged += OnModelPropertyChanged;
        UpdateAnalysisWindow();
        if (!_demo) _monitor = _viewModel.RunAsync(_lifetime.Token);
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsAnalysisAvailable)) UpdateAnalysisWindow();
    }

    private void OnOpenAnalysis(object sender, RoutedEventArgs e) => UpdateAnalysisWindow(activate: true);

    private void UpdateAnalysisWindow(bool activate = false)
    {
        if (_closeRequested) return;
        if (!_viewModel.IsAnalysisAvailable) { _analysisWindow?.Close(); return; }
        if (_analysisWindow is null)
        {
            // 选人、加载与游戏中共用一个窗口；结算、回大厅或断连时结束展示。
            _analysisWindow = new Views.AnalysisWindow(_viewModel);
            _analysisWindow.Closed += OnAnalysisClosed;
            _analysisWindow.Show();
        }
        if (activate)
        {
            if (_analysisWindow.WindowState == WindowState.Minimized) _analysisWindow.WindowState = WindowState.Normal;
            _analysisWindow.Activate();
        }
    }

    private void OnAnalysisClosed(object? sender, EventArgs e)
    {
        if (sender is Views.AnalysisWindow window) window.Closed -= OnAnalysisClosed;
        _analysisWindow = null;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        if (_closeRequested) return;
        _closeRequested = true;
        _viewModel.PropertyChanged -= OnModelPropertyChanged;
        _analysisWindow?.Close();
        try
        {
            await _lifetime.CancelAsync();
            await _monitor;
            await _viewModel.StopPersonalDetailsAsync();
        }
        finally
        {
            _lifetime.Dispose();
            // 演示或未连接时任务可能同步完成，必须等原 Closing 事件返回后再关闭，避免重入。
            await Dispatcher.InvokeAsync(() =>
            {
                _closing = true;
                Close();
                Application.Current.Shutdown();
            }, System.Windows.Threading.DispatcherPriority.Background);
        }
    }
}

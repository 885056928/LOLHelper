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
    private Views.MayhemRankingsWindow? _mayhemRankingsWindow;
    private bool _mayhemDismissed;
    private Overlay.AugmentOverlaySession? _augmentOverlay;
    private Task _augmentOverlayTask = Task.CompletedTask;

    public MainWindow(MainViewModel viewModel, bool demo = false)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        _demo = demo;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private async void OnSwitchChanged(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.SaveSwitchesAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, MainViewModel.FriendlyError(ex), "开关保存失败");
        }
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        var window = new Views.SettingsWindow(_viewModel.CreateSettings()) { Owner = this };
        _viewModel.HistoryAccountChanging += window.OnAccountChanging;
        try
        {
            window.ShowDialog();
        }
        finally
        {
            _viewModel.HistoryAccountChanging -= window.OnAccountChanging;
        }
    }

    private void OnPersonalStats(object sender, RoutedEventArgs e)
    {
        var dialog = new Views.PersonalStatsWindow(_viewModel.CreatePersonalStats()) { Owner = this };
        ShowHistoryDialog(dialog, dialog.OnAccountChanging, () => dialog.SelectedGameId);
    }

    private void OnAdvancedHistory(object sender, RoutedEventArgs e)
    {
        var dialog = new Views.AdvancedHistoryWindow(_viewModel.CreateAdvancedHistory()) { Owner = this };
        ShowHistoryDialog(dialog, dialog.OnAccountChanging, () => dialog.SelectedGameId);
    }

    private void ShowHistoryDialog(Window dialog, EventHandler onAccountChanging, Func<long?> selectedGameId)
    {
        _viewModel.HistoryAccountChanging += onAccountChanging;
        try
        {
            // 窗口打开期间，战报可能补齐了同局摘要。按编号定位最新对象，复用原有翻页和筛选重置逻辑。
            if (dialog.ShowDialog() == true && selectedGameId() is long id &&
                _viewModel.PersonalMatches.FirstOrDefault(m => m.GameId == id) is { } current)
            {
                _viewModel.OpenRecentMatchCommand.Execute(current);
            }
        }
        finally
        {
            _viewModel.HistoryAccountChanging -= onAccountChanging;
        }
    }

    private void OnMayhemAdvice(object sender, RoutedEventArgs e)
    {
        if (_viewModel.MayhemAdvice is not { } advice)
        {
            return;
        }
        var dialog = new Views.MayhemAdviceWindow(advice) { Owner = this };
        void CloseOnChange(object? source, PropertyChangedEventArgs args)
        {
            if (!_viewModel.IsMayhemGame || !_viewModel.AugmentOverlayEnabled || _viewModel.MayhemAdvice != advice)
            {
                dialog.Close();
            }
        }
        _viewModel.PropertyChanged += CloseOnChange;
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            _viewModel.PropertyChanged -= CloseOnChange;
        }
    }

    private void OnAugmentStats(object sender, RoutedEventArgs e)
    {
        var dialog = new Views.AugmentStatsWindow(_viewModel.PersonalMatches) { Owner = this };
        // 统计使用打开时的本地快照，切换账号后不保留旧账号的筛选与入口。
        void CloseStatistics(object? source, EventArgs args)
        {
            dialog.Close();
        }
        _viewModel.HistoryAccountChanging += CloseStatistics;
        try
        {
            if (dialog.ShowDialog() == true && dialog.SelectedMatch is { } match)
            {
                _viewModel.OpenRecentMatchCommand.Execute(match);
            }
        }
        finally
        {
            _viewModel.HistoryAccountChanging -= CloseStatistics;
        }
    }

    private void OnMatchReview(object sender, RoutedEventArgs e)
    {
        Views.MatchReviewWindow.Open(this, _viewModel.PersonalDetails);
    }

    private void OnMatchStats(object sender, RoutedEventArgs e)
    {
        Views.MatchStatsWindow.Open(this, _viewModel.PersonalDetails);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.PropertyChanged += OnModelPropertyChanged;
        _viewModel.ClientWindowObserved += OnClientWindowObserved;
        UpdateAnalysisWindow();
        if (!_demo)
        {
            _monitor = _viewModel.RunAsync(_lifetime.Token);
            _augmentOverlay = new Overlay.AugmentOverlaySession(_viewModel);
            _augmentOverlayTask = _augmentOverlay.RunAsync(_lifetime.Token);
        }
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsAnalysisAvailable)) UpdateAnalysisWindow();
        if (e.PropertyName == nameof(MainViewModel.IsMayhemRankingAvailable)) UpdateMayhemRankingsWindow();
    }

    private void OnClientWindowObserved(object? sender, EventArgs e) => UpdateMayhemRankingsWindow();

    private void UpdateMayhemRankingsWindow()
    {
        if (_closeRequested) return;
        if (!_viewModel.IsMayhemRankingAvailable)
        {
            _mayhemRankingsWindow?.Close();
            _mayhemDismissed = false;
            return;
        }
        if (_mayhemDismissed) return;
        if (_mayhemRankingsWindow is null)
        {
            _mayhemRankingsWindow = new Views.MayhemRankingsWindow(_viewModel.MayhemRankings);
            _mayhemRankingsWindow.Closed += OnMayhemRankingsClosed;
        }
        if (Views.ClientSidePlacement.Follow(_mayhemRankingsWindow, _viewModel.ClientProcessId))
        {
            if (!_mayhemRankingsWindow.IsVisible) _mayhemRankingsWindow.Show();
        }
        else _mayhemRankingsWindow.Hide();
    }

    private void OnMayhemRankingsClosed(object? sender, EventArgs e)
    {
        if (sender is Views.MayhemRankingsWindow window) window.Closed -= OnMayhemRankingsClosed;
        _mayhemRankingsWindow = null;
        // 用户主动关闭后，本次选人期间不反复弹出；下一轮海克斯选人恢复自动展示。
        _mayhemDismissed = _viewModel.IsMayhemRankingAvailable;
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
        _augmentOverlay?.Hide();
        _viewModel.PropertyChanged -= OnModelPropertyChanged;
        _viewModel.ClientWindowObserved -= OnClientWindowObserved;
        _mayhemRankingsWindow?.Close();
        _analysisWindow?.Close();
        try
        {
            await _lifetime.CancelAsync();
            await _monitor;
            await _viewModel.PendingSwitchSave;
            await _augmentOverlayTask;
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

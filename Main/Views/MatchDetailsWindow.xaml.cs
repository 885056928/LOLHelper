using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Main.ViewModels;

namespace Main.Views;

public partial class MatchDetailsWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly MatchDetailsViewModel _model;
    private Task _loadTask = Task.CompletedTask;
    private bool _closing;
    private bool _closeRequested;

    public MatchDetailsWindow(MatchDetailsViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loadTask = _model.LoadAsync(_lifetime.Token);
        await _loadTask;
    }

    private void OnMatchReview(object sender, RoutedEventArgs e)
    {
        MatchReviewWindow.Open(this, _model);
    }

    private void OnMatchStats(object sender, RoutedEventArgs e)
    {
        MatchStatsWindow.Open(this, _model);
    }

    private void OnCloseCommand(object sender, ExecutedRoutedEventArgs e) => Close();

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        if (_closeRequested) return;
        _closeRequested = true;
        try
        {
            await _lifetime.CancelAsync();
            await _loadTask;
        }
        finally
        {
            _lifetime.Dispose();
            // 等原 Closing 事件返回后关闭，避免已完成的读取导致同步重入。
            await Dispatcher.InvokeAsync(() => { _closing = true; Close(); }, System.Windows.Threading.DispatcherPriority.Background);
        }
    }
}

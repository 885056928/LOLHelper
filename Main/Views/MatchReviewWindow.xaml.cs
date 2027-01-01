using System.ComponentModel;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Input;
using Main.ViewModels;

namespace Main.Views;

public partial class MatchReviewWindow : Window
{
    internal MatchReviewWindow(MatchDetailsViewModel details)
    {
        InitializeComponent();
        DataContext = _model = new MatchReviewViewModel(details);
        Loaded += OnLoaded;
        Endpoint.TextChanged += (_, _) => KeyBox.Clear();
        Closing += OnClosing;
    }

    private readonly MatchReviewViewModel _model;
    private CancellationTokenSource? _request;
    private Task _operation = Task.CompletedTask;
    private bool _closing;
    private bool _closed;

    internal static void Open(Window host, MatchDetailsViewModel? details)
    {
        if (details is not { HasPlayers: true })
        {
            return;
        }
        var window = new MatchReviewWindow(details) { Owner = host };
        var main = (host.DataContext as MainViewModel) ?? host.Owner?.DataContext as MainViewModel;
        if (main is not null)
        {
            main.HistoryAccountChanging += window.OnAccountChanging;
        }
        try
        {
            window.ShowDialog();
        }
        finally
        {
            if (main is not null)
            {
                main.HistoryAccountChanging -= window.OnAccountChanging;
            }
        }
    }

    private void OnChartClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is GoldChart chart && chart.TimeAt(e.GetPosition(chart).X) is int time)
        {
            _model.Seek(time);
        }
    }

    private void OnEventSelected(object sender, SelectionChangedEventArgs e)
    {
        if (EventList.SelectedItem is ReviewEvent selected)
        {
            EventList.ScrollIntoView(selected);
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await RunAsync(token => _model.LoadAsync(false, token));
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        await RunAsync(token => _model.LoadAsync(true, token));
    }

    private async void OnGenerate(object sender, RoutedEventArgs e)
    {
        await RunAsync(token => _model.GenerateAsync(KeyBox.Password, token));
    }

    private async Task RunAsync(Func<CancellationToken, Task> start)
    {
        if (_closing || _request is not null)
        {
            return;
        }
        using var source = new CancellationTokenSource();
        _request = source;
        try
        {
            _operation = start(source.Token);
            await _operation;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, MainViewModel.FriendlyError(ex), "复盘请求未完成");
        }
        finally
        {
            _request = null;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        _request?.Cancel();
    }

    private void OnAccountChanging(object? sender, EventArgs e)
    {
        Close();
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closed)
        {
            return;
        }
        e.Cancel = true;
        if (_closing)
        {
            return;
        }
        _closing = true;
        KeyBox.Clear();
        try
        {
            _request?.Cancel();
            await _operation;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("关闭复盘任务：" + ex.GetType().Name);
        }
        finally
        {
            await Dispatcher.InvokeAsync(FinishClose, System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    private void FinishClose()
    {
        _closed = true;
        Close();
    }
}

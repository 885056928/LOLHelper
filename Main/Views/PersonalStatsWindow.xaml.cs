using System.Windows;
using System.Windows.Input;
using Main.ViewModels;

namespace Main.Views;

public partial class PersonalStatsWindow : Window
{
    internal PersonalStatsWindow(PersonalStatsViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
        Loaded += OnLoaded;
    }

    private readonly PersonalStatsViewModel _model;
    private readonly CancellationTokenSource _lifetime = new();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        var token = _lifetime.Token;
        try
        {
            await _model.LoadAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 关闭窗口或切换账号时不显示上一个账号的查询结果。
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                MessageBox.Show(this, MainViewModel.FriendlyError(ex), "个人数据读取失败");
            }
        }
    }

    internal long? SelectedGameId { get; private set; }

    private void OnTrendClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is PersonalTrendChart chart && chart.PointAt(e.GetPosition(chart)) is { } point)
        {
            SelectedGameId = point.Match.GameId;
            DialogResult = true;
        }
    }

    internal void OnAccountChanging(object? sender, EventArgs e)
    {
        Close();
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.OnClosed(e);
    }
}

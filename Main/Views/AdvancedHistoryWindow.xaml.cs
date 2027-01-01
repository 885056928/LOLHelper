using System.Windows;
using LCU_API;
using Main.ViewModels;

namespace Main.Views;

public partial class AdvancedHistoryWindow : Window
{
    internal AdvancedHistoryWindow(AdvancedHistoryViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
        Loaded += OnLoaded;
    }

    private readonly AdvancedHistoryViewModel _model;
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
                MessageBox.Show(this, MainViewModel.FriendlyError(ex), "战绩查询失败");
            }
        }
    }

    internal long? SelectedGameId { get; private set; }

    private void OnMatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MatchRecord game })
        {
            SelectedGameId = game.GameId;
            DialogResult = true;
        }
    }

    internal void OnAccountChanging(object? sender, EventArgs e)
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

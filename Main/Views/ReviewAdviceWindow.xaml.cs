using System.Windows;
using Main.ViewModels;

namespace Main.Views;

public partial class ReviewAdviceWindow : Window
{
    internal ReviewAdviceWindow(ReviewAdviceViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
    }

    private readonly ReviewAdviceViewModel _model;
    private CancellationTokenSource? _request;

    private async void OnGenerate(object sender, RoutedEventArgs e)
    {
        if (_request is not null)
        {
            return;
        }
        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            await _model.GenerateAsync(Advice.Key, request.Token);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, MainViewModel.FriendlyError(ex), "分析未完成");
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

    protected override void OnClosed(EventArgs e)
    {
        _request?.Cancel();
        Advice.ClearKey();
        base.OnClosed(e);
    }
}

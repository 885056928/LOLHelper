using System.Windows;
using System.Windows.Controls;
using Main.ViewModels;

namespace Main.Views;

public partial class MatchStatsWindow : Window
{
    internal MatchStatsWindow(MatchDetailsViewModel details)
    {
        InitializeComponent();
        DataContext = new MatchStatsViewModel(details);
    }

    internal static void Open(Window host, MatchDetailsViewModel? details)
    {
        if (details is { HasPlayers: true })
        {
            new MatchStatsWindow(details) { Owner = host }.ShowDialog();
        }
    }

    private async void OnSaveWeights(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        try
        {
            await ((MatchStatsViewModel)DataContext).SaveWeightsAsync();
            MessageBox.Show(this, "已保存当前模式的评分权重。", "贡献分析");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, MainViewModel.FriendlyError(ex), "权重未保存");
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private void OnNotebook(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ContributionRow { Notebook: { } notebook } })
        {
            PlayerNotebookWindow.Open(this, notebook);
        }
    }
}

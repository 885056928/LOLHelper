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

    private void OnNotebook(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ContributionRow { Notebook: { } notebook } })
        {
            PlayerNotebookWindow.Open(this, notebook);
        }
    }
}

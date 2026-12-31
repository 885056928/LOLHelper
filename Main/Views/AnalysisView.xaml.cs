using System.Windows.Controls;
using System.Windows;

namespace Main.Views;

public partial class AnalysisView : UserControl
{
    public AnalysisView() => InitializeComponent();
    private void OnNotebook(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ViewModels.PlayerNotebookViewModel notebook })
        {
            PlayerNotebookWindow.Open(this, notebook);
        }
    }

    private void OnShowMatchDetails(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LCU_API.MatchRecord match }) MatchHistoryView.ShowDetails(this, match);
    }
}

using System.Windows;
using LCU_API;
using Main.ViewModels;

namespace Main.Views;

public partial class AugmentStatsWindow : Window
{
    internal AugmentStatsWindow(IEnumerable<MatchRecord> history)
    {
        InitializeComponent();
        DataContext = new AugmentStatsViewModel(history);
    }

    internal MatchRecord? SelectedMatch { get; private set; }

    private void OnMatch(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MatchRecord match })
        {
            SelectedMatch = match;
            DialogResult = true;
        }
    }
}

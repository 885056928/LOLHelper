using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Main.ViewModels;

namespace Main.Views;

public partial class MatchupView : UserControl
{
    public MatchupView()
    {
        InitializeComponent();
    }

    private void OnDraftAdvice(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not { DataContext: MainViewModel main } host ||
            !main.IsInChampionSelect || !main.Guide.HasDraft)
        {
            return;
        }
        var window = new ReviewAdviceWindow(main.CreateDraftAdvice()) { Owner = host };
        void CloseDraft(object? source, EventArgs args)
        {
            window.Close();
        }
        void CheckDraft(object? source, PropertyChangedEventArgs args)
        {
            // 不让旧阵容的回复延续到下一次选择或游戏阶段。
            if (args.PropertyName == nameof(ChampionGuideViewModel.DraftFacts) || !main.Guide.IsMatchOpen || !main.IsInChampionSelect)
            {
                window.Close();
            }
        }
        main.Guide.PropertyChanged += CheckDraft;
        main.PropertyChanged += CheckDraft;
        main.HistoryAccountChanging += CloseDraft;
        try
        {
            window.ShowDialog();
        }
        finally
        {
            main.Guide.PropertyChanged -= CheckDraft;
            main.PropertyChanged -= CheckDraft;
            main.HistoryAccountChanging -= CloseDraft;
        }
    }
}

using System.Windows;
using System.Windows.Controls;

namespace Main.Views;

public partial class ReviewAdvicePanel : UserControl
{
    public ReviewAdvicePanel()
    {
        InitializeComponent();
        Endpoint.TextChanged += (_, _) => ClearKey();
    }

    public event RoutedEventHandler? Generate;
    internal string Key => KeyBox.Password;

    internal void ClearKey()
    {
        KeyBox.Clear();
    }

    private void OnGenerate(object sender, RoutedEventArgs e)
    {
        Generate?.Invoke(this, e);
    }
}

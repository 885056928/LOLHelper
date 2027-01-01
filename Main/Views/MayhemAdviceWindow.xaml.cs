using System.Windows;
using Main.ViewModels;

namespace Main.Views;

public partial class MayhemAdviceWindow : Window
{
    internal MayhemAdviceWindow(MayhemAdviceViewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }
}

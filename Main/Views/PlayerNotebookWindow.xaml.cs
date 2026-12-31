using System.ComponentModel;
using System.Windows;
using Main.ViewModels;

namespace Main.Views;

public partial class PlayerNotebookWindow : Window
{
    internal PlayerNotebookWindow(PlayerNotebookViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
        Loaded += OnLoaded;
    }

    private readonly PlayerNotebookViewModel _model;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _saving;

    internal static void Open(FrameworkElement source, PlayerNotebookViewModel notebook)
    {
        var host = GetWindow(source);
        var draft = notebook.CreateDraft();
        var dialog = new PlayerNotebookWindow(draft) { Owner = host };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        notebook.UpdateNote(draft.Note);
        // 从历史详情进入时，同步所属主窗口中仍在显示的同账号玩家卡片。
        for (var window = host; window is not null; window = window.Owner)
        {
            if (window.DataContext is MainViewModel main)
            {
                main.UpdatePlayerNote(draft);
                break;
            }
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var token = _lifetime.Token;
        try
        {
            await _model.LoadAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 关闭时放弃未完成的本地读取。
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, MainViewModel.FriendlyError(ex), "读取备注失败");
        }
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        _saving = true;
        try
        {
            if (await _model.SaveAsync())
            {
                _saving = false;
                DialogResult = true;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, MainViewModel.FriendlyError(ex), "保存备注失败");
        }
        finally
        {
            _saving = false;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_saving)
        {
            e.Cancel = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.OnClosed(e);
    }
}

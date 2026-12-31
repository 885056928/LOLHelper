using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LCU_API;
using Main.ViewModels;
using Microsoft.Win32;

namespace Main.Views;

public partial class SettingsWindow : Window
{
    internal SettingsWindow(SettingsViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
        Loaded += OnRefresh;
    }

    private readonly SettingsViewModel _model;
    private bool _busy;
    private bool _accountChanged;
    private const string FileFilter = "助手设置备份 (*.json)|*.json";

    internal void OnAccountChanging(object? sender, EventArgs e)
    {
        _accountChanged = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        // 已开始的写入固定原账号，等待事务结束后再关闭。
        if (_busy)
        {
            e.Cancel = true;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        await RunAsync(_model.RefreshAsync);
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        await RunAsync(_model.SaveAsync);
    }

    private async void OnEdit(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SavedNote note })
        {
            PlayerNotebookWindow.Open(this, _model.Notebook(note));
            if (!_accountChanged)
            {
                await RunAsync(_model.RefreshAsync);
            }
        }
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = FileFilter, FileName = $"LOLHelper-{DateTime.Now:yyyyMMdd}.json", DefaultExt = ".json"
        };
        if (dialog.ShowDialog(this) == true && !_accountChanged)
        {
            await RunAsync(() => _model.ExportAsync(dialog.FileName));
        }
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = FileFilter };
        if (dialog.ShowDialog(this) == true && !_accountChanged)
        {
            await RunAsync(() => _model.ImportAsync(dialog.FileName, ConfirmImport));
        }
    }

    private bool ConfirmImport(SettingsBackup backup)
    {
        var settings = backup.Settings;
        var prompt = $"将替换本机设置并立即生效。已有备注保留，备份中有 {backup.Notes.Count} 条备注。\n\n" +
            $"自动接受 {State(settings.AutoAccept)}　自动点赞 {State(settings.AutoHonor)}\n" +
            $"自动开始对局 {State(settings.AutoStart)}　强化评级 {State(settings.Overlay)}\n" +
            $"AI 服务 {settings.Endpoint}  {settings.Model}\n\n确认信任此备份并导入？";
        return !_accountChanged && MessageBox.Show(this, prompt, "确认导入", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes && !_accountChanged;
    }

    private static string State(bool enabled)
    {
        return enabled ? "开启" : "关闭";
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy || _accountChanged)
        {
            return;
        }
        _busy = true;
        ContentRoot.IsEnabled = false;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _model.Status = ex switch
            {
                JsonException { Path: not null } => "文件格式有误，请选择助手导出的完整备份。",
                JsonException or InvalidDataException or IOException => ex.Message,
                UnauthorizedAccessException => "文件访问被拒绝，请检查权限或更换目录。",
                _ => MainViewModel.FriendlyError(ex)
            };
        }
        finally
        {
            _busy = false;
            ContentRoot.IsEnabled = true;
            if (_accountChanged)
            {
                Close();
            }
        }
    }
}

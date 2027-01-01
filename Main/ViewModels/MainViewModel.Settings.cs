using System.IO;
using LCU_API;

namespace Main.ViewModels;

public sealed partial class MainViewModel
{
    #region 属性
    internal Task PendingSwitchSave { get; private set; } = Task.CompletedTask;
    private AssistantSettings _preferences = AssistantSettings.Defaults;
    internal AssistantSettings Preferences => _preferences with
    {
        AutoAccept = AutoAcceptEnabled, AutoHonor = AutoHonorEnabled,
        AutoStart = AutoStartEnabled, Overlay = AugmentOverlayEnabled
    };
    internal bool CanSaveSettings => !_demo && _historyDatabase is not null;
    #endregion

    #region 命令
    #endregion

    #region 方法
    internal async Task RestoreSettingsAsync()
    {
        if (!CanSaveSettings)
        {
            return;
        }
        var settings = await _historyDatabase!.ReadSettingsAsync(default);
        if (settings is null)
        {
            // 无法确认用户偏好时，不允许默认开关引发真实客户端操作。
            ApplySettings(AssistantSettings.Defaults with { AutoAccept = false, AutoHonor = false, Overlay = false });
            Notice = "本地设置读取失败，已临时关闭自动操作和强化评级。";
            return;
        }
        ApplySettings(settings);
    }

    private void ApplySettings(AssistantSettings settings)
    {
        _preferences = settings;
        AutoAcceptEnabled = settings.AutoAccept;
        AutoHonorEnabled = settings.AutoHonor;
        AutoStartEnabled = settings.AutoStart;
        AugmentOverlayEnabled = settings.Overlay;
        foreach (var row in Allies.Concat(Enemies))
        {
            row.ApplyTagRules(settings.Tags);
        }
    }

    internal SettingsViewModel CreateSettings()
    {
        return new SettingsViewModel(this, CanSaveSettings ? _historyDatabase : null, _historyOwner);
    }

    internal async Task<int> SavePreferencesAsync(AssistantSettings settings, string owner = "", SettingsBackup? backup = null)
    {
        if (!CanSaveSettings)
        {
            throw new InvalidOperationException("演示模式不会保存设置。");
        }
        await PendingSwitchSave;
        var count = await _historyDatabase!.SaveSettingsAsync(settings, default, owner, backup);
        if (count is null)
        {
            throw new IOException("设置未保存，请检查本地数据库权限和可用空间。");
        }
        ApplySettings(settings);
        return count.Value;
    }

    internal Task SaveSwitchesAsync()
    {
        PendingSwitchSave = PersistSwitchesAsync(PendingSwitchSave);
        return PendingSwitchSave;
    }

    private async Task PersistSwitchesAsync(Task previous)
    {
        // 侧栏开关立即生效。连续切换按点击顺序写入，后续保存完整偏好也等待此队列。
        await previous;
        try
        {
            if (CanSaveSettings && await _historyDatabase!.SaveSettingsAsync(Preferences, default) is null)
            {
                Notice = "开关仅在本次生效，未写入本地设置。";
            }
        }
        catch (Exception ex)
        {
            Notice = "开关仅在本次生效，保存失败。" + FriendlyError(ex);
        }
    }

    internal void RefreshPlayerNotes(string owner, IReadOnlyList<SavedNote> notes)
    {
        foreach (var row in Allies.Concat(Enemies))
        {
            if (row.Notebook is { } book && book.Owner == owner)
            {
                book.UpdateNote(notes.FirstOrDefault(n => n.Player == book.Player)?.Note ?? PlayerNote.Empty);
            }
        }
    }
    #endregion
}

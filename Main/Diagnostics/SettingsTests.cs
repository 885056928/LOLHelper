using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;
using Main.Views;

namespace Main.Diagnostics;

internal static class SettingsTests
{
    public static async Task RunAsync()
    {
        var file = Path.Combine(Path.GetTempPath(), $"LOLHelper-{Guid.NewGuid():N}.db");
        var path = file + ".json";
        try
        {
            var database = new MatchHistoryDatabase(file);
            var owner = new PlayerProfile(1, "account", "峡谷观察员#演示", 128, 0);
            var match = new MatchRecord(101, DateTimeOffset.UtcNow, 103, "阿狸", 2400, "海克斯大乱斗", null, 0, 0, 0, 0, 0);
            await database.SaveReportMatchAsync(owner, match, default);
            await database.SaveLeaguePointsAsync(owner, match.GameId, 0, default);
            var main = new MainViewModel(database);
            await main.RestoreSettingsAsync();
            await main.RestoreHistoryAsync(default);
            var complete = match with
            {
                Win = true, Kills = 8, ItemIds = [1001, 0, 0, 0, 0, 0, 0], AugmentIds = [1325, 1001],
                GameVersion = "16.24.1", PlatformId = "HN1", DurationSeconds = 1288
            };
            var mine = new MatchPlayer("队友", 100, owner.Name, true, complete, 12000, 8000) { Puuid = owner.Puuid };
            var friend = mine with { Name = "测试队友#一区", Puuid = "ally", IsSelf = false };
            var details = new MatchDetails(101, [mine, friend]);
            await database.GetDetailsAsync(owner, 101, _ => Task.FromResult(details), default, refresh: true);
            await database.SaveReportMatchAsync(owner, match, default);
            var saved = (await database.ReadHistoryAsync(owner, owner, default)).Single();
            SelfTests.Equal(saved.Win == true && saved.LeaguePointsDelta == 0 && saved.DurationSeconds == 1288 &&
                saved.AugmentIds.Count == 2 && saved.Kills == 8 && saved.PlatformId == "HN1", true, "详情补全摘要且旧战报不能覆盖");
            SelfTests.Equal(details.PersonalRecord("unrelated"), null, "冲突身份拒绝回填");
            var view = main.CreateMatchDetails(match);
            await view.LoadAsync(default);
            SelfTests.Equal(main.PersonalMatches.Single().AugmentIds.Count, 2, "详情联动个人列表");
            await database.SaveNoteAsync(owner.Puuid, "ally", new PlayerNote("好友", "配合默契，常用打野"), default);
            await database.SaveNoteAsync(owner.Puuid, "second", new PlayerNote("留意", "第二条备注"), default);
            await database.SaveNoteAsync("other", "ally", new PlayerNote("好友", "其他账号"), default);

            main.AutoAcceptEnabled = false;
            var first = main.SaveSwitchesAsync();
            main.AutoHonorEnabled = false;
            var second = main.SaveSwitchesAsync();
            await first;
            await second;
            var stored = await database.ReadSettingsAsync(default);
            SelfTests.Equal(stored is { AutoAccept: false, AutoHonor: false }, true, "连续点击侧栏开关按最终状态保存");
            var preferences = main.CreateSettings();
            await preferences.RefreshAsync();
            preferences.Search = "测试队友";
            SelfTests.Equal(preferences.Notes.Single().Player, "ally", "按详情名检索同账号备注");
            preferences.Search = "打野";
            SelfTests.Equal(preferences.Notes.Single().Note.Label, "好友", "按备注文字检索");
            preferences.Endpoint = "https://example.invalid/v1";
            preferences.Model = "local-model";
            preferences.Tags.Form = false;
            SelfTests.Equal(main.Preferences.Tags.Form, true, "标签草稿不影响当前规则");
            preferences.Rift[0].Value = 45;
            preferences.Aram[0].Value = 67;
            await preferences.SaveAsync();
            var stats = new MatchStatsViewModel(view);
            SelfTests.Equal(stats.Weights[0].Value, 67, "大乱斗读取独立权重");
            stats.Weights[0].Value = 71;
            await stats.SaveWeightsAsync();
            var restored = new MainViewModel(new MatchHistoryDatabase(file));
            await restored.RestoreSettingsAsync();
            SelfTests.Equal(!restored.AutoAcceptEnabled && !restored.AutoHonorEnabled &&
                restored.Preferences.RiftWeights[0] == 45 && restored.Preferences.AramWeights[0] == 71 &&
                restored.Preferences.Model == "local-model", true, "跨实例恢复开关、权重与模型");
            SelfTests.Equal(new MatchReviewViewModel(view).Endpoint, preferences.Endpoint, "复盘读取已保存地址");
            await preferences.ExportAsync(path);
            var backup = await SettingsBackup.ReadAsync(path, owner.Puuid, default);
            SelfTests.Equal(backup.Notes.Count, 2, "筛选不截断备份");
            SelfTests.Equal(!restored.Preferences.Tags.Form && !backup.Settings.Tags.Form, true, "标签规则持久化与导出");
            var json = await File.ReadAllTextAsync(path);
            SelfTests.Equal(json.Contains("ApiKey") || json.Contains("其他账号") || json.Contains("GameVersion"), false, "备份内容白名单");
            await database.SaveNoteAsync(owner.Puuid, "ally", new PlayerNote("配合良好", "本机更新"), default);
            await database.SaveNoteAsync(owner.Puuid, "second", PlayerNote.Empty, default);
            await preferences.ImportAsync(path, _ => false);
            SelfTests.Equal((await database.ReadDataStatusAsync(owner.Puuid, default))!.Notes.Count, 1, "取消导入不落盘");
            await preferences.ImportAsync(path, _ => true);
            preferences.Search = "";
            SelfTests.Equal(preferences.Notes.Count == 2 && preferences.Notes.Any(x => x.Note.Text == "本机更新"), true, "导入保留同名本机备注");
            await RejectAsync(path, "other");
            var legacy = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            legacy["Settings"]!.AsObject().Remove("Tags");
            await File.WriteAllTextAsync(path, legacy.ToJsonString());
            var previous = await SettingsBackup.ReadAsync(path, owner.Puuid, default);
            SelfTests.Equal(previous.Settings.Tags, new PlayerTagRules(), "旧版备份缺少标签配置时使用默认值");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(backup with { Version = 999 }));
            await RejectAsync(path, owner.Puuid);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(backup with
            {
                Settings = backup.Settings with { Endpoint = "https://example.invalid/?key=secret" }
            }));
            await RejectAsync(path, owner.Puuid);
            await File.WriteAllTextAsync(path, "{ }");
            await RejectAsync(path, owner.Puuid);

            var window = new SettingsWindow(preferences) { ShowActivated = false };
            try
            {
                window.Show();
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                PlayerAnalysisTests.Snapshot(window, "settings");
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                PlayerAnalysisTests.Snapshot(window, "settings-small");
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(file);
        }
    }

    private static async Task RejectAsync(string path, string owner)
    {
        try
        {
            await SettingsBackup.ReadAsync(path, owner, default);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            return;
        }
        throw new InvalidOperationException("无效或跨账号备份被接受。");
    }
}

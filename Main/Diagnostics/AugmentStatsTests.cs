using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;
using Main.Views;

namespace Main.Diagnostics;

internal static class AugmentStatsTests
{
    public static async Task RunAsync()
    {
        var match = new MatchRecord(10, DateTimeOffset.UtcNow, 103, "九尾妖狐", 2400, "海克斯大乱斗", true, 12, 3, 13, 62, 1140)
        {
            AugmentIds = [1001, 1002, 1001, 0, 1004]
        };
        MatchRecord[] games =
        [
            match, match, match with { QueueId = 1700, GameId = 11 },
            match with { GameId = 12, Win = false, AugmentIds = [1002, 1001] },
            match with { GameId = 13, Win = null, ChampionId = 99, ChampionName = "光辉女郎", AugmentIds = [1001, 999999] },
            match with { GameId = 14, AugmentIds = [] }
        ];
        var stats = new AugmentStatsViewModel(games);
        var row = stats.Rows.Single(x => x.First == 1001);
        SelfTests.Equal(row.Games.Count, 3, "同局强化去重且排除其他模式");
        SelfTests.Equal(row.Rate, 50d, "未知胜负不计入分母");
        SelfTests.Equal(stats.Rows.Single(x => x.First == 999999).RateText, "—", "未知结果无虚假胜率");
        stats.Mode = 1;
        SelfTests.Equal(stats.Rows.Count, 4, "组合与选择顺序无关");
        stats.Search = "1002 1001";
        SelfTests.Equal(stats.Rows.Single().Games.Count, 2, "支持两个强化编号检索");
        stats.Minimum = 3;
        SelfTests.Equal(stats.Selected is null, true, "最小样本限制会清空旧选择");
        stats.Minimum = 0;
        stats.Search = "";
        stats.Champion = 99;
        SelfTests.Equal(stats.Rows.Single().Second, 999999, "按英雄筛选后保留缺图强化");
        var ids = new[] { 1001, 1002, 1004, 1005, 1006, 1007 };
        var sample = Enumerable.Range(1, 48).Select(i => match with
        {
            GameId = i,
            StartedAt = match.StartedAt.AddHours(-i),
            GameVersion = i <= 15 ? "16.21.1" : "16.20.1",
            Win = i % 4 < 2 || i % 7 == 0,
            AugmentIds = [ids[i % 6], ids[(i + 1) % 6], ids[(i + 2) % 6]]
        });
        var window = new AugmentStatsWindow(sample) { Title = "演示 · 海克斯大乱斗个人强化统计", Width = 960, Height = 580, ShowActivated = false };
        try
        {
            window.Show();
            var model = (AugmentStatsViewModel)window.DataContext;
            model.Limit = 30;
            model.Mode = 1;
            model.Sort = 1;
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(model.Rows.Sum(x => x.Games.Count), 90, "最近三十局每局三组");
            SelfTests.Equal(model.Selected?.Rate, model.Rows.Max(x => x.Rate), "按胜率排序并联动战绩");
            SelfTests.Equal(model.Selected?.PatchResults.Count, 2, "组合按所选范围分版本比较");
            PlayerAnalysisTests.Snapshot(window, "augment-stats");
        }
        finally
        {
            window.Close();
        }
    }
}

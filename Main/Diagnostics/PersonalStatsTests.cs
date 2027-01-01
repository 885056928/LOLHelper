using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;
using Main.Views;

namespace Main.Diagnostics;

internal static class PersonalStatsTests
{
    private static readonly DateTimeOffset Sunday = new(2026, 12, 27, 15, 59, 0, TimeSpan.Zero);

    private static MatchRecord Game(int id, int queue, bool? win, int? points = null)
    {
        return new MatchRecord(id, Sunday.AddMinutes(id - 1), 103, "九尾妖狐", queue,
            LcuJson.QueueName(queue), win, 5, 2, 3, 125, 1800)
        {
            TeamPosition = "MIDDLE", LeaguePointsDelta = points
        };
    }

    public static async Task RunAsync()
    {
        var empty = new PersonalStatsViewModel([]);
        SelfTests.Equal(empty.Metrics[1].Value == "—" && empty.Rates.Count == 0 && empty.Points.Count == 0,
            true, "空数据不伪造胜率或胜点");
        var match = Game(1, 420, true, 22);
        var games = new[]
        {
            match, match, Game(0, 420, true), Game(2, 440, true, -12), Game(3, 420, null),
            Game(4, 420, true, 0), Game(5, 420, false, -15), Game(6, 450, false) with
            {
                ChampionId = 99, ChampionName = "光辉女郎", HasDeaths = false, DurationSeconds = 0, HasCreepScore = false
            }
        };
        var stats = new PersonalStatsViewModel(games);
        SelfTests.Equal(stats.Metrics[0].Value == "6" && stats.Metrics[1].Value == "60%" &&
            stats.Metrics[2].Coverage.Contains("5 / 6") && stats.Metrics[3].Coverage.Contains("5 / 6") &&
            stats.Metrics[4].Coverage.Contains("5 / 6"), true, "去重、未知胜负和缺失字段独立计样本");
        SelfTests.Equal(stats.Points.Select(p => p.Value).SequenceEqual(new double?[] { 22, null, 22, 7 }),
            true, "单双排胜点按时间累计，缺失、真实零和负值分开处理");
        stats.RankedQueue = 440;
        SelfTests.Equal(stats.Points.Single().Value, -12d, "灵活排胜点不能混入单双排");
        SelfTests.Equal(stats.Streaks.Contains("最长连胜 2 局") && stats.Streaks.Contains("最长连败 2 局"),
            true, "未知结果中断连胜");
        SelfTests.Equal(stats.Breakdown.Single(x => x.Name == "中路").Count, 5, "其他模式不计峡谷分路");
        stats.Group = 1;
        SelfTests.Equal(stats.Breakdown.Count == 2 && stats.Breakdown[0].Count == 5, true, "按北京时间自然日分组");
        stats.Group = 2;
        SelfTests.Equal(stats.Breakdown.Count, 2, "周日午夜切换到周一");
        stats.Group = 3;
        SelfTests.Equal(stats.Breakdown[0].Count, 5, "周一计数");
        stats.Group = 4;
        SelfTests.Equal(stats.Breakdown[0].Count == 5 && stats.Breakdown[^1].Count == 1, true, "跨午夜时段");
        stats.Minimum = 5;
        SelfTests.Equal(stats.Heroes.Count, 0, "英雄门槛只计算已知胜负");
        stats.ResetCommand.Execute(null);
        SelfTests.Equal(stats.Heroes[0].ChampionId, 103, "恢复场次排序");
        stats.Champion = 99;
        SelfTests.Equal(stats.Metrics[2].Value == "—" && stats.Heroes.Count == 1, true, "缺失阵亡不能显示完美 KDA");
        var mixed = Enumerable.Range(1, 40).Select(i => Game(i, i % 2 == 0 ? 420 : 450, i > 30)).ToArray();
        var range = new PersonalStatsViewModel(mixed);
        SelfTests.Equal(range.Rates[^1].Value, 100d, "滚动窗口只取最近十局");
        range.Limit = 10;
        range.Mode = range.Modes.ToList().IndexOf("单双排位");
        SelfTests.Equal(range.Rates.Count == 10 && range.Rates[^1].Value == 50, true, "先过滤模式再取最近场次");

        await CheckDatabaseAsync();
        await CheckWindowAsync();
    }

    private static async Task CheckDatabaseAsync()
    {
        using var json = JsonDocument.Parse("""
            {"games":[{"gameId":8,"queueId":420,"participants":[{"stats":{"totalDamageDealtToChampions":0},
             "timeline":{"lane":"BOTTOM","role":"DUO_SUPPORT"}}]},
             {"gameId":9,"queueId":420,"participants":[{"stats":{},"timeline":{"lane":"BOTTOM"}}]},
             {"gameId":10,"queueId":420,"participants":[{"stats":{},"teamPosition":"TOP"}]}]}
            """);
        var parsed = LcuJson.ParseHistory(json.RootElement, "self");
        SelfTests.Equal(parsed[0].TeamPosition == "UTILITY" && parsed[0].DamageToChampions == 0 &&
            parsed[1].TeamPosition == "" && parsed[1].DamageToChampions is null && parsed[2].TeamPosition == "TOP",
            true, "直接分路和旧下路角色，未知下路不猜测");
        var path = Path.Combine(Path.GetTempPath(), $"LOLHelper-stats-{Guid.NewGuid():N}.db");
        try
        {
            var db = new MatchHistoryDatabase(path);
            var owner = new PlayerProfile(1, "self", "演示账号", 99, 1);
            var game = Game(21, 420, true) with { TeamPosition = "", PlatformId = "HN1" };
            var team = Enumerable.Range(1, 5).Select(i => new MatchPlayer("队友", 100, "演示", i == 1, game, 16000, 9800)
            {
                ParticipantId = i, Puuid = i == 1 ? owner.Puuid : $"ally-{i}"
            }).ToArray();
            await db.GetDetailsAsync(owner, 21, _ => Task.FromResult(new MatchDetails(21, team)), default);
            var timeline = new MatchTimeline(21, "HN1", true, [], [], new Dictionary<int, string> { [1] = "JUNGLE" });
            await db.GetTimelineAsync(owner, game, _ => Task.FromResult(timeline), false, default);
            var model = new PersonalStatsViewModel([game], owner, db);
            await model.LoadAsync(default);
            SelfTests.Equal(model.Breakdown.Single(x => x.Name == "打野").Count == 1 &&
                model.Metrics[6].Value == "32%" && model.Metrics[5].Coverage.Contains("1 / 1"),
                true, "按本人参与者编号读取缓存分路，补充伤害及参团率");
            var wrong = new PersonalStatsViewModel([game with { PlatformId = "HN10" }], owner, db);
            await wrong.LoadAsync(default);
            SelfTests.Equal(wrong.Breakdown.Sum(x => x.Count) == 0 && wrong.Metrics[5].Value == "—", true, "同编号异区不复用指标");
            var missing = game with { GameId = 22 };
            await db.GetDetailsAsync(owner, 22, _ => Task.FromResult(new MatchDetails(22, [team[0] with { Record = missing }])), default);
            var partial = new PersonalStatsViewModel([missing], owner, db);
            await partial.LoadAsync(default);
            SelfTests.Equal(partial.Metrics[6].Value, "—", "队伍不完整时不计算参团率");
            var full = game with { GameId = 23, Deaths = 2, TeamPosition = "MIDDLE" };
            var roster = new MatchDetails(full.GameId, MatchDetailsViewModel.CreateDemoDetails(full, owner).Players
                .Select(p => p.IsSelf ? p with { Puuid = owner.Puuid } : p).ToArray());
            var replay = TimelineDemo.Create(full) with { Platform = full.PlatformId };
            await db.GetDetailsAsync(owner, 23, _ => Task.FromResult(roster), default);
            await db.GetTimelineAsync(owner, full, _ => Task.FromResult(replay), false, default);
            var trend = await new PersonalStatsViewModel([full], owner, db).CreateTrendAdviceAsync(default);
            SelfTests.Equal(trend.Facts.Any(f => f.Contains("平均 +21 金币")) &&
                trend.Facts.Any(f => f.Contains("领先 1 局，其中获胜 1 局")) &&
                trend.Facts.Any(f => f.Contains("前 14 分钟 1 次") && f.Contains("25 分钟前 1 次")), true,
                "多局统计核对真实缓存帧、阵亡和优势转化");
            var other = new PersonalStatsViewModel([game], owner with { Puuid = "other" }, db);
            await other.LoadAsync(default);
            SelfTests.Equal(other.Breakdown.Sum(x => x.Count) == 0 && other.Metrics[6].Value == "—", true, "缓存按账号隔离");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task CheckWindowAsync()
    {
        int[] heroes = [103, 103, 99, 81, 64, 89, 103, 22, 99, 17, 134];
        string[] lanes = ["MIDDLE", "MIDDLE", "UTILITY", "BOTTOM", "JUNGLE", "UTILITY", "MIDDLE", "BOTTOM", "MIDDLE", "TOP", "MIDDLE"];
        var random = new Random(731);
        var history = Enumerable.Range(1, 84).Select(i =>
        {
            var slot = random.Next(heroes.Length);
            var won = random.Next(100) < 55;
            var queue = i % 5 == 0 ? 450 : i % 4 == 0 ? 440 : 420;
            return Game(i, queue, won, queue == 450 ? null : won ? random.Next(17, 27) : -random.Next(15, 25)) with
            {
                StartedAt = Sunday.AddHours(i * 4), TeamPosition = lanes[slot], ChampionId = heroes[slot],
                ChampionName = Assets.GameIconCatalog.ChampionName(heroes[slot], "演示英雄"),
                Kills = random.Next(2, 16), Deaths = random.Next(2, 10), Assists = random.Next(3, 19),
                DurationSeconds = random.Next(1200, 2300), CreepScore = random.Next(40, 260),
                DamageToChampions = random.Next(10000, 36000)
            };
        });
        var model = new PersonalStatsViewModel(history, demo: true);
        var window = new PersonalStatsWindow(model) { ShowActivated = false };
        try
        {
            window.Show();
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var chart = (PersonalTrendChart)window.FindName("RateChart");
            SelfTests.Equal(chart.PointAt(new System.Windows.Point(46, chart.ActualHeight / 2))?.Match.GameId, 1L,
                "趋势图左端定位最早场次");
            SelfTests.Equal(chart.PointAt(new System.Windows.Point(chart.ActualWidth - 20, chart.ActualHeight / 2))?.Match.GameId, 84L,
                "趋势图右端定位最近场次");
            PlayerAnalysisTests.Snapshot(window, "personal-stats");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            model.Group = 4;
            model.Sort = 1;
            model.Minimum = 5;
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(model.Heroes[0].Rate, model.Heroes.Max(x => x.Rate), "按英雄胜率排序");
            PlayerAnalysisTests.Snapshot(window, "personal-stats-small");
            window.OnAccountChanging(window, EventArgs.Empty);
            SelfTests.Equal(window.IsVisible, false, "换号关闭个人数据窗口");
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
        }
    }
}

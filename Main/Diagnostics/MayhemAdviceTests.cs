using System.Windows;
using System.Windows.Threading;
using LCU_API;
using Main.Overlay;
using Main.ViewModels;
using Main.Views;

namespace Main.Diagnostics;

internal static class MayhemAdviceTests
{
    internal static async Task RunAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var game = new MatchRecord(1, now, 103, "阿狸", 2400, "海克斯大乱斗", true, 5, 2, 4, 30, 900)
        {
            GameVersion = "16.21.1+test", AugmentIds = [1325, 1048, 1048, 0]
        };
        var history = Enumerable.Range(1, 8).Select(i => game with
        {
            GameId = i, StartedAt = now.AddHours(-i), Win = i < 7, ChampionId = i <= 5 ? 103 : 99,
            AugmentIds = i <= 3 ? [1325, 1048, 1133] : game.AugmentIds
        }).ToList();
        history.AddRange([history[0], game with { GameId = 9, GameVersion = "16.20.1" },
            game with { GameId = 10, GameVersion = "" }, game with { GameId = 11, Win = null },
            game with { GameId = 12, QueueId = 1700 }, game with { GameId = 13, GameVersion = "16.2.3" }]);
        var stats = new AugmentStatsViewModel(history);
        stats.Patch = stats.Patches.ToList().IndexOf("16.21");
        SelfTests.Equal(stats.Rows.Single(r => r.First == 1048).Samples, 8, "强化统计补丁精确匹配，去重和未知结果隔离");

        var ranks = new AramMayhemRankings("16.21", [new(1, 103, "阿狸", 1, "ahri")],
            [new(1, 1325, "玻璃大炮", 0, 10), new(2, 1048, "珠光护手", 1, 8),
             new(3, 1133, "魔法飞弹", 2, 5), new(4, 1077, "灵魂虹吸", 3, 4)]);
        var ranking = new MayhemRankingResult(ranks, now, false, "");
        var hero = new MayhemChampionRecommendations(103, "16.21", [1048, 1077], now);
        var main = new MainViewModel();
        main.ApplyGamePhase("InProgress");
        foreach (var item in history)
        {
            main.PersonalMatches.Add(item);
        }
        main.ApplyMayhemGame(100, 2400, 103);
        var model = main.MayhemAdvice!;
        model.Start(ranking, ranks.Patch, now);
        model.ApplyRecommendations(hero, now);
        var orb = model.Find(1048)!;
        SelfTests.Equal(orb.HeroPick && orb.Personal == "75% / 8 局" && orb.Champion == "100% / 5 局", true,
            "本版本个人与当前英雄样本分别统计");
        SelfTests.Equal(model.Find(1133)!.Personal, "3 局", "小样本不展示胜率");
        SelfTests.Equal(model.Find(1077)!.Personal, "—", "无样本不显示零胜率");
        var frame = new OcrFrame(1280, 720, [], "");
        AugmentCard[] cards = [new(1048, "珠光护手", 1, new Rect(200, 270, 90, 22)),
            new(1133, "魔法飞弹", 2, new Rect(600, 270, 90, 22)),
            new(1077, "灵魂虹吸", 3, new Rect(1000, 270, 90, 22))];
        model.ObserveCards(cards);
        SelfTests.Equal(model.Selected.Count, 0, "识别不会代替玩家选择");
        model.ConfirmCommand.Execute(model.Find(1325));
        model.ConfirmCommand.Execute(model.Find(1325));
        SelfTests.Equal(model.Selected.Count == 1 && model.Rows[0].Id == 1048 && model.Rows[0].PairPick &&
            model.Rows[0].Pair?.Samples == 8 && !model.Find(1133)!.PairPick, true, "已选去重、组合推荐和小样本保护");
        model.Search = "1077";
        SelfTests.Equal(model.Rows.Single().Id, 1077, "按 ID 手工查找");
        model.Search = "";
        await CheckWindowsAsync(model, frame, cards);
        model.RemoveCommand.Execute(model.Selected.Single());
        SelfTests.Equal(model.Find(1048)!.Pair is null && model.Selected.Count == 0, true, "撤销同步清除组合依据");
        model.ConfirmCommand.Execute(model.Find(1325));
        foreach (var invalid in new[] { hero with { ChampionId = 99 }, hero with { Patch = "16.2" },
            hero with { CheckedAt = now.AddDays(-1) }, hero with { CheckedAt = now.AddMinutes(1) } })
        {
            model.ApplyRecommendations(invalid, now);
            SelfTests.Equal(!model.Find(1048)!.HeroPick && model.Find(1048)!.PairPick, true, "旧版或错误英雄仅撤销英雄推荐");
        }
        model.ApplyRecommendations(hero with { CheckedAt = now.AddHours(-23) }, now);
        model.CheckFreshness(now.AddHours(2));
        SelfTests.Equal(model.Find(1048)!.HeroPick, false, "游戏中英雄推荐到期立即降级");
        foreach (var invalid in new[] { ranking with { CheckedAt = now.AddDays(-1) }, ranking with { IsStale = true },
            ranking with { Rankings = ranks with { Patch = "16.2" } } })
        {
            var rejected = false;
            try
            {
                model.Start(invalid, "16.21", now);
            }
            catch (InvalidOperationException)
            {
                rejected = true;
            }
            SelfTests.Equal(rejected && model.Rows.Count == 0 && !model.HasCards, true, "全局榜过期撤销推荐和历史卡片");
        }
        main.ApplyGamePhase("Reconnect");
        main.ApplyMayhemGame(100, 2400, 103);
        SelfTests.Equal(main.MayhemAdvice!.ConfirmedIds.Single(), 1325, "同局重连保留已选");
        main.ApplyMayhemGame(100, 2400, 99);
        SelfTests.Equal(main.MayhemAdvice!.ChampionId == 99 && main.MayhemAdvice.ConfirmedIds.Single() == 1325,
            true, "本人英雄更新后重建推荐并保留同局已选");
        main.ApplyMayhemGame(101, 2400, 103);
        SelfTests.Equal(main.MayhemAdvice!.ConfirmedIds.Count, 0, "换局清空已选");
        main.ApplyGamePhase("EndOfGame");
        SelfTests.Equal(main.MayhemAdvice is null && !main.IsMayhemGame, true, "离开对局释放本局状态");
    }

    private static async Task CheckWindowsAsync(MayhemAdviceViewModel model, OcrFrame frame, AugmentCard[] cards)
    {
        var dialog = new MayhemAdviceWindow(model) { ShowActivated = false, Title = "演示 · 海克斯大乱斗 · 本局强化" };
        var overlay = new AugmentOverlayWindow();
        try
        {
            dialog.Show();
            await dialog.Dispatcher.InvokeAsync(dialog.UpdateLayout, DispatcherPriority.ApplicationIdle);
            PlayerAnalysisTests.Snapshot(dialog, "mayhem-advice");
            dialog.Width = dialog.MinWidth;
            dialog.Height = dialog.MinHeight;
            await dialog.Dispatcher.InvokeAsync(dialog.UpdateLayout, DispatcherPriority.ApplicationIdle);
            PlayerAnalysisTests.Snapshot(dialog, "mayhem-advice-small");
            var bounds = new GameFrameBounds(IntPtr.Zero, 0, 0, 1280, 720);
            overlay.ShowCards(bounds, frame, cards, model);
            await overlay.Dispatcher.InvokeAsync(overlay.UpdateLayout, DispatcherPriority.ApplicationIdle);
            PlayerAnalysisTests.Snapshot(overlay, "mayhem-advice-overlay");
            var labels = ((AugmentOverlayViewModel)overlay.DataContext).Labels;
            var first = labels[0];
            SelfTests.Equal(first.Option is { HeroPick: true, PairPick: true } && labels[1].Option!.Personal == "3 局",
                true, "实际覆盖窗口按当前卡片绑定各自依据");
            cards[1] = cards[1] with { Id = 0, IsPending = true };
            model.ObserveCards(cards);
            overlay.ShowCards(bounds, frame, cards, model);
            SelfTests.Equal(model.LastCards.Count == 2 && model.Selected.Count == 1 && labels[1].Option is null &&
                labels[1].Text == "…" && ReferenceEquals(first, labels[0]), true, "单槽刷新撤下旧推荐，保留其他卡片和已选");
        }
        finally
        {
            overlay.Close();
            dialog.Close();
        }
    }
}

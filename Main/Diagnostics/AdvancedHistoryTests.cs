using System.IO;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;
using Main.Views;

namespace Main.Diagnostics;

internal static class AdvancedHistoryTests
{
    private static MatchRecord Game(int id, bool? win)
    {
        var time = new DateTimeOffset(2026, 12, 27, 15, 59, 0, TimeSpan.Zero).AddMinutes(id - 1);
        return new MatchRecord(id, time, 103, "九尾妖狐", 420, "单双排", win, 5, 2, 3, 125, 1800)
        {
            TeamPosition = "MIDDLE", LeaguePointsDelta = win == true ? 20 : -12, ItemIds = [3089]
        };
    }

    public static async Task RunAsync()
    {
        CheckTags();
        var path = Path.Combine(Path.GetTempPath(), $"LOLHelper-search-{Guid.NewGuid():N}.db");
        try
        {
            await CheckQueryAsync(new MatchHistoryDatabase(path));
        }
        finally
        {
            File.Delete(path);
        }
        await CheckWindowAsync();
    }

    private static void CheckTags()
    {
        var member = new RosterMember("队友", 2, 7, "a", "队友", 103, false) { AssignedPosition = "JUNGLE" };
        var row = new PlayerRowViewModel(member);
        var games = Enumerable.Range(1, 10).Select(id => Game(id, id <= 7)).ToArray();
        row.SetHistory(games);
        SelfTests.Equal(row.StreakText == "7连胜" && row.TagHint.Contains("状态火热") &&
            row.TagHint.Contains("本英雄高胜率") && row.TagHint.Contains("非常用分路") &&
            row.TagHint.Contains("排位常客"), true, "多条标签及阈值依据");
        var book = new PlayerNotebookViewModel(null, "self", "a", "队友");
        book.Apply(PlayerNote.Empty, games.Take(5).Select(m => new Encounter(m, m, true)));
        row.Notebook = book;
        SelfTests.Equal(row.RecentTag.Contains("黄金搭档"), true, "同队历史标签");
        row.UpdateMember(member with { ChampionId = 64, AssignedPosition = "MIDDLE" }, "盲僧");
        SelfTests.Equal(!row.TagHint.Contains("本英雄") && !row.TagHint.Contains("非常用分路"), true, "英雄分路变化撤销标签");
        row.ApplyTagRules(new PlayerTagRules { Form = false, Streak = false, Mode = false, Encounters = false });
        SelfTests.Equal(row.StreakText == "" && row.TagHint == "全部模式 · 最近10局", true, "开关即时撤销");
        row.ApplyTagRules(new PlayerTagRules());
        row.UpdateMember(member with { IsAnonymous = true }, "");
        SelfTests.Equal(row.TagHint == "" && !row.HasStreak, true, "不为匿名身份打标签");
    }

    private static async Task CheckQueryAsync(MatchHistoryDatabase db)
    {
        var owner = new PlayerProfile(1, "self", "本人", 99, 1);
        var first = Game(1, true);
        var second = Game(2, false) with { Deaths = 0, HasDeaths = true };
        var unknown = Game(3, null) with { Kills = 0, HasKills = false, DurationSeconds = 0, LeaguePointsDelta = null };
        foreach (var game in new[] { first, second })
        {
            var players = MatchDetailsViewModel.CreateDemoDetails(game, owner).Players.ToArray();
            players[0] = players[0] with { Puuid = owner.Puuid, DamageToChampions = 99000 };
            players[1] = players[1] with { Name = "同名#CN1", Puuid = game.GameId == 1 ? "a" : "b" };
            players[5] = players[5] with { Name = game.GameId == 1 ? "同名#CN1" : "新名#CN2", Puuid = game.GameId == 1 ? "b" : "a" };
            players[6] = players[6] with { Puuid = null };
            await db.GetDetailsAsync(owner, game.GameId, _ => Task.FromResult(new MatchDetails(game.GameId, players)), default);
        }
        var settings = AssistantSettings.Defaults with { RiftWeights = [0, 100, 0, 0, 0, 0, 0] };
        var model = new AdvancedHistoryViewModel([first, first, second, unknown], owner, db, settings);
        await model.LoadAsync(default);
        SelfTests.Equal(model.Games.Count == 3 && model.Coverage.Contains("2/3") && model.Players.Count == 8 &&
            model.Summary.Contains("50%"), true, "去重、详情覆盖、匿名排除、未知胜负");
        model.Query = "我跟新名#CN2一共遇到过多少次？";
        model.ParseCommand.Execute(null);
        SelfTests.Equal(model.Criteria.Encounter, "新名#CN2", "玩家查询提取");
        SelfTests.Equal(model.Games.Count, 3, "解析不改动当前结果");
        model.ApplyCommand.Execute(null);
        SelfTests.Equal(model.Games.Count, 1, "遇到玩家跨双方查询");
        model.ResetCommand.Execute(null);
        model.PlayerSearch = "同名#cn1";
        var player = model.Players.Single(p => p.Puuid == "a");
        SelfTests.Equal(model.Players.Count == 2 && player.Name == "新名#CN2" &&
            player.Allies.Wins == 1 && player.Enemies.Losses == 1, true, "同名不合并、旧名可查、胜率取本人视角");
        model.SelectAllyCommand.Execute(player);
        SelfTests.Equal(model.Games.Single().GameId, 1L, "按历史玩家账号查同队");
        model.ResetCommand.Execute(null);
        model.SelectEnemyCommand.Execute(player);
        SelfTests.Equal(model.Games.Single().GameId, 2L, "按历史玩家账号查对阵");
        var filter = model.Criteria;
        filter.Points.Maximum = "-12";
        filter.Kda.Minimum = "25.5";
        filter.Deaths.Maximum = "0";
        filter.Award = "SVP";
        model.ApplyCommand.Execute(null);
        SelfTests.Equal(model.Games.Single().GameId, 2L, "负胜点、完美 KDA、真实零死亡和本地 SVP");
        model.ResetCommand.Execute(null);
        filter = model.Criteria;
        filter.Start = filter.End = "2026-12-27";
        filter.AllyHeroes = "64 89";
        filter.EnemyHeroes = "103";
        filter.Lane = "MIDDLE";
        filter.Search = "103 3089";
        filter.Ally = "同名#cn1";
        filter.Award = "MVP";
        filter.Duration.Minimum = "30";
        filter.Kda.Maximum = "4";
        model.ApplyCommand.Execute(null);
        SelfTests.Equal(model.Games.Single().GameId, 1L, "北京午夜边界、整侧阵容、多词与评分联合查询");
        filter.AllyHeroes = "103";
        model.ApplyCommand.Execute(null);
        SelfTests.Equal(model.Games.Count, 0, "本人英雄不计入队友");
        model.ResetCommand.Execute(null);
        model.Criteria.Start = "2026-12-28";
        model.ApplyCommand.Execute(null);
        SelfTests.Equal(model.Games.Select(g => g.GameId).SequenceEqual(new long[] { 3, 2 }) &&
            model.Players.Single(p => p.Puuid == "a").Allies.Count == 0, true, "北京时间零点纳入起始日，玩家统计跟随结果");
        model.ResetCommand.Execute(null);
        model.Criteria.Kills.Maximum = "0";
        model.ApplyCommand.Execute(null);
        SelfTests.Equal(model.Games.Count, 0, "未知击杀不算零");
        model.Criteria.Kills.Minimum = "2";
        model.ApplyCommand.Execute(null);
        SelfTests.Equal(model.Error.Contains("下限"), true, "拒绝颠倒的范围");
        model.Criteria.Start = "2026-02-29";
        model.ApplyCommand.Execute(null);
        SelfTests.Equal(model.Error.Contains("日期"), true, "拒绝无效日期");
        var duplicate = MatchDetailsViewModel.CreateDemoDetails(unknown, owner).Players.ToArray();
        duplicate[0] = duplicate[0] with { Puuid = owner.Puuid };
        duplicate[2] = duplicate[2] with { Puuid = duplicate[1].Puuid };
        await db.GetDetailsAsync(owner, unknown.GameId, _ => Task.FromResult(new MatchDetails(unknown.GameId, duplicate)), default);
        var ambiguous = new AdvancedHistoryViewModel([unknown], owner, db, settings);
        await ambiguous.LoadAsync(default);
        SelfTests.Equal(ambiguous.Games.Count == 1 && ambiguous.Players.Count == 0, true, "冲突阵容保留本人摘要，不推断关系");
        var other = new AdvancedHistoryViewModel([first], owner with { Puuid = "other" }, db, settings);
        await other.LoadAsync(default);
        SelfTests.Equal(other.Players.Count, 0, "历史玩家按账号隔离");
    }

    private static async Task CheckWindowAsync()
    {
        var main = new MainViewModel();
        main.LoadDemo();
        var model = main.CreateAdvancedHistory();
        var window = new AdvancedHistoryWindow(model) { ShowActivated = false };
        try
        {
            window.Show();
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            model.Query = "最近100局里，我死亡超过10次但最终获胜的比赛";
            model.ParseCommand.Execute(null);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(model.Criteria.Deaths.Minimum == "11" && model.Criteria.Recent == "100" &&
                model.Criteria.Result == "胜", true, "自然语言转换成可编辑的闭区间");
            PlayerAnalysisTests.Snapshot(window, "advanced-history");
            model.ResetCommand.Execute(null);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            model.SelectAllyCommand.Execute(model.Players.First(p => p.HasAllies));
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(model.Games.Count, 15, "演示查询复用全员详情");
            PlayerAnalysisTests.Snapshot(window, "advanced-history-small");
            window.OnAccountChanging(window, EventArgs.Empty);
            SelfTests.Equal(window.IsVisible, false, "切换账号关闭查询");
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

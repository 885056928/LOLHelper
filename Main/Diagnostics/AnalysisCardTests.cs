using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;

namespace Main.Diagnostics;

internal static class AnalysisCardTests
{
    public static async Task RunAsync()
    {
        await VerifyRanksAsync();
        var row = new PlayerRowViewModel(new RosterMember("队友", 0, 1, "self", "测试玩家", 103, false));
        SelfTests.Equal(row.WinRateText, "—", "未读取战绩不能显示零胜率");
        var history = Enumerable.Range(0, 15).Select(i => new MatchRecord(i + 1, DateTimeOffset.UnixEpoch.AddHours(-i), 103,
            "阿狸", 420, "单双排位", i < 3, 7, 2, 5, 150, 1800)).ToArray();
        row.SetHistory(history);
        SelfTests.Equal(row.WinRateText, "20%", "卡片胜率统计全部十五局");
        SelfTests.Equal(row.KdaText, "6.00", "卡片KDA按总击杀助攻除以总死亡");
        SelfTests.Equal(row.StreakText, "3连胜", "连胜从最近一局连续统计");
        SelfTests.Equal(row.HistoryChampionIds.Count, 15, "英雄条保留每局英雄及顺序");
        SelfTests.Equal(row.PageMatches.Count, 6, "卡片默认六局");
        row.NextHistoryPageCommand.Execute(null);
        SelfTests.Equal(row.PageMatches[0].GameId, 7L, "第二页从第七局开始");
        row.NextHistoryPageCommand.Execute(null);
        SelfTests.Equal(row.PageMatches.Count, 3, "末页展示实际剩余三局");
        SelfTests.Equal(row.CanNextHistoryPage, false, "末页禁止下一页");
        row.NextHistoryPageCommand.Execute(null);
        SelfTests.Equal(row.HistoryPageText, "3 / 3", "命令不越过末页");
        row.SetHistory(history.Take(2).ToArray());
        SelfTests.Equal(row.HistoryPageText, "1 / 1", "刷新重置本卡片页码");
        row.SetHistory([history[0] with { Win = null, Deaths = 0 }, history[1] with { Win = true, Deaths = 0 }]);
        SelfTests.Equal(row.WinRateText, "100%", "未知胜负不进入胜率分母");
        SelfTests.Equal(row.StreakText, "", "未知胜负中断连胜统计");
        SelfTests.Equal(row.KdaText, "完美", "无死亡不除以零");

        var model = new MainViewModel();
        model.LoadDemo("GameStart");
        var window = new Views.AnalysisWindow(model);
        foreach (var size in new[] { new Size(1280, 940), new Size(1000, 680) })
        {
            window.Width = size.Width;
            window.Height = size.Height;
            window.Show();
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var cards = Descendants<Border>(window).Where(x => x.Name == "PlayerCard").ToArray();
            SelfTests.Equal(cards.Length, 10, "双队伍生成十张玩家卡片");
            SelfTests.Equal(cards.All(card => Descendants<TextBlock>(card).Any(text =>
                text.Text.Contains("单双") && text.Text.Contains("灵活") && text.ToolTip?.ToString()?.Contains("LP") == true)),
                true, "双方段位及胜点提示绑定到卡片");
            var allies = cards.Where(x => x.DataContext is PlayerRowViewModel player && player.Team == "队友").ToArray();
            var enemies = cards.Where(x => x.DataContext is PlayerRowViewModel player && player.Team == "对手").ToArray();
            SelfTests.Equal(allies.Select(x => Math.Round(x.TranslatePoint(new Point(), window).Y)).Distinct().Count(), 1, "队友五张卡片同排");
            SelfTests.Equal(enemies[0].TranslatePoint(new Point(), window).Y > allies[0].TranslatePoint(new Point(), window).Y, true, "对手卡片位于下排");
            SelfTests.Equal(cards.All(x => x.ActualWidth > 170 && x.ActualHeight > 180), true, "最小窗口卡片保留可读空间");
            SelfTests.Equal(cards.All(x => x.TranslatePoint(new Point(x.ActualWidth, x.ActualHeight), window).X <= window.ActualWidth), true, "卡片不横向越界");
            if (size.Height == 940)
                SelfTests.Equal(cards.All(x => Descendants<ScrollViewer>(x).All(scroll => scroll.ScrollableHeight < 1)), true, "默认窗口每张卡片六局完整显示无需滚动");
            else
            {
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                System.IO.Directory.CreateDirectory("reports");
                using var output = System.IO.File.Create("reports/analysis-cards-minimum.png");
                encoder.Save(output);
            }
        }
        window.Close();
        model.ApplyGamePhase("ChampSelect");
        SelfTests.Equal(model.Enemies.Count, 0, "选人未公开的对手不伪造卡片");
        var selectingModel = new MainViewModel();
        selectingModel.LoadDemo("ChampSelect");
        var selectingWindow = new Views.AnalysisWindow(selectingModel);
        selectingWindow.Show();
        await selectingWindow.Dispatcher.InvokeAsync(selectingWindow.UpdateLayout, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(Descendants<Border>(selectingWindow).Count(x => x.Name == "PlayerCard"), 5, "英雄选择仅显示五位队友");
        var opponentPanel = Descendants<Grid>(selectingWindow).Single(x => x.Name == "OpponentPanel");
        SelfTests.Equal(opponentPanel.IsVisible, false, "英雄选择隐藏整个对手区域");
        SelfTests.Equal(selectingWindow.Height, 540d, "选人窗口使用单队伍紧凑高度");
        selectingModel.ApplyGamePhase("GameStart");
        var publicRoster = new MainViewModel();
        publicRoster.LoadDemo("GameStart");
        foreach (var ally in publicRoster.Allies) selectingModel.Allies.Add(ally);
        foreach (var enemy in publicRoster.Enemies) selectingModel.Enemies.Add(enemy);
        await selectingWindow.Dispatcher.InvokeAsync(selectingWindow.UpdateLayout, DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(Descendants<Border>(selectingWindow).Count(x => x.Name == "PlayerCard"), 10, "同一窗口进入加载后显示双方十人");
        SelfTests.Equal(opponentPanel.IsVisible, true, "进入加载后显示对手区域");
        SelfTests.Equal(selectingWindow.Height, 940d, "进入加载后展开双队伍窗口高度");
        selectingWindow.Height = 850;
        selectingModel.ApplyGamePhase("InProgress");
        SelfTests.Equal(selectingWindow.Height, 850d, "游戏阶段更新不覆盖用户调整的窗口高度");
        selectingWindow.Close();
    }

    private static async Task VerifyRanksAsync()
    {
        var handler = new RankHandler();
        using var api = new LcuClient(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") });
        var model = new MainViewModel();
        model.ApplyProfile(new PlayerProfile(1, "self", "本人", 100, 1));
        PlayerRowViewModel[] rows =
        [
            new PlayerRowViewModel(new RosterMember("队友", 0, 1, "self", "本人", 103, false)),
            new PlayerRowViewModel(new RosterMember("队友", 1, 2, "ally", "队友", 103, false)),
            new PlayerRowViewModel(new RosterMember("对手", 2, 3, "enemy", "对手", 103, false)),
            new PlayerRowViewModel(new RosterMember("对手", 3, 4, "hidden", "匿名", 103, true))
        ];
        var load = typeof(MainViewModel).GetMethod("LoadContentAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)load.Invoke(model, [api, rows, true, false, false, CancellationToken.None])!;
        SelfTests.Equal(handler.Paths.Any(p => p.Contains("hidden") || p.EndsWith("/summoners/4")), false, "匿名玩家不请求身份、战绩或段位");
        SelfTests.Equal(handler.Paths.Count(p => p.StartsWith("/lol-ranked/")), 3, "复用本人段位，每位公开玩家只查询一次");
        SelfTests.Equal(rows[0].RankHint == model.Rank && model.Rank.Contains("0 LP"), true, "本人卡片展示真实零胜点");
        SelfTests.Equal(rows[1].RankText.Contains("暂不可用") && rows[1].Matches.Count == 1, true, "段位失败不影响战绩");
        SelfTests.Equal(rows[2].RankText.Contains("翡翠 II") && rows[2].RankText.Contains("未定级") &&
            rows[2].RankHint.Contains("38 LP"), true, "失败后继续读取另一方的单双与灵活段位");
        SelfTests.Equal(rows[3].RankText, "段位未公开", "匿名玩家无段位占位以外的信息");
    }

    private sealed class RankHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            if (path == "/lol-ranked/v1/ranked-stats/ally")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            var body = path switch
            {
                "/lol-summoner/v1/summoners/2" => """{"puuid":"ally"}""",
                "/lol-summoner/v1/summoners/3" => """{"puuid":"enemy"}""",
                "/lol-ranked/v1/current-ranked-stats" => """{"queueMap":{"RANKED_SOLO_5x5":{"tier":"MASTER","leaguePoints":0}}}""",
                "/lol-ranked/v1/ranked-stats/enemy" => """{"queueMap":{"RANKED_SOLO_5x5":{"tier":"Emerald","division":"II","leaguePoints":38},"RANKED_FLEX_SR":{"tier":"UNRANKED"}}}""",
                _ when path.EndsWith("/matches") => """{"games":[{"gameId":1,"participants":[{"championId":103,"stats":{"win":true}}]}]}""",
                _ => throw new InvalidOperationException(path)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T result) yield return result;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}

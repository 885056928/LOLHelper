using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;
using Main.Views;

namespace Main.Diagnostics;

internal static class PlayerAnalysisTests
{
    public static async Task RunAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"LOLHelper-relations-{Guid.NewGuid():N}.db");
        var db = new MatchHistoryDatabase(path);
        var owner = new PlayerProfile(1, "self", "本人", 20, 2);
        var model = new MainViewModel(db);
        model.ApplyProfile(owner);
        var demo = new MainViewModel();
        demo.LoadDemo();
        try
        {
            var matches = demo.PersonalMatches.Take(4).ToArray();
            var first = new PlayerRowViewModel(new RosterMember("对手", 1, 2, "a", "玩家甲", 103, false));
            var second = new PlayerRowViewModel(new RosterMember("对手", 2, 3, "b", "玩家乙", 64, false));
            var hidden = new PlayerRowViewModel(new RosterMember("对手", 3, 4, "hidden", "匿名", 0, true));
            first.SetHistory(matches);
            second.SetHistory(matches);
            hidden.SetHistory(matches);
            var handler = new SharedHandler();
            using var api = new LcuClient(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") });
            List<(PlayerRowViewModel, string)> roster = [(first, "a"), (second, "b"), (hidden, "hidden")];
            await model.LoadRelationsAsync(roster, default);
            await model.FillSharedDetailsAsync(api, roster, default);
            SelfTests.Equal(handler.Requests, 4, "按共同 GameId 去重补齐");
            SelfTests.Equal(hidden.Notebook is null && hidden.PairLabel == "", true, "匿名玩家不参与遭遇和组队判断");
            SelfTests.Equal(first.PairLabel == second.PairLabel && first.PairLabel.Length > 0, true, "同阵营三次同队命中相同标记");
            SelfTests.Equal(first.Notebook!.Encounters.Count, 4, "同场去重累计");
            SelfTests.Equal(first.Notebook.Encounters.Count(x => x.SameTeam), 2, "同队与交手分别计数");
            var draft = first.Notebook.CreateDraft();
            draft.Label = "配合良好";
            draft.Text = "  沟通及时  ";
            SelfTests.Equal(await draft.SaveAsync(), true, "本地保存标签与备注");
            var reader = new MatchHistoryDatabase(path);
            var loaded = await reader.ReadRelationsAsync("self", ["a", "b"], default);
            SelfTests.Equal(loaded!.Notes["a"], new PlayerNote("配合良好", "沟通及时"), "更名后按稳定标识恢复备注");
            var other = await reader.ReadRelationsAsync("another", ["a", "b"], default);
            SelfTests.Equal(other!.Notes.Count == 0 && !other.Between("a", "b").Any(), true, "切号隔离遭遇和备注");
            await model.LoadRelationsAsync(roster, default);
            await model.FillSharedDetailsAsync(api, roster, default);
            SelfTests.Equal(handler.Requests, 4, "相同场次命中缓存不重复请求");
            SelfTests.Equal(first.Notebook.Badge, "配合良好", "再次遇见显示标签");
            second.SetHistory(matches.Take(2).ToArray());
            MainViewModel.ApplyRelations([(first, "a"), (second, "b")], loaded);
            SelfTests.Equal(first.PairLabel, "", "不足三次不推断组队");
            second.SetHistory(matches);
            second.UpdateMember(second.Member with { Team = "队友" }, "盲僧");
            MainViewModel.ApplyRelations([(first, "a"), (second, "b")], loaded);
            SelfTests.Equal(first.PairLabel, "", "当前不同阵营不提示组队");
            draft.Label = PlayerNote.Empty.Label;
            draft.Text = "";
            SelfTests.Equal(await draft.SaveAsync(), true, "删除本地备注");
            SelfTests.Equal((await reader.ReadRelationsAsync("self", ["a"], default))!.Notes.Count, 0, "删除后无残留标签");

            model.ApplyGamePhase("Lobby");
            model.PersonalMatches.Add(matches[0] with { GameId = 999 });
            await model.FillSharedDetailsAsync(api, [], default);
            await model.FillSharedDetailsAsync(api, [], default);
            SelfTests.Equal(handler.Requests, 5, "回大厅补最新局，二次读取命中缓存");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try
            {
                await model.FillSharedDetailsAsync(api, roster, cancelled.Token);
                throw new InvalidOperationException("取消后不能继续补查");
            }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
            {
                SelfTests.Equal(handler.Requests, 5, "取消时不再请求详情");
            }

            var detail = new MatchDetailsViewModel(matches[0], owner, database: reader, offline: true);
            await detail.LoadAsync(default);
            var stats = new MatchStatsViewModel(detail);
            var mine = stats.Teams.SelectMany(t => t.Rows).Single(r => r.Player.IsSelf);
            SelfTests.Equal(mine.Participation, "75%", "参团率分母仅使用本队击杀");
            SelfTests.Equal(mine.DamageShare, "25%", "队伍伤害占比");
            SelfTests.Equal(mine.GoldShare, "—", "缺失金币时不伪造占比");
            SelfTests.Equal(stats.Teams.SelectMany(t => t.Rows).All(r => r.Award == ""), true, "单边详情不评选 MVP");
            foreach (var weight in stats.Weights)
            {
                weight.Value = weight.Name == "经济" ? 100 : 0;
            }
            SelfTests.Equal(stats.Teams.SelectMany(t => t.Rows).All(r => r.Score == "—"), true, "缺少经济样本不打分");
            stats.Metric = "治疗";
            SelfTests.Equal(stats.Teams.SelectMany(t => t.Rows).All(r => r.BarWidth == 0 && r.Value == "—"), true, "缺失值不冒充零治疗");
            stats.Metric = "分均补刀";
            SelfTests.Equal(stats.Teams.SelectMany(t => t.Rows).All(r => r.Value == "—"), true, "未提供补刀时不能显示分均零");
            stats.Metric = "分均伤害";
            SelfTests.Equal(stats.Teams.SelectMany(t => t.Rows).Single(r => r.Player.IsSelf).Value, "5", "分均按秒换算分钟");
            await VerifyWindowsAsync(demo);
        }
        finally
        {
            await demo.StopPersonalDetailsAsync();
            File.Delete(path);
        }
    }

    private static async Task VerifyWindowsAsync(MainViewModel demo)
    {
        var chart = new MatchStatsWindow(demo.PersonalDetails!);
        var editor = new PlayerNotebookWindow(demo.Allies[1].Notebook!.CreateDraft());
        try
        {
            chart.Show();
            await chart.Dispatcher.InvokeAsync(chart.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var stats = (MatchStatsViewModel)chart.DataContext;
            SelfTests.Equal(stats.Teams.Sum(t => t.Rows.Count), 10, "双方十人贡献图表");
            SelfTests.Equal(stats.Teams.SelectMany(t => t.Rows).Max(r => r.BarWidth), 1d, "同标尺最大值满宽");
            Snapshot(chart, "match-stats");
            var selector = (ListBox)chart.FindName("Metrics");
            foreach (var metric in stats.Metrics)
            {
                selector.SelectedItem = metric;
                SelfTests.Equal(stats.Metric, metric, "切换统计指标");
                SelfTests.Equal(stats.Teams.SelectMany(t => t.Rows).All(r => r.BarWidth is >= 0 and <= 1), true, "图表条形范围有效");
            }
            SelfTests.Equal(stats.Teams.SelectMany(t => t.Rows).Count(x => x.Award == "MVP"), 1, "胜方唯一 MVP");
            SelfTests.Equal(stats.Teams.SelectMany(t => t.Rows).Count(x => x.Award == "SVP"), 1, "败方唯一 SVP");
            ((CheckBox)chart.FindName("ScoreSettings")).IsChecked = true;
            await chart.Dispatcher.InvokeAsync(chart.UpdateLayout, DispatcherPriority.ApplicationIdle);
            Snapshot(chart, "score-weights");
            foreach (var weight in stats.Weights)
            {
                weight.Value = 0;
            }
            SelfTests.Equal(stats.Teams.SelectMany(t => t.Rows).All(x => x.Score == "—" && x.Award == ""), true, "无有效权重时不打分");
            stats.Weights.Single(x => x.Name == "输出").Value = 100;
            foreach (var team in stats.Teams)
            {
                var top = team.Rows.Single(x => x.Award != "");
                SelfTests.Equal(top.Player.DamageToChampions, team.Rows.Max(x => x.Player.DamageToChampions), "只看输出时按英雄伤害评选");
            }
            stats.Weights.Single(x => x.Name == "输出").Value = 0;
            stats.Weights.Single(x => x.Name == "生存").Value = 100;
            var tied = stats.Teams.Single(x => x.Team.Players.Any(p => p.IsSelf));
            SelfTests.Equal(tied.Rows.Count(x => x.Award != ""), 0, "最低阵亡并列时不凭名单顺序授奖");
            stats.ResetWeightsCommand.Execute(null);
            SelfTests.Equal(stats.Weights.Sum(x => x.Value), 100, "恢复当前模式默认权重");
            editor.Show();
            await editor.Dispatcher.InvokeAsync(editor.UpdateLayout, DispatcherPriority.ApplicationIdle);
            Snapshot(editor, "player-notebook");
        }
        finally
        {
            editor.Close();
            chart.Close();
        }
    }

    internal static void Snapshot(Window window, string name)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("reports");
        using var file = File.Create($"reports/{name}.png");
        encoder.Save(file);
    }

    private sealed class SharedHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var id = long.Parse(request.RequestUri!.Segments.Last());
            Requests++;
            var body = new
            {
                gameId = id, gameCreation = 1760000000000L + id * 1000, queueId = 420, gameDuration = 1200,
                participantIdentities = new[] { "self", "a", "b" }.Select((puuid, i) =>
                    new { participantId = i + 1, player = new { puuid, gameName = puuid } }).Reverse(),
                participants = Enumerable.Range(1, 3).Select(i => new
                {
                    participantId = i, championId = 103,
                    teamId = i == 1 || i == 2 && id % 2 == 0 || i == 3 && id == 1000 ? 100 : 200,
                    stats = new { win = id % 2 == 0, kills = i == 1 ? 2 : 1, assists = 1, deaths = 1, totalDamageDealtToChampions = i == 1 ? 100 : 150 }
                })
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) });
        }
    }
}

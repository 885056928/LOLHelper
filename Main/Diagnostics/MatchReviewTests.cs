using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;
using Main.Views;

namespace Main.Diagnostics;

internal static class MatchReviewTests
{
    private static readonly PlayerProfile Owner = new(77, "private-puuid", "private-name", 1, 1);
    private static readonly MatchRecord Game = new(9876543210, DateTimeOffset.UnixEpoch, 103, "阿狸", 420,
        "单双排位", true, 4, 1, 9, 155, 1800) { PlatformId = "TJ100" };

    public static async Task RunAsync()
    {
        var people = new[]
        {
            new MatchPlayer("队友", 100, Owner.Name, true, Game, 22000, 11200) { Puuid = Owner.Puuid, ParticipantId = 1 },
            new MatchPlayer("对手", 200, "private-opponent", false, Game with { ChampionId = 99, Win = false }, 18000, 10100)
                { Puuid = "other", ParticipantId = 2 }
        };
        var mock = new Fixture();
        using var api = new LcuClient(new HttpClient(mock, false) { BaseAddress = new Uri("https://127.0.0.1:12345") },
            resourceClient: new HttpClient(mock, false));
        var timeline = await api.GetTimelineAsync(Owner, Game, people, default);
        SelfTests.Equal(timeline.Detailed && timeline.Positions[1] == "MIDDLE", true, "匹配详细时间线分路");
        SelfTests.Equal(timeline.Events[0].Actor, 1, "按身份校正参与者编号");
        var gold = TimelineAnalysis.Economy(timeline, people);
        SelfTests.Equal(gold.Count, 2, "不完整帧不参与经济计算");
        SelfTests.Equal(gold[0].Gap, 300L, "经济差按真实队伍计算");
        var rows = TimelineAnalysis.Analyze(timeline, people, people[0], gold);
        SelfTests.Equal(rows.Single(x => x.Category == "对线").Detail.Contains("经验 +120"), true, "对线经验差");
        SelfTests.Equal(rows.Single(x => x.Category == "转折").Text.Contains("红方"), true, "两分钟经济逆转");
        SelfTests.Equal(rows.Single(x => x.Category == "团战").Detail.Contains("纳什男爵"), true, "团战及后续资源");
        SelfTests.Equal(rows.Single(x => x.Category == "阵亡").Detail.Contains("(7100, 7200)"), true, "阵亡位置");
        SelfTests.Equal(rows.Single(x => x.Category == "装备").ItemId, 3020, "回退撤销的购买");
        SelfTests.Equal(rows.Single(x => x.Category == "加点").Text, "W", "加点顺序");
        var noPosition = timeline with { Events = timeline.Events.Select(e => e with { X = null, Y = null }).ToArray() };
        var partialRows = TimelineAnalysis.Analyze(noPosition, people, people[0], gold);
        SelfTests.Equal(partialRows.Any(e => e.Category == "团战"), false, "不将缺少位置的击杀聚成团战");
        SelfTests.Equal(rows.Single(e => e.Category == "阵亡").Detail.Contains("中路"), true, "峡谷阵亡区域");
        mock.Mismatch = true;
        var fallback = await api.GetTimelineAsync(Owner, Game, people, default);
        SelfTests.Equal(!fallback.Detailed && fallback.Events.Count == 1, true, "错局回退本机事件");
        await api.GetTimelineAsync(Owner, Game with { PlatformId = "untrusted" }, people, default);
        SelfTests.Equal(mock.Authorizations, 2, "未知平台不申请服务授权");
        mock.OtherAccount = true;
        try
        {
            await api.GetTimelineAsync(Owner, Game, people, default);
            throw new InvalidOperationException("跨账号授权未阻止");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("账号已切换"))
        {
            SelfTests.Equal(mock.Authorizations, 3, "复核战绩服务账号");
        }
        mock.Mismatch = false;
        mock.OtherAccount = false;
        var probe = JsonSerializer.Serialize(await LiveProbe.ProbeMatchAsync(api, Owner, Game,
            new MatchDetails(Game.GameId, people), default));
        SelfTests.Equal(probe.Contains("Detailed") && probe.Contains("Ready") &&
            !probe.Contains("private") && !probe.Contains("9876543210"), true, "诊断仅读取时间线与录像状态，不输出标识");
        await CheckCacheAndAiAsync(people, timeline, fallback, mock);
        await CheckWindowAsync();
    }

    private static async Task CheckCacheAndAiAsync(MatchPlayer[] players, MatchTimeline timeline, MatchTimeline fallback, Fixture mock)
    {
        var file = Path.Combine(Path.GetTempPath(), $"LOLHelper-review-{Guid.NewGuid():N}.db");
        try
        {
            var db = new MatchHistoryDatabase(file);
            await db.GetDetailsAsync(Owner, Game.GameId, _ => Task.FromResult(new MatchDetails(Game.GameId, players)), default);
            await db.GetTimelineAsync(Owner, Game, _ => Task.FromResult(timeline), false, default);
            var retained = await db.GetTimelineAsync(Owner, Game, _ => Task.FromResult(fallback), true, default);
            SelfTests.Equal(retained?.Detailed, true, "不以基础事件覆盖完整帧");
            using var cancelled = new CancellationTokenSource();
            Task<MatchTimeline> CancelRead(CancellationToken token)
            {
                cancelled.Cancel();
                return Task.FromResult(timeline with { Frames = [] });
            }
            try
            {
                await db.GetTimelineAsync(Owner, Game, CancelRead, true, cancelled.Token);
                throw new InvalidOperationException("取消后不应继续写入时间线");
            }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
            {
                var prior = await db.GetTimelineAsync(Owner, Game, null, false, default);
                SelfTests.Equal(prior?.Frames.Count, timeline.Frames.Count, "取消更新不会破坏已缓存帧");
            }
            var other = Owner with { Puuid = "other" };
            SelfTests.Equal(await db.GetTimelineAsync(other, Game, null, false, default), null, "时间线账号隔离");
            var details = new MatchDetailsViewModel(Game, Owner, database: new MatchHistoryDatabase(file), offline: true);
            await details.LoadAsync(default);
            var model = new MatchReviewViewModel(details);
            await model.LoadAsync(false, default);
            SelfTests.Equal(model.Gold.Count, 2, "跨实例离线时间线");
            model.Category = "阵亡";
            SelfTests.Equal(model.Events.Count, 1, "仅所选玩家阵亡");
            model.Selected = model.Players[1];
            SelfTests.Equal(model.Events.Count, 2, "切换英雄重算阵亡记录");
            SelfTests.Equal(model.Facts.Any(x => x.Contains("private") || x.Contains("9876543210")), false, "模型事实不含玩家或场次标识");
            await VerifyModelCancellationAsync(model.Facts, mock);
            var comments = await ReviewAiClient.GenerateAsync("https://example.invalid/v1", "test-model", "fixture",
                model.Facts, default, mock);
            SelfTests.Equal(comments.Count, 1, "过滤未知引用、重复项和模型编造数字");
            SelfTests.Equal(comments[0].Fact, model.Facts[0], "使用本地原文展示引用事实");
            try
            {
                await ReviewAiClient.GenerateAsync("http://example.invalid", "test", "", model.Facts, default, mock);
                throw new InvalidOperationException("远程明文地址未阻止");
            }
            catch (ArgumentException)
            {
                SelfTests.Equal(mock.Reviews, 1, "无效配置不发请求");
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static async Task VerifyModelCancellationAsync(IReadOnlyList<string> facts, Fixture mock)
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try
        {
            await ReviewAiClient.GenerateAsync("http://127.0.0.1:11434/v1", "test", "", facts, stop.Token, mock);
            throw new InvalidOperationException("取消的模型请求未终止");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            SelfTests.Equal(mock.Reviews, 0, "已取消的请求不能调用模型");
        }
    }

    private static async Task CheckWindowAsync()
    {
        var details = new MatchDetailsViewModel(Game, Owner, demo: true);
        await details.LoadAsync(default);
        var window = new MatchReviewWindow(details) { Width = 960, Height = 650, ShowActivated = false };
        try
        {
            window.Show();
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var model = (MatchReviewViewModel)window.DataContext;
            SelfTests.Equal(model.CanGenerate || model.CanRefresh, false, "演示不使用网络");
            SelfTests.Equal(model.Gold.Count, 31, "逐分钟经济样本");
            model.Category = "团战";
            var events = (ListBox)window.FindName("EventList");
            events.SelectedIndex = 0;
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(events.SelectedItem is ReviewEvent { Category: "团战" }, true, "事件表与筛选联动");
            ((CheckBox)window.FindName("AiToggle")).IsChecked = true;
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            PlayerAnalysisTests.Snapshot(window, "review-compact");
            ((CheckBox)window.FindName("AiToggle")).IsChecked = false;
            window.Width = 1120;
            window.Height = 800;
            model.Category = "全部事件";
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            PlayerAnalysisTests.Snapshot(window, "match-review");
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class Fixture : HttpMessageHandler
    {
        public bool Mismatch { get; set; }
        public bool OtherAccount { get; set; }
        public int Authorizations { get; private set; }
        public int Reviews { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            var authorization = request.Headers.Authorization?.Parameter;
            string content;
            if (uri.Host == "example.invalid")
            {
                Reviews++;
                SelfTests.Equal(authorization, "fixture", "独立模型认证");
                SelfTests.Equal(path, "/v1/chat/completions", "兼容模型地址");
                var json = await request.Content!.ReadAsStringAsync(token);
                SelfTests.Equal(json.Contains("private") || json.Contains("9876543210"), false, "不发送原始身份信息");
                content = JsonSerializer.Serialize(new { choices = new[] { new { message = new
                {
                    content = """
                        {"reviews":[{"fact":9,"advice":"捏造击杀 99 次"},{"fact":999,"advice":"越界"},
                        {"fact":1,"advice":"回看进场前的队友位置。"},{"fact":1,"advice":"重复"}]}
                        """
                } } } });
            }
            else if (uri.Host == "127.0.0.1")
            {
                SelfTests.Equal(authorization, null, "本地请求不带服务认证");
                if (path == "/entitlements/v1/token")
                {
                    Authorizations++;
                }
                content = path switch
                {
                    "/lol-replays/v1/configuration" when request.Method == HttpMethod.Get => """{"isReplaysEnabled":true}""",
                    "/lol-replays/v1/metadata/9876543210" when request.Method == HttpMethod.Get => """{"gameId":9876543210,"state":"watch"}""",
                    "/lol-summoner/v1/current-summoner" => """{"puuid":"private-puuid","summonerId":77}""",
                    "/entitlements/v1/token" when OtherAccount => """{"accessToken":"temporary","subject":"other"}""",
                    "/entitlements/v1/token" => """{"accessToken":"temporary","subject":"private-puuid"}""",
                    "/lol-match-history/v1/game-timelines/9876543210" => """
                        {"frames":[{"events":[{"type":"BUILDING_KILL","timestamp":550000,"buildingType":"TOWER_BUILDING","teamId":200}]}]}
                        """,
                    _ => throw new InvalidOperationException(path)
                };
            }
            else
            {
                SelfTests.Equal(uri.GetLeftPart(UriPartial.Authority), "https://tj100-sgp.lol.qq.com:21019", "固定区服主机");
                SelfTests.Equal(authorization, "temporary", "仅授权访问战绩服务");
                content = uri.Segments.Last() switch
                {
                    "SUMMARY" => """
                        {"json":{"participants":[{"participantId":1,"puuid":"other","teamPosition":"MIDDLE"},{"participantId":2,"puuid":"private-puuid","teamPosition":"MIDDLE"}]}}
                        """,
                    "DETAILS" when Mismatch => """{"json":{"gameId":1}}""",
                    "DETAILS" => """
                        {"json":{"gameId":9876543210,"participants":[{"participantId":2,"puuid":"private-puuid"},{"participantId":1,"puuid":"other"}],
                         "frames":[{"timestamp":300000,"participantFrames":{"1":{"totalGold":2000,"xp":850},"2":{"totalGold":2300,"xp":970}},"events":[
                         {"type":"SKILL_LEVEL_UP","timestamp":31000,"skillSlot":2,"participantId":2},
                         {"type":"ITEM_PURCHASED","timestamp":32000,"itemId":1056,"participantId":2},
                         {"type":"ITEM_UNDO","timestamp":33000,"beforeId":1056,"participantId":2},
                         {"type":"ITEM_PURCHASED","timestamp":270000,"itemId":3020,"participantId":2}]},
                         {"timestamp":360000,"participantFrames":{"1":{"totalGold":3000}},"events":[
                         {"type":"CHAMPION_KILL","timestamp":321000,"killerId":2,"victimId":1,"position":{"x":7000,"y":7100}},
                         {"type":"CHAMPION_KILL","timestamp":330000,"killerId":1,"victimId":2,"position":{"x":7100,"y":7200}},
                         {"type":"CHAMPION_KILL","timestamp":336000,"killerId":2,"victimId":1,"position":{"x":7300,"y":7300}}]},
                         {"timestamp":420000,"participantFrames":{"1":{"totalGold":5200},"2":{"totalGold":3500}},"events":[
                         {"type":"ELITE_MONSTER_KILL","timestamp":380000,"killerId":1,"killerTeamId":200,"monsterType":"BARON_NASHOR"}]}]}}
                        """,
                    _ => throw new InvalidOperationException(path)
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };
        }
    }
}

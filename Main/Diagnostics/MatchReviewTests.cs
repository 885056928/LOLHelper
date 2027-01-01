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
        SelfTests.Equal(timeline.Frames[0].Players[1].X, 6240, "位置随参与者编号校正");
        SelfTests.Equal(timeline.Frames[0].Players[2].X, null, "缺失的帧坐标保持未知");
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
        CheckCombat();
        CheckScores();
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
            var noLocation = timeline with
            {
                Frames = timeline.Frames.Select(f => f with
                {
                    Players = f.Players.ToDictionary(p => p.Key, p => p.Value with { X = null, Y = null })
                }).ToArray()
            };
            var preserved = await db.GetTimelineAsync(Owner, Game, _ => Task.FromResult(noLocation), true, default);
            SelfTests.Equal(preserved?.Frames[0].Players[1].Y, 5120, "缓存刷新保留较完整的位置帧");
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
            var evidence = model.Events.Last();
            model.Category = "装备";
            model.LocateEvidenceCommand!.Execute(evidence);
            SelfTests.Equal(model.SelectedEvent, evidence, "引用定位到同一事件，切换不兼容筛选");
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
            await CheckEvidenceAsync(details, mock);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static async Task CheckEvidenceAsync(MatchDetailsViewModel details, Fixture mock)
    {
        var window = new MatchReviewWindow(details) { Title = "离线自检 · AI 引用定位", Width = 960, Height = 650, ShowActivated = false };
        var model = (MatchReviewViewModel)window.DataContext;
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.Idle) && model.Idle)
            {
                loaded.TrySetResult();
            }
        };
        try
        {
            window.Show();
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            model.Endpoint = "https://example.invalid/v1";
            model.Model = "test-model";
            ((CheckBox)window.FindName("AiToggle")).IsChecked = true;
            mock.EvidenceNumber = model.Facts.ToList().FindIndex(x => x.Contains(" 阵亡 · ")) + 1;
            SelfTests.Equal(mock.EvidenceNumber > 0, true, "阵亡已纳入复盘依据");
            model.Category = "装备";
            await model.GenerateAsync("fixture", default, mock);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var panel = (ReviewAdvicePanel)window.FindName("Advice");
            var list = (ItemsControl)panel.FindName("CommentList");
            var container = list.ItemContainerGenerator.ContainerFromIndex(0);
            var stack = (StackPanel)System.Windows.Media.VisualTreeHelper.GetChild(container, 0);
            var button = (Button)stack.Children[0];
            button.Command.Execute(button.CommandParameter);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(model.SelectedEvent?.Time == 330000 && model.Category == "阵亡", true, "点击 AI 引用同步筛选与事件");
            PlayerAnalysisTests.Snapshot(window, "review-evidence");
        }
        finally
        {
            window.Close();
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

    private static void CheckCombat()
    {
        var players = MatchDetailsViewModel.CreateDemoDetails(Game, Owner).Players;
        var data = TimelineDemo.Create(Game);
        TimelineEvent[] events =
        [
            new(300000, "CHAMPION_KILL", 6) { Victim = 1, X = 1000, Y = 13000 },
            new(302000, "CHAMPION_KILL", 3) { Victim = 8, X = 12000, Y = 1100 },
            new(306000, "CHAMPION_KILL", 2) { Victim = 6, X = 1420, Y = 12900 },
            new(310000, "CHAMPION_KILL", 4) { Victim = 9, X = 12500, Y = 1400 },
            new(326000, "CHAMPION_KILL", 7) { Victim = 2, X = 1600, Y = 12500 },
            new(329000, "CHAMPION_KILL", 5) { Victim = 10, X = 12400, Y = 1000 },
            new(360000, "BUILDING_KILL", 6) { Team = 100, Detail = "TOWER_BUILDING" },
            new(360001, "ELITE_MONSTER_KILL", 6) { Team = 200, Detail = "BARON_NASHOR" }
        ];
        var invalid = players[0] with { ParticipantId = 0 };
        var missing = data with { Events = [new TimelineEvent(1000, "CHAMPION_KILL", 0)] };
        SelfTests.Equal(TimelineAnalysis.Analyze(missing, [invalid], invalid, []).Any(e => e.Related), false, "无效编号不关联缺失来源的事件");
        var concurrent = data with { Events = events };
        var rows = TimelineAnalysis.Analyze(concurrent, players, players[0], TimelineAnalysis.Economy(concurrent, players));
        var fights = rows.Where(r => r.Category == "团战").ToArray();
        SelfTests.Equal(fights.Length, 2, "异地击杀交错时分别成团，间隔恰为 20 秒不断链");
        SelfTests.Equal(fights[0].Related && !fights[1].Related, true, "异地团战分别判断直接参与");
        SelfTests.Equal(fights[0].FightResult, "吃亏", "蓝方交换视角");
        SelfTests.Equal(fights[1].FightResult, "占优", "异地交换结果");
        SelfTests.Equal(fights[0].Detail.Contains("相对经济变化"), true, "真实采样区间");
        var red = TimelineAnalysis.Analyze(concurrent, players, players[5], []);
        SelfTests.Equal(red.First(x => x.Category == "团战").FightResult, "占优", "红方交换视角");
        var death = rows.Single(r => r.Death is not null);
        SelfTests.Equal(death.Death!.Kind, "团战阵亡", "精确关联交错团战");
        SelfTests.Equal(death.Detail.Contains("丢失防御塔") && !death.Detail.Contains("纳什男爵"), true, "阵亡后只统计 60 秒内资源");
        SelfTests.Equal(death.Text.Contains("孤立"), false, "旧缓存无队友位置不判断孤立");

        var isolated = data with
        {
            Events =
            [
                new(301000, "CHAMPION_KILL", 6) { Victim = 1, X = 7500, Y = 7500, Assists = [7] },
                new(330000, "ELITE_MONSTER_KILL", 0) { Detail = "DRAGON" },
                new(344000, "BUILDING_KILL", 1) { Team = 200, Detail = "TOWER_BUILDING" },
                new(480000, "CHAMPION_KILL", 6) { Victim = 1 }
            ],
            Frames = data.Frames.Select(f => f with
            {
                Players = f.Players.ToDictionary(p => p.Key, p => p.Value with { X = 1000, Y = 1000 })
            }).ToArray()
        };
        var deaths = TimelineAnalysis.Analyze(isolated, players, players[0], []).Where(r => r.Death is not null).ToArray();
        SelfTests.Equal(deaths[0].Text.Contains("被抓") && deaths[0].Text.Contains("少打多") && deaths[0].Text.Contains("孤立"), true, "帧插值识别人数劣势");
        SelfTests.Equal(deaths[0].Detail.Contains("归属未知") && deaths[0].Detail.Contains("取得防御塔"), true, "不把己方交换或未知资源算作损失");
        SelfTests.Equal(deaths[1].Death!.Mapped, false, "坐标缺失保留记录但不画点");
        SelfTests.Equal(deaths[1].Death!.Kind, "对线期单杀", "对线单杀");
    }

    private static void CheckScores()
    {
        var players = MatchDetailsViewModel.CreateDemoDetails(Game, Owner).Players;
        var teams = players.GroupBy(p => p.TeamId).Select(g => new MatchTeamViewModel(g.ToArray())).ToArray();
        var timeline = TimelineDemo.Create(Game);
        var scores = MatchStatsViewModel.ReviewScores(teams, timeline, AssistantSettings.Defaults, true);
        SelfTests.Equal(scores.Count, 10, "全员分位置复盘");
        SelfTests.Equal(scores.Values.Count(s => s.Award is "MVP" or "SVP"), 2, "胜负双方各评选唯一最高分");
        SelfTests.Equal(scores[players[2]].Parts.MaxBy(x => x.Weight)?.Name, "支援", "辅助侧重视野和保护");
        SelfTests.Equal(scores[players[1]].Parts.MaxBy(x => x.Weight)?.Name, "资源", "打野侧重资源");
        var noLane = timeline with { Positions = new Dictionary<int, string>() };
        var fallback = MatchStatsViewModel.ReviewScores(teams, noLane, AssistantSettings.Defaults, true);
        var basic = MatchStatsViewModel.ReviewScores(teams, timeline, AssistantSettings.Defaults, false);
        SelfTests.Equal(fallback.All(s => s.Value == basic[s.Key]), true, "分路不足整局回退基础权重");
        var tied = players.Select(p => players[0] with
        {
            ParticipantId = p.ParticipantId, TeamId = p.TeamId, Record = Game with { Win = p.TeamId == 100 }
        }).ToArray();
        var identical = timeline with
        {
            Events = [],
            Frames = [new TimelineFrame(300000, Enumerable.Range(1, 10).ToDictionary(i => i, i => new TimelinePlayer(1500, 950, 28)))]
        };
        var tiedTeams = tied.GroupBy(p => p.TeamId).Select(g => new MatchTeamViewModel(g.ToArray())).ToArray();
        var tiedScores = MatchStatsViewModel.ReviewScores(tiedTeams, identical, AssistantSettings.Defaults, true);
        SelfTests.Equal(tiedScores.Count == 10 && tiedScores.Values.All(s => s.Value == 50 && s.Award == ""), true, "对位持平不授予并列 MVP");
        var bridge = Game with { QueueId = 2400 };
        var aram = MatchDetailsViewModel.CreateDemoDetails(bridge, Owner).Players;
        var groups = aram.GroupBy(p => p.TeamId).Select(g => new MatchTeamViewModel(g.ToArray())).ToArray();
        var bridgeScores = MatchStatsViewModel.ReviewScores(groups, TimelineDemo.Create(bridge), AssistantSettings.Defaults, true);
        SelfTests.Equal(bridgeScores.Values.All(s => s.Mode == "大乱斗" && s.Parts.All(x => x.Name != "对线")), true, "海克斯大乱斗不猜测分路");
    }

    private static async Task CheckWindowAsync()
    {
        var details = new MatchDetailsViewModel(Game with { Deaths = 2 }, Owner, demo: true);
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
            var chart = (GoldChart)window.FindName("EconomyChart");
            SelfTests.Equal(chart.TimeAt(0), null, "坐标轴区域不触发定位");
            model.Seek(591000);
            SelfTests.Equal(model.SelectedEvent?.Category, "团战", "曲线定位保留分类");
            model.LocateDeathCommand.Execute(model.Deaths[0]);
            SelfTests.Equal(model.Category, "阵亡", "地图定位隐藏的阵亡");
            SelfTests.Equal(model.SelectedEvent?.Time, 591000, "地图选择对应事件");
            SelfTests.Equal(model.Score?.Mode, "中路", "分路评分");
            model.ScoreMode = "基础评分";
            SelfTests.Equal(model.Score?.Mode, "基础", "基础评分手动切换");
            model.ScoreMode = "分位置评分";
            model.Selected = model.Players[1];
            SelfTests.Equal(model.SelectedEvent, null, "切换英雄清除选中事件");
            SelfTests.Equal(model.Score?.Mode, "打野", "切换英雄同步分路");
            model.Selected = model.Players[0];
            model.Category = "全部事件";
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var markers = (ItemsControl)window.FindName("DeathMarkers");
            var presenter = (ContentPresenter)markers.ItemContainerGenerator.ContainerFromIndex(1);
            var pin = (Button)System.Windows.Media.VisualTreeHelper.GetChild(presenter, 0);
            pin.Command.Execute(pin.CommandParameter);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(model.SelectedEvent?.Death?.Kind, "资源争夺附近", "地图按钮定位资源附近阵亡");
            SelfTests.Equal(model.ReviewHint.Contains("20:30"), true, "回看提示跟随选中阵亡");
            var entry = (ListBoxItem)events.ItemContainerGenerator.ContainerFromItem(model.SelectedEvent!);
            var top = entry.TranslatePoint(new System.Windows.Point(), events).Y;
            SelfTests.Equal(top >= -1 && top < events.ActualHeight, true, "定位后事件滚动到可见区域");
            model.LocateDeathCommand.Execute(model.Deaths[0]);
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            SelfTests.Equal(chart.Selection, model.Deaths[0], "阵亡记录同步经济曲线");
            SelfTests.Equal(events.SelectedItem, model.Deaths[0], "阵亡记录同步事件表");
            SelfTests.Equal(chart.TimeAt(58 + (chart.ActualWidth - 82) / 2), 900000, "图表横轴对应对局时间");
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
        public int EvidenceNumber { get; set; }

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
                    content = EvidenceNumber > 0
                        ? JsonSerializer.Serialize(new { reviews = new[] { new { fact = EvidenceNumber, advice = "回看进场前的队友位置。" } } })
                        : """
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
                         "frames":[{"timestamp":300000,"participantFrames":{"1":{"totalGold":2000,"xp":850},"2":{"totalGold":2300,"xp":970,"position":{"x":6240,"y":5120}}},"events":[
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

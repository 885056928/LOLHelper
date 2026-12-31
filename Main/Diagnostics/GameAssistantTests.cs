using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;
using Main.Views;

namespace Main.Diagnostics;

internal static class GameAssistantTests
{
    private static readonly PlayerProfile Owner = new(1, "demo-0", "本人", 99, 1);

    public static async Task RunAsync()
    {
        SelfTests.Equal(LcuEventListener.IsRefreshEvent("""[8,"OnJsonApiEvent",{"uri":"/lol-matchmaking/v1/ready-check"}]"""u8.ToArray()), true, "确认事件唤醒监控");
        SelfTests.Equal(LcuEventListener.IsRefreshEvent("""[8,"OnJsonApiEvent",{"uri":"/lol-chat/v1/me"}]"""u8.ToArray()), false, "聊天事件不触发轮询");
        SelfTests.Equal(LcuEventListener.IsRefreshEvent("[8,"u8.ToArray()), false, "损坏事件不进入监控");
        var handler = new Fixture();
        using var api = new LcuClient(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") },
            resourceClient: new HttpClient(handler, false));
        await TestGuideAsync(api, handler);
        await TestReportAsync(api, handler);
    }

    private static async Task TestGuideAsync(LcuClient api, Fixture handler)
    {
        var model = new MainViewModel();
        model.LoadDemo("ChampSelect");
        var guide = model.Guide;
        var selection = await api.GetMayhemSelectionAsync(Owner);
        await guide.ObserveAsync(api, selection, default);
        SelfTests.Equal(handler.BuildRequests, 0, "关闭时不请求推荐");
        guide.ToggleCommand.Execute(null);
        await guide.ObserveAsync(api, selection, default);
        await guide.Loading;
        SelfTests.Equal(guide.Lane, "中路", "按本人格位取得分路");
        SelfTests.Equal(handler.LastBuild, "/api/global/champions/ranked/103/mid", "中路映射");
        SelfTests.Equal(guide.Build!.Rows.Single(x => x.Label == "出门装").Ids.SequenceEqual([1056, 2003, 2003]), true, "起始装备保留重复数量");
        SelfTests.Equal(guide.Build.Rows.Single(x => x.Label == "主系符文").Ids[0], 8112, "按场次选择完整符文");
        guide.Lane = "辅助";
        await guide.ObserveAsync(api, selection, default);
        await guide.Loading;
        SelfTests.Equal(handler.LastBuild, "/api/global/champions/ranked/103/support", "手动选择分路");
        await guide.ObserveAsync(api, selection with { QueueId = 2400 }, default);
        await guide.Loading;
        SelfTests.Equal(guide.Balance.Contains("治疗 -10%") && guide.Balance.Contains("非海克斯"), true, "调整项按列匹配且明确参考模式");
        SelfTests.Equal(handler.LastBuild, "/api/global/champions/aram/103/none", "大乱斗使用全段位");
        var window = new AnalysisWindow(model) { Width = 1000, Height = 500, ShowActivated = false };
        try
        {
            window.Show();
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            PlayerAnalysisTests.Snapshot(window, "champion-guide");
        }
        finally
        {
            window.Close();
        }
        await guide.ObserveAsync(api, selection with { ChampionId = 99, QueueId = 450 }, default);
        await guide.Loading;
        SelfTests.Equal(guide.Build is null && guide.Balance.Contains("输出伤害 -5%"), true, "拒绝错英雄推荐，保留独立的平衡数据");
        await guide.ObserveAsync(api, selection with { ChampionId = 0 }, default);
        SelfTests.Equal(guide.Build is null && guide.Balance.Length == 0, true, "取消选择清除旧建议");
        await guide.ResetAsync();
    }

    private static async Task TestReportAsync(LcuClient api, Fixture handler)
    {
        var path = Path.Combine(Path.GetTempPath(), $"LOLHelper-{Guid.NewGuid():N}.db");
        var database = new MatchHistoryDatabase(path);
        var model = new MainViewModel(database);
        model.LoadDemo("Lobby");
        try
        {
            SelfTests.Equal(await api.GetLeaguePointsDeltaAsync(99, 420, default), null, "错局通知不显示");
            SelfTests.Equal(await api.GetLeaguePointsDeltaAsync(2001, 440, default), null, "错队列通知不显示");
            handler.Reason = "LEAGUE_POINTS_UPDATE_SKIPPED_REMAKE";
            SelfTests.Equal(await api.GetLeaguePointsDeltaAsync(2001, 420, default), null, "跳过通知不记零分");
            handler.Reason = "";
            SelfTests.Equal(await api.GetLeaguePointsDeltaAsync(2001, 420, default), 0, "保留真实零分");
            handler.Delta = -18;
            SelfTests.Equal(await api.GetLeaguePointsDeltaAsync(2001, 420, default), -18, "保留负分");
            handler.Delta = 23;
            handler.DelayFirstNotification = true;
            await api.GetRosterAsync("GameStart", Owner, default);
            await model.ObserveReportAsync(api, Owner, "GameStart", default);
            await model.ObserveReportAsync(api, Owner, "WaitingForStats", default);
            await model.ObserveReportAsync(api, Owner, "Lobby", default);
            await model.ReportTask.WaitAsync(TimeSpan.FromSeconds(8));
            SelfTests.Equal(handler.NotificationsAfterDelay, 1, "大厅继续等待本局通知");
            SelfTests.Equal(handler.DetailsRequests, 1, "跨阶段同一场只生成一份战报");
            SelfTests.Equal(model.ReportVisible && model.ReportShares.Contains("80%"), true, "赛后本人参团率");
            var saved = (await database.ReadHistoryAsync(Owner, Owner, default)).Single();
            SelfTests.Equal(saved.PointsText, "+23 LP", "胜点持久化到正确场次");
            var other = Owner with { Puuid = "other" };
            await database.SaveReportMatchAsync(other, saved, default);
            SelfTests.Equal((await database.ReadHistoryAsync(other, other, default)).Single().LeaguePointsDelta, null, "同局胜点按账号隔离");
            var resumed = new MainViewModel(database);
            await resumed.RestoreHistoryAsync(default);
            await resumed.RecoverReportAsync(api, other, default);
            SelfTests.Equal(resumed.PersonalMatches.Single().LeaguePointsDelta, null, "账号复核失败不写入同场他人胜点");
            handler.CurrentOwner = other.Puuid;
            await resumed.RecoverReportAsync(api, other, default);
            handler.CurrentOwner = Owner.Puuid;
            SelfTests.Equal(resumed.PersonalMatches.Single().LeaguePointsDelta, 23, "重启后同局通知补齐胜点");
            await database.SaveLeaguePointsAsync(other, saved.GameId, -9, default);
            SelfTests.Equal((await database.ReadHistoryAsync(other, other, default)).Single().LeaguePointsDelta, 23, "重复通知保留已确认胜点");
            var window = new MainWindow(model, demo: true) { Width = 1000, Height = 680, ShowActivated = false };
            try
            {
                window.Show();
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                PlayerAnalysisTests.Snapshot(window, "post-game");
                model.OpenReportCommand.Execute(null);
                SelfTests.Equal(model.SelectedPersonalMatch?.GameId, 2001L, "点击报告定位到本场详情");
                SelfTests.Equal(model.ReportVisible, false, "跳转后收起报告");
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                PlayerAnalysisTests.Snapshot(window, "post-game-history");
            }
            finally
            {
                // 主窗口的关闭处理会结束整个应用，自检与现有页面测试一样隐藏即可。
                window.Hide();
                await model.StopPersonalDetailsAsync();
            }
            await model.StopReportAsync();
            handler.DelayFirstNotification = true;
            await model.ObserveReportAsync(api, Owner, "InProgress", default);
            await model.ObserveReportAsync(api, Owner, "EndOfGame", default);
            await model.StopReportAsync();
            SelfTests.Equal(model.ReportMatch is null && !model.ReportVisible && model.ReportTask.IsCompleted, true, "切换账号等待并清除旧战报");

            handler.Mayhem = true;
            await api.GetRosterAsync("GameStart", Owner, default);
            await model.ObserveReportAsync(api, Owner, "GameStart", default);
            await model.ObserveReportAsync(api, Owner, "Lobby", default);
            await model.ReportTask.WaitAsync(TimeSpan.FromSeconds(8));
            var finished = (await database.ReadHistoryAsync(Owner, Owner, default)).Single(x => x.GameId == 2002);
            SelfTests.Equal(finished.AugmentIds.SequenceEqual([1325]) && model.ReportMatch?.AugmentIds.Count == 1 &&
                model.PersonalMatches.Single(x => x.GameId == 2002).AugmentIds.Count == 1, true, "迟到强化联动战报、个人列表与磁盘");
        }
        finally
        {
            await model.StopReportAsync();
            File.Delete(path);
        }
    }

    private sealed class Fixture : HttpMessageHandler
    {
        public string CurrentOwner { get; set; } = Owner.Puuid;
        public bool Mayhem { get; set; }
        private int _mayhemDetails;
        public int BuildRequests { get; private set; }
        public string LastBuild { get; private set; } = "";
        public int DetailsRequests { get; private set; }
        public string Reason { get; set; } = "";
        public int Delta { get; set; }
        public bool DelayFirstNotification { get; set; }
        public int NotificationsAfterDelay { get; private set; }
        private bool _delayed;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            SelfTests.Equal(request.Method, HttpMethod.Get, "推荐与战报仅读取数据");
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/lol-ranked/v1/current-lp-change-notification")
            {
                if (DelayFirstNotification)
                {
                    DelayFirstNotification = false;
                    _delayed = true;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                }
                if (_delayed)
                {
                    NotificationsAfterDelay++;
                }
            }
            string body;
            if (path.StartsWith("/api/global/champions/"))
            {
                BuildRequests++;
                LastBuild = path;
                body = """
                    {"meta":{"version":"16.21"},"data":{"summary":{"id":103},
                    "starter_items":[{"ids":[1056,2003,2003],"play":120,"win":63}],
                    "summoner_spells":[{"ids":[4,14],"play":10570,"win":5250}],
                    "boots":[{"ids":[3020],"play":4000,"win":2010}],
                    "core_items":[{"ids":[3118,4645,3157],"play":32146,"win":15900}],
                    "runes":[{"play":10,"primary_rune_ids":[8128]},{"play":105000,"win":52000,
                    "primary_rune_ids":[8112,8139,8140,8106],"secondary_rune_ids":[8210,8226],"stat_mod_ids":[5008,5008,5001]}],
                    "skills":[{"order":["W","Q","E","Q","Q","R","Q","W","Q","W","R","W","W","E","E"],"play":10}]}}
                    """;
            }
            else if (path == "/lol-match-history/v1/games/2002")
            {
                var augment = ++_mayhemDetails > 1 ? 1325 : 0;
                body = $$$"""
                    {"gameId":2002,"gameCreation":1798502000000,"gameDuration":1130,"queueId":2400,
                     "participantIdentities":[{"participantId":1,"player":{"puuid":"demo-0"}}],
                     "participants":[{"participantId":1,"teamId":100,"championId":103,
                        "stats":{"win":true,"kills":5,"playerAugment1":{{{augment}}} } }]}
                    """;
            }
            else if (path == "/lol-match-history/v1/games/2001")
            {
                DetailsRequests++;
                body = """
                    {"gameId":2001,"gameCreation":1798500000000,"gameDuration":1580,"queueId":420,
                     "participantIdentities":[{"participantId":2,"player":{"puuid":"demo-0"}}],
                     "participants":[{"participantId":1,"teamId":100,"championId":99,"stats":{"win":true,"kills":5,"goldEarned":9000,"totalDamageDealtToChampions":10000}},
                      {"participantId":2,"teamId":100,"championId":103,"stats":{"win":true,"kills":5,"deaths":2,"assists":3,"goldEarned":11000,"totalDamageDealtToChampions":15000}}]}
                    """;
            }
            else
            {
                body = path switch
                {
                    "/lol-summoner/v1/current-summoner" => JsonSerializer.Serialize(new { puuid = CurrentOwner, summonerId = 1 }),
                    "/lol-gameflow/v1/session" when Mayhem => """{"gameData":{"gameId":2002,"queue":{"id":2400}}}""",
                    "/lol-gameflow/v1/session" => """{"gameData":{"gameId":2001,"queue":{"id":420}}}""",
                    "/lol-champ-select/v1/session" => """{"localPlayerCellId":0,"myTeam":[{"cellId":0,"championId":103,"assignedPosition":"middle"}]}""",
                    "/lol-ranked/v1/current-lp-change-notification" => $$"""
                        {"gameId":2001,"queueType":"RANKED_SOLO_5x5","changeReason":"GAME_END","notifyReason":"{{Reason}}","leaguePointsDelta":{{Delta}}}
                        """,
                    "/aram-changes/" => """
                        Patch <!-- -->26.21<table><tr><th>Champion ↑</th><th>Damage Done </th><th>Damage Taken </th><th>Healing Done </th><th>Shielding </th><th>Tenacity </th><th>Ability Haste </th><th>Attack Speed </th><th>Energy Regen </th></tr>
                        <tr><td><a href="/guide/ahri/">Ahri</a></td><td></td><td></td><td>-10%</td><td></td><td></td><td>0</td><td></td><td></td></tr>
                        <tr><td><a href="/guide/lux/">Lux</a></td><td>-5%</td><td></td><td></td><td></td><td></td><td>0</td><td></td><td></td></tr></table>
                        """,
                    "/latest/plugins/rcp-be-lol-game-data/global/default/v1/champion-summary.json" => """[{"id":103,"name":"Ahri"},{"id":99,"name":"Lux"}]""",
                    _ => throw new InvalidOperationException(path)
                };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}

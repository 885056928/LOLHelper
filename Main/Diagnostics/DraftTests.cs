using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;
using Main.Views;

namespace Main.Diagnostics;

internal static class DraftTests
{
    private static readonly PlayerProfile Owner = new(1, "draft-owner", "演示", 1, 1);
    private const string Patch = "16.24";

    internal static async Task RunAsync()
    {
        var fixture = new DraftHandler();
        using var api = new LcuClient(new HttpClient(fixture) { BaseAddress = new Uri("https://127.0.0.1:12345") },
            resourceClient: new HttpClient(fixture));
        var selection = await api.GetMayhemSelectionAsync(Owner);
        SelfTests.Equal(selection.EnemyChampionIds.SequenceEqual([157, 64]) &&
            selection.BannedChampionIds.SequenceEqual([17, 99]), true, "只取可见英雄和已完成禁用");
        var main = new MainViewModel();
        main.LoadDemo("ChampSelect");
        var guide = main.Guide;
        var match = new MatchRecord(1, DateTimeOffset.UtcNow, 1, "安妮", 420, "排位", true, 1, 1, 1, 10, 1200)
        {
            TeamPosition = "MIDDLE"
        };
        MatchRecord[] games = [match, match, match with { GameId = 2, Win = null }, match with { GameId = 3, ChampionId = 99 },
            match with { GameId = 4, ChampionId = 103 }, match with { GameId = 5, ChampionId = 64 },
            match with { GameId = 6, ChampionId = 17 }, match with { GameId = 7, ChampionId = 45, TeamPosition = "TOP" }];
        async Task Observe()
        {
            await guide.ObserveAsync(api, selection, default, Owner, games, Patch);
            await guide.Loading;
        }

        guide.MatchupCommand.Execute(null);
        await Observe();
        var preview = main.CreateDraftAdvice();
        SelfTests.Equal(!preview.CanGenerate && preview.Facts.Any(f => f.StartsWith("敌方 · ")) &&
            !preview.Facts.Any(f => f.Contains(Owner.Puuid)), true, "演示选人仅预览公开英雄，不含账号身份");
        SelfTests.Equal(guide.MatchRows.Select(r => r.Id).SequenceEqual([99, 1, 17]) &&
            guide.MatchRows[1].Games == 1000 && guide.MatchRows[1].Rate == 40 && guide.MatchRows[^1].Small, true, "当前英雄视角、低样本后排、异常样本排除");
        guide.Target = 157;
        await Observe();
        SelfTests.Equal(guide.MatchRows[0].Rate == 60 && guide.MatchRows[0].Personal == "2 局 · 100%", true,
            "查询对手后反转胜率，个人使用去重且排除未知胜负");
        guide.Group = 1;
        SelfTests.Equal(guide.MatchRows.Count, 2, "优势对位");
        guide.Group = 2;
        SelfTests.Equal(guide.MatchRows.Single().Id, 99, "劣势对位");
        guide.Group = 3;
        SelfTests.Equal(guide.MatchRows.Single().Id, 1, "英雄池限制可选范围、分路及双方已选和禁用");
        guide.Group = 0;
        guide.DetailCommand.Execute(guide.MatchRows.First());
        await Observe();
        SelfTests.Equal(guide.Detail.Contains("60.0%") && guide.Detail.Contains("75%"), true, "整局胜率与对线击杀占比分离");
        SelfTests.Equal(guide.AlliedSummary.Contains("法师") && guide.EnemySummary.Contains("可见 2"), true, "双方可见阵容分析");
        var calls = fixture.ListCalls;
        await api.GetMatchupsAsync(157, "mid", "gold_plus", default);
        SelfTests.Equal(fixture.ListCalls, calls, "同分路同段位命中缓存");
        var dialog = new AnalysisWindow(main) { Width = 1000, Height = 500, ShowActivated = false, Title = "演示 · 对局分析" };
        try
        {
            dialog.Show();
            await dialog.Dispatcher.InvokeAsync(dialog.UpdateLayout, DispatcherPriority.ApplicationIdle);
            PlayerAnalysisTests.Snapshot(dialog, "champion-matchups");
            fixture.WrongPatch = true;
            guide.ReloadMatchupsCommand.Execute(null);
            await Observe();
            SelfTests.Equal(guide.MatchRows.Count == 0 && guide.MatchStatus.Contains("不一致"), true, "过期补丁不用于推荐");
            fixture.WrongPatch = false;
            guide.ToggleCommand.Execute(null);
            await Observe();
            SelfTests.Equal(guide.CoreNames.Count == 2 && guide.RuneNames.Count == 2 && guide.CanApplyRunes, true, "多个独立方案及版本门禁");
            guide.CoreIndex = 1;
            guide.RuneIndex = 1;
            SelfTests.Equal(guide.GuideRows.Single(r => r.Label == "核心装备").Ids[0] == 3089 &&
                guide.GuideRows.Single(r => r.Label == "主系符文").Ids[0] == 8112, true, "手动切换方案");
            await dialog.Dispatcher.InvokeAsync(dialog.UpdateLayout, DispatcherPriority.ApplicationIdle);
            PlayerAnalysisTests.Snapshot(dialog, "champion-plans");
            var choices = guide.Build!.RuneChoices;
            guide.ApplyRunesCommand.Execute(null);
            guide.ApplyRunesCommand.Execute(null);
            selection = selection with { ChampionId = 0 };
            await Observe();
            SelfTests.Equal(fixture.Writes == 0 && guide.Build is null, true, "英雄变化取消排队中的手动操作");
            await TestRunesAsync(api, fixture, choices[0].Setup!, choices[1].Setup!);
        }
        finally
        {
            dialog.Close();
            await guide.ResetAsync();
        }
    }

    private static async Task TestRunesAsync(LcuClient api, DraftHandler fixture, RuneSetup first, RuneSetup second)
    {
        var target = await api.GetMayhemSelectionAsync(Owner);
        var path = Path.Combine(Path.GetTempPath(), $"LOLHelper-Runes-{Guid.NewGuid():N}.json");
        async Task Reject(Func<Task<string>> operation)
        {
            var writes = fixture.Writes;
            var rejected = false;
            try
            {
                await operation();
            }
            catch (InvalidOperationException)
            {
                rejected = true;
            }
            SelfTests.Equal(rejected && fixture.Writes == writes, true, "不安全的符文操作不发写请求");
        }
        Task<string> Apply(RuneSetup setup)
        {
            return api.ApplyRunesAsync(Owner, target, Patch, setup, path, default);
        }
        try
        {
            fixture.Capacity = 1;
            await Reject(() => Apply(first));
            fixture.Capacity = 2;
            await Reject(() => Apply(first with { Perks = [1, 2, 3] }));
            await Reject(() => api.ApplyRunesAsync(Owner, target, "16.23", first, path, default));
            await Reject(() => api.ApplyRunesAsync(Owner with { Puuid = "other" }, target, Patch, first, path, default));
            await Reject(() => api.ApplyRunesAsync(Owner, target with { ChampionId = 157 }, Patch, first, path, default));
            fixture.SwitchOnRecheck = true;
            await Reject(() => Apply(first));
            fixture.SwitchOnRecheck = false;
            await Apply(first);
            SelfTests.Equal(fixture.Active == 2 && File.Exists(path) && fixture.Writes == 1, true, "首次创建专页并保留备份");
            await Apply(first);
            SelfTests.Equal(fixture.Writes, 1, "重复应用同一套不覆盖备份");
            await api.RestoreRunesAsync(Owner, target, path, default);
            SelfTests.Equal(fixture.Active, 1, "首次恢复只切回原活动页");
            fixture.Temporary = true;
            await Reject(() => Apply(second));
            fixture.Temporary = false;
            await Apply(second);
            SelfTests.Equal(fixture.Applied!.SequenceEqual(second.Perks), true, "更新已有助手页，保留碎片重复项和顺序");
            var saved = await File.ReadAllTextAsync(path);
            fixture.RejectUpdate = true;
            var before = fixture.Writes;
            var rejected = false;
            try
            {
                await Apply(first);
            }
            catch (LcuApiException)
            {
                rejected = true;
            }
            fixture.RejectUpdate = false;
            SelfTests.Equal(rejected && fixture.Writes == before + 1 && saved == await File.ReadAllTextAsync(path), true,
                "写入被明确拒绝时不重试，保留之前的恢复点");
            fixture.Applied![0] = 9999;
            await Reject(() => api.RestoreRunesAsync(Owner, target, path, default));
            fixture.Applied = second.Perks.ToArray();
            await api.RestoreRunesAsync(Owner, target, path, default);
            SelfTests.Equal(fixture.Applied.SequenceEqual(first.Perks) && fixture.Active == 1, true, "恢复专页内容和原活动页");
            await Reject(() => api.RestoreRunesAsync(Owner, target, path, default));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class DraftHandler : HttpMessageHandler
    {
        public int ListCalls { get; private set; }
        public bool WrongPatch { get; set; }
        public int Writes { get; private set; }
        public int Capacity { get; set; }
        public bool Temporary { get; set; }
        public bool SwitchOnRecheck { get; set; }
        public bool RejectUpdate { get; set; }
        private int _pageChecks;
        public int Active { get; private set; } = 1;
        public int[]? Applied { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            if (request.Method != HttpMethod.Get)
            {
                Writes++;
                SelfTests.Equal(uri.Host, "127.0.0.1", "写入仅访问模拟回环地址");
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var body = json.RootElement;
                if (path == "/lol-perks/v1/currentpage")
                {
                    Active = body.GetInt32();
                }
                else
                {
                    SelfTests.Equal(path, Applied is null ? "/lol-perks/v1/pages" : "/lol-perks/v1/pages/2", "只写专页");
                    SelfTests.Equal(request.Method, Applied is null ? HttpMethod.Post : HttpMethod.Put, "首次创建，后续更新");
                    SelfTests.Equal(body.GetProperty("name").GetString(), "英雄联盟助手 · 推荐", "专属页名称");
                    if (RejectUpdate)
                    {
                        return new HttpResponseMessage(HttpStatusCode.BadRequest);
                    }
                    Applied = body.GetProperty("selectedPerkIds").EnumerateArray().Select(i => i.GetInt32()).ToArray();
                    Active = 2;
                }
                return Respond(new { id = Active });
            }
            if (uri.Host == "lol-api-champion.op.gg")
            {
                SelfTests.Equal(request.Headers.Authorization is null, true, "外部请求无客户端凭据");
                if (path.EndsWith("/counters"))
                {
                    ListCalls++;
                    return Respond(new
                    {
                        meta = new { version = WrongPatch ? "16.23" : Patch },
                        data = new[] { new { champion_id = 1, play = 1000, win = 400 }, new { champion_id = 99, play = 800, win = 440 },
                            new { champion_id = 17, play = 3, win = 0 }, new { champion_id = 64, play = 3, win = 4 } }
                    });
                }
                if (path.EndsWith("/counters/1"))
                {
                    SelfTests.Equal(uri.Query.Contains("version=16.24"), true, "对位详情固定列表版本");
                    return Respond(new
                    {
                        meta = new { version = Patch },
                        data = new[] { new { champion_id = 157, play = 1000, win = 400, lane_kill = 2 },
                            new { champion_id = 1, play = 1000, win = 600, lane_kill = 6 } }
                    });
                }
                return Respond(new
                {
                    meta = new { version = Patch },
                    data = new
                    {
                        summary = new { id = 103 },
                        core_items = new[] { new { ids = new[] { 3118, 4645, 3157 }, play = 2000, win = 1000 },
                            new { ids = new[] { 3089, 4645, 3157 }, play = 1200, win = 640 } },
                        runes = new[] { Runes(8128, 900), Runes(8112, 800) }
                    }
                });
            }
            switch (path)
            {
                case "/lol-summoner/v1/current-summoner":
                    return Respond(new { puuid = Owner.Puuid, summonerId = 1 });
                case "/lol-gameflow/v1/gameflow-phase":
                    return Respond("ChampSelect");
                case "/lol-gameflow/v1/session":
                    return Respond(new { gameData = new { queue = new { id = 420 } } });
                case "/lol-patch/v1/game-version":
                    return Respond("16.24.1");
                case "/lol-champ-select/v1/session":
                    return Respond(new
                    {
                        localPlayerCellId = 1, myTeam = new[] { new { cellId = 1, championId = 103, assignedPosition = "middle" } },
                        theirTeam = new[] { new { championId = 157 }, new { championId = 64 }, new { championId = 0 } },
                        bans = new { myTeamBans = new[] { 99, -1 } },
                        actions = new[] { new[] { new { type = "ban", championId = 17, completed = true },
                            new { type = "ban", championId = 1, completed = false } } }
                    });
                case "/lol-champ-select/v1/pickable-champion-ids":
                    return Respond(new[] { 1, 17, 64, 99, 103 });
                case "/lol-perks/v1/inventory":
                    return Respond(new { ownedPageCount = Capacity });
                case "/lol-perks/v1/currentpage":
                    return Respond(new { id = SwitchOnRecheck && ++_pageChecks == 2 ? 3 : Active });
                case "/lol-perks/v1/pages":
                    var pages = new List<object> { new { id = 1, isEditable = true, name = "常用页" } };
                    if (Applied is not null)
                    {
                        pages.Add(new { id = 2, isEditable = true, isTemporary = Temporary, name = "英雄联盟助手 · 推荐",
                            primaryStyleId = 8100, subStyleId = 8200, selectedPerkIds = Applied });
                    }
                    return Respond(pages);
                case "/lol-game-data/assets/v1/perkstyles.json":
                    return Respond(new
                    {
                        styles = new[] { new { id = 8100, slots = new[] { Slot(8112, 8128), Slot(8139), Slot(8140), Slot(8106),
                            Slot(5008), Slot(5008), Slot(5001) } }, new { id = 8200, slots = new[] { Slot(8214), Slot(8226), Slot(8210), Slot(8236) } } }
                    });
                default:
                    throw new InvalidOperationException(path);
            }
        }

        private static object Runes(int first, int play)
        {
            return new { primary_page_id = 8100, secondary_page_id = 8200, primary_rune_ids = new[] { first, 8139, 8140, 8106 },
                secondary_rune_ids = new[] { 8210, 8226 }, stat_mod_ids = new[] { 5008, 5008, 5001 }, play, win = 460 };
        }

        private static object Slot(params int[] perks)
        {
            return new { perks };
        }

        private static HttpResponseMessage Respond(object value)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };
        }
    }
}

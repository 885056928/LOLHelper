using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Reflection;
using System.Windows.Controls;
using LCU_API;
using Main.ViewModels;

namespace Main.Diagnostics;

internal static class AutoHonorTests
{
    public static async Task RunAsync()
    {
        SelfTests.Equal(new MainViewModel().AutoHonorEnabled, true, "正常启动自动点赞默认开启");
        var demoModel = new MainViewModel();
        demoModel.LoadDemo();
        SelfTests.Equal(demoModel.AutoHonorEnabled, false, "演示模式不启用自动点赞");
        var model = new MainViewModel();
        var window = new MainWindow(model, demo: true);
        var toggle = (CheckBox)window.FindName("AutoHonorCheckBox");
        await System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(() => window.UpdateLayout(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        toggle.IsChecked = false;
        await System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(model.AutoHonorEnabled, false, "点赞开关可以随时关闭");
        model.AutoHonorEnabled = true;
        await System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(toggle.IsChecked, true, "模型开启同步到点赞开关");
        await RespectsReturnOrderingAsync();
        using (var handler = new HonorHandler { Votes = 2 })
        using (var api = CreateApi(handler))
        {
            var result = await api.CheckAndHonorAsync(() => true, "EndOfGame", "self");
            SelfTests.Equal(result.CanReturnToLobby, true, "整单提交成功后允许自动返回");
            SelfTests.Equal(handler.Targets.Count, 2, "按客户端名额点赞");
            SelfTests.Equal(handler.Targets[0], "friend", "优先组队好友");
            SelfTests.Equal(handler.Targets[1] is "ally1" or "ally2", true, "剩余名额随机真实队友");
            SelfTests.Equal(handler.Writes.Last(), "ballot", "先选对象再提交整张票单");
            await api.CheckAndHonorAsync(() => true, "EndOfGame", "self");
            SelfTests.Equal(handler.Submits, 1, "同局票单只能提交一次");
        }
        using (var handler = new HonorHandler { Votes = 2 })
        using (var api = CreateApi(handler))
        {
            handler.Honored.Add("friend");
            await api.CheckAndHonorAsync(() => true, "EndOfGame", "self");
            SelfTests.Equal(handler.Targets.Count, 1, "手动点赞占用名额，不重复或覆盖");
            SelfTests.Equal(handler.Targets.Contains("friend"), false, "不再次点赞手动选中的好友");
        }
        foreach (var mode in new[] { "zero-votes", "no-allies", "legacy", "wrong-ballot", "wrong-account", "missing-pool", "missing-bot" })
        {
            using var handler = new HonorHandler { Mode = mode };
            using var api = CreateApi(handler);
            await api.CheckAndHonorAsync(() => true, "EndOfGame", "self");
            SelfTests.Equal(handler.Writes.Count, 0, mode + "不得猜测目标、名额或账号");
        }
        foreach (var phase in new[] { "Lobby", "InProgress", "ChampSelect", "WaitingForStats" })
        {
            using var handler = new HonorHandler();
            using var api = CreateApi(handler);
            await api.CheckAndHonorAsync(() => true, phase, "self");
            SelfTests.Equal(handler.Reads, 0, phase + "不提前读取/写入点赞");
        }
        using (var handler = new HonorHandler())
        using (var api = CreateApi(handler))
        {
            await api.CheckAndHonorAsync(() => false, "EndOfGame", "self");
            SelfTests.Equal(handler.Reads, 0, "关闭开关不读取点赞接口");
            var enabled = true;
            handler.BeforePhaseRead = () => enabled = false;
            await api.CheckAndHonorAsync(() => enabled, "EndOfGame", "self");
            SelfTests.Equal(handler.Writes.Count, 0, "读取期间关闭开关不得点赞");
        }
        using (var handler = new HonorHandler())
        using (var api = CreateApi(handler))
        {
            handler.BeforePhaseRead = () => handler.Phase = "Lobby";
            await api.CheckAndHonorAsync(() => true, "EndOfGame", "self");
            SelfTests.Equal(handler.Writes.Count, 0, "阶段改变不得使用旧票单");
        }
        foreach (var failSubmit in new[] { false, true })
        {
            var state = new AutoHonorState();
            using (var handler = new HonorHandler { FailVote = !failSubmit, FailSubmit = failSubmit })
            using (var api = CreateApi(handler, state))
            {
                try { await api.CheckAndHonorAsync(() => true, "EndOfGame", "self"); }
                catch (HttpRequestException) { }
                SelfTests.Equal(handler.Writes.Count > 0, true, "模拟已发出请求但响应丢失");
            }
            using var reconnectedHandler = new HonorHandler();
            using var reconnected = CreateApi(reconnectedHandler, state);
            await reconnected.CheckAndHonorAsync(() => false, "EndOfGame", "self");
            var pending = await reconnected.CheckAndHonorAsync(() => true, "EndOfGame", "self");
            SelfTests.Equal(reconnectedHandler.Writes.Count, 0, "重连和切换开关不能重发未知结果");
            SelfTests.Equal(pending.CanReturnToLobby, false, "未确认提交时暂停自动返回");
        }
        var clock = new TestClock();
        using (var handler = new HonorHandler { Mode = "missing-ballot" })
        using (var api = CreateApi(handler, new AutoHonorState(clock)))
        {
            SelfTests.Equal((await api.CheckAndHonorAsync(() => true, "EndOfGame", "self")).CanReturnToLobby, false, "票单尚未到达先等待");
            clock.Advance(30);
            SelfTests.Equal((await api.CheckAndHonorAsync(() => true, "EndOfGame", "self")).CanReturnToLobby, true, "没有票单最多等待三十秒");
            handler.Mode = "";
            handler.GameId = 18;
            await api.CheckAndHonorAsync(() => true, "EndOfGame", "self");
            SelfTests.Equal(handler.Submits, 1, "新对局不能沿用旧局等待超时");
        }
        using (var handler = new HonorHandler { Votes = 10 })
        using (var api = CreateApi(handler))
        {
            await api.CheckAndHonorAsync(() => true, "PreEndOfGame", "self");
            SelfTests.Equal(handler.Targets.Count, 3, "票数多于队友时仅点赞三名真实队友");
            SelfTests.Equal(handler.Targets.Distinct().Count(), 3, "不重复、不点赞自己、机器人或对手");
        }
        using (var handler = new HonorHandler { Mode = "missing-party" })
        using (var api = CreateApi(handler))
        {
            await api.CheckAndHonorAsync(() => true, "EndOfGame", "self");
            SelfTests.Equal(handler.Writes.Count, 0, "组队名单未知不能提前消耗点赞名额");
            handler.Mode = "";
            await api.CheckAndHonorAsync(() => true, "EndOfGame", "self");
            SelfTests.Equal(handler.Targets[0], "friend", "名单就绪后仍优先好友");
        }
        using (var handler = new HonorHandler())
        using (var api = CreateApi(handler, new AutoHonorState(clock)))
        {
            handler.BeforePhaseRead = () => clock.Advance(31);
            var result = await api.CheckAndHonorAsync(() => true, "EndOfGame", "self");
            SelfTests.Equal(handler.Writes.Count, 0, "读取耗尽三十秒预算后不能继续写入");
            SelfTests.Equal(result.CanReturnToLobby, true, "超时解除自动返回等待");
        }
    }

    private static async Task RespectsReturnOrderingAsync()
    {
        using var handler = new HonorHandler { Mode = "missing-ballot" };
        using var api = CreateApi(handler);
        var model = new MainViewModel { AutoHonorEnabled = true, AutoStartEnabled = true };
        model.ApplyProfile(new PlayerProfile(0, "self", "测试", 1, 0));
        typeof(MainViewModel).GetField("_api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, api);
        Task Poll() => (Task)typeof(MainViewModel).GetMethod("RefreshControlAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [CancellationToken.None])!;
        await Poll();
        SelfTests.Equal(handler.Writes.Count, 0, "主监控等待点赞时不提前返回房间");
        handler.Mode = "";
        await Poll();
        SelfTests.Equal(string.Join(',', handler.Writes), "friend,ballot,return", "主监控先点赞并提交，再自动返回房间");
    }

    private static LcuClient CreateApi(HttpMessageHandler handler, AutoHonorState? state = null)
        => new(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") }, autoHonor: state);

    private sealed class TestClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(int seconds) => _timestamp += TimeSpan.FromSeconds(seconds).Ticks;
    }

    private sealed class HonorHandler : HttpMessageHandler
    {
        public string Mode { get; set; } = "";
        public string Phase { get; set; } = "EndOfGame";
        public long GameId { get; set; } = 17;
        public int Votes { get; set; } = 1;
        public int Reads { get; private set; }
        public int Submits { get; private set; }
        public bool FailVote { get; set; }
        public bool FailSubmit { get; set; }
        public Action? BeforePhaseRead { get; set; }
        public List<string> Honored { get; } = [];
        public List<string> Targets { get; } = [];
        public List<string> Writes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post)
            {
                if (path == "/lol-honor/v1/honor")
                {
                    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                    SelfTests.Equal(body.RootElement.GetProperty("honorType").GetString(), "HEART", "使用友善点赞类别");
                    var target = body.RootElement.GetProperty("recipientPuuid").GetString()!;
                    Targets.Add(target);
                    Writes.Add(target);
                    if (FailVote) throw new HttpRequestException("模拟点赞响应丢失");
                    Honored.Add(target);
                }
                else if (path == "/lol-honor/v1/ballot")
                {
                    Writes.Add("ballot");
                    Submits++;
                    if (FailSubmit) throw new HttpRequestException("模拟票单提交响应丢失");
                }
                else if (path == "/lol-lobby/v2/play-again") Writes.Add("return");
                else throw new InvalidOperationException("意外写入：" + path);
                return new(HttpStatusCode.NoContent);
            }
            Reads++;
            object response;
            if (path == "/lol-gameflow/v1/session") response = new { gameData = new { gameId = GameId } };
            else if (path == "/lol-summoner/v1/current-summoner") response = new { puuid = Mode == "wrong-account" ? "other" : "self" };
            else if (path == "/lol-gameflow/v1/gameflow-phase") { BeforePhaseRead?.Invoke(); response = Phase; }
            else if (path == "/lol-lobby/v2/party/eog-status")
            {
                if (Mode == "missing-party") return new(HttpStatusCode.NotFound);
                response = new { eogPlayers = new[] { "friend", "enemy" }, readyPlayers = Array.Empty<string>(), leftPlayers = Array.Empty<string>() };
            }
            else if (path == "/lol-honor-v2/v1/ballot")
            {
                if (Mode == "missing-ballot") return new(HttpStatusCode.NotFound);
                response = new
                {
                    gameId = Mode == "wrong-ballot" ? 999 : GameId,
                    eligibleAllies = Mode == "no-allies" ? [] : new[] { "ally1", "friend", "ally2", "self", "bot" }
                        .Select(x => new { puuid = x, botPlayer = x == "bot" }).ToArray(),
                    eligibleOpponents = new[] { new { puuid = "enemy", botPlayer = false } },
                    honoredPlayers = Honored.Select(x => new { recipientPuuid = x, honorType = "HEART" }).ToArray(),
                    votePool = new { votes = Mode == "zero-votes" ? 0 : Votes }
                };
            }
            else throw new InvalidOperationException("意外读取：" + path);
            var json = JsonSerializer.Serialize(response);
            if (Mode == "legacy") json = json.Replace("eligibleAllies", "eligiblePlayers");
            if (Mode == "missing-pool") json = json.Replace("votePool", "oldPool");
            if (Mode == "missing-bot") json = json.Replace("botPlayer", "unknownBot");
            return new(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }
}

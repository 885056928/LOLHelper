using System.Net;
using System.Net.Http;
using LCU_API;
using Main.ViewModels;

namespace Main.Diagnostics;

internal static class AutoMatchmakingTests
{
    public static async Task RunAsync()
    {
        var model = new MainViewModel();
        SelfTests.Equal(model.AutoStartEnabled, false, "自动开始默认关闭");
        var clock = new TestClock();
        var state = new AutoMatchmakingState(clock);
        using var handler = new LobbyHandler();
        using var api = CreateApi(handler, state);
        var enabled = true;
        Task<string> Poll() => api.CheckAndStartNextAsync(() => enabled, handler.Phase, "self");
        await Poll();
        clock.Advance(9);
        await Poll();
        SelfTests.Equal(handler.SearchPosts, 0, "房间未满十秒不能匹配");
        handler.CanStart = false;
        clock.Advance(1);
        SelfTests.Equal((await Poll()).Contains("就绪"), true, "队友未就绪时说明等待原因");
        SelfTests.Equal(handler.SearchPosts, 0, "未就绪不能强制匹配");
        handler.CanStart = true;
        await Poll();
        await Poll();
        SelfTests.Equal(handler.SearchPosts, 1, "满十秒并就绪只开始一次");

        handler.Phase = "InProgress";
        await Poll();
        handler.Phase = "WaitingForStats";
        await Poll();
        SelfTests.Equal(handler.ReturnPosts, 0, "等待结算期间不提前返回");
        handler.Phase = "EndOfGame";
        await Poll();
        await Poll();
        SelfTests.Equal(handler.ReturnPosts, 1, "结算结束只返回房间一次");
        handler.Phase = "Lobby";
        await Poll();
        clock.Advance(10);
        enabled = false;
        await Poll();
        enabled = true;
        await Poll();
        SelfTests.Equal(handler.SearchPosts, 1, "关闭再开启重新等待十秒");
        clock.Advance(10);
        handler.IsLeader = false;
        SelfTests.Equal((await Poll()).Contains("房主"), true, "非房主等待房主开局");
        handler.IsLeader = true;
        handler.Custom = true;
        await Poll();
        SelfTests.Equal(handler.SearchPosts, 1, "不自动开始自定义对局");
        handler.Custom = false;
        handler.LocalPuuid = "other";
        await Poll();
        SelfTests.Equal(handler.SearchPosts, 1, "账号不匹配不能发送请求");
        handler.LocalPuuid = "self";
        handler.SearchState = "Searching";
        await Poll();
        SelfTests.Equal(handler.SearchPosts, 1, "已经匹配不能再次匹配");
        handler.SearchState = "Invalid";
        handler.BeforePhaseRead = () => enabled = false;
        await Poll();
        SelfTests.Equal(handler.SearchPosts, 1, "读取期间关闭开关不得匹配");
        handler.BeforePhaseRead = null;

        await RejectsLatePhaseChangeAsync();
        await KeepsUncertainRequestAcrossReconnectAsync();
        await RechecksRejectedRequestAsync();
        await RestartsCountdownForDifferentRoomAsync();
        await DoesNotReuseCancelledCountdownAsync();
        await RejectsUnavailableOrIncompleteConditionsAsync();
        await KeepsUncertainRequestAcrossContextChangesAsync();
    }

    private static async Task RejectsLatePhaseChangeAsync()
    {
        var clock = new TestClock();
        using var handler = new LobbyHandler();
        using var api = CreateApi(handler, new AutoMatchmakingState(clock));
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        clock.Advance(10);
        handler.BeforePhaseRead = () => handler.Phase = "ChampSelect";
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        SelfTests.Equal(handler.SearchPosts, 0, "阶段复核发现已选人不能匹配");
    }

    private static async Task KeepsUncertainRequestAcrossReconnectAsync()
    {
        foreach (var phase in new[] { "Lobby", "EndOfGame" })
        {
            var clock = new TestClock();
            var state = new AutoMatchmakingState(clock);
            using (var handler = new LobbyHandler { Phase = phase, ThrowOnPost = true })
            using (var api = CreateApi(handler, state))
            {
                if (phase == "Lobby")
                {
                    await api.CheckAndStartNextAsync(() => true, phase, "self");
                    clock.Advance(10);
                }
                try { await api.CheckAndStartNextAsync(() => true, phase, "self"); }
                catch (HttpRequestException) { }
                SelfTests.Equal(handler.SearchPosts + handler.ReturnPosts, 1, "未知响应前记录已尝试");
            }
            using var nextHandler = new LobbyHandler { Phase = phase };
            using var reconnected = CreateApi(nextHandler, state);
            state.CancelCountdown();
            await reconnected.CheckAndStartNextAsync(() => true, phase, "self");
            clock.Advance(20);
            await reconnected.CheckAndStartNextAsync(() => true, phase, "self");
            SelfTests.Equal(nextHandler.SearchPosts + nextHandler.ReturnPosts, 0, "重连保留不确定写入，不能盲目重发");
        }
    }

    private static async Task RechecksRejectedRequestAsync()
    {
        var clock = new TestClock();
        using var handler = new LobbyHandler { PostStatus = HttpStatusCode.BadRequest };
        using var api = CreateApi(handler, new AutoMatchmakingState(clock));
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        clock.Advance(10);
        try { await api.CheckAndStartNextAsync(() => true, "Lobby", "self"); }
        catch (LcuApiException) { }
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        SelfTests.Equal(handler.SearchPosts, 1, "服务器拒绝后不能每轮重复提交");
        handler.CanStart = false;
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        handler.CanStart = true;
        handler.PostStatus = HttpStatusCode.OK;
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        SelfTests.Equal(handler.SearchPosts, 2, "明确拒绝后需观察就绪恢复才重试");
    }

    private static async Task RestartsCountdownForDifferentRoomAsync()
    {
        var clock = new TestClock();
        using var handler = new LobbyHandler();
        using var api = CreateApi(handler, new AutoMatchmakingState(clock));
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        clock.Advance(9);
        handler.PartyId = "new-room";
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        clock.Advance(1);
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        SelfTests.Equal(handler.SearchPosts, 0, "房间改变重新计时");
        clock.Advance(9);
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        SelfTests.Equal(handler.SearchPosts, 1, "新房间满十秒后可匹配");
    }

    private static async Task DoesNotReuseCancelledCountdownAsync()
    {
        var clock = new TestClock();
        var state = new AutoMatchmakingState(clock);
        using var handler = new LobbyHandler();
        using var api = CreateApi(handler, state);
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        clock.Advance(10);
        handler.BeforePhaseRead = state.CancelCountdown;
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        SelfTests.Equal(handler.SearchPosts, 0, "读取中先关闭再开启不能沿用取消的倒计时");
        handler.BeforePhaseRead = null;
        await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
        clock.Advance(10);
        using var cancelled = new CancellationTokenSource();
        handler.BeforePhaseRead = cancelled.Cancel;
        try { await api.CheckAndStartNextAsync(() => true, "Lobby", "self", cancelled.Token); }
        catch (OperationCanceledException) { }
        SelfTests.Equal(handler.SearchPosts, 0, "发送前生命周期取消不能匹配");
    }

    private static async Task RejectsUnavailableOrIncompleteConditionsAsync()
    {
        foreach (var mode in new[] { "missing-lobby", "missing-permission", "missing-custom", "penalty", "errors", "service-error", "missing-search" })
        {
            var clock = new TestClock();
            using var handler = new LobbyHandler { Mode = mode };
            using var api = CreateApi(handler, new AutoMatchmakingState(clock));
            await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
            clock.Advance(10);
            await api.CheckAndStartNextAsync(() => true, "Lobby", "self");
            SelfTests.Equal(handler.SearchPosts, 0, $"{mode} 条件不明确或受限制不能匹配");
        }
        var model = new MainViewModel();
        var window = new MainWindow(model, demo: true);
        var toggle = (System.Windows.Controls.CheckBox)window.FindName("AutoStartCheckBox");
        await System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(() => window.UpdateLayout(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        SelfTests.Equal(toggle.IsChecked, false, "自动开始开关绑定默认关闭");
        toggle.IsChecked = true;
        SelfTests.Equal(model.AutoStartEnabled, true, "界面开关双向绑定 ViewModel");
        toggle.IsChecked = false;
        SelfTests.Equal(model.AutoStartEnabled, false, "界面可随时关闭自动开始");
    }

    private static async Task KeepsUncertainRequestAcrossContextChangesAsync()
    {
        foreach (var phase in new[] { "Lobby", "EndOfGame" })
        {
            var clock = new TestClock();
            using var handler = new LobbyHandler { Phase = phase, ThrowOnPost = true };
            using var api = CreateApi(handler, new AutoMatchmakingState(clock));
            if (phase == "Lobby")
            {
                await api.CheckAndStartNextAsync(() => true, phase, "self");
                clock.Advance(10);
            }
            try { await api.CheckAndStartNextAsync(() => true, phase, "self"); }
            catch (HttpRequestException) { }
            handler.ThrowOnPost = false;
            handler.Phase = "None";
            await api.CheckAndStartNextAsync(() => true, handler.Phase, "self");
            handler.Phase = phase;
            handler.QueueId = 450;
            await api.CheckAndStartNextAsync(() => true, phase, "self");
            clock.Advance(10);
            await api.CheckAndStartNextAsync(() => true, phase, "self");
            SelfTests.Equal(handler.SearchPosts + handler.ReturnPosts, 1, "临时None与切换队列不能解除未知写入");
        }
    }

    private static LcuClient CreateApi(HttpMessageHandler handler, AutoMatchmakingState state)
        => new(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") }, autoMatchmaking: state);

    private sealed class TestClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(int seconds) => _timestamp += TimeSpan.FromSeconds(seconds).Ticks;
    }

    private sealed class LobbyHandler : HttpMessageHandler
    {
        public string Phase { get; set; } = "Lobby";
        public string PartyId { get; set; } = "room";
        public string LocalPuuid { get; set; } = "self";
        public string SearchState { get; set; } = "Invalid";
        public int QueueId { get; set; } = 420;
        public bool CanStart { get; set; } = true;
        public bool IsLeader { get; set; } = true;
        public bool Custom { get; set; }
        public bool ThrowOnPost { get; set; }
        public string Mode { get; set; } = "";
        public HttpStatusCode PostStatus { get; set; } = HttpStatusCode.OK;
        public Action? BeforePhaseRead { get; set; }
        public int SearchPosts { get; private set; }
        public int ReturnPosts { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var path = request.RequestUri!.AbsolutePath;
            if (Mode == "missing-lobby" && path == "/lol-lobby/v2/lobby" ||
                Mode == "missing-search" && path == "/lol-lobby/v2/lobby/matchmaking/search-state")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (request.Method == HttpMethod.Post)
            {
                if (path == "/lol-lobby/v2/play-again") ReturnPosts++;
                else if (path == "/lol-lobby/v2/lobby/matchmaking/search") SearchPosts++;
                else throw new InvalidOperationException("意外写入：" + path);
                if (ThrowOnPost) throw new HttpRequestException("模拟响应丢失");
                return Task.FromResult(new HttpResponseMessage(PostStatus));
            }
            string body;
            if (path == "/lol-gameflow/v1/gameflow-phase")
            {
                BeforePhaseRead?.Invoke();
                body = System.Text.Json.JsonSerializer.Serialize(Phase);
            }
            else if (path == "/lol-lobby/v2/lobby")
                body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    partyId = PartyId, canStartActivity = CanStart,
                    localMember = new { puuid = LocalPuuid, isLeader = IsLeader, allowedStartActivity = true },
                    gameConfig = new { isCustom = Custom, queueId = QueueId }
                });
            else if (path == "/lol-lobby/v2/lobby/matchmaking/search-state")
                body = System.Text.Json.JsonSerializer.Serialize(new { searchState = SearchState, errors = Array.Empty<object>(), lowPriorityData = new { penaltyTimeRemaining = 0 } });
            else if (path == "/lol-summoner/v1/current-summoner") body = "{\"puuid\":\"self\"}";
            else throw new InvalidOperationException("意外读取：" + path);
            if (Mode == "missing-permission") body = body.Replace("\"allowedStartActivity\":true", "\"unused\":true");
            if (Mode == "missing-custom") body = body.Replace("\"isCustom\":false", "\"unused\":false");
            if (Mode == "penalty") body = body.Replace("\"penaltyTimeRemaining\":0", "\"penaltyTimeRemaining\":30");
            if (Mode == "errors") body = body.Replace("\"errors\":[]", "\"errors\":[{}]");
            if (Mode == "service-error") body = body.Replace("\"Invalid\"", "\"ServiceError\"");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}

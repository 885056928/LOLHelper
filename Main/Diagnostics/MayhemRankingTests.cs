using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;

namespace Main.Diagnostics;

internal static class MayhemRankingTests
{
    public static async Task RunAsync()
    {
        var model = new MainViewModel();
        var connection = new LcuConnection(100, 12345, "test") { ClientWindowProcessId = 200 };
        SelfTests.Equal(connection.ProcessId, 100, "保留LCU服务PID");
        SelfTests.Equal(connection.ClientWindowProcessId, 200, "客户端窗口PID与服务PID分离");
        SelfTests.Equal(model.IsMayhemRankingAvailable, false, "非选人阶段不显示排行");
        model.ApplyMayhemSelection(true);
        SelfTests.Equal(model.IsMayhemRankingAvailable, false, "未知阶段不接受过期的选人状态");
        model.ApplyGamePhase("ChampSelect");
        model.ApplyMayhemSelection(true);
        SelfTests.Equal(model.IsMayhemRankingAvailable, true, "海克斯选人尚未选择英雄时显示排行");
        model.ApplyMayhemSelection(false);
        SelfTests.Equal(model.IsMayhemRankingAvailable, false, "非海克斯模式关闭排行");
        foreach (var phase in new[] { "GameStart", "InProgress", "EndOfGame", "Lobby", "None" })
        {
            model.ApplyGamePhase("ChampSelect");
            model.ApplyMayhemSelection(true);
            model.ApplyGamePhase(phase);
            SelfTests.Equal(model.IsMayhemRankingAvailable, false, phase + "必须关闭排行");
        }

        using var local = new SelectionHandler();
        using var source = new RankingHandler();
        using var api = new LcuClient(new HttpClient(local) { BaseAddress = new Uri("https://127.0.0.1:12345") }, resourceClient: new HttpClient(source));
        var profile = new PlayerProfile(1, "self", "测试", 1, 1);
        SelfTests.Equal(await api.GetCurrentQueueIdAsync(), 2400, "游戏内评级模式读取真实队列ID");
        await api.GetRosterAsync("InProgress", profile, default);
        SelfTests.Equal(api.CurrentMayhemChampionId, 99, "本人英雄缺失时仅使用本局选人记录");
        local.Champion = 103;
        await api.GetRosterAsync("Reconnect", profile, default);
        SelfTests.Equal(api.CurrentMayhemChampionId, 103, "重连使用当前队伍中的本人英雄");
        await api.GetRosterAsync("ChampSelect", profile, default);
        SelfTests.Equal(api.CurrentMayhemChampionId, 0, "选人阶段清除上局英雄");
        local.Champion = 0;
        SelfTests.Equal((await api.GetMayhemSelectionAsync(profile)).IsAwaitingChampion, true, "通过本人cellId判断未选英雄，不取队伍第一位");
        local.Champion = 103;
        var selected = await api.GetMayhemSelectionAsync(profile);
        SelfTests.Equal(selected.IsMayhemSelection, true, "选择英雄后海克斯排行仍可显示");
        SelfTests.Equal(selected.ChampionId, 103, "当前英雄取自本人cellId");
        SelfTests.Equal((await api.GetMayhemSelectionAsync(profile)).IsAwaitingChampion, false, "客户端分配了英雄后不再处于未选状态");
        local.Champion = 0;
        local.Queue = 450;
        SelfTests.Equal(await api.GetCurrentQueueIdAsync(), 450, "普通大乱斗不能作为游戏内海克斯评级资格");
        SelfTests.Equal((await api.GetMayhemSelectionAsync(profile)).IsAwaitingChampion, false, "普通大乱斗不能显示海克斯榜");
        local.Queue = 2400;
        local.HideCell = true;
        SelfTests.Equal((await api.GetMayhemSelectionAsync(profile)).IsAwaitingChampion, false, "本人位置缺失不能猜测选人状态");
        local.HideCell = false;
        local.FailQueue = true;
        var unknownQueue = await api.GetMayhemSelectionAsync(profile);
        SelfTests.Equal(unknownQueue.IsAwaitingChampion, false, "模式查询失败不展示不确定榜单");
        SelfTests.Equal(unknownQueue.Roster.Count, 2, "排行模式查询失败仍保留队友分析名单");
        local.FailQueue = false;

        var controlled = new MainViewModel();
        controlled.ApplyGamePhase("ChampSelect");
        typeof(MainViewModel).GetField("_api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(controlled, api);
        var observe = typeof(MainViewModel).GetMethod("ObserveMayhemRankingsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        local.HoldVersion = true;
        await ((Task)observe.Invoke(controlled, [api, true, 0, CancellationToken.None])!).WaitAsync(TimeSpan.FromSeconds(5));
        await local.VersionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var ownedTask = (Task)typeof(MainViewModel).GetField("_rankingTask", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(controlled)!;
        SelfTests.Equal(ownedTask.IsCompleted, false, "慢速排行榜读取不阻塞阶段监控");
        await (Task)observe.Invoke(controlled, [api, true, 0, CancellationToken.None])!;
        SelfTests.Equal(local.VersionCount, 1, "同一轮选人轮询不重复启动排行榜请求");
        await ((Task)observe.Invoke(controlled, [api, true, 103, CancellationToken.None])!).WaitAsync(TimeSpan.FromSeconds(5));
        SelfTests.Equal(controlled.IsMayhemRankingAvailable, true, "选择英雄后保持原排行窗口可用");
        SelfTests.Equal(controlled.MayhemRankings.SelectedChampionId, 103, "选人变化同步到排行榜");
        SelfTests.Equal(local.VersionCount, 2, "更换英雄取消并接续受控数据读取");
        await ((Task)observe.Invoke(controlled, [api, false, 0, CancellationToken.None])!).WaitAsync(TimeSpan.FromSeconds(5));
        await local.VersionCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        SelfTests.Equal(ownedTask.IsCompleted, true, "离开海克斯选人后等待旧排行任务取消结束");
        SelfTests.Equal(controlled.IsMayhemRankingAvailable, false, "取消后窗口不可用");
        SelfTests.Equal(controlled.MayhemRankings.Rows.Count, 0, "取消后的旧响应不留在排行榜中");
        local.HoldVersion = false;

        var parsed = AramMayhemRankings.ParseHtml(Fixture());
        SelfTests.Equal(parsed.Patch, "16.21", "榜单版本来自排行榜英雄图片版本");
        SelfTests.Equal(parsed.Champions[0].Rank, 1, "英雄依rank排序而不是原数组位置");
        SelfTests.Equal(parsed.Augments[0].AugmentId, 3176, "强化先按梯队再按登场率，不按performance排序");
        SelfTests.Equal(parsed.Augments[2].Name, "", "缺名称保留真实ID，不编造名称");
        var invalidRejected = false;
        try
        {
            AramMayhemRankings.ParseHtml("<html><script>throw new Error('不能执行');</script></html>");
        }
        catch (JsonException)
        {
            invalidRejected = true;
        }
        SelfTests.Equal(invalidRejected, true, "网页结构改变必须报错，不能返回伪造空榜");

        var directory = Path.Combine(Path.GetTempPath(), "LOLHelper-Mayhem-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = await api.GetMayhemRankingsAsync("16.21.123+branch", directory);
            SelfTests.Equal(first.IsStale, false, "首次成功取得完整排行");
            var count = source.Count;
            await api.GetMayhemRankingsAsync("16.21.456", directory);
            SelfTests.Equal(source.Count, count, "同一天同补丁再次进入选人不重复联网");
            await api.GetMayhemRankingsAsync("16.22.1", directory);
            SelfTests.Equal(source.Count, count + 1, "游戏补丁变动后重新检测");
            source.Fail = true;
            var old = await api.GetMayhemRankingsAsync("16.22.1", directory, force: true);
            SelfTests.Equal(old.IsStale, true, "网络失败使用缓存并标记过期");
            SelfTests.Equal(old.Rankings.Patch, "16.21", "源站滞后不能冒充当前游戏版本");
            var cachePath = Path.Combine(directory, "aram-mayhem.json");
            var before = await File.ReadAllTextAsync(cachePath);
            using var cancelled = new CancellationTokenSource();
            source.Fail = false;
            source.BeforeResponse = cancelled.Cancel;
            var cancellationObserved = false;
            try
            {
                await api.GetMayhemRankingsAsync("16.22.1", directory, force: true, token: cancelled.Token);
            }
            catch (OperationCanceledException)
            {
                cancellationObserved = true;
            }
            SelfTests.Equal(cancellationObserved, true, "离开选人取消请求不能转成缓存成功");
            SelfTests.Equal(await File.ReadAllTextAsync(cachePath), before, "取消不得覆盖成功缓存");
            source.BeforeResponse = null;
            var legacy = System.Text.Json.Nodes.JsonNode.Parse(before)!;
            legacy["Rankings"]!["Champions"]![0]!["Key"] = "";
            await File.WriteAllTextAsync(cachePath, legacy.ToJsonString());
            count = source.Count;
            var upgraded = await api.GetMayhemRankingsAsync("16.22.1", directory);
            SelfTests.Equal(source.Count, count + 1, "旧缓存缺少英雄页面标识时升级目录");
            SelfTests.Equal(upgraded.Rankings.Champions[0].Key, "hero1", "升级后补齐英雄页面标识");
            var expired = JsonSerializer.Deserialize<JsonElement>(before);
            var expiredJson = before.Replace(expired.GetProperty("CheckedAt").GetString()!, DateTimeOffset.UtcNow.AddDays(-2).ToString("O"));
            await File.WriteAllTextAsync(cachePath, expiredJson);
            count = source.Count;
            await api.GetMayhemRankingsAsync("16.22.1", directory);
            SelfTests.Equal(source.Count, count + 1, "经过24小时重新联网检查");
            await File.WriteAllTextAsync(cachePath, "invalid");
            SelfTests.Equal((await api.GetMayhemRankingsAsync("16.22.1", directory)).IsStale, false, "损坏缓存重新获取，不终止客户端连接");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }

        var viewModel = new MayhemRankingsViewModel();
        viewModel.BeginLoading();
        SelfTests.Equal(viewModel.CanRetry, false, "读取中不允许重复点击");
        viewModel.Apply(new(parsed, DateTimeOffset.UtcNow, false, "测试资料"), "16.22.1");
        SelfTests.Equal(viewModel.Status.Contains("版本不同"), true, "界面明确区分游戏版本与榜单版本");
        SelfTests.Equal(viewModel.Rows.Count, 10, "排行每页十项");
        viewModel.NextPageCommand.Execute(null);
        SelfTests.Equal(viewModel.Rows.Count, 2, "末页只显示实际条目");
        SelfTests.Equal(viewModel.CanNextPage, false, "末页禁用下一页");
        viewModel.ShowAugmentsCommand.Execute(null);
        SelfTests.Equal(viewModel.Rows.Count, 3, "切换强化榜重置分页");
        SelfTests.Equal(viewModel.Rows[2].Name.Contains("99999"), true, "缺名称符文保留可识别ID");
        viewModel.SearchTerm = "不存在";
        SelfTests.Equal(viewModel.Rows.Count, 0, "搜索无结果不保留上一列表");
        viewModel.ClearSearchCommand.Execute(null);
        SelfTests.Equal(viewModel.Rows.Count, 3, "清除搜索恢复列表");
        viewModel.Fail("离线");
        SelfTests.Equal(viewModel.Status.Contains("失败"), true, "失败有文字说明且可重试");
        viewModel.ShowChampionsCommand.Execute(null);
        var window = new Views.MayhemRankingsWindow(viewModel);
        foreach (var size in new[] { new Size(420, 720), new Size(360, 480) })
        {
            window.Width = size.Width;
            window.Height = size.Height;
            window.Show();
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var list = (ListBox)window.FindName("RankingList");
            SelfTests.Equal(list.ActualWidth > 280, true, "窄窗口仍保留图标名称和梯队空间");
            SelfTests.Equal(list.TranslatePoint(new Point(list.ActualWidth, list.ActualHeight), window).X <= window.ActualWidth, true, "排行不横向越界");
            SelfTests.Equal(window.ShowActivated, false, "自动显示窗口不抢选人焦点");
            if (size.Height == 720)
            {
                var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                Directory.CreateDirectory("reports");
                using var output = File.Create("reports/mayhem-ranking-window.png");
                encoder.Save(output);
            }
        }
        window.Close();
        var anchor = new Window { Title = "窗口定位自检", Width = 900, Height = 600, Left = 500, Top = 40, WindowStartupLocation = WindowStartupLocation.Manual };
        var follower = new Views.MayhemRankingsWindow(viewModel);
        anchor.Show();
        follower.Show();
        await anchor.Dispatcher.InvokeAsync(anchor.UpdateLayout, DispatcherPriority.ApplicationIdle);
        var anchorHandle = new System.Windows.Interop.WindowInteropHelper(anchor).Handle;
        SelfTests.Equal(Views.ClientSidePlacement.FollowHandle(follower, anchorHandle), true, "真实窗口句柄可作为左侧定位锚点");
        var originalLeft = anchor.Left;
        anchor.WindowState = WindowState.Minimized;
        SelfTests.Equal(Views.ClientSidePlacement.FollowHandle(follower, anchorHandle), false, "客户端最小化时不展示排行榜");
        anchor.WindowState = WindowState.Normal;
        SelfTests.Equal(Views.ClientSidePlacement.FollowHandle(follower, anchorHandle), true, "客户端恢复后可重新定位");
        SelfTests.Equal(anchor.Left, originalLeft, "定位不移动客户端");
        follower.Close();
        anchor.Close();

        // 以演示主窗口驱动真实的子窗口开关，避免测试直接绕过 MainWindow 的手动关闭逻辑。
        var hostModel = new MainViewModel();
        hostModel.ApplyGamePhase("ChampSelect");
        var host = new MainWindow(hostModel, demo: true);
        host.Show();
        await host.Dispatcher.InvokeAsync(host.UpdateLayout, DispatcherPriority.ApplicationIdle);
        var childField = typeof(MainWindow).GetField("_mayhemRankingsWindow", BindingFlags.Instance | BindingFlags.NonPublic)!;
        hostModel.ApplyMayhemSelection(true);
        var child = (Views.MayhemRankingsWindow?)childField.GetValue(host);
        SelfTests.Equal(child is not null, true, "进入海克斯未选英雄状态建立独立排行窗口");
        child!.Close();
        typeof(MainWindow).GetMethod("UpdateMayhemRankingsWindow", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(host, null);
        SelfTests.Equal(childField.GetValue(host) is null, true, "主动关闭本轮不反复弹出");
        hostModel.ApplyMayhemSelection(false);
        hostModel.ApplyMayhemSelection(true);
        SelfTests.Equal(childField.GetValue(host) is not null, true, "下一轮未选状态允许重新展示");
        hostModel.ApplyGamePhase("Lobby");
        SelfTests.Equal(childField.GetValue(host) is null, true, "退出选人关闭真实子窗口");
        host.Hide();
        var side = Views.ClientSidePlacement.Calculate(new Rect(500, 20, 1280, 720), new Rect(0, 0, 1920, 1040), 420, 480);
        SelfTests.Equal(side.Right < 500, true, "空间足够时放在客户端左侧");
        var edge = Views.ClientSidePlacement.Calculate(new Rect(-1920, 0, 1280, 720), new Rect(-1920, 0, 1920, 1040), 420, 480);
        SelfTests.Equal(edge.Left, -1920d, "负坐标副屏左缘不足时保持在可见工作区");
    }

    private static string Fixture()
    {
        var heroes = Enumerable.Range(1, 12).Reverse().Select(i => new { rank = i, champion_id = i, name = "测试英雄" + i, tier = 1, key = "hero" + i,
            image_url = "https://opgg-static.akamaized.net/meta/images/lol/16.21.1/champion/Annie.png" });
        var data = JsonSerializer.Serialize(new { champions = heroes });
        var augments = """{"data":[{"id":3086,"name":"小蜜蜂!!!","tier":0,"performance":99,"popular":8},{"id":3176,"name":"强化!","tier":0,"performance":85,"popular":12},{"id":99999,"tier":5,"performance":140,"popular":0.01}]}""";
        var stream = "30:" + JsonSerializer.Serialize(new object[] { "element", new { payload = data } }) + "\n36:" + augments + "\n";
        // 分段可能出现在JSON中间，解析器必须先拼接RSC文本再解析记录。
        var split = stream.Length / 2;
        return "<html><script>self.__next_f.push(" + JsonSerializer.Serialize(new object[] { 1, stream[..split] }) + ")</script>" +
            "<script>self.__next_f.push(" + JsonSerializer.Serialize(new object[] { 1, stream[split..] }) + ")</script></html>";
    }

    private sealed class RankingHandler : HttpMessageHandler
    {
        public int Count { get; private set; }
        public bool Fail { get; set; }
        public Action? BeforeResponse { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            SelfTests.Equal(request.Method, HttpMethod.Get, "排名读取不发送游戏操作");
            SelfTests.Equal(request.Headers.Authorization is null, true, "公网排名请求不得携带LCU令牌");
            SelfTests.Equal(request.RequestUri!.ToString(), AramMayhemRankings.SourceUrl, "排名来源为指定模式页");
            BeforeResponse?.Invoke();
            return Task.FromResult(new HttpResponseMessage(Fail ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) { Content = new StringContent(Fixture()) });
        }
    }

    private sealed class SelectionHandler : HttpMessageHandler
    {
        public int Champion { get; set; }
        public int Queue { get; set; } = 2400;
        public bool HideCell { get; set; }
        public bool FailQueue { get; set; }
        public bool HoldVersion { get; set; }
        public int VersionCount { get; private set; }
        public TaskCompletionSource VersionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource VersionCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SelfTests.Equal(request.Method, HttpMethod.Get, "选人模式检测只读");
            if (request.RequestUri!.AbsolutePath == "/lol-patch/v1/game-version")
            {
                VersionCount++;
                if (HoldVersion)
                {
                    VersionStarted.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    }
                    finally
                    {
                        VersionCancelled.TrySetResult();
                    }
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("\"16.21.1\"") };
            }
            var session = request.RequestUri!.AbsolutePath == "/lol-champ-select/v1/session";
            var body = session ? JsonSerializer.Serialize(new { localPlayerCellId = HideCell ? (int?)null : 2,
                myTeam = new[] { new { cellId = 0, championId = 7 }, new { cellId = 2, championId = Champion } } }) :
                JsonSerializer.Serialize(new
                {
                    gameData = new
                    {
                        gameId = 10,
                        queue = new { id = Queue },
                        teamOne = new[] { new { puuid = "other", championId = 1 }, new { puuid = "self", championId = Champion } },
                        playerChampionSelections = new[] { new { puuid = "self", championId = 99 } }
                    }
                });
            return new HttpResponseMessage(!session && FailQueue ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }
}

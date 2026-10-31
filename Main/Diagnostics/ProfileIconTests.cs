using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;

namespace Main.Diagnostics;

internal static class ProfileIconTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    public static async Task RunAsync()
    {
        await LoadsProfileIconWithoutHistoryAsync(4815, "/lol-game-data/assets/v1/profile-icons/4815.jpg");
        await LoadsProfileIconWithoutHistoryAsync(0, "/lol-game-data/assets/v1/profile-icons/0.jpg");
        await DisplaysBoundAvatarAndPlaceholderAsync();
        await KeepsIconWhenIdentityIsUnchangedAsync();
        await ClearsIconWhenIdentityChangesAsync();
        await HandlesMissingAndInvalidImagesAsync();
        await ExposesTypedApiFailureAsync();
        await DoesNotCommitCancelledResponseAsync(HttpStatusCode.OK);
        await DoesNotCommitCancelledResponseAsync(HttpStatusCode.Unauthorized);
        await RestartsAvatarAfterRosterChangeAsync();
        foreach (var changeAccount in new[] { false, true })
        {
            await DoesNotCommitSupersededResponseAsync(changeAccount, HttpStatusCode.OK);
            await DoesNotCommitSupersededResponseAsync(changeAccount, HttpStatusCode.Unauthorized);
        }
    }

    private static async Task LoadsProfileIconWithoutHistoryAsync(int iconId, string expectedPath)
    {
        using var handler = new ProfileIconHandler((_, _) => Task.FromResult(ImageResponse(HttpStatusCode.OK, CreatePng(11, 22, 33))));
        using var api = CreateApi(handler);
        var model = new MainViewModel();
        var profile = new PlayerProfile(8, "self", "本人#CN1", 128, iconId);
        SelfTests.Equal(model.ApplyProfile(profile), true, "首次个人资料触发头像读取");
        await model.LoadProfileIconAsync(api, profile, CancellationToken.None);

        SelfTests.Equal(model.PersonalCount, 0, "没有战绩也能读取召唤师头像");
        AssertPixel(model, 11, 22, 33, "头像按个人资料 ID 解码");
        var icon = model.ProfileIcon;
        // 战绩英雄变化不能改变个人身份图片，也不能要求先有一场战绩。
        model.PersonalMatches.Add(new MatchRecord(17, DateTimeOffset.UnixEpoch, 103, "阿狸", 420, "单双排", true, 7, 2, 11, 170, 1800));
        SelfTests.Equal(ReferenceEquals(model.ProfileIcon, icon), true, "最近使用英雄不替换召唤师头像");
        model.PersonalMatches.Clear();
        SelfTests.Equal(ReferenceEquals(model.ProfileIcon, icon), true, "清空战绩不清除召唤师头像");
        handler.AssertRequests(expectedPath);
    }

    private static async Task KeepsIconWhenIdentityIsUnchangedAsync()
    {
        using var handler = new ProfileIconHandler((_, _) => Task.FromResult(ImageResponse(HttpStatusCode.OK, CreatePng(11, 22, 33))));
        using var api = CreateApi(handler);
        var model = new MainViewModel();
        var profile = new PlayerProfile(8, "self", "旧名字#CN1", 127, 4815);
        model.ApplyProfile(profile);
        await model.LoadProfileIconAsync(api, profile, CancellationToken.None);
        var icon = model.ProfileIcon;

        SelfTests.Equal(model.ApplyProfile(profile with { Name = "新名字#CN1", Level = 128 }), false, "相同账号与头像不请求重复加载");
        SelfTests.Equal(ReferenceEquals(model.ProfileIcon, icon), true, "正常资料轮询保留已加载头像");
        SelfTests.Equal(model.ProfileName, "新名字#CN1", "保留头像时仍更新玩家名");
        SelfTests.Equal(model.ProfileLevel, "等级 128", "保留头像时仍更新等级");
        handler.AssertRequests("/lol-game-data/assets/v1/profile-icons/4815.jpg");
    }

    private static async Task DisplaysBoundAvatarAndPlaceholderAsync()
    {
        using var handler = new ProfileIconHandler((_, _) => Task.FromResult(ImageResponse(HttpStatusCode.OK, CreatePng(11, 22, 33))));
        using var api = CreateApi(handler);
        var model = new MainViewModel();
        var profile = new PlayerProfile(8, "self", "本人#CN1", 128, 4815);
        model.ApplyProfile(profile);
        // 不 Show/Close 主窗口，不启动监控，也不触发整个自检进程的退出流程。
        var window = new MainWindow(model, demo: true);
        var image = window.FindName("ProfileAvatarImage") as Image
            ?? throw new InvalidOperationException("个人概览没有绑定召唤师头像的图片控件。");
        var container = image.Parent as Grid
            ?? throw new InvalidOperationException("个人概览头像没有独立的圆形容器。");
        var placeholder = container.Children.OfType<TextBlock>().Single();
        var clip = container.Clip as EllipseGeometry
            ?? throw new InvalidOperationException("头像容器缺少圆形裁剪。");
        SelfTests.Equal(clip.Center, new Point(30, 30), "圆形头像裁剪保持原中心");
        SelfTests.Equal(clip.RadiusX, 30d, "头像水平裁剪覆盖六十 DIP 区域");
        SelfTests.Equal(clip.RadiusY, 30d, "头像垂直裁剪覆盖六十 DIP 区域");
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
        SelfTests.Equal(image.Source is null, true, "没有图片时绑定为空");
        SelfTests.Equal(placeholder.Visibility, Visibility.Visible, "等待头像时实际界面显示中性占位");

        await model.LoadProfileIconAsync(api, profile, CancellationToken.None);
        BindingOperations.GetBindingExpression(image, Image.SourceProperty)!.UpdateTarget();
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
        SelfTests.Equal(ReferenceEquals(image.Source, model.ProfileIcon), true, "概览图片实际绑定账号头像位图");
        SelfTests.Equal(placeholder.Visibility, Visibility.Collapsed, "头像加载后实际界面隐藏占位");

        model.ApplyProfile(profile with { ProfileIconId = 4816 });
        BindingOperations.GetBindingExpression(image, Image.SourceProperty)!.UpdateTarget();
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
        SelfTests.Equal(image.Source is null, true, "换头像时实际界面撤下旧图片");
        SelfTests.Equal(placeholder.Visibility, Visibility.Visible, "换头像等待期间恢复占位");
        handler.AssertRequests("/lol-game-data/assets/v1/profile-icons/4815.jpg");
    }

    private static async Task ClearsIconWhenIdentityChangesAsync()
    {
        using var handler = new ProfileIconHandler((_, _) => Task.FromResult(ImageResponse(HttpStatusCode.OK, CreatePng(11, 22, 33))));
        using var api = CreateApi(handler);
        var model = new MainViewModel();
        var profile = new PlayerProfile(8, "self", "本人#CN1", 128, 4815);
        model.ApplyProfile(profile);
        await model.LoadProfileIconAsync(api, profile, CancellationToken.None);

        var newIconProfile = profile with { ProfileIconId = 4816 };
        SelfTests.Equal(model.ApplyProfile(newIconProfile), true, "客户端更换头像触发新读取");
        SelfTests.Equal(model.ProfileIcon is null, true, "等待新头像时不展示旧头像");
        await model.LoadProfileIconAsync(api, newIconProfile, CancellationToken.None);
        AssertPixel(model, 11, 22, 33, "新头像能够加载");

        SelfTests.Equal(model.ApplyProfile(newIconProfile with { SummonerId = 9, Puuid = "other", Name = "另一账号#CN2" }), true, "账号切换即使头像 ID 相同也替换身份");
        SelfTests.Equal(model.ProfileIcon is null, true, "账号切换立即清除上一账号图片");
        SelfTests.Equal(model.ProfileName, "另一账号#CN2", "账号切换更新身份名称");
        handler.AssertRequests("/lol-game-data/assets/v1/profile-icons/4815.jpg", "/lol-game-data/assets/v1/profile-icons/4816.jpg");
    }

    private static async Task HandlesMissingAndInvalidImagesAsync()
    {
        foreach (var scenario in new[] { "缺失", "拒绝访问", "损坏" })
        {
            var statusCode = scenario == "缺失" ? HttpStatusCode.NotFound : scenario == "拒绝访问" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK;
            using var handler = new ProfileIconHandler((_, _) => Task.FromResult(ImageResponse(statusCode, [1, 2, 3, 4])));
            using var api = CreateApi(handler);
            var model = new MainViewModel();
            var profile = new PlayerProfile(8, "self", "本人#CN1", 128, 4815);
            model.ApplyProfile(profile);
            var pendingStatus = model.ProfileIconStatus;
            await model.LoadProfileIconAsync(api, profile, CancellationToken.None);

            SelfTests.Equal(model.ProfileIcon is null, true, $"头像{scenario}保留中性占位");
            SelfTests.Equal(string.IsNullOrWhiteSpace(model.ProfileIconStatus), false, $"头像{scenario}有可见状态说明");
            SelfTests.Equal(model.ProfileIconStatus == pendingStatus, false, $"头像{scenario}结束等待状态");
            SelfTests.Equal(model.ProfileName, "本人#CN1", $"头像{scenario}不清除已读取的身份");
            handler.AssertRequests("/lol-game-data/assets/v1/profile-icons/4815.jpg");
        }

        using var missingHandler = new ProfileIconHandler((_, _) => Task.FromResult(ImageResponse(HttpStatusCode.NotFound, [])));
        using var missingApi = CreateApi(missingHandler);
        SelfTests.Equal(await missingApi.GetProfileIconAsync(4815) is null, true, "头像资产 404 返回可降级的缺失结果");
        missingHandler.AssertRequests("/lol-game-data/assets/v1/profile-icons/4815.jpg");
    }

    private static async Task ExposesTypedApiFailureAsync()
    {
        using var handler = new ProfileIconHandler((_, _) => Task.FromResult(ImageResponse(HttpStatusCode.Unauthorized, [])));
        using var api = CreateApi(handler);
        LcuApiException? failure = null;
        try { await api.GetProfileIconAsync(4815); }
        catch (LcuApiException exception) { failure = exception; }
        SelfTests.Equal(failure?.StatusCode, HttpStatusCode.Unauthorized, "头像非成功响应保留 HTTP 失败原因");
        handler.AssertRequests("/lol-game-data/assets/v1/profile-icons/4815.jpg");
    }

    private static async Task DoesNotCommitCancelledResponseAsync(HttpStatusCode statusCode)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ProfileIconHandler(async (_, _) =>
        {
            started.TrySetResult();
            // 故意让底层响应晚于取消到达，验证提交边界而非假请求的取消行为。
            await release.Task;
            return ImageResponse(statusCode, CreatePng(11, 22, 33));
        });
        using var api = CreateApi(handler);
        using var cancellation = new CancellationTokenSource();
        var model = new MainViewModel();
        var profile = new PlayerProfile(8, "self", "本人#CN1", 128, 4815);
        model.ApplyProfile(profile);
        var loading = model.LoadProfileIconAsync(api, profile, cancellation.Token);
        string? pendingStatus = null;
        try
        {
            await started.Task.WaitAsync(TestTimeout);
            pendingStatus = model.ProfileIconStatus;
            await cancellation.CancelAsync();
        }
        finally
        {
            release.TrySetResult();
            try { await loading.WaitAsync(TestTimeout); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // 关闭或切换取消允许向拥有任务的调用方传播，不是头像失败。
            }
        }

        SelfTests.Equal(model.ProfileIcon is null, true, "取消后的成功或失败响应不能提交头像");
        SelfTests.Equal(model.ProfileIconStatus, pendingStatus, "正常取消不改写头像失败提示");
        handler.AssertRequests("/lol-game-data/assets/v1/profile-icons/4815.jpg");
    }

    private static async Task DoesNotCommitSupersededResponseAsync(bool changeAccount, HttpStatusCode oldStatus)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ProfileIconHandler(async (requestNumber, _) =>
        {
            if (requestNumber == 1)
            {
                started.TrySetResult();
                await release.Task;
                return ImageResponse(oldStatus, CreatePng(11, 22, 33));
            }
            return ImageResponse(HttpStatusCode.OK, CreatePng(44, 55, 66));
        });
        using var api = CreateApi(handler);
        var model = new MainViewModel();
        var oldProfile = new PlayerProfile(8, "self", "本人#CN1", 128, 4815);
        model.ApplyProfile(oldProfile);
        var oldLoading = model.LoadProfileIconAsync(api, oldProfile, CancellationToken.None);
        ImageSource? newIcon = null;
        string? newStatus = null;
        try
        {
            await started.Task.WaitAsync(TestTimeout);
            // 同头像 ID 的不同账号与同账号的不同头像都必须淘汰旧响应。
            var newProfile = changeAccount
                ? oldProfile with { SummonerId = 9, Puuid = "other", Name = "另一账号#CN2" }
                : oldProfile with { ProfileIconId = 4816 };
            model.ApplyProfile(newProfile);
            await model.LoadProfileIconAsync(api, newProfile, CancellationToken.None).WaitAsync(TestTimeout);
            AssertPixel(model, 44, 55, 66, "新身份头像先完成并显示");
            newIcon = model.ProfileIcon;
            newStatus = model.ProfileIconStatus;
        }
        finally
        {
            release.TrySetResult();
            await oldLoading.WaitAsync(TestTimeout);
        }

        SelfTests.Equal(ReferenceEquals(model.ProfileIcon, newIcon), true, "旧成功或失败响应不能覆盖新身份头像");
        SelfTests.Equal(model.ProfileIconStatus, newStatus, "旧响应不能改写新身份的头像说明");
        AssertPixel(model, 44, 55, 66, "过期响应完成后仍显示新头像像素");
        handler.AssertRequests("/lol-game-data/assets/v1/profile-icons/4815.jpg", changeAccount
            ? "/lol-game-data/assets/v1/profile-icons/4815.jpg" : "/lol-game-data/assets/v1/profile-icons/4816.jpg");
    }

    private static async Task RestartsAvatarAfterRosterChangeAsync()
    {
        using var handler = new RefreshWorkflowHandler();
        using var api = new LcuClient(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") });
        var model = CreateConnectedModel(api);
        var notice = model.Notice;
        try
        {
            await RefreshControlAsync(model).WaitAsync(TestTimeout);
            await handler.Started.Task.WaitAsync(TestTimeout);
            SelfTests.Equal(ContentTask(model).IsCompleted, false, "首轮真实内容任务仍在等待头像");
            handler.AnonymousCount = 2;
            await RefreshControlAsync(model).WaitAsync(TestTimeout);
            await handler.Cancelled.Task.WaitAsync(TestTimeout);
            await ContentTask(model).WaitAsync(TestTimeout);

            AssertPixel(model, 44, 55, 66, "仅名单变化取消旧读取后仍重新加载头像");
            SelfTests.Equal(handler.AvatarRequestCount, 2, "名单变化后缺失头像重新读取一次");
            SelfTests.Equal(model.Allies.Count, 3, "真实刷新采用变化后的队伍名单");
            SelfTests.Equal(model.PersonalState, "暂无个人战绩。", "名单变化取消首轮后仍完成个人战绩读取");
            SelfTests.Equal(handler.UnexpectedRequest, null, "匿名成员不引发额外身份或战绩请求");
            SelfTests.Equal(handler.ChampionRequestCount, 0, "刷新不请求客户端英雄名称目录");
            SelfTests.Equal(model.Notice, notice, "刷新不以英雄名称错误覆盖顶部提示");
            SelfTests.Equal(model.Allies[0].Champion, "九尾妖狐·阿狸", "移除名称读取后名单仍使用本地完整名称");
        }
        finally { await StopContentAsync(model).WaitAsync(TestTimeout); }
    }

    private static MainViewModel CreateConnectedModel(LcuClient api)
    {
        var model = new MainViewModel();
        // 仅测试注入传输边界，执行原有刷新与受控任务流程，不新增生产注入接口。
        typeof(MainViewModel).GetField("_api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, api);
        model.ApplyProfile(new PlayerProfile(8, "self", "本人#CN1", 128, 4815));
        model.ApplyGamePhase("ChampSelect");
        return model;
    }

    private static Task RefreshControlAsync(MainViewModel model)
        => (Task)typeof(MainViewModel).GetMethod("RefreshControlAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [CancellationToken.None])!;

    private static Task ContentTask(MainViewModel model)
        => (Task)typeof(MainViewModel).GetField("_contentTask", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!;

    private static Task StopContentAsync(MainViewModel model)
        => (Task)typeof(MainViewModel).GetMethod("StopContentAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null)!;

    private static LcuClient CreateApi(ProfileIconHandler handler)
        => new(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") });

    private static HttpResponseMessage ImageResponse(HttpStatusCode statusCode, byte[] bytes)
    {
        var response = new HttpResponseMessage(statusCode) { Content = new ByteArrayContent(bytes) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return response;
    }

    private static byte[] CreatePng(byte blue, byte green, byte red)
    {
        // 内存生成有效小图，不依赖联网、磁盘资源或平台之外的解码包。
        var source = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { blue, green, red, 255 }, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void AssertPixel(MainViewModel model, byte blue, byte green, byte red, string name)
    {
        SelfTests.Equal(model.ProfileIcon is BitmapSource, true, name);
        // 解码完成后再读取像素，同时确认图像不依赖已释放的输入流。
        var source = new FormatConvertedBitmap((BitmapSource)model.ProfileIcon!, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        source.CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), pixel, 4, 0);
        SelfTests.Equal(pixel.SequenceEqual(new byte[] { blue, green, red, 255 }), true, name);
    }

    private sealed class ProfileIconHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        private readonly List<(HttpMethod Method, Uri Uri)> _requests = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requests.Add((request.Method, request.RequestUri!));
            return response(_requests.Count, cancellationToken);
        }

        public void AssertRequests(params string[] expectedPaths)
        {
            // 在生产异常边界之外断言请求，避免其局部失败处理吞掉测试失败。
            SelfTests.Equal(_requests.Count, expectedPaths.Length, "头像仅请求预期次数");
            for (var index = 0; index < expectedPaths.Length; index++)
            {
                SelfTests.Equal(_requests[index].Method, HttpMethod.Get, "头像只使用只读 GET");
                SelfTests.Equal(_requests[index].Uri.AbsoluteUri, "https://127.0.0.1:12345" + expectedPaths[index], "头像请求使用当前本机客户端与真实资料 ID");
            }
        }
    }

    private sealed class RefreshWorkflowHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource<HttpResponseMessage> _heldResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int AnonymousCount { get; set; } = 1;
        public int AvatarRequestCount { get; private set; }
        public int ChampionRequestCount { get; private set; }
        public string? UnexpectedRequest { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method != HttpMethod.Get || request.RequestUri.Scheme != "https" || request.RequestUri.Host != "127.0.0.1")
                return Unexpected(request);
            if (path == "/lol-gameflow/v1/gameflow-phase") return JsonResponse("\"ChampSelect\"");
            if (path == "/lol-gameflow/v1/session") return JsonResponse("{\"gameData\":{\"queue\":{\"id\":420}}}");
            if (path == "/lol-patch/v1/game-version") return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (path == "/lol-summoner/v1/current-summoner")
                return JsonResponse(JsonSerializer.Serialize(new
                {
                    summonerId = 8, puuid = "self", gameName = "本人", tagLine = "CN1", summonerLevel = 128, profileIconId = 4815
                }));
            if (path == "/lol-champ-select/v1/session")
                return JsonResponse(JsonSerializer.Serialize(new
                {
                    myTeam = Enumerable.Range(0, AnonymousCount + 1).Select(index => new
                    {
                        cellId = index, summonerId = index == 0 ? 8 : 0, puuid = index == 0 ? "self" : "",
                        gameName = index == 0 ? "本人" : "", tagLine = index == 0 ? "CN1" : "",
                        nameVisibilityType = index == 0 ? "VISIBLE" : "HIDDEN", championId = index == 0 ? 103 : 0
                    }),
                    theirTeam = Array.Empty<object>()
                }));
            if (path == "/lol-game-data/assets/v1/profile-icons/4815.jpg")
            {
                AvatarRequestCount++;
                if (AvatarRequestCount == 1) return await HoldUntilCancelledAsync(cancellationToken);
                return ImageResponse(HttpStatusCode.OK, CreatePng(44, 55, 66));
            }
            if (path == "/lol-game-data/assets/v1/champions.json")
            {
                // 模拟截图中的 HTTP 400；刷新流程应根本不访问此接口。
                ChampionRequestCount++;
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }
            if (path == "/lol-ranked/v1/current-ranked-stats") return JsonResponse("{\"queueMap\":{}}");
            if (path == "/lol-match-history/v1/products/lol/self/matches")
                return JsonResponse("{\"games\":{\"games\":[]}}");
            return Unexpected(request);
        }

        private async Task<HttpResponseMessage> HoldUntilCancelledAsync(CancellationToken token)
        {
            // 等待真实取消信号，不以固定延时猜测上一轮是否已经被替换。
            Started.TrySetResult();
            try { return await _heldResponse.Task.WaitAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Cancelled.TrySetResult();
                throw;
            }
        }

        private HttpResponseMessage Unexpected(HttpRequestMessage request)
        {
            UnexpectedRequest = request.Method + " " + request.RequestUri!.AbsolutePath;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage JsonResponse(string json)
            => new(HttpStatusCode.OK) { Content = new StringContent(json) };
    }
}

using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;

namespace Main.Diagnostics;

internal static class GameVersionTests
{
    public static async Task RunAsync()
    {
        using var handler = new VersionHandler();
        using var api = new LcuClient(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") });
        var model = new MainViewModel();
        typeof(MainViewModel).GetField("_api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, api);
        SelfTests.Equal(model.GameVersionText, "LOL —", "未连接不伪造版本");
        await model.LoadGameVersionAsync(api, CancellationToken.None);
        SelfTests.Equal(model.GameVersionText, "LOL 16.21", "左上角显示真实补丁版本");
        SelfTests.Equal(model.GameVersionDescription.Contains("8325350+branch"), true, "悬停保留完整构建信息");
        var window = new MainWindow(model, demo: true) { Width = 1000 };
        window.Show();
        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
        var titleBar = (Views.WindowTitleBar)window.Template.FindName("WindowTitleBar", window);
        var label = (TextBlock)titleBar.FindName("GameVersionLabel");
        SelfTests.Equal(label.Text, "LOL 16.21", "版本号绑定到实际界面");
        SelfTests.Equal(label.TransformToAncestor(window).Transform(new System.Windows.Point()).Y < 50, true, "版本位于左上角标题栏");
        SelfTests.Equal(label.ActualWidth + label.Margin.Left + label.Margin.Right + 0.5 >= label.DesiredSize.Width, true, "最小窗口中版本标签完整可见");
        // 不关闭测试宿主窗口，避免窗口关闭回调终止后续 WPF 自检。
        window.Hide();

        handler.Body = "\"16.22\"";
        await model.LoadGameVersionAsync(api, CancellationToken.None);
        SelfTests.Equal(model.GameVersionText, "LOL 16.22", "刷新后更新补丁版本");
        foreach (var body in new[] { "{}", "\"\"", "\"invalid\"" })
        {
            handler.Body = body;
            await model.LoadGameVersionAsync(api, CancellationToken.None);
            SelfTests.Equal(model.GameVersionText, "LOL 版本未知", "非法响应不保留旧版本");
        }
        handler.Status = HttpStatusCode.NotFound;
        await model.LoadGameVersionAsync(api, CancellationToken.None);
        SelfTests.Equal(model.GameVersionDescription.Contains("404"), true, "接口缺失说明原因且不影响连接");
        handler.Status = HttpStatusCode.OK;
        handler.Body = "\"16.23.123\"";
        using var cancelled = new CancellationTokenSource();
        handler.BeforeResponse = () => cancelled.Cancel();
        try
        {
            await model.LoadGameVersionAsync(api, cancelled.Token);
            throw new InvalidOperationException("取消后的版本读取应传播取消。");
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
        {
            SelfTests.Equal(model.GameVersionText, "LOL 版本未知", "取消后的旧响应不能覆盖版本");
        }
        handler.BeforeResponse = null;
        await model.LoadGameVersionAsync(api, CancellationToken.None);
        model.ClearGameVersion();
        SelfTests.Equal(model.GameVersionText, "LOL —", "断连清除旧客户端版本");
        typeof(MainViewModel).GetField("_api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, null);
        await model.LoadGameVersionAsync(api, CancellationToken.None);
        SelfTests.Equal(model.GameVersionText, "LOL —", "已替换连接的版本响应不得覆盖界面");
        model.LoadDemo();
        SelfTests.Equal(model.GameVersionText, "LOL 演示", "演示模式明确区分真实版本");
    }

    private sealed class VersionHandler : HttpMessageHandler
    {
        public string Body { get; set; } = "\"16.21.8325350+branch.releases-16-21\"";
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public Action? BeforeResponse { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            SelfTests.Equal(request.Method, HttpMethod.Get, "版本读取只使用 GET");
            SelfTests.Equal(request.RequestUri!.AbsolutePath, "/lol-patch/v1/game-version", "读取安装的游戏版本接口");
            BeforeResponse?.Invoke();
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body) });
        }
    }
}

using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using LCU_API;
using Main.ViewModels;
using Main.Views;

namespace Main.Diagnostics;

internal static class AdviceTests
{
    public static async Task RunAsync()
    {
        CheckQueries();
        var rows = Enumerable.Range(1, 5).Select(i => new ReviewEvent(i * 60000, "资源", "示例")
        {
            Importance = i == 4 ? 8 : 0
        }).ToArray();
        var top = MatchReviewViewModel.KeyEvents(rows, 310).ToArray();
        SelfTests.Equal(top.Length == 3 && top.Contains(rows[3]) && top.Contains(rows[4]), true, "保留重要目标和后期事件");
        await CheckStreamAsync();
        await CheckTrendAsync();
    }

    private static void CheckQueries()
    {
        string[] modes = ["全部模式", HistoryCriteria.Ranked, "单双排位", "海克斯大乱斗"];
        var day = new DateOnly(2026, 12, 30);
        var lane = HistoryQuery.Parse("找出我玩辅助，对面有德莱文的对局。", modes, day);
        SelfTests.Equal(lane.Criteria is { Lane: "UTILITY", EnemyHeroes: "德莱文" }, true, "分路与对手英雄 " + lane.Message);
        var hero = HistoryQuery.Parse("最近30天我使用亚索获胜的排位。", modes, day);
        SelfTests.Equal(hero.Criteria is { Search: "亚索", Start: "2026-12-01", End: "2026-12-30", Result: "胜", Mode: HistoryCriteria.Ranked },
            true, "北京时间自然日和排位组合 " + hero.Message);
        var pair = HistoryQuery.Parse("找出海克斯大乱斗中同时拥有12345和67890的对局", modes, day);
        SelfTests.Equal(pair.Criteria is { Search: "12345 67890", Mode: "海克斯大乱斗" }, true, "同时拥有两项强化 " + pair.Message);
        SelfTests.Equal(HistoryQuery.Parse("最近999999天", modes, day).Criteria is null, true, "日期越界不应用筛选");
        var invalid = HistoryQuery.Parse("死亡超过10次但少于3次", modes, day);
        SelfTests.Equal(invalid.Criteria is null, true, "未识别条件不部分应用");
        var games = Enumerable.Range(1, 3).Select(id => new MatchRecord(id, DateTimeOffset.UnixEpoch.AddDays(id), 1,
            "安妮", 420, "单双排位", id == 1, 2, 3, 4, 25, 1200));
        var model = new AdvancedHistoryViewModel(games, null, null, AssistantSettings.Defaults);
        model.Query = "最近2局获胜的比赛";
        model.ParseCommand.Execute(null);
        model.ApplyCommand.Execute(null);
        SelfTests.Equal(model.Games.Count, 0, "先按时间截取再筛选");
        model.Query = "获胜或失败";
        model.ParseCommand.Execute(null);
        SelfTests.Equal(model.Criteria.Recent, "2", "解析失败不覆盖表单");
    }

    private static async Task CheckStreamAsync()
    {
        var directory = Path.Combine(Environment.CurrentDirectory, "reports", "test-advice-" + Guid.NewGuid().ToString("N"));
        var cache = new ReviewCache(directory);
        var settings = AssistantSettings.Defaults with { Endpoint = "https://example.invalid/v1", Model = "mock" };
        string[] facts = ["我方参与团战", "敌方取得资源"];
        var evidence = new ReviewEvent(123000, "资源", "敌方取得资源");
        var model = new ReviewAdviceViewModel(ReviewScope.Match, settings, cache, false) { Stream = true };
        model.SetFacts("private-owner", facts, new Dictionary<int, ReviewEvent> { [2] = evidence });
        var streamed = false;
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.Comments) && model.Busy && model.Comments.Count == 1)
            {
                streamed = true;
            }
        };
        await model.GenerateAsync("private-key", default, new StreamFixture(false));
        SelfTests.Equal(streamed && model.Comments.Count == 2 && model.Comments[1].Evidence == evidence, true,
            "流式逐条校验及引用关联 " + model.AiStatus);
        var last = model.Comments;
        await model.GenerateAsync("private-key", default, new StreamFixture(true));
        SelfTests.Equal(ReferenceEquals(last, model.Comments), true, "流中断恢复上一次完整结果");
        SelfTests.Equal(Directory.Exists(directory), false, "默认仅会话缓存");
        model.Model = "other-model";
        SelfTests.Equal(model.Comments.Count, 0, "模型隔离");
        model.Model = "mock";
        SelfTests.Equal(model.Comments.Count, 2, "同一会话恢复");
        model.SaveAdviceCommand.Execute(null);
        var path = Directory.GetFiles(directory).Single();
        try
        {
            var text = File.ReadAllText(path);
            SelfTests.Equal(!text.Contains("private") && !text.Contains("mock") && !text.Contains("Fact"), true, "不保存身份、模型、密钥和原始事实");
            var saved = new ReviewAdviceViewModel(ReviewScope.Match, settings, new ReviewCache(directory), false);
            saved.SetFacts("private-owner", facts);
            SelfTests.Equal(saved.Comments.Count, 2, "跨实例回填已保存的建议");
            saved.SetFacts("other-owner", facts);
            SelfTests.Equal(saved.Comments.Count, 0, "账号隔离");
            saved.SetFacts("private-owner", ["不同的复盘事实"]);
            SelfTests.Equal(saved.Comments.Count, 0, "证据变化使缓存失效");
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private static async Task CheckTrendAsync()
    {
        var main = new MainViewModel();
        main.LoadDemo();
        var advice = await main.CreatePersonalStats().CreateTrendAdviceAsync(default);
        SelfTests.Equal(advice.Facts.Count >= 5 && !advice.CanGenerate, true, "多局统计预览和演示隔离");
        var window = new ReviewAdviceWindow(advice) { ShowActivated = false };
        try
        {
            window.Show();
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            PlayerAnalysisTests.Snapshot(window, "trend-advice");
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class StreamFixture(bool interrupt) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var input = await request.Content!.ReadAsStringAsync(token);
            SelfTests.Equal(input.Contains("\"stream\":true") && !input.Contains("private"), true, "流式请求只发事实");
            string Chunk(string part)
            {
                var chunk = JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = part } } } });
                return "data: " + chunk + "\n\n";
            }
            var content = Chunk("{\"reviews\":[{\"fact\":1,") + Chunk("\"advice\":\"先看视野\"},");
            if (!interrupt)
            {
                content += Chunk("{\"fact\":2,\"advice\":\"伪造99\"},{\"fact\":2,\"advice\":\"核对进场\"}]}") + "data: [DONE]\n\n";
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "text/event-stream") };
        }
    }
}

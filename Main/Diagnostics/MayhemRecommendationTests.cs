using Main.ViewModels;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using LCU_API;

namespace Main.Diagnostics;

internal static class MayhemRecommendationTests
{
    public static async Task RunAsync()
    {
        var data = new AramMayhemRankings("16.21", Enumerable.Range(1, 12).Select(i => new MayhemChampionRanking(i, i, "英雄" + i, 1, "hero" + i)).ToArray(),
            Enumerable.Range(1, 25).Select(i => new MayhemAugmentRanking(i, i + 100, "强化" + i, i / 5, 30 - i)).ToArray());
        var model = new MayhemRankingsViewModel();
        model.SelectChampion(12);
        model.Fail("网络不可用");
        SelfTests.Equal(model.RecommendationState.Contains("正在读取"), false, "全局读取失败必须结束英雄推荐等待状态");
        SelfTests.Equal(model.RecommendationState.Contains("等待读取全局榜"), true, "首次读取失败不能声称已有全局榜");
        model.SelectChampion(0);
        model.Apply(new(data, DateTimeOffset.UtcNow, false, "测试"), "16.21.123");
        model.NextPageCommand.Execute(null);
        model.SearchTerm = "英雄1";
        model.SelectChampion(12);
        SelfTests.Equal(model.Rows[0].IconId, 12, "排名靠后的当前英雄必须置顶");
        SelfTests.Equal(model.Rows[0].Rank, 12, "置顶保留全局真实名次");
        SelfTests.Equal(model.Rows[0].IsPinned, true, "当前英雄有明确标记");
        SelfTests.Equal(model.SearchTerm, "", "换英雄清除旧搜索以保证置顶可见");
        SelfTests.Equal(AllRows(model).Select(x => x.IconId).Distinct().Count(), 12, "置顶不重复或丢失其他英雄");
        model.SelectChampion(3);
        model.ShowAugmentsCommand.Execute(null);
        model.ApplyRecommendations(new(3, "16.21", [120, 124, 118, 99999], DateTimeOffset.UtcNow));
        SelfTests.Equal(model.Rows.Take(3).Select(x => x.IconId).SequenceEqual(new[] { 118, 120, 124 }), true, "推荐在前且组内按全局排名");
        SelfTests.Equal(model.Rows[3].IconId, 99999, "推荐中未收录全局排名的项仍放在推荐区域");
        SelfTests.Equal(model.Rows[3].RankText, "—", "没有全局排名不编造数字");
        var all = AllRows(model);
        SelfTests.Equal(all.Count, 26, "其他强化完整保留且未知推荐独立展示");
        SelfTests.Equal(all.Select(x => x.IconId).Distinct().Count(), 26, "推荐与其他不重复");
        SelfTests.Equal(all.Skip(4).All(x => !x.IsPinned), true, "其他强化全部排在推荐下方");
        model.SelectChampion(4);
        SelfTests.Equal(model.Rows[0].IconId, 101, "更换英雄立即撤下上一英雄推荐");
        model.ApplyRecommendations(new(3, "16.21", [124], DateTimeOffset.UtcNow));
        SelfTests.Equal(model.Rows[0].IconId, 101, "旧英雄的延迟推荐不能覆盖新英雄");
        model.ApplyRecommendations(new(4, "16.20", [124], DateTimeOffset.UtcNow));
        SelfTests.Equal(model.Rows[0].IconId, 101, "错版本推荐不能覆盖界面");
        model.FailRecommendations("无数据");
        SelfTests.Equal(model.RecommendationState.Contains("全局榜"), true, "失败明确回到全局榜");
        model.SelectChampion(0);
        SelfTests.Equal(model.SelectionText, "尚未选择英雄", "取消选择恢复全局状态");
        model.ShowChampionsCommand.Execute(null);
        SelfTests.Equal(model.Rows[0].IconId, 1, "未选择英雄按全局排名");
        model.SelectChampion(9999);
        SelfTests.Equal(model.Rows[0].IconId, 9999, "未收录当前英雄仍提供明确占位");

        var champion = new MayhemChampionRanking(4, 4, "英雄4", 1, "hero4");
        var html = Fixture("hero4", "16.21");
        var parsed = MayhemChampionRecommendations.ParseHtml(html, champion, "16.21");
        SelfTests.Equal(parsed.AugmentIds.SequenceEqual(new[] { 120, 124 }), true, "只读取英雄页海克斯推荐ID并去重");
        foreach (var wrong in new[] { Fixture("hero5", "16.21"), Fixture("hero4", "16.20"), Fixture("hero4", "16.21", empty: true) })
        {
            var rejected = false;
            try
            {
                MayhemChampionRecommendations.ParseHtml(wrong, champion, "16.21");
            }
            catch (JsonException)
            {
                rejected = true;
            }
            SelfTests.Equal(rejected, true, "错误英雄/版本/空推荐必须拒绝");
        }
        using var handler = new RecommendationHandler();
        using var api = new LcuClient(new HttpClient { BaseAddress = new Uri("https://127.0.0.1:12345") }, resourceClient: new HttpClient(handler));
        var directory = Path.Combine(Path.GetTempPath(), "LOLHelper-Recommendation-" + Guid.NewGuid().ToString("N"));
        try
        {
            await api.GetMayhemChampionRecommendationsAsync(champion, "16.21", directory);
            await api.GetMayhemChampionRecommendationsAsync(champion, "16.21", directory);
            SelfTests.Equal(handler.Count, 1, "同日同英雄使用缓存");
            await api.GetMayhemChampionRecommendationsAsync(champion with { ChampionId = 5, Key = "hero5" }, "16.21", directory);
            SelfTests.Equal(handler.Count, 2, "不同英雄各自读取不串用缓存");
            var path = Path.Combine(directory, "aram-mayhem-4-recommendations.json");
            var previous = await File.ReadAllTextAsync(path);
            handler.Fail = true;
            var failed = false;
            try
            {
                await api.GetMayhemChampionRecommendationsAsync(champion, "16.21", directory, force: true);
            }
            catch (HttpRequestException)
            {
                failed = true;
            }
            SelfTests.Equal(failed, true, "读取失败不能冒充新的英雄推荐");
            SelfTests.Equal(await File.ReadAllTextAsync(path), previous, "失败不覆盖成功缓存");
            handler.Fail = false;
            using var cancellation = new CancellationTokenSource();
            handler.BeforeResponse = cancellation.Cancel;
            var cancelled = false;
            try
            {
                await api.GetMayhemChampionRecommendationsAsync(champion, "16.21", directory, force: true, token: cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            SelfTests.Equal(cancelled, true, "切换英雄时取消传播");
            SelfTests.Equal(await File.ReadAllTextAsync(path), previous, "取消不能提交旧英雄数据");
            handler.BeforeResponse = null;
            var old = JsonSerializer.Deserialize<MayhemChampionRecommendations>(previous)!;
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(old with { CheckedAt = DateTimeOffset.UtcNow.AddDays(-2) }));
            var count = handler.Count;
            await api.GetMayhemChampionRecommendationsAsync(champion, "16.21", directory);
            SelfTests.Equal(handler.Count, count + 1, "24小时后重新检查英雄推荐");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static IReadOnlyList<MayhemRankingRow> AllRows(MayhemRankingsViewModel model)
    {
        var rows = model.Rows.ToList();
        while (model.CanNextPage) { model.NextPageCommand.Execute(null); rows.AddRange(model.Rows); }
        return rows;
    }

    private static string Fixture(string key, string patch, bool empty = false)
    {
        var nodes = empty ? Array.Empty<object>() : new object[] {
            new { metaId = 120, metaType = "aram-augment" }, new { metaId = 124, metaType = "aram-augment" },
            new { metaId = 120, metaType = "aram-augment" }, new { metaId = 999, metaType = "item" } };
        var stream = "30:" + JsonSerializer.Serialize(new { children = nodes }) + "\n";
        return $"<title>英雄 {patch} 版本</title><link rel=\"canonical\" href=\"https://op.gg/zh-cn/lol/modes/aram-mayhem/{key}/build\"/>" +
            "<script>self.__next_f.push(" + JsonSerializer.Serialize(new object[] { 1, stream }) + ")</script>";
    }

    private sealed class RecommendationHandler : HttpMessageHandler
    {
        public int Count { get; private set; }
        public bool Fail { get; set; }
        public Action? BeforeResponse { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            SelfTests.Equal(request.Method, HttpMethod.Get, "英雄推荐只读GET");
            SelfTests.Equal(request.Headers.Authorization is null, true, "公网推荐不携带客户端令牌");
            SelfTests.Equal(request.RequestUri!.Host, "op.gg", "英雄推荐使用已确认来源");
            var key = request.RequestUri.Segments[^2].Trim('/');
            BeforeResponse?.Invoke();
            return Task.FromResult(new HttpResponseMessage(Fail ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) { Content = new StringContent(Fixture(key, "16.21")) });
        }
    }
}

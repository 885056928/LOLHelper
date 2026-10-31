using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LCU_API;
using Main.Assets;
using Main.ViewModels;

namespace Main.Diagnostics;

internal static class IconDatabaseTests
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "LOLHelper-icon-test-" + Guid.NewGuid().ToString("N"));
        var original = new IconDatabase("test-restore", "", DateTimeOffset.UtcNow, GameIconCatalog.Entries.Select(entry =>
            new IconDatabaseEntry(entry.Category, entry.Id, entry.Name, entry.File, entry.Variant, entry.Description, entry.SourceUrl,
                entry.ResourceDirectory is null || entry.ResourceDirectory == Path.Combine(AppContext.BaseDirectory, "Assets", "Icons"), Sha256: entry.Sha256)).ToArray());
        using var local = new DatabaseHandler(false);
        using var remote = new DatabaseHandler(true);
        var png = CreatePng();
        local.Png = remote.Png = png;
        using var api = new LcuClient(new HttpClient(local) { BaseAddress = new Uri("https://127.0.0.1:12345") }, resourceClient: new HttpClient(remote));
        var bundled = GameIconCatalog.BundledEntries.Where(x => x.Category == "items" && x.Id == "3121")
            .Select(x => new IconDatabaseEntry(x.Category, x.Id, x.Name, x.File, x.Variant, x.Description, x.SourceUrl, true, Sha256: x.Sha256)).ToArray();
        try
        {
            var result = await api.UpdateIconDatabaseAsync(local.Version, directory, bundled, MainViewModel.ValidateIconImage);
            SelfTests.Equal(result.Changed, true, "首次建立资源版本记录");
            SelfTests.Equal(IconDatabase.Read(directory)?.GameVersion, local.Version, "完整成功后记录当前游戏版本");
            SelfTests.Equal(result.Database.Entries.Count, 5, "合并装备、普通符文、碎片、强化并保留历史装备");
            var requests = remote.Requests;
            var unchanged = await api.UpdateIconDatabaseAsync(local.Version, directory, bundled, MainViewModel.ValidateIconImage);
            SelfTests.Equal(unchanged.Changed, false, "相同成功版本不重复更新");
            SelfTests.Equal(remote.Requests, requests, "相同版本不重复访问两站");
            var damaged = result.Database.Entries.First(entry => !entry.Bundled);
            File.WriteAllBytes(LcuClient.IconEntryPath(damaged, directory), [0, 1]);
            var repaired = await api.UpdateIconDatabaseAsync(local.Version, directory, bundled, MainViewModel.ValidateIconImage);
            var repairedEntry = repaired.Database.Entries.Single(entry => entry.Category == damaged.Category && entry.Id == damaged.Id);
            SelfTests.Equal(repairedEntry.File != damaged.File, true, "损坏缓存写入新路径，不覆盖可能被窗口占用的旧图");
            MainViewModel.ValidateIconImage(File.ReadAllBytes(LcuClient.IconEntryPath(repairedEntry, directory)));
            result = repaired;

            var icon = new Views.GameIcon { Category = "augments", IconId = 3121 };
            var window = new Window { Content = icon, Width = 1000, Height = 680 };
            window.Show();
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            GameIconCatalog.ApplyDatabase(result.Database, directory);
            SelfTests.Equal(GameIconCatalog.Find("augments", 3121)?.Name, "测试水果化", "刷新强化资料索引");
            SelfTests.Equal(GameIconCatalog.Find("items", 3121)?.Name, "末日寒冬", "同编号不同类别不冲突");
            SelfTests.Equal(icon.IconHint.Contains("测试水果化"), true, "已加载图标在数据库切换后立即更新说明");
            SelfTests.Equal(File.Exists(icon.IconPath), true, "界面加载用户目录中的新图标");
            var external = result.Database with { UpdatedAt = result.Database.UpdatedAt.AddSeconds(1) };
            var model = new MainViewModel();
            model.ApplyIconDatabase(new IconDatabaseUpdate(external, false), directory);
            SelfTests.Equal(GameIconCatalog.DatabaseUpdatedAt, external.UpdatedAt, "其他实例更新过磁盘时，本窗口仍应用新清单");
            window.Close();

            var before = File.ReadAllBytes(IconDatabase.ManifestPath(directory));
            local.Version = "16.22.123";
            remote.ResourceVersion = "16.22.1";
            remote.FailAugment = true;
            await ExpectFailureAsync(() => api.UpdateIconDatabaseAsync(local.Version, directory, bundled, MainViewModel.ValidateIconImage), "站点图片失败不标记新版本");
            SelfTests.Equal(File.ReadAllBytes(IconDatabase.ManifestPath(directory)).SequenceEqual(before), true, "失败保留旧清单与成功版本");
            remote.FailAugment = false;
            remote.BadPng = true;
            local.BadPng = true;
            await ExpectFailureAsync(() => api.UpdateIconDatabaseAsync(local.Version, directory, bundled, MainViewModel.ValidateIconImage), "不可解码的图片不能发布");
            SelfTests.Equal(IconDatabase.Read(directory)?.GameVersion, "16.21.123", "图片损坏仍保留上个版本");
            remote.BadPng = local.BadPng = false;
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await ExpectFailureAsync(() => api.UpdateIconDatabaseAsync(local.Version, directory, bundled, MainViewModel.ValidateIconImage, token: cancelled.Token), "取消不得提交");
            SelfTests.Equal(IconDatabase.Read(directory)?.GameVersion, "16.21.123", "取消保留旧版本");
            remote.ResourceVersion = "16.23.1";
            await ExpectFailureAsync(() => api.UpdateIconDatabaseAsync(local.Version, directory, bundled, MainViewModel.ValidateIconImage), "OPGG与客户端版本不同步不能覆盖");
            remote.ResourceVersion = "16.22.1";
            remote.FailOpImages = true;
            var fallback = await api.UpdateIconDatabaseAsync(local.Version, directory, bundled, MainViewModel.ValidateIconImage);
            SelfTests.Equal(fallback.Database.GameVersion, "16.22.123", "新版本重新执行两站更新并提交");
            SelfTests.Equal(local.IconRequests > 0, true, "OPGG特殊模式资源缺失时使用真实客户端同ID图片");
            SelfTests.Equal(fallback.Database.Entries.Any(x => x.Id == "3121" && x.Category == "items"), true, "再次更新仍保留历史ID");
            using (var held = new FileStream(Path.Combine(directory, "update.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await ExpectFailureAsync(() => api.UpdateIconDatabaseAsync(local.Version, directory, bundled, MainViewModel.ValidateIconImage), "其他实例持锁时不能重复提交");
            }
            File.WriteAllText(IconDatabase.ManifestPath(directory), "{\"entries\":[null]}");
            var recovered = await api.UpdateIconDatabaseAsync(local.Version, directory, bundled, MainViewModel.ValidateIconImage);
            SelfTests.Equal(recovered.Changed, true, "损坏的版本记录可以重新建立");
            SelfTests.Equal(IconDatabase.Read(directory)?.SchemaVersion, IconDatabase.CurrentSchemaVersion, "重建后写入有效格式版本");
            var invalid = new IconDatabaseEntry("items", "1", "bad", "../escape.png", "default", "", "", false);
            try
            {
                LcuClient.IconEntryPath(invalid, directory);
                throw new InvalidOperationException("路径越界未被拒绝。");
            }
            catch (InvalidDataException)
            {
                // 预期拒绝，不能让外部清单越过用户资料目录。
            }
        }
        finally
        {
            GameIconCatalog.ApplyDatabase(original, IconDatabase.DefaultDirectory);
            // 只清理本测试通过固定前缀和随机标识创建的独立临时目录。
            if (Path.GetFullPath(directory).StartsWith(Path.Combine(Path.GetTempPath(), "LOLHelper-icon-test-"), StringComparison.OrdinalIgnoreCase) && Directory.Exists(directory))
            {
                try
                {
                    Directory.Delete(directory, true);
                }
                catch (IOException ex)
                {
                    // WPF的URI图片缓存可持有文件到进程退出；不让临时目录清理覆盖业务断言结果。
                    System.Diagnostics.Debug.WriteLine("WPF测试临时图片仍在使用，保留到进程退出：" + ex.Message);
                }
            }
        }
    }

    private static async Task ExpectFailureAsync(Func<Task<IconDatabaseUpdate>> action, string reason)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or OperationCanceledException or FileFormatException)
        {
            return;
        }
        throw new InvalidOperationException(reason);
    }

    private static byte[] CreatePng()
    {
        var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private sealed class DatabaseHandler(bool remote) : HttpMessageHandler
    {
        public string Version { get; set; } = "16.21.123";
        public string ResourceVersion { get; set; } = "16.21.1";
        public byte[] Png { get; set; } = [];
        public bool FailAugment { get; set; }
        public bool FailOpImages { get; set; }
        public bool BadPng { get; set; }
        public int Requests => _requests;
        public int IconRequests => _iconRequests;
        private int _requests;
        private int _iconRequests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _requests);
            SelfTests.Equal(request.Method, HttpMethod.Get, "资料更新只读取远程信息");
            if (remote) SelfTests.Equal(request.Headers.Authorization, null, "公网连接不能携带LCU令牌");
            var path = request.RequestUri!.AbsolutePath;
            string? text = null;
            if (remote && request.RequestUri.Host == "op.gg") text = $"<img src=\"https://opgg-static.akamaized.net/meta/images/lol/{ResourceVersion}/item/990001.png\">";
            else if (path.EndsWith("rune_list2.js")) text = """{"rune":{"5008":{"name":"测试碎片","icon":"https://game.gtimg.cn/shard.png","longdesc":"适应之力"}}}""";
            else if (path.EndsWith("kiwi_augments.json")) text = """[{"augmentID":3121,"name_cn":"测试水果化","large_Icon":"https://game.gtimg.cn/augment.png","desc":"产生@Count@个{{Fruit}}。"}]""";
            else if (path == "/lol-patch/v1/game-version") text = JsonSerializer.Serialize(Version);
            else if (path == "/lol-game-data/assets/v1/items.json") text = """[{"id":990001,"name":"测试装备","description":"<b>属性</b>","iconPath":"/lol-game-data/assets/item.png"}]""";
            else if (path == "/lol-game-data/assets/v1/perks.json") text = """[{"id":990002,"name":"测试符文","longDesc":"说明","iconPath":"/lol-game-data/assets/perk.png"}]""";
            if (text is not null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) });
            Interlocked.Increment(ref _iconRequests);
            if (FailAugment && path == "/augment.png" || FailOpImages && request.RequestUri.Host == "opgg-static.akamaized.net")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BadPng ? [1, 2, 3] : Png) });
        }
    }
}

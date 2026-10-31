using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LCU_API;

public sealed partial class LcuClient
{
    private const string TencentRunes = "https://game.gtimg.cn/images/lol/act/img/js/runeList/rune_list2.js";
    private const string TencentAugments = "https://game.gtimg.cn/images/lol/act/img/js/kiwi/kiwi_augments.json";
    private const string OpBuildPage = "https://op.gg/zh-cn/lol/champions/ahri/build";
    private sealed record IconDownload(string Category, string Id, string Name, string Description, string ImageKey, string[] Sources);

    /// <summary>检测记录版本，读取两站目录并补齐资源；图片校验通过后原子替换清单与成功版本。</summary>
    /// <param name="validateImage">宿主执行实际图片解码，验证成功前不发布资料库。</param>
    public async Task<IconDatabaseUpdate> UpdateIconDatabaseAsync(string gameVersion, string directory,
        IReadOnlyList<IconDatabaseEntry> bundled, Action<byte[]> validateImage, IProgress<string>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(validateImage);
        var parsedVersion = Version.Parse(gameVersion.Split('+')[0]);
        var patch = $"{parsedVersion.Major}.{parsedVersion.Minor}";
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        // 多个助手实例共享用户资料库；只有持有文件锁的实例可以提交，不能相互覆盖。
        using var updateLock = new FileStream(Path.Combine(directory, "update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        IconDatabase? previous;
        try
        {
            previous = IconDatabase.Read(directory);
            if (previous is not null)
                foreach (var entry in previous.Entries) IconEntryPath(entry, directory);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            progress?.Report("资料库记录损坏，正在重新建立；安装包资料继续可用。");
            previous = null;
        }
        if (previous?.SchemaVersion == IconDatabase.CurrentSchemaVersion && previous.GameVersion == gameVersion && previous.Entries.All(entry => IconEntryExists(entry, directory)))
            return new(previous, false);

        progress?.Report("资料库：检查 OP.GG 和腾讯101目录……");
        var html = Encoding.UTF8.GetString(await ReadPublicIconAsync(OpBuildPage, token));
        var match = Regex.Match(WebUtility.HtmlDecode(html), @"https://opgg-static\.akamaized\.net/meta/images/lol/(?<version>\d+\.\d+\.\d+)/", RegexOptions.CultureInvariant);
        if (!match.Success) throw new InvalidDataException("OP.GG 页面未提供可识别的图标版本，保留旧资料库。");
        var resourceVersion = match.Groups["version"].Value;
        if (!resourceVersion.StartsWith(patch + ".", StringComparison.Ordinal))
            throw new InvalidDataException($"OP.GG 资源版本 {resourceVersion} 与游戏 {patch} 不一致，等待资料同步。");

        var items = await ReadAsync("/lol-game-data/assets/v1/items.json", "读取装备目录", token);
        var perks = await ReadAsync("/lol-game-data/assets/v1/perks.json", "读取符文目录", token);
        using var runes = JsonDocument.Parse(await ReadPublicIconAsync(TencentRunes, token));
        using var augments = JsonDocument.Parse(await ReadPublicIconAsync(TencentAugments, token));
        var downloads = BuildIconDownloads(items!.Value, perks!.Value, runes.RootElement, augments.RootElement, resourceVersion, gameVersion);
        var index = bundled.ToDictionary(entry => entry.Category + ":" + entry.Id + ":" + entry.Variant);
        // 历史 ID 仍会出现在旧战绩中，更新不能删掉当前站点目录已移除的资源。
        if (previous is not null)
            foreach (var entry in previous.Entries.Where(entry => IconEntryExists(entry, directory))) index[entry.Category + ":" + entry.Id + ":" + entry.Variant] = entry;
        var results = new ConcurrentDictionary<string, IconDatabaseEntry>();
        var completed = 0;
        Directory.CreateDirectory(Path.Combine(directory, "files"));
        // 只有独立资源下载并行；目录读取、图片验证结果汇总及最终提交仍按顺序执行，取消会等待所有下载结束。
        await Parallel.ForEachAsync(downloads, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, async (entry, ct) =>
        {
            var key = entry.Category + ":" + entry.Id + ":default";
            if (index.TryGetValue(key, out var existing) && IconEntryExists(existing, directory) &&
                (existing.ImageKey == entry.ImageKey || previous is null && existing.Bundled))
            {
                // 第一次建立记录时复用安装包中已校验的图片；以后版本/来源变化才重新下载。
                results[key] = existing with { Name = entry.Name, Description = entry.Description, ImageKey = entry.ImageKey };
            }
            else
            {
                byte[]? bytes = null;
                string source = "";
                Exception? lastError = null;
                foreach (var candidate in entry.Sources)
                {
                    try
                    {
                        bytes = candidate.StartsWith("/lol-game-data/assets/", StringComparison.Ordinal)
                            ? await ReadClientIconAsync(candidate, ct) : await ReadPublicIconAsync(candidate, ct);
                        validateImage(bytes);
                        source = candidate;
                        break;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        lastError = ex;
                        bytes = null;
                    }
                }
                if (bytes is null) throw new InvalidDataException($"{entry.Category} 图标 {entry.Id} 下载或解码失败，保留旧资料库。", lastError);
                var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                var file = "files/" + hash + ".png";
                var target = Path.Combine(directory, file);
                if (File.Exists(target) && Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(target, ct))) != hash)
                {
                    // 旧图可能被WPF占用；损坏时写入新路径再切换清单，不能覆盖正在显示的文件。
                    file = "files/" + hash + "-" + Guid.NewGuid().ToString("N") + ".png";
                    target = Path.Combine(directory, file);
                }
                if (!File.Exists(target))
                {
                    // 同图可能属于多个ID。先写独立临时文件再移动，避免并行下载留下半张图片。
                    var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        await File.WriteAllBytesAsync(temporary, bytes, ct);
                        try
                        {
                            File.Move(temporary, target);
                        }
                        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && File.Exists(target))
                        {
                            // 另一个下载可能先提交了同一张图；不覆盖共享文件，只接受哈希一致的结果。
                            if (Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(target, ct))) != hash)
                            {
                                file = "files/" + hash + "-" + Guid.NewGuid().ToString("N") + ".png";
                                target = Path.Combine(directory, file);
                                File.Move(temporary, target);
                            }
                        }
                    }
                    finally
                    {
                        if (File.Exists(temporary)) File.Delete(temporary);
                    }
                }
                results[key] = new(entry.Category, entry.Id, entry.Name, file, "default", entry.Description, source, false, entry.ImageKey, hash);
            }
            var count = Interlocked.Increment(ref completed);
            if (count % 25 == 0 || count == downloads.Count) progress?.Report($"资料库：更新图标 {count}/{downloads.Count}");
        });
        foreach (var (key, entry) in results) index[key] = entry;
        if (await GetGameVersionAsync(token) != gameVersion) throw new InvalidDataException("游戏版本在更新期间改变，将按新版本重新检查。");
        foreach (var entry in index.Values)
        {
            token.ThrowIfCancellationRequested();
            if (!IconEntryExists(entry, directory)) throw new InvalidDataException("提交前发现图标缺失或损坏，保留旧资料库。");
        }
        var database = new IconDatabase(gameVersion, resourceVersion, DateTimeOffset.UtcNow, index.Values.OrderBy(entry => entry.Category).ThenBy(entry => entry.Id).ToArray())
        { SchemaVersion = IconDatabase.CurrentSchemaVersion };
        var pending = Path.Combine(directory, "database.pending.json");
        try
        {
            await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(database, IconDatabase.JsonOptions), token);
            token.ThrowIfCancellationRequested();
            File.Move(pending, IconDatabase.ManifestPath(directory), true);
        }
        finally
        {
            if (File.Exists(pending)) File.Delete(pending);
        }
        return new(database, true);
    }

    public static string IconEntryPath(IconDatabaseEntry entry, string directory)
    {
        var root = Path.GetFullPath(entry.Bundled ? Path.Combine(AppContext.BaseDirectory, "Assets", "Icons") : directory) + Path.DirectorySeparatorChar;
        string path;
        try
        {
            path = Path.GetFullPath(Path.Combine(root, entry.File));
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("资料库图标路径无效。", ex);
        }
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("资料库图标路径越界。");
        return path;
    }

    private static bool IconEntryExists(IconDatabaseEntry entry, string directory)
    {
        var path = IconEntryPath(entry, directory);
        return File.Exists(path) && (entry.Sha256.Length == 0 ||
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) == entry.Sha256);
    }

    private async Task<byte[]> ReadClientIconAsync(string path, CancellationToken token)
    {
        if (!path.StartsWith("/lol-game-data/assets/", StringComparison.Ordinal)) throw new InvalidDataException("客户端图标路径无效。");
        using var response = await _client.GetAsync(path, token);
        if (!response.IsSuccessStatusCode) throw new LcuApiException(response.StatusCode, "读取客户端图标");
        return await response.Content.ReadAsByteArrayAsync(token);
    }

    private async Task<byte[]> ReadPublicIconAsync(string url, CancellationToken token)
    {
        var uri = new Uri(url);
        if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length > 0 ||
            uri.Host is not ("op.gg" or "opgg-static.akamaized.net" or "game.gtimg.cn"))
            throw new InvalidDataException("资料来源不属于已确认的 HTTPS 站点。");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("LOLHelper/1.0");
        using var response = await _resourceClient.SendAsync(request, token);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"{uri.Host} 资料请求失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync(token);
        if (bytes.Length is 0 or > 12_000_000) throw new InvalidDataException("资料响应为空或超过大小限制。");
        return bytes;
    }

    private static List<IconDownload> BuildIconDownloads(JsonElement items, JsonElement perks, JsonElement runes, JsonElement augments, string resourceVersion, string gameVersion)
    {
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0 || perks.ValueKind != JsonValueKind.Array || perks.GetArrayLength() == 0 ||
            augments.ValueKind != JsonValueKind.Array || augments.GetArrayLength() == 0 || LcuJson.Get(runes, "rune").ValueKind != JsonValueKind.Object)
            throw new JsonException("装备、符文或强化目录不完整，保留旧资料库。");
        var entries = new Dictionary<string, IconDownload>();
        var opBase = $"https://opgg-static.akamaized.net/meta/images/lol/{resourceVersion}/";
        void Add(string category, string id, string name, string description, string[] sources)
        {
            if (!long.TryParse(id, out var number) || number <= 0 || string.IsNullOrWhiteSpace(name) || sources.Any(string.IsNullOrWhiteSpace))
                throw new JsonException($"图标目录 {category}/{id} 包含无效ID、名称或地址。");
            var key = category + ":" + id;
            entries[key] = new(category, id, name, CleanIconDescription(description), gameVersion + ":" + string.Join('|', sources), sources);
        }
        foreach (var item in items.EnumerateArray())
        {
            var path = LcuJson.Text(item, "iconPath");
            // 客户端目录还含未命名的占位/测试物品，不能把它们当作可展示的装备。
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(LcuJson.Text(item, "name"))) continue;
            var id = LcuJson.Number(item, "id").ToString(System.Globalization.CultureInfo.InvariantCulture);
            var price = LcuJson.Get(item, "priceTotal").ValueKind == JsonValueKind.Number ? $"价格：{LcuJson.Number(item, "priceTotal")}金币\n\n" : "";
            Add("items", id, LcuJson.Text(item, "name"), price + LcuJson.Text(item, "description") + "\n（客户端静态资料，动态数值以游戏内为准。）", [opBase + "item/" + id + ".png", path]);
        }
        foreach (var perk in perks.EnumerateArray())
        {
            var path = LcuJson.Text(perk, "iconPath");
            if (string.IsNullOrWhiteSpace(path) || path.Contains("RunesIcon.png", StringComparison.OrdinalIgnoreCase) || LcuJson.Number(perk, "id") == 7000) continue;
            var id = LcuJson.Number(perk, "id").ToString(System.Globalization.CultureInfo.InvariantCulture);
            Add("runes", id, LcuJson.Text(perk, "name"), LcuJson.Text(perk, "longDesc"), [opBase + "perk/" + id + ".png", path]);
        }
        void Walk(JsonElement node, string inheritedId = "")
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                var icon = LcuJson.Text(node, "icon");
                if (icon.Length > 0)
                {
                    var id = LcuJson.Get(node, "id").ValueKind == JsonValueKind.Number
                        ? LcuJson.Number(node, "id").ToString(System.Globalization.CultureInfo.InvariantCulture) : LcuJson.Text(node, "id");
                    if (id.Length == 0) id = inheritedId;
                    var description = LcuJson.Text(node, "longdesc");
                    if (description.Length == 0) description = LcuJson.Text(node, "tooltip");
                    Add("runes", id, LcuJson.Text(node, "name"), description,
                        [opBase + (id.StartsWith('5') ? "perkShard/" : "perk/") + id + ".png", icon]);
                }
                foreach (var property in node.EnumerateObject())
                    if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        Walk(property.Value, long.TryParse(property.Name, out _) ? property.Name : inheritedId);
            }
            else if (node.ValueKind == JsonValueKind.Array)
                foreach (var child in node.EnumerateArray()) Walk(child, inheritedId);
        }
        Walk(runes.GetProperty("rune"));
        foreach (var augment in augments.EnumerateArray())
        {
            var id = LcuJson.Number(augment, "augmentID").ToString(System.Globalization.CultureInfo.InvariantCulture);
            var quality = LcuJson.Text(augment, "level") switch { "kGold" => "黄金", "kSilver" => "白银", "kPrismatic" => "棱彩", var value => value };
            Add("augments", id, LcuJson.Text(augment, "name_cn"), "品质：" + quality + "\n\n效果：" + LcuJson.Text(augment, "desc"), [LcuJson.Text(augment, "large_Icon")]);
        }
        if (!entries.Values.Any(entry => entry.Category == "runes") || !entries.Values.Any(entry => entry.Category == "augments") || !entries.Values.Any(entry => entry.Category == "items"))
            throw new JsonException("资料目录缺少必要分类。");
        return entries.Values.ToList();
    }

    private static string CleanIconDescription(string text)
    {
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"<\s*(br\b[^>]*|/p|/div)\s*/?>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", "");
        text = Regex.Replace(text, @"@[^@\r\n]+@", "〔动态数值〕");
        text = Regex.Replace(text, @"%i:[^%]+%", "〔属性〕");
        text = Regex.Replace(text, @"\{\{[^{}\r\n]+\}\}", "〔动态关键词〕");
        return string.IsNullOrWhiteSpace(text) ? "来源未提供效果说明。" : text.Trim() + (text.Contains("〔动态") ? "\n（来源未展开部分动态数值或关键词。）" : "");
    }
}

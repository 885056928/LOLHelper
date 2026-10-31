using System.IO;
using System.Text.Json;
using LCU_API;

namespace Main.Assets;

public sealed record GameIcon(string Category, string Id, string Name, string File, string Variant, string Description = "", string SourceUrl = "", string Sha256 = "")
{
    public string? ResourceDirectory { get; init; }
    public string CategoryLabel => GameIconCatalog.CategoryLabels.GetValueOrDefault(Category, Category);
    public string DisplayName => Name + (Variant == "off" ? "（未激活）" : Variant == "avatar" ? "（头像）" : "");
    public string ImagePath => Path.Combine(ResourceDirectory ?? Path.Combine(AppContext.BaseDirectory, "Assets", "Icons"), File.Replace('/', Path.DirectorySeparatorChar));
    public string Explanation => string.IsNullOrWhiteSpace(Description) ? "尚未收录具体说明，请更新本地图标资料。" : Description;
    public string TooltipText => $"{DisplayName} · {CategoryLabel} · ID {Id}\n\n{Explanation}";
}

public static class GameIconCatalog
{
    static GameIconCatalog()
    {
        try
        {
            var database = IconDatabase.Read(IconDatabase.DefaultDirectory);
            if (database is not null) ApplyDatabase(database, IconDatabase.DefaultDirectory);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            // 缓存损坏不能导致窗口启动失败，安装包内的基础资料始终可用。
            System.Diagnostics.Debug.WriteLine("图标资料库加载失败：" + ex.GetType().Name);
        }
    }

    public static IReadOnlyDictionary<string, string> CategoryLabels { get; } = new Dictionary<string, string>
    {
        ["champions"] = "英雄", ["items"] = "装备", ["runes"] = "符文", ["summoner-spells"] = "召唤师技能",
        ["abilities"] = "英雄技能", ["augments"] = "海克斯强化", ["wards"] = "守卫",
        ["classic-champions"] = "经典英雄", ["classic-items"] = "经典装备", ["masteries"] = "经典天赋",
        ["classic-runes"] = "经典符文", ["classic-spells"] = "经典召唤师技能"
    };
    public static IReadOnlyList<GameIcon> BundledEntries { get; } = Load();
    public static IReadOnlyList<GameIcon> Entries { get; private set; } = BundledEntries;
    private static IReadOnlyDictionary<string, GameIcon> Index = Entries.ToDictionary(x => x.Category + ":" + x.Id + ":" + x.Variant);
    public static event EventHandler? Changed;
    public static DateTimeOffset? DatabaseUpdatedAt { get; private set; }

    public static void ApplyDatabase(IconDatabase database, string directory)
    {
        var index = BundledEntries.ToDictionary(x => x.Category + ":" + x.Id + ":" + x.Variant);
        foreach (var entry in database.Entries)
        {
            var path = LcuClient.IconEntryPath(entry, directory);
            if (!System.IO.File.Exists(path)) throw new InvalidDataException("更新后的图标文件缺失。");
            index[entry.Category + ":" + entry.Id + ":" + entry.Variant] = new(entry.Category, entry.Id, entry.Name, entry.File, entry.Variant, entry.Description, entry.SourceUrl, entry.Sha256)
            { ResourceDirectory = entry.Bundled ? Path.Combine(AppContext.BaseDirectory, "Assets", "Icons") : Path.GetFullPath(directory) };
        }
        // 在UI线程一次切换完整索引，已经显示的问号和资料页可以立即刷新。
        Index = index;
        Entries = index.Values.ToArray();
        DatabaseUpdatedAt = database.UpdatedAt;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static IReadOnlyList<GameIcon> Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", "manifest.json");
        if (!System.IO.File.Exists(path)) return [];
        using var document = JsonDocument.Parse(System.IO.File.ReadAllText(path));
        var root = Path.GetDirectoryName(path)! + Path.DirectorySeparatorChar;
        var entries = new List<GameIcon>();
        foreach (var entry in document.RootElement.GetProperty("entries").EnumerateArray())
        {
            var file = entry.GetProperty("file").GetString()!;
            // 目录清单是外部数据；拒绝越过图标目录的路径，运行时也不请求远程图片。
            var fullPath = Path.GetFullPath(Path.Combine(root, file));
            if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new JsonException("图标清单路径越界。");
            if (!System.IO.File.Exists(fullPath)) continue;
            entries.Add(new GameIcon(entry.GetProperty("category").GetString()!, entry.GetProperty("id").GetString()!,
                entry.GetProperty("name").GetString()!, file, entry.GetProperty("variant").GetString()!,
                entry.TryGetProperty("description", out var description) ? description.GetString() ?? "" : "",
                entry.TryGetProperty("sourceUrl", out var source) ? source.GetString() ?? "" : "",
                entry.TryGetProperty("sha256", out var hash) ? hash.GetString() ?? "" : ""));
        }
        return entries;
    }

    public static string ChampionName(int id, string fallback) => Find("champions", id)?.Name ?? fallback;

    public static GameIcon? Find(string category, object? id)
    {
        var text = id?.ToString();
        if (string.IsNullOrWhiteSpace(text) || text == "0") return null;
        var found = Index.GetValueOrDefault(category + ":" + text + ":default");
        // 经典模式 ID 与普通模式分开，避免相同名称造成装备或符文错配。
        var fallbackCategory = category switch
        {
            "champions" => "classic-champions", "items" => "classic-items", "runes" => "classic-runes",
            "summoner-spells" => "classic-spells", _ => category
        };
        return found ?? Index.GetValueOrDefault(fallbackCategory + ":" + text + ":default") ??
            (fallbackCategory == "classic-champions" ? Index.GetValueOrDefault(fallbackCategory + ":" + text + ":avatar") : null);
    }
}

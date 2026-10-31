using System.Text.Json;

namespace LCU_API;

/// <summary>资源版本与清单一同提交，GameVersion 只代表两站资料完整更新成功的客户端版本。</summary>
public sealed record IconDatabase(string GameVersion, string ResourceVersion, DateTimeOffset UpdatedAt, IReadOnlyList<IconDatabaseEntry> Entries)
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; init; }
    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOLHelper", "IconDatabase");
    public static string ManifestPath(string directory) => Path.Combine(directory, "database.json");
    public static JsonSerializerOptions JsonOptions { get; } = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public static IconDatabase? Read(string directory)
    {
        var path = ManifestPath(directory);
        if (!File.Exists(path)) return null;
        // 读取旧快照期间允许原子替换文件；跨实例读者不能阻止完整新清单提交。
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var database = JsonSerializer.Deserialize<IconDatabase>(stream, JsonOptions) ?? throw new JsonException("资料库记录为空。");
        if (string.IsNullOrWhiteSpace(database.GameVersion) || database.ResourceVersion is null || database.Entries is null ||
            database.Entries.Any(entry => entry is null || string.IsNullOrWhiteSpace(entry.Category) || string.IsNullOrWhiteSpace(entry.Id) ||
                string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.File) || string.IsNullOrWhiteSpace(entry.Variant) ||
                entry.Description is null || entry.SourceUrl is null || entry.ImageKey is null || entry.Sha256 is null))
            throw new InvalidDataException("资料库版本记录或图标条目不完整。");
        return database;
    }
}

public sealed record IconDatabaseEntry(string Category, string Id, string Name, string File, string Variant, string Description,
    string SourceUrl, bool Bundled, string ImageKey = "", string Sha256 = "");

public sealed record IconDatabaseUpdate(IconDatabase Database, bool Changed);

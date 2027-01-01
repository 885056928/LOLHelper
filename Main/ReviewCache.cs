using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Main;

/// <summary>会话内只保留校验后的点评，手动保存时仅写入引用序号和建议。由界面线程串行访问。</summary>
internal sealed class ReviewCache(string? directory = null)
{
    private const int Capacity = 64;
    private readonly string _directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LOLHelper", "Reviews");
    private readonly Dictionary<string, (long Access, IReadOnlyList<ReviewComment> Items)> _entries = [];
    private long _access;

    internal static string Key(ReviewScope scope, string identity, string endpoint, string model, IReadOnlyList<string> facts)
    {
        // 版本与请求语义绑定，账号、对局和玩家仅参与本地摘要，密钥不进入缓存。
        var data = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, scope, identity, endpoint = endpoint.Trim().TrimEnd('/'), model = model.Trim(), facts });
        return Convert.ToHexString(SHA256.HashData(data));
    }

    internal IReadOnlyList<ReviewComment> Read(string key, IReadOnlyList<string> facts)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            _entries[key] = (++_access, entry.Items);
            return entry.Items;
        }
        var path = Path.Combine(_directory, key + ".json");
        if (!File.Exists(path))
        {
            return [];
        }
        using var file = File.OpenRead(path);
        if (file.Length > 32768)
        {
            throw new InvalidDataException("已保存的点评超出大小限制。");
        }
        using var json = JsonDocument.Parse(file);
        var comments = ReviewAiClient.Validate(json.RootElement, facts);
        Store(key, comments);
        return comments;
    }

    internal void Store(string key, IReadOnlyList<ReviewComment> items)
    {
        if (_entries.Count >= Capacity && !_entries.ContainsKey(key))
        {
            _entries.Remove(_entries.MinBy(x => x.Value.Access).Key);
        }
        _entries[key] = (++_access, items);
    }

    internal void Save(string key, IReadOnlyList<ReviewComment> items)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, key + ".json");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(items.Select(x => new { fact = x.Number, advice = x.Advice })));
            File.Move(temp, path, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}

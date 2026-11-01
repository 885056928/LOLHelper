using System.Text;
using System.Text.Json;

namespace LCU_API;

public sealed partial class LcuClient
{
    /// <summary>按英雄与补丁独立缓存推荐；更换英雄不会复用上一位英雄，失败不把旧版推荐作为当前结果。</summary>
    public async Task<MayhemChampionRecommendations> GetMayhemChampionRecommendationsAsync(MayhemChampionRanking champion, string patch,
        string directory, bool force = false, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(champion.ChampionId);
        token.ThrowIfCancellationRequested();
        var url = MayhemChampionRecommendations.SourceUrl(champion.Key);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"aram-mayhem-{champion.ChampionId}-recommendations.json");
        try
        {
            if (!force && File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var cached = await JsonSerializer.DeserializeAsync<MayhemChampionRecommendations>(stream, cancellationToken: token);
                if (cached is { AugmentIds.Count: > 0 } && cached.AugmentIds.All(x => x > 0) && cached.ChampionId == champion.ChampionId &&
                    cached.Patch == patch && cached.CheckedAt <= DateTimeOffset.UtcNow && DateTimeOffset.UtcNow - cached.CheckedAt < TimeSpan.FromDays(1)) return cached;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine("英雄推荐缓存不可用：" + ex.GetType().Name);
        }
        var html = Encoding.UTF8.GetString(await ReadPublicIconAsync(url, token));
        var result = MayhemChampionRecommendations.ParseHtml(html, champion, patch);
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(result), token);
            token.ThrowIfCancellationRequested();
            File.Move(pending, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(pending)) File.Delete(pending);
        }
        return result;
    }
}

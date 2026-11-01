using System.Text.Json;
using System.Text.RegularExpressions;

namespace LCU_API;

public sealed record MayhemChampionRecommendations(int ChampionId, string Patch, IReadOnlyList<int> AugmentIds, DateTimeOffset CheckedAt)
{
    public static string SourceUrl(string key)
    {
        if (!Regex.IsMatch(key, @"^[a-zA-Z0-9]+$", RegexOptions.None, TimeSpan.FromSeconds(1)))
            throw new ArgumentException("缺少可用的英雄页面标识。", nameof(key));
        return "https://op.gg/zh-cn/lol/modes/aram-mayhem/" + key.ToLowerInvariant() + "/build";
    }

    /// <summary>读取英雄出装页展示的强化推荐集合；页面没有提供推荐强度数值，不臆造胜率或专属梯队。</summary>
    public static MayhemChampionRecommendations ParseHtml(string html, MayhemChampionRanking champion, string expectedPatch)
    {
        var canonical = Regex.Match(html, @"<link\b[^>]*rel=""canonical""[^>]*href=""([^""]+)""", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        if (!canonical.Success || canonical.Groups[1].Value != SourceUrl(champion.Key))
            throw new JsonException("英雄推荐页面与当前英雄不一致。");
        var title = Regex.Match(html, @"<title>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        var patch = Regex.Match(title.Groups[1].Value, @"(?<!\d)(\d{1,2}\.\d{1,2})(?!\d)", RegexOptions.None, TimeSpan.FromSeconds(1));
        if (!patch.Success || patch.Groups[1].Value != expectedPatch)
            throw new JsonException("英雄推荐尚未更新到当前榜单版本。");
        var ids = new HashSet<int>();
        MayhemPageJson.Visit(html, node =>
        {
            if (node.ValueKind == JsonValueKind.Object && LcuJson.Text(node, "metaType") == "aram-augment" &&
                LcuJson.Number(node, "metaId") is > 0 and <= int.MaxValue) ids.Add((int)LcuJson.Number(node, "metaId"));
        });
        if (ids.Count == 0) throw new JsonException("英雄页面没有提供强化推荐，显示全局榜。");
        return new(champion.ChampionId, expectedPatch, ids.ToArray(), DateTimeOffset.UtcNow);
    }
}

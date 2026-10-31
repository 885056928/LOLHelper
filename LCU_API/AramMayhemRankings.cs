using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LCU_API;

public sealed record MayhemChampionRanking(int Rank, int ChampionId, string Name, int Tier);
public sealed record MayhemAugmentRanking(int Rank, int AugmentId, string Name, int Tier, double Popularity);
public sealed record AramMayhemRankings(string Patch, IReadOnlyList<MayhemChampionRanking> Champions,
    IReadOnlyList<MayhemAugmentRanking> Augments)
{
    public const string SourceUrl = "https://op.gg/zh-cn/lol/modes/aram-mayhem";

    /// <summary>读取页面已下发的排行榜；只解析 JSON，不执行站点脚本。</summary>
    public static AramMayhemRankings ParseHtml(string html)
    {
        var stream = new StringBuilder();
        foreach (Match script in Regex.Matches(html, @"<script\b[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)))
        {
            var push = Regex.Match(script.Groups[1].Value.Trim(), @"^self\.__next_f\.push\((.*)\);?$", RegexOptions.Singleline, TimeSpan.FromSeconds(2));
            if (!push.Success) continue;
            using var document = JsonDocument.Parse(push.Groups[1].Value);
            var data = document.RootElement;
            if (data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 2 && data[0].ValueKind == JsonValueKind.Number &&
                data[0].GetInt32() == 1 && data[1].ValueKind == JsonValueKind.String)
                stream.Append(data[1].GetString());
        }
        JsonElement heroData = default, augmentData = default;
        void Visit(JsonElement node, int depth)
        {
            if (depth > 48) throw new JsonException("排行榜嵌套层次异常。");
            if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("champions", out var heroes) && heroes.ValueKind == JsonValueKind.Array && heroes.GetArrayLength() > 0 && heroes[0].ValueKind == JsonValueKind.Object &&
                    heroes[0].TryGetProperty("rank", out _) && heroes[0].TryGetProperty("champion_id", out _)) heroData = heroes.Clone();
                if (node.TryGetProperty("data", out var augments) && augments.ValueKind == JsonValueKind.Array && augments.GetArrayLength() > 0 &&
                    augments[0].ValueKind == JsonValueKind.Object && augments[0].TryGetProperty("performance", out _) && augments[0].TryGetProperty("popular", out _)) augmentData = augments.Clone();
                foreach (var property in node.EnumerateObject()) Visit(property.Value, depth + 1);
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in node.EnumerateArray()) Visit(item, depth + 1);
            }
            else if (node.ValueKind == JsonValueKind.String)
            {
                var text = node.GetString()!.TrimStart();
                if (!text.StartsWith('{') && !text.StartsWith('[')) return;
                JsonDocument nested;
                try
                {
                    nested = JsonDocument.Parse(text);
                }
                catch (JsonException)
                {
                    // React 文本记录可能以括号开头；它不是 JSON 目录，忽略后继续寻找结构化数据。
                    return;
                }
                using (nested) Visit(nested.RootElement, depth + 1);
            }
        }
        foreach (var line in stream.ToString().Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            JsonDocument record;
            try
            {
                record = JsonDocument.Parse(line[(colon + 1)..]);
            }
            catch (JsonException)
            {
                // RSC 还含资源引用与长度前缀文本，不能把它们当成排行榜。
                continue;
            }
            using (record) Visit(record.RootElement, 0);
        }
        if (heroData.ValueKind != JsonValueKind.Array || augmentData.ValueKind != JsonValueKind.Array)
            throw new JsonException("OP.GG 页面未包含完整的英雄与强化符文排行榜。");
        var version = Regex.Match(LcuJson.Text(heroData[0], "image_url"), @"/lol/(\d+\.\d+)\.\d+/", RegexOptions.None, TimeSpan.FromSeconds(1));
        if (!version.Success) throw new JsonException("无法确认 OP.GG 排行榜版本。");
        var champions = heroData.EnumerateArray().Select(x => new MayhemChampionRanking((int)LcuJson.Number(x, "rank"),
            (int)LcuJson.Number(x, "champion_id"), LcuJson.Text(x, "name"), (int)LcuJson.Number(x, "tier"))).OrderBy(x => x.Rank).ToArray();
        // 强化榜原顺序为梯队优先、同梯队登场率降序；performance 不是可直接展示的胜率。
        var augments = augmentData.EnumerateArray().OrderBy(x => LcuJson.Number(x, "tier"))
            .ThenByDescending(x => x.GetProperty("popular").GetDouble()).Select((x, index) => new MayhemAugmentRanking(index + 1,
                (int)LcuJson.Number(x, "id"), LcuJson.Text(x, "name"), (int)LcuJson.Number(x, "tier"), x.GetProperty("popular").GetDouble())).ToArray();
        if (champions.Any(x => x.Rank <= 0 || x.ChampionId <= 0 || string.IsNullOrWhiteSpace(x.Name)) ||
            champions.Select(x => x.ChampionId).Distinct().Count() != champions.Length || augments.Any(x => x.AugmentId <= 0) ||
            augments.Select(x => x.AugmentId).Distinct().Count() != augments.Length)
            throw new JsonException("OP.GG 排行榜包含重复或无效条目。");
        return new(version.Groups[1].Value, champions, augments);
    }
}

public sealed record MayhemRankingResult(AramMayhemRankings Rankings, DateTimeOffset CheckedAt, bool IsStale, string Message);
public sealed record MayhemSelectionSnapshot(IReadOnlyList<RosterMember> Roster, bool IsAwaitingChampion);

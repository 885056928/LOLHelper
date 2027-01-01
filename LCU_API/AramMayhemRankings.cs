using System.Text.Json;
using System.Text.RegularExpressions;

namespace LCU_API;

public sealed record MayhemChampionRanking(int Rank, int ChampionId, string Name, int Tier, string Key = "");
public sealed record MayhemAugmentRanking(int Rank, int AugmentId, string Name, int Tier, double Popularity);
public sealed record AramMayhemRankings(string Patch, IReadOnlyList<MayhemChampionRanking> Champions,
    IReadOnlyList<MayhemAugmentRanking> Augments)
{
    public const string SourceUrl = "https://op.gg/zh-cn/lol/modes/aram-mayhem";

    /// <summary>读取页面已下发的排行榜；只解析 JSON，不执行站点脚本。</summary>
    public static AramMayhemRankings ParseHtml(string html)
    {
        JsonElement heroData = default, augmentData = default;
        MayhemPageJson.Visit(html, node =>
        {
            if (node.ValueKind != JsonValueKind.Object) return;
            if (node.TryGetProperty("champions", out var heroes) && heroes.ValueKind == JsonValueKind.Array && heroes.GetArrayLength() > 0 && heroes[0].ValueKind == JsonValueKind.Object &&
                heroes[0].TryGetProperty("rank", out _) && heroes[0].TryGetProperty("champion_id", out _)) heroData = heroes.Clone();
            if (node.TryGetProperty("data", out var augments) && augments.ValueKind == JsonValueKind.Array && augments.GetArrayLength() > 0 &&
                augments[0].ValueKind == JsonValueKind.Object && augments[0].TryGetProperty("performance", out _) && augments[0].TryGetProperty("popular", out _)) augmentData = augments.Clone();
        });
        if (heroData.ValueKind != JsonValueKind.Array || augmentData.ValueKind != JsonValueKind.Array)
            throw new JsonException("OP.GG 页面未包含完整的英雄与强化符文排行榜。");
        var version = Regex.Match(LcuJson.Text(heroData[0], "image_url"), @"/lol/(\d+\.\d+)\.\d+/", RegexOptions.None, TimeSpan.FromSeconds(1));
        if (!version.Success) throw new JsonException("无法确认 OP.GG 排行榜版本。");
        var champions = heroData.EnumerateArray().Select(x => new MayhemChampionRanking((int)LcuJson.Number(x, "rank"),
            (int)LcuJson.Number(x, "champion_id"), LcuJson.Text(x, "name"), (int)LcuJson.Number(x, "tier"), LcuJson.Text(x, "key"))).OrderBy(x => x.Rank).ToArray();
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
public sealed record MayhemSelectionSnapshot(IReadOnlyList<RosterMember> Roster, bool IsAwaitingChampion)
{
    public int QueueId { get; init; }
    public string Position { get; init; } = "";
    public IReadOnlyList<int> EnemyChampionIds { get; init; } = [];
    public IReadOnlyList<int> BannedChampionIds { get; init; } = [];
    public bool IsMayhemSelection { get; init; }
    public int ChampionId { get; init; }
}

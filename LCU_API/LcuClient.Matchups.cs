using System.Text.Json;

namespace LCU_API;

public sealed record MatchupSample(int ChampionId, int Games, int Wins, double? LaneKills)
{
    public double WinRate => 100d * Wins / Games;
}

public sealed record ChampionMatchups(string Patch, MatchupSample[] Samples, DateTimeOffset CheckedAt);

public sealed partial class LcuClient
{
    private readonly Dictionary<(int Champion, string Position, string Tier, string Patch, int Opponent), ChampionMatchups> _matchups = [];

    /// <summary>列表胜场属于查询英雄，详情胜场属于各行英雄。详情必须固定到已展示的列表补丁。</summary>
    public async Task<ChampionMatchups> GetMatchupsAsync(int champion, string position, string tier, CancellationToken token,
        int opponent = 0, string patch = "", bool force = false)
    {
        if (champion <= 0 || opponent < 0 || opponent == champion ||
            position is not ("top" or "jungle" or "mid" or "adc" or "support") ||
            tier is not ("gold_plus" or "platinum_plus" or "emerald_plus" or "diamond_plus" or "master_plus" or "all") ||
            (opponent > 0 ? !ValidPatch(patch) : patch.Length != 0))
        {
            throw new ArgumentException("请核对对位英雄、分路、段位和版本。");
        }
        token.ThrowIfCancellationRequested();
        // 仅在同一客户端连接内复用成功响应，切换查询维度不混用；过期或失败时不沿用旧排行。
        var key = (champion, position, tier, patch, opponent);
        if (!force && _matchups.TryGetValue(key, out var cached) &&
            cached.CheckedAt <= DateTimeOffset.UtcNow && DateTimeOffset.UtcNow - cached.CheckedAt < TimeSpan.FromMinutes(30))
        {
            return cached;
        }
        _matchups.Remove(key);
        var suffix = opponent > 0 ? $"/{opponent}?tier={tier}&version={patch}" : $"?tier={tier}";
        var url = $"https://lol-api-champion.op.gg/api/global/champions/ranked/{champion}/{position}/counters{suffix}";
        using var response = await _resourceClient.GetAsync(url, token);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var version = LcuJson.Text(LcuJson.Get(document.RootElement, "meta"), "version");
        var rows = LcuJson.Get(document.RootElement, "data");
        if (!ValidPatch(version) || opponent > 0 && version != patch || rows.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("对位数据版本或结构不匹配。");
        }
        var samples = new List<MatchupSample>();
        foreach (var row in rows.EnumerateArray())
        {
            if (LcuJson.Get(row, "version").ValueKind != JsonValueKind.Undefined && LcuJson.Text(row, "version") != version)
            {
                throw new JsonException("对位样本版本不一致。");
            }
            var id = LcuJson.OptionalStat(row, "champion_id");
            var play = LcuJson.OptionalStat(row, "play");
            var win = LcuJson.OptionalStat(row, "win");
            if (id is not > 0 || play is not > 0 || win is null || win > play ||
                (opponent == 0 ? id == champion : id != champion && id != opponent))
            {
                continue;
            }
            var kills = LcuJson.Get(row, "lane_kill");
            double? laneKills = position != "jungle" && kills.ValueKind == JsonValueKind.Number &&
                kills.TryGetDouble(out var value) && double.IsFinite(value) && value >= 0 ? value : null;
            samples.Add(new MatchupSample(id.Value, play.Value, win.Value, laneKills));
        }
        token.ThrowIfCancellationRequested();
        var unique = samples.GroupBy(s => s.ChampionId).Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
        var result = new ChampionMatchups(version, unique, DateTimeOffset.UtcNow);
        if (unique.Length > 0 && (opponent == 0 || unique.Length == 2))
        {
            _matchups[key] = result;
        }
        return result;
    }

    private static bool ValidPatch(string version)
    {
        var parts = version.Split('.');
        return parts.Length == 2 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit));
    }

    /// <summary>只使用客户端明确允许选取的英雄，接口缺失时不推断所有权。</summary>
    public async Task<HashSet<int>?> GetPickableChampionsAsync(CancellationToken token)
    {
        var data = await ReadAsync("/lol-champ-select/v1/pickable-champion-ids", "读取可选英雄", token, allowMissing: true);
        if (data is not { ValueKind: JsonValueKind.Array } ids)
        {
            return null;
        }
        return ids.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out var id) && id > 0)
            .Select(x => x.GetInt32()).ToHashSet();
    }
}

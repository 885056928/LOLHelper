using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LCU_API;

public sealed record GuideRow(string Label, string Category, int[] Ids, string Sample);
public sealed record ChampionBuild(string Patch, IReadOnlyList<GuideRow> Rows, string SkillOrder);
public sealed record AramBalance(string Patch, string Adjustments);

public sealed partial class LcuClient
{
    private IReadOnlyDictionary<int, AramBalance>? _aramBalance;

    /// <summary>只发送公开的英雄编号、模式、分路和分段。客户端凭据及玩家身份不参与推荐。</summary>
    public async Task<ChampionBuild> GetChampionBuildAsync(int championId, string lane, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(championId);
        if (lane is not ("top" or "jungle" or "mid" or "adc" or "support" or "none"))
        {
            throw new ArgumentException("未指定有效分路。", nameof(lane));
        }
        var path = lane == "none" ? $"aram/{championId}/none?tier=all" : $"ranked/{championId}/{lane}?tier=gold_plus";
        using var response = await _resourceClient.GetAsync("https://lol-api-champion.op.gg/api/global/champions/" + path, token);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var root = document.RootElement;
        var data = LcuJson.Get(root, "data");
        var patch = LcuJson.Text(LcuJson.Get(root, "meta"), "version");
        if (LcuJson.Number(LcuJson.Get(data, "summary"), "id") != championId || !Version.TryParse(patch, out _))
        {
            throw new JsonException("推荐的英雄或版本不匹配。");
        }

        var rows = new List<GuideRow>();
        void AddRow(string label, string category, JsonElement build, string field = "ids")
        {
            // 起始装备及属性碎片允许重复，同一套符文的主系、副系和碎片不可分别拼接。
            var ids = LcuJson.Array(build, field);
            if (ids.Length == 0 || ids.Any(x => x.ValueKind != JsonValueKind.Number || !x.TryGetInt32(out var id) || id <= 0))
            {
                return;
            }
            var play = LcuJson.Number(build, "play");
            var win = LcuJson.OptionalStat(build, "win");
            var sample = $"{play:N0} 场";
            if (win.HasValue && win <= play)
            {
                sample += $"  ·  胜率 {100d * win.Value / play:0.#}%";
            }
            rows.Add(new GuideRow(label, category, ids.Select(x => x.GetInt32()).ToArray(), sample));
        }

        AddRow("召唤师技能", "summoner-spells", PopularBuild(data, "summoner_spells"));
        AddRow("出门装", "items", PopularBuild(data, "starter_items"));
        AddRow("核心装备", "items", PopularBuild(data, "core_items"));
        AddRow("鞋子", "items", PopularBuild(data, "boots"));
        var runes = PopularBuild(data, "runes");
        AddRow("主系符文", "runes", runes, "primary_rune_ids");
        AddRow("副系符文", "runes", runes, "secondary_rune_ids");
        AddRow("属性碎片", "runes", runes, "stat_mod_ids");
        var skills = LcuJson.Array(PopularBuild(data, "skills"), "order");
        var order = skills.Length > 0 && skills.All(x => x.ValueKind == JsonValueKind.String && x.GetString() is "Q" or "W" or "E" or "R")
            ? string.Join("  ", skills.Select(x => x.GetString())) : "暂无样本";
        if (rows.Count == 0)
        {
            throw new InvalidDataException("该分路暂无可用出装或符文样本。");
        }
        return new ChampionBuild(patch, rows, order);
    }

    private static JsonElement PopularBuild(JsonElement data, string category)
    {
        return LcuJson.Array(data, category).Where(x => LcuJson.Number(x, "play") > 0)
            .OrderByDescending(x => LcuJson.Number(x, "play")).FirstOrDefault();
    }

    /// <summary>极地大乱斗整表按客户端连接复用，避免每次交换英雄重新下载。</summary>
    public async Task<AramBalance?> GetAramBalanceAsync(int championId, CancellationToken token)
    {
        if (_aramBalance is null)
        {
            var html = await _resourceClient.GetStringAsync("https://www.aramonly.com/aram-changes/", token);
            var names = await _resourceClient.GetStringAsync(
                "https://raw.communitydragon.org/latest/plugins/rcp-be-lol-game-data/global/default/v1/champion-summary.json", token);
            using var document = JsonDocument.Parse(names);
            _aramBalance = ParseAramBalance(html, document.RootElement);
        }
        return _aramBalance.GetValueOrDefault(championId);
    }

    private static IReadOnlyDictionary<int, AramBalance> ParseAramBalance(string html, JsonElement champions)
    {
        string[] columns = ["Damage Done", "Damage Taken", "Healing Done", "Shielding", "Tenacity", "Ability Haste", "Attack Speed", "Energy Regen"];
        string[] labels = ["输出伤害", "受到伤害", "治疗", "护盾", "韧性", "技能急速", "攻速", "能量回复"];
        var timeout = TimeSpan.FromSeconds(1);
        var patch = Regex.Match(html, @"Patch\s+(?:<!-- -->)?(\d+\.\d+)", RegexOptions.NonBacktracking, timeout).Groups[1].Value;
        var headers = Regex.Matches(html.Replace("<!-- -->", ""), @"<th>([^<]+)</th>", RegexOptions.NonBacktracking, timeout)
            .Select(m => m.Groups[1].Value.Trim()).ToArray();
        // 上游若调整列顺序，宁可显示暂无数据，也不能把承伤修正显示为增伤。
        if (string.IsNullOrEmpty(patch) || headers.Length == 0 ||
            !headers[0].StartsWith("Champion", StringComparison.Ordinal) || !headers.Skip(1).SequenceEqual(columns))
        {
            throw new InvalidDataException("大乱斗调整表的列或版本发生变化。");
        }
        var byName = new Dictionary<string, AramBalance>();
        foreach (var row in html.Split("</tr>", StringSplitOptions.None))
        {
            var name = Regex.Match(row, @"/guide/[^""]+/"">([^<]+)</a></td>", RegexOptions.NonBacktracking, timeout);
            if (!name.Success)
            {
                continue;
            }
            var cells = Regex.Matches(row, @"<td[^>]*>([^<]*)</td>", RegexOptions.NonBacktracking, timeout)
                .Select(m => m.Groups[1].Value.Trim()).ToArray();
            if (cells.Length != labels.Length || cells.Any(value => !Regex.IsMatch(value, @"^(?:[+-]?\d{1,2}%?)?$")))
            {
                continue;
            }
            var changes = cells.Select((value, i) => value is "" or "0" or "0%" ? null : $"{labels[i]} {value}")
                .Where(x => x is not null).ToArray();
            byName[ChampionKey(WebUtility.HtmlDecode(name.Groups[1].Value))] =
                new AramBalance(patch, changes.Length == 0 ? "表内无数值调整" : string.Join("    ", changes));
        }
        var result = new Dictionary<int, AramBalance>();
        foreach (var champion in champions.EnumerateArray())
        {
            var id = (int)LcuJson.Number(champion, "id");
            if (id > 0 && (byName.TryGetValue(ChampionKey(LcuJson.Text(champion, "name")), out var balance) ||
                byName.TryGetValue(ChampionKey(LcuJson.Text(champion, "alias")), out balance)))
            {
                result[id] = balance;
            }
        }
        if (result.Count == 0)
        {
            throw new InvalidDataException("未匹配到大乱斗英雄。");
        }
        return result;
    }

    private static string ChampionKey(string name)
    {
        return new string(name.Where(char.IsAsciiLetter).ToArray()).ToLowerInvariant();
    }
}

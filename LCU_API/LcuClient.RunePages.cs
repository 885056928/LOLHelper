using System.Net.Http.Json;
using System.Text.Json;

namespace LCU_API;

public sealed partial class LcuClient
{
    private const string AssistantPage = "英雄联盟助手 · 推荐";
    private const string PagePath = "/lol-perks/v1/pages";
    private const string ActivePagePath = "/lol-perks/v1/currentpage";
    private sealed record RunePage(int Id, string Name, bool Editable, bool Temporary, int Order, RuneSetup Setup);
    private sealed record RuneBackup(string Owner, int PageId, RunePage? Previous, int ActiveId, RuneSetup Applied, bool Restored);

    /// <summary>仅由用户手动触发。只创建专页或更新本机已确认归属的专页，绝不借用普通用户页。</summary>
    public async Task<string> ApplyRunesAsync(PlayerProfile owner, MayhemSelectionSnapshot expected, string patch,
        RuneSetup setup, string backupPath, CancellationToken token)
    {
        var version = Version.Parse((await GetGameVersionAsync(token)).Split('+')[0]);
        if (expected.ChampionId <= 0 || expected.QueueId <= 0 || patch != $"{version.Major}.{version.Minor}")
        {
            throw new InvalidOperationException("推荐与当前游戏版本或英雄不匹配，保留只读推荐。");
        }
        await ValidateRunesAsync(setup, token);
        var backup = await ReadBackupAsync(backupPath, owner.Puuid, token);
        var pages = await ReadPagesAsync(token);
        var active = await ActivePageIdAsync(token);
        var targets = pages.Where(p => p.Name == AssistantPage).ToArray();
        var page = targets.FirstOrDefault();
        if (targets.Length > 1 || page is not null && (page.Id <= 0 || page.Id != backup?.PageId || !page.Editable || page.Temporary))
        {
            throw new InvalidOperationException("专页重名、不可编辑或无法确认归属，请在客户端检查，未覆盖已有页面。");
        }
        if (page is null)
        {
            var inventory = await ReadAsync("/lol-perks/v1/inventory", "检查符文页容量", token);
            var capacity = LcuJson.OptionalStat(inventory!.Value, "ownedPageCount");
            if (capacity is null || pages.Count(p => p.Editable && !p.Temporary) >= capacity)
            {
                throw new InvalidOperationException("没有可确认的空余符文页，仅展示推荐。");
            }
        }
        else
        {
            if (SameRunes(page.Setup, setup) && active == page.Id)
            {
                return "助手专页已使用这套符文，未重复写入。";
            }
            await ValidateRunesAsync(page.Setup, token);
        }

        var snapshot = new RuneBackup(owner.Puuid, page?.Id ?? 0, page, active, setup, false);
        await CheckSelectionAsync(owner, expected, token);
        await CheckRuneTargetAsync(page, active, token);
        // 写入前原子落盘，备份失败时不发出请求。失败或超时后不自动重放写操作。
        await SaveBackupAsync(backupPath, snapshot, token);
        var result = await WriteRunePageAsync(page, setup, token, backup, backupPath);
        if (page is null)
        {
            snapshot = snapshot with { PageId = result.Id };
            await SaveBackupAsync(backupPath, snapshot, token);
        }
        if (await ActivePageIdAsync(token) != result.Id)
        {
            throw new InvalidOperationException("专页内容已更新，未确认启用，请在客户端检查。");
        }
        return "已应用至助手专页，可恢复上次配置。";
    }

    /// <summary>恢复专页原内容与之前的活动页；首次创建后只切回原页面，不删除客户端数据。</summary>
    public async Task<string> RestoreRunesAsync(PlayerProfile owner, MayhemSelectionSnapshot expected,
        string backupPath, CancellationToken token)
    {
        var backup = await ReadBackupAsync(backupPath, owner.Puuid, token);
        if (backup is null || backup.Restored || backup.ActiveId <= 0)
        {
            throw new InvalidOperationException("当前账号没有可恢复的上次配置。");
        }
        var pages = await ReadPagesAsync(token);
        var page = pages.SingleOrDefault(p => p.Name == AssistantPage);
        if (page is null || !page.Editable || page.Temporary || backup.PageId > 0 && backup.PageId != page.Id ||
            !pages.Any(p => p.Id == backup.ActiveId) || await ActivePageIdAsync(token) != page.Id)
        {
            throw new InvalidOperationException("专页或活动页已变化，停止恢复以保护客户端修改。");
        }
        if (backup.Previous is { } previous)
        {
            if (page.Id != previous.Id)
            {
                throw new InvalidOperationException("符文页编号已变化，无法恢复。");
            }
            if (!SameRunes(page.Setup, previous.Setup))
            {
                if (!SameRunes(page.Setup, backup.Applied))
                {
                    throw new InvalidOperationException("专页已被手动修改，停止恢复。");
                }
                await ValidateRunesAsync(previous.Setup, token);
                await CheckSelectionAsync(owner, expected, token);
                await CheckRuneTargetAsync(page, page.Id, token);
                page = await WriteRunePageAsync(page, previous.Setup, token);
            }
        }
        else if (!SameRunes(page.Setup, backup.Applied))
        {
            throw new InvalidOperationException("新建专页已变化，停止恢复。");
        }
        if (backup.ActiveId != page.Id)
        {
            await CheckSelectionAsync(owner, expected, token);
            await CheckRuneTargetAsync(page, page.Id, token);
            using var response = await _client.PutAsJsonAsync(ActivePagePath, backup.ActiveId, token);
            if (!response.IsSuccessStatusCode || await ActivePageIdAsync(token) != backup.ActiveId)
            {
                throw new InvalidOperationException("未能确认切回原符文页，请在客户端检查。");
            }
        }
        await SaveBackupAsync(backupPath, backup with { PageId = page.Id, Restored = true }, token);
        return "已恢复上次配置并切回原符文页。";
    }

    private async Task CheckRuneTargetAsync(RunePage? expected, int activeId, CancellationToken token)
    {
        // 获取资料和核对选人期间，玩家可能在客户端切页、改名或修改符文，提交前再次核对。
        var pages = await ReadPagesAsync(token);
        var targets = pages.Where(p => p.Name == AssistantPage).ToArray();
        var current = targets.FirstOrDefault();
        if (targets.Length > 1 || expected?.Id != current?.Id ||
            expected is not null && current is not null && (!current.Editable || current.Temporary ||
                current.Order != expected.Order || !SameRunes(expected.Setup, current.Setup)) ||
            await ActivePageIdAsync(token) != activeId)
        {
            throw new InvalidOperationException("客户端符文页已变化，本次操作已停止。");
        }
    }

    private async Task CheckSelectionAsync(PlayerProfile owner, MayhemSelectionSnapshot expected, CancellationToken token)
    {
        var current = await GetCurrentProfileAsync(token);
        if (string.IsNullOrWhiteSpace(owner.Puuid) || current.Puuid != owner.Puuid || await GetPhaseAsync(token) != "ChampSelect")
        {
            throw new InvalidOperationException("账号或选人阶段已变化，停止写入。");
        }
        var latest = await GetMayhemSelectionAsync(current, token);
        if (latest.QueueId <= 0 || latest.QueueId != expected.QueueId || latest.ChampionId != expected.ChampionId ||
            latest.Position != expected.Position)
        {
            throw new InvalidOperationException("模式、英雄或分路已变化，请重新确认。");
        }
    }

    private async Task ValidateRunesAsync(RuneSetup setup, CancellationToken token)
    {
        var root = await ReadAsync("/lol-game-data/assets/v1/perkstyles.json", "核对客户端符文槽位", token);
        var styles = LcuJson.Array(root!.Value, "styles");
        JsonElement[] Slots(int style)
        {
            return LcuJson.Array(styles.FirstOrDefault(s => LcuJson.Number(s, "id") == style), "slots");
        }
        static bool Fits(JsonElement slot, int id)
        {
            return id > 0 && LcuJson.Array(slot, "perks").Any(p => p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var value) && value == id);
        }
        var primary = Slots(setup.PrimaryStyleId);
        var secondary = Slots(setup.SubStyleId);
        var ids = setup.Perks;
        // 两枚副系不能来自同一排，碎片可重复但每一枚都必须属于对应槽位。
        if (ids is not { Length: 9 } || setup.PrimaryStyleId == setup.SubStyleId || primary.Length != 7 || secondary.Length < 4 ||
            !Enumerable.Range(0, 4).All(i => Fits(primary[i], ids[i])) ||
            !Enumerable.Range(4, 3).All(i => Fits(primary[i], ids[i + 2])) ||
            !Enumerable.Range(1, 3).Any(i => Fits(secondary[i], ids[4]) &&
                Enumerable.Range(1, 3).Any(j => j != i && Fits(secondary[j], ids[5]))))
        {
            throw new InvalidOperationException("符文组合未通过当前客户端槽位校验，保留只读推荐。");
        }
    }

    private async Task<int> ActivePageIdAsync(CancellationToken token)
    {
        var data = await ReadAsync(ActivePagePath, "读取当前符文页", token);
        if (LcuJson.OptionalStat(data!.Value, "id") is not int id || id <= 0)
        {
            throw new InvalidOperationException("无法确认当前符文页。");
        }
        return id;
    }

    private async Task<RunePage[]> ReadPagesAsync(CancellationToken token)
    {
        var root = await ReadAsync(PagePath, "读取符文页", token);
        if (root is not { ValueKind: JsonValueKind.Array } pages)
        {
            throw new InvalidOperationException("符文页列表不可用。");
        }
        return pages.EnumerateArray().Select(p => new RunePage(
            LcuJson.OptionalStat(p, "id") ?? 0, LcuJson.Text(p, "name"),
            LcuJson.Get(p, "isEditable").ValueKind == JsonValueKind.True,
            LcuJson.Get(p, "isTemporary").ValueKind == JsonValueKind.True, LcuJson.OptionalStat(p, "order") ?? 0,
            new RuneSetup(LcuJson.OptionalStat(p, "primaryStyleId") ?? 0, LcuJson.OptionalStat(p, "subStyleId") ?? 0,
                LcuJson.Array(p, "selectedPerkIds").Select(x => x.GetInt32()).ToArray()))).ToArray();
    }

    private async Task<RunePage> WriteRunePageAsync(RunePage? page, RuneSetup setup, CancellationToken token,
        RuneBackup? lastBackup = null, string? backupPath = null)
    {
        var body = new Dictionary<string, object>
        {
            ["name"] = AssistantPage, ["isTemporary"] = false, ["current"] = true,
            ["primaryStyleId"] = setup.PrimaryStyleId, ["subStyleId"] = setup.SubStyleId,
            ["selectedPerkIds"] = setup.Perks
        };
        if (page is not null)
        {
            body["order"] = page.Order;
        }
        using var response = page is null ? await _client.PostAsJsonAsync(PagePath, body, token)
            : await _client.PutAsJsonAsync($"{PagePath}/{page.Id}", body, token);
        if (!response.IsSuccessStatusCode)
        {
            // 仅在写请求被明确拒绝时恢复上一轮备份。超时或回读失败时仍保留写前快照。
            if (lastBackup is not null && backupPath is not null && (int)response.StatusCode is >= 400 and < 500)
            {
                await SaveBackupAsync(backupPath, lastBackup, CancellationToken.None);
            }
            throw new LcuApiException(response.StatusCode, "写入助手符文页");
        }
        var expectedId = page?.Id;
        if (page is null)
        {
            using var created = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            expectedId = LcuJson.OptionalStat(created.RootElement, "id");
        }
        var saved = (await ReadPagesAsync(token)).SingleOrDefault(p => p.Name == AssistantPage);
        if (saved is null || saved.Id <= 0 || !saved.Editable || saved.Temporary || saved.Id != expectedId ||
            !SameRunes(saved.Setup, setup))
        {
            throw new InvalidOperationException("未能核实写入结果，请在客户端检查。");
        }
        return saved;
    }

    private static bool SameRunes(RuneSetup first, RuneSetup second)
    {
        return first.PrimaryStyleId == second.PrimaryStyleId && first.SubStyleId == second.SubStyleId &&
            first.Perks.SequenceEqual(second.Perks);
    }

    private static async Task<RuneBackup?> ReadBackupAsync(string path, string owner, CancellationToken token)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        var backup = JsonSerializer.Deserialize<RuneBackup>(await File.ReadAllTextAsync(path, token));
        if (backup is null || backup.Owner != owner || backup.Applied?.Perks is not { Length: 9 })
        {
            throw new InvalidOperationException("符文备份无效或账号不匹配。");
        }
        return backup;
    }

    private static async Task SaveBackupAsync(string path, RuneBackup backup, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(backup), token);
            File.Move(temporary, path, true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

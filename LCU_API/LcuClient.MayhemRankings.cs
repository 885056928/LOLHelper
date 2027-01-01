using System.Text;
using System.Text.Json;

namespace LCU_API;

public sealed partial class LcuClient
{
    public static string MayhemRankingDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOLHelper", "Rankings");
    private sealed record MayhemRankingCache(string CheckedForPatch, DateTimeOffset CheckedAt, AramMayhemRankings Rankings);

    /// <summary>读取当前对局队列；过渡阶段会话未就绪时返回0，不猜测游戏模式。</summary>
    public async Task<int> GetCurrentQueueIdAsync(CancellationToken token = default)
    {
        var game = await ReadAsync("/lol-gameflow/v1/session", "读取当前队列", token, allowMissing: true);
        return game is null ? 0 : (int)LcuJson.Number(LcuJson.Get(LcuJson.Get(game.Value, "gameData"), "queue"), "id");
    }

    /// <summary>选人名单与本人选择来自同一份会话；模式必须由当前对局队列确认，不能靠窗口标题推断。</summary>
    public async Task<MayhemSelectionSnapshot> GetMayhemSelectionAsync(PlayerProfile self, CancellationToken token = default)
    {
        var session = await ReadAsync("/lol-champ-select/v1/session", "读取英雄选择", token, allowMissing: true);
        if (session is null) return new([], false);
        var roster = LcuJson.ParseRoster(session.Value, "ChampSelect", self.Puuid, self.SummonerId);
        JsonElement? game;
        try
        {
            game = await ReadAsync("/lol-gameflow/v1/session", "读取当前队列", token, allowMissing: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            // 排行辅助不能因暂时读不到模式而清空既有队友分析或重建客户端连接。
            token.ThrowIfCancellationRequested();
            System.Diagnostics.Debug.WriteLine("海克斯模式确认失败：" + ex.GetType().Name);
            return new(roster, false);
        }
        var queue = game is null ? 0 : LcuJson.Number(LcuJson.Get(LcuJson.Get(game.Value, "gameData"), "queue"), "id");
        var localCell = LcuJson.Get(session.Value, "localPlayerCellId");
        var team = LcuJson.Get(session.Value, "myTeam");
        // 匿名选人也有 cellId；不能使用可隐藏的玩家身份判断本人，更不能把缺失会话当成未选英雄。
        var selfMember = localCell.ValueKind == JsonValueKind.Number && team.ValueKind == JsonValueKind.Array
            ? team.EnumerateArray().FirstOrDefault(x => LcuJson.OptionalStat(x, "cellId") == localCell.GetInt32()) : default;
        var championId = (int)LcuJson.Number(selfMember, "championId");
        var mayhem = queue == 2400 && LcuJson.Get(selfMember, "championId").ValueKind == JsonValueKind.Number && championId >= 0;
        return new(roster, mayhem && championId == 0)
        {
            IsMayhemSelection = mayhem,
            ChampionId = championId,
            QueueId = (int)queue,
            Position = LcuJson.Text(selfMember, "assignedPosition"),
            // 选人时仅使用当前会话公开的英雄编号，不读取对方身份或补全隐藏名单。
            EnemyChampionIds = LcuJson.Array(session.Value, "theirTeam")
                .Select(p => LcuJson.OptionalStat(p, "championId") ?? 0).Where(id => id > 0).ToArray(),
            BannedChampionIds = BannedChampions(session.Value)
        };
    }

    private static int[] BannedChampions(JsonElement session)
    {
        var bans = LcuJson.Get(session, "bans");
        var ids = LcuJson.Array(bans, "myTeamBans").Concat(LcuJson.Array(bans, "theirTeamBans"))
            .Where(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var id) && id > 0)
            .Select(v => v.GetInt32()).ToHashSet();
        foreach (var group in LcuJson.Array(session, "actions").Where(g => g.ValueKind == JsonValueKind.Array))
        {
            foreach (var action in group.EnumerateArray())
            {
                if (LcuJson.Text(action, "type") == "ban" && LcuJson.Get(action, "completed").ValueKind == JsonValueKind.True &&
                    LcuJson.OptionalStat(action, "championId") is int id && id > 0)
                {
                    ids.Add(id);
                }
            }
        }
        return ids.Order().ToArray();
    }

    /// <summary>每个游戏版本至多每日联网检查一次；网络失败保留旧榜并明确标记，绝不把旧数据记成更新成功。</summary>
    public async Task<MayhemRankingResult> GetMayhemRankingsAsync(string gameVersion, string directory, bool force = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var version = Version.Parse(gameVersion.Split('+')[0]);
        var patch = $"{version.Major}.{version.Minor}";
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "aram-mayhem.json");
        MayhemRankingCache? cached = null;
        try
        {
            if (File.Exists(path))
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                cached = await JsonSerializer.DeserializeAsync<MayhemRankingCache>(file, cancellationToken: token);
                if (cached?.Rankings is not { Champions.Count: > 0, Augments.Count: > 0 } || string.IsNullOrWhiteSpace(cached.Rankings.Patch)) cached = null;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine("海克斯排行榜缓存不可用：" + ex.GetType().Name);
        }
        if (!force && cached is not null && cached.Rankings.Champions.All(x => !string.IsNullOrWhiteSpace(x.Key)) && cached.CheckedForPatch == patch && cached.CheckedAt <= DateTimeOffset.UtcNow &&
            DateTimeOffset.UtcNow - cached.CheckedAt < TimeSpan.FromDays(1))
            return new(cached.Rankings, cached.CheckedAt, false, "使用今日已检查的排行榜");
        try
        {
            var html = Encoding.UTF8.GetString(await ReadPublicIconAsync(AramMayhemRankings.SourceUrl, token));
            var rankings = AramMayhemRankings.ParseHtml(html);
            var record = new MayhemRankingCache(patch, DateTimeOffset.UtcNow, rankings);
            var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(record), token);
                token.ThrowIfCancellationRequested();
                File.Move(pending, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(pending)) File.Delete(pending);
            }
            return new(rankings, record.CheckedAt, false, "已从 OP.GG 更新排行榜");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            if (cached is null) throw;
            return new(cached.Rankings, cached.CheckedAt, true, "更新失败，显示上次缓存：" + ex.Message);
        }
    }
}

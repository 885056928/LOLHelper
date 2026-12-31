using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LCU_API;

/// <summary>按登录账号隔离战绩和本地备注，不保存连接、令牌或原始客户端响应。</summary>
public sealed partial class MatchHistoryDatabase(string? file = null)
{
    private readonly string _file = file ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LOLHelper", "Database", "LOLHelper.db");
    private static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };
    private const int ProbeEndIndex = 4;
    private const int RecentLimit = 15;
    private volatile bool _initialized;

    public string? Warning { get; private set; }

    public Task<PlayerProfile?> ReadLastProfileAsync(CancellationToken token) =>
        AccessAsync<PlayerProfile?>(connection =>
        {
            // 队伍数据通常最后写入，不能用最后一位查询过的玩家充当登录账号。
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT p.Profile FROM Players p JOIN SyncRecords s USING (Owner, Player)
                WHERE p.Owner=p.Player ORDER BY s.CheckedAt DESC LIMIT 1
                """;
            return command.ExecuteScalar() is string value ? Decode<PlayerProfile>(value) : null;
        }, null, token);

    public Task<IReadOnlyList<MatchRecord>> ReadHistoryAsync(PlayerProfile owner, PlayerProfile player, CancellationToken token) =>
        AccessAsync<IReadOnlyList<MatchRecord>>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT m.Record, p.Delta FROM PlayerMatches m
                LEFT JOIN LeaguePoints p ON m.Owner=m.Player AND p.Owner=m.Owner AND p.GameId=m.GameId
                WHERE m.Owner=$owner AND m.Player=$player
                ORDER BY m.Started DESC, m.GameId DESC LIMIT $limit
                """;
            command.Parameters.AddWithValue("$owner", owner.Puuid);
            command.Parameters.AddWithValue("$player", player.Puuid);
            command.Parameters.AddWithValue("$limit", owner.Puuid == player.Puuid ? -1 : RecentLimit);
            using var reader = command.ExecuteReader();
            var records = new List<MatchRecord>();
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var match = Decode<MatchRecord>(reader.GetString(0));
                records.Add(reader.IsDBNull(1) ? match : match with { LeaguePointsDelta = reader.GetInt32(1) });
            }
            return records;
        }, [], token);

    /// <summary>已有列表先检查最新五局。与上次记录没有交集时，按客户端原有范围补齐。</summary>
    public async Task<IReadOnlyList<MatchRecord>> SyncAsync(LcuClient api, PlayerProfile owner, PlayerProfile player,
        IReadOnlyList<MatchRecord> cached, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.Puuid);
        ArgumentException.ThrowIfNullOrWhiteSpace(player.Puuid);
        var personal = owner.Puuid == player.Puuid;
        IReadOnlyList<MatchRecord> incoming;
        try
        {
            incoming = cached.Count > 0
                ? await api.ReadHistoryRangeAsync(player, ProbeEndIndex, !personal, token)
                : [];
            if (cached.Count == 0 || incoming.Count > 0 && !incoming.Any(x => x.GameId == cached[0].GameId))
                incoming = personal ? await api.GetPersonalHistoryAsync(player, token) : await api.GetHistoryAsync(player, token);
            if (incoming.Any(x => x.GameId <= 0)) throw new JsonException("战绩缺少有效对局编号。");
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is LcuApiException or HttpRequestException or JsonException or OperationCanceledException)
        {
            await SaveHistoryAsync(owner, player, [], "failed", token);
            throw;
        }

        // 结算摘要往往先于完整列表到达，旧编号也可能补回本局强化或版本。
        var records = cached.ToDictionary(x => x.GameId);
        var changes = new Dictionary<long, MatchRecord>();
        foreach (var item in incoming)
        {
            var updated = item;
            if (records.TryGetValue(item.GameId, out var existing))
            {
                updated = existing.CompleteFrom(item);
                if (updated == existing)
                {
                    continue;
                }
            }
            records[item.GameId] = updated;
            changes[item.GameId] = updated;
        }
        var added = changes.Values.ToArray();
        // 写入曾失败时，内存中的对局可能尚未落盘。恢复后用主键去重补写，避免增量检查跳过它们。
        var pending = Warning is null ? added : added.Concat(cached).ToArray();
        if (await SaveHistoryAsync(owner, player, pending, incoming.Count == 0 ? "empty" : "ok", token) && personal)
        {
            Warning = null;
        }
        token.ThrowIfCancellationRequested();
        if (added.Length == 0)
        {
            return cached;
        }
        var merged = records.Values.OrderByDescending(x => x.StartedAt).ThenByDescending(x => x.GameId);
        return (personal ? merged : merged.Take(RecentLimit)).ToArray();
    }

    // 胜点和战绩到达顺序不固定，独立按账号及场次保存，增量同步不用重写原始战绩。
    public Task<bool> SaveLeaguePointsAsync(PlayerProfile owner, long gameId, int delta, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.Puuid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(gameId);
        return AccessAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO LeaguePoints VALUES ($owner,$game,$delta) ON CONFLICT(Owner,GameId) DO NOTHING";
            command.Parameters.AddWithValue("$owner", owner.Puuid);
            command.Parameters.AddWithValue("$game", gameId);
            command.Parameters.AddWithValue("$delta", delta);
            command.ExecuteNonQuery();
            return true;
        }, false, token);
    }

    public Task<bool> SaveReportMatchAsync(PlayerProfile owner, MatchRecord match, CancellationToken token)
    {
        return SaveHistoryAsync(owner, owner, [match], "ok", token);
    }

    private Task<bool> SaveHistoryAsync(PlayerProfile owner, PlayerProfile player, MatchRecord[] added, string status, CancellationToken token)
    {
        return AccessAsync(connection =>
        {
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$owner", owner.Puuid);
            command.Parameters.AddWithValue("$player", player.Puuid);
            command.CommandText = """
                INSERT INTO Players VALUES ($owner,$player,$profile)
                ON CONFLICT(Owner,Player) DO UPDATE SET Profile=excluded.Profile WHERE Profile<>excluded.Profile;
                INSERT INTO SyncRecords VALUES ($owner,$player,$time,$status)
                ON CONFLICT(Owner,Player) DO UPDATE SET CheckedAt=excluded.CheckedAt, Status=excluded.Status;
                """;
            command.Parameters.AddWithValue("$profile", JsonSerializer.Serialize(player, Json));
            command.Parameters.AddWithValue("$time", DateTime.UtcNow.Ticks);
            command.Parameters.AddWithValue("$status", status);
            command.ExecuteNonQuery();
            foreach (var match in added)
            {
                token.ThrowIfCancellationRequested();
                command.Parameters.Clear();
                command.Parameters.AddWithValue("$owner", owner.Puuid);
                command.Parameters.AddWithValue("$player", player.Puuid);
                WriteMatch(command, match, false);
            }
            token.ThrowIfCancellationRequested();
            transaction.Commit();
            return true;
        }, false, token);
    }

    private static void WriteMatch(SqliteCommand command, MatchRecord match, bool existingOnly)
    {
        // 在写事务内重新比较，防止详情刷新、战报与列表的旧快照相互覆盖。
        command.Parameters.AddWithValue("$id", match.GameId);
        command.CommandText = "SELECT Record FROM PlayerMatches WHERE Owner=$owner AND Player=$player AND GameId=$id";
        var saved = command.ExecuteScalar() as string;
        if (saved is not null)
        {
            var previous = Decode<MatchRecord>(saved);
            match = previous.CompleteFrom(match);
            if (match == previous)
            {
                return;
            }
        }
        else if (existingOnly)
        {
            return;
        }
        command.CommandText = """
            INSERT INTO Matches VALUES ($owner,$id,$queue,$duration)
            ON CONFLICT(Owner,GameId) DO UPDATE SET Duration=excluded.Duration WHERE Duration<=0 AND excluded.Duration>0;
            INSERT INTO PlayerMatches VALUES ($owner,$player,$id,$started,$record)
            ON CONFLICT(Owner,Player,GameId) DO UPDATE SET Started=excluded.Started,Record=excluded.Record;
            """;
        command.Parameters.AddWithValue("$queue", match.QueueId);
        command.Parameters.AddWithValue("$duration", match.DurationSeconds);
        command.Parameters.AddWithValue("$started", match.StartedAt.UtcTicks);
        command.Parameters.AddWithValue("$record", JsonSerializer.Serialize(match, Json));
        command.ExecuteNonQuery();
    }

    /// <summary>离线时不提供读取委托。详情按账号保存，避免不同玩家看到相同的本人标记。</summary>
    public async Task<MatchDetails?> GetDetailsAsync(PlayerProfile owner, long gameId,
        Func<CancellationToken, Task<MatchDetails>>? fetch, CancellationToken token, bool refresh = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.Puuid);
        if (!refresh || fetch is null)
        {
            var saved = await ReadDetailsAsync(owner, gameId, token);
            if (saved is not null || fetch is null)
            {
                return saved;
            }
        }
        token.ThrowIfCancellationRequested();
        var details = await fetch(token);
        if (details.GameId != gameId)
        {
            throw new JsonException("对局编号不一致。");
        }
        token.ThrowIfCancellationRequested();
        return await SaveDetailsAsync(owner, details, token);
    }

    private Task<MatchDetails?> ReadDetailsAsync(PlayerProfile owner, long gameId, CancellationToken token)
    {
        return AccessAsync<MatchDetails?>(connection =>
        {
            using var command = connection.CreateCommand();
            command.Parameters.AddWithValue("$owner", owner.Puuid);
            command.Parameters.AddWithValue("$id", gameId);
            var players = ReadParticipants(command, token);
            return players.Count == 0 ? null : new MatchDetails(gameId, players);
        }, null, token);
    }

    private static List<MatchPlayer> ReadParticipants(SqliteCommand command, CancellationToken token)
    {
        command.CommandText = "SELECT Data FROM MatchParticipants WHERE Owner=$owner AND GameId=$id ORDER BY Slot";
        using var reader = command.ExecuteReader();
        var players = new List<MatchPlayer>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            players.Add(Decode<MatchPlayer>(reader.GetString(0)));
        }
        return players;
    }

    private Task<MatchDetails> SaveDetailsAsync(PlayerProfile owner, MatchDetails details, CancellationToken token)
    {
        return AccessAsync(connection =>
        {
            // 整局一次提交，快速切换选择时不能留下半份全员详情。
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$owner", owner.Puuid);
            command.Parameters.AddWithValue("$id", details.GameId);
            // 事务内比较同一场的最新快照，防止两个窗口先后刷新时，较晚返回的残缺名单覆盖完整名单。
            // 不固定人数，兼容非 5v5 和旧库中没有 PUUID 的记录。
            var previous = ReadParticipants(command, token);
            if (IsIncomplete(previous, details.Players))
            {
                return new MatchDetails(details.GameId, previous)
                {
                    RefreshNotice = "本次详情不完整，已保留本地记录。"
                };
            }
            if (details.Players.Count == 0)
            {
                return details;
            }
            command.CommandText = "DELETE FROM MatchParticipants WHERE Owner=$owner AND GameId=$id";
            command.ExecuteNonQuery();
            command.CommandText = "INSERT INTO MatchParticipants VALUES ($owner,$id,$slot,$data)";
            var slot = command.Parameters.Add("$slot", SqliteType.Integer);
            var data = command.Parameters.Add("$data", SqliteType.Text);
            for (var i = 0; i < details.Players.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                slot.Value = i;
                data.Value = JsonSerializer.Serialize(details.Players[i], Json);
                command.ExecuteNonQuery();
            }
            if (details.PersonalRecord(owner.Puuid) is { } personal)
            {
                command.Parameters.Clear();
                command.Parameters.AddWithValue("$owner", owner.Puuid);
                command.Parameters.AddWithValue("$player", owner.Puuid);
                WriteMatch(command, personal, true);
            }
            token.ThrowIfCancellationRequested();
            transaction.Commit();
            return details;
        }, details, token);
    }

    private static bool IsIncomplete(List<MatchPlayer> previous, IReadOnlyList<MatchPlayer> incoming)
    {
        if (incoming.Count < previous.Count || previous.Any(p => p.IsSelf) && !incoming.Any(p => p.IsSelf) ||
            previous.Count(p => p.GoldEarned.HasValue) > incoming.Count(p => p.GoldEarned.HasValue) ||
            previous.Count(p => p.DamageToChampions.HasValue) > incoming.Count(p => p.DamageToChampions.HasValue))
        {
            return true;
        }
        // 旧记录没有可靠的个人标识时仅比较整局数据，不能按显示名或列表顺序猜测身份。
        foreach (var team in previous.Where(p => p.TeamId > 0).GroupBy(p => p.TeamId))
        {
            if (incoming.Count(p => p.TeamId == team.Key) < team.Count())
            {
                return true;
            }
        }
        foreach (var old in previous)
        {
            if (string.IsNullOrWhiteSpace(old.Puuid) && !old.ParticipantId.HasValue)
            {
                continue;
            }
            var player = !string.IsNullOrWhiteSpace(old.Puuid)
                ? incoming.FirstOrDefault(p => p.Puuid == old.Puuid)
                : incoming.FirstOrDefault(p => p.ParticipantId == old.ParticipantId);
            if (player is null || old.IsSelf && !player.IsSelf ||
                old.TeamId > 0 && player.TeamId != old.TeamId ||
                old.GoldEarned.HasValue && !player.GoldEarned.HasValue ||
                old.DamageToChampions.HasValue && !player.DamageToChampions.HasValue ||
                old.DamageTaken.HasValue && !player.DamageTaken.HasValue ||
                old.TotalHeal.HasValue && !player.TotalHeal.HasValue ||
                old.AllyShielding.HasValue && !player.AllyShielding.HasValue ||
                old.VisionScore.HasValue && !player.VisionScore.HasValue ||
                old.TurretDamage.HasValue && !player.TurretDamage.HasValue ||
                old.CrowdControlSeconds.HasValue && !player.CrowdControlSeconds.HasValue ||
                old.HasKills && !player.HasKills || old.HasAssists && !player.HasAssists ||
                old.HasDeaths && !player.HasDeaths ||
                !string.IsNullOrWhiteSpace(old.Record.GameVersion) && string.IsNullOrWhiteSpace(player.Record.GameVersion) ||
                old.HasCreepScore && !player.HasCreepScore ||
                old.Record.Win.HasValue && !player.Record.Win.HasValue ||
                old.Record.SpellIds.Count > 0 && player.Record.SpellIds.Count == 0 ||
                old.Record.PerkIds.Count > 0 && player.Record.PerkIds.Count == 0 ||
                old.Record.MasteryIds.Count > 0 && player.Record.MasteryIds.Count == 0 ||
                old.Record.ItemIds.Count(id => id > 0) > player.Record.ItemIds.Count(id => id > 0) ||
                old.Record.AugmentIds.Count > player.Record.AugmentIds.Count)
            {
                return true;
            }
        }
        return false;
    }

    private static T Decode<T>(string value) =>
        JsonSerializer.Deserialize<T>(value, Json) ?? throw new JsonException("本地战绩为空。");

    // SQLite 的读写是同步操作。每次独占短连接，调用方等待完成，避免磁盘等待占用 WPF 的对局监控线程。
    private Task<T> AccessAsync<T>(Func<SqliteConnection, T> action, T fallback, CancellationToken token) =>
        Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = _file, Pooling = false, DefaultTimeout = 1
                }.ToString());
                connection.Open();
                if (!_initialized)
                {
                    using var command = connection.CreateCommand();
                    command.CommandText = """
                        CREATE TABLE IF NOT EXISTS Preferences(Id INTEGER PRIMARY KEY CHECK(Id=1), Data TEXT NOT NULL);
                        CREATE TABLE IF NOT EXISTS Players(Owner TEXT, Player TEXT, Profile TEXT NOT NULL, PRIMARY KEY(Owner,Player));
                        CREATE TABLE IF NOT EXISTS MatchTimelines(Owner TEXT NOT NULL, GameId INTEGER NOT NULL, Data TEXT NOT NULL, PRIMARY KEY(Owner,GameId));
                        CREATE TABLE IF NOT EXISTS LeaguePoints(Owner TEXT NOT NULL, GameId INTEGER NOT NULL, Delta INTEGER NOT NULL, PRIMARY KEY(Owner,GameId));
                        CREATE TABLE IF NOT EXISTS Matches(Owner TEXT, GameId INTEGER, QueueId INTEGER, Duration INTEGER, PRIMARY KEY(Owner,GameId));
                        CREATE TABLE IF NOT EXISTS PlayerMatches(Owner TEXT, Player TEXT, GameId INTEGER, Started INTEGER, Record TEXT NOT NULL, PRIMARY KEY(Owner,Player,GameId));
                        CREATE INDEX IF NOT EXISTS HistoryOrder ON PlayerMatches(Owner,Player,Started DESC,GameId DESC);
                        CREATE TABLE IF NOT EXISTS MatchParticipants(Owner TEXT, GameId INTEGER, Slot INTEGER, Data TEXT NOT NULL, PRIMARY KEY(Owner,GameId,Slot));
                        CREATE TABLE IF NOT EXISTS PlayerNotes(Owner TEXT NOT NULL, Player TEXT NOT NULL, Label TEXT NOT NULL, Note TEXT NOT NULL, PRIMARY KEY(Owner,Player));
                        CREATE INDEX IF NOT EXISTS ParticipantHistory ON MatchParticipants(Owner, json_extract(CASE WHEN json_valid(Data) THEN Data END,'$.Puuid'), GameId);
                        CREATE TABLE IF NOT EXISTS SyncRecords(Owner TEXT, Player TEXT, CheckedAt INTEGER, Status TEXT, PRIMARY KEY(Owner,Player));
                        """;
                    command.ExecuteNonQuery();
                    _initialized = true;
                }
                token.ThrowIfCancellationRequested();
                return action(connection);
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or JsonException)
            {
                // 本地存储不可用时仍允许在线读取；不能为了恢复而删除已有战绩。
                Warning = $"本地战绩库读写失败（{ex.GetType().Name}），部分数据可能未保存。";
                return fallback;
            }
        }, token);
}

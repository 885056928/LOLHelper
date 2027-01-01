using System.Text.Json;
using System.Text.Json.Serialization;

namespace LCU_API;

/// <summary>历史设置缺少此项时，沿用既有连胜与常用英雄提示，并启用新规则。</summary>
public sealed record PlayerTagRules
{
    public bool Streak { get; set; } = true;
    public bool Form { get; set; } = true;
    public bool Champion { get; set; } = true;
    public bool Mode { get; set; } = true;
    public bool Position { get; set; } = true;
    public bool Encounters { get; set; } = true;
}

/// <summary>本机共享的偏好白名单，凭据、战绩和 AI 内容不进入配置或备份。</summary>
public sealed record AssistantSettings(bool AutoAccept, bool AutoHonor, bool AutoStart, bool Overlay,
    int[] RiftWeights, int[] AramWeights, string Endpoint, string Model)
{
    public PlayerTagRules Tags { get; init; } = new();

    public static AssistantSettings Defaults => new(true, true, false, true,
        [25, 25, 15, 5, 10, 10, 10], [25, 30, 15, 10, 5, 10, 5], "", "");

    public static bool TryGetEndpoint(string address, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? endpoint)
    {
        return Uri.TryCreate(address.Trim(), UriKind.Absolute, out endpoint) &&
            endpoint.UserInfo.Length == 0 && endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0 &&
            (endpoint.Scheme == "https" || endpoint.Scheme == "http" && endpoint.IsLoopback);
    }

    public void Validate()
    {
        if (Tags is null)
        {
            throw new JsonException("玩家标签设置缺失。");
        }
        if (Endpoint is null || Endpoint.Length > 512 || Endpoint.Any(char.IsControl) ||
            Endpoint.Length > 0 && !TryGetEndpoint(Endpoint, out _) ||
            Model is null || Model.Length > 128 || Model.Any(char.IsControl))
        {
            throw new JsonException("请检查模型及 HTTPS 地址，本机可使用 HTTP。地址不能含账号、查询参数或片段。");
        }
        if (RiftWeights is not { Length: 7 } || AramWeights is not { Length: 7 } ||
            RiftWeights.Concat(AramWeights).Any(x => x is < 0 or > 100))
        {
            throw new JsonException("每组评分需要七项 0–100 的权重。");
        }
    }
}

public sealed record SavedNote(string Player, string Name, PlayerNote Note);
public sealed record LocalDataStatus(int Matches, int Details, int Timelines, int Points, IReadOnlyList<SavedNote> Notes);

public sealed record SettingsBackup(string Type, int Version, DateTimeOffset ExportedAt, string Owner,
    AssistantSettings Settings, Dictionary<string, PlayerNote> Notes)
{
    public const string Format = "lolhelper-settings";
    public const int CurrentVersion = 1;
    private const int MaxBytes = 10 * 1024 * 1024;
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public void Validate(string owner)
    {
        if (Type != Format || Version != CurrentVersion || Settings is null || Notes is null || Owner is null ||
            ExportedAt == default)
        {
            throw new InvalidDataException("备份类型、版本或内容无效。");
        }
        Settings.Validate();
        if (Notes.Count > 0 && (string.IsNullOrWhiteSpace(owner) || Owner != owner))
        {
            throw new InvalidDataException("备注所属账号不同，请切回导出账号后导入。");
        }
        foreach (var (id, note) in Notes)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Any(char.IsControl) || id == owner ||
                note is null || !PlayerNote.Labels.Contains(note.Label) || note.Text is null ||
                note.Text.Length > PlayerNote.MaxLength || note.Label == PlayerNote.Empty.Label && string.IsNullOrWhiteSpace(note.Text))
            {
                throw new InvalidDataException("备份含无效的玩家标识、标签或备注。");
            }
        }
    }

    public static async Task<SettingsBackup> ReadAsync(string path, string owner, CancellationToken token)
    {
        CheckPath(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        if (stream.Length > MaxBytes)
        {
            throw new InvalidDataException("备份文件超过 10 MB。");
        }
        var backup = await JsonSerializer.DeserializeAsync<SettingsBackup>(stream, Options, token)
            ?? throw new InvalidDataException("备份文件为空。");
        backup.Validate(owner);
        return backup;
    }

    public async Task WriteAsync(string path, CancellationToken token)
    {
        CheckPath(path);
        Validate(Owner);
        // 先写同目录临时文件，取消或写满磁盘不能损坏旧备份。
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                await JsonSerializer.SerializeAsync(stream, this, Options, token);
                if (stream.Length > MaxBytes)
                {
                    throw new InvalidDataException("备份内容超过 10 MB。");
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static void CheckPath(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("请选择 JSON 备份文件。");
        }
    }
}

public sealed partial class MatchHistoryDatabase
{
    public Task<AssistantSettings?> ReadSettingsAsync(CancellationToken token)
    {
        return AccessAsync<AssistantSettings?>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Data FROM Preferences WHERE Id=1";
            if (command.ExecuteScalar() is not string json)
            {
                return AssistantSettings.Defaults;
            }
            var settings = JsonSerializer.Deserialize<AssistantSettings>(json, SettingsBackup.Options)
                ?? throw new JsonException("设置为空。");
            settings.Validate();
            return settings;
        }, null, token);
    }

    /// <summary>设置和同账号新增备注一起提交。返回实际新增条数，失败返回 null。</summary>
    public Task<int?> SaveSettingsAsync(AssistantSettings settings, CancellationToken token,
        string owner = "", SettingsBackup? backup = null)
    {
        backup?.Validate(owner);
        settings.Validate();
        return AccessAsync<int?>(connection =>
        {
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO Preferences VALUES (1,$data) ON CONFLICT(Id) DO UPDATE SET Data=excluded.Data";
            command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(settings, SettingsBackup.Options));
            command.ExecuteNonQuery();
            var inserted = 0;
            if (backup is not null)
            {
                command.CommandText = """
                    INSERT INTO PlayerNotes VALUES ($owner,$player,$label,$note)
                    ON CONFLICT(Owner,Player) DO NOTHING
                    """;
                foreach (var (player, note) in backup.Notes)
                {
                    token.ThrowIfCancellationRequested();
                    command.Parameters.Clear();
                    command.Parameters.AddWithValue("$owner", owner);
                    command.Parameters.AddWithValue("$player", player);
                    command.Parameters.AddWithValue("$label", note.Label);
                    command.Parameters.AddWithValue("$note", note.Text.Trim());
                    inserted += command.ExecuteNonQuery();
                }
            }
            token.ThrowIfCancellationRequested();
            transaction.Commit();
            return inserted;
        }, null, token);
    }

    public Task<LocalDataStatus?> ReadDataStatusAsync(string owner, CancellationToken token)
    {
        return AccessAsync<LocalDataStatus?>(connection =>
        {
            using var command = connection.CreateCommand();
            command.Parameters.AddWithValue("$owner", owner);
            command.CommandText = """
                SELECT (SELECT count(*) FROM PlayerMatches WHERE Owner=$owner AND Player=$owner),
                    (SELECT count(DISTINCT GameId) FROM MatchParticipants WHERE Owner=$owner),
                    (SELECT count(*) FROM MatchTimelines WHERE Owner=$owner),
                    (SELECT count(*) FROM LeaguePoints WHERE Owner=$owner)
                """;
            LocalDataStatus status;
            var notes = new List<SavedNote>();
            using (var row = command.ExecuteReader())
            {
                row.Read();
                status = new LocalDataStatus(row.GetInt32(0), row.GetInt32(1), row.GetInt32(2), row.GetInt32(3), notes);
            }
            // 战绩名单和详情都可能单独存在，只用同账号下精确匹配的身份展示名字。
            command.CommandText = """
                SELECT n.Player, COALESCE(NULLIF(json_extract(p.Profile,'$.Name'),''),
                    (SELECT json_extract(m.Data,'$.Name') FROM MatchParticipants m WHERE m.Owner=n.Owner
                     AND json_extract(CASE WHEN json_valid(m.Data) THEN m.Data END,'$.Puuid')=n.Player
                     ORDER BY m.GameId DESC LIMIT 1), n.Player) AS DisplayName, n.Label, n.Note
                FROM PlayerNotes n LEFT JOIN Players p ON n.Owner=p.Owner AND n.Player=p.Player
                WHERE n.Owner=$owner ORDER BY DisplayName
                """;
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                notes.Add(new SavedNote(rows.GetString(0), rows.GetString(1),
                    new PlayerNote(rows.GetString(2), rows.GetString(3))));
            }
            return status;
        }, null, token);
    }
}

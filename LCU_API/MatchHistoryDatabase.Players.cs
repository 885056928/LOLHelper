using System.Text.Json;

namespace LCU_API;

public sealed record PlayerNote(string Label, string Text)
{
    public const int MaxLength = 300;
    public static IReadOnlyList<string> Labels { get; } = ["无标签", "配合良好", "好友", "留意", "不想组队"];
    public static PlayerNote Empty { get; } = new PlayerNote(Labels[0], "");
}

public sealed record Encounter(MatchRecord Mine, MatchRecord Other, bool SameTeam)
{
    public string Relation => SameTeam ? "同队" : "交手";
}

/// <summary>只在本次查询的公开玩家之间比较。双方同场但阵营未知的记录不计入关系。</summary>
public sealed class PlayerRelations
{
    internal PlayerRelations(Dictionary<string, PlayerNote> notes, List<MatchPlayer> participants)
    {
        Notes = notes;
        _games = participants.GroupBy(p => p.Record.GameId).Where(g => g.Key > 0)
            .Select(g => g.GroupBy(p => p.Puuid!).Where(x => x.Count() == 1)
                .ToDictionary(x => x.Key, x => x.Single()))
            .Where(g => g.Count > 1).ToList();
    }

    private readonly List<Dictionary<string, MatchPlayer>> _games;
    public IReadOnlyDictionary<string, PlayerNote> Notes { get; }

    public IEnumerable<Encounter> Between(string first, string second)
    {
        if (first == second)
        {
            yield break;
        }
        foreach (var game in _games)
        {
            if (game.TryGetValue(first, out var mine) && game.TryGetValue(second, out var other) &&
                mine.TeamId > 0 && other.TeamId > 0)
            {
                yield return new Encounter(mine.Record, other.Record, mine.TeamId == other.TeamId);
            }
        }
    }
}

public sealed partial class MatchHistoryDatabase
{
    /// <summary>按登录账号及已公开的 PUUID 批量读取备注与历史同场详情。失败返回 null，避免误报从未相遇。</summary>
    public Task<PlayerRelations?> ReadRelationsAsync(string owner, IEnumerable<string> players, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var ids = players.Append(owner).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToArray();
        return AccessAsync<PlayerRelations?>(connection =>
        {
            using var command = connection.CreateCommand();
            command.Parameters.AddWithValue("$owner", owner);
            command.Parameters.AddWithValue("$players", JsonSerializer.Serialize(ids));
            command.CommandText = """
                SELECT Player, Label, Note FROM PlayerNotes
                WHERE Owner=$owner AND Player IN (SELECT value FROM json_each($players))
                """;
            var notes = new Dictionary<string, PlayerNote>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    notes[reader.GetString(0)] = new PlayerNote(reader.GetString(1), reader.GetString(2));
                }
            }

            // 用与表达式索引一致的条件查询。先筛出至少两人同场的对局，再反序列化详情。
            command.CommandText = """
                WITH visible AS (
                    SELECT GameId, Slot FROM MatchParticipants
                    WHERE Owner=$owner AND json_extract(CASE WHEN json_valid(Data) THEN Data END,'$.Puuid')
                        IN (SELECT value FROM json_each($players))
                )
                SELECT m.Data FROM visible v JOIN MatchParticipants m
                    ON m.Owner=$owner AND m.GameId=v.GameId AND m.Slot=v.Slot
                WHERE v.GameId IN (SELECT GameId FROM visible GROUP BY GameId HAVING count(*) >= 2)
                """;
            var playersInCommon = new List<MatchPlayer>();
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                playersInCommon.Add(Decode<MatchPlayer>(rows.GetString(0)));
            }
            return new PlayerRelations(notes, playersInCommon);
        }, null, token);
    }

    /// <summary>无标签且内容为空时清除该账号的备注，不影响历史对局。</summary>
    public Task<bool> SaveNoteAsync(string owner, string player, PlayerNote note, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(player);
        if (owner == player || !PlayerNote.Labels.Contains(note.Label) || note.Text.Length > PlayerNote.MaxLength)
        {
            throw new ArgumentException("玩家或备注内容无效。");
        }
        return AccessAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.Parameters.AddWithValue("$owner", owner);
            command.Parameters.AddWithValue("$player", player);
            if (note.Label == PlayerNote.Empty.Label && string.IsNullOrWhiteSpace(note.Text))
            {
                command.CommandText = "DELETE FROM PlayerNotes WHERE Owner=$owner AND Player=$player";
            }
            else
            {
                command.CommandText = """
                    INSERT INTO PlayerNotes(Owner,Player,Label,Note) VALUES ($owner,$player,$label,$note)
                    ON CONFLICT(Owner,Player) DO UPDATE SET Label=excluded.Label, Note=excluded.Note
                    """;
                command.Parameters.AddWithValue("$label", note.Label);
                command.Parameters.AddWithValue("$note", note.Text.Trim());
            }
            token.ThrowIfCancellationRequested();
            command.ExecuteNonQuery();
            return true;
        }, false, token);
    }
}

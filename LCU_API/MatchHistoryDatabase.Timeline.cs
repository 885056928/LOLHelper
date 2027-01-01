using System.Text.Json;

namespace LCU_API;

public sealed partial class MatchHistoryDatabase
{
    /// <summary>只存精简帧与事件。离线时不需要提供读取委托，失败时保留已有内容。</summary>
    public async Task<MatchTimeline?> GetTimelineAsync(PlayerProfile owner, MatchRecord match,
        Func<CancellationToken, Task<MatchTimeline>>? fetch, bool refresh, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.Puuid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(match.GameId);
        var saved = await AccessAsync<MatchTimeline?>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Data FROM MatchTimelines WHERE Owner=$owner AND GameId=$id";
            command.Parameters.AddWithValue("$owner", owner.Puuid);
            command.Parameters.AddWithValue("$id", match.GameId);
            return command.ExecuteScalar() is string data ? Decode<MatchTimeline>(data) : null;
        }, null, token);
        if (saved is not null && (!Matches(saved) || saved.Events is null || saved.Frames is null || saved.Positions is null))
        {
            saved = null;
        }
        if (fetch is null || saved is not null && !refresh)
        {
            return saved is null ? null : saved with { Notice = "本地缓存" };
        }

        MatchTimeline next;
        try
        {
            next = await fetch(token);
            token.ThrowIfCancellationRequested();
            if (!Matches(next))
            {
                throw new InvalidDataException("返回的时间线与本局不匹配。");
            }
        }
        catch (Exception ex) when (saved is not null && !token.IsCancellationRequested &&
            ex is HttpRequestException or LcuApiException or InvalidDataException or JsonException or OperationCanceledException)
        {
            return saved with { Notice = "刷新失败，沿用本地缓存" };
        }

        // 详细接口临时降级为本机事件或只返回部分帧时，不能覆盖已有完整快照。
        static int LocatedSamples(MatchTimeline timeline)
        {
            return timeline.Frames.Sum(f => f.Players.Values.Count(p => p.X > 0 && p.Y > 0));
        }
        if (saved is not null && (saved.Detailed && !next.Detailed || saved.Detailed == next.Detailed &&
            (saved.Frames.Count > next.Frames.Count || saved.Events.Count > next.Events.Count || saved.Positions.Count > next.Positions.Count ||
             LocatedSamples(saved) > LocatedSamples(next))))
        {
            return saved with { Notice = "新数据不完整，沿用本地缓存" };
        }
        var stored = await AccessAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO MatchTimelines(Owner,GameId,Data) VALUES($owner,$id,$data)
                ON CONFLICT(Owner,GameId) DO UPDATE SET Data=excluded.Data
                """;
            command.Parameters.AddWithValue("$owner", owner.Puuid);
            command.Parameters.AddWithValue("$id", match.GameId);
            command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(next, Json));
            token.ThrowIfCancellationRequested();
            return command.ExecuteNonQuery() == 1;
        }, false, token);
        return stored ? next : next with { Notice = "本地缓存写入失败" };

        bool Matches(MatchTimeline value)
        {
            return value.GameId == match.GameId && (string.IsNullOrEmpty(match.PlatformId) || value.Platform == match.PlatformId);
        }
    }
}

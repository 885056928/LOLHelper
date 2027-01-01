using System.Text.Json;

namespace LCU_API;

public sealed record PersonalPerformance(MatchRecord Record, double? Participation)
{
    public IReadOnlyList<MatchPlayer> Participants { get; init; } = [];
}

public sealed partial class MatchHistoryDatabase
{
    /// <summary>一次读取当前账号已缓存的本人详情和分路，不请求客户端或反序列化整局时间线。</summary>
    public Task<IReadOnlyDictionary<long, PersonalPerformance>?> ReadPersonalPerformanceAsync(
        PlayerProfile owner, IReadOnlyList<MatchRecord> history, CancellationToken token)
    {
        return ReadPersonalPerformanceAsync(owner, history, token, includeParticipants: false);
    }

    /// <summary>高级查询可同时读取该账号已核验的对局阵容，避免逐局访问数据库。</summary>
    public Task<IReadOnlyDictionary<long, PersonalPerformance>?> ReadPersonalPerformanceAsync(
        PlayerProfile owner, IReadOnlyList<MatchRecord> history, CancellationToken token, bool includeParticipants)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.Puuid);
        return AccessAsync<IReadOnlyDictionary<long, PersonalPerformance>?>(connection =>
        {
            var matches = history.ToDictionary(m => m.GameId);
            using var command = connection.CreateCommand();
            command.Parameters.AddWithValue("$owner", owner.Puuid);
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(matches.Keys));
            command.CommandText = """
                SELECT p.GameId, p.Data,
                  CASE WHEN json_valid(t.Data) THEN json_extract(t.Data,'$.GameId') END,
                  CASE WHEN json_valid(t.Data) THEN json_extract(t.Data,'$.Platform') END,
                  CASE WHEN json_valid(t.Data) THEN json_extract(t.Data,'$.Positions') END
                FROM MatchParticipants p LEFT JOIN MatchTimelines t
                  ON p.Owner=t.Owner AND p.GameId=t.GameId AND json_extract(p.Data,'$.IsSelf')=1
                WHERE p.Owner=$owner AND p.GameId IN (SELECT value FROM json_each($ids))
                ORDER BY p.GameId,p.Slot
                """;
            var result = new Dictionary<long, PersonalPerformance>();
            var players = new List<MatchPlayer>();
            long gameId = 0;
            string? lane = null;
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = rows.GetInt64(0);
                if (id != gameId)
                {
                    AddGame();
                    players.Clear();
                    gameId = id;
                    lane = null;
                }
                var player = Decode<MatchPlayer>(rows.GetString(1));
                players.Add(player);
                var platform = matches[id].PlatformId.Length > 0 ? matches[id].PlatformId : player.Record.PlatformId;
                if (player.IsSelf && player.ParticipantId is > 0 && !rows.IsDBNull(2) && rows.GetInt64(2) == id &&
                    !rows.IsDBNull(4) && (platform.Length == 0 || !rows.IsDBNull(3) && platform == rows.GetString(3)))
                {
                    lane = Decode<Dictionary<int, string>>(rows.GetString(4)).GetValueOrDefault(player.ParticipantId.Value);
                }
            }
            AddGame();
            return result;

            void AddGame()
            {
                if (players.Count == 0 || new MatchDetails(gameId, players).PersonalRecord(owner.Puuid) is not { } record)
                {
                    return;
                }
                var original = matches[gameId];
                if (!original.MatchesSummary(record))
                {
                    return;
                }
                var self = players.Single(p => p.IsSelf);
                var team = players.Where(p => p.TeamId == self.TeamId).ToArray();
                double? participation = null;
                // 残缺队伍或全队零击杀时没有可信分母，阵容人数只采用已知模式的队伍规模。
                var teamSize = original.QueueId switch
                {
                    1700 or 1710 => 2,
                    450 or 900 or 1020 or 1400 or 1900 or 2400 => 5,
                    _ => original.HasLanes ? 5 : 0
                };
                if (self.TeamId > 0 && team.Length == teamSize && self.HasAssists &&
                    team.All(p => p.HasKills && p.Record.GameId == gameId && p.Record.QueueId == original.QueueId))
                {
                    var kills = team.Sum(p => (long)p.Record.Kills);
                    var involved = (long)record.Kills + record.Assists;
                    if (kills > 0 && involved <= kills)
                    {
                        participation = involved * 100d / kills;
                    }
                }
                var enriched = record with
                {
                    TeamPosition = record.TeamPosition.Length > 0 ? record.TeamPosition : lane ?? "",
                    DamageToChampions = self.DamageToChampions ?? record.DamageToChampions,
                    HasKills = self.HasKills, HasAssists = self.HasAssists, HasDeaths = self.HasDeaths,
                    HasCreepScore = self.HasCreepScore
                };
                // 高级查询才保留阵容快照，普通数据分析仍逐局释放明细。
                result.Add(gameId, new PersonalPerformance(original.CompleteFrom(enriched), participation)
                {
                    Participants = includeParticipants ? players.ToArray() : []
                });
            }
        }, null, token);
    }
}

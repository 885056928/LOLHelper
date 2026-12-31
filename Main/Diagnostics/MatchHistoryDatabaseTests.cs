using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using LCU_API;
using Main.ViewModels;
using Microsoft.Data.Sqlite;

namespace Main.Diagnostics;

internal static class MatchHistoryDatabaseTests
{
    public static async Task RunAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"LOLHelper-{Guid.NewGuid():N}.db");
        var account = new PlayerProfile(1, "self", "本人", 99, 1);
        var other = new PlayerProfile(2, "other", "队友", 20, 2);
        var handler = new HistoryHandler();
        using var api = new LcuClient(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") });
        try
        {
            var db = new MatchHistoryDatabase(path);
            Check(await db.ReadLastProfileAsync(default) is null, "空库不应显示玩家");
            var history = await db.SyncAsync(api, account, account, [], default);
            Check(history.Count == 200 && handler.Ends.SequenceEqual([199]), "首次读取200局");
            var unchanged = await db.SyncAsync(api, account, account, history, default);
            Check(ReferenceEquals(unchanged, history) && handler.Ends.SequenceEqual([199, 4]), "没有新局时只校验一次最新范围");
            var original = history[0];
            var repaired = original.CompleteFrom(original with { Deaths = 4, Assists = 6, HasAssists = true, ItemIds = [1002, 1003] });
            Check(repaired.Deaths == 0 && repaired.Assists == 6 && repaired.ItemIds[0] == 1001,
                "真实零阵亡不能被覆盖，补回未提供的助攻，拒绝冲突装备");
            handler.IncludeAugments = true;
            history = await db.SyncAsync(api, account, account, history, default);
            Check(history[0].AugmentIds.SequenceEqual([1325]) && history.Count == 200, "同编号列表补回迟到强化");
            handler.IncludeAugments = false;
            history = await db.SyncAsync(api, account, account, history, default);
            Check(history[0].AugmentIds.SequenceEqual([1325]) &&
                (await db.ReadHistoryAsync(account, account, default))[0].AugmentIds.SequenceEqual([1325]), "降级响应保留已有强化");
            handler.Latest = 203;
            history = await db.SyncAsync(api, account, account, history, default);
            Check(history.Count == 203 && history[0].GameId == 203 && history[^1].GameId == 1 && handler.Ends[^1] == 4,
                "小范围增量去重且保留旧战绩");
            handler.Latest = 214;
            history = await db.SyncAsync(api, account, account, history, default);
            Check(history.Count == 214 && handler.Ends.TakeLast(2).SequenceEqual([4, 199]), "无重叠时补齐漏局");
            var team = await db.SyncAsync(api, account, other, [], default);
            Check(team.Count == 15 && handler.Ends[^1] == 15, "分析仅保留最近15局");
            handler.Latest++;
            await db.SyncAsync(api, account, other, team, default);
            team = await db.ReadHistoryAsync(account, other, default);
            Check(team.Count == 15 && team[0].GameId == 215 && handler.Ends[^1] == 4, "分析增量更新");
            var details = await db.GetDetailsAsync(account, 214, ct => api.GetMatchDetailsAsync(214, account, ct), default);
            db = new MatchHistoryDatabase(path);
            var saved = await db.GetDetailsAsync(account, 214, _ => throw new InvalidOperationException("重复请求详情"), default);
            Check(details?.Players.Count == 10 && saved?.Players.Count == 10 && saved.Players[0].IsSelf &&
                saved.Players[0].Record.ItemIds[0] == 1001 && saved.Players[0].Record.PerkIds[0] == 8005, "详情跨实例完整恢复");
            Check(await db.GetDetailsAsync(other, 214, null, default) is null &&
                (await db.ReadHistoryAsync(other, other, default)).Count == 0, "切号隔离详情与列表");

            var first = saved!.Players[0];
            Check(first.Puuid == "self" && first.ParticipantId == 1 && saved.Players[1].Puuid is null &&
                first.DamageTaken == 18000 && first.TotalHeal == 0 && first.AllyShielding == 210 &&
                first.VisionScore == 17 && first.TurretDamage == 3284 && first.CrowdControlSeconds == 9 &&
                first.GoldEarned is null, "参与者身份及扩展统计跨实例恢复，区分零值和未提供");

            Check(first.HasDeaths && first.Record.Deaths == 0 && first.Record.GameVersion == "16.24.17", "真实零阵亡和录像补丁跨实例恢复");
            var missingDeaths = new MatchDetails(214, saved.Players.Select(p => p with { HasDeaths = false }).ToArray());
            var retainedDeaths = await db.GetDetailsAsync(account, 214, _ => Task.FromResult(missingDeaths), default, refresh: true);
            Check(retainedDeaths?.Players[0].HasDeaths == true, "缺失的阵亡字段不覆盖已知零阵亡");
            var missingVersion = new MatchDetails(214, saved.Players.Select(p => p with { Record = p.Record with { GameVersion = "" } }).ToArray());
            var retainedVersion = await db.GetDetailsAsync(account, 214, _ => Task.FromResult(missingVersion), default, refresh: true);
            Check(retainedVersion?.Players[0].Record.GameVersion == "16.24.17", "不以缺失版本覆盖已保存的录像版本");
            var partial = new MatchDetails(214, saved.Players.Take(2).ToArray());
            var retained = await db.GetDetailsAsync(account, 214, _ => Task.FromResult(partial), default, refresh: true);
            Check(retained?.Players.Count == 10 && retained.RefreshNotice is not null &&
                (await new MatchHistoryDatabase(path).GetDetailsAsync(account, 214, null, default))?.Players.Count == 10,
                "十人刷新为两人时界面和磁盘均保留原详情");
            var degraded = new MatchDetails(214, saved.Players.Select(p => p with { VisionScore = null }).ToArray());
            var protectedStats = await db.GetDetailsAsync(account, 214, _ => Task.FromResult(degraded), default, refresh: true);
            Check(protectedStats?.Players[0].VisionScore == 17, "人数不变但已有字段丢失时保留旧统计");
            var small = new MatchDetails(211, partial.Players.Select(p => p with { Record = p.Record with { GameId = 211 } }).ToArray());
            await db.GetDetailsAsync(account, 211, _ => Task.FromResult(small), default);
            Check((await db.GetDetailsAsync(account, 211, null, default))?.Players.Count == 2, "非十人模式可以首次保存");

            await VerifyLegacyDetailsAsync(path, account, small);

            var empty = new MatchDetails(214, []);
            await db.GetDetailsAsync(account, 214, _ => Task.FromResult(empty), default, refresh: true);
            Check((await db.GetDetailsAsync(account, 214, null, default))?.Players.Count == 10, "空详情不覆盖已缓存对局");
            using var cancelled = new CancellationTokenSource();
            Task<MatchDetails> CancelRefresh(CancellationToken token)
            {
                cancelled.Cancel();
                return Task.FromResult(new MatchDetails(214, saved!.Players.Take(2).ToArray()));
            }
            try
            {
                await db.GetDetailsAsync(account, 214, CancelRefresh, cancelled.Token, refresh: true);
                throw new InvalidOperationException("未取消已过期的详情写入");
            }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
            {
                Check((await db.GetDetailsAsync(account, 214, null, default))?.Players.Count == 10, "取消刷新保留原详情");
            }
            handler.Latest = 0;
            history = await db.SyncAsync(api, account, account, history, default);
            Check(history.Count == 214, "空响应保留历史");
            handler.Fail = true;
            try
            {
                await db.SyncAsync(api, account, account, history, default);
                throw new InvalidOperationException("未传播战绩读取失败");
            }
            catch (LcuApiException)
            {
                Check((await db.ReadHistoryAsync(account, account, default)).Count == 214, "重试失败不覆盖缓存");
            }
            var model = new MainViewModel(db);
            await model.RestoreHistoryAsync(default);
            Check(model.ProfileName == account.Name && model.PersonalCount == 214 && model.PersonalPageCount == 22 &&
                model.PersonalPageMatches.Count == 10 && model.RecentPersonalMatches.Count == 15, "离线恢复与分页");
            var offline = model.CreateMatchDetails(model.PersonalMatches[0]);
            await offline.LoadAsync(default);
            Check(offline.Players.Count == 10, "离线读取全员详情");
            var missing = model.CreateMatchDetails(model.PersonalMatches[1]);
            await missing.LoadAsync(default);
            Check(missing.Players.Count == 0 && missing.State.Contains("本地"), "未缓存详情离线提示");
            var corrected = new MatchDetails(214, saved!.Players.Select(p => p with { GoldEarned = 12345 }).ToArray());
            await db.GetDetailsAsync(account, 214, _ => Task.FromResult(corrected), default, refresh: true);
            Check((await db.GetDetailsAsync(account, 214, null, default))?.Players[0].GoldEarned == 12345, "主动重新读取更新本地详情");
            handler.Fail = false;
            handler.Latest = 3;
            await db.SyncAsync(api, other, other, [], default);
            Check(await db.ReadLastProfileAsync(default) == other && (await db.ReadHistoryAsync(other, other, default)).Count == 3,
                "只恢复最近的本人账号");
            var switching = typeof(MainViewModel).GetMethod("SetConnectedProfileAsync",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            model.HistorySearch = "103";
            await (Task)switching.Invoke(model, [other])!;
            Check(!model.HasHistoryFilters, "切换账号时清空上一账号筛选");
            Check(model.PersonalCount == 0 && model.PersonalDetails is null && model.ProfileName == other.Name,
                "切号立即清空旧战绩");
            var unavailable = new MatchHistoryDatabase(Path.Combine(path, "blocked.db"));
            Check((await unavailable.SyncAsync(api, other, other, [], default)).Count == 3 && unavailable.Warning is not null,
                "无法建库时仍可在线读取");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task VerifyLegacyDetailsAsync(string path, PlayerProfile account, MatchDetails small)
    {
        // 模拟升级前已经落盘的 JSON，缺少新增属性与属性值为 null 是两种不同的输入。
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE MatchParticipants SET Data=$data WHERE Owner=$owner AND GameId=$game AND Slot=$slot";
            command.Parameters.AddWithValue("$owner", account.Puuid);
            command.Parameters.AddWithValue("$game", small.GameId);
            var data = command.Parameters.Add("$data", SqliteType.Text);
            var slot = command.Parameters.Add("$slot", SqliteType.Integer);
            for (var i = 0; i < small.Players.Count; i++)
            {
                var p = small.Players[i];
                slot.Value = i;
                data.Value = JsonSerializer.Serialize(new { p.Team, p.TeamId, p.Name, p.IsSelf, p.Record, p.DamageToChampions, p.GoldEarned });
                Check(command.ExecuteNonQuery() == 1, "生成旧版详情记录");
            }
        }

        var database = new MatchHistoryDatabase(path);
        var old = await database.GetDetailsAsync(account, small.GameId, null, default);
        Check(old?.Players.Count == 2 && old.Players[0].Puuid is null && old.Players[0].DamageTaken is null, "旧版详情缺失身份和统计仍能离线读取");
        var incomplete = small with { Players = [small.Players[0]] };
        var retained = await database.GetDetailsAsync(account, small.GameId, _ => Task.FromResult(incomplete), default, refresh: true);
        Check(retained?.Players.Count == 2 && retained.RefreshNotice is not null, "旧版缓存同样保护人数");
        await database.GetDetailsAsync(account, small.GameId, _ => Task.FromResult(small), default, refresh: true);
        var upgraded = await database.GetDetailsAsync(account, small.GameId, null, default);
        Check(upgraded?.Players[0].Puuid == account.Puuid && upgraded.Players[0].DamageTaken == 18000, "完整刷新后补入旧版缺失字段");
    }

    private static void Check(bool passed, string scenario)
    {
        if (!passed) throw new InvalidOperationException("SQLite 战绩自检失败：" + scenario);
    }

    private sealed class HistoryHandler : HttpMessageHandler
    {
        public int Latest = 200;
        public bool Fail;
        public bool IncludeAugments;
        public List<int> Ends { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Fail) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var uri = request.RequestUri!;
            object Game(int id, int count) => new
            {
                gameId = id, gameCreation = 1760000000000L + id * 1000L, queueId = 450, gameVersion = "16.24.17",
                participantIdentities = count == 1 ? null : new[] { new { participantId = 1, player = new { puuid = "self" } } },
                participants = Enumerable.Range(1, count).Select(i => new
                {
                    participantId = i, teamId = i <= 5 ? 100 : 200, championId = 103,
                    stats = new
                    {
                        playerAugment1 = IncludeAugments ? 1325 : 0,
                        win = true, kills = id, deaths = 0, item0 = 1001, perk0 = 8005,
                        totalDamageTaken = "18000", totalHeal = 0, totalDamageShieldedOnTeammates = 210,
                        visionScore = 17, damageDealtToTurrets = 3284, timeCCingOthers = 9
                    }
                })
            };
            object body;
            if (uri.AbsolutePath.EndsWith("/games/214")) body = Game(214, 10);
            else
            {
                var end = int.Parse(uri.Query.Split('=').Last());
                Ends.Add(end);
                body = new { games = Enumerable.Range(1, Latest).Reverse().Take(end + 1).Select(i => Game(i, 1)) };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) });
        }
    }
}

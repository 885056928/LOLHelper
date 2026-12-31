using System.Net;
using System.Net.Http;
using System.Text.Json;
using LCU_API;

namespace Main.Diagnostics;

internal static class ReplayTests
{
    private static readonly PlayerProfile Owner = new(1, "self", "本人", 10, 1);

    public static async Task RunAsync()
    {
        using var history = JsonDocument.Parse("""
            {"games":[{"gameId":9876543210,"gameVersion":"16.24.110.9000","queueId":420,
              "participants":[{"championId":103,"stats":{"win":true,"deaths":0}}]}]}
            """);
        var match = LcuJson.ParseHistory(history.RootElement, Owner.Puuid).Single();
        SelfTests.Equal(match.GameVersion, "16.24.110.9000", "保留战绩版本");
        var handler = new ReplayHandler();
        using var api = new LcuClient(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") });
        var hints = new List<string>();
        await api.WatchReplayAsync(match, Owner, hints.Add, default);
        SelfTests.Equal(string.Join(",", handler.Actions), "download,watch", "首次下载并观看");
        SelfTests.Equal(handler.MetadataCalls, 3, "checking 和异常进度均不能触发观看");
        handler.Actions.Clear();
        await api.WatchReplayAsync(match with { GameVersion = "" }, Owner, hints.Add, default);
        SelfTests.Equal(string.Join(",", handler.Actions), "watch", "旧战绩补读版本且已就绪的录像无需重复下载");

        handler.Actions.Clear();
        handler.Version = "16.23.999";
        await ExpectBlockedAsync(api, match, handler, "版本");
        handler.Version = "16.24.999";
        handler.Phase = "Matchmaking";
        await ExpectBlockedAsync(api, match, handler, "匹配");
        handler.Phase = "Lobby";
        handler.WrongGame = true;
        await ExpectBlockedAsync(api, match, handler, "其他场次");
        handler.WrongGame = false;
        handler.ChangeAccount = true;
        await ExpectBlockedAsync(api, match, handler, "账号");

        handler.ChangeAccount = false;
        handler.MetadataCalls = 0;
        using var cancel = new CancellationTokenSource();
        handler.CancelDownload = cancel;
        try
        {
            await api.WatchReplayAsync(match, Owner, hints.Add, cancel.Token);
            throw new InvalidOperationException("取消后不应正常完成回放");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            SelfTests.Equal(string.Join(",", handler.Actions), "download", "取消等待后不再启动回放");
        }
    }

    private static async Task ExpectBlockedAsync(LcuClient api, MatchRecord match, ReplayHandler handler, string reason)
    {
        try
        {
            var hints = new List<string>();
            await api.WatchReplayAsync(match, Owner, hints.Add, default);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.InvalidDataException && ex.Message.Contains(reason))
        {
            SelfTests.Equal(handler.Actions.Count, 0, "回放被阻止时不提交操作");
            return;
        }
        throw new InvalidOperationException("未阻止回放：" + reason);
    }

    private sealed class ReplayHandler : HttpMessageHandler
    {
        public List<string> Actions { get; } = [];
        public int MetadataCalls { get; set; }
        public string Version { get; set; } = "16.24.999";
        public string Phase { get; set; } = "Lobby";
        public bool WrongGame { get; set; }
        public bool ChangeAccount { get; set; }
        public CancellationTokenSource? CancelDownload { get; set; }
        private int _profileChecks;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post)
            {
                SelfTests.Equal(path is "/lol-replays/v1/rofls/9876543210/download" or "/lol-replays/v1/rofls/9876543210/watch", true, "只操作所选录像");
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                SelfTests.Equal(body.RootElement.GetProperty("componentType").GetString(), "string", "回放动作参数");
                Actions.Add(path.Split('/')[^1]);
                CancelDownload?.Cancel();
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (path == "/lol-replays/v1/metadata/9876543210" && ++MetadataCalls == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            var response = path switch
            {
                "/lol-match-history/v1/games/9876543210" => """{"gameId":9876543210,"gameVersion":"16.24.1"}""",
                "/lol-replays/v1/configuration" => JsonSerializer.Serialize(new { gameVersion = Version, isReplaysEnabled = true, isPlayingReplay = false, isPlayingGame = false }),
                "/lol-gameflow/v1/gameflow-phase" => JsonSerializer.Serialize(Phase),
                "/lol-summoner/v1/current-summoner" => JsonSerializer.Serialize(new { puuid = ChangeAccount && ++_profileChecks >= 2 ? "other" : "self" }),
                "/lol-replays/v1/metadata/9876543210" => JsonSerializer.Serialize(new
                {
                    gameId = WrongGame ? 1 : 9876543210L,
                    state = MetadataCalls == 2 ? "checking" : "watch",
                    downloadProgress = 203028176
                }),
                _ => throw new InvalidOperationException(path)
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) };
        }
    }
}

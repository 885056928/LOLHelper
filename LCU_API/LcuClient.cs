using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace LCU_API;

public sealed class LcuApiException(HttpStatusCode statusCode, string operation)
    : Exception($"{operation}失败（HTTP {(int)statusCode}）。")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}

/// <summary>接受状态由监控生命周期持有，重建 HTTP 连接时继续保留不确定的写入结果。</summary>
public sealed class ReadyCheckAcceptanceState
{
    private string _account = "";
    internal bool Attempted { get; set; }

    /// <summary>写入结果不确定时由界面提醒手动确认，读取失败则保留下一轮检查。</summary>
    public bool AwaitingConfirmation => Attempted && !Accepted;
    internal bool RetryUsed { get; set; }
    internal bool Accepted { get; set; }

    /// <summary>同账号重连保留去重状态，切换到另一已知账号才清除。</summary>
    public void BindAccount(string puuid)
    {
        if (string.IsNullOrWhiteSpace(puuid) || _account == puuid) return;
        if (_account.Length > 0) Reset();
        _account = puuid;
    }

    internal void Reset()
    {
        Attempted = RetryUsed = Accepted = false;
    }

    internal void ObservePhase(string phase)
    {
        // 断线时短暂的 None 不能证明上一轮结束。
        if (phase is "Matchmaking" or "Lobby" or "ChampSelect" or "GameStart" or "InProgress" or "Reconnect" or "EndOfGame")
            Reset();
    }
}

public sealed partial class LcuClient : IDisposable
{
    public LcuClient(LcuConnection connection, ReadyCheckAcceptanceState? acceptance = null, AutoMatchmakingState? autoMatchmaking = null, AutoHonorState? autoHonor = null)
        : this(CreateLocalClient(connection.Port, connection.Token), acceptance, autoMatchmaking, autoHonor) { }

    public LcuClient(HttpClient client, ReadyCheckAcceptanceState? acceptance = null, AutoMatchmakingState? autoMatchmaking = null, AutoHonorState? autoHonor = null, HttpClient? resourceClient = null)
    {
        if (client.BaseAddress is not { Scheme: "https", Host: "127.0.0.1" })
            throw new ArgumentException("客户端接口只允许 HTTPS 回环地址。", nameof(client));
        _client = client;
        _acceptance = acceptance ?? new ReadyCheckAcceptanceState();
        _autoMatchmaking = autoMatchmaking ?? new AutoMatchmakingState();
        _autoHonor = autoHonor ?? new AutoHonorState();
        _gameClient = CreateLocalClient(2999);
        // 公网资源使用独立连接，不能携带客户端凭据；拒绝重定向，避免下载源悄然改变。
        _resourceClient = resourceClient ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(12) };
    }

    private readonly HttpClient _client;
    private readonly HttpClient _gameClient;
    private readonly HttpClient _resourceClient;
    private readonly ReadyCheckAcceptanceState _acceptance;
    private readonly AutoMatchmakingState _autoMatchmaking;
    private readonly AutoHonorState _autoHonor;
    private IReadOnlyDictionary<int, string> _champions = new Dictionary<int, string>();

    private static HttpClient CreateLocalClient(int port, string? token = null)
    {
        var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        // 自签名证书例外严格限定本机服务，凭据不会被重定向或代理发送到外部。
        handler.ServerCertificateCustomValidationCallback = (request, _, _, _) =>
            request.RequestUri is { Scheme: "https", Host: "127.0.0.1" } uri && uri.Port == port;
        var client = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(5) };
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("riot:" + token)));
        return client;
    }

    private async Task<JsonElement?> ReadAsync(string path, string operation, CancellationToken token, bool allowMissing = false, HttpClient? client = null)
    {
        using var response = await (client ?? _client).GetAsync(path, token);
        if (allowMissing && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict) return null;
        if (!response.IsSuccessStatusCode) throw new LcuApiException(response.StatusCode, operation);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        if (document.RootElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ||
            LcuJson.Get(document.RootElement, "errorCode").ValueKind != JsonValueKind.Undefined)
            throw new JsonException(operation + "未返回有效数据。");
        return document.RootElement.Clone();
    }

    public async Task<string> GetPhaseAsync(CancellationToken token = default)
    {
        var data = await ReadAsync("/lol-gameflow/v1/gameflow-phase", "读取游戏阶段", token);
        return data!.Value.GetString() ?? "None";
    }

    public async Task<PlayerProfile> GetCurrentProfileAsync(CancellationToken token = default)
        => LcuJson.ParseProfile((await ReadAsync("/lol-summoner/v1/current-summoner", "读取个人资料", token))!.Value);

    /// <summary>读取当前客户端安装的游戏版本，保留构建号与分支信息供界面说明。</summary>
    public async Task<string> GetGameVersionAsync(CancellationToken token = default)
    {
        var data = await ReadAsync("/lol-patch/v1/game-version", "读取游戏版本", token);
        var version = data!.Value.ValueKind == JsonValueKind.String ? data.Value.GetString()?.Trim() : null;
        if (string.IsNullOrWhiteSpace(version) || !Version.TryParse(version.Split('+')[0], out _))
            throw new JsonException("客户端未返回有效的游戏版本。");
        return version;
    }

    /// <summary>从已认证的本机客户端读取召唤师头像；资源不存在时返回 null，其他 HTTP 错误保留失败原因。</summary>
    public async Task<byte[]?> GetProfileIconAsync(int profileIconId, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(profileIconId);
        // 头像与英雄使用不同资源目录，ID 为 0 也是有效头像，不能按英雄图标查找。
        using var response = await _client.GetAsync($"/lol-game-data/assets/v1/profile-icons/{profileIconId}.jpg", token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw new LcuApiException(response.StatusCode, "读取召唤师头像");
        return await response.Content.ReadAsByteArrayAsync(token);
    }

    public async Task<PlayerProfile> ResolvePlayerAsync(RosterMember member, CancellationToken token)
    {
        if (member.IsAnonymous) throw new InvalidOperationException("匿名玩家不能查询身份和战绩。");
        var path = member.SummonerId > 0 ? $"/lol-summoner/v1/summoners/{member.SummonerId}" :
            !string.IsNullOrWhiteSpace(member.Puuid) ? "/lol-summoner/v2/summoners/puuid/" + Uri.EscapeDataString(member.Puuid) :
            "/lol-summoner/v1/summoners?name=" + Uri.EscapeDataString(member.Name);
        var profile = LcuJson.ParseProfile((await ReadAsync(path, "读取玩家身份", token))!.Value);
        if (string.IsNullOrWhiteSpace(profile.Puuid)) throw new JsonException("玩家身份响应缺少 PUUID。");
        return profile;
    }

    public Task<IReadOnlyList<MatchRecord>> GetHistoryAsync(PlayerProfile player, CancellationToken token = default)
        => ReadHistoryRangeAsync(player, 15, true, token);

    /// <summary>读取已验证的个人战绩范围，返回排序、去重后的全部记录供个人页分页。</summary>
    public Task<IReadOnlyList<MatchRecord>> GetPersonalHistoryAsync(PlayerProfile player, CancellationToken token = default)
        // 0..199 为当前已验证的请求范围；实际数量由客户端决定，不再截断为十五局。
        => ReadHistoryRangeAsync(player, 199, false, token);

    internal async Task<IReadOnlyList<MatchRecord>> ReadHistoryRangeAsync(PlayerProfile player, int endIndex, bool recentOnly, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(player.Puuid)) throw new ArgumentException("玩家缺少可用标识。", nameof(player));
        var root = (await ReadAsync("/lol-match-history/v1/products/lol/" + Uri.EscapeDataString(player.Puuid) + $"/matches?begIndex=0&endIndex={endIndex}", recentOnly ? "读取最近十五局" : "读取个人战绩", token))!.Value;
        return LcuJson.ParseHistory(root, player.Puuid, player.SummonerId, recentOnly)
            .Select(x => x with { ChampionName = ChampionName(x.ChampionId) }).ToArray();
    }

    public async Task LoadChampionsAsync(CancellationToken token)
    {
        var root = (await ReadAsync("/lol-game-data/assets/v1/champions.json", "读取英雄名称", token))!.Value;
        if (root.ValueKind != JsonValueKind.Array) throw new JsonException("英雄列表不是数组。");
        _champions = root.EnumerateArray().Where(x => LcuJson.Number(x, "id") > 0)
            .ToDictionary(x => (int)LcuJson.Number(x, "id"), x => LcuJson.Text(x, "name"));
    }

    public string ChampionName(int id) => id == 0 ? "尚未选择" : _champions.TryGetValue(id, out var name) ? name : $"英雄 {id}";

    /// <summary>读取一场历史对局的全员详情，与正在进行的对局名单无关。</summary>
    public async Task<MatchDetails> GetMatchDetailsAsync(long gameId, PlayerProfile self, CancellationToken token = default)
    {
        if (gameId <= 0) throw new ArgumentOutOfRangeException(nameof(gameId));
        var root = (await ReadAsync($"/lol-match-history/v1/games/{gameId}", "读取对局全员详情", token))!.Value;
        var details = LcuJson.ParseMatchDetails(root, self.Puuid, self.SummonerId);
        if (details.GameId != gameId) throw new JsonException("返回的对局详情与选择记录不一致。");
        return details with { Players = details.Players.Select(x => x with
            { Record = x.Record with { ChampionName = ChampionName(x.Record.ChampionId) } }).ToArray() };
    }

    public async Task<string> GetRankSummaryAsync(CancellationToken token)
    {
        return (await GetPlayerRanksAsync(null, token)).Summary;
    }

    /// <summary>本人传 null 读取当前账号，其他玩家须先确认客户端公开的身份。</summary>
    public async Task<PlayerRanks> GetPlayerRanksAsync(string? puuid, CancellationToken token)
    {
        if (puuid is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(puuid);
        }
        var path = puuid is null ? "/lol-ranked/v1/current-ranked-stats" :
            "/lol-ranked/v1/ranked-stats/" + Uri.EscapeDataString(puuid);
        var root = (await ReadAsync(path, "读取排位数据", token))!.Value;
        var queues = LcuJson.Get(root, "queueMap");
        (string Label, int? Points) Rank(string queue)
        {
            var data = LcuJson.Get(queues, queue);
            var tier = LcuJson.Text(data, "tier").ToUpperInvariant();
            if (data.ValueKind != JsonValueKind.Object)
            {
                return ("未提供", null);
            }
            var chinese = tier switch { "IRON" => "黑铁", "BRONZE" => "青铜", "SILVER" => "白银", "GOLD" => "黄金", "PLATINUM" => "铂金", "EMERALD" => "翡翠", "DIAMOND" => "钻石", "MASTER" => "大师", "GRANDMASTER" => "宗师", "CHALLENGER" => "王者", "" or "NONE" or "UNRANKED" => "未定级", _ => "未提供" };
            if (chinese is "未定级" or "未提供")
            {
                return (chinese, null);
            }
            var division = LcuJson.Text(data, "division");
            var label = string.IsNullOrWhiteSpace(division) || division == "NA" ? chinese : $"{chinese} {division}";
            return (label, LcuJson.OptionalStat(data, "leaguePoints"));
        }
        var solo = Rank("RANKED_SOLO_5x5");
        var flex = Rank("RANKED_FLEX_SR");
        return new PlayerRanks(solo.Label, flex.Label, solo.Points, flex.Points);
    }

    public (long Id, int Queue) CurrentGame { get; private set; }
    public int CurrentMayhemChampionId { get; private set; }

    /// <summary>只认本局结算通知。缺失、跳过更新和真实的零胜点需要区分。</summary>
    public async Task<int?> GetLeaguePointsDeltaAsync(long gameId, int queueId, CancellationToken token)
    {
        if (gameId <= 0 || queueId is not (420 or 440))
        {
            return null;
        }
        var data = await ReadAsync("/lol-ranked/v1/current-lp-change-notification", "读取胜点变化", token, allowMissing: true);
        if (data is not { } item || LcuJson.Number(item, "gameId") != gameId ||
            LcuJson.Text(item, "queueType") != (queueId == 420 ? "RANKED_SOLO_5x5" : "RANKED_FLEX_SR") ||
            LcuJson.Text(item, "changeReason") != "GAME_END" ||
            LcuJson.Text(item, "notifyReason").StartsWith("LEAGUE_POINTS_UPDATE_SKIPPED", StringComparison.Ordinal))
        {
            return null;
        }
        var delta = LcuJson.Get(item, "leaguePointsDelta");
        return delta.ValueKind == JsonValueKind.Number && delta.TryGetInt32(out var points) ? points : null;
    }

    public async Task<IReadOnlyList<RosterMember>> GetRosterAsync(string phase, PlayerProfile self, CancellationToken token)
    {
        CurrentGame = default;
        CurrentMayhemChampionId = 0;
        if (phase is not ("ChampSelect" or "GameStart" or "InProgress" or "Reconnect"))
        {
            return [];
        }
        var selecting = phase == "ChampSelect";
        var root = await ReadAsync(selecting ? "/lol-champ-select/v1/session" : "/lol-gameflow/v1/session", "读取队伍", token, allowMissing: true);
        // 复用本轮已读会话。赛后只能按实际观察到的对局编号取详情，不能把历史首局当成本场。
        if (!selecting && root is not null)
        {
            var game = LcuJson.Get(root.Value, "gameData");
            var id = LcuJson.Number(game, "gameId");
            if (id > 0)
            {
                CurrentGame = (id, (int)LcuJson.Number(LcuJson.Get(game, "queue"), "id"));
                if (CurrentGame.Queue == 2400 && phase is "InProgress" or "Reconnect")
                {
                    CurrentMayhemChampionId = LcuJson.MayhemChampion(game, self);
                }
            }
        }
        var roster = root is not null ? LcuJson.ParseRoster(root.Value, phase, self.Puuid, self.SummonerId) : [];
        if (roster.Count > 0 || selecting || phase == "GameStart") return roster;
        var live = await ReadAsync("/liveclientdata/playerlist", "读取游戏内玩家", token, allowMissing: true, client: _gameClient);
        if (live is null || live.Value.ValueKind != JsonValueKind.Array) return [];
        var players = live.Value.EnumerateArray().ToArray();
        var ownTeam = players.FirstOrDefault(x => LcuJson.Text(x, "riotId") == self.Name);
        var teamName = LcuJson.Text(ownTeam, "team");
        return players.Select((x, index) => new RosterMember(
            string.IsNullOrWhiteSpace(teamName) ? LcuJson.Text(x, "team") == "ORDER" ? "蓝方" : "红方" : LcuJson.Text(x, "team") == teamName ? "队友" : "对手",
            index, 0, "", LcuJson.Text(x, "riotId"), 0, string.IsNullOrWhiteSpace(LcuJson.Text(x, "riotId")))).ToArray();
    }

    /// <summary>每次轮询读取确认状态，发送前复核阶段、本人响应与开关。</summary>
    public async Task<string> CheckAndAcceptAsync(Func<bool> isEnabled, string phase, CancellationToken cancellationToken = default)
    {
        _acceptance.ObservePhase(phase);
        if (phase != "ReadyCheck" || !isEnabled()) return "";

        // 两轮弹窗之间可能没有采到 Matchmaking。即使已发送也继续观察，不能靠一次写入锁住所有后续弹窗。
        var current = await ReadReadyResponseAsync(cancellationToken);
        if (current != "None") return ReadyResponseMessage(current);
        if (_acceptance.AwaitingConfirmation) return "自动接受尚未确认，请在客户端查看，本轮不重复提交。";

        var latestPhase = await GetPhaseAsync(cancellationToken);
        _acceptance.ObservePhase(latestPhase);
        if (latestPhase != "ReadyCheck" || !isEnabled()) return "";
        // 复核期间可能已经手动接受或拒绝；新一轮未响应也必须连续两次读到，避免单次回退误触发。
        var latest = await ReadReadyResponseAsync(cancellationToken);
        if (!isEnabled()) return "";
        if (latest != "None") return ReadyResponseMessage(latest);
        cancellationToken.ThrowIfCancellationRequested();
        if (_acceptance.Accepted) _acceptance.Reset();

        // 先标记尝试，网络中断、超时和服务端错误均可能已生效，不能按未提交处理。
        _acceptance.Attempted = true;
        using var response = await _client.PostAsync("/lol-matchmaking/v1/ready-check/accept", null, cancellationToken);
        if (response.IsSuccessStatusCode) return "已提交自动接受，等待客户端确认。";
        if (!_acceptance.RetryUsed && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            // 只在下一轮监控重新满足全部条件后补试一次，不在当前调用里连续写入。
            _acceptance.RetryUsed = true;
            _acceptance.Attempted = false;
            return $"自动接受被拒绝（HTTP {(int)response.StatusCode}），将复核后重试一次。";
        }
        throw new LcuApiException(response.StatusCode, "自动接受对局");
    }

    private static string ReadyResponseMessage(string response) => response switch
    {
        "Accepted" => "客户端已确认接受对局。",
        "Declined" => "本次对局已拒绝。",
        "Ended" => "本轮对局确认已结束。",
        _ => "自动接受：等待客户端提供确认状态。"
    };

    private async Task<string> ReadReadyResponseAsync(CancellationToken token)
    {
        var ready = await ReadAsync("/lol-matchmaking/v1/ready-check", "读取对局确认", token, allowMissing: true);
        if (ready is null) return "";
        var state = LcuJson.Text(ready.Value, "state");
        if (state is "StrangerNotReady" or "PartyNotReady" or "EveryoneReady")
        {
            _acceptance.Reset();
            return "Ended";
        }
        if (state != "InProgress") return "";
        var response = LcuJson.Text(ready.Value, "playerResponse");
        if (response == "Accepted") _acceptance.Accepted = true;
        return response;
    }

    public void Dispose()
    {
        _client.Dispose();
        _gameClient.Dispose();
        _resourceClient.Dispose();
    }
}

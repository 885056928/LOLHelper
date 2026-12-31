using System.Text.Json;
using LCU_API;

namespace Main.Diagnostics;

internal static class LiveProbe
{
    /// <summary>读取指定英雄的真实推荐；未启动客户端时只使用已记录安装版本，不发送游戏操作。</summary>
    public static async Task<string> MayhemChampionRecommendationsAsync(int championId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var connection = await LcuConnectionDiscovery.DiscoverAsync(timeout.Token);
        using var api = connection is not null ? new LcuClient(connection) :
            new LcuClient(new System.Net.Http.HttpClient { BaseAddress = new Uri("https://127.0.0.1:12345") });
        var version = connection is not null ? await api.GetGameVersionAsync(timeout.Token) :
            IconDatabase.Read(IconDatabase.DefaultDirectory)?.GameVersion ?? throw new InvalidOperationException("没有已记录的游戏版本，请先连接客户端。");
        var result = await api.GetMayhemRankingsAsync(version, LcuClient.MayhemRankingDirectory, token: timeout.Token);
        var champion = result.Rankings.Champions.FirstOrDefault(x => x.ChampionId == championId)
            ?? throw new InvalidOperationException("榜单未收录指定英雄。");
        var recommendations = await api.GetMayhemChampionRecommendationsAsync(champion, result.Rankings.Patch, LcuClient.MayhemRankingDirectory, token: timeout.Token);
        return JsonSerializer.Serialize(new { Status = "Passed", ReadOnly = true, GameVersion = version,
            VersionSource = connection is null ? "已记录安装版本" : "当前客户端", result.IsStale, result.CheckedAt, result.Message,
            result.Rankings, Recommendations = recommendations }, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>只读验证海克斯模式与排行榜，不启动自动接受、点赞或开始匹配。</summary>
    public static async Task<string> MayhemRankingsAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var connection = await LcuConnectionDiscovery.DiscoverAsync(timeout.Token);
        if (connection is null) throw new InvalidOperationException("请先打开已登录的英雄联盟客户端。");
        using var api = new LcuClient(connection);
        var version = await api.GetGameVersionAsync(timeout.Token);
        var phase = await api.GetPhaseAsync(timeout.Token);
        var awaiting = false;
        if (phase == "ChampSelect")
        {
            var profile = await api.GetCurrentProfileAsync(timeout.Token);
            awaiting = (await api.GetMayhemSelectionAsync(profile, timeout.Token)).IsAwaitingChampion;
        }
        var result = await api.GetMayhemRankingsAsync(version, LcuClient.MayhemRankingDirectory, token: timeout.Token);
        // 隐藏窗口只验证从UX进程到实际窗口的定位，不弹出界面、不更改客户端位置。
        var placement = new Views.MayhemRankingsWindow(new ViewModels.MayhemRankingsViewModel());
        var clientWindowLocated = Views.ClientSidePlacement.Follow(placement, connection.ClientWindowProcessId);
        placement.Close();
        return JsonSerializer.Serialize(new { Status = "Passed", ReadOnly = true, Phase = phase, AwaitingChampion = awaiting,
            ClientWindowLocated = clientWindowLocated, GameVersion = version, result.IsStale, result.CheckedAt, result.Message, result.Rankings }, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>仅执行资料库版本检查与资源更新，不启动主窗口监控或发送游戏操作。</summary>
    public static async Task<string> UpdateIconsAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var connection = await LcuConnectionDiscovery.DiscoverAsync(timeout.Token);
        if (connection is null) throw new InvalidOperationException("请先打开已登录的英雄联盟客户端。");
        using var api = new LcuClient(connection);
        var version = await api.GetGameVersionAsync(timeout.Token);
        var bundled = Assets.GameIconCatalog.BundledEntries.Select(entry => new IconDatabaseEntry(entry.Category, entry.Id, entry.Name,
            entry.File, entry.Variant, entry.Description, entry.SourceUrl, true, Sha256: entry.Sha256)).ToArray();
        var result = await api.UpdateIconDatabaseAsync(version, IconDatabase.DefaultDirectory, bundled, ViewModels.MainViewModel.ValidateIconImage, token: timeout.Token);
        return JsonSerializer.Serialize(new { Status = "Passed", Version = version, result.Changed, result.Database.ResourceVersion,
            result.Database.UpdatedAt, Count = result.Database.Entries.Count });
    }

    internal static async Task<object> ProbeMatchAsync(LcuClient api, PlayerProfile player, MatchRecord? match,
        MatchDetails? details, CancellationToken token)
    {
        var replay = "Skipped";
        var timeline = "Skipped";
        MatchTimeline? data = null;
        if (match is { GameId: > 0 })
        {
            // 可选接口单独报告，不记录账号、场次、令牌、原始响应或错误正文。
            try
            {
                replay = await api.ProbeReplayAsync(match.GameId, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                replay = ex.GetType().Name;
            }
            if (details?.Players.Count > 0 && details.GameId == match.GameId)
            {
                try
                {
                    data = await api.GetTimelineAsync(player, match, details.Players, token);
                    timeline = data.Detailed ? "Detailed" : "Local";
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    timeline = ex.GetType().Name;
                }
            }
        }
        return new { Replay = replay, Timeline = timeline, Frames = data?.Frames.Count ?? 0,
            Events = data?.Events.Count ?? 0, Positions = data?.Positions.Count ?? 0 };
    }

    public static async Task<string> RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var stage = "发现客户端";
        try
        {
        var connection = await LcuConnectionDiscovery.DiscoverAsync(timeout.Token);
        if (connection is null) return JsonSerializer.Serialize(new { Status = "Skipped", Reason = "没有运行的英雄联盟客户端。" });
        using var api = new LcuClient(connection);
        stage = "读取阶段";
        var phase = await api.GetPhaseAsync(timeout.Token);
        stage = "读取个人资料";
        var player = await api.GetCurrentProfileAsync(timeout.Token);
        stage = "读取召唤师头像";
        var profileModel = new ViewModels.MainViewModel();
        profileModel.ApplyProfile(player);
        // 复用界面的解码流程；诊断只记录结果和尺寸，不保存头像或账号标识。
        await profileModel.LoadProfileIconAsync(api, player, timeout.Token);
        var profileIcon = profileModel.ProfileIcon as System.Windows.Media.Imaging.BitmapSource;
        stage = "读取最近战绩";
        var history = await api.GetPersonalHistoryAsync(player, timeout.Token);
        stage = "读取队伍";
        var roster = await api.GetRosterAsync(phase, player, timeout.Token);
        stage = "读取历史对局全员详情";
        var details = history.Count > 0 ? await api.GetMatchDetailsAsync(history[0].GameId, player, timeout.Token) : null;
        var diagnostics = await ProbeMatchAsync(api, player, history.FirstOrDefault(), details, timeout.Token);
        return JsonSerializer.Serialize(new { Status = "Passed", Phase = phase, HistoryCount = history.Count,
            MatchDiagnostics = diagnostics,
            ProfileIconLoaded = profileIcon is not null, ProfileIconWidth = profileIcon?.PixelWidth ?? 0,
            ProfileIconHeight = profileIcon?.PixelHeight ?? 0,
            ProfileExperienceAvailable = profileModel.HasProfileExperience,
            ProfileExperiencePercent = profileModel.ProfileExperiencePercent,
            ExperienceMatchesClientPercent = player.PercentCompleteForNextLevel is { } clientPercent
                ? (bool?)(Math.Abs(profileModel.ProfileExperiencePercent - clientPercent) <= 1) : null,
            RosterCount = roster.Count, AnonymousCount = roster.Count(x => x.IsAnonymous),
            MatchesWithItems = history.Count(x => x.ItemIds.Count > 0), MatchesWithPerks = history.Count(x => x.PerkIds.Count > 0),
            DetailPlayerCount = details?.Players.Count ?? 0,
            DetailSelfCount = details?.Players.Count(x => x.IsSelf) ?? 0,
            DetailPlayersWithItems = details?.Players.Count(x => x.Record.ItemIds.Count > 0) ?? 0,
            DetailPlayersWithPerks = details?.Players.Count(x => x.Record.PerkIds.Count > 0) ?? 0,
            DetailPlayersWithAugments = details?.Players.Count(x => x.Record.AugmentIds.Count > 0) ?? 0,
            ReadOnly = true }, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { Status = "Failed", Stage = stage, ErrorType = ex.GetType().Name, ReadOnly = true });
        }
    }
}

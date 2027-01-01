using System.Text.Json;
using System.Net;
using System.Net.Http;
using LCU_API;
using Main.ViewModels;

namespace Main.Diagnostics;

internal static class SelfTests
{
    public static async Task<string> RunAsync()
    {
        // 打包自检验证随包资料，不让用户随后下载的版本改变固定测试样本；不改动磁盘资料库。
        Assets.GameIconCatalog.ApplyDatabase(new IconDatabase("", "", DateTimeOffset.UtcNow, []), IconDatabase.DefaultDirectory);
        await MatchHistoryDatabaseTests.RunAsync();
        await SettingsTests.RunAsync();
        await PersonalStatsTests.RunAsync();
        await AdvancedHistoryTests.RunAsync();
        await GameAssistantTests.RunAsync();
        await DraftTests.RunAsync();
        await ReplayTests.RunAsync();
        await MatchReviewTests.RunAsync();
        await AdviceTests.RunAsync();
        await AugmentStatsTests.RunAsync();
        await HistoryFilterTests.RunAsync();
        await PlayerAnalysisTests.RunAsync();
        await MayhemRecommendationTests.RunAsync();
        await MayhemRankingTests.RunAsync();
        await AugmentOverlayTests.RunAsync();
        await MayhemAdviceTests.RunAsync();
        await AutoMatchmakingTests.RunAsync();
        await GameVersionTests.RunAsync();
        await IconDatabaseTests.RunAsync();
        await AutoHonorTests.RunAsync();
        await AnalysisCardTests.RunAsync();
        (int Id, string Name)[] queueNames =
        [
            (0, "训练模式"), (420, "单双排位"), (430, "匹配模式"), (440, "灵活排位"),
            (450, "极地大乱斗"), (4310, "经典模式"), (900, "无限乱斗"), (1020, "克隆大作战"), (1100, "单人排位"),
            (1160, "双人排位"), (1400, "魔典大作战"), (1700, "斗魂竞技场"), (1900, "无限火力"), (2400, "海克斯大乱斗")
        ];
        foreach (var (id, name) in queueNames)
            Equal(LcuJson.QueueName(id, "KIWI"), name, $"模式 {id} 优先显示指定中文名称");
        Equal(LcuJson.QueueName(99999, "KIWI"), "99999", "未收录模式只显示编号，不泄露内部模式名称");
        Equal(LcuJson.QueueName(400), "征召匹配", "保留已有额外模式名称");
        await ProfileIconTests.RunAsync();
        await PersonalPageTests.RunAsync();
        using var history = JsonDocument.Parse("""
            {"games":{"games":[{"gameId":17,"gameCreation":1760000000000,"queueId":420,"gameDuration":1800,
            "participantIdentities":[{"participantId":1,"player":{"puuid":"other","summonerId":9}},{"participantId":2,"player":{"puuid":"self","summonerId":8}}],
            "participants":[{"participantId":1,"championId":1,"stats":{"win":false,"kills":99,"deaths":1,"assists":0}},
            {"participantId":2,"championId":103,"spell1Id":4,"spell2Id":14,"stats":{"win":true,"kills":7,"deaths":2,"assists":11,"totalMinionsKilled":150,"neutralMinionsKilled":20,
            "item0":3089,"item1":3020,"item2":0,"item3":3157,"item4":0,"item5":0,"item6":3363,
            "perk0":8112,"perk1":8126,"perk2":8138,"perk3":8135,"perk4":8226,"perk5":8210,"perkPrimaryStyle":8100,"perkSubStyle":8200,"statPerk0":5008}}]}]}}
            """);
        var matches = LcuJson.ParseHistory(history.RootElement, "self", 8);
        Equal(matches.Count, 1, "解析一条记录");
        Equal(matches[0].Kills, 7, "统计必须属于查询玩家，不能取第一名参与者");
        Equal(matches[0].CreepScore, 170, "补刀包含野怪");
        Equal(matches[0].Win, true, "本人胜负");
        Equal(matches[0].Mode, "单双排位", "队列名");
        Equal(matches[0].ItemIds[0], 3089, "装备必须来自查询玩家");
        Equal(matches[0].ItemIds[2], 0, "保留真实空装备槽");
        Equal(matches[0].SpellIds.SequenceEqual(new[] { 4, 14 }), true, "读取本人召唤师技能");
        Equal(matches[0].PerkIds.Contains(8112), true, "读取基石符文");
        Equal(matches[0].PerkIds.Contains(8100), true, "读取主系符文");
        using var detail = JsonDocument.Parse("""
            {"gameId":17,"gameCreation":1760000000000,"queueId":420,"gameDuration":1800,
            "participantIdentities":[{"participantId":2,"player":{"puuid":"self","summonerId":8,"gameName":"本人","tagLine":"CN1"}},
            {"participantId":1,"player":{"puuid":"other","summonerId":9,"gameName":"对手","tagLine":"CN2"}}],
            "participants":[{"participantId":1,"teamId":100,"championId":64,"stats":{"win":false,"kills":99,"deaths":1,"assists":0,"item0":3078,"perk0":8005}},
            {"participantId":2,"teamId":200,"championId":103,"spell1Id":4,"stats":{"win":true,"kills":7,"deaths":2,"assists":11,
            "item0":3089,"perk0":8112,"goldEarned":15000,"totalDamageDealtToChampions":25000}}]}
            """);
        var fullMatch = LcuJson.ParseMatchDetails(detail.RootElement, "self", 8);
        Equal(fullMatch.Players.Count, 2, "详情保留该局全部玩家");
        Equal(fullMatch.Players.Single(x => x.ParticipantId == 2).Puuid, "self", "身份列表乱序时按编号匹配 PUUID");
        using var kiwiHistory = JsonDocument.Parse(history.RootElement.GetRawText().Replace("\"queueId\":420", "\"queueId\":2400,\"gameMode\":\"KIWI\""));
        Equal(LcuJson.ParseHistory(kiwiHistory.RootElement, "self", 8)[0].Mode, "海克斯大乱斗", "个人战绩解析 KIWI 队列为中文模式");
        using var kiwiDetails = JsonDocument.Parse(detail.RootElement.GetRawText().Replace("\"queueId\":420", "\"queueId\":2400,\"gameMode\":\"KIWI\""));
        Equal(LcuJson.ParseMatchDetails(kiwiDetails.RootElement, "self", 8).Players.All(x => x.Record.Mode == "海克斯大乱斗"), true, "全员历史详情统一显示中文模式");
        Equal(fullMatch.Players.Single(x => x.IsSelf).Team, "队友", "本人红方时正确识别历史队伍");
        Equal(fullMatch.Players.Single(x => x.IsSelf).Record.ItemIds[0], 3089, "详情按 participantId 归属装备");
        Equal(fullMatch.Players.Single(x => !x.IsSelf).Record.PerkIds[0], 8005, "对手符文来自对手统计");
        Equal(fullMatch.Players.Single(x => !x.IsSelf).Name, "对手#CN2", "详情按 participantId 归属玩家名");
        Equal(fullMatch.Players.Single(x => x.IsSelf).DamageToChampions, 25000, "详情输出对英雄伤害");
        Equal(LcuJson.ParseMatchDetails(detail.RootElement, "missing", 100).Players[0].Team, "蓝方", "历史对局无本人时不猜测队友");
        using var partialDetail = JsonDocument.Parse("""{"gameId":19,"participants":[{"participantId":1,"teamId":100,"championId":1,"stats":{"kills":1}}]}""");
        var partialPlayer = LcuJson.ParseMatchDetails(partialDetail.RootElement, "self").Players[0];
        Equal(partialPlayer.Name, "身份未提供", "缺失身份时仍可显示公开统计");
        Equal(partialPlayer.Record.PerkIds.Count, 0, "详情缺失符文时不得填充演示数据");
        Equal<int?>(partialPlayer.GoldEarned, null, "金币缺失不得显示成真实零");
        Equal<int?>(partialPlayer.DamageToChampions, null, "伤害缺失不得显示成真实零");
        using var duplicateDetail = JsonDocument.Parse("""{"participants":[{"participantId":1},{"participantId":1}]}""");
        var duplicateRejected = false;
        try { LcuJson.ParseMatchDetails(duplicateDetail.RootElement, "self"); }
        catch (JsonException) { duplicateRejected = true; }
        Equal(duplicateRejected, true, "详情拒绝重复参与者编号以免错配");
        var detailHandler = new MatchDetailsHandler(detail.RootElement.GetRawText());
        using var detailApi = new LcuClient(new HttpClient(detailHandler) { BaseAddress = new Uri("https://127.0.0.1:12345") });
        var fetchedDetails = await detailApi.GetMatchDetailsAsync(17, new PlayerProfile(8, "self", "本人", 1, 1));
        Equal(fetchedDetails.Players.Count, 2, "详情接口调用返回全员统计");
        detailHandler.Body = detailHandler.Body.Replace("\"gameId\":17", "\"gameId\":18");
        var mismatchedGameRejected = false;
        try { await detailApi.GetMatchDetailsAsync(17, new PlayerProfile(8, "self", "本人", 1, 1)); }
        catch (JsonException) { mismatchedGameRejected = true; }
        Equal(mismatchedGameRejected, true, "拒绝将其他场次的数据显示在所选详情中");
        using var manyModes = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            games = new { games = Enumerable.Range(1, 21).Select(i => new
            {
                gameId = i, gameCreation = 1760000000000L + i * 1000L, queueId = i % 2 == 0 ? 450 : 420,
                participants = new[] { new { championId = 103, stats = new { win = true, kills = i, deaths = 1, assists = 2 } } }
            }) }
        }));
        var recent = LcuJson.ParseHistory(manyModes.RootElement, "self");
        Equal(recent.Count, 15, "只显示最近十五局");
        Equal(recent[0].GameId, 21L, "最新对局排在前面");
        Equal(recent[^1].GameId, 7L, "排除十五局以外的旧对局");
        Equal(recent.Select(x => x.QueueId).Distinct().Count(), 2, "不筛选游戏模式");
        var historyHandler = new HistoryHandler(manyModes.RootElement.GetRawText());
        using var historyApi = new LcuClient(new HttpClient(historyHandler) { BaseAddress = new Uri("https://127.0.0.1:12345") });
        var personalHistory = await historyApi.GetPersonalHistoryAsync(new PlayerProfile(8, "self", "本人", 1, 1));
        Equal(historyHandler.LastPath, "/lol-match-history/v1/products/lol/self/matches?begIndex=0&endIndex=199", "个人战绩使用已验证的200条候选范围");
        Equal(personalHistory.Count, 21, "个人页保留接口返回的全部战绩");
        Equal(personalHistory[0].GameId, 21L, "个人战绩继续按时间排序");
        Equal(personalHistory[^1].GameId, 1L, "个人战绩不丢弃第十五局以后的记录");
        await historyApi.GetHistoryAsync(new PlayerProfile(9, "teammate", "队友", 1, 1));
        Equal(historyHandler.LastPath, "/lol-match-history/v1/products/lol/teammate/matches?begIndex=0&endIndex=15", "队友战绩查询范围保持原样");
        await historyApi.GetPersonalHistoryAsync(new PlayerProfile(8, "self /?#", "本人", 1, 1));
        Equal(historyHandler.LastPath, "/lol-match-history/v1/products/lol/self%20%2F%3F%23/matches?begIndex=0&endIndex=199", "玩家标识转义后不能改写路径和查询参数");
        var requestsBeforeInvalidPlayer = historyHandler.RequestCount;
        var emptyPersonalIdentityRejected = false;
        try { await historyApi.GetPersonalHistoryAsync(new PlayerProfile(8, "", "本人", 1, 1)); }
        catch (ArgumentException) { emptyPersonalIdentityRejected = true; }
        Equal(emptyPersonalIdentityRejected, true, "个人战绩缺少玩家标识时明确拒绝");
        Equal(historyHandler.RequestCount, requestsBeforeInvalidPlayer, "无效个人标识不发请求");
        historyHandler.StatusCode = HttpStatusCode.NotFound;
        var personalHistoryHttpErrorPreserved = false;
        try { await historyApi.GetPersonalHistoryAsync(new PlayerProfile(8, "self", "本人", 1, 1)); }
        catch (LcuApiException ex) { personalHistoryHttpErrorPreserved = ex.StatusCode == HttpStatusCode.NotFound; }
        Equal(personalHistoryHttpErrorPreserved, true, "个人接口失败保留HTTP错误而非伪报空战绩");

        using var roster = JsonDocument.Parse("""
            {"myTeam":[{"cellId":0,"summonerId":8,"puuid":"self","championId":103},
            {"cellId":1,"summonerId":9,"puuid":"hidden","nameVisibilityType":"HIDDEN","gameName":"不应显示"},
            {"cellId":2,"summonerId":10,"puuid":"visible","nameVisibilityType":"VISIBLE","gameName":"可见玩家","tagLine":"CN1"}],"theirTeam":[]}
            """);
        var members = LcuJson.ParseRoster(roster.RootElement, "ChampSelect", "self");
        Equal(members.Count, 3, "队伍人数");
        Equal(members[0].IsAnonymous, false, "本人可见");
        Equal(members[1].IsAnonymous, true, "即使有标识也不分析匿名玩家");
        Equal(members[1].Puuid, "", "匿名标识不得传入后续接口");
        Equal(members[2].Name, "可见玩家#CN1", "可见 Riot ID");
        using var unknownRoster = JsonDocument.Parse("""{"myTeam":[{"cellId":0,"summonerId":9,"puuid":"internal"}]}""");
        Equal(LcuJson.ParseRoster(unknownRoster.RootElement, "ChampSelect", "self")[0].IsAnonymous, true, "可见性不明时不查询内部标识");
        using var namedUnknown = JsonDocument.Parse("""{"myTeam":[{"cellId":0,"summonerId":9,"puuid":"internal","nameVisibilityType":"UNKNOWN","gameName":"占位名称"}]}""");
        Equal(LcuJson.ParseRoster(namedUnknown.RootElement, "ChampSelect", "self")[0].IsAnonymous, true, "占位名称不能证明身份公开");
        using var gameRoster = JsonDocument.Parse("""{"gameData":{"teamOne":[{"summonerId":9,"puuid":"opponent"}],"teamTwo":[{"summonerId":8,"puuid":"self"}]}}""");
        Equal(LcuJson.ParseRoster(gameRoster.RootElement, "GameStart", "self")[0].Team, "对手", "本人在红方时队伍归属正确");
        using var emptyHistory = JsonDocument.Parse("""{"games":{"games":[]}}""");
        Equal(LcuJson.ParseHistory(emptyHistory.RootElement, "self").Count, 0, "真实空记录");
        var wrongIdentityRejected = false;
        try { LcuJson.ParseHistory(history.RootElement, "missing", 100); }
        catch (JsonException) { wrongIdentityRejected = true; }
        Equal(wrongIdentityRejected, true, "不能将其他玩家的数据归到查询者");
        Equal(LcuConnectionDiscovery.ParseLockfile("LeagueClient:10:65536:secret:https"), null, "无效端口");
        Equal(LcuConnectionDiscovery.ParseLockfile("LeagueClient:10:1234:secret:http"), null, "拒绝非 HTTPS 凭据");
        Equal(LcuConnectionDiscovery.ParseLockfile("LeagueClient:10:1234:secret:https")!.Port, 1234, "有效 lockfile");
        var acceptance = new ReadyCheckAcceptanceState();
        var handler = new ReadyCheckHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") };
        using var api = new LcuClient(http, acceptance);
        await api.CheckAndAcceptAsync(() => false, "ReadyCheck");
        Equal(handler.PostCount, 0, "关闭自动接受时不得写入");
        await api.CheckAndAcceptAsync(() => true, "ChampSelect");
        Equal(handler.PostCount, 0, "选人阶段不得接受");
        handler.PlayerResponse = "Accepted";
        await api.CheckAndAcceptAsync(() => true, "ReadyCheck");
        Equal(handler.PostCount, 0, "已接受不重复发送");
        handler.PlayerResponse = "None";
        await api.CheckAndAcceptAsync(() => true, "ReadyCheck");
        await api.CheckAndAcceptAsync(() => true, "ReadyCheck");
        Equal(handler.PostCount, 1, "同一 ReadyCheck 只发送一次");
        await api.CheckAndAcceptAsync(() => true, "Lobby");
        await api.CheckAndAcceptAsync(() => true, "ReadyCheck");
        Equal(handler.PostCount, 2, "新的 ReadyCheck 可以再次接受");
        await api.CheckAndAcceptAsync(() => true, "Lobby");
        handler.FailPost = true;
        var writeFailed = false;
        try
        {
            await api.CheckAndAcceptAsync(() => true, "ReadyCheck");
        }
        catch (HttpRequestException)
        {
            writeFailed = true;
        }
        await api.CheckAndAcceptAsync(() => true, "ReadyCheck");
        Equal(writeFailed, true, "不确定的接受响应不能伪报成功");
        Equal(handler.PostCount, 3, "接受响应丢失后不盲目重试");

        var enabled = true;
        var toggledHandler = new ReadyCheckHandler { PhaseRead = () => enabled = false };
        using var toggledApi = new LcuClient(new HttpClient(toggledHandler) { BaseAddress = new Uri("https://127.0.0.1:12345") });
        await toggledApi.CheckAndAcceptAsync(() => enabled, "ReadyCheck");
        Equal(toggledHandler.PostCount, 0, "读取期间关闭开关后不得接受");
        var reconnectHandler = new ReadyCheckHandler();
        using var reconnectApi = new LcuClient(new HttpClient(reconnectHandler) { BaseAddress = new Uri("https://127.0.0.1:12345") }, acceptance);
        await reconnectApi.CheckAndAcceptAsync(() => true, "ReadyCheck");
        Equal(reconnectHandler.PostCount, 0, "同一确认轮次重连后不重复未知结果的写入");
        await CheckReadyCheckRecoveryAsync();
        await CheckReadyCheckPriorityAsync();
        using var idOnlyRoster = JsonDocument.Parse("""{"gameData":{"teamOne":[{"summonerId":9}],"teamTwo":[{"summonerId":8}]}}""");
        Equal(LcuJson.ParseRoster(idOnlyRoster.RootElement, "GameStart", "self", 8)[1].Team, "队友", "仅有召唤师 ID 时仍能识别红方本人");
        Equal(LcuJson.ParseRoster(idOnlyRoster.RootElement, "GameStart", "missing", 100)[1].Team, "红方", "未知本人队伍时不猜测归属");

        var model = new ViewModels.MainViewModel();
        model.LoadDemo();
        model.NavigateCommand.Execute("1");
        Equal(model.SelectedPage, 1, "个人战绩导航");
        Equal(model.PersonalCount, 15, "个人战绩数量");
        model.SelectPlayerCommand.Execute(model.Enemies[0]);
        Equal(model.SelectedPlayer, model.Enemies[0], "选择对手查看明细");
        Equal(model.SelectedPlayer!.Matches.Count, 15, "对手明细数量");
        Equal(model.Allies[0].IsSelected, false, "切换选择状态");
        Equal(Assets.GameIconCatalog.Find("champions", 103)?.Name, "九尾妖狐·阿狸", "按真实英雄 ID 读取完整名称");
        Equal(model.Allies[0].Champion, "九尾妖狐·阿狸", "队伍名单使用英雄完整名称");
        Equal(model.PersonalMatches[0].ChampionName, "九尾妖狐·阿狸", "个人战绩使用英雄完整名称");
        var namedRow = new ViewModels.PlayerRowViewModel(new RosterMember("队友", 0, 1, "test", "测试", 1, false)) { Champion = "安妮" };
        namedRow.SetHistory([new MatchRecord(1, DateTimeOffset.UtcNow, 103, "阿狸", 420, "单双排", true, 1, 1, 1, 1, 1)]);
        Equal(namedRow.Champion, "黑暗之女·安妮", "客户端简称按当前英雄 ID 转换");
        Equal(namedRow.Matches[0].ChampionName, "九尾妖狐·阿狸", "战绩英雄不能误用当前英雄 ID");
        namedRow.UpdateMember(namedRow.Member with { ChampionId = 0 }, "尚未选择");
        Equal(namedRow.Champion, "尚未选择", "未选择英雄保留状态提示");
        namedRow.UpdateMember(namedRow.Member with { ChampionId = 999999 }, "新英雄");
        Equal(namedRow.Champion, "新英雄", "未收录英雄保留客户端名称");
        Equal(Assets.GameIconCatalog.Entries.Count(x => x.Category == "champions"), 173, "完整收录 16.19 英雄目录");
        Equal(Assets.GameIconCatalog.Entries.Where(x => x.Category == "champions").All(x => x.Description.Contains("英雄故事") && x.Description.Contains("基础魔抗") && x.Description.Contains("资料版本：16.19")), true, "每位英雄保留故事、属性与资料版本");
        Equal(Assets.GameIconCatalog.Find("items", 3089)?.Name, "灭世者的死亡之帽", "按真实装备 ID 读取本地图标");
        foreach (var (category, id) in new[] { ("items", 2530), ("items", 3040), ("items", 3042), ("items", 3121), ("items", 220013),
            ("runes", 8339), ("runes", 8435), ("runes", 8359), ("runes", 8120), ("runes", 8134),
            ("runes", 8430), ("runes", 8138), ("runes", 8124), ("runes", 8136), ("runes", 8472) })
        {
            var restored = Assets.GameIconCatalog.Find(category, id) ?? throw new InvalidOperationException($"战绩图标仍缺失：{category}/{id}");
            var restoredView = new Views.GameIcon { Category = category, IconId = id };
            Equal(restoredView.IconPath, restored.ImagePath, "补充图标按真实类别和ID映射");
            Equal(restoredView.Fallback, "—", "已恢复的战绩图标不再显示问号");
            var decoded = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(restored.ImagePath));
            Equal(decoded.PixelWidth > 0 && decoded.PixelHeight > 0, true, "补充图片可由WPF原生解码");
            Equal(string.IsNullOrWhiteSpace(restored.Description), false, "补充图标同时保留说明");
        }
        Equal(Assets.GameIconCatalog.Find("items", 3040)?.Name, "炽天使之拥", "升级装备保留真实名称而非基础装备");
        Equal(Assets.GameIconCatalog.Find("runes", 8138)?.Name, "眼球收集器", "历史符文按原始ID恢复");
        foreach (var id in new[] { 3004, 3018, 3049, 3052, 3055, 3075, 3078, 3081, 3086, 3088,
            3116, 3121, 3123, 3129, 3131, 3132, 3134, 3170, 3171, 3176 })
        {
            var augment = Assets.GameIconCatalog.Find("augments", id) ?? throw new InvalidOperationException($"大乱斗强化图标仍缺失：{id}");
            var view = new Views.GameIcon { Category = "augments", IconId = id };
            Equal(view.IconPath, augment.ImagePath, "大乱斗强化按原始类别和ID加载");
            Equal(view.Fallback, "—", "新增强化不再显示问号");
            var bitmap = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(augment.ImagePath));
            Equal(bitmap.PixelWidth > 0, true, "腾讯强化图片可由WPF原生解码");
            Equal(augment.Description.Contains("效果"), true, "新增强化保留中文效果说明");
            Equal(augment.Description.Contains("{{") || augment.Description.Contains("%i:"), false, "效果说明不泄露网站模板");
        }
        Equal(Assets.GameIconCatalog.Find("augments", 3121)?.Name, "水果化", "强化与相同编号装备分别映射");
        Equal(Assets.GameIconCatalog.Find("items", 3121)?.Name, "末日寒冬", "补充强化不覆盖装备映射");
        Equal(Assets.GameIconCatalog.Find("items", 3089)!.Explanation.Contains("法术强度"), true, "装备图标说明包含实际属性");
        Equal(Assets.GameIconCatalog.Find("summoner-spells", 4)!.Explanation.Contains("冷却"), true, "技能图标说明包含冷却");
        Equal(Assets.GameIconCatalog.Find("masteries", 511)!.Explanation.Contains("强化召唤师技能"), true, "经典天赋保留效果说明");
        Equal(Assets.GameIconCatalog.Entries.All(x => !string.IsNullOrWhiteSpace(x.Description)), true, "每张已有图标均有说明或明确缺失原因");
        var iconView = new Views.GameIcon { Category = "items", IconId = 3089 };
        var compactIcon = (Views.GameIcon)System.Windows.Markup.XamlReader.Parse("""<views:GameIcon xmlns:views="clr-namespace:Main.Views;assembly=Main" Width="20" Height="20" />""");
        Equal(compactIcon.Width, 20d, "全员表格图标服从紧凑尺寸");
        var tooltip = (System.Windows.Controls.ToolTip)iconView.ToolTip;
        tooltip.PlacementTarget = iconView;
        System.Windows.Data.BindingOperations.GetBindingExpression(tooltip, System.Windows.Controls.ContentControl.ContentProperty)!.UpdateTarget();
        Equal((tooltip.Content as string)?.Contains("法术强度"), true, "悬停提示绑定实际装备效果");
        Equal(Assets.GameIconCatalog.Find("items", 0), null, "空装备槽不得显示其他物品图标");
        Equal(Assets.GameIconCatalog.Find("runes", 999999999), null, "未知 ID 保留缺图状态");
        var library = model.IconLibrary;
        library.Category = "champions";
        library.SearchTerm = "黑暗之女";
        Equal(library.Icons.Count, 1, "英雄资料支持按称号搜索");
        Equal(library.SelectedTitle, "黑暗之女·安妮", "选择英雄显示完整名称");
        Equal(library.SelectedDescription.Contains("英雄故事") && library.SelectedDescription.Contains("冷却："), true, "英雄资料显示故事及技能参数");
        library.SearchTerm = "安妮";
        Equal(library.Icons.Count, 1, "英雄资料支持按名字搜索");
        library.Category = "items";
        library.SearchTerm = "3089";
        Equal(library.Icons.Any(x => x.Id == "3089"), true, "部分 ID 搜索包含目标装备");
        Equal(library.Icons.All(x => x.Category == "items"), true, "搜索结果限定在所选分类");
        library.SelectedIcon = library.Icons.First(x => x.Id == "3089");
        Equal(library.SelectedDescription.Contains("法术强度"), true, "选择图标可读取完整说明");
        library.ClearSearchCommand.Execute(null);
        Equal(library.SearchTerm, "", "清除资料搜索");
        Equal(library.Icons.Count, 60, "图标分页限制图片控件数量");
        library.Category = "masteries";
        library.SearchTerm = "不存在的天赋名称";
        Equal(library.Icons.Count, 0, "资料页无结果状态");
        Equal(library.SelectedIcon, null, "无结果时清除旧图标说明");
        var demoDetails = model.CreateMatchDetails(model.PersonalMatches[0]);
        await demoDetails.LoadAsync(CancellationToken.None);
        Equal(demoDetails.Players.Count, 10, "全员详情演示加载");
        Equal(demoDetails.Players.Count(x => x.IsSelf), 1, "全员详情标记本人");
        Equal(demoDetails.Teams.Count, 2, "详情按真实队伍分成两组");
        Equal(demoDetails.Teams[0].Players.Any(x => x.IsSelf), true, "本人所属队伍优先展示");
        Equal(demoDetails.Teams.Sum(x => x.Players.Count), 10, "队伍分组不遗漏全员");
        var groupPlayer = demoDetails.Players[0];
        var incompleteTeam = new MatchTeamViewModel([groupPlayer with { GoldEarned = 0 }, groupPlayer with { GoldEarned = null }]);
        Equal<long?>(incompleteTeam.GoldEarned, null, "金币部分缺失时不冒充完整队伍总数");
        var zeroTeam = new MatchTeamViewModel([groupPlayer with { GoldEarned = 0 }]);
        Equal<long?>(zeroTeam.GoldEarned, 0, "真实零金币仍有效");
        var inconsistentTeam = new MatchTeamViewModel([groupPlayer with { Record = groupPlayer.Record with { Win = true } }, groupPlayer with { Record = groupPlayer.Record with { Win = false } }]);
        Equal<bool?>(inconsistentTeam.Win, null, "队伍胜负冲突时不猜测结果");
        var compactNumber = new Views.CompactNumberConverter();
        var historyItems = new Views.HistoryItemsConverter();
        var filteredItems = (int[])historyItems.Convert(new[] { 3089, 2052, 0, 3020 }, typeof(int[]), null!, System.Globalization.CultureInfo.InvariantCulture);
        Equal(filteredItems.SequenceEqual(new[] { 3089, 0, 3020 }), true, "历史装备仅移除2052，保留其他装备与空槽顺序");
        Equal(compactNumber.Convert(18360, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture), "18.36k", "战绩金币紧凑单位");
        Equal(compactNumber.Convert(0, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture), "0", "紧凑数字保留真实零");
        Equal(compactNumber.Convert(null!, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture), "未提供", "紧凑数字不伪造缺失字段");
        var detailWindow = new Views.MatchDetailsWindow(demoDetails);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeCount = 0;
        detailWindow.Closed += (_, _) => { closeCount++; closed.TrySetResult(); };
        detailWindow.Show();
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(detailWindow.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Equal(System.Windows.Input.ApplicationCommands.Close.CanExecute(null, detailWindow), true, "关闭按钮和 Esc 的关闭命令可执行");
        System.Windows.Input.ApplicationCommands.Close.Execute(null, detailWindow);
        detailWindow.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Equal(closeCount, 1, "重复关闭请求等待清理完成且只关闭一次");
        model.ApplyGamePhase("ChampSelect");
        Equal(model.IsInChampionSelect, true, "英雄选择阶段允许显示独立分析窗口");
        Equal(model.SelectedPage, 1, "进入英雄选择不切换主窗口当前页面");
        model.ApplyGamePhase("GameStart");
        Equal(model.IsInChampionSelect, false, "退出英雄选择立即关闭分析显示状态");
        var mainWindow = new MainWindow(model, demo: true);
        Equal(mainWindow.FindName("ProfileExperienceBar") is System.Windows.Controls.ProgressBar, true, "主页必须展示等级经验进度");
        Equal(mainWindow.FindName("PersonalMatchList") is System.Windows.Controls.ListBox, true, "个人战绩左侧必须提供可选择的简明列表");
        Equal(mainWindow.FindName("PersonalMatchDetails") is System.Windows.Controls.UserControl, true, "个人战绩右侧必须内嵌全员详情");
        var profileAvatar = mainWindow.FindName("ProfileAvatarImage") as System.Windows.Controls.Image
            ?? throw new InvalidOperationException("个人概览必须显示召唤师头像，不能用最近英雄代替。");
        Equal(System.Windows.Data.BindingOperations.GetBinding(profileAvatar, System.Windows.Controls.Image.SourceProperty)?.Path.Path,
            "ProfileIcon", "概览头像绑定账号头像而非战绩英雄");
        mainWindow.Show();
        mainWindow.ApplyTemplate();
        var titleBar = (Views.WindowTitleBar)mainWindow.Template.FindName("WindowTitleBar", mainWindow);
        ((System.Windows.Controls.Button)titleBar.FindName("PinButton")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Equal(mainWindow.Topmost, true, "自定义标题栏可置顶");
        ((System.Windows.Controls.Button)titleBar.FindName("PinButton")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Equal(mainWindow.Topmost, false, "自定义标题栏可取消置顶");
        ((System.Windows.Controls.Button)titleBar.FindName("MaximizeButton")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Equal(mainWindow.WindowState, System.Windows.WindowState.Maximized, "自定义标题栏可最大化");
        ((System.Windows.Controls.Button)titleBar.FindName("MaximizeButton")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Equal(mainWindow.WindowState, System.Windows.WindowState.Normal, "自定义标题栏可还原");
        model.ApplyGamePhase("ChampSelect");
        Views.AnalysisWindow? FindAnalysis() => System.Windows.Application.Current.Windows.OfType<Views.AnalysisWindow>().SingleOrDefault(x => ReferenceEquals(x.DataContext, model));
        var analysisWindow = FindAnalysis() ?? throw new InvalidOperationException("进入英雄选择未创建分析窗口。");
        Equal(analysisWindow.IsVisible, true, "进入英雄选择自动显示独立窗口");
        Equal(ReferenceEquals(analysisWindow.DataContext, model), true, "独立窗口共享主窗口数据监控");
        model.ApplyGamePhase("ChampSelect");
        Equal(FindAnalysis(), analysisWindow, "重复阶段通知不创建多个分析窗口");
        analysisWindow.Close();
        Equal(FindAnalysis(), null, "选人期间允许手动关闭分析窗口");
        ((System.Windows.Controls.Button)mainWindow.FindName("AnalysisButton")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Equal(FindAnalysis()?.IsVisible, true, "选人期间点击导航可以重新打开窗口");
        var retainedAnalysis = FindAnalysis();
        foreach (var gamePhase in new[] { "GameStart", "InProgress", "Reconnect" })
        {
            model.ApplyGamePhase(gamePhase);
            Equal(FindAnalysis(), retainedAnalysis, $"进入 {gamePhase} 保留同一个分析窗口");
            Equal(model.ShowAnalysisEnemies, true, "加载与游戏阶段显示双方区域");
        }
        foreach (var exitPhase in new[] { "EndOfGame", "Lobby", "None" })
        {
            model.ApplyGamePhase(exitPhase);
            Equal(FindAnalysis(), null, $"退出到 {exitPhase} 关闭分析窗口");
            model.ApplyGamePhase("ChampSelect");
            Equal(FindAnalysis()?.IsVisible, true, "再次进入选人可新建窗口");
        }
        model.ApplyGamePhase("None");
        mainWindow.Hide();
        // 主窗口正常关闭会退出整个应用；自检在报告写入后由 App 统一退出。
        return "PASS: 选人对位与阵容/英雄池/多方案/符文专页与恢复保护、海克斯本局推荐/个人与英雄样本/手动选择和组合/版本隔离、玩家标签与开关/高级查询与历史玩家/身份和数据缺失边界、个人趋势与英雄排行/分路和时间分组/排位队列隔离与缺失样本、战绩摘要补全/迟到胜点/只读探测/本机设置与备注备份、时间线归属与降级/离线缓存/经济曲线与阵亡地图联动/并发团战与资源得失/分位置评分/AI 事实引用与定位/流式回复和缓存隔离/多局与选人分析/中文条件解析、强化与组合样本/录像状态与身份复核/自定义评分、实时事件筛选/赛后战报和胜点隔离/出装符文及大乱斗调整、历史遭遇/备注隔离/组队证据/贡献图表；战绩组合筛选/跨页定位/双方段位与匿名保护/残缺详情保护/参与者统计；SQLite 战绩增量同步/离线分页/全员详情/账号隔离/异常回退；连续确认弹窗/临时拒绝有界重试/手动拒绝保护/账号隔离/优先接受与未知写入去重；最小窗口概览/最近五局和胜负带跨页定位/离线分类入口/资料说明滚动复位；强化悬停多标题/同名与临近提示/同槽歧义/单槽刷新待识别/新评级替换/锚点稳定/标签对象容器复用/旧前台事件与切屏清理；选定英雄保持排行/英雄置顶保留名次/推荐在前其他完整保留/换英雄撤旧/版本与旧响应拒绝/失败状态结束/英雄每日缓存与目录升级；游戏内强化评级分词/完整三卡/名称包含/缺失隐藏/未知梯队/点击穿透/开关双向绑定/快速重开/取消退出/辅助脚本发布；海克斯排行模式/本人选择状态/退出关闭/每日缓存和版本变化/取消及失败保留/结构解析/搜索分页/窄窗/锚点最小化恢复/手动关闭本轮抑制与下轮恢复；版本资料库首次/相同版本跳过/新版本重建/图片回退/失败取消不提交/损坏修复/跨实例热刷新/路径边界/公网认证隔离；游戏版本接口/简短及完整版本/界面绑定/刷新/非法响应与404/取消及旧连接保护/断连清空/演示；自动点赞默认开启/演示关闭/双向绑定/好友优先/名额及手动点赞去重/目标过滤/阶段与账号复核/名单延迟/三十秒预算/未知响应重连去重/整单提交后才自动返回；对局分析双排卡片/六局独立分页/未知胜负与连续胜负/默认六局完整显示/最小窗口布局；自动开始默认关闭/界面双向绑定/十秒计时/队伍就绪与房主权限/账号与阶段复核/关闭再开启及取消/房间变更/匹配限制/明确拒绝后条件恢复/未知写入重连与阶段队列变化去重；等级经验解析/缺失/零值/升级边界；个人页左右分栏/真实选择绑定/左右同局/快速切换/停止/重试/清空/刷新保留；账号头像与最近英雄独立、无战绩/零 ID、头像和账号变更、缺失/失败/损坏、取消及过期响应保护；战绩归属、最近15局排序与全部模式、补刀、胜负、匿名保护、红方归属、自动接受开关即时关闭/阶段/去重/重连；本人装备/技能/符文解析、历史全员详情/身份顺序/队伍/缺失字段/重复编号；标题栏置顶/取消置顶/最大化/还原；选人独立分析窗口进入/退出/断连/去重/手动重开/共享数据；本地图标 ID 映射、效果说明及悬停绑定、详情选择更新、分类搜索、分页和缺图处理。";
    }

    internal static void Equal<T>(T actual, T expected, string name)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            throw new InvalidOperationException($"{name}：预期 {expected}，实际 {actual}");
    }

    private sealed class HistoryHandler(string body) : HttpMessageHandler
    {
        public string LastPath { get; private set; } = "";
        public int RequestCount { get; private set; }
        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Equal(request.Method, HttpMethod.Get, "战绩接口只执行GET");
            LastPath = request.RequestUri!.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped);
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(StatusCode) { Content = new StringContent(body) });
        }
    }

    private sealed class MatchDetailsHandler(string body) : HttpMessageHandler
    {
        public string Body { get; set; } = body;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Equal(request.Method, HttpMethod.Get, "详情只使用 GET");
            Equal(request.RequestUri!.AbsolutePath, "/lol-match-history/v1/games/17", "详情使用选择记录的 GameId");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body) });
        }
    }

    private static async Task CheckReadyCheckRecoveryAsync()
    {
        var acceptance = new ReadyCheckAcceptanceState();
        acceptance.BindAccount("account-a");
        using var handler = new ReadyCheckHandler();
        using var api = new LcuClient(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") }, acceptance);
        Task<string> Poll() => api.CheckAndAcceptAsync(() => true, "ReadyCheck");
        await Poll();
        // 他人未确认后很快再次匹配，两次轮询看到的游戏阶段可能始终是 ReadyCheck。
        handler.State = "StrangerNotReady";
        await Poll();
        handler.State = "InProgress";
        await Poll();
        Equal(handler.PostCount, 2, "观察到上一轮结束后可接受新弹窗");
        handler.PlayerResponse = "Accepted";
        Equal((await Poll()).Contains("已确认接受"), true, "确认成功后更新状态");
        handler.ReadStatus = HttpStatusCode.NotFound;
        Equal((await Poll()).Contains("已确认接受"), false, "状态暂缺不复用上一轮确认提示");
        handler.ReadStatus = HttpStatusCode.OK;
        handler.PlayerResponse = "None";
        await Poll();
        await Poll();
        Equal(handler.PostCount, 3, "已确认后新的未响应弹窗只提交一次");

        await api.CheckAndAcceptAsync(() => true, "Matchmaking");
        handler.PhaseRead = () => handler.PlayerResponse = "Declined";
        await Poll();
        Equal(handler.PostCount, 3, "复核期间手动拒绝不能覆盖");
        handler.PhaseRead = null;
        handler.PlayerResponse = "None";
        handler.Phase = "Lobby";
        await Poll();
        Equal(handler.PostCount, 3, "阶段已切换不得发送");
        handler.Phase = "ReadyCheck";
        handler.ReadStatus = HttpStatusCode.NotFound;
        await Poll();
        Equal(handler.PostCount, 3, "确认数据未就绪不提交");
        handler.ReadStatus = HttpStatusCode.OK;
        await Poll();
        Equal(handler.PostCount, 4, "确认数据恢复后接受");
        handler.ReadStatus = HttpStatusCode.Conflict;
        await Poll();
        handler.ReadStatus = HttpStatusCode.OK;
        await Poll();
        Equal(handler.PostCount, 4, "读取短暂失败不解除已提交标记");

        foreach (var status in new[] { HttpStatusCode.Conflict, HttpStatusCode.NotFound, HttpStatusCode.InternalServerError, HttpStatusCode.RequestTimeout })
        {
            await api.CheckAndAcceptAsync(() => true, "Matchmaking");
            var before = handler.PostCount;
            handler.PostStatus = status;
            for (var i = 0; i < 3; i++)
            {
                try
                {
                    var message = await Poll();
                    Equal(message.Contains("已自动接受"), false, "失败不显示已接受");
                }
                catch (LcuApiException ex)
                {
                    Equal(ex.StatusCode, status, "保留拒绝状态");
                }
            }
            var expected = status is HttpStatusCode.Conflict or HttpStatusCode.NotFound ? 2 : 1;
            Equal(handler.PostCount - before, expected, "仅明确的临时拒绝允许一次复核重试");
        }
        await api.CheckAndAcceptAsync(() => true, "None");
        handler.PostStatus = HttpStatusCode.NoContent;
        var previous = handler.PostCount;
        await Poll();
        Equal(handler.PostCount, previous, "临时空阶段不解除超时去重");
        await api.CheckAndAcceptAsync(() => true, "Matchmaking");
        handler.PostStatus = HttpStatusCode.Conflict;
        var result = await Poll();
        Equal(result.Contains("重试"), true, "明确拒绝告知复核重试");
        handler.PostStatus = HttpStatusCode.NoContent;
        await Poll();
        await Poll();
        Equal(handler.PostCount - previous, 2, "临时拒绝恢复后只再发送一次");
        acceptance.BindAccount("account-a");
        await Poll();
        Equal(handler.PostCount - previous, 2, "同账号重连保留提交状态");
        acceptance.BindAccount("account-b");
        await Poll();
        Equal(handler.PostCount - previous, 3, "切换账号不继承之前的提交状态");
    }

    private static async Task CheckReadyCheckPriorityAsync()
    {
        var model = new MainViewModel();
        model.ApplyProfile(new PlayerProfile(8, "self", "测试", 1, 0));
        model.ApplyGamePhase("Matchmaking");
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var type = typeof(MainViewModel);
        var acceptance = (ReadyCheckAcceptanceState)type.GetField("_acceptance", flags)!.GetValue(model)!;
        using var handler = new ReadyCheckHandler();
        using var api = new LcuClient(new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:12345") }, acceptance);
        type.GetField("_api", flags)!.SetValue(model, api);
        // 模拟上一阶段内容任务正在收尾，用真实完成信号检验接受请求与清理的先后顺序。
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        type.GetField("_contentTask", flags)!.SetValue(model, held.Task);
        var refresh = (Task)type.GetMethod("RefreshControlAsync", flags)!.Invoke(model, [CancellationToken.None])!;
        try
        {
            await handler.Submitted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Equal(refresh.IsCompleted, false, "旧任务未结束时已优先提交接受请求");
        }
        finally
        {
            held.TrySetResult();
            await refresh.WaitAsync(TimeSpan.FromSeconds(5));
            await ((Task)type.GetMethod("StopContentAsync", flags)!.Invoke(model, null)!).WaitAsync(TimeSpan.FromSeconds(5));
        }
        Equal(handler.PostCount, 1, "主监控本轮仅接受一次");
    }

    private sealed class ReadyCheckHandler : HttpMessageHandler
    {
        public int PostCount { get; private set; }
        public string PlayerResponse { get; set; } = "None";
        public string State { get; set; } = "InProgress";
        public string Phase { get; set; } = "ReadyCheck";
        public HttpStatusCode ReadStatus { get; set; } = HttpStatusCode.OK;
        public HttpStatusCode PostStatus { get; set; } = HttpStatusCode.NoContent;
        public bool FailPost { get; set; }
        public Action? PhaseRead { get; set; }
        public TaskCompletionSource Submitted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Equal(request.RequestUri!.AbsolutePath, "/lol-matchmaking/v1/ready-check/accept", "接受接口地址");
                PostCount++;
                Submitted.TrySetResult();
                if (FailPost) throw new HttpRequestException("受控测试：接受响应丢失");
                return Task.FromResult(new HttpResponseMessage(PostStatus));
            }
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/lol-summoner/v1/current-summoner")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"puuid":"self","summonerId":8}""") });
            var phaseRead = path == "/lol-gameflow/v1/gameflow-phase";
            if (!phaseRead && path != "/lol-matchmaking/v1/ready-check")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (phaseRead) PhaseRead?.Invoke();
            else if (ReadStatus != HttpStatusCode.OK) return Task.FromResult(new HttpResponseMessage(ReadStatus));
            var body = phaseRead ? JsonSerializer.Serialize(Phase) :
                JsonSerializer.Serialize(new { state = State, playerResponse = PlayerResponse });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}

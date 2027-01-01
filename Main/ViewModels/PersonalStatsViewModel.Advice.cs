using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

internal sealed partial class PersonalStatsViewModel
{
    #region 方法
    internal async Task<ReviewAdviceViewModel> CreateTrendAdviceAsync(CancellationToken token)
    {
        const int maximumGames = 20;
        // 先应用统计页的模式、英雄与局数筛选。无时间的旧记录不用于判断“最近”。
        var games = _dated.Take(maximumGames).ToArray();
        var model = new ReviewAdviceViewModel(ReviewScope.Trend, _main?.Preferences ?? AssistantSettings.Defaults,
            _main?.AdviceCache ?? new ReviewCache(), _demo);
        if (games.Length == 0)
        {
            return model;
        }
        var facts = new List<string>();
        void Describe(string label, MatchRecord[] sample)
        {
            var stats = new PerformanceGroup(label, sample, games.Length);
            facts.Add($"{label} · {sample.Length} 局 · {stats.Results} · 胜率 {stats.RateText} · {stats.AverageKda}（{stats.KdaSamples} 局）");
        }
        Describe("筛选范围内最近对局", games);
        foreach (var group in games.GroupBy(g => g.QueueId).OrderByDescending(g => g.Count()).Take(4))
        {
            Describe(LcuJson.QueueName(group.Key), group.ToArray());
        }
        foreach (var hero in games.Where(m => m.ChampionId > 0).GroupBy(m => m.ChampionId).OrderByDescending(g => g.Count()).Take(5))
        {
            Describe(GameIconCatalog.ChampionName(hero.Key, $"英雄 {hero.Key}"), hero.ToArray());
        }
        if (games.Length >= 6)
        {
            var half = games.Length / 2;
            Describe("较近一组", games[..half]);
            Describe("较早一组", games[half..]);
        }
        var samples = _database is not null && _owner is not null
            ? await _database.ReadPersonalPerformanceAsync(_owner, games, token, includeParticipants: true) : null;
        var deathGames = 0;
        var deaths = new List<int>();
        var laneGaps = new List<int>();
        var leads = new List<bool>();
        var compared = 0;
        foreach (var game in games)
        {
            token.ThrowIfCancellationRequested();
            var players = samples?.GetValueOrDefault(game.GameId)?.Participants;
            if (players is null || players.Count == 0 || players.Single(p => p.IsSelf) is not { ParticipantId: > 0 } me ||
                me.TeamId is not (100 or 200) || players.Select(p => p.ParticipantId).Distinct().Count() != players.Count)
            {
                continue;
            }
            // 只查账号下的本地时间线，缺失时不发起批量联网补查。
            var timeline = await _database!.GetTimelineAsync(_owner!, game, null, false, token);
            if (timeline is null)
            {
                continue;
            }
            var mine = timeline.Events.Where(e => e.Kind == "CHAMPION_KILL" && e.Victim == me.ParticipantId).ToArray();
            if (me.HasDeaths && mine.Length == me.Record.Deaths)
            {
                deathGames++;
                deaths.AddRange(mine.Select(e => e.Time / TimelineAnalysis.Minute));
            }
            if (!game.HasLanes || players.Count != 10 || players.Count(p => p.TeamId == 100) != 5)
            {
                continue;
            }
            const int checkpoint = 14 * TimelineAnalysis.Minute;
            var point = TimelineAnalysis.Economy(timeline, players).FirstOrDefault(p => p.Time == checkpoint);
            if (point is null)
            {
                continue;
            }
            if (game.Win is bool won)
            {
                compared++;
                if (me.TeamId == 100 ? point.Gap > 0 : point.Gap < 0)
                {
                    leads.Add(won);
                }
            }
            var lane = TimelineAnalysis.Position(timeline, me);
            var pair = players.Where(p => TimelineAnalysis.Position(timeline, p) == lane).ToArray();
            if (lane.Length > 0 && pair.Length == 2 && pair[0].TeamId != pair[1].TeamId)
            {
                var opponent = pair.Single(p => p.TeamId != me.TeamId);
                var frame = timeline.Frames.First(f => f.Time == checkpoint);
                laneGaps.Add(frame.Players[me.ParticipantId.Value].Gold!.Value - frame.Players[opponent.ParticipantId!.Value].Gold!.Value);
            }
        }
        facts.Add($"阵亡时间与终局一致 {deathGames}/{games.Length} 局" + (deathGames == 0 ? "，无可核对样本" :
            $" · 前 14 分钟 {deaths.Count(m => m < 14)} 次 · 14 至 25 分钟前 {deaths.Count(m => m >= 14 && m < 25)} 次 · 25 分钟起 {deaths.Count(m => m >= 25)} 次"));
        facts.Add($"峡谷 14 分钟对位经济差覆盖 {laneGaps.Count}/{games.Length} 局" +
            (laneGaps.Count == 0 ? "" : $" · 平均 {laneGaps.Average():+0;-0;0} 金币"));
        facts.Add($"峡谷 14 分钟团队经济与胜负覆盖 {compared}/{games.Length} 局" +
            (compared == 0 ? "" : $" · 领先 {leads.Count} 局，其中获胜 {leads.Count(w => w)} 局"));
        var identity = _owner is null ? "" : _owner.Puuid + "|" + string.Join(',', games.Select(g => g.GameId));
        model.SetFacts(identity, facts);
        return model;
    }
    #endregion
}

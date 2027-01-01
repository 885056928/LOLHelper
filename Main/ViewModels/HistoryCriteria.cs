using System.Globalization;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

internal sealed class HistoryRange(string label, bool fractions = false, bool signed = false)
{
    public string Label { get; } = label;
    public string Minimum { get; set; } = "";
    public string Maximum { get; set; } = "";
    private double? _minimum;
    private double? _maximum;

    internal string Validate()
    {
        if (!Parse(Minimum, out _minimum) || !Parse(Maximum, out _maximum))
        {
            return $"{Label}请输入{(signed ? "整数，可填负数" : fractions ? "非负数" : "非负整数")}。";
        }
        return _minimum > _maximum ? $"{Label}的下限不能大于上限。" : "";
    }

    private bool Parse(string text, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        var style = fractions ? NumberStyles.AllowDecimalPoint : signed ? NumberStyles.AllowLeadingSign : NumberStyles.None;
        if (!double.TryParse(text.Trim(), style, CultureInfo.InvariantCulture, out var number) ||
            number < int.MinValue || number > int.MaxValue)
        {
            return false;
        }
        value = number;
        return true;
    }

    internal bool Contains(double? value)
    {
        // 未限制该项时保留缺项记录，明确填入 0 时只接受真实零值。
        return (!_minimum.HasValue || value >= _minimum) && (!_maximum.HasValue || value <= _maximum);
    }
}

internal sealed record HistoryCriteria
{
    public string Mode { get; set; } = "全部模式";
    public string Result { get; set; } = "全部结果";
    public string Lane { get; set; } = "";
    public string Award { get; set; } = "全部评分";
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
    internal const string Ranked = "峡谷排位（单双及灵活）";
    public string Recent { get; set; } = "";
    public string Encounter { get; set; } = "";
    internal int? Limit { get; private set; }
    public string Search { get; set; } = "";
    public string AllyHeroes { get; set; } = "";
    public string EnemyHeroes { get; set; } = "";
    public string Ally { get; set; } = "";
    public string Enemy { get; set; } = "";
    public HistoryRange Duration { get; } = new("时长 / 分钟", fractions: true);
    public HistoryRange Kda { get; } = new("KDA", fractions: true);
    public HistoryRange Kills { get; } = new("击杀");
    public HistoryRange Deaths { get; } = new("死亡");
    public HistoryRange Assists { get; } = new("助攻");
    public HistoryRange Points { get; } = new("胜点变化", signed: true);
    public IEnumerable<HistoryRange> Ranges => [Duration, Kda, Kills, Deaths, Assists, Points];

    private DateOnly? _start;
    private DateOnly? _end;
    private string[] _terms = [];
    private string[] _allies = [];
    private string[] _enemies = [];

    internal string Validate()
    {
        Limit = null;
        if (!string.IsNullOrWhiteSpace(Recent))
        {
            if (!int.TryParse(Recent.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count <= 0)
            {
                return "最近局数请填写正整数。";
            }
            Limit = count;
        }
        if (!ParseDate(Start, out _start) || !ParseDate(End, out _end))
        {
            return "日期请填写有效的 yyyy-MM-dd，例如 2026-01-31。";
        }
        if (_start > _end)
        {
            return "开始日期不能晚于结束日期。";
        }
        foreach (var range in Ranges)
        {
            var error = range.Validate();
            if (error.Length > 0)
            {
                return error;
            }
        }
        _terms = Search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _allies = HeroTerms(AllyHeroes);
        _enemies = HeroTerms(EnemyHeroes);
        return "";
    }

    private static bool ParseDate(string text, out DateOnly? date)
    {
        date = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        if (!DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return false;
        }
        date = day;
        return true;
    }

    private static string[] HeroTerms(string text)
    {
        return text.Split([' ', ',', '，', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    internal bool Matches(MatchRecord game, IReadOnlyList<MatchPlayer> players, AssistantSettings settings)
    {
        if ((Mode == Ranked ? game.QueueId is not (420 or 440) : Mode != "全部模式" && game.Mode != Mode) || Result != "全部结果" && game.Result != Result ||
            Lane.Length > 0 && (!game.HasLanes || Lane != game.TeamPosition))
        {
            return false;
        }
        if (_start.HasValue || _end.HasValue)
        {
            // 用北京时间自然日比较，首尾两天都包含在内。
            var date = DateOnly.FromDateTime(game.StartedAt.ToOffset(TimeSpan.FromHours(8)).Date);
            if (game.StartedAt == DateTimeOffset.MinValue || date < _start || date > _end)
            {
                return false;
            }
        }
        // 零死亡沿用“完美”的口径，高于任何有限的 KDA 上限。
        var ratio = game.Deaths == 0 ? double.PositiveInfinity : ((double)game.Kills + game.Assists) / game.Deaths;
        if (!Duration.Contains(game.DurationSeconds > 0 ? game.DurationSeconds / 60d : null) ||
            !Kda.Contains(PerformanceGroup.HasKda(game) ? ratio : null) ||
            !Kills.Contains(game.HasKills ? game.Kills : null) || !Deaths.Contains(game.HasDeaths ? game.Deaths : null) ||
            !Assists.Contains(game.HasAssists ? game.Assists : null) || !Points.Contains(game.LeaguePointsDelta) ||
            !_terms.All(term => MainViewModel.MatchesHistoryTerm(game, term)))
        {
            return false;
        }
        if (!string.IsNullOrWhiteSpace(Encounter) && !MatchesSide(players.Where(p => !p.IsSelf), Encounter, []))
        {
            return false;
        }
        if (_allies.Length + _enemies.Length > 0 || !string.IsNullOrWhiteSpace(Ally) || !string.IsNullOrWhiteSpace(Enemy))
        {
            var mine = players.FirstOrDefault(p => p.IsSelf);
            if (mine is null ||
                !MatchesSide(players.Where(p => !p.IsSelf && p.TeamId == mine.TeamId), Ally, _allies) ||
                !MatchesSide(players.Where(p => p.TeamId != mine.TeamId), Enemy, _enemies))
            {
                return false;
            }
        }
        return Award == "全部评分" || players.Count > 0 && MatchStatsViewModel.PersonalAward(players, settings) == Award;
    }

    private static bool MatchesSide(IEnumerable<MatchPlayer> side, string player, string[] heroes)
    {
        var term = player.Trim();
        if (term.Length > 0 && !side.Any(p => !string.IsNullOrWhiteSpace(p.Puuid) &&
            (term.StartsWith('=') ? p.Puuid == term[1..] :
                p.Puuid == term || p.Name.Contains(term, StringComparison.OrdinalIgnoreCase))))
        {
            return false;
        }
        // 玩家与英雄分别约束同一侧的阵容，多个英雄必须全部出现。
        foreach (var hero in heroes)
        {
            if (!side.Any(p => p.Record.ChampionId > 0 && (int.TryParse(hero, out var id)
                ? p.Record.ChampionId == id
                : GameIconCatalog.ChampionName(p.Record.ChampionId, p.Record.ChampionName)
                    .Contains(hero, StringComparison.OrdinalIgnoreCase))))
            {
                return false;
            }
        }
        return true;
    }
}

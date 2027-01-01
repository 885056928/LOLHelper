using System.Windows.Input;
using LCU_API;

namespace Main.ViewModels;

internal sealed record HistoricalPlayer(string Puuid, string[] Names, PerformanceGroup Allies, PerformanceGroup Enemies)
{
    public string Name => Names.FirstOrDefault() ?? "名称未提供";
    public string Hint => $"{string.Join(" / ", Names)}\n{Puuid}\n同队 {Allies.Results}    对阵 {Enemies.Results}";
    public int Count => Allies.Count + Enemies.Count;
    public bool HasAllies => Allies.Count > 0;
    public bool HasEnemies => Enemies.Count > 0;
    public string Together => Describe(Allies);
    public string Against => Describe(Enemies);

    private static string Describe(PerformanceGroup group)
    {
        return group.Count == 0 ? "—" : $"{group.Count} 局 · {group.RateText}";
    }
}

internal sealed class AdvancedHistoryViewModel : ObservableObject
{
    internal AdvancedHistoryViewModel(IEnumerable<MatchRecord> history, PlayerProfile? owner,
        MatchHistoryDatabase? database, AssistantSettings settings, bool demo = false)
    {
        _owner = owner;
        _database = database;
        _settings = settings;
        Title = demo ? "演示 · 高级查询" : "高级查询";
        _history = history.Where(m => m.GameId > 0).OrderByDescending(m => m.StartedAt)
            .ThenByDescending(m => m.GameId).DistinctBy(m => m.GameId).ToArray();
        Modes = ["全部模式", HistoryCriteria.Ranked, .. _history.Select(m => m.Mode).Distinct().Order()];
        Lanes = PersonalStatsViewModel.Lanes.Prepend(("", "全部分路")).ToDictionary(x => x.Item1, x => x.Item2);
        ParseCommand = new RelayCommand(ParseQuery);
        ApplyCommand = new RelayCommand(Apply);
        ResetCommand = new RelayCommand(Reset);
        SelectAllyCommand = new RelayCommand(SelectAlly);
        SelectEnemyCommand = new RelayCommand(SelectEnemy);
        if (demo)
        {
            foreach (var game in _history)
            {
                _rosters.Add(game.GameId, MatchDetailsViewModel.CreateDemoDetails(game, owner).Players);
            }
        }
        Apply(null);
    }

    #region 属性
    private readonly PlayerProfile? _owner;
    private readonly MatchHistoryDatabase? _database;
    private readonly AssistantSettings _settings;
    private readonly Dictionary<long, IReadOnlyList<MatchPlayer>> _rosters = [];
    private MatchRecord[] _history;
    private HistoricalPlayer[] _directory = [];
    private string _playerSearch = "";
    private string _status = "";
    private string _error = "";

    private string _query = "";
    public string Query { get => _query; set => Set(ref _query, value); }
    public string Title { get; }
    public IReadOnlyList<string> Modes { get; }
    public IReadOnlyList<string> Results { get; } = ["全部结果", "胜", "负", "未知"];
    public IReadOnlyList<string> Awards { get; } = ["全部评分", "MVP", "SVP"];
    public Dictionary<string, string> Lanes { get; }
    public HistoryCriteria Criteria { get; private set; } = new();
    public IReadOnlyList<MatchRecord> Games { get; private set; } = [];
    public IReadOnlyList<HistoricalPlayer> Players { get; private set; } = [];
    public string Summary { get; private set; } = "";
    public string Coverage { get; private set; } = "";
    public string EmptyGames => Games.Count == 0 ? "没有符合条件的对局" : "";
    public string EmptyPlayers => Players.Count == 0 ? "当前结果中没有匹配的已识别玩家" : "";
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Error { get => _error; private set => Set(ref _error, value); }
    public string PlayerSearch
    {
        get => _playerSearch;
        set
        {
            if (Set(ref _playerSearch, value))
            {
                SearchPlayers();
            }
        }
    }
    #endregion

    #region 命令
    public ICommand ParseCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand ResetCommand { get; }
    public ICommand SelectAllyCommand { get; }
    public ICommand SelectEnemyCommand { get; }
    #endregion

    #region 方法
    internal async Task LoadAsync(CancellationToken token)
    {
        if (_database is null || _owner is null || _history.Length == 0)
        {
            return;
        }
        Status = "正在读取本地阵容…";
        var data = await _database.ReadPersonalPerformanceAsync(_owner, _history, token, includeParticipants: true);
        token.ThrowIfCancellationRequested();
        if (data is null)
        {
            Status = "本地详情读取失败，仅使用战绩摘要。";
            return;
        }
        foreach (var detail in data.Values)
        {
            var players = detail.Participants;
            // 数据库已核对本人和摘要。缺失队伍或身份重复时整局不做阵容推断，避免把本人计为队友。
            if (players.Count < 2 || players.Any(p => p.TeamId <= 0 || p.Record.GameId != detail.Record.GameId ||
                p.Record.QueueId != detail.Record.QueueId || !p.IsSelf && p.Puuid == _owner.Puuid) ||
                players.Where(p => !string.IsNullOrWhiteSpace(p.Puuid)).GroupBy(p => p.Puuid).Any(g => g.Count() > 1))
            {
                continue;
            }
            _rosters[detail.Record.GameId] = players;
        }
        _history = _history.Select(m => data.TryGetValue(m.GameId, out var detail) ? detail.Record : m)
            .OrderByDescending(m => m.StartedAt).ThenByDescending(m => m.GameId).ToArray();
        Status = "";
        Apply(null);
    }

    private void ParseQuery(object? parameter)
    {
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date);
        var result = HistoryQuery.Parse(Query, Modes, today);
        if (result.Criteria is null)
        {
            Error = result.Message;
            return;
        }
        Criteria = result.Criteria;
        OnPropertyChanged(nameof(Criteria));
        Error = "已填入条件，核对后点击查询。";
    }

    private void Reset(object? parameter)
    {
        Query = "";
        Criteria = new HistoryCriteria();
        OnPropertyChanged(nameof(Criteria));
        PlayerSearch = "";
        Apply(null);
    }

    private void SelectAlly(object? parameter)
    {
        if (parameter is HistoricalPlayer player)
        {
            Criteria = Criteria with { Ally = "=" + player.Puuid };
            OnPropertyChanged(nameof(Criteria));
            Apply(null);
        }
    }

    private void SelectEnemy(object? parameter)
    {
        if (parameter is HistoricalPlayer player)
        {
            Criteria = Criteria with { Enemy = "=" + player.Puuid };
            OnPropertyChanged(nameof(Criteria));
            Apply(null);
        }
    }

    private void Apply(object? parameter)
    {
        Error = Criteria.Validate();
        if (Error.Length > 0)
        {
            Error += " 已保留上次结果。";
            return;
        }
        // 先截取最近 N 局再应用筛选，避免把“最近 N 局中”变成“最近 N 条命中结果”。
        var source = Criteria.Limit is int limit ? _history.Where(m => m.StartedAt != DateTimeOffset.MinValue).Take(limit) : _history;
        var games = source.Where(m => Criteria.Matches(m, _rosters.GetValueOrDefault(m.GameId) ?? [], _settings)).ToArray();
        Games = games;
        var stats = new PerformanceGroup("查询结果", games, _history.Length);
        Summary = $"命中 {stats.Count} / {_history.Length} 局      {stats.Results}      胜率 {stats.RateText}      KDA {stats.Kda}";
        Coverage = $"可查阵容 {_rosters.Count}/{_history.Length} 局    ·    命中场次中胜负已知 {stats.Samples} 局，KDA 完整 {stats.KdaSamples} 局";
        // 按时间倒序采集别名。不同账号即使同名也独立统计，胜率均以本人视角计算。
        _directory = Encounters().GroupBy(e => e.Player.Puuid!).Select(group =>
        {
            var names = group.Select(e => e.Player.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToArray();
            var allies = group.Where(e => e.Ally).Select(e => e.Game).ToArray();
            var enemies = group.Where(e => !e.Ally).Select(e => e.Game).ToArray();
            return new HistoricalPlayer(group.Key, names, new PerformanceGroup("同队", allies, games.Length),
                new PerformanceGroup("对阵", enemies, games.Length));
        }).OrderByDescending(p => p.Count).ThenBy(p => p.Name).ToArray();
        SearchPlayers();
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Coverage));
        OnPropertyChanged(nameof(Games));
        OnPropertyChanged(nameof(EmptyGames));
    }

    private IEnumerable<(MatchRecord Game, MatchPlayer Player, bool Ally)> Encounters()
    {
        foreach (var game in Games)
        {
            if (!_rosters.TryGetValue(game.GameId, out var roster))
            {
                continue;
            }
            var team = roster.Single(p => p.IsSelf).TeamId;
            foreach (var player in roster.Where(p => !p.IsSelf && !string.IsNullOrWhiteSpace(p.Puuid)))
            {
                yield return (game, player, player.TeamId == team);
            }
        }
    }

    private void SearchPlayers()
    {
        var term = PlayerSearch.Trim();
        Players = term.Length == 0 ? _directory : _directory.Where(p => p.Puuid.Contains(term, StringComparison.OrdinalIgnoreCase)
            || p.Names.Any(n => n.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        OnPropertyChanged(nameof(Players));
        OnPropertyChanged(nameof(EmptyPlayers));
    }
    #endregion
}

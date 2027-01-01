using System.IO;
using System.Windows.Input;
using LCU_API;

namespace Main.ViewModels;

internal sealed record ReviewPlayer(MatchPlayer Player, string Label)
{
    public string Kda => $"{(Player.HasKills ? Player.Record.Kills.ToString() : "—")} / " +
        $"{(Player.HasDeaths ? Player.Record.Deaths.ToString() : "—")} / {(Player.HasAssists ? Player.Record.Assists.ToString() : "—")}";
}

internal sealed class MatchReviewViewModel : ObservableObject
{
    public MatchReviewViewModel(MatchDetailsViewModel details)
    {
        _details = details;
        LocateDeathCommand = new RelayCommand(LocateDeath);
        if (details.SettingsOwner?.Preferences is { } settings)
        {
            Endpoint = settings.Endpoint;
            Model = settings.Model;
        }
        Players = details.Players.OrderByDescending(p => p.IsSelf).Select(p => new ReviewPlayer(p,
            $"{p.Team} · {TimelineAnalysis.Champion(p)}{(p.IsSelf ? "（本人）" : "")}")).ToArray();
        _selected = Players.First();
        UpdateScores();
        UpdateFocus();
    }

    #region 属性
    private readonly MatchDetailsViewModel _details;
    private ReviewPlayer _selected;
    private MatchTimeline? _timeline;
    private ReviewEvent? _selectedEvent;
    private string _scoreMode = "分位置评分";
    private Dictionary<MatchPlayer, MatchStatsViewModel.PlayerScore> _scores = [];
    private string _category = "全部事件";
    private bool _onlyFocus;
    private string _status = "";
    private string _aiStatus = "";
    private bool _busy;
    private IReadOnlyList<ReviewEvent> _all = [];
    private IReadOnlyList<ReviewComment> _comments = [];

    public ReviewEvent? SelectedEvent
    {
        get => _selectedEvent;
        set
        {
            if (Set(ref _selectedEvent, value))
            {
                OnPropertyChanged(nameof(ReviewHint));
            }
        }
    }
    public IReadOnlyList<ReviewEvent> Deaths { get; private set; } = [];
    public IReadOnlyList<ReviewEvent> MappedDeaths { get; private set; } = [];
    public bool HasMap => MappedDeaths.Count > 0;
    public bool Rift => Selected.Player.Record.HasLanes;
    public string DeathSummary => $"阵亡记录 {Deaths.Count} 次 · 可定位 {MappedDeaths.Count} 次";
    public string FightSummary { get; private set; } = "";
    public IReadOnlyList<string> ScoreModes { get; } = ["分位置评分", "基础评分"];
    public string ScoreMode
    {
        get => _scoreMode;
        set
        {
            if (value is not null && Set(ref _scoreMode, value))
            {
                UpdateScores();
            }
        }
    }
    public MatchStatsViewModel.PlayerScore? Score => _scores.GetValueOrDefault(Selected.Player);
    public string ScoreTitle => Score is { } score ? $"{score.Mode}  {score.Value:0.0}  {score.Award}" : "评分 —";
    public string ScoreNote => Score is null ? "缺少可比数据或有效权重" :
        ScoreMode == "分位置评分" && Score.Mode == "基础" ? "分路或时间线不足，已用基础评分" : "";
    public string Awards => string.Join("    ", _scores.Where(s => s.Value.Award.Length > 0)
        .OrderBy(s => s.Value.Award).Select(s => $"{s.Value.Award}  {TimelineAnalysis.Champion(s.Key)} {s.Value.Value:0.0}"));

    public string Title => _details.Title;
    public IReadOnlyList<ReviewPlayer> Players { get; }
    public ReviewPlayer Selected
    {
        get => _selected;
        set
        {
            if (value is not null && Set(ref _selected, value))
            {
                UpdateFocus();
            }
        }
    }
    public string Category
    {
        get => _category;
        set
        {
            if (value is not null && Set(ref _category, value))
            {
                Filter();
            }
        }
    }
    public bool OnlyFocus
    {
        get => _onlyFocus;
        set
        {
            if (Set(ref _onlyFocus, value))
            {
                Filter();
            }
        }
    }
    public IReadOnlyList<string> Categories { get; } = ["全部事件", "击杀与助攻", "阵亡", "团战", "转折", "资源", "对线", "装备", "加点", "等级", "视野"];
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string AiStatus { get => _aiStatus; private set => Set(ref _aiStatus, value); }
    public bool Busy
    {
        get => _busy;
        private set
        {
            if (Set(ref _busy, value))
            {
                OnPropertyChanged(nameof(Idle));
                OnPropertyChanged(nameof(EmptyHint));
                OnPropertyChanged(nameof(CanRefresh));
                OnPropertyChanged(nameof(CanGenerate));
            }
        }
    }
    public bool Idle => !Busy;
    public bool CanRefresh => Idle && _details.CanRefreshTimeline;
    public bool CanGenerate => Idle && !_details.Demo && Facts.Count > 0;
    public IReadOnlyList<GoldPoint> Gold { get; private set; } = [];
    public IReadOnlyList<ReviewEvent> Events { get; private set; } = [];
    public IReadOnlyList<string> Facts { get; private set; } = [];
    public IReadOnlyList<ReviewComment> Comments { get => _comments; private set => Set(ref _comments, value); }
    public string EventCount => $"{Events.Count} 条";
    public string EmptyHint => Events.Count > 0 ? "" : Busy ? "正在读取…" : "当前条件下没有可用事件";
    public string ReviewHint
    {
        get
        {
            var focus = SelectedEvent?.Death is not null ? SelectedEvent : Deaths.FirstOrDefault();
            return focus is not null ? $"回看 {focus.Stamp} 阵亡前的路线、技能和队友位置，再对照后续资源变化。" :
                "结合终局贡献与关键事件核对参战时机。没有记录的操作无法从终局数据还原。";
        }
    }
    public string Endpoint { get; set; } = "";
    public string Model { get; set; } = "";
    #endregion

    #region 命令
    public ICommand LocateDeathCommand { get; }
    #endregion

    #region 方法
    internal async Task LoadAsync(bool refresh, CancellationToken token)
    {
        if (Busy)
        {
            return;
        }
        Busy = true;
        Status = "正在读取时间线…";
        try
        {
            var timeline = await _details.LoadTimelineAsync(refresh, token);
            token.ThrowIfCancellationRequested();
            if (timeline is null)
            {
                Status = "本地没有该局时间线，当前仅展示终局统计。";
                return;
            }
            var ids = _details.Players.Where(x => x.ParticipantId > 0).Select(x => x.ParticipantId).ToArray();
            if (ids.Distinct().Count() != ids.Length)
            {
                throw new InvalidDataException("参与者编号重复，请重新读取本局详情。");
            }
            var points = TimelineAnalysis.Economy(timeline, _details.Players);
            _timeline = timeline;
            Gold = points;
            OnPropertyChanged(nameof(Gold));
            UpdateScores();
            UpdateFocus();
            var source = _details.Demo ? "演示时间线" : timeline.Detailed ? "战绩服务" : "客户端时间线";
            var note = string.IsNullOrEmpty(timeline.Notice) || _details.Demo ? "" : $" · {timeline.Notice}";
            if (_details.Players.Any(p => p.ParticipantId is not > 0))
            {
                note += " · 旧详情缺少参与者编号，请先在战绩页重新读取本局详情";
            }
            Status = $"{source} · {Gold.Count} 个经济采样点 · {timeline.Events.Count} 个事件{note}";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Status = "已取消时间线读取。";
        }
        catch (Exception ex)
        {
            var reason = ex is InvalidDataException or InvalidOperationException ? ex.Message : MainViewModel.FriendlyError(ex);
            Status = "时间线读取失败，保留现有数据。" + reason;
        }
        finally
        {
            Busy = false;
        }
    }

    private void UpdateScores()
    {
        _scores = MatchStatsViewModel.ReviewScores(_details.Teams, _timeline,
            _details.SettingsOwner?.Preferences ?? AssistantSettings.Defaults, ScoreMode == "分位置评分");
        OnPropertyChanged(nameof(Awards));
        NotifyScore();
    }

    private void NotifyScore()
    {
        OnPropertyChanged(nameof(Score));
        OnPropertyChanged(nameof(ScoreTitle));
        OnPropertyChanged(nameof(ScoreNote));
    }

    private void LocateDeath(object? parameter)
    {
        if (parameter is ReviewEvent { Death: not null } death && Deaths.Contains(death))
        {
            // 地图定位只在原筛选隐藏了目标时切换分类，保留“仅看所选英雄”。
            if (!Events.Contains(death))
            {
                Category = "阵亡";
            }
            SelectedEvent = death;
        }
    }

    internal void Seek(int time)
    {
        // 曲线只定位到当前可见的事件，避免用户看完一个时间点后丢失筛选。
        SelectedEvent = Events.MinBy(e => (Math.Abs(e.Time - time), e.Category is "阵亡" or "团战" or "转折" ? 0 : 1));
    }

    private void UpdateFocus()
    {
        var player = Selected.Player;
        _all = _timeline is null ? [] : TimelineAnalysis.Analyze(_timeline, _details.Players, player, Gold);
        Filter();
        NotifyScore();
        Deaths = _all.Where(e => e.Death is not null).ToArray();
        MappedDeaths = Deaths.Where(e => e.Death!.Mapped).ToArray();
        var fights = _all.Where(e => e.Category == "团战").ToArray();
        var joined = fights.Where(e => e.Related).ToArray();
        FightSummary = fights.Length == 0 ? "未识别到团战" :
            $"直接参战 {joined.Length}/{fights.Length} 场 · 交换占优 {joined.Count(e => e.FightResult == "占优")} · 持平 {joined.Count(e => e.FightResult == "持平")} · 吃亏 {joined.Count(e => e.FightResult == "吃亏")}";
        OnPropertyChanged(nameof(Deaths));
        OnPropertyChanged(nameof(MappedDeaths));
        OnPropertyChanged(nameof(HasMap));
        OnPropertyChanged(nameof(Rift));
        OnPropertyChanged(nameof(DeathSummary));
        OnPropertyChanged(nameof(FightSummary));
        var order = _all.Where(x => x.Category == "加点").Select(x => x.Text).ToArray();
        OnPropertyChanged(nameof(ReviewHint));

        // 事实仅包含本地英雄资料、标准模式和相对时间，不拼入玩家名称、账号标识、备注或原始接口数据。
        var record = player.Record;
        var side = player.TeamId switch { 100 => "蓝方", 200 => "红方", _ => "队伍未知" };
        var facts = new List<string>
        {
            $"{LcuJson.QueueName(record.QueueId)} · {record.DurationText} · {side}{TimelineAnalysis.Champion(player)} · {record.Result}"
        };
        if (player.HasKills && player.HasDeaths && player.HasAssists)
        {
            facts.Add($"击杀 / 阵亡 / 助攻  {record.Kda}");
        }
        if (player.DamageToChampions is int damage)
        {
            facts.Add($"英雄伤害 {damage:N0}");
        }
        if (player.GoldEarned is int gold)
        {
            facts.Add($"获得金币 {gold:N0}");
        }
        var team = _details.Teams.SingleOrDefault(t => t.Players.Contains(player));
        if (team is not null)
        {
            var total = MatchStatsViewModel.TeamTotals(team);
            var participation = MatchStatsViewModel.Participation(player, total.Kills);
            var share = MatchStatsViewModel.Share(player.DamageToChampions, total.Damage);
            if (participation != "—" || share != "—")
            {
                facts.Add($"参团率 {participation} · 队内伤害占比 {share}");
            }
        }
        if (order.Length > 0)
        {
            facts.Add("技能加点 " + string.Join("  ", order));
        }
        foreach (var category in new[] { "对线", "转折", "团战", "阵亡", "资源", "装备" })
        {
            foreach (var row in _all.Where(r => r.Category == category && (category != "装备" || r.Text.StartsWith("购买"))).Take(3))
            {
                facts.Add($"{row.Stamp} {category} · {row.Text} {row.Detail}".TrimEnd());
            }
        }
        Facts = facts;
        OnPropertyChanged(nameof(Facts));
        Comments = [];
        AiStatus = _details.Demo ? "演示模式不调用模型。" : "";
    }

    private void Filter()
    {
        SelectedEvent = null;
        Events = _all.Where(x => (!OnlyFocus || x.Related) && (Category switch
        {
            "全部事件" => true,
            "击杀与助攻" => x.Category is "击杀" or "助攻",
            _ => x.Category == Category
        })).ToArray();
        OnPropertyChanged(nameof(Events));
        OnPropertyChanged(nameof(EventCount));
        OnPropertyChanged(nameof(EmptyHint));
    }

    internal async Task GenerateAsync(string key, CancellationToken token)
    {
        if (!CanGenerate)
        {
            return;
        }
        Busy = true;
        AiStatus = "正在生成点评…";
        Comments = [];
        var facts = Facts;
        try
        {
            var result = await ReviewAiClient.GenerateAsync(Endpoint, Model, key, facts, token);
            token.ThrowIfCancellationRequested();
            if (ReferenceEquals(facts, Facts))
            {
                Comments = result;
                AiStatus = "AI 点评仅供参考，请对照引用的本局事实。";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            AiStatus = "已停止等待，服务商可能已接收请求。";
        }
        catch (Exception ex)
        {
            AiStatus = ex switch
            {
                ArgumentException or InvalidDataException => ex.Message,
                OperationCanceledException => "模型请求超时，未自动重试。",
                System.Net.Http.HttpRequestException => "模型服务连接失败，请核对地址和网络。",
                _ => "无法解析模型回复，已保留本地分析。"
            };
        }
        finally
        {
            Busy = false;
        }
    }
    #endregion
}

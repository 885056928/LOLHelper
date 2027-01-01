using System.Windows.Input;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed record MatchupRow(int Id, string Name, double? Rate, int Games, int Played, int Wins, int Known, string Availability)
{
    // 沿用对位榜的 200 场小样本分界，不将极少数对局排在稳定样本之前。
    public bool Small => Games is > 0 and < 200;
    public string RateText => Rate is null ? "—" : $"{Rate:0.0}%";
    public string Sample => Games == 0 ? "—" : $"{Games:N0}" + (Small ? " · 少" : "");
    public string Personal => Played == 0 ? "—" : $"{Played} 局 · " + (Known > 0 ? $"{Wins * 100d / Known:0.#}%" : "胜负未知");
}

public sealed partial class ChampionGuideViewModel
{
    #region 属性
    private bool _matchOpen;
    private int _target;
    private int _group;
    private string _tier = "gold_plus";
    private string _filter = "";
    private string _draftKey = "";
    private string _matchStatus = "";
    private string _detail = "";
    private string _allied = "";
    private string _enemy = "";
    private int _detailId;
    private bool _force;
    private ChampionMatchups? _list;
    private HashSet<int>? _pickable;
    private HashSet<int> _unavailable = [];
    private IReadOnlyList<MatchRecord> _history = [];
    private int Focus => Target == 0 ? ChampionId : Target;

    public bool IsMatchOpen { get => _matchOpen; private set => Set(ref _matchOpen, value); }
    public string MatchStatus { get => _matchStatus; private set => Set(ref _matchStatus, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    public IReadOnlyList<string> DraftFacts { get; private set; } = [];
    public bool HasDraft => DraftFacts.Count > 0;
    public string AlliedSummary { get => _allied; private set => Set(ref _allied, value); }
    public string EnemySummary { get => _enemy; private set => Set(ref _enemy, value); }
    public Dictionary<int, string> Targets { get; private set; } = new() { [0] = "我的英雄" };
    public Dictionary<string, string> Tiers { get; } = new()
    {
        ["gold_plus"] = "黄金及以上", ["platinum_plus"] = "铂金及以上", ["emerald_plus"] = "翡翠及以上",
        ["diamond_plus"] = "钻石及以上", ["master_plus"] = "大师及以上", ["all"] = "全部段位"
    };
    public string[] Groups { get; } = ["全部对位", "优势对位", "劣势对位", "个人英雄池"];
    public IReadOnlyList<MatchupRow> MatchRows { get; private set; } = [];
    public string EmptyMatchups => MatchRows.Count == 0 ? "暂无符合条件的对位或本分路记录" : "";
    public string Perspective => Target == 0 && Group != 3 ? "对手英雄" : "候选英雄";
    public string PoolHint => _pickable is null ? "可选范围未确认，暂停英雄池推荐" :
        "个人数据为本分路历史，英雄池排除禁用、已选及不可选英雄";
    public int Target
    {
        get => _target;
        set
        {
            if (Targets.ContainsKey(value) && Set(ref _target, value))
            {
                Refresh(null);
            }
        }
    }
    public string Tier
    {
        get => _tier;
        set
        {
            if (value is not null && Tiers.ContainsKey(value) && Set(ref _tier, value))
            {
                Refresh(null);
            }
        }
    }
    public int Group
    {
        get => _group;
        set
        {
            if (value >= 0 && Set(ref _group, value))
            {
                FilterMatchups();
            }
        }
    }
    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value))
            {
                FilterMatchups();
            }
        }
    }
    #endregion

    #region 命令
    public ICommand MatchupCommand { get; }
    public ICommand ReloadMatchupsCommand { get; }
    public ICommand DetailCommand { get; }
    #endregion

    #region 方法
    private void ToggleMatchups(object? parameter)
    {
        IsOpen = false;
        ClearDraftFacts();
        IsMatchOpen = !IsMatchOpen;
        _draftKey = "";
        Refresh(null);
    }

    private void ReloadMatchups(object? parameter)
    {
        _force = true;
        Refresh(null);
    }

    private void ClearMatchups()
    {
        _list = null;
        _pickable = null;
        _detailId = 0;
        MatchRows = [];
        MatchStatus = "等待读取选人信息…";
        Detail = "";
        NotifyRows();
    }

    private void ResetDraft()
    {
        _target = _group = 0;
        _draftKey = _filter = "";
        _force = false;
        _history = [];
        _unavailable.Clear();
        Targets = new() { [0] = "我的英雄" };
        AlliedSummary = EnemySummary = "";
        ClearDraftFacts();
        OnPropertyChanged(nameof(Targets));
        OnPropertyChanged(nameof(Target));
        OnPropertyChanged(nameof(Filter));
        OnPropertyChanged(nameof(Group));
    }

    internal void RefreshPool()
    {
        if (IsMatchOpen && CanChooseLane)
        {
            FilterMatchups();
        }
    }

    private void ClearDraftFacts()
    {
        DraftFacts = [];
        OnPropertyChanged(nameof(DraftFacts));
        OnPropertyChanged(nameof(HasDraft));
    }

    private void ObserveDraft(MayhemSelectionSnapshot selection, IReadOnlyList<MatchRecord>? history)
    {
        if (!IsMatchOpen)
        {
            return;
        }
        _history = history ?? [];
        var allies = selection.Roster.Select(p => p.ChampionId).Where(id => id > 0).ToArray();
        var enemies = selection.EnemyChampionIds;
        var key = $"{_queue}|{_assigned}|{ChampionId}|{string.Join(',', allies)}|{string.Join(',', enemies)}|{string.Join(',', selection.BannedChampionIds)}";
        if (_draftKey == key)
        {
            if (_list is not null && DateTimeOffset.UtcNow - _list.CheckedAt >= TimeSpan.FromMinutes(30))
            {
                Refresh(null);
            }
            return;
        }
        _draftKey = key;
        _unavailable = allies.Concat(enemies).Concat(selection.BannedChampionIds).Append(ChampionId).ToHashSet();
        AlliedSummary = TeamSummary(allies);
        EnemySummary = TeamSummary(enemies);
        // 只投影公开英雄，阵容描述来自本地资料；名册、标签和账号信息均不作为模型输入。
        var facts = new List<string>();
        if (allies.Length > 0 || enemies.Count > 0)
        {
            facts.Add($"选人阶段 · {LcuJson.QueueName(_queue)} · 仅统计可见英雄，选择可能变化");
            if (ChampionId > 0)
            {
                facts.Add("本人当前英雄 · " + NameOf(ChampionId));
            }
            if (allies.Length > 0)
            {
                facts.Add("我方 · " + string.Join("、", allies.Select(NameOf)));
                facts.Add("我方结构 · " + AlliedSummary);
            }
            if (enemies.Count > 0)
            {
                facts.Add("敌方 · " + string.Join("、", enemies.Select(NameOf)));
                facts.Add("敌方结构 · " + EnemySummary);
            }
        }
        DraftFacts = facts;
        OnPropertyChanged(nameof(DraftFacts));
        OnPropertyChanged(nameof(HasDraft));
        Targets = new() { [0] = ChampionId == 0 ? "我的英雄 · 待选" : $"我方 · {ChampionName}" };
        foreach (var id in enemies)
        {
            Targets[id] = $"对手 · {NameOf(id)}";
        }
        // 对方分路不可靠，由用户明确指定分析对象，不根据数组顺序猜测对线关系。
        if (!Targets.ContainsKey(_target))
        {
            _target = 0;
        }
        OnPropertyChanged(nameof(Targets));
        OnPropertyChanged(nameof(Target));
        Refresh(null);
    }

    private static string NameOf(int id)
    {
        return GameIconCatalog.ChampionName(id, $"英雄 {id}");
    }

    private void StartMatchups(LcuClient api, CancellationToken token)
    {
        if (!CanChooseLane || !Positions.TryGetValue(Lane, out var lane))
        {
            MatchStatus = CanChooseLane ? "请选择分路。" : "当前模式仅分析可见阵容。";
            return;
        }
        _cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var force = _force;
        _force = false;
        _load = _detailId > 0 && _list is not null
            ? LoadDetailAsync(api, lane, _detailId, _list.Patch, _cancel.Token)
            : LoadMatchupsAsync(api, lane, force, _cancel.Token);
        _detailId = 0;
    }

    private async Task LoadMatchupsAsync(LcuClient api, string lane, bool force, CancellationToken token)
    {
        MatchStatus = "正在读取对位数据…";
        try
        {
            try
            {
                var pickable = await api.GetPickableChampionsAsync(token);
                token.ThrowIfCancellationRequested();
                _pickable = pickable;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine("可选英雄读取失败：" + ex.GetType().Name);
            }
            if (Focus == 0)
            {
                MatchStatus = "可先查看个人英雄池，选定英雄或选择可见对手后查询对位。";
                Group = 3;
                return;
            }
            var list = await api.GetMatchupsAsync(Focus, lane, Tier, token, force: force);
            token.ThrowIfCancellationRequested();
            if (_patch.Length > 0 && list.Patch != _patch)
            {
                MatchStatus = $"对位版本 {list.Patch} 与游戏 {_patch} 不一致，暂停对位推荐。";
                return;
            }
            _list = list;
            MatchStatus = $"OP.GG {list.Patch} · {Lane} · {Tiers[Tier]} · " +
                (Target == 0 ? $"{ChampionName} 对各英雄的胜率" : $"各候选对 {NameOf(Target)} 的胜率") +
                (_patch.Length == 0 ? " · 游戏版本未核对" : "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 选人上下文变化后，旧响应不再更新当前列表。
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                MatchStatus = "对位数据暂不可用，可刷新重试。";
                System.Diagnostics.Debug.WriteLine("对位列表读取失败：" + ex.GetType().Name);
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                FilterMatchups();
            }
        }
    }

    private void FilterMatchups()
    {
        var code = PersonalStatsViewModel.Lanes.FirstOrDefault(l => l.Name == Lane).Code;
        var pool = _history.Where(m => m.GameId > 0 && m.HasLanes && m.ChampionId > 0 && m.TeamPosition == code)
            .DistinctBy(m => m.GameId).GroupBy(m => m.ChampionId)
            .ToDictionary(g => g.Key, g => new PerformanceGroup("", g.ToArray(), _history.Count));
        var samples = _list?.Samples.ToDictionary(s => s.ChampionId) ?? [];
        var term = Filter.Trim();
        var personal = Group == 3;
        IEnumerable<int> ids = personal ? pool.Keys.Where(CanPick) : samples.Keys;
        var rows = new List<MatchupRow>();
        foreach (var id in ids)
        {
            var name = NameOf(id);
            if (term.Length > 0 && !name.Contains(term, StringComparison.OrdinalIgnoreCase) && id.ToString() != term)
            {
                continue;
            }
            // 查询对方英雄时列表返回的是对方胜率。本人视角的列表不能用于给自己推荐其对手。
            var sample = personal && Target == 0 ? null : samples.GetValueOrDefault(id);
            var rate = Target == 0 ? sample?.WinRate : 100 - sample?.WinRate;
            if (Group == 1 && rate <= 50 || Group == 2 && rate >= 50)
            {
                continue;
            }
            var record = pool.GetValueOrDefault(id);
            var state = _unavailable.Contains(id) ? "已选 / 禁用" :
                _pickable is null ? "未确认" : CanPick(id) ? "可选" : "不可选";
            rows.Add(new MatchupRow(id, name, rate, sample?.Games ?? 0, record?.Count ?? 0,
                record?.Wins ?? 0, record?.Samples ?? 0, state));
        }
        MatchRows = rows.OrderBy(r => r.Rate is null ? 2 : r.Small ? 1 : 0)
            .ThenByDescending(r => Group == 2 ? -r.Rate : r.Rate)
            .ThenByDescending(r => r.Played).ThenByDescending(r => r.Known > 0 ? r.Wins / (double)r.Known : -1)
            .ThenByDescending(r => r.Games).ToArray();
        NotifyRows();
    }

    private bool CanPick(int id)
    {
        return _pickable?.Contains(id) == true && !_unavailable.Contains(id);
    }

    private void NotifyRows()
    {
        OnPropertyChanged(nameof(MatchRows));
        OnPropertyChanged(nameof(EmptyMatchups));
        OnPropertyChanged(nameof(Perspective));
        OnPropertyChanged(nameof(PoolHint));
    }

    private void RequestDetail(object? parameter)
    {
        if (parameter is not MatchupRow { Games: > 0 } row || _list is null)
        {
            return;
        }
        _cancel?.Cancel();
        _detailId = row.Id;
        Detail = "正在核对双方数据…";
        _requested = true;
    }

    private async Task LoadDetailAsync(LcuClient api, string lane, int id, string patch, CancellationToken token)
    {
        try
        {
            var data = await api.GetMatchupsAsync(Focus, lane, Tier, token, id, patch);
            token.ThrowIfCancellationRequested();
            var own = data.Samples.FirstOrDefault(s => s.ChampionId == (Target == 0 ? Focus : id));
            var enemy = data.Samples.FirstOrDefault(s => s.ChampionId == (Target == 0 ? id : Focus));
            if (own is null || enemy is null)
            {
                Detail = "双方数据不完整，无法计算对位详情。";
                return;
            }
            var share = own.LaneKills is double a && enemy.LaneKills is double b && a + b > 0
                ? $"{100 * a / (a + b):0.#}%" : "—";
            Detail = $"{NameOf(own.ChampionId)} 对 {NameOf(enemy.ChampionId)}   ·   胜率 {own.WinRate:0.0}% / {own.Games:N0} 场   ·   对线击杀占比 {share}";
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                Detail = "当前版本暂无可核对的双方数据。";
                System.Diagnostics.Debug.WriteLine("对位详情读取失败：" + ex.GetType().Name);
            }
        }
    }

    private static string TeamSummary(IReadOnlyList<int> ids)
    {
        if (ids.Count == 0)
        {
            return "暂无可见英雄";
        }
        var roles = new Dictionary<string, int>();
        int physical = 0, magic = 0, control = 0, engage = 0, known = 0;
        foreach (var id in ids)
        {
            var description = GameIconCatalog.Find("champions", id)?.Description;
            var role = description?.Split('\n').FirstOrDefault(s => s.StartsWith("定位：", StringComparison.Ordinal));
            if (role is not null)
            {
                foreach (var label in role[3..].Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    roles[label] = roles.GetValueOrDefault(label) + 1;
                }
            }
            // 使用本地技能效果原文，计数是带该类线索的英雄数，不把职业映射成伤害比例。
            var spells = new[] { "passive", "q", "w", "e", "r" }
                .Select(slot => GameIconCatalog.Find("abilities", $"{id}-{slot}")?.Description)
                .Where(text => text?.Contains("效果：") == true).Select(text => text!.Split("效果：")[^1]).ToArray();
            if (spells.Length == 0)
            {
                continue;
            }
            known++;
            physical += spells.Any(s => s.Contains("物理伤害")) ? 1 : 0;
            magic += spells.Any(s => s.Contains("魔法伤害")) ? 1 : 0;
            control += spells.Any(HasControl) ? 1 : 0;
            engage += spells.Any(s => HasControl(s) && (s.Contains("冲刺") || s.Contains("突进") || s.Contains("跃向"))) ? 1 : 0;
        }
        var labels = string.Join("  ", roles.Select(pair => $"{pair.Key} {pair.Value}"));
        var missing = roles.Count == 0 ? "定位未知" : string.Join("、", new[] { "坦克", "射手" }.Where(k => !roles.ContainsKey(k)));
        var hint = missing.Length == 0 ? "" : roles.Count == 0 ? missing : $"未见{missing}";
        return $"可见 {ids.Count}  {labels}  {hint}\n技能覆盖 {known}/{ids.Count}  ·  物理 {physical}  魔法 {magic}  硬控 {control}  位移带控 {engage}";

        static bool HasControl(string text)
        {
            return text.Contains("击飞") || text.Contains("晕眩") || text.Contains("眩晕") ||
                text.Contains("禁锢") || text.Contains("魅惑") || text.Contains("压制") || text.Contains("嘲讽");
        }
    }
    #endregion
}

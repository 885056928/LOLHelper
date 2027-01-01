using System.Windows.Input;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed partial class ChampionGuideViewModel : ObservableObject
{
    public ChampionGuideViewModel()
    {
        ToggleCommand = new RelayCommand(Toggle);
        RefreshCommand = new RelayCommand(Refresh);
        MatchupCommand = new RelayCommand(ToggleMatchups);
        ReloadMatchupsCommand = new RelayCommand(ReloadMatchups);
        DetailCommand = new RelayCommand(RequestDetail);
        ApplyRunesCommand = new RelayCommand(RequestApply);
        RestoreRunesCommand = new RelayCommand(RequestRestore);
    }

    #region 属性
    private int _championId;
    private int _queue;
    private string _assigned = "";
    private string _lane = "";
    private bool _isOpen;
    private bool _requested;
    private string _status = "";
    private string _balance = "";
    private ChampionBuild? _build;
    private CancellationTokenSource? _cancel;
    private Task _load = Task.CompletedTask;
    private static readonly Dictionary<string, string> Positions = new()
    {
        ["上路"] = "top", ["打野"] = "jungle", ["中路"] = "mid", ["下路"] = "adc", ["辅助"] = "support"
    };

    public bool IsOpen { get => _isOpen; private set => Set(ref _isOpen, value); }
    public int ChampionId { get => _championId; private set => Set(ref _championId, value); }
    public string ChampionName => ChampionId > 0 ? GameIconCatalog.ChampionName(ChampionId, $"英雄 {ChampionId}") : "尚未选择英雄";
    public bool CanChooseLane => _queue is 400 or 420 or 430 or 440 or 480 or 490 or 700;
    public IEnumerable<string> Lanes => Positions.Keys;
    public string Lane
    {
        get => _lane;
        set
        {
            if (value is not null && Positions.ContainsKey(value) && Set(ref _lane, value))
            {
                Refresh(null);
            }
        }
    }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Balance { get => _balance; private set => Set(ref _balance, value); }
    public ChampionBuild? Build { get => _build; private set => Set(ref _build, value); }
    internal Task Loading => _load;
    #endregion

    #region 命令
    public ICommand ToggleCommand { get; }
    public ICommand RefreshCommand { get; }
    #endregion

    #region 方法
    private void Toggle(object? parameter)
    {
        IsMatchOpen = false;
        IsOpen = !IsOpen;
        Refresh(null);
    }

    private void Refresh(object? parameter)
    {
        _cancel?.Cancel();
        _requested = IsOpen || IsMatchOpen;
        ClearMatchups();
        _pendingRune = null;
        SetBuild(null);
        RuneMessage = "";
        Balance = "";
        Status = "等待读取当前选择…";
    }

    internal async Task ObserveAsync(LcuClient api, MayhemSelectionSnapshot selection, CancellationToken token,
        PlayerProfile? owner = null, IReadOnlyList<MatchRecord>? history = null, string patch = "")
    {
        if (_owner?.Puuid != owner?.Puuid || _patch != patch)
        {
            _owner = owner;
            _patch = patch;
            Refresh(null);
        }
        var position = selection.Position.ToLowerInvariant();
        if (_queue != selection.QueueId || _assigned != position)
        {
            _assigned = position;
            _queue = selection.QueueId;
            OnPropertyChanged(nameof(CanChooseLane));
            // 未分配分路时由玩家主动选择，避免自动套用其他位置的样本。
            var lane = position switch
            {
                "top" => "上路", "jungle" => "打野", "middle" => "中路", "bottom" => "下路", "utility" => "辅助", _ => ""
            };
            Set(ref _lane, lane, nameof(Lane));
            Refresh(null);
        }
        if (ChampionId != selection.ChampionId)
        {
            ChampionId = selection.ChampionId;
            OnPropertyChanged(nameof(ChampionName));
            Refresh(null);
        }
        ObserveDraft(selection, history);
        if (!_requested && _pendingRune is null)
        {
            return;
        }
        await StopAsync();
        _requested = false;
        if (IsMatchOpen)
        {
            StartMatchups(api, token);
            return;
        }
        if (!IsOpen)
        {
            return;
        }
        if (_pendingRune is { } operation && _owner is not null)
        {
            _pendingRune = null;
            _cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            _load = WriteRunesAsync(api, _owner, selection, operation, _cancel.Token);
            return;
        }
        if (ChampionId <= 0)
        {
            Status = "选定英雄后自动读取，交换英雄时同步更新。";
            return;
        }
        if (!CanChooseLane && _queue is not (450 or 2400))
        {
            Status = _queue == 0 ? "等待客户端确认模式。" : "当前模式暂无推荐数据。";
            return;
        }
        if (CanChooseLane && !Positions.ContainsKey(Lane))
        {
            Status = "请选择分路查看出装和符文。";
            return;
        }
        _cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        _load = LoadAsync(api, CanChooseLane ? Positions[Lane] : "none", _cancel.Token);
    }

    private async Task LoadAsync(LcuClient api, string position, CancellationToken token)
    {
        var champion = ChampionId;
        var aram = position == "none";
        var mode = aram ? "极地大乱斗 · 全段位" : $"排位{Lane} · 黄金及以上";
        var note = _queue == 2400 ? "（仅供参考，非海克斯数据）" : "";
        Status = $"正在读取 {mode}{note}…";
        try
        {
            var build = await api.GetChampionBuildAsync(champion, position, token);
            token.ThrowIfCancellationRequested();
            SetBuild(build);
            Status = $"OP.GG {build.Patch} · {mode}{note}" +
                (_patch.Length > 0 && build.Patch != _patch ? " · 版本不同，仅供参考" : "");
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }
            System.Diagnostics.Debug.WriteLine("推荐读取失败：" + ex.GetType().Name);
            Status = $"OP.GG 暂无可用的{mode}推荐，可刷新重试。";
        }
        if (!aram || token.IsCancellationRequested)
        {
            return;
        }
        // 平衡数据和出装来源独立，一项不可用时保留另一项。
        Balance = "正在读取极地大乱斗平衡数据…";
        try
        {
            var balance = await api.GetAramBalanceAsync(champion, token);
            token.ThrowIfCancellationRequested();
            Balance = balance is null ? "该英雄暂无极地大乱斗平衡记录" :
                $"ARAMonly {balance.Patch} · 极地大乱斗{note}\n{balance.Adjustments}";
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine("大乱斗平衡读取失败：" + ex.GetType().Name);
            Balance = "大乱斗平衡数据暂不可用，可刷新重试。";
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            return;
        }
    }

    private async Task StopAsync()
    {
        if (_cancel is not null)
        {
            _cancel.Cancel();
            await _load;
            _cancel.Dispose();
            _cancel = null;
        }
    }

    internal async Task ResetAsync()
    {
        await StopAsync();
        IsOpen = false;
        IsMatchOpen = false;
        _owner = null;
        _patch = "";
        ResetDraft();
        _queue = 0;
        _assigned = "";
        ChampionId = 0;
        Set(ref _lane, "", nameof(Lane));
        OnPropertyChanged(nameof(ChampionName));
        OnPropertyChanged(nameof(CanChooseLane));
        Refresh(null);
    }
    #endregion
}

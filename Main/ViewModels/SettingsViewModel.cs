using System.IO;
using System.Windows.Input;
using LCU_API;

namespace Main.ViewModels;

internal sealed class SettingsViewModel : ObservableObject
{
    public SettingsViewModel(MainViewModel main, MatchHistoryDatabase? database, PlayerProfile? owner)
    {
        _main = main;
        _database = database;
        _owner = owner?.Puuid ?? "";
        Account = owner?.Name ?? "尚无本地账号";
        ResetWeightsCommand = new RelayCommand(ResetWeights);
        LoadDraft(main.Preferences);
    }

    #region 属性
    private readonly MainViewModel _main;
    private readonly MatchHistoryDatabase? _database;
    private readonly string _owner;
    private string _search = "";
    private string _status = "";
    private string _summary = "正在读取本地数据…";
    private LocalDataStatus? _data;
    private bool _autoAccept;
    private bool _autoHonor;
    private bool _autoStart;
    private bool _overlay;
    private string _endpoint = "";
    private string _model = "";

    public PlayerTagRules Tags { get; private set; } = new();
    public bool CanSave => _database is not null;
    public bool CanExport => _data is not null;
    public string Account { get; }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public string Status { get => _status; internal set => Set(ref _status, value); }
    public bool AutoAccept { get => _autoAccept; set => Set(ref _autoAccept, value); }
    public bool AutoHonor { get => _autoHonor; set => Set(ref _autoHonor, value); }
    public bool AutoStart { get => _autoStart; set => Set(ref _autoStart, value); }
    public bool Overlay { get => _overlay; set => Set(ref _overlay, value); }
    public string Endpoint { get => _endpoint; set => Set(ref _endpoint, value); }
    public string Model { get => _model; set => Set(ref _model, value); }
    public IReadOnlyList<ScoreWeight> Rift { get; private set; } = [];
    public IReadOnlyList<ScoreWeight> Aram { get; private set; } = [];
    public IReadOnlyList<SavedNote> Notes { get; private set; } = [];
    public string NoteCount => $"{Notes.Count} / {_data?.Notes.Count ?? 0}";
    public string EmptyHint => Notes.Count > 0 ? "" : _data is null ? "暂无可用数据" :
        _data.Notes.Count == 0 ? "可在玩家卡片或贡献分析中添加备注" : "没有匹配的备注";
    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                Filter();
            }
        }
    }
    #endregion

    #region 命令
    public ICommand ResetWeightsCommand { get; }
    #endregion

    #region 方法
    private void Filter()
    {
        var term = Search.Trim();
        Notes = _data?.Notes.Where(n => n.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            n.Player.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            n.Note.Label.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            n.Note.Text.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(NoteCount));
        OnPropertyChanged(nameof(EmptyHint));
    }

    private void LoadDraft(AssistantSettings settings)
    {
        AutoAccept = settings.AutoAccept;
        AutoHonor = settings.AutoHonor;
        AutoStart = settings.AutoStart;
        Overlay = settings.Overlay;
        Endpoint = settings.Endpoint;
        Model = settings.Model;
        // 草稿独立于已应用的规则，关闭窗口不改变卡片。
        Tags = settings.Tags with { };
        OnPropertyChanged(nameof(Tags));
        SetWeights(settings);
    }

    private void ResetWeights(object? parameter)
    {
        SetWeights(AssistantSettings.Defaults);
        WeightsChanged();
    }

    private void WeightsChanged()
    {
        Status = "权重已调整，保存设置后生效。";
    }

    private void SetWeights(AssistantSettings settings)
    {
        string[] names = ["参团", "输出", "生存", "承伤", "经济", "支援", "推塔"];
        Rift = names.Select((name, i) => new ScoreWeight(name, settings.RiftWeights[i], WeightsChanged)).ToArray();
        Aram = names.Select((name, i) => new ScoreWeight(name, settings.AramWeights[i], WeightsChanged)).ToArray();
        OnPropertyChanged(nameof(Rift));
        OnPropertyChanged(nameof(Aram));
    }

    private AssistantSettings Draft()
    {
        var settings = new AssistantSettings(AutoAccept, AutoHonor, AutoStart, Overlay,
            Rift.Select(w => w.Value).ToArray(), Aram.Select(w => w.Value).ToArray(), Endpoint.Trim(), Model.Trim())
        {
            Tags = Tags with { }
        };
        settings.Validate();
        return settings;
    }

    internal async Task RefreshAsync()
    {
        if (_database is null)
        {
            Summary = "演示模式不读取或修改本地数据。";
            return;
        }
        _data = await _database.ReadDataStatusAsync(_owner, default);
        OnPropertyChanged(nameof(CanExport));
        Filter();
        if (_data is null)
        {
            Summary = _database.Warning ?? "数据读取失败，请重试。";
            return;
        }
        Summary = $"个人战绩 {_data.Matches}   ·   全员详情 {_data.Details}   ·   时间线 {_data.Timelines}   ·   胜点 {_data.Points}";
        _main.RefreshPlayerNotes(_owner, _data.Notes);
    }

    internal PlayerNotebookViewModel Notebook(SavedNote entry)
    {
        return new PlayerNotebookViewModel(_database, _owner, entry.Player, entry.Name);
    }

    internal async Task SaveAsync()
    {
        await _main.SavePreferencesAsync(Draft());
        Status = "已保存本机设置，评分和模型将在新打开的窗口中生效。";
    }

    internal async Task ExportAsync(string path)
    {
        await RefreshAsync();
        if (_data is null)
        {
            throw new IOException("未读到本地数据，已停止导出。");
        }
        // 搜索条件不能截断备份，导出页面当前配置和本账号的全部备注。
        var backup = new SettingsBackup(SettingsBackup.Format, SettingsBackup.CurrentVersion, DateTimeOffset.UtcNow,
            _owner, Draft(), _data.Notes.ToDictionary(x => x.Player, x => x.Note));
        await backup.WriteAsync(path, default);
        Status = $"已导出当前设置和 {backup.Notes.Count} 条备注，请妥善保管备份。";
    }

    internal async Task ImportAsync(string path, Func<SettingsBackup, bool> confirm)
    {
        var backup = await SettingsBackup.ReadAsync(path, _owner, default);
        if (!confirm(backup))
        {
            Status = "已取消导入。";
            return;
        }
        var inserted = await _main.SavePreferencesAsync(backup.Settings, _owner, backup);
        LoadDraft(backup.Settings);
        await RefreshAsync();
        Status = $"已导入设置，新增 {inserted} 条备注，保留本机已有的 {backup.Notes.Count - inserted} 条。";
    }
    #endregion
}

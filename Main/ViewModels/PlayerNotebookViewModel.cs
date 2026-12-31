using LCU_API;

namespace Main.ViewModels;

public sealed class PlayerNotebookViewModel : ObservableObject
{
    internal PlayerNotebookViewModel(MatchHistoryDatabase? database, string owner, string player, string name)
    {
        _database = database;
        Owner = owner;
        Player = player;
        Name = name;
    }

    #region 属性
    private readonly MatchHistoryDatabase? _database;
    private PlayerNote _note = PlayerNote.Empty;
    private string _status = "正在读取本地记录…";
    private bool _isReady;
    private string _label = PlayerNote.Empty.Label;
    private string _text = "";
    internal string Owner { get; }
    internal string Player { get; }
    internal PlayerNote Note => _note;
    public string Name { get; }
    public IReadOnlyList<Encounter> Encounters { get; private set; } = [];
    public IReadOnlyList<string> Labels => PlayerNote.Labels;
    public int MaxLength => PlayerNote.MaxLength;
    public string Label { get => _label; set => Set(ref _label, value); }
    public string Text { get => _text; set => Set(ref _text, value); }
    public bool IsReady { get => _isReady; private set => Set(ref _isReady, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Badge => _note.Label != PlayerNote.Empty.Label ? _note.Label : _note.Text.Length > 0 ? "有备注" : "备注";
    public string SavedLabel => _note.Label;
    public string CountText => Encounters.Count > 0 ? $"遇见 {Encounters.Count} 次" : "未记录";
    public string Hint => $"{Summary}\n{Badge}  {_note.Text}\n点击查看历史遭遇、编辑备注";
    public string Summary => Encounters.Count == 0 ? "暂无可确认的历史遭遇" :
        $"{Describe(true)}     {Describe(false)}";
    #endregion

    #region 命令
    #endregion

    #region 方法
    private string Describe(bool sameTeam)
    {
        var matches = Encounters.Where(x => x.SameTeam == sameTeam).ToArray();
        var wins = matches.Count(x => x.Mine.Win == true);
        var losses = matches.Count(x => x.Mine.Win == false);
        var rate = wins + losses == 0 ? "—" : $"{wins * 100d / (wins + losses):0}%";
        return $"{(sameTeam ? "同队" : "交手")} {matches.Length} 次 · {wins} 胜 {losses} 负 · 胜率 {rate}";
    }

    internal void Apply(PlayerNote note, IEnumerable<Encounter> encounters)
    {
        Encounters = encounters.OrderByDescending(x => x.Mine.StartedAt).ThenByDescending(x => x.Mine.GameId)
            .Select(x => x with { Other = x.Other with
                { ChampionName = Assets.GameIconCatalog.ChampionName(x.Other.ChampionId, x.Other.ChampionName) } }).ToArray();
        OnPropertyChanged(nameof(Encounters));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Summary));
        UpdateNote(note);
        Status = _database is null ? "演示数据，备注仅在本次预览中有效。" : "仅本机当前账号可见，清空文字并选择“无标签”可删除。";
        IsReady = true;
    }

    internal void UpdateNote(PlayerNote note)
    {
        _note = note;
        Label = note.Label;
        Text = note.Text;
        OnPropertyChanged(nameof(SavedLabel));
        OnPropertyChanged(nameof(Badge));
        OnPropertyChanged(nameof(Hint));
    }

    internal PlayerNotebookViewModel CreateDraft()
    {
        // 独立编辑副本，取消不改变卡片，后台补齐同场详情时也不会覆盖正在输入的文字。
        var draft = new PlayerNotebookViewModel(_database, Owner, Player, Name);
        draft.Apply(_note, Encounters);
        return draft;
    }

    internal async Task LoadAsync(CancellationToken token)
    {
        IsReady = false;
        if (_database is null)
        {
            Apply(_note, Encounters);
            return;
        }
        var data = await _database.ReadRelationsAsync(Owner, [Player], token);
        token.ThrowIfCancellationRequested();
        if (data is null)
        {
            Status = "本地数据读取失败，请关闭后重试。";
            return;
        }
        Apply(data.Notes.GetValueOrDefault(Player, PlayerNote.Empty), data.Between(Owner, Player));
    }

    internal async Task<bool> SaveAsync()
    {
        if (!IsReady)
        {
            return false;
        }
        IsReady = false;
        var note = new PlayerNote(Label, Text.Trim());
        try
        {
            // 弹窗固定打开时的账号和目标。落盘结束前不关闭，避免切换账号时写到新账号。
            if (_database is not null && !await _database.SaveNoteAsync(Owner, Player, note, CancellationToken.None))
            {
                Status = "保存失败，请检查本地战绩库后重试。";
                return false;
            }
            UpdateNote(note);
            return true;
        }
        finally
        {
            IsReady = true;
        }
    }
    #endregion
}

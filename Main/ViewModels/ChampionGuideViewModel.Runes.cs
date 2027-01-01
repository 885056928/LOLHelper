using System.IO;
using System.Text;
using System.Windows.Input;
using LCU_API;

namespace Main.ViewModels;

public sealed partial class ChampionGuideViewModel
{
    #region 属性
    private PlayerProfile? _owner;
    private string _patch = "";
    private int _coreIndex;
    private int _runeIndex;
    private bool _writing;
    private string _runeMessage = "";
    private sealed record RuneRequest(string Patch, RuneSetup? Setup);
    private RuneRequest? _pendingRune;
    public IReadOnlyList<string> CoreNames { get; private set; } = [];
    public IReadOnlyList<string> RuneNames { get; private set; } = [];
    public int CoreIndex
    {
        get => _coreIndex;
        set
        {
            if (value >= 0 && value < CoreNames.Count && Set(ref _coreIndex, value))
            {
                OnPropertyChanged(nameof(GuideRows));
            }
        }
    }
    public int RuneIndex
    {
        get => _runeIndex;
        set
        {
            if (value >= 0 && value < RuneNames.Count && Set(ref _runeIndex, value))
            {
                RuneMessage = "";
                NotifyRunes();
            }
        }
    }
    private RuneChoice? CurrentRunes => Build?.RuneChoices.ElementAtOrDefault(RuneIndex);
    public bool CanChangeRunes => !_writing && _pendingRune is null;
    public bool CanApplyRunes => CanChangeRunes && _owner is not null && CurrentRunes?.Setup is not null &&
        ChampionId > 0 && Build?.Patch == _patch && _patch.Length > 0;
    public bool CanRestoreRunes => CanChangeRunes && _owner is not null && _queue > 0;
    public string RuneMessage { get => _runeMessage; private set => Set(ref _runeMessage, value); }
    public string RuneHint => Build is null || CanApplyRunes || !CanChangeRunes
        ? "按场次排列  ·  应用前自动备份，仅写入助手专页  ·  装备与技能仅供查看"
        : "未确认账号、完整符文或匹配的版本，当前方案仅供查看。";
    public IReadOnlyList<GuideRow> GuideRows
    {
        get
        {
            if (Build is null)
            {
                return [];
            }
            var rows = Build.Rows.Where(row => row.Category != "runes")
                .Select(row => row.Label == "核心装备" ? Build.CoreChoices[CoreIndex] : row);
            return [.. rows, .. CurrentRunes?.Rows ?? []];
        }
    }
    #endregion

    #region 命令
    public ICommand ApplyRunesCommand { get; }
    public ICommand RestoreRunesCommand { get; }
    #endregion

    #region 方法
    private void SetBuild(ChampionBuild? build)
    {
        Build = build;
        _coreIndex = _runeIndex = 0;
        CoreNames = build?.CoreChoices.Select((_, i) => $"核心装备 {i + 1}").ToArray() ?? [];
        RuneNames = build?.RuneChoices.Select((_, i) => $"符文方案 {i + 1}").ToArray() ?? [];
        OnPropertyChanged(nameof(CoreNames));
        OnPropertyChanged(nameof(RuneNames));
        OnPropertyChanged(nameof(CoreIndex));
        OnPropertyChanged(nameof(RuneIndex));
        NotifyRunes();
    }

    private void NotifyRunes()
    {
        OnPropertyChanged(nameof(GuideRows));
        OnPropertyChanged(nameof(CanChangeRunes));
        OnPropertyChanged(nameof(CanApplyRunes));
        OnPropertyChanged(nameof(CanRestoreRunes));
        OnPropertyChanged(nameof(RuneHint));
    }

    private void RequestApply(object? parameter)
    {
        if (CanApplyRunes && CurrentRunes?.Setup is { } setup)
        {
            // 固定用户点击时预览的整套方案，在下一次已核对账号、英雄和队列的选人轮询中执行一次。
            _pendingRune = new RuneRequest(Build!.Patch, setup);
            RuneMessage = "等待核对当前选择…";
            NotifyRunes();
        }
    }

    private void RequestRestore(object? parameter)
    {
        if (CanRestoreRunes)
        {
            _pendingRune = new RuneRequest("", null);
            RuneMessage = "等待核对上次备份…";
            NotifyRunes();
        }
    }

    private async Task WriteRunesAsync(LcuClient api, PlayerProfile owner, MayhemSelectionSnapshot selection,
        RuneRequest request, CancellationToken token)
    {
        _writing = true;
        NotifyRunes();
        try
        {
            var account = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(owner.Puuid)));
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LOLHelper", "RunePages", account + ".json");
            var result = request.Setup is null
                ? await api.RestoreRunesAsync(owner, selection, path, token)
                : await api.ApplyRunesAsync(owner, selection, request.Patch, request.Setup, path, token);
            token.ThrowIfCancellationRequested();
            RuneMessage = result;
        }
        catch (Exception ex) when (token.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine("选人上下文已变化，停止符文操作：" + ex.GetType().Name);
        }
        catch (Exception ex)
        {
            RuneMessage = ex is InvalidOperationException or LcuApiException ? ex.Message :
                "未能确认符文操作结果，请在客户端检查，助手不会自动重试。";
        }
        finally
        {
            _writing = false;
            NotifyRunes();
        }
    }
    #endregion
}

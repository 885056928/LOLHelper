using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LCU_API;
using Main.Assets;

namespace Main.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel() : this(null) { }

    internal MainViewModel(MatchHistoryDatabase? historyDatabase)
    {
        _historyDatabase = historyDatabase;
        NavigateCommand = new RelayCommand(Navigate);
        ResetHistoryFiltersCommand = new RelayCommand(ResetHistoryFilters);
        OpenRecentMatchCommand = new RelayCommand(OpenRecentMatch);
        DismissReportCommand = new RelayCommand(DismissReport);
        OpenReportCommand = new RelayCommand(OpenReport);
        ReplayCommand = new RelayCommand(ExecuteReplay);
        OpenCategoryCommand = new RelayCommand(OpenCategory);
        RefreshCommand = new RelayCommand(_ => { _refreshRequested = true; Notice = "已请求刷新，正在等待当前操作结束。"; });
        SelectPlayerCommand = new RelayCommand(x => SelectedPlayer = x as PlayerRowViewModel);
        RetryPersonalDetailsCommand = new RelayCommand(RetryPersonalDetails);
        PreviousPersonalPageCommand = new RelayCommand(_ => MovePersonalPage(-1));
        NextPersonalPageCommand = new RelayCommand(_ => MovePersonalPage(1));
        MayhemRankings.RetryRequested += RequestMayhemRankingRefresh;
    }

    #region 属性
    private const int PersonalPageSize = 10;
    private static readonly TimeSpan MonitorInterval = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ReadyCheckInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan VersionCheckInterval = TimeSpan.FromDays(1);
    private int _personalPage;
    private bool _updatingPersonalPage;
    private LcuClient? _api;
    private LcuEventListener? _events;
    public ChampionGuideViewModel Guide { get; } = new();
    internal event EventHandler? HistoryAccountChanging;
    internal ReviewCache AdviceCache { get; } = new();
    private readonly ReadyCheckAcceptanceState _acceptance = new();
    private readonly AutoMatchmakingState _autoMatchmaking = new();
    private readonly AutoHonorState _autoHonor = new();
    private PlayerProfile? _profile;
    private readonly MatchHistoryDatabase? _historyDatabase;
    private PlayerProfile? _historyOwner;
    private CancellationTokenSource? _contentCancellation;
    private Task _contentTask = Task.CompletedTask;
    private bool _contentRefreshesPersonal;
    private bool _refreshRequested;
    private string _rosterSignature = "";
    private string _phase = "None";
    private string _connectionStatus = "等待客户端";
    private string _gameVersionText = "LOL —";
    private string _gameVersionDescription = "连接客户端后读取游戏版本";
    private string? _gameVersion;
    private string _iconDatabaseStatus = "资料库：等待版本检测";
    private DateTimeOffset _nextVersionCheck;
    private bool _contentChecksVersion;
    private string _notice = "请打开英雄联盟客户端，程序会自动连接。";
    private string _profileName = "等待登录";
    private string _profileLevel = "—";
    private ImageSource? _profileIcon;
    private string _profileIconStatus = "连接客户端后读取头像";
    private string _rank = "等待读取段位";
    private PlayerRanks? _personalRanks;
    private string _personalState = "连接客户端后读取个人战绩，每页10条。";
    private string _lastUpdated = "尚未读取";
    private bool _autoAcceptEnabled = true;
    private bool _autoStartEnabled;
    private bool _autoHonorEnabled = true;
    private bool _isLoading;
    private bool _demo;
    private int _selectedPage;
    private PlayerRowViewModel? _selectedPlayer;
    private MatchRecord? _selectedPersonalMatch;
    private MatchDetailsViewModel? _personalDetails;
    private CancellationTokenSource? _personalDetailsCancellation;
    private Task _personalDetailsTask = Task.CompletedTask;
    private bool _personalDetailsStopped;

    public string ConnectionStatus
    {
        get => _connectionStatus;
        private set
        {
            if (Set(ref _connectionStatus, value)) OnPropertyChanged(nameof(DetailsHint));
        }
    }

    public string DetailsHint => NoHistoryResults ? "没有符合条件的战绩，请更改筛选条件或重置。" :
        _profile is null && _historyOwner is null
        ? "连接客户端后可查看该局全员详情。"
        : "选择左侧一场战绩，查看该局全员对局。";
    public string GameVersionText { get => _gameVersionText; private set => Set(ref _gameVersionText, value); }
    public string GameVersionDescription { get => _gameVersionDescription; private set => Set(ref _gameVersionDescription, value); }
    public string IconDatabaseStatus { get => _iconDatabaseStatus; private set => Set(ref _iconDatabaseStatus, value); }
    public string Notice { get => _notice; private set => Set(ref _notice, value); }
    public string ProfileName { get => _profileName; private set => Set(ref _profileName, value); }
    public string ProfileLevel { get => _profileLevel; private set => Set(ref _profileLevel, value); }
    public ImageSource? ProfileIcon { get => _profileIcon; private set => Set(ref _profileIcon, value); }
    public string ProfileIconStatus { get => _profileIconStatus; private set => Set(ref _profileIconStatus, value); }
    public string Rank { get => _rank; private set => Set(ref _rank, value); }
    public string PersonalState { get => _personalState; private set => Set(ref _personalState, value); }
    public string LastUpdated { get => _lastUpdated; private set => Set(ref _lastUpdated, value); }
    public bool AutoAcceptEnabled { get => _autoAcceptEnabled; set => Set(ref _autoAcceptEnabled, value); }
    public bool AutoHonorEnabled
    {
        get => _autoHonorEnabled;
        set
        {
            if (!Set(ref _autoHonorEnabled, value)) return;
            Notice = value ? "已开启自动点赞：优先组队好友，其余随机队友。" : "已关闭自动点赞。";
        }
    }
    public bool AutoStartEnabled
    {
        get => _autoStartEnabled;
        set
        {
            if (!Set(ref _autoStartEnabled, value)) return;
            // 关闭后立即取消倒计时；已发出但未确认的请求仍保留去重标记。
            _autoMatchmaking.CancelCountdown();
            Notice = value ? "已开启自动开始：进入房间后等待10秒，队伍就绪时开始匹配。" : "已关闭自动开始对局。";
        }
    }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public int SelectedPage
    {
        get => _selectedPage;
        set
        {
            if (!Set(ref _selectedPage, value)) return;
            if (value != 1)
            {
                _replayCancellation?.Cancel();
            }
            if (value == 1 && SelectedPersonalMatch is null) SelectedPersonalMatch = PersonalPageMatches.FirstOrDefault();
        }
    }
    private bool HasExperienceCounts => _profile?.XpSinceLastLevel is >= 0 && _profile.XpUntilNextLevel is > 0 &&
        _profile.XpSinceLastLevel <= _profile.XpUntilNextLevel;
    public bool HasProfileExperience => HasExperienceCounts || _profile?.PercentCompleteForNextLevel is >= 0 and <= 100;
    public double ProfileExperiencePercent => HasExperienceCounts ? _profile!.XpSinceLastLevel!.Value * 100.0 / _profile.XpUntilNextLevel!.Value :
        _profile?.PercentCompleteForNextLevel ?? 0;
    public string ProfileExperienceText => HasExperienceCounts
        ? $"经验 {_profile!.XpSinceLastLevel:N0} / {_profile.XpUntilNextLevel:N0} · {ProfileExperiencePercent:0.#}%"
        : HasProfileExperience ? $"经验进度 {ProfileExperiencePercent:0.#}%" : _profile is null ? "连接客户端后读取经验" : "客户端未提供经验进度";
    public MatchRecord? SelectedPersonalMatch
    {
        get => _selectedPersonalMatch;
        set
        {
            // 重建分页列表时 ListBox 会暂时回写 null；完成后统一恢复选择，避免重复加载详情。
            if (_updatingPersonalPage && value is null)
            {
                return;
            }
            var keepDetails = value is not null && value.GameId == _selectedPersonalMatch?.GameId && PersonalDetails is not null;
            if (_selectedPersonalMatch?.GameId != value?.GameId)
            {
                _replayCancellation?.Cancel();
            }
            if (!Set(ref _selectedPersonalMatch, value))
            {
                return;
            }
            NotifyReplay();
            if (keepDetails)
            {
                // 补全选中的摘要时保留正在加载的同场详情，避免反复读取。
                PersonalDetails!.UpdateSummary(value!);
            }
            else
            {
                ReloadPersonalDetails();
            }
        }
    }
    public MatchDetailsViewModel? PersonalDetails { get => _personalDetails; private set => Set(ref _personalDetails, value); }
    public string PhaseText => PhaseLabel(_phase);
    public bool IsInChampionSelect => _phase == "ChampSelect";
    public bool ShowAnalysisEnemies => _phase is "GameStart" or "InProgress" or "Reconnect";
    public bool IsAnalysisAvailable => IsInChampionSelect || ShowAnalysisEnemies;
    public string AlliesLabel => Allies.FirstOrDefault()?.Member.Team == "蓝方" ? "蓝方（本人队伍未确定）" : "队友";
    public string EnemiesLabel => Enemies.FirstOrDefault()?.Member.Team == "红方" ? "红方（本人队伍未确定）" : "对手";
    public string AlliesAnalysisSummary => AnalysisSummary(Allies);
    public string EnemiesAnalysisSummary => AnalysisSummary(Enemies);
    public string RosterHint => _phase == "ChampSelect" ? "选人阶段：展示可见队友；匿名玩家保留占位。" :
        _phase is "GameStart" or "InProgress" or "Reconnect" ? "展示双方可见玩家 · 全部模式最近15局 · 点击玩家查看明细" : "进入选人或加载阶段后自动读取队伍。";
    public IReadOnlyList<MatchRecord> RecentPersonalMatches => PersonalMatches.Take(15).ToArray();
    public string PersonalSummary => PersonalMatches.Count == 0 ? "暂无可用战绩" : PlayerRowViewModel.Summarize(RecentPersonalMatches);
    public IReadOnlyList<MatchRecord> LatestMatches => PersonalMatches.Take(5).ToArray();
    public string PersonalKda => PersonalCount == 0 ? "—" : PlayerRowViewModel.FormatKda(RecentPersonalMatches);
    public string PersonalResults
    {
        get
        {
            var matches = RecentPersonalMatches;
            var unknown = matches.Count(x => x.Win is null);
            return $"{matches.Count(x => x.Win == true)} 胜  {matches.Count(x => x.Win == false)} 负" +
                (unknown == 0 ? "" : $"  {unknown} 未知");
        }
    }
    public int PersonalCount => PersonalMatches.Count;
    public IconLibraryViewModel IconLibrary { get; } = new();
    public string PersonalWinRate
    {
        get
        {
            var recent = RecentPersonalMatches;
            var known = recent.Count(x => x.Win is not null);
            return known == 0 ? "—" : $"{recent.Count(x => x.Win == true) * 100.0 / known:0}%";
        }
    }
    public ObservableCollection<MatchRecord> PersonalMatches { get; } = [];
    public ObservableCollection<MatchRecord> PersonalPageMatches { get; } = [];
    public int PersonalPageNumber => _personalPage + 1;
    public int PersonalPageCount => Math.Max(1, (_filteredMatches.Count + PersonalPageSize - 1) / PersonalPageSize);
    public bool CanPreviousPersonalPage => _personalPage > 0;
    public bool CanNextPersonalPage => _personalPage + 1 < PersonalPageCount;
    public string PersonalPageSummary => PersonalMatches.Count == 0 ? "暂无战绩 · 每页10条" :
        HasHistoryFilters ? $"符合 {_filteredMatches.Count} / {PersonalMatches.Count} 局 · 第 {PersonalPageNumber}/{PersonalPageCount} 页" :
        $"共 {PersonalMatches.Count} 局 · 第 {PersonalPageNumber}/{PersonalPageCount} 页 · 每页10条";
    public ObservableCollection<PlayerRowViewModel> Allies { get; } = [];
    public ObservableCollection<PlayerRowViewModel> Enemies { get; } = [];
    public PlayerRowViewModel? SelectedPlayer
    {
        get => _selectedPlayer;
        set
        {
            if (_selectedPlayer == value) return;
            if (_selectedPlayer is not null) _selectedPlayer.IsSelected = false;
            Set(ref _selectedPlayer, value);
            if (value is not null) value.IsSelected = true;
        }
    }
    #endregion

    #region 命令
    public ICommand NavigateCommand { get; }
    public ICommand OpenRecentMatchCommand { get; }
    public ICommand OpenCategoryCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand SelectPlayerCommand { get; }
    public ICommand RetryPersonalDetailsCommand { get; }
    public ICommand PreviousPersonalPageCommand { get; }
    public ICommand NextPersonalPageCommand { get; }
    #endregion

    #region 方法
    private void Navigate(object? parameter)
    {
        if (int.TryParse(parameter?.ToString(), out var page)) SelectedPage = page;
    }

    private void OpenRecentMatch(object? parameter)
    {
        // 断连时仍可定位已读取的记录，并查看本地保存的详情。
        if (parameter is not MatchRecord match) return;
        // 胜负带跨越两页。先定位当前数据中的场次，再切页，避免自动加载错误的首局。
        var index = PersonalMatches.IndexOf(match);
        if (index < 0)
        {
            return;
        }
        // 从概览跳转时目标可能被筛选隐藏，直接在完整列表中定位目标页。
        var wasFiltered = HasHistoryFilters;
        if (wasFiltered)
        {
            ClearHistoryFilters();
            RebuildHistoryResults();
        }
        if (wasFiltered || _personalPage != index / PersonalPageSize)
        {
            _personalPage = index / PersonalPageSize;
            UpdatePersonalPage();
        }
        SelectedPersonalMatch = PersonalMatches[index];
        SelectedPage = 1;
    }

    private void OpenCategory(object? parameter)
    {
        if (parameter is not string category || !IconLibrary.Categories.ContainsKey(category)) return;
        // 快捷入口进入整个分类，不让上一次的关键词把新分类筛空。
        IconLibrary.SearchTerm = "";
        IconLibrary.Category = category;
        SelectedPage = 3;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RestoreHistoryAsync(cancellationToken);
            do
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    await RefreshControlAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _autoMatchmaking.CancelCountdown();
                    ApplyGamePhase("None");
                    await StopMayhemRankingsAsync();
                    MayhemRankings.Clear();
                    await StopContentAsync();
                    await StopPersonalDetailsAsync();
                    await StopSessionAsync();
                    _api?.Dispose();
                    _api = null;
                    NotifyReplay();
                    ClearGameVersion();
                    _profile = null;
                    _personalDetailsStopped = false;
                    if (_historyOwner is not null)
                    {
                        ShowOfflineStatus();
                        if (SelectedPersonalMatch is not null && PersonalDetails?.Players.Count is not > 0) ReloadPersonalDetails();
                    }
                    NotifyExperience();
                    ProfileIcon = null;
                    ProfileIconStatus = "连接客户端后读取头像";
                    _rosterSignature = "";
                    Allies.Clear();
                    Enemies.Clear();
                    NotifyTeamLabels();
                    SelectedPlayer = null;
                    ConnectionStatus = "连接不可用";
                    Notice = FriendlyError(ex) + " 程序会检查客户端并重新连接。";
                }
                // 只在排队和确认阶段缩短同一串行监控的间隔，减少错过两轮之间短暂状态的机会。
                var interval = AutoAcceptEnabled && _phase is ("Matchmaking" or "ReadyCheck") ? ReadyCheckInterval : MonitorInterval;
                var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                if (_events is null)
                {
                    await Task.Delay(interval, cancellationToken);
                }
                else if (elapsed < interval)
                {
                    // 同一轮只消费一个唤醒信号，连续换人等事件最多每 250 毫秒复查一次。
                    await _events.WaitAsync(interval - elapsed, cancellationToken);
                    var remaining = TimeSpan.FromMilliseconds(250) - System.Diagnostics.Stopwatch.GetElapsedTime(started);
                    if (remaining > TimeSpan.Zero)
                    {
                        await Task.Delay(remaining, cancellationToken);
                    }
                }
            } while (!cancellationToken.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 关闭窗口时由生命周期令牌结束监控，不属于请求失败。
        }
        finally
        {
            ApplyGamePhase("None");
            await StopMayhemRankingsAsync();
            await StopContentAsync();
            await StopPersonalDetailsAsync();
            await StopSessionAsync();
            _api?.Dispose();
            _api = null;
            ClearGameVersion();
            _profile = null;
            NotifyExperience();
            ProfileIcon = null;
            ProfileIconStatus = "连接客户端后读取头像";
        }
    }

    private async Task StopSessionAsync()
    {
        if (_events is not null)
        {
            await _events.DisposeAsync();
            _events = null;
        }
        await StopReportAsync();
        await Guide.ResetAsync();
    }

    private async Task RefreshControlAsync(CancellationToken token)
    {
        if (_api is null)
        {
            var connection = await LcuConnectionDiscovery.DiscoverAsync(token);
            if (connection is null) { ConnectionStatus = "等待客户端"; return; }
            _api = new LcuClient(connection, _acceptance, _autoMatchmaking, _autoHonor);
            _events = new LcuEventListener(connection, token);
            ClientProcessId = connection.ClientWindowProcessId;
            await SetConnectedProfileAsync(await _api.GetCurrentProfileAsync(token));
            _refreshRequested = true;
            ConnectionStatus = "客户端已连接";
            Notice = "已连接本机客户端。自动接受可随时关闭。";
        }
        var phase = await _api.GetPhaseAsync(token);
        var currentProfile = await _api.GetCurrentProfileAsync(token);
        bool profileIconChanged;
        if (currentProfile.Puuid != _profile!.Puuid)
        {
            ResetAugmentOverlayGame();
            ApplyMayhemSelection(false);
            await StopMayhemRankingsAsync();
            MayhemRankings.Clear();
            // 同一个客户端可能切换账号；等待旧读取结束后清除旧账号内容，避免混用身份与统计。
            await StopContentAsync();
            await StopReportAsync();
            await Guide.ResetAsync();
            await SetConnectedProfileAsync(currentProfile);
            profileIconChanged = true;
            Allies.Clear();
            Enemies.Clear();
            SelectedPlayer = null;
            NotifyTeamLabels();
            _rosterSignature = "";
            _refreshRequested = true;
        }
        else
        {
            profileIconChanged = ApplyProfile(currentProfile);
        }
        // 确认窗口有时限。先在已核对身份的连接上处理弹窗，避免等待上一阶段的资料读取收尾。
        try
        {
            var accepted = await _api.CheckAndAcceptAsync(() => AutoAcceptEnabled && !_demo, phase, token);
            if (!string.IsNullOrWhiteSpace(accepted)) Notice = accepted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            Notice = _acceptance.AwaitingConfirmation
                ? "自动接受未确认：" + FriendlyError(ex) + " 本轮不重复提交，请在客户端确认。"
                : "读取对局确认失败：" + FriendlyError(ex) + " 将继续检查。";
        }
        var phaseChanged = phase != _phase;
        if (phaseChanged)
        {
            ApplyMayhemSelection(false);
            await StopMayhemRankingsAsync();
            await StopContentAsync();
            if (phase != "ChampSelect")
            {
                await Guide.ResetAsync();
            }
            ApplyGamePhase(phase);
        }
        var honor = new AutoHonorResult("", true);
        try
        {
            honor = await _api.CheckAndHonorAsync(() => AutoHonorEnabled && !_demo, phase, _profile!.Puuid, token);
            if (!string.IsNullOrWhiteSpace(honor.Message)) Notice = honor.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            // 点赞选择或整单提交失败时暂停自动返回，下一轮读取票单或等待有界超时。
            honor = new AutoHonorResult("自动点赞未完成：" + FriendlyError(ex) + " 请在客户端确认。", false);
            Notice = honor.Message;
        }
        try
        {
            // 等待用户主动请求的回放时暂停自动开局，避免下载期间进入匹配。
            var autoStart = await _api.CheckAndStartNextAsync(
                () => AutoStartEnabled && !_demo && honor.CanReturnToLobby && _replayCancellation is null, phase, _profile!.Puuid, token);
            if (!string.IsNullOrWhiteSpace(autoStart)) Notice = string.IsNullOrWhiteSpace(honor.Message) ? autoStart : honor.Message + " " + autoStart;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            Notice = "自动开始未完成：" + FriendlyError(ex) + " 请在客户端查看；不会连续重复提交。";
        }
        IReadOnlyList<RosterMember> roster;
        if (phase == "ChampSelect")
        {
            var selection = await _api.GetMayhemSelectionAsync(_profile!, token);
            roster = selection.Roster;
            await Guide.ObserveAsync(_api, selection, token, _profile, PersonalMatches, ObservedPatch);
            await ObserveMayhemRankingsAsync(_api, selection.IsMayhemSelection, selection.ChampionId, token);
        }
        else
        {
            roster = await _api.GetRosterAsync(phase, _profile!, token);
        }
        await ObserveReportAsync(_api, _profile!, phase, token);
        await ObserveAugmentOverlayGameAsync(token);
        var signature = phase is "ChampSelect" or "GameStart" or "InProgress" or "Reconnect"
            ? string.Join('|', roster.Select(x => $"{x.Team}:{x.Slot}:{x.SummonerId}:{x.Puuid}:{x.IsAnonymous}:{x.Name}")) : "";
        var changed = signature != _rosterSignature;
        // 使用既有监控每日检查版本；资料下载进行中不因检查间隔到期而取消自身。
        var checkVersion = _contentTask.IsCompleted && DateTimeOffset.UtcNow >= _nextVersionCheck;
        if (changed || _refreshRequested || profileIconChanged || checkVersion)
        {
            // 头像或名单变化中断数据任务时，接续原本需要读取的个人及队伍战绩。
            var resumeContent = !_contentTask.IsCompleted;
            var force = _refreshRequested || (_contentRefreshesPersonal && resumeContent);
            var refreshVersion = force || checkVersion || (_contentChecksVersion && resumeContent);
            await StopContentAsync();
            _refreshRequested = false;
            _rosterSignature = signature;
            if (changed || phaseChanged)
            {
                Allies.Clear();
                Enemies.Clear();
                foreach (var member in roster)
                {
                    var row = new PlayerRowViewModel(member) { Champion = _api.ChampionName(member.ChampionId) };
                    row.ApplyTagRules(_preferences.Tags);
                    (member.Team == "对手" || member.Team == "红方" ? Enemies : Allies).Add(row);
                }
                SelectedPlayer = Allies.FirstOrDefault() ?? Enemies.FirstOrDefault();
                NotifyTeamLabels();
            }
            _contentCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            // 保留任务所有权：阶段变化时先取消并等待旧任务，关闭时同样等待，避免过期数据覆盖。
            // 头像放在既有受控数据任务中读取，不阻塞自动接受轮询；仅换头像时不重读战绩。
            var rows = changed || force || resumeContent ? Allies.Concat(Enemies).ToArray() : [];
            _contentRefreshesPersonal = force;
            _contentChecksVersion = refreshVersion;
            _contentTask = LoadContentAsync(_api, rows, force, force || profileIconChanged || ProfileIcon is null, refreshVersion, _contentCancellation.Token);
        }
        foreach (var member in roster)
        {
            var row = Allies.Concat(Enemies).FirstOrDefault(x => x.Member.Team == member.Team && x.Member.Slot == member.Slot);
            row?.UpdateMember(member, _api.ChampionName(member.ChampionId));
        }
    }

    internal bool ApplyProfile(PlayerProfile profile)
    {
        if (_profile?.Puuid != profile.Puuid)
        {
            _personalRanks = null;
        }
        _acceptance.BindAccount(profile.Puuid);
        _autoMatchmaking.BindAccount(profile.Puuid);
        _autoHonor.BindAccount(profile.Puuid);
        _personalDetailsStopped = false;
        var iconChanged = _profile is null || _profile.Puuid != profile.Puuid || _profile.ProfileIconId != profile.ProfileIconId;
        _profile = profile;
        ProfileName = profile.Name;
        ProfileLevel = $"等级 {profile.Level}";
        NotifyExperience();
        if (iconChanged)
        {
            NotifyReplay();
            // 账号或头像 ID 变化时立即撤下旧图，不能暂时显示另一个账号或最近英雄的图片。
            ProfileIcon = null;
            ProfileIconStatus = "正在读取召唤师头像";
        }
        return iconChanged;
    }

    internal async Task LoadProfileIconAsync(LcuClient api, PlayerProfile profile, CancellationToken token)
    {
        bool IsCurrent() => _profile?.Puuid == profile.Puuid && _profile.ProfileIconId == profile.ProfileIconId;
        try
        {
            var bytes = await api.GetProfileIconAsync(profile.ProfileIconId, token);
            token.ThrowIfCancellationRequested();
            if (!IsCurrent()) return;
            if (bytes is null)
            {
                ProfileIcon = null;
                ProfileIconStatus = "客户端未提供此头像，点击刷新数据重试。";
                return;
            }
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            // 完整载入后释放流，图片只驻留内存，不保存账号头像或客户端凭据。
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            token.ThrowIfCancellationRequested();
            if (!IsCurrent()) return;
            ProfileIcon = image;
            ProfileIconStatus = "召唤师头像";
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            // 图片资源失败只影响头像，不重置客户端连接或自动接受状态。
            token.ThrowIfCancellationRequested();
            if (!IsCurrent()) return;
            ProfileIcon = null;
            ProfileIconStatus = "头像读取失败，点击刷新数据重试。";
            System.Diagnostics.Debug.WriteLine($"召唤师头像读取失败：{ex.GetType().Name}");
        }
    }

    internal void ClearGameVersion()
    {
        _gameVersion = null;
        _nextVersionCheck = default;
        GameVersionText = "LOL —";
        GameVersionDescription = "连接客户端后读取游戏版本";
    }

    internal async Task LoadGameVersionAsync(LcuClient api, CancellationToken token)
    {
        try
        {
            var version = await api.GetGameVersionAsync(token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_api, api)) return;
            var parsed = Version.Parse(version.Split('+')[0]);
            GameVersionText = $"LOL {parsed.Major}.{parsed.Minor}";
            GameVersionDescription = "当前英雄联盟版本：" + version;
            var previous = _gameVersion;
            _gameVersion = version;
            if (previous != version)
            {
                OnPropertyChanged(nameof(ObservedPatch));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            // 版本读取失败不影响连接与自动操作，也不能保留之前客户端的版本号。
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_api, api)) return;
            GameVersionText = "LOL 版本未知";
            _gameVersion = null;
            GameVersionDescription = FriendlyError(ex) + " 点击刷新数据重试。";
        }
    }

    private async Task LoadContentAsync(LcuClient api, PlayerRowViewModel[] rows, bool refreshPersonal, bool refreshProfileIcon, bool checkVersion, CancellationToken token)
    {
        IsLoading = true;
        try
        {
            if (refreshPersonal && _historyDatabase is not null && PersonalMatches.Count == 0)
            {
                var cached = await _historyDatabase.ReadHistoryAsync(_profile!, _profile!, token);
                token.ThrowIfCancellationRequested();
                if (cached.Count > 0) ShowPersonalHistory(cached);
            }
            if (refreshProfileIcon) await LoadProfileIconAsync(api, _profile!, token);
            if (checkVersion)
            {
                _nextVersionCheck = DateTimeOffset.UtcNow.Add(VersionCheckInterval);
                await LoadGameVersionAsync(api, token);
            }
            // 英雄名称由本地资料按 ID 映射，刷新不再额外请求客户端名称目录。
            if (refreshPersonal)
            {
                try
                {
                    _personalRanks = await api.GetPlayerRanksAsync(null, token);
                    token.ThrowIfCancellationRequested();
                    Rank = _personalRanks.Summary;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    _personalRanks = null;
                    Rank = FriendlyError(ex);
                }
                try
                {
                    var existing = PersonalMatches.ToArray();
                    var history = _historyDatabase is null ? await api.GetPersonalHistoryAsync(_profile!, token)
                        : await _historyDatabase.SyncAsync(api, _profile!, _profile!, existing, token);
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(history, existing))
                    {
                        ShowPersonalHistory(history);
                    }
                    await RecoverReportAsync(api, _profile!, token);
                    PersonalState = _historyDatabase?.Warning ?? (history.Count == 0 ? "暂无个人战绩。" : $"已读取 {history.Count} 局 · 全部模式 · 时间为北京时间");
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    PersonalState = FriendlyError(ex) + (PersonalCount > 0 ? $" 已保留 {PersonalCount} 局，点击刷新重试。" : " 点击刷新重试。");
                }
            }
            // 先完成原有战绩读取，额外的段位请求串行排在后面，单个玩家不可查不影响其余卡片。
            var publicPlayers = new List<(PlayerRowViewModel Row, string Puuid)>();
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                row.Champion = api.ChampionName(row.Member.ChampionId);
                row.Notebook = null;
                row.PairLabel = "";
                row.PairHint = "";
                if (row.Member.IsAnonymous)
                {
                    continue;
                }
                row.SetRanks(null, "段位暂不可用");
                try
                {
                    var player = row.Member.Puuid == _profile!.Puuid ? _profile : await api.ResolvePlayerAsync(row.Member, token);
                    token.ThrowIfCancellationRequested();
                    row.Name = string.IsNullOrWhiteSpace(player.Name) ? "玩家" : player.Name;
                    row.Level = player.Level;
                    if (player.Puuid == _profile.Puuid)
                    {
                        row.SetRanks(_personalRanks);
                    }
                    else
                    {
                        publicPlayers.Add((row, player.Puuid));
                        row.SetRanks(null, "正在读取段位…");
                    }
                    await LoadPlayerHistoryAsync(api, row, player, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    row.HistoryState = FriendlyError(ex) + (row.Matches.Count > 0 ? " 正在显示本地战绩。" : " 点击刷新重试。");
                }
            }
            if (_historyDatabase is not null && publicPlayers.Count > 0)
            {
                await LoadRelationsAsync(publicPlayers, token);
            }
            foreach (var (row, puuid) in publicPlayers)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var ranks = await api.GetPlayerRanksAsync(puuid, token);
                    token.ThrowIfCancellationRequested();
                    row.SetRanks(ranks);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    row.SetRanks(null, "段位暂不可用 · " + FriendlyError(ex));
                }
            }
            if (_historyDatabase is not null && !_demo && (publicPlayers.Count > 0 || refreshPersonal && _phase is ("EndOfGame" or "Lobby")))
            {
                await FillSharedDetailsAsync(api, publicPlayers, token);
            }
            LastUpdated = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("HH:mm:ss");
            if (checkVersion && !_demo && _gameVersion is not null)
                await UpdateIconDatabaseAsync(api, _gameVersion, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 当前阶段已被替换，旧任务不提交结果。
        }
        catch (Exception ex)
        {
            Notice = "数据读取未完成：" + FriendlyError(ex) + " 点击刷新重试。";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task UpdateIconDatabaseAsync(LcuClient api, string version, CancellationToken token)
    {
        var progressActive = true;
        try
        {
            var bundled = GameIconCatalog.BundledEntries.Select(entry => new IconDatabaseEntry(entry.Category, entry.Id, entry.Name,
                entry.File, entry.Variant, entry.Description, entry.SourceUrl, true, Sha256: entry.Sha256)).ToArray();
            var progress = new Progress<string>(message =>
            {
                if (progressActive && !token.IsCancellationRequested && ReferenceEquals(_api, api)) IconDatabaseStatus = message;
            });
            var result = await api.UpdateIconDatabaseAsync(version, IconDatabase.DefaultDirectory, bundled, ValidateIconImage, progress, token);
            progressActive = false;
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_api, api)) return;
            ApplyIconDatabase(result, IconDatabase.DefaultDirectory);
            IconDatabaseStatus = result.Changed ? "资料库：已更新 " + GameVersionText : "资料库：当前版本已同步";
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_api, api)) return;
            IconDatabaseStatus = "资料库更新失败：" + FriendlyError(ex) + " 保留旧资料，等待下次每日检查或刷新数据重试。";
        }
        finally
        {
            progressActive = false;
        }
    }

    internal static void ValidateIconImage(byte[] bytes)
    {
        if (bytes.Length < 8 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("资源不是有效PNG图片。");
        using var stream = new MemoryStream(bytes, false);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (frame.PixelWidth is <= 0 or > 2048 || frame.PixelHeight is <= 0 or > 2048) throw new InvalidDataException("图标尺寸无效。");
        frame.Freeze();
    }

    internal void ApplyIconDatabase(IconDatabaseUpdate result, string directory)
    {
        // 磁盘清单可能已由另一个实例更新；是否刷新内存不能只看本次是否写入了磁盘。
        if (result.Changed || GameIconCatalog.DatabaseUpdatedAt != result.Database.UpdatedAt)
        {
            GameIconCatalog.ApplyDatabase(result.Database, directory);
            IconLibrary.ReloadCatalog();
        }
    }

    private async Task StopContentAsync()
    {
        if (_contentCancellation is not null) await _contentCancellation.CancelAsync();
        await _contentTask;
        _contentCancellation?.Dispose();
        _contentCancellation = null;
        _contentTask = Task.CompletedTask;
        _contentRefreshesPersonal = false;
    }

    private void NotifyPersonalSummary(long? selectedGameId = null)
    {
        MayhemAdvice?.UpdateHistory(PersonalMatches);
        Guide.RefreshPool();
        OnPropertyChanged(nameof(LatestMatches));
        OnPropertyChanged(nameof(PersonalKda));
        OnPropertyChanged(nameof(PersonalResults));
        OnPropertyChanged(nameof(PersonalSummary));
        OnPropertyChanged(nameof(PersonalCount));
        OnPropertyChanged(nameof(PersonalWinRate));
        OnPropertyChanged(nameof(RecentPersonalMatches));
        var targetId = selectedGameId ?? SelectedPersonalMatch?.GameId;
        HistoryModes = [AllModes, .. PersonalMatches.Select(x => x.Mode).Distinct().Order()];
        OnPropertyChanged(nameof(HistoryModes));
        OnPropertyChanged(nameof(HistoryMode));
        RebuildHistoryResults();
        var selected = _filteredMatches.FirstOrDefault(x => x.GameId == targetId);
        // 新记录会改变场次所在页；按 GameId 恢复页码，详情必须对应当前页可见的场次。
        if (targetId is not null)
        {
            _personalPage = selected is null ? 0 : _filteredMatches.IndexOf(selected) / PersonalPageSize;
        }
        UpdatePersonalPage();
        if (_filteredMatches.Count == 0 || SelectedPage == 1 || targetId is not null)
        {
            SelectedPersonalMatch = selected ?? PersonalPageMatches.FirstOrDefault();
        }
    }

    private void MovePersonalPage(int offset)
    {
        var next = _personalPage + offset;
        if (next < 0 || next >= PersonalPageCount) return;
        _personalPage = next;
        UpdatePersonalPage();
        SelectedPersonalMatch = PersonalPageMatches.FirstOrDefault();
    }

    private void UpdatePersonalPage()
    {
        _personalPage = Math.Clamp(_personalPage, 0, PersonalPageCount - 1);
        _updatingPersonalPage = true;
        try
        {
            PersonalPageMatches.Clear();
            foreach (var match in _filteredMatches.Skip(_personalPage * PersonalPageSize).Take(PersonalPageSize))
            {
                PersonalPageMatches.Add(match);
            }
        }
        finally { _updatingPersonalPage = false; }
        OnPropertyChanged(nameof(PersonalPageNumber));
        OnPropertyChanged(nameof(PersonalPageCount));
        OnPropertyChanged(nameof(PersonalPageSummary));
        OnPropertyChanged(nameof(CanPreviousPersonalPage));
        OnPropertyChanged(nameof(CanNextPersonalPage));
    }

    internal ReviewAdviceViewModel CreateDraftAdvice()
    {
        var model = new ReviewAdviceViewModel(ReviewScope.Draft, Preferences, AdviceCache, _demo);
        model.SetFacts(_profile?.Puuid ?? "", Guide.DraftFacts);
        return model;
    }

    private void NotifyTeamLabels()
    {
        OnPropertyChanged(nameof(AlliesAnalysisSummary));
        OnPropertyChanged(nameof(EnemiesAnalysisSummary));
        OnPropertyChanged(nameof(AlliesLabel));
        OnPropertyChanged(nameof(EnemiesLabel));
    }
    private static string AnalysisSummary(IEnumerable<PlayerRowViewModel> rows)
    {
        var players = rows.ToArray();
        var loaded = players.Count(x => x.Matches.Count > 0);
        return loaded == 0 ? "等待公开战绩" : $"已读取 {loaded}/{players.Length} 人 · " + PlayerRowViewModel.Summarize(players.SelectMany(x => x.Matches));
    }

    internal MatchDetailsViewModel CreateMatchDetails(MatchRecord match, bool refresh = false)
    {
        return new MatchDetailsViewModel(match, _profile ?? _historyOwner, _demo, _historyDatabase, _profile is null, refresh)
        {
            CompletePersonalRecord = CreateHistoryUpdater(_historyOwner?.Puuid),
            SettingsOwner = CanSaveSettings ? this : null
        };
    }

    private void NotifyExperience()
    {
        OnPropertyChanged(nameof(HasProfileExperience));
        OnPropertyChanged(nameof(ProfileExperiencePercent));
        OnPropertyChanged(nameof(ProfileExperienceText));
    }

    private void RetryPersonalDetails(object? parameter)
    {
        if (SelectedPersonalMatch is not null) ReloadPersonalDetails(refresh: true);
    }

    private void ReloadPersonalDetails(bool refresh = false)
    {
        if (_personalDetailsStopped) return;
        var previousTask = _personalDetailsTask;
        var previousCancellation = _personalDetailsCancellation;
        var cancellation = new CancellationTokenSource();
        _personalDetailsCancellation = cancellation;
        PersonalDetails = SelectedPersonalMatch is { } match ? CreateMatchDetails(match, refresh) : null;
        // 立即切换右侧内容，旧读取的结果只能留在旧 ViewModel，不能覆盖新选择。
        _personalDetailsTask = LoadPersonalDetailsAsync(PersonalDetails, previousTask, previousCancellation, cancellation);
    }

    private async Task LoadPersonalDetailsAsync(MatchDetailsViewModel? details, Task previousTask,
        CancellationTokenSource? previousCancellation, CancellationTokenSource cancellation)
    {
        if (previousCancellation is not null) await previousCancellation.CancelAsync();
        await previousTask;
        previousCancellation?.Dispose();
        // 快速连续选择时，排队中的过期详情不再发出请求。
        if (cancellation.IsCancellationRequested || !ReferenceEquals(PersonalDetails, details)) return;
        if (details is not null) await details.LoadAsync(cancellation.Token);
    }

    internal async Task StopPersonalDetailsAsync()
    {
        // 停止期间不允许界面继续排入读取，防止关闭等待中产生失去所有权的新任务。
        _personalDetailsStopped = true;
        await StopReplayAsync();
        if (_personalDetailsCancellation is not null) await _personalDetailsCancellation.CancelAsync();
        await _personalDetailsTask;
        _personalDetailsCancellation?.Dispose();
        _personalDetailsCancellation = null;
        _personalDetailsTask = Task.CompletedTask;
    }

    internal static string FriendlyError(Exception ex) => ex switch
    {
        LcuApiException api when api.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "客户端拒绝访问，请确认已登录或重启客户端。",
        LcuApiException api => api.Message,
        OperationCanceledException => "请求超时。",
        System.Net.Http.HttpRequestException => "本机客户端连接失败。",
        System.Text.Json.JsonException => "客户端数据格式无法解析。",
        _ => "操作失败（" + ex.GetType().Name + "）。"
    };

    private static string PhaseLabel(string phase) => phase switch
    {
        "None" => "未进入对局", "Lobby" => "组队大厅", "Matchmaking" => "正在匹配", "ReadyCheck" => "确认对局",
        "ChampSelect" => "选择英雄", "GameStart" => "等待进入游戏", "InProgress" => "游戏进行中", "Reconnect" => "等待重连",
        "WaitingForStats" => "等待结算", "PreEndOfGame" => "正在结算", "EndOfGame" => "对局结束", _ => phase
    };

    internal bool ApplyGamePhase(string phase)
    {
        if (_phase == phase) return false;
        _phase = phase;
        if (phase is not ("None" or "Lobby" or "EndOfGame"))
        {
            _replayCancellation?.Cancel();
        }
        NotifyReplay();
        ResetAugmentOverlayGame(phase is "InProgress" or "Reconnect");
        if (phase != "ChampSelect") ApplyMayhemSelection(false);
        // 先清除上一阶段的名单，再通知窗口显示，避免短暂展示上一场或已过期的队伍。
        Allies.Clear();
        Enemies.Clear();
        SelectedPlayer = null;
        NotifyTeamLabels();
        OnPropertyChanged(nameof(PhaseText));
        OnPropertyChanged(nameof(RosterHint));
        OnPropertyChanged(nameof(IsInChampionSelect));
        // 选人到加载属于同一分析流程，通知窗口切换布局而不是关闭重建。
        OnPropertyChanged(nameof(ShowAnalysisEnemies));
        OnPropertyChanged(nameof(IsAnalysisAvailable));
        _refreshRequested = true;
        return true;
    }

    public void LoadDemo(string phase = "GameStart")
    {
        _demo = true;
        AutoAcceptEnabled = false;
        AutoHonorEnabled = false;
        ConnectionStatus = "演示数据";
        IconDatabaseStatus = "资料库：演示模式不更新";
        GameVersionText = "LOL 演示";
        GameVersionDescription = "演示模式不读取真实客户端版本";
        Notice = "演示模式：不连接客户端，也不接受对局。";
        ApplyProfile(new PlayerProfile(1, "demo-0", "峡谷观察员#演示", 128, 0)
            { XpSinceLastLevel = 1920, XpUntilNextLevel = 3000, PercentCompleteForNextLevel = 64 });
        ProfileIcon = null;
        ProfileIconStatus = "演示模式未读取真实头像";
        Rank = "单双排  翡翠 II · 62 LP    /    灵活排位  黄金 I · 38 LP";
        ApplyGamePhase(phase);
        var names = new[] { "峡谷观察员#演示", "向风而行#CN1", "拾光#CN2", "夏日海盐#CN3", "青空#CN4", "长夜星河#CN5", "云间来信#CN6", "独行的剑#CN7", "山川与风#CN8", "黎明之前#CN9" };
        // 演示历史包含不同长度的英雄名和不同出装，便于核对概览、列表和详情的一致性。
        int[] demoChampions = [103, 99, 17, 81, 134, 103, 63, 45];
        for (var player = 0; player < (phase == "ChampSelect" ? 5 : 10); player++)
        {
            var championId = new[] { 103, 64, 89, 145, 516 }[player % 5];
            var row = new PlayerRowViewModel(new RosterMember(player < 5 ? "队友" : "对手", player, player + 1, "demo-" + player, names[player], championId, false)) { Champion = new[] { "阿狸", "盲僧", "蕾欧娜", "卡莎", "奥恩" }[player % 5] };
            var history = Enumerable.Range(0, 15).Select(i => new MatchRecord(1000 + player * 20 + i, DateTimeOffset.UtcNow.AddHours(-i * 3), championId, row.Champion,
                i % 3 == 0 ? 450 : 420, LcuJson.QueueName(i % 3 == 0 ? 450 : 420), (i + player) % 3 != 0, 6 + i % 7, 2 + i % 4, 8 + i % 8, 170 + i * 3, 1800 + i * 20)
            { ItemIds = [3089, 3020, 3157, 3135, 4645, 0, 3363], SpellIds = [4, 14], PerkIds = [8112, 8126, 8140, 8135, 8226, 8210, 8100, 8200] }).ToArray();
            if (player == 0)
            {
                for (var index = 1; index < history.Length; index++)
                {
                    var hero = demoChampions[index % demoChampions.Length];
                    if (index is 4 or 7 or 10 or 12 or 13)
                    {
                        // 仅离线演示提供固定强化组合，便于从统计页反查对应的个人战绩。
                        history[index] = history[index] with
                        {
                            QueueId = 2400,
                            Mode = LcuJson.QueueName(2400),
                            AugmentIds = index % 2 == 0 ? [1001, 1002, 1004] : [1001, 1005, 1006]
                        };
                    }
                    history[index] = history[index] with
                    {
                        ChampionId = hero,
                        ChampionName = GameIconCatalog.ChampionName(hero, $"英雄 {hero}"),
                        ItemIds = hero switch
                        {
                            81 => [3078, 3042, 3158, 6694, 0, 0, 3363],
                            17 => [3115, 6653, 3020, 3116, 3089, 0, 3340],
                            99 => [3020, 6655, 4645, 3089, 0, 0, 3340],
                            _ => history[index].ItemIds
                        }
                    };
                }
            }
            row.Level = 128 + player;
            row.SetRanks(new PlayerRanks(player % 2 == 0 ? "翡翠 II" : "钻石 IV",
                player % 3 == 0 ? "黄金 I" : "未定级", player % 2 == 0 ? 62 : 18, player % 3 == 0 ? 38 : null));
            row.SetHistory(history);
            if (player > 0)
            {
                var notebook = new PlayerNotebookViewModel(null, "demo-0", row.Member.Puuid, row.Name);
                notebook.Apply(player == 1 ? new PlayerNote("配合良好", "配合游走及时") : PlayerNote.Empty,
                    PersonalMatches.Take(player == 1 ? 5 : player % 4).Select((mine, i) =>
                        new Encounter(mine, history[i] with { GameId = mine.GameId }, i % 3 != 2)));
                row.Notebook = notebook;
            }
            if (player is 1 or 2)
            {
                row.PairLabel = "疑似组队 A";
                row.PairHint = "演示数据 · 两名玩家近期同队 4 局，可能组队。";
            }
            (player < 5 ? Allies : Enemies).Add(row);
            if (player == 0) foreach (var match in history) PersonalMatches.Add(match);
        }
        NotifyTeamLabels();
        SelectedPlayer = Allies[0];
        SelectedPage = 1;
        PersonalState = "全部模式 · 每页10条 · 演示数据";
        LastUpdated = "演示";
        NotifyPersonalSummary();
    }
    #endregion
}

using System.IO;
using System.Net.Http;
using System.Windows.Input;
using LCU_API;

namespace Main.ViewModels;

internal class ReviewAdviceViewModel : ObservableObject
{
    internal ReviewAdviceViewModel(ReviewScope scope, AssistantSettings settings, ReviewCache cache, bool demo)
    {
        _scope = scope;
        _cache = cache;
        _demo = demo;
        _endpoint = settings.Endpoint;
        _model = settings.Model;
        SaveAdviceCommand = new RelayCommand(SaveAdvice);
    }

    #region 属性
    private readonly ReviewScope _scope;
    private readonly ReviewCache _cache;
    private readonly bool _demo;
    private string _identity = "";
    private string _endpoint;
    private string _model;
    private string _aiStatus = "";
    private bool _busy;
    private IReadOnlyList<ReviewComment> _comments = [];
    private IReadOnlyDictionary<int, ReviewEvent> _evidence = new Dictionary<int, ReviewEvent>();
    public string AdviceTitle => _scope == ReviewScope.Trend ? "多局表现分析" : "选人队伍分析";
    public bool Stream { get; set; }
    public string Endpoint
    {
        get => _endpoint;
        set
        {
            if (Set(ref _endpoint, value))
            {
                Restore();
            }
        }
    }
    public string Model
    {
        get => _model;
        set
        {
            if (Set(ref _model, value))
            {
                Restore();
            }
        }
    }
    public string AiStatus { get => _aiStatus; private set => Set(ref _aiStatus, value); }
    public bool Busy
    {
        get => _busy;
        protected set
        {
            if (Set(ref _busy, value))
            {
                OnPropertyChanged(nameof(Idle));
                OnPropertyChanged(nameof(CanGenerate));
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(GenerateLabel));
                OnBusyChanged();
            }
        }
    }
    public bool Idle => !Busy;
    public bool CanGenerate => Idle && !_demo && Facts.Count > 0;
    public bool CanSave => CanGenerate && Comments.Count > 0 && _identity.Length > 0;
    public string GenerateLabel => Busy ? "处理中…" : Comments.Count > 0 ? "重新生成" : "生成 AI 点评";
    public IReadOnlyList<string> Facts { get; private set; } = [];
    public IReadOnlyList<ReviewComment> Comments
    {
        get => _comments;
        private set
        {
            if (Set(ref _comments, value))
            {
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(GenerateLabel));
            }
        }
    }
    private string CacheKey => ReviewCache.Key(_scope, _identity, Endpoint, Model, Facts);
    #endregion

    #region 命令
    public ICommand? LocateEvidenceCommand { get; protected init; }
    public ICommand SaveAdviceCommand { get; }
    #endregion

    #region 方法
    internal void SetFacts(string identity, IReadOnlyList<string> facts, IReadOnlyDictionary<int, ReviewEvent>? evidence = null)
    {
        _identity = identity;
        Facts = facts;
        _evidence = evidence ?? new Dictionary<int, ReviewEvent>();
        OnPropertyChanged(nameof(Facts));
        OnPropertyChanged(nameof(CanGenerate));
        Restore();
    }

    protected virtual void OnBusyChanged()
    {
    }

    private void ShowComments(IReadOnlyList<ReviewComment> comments)
    {
        // 复用点评时重新关联当前时间线对象，不能持有旧玩家或旧筛选的事件引用。
        Comments = comments.Select(c => c with { Evidence = _evidence.GetValueOrDefault(c.Number) }).ToArray();
    }

    private void Restore()
    {
        Comments = [];
        AiStatus = _demo ? "演示模式不调用模型。" : "";
        if (_demo || _identity.Length == 0 || Facts.Count == 0 || string.IsNullOrWhiteSpace(Model) ||
            !AssistantSettings.TryGetEndpoint(Endpoint, out _))
        {
            return;
        }
        try
        {
            ShowComments(_cache.Read(CacheKey, Facts));
            if (Comments.Count > 0)
            {
                AiStatus = "已复用完整点评，未发送请求。";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or InvalidDataException)
        {
            AiStatus = "本机点评读取失败，可以手动重新生成。";
        }
    }

    private void SaveAdvice(object? parameter)
    {
        if (!CanSave)
        {
            return;
        }
        try
        {
            _cache.Save(CacheKey, Comments);
            AiStatus = "已保存当前点评，下次数据和模型相同时复用。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AiStatus = "未能写入本机，当前会话仍可查看。";
        }
    }

    internal async Task GenerateAsync(string key, CancellationToken token, HttpMessageHandler? handler = null)
    {
        if (!CanGenerate)
        {
            return;
        }
        Busy = true;
        var facts = Facts;
        var cacheKey = CacheKey;
        var previous = Comments;
        AiStatus = "正在生成点评…";
        bool Current()
        {
            return ReferenceEquals(facts, Facts) && cacheKey == CacheKey;
        }
        void Preview(IReadOnlyList<ReviewComment> items)
        {
            if (Current() && !token.IsCancellationRequested)
            {
                ShowComments(items);
                AiStatus = $"已校验 {items.Count} 条，正在接收…";
            }
        }
        try
        {
            var result = await ReviewAiClient.GenerateAsync(Endpoint, Model, key, facts, token, handler, _scope, Stream ? Preview : null);
            token.ThrowIfCancellationRequested();
            if (Current())
            {
                if (_identity.Length > 0)
                {
                    _cache.Store(cacheKey, result);
                }
                ShowComments(result);
                AiStatus = "请对照本地事实核实建议。";
            }
        }
        catch (Exception ex)
        {
            if (Current())
            {
                Comments = previous;
                AiStatus = ex switch
                {
                    OperationCanceledException when token.IsCancellationRequested => "已停止等待，服务商可能已接收请求。",
                    ArgumentException or InvalidDataException => ex.Message,
                    OperationCanceledException => "模型请求超时，未自动重试。",
                    HttpRequestException => "模型服务连接失败，请核对地址和网络。",
                    _ => "无法解析模型回复，已保留本地分析。"
                };
            }
        }
        finally
        {
            Busy = false;
        }
    }
    #endregion
}

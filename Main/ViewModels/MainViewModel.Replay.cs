using System.IO;
using System.Windows.Input;
using LCU_API;

namespace Main.ViewModels;

public sealed partial class MainViewModel
{
    #region 属性
    private CancellationTokenSource? _replayCancellation;
    private Task _replayTask = Task.CompletedTask;
    public string ReplayLabel => _replayCancellation is null ? "观看回放" : "取消等待";
    public bool CanReplay => _replayCancellation is not null ||
        (!_demo && !_personalDetailsStopped && SelectedPersonalMatch is { GameId: > 0 } &&
        _api is not null && _profile is not null && _phase is "None" or "Lobby" or "EndOfGame");
    public string ReplayHint => _replayCancellation is not null ? "停止等待，不删除客户端已下载的录像" :
        _demo || _api is null ? "请连接游戏客户端后观看本人录像" :
        SelectedPersonalMatch is null ? "请选择一场个人战绩" :
        CanReplay ? "由客户端下载并播放该局录像，切换场次会停止等待" : "请在对局及排队结束后观看";
    #endregion

    #region 命令
    public ICommand ReplayCommand { get; }
    #endregion

    #region 方法
    private void NotifyReplay()
    {
        OnPropertyChanged(nameof(ReplayLabel));
        OnPropertyChanged(nameof(CanReplay));
        OnPropertyChanged(nameof(ReplayHint));
    }

    private void ExecuteReplay(object? parameter)
    {
        if (_replayCancellation is not null)
        {
            _replayCancellation.Cancel();
            return;
        }
        if (!CanReplay || _api is null || _profile is null || SelectedPersonalMatch is not { } match)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(match.GameVersion) && PersonalDetails?.Players.FirstOrDefault()?.Record is { } detail &&
            detail.GameId == match.GameId)
        {
            match = match with { GameVersion = detail.GameVersion };
        }
        _replayCancellation = new CancellationTokenSource();
        NotifyReplay();
        _replayTask = PlayReplayAsync(_api, _profile, match, _replayCancellation.Token);
    }

    private async Task PlayReplayAsync(LcuClient api, PlayerProfile owner, MatchRecord match, CancellationToken token)
    {
        try
        {
            await api.WatchReplayAsync(match, owner, message => Notice = message, token);
            Notice = "已请求客户端播放本局录像。";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Notice = "已停止等待回放，客户端已接收的请求仍可能完成。";
        }
        catch (Exception ex)
        {
            Notice = "回放未完成：" + (ex is InvalidOperationException or TimeoutException or InvalidDataException
                ? ex.Message : FriendlyError(ex));
        }
        finally
        {
            _replayCancellation?.Dispose();
            _replayCancellation = null;
            NotifyReplay();
        }
    }

    private async Task StopReplayAsync()
    {
        // 与主监控共享连接，释放连接或切换账号前必须等回放流程退出。
        NotifyReplay();
        _replayCancellation?.Cancel();
        await _replayTask;
    }
    #endregion
}

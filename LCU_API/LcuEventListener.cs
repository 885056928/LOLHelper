using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace LCU_API;

/// <summary>只将客户端事件转为一次提前轮询的信号。动作仍由串行监控重新读取 HTTP 状态后决定。</summary>
public sealed class LcuEventListener : IAsyncDisposable
{
    public LcuEventListener(LcuConnection connection, CancellationToken token)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        _listener = ListenAsync(connection, _stop.Token);
    }

    private readonly CancellationTokenSource _stop;
    private readonly Task _listener;
    private readonly SemaphoreSlim _signal = new(0, 1);

    public async Task WaitAsync(TimeSpan timeout, CancellationToken token)
    {
        await _signal.WaitAsync(timeout, token);
    }

    public static bool IsRefreshEvent(ReadOnlyMemory<byte> payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 3 &&
                root[0].ValueKind == JsonValueKind.Number && root[0].TryGetInt32(out var type) && type == 8 &&
                root[1].ValueKind == JsonValueKind.String && root[1].ValueEquals("OnJsonApiEvent") &&
                LcuJson.Text(root[2], "uri") is "/lol-gameflow/v1/gameflow-phase" or "/lol-gameflow/v1/session"
                    or "/lol-champ-select/v1/session" or "/lol-lobby/v2/lobby" or "/lol-matchmaking/v1/ready-check"
                    or "/lol-ranked/v1/current-lp-change-notification";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task ListenAsync(LcuConnection connection, CancellationToken token)
    {
        var endpoint = new Uri($"wss://127.0.0.1:{connection.Port}/");
        using var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        handler.ServerCertificateCustomValidationCallback = (request, _, _, _) =>
            request.RequestUri is { Scheme: "https" or "wss", Host: "127.0.0.1" } uri && uri.Port == connection.Port;
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        var authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("riot:" + connection.Token));
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                socket.Options.SetRequestHeader("Authorization", authorization);
                using (var opening = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    opening.CancelAfter(TimeSpan.FromSeconds(5));
                    await socket.ConnectAsync(endpoint, invoker, opening.Token).ConfigureAwait(false);
                }
                await socket.SendAsync("[5,\"OnJsonApiEvent\"]"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
                await ReceiveAsync(socket, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                // 事件服务可能晚于 HTTP 服务启动。断开期间原有轮询继续运行。
                System.Diagnostics.Debug.WriteLine("客户端事件连接暂不可用：" + ex.GetType().Name);
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
        }
    }

    private async Task ReceiveAsync(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (part.MessageType == WebSocketMessageType.Close)
            {
                return;
            }
            // 无关事件也可能携带大段数据，超过上限后丢弃整条消息，继续读取后续帧。
            if (message.Length <= 1024 * 1024)
            {
                message.Write(buffer, 0, part.Count);
            }
            if (part.EndOfMessage)
            {
                if (part.MessageType == WebSocketMessageType.Text && message.Length <= 1024 * 1024 &&
                    _signal.CurrentCount == 0 && IsRefreshEvent(message.GetBuffer().AsMemory(0, (int)message.Length)))
                {
                    _signal.Release();
                }
                message.SetLength(0);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try
        {
            await _listener;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // 停止时也可能正在等待重连。
        }
        finally
        {
            _signal.Dispose();
            _stop.Dispose();
        }
    }
}

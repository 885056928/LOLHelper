using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Main.Overlay;

internal sealed record OcrWord(string Text, double X, double Y, double Width, double Height, int Line);
internal sealed record OcrFrame(int Width, int Height, IReadOnlyList<OcrWord> Words, string Error);

/// <summary>复用系统Windows PowerShell的WinRT投影，无需升级WPF目标框架或安装OCR第三方包。</summary>
internal sealed class AugmentOcrWorker : IAsyncDisposable
{
    public AugmentOcrWorker()
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell/v1.0/powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "Overlay", "Recognize-Augments.ps1") })
            start.ArgumentList.Add(arg);
        _process = Process.Start(start) ?? throw new InvalidOperationException("无法启动Windows文字识别。");
        _error = _process.StandardError.ReadToEndAsync();
    }

    private readonly Process _process;
    private readonly Task<string> _error;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<OcrFrame> ReadAsync(object request, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), timeout.Token);
        var line = await _process.StandardOutput.ReadLineAsync(timeout.Token);
        if (line is null) throw new InvalidOperationException("文字识别进程已退出，请重新开启强化评级。");
        var frame = JsonSerializer.Deserialize<OcrFrame>(line, JsonOptions) ?? throw new InvalidDataException("文字识别未返回有效数据。");
        if (!string.IsNullOrWhiteSpace(frame.Error)) throw new InvalidOperationException(frame.Error);
        if (frame.Width <= 0 || frame.Height <= 0 || frame.Words is null) throw new InvalidDataException("文字识别结果不完整。");
        return frame;
    }

    public async ValueTask DisposeAsync()
    {
        // OCR可能正在WinRT内部等待；退出时终止自有辅助进程，再等待释放，不遗留后台识别。
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync();
        var error = await _error;
        if (!string.IsNullOrWhiteSpace(error)) Debug.WriteLine("Windows OCR：" + error);
        _process.Dispose();
    }
}

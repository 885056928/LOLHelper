using System.Diagnostics;
using System.Text.Json;
using System.Text;

namespace LCU_API;

public static class LcuConnectionDiscovery
{
    public static LcuConnection? ParseLockfile(string content)
    {
        var parts = content.Trim().Split(':');
        return parts.Length == 5 && int.TryParse(parts[1], out var pid) && pid > 0 &&
            int.TryParse(parts[2], out var port) && port is > 0 and <= 65535 && parts[3].Length > 0 && parts[4] == "https"
            ? new LcuConnection(pid, port, parts[3]) : null;
    }

    public static async Task<LcuConnection?> DiscoverAsync(CancellationToken cancellationToken)
    {
        var clients = Process.GetProcessesByName("LeagueClientUx");
        try
        {
            if (clients.Length == 0) return null;
            foreach (var process in clients)
            {
                try
                {
                    var executable = process.MainModule?.FileName;
                    if (executable is null) continue;
                    var path = Path.Combine(Path.GetDirectoryName(executable)!, "lockfile");
                    if (!File.Exists(path)) continue;
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream);
                    var connection = ParseLockfile(await reader.ReadToEndAsync(cancellationToken));
                    // lockfile 可能在客户端退出后残留，只接受当前仍在运行的相关进程。
                    if (connection is not null && IsClientProcess(connection.ProcessId))
                        return new LcuConnection(connection.ProcessId, connection.Port, connection.Token) { ClientWindowProcessId = process.Id };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // 受保护进程或尚未写完的 lockfile 改用 WMI 读取，不将空文件当成成功连接。
                    Debug.WriteLine("LCU lockfile 暂不可读，尝试进程参数：" + ex.GetType().Name);
                }
            }

            // 使用系统自带 WMI，不引入 System.Management 包。命令固定，输出仅保存在内存中。
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell/v1.0/powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            // Windows PowerShell 5.1 默认输出代码页与 .NET UTF-8 读取不一致；
            // 中文安装路径可能产生无效 JSON 转义，两侧必须显式使用同一种编码。
            const string command = "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); @(Get-CimInstance Win32_Process -Filter \"Name = 'LeagueClientUx.exe'\" | Select-Object ProcessId,CommandLine) | ConvertTo-Json -Compress";
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add(command);
            using var helper = Process.Start(start) ?? throw new InvalidOperationException("无法启动客户端连接检查。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                var outputTask = helper.StandardOutput.ReadToEndAsync(timeout.Token);
                var errorTask = helper.StandardError.ReadToEndAsync(timeout.Token);
                await helper.WaitForExitAsync(timeout.Token);
                var output = await outputTask;
                var error = await errorTask;
                if (helper.ExitCode != 0 || !string.IsNullOrWhiteSpace(error))
                    throw new InvalidOperationException("无法读取客户端进程，请检查进程访问权限。");
                if (string.IsNullOrWhiteSpace(output)) return null;
                using var document = JsonDocument.Parse(output);
                var entries = document.RootElement.ValueKind == JsonValueKind.Array
                    ? document.RootElement.EnumerateArray().ToArray() : [document.RootElement];
                foreach (var entry in entries)
                {
                    var commandLine = LcuJson.Text(entry, "CommandLine");
                    var portMatch = System.Text.RegularExpressions.Regex.Match(commandLine, "--app-port=(\\d+)");
                    var tokenMatch = System.Text.RegularExpressions.Regex.Match(commandLine, "--remoting-auth-token=([^\\s\"]+)");
                    if (portMatch.Success && tokenMatch.Success && int.TryParse(portMatch.Groups[1].Value, out var port) && port is > 0 and <= 65535)
                        return new LcuConnection((int)LcuJson.Number(entry, "ProcessId"), port, tokenMatch.Groups[1].Value);
                }
                return null;
            }
            finally
            {
                if (!helper.HasExited) helper.Kill(entireProcessTree: true);
            }
        }
        finally
        {
            foreach (var process in clients) process.Dispose();
        }
    }

    private static bool IsClientProcess(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited && process.ProcessName is "LeagueClient" or "LeagueClientUx";
        }
        catch (ArgumentException) { return false; }
    }
}

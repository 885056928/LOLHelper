#Requires -Version 5.1
# 系统OCR在独立且可取消的进程中串行执行，截图只留内存，不上传或写入磁盘。
$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    Add-Type -AssemblyName System.Drawing
    Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
public static class AugmentCaptureGate {
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    public static void ConfigureDpi(int awareness) { SetThreadDpiAwarenessContext(new IntPtr(awareness == 2 ? -4 : awareness == 1 ? -2 : -1)); }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref Point p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int p);
    public static bool IsCurrent(long expected, int x, int y, int width, int height) {
        var h = new IntPtr(expected);
        if (expected == 0 || GetForegroundWindow() != h) return false;
        int pid; GetWindowThreadProcessId(h, out pid);
        try { using(var p = Process.GetProcessById(pid)) { if(p.ProcessName != "League of Legends") return false; } }
        catch(ArgumentException) { return false; }
        Rect r; var origin = new Point();
        return GetClientRect(h, out r) && ClientToScreen(h, ref origin) && origin.X == x && origin.Y == y && r.Right == width && r.Bottom == height;
    }
}
'@
    [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType=WindowsRuntime] | Out-Null
    [Windows.Globalization.Language, Windows.Globalization, ContentType=WindowsRuntime] | Out-Null
    [Windows.Graphics.Imaging.BitmapDecoder, Windows.Foundation, ContentType=WindowsRuntime] | Out-Null
    [Windows.Graphics.Imaging.SoftwareBitmap, Windows.Foundation, ContentType=WindowsRuntime] | Out-Null
    $language = [Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages | Where-Object { $_.LanguageTag -like 'zh-Hans*' } | Select-Object -First 1
    if (!$language) { throw 'Windows缺少简体中文OCR，请在系统语言选项中安装中文文字识别。' }
    $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($language)
    if (!$engine) { throw 'Windows中文OCR不可用。' }
    $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetParameters().Count -eq 1 -and
        $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
    } | Select-Object -First 1
    function Wait-WinRt($operation, [Type]$resultType) {
        $task = $asTask.MakeGenericMethod($resultType).Invoke($null, @($operation))
        return $task.GetAwaiter().GetResult()
    }
    while ($null -ne ($line = [Console]::ReadLine())) {
        $bitmap = $null; $scaled = $null; $stream = $null; $random = $null; $software = $null
        try {
            $request = $line | ConvertFrom-Json
            if ($request.ImagePath) {
                $bitmap = [Drawing.Bitmap]::new([string]$request.ImagePath)
            } else {
                $width = [int]$request.Width; $height = [int]$request.Height
                # PowerShell与WPF默认DPI意识可能不同；使用请求方的坐标系，避免125%缩放时门禁误拒绝。
                [AugmentCaptureGate]::ConfigureDpi([int]$request.DpiAwareness)
                if ($width -lt 320 -or $height -lt 240 -or $width -gt 8000 -or $height -gt 8000) { throw '游戏截图尺寸不受支持。' }
                # 初始化或请求排队期间可能切出游戏；实际截图前复核句柄、进程、位置和尺寸。
                if (![AugmentCaptureGate]::IsCurrent([long]$request.WindowHandle, [int]$request.X, [int]$request.Y, $width, $height)) {
                    [Console]::WriteLine((@{ Width=$width; Height=$height; Words=@(); Error='' } | ConvertTo-Json -Compress))
                    continue
                }
                $bitmap = [Drawing.Bitmap]::new($width, $height)
                $graphics = [Drawing.Graphics]::FromImage($bitmap)
                try { $graphics.CopyFromScreen([int]$request.X, [int]$request.Y, 0, 0, $bitmap.Size) }
                finally { $graphics.Dispose() }
                # 截图临界时刻发生切屏则整帧丢弃，不识别、不发布、也不保存。
                if (![AugmentCaptureGate]::IsCurrent([long]$request.WindowHandle, [int]$request.X, [int]$request.Y, $width, $height)) {
                    [Console]::WriteLine((@{ Width=$width; Height=$height; Words=@(); Error='' } | ConvertTo-Json -Compress))
                    continue
                }
            }
            $ratio = [Math]::Min(1.0, 1800.0 / [Math]::Max($bitmap.Width, $bitmap.Height))
            $scaled = [Drawing.Bitmap]::new($bitmap, [int]($bitmap.Width * $ratio), [int]($bitmap.Height * $ratio))
            $words = @(); $lineId = 0
            # 全屏稀疏标题容易被OCR忽略，分三个重叠区域识别，重叠避免切断临界处的卡片标题。
            $columns = if ($scaled.Width -gt $scaled.Height * 1.2) { 3 } else { 1 }
            for ($column = 0; $column -lt $columns; $column++) {
                $left = if ($columns -eq 1) { 0 } else { [int]($scaled.Width * $column * 0.3) }
                $cropWidth = if ($columns -eq 1) { $scaled.Width } else { [Math]::Min([int]($scaled.Width * 0.4), $scaled.Width - $left) }
                $crop = $scaled.Clone([Drawing.Rectangle]::new($left, 0, $cropWidth, $scaled.Height), [Drawing.Imaging.PixelFormat]::Format32bppArgb)
                try {
                    $stream = [IO.MemoryStream]::new()
                    $crop.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
                    $stream.Position = 0
                    $random = [System.IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($stream)
                    $decoder = Wait-WinRt ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($random)) ([Windows.Graphics.Imaging.BitmapDecoder])
                    $software = Wait-WinRt ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
                    $result = Wait-WinRt ($engine.RecognizeAsync($software)) ([Windows.Media.Ocr.OcrResult])
                    foreach ($ocrLine in $result.Lines) {
                        foreach ($word in $ocrLine.Words) {
                            $r = $word.BoundingRect
                            $words += @{ Text=$word.Text; X=($r.X + $left); Y=$r.Y; Width=$r.Width; Height=$r.Height; Line=$lineId }
                        }
                        $lineId++
                    }
                } finally {
                    if ($software) { $software.Dispose(); $software = $null }
                    if ($random) { $random.Dispose(); $random = $null }
                    if ($stream) { $stream.Dispose(); $stream = $null }
                    $crop.Dispose()
                }
            }
            [Console]::WriteLine((@{ Width=$scaled.Width; Height=$scaled.Height; Words=@($words); Error='' } | ConvertTo-Json -Depth 5 -Compress))
        } catch {
            [Console]::WriteLine((@{ Error=$_.Exception.Message; Words=@() } | ConvertTo-Json -Depth 3 -Compress))
        } finally {
            if ($software) { $software.Dispose() }
            if ($random) { $random.Dispose() }
            if ($stream) { $stream.Dispose() }
            if ($scaled) { $scaled.Dispose() }
            if ($bitmap) { $bitmap.Dispose() }
        }
    }
} catch {
    [Console]::WriteLine((@{ Error=$_.Exception.Message; Words=@() } | ConvertTo-Json -Depth 3 -Compress))
    exit 1
}

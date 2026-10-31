#Requires -Version 5.1
<#
.SYNOPSIS
编译当前工作目录中的代码，生成免安装 .NET 的 Windows x64 运行目录和压缩包。
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$projectFile = Join-Path $projectRoot 'Main/Main.csproj'

try {
    if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw '未找到 dotnet，请先安装 .NET 10 SDK 后重新运行。'
    }
    [xml]$project = Get-Content -LiteralPath $projectFile -Raw -Encoding UTF8
    $version = [string]($project.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$') {
        throw 'Main/Main.csproj 中的 Version 无效，请设置例如 1.0.0 的版本号。'
    }

    # 每次使用独立目录，避免混入旧版文件，也不覆盖正在运行的版本。
    $packageName = 'LOLHelper-v{0}-win-x64' -f $version
    $runName = '{0}-{1}' -f $packageName, (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
    $outputRoot = Join-Path $projectRoot ('publish/' + $runName)
    $appDirectory = Join-Path $outputRoot $packageName
    New-Item -ItemType Directory -Path $outputRoot | Out-Null
    Write-Host '正在编译并发布当前代码，首次运行可能需要下载 .NET 运行时包……'
    Push-Location -LiteralPath $projectRoot
    try {
        & dotnet publish $projectFile '-p:PublishProfile=Windows-x64' '-o' $appDirectory
        if ($LASTEXITCODE -ne 0) {
            throw ('编译发布失败，dotnet 退出码：' + $LASTEXITCODE)
        }
    }
    finally {
        Pop-Location
    }

    foreach ($name in @('Main.exe', 'Main.dll', 'LCU_API.dll', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'PresentationFramework.dll', 'Assets/Icons')) {
        if (!(Test-Path -LiteralPath (Join-Path $appDirectory $name))) {
            throw ('发布文件不完整，缺少：' + $name)
        }
    }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination (Join-Path $appDirectory 'README.md')

    # 直接验证发布后的 EXE，全程为离线自检，不连接客户端或发送游戏操作。
    $selfTestPath = Join-Path $outputRoot 'self-test.txt'
    $exe = Join-Path $appDirectory 'Main.exe'
    $process = Start-Process -FilePath $exe -ArgumentList @('--self-test', ('"' + $selfTestPath + '"')) -WorkingDirectory $appDirectory -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $selfTestPath)) {
        throw ('发布包自检未通过，请查看：' + $selfTestPath)
    }
    $selfTest = Get-Content -LiteralPath $selfTestPath -Raw -Encoding UTF8
    if (!$selfTest.StartsWith('PASS:')) {
        throw ('发布包自检未通过：' + $selfTest)
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipPath = Join-Path $outputRoot ($packageName + '.zip')
    [IO.Compression.ZipFile]::CreateFromDirectory($appDirectory, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)
    $checksum = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumPath = Join-Path $outputRoot 'SHA256SUMS.txt'
    [IO.File]::WriteAllText($checksumPath, ($checksum + '  ' + $packageName + ".zip`r`n"), [Text.Encoding]::ASCII)

    Write-Host ''
    Write-Host '发布成功。运行目录中的 Main.exe 可直接运行，无需安装 .NET。' -ForegroundColor Green
    Write-Host ('程序：' + $exe)
    Write-Host ('压缩包：' + $zipPath)
    Write-Host ('校验文件：' + $checksumPath)
    Write-Host ('自检报告：' + $selfTestPath)
}
catch {
    Write-Error ('发布失败：' + $_.Exception.Message)
    exit 1
}

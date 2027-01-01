#Requires -Version 5.1
<#
.SYNOPSIS
编译当前工作目录中的代码，生成 Windows x64 自包含单文件程序、完整目录包及校验文件。
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$projectFile = Join-Path $projectRoot 'Main/Main.csproj'

function Test-ReleaseApplication {
    param([string]$Executable, [string]$ReportDirectory)

    # 自检会在工作目录生成截图，须与待分发的程序文件隔离。
    New-Item -ItemType Directory -Path $ReportDirectory | Out-Null
    $result = Join-Path $ReportDirectory 'self-test.txt'
    $process = Start-Process -FilePath $Executable -ArgumentList @('--self-test', 'self-test.txt') -WorkingDirectory $ReportDirectory -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $result)) {
        throw ('发布包自检未通过，请查看：' + $result)
    }
    $selfTest = Get-Content -LiteralPath $result -Raw -Encoding UTF8
    if (!$selfTest.StartsWith('PASS:')) {
        throw ('发布包自检未通过：' + $selfTest)
    }
}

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
    $singleDirectory = Join-Path $outputRoot 'single'
    $singleExe = Join-Path $outputRoot ($packageName + '.exe')
    New-Item -ItemType Directory -Path $outputRoot | Out-Null
    Write-Host '正在编译并发布当前代码，首次运行可能需要下载 .NET 运行时包……'
    Push-Location -LiteralPath $projectRoot
    try {
        $common = @('publish', $projectFile, '-p:PublishProfile=Windows-x64', '-p:DebugType=none', '-p:DebugSymbols=false')
        & dotnet @common '-o' $appDirectory
        if ($LASTEXITCODE -ne 0) {
            throw ('编译发布失败，dotnet 退出码：' + $LASTEXITCODE)
        }

        # 图标库、SQLite 和 OCR 子进程都需要真实文件路径，单文件版在启动时释放完整资源。
        & dotnet @common '-p:PublishSingleFile=true' '-p:IncludeAllContentForSelfExtract=true' '-p:EnableCompressionInSingleFile=true' '-o' $singleDirectory
        if ($LASTEXITCODE -ne 0) {
            throw ('单文件发布失败，dotnet 退出码：' + $LASTEXITCODE)
        }
        Move-Item -LiteralPath (Join-Path $singleDirectory 'Main.exe') -Destination $singleExe
    }
    finally {
        Pop-Location
    }

    foreach ($name in @('Main.exe', 'Main.dll', 'LCU_API.dll', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'PresentationFramework.dll', 'Assets/Icons/manifest.json', 'Overlay/Recognize-Augments.ps1', 'e_sqlite3.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $appDirectory $name))) {
            throw ('发布文件不完整，缺少：' + $name)
        }
    }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination (Join-Path $appDirectory 'README.md')

    $docs = Join-Path $appDirectory 'docs'
    New-Item -ItemType Directory -Path $docs | Out-Null
    foreach ($name in @('guide.md', 'development.md', 'images')) {
        Copy-Item -LiteralPath (Join-Path $projectRoot ('docs/' + $name)) -Destination $docs -Recurse
    }

    $exe = Join-Path $appDirectory 'Main.exe'
    Test-ReleaseApplication -Executable $exe -ReportDirectory (Join-Path $outputRoot 'check-directory')
    Test-ReleaseApplication -Executable $singleExe -ReportDirectory (Join-Path $outputRoot 'check-single')

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipPath = Join-Path $outputRoot ($packageName + '.zip')
    [IO.Compression.ZipFile]::CreateFromDirectory($appDirectory, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)
    $checksums = foreach ($file in @($singleExe, $zipPath)) {
        $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        $hash + '  ' + [IO.Path]::GetFileName($file)
    }
    $checksumPath = Join-Path $outputRoot 'SHA256SUMS.txt'
    [IO.File]::WriteAllLines($checksumPath, [string[]]$checksums, [Text.Encoding]::ASCII)

    Write-Host ''
    Write-Host '发布成功。两种版本均可直接运行，无需安装 .NET。' -ForegroundColor Green
    Write-Host ('单文件程序：' + $singleExe)
    Write-Host ('目录版程序：' + $exe)
    Write-Host ('压缩包：' + $zipPath)
    Write-Host ('校验文件：' + $checksumPath)
    Write-Host ('自检报告位于 ' + $outputRoot + ' 下的 check-directory 和 check-single 目录。')
}
catch {
    Write-Error ('发布失败：' + $_.Exception.Message)
    exit 1
}

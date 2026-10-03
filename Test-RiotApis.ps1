#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'reports'),
    [string]$RiotId = $env:RIOT_ID,
    [string]$Platform = $env:RIOT_PLATFORM,
    [switch]$LoadFunctionsOnly
)

$ErrorActionPreference = 'Stop'

function ConvertFrom-LcuCommandLine {
    param([string]$CommandLine)
    $portMatch = [regex]::Match($CommandLine, '(?:^|\s)"?--app-port=(\d+)(?=["\s]|$)')
    $tokenMatch = [regex]::Match($CommandLine, '(?:^|\s)"?--remoting-auth-token=([^"\s]+)')
    $port = 0
    if (-not $portMatch.Success -or -not $tokenMatch.Success -or
        -not [int]::TryParse($portMatch.Groups[1].Value, [ref]$port) -or
        $port -lt 1 -or $port -gt 65535) { return $null }
    [pscustomobject]@{ Port = $port; Token = $tokenMatch.Groups[1].Value }
}

function ConvertTo-ApiObservation {
    param(
        [string]$Group, [string]$Name, [string]$Endpoint,
        [int]$StatusCode, [string]$Content, [switch]$StateDependent
    )
    $outcome = 'Failed'
    $note = 'HTTP 请求未成功。'
    $summary = $null
    if ($StateDependent -and $StatusCode -in @(400, 404, 409, 503)) {
        $outcome = 'Unavailable'
        $note = '本次状态下不可用；仅凭此响应无法判断是否缺少接口。'
    } elseif ($StatusCode -ge 200 -and $StatusCode -lt 300) {
        try {
            $data = ConvertFrom-Json -InputObject $Content -AsHashtable -NoEnumerate -ErrorAction Stop
            if ($null -eq $data) {
                $note = '响应为 null，未验证到有效数据。'
            } elseif ($data -is [System.Collections.IDictionary] -and $data.Contains('errorCode')) {
                $note = 'HTTP 成功，但响应包含业务错误。'
            } else {
                $outcome = 'Passed'
                $note = 'HTTP 成功且返回有效 JSON；未验证写入操作或所有业务字段。'
                # 报告仅保留结构摘要，避免保存名称、PUUID、令牌和原始错误信息。
                if ($data -is [System.Collections.IDictionary]) {
                    $summary = [ordered]@{ Type = 'Object'; Fields = @($data.Keys | Select-Object -First 12) }
                    if ($Name -eq '接口目录' -and $data.Contains('functions')) {
                        $summary.FunctionCount = $data.functions.Count
                    }
                } elseif ($data -is [array]) {
                    $summary = [ordered]@{ Type = 'Array'; Count = $data.Count }
                } else {
                    $summary = [ordered]@{ Type = $data.GetType().Name }
                    if ($Name -eq '游戏流程' -and $data -in @('None', 'Lobby', 'Matchmaking', 'ReadyCheck', 'ChampSelect', 'GameStart', 'InProgress', 'WaitingForStats', 'PreEndOfGame', 'EndOfGame', 'Reconnect')) {
                        $summary.Phase = $data
                    }
                }
            }
        } catch {
            $note = '响应不是有效 JSON。'
        }
    }
    [pscustomobject][ordered]@{
        Group = $Group; Name = $Name; Endpoint = $Endpoint
        Outcome = $outcome; HttpStatus = $StatusCode; Summary = $summary; Note = $note
    }
}

function Invoke-RiotRead {
    param(
        [string]$Group, [string]$Name, [uri]$Uri,
        [hashtable]$Headers = @{}, [string]$ReportEndpoint,
        [switch]$LocalClient, [switch]$StateDependent
    )
    if (-not $ReportEndpoint) { $ReportEndpoint = $Uri.AbsolutePath }
    $requestOptions = @{
        Uri = $Uri; Method = 'Get'; Headers = $Headers; TimeoutSec = 8
        MaximumRedirection = 0; SkipHttpErrorCheck = $true; ErrorAction = 'Stop'
    }
    if ($LocalClient) {
        if ($Uri.Scheme -ne 'https' -or $Uri.Host -ne '127.0.0.1') {
            throw '本地证书例外只允许 HTTPS 回环地址。'
        }
        # 客户端使用自签名证书；例外只作用于本次本地请求，外网仍正常验证证书。
        $requestOptions.SkipCertificateCheck = $true
        $requestOptions.NoProxy = $true
    }
    $data = $null
    try {
        $response = Invoke-WebRequest @requestOptions
        # LCU 的 Content-Type 不一定声明 JSON，因此显式解析，不能依赖自动转换。
        $observation = ConvertTo-ApiObservation -Group $Group -Name $Name -Endpoint $ReportEndpoint -StatusCode ([int]$response.StatusCode) -Content $response.Content -StateDependent:$StateDependent
        if ($observation.Outcome -eq 'Passed') {
            $data = ConvertFrom-Json -InputObject $response.Content -AsHashtable -NoEnumerate
        }
    } catch {
        $exception = $_.Exception
        $connectionRefused = $false
        while ($null -ne $exception) {
            if ($exception -is [System.Net.Sockets.SocketException] -and $exception.SocketErrorCode -eq [System.Net.Sockets.SocketError]::ConnectionRefused) {
                $connectionRefused = $true
            }
            $exception = $exception.InnerException
        }
        $outcome = if ($StateDependent -and $connectionRefused) { 'Unavailable' } else { 'Failed' }
        $note = if ($connectionRefused) { '连接被拒绝，本地端口未提供服务。' } else { '网络、TLS 或超时错误：' + $_.Exception.GetType().Name }
        $observation = [pscustomobject][ordered]@{
            Group = $Group; Name = $Name; Endpoint = $ReportEndpoint
            Outcome = $outcome; HttpStatus = $null; Summary = $null; Note = $note
        }
    }
    Write-Host ('[{0}] {1}/{2} HTTP={3} {4}' -f $observation.Outcome, $Group, $Name, $observation.HttpStatus, $observation.Note)
    [pscustomobject]@{ Observation = $observation; Data = $data }
}

function Invoke-RiotCloudChecks {
    param([string]$ApiKey, [string]$RiotId, [string]$Platform)
    $platformRegions = @{
        br1 = 'americas'; la1 = 'americas'; la2 = 'americas'; na1 = 'americas'
        eun1 = 'europe'; euw1 = 'europe'; tr1 = 'europe'; ru = 'europe'
        jp1 = 'asia'; kr = 'asia'
        oc1 = 'sea'; sg2 = 'sea'; tw2 = 'sea'; vn2 = 'sea'
    }
    $platformKey = if ($Platform) { $Platform.ToLowerInvariant() } else { '' }
    $riotIdMatch = [regex]::Match($RiotId, '^(.+)#([^#]+)$')
    if ([string]::IsNullOrWhiteSpace($ApiKey) -or -not $riotIdMatch.Success -or -not $platformRegions.ContainsKey($platformKey)) {
        Write-Host '[Skipped] RiotCloud：缺少密钥、账号或受支持的平台。'
        return [pscustomobject]@{
            Group = 'RiotCloud'; Name = '云端接口'; Endpoint = 'api.riotgames.com'
            Outcome = 'Skipped'; HttpStatus = $null; Summary = $null
            Note = '需要 RIOT_API_KEY、RiotId（名字#标签）和官方支持的 Platform；国服不在公开路由表中，PH2/TH2 已合并至 SG2。'
        }
    }
    $gameName = [uri]::EscapeDataString($riotIdMatch.Groups[1].Value)
    $tagLine = [uri]::EscapeDataString($riotIdMatch.Groups[2].Value)
    $matchRegion = $platformRegions[$platformKey]
    # ACCOUNT-V1 的账号在任意账号集群均可查询，但它没有 SEA 路由；不能共用战绩路由。
    $accountRegion = if ($matchRegion -eq 'sea') { 'asia' } else { $matchRegion }
    $cloudHeaders = @{ 'X-Riot-Token' = $ApiKey }
    try {
        $read = Invoke-RiotRead -Group RiotCloud -Name 'Riot ID 查询' -Uri ("https://$accountRegion.api.riotgames.com/riot/account/v1/accounts/by-riot-id/$gameName/$tagLine") -Headers $cloudHeaders -ReportEndpoint '/riot/account/v1/accounts/by-riot-id/{gameName}/{tagLine}'
        $read.Observation
        if ($read.Observation.Outcome -ne 'Passed' -or $read.Data -isnot [System.Collections.IDictionary] -or -not $read.Data.puuid) {
            return [pscustomobject]@{
                Group = 'RiotCloud'; Name = '依赖账号的检查'; Endpoint = 'api.riotgames.com'
                Outcome = 'Skipped'; HttpStatus = $null; Summary = $null
                Note = '账号查询未获得 PUUID，无法继续玩家、段位、熟练度、战绩和当前对局检查。'
            }
        }
        $puuid = [uri]::EscapeDataString($read.Data.puuid)
        $rateLimited = $false
        foreach ($endpoint in @(
            @{ Name = '玩家资料'; HostName = $platformKey; Path = '/lol/summoner/v4/summoners/by-puuid/{puuid}' },
            @{ Name = '段位'; HostName = $platformKey; Path = '/lol/league/v4/entries/by-puuid/{puuid}' },
            @{ Name = '英雄熟练度'; HostName = $platformKey; Path = '/lol/champion-mastery/v4/champion-masteries/by-puuid/{puuid}/top?count=1' },
            @{ Name = '战绩列表'; HostName = $matchRegion; Path = '/lol/match/v5/matches/by-puuid/{puuid}/ids?count=1' },
            @{ Name = '当前对局'; HostName = $platformKey; Path = '/lol/spectator/v5/active-games/by-summoner/{puuid}' }
        )) {
            if ($rateLimited) {
                [pscustomobject]@{
                    Group = 'RiotCloud'; Name = $endpoint.Name; Endpoint = $endpoint.Path
                    Outcome = 'Skipped'; HttpStatus = $null; Summary = $null
                    Note = '前序接口返回 429，停止本轮云端请求；本工具不等待或自动重试。'
                }
                continue
            }
            $read = Invoke-RiotRead -Group RiotCloud -Name $endpoint.Name -Uri ('https://' + $endpoint.HostName + '.api.riotgames.com' + $endpoint.Path.Replace('{puuid}', $puuid)) -Headers $cloudHeaders -ReportEndpoint $endpoint.Path -StateDependent:($endpoint.Name -eq '当前对局')
            $read.Observation
            # 限流可能来自应用总配额，不能继续用其他端点绕过；停止而非猜测等待时长。
            $rateLimited = $read.Observation.HttpStatus -eq 429
        }
    } finally {
        $cloudHeaders.Clear()
    }
}

if ($LoadFunctionsOnly) { return }

$results = [System.Collections.Generic.List[object]]::new()
$connection = $null
$clientPort = $null
$discoveryNote = $null
try {
    $clientProcesses = @(Get-CimInstance Win32_Process -Filter "Name = 'LeagueClientUx.exe' OR Name = 'LeagueClient.exe'")
    foreach ($clientProcess in ($clientProcesses | Sort-Object @{Expression = { if ($_.Name -eq 'LeagueClientUx.exe') { 0 } else { 1 } }})) {
        $connection = ConvertFrom-LcuCommandLine $clientProcess.CommandLine
        if ($null -ne $connection) { break }
    }
    if ($null -ne $connection) {
        $clientPort = $connection.Port
        $auth = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('riot:' + $connection.Token))
        $headers = @{ Authorization = 'Basic ' + $auth }
        $lcuEndpoints = @(
            @{ Name = '接口目录'; Path = '/help' },
            @{ Name = '当前玩家'; Path = '/lol-summoner/v1/current-summoner' },
            @{ Name = '游戏流程'; Path = '/lol-gameflow/v1/gameflow-phase' },
            @{ Name = '排位数据'; Path = '/lol-ranked/v1/current-ranked-stats' },
            @{ Name = '已拥有英雄'; Path = '/lol-champions/v1/owned-champions-minimal' },
            @{ Name = '符文页'; Path = '/lol-perks/v1/pages' },
            @{ Name = '近期战绩'; Path = '/lol-match-history/v1/products/lol/current-summoner/matches?begIndex=0&endIndex=1' },
            @{ Name = 'OpenAPI 文档'; Path = '/swagger/v3/openapi.json' }
        )
        foreach ($endpoint in $lcuEndpoints) {
            $read = Invoke-RiotRead -Group LCU -Name $endpoint.Name -Uri ('https://127.0.0.1:' + $clientPort + $endpoint.Path) -Headers $headers -LocalClient
            $results.Add($read.Observation)
        }
        $headers.Clear()
        $connection = $null
        $auth = $null
    } else {
        $discoveryNote = '未发现包含连接端口和认证参数的客户端进程；确认客户端已启动并具有读取进程的权限。'
    }
} catch {
    $discoveryNote = '读取客户端进程失败：' + $_.Exception.GetType().Name
}
if ($discoveryNote) {
    $results.Add([pscustomobject]@{ Group = 'LCU'; Name = '连接发现'; Endpoint = 'local-process'; Outcome = 'Skipped'; HttpStatus = $null; Summary = $null; Note = $discoveryNote })
    Write-Host ('[Skipped] LCU ' + $discoveryNote)
}

# 对局服务与登录客户端是不同进程；仅打开客户端时 2999 端口可能尚未监听。
foreach ($endpoint in @(
    @{ Group = 'LiveClient'; Name = '全部对局数据'; Path = '/liveclientdata/allgamedata' },
    @{ Group = 'LiveClient'; Name = '当前对局玩家'; Path = '/liveclientdata/activeplayer' },
    @{ Group = 'LiveClient'; Name = '对局玩家列表'; Path = '/liveclientdata/playerlist' },
    @{ Group = 'LiveClient'; Name = '对局事件'; Path = '/liveclientdata/eventdata' },
    @{ Group = 'LiveClient'; Name = '对局状态'; Path = '/liveclientdata/gamestats' },
    @{ Group = 'GameClient'; Name = 'OpenAPI 文档'; Path = '/swagger/v3/openapi.json' },
    @{ Group = 'Replay'; Name = '回放进程'; Path = '/replay/game' },
    @{ Group = 'Replay'; Name = '回放播放状态'; Path = '/replay/playback' }
)) {
    $read = Invoke-RiotRead -Group $endpoint.Group -Name $endpoint.Name -Uri ('https://127.0.0.1:2999' + $endpoint.Path) -LocalClient -StateDependent
    $results.Add($read.Observation)
}

$read = Invoke-RiotRead -Group DataDragon -Name '版本列表' -Uri 'https://ddragon.leagueoflegends.com/api/versions.json'
$results.Add($read.Observation)
if ($read.Observation.Outcome -eq 'Passed' -and $read.Data -is [array] -and $read.Data.Count -gt 0 -and $read.Data[0] -match '^\d+\.\d+\.\d+$') {
    $version = $read.Data[0]
    foreach ($file in @('champion.json', 'item.json', 'runesReforged.json', 'summoner.json')) {
        $read = Invoke-RiotRead -Group DataDragon -Name $file -Uri ('https://ddragon.leagueoflegends.com/cdn/' + $version + '/data/zh_CN/' + $file)
        $results.Add($read.Observation)
    }
}

# 国服本地 PUUID 不自动用于国际服云端 API；只有显式指定账号和平台才验证云端。
foreach ($observation in @(Invoke-RiotCloudChecks -ApiKey $env:RIOT_API_KEY -RiotId $RiotId -Platform $Platform)) {
    $results.Add($observation)
}

$timestamp = [DateTimeOffset]::UtcNow.ToOffset([TimeSpan]::FromHours(8))
$report = [ordered]@{
    CheckedAt = $timestamp.ToString('o'); ClientPort = $clientPort
    ReadOnly = $true; Results = $results.ToArray()
}
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$reportName = 'riot-api-check-' + $timestamp.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 6)
$jsonPath = Join-Path $OutputDirectory ($reportName + '.json')
$markdownPath = Join-Path $OutputDirectory ($reportName + '.md')
$report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $jsonPath -Encoding utf8
$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add('# 英雄联盟接口验证结果')
$lines.Add('')
$lines.Add('检查时间：' + $report.CheckedAt)
$lines.Add('')
$lines.Add('仅执行 GET。Passed 表示本次 HTTP 和 JSON 验证成功；Unavailable 表示本次不可用；Skipped 表示缺少前提；Failed 表示请求或内容验证失败。未验证写入操作及全部业务语义。报告不包含原始玩家数据和认证令牌。')
$lines.Add('')
$lines.Add('| 类别 | 检查项 | 结果 | HTTP | 摘要/说明 |')
$lines.Add('| --- | --- | --- | --- | --- |')
foreach ($result in $results) {
    $summaryText = if ($result.Summary) { $result.Summary | ConvertTo-Json -Compress -Depth 4 } else { $result.Note }
    $summaryText = $summaryText.Replace('|', '\|').Replace("`n", ' ').Replace("`r", ' ')
    $lines.Add('| ' + $result.Group + ' | ' + $result.Name + ' | ' + $result.Outcome + ' | ' + $result.HttpStatus + ' | ' + $summaryText + ' |')
}
$lines | Set-Content -LiteralPath $markdownPath -Encoding utf8
Write-Host ('JSON 报告：' + [IO.Path]::GetFullPath($jsonPath))
Write-Host ('可读报告：' + [IO.Path]::GetFullPath($markdownPath))

#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$toolPath = Join-Path $PSScriptRoot 'Test-RiotApis.ps1'

function Assert-Equal($Actual, $Expected, [string]$Message) {
    if ($Actual -cne $Expected) { throw "$Message：预期 $Expected，实际 $Actual" }
}

if (-not (Test-Path -LiteralPath $toolPath)) { throw '尚未实现接口验证程序。' }
. $toolPath -LoadFunctionsOnly

# 防止带引号的启动参数解析失败，或把无效端口当成可用连接。
$connection = ConvertFrom-LcuCommandLine 'client.exe "--app-port=54321" "--remoting-auth-token=test-secret"'
Assert-Equal $connection.Port 54321 '带引号的端口'
Assert-Equal $connection.Token 'test-secret' '带引号的令牌'
Assert-Equal ($null -eq (ConvertFrom-LcuCommandLine 'client.exe --app-port=70000 --remoting-auth-token=x')) $true '拒绝无效端口'
Assert-Equal ($null -eq (ConvertFrom-LcuCommandLine 'client.exe --app-port=1234')) $true '缺少认证信息'
Assert-Equal ($null -eq (ConvertFrom-LcuCommandLine 'client.exe --app-port=9999999999999999999 --remoting-auth-token=x')) $true '端口整数溢出'

# 真实接口可能返回 200 但内容不是 JSON，或返回 JSON 错误；不能误报为成功。
$result = ConvertTo-ApiObservation -Group LCU -Name 玩家 -Endpoint /example -StatusCode 200 -Content '{"displayName":"private-player","puuid":"private-puuid","summonerId":123}'
Assert-Equal $result.Outcome 'Passed' 'JSON 成功响应'
$report = $result | ConvertTo-Json -Depth 8
Assert-Equal ($report.Contains('private-player')) $false '玩家名称不写入报告'
Assert-Equal ($report.Contains('private-puuid')) $false '账号标识不写入报告'
$result = ConvertTo-ApiObservation -Group LCU -Name 玩家 -Endpoint /example -StatusCode 200 -Content '<html>unexpected</html>'
Assert-Equal $result.Outcome 'Failed' '无效 JSON 不算验证成功'
$result = ConvertTo-ApiObservation -Group LCU -Name 玩家 -Endpoint /example -StatusCode 200 -Content '{"errorCode":"ERROR","message":"private-message"}'
Assert-Equal $result.Outcome 'Failed' '业务错误不算验证成功'
$result = ConvertTo-ApiObservation -Group LCU -Name 玩家 -Endpoint /example -StatusCode 401 -Content '{"message":"private-message"}'
Assert-Equal $result.Outcome 'Failed' '认证错误'
Assert-Equal (($result | ConvertTo-Json).Contains('private-message')) $false '错误原文不写入报告'
$result = ConvertTo-ApiObservation -Group LiveClient -Name 对局 -Endpoint /example -StatusCode 404 -Content '{}' -StateDependent
Assert-Equal $result.Outcome 'Unavailable' '依赖游戏状态的接口'
$result = ConvertTo-ApiObservation -Group LCU -Name 接口 -Endpoint /example -StatusCode 404 -Content '{}'
Assert-Equal $result.Outcome 'Failed' '普通接口缺失'
$result = ConvertTo-ApiObservation -Group LCU -Name 玩家 -Endpoint /example -StatusCode 200 -Content 'null'
Assert-Equal $result.Outcome 'Failed' '空数据不算验证成功'

# 防止本地自签名证书例外意外扩展到互联网请求；校验必须先于请求。
$rejected = $false
try {
    $null = Invoke-RiotRead -Group LCU -Name 安全边界 -Uri 'https://example.com/test' -LocalClient
} catch {
    $rejected = $_.Exception.Message -eq '本地证书例外只允许 HTTPS 回环地址。'
}
Assert-Equal $rejected $true '外网请求不能使用本地证书例外'

# 云端请求慢且需要外部凭据，因此只替换传输边界，校验真实编排产生的地址和限流行为。
$originalReadFunction = ${function:Invoke-RiotRead}
$script:cloudRequests = [System.Collections.Generic.List[string]]::new()
$script:cloudStatus = 200
try {
    function Invoke-RiotRead {
        param($Group, $Name, $Uri, $Headers, $ReportEndpoint, [switch]$StateDependent)
        $script:cloudRequests.Add([string]$Uri)
        $status = if ($Name -eq '玩家资料') { $script:cloudStatus } else { 200 }
        [pscustomobject]@{
            Observation = [pscustomobject]@{ Group = $Group; Name = $Name; Endpoint = $ReportEndpoint; HttpStatus = $status; Outcome = if ($status -eq 200) { 'Passed' } else { 'Failed' } }
            Data = if ($Name -eq 'Riot ID 查询') { @{ puuid = 'test-puuid' } } else { @{} }
        }
    }
    $null = Invoke-RiotCloudChecks -ApiKey 'test-key' -RiotId 'Test Name#TAG' -Platform 'SG2'
    Assert-Equal $script:cloudRequests[0] 'https://asia.api.riotgames.com/riot/account/v1/accounts/by-riot-id/Test%20Name/TAG' '东南亚账号接口使用受支持的账号路由'
    Assert-Equal $script:cloudRequests[4] 'https://sea.api.riotgames.com/lol/match/v5/matches/by-puuid/test-puuid/ids?count=1' '东南亚战绩使用独立路由'
    $script:cloudRequests.Clear()
    $script:cloudStatus = 429
    $cloudResults = @(Invoke-RiotCloudChecks -ApiKey 'test-key' -RiotId 'Test#TAG' -Platform 'kr')
    Assert-Equal $script:cloudRequests.Count 2 '限流后不继续请求云端接口'
    Assert-Equal @($cloudResults | Where-Object Outcome -eq 'Skipped').Count 4 '限流后记录剩余检查'
} finally {
    ${function:Invoke-RiotRead} = $originalReadFunction
}
Write-Host '通过：连接参数边界、响应分类、报告脱敏。'

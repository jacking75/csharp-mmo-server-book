<#
.SYNOPSIS
    봇 부하를 걸고 서버 CPU 와 클라이언트 CPU 를 나란히 기록한다.

.DESCRIPTION
    이 측정의 가장 큰 약점은 부하 생성기가 서버와 <b>같은 머신</b>에 있다는 것이다.
    봇 1,000명이면 클라이언트가 초당 수만 건을 주고받으므로, 나온 숫자가 서버의 한계인지
    측정 도구의 한계인지 구분할 수 없게 된다.

    그래서 두 쪽의 CPU 를 함께 남긴다. 클라이언트가 먼저 포화하면 <b>그 사실 자체가 결과</b>이고,
    그때는 부하 생성기를 다른 머신으로 옮겨야 한다는 뜻이다.

    CPU 는 프로세스의 누적 CPU 시간 차이로 잰다 — 성능 카운터와 달리 표본을 놓치지 않고,
    "이 구간에서 이 프로세스가 CPU 를 몇 초 썼는가"를 정확히 준다.

    먼저 tools/local/Start-Servers.ps1 이 돌아 있어야 한다. 채널을 나눠 쓰려면
    -Map1Channels 5 -FieldMaxCharacters 250 으로 띄운다.
#>
param(
    [int]$Bots = 1000,
    [int]$DurationSeconds = 1200,
    [int]$RampSeconds = 300,
    [int]$Channels = 5,
    [float]$Spread = 900,
    [string]$Output = ""
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$pidFile = Join-Path $repositoryRoot ".local-data\server-pids.json"
if (-not (Test-Path -LiteralPath $pidFile)) { throw "Local servers are not running. Run tools/local/Start-Servers.ps1 first." }
if ([string]::IsNullOrWhiteSpace($Output)) { $Output = Join-Path $repositoryRoot "artifacts\load-$Bots-bots.json" }
New-Item -ItemType Directory -Force -Path (Split-Path $Output) | Out-Null

$thumbprintFile = Join-Path $repositoryRoot ".local-data\certs\client-link.thumbprint"
$thumbprint = if (Test-Path -LiteralPath $thumbprintFile) { (Get-Content -LiteralPath $thumbprintFile -Raw).Trim() } else { "" }
$loginThumbprintFile = Join-Path $repositoryRoot ".local-data\certs\login.thumbprint"
$loginThumbprint = if (Test-Path -LiteralPath $loginThumbprintFile) { (Get-Content -LiteralPath $loginThumbprintFile -Raw).Trim() } else { "" }

# PowerShell 5.1 의 ConvertFrom-Json 은 JSON 배열을 <하나의 객체>로 파이프에 흘린다.
# 그래서 @(...) 로 감싸면 "배열 하나를 담은 배열"이 되고, 그 안을 돌면 원소가 아니라 배열 전체가 나온다.
# 그냥 대입하면 PowerShell 이 알아서 펼쳐 준다.
$records = Get-Content -LiteralPath $pidFile -Raw | ConvertFrom-Json
function Get-ServerCpuSeconds {
    $total = 0.0
    foreach ($record in $records) {
        $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
        if ($null -ne $process) { $total += $process.TotalProcessorTime.TotalSeconds }
    }
    return $total
}

$cores = [Environment]::ProcessorCount
$serverCpuBefore = Get-ServerCpuSeconds
$startedAt = Get-Date

$loadClient = Join-Path $repositoryRoot "tests\LoadClient\bin\Debug\LoadClient.dll"
if (-not (Test-Path -LiteralPath $loadClient)) { throw "LoadClient build output is missing: $loadClient" }
$arguments = @(
    $loadClient,
    "--bots", $Bots, "--duration", $DurationSeconds, "--ramp", $RampSeconds,
    "--channels", $Channels, "--spread", $Spread, "--output", $Output)
if (-not [string]::IsNullOrWhiteSpace($thumbprint)) { $arguments += @("--gateway-thumbprint", $thumbprint) }
if (-not [string]::IsNullOrWhiteSpace($loginThumbprint)) { $arguments += @("--login-thumbprint", $loginThumbprint) }

Write-Host "Load run: $Bots bots, ramp ${RampSeconds}s, measured ${DurationSeconds}s, $Channels channels, $cores cores."
$stdout = Join-Path $repositoryRoot "artifacts\load-client.stdout.log"
$stderr = Join-Path $repositoryRoot "artifacts\load-client.stderr.log"
$client = Start-Process -FilePath (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source -ArgumentList $arguments `
    -WorkingDirectory $repositoryRoot -WindowStyle Hidden -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
$null = $client.Handle

$client.WaitForExit()
$client.WaitForExit()
$elapsed = ((Get-Date) - $startedAt).TotalSeconds
$clientCpu = $client.TotalProcessorTime.TotalSeconds
$serverCpu = (Get-ServerCpuSeconds) - $serverCpuBefore

Get-Content -LiteralPath $stdout
if ($client.ExitCode -ne 0) {
    Get-Content -LiteralPath $stderr
    throw "The load client failed (exit code $($client.ExitCode))."
}

$serverPercent = [math]::Round($serverCpu / $elapsed / $cores * 100, 1)
$clientPercent = [math]::Round($clientCpu / $elapsed / $cores * 100, 1)
Write-Host ""
Write-Host "Elapsed          : $([math]::Round($elapsed, 1))s on $cores cores"
Write-Host "Server CPU       : $([math]::Round($serverCpu, 1))s  ($serverPercent% of the machine)"
Write-Host "Client CPU       : $([math]::Round($clientCpu, 1))s  ($clientPercent% of the machine)"
if ($clientPercent -ge $serverPercent) {
    Write-Host "부하 생성기가 서버만큼(또는 그보다 더) CPU 를 썼다. 이 숫자는 서버의 한계가 아니라 측정 도구의 한계에 가깝다."
}

# 측정 조건을 결과 파일에도 남긴다. 숫자만 있고 조건이 없으면 나중에 비교할 수 없다.
$summary = Get-Content -LiteralPath $Output -Raw | ConvertFrom-Json
$summary | Add-Member -NotePropertyName cpu -NotePropertyValue ([pscustomobject]@{
    cores = $cores
    elapsedSeconds = [math]::Round($elapsed, 1)
    serverCpuSeconds = [math]::Round($serverCpu, 1)
    clientCpuSeconds = [math]::Round($clientCpu, 1)
    serverPercentOfMachine = $serverPercent
    clientPercentOfMachine = $clientPercent
}) -Force
$summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $Output -Encoding utf8
Write-Host "Saved: $Output"

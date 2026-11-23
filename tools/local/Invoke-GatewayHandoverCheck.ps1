<#
.SYNOPSIS
    Gateway 를 무중단으로 교체할 수 있는지 확인한다.

.DESCRIPTION
    검사 프로세스가 Gateway A(25215)로 들어가 자리를 잡고 준비 파일을 남기면, 이 스크립트가
    Gateway A 를 <b>정상 종료</b>시킨다. 검사 프로세스는 그때 오는 "입장을 넘겼다" 통지를 받고
    Gateway B(25216)로 재개 토큰만 들고 붙는다. 로그인도, 새 티켓도, 재입장도 없어야 성공이다.

    끝나면 Gateway A 를 다시 띄워 원래 상태로 되돌린다.

    먼저 tools/local/Start-Servers.ps1 이 돌아 있어야 한다.
#>
$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$logDirectory = Join-Path $repositoryRoot ".local-data\server-logs"
$pidFile = Join-Path $repositoryRoot ".local-data\server-pids.json"
$dotnetPath = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source

if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
    throw "Set MMORPG_INTERNAL_KEY to the value Start-Servers.ps1 used."
}
if (-not (Test-Path -LiteralPath $pidFile)) {
    throw "Local servers are not running. Run tools/local/Start-Servers.ps1 first."
}

$redisEndpoint = if ([string]::IsNullOrWhiteSpace($env:MMORPG_REDIS)) { "127.0.0.1:6379" } else { $env:MMORPG_REDIS }
$keyEnvironment = & (Join-Path $PSScriptRoot "Get-InternalKeyEnvironment.ps1") -BaseKey $env:MMORPG_INTERNAL_KEY
$opsKey = $keyEnvironment["Gateway__InternalKeys__ops"]
$thumbprintFile = Join-Path $repositoryRoot ".local-data\certs\client-link.thumbprint"
$thumbprint = if (Test-Path -LiteralPath $thumbprintFile) { (Get-Content -LiteralPath $thumbprintFile -Raw).Trim() } else { "" }
$readyFile = Join-Path $repositoryRoot ".local-data\handover-ready.json"
Remove-Item -LiteralPath $readyFile -ErrorAction SilentlyContinue

$check = Start-Process -FilePath $dotnetPath -WorkingDirectory $repositoryRoot -WindowStyle Hidden -PassThru `
    -ArgumentList @(
        (Join-Path $repositoryRoot "tests\EndToEndChecks\bin\Debug\EndToEndChecks.dll"),
        "--handover-ready-file", $readyFile,
        "--gateway-thumbprint", $thumbprint) `
    -RedirectStandardOutput (Join-Path $logDirectory "handover-check.stdout.log") `
    -RedirectStandardError (Join-Path $logDirectory "handover-check.stderr.log")
# PowerShell 5.1 은 핸들을 한 번 만져 두지 않으면 종료 코드를 잃어버린다. 이 한 줄이 그것을 붙잡는다.
$null = $check.Handle

try {
    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Test-Path -LiteralPath $readyFile)) {
        if ($check.HasExited) { throw "The handover check exited before it was ready. See $logDirectory\handover-check.stderr.log" }
        if ((Get-Date) -gt $deadline) { throw "The handover check did not become ready." }
        Start-Sleep -Milliseconds 200
    }
    Write-Host "Handover check is in the field on gateway-world-1."

    # Gateway A 를 정상 종료시킨다. 여기서 입장이 Redis 로 넘어간다.
    Invoke-WebRequest -Uri "http://127.0.0.1:26215/internal/shutdown" -Method Post `
        -Headers @{ "X-Internal-Key" = $opsKey; "X-Internal-Caller" = "ops" } -UseBasicParsing -TimeoutSec 5 | Out-Null
    Write-Host "gateway-world-1 shutdown requested."

    if (-not $check.WaitForExit(90000)) { throw "The handover check did not finish in time." }
    # 시한을 준 WaitForExit 만으로는 ExitCode 가 채워지지 않는다(.NET 의 알려진 동작).
    # 인자 없는 호출을 한 번 더 해야 종료 정보를 읽을 수 있다.
    $check.WaitForExit()
    Get-Content -LiteralPath (Join-Path $logDirectory "handover-check.stdout.log")
    if ($check.ExitCode -ne 0) {
        Get-Content -LiteralPath (Join-Path $logDirectory "handover-check.stderr.log")
        throw "Gateway handover check failed (exit code $($check.ExitCode))."
    }
}
finally {
    if (-not $check.HasExited) { Stop-Process -Id $check.Id -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $readyFile -ErrorAction SilentlyContinue

    # 내린 Gateway 를 다시 띄워 원래 배치로 되돌린다. PID 기록도 새 프로세스로 갈아 끼운다.
    # 다시 띄우는 Gateway 도 같은 설정을 받아야 한다. 기동 스크립트가 쓰는 값을 그대로 다시 만든다.
    $restartEnvironment = @{
        "Gateway__Redis" = $redisEndpoint
        "DbConfig__Redis" = $redisEndpoint
        "RelationalDatabase__DataDirectory" = (Join-Path $repositoryRoot ".local-data\sqlite")
        "InternalTls__CertificatePath" = (Join-Path $repositoryRoot ".local-data\certs\internal-dev.pfx")
        "InternalTls__CertificatePassword" = "mmorpg-dev"
        "InternalTls__Thumbprint" = (New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 ((Join-Path $repositoryRoot ".local-data\certs\internal-dev.pfx"), "mmorpg-dev")).Thumbprint
        "ClientLink__CertificatePath" = (Join-Path $repositoryRoot ".local-data\certs\client-link-dev.pfx")
        "ClientLink__CertificatePassword" = "mmorpg-dev"
    }
    foreach ($name in $keyEnvironment.Keys) { $restartEnvironment[$name] = $keyEnvironment[$name] }
    foreach ($name in $restartEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $restartEnvironment[$name], "Process") }

    $restarted = Start-Process -FilePath $dotnetPath -WindowStyle Hidden -PassThru `
        -ArgumentList @((Join-Path $repositoryRoot "GatewayServer\bin\Debug\GatewayServer.dll")) `
        -WorkingDirectory (Join-Path $repositoryRoot "GatewayServer") `
        -RedirectStandardOutput (Join-Path $logDirectory "gateway-world-1.restart.stdout.log") `
        -RedirectStandardError (Join-Path $logDirectory "gateway-world-1.restart.stderr.log")
    # PowerShell 5.1 의 ConvertFrom-Json 은 JSON 배열을 <b>하나의 객체로</b> 파이프에 흘린다.
    # @(...) 로 감싸면 그 배열 전체가 원소 하나가 되어 모든 항목이 배열 값 하나로 뭉개진다 —
    # 그러면 Stop-Servers.ps1 이 일부 서버를 찾지 못한다. 변수에 먼저 받으면 foreach 가 항목별로 돈다.
    # 쓸 때는 ConvertTo-Json 에 -InputObject 로 넘겨야 배열 모양이 유지된다.
    $existing = Get-Content -LiteralPath $pidFile -Raw | ConvertFrom-Json
    $records = @()
    foreach ($record in $existing) {
        $processId = if ($record.Name -eq "gateway-world-1") { $restarted.Id } else { $record.ProcessId }
        $records += [pscustomobject]@{
            Name = $record.Name; ProcessId = $processId; ImagePath = $record.ImagePath
            ProjectPath = $record.ProjectPath; AssemblyPath = $record.AssemblyPath
        }
    }
    ConvertTo-Json -InputObject $records -Depth 4 | Set-Content -LiteralPath $pidFile -Encoding utf8
    Write-Host "gateway-world-1 restarted (pid $($restarted.Id))."
}

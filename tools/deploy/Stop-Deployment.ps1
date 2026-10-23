# 배포된 프로세스를 정상 종료한다.
#
# 순서가 전부다. Gateway 를 먼저 내려야 Field 가 저장하는 사이에 새 입장이 들어오지 않는다.
# ShutdownUrl 이 있는 프로세스는 그 경로로 drain 을 시작시키고 끝날 때까지 기다린다.
# 그 밖의 프로세스는 상태를 들고 있지 않으므로 그대로 멈춘다.
param(
    [string]$PublishRoot = "",
    [int]$DrainTimeoutSeconds = 60,
    [switch]$StrictDrain,
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if ([string]::IsNullOrWhiteSpace($PublishRoot)) { $PublishRoot = Join-Path $repositoryRoot "artifacts\publish" }

$pidFile = Join-Path $PublishRoot "deployment-pids.json"
if (-not (Test-Path -LiteralPath $pidFile)) {
    Write-Host "No deployment PID record exists."
    return
}

# ConvertFrom-Json 은 배열을 파이프라인에 항목 하나로 흘린다. @( ... ) 로 바로 감싸면
# 원소 7개가 아니라 "배열 1개"가 되므로, 먼저 변수에 받은 뒤 감싼다.
$parsed = Get-Content -LiteralPath $pidFile -Raw -Encoding utf8 | ConvertFrom-Json
$records = @($parsed)
# 종료 키는 받는 서비스마다 다르다: MMORPG_SHUTDOWN_KEY_LOGIN, _CHARACTER_INFO, _DB_WORKER, _FIELD, _GATEWAY, _NPC.
function Get-ShutdownKey {
    param([string]$Service)
    [Environment]::GetEnvironmentVariable("MMORPG_SHUTDOWN_KEY_" + $Service.ToUpperInvariant().Replace("-", "_"))
}
$drainFailures = [System.Collections.Generic.List[string]]::new()

# PID 기록이 가리키는 프로세스가 정말 우리가 띄운 서버인지 확인한다.
# PID 는 재사용된다 — 서버가 이미 죽은 뒤 기록만 남았다면 같은 번호가 무관한 프로그램의 것일 수 있다.
# 실행 파일 경로와 명령행의 DLL 경로가 둘 다 기록과 맞을 때만 우리 프로세스로 본다(tools/local/Stop-Servers.ps1 과 같은 기준).
# 기록에 이 두 필드가 없으면(옛 기록) 확인할 수 없으므로 건드리지 않는다.
function Get-RecordedProcess {
    param($Record)
    $process = Get-Process -Id $Record.ProcessId -ErrorAction SilentlyContinue
    if ($null -eq $process) { return $null }
    $info = Get-CimInstance Win32_Process -Filter "ProcessId = $($Record.ProcessId)" -ErrorAction SilentlyContinue
    $matchesImage = $null -ne $info -and $Record.ImagePath -and [string]::Equals($info.ExecutablePath, $Record.ImagePath, [StringComparison]::OrdinalIgnoreCase)
    $matchesAssembly = $null -ne $info -and $Record.AssemblyPath -and $info.CommandLine -and $info.CommandLine.IndexOf([string]$Record.AssemblyPath, [StringComparison]::OrdinalIgnoreCase) -ge 0
    # 종료 코드를 나중에 읽으려면 프로세스가 살아 있는 동안 핸들을 열어 둬야 한다(Handle 을 읽으면 열린다).
    if ($matchesImage -and $matchesAssembly) { $null = $process.Handle; return $process }
    Write-Warning "Skipped $($Record.Name) PID $($Record.ProcessId): it is not the recorded server (image match=$matchesImage, assembly match=$matchesAssembly)."
    $script:identityFailures.Add("$($Record.Name) PID $($Record.ProcessId) is not the recorded server.")
    return $null
}
$identityFailures = [System.Collections.Generic.List[string]]::new()

# Field의 마지막 저장과 NPC의 lease 반납이 DBWorker보다 먼저 끝나야 한다.
function Get-DrainRank {
    param([string]$Service)
    switch ($Service) {
        "gateway" { 0 }
        "field"   { 1 }
        "npc"     { 2 }
        "db-worker" { 3 }
        "character-info" { 4 }
        "login" { 5 }
        default { 6 }
    }
}

if (-not $Force) {
    # Login 은 자체 서명 인증서의 HTTPS 다. Start-Deployment.ps1 과 같은 MMORPG_LOGIN_THUMBPRINT 로 고정해야
    # 다른 PowerShell 세션에서 실행해도 종료 요청이 인증서 오류로 실패하지 않는다.
    if (@($records | Where-Object { $_.ShutdownUrl -like "https://*" }).Count -gt 0) {
        if ([string]::IsNullOrWhiteSpace($env:MMORPG_LOGIN_THUMBPRINT)) {
            Write-Warning "MMORPG_LOGIN_THUMBPRINT is not set. The HTTPS shutdown request will fail certificate validation."
        }
        else {
            . (Join-Path $repositoryRoot "tools\local\Use-PinnedCertificate.ps1") -Thumbprint $env:MMORPG_LOGIN_THUMBPRINT
        }
    }
    # 하나를 요청하면 그 프로세스가 끝날 때까지 기다린 뒤 다음으로 넘어간다.
    # 한꺼번에 요청하면 DBWorker 가 Field 의 마지막 저장보다 먼저 닫혀 저장이 실패한다.
    foreach ($record in ($records | Where-Object { -not [string]::IsNullOrWhiteSpace($_.ShutdownUrl) } | Sort-Object { Get-DrainRank $_.Service })) {
        $process = Get-RecordedProcess $record
        if ($null -eq $process) { continue }
        $internalKey = Get-ShutdownKey $record.Service
        if ([string]::IsNullOrWhiteSpace($internalKey)) {
            $message = "Shutdown key for $($record.Service) is not set; $($record.Name) will be terminated without draining."
            Write-Warning $message
            $drainFailures.Add($message)
            continue
        }
        try {
            Invoke-WebRequest -Uri $record.ShutdownUrl -Method Post -Headers @{ "X-Internal-Key" = $internalKey; "X-Internal-Caller" = "ops" } `
                -UseBasicParsing -TimeoutSec 5 | Out-Null
        }
        catch {
            $message = "Graceful shutdown request failed for $($record.Name): $($_.Exception.Message)"
            Write-Warning $message
            $drainFailures.Add($message)
            continue
        }
        if ($process.WaitForExit($DrainTimeoutSeconds * 1000)) {
            # 프로세스가 끝났다는 것이 저장이 성공했다는 뜻은 아니다. 서버는 마무리가 실패했거나 시한에 잘리면
            # 종료 코드 2(ServiceDrainService.DrainFailedExitCode)로 끝난다. 그 코드를 읽는다.
            if ($process.ExitCode -eq 0) { Write-Host "$($record.Name) drained and exited." }
            else {
                $message = "$($record.Name) exited with code $($process.ExitCode); its drain did not finish cleanly (some characters may not have been saved)."
                Write-Warning $message
                $drainFailures.Add($message)
            }
        }
        else {
            $message = "$($record.Name) did not exit within $DrainTimeoutSeconds seconds. It will be terminated."
            Write-Warning $message
            $drainFailures.Add($message)
        }
    }
}

$stopped = 0
foreach ($record in $records) {
    # 정상 종료로 이미 사라졌으면 그것이 정상이다. 남아 있는 것만, 우리 서버임을 확인한 뒤 멈춘다.
    $process = Get-RecordedProcess $record
    if ($null -eq $process) {
        # 이미 사라졌으면 정상 종료다. 아직 있는데 null 이면 우리 서버가 아니라서 건드리지 않은 것이다(경고는 위에서 냈다).
        if ($null -eq (Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue)) { $stopped++ }
        continue
    }
    Stop-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
    if (-not $process.WaitForExit(10000)) { throw "PID $($record.ProcessId) did not stop within ten seconds." }
    $stopped++
}

Remove-Item -LiteralPath $pidFile
Write-Host "Stopped $stopped deployed processes."
if ($StrictDrain -and ($drainFailures.Count -gt 0 -or $identityFailures.Count -gt 0)) {
    throw "Strict drain failed: $((@($drainFailures) + @($identityFailures)) -join ' | ')"
}

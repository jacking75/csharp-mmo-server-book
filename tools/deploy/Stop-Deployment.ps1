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
$internalKey = $env:MMORPG_INTERNAL_KEY
$drainFailures = [System.Collections.Generic.List[string]]::new()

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
    if ([string]::IsNullOrWhiteSpace($internalKey)) {
        Write-Warning "MMORPG_INTERNAL_KEY is not set. Skipping graceful shutdown."
        if ($StrictDrain) { $drainFailures.Add("MMORPG_INTERNAL_KEY is not set; graceful shutdown was skipped.") }
    }
    else {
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
        $draining = @()
        foreach ($record in ($records | Where-Object { -not [string]::IsNullOrWhiteSpace($_.ShutdownUrl) } | Sort-Object { Get-DrainRank $_.Service })) {
            $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
            if ($null -eq $process) { continue }
            try {
                Invoke-WebRequest -Uri $record.ShutdownUrl -Method Post -Headers @{ "X-Internal-Key" = $internalKey; "X-Internal-Caller" = "ops" } `
                    -UseBasicParsing -TimeoutSec 5 | Out-Null
                $draining += [pscustomobject]@{ Name = $record.Name; Process = $process }
            }
            catch {
                $message = "Graceful shutdown request failed for $($record.Name): $($_.Exception.Message)"
                Write-Warning $message
                $drainFailures.Add($message)
            }
        }

        foreach ($entry in $draining) {
            if ($entry.Process.WaitForExit($DrainTimeoutSeconds * 1000)) { Write-Host "$($entry.Name) drained and exited." }
            else {
                $message = "$($entry.Name) did not exit within $DrainTimeoutSeconds seconds. It will be terminated."
                Write-Warning $message
                $drainFailures.Add($message)
            }
        }
    }
}

$stopped = 0
foreach ($record in $records) {
    $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
    # 정상 종료로 이미 사라졌으면 그것이 정상이다. 남아 있는 것만 멈춘다.
    if ($null -eq $process) { $stopped++; continue }
    Stop-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
    if (-not $process.WaitForExit(10000)) { throw "PID $($record.ProcessId) did not stop within ten seconds." }
    $stopped++
}

Remove-Item -LiteralPath $pidFile
Write-Host "Stopped $stopped deployed processes."
if ($StrictDrain -and $drainFailures.Count -gt 0) {
    throw "Strict drain failed: $($drainFailures -join ' | ')"
}

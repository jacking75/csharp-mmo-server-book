param(
    [string[]]$Name,
    # 정상 종료를 기다리지 않고 바로 죽인다. 종료 절차 자체를 시험할 때만 쓴다.
    [switch]$Force,
    [switch]$StrictDrain,
    [int]$DrainTimeoutSeconds = 30
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$pidFile = Join-Path $repositoryRoot ".local-data\server-pids.json"
$drainFailures = [System.Collections.Generic.List[string]]::new()

# 정상 종료를 시작시키는 주소. Windows에는 밖에서 SIGTERM을 보낼 방법이 없어 HTTP로 건다.
# Gateway만 운영 리스너(게임 포트 + 1000)를 쓰고, 나머지는 서비스 포트를 그대로 쓴다.
$shutdownUrls = @{
    "login"               = "https://127.0.0.1:25211"
    "character-info"      = "http://127.0.0.1:25212"
    "db-worker-world-1"   = "http://127.0.0.1:25213"
    "db-worker-world-2"   = "http://127.0.0.1:25214"
    "field-world-1-map-1" = "http://127.0.0.1:25218"
    "field-world-1-map-2" = "http://127.0.0.1:25220"
    "field-world-1-map-1-ch2" = "http://127.0.0.1:25240"
    "field-world-1-map-2-ch2" = "http://127.0.0.1:25242"
    "field-world-2-map-1" = "http://127.0.0.1:25222"
    "field-world-2-map-2" = "http://127.0.0.1:25224"
    "gateway-world-1"     = "http://127.0.0.1:26215"
    "gateway-world-1-b"   = "http://127.0.0.1:26216"
    "gateway-world-2"     = "http://127.0.0.1:26217"
    "npc-world-1"         = "http://127.0.0.1:25230"
    "npc-world-2"         = "http://127.0.0.1:25231"
}

# Gateway가 먼저 접속자를 반납해야 Field가 저장할 것이 남지 않는다. 순서를 뒤집으면 Field가
# 저장하는 사이에 Gateway가 계속 새 입장을 밀어 넣는다.
$drainOrder = @("gateway-world-1", "gateway-world-1-b", "gateway-world-2",
                "field-world-1-map-1", "field-world-1-map-2", "field-world-1-map-1-ch2", "field-world-1-map-2-ch2",
                "field-world-2-map-1", "field-world-2-map-2",
                "npc-world-1", "npc-world-2", "db-worker-world-1", "db-worker-world-2", "character-info", "login")

function Invoke-GracefulShutdown {
    param([object[]]$Records, [int]$TimeoutSeconds)

    # 종료 명령은 ops 쌍의 키를 쓴다. 기본 키에서 유도하므로 이 스크립트만 따로 띄워도 값이 같다.
    $opsKey = (& (Join-Path $PSScriptRoot "Get-InternalKeyEnvironment.ps1") -BaseKey $env:MMORPG_INTERNAL_KEY)["Field__InternalKeys__ops"]
    $loginThumbprintFile = Join-Path $repositoryRoot ".local-data\certs\login.thumbprint"
    if (Test-Path -LiteralPath $loginThumbprintFile) {
        . (Join-Path $PSScriptRoot "Use-PinnedCertificate.ps1") -Thumbprint (Get-Content -LiteralPath $loginThumbprintFile -Raw).Trim()
    }
    $draining = @()
    foreach ($name in $drainOrder) {
        $record = $Records | Where-Object { $_.Name -eq $name } | Select-Object -First 1
        if ($null -eq $record) { continue }
        $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
        if ($null -eq $process) { continue }
        $headers = @{ "X-Internal-Key" = $opsKey; "X-Internal-Caller" = "ops" }
        try {
            try {
                Invoke-WebRequest -Uri "$($shutdownUrls[$name])/internal/shutdown" -Method Post -Headers $headers -UseBasicParsing -TimeoutSec 5 | Out-Null
            }
            catch [System.Net.WebException] {
                # Start-Servers.ps1 은 Login 을 HTTPS 로, Start-MinimalServers.ps1 은 HTTP 로 띄운다.
                # 연결 자체가 안 될 때만 HTTP 로 한 번 더 부른다. 인증 거절(401) 같은 응답은 그대로 실패로 둔다.
                if ($name -ne "login" -or $null -ne $_.Exception.Response) { throw }
                Invoke-WebRequest -Uri "http://127.0.0.1:25211/internal/shutdown" -Method Post -Headers $headers -UseBasicParsing -TimeoutSec 5 | Out-Null
            }
            $draining += [pscustomobject]@{ Name = $name; Process = $process }
        }
        catch {
            $message = "Graceful shutdown request failed for $name : $($_.Exception.Message)"
            Write-Warning $message
            $drainFailures.Add($message)
        }
    }

    foreach ($entry in $draining) {
        if ($entry.Process.WaitForExit($TimeoutSeconds * 1000)) {
            Write-Host "$($entry.Name) drained and exited."
        }
        else {
            $message = "$($entry.Name) did not exit within $TimeoutSeconds seconds. It will be terminated."
            Write-Warning $message
            $drainFailures.Add($message)
        }
    }
}

if (-not (Test-Path -LiteralPath $pidFile)) {
    Write-Host "No local server PID record exists."
    return
}

$pidRecords = Get-Content -LiteralPath $pidFile -Raw | ConvertFrom-Json
if ($pidRecords.PSObject.Properties.Name -contains "value" -and $pidRecords.PSObject.Properties.Name -contains "Count") {
    $pidRecords = $pidRecords.value
}

$allRecords = @($pidRecords)
$records = @($allRecords | Where-Object { $null -eq $Name -or $Name.Count -eq 0 -or $_.Name -in $Name })
$remainingRecords = @($allRecords | Where-Object { $null -ne $Name -and $Name.Count -gt 0 -and $_.Name -notin $Name })
if ($null -ne $Name -and $Name.Count -gt 0 -and $records.Count -eq 0) {
    throw "No recorded local server matches: $($Name -join ', ')."
}

# 맵 1의 3채널 이상은 Start-Servers.ps1 이 포트를 채널 번호에서 유도해 띄운다(25250 + 채널 * 2).
# 같은 규칙으로 주소를 만들어 2채널 바로 뒤에 끼운다 — 표에 손으로 적으면 채널을 늘릴 때마다 빠뜨린다.
$extraChannelNames = @($allRecords | Where-Object { $_.Name -match '^field-world-1-map-1-ch(\d+)$' -and [int]$Matches[1] -ge 3 } |
    Sort-Object { [int]($_.Name -replace '^.*-ch', '') } | ForEach-Object { $_.Name })
foreach ($channelName in $extraChannelNames) {
    $channel = [int]($channelName -replace '^.*-ch', '')
    $shutdownUrls[$channelName] = "http://127.0.0.1:$(25250 + $channel * 2)"
}
$afterChannel2 = [array]::IndexOf($drainOrder, "field-world-1-map-2-ch2") + 1
$drainOrder = @($drainOrder[0..($afterChannel2 - 1)]) + $extraChannelNames + @($drainOrder[$afterChannel2..($drainOrder.Count - 1)])

if (-not $Force) {
    if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
        Write-Warning "MMORPG_INTERNAL_KEY is not set. Skipping graceful shutdown."
        if ($StrictDrain) { $drainFailures.Add("MMORPG_INTERNAL_KEY is not set; graceful shutdown was skipped.") }
    }
    else {
        Invoke-GracefulShutdown -Records $records -TimeoutSeconds $DrainTimeoutSeconds
    }
}

$stoppedCount = 0
foreach ($record in @($records)) {
    $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
    $processInfo = Get-CimInstance Win32_Process -Filter "ProcessId = $($record.ProcessId)" -ErrorAction SilentlyContinue
    if ($null -eq $process -or $null -eq $processInfo) { continue }

    $matchesImage = [string]::Equals($process.Path, $record.ImagePath, [StringComparison]::OrdinalIgnoreCase)
    $matchesAssembly = $record.AssemblyPath -and $processInfo.CommandLine.IndexOf([string]$record.AssemblyPath, [StringComparison]::OrdinalIgnoreCase) -ge 0
    if ($matchesImage -and $matchesAssembly) {
        Stop-Process -Id $record.ProcessId
        if (-not $process.WaitForExit(5000)) {
            throw "PID $($record.ProcessId) did not stop within five seconds."
        }
        $stoppedCount++
    }
    else {
        Write-Warning "Skipped $($record.Name) PID $($record.ProcessId): image match=$matchesImage, assembly match=$matchesAssembly."
    }
}

if ($remainingRecords.Count -eq 0) {
    Remove-Item -LiteralPath $pidFile
}
else {
    ConvertTo-Json -InputObject ([object[]]$remainingRecords) | Set-Content -LiteralPath $pidFile -Encoding utf8
}

Write-Host "Stopped $stoppedCount recorded local server processes."
if ($StrictDrain -and $drainFailures.Count -gt 0) {
    throw "Strict drain failed: $($drainFailures -join ' | ')"
}

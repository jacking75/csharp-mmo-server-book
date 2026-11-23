param(
    [switch]$SkipChecks
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$dotnetPath = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$endToEndAssembly = Join-Path $repositoryRoot "tests\EndToEndChecks\bin\Debug\EndToEndChecks.dll"
$testDirectory = Join-Path $repositoryRoot ".local-data\t26"
$databaseDirectory = Join-Path $testDirectory ("sqlite-" + [Guid]::NewGuid().ToString("N"))
$serverPidFile = Join-Path $repositoryRoot ".local-data\server-pids.json"
$started = $false
$childProcesses = @()

if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
    $env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
}

function Wait-File([string]$Path, [System.Diagnostics.Process]$Process) {
    for ($attempt = 0; $attempt -lt 80; $attempt++) {
        if (Test-Path -LiteralPath $Path) { return }
        if ($Process.HasExited) { throw "Disconnect client exited before becoming ready. ExitCode=$($Process.ExitCode)" }
        Start-Sleep -Milliseconds 250
    }
    throw "Timed out waiting for disconnect client readiness."
}

function Wait-Success([System.Diagnostics.Process]$Process, [string]$Name) {
    try {
        Wait-Process -InputObject $Process -Timeout 20 -ErrorAction Stop
    }
    catch {
        throw "$Name did not finish within 20 seconds."
    }
    $Process.Refresh()
    $exitCode = [int]$Process.ExitCode
    if ($exitCode -ne 0) {
        throw "$Name failed with exit code $exitCode."
    }
}

function Start-DisconnectClient([string]$Name) {
    $readyFile = Join-Path $testDirectory "$Name.ready.json"
    $stdout = Join-Path $testDirectory "$Name.stdout.log"
    $stderr = Join-Path $testDirectory "$Name.stderr.log"
    Remove-Item -LiteralPath $readyFile -Force -ErrorAction SilentlyContinue
    $process = Start-Process -FilePath $dotnetPath -ArgumentList @($endToEndAssembly, "--disconnect-ready-file", $readyFile) `
        -WorkingDirectory $repositoryRoot -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
    $script:childProcesses += $process
    Wait-File $readyFile $process
    return $process
}

function Start-DbWorkerWorldOne {
    $stdout = Join-Path $testDirectory "db-worker-world-1-restart.stdout.log"
    $stderr = Join-Path $testDirectory "db-worker-world-1-restart.stderr.log"
    $assembly = Join-Path $repositoryRoot "DBWorkerServer\bin\Debug\DBWorkerServer.dll"
    # 다시 띄우는 DBWorker 도 같은 쌍별 키를 받아야 한다. 유도가 결정적이라 같은 기본 키면 같은 값이 나온다.
    $overrides = @{ "RelationalDatabase__DataDirectory" = $databaseDirectory }
    $internalKeyEnvironment = & (Join-Path $PSScriptRoot "Get-InternalKeyEnvironment.ps1") -BaseKey $env:MMORPG_INTERNAL_KEY
    foreach ($name in $internalKeyEnvironment.Keys) { $overrides[$name] = $internalKeyEnvironment[$name] }
    $previous = @{}
    foreach ($environmentName in $overrides.Keys) {
        $previous[$environmentName] = [Environment]::GetEnvironmentVariable($environmentName, "Process")
        [Environment]::SetEnvironmentVariable($environmentName, $overrides[$environmentName], "Process")
    }
    try {
        $process = Start-Process -FilePath $dotnetPath -ArgumentList @($assembly) `
            -WorkingDirectory (Join-Path $repositoryRoot "DBWorkerServer") -WindowStyle Hidden `
            -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
    }
    finally {
        foreach ($environmentName in $overrides.Keys) {
            [Environment]::SetEnvironmentVariable($environmentName, $previous[$environmentName], "Process")
        }
    }
    $script:childProcesses += $process
    return $process
}

# NPC readiness는 lease 상태가 Running일 때만 200이다. DBWorker가 없으면 lease 갱신이 실패해 Faulted로 떨어진다.
# G05로 전투가 Field로 넘어가면서 예전의 /internal/npcs/damage 프로브가 사라졌고, readiness가 그 자리를 대신한다.
function Test-NpcSimulationRunning {
    try {
        $response = Invoke-WebRequest -Uri "http://127.0.0.1:25230/health/ready" -UseBasicParsing -TimeoutSec 15
        return $response.StatusCode -eq 200
    }
    catch {
        return $false
    }
}

function Wait-NpcSimulation([System.Diagnostics.Process]$Process, [int]$TimeoutSeconds) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ($Process.HasExited) { throw "Restarted DBWorker exited before the NPC loop recovered. ExitCode=$($Process.ExitCode)" }
        if (Test-NpcSimulationRunning) { return }
        Start-Sleep -Seconds 1
    }
    throw "NPC simulation did not recover within $TimeoutSeconds seconds after the DBWorker restart."
}

function Start-AllServers {
    & (Join-Path $PSScriptRoot "Start-Servers.ps1") -SkipChecks -DataDirectory $databaseDirectory
    $script:started = $true
}

function Stop-AllServers {
    if ($script:started -and (Test-Path -LiteralPath $serverPidFile)) {
        & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -StrictDrain
    }
    $script:started = $false
}

New-Item -ItemType Directory -Force -Path $testDirectory | Out-Null

try {
    if (-not $SkipChecks) {
        & (Join-Path $PSScriptRoot "Run-Checks.ps1") -SkipRestore
    }

    Start-AllServers
    dotnet $endToEndAssembly
    if ($LASTEXITCODE -ne 0) { throw "Baseline end-to-end checks failed." }

    $fieldDisconnect = Start-DisconnectClient "field-link"
    & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -Name "field-world-1-map-1" -StrictDrain
    Wait-Success $fieldDisconnect "Field link disconnect check"
    dotnet $endToEndAssembly --world2-only --gateway-port 25217
    if ($LASTEXITCODE -ne 0) { throw "Unaffected world check failed after Field link loss." }
    Stop-AllServers
    Start-Sleep -Seconds 21

    Start-AllServers
    $forcedGateway = Start-DisconnectClient "forced-gateway"
    & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -Name "gateway-world-1" -StrictDrain
    Wait-Success $forcedGateway "Forced Gateway disconnect check"
    Start-Sleep -Seconds 21
    Stop-AllServers
    Start-Sleep -Seconds 21

    Start-AllServers
    dotnet $endToEndAssembly
    if ($LASTEXITCODE -ne 0) { throw "Restart recovery and NPC restore checks failed." }

    # NPCServer는 DBWorker가 사라져도 조용히 멈추면 안 된다. 저장 주기(5초)보다 길게 내려 루프를 확실히 실패시킨다.
    & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -Name "db-worker-world-1" -StrictDrain
    Start-Sleep -Seconds 12
    if (Test-NpcSimulationRunning) { throw "NPC simulation did not fail while its DBWorker was down." }
    $restartedDbWorker = Start-DbWorkerWorldOne
    Wait-NpcSimulation $restartedDbWorker 90
    dotnet $endToEndAssembly
    if ($LASTEXITCODE -ne 0) { throw "NPC patrol recovery checks failed after the DBWorker restart." }
    Stop-AllServers

    $clientSavePath = Join-Path $databaseDirectory "client-only\SaveData.json"
    $clientStdout = Join-Path $testDirectory "client-only.stdout.log"
    $clientStderr = Join-Path $testDirectory "client-only.stderr.log"
    $savedClientPath = $env:MMORPG_CLIENT_SAVE_PATH
    try {
        $env:MMORPG_CLIENT_SAVE_PATH = $clientSavePath
        $client = Start-Process -FilePath $dotnetPath -ArgumentList @((Join-Path $repositoryRoot "TestClient\bin\Debug\TestClient.dll"), "--client-only-smoke") `
            -WorkingDirectory (Join-Path $repositoryRoot "TestClient") -WindowStyle Hidden `
            -RedirectStandardOutput $clientStdout -RedirectStandardError $clientStderr -PassThru
        $childProcesses += $client
        Wait-Success $client "ClientOnly smoke check"
    }
    finally {
        $env:MMORPG_CLIENT_SAVE_PATH = $savedClientPath
    }

    Write-Host "Failure, concurrency, restart, NPC recovery, and ClientOnly checks passed."
}
finally {
    Stop-AllServers
    foreach ($process in $childProcesses) {
        if (-not $process.HasExited) {
            Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
        }
    }
}

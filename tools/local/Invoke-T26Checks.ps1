param(
    [switch]$SkipChecks
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$dotnetPath = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
$endToEndAssembly = Join-Path $repositoryRoot "tests\EndToEndChecks\bin\Debug\net10.0\EndToEndChecks.dll"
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

function Start-AllServers {
    & (Join-Path $PSScriptRoot "Start-Servers.ps1") -SkipChecks -DataDirectory $databaseDirectory
    $script:started = $true
}

function Stop-AllServers {
    if ($script:started -and (Test-Path -LiteralPath $serverPidFile)) {
        & (Join-Path $PSScriptRoot "Stop-Servers.ps1")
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
    & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -Name "field-world-1-map-1"
    Wait-Success $fieldDisconnect "Field link disconnect check"
    dotnet $endToEndAssembly --world2-only --gateway-port 25217
    if ($LASTEXITCODE -ne 0) { throw "Unaffected world check failed after Field link loss." }
    Stop-AllServers
    Start-Sleep -Seconds 21

    Start-AllServers
    $forcedGateway = Start-DisconnectClient "forced-gateway"
    & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -Name "gateway-world-1"
    Wait-Success $forcedGateway "Forced Gateway disconnect check"
    Start-Sleep -Seconds 21
    Stop-AllServers
    Start-Sleep -Seconds 21

    Start-AllServers
    dotnet $endToEndAssembly
    if ($LASTEXITCODE -ne 0) { throw "Restart recovery and NPC restore checks failed." }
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

    Write-Host "T26 failure, concurrency, restart, and ClientOnly checks passed."
}
finally {
    Stop-AllServers
    foreach ($process in $childProcesses) {
        if (-not $process.HasExited) {
            Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
        }
    }
}

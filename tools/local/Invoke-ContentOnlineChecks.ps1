param(
    # 반드시 이 검사만 사용하는 별도 Redis를 지정한다. Redis 자체의 시작/종료는 호출자가 맡는다.
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^127\.0\.0\.1:[0-9]+$')]
    [string]$RedisEndpoint,
    [ValidateSet('All', 'Full', 'Expansion', 'Boss')]
    [string]$Scenario = 'All'
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (Test-Path (Join-Path $repositoryRoot '.local-data\server-pids.json')) {
    throw 'Existing local servers must not be reused or stopped by this isolated check.'
}
$runDirectory = Join-Path $repositoryRoot ('.local-data\content-online-' + [Guid]::NewGuid().ToString('N'))
$dataDirectory = Join-Path $runDirectory 'sqlite'
$logDirectory = Join-Path $runDirectory 'logs'
$null = New-Item -ItemType Directory -Path $logDirectory -Force
$names = @('MMORPG_INTERNAL_KEY', 'MMORPG_REDIS', 'MMORPG_REDIS_SECONDARY', 'MMORPG_OPS_KEY',
    'MMORPG_OPS_INTERNAL_KEY', 'MMORPG_GATEWAY_THUMBPRINT', 'MMORPG_LOGIN_THUMBPRINT')
$previous = @{}
foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$started = $false
Push-Location $repositoryRoot
try {
    $env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
    $env:MMORPG_REDIS = $RedisEndpoint
    [Environment]::SetEnvironmentVariable('MMORPG_REDIS_SECONDARY', $null, 'Process')
    dotnet build MMORPG.slnx --no-restore -p:UseSharedCompilation=false -v:q
    if ($LASTEXITCODE -ne 0) { throw 'Content online build failed.' }
    & (Join-Path $PSScriptRoot 'Start-Servers.ps1') -SkipChecks -DataDirectory $dataDirectory -LogDirectory $logDirectory
    $started = $true
    $keys = & (Join-Path $PSScriptRoot 'Get-InternalKeyEnvironment.ps1') -BaseKey $env:MMORPG_INTERNAL_KEY
    $env:MMORPG_OPS_KEY = $keys['Ops__ApiKey']
    $env:MMORPG_OPS_INTERNAL_KEY = $keys['DBWorker__InternalKeys__ops']
    $scenarios = if ($Scenario -eq 'All') { @('Full', 'Expansion', 'Boss') } else { @($Scenario) }
    foreach ($check in $scenarios) {
        $arguments = @('--gateway-thumbprint', $env:MMORPG_GATEWAY_THUMBPRINT,
            '--login-thumbprint', $env:MMORPG_LOGIN_THUMBPRINT, '--log-db', (Join-Path $dataDirectory 'log.db'))
        if ($check -eq 'Expansion') { $arguments += '--expansion-only' }
        if ($check -eq 'Boss') { $arguments += @('--boss-only', '--game-db', (Join-Path $dataDirectory 'game-world-1.db')) }
        dotnet tests/EndToEndChecks/bin/Debug/net10.0/EndToEndChecks.dll @arguments |
            Tee-Object -FilePath (Join-Path $logDirectory ("e2e-$check.log"))
        if ($LASTEXITCODE -ne 0) { throw "Content online $check check failed. Logs: $logDirectory" }
    }
}
finally {
    try {
        if ($started) { & (Join-Path $PSScriptRoot 'Stop-Servers.ps1') -StrictDrain }
    }
    finally {
        foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
        Pop-Location
    }
}
$serverLogs = @(Get-ChildItem -LiteralPath $logDirectory -Filter '*.stdout.log')
if ($serverLogs | Select-String -Pattern '\[FTL\]|Final save failed|Field drained\. Characters=\d+ Failed=[1-9]') {
    throw "Server fatal error or failed final save found. Logs: $logDirectory"
}
Write-Host "Content online $Scenario checks and server drain passed. Retained data/logs: $runDirectory"

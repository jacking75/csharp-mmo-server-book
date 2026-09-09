param(
    [switch]$SkipChecks,
    [string]$DataDirectory = ""
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$pidFile = Join-Path $repositoryRoot ".local-data\server-pids.json"
$logDirectory = Join-Path $repositoryRoot ".local-data\server-logs"
$dotnetPath = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
$databaseDirectory = if ([string]::IsNullOrWhiteSpace($DataDirectory)) {
    Join-Path $repositoryRoot ".local-data\sqlite"
} else {
    [IO.Path]::GetFullPath($DataDirectory)
}

if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
    $env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
}
$InternalKey = $env:MMORPG_INTERNAL_KEY

# Redis 주소는 MMORPG_REDIS로 바꿀 수 있다. 6379가 이미 다른 Redis에 잡힌 개발 머신을 위한 것이다.
$redisEndpoint = if ([string]::IsNullOrWhiteSpace($env:MMORPG_REDIS)) { "127.0.0.1:6379" } else { $env:MMORPG_REDIS }
$redisHost, $redisPort = $redisEndpoint.Split(":")
if (-not (Test-NetConnection -ComputerName $redisHost -Port ([int]$redisPort) -InformationLevel Quiet -WarningAction SilentlyContinue)) {
    throw "Redis is not listening on $redisEndpoint. Start Redis first."
}

if (Test-Path -LiteralPath $pidFile) {
    throw "A local server PID record already exists. Run Stop-Servers.ps1 first."
}

if (-not $SkipChecks) {
    & (Join-Path $PSScriptRoot "Run-Checks.ps1") -SkipRestore
}

Push-Location $repositoryRoot
try {
    & (Join-Path $PSScriptRoot "Initialize-Development.ps1") -DataDirectory $databaseDirectory
    if ($LASTEXITCODE -ne 0) { throw "Development database initialization failed." }

    $commonEnvironment = @{
        "RelationalDatabase__DataDirectory" = $databaseDirectory
        "CharacterInfo__InternalKey" = $InternalKey
        "CharacterInfo__LoginInternalKey" = $InternalKey
        "CharacterInfo__Worlds__0__InternalKey" = $InternalKey
        "DBWorker__InternalKey" = $InternalKey
        "Field__InternalKey" = $InternalKey
        "Field__DbWorkerInternalKey" = $InternalKey
        "Gateway__FieldInternalKey" = $InternalKey
        "Gateway__DbWorkerInternalKey" = $InternalKey
        "Ops__ApiKey" = $InternalKey
        "NPC__InternalKey" = $InternalKey
    }
    $savedEnvironment = @{}
    foreach ($environmentName in $commonEnvironment.Keys) {
        $savedEnvironment[$environmentName] = [Environment]::GetEnvironmentVariable($environmentName, "Process")
        [Environment]::SetEnvironmentVariable($environmentName, $commonEnvironment[$environmentName], "Process")
    }

    New-Item -ItemType Directory -Force -Path $logDirectory | Out-Null
    $processes = @()
    function Start-ServerProcess {
        param([string]$ServerName, [string]$ProjectPath, [string]$AssemblyPath)

        $project = Join-Path $repositoryRoot $ProjectPath
        $assembly = Join-Path $repositoryRoot $AssemblyPath
        $workingDirectory = Split-Path $project
        if (-not (Test-Path -LiteralPath $assembly)) {
            throw "Build output is missing: $assembly"
        }
        $standardOutput = Join-Path $logDirectory "$ServerName.stdout.log"
        $standardError = Join-Path $logDirectory "$ServerName.stderr.log"
        $process = Start-Process -FilePath $dotnetPath -ArgumentList @($assembly) -WorkingDirectory $workingDirectory -WindowStyle Hidden -RedirectStandardOutput $standardOutput -RedirectStandardError $standardError -PassThru
        $script:processes += [pscustomobject]@{
            Name = $ServerName
            ProcessId = $process.Id
            ImagePath = $dotnetPath
            ProjectPath = $project
            AssemblyPath = $assembly
        }
    }

    Start-ServerProcess "login" "LoginServer/LoginServer.csproj" "LoginServer/bin/Debug/net10.0/LoginServer.dll"
    Start-ServerProcess "character-info" "CharacterInfoServer/CharacterInfoServer.csproj" "CharacterInfoServer/bin/Debug/net10.0/CharacterInfoServer.dll"
    Start-ServerProcess "db-worker-world-1" "DBWorkerServer/DBWorkerServer.csproj" "DBWorkerServer/bin/Debug/net10.0/DBWorkerServer.dll"
    Start-ServerProcess "field-world-1-map-1" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll"
    Start-ServerProcess "gateway-world-1" "GatewayServer/GatewayServer.csproj" "GatewayServer/bin/Debug/net10.0/GatewayServer.dll"
    Start-ServerProcess "npc-world-1" "NPCServer/NPCServer.csproj" "NPCServer/bin/Debug/net10.0/NPCServer.dll"

    New-Item -ItemType Directory -Force -Path (Split-Path $pidFile) | Out-Null
    $processes | ConvertTo-Json | Set-Content -LiteralPath $pidFile -Encoding utf8
    Write-Host "Minimal local server processes started (World 1: Login, CharacterInfo, DBWorker, Field Map1, Gateway, NPC). PID record: $pidFile"
}
catch {
    if ($processes) {
        foreach ($process in $processes) {
            Stop-Process -Id $process.ProcessId -ErrorAction SilentlyContinue
        }
    }
    throw
}
finally {
    if ($savedEnvironment) {
        foreach ($environmentName in $savedEnvironment.Keys) {
            [Environment]::SetEnvironmentVariable($environmentName, $savedEnvironment[$environmentName], "Process")
        }
    }
    Pop-Location
}

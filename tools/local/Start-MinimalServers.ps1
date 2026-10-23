param(
    [switch]$SkipChecks,
    [switch]$SkipDatabaseInitialization,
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
    if (-not $SkipDatabaseInitialization) {
        & (Join-Path $PSScriptRoot "Initialize-Development.ps1") -DataDirectory $databaseDirectory
        if ($LASTEXITCODE -ne 0) { throw "Development database initialization failed." }
    }

    # 위에서 연결을 확인한 Redis 주소를 서버에도 넘긴다. 넘기지 않으면 각 서버가 기본값 6379 로 붙는다.
    $commonEnvironment = @{
        "RelationalDatabase__DataDirectory" = $databaseDirectory
        "DbConfig__Redis" = $redisEndpoint
        "Gateway__Redis" = $redisEndpoint
        "CharacterInfo__Redis" = $redisEndpoint
        "DBWorker__Redis" = $redisEndpoint
        "Field__Redis" = $redisEndpoint
        "NPC__Redis" = $redisEndpoint
        # 최소 구성은 인증서 없이 뜬다. 평문은 명시해야만 허용된다(Security:AllowPlaintext).
        "Security__AllowPlaintext" = "true"
    }

    # 내부 키는 쌍마다 다르다. 기본 키 하나에서 유도한다.
    $internalKeyEnvironment = & (Join-Path $PSScriptRoot "Get-InternalKeyEnvironment.ps1") -BaseKey $InternalKey
    foreach ($name in $internalKeyEnvironment.Keys) { $commonEnvironment[$name] = $internalKeyEnvironment[$name] }
    # 최소 구성은 월드 1만 띄운다. 월드 2 항목의 키만 넘기면 월드 번호 없는 월드가 생겨 CharacterInfo 가 설정 검증에서 멈춘다.
    $commonEnvironment.Remove("CharacterInfo__Worlds__1__InternalKey")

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

param(
    [switch]$SkipChecks,
    [string]$DataDirectory = ""
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$pidFile = Join-Path $repositoryRoot ".local-data\server-pids.json"
$logDirectory = Join-Path $repositoryRoot ".local-data\server-logs"
$dotnetPath = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
$InternalKey = $env:MMORPG_INTERNAL_KEY
$databaseDirectory = if ([string]::IsNullOrWhiteSpace($DataDirectory)) {
    Join-Path $repositoryRoot ".local-data\sqlite"
} else {
    [IO.Path]::GetFullPath($DataDirectory)
}

if ([string]::IsNullOrWhiteSpace($InternalKey)) {
    throw "Set MMORPG_INTERNAL_KEY before starting local servers."
}

if (-not (Test-NetConnection -ComputerName "127.0.0.1" -Port 6379 -InformationLevel Quiet)) {
    throw "Redis is not listening on 127.0.0.1:6379."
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
        "CharacterInfo__Worlds__1__WorldId" = "2"
        "CharacterInfo__Worlds__1__DbWorkerBaseUrl" = "http://127.0.0.1:25214/"
        "CharacterInfo__Worlds__1__InternalKey" = $InternalKey
        "DBWorker__InternalKey" = $InternalKey
        "Field__InternalKey" = $InternalKey
        "Field__DbWorkerInternalKey" = $InternalKey
        "Field__NpcInternalKey" = $InternalKey
        "Gateway__FieldInternalKey" = $InternalKey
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
        param([string]$ServerName, [string]$ProjectPath, [string]$AssemblyPath, [hashtable]$Overrides = @{})

        $previous = @{}
        foreach ($environmentName in $Overrides.Keys) {
            $previous[$environmentName] = [Environment]::GetEnvironmentVariable($environmentName, "Process")
            [Environment]::SetEnvironmentVariable($environmentName, $Overrides[$environmentName], "Process")
        }

        try {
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
        finally {
            foreach ($environmentName in $Overrides.Keys) {
                [Environment]::SetEnvironmentVariable($environmentName, $previous[$environmentName], "Process")
            }
        }
    }

    Start-ServerProcess "login" "LoginServer/LoginServer.csproj" "LoginServer/bin/Debug/LoginServer.dll"
    Start-ServerProcess "character-info" "CharacterInfoServer/CharacterInfoServer.csproj" "CharacterInfoServer/bin/Debug/net10.0/CharacterInfoServer.dll"
    Start-ServerProcess "db-worker-world-1" "DBWorkerServer/DBWorkerServer.csproj" "DBWorkerServer/bin/Debug/net10.0/DBWorkerServer.dll"
    Start-ServerProcess "field-world-1-map-1" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll"
    Start-ServerProcess "field-world-1-map-2" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll" @{
        "Urls" = "http://127.0.0.1:25220"
        "ServiceIdentity__ServiceId" = "field-world-1-map-2"
        "ServiceIdentity__InstanceName" = "field-map-2"
        "Field__MapId" = "2"
        "Field__ServedMapIds__0" = "2"
        "Field__GameTcpPort" = "25221"
    }
    Start-ServerProcess "gateway-world-1" "GatewayServer/GatewayServer.csproj" "BinDebug/Gateway/GatewayServer.dll"
    Start-ServerProcess "gateway-world-1-b" "GatewayServer/GatewayServer.csproj" "BinDebug/Gateway/GatewayServer.dll" @{
        "ServiceIdentity__ServiceId" = "gateway-world-1-b"
        "ServiceIdentity__InstanceName" = "gateway-world-1-b"
        "Gateway__Port" = "25216"
    }
    Start-ServerProcess "npc-world-1" "NPCServer/NPCServer.csproj" "NPCServer/bin/Debug/net10.0/NPCServer.dll"
    Start-ServerProcess "db-worker-world-2" "DBWorkerServer/DBWorkerServer.csproj" "DBWorkerServer/bin/Debug/net10.0/DBWorkerServer.dll" @{
        "Urls" = "http://127.0.0.1:25214"
        "ServiceIdentity__ServiceId" = "db-worker-world-2"
        "ServiceIdentity__WorldId" = "2"
        "ServiceIdentity__InstanceName" = "db-worker-world-2"
        "DBWorker__WorldId" = "2"
        "RelationalDatabase__Connections__Game" = "Data Source=game-world-2.db;Mode=ReadWrite;Foreign Keys=True"
    }
    Start-ServerProcess "field-world-2-map-1" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll" @{
        "Urls" = "http://127.0.0.1:25222"
        "ServiceIdentity__ServiceId" = "field-world-2-map-1"
        "ServiceIdentity__WorldId" = "2"
        "ServiceIdentity__InstanceName" = "field-world-2-map-1"
        "Field__WorldId" = "2"
        "Field__DbWorkerUrl" = "http://127.0.0.1:25214/"
        "Field__GameTcpPort" = "25223"
        "Field__NpcServerUrl" = "http://127.0.0.1:25231/"
    }
    Start-ServerProcess "field-world-2-map-2" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll" @{
        "Urls" = "http://127.0.0.1:25224"
        "ServiceIdentity__ServiceId" = "field-world-2-map-2"
        "ServiceIdentity__WorldId" = "2"
        "ServiceIdentity__InstanceName" = "field-world-2-map-2"
        "Field__WorldId" = "2"
        "Field__MapId" = "2"
        "Field__ServedMapIds__0" = "2"
        "Field__DbWorkerUrl" = "http://127.0.0.1:25214/"
        "Field__GameTcpPort" = "25225"
        "Field__NpcServerUrl" = "http://127.0.0.1:25231/"
    }
    Start-ServerProcess "gateway-world-2" "GatewayServer/GatewayServer.csproj" "BinDebug/Gateway/GatewayServer.dll" @{
        "ServiceIdentity__ServiceId" = "gateway-world-2"
        "ServiceIdentity__WorldId" = "2"
        "ServiceIdentity__InstanceName" = "gateway-world-2-a"
        "Gateway__WorldId" = "2"
        "Gateway__Port" = "25217"
        "Gateway__FieldServerUrl" = "http://127.0.0.1:25222/"
        "Gateway__FieldGamePort" = "25223"
        "Gateway__FieldRoutes__0__HttpBaseUrl" = "http://127.0.0.1:25222/"
        "Gateway__FieldRoutes__0__TcpPort" = "25223"
        "Gateway__FieldRoutes__1__HttpBaseUrl" = "http://127.0.0.1:25224/"
        "Gateway__FieldRoutes__1__TcpPort" = "25225"
    }
    Start-ServerProcess "npc-world-2" "NPCServer/NPCServer.csproj" "NPCServer/bin/Debug/net10.0/NPCServer.dll" @{
        "Urls" = "http://127.0.0.1:25231"
        "ServiceIdentity__ServiceId" = "npc-world-2"
        "ServiceIdentity__WorldId" = "2"
        "ServiceIdentity__InstanceName" = "npc-world-2"
        "NPC__WorldId" = "2"
        "NPC__DbWorkerUrl" = "http://127.0.0.1:25214/"
        "NPC__FieldRoutes__0__Url" = "http://127.0.0.1:25222/"
        "NPC__FieldRoutes__1__Url" = "http://127.0.0.1:25224/"
    }

    New-Item -ItemType Directory -Force -Path (Split-Path $pidFile) | Out-Null
    $processes | ConvertTo-Json | Set-Content -LiteralPath $pidFile -Encoding utf8
    Write-Host "Local server processes started. PID record: $pidFile"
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

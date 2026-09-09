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

    # 서버가 /health/ready로 준비를 알릴 때까지 기다린다(M03).
    # 뒤 서버는 앞 서버를 의존성으로 삼으므로(Field는 DBWorker, Gateway는 Field 링크) 순서대로 확인해야 한다.
    # 준비가 영영 오지 않는 경우(의존성 미기동)가 있으므로 반드시 시한을 둔다. 시한을 넘기면 던지고, 바깥 catch가 띄운 프로세스를 정리한다.
    function Wait-ServerReady {
        param([string]$ServerName, [System.Diagnostics.Process]$Process, [string]$ReadyUrl, [int]$TimeoutSeconds = 60)

        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        while ((Get-Date) -lt $deadline) {
            if ($Process.HasExited) {
                throw "$ServerName exited during startup (exit code $($Process.ExitCode)). See $logDirectory\$ServerName.stderr.log"
            }

            try {
                # 준비되지 않은 서버는 503을 돌려주고 PowerShell 5.1은 그것을 예외로 던진다. 그래서 판정은 try 안에서만 한다.
                $response = Invoke-WebRequest -Uri $ReadyUrl -UseBasicParsing -TimeoutSec 2
                if ($response.StatusCode -eq 200) {
                    Write-Host "$ServerName is ready."
                    return
                }
            }
            catch {
                # 기동 중에는 접속 거부와 503이 정상이다. 시한 안에서는 계속 다시 묻는다.
            }

            Start-Sleep -Milliseconds 500
        }

        throw "$ServerName did not become ready within $TimeoutSeconds seconds: $ReadyUrl"
    }

    function Start-ServerProcess {
        param([string]$ServerName, [string]$ProjectPath, [string]$AssemblyPath, [string]$ReadyUrl, [hashtable]$Overrides = @{})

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
            Wait-ServerReady -ServerName $ServerName -Process $process -ReadyUrl $ReadyUrl
        }
        finally {
            foreach ($environmentName in $Overrides.Keys) {
                [Environment]::SetEnvironmentVariable($environmentName, $previous[$environmentName], "Process")
            }
        }
    }

    # 준비 확인 주소는 서비스 포트의 /health/ready다. 웹 호스트가 아닌 Gateway만 운영 리스너 포트(Gateway:Port + 1000)를 쓴다.
    Start-ServerProcess "login" "LoginServer/LoginServer.csproj" "LoginServer/bin/Debug/LoginServer.dll" "http://127.0.0.1:25211/health/ready"
    Start-ServerProcess "character-info" "CharacterInfoServer/CharacterInfoServer.csproj" "CharacterInfoServer/bin/Debug/net10.0/CharacterInfoServer.dll" "http://127.0.0.1:25212/health/ready"
    Start-ServerProcess "db-worker-world-1" "DBWorkerServer/DBWorkerServer.csproj" "DBWorkerServer/bin/Debug/net10.0/DBWorkerServer.dll" "http://127.0.0.1:25213/health/ready"
    Start-ServerProcess "field-world-1-map-1" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll" "http://127.0.0.1:25218/health/ready"
    # 프로세스별 설정은 스크립트가 아니라 appsettings.Map2.json이 갖는다. 환경 이름만 지정한다.
    Start-ServerProcess "field-world-1-map-2" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll" "http://127.0.0.1:25220/health/ready" @{
        "ASPNETCORE_ENVIRONMENT" = "Map2"
    }
    Start-ServerProcess "gateway-world-1" "GatewayServer/GatewayServer.csproj" "BinDebug/Gateway/GatewayServer.dll" "http://127.0.0.1:26215/health/ready"
    Start-ServerProcess "gateway-world-1-b" "GatewayServer/GatewayServer.csproj" "BinDebug/Gateway/GatewayServer.dll" "http://127.0.0.1:26216/health/ready" @{
        "ServiceIdentity__ServiceId" = "gateway-world-1-b"
        "ServiceIdentity__InstanceName" = "gateway-world-1-b"
        "Gateway__Port" = "25216"
    }
    Start-ServerProcess "npc-world-1" "NPCServer/NPCServer.csproj" "NPCServer/bin/Debug/net10.0/NPCServer.dll" "http://127.0.0.1:25230/health/ready"
    Start-ServerProcess "db-worker-world-2" "DBWorkerServer/DBWorkerServer.csproj" "DBWorkerServer/bin/Debug/net10.0/DBWorkerServer.dll" "http://127.0.0.1:25214/health/ready" @{
        "Urls" = "http://127.0.0.1:25214"
        "ServiceIdentity__ServiceId" = "db-worker-world-2"
        "ServiceIdentity__WorldId" = "2"
        "ServiceIdentity__InstanceName" = "db-worker-world-2"
        "DBWorker__WorldId" = "2"
        "RelationalDatabase__Connections__Game" = "Data Source=game-world-2.db;Mode=ReadWrite;Foreign Keys=True"
    }
    Start-ServerProcess "field-world-2-map-1" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll" "http://127.0.0.1:25222/health/ready" @{
        "Urls" = "http://127.0.0.1:25222"
        "ServiceIdentity__ServiceId" = "field-world-2-map-1"
        "ServiceIdentity__WorldId" = "2"
        "ServiceIdentity__InstanceName" = "field-world-2-map-1"
        "Field__WorldId" = "2"
        "Field__DbWorkerUrl" = "http://127.0.0.1:25214/"
        "Field__GameTcpPort" = "25223"
        "Field__NpcServerUrl" = "http://127.0.0.1:25231/"
    }
    Start-ServerProcess "field-world-2-map-2" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll" "http://127.0.0.1:25224/health/ready" @{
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
    Start-ServerProcess "gateway-world-2" "GatewayServer/GatewayServer.csproj" "BinDebug/Gateway/GatewayServer.dll" "http://127.0.0.1:26217/health/ready" @{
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
    Start-ServerProcess "npc-world-2" "NPCServer/NPCServer.csproj" "NPCServer/bin/Debug/net10.0/NPCServer.dll" "http://127.0.0.1:25231/health/ready" @{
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

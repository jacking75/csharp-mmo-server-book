# 배포된 산출물을 띄운다.
#
# tools/local/Start-Servers.ps1 과 무엇이 다른가:
#   - bin/Debug 가 아니라 artifacts/publish 를 띄운다.
#   - 프로세스 목록과 프로세스별 차이가 스크립트가 아니라 deployment.json 에 있다.
#   - 설정은 환경변수로만 들어간다(12-factor). 비밀 값은 배포 머신의 환경변수에서 읽는다.
#
# 필요한 환경변수:
#   MMORPG_REDIS, MMORPG_DATA_DIR
#   MMORPG_DB_PROVIDER (Sqlite|MySql|PostgreSql), MMORPG_DB_ACCOUNT, MMORPG_DB_MASTER, MMORPG_DB_GAME_WORLD_1, MMORPG_DB_LOG
#                            — DB 종류와 논리 DB별 연결 문자열. 빠지면 앱이 SQLite 기본값으로 뜨므로 이 스크립트가 멈춘다.
#   MMORPG_INTERNAL_TLS_CERT, MMORPG_INTERNAL_TLS_CERT_PASSWORD, MMORPG_INTERNAL_TLS_THUMBPRINT
#                            — Gateway<->Field 링크 TLS. 빠지면 평문으로 뜨므로 이 스크립트가 멈춘다.
#   MMORPG_ADVERTISE_HOST    — 다른 서비스가 이 머신을 부를 주소(등록소에 올라간다). 기본값 127.0.0.1 은 한 머신 밖에서 닿지 않는다.
#   MMORPG_DISCOVERY_REDIS   — 등록소가 쓸 Redis. 쉼표로 여러 대를 적으면 이중으로 쓴다.
#                              나누지 않을 것이면 MMORPG_REDIS 와 같은 값을 넣는다 —
#                              이 스크립트는 빈 값을 허용하지 않는다(빈 설정으로 뜬 서버가 더 위험하다).
#   MMORPG_SHUTDOWN_KEY_LOGIN, _CHARACTER_INFO, _DB_WORKER, _FIELD, _GATEWAY, _NPC
#                            — 배포·운영 도구가 종료 엔드포인트를 부를 때 쓰는 키(ops 쌍). 받는 서비스마다 다르다.
#                              한 서비스가 뚫려도 그 값으로 다른 서비스의 운영 경로를 부를 수 없게 하려는 것이다.
#   MMORPG_OPS_KEY           — 운영 API의 키
#   MMORPG_CLIENT_LINK_CERT, MMORPG_CLIENT_LINK_CERT_PASSWORD — 클라이언트 구간 암호화 인증서
#   MMORPG_LOGIN_CERT, MMORPG_LOGIN_CERT_PASSWORD, MMORPG_LOGIN_THUMBPRINT — Login HTTPS 인증서와 준비 확인용 지문
#   쌍별 내부 키 — 저장소에서 읽어 환경변수로 넣는다. 이름은 deployment.json 에 있다:
#     MMORPG_KEY_LOGIN_TO_CHARACTER_INFO, MMORPG_KEY_CHARACTER_INFO_TO_DB_WORKER,
#     MMORPG_KEY_GATEWAY_TO_DB_WORKER, MMORPG_KEY_GATEWAY_TO_FIELD,
#     MMORPG_KEY_FIELD_TO_DB_WORKER, MMORPG_KEY_NPC_TO_DB_WORKER
#   Redis 값 서명 키 — MMORPG_KEY_TICKET_SIGNING, MMORPG_KEY_OPS_BUS (Login·Gateway), MMORPG_KEY_GATEWAY_BUS (Gateway)
param(
    [string]$Manifest = "",
    [string]$PublishRoot = "",
    [string]$LogDirectory = "",
    [int]$ReadyTimeoutSeconds = 60
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if ([string]::IsNullOrWhiteSpace($Manifest)) { $Manifest = Join-Path $PSScriptRoot "deployment.json" }
if ([string]::IsNullOrWhiteSpace($PublishRoot)) { $PublishRoot = Join-Path $repositoryRoot "artifacts\publish" }
if ([string]::IsNullOrWhiteSpace($LogDirectory)) { $LogDirectory = Join-Path $repositoryRoot "artifacts\logs" }

$pidFile = Join-Path $PublishRoot "deployment-pids.json"
if (Test-Path -LiteralPath $pidFile) {
    throw "A deployment PID record already exists. Run Stop-Deployment.ps1 first: $pidFile"
}

$dotnetPath = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$deployment = Get-Content -LiteralPath $Manifest -Raw -Encoding utf8 | ConvertFrom-Json

# ${VAR} 를 배포 머신의 환경변수로 바꾼다. 값이 없으면 배포를 멈춘다 — 빈 키로 뜬 서버가 더 위험하다.
function Resolve-Value {
    param([string]$Value)
    [regex]::Replace($Value, '\$\{(\w+)\}', {
        param($match)
        $name = $match.Groups[1].Value
        $resolved = [Environment]::GetEnvironmentVariable($name)
        if ([string]::IsNullOrWhiteSpace($resolved)) { throw "Required environment variable is not set: $name" }
        $resolved
    })
}

function ConvertTo-Hashtable {
    param($Object)
    $result = @{}
    if ($null -eq $Object) { return $result }
    foreach ($property in $Object.PSObject.Properties) {
        $result[$property.Name] = Resolve-Value ([string]$property.Value)
    }
    return $result
}

$commonEnvironment = ConvertTo-Hashtable $deployment.Environment
if (@($deployment.Processes | Where-Object { $_.ReadyUrl -like "https://*" }).Count -gt 0) {
    if ([string]::IsNullOrWhiteSpace($env:MMORPG_LOGIN_THUMBPRINT)) {
        throw "Required environment variable is not set: MMORPG_LOGIN_THUMBPRINT"
    }
    . (Join-Path $repositoryRoot "tools\local\Use-PinnedCertificate.ps1") -Thumbprint $env:MMORPG_LOGIN_THUMBPRINT
}
New-Item -ItemType Directory -Force -Path $LogDirectory | Out-Null
$started = @()

# 프로세스 하나가 받을 환경변수: 공통 -> 서비스 -> 프로세스 순으로 덮어쓴다. 같은 이름이면 나중 것이 이긴다.
function Get-ProcessEnvironment {
    param($Process)
    $service = $deployment.Services.($Process.Service)
    $environment = $commonEnvironment.Clone()
    # 키는 그 서비스에 필요한 것만 받는다. 공통 환경에 두면 프로세스 하나가 뚫렸을 때 모든 키가 같이 샌다.
    foreach ($entry in (ConvertTo-Hashtable $service.Environment).GetEnumerator()) { $environment[$entry.Key] = $entry.Value }
    foreach ($entry in (ConvertTo-Hashtable $Process.Environment).GetEnumerator()) { $environment[$entry.Key] = $entry.Value }
    # 인스턴스 이름은 로그 파일 이름이 된다. 프로세스마다 달라야 로그가 한 파일에 뒤섞이지 않는다.
    if (-not $environment.ContainsKey("ServiceIdentity__ServiceId")) { $environment["ServiceIdentity__ServiceId"] = $Process.Name }
    return $environment
}

# manifest 린트. 앱의 기본값(SQLite, 평문 링크, 127.0.0.1 광고 주소)으로 조용히 뜨는 배포를 막는다.
# 아래 키는 서비스가 설정에서 읽는 것이다. 여기 없으면 manifest 에서 빠진 것이므로 하나도 띄우기 전에 멈춘다.
# (값이 비어 있는 경우는 Resolve-Value 가 이미 막는다.)
$requiredKeys = @{
    "login"     = @("RelationalDatabase__Provider", "RelationalDatabase__Connections__Account", "RelationalDatabase__Connections__Master", "RelationalDatabase__Connections__Log")
    "db-worker" = @("RelationalDatabase__Provider", "RelationalDatabase__Connections__Master", "RelationalDatabase__Connections__Game", "RelationalDatabase__Connections__Log", "DBWorker__AdvertiseHost")
    "field"     = @("InternalTls__CertificatePath", "InternalTls__CertificatePassword", "InternalTls__Thumbprint", "Field__AdvertiseHost")
    "gateway"   = @("InternalTls__CertificatePath", "InternalTls__CertificatePassword", "InternalTls__Thumbprint")
    "npc"       = @("NPC__AdvertiseHost")
}
$lintErrors = [System.Collections.Generic.List[string]]::new()
foreach ($process in $deployment.Processes) {
    if ($null -eq $deployment.Services.($process.Service)) { throw "Unknown service in manifest: $($process.Service)" }
    $effective = Get-ProcessEnvironment $process
    foreach ($key in @($requiredKeys[$process.Service])) {
        if ($key -and -not $effective.ContainsKey($key)) { $lintErrors.Add("$($process.Name) needs $key") }
    }
}
if ($lintErrors.Count -gt 0) { throw "deployment.json is missing required settings (the app would start with its insecure/local default): $($lintErrors -join '; ')" }

function Wait-Ready {
    param([string]$Name, [System.Diagnostics.Process]$Process, [string]$ReadyUrl, [int]$TimeoutSeconds)

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ($Process.HasExited) {
            throw "$Name exited during startup (exit code $($Process.ExitCode)). See $LogDirectory\$Name.stderr.log"
        }
        try {
            $response = Invoke-WebRequest -Uri $ReadyUrl -UseBasicParsing -TimeoutSec 2
            if ($response.StatusCode -eq 200) { Write-Host "$Name is ready."; return }
        }
        catch {
            # 기동 중에는 접속 거부와 503이 정상이다.
        }
        Start-Sleep -Milliseconds 500
    }

    throw "$Name did not become ready within $TimeoutSeconds seconds: $ReadyUrl"
}

try {
    foreach ($process in $deployment.Processes) {
        $service = $deployment.Services.($process.Service)
        if ($null -eq $service) { throw "Unknown service in manifest: $($process.Service)" }
        $workingDirectory = Join-Path $PublishRoot $process.Service
        $assembly = Join-Path $workingDirectory $service.Assembly
        if (-not (Test-Path -LiteralPath $assembly)) { throw "Published assembly is missing: $assembly" }

        $environment = Get-ProcessEnvironment $process

        $previous = @{}
        foreach ($name in $environment.Keys) {
            $previous[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
            [Environment]::SetEnvironmentVariable($name, $environment[$name], "Process")
        }

        try {
            $handle = Start-Process -FilePath $dotnetPath -ArgumentList @($assembly) -WorkingDirectory $workingDirectory `
                -WindowStyle Hidden -PassThru `
                -RedirectStandardOutput (Join-Path $LogDirectory "$($process.Name).stdout.log") `
                -RedirectStandardError (Join-Path $LogDirectory "$($process.Name).stderr.log")
            # PowerShell 5.1 은 Handle 을 한 번 건드려 두지 않으면 종료 코드를 잃는다(Wait-Ready 의 오류 메시지가 빈칸이 된다).
            $null = $handle.Handle
            # 실행 파일 경로와 DLL 경로를 함께 남긴다. Stop-Deployment.ps1 이 PID 가 아직 이 서버의 것인지 확인하는 근거다.
            $started += [pscustomobject]@{
                Name = $process.Name
                ProcessId = $handle.Id
                ShutdownUrl = $process.ShutdownUrl
                Service = $process.Service
                ImagePath = $dotnetPath
                AssemblyPath = $assembly
            }
            Wait-Ready -Name $process.Name -Process $handle -ReadyUrl $process.ReadyUrl -TimeoutSeconds $ReadyTimeoutSeconds
        }
        finally {
            foreach ($name in $environment.Keys) {
                [Environment]::SetEnvironmentVariable($name, $previous[$name], "Process")
            }
        }
    }

    ConvertTo-Json -InputObject ([object[]]$started) -Depth 4 | Set-Content -LiteralPath $pidFile -Encoding utf8
    Write-Host "Deployment started. PID record: $pidFile"
}
catch {
    foreach ($entry in $started) { Stop-Process -Id $entry.ProcessId -ErrorAction SilentlyContinue }
    throw
}

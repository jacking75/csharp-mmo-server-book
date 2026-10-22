# 배포된 산출물을 띄운다.
#
# tools/local/Start-Servers.ps1 과 무엇이 다른가:
#   - bin/Debug 가 아니라 artifacts/publish 를 띄운다.
#   - 프로세스 목록과 프로세스별 차이가 스크립트가 아니라 deployment.json 에 있다.
#   - 설정은 환경변수로만 들어간다(12-factor). 비밀 값은 배포 머신의 환경변수에서 읽는다.
#
# 필요한 환경변수:
#   MMORPG_REDIS, MMORPG_DATA_DIR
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

$dotnetPath = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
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

        $environment = $commonEnvironment.Clone()
        # 키는 그 서비스에 필요한 것만 받는다. 공통 환경에 두면 프로세스 하나가 뚫렸을 때 모든 키가 같이 샌다.
        foreach ($entry in (ConvertTo-Hashtable $service.Environment).GetEnumerator()) {
            $environment[$entry.Key] = $entry.Value
        }
        foreach ($entry in (ConvertTo-Hashtable $process.Environment).GetEnumerator()) {
            $environment[$entry.Key] = $entry.Value
        }
        # 인스턴스 이름은 로그 파일 이름이 된다. 프로세스마다 달라야 로그가 한 파일에 뒤섞이지 않는다.
        if (-not $environment.ContainsKey("ServiceIdentity__ServiceId")) {
            $environment["ServiceIdentity__ServiceId"] = $process.Name
        }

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
            $started += [pscustomobject]@{
                Name = $process.Name
                ProcessId = $handle.Id
                ShutdownUrl = $process.ShutdownUrl
                Service = $process.Service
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

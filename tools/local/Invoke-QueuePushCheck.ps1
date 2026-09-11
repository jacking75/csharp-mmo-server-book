<#
.SYNOPSIS
    대기열 순번을 서버가 밀어 주는지 확인한다(P16).

.DESCRIPTION
    정원(`ClientAccess:WorldCapacity`)이 있어야 줄이 생기는데, 그 값은 기동할 때 정해진다.
    그래서 이미 떠 있는 서버들 옆에 <b>정원 1인 로그인 서버</b>를 한 대 더 띄우고 그쪽으로만 검사한다.
    Redis·DB·Gateway·Field 는 같은 것을 본다 — 줄의 진실은 Redis 에 있으므로 그래야 실제 상황과 같다.

    먼저 tools/local/Start-Servers.ps1 이 돌아 있어야 한다.
#>
param(
    [int]$Port = 25291
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$logDirectory = Join-Path $repositoryRoot ".local-data\server-logs"
$dotnetPath = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source

if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
    throw "Set MMORPG_INTERNAL_KEY to the value Start-Servers.ps1 used."
}
if (-not (Test-Path -LiteralPath (Join-Path $repositoryRoot ".local-data\server-pids.json"))) {
    throw "Local servers are not running. Run tools/local/Start-Servers.ps1 first."
}

$redisEndpoint = if ([string]::IsNullOrWhiteSpace($env:MMORPG_REDIS)) { "127.0.0.1:6379" } else { $env:MMORPG_REDIS }
$thumbprintFile = Join-Path $repositoryRoot ".local-data\certs\client-link.thumbprint"
$thumbprint = if (Test-Path -LiteralPath $thumbprintFile) { (Get-Content -LiteralPath $thumbprintFile -Raw).Trim() } else { "" }
$loginThumbprintFile = Join-Path $repositoryRoot ".local-data\certs\login.thumbprint"
$loginThumbprint = if (Test-Path -LiteralPath $loginThumbprintFile) { (Get-Content -LiteralPath $loginThumbprintFile -Raw).Trim() } else { "" }
if ([string]::IsNullOrWhiteSpace($loginThumbprint)) { throw "Login HTTPS thumbprint is missing. Run Start-Servers.ps1 first." }
& (Join-Path $PSScriptRoot "Use-PinnedCertificate.ps1") -Thumbprint $loginThumbprint

# 이미 떠 있는 서버들과 같은 키를 써야 CharacterInfo 를 부를 수 있다(P02).
$overrides = @{
    "RelationalDatabase__DataDirectory" = (Join-Path $repositoryRoot ".local-data\sqlite")
    "DbConfig__Redis" = $redisEndpoint
    "ServerAddress" = "https://127.0.0.1:$Port"
    "LoginTls__CertificatePath" = (Join-Path $repositoryRoot ".local-data\certs\login-dev.pfx")
    "LoginTls__CertificatePassword" = "mmorpg-dev"
    "ServiceIdentity__ServiceId" = "login-queue-check"
    "ServiceIdentity__InstanceName" = "login-queue-check"
    # 정원 1 — 이 검사의 전부다. 한 명이 들어가 있으면 다음 사람은 줄을 선다.
    "ClientAccess__WorldCapacity" = "1"
    "RateLimit__AuthPermitPerMinute" = "20000"
    "RateLimit__GlobalPermitPerMinute" = "60000"
}
$internalKeyEnvironment = & (Join-Path $PSScriptRoot "Get-InternalKeyEnvironment.ps1") -BaseKey $env:MMORPG_INTERNAL_KEY
foreach ($name in $internalKeyEnvironment.Keys) { $overrides[$name] = $internalKeyEnvironment[$name] }

$previous = @{}
foreach ($name in $overrides.Keys) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
    [Environment]::SetEnvironmentVariable($name, $overrides[$name], "Process")
}

$process = $null
try {
    New-Item -ItemType Directory -Force -Path $logDirectory | Out-Null
    $assembly = Join-Path $repositoryRoot "LoginServer\bin\Debug\net10.0\LoginServer.dll"
    if (-not (Test-Path -LiteralPath $assembly)) { throw "Build output is missing: $assembly" }
    $process = Start-Process -FilePath $dotnetPath -ArgumentList @($assembly) `
        -WorkingDirectory (Join-Path $repositoryRoot "LoginServer") -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $logDirectory "login-queue-check.stdout.log") `
        -RedirectStandardError (Join-Path $logDirectory "login-queue-check.stderr.log") -PassThru

    $deadline = (Get-Date).AddSeconds(60)
    $ready = $false
    while ((Get-Date) -lt $deadline -and -not $ready) {
        if ($process.HasExited) { throw "The capacity-limited login server exited during startup (exit code $($process.ExitCode))." }
        try {
            if ((Invoke-WebRequest -Uri "https://127.0.0.1:$Port/health/ready" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready = $true }
        }
        catch { }
        if (-not $ready) { Start-Sleep -Milliseconds 500 }
    }
    if (-not $ready) { throw "The capacity-limited login server did not become ready." }
    Write-Host "Capacity-limited login server is ready on port $Port."

    dotnet (Join-Path $repositoryRoot "tests\EndToEndChecks\bin\Debug\net10.0\EndToEndChecks.dll") `
        --queue-push --login-url "https://127.0.0.1:$Port/" --login-thumbprint $loginThumbprint --gateway-thumbprint $thumbprint
    if ($LASTEXITCODE -ne 0) { throw "Queue position push check failed." }
}
finally {
    if ($process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
    }
    foreach ($name in $overrides.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], "Process")
    }
}

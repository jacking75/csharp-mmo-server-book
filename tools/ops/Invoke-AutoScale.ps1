<#
.SYNOPSIS
    증설·축소 판단을 읽어 실제로 채널을 띄우고 내린다.

.DESCRIPTION
    서비스 디스커버리가 길을 열었고(Gateway 재시작 없이 Field 를 붙였다 뗀다), ScalingAdvisor 가 판단하는 쪽을 맡는다.
    이 스크립트는 그 판단을 <b>실행</b>하는 쪽이다 — 이 저장소에 오케스트레이터가 없으므로 그 자리를 대신한다.

    판단은 로그인 서버의 `/ops/scaling` 이 내놓는다. 여기서는 그것을 읽어 이렇게 움직인다.
      * ScaleOut — 그 맵의 다음 채널 번호로 Field 를 하나 더 띄운다. Gateway 는 등록소에서 알아서 배운다.
      * ScaleIn  — 그 Field 에 정상 종료를 건다. 비어 있는 채널만 고르므로 끊기는 사람이 없다.

    <b>기본은 미리보기다.</b> -Apply 를 주기 전에는 무엇을 할지 보여 주기만 한다 —
    자동 판단을 처음 켤 때 사람이 며칠 지켜보는 것이 정상적인 순서다.

    먼저 tools/local/Start-Servers.ps1 이 돌아 있어야 한다.
#>
param(
    [switch]$Apply,
    [string]$LoginUrl = "https://127.0.0.1:25211",
    [int]$WorldId = 1
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$localData = Join-Path $repositoryRoot ".local-data"
$logDirectory = Join-Path $localData "server-logs"
$dotnetPath = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source

if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
    throw "Set MMORPG_INTERNAL_KEY to the value Start-Servers.ps1 used."
}
$keyEnvironment = & (Join-Path $repositoryRoot "tools\local\Get-InternalKeyEnvironment.ps1") -BaseKey $env:MMORPG_INTERNAL_KEY
$redisEndpoint = if ([string]::IsNullOrWhiteSpace($env:MMORPG_REDIS)) { "127.0.0.1:6379" } else { $env:MMORPG_REDIS }

if ($LoginUrl.StartsWith("https://", [StringComparison]::OrdinalIgnoreCase)) {
    if ([string]::IsNullOrWhiteSpace($env:MMORPG_LOGIN_THUMBPRINT)) { throw "Set MMORPG_LOGIN_THUMBPRINT for the local Login HTTPS certificate." }
    . (Join-Path $repositoryRoot "tools\local\Use-PinnedCertificate.ps1") -Thumbprint $env:MMORPG_LOGIN_THUMBPRINT
}

$response = Invoke-RestMethod -Uri "$LoginUrl/ops/scaling" -Method Get -Headers @{
    "X-Ops-Key" = $keyEnvironment["Ops__ApiKey"]
    "X-Ops-Actor" = "autoscale"
}
$world = $response.worlds | Where-Object { $_.worldId -eq $WorldId }
if ($null -eq $world) {
    Write-Host "World $WorldId has no scaling decision yet. The watcher needs a few samples."
    return
}

foreach ($decision in $world.decisions) {
    Write-Host "map $($decision.mapId): $($decision.action) — $($decision.reason)"
    if ($decision.action -eq "None") { continue }
    if (-not $Apply) {
        Write-Host "  (미리보기다. 실제로 움직이려면 -Apply 를 준다.)"
        continue
    }

    if ($decision.action -eq "ScaleOut") {
        # 포트는 맵·채널에서 유도한다. 사람이 표를 관리하면 채널을 늘릴 때마다 그 표를 고쳐야 한다.
        $adminPort = 25300 + ($decision.mapId * 10) + $decision.channelId
        $gamePort = $adminPort + 100
        $serviceId = "field-world-$WorldId-map-$($decision.mapId)-ch$($decision.channelId)"
        $overrides = @{
            "RelationalDatabase__DataDirectory" = (Join-Path $localData "sqlite")
            "Urls" = "http://127.0.0.1:$adminPort"
            "ServiceIdentity__ServiceId" = $serviceId
            "ServiceIdentity__WorldId" = "$WorldId"
            "ServiceIdentity__InstanceName" = $serviceId
            "Field__WorldId" = "$WorldId"
            "Field__MapId" = "$($decision.mapId)"
            "Field__ServedMapIds__0" = "$($decision.mapId)"
            "Field__ChannelId" = "$($decision.channelId)"
            "Field__GameTcpPort" = "$gamePort"
            "Field__Redis" = $redisEndpoint
            "Discovery__Redis" = $redisEndpoint
            "InternalTls__CertificatePath" = (Join-Path $localData "certs\internal-dev.pfx")
            "InternalTls__CertificatePassword" = "mmorpg-dev"
            "InternalTls__Thumbprint" = (New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 ((Join-Path $localData "certs\internal-dev.pfx"), "mmorpg-dev")).Thumbprint
        }
        foreach ($name in $keyEnvironment.Keys) { $overrides[$name] = $keyEnvironment[$name] }
        foreach ($name in $overrides.Keys) { [Environment]::SetEnvironmentVariable($name, $overrides[$name], "Process") }

        $process = Start-Process -FilePath $dotnetPath -WindowStyle Hidden -PassThru `
            -ArgumentList @((Join-Path $repositoryRoot "FieldServer\bin\Debug\FieldServer.dll")) `
            -WorkingDirectory (Join-Path $repositoryRoot "FieldServer") `
            -RedirectStandardOutput (Join-Path $logDirectory "$serviceId.stdout.log") `
            -RedirectStandardError (Join-Path $logDirectory "$serviceId.stderr.log")
        Write-Host "  started $serviceId (pid $($process.Id), admin $adminPort, game $gamePort)"
        continue
    }

    if ($decision.action -eq "ScaleIn") {
        # 내릴 Field 의 관리 주소는 등록소가 알려 준 HttpBaseUrl 이지만, 여기서는 이름 규칙으로 되돌린다 —
        # 판단이 준 serviceId 가 곧 그 이름이다.
        $adminPort = 25300 + ($decision.mapId * 10) + $decision.channelId
        try {
            Invoke-WebRequest -Uri "http://127.0.0.1:$adminPort/internal/shutdown" -Method Post -UseBasicParsing -TimeoutSec 5 `
                -Headers @{ "X-Internal-Key" = $keyEnvironment["Field__InternalKeys__ops"]; "X-Internal-Caller" = "ops" } | Out-Null
            Write-Host "  drained $($decision.serviceId) (admin $adminPort)"
        }
        catch {
            Write-Warning "  could not drain $($decision.serviceId): $($_.Exception.Message)"
        }
    }
}

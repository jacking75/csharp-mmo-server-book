<#
.SYNOPSIS
    docs/production-gap.md 에서 "구현됨"으로 적은 운영 기능을 실행 중인 서버로 한 번에 검증한다.

.DESCRIPTION
    서버를 띄우고, 실행 중이어야만 확인할 수 있는 것들을 순서대로 돌린 뒤 내린다.
    순서에 뜻이 있다 — 뒤의 검사가 앞의 검사가 만든 상태(접속 집합, 채널 배치)를 쓴다.

      1. 단위·통합 검사 (쌍별 내부 키 꾸러미, 인스턴스 자리 반납)
      2. 종단 검사 (암호화된 클라이언트 연결, 게임 내 채널 변경, 그리고 기존 검사 전부)
      3. 평문 접속 거절 (키 교환 없이 붙으면 끊긴다)
      4. 대기열 순번 밀어 주기
      5. Gateway 무중단 교체

    부하 시험은 25분이 걸리므로 여기에 넣지 않는다 — docs/performance-baseline.md 의 명령을 따로 쓴다.
#>
param(
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$started = $false

if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
    $env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
}

Push-Location $repositoryRoot
try {
    if (-not $SkipBuild) {
        & (Join-Path $PSScriptRoot "Run-Checks.ps1") -SkipRestore
    }

    & (Join-Path $PSScriptRoot "Start-Servers.ps1") -SkipChecks
    $started = $true

    $thumbprint = (Get-Content -LiteralPath (Join-Path $repositoryRoot ".local-data\certs\client-link.thumbprint") -Raw).Trim()
    $loginThumbprint = (Get-Content -LiteralPath (Join-Path $repositoryRoot ".local-data\certs\login.thumbprint") -Raw).Trim()
    $env:MMORPG_OPS_KEY = (& (Join-Path $PSScriptRoot "Get-InternalKeyEnvironment.ps1") -BaseKey $env:MMORPG_INTERNAL_KEY)["Ops__ApiKey"]
    $checks = Join-Path $repositoryRoot "tests\EndToEndChecks\bin\Debug\net10.0\EndToEndChecks.dll"

    Write-Host "`n=== End-to-end checks over the encrypted client link ==="
    dotnet $checks --gateway-thumbprint $thumbprint --login-thumbprint $loginThumbprint --log-db (Join-Path $repositoryRoot ".local-data\sqlite\log.db")
    if ($LASTEXITCODE -ne 0) { throw "End-to-end checks failed." }

    Write-Host "`n=== A plaintext client must be refused ==="
    # 여기서는 <b>실패가 정상</b>이다. 네이티브 명령의 stderr 는 ErrorActionPreference=Stop 아래에서
    # 그 자체로 예외가 되므로, 이 한 번만 preference 를 낮추고 종료 코드로만 판정한다.
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try { & dotnet $checks *> $null } catch { }
    $ErrorActionPreference = $previousPreference
    if ($LASTEXITCODE -eq 0) { throw "The Gateway accepted a client that skipped the secure handshake." }
    Write-Host "The Gateway refused the plaintext client, as it must."

    Write-Host "`n=== A plaintext Login request must be refused ==="
    $ErrorActionPreference = "Continue"
    $loginPlaintextAccepted = $false
    try {
        $response = Invoke-WebRequest -Uri "http://127.0.0.1:25211/health/ready" -UseBasicParsing -TimeoutSec 2
        $loginPlaintextAccepted = $response.StatusCode -eq 200
    }
    catch { }
    $ErrorActionPreference = $previousPreference
    if ($loginPlaintextAccepted) { throw "Login accepted a plaintext HTTP request on its HTTPS port." }
    Write-Host "Login refused the plaintext HTTP request, as it must."

    Write-Host "`n=== Queue position push ==="
    & (Join-Path $PSScriptRoot "Invoke-QueuePushCheck.ps1")

    Write-Host "`n=== Gateway handover ==="
    & (Join-Path $PSScriptRoot "Invoke-GatewayHandoverCheck.ps1")

    Write-Host "`nAll production-gap checks passed."
}
finally {
    if ($started) {
        & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -StrictDrain
    }
    Pop-Location
}

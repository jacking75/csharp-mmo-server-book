$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$started = $false

if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
    $env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
}

try {
    & (Join-Path $PSScriptRoot "Start-Servers.ps1")
    $started = $true
    # 운영 API 키도 쌍별로 갈렸다(P02). 검사가 /ops 를 부르려면 그쪽 키를 써야 한다.
    $internalKeys = & (Join-Path $PSScriptRoot "Get-InternalKeyEnvironment.ps1") -BaseKey $env:MMORPG_INTERNAL_KEY
    $env:MMORPG_OPS_KEY = $internalKeys["Ops__ApiKey"]
    $env:MMORPG_OPS_INTERNAL_KEY = $internalKeys["DBWorker__InternalKeys__ops"]
    # 검증도 실제 클라이언트와 같은 경로로 붙는다(P01). Start-Servers 가 만든 지문을 그대로 쓴다.
    dotnet (Join-Path $repositoryRoot "tests\EndToEndChecks\bin\Debug\net10.0\EndToEndChecks.dll") --gateway-thumbprint $env:MMORPG_GATEWAY_THUMBPRINT --login-thumbprint $env:MMORPG_LOGIN_THUMBPRINT --log-db (Join-Path $repositoryRoot ".local-data\sqlite\log.db")
    if ($LASTEXITCODE -ne 0) { throw "End-to-end checks failed." }
}
finally {
    if ($started) {
        & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -StrictDrain
    }
}

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$started = $false

if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
    $env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
}

try {
    & (Join-Path $PSScriptRoot "Start-Servers.ps1")
    $started = $true
    dotnet (Join-Path $repositoryRoot "tests\EndToEndChecks\bin\Debug\net10.0\EndToEndChecks.dll")
    if ($LASTEXITCODE -ne 0) { throw "End-to-end checks failed." }
}
finally {
    if ($started) {
        & (Join-Path $PSScriptRoot "Stop-Servers.ps1")
    }
}

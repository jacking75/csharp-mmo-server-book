param(
    [switch]$SkipChecks
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$started = $false
$ticketFiles = @()

if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
    $env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
}

function New-WorldTwoTicket {
    $ticketFile = Join-Path $repositoryRoot ".local-data\t25-$([Guid]::NewGuid().ToString('N')).json"
    $script:ticketFiles += $ticketFile
    dotnet (Join-Path $repositoryRoot "tests\EndToEndChecks\bin\Debug\net10.0\EndToEndChecks.dll") --world2-ticket-file $ticketFile --gateway-port 25217
    if ($LASTEXITCODE -ne 0) { throw "World 2 entry check failed." }
    return Get-Content -LiteralPath $ticketFile -Raw | ConvertFrom-Json
}

function Invoke-WorldTwoPreparedTicket([object]$ticket) {
    dotnet (Join-Path $repositoryRoot "tests\EndToEndChecks\bin\Debug\net10.0\EndToEndChecks.dll") --ticket $ticket.Ticket --account-id $ticket.AccountId --gateway-port 25217
    if ($LASTEXITCODE -ne 0) { throw "World 2 prepared ticket check failed." }
}

try {
    if (-not $SkipChecks) {
        & (Join-Path $PSScriptRoot "Run-Checks.ps1") -SkipRestore
    }
    & (Join-Path $PSScriptRoot "Start-Servers.ps1") -SkipChecks
    $started = $true

    $fieldIsolationTicket = New-WorldTwoTicket
    & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -Name "field-world-1-map-1" -StrictDrain
    Invoke-WorldTwoPreparedTicket $fieldIsolationTicket

    $dbWorkerIsolationTicket = New-WorldTwoTicket
    & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -Name "db-worker-world-1" -StrictDrain
    Invoke-WorldTwoPreparedTicket $dbWorkerIsolationTicket
    Write-Host "T25 world isolation checks passed."
}
finally {
    if ($started) {
        & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -StrictDrain
    }
    foreach ($ticketFile in $ticketFiles) {
        Remove-Item -LiteralPath $ticketFile -Force -ErrorAction SilentlyContinue
    }
}

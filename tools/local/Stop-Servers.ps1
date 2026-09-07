param(
    [string[]]$Name
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$pidFile = Join-Path $repositoryRoot ".local-data\server-pids.json"

if (-not (Test-Path -LiteralPath $pidFile)) {
    Write-Host "No local server PID record exists."
    return
}

$pidRecords = Get-Content -LiteralPath $pidFile -Raw | ConvertFrom-Json
if ($pidRecords.PSObject.Properties.Name -contains "value" -and $pidRecords.PSObject.Properties.Name -contains "Count") {
    $pidRecords = $pidRecords.value
}

$allRecords = @($pidRecords)
$records = @($allRecords | Where-Object { $null -eq $Name -or $Name.Count -eq 0 -or $_.Name -in $Name })
$remainingRecords = @($allRecords | Where-Object { $null -ne $Name -and $Name.Count -gt 0 -and $_.Name -notin $Name })
if ($null -ne $Name -and $Name.Count -gt 0 -and $records.Count -eq 0) {
    throw "No recorded local server matches: $($Name -join ', ')."
}
$stoppedCount = 0
foreach ($record in @($records)) {
    $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
    $processInfo = Get-CimInstance Win32_Process -Filter "ProcessId = $($record.ProcessId)" -ErrorAction SilentlyContinue
    if ($null -eq $process -or $null -eq $processInfo) { continue }

    $matchesImage = [string]::Equals($process.Path, $record.ImagePath, [StringComparison]::OrdinalIgnoreCase)
    $matchesAssembly = $record.AssemblyPath -and $processInfo.CommandLine.IndexOf([string]$record.AssemblyPath, [StringComparison]::OrdinalIgnoreCase) -ge 0
    if ($matchesImage -and $matchesAssembly) {
        Stop-Process -Id $record.ProcessId
        if (-not $process.WaitForExit(5000)) {
            throw "PID $($record.ProcessId) did not stop within five seconds."
        }
        $stoppedCount++
    }
    else {
        Write-Warning "Skipped $($record.Name) PID $($record.ProcessId): image match=$matchesImage, assembly match=$matchesAssembly."
    }
}

if ($remainingRecords.Count -eq 0) {
    Remove-Item -LiteralPath $pidFile
}
else {
    ConvertTo-Json -InputObject ([object[]]$remainingRecords) | Set-Content -LiteralPath $pidFile -Encoding utf8
}

Write-Host "Stopped $stoppedCount recorded local server processes."

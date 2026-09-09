# 복구 훈련(O04). 백업 -> 손상 -> 복구 -> 검증 -> 서비스 재개를 실제로 한 번 한다.
#
# 훈련하지 않은 복구 절차는 절차가 아니다. 이 스크립트는 그 사실을 강제한다 —
# 실행하면 진짜로 DB를 손상시키고, 진짜로 되돌리고, 되돌아왔는지 행 수로 확인한다.
# 소요 시간은 마지막에 표로 남긴다. 그 숫자가 곧 RTO(복구 목표 시간)의 근거다.
#
# 기본값은 로컬 SQLite 개발 DB다. 서비스가 떠 있으면 먼저 멈춘다.
param(
    [string]$DataDirectory = "",
    [string]$BackupRoot = "",
    [string[]]$Databases = @("account", "master", "game-world-1", "game-world-2", "log")
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if ([string]::IsNullOrWhiteSpace($DataDirectory)) { $DataDirectory = Join-Path $repositoryRoot ".local-data\sqlite" }
if ([string]::IsNullOrWhiteSpace($BackupRoot)) { $BackupRoot = Join-Path $repositoryRoot ".local-data\backups" }

$pidFile = Join-Path $repositoryRoot ".local-data\server-pids.json"
if (Test-Path -LiteralPath $pidFile) {
    throw "서버가 떠 있는 상태로는 복구할 수 없다. tools/local/Stop-Servers.ps1 을 먼저 실행한다."
}

$sqliteTool = Join-Path $repositoryRoot "tools\DatabaseBackup\bin\Debug\net10.0\DatabaseBackup.dll"
if (-not (Test-Path -LiteralPath $sqliteTool)) {
    throw "DatabaseBackup build output is missing. Run: dotnet build tools/DatabaseBackup/DatabaseBackup.csproj"
}

function Get-RowCount {
    param([string]$Database, [string]$Table)
    $path = Join-Path (Resolve-Path $DataDirectory).Path "$Database.db"
    $value = dotnet $sqliteTool --count --source $path --table $Table
    if ($LASTEXITCODE -ne 0) { throw "Row count failed: $Database.$Table" }
    return [int]$value
}

# 훈련의 판정 기준. 복구 뒤 이 값들이 백업 시점과 같아야 한다.
$probes = @(
    @{ Database = "account";      Table = "Account" }
    @{ Database = "master";       Table = "Item" }
    @{ Database = "game-world-1"; Table = "Character" }
)

Write-Host "=== 1. 백업 ==="
$backupStart = Get-Date
& (Join-Path $PSScriptRoot "Backup-Database.ps1") -Provider Sqlite -DataDirectory $DataDirectory -BackupRoot $BackupRoot -Databases $Databases -Label "drill"
$backupSeconds = [math]::Round(((Get-Date) - $backupStart).TotalSeconds, 2)
$backup = Get-ChildItem -LiteralPath $BackupRoot -Directory | Sort-Object Name | Select-Object -Last 1

$before = @{}
foreach ($probe in $probes) { $before["$($probe.Database).$($probe.Table)"] = Get-RowCount -Database $probe.Database -Table $probe.Table }
Write-Host "백업 시점 행 수: $(($before.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ', ')"

Write-Host ""
Write-Host "=== 2. 손상 (실제로 망가뜨린다) ==="
$damaged = Join-Path (Resolve-Path $DataDirectory).Path "game-world-1.db"
foreach ($suffix in @("", "-wal", "-shm")) {
    $side = "$damaged$suffix"
    if (Test-Path -LiteralPath $side) { Remove-Item -LiteralPath $side -Force }
}
# 파일 자리에 쓰레기를 남긴다. "파일이 없다"보다 "열리지 않는다"가 실제 사고에 가깝다.
[System.IO.File]::WriteAllBytes($damaged, [byte[]](1..64))
Write-Host "game-world-1.db 를 손상시켰다."

$readable = $true
try { Get-RowCount -Database "game-world-1" -Table "Character" | Out-Null }
catch { $readable = $false }
if ($readable) { throw "손상이 반영되지 않았다. 훈련을 신뢰할 수 없다." }
Write-Host "확인: 손상된 DB는 더 이상 읽히지 않는다."

Write-Host ""
Write-Host "=== 3. 복구 ==="
$restoreStart = Get-Date
& (Join-Path $PSScriptRoot "Restore-Database.ps1") -BackupPath $backup.FullName -DataDirectory $DataDirectory
$restoreSeconds = [math]::Round(((Get-Date) - $restoreStart).TotalSeconds, 2)

Write-Host ""
Write-Host "=== 4. 검증 ==="
$failures = @()
foreach ($probe in $probes) {
    $key = "$($probe.Database).$($probe.Table)"
    $after = Get-RowCount -Database $probe.Database -Table $probe.Table
    if ($after -ne $before[$key]) { $failures += "${key}: $($before[$key]) -> $after" }
    else { Write-Host "$key = $after (일치)" }
}
if ($failures.Count -gt 0) { throw "복구 검증 실패: $($failures -join '; ')" }

Write-Host ""
Write-Host "=== 5. 서비스 재개 ==="
Write-Host "tools/local/Start-Servers.ps1 로 다시 띄운다. 이 스크립트는 여기서 멈춘다 —"
Write-Host "기동은 사람이 확인하고 시작하는 것이 맞다."

Write-Host ""
Write-Host "=== 훈련 결과 ==="
Write-Host ("백업 : {0}s" -f $backupSeconds)
Write-Host ("복구 : {0}s" -f $restoreSeconds)
Write-Host ("합계 : {0}s (서비스 재개 제외)" -f ([math]::Round($backupSeconds + $restoreSeconds, 2)))
Write-Host ("백업 위치: {0}" -f $backup.FullName)

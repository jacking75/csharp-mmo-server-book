# 복구 훈련. 백업 -> (변조된 백업 거부 확인) -> 손상 -> 복구 -> 검증 -> 서비스 재개를 실제로 한 번 한다.
#
# 훈련하지 않은 복구 절차는 절차가 아니다. 이 스크립트는 그 사실을 강제한다 —
# 실행하면 진짜로 DB를 손상시키고, 진짜로 되돌리고, 되돌아왔는지 확인한다.
# 소요 시간은 마지막에 표로 남긴다. 그 숫자가 곧 RTO(복구 목표 시간)의 근거다.
#
# 판정은 행 수가 아니라 "내용"이다. 모든 DB의 모든 표에 대해 행 수와 행 내용의 SHA-256(지문)을 백업 시점에 떠 두고,
# 복구 뒤에 같은지 본다. 행 수만 보면 같은 개수의 다른 내용(엉뚱한 시점으로 되돌아간 복구)을 놓친다.
# 손상은 훈련 대상 DB 전부에 낸다 — 손상시키지 않은 파일의 값을 다시 세는 것은 검증이 아니다.
# 그리고 복구가 막아야 하는 것도 시험한다: 변조된 백업은 어떤 DB도 건드리기 전에 거부되어야 한다.
#
# 기본값은 로컬 SQLite 개발 DB다. 서비스가 떠 있으면 먼저 멈춘다.
# -Encrypt 를 주면 암호화된 백업으로 훈련한다(키는 환경변수 MMORPG_BACKUP_KEY).
param(
    [string]$DataDirectory = "",
    [string]$BackupRoot = "",
    [string[]]$Databases = @("account", "master", "game-world-1", "game-world-2", "log"),
    [switch]$Encrypt
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if ([string]::IsNullOrWhiteSpace($DataDirectory)) { $DataDirectory = Join-Path $repositoryRoot ".local-data\sqlite" }
if ([string]::IsNullOrWhiteSpace($BackupRoot)) { $BackupRoot = Join-Path $repositoryRoot ".local-data\backups" }

$pidFile = Join-Path $repositoryRoot ".local-data\server-pids.json"
if (Test-Path -LiteralPath $pidFile) {
    throw "서버가 떠 있는 상태로는 복구할 수 없다. tools/local/Stop-Servers.ps1 을 먼저 실행한다."
}

$tool = Join-Path $repositoryRoot "tools\DatabaseBackup\bin\Debug\net10.0\DatabaseBackup.dll"
if (-not (Test-Path -LiteralPath $tool)) {
    throw "DatabaseBackup build output is missing. Run: dotnet build tools/DatabaseBackup/DatabaseBackup.csproj"
}
$dataPath = (Resolve-Path $DataDirectory).Path

function Get-Fingerprint {
    param([string]$Database)
    $path = Join-Path $dataPath "$Database.db"
    $lines = @(dotnet $tool --fingerprint --source $path)
    if ($LASTEXITCODE -ne 0) { throw "Fingerprint failed: $Database" }
    return ($lines -join "`n")
}

function Test-Readable {
    param([string]$Database)
    # 손상된 DB에서는 도구가 stderr 로 오류를 쓴다. 그것이 스크립트를 멈추게 하지 않도록 이 호출만 오류를 값으로 받는다.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    dotnet $tool --integrity --source (Join-Path $dataPath "$Database.db") 2>$null | Out-Null
    $readable = ($LASTEXITCODE -eq 0)
    $ErrorActionPreference = $previous
    return $readable
}

Write-Host "=== 1. 백업 ==="
$backupStart = Get-Date
$backupArguments = @{ Provider = "Sqlite"; DataDirectory = $DataDirectory; BackupRoot = $BackupRoot; Databases = $Databases; Label = "drill" }
if ($Encrypt) { $backupArguments.Encrypt = $true }
& (Join-Path $PSScriptRoot "Backup-Database.ps1") @backupArguments
$backupSeconds = [math]::Round(((Get-Date) - $backupStart).TotalSeconds, 2)
$backup = Get-ChildItem -LiteralPath $BackupRoot -Directory | Where-Object { $_.Name -match '^\d{8}-\d{6}-drill$' } | Sort-Object Name | Select-Object -Last 1

$before = @{}
$emptyTables = 0
foreach ($database in $Databases) {
    if (-not (Test-Readable $database)) { throw "백업 시점에 이미 읽히지 않는 DB다: $database. 훈련을 시작할 수 없다." }
    $before[$database] = Get-Fingerprint $database
    $emptyTables += @($before[$database] -split "`n" | Where-Object { ($_ -split "`t")[1] -eq "0" }).Count
}
$tableCount = ($before.Values | ForEach-Object { @($_ -split "`n").Count } | Measure-Object -Sum).Sum
Write-Host "지문을 떴다: DB $($Databases.Count)개, 표 $tableCount 개 (그중 행이 없는 표 $emptyTables 개는 내용 판정에 기여하지 않는다)"

Write-Host ""
Write-Host "=== 2. 변조된 백업은 거부되어야 한다 ==="
# 백업 폴더를 복사해 첫 파일의 한 바이트를 바꾼 뒤 복구를 시도한다. 복구는 실패해야 하고, DB는 그대로여야 한다.
$tampered = Join-Path ([System.IO.Path]::GetTempPath()) ("mmorpg-tampered-" + [Guid]::NewGuid().ToString("N"))
Copy-Item -LiteralPath $backup.FullName -Destination $tampered -Recurse
try {
    $manifest = Get-Content -LiteralPath (Join-Path $tampered "manifest.json") -Raw -Encoding utf8 | ConvertFrom-Json
    $victim = Join-Path $tampered (@($manifest.Databases)[0].File)
    $bytes = [System.IO.File]::ReadAllBytes($victim)
    $bytes[$bytes.Length / 2] = $bytes[$bytes.Length / 2] -bxor 0xFF
    [System.IO.File]::WriteAllBytes($victim, $bytes)

    $rejected = $false
    try { & (Join-Path $PSScriptRoot "Restore-Database.ps1") -BackupPath $tampered -DataDirectory $DataDirectory -SkipPreRestoreSnapshot | Out-Null }
    catch { $rejected = $true; Write-Host "확인: 변조된 백업이 거부되었다 ($($_.Exception.Message))" }
    if (-not $rejected) { throw "변조된 백업이 복구되었다. 복구 절차를 신뢰할 수 없다." }
    foreach ($database in $Databases) {
        if ((Get-Fingerprint $database) -ne $before[$database]) { throw "거부된 복구가 DB를 바꿨다: $database" }
    }
    Write-Host "확인: 거부된 복구는 DB를 건드리지 않았다."
}
finally { Remove-Item -LiteralPath $tampered -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host ""
Write-Host "=== 3. 손상 (실제로 망가뜨린다) ==="
foreach ($database in $Databases) {
    $damaged = Join-Path $dataPath "$database.db"
    foreach ($suffix in @("", "-wal", "-shm")) {
        $side = "$damaged$suffix"
        if (Test-Path -LiteralPath $side) { Remove-Item -LiteralPath $side -Force }
    }
    # 파일 자리에 쓰레기를 남긴다. "파일이 없다"보다 "열리지 않는다"가 실제 사고에 가깝다.
    [System.IO.File]::WriteAllBytes($damaged, [byte[]](1..64))
    if (Test-Readable $database) { throw "손상이 반영되지 않았다: $database. 훈련을 신뢰할 수 없다." }
}
Write-Host "$($Databases.Count)개 DB를 모두 손상시켰고, 더 이상 읽히지 않는 것을 확인했다."

Write-Host ""
Write-Host "=== 4. 복구 ==="
$restoreStart = Get-Date
& (Join-Path $PSScriptRoot "Restore-Database.ps1") -BackupPath $backup.FullName -DataDirectory $DataDirectory
$restoreSeconds = [math]::Round(((Get-Date) - $restoreStart).TotalSeconds, 2)
# 복구 전 상태(손상된 파일)가 보관되었는지 본다 — 잘못된 복구를 되돌릴 근거가 남았는가.
$snapshot = Get-ChildItem -LiteralPath $BackupRoot -Directory | Where-Object { $_.Name -like "pre-restore-*" } | Sort-Object Name | Select-Object -Last 1
if ($null -eq $snapshot -or @(Get-ChildItem -LiteralPath $snapshot.FullName -Filter "*.db").Count -ne $Databases.Count) {
    throw "복구 전 상태가 보관되지 않았다."
}
Write-Host "확인: 복구 전 상태가 보관되었다: $($snapshot.FullName)"

Write-Host ""
Write-Host "=== 5. 검증 ==="
$failures = @()
foreach ($database in $Databases) {
    if (-not (Test-Readable $database)) { $failures += "${database}: 복구 뒤에도 읽히지 않는다"; continue }
    if ((Get-Fingerprint $database) -ne $before[$database]) { $failures += "${database}: 내용 지문이 백업 시점과 다르다" }
    else { Write-Host "$database : 모든 표의 행 수와 내용 지문이 일치" }
}
if ($failures.Count -gt 0) { throw "복구 검증 실패: $($failures -join '; ')" }

Write-Host ""
Write-Host "=== 6. 서비스 재개 ==="
Write-Host "tools/local/Start-Servers.ps1 로 다시 띄운다. 이 스크립트는 여기서 멈춘다 —"
Write-Host "기동은 사람이 확인하고 시작하는 것이 맞다."

Write-Host ""
Write-Host "=== 훈련 결과 ==="
Write-Host ("백업 : {0}s" -f $backupSeconds)
Write-Host ("복구 : {0}s" -f $restoreSeconds)
Write-Host ("합계 : {0}s (서비스 재개 제외)" -f ([math]::Round($backupSeconds + $restoreSeconds, 2)))
Write-Host ("백업 위치: {0}" -f $backup.FullName)

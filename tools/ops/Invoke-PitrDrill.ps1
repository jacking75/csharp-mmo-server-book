<#
.SYNOPSIS
    시점 복구(PITR) 훈련.

.DESCRIPTION
    예전 백업은 "그때의 사본 하나"였다. 그것으로는 <b>백업 이후에 생긴 사고</b>를 되돌릴 수 없다 —
    "30분 전 상태로" 같은 요청에 답할 수 있어야 백업이 제 몫을 한다.

    PITR 은 두 가지를 함께 둔다.
      * 기준 백업(base backup) — 어느 시점의 전체 사본.
      * WAL 보관(archive) — 그 뒤의 모든 변경 기록.
    복구는 "기준 백업을 펼치고 WAL 을 원하는 시각까지만 재생한다"이다.

    이 훈련은 그것을 실제로 한 번 수행한다.
      1. 원본을 세우고 WAL 보관을 켠다.
      2. 기준 백업을 뜬다.
      3. 자료 A 를 넣고 <b>목표 시각</b>을 기록한다.
      4. 자료 B 를 넣는다(이것이 "되돌리고 싶은 사고"다).
      5. 기준 백업으로 새 인스턴스를 만들고 목표 시각까지만 재생한다.
      6. A 만 있고 B 는 없어야 통과다.

    끝나면 만든 인스턴스와 보관 디렉터리를 모두 지운다.
#>
param(
    [string]$PostgreSqlBin = "",
    [int]$PrimaryPort = 55451,
    [int]$RestorePort = 55452,
    [int]$RowsBeforeTarget = 500,
    [int]$RowsAfterTarget = 500,

    # 훈련이 끝난 뒤에도 데이터 디렉터리와 WAL 보관을 남긴다. 실패를 들여다볼 때 쓴다.
    [switch]$KeepArtifacts
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$localData = [IO.Path]::GetFullPath((Join-Path $repositoryRoot ".local-data"))
$primaryData = Join-Path $localData "p07-primary"
$restoreData = Join-Path $localData "p07-restored"
$baseBackupDirectory = Join-Path $localData "p07-basebackup"
$walArchive = Join-Path $localData "p07-wal-archive"
$primaryLog = Join-Path $localData "p07-primary.log"
$restoreLog = Join-Path $localData "p07-restored.log"
# 변수 이름을 $baseBackup 으로 두면 안 된다 — PowerShell 은 변수 이름의 대소문자를 구분하지 않아
# 실행 파일 경로 $basebackup(pg_basebackup.exe)을 조용히 덮어쓴다.
New-Item -ItemType Directory -Force -Path $localData | Out-Null

if ([string]::IsNullOrWhiteSpace($PostgreSqlBin)) { $PostgreSqlBin = $env:MMORPG_POSTGRESQL_BIN }
if ([string]::IsNullOrWhiteSpace($PostgreSqlBin)) {
    $onPath = Get-Command postgres.exe -ErrorAction SilentlyContinue
    if ($onPath) { $PostgreSqlBin = Split-Path -Parent $onPath.Source }
}
if ([string]::IsNullOrWhiteSpace($PostgreSqlBin)) {
    foreach ($root in @($localData)) {
        $candidate = Get-ChildItem -LiteralPath $root -Directory -Filter "postgresql-*" -ErrorAction SilentlyContinue |
            ForEach-Object { Join-Path $_.FullName "pgsql\bin" } |
            Where-Object { Test-Path (Join-Path $_ "postgres.exe") } | Select-Object -First 1
        if ($candidate) { $PostgreSqlBin = $candidate; break }
    }
}
$initdb = Join-Path $PostgreSqlBin "initdb.exe"
$pgctl = Join-Path $PostgreSqlBin "pg_ctl.exe"
$postgres = Join-Path $PostgreSqlBin "postgres.exe"
$psql = Join-Path $PostgreSqlBin "psql.exe"
$basebackup = Join-Path $PostgreSqlBin "pg_basebackup.exe"
foreach ($executable in @($initdb, $pgctl, $postgres, $psql, $basebackup)) {
    if (-not (Test-Path -LiteralPath $executable)) { throw "Required PostgreSQL executable is missing: $executable" }
}

function Invoke-Sql([int]$Port, [string]$Database, [string]$Sql) {
    $output = & $psql --host=127.0.0.1 "--port=$Port" --username=postgres --dbname=$Database --no-align --tuples-only --command=$Sql
    if ($LASTEXITCODE -ne 0) { throw "psql failed on port ${Port}: $Sql" }
    return ($output | Out-String).Trim()
}

# postgres.exe 를 직접 띄우고 포트가 열릴 때까지 기다린다.
#
# pg_ctl 을 거치지 않는 이유는 Windows 의 핸들 상속 때문이다 — pg_ctl 이 띄운 postgres.exe 가
# 이 쉘의 출력 핸들을 물려받으면, pg_ctl 이 끝난 뒤에도 PowerShell 이 그 핸들이 닫히기를
# 기다리며 영영 멈춘다. 서버를 직접 띄우고 기다리지 않으면 그 함정 자체가 없다.
# 로컬 서버 기동 스크립트(tools/local/Invoke-DatabaseProviderChecks.ps1)가 MySQL 에 쓰는 방식과 같다.
function Start-Instance([string]$DataDirectory, [string]$LogPath, [int]$Port) {
    $process = Start-Process -FilePath $postgres -WindowStyle Hidden -PassThru `
        -ArgumentList @("-D", $DataDirectory, "-p", $Port, "-h", "127.0.0.1") `
        -RedirectStandardError $LogPath
    for ($attempt = 0; $attempt -lt 120; $attempt++) {
        if ($process.HasExited) { throw "PostgreSQL exited during startup ($DataDirectory). See $LogPath" }
        if (Test-NetConnection -ComputerName "127.0.0.1" -Port $Port -InformationLevel Quiet -WarningAction SilentlyContinue) { Wait-Ready $Port; return }
        Start-Sleep -Milliseconds 250
    }
    throw "PostgreSQL did not open port $Port ($DataDirectory). See $LogPath"
}

function Wait-Ready([int]$Port) {
    # 포트가 열려도 대기 서버는 잠시 "starting up" 으로 접속을 거절한다. 답할 때까지 기다린다.
    # 그동안의 거절은 정상이므로, 여기서만 preference 를 낮춰 stderr 한 줄이 예외가 되지 않게 한다.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        for ($attempt = 0; $attempt -lt 240; $attempt++) {
            & $psql --host=127.0.0.1 "--port=$Port" --username=postgres --dbname=postgres --no-align --tuples-only --command="SELECT 1;" *> $null
            if ($LASTEXITCODE -eq 0) { return }
            Start-Sleep -Milliseconds 250
        }
    }
    finally { $ErrorActionPreference = $previous }
    throw "PostgreSQL on port $Port never accepted a connection."
}

function Stop-Instance([string]$DataDirectory) {
    if (Test-Path -LiteralPath (Join-Path $DataDirectory "postmaster.pid")) {
        & $pgctl stop "--pgdata=$DataDirectory" -m fast --wait 2>&1 | Out-Null
    }
}

$startedAt = Get-Date
try {
    Stop-Instance $primaryData
    Stop-Instance $restoreData
    foreach ($path in @($primaryData, $restoreData, $baseBackupDirectory, $walArchive)) {
        Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue
    }
    New-Item -ItemType Directory -Force -Path $walArchive | Out-Null

    Write-Host "=== 1. 원본 기동 ==="
    & $initdb "--pgdata=$primaryData" --username=postgres --auth=trust --encoding=UTF8 --locale=C | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "initdb failed." }
    # WAL 을 보관해 두는 것이 시점 복구의 전제다. 기준 백업 이후의 변경 기록이 없으면
    # "그 시각까지만 재생한다"가 성립하지 않는다.
    #
    # 여기서는 그 보관을 archive_command 대신 스크립트가 한다. Windows 의 archive_command 에는
    # 함정이 하나 있다 — %p 가 `pg_wal/000000010000000000000003` 처럼 슬래시 경로로 들어오고,
    # cmd 의 copy 는 그 안의 `/0` 을 옵션으로 읽어 성공했다고 보고하면서 아무 데도 남기지 않는다.
    # 상용에서는 이 자리를 pgBackRest·WAL-G 같은 도구가 맡는다. 재생 쪽(restore_command)은 그대로다.
    Add-Content -LiteralPath (Join-Path $primaryData "postgresql.conf") -Encoding ascii -Value @"

wal_level = replica
wal_keep_size = 256MB
"@
    Start-Instance $primaryData $primaryLog $PrimaryPort
    Invoke-Sql $PrimaryPort "postgres" "CREATE DATABASE p07_game;" | Out-Null
    Invoke-Sql $PrimaryPort "p07_game" 'CREATE TABLE "GameEvent" ("EventId" BIGSERIAL PRIMARY KEY, "Detail" TEXT NOT NULL);' | Out-Null

    Write-Host "=== 2. 기준 백업 ==="
    $backupStart = Get-Date
    & $basebackup "--pgdata=$baseBackupDirectory" --host=127.0.0.1 "--port=$PrimaryPort" --username=postgres --wal-method=stream --checkpoint=fast
    if ($LASTEXITCODE -ne 0) { throw "pg_basebackup failed." }
    $backupSeconds = [math]::Round(((Get-Date) - $backupStart).TotalSeconds, 2)

    Write-Host "=== 3. 목표 시각 이전의 자료 $RowsBeforeTarget 행 ==="
    Invoke-Sql $PrimaryPort "p07_game" "INSERT INTO ""GameEvent"" (""Detail"") SELECT 'before' FROM generate_series(1, $RowsBeforeTarget);" | Out-Null
    # 목표 시각은 DB 자신의 시계로 읽는다. 스크립트의 시계와 DB 의 시계가 다르면 복구가 엉뚱한 지점에서 멈춘다.
    $targetTime = Invoke-Sql $PrimaryPort "p07_game" "SELECT now();"
    Write-Host "복구 목표 시각: $targetTime"
    Start-Sleep -Seconds 1

    Write-Host "=== 4. 목표 시각 이후의 자료 $RowsAfterTarget 행 (되돌릴 대상) ==="
    Invoke-Sql $PrimaryPort "p07_game" "INSERT INTO ""GameEvent"" (""Detail"") SELECT 'after' FROM generate_series(1, $RowsAfterTarget);" | Out-Null
    $totalRows = Invoke-Sql $PrimaryPort "p07_game" 'SELECT COUNT(*) FROM "GameEvent";'
    # 마지막 WAL 조각을 닫는다. 이것을 하지 않으면 마지막 변경이 아직 열린 조각 안에 있다.
    Invoke-Sql $PrimaryPort "postgres" "SELECT pg_switch_wal();" | Out-Null
    Start-Sleep -Seconds 1

    # 여기가 "보관"이다. 조각 파일만 모은다 — archive_status·summaries 는 디렉터리라 걸러진다.
    Get-ChildItem -LiteralPath (Join-Path $primaryData "pg_wal") -File | Copy-Item -Destination $walArchive -Force
    $archivedSegments = (Get-ChildItem -LiteralPath $walArchive -File | Measure-Object).Count
    if ($archivedSegments -eq 0) { throw "No WAL segments were archived; point-in-time recovery cannot work." }
    Write-Host "보관한 WAL 조각: $archivedSegments 개"

    Write-Host "=== 5. 기준 백업으로 목표 시각까지 복구 ==="
    $restoreStart = Get-Date
    Copy-Item -LiteralPath $baseBackupDirectory -Destination $restoreData -Recurse
    # recovery.signal 이 있으면 PostgreSQL 은 기동하면서 WAL 을 재생한다.
    # recovery_target_time 까지만 재생하고, 거기서 스스로 승격한다(promote).
    # 보관해 둔 WAL 조각을 복구본의 pg_wal 에 미리 펼쳐 둔다.
    #
    # restore_command 만으로도 원칙은 되지만, 그 명령의 목적지(%p)도 슬래시 경로라 cmd 의 copy 가
    # 가끔 그것을 놓친다. 보관이 같은 파일 시스템에 있을 때는 이렇게 펼쳐 두는 것이 사람이 손으로 하는
    # 복구 절차와도 같다. restore_command 는 그대로 둔다 — recovery.signal 이 있으면 PostgreSQL 이
    # 그 설정을 요구하고, 펼쳐 둔 것 너머를 찾을 때 실제로 그 명령을 쓴다.
    Get-ChildItem -LiteralPath $walArchive -File | Copy-Item -Destination (Join-Path $restoreData "pg_wal") -Force
    Add-Content -LiteralPath (Join-Path $restoreData "postgresql.conf") -Encoding ascii -Value @"

restore_command = 'copy "$walArchive\%f" "%p"'
recovery_target_time = '$targetTime'
recovery_target_action = 'promote'
"@
    New-Item -ItemType File -Force -Path (Join-Path $restoreData "recovery.signal") | Out-Null
    Start-Instance $restoreData $restoreLog $RestorePort

    # 승격이 끝날 때까지 기다린다. 재생 중에는 읽기만 되고 pg_is_in_recovery 가 t 다.
    for ($attempt = 0; $attempt -lt 120; $attempt++) {
        if ((Invoke-Sql $RestorePort "postgres" "SELECT pg_is_in_recovery();") -eq "f") { break }
        Start-Sleep -Milliseconds 500
    }
    $restoreSeconds = [math]::Round(((Get-Date) - $restoreStart).TotalSeconds, 2)

    Write-Host "=== 6. 검증 ==="
    $restoredBefore = [int](Invoke-Sql $RestorePort "p07_game" "SELECT COUNT(*) FROM ""GameEvent"" WHERE ""Detail"" = 'before';")
    $restoredAfter = [int](Invoke-Sql $RestorePort "p07_game" "SELECT COUNT(*) FROM ""GameEvent"" WHERE ""Detail"" = 'after';")
    if ($restoredBefore -ne $RowsBeforeTarget) { throw "복구본에 목표 시각 이전 자료가 $restoredBefore 행뿐이다($RowsBeforeTarget 이어야 한다)." }
    if ($restoredAfter -ne 0) { throw "복구본에 목표 시각 이후 자료가 $restoredAfter 행 남아 있다(0이어야 한다)." }

    Write-Host ""
    Write-Host "보관한 WAL 조각  : $archivedSegments 개"
    Write-Host "기준 백업        : $backupSeconds 초"
    Write-Host "시점 복구        : $restoreSeconds 초"
    Write-Host "원본             : $totalRows 행 (before $RowsBeforeTarget + after $RowsAfterTarget)"
    Write-Host "복구본           : before $restoredBefore 행, after $restoredAfter 행 — 목표 시각에서 정확히 멈췄다"
    Write-Host "전체 소요        : $([math]::Round(((Get-Date) - $startedAt).TotalSeconds, 2)) 초"
    Write-Host ""
    Write-Host "PITR 훈련 통과."
}
finally {
    Stop-Instance $restoreData
    Stop-Instance $primaryData
    if (-not $KeepArtifacts) {
        foreach ($path in @($restoreData, $primaryData, $baseBackupDirectory, $walArchive)) {
            Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

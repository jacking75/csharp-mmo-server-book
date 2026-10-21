<#
.SYNOPSIS
    읽기 복제본을 실제 복제 구성으로 세우고 지연을 잰다.

.DESCRIPTION
    예전에는 "연결 문자열이 원본과 복제본으로 갈라진다"까지만 확인했다. 그것은 배선 확인이지
    복제 확인이 아니다 — 복제가 실제로 얼마나 늦는지, 그 늦음이 어떤 질의를 깨는지는 재 봐야 안다.

    이 스크립트는 PostgreSQL 무설치판으로 원본 한 대와 스트리밍 복제 대기 서버 한 대를 세운 뒤
    셋을 잰다.

      1. 복제 지연 — 원본에 쓴 뒤 복제본이 그것을 재생하기까지 걸리는 시간.
      2. 쓰고 바로 읽기 — 재생을 잠깐 멈춰 지연을 인위적으로 만들고, 그때 방금 쓴 행이 보이는가.
      3. 기획 자료 질의 — 기동 중에 바뀌지 않는 자료는 복제본으로 읽어도 답이 같은가.

    2번이 이 태스크의 핵심이다. 그 숫자가 "왜 Game·Account 를 복제본으로 읽으면 안 되는가"의 근거이고,
    코드의 허용 목록(SharedPersistence/RelationalDatabaseOptions.cs)이 그 결론을 강제한다.

    쓰고 나면 두 인스턴스를 모두 내리고 데이터 디렉터리를 지운다.
#>
param(
    [string]$PostgreSqlBin = "",
    [int]$PrimaryPort = 55441,
    [int]$StandbyPort = 55442,
    [int]$Samples = 200
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$localData = [IO.Path]::GetFullPath((Join-Path $repositoryRoot ".local-data"))
$primaryData = Join-Path $localData "p05-primary"
$standbyData = Join-Path $localData "p05-standby"
$primaryLog = Join-Path $localData "p05-primary.log"
$standbyLog = Join-Path $localData "p05-standby.log"
New-Item -ItemType Directory -Force -Path $localData | Out-Null

# PostgreSQL 무설치판을 찾는다. Invoke-DatabaseProviderChecks.ps1 과 같은 순서다.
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

try {
    Stop-Instance $primaryData
    Stop-Instance $standbyData
    Remove-Item -LiteralPath $primaryData -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $standbyData -Recurse -Force -ErrorAction SilentlyContinue

    Write-Host "=== 1. 원본 기동 (port $PrimaryPort) ==="
    & $initdb "--pgdata=$primaryData" --username=postgres --auth=trust --encoding=UTF8 --locale=C | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "initdb failed for the primary." }
    # 스트리밍 복제에 필요한 최소 설정. wal_level=replica 가 없으면 대기 서버가 재생할 WAL 자체가 없다.
    Add-Content -LiteralPath (Join-Path $primaryData "postgresql.conf") -Value "`nwal_level = replica`nmax_wal_senders = 4`nwal_keep_size = 64MB`nhot_standby = on`n" -Encoding ascii
    Add-Content -LiteralPath (Join-Path $primaryData "pg_hba.conf") -Value "host replication postgres 127.0.0.1/32 trust`n" -Encoding ascii
    Start-Instance $primaryData $primaryLog $PrimaryPort

    # 이 프로젝트에서 복제본으로 읽는 것은 기획 자료(Master)뿐이다. 그 모양을 그대로 흉내 낸다.
    Invoke-Sql $PrimaryPort "postgres" "CREATE DATABASE p05_master;" | Out-Null
    # 한 줄에 한 문장씩 보낸다. 줄바꿈이 든 인자는 PowerShell 5.1 이 네이티브 명령에 넘기는 과정에서 갈릴 수 있다.
    Invoke-Sql $PrimaryPort "p05_master" 'CREATE TABLE "Item" ("Code" INTEGER PRIMARY KEY, "Name" TEXT NOT NULL);' | Out-Null
    Invoke-Sql $PrimaryPort "p05_master" 'INSERT INTO "Item" SELECT generate_series(1, 100), ''item'';' | Out-Null
    Invoke-Sql $PrimaryPort "p05_master" 'CREATE TABLE "Probe" ("Id" BIGSERIAL PRIMARY KEY, "WrittenAt" TIMESTAMPTZ NOT NULL DEFAULT clock_timestamp());' | Out-Null
    if ((Invoke-Sql $PrimaryPort "p05_master" "SELECT COUNT(*) FROM ""Item"";") -ne "100") { throw "Master sample data was not created." }

    Write-Host "=== 2. 대기 서버 만들기 (pg_basebackup) ==="
    & $basebackup "--pgdata=$standbyData" --host=127.0.0.1 "--port=$PrimaryPort" --username=postgres --write-recovery-conf --wal-method=stream --checkpoint=fast
    if ($LASTEXITCODE -ne 0) { throw "pg_basebackup failed." }
    Start-Instance $standbyData $standbyLog $StandbyPort

    $inRecovery = Invoke-Sql $StandbyPort "postgres" "SELECT pg_is_in_recovery();"
    if ($inRecovery -ne "t") { throw "The standby is not in recovery; streaming replication did not start." }
    $state = Invoke-Sql $PrimaryPort "postgres" "SELECT state FROM pg_stat_replication;"
    Write-Host "Standby is streaming. pg_stat_replication.state = $state"

    Write-Host "=== 3. 복제 지연 ($Samples 표본) ==="
    # 지연은 PostgreSQL 자신이 재는 값(pg_stat_replication.replay_lag)을 읽는다.
    #
    # 스크립트가 "쓰고 나서 복제본을 읽기까지 걸린 시간"을 재면 그 숫자는 복제가 아니라 <측정 도구>의 것이 된다 —
    # 질의마다 psql 프로세스를 새로 띄우므로 이 머신에서 약 200ms 의 바닥이 깔린다.
    # 원본이 기록하는 replay_lag 에는 그 바닥이 없다.
    $lagMilliseconds = New-Object System.Collections.Generic.List[double]
    for ($index = 1; $index -le $Samples; $index++) {
        Invoke-Sql $PrimaryPort "p05_master" 'INSERT INTO "Probe" DEFAULT VALUES;' | Out-Null
        $lag = [double](Invoke-Sql $PrimaryPort "postgres" `
            "SELECT COALESCE(ROUND(EXTRACT(EPOCH FROM replay_lag) * 1000, 3), -1) FROM pg_stat_replication LIMIT 1;")
        if ($lag -ge 0) { $lagMilliseconds.Add($lag) }
    }
    if ($lagMilliseconds.Count -eq 0) { throw "The primary never reported a replay lag." }

    $sorted = $lagMilliseconds | Sort-Object
    $p50 = $sorted[[int]([math]::Floor($sorted.Count * 0.50))]
    $p95 = $sorted[[int]([math]::Min($sorted.Count - 1, [math]::Floor($sorted.Count * 0.95)))]
    $max = $sorted[$sorted.Count - 1]

    Write-Host "=== 4. 복제가 늦으면 무슨 일이 벌어지는가 ==="
    # 지연을 운에 맡기고 기다리는 대신 인위적으로 만든다. 재생을 멈춘 상태에서 원본에 쓰면
    # 복제본에는 그것이 반드시 없다. 이것이 "쓰고 바로 읽기"를 복제본으로 하면 안 되는 이유 그 자체다.
    Invoke-Sql $StandbyPort "postgres" "SELECT pg_wal_replay_pause();" | Out-Null
    $pausedId = [int](((Invoke-Sql $PrimaryPort "p05_master" 'INSERT INTO "Probe" DEFAULT VALUES RETURNING "Id";') -split "`n")[0].Trim())
    $seenWhilePaused = Invoke-Sql $StandbyPort "p05_master" "SELECT COUNT(*) FROM ""Probe"" WHERE ""Id"" = $pausedId;"
    if ($seenWhilePaused -ne "0") { throw "The standby returned a row it could not have replayed yet." }
    Invoke-Sql $StandbyPort "postgres" "SELECT pg_wal_replay_resume();" | Out-Null

    $caughtUp = $false
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        if ((Invoke-Sql $StandbyPort "p05_master" "SELECT COUNT(*) FROM ""Probe"" WHERE ""Id"" = $pausedId;") -ne "0") { $caughtUp = $true; break }
        Start-Sleep -Milliseconds 50
    }
    if (-not $caughtUp) { throw "The standby never caught up after replay was resumed." }

    Write-Host "=== 5. 기획 자료 질의 (복제본으로 읽어도 되는 것) ==="
    $primaryItems = Invoke-Sql $PrimaryPort "p05_master" 'SELECT COUNT(*) FROM "Item";'
    $standbyItems = Invoke-Sql $StandbyPort "p05_master" 'SELECT COUNT(*) FROM "Item";'
    if ($primaryItems -ne $standbyItems) { throw "Master data differed between primary and standby: $primaryItems vs $standbyItems" }

    Write-Host ""
    Write-Host "복제 지연        : p50=$([math]::Round($p50,2))ms p95=$([math]::Round($p95,2))ms max=$([math]::Round($max,2))ms (pg_stat_replication.replay_lag, $($sorted.Count) 표본)"
    Write-Host "                   원본과 복제본이 같은 머신에 있다. 네트워크를 건너면 이 값은 더 커진다."
    Write-Host "쓰고 바로 읽기   : 재생을 멈춘 동안 방금 쓴 행이 복제본에 '없음'으로 보였고, 재생을 풀자 따라잡았다"
    Write-Host "기획 자료 질의   : 원본 $primaryItems 행 = 복제본 $standbyItems 행"
    Write-Host ""
    Write-Host "결론: 지연은 작지만 0이 아니고, 잠깐 멈추면 방금 쓴 것이 없는 것으로 보인다."
    Write-Host "      그래서 복제본으로 읽어도 되는 것은 기동 중에 바뀌지 않는 기획 자료(Master)뿐이고,"
    Write-Host "      그 범위는 RelationalDatabaseOptions 의 허용 목록이 코드로 강제한다."
}
finally {
    Stop-Instance $standbyData
    Stop-Instance $primaryData
    Remove-Item -LiteralPath $standbyData -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $primaryData -Recurse -Force -ErrorAction SilentlyContinue
}

# DB 복구. Backup-Database.ps1 이 만든 백업 하나를 대상 DB에 되돌린다.
#
# 복구는 서비스를 멈춘 상태에서만 한다. 돌고 있는 서버 밑에서 파일을 바꾸면
# 서버가 들고 있던 캐시와 DB가 어긋나 더 나쁜 상태가 된다. 그래서 이 스크립트는 서버 PID 기록에 살아 있는
# 프로세스가 있으면 시작을 거부한다(-IgnoreRunningServices 로 건너뛸 수 있지만 사고 대응용이다).
#
# 복구 전에 세 가지를 한다.
#   1. 백업의 SHA-256 을 manifest 와 대조한다. 어긋나면 어떤 DB도 건드리지 않고 멈춘다.
#   2. 암호화된 백업이면 임시 폴더에 풀어 둔다(키는 환경변수, 이름은 -KeyVariable). HMAC 이 맞지 않으면 멈춘다.
#   3. 되돌리려는 DB의 "지금 상태"를 따로 보관한다 — 복구는 현재 상태를 덮어쓰고, 잘못된 백업으로 복구했다면
#      되돌릴 방법이 없기 때문이다. 게다가 log DB 가 함께 되돌아가므로 사고 조사 자료도 사라진다.
#      SQLite 는 파일(-wal, -shm 포함)을 그대로 복사한다(손상된 파일도 증거다). MySQL·PostgreSQL 은 덤프를 뜬다.
#      DB 가 이미 없어 보관할 것이 없으면 -SkipPreRestoreSnapshot 을 준다.
#
# 예)
#   .\Restore-Database.ps1 -BackupPath ..\..\.local-data\backups\20260910-011500 -DataDirectory ..\..\.local-data\sqlite
param(
    [Parameter(Mandatory = $true)]
    [string]$BackupPath,

    # Sqlite 전용. 이 디렉터리의 파일을 덮어쓴다.
    [string]$DataDirectory = "",

    # MySql / PostgreSql 전용.
    [string]$DatabaseHost = "127.0.0.1",
    [int]$Port = 0,
    [string]$User = "root",
    [string]$MySqlBin = "C:\Program Files\MySQL\MySQL Server 8.0\bin",
    [string]$PostgreSqlBin = "",

    # 이 목록에 있는 DB만 되돌린다. 비우면 백업에 담긴 전부다.
    [string[]]$Databases = @(),

    [string]$KeyVariable = "MMORPG_BACKUP_KEY",
    [switch]$SkipPreRestoreSnapshot,
    [switch]$IgnoreRunningServices
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$BackupPath = (Resolve-Path $BackupPath).Path
$manifestPath = Join-Path $BackupPath "manifest.json"
if (-not (Test-Path -LiteralPath $manifestPath)) { throw "Backup manifest is missing: $manifestPath" }

# 서비스가 떠 있으면 복구하지 않는다. 개발 실행(.local-data\server-pids.json)과 배포(artifacts\publish\deployment-pids.json) 둘 다 본다.
if (-not $IgnoreRunningServices) {
    foreach ($pidFile in @((Join-Path $repositoryRoot ".local-data\server-pids.json"), (Join-Path $repositoryRoot "artifacts\publish\deployment-pids.json"))) {
        if (-not (Test-Path -LiteralPath $pidFile)) { continue }
        # ConvertFrom-Json 은 배열을 항목 하나로 흘린다. 변수에 받은 뒤 감싸야 원소별로 돈다.
        $parsed = Get-Content -LiteralPath $pidFile -Raw -Encoding utf8 | ConvertFrom-Json
        $records = @($parsed)
        $alive = @($records | Where-Object { $null -ne (Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue) })
        if ($alive.Count -gt 0) {
            throw "Servers are still running ($($alive.Name -join ', ')). Stop them first (Stop-Servers.ps1 / Stop-Deployment.ps1), or pass -IgnoreRunningServices if the record is wrong."
        }
    }
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8 | ConvertFrom-Json
$provider = $manifest.Provider
if ($Port -eq 0) { $Port = if ($provider -eq "MySql") { 3306 } else { 5432 } }

$entries = @($manifest.Databases)
if ($Databases.Count -gt 0) { $entries = @($entries | Where-Object { $Databases -contains $_.Database }) }
if ($entries.Count -eq 0) { throw "Nothing to restore from $BackupPath." }

# 1. 무결성. 하나라도 어긋나면 아무것도 되돌리지 않는다 — 반쯤 복구된 상태가 가장 나쁘다.
foreach ($entry in $entries) {
    $source = Join-Path $BackupPath $entry.File
    if (-not (Test-Path -LiteralPath $source)) { throw "Backup file is missing: $source" }
    if ([string]::IsNullOrWhiteSpace([string]$entry.Sha256)) {
        Write-Warning "$($entry.File) has no recorded SHA-256 (backup made by an older script). Its integrity is not verified."
        continue
    }
    $actual = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $entry.Sha256) { throw "Backup file is corrupt or was modified: $($entry.File) (expected $($entry.Sha256), actual $actual). Nothing was restored." }
}

$tool = Join-Path $repositoryRoot "tools\DatabaseBackup\bin\Debug\net10.0\DatabaseBackup.dll"
$workDirectory = $null
try {
    # 2. 암호화된 백업은 임시 폴더에 푼다.
    $sources = @{}
    foreach ($entry in $entries) { $sources[$entry.Database] = Join-Path $BackupPath $entry.File }
    if ($manifest.Encrypted) {
        if (-not (Test-Path -LiteralPath $tool)) { throw "DatabaseBackup build output is missing. Run: dotnet build tools/DatabaseBackup/DatabaseBackup.csproj" }
        if ([string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable($KeyVariable))) { throw "The backup is encrypted. Set the key in the environment variable $KeyVariable." }
        $workDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ("mmorpg-restore-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $workDirectory | Out-Null
        foreach ($entry in $entries) {
            $plain = Join-Path $workDirectory ($entry.File -replace '\.enc$', '')
            dotnet $tool --decrypt --source $sources[$entry.Database] --target $plain --key-env $KeyVariable
            if ($LASTEXITCODE -ne 0) { throw "Decryption failed: $($entry.File). Nothing was restored." }
            $sources[$entry.Database] = $plain
        }
    }

    # 3. 지금 상태를 보관한다. 백업 폴더 옆에 둔다.
    if (-not $SkipPreRestoreSnapshot) {
        $snapshotRoot = Split-Path -Parent $BackupPath
        $stamp = (Get-Date).ToString("yyyyMMdd-HHmmss")
        switch ($provider) {
            "Sqlite" {
                if ([string]::IsNullOrWhiteSpace($DataDirectory)) { throw "-DataDirectory is required for Sqlite." }
                $snapshot = Join-Path $snapshotRoot "pre-restore-$stamp"
                New-Item -ItemType Directory -Force -Path $snapshot | Out-Null
                foreach ($entry in $entries) {
                    foreach ($suffix in @("", "-wal", "-shm")) {
                        $current = Join-Path (Resolve-Path $DataDirectory).Path "$($entry.Database).db$suffix"
                        if (Test-Path -LiteralPath $current) { Copy-Item -LiteralPath $current -Destination $snapshot }
                    }
                }
                Write-Host "Current state kept before restore: $snapshot"
            }
            default {
                $backupScript = Join-Path $PSScriptRoot "Backup-Database.ps1"
                $arguments = @{
                    Provider = $provider; BackupRoot = $snapshotRoot; DatabaseHost = $DatabaseHost; Port = $Port; User = $User
                    Databases = @($entries | ForEach-Object { $_.Database }); Label = "pre-restore"
                }
                if ($provider -eq "MySql") { $arguments.MySqlBin = $MySqlBin } else { $arguments.PostgreSqlBin = $PostgreSqlBin }
                & $backupScript @arguments
            }
        }
    }

    $startedAt = Get-Date
    foreach ($entry in $entries) {
        $source = $sources[$entry.Database]

        switch ($provider) {
            "Sqlite" {
                if ([string]::IsNullOrWhiteSpace($DataDirectory)) { throw "-DataDirectory is required for Sqlite." }
                $destination = Join-Path (Resolve-Path $DataDirectory).Path "$($entry.Database).db"
                # WAL·SHM 이 남아 있으면 복구한 본체보다 그쪽이 최신으로 보인다. 함께 지운다.
                foreach ($suffix in @("-wal", "-shm")) {
                    $side = "$destination$suffix"
                    if (Test-Path -LiteralPath $side) { Remove-Item -LiteralPath $side -Force }
                }
                Copy-Item -LiteralPath $source -Destination $destination -Force
            }
            "MySql" {
                $client = Join-Path $MySqlBin "mysql.exe"
                if (-not (Test-Path -LiteralPath $client)) { throw "mysql client is missing: $client" }
                $name = $entry.Database -replace '-', '_'
                & $client --protocol=TCP "--host=$DatabaseHost" "--port=$Port" "--user=$User" --batch `
                    -e "DROP DATABASE IF EXISTS $name; CREATE DATABASE $name CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;"
                if ($LASTEXITCODE -ne 0) { throw "MySQL database reset failed: $name" }
                Get-Content -LiteralPath $source -Raw -Encoding utf8 | & $client --protocol=TCP "--host=$DatabaseHost" "--port=$Port" "--user=$User" $name
                if ($LASTEXITCODE -ne 0) { throw "MySQL restore failed: $name" }
            }
            "PostgreSql" {
                $restore = Join-Path $PostgreSqlBin "pg_restore.exe"
                $create = Join-Path $PostgreSqlBin "createdb.exe"
                $drop = Join-Path $PostgreSqlBin "dropdb.exe"
                $name = $entry.Database -replace '-', '_'
                & $drop --if-exists "--host=$DatabaseHost" "--port=$Port" "--username=$User" $name
                & $create "--host=$DatabaseHost" "--port=$Port" "--username=$User" $name
                & $restore "--host=$DatabaseHost" "--port=$Port" "--username=$User" "--dbname=$name" $source
                if ($LASTEXITCODE -ne 0) { throw "PostgreSQL restore failed: $name" }
            }
        }

        Write-Host "restored $($entry.Database) <- $($entry.File)"
    }

    Write-Host ""
    Write-Host "Restore complete from $BackupPath ($([math]::Round(((Get-Date) - $startedAt).TotalSeconds, 2))s)"
}
finally {
    if ($null -ne $workDirectory -and (Test-Path -LiteralPath $workDirectory)) { Remove-Item -LiteralPath $workDirectory -Recurse -Force }
}

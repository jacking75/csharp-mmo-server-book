# DB 복구(O04). Backup-Database.ps1 이 만든 백업 하나를 대상 DB에 되돌린다.
#
# 복구는 서비스를 멈춘 상태에서만 한다. 돌고 있는 서버 밑에서 파일을 바꾸면
# 서버가 들고 있던 캐시와 DB가 어긋나 더 나쁜 상태가 된다.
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
    [string[]]$Databases = @()
)

$ErrorActionPreference = "Stop"
$BackupPath = (Resolve-Path $BackupPath).Path
$manifestPath = Join-Path $BackupPath "manifest.json"
if (-not (Test-Path -LiteralPath $manifestPath)) { throw "Backup manifest is missing: $manifestPath" }

$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8 | ConvertFrom-Json
$provider = $manifest.Provider
if ($Port -eq 0) { $Port = if ($provider -eq "MySql") { 3306 } else { 5432 } }

$entries = @($manifest.Databases)
if ($Databases.Count -gt 0) { $entries = @($entries | Where-Object { $Databases -contains $_.Database }) }
if ($entries.Count -eq 0) { throw "Nothing to restore from $BackupPath." }

$startedAt = Get-Date
foreach ($entry in $entries) {
    $source = Join-Path $BackupPath $entry.File
    if (-not (Test-Path -LiteralPath $source)) { throw "Backup file is missing: $source" }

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

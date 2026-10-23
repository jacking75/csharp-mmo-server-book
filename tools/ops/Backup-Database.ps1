# DB 백업.
#
# 실전 기준은 "백업이 있다"가 아니라 "복구해 봤다"이다. 그래서 이 스크립트는 짝인
# Restore-Database.ps1 과 같은 매니페스트 형식을 쓰고, Invoke-RecoveryDrill.ps1 이 둘을 이어 붙여
# 백업 -> 손상 -> 복구 -> 검증을 한 번에 돌린다.
#
# 백업 하나는 폴더 하나이고 manifest.json 이 목록이다. manifest 에는 파일마다 SHA-256 이 들어 있어
# Restore-Database.ps1 이 복구 전에 손상·변조를 알아챈다.
#
#   -Encrypt          파일을 AES-256으로 암호화한다(키는 환경변수 MMORPG_BACKUP_KEY, 이름은 -KeyVariable).
#                     디스크가 유출돼도 백업이 읽히지 않게 한다. 키를 잃으면 백업도 잃는다 — 키는 백업과 다른 곳에 보관한다.
#   -OffsiteDirectory 백업 폴더를 이 경로(다른 디스크·네트워크 공유·마운트된 원격 저장소)에 복사하고 해시를 다시 검증한다.
#   -KeepLast N       이 BackupRoot 에서 가장 최근 N개만 남기고 오래된 백업을 지운다(0이면 지우지 않는다).
# 주기 실행은 Register-BackupTask.ps1 이 Windows 작업 스케줄러에 등록한다.
#
# 예)
#   .\Backup-Database.ps1 -Provider Sqlite -DataDirectory ..\..\.local-data\sqlite
#   .\Backup-Database.ps1 -Provider MySql -DatabaseHost 127.0.0.1 -Port 3306 -User root -Encrypt -OffsiteDirectory \\nas\mmorpg-backup
param(
    [ValidateSet("Sqlite", "MySql", "PostgreSql")]
    [string]$Provider = "Sqlite",

    [string]$BackupRoot = "",

    # Sqlite 전용.
    [string]$DataDirectory = "",

    # MySql / PostgreSql 전용.
    [string]$DatabaseHost = "127.0.0.1",
    [int]$Port = 0,
    [string]$User = "root",
    [string]$MySqlBin = "C:\Program Files\MySQL\MySQL Server 8.0\bin",
    [string]$PostgreSqlBin = "",

    # 백업할 논리 DB. 기본값은 개발 환경의 다섯 벌이다.
    [string[]]$Databases = @("account", "master", "game-world-1", "game-world-2", "log"),

    [string]$Label = "",

    [switch]$Encrypt,
    [string]$KeyVariable = "MMORPG_BACKUP_KEY",
    [string]$OffsiteDirectory = "",
    [int]$KeepLast = 0
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if ([string]::IsNullOrWhiteSpace($BackupRoot)) { $BackupRoot = Join-Path $repositoryRoot ".local-data\backups" }
if ($Port -eq 0) { $Port = if ($Provider -eq "MySql") { 3306 } else { 5432 } }

$sqliteTool = Join-Path $repositoryRoot "tools\DatabaseBackup\bin\Debug\net10.0\DatabaseBackup.dll"
if (($Provider -eq "Sqlite" -or $Encrypt) -and -not (Test-Path -LiteralPath $sqliteTool)) {
    throw "DatabaseBackup build output is missing. Run: dotnet build tools/DatabaseBackup/DatabaseBackup.csproj"
}
if ($Encrypt -and [string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable($KeyVariable))) {
    throw "-Encrypt needs the key in the environment variable $KeyVariable."
}

$startedAt = Get-Date
$stamp = $startedAt.ToString("yyyyMMdd-HHmmss")
if (-not [string]::IsNullOrWhiteSpace($Label)) { $stamp = "$stamp-$Label" }
$target = Join-Path $BackupRoot $stamp
New-Item -ItemType Directory -Force -Path $target | Out-Null

$files = @()

foreach ($database in $Databases) {
    $itemStart = Get-Date
    switch ($Provider) {
        "Sqlite" {
            if ([string]::IsNullOrWhiteSpace($DataDirectory)) { throw "-DataDirectory is required for Sqlite." }
            $source = Join-Path (Resolve-Path $DataDirectory).Path "$database.db"
            if (-not (Test-Path -LiteralPath $source)) { throw "Database file is missing: $source" }
            $output = Join-Path $target "$database.db"
            # VACUUM INTO 는 서비스를 멈추지 않고 일관된 사본을 만든다. 파일을 그냥 복사하면
            # WAL 에만 있는 최근 트랜잭션이 빠지거나 반쯤 쓰인 페이지를 담게 된다.
            # Windows PowerShell 5.1 은 .NET 10 드라이버를 못 읽으므로 그 호출만 tools/DatabaseBackup 이 맡는다.
            dotnet $sqliteTool --backup --source $source --target $output | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "SQLite backup failed: $database" }
        }
        "MySql" {
            $dump = Join-Path $MySqlBin "mysqldump.exe"
            if (-not (Test-Path -LiteralPath $dump)) { throw "mysqldump is missing: $dump" }
            $output = Join-Path $target "$($database -replace '-', '_').sql"
            # --single-transaction: InnoDB 를 잠그지 않고 일관된 스냅샷을 뜬다.
            # --source-data=2: 덤프 시점의 binlog 위치를 주석으로 남긴다. PITR 의 출발점이 이 값이다.
            & $dump --protocol=TCP "--host=$DatabaseHost" "--port=$Port" "--user=$User" `
                --single-transaction --routines --triggers --source-data=2 `
                ($database -replace '-', '_') | Set-Content -LiteralPath $output -Encoding utf8
            if ($LASTEXITCODE -ne 0) { throw "mysqldump failed: $database" }
        }
        "PostgreSql" {
            $dump = Join-Path $PostgreSqlBin "pg_dump.exe"
            if (-not (Test-Path -LiteralPath $dump)) { throw "pg_dump is missing: $dump" }
            $output = Join-Path $target "$($database -replace '-', '_').dump"
            # -Fc: 커스텀 포맷. pg_restore 로 표 단위 복구가 가능해 부분 복구가 쉽다.
            & $dump "--host=$DatabaseHost" "--port=$Port" "--username=$User" --format=custom `
                "--file=$output" ($database -replace '-', '_')
            if ($LASTEXITCODE -ne 0) { throw "pg_dump failed: $database" }
        }
    }

    if ($Encrypt) {
        # 평문 파일은 암호문이 만들어진 뒤에 지운다. 암호화가 실패하면 평문이 남아 있어야 백업이 통째로 사라지지 않는다.
        dotnet $sqliteTool --encrypt --source $output --target "$output.enc" --key-env $KeyVariable
        if ($LASTEXITCODE -ne 0) { throw "Backup encryption failed: $database" }
        Remove-Item -LiteralPath $output -Force
        $output = "$output.enc"
    }

    $files += [pscustomobject]@{
        Database = $database
        File = Split-Path $output -Leaf
        Sha256 = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash.ToLowerInvariant()
        Bytes = (Get-Item -LiteralPath $output).Length
        Seconds = [math]::Round(((Get-Date) - $itemStart).TotalSeconds, 2)
    }
    Write-Host "backed up $database -> $(Split-Path $output -Leaf) ($([math]::Round((Get-Item -LiteralPath $output).Length / 1KB, 1)) KB)"
}

$manifest = [pscustomobject]@{
    CreatedAtUtc = $startedAt.ToUniversalTime().ToString("o")
    Provider = $Provider
    Label = $Label
    Encrypted = [bool]$Encrypt
    Databases = $files
    TotalSeconds = [math]::Round(((Get-Date) - $startedAt).TotalSeconds, 2)
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $target "manifest.json") -Encoding utf8

# 원격 복사. 복사본의 해시를 다시 계산해 manifest 와 맞는지 본다 — 복사가 조용히 깨지는 것도 백업 실패다.
if (-not [string]::IsNullOrWhiteSpace($OffsiteDirectory)) {
    $offsiteTarget = Join-Path $OffsiteDirectory $stamp
    New-Item -ItemType Directory -Force -Path $offsiteTarget | Out-Null
    Copy-Item -Path (Join-Path $target "*") -Destination $offsiteTarget -Force
    foreach ($file in $files) {
        $copied = (Get-FileHash -LiteralPath (Join-Path $offsiteTarget $file.File) -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($copied -ne $file.Sha256) { throw "Off-site copy is corrupt: $($file.File) ($offsiteTarget)" }
    }
    Write-Host "Off-site copy verified: $offsiteTarget"
}

# 보관 개수. 라벨이 붙은 백업(훈련·복구 전 보관)은 세지도 지우지도 않는다.
if ($KeepLast -gt 0) {
    $routine = @(Get-ChildItem -LiteralPath $BackupRoot -Directory | Where-Object {
        $manifestPath = Join-Path $_.FullName "manifest.json"
        if (-not (Test-Path -LiteralPath $manifestPath)) { return $false }
        $item = Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8 | ConvertFrom-Json
        [string]::IsNullOrWhiteSpace([string]$item.Label)
    } | Sort-Object Name -Descending)
    foreach ($old in ($routine | Select-Object -Skip $KeepLast)) {
        Remove-Item -LiteralPath $old.FullName -Recurse -Force
        Write-Host "pruned old backup: $($old.Name)"
    }
}

Write-Host ""
Write-Host "Backup complete: $target ($($manifest.TotalSeconds)s)"

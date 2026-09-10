# 배포 절차의 첫 단계: 스키마를 최신으로 올린다(O02·O03).
#
# 서버를 띄우기 전에 돌려야 한다. 스키마가 뒤처진 채로 서버가 뜨면 첫 요청에서 알 수 없는 SQL 오류가 난다.
# 세 provider 를 같은 명령으로 다룬다 — 로컬은 Sqlite, 상용은 MySql/PostgreSQL 이다.
#
# 예)
#   .\Invoke-Migrations.ps1 -Provider Sqlite -DataDirectory C:\mmorpg\data
#   .\Invoke-Migrations.ps1 -Provider MySql -ConnectionPrefix "Server=db;User ID=svc;Password=$env:DB_PW;" -Status
#   .\Invoke-Migrations.ps1 -Provider MySql -ConnectionPrefix "..." -AllowContract   # 축소 단계(P08)
param(
    [ValidateSet("Sqlite", "MySql", "PostgreSql")]
    [string]$Provider = "Sqlite",

    # Sqlite 전용. 이 디렉터리 아래에 .db 파일을 만든다.
    [string]$DataDirectory = "",

    # MySql/PostgreSQL 전용. 여기에 "Database=<이름>;" 을 덧붙여 접속 문자열을 만든다.
    [string]$ConnectionPrefix = "",

    # 논리 DB 이름 -> 물리 DB 이름(또는 Sqlite 파일 이름). 기본값은 개발 환경 규칙이다.
    [hashtable]$Databases = $null,

    # 적용하지 않고 현재 상태만 본다.
    [switch]$Status,

    # 축소(P08) 마이그레이션까지 적용한다.
    #
    # 무중단 스키마 변경은 확장 -> 이중 쓰기 -> 축소 순서로 돈다. 축소는 옛 모양을 쓰는 프로세스가
    # 모두 내려간 뒤에 돌려야 하므로, 배포 스크립트가 그것을 자동으로 하지 않는다.
    # 그 판단은 사람이 하고, 이 스위치가 그 판단을 기록한다. 절차는 docs/operations-runbook.md 7절.
    [switch]$AllowContract,

    [string]$PublishRoot = ""
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if ([string]::IsNullOrWhiteSpace($PublishRoot)) {
    $PublishRoot = Join-Path $repositoryRoot "artifacts\publish"
}

$migrator = Join-Path $PublishRoot "database-migrator\DatabaseMigrator.dll"
if (-not (Test-Path -LiteralPath $migrator)) {
    # 배포 산출물이 없으면 개발 빌드 산출물로도 돌 수 있게 한다.
    $migrator = Join-Path $repositoryRoot "tools\DatabaseMigrator\bin\Debug\net10.0\DatabaseMigrator.dll"
}
if (-not (Test-Path -LiteralPath $migrator)) {
    throw "DatabaseMigrator build output is missing. Run tools/deploy/Publish-Servers.ps1 first."
}

# 마이그레이션 폴더(account/master/game/log) 하나가 여러 물리 DB에 적용될 수 있다 — 월드마다 game DB가 따로다.
if ($null -eq $Databases) {
    $Databases = [ordered]@{
        "account" = @("account")
        "master"  = @("master")
        "game"    = @("game-world-1", "game-world-2")
        "log"     = @("log")
    }
}

foreach ($database in $Databases.Keys) {
    foreach ($target in $Databases[$database]) {
        $arguments = @("--provider", $Provider, "--database", $database)
        if ($Provider -eq "Sqlite") {
            if ([string]::IsNullOrWhiteSpace($DataDirectory)) { throw "-DataDirectory is required for Sqlite." }
            $arguments += @("--connection", "Data Source=$target.db;Mode=ReadWrite;Foreign Keys=True", "--data-directory", $DataDirectory)
        }
        else {
            if ([string]::IsNullOrWhiteSpace($ConnectionPrefix)) { throw "-ConnectionPrefix is required for $Provider." }
            $arguments += @("--connection", ($ConnectionPrefix + "Database=" + ($target -replace "-", "_") + ";"))
        }

        $arguments += $(if ($Status) { "--status" } else { "--up" })
        if ($AllowContract -and -not $Status) { $arguments += "--allow-contract" }
        Write-Host "[$database -> $target]"
        dotnet $migrator @arguments
        if ($LASTEXITCODE -ne 0) { throw "Migration failed: $database -> $target" }
    }
}

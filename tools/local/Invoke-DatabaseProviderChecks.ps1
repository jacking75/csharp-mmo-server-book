param(
    [switch]$SkipChecks,
    [string]$MySqlBase = "C:\Program Files\MySQL\MySQL Server 8.0",
    [string]$PostgreSqlBin = "",
    [int]$MySqlPort = 33307,
    [int]$PostgreSqlPort = 55432
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$localData = [IO.Path]::GetFullPath((Join-Path $repositoryRoot ".local-data"))
$mySqlData = Join-Path $localData "db03-mysql-data"
$mySqlLog = Join-Path $localData "db03-mysql.log"
$postgreSqlData = Join-Path $localData "db03-postgresql-data"
$postgreSqlLog = Join-Path $localData "db03-postgresql.log"
$mySqlStarted = $false
$postgreSqlStarted = $false
$savedEnvironment = @{}

if (-not (Test-Path -LiteralPath $localData)) {
    New-Item -ItemType Directory -Path $localData | Out-Null
}

function Assert-LocalDataPath([string]$Path) {
    $resolvedParent = (Resolve-Path (Split-Path $Path -Parent)).Path
    if (-not $resolvedParent.StartsWith($localData, [StringComparison]::OrdinalIgnoreCase)) {
        throw "DB03 data path must stay under .local-data: $Path"
    }
}

function Wait-TcpPort([int]$Port) {
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        if (Test-NetConnection -ComputerName "127.0.0.1" -Port $Port -InformationLevel Quiet) {
            return
        }
        Start-Sleep -Milliseconds 250
    }
    throw "Timed out waiting for local TCP port $Port."
}

Assert-LocalDataPath $mySqlData
Assert-LocalDataPath $postgreSqlData

# PostgreSQL 실행 파일 위치를 찾는다. 정식 설치판이든 zip 을 푼 무설치판이든 된다.
# 순서: -PostgreSqlBin 인자 -> MMORPG_POSTGRESQL_BIN 환경변수 -> PATH 의 postgres.exe -> .local-data\postgresql-*\pgsql\bin.
# .local-data 는 저장소 밖을 건드리지 않고 무설치판을 풀어 둘 수 있는 자리다.
if ([string]::IsNullOrWhiteSpace($PostgreSqlBin)) {
    $PostgreSqlBin = $env:MMORPG_POSTGRESQL_BIN
}
if ([string]::IsNullOrWhiteSpace($PostgreSqlBin)) {
    $onPath = Get-Command postgres.exe -ErrorAction SilentlyContinue
    if ($onPath) { $PostgreSqlBin = Split-Path -Parent $onPath.Source }
}
if ([string]::IsNullOrWhiteSpace($PostgreSqlBin)) {
    foreach ($root in @($localData)) {
        $candidate = Get-ChildItem -LiteralPath $root -Directory -Filter "postgresql-*" -ErrorAction SilentlyContinue |
            ForEach-Object { Join-Path $_.FullName "pgsql\bin" } |
            Where-Object { Test-Path (Join-Path $_ "postgres.exe") } |
            Select-Object -First 1
        if ($candidate) {
            $PostgreSqlBin = $candidate
            break
        }
    }
}

$mySqlServer = Join-Path $MySqlBase "bin\mysqld.exe"
$mySqlClient = Join-Path $MySqlBase "bin\mysql.exe"
$mySqlAdmin = Join-Path $MySqlBase "bin\mysqladmin.exe"
$postgreSqlInit = Join-Path $PostgreSqlBin "initdb.exe"
$postgreSqlControl = Join-Path $PostgreSqlBin "pg_ctl.exe"
$postgreSqlCreate = Join-Path $PostgreSqlBin "createdb.exe"
$postgreSqlDrop = Join-Path $PostgreSqlBin "dropdb.exe"

foreach ($executable in @($mySqlServer, $mySqlClient, $mySqlAdmin, $postgreSqlInit, $postgreSqlControl, $postgreSqlCreate, $postgreSqlDrop)) {
    if (-not (Test-Path -LiteralPath $executable)) {
        throw "Required DB03 executable is missing: $executable"
    }
}

# Redis 주소는 다른 실행 스크립트와 같은 규칙을 쓴다. 여기만 6379로 박혀 있어서
# 6379가 다른 Redis에 잡힌 개발 머신에서는 이 검사만 돌릴 수 없었다.
$redisEndpoint = if ([string]::IsNullOrWhiteSpace($env:MMORPG_REDIS)) { "127.0.0.1:6379" } else { $env:MMORPG_REDIS }
$redisHost, $redisPort = $redisEndpoint.Split(":")
if (-not (Test-NetConnection -ComputerName $redisHost -Port ([int]$redisPort) -InformationLevel Quiet)) {
    throw "Redis is not listening on $redisEndpoint."
}
if (Test-NetConnection -ComputerName "127.0.0.1" -Port $MySqlPort -InformationLevel Quiet) {
    throw "MySQL test port is already in use: $MySqlPort"
}
if (Test-NetConnection -ComputerName "127.0.0.1" -Port $PostgreSqlPort -InformationLevel Quiet) {
    throw "PostgreSQL test port is already in use: $PostgreSqlPort"
}

try {
    if (-not $SkipChecks) {
        & (Join-Path $PSScriptRoot "Run-Checks.ps1") -SkipRestore
    }

    if (-not (Test-Path -LiteralPath (Join-Path $mySqlData "auto.cnf"))) {
        New-Item -ItemType Directory -Force -Path $mySqlData | Out-Null
        & $mySqlServer --initialize-insecure "--basedir=$MySqlBase" "--datadir=$mySqlData"
        if ($LASTEXITCODE -ne 0) { throw "MySQL test data initialization failed." }
    }

    $mySqlArguments = "--basedir=`"$MySqlBase`" --datadir=`"$mySqlData`" --port=$MySqlPort --bind-address=127.0.0.1 --skip-networking=0 --mysqlx=0 --pid-file=db03-mysql.pid --log-error=`"$mySqlLog`""
    $mySqlProcess = Start-Process -FilePath $mySqlServer -ArgumentList $mySqlArguments -WindowStyle Hidden -PassThru
    $mySqlStarted = $true
    Wait-TcpPort $MySqlPort

    if (-not (Test-Path -LiteralPath (Join-Path $postgreSqlData "PG_VERSION"))) {
        New-Item -ItemType Directory -Force -Path $postgreSqlData | Out-Null
        & $postgreSqlInit "--pgdata=$postgreSqlData" --username=postgres --auth=trust --encoding=UTF8 --locale=C
        if ($LASTEXITCODE -ne 0) { throw "PostgreSQL test data initialization failed." }
    }

    & $postgreSqlControl start "--pgdata=$postgreSqlData" "--log=$postgreSqlLog" "--options=-p $PostgreSqlPort -h 127.0.0.1" --wait
    if ($LASTEXITCODE -ne 0) { throw "PostgreSQL test server start failed." }
    $postgreSqlStarted = $true
    Wait-TcpPort $PostgreSqlPort

    $databaseNames = @("db03_account", "db03_master", "db03_game1", "db03_game2", "db03_log")
    $dropMySql = ($databaseNames | ForEach-Object { "DROP DATABASE IF EXISTS $_;" }) -join " "
    $createMySql = ($databaseNames | ForEach-Object { "CREATE DATABASE $_ CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;" }) -join " "
    & $mySqlClient --protocol=TCP --host=127.0.0.1 "--port=$MySqlPort" --user=root --batch -e "$dropMySql $createMySql"
    if ($LASTEXITCODE -ne 0) { throw "MySQL test database reset failed." }

    foreach ($databaseName in $databaseNames) {
        & $postgreSqlDrop --if-exists --host=127.0.0.1 "--port=$PostgreSqlPort" --username=postgres $databaseName
        if ($LASTEXITCODE -ne 0) { throw "PostgreSQL test database drop failed: $databaseName" }
        & $postgreSqlCreate --host=127.0.0.1 "--port=$PostgreSqlPort" --username=postgres $databaseName
        if ($LASTEXITCODE -ne 0) { throw "PostgreSQL test database create failed: $databaseName" }
    }

    $mySqlPrefix = "Server=127.0.0.1;Port=$MySqlPort;User ID=root;Password=;SslMode=None;"
    $postgreSqlPrefix = "Host=127.0.0.1;Port=$PostgreSqlPort;Username=postgres;Password=;SSL Mode=Disable;"
    $environment = @{
        MMORPG_DB03_MYSQL_ACCOUNT = $mySqlPrefix + "Database=db03_account;"
        MMORPG_DB03_MYSQL_MASTER = $mySqlPrefix + "Database=db03_master;"
        MMORPG_DB03_MYSQL_GAME1 = $mySqlPrefix + "Database=db03_game1;"
        MMORPG_DB03_MYSQL_GAME2 = $mySqlPrefix + "Database=db03_game2;"
        MMORPG_DB03_MYSQL_LOG = $mySqlPrefix + "Database=db03_log;"
        MMORPG_DB03_POSTGRESQL_ACCOUNT = $postgreSqlPrefix + "Database=db03_account;"
        MMORPG_DB03_POSTGRESQL_MASTER = $postgreSqlPrefix + "Database=db03_master;"
        MMORPG_DB03_POSTGRESQL_GAME1 = $postgreSqlPrefix + "Database=db03_game1;"
        MMORPG_DB03_POSTGRESQL_GAME2 = $postgreSqlPrefix + "Database=db03_game2;"
        MMORPG_DB03_POSTGRESQL_LOG = $postgreSqlPrefix + "Database=db03_log;"
    }
    foreach ($name in $environment.Keys) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
        [Environment]::SetEnvironmentVariable($name, $environment[$name], "Process")
    }

    $checks = Join-Path $repositoryRoot "tests\ImplementationChecks\bin\Debug\net10.0\ImplementationChecks.dll"
    dotnet $checks --provider MySql
    if ($LASTEXITCODE -ne 0) { throw "MySQL DB03 contract checks failed." }
    dotnet $checks --provider PostgreSql
    if ($LASTEXITCODE -ne 0) { throw "PostgreSQL DB03 contract checks failed." }
    Write-Host "DB03 MySQL and PostgreSQL contract checks passed."
}
finally {
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], "Process")
    }
    if ($postgreSqlStarted) {
        & $postgreSqlControl stop "--pgdata=$postgreSqlData" --mode=fast --wait
    }
    if ($mySqlStarted -and -not $mySqlProcess.HasExited) {
        & $mySqlAdmin --protocol=TCP --host=127.0.0.1 "--port=$MySqlPort" --user=root shutdown
        $mySqlProcess.WaitForExit(10000) | Out-Null
    }
}

param(
    [string]$MySqlBase = "C:\Program Files\MySQL\MySQL Server 8.0",
    [int]$Port = 33309
)
$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$testDirectory = Join-Path $repositoryRoot (".local-data\content-mysql-" + [Guid]::NewGuid().ToString("N"))
$server = Join-Path $MySqlBase "bin\mysqld.exe"
$client = Join-Path $MySqlBase "bin\mysql.exe"
$admin = Join-Path $MySqlBase "bin\mysqladmin.exe"
foreach ($binary in @($server, $client, $admin)) {
    if (-not (Test-Path -LiteralPath $binary)) { throw "MySQL binary missing: $binary" }
}
$probe = New-Object Net.Sockets.TcpClient
try {
    if ($probe.ConnectAsync("127.0.0.1", $Port).Wait(500) -and $probe.Connected) { throw "Test port already occupied: $Port" }
} catch [AggregateException] {
    # 연결 거절은 테스트 포트가 비어 있다는 뜻이다.
} finally { $probe.Dispose() }
New-Item -ItemType Directory -Path $testDirectory | Out-Null
$databaseDirectory = Join-Path $testDirectory "data"
$logPath = Join-Path $testDirectory "mysql.log"
$saved = @{}
$process = $null
try {
    & $server --no-defaults --initialize-insecure "--basedir=$MySqlBase" "--datadir=$databaseDirectory" "--log-error=$logPath"
    if ($LASTEXITCODE -ne 0) { throw "MySQL initialization failed. Inspect $logPath" }
    $arguments = "--no-defaults --basedir=`"$MySqlBase`" --datadir=`"$databaseDirectory`" --port=$Port --bind-address=127.0.0.1 --mysqlx=0 --innodb-buffer-pool-size=32M --log-error=`"$logPath`""
    $process = Start-Process -FilePath $server -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $ready = $false
    for ($attempt = 0; $attempt -lt 80; $attempt++) {
        $ErrorActionPreference = "Continue"
        & $admin --protocol=TCP --host=127.0.0.1 "--port=$Port" --user=root --connect-timeout=1 ping 2>$null | Out-Null
        $pingCode = $LASTEXITCODE
        $ErrorActionPreference = "Stop"
        if ($pingCode -eq 0) { $ready = $true; break }
        if ($process.HasExited) { break }
        Start-Sleep -Milliseconds 250
    }
    if (-not $ready) { throw "Isolated MySQL did not start. Inspect $logPath" }
    foreach ($logical in @("Account", "Master", "Game1", "Game2", "Log")) {
        $database = "exp_" + $logical.ToLowerInvariant()
        & $client --protocol=TCP --host=127.0.0.1 "--port=$Port" --user=root --batch -e "CREATE DATABASE $database CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;"
        if ($LASTEXITCODE -ne 0) { throw "Test schema creation failed." }
        $name = "MMORPG_DB03_MYSQL_" + $logical.ToUpperInvariant()
        $saved[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
        [Environment]::SetEnvironmentVariable($name, "Server=127.0.0.1;Port=$Port;User ID=root;Password=;SslMode=None;Database=$database;", "Process")
    }
    Push-Location $repositoryRoot
    try {
        dotnet run --project tests/ImplementationChecks --no-restore -p:UseSharedCompilation=false -- --provider MySql --database-only
        if ($LASTEXITCODE -ne 0) { throw "MySQL content contract checks failed." }
    } finally { Pop-Location }
} finally {
    if ($null -ne $process -and -not $process.HasExited) {
        & $admin --protocol=TCP --host=127.0.0.1 "--port=$Port" --user=root shutdown
        if (-not $process.WaitForExit(10000)) { Stop-Process -Id $process.Id }
    }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], "Process") }
    Write-Host "Stopped isolated MySQL. Test data and log retained at $testDirectory"
}

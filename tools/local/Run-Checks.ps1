param(
    [switch]$SkipRestore
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$projects = @(
    "SharedProtocol/SharedProtocol.csproj",
    "SharedWorld/SharedWorld.csproj",
    "SharedPersistence/SharedPersistence.csproj",
    "LoginServer/LoginServer.csproj",
    "DBWorkerServer/DBWorkerServer.csproj",
    "CharacterInfoServer/CharacterInfoServer.csproj",
    "GatewayServer/GatewayServer.csproj",
    "FieldServer/FieldServer.csproj",
    "NPCServer/NPCServer.csproj",
    "TestClient/TestClient.csproj",
    "tools/DatabaseSetup/DatabaseSetup.csproj",
    "tests/ImplementationChecks/ImplementationChecks.csproj",
    "tests/EndToEndChecks/EndToEndChecks.csproj"
)

Push-Location $repositoryRoot
try {
    if (-not $SkipRestore) {
        dotnet restore "tests/ImplementationChecks/ImplementationChecks.csproj"
        if ($LASTEXITCODE -ne 0) { throw "NuGet restore failed." }
    }

    foreach ($project in $projects) {
        dotnet build $project --no-restore
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
    }

    dotnet "tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll"
    if ($LASTEXITCODE -ne 0) { throw "Implementation checks failed." }
}
finally {
    Pop-Location
}

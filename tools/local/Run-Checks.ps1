param(
    [switch]$SkipRestore
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path

# MMORPG.slnx 가 전 프로젝트를 담으므로 프로젝트 목록을 여기서 관리하지 않는다.
# 단 아래 둘은 Windows 전용이라 솔루션에서 빠져 있다(이유는 MMORPG.slnx 주석 참고).
$windowsOnlyProjects = @(
    "TestClient/TestClient.csproj",
    "TestClient/tools/AssetGen/AssetGen.csproj"
)

Push-Location $repositoryRoot
try {
    if (-not $SkipRestore) {
        dotnet restore "MMORPG.slnx"
        if ($LASTEXITCODE -ne 0) { throw "NuGet restore failed: MMORPG.slnx" }

        foreach ($project in $windowsOnlyProjects) {
            dotnet restore $project
            if ($LASTEXITCODE -ne 0) { throw "NuGet restore failed: $project" }
        }
    }

    dotnet build "MMORPG.slnx" --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Build failed: MMORPG.slnx" }

    foreach ($project in $windowsOnlyProjects) {
        dotnet build $project --no-restore
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
    }

    # 단위 테스트는 외부 의존이 없으므로 통합 검증보다 먼저 돌린다. 하나가 실패해도 나머지 결과가 함께 보인다.
    dotnet test "tests/UnitTests/UnitTests.csproj" --no-build
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }

    & (Join-Path $PSScriptRoot "Test-DocLinks.ps1")

    # 통합 검증은 Redis(127.0.0.1:6379)가 떠 있어야 한다.
    dotnet "tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll"
    if ($LASTEXITCODE -ne 0) { throw "Implementation checks failed." }
}
finally {
    Pop-Location
}

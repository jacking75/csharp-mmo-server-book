# 배포용 산출물을 만든다.
#
# 개발 실행(tools/local/Start-Servers.ps1)은 bin/Debug 를 그대로 띄우지만, 배포는 그것을 쓰지 않는다.
# `dotnet publish` 산출물만 옮기면 되도록 서비스마다 artifacts/publish/<서비스>/ 하나로 모은다.
# 이 디렉터리를 통째로 복사하는 것이 곧 배포다.
param(
    [string]$Configuration = "Release",
    [string]$OutputRoot = "",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repositoryRoot "artifacts\publish"
}

# 서비스 이름 -> 프로젝트. deployment.json 의 Services 와 같은 이름을 쓴다.
$services = [ordered]@{
    "login"          = "LoginServer/LoginServer.csproj"
    "character-info" = "CharacterInfoServer/CharacterInfoServer.csproj"
    "db-worker"      = "DBWorkerServer/DBWorkerServer.csproj"
    "field"          = "FieldServer/FieldServer.csproj"
    "gateway"        = "GatewayServer/GatewayServer.csproj"
    "npc"            = "NPCServer/NPCServer.csproj"
}

# 마이그레이션 도구와 기획 자료 파이프라인도 함께 배포한다. 배포 절차의 첫 단계가 스키마 적용이고,
# 그다음이 기획 자료 반영이기 때문이다. 자료가 비어 있으면 서버가 뜨지 않거나 빈 월드가 된다.
$tools = [ordered]@{
    "database-migrator" = "tools/DatabaseMigrator/DatabaseMigrator.csproj"
    "data-pipeline"     = "tools/DataPipeline/DataPipeline.csproj"
}

Push-Location $repositoryRoot
try {
    if (-not $SkipTests) {
        dotnet test "tests/UnitTests/UnitTests.csproj" --configuration $Configuration
        if ($LASTEXITCODE -ne 0) { throw "Unit tests failed. Nothing was published." }
    }

    if (Test-Path -LiteralPath $OutputRoot) {
        Remove-Item -LiteralPath $OutputRoot -Recurse -Force
    }

    foreach ($entry in ($services.GetEnumerator() + $tools.GetEnumerator())) {
        $target = Join-Path $OutputRoot $entry.Key
        Write-Host "Publishing $($entry.Key) -> $target"
        dotnet publish $entry.Value --configuration $Configuration --output $target
        if ($LASTEXITCODE -ne 0) { throw "Publish failed: $($entry.Value)" }
    }

    # 마이그레이션 스크립트와 기획 자료는 어셈블리에 들어 있지 않다. 산출물 옆에 그대로 둔다.
    # 서버는 실행 파일 위치에서 위로 올라가며 data/maps 를 찾으므로 이 배치로 그대로 읽힌다.
    Copy-Item -Path (Join-Path $repositoryRoot "database") -Destination (Join-Path $OutputRoot "database") -Recurse -Force
    Copy-Item -Path (Join-Path $repositoryRoot "data") -Destination (Join-Path $OutputRoot "data") -Recurse -Force

    Write-Host ""
    Write-Host "Published to $OutputRoot"
    Write-Host "다음 단계: tools/deploy/Invoke-Migrations.ps1 -> DataPipeline.dll --import -> tools/deploy/Start-Deployment.ps1"
}
finally {
    Pop-Location
}

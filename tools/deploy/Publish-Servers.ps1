# 배포용 산출물을 만든다.
#
# 개발 실행(tools/local/Start-Servers.ps1)은 bin/Debug 를 그대로 띄우지만, 배포는 그것을 쓰지 않는다.
# `dotnet publish` 산출물만 옮기면 되도록 서비스마다 artifacts/publish/<서비스>/ 하나로 모은다.
# 이 디렉터리를 통째로 복사하는 것이 곧 배포다.
#
# 출력 폴더를 지우지 않는다. 새 산출물은 <출력>.staging 에 먼저 만들고, 다 만들어진 뒤에야 폴더를 바꿔 끼운다:
#   이전 <출력>  ->  <출력>.prev-<시각>   (롤백용. 서비스 로그도 이 안에 있으므로 함께 남는다)
#   <출력>.staging  ->  <출력>
# publish 가 중간에 실패해도 돌고 있는 배포와 이전 산출물은 그대로다. 롤백은 Stop-Deployment.ps1 뒤에
# 현재 폴더를 치우고 .prev-<시각> 폴더의 이름을 <출력>으로 되돌리는 것이다(docs/operations-runbook.md 2.6절).
param(
    [string]$Configuration = "Release",
    [string]$OutputRoot = "",
    [switch]$SkipTests,
    # 롤백용으로 남겨 둘 이전 산출물 개수. 이보다 오래된 것은 지운다.
    [int]$KeepPrevious = 3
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

# 돌고 있는 배포의 폴더를 바꿔 끼울 수는 없다(서비스가 그 안의 파일을 열고 있다). 빌드에 시간을 쓰기 전에 알린다.
if (Test-Path -LiteralPath (Join-Path $OutputRoot "deployment-pids.json")) {
    throw "A deployment is running from $OutputRoot. Run Stop-Deployment.ps1 first."
}
$stagingRoot = "$OutputRoot.staging"

Push-Location $repositoryRoot
try {
    if (-not $SkipTests) {
        dotnet test "tests/UnitTests/UnitTests.csproj" --configuration $Configuration
        if ($LASTEXITCODE -ne 0) { throw "Unit tests failed. Nothing was published." }
    }

    # 지난번에 실패하고 남은 staging 만 지운다. 이것은 배포가 아니다.
    if (Test-Path -LiteralPath $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }

    foreach ($entry in ($services.GetEnumerator() + $tools.GetEnumerator())) {
        $target = Join-Path $stagingRoot $entry.Key
        Write-Host "Publishing $($entry.Key) -> $target"
        dotnet publish $entry.Value --configuration $Configuration --output $target
        if ($LASTEXITCODE -ne 0) { throw "Publish failed: $($entry.Value)" }
    }

    # 마이그레이션 스크립트와 기획 자료는 어셈블리에 들어 있지 않다. 산출물 옆에 그대로 둔다.
    # 서버는 실행 파일 위치에서 위로 올라가며 data/maps 를 찾으므로 이 배치로 그대로 읽힌다.
    Copy-Item -Path (Join-Path $repositoryRoot "database") -Destination (Join-Path $stagingRoot "database") -Recurse -Force
    Copy-Item -Path (Join-Path $repositoryRoot "data") -Destination (Join-Path $stagingRoot "data") -Recurse -Force

    # 여기까지 오면 새 산출물이 온전하다. 이제 바꿔 끼운다.
    if (Test-Path -LiteralPath $OutputRoot) {
        $previous = "$OutputRoot.prev-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
        Move-Item -LiteralPath $OutputRoot -Destination $previous
        Write-Host "Previous release kept for rollback: $previous"
    }
    Move-Item -LiteralPath $stagingRoot -Destination $OutputRoot

    # 롤백용 이전 산출물은 최근 $KeepPrevious 개만 남긴다. 시각이 이름에 들어 있으므로 이름순이 곧 시간순이다.
    $leaf = Split-Path -Leaf $OutputRoot
    $olderReleases = @(Get-ChildItem -LiteralPath (Split-Path -Parent $OutputRoot) -Directory -Filter "$leaf.prev-*" |
        Sort-Object Name -Descending | Select-Object -Skip $KeepPrevious)
    foreach ($old in $olderReleases) { Remove-Item -LiteralPath $old.FullName -Recurse -Force }

    Write-Host ""
    Write-Host "Published to $OutputRoot"
    Write-Host "다음 단계: tools/deploy/Invoke-Migrations.ps1 -> DataPipeline.dll --import -> tools/deploy/Start-Deployment.ps1"
}
finally {
    Pop-Location
}

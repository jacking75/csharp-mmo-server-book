# 릴리스 전 게이트: DB 계약 검사가 "최근에 통과했는가"를 본다.
#
# Invoke-ScheduledContractChecks.ps1 이 남긴 .local-data\contract-checks\last-result.json 을 읽어
# 결과 파일이 없거나, 마지막 실행이 실패했거나, -MaxAgeDays 보다 오래됐으면 예외로 끝난다(종료 코드 1).
# 검사가 통과한 커밋과 지금 HEAD 가 다르면 경고만 한다(그 사이 DB 코드가 바뀌었는지는 사람이 본다).
# 배포 담당자가 Publish-Servers.ps1 을 돌리기 전에 직접 부른다(docs/operations-runbook.md "릴리스 전 점검").
param(
    [ValidateRange(1, 90)]
    [int]$MaxAgeDays = 3
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$resultPath = Join-Path $repositoryRoot ".local-data\contract-checks\last-result.json"

if (-not (Test-Path -LiteralPath $resultPath)) {
    throw "DB contract check result not found: $resultPath. Run Invoke-ScheduledContractChecks.ps1 first."
}
$result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
if (-not $result.passed) {
    throw "The last DB contract checks FAILED (finished $($result.finishedAt)). See $($result.log)"
}
$ageDays = ((Get-Date) - [DateTime]::Parse($result.finishedAt)).TotalDays
if ($ageDays -gt $MaxAgeDays) {
    throw ("The last passing DB contract checks are {0:N1} days old (limit {1}). Run Invoke-ScheduledContractChecks.ps1 again." -f $ageDays, $MaxAgeDays)
}
$head = (git -C $repositoryRoot rev-parse HEAD 2>$null)
if ($result.commit -ne $head -or $result.workingTreeDirty) {
    Write-Warning "The checks passed on commit $($result.commit) (dirty=$($result.workingTreeDirty)); HEAD is $head. Confirm no database code changed since."
}
Write-Host ("DB contract checks passed {0:N1} days ago." -f $ageDays)

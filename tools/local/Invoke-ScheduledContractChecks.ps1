# DB 계약 검사(SQLite·MySQL·PostgreSQL)를 돌리고 결과를 파일로 남긴다. 예약 작업이 부르는 쪽이다.
#
# CI가 없는 것은 의도이지만, 그래서 PostgreSQL 계약 검사가 실패한 채 방치된 적이 있다(35장 35.4.3).
# 이 스크립트는 Invoke-DatabaseProviderChecks.ps1 을 그대로 돌리고, 끝나면 .local-data\contract-checks\ 에
#   <시각>.log          전체 출력
#   last-result.json    마지막 실행의 성패·시각·커밋
# 를 남긴다. 릴리스 전에는 Test-ContractCheckFreshness.ps1 이 last-result.json 을 읽어 "최근에 통과했는가"를 판정한다.
# 실패해도 알림은 가지 않는다 - 작업 스케줄러의 LastTaskResult 와 last-result.json 을 운영 모니터링이 읽어야 한다.
#
# 필요한 것: Redis(MMORPG_REDIS 또는 127.0.0.1:6379), MySQL 8 설치, PostgreSQL 실행 파일(Invoke-DatabaseProviderChecks.ps1 머리말 참고).
# 예)  .\Invoke-ScheduledContractChecks.ps1
param(
    [string]$PostgreSqlBin = ""
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$resultDirectory = Join-Path $repositoryRoot ".local-data\contract-checks"
New-Item -ItemType Directory -Force -Path $resultDirectory | Out-Null

$startedAt = Get-Date
$logPath = Join-Path $resultDirectory ("{0:yyyyMMdd-HHmmss}.log" -f $startedAt)
$commit = (git -C $repositoryRoot rev-parse HEAD 2>$null)
$dirty = [bool](git -C $repositoryRoot status --porcelain 2>$null)

$exitCode = 1
try {
    $arguments = @{}
    if (-not [string]::IsNullOrWhiteSpace($PostgreSqlBin)) { $arguments.PostgreSqlBin = $PostgreSqlBin }
    # 로그를 모으려고 출력을 합치면 PowerShell 5.1 은 네이티브 명령의 stderr 줄을 오류로 바꾼다. 성패는 아래 예외로만 가른다.
    $ErrorActionPreference = "Continue"
    & (Join-Path $PSScriptRoot "Invoke-DatabaseProviderChecks.ps1") @arguments *>&1 | Tee-Object -FilePath $logPath
    $ErrorActionPreference = "Stop"
    $exitCode = 0
}
catch {
    # 어떤 예외든 실패로 기록해야 하므로 여기서 받고 아래에서 결과 파일에 쓴다.
    $_ | Out-String | Tee-Object -FilePath $logPath -Append
}

[ordered]@{
    passed = ($exitCode -eq 0)
    startedAt = $startedAt.ToString("o")
    finishedAt = (Get-Date).ToString("o")
    commit = $commit
    workingTreeDirty = $dirty
    log = $logPath
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $resultDirectory "last-result.json") -Encoding UTF8

exit $exitCode

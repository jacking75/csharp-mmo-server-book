# DB 계약 검사를 정기적으로 돌리는 Windows 작업 스케줄러 작업을 등록한다.
#
# 등록 전에 -WhatIf 로 무엇이 등록되는지 본다. 작업이 실패해도 알림은 가지 않는다 -
# 작업 스케줄러의 LastTaskResult 와 .local-data\contract-checks\last-result.json 을 운영 모니터링이 읽어야 한다.
# 실행 계정에 Redis 접근과 MySQL·PostgreSQL 실행 파일 경로가 보여야 한다(Invoke-DatabaseProviderChecks.ps1 머리말).
#
# 예)
#   .\Register-ContractChecksTask.ps1 -At 03:00 -WhatIf
#   .\Register-ContractChecksTask.ps1 -Unregister
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$TaskName = "MMORPG-ContractChecks",
    [string]$At = "03:00",
    [string]$PostgreSqlBin = "",
    [switch]$Unregister
)

$ErrorActionPreference = "Stop"
if ($Unregister) {
    if ($PSCmdlet.ShouldProcess($TaskName, "Unregister scheduled task")) { Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false }
    return
}

$script = Join-Path $PSScriptRoot "Invoke-ScheduledContractChecks.ps1"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$script`""
if (-not [string]::IsNullOrWhiteSpace($PostgreSqlBin)) { $arguments += " -PostgreSqlBin `"$PostgreSqlBin`"" }
$action = New-ScheduledTaskAction -Execute "powershell.exe" -WorkingDirectory $repositoryRoot -Argument $arguments
$trigger = New-ScheduledTaskTrigger -Daily -At $At
# 전체 빌드와 세 엔진 검사가 몇 분 걸린다. 이전 실행이 끝나지 않았으면 새 실행을 시작하지 않는다.
$settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 1)

if ($PSCmdlet.ShouldProcess($TaskName, "Register scheduled task: daily at $At, powershell $script")) {
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings `
        -Description "MMORPG DB contract checks (tools/local/Invoke-ScheduledContractChecks.ps1)" -Force | Out-Null
    Write-Host "Registered scheduled task '$TaskName' (daily at $At)."
}

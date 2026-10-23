# 백업을 주기적으로 돌리는 Windows 작업 스케줄러 작업을 등록한다.
#
# 백업이 사람이 치는 명령이면 RPO(잃어도 되는 시간)는 "마지막으로 사람이 백업한 때부터 사고까지"이고 상한이 없다.
# 이 스크립트는 Backup-Database.ps1 을 정해진 간격으로 돌려 RPO 의 상한을 -EveryHours 로 만든다.
# 백업 인자는 -BackupArguments 에 문자열로 그대로 넘긴다(보관 개수 -KeepLast, 원격 복사 -OffsiteDirectory,
# 암호화 -Encrypt 를 여기에 적는다). 암호화 키 환경변수(MMORPG_BACKUP_KEY)는 작업을 실행하는 계정의 환경에 있어야 한다.
#
# 등록 전에 -WhatIf 로 무엇이 등록되는지 본다. 작업 실패는 스케줄러가 기록한다(작업 스케줄러 > 기록 / LastTaskResult) —
# 알림은 이 저장소가 아니라 운영 환경의 모니터링이 그 결과를 읽어 걸어야 한다.
#
# 예)
#   .\Register-BackupTask.ps1 -EveryHours 6 -BackupArguments "-Provider Sqlite -DataDirectory C:\mmorpg\data -KeepLast 28 -Encrypt -OffsiteDirectory \nas\mmorpg" -WhatIf
#   .\Register-BackupTask.ps1 -Unregister
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$TaskName = "MMORPG-Backup",
    [ValidateRange(1, 168)]
    [int]$EveryHours = 6,
    [string]$BackupArguments = "-Provider Sqlite -DataDirectory .local-data\sqlite -KeepLast 28",
    [switch]$Unregister
)

$ErrorActionPreference = "Stop"
if ($Unregister) {
    if ($PSCmdlet.ShouldProcess($TaskName, "Unregister scheduled task")) { Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false }
    return
}

$script = Join-Path $PSScriptRoot "Backup-Database.ps1"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$action = New-ScheduledTaskAction -Execute "powershell.exe" -WorkingDirectory $repositoryRoot `
    -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$script`" $BackupArguments"
# 등록 시각부터 -EveryHours 간격으로 반복한다. 이전 실행이 끝나지 않았으면 새 실행을 시작하지 않는다(IgnoreNew).
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Hours $EveryHours)
$settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 2)

if ($PSCmdlet.ShouldProcess($TaskName, "Register scheduled task: every $EveryHours h, powershell $script $BackupArguments")) {
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings `
        -Description "MMORPG database backup (tools/ops/Backup-Database.ps1)" -Force | Out-Null
    Write-Host "Registered scheduled task '$TaskName' (every $EveryHours hours)."
}

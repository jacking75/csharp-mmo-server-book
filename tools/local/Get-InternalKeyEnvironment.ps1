<#
.SYNOPSIS
    쌍별 내부 키를 만들어 환경변수 묶음으로 돌려준다.

.DESCRIPTION
    서버끼리 쓰는 키는 이제 "하나"가 아니라 "쌍마다 하나"다. 한 곳이 새도 나머지 쌍은 그대로이고,
    받는 쪽이 쌍마다 여러 키를 동시에 받아들일 수 있어 무중단으로 회전할 수 있다.

    로컬에서는 쌍마다 키를 손으로 관리할 이유가 없으므로 기본 키 하나에서 HMAC 으로 <b>유도</b>한다.
    유도된 키 하나가 새도 기본 키를 되돌릴 수 없으므로 쌍 분리의 목적은 지켜진다.

    **상용에서는 이렇게 하지 않는다.** 쌍마다 독립적으로 만든 비밀을 저장소(Vault·KMS·Secrets Manager)에서
    읽는다. 기본 키가 새면 유도된 키가 전부 새기 때문이다 — 절차는 docs/operations-runbook.md 6절.

    회전은 이 스크립트를 쓰지 않는다. 회전 중에는 받는 쪽 값에 쉼표로 두 키를 둔다("새키,옛키").
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$BaseKey
)

$ErrorActionPreference = "Stop"

function Get-PairKey {
    param([string]$Pair)

    $hmac = New-Object System.Security.Cryptography.HMACSHA256
    try {
        $hmac.Key = [Text.Encoding]::UTF8.GetBytes($BaseKey)
        return [BitConverter]::ToString($hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes($Pair))).Replace("-", "").ToLowerInvariant()
    }
    finally {
        $hmac.Dispose()
    }
}

$loginToCharacterInfo = Get-PairKey "login->character-info"
$characterInfoToDbWorker = Get-PairKey "character-info->db-worker"
$gatewayToDbWorker = Get-PairKey "gateway->db-worker"
$fieldToDbWorker = Get-PairKey "field->db-worker"
$npcToDbWorker = Get-PairKey "npc->db-worker"
$gatewayToField = Get-PairKey "gateway->field"
# 배포·운영 도구가 종료 엔드포인트를 부를 때 쓰는 키. 상대가 여럿이어도 부르는 쪽은 하나라 쌍도 하나다.
$opsToServers = Get-PairKey "ops->servers"
$opsToLogin = Get-PairKey "ops->login"
# Redis에 올라가는 값의 서명 키. 값을 만드는 쪽과 읽는 쪽만 갖는다.
$ticketSigning = Get-PairKey "login->gateway:field-ticket"
$opsBus = Get-PairKey "login->gateway:ops-bus"
$gatewayBus = Get-PairKey "gateway->gateway:bus"

# 종료 명령을 보내는 스크립트(Stop-Servers.ps1)가 읽는다.
$env:MMORPG_OPS_INTERNAL_KEY = $opsToServers

@{
    # 부르는 쪽 — 자기 역할을 X-Internal-Caller 로 밝히고 이 키를 내민다.
    "CharacterInfo__InternalKey" = $loginToCharacterInfo
    "CharacterInfo__Worlds__0__InternalKey" = $characterInfoToDbWorker
    "CharacterInfo__Worlds__1__InternalKey" = $characterInfoToDbWorker
    "Gateway__DbWorkerInternalKey" = $gatewayToDbWorker
    "Gateway__FieldInternalKey" = $gatewayToField
    "Field__DbWorkerInternalKey" = $fieldToDbWorker
    "NPC__InternalKey" = $npcToDbWorker

    # Redis 값 서명 — 티켓·운영 명령은 Login이 서명하고 Gateway가 확인하며, 채팅·파티 방송은 Gateway끼리다.
    "Security__TicketSigningKey" = $ticketSigning
    "Security__OpsBusKey" = $opsBus
    "Gateway__TicketSigningKey" = $ticketSigning
    "Gateway__OpsBusKey" = $opsBus
    "Gateway__GatewayBusKey" = $gatewayBus

    # 받는 쪽 — 부르는 쪽 역할마다 꾸러미가 하나씩이다. 회전 중에는 값이 "새키,옛키"가 된다.
    "CharacterInfo__InternalKeys__login" = $loginToCharacterInfo
    "DBWorker__InternalKeys__gateway" = $gatewayToDbWorker
    "DBWorker__InternalKeys__field" = $fieldToDbWorker
    "DBWorker__InternalKeys__npc" = $npcToDbWorker
    "DBWorker__InternalKeys__character-info" = $characterInfoToDbWorker
    "DBWorker__InternalKeys__ops" = $opsToServers
    "CharacterInfo__InternalKeys__ops" = $opsToServers
    "Field__InternalKeys__gateway" = $gatewayToField
    "Field__InternalKeys__ops" = $opsToServers
    "Gateway__InternalKeys__ops" = $opsToServers
    "NPC__InternalKeys__ops" = $opsToServers
    "Login__InternalKeys__ops" = $opsToServers

    # 운영 API는 사람이 쓰는 키다. 쉼표로 여러 개를 두면 회전 중 겹침 기간이 된다.
    "Ops__ApiKey" = $opsToLogin
}

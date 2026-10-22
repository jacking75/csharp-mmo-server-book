# 부록 B. 패킷 ID 표

> 이 표는 소스에서 스크립트로 뽑았다. 번호·이름·방향·처리 위치는 코드를 읽어 얻은 값이고, 크기는 각 장에서 직접 잰 값을 가져와 장 번호를 붙였다. 장에서 재지 않은 패킷의 크기는 비웠다(`—`).

## B.1 이 표를 만든 방법

- **추출 대상**: `SharedProtocol/PacketId.cs`의 `PacketId`, `SharedProtocol/InternalFieldPacketId.cs`의 `InternalFieldPacketId`, `GatewayServer/Protocol/InternalPacketId.cs`의 `InternalPacketId`. 정규식 `이름 = 숫자,`로 열거형 항목을 뽑았다.
- **결과 개수**: `PacketId` 56개, `InternalFieldPacketId` 8개, `InternalPacketId` 4개, 합계 **68개**. 번호 중복은 없다(스크립트가 단언으로 확인했다). 폐기 번호 주석은 1개다(1202 `WorldSnapshot`).
- **방향·처리 위치**: 각 번호의 `PacketId.이름` 참조를 서버 소스 전체(테스트·TestClient 제외)에서 찾고 다음 규칙으로 분류했다.
  - Gateway의 `dispatcher.Map(PacketId.X, 처리기)`가 있으면 클라이언트가 보내는 요청이다. Field의 `QueueClientPacketAsync`에 `case PacketId.X:`가 있으면 Gateway가 `ForwardClientPacket`으로 감싸 Field에 넘기는 요청이다.
  - Gateway가 `PacketHeader.Write(…, PacketId.X)`로 직접 만들면 `G → C`, Field가 `QueuePublic`·`AoiPublisher`로 만들면 `F → G → C`다. 후자는 `FieldGameConnectionManager.ForwardableToClient`(허용 목록)에 번호가 있어야 클라이언트에 닿는다.
- **허용 목록**: `FieldGameConnectionManager.cs:183-193`에서 20개 번호를 읽었다.
- **속도 한도 종류**: `SessionRateLimiter.KindOf`(`SessionRateLimiter.cs:61-75`)의 `switch`를 읽었다. 목록에 없는 요청은 `Query`(기본 분기)다. `PacketDispatcher.cs:147`이 내부 패킷이 아닌 모든 패킷에 이 한도를 적용한다.
- **다루는 장**: 책 본문에서 번호 이름이 낱말로 나온 횟수를 세어 많은 쪽 장을 최대 둘 골랐다. 두 번 이상 나온 장만 넣고, 모두 한 번뿐이면 가장 앞선 한 장만 넣었다. 번호 대역마다 후보 장을 미리 좁혔다(예: 1400번대는 17·19·20·21장). 책 본문에 이름이 직접 나오지 않는 몇 개는 짝이 되는 패킷이나 같은 묶음을 다루는 장을 표시하고 `짝 패킷의 장` 또는 `번호 이름은 안 나옴`이라고 밝혔다.
- **재현**: 추출 스크립트는 저장소 밖 작업 폴더에서 돌렸고 이 저장소에는 올리지 않았다. 같은 결과를 얻으려면 위 규칙대로 서버 폴더에 `grep -rn "PacketId.이름" --include=*.cs`를 돌려 보면 된다.

![패킷 ID 대역 지도](../images/ch04-id-bands.svg)

범례: `C`=클라이언트, `G`=Gateway, `F`=Field. `F → G → C`는 Field가 만든 바이트를 Gateway가 허용 목록으로 거른 뒤 그대로 내보낸다는 뜻이다(4장 4.3.9).

## B.2 규칙과 알려진 문제

- 한 번 쓴 번호는 다시 쓰지 않는다. 폐기한 번호는 `PacketId.cs`에 주석으로 남긴다. 현재 폐기 번호는 `1202 WorldSnapshot` 하나다(`PacketId.cs:37`). 맵 전체 상태를 100ms마다 통째로 보내던 패킷이었고 1210~1212로 대체됐다.
- 클라이언트는 모르는 번호를 받으면 무시한다. 그래서 서버가 먼저 새 패킷을 보내도 옛 클라이언트가 죽지 않는다.
- **대역 주석이 틀렸다**: `PacketId.cs`의 "2000번대는 … 클라이언트 패킷에 쓰지 않는다"는 주석은 퀘스트(2201~2203)·랭킹(2301~2302)과 모순이다. 실제로 링크 전용인 것은 2000~2099이고 2100번대는 비어 있다([4장 4.6.1](../part2-network/ch04-packets.md#461-약점), [4장 4.6.2](../part2-network/ch04-packets.md#462-문서와-코드의-불일치)).
- **허용 목록 누락**: Field가 만드는 `ChannelChangeResponse`(1105)는 허용 목록에 없어 클라이언트에 닿지 않는다. 반대로 허용 목록에 있는데 Field가 만드는 곳이 없는 번호는 `MapChanged`(1203)다(Gateway가 직접 보낸다). 둘 다 스크립트가 허용 목록과 Field 송신 참조를 대조해 찾았다(아래 표). `ForwardAllowlistTests`는 목록을 한 번 더 적은 것이라 이 누락을 못 잡는다([4장 4.3.9](../part2-network/ch04-packets.md#439-공개-패킷과-내부-패킷-field가-만든-바이트가-클라이언트에-닿기까지), [18장](../part4-field/ch18-transition-leave-save.md)).
- 서버 간 링크(2001~2030)와 Gateway 내부(8000번대)에는 클라이언트 번호에 있는 속도 한도가 없다. 8000 이상은 네트워크에서 오면 디스패처가 위조로 보고 세션을 끊는다(`PacketDispatcher.cs:139`).

### 허용 목록 대조 결과

| 구분 | 번호 |
| --- | --- |
| Field가 만드는 클라이언트 패킷 (20개) | `AppearanceChanged`, `ChangeEquipmentResponse`, `ChannelChangeResponse`, `CharacterProgress`, `DiscardItemResponse`, `EntityDelta`, `EntityEnter`, `EntityLeave`, `EquipmentInventoryResponse`, `MailClaimResponse`, `MailListResponse`, `NpcKilled`, `PlayerDied`, `PlayerRevived`, `QuestCommandResponse`, `QuestListResponse`, `ShopCommandResponse`, `SkillListResponse`, `SkillUsed`, `TradeStateNotice` |
| 그중 허용 목록에 **없는** 것 | `ChannelChangeResponse` |
| 허용 목록에 **있는데** Field가 만들지 않는 것 | `MapChanged` |

## B.3 대역별 표

**크기**는 장에서 직접 잰 값(헤더 6바이트를 포함한 프레임 크기)이다. **보내는 곳 / 처리하는 곳**의 `파일:줄`은 이 표를 만든 시점의 코드 위치다.

### 1000번대 — 연결·인증 (1000~1007)

손교환, 로그인, 강제 종료, 재개

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1000 | `SecureHandshakeRequest` | C → G | `SecureHandshakeRequest` (`Messages.cs:27`) | — | `GatewayNetworkServer.cs:190`가 손교환 요청을 가려 `ClientLinkHandshake`에서 처리(디스패처 이전) | [4장](../part2-network/ch04-packets.md), [5장](../part2-network/ch05-connection-crypto.md) |  |
| 1001 | `SecureHandshakeResponse` | G → C | `SecureHandshakeResponse` (`Messages.cs:38`) | — | `ClientLinkHandshake.cs:97` | [5장](../part2-network/ch05-connection-crypto.md) |  |
| 1002 | `LoginRequest` | C → G | `LoginRequest` (`Messages.cs:51`) | 25 B / 65 B (토큰 "abc" / 43자; 4장) | Gateway `LoginHandler.cs:60` `HandleLoginRequest` | [4장](../part2-network/ch04-packets.md), [5장](../part2-network/ch05-connection-crypto.md) | 본문은 계정 ID와 입장 티켓 둘뿐(10장); 속도 한도 `Query` |
| 1003 | `LoginResponse` | G → C | `LoginResponse` (`Messages.cs:58`) | 8 B (`Result=0`; 4장) | Gateway `LoginHandler.cs:240` | [4장](../part2-network/ch04-packets.md), [10장](../part3-entry/ch10-gateway-field-entry.md) |  |
| 1005 | `ForceClose` | G → C | `ForceCloseNotification` (`Messages.cs:78`) | — | Gateway `GatewayDrainService.cs:36`, `LoginHandler.cs:256`, `OpsSubscriber.cs:115` | [4장](../part2-network/ch04-packets.md), [11장](../part3-entry/ch11-session-lifecycle.md) | DTO 이름은 `ForceCloseNotification`, 본문은 `GatewayErrorCode`. 정원 초과·프로토콜 버전 불일치(`LoginHandler`), drain(`GatewayDrainService`), 운영 강제 종료(`OpsSubscriber`)에서 Gateway가 보낸다 |
| 1006 | `ResumeRequest` | C → G | `ResumeRequest` (`Messages.cs:65`) | — | Gateway `LoginHandler.cs:61` `HandleResumeRequest` | [4장](../part2-network/ch04-packets.md), [11장](../part3-entry/ch11-session-lifecycle.md) | 속도 한도 `Query` |
| 1007 | `ResumeResponse` | G → C | `ResumeResponse` (`Messages.cs:72`) | — | Gateway `LoginHandler.cs:248` | [11장](../part3-entry/ch11-session-lifecycle.md) |  |

### 1100번대 — 필드 입장·퇴장·채널 (1101~1105)

입장 응답, 퇴장, 채널 변경

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1101 | `FieldEnterResponse` | G → C | `FieldEnterResponse` (`Messages.cs:84`) | 53 B (토큰 "token"; 4장) | Gateway `FieldAdmissionHandler.cs:36` | [4장](../part2-network/ch04-packets.md), [11장](../part3-entry/ch11-session-lifecycle.md) |  |
| 1102 | `LeaveFieldRequest` | C → G | `LeaveFieldRequest` (`Messages.cs:161`) | 6 B (본문 없음; 4장) | Gateway `LeaveFieldHandler.cs:12` `HandleRequest` | [4장](../part2-network/ch04-packets.md), [11장](../part3-entry/ch11-session-lifecycle.md) | 속도 한도 `Query` |
| 1103 | `LeaveFieldResponse` | G → C | `LeaveFieldResponse` (`Messages.cs:164`) | — | Gateway `LeaveFieldHandler.cs:37` | [4장](../part2-network/ch04-packets.md), [10장](../part3-entry/ch10-gateway-field-entry.md) |  |
| 1104 | `ChannelChangeRequest` | C → G → F | `ChannelChangeRequest` (`Messages.cs:203`) | — | Gateway `FieldRequestHandler.cs:36` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:204` `ChangeChannelAsync` | [18장](../part4-field/ch18-transition-leave-save.md) | 속도 한도 `Action` |
| 1105 | `ChannelChangeResponse` | G → C (F발은 ✗) | `ChannelChangeResponse` (`Messages.cs:209`) | — | Gateway `FieldAdmissionProcessor.cs:634`; Field `FieldRuntime.cs:236` | [4장](../part2-network/ch04-packets.md), [18장](../part4-field/ch18-transition-leave-save.md) | **Field발은 허용 목록에 없어 버려진다**; Gateway가 전이 결과로 직접 만드는 응답만 닿는다. Field가 `QueuePublic`으로 만드는 거절(`NotAllowedHere`·`InvalidRequest`·`Busy`·`Failed`)은 버려진다(4장 4.3.9, 18장) |

### 1200번대 — 이동·시야 (1201~1212)

이동 입력, 맵 변경 통지, 시야 Enter/Delta/Leave

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1201 | `MoveInput` | C → G → F | `MoveInput` (`Messages.cs:170`) | 12 B; 봉인하면 34 B (헤더 포함; 4장) | Gateway `MoveInputHandler.cs:16` → `ForwardMoveInput`(2010) → Field `FieldGameServer.cs:97` → `QueueMove` | [4장](../part2-network/ch04-packets.md), [14장](../part4-field/ch14-map-movement.md) | 속도 한도 `Move` |
| 1202 | `WorldSnapshot` | — | — | — | 폐기(`PacketId.cs:37`) | [16장](../part4-field/ch16-aoi.md) | 번호를 다시 쓰지 않는다 |
| 1203 | `MapChanged` | G → C | `MapChanged` (`Messages.cs:184`) | — | Gateway `FieldAdmissionProcessor.cs:618` | [15장](../part4-field/ch15-client-prediction.md), [18장](../part4-field/ch18-transition-leave-save.md) | 허용 목록에는 있으나 Field가 만드는 곳이 없다 |
| 1210 | `EntityEnter` | F → G → C | `EntityEnter` (`AoiPackets.cs:21`) | 126 B (항목 1개(`Tester`, 기본 외형); 16장) | Field `AoiPublisher.cs:186` (허용 목록 통과) | [4장](../part2-network/ch04-packets.md), [16장](../part4-field/ch16-aoi.md) |  |
| 1211 | `EntityDelta` | F → G → C | `EntityDelta` (`AoiPackets.cs:66`) | 46 B / 61 B (엔티티 0개 / 위치 항목 1개; 16장) | Field `AoiPublisher.cs:209` (허용 목록 통과) | [15장](../part4-field/ch15-client-prediction.md), [16장](../part4-field/ch16-aoi.md) | 바뀐 것이 없어도 매 주기 온다 |
| 1212 | `EntityLeave` | F → G → C | `EntityLeave` (`AoiPackets.cs:131`) | 42 B (항목 1개; 16장) | Field `AoiPublisher.cs:166` (허용 목록 통과) | [4장](../part2-network/ch04-packets.md), [16장](../part4-field/ch16-aoi.md) |  |

### 1300번대 — 장비 (1301~1305)

장비·인벤토리 조회·변경, 외형 변경

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1301 | `EquipmentInventoryRequest` | C → G → F | `EquipmentInventoryRequest` (`EquipmentDtos.cs:84`) | — | Gateway `EquipmentHandler.cs:17` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:144` `(인라인)` | [21장](../part5-content/ch21-items-shop.md)(짝 패킷의 장) | 속도 한도 `Query` |
| 1302 | `EquipmentInventoryResponse` | F → G → C | `EquipmentInventoryResponse` (`EquipmentDtos.cs:87`) | — | Field `FieldRuntime.cs:147` 외 8곳 (허용 목록 통과) | [19장](../part5-content/ch19-combat-growth.md), [21장](../part5-content/ch21-items-shop.md) |  |
| 1303 | `ChangeEquipmentRequest` | C → G → F | `ChangeEquipmentRequest` (`EquipmentDtos.cs:94`) | — | Gateway `EquipmentHandler.cs:18` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:175` `ChangeEquipmentAsync` | [21장](../part5-content/ch21-items-shop.md) | 속도 한도 `Action` |
| 1304 | `ChangeEquipmentResponse` | F → G → C | `ChangeEquipmentResponse` (`EquipmentDtos.cs:103`) | — | Field `FieldRuntime.cs:835` 외 1곳 (허용 목록 통과) | [21장](../part5-content/ch21-items-shop.md)(짝 패킷의 장) |  |
| 1305 | `AppearanceChanged` | F → G → C | `AppearanceChanged` (`EquipmentDtos.cs:111`) | — | Field `FieldRuntime.cs:856` (허용 목록 통과) | [21장](../part5-content/ch21-items-shop.md) |  |

### 1400번대 — 전투·스킬·성장 (1401~1412)

공격, 스킬, 사망·부활, 경험치, 버리기

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1401 | `AttackNpcRequest` | C → G → F | `AttackNpcRequest` (`Messages.cs:178`) | — | Gateway `FieldRequestHandler.cs:24` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:161` `AttackNpcAsync` | [17장](../part4-field/ch17-npc.md), [19장](../part5-content/ch19-combat-growth.md) | 속도 한도 `Action` |
| 1402 | `SkillListRequest` | C → G → F | `SkillListRequest` (`SkillDtos.cs:72`) | — | Gateway `FieldRequestHandler.cs:25` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:152` `QueueSkillList` | [20장](../part5-content/ch20-skills-buffs.md) | 속도 한도 `Query` |
| 1403 | `SkillListResponse` | F → G → C | `SkillListResponse` (`SkillDtos.cs:75`) | — | Field `FieldRuntime.cs:940` (허용 목록 통과) | [20장](../part5-content/ch20-skills-buffs.md) |  |
| 1404 | `UseSkillRequest` | C → G → F | `UseSkillRequest` (`SkillDtos.cs:82`) | — | Gateway `FieldRequestHandler.cs:26` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:156` `UseSkillAsync` | [20장](../part5-content/ch20-skills-buffs.md) | 속도 한도 `Action` |
| 1405 | `SkillUsed` | F → G → C | `SkillUsed` (`SkillDtos.cs:90`) | — | Field `FieldRuntime.cs:951` (허용 목록 통과) | [20장](../part5-content/ch20-skills-buffs.md) |  |
| 1406 | `PlayerDied` | F → G → C | `PlayerDied` (`CombatPackets.cs:7`) | — | Field `FieldRuntime.cs:293` (허용 목록 통과) | [19장](../part5-content/ch19-combat-growth.md) |  |
| 1407 | `ReviveRequest` | C → G → F | `ReviveRequest` (`CombatPackets.cs:18`) | — | Gateway `FieldRequestHandler.cs:27` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:166` `ReviveAsync` | [19장](../part5-content/ch19-combat-growth.md) | 속도 한도 `Action` |
| 1408 | `PlayerRevived` | F → G → C | `PlayerRevived` (`CombatPackets.cs:21`) | — | Field `FieldRuntime.cs:433` 외 1곳 (허용 목록 통과) | [19장](../part5-content/ch19-combat-growth.md) |  |
| 1409 | `CharacterProgress` | F → G → C | `CharacterProgress` (`CombatPackets.cs:39`) | — | Field `FieldRuntime.cs:104` 외 11곳 (허용 목록 통과) | [19장](../part5-content/ch19-combat-growth.md), [21장](../part5-content/ch21-items-shop.md) |  |
| 1410 | `NpcKilled` | F → G → C | `NpcKilled` (`CombatPackets.cs:54`) | — | Field `FieldRuntime.cs:360` (허용 목록 통과) | [17장](../part4-field/ch17-npc.md), [19장](../part5-content/ch19-combat-growth.md) |  |
| 1411 | `DiscardItemRequest` | C → G → F | `DiscardItemRequest` (`CombatPackets.cs:67`) | — | Gateway `FieldRequestHandler.cs:28` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:170` `DiscardItemAsync` | [21장 21.3.13](../part5-content/ch21-items-shop.md#21313-같은-틀을-쓰는-다른-경로-버리기우편거래드롭) | 속도 한도 `Action` |
| 1412 | `DiscardItemResponse` | F → G → C | `DiscardItemResponse` (`CombatPackets.cs:74`) | — | Field `FieldRuntime.cs:478` 외 1곳 (허용 목록 통과) | [21장 21.3.13](../part5-content/ch21-items-shop.md#21313-같은-틀을-쓰는-다른-경로-버리기우편거래드롭) |  |

### 1500번대 — 운영 (1501)

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1501 | `ServerNotice` | G → C | `ServerNotice` (`Messages.cs:155`) | — | Gateway `OpsSubscriber.cs:100` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) | 모르는 클라이언트는 무시하면 된다고 주석이 밝힌다 |

### 1600번대 — 채팅 (1601~1602)

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1601 | `ChatRequest` | C → G | `ChatRequest` (`Messages.cs:103`) | — | Gateway `ChatHandler.cs:35` `Handle` | [22장](../part5-content/ch22-quest-trade-party-chat.md) | 속도 한도 `Chat` |
| 1602 | `ChatMessage` | G → C | `ChatMessage` (`Messages.cs:115`) | — | Gateway `ChatHandler.cs:117`, `ChatSubscriber.cs:72` | [22장](../part5-content/ch22-quest-trade-party-chat.md) |  |

### 1700번대 — 파티 (1701~1703)

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1701 | `PartyCommandRequest` | C → G | `PartyCommandRequest` (`Messages.cs:124`) | — | Gateway `PartyHandler.cs:30` `Handle` | [22장](../part5-content/ch22-quest-trade-party-chat.md) | 속도 한도 `Action` |
| 1702 | `PartyStateNotice` | G → C | `PartyStateNotice` (`Messages.cs:132`) | — | Gateway `PartyHandler.cs:172`, `PartySubscriber.cs:83` | [22장](../part5-content/ch22-quest-trade-party-chat.md) |  |
| 1703 | `PartyInviteNotice` | G → C | `PartyInviteNotice` (`Messages.cs:148`) | — | Gateway `PartySubscriber.cs:69` | [22장](../part5-content/ch22-quest-trade-party-chat.md) |  |

### 1800번대 — 친구·길드 (1801~1802)

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1801 | `SocialCommandRequest` | C → G | `SocialCommandRequest` (`ContentMessages.cs:13`) | — | Gateway `SocialHandler.cs:38` `HandleSocial` | [22장](../part5-content/ch22-quest-trade-party-chat.md)(번호 이름은 안 나옴) | 속도 한도 `Action` |
| 1802 | `SocialStateResponse` | G → C | `SocialStateResponse` (`ContentMessages.cs:33`) | — | Gateway `SocialHandler.cs:49`, `SocialHandler.cs:85` | [22장](../part5-content/ch22-quest-trade-party-chat.md)(번호 이름은 안 나옴) |  |

### 1900번대 — 상점·우편·거래, 그리고 봉인 겉봉(1999) (1901~1999)

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1901 | `ShopCommandRequest` | C → G → F | `ShopCommandRequest` (`ContentMessages.cs:45`) | — | Gateway `FieldRequestHandler.cs:30` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:180` `ShopAsync` | [21장](../part5-content/ch21-items-shop.md), [22장](../part5-content/ch22-quest-trade-party-chat.md) | 속도 한도 `Action` |
| 1902 | `ShopCommandResponse` | F → G → C | `ShopCommandResponse` (`ContentMessages.cs:56`) | — | Field `FieldRuntime.cs:520` 외 1곳 (허용 목록 통과) | [21장](../part5-content/ch21-items-shop.md) |  |
| 1903 | `MailListRequest` | C → G → F | `MailListRequest` (`ContentMessages.cs:67`) | — | Gateway `FieldRequestHandler.cs:31` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:185` `MailListAsync` | [22장](../part5-content/ch22-quest-trade-party-chat.md) | 속도 한도 `Query` |
| 1904 | `MailListResponse` | F → G → C | `MailListResponse` (`ContentMessages.cs:84`) | — | Field `FieldRuntime.cs:575` (허용 목록 통과) | [22장](../part5-content/ch22-quest-trade-party-chat.md)(짝 패킷의 장) |  |
| 1905 | `MailClaimRequest` | C → G → F | `MailClaimRequest` (`ContentMessages.cs:91`) | — | Gateway `FieldRequestHandler.cs:32` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:189` `MailClaimAsync` | [22장](../part5-content/ch22-quest-trade-party-chat.md) | 속도 한도 `Action` |
| 1906 | `MailClaimResponse` | F → G → C | `MailClaimResponse` (`ContentMessages.cs:98`) | — | Field `FieldRuntime.cs:584` 외 1곳 (허용 목록 통과) | [22장](../part5-content/ch22-quest-trade-party-chat.md)(짝 패킷의 장) |  |
| 1910 | `TradeCommandRequest` | C → G → F | `TradeCommandRequest` (`ContentMessages.cs:108`) | — | Gateway `FieldRequestHandler.cs:34` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:199` `TradeAsync` | [22장](../part5-content/ch22-quest-trade-party-chat.md) | 속도 한도 `Action` |
| 1911 | `TradeStateNotice` | F → G → C | `TradeStateNotice` (`ContentMessages.cs:118`) | — | Field `FieldRuntime.cs:794` 외 1곳 (허용 목록 통과) | [22장](../part5-content/ch22-quest-trade-party-chat.md) |  |
| 1999 | `SecureFrame` | C ↔ G | 암호문 바이트 (DTO 없음) | — | 처리기 없음. 받자마자 풀어 안쪽 번호로 다시 태운다(`ClientLinkSecurity.cs:199`) | [4장](../part2-network/ch04-packets.md), [5장](../part2-network/ch05-connection-crypto.md) | 다른 번호와 달리 겉봉이라 처리기가 없다. 상한 `SecureFrame.MaxSize` 8,214(4장 4.3.2) |

### 2000~2099 — Gateway ↔ Field 링크 (2001~2030)

`InternalFieldPacketId`. 클라이언트에는 나가지 않는다

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 2001 | `GatewayHello` | G → F | `GatewayHello` (`Messages.cs:239`) | — | Gateway `FieldGameConnectionManager.cs:150` → Field `FieldGameServer.cs:54` | [4장](../part2-network/ch04-packets.md), [5장](../part2-network/ch05-connection-crypto.md) |  |
| 2002 | `FieldHello` | F → G | `FieldHello` (`Messages.cs:249`) | — | Field `FieldGameServer.cs:59` → Gateway `FieldGameConnectionManager.cs:169` | [5장](../part2-network/ch05-connection-crypto.md), [31장](../part7-operations/ch31-scale-out.md) |  |
| 2010 | `ForwardMoveInput` | G → F | `ForwardMoveInput` (`Messages.cs:261`) | 110 B (세션 ID 36자, 입장 ID 32자; 4장) | Gateway `FieldGameConnectionManager.cs:53` → Field `FieldGameServer.cs:97` | [4장](../part2-network/ch04-packets.md), [14장](../part4-field/ch14-map-movement.md) |  |
| 2011 | `ForwardPublicPacket` | F → G | `ForwardPublicFrame`(손으로 짠 배치, `ForwardPublicFrame.cs:34`) | — | Field `ForwardPublicFrame.cs:65` → Gateway `FieldGameConnectionManager.cs:216` | [4장](../part2-network/ch04-packets.md) | MemoryPack이 아니라 손으로 짠 배치(고정부 31 B). `FrameSize(36, 46)` = 113 B |
| 2012 | `ForwardClientPacket` | G → F | `ForwardClientPacket` (`Messages.cs:273`) | — | Gateway `FieldGameConnectionManager.cs:65` → Field `FieldGameServer.cs:106` | [4장](../part2-network/ch04-packets.md) |  |
| 2020 | `LinkPing` | G → F | `LinkPing` (`Messages.cs:282`) | — | Gateway `FieldGameConnectionManager.cs:245` → Field `FieldGameServer.cs:91` | [4장](../part2-network/ch04-packets.md), [5장](../part2-network/ch05-connection-crypto.md) |  |
| 2021 | `LinkPong` | F → G | `LinkPong` (`Messages.cs:288`) | — | Field `FieldGameServer.cs:94` → Gateway `FieldGameConnectionManager.cs:203` | [5장](../part2-network/ch05-connection-crypto.md) |  |
| 2030 | `FieldTransferRequest` | F → G | `FieldTransferRequest` (`Messages.cs:294`) | — | Field `FieldGameServer.cs:147` → Gateway `FieldGameConnectionManager.cs:209` | [18장](../part4-field/ch18-transition-leave-save.md) |  |

### 2200번대 — 퀘스트 (2201~2203)

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 2201 | `QuestCommandRequest` | C → G → F | `QuestCommandRequest` (`ContentMessages.cs:136`) | — | Gateway `FieldRequestHandler.cs:33` → `ForwardClientPacket`(2012) → Field `FieldRuntime.cs:194` `QuestAsync` | [22장](../part5-content/ch22-quest-trade-party-chat.md) | 속도 한도 `Action` |
| 2202 | `QuestListResponse` | F → G → C | `QuestListResponse` (`ContentMessages.cs:165`) | — | Field `FieldRuntime.cs:628` (허용 목록 통과) | [22장](../part5-content/ch22-quest-trade-party-chat.md) |  |
| 2203 | `QuestCommandResponse` | F → G → C | `QuestCommandResponse` (`ContentMessages.cs:172`) | — | Field `FieldRuntime.cs:618` 외 2곳 (허용 목록 통과) | [22장](../part5-content/ch22-quest-trade-party-chat.md) |  |

### 2300번대 — 랭킹 (2301~2302)

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 2301 | `RankingRequest` | C → G | `RankingRequest` (`ContentMessages.cs:183`) | — | Gateway `SocialHandler.cs:39` `HandleRanking` | [22장](../part5-content/ch22-quest-trade-party-chat.md)(번호 이름은 안 나옴) | 속도 한도 `Query` |
| 2302 | `RankingResponse` | G → C | `RankingResponse` (`ContentMessages.cs:204`) | — | Gateway `SocialHandler.cs:95`, `SocialHandler.cs:125` | [22장](../part5-content/ch22-quest-trade-party-chat.md)(번호 이름은 안 나옴) |  |

### 8000번대 — Gateway 프로세스 내부 (8012~8032)

`InternalPacketId`. 네트워크에서 오면 위조로 보고 세션을 끊는다(`PacketIdRange.InternalStart`)

| ID | 이름 | 방향 | DTO / 구조 | 크기 | 보내는 곳 / 처리하는 곳 | 다루는 장 | 비고 |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 8012 | `ClientDisconnected` | Gateway 내부 | 본문 없음(헤더 6 B만) | — | 생성 `NetworkPacket.cs:34`, 처리 `LoginHandler.cs:63` | [11장](../part3-entry/ch11-session-lifecycle.md), [24장](../part6-concurrency/ch24-thread-model.md) |  |
| 8021 | `TokenLookupResult` | Gateway 내부 | `TokenLookupResult`(C# 레코드, Redis 조회 결과) | — | 생성 `RedisProcessor.cs:99`, 처리 `LoginHandler.cs:62` | [10장](../part3-entry/ch10-gateway-field-entry.md), [24장](../part6-concurrency/ch24-thread-model.md) |  |
| 8031 | `FieldAdmissionResult` | Gateway 내부 | `FieldAdmissionWorkResult`(C# 레코드) | — | 생성 `FieldAdmissionProcessor.cs:188` 외, 처리 `FieldAdmissionHandler.cs:11` | [10장](../part3-entry/ch10-gateway-field-entry.md), [24장](../part6-concurrency/ch24-thread-model.md) |  |
| 8032 | `FieldLeaveResult` | Gateway 내부 | `FieldAdmissionWorkResult`(C# 레코드) | — | 생성 `FieldAdmissionProcessor.cs:653`, 처리 `LeaveFieldHandler.cs:13` | [10장](../part3-entry/ch10-gateway-field-entry.md) |  |

## B.4 개수 요약

| 대역 | 개수 |
| --- | ---: |
| 1000번대 | 7 |
| 1100번대 | 5 |
| 1200번대 | 5 |
| 1300번대 | 5 |
| 1400번대 | 12 |
| 1500번대 | 1 |
| 1600번대 | 2 |
| 1700번대 | 3 |
| 1800번대 | 2 |
| 1900번대 | 9 |
| 2000~2099 | 8 |
| 2200번대 | 3 |
| 2300번대 | 2 |
| 8000번대 | 4 |
| **합계** | **68** |

방향별 개수는 다음과 같다.

| 방향 | 개수 |
| --- | ---: |
| F → G → C | 19 |
| C → G → F | 14 |
| G → C | 13 |
| C → G | 8 |
| G → F | 4 |
| F → G | 4 |
| Gateway 내부 | 4 |
| G → C (F발은 ✗) | 1 |
| C ↔ G | 1 |

## B.5 더 읽을 곳

번호의 규칙과 바이트 배치는 [4장 4.3.3](../part2-network/ch04-packets.md#433-패킷-id-대역-번호만-보고-누구의-것인지-안다)과 [4장 4.3.1](../part2-network/ch04-packets.md#431-6바이트-헤더-별도-구조체가-아니라-memorypack-객체의-앞부분), 봉인 겉봉은 [5장](../part2-network/ch05-connection-crypto.md), 허용 목록의 문제는 [4장 4.3.9](../part2-network/ch04-packets.md#439-공개-패킷과-내부-패킷-field가-만든-바이트가-클라이언트에-닿기까지)와 [18장](../part4-field/ch18-transition-leave-save.md)에서 다룬다.

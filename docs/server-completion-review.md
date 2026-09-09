# 서버 구현 완성도 점검과 후속 구현 계획

> **이 문서는 과거 기록이다.** 아래 `T00~T28`은 `docs/implementation-plan.md`의 `T01~T28`과 **번호 체계가 다르며 서로 대응하지 않는다.** 같은 `T15`가 두 문서에서 다른 태스크를 가리키므로 태스크 ID를 말할 때는 반드시 문서 이름을 함께 적는다.
>
> 이 문서가 유효한 범위는 **A단계(장비와 온라인 캐릭터) 완료 기록**까지다. B단계 이후의 후속 계획은 [실전형 게임 서버 로드맵](production-roadmap.md)으로 이관됐으므로 남은 작업은 이 문서가 아니라 로드맵의 태스크 ID(F·Q·M·G·N·S·O·C·X·W)로 진행한다.
>
> 이관 대응은 다음과 같다. T13·T14 → G03~G05·Q01, T16 → F01·N01, T17 → N02, T18 → N05, T19 → Q03·N07, T20 → S01, T21 → S02, T22 → S03, T23 → M01~M03, T24 → O01·O03·O04, T25 → S05·O04·W07, T26 → C01, T27 → C02·C03, T28 → C04·C05다.

## 구현 태스크 리스트

태스크는 아래 순서대로 진행한다. 코드·스키마·설정·문서 반영과 해당 자동 검증이 모두 끝났을 때만 `[ ]`를 `[x]`로 바꾼다. 완료한 줄 끝에는 실제 완료 시각과 검증 기록 위치를 함께 적는다.

### A. 장비와 온라인 캐릭터

- [x] **T00 — 로컬 장비 그래픽 테스트를 제공한다.** 저장 캐릭터 없이 미리보기를 열고 다섯 슬롯을 교체하며 저장·복원 smoke를 통과한다. 완료: 2026-09-08 09:46:26 KST, 검증: `working_log.md`의 같은 시각 항목이다.
- [x] **T01 — 장비 Master 데이터를 정의한다.** 모자·상의·하의·방패·무기의 Code, 슬롯, 능력치, 클라이언트 리소스 ID와 테스트 fixture를 추가한다. 완료: 2026-09-08 11:00:06 KST, 검증: `tests/ImplementationChecks`다.
- [x] **T02 — 인벤토리·장착 DB 스키마를 추가한다.** `CharacterEquipment`와 필요한 제약을 세 DB migration에 반영하고 공통 DB 계약을 검증한다. 완료: 2026-09-08 11:00:06 KST, 검증: SQLite·MySQL·PostgreSQL DB03 계약이다.
- [x] **T03 — 장비 공유 프로토콜을 추가한다.** 장비 조회·변경·응답·외형 변경 DTO와 PacketId, CommandId·Version 규칙을 정의한다. 완료: 2026-09-08 11:00:06 KST, 검증: `VerifySharedProtocol`이다.
- [x] **T04 — DBWorker 장비 저장을 구현한다.** 소유권·슬롯·레벨·version을 한 트랜잭션에서 검증하고 중복 명령에 같은 결과를 반환한다. 완료: 2026-09-08 11:00:06 KST, 검증: 세 provider의 `VerifyEquipmentContractAsync`다.
- [x] **T05 — Field 권위 장착과 외형 전파를 구현한다.** 활성 세션만 장비를 바꾸게 하고 성공한 변경을 주변 사용자에게 전파한다. 완료: 2026-09-08 11:00:06 KST, 검증: `tests/EndToEndChecks`다.
- [x] **T06 — 온라인 클라이언트 장비 UI를 연결한다.** 서버 인벤토리를 표시하고 변경 결과·실패를 처리하며 캐릭터별 실제 외형을 렌더링한다. 완료: 2026-09-08 11:00:06 KST, 검증: TestClient 빌드와 종단 검사다.
- [x] **T07 — 온라인 장비 종단 검사를 추가한다.** 미소유·슬롯 불일치·레벨 부족·중복·version 충돌과 재접속 복원, 두 클라이언트 외형 전파를 검증한다. 완료: 2026-09-08 11:00:06 KST, 검증: `tests/ImplementationChecks`, `tests/EndToEndChecks`다.
- [x] **T08 — 온라인 직업·체형·기본 능력치를 구현한다.** DB·생성 API·목록·입장 정보에 안정적인 코드를 추가하고 기존 캐릭터 기본값 migration을 제공한다. 완료: 2026-09-08 11:00:06 KST, 검증: 기존 SQLite v1 migration과 세 provider 계약이다.
- [x] **T09 — 온라인 클라이언트의 임의 기본 외형을 제거한다.** 모든 온라인 캐릭터를 남성 전사로 만드는 코드를 없애고 T08의 서버 값을 사용한다. 완료: 2026-09-08 11:00:06 KST, 검증: 여성 궁수·여성 마법사 다중 클라이언트 종단 검사다.

### B. 전투와 성장

- [x] **T10 — 활성 NPC의 단일 권위자를 확정한다.** NPCServer와 FieldServer 사이의 이동·HP·사망·재생성 소유권을 분리하고 중복 writer가 없음을 검증한다. 완료 확인: 2026-09-09 10:55 KST 코드 확인, 근거: `NPCServer/Simulation/NpcLoop.ExecuteAsync`가 `DBWorkerServer/NpcRepository.AcquireAsync`의 단일 행 `NpcWorldLease`(Id=1) owner lease를 잡고 그 한 루프에서만 이동·HP·사망·리스폰을 갱신한다. FieldServer는 `FieldWorld.ApplyNpcSnapshot`/`NpcsFor`로 읽기 전용 복제만 두고 피해는 `FieldServer/Infrastructure/NpcClient.DamageAsync` → `NPCServer/Simulation/NpcCombatQueue.Drain`으로 소유 루프에 위임하며, `FieldServer/Program.cs`의 `/internal/npcs/snapshot`이 송신자를 DBWorker owner와 대조한다. 활성 맵의 NPC 전투 권위를 Field로 옮기는 재설계(3.2절 제안)는 → production-roadmap.md의 G05로 이관. **G05는 2026-09-09에 완료되어 위 근거는 더 이상 현재 구조가 아니다** — 활성 맵의 NPC는 FieldServer가 소유하고 `/internal/npcs/snapshot`·`/internal/npcs/damage`·`NpcClient`·`NpcCombatQueue`는 제거되었다. 현재 구조는 [전투와 성장 시스템](combat-system.md) 3절을 본다.
- [x] **T11 — 서버 권위 기본 공격을 구현한다.** 공격 입력, 순서, 사거리, 공격 주기, 대상·동일 맵 검증과 전투 이벤트를 Field 고정 틱에 추가한다. 선행: T08·T10이다. 완료 확인: 2026-09-09 10:55 KST 코드 확인, 근거: `FieldServer/World/FieldRuntime.QueueClientPacketAsync`가 `AttackNpcRequest`(PacketId 1401)를 Field 루프에서 같은 맵·대상 존재·사거리(`AttackRangeSquared` 80px)로 검증하고 서버 상수 `AttackDamage`(10)만 사용한다. 반격은 `NPCServer/Simulation/NpcState.TakeDamage`의 고정 5이며 `FieldServer/World/PlayerState.ApplyDamage`가 방어 버프를 적용해 반영한다. 공격 순번·공격 주기(쿨다운)와 별도 전투 이벤트 패킷은 없고 결과는 `WorldSnapshot`의 `Hp`로 전달된다 → production-roadmap.md의 G05·S03으로 이관.
- [ ] **T12 — HP·사망·부활을 구현한다.** 플레이어와 NPC의 생존 상태, 사망 시각, 입력 제한과 고정 위치 부활을 서버에서 처리한다. 선행: T11이다. 부분 구현(NPC만), 확인: 2026-09-09 10:55 KST 코드 확인, 근거: `NPCServer/Simulation/NpcState`가 HP·사망·5초 리스폰(`RespawnDelayMs`)을 처리하고 `NpcSnapshot`에 `Hp`/`MaxHp`를 싣는다. 플레이어는 `FieldServer/World/PlayerState.ApplyDamage`가 HP 0에서 곧바로 만피로 되돌려 스폰으로 보내므로 사망 상태·사망 시각·입력 제한이 없고 HP·버프·쿨다운은 저장되지 않는다 → production-roadmap.md의 G03으로 이관.
- [ ] **T13 — 경험치·레벨·골드·아이템 보상을 구현한다.** 처치 보상을 멱등 트랜잭션으로 저장하고 인벤토리 가득 참과 접속 종료 경계를 처리한다. 선행: T02·T04·T12다.
- [ ] **T14 — 전투·성장 종단 검사를 추가한다.** 두 클라이언트와 NPC의 공격·사망·부활, 중복 없는 보상, 재접속·재시작 복원을 검증한다. 선행: T10~T13이다.

### C. 맵, 동기화와 접속 확장성

- [x] **T15 — TestClient의 MapId별 맵 표시를 구현한다.** Map 2 재입장을 허용하고 서버 MapCatalog와 일치하는 테스트 맵·충돌·포털을 표시한다. 완료 확인: 2026-09-09 10:55 KST 코드 확인, 근거: `TestClient/Scenes/FieldScene.cs`의 `Enter`/`MapFor`가 서버가 준 `MapId`로 `SharedWorld.MapCatalog.TryGet`을 조회해 해당 맵을 그리고, `CanStand`가 `MapCatalog.IsWalkable`로 서버와 같은 자료로 충돌을 판정하며, `ReceiveOnlineEvents`의 `MapChanged`에서 맵을 교체하고 snapshot의 `MapDataVersion`을 대조한다. 재입장 `MapId`는 `TestClient/Scenes/OnlineCharacterSelectScene.cs`가 `MapCatalog.TryGet`으로 검증한다.
- [ ] **T16 — Field 상태를 MapId와 spatial grid로 분리한다.** 다른 맵 엔티티가 섞이지 않게 하고 세션별 관심 영역을 계산한다. 선행: T15다.
- [ ] **T17 — 전체 snapshot을 enter·delta·leave로 전환한다.** 변경 엔티티만 전송하고 송신 큐 상한, 위치 delta 병합과 느린 클라이언트 처리를 구현한다. 선행: T16이다.
- [ ] **T18 — 짧은 단절의 세션 재개를 구현한다.** 만료 시간이 있는 resume token과 재접속 시 Field 상태 재결합, 중복 접속 방어를 구현한다. 선행: T17이다.
- [ ] **T19 — 목표 동시 접속 부하·장시간 검사를 통과한다.** 목표치를 먼저 문서화하고 100·500·1,000 세션 단계별 CPU·메모리·대역폭·p95 tick 지연을 기록한다. 선행: T16~T18이다.

### D. 보안과 운영

- [ ] **T20 — 비밀번호 해시를 전환한다.** Argon2id 또는 PBKDF2와 parameter version을 도입하고 기존 SHA-256 계정을 로그인 시 점진 이전한다.
- [ ] **T21 — 외부·내부 통신 보안을 적용한다.** Login HTTP와 Client-Gateway에 TLS를 적용하고 내부 통신을 분리 네트워크와 mTLS 또는 회전 자격 증명으로 보호한다.
- [ ] **T22 — rate limit과 secret 관리를 적용한다.** 가입·로그인 남용 방어, 실패 지연, 운영 secret store와 비밀값 로그 누출 검사를 추가한다. 선행: T20~T21이다.
- [ ] **T23 — health·metric·구조화 로그를 구현한다.** readiness/liveness, 큐·DB·tick·접속 metric과 추적 가능한 요청 식별자를 모든 서버에 적용한다.
- [ ] **T24 — migration·백업·graceful drain 절차를 구현한다.** 전진 migration, 백업 복원, Gateway/Field 순차 배포와 실패 복구를 실제 환경에서 검증한다. 선행: T23이다.
- [ ] **T25 — 공개 전 보안·운영 인수 검사를 통과한다.** 취약점·부하·장애·백업 복원 결과와 운영 runbook을 확정한다. 선행: T19~T24다.

### E. MMO 콘텐츠

- [ ] **T26 — 월드·파티 채팅을 구현한다.** 권한·rate limit·금칙어 경계와 Field 간 전달을 포함한다.
- [ ] **T27 — 파티·친구·길드의 최소 기능을 구현한다.** 초대·탈퇴·접속 상태와 재시작 후 복원을 우선 구현한다. 선행: T26이다.
- [ ] **T28 — 퀘스트·상점·거래·우편의 범위를 확정하고 구현한다.** 실제 게임 기획에서 필요한 최소 기능만 별도 하위 태스크로 나눈 뒤 구현한다. 선행: T13·T27이다.

### 태스크 완료 기록 규칙

- 구현 파일과 검증 파일을 같은 변경에서 반영한다.
- 정상 경로뿐 아니라 소유권 위반, 중복 요청, 시간 초과와 재시작 경계를 검증한다.
- DB 변경은 SQLite·MySQL·PostgreSQL의 동일 계약을 통과해야 완료로 본다.
- CI는 사용자가 별도로 요청한 경우에만 다루며, 기본 완료 검증은 로컬 빌드와 격리된 자동 검사로 수행한다.
- 완료 시 체크박스, 완료 시각, 검증 문서와 `working_log.md`를 함께 갱신한다.

- 점검 기준 시각: 2026-09-08 09:40:15 KST
- 점검 범위: LoginServer, GatewayServer, FieldServer, DBWorkerServer, CharacterInfoServer, NPCServer, SharedProtocol, SharedWorld, TestClient, DB 스키마와 현재 자동 검사다.
- 결론: 현재 코드는 **다중 서버형 MMORPG의 접속·이동 기반 프로토타입**으로는 완성도가 높지만, **플레이 가능한 MMORPG 전체 서버**로는 미완성이다.

## 1. 완료된 범위

현재 구현은 다음 기반 흐름을 실제 서버와 DB를 통해 연결한다.

| 영역 | 현재 상태 | 근거 |
| --- | --- | --- |
| 계정 | 가입, 로그인, Redis 인증 세션이 구현되어 있다 | `LoginServer`, `database/schema/*/account.sql` |
| 캐릭터 | 월드별 목록·생성·삭제, 체형·직업과 직업별 기본 장비가 구현되어 있다 | `CharacterInfoServer`, `DBWorkerServer/CharacterRepository.cs` |
| 장비 | 서버 인벤토리, Field 권위 장착, DB 저장과 같은 맵 외형 전파가 구현되어 있다 | `SharedProtocol/EquipmentDtos.cs`, `FieldServer`, `TestClient` |
| 필드 입장 | 일회용 입장 ticket, 중복 접속 임대, Gateway 인증이 구현되어 있다 | `LoginServer/Infrastructure/Redis/RedisStore.cs`, `GatewayServer/Redis/RedisTokenStore.cs` |
| 이동 | Field 권위 이동, 입력 순서·빈도 검증, 충돌, snapshot 전송이 구현되어 있다 | `FieldServer/World/PlayerState.cs`, `FieldServer/World/FieldWorld.cs` |
| 필드 전이 | Map 1과 Map 2 사이의 prepare·commit·activate 전이가 구현되어 있다 | `FieldServer/World/FieldRuntime.cs`, `GatewayServer/Handlers/FieldAdmissionProcessor.cs` |
| 지속성 | 위치 저장 version, writer lease, 멱등 요청 영수증이 구현되어 있다 | `DBWorkerServer/CharacterRepository.cs` |
| NPC | 배치 로딩, 단일 소유권, 순찰, 저장, Field snapshot 동기화가 구현되어 있다 | `NPCServer`, `DBWorkerServer/NpcRepository.cs` |
| 데이터베이스 | SQLite, MySQL, PostgreSQL 방언과 공통 계약 검사가 있다 | `SharedPersistence`, `database/schema`, `tests/ImplementationChecks` |
| 로컬 검증 | 서버 종단 흐름, 장애·재시작, 클라이언트 단독 smoke 검사가 있다 | `tests/EndToEndChecks`, `tools/local`, `TestClient/ClientOnlySmoke.cs` |

따라서 `docs/implementation-plan.md`가 정의한 31개 기반 Task가 완료됐다는 기존 기록은 현재 코드와 대체로 일치한다. 다만 그 계획 자체가 전투와 경제를 범위 밖으로 두었으므로, 그 완료 기록을 게임 전체의 완료로 해석하면 안 된다.

## 2. 아직 구현해야 하는 항목

### 우선순위 요약

| 우선순위 | 항목 | 완료되지 않으면 생기는 문제 |
| --- | --- | --- |
| P0 | 전투·피해·사망·부활 | 필드와 NPC가 있어도 실제 게임 플레이가 성립하지 않는다 |
| P0 | 보상·경험치·레벨·아이템 획득 | 전투 결과가 캐릭터 성장으로 이어지지 않는다 |
| P0 | 공개 서비스 보안 보강 | 현재 비밀번호 해시와 평문 내부 통신은 인터넷 공개 기준에 부족하다 |
| P1 | 관심 영역과 delta snapshot | 현재 전체 상태 전송 방식은 동시 접속자가 늘면 CPU·대역폭이 급격히 증가한다 |
| P1 | 재접속·세션 복구 | 짧은 네트워크 단절에도 로그인부터 다시 해야 한다 |
| P1 | 채팅·파티·친구·길드 | 다중 사용자가 접속해도 MMO 상호작용이 없다 |
| P1 | 맵·콘텐츠 데이터화 | 현재 두 개의 코드 내장 맵만으로는 콘텐츠 추가와 배포가 어렵다 |
| P1 | 운영 관측·배포·백업 | 장애 원인과 용량을 판단하거나 안전하게 배포하기 어렵다 |
| P2 | 퀘스트·상점·거래·우편 등 | 장기 플레이와 경제 시스템이 없다 |

## 3. 항목별 구현 방법

### 3.1 서버 권위 인벤토리와 장착

A 단계에서 다음 범위를 구현했다.

1. Master `Item`에 모자·상의·하의·방패·무기별 전사형·마법형·궁수형 기준 자료를 넣고 `ImageNumber`를 클라이언트 리소스 변형으로 사용한다.
2. 세 DB 스키마와 `002-online-character-equipment.sql` migration에 `(CharacterId, Slot)` 기본 키, 장착 아이템 unique FK, 슬롯·version 제약이 있는 `CharacterEquipment`를 추가했다.
3. 공개 TCP의 `EquipmentInventoryRequest/Response`, `ChangeEquipmentRequest/Response`, `AppearanceChanged`와 내부 HTTP의 조회·저장 DTO를 추가했다.
4. DBWorker가 활성 writer 소유권·epoch·lease, 아이템 소유·상태·슬롯·레벨, 예상 version을 한 트랜잭션에서 검증하고 `OperationReceipt`로 `CommandId` 재전송을 멱등 처리한다.
5. Field가 현재 세션의 장비 명령만 DBWorker로 전달하며, DB 성공 뒤 메모리 외형을 갱신하고 같은 맵 사용자에게 `AppearanceChanged`를 보낸다.
6. 현재의 전체 `WorldSnapshot`에는 캐릭터별 `PlayerAppearance`가 포함된다. 장비 변경 이벤트는 즉시 전파하며, T17에서 전체 snapshot을 enter·delta·leave로 바꿀 때 반복 외형도 등장 데이터와 변경 delta로 축소한다.
7. 공통 DB 계약 검사는 미소유 아이템, 슬롯 불일치, 레벨 부족, 중복 명령, payload 충돌, version 충돌과 재조회 복원을 검증한다. 종단 검사는 두 Gateway 클라이언트의 외형 전파와 퇴장 후 재접속 복원을 검증한다.

### 3.2 전투와 NPC 생명주기

점검 시점에는 `MoveInput` 외에 공격 패킷이 없고 `NpcSnapshot`에도 HP나 상태가 없었다. **현행**: `AttackNpcRequest`와 `NpcSnapshot.Hp`/`MaxHp`가 추가되어 기본 공격·NPC 피해·반격·리스폰이 T10·T11 범위까지 구현됐다(아래 1의 공격 패킷, 2의 사거리·대상·동일 맵 검증, 5의 NPC 단일 소유권). 장비 합산 능력치(3), 사망 시각과 입력 제한(4), 공격 주기와 별도 전투 이벤트 패킷은 아직 없고 production-roadmap.md의 G01~G05로 이관됐다. 아래는 당시 계획 기록이다.

1. `AttackInput(sequence, targetId)`과 `CombatEvent` 패킷을 추가한다.
2. Field의 고정 틱에서 사거리, 공격 주기, 생존 상태, 동일 맵 여부를 검증한다.
3. 공격력·방어력은 `Level`과 장착 아이템 합계로 계산하되 서버에서만 계산한다.
4. HP, 사망 시각, 부활 시각을 Field 메모리에 둔다. 클라이언트가 보낸 피해량은 사용하지 않는다.
5. 활성 맵의 NPC 전투 상태는 Field 한 곳만 쓰게 한다. 현재 NPCServer와 Field가 동시에 NPC 위치·전투 상태를 쓰지 않도록 소유권을 재정의한다.
6. 최초 버전은 기본 공격, NPC 한 종류, 사망, 고정 위치 부활까지만 구현한다. 스킬·상태 이상·어그로 테이블은 실제 필요가 생길 때 추가한다.

NPC 책임은 다음처럼 나누는 편이 단순하다.

- NPCServer: 스폰 기준 자료와 비활성 맵의 생성·재생성 일정을 관리한다.
- FieldServer: 활성 맵의 NPC 이동, 전투, HP, 사망을 권위 있게 처리한다.
- DBWorkerServer: 장기 보존이 필요한 스폰·보상 결과만 저장한다.

### 3.3 온라인 캐릭터의 직업·성별·기본 능력치

체형은 남성·여성, 직업은 전사·마법사·궁수의 안정적인 코드로 확정했다. `Character.BodyType/ClassCode`, 생성 기본값·요청·목록과 `PlayerAppearance` 전 구간에서 같은 코드를 사용하며 허용 범위 밖 값은 거절한다. migration 전 캐릭터는 남성 전사로 명시적으로 채우고, 신규 캐릭터는 직업별 서버 기본 장비를 받는다. TestClient는 목록과 필드 snapshot의 서버 값을 사용하므로 임의의 남성 전사 외형을 만들지 않는다.

기본 레벨 능력치는 기존 `CharacterInfo` 기준 자료로 서버가 저장한다. 전투 능력치에 장비 보정치를 합산하는 작업은 실제 전투가 도입되는 T11 범위다.

### 3.4 보상과 성장

전투가 끝난 뒤 한 번의 DB 명령으로 경험치·골드·드롭을 반영한다.

1. `CombatRewardReceipt` 또는 기존 `OperationReceipt`에 처치 ID를 멱등 키로 기록한다.
2. 경험치 증가와 레벨 상승을 같은 트랜잭션에서 처리한다.
3. 인벤토리 용량을 먼저 고정하고, 가득 찬 경우 드롭을 어떻게 처리할지 명시한다.
4. 서버가 `RewardGranted`와 최신 능력치 version을 응답한다.
5. 동일 NPC 처치의 중복 보상, DB 재시도, 접속 종료 직전 보상을 종단 검사한다.

### 3.5 네트워크 확장성

`FieldWorld.Snapshot`은 현재 필드의 모든 플레이어를 만들고 Field는 이를 각 세션에 100ms마다 보낸다. 또한 공개 snapshot이 7,000바이트를 넘으면 Field 링크를 닫는다. 이 방식은 소규모 검증에는 적합하지만 MMO 규모에는 맞지 않는다.

1. 타일 기반 spatial grid에 플레이어와 NPC를 등록한다.
2. 먼저 MapId로 엔티티를 분리하고 세션마다 카메라 주변 셀만 관심 영역으로 계산한다.
3. `EntityEnter`, `EntityDelta`, `EntityLeave`로 나누고 위치는 변경된 엔티티만 보낸다.
4. 송신 큐 상한을 두고 오래된 위치 delta는 최신 값으로 합친다.
5. snapshot 주기, 평균·p95 패킷 크기, 세션당 송신 바이트를 metric으로 남긴다.
6. 목표 동시 접속 수를 먼저 정한 뒤 100, 500, 1,000 세션 순으로 부하·장시간 검사를 수행한다.

### 3.6 공개 서비스 보안

현재 비밀번호는 salt를 붙인 단일 SHA-256으로 저장한다. 이는 개발 예제에는 동작하지만 비밀번호 저장용으로는 계산 비용이 너무 낮다.

1. 비밀번호를 Argon2id 또는 플랫폼에서 안정적으로 지원하는 PBKDF2로 전환한다.
2. 계정 행에 해시 알고리즘과 parameter version을 저장하고, 기존 사용자는 로그인 성공 시 새 해시로 점진 이전한다.
3. Login HTTP와 Client-Gateway TCP에 TLS를 적용한다.
4. 내부 HTTP/TCP는 분리 네트워크와 mTLS 또는 짧게 회전하는 서비스 자격 증명으로 인증한다.
5. 계정 생성·로그인에 IP 및 계정 단위 rate limit과 실패 지연을 추가한다.
6. 설정 파일의 내부 키와 DB 비밀번호를 운영 secret store로 옮기고 로그에 남지 않게 검사한다.

### 3.7 운영 관측과 복구

각 프로세스에 readiness와 liveness를 분리해 추가한다. readiness는 자신이 처리에 필요한 Redis·DBWorker·Field route를 확인하고, liveness는 프로세스 event loop 정지만 판별한다. 요청 수, 실패 코드, 큐 깊이, DB 지연, Field tick 지연, 접속 수, 전이 실패를 metric으로 남긴다. 로그에는 AccountId·CharacterId·RequestId·AdmissionId를 구조화 필드로 넣되 token과 비밀번호는 넣지 않는다.

배포 전에는 DB migration의 전진 적용·실패 복구, 백업 복원 훈련, graceful drain, Gateway/Field 순차 배포 절차를 문서화하고 실제로 검증해야 한다.

### 3.8 클라이언트 후속 작업

TestClient는 목록의 체형·직업, `PlayerSnapshot`과 `AppearanceChanged`의 장비 리소스 변형을 캐릭터별 모델에 적용한다. 온라인 장비 창은 서버 인벤토리와 변경 성공·실패를 표시하며, 재입장 MapId는 `MapCatalog.TryGet`으로 검증한다. `CharacterLookList`도 응답 계약에 포함하지만 필드의 권위 외형은 snapshot과 장비 이벤트를 사용한다.

T15의 MapId별 맵 표시는 이후 구현됐다. TestClient는 `MapCatalog`가 정의한 Map 1·Map 2를 서버와 같은 자료로 그리고 충돌을 판정하며, 포털 전이 시 `MapChanged`로 맵을 교체한다. 클라이언트의 남은 작업은 production-roadmap.md의 N05(재접속)·N06(예측·보정)이다.

## 4. 현재 제공되는 장비 그래픽 테스트

서버 없이 의상·장비 레이어만 눈으로 확인하려면 TestClient의 로컬 장비 화면을 바로 열 수 있다.

```powershell
dotnet run --project TestClient/TestClient.csproj -- equip
```

저장된 캐릭터가 없어도 `장비 테스트` 캐릭터로 장비 화면이 열린다. 모자, 상의, 하의, 방패, 무기를 각각 `없음`, `전사형`, `마법형`, `궁수형`으로 바꾸면 왼쪽 미리보기에 즉시 반영된다. `필드로 돌아가기` 뒤 방향키 또는 WASD로 움직이면 정면·후면·좌우 방향 장비 레이어도 확인할 수 있다.

이 테스트의 경계는 명확하다.

- 저장된 로컬 캐릭터로 실행하면 변경 내용이 `SaveData.json`에 저장된다.
- 저장 캐릭터 없이 `equip`으로 만든 임시 캐릭터는 실행 중 미리보기만 유지한다.
- 이 로컬 화면은 온라인 서버의 `CharacterItem`이나 `CharacterEquipment`를 변경하지 않는다.
- 온라인 장착·저장·외형 전파는 필드에 접속한 뒤 `장비` 버튼으로 별도 검증한다.

## 5. 권장 구현 순서와 완료 기준

1. 기본 공격 하나로 NPC 처치가 가능한 전투 수직 슬라이스를 만든다.
2. 경험치·골드·아이템 보상을 멱등하게 저장하고 재접속 후 복원한다.
3. 관심 영역·delta snapshot을 적용하고 목표 동시 접속 부하 검사를 통과한다.
4. 인증·TLS·rate limit·secret 관리와 운영 관측을 적용한다.
5. 이후 실제 게임 기획에 필요한 채팅·파티·퀘스트·상점 순서를 정한다.

두 클라이언트가 같은 필드에서 서로 다른 장비 외형을 보고 재접속 뒤 장비를 복원하는 기준은 A 단계에서 충족했다. 최소 플레이 가능 서버가 되려면 여기에 NPC 전투·보상·성장 복원까지 필요하다. 인터넷 공개 완료 기준에는 보안 점검, 목표 부하, 백업 복원, 관측 대시보드와 배포 복구 훈련도 포함되어야 한다.

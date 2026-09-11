# 서버 아키텍처

이 문서는 현재 구현된 MMORPG 서버의 구성 요소, 데이터 소유권과 주요 요청 흐름을 설명한다. 처음 읽는 순서는 [학습 경로](learning-path.md), 실제 실행법은 [프로젝트 사용 안내](usage.md)를 참고한다. `implementation-plan.md`와 `implementation-verification.md`는 초기 단계의 역사 기록이며 현행 기준이 아니다.

## 전체 구성

```mermaid
flowchart LR
    Client[TestClient]

    subgraph Public[공개 진입점]
        Login[LoginServer\nHTTP]
        Gateway[GatewayServer\nTCP]
    end

    subgraph Shared[공용 상태]
        Account[(Account DB)]
        Master[(Master DB)]
        TokenRedis[(Token Redis)]
        CharacterInfo[CharacterInfoServer]
        CharacterRedis[(Character Redis)]
    end

    subgraph World[월드별 구성]
        Field1[FieldServer\nMap 1]
        Field2[FieldServer\nMap 2]
        NPC[NPCServer]
        DBWorker[DBWorkerServer]
        Game[(Game DB)]
    end

    Client -->|계정·월드·캐릭터 HTTP| Login
    Client <-->|게임 패킷 TCP| Gateway
    Login --> Account
    Login --> Master
    Login --> TokenRedis
    Login --> CharacterInfo
    CharacterInfo --> CharacterRedis
    CharacterInfo --> DBWorker
    Gateway -->|ticket 소비·계정 임대| TokenRedis
    Gateway <-->|현재 MapId로 라우팅| Field1
    Gateway <-->|맵 전이 후 라우팅| Field2
    Field1 --> DBWorker
    Field2 --> DBWorker
    NPC --> DBWorker
    DBWorker --> Master
    DBWorker --> Game
```

월드를 추가하면 Gateway, 맵별 FieldServer, NPCServer, DBWorkerServer와 Game DB가 월드 단위로 반복된다. LoginServer와 CharacterInfoServer는 공용이며 요청의 `WorldId`로 월드별 대상을 선택한다.

## 구성 요소와 책임

| 구성 요소 | 외부 경계 | 핵심 책임 | 영속 데이터 접근 |
| --- | --- | --- | --- |
| TestClient | Login HTTP, Gateway TCP | 로그인·캐릭터 선택, 입력 전송, snapshot·외형 렌더링 | 온라인 세션은 저장하지 않으며 ClientOnly 세이브만 직접 관리한다. |
| LoginServer | 공개 HTTP | 계정 인증, 월드 목록, 캐릭터 API 중계, 입장 ticket 발급 | Account·Master DB와 Token Redis에 접근한다. |
| CharacterInfoServer | 내부 HTTP | 월드별 캐릭터 목록 캐시와 생성·삭제 뒤 캐시 무효화 | Character Redis를 사용하고 원본은 DBWorker에 요청한다. |
| GatewayServer | 공개 게임 TCP, 내부 Field HTTP·TCP | 일회용 ticket 소비, 계정 임대, 세션 순서 보장, 현재 맵 Field로 패킷 중계 | Token·Party·Instance·Handover Redis와 Pub/Sub를 사용하며 Game DB에는 접근하지 않는다. |
| FieldServer | 내부 HTTP·게임 TCP | 맵 입장, 50ms 권위 틱, 이동 검증, **맡은 맵의 NPC 전투·HP·사망·리스폰**, 장비 적용, snapshot, 맵 전이 | DBWorker를 통해 캐릭터 runtime·장비·밸런스 표·NPC 배치를 읽고 저장한다. |
| NPCServer | (외부 노출 없음) | 맵 단위 NPC owner 획득, **Field가 맡지 않은 맵**의 100ms 순찰과 저장 | DBWorker를 통해서만 NPC 상태를 읽고 저장한다. |
| DBWorkerServer | 내부 HTTP | 캐릭터 원본 CRUD, runtime writer, 장비 변경, 전투 밸런스 표 조회, 처치 보상 트랜잭션, NPC owner와 batch 저장 | Master DB와 해당 월드 Game DB를 사용하며, Game DB에 직접 접근하는 유일한 게임 업무 서버다. |

## 데이터 소유권

- Account DB는 계정 자격 정보를 소유하고 Master DB는 월드와 캐릭터·아이템·스킬 기준 자료를 소유한다.
- 각 월드의 Game DB는 그 월드 캐릭터, 장비와 NPC 상태의 원본이다. 월드 간 Game DB는 분리된다.
- DBWorkerServer만 Game DB를 직접 읽고 쓴다. 다른 게임 서버는 DBWorker 내부 API를 사용한다.
- Token Redis는 로그인 인증 세션, 일회용 입장 ticket과 중복 접속 방지용 계정 임대를 보관한다.
- Character Redis는 캐릭터 목록의 파생 캐시다. CharacterInfoServer는 cache miss에 DBWorker에서 원본을 읽고, 변경 성공 뒤 generation을 올려 오래된 조회 결과가 되살아나는 것을 막는다.
- FieldServer가 접속 중 캐릭터 상태의 권위자다. `owner`, `epoch`, `lease`로 writer를 하나만 허용하고 저장 `version`으로 오래된 쓰기를 거절한다.
- **Log DB**는 게임 로그(`GameEvent`)와 운영 감사 로그(`OpsAuditLog`)의 원본이다(O06·O05). Account/Master/Game과 물리적으로 분리한다 — 적재량이 크고, 보존 정책이 다르며, 무거운 BI 질의가 게임 트랜잭션과 자원을 다투면 안 되기 때문이다. DBWorkerServer만 여기에 쓴다.
- **Redis가 소유하는 것**: 인증 세션·입장 ticket·계정 임대, 점검 상태와 운영 명령 버스(`mmorpg:ops`), 채팅·파티 버스(`mmorpg:chat`·`mmorpg:party`), **파티 상태**, **랭킹 Sorted Set**, 닉네임→접속 색인(`online-nick:*`). 전부 **순간 상태**라는 공통점이 있다 — 프로세스가 죽으면 사라져도 되는 것만 여기 둔다.
- **친구·길드는 Game DB**다(C03). 재시작 뒤에도 남아야 하므로 Redis에 두지 않는다. 접속 여부만 조회 시점에 Redis에서 붙인다.
- 활성 맵(FieldServer가 맡은 맵)의 NPC는 그 Field가 메모리에서 소유한다. NPCServer는 월드별 owner 임대를 얻은 단일 프로세스만, 그리고 Field가 맡지 않은 맵만 시뮬레이션하고 저장한다. 자세한 경계는 [전투와 성장 시스템](combat-system.md)에서 다룬다.

## 로그인과 필드 입장 흐름

```mermaid
sequenceDiagram
    participant C as TestClient
    participant L as LoginServer
    participant CI as CharacterInfoServer
    participant D as DBWorkerServer
    participant R as Token Redis
    participant G as GatewayServer
    participant F as FieldServer

    C->>L: Login / WorldList / CharacterList
    L->>CI: 캐릭터 내부 요청
    CI->>D: cache miss 원본 조회
    D-->>CI: 월드 캐릭터 데이터
    CI-->>L: 캐릭터 응답
    L-->>C: 월드와 캐릭터 목록
    C->>L: EnterField
    L->>R: 일회용 ticket 저장
    L-->>C: ticket + Gateway 주소
    C->>G: TCP 연결 + ticket
    G->>R: ticket 원자적 소비 + 계정 임대
    G->>F: 입장 요청
    F->>D: writer 획득 + runtime·장비 로드
    D-->>F: 캐릭터 상태
    F-->>G: 입장 성공 + 첫 snapshot
    G-->>C: 인증 성공 + 필드 상태
```

Gateway는 Redis 검증만 성공했다고 클라이언트 입장을 확정하지 않는다. 담당 Field가 writer를 획득하고 캐릭터를 로드해 입장에 성공한 뒤에만 성공을 응답한다. 같은 ticket의 동시 소비는 하나만 성공하며, 계정 임대는 여러 Gateway를 통한 중복 입장을 막는다.

## 게임 상태와 패킷 흐름

클라이언트 게임 패킷은 6바이트 헤더와 MemoryPack body를 사용한다. Gateway는 같은 세션의 패킷을 같은 dispatcher shard에서 순서대로 처리하고, 인증된 패킷만 현재 `MapId`와 route epoch에 맞는 Field TCP 링크로 전달한다. 패킷·Redis·Field 작업 큐에는 상한이 있으며, 과부하 시 새 작업을 거절하거나 해당 연결을 종료한다.

FieldServer는 이동 입력의 순번과 빈도, 속도, 대각선 정규화, 맵 경계와 충돌을 확인한다. 확정된 위치와 같은 Field의 플레이어·NPC 상태를 snapshot으로 보낸다. 장비 변경은 세션과 아이템 소유권·슬롯·레벨·version을 확인하고 DBWorker 저장에 성공한 뒤 적용한다. 성공한 외형은 같은 맵의 클라이언트에 전파된다.

NPC 전투는 Field 틱 안에서 끝난다. Field는 시작할 때 자기가 맡은 맵의 `NpcSpawn`과 밸런스 표를 DBWorker에서 한 번 읽고, 이후 이동·피해·사망·리스폰·반격을 자기 50ms 틱에서 처리한다. 공격 한 번에 서버 간 왕복이 없다. NPCServer는 Field가 맡지 않은 맵만 100ms 틱으로 순찰하고 5초마다 저장한다.

## 맵 자료

맵의 원본은 **`data/maps/<id>-<이름>.json` 파일**이다(C07). 예전에는 `VillageMap.Build()` 안의 칠하기 코드가 원본이라 지형 한 칸을 고치려면 프로그래머가 코드를 고치고 다시 배포해야 했다. 지금은 `MapCatalog`가 기동 시 그 파일들을 한 번 읽고 그대로 들고 있는다. 형식과 검증은 [기획 데이터 파이프라인](data-pipeline.md)에서 다룬다.

읽어 들인 뒤는 예전과 같다. 클라이언트·FieldServer·NPCServer가 같은 인스턴스를 참조하고, 지형과 오브젝트 콜리전을 격자 하나로 구워 두므로 통행 판정은 O(1)이다. 세 프로세스가 같은 자료를 쓰기 때문에 클라이언트가 보는 나무 밑동과 서버가 막는 칸이 어긋나지 않는다.

`MapDataVersion`은 **맵 파일 내용의 해시**다. 예전에는 사람이 올리는 상수였고 그래서 자료를 고치고 상수를 잊는 일이 생겼다. Gateway와 Field는 handshake에서, 클라이언트는 첫 snapshot에서 이 값을 비교해 버전이 다른 프로세스끼리는 입장을 거절한다. 저장된 캐릭터 위치가 새 맵에서 막힌 칸이 되면 Field가 그 맵의 기본 Spawn으로 보정해 입장시킨다.

## 서버 간 메시지 버스 (C01·O05)

채팅·파티·공지처럼 **다른 프로세스에 붙은 사람에게 닿아야 하는 것**은 Redis Pub/Sub를 지난다. 6단계 이전에는 서버 간 통신이 전부 요청·응답(내부 HTTP)이었고, 그것으로는 "누가 어디 붙어 있는지 모르는 채로 알린다"를 할 수 없다.

| 채널 | 발행 | 구독 | 용도 |
| --- | --- | --- | --- |
| `mmorpg:ops` | LoginServer | 모든 Gateway | 공지·강제 종료·이동·인벤토리 갱신(O05) |
| `mmorpg:chat` | Gateway | 모든 Gateway | 전체·귓속말 전달(C01) |
| `mmorpg:party` | Gateway | 모든 Gateway | 파티 상태 변경 통지(C02) |

발행자는 **받는 쪽이 몇 개인지 모른다.** 응답의 `receivers`는 그 명령을 받은 프로세스 수일 뿐이고, 그 값이 0이면 아무에게도 닿지 않았다는 진단 신호로 쓴다.

닉네임으로 다른 Gateway에 붙은 사람을 지목하는 명령(파티 초대 등)은 Redis의 `online-nick:{world}:{name}` 색인을 본다. Gateway의 세션 목록은 자기 프로세스 것만 알기 때문이다.

## 콘텐츠 상태를 누가 소유하는가 (C02~C06)

6단계에서 가장 자주 되물은 질문이다. 답이 기능마다 다르고, 그 이유가 다르다.

| 기능 | 소유자 | 왜 |
| --- | --- | --- |
| 파티 | Redis (Gateway가 만진다) | 멤버가 여러 Field에 흩어진다. 어느 Field도 전체를 볼 수 없다. 재시작하면 사라져도 되는 순간 상태다 |
| 친구·길드 | Game DB (DBWorker) | 재시작 뒤에도 남아야 한다. 갱신 빈도가 낮다 |
| 거래 세션 | Field 메모리 | 근접 조건이 있어 두 사람이 반드시 같은 Field에 있다. 확정 순간만 DB 트랜잭션이다 |
| 랭킹 | Redis Sorted Set | 순위 계산이 자료구조 자체다. 실시간 보드 + 주기 스냅샷 |
| 퀘스트 진행도 | Game DB, 기존 처치 보상 트랜잭션에 얹음 | 갱신이 처치와 같은 순간에 일어난다. 따로 쓰면 왕복이 두 배가 되고 둘이 어긋날 수 있다 |

경험치 분배는 **같은 Field·같은 시야 안의 파티원**으로 제한한다. 그래야 Field가 결과를 자기 메모리 상태에 바로 반영할 수 있다. 멀리 있는 멤버에게도 주면 그 사람의 레벨이 다른 프로세스 메모리에서 낡은 채로 남는다.

## 전투와 성장

능력치 표, 피해 공식, 사망·부활, 처치 보상의 멱등성, 인벤토리·드롭, 캐릭터별 스킬 습득은 [전투와 성장 시스템](combat-system.md)에서 자세히 다룬다. 전투 수치는 코드 상수가 아니라 Master DB의 `ClassStat`·`NpcType`·`LevelExp`·`NpcDrop` 표에서 오며, 클라이언트가 보낸 피해량은 어떤 경로로도 쓰지 않는다.

## 스킬과 버프

데이터 모델, 로딩·검증·실행 흐름과 클래스 구조는 [스킬 시스템](skill-system.md)에서 자세히 다룬다.

스킬 정의는 Master DB의 `Skill` 표가 원본이다. 한 행이 스킬 하나이며 처리 방식(`Kind`), 대상(`Target`), 위력, 사거리, 쿨다운, 지속 시간, 버프 종류와 증가량, 요구 직업·레벨을 담는다. 서버는 종류별 처리기만 가지고 있으므로 표의 값을 바꾸면 다른 스킬이 되고 행을 추가하면 코드 변경 없이 새 스킬이 생긴다.

FieldServer는 시작할 때 DBWorker의 `internal/skills/list`로 정의를 한 번 읽어 메모리에 둔다. 클라이언트가 `SkillListRequest`를 보내면 그 캐릭터의 직업·레벨로 거른 목록을 돌려주고, `UseSkillRequest`는 Field 루프에서 다음 순서로 검증한다.

1. 알 수 없는 스킬, 직업·레벨이 맞지 않는 스킬, 전이 중인 캐릭터의 요청을 거절한다.
2. 남은 쿨다운을 확인한다. 여기까지 통과해야 쿨다운을 시작하므로 실패한 요청은 쿨다운을 소모하지 않는다.
3. 대상이 필요한 스킬은 같은 맵의 NPC 목록에서 대상을 찾고 자료의 사거리 안인지 확인한다.

검증을 통과하면 종류에 따라 NPC 피해, 자기 회복, 자기 버프를 적용한다. 피해는 Field가 소유한 NPC에 그 자리에서 적용하고 반격 피해를 다시 받는다. 버프는 종류마다 하나만 유지하며 같은 종류를 다시 걸면 지속 시간을 새로 시작하고, 만료는 Field tick에서 처리한다. 공격력 버프는 스킬 위력을, 이동 속도 버프는 한 tick 이동 거리를, 방어 버프는 받는 피해를 백분율로 조정한다. 결과는 시전자에게 `SkillUsed`로 보내고 성공한 시전은 그 캐릭터가 시야에 들어 있는 클라이언트에도 전파하며, 남은 버프는 `EntityEnter`와 상태가 바뀐 `EntityDelta`에 함께 실린다.

## AOI 동작

> **구현됐다(N01~N04).** 아래 설계 그대로 `FieldServer/World/SpatialGrid.cs`·`SessionVision.cs`·`AoiPublisher.cs`에 들어 있다.
> 구현 결과와 기준선 대비 개선폭, 그리고 만들면서 겪은 실패는 [AOI 구현과 측정된 개선폭](aoi-implementation.md)에 있다.

![캐릭터의 섹터 경계 이동에 따른 AOI 변경](assets/aoi-sector-movement.svg)

그림은 맵을 동일한 크기의 정사각형 섹터로 나누고, 현재 섹터와 인접한 8개 섹터를 AOI로 사용하는 반경 1 예시다. 캐릭터가 `C2` 안에서 움직이는 동안 관심 섹터 집합은 바뀌지 않는다. `C2`의 오른쪽 경계를 넘어 `D2`에 들어가는 순간 AOI가 `B~D` 열에서 `C~E` 열로 한 칸 이동한다.

이때 이전 AOI에만 남은 `B` 열의 엔티티는 `EntityLeave`, 두 AOI가 겹치는 `C·D` 열의 엔티티는 계속 유지되며 상태가 바뀐 경우에만 `EntityDelta`, 새 AOI에 포함된 `E` 열의 엔티티는 `EntityEnter` 대상이 된다. 즉 캐릭터가 섹터를 바꿨다고 기존 엔티티를 모두 제거하고 다시 보내지 않고, 두 관심 영역의 차이만 전송한다.

AOI 계산은 Gateway가 아니라 실제 월드 상태를 소유한 FieldServer가 담당한다. Gateway는 Field가 만든 세션별 이벤트를 해당 클라이언트에 중계한다.

### 내부 구조

| 구성 요소 | 보관하는 값 | 역할 |
| --- | --- | --- |
| Field 월드 상태 | 엔티티 ID, `MapId`, 위치, 외형과 상태 version | 이동·장비 변경 등 서버가 확정한 최신 상태의 원본이다. |
| Spatial grid | `MapId → Sector 좌표 → EntityId 집합` | 전체 엔티티를 매번 순회하지 않고 인접 섹터의 후보만 찾는 공간 인덱스다. |
| 세션 AOI 상태 | 현재 Sector, `VisibleEntityIds`, 마지막 전송 version | 클라이언트가 직전 tick까지 알고 있던 엔티티와 상태를 기억한다. |
| AOI 계산기 | 현재 섹터와 인접 섹터 범위 | 같은 맵의 후보를 합쳐 이번 tick의 `CurrentVisibleSet`을 만든다. |
| 가시성 비교기 | 이전 집합과 현재 집합 | 집합 차이와 상태 version을 비교해 Enter·Delta·Leave를 생성한다. |
| Bounded send queue | 세션별 미전송 이벤트 | 느린 클라이언트가 Field 전체 처리를 지연시키지 않도록 큐 상한과 병합 정책을 적용한다. |

개념적인 저장 형태는 다음과 같다. 실제 타입 이름과 셀 크기는 구현 시 설정으로 확정한다.

```text
MapId
└─ Sector(x, y)
   └─ EntityId → 현재 위치와 상태 version

SessionId
├─ CurrentSector
├─ VisibleEntityIds
└─ LastSentVersionByEntity
```

월드 좌표 `(x, y)`를 섹터 크기로 나눈 몫이 섹터 좌표가 된다. 예를 들어 `SectorX = floor(x / SectorWidth)`, `SectorY = floor(y / SectorHeight)`로 계산한다. 엔티티는 하나의 `MapId` 안에서 한 섹터에만 등록한다.

엔티티가 같은 섹터 안에서 이동하면 월드 상태만 바뀌고 grid 등록은 그대로 유지한다. 섹터 경계를 넘을 때는 이전 섹터에서 ID를 제거하고 새 섹터에 추가한다. `EntityId → 현재 Sector` 역방향 조회를 함께 두면 이 갱신을 전체 grid 탐색 없이 처리할 수 있다.

### Tick별 처리 순서

1. FieldServer가 이동 입력을 검증하고 권위 위치를 확정한다.
2. 섹터가 바뀐 엔티티만 spatial grid의 등록 위치를 갱신한다.
3. 각 세션의 `MapId`와 현재 Sector를 기준으로 현재 섹터와 설정된 반경의 인접 섹터를 조회한다.
4. 조회한 엔티티 ID를 합치고 중복을 제거해 `CurrentVisibleSet`을 만든다. 다른 `MapId`의 엔티티는 포함하지 않는다.
5. 직전 `PreviousVisibleSet`과 비교해 다음 이벤트를 만든다.
   - `Current - Previous`는 처음 보이기 시작한 엔티티이므로 `EntityEnter`로 전체 상태와 외형을 보낸다.
   - 두 집합의 교집합 중 상태 version이 바뀐 엔티티는 `EntityDelta`로 위치나 외형 등 변경된 필드만 보낸다.
   - `Previous - Current`는 시야에서 사라진 엔티티이므로 `EntityLeave`로 ID만 보내 제거한다.
6. 이벤트를 세션의 bounded send queue에 넣고 `CurrentVisibleSet`과 전송 version을 다음 비교 기준으로 저장한다.
7. Gateway가 큐에서 받은 이벤트를 대응하는 클라이언트 연결로 전달한다.

예를 들어 이전 가시 집합이 `{Player2, Npc1}`이고 현재 집합이 `{Player2, Npc1, Npc2}`이며 `Player2`가 이동했다면 `Npc2`에는 Enter, `Player2`에는 위치 Delta를 보내고 `Npc1`에는 아무 이벤트도 보내지 않는다. 다음 tick에 `Npc1`이 관심 영역 밖으로 나가면 Leave만 보낸다.

### 느린 클라이언트 처리

세션의 송신 속도가 생성 속도보다 느리면 같은 엔티티의 오래된 위치 Delta는 전송 가치가 없으므로 최신 위치 하나로 합친다. Enter와 Leave처럼 클라이언트의 가시 집합을 바꾸는 이벤트는 순서를 보존한다. 병합 후에도 큐 상한을 넘으면 해당 연결을 종료해 한 클라이언트의 지연이 Field tick이나 다른 세션으로 전파되지 않게 한다.

### 맵 전이와의 관계

AOI는 하나의 `MapId` 안에서만 계산한다. 섹터 경계 이동은 같은 Field 안에서 spatial grid 등록과 가시 집합만 바꾸지만, Map 1에서 Map 2로 넘어가는 것은 서로 다른 FieldServer 사이의 route 소유권 전이다.

맵 전이에서는 기존 prepare·commit·activate 절차가 먼저 route 소유권을 바꾼다. 전이 완료 후 이전 Field의 AOI 상태를 폐기하고 새 Field에서 빈 `PreviousVisibleSet`으로 계산을 시작하므로, 새 맵에서 보이는 엔티티는 첫 `EntityEnter`로 전달된다. AOI는 맵 전이 프로토콜을 대신하지 않고 맵 안의 가시 범위만 줄인다.

## 맵 전이

Map 1과 Map 2는 서로 다른 FieldServer가 담당한다. 경계를 넘을 때 Gateway와 두 Field는 다음 상태 전이를 사용한다.

```mermaid
sequenceDiagram
    participant S as Source Field
    participant G as Gateway
    participant T as Target Field

    S->>G: transfer prepare 요청
    G->>T: 대상 입장 준비
    T-->>G: prepared
    G->>S: source commit
    S-->>G: 저장·writer 인계 완료
    G->>T: activate
    T-->>G: 새 route epoch snapshot
```

준비 단계가 실패하고 source가 아직 세션을 유지할 수 있으면 Gateway는 cancel을 보내 이동 동결을 해제한다. 성공한 전이에서는 route epoch가 증가하므로 이전 Field에서 늦게 도착한 패킷이나 snapshot을 무시할 수 있다.

## 프로토콜과 신뢰 경계

- 클라이언트에서 LoginServer까지는 공개 HTTP이며, 로그인 뒤 게임 통신은 Gateway의 공개 TCP만 사용한다.
- CharacterInfo, DBWorker, Field와 NPC의 HTTP 엔드포인트는 내부 전용이며 `X-Internal-Key`, 서비스 역할과 `WorldId` 일치를 검사한다.
- Gateway와 Field 사이의 게임 링크도 내부 키와 서비스 식별자를 검증한다.
- 클라이언트 입력과 외형 값을 신뢰하지 않는다. 인증, 위치, 장비와 저장 결과는 서버가 확정한다.
- 내부 키와 DB 비밀번호는 환경변수 또는 운영 비밀 저장소에서 주입한다.

## 확장 단위와 현재 경계

- GatewayServer는 동일 월드에 여러 인스턴스를 둘 수 있다. 일회용 ticket과 계정 임대를 Redis에서 원자적으로 처리해 인스턴스 간 접속을 조정한다.
- FieldServer는 맵 **그리고 채널** 단위로 나눈다(X01). Gateway의 route 열쇠가 `(MapId, ChannelId)` 라 같은 맵을 여러 Field 가 나눠 맡는다.
- DBWorkerServer와 Game DB는 월드별로 분리한다. 이 구조가 월드 간 데이터와 장애 경계를 만든다.
- NPCServer의 임대는 **맵 단위**다(X02). 여러 인스턴스가 맵을 나눠 맡고, 임대가 만료되면 그 맵만 다른 인스턴스가 이어받는다.
- Field route 는 **등록소(Redis)** 에서 온다(X02). Field 를 붙이고 떼는 데 Gateway 재시작이 필요 없다.
  Gateway 주소(클라이언트가 접속할 곳)는 여전히 Master DB 의 `World` 표가 갖는다. 배포 토폴로지는 `tools/deploy/deployment.json` 이 담는다(O02).
- 관심 영역 기반 delta 동기화(N), 세션 재개, 성장·보상, 캐릭터별 스킬 습득, 채팅·파티·친구·길드·상점·우편·거래·퀘스트·랭킹(C)은 구현되어 있다.
- 정상 종료(drain)·배포 절차·마이그레이션 도구·백업/복구·운영 API·게임 로그(O)도 구현되어 있다. 절차는 [운영 런북](operations-runbook.md)에 있다.
- **컨테이너는 쓰지 않는다.** `docker/` 아래 파일은 작성만 했고 검증하지 않으며, 배포 경로는 `tools/deploy/*` 하나다.
- 서비스 디스커버리, 채널·인스턴스 던전, 접속 대기열, 클라이언트 강제 업데이트, DB 색인·N+1·읽기 복제는 7단계에서 구현했다.
  결과와 트레이드오프는 [확장](scale-out.md)에 있다. 자동 재배치(오케스트레이터)는 여전히 범위 밖이다.
- 클라이언트 공개 구간은 Login HTTPS 지문 고정과 Gateway ECDHE(P-256)+AES-GCM으로 봉인한다. [보안](security.md) 3.3을 본다.

Gateway의 dispatcher와 큐 등 컴포넌트 내부 설계는 [Gateway 상세 아키텍처](../GatewayServer/ARCHITECTURE.md)를 참고한다.

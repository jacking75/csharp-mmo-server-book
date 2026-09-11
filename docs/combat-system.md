# 전투와 성장 시스템

이 문서는 로드맵 2단계(G01~G06)에서 만든 **전투·성장 루프**의 데이터 모델, 권위 경계, 계산 흐름과 트레이드오프를 설명한다. 스킬 자체의 구조는 [스킬 시스템](skill-system.md)에, 서버 전체 구성은 [서버 아키텍처](architecture.md)에 있다.

목표는 하나다 — **"싸운다 → 보상 → 강해진다"를 닫는 것.** 2단계 이전에는 이 고리가 세 군데에서 끊겨 있었다.

| 끊긴 곳 | 이전 | 지금 |
| --- | --- | --- |
| 수치가 코드에 박혀 있었다 | 최대 HP 100, 공격 10, NPC HP 30, 반격 5가 전부 `const` | Master DB `ClassStat`·`NpcType`·`LevelExp`·`NpcDrop` 표 |
| 죽어도 아무 일이 없었다 | HP 0 → 즉시 만피로 스폰 이동 | 사망 상태를 저장하고 부활을 요청받는다 |
| 이겨도 아무것도 얻지 못했다 | 처치 보상 코드 0건 | 경험치·레벨·골드·드롭을 한 트랜잭션으로 지급 |

---

## 1. 설계 원칙

1. **수치는 데이터, 규칙은 코드.** 밸런스를 바꾸는 데 재컴파일이 필요하면 그것은 밸런스가 아니라 코드다.
2. **클라이언트가 보낸 피해량은 어떤 경로로도 쓰지 않는다.** 클라이언트가 보내는 것은 "누구를 공격한다"는 의사뿐이고, 얼마나 아픈지는 서버가 정한다.
3. **네트워크 왕복은 게임 루프 안에 들어오지 않는다.** 이것이 G05에서 NPC 전투 권위를 옮긴 이유다.
4. **경제를 바꾸는 쓰기는 멱등하다.** 게임 경제에서 멱등성은 곧 아이템 복사 버그 방지다.

---

## 2. 데이터 모델

### 2.1 Master DB — 밸런스 표 (G01)

master 사다리의 5번 마이그레이션에서 추가되었다(`database/migrations/{sqlite,mysql,postgresql}/master/0005_*.sql`). 값의 원본은 `data/master/*.csv` 이며 기획 자료 파이프라인이 반영한다([기획 데이터 파이프라인](data-pipeline.md)).

```sql
CREATE TABLE ClassStat (          -- 직업·레벨별 기본 능력치
    ClassCode        INTEGER,     -- 0=전사 1=마법사 2=궁수
    Level            INTEGER,
    MaxHp            INTEGER,
    Attack           INTEGER,
    Defence          INTEGER,
    MoveSpeed        REAL,        -- 초당 픽셀
    AttackRange      REAL,        -- 기본 공격 사거리(픽셀)
    AttackCooldownMs INTEGER,
    PRIMARY KEY (ClassCode, Level)
);

CREATE TABLE LevelExp (           -- 이 레벨에서 다음 레벨로 가는 데 필요한 경험치
    Level   INTEGER PRIMARY KEY,
    NeedExp INTEGER              -- 0이면 최고 레벨
);

CREATE TABLE NpcType (            -- NPC 종류별 능력치와 보상
    NpcTypeId        INTEGER PRIMARY KEY,
    Name             TEXT,
    MaxHp            INTEGER,
    Attack           INTEGER,
    Defence          INTEGER,
    ExpReward        INTEGER,
    GoldReward       INTEGER,
    RespawnMs        INTEGER,
    AttackCooldownMs INTEGER
);

CREATE TABLE NpcDrop (            -- NpcTypeId를 잡았을 때 ItemCode가 나올 확률
    NpcTypeId INTEGER,
    ItemCode  INTEGER,
    Permille  INTEGER,            -- 천분율(1~1000)
    PRIMARY KEY (NpcTypeId, ItemCode)
);

ALTER TABLE Item ADD MaxStack INTEGER NOT NULL DEFAULT 1;  -- 1이면 스택 불가
```

> **표 이름을 `DropTable`이 아니라 `NpcDrop`으로 한 이유**: `DropTable`은 SQL의 `DROP TABLE`과 눈으로 구분되지 않아 로그·쿼리·리뷰에서 계속 사람을 멈추게 한다. 로드맵의 이름을 그대로 쓰지 않고 바꾼 유일한 곳이다.

#### 초기 밸런스 값

`ClassStat`은 3직업 × 10레벨 = 30행이다. 레벨당 증가폭은 아래와 같고, 1레벨 전사 값(HP 100 / 공격 10 / 사거리 80)은 **2단계 이전 코드 상수와 같게** 잡았다 — 데이터로 옮기는 변경 자체가 밸런스를 바꾸지 않게 하기 위해서다.

| 직업 | 1레벨 HP | 레벨당 HP | 1레벨 공격 | 레벨당 공격 | 1레벨 방어 | 레벨당 방어 | 이동 속도 | 사거리 | 공격 쿨다운 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 전사(0) | 100 | +20 | 10 | +3 | 5 | +2 | 240 | 80 | 600ms |
| 마법사(1) | 80 | +12 | 8 | +2 | 3 | +1 | 250 | 90 | 700ms |
| 궁수(2) | 90 | +15 | 9 | +3 | 4 | +1 | 260 | 120 | 500ms |

| NpcTypeId | 이름 | HP | 공격 | 방어 | 경험치 | 골드 | 리스폰 | 공격 쿨다운 | 드롭 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | 슬라임 | 30 | 5 | 1 | 25 | 3 | 5s | 1000ms | 슬라임 젤리 60%, 전사형 모자 3% |
| 2 | 들개 | 45 | 8 | 2 | 40 | 6 | 7s | 900ms | 들개 가죽 50%, 전사형 무기 2.5% |
| 3 | 훈련 허수아비 | 60 | 0 | 4 | 15 | 0 | 3s | 1500ms | 낡은 나뭇조각 40% |

`LevelExp`는 1→2가 100, 이후 240 / 430 / 680 / 1000 / 1400 / 1900 / 2500 / 3200이고 10레벨이 상한이다(`NeedExp = 0`).

### 2.2 Game DB — 캐릭터가 들고 다니는 상태

스키마 버전 4에서 추가되었다(`database/migrations/{sqlite,mysql,postgresql}/game/0004_combat_game.sql`).

```sql
ALTER TABLE CharacterRuntime ADD Hp           INTEGER NOT NULL DEFAULT 0;  -- 0 이하 + 살아 있음 = "아직 저장한 적 없음"
ALTER TABLE CharacterRuntime ADD DeadAtUnixMs INTEGER NOT NULL DEFAULT 0;  -- 0이면 살아 있다
ALTER TABLE CharacterItem    ADD Quantity     INTEGER NOT NULL DEFAULT 1;
ALTER TABLE NpcSpawn         ADD NpcTypeId    INTEGER NOT NULL DEFAULT 1;

CREATE TABLE CharacterSkill (     -- 이 캐릭터가 실제로 배운 스킬 (G06)
    CharacterId     INTEGER,
    SkillId         INTEGER,
    SkillLevel      INTEGER NOT NULL DEFAULT 1,
    LearnedAtUnixMs INTEGER NOT NULL,
    PRIMARY KEY (CharacterId, SkillId)
);
```

**사망 여부를 `Hp = 0`이 아니라 `DeadAtUnixMs > 0`으로 표현한 이유**: 마이그레이션으로 새로 생긴 `Hp` 컬럼은 기존 행에서 기본값 0으로 채워진다. `Hp = 0`을 사망으로 읽으면 **이미 있던 모든 캐릭터가 죽은 채로 부활한다.** 사망을 별도 컬럼으로 두면 "HP가 0이면서 사망 시각이 없다 = 한 번도 저장한 적 없다 → 만피로 시작"이라는 판정이 자연스럽게 성립한다(`PlayerState.Hp`).

---

## 3. 권위 경계 — 누가 무엇을 소유하는가 (G05)

2단계에서 가장 크게 바뀐 것은 수치가 아니라 **소유권**이다.

### 이전: NPC HP를 NPCServer가 소유했다

```
플레이어 공격 → Field 틱 → HTTP POST /internal/npcs/damage → NPCServer 큐 → 100ms 루프가 처리 → HTTP 응답 → Field 틱
```

공격 한 번마다 서버 간 HTTP 왕복이 **50ms 게임 루프 안에** 있었다. `AttackNpcRequest`에는 쿨다운조차 없어 무제한 연타가 가능했고, 부하가 걸리면 이 경로가 가장 먼저 무너진다. 게다가 NPC 한 마리를 Field(위치 사본)와 NPCServer(HP·위치 원본)가 나눠 들고 있어 "지금 저 NPC의 진짜 상태"를 한 곳에서 말할 수 없었다.

### 지금: 활성 맵의 NPC는 Field가 통째로 소유한다

```mermaid
flowchart LR
    subgraph Field["FieldServer (맵 1을 맡음)"]
        Tick["50ms 틱"] --> Npc["FieldNpc<br/>위치·HP·사망·리스폰"]
        Tick --> Player["PlayerState<br/>HP·버프·쿨다운"]
    end
    subgraph NpcSrv["NPCServer"]
        Loop["100ms 루프<br/>Field 없는 맵만"]
    end
    DB[("Game DB")]
    Master[("Master DB")]

    Field -. "시작 시 1회<br/>NpcSpawn / 밸런스 표" .-> DBW[DBWorkerServer]
    Field -- "처치 보상 (한 트랜잭션)" --> DBW
    Loop -- "lease · 위치 저장" --> DBW
    DBW --> DB
    DBW --> Master
```

- **FieldServer**가 `ServedMapIds`에 해당하는 NPC의 이동·HP·사망·리스폰·반격을 전부 자기 틱 안에서 처리한다(`FieldNpc`). 전투 경로에 HTTP가 **한 번도** 들어가지 않는다.
- **NPCServer**는 월드 owner lease를 유지하면서 `ActiveMapIds`에 **없는** 맵 — 즉 Field가 맡지 않은 맵 — 의 순찰과 위치 저장만 한다. 개발 구성에서는 맵 1·2를 모두 Field가 맡으므로 NPCServer가 도는 NPC는 0마리다(로그의 `NpcCount=0`이 그 뜻이다).
- 없어진 것: Field의 `POST /internal/npcs/snapshot`, NPCServer의 `POST /internal/npcs/damage`, `NpcClient`, `NpcCombatQueue`, `Field:NpcServerUrl`·`Field:NpcInternalKey` 설정.

**트레이드오프**: 활성 맵의 NPC 위치는 이제 DB에 저장되지 않는다. Field를 재시작하면 NPC가 스폰 지점에서 다시 시작한다. NPC 좌표는 잃어도 플레이어에게 손해가 없는 값이고, 저장하려면 맵별 owner lease를 새로 만들어야 해서 얻는 것보다 비용이 크다. 상용 서버라면 이 판단은 "NPC가 죽은 상태를 재시작 후에도 유지해야 하는가"(예: 필드 보스)에서 갈린다.

**스폰 자료를 NPCServer가 아니라 DBWorker에서 읽는 이유**: 로드맵은 NPCServer를 "스폰 기준 자료 관리자"로 그렸지만, 이 프로젝트에서 DB에 접근하는 유일한 서버는 DBWorker라는 관례가 이미 있다(스킬·장비·캐릭터 전부). NPCServer를 경유시키면 같은 자료가 DB→NPC→Field로 두 번 흐르고 Field의 기동이 NPCServer에 묶인다. 관례를 지키는 쪽을 택했고, 대신 lease가 필요 없는 읽기 전용 엔드포인트 `POST /internal/npcs/spawns`를 새로 열었다.

---

## 4. 능력치 계산 (G02)

최종 능력치는 세 겹이다.

```
최종 공격력 = (ClassStat[직업, 레벨].Attack + 장착 장비 Attack 합) × (1 + 공격력 버프% / 100)
최종 방어력 =  ClassStat[직업, 레벨].Defence + 장착 장비 Defence 합
최대 HP     =  ClassStat[직업, 레벨].MaxHp
```

`PlayerState`가 이 합산을 **dirty 플래그**로 캐시한다(`_statsDirty`). 다시 계산해야 하는 시점은 셋뿐이다.

| 시점 | 메서드 |
| --- | --- |
| 장비 변경 | `ChangeEquipment` |
| 레벨업 | `ApplyReward` (레벨이 바뀌었을 때만) |
| 최초 접근 | 생성 직후 첫 `EnsureStats()` |

버프는 캐시에 넣지 않는다. 버프는 매 틱 만료될 수 있어 캐시를 무효화하는 시점이 곧 "매 틱"이 되므로, 캐시하지 않고 읽을 때 곱하는 편이 단순하고 빠르다. 즉 **캐시하는 것은 "느리게 변하는 합", 곱하는 것은 "빠르게 변하는 배수"** 다.

### 피해 공식

`FieldServer/World/CombatFormula.cs` — 함수 두 개가 전부다.

```csharp
public static int Damage(int attack, int defence) => Math.Max(1, attack - defence);
public static int Reduce(int damage, int percent)  => Math.Max(1, damage - damage * percent / 100);
```

- 플레이어 → NPC 기본 공격: `Damage(player.Attack, npc.Type.Defence)`
- 플레이어 → NPC 스킬: `Damage(player.Attack + skill.Power, npc.Type.Defence)` — 스킬 위력은 공격력 **위에** 얹힌다
- NPC → 플레이어 반격: `Reduce(Damage(npc.Type.Attack, player.Defence), 방어 버프%)`

**최소 1 피해를 보장하는 이유**: 방어가 공격보다 높아지는 순간 전투가 영원히 끝나지 않는다. 교착은 버그보다 나쁘다 — 아무도 오류로 신고하지 않기 때문이다.

**의도적으로 넣지 않은 것**: 크리티컬, 명중·회피, 속성 저항, 레벨 차 보정. 공격과 방어 두 축만으로 "공식이 들어갈 자리"를 만드는 것이 2단계의 목표다. 상용 서버라면 여기에 명중 판정과 난수 폭이 들어간다.

---

## 5. 사망과 부활 (G03)

```mermaid
sequenceDiagram
    participant C as 클라이언트
    participant F as FieldServer
    participant D as DBWorkerServer

    F->>F: NPC 반격 → PlayerState.ApplyDamage
    Note over F: HP 0 → DeadAtUnixMs = 지금(벽시계)
    F-->>C: PlayerDied (같은 맵 전체, ReviveWaitMs 포함)
    F->>D: 즉시 저장 (Hp=0, DeadAtUnixMs)
    Note over C: 이동·스킬·공격 입력이 서버에서 전부 거절된다
    C->>F: ReviveRequest (R 키)
    alt 대기 시간이 지나지 않음
        F-->>C: PlayerRevived(Result=TooEarly)
    else
        F->>F: Hp = MaxHp, 버프 제거, 스폰으로 이동
        F-->>C: PlayerRevived + CharacterProgress
        F->>D: 즉시 저장
    end
```

### 무엇을 저장하고 무엇을 버리는가

이 선택은 상용 게임에서도 갈린다. 이 프로젝트의 결정과 이유는 다음과 같다.

| 상태 | 저장? | 이유 |
| --- | --- | --- |
| HP | **저장** | 저장하지 않으면 "위험할 때 접속 종료"가 회복 수단이 된다. 전투의 긴장이 사라진다. |
| 사망 여부·사망 시각 | **저장** | 같은 이유. 죽자마자 재접속해 사망을 지우는 길을 막는다. |
| 경험치·레벨·골드·아이템 | **저장** | 성장 그 자체다. DBWorker 트랜잭션이 원본을 갱신한다. |
| 습득한 스킬 | **저장** | 캐릭터의 영구 자산이다. |
| 버프 | 버림 | 지속 시간이 수 초~수십 초다. 접속 종료를 건너 이어 붙이면 "로그아웃으로 버프 아끼기"가 생긴다. |
| 스킬 쿨다운 | 버림 | 저장하면 재접속마다 쿨다운 계산에 서버 시각 동기화가 걸린다. 얻는 것(연타 방지)에 비해 비용이 크다. 대신 **기본 공격 쿨다운은 인메모리로 항상 존재**하므로 재접속으로 얻는 이득은 스킬 한 번뿐이다. |

**부활을 자동이 아니라 요청으로 만든 이유**: 자동 부활은 서버가 플레이어의 준비 상태를 모른 채 위치를 옮긴다. 요청 방식이면 대기 시간 판정은 서버가 그대로 쥔 채(`ReviveReady`) 시점만 플레이어가 고른다. 대기 시간은 `Field:ReviveWaitSeconds`(기본 5초) 설정이다.

**사망 직후 즉시 저장하는 이유**: 주기 저장(5초)에만 맡기면 "죽고 4초 안에 프로세스를 강제 종료"라는 창이 남는다. 사망과 부활은 그 순간 저장한다.

---

## 6. 처치 보상과 멱등성 (G04)

```mermaid
sequenceDiagram
    participant F as FieldServer (틱)
    participant DP as DbOperationProcessor
    participant D as DBWorkerServer
    participant G as Game DB

    F->>F: NPC HP 0 → DeathSequence++ → 드롭 확률 굴림
    F->>DP: CombatRewardRequest(RequestId = kill:{world}:{npc}:{seq} 해시)
    DP->>D: POST /internal/combat/reward
    D->>G: BEGIN
    D->>G: OperationReceipt 조회 → 있으면 그대로 재생하고 끝
    D->>G: OperationReceipt 예약(INSERT)
    D->>G: lease 확인(OwnerId·OwnerEpoch·만료)
    D->>G: Exp += , 레벨업 반복, Gold +=
    D->>G: 아이템 지급(스택 우선, 칸 상한 확인)
    D->>G: 새로 조건을 만족한 CharacterSkill INSERT
    D->>G: OperationReceipt 완료(응답 JSON 저장)
    D->>G: COMMIT
    D-->>F: CombatRewardData
    F-->>F: PlayerState.ApplyReward → NpcKilled·CharacterProgress 브로드캐스트
```

### 멱등 키

```csharp
// FieldRuntime.KillRequestId
Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"kill:{worldId}:{npcId}:{deathSequence}")).AsSpan(0, 16))
```

`{worldId}:{npcId}:{deathSequence}`가 "이 세계에서 저 NPC의 n번째 죽음"을 유일하게 가리킨다. 이것을 SHA-256으로 접어 앞 16바이트를 16진수 32자로 쓴다.

**32자로 맞춘 이유**: 기존 `OperationReceipt.RequestId`가 `CHAR(32)`이고 검증이 `Guid.TryParseExact(id, "N")`이다. 새 키 형식을 위해 표와 검증을 바꾸는 대신 기존 영수증 구조를 그대로 재사용했다. 캐릭터 생성·삭제·장비 변경이 쓰던 그 구조다.

`DeathSequence`는 `FieldNpc`가 죽을 때마다 올린다. 이미 죽은 NPC를 다시 때려도 `TakeDamage`가 0을 돌려주므로 순번이 두 번 오르지 않는다.

### 두 번 보내면 어떻게 되는가

| 경우 | 결과 |
| --- | --- |
| 같은 요청을 그대로 재전송 | 영수증의 저장된 응답을 **그대로 재생**한다. 경험치·골드·아이템이 다시 들어가지 않는다. |
| 같은 RequestId로 내용이 다른 요청 | `PayloadHash`가 달라 `RequestConflict`로 거절한다. |
| lease를 잃은 뒤 보낸 요청 | `OwnershipMismatch`. 다른 Field가 캐릭터를 쥐고 있으면 보상이 들어가지 않는다. |

드롭은 Field가 `Random.Shared`로 굴린다. 즉 **재시도가 아니라 재요청이면 드롭 내용이 달라져 `RequestConflict`가 된다** — 어느 쪽이든 보상이 두 번 들어가는 경로는 없다. 드롭 굴림을 처치 키로 시드하면 재요청도 완전히 같아지지만, 그러면 "저 NPC의 3번째 죽음은 항상 같은 것을 떨어뜨린다"가 되어 예측 가능해진다. 멱등성은 이미 영수증이 보장하므로 예측 불가능 쪽을 택했다.

### 레벨업

경험치는 한 번에 여러 레벨을 넘을 수 있으므로 반복문으로 처리한다.

```csharp
while (levels.TryGetValue(level, out var need) && need > 0 && exp >= need) { exp -= need; level++; }
```

`NeedExp = 0`인 레벨(최고 레벨)에서 반복이 멈추고, 남은 경험치는 그대로 쌓인다. 레벨이 오르면 `PlayerState.ApplyReward`가 능력치 캐시를 무효화하고 HP를 가득 채운다.

**레벨 곡선을 Master DB에서 읽는데 캐릭터는 Game DB에 있다.** 두 DB에 걸친 트랜잭션은 만들 수 없으므로, 레벨 곡선·아이템 스택 상한·스킬 정의는 **Game 트랜잭션을 열기 전에** Master에서 읽는다. 이 세 가지는 운영 중 바뀌지 않는 정적 참조 자료라 트랜잭션 경계 밖에서 읽어도 안전하다. 장비 카탈로그가 이미 쓰던 방식과 같다.

---

## 7. 인벤토리와 드롭 (G05)

- **용량**: `DBWorker:InventoryCapacity`(기본 64). `CharacterItem`의 `Status = 0`인 행 수로 센다.
- **스택**: `Item.MaxStack > 1`이면 여유 있는 기존 칸의 `Quantity`를 올린다. 채울 칸이 없으면 새 칸을 쓴다.
- **가득 찼을 때**: 지급하지 못한 드롭은 **버린다.** 응답의 `InventoryFull = true`가 그 사실을 알리고, `NpcKilled` 패킷으로 클라이언트에 "인벤토리가 가득 차 아이템을 놓쳤습니다"가 뜬다. 바닥에 떨어뜨리지 않는 이유는 바닥 아이템 오브젝트·소유권·수명이 전부 새 시스템이기 때문이다(2단계 경계 밖).
- **버리기**: `DiscardItemRequest` → `CharacterItem.Status = 2`. 삭제하지 않는 이유는 아이템 이력을 남기기 위해서다. **장착 중인 아이템은 버릴 수 없다** — 먼저 벗어야 한다.
- 인벤토리 카탈로그는 장비 7종 + `Material` 타입이다. 캐릭터 생성 시 넣는 외형 아이템(`BasicLook`)은 인벤토리에 나오지 않는다.

기본 공격 쿨다운은 `ClassStat.AttackCooldownMs`에서 온다(전사 600ms). 서버가 `PlayerState.AttackReady`로 판정하므로 클라이언트를 고쳐도 연타할 수 없다.

---

## 8. 캐릭터별 스킬 습득 (G06)

`skill.Allows(직업, 레벨)`만으로 사용 가능하던 것을 **습득 여부**로 한 겹 더 막는다.

| 시점 | 처리 |
| --- | --- |
| 캐릭터 생성 | `CharacterRepository.StartingSkillsAsync`가 시작 레벨 조건을 만족하는 스킬을 `CharacterSkill`에 넣는다(전사 기준 1001·1002·1003·9001·9002). |
| 레벨업 | 보상 트랜잭션 안에서 `RequiredLevel`이 (이전 레벨, 새 레벨] 구간에 든 스킬을 넣는다. |
| 입장 | `RuntimeData.LearnedSkillIds`로 실려 와 `PlayerState._learnedSkills`가 된다. |
| 사용 검증 | `AcceptSkill`이 `skill.Allows(...) && player.HasLearned(...)`를 함께 본다. |
| 목록 응답 | `SkillCatalog.Learned(...)`가 습득한 것만 돌려준다. |

**스킬북이 아니라 레벨업 자동 습득을 고른 이유**: 스킬북은 아이템 사용 시스템(소모·사용 조건·실패 처리)을 먼저 요구한다. 자동 습득은 표 한 개와 조건 한 줄로 끝나고, 나중에 스킬북을 넣더라도 `CharacterSkill`에 행을 넣는 경로가 하나 더 생기는 것뿐이라 지금 구조를 버리지 않는다.

---

## 9. 패킷

`SharedProtocol/CombatPackets.cs`, `SharedProtocol/PacketId.cs`.

| PacketId | 값 | 방향 | 본문 |
| --- | --- | --- | --- |
| `AttackNpcRequest` | 1401 | C → F | `NpcId` |
| `PlayerDied` | 1406 | F → C(맵 전체) | `CharacterId`, `KillerNpcId`, `ReviveWaitMs` |
| `ReviveRequest` | 1407 | C → F | (빈 요청) |
| `PlayerRevived` | 1408 | F → C(맵 전체) | `Result`, `CharacterId`, `Hp`, `X`, `Y` |
| `CharacterProgress` | 1409 | F → C(본인) | `Level`, `Exp`, `NeedExp`, `Gold`, `MaxHp`, `Attack`, `Defence` |
| `NpcKilled` | 1410 | F → C(맵 전체) | `NpcId`, `KillerCharacterId`, `Exp`, `Gold`, `ItemCodes`, `InventoryFull`, `RespawnMs` |
| `DiscardItemRequest` | 1411 | C → F | `CommandId`, `CharacterItemId` |
| `DiscardItemResponse` | 1412 | F → C(본인) | `Result`, `CommandId`, `State` |

생사는 `EntityEnter`와 `EntityDelta`의 상태 묶음에 실려, 시야 안의 다른 캐릭터가 죽은 것도 보인다(N02).

`CharacterProgress`는 입장 직후, 처치 보상 후, 레벨업 후, 장비 변경 후에 시전자에게만 간다. 브로드캐스트하지 않는 이유는 남의 경험치·골드가 다른 플레이어에게 필요한 정보가 아니기 때문이다.

Gateway는 이 패킷들을 전혀 해석하지 않는다. `CombatHandler`가 클라이언트→Field 방향을 그대로 넘기고, `FieldGameConnectionManager`의 화이트리스트가 Field→클라이언트 방향을 통과시킨다.

---

## 10. 클래스 구조

```mermaid
classDiagram
    class StatCatalog {
        +Loaded : bool
        +MaxLevel : int
        +Load(stats, levels)
        +For(classCode, level) ClassStatData
        +NeedExp(level) long
    }
    class NpcTypeCatalog {
        +Loaded : bool
        +Load(types, drops)
        +For(npcTypeId) NpcTypeData
        +RollDrops(npcTypeId, random) int[]
    }
    class CombatFormula {
        +Damage(attack, defence)$ int
        +Reduce(damage, percent)$ int
    }
    class PlayerState {
        -_statsDirty : bool
        +MaxHp / Attack / Defence / MoveSpeed / AttackRange
        +Hp : int
        +DeadAtUnixMs : long
        +ApplyDamage(damage, nowUnixMs, out died) int
        +Revive(x, y)
        +ReviveReady(wait, nowUnixMs) bool
        +ApplyReward(reward)
        +HasLearned(skillId) bool
        +AttackReady(timestamp) bool
    }
    class FieldNpc {
        +Hp : int
        +DeathSequence : long
        +Tick(timestamp)
        +TakeDamage(damage, timestamp) int
        +TryBeginAttack(timestamp) bool
    }
    class FieldWorld {
        +LoadNpcs(spawns)
        +TryGetNpc(npcId) bool
        +Tick(timestamp)
        +CollectVisible(viewer, radius, players, npcs)
    }
    class FieldRuntime {
        -AttackNpcAsync(...)
        -Strike(player, npc, power, ts) Kill
        -Retaliate(player, npc, ts)
        -GrantKillRewardAsync(...)
        -ReviveAsync(...)
        +KillRequestId(world, npc, seq)$ string
    }
    class CombatRepository {
        +CatalogAsync(token)
        +RewardAsync(request, token)
        +DiscardAsync(request, token)
    }

    FieldRuntime o-- StatCatalog
    FieldRuntime o-- NpcTypeCatalog
    FieldRuntime o-- FieldWorld
    FieldWorld *-- PlayerState
    FieldWorld *-- FieldNpc
    PlayerState ..> StatCatalog : 능력치 조회
    PlayerState ..> CombatFormula
    FieldNpc ..> NpcTypeCatalog : 종류 자료
    FieldRuntime ..> CombatRepository : DBWorker HTTP
```

## 11. 프로젝트 구조

```text
SharedProtocol/CombatDtos.cs                    — 밸런스 표 DTO, 보상·버리기 요청
SharedProtocol/CombatPackets.cs                 — 사망·부활·성장·처치 패킷
DBWorkerServer/CombatRepository.cs              — 밸런스 표 조회, 보상 트랜잭션, 버리기
DBWorkerServer/NpcRepository.SpawnsAsync        — lease 없는 NPC 배치 조회
DBWorkerServer/CharacterRepository.cs           — HP·사망 시각 영속화, 시작 스킬 지급, 장비 능력치 합
FieldServer/World/StatCatalog.cs                — ClassStat·LevelExp 캐시
FieldServer/World/NpcTypeCatalog.cs             — NpcType·NpcDrop 캐시, 드롭 굴림
FieldServer/World/CombatFormula.cs              — 피해 공식
FieldServer/World/FieldNpc.cs                   — Field가 소유하는 NPC
FieldServer/World/PlayerState.cs                — 능력치 합산 캐시, HP·사망·성장·습득 스킬
FieldServer/World/FieldRuntime.cs               — 공격·스킬·보상·부활·버리기 오케스트레이션
NPCServer/Simulation/NpcLoop.cs                 — Field 없는 맵만 순찰·저장
database/migrations/*/master/                   — 밸런스 표 스키마
data/master/*.csv                               — 밸런스 값의 원본(C07)
tests/UnitTests/{CombatStat,PlayerDeath,Progression,FieldNpc}Tests.cs — 계산식·사망·성장·NPC 규칙
```

## 12. 확장 방법

**값 확장 (코드 변경 불필요, Field 재시작만 필요)**

- 밸런스 조정: `ClassStat`·`NpcType`·`LevelExp`·`NpcDrop`을 UPDATE한다.
- 새 NPC 종류: `NpcType`에 행을 넣고 `NpcSpawn.NpcTypeId`가 가리키게 한다.
- 새 드롭: `NpcDrop`에 행을 넣는다. `Item`에 없는 코드는 무시된다.
- 레벨 상한: `LevelExp`에 행을 추가한다. `ClassStat`에 해당 레벨 행이 없으면 가장 가까운 낮은 레벨 값을 쓴다.

**행동 확장 (코드 변경 필요)**

- 크리티컬·회피: `CombatFormula`에 인자를 늘리고 `ClassStat`에 컬럼을 추가한다.
- NPC 선공·추적: `FieldNpc.Tick`에 인지 반경과 목표 추적을 넣는다. 지금은 **맞았을 때만 반격**한다.
- 바닥 드롭 아이템: 인벤토리가 가득 찼을 때 버리는 대신 맵에 오브젝트를 두려면 소유권·수명·습득 패킷이 새로 필요하다.

## 13. 알려진 한계

- **NPC는 선공하지 않는다.** 반격만 한다. 추적 AI가 없으므로 플레이어는 때리고 물러나기를 반복해 안전하게 이길 수 있다.
- **활성 맵 NPC의 위치·HP는 저장되지 않는다.** Field 재시작 시 전부 스폰 지점에서 만피로 다시 시작한다(3절의 트레이드오프).
- **드롭이 기여도를 모른다.** 파티 경험치 분배(C02)는 구현됐지만 아이템 드롭은 마지막 타격을 넣은 한 명이 전부 가져간다.
- **스킬 쿨다운과 버프는 저장하지 않는다.** 재접속으로 스킬 한 번을 아낄 수 있다(5절의 트레이드오프).
- **경험치·골드 값은 기획 데이터 검증(C07)을 지난다.** 다만 런타임의 별도 경제 상한은 없으므로 승인된 `NpcType` 값이 그대로 보상에 들어간다.
- **인벤토리 정렬·분할·합치기가 없다.** 스택은 지급할 때 자동으로 채우기만 한다.

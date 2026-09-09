# 스킬 시스템

이 문서는 데이터 드리븐(data-driven)으로 구현된 스킬 시스템의 데이터 모델, 로딩·실행 흐름과 다른 시스템과의 연동을 설명한다. 전투 수치·성장·사망은 [전투와 성장 시스템](combat-system.md)에, 서버 전체 구성은 [서버 아키텍처](architecture.md)에, 실행법은 [프로젝트 사용 안내](usage.md)에 있다.

## 설계 원칙

스킬은 서버 코드가 아니라 **Master DB의 `Skill` 표**로 정의한다. 서버는 `Kind`(피해/회복/버프) 별 처리기만 가지고 있고, 나머지는 모두 표의 값이다.

- 표의 값만 바꾸면 다른 스킬이 된다 — 위력, 사거리, 쿨다운, 지속 시간, 버프 증가량, 요구 직업·레벨은 모두 데이터다.
- 행을 추가하면 코드 변경 없이 새 스킬이 생긴다.
- 새로운 **처리 종류**(`SkillKind`, `SkillBuffKind`)를 추가하는 것은 데이터가 아니라 코드 확장이다. 이 경계는 [확장 방법](#확장-방법)에서 다룬다.

## 데이터 모델

### Master DB `Skill` 표

`database/schema/{sqlite,mysql,postgresql}/master.sql`에 동일한 컬럼으로 정의되어 있다(`database/schema/sqlite/master.sql:61-75`).

```sql
CREATE TABLE Skill (
    SkillId       INTEGER PRIMARY KEY,
    Name          TEXT NOT NULL,
    ClassCode     INTEGER NOT NULL,   -- 255 = 전 직업 공용
    Kind          INTEGER NOT NULL,   -- 0=Damage 1=Heal 2=Buff
    Target        INTEGER NOT NULL,   -- 0=Enemy 1=Self
    Power         INTEGER NOT NULL,   -- 피해량 또는 회복량
    RangePixels   REAL NOT NULL,
    CooldownMs    INTEGER NOT NULL,
    DurationMs    INTEGER NOT NULL,   -- 버프 지속 시간, 버프가 아니면 0
    BuffKind      INTEGER NOT NULL,   -- 0=None 1=AttackPower 2=MoveSpeed 3=Defense
    BuffValue     INTEGER NOT NULL,   -- 버프 증가량(%)
    RequiredLevel INTEGER NOT NULL,
    Enabled       INTEGER NOT NULL DEFAULT 1 CHECK (Enabled IN (0, 1))
);
```

스키마 버전 3에서 추가되었고(`database/migrations/{sqlite,mysql,postgresql}/005-skill.sql`), 개발용 초기 데이터는 `database/fixtures/skills.json`에 10개 스킬로 들어 있다.

| SkillId | 이름 | 직업 | Kind | Target | Power | Range | Cooldown | Duration | Buff | RequiredLevel |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 1001 | 강타 | 전사(0) | Damage | Enemy | 25 | 110 | 3000ms | - | - | 1 |
| 1002 | 전투 함성 | 전사(0) | Buff | Self | - | - | 15000ms | 10000ms | AttackPower +40% | 1 |
| 1003 | 방어 태세 | 전사(0) | Buff | Self | - | - | 12000ms | 8000ms | Defense +50% | 1 |
| 2001 | 화염구 | 마법사(1) | Damage | Enemy | 35 | 280 | 4000ms | - | - | 1 |
| 2002 | 치유 | 마법사(1) | Heal | Self | 40 | - | 8000ms | - | - | 1 |
| 2003 | 신속 | 마법사(1) | Buff | Self | - | - | 14000ms | 8000ms | MoveSpeed +50% | 1 |
| 3001 | 속사 | 궁수(2) | Damage | Enemy | 18 | 340 | 2000ms | - | - | 1 |
| 3002 | 집중 | 궁수(2) | Buff | Self | - | - | 16000ms | 12000ms | AttackPower +30% | 1 |
| 9001 | 응급 처치 | 전 직업(255) | Heal | Self | 20 | - | 20000ms | - | - | 1 |
| 9002 | 질주 | 전 직업(255) | Buff | Self | - | - | 18000ms | 6000ms | MoveSpeed +35% | 1 |

`tools/DatabaseSetup/Program.cs`의 `SeedSkillsAsync`가 이 fixture를 읽어 시딩하되, **이미 존재하는 `SkillId`는 건드리지 않고 없는 행만 INSERT한다** — 운영 중 DB에서 직접 조정한 값을 재시딩이 덮어쓰지 않기 위해서다.

### 전송용 DTO — `SharedProtocol/SkillDtos.cs`

```csharp
public enum SkillKind : byte { Damage = 0, Heal = 1, Buff = 2 }
public enum SkillTarget : byte { Enemy = 0, Self = 1 }
public enum SkillBuffKind : byte { None = 0, AttackPower = 1, MoveSpeed = 2, Defense = 3 }

[MemoryPackable]
public partial class SkillData
{
    public int SkillId { get; set; }
    public byte ClassCode { get; set; }   // 이 스킬을 쓸 수 있는 직업. AllClasses면 전 직업.
    public byte Kind { get; set; }
    public byte Target { get; set; }
    public int Power { get; set; }        // 피해량 또는 회복량
    public float Range { get; set; }
    public int CooldownMs { get; set; }
    public int DurationMs { get; set; }   // 버프 지속 시간, 버프가 아니면 0
    public byte BuffKind { get; set; }
    public int BuffValue { get; set; }    // 버프 증가량(%)
    public int RequiredLevel { get; set; }

    public const byte AllClasses = 255;
    public bool Allows(byte classCode, int level)
        => (ClassCode == AllClasses || ClassCode == classCode) && level >= RequiredLevel;
}
```

`SkillData`는 DB 행 하나를 그대로 옮긴 POCO이며 `[MemoryPackable]`로 직렬화되어 서버 간 HTTP와 클라이언트 게임 TCP 양쪽에서 동일하게 쓰인다. `Allows(classCode, level)`는 사용 가능 여부를 판정하는 유일한 규칙이며, 서버의 스킬 목록 필터링과 사용 검증이 이 메서드 하나를 공유한다(`SharedProtocol/SkillDtos.cs:56-58`).

### 패킷

`SharedProtocol/PacketId.cs:19-23`에 정의된 스킬 관련 패킷 ID:

| PacketId | 값 | 방향 | 본문 |
| --- | --- | --- | --- |
| `SkillListRequest` | 1402 | Client → Field | (빈 요청) |
| `SkillListResponse` | 1403 | Field → Client | `Result`, `SkillData[] Skills` |
| `UseSkillRequest` | 1404 | Client → Field | `int SkillId`, `long TargetNpcId` |
| `SkillUsed` | 1405 | Field → Client | `CharacterId`, `SkillId`, `TargetNpcId`, `Result`, `Amount`, `CooldownMs` |

`SkillUseResult`(`SharedProtocol/SkillDtos.cs:101-110`)는 `None`(성공), `UnknownSkill`, `NotLearned`, `Cooling`, `NoTarget`, `OutOfRange`, `Failed` 값을 가진다.

## 로딩 흐름

스킬 정의는 **FieldServer 시작 시 한 번**, Master DB → DBWorkerServer → FieldServer 경로로 메모리에 올라온다.

```mermaid
sequenceDiagram
    participant F as FieldServer
    participant DP as DbOperationProcessor
    participant DC as DbWorkerClient
    participant DB as DBWorkerServer
    participant M as Master DB

    F->>F: ExecuteAsync 시작, LoadSkillsAsync를 백그라운드로 fire-and-forget
    F->>DP: SkillsAsync(worldId)
    DP->>DC: 큐에 쌓인 요청 처리
    DC->>DB: POST /internal/skills/list
    DB->>M: SELECT * FROM Skill WHERE Enabled=1 ORDER BY SkillId
    M-->>DB: 스킬 행
    DB-->>DC: SkillCatalogData
    DC-->>DP: SkillCatalogData
    DP-->>F: SkillCatalogData
    F->>F: SkillCatalog.Load(skills) → Dictionary<int, SkillData>
```

- `DBWorkerServer/SkillRepository.cs:18-52`의 `ListAsync`가 `Skill` 표를 조회한다. 컬럼명은 화이트리스트(`SqlIdentifiers`)로 검증한 뒤 `SqlIdentifierQuoter.Quote`로 인용해 SQL 인젝션을 막는다.
- `DBWorkerServer/Program.cs`가 이 조회를 내부 전용 엔드포인트 `/internal/skills/list`로 노출한다.
- `FieldServer/Infrastructure/DbWorkerClient.cs`의 `SkillsAsync`가 HTTP POST로 호출하고, `FieldServer/Infrastructure/DbOperationProcessor.cs`가 다른 DB 왕복과 같은 백그라운드 채널에 큐잉한다.
- `FieldServer/World/FieldRuntime.cs:234-252`의 `LoadSkillsAsync`가 최대 3회, 시도마다 대기 시간을 늘려가며 재시도한다. `ExecuteAsync`(`FieldRuntime.cs:352-356`)는 이 호출을 `_ = LoadSkillsAsync(token)`로 **기다리지 않고** 던져 두므로, 카탈로그가 로딩되는 동안에도 이동·전투 tick(50ms 주기)은 멈추지 않는다.
- 성공하면 `SkillCatalog.Load()`(`FieldServer/World/SkillCatalog.cs:15-19`)가 `Dictionary<int, SkillData>`로 스킬을 적재하고 `Loaded = true`가 된다. 실패하면 `Loaded`가 `false`로 남고, 이 Field에서는 스킬 목록 응답이 실패 코드를 돌려준다(`FieldRuntime.cs:69`).
- `SkillCatalog`는 필드를 `volatile IReadOnlyDictionary`로 보관하며 재시작 전까지 불변이다(`SkillCatalog.cs:11`). 즉 **DB에서 스킬 값을 바꾸거나 새 행을 추가해도 해당 FieldServer를 재시작해야 반영**된다(`docs/usage.md`에 운영 가이드로 명시).

## 스킬 사용 흐름

### 요청 경로 — 클라이언트 → Gateway → Field

Gateway는 스킬 로직을 전혀 모르고 패킷을 그대로 중계한다.

```mermaid
sequenceDiagram
    participant C as TestClient
    participant G as GatewayServer
    participant F as FieldServer
    participant N as NPCServer

    C->>G: UseSkillRequest (TCP)
    G->>G: CombatHandler.Handle → 세션 admission 확인
    G->>F: ForwardPublicAsync (그대로 릴레이)
    F->>F: QueueClientPacketAsync → Field 루프 큐잉
    F->>F: AcceptSkill(검증) → StartCooldown
    alt Kind == Damage
        F->>N: DamageAsync(npcId, power)
        N-->>F: Hp, RetaliationDamage
    else Kind == Heal / Buff
        F->>F: player.Heal / player.ApplyBuff
    end
    F->>G: SkillUsed (성공 시 같은 맵 전체, 실패 시 시전자만)
    G->>C: SkillUsed 릴레이
```

- `GatewayServer/Handlers/CombatHandler.cs`가 `AttackNpcRequest`/`SkillListRequest`/`UseSkillRequest`를 모두 단순 포워딩으로 등록한다. 인증된 세션인지만 확인하고 나머지는 `FieldGameConnectionManager.ForwardPublicAsync`로 넘긴다.
- `GatewayServer/Field/FieldGameConnectionManager.cs`는 Field가 보낸 응답 중 `SkillListResponse`, `SkillUsed`를 화이트리스트에 포함시켜 세션으로 릴레이한다(그 외 패킷은 버린다).

### Field 검증 — `FieldRuntime.AcceptSkill`

`FieldServer/World/FieldRuntime.cs:200-220`, Field 루프 스레드에서만 실행되며 다음 순서로 검증한다. **하나라도 실패하면 그 지점에서 멈추고 쿨다운은 시작되지 않는다.**

1. 캐릭터가 유효하고 맵 전이 중이 아닌지 (`Transferring`) → 아니면 `Failed`
2. `SkillCatalog.TryGet`으로 존재하는 스킬인지 → 아니면 `UnknownSkill`
3. `skill.Allows(classCode, level)`와 `player.HasLearned(skillId)` → 아니면 `NotLearned` (습득 검증은 G06에서 추가되었다)
4. `player.SkillReady(skillId, now)` → 쿨다운 중이면 `Cooling`
5. `Target == Enemy`면 같은 맵 NPC 목록에서 대상을 찾고(`NoTarget`), 거리 제곱을 `Range²`와 비교(`OutOfRange`)

여기까지 통과해야 `player.StartCooldown(...)`을 호출한다. 이어서 공격력 버프가 있으면 `Power`에 백분율만큼 더한 최종 위력을 계산해 돌려준다:

```csharp
player.StartCooldown(skill.SkillId, skill.CooldownMs, now);
// 공격력 버프는 이미 player.Attack에 반영되어 있다. 스킬 위력은 그 위에 얹힌다.
return (SkillUseResult.None, skill, player.Attack + skill.Power);
```

### 효과 적용 — `FieldRuntime.UseSkillAsync`

검증을 통과하면 `SkillKind`로 분기한다(`FieldRuntime.cs:163-186`):

- **Damage**: Field가 소유한 `FieldNpc`에 그 자리에서 피해를 넣는다(`max(1, 캐릭터 공격력 + skill.Power - NPC 방어력)`). NPC가 살아 있으면 자기 공격 쿨다운이 찼을 때 반격한다(`max(1, NPC 공격력 - 캐릭터 방어력)`). 2단계 이전에는 이 지점에서 NPCServer로 HTTP 왕복이 있었다.
- **Heal**: `player.Heal(skill.Power)` — 최대 HP를 넘는 만큼은 잘라내고(clamp) 실제 회복량만 돌려준다.
- **Buff(그 외)**: `player.ApplyBuff(skill, now)` — 버프값(`BuffValue`) 자체가 결과에 담기는 `Amount`가 된다.

### 브로드캐스트

결과가 `None`(성공)이면 같은 맵의 모든 플레이어에게, 그 외에는 시전자 한 명에게만 `SkillUsed`를 보낸다(`QueueSkillUsed`, `FieldRuntime.cs:222-231`). 클라이언트는 이 패킷으로 쿨다운 타이머를 다시 맞추고(`TestClient/Scenes/FieldScene.cs:499`) 결과 메시지를 표시한다 — **쿨다운의 원본은 항상 서버**이며 클라이언트는 서버가 알려준 `CooldownMs`로 로컬 표시만 갱신한다.

## 버프·쿨다운 상태 — `PlayerState`

캐릭터마다 하나씩 존재하는 `FieldServer/World/PlayerState.cs`가 스킬 관련 상태를 보관한다.

```csharp
private readonly Dictionary<int, long> _skillReadyAt = [];      // SkillId → 다시 쓸 수 있는 시각
private readonly Dictionary<byte, ActiveBuff> _buffs = [];       // 버프 종류마다 최대 한 개
private readonly record struct ActiveBuff(int SkillId, int Value, long ExpiresAt);
```

- **쿨다운**: `SkillReady(skillId, now)` / `StartCooldown(skillId, cooldownMs, now)` — 스킬 ID별로 다음 사용 가능 시각만 기록한다.
- **버프**: `ApplyBuff`는 같은 `BuffKind`를 다시 걸면 **덮어써서 지속 시간을 새로 시작**한다(누적이 아니라 갱신). `BuffValue(kind)`가 걸려 있지 않으면 0을 돌려주므로 소비하는 쪽은 항상 안전하게 더할 수 있다.
- **만료**: `FieldWorld.Tick`(50ms마다)이 매 tick `player.ExpireBuffs(timestamp)`를 호출해 만료된 버프를 제거한다(`FieldServer/World/FieldWorld.cs:23`).
- **소비 지점**은 세 곳으로, 버프 종류마다 하드코딩되어 있다:
  - `AttackPower` → `FieldRuntime.AcceptSkill`에서 스킬 위력에 백분율 가산.
  - `MoveSpeed` → `FieldWorld.Tick`에서 한 tick 이동 거리에 백분율 가산.
  - `Defense` → `PlayerState.ApplyDamage`에서 받는 피해를 백분율만큼 감소(최소 1 피해는 보장).
- **시야 전달**: `PlayerState.FillEnter`/`FillDelta`가 남은 시간(`RemainMs`)을 포함한 `PlayerBuffData[]`를 만든다. 시야에 처음 들어올 때는 `EntityEnter`에, 이후에는 버프가 바뀐 주기의 `EntityDelta`에만 실린다(N02·N04). 클라이언트는 이를 그대로 버프 아이콘 잔여 시간 표시에 사용한다.

## 다른 시스템과의 연동

| 연동 대상 | 내용 |
| --- | --- |
| 전투(NPC 근접 공격) | `AttackNpcRequest`와 `Damage` 스킬이 같은 `FieldRuntime.Strike`를 공유한다. 기본 공격은 캐릭터 공격력만, 스킬은 거기에 `skill.Power`를 더한다. |
| NPC 반격 | `FieldServer/World/FieldNpc.cs`가 HP를 소유한다. 반격 피해와 리스폰 시간은 Master DB `NpcType` 표에서 온다. |
| 캐릭터 스탯 | 최대 HP·공격·방어는 `ClassStat` 표 + 장착 장비 합계다. 레벨업으로 바뀌면 `PlayerState`의 능력치 캐시가 무효화된다. |
| 장비/외형 | 스킬 사용 가능 여부 판정에 쓰는 `ClassCode`는 장비 시스템의 `PlayerAppearance.ClassCode`를 그대로 재사용한다. 스킬 시스템이 별도의 "직업" 필드를 새로 두지 않는다. |
| 맵/사거리 | `Target == Enemy`인 스킬의 대상 탐색은 같은 `MapId`의 NPC(`FieldWorld.TryGetNpc` + 사거리 판정)에서만 이뤄진다. 섹터 키에 `MapId`가 들어 있어 맵 간 스킬 사용은 불가능하다. |
| 시야(AOI) | 남은 버프는 `EntityEnter`와 버프가 바뀐 `EntityDelta`에 실려, **시야 안의** 클라이언트가 서로의 버프 상태를 본다. 예전에는 같은 맵 전원에게 매 tick 보냈다. |

## 클래스 구조

```mermaid
classDiagram
    class SkillData {
        +int SkillId
        +string Name
        +byte ClassCode
        +byte Kind
        +byte Target
        +int Power
        +float Range
        +int CooldownMs
        +int DurationMs
        +byte BuffKind
        +int BuffValue
        +int RequiredLevel
        +Allows(classCode, level) bool
    }
    class SkillCatalog {
        -_skills : IReadOnlyDictionary
        +Loaded : bool
        +Load(skills)
        +TryGet(skillId) bool
        +For(classCode, level) SkillData[]
    }
    class PlayerState {
        -_skillReadyAt : Dictionary
        -_buffs : Dictionary
        +SkillReady(skillId, now) bool
        +StartCooldown(skillId, cooldownMs, now)
        +ApplyBuff(skill, now)
        +ExpireBuffs(now)
        +BuffValue(kind) int
        +ApplyDamage(damage, respawnX, respawnY)
        +Heal(amount) int
    }
    class FieldWorld {
        -_players : Dictionary
        +Tick(timestamp)
        +CollectVisible(viewer, radius, players, npcs)
    }
    class FieldRuntime {
        -_skills : SkillCatalog
        -_npcClient : NpcClient
        -_dbWorker : DbOperationProcessor
        +QueueClientPacketAsync(...)
        -UseSkillAsync(...)
        -AcceptSkill(...) Tuple
        -QueueSkillUsed(...)
        -LoadSkillsAsync(...)
    }
    class SkillRepository {
        +ListAsync(token) SkillCatalogData
    }
    class NpcClient {
        +DamageAsync(npcId, attackerId, damage, worldId, token)
    }
    class NpcState {
        +TakeDamage(damage) int
    }

    FieldRuntime "1" o-- "1" SkillCatalog : 생성자 주입
    FieldRuntime "1" o-- "1" FieldWorld : 생성자 주입
    FieldRuntime "1" o-- "1" NpcClient : 생성자 주입
    FieldWorld "1" *-- "*" PlayerState : 보유
    PlayerState ..> SkillData : 참조만 함
    SkillCatalog "1" o-- "*" SkillData : 소유(캐시)
    SkillRepository ..> SkillData : Master DB 행에서 생성
    NpcClient ..> NpcState : HTTP 호출
```

`SkillCatalog`는 DB 원본을 그대로 미러링하는 읽기 전용 캐시이고, `PlayerState`는 스킬 데이터 자체를 소유하지 않고 ID와 버프값만 들고 있다. 상속 관계는 거의 없으며(`SkillListRequest`/`SkillListResponse`/`UseSkillRequest`/`SkillUsed`가 `PacketBase`를 상속하는 정도), 확장 지점은 상속이 아니라 `Kind`/`BuffKind` enum에 대한 `switch` 분기로 표현된다.

## 프로젝트 구조

스킬 시스템 코드는 4개 프로젝트에 분산되어 있으며, `SharedProtocol`이 공통 계약 역할을 한다.

```text
SharedProtocol/SkillDtos.cs                     — enum, SkillData, 패킷 DTO (모든 프로젝트가 참조)
DBWorkerServer/SkillRepository.cs               — Master DB Skill 표의 유일한 접근자
FieldServer/World/SkillCatalog.cs               — Field 프로세스 전역 읽기 전용 캐시
FieldServer/World/FieldRuntime.cs               — 요청 검증·효과 적용·브로드캐스트 오케스트레이션
FieldServer/World/PlayerState.cs                — 캐릭터별 쿨다운·버프 상태
FieldServer/World/FieldWorld.cs                 — tick에서 버프 만료·이동속도 버프 반영
FieldServer/Infrastructure/DbOperationProcessor.cs, DbWorkerClient.cs — Field↔DBWorker 연동
FieldServer/Infrastructure/NpcClient.cs         — Damage 스킬의 NPCServer 연동
GatewayServer/Handlers/CombatHandler.cs         — 패킷 포워딩(로직 없음)
TestClient/Scenes/FieldScene.cs                 — 스킬 바 UI, 자동 타겟팅, 쿨다운/버프 표시
database/{schema,migrations,fixtures}           — Skill 표 정의와 시드 데이터
```

## 확장 방법

**값 확장 (코드 변경 불필요)**

- 새 스킬 추가: `Skill` 표에 행을 INSERT하거나 `database/fixtures/skills.json`에 항목을 추가한 뒤 `tools/DatabaseSetup`을 재실행한다. 이미 있는 `SkillId`는 재시딩으로 덮어써지지 않는다.
- 기존 스킬 값 조정: DB에서 `Power`/`CooldownMs`/`Range`/`RequiredLevel` 등을 직접 UPDATE한다.
- 두 경우 모두 **해당 FieldServer 재시작**이 있어야 반영된다(`SkillCatalog`가 프로세스 수명 동안 불변이기 때문).

**행동 확장 (코드 변경 필요)**

- 새로운 `SkillKind` 추가: `SharedProtocol/SkillDtos.cs`의 enum에 값을 추가하고, `FieldRuntime.UseSkillAsync`의 `switch`에 케이스를 추가해야 한다(현재 `default`는 `Buff` 전용으로 쓰이고 있어 새 Kind에는 별도 case가 필요하다). 클라이언트의 `SkillEffectText`/`SuccessText`(`TestClient/Scenes/FieldScene.cs`)에도 표시 텍스트 케이스를 추가해야 한다.
- 새로운 `SkillBuffKind` 추가: enum 확장에 더해, 그 버프가 실제로 영향을 주는 계산식(`FieldWorld.Tick`, `PlayerState.ApplyDamage`, `FieldRuntime.AcceptSkill` 등 소비 지점)에 분기를 추가해야 한다.

## 알려진 한계

- 스킬 레벨(`CharacterSkill.SkillLevel`)은 표에 컬럼만 있고 항상 1이다. 같은 스킬을 성장시키는 규칙은 없다.
- 스킬은 레벨업으로만 습득한다. 스킬북·퀘스트 보상 같은 다른 습득 경로는 없다([전투와 성장 시스템](combat-system.md) 8절에 이유를 남겼다).
- 캐릭터별 습득 여부는 2단계 G06에서 `CharacterSkill` 표로 구현되었다. 이전 판의 "직업·레벨만 맞으면 자동 사용 가능" 한계는 해소되었다.

# 20장 스킬과 버프

> 19장이 "기본 공격 한 번이 어떻게 피해와 보상이 되는가"였다면 이 장은 "**표 한 줄이 어떻게 새로운 능력이 되는가**"다. 스킬은 서버 코드에 하나씩 심어 두지 않고 Master DB의 `Skill` 표에 적는다. 서버는 `Kind`(피해·회복·버프) 세 가지 처리기만 알고, 사거리·쿨다운·지속 시간·증가량은 모두 표의 값이다. 요청 하나가 검증을 통과해 효과가 되기까지, 효과가 시간에 따라 사라지기까지, 그리고 표의 값 한 줄이 서버를 어떻게 흔들 수 있는지를 코드로 끝까지 따라간다.

**먼저 알고 오면 좋은 것**: 50ms 틱 루프와 명령 큐(12장), `PlayerState`가 쿨다운과 버프를 어떻게 들고 있는지(13장), 이동 식과 클라이언트 예측(14·15장), 기본 공격과 피해 공식·보상(19장). 이 장은 기본 공격·피해 공식·보상 트랜잭션을 다시 설명하지 않고 [19장](ch19-combat-growth.md)에 맡긴다. 이 장이 맡는 것은 **스킬의 정의, 종류별 처리기, 쿨다운, 버프**다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. `skill.csv`의 한 줄이 Master DB, DBWorker, Field 메모리를 거쳐 `SkillCatalog`에 들어가는 길과, "행을 추가하면 새 스킬"이 정확히 어디까지 사실인지.
2. `UseSkillRequest` 하나가 Gateway와 Field의 명령 큐를 지나 검증 사다리(`AcceptSkill`)를 통과하고 `Kind`별 처리기로 효과가 되는 과정, 그리고 어느 검사에서 걸리면 쿨다운이 쓰이지 않는지.
3. 쿨다운과 버프가 **시각 기준**인지 **틱 기준**인지, 그래서 버프가 만료되는 경계에서 무슨 일이 벌어지는지.
4. 같은 종류의 버프가 겹치면 어떻게 되는지, 이동 속도 버프가 왜 클라이언트 예측을 어긋나게 하는지, 표의 값 한 줄이 어떻게 이 서버의 가정을 깨는지.
5. 이 저장소의 스킬 시스템이 학습용으로 단순화한 곳과 상용이라면 더 갖출 것(캐스팅·채널링·효과 파이프라인).

---

## 20.1 이 장에서 풀 문제

게임 기획자가 "전사에게 3초마다 쓸 수 있는 강타를 주고 싶다"고 말한다. 가장 쉬운 구현은 `if (skillId == 1001) { ... }`이다. 하지만 기획은 한 번에 끝나지 않는다. 위력을 25에서 30으로, 쿨다운을 3초에서 2.5초로, 마법사용 화염구를 새로 추가하는 일이 매주 반복된다. 값 하나를 바꿀 때마다 서버를 다시 빌드·배포해야 한다면 기획자는 프로그래머를 기다려야 하고, 프로그래머는 숫자를 고치는 일에 시간을 쓴다. 그래서 첫 질문은 이렇다.

- **무엇이 데이터이고 무엇이 코드인가?** 위력·사거리·쿨다운·지속 시간·증가량은 데이터로 뺄 수 있다. 그렇다면 "피해를 준다", "회복한다", "능력치를 올려 준다"는 **행동의 종류**는 어디까지 데이터로 표현할 수 있는가? 새 종류가 필요할 때 무엇을 고쳐야 하는가?

스킬은 클라이언트가 "쓰겠다"고 요청하는 것이므로 **클라이언트를 믿을 수 없다는 문제**가 그대로 따라온다.

- **쿨다운을 누가 재는가?** 클라이언트가 "쿨다운 끝났어요"라고 말하는 것을 믿으면 연타 매크로 한 줄로 쿨다운이 사라진다.
- **사거리를 누가 재는가?** 클라이언트가 "이 몬스터는 사거리 안이에요"라고 말하는 것을 믿으면 화면 반대편에서 보스를 때릴 수 있다.
- **이 캐릭터가 이 스킬을 쓸 수 있는가?** 마법사의 화염구를 전사가 요청하면? 아직 레벨이 모자라면? 배우지 않았다면?

효과에는 **시간**이 끼어든다.

- **버프는 언제 끝나는가?** "10초 동안 공격력 +40%"의 10초는 무엇으로 재는가? 서버 시계인가, 틱 횟수인가? 끝나는 순간 그 틱에서 쓰이는 공격에는 버프가 붙는가?
- **같은 버프를 또 걸면?** 시간을 늘리는가, 값을 쌓는가, 덮어쓰는가? 약한 버프가 강한 버프를 지울 수도 있는가?
- **버프가 이동 속도를 바꾸면** 서버는 더 빨리 걷게 하지만 클라이언트의 예측은 그 사실을 아는가? (15장에서 본 어긋남이 여기서 시작된다.)

마지막으로 **운영** 질문이 있다.

- **기획자가 표를 잘못 고치면?** 쿨다운에 음수를 넣거나 `Kind`에 없는 값을 넣으면 서버는 무엇을 하는가? 검증 도구는 그것을 막는가? (처음 쓸 때의 답은 불편했다. 20.4절에서 직접 실행해 확인하고, 저장소가 이를 어떻게 고쳤는지도 본다.)

상용 서버의 품질은 정상 경로가 아니라 **표의 값이 틀렸을 때, 클라이언트가 거짓말을 할 때, 시간의 경계에서** 갈린다. 이 장의 절반을 그런 경로에 쓰는 이유다.

> **앞 장 요약 (12~19장)**: Field는 50ms 틱으로 월드를 한 스레드에서 갱신하고, 외부 요청은 모두 명령 큐(`OnLoopAsync`)를 통해서만 월드에 닿는다(12·13장). 캐릭터의 쿨다운과 버프는 `PlayerState`의 사전 두 개이고 메모리에만 있다(13장). 이동 거리는 `속도 × 50ms × (1 + 이동 속도 버프 %)`이며 클라이언트는 그 식의 일부를 모른다(14·15장). 기본 공격은 `AttackNpcAsync`가 쿨다운·대상·사거리를 확인한 뒤 `Strike`로 피해를 넣고, 처치하면 보상이 DBWorker의 한 트랜잭션으로 간다(19장). 이 장의 스킬은 같은 `Strike`와 같은 보상 경로를 **공유한다**.

---

## 20.2 큰 그림

### 20.2.1 데이터에서 처리기까지

먼저 그림 한 장으로 "무엇이 표이고 무엇이 코드인가"를 본다. 위쪽 띠가 기획자가 만지는 **데이터**의 길이고, 아래쪽이 enum 값마다 정해진 **처리기**다.

![skill.csv에서 Kind별 처리기와 버프 소비 지점까지](../images/ch20-data-to-handler.svg)

- 기획 원본은 `data/master/skill.csv`다. `DataPipeline`이 검사하고 Master DB의 `Skill` 표에 반영한다(23장).
- DBWorker의 `SkillRepository`가 `Enabled = 1`인 행만 읽어 Field에 준다. Field는 **기동할 때 한 번** 받아 `SkillCatalog`에 올리고 프로세스가 사는 동안 그대로 쓴다.
- 스킬을 쓰면 `ApplySkill`이 `switch ((SkillKind)skill.Kind)`로 처리기를 고른다. 피해는 `Strike`, 회복은 `PlayerState.Heal`, 나머지는 `PlayerState.ApplyBuff`다.
- 버프는 **걸기만 하고 끝이 아니다.** 걸린 값은 세 곳에서 소비된다. 공격력은 `PlayerState.Attack`이, 이동 속도는 `FieldWorld.Tick`이, 방어는 `PlayerState.ApplyDamage`가 읽는다.
- 왼쪽 아래 두 상자가 이 장의 핵심 경계다. 위력·사거리·쿨다운 같은 **값**은 표만 고치면 되지만, 새 `SkillKind`나 새 `SkillBuffKind`는 **코드**를 고쳐야 한다.

### 20.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **Skill 표** | 스킬 정의 한 줄이 한 행. 위력·사거리·쿨다운·지속 시간·버프 종류와 값·요구 직업과 레벨 | Master DB `Skill` |
| **SkillKind** | 스킬이 하는 일의 종류. `Damage`(0), `Heal`(1), `Buff`(2). 서버가 처리기를 고르는 열쇠 | `SkillDtos.cs` |
| **SkillTarget** | 대상. `Enemy`(0)면 NPC를 지정해야 하고 `Self`(1)면 대상이 필요 없다 | `SkillDtos.cs` |
| **SkillBuffKind** | 버프가 올려 주는 것. `AttackPower`(1), `MoveSpeed`(2), `Defense`(3). 값은 백분율 | `SkillDtos.cs` |
| **SkillCatalog** | Field 메모리의 스킬 정의 사전. 기동 때 한 번 채우고 이후 읽기만 한다 | `SkillCatalog.cs` |
| **습득(CharacterSkill)** | 이 캐릭터가 실제로 배운 스킬. 직업과 레벨이 맞아도 배우지 않았으면 쓸 수 없다 | Game DB `CharacterSkill` |
| **쿨다운** | 같은 스킬을 다시 쓸 수 있을 때까지의 시간. 스킬 ID마다 따로 센다 | `PlayerState._cooldowns` |
| **버프 슬롯** | 걸려 있는 버프. **종류(`BuffKind`)마다 한 칸**이다 | `PlayerState._buffs` |
| **검증 사다리** | 요청을 위에서부터 차례로 거르는 검사들. 한 곳에서 걸리면 멈추고 쿨다운은 쓰이지 않는다 | `AcceptSkill` |

정식 정의는 [용어집](../../docs/glossary.md)과 [스킬 시스템 문서](../../docs/skill-system.md)에 있다.

### 20.2.3 스킬 한 번을 쓰는 길

파란 점이 지금 움직이는 패킷이다. 정지해서 봐도 번호 순서대로 읽힌다.

![UseSkillRequest가 클라이언트에서 Field 루프를 거쳐 SkillUsed로 돌아오는 여덟 단계](../images/ch20-use-skill-flow.svg)

1. 클라이언트가 `UseSkillRequest`(스킬 ID, 대상 NPC ID)를 Gateway로 보낸다.
2. Gateway는 스킬 로직을 모른다. 입장이 활성인 세션이면 속도 제한(행동 버킷, 초당 20)만 보고 **그대로** Field로 중계한다.
3. Field의 요청 처리 코드가 `OnLoopAsync`로 "이 스킬을 적용하라"는 명령을 게임 루프 큐에 넣고 결과를 기다린다.
4. 게임 루프가 다음 틱의 명령 단계에서 `AcceptSkill`로 **검증 사다리**를 오른다.
5. 통과하면 쿨다운을 시작하고 `Kind`별 처리기가 효과를 낸다. 검증과 효과가 **한 명령 안에서** 끝난다.
6. `SkillUsed`를 만들어 성공이면 시야 안의 모두에게, 실패면 시전자 한 명에게 큐잉한다.
7. Gateway가 `SkillUsed`를 클라이언트로 중계한다.
8. 클라이언트는 성공 응답을 받은 **그 시각부터** `CooldownMs`를 세어 쿨다운 표시를 시작한다.

같은 일을 코드 이름으로 한 장에 줄이면 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant G as Gateway
  participant Q as Field 요청 처리<br/>(비동기)
  participant L as Field 게임 루프<br/>(50ms 틱)
  C->>G: UseSkillRequest
  G->>Q: ForwardPublicAsync (그대로 중계)
  Q->>L: OnLoopAsync(ApplySkill) 큐에 넣고 기다림
  Note over L: 다음 틱 명령 단계<br/>AcceptSkill → StartCooldown → switch(Kind)
  L-->>G: SkillUsed (성공: 시야 안 전원 / 실패: 시전자만)
  G-->>C: SkillUsed 릴레이
  Note over C: 성공이면 수신 시각 + CooldownMs로<br/>쿨다운 표시 시작
```

### 20.2.4 어느 스레드가 무엇을 하는가

12장과 13장의 규칙이 그대로 적용된다. **월드 상태(쿨다운, 버프, HP, NPC)를 바꾸는 코드는 게임 루프에서만 돈다.** 스킬 관련 코드를 스레드별로 나누면 이렇다.

| 일 | 스레드 | 이유 |
| --- | --- | --- |
| `UseSkillRequest` 역직렬화, 명령 큐에 넣기 | Field의 요청 처리(비동기) | 소켓에서 온 일은 월드를 직접 만지지 않는다 |
| `AcceptSkill`, `ApplySkill`, `ApplyBuff`, `ExpireBuffs` | **게임 루프** | 쿨다운·버프·HP·NPC가 모두 루프 소유다. 잠금이 필요 없다 |
| 스킬 카탈로그 적재 (`LoadCatalogsAsync`) | 스레드 풀 (비동기 작업) | DBWorker HTTP 호출을 기다리는 동안 루프가 멈추지 않는다 |
| 습득 저장 (`CharacterSkill` INSERT) | DBWorker (Field 바깥) | 영구 상태는 DBWorker 트랜잭션이 정한다 |
| 속도 제한, 인증 확인 | Gateway의 세션 샤드 스레드 | Field는 이미 거른 요청만 받는다 |

스킬의 모든 결정(쿨다운이 끝났나, 사거리 안인가, 몇 대미지인가)이 **한 스레드에서 차례로** 일어난다는 점이 이 장의 정확성 논의를 단순하게 만든다. 같은 틱에 같은 스킬 요청이 100개 와도 한 개씩 순서대로 처리되므로 "검사하고 쓰기 사이에 다른 요청이 끼어드는" 경쟁 조건이 없다(20.4.1절에서 실행으로 확인한다).

### 20.2.5 데이터와 코드의 경계

`docs/skill-system.md`는 설계 원칙을 두 줄로 요약한다. 값은 표에, 종류는 코드에. 이것을 표로 풀어 두면 기획자가 "코드 변경 없이 되는 일"과 "프로그래머를 불러야 하는 일"을 구분할 수 있다.

| 하고 싶은 일 | 어디를 고치나 | 재배포 | Field 재기동 |
| --- | --- | --- | --- |
| 위력·사거리·쿨다운·지속 시간·증가량 조정 | `skill.csv` 한 칸 | 필요 없음 | 필요 |
| 같은 종류의 새 스킬 추가 (예: 위력이 다른 새 피해 스킬) | `skill.csv` 한 줄 추가 | 필요 없음 | 필요 |
| 스킬 끄기 | `Enabled`를 0으로 | 필요 없음 | 필요 |
| 클라이언트 아이콘·이펙트가 필요한 새 스킬 | 위 + 클라이언트 에셋 | 클라이언트 | 필요 |
| 새 `SkillKind` (예: 상태 이상, 소환) | `SkillDtos.cs` enum, `ApplySkill`의 `switch`, 클라이언트 표시 | **필요** | 필요 |
| 새 `SkillBuffKind` (예: 치명타율) | enum + 그 값을 읽는 **계산식**(소비 지점) | **필요** | 필요 |

한 가지 주의가 있다. "행을 추가하면 새 스킬이 생긴다"는 말은 **새로 만든 캐릭터와 앞으로 레벨업하는 캐릭터에게만** 정확히 맞다. 이미 있는 캐릭터에게 새 스킬이 자동으로 생기지는 않는다. 이유는 20.3.5절의 습득 경로에서 코드로 본다.

---

## 20.3 코드 따라가기

### 20.3.1 스킬 한 줄: 기획 원본과 Master DB 표

기획 원본은 CSV다. 맨 위 줄이 열 이름이고 그 아래가 스킬 한 줄씩이다.

```csv
SkillId,Name,ClassCode,Kind,Target,Power,RangePixels,CooldownMs,DurationMs,BuffKind,BuffValue,RequiredLevel,Enabled
1001,강타,0,0,0,25,110,3000,0,0,0,1,1
1002,전투 함성,0,2,1,0,0,15000,10000,1,40,1,1
```
*`data/master/skill.csv:1-3`*

둘째 줄이 전사의 `강타`(1001)다. 읽는 법은 이렇다. 직업 `0`(전사), `Kind` `0`(피해), `Target` `0`(적), 위력 `25`, 사거리 `110`픽셀, 쿨다운 `3000`ms, 지속 시간 `0`(버프가 아니므로), 버프 종류·값 `0`·`0`, 요구 레벨 `1`, 사용 `1`. 셋째 줄 `전투 함성`(1002)은 `Kind` `2`(버프), `Target` `1`(자신), 쿨다운 15초, **지속 10초**, 버프 종류 `1`(공격력) 값 `40`(%)이다. 열 개짜리 전체 목록은 [스킬 시스템 문서](../../docs/skill-system.md)의 표에 있다.

CSV는 DB에 들어가면 표가 된다. 정의는 마이그레이션 파일 하나다.

```sql
CREATE TABLE Skill (
    SkillId INTEGER NOT NULL PRIMARY KEY,
    Name TEXT NOT NULL,
    ClassCode INTEGER NOT NULL,
    Kind INTEGER NOT NULL,
    Target INTEGER NOT NULL,
    Power INTEGER NOT NULL,
    RangePixels REAL NOT NULL,
    CooldownMs INTEGER NOT NULL,
    DurationMs INTEGER NOT NULL,
    BuffKind INTEGER NOT NULL,
    BuffValue INTEGER NOT NULL,
    RequiredLevel INTEGER NOT NULL,
    Enabled INTEGER NOT NULL DEFAULT 1 CHECK (Enabled IN (0, 1))
);
```
*`database/migrations/sqlite/master/0003_skill.sql:1-15`*

- **`SkillId`가 기본 키**다. 같은 번호의 행은 둘일 수 없다. `DataPipeline`도 CSV 단계에서 같은 검사를 한다(20.3.13절).
- **`Kind`, `Target`, `BuffKind`가 모두 그냥 `INTEGER`다.** `CHECK` 제약이 없다. 마지막 줄의 `Enabled`에만 `CHECK (Enabled IN (0, 1))`가 있다. 즉 DB는 `Kind = 9`를 막지 못한다. 이 "열린 문"은 20.4.7절에서 실제로 문제가 된다.
- **`CooldownMs`, `Power`, `BuffValue`에 DB 수준의 범위 제약이 없다.** 음수도 들어간다. 범위는 CSV를 반영하기 전의 `DataPipeline --validate`가 본다(20.3.13절).
- 같은 정의가 `database/migrations/{sqlite,mysql,postgresql}/master/` 세 곳에 있다(DB 방언은 30장). 컬럼 이름은 `RangePixels`지만 코드의 DTO에서는 `Range`다. 이름이 두 개라는 것도 기억해 둔다.
- `Enabled`는 **끄는 스위치**다. 행을 지우지 않고 0으로 바꾸면 다음 기동의 `SELECT`가 건너뛴다. 이미 배운 캐릭터가 있는 스킬을 지우면 `CharacterSkill`이 고아 행을 갖게 되므로 이 방식이 안전하다.

### 20.3.2 서버와 클라이언트가 같이 쓰는 모양: `SkillData`

DB 행 하나는 `SharedProtocol`의 `SkillData`가 된다. 서버 사이 HTTP에도, 클라이언트로 가는 `SkillListResponse`에도 같은 클래스를 쓴다. 먼저 세 enum이다.

```csharp
/// <summary>스킬이 무엇을 하는지. 값마다 서버가 처리하는 방식이 정해져 있다.</summary>
public enum SkillKind : byte
{
    Damage = 0, // 대상에게 피해를 준다
    Heal = 1,   // 자신의 HP를 회복한다
    Buff = 2,   // 일정 시간 동안 자신을 강화한다
}

public enum SkillTarget : byte
{
    Enemy = 0, // NPC를 지정해야 한다
    Self = 1,  // 대상 없이 자신에게 건다
}

/// <summary>버프가 무엇을 올려 주는지. 값은 백분율(%)로 해석한다.</summary>
public enum SkillBuffKind : byte
{
    None = 0,
    AttackPower = 1, // 스킬 피해량 증가
    MoveSpeed = 2,   // 이동 속도 증가
    Defense = 3,     // 받는 피해 감소
}
```
*`SharedProtocol/SkillDtos.cs:6-27`*

이 enum이 20.2.5절의 "코드 경계"의 정체다. `SkillKind`가 세 개뿐이라는 것은 서버가 **세 가지 행동만 안다**는 뜻이다. 주석의 `AttackPower // 스킬 피해량 증가`는 실제와 조금 다르다. 공격력 버프는 스킬 피해뿐 아니라 기본 공격에도 붙는다(20.3.11절). 주석이 코드보다 좁다.

다음은 `SkillData` 본체다.

```csharp
[MemoryPackable]
public partial class SkillData
{
    [MemoryPackOrder(0)] public int SkillId { get; set; }
    [MemoryPackOrder(1)] public string Name { get; set; } = string.Empty;
    /// <summary>이 스킬을 쓸 수 있는 직업. <see cref="AllClasses"/>면 모든 직업이 쓴다.</summary>
    [MemoryPackOrder(2)] public byte ClassCode { get; set; }
    [MemoryPackOrder(3)] public byte Kind { get; set; }
    [MemoryPackOrder(4)] public byte Target { get; set; }
    /// <summary>피해량 또는 회복량.</summary>
    [MemoryPackOrder(5)] public int Power { get; set; }
    /// <summary>대상까지 허용하는 거리(픽셀).</summary>
    [MemoryPackOrder(6)] public float Range { get; set; }
    [MemoryPackOrder(7)] public int CooldownMs { get; set; }
    /// <summary>버프 지속 시간(밀리초). 버프가 아니면 0이다.</summary>
    [MemoryPackOrder(8)] public int DurationMs { get; set; }
    [MemoryPackOrder(9)] public byte BuffKind { get; set; }
    /// <summary>버프 증가량(%).</summary>
    [MemoryPackOrder(10)] public int BuffValue { get; set; }
    [MemoryPackOrder(11)] public int RequiredLevel { get; set; }

    public const byte AllClasses = 255;

    /// <summary>이 스킬을 쓸 수 있는 직업·레벨인지.</summary>
    public bool Allows(byte classCode, int level)
        => (ClassCode == AllClasses || ClassCode == classCode) && level >= RequiredLevel;
}
```
*`SharedProtocol/SkillDtos.cs:33-59`*

- **36~52행** DB 행의 열을 순서대로 옮긴다. `[MemoryPackOrder(n)]`이 직렬화 순서의 번호를 고정한다(호환 규칙은 4장). 번호는 한 번 정하면 바꾸지 않고, 새 필드는 **뒤에** 붙이는 것이 관례다.
- **54행** `AllClasses = 255`. "이 스킬은 모든 직업이 쓴다"를 특별한 직업 번호로 표현한다. 전사 0, 마법사 1, 궁수 2와 겹치지 않는 값이다.
- **57~58행** `Allows`가 직업과 레벨 규칙의 **유일한 구현**이다. 직업이 맞거나 공용이고, 레벨이 요구 레벨 이상이면 참이다.

`SkillData`에는 `Kind`와 `Target`이 `byte`로 들어 있다. enum이 아니라 `byte`인 이유는 MemoryPack이 직렬화하는 값이 숫자이기 때문이지만, 부작용도 있다. **정의되지 않은 숫자도 `byte`로는 아무 문제 없이 담긴다.** 서버가 `(SkillKind)skill.Kind`로 형변환해도 예외가 나지 않는다. 이 사실이 20.3.8절의 `default` 가지를 이해하는 열쇠다.

패킷 쪽도 짧다.

```csharp
[MemoryPackable]
public partial class SkillListRequest : PacketBase { }

[MemoryPackable]
public partial class SkillListResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public SkillData[] Skills { get; set; } = [];
}

[MemoryPackable]
public partial class UseSkillRequest : PacketBase
{
    [MemoryPackOrder(3)] public int SkillId { get; set; }
    /// <summary>대상 NPC. 자신에게 거는 스킬이면 0이다.</summary>
    [MemoryPackOrder(4)] public long TargetNpcId { get; set; }
}

[MemoryPackable]
public partial class SkillUsed : PacketBase
{
    [MemoryPackOrder(3)] public long CharacterId { get; set; }
    [MemoryPackOrder(4)] public int SkillId { get; set; }
    [MemoryPackOrder(5)] public long TargetNpcId { get; set; }
    [MemoryPackOrder(6)] public short Result { get; set; }
    /// <summary>준 피해 또는 회복한 양.</summary>
    [MemoryPackOrder(7)] public int Amount { get; set; }
    [MemoryPackOrder(8)] public int CooldownMs { get; set; }
}

public enum SkillUseResult : short
{
    None = 0,
    UnknownSkill = 1,
    NotLearned = 2,
    Cooling = 3,
    NoTarget = 4,
    OutOfRange = 5,
    Failed = 6,
}
```
*`SharedProtocol/SkillDtos.cs:71-110`*

- 클라이언트가 보내는 것은 **`SkillId`와 `TargetNpcId` 둘뿐**이다(81~87행). 위력·쿨다운·사거리·피해량 같은 것은 어느 필드에도 없다. 서버가 정하는 값을 클라이언트가 말할 방법이 처음부터 없다. 이것이 서버 권위(2장)의 가장 단순한 형태다.
- `TargetNpcId`의 주석은 "자신에게 거는 스킬이면 0이다". 하지만 서버는 0을 **요구하지 않는다.** `Target = Self`인 스킬에 NPC 번호를 실어 보내도 무시된다.
- `SkillUsed`(89~99행)는 서버가 돌려주는 결과다. `Result`가 `SkillUseResult`(101~110행)이고, `Amount`는 준 피해나 회복량이나 버프 증가량, `CooldownMs`는 방금 시작된 쿨다운의 길이다. **실패 응답의 `CooldownMs`는 0**이다. 클라이언트가 이 값으로 쿨다운 표시를 맞추기 때문에 의미가 있다(20.3.12절).
- 결과 코드는 7개다. 코드가 아니라 **사다리의 계단**과 1:1로 대응한다(20.3.8절).

### 20.3.3 DBWorker가 읽는다: `SkillRepository`

Field는 DB에 직접 접근하지 않는다. DB를 만지는 서버는 DBWorker뿐이라는 관례가 여기서도 지켜진다.

```csharp
    public async Task<CharacterServiceResponse<SkillCatalogData>> ListAsync(CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenReadAsync("Master", token);
            await using var command = connection.CreateCommand();
            command.CommandText = SqlIdentifierQuoter.Quote(
                "SELECT SkillId,Name,ClassCode,Kind,Target,Power,RangePixels,CooldownMs,DurationMs,BuffKind,BuffValue,RequiredLevel"
                + " FROM Skill WHERE Enabled=1 ORDER BY SkillId", dialect, SqlIdentifiers);

            await using var reader = await command.ExecuteReaderAsync(token);
            var data = new SkillCatalogData();
            while (await reader.ReadAsync(token))
            {
                data.Skills.Add(new SkillData
                {
                    SkillId = Convert.ToInt32(reader.GetValue(0)),
                    Name = reader.GetString(1),
                    ClassCode = Convert.ToByte(reader.GetValue(2)),
                    Kind = Convert.ToByte(reader.GetValue(3)),
                    Target = Convert.ToByte(reader.GetValue(4)),
                    Power = Convert.ToInt32(reader.GetValue(5)),
                    Range = Convert.ToSingle(reader.GetValue(6)),
                    CooldownMs = Convert.ToInt32(reader.GetValue(7)),
                    DurationMs = Convert.ToInt32(reader.GetValue(8)),
                    BuffKind = Convert.ToByte(reader.GetValue(9)),
                    BuffValue = Convert.ToInt32(reader.GetValue(10)),
                    RequiredLevel = Convert.ToInt32(reader.GetValue(11)),
                });
            }

            return new() { Result = 0, Data = data };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            _logger.LogError(exception, "[SkillRepository.List] DB 예외 Kind: {Kind}", dialect.Classify(exception));
            return new() { Result = (int)CharacterServiceResult.DatabaseFailure };
        }
    }
```
*`DBWorkerServer/SkillRepository.cs:21-60`*

- **25행** `OpenReadAsync("Master")`. Master DB는 **읽기 전용 연결**로 연다. 이 서버는 스킬 표를 절대 쓰지 않는다. 쓰기는 `DataPipeline`만 한다.
- **27~29행** 쿼리는 `WHERE Enabled=1`과 `ORDER BY SkillId`뿐이다. 필터가 하나뿐이라는 점이 중요하다. **`Kind` 값이 유효한지, 쿨다운이 양수인지 같은 검사는 여기에 없다.** DB가 준 행은 그대로 믿는다. Master DB는 기획자가 만든 신뢰할 수 있는 입력이라는 가정이다.
- `SqlIdentifierQuoter.Quote`는 식별자(테이블·컬럼 이름)를 DB 방언에 맞게 인용한다. 15~19행의 화이트리스트에 없는 이름을 쿼리에 쓰면 거부된다. 쿼리 문자열이 상수라서 인젝션 위험은 처음부터 없지만, 코드베이스 전체가 같은 규칙으로 인용하는 관례를 따른다.
- **35~49행** `Convert.ToInt32(reader.GetValue(n))`. DB 제공자마다 정수 컬럼을 `long`·`int`로 다르게 돌려줘서 `Convert`로 흡수한다. 컬럼 순서는 쿼리의 `SELECT` 순서와 맞아야 한다. 컬럼을 추가할 때 한쪽만 고치면 값이 어긋난 채 **컴파일은 통과한다**.
- **54~59행** 예외는 `DatabaseFailure` 결과로 바꿔 돌려준다. 스킬이 안 읽혀도 DBWorker는 죽지 않는다. 취소(`OperationCanceledException`)만 다시 던진다.

### 20.3.4 Field가 올린다: 기동 시 한 번, 실패하면 포기

Field의 `ExecuteAsync`가 시작하면서 카탈로그 적재를 **배경 작업으로 던져 놓고** 틱 타이머를 시작한다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        // 카탈로그는 배경에서 읽는다. 아직 못 읽었어도 이동·전투 tick은 그대로 돈다.
        LoadCatalogsAsync(token).Observe(_logger, "catalog load");
```
*`FieldServer/World/FieldRuntime.cs:1297-1300`*

주석이 말하는 대로 아직 못 읽었어도 이동·전투는 돈다. 적재 자체는 이 함수가 한다.

```csharp
    private async Task LoadCatalogsAsync(CancellationToken token)
    {
        try
        {
            for (var attempt = 1; attempt <= 3 && !token.IsCancellationRequested; attempt++)
            {
                var loaded = await _dbWorker.SkillsAsync(_options.WorldId, token);
                if (loaded.Result == 0 && loaded.Data is not null)
                {
                    _skills.Load(loaded.Data.Skills);
                    _logger.LogInformation("Skill catalog loaded. Count={Count}", loaded.Data.Skills.Count);
                    break;
                }
                if (attempt == 3) _logger.LogWarning("Skill catalog load failed. Skills are unavailable on this field.");
                else await Task.Delay(TimeSpan.FromSeconds(attempt), token);
            }
```
*`FieldServer/World/FieldRuntime.cs:957-972`*

- **961행** 최대 **3번** 시도한다. `!token.IsCancellationRequested`로 종료 요청 때는 즉시 빠져나온다.
- **963행** `_dbWorker.SkillsAsync`. 이 호출은 DB 레인 중 `Content` 레인에 들어간다(`DbOperationProcessor.cs:43`). 입장·저장 같은 핵심 작업의 레인과 섞이지 않는다(12장의 레인 설명).
- **964~969행** 성공하면 `SkillCatalog.Load`로 **통째로 교체**하고 `break`한다. 로그 한 줄이 남는다(`Skill catalog loaded. Count=10`).
- **970~971행** 세 번째에도 실패하면 경고 한 줄을 남기고 **포기한다.** 그 뒤에는 다시 시도하지 않는다. 앞 두 번의 실패 사이에는 1초, 2초를 기다린다(점점 늘리는 단순한 백오프).

카탈로그가 비어 있으면 어떻게 되는가. 다음 클래스가 답이다.

```csharp
public sealed class SkillCatalog
{
    private volatile IReadOnlyDictionary<int, SkillData> _skills = new Dictionary<int, SkillData>();

    public bool Loaded { get; private set; }

    public void Load(IEnumerable<SkillData> skills)
    {
        _skills = skills.ToDictionary(skill => skill.SkillId);
        Loaded = true;
    }

    public bool TryGet(int skillId, out SkillData skill) => _skills.TryGetValue(skillId, out skill!);

    /// <summary>해당 직업·레벨이 쓸 수 있는 스킬을 SkillId 순으로 돌려준다.</summary>
    public SkillData[] For(byte classCode, int level)
        => _skills.Values.Where(skill => skill.Allows(classCode, level)).OrderBy(skill => skill.SkillId).ToArray();

    /// <summary>이 캐릭터가 실제로 습득한 스킬만 돌려준다. 직업·레벨 조건만으로는 쓸 수 없다.</summary>
    public SkillData[] Learned(IReadOnlyCollection<int> learnedSkillIds)
        => _skills.Values.Where(skill => learnedSkillIds.Contains(skill.SkillId)).OrderBy(skill => skill.SkillId).ToArray();
}
```
*`FieldServer/World/SkillCatalog.cs:9-30`*

- **11행** 사전은 `volatile IReadOnlyDictionary`다. `Load`가 새 사전을 **만들어서 참조를 한 번에 바꾼다.** 읽는 쪽이 중간 상태를 볼 수 없다. 스레드 풀(적재)과 게임 루프(읽기)가 서로 다른 스레드이므로 이 장치가 필요하다.
- **13행** `Loaded`는 "한 번이라도 적재에 성공했는가"다. 일반 `bool`이고 `volatile`이 아니다. 지금은 이 값을 읽는 곳이 목록 응답(`QueueSkillList`) 한 곳뿐이고 틀려도 3초 뒤 클라이언트가 다시 묻는다. 그래서 문제가 되지 않지만 규칙을 모르면 위험한 모양이다.
- **21행** `TryGet`이 사용 요청의 입구다. 못 읽은 상태에서는 어떤 `SkillId`도 `UnknownSkill`이 된다.
- **25행** `For(classCode, level)`는 직업·레벨로 거르는 메서드다. 그런데 **운영 코드에서 호출하는 곳이 없다.** 호출하는 곳은 `SkillCatalogTests`뿐이다(`grep`으로 확인). 습득 기반(`Learned`, 29행)으로 바뀌면서 남은 코드로 보인다. YAGNI(필요할 때 만든다) 원칙에서 보면 지우거나 테스트와 함께 정리할 후보다.
- **29행** `Learned`는 "이 캐릭터가 배운 스킬 ID 목록"으로 정의를 걸러 낸다. 클라이언트에 가는 스킬 목록이 이것이다.

이 구조의 대가는 두 가지다. 첫째, **DB에서 값을 바꿔도 Field를 다시 띄워야 반영된다.** 프로세스가 사는 동안 카탈로그는 불변이다. 둘째, 세 번 다 실패한 Field는 **스킬이 영영 없는 채로** 산다. 그 사실을 알려 주는 것은 경고 로그 한 줄뿐이고, 지표(metrics)나 readiness 신호는 없다. 클라이언트는 목록이 빌 동안 3초마다 다시 묻는 것(`FieldScene.cs:204~208`)으로 버틴다. 17장에서 본 NPC 종류 표의 적재와 같은 약점이다(20.6절).

적재 흐름(Field → DBWorker → Master DB → 다시 Field)은 [스킬 시스템 문서](../../docs/skill-system.md)의 "로딩 흐름" 시퀀스 그림에 있고, 이 장은 그 그림이 말하지 않는 **실패 쪽**(재시도 3번, 포기)만 코드로 읽었다.

### 20.3.5 습득: 직업과 레벨이 맞아도 "배워야" 쓴다

`Allows`만으로 사용 가능 여부를 정하던 초기 설계 위에 **습득 여부**라는 한 겹이 더해져 있다. 캐릭터가 어떤 스킬을 배웠는지는 Game DB의 `CharacterSkill` 표(캐릭터 ID와 스킬 ID가 함께 기본 키)가 영구 보관한다. 쿨다운·버프와 달리 이것은 **저장되는 상태**다. 캐릭터에게 스킬이 생기는 길은 세 가지다.

**첫째, 캐릭터를 만들 때.** 8장의 생성 트랜잭션 끝에서, 시작 레벨 조건을 이미 만족하는 스킬을 한꺼번에 넣는다.

```csharp
            // 시작 레벨에서 이미 조건을 만족하는 스킬은 생성과 동시에 습득 상태로 만든다.
            await InsertCharacterSkillsAsync(connection, transaction, id, await StartingSkillsAsync(fields.ClassCode, basic.Level, token), token);
```
*`DBWorkerServer/CharacterRepository.cs:105-106`*
```csharp
    private async Task<List<int>> StartingSkillsAsync(byte classCode, int level, CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        await using var command = Command(connection, null, "SELECT SkillId FROM Skill WHERE Enabled=1 AND RequiredLevel<=@level AND (ClassCode=@class OR ClassCode=255) ORDER BY SkillId");
        Add(command, "@level", level);
        Add(command, "@class", (int)classCode);
        await using var reader = await command.ExecuteReaderAsync(token);
        var skills = new List<int>();
        while (await reader.ReadAsync(token)) skills.Add(Convert.ToInt32(reader.GetValue(0)));
        return skills;
    }
```
*`DBWorkerServer/CharacterRepository.cs:401-411`*

- 직업이 같거나 공용(255)이고 `RequiredLevel`이 시작 레벨 이하이며 `Enabled = 1`인 스킬을 전부 고른다. 사용자 입력이 아닌 DB 값만 쓰므로 가능한 한 단순하게 짰다.
- 이 INSERT는 **캐릭터 생성과 같은 트랜잭션**이다. 캐릭터는 만들어졌는데 스킬이 없는 반쯤 끝난 상태가 생기지 않는다.
- 현재 데이터에서는 열 개 스킬이 모두 `RequiredLevel = 1`이라서 전사는 생성 즉시 1001·1002·1003·9001·9002를 갖는다.

**둘째, 레벨이 오를 때.** 19장의 보상 트랜잭션이 경험치와 골드를 쓰는 **같은 트랜잭션** 안에서 새로 조건을 만족한 스킬을 넣는다.

```csharp
            // 레벨업으로 새로 조건을 만족한 스킬은 그 자리에서 습득한다. 이미 배운 스킬은 PRIMARY KEY가 막는다.
            var learned = new List<int>();
            foreach (var skill in skills.Where(skill => skill.RequiredLevel > startLevel && skill.RequiredLevel <= level))
            {
                await ExecuteAsync(connection, transaction,
                    "INSERT INTO CharacterSkill (CharacterId,SkillId,SkillLevel,LearnedAtUnixMs) SELECT @id,@skill,1,@now WHERE NOT EXISTS (SELECT 1 FROM CharacterSkill WHERE CharacterId=@id AND SkillId=@skill)", token,
                    ("@id", request.CharacterId), ("@skill", skill.SkillId), ("@now", now));
                learned.Add(skill.SkillId);
            }
```
*`DBWorkerServer/CombatRepository.cs:169-177`*

- **171행** 조건이 `RequiredLevel > startLevel && RequiredLevel <= level`, 즉 **(이전 레벨, 새 레벨] 구간**이다. 그래서 한 번에 여러 레벨이 올라도 중간 레벨의 스킬을 빠뜨리지 않는다.
- **173~175행** `WHERE NOT EXISTS`로 이미 배운 스킬이면 아무것도 넣지 않는다. 같은 보상이 두 번 처리돼도(재시도) 중복 행이 생기지 않는다. 보상 영수증(멱등)과는 별개의 이중 안전망이다.
- **176행** `learned.Add`는 **INSERT가 실제로 행을 넣었는지 확인하지 않고** 무조건 추가한다. 클라이언트에 알려 주는 "방금 배운 스킬" 목록이 정확하지 않을 수 있다는 뜻이다. 밑에서 볼 퀘스트 경로는 `inserted == 1`일 때만 넣는다. 같은 일을 두 곳이 다르게 한다.

그림으로 그리면 이렇다.

```mermaid
sequenceDiagram
  autonumber
  participant L as Field 게임 루프
  participant W as DBWorker<br/>RewardAsync
  participant G as Game DB
  L->>W: 처치 보상 요청 (RequestId)
  W->>G: BEGIN
  W->>G: 경험치·골드·레벨 UPDATE
  W->>G: (이전, 새] 레벨 구간 스킬을<br/>CharacterSkill에 INSERT (없을 때만)
  W->>G: 영수증 기록, COMMIT
  W-->>L: CombatRewardData (LearnedSkillIds 포함)
  Note over L: 루프에서 PlayerState.ApplyReward<br/>_learnedSkills에 추가
  L-->>L: QueueSkillList → 클라이언트에 SkillListResponse
```

Field는 DB가 돌려준 목록을 그대로 `PlayerState`에 반영한다.

```csharp
    public void ApplyReward(CombatRewardData reward)
    {
        var leveled = reward.Level != Level;
        Level = reward.Level;
        Exp = reward.Exp;
        Gold = reward.Gold;
        foreach (var skillId in reward.LearnedSkillIds) _learnedSkills.Add(skillId);
        Touch();
        if (!leveled) return;
        _statsDirty = true;
        if (!Dead) _hp = MaxHp;
    }

    public bool HasLearned(int skillId) => _learnedSkills.Contains(skillId);
    public IReadOnlyCollection<int> LearnedSkills => _learnedSkills;
```
*`FieldServer/World/PlayerState.cs:199-213`*

- **205행** `foreach ... _learnedSkills.Add`. Field는 스킬을 **스스로 판단해서 배우지 않는다.** DB가 확정한 결과만 받아 적는다. 골드(`SetGold`)와 같은 원칙이다(13장).
- **206~210행** `Touch()`로 `SnapshotVersion`을 올리고 레벨업이면 능력치 캐시를 무효화한 뒤 HP를 가득 채운다. 스킬 습득과 레벨업은 같은 사건이다.
- 이어서 호출한 쪽에서 `QueueSkillList(player)`를 불러 새 목록을 클라이언트에 보낸다(`FieldRuntime.cs:365`).

**셋째, 퀘스트를 마칠 때.** 22장의 퀘스트 완료 트랜잭션도 레벨이 오를 수 있으므로 스킬을 확인한다. 그런데 조건이 다르다.

```csharp
            var learned = new List<int>();
            foreach (var skill in skills.Data.Skills.Where(skill => skill.RequiredLevel <= level && (skill.ClassCode == classCode || skill.ClassCode == 255)))
            {
                var inserted = await ExecuteAsync(connection, transaction,
                    "INSERT INTO CharacterSkill (CharacterId,SkillId,SkillLevel,LearnedAtUnixMs)"
                    + " SELECT @id,@skill,1,@now WHERE NOT EXISTS (SELECT 1 FROM CharacterSkill WHERE CharacterId=@id AND SkillId=@skill)", token,
                    ("@id", request.CharacterId), ("@skill", skill.SkillId), ("@now", now));
                if (inserted == 1) learned.Add(skill.SkillId);
            }
```
*`DBWorkerServer/QuestRepository.cs:187-195`*

- **188행** 조건이 `RequiredLevel <= level`이다. **(이전, 새] 구간이 아니라 "지금 레벨 이하 전부"**다. 퀘스트 보상이 새로 조건을 맞춘 스킬뿐 아니라 **예전부터 맞았는데 아직 못 배운 스킬까지** 한꺼번에 채워 준다.
- 이 차이는 의도한 것일 수 있다. `tests/ImplementationChecks/ContentExpansionContracts.cs:113`이 "퀘스트 보상이 새로 자격이 생긴 스킬을 동기화한다"를 검사한다. 하지만 코드에 이유를 적은 주석이 없다.
- 결과적으로 **운영 중 `skill.csv`에 `RequiredLevel = 1`짜리 새 스킬을 추가해도**, 이미 있는 캐릭터는 몬스터를 잡아 레벨이 올라도 그 스킬을 못 얻는다(전투 경로는 구간 조건). 퀘스트 하나를 완료해야 그제야 채워진다. 20.2.5절에서 "행을 추가하면 새 스킬"이 새 캐릭터에게만 정확하다고 한 이유다.

**마지막으로 입장.** 입장할 때 DBWorker가 `CharacterSkill`을 읽어 `RuntimeData.LearnedSkillIds`에 담는다.

```csharp
        await using (var cmd = Command(c, t, "SELECT SkillId FROM CharacterSkill WHERE CharacterId=@id ORDER BY SkillId"))
        {
            Add(cmd, "@id", id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token)) data.LearnedSkillIds.Add(Convert.ToInt32(r.GetValue(0)));
        }
```
*`DBWorkerServer/CharacterRepository.cs:338-343`*

이 목록이 `PlayerState`의 `_learnedSkills`가 된다(`PlayerState.cs:60`). 습득은 영구 상태라서 맵을 옮기거나 다시 들어와도 유지된다. 쿨다운과 버프가 사라지는 것과 대조된다(20.3.10절).

> **한 걸음 더**: 현재 데이터의 스킬이 모두 요구 레벨 1이므로 "레벨업으로 배운다"는 경로(두 번째)는 **실제 데이터로는 한 번도 실행되지 않는다.** `ContentExpansionContracts.cs`는 격리 DB에서 스킬 1003의 `RequiredLevel`을 9로 바꿔 이 경로를 검사한다(같은 파일 주석: "실제 자료의 스킬은 모두 레벨 1이다"). 쓰지 않는 길을 위해 검사를 따로 만든 것은 옳은 일이다. 기획이 처음 레벨 5짜리 스킬을 넣는 날이 이 코드의 첫 실전이 되기 때문이다.

### 20.3.6 요청이 Field에 닿기까지: Gateway는 스킬을 모른다

클라이언트의 `UseSkillRequest`가 Gateway에 오면 `FieldRequestHandler`가 받는다.

```csharp
    private void Handle(NetworkPacket packet)
    {
        if (!_admissions.IsActive(packet.SessionId, out var admissionId)) return;
        _field.ForwardPublicAsync(packet.SessionId, admissionId, packet.Data, CancellationToken.None)
            .Observe(logger, "field request forwarding");
    }
```
*`GatewayServer/Handlers/FieldRequestHandler.cs:39-44`*

- **41행** 입장이 **활성(active)** 인 세션만 통과한다. 로그인만 하고 아직 Field에 들어가지 못한 세션은 여기서 조용히 버려진다(10장).
- **42행** 패킷을 열어 보지 않고 `packet.Data` 그대로 Field로 중계한다. 스킬 ID가 무엇인지 Gateway는 모른다. 그래서 새 스킬을 추가해도 Gateway는 건드리지 않는다.
- `.Observe(logger, ...)`는 실패를 삼키지 않고 로그로 남기는 관례다(25장).

그 앞의 문지기는 세션별 속도 제한이다.

```csharp
    private static RateKind KindOf(ushort packetId) => (PacketId)packetId switch
    {
        PacketId.MoveInput => RateKind.Move,
        PacketId.AttackNpcRequest or PacketId.UseSkillRequest or PacketId.ReviveRequest
            or PacketId.ChangeEquipmentRequest or PacketId.DiscardItemRequest
            // 6단계 콘텐츠 명령도 행동이다. 목록 조회 버킷에 같이 두면 창을 몇 개 여는 것만으로
            // 파티 수락이나 거래 확정이 조용히 사라진다.
            or PacketId.PartyCommandRequest or PacketId.SocialCommandRequest or PacketId.ShopCommandRequest
            or PacketId.MailClaimRequest or PacketId.QuestCommandRequest or PacketId.TradeCommandRequest
            // 채널 변경은 전이 절차를 통째로 돌린다. 연타로 그것을 돌리게 두면 안 된다.
            or PacketId.ChannelChangeRequest => RateKind.Action,
```
*`GatewayServer/Networking/SessionRateLimiter.cs:61-71`*

`UseSkillRequest`는 이동(`Move`, 초당 30)이 아니라 **행동(`Action`) 버킷**에 속한다. 기본 한도는 초당 20건이다(`GatewayOptions.cs:86`). 기본 공격·부활·장비 변경·거래·상점 명령과 **같은 버킷을 나눠 쓴다**. 즉 스킬을 초당 20번 넘게 보내는 클라이언트는 Gateway에서 먼저 잘린다. 이 한도는 쿨다운의 대체재가 아니다. 쿨다운이 가장 짧은 `속사`(2초)도 이 한도보다 훨씬 느리다. 속도 제한이 막는 것은 "서버를 두드려 부하를 만드는 일"이고, 쿨다운이 막는 것은 "게임 규칙을 어기는 일"이다. 둘은 서로 다른 층이다(34장).

Gateway는 Field의 응답도 걸러서 내려보낸다. `FieldGameConnectionManager.cs:187`의 허용 목록에 `SkillListResponse`와 `SkillUsed`가 들어 있고 목록에 없는 패킷은 클라이언트로 가지 못한다. 새 서버 패킷 ID를 추가할 때 이 목록을 빠뜨리면 클라이언트가 영영 응답을 받지 못한다는 뜻이다. (`ForwardAllowlistTests`가 이 목록을 고정한다.)

---

### 20.3.7 명령 큐로 들어가기: `QueueClientPacketAsync`

Field에 온 공개 패킷은 `QueueClientPacketAsync` 한 곳에서 종류별로 갈라진다. 이 장에 관련된 가지는 스킬 목록 요청과 스킬 사용이다.

```csharp
    public async Task QueueClientPacketAsync(string gatewayInstanceId, string sessionId, string admissionId,
        long routeEpoch, byte[] publicPacket, CancellationToken token)
    {
        if (publicPacket.Length < PacketHeader.Size || publicPacket.Length > PacketHeader.MaxFrameSize) return;
        var player = await OnLoopAsync(() => _world.TryGet(admissionId, out var value)
            && value.Admission.GatewayInstanceId == gatewayInstanceId && value.Admission.SessionId == sessionId
            && value.RouteEpoch == routeEpoch ? value : null, token);
        if (player is null) return;

        switch ((PacketId)PacketHeader.ReadId(publicPacket))
        {
            case PacketId.EquipmentInventoryRequest:
                await OnLoopAsync(() =>
                {
                    QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
                    return 0;
                }, token);
                return;

            case PacketId.SkillListRequest:
                await OnLoopAsync(() => { QueueSkillList(player); return 0; }, token);
                return;

            case PacketId.UseSkillRequest:
                var useSkill = MemoryPackSerializer.Deserialize<UseSkillRequest>(publicPacket);
                if (useSkill is not null) await UseSkillAsync(admissionId, player, useSkill, token);
                return;
```
*`FieldServer/World/FieldRuntime.cs:133-159`*

- **136행** 크기부터 본다. 헤더(6바이트)보다 작거나 프레임 상한(8,192바이트)을 넘으면 읽어 보지도 않고 버린다.
- **137~140행** 첫 번째 `OnLoopAsync`는 "이 요청을 보낸 연결이 정말 이 입장의 현재 연결인가"를 **루프 안에서** 확인한다. Gateway 인스턴스, 세션 ID, `RouteEpoch`가 모두 맞아야 `PlayerState`를 돌려준다. 재접속이나 인계로 세션이 바뀐 직후에 옛 연결이 보낸 요청이 늦게 도착해도 여기서 걸러진다(11장).
- **152~154행** `SkillListRequest`는 루프 안에서 `QueueSkillList`만 부른다.
- **156~159행** `UseSkillRequest`는 역직렬화하고 `UseSkillAsync`에 넘긴다. **역직렬화가 이 함수 안, 즉 루프 바깥에서** 일어난다는 점에 주의한다. 깨진 페이로드는 `null`이 되거나 예외가 될 수 있다. `null`이면 조용히 무시하고(`is not null`), 예외 처리는 호출한 쪽(Gateway 링크)에 맡긴다. 이 경로를 일부러 깨뜨려 본 실험은 하지 않았다.

이어서 `UseSkillAsync`다.

```csharp
    /// <summary>
    /// 스킬 사용은 Field 루프에서 검증하고 쿨다운을 시작한 뒤 효과를 적용한다.
    /// 검증에서 막히면 쿨다운을 쓰지 않고 시전자에게만 실패를 알린다.
    /// </summary>
    private async Task UseSkillAsync(string admissionId, PlayerState player, UseSkillRequest request, CancellationToken token)
    {
        var kill = await OnLoopAsync(() => ApplySkill(admissionId, player, request), token);
        if (kill is not null) await GrantKillRewardAsync(admissionId, player, kill, token);
    }
```
*`FieldServer/World/FieldRuntime.cs:861-869`*

`OnLoopAsync(() => ApplySkill(...))`가 핵심 한 줄이다. 여기서 만든 클로저는 **다음 틱의 명령 단계**에서 게임 루프 위에서 실행되고, 그 결과(처치 정보 또는 `null`)가 이 `await`로 돌아온다. 12장에서 본 것처럼 틱 하나의 첫 단계가 명령 큐 비우기다. 처치가 일어났다면(`kill is not null`) **루프 바깥에서** 보상 요청을 이어 간다. 보상은 DBWorker 트랜잭션이라 루프 안에서 기다릴 수 없기 때문이다. 그 뒤는 [19장](ch19-combat-growth.md)이다.

### 20.3.8 검증 사다리: `AcceptSkill`

검증은 `AcceptSkill` 한 메서드에 모여 있고 **위에서 아래로 한 계단씩** 오른다. 한 계단이라도 막히면 그 지점에서 결과 코드를 돌려주고 끝난다.

```csharp
    // Field 루프에서만 호출한다. 통과하면 쿨다운이 시작되고 적용할 스킬과 최종 위력을 돌려준다.
    private (SkillUseResult Result, SkillData? Skill, int Power) AcceptSkill(string admissionId, PlayerState player, UseSkillRequest request)
    {
        if (!_world.TryGet(admissionId, out var current) || current != player || player.Transferring || player.Dead) return (SkillUseResult.Failed, null, 0);
        if (!_skills.TryGet(request.SkillId, out var skill)) return (SkillUseResult.UnknownSkill, null, 0);
        // 직업·레벨 조건에 더해 이 캐릭터가 실제로 배운 스킬인지 본다.
        if (!skill.Allows(player.Appearance.ClassCode, player.Level) || !player.HasLearned(skill.SkillId)) return (SkillUseResult.NotLearned, null, 0);

        var now = _time.GetTimestamp();
        if (!player.SkillReady(skill.SkillId, now)) return (SkillUseResult.Cooling, null, 0);

        if ((SkillTarget)skill.Target == SkillTarget.Enemy)
        {
            if (!_world.TryGetNpc(request.TargetNpcId, out var npc) || npc.MapId != player.MapId || !npc.Alive) return (SkillUseResult.NoTarget, null, 0);
            var dx = npc.X - player.X; var dy = npc.Y - player.Y;
            if (dx * dx + dy * dy > skill.Range * skill.Range) return (SkillUseResult.OutOfRange, null, 0);
        }

        player.StartCooldown(skill.SkillId, skill.CooldownMs, now);
        gameLog?.Enqueue(GameEventType.SkillUse, player.Admission.AccountId, player.Admission.CharacterId, skill.SkillId);
        // 스킬 위력은 캐릭터의 공격력 위에 얹힌다. 공격력 버프는 이미 Attack에 반영되어 있다.
        return (SkillUseResult.None, skill, player.Attack + skill.Power);
    }
```
*`FieldServer/World/FieldRuntime.cs:911-933`*

```mermaid
flowchart TD
  A{"1 입장 중인 캐릭터이고<br/>전이 중·사망이 아닌가"} -->|"아니오"| F["Failed"]
  A -->|"예"| B{"2 카탈로그에 있는 스킬인가"}
  B -->|"아니오"| U["UnknownSkill"]
  B -->|"예"| C{"3 직업·레벨이 맞고<br/>배웠는가"}
  C -->|"아니오"| N["NotLearned"]
  C -->|"예"| D{"4 쿨다운이 끝났는가"}
  D -->|"아니오"| CO["Cooling"]
  D -->|"예"| E{"5 Target이 Enemy라면<br/>같은 맵의 살아 있는 NPC이고<br/>사거리 안인가"}
  E -->|"대상 없음"| NT["NoTarget"]
  E -->|"사거리 밖"| OR["OutOfRange"]
  E -->|"통과"| OK["쿨다운 시작 + 게임 로그<br/>효과 적용으로"]
```

계단마다 뜻을 풀어 본다.

- **914행(1단계)** `_world.TryGet(admissionId, ...) && current == player`는 "그사이 이 캐릭터가 퇴장하지 않았나, 같은 객체가 맞나"의 재확인이다. 앞의 `QueueClientPacketAsync`가 `PlayerState`를 찾았다고 해서 그것이 **명령이 실행될 때도 월드에 있다**는 보장은 없다. 두 번의 `OnLoopAsync` 사이에 틱이 지나갔을 수 있기 때문이다. `Transferring`(맵 전이 중)이면 월드에서 곧 사라질 캐릭터이므로 효과를 내지 않고, `Dead`면 죽은 사람이므로 거절한다. 클라이언트는 죽은 동안 스킬 키를 눌러도 보내지 않지만(`FieldScene.cs:705`) 서버가 따로 막는다.
- **915행(2단계)** `TryGet`이 실패하는 경우는 존재하지 않는 번호, **`Enabled = 0`으로 꺼진 스킬**, 그리고 카탈로그 적재에 실패한 Field다. 세 경우 모두 `UnknownSkill`이다. 꺼진 스킬을 이미 배운 캐릭터가 써 보려 해도 여기서 막힌다. 스킬을 끄는 킬 스위치가 실제로 작동하는 곳이 이 줄이다(Field 재기동이 필요하다).
- **917행(3단계)** `Allows`(직업·레벨)와 `HasLearned`(습득)를 **둘 다** 요구한다. 어느 쪽에서 걸렸는지 구분하지 않고 같은 `NotLearned`를 돌려주는 점은 의도적일 수 있다. 어느 조건이 모자랐는지를 공격자에게 알려 줄 이유가 없기 때문이다. 단 정직한 부작용이 있다. 이미 배운 스킬의 `RequiredLevel`을 나중에 올리면 그 스킬은 **목록에는 보이는데(습득 기준) 쓰면 `NotLearned`가 된다**(20.4.9절).
- **919~920행(4단계)** `now`는 요청이 도착한 시각이 아니라 **이 명령이 실행되는 순간**의 시각이다. 큐에서 기다린 시간은 쿨다운 판정에 영향이 없다. 쿨다운 판정 자체는 `PlayerState.SkillReady`가 한다(20.3.10절).
- **922~927행(5단계)** `Target`이 `Enemy`일 때만 대상을 본다. 대상이 월드에 없거나 **다른 맵**이거나 죽었으면 `NoTarget`이다. 거리는 제곱끼리 비교한다(`dx*dx + dy*dy > Range*Range`). 제곱근을 피하는 흔한 최적화이고, 경계는 **`>`이므로 정확히 사거리와 같은 거리는 통과**한다(20.4.2절에서 110px와 111px로 확인한다).
- **929행** **쿨다운은 모든 계단을 통과한 뒤에야 시작된다.** 그래서 사거리가 모자라거나 대상이 없어 실패한 시전은 쿨다운을 쓰지 않는다. 플레이어에게 친절한 규칙이다. (20.4.1절에서 직접 확인했다.)
- **930행** 쿨다운이 시작되는 순간 게임 로그(`GameEventType.SkillUse`)를 큐에 넣는다(32장). 효과가 이후에 실패해도 로그는 남는다.
- **932행** 돌려주는 위력은 `player.Attack + skill.Power`다. 공격력 버프는 `Attack` 속성 안에 이미 들어 있다(20.3.11절).

이 사다리에는 눈에 띄지 않는 특징이 있다. **세 가지 거짓말이 모두 같은 곳에서 막힌다.** 위력을 속이려는 시도는 패킷에 위력 필드가 없어서, 쿨다운을 속이려는 시도는 4단계에서, 사거리를 속이려는 시도는 5단계에서 막힌다. 모두 서버가 가진 값(카탈로그, `PlayerState`, `FieldNpc`)으로 판정하고 클라이언트가 보낸 것은 **번호 두 개**뿐이다.

한편 빠진 것도 있다. 이 사다리의 **거절은 `AnomalyWatch`에 기록되지 않는다.** 기본 공격(`AttackNpcAsync`)은 쿨다운·대상·사거리에서 걸릴 때마다 `Anomalies.RecordRejectedAttack`을 부르지만(`FieldRuntime.cs:259`, `260`, `263`), 스킬 거절에는 그 호출이 없다. "정상 클라이언트는 이런 요청을 거의 보내지 않는다"는 관찰 신호가 스킬에서는 비어 있다(20.6절).

### 20.3.9 `Kind`별 처리기: `ApplySkill`

사다리를 통과하면 효과를 낸다.

```csharp
    // Field 루프에서만 호출한다. 검증·쿨다운·효과 적용·브로드캐스트가 한 틱 안에서 끝난다. 처치했으면 그 정보를 돌려준다.
    private Kill? ApplySkill(string admissionId, PlayerState player, UseSkillRequest request)
    {
        var accepted = AcceptSkill(admissionId, player, request);
        if (accepted.Skill is null)
        {
            QueueSkillUsed(player, player, request.SkillId, request.TargetNpcId, accepted.Result, 0, 0);
            return null;
        }

        var skill = accepted.Skill;
        var now = _time.GetTimestamp();
        var result = SkillUseResult.None;
        var amount = 0;
        Kill? kill = null;

        switch ((SkillKind)skill.Kind)
        {
            case SkillKind.Damage:
                if (!_world.TryGetNpc(request.TargetNpcId, out var npc) || !npc.Alive) { result = SkillUseResult.Failed; break; }
                // 스킬 위력은 기본 공격력에 더해진다. 방어를 빼는 공식은 기본 공격과 같은 것을 쓴다.
                var hpBefore = npc.Hp;
                kill = Strike(player, npc, accepted.Power, now);
                amount = hpBefore - npc.Hp;
                break;
            case SkillKind.Heal:
                amount = player.Heal(skill.Power);
                break;
            default:
                player.ApplyBuff(skill, now);
                amount = skill.BuffValue;
                break;
        }

        IEnumerable<PlayerState> viewers = result == SkillUseResult.None ? ViewersOf(player) : [player];
        foreach (var viewer in viewers)
            QueueSkillUsed(viewer, player, skill.SkillId, request.TargetNpcId, result, amount, skill.CooldownMs);
        return kill;
    }
```
*`FieldServer/World/FieldRuntime.cs:871-909`*

- **874~879행** 사다리에서 걸렸으면 실패 코드를 **시전자 한 명에게만** 보낸다(`QueueSkillUsed(player, player, ...)`). `Amount`와 `CooldownMs`는 0이다. 같은 맵의 다른 사람에게 누군가의 실패를 알릴 이유가 없다.
- **887행** `switch ((SkillKind)skill.Kind)`가 **코드 확장 경계의 실체**다. `byte`를 enum으로 바꿔 분기한다.
- **889~895행 피해**: `Strike`를 부른다. 기본 공격은 `Strike(player, npc, player.Attack, now)`로, 스킬은 `Strike(player, npc, accepted.Power, now)`로 부른다(`FieldRuntime.cs:266`). 즉 **같은 함수의 인자만 다르다.** `Strike`는 `CombatFormula.Damage(attackPower, npc.Type.Defence)`로 피해를 구하고, NPC가 살아 있으면 반격을 받고, 죽었으면 `Kill`을 돌려준다(273~279행).
- **894행** `amount`는 **NPC의 HP가 실제로 줄어든 양**(`hpBefore - npc.Hp`)이다. 공식이 낸 값이 아니라 결과를 쓰므로 NPC의 남은 HP를 넘는 과잉 피해는 잘려 나간다. 화면에 뜨는 숫자가 실제로 깎인 양과 일치한다.
- **896~898행 회복**: `player.Heal(skill.Power)`. 돌려준 값이 **실제 회복량**이다(아래).
- **899~902행 그 외 = 버프**: `case SkillKind.Buff:`가 **없다.** `default`가 버프를 처리한다. `Kind`가 `Buff`(2)가 아닌 어떤 숫자(예: 9)여도 이 가지에 들어와 `ApplyBuff`를 부른다. 이것이 20.3.2절에서 말한 "`byte`에는 아무 숫자나 담긴다"의 귀결이다(20.4.7절).
- **905~907행** 성공이면 `ViewersOf(player)`에게, 실패면 시전자에게만 보낸다. `ViewersOf`는 "이 캐릭터가 시야에 들어 있는 모든 세션과 자기 자신"이다(`FieldRuntime.cs:461~462`).

회복과 쿨다운의 사소한 상호작용 하나. `Heal`이 0을 돌려줘도(이미 HP가 가득 찼어도) 사다리는 이미 통과했으므로 **쿨다운은 쓰인다.** 가득 찬 상태에서 `응급 처치`(쿨다운 20초)를 누르면 아무 효과 없이 20초를 잃는다. 클라이언트가 이를 막아 주지도 않는다. 게임 규칙으로 허용할지는 기획의 몫이지만, "효과가 없었는데 쿨다운은 쓰였다"는 것은 알고 있어야 한다. (직접 실행한 결과에서는 NPC의 반격으로 HP가 1 깎인 직후라 회복량이 1이었다. 완전히 가득 찬 경우는 위 코드에서 도출한 것이다.)

`PlayerState.Heal`은 이렇게 생겼다.

```csharp
    /// <summary>회복한 양을 돌려준다. 이미 가득 찼거나 죽어 있으면 0이다.</summary>
    public int Heal(int amount)
    {
        if (Dead) return 0;
        var healed = Math.Clamp(amount, 0, MaxHp - Hp);
        _hp = Hp + healed;
        if (healed > 0) Touch();
        return healed;
    }
```
*`FieldServer/World/PlayerState.cs:173-181`*

- 죽어 있으면 0이다. 부활은 별도 절차(`Revive`)로만 된다. 시체에 치유 스킬이 들어가지 않는다.
- `Math.Clamp(amount, 0, MaxHp - Hp)`가 **최대 HP를 넘는 회복을 잘라 낸다.** 음수 회복(`Power`가 음수)은 0으로 막힌다. 회복량이 데이터 오류로 음수여도 HP를 깎는 데 쓰이지는 못한다.
- `healed > 0`일 때만 `Touch()`로 `SnapshotVersion`을 올린다. 아무 변화가 없으면 시야 안 모두에게 상태 묶음을 다시 보내지 않는다(16장).

### 20.3.10 쿨다운: 시각 기준

쿨다운은 사전 하나다.

```csharp
    private readonly Dictionary<int, Cooldown> _cooldowns = [];     // SkillId -> 언제 시작한 얼마짜리 쿨다운인가
    private readonly Dictionary<byte, ActiveBuff> _buffs = [];      // 버프 종류마다 최대 한 개다
```
*`FieldServer/World/PlayerState.cs:83-84`*
```csharp
    private readonly record struct Cooldown(long StartedAt, TimeSpan Duration);
    private readonly record struct ActiveBuff(int SkillId, int Value, long StartedAt, TimeSpan Duration);
```
*`FieldServer/World/PlayerState.cs:95-96`*
```csharp
    public bool SkillReady(int skillId, long timestamp)
        => !_cooldowns.TryGetValue(skillId, out var cooldown) || _time.GetElapsedTime(cooldown.StartedAt, timestamp) >= cooldown.Duration;

    public void StartCooldown(int skillId, int cooldownMs, long timestamp)
        => _cooldowns[skillId] = new Cooldown(timestamp, TimeSpan.FromMilliseconds(cooldownMs));
```
*`FieldServer/World/PlayerState.cs:215-219`*

- 스킬 ID마다 `(시작 시각, 길이)`를 기억한다. 13장에서 본 대로 "끝났는가"는 `시작 이후 경과 >= 길이`로 판정하므로 **해제 이벤트도 타이머도 필요 없다.** 끝난 항목은 지워지지 않고 남는다(스킬이 열 개 안팎이라 문제가 되지 않는다).
- `StartedAt`은 `TimeProvider.GetTimestamp()`가 주는 **단조 증가 눈금**이다(`PlayerState.cs:7`의 주석: "벽시계가 아니라 단조 증가 눈금"). 시스템 시계를 사람이 바꾸거나 NTP가 보정해도 쿨다운이 갑자기 풀리거나 길어지지 않는다.
- 경계는 `>=`다. **정확히 `CooldownMs`가 지난 순간 다시 쓸 수 있다.** `PlayerSkillTests`가 2999ms에는 막히고 3000ms에는 풀리는 것을 고정한다. (직접 실행: 20.7절)
- 쿨다운은 스킬 ID마다 따로 센다. 공용 쿨다운(Global Cooldown)이 **없다.** 스킬 A를 쓴 직후 스킬 B를 바로 쓸 수 있다.
- 클라이언트가 보낸 시각을 쓰는 곳은 어디에도 없다.

#### 시각 기준 대 틱 기준

12장은 이 서버에 **두 가지 시간축**이 섞여 있다고 짚었다. 스킬 영역에 대입하면 다음과 같다.

| 규칙 | 시간축 | 근거 |
| --- | --- | --- |
| 쿨다운이 끝났는가 | **시각** (경과 시간 비교) | `PlayerState.cs:215~216` |
| 버프의 남은 시간 | **시각** | `PlayerState.cs:256` |
| 버프를 사전에서 **지우는 때** | **틱** (`FieldWorld.Tick`이 불러야만) | `FieldWorld.cs:101` |
| 이동 속도 버프의 효과 | **틱** (매 틱 걸음에 곱한다) | `FieldWorld.cs:105` |
| 공격력 버프의 효과 | 명령을 처리하는 **그 순간** | `PlayerState.cs:101` |
| 클라이언트 쿨다운 표시 | 클라이언트 시계 + 서버가 준 `CooldownMs` | `FieldScene.cs:773` |

쿨다운 판정은 **틱이 얼마나 밀렸는지와 무관하다.** 서버가 1초 멈췄다 깨어나도 쿨다운은 벽시계(정확히는 단조 시계)대로 1초 줄어 있다. 이것이 쿨다운을 틱 횟수로 세지 않은 이유이고, 부하에도 규칙이 일정한 장점이다. 반대로 12.4.3절의 지적처럼 **이동은 틱 수만큼만 전진**한다. 그래서 서버가 1초 박자를 잃으면 6초짜리 `질주`는 벽시계로 1초(틱 20개 분량의 이동)를 잃는다. 같은 버프의 "시간"과 "효과"가 서로 다른 시간축을 쓰기 때문에 생기는 일이다.

세 번째 줄이 가장 미묘하다. 시각으로 재는 버프가 **틱에서 지워진다**는 것은, 만료 시각이 지났어도 다음 `ExpireBuffs`가 돌 때까지는 사전에 남아 있다는 뜻이다. 20.4.4절에서 직접 실행해 이 틈을 본다.

#### 저장되지 않는다

쿨다운도 버프도 `PlayerState`에만 있다. 13장이 정리한 대로 DB에 저장되지 않고, 이 장의 관점에서 정확한 결과는 이렇다.

- **퇴장 뒤 재입장**: 새 `PlayerState`가 만들어진다. 모든 쿨다운이 끝난 상태이고 버프는 없다. (`docs/combat-system.md` 5절이 "저장하지 않는다"고 명시하고 이유를 적는다. 쿨다운은 재접속마다 시각 동기화 비용이 들고, 버프는 이어 붙이면 "로그아웃으로 버프 아끼기"가 생기기 때문이다.)
- **맵 전이·채널 변경**: 객체를 버리고 새로 만든다. 13장이 코드에서 도출한 대로 **포털을 지나도 같은 일이 일어난다.** 이것은 문서가 적은 "로그아웃" 이유와는 무관한 경로다. 포털 왕복이 20초짜리 쿨다운을 지우는 수단이 되는지는 20.4.1절에서 짚는다.
- **재접속(재개)**: 객체가 그대로이므로 쿨다운과 버프가 **유지된다**(13.4.5절).
- **Field 프로세스 죽음**: 메모리와 함께 사라진다. 이어받은 Field는 DB에서 입장시키므로 쿨다운 없는 새 `PlayerState`다.

![스킬을 쓴 순간부터 쿨다운 15초와 버프 10초가 겹쳐 흐르는 타임라인](../images/ch20-cooldown-buff-timeline.svg)

앞 절의 쿨다운과 다음 절의 버프는 같은 스킬 사용에서 함께 시작한다. 위 그림에서 둘이 서로 다른 시각에 끝나는 모습을 먼저 확인하고 이어서 읽는다.

### 20.3.11 버프: 슬롯 하나, 소비 지점 셋

버프는 쿨다운과 같은 모양의 사전이지만 **키가 스킬 ID가 아니라 버프 종류**다.

```csharp
    /// <summary>같은 종류의 버프는 덮어써서 지속 시간을 새로 시작한다.</summary>
    public void ApplyBuff(SkillData skill, long timestamp)
    {
        // 표 검증이 막지만, 표가 어떻게 들어오든 이동 속도 버프가 벽 통과 걸음이 되지 않도록 한 번 더 묶는다.
        var value = Math.Clamp(skill.BuffValue, 0, SkillBuffLimits.MaxPercent(skill.BuffKind));
        _buffs[skill.BuffKind] = new ActiveBuff(skill.SkillId, value, timestamp, TimeSpan.FromMilliseconds(skill.DurationMs));
        Touch();
    }

    public void ExpireBuffs(long timestamp)
    {
        foreach (var kind in _buffs.Where(buff => Remaining(buff.Value, timestamp) <= TimeSpan.Zero).Select(buff => buff.Key).ToArray())
        {
            _buffs.Remove(kind);
            Touch();
        }
    }

    private TimeSpan Remaining(ActiveBuff buff, long timestamp) => buff.Duration - _time.GetElapsedTime(buff.StartedAt, timestamp);

    /// <summary>버프가 올려 주는 값(%). 걸려 있지 않으면 0이다.</summary>
    public int BuffValue(SkillBuffKind kind) => _buffs.TryGetValue((byte)kind, out var buff) ? buff.Value : 0;
```
*`FieldServer/World/PlayerState.cs:238-259`*

- **238~245행 `ApplyBuff`** 먼저 `Math.Clamp(skill.BuffValue, 0, SkillBuffLimits.MaxPercent(skill.BuffKind))`로 값을 0~상한으로 묶고(241~242행. 이 두 줄은 이 장을 처음 쓴 뒤에 들어왔다. 20.4.6절), 그다음 `_buffs[skill.BuffKind] = new ActiveBuff(...)`로 같은 종류가 있으면 **통째로 덮어쓴다.** 값, 시작 시각, 길이, 원인 스킬이 모두 새 것으로 바뀐다. 누적도 연장도 아니다. 새 버프가 더 약해도 덮어쓴다(20.4.5절). `Touch()`로 시야 안 모두에게 바뀐 상태를 보낼 준비를 한다.
- **247~254행 `ExpireBuffs`** 만료된 종류를 모아 놓고(`ToArray()`) 지운다. 순회 중에 사전을 고치면 예외가 나므로 먼저 배열로 복사한다. 지울 때마다 `Touch()`다. **이 메서드는 `FieldWorld.Tick`만 부른다**(`FieldWorld.cs:101`). 이동 입력이 없어도, 죽어 있어도 플레이어마다 매 틱 호출된다. 아무도 호출하지 않으면 버프는 영원히 남는다.
- **256행** 남은 시간은 `길이 - 경과`다. 0 이하면 만료다. `<= TimeSpan.Zero`이므로 **정확히 길이만큼 지난 순간이 만료**다. `PlayerSkillTests`가 9999ms에는 `RemainMs == 1`로 남고 10000ms에는 사라지는 것을 고정한다.
- **259행 `BuffValue`** 걸려 있지 않으면 0을 돌려준다. 소비하는 쪽은 버프가 있는지 따로 묻지 않고 그냥 더하거나 곱하면 된다. **하지만 이 메서드는 만료 시각을 확인하지 않는다.** 사전에 있으면 값을 준다. 이 한 줄의 성질이 20.4.4절의 "만료 경계"를 만든다.

소비 지점은 세 곳이고 `BuffKind`마다 **하드코딩**되어 있다. 새 종류의 버프를 추가하려면 enum과 함께 이 계산식들을 고쳐야 한다.

**1) 공격력** — `PlayerState.Attack`

```csharp
    /// <summary>공격력 버프까지 반영한 최종 공격력.</summary>
    public int Attack { get { EnsureStats(); return _attack + _attack * BuffValue(SkillBuffKind.AttackPower) / 100; } }
```
*`FieldServer/World/PlayerState.cs:100-101`*

기본 공격력(직업·레벨 기본값 + 장착 장비 합계)에 `버프 %`를 곱해 더한다. 정수 나눗셈이므로 `10 + 10 * 40 / 100 = 14`(실행 결과와 같다). 중요한 점이 둘이다. 첫째, **이 속성은 기본 공격과 스킬 모두의 입력**이다(`AttackNpcAsync`의 `player.Attack`, `AcceptSkill`의 `player.Attack + skill.Power`). 그래서 `전투 함성`은 스킬 피해뿐 아니라 기본 공격도 세게 만든다. 둘째, 버프는 **`skill.Power`에는 곱해지지 않는다.** `강타`(위력 25)는 `(공격력 × 1.4) + 25`이지 `(공격력 + 25) × 1.4`가 아니다. `docs/skill-system.md`의 "Power에 백분율만큼 더한 최종 위력" 표현은 이 점에서 코드와 다르다(20.6절).

**2) 이동 속도** — `FieldWorld.Tick`

```csharp
        foreach (var player in _players.Values)
        {
            player.ExpireBuffs(timestamp);
            if (player.Dead || _time.GetElapsedTime(player.LastInputTimestamp, timestamp) > InputExpiry || (player.DirectionX == 0 && player.DirectionY == 0)) continue;
            var scale = player.DirectionX != 0 && player.DirectionY != 0 ? 0.70710678f : 1f;
            // 한 tick에 나아가는 거리는 능력치 표의 초당 이동 속도에서 온다. 이동 속도 버프가 백분율로 더해진다.
            var distance = player.MoveSpeed * (float)TickPeriod.TotalSeconds * (1f + player.BuffValue(SkillBuffKind.MoveSpeed) / 100f) * scale;
            var x = player.X + player.DirectionX * distance;
            var y = player.Y + player.DirectionY * distance;
            if (MapCatalog.IsWalkable(player.MapId, x, player.Y)) player.MoveTo(x, player.Y);
            if (MapCatalog.IsWalkable(player.MapId, player.X, y)) player.MoveTo(player.X, y);
        }
```
*`FieldServer/World/FieldWorld.cs:99-110`*

- **101행** 플레이어마다 **먼저** `ExpireBuffs`를 부른다. 같은 틱 안에서 만료가 이동 계산보다 앞선다. 그래서 이동 속도 버프는 만료 시각을 지난 틱에서는 **이미 효과가 없다.** 20.4.4절의 공격력 버프와 대조된다.
- **102행** 죽었거나 입력이 250ms 지났거나 방향이 (0,0)이면 이번 틱은 이동하지 않는다. 하지만 `ExpireBuffs`는 이 `continue` **앞**에 있으므로 서 있어도 만료는 처리된다.
- **105행** `속도 × 0.05초 × (1 + 버프% / 100) × 대각선 보정`이다. `BuffValue`의 값은 이제 표 검증과 `ApplyBuff`가 100%로 묶는다. 이 한 줄이 14장 터널링 논의와 이어진다(20.4.6절).
- **108~109행** 계산한 거리로 X, Y를 따로 이동한다(14장의 축 분리).

**3) 방어** — `PlayerState.ApplyDamage`

```csharp
    public int ApplyDamage(int damage, long nowUnixMs, out bool died)
    {
        died = false;
        if (Dead) return 0;
        // 방어 버프는 받는 피해를 백분율로 줄이지만 최소 1은 들어간다.
        var reduced = CombatFormula.Reduce(damage, BuffValue(SkillBuffKind.Defense));
        var dealt = Math.Min(Hp, reduced);
        _hp = Hp - dealt;
        Touch();
        if (_hp > 0) return dealt;
        DeadAtUnixMs = nowUnixMs;
        DirectionX = 0;
        DirectionY = 0;
        Dirty = true;
        died = true;
        return dealt;
    }
```
*`FieldServer/World/PlayerState.cs:155-171`*

160행이 방어 버프의 소비 지점이다. `CombatFormula.Reduce(damage, 방어 버프 %)`가 `max(1, damage - damage * percent / 100)`를 계산한다. 퍼센트가 100 이상이면 `damage - damage * percent / 100`이 0 이하이므로 **항상 1**이 된다. 데이터가 `BuffValue = 500`이어도 받는 피해가 음수가 되어 HP가 늘어나는 일은 없다. `Math.Max(1, ...)`가 데이터 오류에 대한 안전망 역할을 한다. 다만 "피해 1"은 사실상 무적이다(20.4.6절).

**4) 시야 전달** — 버프가 다른 사람 눈에 보이는 길

버프는 시전자만 아는 것이 아니다. 다른 플레이어 화면의 캐릭터 머리 위 아이콘도 이 정보로 그린다.

```csharp
    private PlayerBuffData[] BuffSnapshot(long timestamp) => _buffs
        .Select(buff => new PlayerBuffData { SkillId = buff.Value.SkillId, BuffKind = buff.Key, Value = buff.Value.Value, RemainMs = (int)Math.Max(0, Remaining(buff.Value, timestamp).TotalMilliseconds) })
        .ToArray();
```
*`FieldServer/World/PlayerState.cs:384-386`*

`BuffSnapshot`이 `EntityEnter`(시야에 처음 들어올 때)와 상태가 바뀐 `EntityDelta`에 실린다(`FillEnter`, `FillDelta`). **남은 시간(`RemainMs`)**은 그 시점의 값이다. 시야 전달 규칙은 16장에서 다뤘고 여기서는 두 가지만 기억한다. `ApplyBuff`와 `ExpireBuffs`가 `Touch()`를 부르므로 **걸리는 순간과 풀리는 순간에는 반드시** 시야 안 모두에게 새 스냅샷이 간다. 그 사이에는 `SnapshotVersion`이 안 오르면 보내지 않는다. 그래서 클라이언트가 받은 `RemainMs`는 **마지막으로 받은 시점의 값**이고, 클라이언트가 스스로 줄여 가며 보여 주지 않으면 화면의 남은 시간 숫자는 멈춰 있다(20.3.12절).

죽음과 버프의 관계도 한 줄 있다.

```csharp
    public void Revive(float x, float y)
    {
        DeadAtUnixMs = 0;
        _statsDirty = true;
        _hp = MaxHp;
        _buffs.Clear();
        Touch();
        MoveTo(x, y);
    }
```
*`FieldServer/World/PlayerState.cs:188-196`*

`Revive`가 `_buffs.Clear()`로 모든 버프를 지운다. 죽었다 살아나면 버프가 사라진다. 반면 쿨다운은 건드리지 않는다. 죽는 동안에도 계속 흐른다.

```mermaid
stateDiagram-v2
  direction LR
  [*] --> Empty
  Empty: 빈칸
  Active: 걸림
  Empty --> Active: ApplyBuff
  Active --> Active: 같은 종류 ApplyBuff<br/>값·시작·길이를 통째로 교체
  Active --> Empty: ExpireBuffs<br/>남은 시간 0 이하, 틱마다 검사
  Active --> Empty: Revive
  Active --> [*]: 퇴장·전이로 PlayerState 폐기
```

### 20.3.12 클라이언트 쪽: 쿨다운 표시, 버프 HUD, 그리고 이동 속도

서버는 권위를 갖지만 **화면은 클라이언트가 그린다.** `TestClient`의 `FieldScene`이 스킬 UI를 맡는다. 키 1~9에 스킬 목록의 앞 아홉 개를 붙이고, 누르면 `UseSkill`이 불린다.

```csharp
    private void UseSkill(SkillData skill, GameTime gameTime)
    {
        if (_dead)
        {
            ShowSkillMessage("죽어 있는 동안에는 스킬을 쓸 수 없습니다.", gameTime);
            return;
        }
        if (Remaining(skill, gameTime) > TimeSpan.Zero)
        {
            ShowSkillMessage($"{skill.Name}은(는) 아직 준비되지 않았습니다.", gameTime);
            return;
        }

        long targetNpcId = 0;
        if ((SkillTarget)skill.Target == SkillTarget.Enemy)
        {
            targetNpcId = ResolveTargetNpcId(skill);
            if (targetNpcId == 0)
            {
                ShowSkillMessage($"{skill.Name}의 사거리 안에 대상이 없습니다.", gameTime);
                return;
            }
            _targetNpcId = targetNpcId;
        }

        _ = SendUseSkillAsync(skill.SkillId, targetNpcId);
    }
```
*`TestClient/Scenes/FieldScene.cs:703-729`*

- **705~709행, 710~714행** 클라이언트도 죽었는지와 쿨다운을 **미리 확인한다.** 서버가 어차피 막을 것을 한 번 더 막는 것은 낭비된 왕복과 `Cooling` 응답을 줄이려는 사용자 경험(UX)이다. **보안 장치가 아니다.** 고쳐진 클라이언트는 이 검사를 건너뛴다. 검사가 있다는 이유로 서버 검사를 줄이면 안 된다.
- **717~726행** 대상이 필요한 스킬이면 `ResolveTargetNpcId`로 대상을 고른다. 현재 선택한 대상이 사거리 안이면 그것을, 아니면 사거리 안에서 가장 가까운 NPC를 고른다. 없으면 보내지 않는다. 이 사거리 계산은 **클라이언트가 가진 NPC 위치와 자기 예측 위치**로 한다. 서버의 값과 약간 다를 수 있으므로 사거리 경계의 요청은 서버에서 `OutOfRange`가 될 수 있다.

응답을 받는 쪽이 쿨다운 표시를 시작하는 곳이다.

```csharp
    // 서버가 승인한 시전만 쿨다운을 시작한다. 쿨다운의 원본은 언제나 서버다.
    private void ApplySkillUsed(SkillUsed used, GameTime gameTime)
    {
        if (used.Result == (short)SkillUseResult.None && _vision.Players.TryGetValue(used.CharacterId, out var caster))
        {
            caster.PlaySkill(used.SkillId);
            var from = used.CharacterId == _onlineEntry.CharacterId ? _worldPos : caster.Position;
            var target = _vision.Npcs.TryGetValue(used.TargetNpcId, out var npc) ? npc.Position : from;
            _effects.Skill(Ctx, used.SkillId, from, target, (float)gameTime.TotalGameTime.TotalSeconds);
        }
        if (used.CharacterId != _onlineEntry.CharacterId) return;

        var skill = _skills.FirstOrDefault(value => value.SkillId == used.SkillId);
        var name = skill?.Name ?? $"스킬 {used.SkillId}";
        if ((SkillUseResult)used.Result != SkillUseResult.None)
        {
            ShowSkillMessage($"{name} 실패 - {FailureText((SkillUseResult)used.Result)}", gameTime);
            return;
        }

        _skillReadyAt[used.SkillId] = gameTime.TotalGameTime + TimeSpan.FromMilliseconds(used.CooldownMs);
        ShowSkillMessage(skill is null ? name : SuccessText(skill, used.Amount), gameTime);
    }
```
*`TestClient/Scenes/FieldScene.cs:753-775`*

- **767~771행** 실패 응답이면 메시지만 띄우고 끝낸다. 쿨다운 표시를 시작하지 않는다.
- **773행** 쿨다운 표시는 **서버가 승인한 시전에 대해서만, 응답을 받은 시각부터** `CooldownMs`로 시작한다. 주석이 못 박는다. "쿨다운의 원본은 언제나 서버다."
- 이 설계에는 대가가 있다. 서버의 쿨다운은 명령이 **처리된 순간**부터 시작되고, 클라이언트의 표시는 응답이 **도착한 순간**부터 시작된다. 응답이 오는 편도 시간만큼 클라이언트의 "준비됨"이 늦고, 다음 요청이 서버에 닿는 데 편도가 다시 걸린다. 그래서 서버가 거절할 일은 없지만, 연속 시전 간격은 `CooldownMs`에 왕복 시간(RTT)을 더한 값이 된다. RTT 100ms에서 2초 쿨다운인 `속사`는 약 2.1초마다 나간다. 상용 게임은 이를 클라이언트가 **먼저 쿨다운을 시작하고** 서버가 거절하면 되돌리는 방식(예측)으로 줄인다(20.5절).

버프 HUD는 `DrawBuffs`가 그린다.

```csharp
    private void DrawBuffs()
    {
        if (!_isOnline || !_vision.Players.TryGetValue(_onlineEntry.CharacterId, out var self)) return;

        for (var index = 0; index < self.Buffs.Length; index++)
        {
            var buff = self.Buffs[index];
            var box = new Rectangle(20, 150 + index * 34, 250, 30);
            Ui.FillRect(Ctx, box, new Color(30, 46, 40) * 0.85f);
            Ui.Border(Ctx, box, 2, new Color(120, 210, 160));
            string buffIcon = (SkillBuffKind)buff.BuffKind switch { SkillBuffKind.AttackPower => "attack", SkillBuffKind.MoveSpeed => "speed", _ => "defense" };
            Ctx.Assets.Draw(Ctx.SpriteBatch, "icon_buff_" + buffIcon, new Rectangle(box.X + 3, box.Y + 2, 26, 26));
            Ui.Text(Ctx, $"{BuffName((SkillBuffKind)buff.BuffKind)} +{buff.Value}%  {buff.RemainMs / 1000f:0.0}s",
                new Vector2(box.X + 34, box.Y + 4), new Color(200, 240, 215));
        }
    }
```
*`TestClient/Scenes/FieldScene.cs:380-395`*

392행이 남은 시간을 `buff.RemainMs / 1000f`로 그린다. 이 값은 시야 delta로 받은 **마지막 스냅샷의 값**이고 프레임마다 줄이지 않는다(`OnlineVision.cs:159`가 `Buffs = state.Buffs`로 통째로 교체할 뿐 감산 코드를 찾지 못했다). 서버가 버프 변화 때와 HP가 바뀔 때처럼 `SnapshotVersion`이 오르는 때에만 새 값을 보내므로, **버프가 걸린 직후 "10.0s"가 한동안 멈춰 보일 수 있다.** 실행으로 확인하지는 않았고 코드에서 도출한 것이다. 버프 아이콘이 사라지는 순간은 만료 delta가 도착하는 순간이다.

이동 속도 버프는 더 큰 문제를 만든다. 클라이언트의 이동 상수는 이것이다.

```csharp
    private const float MoveSpeed = 240f; // 픽셀/초
```
*`TestClient/Scenes/FieldScene.cs:79-79`*

서버는 `속도 × 0.05 × (1 + 버프%)`로 움직이는데 클라이언트는 240으로 **고정**이다. 마법사의 `신속`(+50%)을 쓰면 서버는 한 틱에 18.75픽셀, 클라이언트 예측은 12픽셀이다. 15.4.5절의 시뮬레이션이 보여 준 대로 delta마다 평균 13.5픽셀을 앞으로 당겨야 하는 보정이 일어나 "끊기며 달리는" 화면이 된다. 버프 8초 내내 계속된다. 이것은 스킬 시스템의 결함이라기보다 **서버 상태(버프)를 클라이언트가 모르는** 문제다. 해법은 15.3.10절이 제안한 대로 서버가 속도를 알려 주거나 이동 식을 공유하는 것이다. 이 장에서는 "버프 값 하나가 클라이언트 예측까지 번진다"는 연쇄를 기억해 둔다. 새 `SkillBuffKind`를 추가하는 작업에는 소비 지점 코드만이 아니라 **클라이언트가 그 값을 알아야 하는가**라는 질문도 포함된다.

### 20.3.13 기획자 워크플로: 검사하고, 반영하고, 다시 띄운다

스킬 값을 바꾸는 일의 전체 길은 이렇다. 상세는 [23장](ch23-data-pipeline.md)에 있고 여기서는 스킬에 관련된 부분만 본다.

```mermaid
flowchart LR
  E["기획자가<br/>skill.csv 수정"] --> V["DataPipeline<br/>--validate"]
  V -->|"형식·중복 키·값 범위 오류"| E
  V -->|"통과"| I["--import<br/>Skill 표에 UPSERT"]
  I --> R["Field 재기동"]
  R --> C["SkillCatalog 재적재<br/>(Enabled=1만)"]
  V -.->|"보지 않는 것<br/>DB CHECK, 밸런스 의미"| X["게임 안에서만<br/>드러난다"]
```

실행은 두 단계다. 검사는 읽기만 한다.

```csharp
    var report = new ValidationReport();
    var data = GameDataSet.Load(dataDirectory, report);
    data.Validate(report);
    if (report.HasErrors) { report.Print(); return 1; }

    Console.WriteLine($"검증 통과: 아이템 {data.Items.Count}, NPC 종류 {data.NpcTypes.Count}, 스킬 {data.Skills.Count}, "
        + $"퀘스트 {data.Quests.Count}, NPC 배치 {data.NpcSpawns.Count}");
    if (!arguments.ContainsKey("import")) return 0;
```
*`tools/DataPipeline/Program.cs:26-33`*

`GameDataSet.Load`가 CSV를 읽어 형식을 확인하고 `Validate`가 표 사이의 참조와 값 범위를 확인한다. 오류가 하나라도 있으면 목록을 출력하고 종료 코드 1로 끝난다(29행). 반영은 `--import`가 붙을 때만 한다.

```csharp
        foreach (var skill in data.Skills)
            rows += await UpsertAsync(connection, transaction, "Skill", ["SkillId"],
                [("SkillId", skill.SkillId), ("Name", skill.Name), ("ClassCode", skill.ClassCode), ("Kind", skill.Kind),
                 ("Target", skill.Target), ("Power", skill.Power), ("RangePixels", skill.RangePixels),
                 ("CooldownMs", skill.CooldownMs), ("DurationMs", skill.DurationMs), ("BuffKind", skill.BuffKind),
                 ("BuffValue", skill.BuffValue), ("RequiredLevel", skill.RequiredLevel), ("Enabled", skill.Enabled)], token);
```
*`tools/DataPipeline/GameDataImporter.cs:75-80`*

`UpsertAsync`가 행마다 `UPDATE`를 먼저 하고, 갱신된 행이 없으면 `INSERT`를 한다(`GameDataImporter.cs:124~143`). 핵심 성질은 **CSV가 주인이라는 것**이다. DB에서 손으로 `Power`를 바꿔 놨어도 다음 반영에서 CSV 값으로 되돌아온다. `tests/ImplementationChecks/Program.cs:138~139`가 일부러 `Power = 999`로 바꿔 놓고 재반영 뒤 되돌아오는지를 검사한다. 이 점에서 `docs/skill-system.md`는 낡았다. 문서는 "이미 존재하는 `SkillId`는 건드리지 않고 없는 행만 INSERT한다 (`SeedSkillsAsync`)"라고 쓰지만, 그 함수는 저장소에 없고 검사 코드의 주석이 "예전에는 반대였다"고 밝힌다(20.6절).

스킬 행에 대해 `Validate`가 하는 검사는 두 층이다. 먼저 키 중복이다.

```csharp
        Unique("item.csv", Items.Select(row => (long)row.Code), report);
        Unique("npc_type.csv", NpcTypes.Select(row => (long)row.NpcTypeId), report);
        Unique("skill.csv", Skills.Select(row => (long)row.SkillId), report);
        Unique("quest.csv", Quests.Select(row => (long)row.QuestId), report);
```
*`tools/DataPipeline/GameDataSet.cs:132-135`*

134행의 `Unique("skill.csv", ...)`는 **`SkillId` 중복**을 본다. 이 장을 처음 쓸 때는 이것이 스킬 표 검증의 전부였다. 퀘스트·NPC 종류·드롭에는 있는 값 범위 검사가 스킬에는 없었고, 20.4.7절에서 그 구멍을 직접 실행으로 확인했다. 저장소는 이 구멍을 메웠다. 스킬 행마다 값 범위를 보는 반복문이 `Validate`에 들어왔다.

```csharp
        foreach (var skill in Skills)
        {
            var where = $"SkillId {skill.SkillId}";
            if (skill.Kind is < 0 or > 2 || skill.Target is < 0 or > 1 || skill.BuffKind is < 0 or > 3 || skill.Enabled is < 0 or > 1)
                report.Error("skill.csv", 0, $"{where}: Kind·Target·BuffKind·Enabled 가 정의된 값이 아니다.");
            if (skill.Power < 0 || skill.RangePixels < 0 || skill.CooldownMs < 0 || skill.DurationMs < 0 || skill.RequiredLevel < 1)
                report.Error("skill.csv", 0, $"{where}: 위력·사거리·쿨다운·지속·필요 레벨이 잘못되었다.");
            if (skill.Kind == 0 && (skill.Target != 0 || skill.RangePixels <= 0))
                report.Error("skill.csv", 0, $"{where}: 피해 스킬은 대상이 적이고 사거리가 있어야 한다.");
            if (skill.Kind == 2 && (skill.BuffKind == 0 || skill.DurationMs <= 0))
                report.Error("skill.csv", 0, $"{where}: 버프 스킬은 BuffKind 와 지속 시간이 있어야 한다.");
            if (skill.BuffKind is >= 1 and <= 3 && (skill.BuffValue < 0 || skill.BuffValue > SkillBuffLimits.MaxPercent(skill.BuffKind)))
                report.Error("skill.csv", 0, $"{where}: 버프 값이 0~{SkillBuffLimits.MaxPercent(skill.BuffKind)}% 를 벗어났다: {skill.BuffValue}");
        }
```
*`tools/DataPipeline/GameDataSet.cs:156-169`*

- **159~160행** `Kind`는 0~2, `Target`은 0~1, `BuffKind`는 0~3, `Enabled`는 0~1이어야 한다. 정의되지 않은 열거형 값이 DB에 들어가는 것을 막는다.
- **161~162행** 위력·사거리·쿨다운·지속 시간은 음수가 될 수 없고 필요 레벨은 1 이상이다. 음수 쿨다운이 쿨다운을 없애던 구멍(20.4.1절)을 표 단계에서 막는다.
- **163~164행** 피해 스킬(`Kind == 0`)은 대상이 적(`Target == 0`)이고 사거리가 양수여야 한다. 사거리 0짜리 `Damage` + `Self` 행이 388픽셀 밖의 NPC를 때리던 구멍(20.4.2절)의 표 쪽 방어다.
- **165~166행** 버프 스킬(`Kind == 2`)은 `BuffKind`가 0이 아니고 지속 시간이 양수여야 한다.
- **167~168행** `BuffKind`가 1~3이면 `BuffValue`가 0부터 `SkillBuffLimits.MaxPercent(BuffKind)`까지여야 한다. 20.4.6절의 상한과 같은 값을 쓴다.

오류의 위치가 `skill.csv:0`으로 찍히는 점은 아쉽다. 스킬 행은 CSV 줄 번호를 들고 다니지 않아 메시지 앞에 `SkillId`를 붙여 위치를 가리킨다. 이 검사는 CSV 단계에서만 돈다. DB의 `Skill` 표 자체에는 여전히 `CHECK`가 없다.

---

## 20.4 실패했을 때 일어나는 일

이 절의 숫자 중 **[직접 실행]** 표시가 붙은 것은 집필 중 실제 `FieldRuntime`·`PlayerState`·`DataPipeline`을 실행해 얻은 값이다. **[코드에서 도출]** 표시는 코드를 읽고 추론한 것이며 실행하지 않았다. 실험 방법은 20.7절에 있다.

> **실험 조건**: 저장소의 `FieldRuntime`, `FieldWorld`, `PlayerState`를 프로젝트 참조로 그대로 쓰고, 시계만 `FakeTimeProvider`로 바꿨다. DBWorker는 단위 테스트의 `FakeDbWorkerHandler`다. 스킬 정의는 `data/master/skill.csv`를 그대로 읽었고 NPC는 최대 HP 500의 "샌드백"을 직접 배치했다. 전사(레벨 1, 공격력 10)가 NPC에서 100~111픽셀 떨어진 곳에 선다. 요청은 실제 `UseSkillRequest` 패킷을 `QueueClientPacketAsync`에 넣어 보냈고, 응답은 `TakeOutboundAsync`로 꺼내 `SkillUsed`를 역직렬화해 읽었다. 가짜 시계 덕에 3초 쿨다운도 실제로 기다리지 않고 경계 시각을 정확히 맞출 수 있다.

### 20.4.1 쿨다운을 우회하려는 시도

**연타.** 같은 스킬을 같은 순간 두 번 보내면 어떻게 되는가. 두 요청은 같은 틱의 명령 단계에서 **한 개씩 차례로** 실행된다. 첫 번째가 쿨다운을 시작하므로 두 번째는 4단계에서 걸린다.

| 순서 | 요청 | 결과 [직접 실행] |
| --- | --- | --- |
| 1 | `강타`(1001), 사거리 끝(110px) | `None`, `Amount=34`, `CooldownMs=3000` |
| 2 | 같은 순간 한 번 더 | `Cooling`, `CooldownMs=0` |
| 3 | 2,999ms 뒤 | `Cooling` |
| 4 | 3,000ms 뒤(총) | `None`, `Amount=34` |

`34`는 `(공격력 10 + 위력 25) - NPC 방어 1`이다. 마지막 줄 직후 NPC의 HP는 `500 - 34 × 2 = 432`였다. 경계가 `>=`라는 것(2,999에는 막히고 3,000에는 풀린다)과, 거절된 요청이 NPC에 아무 영향도 주지 않았다는 것이 함께 확인된다.

경쟁 조건은 없다. 20.2.4절에서 말한 대로 쿨다운 검사와 시작이 **한 명령 안에서 `await` 없이** 이어지고 그 명령들은 한 스레드에서 차례로 돈다. "검사는 통과했는데 시작하기 전에 같은 요청이 끼어든다"가 구조적으로 불가능하다. 이것이 월드 상태를 한 스레드가 소유하는 설계의 가장 현실적인 보상이다(13장, 26장).

**시각 위조.** 클라이언트가 쿨다운을 속이려면 서버가 읽는 시각을 속여야 한다. 그런데 `UseSkillRequest`에 시각 필드가 없고(20.3.2절), 서버는 명령이 **실행되는 순간의 자기 시계**를 쓴다. 속일 입력이 없다. 지연을 일부러 만들어(패킷을 모아 한꺼번에 보내) 이득을 볼 수 있는지도 보았지만, 서버는 큐에서 꺼낸 순서대로 **각각의 처리 시각**으로 판정하므로 모은 요청은 쿨다운 간격을 얻지 못한다. 모은 만큼 `Cooling`만 늘 뿐이다.

**속도 제한과의 관계.** 초당 20건(행동 버킷)을 넘기면 Gateway가 먼저 버린다. 200회 넘게 넘치면 연결을 끊는다(`RateLimitViolationsBeforeClose`, 60초 창). 쿨다운이 가장 짧은 `속사`(2초)로도 정상 사용은 초당 0.5건이므로 이 한도에 가까운 요청은 모두 비정상이다.

**빠져나갈 구멍: 쿨다운이 사라지는 곳 [코드에서 도출].** 쿨다운은 `PlayerState` 안에만 있다(20.3.10절). 포털을 지나 맵을 옮기면 객체가 새로 만들어지므로 **모든 쿨다운이 끝난 상태**가 된다. 20초 쿨다운인 `응급 처치`, 15초인 `전투 함성`을 쓴 직후 포털을 왕복하면 다시 쓸 수 있다는 뜻이다. 문서가 밝힌 설계 이유("로그아웃으로 아끼기를 막는다", "재접속마다 시각 동기화 비용")는 이 경로를 설명하지 못한다. 전이 한 번이 몇 초 걸리는지, 실제로 이득이 되는 수준인지는 **실행해 보지 않았다.** 해법으로는 쿨다운의 종료 시각(서버 벽시계)을 `PlayerSave`에 함께 저장하는 방법과, 전이할 때 쿨다운을 새 Field에 넘기는 방법이 있다. 둘 다 이 저장소에는 없고, 문서가 이를 일부러 단순화로 적어 둔 것은 로그아웃 경로뿐이다.

**응답이 사라지면.** 서버는 쿨다운을 시작하고 효과를 적용했는데 `SkillUsed`가 클라이언트에 닿지 못하면(Field의 공개 패킷 큐가 가득 차 `QueuePublic`이 패킷을 버리는 경우, `FieldRuntime.cs:1481`) 클라이언트는 성공을 모르고 쿨다운 표시도 시작하지 않는다. 플레이어가 다시 누르면 서버는 `Cooling`을 돌려준다. 효과는 한 번 적용됐으니 규칙 위반은 없지만 화면은 어색하다. 이것은 TCP 위에서도 일어날 수 있는 **애플리케이션 수준의 손실**이다(26장).

### 20.4.2 사거리를 위조하려는 시도

클라이언트가 서버에 줄 수 있는 것은 `TargetNpcId` 하나다. 위치는 서버가 이미 알고 있다(`player.X`, `player.Y`는 서버가 이동 입력으로 계산한 값). 그래서 "사거리 안에 있다"고 주장할 방법이 없다. 멀리 있는 NPC의 번호를 보내면 5단계가 거리를 직접 잰다.

| 요청 | 거리 | 결과 [직접 실행] |
| --- | --- | --- |
| `강타`(사거리 110) → NPC A | 정확히 110px | `None` |
| `강타` → NPC B | 111px | `OutOfRange`, **쿨다운은 시작되지 않음** |
| `강타` → 없는 NPC 번호 999 | — | `NoTarget` |

111픽셀에서 막힌 직후 `SkillReady`는 `True`였다. 사다리를 못 오른 시전은 쿨다운을 쓰지 않는다는 20.3.8절의 설명이 실행으로 확인된다.

**다른 맵의 NPC.** 5단계가 `npc.MapId != player.MapId`를 확인한다. 같은 번호의 NPC가 다른 맵에 있어도 쓸 수 없다. NPC 번호 체계는 17장을 본다.

**데이터 한 줄이 이 방어를 우회한다.** 5단계는 `if ((SkillTarget)skill.Target == SkillTarget.Enemy)`일 때만 돈다. 그런데 처리기(`ApplySkill`)의 피해 가지는 `Target`을 다시 보지 않는다.

```csharp
            case SkillKind.Damage:
                if (!_world.TryGetNpc(request.TargetNpcId, out var npc) || !npc.Alive) { result = SkillUseResult.Failed; break; }
                // 스킬 위력은 기본 공격력에 더해진다. 방어를 빼는 공식은 기본 공격과 같은 것을 쓴다.
                var hpBefore = npc.Hp;
                kill = Strike(player, npc, accepted.Power, now);
                amount = hpBefore - npc.Hp;
                break;
```
*`FieldServer/World/FieldRuntime.cs:889-895`*

890행의 `TryGetNpc(request.TargetNpcId, ...)`는 **맵도 거리도 보지 않는다.** 사다리가 이미 확인했다는 전제가 있기 때문이다. 그런데 `Kind = Damage`이면서 `Target = Self`인 행이 표에 있으면 사다리의 5단계가 통째로 건너뛰어지고 이 줄이 유일한 확인이 된다. 실제로 그런 행(`Kind=0`, `Target=1`, `Range=0`)을 하나 추가해 NPC에서 **388픽셀** 떨어진 곳에서 쏘았다.

| 요청 | 결과 [직접 실행] |
| --- | --- |
| 오타 스킬(`Damage` + `Self`, 사거리 0) → 388px 밖의 NPC | `None`, `Amount=34`, NPC HP 500 → 466 |

사거리 0짜리 스킬이 388픽셀 밖의 몬스터를 때렸다. 클라이언트의 정상 UI는 `Target`이 `Self`면 `TargetNpcId = 0`을 보내지만(`FieldScene.cs:716`) 고쳐진 클라이언트는 아무 번호나 실을 수 있다. 같은 문제로 다른 맵의 NPC를 때릴 수도 있다(맵 확인이 `TryGetNpc`에 없다). **이것은 코드의 허점이면서 데이터 검증의 허점**이다. `Kind`와 `Target`의 조합이 모순인 행을 `DataPipeline`이 막지 않는다(20.4.7절). 코드 쪽 방어는 `case SkillKind.Damage:`에서 `Target`을 확인하거나, 사다리 5단계의 조건을 `Target`이 아니라 `Kind`로 거는 것이다.

**피해 가지의 `Failed`도 도달할 수 있다.** 890행의 `!npc.Alive` / 없는 NPC 분기(`result = Failed`)는 정상 데이터에서는 닿지 않는다. 사다리 5단계가 같은 조건을 이미 확인했기 때문이다. 그러나 위의 모순 행에서는 닿는다. 그때 **쿨다운은 이미 시작된 뒤**이고, 시전자는 `Failed`를 받는다 [코드에서 도출]. 없는 번호를 보내 쿨다운만 소모하는 것은 본인에게만 손해라 공격이 되지는 않는다.

**반격은 사거리를 보지 않는다.** `Strike`가 살아 있는 NPC에 `Retaliate`를 부르는데 반격에는 거리 검사가 없다. 340픽셀에서 `속사`를 쏴도 NPC는 맞은 즉시 반격 피해를 준다(17장의 약점이다). 사거리 340의 궁수에게 사거리 이점이 사실상 없다는 뜻이다.

### 20.4.3 배우지 않은 스킬, 남의 직업 스킬

| 요청 | 결과 [직접 실행] |
| --- | --- |
| 마법사 스킬 `화염구`(2001)를 전사가 요청 | `NotLearned` |
| 존재하지 않는 번호 5555 | `UnknownSkill` |

두 경우 모두 쿨다운이나 효과가 없다. 클라이언트는 자기 목록(`SkillListResponse`)에 있는 스킬만 버튼으로 보여 주지만 서버는 그 목록을 **기억하지 않는다.** 요청마다 `Allows`와 `HasLearned`를 다시 본다. 클라이언트가 보여 주는 것과 서버가 허락하는 것은 **독립적으로 같은 원본에서 계산된다.** 이 구조 덕에 목록을 위조해도 소용이 없다.

### 20.4.4 만료 경계: 끝난 버프가 한 틱 더 산다

`전투 함성`(공격력 +40%, 10초)을 쓰고 시간을 흘려 보았다.

| 시각 | 상태 | `BuffValue(AttackPower)` | `Attack` [직접 실행] |
| --- | --- | --- | --- |
| 사용 직후 | 버프 시작 | 40 | 14 |
| +9,999ms | 아직 1ms 남음 | 40 | 14 |
| +10,000ms, **틱 실행 전** | 만료 시각 도달 | **40** | **14** |
| +10,000ms, 틱 실행 후 | `ExpireBuffs`가 지움 | 0 | 10 |

세 번째 줄이 이 절의 요점이다. 10초가 정확히 지났는데도 `Attack`은 14다. `BuffValue`가 **만료 시각을 보지 않고 사전에 있는지만 보기** 때문이다. 사전에서 지우는 일은 `FieldWorld.Tick`의 `ExpireBuffs`뿐이다.

한 틱의 순서가 12장에서 정해졌다. **명령 처리 → `FieldWorld.Tick`(만료·이동) → 시야 발행**이다(`FieldRuntime.cs:1325~1326`). 어떤 틱이 만료 시각 `T` 직후에 시작되면, 그 틱의 **명령 단계**는 아직 만료되지 않은 것처럼 버프를 본다. 같은 틱의 `Tick` 단계에서야 지워진다.

![만료 시각 직후 틱에서 공격력 버프는 한 번 더 보이고 이동 속도 버프는 이미 꺼져 있다](../images/ch20-expiry-boundary.svg)

- 공격력 버프는 **명령 처리 시점에** 읽히므로 만료 시각 이후에도 그 틱의 명령까지는 유효하다.
- 이동 속도 버프는 같은 틱의 `Tick` 안에서 `ExpireBuffs` **다음에** 읽히므로 만료 시각을 지난 틱에서는 이미 꺼져 있다.
- 같은 버프가 소비 지점에 따라 한 틱씩 다르게 끝난다.

최대 얼마나 살아남는가. 틱이 정상이면 최대 **50ms**(만료 시각이 틱 시작 직후였던 경우의 지연)다. 틱이 밀리면 그만큼 더 길다. 12.4절에서 보듯 이 서버는 밀린 틱을 몰아서 따라잡지 않으므로, 한 틱이 200ms 늦게 시작되면 그 사이의 공격 명령이 모두 버프를 받는다. 게임 규칙상 이 정도 오차는 보통 문제가 되지 않지만 **"10.00초 지나면 끝난다"고 말할 수는 없다.** 정확히 하려면 `BuffValue`가 `now`를 받아 만료를 직접 확인하게 하면 되고, 코드는 한 줄이다.

경계의 반대편(1ms 전)도 고정되어 있다. `PlayerSkillTests.ExpireBuffs_버프는_DurationMs_직전까지_남고_그_순간_사라진다`가 9,999ms에는 `RemainMs == 1`로 남고 10,000ms에는 사라지는 것을 검사한다. 위 표의 세 번째 줄(틱 실행 전의 상태)을 고정하는 테스트는 없다. 현재 동작을 문서화하는 것과 보증하는 것은 다르다.

### 20.4.5 버프가 겹치면: 약한 것이 강한 것을 지운다

버프 슬롯은 종류마다 한 칸이다(20.3.11절). `ApplyBuff`는 무조건 덮어쓴다. 마법사에게는 이동 속도 버프가 **두 개** 있다. 마법사 전용 `신속`(+50%, 8초)과 모든 직업 공용 `질주`(+35%, 6초)다. 서로 다른 스킬이지만 같은 `MoveSpeed` 슬롯을 쓴다.

![신속을 건 1초 뒤 질주를 걸면 이동 속도 버프가 +50%에서 +35%로 떨어진다](../images/ch20-buff-overwrite.svg)

| 시각 | 사건 | 이동 속도 버프 [직접 실행] |
| --- | --- | --- |
| 0초 | `신속` 시전 | +50% |
| 1초 | `질주` 시전 | **+35%** |
| (그림) 7초 | `질주`의 6초가 지남 | 0 |

`신속`은 8초 지속이어야 하는데 1초에 `질주`로 덮어써져 **+50%를 잃고 지속 시간도 7초로 줄었다.** 플레이어는 두 번째 스킬이 첫 번째를 **약화**시키는 것을 경험한다. 반대로 두 번째가 더 강하면(약한 것을 먼저 건 경우) 길이와 값이 모두 갱신되므로 이득이 된다. 같은 스킬을 다시 거는 경우는 쿨다운(예: `신속` 14초)이 지속 시간(8초)보다 길어서 겹치지 않는다. 그 상태는 **쿨다운이 지속 시간보다 길다**는 데이터 가정에 기댄다. `CooldownMs < DurationMs`인 행을 넣으면 같은 스킬을 계속 갱신하며 영구 버프를 만들 수 있고 `DataPipeline`은 이를 막지 않는다.

현재 데이터에서 각 버프가 켜져 있을 수 있는 비율은 `지속 / 쿨다운`이다. `전투 함성` 67%, `방어 태세` 67%, `신속` 57%, `집중` 75%, `질주` 33%. 상용 설계에서는 이 숫자가 곧 밸런스의 한 축이다.

해법은 규칙의 문제다. (a) 더 센 쪽을 남긴다, (b) 서로 다른 스킬 출처끼리는 쌓고 같은 스킬만 갱신한다, (c) 우선순위 숫자를 둔다. 이 저장소는 단순함을 택했고, 규칙이 코드에 `ApplyBuff` 한 줄로 박혀 있어 바꾸기도 쉽다(20.5절).

### 20.4.6 값 한 줄이 서버의 가정을 깨는 방법

이 절을 처음 쓸 때 버프 값에는 상한도 하한도 없었다. 집필 중 직접 돌려 본 결과는 다음과 같다. **이 표는 고치기 전의 동작이다.** 저장소가 바뀐 뒤의 동작은 표 아래에 적는다.

| 데이터 | 고치기 전에 일어난 일 | 근거 |
| --- | --- | --- |
| 이동 속도 `BuffValue = 500` | 전사 한 틱 이동이 **72px**(= 12 × 6). 타일 한 칸(64px)을 넘는다 | [직접 실행] |
| 이동 속도 임계값 | 전사 +433%, 마법사 +412%, 궁수 +392% 이상이면 한 걸음이 64px 이상 | [직접 실행, 계산] |
| 방어 `BuffValue = 500` | 40 피해가 **1**로 줄어든다(HP 140 → 139). 사실상 무적 | [직접 실행] |
| 방어 `BuffValue = -100` | 40 피해가 **80**이 된다(HP 140 → 60). 받는 피해가 두 배 | [직접 실행] |
| 공격력 `BuffValue` 음수 | `Attack`이 줄어든다. 하한이 0이 아니다 | [코드에서 도출] |

첫째 줄이 12장이 20장에 남긴 질문이었다. **"이동 속도 버프 상한이 도착점 충돌 검사의 가정을 지켜 주는가?"** 처음 답은 "아니다"였다. 현재 데이터의 최대값(+50%, 걸음 18~19.5px)은 안전했지만 그 안전은 `skill.csv`를 고치는 사람이 우연히 지켜 주는 것이었고, `FieldWorld.Tick`은 버프를 그대로 곱한다(`FieldWorld.cs:105`). 걸음이 64px 이상이 되면 폭이 한 칸인 벽을 통과할 수 있다(14.4.9절).

**저장소는 이 구멍을 두 겹으로 막았다.** 상한의 값은 한 곳에 있다.

```csharp
public static class SkillBuffLimits
{
    public const int MoveSpeedPercent = 100;
    public const int DefensePercent = 100; // 100%여도 CombatFormula.Reduce 가 최소 1은 남긴다
    public const int AttackPowerPercent = 300;

    /// <summary>buffKind 는 SkillBuffKind 의 숫자 값이다(1 공격력, 2 이동 속도, 3 방어).</summary>
    public static int MaxPercent(int buffKind) => buffKind switch
    {
        2 => MoveSpeedPercent,
        3 => DefensePercent,
        1 => AttackPowerPercent,
        _ => 0,
    };
}
```
*`SharedWorld/SkillBuffLimits.cs:8-22`*

첫째 겹은 오프라인 검사다. `GameDataSet.Validate`가 `BuffValue`가 0부터 `MaxPercent(BuffKind)` 사이가 아니면 오류로 거절한다(20.3.13절, 20.4.7절, 23장). 둘째 겹은 런타임이다. `PlayerState.ApplyBuff`가 같은 상한으로 `Math.Clamp(skill.BuffValue, 0, SkillBuffLimits.MaxPercent(skill.BuffKind))`를 한 번 더 건다(20.3.11절). 표 검사를 거치지 않고 DB에 직접 들어온 행이 있어도 이동 속도 버프는 100%를 넘지 못한다. 그래서 가장 빠른 궁수(260px/s)가 최대 버프를 받아도 한 틱은 260 x 2 x 0.05 = **26px**이고, 64px 벽에는 2배 이상 여유가 있다. 방어 버프의 음수(받는 피해가 늘어나는 쪽)와 공격력 버프의 음수도 `Clamp`의 하한 0이 막는다. 위 표의 세 번째~다섯 번째 줄은 지금 같은 입력을 넣어도 일어나지 않는다. 방어 500은 100으로, -100은 0으로, 공격력 음수는 0으로 묶인다. 이 문장은 코드에서 도출한 것이며 고친 뒤 `BuffValue = 500`을 `FieldRuntime`으로 다시 돌려 보지는 않았다.

남은 한계도 적어 둔다. 이 상한은 **버프 값**만 묶는다. 직업 기본 이동 속도(`class_stat.csv`의 `MoveSpeed`)에는 범위 검사가 없어서, 속도 표에 2,000을 쓰는 실수는 여전히 통과한다. 그리고 `FieldWorld.Tick`은 걸음을 조각내지 않고 도착점만 본다. 터널링 방어는 "버프를 100%로 묶는다"까지다(14.4.9절).

### 20.4.7 표 한 줄 실수가 통과하던 것

처음 `DataPipeline --validate`가 스킬에 대해 하는 검사는 `SkillId` 중복뿐이었다. 정상 CSV에 의도적으로 세 줄을 덧붙인 복사본을 만들어 검사에 돌렸다.

| 덧붙인 행 | 문제 |
| --- | --- |
| `9901, 오타, 255, Kind=0, Target=1, Power=25, Range=0, CooldownMs=-5, ...` | 음수 쿨다운, `Damage` + `Self` 모순 |
| `9902, 광속, 255, Kind=2, Target=1, ..., DurationMs=60000, BuffKind=2, BuffValue=500` | 이동 속도 +500%, 지속 60초 |
| `9903, 없는종류, 255, Kind=9, Target=7, ..., BuffKind=8, BuffValue=-100, RequiredLevel=0` | 정의되지 않은 `Kind`·`Target`·`BuffKind`, 음수 값 |

고치기 전의 결과 [직접 실행]는 이랬다.

```text
검증 통과: 아이템 194, NPC 종류 7, 스킬 13, 퀘스트 7, NPC 배치 32
```

종료 코드 0이었고 원본 CSV는 `스킬 10`이었다. **세 줄 모두 통과했다.** 그 뒤 저장소가 스킬 표 검증을 늘렸다. 같은 복사본을 현재의 `DataPipeline`으로 다시 돌렸다 [직접 실행]. 종료 코드는 1이고 오류 5개가 나온다.

| 행 | 거절 사유(현재 검증기) |
| --- | --- |
| 9901 | 쿨다운이 음수다(위력·사거리·쿨다운·지속·필요 레벨 규칙). 피해 스킬은 대상이 적이고 사거리가 있어야 한다는 규칙에도 걸린다 |
| 9902 | 버프 값이 0~100%를 벗어났다: 500 |
| 9903 | `Kind`·`Target`·`BuffKind`·`Enabled`가 정의된 값이 아니다. `RequiredLevel`이 1 미만이라 값 범위 규칙에도 걸린다 |

(원본 `data`는 지금도 `스킬 10`으로 통과한다. 출력의 한글은 이 환경의 콘솔 코드 페이지 탓에 깨져 보였고, 항목은 오류 개수와 종료 코드, 그리고 소스의 메시지로 확인했다.)

그렇다면 이런 행이 DB에 직접 들어가 Field가 읽으면 어떻게 되는가. 고치기 전에 `FieldRuntime`으로 돌려 본 결과다. `Validate`를 거치지 않은 데이터가 들어오는 경우의 **런타임 동작**이라 `Kind` 분기 쪽은 지금도 같다.

| 스킬 | 결과 [직접 실행] |
| --- | --- |
| `CooldownMs = -5` 피해 스킬 | 같은 순간 **세 번 연속 `None`**. 쿨다운이 사실상 없다. (`TimeSpan`이 음수여도 `경과 >= 길이`가 늘 참이다) |
| `Kind = 9`, `Target = 7`, `BuffKind = 8`, `BuffValue = 77` | `Result = None`, `Amount = 77`. **버프로 취급**되어 슬롯 8번에 저장됐다 |
| 위 스킬의 시야 전달 | 시야로 나가는 버프 1개, 종류 8. 소비하는 코드는 없지만 클라이언트로는 나간다 |

(런타임 실험에서는 `BuffValue = 77`, `DurationMs = 5000`을 썼다.) 두 번째 줄이 20.3.9절의 `default` 가지가 하는 일이다. 정의되지 않은 `Kind`는 **오류가 아니라 버프**로 처리된다. 저장되고, 만료되고, 시야 안 모든 클라이언트에 전달된다. 클라이언트의 `DrawBuffs`는 알 수 없는 종류를 `_ => "defense"`로 그려 **방어 아이콘**을 띄운다(`FieldScene.cs:390`). 효과는 없고 표시만 틀린 버프가 생긴다. 지금은 CSV 검증이 `Kind`를 0~2로 막으므로 정상 반영 경로에서는 이런 행이 DB까지 오지 못한다. `default` 가지 자체는 그대로다.

이 실험은 이 장 전체의 교훈을 압축한다. **데이터 드리븐의 이점은 검증 도구와 같이 갈 때만 안전하다.** 표에 뭐든 쓸 수 있게 두면 "프로그래머 없이 기획자가 바꿀 수 있다"는 이점이 "프로그래머 없이 서버가 이상해질 수 있다"는 부채가 된다. 검증을 더하는 곳은 세 층이다. (1) CSV 검증(`DataPipeline`)에 범위·열거형·조합 규칙(Damage이면 `Target = Enemy`, 버프이면 `DurationMs > 0`이고 `BuffKind != 0`, `CooldownMs >= 0`, 버프 값 상한)을 넣는다. **이 층은 이제 구현되어 있다.** (2) DB에 `CHECK` 제약을 넣는다(20.3.1절에서 `Enabled`에만 있다). 아직 하지 않았다. (3) Field가 카탈로그를 올릴 때 한 번 더 검사해 이상한 행을 건너뛰고 경고한다. 아직 하지 않았다. `ApplyBuff`의 `Clamp`가 버프 값에 한해서만 이 층을 대신한다. 23장에서 파이프라인의 철학을 다룬다.

### 20.4.8 서버와 저장소가 흔들릴 때

- **스킬 카탈로그 적재가 세 번 실패한다.** 이 Field에서는 모든 `UseSkillRequest`가 `UnknownSkill`, 목록 요청이 `DatabaseFailure`다. 이동과 기본 공격은 그대로 된다. 알림은 경고 로그 한 줄이고 재시도가 없다. 운영자가 로그를 보지 않으면 "이 Field만 스킬이 안 된다"가 오래 간다(20.6절). 클라이언트는 목록이 빌 동안 3초마다 다시 묻는다.
- **Field가 죽는다.** 쿨다운과 버프가 사라지고 습득한 스킬(`CharacterSkill`)만 DB에 남는다. 이어받는 Field에서 캐릭터는 쿨다운이 없는 상태로 시작한다. 문서가 정한 정책이다.
- **스킬로 NPC를 처치한 직후 DBWorker가 죽는다.** 처치 보상은 `GrantKillRewardAsync`가 이어받고 DBWorker의 멱등 트랜잭션이다. 습득 스킬이 이 트랜잭션에 포함된다(20.3.5절). 응답이 사라진 뒤 재시도가 와도 영수증이 같은 결과를 돌려준다(19장, 28장). 다만 17장이 짚은 대로 `RewardAsync`가 실패한 뒤 재시도 정책이 없는 약점은 스킬로 처치한 경우에도 같다.
- **버프가 걸린 채 강제 종료된다.** 버프는 저장되지 않으므로 복구할 것이 없다.

### 20.4.9 목록과 사다리가 다른 기준을 쓴다

`QueueSkillList`는 `SkillCatalog.Learned(...)`, 즉 **습득만** 본다. `AcceptSkill`은 `Allows(직업, 레벨) && HasLearned`, 즉 **습득과 직업·레벨을 함께** 본다(`FieldRuntime.cs:917`, `939`). 평소에는 같은 결과다. 습득할 때 이미 `Allows`를 통과했기 때문이다. 그러나 운영 중 기획이 **이미 배운 스킬의 `RequiredLevel`을 올리면** 두 곳이 갈린다. 클라이언트에는 스킬 바가 그대로 보이는데 눌러 보면 `NotLearned`(클라이언트 문구: "사용할 수 없는 스킬")가 나온다 [코드에서 도출]. 어느 쪽이 맞는지는 기획의 몫이지만 *한 질문에 두 기준이 있다*는 사실은 코드가 숨기고 있다. 같은 이유로 20.3.4절에서 본 `For`는 운영 코드에서 쓰이지 않으므로 직업·레벨 조건의 *기준 위치*가 흐려진다. 해법은 사용 가능 여부를 `PlayerState` 안의 한 메서드(`CanUse(skill)`)로 모으고 목록과 사다리가 둘 다 그것을 쓰게 하는 것이다.

---

## 20.5 상용 스킬 시스템과의 거리

이 저장소의 스킬은 "검증하고, 한 가지 효과를 즉시 내고, 쿨다운을 센다"가 전부다. 이 구조가 틀린 것은 아니다. **상용 MMORPG가 대개 가진 층이 빠져 있을 뿐**이고, 어떤 층이 빠졌는지 아는 것이 이 장의 마지막 학습 목표다.

```mermaid
flowchart LR
  subgraph repo["이 저장소"]
    R1["요청"] --> R2["검증 사다리"] --> R3["switch Kind"] --> R4["효과 한 개를 즉시 적용"]
  end
  subgraph prod["상용에서 흔한 구조"]
    P1["요청"] --> P2["시전 검증"] --> P3["캐스팅 바<br/>이동·피격 시 취소"] --> P4["효과 목록 실행"]
    P4 --> P5["투사체·범위 판정"]
    P4 --> P6["버프·상태 이상<br/>스택 규칙·우선순위"]
    P4 --> P7["채널링<br/>주기 효과"]
  end
```

| 주제 | 이 저장소 | 상용에서 흔한 모습 | 필요한 변화 |
| --- | --- | --- | --- |
| **시전 시간(캐스팅)** | 없다. 요청 즉시 효과 | 시전 시작 → 일정 시간 뒤 완료. 이동·피격·기절로 **취소**된다 | `PlayerState`에 "시전 중" 상태가 필요하고, `AcceptSkill`이 *시작*과 *완료* 두 단계로 갈린다. 쿨다운은 시작 시점인지 완료 시점인지 정해야 한다 |
| **채널링** | 없다 | 일정 시간 동안 주기적으로 효과(예: 초당 피해) | 월드 틱이 *진행 중인 효과 목록*을 돌아야 한다. 50ms 틱에 얹기 좋은 구조이지만 틱 지연에 대한 정책(밀린 효과를 몰아서 줄 것인가)이 필요하다 |
| **효과 파이프라인** | 스킬 하나 = `Kind` 하나 = 효과 하나 | 스킬 하나가 효과 여러 개(피해 + 슬로우 + 넉백). 효과는 별도 표로 정의 | `Skill` 표 아래에 `SkillEffect` 표(스킬 ID, 순번, 효과 종류, 인자)를 두고 `switch`가 *스킬이 아니라 효과 단위*로 돈다 |
| **대상 지정** | 적(NPC 한 명) 또는 자신 | 범위, 부채꼴, 지점 지정, 파티원, 적 플레이어 | 대상 해석기(targeter)를 분리한다. 범위 대상은 15·16장의 격자(AOI)가 후보를 준다 |
| **버프 규칙** | 종류당 한 칸, 무조건 덮어쓰기 | 스택 수, 출처 추적, 우선순위, 디버프와 해제, 면역, 연속 제어 감쇠 | 버프 한 개를 *객체*(출처·스택·태그)로 바꾸고 `ApplyBuff`가 *정책*을 읽는다 |
| **능력치 반영** | 소비 지점 세 곳에 하드코딩 | 능력치마다 *수정자 목록*(더하기·곱하기 층)을 합산하는 한 곳 | `PlayerState`에 "능력치 합산기"를 두고 장비·버프·패시브가 모두 수정자로 들어간다 |
| **쿨다운** | 스킬별. 메모리 전용 | 공용 쿨다운, 그룹 쿨다운, 쿨다운 감소, 충전식. 접속을 건너 **유지**되기도 한다 | 쿨다운 종료 시각(서버 벽시계)을 저장하거나 전이 때 넘긴다 |
| **클라이언트 예측** | 없다. 응답을 받고서야 시작 | 눌렀을 때 곧바로 모션과 쿨다운을 시작하고 서버가 거절하면 되돌린다 | 시전 순번과 서버 확인, 거절 시 롤백 규칙 |
| **스킬 성장** | `SkillLevel` 열만 있고 항상 1 | 스킬 레벨, 스킬북, 룬, 특성 | `Skill` 표를 레벨별 행으로 나누거나 레벨 곡선 표를 추가한다 |
| **데이터 검증** | `SkillId` 중복, 열거형·값 범위·피해/버프 조합, 버프 상한(CSV 단계) | 열거형·범위·조합 규칙, 자동 밸런스 검사 | 20.4.7절의 세 층 |
| **관측** | 사용 로그(`skill_use`)만 | 거절 사유별 지표, 스킬별 사용률·피해 합계 | `SkillUseResult`별 카운터와 이상 신호 연결 |

선택해서 읽어야 하는 한 줄. **이 구조를 한 번에 상용 구조로 바꿔서는 안 된다.** 이 저장소의 목적은 학습이고, 캐스팅이 필요한 스킬이 하나도 없는데 캐스팅 상태기계를 넣는 것은 YAGNI에 어긋난다. 다만 *언제 구조를 바꿔야 하는지의 신호*를 알아 두면 좋다. (1) 같은 스킬에 효과가 둘 이상 필요해지면 효과 파이프라인. (2) 같은 능력치를 건드리는 출처가 셋을 넘으면 능력치 합산기. (3) 지연이 큰 환경에서 조작감 불만이 나오면 클라이언트 예측. (4) 쿨다운 우회가 실제 사례로 나오면 쿨다운 영속화.

---

## 20.6 이 저장소가 단순화한 것과 못 한 것

### 학습용으로 단순화했거나 하지 않은 것

| 영역 | 이 저장소 | 상용이라면 | 근거 |
| --- | --- | --- | --- |
| 효과 종류 | 피해·회복·버프 세 가지 | 효과 파이프라인(20.5절) | `FieldRuntime.cs:887` |
| 시전 시간·채널링·취소 | 없음 | 있음 | — |
| 쿨다운 | 스킬 ID별, 메모리 전용 | 공용·그룹·영속 | `PlayerState.cs:83` |
| 버프 규칙 | 종류당 한 칸, 덮어쓰기 | 스택·우선순위·출처 | `PlayerState.cs:243` |
| 능력치 합산 | 소비 지점 세 곳 하드코딩 | 수정자 합산기 | 20.3.11절 |
| 스킬 레벨 | 열만 있고 항상 1 | 성장 규칙 | `docs/skill-system.md` 알려진 한계 |
| 습득 경로 | 레벨업·퀘스트·생성 (스킬북 없음) | 스킬북·NPC 스승 | `docs/combat-system.md` 8절 |
| 데이터 반영 | Field 재기동 필요 | 핫 리로드 또는 점진 롤아웃 | `SkillCatalog.cs:5~8` |
| 대상 | NPC 한 명 또는 자신 | 플레이어, 범위, 지점 | `SkillDtos.cs:14~18` |
| PvP | 없음 | 있음(클라이언트 예측·지연 보상 필요) | 15장 |

### 코드에서 찾은 약점

우선순위가 높은 순이다. 번호는 20.7절 도전 과제에서 다시 쓴다.

1. **[고침] 스킬 표 검증이 `SkillId` 중복뿐이었다.** 이제 `Validate`가 열거형·음수·피해/버프 조합·버프 상한을 거른다. 집필 때 통과하던 세 줄을 현재 검증기에 돌리면 오류 5개로 거절된다(직접 실행, 20.4.7절). 남은 것은 DB `CHECK` 제약이 없고 Field가 카탈로그를 올릴 때 다시 보지 않는다는 점이다.
2. **[고침] 이동 속도 버프에 상한이 없었다.** 이제 표 검증과 `ApplyBuff`의 `Clamp`가 100%로 묶는다(20.4.6절). 12장이 20장에 넘긴 질문의 답은 "버프는 100%까지 지켜 준다"로 바뀌었다. 직업 기본 속도의 범위 검사와 서브스텝은 아직 없다.
3. **`Damage` + `Self` 행은 사거리와 맵 검사를 건너뛴다.** (표 검증이 이제 이런 행을 거절하지만 `ApplySkill`의 가정은 그대로다.) 사거리 0짜리 스킬이 388px 밖의 NPC를 맞혔다(직접 실행, 20.4.2절). `ApplySkill`의 피해 가지가 사다리의 검사 결과를 전제하기 때문이다.
4. **정의되지 않은 `Kind`가 조용히 버프가 된다.** (CSV 검증이 `Kind`를 0~2로 막지만 `default` 가지는 그대로다.) `default` 가지 때문에 저장·만료·시야 전달까지 된다(직접 실행, 20.4.7절).
5. **쿨다운과 버프가 맵 전이로 사라진다.** 포털 왕복이 쿨다운 초기화 수단이 될 수 있다(코드에서 도출, 실행 안 함, 20.4.1절).
6. **만료된 공격력 버프가 한 틱(+밀린 시간) 더 산다.** `BuffValue`가 만료 시각을 보지 않는다(직접 실행, 20.4.4절).
7. **다른 스킬의 같은 종류 버프가 약한 쪽으로 덮어쓴다.** 마법사의 `신속` → `질주`(직접 실행, 20.4.5절).
8. **스킬 거절이 `AnomalyWatch`에 기록되지 않는다.** 기본 공격은 기록한다(20.3.8절).
9. **카탈로그 적재 3회 실패 시 지표·readiness 없음.** 경고 로그뿐이고 재시도도 없다(20.3.4절).
10. **목록(`Learned`)과 사다리(`Allows && HasLearned`)의 기준이 다르다.** 습득 후 `RequiredLevel`을 올리면 보이는데 안 써진다(20.4.9절).
11. **데이터 변경이 기존 캐릭터에 닿지 않는다.** 전투 경로의 습득은 (이전, 새] 레벨 구간만 보고, 퀘스트 경로는 "현재 레벨 이하 전부"를 본다. 두 경로가 다르다(20.3.5절).
12. **버프 HUD의 남은 시간이 멈춰 보일 수 있다.** 클라이언트가 스냅샷 값을 줄여 가며 그리지 않는다(코드에서 도출, 20.3.12절).
13. **이동 속도 버프를 클라이언트가 모른다.** 버프가 켜진 동안 예측이 서버와 계속 어긋난다(15장).
14. **스킬 거절·`ApplySkill` 경로를 직접 검증하는 단위 테스트가 없다.** `PlayerSkillTests`는 `PlayerState`의 쿨다운·버프 규칙을 고정하고, `SkillCatalogTests`는 카탈로그 필터를 고정한다. 사다리(`AcceptSkill`)와 `Kind` 분기(`ApplySkill`)는 `BossPlaythrough` 종단 검사가 정상 경로만 스친다. 이 장의 직접 실행 결과가 그 빈틈을 한 번 메운 것이다.
15. **`SkillCatalog.For`는 운영 코드에서 호출되지 않는다.** `SkillCatalogTests`가 이 죽은 메서드를 시험한다. 지우면 어떤 실제 버그를 놓치는가? 없다. 테스트도 함께 지우는 것이 맞다.

### 코드와 문서가 서로 다른 곳

| 문서 | 문서의 서술 | 코드 |
| --- | --- | --- |
| `docs/skill-system.md` "버프·쿨다운 상태" | `_skillReadyAt`(`SkillId → 다시 쓸 수 있는 시각`), `ActiveBuff(SkillId, Value, ExpiresAt)` | `Cooldown(StartedAt, Duration)`과 `ActiveBuff(SkillId, Value, StartedAt, Duration)`다. 경과 시간으로 판정한다 (`PlayerState.cs:95~96`) |
| 같은 문서 "스킬 사용 흐름" 시퀀스 그림 | `Damage`일 때 `F->>N: DamageAsync`로 NPCServer에 HTTP 왕복 | 피해는 Field가 소유한 `FieldNpc`에 즉시 적용한다. 같은 문서 본문은 "과거에는 NPCServer로 왕복"이라고 쓰고 있어 그림만 낡았다 |
| 같은 문서 "소비 지점" | `AttackPower`는 "스킬 위력에 백분율 가산" | 버프는 `Attack` 속성에 곱해지고 `skill.Power`에는 곱해지지 않는다. 기본 공격에도 적용된다 (`PlayerState.cs:98`, `FieldRuntime.cs:932`) |
| 같은 문서 "로딩 흐름" | `LoadSkillsAsync`, `FieldRuntime.cs:234~252`, `352~356` | 메서드는 `LoadCatalogsAsync`(스킬·전투 수치·NPC 배치를 함께)이고 `FieldRuntime.cs:957`, 호출은 `1300`이다 |
| 같은 문서 줄 번호 전반 | `AcceptSkill 200~220`, `UseSkillAsync 163~186`, `QueueSkillUsed 222~231`, `FieldWorld.cs:23` | 각각 `912~933`, `872~909`, `942~951`, `FieldWorld.cs:101` (코드가 커지며 어긋났다) |
| 같은 문서 "Master DB Skill 표" | `tools/DatabaseSetup`의 `SeedSkillsAsync`가 이미 있는 `SkillId`는 건드리지 않는다 | 그 함수는 저장소에 없다. 지금은 `DataPipeline`이 **UPSERT로 덮어쓴다**(`GameDataImporter.cs:75~80`). 검사 코드 주석이 "예전에는 반대였다"고 밝힌다 (`tests/ImplementationChecks/Program.cs:136~137`) |
| `SkillDtos.cs` enum 주석 | `AttackPower // 스킬 피해량 증가` | 기본 공격에도 적용된다 |

---

## 20.7 직접 해 보기

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. 실습 1~3은 서버를 띄우지 않아도 되고, 4~5는 서버가 필요하다.

> **표시 약속**: **[직접 실행]**은 집필 중 실제로 실행해 확인한 것이다. **[기대값]**은 코드와 설정에서 도출한 값이며 집필 중 실행하지 않았다. 이 장 전체 서버(Login·Gateway·Field·DBWorker)를 띄워 `TestClient`로 스킬을 쓰는 실험은 하지 **않았다.** 대신 `FieldRuntime`을 프로세스 안에서 직접 구동했다.

### 실습 1. 쿨다운·버프 규칙을 고정한 단위 테스트 실행 [직접 실행]

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~PlayerSkillTests|FullyQualifiedName~SkillCatalogTests|FullyQualifiedName~FieldWorldTickTests|FullyQualifiedName~ProgressionTests"
```

집필 중 결과는 `통과: 24, 실패: 0`이었다(129ms). 볼 만한 시험은 세 가지다. `PlayerSkillTests`의 `SkillReady_쿨다운은_CooldownMs_직전까지_유지되고_그_순간_풀린다`는 `FakeTimeProvider`로 2,999ms와 3,000ms를 밀어 `>=` 경계를 고정한다. `ExpireBuffs_버프는_DurationMs_직전까지_남고_그_순간_사라진다`는 같은 방식으로 버프 만료를, `ApplyBuff_같은_종류의_버프는_덮어쓰고_지속_시간을_새로_시작한다`는 20.4.5절의 덮어쓰기 규칙을 고정한다. 가짜 시계로 10초짜리 버프를 즉시 시험하는 방법이 이 파일의 핵심 기법이다.

### 실습 2. 검증 사다리를 실제 `FieldRuntime`으로 돌려 보기 [직접 실행]

20.4절의 모든 표는 이 실험에서 나왔다. 저장소 안의 테스트 조립기(`FieldRuntimeFixture`)는 스킬 카탈로그가 비어 있고 입장한 캐릭터에게 습득 스킬이 없으므로 스킬 사용을 시험할 수 없다. 그래서 같은 구성을 `SkillCatalog`를 직접 채우는 형태로 다시 조립했다. 아래는 그 핵심이다. **저장소의 파일이 아니라 집필용 임시 프로젝트의 단순화한 발췌이고 줄 번호 인용이 없다.**

```csharp
// 집필 중 쓴 임시 코드(저장소에 없음, 단순화). FieldRuntime, FieldWorld, PlayerState는 저장소 것을 그대로 쓴다.
var rig = new Rig(LoadCsv());                      // skill.csv를 SkillData로 읽어 SkillCatalog에 Load
rig.World.LoadNpcs([Npc(101, x: 1422)]);           // 플레이어(1312, 896)에서 110px
var player = await rig.JoinAsync(1001, 1002, 9001); // 배운 스킬을 ApplyReward로 지정

var bytes = MemoryPackSerializer.Serialize(new UseSkillRequest { SkillId = 1001, TargetNpcId = 101 });
PacketHeader.Write(bytes, PacketId.UseSkillRequest);
await rig.Pump(rig.Runtime.QueueClientPacketAsync(gateway, session, admission, routeEpoch, bytes, default));
var outbound = await rig.Runtime.TakeOutboundAsync(gateway, default);   // SkillUsed를 꺼내 읽는다
rig.Time.Advance(TimeSpan.FromMilliseconds(2999));                      // FakeTimeProvider
```

`Pump`는 `RunTick`을 반복 호출해 명령 큐가 비워지게 한다. 직접 해 보려면 `tests/UnitTests/FieldRuntimeFixture.cs`를 복사해 `new SkillCatalog()` 자리에 채운 카탈로그를 넣고, `JoinAsync` 뒤에 `PlayerState.ApplyReward(new CombatRewardData { LearnedSkillIds = [...] })`로 스킬을 배우게 하면 된다. `FieldServer`가 `UnitTests` 어셈블리에만 `InternalsVisibleTo`를 허용하므로 임시 프로젝트의 어셈블리 이름을 `UnitTests`로 맞췄다.

### 실습 3. 스킬 표 검증이 구멍을 막는지 확인 [직접 실행]

원본을 건드리지 말고 `data`를 복사해 `skill.csv` 끝에 모순된 행 세 줄을 덧붙인 뒤 `--source`로 검사한다.

```powershell
Copy-Item -Recurse data $env:TEMP\data-copy
Add-Content -Encoding utf8 $env:TEMP\data-copy\master\skill.csv "9901,오타,255,0,1,25,0,-5,0,0,0,1,1`n9902,광속,255,2,1,0,0,1000,60000,2,500,1,1`n9903,없는종류,255,9,7,0,0,1000,0,8,-100,0,1"
dotnet tools/DataPipeline/bin/Debug/net10.0/DataPipeline.dll --validate --source $env:TEMP\data-copy
```

스킬 표 검증이 `SkillId` 중복뿐이던 때의 결과는 `검증 통과: 아이템 194, NPC 종류 7, 스킬 13, 퀘스트 7, NPC 배치 32`, 종료 코드 0이었다. 음수 쿨다운, `Damage` + `Self` 모순, 정의되지 않은 `Kind`·`Target`·`BuffKind`가 아무 경고 없이 통과했다. 현재 검증기로 같은 명령을 다시 돌리면 오류 5개와 종료 코드 1이 나오고(20.4.7절), 같은 명령에 원본 `data`를 쓰면 `스킬 10`으로 통과한다. **확인한 뒤 복사본을 지운다.** 원본 `data/master/skill.csv`는 건드리지 않는다.

### 실습 4. 서버를 띄워 스킬을 직접 써 보기 [기대값]

`./tools/local/Start-Servers.ps1`로 전체를 띄우고(10.6절의 준비 그대로) TestClient로 전사 캐릭터에 입장한다. 숫자 키 1~5가 `강타`(1001), `전투 함성`(1002), `방어 태세`(1003), `응급 처치`(9001), `질주`(9002)에 붙는다(`SkillId` 순서). 기대값은 다음과 같다.

- 몬스터 앞에서 `1`: 몬스터 머리 위로 "강타 적중 피해 34" 같은 메시지(기본 슬라임 방어에 따라 달라진다). 3초 동안 같은 키를 누르면 "아직 준비되지 않았습니다"(클라이언트가 먼저 막는다).
- `2`: 화면 왼쪽에 "공격력 +40% 10.0s" 상자. 남은 시간은 **멈춰 보일 수 있다**(20.3.12절). 10초 뒤 상자가 사라진다.
- Field 로그에 `Skill catalog loaded. Count=10`이 한 줄 있다. 이 줄이 없으면 스킬 바가 비어 있고 TestClient는 3초마다 목록을 다시 요청한다.
- 게임 로그(`skill_use`)에 사용이 기록된다(32장). 거절은 기록되지 않는다.

### 실습 5. 행 하나로 새 스킬 만들기와 그 한계 [기대값]

1. `data/master/skill.csv`에 `9003,큰 치유,255,1,1,60,0,30000,0,0,0,1,1`을 추가한다. (**복사본으로 하거나 끝나고 되돌린다.**)
2. `dotnet tools/DataPipeline/bin/Debug/net10.0/DataPipeline.dll --validate`가 통과하고, `--import --provider Sqlite --data-directory .local-data/sqlite`로 반영한다.
3. Field만 다시 띄운다. 로그가 `Count=11`이 된다.
4. **새로 만든 캐릭터**는 `큰 치유`를 갖고 입장한다. **기존 캐릭터**는 스킬 목록에 나타나지 않는다. 몬스터를 잡아 레벨이 올라도 마찬가지다. 퀘스트를 하나 완료하면 그제야 생긴다(20.3.5절).
5. 클라이언트에는 이 스킬의 아이콘 `icon_skill_9003`이 없어 그림이 비어 있을 수 있다. 클라이언트 에셋은 별도 작업이다.

### 도전 과제

- 20.6절 약점 1은 저장소에서 이미 고쳐졌다. 고치기 전의 `GameDataSet.Validate`를 상상하며 `Kind` ∈ {0,1,2}, `Target` ∈ {0,1}, `CooldownMs >= 0`, 버프이면 `DurationMs > 0`이고 `BuffKind != 0`, `Damage`이면 `Target == Enemy`, 이동 속도 버프의 상한을 직접 써 보고, 현재 구현(`GameDataSet.cs:156-169`)과 비교하라. 이동 속도 상한 100%는 14장의 터널링 가정을 얼마나 지켜 주는가? 반대로 이 검사가 잡지 못하는 값(예: 직업 기본 속도 `MoveSpeed`)은 무엇인가?
- 20.6절 약점 6을 고쳐 보라. `BuffValue`가 시각을 받아 만료를 직접 확인하게 하면 20.4.4절의 실험 결과가 어떻게 바뀌는가? 이동 속도 버프와 소비 지점이 일치해지는가?
- `ApplyBuff`가 "더 센 값을 가진 쪽을 남긴다"는 규칙을 갖게 바꿔 보라. 이때 `PlayerSkillTests.ApplyBuff_같은_종류의_버프는_덮어쓰고_지속_시간을_새로_시작한다`는 어떻게 되어야 하는가? 테스트가 규칙의 문서라는 점을 생각해 보라.
- 쿨다운을 전이 때 넘기는 가장 작은 변경은 무엇일까? `FieldJoinRequest`나 `RuntimeData`에 무엇을 실어야 하고 신뢰 경계(34장)는 어디인가?

---

## 20.8 정리와 다음 장 연결

- **스킬은 표의 한 줄이고, 처리기는 `Kind`마다 하나다.** 위력·사거리·쿨다운·지속·증가량은 데이터이고, 행동의 종류와 버프가 영향을 주는 계산식은 코드다. "행을 추가하면 새 스킬"은 같은 종류 안에서, 그리고 새 캐릭터에게 정확하다.
- **클라이언트는 번호 두 개만 보낸다.** `SkillId`와 `TargetNpcId`. 쿨다운·사거리·직업·습득은 모두 서버가 자기 값으로 판정하고, 한 번의 명령 안에서 `await` 없이 끝난다. 그래서 연타와 경쟁 조건이 구조적으로 막힌다.
- **쿨다운은 검증을 모두 통과한 뒤에야 시작된다.** 실패한 시전은 쿨다운을 쓰지 않는다. 직접 실행으로 확인했다.
- **쿨다운은 시각 기준이고 버프는 반쪽이다.** 버프의 시간은 시각으로 재지만 지우는 일은 틱이 한다. 그 틈에서 공격력 버프는 만료 뒤 한 틱 더 산다.
- **버프는 종류당 한 칸이고 무조건 덮어쓴다.** 약한 버프가 강한 버프를 지울 수 있다. 소비 지점은 세 곳에 하드코딩되어 있고, 이동 속도 버프는 클라이언트 예측을 어긋나게 한다.
- **데이터 드리븐 설계는 검증과 함께 갈 때만 안전하다.** 이 책을 처음 쓸 때 스킬 표 검증은 키 중복뿐이었고, 직접 실행해 확인한 세 줄이 모두 통과했다. 저장소가 열거형·범위·조합·버프 상한 검사를 넣었고 같은 세 줄이 지금은 거절된다. DB `CHECK`와 Field 쪽 재검사는 아직 없다.
- **쿨다운과 버프는 저장되지 않는다.** 습득한 스킬만 DB에 있고 맵 전이·재입장·프로세스 종료에서 나머지는 사라진다. 포털 왕복이 우회로가 될 수 있다.

코드를 읽다 찾은 약점 15개와 문서-코드 불일치는 20.6절에 모아 두었다. 상용 품질은 약점이 없다는 뜻이 아니라 약점을 알고, 위험이 닿는 범위를 알고, 기록해 두는 것이다.

다음 **21장 아이템·인벤토리·장비·상점**은 이 장의 `PlayerState.Attack`이 읽던 "장착 장비 합계"의 출처로 넘어간다. 능력치가 `직업·레벨 기본값 + 장비 합계`로 계산되고 장비가 바뀌면 `_statsDirty`로 캐시가 무효화되는 장면, 그리고 아이템 소유물이 어떻게 저장되고 복제를 막는지가 이어진다. 버프가 "빠르게 변하는 배수"라면 장비는 "느리게 변하는 합"이다. 두 장을 합치면 최종 능력치가 어떻게 만들어지는지가 완성된다. 데이터 파일의 검증과 반영은 **23장**에서 다시 본다.

**함께 읽을 문서**: [스킬 시스템](../../docs/skill-system.md), [전투와 성장 시스템](../../docs/combat-system.md), [게임 루프](../../docs/game-loop.md), [클라이언트 예측](../../docs/client-prediction.md), [데이터 파이프라인](../../docs/data-pipeline.md), [용어집](../../docs/glossary.md), [상용과의 거리](../../docs/production-gap.md).


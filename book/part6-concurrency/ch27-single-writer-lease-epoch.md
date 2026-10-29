# 27장 단일 writer와 lease·epoch

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 한 질문에 답한다. **지금 이 순간 이 캐릭터를 DB에 쓸 수 있는 프로세스는 누구인가, 그리고 "내가 그 사람"이라는 주장을 누가 어떻게 확인하는가.** 같은 캐릭터를 두 프로세스가 쓰면 게임은 조용히 망가진다. 그 사고를 막는 장치(lease, `OwnerEpoch`, `StateVersion`, DB 시계)를 코드와 실험으로 끝까지 따라간다. 6부의 중심 장이다.

**먼저 알고 오면 좋은 것**: 입장과 writer lease가 처음 나오는 10장, 퇴장·저장·전이를 다룬 18장(특히 18.4.3의 SQL 세 개), 단일 스레드가 상태를 소유하는 이유(24장). Redis 계정 lease는 9장에서 끝냈고 이 장은 반복하지 않는다. 트랜잭션과 멱등 영수증의 속은 28장 몫이므로 여기서는 "소유권" 쪽만 본다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 락을 쥔 프로세스가 멈췄다가 깨어나면 왜 "락이 있다"는 사실만으로는 안전하지 않은가.
2. `OwnerEpoch`가 왜 acquire마다 오르고, 저장 SQL의 어느 조건이 어떤 사고를 막는가. `StateVersion`은 epoch와 무엇이 다른가.
3. 만료 판정에 애플리케이션 머신 시계를 쓰지 않는 이유와, 이 저장소의 임대 다섯 종류가 서로 어떻게 다른가.
4. lease를 잃은 Field가 **실제로** 하는 일과 **해야 하는** 일의 차이, 그리고 응답 유실 한 번이 영구 충돌이 되는 경로.

---

## 27.1 이 장에서 풀 문제

### 27.1.1 같은 캐릭터를 두 프로세스가 쓰면

구체적인 장면 하나로 시작하자. 캐릭터 하나가 Field A에 서 있다. 이 서버에서 캐릭터의 위치·맵·HP·사망 시각은 메모리(`PlayerState`)에 있다가 5초마다 DB(`CharacterRuntime`)에 **통째로 덮어쓰인다**(18장). 그런데 A가 멈춘다. JIT 컴파일 폭주, 긴 GC, 가상 머신의 일시 정지, 스왑, 네트워크 단절, 이유는 뭐든 좋다. 프로세스는 죽지 않았고 메모리의 `PlayerState`도 그대로다. 멈춘 동안 시간은 흐른다.

| 시각 | 사건 | DB의 `CharacterRuntime` | A의 메모리 |
| ---: | --- | --- | --- |
| 0초 | A가 마지막으로 저장하고 정지 | 맵 1, (1400, 640), HP 100 | 같음 |
| 20초 | 시한이 지났다. 사용자가 다시 접속하고 Field B가 입장시킨다 | 같음, 주인 없음으로 간주됨 | 같음(아직 정지) |
| 25초 | 사용자가 B에서 던전(맵 3)으로 넘어가 싸우다 HP가 40이 된다. B가 저장한다 | 맵 3, (2000, 640), HP 40 | 맵 1, HP 100 |
| 29초 | A가 깨어난다. 첫 일이 "밀린 주기 저장"이다 | 맵 3, HP 40 | 맵 1, HP 100 |
| 29초 + | **A의 저장이 B의 저장을 덮어쓴다** | 맵 1, (1400, 640), HP 100 | 같음 |

표의 시각은 설명을 위한 가정이다(정지 길이와 접속 시각은 임의로 정했다). 구조만 실제 코드와 같다. 결과로 사용자의 캐릭터는 던전에서 마을로 되돌아가고 HP가 회복되었다. 던전 안에서 한 이동과 전투는 위치와 HP로만 보면 사라졌다. 사망 시각(`DeadAtUnixMs`)도 같은 방식으로 덮어쓰이므로 죽은 캐릭터가 저장 한 번으로 **공짜 부활**할 수도 있다. 이것이 **롤백**이다.

복제는 더 고약하다. 캐릭터의 가방을 "읽어서 메모리에서 고치고 통째로 다시 쓰는" 방식의 서버를 생각해 보자. A와 B가 같은 가방을 읽었다. B가 아이템을 거래로 넘기고 저장한다. A가 (아이템이 아직 있다고 믿는 채로) 다른 물건을 팔고 저장하면 A의 사본이 이긴다. 넘겼던 아이템은 가방에 돌아와 있고 상대방 가방에도 있다. 이 서버의 복제 방지 방식은 뒤에서 보듯 이것과 다르게 설계되어 있다(소유물은 행 단위 조건부 갱신이다). 그래서 이 저장소에서 두 writer가 만들 수 있는 사고의 대부분은 위치·맵·HP·사망 시각의 롤백이고, 나머지는 27.3.7절에서 어느 쓰기가 막혀 있고 어느 쓰기가 안 막혀 있는지 표로 가려 본다.

이 장은 "두 writer가 생기지 않게 한다"가 아니라 **"생겨도 낡은 쪽의 쓰기는 DB가 거절한다"**를 목표로 한다. 둘은 다르다. 앞의 것은 불가능하다(아래 27.2.1절). 뒤의 것은 SQL 한 문장으로 할 수 있다.

### 27.1.2 풀어야 할 네 질문

- **누가 쓸 수 있는가?** 한 시점에 writer는 하나여야 한다. 그 소유권을 어디에 어떻게 기록하는가.
- **소유권을 잃은 줄 모르는 주인은?** 멈췄다 깨어난 프로세스는 자기가 아직 주인이라고 믿는다. 이 믿음을 믿을 수 없을 때 누가 판정하는가.
- **누구의 시계로 만료를 정하는가?** 서버 머신들의 시계는 어긋난다. 어긋난 시계로 정한 "만료"는 두 주인을 동시에 만들 수 있다.
- **같은 주인이 겹쳐 쓰면?** 주인이 하나여도 주기 저장과 퇴장 저장이 겹칠 수 있다. 이것은 소유권 문제가 아니라 같은 사람 안의 순서 문제다.

> **앞 장과의 관계**: 10장은 입장 때 writer lease를 얻는 장면을, 18장은 퇴장·전이 때 저장하고 반납하는 장면을 보았다. 18.4.3절은 `acquire`·`save`·`release` SQL 세 개를 읽었다. 이 장은 그 SQL을 **왜 그렇게 짰는가**의 관점에서 다시 열고, 18장이 흩어 놓은 실패 이야기(응답 유실, 낡은 writer, 만료)를 한곳에 모으며, 저장소에 있는 다른 임대들과 비교한다. 같은 SQL을 길게 다시 베끼지는 않는다.

---

## 27.2 큰 그림

### 27.2.1 분산 락의 함정

가장 먼저 떠오르는 해법은 "락을 잡은 쪽만 쓴다"다. Redis에 `SET lock:character:42 A NX PX 20000`을 하고, 잡은 프로세스만 쓴다. 락에는 TTL이 있어서 주인이 죽어도 20초 뒤 풀린다. 합리적으로 보이지만 **락을 쥔 프로세스가 멈췄다가 깨어나는 경우**에 깨진다.

```mermaid
sequenceDiagram
  participant A as Field A
  participant L as 락 저장소
  participant B as Field B
  participant D as DB
  A->>L: 락 획득 (TTL 20초)
  A->>A: 락을 가지고 있다고 확인했다
  Note over A: 긴 정지 (GC, VM 멈춤)
  L-->>L: 20초 뒤 TTL 만료
  B->>L: 락 획득 성공
  B->>D: 저장 (정상)
  Note over A: 깨어난다. 자기는 여전히 락을 쥐었다고 믿는다
  A->>D: 저장 (낡은 값)
  D-->>A: 아무 검사 없이 받아들인다
```

문제의 뿌리는 **확인과 사용이 한 동작이 아니라는 것**이다. A는 "락을 가졌는가"를 확인한 뒤 DB에 쓴다. 그 사이에 정지가 끼면 확인 결과는 이미 거짓이다. TTL을 줄여도, 락 저장소를 더 튼튼하게 만들어도 이 틈은 그대로다. 정지가 TTL보다 길 수 있는 한 언제든 일어난다.

그래서 락 저장소가 아니라 **쓰는 대상(DB)**이 확인해야 한다. 락을 얻을 때마다 단조 증가하는 번호(**펜싱 토큰**)를 받고, 쓸 때마다 번호를 같이 보내고, DB가 "내가 아는 가장 최근 번호보다 오래된 번호는 거절한다"를 **쓰기와 같은 문장 안에서** 판정한다. 이 저장소에서 펜싱 토큰은 `CharacterRuntime.OwnerEpoch`다. 이 방식은 분산 락 논의에서 널리 알려진 펜싱 토큰 설계를 그대로 따른 것이다.

### 27.2.2 해법의 모양: 토큰은 DB가 검사한다

![A가 lease를 얻고 멈춘 사이 B가 만료 뒤 epoch 2를 얻는다. 깨어난 A의 epoch 1 저장이 DB에서 거절된다](../images/ch27-fencing-sequence.svg)

그림의 다섯 단계를 읽는다.

1. A가 `acquire`한다. DB가 `OwnerEpoch`를 0에서 1로 올리고 시한을 DB 시각 + 20초로 잡는다.
2. A가 `save(epoch 1, expect v0)`를 보낸다. 모든 조건이 맞아 버전이 1이 되고 시한이 연장된다.
3. A가 멈춘다. 시한이 흐른다.
4. 시한이 지난 뒤 B가 `acquire`한다. 시한이 지나기 전에는 `Busy`다. 이번에는 성공하고 epoch가 2가 된다. B가 저장한다(버전 2).
5. 깨어난 A가 `save(epoch 1, expect v1)`을 보낸다. `WHERE OwnerEpoch=1`이 현재 값 2와 달라 영향 행이 0이다. DB는 `VersionConflict`로 답하고 행은 바뀌지 않는다.

5번에서 A는 **자기가 낡았다는 사실을 판정하는 데 아무 역할도 하지 않았다.** 판정은 DB가 했다. 이 구조의 강점이다. 낡은 주인이 얼마나 오래 멈췄든, 시계가 어떻든, 자기가 무엇을 믿고 있든 쓰기는 통과하지 못한다.

같은 시나리오를 시간축으로 펼친 애니메이션이다. 세로선이 시간이고 아래 상자가 그 시각의 DB 행이다(44초를 12초에 감았다).

![시간선 위에서 A의 정지, 시한 만료, B의 획득, A의 깨어남과 거절이 순서대로 지나간다](../images/ch27-two-writers.svg)

### 27.2.3 세 가지 장치와 한 가지 시계

이 장의 이름이 되는 장치들은 서로 다른 일을 한다. 하나로 다른 것을 대신할 수 없다.

| 장치 | 저장 위치 | 올라가는 때 | 막는 것 | 못 막는 것 |
| --- | --- | --- | --- | --- |
| **lease** (시한부 권리) | `OwnerId`, `LeaseExpiresAtUnixMs` | acquire(`now + 20초`), save가 연장 | 주인이 죽었을 때 영원히 잠기는 것 | 멈췄다 깨어난 낡은 주인 |
| **OwnerEpoch** (펜싱 토큰) | `OwnerEpoch` | acquire마다 +1 | 낡은 주인(주인 이름이 같아도)의 쓰기 | 같은 주인의 겹친 저장 |
| **StateVersion** (낙관적 버전) | `StateVersion` | save 성공마다 +1 | 같은 writer 안의 겹친 저장, 못 받은 응답 뒤의 재전송 | 낡은 주인(버전은 우연히 맞을 수 있다) |
| **DB 시각** | DB의 시계 | (읽기만 한다) | 앱 서버 시계 오차로 생기는 이중 주인 | DB 시계 자체의 이상 |

lease가 없으면 주인이 죽을 때 캐릭터가 영원히 잠긴다. epoch가 없으면 멈췄다 깨어난 주인이 쓴다. `StateVersion`이 없으면 같은 주인이 보낸 두 저장 중 느린 것이 빠른 것을 덮어쓴다. DB 시각이 없으면 만료의 기준이 서버마다 달라진다. 넷이 합쳐져야 "한 시점에 하나"가 성립한다.

### 27.2.4 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **writer** | 캐릭터 DB 상태를 고치는 프로세스. 이 저장소에서는 캐릭터를 들고 있는 **Field**다 | Field |
| **owner** (`OwnerId`) | writer를 가리키는 이름. `field:{AdmissionId}`다 | `CharacterRuntime.OwnerId` |
| **lease** | 시한이 있는 소유권. 시한이 지나면 새 주인이 가져갈 수 있다 | `LeaseExpiresAtUnixMs` |
| **epoch** (`OwnerEpoch`) | acquire마다 오르는 번호. DB가 쓰기마다 대조하는 펜싱 토큰 | `CharacterRuntime.OwnerEpoch` |
| **StateVersion** | 저장 성공마다 오르는 번호. 낙관적 동시성 검사에 쓴다 | `CharacterRuntime.StateVersion` |
| **fencing(펜싱)** | 낡은 주인을 "울타리 밖"으로 밀어내는 설계. 토큰을 DB가 검사한다 | 저장 SQL의 `WHERE` |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. 두 번째 줄(owner)이 중요하다. 이 장의 모든 판정은 **이름(`OwnerId`) + 세대(`OwnerEpoch`)** 한 쌍으로 이루어진다. 27.5.4절에서 이름이 같고 세대만 다른 경우를 직접 확인한다.

### 27.2.5 한 캐릭터의 일생과 행의 상태

정상 경로는 acquire 한 번, save 여러 번, release 한 번이다. 입장부터 퇴장까지를 Gateway·Field·DB의 시퀀스로 다시 그린다.

```mermaid
sequenceDiagram
  participant G as Gateway
  participant F as Field
  participant D as DB(CharacterRuntime)
  G->>F: join (입장 요청)
  F->>D: acquire(owner=field:A1)
  D-->>F: epoch=1, StateVersion=0
  loop 5초마다 (저장 = 박동)
    F->>D: save(epoch=1, expect=v)
    D-->>F: StateVersion=v+1, 시한 연장
  end
  G->>F: leave (퇴장)
  F->>D: save (마지막 저장)
  F->>D: release(owner, epoch)
  D-->>F: 성공 (OwnerId=NULL, epoch는 그대로 1)
```

`CharacterRuntime` 한 행의 상태로 보면 이렇다.

```mermaid
stateDiagram-v2
  [*] --> 비어있음
  비어있음 --> 점유됨: acquire 성공(epoch+1)
  점유됨 --> 점유됨: save 성공(시한 연장)
  점유됨 --> 비어있음: release(owner, epoch 일치)
  점유됨 --> 만료됨: 시한이 지남(저장 없음)
  만료됨 --> 점유됨: 누군가 acquire(epoch+1)
  만료됨 --> 비어있음: 낡은 주인이 release(owner, epoch 일치)
```

"만료됨"은 DB에 저장된 상태가 아니다. 행은 여전히 `OwnerId`가 있다. **시한이 지나서 `LeaseExpiresAtUnixMs < now`가 된 것**일 뿐이고, 그것을 "만료"로 읽는 것은 acquire와 save의 `WHERE`다. 이 점이 27.3.3절의 핵심이다.

---

## 27.3 코드 따라가기

### 27.3.1 표: `CharacterRuntime`

소유권 상태는 캐릭터 한 명당 한 행인 `CharacterRuntime` 표에 산다. SQLite 기준의 정의다.

```sql
CREATE TABLE CharacterRuntime (
    CharacterId INTEGER NOT NULL PRIMARY KEY,
    MapId INTEGER NOT NULL,
    PositionX REAL NOT NULL,
    PositionY REAL NOT NULL,
    StateVersion INTEGER NOT NULL DEFAULT 0,
    OwnerEpoch INTEGER NOT NULL DEFAULT 0,
    OwnerId TEXT NULL CHECK (OwnerId IS NULL OR length(OwnerId) <= 96),
    LeaseExpiresAtUnixMs INTEGER NULL,
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId)
);
```
*`database/migrations/sqlite/game/0001_baseline.sql:39-49`*

- **`StateVersion`, `OwnerEpoch`**는 `NOT NULL DEFAULT 0`이다. 캐릭터가 만들어질 때 0이고, `acquire`가 `OwnerEpoch`를, `save`가 `StateVersion`을 올린다.
- **`OwnerId`, `LeaseExpiresAtUnixMs`**는 `NULL`을 허용한다. 둘 다 `NULL`이면 주인이 없다. `release`가 이 상태로 되돌린다. **epoch는 되돌리지 않는다.** 주인이 없어져도 번호는 그대로 남아 다음 acquire가 이어서 올린다. 그래서 `OwnerEpoch`는 한 캐릭터에 대해 **절대 줄지 않는다**(SQL이 `+1`만 하기 때문이다).
- 위치·맵은 이 표의 열이다. HP와 사망 시각은 뒤에 `ALTER TABLE`로 붙었다(`0004_combat_game.sql`의 `Hp`, `DeadAtUnixMs`, 둘 다 `NOT NULL DEFAULT 0`).
- MySQL과 PostgreSQL 판도 같은 열을 갖는다(`database/migrations/{mysql,postgresql}/game/`).

여기서 솔직하게 적어 둘 것이 있다. 이 표에 걸린 제약은 **`OwnerId`의 길이(96자 이하)와 외래 키뿐**이다. "`OwnerEpoch`는 줄어들 수 없다", "`OwnerId`가 `NULL`이면 `LeaseExpiresAtUnixMs`도 `NULL`이다" 같은 불변식은 **SQL 문장이 지키는 것이지 DB 제약이 지키는 것이 아니다.** 손으로 `UPDATE`를 치면 깨뜨릴 수 있다. 운영 도구가 이 표를 직접 만지지 않는다는 약속에 기댄 설계이고, 상용이라면 최소한 감사 기록이나 제약을 더하고 싶은 자리다(27.6절).

### 27.3.2 시각은 누구의 것인가

만료의 기준이 되는 `now`는 어디서 오는가. `acquire`와 `save`는 둘 다 시작하자마자 이 메서드로 시각을 읽는다.

```csharp
    public async Task<long> GetDatabaseUnixMillisecondsAsync(DbConnection connection, DbTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = CurrentUnixMillisecondsSql;
        command.Transaction = transaction;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }
```
*`SharedPersistence/DatabaseDialect.cs:28-36`*

`CurrentUnixMillisecondsSql`은 DB 제품마다 다르다. MySQL은 이렇다.

```csharp
    protected override string CurrentUnixMillisecondsSql =>
        "SELECT CAST(UNIX_TIMESTAMP(CURRENT_TIMESTAMP(3)) * 1000 AS SIGNED);";
```
*`SharedPersistence/MySqlDatabaseDialect.cs:10-11`*

(SQLite는 `unixepoch('subsec')`, PostgreSQL도 같은 목적의 식을 쓴다. 세 방언이 모두 **DB가 자기 시계로** 현재 시각을 돌려준다.) 이 호출은 **같은 트랜잭션 안에서** 이어지는 `UPDATE`보다 먼저 일어난다. 그리고 그 `UPDATE`의 `@now` 파라미터로 들어간다.

DB 시각을 쓰는 이유는 단순하다. **Field와 DBWorker는 서로 다른 머신에서 돌 수 있고 그 시계는 어긋난다.** NTP를 쓰더라도 수십~수백 밀리초가 흔하고, 가상 머신이 일시 정지했다가 재개되면 시계가 한꺼번에 튀기도 한다. A 머신의 시계로 "20초 뒤 만료"를 정하고 B 머신의 시계로 "만료됐나"를 물으면 두 판정이 어긋나는 구간에서 **두 주인이 동시에 생긴다.** 모든 판정을 DB 한 곳의 시계로 하면 "만료 전"과 "만료 후"가 한 점에서 갈린다.

한 번 더 눈여겨볼 것은 **요청 DTO에 시각 필드가 없다**는 점이다.

```csharp
public sealed class RuntimeSaveRequest { public int WorldId { get; set; } public string RequestId { get; set; } = string.Empty; public long CharacterId { get; set; } public string OwnerId { get; set; } = string.Empty; public long OwnerEpoch { get; set; } public long ExpectedVersion { get; set; } public int MapId { get; set; } public float PositionX { get; set; } public float PositionY { get; set; } public int Hp { get; set; } public long DeadAtUnixMs { get; set; } }
```
*`SharedProtocol/RuntimeServiceDtos.cs:6-6`*

`RuntimeSaveRequest`에는 `OwnerId`·`OwnerEpoch`·`ExpectedVersion`은 있지만 "내 시계로 지금은 몇 시"라는 값이 없다. 클라이언트(Field)가 시각을 말할 방법 자체가 없으므로 Field 머신의 시계가 틀려도, 악의적으로 틀려도 판정에 끼어들 수 없다.

그렇다면 로컬 시계는 어디에 쓰이는가. **경과 시간**이다. Field는 "마지막 저장이 얼마 전인가", "마지막 갱신 이후 15초가 지났는가"를 `TimeProvider`의 단조 시계(`GetTimestamp`·`GetElapsedTime`)로 잰다. 이것은 "몇 시인가"가 아니라 "얼마나 지났는가"이므로 머신 간 어긋남과 상관이 없다(벽시계 조정에도 안 흔들린다). 두 시계의 역할이 이렇게 갈려 있다.

| 질문 | 쓰는 시계 | 예 |
| --- | --- | --- |
| "이 lease가 만료됐는가" (프로세스 사이의 합의) | **DB의 벽시계** | acquire·save의 `@now` |
| "내가 얼마 동안 이 일을 안 했는가" (프로세스 안의 타이머) | 로컬 단조 시계 | 저장 주기, 입장 항목의 15초 만료 |

> **정직한 한계 (코드 읽기, 재현하지 않음)**: `@now`는 `UPDATE` 문장 **안에서** 읽은 것이 아니라 그 앞의 별도 `SELECT`로 읽어서 파라미터로 넘긴다. 같은 트랜잭션이지만 두 문장 사이에 틈이 있다. MySQL에서 `UPDATE`가 행 잠금을 오래 기다렸다가 진행되면 `@now`는 그만큼 낡은 값이다. 낡은 `@now`는 시한이 "아직 안 지났다"고 판단할 쪽으로 기울므로(save) 안전한 방향이 아닐 수 있다. 실제로 이 간격이 문제가 된 적은 없고 측정하지도 않았다. 같은 문장 안에서 DB 함수를 부르는 형태로 바꾸면 이 틈이 사라진다.
>
> 또 하나, DB 영수증의 `CompletedAtUnixMs`는 `DateTimeOffset.UtcNow`(애플리케이션 시계)로 기록된다(`CharacterRepository.cs`의 `CompleteReceiptAsync`). 이 값은 보존 기간을 지날 때의 청소에만 쓰이고 소유권 판정에는 들어가지 않으므로 위의 원칙을 어기지는 않는다.

### 27.3.3 acquire: 주인이 없거나 시한이 지났을 때만

writer가 되려면 `acquire`한다. 핵심 세 줄이다.

```csharp
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token); var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET OwnerId=@owner, OwnerEpoch=OwnerEpoch+1, LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)", token, ("@owner", request.OwnerId), ("@expiry", expiry), ("@id", request.CharacterId), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.Busy); }
```
*`DBWorkerServer/CharacterRepository.cs:166-168`*

- **166행**: DB 시각을 읽고 만료 시각을 `now + WriterLeaseSeconds × 1000`으로 정한다(기본 20초).
- **167행**: 조건은 `CharacterId=@id AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)`다. **주인이 없거나, 시한이 엄격히 지났거나.** 둘 중 하나일 때만 `OwnerId`를 내 이름으로, `OwnerEpoch`를 `+1`로, 시한을 새 값으로 바꾼다. 이 모두가 `UPDATE` 한 문장이다.
- **168행**: 영향 행이 1이 아니면 `Busy`다. 롤백하고 끝난다.

이 한 문장이 여러 일을 한꺼번에 한다. 읽고(조건) 쓰는(갱신) 것이 **같은 문장**이므로 둘 사이에 다른 프로세스가 끼어들 수 없다. 두 Field가 동시에 acquire해도 DB가 같은 행의 `UPDATE`를 차례로 처리하고, 먼저 간 쪽이 시한을 미래로 바꾸므로 뒤에 간 쪽은 `LeaseExpiresAtUnixMs < @now`가 거짓이 되어 영향 행이 0이다(MySQL과 PostgreSQL은 행 수준 잠금과 Serializable 격리로 직렬화하고, SQLite는 저장소의 `DatabaseWriteGate`가 DB 접근을 프로세스 안에서 직렬로 만든다. PostgreSQL은 Serializable이라 동시 갱신이 직렬화 실패로 끝나 재시도로 흡수될 수 있다. 27.8절 실험 E1에서 최종 결과는 항상 성공 1, `Busy` 7이었고 내부 재시도 횟수는 세지 않았다).

부등호가 `<`인 것에 주목하자. save의 조건은 `>=`다(27.3.4절). 두 부등호는 **정확히 여집합**이다. `LeaseExpiresAtUnixMs == @now`인 한순간에는 주인만 저장할 수 있고 새 주인은 얻을 수 없다. `<`일 때만 반대가 된다. 두 조건이 겹치거나 비는 순간이 없으므로 "둘 다 통과" 또는 "둘 다 불통"이 일어날 틈이 없다.

**epoch는 주인이 같아도 오른다.** acquire는 `OwnerEpoch=OwnerEpoch+1`을 무조건 한다. 같은 이름이 만료 뒤 다시 얻어도 번호가 다르다. 이것이 맵 전이에서 중요하다(27.5.4절).

실패는 두 가지다. `Busy`(주인이 있고 시한이 안 지남)는 정상적인 거절이다. `Busy`가 아닌 예외(DB 장애)는 `DatabaseFailure`로 바뀌어 `RetryDatabaseFailureAsync`가 최대 3번, 20ms에서 시작해 지수로 늘리며 다시 시도한다(`CharacterRepository.cs`의 `RetryDatabaseFailureAsync`, 지터 포함). `Busy`는 재시도하지 않는다.

> **한 가지 알아 둘 것**: Field는 `Busy`를 사용자에게 구분해서 알리지 않는다. `JoinAsync`는 acquire가 실패하면 이유와 상관없이 `InvalidRequest`로 답한다.

```csharp
        var owner = PlayerState.OwnerIdOf(request.AdmissionId);
        var acquired = await _dbWorker.AcquireAsync(request, owner, token);
        if (acquired.Result != 0 || acquired.Data is null) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
```
*`FieldServer/World/FieldRuntime.cs:91-93`*

`Busy`가 "이 캐릭터는 다른 곳에서 쓰는 중이다(최대 20초 기다리면 풀릴 수 있다)"라는 뜻인데 Field의 응답에서는 잘못된 요청과 같은 모습이 된다(27.6절).

### 27.3.4 save: 조건 다섯 개가 한 문장에

저장은 조건이 가장 많다. 영수증을 먼저 예약하고, 시각을 읽고, 조건부 갱신을 한다.

```csharp
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<RuntimeData>(connection, transaction, request.RequestId, "runtime-save", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "runtime-save", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.DatabaseFailure, id: request.RequestId); }
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token); var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET MapId=@map,PositionX=@x,PositionY=@y,Hp=@hp,DeadAtUnixMs=@dead,StateVersion=StateVersion+1,LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now", token, ("@map", request.MapId), ("@x", request.PositionX), ("@y", request.PositionY), ("@hp", request.Hp), ("@dead", request.DeadAtUnixMs), ("@expiry", expiry), ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@version", request.ExpectedVersion), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.VersionConflict); }
```
*`DBWorkerServer/CharacterRepository.cs:187-194`*

187~191행은 28장의 주제인 **영수증**이다. 같은 `RequestId`로 다시 오면 이미 처리한 결과를 재생한다. 이 장에서는 **그 뒤의 `UPDATE`(193행)**만 본다.

![save UPDATE의 WHERE 다섯 조건이 각각 어떤 실패를 막는지 보여 주는 표](../images/ch27-save-where.svg)

한 조건씩 "이것이 없으면 무엇이 뚫리는가"로 읽는다.

| 조건 | 없으면 | 막히는 사고 |
| --- | --- | --- |
| `OwnerId=@owner` | 누구든 `CharacterId`만 알면 쓴다 | 주인이 아닌 writer |
| `OwnerEpoch=@epoch` | 주인 이름이 같은 **낡은 사본**이 쓴다 | 멈췄다 깨어난 주인, 전이·재입장으로 이름이 겹친 이전 세대 |
| `StateVersion=@version` | 같은 주인이 보낸 두 저장 중 늦게 닿은 것이 앞선 것을 덮어쓴다 | 겹친 저장, 못 받은 응답 뒤의 재전송 |
| `LeaseExpiresAtUnixMs>=@now` | 시한이 지나도 쓴다(남이 안 가져갔다면) | 오래 멈췄다 돌아온 주인, 앱 서버 시계 오차 |
| `CharacterId=@id` | 전체 행을 갱신한다 | (행 선택) |

성공하면 같은 문장이 `StateVersion=StateVersion+1`과 `LeaseExpiresAtUnixMs=@expiry`를 함께 갱신한다. **저장이 곧 lease 갱신**이다. 별도의 `renew` 호출이 없다. 5초마다 저장하면 시한이 늘 `마지막 저장 + 20초`로 밀린다. 저장이 멈추면 20초 뒤 lease가 시한에 닿는다.

그림의 맨 아래 줄과 코드의 194행이 가리키듯, 영향 행이 0이면 **롤백하고 `VersionConflict`**로 답한다. 이 롤백은 사소해 보이지만 중요하다. `ReserveReceiptAsync`로 만든 영수증 예약이 **같은 트랜잭션 안**에 있으므로 롤백되면 예약도 사라진다. 실패한 저장은 영수증을 남기지 않는다. 그래서 같은 `RequestId`로 다시 보낼 때 영수증이 "실패를 재생"하지 않고 **그 시점의 상태로 다시 판정**한다. (뒤집어 말하면 성공한 저장은 영수증이 남아 같은 `RequestId`의 재전송이 같은 결과를 돌려준다. 27.5.3절 실험이 그 장면이다.)

판정 순서를 그리면 이렇다. DB가 하는 일은 사실상 이 흐름이 전부다.

```mermaid
flowchart TD
  S["save 요청<br/>owner, epoch, expect, now"] --> R{"영수증이<br/>이미 있나"}
  R -- "같은 RequestId, 같은 내용" --> Replay["저장된 응답을 재생"]
  R -- "같은 RequestId, 다른 내용" --> RC["RequestConflict"]
  R -- "없음" --> U["UPDATE ... WHERE<br/>owner, epoch, version, 시한"]
  U -- "1행" --> OK["version+1, 시한 연장<br/>커밋"]
  U -- "0행" --> VC["롤백 + VersionConflict<br/>(영수증도 롤백됨)"]
```

`VersionConflict` 하나가 **네 가지 원인**(주인이 아님, epoch가 낡음, 버전이 낡음, 시한이 지남)을 한꺼번에 뜻한다는 것은 18장에서도 지적했다. 이 설계의 값은 "Field가 구분해서 할 일이 없다"는 가정에 있는데, 27.5.1절에서 그 가정이 맞는지 따져 본다.

### 27.3.5 release: 가장 느슨하고 가장 안전하다

```csharp
        try { using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token); await using var c = await connections.OpenAsync("Game", token); await ExecuteAsync(c, null, "UPDATE CharacterRuntime SET OwnerId=NULL, LeaseExpiresAtUnixMs=NULL WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch", token, ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch)); return Ok<object>(new()); }
```
*`DBWorkerServer/CharacterRepository.cs:207-207`*

조건은 `OwnerId=@owner AND OwnerEpoch=@epoch`뿐이다. 시한도 버전도 보지 않는다. 영향 행이 0이어도 `Ok`를 돌려준다. 그래서 반납은 **멱등**이고, 낡은 writer가 뒤늦게 `release`를 보내도 새 주인의 행은 바뀌지 않는다(epoch가 다르다). 시한이 지난 주인도 반납은 할 수 있다는 점은 27.5.5절 실험에서 확인한다.

### 27.3.6 Field 쪽: 이름, 세대, 버전을 들고 있는 곳

DB가 검사하려면 Field가 `OwnerId`·`OwnerEpoch`·`StateVersion`을 **정확히** 들고 있어야 한다. `PlayerState`가 그것을 쥔다.

```csharp
    public FieldJoinRequest Admission { get; } = admission;
    public long RouteEpoch { get; } = admission.RouteEpoch;
    public long StateVersion { get; private set; } = runtime.StateVersion;
    public long OwnerEpoch { get; } = runtime.OwnerEpoch;
```
*`FieldServer/World/PlayerState.cs:19-22`*

`OwnerEpoch`는 생성자로 받은 `RuntimeData`에서 한 번 읽고 **읽기 전용**이다(`{ get; }`). 입장할 때 DB가 돌려준 epoch를 이 입장이 끝날 때까지 쥔다. `StateVersion`은 `private set`이고 저장이 성공할 때만 바뀐다. 그리고 `RouteEpoch`는 이름만 비슷한 다른 것이다(27.3.10절).

주인 이름은 입장 번호에서 만든다.

```csharp
    public static string OwnerIdOf(string admissionId) => $"field:{admissionId}";

    /// <summary>월드 상태를 한 묶음으로 읽으므로 게임 루프 스레드에서만 부른다.</summary>
    public PlayerSave CreateSave(int mapId, float x, float y) => new(Admission.WorldId, Admission.CharacterId, OwnerIdOf(Admission.AdmissionId), OwnerEpoch, StateVersion, mapId, x, y, Hp, DeadAtUnixMs);
    public PlayerSave CreateSave() => CreateSave(MapId, X, Y);
```
*`FieldServer/World/PlayerState.cs:323-327`*

주석을 건너뛰고 읽으면(실제 파일에는 315~322행의 주석에 이유가 적혀 있다) 한 줄이다. `$"field:{admissionId}"`. 이름에 **Gateway의 이름을 넣지 않는다.** 이 결정에는 사연이 있다(27.5.7절). 또 `CreateSave`는 `OwnerEpoch`·`StateVersion`을 현재 값 그대로 저장 요청에 싣는다.

저장이 끝난 뒤의 상태 갱신은 `Saved`와 `SaveFailed`가 한다.

```csharp
    public void Saved(RuntimeData runtimeData, PlayerSave saved)
    {
        StateVersion = runtimeData.StateVersion;
        if (X == saved.X && Y == saved.Y && MapId == saved.MapId && Hp == saved.Hp && DeadAtUnixMs == saved.DeadAtUnixMs) Dirty = false;
        Saving = false;
        _lastSuccessfulSaveTimestamp = _time.GetTimestamp();
    }

    public void SaveFailed() { Saving = false; if (_time.GetElapsedTime(_lastSuccessfulSaveTimestamp) >= SaveFailureLimit) MovementBlocked = true; }
```
*`FieldServer/World/PlayerState.cs:294-302`*

성공하면(`Saved`) DB가 돌려준 `StateVersion`으로 자기 버전을 **덮어쓴다**. 이것이 "마지막으로 본 버전"을 갱신하는 유일한 길이다. 실패하면(`SaveFailed`) 저장 중 표시만 내리고, **마지막 성공 이후 10초(`SaveFailureLimit`)가 지났으면 `MovementBlocked`를 켠다.** 켜는 코드뿐이고 끄는 코드는 이 클래스에 없다. 이 두 줄이 27.5절 실패 이야기의 절반이다.

**같은 writer 안의 겹침**은 두 겹으로 막는다. 먼저 한 캐릭터에 한 번에 하나만 저장이 나가도록 `Saving` 표시를 쓴다.

```csharp
    public bool TryBeginSave(out PlayerSave save)
    {
        save = default!;
        if (Saving) return false;
        Saving = true;
        UrgentSavePending = false;
        save = CreateSave();
        return true;
    }
```
*`FieldServer/World/PlayerState.cs:261-269`*

저장이 진행 중이면(`Saving`) 새 저장을 시작하지 않는다. 그런데 **이 표시를 거치지 않는 저장 경로**가 있다. 전이 commit(`CommitTransferAsync`)과 퇴장(`SaveAndReleaseAsync`)은 진행 중인 주기 저장을 기다린 뒤 **자기 저장을 직접** 보낸다.

```csharp
        if (inFlight is not null) { try { await inFlight; } catch (OperationCanceledException) { } }
        var save = await OnLoopAsync(() => player.CreateSave(transfer.TargetMapId, transfer.TargetX, transfer.TargetY), token);
        var saved = await _dbWorker.SaveAsync(save, DbLane.Admission, token);
        if (saved.Result != 0 || saved.Data is null) { await OnLoopAsync(() => { player.CancelTransfer(); return 0; }, token); return false; }
```
*`FieldServer/World/FieldRuntime.cs:1109-1112`*

그리고 Field는 저장을 보내는 길이 둘이다. 주기 저장은 `DbLane.Save`로, commit·퇴장 같은 것은 `DbLane.Admission`으로 나간다(`PersistAsync`의 `tracksInFlight ? DbLane.Save : DbLane.Admission`). 서로 다른 큐와 다른 소비자이므로 한 캐릭터의 저장 두 개가 **거의 동시에 DB에 닿을 수 있다.** `Saving` 표시로도 순서 기다리기로도 완전히 막히지 않는 이 틈을 마지막에 메우는 것이 DB의 `StateVersion=@version`이다. 먼저 닿은 쪽이 버전을 올리고 뒤에 닿은 쪽은 `VersionConflict`가 된다. 이것이 낙관적 동시성이다. 막지 말고, 부딪히면 거절해서 안 덮이게 한다.

> **18장이 찾은 약점과의 연결**: 위 틈에서 전이 commit의 저장이 `VersionConflict`로 실패하는 일이 드물게 있을 수 있다고 18장이 적었다(18.7절의 15번, 코드에서 도출). 이 장의 실험 E5는 그 충돌이 **DB 쪽에서는** 항상 정확히 한 건만 통과시킨다는 것을 확인한다(27.8절).

### 27.3.7 쓰기마다 같은 펜스: 어느 쓰기가 막혀 있고 어느 쓰기가 안 막혀 있나

펜싱은 `save` 하나에만 있지 않다. 캐릭터를 바꾸는 DBWorker의 쓰기는 대부분 같은 조건으로 자기가 주인인지 확인한다. 상점 구매·우편 수령이 쓰는 확인이다.

```csharp
    private async Task<long?> OwnedGoldAsync(DbConnection connection, DbTransaction transaction, long characterId, string ownerId, long ownerEpoch, long now, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Character.Gold FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
            + " AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", characterId); Add(command, "@owner", ownerId); Add(command, "@epoch", ownerEpoch); Add(command, "@now", now);
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? Convert.ToInt64(reader.GetValue(0)) : null;
    }
```
*`DBWorkerServer/EconomyRepository.cs:433-443`*

`OwnerId`·`OwnerEpoch`·`LeaseExpiresAtUnixMs>=@now`가 `save`와 같은 모양이다. `FOR UPDATE`(SQLite 제외)는 그 행을 잠가 확인과 뒤따르는 쓰기 사이에 다른 트랜잭션이 끼는 것을 막는다.

반대편에서 같은 lease를 읽는 쓰기도 있다. 운영 도구의 캐릭터 이관(GM)은 **주인이 있으면 거절**한다.

```csharp
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var heldBy = await ScalarAsync(connection, transaction,
                "SELECT OwnerId FROM CharacterRuntime WHERE CharacterId=@id AND LeaseExpiresAtUnixMs>=@now", token,
                ("@id", request.CharacterId), ("@now", now));
            if (heldBy is not null and not DBNull && !string.IsNullOrEmpty(heldBy.ToString()))
            { await transaction.RollbackAsync(token); return Fail<object>(CharacterServiceResult.Busy, request.RequestId); }
```
*`DBWorkerServer/GmRepository.cs:170-175`*

여기서 lease는 쓰는 쪽이 아니라 **쓰지 않는 쪽**을 위한 것이다. 시한 안의 주인이 있으면(`LeaseExpiresAtUnixMs>=@now`) `Busy`로 거절한다. Field가 들고 있는 사본과 DB가 갈라지는 것을 막는다.

저장소를 전수 조사해 정리하면 다음과 같다(`LeaseExpiresAtUnixMs`를 쓰는 곳을 `DBWorkerServer/`에서 찾은 결과다).

| 쓰기 | 주인 이름 | epoch | 시한 | 근거 |
| --- | :---: | :---: | :---: | --- |
| 위치·HP 저장 (`SaveAsync`) | O | O | O | `CharacterRepository.cs:193` |
| 장비 변경 | O | O | O | `CharacterRepository.cs:251` |
| 상점 구매·판매, 우편 수령 | O | O | O | `EconomyRepository.cs:433-443` |
| 아이템 버리기 | O | O | O | `CombatRepository.cs:224` |
| 처치 보상 | O | O | O | `CombatRepository.cs:310` |
| 퀘스트 수락·완료 | O | O | O | `QuestRepository.cs:90, 153` |
| 캐릭터 이관(GM) | (주인이 있으면 거절) | - | O | `GmRepository.cs:172` |
| **거래 정산** | **없음** | **없음** | **없음** | `EconomyRepository.cs:337-395` |
| **캐릭터 삭제** | `OwnerId IS NOT NULL`만 | 없음 | 없음 | `CharacterRepository.cs:131` |

마지막 두 줄이 **펜스가 없는 쓰기**다. **(고침: 거래 정산)** 거래 정산(`TradeSettleAttemptAsync`)은 DB 트랜잭션 안에서 두 캐릭터의 아이템과 골드를 옮기는데, 예전에는 주인·epoch·시한을 어디에서도 확인하지 않았다(`DatabaseWriteGate`와 영수증만 있었다). 지금은 요청에 두 캐릭터의 `OwnerId`·`OwnerEpoch`가 실리고 정산이 두 행을 오름차순 `FOR UPDATE`로 잠그며 lease를 확인한다(22.4.5). 낡은 epoch의 정산이 거절되는 것을 DB 계약 검사가 확인한다. 고치기 전에는 낡은 Field가 요청을 보내도 DB가 받아들였다. 이미 오간 거래 상태를 Field가 아니라 DB의 현재 행이 기준으로 삼기 때문에 소유물이 복제되지는 않았지만, "writer가 하나"라는 이 장의 규칙에서는 **벗어난 쓰기**였다. 아래 이어지는 삭제 이야기는 그대로다. 삭제는 주인이 **있는지**만 보고(`NOT EXISTS (... OwnerId IS NOT NULL)`), 시한이 지난 주인은 여전히 "있는 것"으로 센다. 시한이 지난 죽은 Field가 남긴 `OwnerId` 때문에 삭제가 거절될 수 있다. 둘 다 코드로 확인한 사실이고 장애로 재현하지는 않았다.

### 27.3.8 갱신 주기와 TTL: 숫자에는 이유가 있다

이 저장소의 시간 상수를 한곳에 모은다. 모두 설정 파일과 옵션 코드에서 읽은 값이다.

| 이름 | 값 | 어디에 | 하는 일 |
| --- | ---: | --- | --- |
| `WriterLeaseSeconds` | 20초 (5~120) | `DBWorkerServer/DbWorkerOptions.cs:13` | writer lease 시한 길이 |
| `SaveIntervalSeconds` | 5초 (1~30) | `FieldServer/FieldOptions.cs:26` | 주기 저장 = writer lease 연장 |
| `Field:LeaseSeconds` | 15초 | `FieldServer/appsettings.json:25` | 입장 항목이 갱신 없이 버티는 시간 |
| `Field:CleanupIntervalSeconds` | 1초 | `FieldServer/appsettings.json:26` | 만료된 입장 항목을 걷는 주기 |
| `FieldRenewIntervalSeconds` | 5초 | `GatewayServer/appsettings.json:34` | Gateway가 Field에 갱신을 보내는 주기 |
| `FieldRenewConfirmationSeconds` | 10초 | `GatewayServer/appsettings.json:35` | 값만 있고 쓰는 곳이 없다(아래 참고) |
| `AccountLeaseSeconds` | 20초 | `GatewayServer/appsettings.json:36` | Redis 계정 lease TTL |
| DbWorker `HttpClient` 시간 초과 | 3초 | `FieldServer/Program.cs:91` | Field→DBWorker 한 번의 왕복 |

핵심 비율은 **갱신 주기 : 시한 = 1 : 4**다(5초 : 20초). 갱신 세 번이 연달아 실패해도(15초) 시한이 안 닿는다. 한 번의 지연이나 일시적 실패가 곧바로 소유권 상실이 되지 않도록 하는 여유다. 반대로 시한이 너무 길면 주인이 진짜로 죽었을 때 새 주인이 오래 기다린다. 17장에서 NPCServer가 죽은 뒤 인계받기까지의 공백이 약 19초였던 것이 이 숫자의 직접적인 결과다.

숫자 사이의 **순서**도 설계다.

- `FieldRenewConfirmationSeconds`(10)는 `AccountLeaseSeconds`(20)보다 **작아야** 한다고 `GatewayOptions.Validate`가 강제한다(`GatewayOptions.cs:131`, 크거나 같으면 예외). 의도는 "갱신 확인을 기다리는 시간이 계정 lease보다 짧아야 확인 전에 lease가 죽지 않는다"로 읽힌다. 그런데 **이 값을 읽어서 쓰는 코드는 저장소에 없다**(설정 파일, 옵션 클래스, 검증, 검사 프로그램의 설정 대입에서만 나온다). 죽은 설정이다.
- 입장 항목 시한(15초)은 writer lease(20초)보다 짧다. 윗단(Gateway)이 끊기면 Field는 **자기 lease가 만료되기 전에** 정리하러 간다.

![Gateway가 죽은 뒤 계정 lease는 30초, 입장 항목은 25초에 만료되고 Field가 정리하며 마지막 저장과 반납을 낸다](../images/ch27-lease-timeline.svg)

시간선을 읽는다. Gateway가 12초에 죽었고 마지막 갱신이 10초였다고 하자.

- **계정 lease(Redis)**는 10 + 20 = 30초에 사라진다. 재로그인이 가능해진다(9장).
- **입장 항목(Field)**은 10 + 15 = 25초에 만료된다. 정리가 1초 주기로 돌아 25~26초에 `SaveAndReleaseAsync`로 마지막 저장과 반납을 한다.
- **writer lease(DB)**는 Gateway와 무관하게 **Field의 5초 저장**이 계속 연장한다. 25초에 정리가 마지막으로 저장할 때 시한은 20 + 20 = 40초 이후이므로 아직 유효하다. 저장이 통과한다.

그래서 "Gateway가 죽어도 Field는 마지막 저장을 낼 수 있다"가 성립한다. 이것이 **고리**다.

```mermaid
flowchart LR
  G["Gateway<br/>살아 있음"] -- "5초마다 renew" --> E["입장 항목<br/>15초 시한"]
  G -- "5초마다 Renew 스크립트" --> A["계정 lease<br/>20초 TTL"]
  F["Field 틱<br/>살아 있음"] -- "5초마다 save" --> W["writer lease<br/>20초 시한"]
  E -. "시한 만료" .-> C["정리: 저장 + 반납"]
  C --> W
```

위쪽 두 화살표는 Gateway가 쥐고, 아래쪽은 Field가 쥔다. 정리가 입장 항목을 걷을 때 writer lease를 반납한다. 이 연쇄가 성립하려면 **정리가 마지막 저장을 낼 때 writer lease가 아직 유효해야 한다.** 입장 항목이 Field에 남아 있는 동안 Field는 Gateway와 상관없이 5초마다 저장하므로, 정리 직전의 저장은 최대 5초 전이고 그 시한(20초)은 한참 남아 있다. 15초 + 1초 정리 주기가 20초 안에 들어오는 것이 아니라 **정리 직전까지 계속 연장되기 때문에** 성립한다(코드에서 도출한 설명이고 25초 부근의 저장을 실제로 관찰하지는 않았다).

### 27.3.9 정상 반납과 만료 회수

정상 퇴장은 Field가 `LeaveAsync`로 마지막 저장을 하고 반납한다(18장). 이 한 메서드가 소유권을 정리하는 길 거의 전부다.

```csharp
    private async Task<bool> SaveAndReleaseAsync(PlayerState player, Task<bool>? inFlight, Func<PlayerSave> createSave, CancellationToken token)
    {
        if (inFlight is not null) { try { await inFlight; } catch (OperationCanceledException) { } }
        var save = await OnLoopAsync(createSave, token);
        if (!await PersistAsync(player, save, token))
        {
            _metrics.LeaveSaveFailed();
            _logger.LogError("Final save failed before release. Character={CharacterId} progress since the last periodic save is lost.", player.Admission.CharacterId);
        }
        var released = await _dbWorker.ReleaseAsync(save, token);
        return released.Result == 0;
    }
```
*`FieldServer/World/FieldRuntime.cs:1394-1405`*

- **진행 중 저장을 기다린 뒤**(`inFlight`) 새 저장본을 만든다. 최신 `StateVersion`이 들어간다.
- **마지막 저장이 실패해도 반납한다.** 저장 실패 때문에 lease를 쥔 채 두면 캐릭터가 20초 동안 `Busy`가 되므로, 실패는 로그와 지표로 남기고(`LeaveSaveFailed`) 반납은 반드시 한다. 대가는 마지막 5초의 진행을 잃는 것이다.
- 반납의 결과는 `released.Result == 0`으로만 반환된다. 반납 SQL은 영향 행이 0이어도 성공이므로 사실상 항상 `true`다.

프로세스가 반납하지 못한 채 죽는 경우(크래시, 정전)는 **만료가 회수한다.** 마지막 저장이 있은 뒤 최대 20초가 지나면 `LeaseExpiresAtUnixMs < now`가 되어 다음 acquire가 성공한다. 그 20초 동안 같은 캐릭터의 입장은 `Busy`다. 이 비용은 18장의 그림(`ch18-save-recovery`)이 시간으로 보여 주었다. 정상 종료에서는 모든 접속자를 `LeaveAsync`로 하나씩 내보낸다(`DrainAsync`).

### 27.3.10 다른 종류의 임대와 세대

이 저장소에는 "lease"나 "epoch"라는 이름의 것이 **다섯 개** 있고, 서로 닮았지만 다르다. 이름이 같다고 같은 보장을 한다고 생각하면 위험하다.

![계정 lease, 입장 항목, writer lease, NPC 맵 lease, route epoch 다섯 가지의 지키는 대상, 주인, TTL, 펜싱 토큰 유무, 막는 지점 비교](../images/ch27-lease-map.svg)

**계정 lease(Redis)**는 9장에서 읽었다. 같은 계정의 동시 접속을 막고, 갱신은 "내 값일 때만 연장"하는 Lua 스크립트다.

```csharp
    private const string RenewScript = "if redis.call('GET',KEYS[1]) == ARGV[1] then return redis.call('PEXPIRE',KEYS[1],ARGV[2]) end return 0";
```
*`GatewayServer/Redis/RedisTokenStore.cs:17-17`*

`GET`으로 값을 읽어 내 owner 문자열과 같을 때만 `PEXPIRE`한다. owner 문자열은 입장마다 새로 만든 값이어서 **이름 비교가 곧 토큰 비교**다. 별도의 단조 증가 번호는 없다. Redis는 한 스레드로 스크립트를 실행하므로 이 비교-연장은 원자적이다. 낡은 주인(TTL이 지나 다른 사람이 같은 키를 얻은 경우)은 값이 달라서 연장도 반납도 못 한다. 이 보호는 **Redis 키 하나**의 범위 안에서만 유효하다. 다른 저장소의 쓰기까지 막아 주지는 못한다.

Gateway가 이 갱신을 Field 갱신과 한 루프에서 하면서 잃은 쪽을 정리하는 모습이다.

```csharp
        foreach (var item in routeGroup.Where(item => result.MissingAdmissionIds.Contains(item.Value.AdmissionId)))
        {
            // 전이 중이거나 이미 다른 Field 로 옮겨 갔으면 떠나온 Field 에 없는 것이 정상이다. 끊으면 이동하던 사람이 튕긴다.
            if (_transferring.ContainsKey(item.Key) || !_active.TryRemove(item)) continue;
            _tokens.Release(item.Value.User.AccountId, item.Value.User.AccountOwnerToken);
            _connections.Close(item.Key);
        }
        foreach (var item in routeGroup.Where(item => result.RenewedAdmissionIds.Contains(item.Value.AdmissionId)))
        {
            if (!_tokens.Renew(item.Value.User.AccountId, item.Value.User.AccountOwnerToken))
            {
                _active.TryRemove(item.Key, out _);
                _connections.Close(item.Key);
                continue;
            }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:809-823`*

Field가 "그 입장이 없다"고 답하면(`MissingAdmissionIds`) Gateway는 계정 lease를 반납하고 연결을 닫는다. 계정 lease 갱신이 실패해도(`_tokens.Renew`가 거짓) 연결을 닫는다. 전이 중이면 예외로 두는데, 떠나온 Field에는 입장이 없는 것이 정상이기 때문이다(`lessons-learned.md`의 "맵·채널 전이 중 lease 갱신" 항목이 이 예외의 사연이다).

여기서 한 가지를 눈여겨보자. **Gateway가 소유권을 잃었음을 아는 경로는 "입장 항목이 없다"뿐이다.** Field가 writer lease를 잃어도(저장이 계속 `VersionConflict`) 입장 항목은 멀쩡히 살아 있어서 Field는 Gateway의 갱신에 "갱신됨"이라고 답한다. 두 임대의 상태가 서로에게 전해지지 않는다. 27.5.1절의 핵심 약점이다.

**입장 항목**은 Field 메모리의 등록소(`AdmissionRegistry`)다. 갱신이 15초 끊기면 만료다.

```csharp
    private bool IsExpired(Entry entry, long now) =>
        _timeProvider.GetElapsedTime(entry.LastRenewedTimestamp, now) >= TimeSpan.FromSeconds(_options.LeaseSeconds);
```
*`FieldServer/AdmissionRegistry.cs:194-195`*

`entry.LastRenewedTimestamp`는 단조 시계의 눈금이고, 갱신(`Renew`)은 `entry.Request.GatewayInstanceId == gatewayInstanceId`일 때만 받는다. Gateway의 이름이 토큰 역할이다. 세대 번호는 없고 이름만 맞으면 된다(Gateway 인계 때 이름을 바꾸는 `Handover`가 그 때문에 이전 이름을 확인한다).

**NPC 맵 lease**는 writer lease와 같은 모양의 쌍둥이다. 키가 `CharacterId` 대신 `MapId`다.

```csharp
            var rows = await Execute(c, t,
                "UPDATE NpcMapLease SET OwnerId=@owner,OwnerEpoch=OwnerEpoch+1,LeaseExpiresAtUnixMs=@expiry WHERE MapId=@map AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)",
                token, ("@map", request.MapId), ("@owner", request.OwnerId), ("@expiry", expiry), ("@now", now));
```
*`DBWorkerServer/NpcRepository.cs:43-45`*

`acquire`의 `WHERE`가 writer lease와 글자까지 같다. 다른 점은 둘이다. 첫째, **갱신(`Renew`)이 저장과 분리**되어 있다.

```csharp
            var rows = await Execute(c, null,
                "UPDATE NpcMapLease SET LeaseExpiresAtUnixMs=@expiry WHERE MapId=@map AND OwnerId=@owner AND OwnerEpoch=@epoch AND LeaseExpiresAtUnixMs>=@now",
                token, ("@expiry", now + options.WriterLeaseSeconds * 1000L), ("@map", request.MapId),
                ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now));
```
*`DBWorkerServer/NpcRepository.cs:68-71`*

조건에 `OwnerId`·`OwnerEpoch`·시한이 모두 있다. 그런데 NPC의 `Save`는 시한 연장을 하지 않는다. 별도의 `Renew` 호출이 그 일을 한다. 둘째, NPCServer는 **잃으면 되찾는다**.

```csharp
                var saved = await db.Save(mapId, owner, epoch, group.Select(npc => npc.Save()).ToList(), token);
                if (saved.Result != 0 || saved.Data is null) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC state save failed. Map={MapId} Result={Result}", mapId, saved.Result); return; }
                foreach (var state in saved.Data.Npcs) npcs.First(npc => npc.Data.NpcId == state.NpcId).Saved(state);
            }
            var renewed = await db.Renew(mapId, owner, epoch, token);
            if (renewed.Result != 0) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC lease renew failed. Map={MapId} Result={Result}", mapId, renewed.Result); return; }
```
*`NPCServer/Simulation/NpcLoop.cs:130-135`*

저장이나 갱신이 실패하면 `Faulted`로 표시하고 돌아가서(`return`) 바깥 루프가 lease를 반납하고 **다시 획득**한다(`NpcLoop.cs:109`의 주석이 `// 저장이나 lease 갱신에 실패하면 돌아가서 lease를 반납하고 다시 획득한다.`로 설명한다). 이것은 27.5.1절에서 Field와 대조할 중요한 차이다. NPC 쪽은 "잃었음"을 처리하는 경로가 있고, 캐릭터를 쥔 Field에는 없다.

**route epoch**는 이름이 가장 헷갈린다. 위의 넷은 "누가 쓸 수 있는가"를 정하지만 route epoch는 **패킷이 가는 길의 세대**다. Gateway가 입장과 맵 전이마다 하나씩 올린다.

```csharp
        var command = new FieldAdmissionCommand(sessionId, Guid.NewGuid().ToString("N"), user, FieldAdmissionKind.Join,
            Interlocked.Increment(ref _routeEpoch), Guid.NewGuid().ToString("N"));
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:193-194`*

`Interlocked.Increment(ref _routeEpoch)`는 **Gateway 프로세스 안의 카운터**다(75행의 `private long _routeEpoch;`, 0에서 시작). 값은 입장 요청에 실려 Field로 가고 Field는 이것을 `PlayerState.RouteEpoch`로 쥔다. 이동 입력이 들어오면 두 쪽이 모두 **같음**으로 대조한다. Field 쪽은 이렇다.

```csharp
            if (!_world.TryGet(admissionId, out var player) || player.Admission.GatewayInstanceId != gatewayInstanceId
                || player.Admission.SessionId != sessionId || player.RouteEpoch != routeEpoch) return;
```
*`FieldServer/World/FieldRuntime.cs:127-128`*

Gateway 쪽은 `route.RouteEpoch != forwarded.RouteEpoch`일 때 패킷을 버린다(`FieldGameConnectionManager.cs:227`). 전이가 성공하면 epoch가 하나 올라서, 옛 Field가 늦게 보낸 패킷과 옛 route 위의 입력이 값이 달라 걸러진다.

route epoch는 writer lease의 epoch와 **같은 종류의 펜싱이 아니다.** 두 가지가 다르다.

- 크기를 비교하지 않고 **같음**만 본다. "더 큰 번호가 이긴다"가 아니라 "내가 아는 번호와 같은가"다.
- 카운터가 **프로세스마다** 따로다. 두 Gateway가 둘 다 5를 만들 수 있다. 전역적으로 단조 증가하는 토큰이 아니다. 인계(`Handover`)로 입장이 다른 Gateway로 넘어갈 때 값은 인계 기록에 실려 가고 새 Gateway는 그 값을 쥔 채 시작하지만, 새 Gateway 자신의 카운터와는 무관하다. 같음 비교만 하므로 문제가 되지 않는다.

이 비교가 **무엇을 지키는지**를 한 줄로 말하면 "Gateway가 알고 있는 길과 Field가 알고 있는 길이 어긋난 패킷을 버린다"다. 소유권이 아니라 라우팅 일관성이다.

---

## 27.4 두 writer 충돌: 시간 순서로 따라가기

27.2.2절의 그림을 **실제로 돌린 결과**로 읽어 보자. 저장소의 `CharacterRepository`를 그대로 쓰는 임시 프로그램으로 SQLite와 PostgreSQL 18에서 각각 같은 시나리오를 실행했다(작성 방법은 27.8절 실습 2). `WriterLeaseSeconds`는 시연을 위해 5초로 줄였다. 모든 값이 DB에서 읽은 것이다.

```text
-- E2 writer A freezes for 5.5s (real wait); B takes over; A wakes and saves
   A acquire -> None epoch=1 version=0
   A save#1 -> None version=1
   row: owner=field:A epoch=1 version=1 leaseRemaining=5.0s map=1 x=1400 hp=100
   B acquire (lease alive) -> Busy
   [A frozen 5.5s] row: owner=field:A epoch=1 version=1 leaseRemaining=-0.5s map=1 x=1400 hp=100
   B acquire (lease expired) -> None epoch=2 version=1
   B save (map 3, hp 0) -> None version=2
   row: owner=field:B epoch=2 version=2 leaseRemaining=5.0s map=3 x=2000 hp=0
   A wakes, save(map 1, hp 100) -> VersionConflict
   row: owner=field:B epoch=2 version=2 leaseRemaining=5.0s map=3 x=2000 hp=0
   A release -> None; row: owner=field:B epoch=2 version=2 leaseRemaining=5.0s map=3 x=2000 hp=0
```
*실행 결과(집필 중 실행. SQLite와 PostgreSQL 18.6에서 줄이 같았다. `None`은 `CharacterServiceResult.None`, 곧 성공이다)*

표로 다시 쓰면 다음과 같다.

| 단계 | 사건 | 결과 | DB 행 (owner / epoch / version / 시한 / 맵) |
| ---: | --- | --- | --- |
| 1 | A가 acquire | 성공 | A / 1 / 0 / +5.0초 / 1 |
| 2 | A가 save (맵 1, x=1400) | 성공, 버전 1 | A / 1 / 1 / +5.0초 / 1 |
| 3 | B가 acquire (시한 살아 있음) | **Busy** | 변화 없음 |
| 4 | A가 5.5초 멈춘다 (실제로 기다림) | - | A / 1 / 1 / **−0.5초** / 1 |
| 5 | B가 acquire (시한 지남) | 성공, **epoch 2** | B / 2 / 1 / +5.0초 / 1 |
| 6 | B가 save (맵 3, x=2000) | 성공, 버전 2 | B / 2 / 2 / +5.0초 / **3** |
| 7 | 깨어난 A가 save (맵 1) | **VersionConflict** | 변화 없음 (B / 2 / 2 / 맵 3) |
| 8 | A가 release | 성공으로 답하나 | **변화 없음** (여전히 B의 것) |

세 가지를 읽는다.

1. **3번과 5번이 같은 `acquire`인데 결과가 다르다.** 시한이 살아 있으면 `Busy`, 지나면 성공이다. 이 경계를 DB 시계 하나가 정한다.
2. **7번이 이 장의 요점이다.** A는 자기 `OwnerId`도 알고 자기가 받은 epoch도 안다. 버전도 자기가 마지막으로 본 값이다. 그런데 현재 행의 epoch가 2라서 거절된다. 맵 3으로 간 B의 위치는 한 글자도 안 바뀌었다(27.1.1절의 롤백이 일어나지 않았다).
3. **8번에서 낡은 A의 `release`는 아무 일도 하지 않는데 성공으로 답한다.** 멱등이라는 설계의 모습이다. A는 반납이 "성공"했다고 믿지만 B의 소유권은 그대로다.

같은 과정을 DB 쪽 한 시각만 바꿔 되풀이하는 변형이 27.5절의 실험들이다. 이 장의 모든 실험은 같은 임시 프로그램의 시나리오다.

---

## 27.5 실패했을 때 일어나는 일

### 27.5.1 lease를 잃은 Field가 해야 할 일과 실제로 하는 일

DB가 낡은 쓰기를 거절하는 것은 **정합성**을 지킨다. 그런데 거절당한 Field는 그다음에 무엇을 하는가. 이 질문이 이 장에서 가장 불편한 부분이다. 코드를 따라가면 이렇다.

```mermaid
flowchart TD
  A["저장이 VersionConflict로 실패"] --> B["PersistAsync: 경고 로그 + SaveFailed()"]
  B --> C{"마지막 성공 저장 후<br/>10초가 지났나"}
  C -- "아니오" --> D["다음 5초 주기에 같은 값으로 재시도"]
  C -- "예" --> E["MovementBlocked = true<br/>(끄는 코드 없음)"]
  E --> D
  D --> A
  F["Gateway의 renew"] --> G["입장 항목은 살아 있다<br/>→ 갱신됨 응답"]
  G --> H["세션 유지, 사용자는 못 움직임"]
  I["Gateway가 끊거나 사용자가 나감"] --> J["LeaveAsync: 저장(실패) + 반납(no-op)"]
```

해야 할 일과 실제 동작을 나란히 놓는다.

| 상황 | 해야 하는 일 (상용이라면) | 이 저장소가 실제로 하는 일 | 근거 |
| --- | --- | --- | --- |
| 저장이 `VersionConflict`를 받았다 | 원인(주인 아님, 세대 낡음, 버전 낡음, 시한)을 구분한다 | 구분하지 않는다. 경고 로그 한 줄과 `SaveFailed()` | `FieldRuntime.cs:1357-1369`, `CharacterRepository.cs:194` |
| 소유권을 잃었음이 확정됐다 | 쓰기를 멈추고 세션을 정리한다. 사용자에게 알린다 | 정리하지 않는다. 10초 뒤 이동만 막는다 | `PlayerState.cs:302` |
| 시한이 지났는데 여전히 내가 주인이다(남이 안 가져감) | 되찾는다(재획득) | 되찾는 코드가 없다 | `FieldRuntime.cs`에 `AcquireAsync` 호출은 입장 한 곳뿐(92행) |
| 이동이 막혔다 | 복구하거나 알린다 | 영구 차단. 끄는 코드가 없고 사용자에게 알림도 없다 | `PlayerState.cs:49, 297` |
| Gateway에 상태를 알린다 | 갱신 응답에서 "소유권 상실"을 알린다 | 입장 항목만 본다. writer lease 상태는 전달되지 않는다 | `AdmissionRegistry.cs:147-165` |
| 퇴장할 때 | 낡았음을 알고 저장을 건너뛴다 | 저장을 다시 시도(실패)하고 반납을 보낸다(epoch가 달라 효과 없음) | `FieldRuntime.cs:1394-1405` |

그림의 흐름을 사용자 입장에서 쓰면 "이동이 멈추고 얼마 뒤 튕김"이다. 정합성은 지켜진다. 낡은 사본은 DB에 한 글자도 쓰지 못한다. 그러나 **낡은 Field가 자기 낡음을 알아차리는 길**이 사실상 없다. 이것이 18장이 한 문장으로 적은 약점(18.5.5절)이고, `docs/single-writer-and-consistency.md`가 "충돌을 받은 쪽은 자기 사본으로 덮지 말고 재조회하거나 세션을 종료해야 한다"고 쓴 규칙이 코드에서는 둘 다 지켜지지 않는 이유이기도 하다.

한 걸음 더 들어가 보자. **잃었음을 알면서도** Field가 모르는 진짜 이유는 구조에 있다. 소유권 상태가 둘이다.

- **입장 항목**(Field 메모리, Gateway가 갱신): "이 사람이 아직 접속 중인가"
- **writer lease**(DB, Field의 저장이 갱신): "DB에 쓸 권리가 있는가"

둘은 서로 독립적으로 갱신되고 서로의 상태를 전달하지 않는다. 입장 항목이 멀쩡하면 Gateway는 안심하고, writer lease가 죽었어도 Field가 아는 길이 `SaveFailed()` 하나다. NPCServer는 같은 문제를 "실패하면 돌아가서 반납하고 되찾는다"로 풀었다(27.3.10절). 캐릭터 쪽에는 같은 처리가 없다. 같은 저장소 안에 두 가지 답이 공존한다.

### 27.5.2 DB가 느릴 때

DB가 20초 넘게 저장을 받지 못하면 Field가 멀쩡해도 lease는 만료된다. 저장은 `LeaseExpiresAtUnixMs>=@now` 조건이 있기 때문이다. 이 장의 실험 E4가 그 뒤를 보여 준다(27.5.5절). 여기서는 시간 상수의 상호작용만 짚는다.

- Field→DBWorker 한 번의 왕복은 3초에서 시간 초과다(`Program.cs:91`).
- 주기 저장은 5초마다 한 번이므로 **약 4번 연속 실패하면(20초)** 시한이 지난다. 시한이 `마지막 성공 + 20초`이기 때문이다.
- 시간 초과는 **DB가 안 받았다**는 뜻이 아니다. 요청은 DB에 닿아 커밋됐는데 응답이 늦은 것일 수 있다. 이 경우가 바로 다음 절의 영구 충돌이다.

### 27.5.3 응답 유실과 영구 `VersionConflict`

가장 교묘한 실패다. **저장이 DB에서 성공했는데 응답이 Field에 닿지 못했다.**

```mermaid
sequenceDiagram
  participant F as Field
  participant W as DBWorker
  participant D as DB
  F->>W: save(R1, expect=v0)
  W->>D: UPDATE (v0 → v1) 커밋
  D-->>W: 성공
  W--xF: 응답 유실 (3초 시간 초과)
  Note over F: 실패로 안다. 자기 버전은 v0
  F->>W: save(R2, expect=v0)
  W->>D: UPDATE ... StateVersion=0
  D-->>W: 0행 (DB는 v1)
  W-->>F: VersionConflict
  Note over F: 이후 모든 저장이 같은 이유로 거절된다
```

**고치기 전에** Field는 저장할 때마다 새 `RequestId`를 만들었다(18.4.3절에서 인용한 `DbWorkerClient.SaveAsync`의 `Guid.NewGuid()`). 영수증은 **같은 `RequestId`일 때만** 결과를 재생하므로 새 번호는 이 보호를 비켜 간다. Field의 `StateVersion`은 `Saved`에서만 갱신되는데(27.3.6절) 응답을 못 받았으니 갱신되지 않는다. 이후의 모든 저장은 `expect=v0`로 나가고 DB는 v1이라서 영원히 `VersionConflict`다.

실험 E6이 이 장면을 DB에서 재현한다.

```text
-- E6 save commits but the response is lost; Field retries
   save#1 (requestId R1, expected 0) -> None version=1   [pretend the HTTP response never arrived]
   save#2 (NEW requestId, expected 0) -> VersionConflict
   save#3 (NEW requestId, expected 0) -> VersionConflict
   save#4 (NEW requestId, expected 0) -> VersionConflict
   save with the SAME requestId R1 -> None version=1 (receipt replay)
   next save with expected 1 -> None version=2
   row: owner=field:A epoch=1 version=2 leaseRemaining=5.0s map=1 x=1600 hp=100
```
*실행 결과(집필 중 실행. SQLite와 PostgreSQL 18.6 동일. "응답 유실"은 호출 결과를 버리는 것으로 흉내 냈다)*

세 줄이 핵심이다. 새 `RequestId`로 거듭 시도하면(#2~#4) 계속 충돌한다. **같은 `RequestId` R1로 다시 보내면** 영수증이 첫 번째 성공 응답(`version=1`)을 재생한다. 그 응답으로 Field가 자기 버전을 1로 맞추면 다음 저장은 성공한다(`expected 1 → version 2`). 즉 **DB 쪽 장치는 완벽하게 작동하는데 Field가 그것을 쓰지 않아서** 영구 충돌이 된다. 이것은 18.5.7절이 가짜 DB로 재현한 것과 같은 결론을 **진짜 DB 두 종류에서** 확인한 것이다.

> **실제 DBWorker에서 이 응답 유실이 얼마나 일어나는지는 재 보지 않았다.** 3초 시간 초과(`Program.cs:91`)와 DB 지연이 겹치면 가능하다고 코드에서 읽을 뿐이다. 이 절의 실험은 "일어났을 때"의 결과다.

**지금.** 첫째 방법을 넣었다. 저장 한 건(`PlayerSave`)이 `RequestId`를 들고 다니고, 결과를 모르는 저장은 `PlayerState.UnconfirmedSave`로 기억했다가 다음 저장 앞에 **같은 번호·같은 내용으로** 먼저 다시 보낸다(`FieldRuntime.SendSaveAsync`, 18.5.7). 영수증이 위 실험의 R1처럼 `version=1`을 재생하고 Field가 그 버전으로 새 저장을 보낸다. 단위 테스트 `FieldRuntimeSaveReplayTests`가 이 장면을 덮는다. 아래는 고치는 방법 셋의 비교다. 둘째와 셋째는 이 저장소에 없다.

1. **같은 저장을 같은 `RequestId`로 다시 보낸다.** 실패 시 요청 번호를 유지하면 영수증이 재생한다(위 실험의 R1).
2. **충돌을 받으면 DB에서 상태를 다시 읽는다.** 현재 `StateVersion`·`OwnerEpoch`·`OwnerId`를 읽어서 아직 내 것이면 버전을 맞추고, 아니면 낡았음을 안다.
3. **충돌의 원인을 응답에 담아 구분한다.** 지금은 네 원인이 `VersionConflict` 하나다.

셋째가 특히 값지다. 이 변경이 27.5.1절의 "잃었음을 아는 길"까지 열어 주기 때문이다. 자세한 영수증 설계는 28장에서 본다.

### 27.5.4 같은 이름, 다른 세대

맵 전이는 도착 Field에서 **같은 `AdmissionId`로** 다시 입장한다(`Program.cs:202`가 `AdmissionId = transfer.AdmissionId`로 `FieldJoinRequest`를 만든다). `OwnerId`는 `field:{AdmissionId}`이므로 출발 Field와 도착 Field의 **주인 이름이 같다.** 구분할 수 있는 것은 epoch뿐이다. 18장은 이 경우를 고정하는 검사가 저장소에 없다고 적었다. 그래서 직접 해 보았다(실험 E3).

```text
-- E3 same OwnerId, only the epoch differs (the map-transition case)
   acquire#1 epoch=1, acquire#2 (same owner) -> None epoch=2
   save with epoch 1 (owner, version, lease all fine) -> VersionConflict
   save with epoch 2 -> None version=1
```
*실행 결과(집필 중 실행. SQLite와 PostgreSQL 18.6 동일)*

`OwnerId`가 같고, 버전이 맞고, 시한도 유효한데 epoch가 1이라는 이유만으로 거절된다. epoch 2는 통과한다. **`OwnerEpoch=@epoch` 조건 하나가 이 거절을 만든다**는 것이 처음으로 실행으로 확인됐다. 단, 이 실험은 임시 프로그램이다. 이 거절을 **저장소의 자동 검사로** 고정하는 일은 아직 없다(27.6절, 27.8절 도전 과제).

### 27.5.5 만료만으로 거절되는 정직한 대가

실험 E4다. 시한이 지났지만 **아무도 가져가지 않았다.** 주인 이름도 epoch도 버전도 모두 맞다.

```text
-- E4 lease expires, nobody takes over; the owner is still correct on owner/epoch/version
   save after expiry -> VersionConflict  row: owner=field:A epoch=1 version=0 leaseRemaining=-1792651234.8s map=1 x=1312 hp=0
   save again (still no takeover) -> VersionConflict
   same owner acquire again -> None epoch=2
   save with new epoch -> None version=1
```
*실행 결과(집필 중 실행. SQLite와 PostgreSQL 18.6 동일. 시한을 0으로 만들어 만료를 흉내 냈으므로 남은 시간 표시가 큰 음수다)*

시한만 지났을 뿐인데 저장이 거절된다. 그리고 **같은 이름으로 다시 acquire하면 epoch 2로 성공하고** 그 뒤 저장도 성공한다. 이 실험이 보여 주는 것은 설계의 한 성격이다.

- **안전만 따지면** 이 `LeaseExpiresAtUnixMs>=@now` 조건은 필수가 아니다. 남이 가져가지 않았다면 epoch가 그대로이므로 낡은 사본이 아니다. epoch·owner·version으로 이미 충분하다. 남이 가져갔다면 epoch가 달라서 어차피 거절된다.
- 그럼에도 이 조건을 둔 것은 **"시한이 지난 주인은 죽은 것으로 취급한다"는 보수적 규칙**이다. 이 규칙의 비용은 위 실험이 보여 주듯, **회복 가능한 정지를 영구 실패로 바꾼다**는 것이다. Field에는 다시 acquire하는 코드가 없으므로(27.5.1절) 한 번 시한이 지난 입장은 끝까지 저장이 안 된다.
- 반대로 이득도 있다. 한 줄 조건 덕에 "시한이 지났으면 새 주인이 올 수 있으니 이 주인은 쓰지 않는다"가 시한의 뜻 그대로 지켜지고, 앱 서버 시계 같은 변수를 신경 쓸 이유가 줄어든다. NPC의 `Save`는 이 시한 검사를 하지 않는데(27.3.10절), 대신 NPCServer는 갱신 실패 때 스스로 반납하고 되찾는 길이 있어서 두 방식이 서로 다른 균형점에 있다.

이 절은 의견이 아니라 SQL과 실험 출력의 사실을 정리한 것이다. 두 설계(시한 검사를 두는 것과 두지 않는 것) 중 어느 쪽이 맞는지는 "Field가 되찾는 길을 갖는가"와 같이 결정할 문제다. 되찾는 길이 있다면 시한 검사의 비용이 사라진다. 없다면 지금처럼 비용을 감수해야 한다.

### 27.5.6 겹친 저장 (StateVersion)

실험 E5다. 한 writer가 같은 `ExpectedVersion`으로 저장 두 개를 **동시에** 보낸다. 20번 되풀이했다.

```text
-- E5 one writer sends two saves with the same ExpectedVersion at once, 20 rounds
   round0 row: owner=field:A epoch=1 version=1 leaseRemaining=5.0s map=1 x=1500 hp=100
   successes per round: min=1 max=1; failures: VersionConflict=20
```
*실행 결과(집필 중 실행. SQLite와 PostgreSQL 18.6 동일)*

매번 정확히 하나만 성공하고(`min=1 max=1`) 나머지는 `VersionConflict`다(20건). 성공한 쪽만 버전이 올라(`version=1`) 행에는 한 번의 저장만 반영됐다. 같은 주인 안의 겹침을 `StateVersion`이 막는다는 것을 DB에서 확인했다. 단, 이 실험은 **DB가 정확히 한 건만 받아들이는가**를 확인한 것이다. Field가 두 저장을 실제로 같은 버전으로 겹쳐 보내는 일이 얼마나 되는지는 이 실험이 말해 주지 않는다(27.3.6절).

### 27.5.7 사연: 주인 이름에 Gateway가 들어 있던 때

`docs/production-gap.md`의 1.3절이 겪은 사건을 적어 두었다. 캐릭터 저장의 writer lease 주인이 한때 `field:{GatewayInstanceId}:{AdmissionId}`였다. Gateway를 무중단으로 교체하면(drain 때 입장을 다른 Gateway에 넘긴다, 11장) 입장의 주인 Gateway 이름이 바뀌고, 그에 맞춰 `OwnerId`도 바뀌어 **인계 직후의 저장이 전부 "남의 것"으로 거절**되었다. 사용자는 "퇴장할 때 캐릭터가 저장되지 않는" 증상을 보았다. 고친 방법은 이름에서 Gateway를 빼는 것이었다. `PlayerState.OwnerIdOf`의 주석(310~317행)이 같은 이야기를 적는다.

이 사건은 펜싱의 한 성격을 보여 준다. **토큰을 만드는 재료에 "바뀔 수 있는 것"을 넣으면 정상 경로가 거절된다.** 이름은 소유권의 정체성이다. 정체성은 소유권이 이어지는 동안 바뀌지 않아야 하는 값으로만 만들어야 한다. 이 저장소는 입장 번호(입장이 끝날 때까지 불변)를 골랐다.

### 27.5.8 시계가 흔들릴 때

DB 시각을 기준으로 삼으면 앱 서버 시계 오차는 사라지지만 **DB의 시계가 곧 단일 기준**이 된다. 이 기준이 흔들리는 경우가 둘 있다. 둘 다 코드를 읽어서 적은 것이고 재현하지 않았다.

- **DB가 복제 구성이고 failover로 서버가 바뀔 때**: 새 primary의 시계가 이전 것보다 뒤처졌다면 `now`가 과거로 가고 이미 만료됐던 시한이 되살아난다. 반대로 앞서 있다면 살아 있던 lease가 갑자기 만료된다. 저장소는 단일 primary를 전제로 하고 이 상황을 다루지 않는다(27.7절).
- **DB 머신의 시계가 수동으로 조정될 때**: 모든 lease의 의미가 한꺼번에 바뀐다. 운영 절차(NTP 동기화·점프 금지)로 막아야 한다.

---

## 27.6 이 저장소가 단순화한 것과 못 한 것

### 27.6.1 학습용으로 단순화했거나 하지 못한 것

| 항목 | 지금 모습 | 상용이라면 |
| --- | --- | --- |
| 낡은 writer의 자기 인식 | `VersionConflict` 하나, 원인 구분 없음 | 원인별 코드(주인 상실, 세대 낡음, 시한 만료)와 상실 시 세션 정리 |
| lease 되찾기 | Field에 재획득 경로 없음 | 시한 만료 직전 갱신 실패를 감지하고 재획득 또는 입장 종료 |
| 갱신 방법 | 저장이 갱신을 겸한다(별도 `renew` 없음) | 저장이 드문 입장에도 박동이 있도록 별도 갱신 또는 저장 보장 |
| 불변식 보호 | `OwnerEpoch` 단조 증가와 `OwnerId`·시한 쌍은 SQL이 지킨다. DB 제약 없음 | 제약, 트리거 또는 변경 감사 |
| 펜싱 범위 | `CharacterRuntime`을 쓰는 DBWorker 문장들 | 외부 부수효과(메일, 결제, 로그 전송)까지 토큰을 싣거나 멱등 키로 보호 |
| 거래 정산·캐릭터 삭제 | 펜스 없음 | 같은 펜스를 적용 |
| 소유권 이력 | 현재 행만 남음 | acquire·release·만료 사건을 로그와 지표로 남김 |
| DB 단일 기준 | 한 대 primary의 시계 | 복제·failover에서 단조성을 보장하는 시각 또는 논리 시계 |

### 27.6.2 코드에서 찾은 약점

| 번호 | 위치 | 내용 | 영향 | 확인 방법 |
| ---: | --- | --- | --- | --- |
| 1 | ~~`DbWorkerClient.cs:15-16`, `PlayerState.cs:294-302`~~ **고침** | ~~저장마다 새 `RequestId`. 응답이 유실되면 Field의 `StateVersion`이 DB보다 낡아 이후 저장이 영구 `VersionConflict`~~ 지금은 결과를 모르는 저장을 같은 `RequestId`로 먼저 다시 보낸다(`SendSaveAsync`) | (고치기 전) 이동 차단(10초 뒤), 마지막 진행 소실 | **실행**(SQLite·PostgreSQL, E6), 지금은 단위 테스트 |
| 2 | `PlayerState.cs:49, 297` | `MovementBlocked`를 끄는 코드가 없다. 일시 장애 10초가 입장 끝까지 이동 차단이 될 수 있다 | 복구 불가 | **코드** (13·14장 지적과 동일) |
| 3 | `CharacterRepository.cs:193`, `FieldRuntime.cs` | 시한이 지난(그러나 남이 안 가져간) 주인이 되찾을 길이 없다 | 회복 가능한 정지가 영구 실패 | **실행**(E4) + 코드 |
| 4 | `CharacterRepository.cs:194` | 거절 이유 넷을 `VersionConflict` 하나로 답한다 | 낡은 writer가 낡음을 알 수 없음 | **코드** |
| 5 | `AdmissionRegistry.cs:147-165` | Field의 갱신 응답에 writer lease 상태가 없다. Gateway는 소유권 상실을 알 수 없다 | 이동 막힌 채 세션 유지 | **코드** |
| 6 | `FieldRuntime.cs:93` | acquire의 `Busy`와 실패를 모두 `InvalidRequest`로 답한다 | 사용자·운영자가 "다른 곳에서 사용 중"과 "잘못된 요청"을 구분할 수 없음 | **코드** |
| 7 | ~~`EconomyRepository.cs:337-395`~~ **고침** | ~~거래 정산이 주인·epoch·시한을 확인하지 않는다~~ 지금은 두 캐릭터의 lease를 오름차순 잠금 읽기로 확인한다 | (고치기 전) 낡은 Field의 정산 요청도 DB가 받는다 | **코드**, 계약 검사 |
| 8 | `CharacterRepository.cs:131` | 캐릭터 삭제가 시한을 보지 않고 `OwnerId IS NOT NULL`만 본다 | 죽은 Field가 남긴 `OwnerId`로 삭제 거절 가능 | **코드** |
| 9 | `CharacterRuntime` 표 | 불변식(`OwnerEpoch` 단조, `OwnerId`와 시한의 쌍)이 SQL 규율뿐이고 DB 제약이 없다 | 손으로 고치면 깨짐 | **코드**(스키마) |
| 10 | `CharacterRepository.cs:166, 192` | `now`를 `UPDATE`와 별도 `SELECT`로 읽는다(같은 트랜잭션, 다른 문장) | 잠금 대기가 길면 낡은 `now`(이론상) | **코드** (재현 안 함) |
| 11 | 테스트 | 같은 `OwnerId`·다른 epoch 거절을 고정하는 자동 검사가 없다(E3는 임시 프로그램) | 회귀 시 놓칠 수 있음 | **실행**으로 동작은 확인, 자동화는 없음 |
| 12 | `GatewayOptions.cs:74, 121` | `FieldRenewConfirmationSeconds`는 검증만 하고 읽어 쓰는 곳이 없다 | 값을 바꿔도 동작이 변하지 않는다(설정만 오해를 부른다) | **코드**(저장소 전체 검색) |

### 27.6.3 문서와 코드가 다른 곳

- `docs/single-writer-and-consistency.md`의 시퀀스 그림은 거절 응답을 **`StaleOwner`**로 적었다. 코드에는 그런 결과가 없고 `VersionConflict`(= 6)다(`SharedProtocol/CharacterServiceDtos.cs`의 `CharacterServiceResult`).
- 같은 문서의 "충돌을 받은 쪽은 자기 사본으로 덮지 말고 재조회하거나 세션을 종료해야 한다"는 규칙은 Field 코드에서 지켜지지 않는다(27.5.1절). 이 항목은 18장에서 이미 `review-notes`에 올라 있다.
- 용어집의 `route epoch` 정의("오래된 라우트가 새 라우트를 덮지 못하게 하는 세대")는 **덮는 쪽을 막는 것**처럼 읽히나 코드는 같음 비교로 어긋난 패킷을 **버린다**(27.3.10절). 증가하는 번호의 크기를 비교하는 코드는 없다. 출처로 적힌 `scale-out.md`에는 `route epoch` 설명 자체가 없다(`docs/architecture.md`의 전이 시퀀스 설명에만 있다).
- 같은 문서의 저장 정책 표 "위치·경험치 5초 write-behind"의 경험치는 13장이 이미 지적했다(경험치는 보상 트랜잭션이 즉시 기록한다).

### 27.6.4 코드와 테스트의 거리

- `DatabaseContractVerification`의 "writer competition", "stale writer save", "stale release" 검사는 낡은 writer와 새 writer의 **`OwnerId`가 다른 문자열**(`db03:first`, `db03:replacement`)이라 거절의 원인이 이름 불일치인지 epoch 불일치인지 구분하지 못한다. epoch 효과만 분리한 검사는 없다.
- 락 경합은 SQLite(프로세스 안 `DatabaseWriteGate`로 직렬)로 검사된다. MySQL과 PostgreSQL에서 진짜 동시 접속으로 acquire 경쟁을 시험하는 검사는 `ImplementationChecks`에 있으나(`Task.WhenAll` 두 개), 이 장의 실험처럼 여덟 writer를 수십 번 돌리는 반복은 없다.
- `FieldRuntimeLeaveTests`는 가짜 DBWorker로 퇴장 순서를 검사한다. `VersionConflict`를 받은 Field가 무엇을 하는지(27.5.1절)를 검사하는 테스트는 없다.

---

## 27.7 상용과의 거리

이 저장소의 펜싱은 **작은 범위에서 정확하다.** 한 DB 행 하나가 소유권의 기록이고, 모든 판정이 그 행을 쓰는 SQL 안에서 일어난다. 이것이 닿는 곳과 닿지 않는 곳을 구분해 둔다.

**펜싱이 닿는 범위는 "토큰을 검사하는 저장소"까지다.**

- DB의 `CharacterRuntime`과 그것을 쓰는 DBWorker 문장들은 막힌다. 그러나 Field가 **다른 곳으로** 보내는 것(게임 로그, Redis의 파티·인스턴스 자리, 클라이언트에게 가는 패킷, 외부 결제나 메일)은 이 토큰을 모른다. 낡은 Field가 클라이언트에게 낡은 상태를 계속 보내는 것은 DB 펜싱이 못 막는다. route epoch가 그 일부를 거를 뿐이다.
- 그래서 상용에서는 외부로 나가는 부수효과도 **멱등 키**나 **토큰을 싣는 호출**로 만든다. 28장의 영수증이 그 한 가지 방법이다.

**소유권 기록이 한 대의 DB다.**

- DB 한 대가 소유권의 유일한 근거다. DB가 죽으면 소유권 판단이 멈추고, 복제로 전환할 때 epoch의 단조성이 깨질 수 있다(비동기 복제본이 이전 epoch를 가진 채 승격되면 epoch가 후퇴한다).
- 쿼럼 기반 저장소(etcd, ZooKeeper, Chubby 계열)는 소유권의 합의를 여러 노드의 다수결로 한다. 리더가 바뀌어도 단조 증가하는 번호(리비전, 제너레이션)를 보장하고 락 서비스의 토큰이 저장소 전체에 일관된다. 이 저장소가 쓰는 `OwnerEpoch`는 개념적으로 그 번호와 같은 역할을 하지만 **그 번호의 영속성과 단조성은 단일 DB의 신뢰성에 얹혀 있다.**
- 이 저장소는 일부러 Consul·etcd를 세우지 않았다(`docs/production-gap.md` 1.4절). 배울 것보다 운영할 것이 더 늘어난다는 판단이다.

**낡은 주인이 스스로 물러난다.**

- 상용 서버는 lease 갱신이 실패하면(또는 시한이 임박하면) **프로세스가 먼저** 쓰기를 멈추고 세션을 정리한다. DB의 거절은 마지막 방어선이고 첫 방어선은 "낡았다고 느낀 쪽이 자기를 끄는 것"이다. 이 저장소는 둘째만 있다(27.5.1절).

**관측성.** 소유권이 바뀐 사건(acquire, 만료 인계, 낡은 쓰기 거절)이 지표와 로그로 남아야 장애를 사후에 추적한다. 이 저장소는 `VersionConflict`를 `SaveFailed` 지표로 셀 뿐 원인별 구분이 없다.

그럼에도 이 저장소의 방식이 학습용으로 값진 이유는 이렇다. **펜싱의 핵심 원리(토큰을 쓰는 대상이 검사한다)가 SQL 한 문장에 그대로 들어 있고, 실험으로 거절을 눈으로 볼 수 있다.** 그 위에 상용이 더하는 것(자기 인식, 되찾기, 외부로의 확장)이 무엇인지도 27.5와 27.6이 분명히 가리킨다.

---

## 27.8 직접 해 보기

모든 명령은 저장소 루트의 PowerShell에서 실행한다. 이 절에서 **실행 확인**이라고 적은 것은 집필 중 실제로 실행한 결과이고, **도출**이라고 적은 것은 코드에서 읽은 기대값이다.

### 실습 1. DB 계약 검사로 writer lease 규칙 확인 (실행 확인)

```powershell
dotnet build tests/ImplementationChecks/ImplementationChecks.csproj -c Debug
dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll --database-only
```

집필 중 마지막 줄은 `DB03 all except Redis contract checks passed for Sqlite.`였다(약 10초). 그 직전에는 `Expansion: ... lease checks passed.` 줄이 있었다. 이 검사가 우리 주제와 겹치는 부분은 `VerifyWriterAndReplayAsync`다. 아래 줄을 열어서 읽자.

```csharp
            $"UPDATE {q("CharacterRuntime")} SET {q("LeaseExpiresAtUnixMs")}=0 WHERE {q("CharacterId")}=@id", ("@id", characterId));
        var replacement = await repository.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = "db03:replacement",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(replacement.Result == 0 && replacement.Data!.OwnerEpoch > acquired.OwnerEpoch, "lease takeover: expired writer was not replaced.");
        var staleSave = await repository.SaveAsync(new RuntimeSaveRequest
        {
            WorldId = save.WorldId,
            CharacterId = save.CharacterId,
            OwnerId = owner,
            OwnerEpoch = acquired.OwnerEpoch,
            ExpectedVersion = saved.Data!.StateVersion,
            MapId = 1,
            PositionX = 100,
            PositionY = 100,
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(staleSave.Result == (int)CharacterServiceResult.VersionConflict, "writer lease: stale writer save was accepted.");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:750-771`*

`LeaseExpiresAtUnixMs`를 0으로 만든 뒤 새 owner가 얻으면 epoch가 오르고(`replacement.Data!.OwnerEpoch > acquired.OwnerEpoch`), 낡은 owner의 저장은 `VersionConflict`다. 다만 이 검사의 두 owner는 이름이 다르다(`owner`와 `db03:replacement`). **epoch만 분리한 검사가 아니다.** 이 한계는 27.6.4절에서 적었다.

### 실습 2. 두 writer 시뮬레이션: 직접 확인하는 여섯 실험 (실행 확인)

이 절의 실험 결과(E1~E6)를 만든 임시 프로그램이다. 저장소에는 없다. `tests/ImplementationChecks`의 `DatabaseContractVerification`은 `partial` 클래스이고 그 `private static` 도우미(`CreateOptions`, `InitializeSchemasAsync`, `SeedAsync`, `CreateCharacterAsync`, `CreateDialect`, `ExecuteAsync`)를 재사용할 수 있으므로, 같은 `partial` 클래스에 새 파일을 하나 얹는 것이 가장 짧다.

집필 중에는 `tests/ImplementationChecks`를 건드리지 않으려고 임시 프로젝트를 따로 만들었다. 이 프로젝트는 `Directory.Build.props`와 `Directory.Packages.props`를 저장소에서 복사하고, `ImplementationChecks.csproj`와 같은 참조를 걸고, 세 파일(`DatabaseContractVerification.cs`, `ContentExpansionContracts.cs`, `LocalRedis.cs`)을 `Compile Include`로 연결한다. 따라 하려면 가장 쉬운 방법은 이렇다.

1. `tests/ImplementationChecks`에 새 파일 `Ch27Experiments.cs`를 만들고 `internal static partial class DatabaseContractVerification`에 아래 시나리오를 넣는다.
2. `Program.cs` 맨 위에 `if (args.Contains("--ch27")) { await DatabaseContractVerification.RunCh27Async("sqlite"); return; }`를 둔다.
3. `dotnet run --project tests/ImplementationChecks -- --ch27`로 실행한다. 끝나면 두 파일을 되돌린다.

핵심 도우미는 이렇다(요지만 줄인 **임시 코드, 저장소에 없음**).

```csharp
private static Task<CharacterServiceResponse<RuntimeData>> Acq(CharacterRepository r, long id, string owner)
    => r.AcquireAsync(new RuntimeAcquireRequest { WorldId = 1, CharacterId = id, OwnerId = owner, RequestId = Rid() }, CancellationToken.None);

private static Task<CharacterServiceResponse<RuntimeData>> Sav(CharacterRepository r, long id, string owner, long epoch, long ver, int map, float x, int hp, string? rid = null)
    => r.SaveAsync(new RuntimeSaveRequest { WorldId = 1, CharacterId = id, OwnerId = owner, OwnerEpoch = epoch, ExpectedVersion = ver, MapId = map, PositionX = x, PositionY = 640, Hp = hp, RequestId = rid ?? Rid() }, CancellationToken.None);
```
*임시 코드 (저장소에 없음)*

실험 두 개(E2의 요지)는 이렇다.

```csharp
var a = await Acq(repo, id, "field:A");
var a1 = await Sav(repo, id, "field:A", a.Data!.OwnerEpoch, a.Data.StateVersion, 1, 1400, 100);
var early = await Acq(repo, id, "field:B");      // 시한이 살아 있다 -> Busy
await Task.Delay(5500);                           // A가 멈춘다 (WriterLeaseSeconds = 5)
var b = await Acq(repo, id, "field:B");           // 시한 지남 -> epoch 2
var b1 = await Sav(repo, id, "field:B", b.Data!.OwnerEpoch, b.Data.StateVersion, 3, 2000, 0);
var a2 = await Sav(repo, id, "field:A", a.Data.OwnerEpoch, a1.Data!.StateVersion, 1, 1400, 100); // VersionConflict
```
*임시 코드 (저장소에 없음)*

여섯 실험을 한눈에 정리한다. 아래 결과는 **SQLite와 PostgreSQL 18.6에서 같았다.** PostgreSQL은 저장소 `tools/local`의 검사처럼 별도 인스턴스를 포트 6391에 띄워서 돌렸고, 끝난 뒤 종료했다. `WriterLeaseSeconds=5`다.

| 실험 | 한 일 | 기대 | 결과 (실행 확인) |
| --- | --- | --- | --- |
| E1 | 여덟 writer가 같은 캐릭터를 **동시에** acquire, 30번 | 매번 하나만 성공 | 라운드마다 성공 1(`min=1 max=1`), `Busy` 합계 210(= 30 × 7) |
| E2 | A가 5.5초 멈춘 사이 B가 얻고 저장, A가 깨어나 저장 | A의 저장 거절, B의 행 불변 | `VersionConflict`, 행 그대로(27.4절) |
| E3 | 같은 `OwnerId`로 두 번 acquire, 낡은 epoch로 저장 | epoch 때문에 거절 | `VersionConflict` (epoch 2는 성공) |
| E4 | 시한만 지남(남이 안 가져감), 주인·epoch·버전은 맞음 | 시한 조건 때문에 거절 | `VersionConflict`, 재acquire(epoch 2) 뒤엔 성공 |
| E5 | 같은 버전으로 저장 둘을 동시에, 20번 | 매번 하나만 성공 | 라운드마다 성공 1, `VersionConflict` 20건 |
| E6 | 저장 성공 뒤 응답 유실 흉내, 새 `RequestId`로 재시도 | 영구 충돌 | `VersionConflict` ×3. 같은 `RequestId`는 재생해 성공 |

> **한계**: E1과 E5는 DB가 "정확히 한 건만 통과"시키는지만 본다. SQLite는 저장소의 `DatabaseWriteGate`가 프로세스 안에서 DB 접근을 직렬화하므로 **DB 자체의 원자성을 시험한 것은 PostgreSQL 쪽**이다. MySQL은 이 장에서 실행하지 않았다(코드로는 행 잠금이 같은 결과를 줄 것으로 읽을 수 있다. 도출). 또 `E2`의 B 저장은 `hp=0`으로 보냈는데 이 스키마에서 HP 0은 "저장된 적 없음"이기도 해서 값의 의미는 시연의 일부가 아니다. 중요한 것은 맵과 위치가 바뀌지 않은 것이다.

### 실습 3. 단위 테스트로 퇴장·저장 순서 보기 (실행 확인)

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~FieldRuntimeLeaveTests|FullyQualifiedName~FieldWorldSaveScheduleTests|FullyQualifiedName~FieldAdmissionTests"
```

집필 중 결과는 `통과! - 실패: 0, 통과: 6, 건너뜀: 0, 전체: 6`이었다(약 0.3초). 이 장과 관련해 읽을 만한 것은 `FieldRuntimeLeaveTests`의 두 테스트(`진행_중인_주기_저장을_기다린_뒤_최신_버전으로_저장하고_반납한다`, `마지막_저장이_실패해도_lease를_반납한다`)다. 앞의 것은 27.3.6절의 `StateVersion` 순서를, 뒤의 것은 27.3.9절의 "실패해도 반납"을 고정한다. `FakeDbWorkerHandler`는 `VersionConflict`를 낼 수 있게 만든 가짜 DBWorker다(`FakeDbWorkerHandler.cs:68`).

### 실습 4. 서버를 띄워 박동을 눈으로 보기 (도출)

서버 전체를 띄우는 것은 이 장에서 실행하지 않았다. 18장 실습 6(저장이 곧 lease의 박동임을 DB에서 보기)이 같은 관찰을 실행으로 확인했으므로 거기를 따르자. 그 결과를 이 장의 용어로 읽으면 이렇다.

- `StateVersion`이 4~5초마다 1씩 오른다(저장이 일어난다).
- 저장 직후 시한의 남은 시간이 19~20초로 되돌아간다(저장이 연장한다).
- `OwnerEpoch`는 입장하는 동안 변하지 않는다(acquire가 올린다).

도출 질문으로 확인해 보자. 가만히 선 캐릭터의 Field를 `SIGSTOP`처럼 멈추는 방법(Windows에서는 디버거로 중단)으로 20초 넘게 붙잡았다가 풀어 보면 어떻게 되는가. (a) 입장 항목은 15초에 걸려 Gateway에는 영향이 없는데 Field는 자기 정리 루프가 멈춰 있다. (b) 풀리는 순간 정리 루프가 만료된 입장을 걷으며 저장(실패)과 반납을 한다. (c) 그 사이 같은 캐릭터가 다른 Field에 입장했다면 낡은 쪽의 저장이 거절된다. 실제로 해 보지는 않았다.

### 도전 과제

1. **자동 검사 추가**: `DatabaseContractVerification`에 "같은 `OwnerId`, 다른 epoch의 저장 거절" 검사(E3)를 넣어 보라. 낡은 writer와 새 writer의 이름을 같게 하는 것이 요점이다. 넣은 뒤 `OwnerEpoch=@epoch` 조건을 지우고 검사가 실패하는지 확인한 다음 되돌린다.
2. **응답 유실 고치기**: `FieldRuntime.PersistAsync`가 실패했을 때 같은 `PlayerSave`를 같은 `RequestId`로 다시 보내도록 `DbWorkerClient.SaveAsync`에 요청 번호를 받는 오버로드를 만들어 보라. E6의 영구 충돌이 풀리는가? 어떤 새 문제(같은 요청의 무한 재시도, 오래된 저장본 재생)를 만드는가?
3. **되찾기**: 시한이 지난 주인이 `VersionConflict`를 받으면 acquire를 한 번 시도하도록 해 보라. 그 사이 다른 Field가 얻었다면 어떻게 정리할 것인가(27.5.1절)?
4. **시한 검사를 지워 보기**(실험용): `save`의 `LeaseExpiresAtUnixMs>=@now`를 지우고 E4와 E2를 다시 돌려 보라. 어느 실험의 결과가 바뀌는가? 안전은 유지되는가? (끝나면 반드시 되돌린다.)

---

## 27.9 정리와 다음 장 연결

- **두 writer가 생기는 것을 막을 수는 없다. 낡은 쪽의 쓰기를 거절할 수 있을 뿐이다.** 락을 쥐고 있다는 확인과 쓰기는 한 동작이 아니기 때문이다.
- **펜싱 토큰 `OwnerEpoch`는 acquire마다 오르고 쓰는 쪽(DB)이 검사한다.** save의 `WHERE`가 owner·epoch·version·시한을 한 문장 안에서 대조한다.
- **`StateVersion`은 epoch와 다른 문제를 푼다.** 같은 writer 안의 겹친 저장을 막는다. 둘은 대체되지 않는다.
- **판정의 시계는 DB 하나다.** 요청에 시각 필드가 없고, 로컬 시계는 경과 시간에만 쓴다.
- **저장이 곧 lease의 박동이다.** 5초 : 20초(1 : 4)가 일시적 실패를 흡수하고, Gateway → 입장 항목 → writer lease의 시한이 위에서 아래로 짧아지는 고리를 만든다.
- **이 저장소에는 "lease·epoch"라는 이름이 다섯 종류**이고, 낡은 주인을 막는 지점이 서로 다르다. route epoch는 소유권이 아니라 라우팅 일관성이다.
- **정합성은 지켜지지만 낡은 Field가 자기 낡음을 아는 길이 약하다.** 응답 유실은 영구 `VersionConflict`가 되고 `MovementBlocked`는 꺼지지 않으며 되찾는 코드는 없다. NPCServer에는 있는 것이 캐릭터에는 없다. 실험으로 DB가 아니라 Field가 문제임을 확인했다.

이 장이 풀지 않은 것이 두 가지다. **같은 요청이 두 번 와도 한 번만 반영되는가**(영수증), 그리고 **여러 행을 한꺼번에 바꿀 때 중간에 죽으면 어떻게 되는가**(트랜잭션)다. 이 장의 save 안에 이미 그 장치(영수증 예약, 롤백)가 들어 있지만 설명을 미뤘다. 다음 **28장 트랜잭션·멱등·동시성 제어**가 그것을 다룬다. 영수증이 왜 `RequestId`로 걸리는지, Serializable 격리가 무엇을 막고 무엇을 비용으로 치르는지, 그리고 이 장의 E6(응답 유실)이 28장의 재시도 안전성 이야기의 출발점이다. 29장은 이 장과 28장의 장치들이 실제로 깨졌던 사례(`docs/lessons-learned.md`)를 모아 어떻게 재현하고 검증하는지 본다.

**함께 읽을 문서**: 단일 writer와 일관성, [용어집](../appendix/a-glossary.md), [세션 수명](../part3-entry/ch11-session-lifecycle.md), [겪은 실패와 교훈](../part7-operations/ch36-failures-vs-production.md), [상용과의 거리](../../docs/production-gap.md), [운영 런북](../../docs/operations-runbook.md).

앞뒤 장: [18장 맵 전이·채널 변경·퇴장과 저장](../part4-field/ch18-transition-leave-save.md), [9장 Redis 계정 lease](../part3-entry/ch09-redis-ticket.md), [17장 NPC](../part4-field/ch17-npc.md), [28장 트랜잭션·멱등·동시성 제어](ch28-transaction-idempotency.md), [29장 동시성 버그 사례와 검증](ch29-concurrency-bugs.md).

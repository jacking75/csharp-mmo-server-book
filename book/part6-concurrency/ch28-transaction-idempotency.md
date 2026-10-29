# 28장 트랜잭션·멱등·동시성 제어

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 "쓰기"라는 동작 하나를 끝까지 안전하게 만드는 법을 다룬다. 27장이 **누가 쓸 수 있는가**(소유권과 펜싱)를 정했다면, 이 장은 **쓰는 동작 자체가 중간에 끊기거나, 두 번 실행되거나, 동시에 겹쳐도 왜 한 번만 온전히 반영되는가**를 코드와 실험으로 확인한다. 이 부에서 가장 오래 머무를 장이다.

**먼저 알고 오면 좋은 것**: SQL의 `INSERT`·`UPDATE`·`SELECT`, 8장의 영수증 소개([8.3.8절](../part3-entry/ch08-world-character.md)), 21장의 구매 트랜잭션([21.3.7절](../part5-content/ch21-items-shop.md)). 트랜잭션이라는 말이 처음이면 28.2.1절부터 읽으면 된다. 27장([단일 writer와 lease·epoch](ch27-single-writer-lease-epoch.md))은 이 장과 짝이다. 서로 넘나들며 읽어도 좋다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 골드가 빠지고 아이템이 들어오는 두 변경이 왜 "둘 다 되거나 둘 다 안 되는" 한 덩어리가 되는지, 그 경계가 코드의 어디서 시작하고 끝나는지.
2. 응답이 사라져 같은 요청이 두 번 와도 한 번만 반영되는 이유, 그리고 영수증이 **막지 못하는** 경우.
3. 같은 캐릭터에 요청 여럿이 겹칠 때 DB가 어떻게 줄을 세우는지, MySQL·PostgreSQL·SQLite가 그 충돌을 서로 어떤 오류로 알려 주는지, 이 저장소가 그 오류를 어떻게 다루는지.
4. 이 저장소가 학습용으로 단순화했거나 빠뜨린 곳(격리 수준에 기대는 곳, 재시도 한계, 제약 공백)과 상용이라면 더 할 일.

---

## 28.1 이 장에서 풀 문제

돈이나 아이템이 오가는 코드에서 사고는 세 가지 모양으로 온다. 이름이 다르고 막는 장치도 다르다.

| 사고 | 게임에서 보이는 모습 | 이름 | 막는 장치 | 이 장의 절 |
| --- | --- | --- | --- | --- |
| **반쯤 끝난 일** | 골드는 빠졌는데 아이템이 안 들어온다. 서버가 그 사이에 죽었다 | 원자성 | 트랜잭션(커밋 전 전부 롤백) | 28.3, 28.6 |
| **두 번 끝난 일** | 응답이 사라져 사용자가 다시 눌렀는데 골드가 두 번 빠진다 | 멱등 | 영수증(요청 키 + 지문 + 응답 저장) | 28.3.3~28.3.5 |
| **겹친 일** | 같은 골드를 두 요청이 동시에 읽고 각자 써서 한 요청이 사라진다 | 격리 | 격리 수준, `FOR UPDATE`, 조건부 UPDATE, 버전 | 28.4 |

"트랜잭션을 쓰면 다 안전하다"는 흔한 오해다. 트랜잭션은 첫째 줄만 막는다. 둘째 줄(재시도)은 요청에 이름표를 붙여야 막히고, 셋째 줄(동시 실행)은 읽는 방식과 격리 수준까지 맞아야 막힌다. 그리고 마지막에는 위 장치가 모두 뚫려도 **DB 제약**이 한 번 더 받는다. 이 저장소의 방어는 이렇게 네 겹이고(28.2.4절), 겹마다 잡는 실수가 다르다.

> **앞 장 요약 (8·19·21·22·23장)**: 8장은 캐릭터 생성 한 건이 일곱 개 표에 걸친 한 트랜잭션이고 영수증이 응답을 보관한다는 것을 보였다. 19장은 NPC 처치 보상(경험치·골드·아이템·퀘스트 진행도)을 한 트랜잭션에 묶는 이유를, 21장은 구매 트랜잭션과 복제가 생기는 여섯 경로를, 22장은 거래 정산의 한 트랜잭션을, 23장은 기획 데이터를 반영하는 import가 **일부러 트랜잭션을 나눈** 이유를 다뤘다. 이 장은 그 장들에서 조각으로 나온 것을 한곳에 모아 같은 틀로 다시 읽고, 세 DB에서 실제로 돌려 본다.

> **27장과의 분담.** 27장은 "이 캐릭터를 지금 쓸 수 있는 프로세스가 누구인가"를 다룬다. lease와 `OwnerEpoch`가 낡은 writer를 막는 방식이다. 이 장은 **쓸 자격이 있는 요청이 쓰는 순간**을 다룬다. 같은 `UPDATE` 문 안에 owner·epoch 조건과 버전 조건이 함께 있어 두 장이 맞닿지만, 이 장은 epoch의 의미를 다시 풀지 않고 27장으로 링크한다.

### 28.1.1 이 장의 약속: 실행 확인과 도출을 구분한다

6부의 다른 장과 같은 규칙이다. 숫자와 결과에는 출처를 붙인다.

- **[직접 실행]**: 이 장을 쓰면서 실제로 돌려 얻은 출력이다. 검증 환경은 Windows 11, .NET SDK 10.0.400, SQLite(`Microsoft.Data.Sqlite`), MySQL 8.0.42(로컬 설치본, 집필용 데이터 디렉터리와 임의 포트), PostgreSQL 18.6(무설치판, 집필용 데이터 디렉터리와 임의 포트)다. 날짜는 2026-10-22다.
- **[도출]**: 코드나 문서를 읽고 추론한 것이다. 돌려 보지 않았다.
- 동시성 실험의 숫자(재시도 횟수, 실패 건수)는 **실행마다 달라진다.** 같은 실험을 여러 번 돌려 범위로 적거나, 한 번의 출력임을 밝힌다. 달라지지 않는 것은 "정합성이 깨졌는가"의 답이다.

---

## 28.2 큰 그림

### 28.2.1 트랜잭션을 처음 만나는 사람을 위한 4줄

트랜잭션은 여러 SQL 문을 **하나의 일**로 묶는 장치다. `BEGIN`으로 열고 `COMMIT`으로 확정하거나 `ROLLBACK`으로 전부 취소한다. 네 가지 성질을 줄여서 ACID라 부른다.

| 성질 | 뜻 | 게임 서버에서의 모습 | 이 저장소에서 누가 지키나 |
| --- | --- | --- | --- |
| **A**tomicity 원자성 | 전부 반영되거나 전부 없던 일이 된다 | 골드 차감과 아이템 지급이 함께 사라지거나 함께 남는다 | DB의 트랜잭션 + 코드가 한 트랜잭션에 묶는 일 |
| **C**onsistency 일관성 | 규칙(제약)을 어기는 상태로는 못 간다 | 닉네임 중복, 없는 캐릭터를 가리키는 아이템 | DB 제약(`UNIQUE`·`FK`·`CHECK`) + 코드의 검사. 코드가 안 하는 규칙은 DB가 모른다(28.5절) |
| **I**solation 격리 | 동시에 도는 트랜잭션이 서로의 중간 상태를 못 본다 | 같은 골드를 읽는 두 구매 | 격리 수준, 잠금, 조건부 UPDATE |
| **D**urability 지속성 | 커밋된 것은 서버가 죽어도 남는다 | 커밋된 보상은 재기동 뒤에도 있다 | DB의 로그(WAL·redo log)가 약속한다. 이 저장소의 코드가 따로 하는 일은 없다 |

이 장에서 코드가 직접 다루는 것은 A·C·I이고, D는 DB 제품이 약속한다. 단, **"DB가 지속성을 약속한다"가 "내 요청이 커밋됐는지 안다"는 뜻은 아니다.** 커밋이 끝난 뒤 응답이 사라지면 클라이언트는 결과를 모른다. 이 간극을 메우는 것이 멱등이다.

**멱등(idempotent)**은 "같은 요청을 몇 번 보내도 한 번 보낸 것과 결과가 같다"는 성질이다. 네트워크는 응답을 잃을 수 있어서 재시도는 피할 수 없고, 재시도가 안전하려면 서버가 "이 요청은 이미 했다"를 기억해야 한다. 그 기억 장치가 영수증이다.

### 28.2.2 게임 서버에서 트랜잭션이 필요한 전형적인 사건

한 트랜잭션에 묶인 변경이 많을수록 "중간에 끊기면"의 피해가 크다. 이 저장소의 다섯 사건을 같은 눈으로 나란히 놓으면 다음과 같다.

| 사건 | 한 트랜잭션에 묶인 변경 | 코드 | 상세 |
| --- | --- | --- | --- |
| NPC 처치 보상 | 경험치·레벨, 골드, 아이템 행, 퀘스트 진행도, 새 스킬, 파티원 경험치, 영수증 | `CombatRepository.RewardAttemptAsync` | 19장 |
| 상점 구매·판매 | 골드, 아이템 행(INSERT 또는 `Status` 변경), 영수증 | `EconomyRepository.ShopAttemptAsync` | 21장 |
| 거래 정산 | 두 캐릭터의 골드, 아이템 소유자, 영수증 | `EconomyRepository.TradeSettleAttemptAsync` | 22장 |
| 퀘스트 완료 | 완료 표시, 보상 아이템, 경험치·골드, 스킬 습득, 영수증 | `QuestRepository.CompleteAttemptAsync` | 22장 |
| 캐릭터 생성 | `Character`·`CharacterItem`·`CharacterEquipment` 등 일곱 개 표, 영수증 | `CharacterRepository.CreateAttemptAsync` | 8장 |

반대로 **일부러 트랜잭션을 나눈** 곳도 있다. 23장의 데이터 import는 Master DB와 월드 DB마다 따로 커밋한다. 서로 다른 DB 사이에는 트랜잭션을 걸 수 없기 때문이다(28.3.13절).

### 28.2.3 표준 형태: 한 장짜리 지도

위 사건들은 모두 같은 틀로 짜여 있다. 아래 그림은 상점 구매(`ShopAttemptAsync`)의 실제 순서를 따라 단계마다 "무엇을 지키는가"와 "여기서 실패하면 어떻게 되는가"를 적었다.

![표준 트랜잭션의 단계: 입력 검증, BEGIN, 영수증 조회, 영수증 예약, DB 시각, 소유권 확인, 본체, 영수증 완료, COMMIT, 커밋 뒤 로그](../images/ch28-transaction-steps.svg)

그림에서 짚을 것이 둘 있다.

- **순서가 "lease 확인 → 영수증 선점"이 아니다.** 실제 코드는 영수증 조회와 예약이 **먼저**고 소유권(lease) 확인이 그 뒤다. 이 순서의 결과를 28.3.3절과 28.6.7절에서 본다.
- **보라색 단계는 전부 트랜잭션 안이다.** 단계 8(`COMMIT`) 전에 예외가 나면 영수증 예약까지 포함해 전부 취소된다. 단계 0(입력 검증, Master DB 읽기)과 단계 9(로그·랭킹)는 밖에 있다. 정적 자료를 밖에서 읽는 이유는 트랜잭션을 짧게 하려는 것이고, 로그를 안 넣는 이유는 롤백된 일이 기록에 남지 않게 하려는 것이다.

### 28.2.4 네 겹의 방어

![네 겹의 방어: 영수증, 트랜잭션과 격리·잠금, 조건부 UPDATE와 버전, 제약. 겹마다 잡는 것과 못 잡는 것, 이 장에서 확인한 사례](../images/ch28-defense-layers.svg)

이 표를 이 장 전체의 목차로 삼아도 좋다. 바깥 겹이 못 잡는 것을 안쪽 겹이 받는다. 어느 겹도 혼자서는 충분하지 않다. 예를 들어 영수증은 "같은 키"만 알아보므로 사용자가 새 `CommandId`로 다시 누르는 것은 못 막고, 그 경우는 2겹(격리)이 골드 잔액으로 막는다. 격리가 막지 못하는 "낡은 사본이 늦게 쓰는" 경우는 3겹이, 코드가 놓친 규칙 위반은 4겹이 받는다.

### 28.2.5 한 요청의 일생

정상 경로, 응답 유실, 재전송을 한 장으로 겹쳐 보자. 아래 시퀀스는 21장의 같은 그림보다 한 단계 안쪽, 영수증 행의 상태에 초점을 둔다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant D as DBWorker
  participant DB as DB (OperationReceipt, Character)
  C->>D: 구매 요청 (CommandId=X, 지문 H)
  D->>DB: BEGIN
  D->>DB: 영수증 X 조회 → 없음
  D->>DB: 영수증 X 예약 INSERT
  D->>DB: 소유권 확인 · 골드 차감 · 아이템 INSERT
  D->>DB: 영수증 X 완료(응답 JSON 저장)
  D->>DB: COMMIT
  D--xC: 응답이 네트워크에서 사라짐
  Note over C: 사용자는 결과를 모른다. 재시도 버튼
  C->>D: 같은 요청 (CommandId=X, 지문 H)
  D->>DB: BEGIN
  D->>DB: 영수증 X 조회 → 있음, 지문 같음
  D-->>C: 저장해 둔 응답 재생 (본체는 실행하지 않는다)
```

세 번째 줄의 "있음, 지문 같음"이 이 장의 두 번째 절반이다. 첫 번째 절반(2번~7번)이 원자성이고, 둘이 합쳐져 "재시도가 안전하다"가 된다. 8.3.9절의 문장을 빌리면 **재시도의 안전성은 원자성 + 멱등에서 나온다.**

### 28.2.6 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **트랜잭션** | 여러 문을 한 일로 묶는 단위. 커밋하거나 롤백한다 | `dialect.BeginWriteTransactionAsync` |
| **영수증** (`OperationReceipt`) | 요청 키(`RequestId`)·종류·지문·응답을 보관한 행. 멱등의 기억 장치 | Game DB (28.3.2절) |
| **요청 지문** (`PayloadHash`) | 요청 객체를 JSON으로 만들어 SHA-256 한 값. "같은 키가 정말 같은 내용인가"를 가린다 | `Hash(request)` |
| **격리 수준** | 동시에 도는 트랜잭션이 서로 얼마나 보이는가의 약속(READ COMMITTED·REPEATABLE READ·SERIALIZABLE) | DB 설정, 이 저장소는 SERIALIZABLE |
| **`FOR UPDATE`** | 읽으면서 그 행을 쓸 사람으로 잠그는 SELECT. 뒤에 온 트랜잭션은 기다린다 | `OwnedGoldAsync` 등 |
| **갱신 손실** (lost update) | 둘이 같은 값을 읽고 각자 써서 한쪽 변경이 조용히 사라지는 것 | 28.4.2절 |
| **낙관적 vs 비관적 잠금** | 충돌이 드물다고 보고 쓸 때 검사하는 방식(버전 조건) vs 충돌이 잦다고 보고 읽을 때 잠그는 방식 | 28.4.3절 |
| **교착** (deadlock) | 서로가 쥔 잠금을 기다려 영원히 못 가는 상태. DB가 한쪽을 희생시켜 푼다 | 28.4.4절 |
| **직렬화 실패** | PostgreSQL이 "순서대로 실행한 것과 다른 결과가 나온다"며 한쪽을 중단시키는 오류(`40001`) | 28.4절 |
| **최후 방어선** | 코드의 검사가 다 뚫려도 DB 제약이 마지막으로 거절한다는 뜻 | `UNIQUE`·`FK`·`CHECK` |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다.

---
## 28.3 코드 따라가기

### 28.3.1 트랜잭션을 여는 한 곳: `BeginWriteTransactionAsync`

DBWorker의 모든 쓰기 트랜잭션은 한 함수를 거쳐 열린다. 저장소 코드가 `connection.BeginTransaction`을 직접 부르는 곳은 없다.

```csharp
    public virtual Task<DbTransaction> BeginWriteTransactionAsync(DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        return connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).AsTask();
    }
```
*`SharedPersistence/DatabaseDialect.cs:22-26`*


기본값이 **Serializable**이다. 골드를 읽고 차감하거나 아이템 소유권을 옮기는 "읽고 나서 쓰는" 묶음에서 갱신 손실을 막으려는 선택이고, 비용은 충돌 오류와 재시도가 늘어나는 것이다([`single-writer-and-consistency.md`](ch27-single-writer-lease-epoch.md)가 같은 이유를 적는다). 이 저장소의 많은 경로가 이 한 줄에 **기대고 있다**는 것이 이 장의 큰 발견이고, 28.4.6절에서 이 줄을 낮췄을 때 무엇이 깨지는지 직접 본다.

SQLite 방언만 이 함수를 덮어쓴다.

```csharp
    public override Task<DbTransaction> BeginWriteTransactionAsync(DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (connection is not SqliteConnection sqliteConnection)
        {
            throw new ArgumentException("Sqlite 연결이 필요하다.", nameof(connection));
        }

        return Task.FromResult<DbTransaction>(sqliteConnection.BeginTransaction(deferred: false));
    }
```
*`SharedPersistence/SqliteDatabaseDialect.cs:13-23`*


`BeginTransaction(deferred: false)`는 첫 읽기가 아니라 **`BEGIN`을 하는 순간** 쓰기 잠금을 잡는다(이 환경에서 간접 확인: 계약 검사가 한 연결이 쓰기 트랜잭션을 쥔 동안 두 번째 `BEGIN`이 곧바로 `SQLITE_BUSY`로 실패하는 것을 시험한다). SQLite는 파일 하나에 쓰는 사람이 하나뿐이라 이것이 가장 단순한 직렬화다.

여기에 프로세스 안 게이트가 하나 더 있다.

```csharp
    private static readonly SemaphoreSlim SqliteGate = new(1, 1);

    public static async Task<IDisposable> EnterAsync(DatabaseProvider provider, CancellationToken cancellationToken = default)
    {
        if (provider != DatabaseProvider.Sqlite)
        {
            return EmptyLease.Instance;
        }

        await SqliteGate.WaitAsync(cancellationToken);
        return new SqliteLease();
    }
```
*`SharedPersistence/DatabaseWriteGate.cs:5-16`*


`provider != Sqlite`이면 빈 lease를 돌려주고, SQLite일 때만 `SemaphoreSlim(1, 1)` 하나를 쥔다. 쓰기 메서드는 모두 맨 앞에서 `using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token)`을 부른다. SQLite에서는 한 프로세스의 쓰기가 줄을 서고, MySQL·PostgreSQL에서는 아무 일도 하지 않는다. 게이트가 없으면 같은 프로세스의 두 요청이 `SQLITE_BUSY`를 서로에게 던진다. 이 게이트 덕에 **SQLite에서는 동시성 경쟁이 거의 일어나지 않고**, 그래서 SQLite만으로는 이 장의 문제들을 재현할 수 없다. 상용은 MySQL·PostgreSQL이므로 28.4절의 실험은 세 DB에서 돌렸다.

> **트랜잭션 변수의 수명.** 쓰기 메서드는 `await using var transaction = ...`으로 트랜잭션을 연다. 블록을 빠져나가면 `Dispose`가 커밋되지 않은 트랜잭션을 롤백한다. 코드에는 `await transaction.RollbackAsync(token); return Fail(...)`처럼 롤백을 명시한 곳도 있고, `if (existing is not null) return existing;`처럼 그냥 반환하는 곳도 있다. 둘 다 결과는 롤백이다. 명시는 의도를 읽히려는 것이다.

### 28.3.2 영수증 표

영수증은 평범한 한 표다.

```sql
CREATE TABLE OperationReceipt (
    RequestId TEXT NOT NULL PRIMARY KEY CHECK (length(RequestId) = 32),
    Operation TEXT NOT NULL CHECK (length(Operation) <= 32),
    PayloadHash TEXT NOT NULL CHECK (length(PayloadHash) = 64),
    ResponseJson TEXT NOT NULL,
    CompletedAtUnixMs INTEGER NOT NULL
);
```
*`database/migrations/sqlite/game/0001_baseline.sql:51-57`*


MySQL 쪽은 한 줄로 쓰여 있고 같은 열이다(`RequestId CHAR(32)`, `ResponseJson LONGTEXT`).

```sql
CREATE TABLE OperationReceipt (RequestId CHAR(32) NOT NULL PRIMARY KEY, Operation VARCHAR(32) NOT NULL, PayloadHash CHAR(64) NOT NULL, ResponseJson LONGTEXT NOT NULL, CompletedAtUnixMs BIGINT NOT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
```
*`database/migrations/mysql/game/0001_baseline.sql:5-5`*


열마다 이유가 있다.

- **`RequestId`가 기본키다.** 32자 16진수 GUID(`"N"` 형식)이고, 코드가 `Guid.TryParseExact(id, "N", out _)`로 형식을 검사한 뒤에야 쓴다(`ValidRequestId`·`ValidId`). 이 기본키가 28.4.1절에서 보듯 **같은 키의 동시 요청을 가르는 심판**이다.
- **`Operation`은 명령 종류 문자열**이다(`"shop"`, `"mail-claim"`, `"combat-reward"` 등). 같은 키를 다른 종류의 명령에 재사용하면 충돌로 거절된다(28.3.4절, 실측).
- **`PayloadHash`는 요청 지문**이다. SHA-256 16진수 64자다(28.3.5절).
- **`ResponseJson`은 완료 응답**이다. 예약만 된 행은 빈 문자열이다.
- **`CompletedAtUnixMs`는 완료 시각**이고 정리 작업이 이 열로 오래된 행을 찾는다. 그래서 색인이 따로 있다.

```sql
CREATE INDEX IX_OperationReceipt_CompletedAt ON OperationReceipt (CompletedAtUnixMs);
```
*`database/migrations/mysql/game/0010_operation_receipt_retention.sql:6-6`*


영수증 표는 어느 표와도 외래 키로 이어지지 않는다(8장). 변경과 영수증이 **같은 트랜잭션**에 있다는 사실만이 둘을 묶는다. 이 구조의 결과는 28.6.3절에서 확인한다.

> **문서와 다른 곳.** [`docs/single-writer-and-consistency.md`](ch27-single-writer-lease-epoch.md)는 영수증이 `(종류, RequestId)`를 키로 한다고 적지만(21장도 지적했다) 실제 기본키는 `RequestId` 하나다. 종류는 평범한 열이고 같은 `RequestId`가 다른 종류로 오면 충돌이다. 같은 GUID가 두 종류의 명령에 쓰일 수 없다는 뜻이므로, 키를 만드는 쪽은 명령마다 새 GUID를 써야 한다.

### 28.3.3 표준 형태를 한 함수로 읽는다: `ShopAttemptAsync`

그림의 단계를 실제 코드에서 하나씩 찾아보자. 가장 짧고 모든 단계가 있는 상점 구매를 고른다. 입력 검사와 `List` 분기는 21장이 다뤘으므로 트랜잭션이 시작되는 줄부터 읽는다.

```csharp
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<ShopResultData>(connection, transaction, request.CommandId, "shop", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "shop", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.Unavailable, request.CommandId); }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var gold = await OwnedGoldAsync(connection, transaction, request.CharacterId, request.OwnerId, request.OwnerEpoch, now, token);
            if (gold is null) { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.Unavailable, request.CommandId); }

            var result = (ShopCommand)request.Command == ShopCommand.Buy
                ? await BuyAsync(connection, transaction, request, gold.Value, token)
                : await SellAsync(connection, transaction, request, gold.Value, token);
            if (result.Result != 0) { await transaction.RollbackAsync(token); return result; }

            await CompleteReceiptAsync(connection, transaction, request.CommandId, result, token);
            await transaction.CommitAsync(token);
```
*`DBWorkerServer/EconomyRepository.cs:74-93`*


- **74~76행의 순서.** 게이트(SQLite 전용)를 먼저 쥐고, 연결을 열고, 트랜잭션을 연다. 게이트가 가장 먼저라서 트랜잭션이 열린 채 게이트를 기다리는 일이 없다. [도출]
- **77행 `Hash(request)`**: 요청 지문. 아래 28.3.5절.
- **78~79행**: 영수증이 이미 있으면 `existing`을 **그대로 반환**한다. 변경은 하지 않았으므로 `using`이 풀리며 트랜잭션은 롤백된다. 이것이 "재생"이다.
- **80~81행**: 영수증이 없으면 예약한다. 예약에 실패하면(같은 키가 이미 있음) 롤백하고 `Unavailable`로 답하고, 바깥의 재시도 루프가 다시 부른다.
- **83행**: `now`를 앱 서버 시계가 아니라 **DB의 시계**에서 읽는다. lease 만료 판정이 이 값을 쓴다(27장).
- **84~85행**: `OwnedGoldAsync`가 캐릭터의 골드를 읽으면서 owner·epoch·만료를 함께 확인한다. 이 질의가 `FOR UPDATE`다(28.3.6절). 확인이 실패하면(`gold is null`) 롤백하고 `Unavailable`.
- **87~90행**: 본체. `result.Result != 0`이면 **롤백하고 반환**한다. 이때 예약한 영수증도 같은 트랜잭션이므로 함께 사라진다. 실패는 기억되지 않는다.
- **92~93행**: 영수증에 응답을 저장하고 커밋한다. **응답 저장과 변경이 같은 커밋에 실린다.**

이 아래 94~100행은 커밋 **뒤**에 게임 로그를 큐에 넣는 코드고(28.3.8절), 102~103행은 예외를 `FailFromDatabase`로 번역한다(28.3.7절).

**왜 조회(2)와 예약(3)이 따로 있는가.** 조회만 하면 같은 키 두 요청이 모두 "없음"을 보고 둘 다 본체를 실행한다. 예약(INSERT)만 하면(중복키면 "이미 한 일"로 간주하면) 응답을 재생할 수 없다. 응답은 첫 요청이 커밋하고 나서야 존재하기 때문이다. 그래서 **먼저 읽고 없으면 넣는다.** 이 읽기-후-쓰기 구조는 격리 수준에 따라 동시 경쟁에서 전혀 다른 오류가 되는데(28.4.1절), 읽기와 쓰기 사이의 틈을 기본키와 격리가 함께 메운다.

**왜 영수증 확인이 소유권 확인보다 앞인가.** 이것을 설명하는 주석은 없다. 코드에서 읽히는 결과는 둘이다. 재생이면 소유권을 볼 필요 없이 곧장 응답한다. 그리고 lease를 잃은 뒤에 같은 옛 요청이 와도 **저장해 둔 응답을 돌려준다**(변경은 없으니 안전하다). 이 순서를 실험으로 확인했다(28.6.7절).

### 28.3.4 영수증 세 함수

조회·예약·완료가 한 묶음이다. 모든 저장소(`Character`, `Combat`, `Economy`, `Quest`, `Gm`)에 거의 같은 세 함수가 복사되어 있다. 여기서는 `EconomyRepository`의 것을 읽는다.

```csharp
    private async Task<CharacterServiceResponse<T>?> ReceiptAsync<T>(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        await using var command = Command(c, t, "SELECT Operation,PayloadHash,ResponseJson FROM OperationReceipt WHERE RequestId=@id");
        Add(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        if (reader.GetString(0) != operation || reader.GetString(1) != hash) return Fail<T>(EconomyResult.RequestConflict, id);
        return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(reader.GetString(2));
    }

    private async Task<bool> ReserveReceiptAsync(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        try
        {
            await ExecuteAsync(c, t, "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs) VALUES (@id,@operation,@hash,@empty,0)", token,
                ("@id", id), ("@operation", operation), ("@hash", hash), ("@empty", string.Empty));
            return true;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            _logger.LogWarning(exception, "[EconomyRepository.ReserveReceipt] 같은 CommandId가 이미 진행 중이다. Operation: {Operation}", operation);
            return false;
        }
    }

    private Task CompleteReceiptAsync<T>(DbConnection c, DbTransaction t, string id, CharacterServiceResponse<T> response, CancellationToken token)
        => ExecuteAsync(c, t, "UPDATE OperationReceipt SET ResponseJson=@json,CompletedAtUnixMs=@time WHERE RequestId=@id", token,
            ("@id", id), ("@json", JsonSerializer.Serialize(response)), ("@time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
```
*`DBWorkerServer/EconomyRepository.cs:455-482`*


- **`ReceiptAsync`**: 같은 `RequestId` 행을 읽는다. 없으면 `null`이다. 있는데 **종류나 지문이 다르면 `RequestConflict`**를 돌려준다. 둘 다 같으면 저장해 둔 `ResponseJson`을 되살린다.
- **`ReserveReceiptAsync`**: 빈 응답과 완료 시각 0으로 행을 넣는다. 기본키 위반이면(`DuplicateKey`) `false`다.
- **`CompleteReceiptAsync`**: 본체가 끝난 뒤 응답 JSON과 완료 시각을 채운다. `CompletedAtUnixMs`가 **앱 서버 시계**(`DateTimeOffset.UtcNow`)라는 점에 주의하자. lease 판정이 DB 시계를 쓰는 것과 다르다. 정리 작업의 기준도 앱 시계(`time.GetUtcNow()`)라 둘이 서로 맞으므로 지금은 해가 없다.

세 함수가 만드는 판정을 한 장으로 그리면 아래 사다리다. 요청은 위에서부터 이 판정을 한 번 거친다.

![영수증 판정 사다리: 행이 있는가, 종류와 지문이 같은가, 예약 INSERT, 본체와 커밋, 충돌 시 재시도, 검사 실패 시 롤백](../images/ch28-receipt-ladder.svg)

**"예약"은 영속 상태가 아니라 잠금이다.** 예약 행은 같은 트랜잭션이 완료까지 시킨 뒤에야 커밋된다. 따라서 **응답이 빈 행이 커밋된 채로 남는 일은 없다.** 다른 트랜잭션은 예약 행을 보지 못한다(격리). 그 행의 주인이 커밋하기를 기다리거나, 충돌 오류를 받는다. 문서에 "예약 중인 영수증은 경쟁 요청을 막고"라고 쓰인 것은 이 뜻이다. 별도의 "진행 중" 상태가 DB에 저장되지는 않는다. 영수증 행의 일생은 이렇다.

```mermaid
stateDiagram-v2
  [*] --> 없음
  없음 --> 예약: INSERT (트랜잭션 안, 남에게 안 보임)
  예약 --> 없음: ROLLBACK (검사 실패·예외·충돌)
  예약 --> 완료: UPDATE 응답 저장 + COMMIT
  완료 --> 완료: 같은 키 재전송 → 재생 (행은 변하지 않는다)
  완료 --> 충돌응답: 같은 키, 다른 지문·종류
  완료 --> 없음: 정리 작업이 보관 기간 뒤 삭제
  충돌응답 --> 완료: 행은 그대로
```

`예약`에서 `없음`으로 돌아가는 화살표가 이 설계의 중요한 절반이다. **실패한 요청은 영수증을 남기지 않는다.** 그래서 골드가 모자라 실패한 요청을 골드를 채운 뒤 같은 키로 다시 보내면 새로 판정된다(28.6.2절, 실측). 영수증은 "성공한 일"의 기억이지 "시도한 일"의 기억이 아니다.

### 28.3.5 요청 지문: 같은 키가 같은 내용인가

```csharp
    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant();
```
*`DBWorkerServer/EconomyRepository.cs:549-549`*


지문은 **요청 객체 전체를 JSON으로 직렬화해 SHA-256을 한 값**이다. 상점 요청에는 `CommandId`뿐 아니라 `CharacterId`, `OwnerId`, `OwnerEpoch`, `Command`, `ItemCode`, `CharacterItemId`, `Quantity`, `ServiceId`가 모두 들어간다. 그래서 같은 키로 아이템 코드만 바꾸면 지문이 달라져 `RequestConflict`가 된다(실측: 2101로 바꾼 요청은 12, 곧 `RequestConflict`). 이것이 "같은 키, 다른 내용 = 충돌"이다. 클라이언트 버그나 공격자가 같은 키로 다른 일을 시키려는 것을 거절한다.

지문 설계에서 알아 둘 것이 셋이다.

1. **`OwnerId`와 `OwnerEpoch`가 지문에 들어 있다.** 클라이언트가 응답을 못 받은 채 재입장하면 `OwnerId`·`OwnerEpoch`가 새 값이 되어 같은 `CommandId`가 `RequestConflict`가 된다(21.5.2절이 실험으로 보였다). 중복 반영은 없으니 안전한 쪽으로 틀리지만, 재생이 안 되어 사용자가 직접 확인해야 한다.
2. **지문이 DTO의 모양에 묶여 있다.** 직렬화는 속성 선언 순서를 따르므로 같은 코드끼리는 같은 값이 나온다. 그러나 요청 DTO에 속성이 하나 추가된 새 버전이 배포되는 동안에는 **같은 요청의 재전송이 옛 버전이 만든 지문과 어긋난다.** 롤링 배포 중에 재시도가 걸린 요청이 `RequestConflict`를 받는 모양이다. [도출] 돌려 보지 않았고 영수증 보관 기간(14일) 안에 DTO를 바꾸면 늘 따르는 위험이다. 지문에 넣을 필드를 DTO와 분리해 고정하는 것이 상용의 방식이다(28.7.1절).
3. **지문이 같아도 응답이 최신은 아니다.** 재생되는 것은 **저장 당시의 응답**이다. 구매 뒤에 골드가 바뀌어도 재생 응답의 `Gold`는 구매 직후 값이다(실측, 28.6.7절).

### 28.3.6 변경 본체: 값을 읽고 쓰는 두 가지 방식

본체에서 상태를 바꾸는 방식은 두 가지다. 어느 쪽을 쓰느냐가 "격리 수준에 기대는가"를 가른다.

**(가) 읽은 값에서 계산해 절대값을 쓴다.** 구매의 골드가 그렇다.

```csharp
        var cost = (long)price * request.Quantity;
        if (gold < cost) return Fail<ShopResultData>(EconomyResult.NotEnoughGold, request.CommandId);

        var owned = Convert.ToInt32(await ScalarAsync(connection, transaction,
            "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", request.CharacterId)));
        var slots = (request.Quantity + maxStack - 1) / maxStack;
        if (owned + slots > options.InventoryCapacity) return Fail<ShopResultData>(EconomyResult.InventoryFull, request.CommandId);

        for (var remaining = request.Quantity; remaining > 0;)
        {
            var quantity = Math.Min(remaining, maxStack);
            await ExecuteAsync(connection, transaction, "INSERT INTO CharacterItem (CharacterId,Code,Quantity) VALUES (@id,@code,@quantity)", token,
                ("@id", request.CharacterId), ("@code", request.ItemCode), ("@quantity", quantity));
            remaining -= quantity;
        }

        var left = gold - cost;
        await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
            ("@gold", left), ("@id", request.CharacterId));
        return Ok(new ShopResultData { Gold = left, ItemCode = request.ItemCode, Quantity = request.Quantity }, request.CommandId);
```
*`DBWorkerServer/EconomyRepository.cs:117-136`*


`left = gold - cost`를 계산하고 `UPDATE Character SET Gold=@gold`로 **절대값**을 쓴다. `gold`는 그 앞에서 `OwnedGoldAsync`가 읽은 값이다. 읽기와 쓰기 사이에 다른 트랜잭션이 골드를 바꾸면 이 절대값이 그 변경을 지운다(갱신 손실). 이를 막는 장치가 `OwnedGoldAsync`의 `FOR UPDATE`와 Serializable이다.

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


세 가지가 한 질의에 있다. `Character`와 `CharacterRuntime`을 조인해 (1) 캐릭터가 지워지지 않았고, (2) 요청의 `OwnerId`·`OwnerEpoch`가 현재 lease와 같고 만료 전이며(27장의 펜싱), (3) 마지막에 `FOR UPDATE`를 붙여 **읽는 동시에 행을 잠근다.** SQLite는 문법이 없어 빈 문자열이다(게이트가 대신 줄을 세운다). 이 질의가 행을 돌려주지 않으면 `null`이고 호출자는 롤백한다.

**(나) 조건부 UPDATE로 한 문장 안에서 검사하고 쓴다.** 우편 수령이 그렇다.

```csharp
            // 수령 표시를 조건부로 건다. 두 요청이 같은 우편을 동시에 열어도 여기서 하나만 통과한다.
            var claimed = await ExecuteAsync(connection, transaction, "UPDATE Mail SET ClaimedAtUnixMs=@now WHERE MailId=@mail AND ClaimedAtUnixMs=0", token,
                ("@now", now), ("@mail", request.MailId));
            if (claimed != 1) { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.AlreadyClaimed, request.CommandId); }

            var left = gold.Value + mailGold;
            await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
                ("@gold", left), ("@id", request.CharacterId));
```
*`DBWorkerServer/EconomyRepository.cs:312-319`*


`WHERE MailId=@mail AND ClaimedAtUnixMs=0`이 검사와 쓰기를 **한 문장**으로 묶는다. 이미 수령한 우편이면 영향 행 수가 0이라 `claimed != 1`이고 `AlreadyClaimed`로 롤백한다. 두 요청이 같은 우편을 동시에 열어도 한쪽만 영향 행 1을 받는다. 이 방식은 격리 수준에 덜 기댄다. DB가 한 문장 안에서 원자적으로 검사하기 때문이다. 퀘스트 완료도 같은 모양이다.

```csharp
            var completed = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterQuest SET Status=2,CompletedAtUnixMs=@now WHERE CharacterId=@id AND QuestId=@quest AND Status=1", token,
                ("@now", now), ("@id", request.CharacterId), ("@quest", request.QuestId));
            if (completed != 1) { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.NotCompletable, request.CommandId); }
```
*`DBWorkerServer/QuestRepository.cs:166-169`*


`Status=1`(완료 가능)인 행만 `2`(보상 수령)로 바꾼다. 한 번 바꾸면 다시는 영향 행이 1이 아니다. 장비 변경의 `Version=@version`과 캐릭터 저장의 `StateVersion=@version`(28.3.9절)도 같은 계열이다.

**대안(저장소에 없음).** 골드도 (나)로 쓸 수 있다. 단순화한 예다.

```sql
-- 단순화한 예 (저장소에 없음): 검사와 차감을 한 문장으로
UPDATE Character SET Gold = Gold - @cost WHERE CharacterId = @id AND Gold >= @cost;
-- 영향 행이 0이면 골드 부족
```

이러면 읽기 없이 한 문장으로 끝나고 `FOR UPDATE`에도 격리 수준에도 기대지 않으며, 골드가 음수가 될 길이 닫힌다. 값은 비용이 있다. 응답에 남은 골드를 실으려면 다시 읽어야 하고(MySQL에는 `RETURNING`이 없다), 같은 트랜잭션 안의 다른 검사(가방 용량, 재고)와 순서를 맞춰야 한다. 이 저장소는 "읽고 계산하고 쓴다"는 읽기 쉬운 형태를 택했고 그 값으로 격리 수준과 잠금에 기댄다. 학습용으로는 이해하기 쉽지만 28.4.6절의 실험이 보이듯 **이 선택이 조용히 깨지는 지점이 있다.**

### 28.3.7 재시도와 오류 분류

DB 예외는 한 함수에서 업무 결과로 바뀐다. 같은 코드가 여섯 저장소에 복사되어 있는데(`Character`·`Combat`·`Economy`·`Gm`·`Npc`·`Quest`) 여기서는 `EconomyRepository`의 것을 읽는다.

```csharp
    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)EconomyResult.Unavailable || attempt == 3) return last;
            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20)), token);
        }

        return last!;
    }

    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation, string id = "")
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        _logger.LogError(exception, "[EconomyRepository.{Operation}] DB 예외 Kind: {Kind} CommandId: {CommandId}", operation, kind, id);
        return Fail<T>(EconomyResult.Unavailable, id);
    }
```
*`DBWorkerServer/EconomyRepository.cs:522-543`*


- **`FailFromDatabase`**: 예외를 `dialect.Classify`로 `DatabaseErrorKind`(중복키·외래키 위반·Busy·교착·직렬화 실패·기타)로 분류하고, 로그와 지표(`dbworker.database.errors{kind}`)에 남긴 뒤 **`Unavailable`로 번역**한다.
- **`RetryDatabaseFailureAsync`**: 시도는 **최대 3번**이다. 결과가 `Unavailable`이면 20ms·40ms에 0~20ms의 무작위를 더해 쉬었다 다시 부른다(지수 백오프 + 지터). 세 번째에도 실패면 마지막 결과를 돌려준다.

저장소마다 같은 모양이지만 재시도 조건이 다르다.

| 저장소 | 예외를 번역한 결과 | 재시도하는 결과 |
| --- | --- | --- |
| `EconomyRepository` | 모두 `Unavailable` | `Unavailable` |
| `CharacterRepository`·`CombatRepository`·`GmRepository`·`NpcRepository` | 중복키 → `RequestConflict`, 나머지 → `DatabaseFailure` | `DatabaseFailure` |
| `QuestRepository` | 모두 `Unavailable` | `Unavailable` |

`CharacterRepository`는 중복키를 재시도에서 일부러 뺀다. 그 주석이 이유를 말한다.

```csharp
    /// <summary>DB 예외를 분류해 로그로 남긴다. 중복키는 다시 걸어도 같은 결과이므로 재시도 대상인 DatabaseFailure로 뭉개지 않는다.</summary>
    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation, int error = 0, string id = "")
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        _logger.LogError(exception, "[CharacterRepository.{Operation}] DB 예외 Kind: {Kind} RequestId: {RequestId}", operation, kind, id);
        return Fail<T>(kind == DatabaseErrorKind.DuplicateKey ? CharacterServiceResult.RequestConflict : CharacterServiceResult.DatabaseFailure, error, id);
    }
```
*`DBWorkerServer/CharacterRepository.cs:565-572`*


중복키는 다시 걸어도 같은 결과이므로 `RequestConflict`로 곧바로 알린다(닉네임이 겹친 8.4.1절의 경우). 이 판단은 합리적이다. 다만 **재시도 루프 자체는 분류를 보지 않는다.** 루프가 보는 것은 결과 코드 하나뿐이다.

여기서 이 장의 첫 약점을 만난다. **분류는 지표와 로그를 위한 것이고, 재시도 정책에는 거의 쓰이지 않는다.** 실험으로 확인했다(28.6.2절). 트리거로 일부러 만든 영구 오류(`Other`로 분류됨)도 똑같이 3번 시도했고(약 100ms), lease가 만료된 구매는 `Unavailable`이라 같은 이유로 3번 시도했다. 반면 처치 보상은 같은 상황에서 `OwnershipMismatch`를 즉시 돌려줬다. 재시도할 오류(교착·직렬화 실패·Busy)와 재시도하면 안 되는 오류(제약 위반·업무 실패)를 가르는 일은 호출자의 몫이어야 하는데, 지금은 결과 코드의 이름이 그 역할을 겸한다.

```mermaid
flowchart TD
  E[DB 예외 또는 업무 실패] --> K{분류 Classify}
  K -->|DuplicateKey| D1[Character·Combat: RequestConflict, 재시도 안 함<br/>Economy·Quest: Unavailable, 재시도]
  K -->|Deadlock · SerializationFailure · Busy| T[일시 오류: 재시도해야 맞다<br/>현재 코드: DatabaseFailure 또는 Unavailable로 번역, 재시도]
  K -->|ForeignKey · CHECK 등 Other| P[영구 오류: 재시도해도 같다<br/>현재 코드: 구분 없이 번역, 재시도]
  E --> B[업무 실패: NotEnoughGold 등]
  B -->|결과 코드가 Unavailable이 아님| N[재시도 안 함]
  B -->|lease 불일치를 Unavailable로 번역한 상점·우편 수령·퀘스트 완료| L[재시도 2번 낭비]
```

상용이라면 `RetryDatabaseFailureAsync`에 "분류가 Deadlock·SerializationFailure·Busy일 때만 재시도하고 그 밖은 즉시 실패"를 넣고, 여섯 곳에 복사된 함수를 하나의 공통 도우미로 모은다(28.7절).

---
### 28.3.8 보상 트랜잭션: 같은 틀, 다른 곳

NPC 처치 보상(19장)도 같은 틀이지만 세 군데가 다르다. 먼저 트랜잭션을 여는 앞부분이다.

```csharp
            // 레벨 곡선·아이템 정의·스킬 정의는 Master DB의 정적 자료다. Game 트랜잭션 밖에서 먼저 읽는다.
            var levels = await LevelCurveAsync(token);
            var stacks = await StackLimitsAsync(token);
            var skills = await ClassSkillsAsync(request.ClassCode, token);
            // 퀘스트 정의도 Master DB의 정적 자료다. 진행도 갱신은 아래 Game 트랜잭션 안에서 함께 한다.
            var questDefinitions = request.NpcTypeId > 0 ? await quests.DefinitionsAsync(token) : [];

            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<CombatRewardData>(connection, transaction, request.RequestId, "combat-reward", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "combat-reward", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<CombatRewardData>(CharacterServiceResult.DatabaseFailure, request.RequestId); }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var progress = await ProgressAsync(connection, transaction, request, now, token);
```
*`DBWorkerServer/CombatRepository.cs:91-107`*


**첫째, 정적 자료는 트랜잭션 밖에서 읽는다.** 레벨 곡선·아이템 정의·스킬 정의·퀘스트 정의는 Master DB의 거의 변하지 않는 자료다. `OpenReadAsync("Master")`로 따로 연 연결에서 먼저 읽어 두고, Game DB 트랜잭션은 그 값을 가져다 쓴다. 트랜잭션이 잠금을 쥐고 있는 시간을 줄이려는 것이다. 대가는 읽은 뒤 Master가 바뀌면 트랜잭션이 낡은 값을 쓸 수 있다는 것이지만 이 자료는 기동 시점에 한 번 정해지는 성격이라 받아들인 선택이다(23장의 import가 서버를 다시 띄우게 하는 이유와 같다).

**둘째, 소유권 확인에 `FOR UPDATE`가 없다.** `ProgressAsync`가 레벨·경험치·골드를 읽는 질의다.

```csharp
    private async Task<(int Level, long Exp, long Gold)?> ProgressAsync(DbConnection connection, DbTransaction transaction, CombatRewardRequest request, long now, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Character.Level,Character.Exp,Character.Gold FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now");
        Add(command, "@id", request.CharacterId); Add(command, "@owner", request.OwnerId);
        Add(command, "@epoch", request.OwnerEpoch); Add(command, "@now", now);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)), Convert.ToInt64(reader.GetValue(2)));
    }
```
*`DBWorkerServer/CombatRepository.cs:306-316`*


`Character`와 `CharacterRuntime`을 조인하고 owner·epoch·만료를 확인하는 점은 상점의 `OwnedGoldAsync`와 같다. **고치기 전에는** 질의 끝에 `FOR UPDATE`가 없었다. 지금은 `ProgressAsync`와 파티원 몫을 읽는 `MemberProgressAsync` 모두 SQLite 이외에서 `FOR UPDATE`가 붙는다(위 발췌는 고치기 전 모양이다). 아래 두 문단은 고치기 전의 분석이고, 처치자의 갱신 손실은 이제 잠금 읽기가 막으며 Serializable은 안전망이다. 이후 코드는 `exp += ownExp; gold += request.Gold;`로 읽은 값에 더한 **절대값**을 `UPDATE Character SET Exp=@exp,Level=@level,Gold=@gold`로 쓴다. 같은 캐릭터에 보상 요청 둘이 겹치면 갱신 손실이 날 모양이고, 이를 막는 것은 Serializable 하나뿐이다. 28.4.6절에서 Serializable을 낮추면 보상이 **성공 응답을 받고도 사라지는** 것을 실험으로 본다. 현재는 Field가 같은 캐릭터의 보상 요청을 콘텐츠 레인 하나로 차례로 보내므로(21장) 실제로 겹치는 일이 드물다. 그러나 그것은 호출자의 사정이고 DB 계층의 보증이 아니다. 파티원 몫(`MemberProgressAsync`)도 같은 트랜잭션에서 올리는데, 코드 주석대로 파티원의 주인은 **다른 Field일 수 있어 lease를 보지 않고** 잠그지도 않는다. 이 경로는 다른 Field가 보내는 그 파티원 자신의 보상과 겹칠 수 있다. [도출]

**셋째, 커밋 뒤에만 로그와 랭킹을 건드린다.** 같은 함수의 끝부분이다.

```csharp
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);
            // 로그와 랭킹은 커밋이 끝난 뒤에만 건드린다. 롤백된 트랜잭션의 보상이 남으면 정산과 순위가 어긋난다.
            LogReward(request, response.Data!, startLevel, now);
            ranking?.Record(request.CharacterId, level, killDelta: 1);
            foreach (var member in partyRewards) ranking?.Record(member.CharacterId, member.Level, killDelta: 0);
            return response;
```
*`DBWorkerServer/CombatRepository.cs:191-197`*


`CompleteReceiptAsync` → `CommitAsync` → 그 뒤에 `LogReward`와 `ranking?.Record`다. 주석이 이유를 말한다. 롤백된 트랜잭션의 보상이 로그와 랭킹에 남으면 정산과 순위가 어긋난다. 순서가 반대였다면(로그 먼저, 커밋 나중) 커밋이 실패했을 때 "받지 않은 보상"이 기록에 남는다. 이 순서의 대가는 28.6.1절에서 본다. 커밋 직후 프로세스가 죽으면 보상은 DB에 있는데 로그와 랭킹은 없다.

### 28.3.9 낙관적 버전: `StateVersion`과 `Version`

영수증이 "같은 요청"을 알아본다면, 버전은 "낡은 사본"을 알아본다. 캐릭터 상태 저장이 대표적이다.

```csharp
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token); var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET MapId=@map,PositionX=@x,PositionY=@y,Hp=@hp,DeadAtUnixMs=@dead,StateVersion=StateVersion+1,LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now", token, ("@map", request.MapId), ("@x", request.PositionX), ("@y", request.PositionY), ("@hp", request.Hp), ("@dead", request.DeadAtUnixMs), ("@expiry", expiry), ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@version", request.ExpectedVersion), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.VersionConflict); }
```
*`DBWorkerServer/CharacterRepository.cs:192-194`*


한 `UPDATE`의 `WHERE`에 네 조건이 모여 있다. `OwnerId=@owner AND OwnerEpoch=@epoch`와 `LeaseExpiresAtUnixMs>=@now`(27장의 펜싱·lease)에 더해 **`StateVersion=@version`**이 요청이 믿고 있는 버전과 DB의 현재 버전이 같을 때만 갱신하게 한다. 갱신하면 `StateVersion=StateVersion+1`로 올린다. 영향 행이 1이 아니면 `VersionConflict`로 롤백한다. 장비 변경도 같은 모양이다.

```csharp
            var rows = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterEquipment SET CharacterItemId=@item, Version=Version+1 WHERE CharacterId=@id AND Slot=@slot AND Version=@version",
                token, ("@item", itemValue), ("@id", request.CharacterId), ("@slot", request.Slot), ("@version", request.ExpectedVersion));
            if (rows != 1)
            {
                await transaction.RollbackAsync(token);
                return Fail<EquipmentStateData>(CharacterServiceResult.VersionConflict, id: request.CommandId);
            }
```
*`DBWorkerServer/CharacterRepository.cs:273-280`*


`Version=@version` 조건과 `Version=Version+1`이다. 같은 장비 슬롯을 두 요청이 동시에 바꾸려 하면 나중 요청은 이미 올라간 버전을 보고 `VersionConflict`를 받는다.

이것이 **낙관적 잠금**이다. 읽을 때 잠그지 않고, 쓸 때 "내가 읽은 뒤 아무도 안 바꿨나"를 조건으로 확인한다. 충돌이 드물다고 보는 곳에 맞고, 충돌하면 호출자가 다시 읽고 다시 시도해야 한다. 영수증과 함께 쓰면 흥미로운 상호작용이 생긴다(28.6.2절, 실측).

- 응답이 사라져 **같은 요청 번호**(같은 `RequestId`)로 재전송하면 영수증이 응답을 재생한다. `ExpectedVersion`이 낡았어도 상관없다. 본체를 실행하지 않으므로.
- **새 요청 번호**로 같은 저장을 재전송하면 영수증이 없으니 본체가 실행되고, `ExpectedVersion`은 이미 올라간 버전이므로 `VersionConflict`다. 그것도 **영구히** 그렇다. 18장이 지적한 "저장 요청 번호를 매번 새로 만들어 응답 유실 시 영구 `VersionConflict`"의 DB 쪽 모습이다.

즉 낙관적 버전은 "낡은 writer를 막는 도구"이지 "재시도를 안전하게 하는 도구"가 아니다. 재시도의 안전은 영수증이 맡는다. 두 장치는 짝이고, 호출자가 둘을 올바로 이어 줘야 한다.

### 28.3.10 `UNIQUE`가 최후 방어선

코드의 검사를 다 통과해도 DB 제약이 한 번 더 받는다. 이 저장소에서 가장 또렷한 예는 **업서트(없으면 넣고 있으면 올린다)**다. 이상 징후 보고가 그렇다.

```csharp
            if (updated == 0)
            {
                try
                {
                    await ExecuteAsync(connection, transaction, token,
                        """
                        INSERT INTO AnomalyReport (WorldId, AccountId, CharacterId, Kind, Occurrences, FirstSeenAtUnixMs, LastSeenAtUnixMs, Status)
                        VALUES (@world, @account, @character, @kind, 1, @now, @now, 'pending')
                        """,
                        ("@now", now), ("@world", request.WorldId), ("@account", request.AccountId),
                        ("@character", request.CharacterId), ("@kind", request.Kind));
                }
                catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
                {
                    // 다른 writer가 같은 키를 먼저 INSERT했다. PostgreSQL은 오류 뒤 트랜잭션을
                    // 재사용할 수 없으므로 되돌린 다음 새 트랜잭션에서 누적한다.
                    await transaction.RollbackAsync(token);
                    await using var retryTransaction = await dialect.BeginWriteTransactionAsync(connection, token);
                    var retried = await ExecuteAsync(connection, retryTransaction, token,
                        """
                        UPDATE AnomalyReport
                           SET Occurrences = Occurrences + 1, LastSeenAtUnixMs = @now, Status = 'pending'
                         WHERE WorldId = @world AND CharacterId = @character AND Kind = @kind
                        """,
                        ("@now", now), ("@world", request.WorldId), ("@character", request.CharacterId), ("@kind", request.Kind));
                    await retryTransaction.CommitAsync(token);
                    return retried == 1;
                }
            }
```
*`DBWorkerServer/AnomalyRepository.cs:59-87`*


흐름은 이렇다. 먼저 `UPDATE ... SET Occurrences = Occurrences + 1`을 시도한다. 영향 행이 0이면 아직 없는 것이므로 `INSERT`한다. 그런데 같은 순간 다른 요청이 먼저 `INSERT`했다면 이쪽의 `INSERT`가 `UNIQUE` 위반(`DuplicateKey`)을 받는다. 그러면 **트랜잭션을 롤백하고 새 트랜잭션에서 다시 `UPDATE`로 누적**한다. 주석이 이유를 적는다. PostgreSQL은 오류가 난 트랜잭션을 더는 쓸 수 없기 때문이다. 코드의 "있는지 보고 넣는다"는 경쟁에서 질 수 있지만, **`UNIQUE`가 둘 다 들어가는 일은 막는다.** 지는 쪽은 예외를 받아 경로를 바꾼다.

길드 생성도 같은 구조다. 이름이 `UNIQUE`이고, 중복이면 `AlreadyExists`로 번역한다.

```csharp
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await ExecuteAsync(connection, transaction, "INSERT INTO Guild (Name,LeaderCharacterId,CreatedAtUnixMs) VALUES (@name,@id,@now)", token,
                ("@name", request.Target), ("@id", request.CharacterId), ("@now", now));
            var guildId = Convert.ToInt64(await ScalarAsync(connection, transaction, "SELECT GuildId FROM Guild WHERE Name=@name", token, ("@name", request.Target)));
            await ExecuteAsync(connection, transaction, "INSERT INTO GuildMember (CharacterId,GuildId,MemberRank,JoinedAtUnixMs) VALUES (@id,@guild,2,@now)", token,
                ("@id", request.CharacterId), ("@guild", guildId), ("@now", now));
            await transaction.CommitAsync(token);
            return SocialResult.None;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            await transaction.RollbackAsync(token);
            return SocialResult.AlreadyExists;
        }
```
*`DBWorkerServer/SocialRepository.cs:118-134`*


이 코드에는 "같은 이름이 이미 있는가"를 먼저 묻는 검사가 없다. 그냥 `INSERT`하고 `UNIQUE` 위반을 업무 결과로 번역한다. 가장 단순한 형태이고 경쟁에 가장 강하다(실측: 같은 이름으로 8건 동시에 만들면 1건만 성공하고 7건이 `AlreadyExists`, 길드는 1개). 아이템 이중 장착을 막는 `CharacterEquipment.CharacterItemId UNIQUE`(21.4.5절)와 닉네임 `UNIQUE`(8장)도 같은 계열이다.

```sql
CREATE TABLE CharacterEquipment (
    CharacterId INTEGER NOT NULL,
    Slot INTEGER NOT NULL CHECK (Slot BETWEEN 0 AND 4),
    CharacterItemId INTEGER NULL UNIQUE,
    Version INTEGER NOT NULL DEFAULT 0 CHECK (Version >= 0),
    PRIMARY KEY (CharacterId, Slot),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId),
    FOREIGN KEY (CharacterItemId) REFERENCES CharacterItem(CharacterItemId)
);
```
*`database/migrations/sqlite/game/0002_online_character_equipment.sql:3-11`*


`CharacterItemId INTEGER NULL UNIQUE`가 한 아이템을 두 슬롯에 꽂지 못하게 한다. `Version`에는 `CHECK (Version >= 0)`도 있다. 이런 제약이 있는 곳은 코드의 버그가 데이터를 망치기 전에 DB가 거절한다. **없는 곳**은 28.5절에서 정리한다.

### 28.3.11 방언: 같은 충돌, 다른 이름

`IDatabaseDialect.Classify`는 DB마다 다른 오류 번호를 `DatabaseErrorKind` 하나로 모은다. 세 구현을 나란히 놓으면 충돌을 부르는 이름이 이렇게 다르다.

```csharp
        return mySqlException.Number switch
        {
            1062 => DatabaseErrorKind.DuplicateKey,
            1451 or 1452 => DatabaseErrorKind.ForeignKeyViolation,
            1205 => DatabaseErrorKind.Busy,
            1213 => DatabaseErrorKind.Deadlock,
            _ => DatabaseErrorKind.Other
        };
```
*`SharedPersistence/MySqlDatabaseDialect.cs:20-27`*


```csharp
        return postgresException.SqlState switch
        {
            "23505" => DatabaseErrorKind.DuplicateKey,
            "23503" => DatabaseErrorKind.ForeignKeyViolation,
            "40001" => DatabaseErrorKind.SerializationFailure,
            "40P01" => DatabaseErrorKind.Deadlock,
            _ => DatabaseErrorKind.Other
        };
```
*`SharedPersistence/PostgreSqlDatabaseDialect.cs:20-27`*


```csharp
        // 제약 위반은 확장 코드라야 종류를 구분할 수 있고(SQLITE_CONSTRAINT_*), 잠금 경합은 기본 코드로 온다.
        return sqliteException.SqliteExtendedErrorCode switch
        {
            787 => DatabaseErrorKind.ForeignKeyViolation,
            1555 or 2067 => DatabaseErrorKind.DuplicateKey,
            _ => sqliteException.SqliteErrorCode is 5 or 6 ? DatabaseErrorKind.Busy : DatabaseErrorKind.Other
        };
```
*`SharedPersistence/SqliteDatabaseDialect.cs:32-38`*


- **MySQL**: 중복 `1062`, 외래키 `1451·1452`, 잠금 대기 시간 초과 `1205`(→`Busy`), 교착 `1213`. **직렬화 실패에 해당하는 번호는 매핑이 없다.** InnoDB는 충돌을 교착으로 보고하므로 이 환경의 실험에서는 필요하지 않았다.
- **PostgreSQL**: 중복 `23505`, 외래키 `23503`, 직렬화 실패 `40001`, 교착 `40P01`. `Busy`에 해당하는 것이 없다(잠금 대기는 오류가 아니라 대기다).
- **SQLite**: 중복은 **확장 오류 코드**(`1555`, `2067`)로만 구분되고, 잠금 경합은 기본 코드 `5·6`(`BUSY`·`LOCKED`)이다. 주석이 이유를 적었다.

이 분류의 쓰임새는 지금 로그와 지표, 그리고 `DuplicateKey` 분기뿐이다(28.3.7절). 아래 그림이 세 DB를 한 장에 놓은 것이다. 실측 칸은 28.4절에서 설명한다.

![SQLite·MySQL·PostgreSQL의 트랜잭션 시작 방식, 같은 키 동시 요청 결과, 오류 분류, CHECK 위반 코드, 스키마 차이, 방언 차이로 생긴 결함](../images/ch28-dialect-compare.svg)

방언 차이는 오류 번호에서 끝나지 않는다. **SQL 문장 자체를 방언에 맞게 조정해야 하는 곳이 있다.** 예가 둘이다.

- **MySQL은 갱신 중인 표를 같은 문장 안에서 서브쿼리로 읽을 수 없다**(오류 1093). 스택 아이템에 수량을 더하는 질의가 서브쿼리를 파생 표로 한 번 감싸는 이유다.

```csharp
    /// <summary>
    /// 스택 가능한 아이템이면 여유 있는 칸을 하나 채운다. 채웠으면 true다.
    /// 하위 질의를 파생 테이블로 한 번 감싸는 이유는 MySQL이 갱신 중인 표를 그대로 다시 읽는 것을 막기 때문이다(ERROR 1093).
    /// </summary>
    private async Task<bool> TryStackAsync(DbConnection connection, DbTransaction transaction, long characterId, int code, int maxStack, CancellationToken token)
        => maxStack > 1 && await ExecuteAsync(connection, transaction,
            "UPDATE CharacterItem SET Quantity=Quantity+1 WHERE CharacterItemId=(SELECT picked FROM (SELECT CharacterItemId AS picked FROM CharacterItem WHERE CharacterId=@id AND Code=@code AND Status=0 AND Quantity<@max ORDER BY CharacterItemId LIMIT 1) AS pick)",
            token, ("@id", characterId), ("@code", code), ("@max", maxStack)) == 1;
```
*`DBWorkerServer/CombatRepository.cs:318-325`*


- **PostgreSQL은 따옴표 없는 식별자를 소문자로 접는다.** 그래서 이 저장소는 SQL 문에 나오는 모든 표·열 이름을 저장소마다 목록(`SqlIdentifiers`)에 등록하고 `SqlIdentifierQuoter`가 방언의 따옴표로 감싼다. 목록이 완전해야 하는데 **한 곳이 비어 있었다.** 퀘스트 저장소의 목록이다. 아래는 고친 뒤의 모습이고, 고치기 전에는 맨 끝의 `"LevelExp", "NeedExp"` 두 이름이 없었다.

```csharp
    private static readonly string[] SqlIdentifiers =
    [
        "AcceptedAtUnixMs", "CompletedAtUnixMs", "CharacterQuest", "OperationReceipt", "RewardItemCode",
        "RequiredLevel", "CharacterItem", "CharacterId", "TargetCount", "ResponseJson", "PayloadHash",
        "RewardGold", "RewardExp", "RequestId", "Operation", "Character", "TargetId", "MaxStack",
        "Progress", "Enabled", "QuestId", "Status", "Quest", "Level", "Gold", "Item", "Code", "Name",
        "Kind", "Exp", "IsDelete", "Quantity", "CharacterRuntime", "OwnerId", "OwnerEpoch", "LeaseExpiresAtUnixMs", "ClassCode", "CharacterSkill", "SkillId", "SkillLevel", "LearnedAtUnixMs", "Type", "ImageNumber", "LevelExp", "NeedExp"
    ];
```
*`DBWorkerServer/QuestRepository.cs:36-43`*


고치기 전의 목록에는 `LevelExp`와 `NeedExp`가 없었다. 그런데 같은 파일이 레벨 곡선을 읽는다.

```csharp
    private async Task<Dictionary<int, long>> LevelCurveAsync(CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var levels = new Dictionary<int, long>();
        await ReadAsync(connection, null, "SELECT Level,NeedExp FROM LevelExp", token,
            reader => levels[Convert.ToInt32(reader.GetValue(0))] = Convert.ToInt64(reader.GetValue(1)));
        return levels;
    }
```
*`DBWorkerServer/QuestRepository.cs:266-273`*


`FROM LevelExp`가 따옴표 없이 나가고 PostgreSQL이 `levelexp`로 접어 `relation "levelexp" does not exist`(오류 `42P01`)가 되었다. **고치기 전에는 PostgreSQL에서 퀘스트 완료가 전부 실패했다.** 전투 저장소의 목록에는 두 이름이 있었다(`CombatRepository.cs` 29행). 이 결함을 DB 계약 검사가 PostgreSQL에서 잡았다(28.8절 실습 1, 실측). SQLite와 MySQL은 식별자를 대소문자 구분 없이 찾으므로 통과했다(실측: 두 DB에서 같은 검사가 통과했다). **같은 코드가 한 DB에서만 깨지는** 방언 결함의 전형이다.

**고친 경위.** 저장소는 위 목록 끝에 `"LevelExp", "NeedExp"`를 더했다(`QuestRepository.cs` 42행). 고친 뒤 SQLite·MySQL·PostgreSQL 세 엔진의 DB 계약 검사가 모두 통과한다. `docs/scale-out.md`의 "PostgreSQL 계약 검사 통과"도 이제 사실과 맞는다. 다만 이것은 이름 두 개를 채운 수선이고, 목록을 손으로 쓰는 구조는 그대로다. 다음에 SQL에 새 표·열 이름을 쓰면서 목록에 더하는 일을 빠뜨리면 같은 결함이 다시 생기고, 그것을 잡는 장치는 세 엔진 계약 검사를 돌리는 일뿐이다.

### 28.3.12 거래 정산: 교착과 "고정 순서"

> **고침.** 이 절과 28.4.4의 분석은 **고치기 전 코드**를 대상으로 했다. 지금 정산은 맨 앞에서 두 캐릭터를 `CharacterId` 오름차순으로 `FOR UPDATE` 읽기(`OwnedGoldAsync`)하면서 lease를 확인한 뒤 `TradeSideOwnsAsync`로 제시를 검증하고 `ApplyTradeSideAsync`로 옮긴다(22.4.5). 아래 "임시 수정" 실험이 시험한 바로 그 모양이 저장소에 들어갔다.

두 캐릭터를 한 트랜잭션에서 바꾸는 거래는 교착의 가장 큰 후보다. 고치기 전 코드의 해당 부분이다.

```csharp
            var left = await TradeSideAsync(connection, transaction, request.LeftCharacterId, request.LeftCharacterItemId, request.LeftGold, token);
            var right = await TradeSideAsync(connection, transaction, request.RightCharacterId, request.RightCharacterItemId, request.RightGold, token);
            if (left is null || right is null)
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.NotFound, request.CommandId); }

            // 소유권을 서로 옮긴다. 아이템 행을 지우고 새로 만들지 않는 것이 중요하다 —
            // 새로 만들면 그 순간 세상에 같은 아이템이 둘이 되고, 중간에 실패하면 둘 다 남는다.
            // 교착을 피하려면 어느 요청에서든 같은 두 캐릭터를 같은 순서로 잠가야 한다.
            if (request.LeftCharacterId < request.RightCharacterId)
            {
                await ApplyTradeSideAsync(connection, transaction, request.LeftCharacterId, request.RightCharacterId,
                    request.LeftCharacterItemId, left.Value - request.LeftGold + request.RightGold, token);
                await ApplyTradeSideAsync(connection, transaction, request.RightCharacterId, request.LeftCharacterId,
                    request.RightCharacterItemId, right.Value - request.RightGold + request.LeftGold, token);
            }
            else
            {
                await ApplyTradeSideAsync(connection, transaction, request.RightCharacterId, request.LeftCharacterId,
                    request.RightCharacterItemId, right.Value - request.RightGold + request.LeftGold, token);
                await ApplyTradeSideAsync(connection, transaction, request.LeftCharacterId, request.RightCharacterId,
                    request.LeftCharacterItemId, left.Value - request.LeftGold + request.RightGold, token);
            }
```
*`DBWorkerServer/EconomyRepository.cs:357-378`*


364행의 주석은 "교착을 피하려면 어느 요청에서든 같은 두 캐릭터를 같은 순서로 잠가야 한다"고 말한다. 그리고 `if (request.LeftCharacterId < request.RightCharacterId)`로 **`UPDATE`를 ID 오름차순으로** 한다. [`single-writer-and-consistency.md`](ch27-single-writer-lease-epoch.md)도 "거래의 두 캐릭터는 항상 CharacterId 오름차순으로 잠가"라고 적는다. 여기에는 구멍이 있다.

- 순서를 맞춘 것은 **쓰기(`UPDATE`)뿐**이다. 그 앞에서 두 캐릭터를 읽는 `TradeSideAsync`는 순서와 관계없이 `Left` 다음 `Right`로 읽고, `FOR UPDATE`도 없다.

```csharp
    private async Task<long?> TradeSideAsync(DbConnection connection, DbTransaction transaction, long characterId, long characterItemId, long gold, CancellationToken token)
    {
        var value = await ScalarAsync(connection, transaction, "SELECT Gold FROM Character WHERE CharacterId=@id AND IsDelete=0", token, ("@id", characterId));
        if (value is null) return null;
        var owned = Convert.ToInt64(value);
        if (owned < gold) return null;
        if (characterItemId <= 0) return owned;
```
*`DBWorkerServer/EconomyRepository.cs:402-408`*


- MySQL의 Serializable에서는 **일반 `SELECT`도 공유 잠금(S)을 건다**(InnoDB가 그렇게 동작한다고 문서가 설명하고, 28.4절의 교착 실험이 이를 뒷받침한다). 두 거래가 같은 두 캐릭터를 읽으면 둘 다 S 잠금을 쥐고, 그 뒤 `UPDATE`가 X 잠금으로 **올리려** 하면 서로의 S를 기다린다. 쓰기 순서가 같아도 교착이다. 이름은 "잠금 승격 교착"이다.
- PostgreSQL에서는 교착 대신 직렬화 실패가 난다.

이 추론을 28.4.4절에서 실험으로 확인했다. 한 줄 요약은 **"오름차순으로 잠근다"는 문서의 문장이 (고치기 전에는) 사실이 아니었다는 것**이다. 오름차순은 `UPDATE`에만 있고 읽기에는 없었다. 거래 정산은 또 **lease를 확인하지 않았고**(`TradeSideAsync`는 소유권을 보지 않았다. 22장이 지적한 약점이다), 정산의 정합성은 Serializable에 전적으로 기댔다(28.4.6절). 지금은 읽기가 오름차순 `FOR UPDATE`이고 lease를 확인한다.

### 28.3.13 Redis와 DB의 분업

이 저장소에는 "원자적으로 해야 하는 일"의 도구가 둘이다.

| | Redis(Lua) | DB(트랜잭션) |
| --- | --- | --- |
| 원자성의 범위 | 한 Redis 서버에서 스크립트 하나. 서버가 한 번에 한 명령만 실행하므로 스크립트 도중에 끼어드는 것이 없다 | 한 DB 연결의 트랜잭션. 여러 표·여러 행 |
| 롤백 | 없다. 스크립트가 중간에 실패하면 이미 바뀐 것은 남는다 | 있다. 커밋 전 전부 취소 |
| 지속성 | 설정에 따라 다르고 이 저장소는 휘발성으로 쓴다 | 커밋하면 남는다 |
| 이 저장소에서 맡은 일 | 일회용 티켓 소비, 계정 lease, 파티 갱신 같은 **짧게 사는 조건부 갱신** | 골드·아이템·퀘스트·경험치 같은 **진짜 재산** |
| 예 | `RedisTokenStore`의 소비·갱신·반납 스크립트 | 이 장의 모든 Repository |

Redis 쪽은 아주 짧다. 반납 스크립트가 "내 것일 때만 지운다"를 한 번에 한다.

```csharp
    private const string RenewScript = "if redis.call('GET',KEYS[1]) == ARGV[1] then return redis.call('PEXPIRE',KEYS[1],ARGV[2]) end return 0";
    private const string ReleaseScript = "if redis.call('GET',KEYS[1]) == ARGV[1] then return redis.call('DEL',KEYS[1]) end return 0";
```
*`GatewayServer/Redis/RedisTokenStore.cs:17-18`*


`GET`으로 읽고 비교해 `DEL`하는 세 단계가 서버 안에서 쪼개지지 않으므로, 갱신 직전에 다른 Gateway가 임대를 가져가도 남의 임대를 지우는 일이 없다([9장](../part3-entry/ch09-redis-ticket.md)이 같은 원리를 풀어 썼다). DB였다면 `UPDATE ... WHERE OwnerId=@owner`가 같은 역할이다. 한 저장소 안에서 조건부 갱신이 원자적이라는 점은 같고, 다른 점은 **여러 변경을 한 덩어리로 롤백할 수 있느냐**다.

**둘을 한 트랜잭션으로 묶을 수는 없다.** 한 작업이 DB와 Redis를 모두 바꾸면 한쪽은 성공하고 다른 쪽은 실패하는 순간이 반드시 있다. 이 저장소가 쓰는 규칙은 하나다. **진실은 DB에 두고 Redis는 파생·잠금으로 쓴다.** 그래서 순서도 정해져 있다.

```mermaid
flowchart LR
  subgraph TX[DB 트랜잭션]
    A[변경] --> B[영수증 완료] --> C[COMMIT]
  end
  C --> D[게임 로그 큐에 넣기<br/>가득 차면 버린다]
  C --> E[Redis 랭킹 갱신<br/>FireAndForget]
  C --> F[응답]
  D -. 프로세스가 죽으면 유실 .-> X[(로그 없음)]
  E -. Redis 실패는 경고만 .-> Y[(랭킹이 낡음)]
```

랭킹은 "잃어도 다음 갱신에서 되살아나는 파생 자료"라고 코드 주석이 말한다(`RankingService`). 게임 로그는 "큐가 가득 차면 버린다"가 의식적인 정책이다(`GameLogWriter`, 26장). **한 줄도 잃으면 안 되는 것은 이 길로 보내지 않고 Game DB 트랜잭션 안에 남긴다**는 주석도 있다. 그런데 이 저장소는 보상·구매가 커밋된 사실의 로그를 이 길로 보낸다. 로그가 유실되어도 변경은 DB에 있으므로 정산의 진실은 안전하지만, 운영 도구가 아이템 복구의 근거로 삼는 `item_loss` 로그(21장)가 유실될 수 있다는 점은 상용이라면 아웃박스로 풀 문제다(28.7.1절).

**DB가 둘 이상이면** 사정이 더 어렵다. 23장의 import가 Master와 월드마다 따로 커밋해 부분 반영이 남을 수 있는 이유가 이것이다. 같은 이유로 **캐릭터를 샤드로 나누면 거래가 샤드를 넘는다.** 이때 2단계 커밋(2PC)을 쓰면 조정자가 죽는 순간 양쪽 행이 잠긴 채 남고, 이 저장소는 그래서 **사가(보상 트랜잭션을 이어 붙이는 방식)**를 고르기로 했다. 근거와 단계는 [`character-sharding-scope.md`](../../docs/production-gap.md#sharding-scope)에 있다. 그 문서가 사가의 전제로 꼽는 것이 **멱등 영수증**이다. 단계마다 재시도해야 하고 재시도가 안전하려면 멱등이 먼저이기 때문이다. 이 장의 영수증이 그대로 재사용된다.

### 28.3.14 영수증 정리: 보관 기간은 정책이 정한다

영수증은 쌓이기만 하면 표가 커진다. `OperationReceiptCleanup`이 한 시간마다 14일이 지난 것을 지운다. 지우는 질의다.

```csharp
    private const string DeleteBatchSql = """
        DELETE FROM OperationReceipt WHERE RequestId IN (
            SELECT RequestId FROM (
                SELECT RequestId FROM OperationReceipt WHERE CompletedAtUnixMs < @cutoff
                ORDER BY CompletedAtUnixMs LIMIT @batch
            ) AS expired)
        """;
```
*`DBWorkerServer/OperationReceiptCleanup.cs:42-48`*


`IN (SELECT ... FROM (SELECT ... LIMIT n) AS expired)`로 한 번 더 감싼 이유는 MySQL이 `IN (SELECT ... LIMIT n)`을 그대로 받지 않기 때문이다(앞의 1093과 같은 방언 문제다). 이 모양은 세 DB에서 같은 뜻으로 돈다. 한 번에 2,000행, 한 회차에 최대 100,000행으로 끊어 지운다. 한꺼번에 지우는 트랜잭션이 표를 오래 붙잡으면 게임 요청이 밀리기 때문이다.

```csharp
        var cutoff = time.GetUtcNow().AddDays(-options.OperationReceiptRetentionDays).ToUnixTimeMilliseconds();
        var removed = 0;
        try
        {
            await using var connection = await connections.OpenAsync("Game", token);
            while (removed < MaxRowsPerRun && !token.IsCancellationRequested)
            {
                var deleted = await DeleteBatchAsync(connection, cutoff, token);
                removed += deleted;
                if (deleted < BatchSize) break;
            }
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException)
        {
            // 정리에 실패해도 게임은 돈다. 다음 회차가 다시 시도한다.
            logger.LogWarning(exception, "Operation receipt cleanup failed. World={WorldId}", options.WorldId);
            return;
        }
```
*`DBWorkerServer/OperationReceiptCleanup.cs:82-99`*


보관 기간이 **기술이 아니라 정책**이라는 것이 이 클래스의 요지다. 중복 요청을 막는 데는 몇 초면 되고, 나머지는 "정산이나 고객 지원 문의가 들어왔을 때 그 요청이 반영됐는가에 답하는" 시간이다. 그래서 14일이다([`production-gap.md` 3.2](../../docs/production-gap.md)). 이것이 영수증의 **경계**도 만든다. 14일이 지난 키를 재전송하면 영수증이 없으니 본체가 다시 실행된다(28.6.5절, 실측). 재시도가 몇 초 안에 끝나는 한 문제가 없지만, 오프라인에서 쌓아 두었다가 며칠 뒤에 보내는 클라이언트라면 보관 기간이 곧 멱등의 유효 기간이 된다.

---
## 28.4 동시 요청은 어떻게 갈리나

앞 절은 요청 하나를 따라갔다. 이제 같은 코드에 요청이 **겹쳐서** 들어오는 경우를 본다. 이 절의 숫자는 모두 [직접 실행]이다. DBWorker의 `EconomyRepository`·`CombatRepository` 등을 SQLite·MySQL 8.0·PostgreSQL 18에서 직접 호출하는 임시 코드로 얻었다(28.8절). 동시 요청은 `Task.WhenAll`로 한꺼번에 던졌고, 한 캐릭터에 몰아 넣었다. 실제 서버라면 Field의 콘텐츠 레인이 한 캐릭터의 요청을 줄 세우지만(21장) **DB 계층이 스스로 안전한가**를 보려고 레인 없이 DBWorker를 직접 부른다.

### 28.4.1 같은 키가 동시에 둘 오면

![같은 RequestId 요청 A와 B가 동시에 도착해 A가 예약에 성공하고 B가 실패한 뒤 재시도로 재생을 받는 타임라인](../images/ch28-concurrent-timeline.svg)

그림은 PostgreSQL에서의 흐름이다. 읽고 나서 넣는 구조(조회 → 예약)가 이 상황에서 어떻게 행동하는지 DB마다 다르다. **같은 `CommandId`의 구매 요청을 동시에 2건, 8건, 16건 보낸** 결과다(캐릭터 골드 1000, 가격 10).

| DB | 2건 | 8건 | 16건 | 결과 |
| --- | --- | --- | --- | --- |
| SQLite | DB 예외 0 | 0 | 0 | 전원 `Result 0`, 응답 골드 990, 영수증 1행, 가방 1개, DB 골드 990 |
| PostgreSQL | 0 | **직렬화 실패(40001) 1회** | 7회 | 같음 |
| MySQL | 0~1 | **교착(1213) 1회** | 6회 | 같음 |

정합성은 세 DB 모두 같다. 요청은 전부 성공 응답(990)을 받았고 아이템과 골드는 한 번만 반영됐다. 다른 것은 **그 과정에서 DB 예외가 몇 번 났는가**다. 예외는 `FailFromDatabase`가 `Unavailable`로 번역했고, 재시도 루프가 다음 시도에서 영수증이 이미 커밋된 것을 보고 응답을 재생했다. 그 사이 로그에는 `Kind: SerializationFailure` 혹은 `Kind: Deadlock`이 남는다.

**관찰할 것이 하나 있다. 중복키(`DuplicateKey`) 분기는 한 번도 타지 않았다.** `ReserveReceiptAsync`의 `catch ... when DuplicateKey`는 같은 키의 두 요청이 겹칠 때를 위해 있는 코드처럼 읽힌다. 그런데 Serializable에서는 조회와 예약 사이의 틈에서 DB가 먼저 충돌로 판정한다.

- **PostgreSQL**: 영수증 조회로 "없음"을 읽은 트랜잭션이 같은 키를 `INSERT`하면, 상대가 커밋하는 순간 **직렬화 실패 `40001`**이 난다. `23505`(중복키)가 아니다. 이 환경에서 관찰한 것은 `40001`이라는 사실이다.
- **MySQL**: 두 요청이 모두 "없음"을 읽으면서 같은 틈에 **공유 틈 잠금(S gap lock)**을 쥔다. 그 뒤 둘 다 `INSERT`하려면 상대의 틈 잠금이 풀리기를 기다리므로 서로 막힌다. InnoDB의 교착 보고서가 이것을 그대로 보였다(계약 검사 도중 포착한 `SHOW ENGINE INNODB STATUS`).

```text
*** (1) TRANSACTION:
INSERT INTO `OperationReceipt` (`RequestId`,`Operation`,`PayloadHash`,`ResponseJson`,`CompletedAtUnixMs`) VALUES ('22d2…','shop','bf95…','',0)
*** (1) HOLDS THE LOCK(S):
RECORD LOCKS … index PRIMARY of table `db03_game1`.`operationreceipt` … lock mode S locks gap before rec
*** (1) WAITING FOR THIS LOCK TO BE GRANTED:
RECORD LOCKS … index PRIMARY of table `db03_game1`.`operationreceipt` … lock_mode X locks gap before rec insert intention waiting
*** (2) TRANSACTION:   (같은 INSERT, 같은 RequestId)
*** (2) HOLDS THE LOCK(S):  … lock mode S locks gap before rec
*** (2) WAITING FOR THIS LOCK TO BE GRANTED:  … lock_mode X locks gap before rec insert intention waiting
*** WE ROLL BACK TRANSACTION (2)
```

*(집필 중 직접 실행해 얻은 InnoDB 상태 출력에서 줄임표로 줄여 옮겼다. 저장소 코드가 아니다.)*

- **격리 수준을 READ COMMITTED나 REPEATABLE READ로 낮추면** 이 분기가 비로소 탄다. 같은 실험을 `CH28_ISOLATION` 환경변수로 격리 수준만 바꿔 돌렸더니(임시 수정, 28.8절) 중복키 경고가 PostgreSQL READ COMMITTED에서 0·1·7건(2·8·16건 동시), MySQL READ COMMITTED·REPEATABLE READ에서 1·7·15건으로 나왔다. 두 번째 이후 요청이 `INSERT`에서 기본키 위반을 받고 `ReserveReceiptAsync`가 `false`를 돌려 `Unavailable` → 재시도 → 재생으로 이어졌다.

즉 **영수증의 `DuplicateKey` 분기는 격리가 낮을 때를 위한 안전망이고, 이 저장소의 기본(Serializable)에서는 교착·직렬화 실패가 그 일을 한다.** 어느 쪽이든 결과는 "재시도 때 재생"으로 같다. 그래서 정합성은 흔들리지 않는다. 다만 **재시도가 이 경쟁의 해소 수단**이라는 것이 중요하다. 재시도가 없었다면 8건 중 한 건은 오류로 끝났을 것이다.

SQLite는 `DatabaseWriteGate`가 요청을 한 줄로 세우므로 충돌이 없다.

### 28.4.2 같은 자원, 다른 요청이 동시에 오면

더블클릭이나 매크로는 **서로 다른 `CommandId`**를 가진다. 영수증은 모두 새 요청으로 본다. 막는 일은 격리와 잠금이 한다. 가장 작은 모델로 따져 보자. 골드 1000에서 10을 빼는 요청 두 개(T1, T2)가 같은 값을 읽고 각자 `읽은 값 − 10`을 쓴다. 정답은 둘 다 성공해 **980**이다. 격리 수준 세 가지와 읽기 방식 두 가지(일반 `SELECT` vs `FOR UPDATE`)를 조합해 PostgreSQL과 MySQL에서 원시 SQL로 돌렸다. T1이 먼저 읽고 150ms 뒤에 T2가 읽는다.

![격리 수준 세 가지와 읽기 방식 두 가지에 따른 PostgreSQL과 MySQL의 결과 격자](../images/ch28-isolation-grid.svg)

결과를 읽는 법이다.

- **빨강**: 두 요청이 모두 **성공**을 받았는데 최종 골드가 990이다. 한 번 차감이 사라졌다. **조용한 오류**다. 에러 로그도 없고 응답도 성공이다.
- **주황**: 한 요청이 오류로 끝났다. 손실은 없다. 호출자가 재시도하면 된다.
- **초록**: 두 요청이 순서대로 처리되어 980이다.

세 가지가 보인다.

1. **READ COMMITTED에서 `FOR UPDATE` 없이 읽고 쓰면 두 DB 모두 갱신 손실**이다. 이것이 21.4.2절이 "나쁜 예"로 든 코드의 실제 모습이다.
2. **`FOR UPDATE`는 두 DB에서 모두 줄을 세운다.** 두 번째 요청이 첫 요청의 커밋을 기다렸다가 **그 값(990)을 읽는다.** 이 저장소의 `OwnedGoldAsync`가 이 방식이다.
3. **같은 격리 수준이어도 DB마다 다른 일이 일어난다.** REPEATABLE READ에서 PostgreSQL은 한 건을 직렬화 실패로 중단시키지만 MySQL은 일반 읽기를 허용해 갱신 손실이 난다(MySQL의 기본 격리 수준이다). SERIALIZABLE에서 PostgreSQL은 `FOR UPDATE`를 써도 두 번째 요청을 `40001`로 중단시키고, MySQL은 `FOR UPDATE`와 함께면 줄을 세워 모두 성공시킨다.

굵은 테두리가 이 저장소의 선택(SERIALIZABLE + `FOR UPDATE`)이다. MySQL에서는 두 요청이 순서대로 처리되고, PostgreSQL에서는 한 요청이 `40001`을 받아 **재시도가 필요하다.** 같은 코드가 같은 보증(갱신 손실 없음)을 주지만 **비용이 DB마다 다르다.** 그래서 같은 요청이 PostgreSQL에서 훨씬 자주 재시도된다(28.4.5절).

같은 일을 `FOR UPDATE`가 줄 세우는 모양으로 그리면 이렇다(MySQL).

```mermaid
sequenceDiagram
  autonumber
  participant A as 요청 A (CommandId=X)
  participant B as 요청 B (CommandId=Y)
  participant DB as DB (골드 1000, 가격 10)
  A->>DB: BEGIN, 영수증 X 예약
  B->>DB: BEGIN, 영수증 Y 예약
  A->>DB: 골드 읽기 FOR UPDATE (잠금 획득, 1000)
  B->>DB: 골드 읽기 FOR UPDATE (잠금 대기)
  A->>DB: 아이템 INSERT, 골드=990, COMMIT
  DB-->>B: 잠금이 풀려 골드 990을 읽음
  B->>DB: 아이템 INSERT, 골드=980, COMMIT
```

PostgreSQL에서는 4번에서 B가 기다리다 A의 커밋 뒤 `40001`로 중단되고, 재시도하면 이 그림의 6번부터 이어진다.

**저장소에 없는 나쁜 예를 직접 돌려 보면** 같은 이야기가 더 또렷하다. 골드 30, 가격 10인 캐릭터에게 "읽고(`SELECT`), 모자라지 않으면 아이템을 넣고 골드를 깎는다"를 잠금 없이 기본 격리 수준으로 동시에 8건 보냈다(임시 코드, 저장소에 없음).

| DB (기본 격리) | 결과(3회 모두 같았다) | 가방 | 남은 골드 |
| --- | --- | --- | --- |
| PostgreSQL (READ COMMITTED) | 8건 모두 **성공** | 아이템 **8개** | 20 (골드는 10만 줄었다) |
| MySQL (REPEATABLE READ) | 1건 성공, 7건 **교착(1213)** | 1개 | 20 |

PostgreSQL에서는 골드 30으로 80골드어치(8개)를 가져갔다. MySQL은 데이터가 맞았지만 7건이 교착으로 막혔다. 의도한 방어가 아니라 `CharacterItem`의 외래키 검사가 부모 행에 공유 잠금을 걸고 뒤이은 `UPDATE`가 그 잠금을 배타 잠금으로 올리려다 생긴 우연이다. [도출: InnoDB 상태는 이 실험에서 확인하지 않았다] 운이 좋았을 뿐 그 운에 기댈 수는 없다.

### 28.4.3 낙관적으로 갈 것인가, 비관적으로 갈 것인가

여기까지 두 가지 도구가 나왔다. **비관적 잠금**(읽을 때 `FOR UPDATE`로 잠그고 뒤 요청을 기다리게 한다)과 **낙관적 잠금**(잠그지 않고 쓸 때 "내가 읽은 뒤 바뀌지 않았나"를 조건으로 확인한다). 조건부 `UPDATE`(`WHERE ClaimedAtUnixMs=0`)는 낙관적 쪽의 가장 작은 형태다.

| | 비관적 (`FOR UPDATE`) | 낙관적 (버전·조건부 UPDATE) |
| --- | --- | --- |
| 충돌이 드물 때 | 잠금 비용이 항상 든다 | 잠금이 없어 가볍다 |
| 충돌이 잦을 때 | 줄을 서서 차례로 처리된다. 대기가 길어지고 교착 위험이 있다 | 재시도가 몰린다(재시도 폭풍). PostgreSQL 직렬화 실패가 그 모습이다 |
| 충돌의 모습 | 대기 → 잠금 대기 시간 초과(MySQL 1205) 또는 교착 | `VersionConflict`·영향 행 0 → 호출자가 다시 읽고 시도 |
| 맞는 곳 | 한 행에 몰리고, 읽은 값으로 계산해 쓴다 (골드) | 충돌이 드물고, "낡은 사본"을 거절하면 되는 곳 (상태 저장, 장비 변경) |
| 이 저장소 | `OwnedGoldAsync`, 우편 행 `Mail`, 퀘스트 완료 시 캐릭터 행 | `StateVersion`·`Version`, 우편 수령·퀘스트 완료의 조건부 `UPDATE`, NPC 저장 |

```mermaid
flowchart TD
  S[같은 자원을 여럿이 쓸 수 있다] --> Q1{쓰는 값을 읽은 값에서 계산하나?}
  Q1 -->|아니오: 상태 전이 한 칸| C1[조건부 UPDATE 한 문장<br/>WHERE 현재상태=기대상태]
  Q1 -->|예: 골드 + 보상| Q2{한 행에 요청이 몰리나?}
  Q2 -->|예| P1[비관적: FOR UPDATE로 줄 세우기<br/>재시도 한도와 교착 대비]
  Q2 -->|아니오, 드물다| O1[낙관적: 버전 조건 + 재시도]
  C1 --> Z[영향 행 수로 판정]
  P1 --> Z2[격리 수준은 안전망으로 둔다]
  O1 --> Z3[충돌 시 재조회, 재시도 한도]
```

이 저장소의 골드는 "읽은 값에서 계산해 쓴다 + 한 행에 몰린다"이므로 비관적이 맞고 실제로 그렇다. 다만 **처치 보상과 거래 정산은 같은 조건인데 (고치기 전에는) 비관적 잠금이 없었다**(28.3.8절, 28.3.12절). Serializable이 그 몫을 지고 있었다(28.4.6절). 지금은 둘 다 `FOR UPDATE`를 쓴다.

### 28.4.4 교착과 고정 순서 잠금

28.3.12절의 추론을 실험으로 확인했다. **두 거래를 동시에 정산**한다. 한 번은 두 거래가 같은 방향(좌=left, 우=right), 한 번은 역할을 뒤집은 방향이다. 각 15회, 한 회마다 새 캐릭터와 새 아이템으로 시작한다. 한 쪽만 성사되고 다른 쪽은 아이템이 이미 넘어갔으므로 `NotFound`가 정답이다.

| DB | 같은 방향 ×15 | 뒤집은 방향 ×15 | 결과 |
| --- | --- | --- | --- |
| SQLite | 충돌 0 | 충돌 0 | 15회 모두 성사 1 + `NotFound` 1 |
| PostgreSQL | **직렬화 실패 15** | **직렬화 실패 15** | 같음 |
| MySQL | **교착 15** | **교착 15** | 같음 |

**두 방향 모두, 매 회 한 번씩 충돌이 났다.** 문서가 말한 "오름차순으로 잠가 역할이 뒤집혀도 같은 순서" 덕에 교착이 사라지지 않았다. 쓰기 순서는 같았는데도 읽기에서 이미 서로의 잠금을 쥐고 있었기 때문이다. 정합성은 지켜졌다. 희생된 쪽이 재시도에서 `NotFound`를 받았고 성사는 정확히 한 번이었다.

**임시 수정**으로 원인을 확인했다. 정산 트랜잭션 맨 앞에서 두 캐릭터의 행을 **ID 오름차순으로 `SELECT ... FOR UPDATE`** 하도록 고친 복사본이다(저장소에는 없다, 28.8절).

| DB | 같은 방향 | 뒤집은 방향 |
| --- | --- | --- |
| MySQL | 교착 15 → **3** | 교착 15 → **0** |
| PostgreSQL | 직렬화 실패 15 → 14 | 15 → 15 |

이 임시 수정은 이제 저장소에 들어갔다. DB 계약 검사의 반대 방향 동시 정산이 MySQL에서 교착 로그 없이 "하나만 성공"으로 끝났다(PostgreSQL은 이 환경에서 돌리지 못했다). MySQL에서는 문서가 말한 효과가 나타난다. 같은 순서로 **읽는 순간부터** 잠그면 잠금 승격 교착이 사라진다(남은 3건은 같은 영수증 표 틈에서 생긴 다른 교착으로 보이나 이 실험에서 확인하지 않았다). PostgreSQL에서는 효과가 없다. 선점 잠금이 요청을 줄 세우긴 하지만 Serializable에서는 기다리다 풀린 쪽이 이미 바뀐 행을 보면 어차피 `40001`이기 때문이다. **PostgreSQL에서 이 오류를 줄이려면 잠금 순서가 아니라 격리 수준이나 재시도 설계를 봐야 한다.**

> **교착을 줄이는 일반 원칙** 세 가지는 이 저장소의 거래 코드에 그대로 적용된다. 첫째, 여러 행을 잠글 때는 **어느 요청이든 같은 순서**로 잠근다(ID 오름차순). 둘째, **읽을 때부터** 쓸 것을 알면 처음부터 배타 잠금으로 읽는다(`FOR UPDATE`). 읽고 나서 올리는 순서가 교착의 가장 흔한 원인이다. 셋째, 트랜잭션을 **짧게** 한다(28.3.8절의 정적 자료 읽기를 밖으로 뺀 이유). 그리고 교착은 **일어난다고 가정**하고 재시도를 짠다. DB가 한쪽을 희생시켜 푸는 것이 정상 동작이다.

### 28.4.5 재시도의 한계

재시도는 경쟁을 푸는 수단이지만 한도가 있다. `RetryDatabaseFailureAsync`는 세 번만 시도한다. 요청이 한 행에 몰리면 이 한도가 정합성이 아니라 **가용성**을 깬다. **서로 다른 키 16건**을 동시에 보냈다. 골드가 충분해(160) 16건 모두 성공해야 정상이다.

| DB | 16건 중 성공 | 나머지 | DB 예외 횟수 | 합계 검산 |
| --- | --- | --- | --- | --- |
| SQLite | 16 | 0 | 0 | 일치 |
| MySQL | 16 (3회 모두) | 0 | 0~5 (교착) | 일치 |
| PostgreSQL | **5~8** (여섯 번 중) | `Unavailable` 8~11건 | 33~39 (직렬화 실패) | 일치 |

PostgreSQL에서는 **골드가 충분한데도 16건 중 절반 이상이 `Unavailable`**로 끝났다. 세 번씩 시도하는 동안 매번 다른 요청에 이겨 먹히기 때문이다. 합계 검산은 일치했다(성공한 만큼 아이템이 있고 골드가 빠졌다). **데이터는 안전하지만 사용자는 실패를 본다.** `Unavailable`은 "결과가 불확실하니 같은 요청으로 확인하라"는 뜻이라, 21.3.15절의 클라이언트 재시도가 맞물려 결국 처리되겠지만 DB 부하는 더 늘어난다.

**처치 보상은 한도에서 더 나쁘다.** 같은 캐릭터에게 서로 다른 키의 보상 16건을 동시에 보냈다(각 경험치 10·골드 5). `ProgressAsync`에 `FOR UPDATE`가 없어 MySQL에서는 읽고 올리는 잠금 승격 교착이 잦다.

| DB | 8건 | 16건 |
| --- | --- | --- |
| SQLite | 8 성공 | 16 성공 |
| PostgreSQL | 8 성공 | 9~15 성공, **1~7건 `DatabaseFailure`** |
| MySQL | 6~8 성공, 0~2건 `DatabaseFailure` | 9~11 성공, **5~7건 `DatabaseFailure`** |

성공한 건수만큼의 경험치·골드는 정확히 반영됐다(예: 9건 성공이면 경험치 +90, 골드 +45). 그러나 **실패한 보상은 그냥 사라진다.** 19장이 지적했듯 Field는 보상 요청이 실패하면 로그 한 줄만 남기고 재시도·보관을 하지 않는다. 한도를 넘는 경합이 곧 보상 소실이다. 현재는 한 캐릭터의 보상이 한 레인으로 차례로 오므로 이 숫자가 실제로 나올 일은 드물다. 다만 **DB 계층 자신은 이 경합을 견디지 못한다**는 것은 알아 둘 일이다.

### 28.4.6 격리 수준이 지고 있는 짐

28.3.1절에서 "이 저장소의 많은 경로가 SERIALIZABLE 한 줄에 기대고 있다"고 했다. 그 말을 증명하려고 임시 수정으로 `BeginWriteTransactionAsync`의 격리 수준만 낮춰(`CH28_ISOLATION`, 저장소 코드가 아니다) 같은 실험을 다시 돌렸다. **어느 경로가 조용히 깨지는가**를 본 것이다.

| 경로 | 잠금 | SERIALIZABLE (현재) | READ COMMITTED 로 낮추면 |
| --- | --- | --- | --- |
| 같은 키 동시 | 기본키 | 재시도 후 재생 | **정상** (중복키 분기가 동작) |
| 상점 구매, 서로 다른 키 | `FOR UPDATE` | 정확 (PostgreSQL은 재시도 많음) | **정확** (PostgreSQL·MySQL 모두 16건 합계 일치, 오류 0) |
| 처치 보상, 서로 다른 키 | 없음 | 정확 (경합이 크면 일부 실패) | **갱신 손실**: PostgreSQL 8건 동시 → 경험치 +70(기대 80), 16건 → +20(기대 160). MySQL(READ COMMITTED·REPEATABLE READ 모두) 8건 → +10(기대 80), 16건 → +10(기대 160) |
| 거래 정산 | 없음 | 성사 1 + `NotFound` 1 | **두 정산이 모두 성사**(15회 30건 모두 `Result 0`) |

보상은 **전부 성공 응답(`Result 0`)을 받고도 경험치가 사라졌다.** 16건 동시에 MySQL에서 160을 기대했는데 10만 올랐다. 거래 정산은 같은 두 캐릭터를 맞바꾸는 두 요청이 모두 성공했다. 한 아이템이 두 번 정산된 것이다.

이 표가 이 장에서 가장 중요하다. 이 저장소가 안전한 것은 **상점·우편·퀘스트 경로에서는 `FOR UPDATE`라는 이중 방어**가 있고, **보상·거래·장비·버리기 경로에서는 SERIALIZABLE 하나**가 있기 때문이다. 다음에 누군가 성능 때문에 격리 수준을 낮추거나(MySQL의 서버 기본값은 이미 REPEATABLE READ다) 새 DB 제품으로 옮기면서 설정을 다르게 하면 **테스트가 통과한 채로 재산이 틀어진다.** 그 변경을 막는 안전장치가 코드에도 테스트에도 없다. 해법은 두 가지다. 격리 수준에 기대는 경로에 **같은 잠금(`FOR UPDATE`)이나 조건부 `UPDATE`를 붙여 이중 방어**하는 것, 그리고 `BeginWriteTransactionAsync`가 Serializable이 아니면 기동을 거부하게 하고 "낮춘 격리 수준에서 동시 보상 실험"을 검증에 넣는 것이다.

**지금(고침, 단 "낮춘 격리 수준 실험"은 아직 검증에 없다).** 두 해법을 모두 넣었다.

- **이중 방어.** 처치 보상(`ProgressAsync`, 파티원 몫의 `MemberProgressAsync`)과 거래 정산(`OwnedGoldAsync`, 오름차순)이 `FOR UPDATE`로 읽는다. 장비 변경(`Version=`)·버리기(`Status=0`)·거래의 아이템 이전은 이미 조건부 `UPDATE`라 읽기 잠금 없이도 두 번째 요청이 0행으로 떨어진다. 상점·우편·퀘스트는 처음부터 `FOR UPDATE`였다.
- **기동 거부.** `IDatabaseDialect.VerifyWriteIsolationAsync`가 쓰기 트랜잭션 안에서 DB에 격리 수준을 물어(MySQL `SELECT @`, PostgreSQL `SHOW transaction_isolation`) `SERIALIZABLE`이 아니면 `WriteIsolationException`을 던진다. DBWorker는 시작할 때 이 검사를 하고 예외면 시작하지 않는다. DB에 닿지 못해 검사를 못 한 경우는 경고만 남기고 readiness가 따로 DB 접속을 본다. SQLite는 질의할 격리 수준이 없다(쓰기 트랜잭션이 `BEGIN IMMEDIATE`라 한 번에 하나뿐이다). DB 계약 검사가 SQLite·MySQL에서 이 검사를 통과하는 것을 확인했다.
- **남은 것.** 격리 수준을 일부러 낮춰 같은 동시 보상·정산 실험을 돌리는 검증(`CH28_ISOLATION` 같은 것)은 저장소에 없다. 그래서 `FOR UPDATE`를 빼도 Serializable이 가려 주어 계약 검사가 통과한다. 이중 방어가 실제로 읽기 잠금 하나로 성립하는지는 이 장의 임시 실험으로만 봤다.

---

## 28.5 제약 조건으로 하는 방어와 이 저장소의 공백

"DB가 마지막으로 거절한다"는 말은 거절할 제약이 **있을 때**만 성립한다. 이 저장소의 제약을 실제로 확인해 보면 다음과 같다.

| 제약 | 있는 곳 | 무엇을 막나 |
| --- | --- | --- |
| `UNIQUE` | `Character.Nickname`, `Guild.Name`, `CharacterEquipment.CharacterItemId` | 닉네임·길드 이름 중복, 한 아이템의 이중 장착 |
| 기본키 | `OperationReceipt.RequestId`, `CharacterSkill(CharacterId, SkillId)`, `CharacterQuest(CharacterId, QuestId)` | 같은 키의 영수증, 같은 스킬·퀘스트의 이중 기록 |
| 외래키 | `CharacterItem`·`CharacterRuntime`·`CharacterEquipment` → `Character` 등 | 없는 캐릭터를 가리키는 행 |
| `CHECK` | `IsDelete IN (0,1)`, `AccountId > 0`, `Version >= 0`, `SkillLevel >= 1`, `Permille BETWEEN 1 AND 1000` | 범위 밖의 플래그·버전·확률 |

**없는 것**이 문제다. 한 실험으로 확인했다. 세 DB에서 `UPDATE Character SET Gold=-5`와 `CharacterItem`에 `Quantity=0` 행 넣기를 각각 시도했다(임시 코드).

| DB | `Gold = -5` | `Quantity = 0` 행 | `CHECK (Gold >= 0)`가 있는 표에 `-5` |
| --- | --- | --- | --- |
| SQLite | **받아들임** | **받아들임** | 거절 (코드 `19/275`) |
| MySQL | **받아들임** | **받아들임** | 거절 (코드 `3819`) |
| PostgreSQL | **받아들임** | **거절** (`23514`) | 거절 (`23514`) |

- **`Character.Gold`에 `CHECK (Gold >= 0)`가 없었다(고침, 0011).** 세 DB 모두 음수 골드를 그대로 저장했다. 코드가 음수를 만들지 않는다는 **약속**만 있고 DB의 **보증**은 없다. 21.4.7절이 SQLite만 확인했고 여기서 세 DB 모두로 확장했다. 구매는 비교하고 빼므로 음수가 안 되지만, 우편 골드와 거래 골드는 더하기에 상한이 없고, 새 기능이나 운영 스크립트가 약속을 깨면 DB는 막지 못한다.
- **`CharacterItem.Quantity`의 `CHECK (Quantity >= 1)`은 PostgreSQL 마이그레이션에만 있다.** SQLite와 MySQL에는 없다(`0004_combat_game.sql`). 같은 열이 DB마다 다른 보증을 갖는 **방언 사이의 스키마 불일치**다. 이 불일치는 PostgreSQL에서만 `Quantity=0`을 막으므로, 개발에서 SQLite로 통과한 코드가 상용 PostgreSQL에서 다르게 동작할 수 있다는 뜻이고 반대 방향의 위험도 있다.
- **`Exp`·`Level`·`Hp`에도 범위 제약이 없다.** 코드가 음수나 상한을 만들지 않는다는 약속에 기댄다.
- **`CHECK` 위반은 `Other`로 분류된다.** 위 표의 코드(`3819`, `23514`, `275`)는 모두 `Classify`가 `Other`로 돌려준다. 즉 CHECK를 더하면 그 위반은 `FailFromDatabase`에서 `Unavailable`/`DatabaseFailure`가 되어 **재시도 대상이 된다.** 영구 오류를 세 번 시도하게 되므로, 제약을 보강할 때는 분류에 `CheckViolation`을 더하고 재시도에서 빼는 일을 함께 해야 한다.

제약은 **트랜잭션과 다른 층의 방어**다. 트랜잭션은 한 일을 쪼개지 않고, 격리는 일을 겹치지 않게 하지만 **그 일이 옳은 일인지는 모른다.** 옳은 일의 경계(`Gold >= 0`)를 DB에 알려 주는 것이 제약이다. 코드가 두 번 확인하는 비용으로 DB가 마지막 한 번을 거저 해 준다.

---

## 28.6 실패했을 때 일어나는 일

### 28.6.1 어디서 죽는가에 따라

정상 경로는 쉽다. 이 장의 장치들은 실패를 위해 있다. 요청 하나가 DBWorker에서 처리되는 동안 프로세스나 연결이 끊기는 지점별로 DB 상태와 클라이언트의 처지를 정리하면 다음과 같다.

| 끊기는 지점 | DB의 상태 | 로그·랭킹 | 클라이언트가 아는 것 | 재전송하면 |
| --- | --- | --- | --- | --- |
| 트랜잭션을 열기 전 | 변화 없음 | 없음 | 아무것도 모른다(응답 없음) | 처음부터 정상 실행 |
| 영수증 예약 이후, 본체 도중 | **전부 롤백**(영수증 포함) | 없음 | 응답 없음 | 처음부터 정상 실행 |
| 영수증 완료 이후, `COMMIT` 직전 | 전부 롤백 | 없음 | 응답 없음 | 처음부터 정상 실행 |
| `COMMIT` 도중(연결이 끊김) | **커밋됐는지 불확실** | 없음 | 응답 없음 | 커밋됐다면 재생, 아니면 정상 실행 |
| 커밋 직후, 로그 큐에 넣기 전 | **커밋됨** | **유실** | 응답 없음 | 재생 (로그는 이미 유실) |
| 로그를 넣은 뒤, 응답 전 | 커밋됨 | 큐에 있음 | 응답 없음 | 재생 |
| 응답 뒤 | 커밋됨 | 큐에 있음 | 성공 | (재전송 없음) |

```mermaid
flowchart TD
  A[요청 도착] --> B[BEGIN]
  B --> C[영수증 조회·예약]
  C --> D[소유권 확인·본체]
  D --> E[영수증 완료]
  E --> F{COMMIT}
  F -->|성공| G[로그·랭킹 큐에 넣기]
  G --> H[응답 전송]
  B -.죽음.-> R1[변화 없음]
  C -.죽음.-> R2[전부 롤백]
  D -.죽음.-> R2
  E -.죽음.-> R2
  F -.연결 끊김.-> U[커밋 여부 불확실]
  U --> RP[재전송: 영수증이 있으면 재생, 없으면 새로 실행]
  F -.성공 직후 죽음.-> L[변경은 남고 로그·랭킹은 유실]
  H -.응답 유실.-> RP2[재전송: 영수증 재생]
```

네 번째 줄(`COMMIT` 도중 연결이 끊김)이 이 설계가 가장 값어치를 하는 곳이다. 클라이언트도 DBWorker도 **커밋이 성공했는지 모른다.** 영수증이 없었다면 "다시 보내도 되는가"에 답할 수 없다. 영수증이 있기에 모르는 채로 다시 보내도 된다. 커밋됐다면 재생되고, 아니라면 처음부터 실행된다. [도출] 이 순간을 실제로 만들려면 커밋 도중 네트워크를 끊어야 하는데 이 장에서는 돌려 보지 못했다. 아래 28.6.4절은 그 다음 순간(커밋 뒤 응답 유실)을 재현했다.

### 28.6.2 부분 커밋이 없는지 확인한다 (실패 주입)

"트랜잭션이니 부분 커밋은 없다"를 믿는 대신 확인했다. 21장이 "구매 도중 실패 주입 롤백 검사가 없다"고 쓴 공백이다. 구매는 **아이템 INSERT를 먼저 하고 골드 UPDATE를 나중에 한다**(28.3.6절). 그래서 골드 `UPDATE`에서만 실패하게 만들면 **이미 INSERT된 아이템 행이 같이 사라지는지** 볼 수 있다. DB 트리거로 `Character.Gold`를 바꾸려는 `UPDATE`가 예외를 던지게 했다(임시, 저장소 코드 아님).

```sql
-- SQLite
CREATE TRIGGER ch28_fail BEFORE UPDATE OF Gold ON "Character" BEGIN SELECT RAISE(ABORT, 'injected'); END;
-- PostgreSQL
CREATE FUNCTION ch28_fail() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'injected'; END $$ LANGUAGE plpgsql;
CREATE TRIGGER ch28_fail BEFORE UPDATE OF "Gold" ON "Character" FOR EACH ROW EXECUTE FUNCTION ch28_fail();
-- MySQL
CREATE TRIGGER ch28_fail BEFORE UPDATE ON `Character` FOR EACH ROW BEGIN IF NEW.Gold <> OLD.Gold THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='injected'; END IF; END
```

*(임시 실험의 SQL이다. 저장소에 없다.)*

세 DB 모두 같은 결과였다.

```text
[e2] 트리거로 골드 UPDATE 실패 주입 result=9(Unavailable) elapsed=96~134ms 가방(2104)=0 DB골드=100 영수증 증가=0 지표: database.errors[kind=Other]=3 transaction.retries=2
[e2] 트리거를 지운 뒤 같은 키 재전송 result=0(None) gold=90 가방(2104)=1 DB골드=90
```

- **아이템 INSERT는 롤백됐다.** 가방에 2104가 0개이고, 골드는 100 그대로이고, **영수증 행은 하나도 늘지 않았다.** 부분 커밋이 없다.
- 이 오류는 영구적이었는데도(`Kind=Other`) **세 번 시도했다**(재시도 2회, 약 100~130ms). 28.3.7절의 약점이다.
- 트리거를 지우고 **같은 키로 다시 보내자 새로 실행되어 성공**했다. 실패가 영수증에 남지 않았기 때문이다.

같은 이유로, 골드가 모자라 실패한 요청(`NotEnoughGold`)은 영수증을 남기지 않았고(영수증 증가 0), 골드를 채우고 같은 키로 다시 보내자 성공(영수증 증가 1)했다. **영수증은 성공의 기억이고, 실패는 매번 새로 판정된다.** 장점은 일시적인 사유(골드 부족, 용량 부족)가 풀린 뒤 같은 키로 재시도해도 된다는 것이고, 단점은 **같은 실패가 영수증으로 캐시되지 않는다**는 것이다. 이 요청은 소유권 확인과 검사를 매번 다시 한다.

버전과 영수증의 상호작용도 확인했다(`CharacterRepository.SaveAsync`). 같은 요청 번호 R1을 응답 유실로 다시 보내면 영수증이 응답을 재생해 `StateVersion`이 그대로 1이었고(`Result 0`), **새 번호 R2로 같은 내용·같은 `ExpectedVersion`을 보내자 `VersionConflict`**였다. 18장이 지적한 영구 `VersionConflict`가 이것이다.

### 28.6.3 영수증만 남고 변경이 없는 일이 있는가

없다. 영수증 예약·변경·영수증 완료·커밋이 **같은 트랜잭션**이기 때문이다. 위 실험에서 변경이 실패했을 때 영수증도 없었다. 반대(변경은 있는데 영수증이 없는 경우)도 없다. 영수증 완료 `UPDATE`가 실패하면 변경도 같이 롤백된다. 그래서 영수증 표와 변경 표는 **서로 외래키 없이도 일치한다.**

주의할 예외가 있다. **영수증을 아예 쓰지 않는 경로**는 그 보증이 없다. 이런 경로들이다.

| 경로 | 멱등의 근거 | 재전송했을 때 |
| --- | --- | --- |
| `AcquireAsync`(writer lease 획득) | `WHERE OwnerId IS NULL OR 만료` 조건 | 같은 주인이 유효 lease 중 다시 부르면 `Busy` (실측, 28.8절 실습) |
| `ReleaseAsync` | `WHERE OwnerId=@owner AND OwnerEpoch=@epoch` | 두 번 불러도 같다(조건부) |
| `SocialRepository`(친구·길드) | `UNIQUE`·기본키 | 중복이면 `AlreadyExists`. 교착·직렬화 실패는 **재시도 없이** `Unavailable`로 끝난다 |
| NPC 저장·lease | `StateVersion`, `OwnerEpoch` | 낡은 버전은 `VersionConflict` |

경로마다 "같은 요청이 두 번 오면"의 답이 다르다. 전부 영수증으로 통일하면 단순해지지만 영수증이 필요 없는 곳(자연 멱등)까지 행을 쌓는 비용이 있다. 이 저장소는 **재화·소유물이 걸린 경로에만** 영수증을 쓴다.

### 28.6.4 커밋 뒤 응답이 사라지면 (실측)

가장 흔한 실패다. 구매를 한 번 실행하고 **응답을 버린 것**으로 응답 유실을 흉내 냈다. 그리고 같은 요청을 다시 보냈다.

```text
[e1] 1차 구매 result=0(None) gold=990 가방(2104)=1 영수증=1
[e1] 응답 유실 뒤 같은 요청 재전송 result=0(None) gold=990 가방(2104)=1 영수증=1 DB골드=990
[e1] (대조) 응답이 사라졌다고 새 키로 다시 사면 result=0(None) gold=980 가방(2104)=2 -> 영수증은 '같은 키'만 막는다
[e1] 같은 키, 다른 내용(ItemCode) result=12(RequestConflict)
[e1] 같은 키, 다른 종류(mail-claim) result=12(RequestConflict)
```

세 DB가 같은 출력이었다. 같은 키 재전송은 골드 990과 가방 1개 그대로 `Result 0`을 돌려받았고 영수증도 1행이다. 같은 키에 다른 내용이나 다른 종류를 보내면 `RequestConflict`다. **새 키로 다시 사면 두 번째 구매가 일어난다**(골드 980, 가방 2개). 이것이 영수증이 못 막는 첫 번째다. 21.5.1절은 Field의 결과 번호가 섞여 클라이언트가 새 키로 재시도하게 되는 경로를 보였다. 영수증이 아무리 완벽해도 **호출자가 같은 키로 재시도하지 않으면** 소용이 없다.

### 28.6.5 영수증이 만료된 뒤 (실측)

`OperationReceiptCleanup.PruneAsync`를 보관 기간 14일로 돌렸다. 영수증 둘의 `CompletedAtUnixMs`를 각각 15일 전, 13일 전으로 고쳐 놓았다.

```text
[e8] 정리 전 두 영수증=2 (15일 전 1건, 13일 전 1건) 가방(2104)=2 골드=980
[e8] PruneAsync(보관 14일) 뒤 두 영수증=1
[e8] 15일 전 키 재전송 result=0(None) gold=970 / 13일 전 키 재전송 result=0(None) gold=980 -> 가방(2104)=3 DB골드=970
```

15일 된 영수증만 지워졌다. 그 키를 재전송하자 **본체가 다시 실행되어** 골드가 980에서 970이 되고 가방에 아이템이 하나 더 생겼다. 13일 된 키는 재생됐다(골드 응답 980, DB는 그대로). **이것이 영수증이 못 막는 두 번째다. 보관 기간이 곧 멱등의 유효 기간이다.** 클라이언트의 재시도가 며칠을 넘지 않는다는 가정이 있어야 14일이 맞다.

### 28.6.6 백업과 복구는 영수증을 어떻게 다루나

영수증은 변경과 **같은 DB**에 있으므로 백업·복구에서 한 덩어리로 움직인다. 복구한 시점의 DB에 어떤 변경이 있으면 그 변경의 영수증도 있고, 없으면 영수증도 없다. 복구 뒤 클라이언트가 같은 요청을 재전송하면 변경이 있는 쪽은 재생되고, 복구로 사라진 쪽은 새로 실행된다. 어느 쪽이든 변경과 영수증이 어긋나지 않는다. [도출] 이 점이 영수증을 Redis나 별도 DB에 두지 않고 Game DB에 둔 값이다. 반대로 **같은 사건이 여러 저장소에 걸친 흔적은 따로 복구된다.** Log DB의 게임 로그, Redis의 랭킹·티켓은 Game DB의 복구 시점과 맞지 않을 수 있다. 시점 복구 절차와 이 고려는 [운영 런북 4.3절](../../docs/operations-runbook.md)과 [33장](../part7-operations/ch33-deploy-shutdown-backup.md)에서 다룬다.

### 28.6.7 lease를 잃은 뒤의 재생과 낡은 응답 (실측)

28.3.3절에서 영수증 조회가 소유권 확인보다 앞이라고 했다. 이를 실험으로 확인했다. 구매를 하고 `LeaseExpiresAtUnixMs`를 0으로 만들어 lease를 만료시킨 뒤, 옛 키를 재전송하고, 새 키로도 구매했다.

```text
[e1] 그 사이 골드를 5로 바꾼 뒤 재전송 -> 재생 응답의 gold=990 (저장해 둔 값), DB골드=5
[e1] lease 만료 뒤: 옛 키 재전송 result=0(None) / 새 키 result=9(Unavailable)
```

- **lease가 만료된 뒤에도 옛 키는 `Result 0`으로 재생된다.** 변경이 없으므로 안전하다. 새 키는 `Unavailable`로 거절된다.
- **재생된 응답은 저장 당시의 값이다.** DB 골드를 5로 바꿔 놓고 재전송하자 응답은 여전히 `gold=990`이었다. 클라이언트가 재생 응답의 `Gold`를 "지금 골드"로 믿고 화면을 그리면 낡은 값을 그린다. 21장이 "가방과 골드는 DB에서 다시 읽은 값"이라고 쓴 것은 이 때문이다. 재생 응답은 "그 요청이 성공했다"는 사실이지 "현재 상태"가 아니다.

lease가 만료된 상태의 구매는 `Unavailable`을 돌려주고 그 때문에 **재시도 루프가 두 번 더 돈다**(실측: 재시도 2회, 100ms 안팎). 반면 처치 보상은 같은 상황에서 `OwnershipMismatch`를 즉시 돌려줬다(재시도 0). 업무 실패(lease 불일치)를 일시 오류와 같은 결과 코드로 표현한 탓이다(28.3.7절).

---
## 28.7 이 저장소가 단순화한 것과 못 한 것, 코드에서 찾은 약점

### 28.7.1 상용과의 거리

이 저장소는 "재화가 한 번만 반영되고, 중간에 죽어도 반쯤 끝나지 않는" 것까지는 실제로 만들었다. 상용이라면 그 위에 다음을 더 한다.

| 주제 | 이 저장소 | 상용이라면 | 이 장의 근거 |
| --- | --- | --- | --- |
| **아웃박스 패턴** | 커밋 뒤 메모리 큐에 로그를 넣는다. 가득 차면 버리고 프로세스가 죽으면 유실 | 변경과 같은 트랜잭션에 "보낼 사건"을 행으로 남기고, 별도 일꾼이 전달과 재전송을 맡는다. 로그·랭킹·알림·후속 처리가 커밋과 어긋나지 않는다 | 28.3.8, 28.3.13, 28.6.1 |
| **재화 원장** | `Character.Gold`를 직접 고치고, 변동 로그는 손실을 허용하는 Log DB에 쌓는다 | 변동량·잔액·사유·요청 키를 **추가 전용 원장 행**으로 같은 트랜잭션에 남긴다. 잔액은 원장의 합계(또는 그 투영)이고 어긋나면 원장이 진실이다. 정산·CS 복구의 근거가 된다 | 28.5, 28.6.5 |
| **이벤트 소싱** | 상태가 진실이고 사건은 파생 | 사건이 진실이고 상태는 사건의 투영. 재현성은 좋지만 모든 투영·보존 비용을 낳는다([`single-writer-and-consistency.md`](ch27-single-writer-lease-epoch.md)도 같은 판단을 적었다) | 28.7.1 |
| **멱등 키 설계** | 서버(Field·LoginServer)가 키를 만들고, 지문은 요청 객체 전체의 JSON이다. 키는 14일 뒤 사라진다 | 클라이언트가 키를 만들어 같은 키로 재시도한다. 지문에 넣을 필드를 DTO와 분리해 고정하고(버전 호환), 키의 유효 기간을 계약으로 정한다 | 28.3.5, 28.6.5 |
| **재시도 정책** | 결과 코드 하나를 보고 3회, 20ms·40ms 백오프. 여섯 곳에 복사됨 | 오류 분류(교착·직렬화 실패·Busy)만 재시도하고, 총 시한과 서킷 브레이커를 두며, 공통 도우미 하나로 둔다 | 28.3.7, 28.4.5 |
| **동시성의 방어 깊이** | 상점·우편·퀘스트·보상·거래 정산은 `FOR UPDATE`, 장비·버리기는 조건부 `UPDATE`(고치기 전에는 보상·거래·장비·버리기가 Serializable 하나) | 격리 수준을 낮춰도 깨지지 않게 **모든 읽고-쓰는 경로에 조건부 UPDATE나 명시 잠금**을 둔다. 격리 수준은 안전망이다 | 28.4.6 |
| **분산 트랜잭션** | 단일 Game DB 트랜잭션. 샤딩하면 거래·파티 보상이 샤드를 넘는다 | 사가 + 멱등 영수증. 2PC는 조정자 장애가 데이터 잠금이 되므로 피한다 | 28.3.13, [`character-sharding-scope.md`](../../docs/production-gap.md#sharding-scope) |
| **제약** | `UNIQUE`·`FK`·몇몇 `CHECK`. `Gold`에 없음 | 재화·수량 열에 `CHECK`, 오버플로 방지, 방언 간 스키마 동일성을 검사하는 도구 | 28.5 |
| **관측** | 재시도·DB 오류 종류 지표는 있다(`dbworker.transaction.retries`, `dbworker.database.errors{kind}`) | 교착·직렬화 실패·재시도 소진 비율에 알림 임계와 대시보드를 둔다([32장](../part7-operations/ch32-observability.md)) | 28.3.7 |

### 28.7.2 코드와 문서가 어긋난 곳

- **영수증 키**: [`docs/single-writer-and-consistency.md`](ch27-single-writer-lease-epoch.md)의 `(종류, RequestId)`는 실제와 다르다. 기본키는 `RequestId` 하나다(28.3.2절).
- **거래의 잠금 순서**: 같은 문서의 "거래의 두 캐릭터는 항상 CharacterId 오름차순으로 잠가 역할이 뒤집혀도 교착 순서를 같게 한다"는 `UPDATE` 순서에만 맞고 앞선 읽기에는 잠금이 없다. 실험에서 MySQL은 두 방향 모두 매 회 교착이 났다(28.4.4절).
- **재시도 조건**: 같은 문서의 "일시 오류 재시도는 명령이 조건부 UPDATE나 영수증으로 안전할 때만 한다"는 코드와 다르다. 재시도 루프는 오류 종류를 보지 않고 결과 코드 하나만 본다. 영수증이 없는 경로(`Acquire`)와 영수증 대신 조건으로 안전한 경로(`Npc`)도 같은 루프에 묶여 있다(28.3.7절).
- **"예약 중인 영수증"**: 같은 문서의 "예약 중인 영수증은 경쟁 요청을 막고"는 영속 상태가 있다는 뜻으로 읽히지만 예약 행은 커밋 전에는 남에게 보이지 않는 잠금이다(28.3.4절).
- **`ReserveReceiptAsync`의 주석**: "같은 RequestId가 이미 진행 중이다"는 격리 수준이 낮을 때의 모습이다. 이 저장소의 기본(Serializable)에서는 이 분기가 한 번도 타지 않았다(28.4.1절).
- **PostgreSQL 계약 검사**: [`docs/scale-out.md`](../part7-operations/ch31-scale-out.md)는 DB 계약 검사가 SQLite·MySQL 8.0·PostgreSQL 18.6에서 전 항목 통과한다고 적는다. 이 장을 쓸 때는 PostgreSQL이 퀘스트 완료 검사에서 실패해 문서와 어긋났다. 그 뒤 `SqlIdentifiers`에 두 이름이 더해져(28.3.11절) 지금은 문서와 코드가 맞는다.
- **`DB 시각 기준`**: 문서의 "애플리케이션 머신 시계끼리 맞는다고 가정하지 않는다"는 lease 판정에 맞다. 영수증의 `CompletedAtUnixMs`와 정리의 기준은 앱 서버 시계다(둘이 서로 맞으므로 지금은 해가 없다).

### 28.7.3 이 장에서 찾은 약점 (우선순위 순)

1. **[고침 — 단 낮춘 격리 수준 실험은 검증에 없다] 격리 수준에 기대는 경로가 많고 그 가정을 지키는 장치가 없던 것.** 보상·거래에 `FOR UPDATE`를 더했고 DBWorker가 시작할 때 격리 수준을 확인한다(28.4.6).  
   고치기 전의 설명: 보상·거래 정산·장비 변경·버리기는 Serializable 하나가 갱신 손실을 막는다. READ COMMITTED로 낮추면 처치 보상은 성공 응답을 받고도 경험치가 사라지고(8건 동시 → +10/80), 거래 정산은 두 요청이 모두 성사됐다(실측, 28.4.6절). MySQL 서버의 기본 격리 수준은 이미 REPEATABLE READ다. 이중 방어(`FOR UPDATE` 또는 조건부 `UPDATE`)와 "Serializable이 아니면 기동 거부" 검사가 필요하다.
2. **[고침] PostgreSQL에서 퀘스트 완료가 전부 실패했다.** `QuestRepository`의 `SqlIdentifiers`에 `LevelExp`·`NeedExp`가 빠져 `relation "levelexp" does not exist`가 났고, DB 계약 검사가 PostgreSQL에서 실패했다(실측). 저장소가 두 이름을 목록에 더했고 세 엔진 검사가 통과한다. 남은 약점은 같은 식의 누락이 다시 생길 수 있다는 점이다. 이를 막으려면 목록을 손으로 쓰지 않고 SQL에서 뽑거나, 세 DB 검사를 정기적으로 돌려야 한다.
3. **[높음] 재시도 정책이 오류의 종류를 보지 않는다.** 영구 오류(제약 위반 `Other`)도 세 번 시도하고(실측: 약 100ms), lease 불일치를 `Unavailable`로 표현한 경로는 재시도 두 번을 낭비한다. 같은 함수가 여섯 저장소에 복사되어 있어 고치려면 여섯 곳을 고쳐야 한다.
4. **[중간, 보상은 고침] 재시도 한도(3회)가 경합에서 가용성을 깬다.** PostgreSQL에서 골드가 충분한 16건 동시 구매 중 8~11건이 `Unavailable`로 끝났다. 처치 보상은 고치기 전에는 실패 시 재시도·보관이 없어 한도를 넘는 경합이 곧 소실이었다(MySQL 16건 중 5~7건, 19장). 지금은 Field가 같은 `RequestId`로 약 1분 재시도하고 끝내 못 넣으면 요청 내용을 오류 로그에 남긴다(19.5.1). 상점의 3회 한도는 그대로다(클라이언트가 같은 `CommandId`로 재확인한다).
5. **[고침] 거래 정산은 읽기에 잠금이 없고 lease도 보지 않던 것.** MySQL에서 매 정산이 교착을 한 번씩 겪고 재시도로 흡수했다. 지금은 선잠금(오름차순 `FOR UPDATE`)과 lease 확인이 저장소에 있다. MySQL 계약 검사에서 교착 없이 지나갔다(PostgreSQL은 효과가 없다고 했고 이 환경에서 돌리지 못했다).
6. **[중간, Gold는 고침] 제약 공백.** `Character.Gold`에 `CHECK (Gold >= 0)`가 없어 세 DB 모두 음수를 받던 것은 game 마이그레이션 `0011_character_gold_check`로 막았다(SQLite는 트리거). 가산은 `GoldMath.TryAdd`가 넘침을 거절한다. `CharacterItem.Quantity`의 `CHECK`는 여전히 PostgreSQL에만 있다. `CHECK` 위반은 `Other`로 분류되어 재시도 대상이 된다.
7. **[중간] 영수증의 한계 세 가지.** 보관 14일이 멱등의 유효 기간이고(15일 된 키는 재실행), 재생 응답은 저장 당시의 값이고(골드 990 vs DB 5), 지문이 DTO의 모양에 묶여 있다(롤링 배포 중 [도출]).
8. **[중간] 커밋 뒤 부수 효과는 유실될 수 있다.** 로그 큐는 가득 차면 버리고 프로세스가 죽으면 사라진다. `item_loss`처럼 운영 도구가 복구의 근거로 쓰는 로그도 같은 길이다. 아웃박스가 아니다.
9. **[낮음] 자잘한 것.** 영수증 `CompletedAtUnixMs`는 앱 시계다. MySQL 방언에는 `SerializationFailure` 매핑이 없다. `SocialRepository`는 영수증도 재시도도 없어 교착·직렬화 실패가 그대로 `Unavailable`이 된다. 파티원 몫은 lease도 보지 않고 잠그지도 않는다. 같은 상황(lease 불일치)이 저장소마다 `Unavailable`·`NotFound`·`OwnershipMismatch`로 다르게 표현된다.
10. **[낮음] 이 장의 방어를 시험하는 코드가 얇다.** 격리 수준을 낮춘 실행, 교착·직렬화 실패 후 재시도 소진, 영수증 만료 뒤 재전송, 구매 도중 실패 주입의 롤백을 시험하는 검사가 없다. 동시 구매·재생·충돌 시험은 계약 검사에 있지만 세 DB를 정기적으로 돌리는 장치가 없어 PostgreSQL의 퀘스트 결함이 드러나지 않은 채 남았다([35장](../part7-operations/ch35-testing.md)).

---

## 28.8 직접 해 보기

이 절의 실습은 대부분 **세 DB**에서 돌려야 의미가 있다. 표시: **[직접 실행]**은 이 장을 쓰며 실제로 돌려 얻은 출력, **[도출]**은 코드에서 끌어낸 기대값(돌려 보지 않음)이다.

### 28.8.0 실습장 준비

SQLite는 준비할 것이 없다. MySQL과 PostgreSQL은 둘 중 한 방법으로 준비한다.

- **저장소 스크립트**: `tools/local/Invoke-DatabaseProviderChecks.ps1`이 두 DB를 임시로 띄워 계약 검사를 돌리고 내린다(`docs/usage.md`). 계약 검사만 돌리려면 이것이 가장 쉽다. Redis가 필요하다.
- **직접 띄우기**(이 장에서 한 방법). 데이터 디렉터리와 포트는 다른 프로세스와 겹치지 않게 임의로 잡는다.

```powershell
# PostgreSQL 무설치판 (경로는 자기 환경에 맞춘다)
& "<pg>\bin\initdb.exe" "--pgdata=<pgdata>" --username=postgres --auth=trust --encoding=UTF8 --locale=C
& "<pg>\bin\postgres.exe" -D "<pgdata>" -p <pg포트> -h 127.0.0.1        # 별도 창이나 백그라운드로
# MySQL 8.0
& "<mysql>\bin\mysqld.exe" --initialize-insecure "--basedir=<mysql>" "--datadir=<mysqldata>"
& "<mysql>\bin\mysqld.exe" "--basedir=<mysql>" "--datadir=<mysqldata>" --port=<mysql포트> --bind-address=127.0.0.1 --mysqlx=0
```

*(집필 중 쓴 명령을 일반화한 것이다. 경로·포트는 환경마다 다르다.)*

각 DB 안에 데이터베이스 다섯 개(`db03_account`, `db03_master`, `db03_game1`, `db03_game2`, `db03_log`)를 만든다. MySQL은 `CHARACTER SET utf8mb4 COLLATE utf8mb4_bin`으로 만든다. 그리고 연결 문자열을 환경변수 열 개로 넘긴다. 이름 규칙은 `MMORPG_DB03_{MYSQL|POSTGRESQL}_{ACCOUNT|MASTER|GAME1|GAME2|LOG}`이다.

```powershell
$env:MMORPG_DB03_POSTGRESQL_GAME1 = "Host=127.0.0.1;Port=<pg포트>;Username=postgres;Password=;SSL Mode=Disable;Database=db03_game1;"
$env:MMORPG_DB03_MYSQL_GAME1      = "Server=127.0.0.1;Port=<mysql포트>;User ID=root;Password=;SslMode=None;Database=db03_game1;"
# 나머지 account·master·game2·log도 같은 모양으로
```

마친 뒤에는 **자신이 띄운 프로세스만** 종료하고 데이터 디렉터리를 지운다.

### 실습 1. DB 계약 검사를 세 DB에서 돌린다 [직접 실행]

```powershell
dotnet run --project tests/ImplementationChecks -- --provider sqlite     --database-only
dotnet run --project tests/ImplementationChecks -- --provider mysql      --database-only
dotnet run --project tests/ImplementationChecks -- --provider postgresql --database-only
```

`--database-only`는 Redis 검사를 건너뛴다. 동시 구매(`DatabaseContractVerification.cs`의 469~474행), 같은 키 동시 저장 재생, 같은 키 다른 내용 충돌, 거래 두 방향 동시 정산이 이 안에서 돈다.

```csharp
        var concurrentReplay = await Task.WhenAll(
            repository.SaveAsync(save, CancellationToken.None),
            repository.SaveAsync(save, CancellationToken.None));
        Require(concurrentReplay.All(result => result.Result == 0)
                && concurrentReplay.Select(result => result.Data?.StateVersion).Distinct().Count() == 1,
            $"idempotency: concurrent save replay changed the result: {string.Join(',', concurrentReplay.Select(result => $"{result.Result}:{result.Data?.StateVersion}"))}");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:720-725`*


같은 `RequestId`의 저장을 **동시에 둘** 보내 둘 다 성공하고 결과 버전이 하나인지 본다. 이것이 28.4.1절의 시험이다.

결과는 이랬다.

| DB | 결과 |
| --- | --- |
| SQLite | **통과** (약 9초). `DB03 all except Redis contract checks passed for Sqlite.` |
| MySQL 8.0.42 | **통과** (네 번 모두, 약 17초). 로그에 교착(`Kind: Deadlock`)이 한두 건씩 찍히고 재시도로 흡수됐다 |
| PostgreSQL 18.6 | (고치기 전) **실패.** `InvalidOperationException: Full bag lost protected boss reward.`. 로그에 직렬화 실패(`40001`)가 세 건(거래·상점·우편 수령의 동시 검사) 찍혔고 그것은 재시도로 흡수됐다. 지금 저장소에서는 통과한다 |

PostgreSQL 실패의 원인은 오류 메시지가 가려서 바로는 안 보인다. 검사가 `QuestRepository`를 로거 없이 만들어서 `FailFromDatabase`의 로그가 버려진다. 복사본에서 로거를 붙이자 `42P01: relation "levelexp" does not exist`가 나왔다(28.3.11절). 복사본의 `SqlIdentifiers`에 `"LevelExp", "NeedExp"`를 더하자 **PostgreSQL도 통과**했다(`DB03 all except Redis contract checks passed for PostgreSql.`). 이 장을 쓸 때는 저장소에 이 수정이 없었고, 그 뒤 저장소에도 같은 수정이 들어가 지금은 원본 그대로 세 엔진이 통과한다. 위 표의 PostgreSQL 실패는 고치기 전의 실측이다. 이 결함이 어떤 메시지로 가려지는지(검사가 로거 없이 저장소를 만들어 원인이 안 보인다), 그리고 로거를 붙이면 어떻게 드러나는지를 직접 겪어 보는 것이 이 실습의 요점이다.

### 실습 2. 임시 실험 코드를 준비한다 [직접 실행]

이 장의 [직접 실행] 숫자는 아래 임시 코드에서 나왔다. **저장소에 없는 코드다.** `tests/ImplementationChecks`를 **같은 깊이의 폴더로 복사**하고(상대 경로 `ProjectReference`가 그대로 맞는다) 복사본에서만 작업한다(원본은 고치지 않는다). 복사본에 파일 하나(`Ch28Probe.cs`)를 더하고 `Program.cs` 맨 위에 분기를 넣는다.

```csharp
// 임시 코드 (저장소에 없음): Program.cs의 requestedProvider 줄 바로 아래
if (args.Contains("--ch28", StringComparer.Ordinal))
{
    await DatabaseContractVerification.Ch28RunAsync(requestedProvider, GetArgument(args, "--run", "e1").Split(','));
    return;
}
```

`Ch28Probe.cs`는 `DatabaseContractVerification`의 `partial` 한 조각이라 그 클래스의 비공개 도우미(`CreateOptions`, `SeedAsync`, `CreateCharacterAsync` 등)를 그대로 쓴다. 뼈대는 이렇다. 마이그레이션을 올리고 시드를 넣고 저장소 객체를 만든 뒤 실험 이름별로 분기한다. 재시도·DB 오류 횟수는 `System.Diagnostics.Metrics`의 `MeterListener`로 센다.

```csharp
// 임시 코드 발췌 (저장소에 없음): DBWorker 지표를 세는 도우미
private sealed class Tally : IDisposable
{
    private readonly MeterListener _listener = new();
    public readonly ConcurrentDictionary<string, long> Counts = new();

    public Tally()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "MMORPG.DBWorker") listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var key = instrument.Name + string.Concat(tags.ToArray().Select(tag => $"[{tag.Key}={tag.Value}]"));
            Counts.AddOrUpdate(key, value, (_, old) => old + value);
        });
        _listener.Start();
    }
}
```

```csharp
// 임시 코드 발췌 (저장소에 없음): 실험 1. 응답 유실 뒤 재전송, 새 키, 충돌
var request = Buy(id, owner, epoch);                       // ShopCommandRequestData, CommandId = 새 GUID
var first   = await c.Economy.ShopAsync(request, default);
var replay  = await c.Economy.ShopAsync(request, default); // 응답을 버렸다고 치고 같은 요청을 다시
var newKey  = await c.Economy.ShopAsync(Buy(id, owner, epoch), default); // 새 키: 두 번째 구매
var changed = Buy(id, owner, epoch, request.CommandId); changed.ItemCode = 2101;
var conflict = await c.Economy.ShopAsync(changed, default); // 같은 키, 다른 내용
```

실험은 번호로 고른다. `dotnet run --project <복사본> -- --provider postgresql --ch28 --run e1,e2,e3`처럼 부른다.

| 번호 | 하는 일 | 이 장의 절 |
| --- | --- | --- |
| e1 | 응답 유실 뒤 재전송, 새 키, 충돌, 종류 충돌, lease 만료 뒤 재생 | 28.6.4, 28.6.7 |
| e2 | 골드 부족 실패와 같은 키 재전송, 트리거로 중간 실패 주입 | 28.6.2 |
| e3 | 같은 키 동시 2·8·16건 | 28.4.1 |
| e4 | 다른 키 동시 8·16건(골드 부족·충분) | 28.4.5 |
| e5 | 격리 수준 × 읽기 방식 격자(원시 SQL) | 28.4.2 |
| e6 | 거래 두 방향 동시 정산 ×15 (`CH28_TRADE_LOCK=1`이면 선잠금 수정본) | 28.4.4 |
| e7 | `Gold=-5`, `Quantity=0`, `CHECK` 위반 코드와 분류 | 28.5 |
| e8 | 영수증 정리와 15일·13일 된 키 재전송 | 28.6.5 |
| e9 | 길드 이름 동시 생성, 이상 징후 업서트 동시 | 28.3.10 |
| e10 | 저장 재전송(같은 번호·새 번호), 같은 소유자의 재획득 | 28.3.9, 28.6.3 |
| e11 | 잠금 없는 나쁜 예 동시 8건 | 28.4.2 |
| e12 | lease 만료 상태의 구매와 보상 | 28.3.7 |
| e13 | 처치 보상 동시 8·16건(경험치·골드 합계 검산) | 28.4.5, 28.4.6 |

`CH28_ISOLATION=RC`(또는 `RR`)를 주면 `DatabaseDialect.BeginWriteTransactionAsync`가 그 격리 수준을 쓰도록 복사본의 해당 줄을 바꿔 둔 경우의 실험이다(28.4.6절).

### 실습 3. 영수증 재생·충돌·만료 [직접 실행]

e1, e8을 세 DB에서 돌린다. **기대값**(28.3.4~28.3.5절에서 도출): 같은 키 재전송은 재생(골드·가방 그대로), 같은 키에 내용·종류가 다르면 `RequestConflict`(12), 새 키는 두 번째 구매, 정리 뒤 15일 된 키는 재실행. **관찰**: 세 DB 모두 기대와 같았다(28.6.4~28.6.5절의 출력). 확인할 것 하나를 더 해 보자. e1이 만든 영수증 행을 직접 조회한다.

```sql
SELECT RequestId, Operation, LEFT(PayloadHash, 12), CompletedAtUnixMs FROM OperationReceipt ORDER BY CompletedAtUnixMs DESC LIMIT 5;
```

(PostgreSQL은 식별자를 따옴표로 감싸야 한다. 방언 차이를 몸으로 겪어 보는 연습이다.) `ResponseJson` 열을 열어 보면 `Result`, `Data.Gold`, `RequestId`가 JSON으로 저장되어 있다. 이것이 재생되는 응답이다.

### 실습 4. 실패를 주입해 부분 커밋이 없는지 본다 [직접 실행]

e2를 돌린다. **기대값**: 골드 `UPDATE`가 실패하면 먼저 들어간 아이템 행도 사라진다. **관찰**: 세 DB 모두 `가방(2104)=0`, `DB골드=100`, `영수증 증가=0`이었다(28.6.2절). 직접 해 볼 변형 하나. 트리거를 아이템 INSERT 쪽(`CharacterItem`의 `BEFORE INSERT`)으로 옮겨 보라. 이번에는 골드 UPDATE에 닿기도 전에 실패한다. 결과는 같은가? (기대: 같다. 어디서 실패하든 영수증과 변경이 함께 사라진다 [도출])

### 실습 5. 같은 자원 다른 요청: 격자와 나쁜 예 [직접 실행]

e5(PostgreSQL·MySQL)와 e11을 돌린다. **기대값**: READ COMMITTED에서 일반 읽기는 갱신 손실(최종 990), `FOR UPDATE`는 정상(980). **관찰**: 28.4.2절의 표와 같았다. 그리고 PostgreSQL에서 e11이 8건 모두 성공시키고 골드는 10만 줄었다. e5의 코드는 한 요청의 일을 이렇게 쓴다.

```csharp
// 임시 코드 발췌 (저장소에 없음): 격자 한 칸의 트랜잭션. level은 IsolationLevel, forUpdate는 읽기 방식
await using var tx = await connection.BeginTransactionAsync(level);
var seen = Convert.ToInt64(await Scalar(connection, tx, read));        // read에 " FOR UPDATE"를 붙이거나 말거나
if (index == 1) await Task.WhenAny(secondRead.Task, Task.Delay(700));  // T1은 T2가 읽을 때까지 기다린다
await Exec(connection, tx, write, seen - 10);                          // 절대값 쓰기
await tx.CommitAsync();                                                // 오류는 catch에서 롤백하고 코드를 기록
```

### 실습 6. 교착과 고정 순서 [직접 실행]

e6을 MySQL과 PostgreSQL에서 돌린 뒤 `CH28_TRADE_LOCK=1`로 선잠금 수정본으로 다시 돌린다. 수정은 `TradeSettleAttemptAsync`의 `TradeSideAsync` 호출 앞에 다음을 넣은 복사본이다(저장소에 없음).

```csharp
// 임시 수정 (저장소에 없음): 두 캐릭터를 ID 오름차순으로 먼저 잠근다
foreach (var lockId in new[] { request.LeftCharacterId, request.RightCharacterId }.Order())
    await ScalarAsync(connection, transaction, "SELECT Gold FROM Character WHERE CharacterId=@id FOR UPDATE", token, ("@id", lockId));
```

**기대값**(28.3.12절): MySQL 교착이 줄어든다. **관찰**: 15 → 3(같은 방향), 15 → 0(뒤집은 방향). PostgreSQL은 변화가 거의 없었다(14, 15). 남은 3건이 무엇인지 InnoDB 상태(`SHOW ENGINE INNODB STATUS`)로 직접 확인해 보는 것이 이 실습의 숙제다.

### 실습 7. 격리 수준을 낮추면 [직접 실행]

복사본의 `DatabaseDialect.BeginWriteTransactionAsync`가 `CH28_ISOLATION` 환경변수로 격리 수준을 고르도록 바꾼다(저장소에 없음).

```csharp
// 임시 수정 (저장소에 없음): 환경변수로 격리 수준을 고른다
var level = Environment.GetEnvironmentVariable("CH28_ISOLATION") switch
    { "RC" => IsolationLevel.ReadCommitted, "RR" => IsolationLevel.RepeatableRead, _ => IsolationLevel.Serializable };
return connection.BeginTransactionAsync(level, cancellationToken).AsTask();
```

e3·e4·e6·e13을 PostgreSQL과 MySQL에서 `CH28_ISOLATION=RC`로 돌린다. **기대값**(28.3.8절의 읽기에서 도출): `FOR UPDATE`가 있는 구매는 안전하고, 없는 보상·거래는 깨질 수 있다. **관찰**: 정확히 그랬다(28.4.6절의 표). e13의 한 줄은 이랬다.

```text
(MySQL, READ COMMITTED) [e13] 보상 동시 16건(서로 다른 키, 각 경험치 10 골드 5): 결과 0x16 성공 16건 -> 경험치 증가 10 (기대 160) 골드 5 (기대 80)
```

16건이 모두 `Result 0`인데 경험치는 10만 올랐다. 이 줄이 이 장의 결론이다.

### 실습 8. 제약 [직접 실행]

e7을 세 DB에서 돌린다. 출력 중 마지막 줄의 `저장소 분류기 결과 = Other`를 보라. 그리고 직접 해 보자. `Character.Gold`에 `CHECK (Gold >= 0)`를 더하는 마이그레이션을 쓰려면 방언마다 길이 다르다. SQLite는 `ALTER`로 `CHECK`를 더할 수 없어 표를 다시 만들어야 하고, 이 저장소의 `0003` 마이그레이션은 MySQL도 표 재생성으로 하며 PostgreSQL만 `ADD CONSTRAINT`를 쓴다(그 파일의 주석). **[도출]** 제약을 더한 뒤 e4를 돌리면 정상 경로는 그대로이고, 구현이 골드를 음수로 쓰려는 순간 `Other`로 분류된 오류가 세 번 재시도된다.

### 코드에서 도출한 기대값 (실행하지 않음)

- **롤링 배포 중 DTO 속성 추가** [도출]: 상점 요청에 속성이 하나 추가된 새 DBWorker가 올라온 직후, 옛 버전이 처리한 요청의 재전송은 지문이 달라 `RequestConflict`가 된다. 재현하려면 지문 계산에 쓰는 DTO의 속성 하나를 더해 두 버전을 번갈아 띄우면 된다.
- **커밋 도중 연결 끊김** [도출]: 영수증이 있어 클라이언트는 같은 요청을 다시 보내도 된다. 재현하려면 DBWorker와 DB 사이에 프록시를 두고 `COMMIT` 응답 직전에 연결을 끊어야 한다.
- **길드 인원 상한 경쟁** [도출]: `GuildJoinAsync`는 "세고 넣기"를 한 트랜잭션에 넣었으므로 Serializable에서 상한을 지킨다. 읽기에 `FOR UPDATE`가 없고 `SocialRepository`에는 재시도도 없어 PostgreSQL에서는 동시 가입이 직렬화 실패로 `Unavailable`이 될 것이다.

### 도전 과제

1. **골드 차감을 조건부 `UPDATE` 한 문장으로 바꿔라**(28.3.6절의 대안). `Gold = Gold - @cost WHERE ... AND Gold >= @cost`로 하면 `OwnedGoldAsync`의 `FOR UPDATE`가 필요 없는가? 응답에 남은 골드를 싣는 방법은? e5의 READ COMMITTED 칸에서 갱신 손실이 사라지는지 확인하라.
2. **`RetryDatabaseFailureAsync`를 분류 기반으로 고쳐라.** `DatabaseErrorKind`가 `Deadlock`·`SerializationFailure`·`Busy`일 때만 재시도하고, 그 밖은 즉시 실패하게 하라. 여섯 저장소의 복사본을 한 도우미로 모아 보라. e2의 "세 번 시도"와 e12의 "재시도 2회"가 줄어드는지 확인하라.
3. **처치 보상에 `FOR UPDATE`를 더하라.** `ProgressAsync`와 `MemberProgressAsync`를 고치고 `CH28_ISOLATION=RC`로 e13을 다시 돌려 갱신 손실이 사라지는지 확인하라. 파티원 행은 몇 개를 어떤 순서로 잠가야 하는가?
4. **거래 정산에 선잠금과 lease 검사를 더하라.** 실습 6의 수정을 정식 코드로 옮기고, `OwnedGoldAsync`처럼 두 캐릭터의 owner·epoch를 확인하게 하라(22장). 거래 요청에 두 주인의 owner·epoch를 어떻게 실을지가 어렵다.
5. **`CHECK (Gold >= 0)` 마이그레이션을 세 provider에 만들어라.** SQLite는 표 재생성이 필요하다. `DatabaseErrorKind`에 `CheckViolation`을 더하고 재시도에서 빼라. 마이그레이션의 단계(확장·축소)는 [30장](../part7-operations/ch30-db-layer-migration.md)이 다룬다.
6. **아웃박스를 스케치하라.** `OutboxEvent` 표(`EventId`, `Kind`, `Payload`, `CreatedAtUnixMs`, `PublishedAtUnixMs`)를 정의하고 보상 트랜잭션의 `LogReward`·`ranking.Record`를 그 표에 넣는 INSERT로 바꿔라. 별도 일꾼은 무엇을 기준으로 가져가고 어떻게 중복 전달을 견디는가?

---

## 28.9 정리와 다음 장 연결

- **원자성은 트랜잭션 경계로 만든다.** 이 저장소의 쓰기 명령은 입력 검증 → `BEGIN` → 영수증 조회·예약 → DB 시각 → 소유권 확인 → 본체 → 영수증 완료 → `COMMIT`의 한 틀이다. 실패 주입으로 확인했듯 중간의 예외는 아이템 행과 영수증까지 함께 되돌린다. 로그와 랭킹은 커밋 뒤에만 쌓는다.
- **멱등은 영수증으로 만든다.** 같은 키·같은 지문은 저장한 응답을 재생하고, 같은 키·다른 내용은 충돌이다. 영수증은 **성공의 기억**이다. 실패는 남기지 않아 매번 새로 판정되고, 새 키·14일 뒤의 키·낡은 응답은 못 막는다.
- **격리는 읽는 방식과 격리 수준이 함께 만든다.** `FOR UPDATE`는 줄을 세우고 조건부 `UPDATE`는 한 문장 안에서 검사한다. 낙관적 버전은 낡은 사본을 거절한다. 그리고 가장 아래에서 `UNIQUE`가 한 번 더 받는다.
- **같은 코드라도 DB마다 충돌이 다르게 드러난다.** 같은 키 동시 요청은 MySQL에서 교착, PostgreSQL에서 직렬화 실패, SQLite에서 아무 일 없음이다. 이 저장소는 셋을 모두 "재시도"로 흡수한다. 그래서 재시도가 경쟁의 해소 수단이고, 한도(3회)가 가용성의 한계다.
- **이 저장소의 가장 큰 가정은 SERIALIZABLE이다.** 보상·거래·장비·버리기는 그 한 줄이 갱신 손실을 막는다. 낮추면 조용히 깨지는 것을 실측으로 보았다. 이중 방어와 가정을 지키는 검사가 숙제다.
- **제약은 마지막 방어선이지만 있는 곳에만 있다.** `Gold >= 0`은 없고, `Quantity >= 1`은 PostgreSQL에만 있다.

**다음 장 연결.** 이 장은 "안전하게 짠 쓰기"를 보았다. [29장](ch29-concurrency-bugs.md)은 이 저장소가 **실제로 겪은** 경쟁 조건 사례(`docs/lessons-learned.md`)를 시간 순서로 따라가며, 갱신 손실·교착·유령 세션·큐 오염 같은 버그가 어떻게 드러났고 어떤 검사로 잡았는지, 그리고 이 장의 약점들(격리 수준 의존, PostgreSQL 검사 공백)을 **어떤 시험으로 지킬 수 있는지**를 이어서 본다. 27장([단일 writer와 lease·epoch](ch27-single-writer-lease-epoch.md))과 함께 읽으면 "누가 쓸 수 있는가"와 "쓰는 동작이 안전한가"가 하나로 맞물린다.

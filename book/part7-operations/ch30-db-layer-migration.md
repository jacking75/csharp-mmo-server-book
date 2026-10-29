# 30장 DB 계층과 마이그레이션

> 이 장은 7부(운영하는 서버)의 첫 장이다. 앞 장들이 "DB에 쓰는 쪽의 규칙"(트랜잭션·lease·영수증)을 봤다면, 이 장은 **DB 앞에 서 있는 것들**을 본다. 게임 서버들이 DB를 직접 열지 않고 DBWorker라는 한 문을 거치는 이유, 세 가지 DB 엔진(SQLite·MySQL·PostgreSQL)의 차이를 한 층에 가두는 방법, 그리고 **서비스가 도는 중에 스키마를 바꾸는 절차**(마이그레이션)를 코드와 실제 실행으로 따라간다.

**먼저 알고 오면 좋은 것**: SQL 기본(트랜잭션, 기본키·외래키·UNIQUE·CHECK), 월드·캐릭터 생성에서 DBWorker를 부르는 길(8장), DB 시각으로 만료를 판정하는 이유(27장). 영수증과 트랜잭션 경계의 속은 28장이 다루므로 이 장에서는 "DB 계층이 그것을 어떻게 떠받치는가"만 본다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. DB가 몇 종류이고, 서버 여섯 중 **누가 어느 DB를 여는가**. 그리고 그 경계가 문서가 아니라 프로젝트 참조로 강제되는 이유.
2. DBWorker 한 요청이 키 검증 → 역할 검증 → 동시 실행 제한기 → Repository → 쓰기 게이트 → 트랜잭션을 거쳐 DB에 닿는 순서와, DB가 느릴 때 각 단계에서 일어나는 일.
3. 같은 코드가 SQLite·MySQL·PostgreSQL에서 돌게 하려고 **무엇을 방언 층에 모았고 무엇을 SQL 모양으로 피했는가**. 그리고 그 약속이 깨지면 어떻게 드러나는가(이 장에서 실제로 찾은 결함이 있다).
4. 마이그레이션의 번호·체크섬·확장/축소 규칙이 무엇을 막고, "이미 적용된 .sql 파일을 고치면 안 된다"가 왜 규칙이 아니라 **장치**인가.

---

## 30.1 이 장에서 풀 문제

게임 서버를 몇 달 운영하면 DB에 관한 질문이 반드시 생긴다.

- **누가 DB를 만지는가.** 서버가 여섯 종류다. 이 모두가 DB 접속 문자열과 계정을 가지면 접속 수·권한·SQL 규칙이 여섯 군데로 퍼진다. 한 곳이 뚫리면 DB 전체가 뚫린다.
- **DB 엔진이 바뀌어도 코드가 사는가.** 로컬 개발은 설치가 필요 없는 SQLite가 편하고, 상용은 MySQL이나 PostgreSQL이어야 한다. 같은 코드가 셋 위에서 같은 뜻으로 돌아야 하는데, 세 엔진은 따옴표도, 현재 시각을 묻는 함수도, 오류 번호도 다르다.
- **스키마는 어떻게 바꾸는가.** 열 하나를 더하는 일도 "이미 돌고 있는 서버 수십 대와 DB 하나"를 상대로 해야 한다. 순서를 틀리면 새 코드가 뜨기 전에 옛 열이 사라져 서비스가 멈춘다. 누군가 이미 배포된 .sql 파일을 슬쩍 고쳐 놓으면 개발 DB와 상용 DB가 **서로 다른 스키마**로 갈라지고 아무도 모른다.
- **DB가 느리거나 끊기면 서버는 무엇을 하는가.** 정상 경로보다 이 경로가 서비스의 품질을 가른다.

이 장은 이 네 질문에 이 저장소가 어떻게 답했는지를 본다. 답이 불완전한 곳도 많고, 그것을 숨기지 않는다.

> **앞 장 요약 (8·10·23·27장)**: LoginServer는 인터넷에 열린 서버라 Game DB를 직접 열지 않고, CharacterInfoServer를 거쳐 월드별 DBWorker를 부른다([8장 8.2.3](../part3-entry/ch08-world-character.md)). 입장할 때 Field가 DBWorker에서 writer lease를 받는다([10장](../part3-entry/ch10-gateway-field-entry.md)). 기획 자료는 CSV에서 Master DB와 월드별 Game DB로 들어가며 그 반영은 **Master와 월드마다 별도 트랜잭션**이다([23장 23.5.2](../part5-content/ch23-data-pipeline.md)). 만료 판정은 애플리케이션 머신 시계가 아니라 **DB 시각**으로 한다([27장 27.3.2](../part6-concurrency/ch27-single-writer-lease-epoch.md)). 이 장은 그 "DB"가 어떤 모양이고 어떤 문을 지나야 닿는지를 본다.

---

## 30.2 큰 그림

### 30.2.1 DB는 네 종류, 물리적으로는 월드 수만큼 더

이 저장소의 DB는 **논리 이름 네 개**로 나뉜다. 코드는 늘 `OpenAsync("Game")`처럼 논리 이름으로 연결을 열고, 그 이름이 실제 어떤 DB를 가리키는지는 설정(연결 문자열)이 정한다.

![누가 어느 DB를 여는가: LoginServer는 Account·Master·Log, DBWorker는 Game·Master·Log, 나머지 서버는 DB를 열지 않는다](../images/ch30-db-map.svg)

| 논리 이름 | 물리 DB 수 | 담는 것 | 여는 프로세스 |
| --- | --- | --- | --- |
| **Account** | 1 | 계정 자격 증명(`Account`)과 제재(`AccountSanction`) | LoginServer |
| **Master** | 1 | 기획 자료 12표(`Item`, `Skill`, `Level` …) | 읽기: LoginServer, DBWorker. 쓰기: DataPipeline 도구([23장](../part5-content/ch23-data-pipeline.md)) |
| **Game** | **월드마다 1** | 캐릭터, 소유물, writer lease, 영수증, 우편, 길드, NPC 상태 등 15표 | 자기 월드의 DBWorker만 |
| **Log** | 1 (월드 공유) | 게임 로그 `GameEvent`, 운영 감사 `OpsAuditLog`, 이상 신고 `AnomalyReport` | 쓰기: DBWorker. 운영 감사·검토: LoginServer |

표의 표 이름과 개수는 문서가 아니라 마이그레이션을 실제로 적용한 DB를 열어 센 값이다(30.7절 실습 1). 마이그레이션 폴더 이름은 소문자(`account`·`master`·`game`·`log`)이고, **게임 DB가 월드 수만큼 있어도 사다리(마이그레이션 목록)는 하나**다. 월드 2의 Game DB는 월드 1의 것과 같은 스크립트로 같은 모양이 된다.

왜 DB를 넷으로 나눴는가. 기준은 **수명과 부하의 성질**이다.

- Account는 로그인 서버만 만진다. 게임 안의 쓰기 폭풍과 섞이면 안 된다.
- Master는 거의 바뀌지 않는 읽기 자료다. 그래서 읽기 복제본으로 보낼 수 있는 유일한 DB다(30.3.12).
- Game은 쓰기 경합이 가장 큰 DB이고 월드마다 독립이다. 한 월드의 사고가 다른 월드로 번지지 않는다.
- Log는 적재량이 훨씬 크고 지워도 서비스가 멈추지 않으며, 무거운 정산·CS 질의가 게임 트랜잭션과 자원을 다투면 안 된다([게임 로그 문서](../../docs/operations-runbook.md#game-log)의 2.1절이 같은 이유를 적었다).

### 30.2.2 접근 경계는 문서가 아니라 프로젝트 참조로 강제된다

그림의 오른쪽 위 묶음(CharacterInfo·Gateway·Field·NPCServer)은 **DB 드라이버 자체가 없다.** 이 경계가 어떻게 강제되는지는 `.csproj`를 보면 된다. DB 계층 라이브러리 `SharedPersistence`를 참조하는 서버 프로젝트는 둘뿐이다.

```xml
        <ProjectReference Include="..\SharedPersistence\SharedPersistence.csproj" />
```
*`LoginServer/LoginServer.csproj:16-16`*

```xml
    <ProjectReference Include="..\SharedPersistence\SharedPersistence.csproj" />
```
*`DBWorkerServer/DBWorkerServer.csproj:5-5`*

저장소 전체에서 `SharedPersistence`를 참조하는 `.csproj`를 찾아 보면(30.7절 실습 1) 서버로는 LoginServer와 DBWorkerServer, 나머지는 도구(`DatabaseMigrator`·`DatabaseSetup`·`DataPipeline`)와 테스트 프로젝트다. Field나 Gateway의 코드가 실수로 `connections.OpenAsync("Game")`을 쓰려 해도 **컴파일이 되지 않는다.** Field의 `Program.cs`에는 이 원칙이 주석으로 적혀 있다.

```csharp
    // 게임 로그는 DBWorker로 보낸다. Field는 Log DB에 직접 붙지 않는다 — DB 접속은 DBWorker 한 곳으로 모은다.
    builder.Services.AddSingleton(new GameLogOptions { DbWorkerUrl = options.DbWorkerUrl, InternalKey = options.DbWorkerInternalKey, CallerRole = "field", WorldId = options.WorldId });
```
*`FieldServer/Program.cs:96-97`*

이 규칙의 가치는 "문서에 적어 두었다"에 있지 않고 **어기려면 먼저 프로젝트 참조를 추가해야 한다**는 데 있다. 코드 리뷰가 그 한 줄을 놓칠 수는 있어도 조용히 지나가지는 못한다.

LoginServer가 여는 DB는 설정 파일에서도 보인다. `Game`이 없다. 즉 LoginServer는 **연결 문자열 자체가 없어서** 게임 DB를 열 수 없다.

```json
  "RelationalDatabase": {
    "Provider": "Sqlite",
    "DataDirectory": ".local-data/sqlite",
    "Connections": {
      "Account": "Data Source=account.db;Mode=ReadWrite;Foreign Keys=True",
      "Master": "Data Source=master.db;Mode=ReadWrite;Foreign Keys=True",
      "Log": "Data Source=log.db;Mode=ReadWrite;Foreign Keys=True"
    }
  },
```
*`LoginServer/appsettings.json:26-34`*

> **문서와 코드가 다른 곳 하나.** [`LoginServer/docs/db-schema.md`](../../LoginServer/docs/db-schema.md)는 "LoginServer는 AccountDB와 MasterDB만 직접 연다"고 적었다. 코드는 **Log DB도 연다.** 운영 감사(`OpsAuditRepository`)와 이상 신고 검토·게임 사건 조회가 `OpenAsync("Log")`를 쓴다. 위 설정에 `Log`가 있는 이유다. 경계의 본질(Game DB는 못 연다)은 맞지만 문서의 목록은 한 칸 모자란다.

### 30.2.3 왜 Field가 DB를 직접 만지지 않고 DBWorker를 거치는가

8장에서 LoginServer가 Game DB를 직접 열지 않는 이유 셋을 봤다. Field·Gateway·NPCServer에도 같은 논리가 더 강하게 적용된다. DBWorker를 거치는 이유를 네 가지로 정리한다.

1. **연결 수를 한 곳에서 센다.** 서버가 DB에 직접 붙으면 연결 수는 `서버 수 × 풀 크기`다. 이 저장소의 배포 예시만 해도 Field가 네 개(맵 2 × 채널 2), Gateway·NPC·CharacterInfo가 있다. 드라이버 기본 풀 상한이 100이므로(실행 확인, 30.7절 실습 7) 가정을 단순하게 두고 Field 네 개와 나머지 셋만 세어도 최대 `7 × 100 = 700`개다. 상용 규모로 Field가 수십 개가 되면 DB의 접속 상한(MySQL 기본 151 등)을 서버 쪽 풀이 먼저 밀어 버린다. DBWorker 한 곳이면 `MaxPoolSize`와 동시 실행 제한기 두 개로 "이 월드가 DB에 낼 수 있는 최대 압력"이 정해진다. (이 계산은 가정을 둔 **산수 예시**이고 측정값이 아니다.)
2. **권한을 역할로 쪼갠다.** DB 계정 하나로는 "Field는 캐릭터 저장만, GM 경로는 CharacterInfo만" 같은 구분이 불가능하다. DBWorker는 HTTP 입구에서 호출자 역할별 키와 경로 허용 목록을 확인한다(30.3.5).
3. **규칙이 한 곳에 있다.** writer lease의 조건부 UPDATE, 영수증 예약, 낙관적 동시성은 모두 DBWorker의 Repository 안 SQL이다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)). Field가 SQL을 직접 쓸 수 있다면 "lease를 건너뛰는 쓰기"가 서버 다섯 곳에서 생길 수 있다.
4. **월드 경계를 확인한다.** DBWorker는 모든 요청의 `WorldId`를 자기 월드와 비교해 다르면 `WorldMismatch`로 돌려보낸다. 월드 2의 서버가 설정 실수로 월드 1의 DBWorker를 불러도 데이터가 섞이지 않는다.

대가도 분명하다. **홉이 하나 늘고**(HTTP 왕복과 JSON 직렬화), **오류가 한 번 더 번역되며**, **DBWorker가 그 월드의 단일 접점**이 된다. 그래서 Field는 DBWorker 호출을 레인 큐로 감싸 과부하를 거절하고([26장 레인](../part6-concurrency/ch26-actor-queue-backpressure.md)), DBWorker는 아래의 제한기로 스스로를 보호한다.

### 30.2.4 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **논리 DB** | 코드가 쓰는 이름(Account·Master·Game·Log). 연결 문자열이 물리 DB를 가리킨다 | `RelationalDatabaseOptions.Connections` |
| **방언(dialect)** | 엔진마다 다른 부분(따옴표, 시각 함수, 오류 번호, 트랜잭션 시작)을 한 인터페이스 뒤에 모은 것 | `IDatabaseDialect` |
| **쓰기 게이트** | SQLite에서만 쓰기를 한 줄로 세우는 프로세스 안 잠금 | `DatabaseWriteGate` |
| **제한기(limiter)** | DBWorker가 동시에 처리하는 요청 수의 상한 | `DbRequestLimiter` |
| **마이그레이션** | 스키마를 한 단계 바꾸는 번호 붙은 .sql 파일 | `database/migrations/…` |
| **저널** | 어떤 마이그레이션이 언제 어떤 내용으로 적용됐는지 DB 안에 남기는 표 | `SchemaMigration` |
| **확장 / 축소(expand / contract)** | 더하기만 하는 변경 / 지우거나 이름을 바꾸는 변경 | `MigrationPhase` |
| **샤드 키** | 데이터를 나누는 기준. 여기서는 월드 | 월드마다 Game DB와 DBWorker 한 벌 |

### 30.2.5 DBWorker 안

DBWorker는 ASP.NET Core 웹 서버 하나이고, 게임 루프가 없다. 요청이 오면 아래 단계를 지나 DB에 닿는다. 위 줄이 요청 경로고, 붉은 점선은 DB를 열기 **전에** 돌려보내는 곳이다.

![DBWorker 안: 요청이 키 검증, 역할 검증, 제한기를 지나 Repository에서 게이트·트랜잭션을 거쳐 DB에 닿고, 아래에 백그라운드 서비스 셋이 돈다](../images/ch30-dbworker-inside.svg)

한 요청의 흐름을 참여자 순서로 다시 그리면 다음과 같다. Field가 입장 때 writer lease를 받는 `acquire` 요청이다.

```mermaid
sequenceDiagram
  autonumber
  participant F as Field<br/>(DbOperationProcessor)
  participant W as DBWorker<br/>(HTTP 미들웨어)
  participant R as CharacterRepository
  participant P as 연결 풀
  participant D as Game DB
  F->>W: POST /internal/runtime/acquire<br/>헤더: 호출자, 키
  W->>W: 키·역할 확인, 제한기 슬롯 얻기
  W->>R: AcquireAsync
  R->>R: 쓰기 게이트 입장 (SQLite만 대기)
  R->>P: OpenAsync("Game")
  P-->>R: 연결
  R->>D: 쓰기 트랜잭션 시작 (방언별)
  R->>D: DB 시각 읽기, 조건부 UPDATE (OwnerEpoch+1)
  D-->>R: 갱신 1행
  R->>D: COMMIT
  R-->>W: 응답 객체
  W-->>F: 200 + JSON (슬롯 반납)
```

미들웨어의 판정 순서만 따로 흐름도로 보면, **싼 검사가 먼저, 비싼 자원(DB 슬롯)은 가장 마지막**이다.

```mermaid
flowchart TD
  A["POST /internal/* 도착"] --> B{"키가 맞는가"}
  B -- 아니오 --> X1["401"]
  B -- 예 --> C{"이 호출자가 이 경로를 부를 수 있는가"}
  C -- 아니오 --> X2["403"]
  C -- 예 --> D{"제한기에 빈 슬롯이 있는가"}
  D -- 아니오 --> X3["503 + Overloaded 결과"]
  D -- 예 --> E["엔드포인트 실행<br/>WorldId 확인 후 Repository"]
  E --> F["슬롯 반납"]
```

---
## 30.3 코드 따라가기

### 30.3.1 설정: 논리 이름 → 연결 문자열

모든 DB 설정은 `RelationalDatabase` 섹션 하나에 있다. 읽는 클래스의 첫머리는 이렇다.

```csharp
public sealed class RelationalDatabaseOptions
{
    public const string SectionName = "RelationalDatabase";

    public string Provider { get; set; } = string.Empty;
    public string? DataDirectory { get; set; }
    public Dictionary<string, string> Connections { get; set; } = new(StringComparer.OrdinalIgnoreCase);
```
*`SharedPersistence/RelationalDatabaseOptions.cs:5-11`*

`Provider`는 문자열 하나다. **프로세스 하나는 한 엔진만 쓴다**([DB 스키마 문서](../../LoginServer/docs/db-schema.md)는 "프로세스 전체에 하나만 선택한다"고 적었다). 같은 Master·Log를 여는 LoginServer와 DBWorker는 같은 엔진이어야 하므로 실제로는 배포 전체가 한 엔진이다(추론). 실행 중에 엔진을 갈아끼우는 일은 [사용 안내](../../docs/usage.md)가 "hot switch ... 지원하지 않는다"고 적었다. `Connections`는 논리 이름(`Account`·`Master`·`Game`·`Log`)에서 연결 문자열로 가는 사전이다. 월드 2의 DBWorker는 코드가 같고 **이 사전의 `Game` 값만 다르다.** 개발용 기동 스크립트가 그렇게 한다.

```powershell
    Start-ServerProcess "db-worker-world-2" "DBWorkerServer/DBWorkerServer.csproj" "DBWorkerServer/bin/Debug/net10.0/DBWorkerServer.dll" "http://127.0.0.1:25214/health/ready" @{
        "Urls" = "http://127.0.0.1:25214"
        "ServiceIdentity__ServiceId" = "db-worker-world-2"
        "ServiceIdentity__WorldId" = "2"
        "ServiceIdentity__InstanceName" = "db-worker-world-2"
        "DBWorker__WorldId" = "2"
        "RelationalDatabase__Connections__Game" = "Data Source=game-world-2.db;Mode=ReadWrite;Foreign Keys=True"
    }
```
*`tools/local/Start-Servers.ps1:242-249`*

환경변수 `RelationalDatabase__Connections__Game`은 ASP.NET Core 설정의 `RelationalDatabase:Connections:Game`을 덮어쓴다. 월드를 하나 더 띄우는 일은 **코드 변경 없이 프로세스 한 벌을 설정만 바꿔 더 띄우는 일**이다.

#### 커넥션 풀 상한과 SQLite 경로 가두기

연결 문자열은 그대로 쓰이지 않고 `Normalize`를 거친다. 풀 상한 이야기부터다.

```csharp
    /// <summary>
    /// 커넥션 풀 상한. 0 이하이면 provider 기본값(둘 다 100)을 그대로 쓴다.
    ///
    /// 상한이 필요한 이유는 DB가 아니라 서버 쪽에 있다. 풀이 무제한이면 DB가 느려진 순간
    /// 모든 요청이 새 연결을 열어 DB의 접속 상한을 먼저 밀어 버리고, 그때는 이미 회복 경로가 없다.
    /// 상한이 있으면 초과분은 풀에서 기다리다 타임아웃으로 떨어진다 — 그쪽이 다루기 쉬운 실패다.
    /// 기본값 64는 DBWorker의 동시 DB 요청 제한기(DbRequestLimiter, 64)와 같다 —
    /// 제한기를 통과한 요청이 풀에서 또 줄 서는 일이 없다. 둘 중 하나를 바꾸면 다른 하나도 맞춘다.
    /// SQLite에는 뜻이 없어 적용하지 않는다.
    /// </summary>
    public int MaxPoolSize { get; set; } = 64;
```
*`SharedPersistence/RelationalDatabaseOptions.cs:22-32`*

(이 코드는 고친 뒤 모양이다. 처음 읽었을 때는 `public int MaxPoolSize { get; set; }`, 즉 기본값 0이었고 연결·문장 시한은 설정이 없었다. 지금은 `ConnectTimeoutSeconds`(기본 3초)와 `CommandTimeoutSeconds`(기본 10초)가 같은 자리에 있다.)

```csharp
    private string AppendLimits(string connectionString)
    {
        var mySql = GetProvider() == DatabaseProvider.MySql;
        var limits = new List<string>();
        if (MaxPoolSize > 0) limits.Add($"Maximum Pool Size={MaxPoolSize}");
        if (ConnectTimeoutSeconds > 0) limits.Add($"{(mySql ? "Connection Timeout" : "Timeout")}={ConnectTimeoutSeconds}");
        if (CommandTimeoutSeconds > 0) limits.Add($"{(mySql ? "Default Command Timeout" : "Command Timeout")}={CommandTimeoutSeconds}");
        return limits.Count == 0 ? connectionString : $"{connectionString.TrimEnd(';')};{string.Join(';', limits)}";
    }

    private string Normalize(string logicalName, string connectionString)
    {
        if (GetProvider() != DatabaseProvider.Sqlite) return AppendLimits(connectionString);
```
*`SharedPersistence/RelationalDatabaseOptions.cs:96-108`*

(고친 뒤 모양이다. 열쇠 이름이 엔진마다 다르다 — MySqlConnector는 `Connection Timeout`·`Default Command Timeout`, Npgsql은 `Timeout`·`Command Timeout`. 두 엔진의 연결 문자열 해석기로 읽어 값이 들어갔는지 `RelationalDatabaseOptionsTests`가 확인한다.)

주석이 핵심을 말한다. **상한이 필요한 이유는 DB가 아니라 서버 쪽에 있다.** 풀이 무제한이면 DB가 느려진 순간 모든 요청이 새 연결을 열어 DB의 접속 상한을 먼저 밀어 버린다. 상한이 있으면 초과분은 풀에서 기다리다 **시간 초과 예외**로 떨어진다. 이 저장소는 그쪽이 "다루기 쉬운 실패"라고 판단했다. 풀 상한을 실제로 걸고 세 번째 연결을 요청하면 어떻게 되는지는 30.4.4절에서 직접 본다. 단, `MaxPoolSize`의 기본값은 0이다. 설정하지 않으면 드라이버 기본값이 쓰이고(둘 다 100, 실행 확인) **이 저장소의 어느 설정 파일도 이 값을 지정하지 않는다.**

SQLite일 때는 파일 경로가 문제다.

```csharp
        if (builder.DataSource != ":memory:")
        {
            var dataDirectory = Path.GetFullPath(DataDirectory);
            var dataSource = Path.IsPathRooted(builder.DataSource)
                ? Path.GetFullPath(builder.DataSource)
                : Path.GetFullPath(Path.Combine(dataDirectory, builder.DataSource));
            var dataDirectoryWithSeparator = dataDirectory.EndsWith(Path.DirectorySeparatorChar)
                ? dataDirectory
                : dataDirectory + Path.DirectorySeparatorChar;

            if (!dataSource.StartsWith(dataDirectoryWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Sqlite Data Source가 DataDirectory 밖을 가리킨다: {logicalName}");
            }

            builder.DataSource = dataSource;
        }

        if (builder.Mode == SqliteOpenMode.ReadWriteCreate)
        {
            builder.Mode = SqliteOpenMode.ReadWrite;
        }

        if (builder.DefaultTimeout <= 0)
        {
            builder.DefaultTimeout = 5;
        }

        return builder.ToString();
```
*`SharedPersistence/RelationalDatabaseOptions.cs:98-126`*

세 가지가 눈에 띈다. (1) 파일 경로가 `DataDirectory` **밖**을 가리키면 거절한다. 설정 한 줄의 `../../etc/passwd` 같은 값으로 임의 파일을 DB로 여는 일을 막는 방어다(`DatabaseContractVerification`의 `VerifyInvalidConfigurationAsync`가 `../outside.db`가 거절되는지 확인한다). (2) `ReadWriteCreate`를 `ReadWrite`로 낮춘다. **서버는 DB 파일을 만들지 않는다.** 파일이 없으면 서버가 조용히 빈 DB를 만들어 "스키마 없는 DB로 떠 버리는" 사고를 막고, 스키마의 주인(DatabaseMigrator)만 파일을 만들게 한다. 30.7절 실습 3에서 마이그레이션 없이 연결을 열면 `unable to open database file`이 나는 것을 확인했다. (3) 기본 잠금 대기를 5초로 정한다(드라이버 기본은 30초, 실행 확인).

#### 연결 문자열·TLS·비밀 관리: 이 저장소는 어디까지 했나

여기서부터는 **하지 못한 것이 많다.** 사실만 적는다.

| 항목 | 이 저장소의 현재 상태 | 근거 |
| --- | --- | --- |
| 비밀을 어디에 두는가 | 설정 파일에는 비밀이 없다(SQLite는 파일 이름뿐). MySQL·PostgreSQL 연결 문자열은 환경변수로 주입하는 예시만 있다 | [README](../../README.md) "개발 B — MySQL 8"의 `$env:MMORPG_DB_PASSWORD` |
| 배포 스크립트가 연결 문자열을 주입하는가 | **아니오.** `deployment.json`의 환경변수에는 `RelationalDatabase__DataDirectory`(SQLite용)만 있고 `Connections`가 없다 | `tools/deploy/deployment.json:80` |
| TLS를 강제하는가 | **아니오.** 연결 문자열의 TLS 옵션은 전적으로 운영자 몫이다. 시작 시 검증(`IsValid`)은 Provider 이름, `Connections` 비어 있음, SQLite의 `DataDirectory`만 본다 | `DatabaseRegistration.cs` 30-48 |
| 드라이버 기본값 | Npgsql `SslMode=Prefer`, MySqlConnector `SslMode=Preferred`(실행 확인). 서버가 TLS를 지원하면 암호화를 시도하지만 **서버 인증서를 검증하지 않는다**(드라이버 문서의 정의) | 30.7절 실습 7 |
| 개발용 예시 | `SslMode=None`, `SSL Mode=Disable`(로컬 머신 예시) | README, `tools/local/Invoke-DatabaseProviderChecks.ps1` |
| 비밀 관리자(Vault 등) | 없다 | — |

README는 "원격 DB에서는 서버 인증서를 검증하는 TLS 연결 문자열을 사용해야 한다"고 한 줄로 적어 두었다. 코드는 그 문장을 **검사하지 않는다.** 상용이라면 최소한 "SQLite가 아닌 Provider인데 TLS 옵션이 없거나 `None`/`Disable`이면 기동을 거부하는 검증"과 비밀 관리자 연동이 필요하다. 서버 간 내부 링크의 TLS 지문 고정은 5장에서 다뤘지만 **DB 연결은 그 보호 밖**이다.

### 30.3.2 등록: 잘못된 설정은 뜨기 전에 죽는다

DBWorker와 LoginServer는 둘 다 `AddRelationalPersistence` 한 줄로 DB 계층을 등록한다.

```csharp
        services.AddOptions<RelationalDatabaseOptions>()
            .Bind(section)
            .Validate(options => IsValid(options, out _), "RelationalDatabase 설정이 유효하지 않다.")
            .ValidateOnStart();
        if (configureDefaults is not null)
        {
            services.PostConfigure(configureDefaults);
        }
        services.AddSingleton<IRelationalConnectionFactory, RelationalConnectionFactory>();
        services.AddSingleton<IDatabaseDialect>(CreateDialect);
        return services;
```
*`SharedPersistence/DatabaseRegistration.cs:17-27`*

`ValidateOnStart()`가 포인트다. 옵션 검증을 첫 요청 때가 아니라 **서버가 뜨는 순간** 한다. 새벽 세 시 첫 로그인에서 "Provider가 이상하다"가 터지는 것보다 배포 때 서버가 안 뜨는 편이 낫다. 검증 본문은 다음과 같다.

```csharp
    private static bool IsValid(RelationalDatabaseOptions options, out string error)
    {
        try
        {
            _ = options.GetProvider();
            if (options.Connections.Count == 0)
            {
                error = "Connections 설정이 비어 있다.";
                return false;
            }

            if (options.GetProvider() == DatabaseProvider.Sqlite && string.IsNullOrWhiteSpace(options.DataDirectory))
            {
                error = "Sqlite Provider에는 DataDirectory 설정이 필요하다.";
                return false;
            }

            error = string.Empty;
            return true;
```
*`SharedPersistence/DatabaseRegistration.cs:30-48`*

이 검증이 **보지 않는 것**이 있다. 읽기 복제본 설정이다. 잠시 뒤 30.3.12절에서 다룬다.

방언 객체도 여기서 등록되는데, 엔진을 고르는 `switch`가 두 번 나온다는 점이 눈에 띈다. 연결 팩토리 안에 한 번, 위 `CreateDialect`에 한 번, 그리고 마이그레이션 도구가 자기 `CreateDialect`를 한 번 더 갖는다. 엔진이 하나 늘 때 고칠 곳이 셋이라는 뜻이다. 지금은 셋뿐이라 두었고, 넷째 엔진이 필요해지면 합칠 자리다(YAGNI).

### 30.3.3 연결 팩토리: 열고, 실패하면 반드시 닫는다

연결은 `RelationalConnectionFactory`가 연다.

```csharp
    public Task<DbConnection> OpenAsync(string logicalName, CancellationToken cancellationToken = default)
        => OpenConnectionAsync(_options.GetConnectionString(logicalName), cancellationToken);

    public Task<DbConnection> OpenReadAsync(string logicalName, CancellationToken cancellationToken = default)
        => OpenConnectionAsync(_options.GetReadConnectionString(logicalName), cancellationToken);

    private async Task<DbConnection> OpenConnectionAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = CreateConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
```
*`SharedPersistence/RelationalConnectionFactory.cs:28-47`*

사소해 보이지만 `catch`에서 `DisposeAsync` 후 다시 던지는 부분이 중요하다. `OpenAsync`가 시간 초과로 실패했을 때 `DbConnection` 객체를 버리지 않으면 **연결 풀의 자리가 실패한 연결로 점유**될 수 있다. 풀이 작을수록(상한을 걸수록) 이 누수의 값이 커진다. 읽기 전용 경로(`OpenReadAsync`)는 같은 코드에 연결 문자열만 `GetReadConnectionString`으로 바꾼다. 읽기 복제본을 고르는 곳이 이 한 줄이다.

### 30.3.4 방언: 달라지는 곳을 한 인터페이스 뒤에 가둔다

세 엔진이 다른 곳 중 **Repository 코드가 직접 알아야 하는 것**만 인터페이스로 뽑았다.

```csharp
public interface IDatabaseDialect
{
    DatabaseProvider Provider { get; }
    string QuoteIdentifier(string identifier);
    Task<DbTransaction> BeginWriteTransactionAsync(DbConnection connection, CancellationToken cancellationToken = default);
    Task<long> GetDatabaseUnixMillisecondsAsync(DbConnection connection, DbTransaction? transaction = null,
        CancellationToken cancellationToken = default);
    DatabaseErrorKind Classify(Exception exception);
```
*`SharedPersistence/IDatabaseDialect.cs:5-12`*

멤버는 넷이다. 식별자를 따옴표로 감싸기, 쓰기 트랜잭션 시작, **DB의 현재 시각**, 예외를 종류로 분류하기. 공통 부분은 추상 클래스에 있다.

```csharp
    public string QuoteIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier)
            || identifier.Any(character => !(char.IsLetterOrDigit(character) || character == '_')))
        {
            throw new ArgumentException("유효한 DB 식별자가 필요하다.", nameof(identifier));
        }

        return $"{IdentifierQuote}{identifier}{IdentifierQuote}";
    }

    public virtual Task<DbTransaction> BeginWriteTransactionAsync(DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        return connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).AsTask();
    }
```
*`SharedPersistence/DatabaseDialect.cs:11-26`*

따옴표 규칙은 같지만 따옴표 **문자**가 엔진마다 다르다(`IdentifierQuote`). 식별자 검증이 `char.IsLetterOrDigit`와 `_`만 허용하는 점에 주목한다. `QuoteIdentifier`는 SQL 문자열에 이름을 끼워 넣는 유일한 자리이므로 SQL 주입 방어를 겸한다. 쓰기 트랜잭션의 기본 격리 수준은 `Serializable`이다. 그 위에서 DB 시각을 묻는 방법([27장 27.3.2](../part6-concurrency/ch27-single-writer-lease-epoch.md))이 엔진마다 다르다.

```csharp
    protected override string CurrentUnixMillisecondsSql =>
        "SELECT CAST(UNIX_TIMESTAMP(CURRENT_TIMESTAMP(3)) * 1000 AS SIGNED);";

    public override DatabaseErrorKind Classify(Exception exception)
    {
        if (exception is not MySqlException mySqlException)
        {
            return DatabaseErrorKind.Other;
        }

        return mySqlException.Number switch
        {
            1062 => DatabaseErrorKind.DuplicateKey,
            1451 or 1452 => DatabaseErrorKind.ForeignKeyViolation,
            1205 => DatabaseErrorKind.Busy,
            1213 => DatabaseErrorKind.Deadlock,
            _ => DatabaseErrorKind.Other
        };
    }
```
*`SharedPersistence/MySqlDatabaseDialect.cs:10-28`*

```csharp
    protected override string CurrentUnixMillisecondsSql =>
        "SELECT CAST(EXTRACT(EPOCH FROM clock_timestamp()) * 1000 AS BIGINT);";

    public override DatabaseErrorKind Classify(Exception exception)
    {
        if (exception is not PostgresException postgresException)
        {
            return DatabaseErrorKind.Other;
        }

        return postgresException.SqlState switch
        {
            "23505" => DatabaseErrorKind.DuplicateKey,
            "23503" => DatabaseErrorKind.ForeignKeyViolation,
            "40001" => DatabaseErrorKind.SerializationFailure,
            "40P01" => DatabaseErrorKind.Deadlock,
            _ => DatabaseErrorKind.Other
        };
    }
```
*`SharedPersistence/PostgreSqlDatabaseDialect.cs:10-28`*

```csharp
    protected override string CurrentUnixMillisecondsSql => "SELECT CAST(unixepoch('subsec') * 1000 AS INTEGER);";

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

    public override DatabaseErrorKind Classify(Exception exception)
    {
        if (exception is not SqliteException sqliteException)
        {
            return DatabaseErrorKind.Other;
        }

        // 제약 위반은 확장 코드라야 종류를 구분할 수 있고(SQLITE_CONSTRAINT_*), 잠금 경합은 기본 코드로 온다.
        return sqliteException.SqliteExtendedErrorCode switch
        {
            787 => DatabaseErrorKind.ForeignKeyViolation,
            1555 or 2067 => DatabaseErrorKind.DuplicateKey,
            _ => sqliteException.SqliteErrorCode is 5 or 6 ? DatabaseErrorKind.Busy : DatabaseErrorKind.Other
        };
    }
```
*`SharedPersistence/SqliteDatabaseDialect.cs:11-39`*

![방언 비교: 식별자 따옴표, 현재 시각, 쓰기 트랜잭션, 잠금 범위, FOR UPDATE, 오류 번호를 세 엔진 열로 비교한 표](../images/ch30-dialect-compare.svg)

세 구현을 나란히 읽으면 차이가 어디에 모이는지 보인다.

- **현재 시각**: `unixepoch('subsec')`, `UNIX_TIMESTAMP(CURRENT_TIMESTAMP(3))`, `EXTRACT(EPOCH FROM clock_timestamp())`. 모두 밀리초 정수로 맞췄다. PostgreSQL은 `clock_timestamp()`를 쓴다. `now()`는 **트랜잭션 시작 시각**으로 고정되므로 lease 만료 판정에 쓰면 긴 트랜잭션 안에서 시각이 멈춘다.
- **쓰기 트랜잭션**: SQLite만 재정의한다. `BeginTransaction(deferred: false)`는 시작하자마자 쓰기 잠금을 잡는 `BEGIN IMMEDIATE`다. 읽기로 시작해 쓰기로 승격하는 트랜잭션이 막히는 경우를 피하는 일반적인 방법이다(코드에는 이유가 적혀 있지 않다). MySQL·PostgreSQL은 기본 구현(`Serializable`)을 쓴다.
- **오류 분류**: 세 엔진의 오류 모양이 완전히 다르다. MySQL은 **정수 번호**(`MySqlException.Number`), PostgreSQL은 **5자 SQLSTATE 문자열**, SQLite는 **확장 결과 코드**다. SQLite 주석이 이유를 적었다. "제약 위반은 확장 코드라야 종류를 구분할 수 있고(SQLITE_CONSTRAINT_*), 잠금 경합은 기본 코드로 온다." 이 층이 없다면 Repository마다 `catch (MySqlException e) when (e.Number == 1062)`가 세 벌 늘어서야 한다.

분류 결과는 열거형 하나다.

```csharp
public enum DatabaseErrorKind
{
    DuplicateKey,
    ForeignKeyViolation,
    Busy,
    Deadlock,
    SerializationFailure,
    Other
}
```
*`SharedPersistence/DatabaseErrorKind.cs:3-11`*

그런데 이 여섯 종류를 **모두 쓰는 곳은 없다.** 30.4.4절에서 DBWorker가 실제로 구분하는 것이 `DuplicateKey` 하나뿐임을 코드로 확인한다. 풀 고갈은 어느 엔진에서도 `Other`로 분류된다(30.7절 실습 7).

#### 방언이 못 가리는 것은 SQL 모양으로 피한다

`IDatabaseDialect`로 SQL 본문의 차이까지 가릴 수는 없다. 이 저장소는 그것을 **세 엔진에서 같은 뜻으로 도는 SQL만 쓰는 것**으로 푼다. 네 가지 사례다.

**(1) 식별자 따옴표: `SqlIdentifierQuoter`.** PostgreSQL은 따옴표 없는 이름을 소문자로 접는다. 마이그레이션은 `"Character"`처럼 따옴표를 쓰므로 SQL 본문에서 `Character`라고 쓰면 PostgreSQL에서는 `relation "character" does not exist`가 된다(실행 확인, 30.7절 실습 2). 그래서 각 Repository는 SQL을 이름 그대로 쓰고, **보낼 때** 방언이 따옴표를 입힌다.

```csharp
    public static string Quote(string sql, IDatabaseDialect dialect, IReadOnlyList<string> identifiers)
    {
        var key = (dialect.Provider, identifiers, sql);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var quoted = PatternFor(identifiers).Replace(sql, match => dialect.QuoteIdentifier(match.Value));
        if (Cache.Count < MaxCachedStatements) Cache[key] = quoted;
        return quoted;
    }

    private static Regex PatternFor(IReadOnlyList<string> identifiers) => Patterns.GetOrAdd(identifiers, set =>
    {
        // 긴 이름을 먼저 놓는다. 정규식 선택지는 앞에서부터 맞는 것을 고르므로,
        // 순서를 뒤집으면 CharacterId 가 Character 로 잘려 이름의 일부만 감싸진다.
        var ordered = set.OrderByDescending(value => value.Length).ThenBy(value => value, StringComparer.Ordinal);
        return new Regex($@"(?<![@\w])(?:{string.Join('|', ordered.Select(Regex.Escape))})(?!\w)",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
    });
```
*`DBWorkerServer/SqlIdentifierQuoter.cs:30-47`*

정규식 하나로 식별자 목록을 한 번에 치환하고 결과를 캐시한다(주석은 55~70번 치환하던 것을 한 번으로 줄였다고 적었다). 요점은 **목록이 Repository마다 손으로 관리되는 `static readonly string[]`**라는 데 있다.

```csharp
    private static readonly string[] SqlIdentifiers =
    [
        "CharacterRuntime", "CharacterEquipment", "OperationReceipt", "CharacterBasicLook", "CharacterItem", "CharacterLook",
        "CharacterInfo", "Character", "LeaseExpiresAtUnixMs", "CompletedAtUnixMs", "HashedPassword",
        "CharacterItemId", "CharacterId", "ExpectedVersion", "StateVersion", "OwnerEpoch", "OwnerId",
        "PayloadHash", "ResponseJson", "RequestId", "Operation", "AccountId", "Nickname", "ChannelNum",
        "IsStatus", "IsDelete", "PositionX", "PositionY", "MapId", "HairStyle", "Mustache", "Dress",
        "Pants", "Cloak", "Helmet", "Armor", "Exp", "Level", "Hp", "Mp", "LocationX", "LocationY",
        "Gold", "Code", "Type", "Status", "Eye", "BodyType", "ClassCode", "Slot", "Version",
        "Name", "LimitLevel", "ImageNumber", "Rarity", "EnhanceLevel", "Defence", "Attack",
        "Quantity", "MaxStack", "DeadAtUnixMs", "CharacterSkill", "SkillId", "SkillLevel",
        "LearnedAtUnixMs", "RequiredLevel", "Enabled", "Skill"
    ];
```
*`DBWorkerServer/CharacterRepository.cs:17-29`*

SQL에 새 표나 열 이름이 들어갔는데 이 목록에 넣지 않으면 **SQLite와 MySQL에서는 아무 일도 없고 PostgreSQL에서만 터진다.** 이것은 가설이 아니다. 이 장을 쓰며 실제로 그런 결함을 찾았고 30.5.2절에서 재현한 결과를 적는다.

**(2) upsert: 방언 문법을 피한다.** "있으면 갱신, 없으면 삽입"은 MySQL이 `ON DUPLICATE KEY UPDATE`, PostgreSQL·SQLite가 `ON CONFLICT`로 문법이 다르다. 이 저장소의 C# 코드에는 두 문법이 **한 번도 나오지 않는다**(`grep`으로 확인). 기획 자료 반영기는 이렇게 푼다.

```csharp
    private async Task<int> UpsertAsync(DbConnection connection, DbTransaction transaction, string table,
        string[] keys, (string Column, object Value)[] values, CancellationToken token)
    {
        var updates = values.Where(value => !keys.Contains(value.Column)).ToArray();
        var where = string.Join(" AND ", keys.Select(key => $"{dialect.QuoteIdentifier(key)}=@{key}"));
        if (updates.Length > 0)
        {
            var set = string.Join(",", updates.Select(value => $"{dialect.QuoteIdentifier(value.Column)}=@{value.Column}"));
            var updated = await ExecuteAsync(connection, transaction,
                $"UPDATE {dialect.QuoteIdentifier(table)} SET {set} WHERE {where}", token,
                [.. values.Select(value => ($"@{value.Column}", value.Value))]);
            if (updated > 0) return updated;
        }

        var columns = string.Join(",", values.Select(value => dialect.QuoteIdentifier(value.Column)));
        var parameters = string.Join(",", values.Select(value => $"@{value.Column}"));
        return await ExecuteAsync(connection, transaction,
            $"INSERT INTO {dialect.QuoteIdentifier(table)} ({columns}) SELECT {parameters}"
            + $" WHERE NOT EXISTS (SELECT 1 FROM {dialect.QuoteIdentifier(table)} WHERE {where})", token,
            [.. values.Select(value => ($"@{value.Column}", value.Value))]);
    }
```
*`tools/DataPipeline/GameDataImporter.cs:124-144`*

먼저 `UPDATE`를 하고, 갱신된 행이 없으면 `INSERT ... SELECT ... WHERE NOT EXISTS`다. 세 엔진에서 같은 뜻이다. 대가는 두 문장이 한 트랜잭션 안에 있어야 안전하다는 점(반영기는 Master 전체를 한 트랜잭션으로 묶는다)과, 경합이 큰 곳에는 쓸 수 없다는 점이다. 기획 자료 반영은 도구 한 개가 순차로 하는 일이라 괜찮다.

**(3) 행 잠금: 한 곳만 분기한다.** 읽은 값을 근거로 갱신할 때 다른 트랜잭션이 끼어들지 못하게 `SELECT ... FOR UPDATE`를 쓴다. SQLite는 이 문법이 없고, 애초에 쓰기 잠금이 파일 전체라 필요도 없다. 그래서 Provider가 SQLite이면 절을 빼는 분기가 코드에 직접 있다.

```csharp
            var lockClause = dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE";
            await using (var command = Command(connection, transaction,
                "SELECT ItemCode,ItemQuantity,Gold,ClaimedAtUnixMs,ExpiresAtUnixMs FROM Mail WHERE MailId=@mail AND CharacterId=@id" + lockClause))
```
*`DBWorkerServer/EconomyRepository.cs:274-276`*

같은 분기가 `EconomyRepository`·`QuestRepository`에 몇 번 더 나온다. 방언 인터페이스에 `LockClause` 같은 멤버를 두면 깔끔하겠지만 쓰는 곳이 세 군데라 지금은 한 줄 삼항으로 둔다. 네 군데가 넘으면 인터페이스로 올릴 신호다.

**(4) 하위 질의의 `LIMIT`.** 영수증 정리 SQL에 주석이 적혀 있다.

```csharp
    /// <summary>
    /// 파생 표로 한 겹 감싼 이유는 MySQL 때문이다 — <c>IN (SELECT ... LIMIT n)</c> 을 그대로는 받지 않는다.
    /// 이 모양은 SQLite·MySQL·PostgreSQL 셋 다에서 같은 뜻으로 돈다.
    /// </summary>
    private const string DeleteBatchSql = """
        DELETE FROM OperationReceipt WHERE RequestId IN (
            SELECT RequestId FROM (
                SELECT RequestId FROM OperationReceipt WHERE CompletedAtUnixMs < @cutoff
                ORDER BY CompletedAtUnixMs LIMIT @batch
            ) AS expired)
        """;
```
*`DBWorkerServer/OperationReceiptCleanup.cs:38-48`*

MySQL은 `IN (SELECT ... LIMIT n)`를 그대로 받지 않아서 파생 표(`AS expired`)로 한 겹 감쌌다. 한 엔진의 제약 때문에 **세 엔진 공통의 모양**이 된 예다. 공통 부분집합 위에서 쓰면 방언을 늘리지 않아도 되지만, SQL이 조금 어색해지는 것이 값이다.

### 30.3.5 DBWorker의 입구: 키, 역할, 월드

DBWorker의 `Program.cs`는 설정을 읽고 검증한 뒤 서버를 올린다. 앞부분이다.

```csharp
    builder.Services.AddRelationalPersistence(builder.Configuration);
    var options = builder.Configuration.GetSection("DBWorker").Get<DbWorkerOptions>() ?? new DbWorkerOptions();
    options.AcceptedKeys = InternalKeyRing.FromPairs(builder.Configuration.GetSection("DBWorker:InternalKeys").GetChildren()
        .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty)));
    options.Validate();
    var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("db-worker", true);
    if (identity.WorldId != options.WorldId)
        throw new InvalidOperationException("DBWorker ServiceIdentity world does not match DBWorker world.");
```
*`DBWorkerServer/Program.cs:15-23`*

마지막 두 줄에 주목한다. `ServiceIdentity`의 월드와 `DBWorker:WorldId`가 다르면 **뜨지 않는다.** 월드 1의 Game DB 연결 문자열을 가진 프로세스가 "나는 월드 2"라고 등록소에 올라가면 월드 2의 서버들이 월드 1 DB에 쓰게 된다. 설정 실수를 기동 실패로 바꾼 것이다. 호출자 키 검증은 `DbWorkerOptions.Validate`가 본다.

```csharp
    public void Validate()
    {
        AcceptedKeys.RequireCallers("DBWorker:InternalKeys", "gateway", "field", "npc", "character-info", InternalSecurity.OperatorRole);
        if (WorldId <= 0 || WriterLeaseSeconds is < 5 or > 120
            || InventoryCapacity is < 1 or > 1000 || string.IsNullOrWhiteSpace(Redis) || string.IsNullOrWhiteSpace(AdvertiseHost)
            || OperationReceiptRetentionDays > 3650 || OperationReceiptCleanupIntervalMinutes is < 1 or > 1440)
            throw new InvalidOperationException("DBWorker configuration is invalid.");
    }
```
*`DBWorkerServer/DbWorkerOptions.cs:36-43`*

호출자 역할 다섯(`gateway`·`field`·`npc`·`character-info`·`ops`)의 키가 모두 설정돼 있어야 뜬다. 이 키들이 어떻게 회전되고 왜 쌍마다 다른지는 34장 몫이고 여기서는 "역할마다 키가 다르다"만 쓴다.

요청이 들어오면 미들웨어가 순서대로 검사한다.

```csharp
    // 무인증 요청은 DB를 쓰지 않으므로 한정된 DB 슬롯을 점유할 이유가 없다.
    bool Authorized(HttpRequest request) => options.AcceptedKeys.Matches(
        request.Headers[InternalSecurity.CallerHeader], request.Headers[InternalSecurity.KeyHeader]);
    // 키가 맞아도 아무 경로나 부를 수 있으면 안 된다. 인터넷에 노출된 Gateway 하나가 탈취되었을 때
    // 아이템 지급·캐릭터 이관·캐릭터 생성·삭제·우편 발송까지 번지지 않게, 특권 경로는 부를 수 있는 역할을 좁힌다.
    bool AllowedFor(HttpRequest request)
    {
        string caller = request.Headers[InternalSecurity.CallerHeader].ToString();
        if (caller == InternalSecurity.OperatorRole) return true;
        if (request.Path.StartsWithSegments("/internal/gm") || request.Path.StartsWithSegments("/internal/characters"))
            return caller == "character-info";
        if (request.Path.StartsWithSegments("/internal/mail/send")) return false;
        return true;
    }
    app.Use(async (context, next) =>
    {
        if (!context.Request.Path.StartsWithSegments("/internal")
            || !HttpMethods.IsPost(context.Request.Method))
        {
            await next();
            return;
        }

        if (!Authorized(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!AllowedFor(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var limiter = context.RequestServices.GetRequiredService<DbRequestLimiter>();
        if (!limiter.TryEnter(out var lease))
        {
            metrics.LimiterRejected();
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { result = (int)CharacterServiceResult.Overloaded });
            return;
        }

        using (lease)
        {
            await next();
        }
    });
```
*`DBWorkerServer/Program.cs:91-139`*

읽는 순서가 곧 보호의 순서다.

1. **`/internal` 아래 POST만 검사한다.** `/health`·`/metrics` 같은 경로는 그대로 지난다.
2. **`Authorized`**: 호출자 헤더(`X-Internal-Caller`)와 키 헤더(`X-Internal-Key`)가 맞아야 한다. 키 비교는 상수 시간으로 하도록 만들었다(141행 주석: "어디까지 맞았는지가 응답 시간으로 새어 나가지 않게". `InternalKeyRing.Matches`는 키 꾸러미 전체를 끝까지 비교한다). 실패하면 401이다. **주석이 이 검사를 제한기보다 앞에 둔 이유를 적었다.** "무인증 요청은 DB를 쓰지 않으므로 한정된 DB 슬롯을 점유할 이유가 없다."
3. **`AllowedFor`**: 키가 맞아도 경로마다 부를 수 있는 역할이 다르다. `/internal/gm`과 `/internal/characters`는 `character-info`만(운영 키 `ops`는 예외), `/internal/mail/send`는 `ops` 외에는 아무도 못 부른다. 인터넷에 열린 Gateway 하나가 탈취돼도 아이템 지급·캐릭터 삭제로 번지지 않게 하려는 장치다.
4. **제한기**: 마지막이다. 슬롯이 없으면 `dbworker.limiter.rejected`를 올리고 **즉시 503**과 `Overloaded` 결과를 돌려준다.

엔드포인트는 공통 모양이다. 호출자 인증을 한 번 더 확인하고, 요청의 `WorldId`를 비교한 뒤 Repository를 부른다. (인증을 두 번 보는 이유는 코드에 적혀 있지 않다. 미들웨어가 `/internal`의 POST만 거르므로 다른 모양으로 열린 경로가 생겨도 인증이 남는 효과가 있다는 것은 추정이다.)

```csharp
    app.MapPost("/internal/characters/list", async (HttpRequest http, CharacterListRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ListAsync(request.AccountId, token)));
```
*`DBWorkerServer/Program.cs:145-146`*

`Valid`는 `Authorized(request) && world == options.WorldId`이고, 월드가 다르면 `WorldMismatch`를 200으로 돌려준다(키가 틀리면 401). 이 모양이 `app.MapPost` 36개에 되풀이된다(`grep -c`로 센 값).

#### Repository 분할

요청 처리 코드는 기능별 Repository 여덟 개로 나뉘어 있다. 줄 수는 `wc -l`로 센 값이다.

| 파일 | 줄 수 | 맡은 일 | 읽는 DB |
| --- | ---: | --- | --- |
| `CharacterRepository` | 579 | 목록·생성·삭제·입장, writer lease(acquire·save·release), 장비 | Game, Master(읽기) |
| `CombatRepository` | 452 | 전투 기준 자료, 처치 보상, 아이템 버리기 | Game, Master(읽기) |
| `EconomyRepository` | 550 | 상점, 우편, 거래 정산 | Game, Master(읽기) |
| `QuestRepository` | 379 | 퀘스트 수락·완료 | Game, Master(읽기) |
| `NpcRepository` | 335 | NPC 맵 lease, 상태 저장, 스폰 목록 | Game |
| `SocialRepository` | 294 | 친구, 길드 | Game |
| `GmRepository` | 288 | 운영 명령(캐릭터 수정, 아이템 지급, 이관) | Game, Master(읽기) |
| `SkillRepository` | 61 | 스킬 표 읽기 | Master(읽기) |

옆에 세 개가 더 있다. `AnomalyRepository`(치팅 의심 보고, Log DB), `RankingService`(Redis 랭킹), `GameLogWriter`(게임 로그, Log DB). 분할의 기준은 **업무 영역**이고, 모든 Repository가 같은 모양(연결 팩토리·방언·옵션을 생성자로 받는다)이라 한 파일을 읽으면 나머지가 읽힌다. 대신 **코드 모양이 같아서 복제된 것도 많다.** 오류를 DB 실패 응답으로 바꾸는 `FailFromDatabase`, 재시도 루프, 영수증 확인이 Repository마다 비슷하게 따로 있다. 학습용으로 읽기는 쉽지만 한 곳을 고치면 여섯 곳을 따라 고쳐야 한다.

### 30.3.6 제한기: 기다리지 않고 거절한다

제한기는 열두 줄이다.

```csharp
namespace DBWorkerServer;

public sealed class DbRequestLimiter(int capacity)
{
    private readonly SemaphoreSlim _slots = new(capacity, capacity);

    public bool TryEnter(out IDisposable lease)
    {
        if (!_slots.Wait(0))
        {
            lease = EmptyLease.Instance;
            return false;
        }

        lease = new Lease(_slots);
        return true;
    }

    private sealed class Lease(SemaphoreSlim slots) : IDisposable
    {
        private SemaphoreSlim? _slots = slots;

        public void Dispose() => Interlocked.Exchange(ref _slots, null)?.Release();
    }
```
*`DBWorkerServer/DbRequestLimiter.cs:1-24`*

`SemaphoreSlim`을 `Wait(0)`으로 쓴다. 기다리지 않는다. 슬롯이 없으면 그 자리에서 `false`다. 대기열을 두지 않은 이유는 DBWorker 앞에 이미 Field의 레인 큐가 있기 때문이다([26장](../part6-concurrency/ch26-actor-queue-backpressure.md)). 큐를 두 겹으로 쌓으면 대기 시간이 합쳐져 "응답은 오는데 이미 늦은" 요청이 생긴다. 한 곳은 **기다리고**(Field 큐) 다른 곳은 **거절한다**(DBWorker 제한기)는 역할 분담이다.

용량은 `Program.cs` 46~47행에서 정한다.

```csharp
    var databaseProvider = builder.Configuration[$"{RelationalDatabaseOptions.SectionName}:Provider"] ?? string.Empty;
    builder.Services.AddSingleton(new DbRequestLimiter(databaseProvider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase) ? 8 : 64));
```
*`DBWorkerServer/Program.cs:46-47`*

SQLite는 8, 나머지는 64다. SQLite가 작은 이유는 코드에 적혀 있지 않다. 쓰기가 어차피 한 줄(게이트)이라 동시에 많이 받아 봐야 줄 서는 요청만 늘기 때문이라는 것이 추정이다. **이 숫자들이 코드에 박혀 있다**는 점은 약점으로 30.5절에 적는다. 또 하나 짚을 것은 제한기와 풀 상한의 관계다. 제한기 64와 풀 기본 100은 공교롭게 서로 어긋나지 않지만, 운영자가 `MaxPoolSize`를 32로 낮추면 **제한기를 통과한 요청이 풀에서 기다리다** 시간 초과로 떨어지는 구간이 생긴다. 두 숫자가 서로를 모른다.

### 30.3.7 쓰기 게이트와 Repository의 한 요청

SQLite는 쓰기 잠금이 **파일 전체**다. 두 연결이 동시에 쓰기를 시작하면 뒤의 것은 `database is locked`로 떨어진다. 서버는 이것을 오류로 내는 대신 프로세스 안에서 줄을 세운다.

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

`SemaphoreSlim(1, 1)`이 **정적**이다. 한 프로세스 안의 모든 쓰기가 이 하나를 통과한다. 다른 엔진에서는 `EmptyLease`를 돌려줘 아무 일도 하지 않는다. 이 장치의 효과를 30.4.5절에서 직접 쟀다(대기 시한을 1초로 낮춘 실험에서 게이트가 없으면 1.1초 뒤 `database is locked`, 게이트가 있으면 앞 쓰기가 끝난 직후 입장). 하지만 **프로세스 안에서만 유효하다.** 월드 1과 월드 2의 DBWorker, LoginServer가 같은 `log.db` 파일에 쓰면(개발 기본 구성이 그렇다) 서로의 게이트는 서로를 모른다. SQLite가 개발용인 이유 중 하나다.

Repository가 이 모든 것을 어떻게 한 요청 안에서 엮는지, `acquire`의 앞부분을 본다.

```csharp
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            var catalog = await EquipmentCatalogAsync(token);
            await using var connection = await connections.OpenAsync("Game", token); await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token); var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET OwnerId=@owner, OwnerEpoch=OwnerEpoch+1, LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)", token, ("@owner", request.OwnerId), ("@expiry", expiry), ("@id", request.CharacterId), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.Busy); }
```
*`DBWorkerServer/CharacterRepository.cs:163-168`*

순서가 의미를 가진다. (1) **게이트에 먼저 들어간다.** 연결을 먼저 열고 게이트에서 기다리면 풀의 연결 하나를 기다리는 동안 붙잡는 꼴이다. (2) 연결은 논리 이름 `"Game"`으로 연다. (3) 쓰기 트랜잭션을 방언에게 시작시킨다. (4) 같은 트랜잭션 안에서 **DB 시각**을 읽고 만료 시한을 계산한다. 그 뒤의 조건부 `UPDATE`가 27장의 주제다.

실패는 두 겹으로 처리된다. 먼저 실패를 분류해 응답 코드로 바꾼다.

```csharp
    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation, int error = 0, string id = "")
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        _logger.LogError(exception, "[CharacterRepository.{Operation}] DB 예외 Kind: {Kind} RequestId: {RequestId}", operation, kind, id);
        return Fail<T>(kind == DatabaseErrorKind.DuplicateKey ? CharacterServiceResult.RequestConflict : CharacterServiceResult.DatabaseFailure, error, id);
    }
```
*`DBWorkerServer/CharacterRepository.cs:566-572`*

`DuplicateKey`는 `RequestConflict`(재시도해도 같은 결과이므로 재시도 대상이 아니다), 나머지는 전부 `DatabaseFailure`다. 그리고 `DatabaseFailure`만 재시도한다.

```csharp
    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)CharacterServiceResult.DatabaseFailure || attempt == 3)
            {
                return last;
            }

            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(RetryDelay(attempt), token);
        }

        return last!;
    }

    /// <summary>지수 백오프 + 지터. 같은 순간에 실패한 요청들이 한꺼번에 다시 몰리지 않게 한다.</summary>
    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20));
```
*`DBWorkerServer/CharacterRepository.cs:543-563`*

최대 3번, 20ms·40ms에 0~20ms의 지터를 더해 기다린다. 지터의 이유는 주석이 적었다. "같은 순간에 실패한 요청들이 한꺼번에 다시 몰리지 않게 한다." 이 재시도의 안전성(같은 영수증 번호로 다시 시도해도 두 번 반영되지 않는가)은 28장에서 본다. 여기서는 구조만 기억한다. **`Busy`·`Deadlock`·`SerializationFailure`·풀 고갈·연결 끊김이 전부 같은 `DatabaseFailure`가 되고 같은 방식으로 3번 재시도된다.** 30.4.4절이 그 결과다.

### 30.3.8 백그라운드 서비스: 요청과 무관하게 도는 일

DBWorker에는 요청 경로 밖에서 도는 일이 셋 있다. 둘이 DB 계층과 직접 관련된다.

**영수증 정리(`OperationReceiptCleanup`).** 멱등 영수증(`OperationReceipt`)은 같은 요청이 두 번 반영되지 않게 하려고 남기는 행이다(28장). 그 일에 필요한 시간은 클라이언트가 재시도하는 몇 초뿐인데 행은 영원히 쌓인다. 이 서비스는 보관 기간(기본 14일, `DBWorker:OperationReceiptRetentionDays`)이 지난 행을 한 시간마다 지운다. 보관 기간을 **기술이 아니라 정책**이 정한다는 설명이 클래스 주석에 길게 있다. "정산·고객 지원 문의에 며칠까지 답하는가"가 14일의 근거다. 지우는 방식이 요점이다.

```csharp
    public async Task PruneAsync(CancellationToken token)
    {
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

        if (removed > 0)
            logger.LogInformation("Operation receipts pruned. World={WorldId} Removed={Removed} RetentionDays={RetentionDays}",
                options.WorldId, removed, options.OperationReceiptRetentionDays);
    }
```
*`DBWorkerServer/OperationReceiptCleanup.cs:80-104`*

한 번에 2,000행씩 지우고 한 회차에 10만 행에서 멈춘다. 이유는 코드 주석과 [production-gap](../../docs/production-gap.md)이 같다. 큰 `DELETE` 한 방은 표를 오래 잠가 게임 요청이 함께 밀린다. 작게 나눠 지우면 각 잠금이 짧고, 중간에 서버가 죽어도 다음 회차가 이어서 지운다. 정리가 실패해도 게임은 돌고(`DbException`을 삼키고 경고만 남긴다) 다음 회차가 다시 시도한다. 이 정리를 빠르게 하는 것이 `0010_operation_receipt_retention` 마이그레이션의 색인(`CompletedAtUnixMs`)이다. 색인이 없으면 "지우려는 질의"가 표 전체를 훑는다.

한 가지가 빠져 있다. **이 서비스는 `DatabaseWriteGate`를 쓰지 않는다**(저장소에서 `DatabaseWriteGate.EnterAsync`를 찾으면 Repository들과 LoginServer 저장소들만 나오고 이 서비스는 없다, 실행 확인). SQLite에서는 게이트 밖의 쓰기가 게이트 안의 쓰기와 같은 파일 잠금을 다투게 되어 드라이버의 5초 대기 뒤 `database is locked`로 실패할 수 있다. 그 경우 위 `catch`가 삼키고 다음 회차를 기다리므로 게임에는 영향이 없지만 정리가 늦어진다. 개발용 DB의 문제라 우선순위는 낮다.

**게임 로그 적재(`GameLogWriter`).** Field와 Gateway가 보낸 게임 사건을 Log DB에 배치로 쌓는다. 설계의 핵심 결정이 클래스 주석에 있다. "게임 루프와 게임 트랜잭션은 이 적재를 절대 기다리지 않는다."

```csharp
    /// <summary>한 번의 INSERT에 담는 최대 줄 수. 파라미터 수(9칸 × 줄 수)가 드라이버 상한에 닿지 않는 크기다.</summary>
    private const int BatchSize = 200;

    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(1);

    private static readonly string[] SqlIdentifiers =
    [
        "OccurredAtUnixMs", "CharacterId", "EventType", "AccountId", "GameEvent", "WorldId", "Detail", "IntA", "IntB", "IntC"
    ];

    private readonly Channel<GameEventRecord> _queue = Channel.CreateBounded<GameEventRecord>(
        new BoundedChannelOptions(8192) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
```
*`DBWorkerServer/GameLogWriter.cs:21-32`*

큐는 8,192칸이고 가득 차면 **버린다**(이 절의 코드는 `DropWrite`이던 때의 것이다. **고쳐짐**: 지금은 `FullMode.Wait`이고 `TryWrite`가 false일 때 센다. 32장 32.4.3절). 로그 한 줄을 지키자고 전투를 멈추는 것이 더 나쁘다는 의식적인 선택이다. 대신 버린 수를 지표(`gamelog.events.dropped`)로 드러낸다. 정산처럼 한 줄도 잃으면 안 되는 값은 이 길로 보내지 않고 Game DB 트랜잭션 안에 남긴다. 이 파이프라인의 속은 32장([게임 로그](../../docs/operations-runbook.md#game-log))이 다룬다. 이 장에서 볼 것은 두 가지다. Log DB가 Game DB와 **다른 연결**이라 로그 적재가 밀려도 게임 트랜잭션의 풀을 쓰지 않는다는 것, 그리고 이 서비스도 게이트를 쓰지 않는다는 것이다.

### 30.3.9 마이그레이션: 스키마를 바꾸는 유일한 길

스키마의 원본은 `database/migrations` 하나다(예전에 있던 `database/schema/`는 삭제됐다, [사용 안내](../../docs/usage.md)). 구조는 이렇다.

```text
database/migrations/
  sqlite/ | mysql/ | postgresql/        엔진마다 한 벌 (번호와 이름이 세 벌 모두 같다)
    account/  master/  game/  log/      논리 DB마다 사다리가 따로다
      0001_baseline.sql                 적용(up) 스크립트
      0002_password_hash.sql
      …
      down/0001_baseline.sql            되돌리기 스크립트 (up마다 짝)
```

번호는 **논리 DB 안에서만 센다.** 예전에는 번호가 전역이라 account·master·game 세 사다리가 같은 번호를 서로 다른 뜻으로 써서 `002`와 `003`이 둘 다 "v2"인 일이 있었다고 카탈로그 주석이 적었다. 지금은 account 3개, master 6개, game 10개, log 2개이고(실행 확인), 세 엔진 폴더에 같은 번호가 같은 이름으로 있다(`find`로 센 `.sql`은 up 21개, down 21개씩이다). 이 "세 벌이 같은 번호"가 방언 전략의 마이그레이션 쪽이다. 엔진마다 SQL은 다르지만(`AUTO_INCREMENT` ↔ `GENERATED ... AS IDENTITY` ↔ `INTEGER PRIMARY KEY`) 번호와 의미는 같다.

#### 카탈로그: 이름 규칙, 체크섬, 단계 판정

폴더를 읽어 목록을 만드는 코드다.

```csharp
    public static IReadOnlyList<Migration> Load(string repositoryRoot, DatabaseProvider provider, string database)
    {
        var directory = Path.Combine(repositoryRoot, "database", "migrations", ProviderFolder(provider), database);
        if (!Directory.Exists(directory)) throw new InvalidOperationException($"마이그레이션 디렉터리가 없다: {directory}");

        var migrations = new List<Migration>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            if (id.Length < 5 || !int.TryParse(id.AsSpan(0, 4), out _) || id[4] != '_')
                throw new InvalidOperationException($"마이그레이션 파일 이름은 NNNN_이름.sql 이어야 한다: {path}");
            var down = Path.Combine(directory, "down", id + ".sql");
            var script = File.ReadAllText(path);
            migrations.Add(new Migration(id, Checksum(script), path, File.Exists(down) ? down : null, PhaseOf(script)));
        }

        if (migrations.Count == 0) throw new InvalidOperationException($"마이그레이션이 하나도 없다: {directory}");
        var duplicated = migrations.GroupBy(migration => migration.Order).FirstOrDefault(group => group.Count() > 1);
        if (duplicated is not null)
            throw new InvalidOperationException($"같은 번호를 쓰는 마이그레이션이 있다: {string.Join(", ", duplicated.Select(migration => migration.Id))}");
        return migrations;
    }
```
*`tools/DatabaseMigrator/MigrationCatalog.cs:57-78`*

파일 이름은 `NNNN_이름.sql` 형식을 **강제**한다(63~67행). 번호가 앞 네 자리라 문자열 정렬이 곧 순서다. 같은 번호가 둘이면 도구가 시작 전에 거절한다. 아직 아무것도 적용하기 전에 이름 문제로 멈추는 것이 중간에 실패하는 것보다 싸다. 두 가지가 더 있다. 체크섬과 단계 판정이다.

```csharp
    private static string Checksum(string script)
        // 줄 끝 문자는 내용이 아니다. 같은 스크립트가 CRLF·LF로 갈려 체크섬이 달라지면 적용된 DB가 전부 거짓 경보를 낸다.
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(script.ReplaceLineEndings("\n")))).ToLowerInvariant();
```
*`tools/DatabaseMigrator/MigrationCatalog.cs:80-82`*

**체크섬은 파일 내용의 SHA-256이고, 줄 끝 문자를 `\n`으로 통일한 뒤에 계산한다.** 같은 스크립트를 Windows가 CRLF로, Linux가 LF로 저장해도 같은 값이 나와야 하기 때문이다. 이 정규화가 없으면 개발자의 체크아웃 설정 하나로 이미 적용된 DB 전부가 "내용이 바뀌었다"고 거짓 경보를 낸다. 실제로 CRLF로 바꿔도 체크섬이 통과하는 것을 30.7절 실습 4에서 확인한다.

```csharp
    private static MigrationPhase PhaseOf(string script)
    {
        if (Regex.IsMatch(script, @"^\s*--\s*phase:\s*expand\b", RegexOptions.IgnoreCase | RegexOptions.Multiline))
            return MigrationPhase.Expand;
        return Regex.IsMatch(script, @"\b(DROP\s+(TABLE|COLUMN|INDEX|CONSTRAINT)|RENAME\s+(TO|COLUMN))\b", RegexOptions.IgnoreCase)
            ? MigrationPhase.Contract
            : MigrationPhase.Expand;
    }
```
*`tools/DatabaseMigrator/MigrationCatalog.cs:91-98`*

**단계(expand/contract)는 사람의 선언이 아니라 스크립트 내용으로 판정한다.** `DROP TABLE|COLUMN|INDEX|CONSTRAINT`나 `RENAME TO|COLUMN`이 하나라도 있으면 축소다. 주석이 이유를 적었다. 머리말에 적게 하면 언젠가 빠뜨리고, 빠뜨린 그 한 번이 서비스를 멈추는 배포가 된다. 판정이 지나칠 때는 `-- phase: expand` 한 줄로 덮어쓰되 "왜 안전한지 그 자리에 함께 적는다". 이 저장소의 `game` 사다리에서는 `0003_item_enhance_and_new_slots`(장비 표를 새 표로 갈아끼우며 `DROP TABLE`)와 `0009_npc_map_lease`(`DROP TABLE NpcWorldLease`)가 축소로 판정된다(실행 확인). `-- phase: expand` 머리말을 쓴 스크립트는 **없다.**

#### 저널과 적용: 스크립트와 기록을 한 트랜잭션에

적용 이력은 DB 안의 `SchemaMigration` 표 하나에 남는다.

```csharp
    private async Task EnsureJournalAsync(DbConnection connection, CancellationToken token)
    {
        var idType = dialect.Provider == DatabaseProvider.Sqlite ? "TEXT" : "VARCHAR(64)";
        var suffix = dialect.Provider == DatabaseProvider.MySql ? " ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin" : string.Empty;
        await ExecuteAsync(connection, null,
            $"CREATE TABLE IF NOT EXISTS {Quote(JournalTable)} ("
            + $"{Quote("MigrationId")} {idType} NOT NULL PRIMARY KEY,"
            + $"{Quote("Checksum")} CHAR(64) NOT NULL,"
            + $"{Quote("AppliedAtUnixMs")} BIGINT NOT NULL){suffix}", token);
    }
```
*`tools/DatabaseMigrator/MigrationRunner.cs:122-131`*

`CREATE TABLE IF NOT EXISTS`라 첫 실행에 저절로 만들어진다. 기본키가 `MigrationId`(파일 이름)라서 **"몇 번까지 했는가"가 아니라 "어느 것을 했는가"**를 이름으로 기록한다. 이 차이가 논리 DB마다 번호를 따로 세도 충돌하지 않게 한다. `Checksum`은 적용 당시 파일의 SHA-256이다. 이제 올리는 쪽이다.

```csharp
    public async Task<IReadOnlyList<string>> UpAsync(string connectionName, string database, int? targetOrder = null,
        bool allowContract = false, CancellationToken token = default)
    {
        var migrations = MigrationCatalog.Load(repositoryRoot, dialect.Provider, database);
        await using var connection = await connections.OpenAsync(connectionName, token);
        await EnsureJournalAsync(connection, token);
        var applied = await AppliedAsync(connection, token);
        // 빈 DB 는 "지금 이 스키마를 쓰고 있는 앱"이 없다. 사다리를 통째로 올리는 것이 유일한 길이다.
        var freshDatabase = applied.Count == 0;
        var executed = new List<string>();

        foreach (var migration in migrations.Where(migration => targetOrder is null || migration.Order <= targetOrder))
        {
            if (applied.TryGetValue(migration.Id, out var checksum))
            {
                if (checksum != migration.Checksum)
                    throw new InvalidOperationException(
                        $"이미 적용된 마이그레이션의 내용이 바뀌었다: {database}/{migration.Id}. 스크립트를 되돌리고 새 마이그레이션을 추가해야 한다.");
                continue;
            }

            if (migration.Phase == MigrationPhase.Contract && !allowContract && !freshDatabase)
                throw new InvalidOperationException(
                    $"축소 마이그레이션은 돌고 있는 DB 에 그냥 적용하지 않는다: {database}/{migration.Id}. "
                    + "옛 모양을 쓰는 프로세스가 모두 내려간 뒤 --allow-contract 로 적용한다(docs/operations-runbook.md 7절).");

            await ApplyAsync(connection, migration, File.ReadAllText(migration.UpPath), forward: true, token);
            executed.Add(migration.Id);
        }

        return executed;
    }
```
*`tools/DatabaseMigrator/MigrationRunner.cs:31-62`*

한 번의 `UpAsync`는 파일을 번호 순으로 훑으며 세 가지를 판정한다.

```mermaid
flowchart TD
  S["다음 마이그레이션 파일"] --> A{"저널에 이미 있는가"}
  A -- 예 --> B{"체크섬이 같은가"}
  B -- 아니오 --> E1["중단: 이미 적용된 내용이 바뀌었다<br/>새 마이그레이션을 추가하라"]
  B -- 예 --> N["건너뛰고 다음으로"]
  A -- 아니오 --> C{"축소인가"}
  C -- 예 --> D{"빈 DB이거나<br/>--allow-contract인가"}
  D -- 아니오 --> E2["중단: 돌고 있는 DB에<br/>축소를 그냥 적용하지 않는다"]
  D -- 예 --> P["적용"]
  C -- 아니오 --> P
  P --> N
```

**빈 DB(`applied.Count == 0`)는 축소 검사에서 제외된다.** 처음부터 사다리를 올리는 중에는 깨질 앱이 없기 때문이다. 이 예외 덕분에 개발자가 새 DB를 만들 때는 `--allow-contract` 없이 열 개를 한 번에 올릴 수 있다. 반대로 말하면 **0001만 적용된 DB는 이미 "돌고 있는 DB"**다.

![마이그레이션 적용 흐름(애니메이션): 파일이 이름 검사, 체크섬, 저널 대조, 단계 판정, 적용을 지나 저널에 한 줄씩 쌓인다](../images/ch30-migration-flow.svg)

적용 한 칸은 이렇게 한다.

```csharp
    // 스크립트와 저널 기록을 한 트랜잭션에 묶는다. PostgreSQL·SQLite는 DDL도 트랜잭션 안이라 실패하면 통째로 되돌아간다.
    // MySQL은 DDL이 암묵적으로 커밋되므로 이 방식으로는 중간 실패가 반쯤 바뀐 DB를 남긴다 — 그래서 올리기는 ApplyByStepsAsync 를 쓴다.
    private async Task ApplyAsync(DbConnection connection, Migration migration, string script, bool forward, CancellationToken token)
    {
        await using var transaction = await connection.BeginTransactionAsync(token);
        try
        {
            await ExecuteAsync(connection, transaction, script, token);
            if (forward)
                await ExecuteAsync(connection, transaction,
                    $"INSERT INTO {Quote(JournalTable)} ({Quote("MigrationId")},{Quote("Checksum")},{Quote("AppliedAtUnixMs")}) VALUES (@id,@checksum,@appliedAt)", token,
                    ("@id", migration.Id), ("@checksum", migration.Checksum),
                    ("@appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            else
                await ExecuteAsync(connection, transaction, $"DELETE FROM {Quote(JournalTable)} WHERE {Quote("MigrationId")}=@id", token, ("@id", migration.Id));
            await transaction.CommitAsync(token);
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new InvalidOperationException($"마이그레이션 실패: {(forward ? "up" : "down")} {migration.Id} — {exception.Message}", exception);
        }
    }
```
*`tools/DatabaseMigrator/MigrationRunner.cs:98-120`*

**스크립트 본문과 저널 `INSERT`를 한 트랜잭션에 묶는다.** 스크립트가 성공했는데 저널 기록 전에 프로세스가 죽는 일, 반대로 저널만 남고 스크립트는 반영 안 되는 일이 생기지 않게 하려는 것이다. 실패하면 롤백하고 예외로 감싸 던진다. 그런데 이 안전은 **엔진에 따라 다르다.** 주석이 정확히 적었다. PostgreSQL과 SQLite는 DDL도 트랜잭션 안이라 실패하면 통째로 되돌아가지만 **MySQL은 DDL이 암묵적으로 커밋**되므로 중간에 실패하면 표는 남고 저널만 비게 된다. 이것을 세 엔진에서 실제로 재현한 것이 30.4.1절이다. (고친 뒤에는 MySQL의 올리기가 이 메서드가 아니라 문장 단위 진행 기록을 남기는 `ApplyByStepsAsync`를 쓴다. 이 메서드는 PostgreSQL·SQLite의 올리기와 모든 엔진의 되돌리기에 쓰인다. 주석도 그렇게 고쳤다.)

#### 되돌리기(down)와 그 한계

`DownAsync`는 목표 번호보다 큰 것을 **역순**으로 되돌린다. 짝이 없는 마이그레이션이 하나라도 걸리면 예외다.

```csharp
    public async Task<IReadOnlyList<string>> DownAsync(string connectionName, string database, int targetOrder, CancellationToken token = default)
    {
        var migrations = MigrationCatalog.Load(repositoryRoot, dialect.Provider, database);
        await using var connection = await connections.OpenAsync(connectionName, token);
        await EnsureJournalAsync(connection, token);
        var applied = await AppliedAsync(connection, token);
        var reverted = new List<string>();

        foreach (var migration in migrations.Where(migration => migration.Order > targetOrder).Reverse())
        {
            if (!applied.ContainsKey(migration.Id)) continue;
            if (migration.DownPath is null)
                throw new InvalidOperationException($"되돌리기 스크립트가 없다: {database}/{migration.Id}");
            await ApplyAsync(connection, migration, File.ReadAllText(migration.DownPath), forward: false, token);
            reverted.Add(migration.Id);
        }

        return reverted;
    }
```
*`tools/DatabaseMigrator/MigrationRunner.cs:65-83`*

"되돌리기 없음"이 이 도구에서 어떤 뜻인지 정확히 해 둔다. **이 저장소의 모든 마이그레이션에는 down 짝이 있다**(up 21개, down 21개). 도구의 `--status`가 `(되돌리기 없음)`을 표시하는 것은 짝이 없을 때뿐이고(`Reversible`), 지금은 그런 경우가 없다. 그러나 **down이 있다는 것이 데이터를 되돌릴 수 있다는 뜻은 아니다.** `0003`의 down을 보면 알 수 있다.

```sql
-- 슬롯 5·6에 장착된 아이템은 되돌릴 자리가 없으므로 벗긴 뒤 지운다.
DELETE FROM CharacterEquipment WHERE Slot IN (5, 6);
CREATE TABLE CharacterEquipment_Old (
    CharacterId INTEGER NOT NULL,
    Slot INTEGER NOT NULL CHECK (Slot BETWEEN 0 AND 4),
    CharacterItemId INTEGER NULL UNIQUE,
    Version INTEGER NOT NULL DEFAULT 0 CHECK (Version >= 0),
    PRIMARY KEY (CharacterId, Slot),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId),
    FOREIGN KEY (CharacterItemId) REFERENCES CharacterItem(CharacterItemId)
);
INSERT INTO CharacterEquipment_Old (CharacterId, Slot, CharacterItemId, Version)
SELECT CharacterId, Slot, CharacterItemId, Version FROM CharacterEquipment;
DROP TABLE CharacterEquipment;
ALTER TABLE CharacterEquipment_Old RENAME TO CharacterEquipment;
ALTER TABLE CharacterItem DROP COLUMN EnhanceLevel;
```
*`database/migrations/sqlite/game/down/0003_item_enhance_and_new_slots.sql:1-16`*

슬롯 5·6(장신구·보석)에 끼운 아이템은 **되돌릴 자리가 없어 지운다**(1~2행). 강화 단계(`EnhanceLevel`) 열은 값과 함께 사라진다(16행). down은 "스키마 모양을 옛 모양으로 되돌린다"이지 "그 사이에 쌓인 데이터를 복원한다"가 아니다. 그래서 상용에서 `--down`은 사고가 났을 때의 수단이 아니라 **개발·훈련용**이고(이 저장소의 DB 계약 검사가 올렸다 내렸다 다시 올리는 순서로 실제 실행해 down 스크립트가 깨지지 않았는지만 확인한다, `DatabaseContractVerification.cs` 162~167행), 상용의 되돌림은 **백업·복구**(33장)가 맡는다. 그리고 `0009` down(`DROP TABLE NpcMapLease`)은 맵별 lease 행을 모두 버린다. lease는 파생 상태라 괜찮지만 데이터를 담은 표에서는 같은 짓이 사고다.

#### 이미 적용된 .sql을 고치면 안 되는 이유

위 흐름도의 첫 번째 분기가 이 질문의 답이다. 이미 저널에 있는 마이그레이션의 체크섬이 지금 파일과 다르면 **그 어떤 것도 적용하지 않고 멈춘다.** 이유는 세 가지다.

1. **DB마다 모양이 달라진다.** 개발자 A가 `0002`를 고쳐 자기 DB에서는 새 열이 있고, 이미 `0002`를 적용한 상용 DB에는 그 열이 없다. 새 코드는 둘 중 한 곳에서 터진다. 그것도 **그 열을 처음 쓰는 요청에서 알 수 없는 SQL 오류**로.
2. **고친 파일은 다시 실행되지 않는다.** 저널에 이름이 있으니 "이미 했다"로 건너뛴다. 고쳤다는 사실이 DB에 닿을 방법이 없다.
3. **"내 DB에서는 되는데"의 절반**이 이것이다(운영 런북 3.2절의 표현).

그래서 규칙은 "고치지 마라"가 아니라 **"고치면 도구가 막는다"**이다. 고치고 싶으면 파일을 되돌리고 **새 번호의 마이그레이션을 추가한다.** 오류 메시지가 정확히 그렇게 말한다(30.4.2절에 실제 출력). 체크섬 위반을 확인하는 **자동 시험은 없다**(30.5.4절). 이 장의 실습 4가 그 빈자리를 손으로 채운다.

### 30.3.10 도구 셋: Migrator, Setup, Invoke-Migrations

마이그레이션을 실제로 돌리는 도구는 층이 셋이다.

**`DatabaseMigrator` (CLI).** 위 `MigrationRunner`를 감싼 콘솔 도구다. 인자는 `--provider`, `--database`, `--connection`, 그리고 `--up`(기본)·`--status`·`--down --to N`·`--allow-contract`다.

```csharp
    // 서버는 DB 파일을 만들지 않는다(RelationalDatabaseOptions가 ReadWriteCreate를 ReadWrite로 낮춘다).
    // 스키마의 주인인 이 도구만 없는 파일을 만든다. MySQL·PostgreSQL은 DB 생성이 운영자의 몫이라 여기서 하지 않는다.
    if (provider == DatabaseProvider.Sqlite) EnsureSqliteFile(options);
    var runner = new MigrationRunner(new RelationalConnectionFactory(Options.Create(options)), CreateDialect(provider), RepositoryPaths.FindRoot());
```
*`tools/DatabaseMigrator/Program.cs:30-33`*

SQLite 파일은 **이 도구만** 만든다(`EnsureSqliteFile`). MySQL·PostgreSQL은 DB 자체를 만드는 일이 운영자 몫이라 도구가 건드리지 않는다. 서버가 파일을 만들지 않는다는 30.3.1절의 정책과 짝이다.

**`DatabaseSetup` (개발용 초기화).** 개발 환경의 DB를 **처음부터** 만든다. 마이그레이션으로 스키마를 올리고, 이어서 기획 자료 파이프라인(23장)으로 내용을 채운다.

```csharp
// 스키마는 마이그레이션이 유일한 원본이다. 새 파일이든 이미 쓰던 파일이든 같은 사다리를 올라간다.
foreach (var (connectionName, database, _) in DevelopmentDatabaseMap.All)
{
    await PrepareSqliteAsync(connections, connectionName);
    // 개발용 DB 를 처음부터 만드는 도구다. 옛 모양을 쓰는 프로세스가 없으므로 축소도 그대로 올린다.
    // 상용 경로는 tools/deploy/Invoke-Migrations.ps1 이고, 그쪽은 축소에 명시적인 허락을 요구한다.
    var executed = await migrations.UpAsync(connectionName, database, allowContract: true);
    Console.WriteLine(executed.Count == 0
        ? $"{connectionName}: 스키마가 이미 최신이다."
        : $"{connectionName}: 마이그레이션 적용 — {string.Join(", ", executed)}");
}
```
*`tools/DatabaseSetup/Program.cs:25-35`*

이 도구는 `allowContract: true`를 준다. 개발 DB를 처음부터 만드는 도구라 깨질 앱이 없기 때문이고, 주석이 상용 경로(`tools/deploy/Invoke-Migrations.ps1`)는 축소에 명시적인 허락을 요구한다고 적었다. SQLite에서는 표를 만들기 전에 파일 단위 설정(외래 키 켜기, WAL 모드)을 건다.

```csharp
// SQLite 는 표를 만들기 전에 파일 단위 설정을 먼저 걸어야 한다. 마이그레이션 스크립트에 넣을 수 없는 이유는
// PRAGMA 가 SQLite 전용이라 세 Provider 공통 스크립트를 오염시키기 때문이다.
static async Task PrepareSqliteAsync(IRelationalConnectionFactory connections, string connectionName)
{
    await using var connection = await connections.OpenAsync(connectionName);
    await ExecuteAsync(connection, "PRAGMA foreign_keys = ON;");
    await ExecuteAsync(connection, "PRAGMA journal_mode = WAL;");
    if (Convert.ToInt32(await ScalarAsync(connection, "PRAGMA foreign_keys;")) != 1)
    {
        throw new InvalidOperationException($"SQLite foreign_keys를 활성화하지 못했다: {connectionName}");
    }
}
```
*`tools/DatabaseSetup/Program.cs:98-109`*

`PRAGMA`는 SQLite 전용이라 세 엔진 공통 마이그레이션 스크립트에 넣을 수 없어서 도구 코드에 있다. 이 장에서 실제로 돌려 본 결과가 30.7절 실습 1이다.

**`Invoke-Migrations.ps1` (배포용).** 배포 머신에서 쓰는 PowerShell 래퍼다. 논리 DB 하나가 여러 물리 DB에 적용될 수 있다는 점이 코드에 보인다.

```powershell
# 마이그레이션 폴더(account/master/game/log) 하나가 여러 물리 DB에 적용될 수 있다 — 월드마다 game DB가 따로다.
if ($null -eq $Databases) {
    $Databases = [ordered]@{
        "account" = @("account")
        "master"  = @("master")
        "game"    = @("game-world-1", "game-world-2")
        "log"     = @("log")
    }
}
```
*`tools/deploy/Invoke-Migrations.ps1:51-59`*

`game` 사다리를 `game-world-1`과 `game-world-2` 두 DB에 각각 적용한다. 이 목록은 **스크립트에 박혀 있어서** 월드를 추가할 때 `-Databases` 인자를 따로 주거나 스크립트를 고쳐야 한다(30.5절). 그리고 이 스크립트는 **서버를 띄우지 않는다.** 런북이 순서를 못 박았다. 스키마가 뒤처진 채 서버가 뜨면 첫 요청에서 알 수 없는 SQL 오류가 나므로 마이그레이션은 서버 기동 **전에** 사람이 명시적으로 돌린다. 이 순서의 전체 그림은 무중단 스키마 변경 절차에 있다.

```mermaid
flowchart LR
  A["① 확장 마이그레이션 적용<br/>옛 앱이 그대로 돈다"] --> B["② 기획 자료 반영<br/>DataPipeline --import"]
  B --> C["③ 새 앱을 한 대씩 기동<br/>옛 모양과 새 모양이 함께 쓰인다"]
  C --> D["④ 옛 앱이 모두 내려갔는지<br/>사람이 확인"]
  D --> E["⑤ 축소 마이그레이션<br/>--allow-contract"]
```

④를 도구가 하지 않는 이유는 [production-gap](../../docs/production-gap.md)이 한 문장으로 적었다. **"옛 코드가 전부 내려갔는가"는 도구가 알 수 없기 때문이다.** 그래서 도구는 막고(안전한 기본값), 풀어 주는 판단과 그 기록(`-AllowContract` 스위치)은 사람의 몫이다.

### 30.3.11 스키마 훑기: 어떤 제약이 DB에 있고 어떤 것이 없는가

마이그레이션을 실제로 적용한 SQLite DB를 열어 표를 훑어본다(30.7절 실습 1). 핵심 표와 참조 관계를 한 장에 그렸다. 같은 DB 안은 외래 키로, DB를 건너는 참조는 점선이다.

![핵심 표와 참조: Account·Master·Game 세 DB 안의 표와, 외래 키가 있는 같은 DB 안 참조 및 외래 키가 없는 DB 사이 논리 참조](../images/ch30-er-cross-db.svg)

Game DB 안의 관계만 ER 도식으로 다시 그리면 다음과 같다. `Character`가 중심이다.

```mermaid
erDiagram
  Character ||--o| CharacterRuntime : "1행, writer lease"
  Character ||--o{ CharacterItem : "소유"
  Character ||--o{ CharacterEquipment : "7슬롯"
  Character ||--o| CharacterLook : "외형"
  Character ||--o{ CharacterSkill : "습득"
  Character ||--o{ CharacterQuest : "진행"
  Character ||--o{ Mail : "수신"
  Character ||--o{ Friend : "친구"
  Guild ||--o{ GuildMember : "소속"
  Character ||--o| GuildMember : "가입"
  CharacterItem ||--o| CharacterEquipment : "착용"
  NpcSpawn ||--o| NpcState : "상태"
```

제약의 유무를 정리하면 이 DB의 "신뢰 수준"이 보인다.

| 종류 | DB가 강제하는 것 | 근거 |
| --- | --- | --- |
| **기본키** | 모든 표. `CharacterEquipment`는 `(CharacterId, Slot)`, `OperationReceipt`는 `RequestId` 하나 | `0001`·`0002` |
| **UNIQUE** | `Account.Email`, `Character.Nickname`, `Guild.Name`, `CharacterEquipment.CharacterItemId`(한 아이템은 한 슬롯에만) | `0001`·`0002`·`0005` |
| **FOREIGN KEY** | 같은 DB 안의 `Character`를 가리키는 표들(`CharacterItem`·`Runtime`·`Look`·`Equipment`·`Skill`·`Quest`·`Mail`·`Friend`·`GuildMember`), `GuildMember→Guild`, `NpcState→NpcSpawn` | 같은 마이그레이션들 |
| **CHECK** | `AccountId > 0`, 닉네임 길이 1~8, 플래그 `IN (0,1)`, `ClassCode IN (0,1,2)`, `Slot BETWEEN 0 AND 6`, `Version >= 0`, `SkillLevel >= 1`, `Status IN (0,1,2)`, 영수증 `RequestId` 길이 32, `OwnerId` 길이 ≤ 96 | 같은 마이그레이션들 |
| **FOREIGN KEY가 없는 것** | `Character.AccountId`(Account는 다른 DB), `CharacterItem.Code`(Master는 다른 DB), `OperationReceipt`(캐릭터와 연결 없음), `Guild.LeaderCharacterId`(색인만 있고 FK 없음) | 위 그림 점선, `0005`·`0008` |
| **CHECK가 없는 것** | **`Character.Gold`**, `Exp`, `Level`, `Hp`, `Mp`(음수 허용). `Mail.Gold`, `ItemQuantity`. `CharacterItem.Quantity`는 PostgreSQL의 `0004`에만 `CHECK ("Quantity" >= 1)`이 있고 SQLite·MySQL에는 없다. 세 벌이 "같은 번호, 같은 의미"여도 **제약까지 같지는 않다** | 실행 확인 |

가장 눈에 띄는 것이 **`Gold`에 `CHECK (Gold >= 0)`이 없다**는 점이다. 실제로 확인했다. 외래 키를 켠 SQLite에서 `Gold = -999`인 캐릭터가 그대로 들어갔다. 반면 `AccountId = 0`은 `CHECK constraint failed: AccountId > 0`, 존재하지 않는 캐릭터의 아이템은 `FOREIGN KEY constraint failed`로 막혔다(실행 확인, 30.7절 실습 1). 골드 차감은 애플리케이션이 조건(`Gold >= @price`)으로 막는 것이지 DB가 마지막 방어선이 되어 주지 않는다. 방어를 하나 더 두는 일(`CHECK`)은 한 줄이고 이미 있는 행에 음수가 없다는 것만 확인하면 되지만, **마이그레이션 규칙상 새 번호의 마이그레이션으로 추가**해야 한다. 이 약점은 30.5절에 적었다.

SQLite는 `PRAGMA foreign_keys = ON`을 연결마다 켜야 외래 키가 동작한다. 서버의 연결 문자열에는 `Foreign Keys=True`가 들어 있고 `DatabaseSetup`은 켜졌는지 한 번 더 확인한다(`PrepareSqliteAsync`의 마지막 `if`). 이 설정이 빠진 연결로 쓰면 외래 키가 있어도 소용이 없다.

### 30.3.12 월드 샤드, 읽기 복제, 백업

#### 월드가 샤드 키

![월드마다 DBWorker와 Game DB가 한 벌씩이고 Account, Master, Log는 월드가 함께 쓴다](../images/ch30-world-shard.svg)

이 저장소의 "샤딩"은 단순하다. **월드가 샤드 키이고 월드마다 Game DB와 DBWorker가 한 벌씩이다**([scale-out](ch31-scale-out.md) 3.3절). 월드 사이를 건너는 질의나 트랜잭션이 없고(거래·파티 보상도 한 월드 안), 월드 하나를 더 여는 일은 위에서 본 대로 설정만 다른 프로세스를 한 벌 더 띄우는 일이다. Field·Gateway·NPC가 DBWorker 주소를 찾는 길은 서비스 등록소다. DBWorker가 시작할 때 자기 주소를 올리고, 다른 서버가 **시작할 때 한 번** 읽는다(scale-out 2.2절). Field의 경로는 동적이지만 DBWorker는 샤드의 주인이라 자리를 옮기는 것이 애초에 무중단 동작이 아니기 때문이다.

한계도 분명하다. **다음 벽은 "한 월드가 DB 한 대를 넘을 때"**이고 그때부터는 캐릭터 단위 샤딩이 필요하다. 이 저장소는 그것을 **하지 않았다.** 거래와 파티 보상이 두 캐릭터를 한 트랜잭션에서 바꾸므로 캐릭터 단위로 나누면 그 트랜잭션이 샤드를 넘고 2PC나 사가가 필요해지기 때문이다. 대신 범위를 [캐릭터 단위 샤딩 — 범위](../../docs/production-gap.md#sharding-scope)에 적어 두었고 코드는 건드리지 않았다. 이 이야기의 다음 편(채널·디스커버리·월드 증설)은 31장이다.

#### 읽기 복제: Master만, 그리고 코드가 강제한다

읽기 전용 연결 `OpenReadAsync`는 복제본이 설정돼 있으면 거기로 가고 없으면 원본으로 간다. 이때 **어떤 DB가 복제본을 가질 수 있는가**를 설정이 아니라 코드에 못 박았다.

```csharp
    private static readonly HashSet<string> ReplicaSafeDatabases = new(StringComparer.OrdinalIgnoreCase) { "Master" };

    /// <summary>읽기 전용 경로가 쓸 주소. 복제본이 없으면 원본과 같다.</summary>
    public string GetReadConnectionString(string logicalName)
    {
        if (!ReadReplicas.TryGetValue(logicalName, out var replica) || string.IsNullOrWhiteSpace(replica))
            return GetConnectionString(logicalName);
        if (!ReplicaSafeDatabases.Contains(logicalName))
            throw new InvalidOperationException(
                $"복제 지연을 견디지 못하는 논리 DB에 읽기 복제본이 설정됐다: {logicalName}. "
                + $"복제본으로 읽어도 되는 것은 {string.Join(", ", ReplicaSafeDatabases)} 뿐이다.");
        return Normalize(logicalName, replica);
    }
```
*`SharedPersistence/RelationalDatabaseOptions.cs:64-76`*

허용 목록은 `{ "Master" }` 하나다. 주석이 이유를 적었다. 복제는 **항상 늦는다.** 그래서 복제본을 써도 되는가는 성능이 아니라 **자료의 성질**이 정한다. 기획 자료는 기동 중에 바뀌지 않으니 몇 초 늦어도 답이 같다. 반면 캐릭터 상태(Game)와 계정(Account)에는 **쓰고 바로 읽는 경로**가 있어 한 번이라도 늦으면 "방금 산 아이템이 없다"가 된다. 그 실수는 조용하다(에러가 아니라 옛 값이 온다). 목록을 코드에 둔 이유가 그것이다.

지연이 실제로 얼마인지, 그 지연이 무엇을 깨는지를 보이는 훈련이 `tools/ops/Invoke-ReadReplicaDrill.ps1`이다. PostgreSQL 무설치판으로 원본 한 대와 스트리밍 복제 대기 서버 한 대를 세워 지연을 재고, **복제 재생을 일부러 멈춘 동안 원본에 쓴 행이 복제본에서 "없음"으로 보이는지** 확인한다. 이 장에서 직접 돌렸다(30.7절 실습 8). 두 가지 결론이 나왔다. 지연은 같은 머신에서 `p50 0.54ms`로 작지만 **0이 아니고**, 재생을 멈추면 방금 쓴 행이 사라진다. 지연이 작다는 것이 "써도 된다"는 뜻은 아니다. 참고로 [운영 런북](../../docs/operations-runbook.md)의 8절은 설정 위반 시 "기동이 실패한다"고 적었는데 **코드는 그렇지 않다.** 시작 시 검증(`IsValid`)은 복제본 목록을 보지 않고, 허용 목록 밖의 DB를 **복제본으로 읽으려는 순간** 예외가 난다. 실제로 확인한 결과는 30.4.6절에 있다. [scale-out](ch31-scale-out.md)의 3.3절 서술("읽으려는 순간 예외로 막힌다")이 코드와 맞다.

#### 백업과 복구: 개요만

백업·복구는 33장이 본격적으로 다룬다. DB 계층 관점에서 요점만 적는다. 백업 방법은 엔진마다 다르고 이유가 있다.

| 엔진 | 방법 | 이유 |
| --- | --- | --- |
| SQLite | `VACUUM INTO` | 파일을 그냥 복사하면 WAL에만 있는 최근 트랜잭션을 놓치거나 반쯤 쓰인 페이지를 담는다 |
| MySQL | `mysqldump --single-transaction --source-data=2` | InnoDB를 잠그지 않고 일관된 스냅샷을 뜬다. 남는 binlog 위치가 시점 복구의 출발점이다 |
| PostgreSQL | `pg_dump --format=custom` | `pg_restore`로 표 단위 부분 복구가 된다 |

SQLite만 따로 작은 도구(`tools/DatabaseBackup`)가 있다. 이유는 Windows PowerShell 5.1이 .NET Framework 위에서 돌아 .NET 10 드라이버를 읽지 못해서다. 핵심 줄은 이것이다.

```csharp
    if (arguments.ContainsKey("backup"))
    {
        var target = Required(arguments, "target");
        // VACUUM INTO 는 서비스를 멈추지 않고 일관된 사본을 만든다. 파일을 그냥 복사하면
        // WAL 에만 있는 최근 트랜잭션이 빠지거나 반쯤 쓰인 페이지를 담게 된다.
        if (File.Exists(target)) File.Delete(target);
        using var connection = Open(source, readOnly: true);
        using var command = connection.CreateCommand();
        command.CommandText = "VACUUM INTO $target;";
        command.Parameters.AddWithValue("$target", Path.GetFullPath(target));
        command.ExecuteNonQuery();
        Console.WriteLine(new FileInfo(target).Length);
        return 0;
    }
```
*`tools/DatabaseBackup/Program.cs:17-30`*

`VACUUM INTO`는 서비스를 멈추지 않고 일관된 사본을 만든다. 복구는 **서비스를 멈춘 뒤에만** 한다. 마이그레이션 저널(`SchemaMigration`)도 DB 안에 있으므로 **백업에 함께 들어간다.** 그래서 백업에서 복구한 DB는 "어디까지 마이그레이션됐는지"를 기억한 채 돌아온다. 이것은 마이그레이션 설계가 백업·복구와 맞물리는 지점이다. 복구한 DB가 현재 코드보다 옛 스키마이면 `Invoke-Migrations`로 마주 올리면 된다.

---
## 30.4 실패했을 때 일어나는 일

이 절의 출력은 **이 장을 쓰며 실제로 실행한 결과**다. 실행 환경은 SQLite(개발 기본), MySQL 8.0.42(Windows, 별도 포트·별도 데이터 디렉터리), PostgreSQL 18.6(무설치판, 별도 포트·별도 데이터 디렉터리)이며 모두 이 장 전용 임시 인스턴스를 띄웠다가 끝나고 내렸다. 코드를 읽고 도출한 것은 "도출"이라고 따로 표시한다.

### 30.4.1 마이그레이션이 중간에 실패한다: 엔진마다 남는 것이 다르다

> **고친 뒤(O7).** 이 절의 표와 서술은 **고치기 전** 러너로 얻은 것이다. 저장소는 MySQL에서 이 상태를 이어 갈 수 있게 고쳤다. 절 끝의 "고친 뒤"를 본다.

`game` 사다리의 `0004_combat_game.sql` 끝에 존재하지 않는 표를 읽는 문장(`SELECT * FROM NoSuchTableXyz;`)을 일부러 붙인 복사본으로, 새 DB에 `--up`을 돌렸다. 앞의 세 문장은 정상이고 마지막 문장만 실패한다. 원본 `database/`는 건드리지 않았다.

| 엔진 | 오류 메시지(요약) | 저널(`SchemaMigration`) | `0004`의 앞부분 흔적 | 스크립트를 고친 뒤 다시 `--up` |
| --- | --- | --- | --- | --- |
| SQLite | `마이그레이션 실패: up 0004_combat_game — SQLite Error 1: 'no such table: NoSuchTableXyz'.` | 0001~0003 | 없음(`--status`에서 0004는 `[ ]`) | 0004~0008 적용 뒤 0009(축소)에서 멈춤 |
| PostgreSQL | `… 42P01: relation "nosuchtablexyz" does not exist` | 0001~0003 | **없음.** `CharacterItem`의 열은 `CharacterItemId·CharacterId·Code·Status·EnhanceLevel`뿐이고 `Quantity`가 없다 | 0004~0008 적용 뒤 0009(축소)에서 멈춤 |
| **MySQL** | `… Table 'ch30mig.nosuchtablexyz' doesn't exist` | 0001~0003 | **남았다.** `CharacterItem.Quantity` 열과 `characterskill` 표가 이미 생겼다 | **`Duplicate column name 'Quantity'`로 또 실패** |

PostgreSQL과 SQLite는 DDL이 트랜잭션 안이라 롤백이 `0004`를 통째로 취소했다. MySQL은 `ALTER TABLE`과 `CREATE TABLE`이 **암묵적으로 커밋**되므로 앞의 문장들이 이미 DB에 반영됐고 저널 `INSERT`만 롤백됐다. 그 결과 "저널에는 없는데 모양은 반쯤 바뀐" DB가 된다. 스크립트를 고쳐 다시 돌리면 첫 `ALTER TABLE`이 "열이 이미 있다"로 실패한다. **도구는 이 상태를 감지하지도 자동으로 고치지도 않는다.** 러너의 주석이 한 줄로 정직하게 적었다. "그때는 손으로 정리해야 한다." 손으로 정리한다는 것은 남은 열과 표를 직접 지우고 다시 돌린다는 뜻이다. `--down`으로는 못 푼다. `DownAsync`는 **저널에 있는** 마이그레이션만 되돌리기 때문이다(`if (!applied.ContainsKey(migration.Id)) continue;`).

**고친 뒤.** `MigrationRunner`는 이제 MySQL(기본값. 생성자의 `recordSteps`로 다른 엔진에서도 켤 수 있다)에서 스크립트를 문장 단위로 쪼개(`SqlScriptSplitter`: 따옴표·백틱·주석 안의 `;`는 경계가 아니다) 한 문장씩 실행하고, 끝난 문장을 `SchemaMigrationStep(MigrationId, StepNo, StatementHash)`에 바로 기록한다. 실패하면 "마이그레이션 실패: up 0004_combat_game 문장 3/5 — ... 앞 2개 문장은 이미 적용되어 기록됐다. 원인을 고친 뒤 다시 실행하면 3번째 문장부터 이어서 진행한다."를 알려 주고, 고쳐서 다시 `--up`을 돌리면 끝난 문장은 건너뛰고 실패한 문장부터 이어 가므로 `Duplicate column name 'Quantity'`로 막히지 않는다. 마지막 문장까지 끝나면 `SchemaMigration`에 올리고 단계 기록을 지운다(둘은 DML이라 한 트랜잭션). 이미 끝난 문장의 내용이 바뀌었으면(문장 해시 비교) 거절한다. **검증:** MySQL 서버에는 접근하지 못해 실행하지 못했다. 대신 같은 코드 경로를 SQLite에서 `recordSteps: true`로 켜(`UnitTests/MigrationRunnerStepTests`) 두 가지를 확인했다. 둘째 문장이 틀린 스크립트를 돌려 실패시킨 뒤 고쳐서 다시 돌리면 첫 문장(`CREATE TABLE First`)을 다시 실행하지 않고 끝까지 올라가며(다시 실행했다면 "table First already exists"로 막힌다), 이미 반영된 첫 문장을 바꾸면 거절된다. 한계: 문장이 끝난 직후 프로세스가 죽어 단계 기록이 남지 않은 좁은 틈에서는 그 문장이 다시 실행된다. 저장 프로시저·트리거(`DELIMITER`)는 지원하지 않는다. PostgreSQL·SQLite는 DDL이 트랜잭션 안이라 이 기록이 필요 없어 기존 방식 그대로다.

이 결과에서 두 가지 설계 지침이 나온다. **MySQL용 마이그레이션 한 파일에는 가능하면 한 문장(한 DDL)만 둔다.** 한 문장이 실패하면 아무것도 안 바뀌기 때문이다. 둘째, 프로덕션에서 MySQL 마이그레이션은 **먼저 복제본이나 스테이징에서 돌려 본다.** 이 저장소의 마이그레이션은 한 파일에 여러 문장이 든 경우가 많다(예: `0004`는 `ALTER`가 네 개와 `CREATE TABLE` 하나). 이것은 30.5절에 약점으로 적는다.

### 30.4.2 체크섬이 맞지 않는다

최신까지 적용된 SQLite DB에서 이미 적용된 `0002_online_character_equipment.sql`을 복사본에서 두 가지로 바꿔 보았다.

**(1) 줄 끝만 CRLF로 바꿨다.** 체크섬은 줄 끝을 `\n`으로 통일해서 계산하므로 같다. 도구는 `0002`를 통과시키고 뒤의 판정으로 넘어갔다(그 DB는 `0008`~`0010`을 내려 둔 상태라 `0009` 축소 판정에서 멈췄다). 거짓 경보가 나지 않는 것을 확인했다.

**(2) 파일 끝에 주석 한 줄(`-- 슬쩍 고친 주석`)을 덧붙였다.** `--status`가 바로 알려 준다.

```text
[x] 0001_baseline  [expand]
[x] 0002_online_character_equipment  [expand]  (내용이 바뀌었다)
[x] 0003_item_enhance_and_new_slots  [contract]
```

그리고 `--up`은 아무것도 하지 않고 종료 코드 1로 멈춘다.

```text
이미 적용된 마이그레이션의 내용이 바뀌었다: game/0002_online_character_equipment. 스크립트를 되돌리고 새 마이그레이션을 추가해야 한다.
```

주석 한 줄도 막는다. 내용이 "의미 없는 변경"인지 도구는 판단할 수 없으므로 **바이트(줄 끝 제외)가 다르면 전부 막는 것이 안전한 기본값**이다. 원래 파일로 되돌리자 정상으로 돌아왔다. 이 시험은 저장소에 없다(30.5.4). 위 실행은 그 자리를 손으로 채운 것이다.

### 30.4.3 돌고 있는 DB에 축소를 얹으려 한다

`0001`·`0002`까지만 올린 DB(= 돌고 있는 DB)에 `--up`을 허락 없이 돌렸다.

```text
축소 마이그레이션은 돌고 있는 DB 에 그냥 적용하지 않는다: game/0003_item_enhance_and_new_slots. 옛 모양을 쓰는 프로세스가 모두 내려간 뒤 --allow-contract 로 적용한다(docs/operations-runbook.md 7절).
```

종료 코드는 1이고 DB는 그대로다. `--status`는 `0003`이 `[contract]`라고 알려 준다. `--allow-contract`를 붙이면 `0003`부터 `0010`까지 한 번에 적용된다. 한 가지를 짚는다. **이 도구의 `--up`에는 "여기까지만" 옵션이 없다.** `MigrationRunner.UpAsync`에는 `targetOrder` 매개변수가 있지만 CLI가 노출하지 않는다(`Program.cs`는 `allowContract`만 넘긴다). 그래서 "0002까지만 적용된 DB"는 `--up`만으로는 못 만들고, 이 장의 첫 실험은 러너를 직접 호출하는 코드로 만들었다. CLI만으로도 같은 상태에 닿을 수 있다. 끝까지 올린 DB에서 `--down --to 2`로 내리면 저널에 `0001`·`0002`만 남아 "돌고 있는 DB"가 되고, 이어서 `--up`을 돌리면 똑같은 거절이 나온다(같은 방식으로 확인했다, 30.7절 실습 5). 또 하나, 이 가드는 **첫 축소에서 멈춘다.** 축소 뒤에 있는 확장(`0004` 등)도 같이 막힌다. `--allow-contract`를 붙이는 순간 남은 것이 전부 올라간다.

### 30.4.4 DB가 느리거나 끊기면 DBWorker는 무엇을 하는가

이 절은 **코드에서 도출**한 동작과, 풀 고갈만 **실행 확인**한 결과를 섞는다. 먼저 시간 값들을 모은다.

| 구간 | 값 | 근거 |
| --- | --- | --- |
| Field→DBWorker, CharacterInfo→DBWorker HTTP 시한 | 3초 | `FieldServer/Program.cs:91`, `CharacterInfoServer/Program.cs:45` |
| DB 연결 열기 시한 | 처음에는 15초(Npgsql·MySqlConnector 기본)였다. **고쳤다(O7)**: `ConnectTimeoutSeconds` 기본 3초 | `RelationalDatabaseOptions.cs:39`, `AppendLimits` 96~104행 |
| SQL 문장 실행 시한 | 처음에는 30초(드라이버 기본)였다. **고쳤다(O7)**: `CommandTimeoutSeconds` 기본 10초(마이그레이터는 600초) | `RelationalDatabaseOptions.cs:46`, `DatabaseMigrator/Program.cs` |
| SQLite 잠금 대기 | 5초(`Normalize`가 정함) | `RelationalDatabaseOptions.cs` 121~124행 |
| 제한기 | SQLite 8, 그 외 64 | `Program.cs:47` |
| 풀 | 처음에는 설정 안 하면 100이었다. **고쳤다(O7)**: `MaxPoolSize` 기본 64(제한기 64와 같은 값) | `RelationalDatabaseOptions.cs:32` |
| 재시도 | 3번, 20ms·40ms + 지터 | `CharacterRepository.cs:543-563` |

이 값들이 서로 어긋나 있다는 것이 핵심이다. **호출자는 3초 뒤 포기하는데 DB 쪽 시한은 15초와 30초다**(고치기 전. 지금은 연결 3초·문장 10초·풀 64로 정해져 있고, 아래 시나리오의 15초·30초·100 서술은 고치기 전 기준이다). 시나리오별로 따라가 본다.

**① DB 쿼리가 느려졌다(연결은 된다).** 요청이 제한기 슬롯을 오래 쥔다. 동시 요청이 64개(SQLite는 8개)를 넘으면 **새 요청은 기다리지 않고 즉시 503**이다. 거절된 호출자(Field)는 `Overloaded`를 받고 자기 쪽 레인 큐와 재시도 정책으로 처리한다(26장, 27장 27.5.2절 "DB가 느릴 때"). 3초가 지나면 Field의 HTTP 클라이언트가 먼저 포기하고 연결을 끊는다. 그러면 ASP.NET Core가 요청의 `CancellationToken`을 취소하고 Repository의 `catch (OperationCanceledException) { throw; }`가 그대로 던져 올린다. `using var writeLease`와 `await using var transaction`이 정리되어 게이트·연결·트랜잭션이 반납·롤백된다(도출). 쿼리는 `token`을 `ExecuteNonQueryAsync(token)`에 넘기므로 드라이버가 취소를 시도한다. 다만 **취소가 이미 DB 안에서 도는 문장을 즉시 멈추는지는 엔진과 드라이버의 몫**이고 이 장에서는 확인하지 못했다.

**② DB가 끊겼다(연결 거부).** `OpenAsync`가 즉시 예외를 던진다. 분류는 `Other`이고 `FailFromDatabase`가 `DatabaseFailure`(응답 코드 7)로 바꾼다. `RetryDatabaseFailureAsync`가 20~40ms 간격으로 **세 번** 시도하고 모두 같은 결과면 그 응답을 돌려준다. 호출자는 코드 7을 받는다. 만약 연결 거부가 아니라 **패킷이 사라지는** 장애(방화벽, 네트워크 단절)이면 연결 시도가 최대 15초를 기다리는데 호출자는 3초 만에 포기하므로 DBWorker는 그 요청이 끝나기 전에 취소된다. 한편 `/health/ready`는 `Game`과 `Master` 연결을 직접 열어 보고 실패하면 readiness를 내린다(`Program.cs` 33~41행). 이 신호를 Field·NPC가 "다른 DBWorker를 찾는" 근거로 쓰도록 주석이 적혔지만, **월드당 DBWorker가 한 대**인 이 저장소의 배포에서는 찾을 다른 DBWorker가 없다.

**③ 연결 풀이 고갈됐다.** 이것은 직접 재현했다. `MaxPoolSize=2`로 팩토리를 만들고 세 번째 연결을 요청했다(시한은 2초로 낮췄다).

```text
PostgreSQL  open #1: ok 213ms
            open #2: ok 83ms
            open #3: NpgsqlException after 2010ms -> Other
                     [The connection pool has been exhausted, either raise 'Max Pool Size' (currently 2) or 'Timeout' (currently 2 seconds) in your connection string.]
MySQL       open #1: ok 115ms
            open #2: ok 2ms
            open #3: MySqlException after 2007ms -> Other
                     [Connect Timeout expired. All pooled connections are in use.]
```

연결 문자열에는 `Maximum Pool Size=2`가 실제로 덧붙었다(출력의 `conn string`). 세 번째 요청은 **시한만큼 기다리다 예외로** 떨어졌고 분류는 `Other`다. 두 엔진 모두 같다. 이 `Other`는 바로 `DatabaseFailure`가 되고 3번 재시도되므로 풀이 고갈된 순간 **재시도가 풀 압력을 더 키운다.** 위 `FailFromDatabase`는 `Kind`를 로그와 지표(`dbworker.database.errors{kind}`)에 남기지만 `Other` 하나로 뭉쳐서 "풀 고갈", "연결 거부", "쿼리 오류"가 구분되지 않는다. 풀 고갈 알람을 만들 방법이 지표에는 없다.

세 시나리오에서 정리되는 공통점이 있다. DBWorker가 DB 장애를 **감추지 않고 호출자에게 실패 코드로 돌려준다**는 점은 좋다. 다만 (1) 모든 실패가 같은 재시도 정책을 타고, (2) 제한기·풀·시한 숫자가 서로를 모르며, (3) 시한이 설정되지 않았다는 약점이 있다. 상용이라면 연결·문장 시한을 호출자 시한(3초)보다 짧게 두고, 오류 분류에 시간 초과·풀 고갈을 추가하고, 재시도는 일시적 오류(`Deadlock`·`SerializationFailure`·`Busy`)에만 걸어야 한다.

### 30.4.5 SQLite의 파일 잠금: 게이트가 있을 때와 없을 때

두 연결로 같은 SQLite 파일에 쓰기 트랜잭션을 연달아 시작했다(기다리는 시한은 1초로 낮췄다). 먼저 앞 연결이 쓰기 트랜잭션을 쥐고 있는 동안 뒤 연결이 방언의 `BeginWriteTransactionAsync`를 부른다.

```text
second writer: SqliteException -> Busy after 1123ms [SQLite Error 5: 'database is locked'.]
```

`Classify`가 이 예외를 `Busy`로 분류했다. 그런데 **같은 코드 경로에 `DatabaseWriteGate`를 두면** 뒤 요청은 오류가 아니라 줄을 선다.

```text
gate: first releasing after 300ms
gate: second entered after 305ms
```

앞 쓰기가 300ms 뒤에 끝나자 뒤 쓰기가 바로 이어졌다. 게이트가 "SQLite에서는 쓰기가 한 번에 하나뿐"이라는 사실을 오류로 겪지 않고 **큐로 바꾼다.** 코드 쪽 시한이 5초(`Default Timeout`)이므로 게이트가 없어도 짧은 겹침은 드라이버가 기다려 준다. 하지만 게이트가 없는 쓰기(영수증 정리, 게임 로그)가 게이트 안 쓰기와 겹치면 오래 걸리는 쪽에서 `Busy`가 난다. DB 계약 검사에도 이 `Busy` 분류가 포함된다(`VerifyDatabaseFailureClassificationAsync`의 SQLite 분기).

### 30.4.6 읽기 복제본을 잘못 걸었다

`Master`에는 읽기 복제본 주소를, `Game`에는 **허용 목록에 없는데** 복제본 주소를 설정했다. 옵션 객체로 두 이름의 읽기 연결 문자열을 요청했다.

```text
Master read: Data Source=...\repo\mr.db;Mode=ReadWrite
Game read: InvalidOperationException 복제 지연을 견디지 못하는 논리 DB에 읽기 복제본이 설정됐다: Game. 복제본으로 읽어도 되는 것은 Master 뿐이다.
startup validation passed with Game replica configured; Provider=Sqlite
```

(콘솔 출력이 CP949로 나가서 메시지가 깨져 보인 것을 원문으로 복원해 적었다.) 마지막 줄이 **기동 시 검증을 통과했다**는 것을 보여 준다. 즉 `Game`에 복제본을 걸어도 서버는 뜨고, **그 DB를 복제본으로 읽으려는 첫 순간에** 예외가 난다. 그러나 `Game`은 지금 코드에서 `OpenReadAsync`로 읽는 곳이 없다(읽기 경로는 전부 `Master`다). 그래서 이 잘못된 설정은 **코드가 `OpenReadAsync("Game")`을 쓰는 순간에야** 드러난다. [운영 런북](../../docs/operations-runbook.md) 8절의 "기동이 실패한다"는 코드와 다르고, [scale-out](ch31-scale-out.md)의 "읽으려는 순간 예외로 막힌다"가 맞다. 단위 테스트(`RelationalDatabaseOptionsTests`)도 `GetReadConnectionString`이 던지는지만 확인하고 시작 시 검증은 시험하지 않는다.

---

## 30.5 이 저장소가 단순화한 것과 못 한 것

이 장의 코드는 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 부족한 곳은 부족하다고 적는다. 전체 목록은 [production-gap](../../docs/production-gap.md)에 있고 아래는 이 장과 관련된 것만이다.

### 30.5.1 단순화했거나 하지 못한 것

| 항목 | 현재 상태 | 상용이라면 |
| --- | --- | --- |
| DB 연결 보안 | TLS 강제·검증 없음, 비밀 관리자 없음, `deployment.json`이 연결 문자열을 주입하지 않음(30.3.1) | TLS 인증서 검증을 기동 조건으로, 비밀은 관리자에서 |
| 시한·풀 | (고침, O7) 처음에는 연결 15초, 문장 30초, 풀 100이 드라이버 기본값 그대로였다. 이제 `RelationalDatabaseOptions`의 `ConnectTimeoutSeconds`(3)·`CommandTimeoutSeconds`(10)·`MaxPoolSize`(64)가 연결 문자열에 덧붙는다(설정이 문자열의 같은 열쇠를 이긴다). 연결 시한은 호출자 3초에 맞췄고 풀 기본 64는 제한기 64와 맞췄다. 남은 것: 제한기 8/64는 여전히 코드에 박혀 있고, 숫자들을 서로 맞추는 검증은 없다(풀을 32로 낮추면 제한기를 통과한 요청이 풀에서 기다린다) | 숫자들을 서로 맞추는 검증 |
| 오류 분류 | 여섯 종류 중 `DuplicateKey`만 분기에 쓴다. 풀 고갈·연결 실패는 `Other`. 모든 실패가 같은 재시도 | 일시적 오류만 재시도, 시간 초과·풀 고갈을 따로 분류 |
| 월드 DB 한 대 | 월드당 DBWorker 한 대와 Game DB 한 대. 복제·자동 장애 전환 없음. 읽기 복제는 Master만 | 주/복제 구성, 장애 전환 절차와 훈련 |
| 마이그레이션 동시 실행 | 실행기끼리 잠금이 없다. 두 프로세스가 동시에 `--up`을 돌리면 어떻게 되는지 **시험하지 않았다**(도출: 둘 다 같은 목록을 읽고 먼저 끝난 쪽이 이기며 뒤의 쪽은 스크립트 오류나 저널 기본키 중복으로 실패할 것으로 보인다) | 어드바이저리 락 또는 배포 파이프라인의 직렬화 |
| 마이그레이션 중간 실패(MySQL) | (고침, O7) 처음에는 감지·복구 없이 손으로 정리해야 했다. 지금은 문장 단위 진행 기록(`SchemaMigrationStep`)으로 고쳐서 다시 돌리면 이어서 진행한다(30.4.1). 한 파일에 여러 DDL이 든 경우가 많은 것은 그대로다. MySQL 실행은 검증하지 못했다 | 한 파일 한 DDL, 스테이징 선행 |
| 큰 표의 DDL | `ALTER TABLE`이 표를 잠글 수 있는데 온라인 스키마 변경 도구가 없다 | `gh-ost`·`pt-online-schema-change`·PostgreSQL의 `CONCURRENTLY` |
| 월드 목록 | `Invoke-Migrations.ps1`의 `game` 목록이 월드 1·2로 박혀 있다 | 월드 표(Master의 `World`)에서 읽기 |
| 세 엔진 마이그레이션 | 사람이 세 벌을 맞춘다. 제약까지 같지는 않다(`Quantity`의 `CHECK`는 PostgreSQL만) | 한 원본에서 세 벌을 생성하거나 세 벌을 비교하는 검사 |
| 캐릭터 단위 샤딩 | 없다. 월드가 샤드 키([범위 문서](../../docs/production-gap.md#sharding-scope)만 있고 코드는 건드리지 않음) | 사가·라우팅 설계 후 단계적 도입 |

### 30.5.2 코드에서 찾은 약점

**W1 (고침. 고치기 전 우선순위 높음, 실행 확인): PostgreSQL에서 퀘스트 완료가 전부 실패했다.** 이 장을 쓸 때 DB 계약 검사(`DatabaseContractVerification`)를 세 엔진에서 돌렸다. 아래 서술은 고치기 전 상태이고, 고친 경위는 이 항목 끝에 있다. SQLite와 MySQL은 통과했고 **PostgreSQL은 실패**했다. 실패 지점은 `ContentExpansionContracts.cs:107`의 `"Full bag lost protected boss reward."`였다. 퀘스트 완료가 `InventoryFull`(코드 6)을 기대했는데 `Unavailable`(코드 7)이 왔다(실제 출력 `DEBUG fullBag result=7`). 같은 `QuestRepository`에 콘솔 로거를 붙여 원인을 찾았다.

```text
[QuestRepository.CompleteAsync] DB 예외 Kind: Other CommandId: …
Npgsql.PostgresException (0x80004005): 42P01: relation "levelexp" does not exist
   at DBWorkerServer.QuestRepository.LevelCurveAsync … QuestRepository.cs:line 270
```

원인은 30.3.4절에서 설명한 구조 그대로다. `LevelCurveAsync`가 `SELECT Level,NeedExp FROM LevelExp`을 보내는데 `QuestRepository`의 `SqlIdentifiers` 목록에 **`LevelExp`와 `NeedExp`가 없었다.** 그래서 따옴표가 입혀지지 않고, PostgreSQL이 이름을 소문자(`levelexp`)로 접어 존재하지 않는 표로 읽는다. 같은 표를 읽는 `CombatRepository`의 목록에는 두 이름이 있어서(`CombatRepository.cs:29`) 전투 보상 쪽은 PostgreSQL에서도 돈다. **SQLite와 MySQL은 따옴표가 없어도 같은 SQL이 돌아서 이 누락이 그쪽에서는 영원히 드러나지 않는다.** 퀘스트를 완료하는 요청(`/internal/quests/complete`)은 PostgreSQL에서는 **항상 실패했다**(보상이 없는 퀘스트라도 완료 트랜잭션 앞부분의 `LevelCurveAsync`가 먼저 돈다). 호출자는 `Unavailable`(7)을 받는다. `QuestRepository`도 자기만의 재시도 루프(`Unavailable`이면 3번)를 가지고 있어서(`CharacterRepository`의 것과 거의 같은 복사본이다, 30.3.5절) 3번 시도한 뒤에 실패를 본다.

이 결함이 이 장의 가장 좋은 교재다. 방언 층이 약속한 "Repository는 SQL을 이름 그대로 쓴다"가 **목록을 손으로 맞춘다**는 조건에 기대고, 그 조건이 깨졌을 때 두 엔진은 침묵하고 한 엔진만 소리를 낸다. 이 결함을 잡는 것은 **PostgreSQL 계약 검사를 실제로 돌리는 일뿐**이다. 그런데 이 저장소는 CI를 두지 않기로 했고([production-gap](../../docs/production-gap.md) 4절) PostgreSQL 검사는 무설치판을 직접 띄워 사람이 돌려야 한다. 그 결과 [운영 런북](../../docs/operations-runbook.md) 11절과 [사용 안내](../../docs/usage.md)는 세 엔진에서 공통 계약이 검증됐다고 서술하는데, **이 장을 쓸 때의 HEAD에서는 한 엔진에서 실패했다.** 방어는 두 겹으로 가능하다. 목록 대신 SQL 상수에서 식별자를 자동으로 뽑거나, 단위 테스트가 모든 Repository의 SQL 문자열을 스캔해 목록에 없는 식별자를 찾게 한다. 현재 단위 테스트(`SqlIdentifierQuoterTests`)는 `Quote` 자체의 동작만 본다. (이 결과는 원본 코드를 고치지 않고 이 장 전용 사본에서 확인한 것이다.)

**고친 경위.** 그 뒤 저장소의 `QuestRepository.SqlIdentifiers` 끝에 `"LevelExp", "NeedExp"`가 더해졌다(`DBWorkerServer/QuestRepository.cs:42`). SQLite·MySQL·PostgreSQL 세 엔진의 DB 계약 검사가 모두 통과하고, 운영 런북과 사용 안내의 "세 엔진에서 검증됨"이라는 서술도 다시 사실이 되었다. 고쳐지지 않고 남은 것은 구조다. 목록은 여전히 Repository마다 손으로 맞추고, 그 완전성을 시험하는 단위 테스트도 없다(30.5.4). 다음 누락은 PostgreSQL 검사를 돌려야만 드러난다.

**W2: 쓰기 게이트를 쓰지 않는 쓰기가 있다.** 영수증 정리와 게임 로그 적재는 `DatabaseWriteGate`를 건너뛴다. SQLite에서 게이트 안의 쓰기와 같은 파일 잠금을 다툰다(30.4.5). 개발 DB의 문제이고 영향은 정리·로그가 늦거나 버려지는 것이다. 게임 로그는 실패하면 그 배치를 `_dropped`로 센다.

**W3: `Character.Gold`에 `CHECK (Gold >= 0)`이 없다.** 음수 골드가 DB에 그대로 들어갔다(30.7절 실습 1). 애플리케이션 조건이 막고 있을 뿐 DB가 마지막 방어선이 아니다.

**W4: 세 엔진 마이그레이션의 제약이 다르다.** `CharacterItem.Quantity`의 `CHECK (Quantity >= 1)`은 PostgreSQL `0004`에만 있다. 같은 번호가 같은 의미를 갖는다는 원칙이 제약에서는 지켜지지 않았다.

**W5: 마이그레이션이 한 파일에 여러 DDL을 담는다.** MySQL에서 중간 실패하면 수작업 정리가 필요했다(30.4.1). 문장 단위 진행 기록으로 이어서 진행할 수 있게 고쳤다(O7). 한 파일에 여러 DDL이 든 구조 자체는 그대로다.

**W6: 체크섬 위반·동시 실행·MySQL 중간 실패·제한기·영수증 정리에 자동 시험이 없다.** 이 다섯은 `tests/`에서 소스로 찾아지지 않았다(30.5.4).

### 30.5.3 문서와 코드가 다른 곳

| 문서 | 문서의 서술 | 코드 |
| --- | --- | --- |
| [운영 런북](../../docs/operations-runbook.md) 8절 | 허용 목록 밖 DB에 복제본을 설정하면 **기동이 실패한다** | 시작 검증은 복제본 목록을 보지 않고 **읽으려는 순간** 예외(실행 확인, 30.4.6). scale-out·production-gap 서술이 맞다 |
| [DB 스키마](../../LoginServer/docs/db-schema.md) | LoginServer는 AccountDB와 MasterDB만 연다 | Log DB도 연다(`OpsAuditRepository`·`AnomalyReviewRepository`·`GameEventLookupRepository`) |
| 같은 문서 | MasterDB는 "서버 시작 시 1회 적재" | LoginServer는 시작 때 적재(`MasterDataProvider`)하지만 **DBWorker는 요청마다** Master를 읽는다(예: `QuestRepository.LevelCurveAsync`) |
| [DBWorker README](../../DBWorkerServer/README.md) | "NPC 월드 임대", `RelationalDatabase`에 "Master·현재 월드 Game 연결" | NPC 임대는 맵 단위(`NpcMapLease`)로 바뀌었고 DBWorker는 Log 연결도 쓴다 |
| 런북 11절·사용 안내 | 세 엔진의 공통 계약이 검증됨 | 이 장을 쓸 때는 PostgreSQL 계약 검사가 실패했다(W1). 지금은 `SqlIdentifiers`가 고쳐져 세 엔진 모두 통과한다 |

### 30.5.4 코드와 테스트의 거리

이 장 내용에 대한 자동 검사는 이렇게 놓여 있다.

| 무엇을 | 어디서 | 상태 |
| --- | --- | --- |
| 복제본 목록 강제, 풀 상한 문자열 | `UnitTests/RelationalDatabaseOptionsTests` | 있음. 시작 시 검증은 시험하지 않음 |
| 식별자 따옴표 치환의 동작 | `UnitTests/SqlIdentifierQuoterTests` | 있음. **목록의 완전성**은 시험하지 않음(W1은 고쳤지만 같은 누락을 막는 시험은 없다) |
| up → down → 재up, 축소 가드, 오류 분류, SQLite `Busy` | `ImplementationChecks/DatabaseContractVerification` | 있음(세 엔진). 사람이 엔진을 띄워 돌려야 함 |
| 체크섬 위반 | — | **없음** |
| 마이그레이션 동시 실행 | — | **없음** |
| MySQL 중간 실패 | — | **없음** |
| `DbRequestLimiter`·`OperationReceiptCleanup`·`DatabaseWriteGate` | — | **없음**(`tests/`에서 이 이름이 소스로 나오지 않음) |

---

## 30.6 상용과의 거리

이 장의 주제에서 상용 서비스가 추가로 갖추는 것은 크게 셋이다.

**커넥션 풀 프록시.** 서버 수가 늘면 `서버 수 × 풀 크기`가 DB의 접속 상한을 넘는다. 이 저장소는 DBWorker 한 곳으로 모아서 이 문제를 서버 구조로 풀었다. 상용에서는 그 앞에 ProxySQL·PgBouncer 같은 **연결 풀링 프록시**를 두어 DB가 보는 연결 수를 더 줄이고, 장애 전환 때 연결을 새 주(primary)로 옮기는 일도 프록시가 맡는다. 단점은 프록시가 트랜잭션 모드이면 세션 상태(`SET`, 임시 표)에 기대는 코드를 쓸 수 없다는 것이다. 이 저장소의 SQL은 연결 단위 상태에 의존하지 않아(트랜잭션 안에서 완결) 프록시를 얹기 쉬운 편이다(검토 의견, 시험하지 않았다).

**온라인 스키마 변경.** 이 저장소의 확장/축소 규칙은 **애플리케이션 호환성의 순서**를 지키지만 **DDL이 DB에 거는 잠금**은 다루지 않는다. 수천만 행 표에 `ALTER TABLE`을 걸면 엔진에 따라 표가 오래 잠긴다. 상용은 `gh-ost`나 `pt-online-schema-change`로 그림자 표를 만들어 복사하고 바꿔치기하거나, PostgreSQL에서 `CREATE INDEX CONCURRENTLY`를 쓴다. 이 저장소의 표는 개발 규모라 이 문제를 겪지 않았고, 그래서 이 도구들을 쓰지 않았다(YAGNI). 규모가 커지면 마이그레이션 도구가 "큰 표에는 다른 경로"를 알아야 한다.

**읽기/쓰기 분리와 복제 운영.** 이 저장소는 Master 읽기만 복제본으로 보내고 그 범위를 코드로 제한했다. 상용은 그 범위를 넓히려는 압력을 받는다(랭킹, 우편함 조회 등). 넓힐 때의 규칙은 같다. **"쓰고 바로 읽는 경로"는 복제본에 보내지 않고**, 복제본에 보내는 질의마다 "몇 초 늦어도 답이 같은가"를 답한다. 복제 지연을 지표로 재고, 지연이 한계를 넘으면 읽기를 원본으로 되돌리는 자동 장치가 필요하다. 또 **복제본은 백업이 아니다.** 잘못된 `DELETE`는 복제본에도 그대로 복제된다. 시점 복구(PITR)가 별도로 필요하고 이 저장소는 PostgreSQL에서 그 훈련을 했다([운영 런북](../../docs/operations-runbook.md) 4.3절, 33장).

그 밖에 이 장 범위 밖이지만 짚어 둔다. 월드 DB가 한 대를 넘으면 샤딩이 필요하고(범위 문서만 있음), 비밀·TLS는 상용에서 가장 먼저 채울 구멍이다(30.3.1).

---
## 30.7 직접 해 보기

> **이 절의 표시.** 각 실습 제목 옆에 **(실행 확인)**이 붙은 것은 이 장을 쓰며 실제로 실행하고 출력을 확인한 것이다. **(기대값)**은 코드에서 도출했지만 실행하지 않은 것이다. 모든 실습은 **임시 디렉터리의 복사본**에서 한다. 저장소의 `database/`와 `data/`는 건드리지 않는다. MySQL·PostgreSQL을 띄우는 실습은 **다른 프로세스와 겹치지 않는 포트**를 고르고, 끝나면 자기가 띄운 프로세스만 종료한다. 설치형 MySQL은 이 PC에 이미 있는 것을 썼고(`C:\Program Files\MySQL\MySQL Server 8.0`), PostgreSQL은 무설치판(`C:\WorkingDev\postgresql-18.6`)을 썼다. 비밀번호는 없다(로컬 전용).

### 실습 0. 준비

```powershell
cd C:\github_edu\HandsOn_CSharp_MMORPG
dotnet build MMORPG.slnx -c Debug
$lab = Join-Path $env:TEMP "ch30-lab"
New-Item -ItemType Directory -Force $lab | Out-Null
# 마이그레이션 도구는 현재 위치에서 위로 올라가며 database\migrations 를 찾는다. 복사본을 만들어 그 안에서 돌린다.
New-Item -ItemType Directory -Force "$lab\repo" | Out-Null
Copy-Item database "$lab\repo\database" -Recurse
Copy-Item tools\DatabaseMigrator\bin\Debug\net10.0 "$lab\migbin" -Recurse
New-Item -ItemType Directory -Force "$lab\data" | Out-Null
```

### 실습 1. SQLite로 처음부터 마이그레이션을 적용하고 표를 들여다보기 (실행 확인)

개발용 초기화 도구가 스키마를 올리고 기획 자료를 채운다. 데이터 디렉터리를 임시 위치로 준다.

```powershell
dotnet tools\DatabaseSetup\bin\Debug\net10.0\DatabaseSetup.dll --provider Sqlite --initialize-development --data-directory "$lab\setup"
```

실행 결과(약 1초)는 다음과 같았다.

```text
Account: 마이그레이션 적용 — 0001_baseline, 0002_password_hash, 0003_account_sanction
Master: 마이그레이션 적용 — 0001_baseline, 0002_item_rarity, 0003_skill, 0004_world_gateway_port, 0005_combat_master, 0006_quest
GameWorld1: 마이그레이션 적용 — 0001_baseline, … , 0010_operation_receipt_retention
GameWorld2: 마이그레이션 적용 — 0001_baseline, … , 0010_operation_receipt_retention
Log: 마이그레이션 적용 — 0001_baseline, 0002_anomaly_report
Master 반영: 419행
World 1 반영: 16행
World 2 반영: 16행
SQLite development databases initialized: …\ch30-lab\setup
```

먼저 이 장의 근거 두 가지를 저장소 전체에서 찾아 확인한다. 30.2.2절의 "`SharedPersistence`를 참조하는 프로젝트"와 30.3.4절의 "upsert 문법이 코드에 없다"다.

```powershell
Get-ChildItem -Recurse -Filter *.csproj | Select-String -Pattern SharedPersistence -List | ForEach-Object { $_.Path }
Get-ChildItem -Recurse -Include *.cs | Select-String -Pattern 'ON CONFLICT|ON DUPLICATE' | Where-Object { $_.Path -notmatch '\\(obj|bin)\\' }
```

첫 명령은 `DBWorkerServer`·`LoginServer`·`tools\DatabaseMigrator`·`tools\DatabaseSetup`·`tools\DataPipeline`과 테스트 프로젝트 셋(`tests\Benchmarks`·`tests\ImplementationChecks`·`tests\UnitTests`), 모두 여덟 개를 찾았다(같은 검색을 `grep -rl`로 했다. 서버로는 둘뿐이다). 둘째 명령은 아무것도 찾지 못했다(역시 `grep`으로 확인했다).

DB 다섯 벌이 생겼다(`account.db`·`master.db`·`game-world-1.db`·`game-world-2.db`·`log.db`). 마스터 표의 행 수와 백업 도구를 같이 써 본다.

```powershell
dotnet tools\DatabaseBackup\bin\Debug\net10.0\DatabaseBackup.dll --count --source "$lab\setup\master.db" --table Item
dotnet tools\DatabaseBackup\bin\Debug\net10.0\DatabaseBackup.dll --count --source "$lab\setup\game-world-1.db" --table NpcSpawn
dotnet tools\DatabaseBackup\bin\Debug\net10.0\DatabaseBackup.dll --backup --source "$lab\setup\game-world-1.db" --target "$lab\setup\bk.db"
```

출력은 `194`, `16`, 그리고 백업 파일 크기(바이트, 이 실행에서는 `143360`)였다. 백업 파일에도 저널이 들어 있는지 파이썬 표준 모듈로 확인한다(30.3.12절의 "백업에 저널이 함께 들어간다").

```powershell
python -c "import sqlite3; c=sqlite3.connect(r'$lab\setup\bk.db'); print(c.execute('select count(*) from SchemaMigration').fetchone())"
```

`(10,)`이 나왔다. 이어서 표를 열어 세 가지를 확인했다. 먼저 어떤 표가 있고 행이 몇 개인가.

```text
account.db:      Account 0, AccountSanction 0, SchemaMigration 3
master.db:       CharacterBasicLook 11, CharacterInfo 1, ClassStat 30, Item 194, ItemType 7, Level 1, LevelExp 10,
                 NpcDrop 139, NpcType 7, Quest 7, SchemaMigration 6, Skill 10, World 2
game-world-1.db: Character 0, CharacterEquipment 0, CharacterItem 0, CharacterLook 0, CharacterQuest 0, CharacterRuntime 0,
                 CharacterSkill 0, Friend 0, Guild 0, GuildMember 0, Mail 0, NpcMapLease 0, NpcSpawn 16, NpcState 16,
                 OperationReceipt 0, SchemaMigration 10
log.db:          AnomalyReport 0, GameEvent 0, OpsAuditLog 0, SchemaMigration 2
```

30.2.1절 표의 "Master 12표, Game 15표, Log 3표, Account 2표"가 이 목록에서 나왔다(`SchemaMigration`은 저널이라 뺀다). 파일 모드가 WAL인 것(`PRAGMA journal_mode`가 `wal`)과 저널의 체크섬이 64자인 것도 같은 방법으로 확인했다. 둘째, **제약을 직접 시험했다.** 복사본(`copy.db`)에서 외래 키를 켜고 세 문장을 넣었다.

```text
INSERT ... Gold = -999               → 들어갔다 (Character.Gold에 CHECK 없음)
INSERT ... AccountId = 0             → CHECK constraint failed: AccountId > 0
INSERT INTO CharacterItem (CharacterId=999, ...) → FOREIGN KEY constraint failed
```

셋째, Master DB 전체의 외래 키는 **2개뿐**이다(`pragma foreign_key_list`를 모든 표에 돌려 합쳤다). 기획 자료 표들은 코드와 검증 도구가 관계를 지킨다([23장](../part5-content/ch23-data-pipeline.md)).

### 실습 2. 세 엔진의 방언 차이를 직접 보기 (실행 확인)

세 엔진을 띄운다. **포트는 이 PC에서 쓰이지 않는 것으로 고른다**(이 장에서는 PostgreSQL 6398, MySQL 6399). 먼저 PostgreSQL이다.

```powershell
$pg = "C:\WorkingDev\postgresql-18.6\pgsql\bin"
& "$pg\initdb.exe" --pgdata="$lab\pgdata" --username=postgres --auth=trust --encoding=UTF8 --locale=C
# pg_ctl start 를 쉘에서 직접 부르면 서버가 쉘의 핸들을 물려받아 명령이 끝나지 않을 수 있다(이 장을 쓰다 겪었다).
# 별도 프로세스로 띄우고 포트가 열릴 때까지 기다린다.
Start-Process -WindowStyle Hidden -FilePath "$pg\pg_ctl.exe" -ArgumentList "start","-D","`"$lab\pgdata`"","-o","`"-p 6398 -h 127.0.0.1`"","-l","`"$lab\pg.log`""
& "$pg\psql.exe" -h 127.0.0.1 -p 6398 -U postgres -d postgres -Atc "select version()"
```

MySQL은 이렇게 띄운다.

```powershell
$my = "C:\Program Files\MySQL\MySQL Server 8.0"
New-Item -ItemType Directory -Force "$lab\mysqldata" | Out-Null
& "$my\bin\mysqld.exe" --initialize-insecure --basedir="$my" --datadir="$lab\mysqldata"
Start-Process -WindowStyle Hidden -FilePath "$my\bin\mysqld.exe" -ArgumentList "--basedir=`"$my`" --datadir=`"$lab\mysqldata`" --port=6399 --bind-address=127.0.0.1 --mysqlx=0 --log-error=`"$lab\mysql.log`""
& "$my\bin\mysql.exe" --protocol=TCP -h127.0.0.1 -P6399 -uroot -e "select version(); create database ch30 character set utf8mb4 collate utf8mb4_bin"
```

이 장의 실행에서는 `PostgreSQL 18.6`과 `8.0.42`가 나왔다. 이제 세 엔진에 같은 일을 시키고 `Classify`가 무엇을 돌려주는지 본다. 이 장을 쓰며 만든 실험 프로그램은 저장소에 없다. 핵심은 다음과 같은 형태다(단순화한 예, 실제는 표 두 개를 만들고 문장 다섯 개를 시도한다).

```csharp
var factory = new RelationalConnectionFactory(Options.Create(options));
var dialect = new PostgreSqlDatabaseDialect();            // 엔진마다 해당 방언
await using var connection = await factory.OpenAsync("T");
try { await Exec(connection, $"INSERT INTO {dialect.QuoteIdentifier("LabParent")} VALUES (1,'b')"); }
catch (Exception e) { Console.WriteLine($"{e.GetType().Name} -> {dialect.Classify(e)} [{e.Message}]"); }
```

(`Exec`는 `CreateCommand`·`ExecuteNonQueryAsync`를 부르는 작은 보조 메서드다.) 실행 결과를 표로 묶는다.

| 시도 | SQLite | MySQL 8.0.42 | PostgreSQL 18.6 |
| --- | --- | --- | --- |
| 따옴표 | `"Character"` | `` `Character` `` | `"Character"` |
| 기본키 중복 | `SqliteException → DuplicateKey` ("UNIQUE constraint failed") | `MySqlException → DuplicateKey` (1062) | `PostgresException → DuplicateKey` (23505) |
| UNIQUE 중복 | `DuplicateKey` | `DuplicateKey` | `DuplicateKey` |
| 외래 키 위반 | `ForeignKeyViolation` | `ForeignKeyViolation` | `ForeignKeyViolation` (23503) |
| 따옴표 없는 `LabParent` 조회 | **통과** | **통과** | **`42P01: relation "labparent" does not exist` → `Other`** |
| 음수를 `BIGINT`에 | 들어감 | 들어감 | 들어감 |
| DB 시각 − 앱 시각 | −8ms | 10ms | 11ms |

세 가지가 보인다. **(1)** 오류의 모양은 완전히 다른데(드라이버 예외 타입, 번호, SQLSTATE) `DuplicateKey`·`ForeignKeyViolation`으로 모인다. 방언 층의 존재 이유다. **(2)** 따옴표 없는 이름은 PostgreSQL에서만 실패한다. 30.5.2절의 W1이 바로 이 줄이다. **(3)** 시각 차이 몇 ms는 같은 머신이라 시계가 같은 것이다. 서로 다른 머신 사이의 시계 차이가 lease 판정에 새어 들지 않게 하려는 것이 DB 시각의 목적이다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)). SQLite만 음수(DB 시각이 앱이 재기 시작한 시각보다 앞선 값)가 나왔는데 이유는 확인하지 못했다.

### 실습 3. 서버는 DB 파일을 만들지 않는다 (실행 확인)

존재하지 않는 SQLite 파일을 `DataDirectory` 아래 이름으로 가리키고 연결 팩토리로 연결했다. `ReadWriteCreate`가 `ReadWrite`로 내려갔으므로 만들어지지 않고 이렇게 실패했다.

```text
Microsoft.Data.Sqlite.SqliteException: SQLite Error 14: 'unable to open database file'.
```

파일을 만든 뒤(마이그레이션 도구가 하는 일) 같은 코드를 돌리면 열린다. DBWorker를 실제로 띄워 파일을 지운 채 `/health/ready`를 보는 시험은 하지 않았다(기대값: `database` 점검이 실패해 readiness가 내려간다).

### 실습 4. 체크섬 위반 재현 (실행 확인)

실습 0의 복사본에서 새 DB에 `game` 사다리를 끝까지 올린다.

```powershell
cd "$lab\repo"
$c = "Data Source=g.db;Mode=ReadWrite;Foreign Keys=True"
dotnet ..\migbin\DatabaseMigrator.dll --provider Sqlite --database game --connection $c --data-directory ..\data --up
dotnet ..\migbin\DatabaseMigrator.dll --provider Sqlite --database game --connection $c --data-directory ..\data --up
```

첫 줄은 열 개를 올리고(`game: 적용했다 — 0001_baseline, … , 0010_operation_receipt_retention`), 둘째 줄은 `game: 이미 최신이다.`다. 이제 **복사본의** `0002`를 고친다.

```powershell
$f = "database\migrations\sqlite\game\0002_online_character_equipment.sql"
Add-Content $f "-- 슬쩍 고친 주석"
dotnet ..\migbin\DatabaseMigrator.dll --provider Sqlite --database game --connection $c --data-directory ..\data --status
dotnet ..\migbin\DatabaseMigrator.dll --provider Sqlite --database game --connection $c --data-directory ..\data --up
```

`--status`는 `0002` 줄에 `(내용이 바뀌었다)`를 붙이고, `--up`은 30.4.2절의 메시지와 함께 종료 코드 1로 끝난다. 복구는 원본을 다시 복사하면 된다.

```powershell
Copy-Item C:\github_edu\HandsOn_CSharp_MMORPG\database\migrations\sqlite\game\0002_online_character_equipment.sql $f -Force
```

줄 끝만 바꾼 경우(30.4.2절 (1))를 확인하려면 `Add-Content` 대신 파일 전체를 CRLF로 다시 쓴다. 이때는 위반 메시지가 나오지 않는다. (이 장의 실행은 DB를 최신까지 올리지 않은 상태에서 했기 때문에 CRLF 파일이 체크섬을 통과한 뒤 다음 판정에서 멈췄다. 최신까지 올린 DB에서라면 `이미 최신이다.`가 나올 것이다. 이쪽은 기대값이다.)

### 실습 5. 축소 가드와 되돌리기 (실행 확인)

새 DB를 끝까지 올린 뒤 `--down --to 2`로 내리면 저널에 `0001`·`0002`만 남는다. 이 DB는 이제 "돌고 있는 DB"다.

```powershell
$c = "Data Source=g4.db;Mode=ReadWrite;Foreign Keys=True"
dotnet ..\migbin\DatabaseMigrator.dll --provider Sqlite --database game --connection $c --data-directory ..\data --up
dotnet ..\migbin\DatabaseMigrator.dll --provider Sqlite --database game --connection $c --data-directory ..\data --down --to 2
dotnet ..\migbin\DatabaseMigrator.dll --provider Sqlite --database game --connection $c --data-directory ..\data --up
```

두 번째 줄의 출력은 `game: 되돌렸다 — 0010_operation_receipt_retention, 0009_npc_map_lease, 0008_indexes, 0007_quest, 0006_mail, 0005_social, 0004_combat_game, 0003_item_enhance_and_new_slots`(역순)였고, 세 번째 줄은 30.4.3절의 거절 메시지와 종료 코드 1이었다. `--up --allow-contract`를 붙이면 남은 것이 전부 올라간다. 확인해 볼 것은 두 가지다. 첫째, `--status`가 `0003`·`0009`에 `[contract]`를 붙이는가(붙는다). 둘째, `-- phase: expand` 한 줄을 `0003`에 직접 넣으면 판정이 바뀌는가(기대값: 바뀐다. 실행하지 않았다. 바뀌어도 "왜 안전한지 적는다"는 규칙은 사람이 지켜야 한다).

### 실습 6. 마이그레이션이 중간에 실패하면 (실행 확인, 세 엔진)

복사본의 세 엔진 폴더에서 `0004_combat_game.sql` 끝에 실패하는 문장을 붙인다.

```powershell
cd "$lab\repo"
foreach ($p in "sqlite","mysql","postgresql") {
    Add-Content "database\migrations\$p\game\0004_combat_game.sql" "`nSELECT * FROM NoSuchTableXyz;"
}
```

SQLite는 새 파일에, PostgreSQL과 MySQL은 위에서 띄운 서버의 새 DB에 올린다. 연결 문자열은 다음과 같다(로컬 전용이라 TLS를 끈다).

```powershell
New-Item -ItemType File "$lab\data\f1.db" -Force | Out-Null
dotnet ..\migbin\DatabaseMigrator.dll --provider Sqlite --database game --connection "Data Source=f1.db;Mode=ReadWrite" --data-directory ..\data --up
& "$pg\psql.exe" -h127.0.0.1 -p6398 -Upostgres -c "create database ch30mig"
dotnet ..\migbin\DatabaseMigrator.dll --provider PostgreSql --database game --connection "Host=127.0.0.1;Port=6398;Username=postgres;Database=ch30mig;SSL Mode=Disable" --up
& "$my\bin\mysql.exe" --protocol=TCP -h127.0.0.1 -P6399 -uroot -e "create database ch30mig character set utf8mb4 collate utf8mb4_bin"
dotnet ..\migbin\DatabaseMigrator.dll --provider MySql --database game --connection "Server=127.0.0.1;Port=6399;User ID=root;Database=ch30mig;SslMode=None" --up
```

세 번 모두 `마이그레이션 실패: up 0004_combat_game — …`으로 끝난다. 흔적은 이렇게 본다.

```powershell
& "$pg\psql.exe" -h127.0.0.1 -p6398 -Upostgres -d ch30mig -Atc "select ""MigrationId"" from ""SchemaMigration"" order by 1; select column_name from information_schema.columns where table_name='CharacterItem' order by 1"
& "$my\bin\mysql.exe" --protocol=TCP -h127.0.0.1 -P6399 -uroot ch30mig -Ne "select MigrationId from SchemaMigration order by 1; select column_name from information_schema.columns where table_schema='ch30mig' and table_name='CharacterItem' order by 1; show tables"
```

PostgreSQL은 저널 3줄과 열 다섯(`Quantity` 없음), MySQL은 저널 3줄에 **열 여섯(`Quantity` 있음)**, 표 목록에 `characterskill`이 있었다. 30.4.1절의 표가 이 출력이다. 실패하는 줄을 지우고 다시 올리면 PostgreSQL·SQLite는 `0004`부터 이어 가고(`0009` 축소 앞에서 멈춘다), MySQL은 `Duplicate column name 'Quantity'`로 또 실패한다.

### 실습 7. 풀 고갈, SQLite 잠금, 복제본 설정 (실행 확인, 실험 코드는 저장소에 없음)

세 시험은 모두 몇 줄의 코드로 한다. 풀 고갈은 `MaxPoolSize = 2`와 연결 시한 2초를 준 팩토리에서 연결 세 개를 연달아 열고, 세 번째의 예외와 `Classify` 결과를 찍는다(단순화한 예).

```csharp
var options = new RelationalDatabaseOptions { Provider = "PostgreSql", MaxPoolSize = 2,
    Connections = { ["T"] = "Host=127.0.0.1;Port=6398;Username=postgres;Database=ch30mig;SSL Mode=Disable;Timeout=2" } };
var factory = new RelationalConnectionFactory(Options.Create(options));
var held = new List<DbConnection>();
for (var i = 1; i <= 3; i++)
{
    try { held.Add(await factory.OpenAsync("T")); }
    catch (Exception e) { Console.WriteLine($"open #{i}: {e.GetType().Name} -> {new PostgreSqlDatabaseDialect().Classify(e)}"); }
}
```

결과는 30.4.4절에 있다(세 번째가 2초 뒤 `Other`로 실패). SQLite 잠금(30.4.5절)은 `Default Timeout=1`로 연결 둘을 열고 하나에 `BeginWriteTransactionAsync`를 쥔 채 다른 하나로 시작을 시도하는 것이고, 게이트 쪽은 `DatabaseWriteGate.EnterAsync` 두 번이다. 복제본 설정(30.4.6절)은 `ReadReplicas["Game"]`을 넣고 `GetReadConnectionString("Game")`을 부르는 것과 `AddRelationalPersistence`로 서비스를 만들어 `IOptions<RelationalDatabaseOptions>.Value`를 읽는 것(검증이 돈다)이다. 드라이버 기본값 확인은 `new NpgsqlConnectionStringBuilder()`와 `new MySqlConnectionStringBuilder()`의 `Timeout`·`MaxPoolSize`·`SslMode`를 찍으면 된다(`Timeout=15s MaxPoolSize=100 CommandTimeout=30s SslMode=Prefer` / MySqlConnector `ConnectionTimeout=15s MaxPoolSize=100 DefaultCommandTimeout=30s SslMode=Preferred` / SQLite `DefaultTimeout=30s Pooling=True`).

### 실습 8. 읽기 복제본 훈련 (실행 확인)

저장소의 훈련 스크립트를 그대로 돌렸다. 기본 포트(55441·55442)가 다른 작업과 겹칠 수 있어 인자로 바꿨다.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\ops\Invoke-ReadReplicaDrill.ps1 `
  -PostgreSqlBin C:\WorkingDev\postgresql-18.6\pgsql\bin -PrimaryPort 6396 -StandbyPort 6397 -Samples 50
```

출력의 요약 부분은 다음과 같았다.

```text
복제 지연        : p50=0.54ms p95=2.34ms max=9.85ms (pg_stat_replication.replay_lag, 49 표본)
쓰고 바로 읽기   : 재생을 멈춘 동안 방금 쓴 행이 복제본에 '없음'으로 보였고, 재생을 풀자 따라잡았다
기획 자료 질의   : 원본 100 행 = 복제본 100 행
```

문서(p50 0.38ms / p95 0.55ms / max 10.42ms)와 값이 다른 것은 표본 수(문서 200, 여기 50)와 실행 때마다의 흔들림 때문이다. **복제 지연은 숫자 하나가 아니라 분포**이고, 중요한 것은 값이 작다는 사실이 아니라 **0이 아니라는 것, 그리고 멈추면 보이지 않는다는 것**이다. 스크립트는 끝나면 두 인스턴스를 내리고 데이터 디렉터리를 지운다(로그 파일 두 개는 `.local-data`에 남는다).

```mermaid
sequenceDiagram
  participant W as 쓰는 쪽(원본)
  participant R as 복제본
  participant C as 읽는 쪽
  W->>W: 행 INSERT, 커밋
  Note over R: 재생이 잠깐 멈춤
  C->>R: 방금 쓴 행 SELECT
  R-->>C: 없음 (옛 상태)
  Note over C: 방금 산 아이템이 없다
  R->>R: 재생 재개
  C->>R: 다시 SELECT
  R-->>C: 있음
```

### 실습 9. DB 계약 검사를 세 엔진에서 돌리기 (실행 확인, 고치기 전 PostgreSQL은 실패)

공식 검사 실행 파일 `ImplementationChecks`에 엔진을 지정한다. 외부 엔진은 논리 DB 다섯 개(`ACCOUNT`·`MASTER`·`GAME1`·`GAME2`·`LOG`)의 연결 문자열을 환경변수로 받는다. 이 장에서는 위에서 띄운 인스턴스에 빈 DB 다섯 개(`c30_account` …)를 만들어 연결했다.

```powershell
$p = "Host=127.0.0.1;Port=6398;Username=postgres;SSL Mode=Disable;Database="
$env:MMORPG_DB03_POSTGRESQL_ACCOUNT = $p + "c30_account"   # MASTER, GAME1, GAME2, LOG도 같은 방식
dotnet tests\ImplementationChecks\bin\Debug\net10.0\ImplementationChecks.dll --provider PostgreSql --database-only
```

(`MySql`은 `MMORPG_DB03_MYSQL_*`와 `--provider MySql`이다. 저장소의 정식 래퍼 `tools/local/Invoke-DatabaseProviderChecks.ps1`은 자기 MySQL·PostgreSQL을 **고정 포트**(33307·55432)로 띄우므로 이 장에서는 쓰지 않고 같은 검사 코드를 직접 불렀다.) 결과는 이랬다.

```text
SQLite:     DB03 all except Redis contract checks passed for Sqlite.      (약 9초)
MySQL:      DB03 all except Redis contract checks passed for MySql.       (약 13초)
PostgreSQL: Unhandled exception. System.InvalidOperationException: Full bag lost protected boss reward.
```

위 출력은 W1을 고치기 전의 실측이다. SQLite와 MySQL은 통과했고 **PostgreSQL은 실패**했다. 원인은 30.5.2절 W1이다(`QuestRepository`의 식별자 목록 누락). 검사는 같은 줄에서 매번 멈췄다. 저장소를 고친 뒤에는 PostgreSQL도 `DB03 all except Redis contract checks passed for PostgreSql.`로 통과한다(세 엔진 통과는 저장소 수정 시점의 검증 기록이고, 이 장에서 위 환경으로 다시 돌린 출력은 아니다). 실패 이전 단계(마이그레이션 up·down·재up과 축소 가드 포함)는 PostgreSQL에서도 통과했다. 이 한 줄 때문에 **이 검사의 가치**가 분명해진다. 방언 약속이 깨졌을 때 한 엔진에서만 터지는 결함은 그 엔진에서 돌려 봐야 잡힌다.

### 아직 실행하지 않은 것 (기대값)

- **마이그레이션 두 개를 동시에 돌리기.** 같은 DB에 `--up`을 두 프로세스가 동시에 돌리면 둘 다 "아직 아무것도 안 했다"를 읽고 같은 스크립트를 실행한다. 먼저 커밋한 쪽이 이기고 뒤의 쪽은 PostgreSQL·SQLite에서는 스크립트 오류(표가 이미 있음)나 저널 기본키 중복으로 롤백될 것이다. MySQL에서는 DDL이 이미 반영된 뒤에 실패할 수 있다. 시험하지 않았다.
- **DBWorker를 실제로 띄워 DB를 멈추기.** 제한기 슬롯이 다 차면 즉시 503이고 `dbworker.limiter.rejected`가 오르는지(30.4.4절 ①). 이 장의 실험은 DBWorker 프로세스가 아니라 팩토리·방언 계층까지만 건드렸다.
- **MySQL에서 한 DDL 파일이 중간에 실패했을 때 `--down`이 어떻게 구는지**는 코드로 도출했다(저널에 없으므로 건너뜀).

### 끝낸 뒤

이 실습에서 띄운 프로세스는 직접 내린다. PostgreSQL은 `pg_ctl stop -D "$lab\pgdata" -m fast`, MySQL은 `mysqladmin --protocol=TCP -h127.0.0.1 -P6399 -uroot shutdown`이다. 포트를 쓰고 있는 프로세스가 **내가 띄운 것인지** `Get-NetTCPConnection -LocalPort 6398`로 확인한 뒤 종료한다. 다른 도구가 같은 포트 범위를 쓸 수 있다.

### 도전 과제

1. **W1을 고쳤던 수정을 되짚는다.** 저장소는 `QuestRepository.SqlIdentifiers`에 빠진 이름을 넣어 고쳤다. 일부러 두 이름을 지우고 PostgreSQL 계약 검사가 다시 실패하는지 본다. 그다음 "모든 Repository의 SQL 상수에서 식별자 후보를 뽑아 목록에 없는 것을 찾는" 단위 테스트를 만들어, 목록을 일부러 하나 지웠을 때 실패하는지 확인한다. 이 테스트가 **어떤 실제 버그를 잡는지** 먼저 자문한다(W1 같은 누락). 과하면 목록을 지우고 SQL에서 자동으로 뽑는 방식을 검토한다.
2. **`Gold`에 `CHECK (Gold >= 0)`을 추가하는 마이그레이션 `0011`을 세 엔진에 만든다.** SQLite는 `ALTER TABLE ADD CONSTRAINT`가 없어 표를 새로 만들고 복사해야 한다(`0003`처럼). 그러면 이 마이그레이션은 도구가 **축소로 판정**한다. 판정이 맞는가, `-- phase: expand`로 덮어써도 되는가를 따져 본다.
3. **`--up --to N`을 추가한다.** `UpAsync`는 이미 `targetOrder`를 받는다. CLI만 연결하면 된다. 이 옵션이 30.4.3절의 "첫 축소에서 멈춘다"를 어떻게 바꾸는지 생각해 본다.
4. **마이그레이션 동시 실행을 막는다.** PostgreSQL의 `pg_advisory_lock`, MySQL의 `GET_LOCK`, SQLite의 파일 잠금 중 무엇을 방언 인터페이스에 올리겠는가. 세 엔진 모두에 맞는 최소 모양을 설계한다(YAGNI에 비추어 정말 필요한지도 함께).

---

## 30.8 정리와 다음 장 연결

- **DB는 논리 이름 넷, 물리 DB는 월드 수만큼 더.** Account·Master·Game(월드마다)·Log다. 코드는 논리 이름만 알고 연결 문자열이 물리 DB를 정한다.
- **DB를 여는 서버는 둘뿐이고 그 경계는 프로젝트 참조가 강제한다.** LoginServer는 Account·Master·Log를, DBWorker는 자기 월드의 Game과 Master·Log를 연다. 나머지 서버는 DB 드라이버가 없고 HTTP 내부 API로만 닿는다. 이유는 연결 수, 권한 역할, 규칙의 한 곳 집중, 월드 경계다.
- **DBWorker의 보호는 싼 검사부터다.** 키 → 역할 → 제한기 순이고 제한기는 기다리지 않고 즉시 503을 낸다. 쓰기 게이트는 SQLite의 파일 잠금을 큐로 바꾼다.
- **방언은 달라지는 곳을 한 인터페이스에 가둔다.** 따옴표·쓰기 트랜잭션·DB 시각·오류 분류다. 가둘 수 없는 SQL 본문은 세 엔진 공통 모양(UPDATE 뒤 INSERT, `FOR UPDATE` 분기)으로 피한다. 이 약속이 **손으로 맞추는 목록**에 기대고 있어서 깨지면 한 엔진만 터진다. 이 장이 실제로 그 결함(W1)을 찾았고, 저장소는 누락된 이름을 채워 고쳤다.
- **마이그레이션은 번호·체크섬·확장/축소 세 장치다.** 번호는 논리 DB 안에서, 체크섬은 줄 끝을 뺀 SHA-256으로, 축소는 내용으로 판정해 돌고 있는 DB에는 허락 없이 얹지 않는다. 이미 적용된 파일을 고치면 도구가 막는다. down은 모양을 되돌릴 뿐 데이터를 되돌리지 않는다. MySQL은 DDL이 암묵적으로 커밋되어 중간 실패가 수작업을 남기던 것은 문장 단위 진행 기록으로 이어서 진행하게 고쳤다(O7).
- **제약은 DB 안에만 있다.** 외래 키는 같은 DB 안에서만, DB를 건너는 참조는 코드가 지킨다. `Gold >= 0` 같은 마지막 방어선은 없다.
- **복제본은 Master만, 그 범위는 코드가 강제한다.** 지연은 작아도 0이 아니고 멈추면 방금 쓴 것이 사라진다. 복제는 백업이 아니다.
- **DB가 느리거나 끊기면 DBWorker는 감추지 않고 실패 코드로 돌려준다.** 다만 시한과 숫자가 설정되지 않았고 모든 실패가 같은 재시도를 탄다.

코드를 읽다 찾은 약점(PostgreSQL 퀘스트 완료 실패(그 뒤 고침), 게이트를 건너뛰는 쓰기, `Gold` 제약 없음, 엔진마다 다른 제약, 시험이 없는 영역)은 30.5절에 적었다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전망 위에 두고, 기록해 두는 것**이다.

다음 **31장 확장**은 이 장의 "월드가 샤드 키"의 위쪽을 다룬다. 한 월드 안에서 맵 채널을 늘리는 법, 서비스 등록소(DBWorker가 주소를 올리던 그곳)가 실제로 어떻게 동작하는지, 월드를 더하고 서버를 늘릴 때의 판단이다. DB의 **백업과 복구**, 그리고 서버를 내리는 순서(drain)는 33장이 이어서 다룬다. 이 장의 마이그레이션 저널이 백업에 같이 들어가는 이유와 `Invoke-Migrations`가 배포 체인의 첫 단계인 이유가 그 장에서 한 줄로 이어진다.

**함께 읽을 문서**: [운영 런북](../../docs/operations-runbook.md)(마이그레이션 3절, 백업 4절, 무중단 스키마 변경 7절, 읽기 복제본 8절), [확장](ch31-scale-out.md)(DB 확장 3절), [DB 스키마](../../LoginServer/docs/db-schema.md), [게임 로그](../../docs/operations-runbook.md#game-log), [프로젝트 사용 안내](../../docs/usage.md), [상용과의 차이](../../docs/production-gap.md), [캐릭터 단위 샤딩 — 범위](../../docs/production-gap.md#sharding-scope).

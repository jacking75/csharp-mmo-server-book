# Gateway 서버 — 아키텍처

이 문서는 게이트웨이 서버의 **스레딩·동시성 모델**, **데이터 흐름**, **방어 로직**, **수명주기**,
**확장점**을 설명한다. 개요와 사용법은 [`README.md`](README.md)를, 전체 학습 순서는 [학습 경로](../docs/learning-path.md)를 참고한다.

---

## 1. 역할과 위치

게이트웨이는 클라이언트의 **TCP 접속을 가장 먼저 받는 경계 서버**다. 유일한 책임은 로그인 서버가
발급한 **EnterFieldToken을 Token Redis에서 조회해 검증**하는 것이다. 검증에 성공한 세션만 이후
필드 진입 대상이 된다. 현재는 서비스 등록소에서 MapId·ChannelId·route epoch에 맞는 Field를 찾아 입장과 패킷 전달을 수행한다.

```mermaid
flowchart LR
  C[클라이언트]
  L[로그인 서버<br/>ASP.NET Core]
  R[(Token Redis<br/>login:accountId)]
  G[게이트웨이 서버<br/>SuperSocketLite TCP]

  C -->|1 HTTP EnterField| L
  L -->|2 UserInfo 저장| R
  C -->|3 TCP LoginRequest| G
  G -->|4 login:accountId 조회| R
  G -->|5 LoginResponse| C
```

경계 서버이므로 **입력을 신뢰하지 않는다**. 파싱 불가·위조·처리 중 예외는 모두 세션 종료로 수렴시킨다
([5절](#5-방어와-견고성)).

---

## 2. 컴포넌트 구성

모든 컴포넌트는 Generic Host DI에 **concrete singleton**으로 등록된다(단일 사용 인터페이스 없음 = YAGNI).
클라이언트 전송은 서버가 아니라 `ClientConnectionRegistry`가 담당해, 핸들러가 서버를 참조하지 않도록
의존 방향을 단방향(서버 → 핸들러)으로 유지한다.

```mermaid
flowchart TB
  subgraph Networking
    SRV[GatewayNetworkServer<br/>AppServer + IHostedService]
    FLT[PacketReceiveFilter]
    DISP[PacketDispatcher<br/>워커 N개 · 큐 N개]
    REG[ClientConnectionRegistry<br/>세션 · 접속시각]
    AUTH[AuthTimeoutMonitor<br/>미인증 정리 타이머]
  end
  subgraph Handlers
    LOGIN[LoginHandler]
    UM[UserManager<br/>ConcurrentDictionary + 정원]
  end
  subgraph Redis
    RP[RedisProcessor<br/>워커 M개 · 큐 1개]
    RTS[RedisTokenStore]
  end

  SRV -->|수신 패킷| DISP
  FLT -.프레이밍.- SRV
  DISP -->|라우팅| LOGIN
  LOGIN --> UM
  LOGIN -->|토큰 조회 요청| RP
  RP --> RTS
  RP -->|결과 내부 패킷| DISP
  LOGIN -->|전송| REG
  DISP -->|위반 세션 종료| REG
  AUTH -->|미인증 종료| REG
  SRV -->|접속/해제| REG
```

| 컴포넌트 | 책임 | 스레드 접근 |
| --- | --- | --- |
| `GatewayNetworkServer` | 접속 수신, 수명주기 관리 | SuperSocketLite IO 스레드 |
| `PacketDispatcher` | 세션 샤딩, 핸들러 라우팅, 위반 방어 | 패킷 워커 N개 |
| `ClientConnectionRegistry` | 세션 보관·전송·접속시각·강제종료 | IO / 패킷 워커 / 타이머 (스레드 안전) |
| `AuthTimeoutMonitor` | 미인증 세션 주기 정리 | `Timer` 콜백 스레드 |
| `LoginHandler` | EnterFieldToken 검증(2단계), 중복 차단 | 패킷 워커 N개 |
| `UserManager` | 로그인 사용자·정원 | 패킷 워커 N개 (스레드 안전) |
| `RedisProcessor` | 토큰 조회 큐 소비 | Redis 워커 M개 |
| `RedisTokenStore` | CloudStructures 블로킹 조회 | Redis 워커 M개 |

---

## 3. 스레딩 · 동시성 모델 (핵심)

> 사용자 요구에 따라 **async/await를 쓰지 않고** 명시적 전용 스레드 + 블로킹 큐(`BlockingCollection`)로
> 구성한다. 소스에 `async/await` 키워드는 없으며, `.GetAwaiter().GetResult()`는 Redis 워커의
> 동기 브리지로만 존재한다.

### 3.1 세션 해시 샤딩

`PacketDispatcher`는 큐 N개와 워커 스레드 N개를 두고, 수신 패킷을 세션 ID 해시로 배분한다.

```
ShardOf(sessionId) = (int)((uint)sessionId.GetHashCode() % (uint)N)
```

**같은 세션의 패킷은 항상 같은 워커**에서 순서대로 처리된다. 서로 다른 세션은 독립적인 유저이므로
서로 간 순서를 보장할 필요가 없다. 이 성질 덕에 세션 단위의 순서 보장과 스레드 한정이 유지된다.

```mermaid
flowchart LR
  IO[IO 스레드<br/>hash SessionId % N]
  IO --> Q0[큐0] --> W0[워커0]
  IO --> Q1[큐1] --> W1[워커1]
  IO --> Qn[큐…] --> Wn[워커…]
  W0 & W1 & Wn --> H[핸들러]
```

### 3.2 왜 "공유 큐 1개 + 워커 N개"가 아닌가

| 설계 | 세션 순서 | 무잠금 세션 상태 | 판정 |
| --- | --- | --- | --- |
| 공유 큐 1개 + 워커 N개 | ❌ 같은 세션 패킷이 다른 워커에서 순서 뒤바뀜 | ❌ 같은 키 동시 접근 | **불가** |
| 세션 해시 샤딩(채택) | ✅ 세션별 직렬 | ✅ 같은 키는 한 워커만 | **채택** |

공유 큐 방식은 예컨대 같은 세션의 `LoginRequest`와 `ClientDisconnected`가 동시에 다른 워커에서
실행돼, "접속 확인 후 등록" 사이에 해제가 끼어드는 경합을 만든다. 샤딩은 이를 원천 차단한다.

### 3.3 Redis 워커 M개

토큰 조회는 요청 간 완전히 독립이고, 결과는 어차피 디스패처가 **세션 샤드로 라우팅**해 직렬
처리한다. 따라서 단일 큐를 워커 M개가 소비해도 순서 문제가 없다(`GetConsumingEnumerable`은
다중 소비자에 안전). 블로킹 조회의 처리량 상한이 `1/RTT`에서 `M/RTT`로 늘어난다.

> **산정 지침**: 필요 스레드 ≈ 목표 초당 로그인 × RTT(초). 예) RTT 2ms에 초당 2,000건 → 4개.
> StackExchange.Redis는 멀티플렉싱이라 연결은 1개로 충분하다.

### 3.4 상태 분류 — 스레드 안전의 경계

| 상태 | 분류 | 동시성 처리 | 근거 |
| --- | --- | --- | --- |
| `UserManager._users` (키=SessionId) | 세션 단위 | `ConcurrentDictionary` | 같은 키는 한 워커만, 다른 키는 동시 |
| `UserManager._count` (정원) | 세션 횡단 | `Interlocked` 선점 | 여러 세션이 동시에 입장 시도 |
| `LoginHandler._pendingLogins` (키=SessionId) | 세션 단위 | `ConcurrentDictionary` | 위와 동일 |
| `ClientConnectionRegistry._sessions` | 세션 횡단 | `ConcurrentDictionary` | IO/워커/타이머 공유 |

**규칙(새 핸들러 추가 시에도 지킬 것)**: 세션 키 상태는 자유롭게, **세션 횡단 상태는 반드시
스레드 안전하게**. 정원 카운터는 "선점 후 확정" 패턴으로 초과 입장을 막는다.

```csharp
// UserManager.Add — 정원을 먼저 선점하고 실패 시 되돌린다(초과 입장 방지).
if (Interlocked.Increment(ref _count) > _maxUsers) { Interlocked.Decrement(ref _count); return ServerFull; }
if (!_users.TryAdd(sessionId, user))            { Interlocked.Decrement(ref _count); return DuplicateSession; }
```

### 3.5 동시성 불변 조건 (Invariants)

구현·리뷰 시 반드시 유지해야 하는 조건:

1. 모든 `NetworkPacket`은 디스패처에 들어가기 전 `SessionId`가 채워져 있다(네트워크·해제 통지·내부 회신 전부).
2. 같은 세션의 패킷은 항상 같은 샤드 큐로 간다(라우팅 함수가 SessionId 외 값을 쓰지 않는다).
3. `PacketDispatcher.Map`은 `Start()` 이전에만 호출된다(이후 `_handlers`는 읽기 전용 → 무잠금).
4. Redis 조회는 "요청 1건 = 결과 1건"으로 반드시 회신된다(누락 시 무응답 + pending 누수).
5. 정원 카운터는 Add 성공/실패, Remove 성공 경로에서 정확히 증감된다.

---

## 4. 데이터 흐름

### 4.1 로그인 검증 (2단계)

로그인은 **패킷 워커 → Redis 워커 → 패킷 워커**의 2단계로 처리된다. 패킷 워커는 Redis에서
블로킹하지 않는다.

```mermaid
sequenceDiagram
    participant C as 클라이언트
    participant IO as IO 스레드
    participant W as 샤드 워커 S
    participant RW as Redis 워커
    participant R as Token Redis

    C->>IO: LoginRequest{AccountId, EnterFieldToken}
    IO->>W: Enqueue (shard = hash(S)%N)
    Note over W: Find(S)==null && pending.TryAdd(S)
    W->>RW: TokenLookupRequest(S, AccountId, Token)
    Note over W: 워커는 블로킹하지 않고 다음 패킷 처리
    RW->>R: GetAsync login:AccountId (블로킹)
    R-->>RW: UserInfo (또는 없음/오류)
    RW->>W: Internal(TokenLookupResult, sessionId=S) (같은 샤드)
    Note over W: pending.Remove(S)<br/>IsConnected? StoreError? Token 일치?
    W->>W: UserManager.Add(S) (정원 선점)
    W->>C: LoginResponse{None}
```

분기별 응답:

| 상황 | 응답 |
| --- | --- |
| 이미 로그인 / 조회 진행 중 | `AlreadyLoggedIn (1002)` |
| Redis 조회 실패(장애) | `TokenLookupFailed (1005)` |
| UserInfo 없음 / 토큰 불일치 | `InvalidEnterFieldToken (1001)` |
| 정원 초과 | `ServerFull (1003)` + `ForceClose` |
| 중복 세션 | `DuplicateSession (1004)` |
| 성공 | `None (0)` |

조회 중 접속이 끊긴 경우, 결과 처리 시 `IsConnected(S)`가 false를 돌려 무시하고, 뒤이어 도착하는
`ClientDisconnected` 내부 패킷이 pending·user 등록을 정리하므로 **누수가 없다**(같은 샤드에서 직렬).

### 4.2 접속 해제

```
[IO 스레드] OnClosed(S) ──▶ registry.Unregister(S)
                         └▶ dispatcher.Enqueue( ClientDisconnected(S) )   // 내부 패킷, 같은 샤드
[샤드 워커 S] HandleDisconnected ──▶ pendingLogins.Remove(S), users.Remove(S)
```

해제 통지도 SessionId로 라우팅되어 그 세션의 다른 패킷과 **직렬화**된다. 따라서 등록/해제 경합이 없다.

---

## 5. 방어와 견고성

정책: **파싱 불가·위조·처리 중 예외를 일으킨 세션은 즉시 끊고, 모든 요청은 응답 또는 종료로 끝낸다.**

| 위협 | 방어 | 위치 |
| --- | --- | --- |
| 손상 헤더 `TotalSize < 6`(음수 바디 길이) | `State = FilterState.Error` → 프레임워크가 세션 종료 | `PacketReceiveFilter` |
| 내부 전용 ID 위조(≥ `PacketIdRange.InternalStart`=8000) | 위조 판정 후 세션 종료 | `PacketDispatcher.Run` |
| 미등록 ID / 핸들러 예외 | 로그 후 세션 종료(무응답 방치 금지) | `PacketDispatcher.Run` |
| 미인증 세션의 좌석 점유(DoS) | 5초 주기 스윕, `AuthTimeoutSeconds` 초과 미로그인 종료 | `AuthTimeoutMonitor` |
| 응답 전 로그인 연타(Redis 큐 증식) | `_pendingLogins`로 진행 중 세션 재요청 차단 | `LoginHandler` |
| Redis 장애를 인증 실패로 위장 | `TryFindUser`가 성공/실패 분리 → `TokenLookupFailed` | `RedisTokenStore` / `LoginHandler` |
| 샤드 큐 무한 증식(메모리 폭주) | `PacketQueueSoftLimit` 초과 시 유입 세션 종료(내부 패킷 면제) | `PacketDispatcher.Enqueue` |

**내부 패킷 표식**: `NetworkPacket.IsInternal`은 두 팩토리(`ClientDisconnected`, `Internal`)에서만
true다. 위조 검사는 내부 패킷을 통과시키고(내부 ID는 정상), 소프트 리밋은 내부 패킷을 면제한다
(유실되면 상태 정리 누수 발생).

**접속 시각의 클럭 안전**: 미인증 판정에 SuperSocketLite `AppSession.StartTime`(UTC/로컬 불확실)
대신, 레지스트리가 `DateTime.UtcNow`로 **직접 기록한 접속 시각**을 쓴다. 프레임워크 클럭이 UTC였다면
로컬 `Now`와 비교 시 접속 직후 전 세션이 즉시 끊기는 사고가 날 수 있어, 이 의존을 제거했다.

**타이머 콜백 예외**: `Timer` 콜백의 미처리 예외는 프로세스를 죽인다. `AuthTimeoutMonitor.Sweep`은
전체를 `try/catch`로 감싸 삼킨다.

---

## 6. 수명주기 (기동 · 종료 순서)

`GatewayNetworkServer`는 `IHostedService`로 호스트 수명주기에 맞춰 스레드와 타이머를 켜고 끈다.
**순서가 곧 안정성**이다.

```
StartAsync:  Setup → 핸들러 등록(Map) → dispatcher.Start → redis.Start → authTimeout.Start → 네트워크 Start
StopAsync :  authTimeout.Stop → 네트워크 Stop → redis.Stop → dispatcher.Stop
```

- **기동**: 핸들러 `Map`은 `Start()` 이전(불변조건 3). 네트워크는 소비자 스레드가 모두 준비된 뒤 마지막에 연다.
- **종료(역순 드레인)**: 미인증 타이머를 먼저 멈추고, 네트워크를 닫아 신규 유입을 끊는다. 그다음
  Redis 워커가 큐를 비우며 남은 결과를 디스패처에 넣고, 마지막에 디스패처의 모든 샤드 큐를
  `CompleteAdding` 후 `Join`한다. 이 순서라야 처리 중이던 작업이 유실되지 않는다.

---

## 7. 프로토콜 · 와이어 포맷

6바이트 헤더 + MemoryPack 직렬화 바디. 메시지를 MemoryPack으로 직렬화한 뒤 헤더 위치를 덮어쓴다.

```
바이트:  [0]        [1..2]              [3..4]           [5]
내용:    MemoryPack  TotalSize(U16 LE)   Id(U16 LE)       Type(byte)
         멤버수 선두
```

| PacketId | 값 | 방향 | 바디 |
| --- | --- | --- | --- |
| `LoginRequest` | 1002 | C → G | `long AccountId`, `string EnterFieldToken` |
| `LoginResponse` | 1003 | G → C | `short Result` (ErrorCode) |
| `ForceClose` | 1005 | G → C | `short Result` |
| `ResumeRequest/Response` | 1006/1007 | C ↔ G | 끊긴 세션 재개(N05) |
| `FieldEnterResponse` | 1101 | G → C | 입장 결과·월드·맵·스폰 위치·맵 자료 버전·재개 토큰 |
| `LeaveFieldRequest/Response` | 1102/1103 | C ↔ G | 정상 퇴장 요청·결과 |
| `MoveInput` | 1201 | C → G → F | 입력 순번과 이동 방향 |
| ~~`WorldSnapshot`~~ | ~~1202~~ | — | **폐기.** 1210~로 대체(N02) |
| `MapChanged` | 1203 | F → G → C | 맵 전이 결과 |
| `EntityEnter/Delta/Leave` | 1210/1211/1212 | F → G → C | 시야에 들어옴·바뀜·사라짐(N02) |
| `EquipmentInventoryRequest/Response` | 1301/1302 | C ↔ F | 서버 보유 장비와 슬롯별 장착 상태 |
| `ChangeEquipmentRequest/Response` | 1303/1304 | C ↔ F | `CommandId`·슬롯 version 기반 장비 변경 |
| `AppearanceChanged` | 1305 | F → G → C | 같은 맵 캐릭터의 변경 외형 |
| `ClientDisconnected` | 8012 | 내부 | (없음) — 해제 통지 |
| `TokenLookupResult` | 8021 | 내부 | `TokenLookupResult` 페이로드 |

`ErrorCode`: `None=0`, `InvalidEnterFieldToken=1001`, `AlreadyLoggedIn=1002`, `ServerFull=1003`,
`DuplicateSession=1004`, `TokenLookupFailed=1005`, `ProtocolVersionMismatch=1008`, `ResumeRejected=1009`.

패킷 번호 할당표와 호환성 규칙 전체는 [패킷 규약](../docs/network-protocol.md)에 있다.

**Redis 계약(로그인 서버와 일치 필수)**: 키 `login:{accountId}`(`RedisKeys.Login` ↔ 로그인 서버
`RedisKeyDefs.LoginKey`), 값은 `UserInfo`(CloudStructures 기본 System.Text.Json 컨버터). 로그인
서버가 `/EnterField`에서 쓴다.

---

## 8. 설정

`appsettings.json`의 `Gateway` 섹션. 스레드 수·타임아웃·큐 상한은 배포 환경에 맞춰 조정한다.
환경변수 오버라이드도 가능하다(예: `Gateway__RedisThreadCount=4`).

| 키 | 기본(0 이하 시) | 설명 |
| --- | --- | --- |
| `PacketThreadCount` | CPU 코어 수 | 패킷 처리 워커(샤드) 수 |
| `RedisThreadCount` | 2 | Redis 조회 워커 수(RTT에 비례) |
| `AuthTimeoutSeconds` | 10 | 미인증 세션 허용 시간 |
| `PacketQueueSoftLimit` | 10000 | 샤드 큐 하나의 소프트 상한 |

나머지(`Port`, `MaxConnectionNumber`, 버퍼, `Redis`)는 [`README.md`](README.md#설정-appsettingsjson) 표 참고.

---

## 9. 확장점과 후속 과제

- **Field 서버 라우팅/포워딩**: 인증 성공 세션을 MapId와 route epoch로 Field에 연결하며 이동·장비 공개 패킷과 snapshot·외형 이벤트를 중계한다.
- **Redis async 파이프라인**: 워커 증설로 부족하면 블로킹 `GetResult()`를 async 파이프라인으로 전환
  검토. 다만 "전용 스레드 + 블로킹 큐" 관례를 깨므로 측정 후 결정.
- **응답 바이트 캐싱 / 수신 버퍼 풀링**: 현재 로그인당 할당은 병목이 아니라 보류. GC가 문제로
  측정되거나 필드 중계로 패킷량이 폭증하면 재검토.
- **계정 단위 중복 로그인 킥**: 현재 세션 기준 관리. Field 연동 시 계정 정책(선/후 접속 우선)과 함께 설계.

스레딩 선택의 상세 근거는 이 문서의 3절, 현재 운영 계약은 [README](README.md)를 본다.

---

## 10. 검증 상태

- **빌드**: 경고 0 / 오류 0.
- **기능(원시 TCP 하네스)**: 손상 헤더·위조 내부 ID(8021)·미등록 ID → 세션 종료. 로그인 연사 →
  `AlreadyLoggedIn(1002)` 차단. Redis 장애 → `TokenLookupFailed(1005)` 구분 응답.
- **동시성**: 동시 300세션 정상 종료, 서버 예외 0(샤딩 + 동시 레지스트리/디스패처/해제 처리 안전 확인).
- **통합 검증**: 실제 Redis의 성공 입장, `ServerFull` 정원, 동적 Field 라우팅, 세션 재개·Gateway 인계, 암호화 손교환을 EndToEndChecks와 부하 검사에서 확인한다.

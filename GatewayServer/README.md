# Gateway 서버

상위 [`README.md`](../README.md) 서버 구조도의 **Gateway Server**. 클라이언트의 TCP 접속을 받아,
로그인 서버가 발급한 **EnterFieldToken**을 **Token Redis**에서 직접 조회해 검증한다.

`Tutorials/PvPGameServer`의 SuperSocketLite + MemoryPack 구조를 참고하되, 최신 .NET 관례로 구성했다:
Generic Host + DI, Serilog 로깅, CloudStructures Redis (형제 프로젝트 `LoginServer`와 동일 스택).
패킷 처리는 **세션 해시 샤딩으로 워커 스레드 N개**에, Redis 조회는 **전용 스레드 M개**에 분산하며,
스레드들은 블로킹 큐로 데이터를 주고받는다.

> 스레딩·동시성 모델, 방어 로직, 수명주기 등 상세 설계는 [`ARCHITECTURE.md`](ARCHITECTURE.md) 참고.

## 기술 스택
- .NET 10 / C#
- SuperSocketLite2 (`../ThirdParty/SuperSocketLite2/SuperSocketLite.dll` 직접 참조)
- MemoryPack (패킷 직렬화)
- CloudStructures + StackExchange.Redis (Token Redis 조회)
- Serilog (로깅)

## 프로젝트 구조

```
Program.cs                     호스트 부트스트랩(Serilog + DI 등록)
GatewayOptions.cs              appsettings "Gateway" 섹션 바인딩
Protocol/                      와이어 규격
  PacketId.cs / ErrorCode.cs
  PacketHeader.cs              6바이트 헤더 읽기/쓰기
  Messages.cs                  LoginRequest/LoginResponse/ForceCloseNotification
Networking/                    네트워크 계층
  GatewayNetworkServer.cs      AppServer + IHostedService, 스레드/타이머 시작·종료
  ClientSession.cs
  NetworkPacket.cs             수신/내부 패킷(BinaryRequestInfo, IsInternal 표식)
  PacketReceiveFilter.cs       6바이트 헤더 프레이밍 + 손상 헤더 방어
  PacketDispatcher.cs          패킷 처리 워커 N개(세션 해시 샤딩 + 위반 세션 종료)
  ClientConnectionRegistry.cs  세션 보관 + 전송 + 접속 시각 기록
  AuthTimeoutMonitor.cs        미인증 세션 주기적 정리(좌석 보호)
Handlers/                      패킷 처리
  LoginHandler.cs              EnterFieldToken 검증(2단계) + 중복 요청 차단
  UserManager.cs               로그인 사용자 상태(ConcurrentDictionary + 정원 카운터)
Redis/
  RedisProcessor.cs            Redis 처리 워커 M개(BlockingCollection + 조회 요청/결과)
  RedisTokenStore.cs           CloudStructures 조회(성공/실패 구분)
  UserInfo.cs / RedisKeys.cs
Logging/                       SuperSocketLite ILog -> Serilog 어댑터
```

## 스레드 모델

패킷 처리는 **세션 해시 샤딩**으로 워커 스레드 N개에 분산한다. `PacketDispatcher`는 큐 N개와
워커 N개를 두고, `ShardOf(sessionId) = (uint)sessionId.GetHashCode() % N` 으로 패킷을 배분한다.
**같은 세션의 패킷은 항상 같은 워커**에서 처리되므로, 세션 단위 순서와 스레드 한정(thread-confinement)이
그대로 유지된다. Redis 조회는 전용 스레드 M개가 단일 큐를 소비한다(조회는 서로 독립이고 결과는
세션 샤드로 되돌아가므로 스레드를 늘려도 순서 문제가 없다).

```
                          ┌─ 큐0 ─ [워커0] ─┐
[IO 스레드] 수신 ─ 샤딩 ──┼─ 큐1 ─ [워커1] ─┤ 핸들러
  hash(SessionId)%N       └─ 큐… ─ [워커…] ─┘   │  로그인: 토큰 조회 요청
                                                 ▼
                                     Redis 큐 ─┬─ [Redis 워커0] ─ 블로킹 조회
                                               └─ [Redis 워커…] ─┘        │
                            해당 세션 샤드로 결과(내부 패킷) 반환 ◀────────┘
```

핵심 규칙:
- **라우팅 키는 SessionId 하나뿐**이다. 네트워크 패킷, 접속 해제 통지, Redis 조회 결과 모두
  SessionId로 샤드를 정하므로 세션 단위 직렬화가 보장된다.
- **세션 단위 상태**(키=SessionId)는 무잠금 논리를 유지하되, 여러 워커가 서로 다른 키를 동시에
  만질 수 있으므로 자료구조는 스레드 안전한 것을 쓴다(`UserManager`/`LoginHandler`의
  `ConcurrentDictionary`). 같은 키의 경쟁은 샤딩이 원천 차단한다.
- **세션 횡단 상태**(접속 유저 정원)만 `Interlocked` 카운터로 정확히 관리한다.

Redis 접속이 느려도 조회는 Redis 워커에서만 블로킹되므로 패킷 워커는 멈추지 않는다.
스레드 수는 `PacketThreadCount` / `RedisThreadCount`로 조정한다(아래 [설정](#설정-appsettingsjson)).

## 접속 인증 흐름

```
클라이언트  ──(HTTP)──▶  로그인 서버  /EnterField
                            │  UserInfo.AuthTokenForField 발급
                            └▶ Token Redis  key: login:{accountId}
클라이언트  ──(TCP)──▶  게이트웨이  LoginRequest { AccountId, EnterFieldToken }
                            └▶ Token Redis  login:{accountId} 조회
                               UserInfo.AuthTokenForField == EnterFieldToken ?
클라이언트  ◀──────────  게이트웨이  LoginResponse { Result }
```

게이트웨이는 `login:{accountId}` 키의 `UserInfo`를 읽어 `AuthTokenForField`와 클라이언트가 보낸
`EnterFieldToken`을 비교한다. 이 키/직렬화 포맷은 로그인 서버와 반드시 일치해야 한다
(`RedisKeys.Login`, `UserInfo`).

## 패킷 규격

6바이트 헤더 + MemoryPack 직렬화 바디. 헤더는 MemoryPack이 붙인 선두 1바이트 다음에
`TotalSize(UInt16, LE)` `Id(UInt16, LE)` `Type(byte)` 순서다.

| PacketId | 값 | 방향 | 바디 |
| --- | --- | --- | --- |
| `LoginRequest` | 1002 | C → G | `long AccountId`, `string EnterFieldToken` |
| `LoginResponse` | 1003 | G → C | `short Result` (ErrorCode) |
| `ForceClose` | 1005 | G → C | `short Result` |

`ErrorCode`: `None=0`, `InvalidEnterFieldToken=1001`, `AlreadyLoggedIn=1002`,
`ServerFull=1003`, `DuplicateSession=1004`, `TokenLookupFailed=1005`(Redis 조회 실패 —
"토큰 없음"과 구분).

`PacketId` **8000 이상은 서버 내부 전용**이다(`ClientDisconnected=8012`,
`TokenLookupResult=8021`). 네트워크로 이 ID가 들어오면 위조로 간주해 세션을 끊는다
(`PacketIdRange.InternalStart`).

## 안정성 · 방어

게이트웨이는 신뢰할 수 없는 입력을 가장 먼저 받는 서버다. 다음 정책을 지킨다 —
**파싱 불가·위조·처리 중 예외를 일으킨 세션은 즉시 끊고, 모든 요청은 반드시 응답(또는 종료)으로 끝낸다.**

| 위협 | 방어 | 위치 |
| --- | --- | --- |
| 손상된 헤더(`TotalSize < 6`) | 수신 필터를 오류 상태로 만들어 세션 종료 | `PacketReceiveFilter` |
| 내부 전용 ID 위조(≥ 8000) | 위조로 판정, 세션 종료 | `PacketDispatcher` |
| 미등록 ID / 핸들러 예외 | 로그 후 세션 종료(무응답 방치 안 함) | `PacketDispatcher` |
| 미인증 세션의 좌석 점유 | 접속 후 `AuthTimeoutSeconds` 내 미로그인 시 정리 | `AuthTimeoutMonitor` |
| 응답 전 로그인 연타 | 진행 중 세션은 재요청 차단(`AlreadyLoggedIn`) | `LoginHandler` |
| Redis 장애를 인증 실패로 위장 | 장애를 `TokenLookupFailed`로 구분 응답 | `RedisTokenStore` / `LoginHandler` |
| 큐 무한 증식(메모리 폭주) | 샤드 큐가 `PacketQueueSoftLimit` 초과 시 유입 세션 종료 | `PacketDispatcher` |

## 설정 (`appsettings.json`)

`Gateway` 섹션.

| 키 | 설명 | 기본/예시 |
| --- | --- | --- |
| `Port` | 리슨 포트 | `32451` |
| `MaxConnectionNumber` | 최대 동시 접속 수(= 로그인 정원) | `2000` |
| `MaxRequestLength` | 패킷 최대 길이(상한 방어) | `8192` |
| `ReceiveBufferSize` / `SendBufferSize` | 소켓 버퍼 | `8192` |
| `Redis` | Token Redis 접속 문자열(로그인 서버의 `DbConfig.Redis`와 동일 Redis) | `10.10.13.56:16001` |
| `PacketThreadCount` | 패킷 처리 워커 스레드 수. `0` 이하면 CPU 코어 수 | `4` |
| `RedisThreadCount` | Redis 조회 워커 스레드 수. `0` 이하면 `2`. RTT에 비례해 조정 | `2` |
| `AuthTimeoutSeconds` | 접속 후 이 시간 안에 미로그인 시 세션 종료. `0` 이하면 `10` | `10` |
| `PacketQueueSoftLimit` | 샤드 큐 하나의 소프트 상한(초과 시 유입 세션 종료). `0` 이하면 `10000` | `10000` |

> 스레드 수는 환경변수로도 덮어쓸 수 있다(예: `Gateway__RedisThreadCount=4`).
> RedisThreadCount 산정 지침: **필요 스레드 ≈ 목표 초당 로그인 × RTT(초)**.

## 빌드 / 실행

```
dotnet build GatewayServer.csproj
dotnet run --project GatewayServer.csproj
```

## 범위 (현재 구현 / 미구현)

- **구현**: TCP 접속 수신, MemoryPack 패킷 파이프라인, EnterFieldToken 검증, 로그인 세션 관리,
  세션 해시 샤딩(패킷 워커 N개 + Redis 워커 M개), 입력 방어(위조/손상/미인증/폭주), 미인증 세션 정리.
- **미구현(의도적)**: Field 서버로의 위치 기반 패킷 라우팅/포워딩. repo에 Field 서버와 필드 프로토콜이
  아직 없어, 추측성 구현을 피하기 위해(YAGNI) 제외했다. Field 서버가 추가되면 게이트웨이에
  아웃바운드 프록시 계층을 붙여 확장한다. 후속 성능 과제(Redis async 파이프라인, 응답 캐싱 등)는
  [`ARCHITECTURE.md`](ARCHITECTURE.md)에 정리했다.

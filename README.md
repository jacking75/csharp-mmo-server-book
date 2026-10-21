# C# MMORPG 서버 — 상용 품질로 배우는 온라인 게임 서버

> **English summary.** A multi-process MMORPG server written in C# on .NET 10 (ASP.NET Core, SuperSocketLite2, Redis, MySQL/PostgreSQL/SQLite), built as a learning repository that still aims for production quality: single-writer ownership, idempotent operations, graceful shutdown, deployment, migrations and observability. A MonoGame test client is included. **All documentation and code comments are written in Korean.**

`.NET 10`과 C#으로 만든 다중 서버형 MMORPG 서버다. 로그인부터 월드 입장, 서버 권위 이동, 맵 전이, NPC·전투·스킬, 채팅·파티·거래·퀘스트까지 실제 서버 프로세스와 데이터베이스를 연결해 동작하고, 그 위에 정상 종료·장애 복구·배포·백업·관측 같은 운영 수단까지 갖췄다.

이 저장소의 목적은 **온라인 게임 서버 개발을 학습하는 것**이다. 다만 동작만 보여 주는 예제 수준이 아니라 **실제 상용 서비스에 투입할 수 있는 품질**을 목표로 만들었다. 같은 요청이 두 번 오거나, 프로세스가 중간에 죽거나, 클라이언트가 값을 조작해도 소유권과 재화가 어긋나지 않게 하는 방법 — 교재에서 잘 다루지 않는 그 부분이 이 프로젝트의 중심이다.

## 이 저장소에서 배울 수 있는 것

- **서버 권위 게임 루프** — 50ms 고정 틱, 단일 스레드 액터형 명령 처리, 이동·전투 검증 ([게임 루프](docs/game-loop.md))
- **세션 수명** — 로그인 토큰, 일회용 입장 티켓, 중복 접속 차단, 재접속 재개, Gateway 무중단 교체 ([세션 수명](docs/session-lifecycle.md))
- **단일 writer와 일관성** — lease·epoch·version, 멱등 영수증, 트랜잭션으로 아이템 복사를 막는 법 ([단일 writer와 일관성](docs/single-writer-and-consistency.md))
- **시야(AOI) 동기화** — 공간 격자와 delta 전송 ([AOI 구현](docs/aoi-implementation.md))
- **네트워크** — 패킷 규약과 호환성, ECDHE + AES-GCM 암호화 링크 ([패킷 규약](docs/network-protocol.md), [보안](docs/security.md))
- **수평 확장** — 월드 샤드, 맵·채널 분할, 서비스 디스커버리, 접속 대기열 ([확장](docs/scale-out.md))
- **운영** — 정상 종료(drain), 마이그레이션, 백업·복구 훈련, 운영 API, 로그·메트릭·추적 ([운영 런북](docs/operations-runbook.md), [관측](docs/observability.md))
- **정직한 경계** — 상용 서버와 아직 다른 점과 그 이유([상용과의 차이](docs/production-gap.md)), 만들면서 틀렸던 것과 원인([겪은 실패와 그 원인](docs/lessons-learned.md))

코드와 설계를 이해하려면 아래 [문서 읽는 순서](#문서-읽는-순서)를 따라가면 된다. 낯선 용어는 [용어집](docs/glossary.md)에서 찾는다.

## 빠르게 실행해 보기

필요한 것:

- **.NET SDK 10.0.400 이상** — `global.json`이 요구한다. `dotnet --version`으로 확인한다.
- **Windows PowerShell 5.1**(`powershell.exe`) — 로컬 실행 스크립트가 쓴다. PowerShell 7(`pwsh`)은 지원하지 않는다. 자체 서명 인증서 고정이 5.1의 `ServicePointManager` 콜백에 기대기 때문이다.
- **Windows 11과 시스템 폰트 "맑은 고딕"** — TestClient와 로컬 실행 스크립트(`Start-Servers.ps1`을 `-SkipChecks` 없이 쓰면 TestClient까지 빌드한다)가 필요로 한다. 서버만 빌드·테스트할 때는 Linux도 된다: `dotnet build MMORPG.slnx`, `dotnet test tests/UnitTests/UnitTests.csproj`.
- **Redis** — `127.0.0.1:6379`, 다른 주소면 `MMORPG_REDIS`로 지정한다.

```powershell
# 0) Redis 를 띄운다. Windows 에는 공식 배포판이 없으므로 WSL 안에 설치하는 것이 가장 간단하다
wsl sudo apt install -y redis-server
wsl redis-server --daemonize yes      # Ubuntu는 apt 설치 때 서비스가 이미 떠서 "Address already in use"가 날 수 있다. 그러면 이미 떠 있는 것이니 넘어간다

# 1) 빌드
dotnet build MMORPG.slnx -c Debug
dotnet build TestClient/TestClient.csproj -c Debug

# 2) SQLite 개발 DB 를 만들고 서버 15개 프로세스를 띄운다
./tools/local/Initialize-Development.ps1
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
./tools/local/Start-Servers.ps1 -SkipChecks

# 3) 클라이언트를 실행해 계정을 만들고 접속한다 (2단계와 같은 PowerShell 세션에서)
& ./TestClient/bin/Debug/TestClient.exe

# 4) 끝나면 이 스크립트가 띄운 프로세스만 정상 종료한다
./tools/local/Stop-Servers.ps1
```

TestClient는 `Start-Servers.ps1`을 실행한 **같은 PowerShell 세션**에서 띄운다. Login 인증서 지문 환경변수 `MMORPG_LOGIN_THUMBPRINT`를 그 세션에서 물려받아야 https Login에 접속한다. TestClient의 기본값은 온라인 모드다. 서버 없이 로컬로만 해 보려면 실행 폴더(`TestClient/bin/Debug`)의 `SaveData.json`에 `"ClientOnly": true`를 둔다.

Redis가 다른 포트에 있으면 `$env:MMORPG_REDIS = "127.0.0.1:6380"`처럼 지정한다. 단위 테스트는 `dotnet test tests/UnitTests/UnitTests.csproj`, 로컬 종합 검사는 `./tools/local/Run-Checks.ps1`로 돌린다. 자세한 실행·검증 방법은 [프로젝트 사용 안내](docs/usage.md)에 있다.

## 서버 구조 한눈에 보기

![C# MMORPG 서버 전체 구조](docs/assets/server-architecture-overview.png)

초록색 서버는 현재 코드에서 수평 확장 또는 파티션 확장이 가능한 구성요소다. 월드는 독립된 샤드로 반복되며, 각 월드 안에서 FieldServer는 맵과 채널 단위로 늘어난다.

### 상세 구조와 통신 경로

```mermaid
flowchart TB
    Client["TestClient"]

    subgraph Edge["공개 진입 계층"]
        Login["LoginServer × N<br/>HTTPS API · SSE 대기열"]
        Gateway["GatewayServer × N / 월드<br/>암호화 TCP · 세션 인계"]
    end

    subgraph Global["전역 서비스와 공유 상태"]
        CharacterInfo["CharacterInfoServer<br/>캐릭터 조회 캐시 · 월드 라우팅"]
        Account[("Account DB")]
        Master[("Master DB<br/>+ 선택적 읽기 복제본")]
        Redis[("Game Redis<br/>인증 · 계정 lease · 파티 · 랭킹 · Pub/Sub")]
        Discovery[("Discovery Redis × N<br/>서비스 heartbeat · 동적 Field 라우트")]
        LogDb[("Log DB")]
    end

    subgraph Worlds["월드 샤드 × N — 아래 묶음을 월드별로 반복"]
        Field["FieldServer × (맵, 채널)<br/>50ms 권위 루프 · AOI · 전투"]
        Npc["NPCServer × N<br/>맵 lease 분할 · 장애 시 인계"]
        DbWorker["DBWorkerServer 1 / 월드<br/>트랜잭션 · 멱등 · 저장 경계"]
        Game[("Game DB / 월드")]
    end

    Client -->|"계정 · 월드 · 캐릭터 HTTPS"| Login
    Client <-->|"게임 세션 TCP"| Gateway

    Login --> Account
    Login --> Master
    Login --> CharacterInfo
    Login --> Redis
    CharacterInfo --> Redis
    CharacterInfo --> DbWorker

    Gateway <-->|"현재 MapId + ChannelId 라우팅"| Field
    Gateway --> Redis
    Gateway --> DbWorker
    Field --> Redis
    Field --> DbWorker
    Npc --> DbWorker
    DbWorker --> Game
    DbWorker --> Master
    DbWorker --> Redis
    DbWorker --> LogDb

    Field -. "등록 · 점유율" .-> Discovery
    Npc -. "등록" .-> Discovery
    DbWorker -. "등록" .-> Discovery
    Login -. "채널 조회" .-> Discovery
    Gateway -. "Field 동적 발견" .-> Discovery
    CharacterInfo -. "DBWorker 기동 시 발견" .-> Discovery

    classDef scale fill:#d8f3dc,stroke:#2d6a4f,stroke-width:2px,color:#081c15;
    class Login,Gateway,Field,Npc,Discovery scale;
```

초록색 노드가 현재 코드에서 수평 확장 또는 다중화 경계를 가진 구성요소다. `× N`이 모두 같은 의미는 아니다.

| 구성요소 | 현재 확장 방식 | 일관성·장애 처리 경계 |
| --- | --- | --- |
| LoginServer | 공유 Account·Master DB와 Redis를 사용하는 다중 인스턴스형이다. | 인증 세션, 계정 잠금, 입장 대기열을 Redis 원자 연산으로 처리한다. 외부 HTTPS 로드 밸런서는 저장소 범위 밖이다. |
| GatewayServer | 월드마다 여러 인스턴스를 둘 수 있다. | 일회용 입장 토큰과 계정 lease로 중복 접속을 막고, drain 시 Redis의 일회용 handover 기록으로 다른 Gateway가 세션을 이어받는다. 외부 TCP 분산기는 저장소 범위 밖이다. |
| FieldServer | `(WorldId, MapId, ChannelId)` 파티션을 추가하는 방식으로 확장한다. 같은 맵도 채널을 늘려 여러 프로세스에 나눈다. | Redis 등록소의 15초 TTL과 Gateway의 동적 라우트 갱신으로 무재시작 증설·축소가 가능하다. 같은 `(맵, 채널)`을 둘이 주장하면 안전하게 둘 다 라우팅에서 제외한다. |
| NPCServer | 여러 인스턴스가 맵별 DB lease를 경쟁해 미점유 맵을 나눠 맡는다. | Field가 활성화한 맵은 Field가 NPC를 소유한다. NPCServer가 죽으면 lease 만료 뒤 다른 인스턴스가 해당 맵만 인계한다. |
| DBWorkerServer | 월드별 Game DB와 함께 반복되는 월드 샤드 경계다. | 현재는 **월드당 활성 1대**를 전제로 하며, 같은 월드의 active-active나 캐릭터 단위 샤딩은 구현하지 않았다. |
| CharacterInfoServer | 모든 월드의 캐릭터 API를 중계하는 전역 서비스다. | Redis 캐시를 사용하고 월드별 DBWorker를 기동 시 발견한다. 현재 배포 토폴로지는 단일 인스턴스다. |

Field 증설·축소 판단은 LoginServer가 채널 점유율, 연속 표본, 히스테리시스와 쿨다운으로 계산한다. 실제 프로세스 생성·종료는 오케스트레이터의 책임이며, 이 저장소에서는 `tools/ops/Invoke-AutoScale.ps1`이 로컬 구현을 담당한다. 서비스 등록소만 여러 Redis에 함께 기록하며, 게임 상태를 가진 Redis 자체는 아직 단일 장애 지점이다. 자세한 동작과 검증 결과는 [확장 설계](docs/scale-out.md)에 있다.

## 저장소 지도

| 경로 | 내용 |
| --- | --- |
| `LoginServer/` | 계정·월드·캐릭터 HTTP API, 입장 대기열(SSE), 운영 API. ASP.NET Core |
| `GatewayServer/` | 클라이언트 TCP 접속점. 암호화 링크, 인증, 유입 제한, Field 라우팅. SuperSocketLite2 |
| `FieldServer/` | 맵·채널 단위 50ms 권위 루프. 이동·전투·스킬·AOI·콘텐츠 |
| `NPCServer/` | Field가 맡지 않은 맵의 NPC 순찰·저장. 맵 lease로 분할·인계 |
| `DBWorkerServer/` | 월드별 DB 접근 전담. 트랜잭션·멱등 영수증·writer lease |
| `CharacterInfoServer/` | 월드를 가로지르는 캐릭터 조회 중계와 Redis 캐시 |
| `Shared*/` | 공용 라이브러리 — 프로토콜(`SharedProtocol`), 맵 자료(`SharedWorld`), DB 방언(`SharedPersistence`), 서비스 디스커버리(`SharedDiscovery`), 로그·메트릭·추적·drain(`SharedObservability`) |
| `TestClient/` | MonoGame(Windows) 테스트 클라이언트와 SVG 어셋, 어셋 생성 도구 |
| `tests/` | 단위 테스트(xUnit), DB 계약 검사, 종단 검사, 헤드리스 봇 부하 클라이언트, 벤치마크 |
| `tools/` | DB 마이그레이션·기획 자료 파이프라인·백업 도구, 로컬 실행·배포·운영 스크립트 |
| `database/migrations/` | SQLite·MySQL·PostgreSQL 마이그레이션 원본(올리기·내리기 쌍) |
| `data/` | 기획 자료 원본(CSV)과 맵(JSON) |
| `docs/` | 설계·이론·운영 문서 |

## 문서 읽는 순서

이 코드와 설계를 이해하기 위해 아래 순서로 읽는 것을 권한다. 앞 단계가 뒤 단계의 전제가 되도록 배열했다. 각 문서를 읽은 뒤 오른쪽 열의 코드를 열어 보면 문서의 설명이 코드의 어디에 있는지 바로 연결된다.

### 1단계 — 전체 그림

| 순서 | 문서 | 이 문서로 이해하는 것 | 함께 열어 볼 코드 |
| --- | --- | --- | --- |
| 1 | 이 README의 [서버 구조 한눈에 보기](#서버-구조-한눈에-보기) | 서버 6종이 무엇을 맡고 어떻게 이어지는가 | `MMORPG.slnx` |
| 2 | [서버 아키텍처](docs/architecture.md) | 데이터는 누가 소유하는가, 로그인부터 필드 이동까지 요청이 어떤 서버를 거치는가 | 각 서버의 `Program.cs` |
| 3 | [학습 경로와 코드 지도](docs/learning-path.md) | 큰 파일을 읽는 요령, 주제별로 먼저 볼 코드와 테스트 | `FieldServer/World/FieldRuntime.cs` |
| — | [용어집](docs/glossary.md) | lease·epoch·멱등·drain 같은 용어 (옆에 두고 찾아본다) | — |

### 2단계 — 게임 서버의 뼈대

| 순서 | 문서 | 이 문서로 이해하는 것 | 함께 열어 볼 코드 |
| --- | --- | --- | --- |
| 4 | [게임 루프](docs/game-loop.md) | 50ms 고정 틱과 서버 권위, 상태를 루프 스레드 하나만 바꾸는 이유 | `FieldServer/World/FieldWorld.cs`, `FieldRuntime.cs` |
| 5 | [패킷 규약](docs/network-protocol.md) | 패킷 헤더·ID 대역·호환성 규칙, 유입 제한 | `SharedProtocol/PacketHeader.cs`, `PacketId.cs`, `Messages.cs` |
| 6 | [GatewayServer 구조](GatewayServer/ARCHITECTURE.md) | TCP 접속점의 수신 필터·세션·디스패처·Field 라우팅 | `GatewayServer/Networking/`, `GatewayServer/Handlers/` |
| 7 | [세션 수명](docs/session-lifecycle.md) | 로그인 토큰 → 일회용 입장 티켓 → 계정 lease → 재개·인계·정상 종료 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs`, `GatewayServer/Redis/RedisTokenStore.cs` |
| 8 | [LoginServer HTTP API](LoginServer/docs/http-api.md), [DB 스키마](LoginServer/docs/db-schema.md) | 계정·월드·캐릭터 API 계약과 표 구조 | `LoginServer/Api/Controllers/`, `LoginServer/Application/Services/` |

### 3단계 — 상용 품질의 핵심: 일관성

| 순서 | 문서 | 이 문서로 이해하는 것 | 함께 열어 볼 코드 |
| --- | --- | --- | --- |
| 9 | [단일 writer와 일관성](docs/single-writer-and-consistency.md) | 같은 캐릭터를 두 프로세스가 동시에 쓰지 못하게 하는 lease·epoch·version, 멱등 영수증 | `DBWorkerServer/CharacterRepository.cs` |
| 10 | [Redis 패턴](docs/redis-patterns.md) | Lua 원자 연산·TTL·Pub/Sub·Sorted Set을 어디에 왜 썼는가 | `LoginServer/Infrastructure/Redis/RedisStore.cs` |
| 11 | [배압](docs/backpressure.md) | 큐마다 상한을 두고 넘치면 거절·폐기하는 정책 | `FieldServer/Infrastructure/DbOperationProcessor.cs` |

### 4단계 — 월드 동기화와 게임 시스템

| 순서 | 문서 | 이 문서로 이해하는 것 | 함께 열어 볼 코드 |
| --- | --- | --- | --- |
| 12 | [AOI 구현](docs/aoi-implementation.md) | 공간 격자로 "누구에게 무엇을 보낼지"를 정하고 delta만 보내는 법 | `FieldServer/World/SpatialGrid.cs`, `AoiPublisher.cs`, `SessionVision.cs` |
| 13 | [클라이언트 예측](docs/client-prediction.md) | 예측·보정·보간이 서버 권위와 어떻게 맞물리는가 | `TestClient/Networking/OnlineVision.cs` |
| 14 | [전투와 성장 시스템](docs/combat-system.md) | 능력치 합산·피해 공식·사망·보상 트랜잭션 | `FieldServer/World/CombatFormula.cs`, `DBWorkerServer/CombatRepository.cs` |
| 15 | [스킬 시스템](docs/skill-system.md) | 데이터로 정의하는 스킬과 버프, 서버 검증 | `FieldServer/World/SkillCatalog.cs` |
| 16 | [콘텐츠 규칙](docs/content-expansion.md) | 상점·퀘스트·거래·보스 규칙과 서버가 거절하는 경우 | `DBWorkerServer/EconomyRepository.cs`, `QuestRepository.cs` |
| 17 | [기획 데이터 파이프라인](docs/data-pipeline.md) | CSV·JSON 기획 자료를 검사하고 DB에 반영하는 흐름 | `tools/DataPipeline/`, `data/` |

### 5단계 — 보안·확장·운영

| 순서 | 문서 | 이 문서로 이해하는 것 | 함께 열어 볼 코드 |
| --- | --- | --- | --- |
| 18 | [보안](docs/security.md) | 신뢰 경계, 암호화 링크, 쌍별 내부 키, 치팅 탐지, 남은 위험 | `SharedProtocol/ClientLinkSecurity.cs`, `InternalKeyRing.cs` |
| 19 | [확장](docs/scale-out.md) | 채널·인스턴스, 서비스 디스커버리, 읽기 복제, 접속 대기열 | `SharedDiscovery/` |
| 20 | [캐릭터 단위 샤딩 — 범위](docs/character-sharding-scope.md) | 월드 샤드 다음의 벽과 착수 전 범위 정의 | — |
| 21 | [관측](docs/observability.md) | 구조화 로그·메트릭·추적·헬스체크로 장애를 찾는 순서 | `SharedObservability/` |
| 22 | [운영 런북](docs/operations-runbook.md) | 배포·정상 종료·마이그레이션·백업 복구·키 회전 절차 | `SharedObservability/ServiceDrain.cs`, `tools/deploy/` |
| 23 | [게임 로그](docs/game-log.md) | 게임 이벤트를 별도 Log DB에 비동기로 쌓는 구조 | `SharedObservability/GameLogClient.cs`, `DBWorkerServer/GameLogWriter.cs` |
| 24 | [성능 기준선](docs/performance-baseline.md) | 봇 부하로 잰 수치와 병목 분석 | `tests/LoadClient/` |

### 6단계 — 되돌아보기

| 순서 | 문서 | 이 문서로 이해하는 것 |
| --- | --- | --- |
| 25 | [겪은 실패와 그 원인](docs/lessons-learned.md) | 만들면서 틀렸던 설계와 그 원인. 코드만 봐서는 "왜 이렇게까지 하는가"가 안 보이는 부분이 여기서 풀린다 |
| 26 | [상용과의 차이](docs/production-gap.md) | 상용 서비스와 아직 다른 점과 그 이유 |

그 밖에 실행·검증 방법은 [프로젝트 사용 안내](docs/usage.md), 클라이언트 그래픽 제작 규약은 [클라이언트 어셋 제작 규약과 현황](docs/client-asset-production.md), 서버별 설정은 각 프로젝트의 README에 있다.

## 현재 구현된 기능

### 계정과 접속

- 계정 생성과 로그인, Redis 기반 인증 세션을 제공한다.
- 월드 목록을 조회하고 월드별 캐릭터 데이터를 격리한다.
- 일회용 `enterFieldToken`을 발급하고 여러 Gateway가 동시에 소비해도 하나만 성공하게 처리한다.
- 중복 입장 방지, 인증 시간 제한, 정상 퇴장과 서버 측 세션 정리를 지원한다.
- 클라이언트 ↔ Gateway TCP를 ECDHE(P-256) + AES-256-GCM으로 암호화한다. 서버 인증은 인증서 지문 고정이고, 지문을 설정한 클라이언트는 평문으로 강등되지 않는다.
- 접속 대기열의 순번을 서버가 밀어 준다(Server-Sent Events). 클라이언트는 되묻지 않는다.
- Gateway를 내려도 입장이 다른 Gateway로 넘어간다. 재개 토큰만 있으면 로그인도 재입장도 없이 이어진다.

### 캐릭터와 장비

- 캐릭터 목록·생성·삭제와 서버 검증 기본 외형을 제공한다.
- 남성·여성 체형과 전사·마법사·궁수 직업을 안정적인 서버 코드로 저장하고 전 구간에 전달한다.
- 신규 캐릭터에게 모자·상의·하의·방패·무기·장신구·보석 일곱 슬롯의 테스트 장비 21종과 직업별 기본 장비를 지급한다.
- 서버 인벤토리 조회, 장착·해제, 아이템 소유권·슬롯·레벨·version 검증을 지원한다.
- 장비 명령은 `CommandId`로 멱등 처리하며, 재접속 뒤에도 저장된 장비와 외형을 복원한다.
- 같은 맵의 다른 클라이언트에 변경된 캐릭터 외형을 즉시 전파한다.

### 월드와 NPC

- Gateway가 현재 `MapId`와 route epoch에 따라 담당 FieldServer로 패킷을 전달한다.
- FieldServer가 50ms 고정 틱에서 입력 순서·빈도, 이동 속도, 대각선 이동과 충돌을 검증한다.
- Map 1은 100x64 타일(6400x4096), Map 2는 64x48 타일(4096x3072)이며 마을·호수·강·숲·밭·훈련장으로 구성한다.
- 맵 지형과 오브젝트 배치의 원본은 `data/maps/*.json` 파일이며, 클라이언트·Field·NPC가 같은 자료로 충돌을 판정한다. `MapDataVersion`은 파일 내용 해시라 자료를 고치면 반드시 달라진다.
- Map 1과 Map 2 사이의 prepare·commit·cancel·activate 전이와 위치 저장·재입장을 지원한다.
- 활성 맵의 NPC는 그 맵을 맡은 FieldServer가 소유한다. 이동·HP·사망·리스폰·반격이 모두 50ms 틱 안에서 끝나 공격 한 번에 서버 간 왕복이 없다.
- NPCServer는 맵 단위 owner lease를 유지하며 Field가 맡지 않은 맵의 순찰과 위치 저장만 담당한다.
- 같은 맵을 여러 채널로 나눠 띄운다. 게임 안에서 채널을 바꿀 수 있고, 인스턴스 맵의 자리는 마지막 한 명이 나갈 때 반납된다.
- 서비스 등록소를 여러 Redis에 함께 쓴다. 한 대가 죽어도 새 Gateway가 라우트를 배우고 증설이 멈추지 않는다.

### 전투와 성장

- 최대 HP·공격·방어·이동 속도·사거리·공격 쿨다운은 Master DB `ClassStat` 표에서, NPC의 HP·공격·보상·리스폰은 `NpcType` 표에서 온다. DB 값을 바꾸고 서버를 다시 시작하면 밸런스가 바뀐다.
- 최종 능력치는 직업·레벨 기본값 + 장착 장비 합계이며 dirty 플래그로 필요할 때만 다시 계산한다. 피해는 `max(1, 공격 - 방어)` 하나로 통일하고 클라이언트가 보낸 피해량은 쓰지 않는다.
- HP가 0이 되면 사망 상태가 되어 입력이 막히고 그 즉시 저장된다. 부활은 대기 시간이 지난 뒤 클라이언트 요청으로 처리한다.
- NPC를 처치하면 경험치·레벨·골드·드롭이 DBWorker의 한 트랜잭션으로 반영된다. 처치마다 정해지는 멱등 키를 써서 같은 처치의 보상이 두 번 들어가지 않는다.
- 인벤토리에는 칸 상한과 스택 수량이 있고, 가득 찬 상태의 드롭은 버려지며 그 사실을 클라이언트에 알린다.
- 자세한 내용은 [전투와 성장 시스템](docs/combat-system.md)에 있다.

### 스킬과 버프

- 스킬 정의는 Master DB의 `Skill` 표가 원본이다. 값을 바꾸면 다른 스킬이 되고 행을 추가하면 새 스킬이 생긴다.
- 피해·회복·버프 세 가지 처리 방식과 공격력·이동 속도·방어 버프를 제공하며 직업과 요구 레벨로 사용 가능 여부를 가린다.
- FieldServer가 쿨다운·사거리·대상·직업과 **습득 여부**를 검증하고 버프 지속 시간과 만료를 tick에서 처리한다. 스킬은 캐릭터 생성과 레벨업 시점에 습득하며 `CharacterSkill` 표에 남는다.
- 버프는 snapshot으로 같은 맵의 클라이언트에 전달하고, TestClient는 스킬 창과 쿨다운·버프 잔여 시간을 표시한다.

### MMO 콘텐츠

- 전체·맵·귓속말 채팅을 제공한다. 서버 간 전달은 Redis Pub/Sub 메시지 버스를 지나며 금칙어 필터와 채팅 전용 유입 제한이 붙는다.
- 파티 초대·수락·탈퇴·추방·해산과 파티원 상태 공유, 같은 필드·시야 안 멤버의 경험치 분배를 제공한다. 파티 상태는 Redis가 소유해 여러 Gateway·Field에 흩어진 멤버를 다룬다.
- 친구 추가·삭제와 길드 생성·가입·탈퇴·추방을 제공한다. 원본은 Game DB이므로 재시작 뒤에도 남고, 접속 여부만 조회 시점에 Redis에서 붙인다.
- 상점 구매·판매, 오프라인 보상용 우편, 2단계 확인 방식의 대면 거래를 제공한다. 거래 확정은 단일 트랜잭션 + 멱등 처리라 아이템이 복사되지 않는다.
- 퀘스트 수락·진행도·완료·보상을 제공한다. 진행도는 기존 처치 보상 트랜잭션에 얹어 갱신한다.
- 레벨·처치 수 랭킹을 Redis Sorted Set으로 제공한다. 실시간 순위와 주기 스냅샷을 함께 둔다.
- 기획 자료(아이템·NPC·스킬·퀘스트·배치·맵)는 CSV·JSON 파일이 원본이고, 검증 도구가 참조 무결성과 통행 가능 여부를 검사한 뒤 DB에 반영한다.

### 운영

- 정상 종료(drain)를 제공한다. readiness를 먼저 내리고, 신규 입장을 거절하고, 접속자를 저장한 뒤 종료한다. Gateway를 먼저 내리는 순서를 배포 스크립트가 지킨다.
- 배포 산출물 생성·마이그레이션·기동·종료 스크립트를 제공하며 프로세스 토폴로지는 `tools/deploy/deployment.json` 한 곳에 있다. 설정은 환경변수로만 주입한다.
- 3-provider 마이그레이션 도구를 제공한다. 논리 DB(account/master/game/log)마다 사다리가 따로 있고, 적용 이력과 체크섬을 저장하며 롤백 스크립트가 짝지어져 있다.
- 백업·복구 스크립트와 복구 훈련 도구를 제공한다. 훈련은 실제로 DB를 손상시키고 되돌린 뒤 행 수로 판정한다.
- 점검·공지·강제 종료·계정 정지·GM 조회·아이템 지급 운영 API를 제공하며 성공·실패 모두 감사 로그로 남는다.
- 치팅 탐지에 조치 경로가 있다. 관찰(Field) → 검토 목록(`/ops/anomaly`) → 제재(사람의 결정)로 이어지고, 자동 제재는 하지 않는다.
- 고객 지원 도구로 아이템 복구와 캐릭터 이관을 제공한다. 복구는 게임 로그의 "잃음" 기록이 근거이고, 이관은 접속 중이면 거절된다.
- 증설·축소를 판단하는 쪽이 있다. 채널 점유율을 보고 늘릴지 줄일지 정해 `/ops/scaling`으로 내보내며, 실행은 오케스트레이터(로컬은 `tools/ops/Invoke-AutoScale.ps1`)가 한다.
- 내부 키가 쌍마다 다르고 무중단으로 회전한다. 받는 쪽이 겹침 기간에 두 키를 함께 받아들인다.
- 게임 로그를 별도 Log DB에 비동기 배치로 적재한다. 접속·레벨업·아이템·재화·처치·스킬·사망 7종이다.
- 컨테이너(Docker)는 쓰지 않는다. 배포 경로는 `tools/deploy/*`의 PowerShell 절차 하나이며 실제로 수행해 검증했다.

### 데이터와 안정성

- 개발 기본 DB는 SQLite이며 MySQL 8과 PostgreSQL에도 동일한 관계형 스키마와 계약을 제공한다.
- CharacterInfoServer가 월드별 DBWorker를 원본으로 사용하고 Redis 캐시를 관리한다.
- 캐릭터 runtime은 owner·epoch·lease와 낙관적 version으로 단일 writer를 보장한다.
- 캐릭터 생성·삭제·runtime 저장·장비 변경에는 트랜잭션, 재시도와 멱등 영수증을 적용하고 NPC 상태는 version 기반 batch 트랜잭션으로 저장한다.
- SQLite·MySQL·PostgreSQL에 같은 migration 사다리를 제공하며, 체형·직업·일곱 장비 슬롯을 포함한 현재 스키마까지 순서대로 올리고 내릴 수 있다.

### TestClient와 자동 검증

- MonoGame TestClient에서 계정·월드·캐릭터 선택, 체형·직업 생성, 필드 이동과 온라인 장비 UI를 실행할 수 있다.
- 필드는 지형 무늬와 나무·집·우물 같은 오브젝트를 그리고, 발치 순서로 정렬해 캐릭터가 오브젝트 뒤로 지나간다.
- 미니맵으로 넓은 맵의 전체 지형과 카메라 범위, 다른 캐릭터·NPC 위치를 확인할 수 있다.
- 스킬 창에서 1~9 키로 스킬을 사용하고 쿨다운과 버프 잔여 시간을 확인한다.
- 캐릭터별 체형·직업·장비 레이어를 렌더링하고 원격 사용자의 외형 변경을 반영한다.
- 서버 없이 일곱 장비 슬롯의 그래픽과 로컬 저장·복원을 확인하는 ClientOnly 모드를 제공한다.
- [그래픽 리소스 갤러리](gallery.html)에서 모든 SVG·PNG와 애니메이션을 타일로 보고 이름·분류·형식으로 필터링할 수 있다. 파일을 직접 열거나 `node TestClient/tools/AssetGen/serve-gallery.mjs`로 로컬 서버를 실행한다.
- SQLite·MySQL·PostgreSQL 공통 DB 계약 검사와 15개 로컬 프로세스 종단 검사를 제공한다.

## 현재 범위의 경계

전투와 성장 루프는 닫혔지만 폭이 좁다. NPC는 선공·추적하지 않고 맞았을 때만 반격하며, 드롭은 마지막 타격을 넣은 한 명이 전부 가져간다(파티 기여도 없음). 크리티컬·명중·회피·속성 저항은 없고 공격과 방어 두 축만 쓴다. 활성 맵 NPC의 위치·HP와 플레이어의 버프·스킬 쿨다운은 저장하지 않아 재시작·재접속 뒤 초기화된다. 그렇게 정한 이유는 [전투와 성장 시스템](docs/combat-system.md)에 남겼다.

관심 영역(AOI) 기반 delta 동기화와 세션 재개, 채팅·파티·친구·길드·상점·우편·거래·퀘스트·랭킹, 채널·인스턴스 던전, 서비스 디스커버리와 동적 라우팅, 읽기 복제, 접속 대기열은 구현되어 있다.

검증은 xUnit 단위 테스트, 콘솔 실행형 DB 계약 검사, 로컬 종단 검사와 헤드리스 봇 부하 클라이언트로 한다. 구조화 로그·메트릭·추적·헬스체크는 `SharedObservability`에 있고 CI 파이프라인은 의도적으로 두지 않았다. **클라이언트 ↔ Gateway 구간은 ECDHE + AES-GCM, Login 구간은 HTTPS와 인증서 지문 고정으로 암호화한다.** 컨테이너(Docker)는 쓰지 않는다. Prometheus·Grafana·Jaeger 설정 파일은 있지만 대시보드 표시는 실행 검증하지 않았다.

**캐릭터 단위 샤딩은 없다.** 월드가 샤드 키이고, 그 다음 벽을 넘는 범위는 [캐릭터 단위 샤딩 — 범위](docs/character-sharding-scope.md)에 정리해 두었다.


## 기술 스택

- .NET 10, C#, ASP.NET Core Web API다.
- 공개 게임 TCP는 [SuperSocketLite2](https://www.nuget.org/packages/SuperSocketLite2)(NuGet)와 MemoryPack 프로토콜을 사용한다.
- Redis는 인증 토큰과 캐릭터 캐시, 파티 상태와 랭킹, 서버 간 메시지 버스(Pub/Sub)에 사용한다.
- SQLite를 로컬 개발에 사용하며 MySQL 8·PostgreSQL 공통 계약을 검증한다.

## 서버와 클라이언트 빌드·실행

아래 명령은 저장소 루트에서 실행한다. 서버는 .NET 10 SDK와 Redis가 필요하고, TestClient는 Windows 전용이다. 이 절에서는 `dotnet run`을 사용하지 않으며 먼저 빌드한 DLL 또는 실행 파일만 시작한다.

### 개발 공통 빌드

서버·공용 라이브러리·DB 도구를 빌드한 뒤 Windows용 TestClient를 별도로 빌드한다. `MMORPG.slnx`에는 Linux에서도 서버를 빌드할 수 있도록 Windows 전용 TestClient가 제외되어 있다.

```powershell
dotnet restore MMORPG.slnx
dotnet build MMORPG.slnx -c Debug --no-restore

dotnet restore TestClient/TestClient.csproj
dotnet build TestClient/TestClient.csproj -c Debug --no-restore
```

#### 개발 A — SQLite로 간단히 실행

Redis를 먼저 실행한 다음 아래 명령을 사용한다. `Start-Servers.ps1`은 빌드된 DLL로 SQLite DB 초기화와 15개 로컬 서버 프로세스 기동을 수행한다. `-SkipChecks`는 위에서 이미 빌드했다는 전제이며, 제거하면 기동 전에 로컬 검증도 수행한다.

```powershell
$env:MMORPG_REDIS = "127.0.0.1:6379"
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")

./tools/local/Start-Servers.ps1 -SkipChecks
& ./TestClient/bin/Debug/TestClient.exe
```

SQLite 파일은 `.local-data/sqlite`에 생성되고 서버 로그는 `.local-data/server-logs`에 기록된다. 종료할 때는 다른 `dotnet` 프로세스에 영향을 주지 않는 전용 종료 스크립트를 사용한다.

```powershell
./tools/local/Stop-Servers.ps1
```

월드 1만 빠르게 확인하려면 전체 기동 명령 대신 `./tools/local/Start-MinimalServers.ps1 -SkipChecks`를 사용한다.

#### 개발 B — MySQL 8로 실제 DB를 사용해 실행

아래 예시는 MySQL에 `mmorpg_account`, `mmorpg_master`, `mmorpg_game_world_1`, `mmorpg_game_world_2`, `mmorpg_log` 데이터베이스와 권한이 제한된 개발 계정이 이미 생성되어 있다고 가정한다. 비밀번호는 README나 설정 파일에 넣지 않고 환경변수로 전달한다.

```powershell
$env:MMORPG_DB_PASSWORD = "개발 환경의 MySQL 비밀번호"
$dbPrefix = "Server=127.0.0.1;Port=3306;User ID=mmorpg;Password=$($env:MMORPG_DB_PASSWORD);SslMode=None;"
$accountDb = $dbPrefix + "Database=mmorpg_account;"
$masterDb = $dbPrefix + "Database=mmorpg_master;"
$gameDb = $dbPrefix + "Database=mmorpg_game_world_1;"
$gameDb2 = $dbPrefix + "Database=mmorpg_game_world_2;"
$logDb = $dbPrefix + "Database=mmorpg_log;"

$migrator = "./tools/DatabaseMigrator/bin/Debug/net10.0/DatabaseMigrator.dll"
dotnet $migrator --provider MySql --database account --connection $accountDb --up
dotnet $migrator --provider MySql --database master  --connection $masterDb  --up
dotnet $migrator --provider MySql --database game    --connection $gameDb    --up
dotnet $migrator --provider MySql --database game    --connection $gameDb2   --up
dotnet $migrator --provider MySql --database log     --connection $logDb     --up

$pipeline = "./tools/DataPipeline/bin/Debug/net10.0/DataPipeline.dll"
dotnet $pipeline --import --provider MySql --connection-master $masterDb --connection-world-1 $gameDb --connection-world-2 $gameDb2
```

`data/master/world.csv`에 월드 1·2가 있으므로 파이프라인은 월드마다 `--connection-world-N`을 요구한다. 월드 2를 쓰지 않으려면 `world.csv`에서 2행을 지운다.

마이그레이션과 기획 데이터 반영이 끝나면 같은 PowerShell 세션에서 provider와 논리 DB별 연결 문자열을 주입하고 월드 1 최소 토폴로지를 시작한다. `-SkipDatabaseInitialization`은 MySQL 실행에서 불필요한 SQLite 초기화를 생략한다.

```powershell
$env:RelationalDatabase__Provider = "MySql"
$env:RelationalDatabase__Connections__Account = $accountDb
$env:RelationalDatabase__Connections__Master = $masterDb
$env:RelationalDatabase__Connections__Game = $gameDb
$env:RelationalDatabase__Connections__Log = $logDb
$env:MMORPG_REDIS = "127.0.0.1:6379"
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")

./tools/local/Start-MinimalServers.ps1 -SkipChecks -SkipDatabaseInitialization
& ./TestClient/bin/Debug/TestClient.exe
```

개발용 MySQL 연결의 `SslMode=None`은 로컬 머신 예시일 뿐이다. 원격 DB에서는 서버 인증서를 검증하는 TLS 연결 문자열을 사용해야 한다. PostgreSQL도 같은 계약을 지원하며 provider를 `PostgreSql`로 바꾸는 상세 절차는 [프로젝트 사용 안내](docs/usage.md)의 관계형 DB 전환 절을 따른다.

### 라이브 — framework-dependent 단일 파일 빌드

이 절은 `tools/deploy/*`(`Publish-Servers.ps1`로 `artifacts/publish`를 만들고 `Start-Deployment.ps1`로 띄우는 절차)와 **별개의 수동 배포 형식**이다. 산출물이 `artifacts/single-file/<rid>/<서버>`의 실행 파일이므로 `Start-Deployment.ps1`로는 기동하지 않는다. Windows 서비스나 systemd 같은 프로세스 관리자를 직접 구성할 때 참고한다.

타깃 머신에 .NET 10이 설치되어 있다는 전제이므로 `--self-contained false`를 사용한다. 서버 머신에는 ASP.NET Core Runtime 10이 필요하고, Windows TestClient 머신에는 .NET Desktop Runtime 10이 필요하다. 여기서 단일 파일은 **서비스 프로세스 하나당 실행 파일 하나**라는 뜻이며 인증서, 비밀 값, `data/maps`와 데이터베이스는 실행 파일 밖에서 운영한다.

#### Windows x64 서버와 클라이언트

```powershell
$serverProjects = @(
    "LoginServer",
    "CharacterInfoServer",
    "DBWorkerServer",
    "FieldServer",
    "GatewayServer",
    "NPCServer"
)

foreach ($name in $serverProjects) {
    dotnet publish "./$name/$name.csproj" -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:IncludeAllContentForSelfExtract=true `
        -p:DebugType=None -p:DebugSymbols=false `
        -o "./artifacts/single-file/win-x64/$name"
}

dotnet publish ./TestClient/TestClient.csproj -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:IncludeAllContentForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o ./artifacts/single-file/win-x64/TestClient

Copy-Item ./data ./artifacts/single-file/win-x64/data -Recurse -Force
```

환경변수와 인증서를 먼저 주입한 뒤 각 서버 실행 파일을 Windows 서비스 또는 프로세스 관리자로 시작한다. 콘솔에서 직접 확인하는 실행 형식은 다음과 같다.

```powershell
$env:MMORPG_MAP_DIR = "C:\mmorpg\data\maps"
& C:\mmorpg\servers\LoginServer\LoginServer.exe
& C:\mmorpg\client\TestClient.exe
```

실제 배포에서는 위 두 프로세스를 같은 콘솔에서 차례로 실행하지 않는다. Login·CharacterInfo·DBWorker·Field·Gateway·NPC를 각각 별도 서비스로 기동하고, 월드·맵·채널별 인스턴스에는 고유한 `ServiceIdentity`, URL과 TCP 포트를 환경변수로 준다.

#### Linux x64 서버

서버 프로젝트는 Linux 단일 파일로 교차 publish할 수 있다. TestClient는 `net10.0-windows`, WinForms와 MonoGame WindowsDX를 사용하므로 Linux 빌드·실행 대상이 아니다.

```powershell
$serverProjects = @(
    "LoginServer",
    "CharacterInfoServer",
    "DBWorkerServer",
    "FieldServer",
    "GatewayServer",
    "NPCServer"
)

foreach ($name in $serverProjects) {
    dotnet publish "./$name/$name.csproj" -c Release -r linux-x64 --self-contained false `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:IncludeAllContentForSelfExtract=true `
        -p:DebugType=None -p:DebugSymbols=false `
        -o "./artifacts/single-file/linux-x64/$name"
}

Copy-Item ./data ./artifacts/single-file/linux-x64/data -Recurse -Force
```

Linux 서버에서는 실행 권한을 부여하고 systemd 같은 프로세스 관리자로 각 인스턴스를 실행한다.

```bash
chmod +x /opt/mmorpg/servers/*/*Server
export MMORPG_MAP_DIR=/opt/mmorpg/data/maps
/opt/mmorpg/servers/LoginServer/LoginServer
```

라이브 DB는 서버 시작 전에 마이그레이션과 기획 데이터 반영을 완료해야 한다. 비밀 값, provider 연결 문자열, 인증서, 서비스별 주소와 내부 키 목록은 환경변수나 비밀 저장소로 주입하며 필요한 이름은 [`tools/deploy/deployment.json`](tools/deploy/deployment.json)을 기준으로 삼는다. 기동 순서, readiness 확인과 drain 종료는 [운영 런북](docs/operations-runbook.md)을 따른다.

## 기여와 문의

학습 자료로 공개한 저장소다. 잘못된 설명, 버그를 발견하면 이슈로 알려 주면 고맙겠다. 보안 문제는 공개 이슈에 적지 말고 [SECURITY.md](SECURITY.md)의 방법(GitHub Security 탭의 비공개 제보)으로 알려 주기 바란다.

`AGENTS.md`는 이 프로젝트를 AI 코딩 도구와 함께 만들 때 쓴 작업 원칙(YAGNI·KISS·의도를 드러내는 이름 등)이다. 사람이 코드를 고칠 때도 같은 원칙을 따른다.

## 라이선스

[MIT 라이선스](LICENSE)로 공개한다. 외부 라이브러리는 모두 NuGet 패키지로 받으며(버전은 `Directory.Packages.props` 한 곳에서 관리) 각 패키지의 라이선스를 따른다. TestClient는 한글 표시에 Windows 시스템 폰트 "맑은 고딕"을 쓰며 폰트 파일은 저장소에 들어 있지 않다.

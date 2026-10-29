# 3장 서버 전체 구조

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 이 책 전체의 **지도**다. 서버가 여섯 종류이고, 누가 바깥에서 닿을 수 있고, 누가 무엇의 원본을 쥐고, 요청 하나가 어느 서버를 어떤 길로 지나가는지를 한 번에 본다. 코드는 뒤 장들이 파고들 터이니, 여기서는 "지금 내가 어디를 읽고 있는가"를 잃어버리지 않게 해 주는 그림과 사실만 모은다. 모든 숫자(포트, 프로세스 수, 키 이름)는 스크립트와 코드에서 읽었고, 서버를 직접 띄워 확인한 것은 그렇다고 표시했다.

**먼저 알고 오면 좋은 것**: 클라이언트와 서버가 무엇인지, TCP와 HTTP가 무엇인지, "프로세스"와 "포트"라는 말. [1장](ch01-welcome.md)이 폴더 지도와 서버 여섯 종을 한 줄씩 소개했고 [2장](ch02-server-basics.md)이 서버 권위와 틱 같은 기본 개념을 다뤘다. 이 장은 그 위에서 서버 전체가 어떻게 이어지는지를 보여 준다. 모르는 말이 나오면 [용어집](../appendix/a-glossary.md)을 먼저 펴도 좋다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 서버 6종이 각각 무엇을 맡고 무엇을 **하지 않는지**, 어느 것이 공개 진입점이고 어느 것이 내부 서비스인지.
2. 로컬에서 `Start-Servers.ps1`이 띄우는 15개 프로세스가 왜 15개인지, 포트가 어떻게 나뉘는지.
3. 데이터(DB, Redis, 서버 메모리)의 **원본이 누구 손에 있는지**, 그리고 요청 세 가지(입장, 이동, 몬스터 처치)가 어느 서버를 어떤 수단으로 지나는지.
4. 한 서버가 죽으면 어디까지 영향이 번지는지, 이 구조에서 가장 약한 고리가 어디인지.

---

## 3.1 이 장에서 풀 문제

온라인 게임 서버를 처음 열어 보면 가장 먼저 부딪히는 것은 코드가 아니라 **개수**다. 서버라고 해서 프로그램 하나인 줄 알았는데 폴더가 여섯이고, 실행하면 프로세스가 열다섯 개 뜬다. 그러면 이런 질문이 차례로 생긴다.

- **바깥에서 닿을 수 있는 서버는 어느 것인가?** 클라이언트가 아무 서버나 두드릴 수 있다면 공격할 면이 서버 수만큼 늘어난다.
- **캐릭터의 골드와 위치는 누구 것인가?** 같은 값이 DB에도 있고 Redis에도 있고 게임 서버 메모리에도 있다면, 셋이 다를 때 무엇을 믿을지 정해 두지 않으면 아이템이 복제되거나 사라진다.
- **버튼 하나를 누르면 서버 몇 대가 일하는가?** 로그인 한 번과 이동 한 걸음과 몬스터 한 마리 처치는 서로 다른 길을 지난다. 길을 모르면 느릴 때 어디를 볼지 모른다.
- **왜 하나로 만들지 않았는가?** 프로세스를 나누면 호출이 네트워크를 건너고, 호출은 실패하고, 실패하면 일관성이 깨질 수 있다. 그 값을 치르고도 나눈 이유가 있어야 한다.
- **하나가 죽으면 어떻게 되는가?** 상용 서버의 품질은 정상 경로가 아니라 이 질문에서 갈린다.

이 장은 이 다섯 질문에 **지도 수준**으로 답한다. 깊이 파고드는 일은 뒤 장이 한다. 이 장의 모든 그림과 표에는 "더 알고 싶으면 N장"이 달려 있고, 그 연결이 이 장의 본체다. 지도를 먼저 가진 독자는 4~35장을 어느 순서로 읽어도 길을 잃지 않는다.

> **이 장의 위치**: 1부(시작하기)의 마지막 장이다. 1장이 프로젝트를 둘러보고 2장이 온라인 게임 서버의 기본 개념을 다지면, 3장이 "이 프로젝트의 서버는 이렇게 생겼다"를 보여 준다. 4장부터는 지도의 한 칸씩을 코드로 들어간다.

---

## 3.2 큰 그림

### 3.2.1 한 장으로 보는 전체 구성

![서버 6종과 Redis, 관계형 DB의 전체 구성도. 공개 진입점은 Login과 Gateway이고 내부 서비스는 CharacterInfo, Field, NPC, DBWorker다](../images/ch03-overview.svg)

그림을 읽는 순서는 이렇다.

1. **맨 위 클라이언트**는 두 곳에만 말을 건다. 계정·월드·캐릭터 같은 "요청하고 답을 받는" 일은 **LoginServer**(HTTPS)에, 접속한 뒤 이동·전투처럼 "끊기지 않고 이어지는" 일은 **GatewayServer**(TCP)에 한다. 초록색 두 상자가 이 서버의 **공개 진입점의 전부**다.
2. **LoginServer**는 계정 DB와 Redis(로그인 토큰, 입장 티켓)를 직접 만진다. 캐릭터에 관한 일은 **CharacterInfoServer**에 HTTP로 부탁한다.
3. **GatewayServer**는 입장 티켓을 Redis에서 소비하고, 접속자가 서 있는 맵을 맡은 **FieldServer**에 패킷을 중계한다. Gateway와 Field 사이는 HTTP(입장·갱신·전이)와 TCP 링크(이동·시야)가 함께 있다.
4. **FieldServer**가 게임 세계다. 50ms마다 틱을 돌리며 이동·전투를 판정한다. 저장하고 싶은 것이 생기면 **DBWorkerServer**에 HTTP로 맡긴다.
5. **DBWorkerServer**는 월드마다 하나이고, 월드의 Game DB를 읽고 쓰는 **유일한 서버**다. Field도 Gateway도 NPCServer도 CharacterInfoServer도 DB를 직접 열지 않는다.
6. **NPCServer**는 Field가 없는 맵의 NPC만 맡는다. 기본 구성에서는 그런 맵이 없어 일하지 않는다(3.3절, 17장).
7. **Redis**는 순간 상태(토큰, 티켓, 계정 lease, 파티, 랭킹)와 **서비스 등록소**(누가 살아 있고 주소가 어디인지)를 맡는다. Field, NPC, DBWorker는 Redis를 등록소로만 쓴다.
8. **DB**는 논리적으로 네 종류(Account, Master, Game, Log)다. 로컬에서는 SQLite 파일이고 운영에서는 MySQL 8을 기대한다(30장).

한 가지를 먼저 못 박아 둔다. 그림의 화살표는 **누가 누구를 부르는가**이지 데이터 흐름의 방향이 아니다. Login이 Redis에 화살표를 그리면 "Login이 Redis를 호출한다"는 뜻이다. 그리고 이 그림에 **없는 화살표**도 정보다. Field와 NPCServer 사이에는 선이 없다. 둘은 서로를 부르지 않는다(17장). Login과 Gateway 사이에도 직접 선이 없다. 운영 명령처럼 Login이 Gateway에 닿아야 하는 일은 Redis의 Pub/Sub를 건넌다.

### 3.2.2 새로 나오는 말

| 말 | 뜻 | 더 알고 싶으면 |
| --- | --- | --- |
| **월드** (World) | 서로 독립된 게임 서버 묶음 하나. 월드마다 DBWorker·Field·NPC·Gateway와 Game DB가 따로 있어 월드끼리 데이터가 섞이지 않는다 | [8장](../part3-entry/ch08-world-character.md), [31장](../part7-operations/ch31-scale-out.md) |
| **맵** (Map) | 마을, 훈련장 같은 지형 하나. 이 저장소에는 `data/maps`에 4개가 있다 | [14장](../part4-field/ch14-map-movement.md) |
| **채널** (Channel) | 같은 맵을 맡은 Field **복제본**의 번호. 한 맵에 몰리는 인원을 나눠 받는다 | [31장](../part7-operations/ch31-scale-out.md) |
| **공개 진입점** | 바깥(클라이언트)에서 닿을 수 있는 서버. 여기서는 Login(HTTP)과 Gateway(TCP) | [34장](../part7-operations/ch34-security-cheat.md) |
| **내부 서비스** | 서버끼리만 부르는 서버. 호출자는 역할과 내부 키로 자기를 밝혀야 한다 | [34장](../part7-operations/ch34-security-cheat.md) |
| **서비스 등록소** | Redis에 서버가 "나 여기 있다"를 15초짜리 키로 올려 두는 장부. 주소를 설정 파일에 적지 않아도 서로를 찾는다 | 3.10절, [31장](../part7-operations/ch31-scale-out.md) |
| **lease** | "지금 이것은 내가 쓴다"는 시한부 표시. 도서관 대출처럼 반납을 잊어도 기간이 지나면 다시 빌릴 수 있다 | [9장](../part3-entry/ch09-redis-ticket.md), [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md) |
| **writer lease** | 캐릭터 저장 상태를 고칠 수 있는 Field의 시한부 권리. 한 캐릭터에 쓰는 쪽을 하나로 만든다 | [10장](../part3-entry/ch10-gateway-field-entry.md), [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md) |
| **틱** (tick) | Field가 세계를 한 걸음 진행시키는 고정 간격(50ms) | [12장](../part4-field/ch12-tick-loop.md) |

### 3.2.3 서버 6종, 한 줄씩

| 서버 | 한 줄 역할 | 바깥에서 닿나 | 기본 포트(로컬) | 상태를 쥐나 | 늘리는 단위 |
| --- | --- | --- | --- | --- | --- |
| **LoginServer** | 계정·월드·캐릭터 API와 입장 티켓 발급 | 예 (HTTPS) | 25211 | Account DB·Redis 토큰 | 대수(상태 없음에 가깝다) |
| **CharacterInfoServer** | 캐릭터 목록 캐시와 월드별 DBWorker 연결 | 아니오 | 25212 | 없음(캐시는 Redis) | 대수 |
| **DBWorkerServer** | 월드의 DB 접근과 트랜잭션 전부 | 아니오 | 25213, 25214 | 없음(DB가 원본) | **월드마다 하나** |
| **FieldServer** | 50ms 틱의 게임 세계, 이동·전투·AOI | 아니오(링크는 Gateway만) | 관리 25218~, 링크 25219~ | **접속 캐릭터의 살아 있는 상태** | **(맵, 채널)마다** |
| **GatewayServer** | 공개 TCP, 티켓 소비, 세션, Field로 중계 | 예 (TCP) | 25215~25217 (운영 HTTP는 +1000) | 세션·입장 기록 | 월드마다 N대 |
| **NPCServer** | Field가 없는 맵의 NPC 순찰과 저장 | 아니오 | 25230, 25231 | 맡은 맵의 NPC 사본 | 맵 단위 lease |

포트와 "기본" 값은 서버마다 `appsettings.json`과 `tools/local/Start-Servers.ps1`에서 읽었다. 운영 HTTP 포트가 Gateway에만 따로 있는 것은 Gateway가 웹 서버가 아니기 때문이다. Gateway는 `/health`, `/metrics`, 종료 명령을 열 작은 HTTP 리스너를 TCP 포트에 1000을 더한 곳에 따로 연다(`GatewayServer/GatewayOptions.cs:119`의 `AdminPort => Port + 1000`).

### 3.2.4 공개 진입점과 내부 서비스

"공개"의 뜻은 단순하다. **서버를 운영하는 쪽이 방화벽에서 열어 주는 포트**다. 이 저장소에서 그 포트는 둘이다.

| 진입점 | 프로토콜 | 어떻게 지키나 | 자세히 |
| --- | --- | --- | --- |
| LoginServer 25211 | HTTPS (또는 로컬 HTTP) | 인증서 지문 고정, 인증 전 경로에 분당 한도, 입력 길이 한도 | [7장](../part3-entry/ch07-login-account.md), [34장](../part7-operations/ch34-security-cheat.md) |
| GatewayServer 25215~ | TCP | 접속 직후 ECDHE 손교환과 AES-GCM 봉인, 10초 안에 로그인 못 하면 끊음, 세션별 속도 제한 | [5장](../part2-network/ch05-connection-crypto.md), [10장](../part3-entry/ch10-gateway-field-entry.md), [34장](../part7-operations/ch34-security-cheat.md) |

나머지 서버의 HTTP 엔드포인트는 모두 **내부 전용**이다. 호출자는 `X-Internal-Caller` 헤더로 역할을, `X-Internal-Key` 헤더로 그 역할에 배정된 키를 내밀어야 한다. 키는 서버 쌍마다 따로다(Login이 CharacterInfo를 부르는 키와 Field가 DBWorker를 부르는 키가 다르다). 한 곳이 새도 나머지 쌍은 그대로라는 뜻이다([33장](../part7-operations/ch33-deploy-shutdown-backup.md)). 이 구분은 관례가 아니라 코드에서 강제되고, 그 구체적인 모습은 3.8.4절에서 DBWorker의 코드로 본다.

---

## 3.3 로컬 15프로세스 토폴로지

### 3.3.1 왜 열다섯 개인가

`tools/local/Start-Servers.ps1`은 개발 머신 하나에 서버 전체를 띄운다. 서버는 **6종**인데 프로세스는 **15개**다. 같은 프로그램(예: `FieldServer.dll`)을 설정만 달리해 여러 번 띄우기 때문이다.

![로컬 15개 프로세스를 기동 순서 번호와 포트로 보인 토폴로지](../images/ch03-local-topology.svg)

번호는 스크립트가 `Start-ServerProcess`를 부르는 순서다. 앞 서버를 의존성으로 삼는 서버가 뒤에 오도록 짜여 있다. 스크립트의 앞부분은 다음과 같다.

```powershell
    # 준비 확인 주소는 서비스 포트의 /health/ready다. 웹 호스트가 아닌 Gateway만 운영 리스너 포트(Gateway:Port + 1000)를 쓴다.
    Start-ServerProcess "login" "LoginServer/LoginServer.csproj" "LoginServer/bin/Debug/net10.0/LoginServer.dll" "https://127.0.0.1:25211/health/ready"
    Start-ServerProcess "character-info" "CharacterInfoServer/CharacterInfoServer.csproj" "CharacterInfoServer/bin/Debug/net10.0/CharacterInfoServer.dll" "http://127.0.0.1:25212/health/ready"
    Start-ServerProcess "db-worker-world-1" "DBWorkerServer/DBWorkerServer.csproj" "DBWorkerServer/bin/Debug/net10.0/DBWorkerServer.dll" "http://127.0.0.1:25213/health/ready"
    Start-ServerProcess "field-world-1-map-1" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll" "http://127.0.0.1:25218/health/ready" @{
        "Field__ServedMapIds__1" = "3"
        "Field__ServedMapIds__2" = "4"
    }
    # 프로세스별 설정은 스크립트가 아니라 appsettings.Map2.json이 갖는다. 환경 이름만 지정한다.
    Start-ServerProcess "field-world-1-map-2" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll" "http://127.0.0.1:25220/health/ready" @{
        "ASPNETCORE_ENVIRONMENT" = "Map2"
    }
```
*`tools/local/Start-Servers.ps1:189-200`*

- 190~192행의 Login, CharacterInfo, DBWorker는 **월드 1의 이름 그대로** 첫 줄에 있다. 포트는 각 서버 설정(`appsettings.json`, Login은 공통 환경 변수 `ServerAddress`)의 기본 포트 25211, 25212, 25213과 같아 따로 적지 않고, 맨 끝 인자는 준비 확인 주소(`/health/ready`)다.
- 193~196행의 Field는 환경 변수 `Field__ServedMapIds__1`, `__2`로 맡을 맵을 정한다. `appsettings.json`에 `ServedMapIds: [1]`이 있고, 환경 변수가 배열의 1번·2번 칸을 3과 4로 채우므로 이 프로세스는 **맵 1·3·4**를 맡는다(마을 Field가 `data/maps`의 3번 `frostmarsh`와 4번 `ember-cave`도 맡는다).
- 197~200행의 맵 2는 `appsettings.Map2.json`이 맡는다. 프로세스별 설정을 스크립트에 늘어놓지 않고 환경 이름만 `Map2`로 준다.

세어 보면 이렇다.

| 구분 | 프로세스 | 수 | 왜 그 수인가 |
| --- | --- | ---: | --- |
| 공용 | LoginServer, CharacterInfoServer | 2 | 월드와 무관하다. 월드는 요청의 `WorldId`로 가른다 |
| 월드 1 DBWorker | `db-worker-world-1` | 1 | 월드마다 하나 |
| 월드 1 Field | 맵 1·3·4 채널 1·2, 맵 2 채널 1·2 | 4 | (맵 묶음 2개) × (채널 2개) |
| 월드 1 Gateway | `gateway-world-1`, `gateway-world-1-b` | 2 | 둘째는 11장의 Gateway 인계 시험용이다. Login이 클라이언트에 알려 주는 주소는 첫째뿐이다 |
| 월드 1 NPC | `npc-world-1` | 1 | 월드마다 하나 |
| 월드 2 | DBWorker 1, Field 2(맵 묶음 2개), Gateway 1, NPC 1 | 5 | 월드 2는 채널 하나로 작게 띄운다 |
| **합계** | | **15** | 2 + (1+4+2+1) + 5 |

이 15라는 수를 코드로 세는 방법이 있다. `Start-ServerProcess "`로 시작하는 줄을 세면 되는데, 들여쓰기가 4칸인 줄이 **15줄**이고 8칸 들여쓴 줄(채널 3 이상을 `-Map1Channels` 인자만큼 반복해 띄우는 줄)이 하나 더 있다. 기본값 `-Map1Channels 2`에서는 반복문이 한 번도 돌지 않는다. 이 세는 법은 3.14절의 실습 8에서 직접 실행한다.

월드 1의 두 번째 Gateway와 월드 2의 설정은 아래처럼 환경 변수 몇 줄로 만들어진다.

```powershell
    Start-ServerProcess "gateway-world-1" "GatewayServer/GatewayServer.csproj" "GatewayServer/bin/Debug/net10.0/GatewayServer.dll" "http://127.0.0.1:26215/health/ready"
    Start-ServerProcess "gateway-world-1-b" "GatewayServer/GatewayServer.csproj" "GatewayServer/bin/Debug/net10.0/GatewayServer.dll" "http://127.0.0.1:26216/health/ready" @{
        "ServiceIdentity__ServiceId" = "gateway-world-1-b"
        "ServiceIdentity__InstanceName" = "gateway-world-1-b"
        "Gateway__Port" = "25216"
    }
    Start-ServerProcess "npc-world-1" "NPCServer/NPCServer.csproj" "NPCServer/bin/Debug/net10.0/NPCServer.dll" "http://127.0.0.1:25230/health/ready"
    Start-ServerProcess "db-worker-world-2" "DBWorkerServer/DBWorkerServer.csproj" "DBWorkerServer/bin/Debug/net10.0/DBWorkerServer.dll" "http://127.0.0.1:25214/health/ready" @{
        "Urls" = "http://127.0.0.1:25214"
        "ServiceIdentity__ServiceId" = "db-worker-world-2"
        "ServiceIdentity__WorldId" = "2"
        "ServiceIdentity__InstanceName" = "db-worker-world-2"
        "DBWorker__WorldId" = "2"
        "RelationalDatabase__Connections__Game" = "Data Source=game-world-2.db;Mode=ReadWrite;Foreign Keys=True"
    }
```
*`tools/local/Start-Servers.ps1:235-249`*

월드 2의 DBWorker는 `Urls`(포트), 서비스 이름, 월드 번호, **그리고 자기 월드의 Game DB 파일**(`game-world-2.db`)만 바꾼다. 같은 프로그램이 월드 번호 하나로 다른 월드를 맡는다는 것이 월드 샤드의 전부다([31장](../part7-operations/ch31-scale-out.md)).

### 3.3.2 NPCServer 둘은 기본 구성에서 일하지 않는다

15개 중 NPCServer 두 개(10번, 15번)는 **기본 구성에서 맡을 맵이 0개**다. NPCServer는 "Field가 없는 맵"만 맡는데([17장](../part4-field/ch17-npc.md)), 로컬 구성은 Field가 맵 1~4를 전부 맡기 때문이다. 이 서버는 기동 직후 로그 한 줄을 남기고 프로세스만 살아 있다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var owner = $"npc:{Guid.NewGuid():N}";
        var maps = OwnableMaps;
        if (maps.Length == 0)
        {
            // 맡을 맵이 하나도 없다 — 모든 맵을 Field 가 소유한 배치다. 이것은 고장이 아니라 정상이므로
            // readiness 를 내리지 않는다. 다만 "왜 아무 일도 안 하는가"를 로그로 남겨 둔다.
            log.LogInformation("NPC has no map to own; every map is owned by a Field. ActiveMaps={ActiveMaps}",
                string.Join(",", options.ActiveMapIds));
            Status = NpcLoopStatus.Running;
            return;
        }
```
*`NPCServer/Simulation/NpcLoop.cs:47-59`*

이 줄을 3.14절에서 직접 본다. 15개라는 숫자에는 "일하지 않는 프로세스 둘"이 들어 있다는 것을 알아 두면 `Start-Servers.ps1` 출력을 읽을 때 헷갈리지 않는다.

### 3.3.3 세 가지 기동 구성

이 저장소는 서버를 띄우는 방법이 세 가지다. 헷갈리지 않게 한 표에 모은다.

| 구성 | 스크립트·파일 | 프로세스 | 용도 |
| --- | --- | ---: | --- |
| 전체 | `tools/local/Start-Servers.ps1` | 15 | 월드 2개, 채널 2개, 인증서와 TLS까지 갖춘 개발·시험 환경 |
| 최소 | `tools/local/Start-MinimalServers.ps1` | 6 | 월드 1, Field 맵 1만. 인증서 없이 평문(http)으로 뜨고 준비를 기다리지 않는다 |
| 배포 예시 | `tools/deploy/deployment.json` | 9 | 월드 1(맵 1·2, 채널 2). 월드 2는 일부러 뺐다 |

`deployment.json`의 `$comment`가 그 사정을 직접 적어 두었다. "월드 2 DB도 만들지만 월드 2의 DBWorker·NPC·Field·Gateway가 없으므로 WorldList에는 월드 2가 보여도 입장할 서버가 없다." 이 한 문장이 3.5절 이후에 계속 나올 **"월드 표(DB)와 실제로 떠 있는 서버(등록소)는 따로 놀 수 있다"**는 주제의 첫 예다.

최소 구성 스크립트에는 눈여겨볼 두 줄이 있다.

```powershell
    # 최소 구성은 월드 1만 띄운다. 월드 2 항목의 키만 넘기면 월드 번호 없는 월드가 생겨 CharacterInfo 가 설정 검증에서 멈춘다.
    $commonEnvironment.Remove("CharacterInfo__Worlds__1__InternalKey")
```
*`tools/local/Start-MinimalServers.ps1:59-60`*

월드 2 항목의 키만 넘기면 "월드 번호 없는 월드"가 생겨 CharacterInfo가 설정 검증에서 멈추기 때문에 최소 구성은 그 키를 지운다. 이 장의 실습은 이 6개 구성을 기준으로 한다. 집필 중 이 오류를 **직접 겪었다**. 지우지 않고 CharacterInfo를 띄우면 `CharacterInfo configuration is invalid.`로 바로 죽는다.

---

## 3.4 데이터 소유권 지도

### 3.4.1 한 장으로 보는 소유권

![영속 원본(DB), Redis의 순간 상태, 서버 메모리의 세 층으로 본 데이터 소유 지도](../images/ch03-data-ownership.svg)

원칙은 한 줄이다. **원본에는 쓰는 곳이 하나다.** 같은 정보가 여러 층에 있다면 하나가 원본이고 나머지는 사본이거나 사라져도 되는 순간 상태다. 세 층은 이렇게 갈린다.

| 층 | 무엇이 있나 | 프로세스가 죽으면 | 쓰는 곳 |
| --- | --- | --- | --- |
| 관계형 DB | 계정, 기준 자료, 캐릭터·아이템·퀘스트, 게임 로그 | 남는다 | Account는 Login만, Game은 DBWorker만 |
| Redis | 로그인 토큰, 입장 티켓, 계정 lease, 파티, 랭킹, 서비스 등록 | 사라져도 다시 만들 수 있는 것만 둔다 | Login, Gateway, CharacterInfo, DBWorker, 모든 서버(등록소) |
| 서버 메모리 | 접속 캐릭터의 위치·HP·버프, NPC 상태, 세션, 라우트 표 | 사라진다 | Field, Gateway, NPCServer |

세 번째 줄이 눈에 띈다. **Field의 메모리가 접속 중 캐릭터 상태의 권위자**다. 캐릭터의 위치와 HP는 Field 메모리에 살아 있는 값이 있고, DB의 `CharacterRuntime`에는 5초마다의 저장본이 있다. 두 값이 다르면 Field 쪽이 최신이다. 그렇다면 Field가 죽으면 최대 5초분을 잃는다는 뜻이고, 그 한계가 3.11절의 실험에 나온다.

### 3.4.2 DB는 네 종류, 로컬 파일은 다섯 개

논리 DB는 `Account`, `Master`, `Game`, `Log` 네 개다. 로컬에서는 SQLite 파일 하나씩인데 `Game`은 월드마다 따로 있어서 월드가 둘이면 파일이 다섯 개가 된다.

| 논리 DB | 로컬 파일 | 표 수 | 어디가 쓰나 |
| --- | --- | ---: | --- |
| Account | `account.db` | 2 | LoginServer |
| Master | `master.db` | 12 | 기획 자료(`data/master/*.csv`)를 DataPipeline 도구가 적재([23장](../part5-content/ch23-data-pipeline.md)). Login과 DBWorker는 읽기만 |
| Game | `game-world-1.db`, `game-world-2.db` | 15 | DBWorker (월드마다 하나) |
| Log | `log.db` | 3 | DBWorker가 게임 로그를, Login이 운영 감사·이상 검토를 쓴다 |

표 수는 `DatabaseSetup`으로 만든 SQLite 파일을 열어 센 값이다(`SchemaMigration` 표는 뺐다). 어느 서버가 어느 DB를 여는지는 코드를 `OpenAsync("이름")`·`OpenReadAsync("이름")` 호출로 훑어 확인했다(실습 9).

| 서버 | 여는 DB (호출 횟수) |
| --- | --- |
| LoginServer | Account (7), Log (5), Master (1, 기동 때 적재) |
| DBWorkerServer | Game (33), Master (16), Log (2) |
| GatewayServer, FieldServer, NPCServer, CharacterInfoServer | 없음 (0) |

이 구분은 규칙이기 전에 **빌드 구성**이다. `FieldServer.csproj`를 보면 DB 라이브러리에 의존하지 않는다.

```xml
    <ProjectReference Include="..\SharedObservability\SharedObservability.csproj" />
    <ProjectReference Include="..\SharedProtocol\SharedProtocol.csproj" />
    <PackageReference Include="StackExchange.Redis" />
    <ProjectReference Include="..\SharedDiscovery\SharedDiscovery.csproj" />
    <ProjectReference Include="..\SharedWorld\SharedWorld.csproj" />
```
*`FieldServer/FieldServer.csproj:9-13`*

`SharedPersistence`가 없다. 반면 DBWorker의 프로젝트 파일에는 있다.

```xml
    <ProjectReference Include="..\SharedObservability\SharedObservability.csproj" />
    <ProjectReference Include="..\SharedPersistence\SharedPersistence.csproj" />
    <ProjectReference Include="..\SharedProtocol\SharedProtocol.csproj" />
    <ProjectReference Include="..\SharedWorld\SharedWorld.csproj" />
    <ProjectReference Include="..\SharedDiscovery\SharedDiscovery.csproj" />
```
*`DBWorkerServer/DBWorkerServer.csproj:4-8`*

Field 코드가 실수로라도 DB를 직접 열려면 프로젝트 참조부터 추가해야 하고, 그 줄은 코드 리뷰에서 눈에 띈다. (공용 라이브러리가 각각 무엇을 맡는지는 [6장](../part2-network/ch06-shared-libraries.md)이 다룬다.) 이 장치를 믿는 이유는 3.7절의 "보안 경계"에서 다시 나온다.

### 3.4.3 Redis 키 지도

Redis는 키 이름이 곧 설계서다. 로그인 서버가 쓰는 키는 한 파일에 모여 있다.

```csharp
    public static String LoginKey(Int64 accountId) => $"login:{accountId}";
    public static String LoginGeneration(Int64 accountId) => $"login-generation:{accountId}";
    public static String FieldTicket(String tokenHash) => $"field-ticket:{tokenHash}";
    public static String OnlineAccount(Int64 accountId) => $"online-account:{accountId}";
    public static String HttpRequest(Int64 accountId) => $"http-request:{accountId}";
    public static String QueueStream(Int64 accountId) => $"login-queue-stream:{accountId}";
    public static String LoginFailures(String email) => $"login-failures:{email}";
    public static String LoginLock(String email) => $"login-lock:{email}";
```
*`LoginServer/Infrastructure/Redis/RedisKeys.cs:10-17`*

`login:{계정}`이 로그인 세션 토큰, `login-generation`이 로그인 세대 번호, `field-ticket:{해시}`가 일회용 입장 티켓, `online-account:{계정}`이 계정 lease다([9장](../part3-entry/ch09-redis-ticket.md)). 입장 티켓은 키에 **티켓 원문이 아니라 SHA-256 해시**가 들어간다. Redis 덤프가 새도 그 키로는 티켓을 만들 수 없게 하려는 것이다(9장).

Gateway가 쓰는 키(`online-character:`, `online-nick:`, `world-online:`, `party:`, `instance-slot:`, `gateway-handover:`), CharacterInfo의 목록 캐시(`characters:{월드}:{계정}:list`), DBWorker의 랭킹(`ranking:{월드}:{종류}`), 서버 전원의 등록소(`service:{월드}:{역할}:{id}`와 `service-index:{월드}:{역할}`)는 위 그림의 두 번째 층에 모아 두었다. 같은 Redis 인스턴스에 이 모두가 들어 있다. `docs/architecture.md`는 "Token Redis", "Character Redis", "Game Redis" 같은 이름으로 역할을 나누어 부르지만, 로컬 스크립트는 이 이름의 설정 항목 전부에 같은 주소를 넣는다.

```powershell
    $commonEnvironment = @{
        "RelationalDatabase__DataDirectory" = $databaseDirectory
        "Discovery__Redis" = $discoveryEndpoints
        "DbConfig__Redis" = $redisEndpoint
        "Gateway__Redis" = $redisEndpoint
        "CharacterInfo__Redis" = $redisEndpoint
        # 등록소를 쓰는 서버가 늘었다. Field·NPC 도 같은 Redis 를 본다.
        # DBWorker 는 예전부터 Redis(랭킹)를 썼지만 이 목록에 빠져 있어 MMORPG_REDIS 를 따르지 않았다.
        "DBWorker__Redis" = $redisEndpoint
        "Field__Redis" = $redisEndpoint
        "NPC__Redis" = $redisEndpoint
```
*`tools/local/Start-Servers.ps1:82-92`*

즉 이 이름들은 **논리적 구분**이다. 설정 항목이 따로 있으니 Redis를 여러 대로 나눌 수는 있지만, 그 선택을 한 줄도 하지 않은 것이 이 저장소의 현재 상태다. 그래서 Redis 한 대가 단일 장애점이 된다. 등록소(`Discovery__Redis`)만 쉼표로 여러 대를 줄 수 있고, 게임 세션 키는 그렇지 않다(3.12절, [31장](../part7-operations/ch31-scale-out.md)).

### 3.4.4 직접 본 키의 일생

집필 중 최소 구성을 띄우고 Redis를 둘러본 결과다(실습은 3.14절). 기동 직후에는 서버가 올린 **등록소 키 둘**(`service:1:db-worker:…`, `service:1:field:…`)과 색인 집합 둘뿐이었다. 계정을 만들고 로그인하자 `login:1`과 `login-generation:1`이 생겼고(TTL 약 24시간), 입장 요청을 하자 `field-ticket:{64자 해시}`가 **약 30초짜리** 키로 나타났다. 클라이언트가 Gateway에 입장하자 키가 늘었다.

| 키 | 입장 중 | 퇴장 뒤 | TTL (직접 읽은 값) |
| --- | --- | --- | --- |
| `online-account:1` | 있음 | 없음 | 약 20초(갱신됨) |
| `online-character:1:1` | 있음 | 없음 | 약 20초 |
| `online-nick:1:hero` | 있음 | 없음 | 약 20초 |
| `world-online:1` | 있음(정렬 집합) | 없음 | 없음(점수를 잘라 정리) |
| `login:1`, `login-generation:1` | 있음 | **남음** | 약 24시간 |

접속 표시가 정상 퇴장과 함께 사라지고, 로그인 세션 토큰은 퇴장해도 남는다. "로그인한 것"과 "게임 안에 있는 것"이 다른 수명을 가진다는 뜻이다. DB의 `CharacterRuntime`도 같은 시각에 바뀌었다. 입장하는 동안 `OwnerId`에 `field:…`가 적히고 `OwnerEpoch`가 1이었다가, 퇴장하자 `OwnerId`가 `NULL`이 되고 `OwnerEpoch`는 1로 남았다. 이 번호는 입장할 때마다 오르는 번호이고, 3.11절에서 Field를 강제로 죽였다 살린 뒤 2에서 3으로 오르는 것을 다시 본다.

> **여기까지 정리**: DB는 원본, Redis는 사라져도 되는 순간 상태, 서버 메모리는 살아 있는 동안의 권위다. 이 세 층 사이의 약속(누가 쓰고, 누가 읽고, 어긋나면 무엇을 믿는가)이 6부 전체의 주제이므로, 지금은 이 지도만 기억해 두면 된다.

---

## 3.5 요청 하나가 지나는 길: 세 가지 개관

지도의 쓸모는 길을 따라가 볼 때 드러난다. 이 저장소에서 가장 중요한 요청 셋을 골라 서버 사이의 화살표만 따라간다. 각 화살표 옆에 상세를 다루는 장 번호를 달았으니, 궁금한 화살표에서 그 장으로 내려가면 된다.

### 3.5.1 경로 1: 로그인에서 월드 선택, 필드 입장까지

![로그인부터 필드 입장까지 열세 단계. 앞 여덟 단계는 클라이언트가 HTTP로 하고 이후는 Gateway가 일한다](../images/ch03-path-entry.svg)

파란 점이 지금 움직이는 호출이다. 정지해서 봐도 번호 순서대로 읽힌다. 이 길은 네 토막으로 나뉜다.

| 토막 | 단계 | 누가 일하나 | 무슨 일인가 | 장 |
| --- | --- | --- | --- | --- |
| 로그인 | 1~2 | Login → Redis | 이메일·비밀번호를 확인하고 로그인 세션 토큰을 Redis에 둔다 | [7장](../part3-entry/ch07-login-account.md), [9장](../part3-entry/ch09-redis-ticket.md) |
| 월드·캐릭터 선택 | 3~5 | Login → CharacterInfo → DBWorker | 월드 목록, 캐릭터 목록(캐시 미스면 원본), 생성 | [8장](../part3-entry/ch08-world-character.md) |
| 티켓 발급 | 6~8 | Login → Redis | `EnterField`에 대해 일회용 티켓을 30초 동안 저장하고 Gateway 주소와 함께 돌려준다 | [9장](../part3-entry/ch09-redis-ticket.md) |
| 필드 입장 | 9~13 | Gateway → Redis, Field → DBWorker | 티켓 소비와 계정 lease, Field 입장 요청, writer lease와 캐릭터 로드, 입장 응답 | [5장](../part2-network/ch05-connection-crypto.md), [10장](../part3-entry/ch10-gateway-field-entry.md), [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md) |

토막 사이의 경계가 중요하다. **1~8단계는 클라이언트가 Login에 HTTP로 한 일이고 Gateway는 아직 이 사용자를 모른다.** 9단계에서 클라이언트가 Gateway에 TCP로 붙고, 그가 내미는 것은 계정 ID와 **티켓** 둘뿐이다. 캐릭터를 무엇으로 할지는 클라이언트가 말하지 않는다. 티켓 안에 이미 들어 있다. 서버는 클라이언트가 말하는 값을 믿지 않고, 자기가 앞서 발급한 증표만 믿는다. Login이 티켓을 만드는 코드가 이 경계를 보여 준다. 먼저 채널을 정하는 부분이다.

```csharp
        // 채널은 지금 떠 있는 Field 가 정한다. 열려 있지 않은 채널을 통과시키면
        // Gateway 가 라우트를 못 찾아 입장이 조용히 실패한다 — 여기서 먼저 막는다.
        var open = _channels.ChannelsOf(worldId);
        if (open.Count == 0)
        {
            _logger.LogError("[EnterField] no field is serving world {WorldId}", worldId);
            return new EnterFieldResult { Result = ErrorCode.InvalidWorld };
        }
        var chosen = channelId > 0 ? channelId
            : open.Contains(charInfo.ChannelNum) ? charInfo.ChannelNum
            : open[0];
        if (!open.Contains(chosen)) return new EnterFieldResult { Result = ErrorCode.InvalidChannel };
```
*`LoginServer/Application/Services/EnterFieldService.cs:73-84`*

주석이 요점이다. "채널은 지금 떠 있는 Field가 정한다." Login은 Field 주소를 설정으로 알지 않고 **등록소에서 열린 채널 목록**을 읽는다(`_channels.ChannelsOf`). 열려 있는 채널이 하나도 없으면 입장을 시작하지도 않고 `InvalidWorld`로 돌려보낸다. 그 다음이 티켓이다.

```csharp
        userInfo.CharacterId = charInfo.CharacterId;
        userInfo.NickName = nickName;
        userInfo.WorldId = (Int16)worldId;
        userInfo.FieldChannelNum = (Int16)chosen;
        userInfo.MapId = charInfo.MapId;
        var ticket = Security.CreateAuthToken();
        errorCode = await _redis.IssueFieldTicketAsync(userInfo, ticket);
        if (errorCode != ErrorCode.None)
        {
            return new EnterFieldResult { Result = errorCode };
        }

        return new EnterFieldResult
        {
            Result = ErrorCode.None,
            ChannelId = chosen,
            EnterFieldToken = ticket,
            WorldAddressIp = worldInfo.GateWayIp,
            WorldAddressPort = worldInfo.GateWayPort
        };
```
*`LoginServer/Application/Services/EnterFieldService.cs:94-113`*

100행에서 Redis에 티켓을 쓰고, 응답에는 티켓과 Gateway 주소(`worldInfo.GateWayIp`·`GateWayPort`)를 싣는다. 이 주소는 설정 파일이 아니라 **Master DB의 `World` 표**(`data/master/world.csv`)에서 온다. 그래서 클라이언트가 접속하는 Gateway는 월드당 하나로 정해져 있다(3.12절).

**직접 본 것.** 최소 구성을 띄우고 이 길을 HTTP로 따라가 보았다(3.14절 실습 4).

- `WorldList`의 응답이 `{"name":"Development World 1","id":1,"channels":[1]}`, `{"name":"Development World 2","id":2,"channels":[]}`였다. 월드 2는 Field가 없으므로 채널이 비어 있다. **목록의 월드는 DB 표에서, 채널은 등록소에서** 온다는 증거다.
- 같은 요청으로 `EnterField`를 부르자 `"worldAddressPort":"25215"`가 돌아왔다. 내가 실제로 띄운 Gateway는 6393번 포트였는데도 그렇다. Master DB의 월드 표가 25215라고 말하기 때문이다.
- Redis에는 `field-ticket:aa3b0bc4…`(64자 해시)가 TTL 29,667ms로 나타났다. 티켓 원문이 아니라 해시다.
- 클라이언트로서 Gateway에 TCP로 붙어 `LoginRequest`를 보내면 `LoginResponse` 결과 0이 6~24ms 만에, `FieldEnterResponse`가 TCP 접속으로부터 316ms, 411ms(두 번 측정) 만에 왔다(같은 머신, 서버 전체가 막 뜬 직후).

### 3.5.2 경로 2: 필드에서 한 걸음 이동

![이동 입력 한 번이 Gateway, Field 링크, Field 게임 루프를 지나 시야 패킷으로 돌아오는 열 단계](../images/ch03-path-move.svg)

입장한 클라이언트가 방향키를 누르면 서버에서는 이런 일이 벌어진다. **이 길에는 DB도 Redis도 끼지 않는다.** 한 걸음의 왕복이 DB를 기다리면 50ms 틱에 들어오지 못하기 때문이다. 코드로 한 줄씩 따라간다. 첫 정거장은 Gateway의 처리기다.

```csharp
    private void Handle(NetworkPacket packet)
    {
        var user = _users.Find(packet.SessionId);
        if (user is null || !_admissions.IsActive(packet.SessionId, out var admissionId)) return;
        var input = MemoryPackSerializer.Deserialize<MoveInput>(packet.Data);
        if (input is null || input.DirectionX is < -1 or > 1 || input.DirectionY is < -1 or > 1) return;
        _field.ForwardMoveAsync(packet.SessionId, admissionId, input, CancellationToken.None)
            .Observe(logger, "move input forwarding");
    }
```
*`GatewayServer/Handlers/MoveInputHandler.cs:17-25`*

20행은 "이 세션이 입장을 마쳤는가"를, 22행은 방향 값이 −1~1 범위인지를 본다. 통과하면 23행이 Field 링크로 **넘기기만** 한다. `Observe(...)`는 결과를 기다리지 않고 실패만 기록하는 꼬리표다(25장). 속도 제한은 이 처리기 앞, `PacketDispatcher`가 처리기를 부르기 전에 이미 걸었다(초당 30건, `GatewayServer/GatewayOptions.cs:93`). 넘기는 쪽은 이렇다.

```csharp
    public async Task<bool> ForwardMoveAsync(string sessionId, string admissionId, MoveInput input, CancellationToken token)
    {
        if (!_admissions.TryGetRoute(sessionId, admissionId, out var route) || !_links.TryGetValue((route.User.MapId, route.User.ChannelId), out var link)) return false;
        return await link.SendAsync(new ForwardMoveInput { SessionId = sessionId, AdmissionId = admissionId, RouteEpoch = route.RouteEpoch, Input = input }, InternalFieldPacketId.ForwardMoveInput, token);
    }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:50-54`*

세션이 서 있는 `(맵, 채널)`로 링크를 고르고(`_links`), `ForwardMoveInput` 하나에 세션 ID, 입장 ID, **`RouteEpoch`**, 입력을 담아 보낸다. 라우트 번호는 맵 전이로 길이 바뀐 뒤 옛 길로 늦게 도착한 패킷을 버리는 데 쓰인다([18장](../part4-field/ch18-transition-leave-save.md), [31장](../part7-operations/ch31-scale-out.md)). 받는 쪽, Field의 링크 수신 루프다.

```csharp
            if (packetId == (ushort)InternalFieldPacketId.ForwardMoveInput)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardMoveInput>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 큐에 넣고 바로 다음 패킷을 읽는다. 여기서 기다리면 한 맵의 입력 처리량이
                // 게임 루프 주기(초당 20건)에 묶인다(docs/performance-baseline.md 4.1).
                _runtime.QueueMove(session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId, forwarded.RouteEpoch, forwarded.Input);
                continue;
            }
            if (packetId == (ushort)InternalFieldPacketId.ForwardClientPacket)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardClientPacket>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 전투·장비 요청은 DB 왕복이 섞여 있어 더더욱 수신 루프를 붙잡아서는 안 된다.
                HandleClientPacketAsync(session, forwarded, token).Observe(_logger, "field client packet");
                continue;
            }
```
*`FieldServer/Networking/FieldGameServer.cs:97-113`*

이동은 `QueueMove`로 큐에 넣고 **바로 다음 패킷을 읽는다**(101~102행 주석). 전투·장비 요청(`ForwardClientPacket`)은 아예 별도 태스크로 떼어 낸다(110~111행). 수신 루프를 붙잡는 일이 없어야 링크 하나가 한 맵 전체의 입력을 감당할 수 있다. 큐 안은 이렇다.

```csharp
    public void QueueMove(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, MoveInput input)
    {
        if (_commands.Count >= MaxPendingCommands) { ReportRejected("command"); return; }
        var timestamp = _time.GetTimestamp();
        _commands.Enqueue(() =>
        {
            if (!_world.TryGet(admissionId, out var player) || player.Admission.GatewayInstanceId != gatewayInstanceId
                || player.Admission.SessionId != sessionId || player.RouteEpoch != routeEpoch) return;
            _world.ApplyMove(admissionId, input, timestamp);
        });
    }
```
*`FieldServer/World/FieldRuntime.cs:121-131`*

큐에 넣는 쪽(링크 수신 루프)과 꺼내 실행하는 쪽(50ms 게임 루프)이 **다른 실행 문맥**이다. 큐가 가득 차면(`MaxPendingCommands`) 입력을 버리고 지표만 올린다(123행). 명령이 실행될 때는 세션이 아직 같은 사람인지(127~128행: 게이트웨이, 세션, 입장, 라우트 번호) 다시 확인한다. 명령이 큐에서 기다리는 사이 세션이 바뀌었을 수 있기 때문이다. 이 큐가 왜 상한을 가지고 가득 차면 무엇을 하는가는 [26장](../part6-concurrency/ch26-actor-queue-backpressure.md), 틱 안에서 명령을 비우고 이동·충돌을 검증하는 순서는 [12장](../part4-field/ch12-tick-loop.md)·[14장](../part4-field/ch14-map-movement.md), 시야 변화만 `EntityDelta`로 만드는 일은 [16장](../part4-field/ch16-aoi.md), 클라이언트가 서버 위치로 자기 예측을 고치는 일은 [15장](../part4-field/ch15-client-prediction.md)이 다룬다.

**직접 본 것.** 입장한 클라이언트가 `MoveInput`(12바이트)을 100ms 간격으로 12번 보내고 8초 동안 지켜보았다. 서버는 `EntityEnter` 3건, `EntityDelta` **81건**(약 초당 10건, 틱 두 번에 한 번인 AOI 주기와 맞는다), 그리고 입장 직후 `CharacterProgress`·`SkillListResponse`·`EquipmentInventoryResponse`를 보냈다. DB의 `CharacterRuntime.PositionX`는 입장 때 1312였고 4초쯤 뒤 1507, 퇴장 뒤 1741이었다. 즉 위치는 이동할 때마다가 아니라 **주기적으로**(5초) DB에 내려가고 퇴장 때 한 번 더 저장된다.

### 3.5.3 경로 3: 몬스터 처치와 보상

이 길은 앞의 둘과 달리 **DB가 낀다**. 돈과 아이템이 움직이기 때문이다. 틱 안에서 끝나는 부분과 틱 밖(DB 왕복)을 어디서 가르는지가 이 길의 설계 핵심이다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant G as Gateway
  participant F as Field (게임 루프)
  participant D as DBWorker
  participant B as Game DB
  C->>G: AttackNpcRequest (NPC 번호)
  G->>F: ForwardClientPacket (링크 TCP)
  Note over F: 틱 안(OnLoopAsync)에서<br/>쿨다운·대상·사거리 검사<br/>피해 적용, 살아 있으면 반격
  alt NPC가 죽었다
    F->>D: POST /internal/combat/reward<br/>(RequestId는 처치마다 하나)
    D->>B: 한 트랜잭션: 경험치·골드·드롭·퀘스트
    B-->>D: 커밋
    D-->>F: 보상 결과
    Note over F: 루프로 돌아와 결과를 캐릭터에 적용
    F-->>G: CharacterProgress, 시야 갱신
    G-->>C: 패킷 중계
  else 아직 살아 있다
    F-->>G: EntityDelta (HP 변화)
    G-->>C: 패킷 중계
  end
```

이 그림의 앞 반(Field 상자 안의 Note, 곧 판정)은 Field 틱 안에서 DB 없이 끝난다. 뒤 반은 이렇게 코드로 갈린다.

```csharp
    private async Task AttackNpcAsync(string admissionId, PlayerState player, long npcId, CancellationToken token)
    {
        var kill = await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player || player.Dead || player.Transferring) return null;
            var now = _time.GetTimestamp();
            // 쿨다운·대상·사거리에서 걸린 공격을 세어 둔다. 정상 클라이언트는 이런 요청을 거의 보내지 않는다.
            if (!player.AttackReady(now)) { player.Anomalies.RecordRejectedAttack(now); return null; }
            if (!_world.TryGetNpc(npcId, out var npc) || npc.MapId != player.MapId || !npc.Alive) { player.Anomalies.RecordRejectedAttack(now); return null; }
            var dx = npc.X - player.X;
            var dy = npc.Y - player.Y;
            if (dx * dx + dy * dy > player.AttackRange * player.AttackRange) { player.Anomalies.RecordRejectedAttack(now); return null; }

            player.StartAttackCooldown(now);
            return Strike(player, npc, player.Attack, now);
        }, token);

        if (kill is not null) await GrantKillRewardAsync(admissionId, player, kill, token);
    }
```
*`FieldServer/World/FieldRuntime.cs:252-270`*

`OnLoopAsync(...)`가 감싼 부분(254~267행)이 **게임 루프 안에서 실행되는 판정**이다. 쿨다운(`AttackReady`), 대상(`TryGetNpc`), 사거리를 모두 서버가 다시 계산하고, 하나라도 걸리면 `RecordRejectedAttack`으로 기록해 두고 조용히 돌아간다(치팅 관찰, [34장](../part7-operations/ch34-security-cheat.md)). 클라이언트가 보낸 것은 "이 NPC를 때린다"는 의도뿐이고 피해량은 서버가 계산한다. 처치가 나오면(`kill is not null`) 루프 **밖**에서 보상을 요청한다.

```csharp
    /// <summary>
    /// 처치 보상은 DBWorker에 한 트랜잭션으로 요청한다. RequestId는 처치마다 하나로 정해지므로
    /// 같은 시체에 대한 두 번째 요청은 영수증이 그대로 재생되어 보상이 두 번 들어가지 않는다.
    /// </summary>
    private async Task GrantKillRewardAsync(string admissionId, PlayerState player, Kill kill, CancellationToken token)
    {
        var drops = _npcTypes.RollDrops(kill.Type.NpcTypeId, Random.Shared);
        var partyMembers = await OnLoopAsync(() => ExpShareTargets(player), token);
        var reward = await _dbWorker.RewardAsync(new CombatRewardRequest
        {
            WorldId = _options.WorldId,
            RequestId = KillRequestId(_options.WorldId, kill.NpcId, kill.DeathSequence,
                player.Admission.CharacterId, player.OwnerEpoch),
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            ClassCode = player.Appearance.ClassCode,
            NpcTypeId = kill.Type.NpcTypeId,
            Exp = kill.Type.ExpReward,
            Gold = kill.Type.GoldReward,
            ItemCodes = [.. drops],
            PartyMemberIds = partyMembers,
        }, token);
```
*`FieldServer/World/FieldRuntime.cs:300-322`*

주석이 이 길의 안전장치다. `RequestId`는 NPC 번호, 몇 번째 죽음인지(`DeathSequence`), 처치한 캐릭터, **writer lease의 epoch**로 만든다. 같은 시체에 대한 두 번째 요청은 DBWorker가 영수증을 되살려 돌려주고 보상은 한 번만 들어간다. 응답이 사라져 Field가 같은 요청을 다시 보내도 안전하다는 뜻이다. 보상 트랜잭션의 내부(경험치 공식, 드롭, 퀘스트 진행도를 한 번에)는 [19장](../part5-content/ch19-combat-growth.md), 영수증과 격리 수준은 [28장](../part6-concurrency/ch28-transaction-idempotency.md)의 주제다.

이 경로는 직접 재현하지 않았다. 위 설명은 코드를 읽고 도출한 것이며, 처치 보상을 실제로 일으킨 실험은 19장이 한다.

---

## 3.6 서버 사이 통신 수단

서버끼리 말하는 길은 네 가지다. 한 장의 표로 보면 이렇다.

![행이 부르는 쪽, 열이 받는 쪽인 통신 수단 일람표. 색이 HTTP, TCP, Redis, SQL을 뜻한다](../images/ch03-comm-matrix.svg)

각 수단을 **언제 쓰는지**를 풀어 쓰면 아래와 같다.

| 수단 | 어디서 쓰나 | 언제 쓰나 | 왜 | 장 |
| --- | --- | --- | --- | --- |
| **HTTPS (공개)** | 클라이언트 → Login | 계정·월드·캐릭터처럼 가끔, 요청하고 응답을 받는 일 | 방화벽·프록시·재시도와 잘 맞고 한 요청이 독립적이다 | [7장](../part3-entry/ch07-login-account.md) |
| **TCP 패킷 (공개)** | 클라이언트 ↔ Gateway | 접속 중 끊기지 않고 이어지는 입력·시야 | 지연이 작고 서버가 먼저 밀어 줄 수 있다 | [4장](../part2-network/ch04-packets.md), [5장](../part2-network/ch05-connection-crypto.md) |
| **내부 HTTP** | Login→CharacterInfo, CharacterInfo·Field·Gateway·NPC→DBWorker, Gateway→Field | 응답이 필요한 **명령 한 번**(저장, 입장, 보상) | 요청마다 결과와 오류를 받고 내부 키로 호출자를 가린다 | 8·10·19장 |
| **TCP 링크 (내부)** | Gateway ↔ Field | 이동·시야처럼 **고빈도로 계속 흐르는** 것 | 요청마다 연결·헤더를 새로 만들지 않고 한 줄기로 흘린다 | [10장](../part3-entry/ch10-gateway-field-entry.md), [24장](../part6-concurrency/ch24-thread-model.md) |
| **Redis 명령·Lua** | Login, Gateway, CharacterInfo, DBWorker | 몇 초~하루 안에 사라져도 되는 **공유 상태**, 검사와 변경을 한 번에 해야 하는 판정(티켓 소비) | 한 곳에서 원자적으로 판정한다 | [9장](../part3-entry/ch09-redis-ticket.md) |
| **Redis Pub/Sub** | Login→모든 Gateway(운영 명령), Gateway→모든 Gateway(채팅·파티) | **누가 받을지 모르는** 방송 | 받는 쪽이 몇인지 몰라도 된다. 구독자가 없으면 사라진다. 메시지에는 HMAC 서명이 붙고, 받는 쪽이 확인한 뒤에야 처리한다(9장) | [22장](../part5-content/ch22-quest-trade-party-chat.md) |
| **SQL** | DBWorker, Login → DB | 재시작 뒤에도 남아야 하는 **원본** | 트랜잭션과 제약 | [28장](../part6-concurrency/ch28-transaction-idempotency.md), [30장](../part7-operations/ch30-db-layer-migration.md) |

고르는 기준을 순서도로 줄이면 다음과 같다. 위에서부터 차례로 물어 처음 "예"가 나오는 곳이 답이다.

```mermaid
flowchart TD
  A{"보내는 쪽이<br/>클라이언트인가?"}
  A -- "예, 요청과 응답" --> L["Login HTTPS"]
  A -- "예, 이어지는 흐름" --> G["Gateway TCP"]
  A -- "아니오" --> B{"재시작 뒤에도<br/>남아야 하는가?"}
  B -- "예" --> D["DBWorker가 DB에 쓴다"]
  B -- "아니오" --> C{"누가 받을지 모르는<br/>방송인가?"}
  C -- "예" --> P["Redis Pub/Sub"]
  C -- "아니오" --> E{"몇 초 안에 사라져도<br/>되는 공유 상태인가?"}
  E -- "예" --> R["Redis 명령·Lua"]
  E -- "아니오" --> F{"고빈도로 계속<br/>흐르는가?"}
  F -- "예" --> T["Gateway·Field TCP 링크"]
  F -- "아니오" --> H["내부 HTTP 호출"]
```

패킷 번호도 이 구분을 따른다. 번호 체계가 **셋**이고 보낼 수 있는 쪽이 서로 다르다.

| 종류 | 번호 | 누가 보내나 | 선로에 나가나 |
| --- | --- | --- | --- |
| 공개 패킷 (`PacketId`) | 1000~2399 | 클라이언트와 Gateway | 예, 클라이언트 TCP |
| Gateway↔Field 링크 (`InternalFieldPacketId`) | 2001~2030 | Gateway와 Field | 예, 서버 간 TCP 링크 |
| Gateway 내부 (`InternalPacketId`) | 8012~8032 | Gateway 안의 스레드 | 아니오, 프로세스 안의 큐 |

링크 번호를 `PacketId.cs`의 안내 주석이 이렇게 못 박는다.

```csharp
    // 1600번대: 채팅. 1700번대: 파티. 1800번대: 친구·길드.
    // 1900번대: 상점·우편·거래. 2200번대: 퀘스트. 2300번대: 랭킹.
    // 2000번대는 Gateway<->Field 링크(InternalFieldPacketId)가 쓰므로 클라이언트 패킷에 쓰지 않는다.
```
*`SharedProtocol/PacketId.cs:54-56`*

세 번째 줄의 "2000번대는 클라이언트 패킷에 쓰지 않는다"는 실제 코드와 어긋난다. 퀘스트(2201~)와 랭킹(2301~)이 2000번대를 쓰기 때문이다. 4장이 이 어긋남을 이미 찾아 두었다([4장](../part2-network/ch04-packets.md)). 이 장에서는 "번호 체계가 셋이다"까지만 기억하면 된다.

---

## 3.7 왜 서버가 나뉘었는가, 그리고 그 대가

### 3.7.1 나눈 이유 넷

서버를 나누는 이유는 보통 네 가지로 모인다. 이 저장소에서 각각이 **코드의 어느 모습**으로 나타나는지 함께 적는다.

| 이유 | 이 저장소에서 보이는 모습 |
| --- | --- |
| **책임 분리** | Login은 인증과 티켓, Gateway는 연결과 중계, Field는 판정, DBWorker는 저장이다. 한 서버가 맡는 일이 한 줄로 설명된다(3.2.3절). 그래서 Field는 DB 라이브러리를 참조조차 하지 않는다(3.4.2절) |
| **확장 단위가 다르다** | 접속자 수는 Gateway(월드마다 N대)로, 한 맵의 인원은 Field(맵·채널마다)로, DB 쓰기는 DBWorker(월드마다 하나)로 늘린다. 세 가지는 같은 속도로 늘지 않는다. 한 프로세스였다면 셋이 함께 늘 수밖에 없다 |
| **장애 격리** | NPCServer가 죽어도 Field는 알아차리지도 못한다([17장](../part4-field/ch17-npc.md)). Login이 죽어도 이미 접속한 플레이는 계속된다(3.11절). 월드마다 Game DB가 따로 있어 한 월드의 사고가 다른 월드로 번지지 않는다 |
| **보안 경계** | 인터넷에 열린 포트는 둘이다. 공개된 Gateway가 뚫려도 그 프로세스에는 DB 접근 코드가 없고, DBWorker는 특권 경로(GM·캐릭터 이관)를 부를 수 있는 호출자 역할을 좁혀 둔다(3.8.4절) |

### 3.7.2 대가: 나누면 새로 생기는 문제

나누는 일은 공짜가 아니다. 서버가 둘이면 상태가 둘이 될 수 있고, 호출은 네트워크를 건너 실패할 수 있다. 그 대가가 이 책의 후반부 대부분을 차지한다.

```mermaid
flowchart LR
  A["서버를 나눈다"] --> B["상태가 여러 곳에 생긴다"]
  B --> C["누가 원본인가?"]
  C --> D["lease·epoch로 쓰는 쪽을 하나로<br/>(27장)"]
  A --> E["호출이 네트워크를 건넌다"]
  E --> F["응답이 사라지거나<br/>같은 요청이 두 번 온다"]
  F --> G["멱등 영수증·트랜잭션<br/>(28장)"]
  A --> H["프로세스가 많아진다"]
  H --> I["기동·종료 순서, 배포, 관측<br/>(31~33장)"]
```

| 대가 | 이 저장소의 증거 |
| --- | --- |
| **프로세스와 설정이 많다** | 로컬에서 15개, 포트는 스물네 개, 서버 쌍마다 내부 키가 따로다. 이 모두를 한 스크립트가 환경 변수로 넘긴다(3.3절). 실수하면 3.3.3절의 "월드 번호 없는 월드"처럼 기동이 멈춘다 |
| **일관성** | 캐릭터를 쓰는 곳이 둘이면 아이템이 복제된다. 그래서 writer lease와 epoch, 낙관적 버전, 멱등 영수증이 필요했다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md), [28장](../part6-concurrency/ch28-transaction-idempotency.md), [29장](../part6-concurrency/ch29-concurrency-bugs.md)) |
| **지연** | 입장 한 번에 Login, CharacterInfo, DBWorker, Redis, Gateway, Field가 차례로 일한다(3.5.1절). 이동처럼 매 틱 오가는 것은 TCP 링크로 따로 뺐고, DB를 끼우지 않았다 |
| **디버깅** | 요청 하나의 로그가 서버 여러 곳에 흩어진다. 직접 본 예로, `EnterField` 요청의 같은 추적 ID `3ea2bc11…`가 Login, CharacterInfo, DBWorker 세 로그에 모두 찍혔다. 이 ID를 따라가는 법이 [32장](../part7-operations/ch32-observability.md)의 주제다 |
| **운영** | 종료 순서, 배포 순서, 백업이 서버 수만큼 복잡하다([33장](../part7-operations/ch33-deploy-shutdown-backup.md)) |

### 3.7.3 나눈 것을 합친 적도 있다

나누는 것이 늘 이득은 아니다. NPC는 처음에 NPCServer가 HP와 위치의 원본을 쥐고 Field는 사본만 들었다. 플레이어가 한 번 때릴 때마다 Field에서 NPCServer로 HTTP가 오가야 했고, 그 왕복은 50ms 틱 안에 넣기에 부담이었다. 그래서 지금은 **Field가 맡은 맵의 NPC를 Field가 통째로 쥐고**, NPCServer는 Field가 없는 맵의 순찰만 맡는다([17장](../part4-field/ch17-npc.md)). 경계는 한 번 정하고 끝나는 것이 아니라 호출 빈도와 지연이 말해 주는 대로 다시 그을 수 있다. 이 장의 서버 구성도 같은 눈으로, "이 선이 정말 필요한가"를 물으며 읽는 편이 좋다.

---

## 3.8 코드 따라가기: 서버를 하나씩

서버 여섯의 `Program.cs`는 이 저장소의 **조립도**다. 어떤 서비스를 만들고, 어떤 백그라운드 일꾼을 띄우고, 어떤 엔드포인트를 여는지가 그 한 파일에 나열된다. 서버 소개는 각각 같은 틀로 쓴다: 책임, 하지 않는 일, 상태, 확장, 처음 열 파일.

### 3.8.1 서버 여섯이 공유하는 뼈대

서버마다 하는 일은 다르지만 부팅하는 모양은 같다. 한 번 익혀 두면 어느 `Program.cs`를 열어도 낯설지 않다.

```mermaid
flowchart TD
  A["1 설정 읽기<br/>appsettings.json과 환경 변수"] --> B["2 ServiceIdentity·옵션 검증<br/>틀리면 기동을 멈춘다"]
  B --> C["3 로그·지표·추적 붙이기"]
  C --> D["4 헬스체크와 drain 등록<br/>live·ready, 종료 때 먼저 내려감"]
  D --> E["5 Redis 연결과 서비스 등록소<br/>의존하는 서버의 주소 찾기"]
  E --> F["6 서비스 조립(DI)<br/>HTTP 클라이언트·백그라운드 일꾼"]
  F --> G["7 엔드포인트 연결<br/>health·metrics·shutdown과 업무 API"]
  G --> H["8 Run<br/>종료 때는 drain 핸들러가 먼저 정리한다"]
```

서버마다 순서와 항목이 조금 다르지만(Login은 TLS 검사가, Gateway는 별도 관리 리스너가 더 있다) 골격은 같다. 헬스체크가 가장 서버의 성격을 잘 드러낸다. 같은 `/health/ready`라도 각 서버가 **자기에게 필수인 것**만 검사한다.

| 서버 | live (살아 있나) | ready (일할 수 있나) |
| --- | --- | --- |
| LoginServer | 프로세스가 응답한다 | Redis 연결, Account DB 열림 |
| CharacterInfoServer | 프로세스가 응답한다 | Redis 연결 |
| DBWorkerServer | 프로세스가 응답한다 | Game DB와 Master DB 열림 |
| FieldServer | **게임 루프가 5초 안에 돌았다** | 위 + DBWorker에 닿는다 |
| GatewayServer | 프로세스가 응답한다 | Redis 연결, **모든 Field 링크가 연결됨** |
| NPCServer | 프로세스가 응답한다 | 맵 lease 상태가 `Running` |

(드물게 `ready`만 내려가고 `live`는 살아 있게 두는 것은 의도다. 대기 중인 정상 프로세스를 오케스트레이터가 죽이지 않게 하려는 것이다. [32장](../part7-operations/ch32-observability.md), [25장](../part6-concurrency/ch25-async-task-cancel.md).) 전체 종료 때는 모든 서버의 `ready`가 먼저 내려간다(`AddDrainCheck()`). 이 공통 절차는 [33장](../part7-operations/ch33-deploy-shutdown-backup.md)이 다룬다.

### 3.8.2 LoginServer: 문 앞의 접수 창구

| 항목 | 내용 |
| --- | --- |
| 책임 | 계정 만들기·로그인, 월드 목록, 캐릭터 API 중계, **입장 티켓 발급**, 접속 대기열(SSE), 운영 API(`/ops/*`: 점검·공지·제재·GM) |
| 하지 않는 일 | 게임 상태를 쥐는 일, Game DB 접근(캐릭터는 CharacterInfo에 부탁한다), 게임 패킷 처리 |
| 상태 | Account DB, Redis의 토큰·티켓·대기열. 메모리에는 Master 기준 자료 사본뿐 |
| 확장 | 대수를 늘린다(상태가 DB와 Redis에 있다). 단 증설 판단기가 Login 한 대를 가정하는 곳이 있다([31장](../part7-operations/ch31-scale-out.md)) |
| 구조 | ASP.NET Core Web API. `Api/` → `Application/` → `Domain/` ← `Infrastructure/`의 계층형이라 이 저장소에서 가장 "교과서에 가깝게" 생겼다 |
| 처음 열 파일 | `Program.cs` → `Application/Services/EnterFieldService.cs` → `Infrastructure/Redis/RedisStore.cs` |
| 더 읽기 | [7장](../part3-entry/ch07-login-account.md), [8장](../part3-entry/ch08-world-character.md), [9장](../part3-entry/ch09-redis-ticket.md) |

헬스체크 부분이 이 서버의 성격을 한눈에 보여 준다.

```csharp
    // 게임 루프가 없는 서버라 liveness는 "프로세스가 응답하는가"가 전부다.
    // readiness는 로그인이 실제로 쓰는 두 의존성만 본다. CharacterInfo는 이 서버보다 뒤에 뜨므로 여기서 기다리지 않는다.
    builder.Services.AddServiceDrain();
    builder.Services.AddHealthChecks()
        // 종료가 시작되면 readiness가 먼저 내려간다. 앞단은 이 신호로 새 요청을 다른 인스턴스로 보낸다.
        .AddDrainCheck()
        .AddServiceCheck<RedisStore>("redis", store => store.IsConnected, GameServerHealthChecks.ReadyTag)
        .AddServiceCheck<IRelationalConnectionFactory>("database", async (connections, token) =>
        {
            await using var connection = await connections.OpenAsync("Account", token);
            return true;
        }, GameServerHealthChecks.ReadyTag);
```
*`LoginServer/Program.cs:62-73`*

readiness는 **Login이 실제로 쓰는 두 의존성(Redis, Account DB)**만 본다. CharacterInfo를 일부러 뺀 이유가 주석에 있다. "이 서버보다 뒤에 뜨므로 여기서 기다리지 않는다." 서로를 기다리면 기동 순서가 서로를 막기 때문이다(3.10절).

### 3.8.3 CharacterInfoServer: 가장 작은 중간 창구

| 항목 | 내용 |
| --- | --- |
| 책임 | 월드별 캐릭터 **목록 캐시**(`characters:{월드}:{계정}:list`, 3초), 생성·삭제 뒤 캐시 무효화, 월드 번호로 DBWorker 고르기, GM 명령 중계 |
| 하지 않는 일 | DB 직접 접근, 사용자 인증(Login의 내부 키로만 불린다) |
| 상태 | 없음. 캐시는 Redis에 있다 |
| 확장 | 대수를 늘린다. **등록소에 자신을 올리지 않는다**(월드에 속하지 않는 전역 서비스라 월드별 열쇠에 넣을 자리가 없다) |
| 처음 열 파일 | `Program.cs`(78줄) → `CharacterInfoService.cs` |
| 더 읽기 | [8장](../part3-entry/ch08-world-character.md) |

"월드 → DBWorker 주소" 지도가 이 서버에만 있다는 점이 존재 이유다. 주소를 설정에서만 받지 않고 등록소에서 찾는 부분이다.

```csharp
    // 월드별 DBWorker 주소는 등록소가 알려 준다. 설정 값은 등록소가 아직 비어 있을 때 쓰는 첫 씨앗이다.
    // CharacterInfo 자신은 등록소에 올리지 않는다 — 월드에 속하지 않는 전역 서비스라 월드별 열쇠에 넣을 자리가 없다.
    var redis = ConnectionMultiplexer.Connect(builder.Configuration["CharacterInfo:Redis"] ?? throw new InvalidOperationException("CharacterInfo:Redis is required."));
    using (var startupLoggers = LoggerFactory.Create(logging => logging.AddSerilog()))
    {
        // 등록소는 게임 Redis 와 나눌 수 있고, 여러 대에 이중으로 쓸 수도 있다.
        var registryConnections = ServiceRegistryConnections.Create(
            builder.Configuration[ServiceRegistryConnections.ConfigurationKey], redis, startupLoggers.CreateLogger("discovery"));
        builder.Services.AddSingleton(registryConnections);
        foreach (var world in options.Worlds)
            world.DbWorkerBaseUrl = ServiceDiscoveryExtensions.ResolveAtStartup(registryConnections, startupLoggers, world.WorldId, "db-worker", world.DbWorkerBaseUrl);
    }
```
*`CharacterInfoServer/Program.cs:32-43`*

설정에 적힌 `DbWorkerBaseUrl`은 "등록소가 아직 비어 있을 때 쓰는 첫 씨앗"이다(32행 주석). 등록소가 답하면 그 주소를 쓴다. 이 서버는 **기동할 때 한 번** 찾고 그 뒤로는 고정한다는 점을 기억해 두자. 3.11절에서 DBWorker를 죽였다 살려도 CharacterInfo가 다시 기동하지 않아도 되었던 것은 주소(포트)가 그대로였기 때문이다.

### 3.8.4 DBWorkerServer: DB의 유일한 문지기

| 항목 | 내용 |
| --- | --- |
| 책임 | Game·Master·Log DB 접근 전부. 캐릭터 CRUD, **writer lease 획득·저장·해제**, 처치 보상 트랜잭션, 상점·우편·거래, 퀘스트, 친구·길드, 랭킹, GM 명령, 게임 로그 적재 |
| 하지 않는 일 | 게임 규칙을 새로 정하는 일(피해 공식은 Field), 클라이언트와의 연결 |
| 상태 | 없음. 요청마다 DB에서 읽고 쓴다(게임 로그 적재 큐만 든다) |
| 확장 | **월드마다 하나**. Game DB가 월드마다 따로이므로 이것이 곧 월드 샤드다 |
| 한도 | 요청 동시 실행 수는 SQLite 8, 그 밖 DB 64. 넘으면 `503`과 `Overloaded`를 즉시 돌려준다(`DBWorkerServer/Program.cs:47`) |
| 처음 열 파일 | `Program.cs`(엔드포인트 지도) → `CharacterRepository.cs`의 acquire·save·release |
| 더 읽기 | [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md), [28장](../part6-concurrency/ch28-transaction-idempotency.md), [30장](../part7-operations/ch30-db-layer-migration.md) |

3.2.4절에서 약속한 "내부 호출자의 역할을 좁히는 코드"가 이것이다.

```csharp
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
```
*`DBWorkerServer/Program.cs:94-104`*

키가 맞아도 모든 경로를 부를 수 있는 것은 아니다. 공개된 Gateway 하나가 탈취되었을 때 **아이템 지급, 캐릭터 이관, 생성·삭제, 우편 발송**까지 번지지 않도록, `/internal/gm`과 `/internal/characters`는 역할이 `character-info`인 호출자(와 운영 도구)만 부를 수 있고 `/internal/mail/send`는 운영 도구 외에는 아무도 못 부른다. 보안 경계가 "방화벽 밖/안"에서 끝나지 않고 **서버 안에서 한 번 더** 그어진 예다([34장](../part7-operations/ch34-security-cheat.md)).

### 3.8.5 GatewayServer: 연결을 쥐고 길을 안내하는 문

| 항목 | 내용 |
| --- | --- |
| 책임 | 공개 TCP 수신, ECDHE 손교환, **티켓 소비와 계정 lease**(Redis Lua), 세션별 순서 보장, Field 라우팅과 링크, 재개·인계, 채팅·파티·운영 방송 구독, 속도 제한 |
| 하지 않는 일 | 게임 판정(이동·전투), Game DB 접근, 클라이언트가 보낸 값을 그대로 믿는 일 |
| 상태 | 세션과 입장 기록, Field 라우트 표(메모리), 계정 lease(Redis) |
| 확장 | **월드마다 N대**. 티켓 소비와 계정 lease를 Redis가 원자적으로 판정하므로 여러 대가 같은 월드를 받아도 중복 접속이 막힌다 |
| 스레드 | 패킷 처리 4, Redis 처리 2, 입장 워커 2가 **전용 스레드**다(이 저장소에서 전용 스레드는 Gateway에만 있다, [24장](../part6-concurrency/ch24-thread-model.md)) |
| 처음 열 파일 | `Networking/PacketDispatcher.cs` → `Handlers/FieldAdmissionProcessor.cs` → `Redis/RedisTokenStore.cs` |
| 더 읽기 | [5장](../part2-network/ch05-connection-crypto.md), [10장](../part3-entry/ch10-gateway-field-entry.md), [11장](../part3-entry/ch11-session-lifecycle.md), [26장](../part6-concurrency/ch26-actor-queue-backpressure.md) |

스레드 수와 시간 상수는 설정 파일에 모여 있다.

```json
    "PacketThreadCount": 4,
    "RedisThreadCount": 2,
    "AuthTimeoutSeconds": 10,
    "PacketQueueSoftLimit": 10000,
    "WorldId": 1,
    "DbWorkerUrl": "http://127.0.0.1:25213/",
    "FieldAdmissionQueueCapacity": 10000,
    "FieldAdmissionWorkerCount": 2,
    "FieldAdmissionTimeoutSeconds": 3,
    "FieldRenewIntervalSeconds": 5,
    "FieldRenewConfirmationSeconds": 10,
    "AccountLeaseSeconds": 20,
    "FieldDiscoveryIntervalSeconds": 3,
    "HandoverWaitSeconds": 8
```
*`GatewayServer/appsettings.json:25-38`*

`AuthTimeoutSeconds` 10(인증 안 한 연결은 10초 뒤 끊는다), `AccountLeaseSeconds` 20과 `FieldRenewIntervalSeconds` 5(계정 lease를 5초마다 20초로 갱신한다), `FieldDiscoveryIntervalSeconds` 3(Field 목록을 3초마다 등록소에서 다시 읽는다). 3.4.4절에서 직접 읽은 `online-account` TTL이 약 20초였던 이유가 여기 있다. 서버를 조립하는 쪽에서 이 서버의 일꾼들이 보인다.

```csharp
    builder.Services.AddSingleton<AuthTimeoutMonitor>();
    builder.Services.AddSingleton<GatewayDrainService>();
    builder.Services.AddHostedService<GatewayNetworkServer>();
    builder.Services.AddHostedService(services => services.GetRequiredService<FieldGameConnectionManager>());
    builder.Services.AddHostedService<OpsSubscriber>();
    builder.Services.AddHostedService<ChatSubscriber>();
    builder.Services.AddHostedService<PartySubscriber>();
    builder.Services.AddHostedService(services => services.GetRequiredService<GameLogClient>());
    // 마지막에 등록해야 가장 먼저 멈춘다 — 네트워크와 작업 스레드가 아직 살아 있을 때 반납해야 하기 때문이다.
    builder.Services.AddServiceDrainHandler(host => host.GetRequiredService<GatewayDrainService>().DrainAsync);
```
*`GatewayServer/Program.cs:161-170`*

네트워크 서버, Field 링크 관리자, 운영·채팅·파티 구독자 셋, 게임 로그 전송기가 백그라운드 일꾼이다. 3.2.1절의 "Login과 Gateway 사이에 직접 선이 없다"는 말의 근거가 이 구독자들이다. 운영 명령은 Redis의 `mmorpg:ops` 채널로 들어온다(`OpsSubscriber`). 명령에는 Login이 붙인 서명이 있고, 서명이 맞지 않는 메시지는 버린다. 166행 주석은 이 서버의 종료 철학이다. "마지막에 등록해야 가장 먼저 멈춘다. 네트워크와 작업 스레드가 아직 살아 있을 때 반납해야 하기 때문이다."

### 3.8.6 FieldServer: 게임 세계 그 자체

| 항목 | 내용 |
| --- | --- |
| 책임 | 50ms 틱, 이동·충돌·속도 검증, 시야(AOI), 전투·스킬·버프, **맡은 맵의 NPC**, 맵 전이, 입장·갱신·퇴장·저장, 캐릭터 writer lease 보유 |
| 하지 않는 일 | DB 직접 접근, 클라이언트와 직접 연결(Gateway 뒤에 숨는다), Redis에 게임 키 쓰기(등록소만) |
| 상태 | 접속 캐릭터와 NPC의 살아 있는 상태, 입장 등록소, 거래 세션(메모리) |
| 확장 | **(맵, 채널)마다 한 프로세스**. 같은 맵을 맡은 채널 복제본이 인원을 나눠 받는다. 한 프로세스가 맵 여러 개를 맡을 수도 있다(1·3·4) |
| 한도 | 한 Field의 캐릭터 정원 `MaxCharacters` 200 |
| 처음 열 파일 | `World/FieldRuntime.cs`의 `ExecuteAsync`(큰 파일이라 위에서 아래로 입장·입력·전투·전이·퇴장 순이다) |
| 더 읽기 | 12~22장 전체. 특히 [12장](../part4-field/ch12-tick-loop.md), [13장](../part4-field/ch13-player-world-model.md) |

헬스체크는 이 서버가 "게임 루프가 돌고 있는가"를 건강의 정의로 삼는다는 것을 보여 준다.

```csharp
    // 50ms 루프가 이만큼 한 번도 돌지 않았다면 프로세스는 살아 있어도 게임은 멈춘 것이다.
    var tickTolerance = TimeSpan.FromSeconds(5);
    // liveness는 게임 루프만, readiness는 거기에 DBWorker까지 본다.
    // 첫 틱은 기동 후 50ms 안에 돌므로 "아직 틱이 없음"(SinceLastTick이 null)에 유예를 따로 두지 않는다.
    builder.Services.AddServiceDrain();
    builder.Services.AddHealthChecks()
        .AddServiceCheck<FieldRuntime>("field-tick", runtime => runtime.SinceLastTick <= tickTolerance,
            GameServerHealthChecks.LiveTag, GameServerHealthChecks.ReadyTag)
        .AddServiceCheck<DbWorkerClient>("db-worker", (client, token) => client.IsReachableAsync(token),
            GameServerHealthChecks.ReadyTag)
        // 표(스킬·전투·NPC 배치)를 못 읽은 Field는 잘못된 게임을 제공하므로 서비스에 들이지 않는다.
        .AddServiceCheck<FieldRuntime>("catalogs", runtime => runtime.CatalogsReady, GameServerHealthChecks.ReadyTag)
        // 종료가 시작되면 readiness가 먼저 내려간다.
        .AddDrainCheck();
```
*`FieldServer/Program.cs:33-46`*

프로세스가 살아 있어도 틱이 5초 넘게 한 번도 돌지 않았다면 게임은 멈춘 것이다(34행). 그래서 `field-tick` 검사는 **live와 ready 양쪽**에 걸려 있다. 반면 `db-worker` 검사는 ready에만 있어 DBWorker가 없을 때 Field는 "살아 있지만 일할 준비는 안 된" 상태가 된다(3.11절 실험에서 직접 보았다). 일꾼 조립은 이렇다.

```csharp
    builder.Services.AddSingleton<FieldRuntime>();
    builder.Services.AddSingleton<DbOperationProcessor>();
    builder.Services.AddHostedService(services => services.GetRequiredService<GameLogClient>());
    builder.Services.AddHostedService(services => services.GetRequiredService<DbOperationProcessor>());
    builder.Services.AddHostedService(services => services.GetRequiredService<FieldRuntime>());
    builder.Services.AddHostedService<AdmissionCleanupService>();
    builder.Services.AddHostedService<FieldGameServer>();
    // 마지막에 등록해야 가장 먼저 멈춘다 — 게임 루프와 DB 큐가 아직 살아 있을 때 저장해야 하기 때문이다.
    builder.Services.AddServiceDrainHandler(
        host => host.GetRequiredService<FieldRuntime>().DrainAsync,
        // Gateway가 renew 응답으로 이 Field의 이탈을 알아차릴 틈을 준다(FieldRenewIntervalSeconds보다 짧게).
        readinessGrace: TimeSpan.FromMilliseconds(500));
```
*`FieldServer/Program.cs:108-119`*

게임 루프(`FieldRuntime`), DB 작업 큐(`DbOperationProcessor`), Gateway 링크 서버(`FieldGameServer`), 입장 정리(`AdmissionCleanupService`), 게임 로그 전송기가 한 프로세스에 산다. Field는 Redis를 **등록소로만** 쓴다. FieldServer 폴더에서 Redis 라이브러리(`StackExchange.Redis`)를 쓰는 파일은 `Program.cs` 하나뿐이라는 것을 검색으로 확인했다. 파티 명단처럼 Redis에 있는 것도 Gateway가 읽어 HTTP로 Field에 전해 준다(`/internal/field/party`).

### 3.8.7 NPCServer: 일이 없는 것이 정상인 서버

| 항목 | 내용 |
| --- | --- |
| 책임 | **Field가 없는 맵**의 NPC 순찰(100ms)과 5초마다 저장, 맵 단위 lease 획득과 갱신 |
| 하지 않는 일 | 전투·HP·사망·리스폰(Field가 맡은 맵의 NPC는 Field가 소유한다), Field와의 직접 통신, 게임용 HTTP 엔드포인트 |
| 상태 | 맡은 맵의 `NpcState` 사본(원본은 Game DB) |
| 확장 | 맵 단위 lease. 여러 대를 띄우면 먼저 뜬 서버가 맡을 수 있는 맵을 전부 가져가고 나머지는 대기한다([17장](../part4-field/ch17-npc.md)) |
| 처음 열 파일 | `Simulation/NpcLoop.cs` |
| 더 읽기 | [17장](../part4-field/ch17-npc.md) |

이름에 속으면 안 된다. NPCServer라는 이름 때문에 "몬스터를 움직이는 서버"로 읽기 쉽지만, 기본 구성에서 몬스터를 움직이는 것은 Field다. NPCServer는 **"Field가 없는 맵"이 생길 때의 안전망**이다. 그 규칙은 설정 한 줄에 있다.

```csharp
    /// <summary>
    /// FieldServer가 맡고 있는 맵. 이 맵의 NPC는 Field가 메모리에서 직접 소유하므로 NPCServer는 건드리지 않는다.
    /// 여기 없는 맵 — Field가 없는 맵 — 의 순찰과 위치 저장만 이 서버가 맡는다.
    /// </summary>
    public List<int> ActiveMapIds { get; set; } = [];
```
*`NPCServer/NpcOptions.cs:19-23`*

`ActiveMapIds`라는 이름이 헷갈리는데, 뜻은 **"Field가 맡고 있는 맵"**이다. NPCServer가 맡는 것은 "맵 자료 전체에서 이 목록을 뺀 나머지"다(3.3.2절의 `OwnableMaps`). 기본 설정 `[1, 2, 3, 4]`가 맵 자료 전체와 같으므로 뺀 나머지는 비어 있다. 이 목록은 Field의 `ServedMapIds` 합집합과 **사람이 손으로 맞추는** 값이고, 어긋나도 서버가 알려 주지 않는다(3.13절).

---

## 3.9 코드베이스 폴더 지도

![저장소 루트의 폴더를 서버 6종, 공용 라이브러리 5종, 클라이언트·검증·도구·자료의 세 묶음으로 나눈 지도](../images/ch03-folder-map.svg)

폴더 하나가 프로젝트 하나다. 서버 프로젝트가 서로를 참조하는 일은 없고, 모두 공용 라이브러리(`Shared*`)만 참조한다. 서버별로 어느 라이브러리를 참조하는지는 각 `.csproj`의 `ProjectReference`에서 읽었다.

| 서버 | SharedProtocol | SharedObservability | SharedDiscovery | SharedWorld | SharedPersistence |
| --- | :---: | :---: | :---: | :---: | :---: |
| LoginServer | ○ | ○ | ○ | | **○** |
| CharacterInfoServer | ○ | ○ | ○ | | |
| DBWorkerServer | ○ | ○ | ○ | ○ | **○** |
| FieldServer | ○ | ○ | ○ | ○ | |
| GatewayServer | ○ | ○ | ○ | ○ | |
| NPCServer | ○ | ○ | ○ | ○ | |

`SharedPersistence`(DB 접근)를 참조하는 서버는 **Login과 DBWorker 둘뿐**이다. 3.4.2절의 "DB를 여는 서버"와 정확히 같은 두 서버이니, 이 표가 규칙의 빌드 쪽 증거다. `SharedWorld`(맵·좌표)는 맵을 보는 서버 넷이 참조한다. 이 라이브러리 다섯이 각각 무엇을 담는지는 [6장](../part2-network/ch06-shared-libraries.md)에 있다.

코드를 처음 읽는다면 서버마다 열 파일을 하나로 줄여 이 순서로 열기를 권한다.

| 서버 | 처음 열 파일 | 보는 것 |
| --- | --- | --- |
| LoginServer | `Application/Services/EnterFieldService.cs` | 티켓을 만드는 길(3.5.1절) |
| CharacterInfoServer | `CharacterInfoService.cs` | 캐시와 무효화 |
| DBWorkerServer | `CharacterRepository.cs` | writer lease의 획득·저장·해제 |
| GatewayServer | `Handlers/FieldAdmissionProcessor.cs` | 입장의 모든 분기와 보상 |
| FieldServer | `World/FieldRuntime.cs`의 `ExecuteAsync` | 틱 |
| NPCServer | `Simulation/NpcLoop.cs` | 맵 lease와 순찰 |

[학습 경로](../appendix/d-reading-map.md)가 같은 순서를 문서·테스트와 묶어 한 표로 보여 준다.

---

## 3.10 서버가 서로를 찾는 법: 기동 순서와 등록소

### 3.10.1 기동 순서

서버는 서로를 필요로 하는 정도가 다르다. 실선은 "뜨고 준비가 되려면 있어야 하는 것", 점선은 "요청을 받을 때만 필요한 것"이다.

```mermaid
flowchart LR
  R[("Redis")]
  D["DBWorker"] --> R
  F["Field"] --> D
  G["Gateway"] --> F
  N["NPCServer"] --> D
  C["CharacterInfo"] -.-> D
  L["Login"] -.-> C
```

`Start-Servers.ps1`이 이 의존을 지키는 방식은 단순하다. 한 서버를 띄운 뒤 `/health/ready`가 200을 돌려줄 때까지 기다리고, 그 다음 서버를 띄운다. 시한(60초) 안에 준비되지 않으면 이미 띄운 프로세스를 정리하고 실패한다. 최소 구성 스크립트는 이 기다림을 하지 않으므로(3.3.3절) 직접 확인해야 한다. 집필 중 직접 띄운 순서와 걸린 시간은 이렇다. DBWorker 1.3초, CharacterInfo 1.1초, Login 1.1초, Field 1.1초, Gateway 1.1초(프로세스를 띄우고 첫 200을 받기까지, SQLite 개발 DB, 같은 머신).

### 3.10.2 등록소: "나 여기 있다"를 15초짜리 키로

Gateway의 설정 어디에도 Field 주소가 없다. 어떻게 찾는가? Field가 스스로 Redis에 올리고 Gateway가 그것을 읽는다. 등록소의 키 규칙과 수명은 한 파일의 첫머리에 있다.

```csharp
    /// <summary>등록이 살아 있는 시간. 심장 박동 주기의 세 배로 잡아, 한두 번 놓쳐도 사라지지 않게 한다.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private static string DetailKey(int worldId, string role, string serviceId) => $"service:{worldId}:{role}:{serviceId}";
    private static string IndexKey(int worldId, string role) => $"service-index:{worldId}:{role}";
```
*`SharedDiscovery/ServiceRegistry.cs:30-36`*

수명은 15초이고, 올리는 주기는 그 **3분의 1**이다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        registry.Announce(Current());
        logger.LogInformation("Service announced. Role={Role} Service={ServiceId} Channel={ChannelId}",
            registration.Role, registration.ServiceId, registration.ChannelId);
        using var timer = new PeriodicTimer(Lifetime / 3);
        try
        {
            while (await timer.WaitForNextTickAsync(token)) registry.Announce(Current());
        }
        catch (OperationCanceledException) { }
    }
```
*`SharedDiscovery/ServiceHeartbeat.cs:29-40`*

주기가 TTL의 3분의 1이어서 Redis가 잠깐 흔들려 한 번 놓쳐도 등록이 사라지지 않고, 프로세스가 정말 죽으면 15초 안에 사라진다. 이 규칙이 서버 둘의 대화를 이렇게 만든다.

```mermaid
sequenceDiagram
  autonumber
  participant F as Field
  participant R as Redis 등록소
  participant G as Gateway
  participant L as Login
  F->>R: 기동 직후 Announce<br/>service:1:field:… (TTL 15초)
  loop 5초마다
    F->>R: 같은 키로 TTL 갱신
  end
  loop 3초마다
    G->>R: service-index:1:field 읽기
  end
  Note over G: "Field routes changed. Count=1<br/>Routes=map1/ch1=field-world-1-map-1"
  G->>F: TCP 링크 연결 ("Field link starting")
  L->>R: WorldList 때 열린 채널 읽기
  Note over L: channels 목록에 1이 나타난다
  Note over F: 죽으면 갱신이 끊기고<br/>15초 뒤 키가 사라진다
```

이 순서를 집필 중 직접 확인했다. 최소 구성에서 Field가 `Service announced. Role=field Service=field-world-1-map-1 Channel=1`을 남긴 1초쯤 뒤 Gateway가 `Field routes changed. Count=1 Routes=map1/ch1=field-world-1-map-1`을 남기고 `Field link starting`으로 링크를 열었다. Redis의 값은 서버가 올린 JSON 그대로 읽힌다(출력이며 저장소 파일이 아니다).

```json
{"role":"field","serviceId":"field-world-1-map-1","worldId":1,"channelId":1,"mapIds":[1],"httpBaseUrl":"http://127.0.0.1:6397/","tcpHost":"127.0.0.1","tcpPort":6395,"characters":0,"maxCharacters":200}
```

주소(`httpBaseUrl`, `tcpPort`)와 점유율(`characters`, `maxCharacters`)이 한 키에 같이 있다. Login이 `WorldList`에서 채널 목록을 돌려줄 수 있는 이유, 그리고 Field를 증설할 때 Gateway 설정을 고칠 필요가 없는 이유가 이 JSON이다. 등록소에 올라오는 역할은 `db-worker`, `field`, `npc` 셋이고(실제 키 목록으로 확인), Login·Gateway·CharacterInfo는 자기를 올리지 않고 읽기만 한다(CharacterInfo는 기동 때 한 번). 등록소의 전체 설계, 이중화, 증설 판단은 [31장](../part7-operations/ch31-scale-out.md)의 주제다.

---

## 3.11 실패했을 때 일어나는 일: 한 서버가 죽으면

상용 서버의 품질은 정상 경로가 아니라 이 절에서 갈린다. 먼저 한 장으로 본다. 행은 "죽는 서버", 열은 "무엇이 영향을 받는가"다. 동그라미가 채워진 것은 집필 중 직접 띄워 확인한 것이고, 빈 동그라미는 코드나 다른 장의 실험에서 도출한 것이다.

![서버별로 죽었을 때 새 로그인과 입장, 접속 중인 플레이, 저장과 보상, 되살아나는 길이 받는 영향을 색으로 보인 표](../images/ch03-failure-radius.svg)

표를 읽는 법의 요점은 두 가지다. 첫째, **영향 범위가 서버마다 크게 다르다.** Login, CharacterInfo, NPCServer가 죽어도 이미 접속한 사람의 플레이는 계속된다. Field가 죽으면 그 Field의 접속자가 전부 끊긴다. 둘째, **복구에 드는 일이 다르다.** Login이나 CharacterInfo는 다시 띄우면 끝이지만, Field는 죽은 시점의 lease가 DB에 남아 있고, Redis는 5초 넘게 멎으면 다른 서버까지 내려간다(25장에서 재현된 것을 옮겼다). 아래는 직접 해 본 두 실험의 기록이다.

### 3.11.1 DBWorker를 강제로 죽이면 (직접 실행)

최소 구성(3.14절)을 띄우고 DBWorker의 프로세스를 `taskkill /F`로 끝냈다. 정상 종료 절차가 없는 갑작스런 죽음이다.

| 확인한 것 | 결과 |
| --- | --- |
| 서버별 `/health/ready` | DBWorker는 응답 없음, **Field는 503**, CharacterInfo·Login·**Gateway·NPCServer는 200** |
| `CharacterList`, `EnterField` | 둘 다 `{"result":27}`(`CharacterServiceUnavailable`). 호출마다 약 3초(내부 HTTP 시한) 기다린 뒤 돌려준다 |
| `WorldList` | **여전히 성공.** 월드 1의 채널 목록도 그대로. 이 응답은 Master DB 표와 등록소에서만 나오기 때문이다 |
| Redis의 DBWorker 등록 키 | 약 40초 뒤 확인했을 때 사라져 있었다(TTL 15초). Field의 등록 키는 계속 있었다 |
| 복구 | 같은 포트로 DBWorker를 다시 띄우자 재기동 후 10초쯤 안에 모든 서버가 200. `CharacterList`와 `EnterField`가 다시 성공. **CharacterInfo와 Field를 다시 띄우지 않았다** |

눈에 띄는 것이 둘 있다. 하나는 Field는 `ready`가 503인데 **Gateway는 200**이라는 점이다. Gateway의 준비 조건은 Redis와 Field 링크 연결뿐이고(3.8.1절), DBWorker가 없어 입장이 어차피 실패하는 상태는 Gateway가 알 수 없다. 이 상태로는 앞단이 Gateway에 계속 새 접속을 보낸다. 입장 실패가 사용자에게 가는 길이 이 상태의 증상이다. 다른 하나는 복구가 **자동**이었다는 점이다. 서버끼리 주소를 설정으로 고정해 두었다면 새 주소 때문에 모든 서버를 다시 띄웠을 텐데, 같은 포트로 돌아왔기에 CharacterInfo가 기동 때 읽어 둔 주소가 여전히 맞았다(3.8.3절). 포트가 다른 곳에 새로 뜨는 경우에 CharacterInfo가 새 주소를 찾아내는지는 확인하지 않았다. 코드상 CharacterInfo는 기동 때 한 번만 등록소에서 찾으므로 다시 띄워야 할 것으로 **도출**된다.

이 실험은 26장이 정밀하게 잰 DBWorker 정지 실험(저장 레인이 차오르고 입장 레인은 3초에 한 건씩 줄어든다)과 같은 현상의 바깥쪽 모습이다. 안쪽(큐와 배압)은 [26장](../part6-concurrency/ch26-actor-queue-backpressure.md)이 다룬다.

### 3.11.2 Field를 강제로 죽이면 (직접 실행)

이번에는 접속한 사람이 있는 상태에서 Field를 죽였다. 캐릭터가 입장해 있는 동안 Field 프로세스를 강제 종료했다(DB의 `OwnerEpoch`는 입장하며 2가 되어 있었다).

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant G as Gateway
  participant R as Redis
  participant F as Field
  participant B as Game DB
  Note over F: t0 강제 종료
  F--xG: TCP 링크가 끊긴다
  G->>C: 6ms 뒤 연결을 닫는다<br/>(세션 해제 사유 ServerClosing)
  loop 3초마다
    G->>F: 링크 재연결 시도
    F--xG: 연결 거부
  end
  Note over G: /health/ready 503 (field-links)
  Note over R: online-account 키가 5초 안에 사라진다
  Note over B: CharacterRuntime.OwnerId가 그대로<br/>lease 시각만 남는다
  Note over R: 15초 뒤 Field의 등록 키가 만료되어<br/>WorldList의 채널이 비고 EnterField가 25
  Note over F: 다시 띄운다
  F->>R: 등록
  G->>F: 3초 주기 발견으로 링크 재연결<br/>12초 안에 ready 200
  C->>G: 다시 입장
  G->>F: join
  F->>B: writer lease 획득 (OwnerEpoch 2에서 3으로)
```

시간 순서를 숫자로 적으면 이렇다.

| 시각 | 사건 | 근거 |
| --- | --- | --- |
| t0 | Field를 `taskkill /F` | 실험자 |
| t0 + 6ms | Gateway가 링크 끊김을 알고 그 링크의 세션을 `ServerClosing`으로 해제, 클라이언트의 TCP 연결이 끊김(클라이언트 쪽 읽기가 스트림 끝을 만났다) | Gateway 로그 |
| 이후 3초마다 | `Field game link disconnected`와 연결 거부 | Gateway 로그 |
| t0 + 3~5초 | `/health/ready`가 503(`field-links` Unhealthy). `online-account:1`이 이미 없다 | 직접 조회 |
| t0 + 25초 이후에도 | **Gateway `/health/ready`가 계속 503**이었다. 등록이 사라진 뒤에도 표가 비워지지 않았다 | 직접 조회 |
| t0 + 37초 | `WorldList`가 `"channels":[]`, `EnterField`가 `result 25`(`InvalidWorld`). 이 시각에 처음 확인했고, 등록 TTL(15초)이 지났으니 그 전부터 비었을 것으로 도출한다 | 직접 호출 |
| DB | `OwnerId`가 죽은 Field의 값 그대로, `OwnerEpoch` 2, 만료 시각은 지난 뒤에도 값이 남음. 만료는 다음 획득 때 판정된다 | 직접 조회 |
| 재기동 후 12초 안에 | Field와 Gateway가 모두 `ready` 200 | 직접 조회 |
| 재입장 | `FieldEnterResponse`의 스폰 위치가 x=1936이었다. 이 세션을 시작한 위치(앞선 퇴장에서 저장된 1741)보다 크므로 그 세션 중에 저장된 값, 곧 **죽기 전 마지막 주기 저장분**이다. 그리고 `OwnerEpoch`가 **3**이 되었다 | 클라이언트 출력, DB |

이 실험에서 배울 것 다섯 가지를 적는다.

1. **죽음은 링크 끊김으로 빠르게 퍼진다.** Gateway는 Field의 연결이 끊어지는 순간 그 Field에 있던 사람을 모두 내보낸다. 클라이언트의 입장에서는 소켓이 갑자기 닫힌다. 재접속의 길은 [11장](../part3-entry/ch11-session-lifecycle.md)이 다룬다.
2. **잃는 것은 마지막 저장 이후뿐이다.** 재입장 위치가 죽기 직전이 아니라 "마지막 주기 저장" 위치였다. 5초 주기 저장이므로 최대 5초분을 잃을 수 있다. 상태의 권위가 Field 메모리에 있기 때문이다(3.4.1절). 보상처럼 한 번도 잃으면 안 되는 것은 주기 저장이 아니라 트랜잭션으로 즉시 DB에 간다(3.5.3절, [19장](../part5-content/ch19-combat-growth.md)).
3. **writer lease는 죽은 주인의 이름을 남긴다.** `OwnerId`는 지워지지 않고 만료 시각만 지나간다. 다음 Field가 획득할 때 시각을 보고 가져가며 **epoch가 하나 오른다**. 늦게 깨어난 옛 Field가 있다면 번호가 달라 저장이 거절된다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)). 이 숫자 하나가 "쓰는 곳은 하나"라는 약속을 지킨다.
4. **등록이 live만 뜻한다.** Field가 DBWorker 없이도 등록소에 올라 있고(3.11.1절), 죽은 뒤에도 TTL 동안은 등록이 남는다. 그리고 등록이 사라져도 Gateway의 라우트 표는 비워지지 않아 `ready`가 돌아오지 않았다. [31장](../part7-operations/ch31-scale-out.md) 31.10절의 ①과 ⑤가 이미 적어 둔 약점이다. 이 실험이 그 현상을 눈으로 확인한 셈이다.
5. **복구가 빠른 이유는 설정이 없어서다.** Field를 같은 포트로 다시 띄우자 Gateway가 3초 주기의 발견으로 알아서 다시 링크를 맺었다. 새 Field를 붙이는 데 Gateway를 건드릴 필요가 없는 이유와 같다.

### 3.11.3 나머지 서버

위 그림의 나머지 행은 직접 재현하지 않았고 근거를 달리 적었다.

| 죽는 서버 | 영향 | 근거 |
| --- | --- | --- |
| Redis | 5초 넘게 멎으면 Field·DBWorker·NPCServer가 스스로 종료한다. 종료 코드가 0이라 재시작 정책에 따라 되살아나지 않을 수 있다 | [25장](../part6-concurrency/ch25-async-task-cancel.md)이 `CLIENT PAUSE`로 재현 |
| Gateway | 그 Gateway의 접속자가 끊긴다. Field는 갱신이 끊긴 입장을 15초 뒤 저장하고 반납한다. 정상 종료(drain)라면 입장을 다른 Gateway에 넘긴다 | [10장](../part3-entry/ch10-gateway-field-entry.md), [11장](../part3-entry/ch11-session-lifecycle.md) |
| LoginServer | 새 로그인만 막힌다. Gateway와 Field는 Login을 부르지 않는다 | 코드(두 서버의 HTTP 호출 대상은 Field와 DBWorker뿐) |
| CharacterInfo | 목록·생성·입장이 막힌다. 접속 중인 플레이는 그대로다 | 코드, Login이 의존 |
| NPCServer | 기본 구성에서는 하는 일이 없어 영향이 없다. Field 없는 맵이 있다면 그 맵의 NPC가 약 19초 멈추고 다른 NPCServer가 인계한다 | [17장](../part4-field/ch17-npc.md)이 실측 |

---

## 3.12 이 구조의 약한 고리와 상용과의 거리

뒤 장들이 코드를 파고들며 찾은 "가장 약한 곳"을 한 표로 모았다. 어느 하나를 고치는 법이 아니라, 지도 위에서 **어디가 가늘게 이어져 있는지**를 먼저 보는 것이 목적이다.

| # | 약한 고리 | 무슨 일이 생기나 | 근거와 자세히 |
| --- | --- | --- | --- |
| 1 | **Redis 한 대가 단일 장애점** | 등록소만 이중화할 수 있고 티켓·lease·대기열은 그럴 수 없다. 5초 넘게 멎으면 Field·DBWorker·NPCServer가 내려간다 | [31장 31.8절](../part7-operations/ch31-scale-out.md), [25장 W1](../part6-concurrency/ch25-async-task-cancel.md) |
| 2 | **월드마다 DBWorker 한 레인** | 저장·보상·입장이 한 곳을 지난다. 멎으면 입장 레인이 최악 192초 막힐 수 있고 레인 큐가 호출자의 취소를 모른다 | [26장](../part6-concurrency/ch26-actor-queue-backpressure.md), 3.11.1절 |
| 3 | **Field 한 프로세스가 (맵, 채널)의 살아 있는 상태를 혼자 쥔다** | 죽으면 접속자 전원이 끊기고 마지막 저장 이후를 잃는다. lease 만료까지 같은 캐릭터가 다른 곳에서 쓰일 수 없다 | 3.11.2절, [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md) |
| 4 | **등록이 "살아 있음"이지 "일할 수 있음"이 아니다** | DBWorker 없는 Field도 라우팅 대상이다. Field가 모두 사라져도 Gateway 라우트 표는 비워지지 않아 `ready`가 돌아오지 않는다 | [31장 31.10절 ①⑤](../part7-operations/ch31-scale-out.md), 3.11.2절 |
| 5 | **클라이언트가 아는 Gateway 주소가 월드당 하나** | Login이 Master DB의 월드 표 한 줄을 돌려준다. Gateway를 여러 대 띄워도 로그인 경로로는 한 대만 쓰인다 | [31장 31.10절 ⑬](../part7-operations/ch31-scale-out.md), 3.5.1절 |
| 6 | **캐릭터 단위 샤딩이 없다** | 월드의 Game DB 하나가 그 월드의 모든 캐릭터를 쥔다. 월드를 늘려 풀 뿐 한 월드는 DB 한 대가 한계다 | [31장 31.7절](../part7-operations/ch31-scale-out.md), [샤딩 범위](../../docs/production-gap.md#sharding-scope) |
| 7 | **종료 순서가 스크립트로 보장되지 않는다** | 접속자가 있는 정상 종료에서 일부 저장이 실패(`Failed=`)로 끝나고 lease가 남을 수 있다 | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [18장](../part4-field/ch18-transition-leave-save.md) |
| 8 | **`ready`가 의존성 전체를 보지 않는다** | DBWorker가 없어도 Gateway는 `ready` 200이다(3.11.1절). 앞단이 입장이 안 되는 Gateway로 새 접속을 보낸다 | 이 장의 실험 |
| 9 | **설정을 사람이 맞춘다** | NPCServer의 `ActiveMapIds`와 Field의 `ServedMapIds`가 같은 집합이어야 하는데 서버가 확인하지 않는다 | [17장](../part4-field/ch17-npc.md), 3.13.3절 |

가장 위의 둘이 이 구조의 천장이다. 서버를 아무리 나눠도 Redis와 월드당 DBWorker가 **공유되는 하나**이기 때문이다. 이 둘을 어떻게 풀지(Redis Sentinel·Cluster, DB 읽기 복제와 샤딩, DBWorker 이중화)는 상용에서 가장 먼저 부딪히는 문제이고, 이 저장소는 그 앞까지만 와 있다는 것이 `production-gap`의 정직한 요약이다.

### 상용과의 거리

이 저장소는 목적(상용 품질의 학습)에 비해 "하지 않기로 한 것"을 문서에 적어 두었다([production-gap](../../docs/production-gap.md)). 이 장의 눈으로 추리면 크게 세 가지다. 첫째, **오케스트레이터가 없다.** 15개 프로세스를 PowerShell 스크립트가 띄우고 `PID` 파일로 관리한다. 상용에서는 쿠버네티스나 클라우드의 자동 확장 그룹이 "몇 대를 어디에 어떤 주소로"를 맡고 서비스 메시가 호출을 중개한다. 이 저장소의 등록소와 증설 판단기는 그 입력과 규칙을 만드는 데까지만 쓸 수 있다([31장](../part7-operations/ch31-scale-out.md)). 둘째, **인프라 이중화가 없다.** 단일 Redis, 월드당 하나의 DB, 한 머신에서 도는 시험이 전부다. 셋째, **리전이 하나다.** 지역 분산은 앞으로도 하지 않는다고 적혀 있다. 반면 이 장의 구조(공개 진입점 둘, DB 접근 한 곳, 서버 쌍마다 다른 키, 원본 하나에 쓰는 곳 하나, 등록소로 서로 찾기)는 상용 서버의 뼈대와 같은 모양이다. 거리를 정리한 장이 [36장](../part7-operations/ch36-failures-vs-production.md)이다.

---

## 3.13 이 저장소가 단순화한 것과 못 한 것, 문서와 코드의 불일치

### 3.13.1 학습용으로 단순화했거나 하지 않은 것

- **로컬은 한 머신에 서버 15개, Redis 한 대, SQLite 파일 다섯 개다.** 운영의 MySQL·PostgreSQL 조합은 같은 HTTP 계약으로 돌지만 이 장의 실험은 SQLite만 썼다([30장](../part7-operations/ch30-db-layer-migration.md)).
- **프로세스 관리는 스크립트다.** 컨테이너는 쓰지 않는다. 배포 경로는 `tools/deploy/*` 하나이고 `deployment.json`은 월드 1만 담는다(3.3.3절).
- **서버 간 TLS와 클라이언트 구간 암호화는 설정이 있을 때만 켜진다.** `Start-Servers.ps1`은 개발용 인증서를 만들어 켜 주지만 `Start-MinimalServers.ps1`은 끈 채로 평문으로 뜬다(`ClientLinkEncryption=False`가 Gateway 로그에 찍혔다).
- **이 장의 그림은 서버 사이 호출을 "대표 경로"만 그렸다.** 운영 API(`/ops/*`), 접속 대기열(SSE), 파티·채팅의 세부 경로는 일부러 뺐다([11장](../part3-entry/ch11-session-lifecycle.md), [22장](../part5-content/ch22-quest-trade-party-chat.md), [33장](../part7-operations/ch33-deploy-shutdown-backup.md)).

### 3.13.2 문서와 코드가 어긋나는 곳

| # | 문서·주석의 말 | 코드의 사실 |
| --- | --- | --- |
| A | architecture.md 75행: "NPCServer는 월드별 owner 임대를 얻은 단일 프로세스만"이라 하고 271행은 "맵 단위"라 한다. 두 줄이 서로 맞지 않는다 | 임대는 **맵 단위**다(`NpcMapLease`). 17장이 같은 지적을 먼저 했다 |
| B | architecture.md 271행: "여러 인스턴스가 맵을 나눠 맡고" | 임대 단위가 맵일 뿐 나눠 맡는 코드는 없고 먼저 뜬 서버가 맡을 수 있는 맵을 전부 가져간다([17장](../part4-field/ch17-npc.md), [31장](../part7-operations/ch31-scale-out.md)) |
| C | architecture.md의 "전체 구성" 다이어그램 | Login이 등록소를 읽는 선, Gateway→DBWorker(소셜·랭킹·게임 로그), Field·NPC·DBWorker→Redis(등록소)가 없다. 이 장 3.2.1·3.6절의 그림이 채웠다 |
| D | architecture.md의 "Token Redis", "Character Redis", "Discovery Redis" | 설정 항목이 따로 있을 뿐 로컬은 한 인스턴스다(3.4.3절) |
| E | architecture.md의 표 "NPCServer: (외부 노출 없음)" | 게임용 엔드포인트가 없다는 뜻으로는 맞지만 `/health`, `/metrics`, `/internal/shutdown`은 열려 있다(`NPCServer/Program.cs:70-73`) |

### 3.13.3 코드에서 찾은 약점 (이 장 기준, 우선순위순)

| # | 약점 | 확인 | 영향 |
| --- | --- | --- | --- |
| 1 | **Field의 게임 링크 포트가 모든 네트워크 인터페이스에 열린다.** `new TcpListener(IPAddress.Any, …)`(`FieldServer/Networking/FieldGameServer.cs:30`)이고 실행 중 `netstat`에 `0.0.0.0:{게임 링크 포트}`로 보였다. 반면 관리 HTTP는 `127.0.0.1`에 열린다. 링크의 인증은 서버 간 키와 서비스 식별 확인이고 TLS는 설정이 있을 때만 켜진다 | 직접 확인 | 운영에서 방화벽이 이 포트를 막아 주지 않으면 같은 네트워크의 누구나 링크에 접속을 시도할 수 있다. `deployment.json`은 서버 간 TLS를 주입하지 않는다는 점이 겹친다([33장](../part7-operations/ch33-deploy-shutdown-backup.md)) |
| 2 | **NPCServer 설정과 Field 설정을 사람이 맞춘다.** 최소 구성에서 Field는 맵 1만 맡는데 NPCServer 로그는 `ActiveMaps=1,2,3,4`로 "모든 맵을 Field가 소유한다"고 읽고 일을 하지 않았다 | 직접 확인 | 맵 2~4의 NPC를 아무도 맡지 않는 배치가 된다. 그 맵을 맡은 Field도 없으므로 포탈로 그 맵에 들어가려는 캐릭터는 갈 곳이 없다(18장이 찾은 "목적지 Field가 없는 포탈" 문제, [18장](../part4-field/ch18-transition-leave-save.md)) |
| 3 | **`ready`가 일하러 올 수 있음을 뜻하지 않는다.** DBWorker가 없어도 Gateway는 200이다 | 직접 확인 | 3.11.1절의 8번 약한 고리 |
| 4 | **최소 구성 스크립트가 준비를 기다리지 않고 포트가 고정이다.** 다른 프로세스가 같은 포트를 쓰고 있으면 로그에서만 알 수 있다 | 스크립트 읽기, 충돌은 도출 | 첫 실습에서 "분명히 띄웠는데 안 된다"의 흔한 원인이다 |
| 5 | **Field가 모두 사라져도 Gateway의 준비가 돌아오지 않는다.** 등록이 사라진 뒤에도 라우트 표가 남아 25초 뒤에도 503이었다 | 직접 확인(31장 ⑤와 같은 현상) | 서버를 다시 띄우지 않으면 Gateway가 영구히 준비 안 됨으로 남는다 |

---

## 3.14 직접 해 보기

이 장의 실습은 **서버를 직접 띄우고 지도와 대조하는 일**이다. 최소 구성 6프로세스(3.3.3절)를 기준으로 한다. 15개 전체 기동(`Start-Servers.ps1`)은 인증서 생성과 TLS까지 포함하고 시간이 걸리므로 이 장에서는 **읽기만** 한다(실습 8).

> **이 절의 관찰 결과를 어떻게 읽는가.** 집필 중 직접 실행해 얻은 것에는 **[직접 실행]**, 코드와 설정에서 도출한 기대값에는 **[도출]**을 붙였다. 직접 실행은 다른 작업과 포트가 겹치지 않도록 **Redis·서버 포트를 6391~6399, 7393으로 바꾸고** 최소 구성과 같은 환경 변수를 직접 걸어 서버 여섯 개를 띄웠다(`Start-MinimalServers.ps1` 자체는 실행하지 않았다). 그래서 아래 기본 포트(25211 등)로 나오는 값은 [도출]이고, 포트 외의 출력은 같다. 로그 시각과 해시는 실행마다 다르다.

### 실습 준비

```powershell
dotnet build MMORPG.slnx -c Debug
# Redis를 준비한다(README의 0단계). 6379가 아니면 주소를 알려 준다
$env:MMORPG_REDIS = "127.0.0.1:6379"
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
```

Redis는 WSL 안에서 쓰는 경우가 많다. 이 명령들은 `wsl redis-cli -p 6379 …`처럼 `wsl`을 앞에 붙이면 Windows PowerShell에서 그대로 돈다.

### 실습 1. 최소 구성 6프로세스를 띄우고 준비를 기다린다

```powershell
./tools/local/Start-MinimalServers.ps1 -SkipChecks
```

이 스크립트는 프로세스를 띄우기만 하고 **준비를 기다리지 않는다**(3.3.3절). 아래 반복문이 서버마다 `/health/ready`가 200이 될 때까지 기다린다.

```powershell
$ports = [ordered]@{ login = 25211; "character-info" = 25212; "db-worker" = 25213; field = 25218; gateway = 26215; npc = 25230 }
foreach ($name in $ports.Keys) {
  $url = "http://127.0.0.1:$($ports[$name])/health/ready"
  for ($i = 0; $i -lt 40; $i++) {
    try { $status = (Invoke-WebRequest $url -UseBasicParsing -TimeoutSec 2).StatusCode } catch { $status = 0 }
    if ($status -eq 200) { break }
    Start-Sleep -Milliseconds 500
  }
  "{0,-15} {1} {2}" -f $name, $ports[$name], $status
}
```

**[직접 실행]** 여섯 서버(포트만 다르다)가 모두 200이었고, 서버마다 프로세스를 띄운 뒤 첫 200까지 0.8~1.5초가 걸렸다. NPCServer는 200이지만 일을 하지 않는다. 확인하려면 로그를 본다.

```powershell
Select-String -Path .local-data/server-logs/npc-world-1.stdout.log -Pattern "NPC has no map to own"
```

**[직접 실행]** `NPC has no map to own; every map is owned by a Field. ActiveMaps=1,2,3,4`가 나왔다. 최소 구성의 Field는 맵 1만 맡는데도 그렇다. 3.13.3절의 약점 2번이다.

### 실습 2. 포트 지도와 대조하기

```powershell
Get-NetTCPConnection -State Listen | Where-Object { $_.LocalPort -in (25211..25230 + 26215) } |
  Sort-Object LocalPort | Select-Object LocalAddress, LocalPort, OwningProcess
```

**[직접 실행]** (6390번대로 바꾼 포트에서) Gateway의 TCP 포트와 Field의 게임 링크 포트가 `0.0.0.0`, 나머지(Field와 Gateway의 관리 HTTP, CharacterInfo, DBWorker, 그리고 내가 `ServerAddress`를 바꾼 Login)는 `127.0.0.1`이었다. **[도출]** 기본 설정의 Login(`http://0.0.0.0:25211`)은 `0.0.0.0`으로 열릴 것이다. 같은 프로세스 번호가 두 포트에 나타나는 것(Field는 관리 포트와 링크 포트, Gateway는 TCP 포트와 관리 포트)이 3.2.3절의 "Gateway만 포트가 둘"과 대응하는지 확인해 보라. 그리고 `0.0.0.0`에 열린 Field 링크 포트가 3.13.3절의 약점 1번이다.

### 실습 3. Redis를 둘러본다: 등록소와 입장 전 상태

```powershell
wsl redis-cli -p 6379 --scan --pattern "service*"
wsl redis-cli -p 6379 get "service:1:field:field-world-1-map-1"
wsl redis-cli -p 6379 pttl "service:1:field:field-world-1-map-1"
```

**[직접 실행]** 기동 직후 `service:1:db-worker:…`, `service:1:field:…`와 색인 `service-index:1:db-worker`, `service-index:1:field`가 있었다(NPCServer를 함께 띄웠다면 `…:npc:…`와 `service-index:1:npc`도 있다). Field의 값은 3.10.2절의 JSON이었고, `pttl`은 15,000 이하에서 5초마다 다시 15,000 가까이로 오르내렸다(값을 몇 번 읽어 보라). 등록소에 Login, Gateway, CharacterInfo는 없다.

### 실습 4. HTTP로 입장 직전까지 따라가기 (경로 1의 1~8단계)

```powershell
$login = "http://127.0.0.1:25211"
function Call($path, $body) { Invoke-RestMethod -Method Post -Uri "$login/$path" -ContentType "application/json" -Body ($body | ConvertTo-Json -Depth 5) }
$email = "ch03-$([guid]::NewGuid().ToString('N').Substring(0,6))@example.com"
Call CreateAccount @{ email = $email; password = "pass12345" } | ConvertTo-Json -Compress
$auth = Call Login @{ email = $email; password = "pass12345"; clientVersion = "1.3.1" }
$a = @{ accountId = $auth.accountId; authToken = $auth.authToken }
(Call WorldList $a).worldList | ConvertTo-Json -Compress
$look = (Call CharacterCreationDefaults $a).defaults
$nick = "h" + [guid]::NewGuid().ToString("N").Substring(0, 6)
Call CreateCharacter ($a + @{ worldId = 1; createCharacterInfo = @{ nickname = $nick; bodyType = 1; classCode = 2; eye = 0; hairStyle = $look.hairStyle; mustache = $look.mustache; cloak = $look.cloak; pants = $look.pants; dress = $look.dress; armor = $look.armor; helmet = $look.helmet } }) | ConvertTo-Json -Compress
Call CharacterList ($a + @{ worldId = 1 }) | ConvertTo-Json -Compress -Depth 4
$enter = Call EnterField ($a + @{ worldId = 1; nickName = $nick; channelId = 1 })
$enter | ConvertTo-Json -Compress
wsl redis-cli -p 6379 --scan --pattern "field-ticket*"
```

**[직접 실행]** 응답 요지는 다음과 같았다(`clientVersion`은 `ClientAccess:MinimumClientVersion` 이상이어야 한다).

```text
{"result":0}
[{"name":"Development World 1","id":1,"channels":[1]},{"name":"Development World 2","id":2,"channels":[]}]
{"result":0}
{"characterInfoList":[{"characterId":2,"level":1,"nickName":"hc20feb", …
{"result":0,"enterFieldToken":"eut5x5sm…","worldAddressIp":"127.0.0.1","worldAddressPort":"25215","channelId":1,"queuePosition":0}
field-ticket:99df56843d3d5aaf7dfe72eaec1795c57c3b461bad01d2b8549af536186804ec
```

(이 출력은 서버가 돌려준 값을 옮긴 것이며 저장소 파일이 아니다.) 확인할 것 셋. 월드 2의 `channels`가 비어 있다(Field가 없다). 응답의 `worldAddressPort`가 **내가 띄운 Gateway의 포트가 아니라** `data/master/world.csv`의 25215다(3.5.1절). 티켓 키가 원문이 아니라 64자 해시이고 TTL이 30초다(`pttl`로 확인). 같은 닉네임으로 다른 계정이 캐릭터를 만들면 `result 29`가 돌아왔으니, 닉네임은 임의로 만든다([8장](../part3-entry/ch08-world-character.md)).

### 실습 5. (선택) TCP로 Gateway에 들어가 직접 이동해 보기

방금 받은 티켓은 30초 안에 한 번만 쓸 수 있다. 그 티켓으로 Gateway에 접속해 `LoginRequest`를 보내 `FieldEnterResponse`를 받고 이동 입력을 보내는 작은 콘솔 프로그램이 이 저장소에는 없다. 집필 중 **저장소 밖의 임시 프로젝트**로 만들어 썼다. 핵심 부분을 줄여 싣는다(저장소의 코드가 아니며 인용 검증 대상이 아니다). 이 프로젝트는 `SharedProtocol.dll`과 `MemoryPack.Core.dll`을 참조했고, Gateway를 평문(최소 구성)으로 띄웠기 때문에 손교환이 없다.

```csharp
// 저장소 밖 임시 프로그램의 핵심(요약본). 인자: 호스트 포트 계정ID 티켓
using var client = new TcpClient(); await client.ConnectAsync(host, port);
var stream = client.GetStream();

async Task SendAsync<T>(T packet, PacketId id) where T : PacketBase
{
    var bytes = MemoryPackSerializer.Serialize(packet);
    PacketHeader.Write(bytes, id);               // 6바이트 헤더: 길이, 번호, 버전 (4장)
    await stream.WriteAsync(bytes);
}
async Task<byte[]> ReceiveAsync()
{
    var header = new byte[PacketHeader.Size];
    await stream.ReadExactlyAsync(header);
    var packet = new byte[PacketHeader.ReadTotalSize(header)];
    header.CopyTo(packet, 0);
    await stream.ReadExactlyAsync(packet.AsMemory(header.Length));
    return packet;                                // 번호는 PacketHeader.ReadId(packet)
}

await SendAsync(new LoginRequest { AccountId = accountId, EnterFieldToken = ticket }, PacketId.LoginRequest);
// LoginResponse 다음에 FieldEnterResponse가 올 때까지 읽는다 ...
await SendAsync(new MoveInput { Sequence = 1, DirectionX = 1, DirectionY = 0 }, PacketId.MoveInput);
// 이후 EntityDelta가 계속 오는 것을 센다 ... 마지막에 LeaveFieldRequest를 보낸다
```

**[직접 실행]** 이 프로그램으로 얻은 값은 3.4.4절과 3.5절에 이미 옮겼다. 접속 후 `FieldEnterResponse`까지 316ms와 411ms, 8초 동안 `EntityDelta` 81건, 입장 중 Redis에 `online-account:1`·`online-character:1:1`·`online-nick:1:hero`·`world-online:1`이 생기고 퇴장하면 사라졌다. TestClient(`./TestClient/bin/Debug/TestClient.exe`)로도 같은 입장을 할 수 있고, 최소 구성은 인증서를 만들지 않으므로 지문 없이 http 주소로 접속한다([프로젝트 사용 안내](../../docs/usage.md)).

### 실습 6. 서버를 하나 죽여 보기: DBWorker

```powershell
$dbw = (Get-NetTCPConnection -LocalPort 25213 -State Listen).OwningProcess
Stop-Process -Id $dbw -Force
```

죽인 뒤 실습 1의 반복문을 다시 돌려 서버별 `ready`를 보고(DBWorker는 응답이 없어 `status 0`으로 나온다), 실습 4의 `CharacterList`와 `EnterField`를 불러 본다.

**[직접 실행]** Field만 503, 나머지는 200이었고 `CharacterList`와 `EnterField`가 `{"result":27}`이었다. `WorldList`는 계속 성공했다(3.11.1절).

되살릴 때는 **같은 포트**로 DBWorker를 다시 띄운다. `Start-MinimalServers.ps1`은 PID 기록이 남아 있으면 거절하므로 손으로 띄운다.

```powershell
$redis = if ($env:MMORPG_REDIS) { $env:MMORPG_REDIS } else { "127.0.0.1:6379" }
$k = & ./tools/local/Get-InternalKeyEnvironment.ps1 -BaseKey $env:MMORPG_INTERNAL_KEY
foreach ($n in $k.Keys) { [Environment]::SetEnvironmentVariable($n, $k[$n], "Process") }
$env:DBWorker__Redis = $redis
$env:RelationalDatabase__DataDirectory = (Resolve-Path .local-data/sqlite).Path   # 상대 경로로 두면 프로젝트 폴더 기준이 되어 DB를 못 찾는다
Push-Location DBWorkerServer
Start-Process dotnet -ArgumentList "bin/Debug/net10.0/DBWorkerServer.dll" -WindowStyle Hidden
Pop-Location
```

**[직접 실행]** 같은 방식(포트와 경로만 달랐다)으로 다시 띄우자 10초쯤 안에 모두 200이 되었고 `EnterField`가 성공했다. 다른 서버를 건드릴 필요가 없었다. 이 손 기동의 환경 변수 요령은 [17장](../part4-field/ch17-npc.md) 실습 3과 같다(`appsettings.json`을 현재 폴더에서 읽으므로 반드시 프로젝트 폴더에서 실행한다).

### 실습 7. 접속한 채로 Field를 죽여 보기

실습 5의 프로그램(또는 TestClient)으로 입장한 채로 Field 프로세스를 죽인다.

```powershell
$field = (Get-NetTCPConnection -LocalPort 25218 -State Listen).OwningProcess
Stop-Process -Id $field -Force
```

Gateway 로그에서 `Field game link disconnected`와 세션 해제(`ServerClosing`)를 찾고, 3.11.2절의 표를 따라 `/health/ready`, `online-account` 키, DB의 `CharacterRuntime`을 본다.

```powershell
wsl redis-cli -p 6379 pttl "online-account:2"      # 계정 번호는 실습 4의 $auth.accountId
python -c "import sqlite3; c=sqlite3.connect('file:.local-data/sqlite/game-world-1.db?mode=ro',uri=True); print(c.execute('select CharacterId,PositionX,StateVersion,OwnerEpoch,OwnerId,LeaseExpiresAtUnixMs from CharacterRuntime').fetchall())"
```

**[직접 실행]** 3.11.2절에 옮긴 대로였다. `OwnerId`가 죽은 Field의 값 그대로 남았고, Field를 다시 띄워 재입장하자 `OwnerEpoch`가 하나 올랐다. 되살릴 때는 `Stop-Servers.ps1`로 정리한 뒤 `Start-MinimalServers.ps1 -SkipChecks -SkipDatabaseInitialization`을 다시 실행하는 것이 가장 쉽다(**[도출]**, 이 순서로 다시 띄워 보지는 않았다).

### 실습 8. `Start-Servers.ps1`을 읽기만 한다

전체 기동은 하지 않고 스크립트가 띄우는 서버 수만 센다. 이것이 3.3.1절의 15다.

```powershell
(Select-String -Path tools/local/Start-Servers.ps1 -Pattern '^    Start-ServerProcess "').Count
(Select-String -Path tools/local/Start-Servers.ps1 -Pattern '^\s+Start-ServerProcess "').Count
```

**[직접 실행]** `15`와 `16`이 나왔다. 둘째 값이 하나 많은 것은 `-Map1Channels`가 3 이상일 때만 도는 반복문 안의 줄이다. 어떤 이름이 있는지 보고 싶으면 `ForEach-Object { ($_.Line.Trim() -split ' ')[1] }`를 이어 붙인다. 이어서 15개 이름을 3.3.1절의 표(공용 2, 월드 1에 8, 월드 2에 5)와 대조해 본다.

### 실습 9. 지도의 "DB를 여는 서버"를 코드로 확인한다

```powershell
$root = (Get-Location).Path
Get-ChildItem LoginServer, GatewayServer, FieldServer, NPCServer, CharacterInfoServer, DBWorkerServer -Recurse -Filter *.cs |
  Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' } |
  Select-String -Pattern 'Open(Read)?Async\("(\w+)"' |
  ForEach-Object { [pscustomobject]@{ Server = $_.Path.Substring($root.Length + 1).Split('\')[0]; Db = $_.Matches[0].Groups[2].Value } } |
  Group-Object Server, Db | Select-Object Count, Name
Select-String -Path */*.csproj -Pattern "SharedPersistence" | ForEach-Object { $_.Path.Substring($root.Length + 1) }
```

**[직접 실행]** 3.4.2절의 표 그대로였다. LoginServer는 Account 7, Log 5, Master 1이고 DBWorkerServer는 Game 33, Master 16, Log 2다. Gateway·Field·NPC·CharacterInfo는 한 줄도 없다. `SharedPersistence`를 참조하는 프로젝트 파일은 `DBWorkerServer`와 `LoginServer` 둘이었다.

### 실습 10. DB 표를 둘러본다

SQLite 파일은 서버가 쓰는 중에도 읽기 전용으로 열어 볼 수 있다(`mode=ro`). 파일마다 표 이름을 세고(3.4.2절의 표 수), 월드 표와 캐릭터의 writer lease를 읽는다.

```powershell
@'
import sqlite3, glob
for f in sorted(glob.glob(".local-data/sqlite/*.db")):
    c = sqlite3.connect("file:" + f + "?mode=ro", uri=True)
    t = [r[0] for r in c.execute("select name from sqlite_master where type='table' and name not like 'sqlite_%' and name <> 'SchemaMigration' order by 1")]
    print(f.split("/")[-1], len(t), ", ".join(t))
c = sqlite3.connect("file:.local-data/sqlite/master.db?mode=ro", uri=True)
print(c.execute("select * from World").fetchall())
c = sqlite3.connect("file:.local-data/sqlite/game-world-1.db?mode=ro", uri=True)
print(c.execute("select CharacterId, MapId, PositionX, OwnerEpoch, OwnerId from CharacterRuntime").fetchall())
'@ | python -
```

**[직접 실행]** (복사한 파일 경로만 달랐다) 표 수가 account 2, game-world-1·2 각 15, log 3, master 12로 3.4.2절과 같았다. `World` 표는 `(1, 'Development World 1', '127.0.0.1', '25215')`, `(2, 'Development World 2', '127.0.0.1', '25217')`로 Login이 클라이언트에 돌려주는 Gateway 주소의 원본이었다. 입장해 본 캐릭터의 `CharacterRuntime`은 `OwnerId`가 `None`(퇴장했으므로)이고 `OwnerEpoch`는 입장·강제 종료·재입장에 따라 올라가 있었다. `NpcSpawn`은 월드마다 16행이다(17장이 센 월드 1의 NPC 16마리와 같다).

### 도전 과제

- 실습 4에서 월드 2로 `CharacterList`와 `EnterField`를 불러 보라(`worldId = 2`). **[직접 실행]** 최소 구성에서는 둘 다 `result 27`이었다. `WorldList`에는 월드 2가 보이는데 왜 막히는가? `data/master/world.csv`, 등록소, CharacterInfo의 `Worlds` 설정을 보고 설명해 보라(3.3.3절 `deployment.json` 주석이 말한 "보이지만 입장할 서버가 없다"와 같은 종류의 현상이다. 15개 전체 구성에서는 결과가 다를 것이다).
- NPCServer를 다시 띄우되 `NPC__ActiveMapIds__0=1`과 `__1=1001`, `__2=1002`, `__3=1003`으로 덮어쓰면(17장 실습 3) 로그가 어떻게 바뀌는가? 3.13.3절 약점 2번이 사라지는 배치를 직접 만들어 보라.
- `data/master/world.csv`의 월드 1 포트를 25216(Gateway b)으로 바꿔 `Start-Servers.ps1` 구성에서 로그인하면 어느 Gateway로 접속하는가? 이 변경이 3.12절 5번 약한 고리와 어떻게 이어지는지 설명해 보라(저장소 파일을 바꾸므로 반드시 되돌린다).
- 실습 7에서 Field가 죽은 뒤 `OwnerEpoch`가 오르기 전에 **같은 캐릭터로 다른 Field(15개 전체 구성이라면 채널 2)에** 입장을 시도하면 어떻게 될지 예상해 보라(lease 만료 전과 후로 나눠서). 답은 [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)에 있다.

---

## 3.15 정리와 다음 장 연결

- **서버는 6종이고 공개 진입점은 둘이다.** Login(HTTPS)과 Gateway(TCP). 나머지는 서버끼리만 부르는 내부 서비스이고 호출자는 역할과 서버 쌍별 키로 자기를 밝힌다.
- **로컬 15프로세스는 같은 프로그램을 설정만 달리해 여러 번 띄운 것이다.** 월드 2개, 맵 묶음 2개 × 채널 2개의 Field 4대, Gateway 3대, 그리고 기본 구성에서 일하지 않는 NPCServer 2대가 들어 있다.
- **DB는 DBWorker(와 Account를 쓰는 Login)만 연다.** 나머지 서버는 DB 라이브러리를 참조조차 하지 않는다.
- **원본에는 쓰는 곳이 하나다.** DB는 영속 원본, Redis는 사라져도 되는 순간 상태, Field 메모리는 접속 중 캐릭터의 권위다. 이 세 층 사이의 약속이 6부의 주제다.
- **요청마다 길이 다르다.** 입장은 HTTP와 Redis와 TCP를 거치고, 이동은 TCP 링크 하나로 DB 없이 끝나며, 처치 보상은 틱 안의 판정과 틱 밖의 트랜잭션으로 나뉜다.
- **서버 사이의 수단은 네 가지(HTTP, TCP 링크, Redis, SQL)이고 고르는 기준이 있다.** 응답이 필요한 명령, 이어지는 흐름, 모르는 이에게 하는 방송, 사라져도 되는 공유 상태, 영속 원본이다.
- **한 서버가 죽었을 때의 반경이 다르다.** Login·CharacterInfo·NPCServer는 접속 중인 플레이를 건드리지 않고, DBWorker는 입장과 저장을 막고, Field는 그 채널의 접속자를 모두 끊는다. 약한 고리는 단일 Redis와 월드당 DBWorker다.

코드를 읽다 찾은 약점(Field 링크 포트가 모든 인터페이스에 열림, NPC 설정을 사람이 맞춤, `ready`가 의존성 전체를 보지 않음)은 3.13절에 적었다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전망 위에 두고, 기록해 두는 것**이다.

### 이 책을 어떻게 읽을 것인가

이 장의 지도와 4~36장의 연결은 다음과 같다. 순서대로 읽어도 되고 궁금한 칸에서 시작해도 된다.

| 부 | 장 | 이 장의 어느 칸에 대응하나 | 이럴 때 읽는다 |
| --- | --- | --- | --- |
| 2부 통신의 기초 | [4](../part2-network/ch04-packets.md), [5](../part2-network/ch05-connection-crypto.md), [6](../part2-network/ch06-shared-libraries.md)장 | 3.6 통신 수단, 3.9 공용 라이브러리 | 패킷 한 줄과 연결, 프로젝트 의존 관계가 궁금하다 |
| 3부 입장까지 | [7](../part3-entry/ch07-login-account.md)~[11](../part3-entry/ch11-session-lifecycle.md)장 | 3.5.1 경로 1 | 로그인부터 필드 입장, 재접속까지 |
| 4부 필드 안의 세계 | [12](../part4-field/ch12-tick-loop.md)~[18](../part4-field/ch18-transition-leave-save.md)장 | 3.5.2 경로 2, 3.8.6 Field | 틱, 이동, 시야, NPC, 맵 전이 |
| 5부 콘텐츠 | [19](../part5-content/ch19-combat-growth.md)~[23](../part5-content/ch23-data-pipeline.md)장 | 3.5.3 경로 3 | 전투·스킬·아이템·퀘스트·기획 데이터 |
| 6부 멀티스레드와 일관성 | [24](../part6-concurrency/ch24-thread-model.md)~[29](../part6-concurrency/ch29-concurrency-bugs.md)장 | 3.7.2 나눈 대가 | 스레드, lease·epoch, 트랜잭션, 실제 버그 |
| 7부 운영 | [30](../part7-operations/ch30-db-layer-migration.md)~[36](../part7-operations/ch36-failures-vs-production.md)장 | 3.4 DB, 3.10 등록소, 3.11 실패, 3.12 약한 고리 | DB, 확장, 관측, 배포, 보안, 테스트, 상용과의 거리 |

처음부터 끝까지 읽는 길, 입장까지만 읽는 길, 동시성·운영에 집중하는 길은 [1장 1.7.2절](ch01-welcome.md)에 정리되어 있다. 이 장의 지도에서 바로 출발하는 짧은 코스를 셋 덧붙인다. **요청 하나를 끝까지 따라가고 싶다면** 3장 → 7 → 8 → 9 → 10 → 12 → 14 → 16 → 19장. **동시성과 일관성이 궁금하다면** 3장 → 24 → 26 → 27 → 28 → 29장. **운영이 궁금하다면** 3장 → 32 → 33 → 31 → 30 → 34장이다.

다음 **4장 패킷과 프로토콜**은 이 장의 3.6절에서 "번호 체계가 셋"이라고만 말한 패킷을 바이트 단위로 푼다. 3.5.2절의 이동 한 걸음이 12바이트가 되는 이유, 6바이트 헤더, 서버와 클라이언트가 같은 순간에 바뀌지 않는다는 사실이 만드는 호환성 규칙이 거기서 나온다.

**함께 읽을 문서**: 서버 아키텍처, [학습 경로](../appendix/d-reading-map.md), [프로젝트 사용 안내](../../docs/usage.md), [확장](../part7-operations/ch31-scale-out.md), [상용과의 차이](../../docs/production-gap.md), [용어집](../appendix/a-glossary.md), [LoginServer HTTP API](../../LoginServer/docs/http-api.md), [GatewayServer 상세 아키텍처](../../GatewayServer/ARCHITECTURE.md).

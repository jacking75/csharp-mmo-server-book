# 확장 — 채널·서비스 디스커버리·DB·할당·대기열

로드맵 7단계(X01~X05)의 결과다. 이 단계의 공통 주제는 **"하나로 강제돼 있던 것을 여러 개로 푸는 것"**이다.
맵당 Field 하나, 월드당 NPCServer 하나, 설정에 박힌 주소 하나, 정원 없는 입장 — 넷 다 같은 종류의 제약이었다.

- 기준 시각: 2026-09-10
- 측정 환경: Windows 11, 12th Gen Intel Core i7-12700KF (12코어 20스레드), .NET 10.0.11, SQLite, 로컬 Redis 7.4.1(WSL2)

---

## 1. 채널과 인스턴스 (X01)

### 1.1 무엇이 막혀 있었나

`FieldRouteTable`이 `MapId → Field` 1:1 딕셔너리였다. 같은 맵에 Field를 둘 띄우면 시작할 때 라우트 검증에서 거부됐다.
그래서 **한 맵의 인원 상한이 곧 Field 한 대의 상한**이었고, 3단계에서 올린 `MaxCharacters=200`이 그대로 천장이었다.

### 1.2 지금의 모델

열쇠를 `(MapId, ChannelId)`로 바꿨다. 그것뿐이다. 채널과 인스턴스 던전을 서로 다른 장치로 만들지 않았다 —
**둘은 "같은 맵의 다른 사본"이라는 같은 물건이고, 다른 것은 누가 사본을 고르는가뿐이다.**

| | 보통 맵 | 인스턴스 맵 |
| --- | --- | --- |
| 사본을 고르는 쪽 | 사람 (월드 선택 화면) | 서버 (파티 단위 배정) |
| 이어짐 | 채널이 그대로 따라간다 | 파티가 같으면 같은 자리 |
| 자리 반납 | 없음 | TTL (아무도 갱신하지 않으면 풀린다) |
| 설정 | `data/maps/*.json` 의 `instanced: false` | `instanced: true` |

맵 자료에 플래그 하나(`instanced`)를 두고, `data/maps/2-training.json`을 인스턴스 맵으로 만들었다.

### 1.3 흐름

```
클라이언트                Login                 Gateway                    Field(맵,채널)
   |  WorldList             |                     |                          |
   |----------------------->|  등록소에서 채널 목록 |                          |
   |<-- channels [1,2] -----|                     |                          |
   |  EnterField(channel=2) |                     |                          |
   |----------------------->|  열린 채널인지 확인   |                          |
   |<-- ticket(ch=2) -------|                     |                          |
   |  LoginRequest(ticket)  |                     |                          |
   |------------------------------------------->  | 보통 맵: 티켓의 채널 그대로 |
   |                        |                     | 인스턴스 맵: 자리 배정      |
   |                        |                     |----- join(ch=2) -------->|
   |                        |                     |                          | 채널이 내 것인지 확인
   |<---------------------- FieldEnterResponse(channelId=2) -----------------|
```

**인스턴스 자리 배정**(`GatewayServer/Redis/InstanceStore.cs`)은 Redis가 주인이다. Gateway가 여러 대라
프로세스마다 따로 판정하면 같은 파티가 갈라진다.

```
주인 열쇠 = 파티가 있으면 p{partyId}, 없으면 c{characterId}
1) instance-of:{world}:{map}:{주인} 을 본다 → 쓰던 자리가 아직 내 것이면 그대로 쓴다
2) 아니면 채널을 차례로 SET NX 해서 먼저 잡히는 자리를 받는다
3) 다 찼으면 0 — 전이 자체를 시작하지 않는다
```

자리는 **세지 않고 TTL로 반납한다.** "마지막 한 명이 나갔는가"를 세면 Gateway가 죽는 순간 자리가 영영 잠긴다.
대신 자리를 쓰는 동안 Gateway의 lease 갱신 주기(기본 5초)가 TTL(60초)을 계속 밀어 준다. 아무도 없으면 아무도 밀지 않는다.

### 1.4 실측

로컬 토폴로지를 13프로세스에서 15프로세스로 늘렸다 — 월드 1의 맵 1·맵 2에 각각 2채널이다.

```
world 1 channels = [1,2]        (Field 4대)
world 2 channels = [1]          (Field 2대)
EnterField channel=1 -> result=0  assigned=1
EnterField channel=2 -> result=0  assigned=2
EnterField channel=9 -> result=34 (InvalidChannel)
EnterField channel=0 -> result=0  assigned=1   (서버가 고른다)
```

`tests/EndToEndChecks`의 채널 검사가 두 채널 각각으로 Gateway까지 붙어 입장 응답의 채널을 확인한다.
Field가 자기 채널이 아닌 입장을 거절하므로, **입장 응답의 채널이 요청과 같다는 것이 곧 라우팅이 맞았다는 증거**다.

인스턴스 배정은 포털로 맵 2에 들어간 뒤 Redis에서 확인했다 — `instance-slot:1:2:1` 의 값이 `c56`(솔로 캐릭터 56).

---

## 2. 서비스 디스커버리 (X02)

### 2.1 무엇이 막혀 있었나

Field 주소가 Gateway의 `appsettings.json`에 박혀 있었다. Field를 한 대 더 붙이려면 Gateway 설정을 고치고
**Gateway를 다시 띄워야** 했고, 그 순간 그 월드의 접속자가 전부 끊긴다. 증설이 곧 장애였다.

### 2.2 지금의 모델

Redis를 등록소로 쓴다. Consul·etcd가 아니라 Redis인 이유는 **이미 있기 때문**이다. 모든 서버가 이미 Redis를 보고,
계정 락·파티·랭킹이 그 위에 있다. 등록소 하나를 위해 새 미들웨어를 세우는 것은 배울 것보다 운영할 것이 더 늘어나는 선택이다.
대가는 명확하다 — **Redis가 죽으면 등록소도 함께 죽는다.** 그 사실은 [상용과의 차이](production-gap.md)에 적었다.

저장 구조는 둘이다.

| 열쇠 | 내용 | TTL |
| --- | --- | --- |
| `service:{world}:{role}:{serviceId}` | 등록 내용(JSON) | 15초 |
| `service-index:{world}:{role}` | 그 역할의 serviceId 집합 | 없음 |

색인을 따로 두는 이유는 조회에서 `SCAN`을 쓰지 않기 위해서다. SCAN은 키 공간 전체를 훑으므로 게임 트래픽이 도는
Redis에서 3초마다 돌릴 물건이 아니다. 대신 색인에 죽은 항목이 남을 수 있어, 조회할 때 내용이 사라진 항목을 함께 지운다.

심장 박동은 TTL의 3분의 1(5초)이다. Redis가 잠깐 흔들려 한 번을 놓쳐도 등록이 사라지지 않고,
프로세스가 정말 죽으면 15초 안에 사라진다. 정상 종료는 기다리지 않고 즉시 지운다.

| 역할 | 등록 | 조회 |
| --- | --- | --- |
| `field` | Field가 (월드, 채널, 맵 목록, HTTP, TCP)를 올린다 | Gateway가 3초마다 읽어 라우트 표를 갈아 끼운다 · Login이 채널 목록을 읽는다 |
| `db-worker` | DBWorker가 HTTP 주소를 올린다 | Field·Gateway·NPC·CharacterInfo가 **기동할 때 한 번** 읽는다 |
| `npc` | NPCServer가 담당 맵을 올린다 | (아직 읽는 쪽이 없다. 무엇이 떠 있는지 한곳에서 보기 위한 것이다) |

**Field 라우트만 동적이고 DBWorker 주소는 기동 시 한 번이다.** 의도한 차이다 —
Field는 늘었다 줄었다 하는 층이고, DBWorker는 샤드(월드 DB)의 주인이라 자리를 옮기는 것이 애초에 무중단 동작이 아니다.
설정에 남은 `DbWorkerUrl`은 등록소가 아직 비어 있는 첫 기동의 씨앗이다.

조회가 실패하면(Redis 장애) 라우트 표를 **비우지 않는다.** 등록소가 안 보이는 것과 Field가 죽은 것은 다른 사건인데,
표를 비우면 그 순간 모든 접속자가 끊긴다. Field가 정말 죽었다면 링크가 먼저 끊어져 그쪽 경로로 정리된다.

같은 `(맵, 채널)`을 두 프로세스가 주장하면 **둘 다 버린다.** 어느 쪽이 맞는지 알 방법이 없고,
아무 쪽이나 고르면 그 채널의 플레이어가 두 월드로 갈라진다.

### 2.3 링크 감시

`FieldGameConnectionManager`가 기동 때 한 번 작업을 만들던 것을 감시 루프로 바꿨다.
1초마다 발견된 라우트와 돌고 있는 링크를 비교해 **새로 띄우고 거둔다.** 주소가 바뀐 자리도 끊고 다시 맺는다 —
같은 (맵, 채널)에 다른 프로세스가 올라온 것이기 때문이다.

readiness는 "발견한 라우트에 전부 붙어 있는가"다. 하나도 발견하지 못한 Gateway는 준비되지 않은 것으로 본다 —
그 상태로 접속을 받아도 아무도 월드에 들여보낼 수 없다.

### 2.4 실측 — 무중단 증설·축소

Gateway를 만지지 않고 Field 한 대를 붙였다 뗐다.

```
before: world 1 channels = [1,2]
(3채널 Field 프로세스 기동)
after:  world 1 channels = [1,2,3]     gateway-world-1 ready: 200
(3채널 Field 프로세스 강제 종료)
after removal: world 1 channels = [1,2] gateway-world-1 ready: 200
```

강제 종료(정상 종료 절차 없음)에서도 15초 TTL 안에 등록이 사라지고 색인이 정리됐다.
그동안 Gateway는 한 번도 재시작하지 않았고 readiness가 내려간 적이 없다.

### 2.5 NPC 소유권을 맵 단위로

`NpcWorldLease`는 `Id CHECK(Id = 1)`로 행이 하나뿐이었다. 그래서 한 월드의 NPC를 프로세스 하나가 전부 맡거나
아무것도 못 맡거나 둘 중 하나였고, **NPCServer는 월드당 1대가 강제**였다.

`NpcMapLease(MapId PK, ...)`로 바꿨다(migration `0009_npc_map_lease`). NPCServer는 맵마다 따로 lease를 다투고,
맵 하나마다 독립된 사이클(획득 → 적재 → 순찰 → 반납)을 돈다. 여러 대가 맵을 나눠 맡고, 한 대가 죽으면 그 맵만 남은 대가 가져간다.

맡을 맵이 하나도 없는 경우(모든 맵을 Field가 소유하는 지금의 로컬 배치)는 **고장이 아니다.** readiness를 내리지 않고
"왜 아무 일도 안 하는가"를 로그로 남긴다.

---

## 3. DB 확장 (X03)

### 3.1 색인

`database/` 전체에 게임 DB 색인이 하나도 없었다(로그 DB에만 있었다). 실제 질의에서 나온 넷만 넣었다(migration `0008_indexes`).
쓰기 비용을 치르는 물건이라 "있으면 좋을 것 같은" 색인은 만들지 않았다.

| 색인 | 근거 질의 |
| --- | --- |
| `Character (AccountId, IsDelete, IsStatus)` | 캐릭터 목록·입장 |
| `CharacterItem (CharacterId, Status, Code)` | 인벤토리 조회 — 이 저장소에서 가장 자주 도는 질의(장비·상점·우편·거래·드롭) |
| `NpcSpawn (MapId, Enabled)` | Field 기동 시 자기 맵 배치 적재 |
| `Guild (LeaderCharacterId)` | 길드장 여부 판정 |

### 3.2 N+1 제거

`CharacterRepository.CreateAttemptAsync`가 캐릭터 하나를 만드는 데 **Game 연결에서 SQL 문 약 65개**를 돌렸다.
외형 아이템 7개와 장비 아이템 21개를 한 줄씩 넣고, 줄마다 생성된 키를 따로 물었기 때문이다(21 × 2 = 42).

지금은 여러 줄 `INSERT` 한 번과 키 조회 한 번이다.

| | 이전 | 지금 |
| --- | --- | --- |
| CharacterItem 삽입 | 7 + 21 | 1 |
| 생성된 키 조회 | 21 | 1 |
| CharacterEquipment 삽입 | 7 | 1 |
| CharacterSkill 삽입 | 습득 스킬 수만큼 | 1 |
| **Game 연결 SQL 문 합계** | **약 65** | **11** |

### 3.3 읽기 복제와 샤딩

`RelationalDatabaseOptions.ReadReplicas`에 논리 DB별 복제본 주소를 두면 `OpenReadAsync`가 그쪽으로 간다.
없으면 원본과 같다.

**복제본을 쓰는 곳은 Master DB 읽기뿐이다.** 복제는 항상 늦고, 늦어도 되는 자료는 기획 자료뿐이기 때문이다.
Game DB 읽기는 전부 원본으로 간다 — 캐릭터를 만들고 바로 목록을 다시 부르는 것 같은 "쓰고 바로 읽기"가 곳곳에 있다.

샤딩은 이미 있다. **월드가 샤드 키**이고, 월드마다 Game DB와 DBWorker가 한 벌씩이다(`game-world-1.db`, `game-world-2.db`).
이 구조의 다음 벽과 그것을 넘지 않은 이유는 [상용과의 차이](production-gap.md) 3절에 적었다.

### 3.4 커넥션 풀

`RelationalDatabase:MaxPoolSize`로 상한을 둔다(0이면 provider 기본값, SQLite에는 적용하지 않는다).
상한이 필요한 이유는 DB가 아니라 서버 쪽에 있다 — 풀이 무제한이면 DB가 느려진 순간 모든 요청이 새 연결을 열어
DB의 접속 상한을 먼저 밀어 버리고, 그때는 이미 회복 경로가 없다. 상한이 있으면 초과분은 풀에서 기다리다 타임아웃으로 떨어진다.
**그쪽이 다루기 쉬운 실패다.**

---

## 4. 할당과 측정 (X04)

### 4.1 먼저 재고 그다음 고쳤다

`tests/Benchmarks`(BenchmarkDotNet)를 만들고 고치기 전 구현을 **나란히 남겨** 비교했다.
비교 대상이 없으면 "빨라졌다"가 감상이 된다.

```
dotnet run -c Release --project tests/Benchmarks
```

### 4.2 SQL 식별자 치환

`DbCommand`를 만들 때마다 식별자 수만큼(저장소에 따라 55~70회) `Regex.Replace`를 돌렸다. SQL 문은 호출 지점마다
상수인데도 매번 처음부터 다시 계산한 셈이다. 지금은 (1) 식별자 묶음마다 정규식을 **하나**만 만들어 한 번에 훑고,
(2) 바꾼 결과를 캐시한다.

| Method | Mean | Allocated |
| --- | ---: | ---: |
| 고치기 전: 식별자마다 Regex.Replace | 103,883.27 ns | 275,328 B |
| 지금: 묶음당 정규식 하나 + 결과 캐시 | **76.16 ns** | **24 B** |

DB 왕복 하나마다 붙던 비용이다. 캐시에 상한(4,096개)을 두는 이유는 일부 SQL이 목록 길이에 따라 문자열이 달라지기 때문이다.
상한을 넘으면 캐시에 넣지 않고 계산만 한다 — 느려질 뿐 틀리지는 않는다.

### 4.3 서버 간 링크 프레임

시야 갱신 주기(100ms)마다 세션 수만큼 프레임이 오간다. 200명이면 초당 2,000개다. 프레임마다 배열이
보낼 때 하나, 받을 때 둘(헤더·본문) 생겼다. 링크의 송신은 자물쇠 하나로, 수신은 루프 하나로 이미 직렬화돼 있으므로
**링크마다 버퍼를 하나씩 들고 되쓰면** 정상 상태의 할당이 0이 된다(`SharedProtocol/PacketFrameBuffer.cs`).

| Method | Mean | Allocated |
| --- | ---: | ---: |
| 고치기 전: 프레임마다 새 byte[] | 63.85 ns | 424 B |
| 지금: 링크가 버퍼 하나를 되쓴다 | **31.13 ns** | **0 B** |

### 4.4 고치지 않고 남긴 것

시야 패킷 자체(`FieldRuntime.QueuePublic`의 `MemoryPackSerializer.Serialize`)는 아직 프레임마다 배열을 만든다.
풀에서 빌리려면 버퍼와 길이를 함께 들고 다녀야 하는데, 그 버퍼가 `ForwardPublicPacket.PublicPacket`(`byte[]`)에 실려
MemoryPack으로 직렬화된다 — **빌린 배열은 실제 길이보다 크므로 남는 부분까지 링크로 나간다.**
고치려면 전달 프레임을 MemoryPack이 아니라 손으로 짜야 하고, 그것은 이 단계가 사려던 것보다 큰 변경이다.
지금 상태의 할당률은 200명에서 2.35 MB/s로([성능 기준선](performance-baseline.md)) 병목이 아니다.

---

## 5. 대기열과 강제 업데이트 (X05)

### 5.1 접속 대기열

정원은 `ClientAccess:WorldCapacity`다(0이면 대기열을 쓰지 않는다).
Field의 `MaxCharacters`와 다른 것이다 — 그쪽은 맵 하나가 버티는 한계고, 이쪽은 "지금 얼마나 받을 것인가"라는 운영 판단이다.

판정은 **Lua 한 번**에 끝난다. 로그인 서버가 여러 대이기 때문이다 — 나눠서 하면 두 대가 같은 빈자리를 각자 발견해 정원을 넘긴다.

| 열쇠 | 뜻 |
| --- | --- |
| `world-online:{world}` | 지금 들어와 있는 계정. 점수는 마지막으로 본 시각 |
| `login-queue:{world}` | 줄. 점수는 줄 선 시각 (순번의 근거) |
| `login-queue-alive:{world}` | 줄에 선 사람의 심장 박동. 30초 넘게 조용하면 줄에서 뺀다 |

접속 인원을 TTL 키가 아니라 정렬 집합으로 세는 이유는 **세어야** 하기 때문이다. TTL 키를 세려면 키 공간을 훑어야 하는데
게임 Redis에서 할 일이 아니다. 정렬 집합은 오래된 점수를 잘라내는 것으로 정리되고, 세는 것은 `ZCARD` 한 번이다.

자리가 나면 그 계정을 **접속 집합에 미리 넣는다.** 티켓을 받고 Gateway에 붙기까지 몇 초가 걸리는데,
그 사이를 빈자리로 세면 정원의 몇 배가 한꺼번에 통과한다. 붙지 않으면 오래된 점수로 잘려 자리는 저절로 돌아온다.

Redis 장애로 정원을 셀 수 없으면 **통과시킨다.** 여기서 전원을 막으면 장애가 서비스 정지로 번진다.

**실측**(정원 1):

```
first  EnterField          -> result=0  queue=0
second EnterField          -> result=36 queue=1     (LoginQueued)
second 다시                -> result=36 queue=1     (순번 유지)
(앞사람이 나간 뒤)
second EnterField          -> result=0  queue=0
```

### 5.2 클라이언트 강제 업데이트

프로토콜 버전(S04)과 **다른 것**이다. 그쪽은 "패킷 배치가 맞는가"이고 이쪽은 "콘텐츠가 맞는가"다.
패킷 한 줄 안 바뀌어도 맵·아이템 자료가 바뀌면 옛 클라이언트는 틀린 화면으로 논다.

로그인 요청에 `ClientVersion`이 실리고, `ClientAccess:MinimumClientVersion`보다 낮으면 **계정을 확인하기도 전에**
`ClientUpdateRequired`(35)와 받을 곳을 돌려준다. 버전을 못 읽으면 거절한다 —
보내지 않는 클라이언트는 검사를 켜기 전의 빌드이므로 업데이트 대상이 맞다.
기준 자체를 못 읽으면(설정 오타) 검사를 끈 것으로 본다. **오타 하나로 전 사용자가 로그인하지 못하는 쪽이 훨씬 큰 사고다.**

**실측**:

```
clientVersion=1.0.0 -> result=0
clientVersion=0.9.0 -> result=35 updateUrl=https://example.invalid/download
clientVersion 없음   -> result=35 updateUrl=https://example.invalid/download
```

---

## 6. 검증

| 무엇 | 어떻게 |
| --- | --- |
| 빌드 | `dotnet build MMORPG.slnx` + Windows 전용 2개 — 경고 0, 오류 0 |
| 단위 | 111개 (7단계 전 93개) |
| DB 계약 | `Invoke-DB03Checks.ps1` — SQLite·MySQL 8.0·PostgreSQL 18.6 R01~R12, 마이그레이션 up·down·재적용 포함 |
| 종단 | 15프로세스 실기동 후 `EndToEndChecks` 통과 (채널 검사 포함) |
| 무중단 증설·축소 | 3채널 Field 기동·강제 종료, Gateway 무재시작·readiness 유지 |
| 대기열 | 정원 1로 Login 재기동 후 2계정 |
| 측정 | `dotnet run -c Release --project tests/Benchmarks` |

## 7. 알려진 한계

넷 다 [상용과의 차이](production-gap.md) 상단의 `P12`~`P15` 태스크로 올라가 있다.

- **인스턴스 자리 반납이 TTL이다.** 파티가 던전에서 나온 직후 60초 동안 그 자리가 잡혀 있다.
  자리 수가 적으면 체감되는 지연이다. 정확한 반납은 "마지막 한 명이 나갔는가"를 세야 하고, 그것은 Gateway가 죽는 순간 잠긴다.
- **채널 사이 이동에 재입장이 필요하다.** 게임 안에서 "채널 바꾸기"를 제공하지 않는다.
  전이 절차(prepare/commit/activate)는 맵을 넘는 것과 똑같이 쓸 수 있으므로 기능만 얹으면 되지만, 지금은 없다.
- **등록소가 Redis 하나에 달려 있다.** Redis가 죽으면 새 Gateway가 라우트를 배우지 못한다.
  이미 붙어 있는 링크는 그대로 도므로 즉시 장애는 아니지만, 그동안 증설은 할 수 없다.
- **읽기 복제본을 실제 복제 구성으로 시험하지 않았다.** 연결 문자열이 갈라지는 것까지만 확인했다.

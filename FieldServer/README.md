# FieldServer

현재 계약은 채널·인스턴스별 맵을 단일 writer인 **로직 스레드** 하나가 소유하고 이동, AOI delta, 전투, 스킬, 파티 보상과 콘텐츠 명령을 처리하는 것이다. 재개·맵 전이·drain은 마지막 저장과 lease 반납까지 포함한다.

## 스레드 구조

async/await를 쓰지 않고 스레드를 직접 만든다. 전통적인 게임 서버의 스레드 모델이다.

| 스레드 | 하는 일 |
|---|---|
| 로직 스레드 (`FieldRuntime`, 1개) | `LogicQueue`에 들어온 일감(클라이언트 패킷·DB 결과·내부 HTTP 요청)을 **들어오는 즉시** 처리한다. 50ms마다 한 번 틱(이동·NPC·버프 만료·시야·주기 저장·예약된 재시도)을 돈다. 할 일이 없을 때만 다음 틱까지 남은 시간만큼 기다리고, 그 사이 일감이 들어오면 바로 깨어난다. 월드 상태를 만지는 유일한 스레드라 잠금이 없다. |
| DB 스레드 (`DbOperationProcessor`) | admission/save/content 레인마다 `AdmissionWorkers`·`SaveWorkers`·`ContentWorkers`개. 로직 스레드가 맡긴 DBWorker 호출을 동기로 처리하고 결과를 `LogicQueue`에 넣는다. 요청은 캐릭터 ID로 스레드를 골라 캐릭터별 순서를 지킨다. 줄이 가득 차면 맡기지 않고 `Overloaded`(결과 모름)를 곧바로 돌려준다. |
| 링크 수신·송신 (`FieldGameServer`) | Gateway TCP 링크의 I/O. 받은 패킷은 `LogicQueue`에 넣기만 하고 기다리지 않는다. 송신은 로직 스레드의 `OutboundReady` 신호를 받는 즉시 쌓인 패킷을 가져가 보낸다. |

DB가 필요한 요청은 이렇게 흐른다: 로직 스레드가 검증하고 DB 스레드에 요청을 맡긴 뒤 다음 일감으로 넘어간다 → DB 스레드가 DBWorker를 호출하고 결과를 큐에 넣는다 → 로직 스레드가 결과를 꺼내 맡겼던 처리를 이어 간다(캐릭터가 그 사이 나갔는지 다시 확인한다). 한 플레이어의 패킷은 큐 하나·스레드 하나를 지나므로 들어온 순서대로 처리된다.

내부 HTTP 요청(입장·퇴장·전이 등)과 정상 종료(`DrainAsync`)는 로직 스레드에 일을 맡기고 결과를 기다리는 쪽이 HTTP·호스트 스레드다. 로직 스레드는 기다리지 않는다.

FieldServer는 맵 단위 서버 권위 시뮬레이션을 담당한다. Gateway의 내부 입장·갱신·퇴장 요청을 관리하고, 게임 TCP 링크에서 이동 입력을 받아(입력은 도착 즉시 기록) 50ms 틱으로 충돌·속도·순번을 검증한 위치를 계산한다. 캐릭터 runtime은 DBWorker를 통해서만 읽고 저장한다.

## 주요 동작

- 입장 시 DB writer를 획득하고 저장 위치를 로드한다.
- 이동은 대각선 정규화, 맵 경계·충돌, 초당 입력 제한을 적용한다.
- 입장 시 서버 장비 상태를 함께 로드하고, 현재 세션의 장비 변경만 DBWorker 성공 후 적용해 같은 맵 사용자에게 외형을 전파한다.
- 맵 사이 이동은 prepare·commit·cancel·activate 단계와 route epoch를 사용한다.
- 저장·writer 갱신 실패가 지속되면 이동을 중단하며 성공 저장을 거짓 보고하지 않는다.
- 맡은 맵(`ServedMapIds`)의 NPC는 이 서버가 소유한다. 시작할 때 배치와 밸런스 표를 DBWorker에서 한 번 읽고, 이동·피해·사망·리스폰·반격을 50ms 틱 안에서 처리한다.
- 처치 보상(경험치·레벨·골드·드롭)은 처치마다 하나로 정해지는 멱등 키로 DBWorker에 한 트랜잭션으로 요청한다.
- 사망은 저장되는 상태다. HP가 0이 되면 입력을 막고 즉시 저장하며, 부활은 클라이언트 요청과 대기 시간으로 처리한다.
- DB 스레드의 줄은 스레드 하나당 입장 64칸·저장 128칸·콘텐츠 128칸으로 제한하며 초과 작업은 `Overloaded`로 즉시 실패한다.
- 만료된 입장 정리(`CleanupIntervalSeconds`)·처치 보상 재시도·거래 정산 재시도·표 다시 읽기는 로직 스레드의 틱이 시각을 보고 실행한다. 별도 배경 작업이 없다.

## 설정

`Field`에 WorldId, ChannelId, MapId, ServedMapIds, `DbWorkerUrl`, `GameTcpPort`(HTTP 주소는 `Urls`), 입장·저장 시간, 레인 소비자 수(`AdmissionWorkers`·`SaveWorkers`·`ContentWorkers`), 종료 시한(`ShutdownTimeoutSeconds`), 시야 안 인원 상한(`MaxVisiblePlayers`, 0이면 무제한), 부활 대기 시간을 설정한다. `MaxCharacters`를 포함해 수용 인원에 관한 값에는 코드 상한이 없다 — 운영 환경에서 부하를 재서 정한다. `InternalKeys:{caller}`와 `DbWorkerInternalKey`는 환경변수로 주입한다. `ServiceIdentity`의 world와 인스턴스 이름은 동적 등록 정보와 일치해야 한다.

## 단독 빌드·실행

```powershell
dotnet build FieldServer/FieldServer.csproj
dotnet run --project FieldServer/FieldServer.csproj
```

같은 월드 DBWorker가 먼저 실행되어야 한다.

### 단독 실행에 필요한 환경변수

Field가 읽는 환경변수는 `Field__DbWorkerInternalKey`, `Field__InternalKeys__gateway`, `Field__InternalKeys__ops`, `Field__Redis`, `Discovery__Redis`다. 채널·맵을 여럿 띄울 때 프로세스마다 달라지는 값(`Urls`, `ServiceIdentity__*`, `Field__ChannelId`, `Field__GameTcpPort` 등)은 `tools/deploy/deployment.json`의 `Processes`와 `Start-Servers.ps1`에 있다. `Urls`의 기본값은 `http://127.0.0.1:25218`이다. 공통 절차(기본 키에서 쌍별 키를 유도해 환경변수로 넣는 방법)는 [LoginServer 단독 실행 환경변수](../LoginServer/README.md#단독-실행에-필요한-환경변수)를 따른다.
 다중 맵 구성은 [프로젝트 사용 안내](../docs/usage.md)를, 전투·성장 규칙은 [전투와 성장 시스템](../mmorpg-server-architecture-book.html#ch13)을 따른다.

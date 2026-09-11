> **역사 기록이다.** 이 문서는 A단계까지의 당시 구현 검증을 보존한다. 현행 기준과 남은 경계는 [상용 로드맵](production-roadmap.md)과 [상용과의 차이](production-gap.md)를 본다.

# T28 — 전체 완료와 인수인계 정합성

- 완료 시각: 2026-09-07 23:17:29 KST다.
- `docs/implementation-plan.md`의 T01~T28과 DB01~DB03 상단 31개 Task 및 A0~B3 하위 체크리스트를 실제 완료 결과와 일치시켰다.
- LoginServer·CharacterInfoServer·DBWorkerServer·GatewayServer·FieldServer·NPCServer README와 TestClient README를 현재 역할·설정·실행 경계로 갱신했다.
- `docs/usage.md`, `docs/architecture.md`, `docs/final-verification-status.md`, 이 검증 기록과 `working_log.md`를 같은 최종 결과로 맞췄다.
- 남은 제한은 운영 데이터 자동 이전, 실행 중 DB hot switch, 인터넷 공개 배포, 수천 동접 성능, 전투·경제이며 이번 구현 완료 범위와 구분했다.

# T25 — 다중 서버 구성과 월드 격리

- 완료 시각: 2026-09-07 20:05:26 KST다.
- 월드 1·2 DBWorker/Gateway/Field/NPC와 월드 1 Gateway A/B를 서로 다른 식별·포트·DB·route로 실행했다. `ServiceIdentity`와 내부 키, 중복 route, world 불일치를 시작 시 검증한다.
- `Invoke-T25Checks.ps1`에서 월드 1 Field와 DBWorker를 각각 중지한 동안 준비된 월드 2 ticket의 입장·정상 퇴장이 유지됨을 확인했다.

# T26 — 실패·동시성·재시작 검증

- 완료 시각: 2026-09-07 23:10:57 KST다.
- `ImplementationChecks`에서 Redis 장애 fallback과 캐시 generation 경쟁, writer 단일 소유·오래된 epoch·저장 재전송·payload 충돌, DBWorker timeout, 이동 충돌·순번·입력 한도, NPC 단일 owner·상태 복구·snapshot 역순·만료, DB/HTTP queue 상한, transfer prepare 실패 cancel을 확인했다.
- `Invoke-T26Checks.ps1 -SkipChecks`에서 새 SQLite DB로 13개 서버를 실행했다. 기준 종단 흐름 뒤 월드 1 Map1 Field 링크를 강제 종료해 해당 세션 단절과 월드 2 정상 입장을 확인했고, 다음 실행에서는 월드 1 Gateway를 강제 종료했다.
- 임대 만료 후 전체 서버를 재기동해 Map1→Map2 이동·저장·재입장, 다중 Gateway 사용자 snapshot, NPC snapshot과 정상 퇴장을 다시 확인했다. 마지막에는 모든 서버를 끄고 격리된 세이브에서 ClientOnly·Win32 IME 창·장비 저장 왕복을 확인했다.
- S01~S20은 위 구현 검사, DB03 공통 계약, 종단 검사와 장애 harness의 합성 결과로 통과했다. 이 검사는 맵당 32명 제한 안의 기능 검증이며 수천 동접 성능 검증은 아니다.

# DB03 — SQLite·MySQL·PostgreSQL 공통 계약

- 완료 시각: 2026-09-07 23:10:57 KST다.
- `ImplementationChecks.dll --provider Sqlite`, `--provider MySql`, `--provider PostgreSql`을 실제 엔진에 실행했다. MySQL 8.0.42와 PostgreSQL 18.6은 `.local-data` 아래 격리된 데이터 디렉터리와 전용 포트만 사용했다.
- R01~R12의 설정·스키마·CRUD·병렬 ID·트랜잭션 rollback·FK/플래그·Unicode/대소문자·월드 격리·writer 경쟁/epoch·동일 RequestId 동시 재전송·payload 충돌·NPC owner/batch rollback·스키마 재적용 보존·Redis 분리 계약이 세 provider에서 모두 통과했다.
- 실행 명령은 `./tools/local/Invoke-DB03Checks.ps1 -SkipChecks`이며 종료 뒤 격리 MySQL·PostgreSQL 프로세스가 정리됐다. 운영 데이터 자동 이전과 실행 중 hot switch는 범위가 아니다.

# T27 — 전체 빌드와 6종 서버 종단 흐름

- 완료 시각: 2026-09-07 23:10:57 KST다.
- `./tools/local/Run-Checks.ps1`로 restore, 공유 프로젝트 3개, Login·CharacterInfo·DBWorker·Gateway·Field·NPC 6종 서버, TestClient, DatabaseSetup, ImplementationChecks, EndToEndChecks를 빌드했다. 모든 빌드는 경고 0개·오류 0개로 성공했고 SQLite 구현 검사가 통과했다.
- SQLite·Redis에서 6종 13프로세스를 실제 실행해 계정·로그인, CharacterInfo cache miss와 DBWorker 원본, 캐릭터 생성·삭제·재조회, ticket 단일 소비, 두 Gateway 사용자 이동 snapshot, NPC 표시, Map1→Map2 전이·저장·재입장, 정상 퇴장을 확인했다.
- 재현 명령, PID 안전 종료, provider 준비와 운영 전환 절차는 `docs/usage.md`에 기록했다.

# T21~T24 — Field 전이와 NPC 동기화

- 완료 시각: 2026-09-07 17:21:36 KST
- T21: SharedWorld 포털 자료와 Map1/Map2 정적 Field route를 추가했다. source Field가 포털 진입을 감지해 이동을 동결하고 Gateway가 target prepare → source 저장·writer 해제 → target activate 순으로 처리하며, 성공 시 route epoch와 `MapChanged`를 갱신한다.
- T22: DBWorker의 NPC acquire/renew/load/save/release/owner API를 구현했다. save는 최대 16개 batch의 모든 NPC ID·version을 검증하고, 저장 결과의 새 state version을 반환한다.
- T23: NPCServer는 DBWorker lease를 획득하여 NPC 상태를 로드하고 100ms 충돌 검증 순찰, 5초 상태 저장·임대 갱신, 정상 종료의 release를 수행한다. GameDB 직접 연결은 없다.
- T24: NPCServer가 200ms snapshot을 Field에 전송하고, Field는 현재 owner/epoch·순서·유효 좌표를 검증해 적용하며 1초 뒤 만료한다. `WorldSnapshot.Npcs`와 TestClient의 NPC 표시를 사용한다.
- 실행 명령: `dotnet build DBWorkerServer/DBWorkerServer.csproj`, `dotnet build FieldServer/FieldServer.csproj`, `dotnet build GatewayServer/GatewayServer.csproj`, `dotnet build NPCServer/NPCServer.csproj`, `dotnet build TestClient/TestClient.csproj`, `dotnet run --project tests/ImplementationChecks/ImplementationChecks.csproj`이다.
- 결과: 모든 빌드가 경고/오류 0개로 성공했고 SQLite fixture 및 포털·이동 계약 검사가 통과했다.

# T11~T15 — 데이터 기반·DBWorker·CharacterInfo·Login 전환

- 완료 시각: 2026-09-07 14:30:38 KST다.
- T11: Account·Master·월드별 Game 스키마와 fixture를 SQLite·MySQL·PostgreSQL 형식으로 준비하고 Redis를 별도 의존성으로 유지했다.
- T12: 월드별 DBWorker가 캐릭터 목록·기본 외형·생성·삭제·입장 원본 API를 제공하며 같은 연결과 트랜잭션에서 자동 ID와 자식 행을 처리한다.
- T13: 캐릭터 runtime writer owner/epoch/state version과 `RequestId` 영수증을 구현해 오래된 writer와 중복·충돌 요청을 거절한다.
- T14: CharacterInfoServer가 월드별 DBWorker 원본과 Character Redis 목록 캐시를 연결하고 generation 기반 무효화를 수행한다.
- T15: LoginServer 캐릭터 경로를 CharacterInfoServer로 전환해 LoginServer의 Game DB 직접 접근과 월드별 Game 연결을 제거했다.
- 실행 결과: SQLite 개발 초기화와 ImplementationChecks, LoginServer·DBWorkerServer·CharacterInfoServer 빌드가 통과했다. 세 provider의 최종 실제 계약은 위 DB03 기록에서 별도로 통과했다.

# T16~T20 — 권위 Field 런타임·게임 TCP·온라인 이동

- 완료 시각: 2026-09-07 16:32:45 KST
- T16: LoginServer는 GUID 로그인 generation과 SHA-256 ticket 키를 사용하며 Gateway Lua가 계정·generation·임대를 함께 확인한 뒤에만 ticket을 삭제한다. OwnerToken 조건부 갱신·해제와 1102/1103 정상 퇴장을 추가했다.
- T17: Field 입장 원본 acquire, 주기 저장, 퇴장 최종 저장·release를 DBWorker 전용 처리기로 분리했다. Field 상태 변경은 단일 런타임 명령 큐에서 수행하며 저장 실패가 10초를 넘으면 이동을 중지한다.
- T18: SharedWorld 충돌 자료를 Field와 TestClient가 참조하고, 50ms 권위 틱·대각선 정규화·순번/초당 30회 입력 제한·32명 정원을 적용했다.
- T19: Gateway↔Field 링크에 map route epoch, Hello 검증, Ping/Pong 감시, 공개 패킷 ID/길이 검증 및 링크 단위 세션 정리를 추가했다.
- T20: TestClient는 50ms 입력 전송, 서버 tick/route epoch 필터, 100ms 보간, 첫 snapshot 2초 제한, 정상 퇴장 뒤 온라인 캐릭터 선택 복귀를 처리한다.
- 실행 명령: `dotnet build LoginServer/LoginServer.csproj --no-restore`, `dotnet build GatewayServer/GatewayServer.csproj --no-restore`, `dotnet build FieldServer/FieldServer.csproj --no-restore`, `dotnet build tests/ImplementationChecks/ImplementationChecks.csproj --no-restore`, `dotnet run --project tests/ImplementationChecks/ImplementationChecks.csproj --no-build`, `dotnet build TestClient/TestClient.csproj --no-restore`를 실행했다.
- 결과: LoginServer·GatewayServer·FieldServer·ImplementationChecks는 경고와 오류 없이 빌드됐고 SQLite 구현 점검을 통과했다. TestClient는 기존 `WFO0003` 경고 1개 외 오류 없이 빌드됐다.

# T06~T10 — 온라인 캐릭터·Gateway·Field 최소 입장

- 완료 시각: 2026-09-07 13:44:06 KST
- T06: 온라인 캐릭터 선택은 서버 제공 CharacterId/NickName으로 생성·삭제·입장을 요청하고, 성공 뒤 목록을 재조회한다. 생성은 서버 기본 외형 API만 사용한다.
- T07: Gateway는 로그인 요청과 Redis 결과를 검증하고 계정 단위 중복 연결을 차단한다. Field 작업 큐와 전용 HTTP 클라이언트를 통해 인증 직후 입장을 시작한다.
- T08~T09: FieldServer는 환경변수 내부 키를 검증하는 Join/Leave/Renew API와 임대 만료 레지스트리를 제공한다. Gateway는 1101을 Field Join 성공 뒤에만 보내며, 연결 해제·renew missing 시 등록을 정리한다.
- T10 검증: `dotnet build GatewayServer/GatewayServer.csproj --no-restore`, `dotnet build FieldServer/FieldServer.csproj --no-restore`, `dotnet build TestClient/TestClient.csproj --no-restore`, `dotnet run --project tests/ImplementationChecks/ImplementationChecks.csproj --no-build`를 통과했다. Field 레지스트리의 중복 Join·Renew·반복 Leave 검증을 포함한다.

# T03 — LoginServer 캐릭터 처리

- 완료 시각: 2026-09-07 12:52:50 KST
- 생성은 Character, CharacterItem 7건, CharacterLook를 하나의 DB 연결과 트랜잭션에서 저장한다. 삭제도 소유자·미삭제 조건을 포함한 트랜잭션으로 세 테이블의 삭제 상태를 함께 변경한다.
- 월드 존재 여부, 삭제된 캐릭터 제외, 기본 외형 조회 API, EnterField의 Gateway IP·포트 검증, 인증 잠금의 finally 해제를 추가했다.
- 검증: `dotnet build LoginServer/LoginServer.csproj --no-restore` 및 `dotnet run --project tests/ImplementationChecks/ImplementationChecks.csproj --no-build`를 통과했다. 후자는 SQLite에서 생성 뒤 자식 행 7건·외형 행, 소유자 불일치, 삭제 상태를 확인한다.

# T04 — TestClient HTTP 통신 기반

- 완료 시각: 2026-09-07 12:52:50 KST
- `clientsettings.json`의 서버 주소·시간 제한·최대 패킷 길이를 검증하고, 수명 동안 재사용하는 HttpClient, API DTO, 오류 분류, OnlineSession, Gateway TCP 클라이언트를 추가했다.
- 검증: `dotnet build TestClient/TestClient.csproj --no-restore`를 통과했다. 기존 app.manifest 설정에 따른 `WFO0003` 경고 1개가 있다.

# T05 — 계정 생성, 로그인, 월드 선택

- 완료 시각: 2026-09-07 12:52:50 KST
- 온라인 모드에서 계정 생성, 로그인 뒤 월드 목록 조회, 월드 선택 뒤 캐릭터 목록 조회를 비동기 Task로 연결했다. 취소·중복 클릭·이전 세션 결과를 막고 성공한 결과만 다음 화면에 반영한다.
- 검증: `dotnet build TestClient/TestClient.csproj --no-restore`를 통과했다. Redis와 LoginServer를 실행하지 않았으므로 실제 HTTP 종단 간 검증은 후속 서버 실행 작업에서 수행한다.
# 구현 검증 기록

## T02 — 공유 TCP 프로토콜

- 완료 시각: 2026-09-07 12:07:43 KST
- 변경 파일: `SharedProtocol/`에 `net10.0` MemoryPack 1.21.4 계약을 추가하고, `PacketBase`, 로그인 요청·응답, 강제 종료 알림, `FieldEnterResponse`를 공개 패킷 ID와 헤더 helper로 분리했다. Gateway 내부 이벤트는 `InternalPacketId`로 옮기고 Dispatcher 등록 키를 `ushort`로 통일했다.
- 안전성: 외부 수신 ID가 8000 이상이면 기존처럼 연결을 닫으며, 수신·송신 프레임은 6~8192바이트 범위를 검사한다. TestClient는 Gateway 실행 프로젝트 대신 SharedProtocol을 참조한다.
- 실행 명령: `dotnet build SharedProtocol/SharedProtocol.csproj`, `dotnet build GatewayServer/GatewayServer.csproj --no-restore`, `dotnet build TestClient/TestClient.csproj --no-restore`, `dotnet build tests/ImplementationChecks/ImplementationChecks.csproj --no-restore`, `dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll`을 실행했다.
- 결과: SharedProtocol·Gateway·ImplementationChecks는 경고와 오류 없이 빌드됐고, TestClient는 기존 고 DPI 매니페스트 경고 `WFO0003` 1개 외 오류 없이 빌드됐다. 점검 실행은 로그인/필드 입장 DTO 직렬화, 공개 ID 헤더, 최대 프레임 거절과 SQLite 기존 검증을 통과했다.

## T01 — 기존 상태와 개발 환경 확인

- 완료 시각: 2026-09-07 11:03:49 KST
- 변경 전 사용자 작업 트리: `AGENTS.md`, `docs/`, `working_log.md`가 추적되지 않은 상태였다. 기준 커밋은 `a077314`였다.
- 확인한 SDK: .NET SDK `10.0.400`, Windows 10.0.26200, `net10.0` 및 `net10.0-windows` 런타임이 설치되어 있다.
- 실행 명령: `dotnet restore`와 `dotnet build --no-restore`를 LoginServer, GatewayServer, TestClient 프로젝트별로 실행했다.
- 결과: LoginServer와 GatewayServer는 경고·오류 없이 빌드했다. TestClient는 오류 없이 빌드했고, 기존 `app.manifest`의 높은 DPI 설정에 관한 `WFO0003` 경고 1개가 발생했다.
- 초기 샌드박스에서는 사용자 NuGet 설정과 Windows SDK 경로 접근이 거부되었다. 필요한 사용자 환경 접근을 허용한 뒤 복원과 세 프로젝트 빌드를 완료했으며, 코드 빌드 오류는 확인되지 않았다.
- 개발 DB와 Redis의 실제 접속·스키마는 확인하지 않았다. 설정에 있는 접속값을 문서에 복사하지 않았으며, 기존 MySQL 스키마 검증은 DB01 이후 별도 환경에서 수행해야 한다.
- 다음 작업: DB01에서 SQLite·MySQL·PostgreSQL 선택을 위한 공통 영속성 경계와 DI 구성을 구현한다.

## DB01 — 관계형 DB 선택과 DI 경계

- 완료 시각: 2026-09-07 11:24:30 KST
- 변경 파일: `SharedPersistence/`에 provider별 연결 팩터리·SqlKata Compiler·쓰기 트랜잭션·DB 시각·오류 분류 경계를 추가했다. LoginServer의 AccountRepository·GameRepository·MasterDataProvider는 이 공통 연결 팩터리를 사용하도록 바꿨다.
- 설정: LoginServer 개발 기본값은 `.local-data/sqlite` 아래 Account·Master·월드별 Game 파일을 참조한다. SQLite 파일과 WAL/SHM 파일은 Git에서 제외했다. 기존 `DbConfig`의 Redis 설정은 유지했다.
- 실행 명령: `dotnet restore LoginServer/LoginServer.csproj`, `dotnet build LoginServer/LoginServer.csproj --no-restore`, `dotnet build tests/ImplementationChecks/ImplementationChecks.csproj --no-restore`, `dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll`을 실행했다.
- 결과: LoginServer와 ImplementationChecks는 경고·오류 없이 빌드했다. SQLite 임시 파일에서 연결·테이블 생성·INSERT·SELECT를 통과했고, 미등록 Provider 생성은 `InvalidOperationException`으로 거절됐다. LoginServer에서 `new MySqlConnection`과 `new MySqlCompiler` 직접 생성은 검색되지 않았다.
- 제약: MySQL·PostgreSQL의 실제 서버 CRUD 계약은 DB03에서 실행한다. Account·Master·Game 스키마와 초기 데이터는 DB02에서 추가한다.

## DB02 — 스키마·마이그레이션·개발 초기화

- 완료 시각: 2026-09-07 11:52:22 KST
- 변경 파일: `database/schema/`에 SQLite·MySQL·PostgreSQL별 Account·Master·Game DDL을 추가했다. 런타임·중복 요청·NPC 테이블과 provider별 `001-initial.sql` migration, 공통 JSON fixture를 함께 추가했다.
- 초기화: `tools/DatabaseSetup`은 SharedPersistence 연결 팩터리로 명시적인 SQLite 개발 파일 네 개를 만들고 WAL·FK·SchemaVersion을 확인한 뒤 기준 자료를 파라미터 INSERT로 적재한다. `tools/local/Initialize-Development.ps1`과 `docs/usage.md`에 실행 절차를 기록했다.
- 실행 명령: `dotnet build LoginServer/LoginServer.csproj --no-restore`, `dotnet build tools/DatabaseSetup/DatabaseSetup.csproj --no-restore`, `dotnet build tests/ImplementationChecks/ImplementationChecks.csproj --no-restore`, `dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll`을 실행했다.
- 결과: 세 프로젝트를 경고·오류 없이 빌드했다. 격리된 SQLite 개발 디렉터리에 초기화를 두 번 실행하여 월드 2개·기본 외형 7개·월드별 NPC 2개를 확인했고, 중간에 만든 캐릭터도 재실행 후 보존됐다.
- 제약: MySQL·PostgreSQL DDL의 실제 서버 적용과 provider별 migration·CRUD 계약 검증은 DB03에서 수행한다. 기존 운영 DB의 DDL 확인과 데이터 이전은 실행하지 않았다.

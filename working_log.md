## 2026-09-12 23:47 KST 개발·라이브 빌드 및 실행 안내 추가

- README 하단에 dotnet run 없이 SQLite와 MySQL 8 개발 환경을 빌드·초기화·실행하는 절차를 추가했다.
- Windows·Linux 서버의 framework-dependent 단일 파일 publish와 Windows 전용 TestClient 빌드·실행 방법을 정리했다.
- SQLite 초기화는 빌드된 DatabaseSetup DLL을 실행하게 바꾸고, 실제 DB용 최소 기동에 DB 초기화 생략 옵션을 추가했다.
- 서버 솔루션과 TestClient Debug 빌드를 각각 수행해 경고 0개·오류 0개를 확인했다.

## 2026-09-12 18:45 KST README 상단 서버 구조 개요 이미지 추가

- TestClient부터 진입 서버, 월드 샤드, 공유 저장소까지 단순화한 가로형 서버 구조 이미지를 생성했다.
- Login·Gateway·Field·NPC는 초록색과 SCALE OUT 표식으로 확장 가능성을 강조하고 DBWorker는 월드당 1대로 구분했다.
- 이미지를 `docs/assets/server-architecture-overview.png`에 저장하고 기존 Mermaid 상세 구조도 위에 배치했다.

## 2026-09-12 18:35 KST README 서버 구조도와 구현 현황 동기화

- README 상단에 공개 진입 계층, 전역 상태, 월드 샤드를 한눈에 보는 Mermaid 서버 구조도를 추가했다.
- Login·Gateway 수평 확장, Field 맵·채널 파티션, NPC 맵 lease 인계, DBWorker 월드 샤드의 서로 다른 확장 방식을 구분했다.
- 외부 로드 밸런서·게임 Redis 단일 장애점·DBWorker와 CharacterInfo의 현재 배포 한계를 명시했다.
- 낡은 5슬롯·SQLite 전용 설명을 7슬롯·3-provider migration으로 바로잡고 최근 160건 단위 테스트 기록을 반영했다.

## 2026-09-12 02:24 KST 다음 로드맵 R01~R11·W11~W19·H01~H06·V01~V10 완료

- 저장 분산·DB 작업 레인·안전한 퇴장·예외 격리·즉시 저장·DB 쓰기 경합·정상 종료·SSE 제한·입력 검증을 구현하고, Redis는 인증 없이 `127.0.0.1:6390`을 사용했다.
- 게임 루프·세션 수명·단일 writer·클라이언트 예측·Redis 패턴·배압 문서를 추가하고 기존 보안·아키텍처·서버 README의 낡은 설명을 현행 구조로 정리했다.
- 단위 테스트를 160건으로 확장하고 SQLite·MySQL·PostgreSQL 계약 검사, HTTPS 지문 고정 15프로세스 종단 검사, 대기열 push 및 엄격 drain 검사를 통과했다.
- 최종 검증은 솔루션·TestClient·AssetGen 빌드 경고 0개·오류 0개, 단위 테스트 160건 통과, 문서 링크 39개 파일 통과, 로드맵 미완료 항목 0개다.

## 2026-09-11 02:59 KST R05 계정 경계 우회 차단

- Login 인증 미들웨어와 MVC 모델 바인더가 같은 본문을 다르게 해석하던 중복 `AccountId` 취약점을 막았다. 양쪽이 중복 키를 거절하고, 캐릭터 목록·생성·삭제·입장·대기열은 인증된 `UserInfo.AccountId`만 실행 계정으로 쓴다.
- 입장 서비스의 캐릭터 소유 확인도 인증된 계정과 직접 비교하게 바꿨다. 따라서 다른 계정의 캐릭터 정보를 티켓에 넣는 경로가 없다.
- `CheckAuthenticatedUserTests`를 추가해 중복 키 거절과 정상 인증 계정 전달을 검증했다. 보안 문서·HTTP API 문서·실패 기록·다음 로드맵의 R05 상태를 함께 갱신했다.
- 검증: `dotnet test tests/UnitTests/UnitTests.csproj --no-restore` 132개 통과, `dotnet build MMORPG.slnx --no-restore` 경고 0개·오류 0개.

## 2026-09-11 00:45 KST 목표 대비 격차 재조사 — 다음 로드맵 작성 (docs/next-roadmap.md)

- P01~P17 완료 뒤 프로젝트 목적(학습 + 상용 품질)에 견줘 코드·이론 문서·검증 세 축을 다시 조사해 `docs/next-roadmap.md`를 썼다. 셋째 로드맵이고 **36개 태스크(R01~R11 코드, W11~W19 이론 문서, H01~H06 문서 정합성, V01~V10 검증)** 를 앞선 두 로드맵과 같은 규칙으로 정리했다. 대규모 부하 시험은 사용자 지시로 범위 밖이다.
- **새로 발견한 가장 큰 결함은 Login 의 계정 경계 우회(R05)** 다. 인증 미들웨어는 본문의 첫 `AccountId` 로 토큰을 검사하고 컨트롤러는 모델 바인더가 넣은 마지막 값을 쓴다 — 두 파서의 중복 키 처리를 작은 프로그램으로 실행해 확인했다(첫 값 1 / 마지막 값 2 / `AllowDuplicateProperties=false` 는 거절). 그 밖에 P09 병목의 원인(전원 공통 저장 시각), 퇴장 저장 충돌 시 lease 미반납으로 재입장이 최대 20초 `Busy` 인 것, 루프 커맨드 예외가 프로세스를 내리는 것, 사망 즉시 저장이 조용히 건너뛰어지는 것, DBWorker 가 배포 스크립트에서 `Stop-Process` 로 죽어 drain 이 실행되지 않는 것을 코드로 확인했다.
- 문서 쪽은 16개 핵심 개념 중 7개(게임 루프·세션 수명·단일 writer 이론·클라이언트 예측·Redis 패턴·배압·SLO)가 구현 설명만 있거나 없고, 입문 학습 경로·용어집이 없으며, P 시리즈 이전 서술(security 3.1 표, architecture 구성도, skill-system 의 `NpcClient` 등)이 낡은 채 남아 있음을 줄 단위로 대조했다.
- 구현 방법은 다음 세션이 그대로 따를 수 있게 파일·클래스·메서드·시그니처·의사코드·테스트 파일명까지 적었다. README 문서 절에 링크를 더했다. 검증: `dotnet build MMORPG.slnx` 경고 0·오류 0, 단위 테스트 130개 통과. 코드 변경은 없다.

## 2026-09-10 20:48 KST 프로젝트 목적 명시 — README·CLAUDE·AGENTS

- `README.md`, `CLAUDE.md`, `AGENTS.md` 세 파일에 **프로젝트 목적** 절을 추가했다. 목적은 온라인 게임 서버 개발 방법을 학습하는 것이고, 학습용 저품질 서버가 아니라 실제 상용 서비스에 투입할 수 있는 품질을 목표로 한다는 두 문장이 핵심이다.
- 품질 기준을 말로만 두지 않고 이 저장소가 이미 지키고 있는 것으로 적었다 — 장애 대응(단일 writer·멱등·트랜잭션·정상 종료), 운영 수단(배포·마이그레이션·백업/복구·운영 API·로그), 검증(단위 테스트·DB 계약 검사·종단 검사), 그리고 못 한 것을 이유와 함께 남기는 관행.
- `CLAUDE.md`·`AGENTS.md`에는 에이전트가 판단에 쓸 수 있게 금지 형태를 함께 적었다(생략한 예외 처리, 검증 없이 믿는 클라이언트 입력, 하드코딩한 설정, 정리 없이 끊는 종료).
- `README.md` 첫 문장의 "예제 프로젝트"는 상용 품질 목표와 어긋나 "서버 프로젝트"로 고쳤다. 문서만 변경했고 코드 변경은 없다.

## 2026-09-10 19:55 KST 상용 격차 P01~P17 완료 — 클라이언트 암호화·무중단 교체·1,000명 부하

- `docs/production-gap.md`가 남긴 **17개 태스크(P01~P17)를 전부 닫았다**. 순서는 문서에 적힌 위험도 그대로였다 — 클라이언트 구간 암호화(P01)를 먼저 넣지 않았으면 뒤의 모든 검증이 "암호화를 끈 서버"를 시험한 것이 됐을 것이고, 쌍별 키(P02)가 없었으면 Gateway 무중단 교체(P03)가 어느 키로 무엇을 부르는지 모르는 채 만들어졌을 것이다.
- **보안·무중단(P01~P04)**: SuperSocketLite에 TLS가 없어 전송을 바꾸는 대신 **응용 계층에서 TLS 1.3의 얼개만 빌렸다**(ECDHE P-256 + HKDF-SHA256 + AES-256-GCM, 일련번호는 싣지 않고 양쪽이 센다, 지문 고정, 평문 접속은 거절). 봉인·해제를 Gateway의 IO 두 지점에만 두어 처리기·유입 제한은 암호화를 모른다. 내부 키는 쌍마다 다르고 겹침 기간으로 무중단 회전한다. 내려가는 Gateway는 입장 기록을 Redis에 남겨 다른 Gateway가 GETDEL로 이어받고, 서비스 등록소는 여러 Redis에 함께 쓰고 아무 데서나 읽는다.
- **DB·운영(P05~P08, P10~P12)**: PostgreSQL 스트리밍 복제를 실제로 세워 지연을 재고(replay_lag p50 0.38ms) **복제본을 쓸 범위를 코드가 강제**하게 했다. 시점 복구(기준 백업 13.72초 / 복구 8.66초), 멱등 영수증 14일 보관과 조각 삭제, 축소 마이그레이션을 `--allow-contract` 없이 막는 장치, 증설·축소 판단(히스테리시스·연속 표본·쿨다운·빈 채널만), 치팅 검토 목록, 아이템 복구와 캐릭터 이관을 더했다.
- **부하 1,000명 · 20분(P09)에서 새 병목을 찾았다.** 채널 5개에 200명씩 넣어 **입장 998/1,000, 끊김 0, 이동 RTT p50 112.16ms**로 200명 1채널(111ms)과 사실상 같았고(서버 CPU 16.4% : 부하 생성기 8.1%), 대신 `DbOperationProcessor`의 **64칸 직렬 큐**가 걸렸다 — 5초마다 200명분 저장이 한꺼번에 들어가 174,776건이 `Overloaded`로 거절됐고(DBWorker는 503을 한 건도 내지 않았다) 실효 저장 주기가 14초쯤이 됐다. 입장이 같은 큐를 써서 2명이 못 들어갔다. **P09의 범위가 "재고 기록한다"라 고치지 않고 숫자와 고칠 방법 셋을 `docs/performance-baseline.md` 9절에 남겼다.**
- **P17은 사용자 지시대로 범위 정의까지만 했다** — 샤드 키·라우팅 경계, 거래·파티 보상의 사가 설계, 무중단 이관 절차, 착수 순서를 `docs/character-sharding-scope.md`에 적고 코드는 건드리지 않았다. 검증: `Run-Checks.ps1`(빌드·단위 **130개**·SQLite 통합, 등록소 이중화는 **살아 있는 두 대**로 확인) 통과, `Invoke-ProductionGapChecks.ps1` 전 항목 통과(봉인된 연결 종단 검사, 평문 거절, 대기열 푸시, Gateway 무중단 교체), 읽기 복제·시점 복구 훈련 실측. 최종 상태: `dotnet build MMORPG.slnx` **경고 0개, 오류 0개**.

## 2026-09-10 12:35 KST 로드맵 7단계 완료 — 채널·서비스 디스커버리·DB 확장·할당 측정·대기열

- `docs/production-roadmap.md`의 7단계 X01~X05와 학습 문서 W09·W10까지 **7개 태스크를 완료**했다. 이로써 로드맵의 **61개 태스크가 전부 끝났다**. 7단계의 공통 주제는 "하나로 강제돼 있던 것을 여러 개로 푸는 것"이었다 — 맵당 Field 하나, 월드당 NPCServer 하나, 설정에 박힌 주소 하나, 정원 없는 입장.
- **X01(채널·인스턴스)**: 라우트 열쇠를 `MapId`에서 `(MapId, ChannelId)`로 바꿨다. **채널과 인스턴스 던전을 서로 다른 장치로 만들지 않은 것이 이 태스크의 핵심 판단이다** — 둘은 "같은 맵의 다른 사본"이고 다른 것은 누가 사본을 고르는가뿐이라, 맵 자료의 `instanced` 플래그 하나로 갈랐다. 인스턴스 자리는 Redis가 파티 단위로 배정하고 TTL로 반납한다(세지 않는다 — 세면 Gateway가 죽는 순간 자리가 영영 잠긴다). 로컬 토폴로지를 13 → 15프로세스로 늘려 맵 1·2에 각각 2채널을 띄웠다.
- **X02(서비스 디스커버리)**: `SharedDiscovery`(Redis 등록소)를 만들고 Field·DBWorker·NPC가 자기 주소를 올린다. Gateway는 3초마다 읽어 라우트 표를 갈아 끼우고 링크를 새로 띄우거나 거둔다. `Gateway:FieldRoutes`·`FieldServerUrl`·`FieldGameHost`·`FieldGamePort` 설정 4개를 없앴다. NPC 임대는 `NpcWorldLease(Id=1)` → `NpcMapLease(MapId PK)`(migration 0009)로 바꿔 월드당 1대 제약을 풀었다. **DBWorker 주소는 일부러 기동 시 한 번만 조회한다** — 샤드의 주인이라 자리를 옮기는 것이 애초에 무중단 동작이 아니다.
- **X03(DB)**: 실제 질의에서 나온 색인 4개(migration 0008), 캐릭터 생성의 Game 연결 SQL 문을 **약 65개 → 11개**로(여러 줄 INSERT + 키 일괄 조회), `OpenReadAsync`/`ReadReplicas`(Master DB 읽기만 복제본으로 — 복제 지연을 견디는 것은 기획 자료뿐이다), `MaxPoolSize`. 캐릭터 단위 샤딩은 하지 않았고 그 이유(거래·파티 보상이 샤드를 넘는다)를 문서에 남겼다.
- **X04(할당·측정)**: `tests/Benchmarks`(BenchmarkDotNet)를 만들고 고치기 전 구현을 나란히 남겨 비교했다. 식별자 치환 **103,883ns/275,328B → 76ns/24B**, 서버 간 링크 프레임 **63.9ns/424B → 31.1ns/0B**. 시야 패킷 버퍼 풀링은 **하지 않았다** — 빌린 배열이 요청 길이보다 커서 `byte[]` 필드로 직렬화하면 남는 부분까지 링크로 나간다. 200명에서 할당률이 이미 병목이 아니라는 기존 측정치가 그만두는 근거가 됐다.
- **X05(대기열·강제 업데이트)**: Redis Lua 한 번으로 끝나는 FIFO 대기열(순번 유지, 심장 박동 30초, 자리가 나면 접속 집합에 미리 넣어 과다 통과를 막는다)과 클라이언트 빌드 버전 검사. 빌드 버전은 프로토콜 버전(S04)과 다른 검사다 — 그쪽은 패킷 배치, 이쪽은 콘텐츠다.
- **구현 중 만난 결함 3건.** (1) NPC가 맡을 맵이 없는 배치(모든 맵을 Field가 소유하는 지금의 로컬 구성)를 `Faulted`로 표시해 **15프로세스 기동이 그 자리에서 멈췄다** — "할 일이 없음"과 "고장"은 다르다. (2) 색인 마이그레이션의 되돌리기가 **MySQL에서만** 실패했다. InnoDB는 외래 키마다 색인을 요구하는데 `IX_CharacterItem_Character`가 그 자동 색인의 자리를 가져가 버려, 지울 때 거절당했다. 자동 색인을 원래 이름으로 되살린 뒤 지우도록 고쳤다. (3) 채널 종단 검사를 "요청한 채널 = 입장한 채널"로 썼다가 인스턴스 맵에서 실패했다 — 인스턴스 맵은 요청 채널을 일부러 무시한다.
- **선재 결함 2건도 함께 고쳤다.** `Start-Servers.ps1`의 공통 환경 목록에 `DBWorker__Redis`가 빠져 있어 DBWorker만 `MMORPG_REDIS`를 따르지 않았고(기동을 막지 않아 여러 단계 동안 드러나지 않았다), `Invoke-DB03Checks.ps1`만 Redis 주소가 6379로 박혀 있었다.
- 검증: `Run-Checks.ps1`(빌드·단위 **111개**·SQLite 통합) 통과, `ImplementationChecks` **SQLite·MySQL 8.0.42·PostgreSQL 18.6 3종 계약 검사 통과**(마이그레이션 up·down·재적용 포함), **15프로세스 실기동 후 `EndToEndChecks` 통과**(채널 검사 신규 포함), Gateway 재시작 없이 3채널 Field 기동·강제 종료로 채널 목록 [1,2]→[1,2,3]→[1,2]와 readiness 200 유지 확인, 정원 1 대기열 실측, 낮은 버전·버전 없음 로그인 거절 실측, BenchmarkDotNet 실측. 최종 상태: `dotnet build MMORPG.slnx` **경고 0개, 오류 0개**.

## 2026-09-10 02:46 KST 로드맵 5·6단계 완료 — 운영과 MMO 콘텐츠

- `docs/production-roadmap.md`의 5단계 O01~O06, 6단계 C01~C07, 학습 문서 W07~W08까지 **15개 태스크를 완료**했다. 5단계는 "돌아가는 서버"를 "운영할 수 있는 서버"로 바꾸는 단계였고, 6단계는 그 위에 여러 서버에 흩어진 사람들이 함께 노는 기능을 얹는 단계였다.
- **O 단계(운영)**: 정상 종료(readiness 먼저 내리고 → 신규 입장 거절 → 접속자 저장 → 종료, drain 서비스를 마지막에 등록해 가장 먼저 멈추게 했다), 배포 토폴로지를 `tools/deploy/deployment.json` 한 곳에 모으고 설정을 환경변수로만 주입하는 배포 스크립트 4종, 논리 DB(account/master/game/log)별 사다리와 체크섬·롤백을 갖춘 마이그레이션 도구, 백업·복구·복구 훈련 스크립트, 점검·공지·제재·GM 운영 API와 감사 로그, 별도 Log DB에 비동기 배치로 쌓는 게임 로그. **`database/schema/`와 `database/fixtures/`는 삭제했다** — 스키마 원본은 마이그레이션, 자료 원본은 `data/` 하나씩만 둔다.
- **컨테이너는 지시대로 작성만 하고 검증하지 않았다.** 대신 **Docker 없이 배포하는 경로를 만들어 실제로 수행했다** — publish → 마이그레이션 → 7프로세스 기동(ReadyUrl 200) → drain 종료까지 전 과정을 돌렸다. `docker/` 아래 파일이 미검증이라는 사실은 `docs/operations-runbook.md` 5.4에 명시했다.
- **C 단계(콘텐츠)**: 채팅(Redis Pub/Sub 메시지 버스 도입), 파티, 친구·길드, 상점·우편·거래, 퀘스트, 랭킹, 기획 데이터 파이프라인. **가장 자주 되물은 질문은 "이 상태를 누가 소유하는가"였고 답이 기능마다 달랐다** — 파티는 Redis(멤버가 여러 Field에 흩어진다), 친구·길드는 Game DB(재시작 뒤에도 남아야 한다), 거래 세션은 Field 메모리(근접 조건이 곧 같은 Field라는 뜻이다), 랭킹은 Redis Sorted Set, 퀘스트 진행도는 기존 처치 보상 트랜잭션에 얹었다. 맵도 코드에서 `data/maps/*.json`으로 뺐고 `MapDataVersion`은 이제 파일 내용 해시라 자료를 고치고 상수를 잊는 일이 없다.
- **구현 중 만난 결함 5건.** (1) Gateway가 Field→클라이언트 패킷을 허용 목록으로 거르는데 새 패킷 6개를 넣지 않아 **오류 없이 응답만 사라졌다**. (2) 파티·거래 같은 상태 변경 명령을 조회 버킷(초당 5)에 두어 창 몇 개 여는 것만으로 수락·확정이 조용히 버려졌다 — 행동 버킷(초당 20)으로 옮겼다. (3) 파티 초대가 항상 `TargetOffline`이었다. Gateway는 자기 세션만 알기 때문이고, Redis에 닉네임→접속 색인을 추가해 고쳤다. (4) GM 아이템 지급이 재접속 전까지 보이지 않았다 — Field가 인벤토리 사본을 들고 있어 `Refresh` 명령을 함께 발행하게 했다. (5) 관리 리스너가 자기 DI의 `IHostApplicationLifetime`을 잡아 `/internal/shutdown`이 서버를 끝내지 못했다.
- **선재 결함 1건도 함께 고쳤다.** `.gitignore`의 `[Ll]og/` 규칙이 새로 만든 `database/migrations/*/log/`를 통째로 제외하고 있었다. 그대로 뒀으면 Log DB 마이그레이션이 커밋에서 조용히 빠졌을 것이다.
- 검증: `Run-Checks.ps1`(빌드·단위 93개·SQLite 통합) 통과, `Invoke-DB03Checks.ps1`로 **SQLite·MySQL·PostgreSQL 3종 계약 검사 통과**, 파이프라인 반영도 3종 모두 성공(Master 110행 / World 9행 × 2), 13프로세스 실기동 후 `EndToEndChecks` 콘텐츠 검증 통과, 복구 훈련 실측(백업 1.13초 / 복구 0.16초 / 행 수 일치), drain 실측(`Characters=8 Failed=0`, `Sessions=6 Remaining=0`), 게임 로그 517줄 7종 + 감사 로그 15줄. 최종 상태: `dotnet build MMORPG.slnx` **경고 0개, 오류 0개**.

## 2026-09-09 22:21 KST 로드맵 3·4단계 완료 — 동기화 확장과 보안

- `docs/production-roadmap.md`의 3단계 N01~N07, 4단계 S01~S05, 학습 문서 W04~W06까지 **15개 태스크를 완료**했다. 3단계는 W01 기준선이 남긴 벽 — 봇 32명이 T+18초에 붕괴하고 스냅샷이 `317 + 88×(N−1)` 바이트로 O(N²)인 것 — 을 실제로 돌파하는 단계였다.
- **결과(실측, 기준선과 같은 조건)**: 봇 32명이 5분을 **끊김 0**으로 완주하고(이전 31명 붕괴), **200명**이 한 맵에서 이동 왕복 지연 p50 111ms / p95 159ms로 논다. 이는 봇 1명일 때(p50 109ms)와 사실상 같다. 맵당 이동 입력 처리량은 **초당 약 19건 → 약 2,400건**, 엔티티 한 명분은 **88바이트 → 15바이트**, 안 움직이는 엔티티는 **0바이트**가 됐다. 200명에서도 Field 틱은 평균 393µs(50ms 예산의 0.8%), 할당률 2.35 MB/s로 기준선(32명, 2.76 MB/s)보다 낮다.
- **3단계**: 공간 격자와 세션별 시야(`SpatialGrid`·`SessionVision`·`AoiPublisher`), `WorldSnapshot` 폐기와 `EntityEnter`/`Delta`/`Leave`(1210~) 도입, 좌표 ushort·방향 1바이트 각도 양자화, 먼 엔티티 주기 차등, 재접속(재개 토큰 + 60초 유예 + Field 세션 재결합), 클라이언트 예측·보정·보간, `MaxCharacters` 32 → 200(근거는 실측). 기준선이 "AOI보다 먼저 고쳐야 한다"고 지목한 두 곳 — 수신 루프가 게임 루프 왕복을 기다리던 것과 한 주기에 왕복 3회 — 도 함께 고쳤고, 개선폭의 대부분이 여기서 나왔다.
- **4단계**: 비밀번호를 PBKDF2-SHA256 21만 회로 바꾸고(migration 009, 로그인 성공 시 점진 이전) 비ASCII 손상(F05)과 토큰 모듈로 편향을 제거, Gateway↔Field 링크에 지문 고정 TLS와 내부 키 상수 시간 비교, Gateway 세션별 토큰 버킷과 Login 유입 제한·계정 잠금, 모든 DTO에 `[MemoryPackOrder]`와 헤더 프로토콜 버전 협상, 사람답지 않은 조작을 **제재 없이 관찰만** 하는 지표 3종.
- **의도적으로 미룬 것 둘을 문서에 명시했다**(`docs/security.md`). 클라이언트↔Gateway TLS는 SuperSocketLite에 TLS 지원이 없어 전송 계층 교체나 TLS 종단 프록시가 필요하고, 내부 키 쌍별 분리·회전은 배포 절차(O02)와 함께 정해야 의미가 있다. 둘 다 남은 위험 1·2순위로 적어 두었다.
- **구현 중 만난 결함 3건**을 `docs/aoi-implementation.md` 4절에 기록했다. (1) 싣는 자리에서 타입이 `PacketBase`로 좁아져 MemoryPack이 파생 필드를 통째로 빠뜨린 빈 껍데기 패킷 — 오류 없이 화면만 비었다. (2) 입장 확정 전에 만든 시야를 Gateway가 버려 **한 번 잃은 Enter가 영영 오지 않던** 문제 — 순서를 지키되 입장 확정 시 Field에 시야 재전송을 요청하는 방식으로 해결했고, 재접속(N05) 경로를 그대로 재사용했다. (3) 필드별 nullable로는 바이트가 줄지 않아(MemoryPack이 `Nullable<T>`를 구조체 통째로 적는다) 중첩 객체 null 방식으로 바꾼 것.
- **선재 결함 2건**도 함께 고쳤다. `ImplementationChecks`의 "예전 DB" 픽스처가 migration 008이 추가한 컬럼을 벗기지 않아 재현이 불가능했고(같은 이름의 열이 다른 표에도 있어 표 단위로 판단하도록 바꿨다), 기대 스키마 버전이 3에 멈춰 있었다. 검증 도구와 실행 스크립트가 Redis 주소를 `MMORPG_REDIS`로 받도록도 바꿨다.
- 검증: 단위 테스트 **67개 → 93개** 전부 통과, `Run-Checks.ps1`(빌드·단위·통합) 통과, 13개 서버 실기동 후 `EndToEndChecks` **5회 연속 통과**(재접속 검사 포함), 부하 시험 1·32·200봇. 최종 상태: `dotnet build MMORPG.slnx` **경고 0개, 오류 0개**.

## 2026-09-09 19:43 KST 로드맵 2단계 완료 — 전투와 성장 루프

- `docs/production-roadmap.md`의 2단계 G01~G06과 학습 문서 W03을 완료해 **"싸운다 → 보상 → 강해진다"** 고리를 닫았다. 전투 수치를 Master DB `ClassStat`·`LevelExp`·`NpcType`·`NpcDrop` 네 표로 옮기고(migration 007/008, master v5·game v4), 최대 HP·공격·방어·이동 속도·사거리·공격 쿨다운을 전부 데이터로 만들었다. DB 값만 바꾸고 서버를 다시 시작하면 밸런스가 바뀐다.
- **권위 경계를 옮긴 것이 가장 큰 변경이다(G05).** 예전에는 공격 한 번마다 Field→NPCServer HTTP 왕복이 50ms 게임 루프 안에 있었다. 이제 활성 맵의 NPC는 FieldServer가 `FieldNpc`로 통째 소유해 이동·HP·사망·리스폰·반격이 자기 틱에서 끝나고, NPCServer는 Field가 맡지 않은 맵만 담당한다. `/internal/npcs/snapshot`, `/internal/npcs/damage`, `NpcClient`, `NpcCombatQueue`와 `Field:NpcServerUrl`·`NpcInternalKey` 설정을 제거했다.
- 사망을 저장되는 상태로 만들고(`CharacterRuntime.Hp`·`DeadAtUnixMs`), 부활은 대기 시간 뒤 클라이언트 요청으로 처리한다. **사망 여부를 `Hp = 0`이 아니라 별도 컬럼으로 표현한 이유**는 마이그레이션으로 생긴 기본값 0이 기존 캐릭터를 전부 죽은 상태로 만들기 때문이다. 처치 보상은 `kill:{world}:{npc}:{순번}` 해시를 멱등 키로 써서 경험치·레벨·골드·드롭·스킬 습득을 한 트랜잭션으로 반영한다.
- 검증: 단위 테스트 **31개 → 67개**(전부 통과, 실제 대기 0). 실 SQLite DB에 대해 같은 처치를 두 번 요청해도 보상이 한 번만 들어가는 것, lease 없는 요청이 거절되는 것, 사망 저장 후 재획득 시 사망이 유지되는 것, 스택 아이템이 한 칸에 쌓이는 것, 인벤토리 상한에서 드롭이 폐기되며 그 사실이 보고되는 것, 장착 아이템 버리기가 거절되는 것을 실측했다. DBWorker·NPC·Field 3프로세스를 실제로 띄워 Field가 NPC 7마리와 밸런스 표를 읽고 ready 200이 되는 것과, DB 값을 바꾸면 카탈로그 응답이 즉시 바뀌는 것도 확인했다.
- Redis가 없는 작업 환경이라 Gateway·Login이 필요한 `Invoke-EndToEndChecks`·`ImplementationChecks` 전체 실행은 **미검증**으로 남겼다(1단계와 같은 제약). 대신 `ImplementationChecks`에 전투 카탈로그·NPC 배치·보상 멱등성·레벨업 검증을 추가해 Redis가 있는 환경에서 함께 돌도록 했고, 같은 검증을 임시 하네스로 실제 DB에 대해 통과시켜 결과를 확인했다. 최종 상태: `dotnet build MMORPG.slnx` 15개 프로젝트 경고 0개, 오류 0개.

## 2026-09-09 16:09 KST 로드맵 0단계·1단계 완료 — 잠복 결함 정리와 측정 기반 구축

- `docs/production-roadmap.md`의 0단계 F01~F07과 1단계 Q01~Q04·M01~M04, 학습 문서 W01·W02까지 **15개 태스크를 전부 완료**했다. 서브에이전트를 파일 소유권이 겹치지 않는 웨이브로 나눠 병렬 실행하고, 웨이브마다 통합 빌드·검증으로 합쳤다.
- **0단계(F)**: 맵 필터가 없어 다른 맵 플레이어가 서로 보이던 스냅샷 결함, 실패 시 조용히 영구 정지하던 NPCServer(백오프 재시작 + `NpcLoopStatus` 노출), `catch {}` 19곳 제거와 `dialect.Classify()` 실제 연결(SQLite 분류가 틀려 unique 위반이 `Other`로 떨어지던 것도 교정), worlds.json 월드2 포트 불일치(migration 006)와 죽은 `appsettings.Map2.json` 활성화, 비ASCII 비밀번호 가입 차단, 큐 무한 재큐잉·무제한 큐·만료 예약 미청소를 고쳤다.
- **1단계(Q/M)**: xUnit 단위 테스트 31개(실제 대기 0, 108ms)와 커버리지 도입, `TimeProvider` 주입으로 시간 축 통일(단조/벽시계 구분, 실시간 대기 2.2초 제거), 헤드리스 봇 부하 클라이언트 `tests/LoadClient`, `SharedObservability` 기반 6서버 로그 통일·상관 ID·메트릭·헬스체크·분산 추적, 루트 `MMORPG.slnx`·`Directory.Build.props`·중앙 패키지 관리·`.editorconfig`·`global.json`을 만들고 `Run-Checks.ps1`이 솔루션 하나를 빌드하도록 바꿨다. **CI 워크플로 파일은 만들지 않았다** — `docs/implementation-plan.md`의 "CI 파일을 생성·수정하지 않는다" 방침을 따른다.
- **측정으로 얻은 결론**: 봇 32명은 5분을 못 버티고 T+18초에 붕괴하는데, **원인은 자원이 아니었다.** 서버 메트릭으로 보니 Field 틱 처리는 평균 114µs(50ms 예산의 0.23%), 큐 깊이 0~3, GC 정지 100초당 32ms, ThreadPool 큐 0으로 전부 결백했다. 병목은 요청을 50ms 게임 루프에 직렬로 태우는 **구조**이고(맵당 이동 입력 처리 상한 초당 약 19건), 스냅샷은 `317 + 88×(N−1)` 바이트로 전체 대역폭이 O(N²)다. 3단계 N01~N03이 비교할 기준선을 `docs/performance-baseline.md`(W01)에 기록했다.
- **통합 중 발견한 선재 결함 2건**을 함께 고쳤다. `EndToEndChecks`의 장비 단언이 7슬롯 21종 확장 이전 값(15/5)으로 남아 있었고, 포털 테스트의 고정 이동 경로가 맵 장식 커밋에서 생긴 장애물에 막혀 있었다(`SharedWorld`만으로 서버 없이 재현 후 통과 경로 탐색).
- 최종 상태: `dotnet build MMORPG.slnx` 15개 프로젝트 **경고 0개, 오류 0개**, 단위 테스트 31/31 통과. Grafana·Jaeger 표시와 Redis 의존 서버 3종의 엔드포인트 실측은 작업 환경에 Docker가 없고 로컬 Redis(MSYS 빌드)가 fork 에뮬레이션 실패로 불능이 되어 **미검증**으로 남겼다. `docs/observability.md`(W02) 9절에 명시했다.

## 2026-09-09 10:25 KST 실전형 게임 서버 로드맵 작성

- 서버 코드·테스트·도구·설정 전체를 조사해 상용 게임 서버와의 격차를 정리하고 `docs/production-roadmap.md`를 새로 작성했다. 0단계 결함 정리부터 7단계 심화까지 약 50개 태스크를 `목적/현재 상태(파일:줄 근거)/구현 방법/완료 기준/학습 포인트` 형식으로 담았다.
- 조사에서 확인한 주요 사실: 테스트 프레임워크·CI·컨테이너·헬스체크·메트릭·분산추적·부하 도구가 전부 없고, Serilog는 Login/Gateway에만 있으며, 스냅샷 경로가 O(N²)에 7000바이트 초과 시 링크를 끊고, `MaxCharacters`가 32명으로 하드 제한돼 있다.
- 잠복 결함 7건을 F01~F07로 분리했다. 스냅샷 맵 필터 누락, NPCServer의 조용한 영구 정지, `catch {}` 예외 소실, worlds.json 월드2 포트 불일치, 비밀번호 `Encoding.ASCII` 손상, 큐 무한 재큐잉, 기존 태스크 문서의 T번호 충돌이다.
- `docs/server-completion-review.md`의 T번호가 `implementation-plan.md`와 충돌하고 상태도 최신 커밋과 어긋나 있어, 새 로드맵을 기준 문서로 삼고 접두어 체계(F/Q/M/G/N/S/O/C/X/W)를 새로 정의했다.
- 전체 61개 태스크의 체크박스 목록을 문서 상단으로 올리고 상세 명세에서는 체크박스를 제거해, 진행 상태가 한 곳에서만 관리되도록 했다.

## 2026-09-09 09:48 KST 스킬 시스템 아키텍처 문서화

- `docs/skill-system.md`를 새로 작성해 데이터 드리븐 스킬 시스템(Master DB `Skill` 표, `SkillData` DTO, 로딩·검증·실행·브로드캐스트 흐름, 버프/쿨다운 상태, 다른 시스템과의 연동, 확장 방법)을 상세히 설명했다.
- 클래스 구조와 로딩·사용 흐름을 mermaid 다이어그램으로 표현하고, 실제 코드(`SkillDtos.cs`, `SkillCatalog.cs`, `FieldRuntime.cs`, `PlayerState.cs`, `FieldWorld.cs`, `SkillRepository.cs`)를 직접 읽어 근거를 확인했다.
- `docs/architecture.md`의 기존 "스킬과 버프" 절에 새 문서로 가는 링크를 추가했다.

## 2026-09-09 02:12 KST 필드 확장·꾸미기와 데이터 기반 스킬 시스템 구현

- Map 1을 40x24에서 100x64(6400x4096), Map 2를 20x16에서 64x48로 넓히고 마을 광장·호수·강과 다리·숲·밭·해변·훈련장으로 꾸몄다. 지형과 오브젝트 배치를 SharedWorld의 `MapBuilder`로 옮겨 클라이언트·Field·NPC가 같은 자료로 충돌을 판정하게 하고 `MapDataVersion`을 2로 올렸다.
- TestClient 렌더링을 타일 무늬·물결·절벽 그림자와 나무·집·우물 등 16종 오브젝트 그리기로 교체하고, 발치 y 정렬로 캐릭터가 오브젝트 뒤로 지나가게 했다. 미니맵, NPC·이름표·HP 막대, 포털 표시를 추가했다.
- 스킬을 Master DB `Skill` 표 기반으로 구현했다. 피해·회복·버프와 공격력·이동 속도·방어 버프를 서버가 처리하며, 표의 값을 바꾸면 다른 스킬이 되고 행을 추가하면 코드 변경 없이 새 스킬이 생긴다. Field가 쿨다운·사거리·대상·직업을 검증하고 클라이언트는 1~9 키 스킬 창과 버프 잔여 시간을 표시한다.
- NPC를 월드당 9마리로 늘리고, 맵 자료 변경으로 저장 위치가 막히면 기본 Spawn으로 보정해 입장시키도록 고쳤다. 13개 프로젝트 빌드 경고·오류 0개, 스킬 규칙·맵 왕복·NPC 배치 검증을 추가했다.

## 2026-09-08 23:09:37 KST NPC 표시 수정, 양방향 전투, 장비 인벤토리 전체 아이템화 구현

- World1 Map1 NPC가 안 보이던 원인(로컬 DB에 남은 stale 좌표)을 고치고, 배회하다가 클릭하면 공격→피해→반격→사망→리스폰까지 이어지는 전투 시스템을 새로 만들었다(NPCServer를 HTTP 호스트로 전환, `/internal/npcs/damage` 신설, `AttackNpcRequest` 패킷 추가).
- 검증 중 NPCServer가 여러 Field에 스냅샷을 순차 전송하다 응답 없는 라우트 때문에 최대 2초씩 지연되던 기존 버그를 발견해 전송 병렬화와 타임아웃 단축으로 고쳤다.
- 장비 인벤토리를 등급색·강화 표시·골드·카테고리 탭(전체/무기/방어구/장신구/보석류)이 있는 아이콘 그리드로 재작성했다. 신규 슬롯 Accessory·Gem을 추가하고 DB 스키마(Item.Rarity, CharacterItem.EnhanceLevel, CharacterEquipment 슬롯 범위 확장)를 SQLite·MySQL·PostgreSQL 3종 모두 마이그레이션과 함께 변경했다.
- 각 부분을 raw TCP 테스트 클라이언트로 서버까지 직접 붙여 실제 동작을 확인했고, `Run-Checks.ps1`과 `Invoke-DB03Checks.ps1`(3개 provider) 전체 회귀도 통과시켰다.

## 2026-09-08 18:12:18 KST 최소 구성 서버 실행 스크립트 추가와 클라이언트 실행 검증

- 월드1만 사용하는 클라이언트 테스트를 위해 `tools/local/Start-MinimalServers.ps1`을 새로 만들었다. Login·CharacterInfo·DBWorker(월드1)·Field(월드1 Map1)·Gateway(월드1)·NPC(월드1) 6개 프로세스만 시작한다.
- 기존 `.local-data/sqlite/master.db`의 World1 GateWayPort가 포트 재배정 이전 값(32451)으로 남아 있던 것을 25215로 갱신했다. `database/fixtures/worlds.json`은 이미 수정되어 있어 앞으로 새로 초기화하면 재발하지 않는다.
- 멈춰 있던 로컬 Redis(`C:\dev_programs\RedisWindows\redis-server.exe`)를 재기동해 복구했고, 재기동 후 6개 서버 기동과 CreateAccount·Login·TestClient 실행까지 정상 동작을 확인했다.
- `docs/usage.md`에 최소 구성 빠른 실행 안내를 추가했다.

## 2026-09-08 17:30:57 KST 로컬 개발 서버 포트를 25211~25225로 재배정

- Login·CharacterInfo·DBWorker(월드1/2)·Gateway(월드1 A/B, 월드2 A)·Field(월드1·2 각 2맵 HTTP/TCP) 등 로컬 테스트 토폴로지 전체 15개 포트를 11xxx/32xxx 대역에서 25211~25225로 순차 재배정했다.
- appsettings 계열, launchSettings.json, GatewayOptions.cs·FieldOptions.cs 기본값, TestClient 설정, Start-Servers.ps1, EndToEndChecks·T25/T26 검증 스크립트, DB fixture, 관련 문서를 함께 수정했다.
- FieldServer map2의 DbWorkerUrl이 실제로는 CharacterInfoServer 포트를 가리키던 기존 오류와 worlds.json 월드2 gatewayPort가 실제 Gateway 포트와 다르던 기존 불일치는 값만 그대로 이전하고 수정하지 않았다.
- 영향받는 9개 프로젝트를 각각 빌드해 경고·오류 0개를 확인했다.

## 2026-09-08 13:10:46 KST Orca/Codex 훅 타임아웃 재발 원인 조사

- 실제 `CODEX_HOME`의 훅 구성, 래퍼, 백업 파일과 생성 시각·해시를 대조했다.
- Orca 관리 훅이 이전 수정을 다시 덮어쓰고 8개 이벤트에 10초 제한을 재등록한 사실을 확인했다.
- Codex 실행 기록에서 도구 호출 전후로 각각 약 10초가 소요되는 타임라인을 확인했다.
- 설정이나 훅 파일은 변경하지 않고 공식 문서와 공개 이슈를 바탕으로 영구 조치 선택지를 정리했다.

## 2026-09-08 12:21:08 KST Archify 제거와 AOI 섹터 이동 그림 교체

- 전역 `C:\Users\heungbae\.agents\skills\archify` 스킬과 저장소의 기존 Archify 산출물을 제거했다.
- 맵을 정사각형 섹터로 나누고 캐릭터가 C2에서 D2로 경계를 넘는 전후를 비교하는 SVG를 직접 작성했다.
- 이전 AOI의 Leave 영역, 겹치는 유지·Delta 영역과 새 AOI의 Enter 영역을 색상과 엔티티 예시로 표현했다.
- 섹터 인덱스, 좌표 계산, tick별 가시 집합 비교, 느린 클라이언트와 맵 전이 처리를 상세히 설명했다.

## 2026-09-08 12:05:39 KST AOI 구조도와 상세 동작 문서화

- Field 월드 상태부터 spatial grid, 세션별 가시 집합 비교와 송신 큐까지 이어지는 AOI 구조도를 추가했다.
- grid와 세션 상태의 저장 구조, tick별 Enter·Delta·Leave 생성 순서와 예시를 상세히 기술했다.
- 느린 클라이언트의 위치 delta 병합과 맵 전이 시 AOI 상태 교체 경계를 정리했다.
- 후속 설계임을 명시하고 대화형 HTML과 문서용 PNG를 생성·검증했다.

## 2026-09-08 11:47:59 KST 아키텍처 문서 AOI 동작 보강

- AOI가 MapId와 spatial grid로 주변 셀을 계산하는 기준을 정리했다.
- 관심 영역 변화에 따른 `EntityEnter`, `EntityDelta`, `EntityLeave`와 느린 클라이언트의 위치 delta 병합 원칙을 기술했다.
- 현재는 AOI가 미구현이며 같은 Field의 전체 snapshot을 100ms마다 전송한다는 경계를 명확히 했다.

## 2026-09-08 11:42:15 KST 사용·아키텍처 문서 통합

- 로컬 실행, TestClient, Login API, 검증과 DB 운영 전환 안내를 `docs/usage.md` 하나로 통합했다.
- 전체 서버 구성, 책임, 데이터 소유권, 입장·게임·맵 전이 흐름을 `docs/architecture.md` 하나로 정리했다.
- 기존 중복 문서 3개를 제거하고 루트 및 서버별 README와 개발 참고 문서의 링크를 새 문서로 일괄 교체했다.
- `docs`에는 개발 참고 문서 4개와 사용·아키텍처 문서가 각각 1개씩 남도록 정리하고 상대 링크를 검증했다.

## 2026-09-08 11:21:30 KST README 기능 목록과 Login API 문서 분리

- README가 외부 완성도 문서에 의존하지 않도록 현재 구현 기능과 미구현 경계를 본문에 직접 유지했다.
- README 하단의 Login Server API 요약을 `docs/login-server-api.md`로 이동했다.
- 새 API 문서에 공통 규칙, 엔드포인트와 인증 흐름을 정리하고 관련 상세 문서 링크를 검증했다.

## 2026-09-08 11:10:56 KST README 현재 구현 기능 정리

- 루트 README 상단에 계정·접속, 캐릭터·장비, 월드·NPC, 데이터 안정성, TestClient·자동 검증 기능 목록을 추가했다.
- 아직 구현되지 않은 전투·성장·확장성·소셜·공개 운영 범위를 구분하고 관련 실행·검증 문서를 연결했다.
- 기술 스택과 관계형 DB 지원 범위를 최신화하고 존재하지 않던 아키텍처 문서 링크를 실제 문서로 교체했다.

## 2026-09-08 11:00:06 KST A. 장비와 온라인 캐릭터 T01~T09 구현

- 세 DB에 체형·직업·장비 스키마와 migration을 추가하고 슬롯별 Master 장비 15종 및 직업별 기본 장비를 구성했다.
- Gateway–Field–DBWorker 장비 조회·멱등 변경·외형 전파와 TestClient 온라인 생성·장비 UI·캐릭터별 렌더링을 연결했다.
- 미소유·슬롯·레벨·owner·version·중복 명령, 기존 캐릭터 migration과 재접속 복원을 자동 검증했다.
- 전체 빌드 경고·오류 0개, SQLite·MySQL·PostgreSQL DB03와 13개 프로세스 종단 검사를 통과했다.

## 2026-09-08 09:56:11 KST 후속 구현 계획 체크리스트화

- 서버 후속 구현 계획 상단에 T00~T28 태스크 체크리스트를 추가했다.
- 장비·전투·동기화·보안·운영·MMO 콘텐츠 단계와 태스크별 선행 조건을 명시했다.
- 코드·스키마·문서와 자동 검증이 모두 완료된 경우에만 체크하도록 완료 기록 규칙을 추가했다.

## 2026-09-08 09:46:26 KST 서버 완성도 재점검과 장비 그래픽 테스트 개선

- 현재 서버를 접속·이동 기반 프로토타입과 플레이 가능한 MMORPG 기준으로 나눠 점검하고 후속 구현 계획을 문서화했다.
- 인벤토리·장착, 전투·성장, 관심 영역, 보안·운영 관측의 우선순위와 데이터·프로토콜·검증 방법을 정리했다.
- 저장 캐릭터가 없어도 `equip` 화면을 바로 열고 다섯 슬롯의 4가지 상태를 이름 있는 버튼으로 교체할 수 있게 개선했다.
- TestClient와 6종 서버 빌드가 경고·오류 없이 성공했고 모든 장비 슬롯의 격리 저장·복원 smoke 검사를 통과했다.

## 2026-09-07 23:17:29 KST T26·DB03·T27·T28 전체 완료

- 동일 RequestId 동시 재전송, DB·Field queue 상한, transfer 취소와 SQLite 쓰기 경합 처리를 보완했다.
- 실제 SQLite·MySQL·PostgreSQL 공통 계약과 SQLite·Redis 13프로세스 종단·장애·재시작 검증을 통과했다.
- 전체 restore와 13개 프로젝트 빌드가 경고 0개·오류 0개로 성공했고 ClientOnly IME·세이브·장비 smoke를 통과했다.
- 구현 계획 31개 Task, 6종 서버 README, 로컬 실행·검증·제약 문서를 최종 결과와 일치시켰다.

## 2026-09-07 20:05:26 KST T25 장애 격리 완료 및 T26 핵심 검증 보강

- 월드 1 Field·DBWorker를 각각 중지해도 월드 2의 준비된 입장 ticket이 정상 입장·퇴장하는 자동 검증을 추가했다.
- runtime save 재전송 멱등성·payload 충돌, writer 교체, Redis 장애·캐시 삭제 경쟁, DBWorker 지연, NPC 소유권·복구·snapshot 만료를 격리된 검증으로 확인했다.
- 실제 Map1→Map2 포털 전이와 저장·재입장 흐름을 추가하고, Gateway의 Map2 입장 거부 결함을 수정했다.
- 전체 빌드와 ImplementationChecks, T25 자동 검증을 통과했다. PostgreSQL 및 일부 T26 환경 장애 시나리오는 별도 환경이 필요해 남아 있다.

## 2026-09-07 19:19:46 KST 확장 로컬 종단 검증

- EndToEndChecks에 월드 2 입장, Gateway A/B ticket 단일 소비, 서로 다른 Gateway의 두 사용자 snapshot 검증을 추가했다.
- Map1 NPC fixture의 충돌 좌표를 유효한 순찰 좌표로 수정했다.
- 전체 로컬 빌드와 ImplementationChecks, SQLite·Redis 기반 13개 서버 종단 검사를 통과했고 종료 뒤 PID 기록과 테스트 포트가 남지 않음을 확인했다.
- PostgreSQL 계약, 포털 전이·재입장, 장애 주입·재시작 시나리오는 미완료로 유지했다.

## 2026-09-07 17:21:36 KST T21~T24 Field 전이와 NPC 동기화

- Map1/Map2 포털, 정적 Field route, prepare·commit·activate 기반 Field 전이와 Gateway route epoch 갱신을 구현했다.
- DBWorker NPC 임대·상태 API와 version 반환을 추가하고 NPCServer의 순찰·저장·종료 처리를 연결했다.
- Field의 NPC snapshot owner/epoch·순서·만료 검증과 TestClient NPC 표기를 연결했다.
- DBWorker, FieldServer, GatewayServer, NPCServer, TestClient 빌드 및 SQLite 구현 검사를 경고/오류 없이 통과했다.

## 2026-09-07 16:32:45 KST T16~T20 완료 조건 보완

- SHA-256 ticket·로그인 generation·조건부 계정 임대와 1102/1103 정상 퇴장 수명을 완성했다.
- Field 상태를 단일 런타임 큐와 DBWorker 전용 처리기로 분리하고, 권위 이동·저장 실패 보호를 보완했다.
- Gateway-Field link epoch·Ping/Pong·장애 정리와 TestClient snapshot 필터·보간·퇴장을 연결했다.
- 서버 프로젝트와 SQLite 구현 점검을 경고·오류 없이 통과했고 TestClient는 기존 WFO0003 경고 1개 외 오류 없이 빌드했다.

## 2026-09-07 15:52:57 KST T16~T20 필드 런타임·온라인 이동 구현

- Redis 단기 ticket의 원자적 소비와 계정 임대 갱신·조건부 해제를 추가했다.
- DBWorker 런타임 소유권, Field 월드 루프, 공유 충돌 맵과 서버 권위 이동을 연결했다.
- Gateway-Field 내부 TCP 전달, MapId 기반 Field 라우팅, TestClient 스냅샷 이동·주변 표시를 구현했다.
- DBWorker·Login·Gateway·Field·검증 프로젝트 빌드와 SQLite 구현 검증을 통과했다.

## 2026-09-07 13:44:06 KST T06~T10 온라인 최소 입장 구현

- 온라인 캐릭터 선택·생성·삭제·입장을 서버 ID 기반으로 연결하고 결과 뒤 목록을 재조회한다.
- FieldServer 내부 Join·Leave·Renew API와 임대 만료 레지스트리를 추가했다.
- Gateway의 계정 단위 중복 방어, Field 작업 큐, 입장 결과 1101 및 임대 갱신을 연결했다.
- Gateway·FieldServer·TestClient 빌드와 SQLite·Field 레지스트리 검증을 완료했다.

## 2026-09-07 12:54:26 KST T02~T05 공유 프로토콜·LoginServer·TestClient 구현

- 공유 MemoryPack 프로토콜과 Gateway 패킷 경계를 분리하고 프레임 크기 검증을 추가했다.
- 캐릭터 생성·삭제를 SQLite 트랜잭션으로 묶고 월드·소유자·삭제 상태와 기본 외형 API를 보완했다.
- TestClient에 온라인 HTTP/Gateway 기반과 계정 생성·로그인·월드 선택 비동기 화면 흐름을 추가했다.
- LoginServer, ImplementationChecks, TestClient 빌드와 SQLite 생성·삭제 검증을 완료했다.
## 2026-09-07 11:52:22 KST — DB02 스키마와 SQLite 개발 초기화 구현

- SQLite·MySQL·PostgreSQL의 Account·Master·Game DDL과 초기 migration 파일을 추가했다.
- JSON fixture와 DatabaseSetup CLI로 SQLite 개발 DB 네 개의 스키마 버전·WAL·FK·기준 자료를 명시적으로 초기화하도록 구현했다.
- 격리된 SQLite DB에서 재실행 후 월드·외형·NPC fixture와 사용자 캐릭터 보존을 확인했다.
- MySQL·PostgreSQL 실제 DB 적용과 운영 데이터 이전은 DB03 범위로 남겼다.

## 2026-09-07 11:31:06 KST — T01·DB01 구현 및 DB02 초기 스키마 착수

- T01에서 SDK·작업 트리·기존 세 프로젝트를 확인하고, LoginServer·GatewayServer·TestClient의 기준 빌드를 기록했다.
- DB01에서 SharedPersistence provider/DI 경계와 SQLite·MySQL·PostgreSQL 방언 처리를 추가하고 LoginServer의 직접 MySQL 연결 생성을 제거했다.
- SQLite 임시 DB의 연결·CRUD·초기 DDL 실행과 잘못된 Provider 거절을 빠르게 검증했으며 LoginServer와 검증 프로젝트를 경고·오류 없이 빌드했다.
- DB02는 SQLite Account·Master·Game 초기 스키마만 추가했다. fixture, 초기화 CLI, MySQL·PostgreSQL DDL과 migration은 미완료로 남겼다.

## 2026-09-07 10:56:36 KST — SQLite 개발 및 운영 DB 교체 명세 추가

- 구현 명세에 개발 SQLite와 운영 MySQL·PostgreSQL을 설정/DI로 선택하는 SharedPersistence 구조와 Account·Master·월드 Game 연결 정책을 추가했다.
- DB01~DB03 Task를 추가하고 기존 Task와의 선행 순서·완료 조건을 갱신하여 총 31개 개발 Task로 정리했다.
- DB별 스키마·키 반환·잠금·트랜잭션·임대 시각·중복 요청·개발 초기화와 실제 3종 DB 계약 검증을 구체화했다.
- 공식 문서로 주요 엔진 차이를 확인하고 문서의 Task·JSON·코드 블록을 점검했다. 프로그램 코드·DB·CI는 변경하지 않았다.

## 2026-09-07 10:35:05 KST — 전체 서버 구현 Task 목록과 누락 명세 보완

- `docs/implementation-plan.md` 상단에 T01~T28 체크리스트, Task별 완료 판정·검증 기록·선행 의존 규칙을 추가했다.
- README 구조도와 대조하여 빠져 있던 CharacterInfoServer·DBWorkerServer·NPCServer를 최종 필수 구현 범위에 포함했다.
- 원본 DB 소유권·캐시·입장 ticket·서버 이동·필드 인계·NPC 순찰/저장/동기화와 다중 서버 검증 명세를 추가했다.
- 기존 최소 입장은 중간 단계로 정리했으며 실제 개발을 수행하지 않았으므로 개발 Task는 모두 미완료로 유지했다.

## 2026-09-07 10:11:28 KST — 다음 개발 세션용 상세 구현 명세 작성

- 현재 LoginServer, GatewayServer, TestClient 코드를 조사하여 구현 상태와 연동에 필요한 선행 수정을 정리했다.
- `docs/implementation-plan.md`에 서버 접속·최소 필드 입장을 제안 범위로 명시하고 파일별 변경, HTTP·TCP 계약, 상태 전이와 장애 정리 절차를 작성했다.
- 순차 구현 체크리스트, 정상·실패·동시성 검증, 로컬 실행 절차와 다음 모델에 전달할 작업 지시문을 포함했다.
- 문서 작업만 수행했으며 프로그램 코드·DB·CI를 변경하거나 빌드·통합 테스트를 실행하지 않았다.
## 2026-09-07 14:30:38 KST T11~T15 DBWorker·Character Info·Login 전환 구현

- 월드 DBWorker의 캐릭터 원본·runtime 소유권/버전 API와 요청 영수증 기반 중복 방지를 추가했다.
- CharacterInfoServer가 월드 DBWorker를 호출하고 Character Redis 목록 캐시와 변경 무효화를 처리하도록 구성했다.
- LoginServer의 캐릭터 API를 내부 HTTP 클라이언트로 전환하고 GameDB 저장소·접속 정보 의존을 제거했다.
- SQLite 개발 데이터 초기화 및 ImplementationChecks, 세 서버 프로젝트 빌드를 검증했다.
## 2026-09-11 19:17 KST R09 정상 종료·V04 Login HTTPS 종단 검증

- Login HTTPS 지문 고정 경로로 전체 EndToEndChecks를 실행했고, 같은 포트의 평문 HTTP 요청이 거절됨을 확인했다.
- 여섯 서비스의 공통 `/internal/shutdown`과 운영 키 수용을 적용해 Gateway → Field → NPC → DBWorker → CharacterInfo → Login 순서로 15개 로컬 프로세스가 모두 drain·종료됐다.
- 로컬 기본 포트 6379은 인증 요구 Redis였고, 인증 없는 WSL Redis `127.0.0.1:6390`을 명시해 종단 검사를 재현했다.
- 검증: EndToEndChecks 통과, plaintext Login 거절, Stop-Servers 정상 종료 전부 확인.
## 2026-09-11 21:51 KST R06 비동기 예외·콜백 격리

- Field 루프 커맨드 실패가 다음 틱을 멈추지 않는 단위 테스트를 추가하고, 실패 횟수를 `field.command.failed` 지표로 기록하게 했다.
- Field DB 소비자와 DBWorker 주기 서비스, Gateway 필드 탐색을 회차 단위로 격리해 예외 한 번이 호스트 종료로 이어지지 않게 했다.
- Gateway 소켓·Redis 구독 콜백, 손교환 역직렬화, 결과를 기다리지 않는 전달·전이·소셜 작업을 오류 로그와 연결했다.
- 검증: 전체 빌드 경고 0·오류 0, 단위 테스트 144건 통과, 관찰되지 않은 fire-and-forget 작업 없음.
## 2026-09-11 21:53 KST R07 사망·부활 긴급 저장 보장

- 진행 중인 주기 저장과 사망 상태 변경이 겹칠 때 긴급 저장 보류가 유지되는 경로를 단위 테스트로 고정했다.
- 첫 저장 완료 뒤 Field 루프가 보류를 소비해 `DeadAtUnixMs`가 있는 두 번째 저장을 보내는 것을 가짜 DBWorker 요청 기록으로 확인했다.
- 저장 중인 사건 상태가 조용히 건너뛰지 않도록 하는 기존 구현의 회귀를 막는다.
- 검증: 전체 빌드 경고 0·오류 0, 단위 테스트 145건 통과.
## 2026-09-11 22:00 KST R02·V03 Field DB 레인 분리 검증

- Field DB 요청을 입장·저장·콘텐츠 레인으로 분리하고 저장 레인의 병렬 소비자를 사용하는 경로를 완성했다.
- `field.db.queue.rejected{lane}`와 `field.db.queue.depth{lane}`를 추가해 레인별 거절·적체를 관측하게 했다.
- 가짜 DBWorker 단위 테스트와 구현 검사에서 저장 적체 중 입장 통과, 각 레인의 독립 상한을 검증했다.
- 검증: 전체 빌드 경고 0·오류 0, 단위 테스트 145건 통과, 인증 없는 Redis 6390에서 구현 검사 통과.
## 2026-09-11 22:06 KST V02 퇴장 경합 종단 검증

- 종단 검사에 퇴장 응답 직후의 즉시 재입장 확인을 유지하고, 저장 주기 직전 퇴장을 다섯 번 반복하는 시나리오를 추가했다.
- 이동하지 않는 유효 입력으로 포털 전이 없이 주기 저장과 퇴장의 경합만 재현한다.
- Login HTTPS 지문 고정과 Gateway 암호화 연결을 포함한 전체 종단 검사가 통과했다.
- 검증: 인증 없는 Redis 6390의 15개 로컬 서버에서 `EndToEndChecks.dll` 통과.
## 2026-09-11 22:13 KST V05 200명 짧은 안정성 확인

- 인증 없는 Redis 6390의 로컬 서버에서 1채널 200명을 60초 램프업 후 180초 동안 실행했다.
- 입장 200/200, 연결 끊김 0, 이동 RTT p50/p95 122.06/171.56ms를 기록했다.
- 실행 시각의 Field 저장 실패와 Gateway 퇴장 거절은 각각 0건이고, 세 DB 레인의 대기 깊이는 모두 0으로 복귀했다.
- 결과 원본은 `artifacts/v05-200-bots.json`이며, 1,000명 재측정은 수행하지 않았다.
## 2026-09-11 22:17 KST R04 Login HTTPS 지문 고정 문서 정합성

- Login HTTPS 전용 리스너와 공통 지문 고정 클라이언트의 구현·종단 검증을 보안, 운영 격차, 사용 안내에 반영했다.
- Login HTTP가 현재 평문이라는 낡은 경계 서술을 제거하고, 로컬 통합 실행과 배포의 HTTPS·지문 환경 변수를 명시했다.
- 전체 종단 검사는 HTTPS Login과 Gateway 암호화 연결을 포함해 통과했고 평문 Login 요청은 거절된다.
- R04의 코드·검증·문서 완료 기준을 함께 닫았다.

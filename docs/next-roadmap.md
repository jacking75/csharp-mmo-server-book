# 다음 로드맵 — 학습 목표와 상용 품질 사이에 남은 것

이 저장소의 목적은 **온라인 게임 서버 개발 방법을 학습하되, 실제 상용 서비스에 투입할 수 있는 품질로 만드는 것**이다
(`README.md` 프로젝트 목적 절). [실전형 게임 서버 로드맵](production-roadmap.md)의 61개 태스크와
[상용과의 차이](production-gap.md)의 P01~P17이 전부 닫힌 뒤, **그 목적에 아직 닿지 못한 곳**을 코드·문서·검증
세 축에서 다시 조사해 이 문서에 모았다. 다음 세션은 이 문서의 태스크 ID로 지시한다.

- 조사 기준 시각: 2026-09-11 00:24 KST
- 조사 기준 커밋: `f3aa3b1` (feat: close the production gap — P01~P17) + 미커밋 문서 변경(README·CLAUDE·AGENTS 의 "프로젝트 목적" 절)
- 조사 범위: 서버 6종·공유 라이브러리 5종·TestClient·tests·tools 의 `.cs` 663개 파일 / 33,730줄, `docs/` 24종과 서버별 README 7종,
  `tools/local`·`tools/ops`·`tools/deploy` 스크립트, `database/migrations` 3-provider 사다리
- 조사 방법: 전체 빌드(`dotnet build MMORPG.slnx` — 경고 0, 오류 0), 단위 테스트(130개 전부 통과), 핵심 경로 정독
  (Field 게임 루프·저장·퇴장·전이, Gateway 입장·퇴장·인계, DBWorker runtime 저장·획득·반납, Login 호스트 구성),
  문서 전수 대조(문서가 말하는 것과 코드가 하는 것)
- **범위 밖**: 대규모·장시간 부하 시험(사용자 지시로 제외), 컨테이너·CI(`production-gap.md` "태스크로 두지 않은 것"),
  결제·PvP 등 [상용과의 차이](production-gap.md) 5절

이 문서는 [실전형 게임 서버 로드맵](production-roadmap.md)·[상용과의 차이](production-gap.md)의 **셋째 로드맵**이다.
앞의 두 문서와 같은 규칙으로 쓰고, 같은 규칙으로 닫는다.

---

## 태스크 목록과 완료 관리

전체 **36개** 태스크다. **체크박스는 이 목록에만 둔다.** 상세(2~5절)에는 체크박스를 두지 않으므로 진행 상태는 늘 여기 한 곳만 본다.

완료 규칙은 앞선 두 로드맵과 같다.

- 코드·설정·문서 반영과 해당 검증이 **모두** 끝났을 때만 `[ ]`를 `[x]`로 바꾼다.
- 완료한 줄 끝에 `완료: 실제 KST 시각, 검증: 검증 위치`를 덧붙인다. 시각은 반드시 시스템 명령으로 확인한 값을 쓴다.
- 같은 변경에서 `working_log.md`와 **이 문서의 해당 상세 절**, 그리고 그 태스크가 가리키는 기존 문서를 함께 갱신한다.
- 정상 경로뿐 아니라 실패·재시작 경계를 검증해야 완료로 본다. **단, 1,000명급 부하 재측정은 요구하지 않는다** —
  R 태스크의 완료 기준은 단위 테스트·`ImplementationChecks`·`EndToEndChecks`와, 필요한 곳에 한해 200명·3분 이내의 짧은 확인으로 잡았다.

### A. 코드 — 측정으로 드러났거나 정독에서 확인한 런타임 결함 (R)

- [x] **R01** — 주기 저장을 캐릭터마다 다른 시각에 흩는다. 5초마다 전원이 한 틱에 몰리는 것이 P09 병목의 원인이다. (2.1절) 완료: 2026-09-12 02:19 KST, 검증: `FieldRuntimeResilienceTests` 포함 단위 테스트 160건 통과
- [x] **R02** — Field 의 DB 작업 큐를 입장·저장·콘텐츠 세 레인으로 나누고 저장 레인의 소비자를 늘린다. 저장이 밀려도 입장은 들어간다. (2.2절) 완료: 2026-09-11 22:00 KST, 검증: 레인별 깊이·거절 지표 추가, `DbOperationProcessorTests` 포함 단위 테스트 통과, 인증 없는 Redis(`127.0.0.1:6390`)에서 `ImplementationChecks.dll` 통과
- [x] **R03** — 퇴장 경로를 깨끗하게 만든다. 진행 중인 주기 저장을 기다린 뒤 마지막 저장을 하고, 저장이 실패해도 writer lease 는 반납한다. 완료: 2026-09-12 02:19 KST, 검증: `FieldRuntimeLeaveTests`와 퇴장 직후 재입장 종단 검사 통과
  지금은 `VersionConflict` 로 퇴장이 503 이 되고 재입장이 최대 20초 동안 `Busy` 다. 루프 밖에서 `CreateSave()` 를 부르는 찢어진 읽기도 함께 없앤다. (2.3절)
- [x] **R04** — Login HTTP 를 HTTPS 로 닫는다(지문 고정). [보안](security.md) 3.3 이 "가장 높은 우선순위로 남는다"고 적은 그 한 구간이다. (2.4절) 완료: 2026-09-11 22:17 KST, 검증: HTTPS 지문 고정 상태의 전체 종단 검사와 평문 Login 요청 거절(V04), 보안·운영·사용 문서 갱신
- [x] **R05** — Login 의 계정 경계를 닫는다 ★. 인증 미들웨어는 본문의 **첫** `AccountId` 로 토큰을 검사하고 컨트롤러는 모델 바인더가 넣은 **마지막** `AccountId` 를 쓴다.
  키를 두 번 적은 본문 하나로 남의 계정 목록 조회·캐릭터 삭제·**남의 캐릭터로 입장**이 된다. 실행으로 확인했다. **이 한 줄이 남아 있으면 R04 를 해도 인터넷에 열 수 없다.** (2.5절) 완료: 2026-09-11 02:59 KST, 검증: `dotnet test tests/UnitTests/UnitTests.csproj --no-restore` (132 통과), `dotnet build MMORPG.slnx --no-restore` (경고 0, 오류 0)
- [x] **R06** — 게임 루프·배경 서비스·소켓 콜백의 예외를 격리한다. 지금은 루프 커맨드 하나의 예외가 Field 프로세스를 통째로 내린다. (2.6절) 완료: 2026-09-11 21:51 KST, 검증: `dotnet test tests/UnitTests/UnitTests.csproj --no-restore` (144 통과), `dotnet build MMORPG.slnx --no-restore` (경고 0, 오류 0), `rg -n "_ = " FieldServer GatewayServer LoginServer` 결과 없음
- [x] **R07** — 사망·부활의 즉시 저장이 진행 중인 주기 저장에 막혀 조용히 건너뛰어지는 것을 고친다. (2.7절) 완료: 2026-09-11 21:53 KST, 검증: `FieldRuntimeUrgentSaveTests` 포함 `dotnet test tests/UnitTests/UnitTests.csproj --no-restore` (145 통과), `dotnet build MMORPG.slnx --no-restore` (경고 0, 오류 0)
- [x] **R08** — DBWorker 쓰기 경로의 작은 결함 묶음: 거래 정산 잠금 순서, 빠진 재시도 래퍼, 친구 추가 트랜잭션, 만료 lease 를 못 보는 GM 이관, 이상 신고 upsert 경합, 같은 손실 기록의 반복 복구, `NpcRepository` 서식. (2.8절) 완료: 2026-09-12 02:19 KST, 검증: SQLite·MySQL·PostgreSQL 확장 계약 검사와 전체 종단 검사 통과
- [x] **R09** — 정상 종료 엔드포인트를 6종 전부에 두고 배포 토폴로지에 적는다. 지금 DBWorker·NPC·Login·CharacterInfo 는 `Stop-Process` 로 죽어 drain 코드가 배포 경로에서 실행되지 않는다. DBWorker readiness 에 Master DB 를 넣고 리미터보다 인증을 먼저 본다. (2.9절) 완료: 2026-09-11 19:17 KST, 검증: 인증 없는 Redis(`127.0.0.1:6390`)에서 15개 로컬 프로세스 기동 후 `Stop-Servers.ps1` 정상 종료 전부 확인
- [x] **R10** — 대기열 SSE 스트림에 계정당 하나·IP 당 상한을 둔다. 지금은 한 계정이 두 스트림을 열어 입장을 두 번 부를 수 있고 한 IP 가 스트림을 수천 개 열 수 있다. (2.10절) 완료: 2026-09-12 02:19 KST, 검증: 계정 중복 스트림 거절·IP 네 번째 스트림 429·순번 push 종단 검사 통과
- [x] **R11** — 캐릭터 생성이 이미 있는 외형 검증(`ValidateCharacterLook`)을 부르게 하고, Login DTO 의 길이·범위 규칙을 채운다. (2.11절) 완료: 2026-09-12 02:19 KST, 검증: `LoginInputValidationTests` 포함 단위 테스트 160건과 종단 검사 통과

### B. 이론 문서 — "무엇을 했나"가 아니라 "왜 그렇게 하나"를 설명하는 학습 문서 (W11~W19)

W01~W10 은 태스크 단위 산출물이라 **개념 단위 공백**이 생겼다. 게임 루프·세션 수명·단일 writer 이론·클라이언트 예측·Redis 패턴 비교·배압 지도·SLO 가
어느 문서에도 이론으로 설명되어 있지 않다(3절 도입부의 커버리지 표). 아래는 그 공백을 개념 단위로 메운다.

- [x] **W11** — `docs/learning-path.md` 학습 경로와 코드 지도. 입문자가 어디서 시작해 어떤 순서로 읽고 어느 파일을 여는지. (3.1절) 완료: 2026-09-12 02:19 KST, 검증: 문서 링크 검사 39개 파일 통과
- [x] **W12** — `docs/glossary.md` 용어집. lease·epoch·admission·route epoch·drain·영수증·사가 등 정의 없이 쓰이는 말들. (3.2절) 완료: 2026-09-12 02:19 KST, 검증: 문서 링크 검사 39개 파일 통과
- [x] **W13** — `docs/game-loop.md` 고정 틱 게임 루프의 이론. 왜 50ms 인가, 왜 단일 스레드 + 커맨드 큐인가, 대안은 무엇인가. (3.3절) 완료: 2026-09-12 02:19 KST, 검증: 문서 링크 검사 39개 파일 통과
- [x] **W14** — `docs/session-lifecycle.md` 세션 수명 상태 기계. 로그인 → 티켓 → 입장 → 갱신 → 재개 → 인계 → drain. (3.4절) 완료: 2026-09-12 02:19 KST, 검증: 문서 링크 검사 39개 파일 통과
- [x] **W15** — `docs/single-writer-and-consistency.md` 단일 writer 와 일관성의 이론. lease·epoch 가 펜싱 토큰인 이유, 낙관적 version, 영수증과 exactly-once, 격리 수준, 저장 주기와 유실 표. (3.5절) 완료: 2026-09-12 02:19 KST, 검증: 문서 링크 검사 39개 파일 통과
- [x] **W16** — `docs/client-prediction.md` 클라이언트 예측·보정·보간(N06)의 설명. 로드맵에 `[x]`인데 문서가 없다. (3.6절) 완료: 2026-09-12 02:19 KST, 검증: 문서 링크 검사 39개 파일 통과
- [x] **W17** — `docs/redis-patterns.md` 이 저장소가 Redis 를 쓰는 방식. Lua 로 원자화한 네 곳, Pub/Sub 과 Streams, TTL 안전망, Sorted Set. (3.7절) 완료: 2026-09-12 02:19 KST, 검증: 문서 링크 검사 39개 파일 통과
- [x] **W18** — `docs/backpressure.md` 배압과 상한 큐의 지도. 모든 큐의 위치·크기·정책·지표 한 표, 거절/폐기/차단의 선택 기준. (3.8절) 완료: 2026-09-12 02:19 KST, 검증: 문서 링크 검사 39개 파일 통과
- [x] **W19** — 기존 문서에 이론 절을 더한다. `network-protocol.md` "전송 선택(TCP·UDP·MemoryPack)", `aoi-implementation.md` "그리드 대신 쿼드트리를 안 쓴 이유와 512px 의 근거", `observability.md` "SLO 와 경보". (3.9절) 완료: 2026-09-12 02:19 KST, 검증: 세 문서 이론 절 확인과 문서 링크 검사 39개 파일 통과

### C. 문서 정합성 — P 시리즈 이전에 쓰여 지금과 어긋나는 서술 (H)

- [x] **H01** — `security.md`·`architecture.md`·`production-roadmap.md` 에서 "클라이언트 구간은 여전히 평문", "쌍별 분리·회전은 아직" 같이 P01·P02 로 닫힌 뒤에도 남은 서술을 고친다. (4.1절) 완료: 2026-09-12 02:19 KST, 검증: 현행 보안 서술 대조와 문서 링크 검사 통과
- [x] **H02** — `skill-system.md`·`combat-system.md` 의 사라진 파일·클래스 참조(`NpcClient`, `database/schema`, `fixtures/skills.json`, `005-skill.sql`, `008-combat-game.sql`)와 시제를 고친다. (4.2절) 완료: 2026-09-12 02:19 KST, 검증: 현행 코드·migration 경로 대조와 문서 링크 검사 통과
- [x] **H03** — `usage.md`·`LoginServer/docs/http-api.md` 의 프로세스 수(13 → 15)·환경변수·API 표(`EnterFieldQueue`, `ClientVersion`, `/ops/*`)를 현재에 맞춘다. (4.3절) 완료: 2026-09-12 02:19 KST, 검증: 15프로세스 기동·엄격 drain과 문서 링크 검사 통과
- [x] **H04** — 서버별 README 7종과 `GatewayServer/ARCHITECTURE.md` 를 P 시리즈 이후로 갱신하고 깨진 링크(`task.md` 3곳)를 없앤다. (4.4절) 완료: 2026-09-12 02:19 KST, 검증: 서버 README·Gateway 구조 문서 대조와 문서 링크 검사 통과
- [x] **H05** — 과거 문서 3종(`final-verification-status.md`·`implementation-verification.md`·`implementation-plan.md`)에 "역사 기록" 배너를 달고, `architecture.md` 머리말이 그것들을 현행 문서처럼 링크하는 것을 끊는다. (4.5절) 완료: 2026-09-12 02:19 KST, 검증: 역사 기록 배너·현행 문서 링크 대조와 문서 링크 검사 통과
- [x] **H06** — `README.md` 문서 절에 W11~W18 을 잇고, 범위 경계 문단에서 R04 로 닫히는 "Login HTTP 는 아직 평문"을 정리한다. (4.6절) 완료: 2026-09-12 02:19 KST, 검증: README 링크·HTTPS 현행 서술 대조와 문서 링크 검사 통과

### D. 검증 — 이번 결함이 다시 들어오지 못하게 (V)

- [x] **V01** — `FieldRuntime` 을 단위 테스트에서 돌릴 수 있게 한다. 틱 한 번을 도는 `RunTick` 을 분리하고 DBWorker 를 가짜 `HttpMessageHandler` 로 대신한다. R01~R03 의 테스트가 전부 여기에 얹힌다. (5.1절) 완료: 2026-09-12 02:19 KST, 검증: `FieldRuntimeFixture` 기반 단위 테스트 160건 통과
- [x] **V02** — `EndToEndChecks` 에 "퇴장 직후 즉시 재입장"과 "주기 저장과 겹친 퇴장"을 넣는다. (5.2절) 완료: 2026-09-11 22:06 KST, 검증: Login HTTPS 지문 고정 상태의 전체 `EndToEndChecks.dll` 통과, 저장 주기 직전 퇴장 5회 포함
- [x] **V03** — `ImplementationChecks` 의 DB 큐 넘침 검사를 레인 단위로 바꾸고, "저장 레인이 가득 차도 입장은 통과한다"를 더한다. (5.3절) 완료: 2026-09-11 22:00 KST, 검증: 인증 없는 Redis(`127.0.0.1:6390`)에서 `ImplementationChecks.dll` 통과
- [x] **V04** — Login HTTPS 종단 검사. 봉인된 Login 으로 전체 `EndToEndChecks` 가 통과하고 평문 요청은 거절된다. (5.4절) 완료: 2026-09-11 19:17 KST, 검증: `EndToEndChecks.dll --gateway-thumbprint ... --login-thumbprint ...` 통과, `http://127.0.0.1:25211/health/ready` 거절 확인
- [x] **V05** — 200명·3분 짧은 확인. `field.db.queue.rejected` 0, Gateway 로그 `Field leave was rejected` 0 을 일제 퇴장에서 확인한다. 대규모 시험이 아니다. (5.5절) 완료: 2026-09-11 22:13 KST, 검증: 1채널 200명·60초 램프업·180초 측정, 입장 200/200·끊김 0·저장 실패 0·퇴장 거절 0
- [x] **V06** — 문서 링크 검사기. `docs/**/*.md` 와 서버별 README 의 상대 링크가 실제 파일을 가리키는지 `Run-Checks.ps1` 에서 확인한다. H 태스크가 다시 낡는 것을 잡는 장치다. (5.6절) 완료: 2026-09-12 02:19 KST, 검증: `Test-DocLinks.ps1` 39개 파일 통과와 `Run-Checks.ps1` 연결 확인
- [x] **V07** — 3-provider DB 계약 검사를 Economy·Combat·Quest·Social·Gm·Anomaly 리포지토리까지 넓힌다. 지금은 Account·Character·Npc 셋뿐이고, R08 의 결함이 전부 검사 밖에서 살았다. (5.7절) 완료: 2026-09-12 02:19 KST, 검증: SQLite·MySQL·PostgreSQL DB03 R01~R12와 공통 계약 검사 통과
- [x] **V08** — 종단 검사의 공백: 우편(검사 0건), 운영 도구의 **성공** 경로(복구·이관), 점검·공지·정지, 퀘스트 완료·보상, 거래 확정 중 끊김, 계정 경계(R05). 운영 키가 없으면 조용히 건너뛰던 구간을 명시적으로 만든다. (5.8절) 완료: 2026-09-12 02:19 KST, 검증: 운영 키를 명시한 15프로세스 전체 종단 검사 통과
- [x] **V09** — 검증 스크립트가 drain 실패를 경고로 삼키지 않게 한다. `Stop-Servers.ps1`·`Stop-Deployment.ps1` 의 종료 요청 실패·시한 초과를 검사 안에서는 실패로 승격한다. (5.9절) 완료: 2026-09-12 02:19 KST, 검증: 전체 종단·대기열 검사 종료에서 15프로세스 엄격 drain 통과
- [x] **V10** — 단위 테스트 공백: 입장 경계(정원·중복·만료), 로그인 잠금, 파티 경험치 분배, 전달 허용 목록과 `PacketId` 의 동기, 인증 미들웨어의 중복 키. (5.10절) 완료: 2026-09-12 02:19 KST, 검증: 관련 테스트를 포함한 단위 테스트 160건 통과

★ 는 **R05** 하나다 — 작고, 가장 먼저 한다. 그다음은 6절의 권장 진행 순서가 말한다. **V01→R01→R03→R07→R02→R06→V03·V02·V05 가 한 묶음**이고, 그 뒤가 R04·V04·R09·R10·R11·R08·V07~V10, 그다음이 H·W 다.

---

## 0. 이 문서의 사용법

1. 다음 세션에서 이 문서를 열고 **`R01부터 시작` 처럼 태스크 ID로 지시**한다.
2. 각 태스크의 상세는 2~5절에 `목적 / 현재 상태(근거) / 구현 방법 / 하지 않는 것 / 완료 기준 / 검증 / 학습 포인트 / 문서 갱신` 형식으로 있다.
   구현 방법에 적힌 파일 경로·클래스·메서드 이름을 그대로 쓴다. 줄 번호는 기준 커밋 `f3aa3b1` 시점이다.
3. 완료 표시는 위 태스크 목록에만 한다.
4. **각 태스크 안에서도 YAGNI·KISS 를 지킨다.** 구현 방법은 "이만큼이면 된다"의 경계이지 "이보다 더"의 초대가 아니다. 태스크마다 "하지 않는 것"을 명시했다.
5. 태스크 ID 접두어 R·H·V 는 기존 F/Q/M/G/N/S/O/C/X/P 와 겹치지 않는다. W 는 로드맵의 학습 문서 번호를 이어 쓴다(W11~).

---

## 1. 조사 결과

### 1.1 결론

**구조는 상용과 같고 코드는 깨끗하다. 그러나 목적에 견주면 다섯 가지가 비어 있다.**

0. **계정 경계가 뚫려 있다.** Login 의 인증 미들웨어(`CheckAuthenticatedUser.GetProperty`)는 본문을 직접 훑어 **첫 번째** `AccountId` 로 토큰을 검사하고,
   컨트롤러는 모델 바인더(System.Text.Json, 중복 키는 **마지막**이 이긴다)가 채운 `request.AccountId` 를 그대로 서비스에 넘긴다.
   `{"AccountId":1,"AuthToken":"내 토큰","AccountId":2,...}` 한 통이면 1번 계정의 토큰으로 2번 계정의 목록을 읽고 캐릭터를 지우고 **그 캐릭터로 입장**한다.
   두 파서의 차이는 실행으로 확인했다(2.5절). 이것은 P01~P17 어디에도 없던, 이 서버를 인터넷에 열 수 없게 하는 **새 이유**다.
1. **측정이 찾아냈지만 고치지 않은 결함이 둘 있다.** P09 가 기록만 남긴 Field DB 작업 큐 병목(저장 174,776건 거절, 실효 저장 주기 14초, 입장 2건 실패)과,
   200명·1,000명 두 번의 일제 퇴장에서 재현된 퇴장 저장 충돌(`VersionConflict` → 503 → 441건)이다.
   후자는 정독에서 **문서에 없던 결과**가 하나 더 드러났다 — 퇴장 저장이 실패하면 writer lease 를 반납하지 않아 **같은 캐릭터의 재입장이 최대 20초 동안 `Busy`** 다.
2. **인터넷에 열지 못하게 하는 마지막 한 구간이 남아 있다.** Login HTTP 가 평문이다. 비밀번호가 그 구간을 지난다.
3. **학습 문서가 "무엇을 만들었나"에 치우쳐 있다.** 보안·AOI·디스커버리·샤딩·부하 방법론은 이론까지 잘 적혔지만,
   게임 루프·세션 수명·단일 writer·클라이언트 예측·Redis 패턴·배압·SLO 는 구현 설명만 있거나 아예 없다.
   그리고 입문자가 어디서 시작해 어떤 순서로 읽어야 하는지 말해 주는 문서가 없다. 여기에 더해 P 시리즈 이전에 쓰인 서술이 곳곳에 낡은 채 남아 있다.
4. **검증이 결함을 잡지 못한 자리가 있다.** `FieldRuntime` 은 단위 테스트에서 돌릴 수 없어 저장·퇴장 경로의 경합이 테스트로 표현되지 않았고,
   종단 검사는 퇴장 뒤 즉시 재입장을 시험하지 않는다. 문서 링크가 깨져도 아무것도 울리지 않는다.
   그리고 DB 계약 검사가 리포지토리 여덟 개 중 셋만 다뤄, 거래 잠금 순서·이상 신고 경합 같은 결함이 검사 밖에서 살았다.

정독에서 드러난 나머지는 하나의 무늬로 모인다 — **"조용히 사라지지 않게 한다"는 원칙이 지켜지지 않은 자리**다. 루프 커맨드 하나의 예외가 프로세스를 내리고(R06),
사망 직후의 즉시 저장이 진행 중 저장에 막혀 소리 없이 건너뛰어지고(R07), DBWorker 는 배포 스크립트가 `Stop-Process` 로 죽여 drain 코드가 한 번도 실행되지 않는다(R09).

이 다섯 가지가 R·W·H·V 다.

### 1.2 목표 대비 판정표

`README.md` 프로젝트 목적 절이 약속한 것을 기준으로 채점했다.

| 약속 | 상태 | 근거 | 담당 |
| --- | :-: | --- | --- |
| 장애를 견디는 설계 — 단일 writer·멱등·트랜잭션·drain·이중화·재입장 | **부분** | 구조는 전부 있다. 그러나 퇴장 저장 충돌 시 lease 미반납으로 재입장이 막히고(R03), 저장 폭주가 입장을 막는다(R01·R02) | R01~R03 |
| 운영 수단 — 배포·마이그레이션·백업/복구·운영 API·감사 로그·관측 | **O** | O01~O06·P05~P08·P10~P12 실측 기록 있음 | 유지 |
| 검증 — 단위·DB 계약·종단·부하 | **부분** | 단위 130·3-provider 계약·15프로세스 종단·1,000명 부하까지 있다. 다만 게임 루프 경합을 단위로 못 쓰고 퇴장 직후 재입장이 빠져 있다 | V01~V05 |
| 정직한 경계 — 못 한 것을 이유와 함께 남긴다 | **O** | production-gap·lessons-learned. 단 낡은 서술이 "지금도 그렇다"로 읽히는 곳이 있다 | H01~H06 |
| 코드는 읽어서 이해된다 | **O-** | 주석 밀도 FieldServer 470/3,704줄, Gateway 611/4,524줄. "왜"가 코드에는 있다. 단 `FieldRuntime`(1,425줄)·`FieldAdmissionProcessor`(885줄)는 큰 편이다 — 나누는 것은 R 태스크 안에서 필요한 만큼만 한다(2.5절) | R01~R03 안에서 |
| 학습 문서 — 왜 그렇게 하는지를 남긴다 | **부분** | 커버리지 표(3절 도입) 기준 16개 개념 중 7개가 이론 없음 | W11~W19 |
| 인터넷에 열 수 있는 최소 조건 | **X** | 계정 경계 우회(R05, 새로 발견), Login HTTP 평문(security.md 3.3 "남은 것") | R05, R04 |
| 검증 없이 믿는 클라이언트 입력이 없다 | **부분** | 본문 `AccountId`(R05), 외형 코드(R11), 대기열 스트림 수(R10) | R05, R10, R11 |
| 조용히 사라지는 실패가 없다 | **부분** | 루프·배경 서비스·콜백의 예외(R06), 건너뛰는 즉시 저장(R07), 실행되지 않는 drain(R09) | R06, R07, R09 |

### 1.3 확인한 사실

| 항목 | 값 |
| --- | --- |
| `dotnet build MMORPG.slnx` | 경고 0, 오류 0 (2026-09-10 22:17 KST 실행) |
| `dotnet test tests/UnitTests` | 130 통과 / 0 실패 (2026-09-11 00:0x KST 실행, 292ms) |
| 추적 `.cs` | 663개 파일 / 33,730줄 (서버 6종 16,133줄, 공유 5종 5,028줄, TestClient 5,141줄, tests 6,244줄, tools 1,184줄) |
| 가장 큰 클래스 | `FieldServer/World/FieldRuntime.cs` 1,425줄, `GatewayServer/Handlers/FieldAdmissionProcessor.cs` 885줄, `DBWorkerServer/CharacterRepository.cs` 562줄 |
| 문서 | `docs/` 24종(그중 과거 기록 4종), 서버별 README 7종, `GatewayServer/ARCHITECTURE.md`, `LoginServer/docs/` 2종 |
| 그림 | `docs/assets/aoi-sector-movement.svg` 1개 + 문서 안 mermaid(architecture 3, combat 3, skill 3, Gateway ARCHITECTURE 다수) |
| 깨진 링크 | `GatewayServer/ARCHITECTURE.md` 의 `task.md` 3곳 (저장소 전체에서 유일) |

### 1.4 이 조사의 방법과 한계

- 핵심 경로(게임 루프·저장·퇴장·전이·입장·인계·runtime 저장·Login 호스트·인증 미들웨어)는 직접 정독했다. 그 밖의 영역(Field 나머지, Gateway·Login 전체, DBWorker·공유 라이브러리·마이그레이션·스크립트, 테스트·도구, 문서 24종)은
  영역별 감사를 병렬로 돌려 보고를 받고, **상위 심각도 항목은 전부 코드로 다시 확인했다.** 계정 경계(R05)는 두 파서의 동작을 작은 프로그램으로 실행해 확인했다.
  R08 의 낮은 항목 일부(응답 코드 불일치, 파티 키 TTL)는 감사 보고를 그대로 옮겼고 그렇게 표시했다.
- 이 문서에 없는 결함이 없다는 뜻은 아니다. 다음 세션에서 R 태스크를 하는 동안 그 경로를 지나면 같은 눈으로 본다.
- 부하 재측정을 하지 않았다. P09 의 숫자를 그대로 근거로 쓴다.

---

## 2. 코드 상세 (R)

### 2.1 R01 — 주기 저장을 캐릭터마다 흩는다

**목적.** Field 가 5초마다 한 틱 안에서 전원의 저장을 한꺼번에 밀어 넣는 것을 없앤다. 몰림이 없으면 64칸 큐는 넘치지 않는다.
[성능 기준선](performance-baseline.md) 9.3 이 세 가지 고칠 방법 중 "1번이 먼저다"라고 적은 그것이다.

**현재 상태(근거).**

- `FieldServer/World/FieldRuntime.cs:1246` — `nextSave` 가 **모든 캐릭터에 공통인 하나의 벽시계 시각**이다.
- `FieldRuntime.cs:1275-1279` — 그 시각이 되면 `foreach (var player in _world.Players) if (player.TryBeginSave(out var save)) _ = PersistInBackgroundAsync(...)`.
  200명이면 한 틱에 200건이 `DbOperationProcessor` 의 64칸 채널(`FieldServer/Infrastructure/DbOperationProcessor.cs:12`)로 들어가고 136건이 즉시 `Overloaded` 다.
- `PlayerState.TryBeginSave`(`FieldServer/World/PlayerState.cs:246-253`)는 `Saving` 플래그만 본다. `Dirty` 는 보지 않는다 — 가만히 서 있어도 5초마다 저장한다.
  이것은 결함이 아니다. **runtime 저장이 writer lease 갱신을 겸하기 때문이다**(`DBWorkerServer/CharacterRepository.cs:189` 의 `LeaseExpiresAtUnixMs=@expiry`,
  `DbWorkerOptions.WriterLeaseSeconds` 기본 20초). 저장 주기가 20초를 넘으면 lease 가 끊긴다.
- 실측: 채널당 34,658~35,176건 거절, 합계 174,776건, 실효 저장 주기 약 14초(performance-baseline 9.3).

**구현 방법.**

1. `PlayerState` 에 저장 예정 시각을 둔다. 다른 타이머들과 같이 **단조 증가 눈금 + 경과 시간**으로 표현한다(벽시계 덧셈을 하지 않는다 — `PlayerState.cs` 머리 주석의 규칙).

   ```csharp
   // 다음 주기 저장의 기준 시각과 그때까지의 간격. 첫 번째 간격만 캐릭터마다 다르다(R01).
   private long _saveAnchorTimestamp;
   private TimeSpan _saveDelay;

   public bool IsSaveDue(long now) => _time.GetElapsedTime(_saveAnchorTimestamp, now) >= _saveDelay;

   public void ScheduleSave(long now, TimeSpan delay) { _saveAnchorTimestamp = now; _saveDelay = delay; }

   /// <summary>
   /// 첫 저장까지의 간격을 캐릭터 번호로 정한다. 연속 번호가 뭉치지 않도록 곱셈 해시를 쓴다 —
   /// characterId % interval 이면 1~200번이 처음 200ms 안에 몰려 흩는 의미가 없다.
   /// </summary>
   public static TimeSpan SaveOffset(long characterId, TimeSpan interval)
   {
       var intervalMs = (ulong)interval.TotalMilliseconds;
       var spread = ((ulong)characterId * 2654435761UL) % intervalMs;
       return TimeSpan.FromMilliseconds(spread);
   }
   ```

2. `FieldWorld` 가 간격을 알고 첫 예정을 잡는다. `FieldWorld` 는 이미 `FieldOptions? options` 를 받는다(`FieldWorld.cs:6`).

   ```csharp
   private readonly TimeSpan _saveInterval = TimeSpan.FromSeconds(options?.SaveIntervalSeconds ?? 5);

   public bool TryAdd(FieldJoinRequest request, RuntimeData runtime)
   {
       ...
       player.ScheduleSave(_time.GetTimestamp(), PlayerState.SaveOffset(request.CharacterId, _saveInterval));
       ...
   }

   /// <summary>
   /// 이번 틱에 저장할 차례인 캐릭터를 고른다. 게임 루프 스레드만 부른다.
   /// 차례를 먼저 다음 주기로 옮기고 나서 저장을 시작한다 — DB 가 느려도 주기가 밀리지 않게.
   /// </summary>
   public void CollectDueSaves(long now, List<(PlayerState Player, PlayerSave Save)> due)
   {
       foreach (var player in _players.Values)
       {
           if (!player.IsSaveDue(now)) continue;
           player.ScheduleSave(now, _saveInterval);
           if (player.TryBeginSave(out var save)) due.Add((player, save));
       }
   }
   ```

   `FieldWorld.Players` 를 돌며 200번 비교하는 비용은 틱당 수 µs 다. 틱 예산(50ms)의 0.01% 미만이므로 별도 자료 구조(우선순위 큐)를 두지 않는다.

3. `FieldRuntime.ExecuteAsync` 에서 `nextSave` 와 그 블록(1246, 1275-1279)을 지우고 아래로 바꾼다. 리스트는 필드로 두고 매 틱 `Clear()` 해 할당을 만들지 않는다.

   ```csharp
   _dueSaves.Clear();
   _world.CollectDueSaves(tickStart, _dueSaves);
   foreach (var (player, save) in _dueSaves) BeginPeriodicSave(player, save, token);   // R03 에서 정의
   ```

   R03 이전에 R01 만 먼저 하는 경우 `BeginPeriodicSave` 자리는 기존 `_ = PersistInBackgroundAsync(player, save, token)` 이다.

4. 지표를 하나 더한다. 지금은 저장 실패가 로그 한 줄(`FieldRuntime.cs:1306` "Player runtime save failed")뿐이라 174,776줄이 찍혀야 알 수 있었다.
   `FieldMetrics` 에 `field.save.failed{result}` 카운터를 두고 `PersistAsync` 실패 분기에서 `_metrics.SaveFailed(saved.Result)` 를 부른다.
   라벨 값은 `CharacterServiceResult` 이름 문자열이다(`Overloaded`, `VersionConflict`, `DatabaseFailure` …). 로그는 그대로 둔다 — 개수는 지표가, 사례는 로그가 맡는다.

5. 설정은 바꾸지 않는다. `Field:SaveIntervalSeconds`(기본 5, 1~30)의 뜻이 "전원 공통 주기"에서 "캐릭터마다의 주기"로 바뀔 뿐이다. `FieldOptions.cs:24` 의 주석에 그것을 적는다.

**하지 않는 것.**

- `Dirty` 일 때만 저장하는 최적화는 넣지 않는다. 저장이 lease 갱신을 겸하므로 "가만히 있는 사람은 10초에 한 번만"으로 바꾸려면 Field 가 DBWorker 의
  `WriterLeaseSeconds` 를 알아야 하고, 그것은 두 프로세스의 설정을 묶는 일이다. 200명 × 0.2회/초 = 초당 40건은 DBWorker 에 부담이 아니다(P09 에서 96,982건을 503 없이 처리했다).
- 저장 간격을 부하에 따라 늘리는 적응형 정책은 넣지 않는다. 몰림을 없애는 것이 목적이고, 그것으로 충분한지는 V05 가 말해 준다.

**완료 기준.**

- 200명이 접속한 Field 에서 어떤 50ms 틱도 저장을 전체 인원의 10% 넘게 시작하지 않는다(단위 테스트로 표현).
- 캐릭터 하나는 여전히 `SaveIntervalSeconds` 마다 한 번 저장된다(첫 저장만 앞당겨진다).
- `field.db.queue.rejected` 가 200명 3분 확인(V05)에서 0 이다.

**검증.**

- `tests/UnitTests/FieldWorldSaveScheduleTests.cs`(신규) —
  (1) 연속 번호 1~200 의 첫 저장 간격이 5초 안에 고르게 흩어진다(어느 50ms 창에도 20명 이상이 없다),
  (2) 간격 전에는 `CollectDueSaves` 가 비어 있고 간격 뒤에는 그 캐릭터가 나온다,
  (3) `Saving` 중이면 다시 뽑히지 않는다, (4) 같은 캐릭터가 두 번째 이후로는 정확히 `SaveIntervalSeconds` 간격이다.
  `FakeTimeProvider.Advance` 로 시간을 민다. 서버·DB 가 필요 없다.
- V01 이 되어 있으면 `FieldRuntimeSaveTests` 에서 틱을 100번 돌려 가짜 DBWorker 가 받은 저장 요청의 시각 분포를 본다.
- V05 짧은 확인.

**학습 포인트.** 주기 작업의 몰림(thundering herd)은 주기 자체가 아니라 **위상(phase)이 같아서** 생긴다. 위상을 흩는 것이 큐를 키우거나 소비자를 늘리는 것보다 먼저다 —
받아 주는 쪽을 키우면 한계가 뒤로 밀릴 뿐이고, 몰림을 없애면 한계가 사라진다.

**문서 갱신.** `performance-baseline.md` 9.3 끝에 "R01 로 고쳤다"와 V05 의 숫자, `architecture.md` "Tick별 처리 순서"에 저장 항목 갱신, `combat-system.md` 5절 "무엇을 저장하고" 의 주기 서술.

### 2.2 R02 — DB 작업 큐를 세 레인으로 나누고 저장 레인의 소비자를 늘린다

**목적.** 입장·퇴장이 저장 뒤에 줄을 서지 않게 한다. "급한 것과 급하지 않은 것이 한 줄에 서 있으면 이렇게 된다"(performance-baseline 9.3)의 답이다.
R01 이 몰림을 없애도 **저장이 밀리는 순간이 입장을 막는 구조**는 그대로이므로 둘 다 한다.

**현재 상태(근거).**

- `DbOperationProcessor.cs:12` — `Channel.CreateBounded<Func<CancellationToken, Task>>(64)` 하나.
- `DbOperationProcessor.cs:77-80` — `ExecuteAsync` 가 `ReadAllAsync` 로 **하나씩 순서대로 `await`** 한다. 왕복 하나가 끝나야 다음이 나간다.
- 입장(`AcquireAsync`), 퇴장(`ReleaseAsync`), 주기 저장(`SaveAsync`), 장비·상점·우편·거래·퀘스트·보상·카탈로그 적재가 **전부 같은 채널**이다(같은 파일 23-75).
- `EnqueueAsync`(82-102)는 `TryWrite` 실패 시 기다리지 않고 `Overloaded` 를 돌려준다. 그래서 큐가 차면 입장이 그 자리에서 `InvalidRequest`(`FieldRuntime.JoinAsync:88`) →
  클라이언트 `FieldEntryRejected`(1102) 가 된다. P09 에서 2명이 이렇게 못 들어갔다.
- DBWorker 쪽 상한: `DBWorkerServer/Program.cs:46` — SQLite 8칸, 그 외 64칸. 넘치면 503 + `Overloaded`(89-110).
- `ImplementationChecks` 의 "Field DB queue overflow" 검사(`tests/ImplementationChecks/Program.cs:984-1000`)가 64칸 하나를 전제한다 — V03 에서 바꾼다.

**레인을 나눠도 안전한 근거(먼저 확인했다).** 레인이 나뉘면 같은 캐릭터의 저장과 콘텐츠 요청이 **동시에** DBWorker 에 갈 수 있다.
그것이 `VersionConflict` 를 만들지 않는 이유는 `CharacterRuntime.StateVersion` 을 올리는 SQL 이 **runtime 저장 하나뿐**이기 때문이다
(`DBWorkerServer/CharacterRepository.cs:189`; `NpcRepository` 의 `StateVersion` 은 `NpcState` 표의 다른 열이다). 상점·보상·장비는 `Character`·`CharacterItem`·`CharacterEquipment` 를
바꾸고 `CharacterRuntime.StateVersion` 을 보지 않는다. 같은 캐릭터의 저장끼리는 `PlayerState.Saving` 이 직렬화하고, 퇴장·전이의 "저장 → 반납" 순서는
호출자가 `await` 로 잇는다(`LeaveAsync:1204`, `CommitTransferAsync:1062-1064`). 즉 **순서 보장은 큐가 아니라 호출자가 하고 있었고**, 큐를 나눠도 그 사실은 변하지 않는다.

**구현 방법.**

1. 레인을 이름 붙인다. `FieldServer/Infrastructure/DbLane.cs`(신규):

   ```csharp
   /// <summary>
   /// DBWorker 요청이 서는 줄(R02). 줄을 나누는 기준은 "밀렸을 때 누가 먼저 통과해야 하는가"다.
   /// 입장·퇴장은 사람이 기다리는 것이라 저장 뒤에 서면 안 되고, 저장은 5초 뒤에 다시 오므로 한 번 밀려도 된다.
   /// </summary>
   public enum DbLane { Admission, Save, Content }
   ```

2. `DbOperationProcessor` 를 채널 셋으로 바꾼다.

   ```csharp
   private readonly Channel<Func<CancellationToken, Task>> _admission = Channel.CreateBounded<...>(64);
   private readonly Channel<Func<CancellationToken, Task>> _save = Channel.CreateBounded<...>(256);
   private readonly Channel<Func<CancellationToken, Task>> _content = Channel.CreateBounded<...>(128);
   ```

   크기의 근거: 입장 64 는 지금과 같다(Gateway 의 입장 워커가 순차라 한 번에 수십을 넘지 않는다). 저장 256 은 R01 뒤의 정상 깊이(1~2)가 아니라
   **재시작 직후 200명이 한꺼번에 돌아오는 경우**의 첫 저장 폭을 받기 위한 값이다. 콘텐츠 128 은 200명이 동시에 상점을 여는 경우다. 셋 다 상수로 둔다 —
   설정으로 빼면 "왜 그 값인가"가 설정 파일로 사라진다.

3. 메서드마다 레인을 정한다. 호출자가 고르는 것은 `SaveAsync` 하나뿐이다.

   | 메서드 | 레인 | 이유 |
   | --- | --- | --- |
   | `AcquireAsync`, `ReleaseAsync` | Admission | 입장·퇴장·전이·만료 정리의 경로 |
   | `SaveAsync(state, DbLane lane, token)` | 호출자가 지정 | 주기 저장은 `Save`, 퇴장·전이·만료 정리의 마지막 저장은 `Admission` |
   | `LoadEquipmentAsync`, `ChangeEquipmentAsync`, `RewardAsync`, `DiscardItemAsync`, `Shop/Mail/Trade/Quest*` | Content | 응답이 늦어도 사람이 나가지는 않는다 |
   | `SkillsAsync`, `CombatCatalogAsync`, `NpcSpawnsAsync` | Content | 기동 직후 한 번 |

   `EnqueueAsync` 에 `DbLane lane` 인자를 더하고 `Writer(lane)` 로 채널을 고른다. 거절 지표는 레인 라벨을 단다.

4. 소비자를 레인마다 띄운다.

   ```csharp
   protected override Task ExecuteAsync(CancellationToken stoppingToken)
   {
       var consumers = new List<Task> { Consume(_admission.Reader, stoppingToken), Consume(_content.Reader, stoppingToken) };
       for (var i = 0; i < _options.SaveWorkers; i++) consumers.Add(Consume(_save.Reader, stoppingToken));
       return Task.WhenAll(consumers);
   }

   private static async Task Consume(ChannelReader<Func<CancellationToken, Task>> reader, CancellationToken token)
   {
       await foreach (var operation in reader.ReadAllAsync(token)) await operation(token);
   }
   ```

   `operation` 안의 예외는 `EnqueueAsync` 가 이미 `TaskCompletionSource` 로 옮기므로(88-93) 소비자 루프는 예외로 죽지 않는다. 그 사실을 `Consume` 위에 주석으로 적는다.
   `FieldOptions.SaveWorkers`(신규, 기본 2, `Validate` 에서 1~8)를 더한다. 생성자에 `FieldOptions` 가 없으므로 인자를 추가하고 `Program.cs:105` 의 DI 는 그대로 통한다(싱글턴 자동 주입).
   `ImplementationChecks:985` 처럼 직접 `new` 하는 곳은 `options` 를 넘긴다.

   저장 워커를 2로 두는 산수: 로컬 배치 Field 4대 × (입장 1 + 저장 2 + 콘텐츠 1) = 16 이 DBWorker SQLite 리미터 8칸을 넘을 수 있다.
   그러나 R01 뒤의 저장은 초당 40건이 흩어져 오므로 실제 동시성은 Field 당 1 근처다. 503 이 나면 `DatabaseFailure` 로 돌아와 다음 주기에 다시 저장되며
   `dbworker.limiter.rejected` 가 그것을 센다. SQLite 리미터를 올리지 않는다 — 파일 하나에 writer 하나라는 SQLite 의 성질이 8의 근거다.

5. 지표. `field.db.queue.rejected` 를 `{lane}` 라벨로 바꾸고, `field.db.queue.depth{lane}` 게이지를 더한다(`ChannelReader.Count` — bounded 채널은 `CanCount` 가 true 다).

6. 호출부. `FieldRuntime` 의 `SaveAsync` 호출 네 곳 — 주기 저장(`PersistAsync` 경유)은 `DbLane.Save`, `LeaveAsync:1204`·`CommitTransferAsync:1062`·`CleanExpiredAsync:1236` 은 `DbLane.Admission`.
   `PersistAsync` 시그니처에 `DbLane` 을 더한다.

**하지 않는 것.**

- 우선순위 큐 하나로 합치지 않는다. 우선순위 큐는 "저장이 영영 굶는" 문제를 새로 만들고, 그것을 막는 에이징까지 넣으면 레인 셋보다 복잡하다.
- 콘텐츠 레인의 워커를 늘리지 않는다. 같은 캐릭터의 상점·우편·거래가 동시에 DBWorker 에 가면 골드 잔액 경합은 DB 트랜잭션이 막지만, **응답 순서가 요청 순서와 달라지는 것**은 클라이언트가 감당해야 한다. 지금은 그 약속이 없다.
- Admission 레인을 둘로 쪼개(입장/퇴장) 나누지 않는다. 둘 다 사람이 기다린다.

**완료 기준.**

- 저장 레인이 256건으로 가득 찬 상태에서 `AcquireAsync` 가 첫 저장이 끝나기 전에 완료된다(단위 테스트).
- 저장 레인은 `SaveWorkers` 개까지 동시에 왕복한다(단위 테스트 — 가짜 핸들러가 최대 동시 요청 수를 센다).
- `ImplementationChecks` 의 큐 넘침 검사가 레인 단위로 통과한다(V03).

**검증.**

- `tests/UnitTests/DbOperationProcessorTests.cs`(신규). `DbWorkerClient` 는 `HttpClient` 를 받으므로 `HttpMessageHandler` 를 상속한 가짜(`FakeDbWorkerHandler`)로 DBWorker 없이 돈다.
  경로별로 지연·응답을 정하고 최대 동시 요청 수를 기록한다. `BackgroundService.StartAsync` 로 소비자를 띄우고 `StopAsync` 로 내린다.
  이 가짜 핸들러는 V01 의 `FieldRuntime` 테스트도 같이 쓴다 — `tests/UnitTests/FakeDbWorkerHandler.cs` 한 파일에 둔다.
- V03, V05.

**학습 포인트.** 큐를 나누는 기준은 요청의 종류가 아니라 **밀렸을 때의 요구**다. "누가 기다리는가, 다시 올 수 있는가, 순서가 중요한가" 세 질문의 답이 같은 것끼리 한 줄에 선다.
그리고 순서 보장이 어디에 있는지(큐인가 호출자인가)를 먼저 확인해야 큐를 안전하게 바꿀 수 있다.

**문서 갱신.** `performance-baseline.md` 9.3, `architecture.md` "구성 요소와 책임"의 Field 행, W18 배압 지도의 표.

### 2.3 R03 — 퇴장 경로를 깨끗하게 만든다

**목적.** 나가는 사람의 마지막 저장이 주기 저장과 부딪히지 않게 하고, 부딪혀도 lease 를 반납해 재입장이 막히지 않게 한다.
"자료가 사라지지는 않지만 퇴장 경로가 깨끗하지 않다"([AOI 구현](aoi-implementation.md) 5절, [성능 기준선](performance-baseline.md) 9.4)를 닫는다.

**현재 상태(근거) — 실패가 일어나는 순서.**

1. 틱에서 `player.TryBeginSave(out save)` 가 `Saving = true` 로 만들고 `PersistInBackgroundAsync` 를 던진다(`FieldRuntime.cs:1278`). 이 저장은 `StateVersion = v` 를 들고 나간다.
2. 그 사이 Gateway 가 `/internal/field/leave` 를 부른다. `LeaveAsync`(1193-1206)는 루프에서 `_registry.Leave` 로 캐릭터를 월드에서 빼고, **루프 밖에서** `PersistAsync(player, token)`(1292-1295) →
   `player.CreateSave()` 로 또 다른 저장을 만든다. 이 저장도 `StateVersion = v` 다 — 1번 저장의 완료 콜백 `player.Saved(...)` 는 루프 커맨드로 들어가 **다음 틱에야** `StateVersion` 을 `v+1` 로 올리기 때문이다(1301).
3. `DbOperationProcessor` 가 직렬이라 1번이 먼저 커밋되어 DB 의 `StateVersion` 이 `v+1` 이 되고, 2번은 `WHERE ... StateVersion=@version` 에 걸려 `VersionConflict`(`CharacterRepository.cs:190`).
4. `LeaveAsync` 는 `PersistAsync` 가 false 를 돌려주면 **`ReleaseAsync` 를 부르지 않고** false 를 돌려준다(1203-1205). `Program.cs:135-139` 가 503 으로 바꾼다.
5. Gateway `FieldAdmissionProcessor.Leave`(724-738)가 `HttpRequestException("Field leave was rejected.")` 를 던지고, `Run`(650-655)이 `FieldLeaveResult(Unavailable=true)` 를 만들며,
   `LeaveFieldHandler.HandleResult`(25-31)가 클라이언트에 `FieldUnavailable` 을 보내고 연결을 닫는다.
6. **DB 의 writer lease 는 그대로 남는다.** `OwnerId = field:{AdmissionId}`, 만료는 마지막 저장 + 20초. 그 안에 같은 캐릭터가 다시 들어오면 `AcquireAsync` 의
   `WHERE ... (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)` 가 0행이라 `Busy`(`CharacterRepository.cs:163-164`) → Gateway 입장 거절. **재입장이 최대 20초 막힌다.** 이것은 어느 문서에도 없던 결과다.

부수 결함: `PersistAsync(PlayerState, token)`(1292-1295)와 `CleanExpiredAsync`(1230-1238), `CommitTransferAsync:1062` 는 **루프 스레드가 아닌 곳에서 `player.CreateSave()` 를 부른다.**
`X`·`Y`·`Hp`·`DeadAtUnixMs` 를 루프가 바꾸는 중에 읽으므로 서로 다른 틱의 값이 한 저장에 섞일 수 있다(찢어진 읽기). 값 하나하나는 32/64비트라 원자적이지만 조합은 아니다.
지금까지 문제가 드러나지 않은 것은 퇴장 직전에는 대개 움직임이 없어서다.

**구현 방법.**

1. 진행 중인 주기 저장을 루프가 기억한다. `FieldRuntime` 에 `Dictionary<string, Task<bool>> _savesInFlight`(입장 번호 → 저장 Task, **루프 스레드 전용**)를 둔다.

   ```csharp
   // 게임 루프에서만 부른다. 완료 커맨드가 같은 큐에 들어오므로 등록·해제 모두 루프에서 일어난다.
   private void BeginPeriodicSave(PlayerState player, PlayerSave save, CancellationToken token)
   {
       var admissionId = player.Admission.AdmissionId;
       _savesInFlight[admissionId] = PersistAsync(player, save, DbLane.Save, token);
   }
   ```

   `PersistAsync` 의 완료 커맨드(1301, 1304)에 `_savesInFlight.Remove(admissionId)` 를 붙인다. `Saved`/`SaveFailed` 와 같은 커맨드 안에서 하므로 경합이 없다.

2. "저장하고 반납한다"를 한 곳으로 모은다. 퇴장·만료 정리·drain 셋이 같은 절차를 쓴다.

   ```csharp
   /// <summary>
   /// 월드에서 이미 뺀 캐릭터의 마지막 저장과 lease 반납(R03). 순서가 전부다 —
   /// ① 진행 중인 주기 저장이 있으면 끝나기를 기다린다(그 결과 커맨드가 StateVersion 을 올린다),
   /// ② 그다음 루프에서 저장본을 만든다(찢어진 읽기 없음, 최신 StateVersion),
   /// ③ 저장하고, ④ 성공이든 실패든 lease 를 반납한다.
   /// 실패해도 반납하는 이유: 이 캐릭터는 이미 월드에 없어 다시 저장할 주체가 없다. 반납하지 않으면 자료는 그대로인데 재입장만 20초 막힌다.
   /// </summary>
   private async Task<bool> SaveAndReleaseAsync(PlayerState player, Task<bool>? inFlight, CancellationToken token)
   {
       if (inFlight is not null) { try { await inFlight; } catch (OperationCanceledException) { } }
       var save = await OnLoopAsync(() => player.CreateSave(), token);
       var saved = await PersistAsync(player, save, DbLane.Admission, token);
       if (!saved)
       {
           _metrics.LeaveSaveFailed();
           _logger.LogError("Final save failed before release. Character={CharacterId} progress since the last periodic save is lost.", player.Admission.CharacterId);
       }
       var released = await _dbWorker.ReleaseAsync(save, token);
       return released.Result == 0;
   }
   ```

   `OnLoopAsync(() => player.CreateSave())` 가 FIFO 큐에서 **`Saved` 커맨드 뒤에** 실행되는 것이 요점이다. `Saved` 는 `inFlight` 가 완료되기 전에 이미 큐에 들어가 있다(1301 이 먼저, `return true` 가 나중).
   그래서 ②의 저장본은 `v+1` 을 들고 나간다.

3. `LeaveAsync` 를 다시 쓴다.

   ```csharp
   public async Task<bool> LeaveAsync(string gatewayInstanceId, string admissionId, CancellationToken token)
   {
       var (player, inFlight) = await OnLoopAsync(() =>
       {
           _pendingBySession.Remove(admissionId);
           if (_world.TryGet(admissionId, out var leaving)) CancelTrade(leaving.Admission.CharacterId);
           var left = _registry.Leave(gatewayInstanceId, admissionId);
           _savesInFlight.Remove(admissionId, out var saving);
           return (left, saving);
       }, token);
       if (player is null) return true;
       return await SaveAndReleaseAsync(player, inFlight, token);
   }
   ```

   반환값의 뜻이 바뀐다 — **"lease 를 반납했는가"** 다. 저장 실패는 로그·지표로 남고 퇴장 자체는 성공이다. `Program.cs:135-139` 의 503 은 반납까지 실패했을 때(DB 다운)만 나며,
   그때는 어차피 lease 가 20초 뒤 만료된다.

4. `CleanExpiredAsync`(1230-1238)와 `DrainAsync`(1215-1228)를 같은 절차로 바꾼다. `TakeExpired` 는 이미 루프에서 돌므로 `_savesInFlight.Remove` 를 그 안에서 함께 한다.
   `DrainAsync` 는 `LeaveAsync` 를 그대로 쓰므로 자동으로 따라온다.
   **만료 정리에는 정상 퇴장이 하는 정리 둘이 빠져 있다** — `_pendingBySession.Remove` 와 `CancelTrade`(1197-1199 에만 있다). lease 가 끊겨 회수된 캐릭터의 거래 상대는 영영 기다리고
   `_pendingBySession` 은 조금씩 샌다. 그 둘을 "월드에서 빼는 일"로 묶어 `LeaveAsync`·`CleanExpiredAsync` 가 같은 함수를 부르게 한다(`RemoveFromWorld(admissionId)`).

5. `CommitTransferAsync:1062` 의 `player!.CreateSave(transfer.TargetMapId, ...)` 도 `OnLoopAsync` 안으로 옮긴다. 전이 저장은 `_savesInFlight` 를 기다릴 필요가 있는가 — 있다.
   전이 중인 캐릭터도 주기 저장 대상이다(`Transferring` 은 `TryBeginSave` 를 막지 않는다). 같은 `SaveAndReleaseAsync` 를 쓰되 저장본의 위치만 목적지로 바꾸는 인자를 준다:
   `SaveAndReleaseAsync(player, inFlight, token, mapId, x, y)` 대신 저장본을 만드는 함수를 넘긴다 — `Func<PlayerSave> createSave`. 오버로드보다 인자 하나가 낫다.

6. 루프 밖 `CreateSave` 를 전부 없앤다. `PersistAsync(PlayerState, CancellationToken)`(1292-1295)를 지우고 남는 호출이 없는지 컴파일로 확인한다.
   `PlayerState.CreateSave` 위에 "게임 루프 스레드에서만 부른다"를 적는다.

7. 지표 `field.leave.save_failed`(카운터). 0이 아니면 조사할 이유가 된다([겪은 실패](lessons-learned.md) 1절의 원칙).

**하지 않는 것.**

- DBWorker 쪽에서 "한 버전 뒤처진 저장도 받아 준다" 같은 완화를 하지 않는다. 낙관적 version 검사를 느슨하게 하면 진짜 충돌(다른 Field 의 저장)도 통과한다.
- 퇴장 저장의 재시도 루프를 넣지 않는다. 기다림(①)으로 충돌 원인이 사라지므로 남는 실패는 DB 장애이고, 그것은 재시도로 풀리지 않는다.
- Gateway 의 퇴장 처리는 바꾸지 않는다. 503 의 뜻이 좁아졌을 뿐 형태는 같다.

**완료 기준.**

- 주기 저장이 진행 중일 때 퇴장해도 `VersionConflict` 가 나지 않고, 퇴장 직후 같은 캐릭터가 즉시 다시 들어온다(단위·종단).
- 마지막 저장이 실패해도 `ReleaseAsync` 가 호출된다(단위).
- `player.CreateSave()` 호출이 루프 스레드 밖에 하나도 없다(코드 검토 + `grep -n "CreateSave(" FieldServer/`).
- 200명 일제 퇴장에서 Gateway 로그 `Field leave was rejected` 0건(V05).

**검증.**

- `tests/UnitTests/FieldRuntimeLeaveTests.cs`(신규, V01 위에). 가짜 DBWorker 가 `CharacterRuntime` 한 행의 `StateVersion`·`OwnerId` 를 메모리에 흉내 낸다(acquire 는 owner 를 잡고 version 1, save 는 version 이 맞으면 +1 아니면 `VersionConflict`, release 는 owner 를 지운다).
  시나리오: Join → 시간을 밀어 저장 차례를 만들고 `RunTick` → 가짜가 응답을 **붙잡고 있는 동안** `LeaveAsync` → 가짜가 응답 → 단언: 저장 요청 두 건의 `ExpectedVersion` 이 1, 2 이고 충돌 0, release 1회, 곧바로 `AcquireAsync` 성공.
  두 번째 시나리오: 마지막 저장을 `DatabaseFailure` 로 만들어도 release 가 온다.
- V02 종단: 퇴장 응답을 받자마자 같은 캐릭터로 재입장한다 — `Busy` 없이 성공해야 한다.
- V05.

**학습 포인트.** 낙관적 동시성은 **같은 writer 안에서도** 두 저장이 겹치면 깨진다. "누가 이 상태의 주인인가"에 이어 "그 주인 안에서 저장은 몇 개가 동시에 나가는가"를 정해야 한다.
그리고 실패 시 자원 반납을 성공 경로에만 두면 실패가 자원을 잠근다 — `finally` 가 있어야 할 자리를 반환값 검사로 대신하고 있었다.

**문서 갱신.** `aoi-implementation.md` 5절·`performance-baseline.md` 9.4 의 "퇴장 경로가 깨끗하지 않다"를 닫고, `lessons-learned.md` 에 "실패 경로에서 lease 를 반납하지 않았다 — 재입장이 막혔다"를 13절로 더한다. W14 세션 수명 문서의 퇴장 단계.

### 2.4 R04 — Login HTTP 를 HTTPS 로 닫는다

**목적.** 비밀번호와 인증 토큰이 지나는 마지막 평문 구간을 닫는다. 서버 간 링크(S02)·클라이언트 게임 구간(P01)과 같은 방식 — **지문 고정** — 으로 한다.

**현재 상태(근거).**

- `LoginServer/Program.cs:153` — `app.Run(configuration["ServerAddress"])`, `appsettings.json` 의 `ServerAddress` 는 `http://0.0.0.0:25211`.
- 부르는 쪽: `TestClient/GameClient.cs:38` (`new HttpClient()`), `TestClient/Networking/ClientNetworkOptions.cs` (`LoginServerBaseUrl`, `GatewayCertificateThumbprint`, 환경변수 `MMORPG_GATEWAY_THUMBPRINT`),
  `tests/LoadClient/Program.cs:10,36`, `tests/EndToEndChecks/Program.cs:7,30`, `tools/ops/Invoke-AutoScale.ps1:20,36`(`Invoke-RestMethod`), `tools/local/Invoke-QueuePushCheck.ps1:36`(`ServerAddress` 를 http 로 띄움),
  [운영 런북](operations-runbook.md) 5절의 예시 명령. Gateway·CharacterInfo·DBWorker 는 Login 을 부르지 않는다(확인: `grep -rn 25211`).
- 서버 간 TLS 의 지문 고정 구현이 이미 있다: `SharedProtocol/InternalSecurity.cs` 의 `InternalTlsOptions`(경로·비밀번호·지문)와 `InternalTls.AuthenticateClientAsync` 의 `RemoteCertificateValidationCallback`.
  개발 인증서는 `tools/local/New-DevCertificate.ps1` 이 만들고(SAN 에 `127.0.0.1`, `localhost` 포함), `Start-Servers.ps1:52-66` 이 두 장(내부 링크·클라이언트 링크)을 준비해 지문을 환경변수와 `.local-data/certs/*.thumbprint` 로 알린다.
- 이 저장소의 PowerShell 은 Windows PowerShell 5.1 을 전제한다(`New-DevCertificate.ps1` 주석 "5.1은 .NET Framework 위에서 돌아 X509CertificateLoader가 없다"). `Invoke-RestMethod -SkipCertificateCheck` 는 PowerShell 7 전용이고, 있더라도 **검증을 끄는 것이라 쓰지 않는다.**

**구현 방법.**

1. **서버.** `LoginServer/Program.cs` 에서 `LoginTls` 절을 `InternalTlsOptions` 로 읽는다(클래스를 재사용한다 — 경로·비밀번호 두 값이면 충분하고, 새 타입은 YAGNI 다).

   ```csharp
   var tls = configuration.GetSection("LoginTls").Get<InternalTlsOptions>() ?? new InternalTlsOptions();
   tls.Validate();
   var serverAddress = configuration["ServerAddress"] ?? throw new InvalidOperationException("ServerAddress is required.");
   var scheme = new Uri(serverAddress).Scheme;
   // 켰으면 https 여야 하고, 끄면 http 여야 한다. 어긋난 조합은 "켠 줄 알았는데 평문" 이라 기동을 막는다.
   if (tls.Enabled != (scheme == Uri.UriSchemeHttps))
       throw new InvalidOperationException("LoginTls and ServerAddress scheme disagree.");
   if (tls.Enabled)
   {
       var certificate = InternalTls.LoadCertificate(tls);
       builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureHttpsDefaults(https => https.ServerCertificate = certificate));
   }
   ```

   HTTP → HTTPS 리다이렉트와 HSTS 는 넣지 않는다. 브라우저가 아니라 게임 클라이언트이고, 지문 고정이 강등을 막는다. **켜면 HTTP 리스너가 없다** — 그것이 "평문 거절"이다.
   `ServerAddress` 를 `https://0.0.0.0:25211` 로 바꾸는 것은 배포·로컬 스크립트가 한다(4번). `appsettings.json` 기본값은 http 로 두어 설정 없는 환경이 지금처럼 돈다(`InternalTlsOptions.Enabled` 의 규칙과 같다).

2. **클라이언트 공통 헬퍼.** `SharedProtocol/PinnedHttpClient.cs`(신규). TestClient·LoadClient·EndToEndChecks 가 같은 코드를 쓴다 — `ClientLinkClient` 머리 주석의 이유와 같다("둘이 따로 구현하면 한쪽만 고쳐지고 그 사실을 아무도 모른다").

   ```csharp
   /// <summary>
   /// Login HTTPS 를 지문으로 알아보는 HttpClient(R04). 지문을 주면 그 인증서 하나만 통과시키고 이름·사슬은 보지 않는다 —
   /// 서버 간 링크(InternalTls)·클라이언트 링크(ClientLinkClient)와 같은 규칙이다.
   /// 지문을 줬는데 주소가 http 이면 만들지 않는다. "지문은 있는데 평문" 이 곧 강등이다.
   /// 지문이 없고 https 이면 운영체제의 신뢰 저장소로 검증한다(상용에서 공인 인증서를 쓰는 경우).
   /// </summary>
   public static class PinnedHttpClient
   {
       public static HttpClient Create(Uri baseAddress, string thumbprint, TimeSpan timeout)
       {
           if (thumbprint.Length > 0 && baseAddress.Scheme != Uri.UriSchemeHttps)
               throw new InvalidOperationException("A pinned Login thumbprint requires an https address.");
           var handler = new SocketsHttpHandler();
           if (thumbprint.Length > 0)
               handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                   certificate is X509Certificate2 presented && string.Equals(presented.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase);
           return new HttpClient(handler) { BaseAddress = baseAddress, Timeout = timeout };
       }
   }
   ```

   지문 비교 로직은 `InternalTls.AuthenticateClientAsync` 와 같은 한 줄이다. 둘을 `CertificatePin.Matches(certificate, thumbprint)` 로 뽑아 공유한다(두 번째 사용처가 생겼으므로 이제 추상화한다).

3. **부르는 쪽 셋.**
   - `TestClient/Networking/ClientNetworkOptions.cs` 에 `LoginCertificateThumbprint`(기본 빈 문자열)와 환경변수 `MMORPG_LOGIN_THUMBPRINT` 읽기를 더한다(`MMORPG_GATEWAY_THUMBPRINT` 와 같은 자리, 같은 주석).
     `Validate` 에 "지문이 있으면 `LoginServerBaseUrl` 은 https" 규칙을 더한다. `TestClient/GameClient.cs:38` 의 `new HttpClient()` 를 `PinnedHttpClient.Create(...)` 로 바꾼다.
   - `tests/LoadClient/Program.cs`, `tests/EndToEndChecks/Program.cs` — `--login-url` 기본값은 그대로 두고, `MMORPG_LOGIN_THUMBPRINT` 가 있으면 `https://127.0.0.1:25211/` 을 기본값으로 삼고 헬퍼로 만든다.
     `GetArgument(args, "--login-thumbprint", 환경변수)` 한 줄이면 된다.
   - `tests/ImplementationChecks` 는 Login 을 부르지 않는다(확인). 바꿀 것이 없다.

4. **스크립트.**
   - `tools/local/Start-Servers.ps1`: `New-DevCertificate.ps1 -Path .local-data\certs\login-dev.pfx -Subject "CN=mmorpg-login-dev"` 로 세 번째 인증서를 만들고
     (`client-link-dev.pfx` 와 나누는 이유는 같은 파일의 주석 그대로 — 노출 범위가 다르다), `LoginTls__CertificatePath/CertificatePassword` 와 `ServerAddress=https://0.0.0.0:25211` 을 Login 프로세스 환경에 넣고,
     지문을 `.local-data\certs\login.thumbprint` 와 `$env:MMORPG_LOGIN_THUMBPRINT` 로 알린다.
   - `Wait-ServerReady` 가 Login 의 `/health/ready` 를 https 로 읽어야 한다. PowerShell 5.1 에서 스크립트 블록을 `ServerCertificateValidationCallback` 에 넣으면 다른 스레드에서 실행되어
     "There is no Runspace available" 로 실패한다. 그래서 `tools/local/Use-PinnedCertificate.ps1`(신규)에 `Add-Type` 으로 C# 정적 클래스를 하나 정의한다:

     ```powershell
     # Windows PowerShell 5.1 의 콜백은 runspace 밖에서 돌므로 스크립트 블록을 쓸 수 없다. C# 한 조각으로 지문을 고정한다.
     Add-Type -TypeDefinition @"
     using System.Net; using System.Net.Security; using System.Security.Cryptography.X509Certificates;
     public static class PinnedCertificate {
         public static string Thumbprint;
         public static void Install() {
             ServicePointManager.ServerCertificateValidationCallback = (sender, cert, chain, errors) =>
                 cert != null && string.Equals(new X509Certificate2(cert).Thumbprint, Thumbprint, System.StringComparison.OrdinalIgnoreCase);
         }
     }
     "@
     [PinnedCertificate]::Thumbprint = $Thumbprint
     [PinnedCertificate]::Install()
     ```

     `Start-Servers.ps1`·`Invoke-EndToEndChecks.ps1`·`Invoke-LoadTest.ps1`·`Invoke-QueuePushCheck.ps1`·`Invoke-GatewayHandoverCheck.ps1`·`Invoke-ProductionGapChecks.ps1`·`tools/ops/Invoke-AutoScale.ps1` 가
     Login 을 부르기 전에 이 파일을 점 찍어 부른다(`. (Join-Path $PSScriptRoot "Use-PinnedCertificate.ps1") -Thumbprint $env:MMORPG_LOGIN_THUMBPRINT`). PowerShell 7 에서도 같은 코드가 돈다.
   - `tools/deploy/deployment.json`·`Start-Deployment.ps1`: Login 항목에 `LoginTls__*` 와 https `ServerAddress` 를 더한다. [운영 런북](operations-runbook.md) 2.2 의 환경변수 표에 추가한다.
   - 런북 5절의 `curl` 예시는 `-k` 로 바꾸지 않는다(검증을 끄는 것). `Invoke-RestMethod` + 헬퍼 예시로 바꾸거나, 공인 인증서 전제로 두고 "개발 인증서에서는 헬퍼를 쓴다"고 적는다.

5. **평문 거절 검사.** V04 의 "https 포트에 `http://` 로 붙으면 실패한다"를 `Invoke-ProductionGapChecks.ps1` 에 P01 의 "A plaintext client must be refused" 옆에 더한다.

**하지 않는 것.**

- 사설 CA·mTLS·인증서 회전 절차는 넣지 않는다. 서버 간 링크와 같은 판단이다(`InternalSecurity.cs` 주석). 상용은 공인 인증서 + 앞단 프록시이고 그때 지문 고정을 빈 문자열로 끄면 된다.
- Login ↔ CharacterInfo 내부 HTTP 는 평문 + 쌍별 키 그대로 둔다. 내부망 구간이고 P02 가 그 위험을 다룬다.
- 앞단 프록시(L7)는 이 저장소 밖이다(P03 "남는 것"과 같은 이유).

**완료 기준.**

- `Start-Servers.ps1` 로 띄운 Login 이 https 로만 듣고, 지문을 가진 TestClient·LoadClient·EndToEndChecks 가 로그인한다.
- 같은 포트에 `http://` 요청은 실패한다(연결이 닫히거나 400).
- 지문을 준 클라이언트에 다른 인증서를 내밀면 요청이 예외로 끝난다(단위).

**검증.**

- `tests/UnitTests/PinnedHttpClientTests.cs`(신규): (1) 지문 + http 주소는 예외, (2) 지문 일치 콜백 true / 불일치 false(`X509Certificate2` 를 `CertificateRequest` 로 즉석에서 만든다 — `ClientLinkSecurityTests` 가 이미 그렇게 한다),
  (3) 빈 지문은 콜백을 달지 않는다.
- V04 종단.

**학습 포인트.** "한 줄 설정"이 한 줄이 아닌 이유는 **부르는 쪽의 신뢰 설정**이 흩어져 있기 때문이다. 그래서 신뢰 설정을 한 곳(헬퍼)으로 모으는 것이 HTTPS 를 켜는 일의 본체다.
그리고 지문 고정은 "누구를 믿는가"를 인프라(신뢰 저장소)가 아니라 코드가 정하게 한다 — 개발 환경의 편의이자 강등 방지 장치다.

**문서 갱신.** `security.md` 3.1 표·3.3 "남은 것"·8절 남은 위험, `production-gap.md` 1.1 "남는 것"·7절, `usage.md` 준비 사항, `README.md` 경계 문단(H06), 런북 2.2·5절.

### 2.5 R05 — Login 의 계정 경계를 닫는다 ★

**목적.** 인증한 계정 밖의 자료에 손을 대는 요청이 서버를 통과하지 못하게 한다. 이 태스크는 작지만 **이 문서에서 유일하게 "서비스 전에 반드시"** 다.

**완료 상태(2026-09-11 02:59 KST).** 다섯 컨트롤러와 대기열의 실행 계정은 미들웨어가 인증해 넣은 `UserInfo.AccountId` 하나로 통일했다. 미들웨어와 MVC 모델 바인더는 모두 중복 JSON 키를 거절하며, `CheckAuthenticatedUserTests`가 중복 키 거절과 정상 인증 계정 전달을 검사한다.

**현재 상태(근거) — 실행으로 확인했다.**

- `LoginServer/Api/Middleware/CheckAuthenticatedUser.cs:127-138` — `GetProperty` 가 `JsonDocument.RootElement.EnumerateObject()` 를 돌며 **첫 번째로 만나는** `AccountId`·`AuthToken` 을 돌려준다.
  그 값으로 `_redis.ValidAuthToken(accountId, authToken)` 을 검사하고(65-72) 통과하면 `context.Items[nameof(UserInfo)]` 에 넣는다.
- 그다음 MVC 가 같은 본문을 `System.Text.Json` 으로 DTO 에 바인딩한다. 이 파서는 중복 키에서 **마지막 값**을 취한다. 조사 중 작은 프로그램으로 확인한 결과:

  | 파서 | `{"AccountId":1,"AuthToken":"t","AccountId":2}` 의 `AccountId` |
  | --- | :-: |
  | `JsonSerializer.Deserialize<Dto>` (모델 바인더와 같은 기본값) | **2** |
  | `JsonElement.EnumerateObject()` 첫 일치 (미들웨어) | **1** |
  | `JsonElement.GetProperty("AccountId")` | 2 |
  | `AllowDuplicateProperties = false` | `JsonException` 으로 거절 |

- 컨트롤러는 인증된 사용자가 아니라 **본문의 값**을 쓴다: `DeleteCharacterController.cs:22`(`request.AccountId`), `CharacterListController.cs:23`, `CreateCharacterController.cs:22`,
  `EnterFieldController.cs:23-25`(`userInfo` 를 꺼내 놓고도 `request.AccountId` 를 넘긴다), `EnterFieldQueueController.cs`(같은 방식).
- `EnterFieldService.cs:57-68` — `EntryAsync(worldId, accountId, nickName)` 으로 **본문 계정**의 캐릭터를 찾고, `charInfo.AccountId != accountId` 는 본문 값끼리 비교라 아무것도 막지 않는다.
  그 뒤 `userInfo`(공격자의 인증 정보)에 피해자의 `CharacterId` 를 넣어 티켓을 발급한다(91-97). Gateway 는 그 티켓을 믿는다.
- `AccountId` 는 자동 증가 정수(`Domain/Account.cs`)라 열거가 쉽다.

**구현 방법.**

1. **믿는 값을 하나로.** 인증 미들웨어가 넣은 `UserInfo.AccountId` 만 계정 번호로 쓴다. 컨트롤러 다섯 곳(`CharacterList`·`CreateCharacter`·`DeleteCharacter`·`EnterField`·`EnterFieldQueue`)에서
   `request.AccountId` 를 서비스에 넘기지 않고 `userInfo.AccountId` 를 넘긴다. 본문의 `AccountId` 는 **인증 재료로만** 남는다(미들웨어가 토큰과 짝지어 검사하는 값).
   서비스 시그니처의 `Int64 accountId` 인자는 그대로 두되 호출자가 무엇을 넣는지가 바뀐다 — 시그니처를 `UserInfo` 로 바꾸는 것은 5개 서비스를 다 건드리는 일이라 하지 않는다.
2. **중복 키를 거절한다.** 두 파서가 같은 값을 보게 만드는 것이 근본 수정이다.
   - 미들웨어 `GetProperty`: 같은 이름이 두 번 나오면 `JsonException` 을 던진다(이미 `catch (JsonException)` 가 `AuthTokenFailWrongKeyword` 로 응답한다, 74-80).
   - `Program.cs` 의 `AddControllers()` 에 `.AddJsonOptions(o => o.JsonSerializerOptions.AllowDuplicateProperties = false)`. .NET 10 의 옵션이다 — 위 표의 마지막 줄이 그 효과다.
   둘 다 한다. 하나는 "인증이 본 값", 하나는 "바인딩이 본 값"의 방어이고, 어느 한쪽만 있으면 나중에 다른 쪽을 고치다 다시 어긋난다.
3. **`EnterFieldService` 의 비교를 뜻이 있게.** `charInfo.AccountId != userInfo.AccountId` 로 바꾼다. 1번 뒤에는 `accountId == userInfo.AccountId` 라 같은 말이지만, 이 줄의 목적(캐릭터 주인 확인)이 코드에 드러난다.
4. **주석.** `CheckAuthenticatedUser` 머리에 "본문을 두 번 읽는 이유(미들웨어는 스트림을 되감아 인증만, 바인더는 DTO)와 두 읽기가 같은 값을 봐야 하는 이유"를 적는다. 이것이 이 결함의 교훈이다.

**하지 않는 것.** DTO 에서 `AccountId` 를 빼지 않는다(클라이언트 3종의 요청 형식이 바뀐다). 토큰을 헤더로 옮기지 않는다(같은 이유. 다음 프로토콜 개정 때 함께 한다 — H03 의 API 문서에 "본문 `AccountId` 는 인증 재료다"를 적는다).

**완료 기준.** 중복 키 본문은 `AuthTokenFailWrongKeyword` 로 거절된다. 정상 본문에서 컨트롤러가 서비스에 넘기는 계정은 항상 인증된 계정이다. 1번 계정의 토큰으로 2번 계정의 캐릭터 입장을 시도하면 `InvalidCharacterInfo` 다.

**검증.** `tests/UnitTests/CheckAuthenticatedUserTests.cs`(신규) — `IRedisStore` 가짜로 미들웨어를 직접 부른다: (1) 중복 `AccountId` → 거절, (2) 정상 → `Items[UserInfo]` 가 인증 계정.
`EnterFieldServiceTests.cs`(신규) — `ICharacterInfoClient` 가짜로 "다른 계정의 캐릭터" → `InvalidCharacterInfo`. V08 종단: 두 계정을 만들고 교차 본문으로 목록·삭제·입장을 시도해 전부 거절되는지 본다.

**학습 포인트.** 같은 입력을 두 번 파싱하면 두 파서의 **차이**가 곧 공격면이다. 인증이 본 값과 실행이 쓰는 값은 한 번 읽은 같은 객체여야 하고, 그럴 수 없으면 두 번째 읽기가 첫 번째와 같음을 검사해야 한다.

**문서 갱신.** `security.md` 8절(남은 위험) 첫 줄에 "닫았다"로 기록, `lessons-learned.md` 14절 "두 파서가 다른 값을 봤다", `LoginServer/docs/http-api.md`.

### 2.6 R06 — 게임 루프·배경 서비스·소켓 콜백의 예외를 격리한다

**목적.** 예외 하나가 프로세스를 내리거나 루프를 조용히 멈추는 자리를 없앤다. .NET 은 `BackgroundService.ExecuteAsync` 가 예외로 끝나면 **호스트를 멈춘다**(`BackgroundServiceExceptionBehavior.StopHost` 가 기본값이고 이 저장소는 바꾸지 않았다).

**현재 상태(근거).**

| 어디 | 무엇이 | 결과 |
| --- | --- | --- |
| `FieldRuntime.cs:1261` `while (_commands.TryDequeue(out var command)) { command(); ... }` | 커맨드 예외를 잡지 않는다 | 루프가 죽고 Field 프로세스가 내려간다 — 맵 전체가 끊긴다 |
| `FieldRuntime.cs:120-125` `QueueMove` 의 람다, `1301`·`1304` 의 완료 커맨드 | `OnLoopAsync`(1320) 만 try/catch 를 두었다 | 같은 큐인데 보호가 다르다 |
| `FieldServer/AdmissionCleanupService.cs:7-11` | `CleanExpiredAsync` 를 감싸지 않는다 | 예외 한 번에 만료 정리가 영영 멈추고 호스트가 내려간다 |
| `FieldServer/Networking/FieldGameServer.cs:36, 65-69` | `_ = ServeAsync(...)` 이고 catch 가 IO·역직렬화 일부 예외만 | MemoryPack 역직렬화 예외가 관찰되지 않은 채 연결이 사라진다 |
| `FieldRuntime.cs:922`(`LoadCatalogsAsync`), `1372`(`ReportAnomalyToReviewQueue`) | `_ =` 로 던지고 catch-all 이 없다 | 예상 밖 예외가 로그 없이 사라진다 |
| `GatewayServer/Networking/GatewayNetworkServer.cs:141-190` `OnConnected`/`OnClosed`/`OnPacketReceived` | SuperSocketLite 콜백에 try/catch 가 없다 | 라이브러리가 삼키는지 프로세스가 죽는지 라이브러리에 달렸다 |
| `GatewayServer/Networking/ClientLinkHandshake.cs:42` | `Deserialize<SecureHandshakeRequest>` 가 try(56~) 밖 | 위조 손교환 한 통이 IO 스레드에서 예외를 낸다 |
| `GatewayServer/Handlers/ChatSubscriber.cs:45-66`, `PartySubscriber.cs:43-79`, `OpsSubscriber.cs:48-78` | Redis 구독 콜백이 역직렬화만 감싼다 | 그 뒤(`Send`·`Kick`·`Teleport`)의 예외로 그 채널 수신이 끊길 수 있다 |
| `GatewayServer/Handlers/SocialHandler.cs:142`, `EquipmentHandler.cs:22`, `MoveInputHandler.cs:21`, `FieldRequestHandler.cs:40` | 좁은 catch + `_ =` | 클라이언트가 응답을 영영 못 받는다 |
| `LoginServer/Infrastructure/Discovery/ScalingWatcher.cs:39-47` | `Evaluate()` 가 무방비, `OperationCanceledException` 만 잡는다 | Login 프로세스가 내려갈 수 있다 |

**구현 방법.** 규칙 넷을 정하고 그 규칙대로 전부 고친다. 규칙은 `docs/game-loop.md`(W13) 6절과 `backpressure.md`(W18) 4절에 적는다.

1. **루프 커맨드는 개별 격리.** `FieldRuntime` 의 커맨드 실행을 한 곳으로 모은다.

   ```csharp
   private void RunCommand(Action command)
   {
       try { command(); }
       catch (Exception exception)
       {
           // 커맨드 하나의 결함이 맵 전체를 내리게 두지 않는다. 대신 반드시 남긴다 — 세지 않으면 조용한 결함이 된다.
           _metrics.CommandFailed();
           _logger.LogError(exception, "Field command failed.");
       }
   }
   ```

   `OnLoopAsync` 의 람다 안 try/catch 는 그대로 둔다(호출자에게 예외를 **돌려주는** 것이 그 목적이라 `RunCommand` 의 것과 역할이 다르다). 지표 `field.command.failed`.
2. **배경 루프는 회차 단위 격리.** `AdmissionCleanupService`·`ScalingWatcher`·`DbOperationProcessor.Consume`(R02)·`GameLogClient`·`OperationReceiptCleanup` 의 `while` 본문을 `try { ... } catch (OperationCanceledException) { throw; } catch (Exception e) { log; }` 로 감싼다.
   회차가 실패해도 다음 회차는 돈다. 이미 그렇게 되어 있는 곳(`NpcLoop` 의 백오프 재시작, `PacketDispatcher.Run`)은 손대지 않는다.
3. **콜백은 경계에서 격리.** SuperSocketLite 콜백 셋과 Redis 구독 콜백 셋의 본문 전체를 try/catch 로 감싸고, 실패하면 로그 + (세션 콜백이면) `session.Close()`. `ClientLinkHandshake.TryComplete` 의 역직렬화를 try 안으로 넣는다.
4. **던져 놓는 Task 는 관찰한다.** `SharedObservability` 에 `Task.Observe(this Task task, ILogger logger, string what)` 확장을 하나 두고 `_ = SomethingAsync()` 를 `SomethingAsync().Observe(_logger, "catalog load")` 로 바꾼다.
   확장은 실패를 `LogError` 로 남기는 것이 전부다. `FieldGameServer.ServeAsync` 는 catch 를 `Exception` 으로 넓히고 예상한 종류(IO·취소)는 Debug, 나머지는 Warning 으로 나눈다.

**하지 않는 것.** `BackgroundServiceExceptionBehavior.Ignore` 로 바꾸지 않는다 — 그것은 "죽지 않는다"가 아니라 "죽은 채로 산다"이고, 어느 루프가 멈췄는지 아무도 모르게 된다. 회차 격리가 답이다.

**완료 기준.** 커맨드에서 예외를 던지는 단위 테스트에서 `RunTick` 이 다음 틱을 돈다(V01). `grep -n "_ = " FieldServer GatewayServer LoginServer` 에 `Observe` 없는 던지기가 없다. 콜백·구독 핸들러 전부가 try/catch 안이다.

**학습 포인트.** 게임 루프는 프로세스의 심장이라 **한 박자의 실패가 심장을 멈추게 해서는 안 된다.** 대신 실패는 반드시 세어야 한다 — [겪은 실패](lessons-learned.md) 1절의 "버려도 세어는 둬야 한다"가 예외에도 그대로다.

### 2.7 R07 — 사망·부활의 즉시 저장이 건너뛰어지지 않게

**현재 상태(근거).** `OnPlayerDied`(`FieldRuntime.cs:292`)와 `ReviveAsync`(429)는 `player.TryBeginSave(out var save)` 가 true 일 때만 저장한다. 주기 저장이 진행 중(`Saving == true`)이면 false 라 **즉시 저장이 조용히 사라진다.**
주석이 막으려던 것 — "부활 직후 프로세스가 죽었을 때 다시 시체가 된다", 죽자마자 재접속해 사망을 지우는 것 — 이 그대로 열린다. 진행 중이던 주기 저장은 사망 전 값을 들고 나갔다.

**구현 방법.**

1. `PlayerState` 에 보류 표시를 둔다.

   ```csharp
   /// <summary>진행 중인 저장이 끝나면 곧바로 한 번 더 저장해야 하는가. 사망·부활처럼 미룰 수 없는 변화가 저장 중에 일어났을 때 선다(R07).</summary>
   public bool UrgentSavePending { get; private set; }

   public void RequestUrgentSave() => UrgentSavePending = true;

   public bool TryBeginSave(out PlayerSave save)
   {
       save = default!;
       if (Saving) return false;
       Saving = true; UrgentSavePending = false;
       save = CreateSave();
       return true;
   }
   ```

2. 사망·부활은 `RequestUrgentSave()` 를 부르고 나서 `TryBeginSave` 를 시도한다. 성공하면 보류가 풀리고, 실패하면 보류가 남는다.
3. `PersistAsync` 의 완료 커맨드(`Saved`/`SaveFailed` 를 부르는 그 커맨드, R03 에서 `_savesInFlight` 정리를 더한 자리)에서 `if (player.UrgentSavePending && player.TryBeginSave(out var next)) BeginPeriodicSave(player, next, token)`.
   같은 커맨드 안이라 루프 스레드다. 저장 실패(`SaveFailed`)여도 보류가 남아 있으면 다시 시도한다 — 사망은 몇 번이고 다시 저장해도 되는 멱등 값이다.
4. 주기 예정(`ScheduleSave`)은 건드리지 않는다. 긴급 저장은 주기와 별개로 "지금 한 번 더"다.

**완료 기준.** 저장이 진행 중일 때 죽으면, 그 저장이 끝난 직후 `DeadAtUnixMs > 0` 인 저장이 한 번 더 나간다(V01 위의 단위 테스트, 가짜 DBWorker 가 두 번째 요청을 기록).

**학습 포인트.** "지금 저장 중이면 건너뛴다"는 주기 저장에는 맞고 사건 저장에는 틀리다. 둘은 같은 함수를 쓰더라도 **누락을 허용하는가**가 다르다.

### 2.8 R08 — DBWorker 쓰기 경로의 작은 결함 묶음

한 태스크로 묶은 이유는 각각이 한두 줄이고 같은 검사(V07)로 닫히기 때문이다. 항목마다 근거와 수정을 적는다.

1. **거래 정산의 잠금 순서** — `EconomyRepository.cs:326-343` `TradeSettleAttemptAsync` 가 `Left → Right` 순으로 갱신한다. 두 정산이 서로 역할을 바꿔 동시에 들어오면(재전송·재접속) MySQL·PostgreSQL 에서 교착이 난다. `FailFromDatabase` 가 전부 `Unavailable` 로 뭉개고 재시도 3회가 감추지만 부하가 커질수록 재시도가 는다.
   **수정**: 두 캐릭터를 `CharacterId` 오름차순으로 정렬해 그 순서로 아이템·골드를 갱신한다. 이 규칙을 W15 5절 "잠금 순서"에 적는다.
2. **빠진 재시도 래퍼** — `RetryDatabaseFailureAsync` 를 `EconomyRepository.MailSendAsync(186)`, `GmRepository.GrantItemAsync(74)`·`TransferCharacterAsync(142)`, `QuestRepository.AcceptAsync(65)` 가 쓰지 않는다. 전부 영수증이나 조건부 UPDATE 로 재시도 안전하다.
   **수정**: 같은 파일의 이웃과 같이 감싼다. `GmRepository` 에는 헬퍼가 없으므로 다른 리포지토리에서 복사한다(다섯 리포지토리가 같은 헬퍼 40~60줄을 각자 들고 있다 — 학습용으로 파일마다 자기완결이라는 판단이면 그 이유를 한 줄 주석으로, 아니면 `RepositoryBase` 로 뽑는다. **이 로드맵에서는 주석만 단다** — 뽑는 것은 여섯 파일을 한 번에 건드리는 일이고 지금 그 값어치가 없다).
3. **친구 추가의 원자성** — `SocialRepository.cs:69-91` `FriendAddAsync` 가 두 `INSERT` 를 트랜잭션 없이 실행한다. 주석은 "한쪽만 걸어 두면 안 된다"고 말하면서 그 상태를 막지 않는다.
   **수정**: `dialect.BeginWriteTransactionAsync` 로 감싼다. `FriendRemove`·`GuildJoin`·`GuildKick` 도 같은 눈으로 보고, 트랜잭션이 없어도 되는 것은 왜 그런지 주석을 단다.
4. **만료된 lease 를 못 보는 GM 이관** — `GmRepository.cs:164-167` 이 `OwnerId` 가 비어 있는지만 본다. Field 가 비정상 종료해 lease 가 만료돼도 `OwnerId` 는 다음 획득 전까지 남으므로, 그 캐릭터의 이관은 재접속 전까지 `Busy` 다.
   **수정**: 다른 lease 검사(`CombatRepository.ProgressAsync`, `EconomyRepository.OwnedGoldAsync`)와 같이 `LeaseExpiresAtUnixMs >= now` 를 함께 본다.
5. **이상 신고 upsert 경합** — `AnomalyRepository.cs:29-70` 가 UPDATE 0행이면 INSERT 한다. 같은 신호 둘이 동시에 오면 한쪽이 `UNIQUE(WorldId,CharacterId,Kind)` 위반으로 catch 에 걸려 `false` 를 돌려준다 — "같은 신호는 한 줄"이라는 설계를 자기가 어긴다.
   **수정**: `dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey` 이면 UPDATE 를 한 번 더 한다.
6. **같은 손실 기록의 반복 복구** — `OpsService.RestoreItemAsync`(`OpsService.cs:133-162`)는 손실 이벤트를 찾아 `request.RequestId` 로 지급한다. `RequestId` 만 바꾸면 같은 이벤트로 몇 번이고 지급된다 — 문서가 "근거 없는 복구는 지급이다"라고 경계한 바로 그 통로다.
   **수정**: `RequestId` 를 운영자가 주지 않고 **이벤트에서 정한다** — `KillRequestId`(`FieldRuntime.cs:405`)와 같은 방식으로 `restore:{worldId}:{eventId}` 의 SHA-256 앞 16바이트를 GUID-N 으로. 같은 이벤트의 두 번째 복구는 영수증 재생으로 끝난다.
   DTO 의 `RequestId` 는 받되 무시하고, H03 의 API 문서에 그렇게 적는다.
7. **응답 코드 불일치(감사 보고, 낮음)** — 같은 `RequestId`·다른 내용을 `EconomyRepository.cs:413`·`QuestRepository.cs:251` 은 `InvalidRequest` 로, `CharacterRepository.cs:292`·`CombatRepository.cs:349`·`GmRepository.cs:199` 는 `RequestConflict` 로 답한다. `RequestConflict` 로 통일한다.
8. **파티 키 TTL(감사 보고, 낮음)** — `GatewayServer/Redis/PartyStore.cs` 의 `party:{id}`·`party-of:{world}:{character}` 에 TTL 이 없다(`InviteLifetime` 만 있다). Gateway 가 해산 전에 죽으면 영구히 남는다.
   **수정**: 파티 명령마다 24시간 TTL 을 다시 건다 — "정상 경로가 반납하고 TTL 이 실패를 받는다"(P13)의 규칙을 파티에도. W17 4절이 이 사례를 쓴다.
9. **`NpcRepository` 서식** — `NpcRepository.cs:45-112` 의 메서드들이 SQL·바인딩·분기·예외 처리를 한 줄(64행은 약 1,900자)에 넣었다. 같은 서버의 다른 리포지토리는 전부 여러 줄이다. 읽어서 이해되어야 한다는 목적에 정면으로 어긋난다.
   **수정**: 다른 리포지토리와 같은 서식으로 다시 쓴다. 동작은 바꾸지 않는다(V07 의 NPC 계약 검사가 그것을 보증한다).

**완료 기준.** 1~6 은 V07 의 새 계약 검사(3-provider)가 실패 → 통과로 바뀐다. 7~9 는 코드 검토.

### 2.9 R09 — 정상 종료 엔드포인트를 6종 전부에 두고 토폴로지에 적는다

**현재 상태(근거).**

- `/internal/shutdown`(`ServiceDrainExtensions.ShutdownPath`)을 매핑한 곳은 `GatewayServer/Program.cs:72` 와 `FieldServer/Program.cs:128` 둘뿐이다(`grep ShutdownPath`).
- `tools/deploy/deployment.json` 의 `Processes` 에서 `ShutdownUrl` 이 있는 것은 field 4개와 gateway 뿐이다. `Stop-Deployment.ps1:38-61` 은 `ShutdownUrl` 이 있는 프로세스에만 종료 요청을 보내고 나머지는 곧장 `Stop-Process`(69) 다. `tools/local/Stop-Servers.ps1` 도 같다.
- Windows 에서 `Stop-Process` 는 `IHostedService.StopAsync` 를 돌리지 않는다(`SharedObservability/ServiceDrain.cs` 주석). 그래서 `DBWorkerServer/Program.cs:81` 의 `AddServiceDrainHandler(readinessGrace: 2초)` 와 `GameLogWriter.cs:71-72` 의 "종료 직전 마지막 flush", NPC 의 lease 반납, Login 의 SSE 정리는 **배포 경로에서 한 번도 실행되지 않는 코드**다.
- [운영 런북](operations-runbook.md) 2.5 는 Gateway·Field 만 `ShutdownUrl` 을 갖는다고 사실만 적었고 **왜 나머지는 없는지 적지 않았다.** "못 한 것은 이유와 함께 남긴다"에 어긋난다.

**구현 방법.**

1. 종료 엔드포인트를 `SharedObservability` 로 올린다. Field·Gateway 가 각자 쓴 코드(`Authorized` + 100ms 뒤 `StopApplication`)가 같으므로 `app.MapServiceShutdown(InternalKeyRing acceptedKeys)` 확장 하나로 만들고 6종이 부른다.
   받는 쪽 키 꾸러미에 `ops` 역할을 더한다 — DBWorker `DbWorkerOptions.Validate` 의 `RequireCallers(... "ops")`, NPC·CharacterInfo·Login 도 같은 방식(`Login:InternalKeys:ops` 등). 로컬은 `Get-InternalKeyEnvironment.ps1` 이 유도한다.
2. `deployment.json` 의 여덟 프로세스 전부에 `ShutdownUrl` 을 적고, `Stop-Deployment.ps1`·`Stop-Servers.ps1` 의 순서를 `gateway → field → npc → db-worker → character-info → login` 으로 한다.
   순서의 이유: Field 가 마지막 저장을 보낼 때 DBWorker 가 살아 있어야 하고, NPC 는 DBWorker 에 lease 를 반납해야 한다. Login 이 마지막인 이유는 다른 것이 내려간 뒤에도 "점검 중"을 답해야 하기 때문이다.
3. DBWorker readiness(`Program.cs:33-40`)에 `Master` 연결을 더한다. 상점·전투 카탈로그·퀘스트가 Master 를 읽는다. `Log` 는 넣지 않는다 — 게임 로그 유실은 버리기 정책(game-log 3절)이라 readiness 를 내릴 일이 아니다.
4. 리미터 미들웨어(`Program.cs:89-111`)가 인증보다 먼저 슬롯을 잡는다. `Authorized(request)` 를 미들웨어로 올려 슬롯을 잡기 **전에** 검사한다 — 인증 실패는 DB 를 쓰지 않으니 슬롯이 필요 없고, 무인증 폭주가 정상 트래픽의 503 이 되지 않는다.
   엔드포인트 안의 `Valid(http, worldId)` 는 그대로 둔다(월드 검사).

**완료 기준.** `Stop-Deployment.ps1` 로 8프로세스를 내렸을 때 DBWorker 로그에 마지막 flush, NPC 로그에 lease 반납이 찍히고 `Stop-Process` 로 죽는 프로세스가 없다(V09 가 이것을 실패 조건으로 본다).

**학습 포인트.** drain 코드가 있다는 것과 drain 이 **일어난다**는 것은 다르다. 종료 경로는 배포 스크립트까지 포함해 한 번 실제로 걸어 봐야 코드가 된다.

**문서 갱신.** 런북 2.5·2.2, `deployment.json` 주석, `observability.md` 5절 "종료를 시작시키는 엔드포인트".

### 2.10 R10 — 대기열 SSE 스트림의 상한

**현재 상태(근거).** `LoginServer/Api/Controllers/EnterFieldQueueController.cs` 는 계정 단위 요청 자물쇠를 의도적으로 지나지 않는다(문서화됨). 그래서 (1) 같은 계정이 스트림을 둘 열면 둘 다 자리가 났을 때 `EnterAsync` 를 부른다 — 티켓 발급이 활성 세션을 막으므로 두 번째는 실패하지만, 막는 곳이 그 한 겹뿐이다.
(2) 계정·IP 당 동시 스트림 수 제한이 없다. `Program.cs` 의 유입 제한은 분당 신규 요청 수라 열어 둔 연결을 세지 않는다. 한 IP 가 1초마다 Redis 를 읽는 장기 연결을 수천 개 열 수 있다.

**구현 방법.**

1. **계정당 하나.** 스트림을 열 때 `SET login-queue-stream:{accountId} {owner} NX EX 20` 을 잡고, 매 폴링(1초)마다 `EX` 를 갱신하며, 끝날 때 주인이 맞으면 지운다(`ReleaseIfOwnerScript` 와 같은 Lua). 못 잡으면 `LoginQueued` 대신 새 오류 `QueueStreamBusy` 를 한 줄 보내고 닫는다.
   자물쇠 자체는 `http-request:{accountId}` 와 같은 모양이고 TTL 이 짧아 크래시 뒤 20초면 풀린다.
2. **IP 당 상한.** 이 엔드포인트에 ASP.NET Core `ConcurrencyLimiter` 정책을 단다 — `RateLimitPartition.GetConcurrencyLimiter(ClientKey(context), _ => new ConcurrencyLimiterOptions { PermitLimit = 3, QueueLimit = 0 })`. 값은 `RateLimit:QueueStreamsPerIp`(기본 3)로 두고 로컬 부하 스크립트가 올린다(부하 봇이 한 IP 라는 사정은 이미 `RateLimit:AuthPermitPerMinute` 와 같다).
3. **Kestrel 의 연결 상한**은 여기서 정하지 않는다. `MaxConcurrentConnections` 는 앞단 프록시 유무에 따라 값이 달라지는 인프라 설정이라 런북 12절 "알려진 한계"에 적는다.

**완료 기준.** 같은 계정의 두 번째 스트림이 `QueueStreamBusy` 로 닫힌다. 한 IP 의 네 번째 스트림이 429 다. `Invoke-QueuePushCheck.ps1` 이 두 경우를 더 본다.

### 2.11 R11 — 캐릭터 생성의 외형 검증과 Login 입력 규칙

**현재 상태(근거).** `CreateCharacterService.cs:24-30` 은 닉네임·체형·직업만 본다. `IMasterDataProvider.ValidateCharacterLook`(`MasterDataProvider.cs:72`, `LoginServer/docs/db-schema.md` 가 "생성 시 검증"이라 적음)은 `MasterDataProvider` 자신의 기본 외형에만 쓰인다(138).
`CreateCharacterInfo.cs` 의 외형 코드 8개는 `[Range]` 없는 `Int32` 라 음수·임의 코드가 CharacterInfo → DBWorker 로 가고, `CharacterRepository.cs:89-91` 은 그 코드를 `CharacterItem` 에 그대로 넣는다(Item 표와 대조하는지는 확인하지 못했다 — 구현할 때 본다).
DTO 규칙: `CreateAccountDto.cs:16` 비밀번호 `[MinLength(1)]`, `DeleteCharacterDto`·`EnterFieldDto` 의 `NickName` 에 `[StringLength]` 없음, `OpsDto` 의 `Quantity` 에 `[Range]` 없음.

**구현 방법.**

1. `CreateCharacterService.CreateAsync` 에서 `_master.ValidateCharacterLook(info)` 를 부르고 오류면 그대로 돌려준다. 이미 있는 검증을 부르는 것이라 새 코드는 두 줄이다.
2. DTO: 비밀번호 `[StringLength(64, MinimumLength = 8)]`(PBKDF2 입력 상한과 최소 길이 — 정책은 security.md 2절에 적는다), 닉네임 `[StringLength(8)]`(서비스가 이미 8 로 자른다), `OpsItemGrantRequest.Quantity` `[Range(1, 100)]`(DBWorker 의 상점 상한 100 과 같다).
3. `CharacterCreationDefaultsService.cs:18` 의 월드 1 하드코딩 — 요청에 `WorldId` 를 더하는 것은 API 변경이므로 하지 않는다. 대신 "기본 외형은 월드마다 같다"는 사실을 그 줄의 주석으로 남기고 Master DB 가 월드별로 달라지면 그때 바꾼다.
4. `CreateCharacterService.cs:37`·`DeleteCharacterService.cs:40` 이 호출마다 새 `RequestId` 를 만드는 것 — 클라이언트 재시도가 새 요청이 되어 DB 멱등이 작동하지 않는다는 지적은 맞다. 그러나 클라이언트가 `RequestId` 를 주게 하는 것은 API 변경이고, 생성은 닉네임 유일성이 두 번째를 막는다(확인할 것). **이번에는 주석으로 사실을 남기고** 다음 프로토콜 개정에 함께 넣는다.

**완료 기준.** 범위 밖 외형 코드로 생성 요청 → `CreateCharacterFailException`(단위 테스트, `IMasterDataProvider` 가짜). DTO 검증은 `ClientAccessTests` 옆의 `LoginDtoValidationTests` 로.

### 2.12 R 태스크 안에서 코드를 나누는 기준

`FieldRuntime.cs`(1,425줄)와 `FieldAdmissionProcessor.cs`(885줄)는 큰 편이지만 **읽어서 이해되지 않는 상태는 아니다** — 메서드마다 "왜"가 있고 절이 나뉘어 있다.
그래서 "나누기 위한 나누기"는 하지 않는다. 다만 R01~R03·R06·R07 이 `FieldRuntime` 의 저장·퇴장·전이 경로를 전부 건드리므로, **그 경로만** 한 파일로 모을 가치가 있다.
콘텐츠 여섯 메서드(`ShopAsync`~`ChangeEquipmentAsync`, 494-824)가 "DB 호출 → 인벤토리 재로드 → 루프에서 반영·응답"을 여섯 번 반복하는 것과, `FieldAdmissionProcessor` 가 Field 로 보내는 HTTP 요청을 11곳에서 같은 헤더 두 줄과 함께 만드는 것은
읽는 데 방해가 되지만 이번 로드맵의 결함과 무관하므로 **W11 의 "큰 파일을 읽는 법"에 지도만 남기고 손대지 않는다.** 그 두 곳을 건드리는 태스크가 생기면 그때 헬퍼(`NewFieldRequest(uri, payload)`)로 뽑는다.

- `FieldServer/World/FieldRuntime.Persistence.cs`(`partial class`)로 `BeginPeriodicSave`·`SaveAndReleaseAsync`·`PersistAsync`·`LeaveAsync`·`CleanExpiredAsync`·`DrainAsync`·`_savesInFlight`·`_dueSaves` 를 옮긴다.
  partial 을 쓰는 이유는 상태(`_commands`, `_world`, `_dbWorker`)를 공유하면서 파일만 나누기 위해서다. 새 클래스로 뽑으면 그 상태를 넘겨야 하고, 그것이 곧 추측성 추상화다.
- 나머지(콘텐츠·전투·전이·시야)는 손대지 않는다. 그 파일들을 읽는 순서는 W11 학습 경로가 안내한다.
- `FieldAdmissionProcessor` 는 이번 로드맵에서 바꾸는 것이 없으므로 나누지 않는다.

---

## 3. 이론 문서 상세 (W11~W19)

**왜 이 태스크들이 있는가.** 로드맵 10절은 "왜 그렇게 했는지(트레이드오프)를 반드시 남긴다"고 정했고 W01~W10 은 그 규칙을 대체로 지켰다.
그런데 문서가 **태스크 단위**(AOI·보안·운영…)로 만들어져, 태스크 경계를 가로지르는 **개념**은 어디에도 모이지 않았다. 조사에서 16개 핵심 개념을 놓고 "이론과 대안까지 설명하는가(a) / 구현만 설명하는가(b) / 없는가(c)"를 판정한 결과다.

| 개념 | 판정 | 지금 있는 곳 | 비는 것 |
| --- | :-: | --- | --- |
| 고정 틱 루프·50ms·단일 스레드 + 커맨드 큐 | b/c | architecture 구성표 한 줄, observability 4절(타이머 드리프트) | 왜 50ms 인가, 왜 단일 스레드인가, 액터 모델과의 관계, 틱 예산 초과 시 무엇이 깨지나 |
| 서버 권위 이동·예측·보정·지연 보상 | b / c | security 7.2(권위의 이유), `TestClient/Scenes/FieldScene.cs:495-545` 주석 | N06 설명 문서 없음, 지연 보상을 안 한 이유 없음 |
| AOI (그리드·셀 크기·enter/delta/leave·O(N²)) | a- | architecture AOI 절, aoi-implementation 1절, performance-baseline 4.3 | 쿼드트리 등 대안 언급 0, 512px·640px 근거 |
| TCP/UDP·프레이밍·MemoryPack·버저닝 | a / c | network-protocol 1~4·6절 | TCP 를 고른 이유, MemoryPack·SuperSocketLite 를 고른 이유 |
| 세션 수명·재개·중복 로그인·일회용 토큰 | b+ / c | architecture 로그인 흐름, security 1절, production-gap 1.3 | N05 재개 설계 문서 없음, 전체를 한 그림으로 보는 곳 없음 |
| 단일 writer: owner/epoch/lease·펜싱·낙관적 version | b | 모든 문서가 "그렇게 한다"고 말함 | 왜 분산 락이 아닌가, epoch 가 펜싱 토큰이라는 것, 시계 불일치 가정 |
| 멱등 영수증·exactly-once·재시도 | a- / c | combat-system 6절, production-gap 3.2 | at-least-once 위의 exactly-once 라는 틀, 재시도 정책 |
| 트랜잭션·격리·데드락·expand/contract | a / c | runbook 7절, production-gap 3.4 | `IsolationLevel.Serializable`(`SharedPersistence/DatabaseDialect.cs:25`)을 쓰는 이유가 어디에도 없음, 잠금 순서 규칙 |
| Redis: Pub/Sub vs Streams·Lua·TTL·Sorted Set | b | architecture 메시지 버스, scale-out 1.3·2.2·5.1 | Streams 비교 0, Lua 네 곳이 무엇을 원자화하는지 한곳에 없음 |
| 디스커버리·route epoch·drain·무중단 교체 | a | scale-out 2절, runbook 2.5, production-gap 1.3 | — |
| 채널/인스턴스·월드 샤딩·캐릭터 샤딩·사가 | a | scale-out 1절, character-sharding-scope | — |
| 배압·상한 큐·부하 차단·우선순위 | b+ | performance-baseline 9.3, game-log 3절, lessons-learned 1절 | 큐 지도 없음, drop-oldest/newest/block 비교 없음 |
| 보안(키 교환·AEAD·재생·핀닝·유입 제한·해시·안티치트) | a | security 전체 | (H01 의 낡은 표만) |
| 관측·경보·SLO | a / c | observability 0·4·5·7절 | SLO·경보 규칙 0 |
| 저장 주기·write-behind·유실 | b | combat-system 5절, aoi-implementation 5절, performance-baseline 9.3 | 패턴 이름·대안 비교, "무엇이 유실되는가" 통합 표 |
| 용량 산정·부하 방법론 | a- | performance-baseline 1·2·8·9.2 | 머신 수 외삽 |

**공통 작성 규칙.** 로드맵 10절의 규칙에 셋을 더한다.
(1) 절마다 **"이 저장소에서는"** 과 **"상용에서는 / 대안은"** 을 나란히 둔다.
(2) 개념마다 **먼저 열 파일**(경로:줄)과 **그것을 증명하는 테스트**를 적는다.
(3) 그림은 mermaid 로 문서 안에 둔다(`docs/assets` 의 SVG 는 이미 있는 것만).
(4) 이미 다른 문서에 있는 내용은 **옮기지 말고 링크한다** — 두 벌이 생기면 한쪽이 낡는다. 예외는 W13·W15 가 흡수하는 짧은 절(아래에 명시).

### 3.1 W11 — `docs/learning-path.md` 학습 경로와 코드 지도

**독자.** 이 저장소를 처음 여는 사람. 목표는 "무엇을 어떤 순서로 읽고 어느 파일을 열면 되는가"에 답하는 것이다.

**목차.**

1. **이 저장소가 가르치는 것 한 쪽** — 프로젝트 목적(README) 요약과, 상용 품질을 학습에 요구하는 이유(예제 수준 서버로는 배울 수 없는 것: 실패·재시작 경계).
2. **읽는 순서 8단계** — 각 단계에 "먼저 읽을 문서 → 먼저 열 파일(경로:줄) → 확인할 테스트 → 직접 해 볼 것" 네 열 표.
   1. 서버 권위와 게임 루프 — W13, `FieldServer/World/FieldWorld.cs`(Tick), `FieldRuntime.ExecuteAsync`, `FieldWorldTickTests`, 해 볼 것: `TickPeriod` 를 100ms 로 바꾸고 RTT 를 재 본다.
   2. 프로토콜과 프레이밍 — network-protocol, `SharedProtocol/PacketHeader.cs`·`Messages.cs`, `PacketHeaderTests`·`ProtocolCompatibilityTests`, 해 볼 것: DTO 에 필드를 순서 없이 추가해 무엇이 깨지는지 본다.
   3. 세션 수명 — W14, `LoginServer/.../RedisStore.cs`·`GatewayServer/Redis/RedisTokenStore.cs`·`FieldAdmissionProcessor.cs`, `ClientAccessTests`, 해 볼 것: 같은 계정으로 두 번 로그인.
   4. 단일 writer 와 멱등 — W15, `DBWorkerServer/CharacterRepository.cs:137-205`(entry/acquire/save/release), `DatabaseContractVerification`(R01~R12), 해 볼 것: 두 Field 가 같은 캐릭터를 잡게 해 본다.
   5. 시야와 동기화 — aoi-implementation, `SpatialGrid.cs`·`AoiPublisher.cs`·`SessionVision.cs`, `AoiTests`, 해 볼 것: `SectorSize` 를 바꿔 대역폭을 잰다.
   6. 클라이언트 예측 — W16, `TestClient/Scenes/FieldScene.cs:495-545`, 해 볼 것: 보정 허용치를 0 으로 두고 떨림을 본다.
   7. 운영 — observability·operations-runbook, `SharedObservability/ServiceDrain.cs`, 해 볼 것: 부하 중 Field 하나를 drain 한다.
   8. 확장 — scale-out·character-sharding-scope, `SharedDiscovery/`, 해 볼 것: 채널을 하나 더 띄운다.
3. **개념 의존 그래프**(mermaid) — 어떤 개념이 어떤 개념을 전제하는지. 예: 재개(N05)는 세션 수명 + 시야 재전송을 전제한다.
4. **큰 파일을 읽는 법** — `FieldRuntime.cs` 의 절 지도(입장 79 / 입력 116 / 클라이언트 패킷 128 / 전투 247 / 콘텐츠 456~789 / 스킬 830 / 전이 1029 / 재개·인계 1090 / 퇴장·저장 1193~1309 / 시야 1327).
   `FieldAdmissionProcessor.cs` 도 같은 형식.
5. **문서 지도** — 현행 문서 / 역사 기록(H05) 구분표.
6. **여기서 배울 수 없는 것** — production-gap 5절 링크.

**완료 기준.** 표의 모든 경로·줄 번호가 실제 파일과 맞는다(V06 이 링크를, 사람이 줄 번호를 확인). README 문서 절의 첫 항목이 이 문서다(H06).

### 3.2 W12 — `docs/glossary.md` 용어집

**형식.** 표 하나. `용어 | 한 줄 정의 | 이 저장소의 상징(코드 이름) | 처음 설명하는 문서`.

**반드시 들어갈 항목.** admission(입장, `AdmissionId`), account lease(계정 임대, `online-account:{id}`), writer lease(`CharacterRuntime.OwnerId/LeaseExpiresAtUnixMs`), owner epoch(`OwnerEpoch`),
StateVersion(낙관적 version), SnapshotVersion(시야 delta 판단용 — StateVersion 과 다르다), route epoch, drain·readiness·liveness, 영수증(`OperationReceipt`)·멱등 키, 사가·2PC,
AOI·섹터·시야(vision)·enter/delta/leave, 재개(resume)·인계(handover), 채널·인스턴스·자리(slot), 스프레드(부하 시험의 `--spread`), 고수위/저수위(scaling), 확장/축소 마이그레이션, 레인(R02).

**완료 기준.** 각 항목의 코드 상징이 `grep` 으로 실제 존재한다. W11 이 첫 등장마다 이 문서를 링크한다.

### 3.3 W13 — `docs/game-loop.md` 고정 틱 게임 루프

**목차.**

1. **왜 서버가 시간을 소유하는가** — 클라이언트 시간을 믿으면 생기는 일(속도 핵·되감기). security 7.2 링크.
2. **고정 틱 vs 가변 틱** — 결정성(같은 입력 → 같은 결과), 예측(W16)이 서버와 같은 식을 써야 하는 이유(`FieldScene.ApplyInput` 이 `FieldWorld.Tick` 과 같은 계산).
3. **왜 50ms 인가** — 다른 주기들과의 관계표: 입력 상한 초당 30(`PlayerState.InputWindow`), 시야 100ms(`AoiIntervalTicks = 2`), 먼 엔티티 500ms(`FarUpdateIntervalCycles = 5`), 저장 5s, lease 20s.
   "20Hz 가 MMO 의 관례인 이유(입력 빈도·대역폭·서버 CPU 의 균형)"와 "액션 게임이 60Hz 를 쓰는 이유"를 나란히.
4. **단일 스레드 + 커맨드 큐 = 액터** — `FieldRuntime._commands`(`ConcurrentQueue<Action>`), `OnLoopAsync`(1311-1325), `QueueMove`(116-126) 의 세 가지 마샬링 형태(응답 없는 입력 / 응답 있는 질의 / 완료 콜백).
   왜 잠금이 없는가, 왜 월드 상태를 다른 스레드가 읽지 않는가(`FieldMetrics.RecordWorldState` 주석). 대안 비교표: 잠금 기반·ECS·잡 시스템·맵당 스레드 — 각각 무엇을 얻고 잃는가.
   `GatewayServer/ARCHITECTURE.md` 3절의 "세션 해시 샤딩 vs 공유 큐"는 **여기로 옮기지 않고 링크한다**(H04 에서 그 문서를 살린다).
5. **틱 안에서 하는 일의 순서와 예산** — `ExecuteAsync`(1240-1285) 순서: 커맨드 → 월드 갱신 → 포털 → 시야(2틱마다) → 이상 관찰 → 저장 차례(R01). 실측 틱 시간(performance-baseline: 200명 393µs)과 예산 50ms 의 비.
   예산을 넘기면 무엇이 깨지는가: 지연 누적 → 입력 빈도 판정 오류 → `PeriodicTimer` 가 놓친 틱을 쌓지 않는 이유(observability 4절의 드리프트 절을 **여기로 흡수**하고 그쪽은 링크로 바꾼다).
6. **루프 밖으로 나가는 것들** — DB(`DbOperationProcessor` 레인, W18 링크), 게임 로그, 이상 보고. "루프에서 `await` 하지 않는다"의 규칙과 예외.
7. **상용에서는** — 맵당 프로세스 vs 프로세스당 여러 맵, 틱 예산 초과 시 부분 갱신(시야 먼저 줄임), 결정론적 리플레이.

**먼저 열 파일.** `FieldWorld.cs:9`(TickPeriod), `FieldRuntime.cs:1240-1285`, `FieldMetrics.cs`(duration/delay 를 나눈 이유), `FieldWorldTickTests.cs`.

### 3.4 W14 — `docs/session-lifecycle.md` 세션 수명

**목차.**

1. **상태 기계 그림**(mermaid stateDiagram) — 로그인(계정 임대 획득) → 티켓 발급(일회용, Lua) → Gateway 인증(티켓 소비, 계정 임대 갱신) → Field 입장(writer lease) → 주기 갱신(renew 5s / lease 20s) → 끊김 → 재개(60s 유예, 재개 토큰 1회) / 인계(Gateway drain, 12s 기록, GETDEL) / 퇴장(R03) / 만료 정리 / drain.
2. **각 전이에서 누가 무엇을 쥐는가** — 표: 단계 × {계정 임대(Redis) / 입장(Field 등록소) / writer lease(DB) / 인스턴스 자리(Redis)} 의 주인.
3. **실패 시 상태** — 단계마다 "여기서 프로세스가 죽으면": 남는 것과 그것을 치우는 장치(TTL·lease 만료·`AdmissionCleanupService`). "정상 경로가 반납하고 TTL 이 그 실패를 받는다"(P13) 원칙.
4. **중복 로그인** — 계정 임대의 규칙과 대안(후접속 우선 강제 퇴장 vs 선접속 보호), 이 저장소의 선택과 이유.
5. **재개(N05)** — 재개 토큰이 왜 로그인 토큰과 다른가, 60초의 근거, 시야 재전송(`VisionReset`)이 왜 필요한가(aoi-implementation 4.2 링크).
6. **인계(P03)** — lease 주인이 입장이지 Gateway 가 아닌 이유(production-gap 1.3 링크), TCP 연결은 옮기지 않는다는 경계.
7. **먼저 열 파일** — `RedisStore.cs`(로그인·티켓 Lua), `RedisTokenStore.cs`(소비·갱신·반납 Lua), `FieldAdmissionProcessor.cs`(`Begin`·`TryBeginResume`·`TryBeginHandover`·`BeginLeave`·`DrainAsync`), `HandoverStore.cs`, `AdmissionRegistry.cs`, `CharacterRepository.cs:137-205`.

### 3.5 W15 — `docs/single-writer-and-consistency.md` 단일 writer 와 일관성

**목차.**

1. **문제** — 같은 캐릭터를 두 프로세스가 쓰면 생기는 일(마지막 쓰기 승리 → 복제 아이템). 왜 "한 시점에 writer 하나"가 게임 서버의 첫 규칙인가.
2. **분산 락이 아니라 lease + epoch 인 이유** — Redlock 류의 문제(락을 쥔 프로세스가 멈췄다 깨어나면 락이 없는데 쓴다). 그래서 **DB 자신이 검사하는 펜싱 토큰**(`OwnerEpoch`)이 필요하다:
   `CharacterRepository.cs:163`(획득 시 `OwnerEpoch+1`), `:189`(저장 시 `OwnerEpoch=@epoch AND LeaseExpiresAtUnixMs>=@now`). 시계 가정: DB 의 시계 하나만 믿는다(`GetDatabaseUnixMillisecondsAsync`).
   타임라인 그림(mermaid sequence): Field A lease → A 멈춤 → lease 만료 → B 획득(epoch+1) → A 깨어나 저장 → 거절.
3. **낙관적 version** — `StateVersion` 이 왜 epoch 와 별개인가(같은 writer 안의 겹침, R03 의 사례를 **교재로** 쓴다). `VersionConflict` 를 받은 쪽이 해야 할 일.
4. **멱등 영수증** — at-least-once 전달(재시도) 위에 exactly-once **효과**를 얹는 것. `OperationReceipt` 의 세 상태(없음/예약/완료), 같은 키 다른 내용의 거절, 보관 14일의 정책(production-gap 3.2 링크), combat-system 6절의 처치 키 링크.
   재시도 정책(`RetryDatabaseFailureAsync`)과 "재시도가 안전한 조건".
5. **트랜잭션과 격리 수준** — 왜 `IsolationLevel.Serializable`(`DatabaseDialect.cs:25`)인가: 골드 차감·아이템 이동이 읽고-쓰는 패턴이라 낮은 격리에서 lost update 가 난다. 비용(직렬화 실패 재시도, SQLite 는 어차피 writer 하나).
   **이 기본값은 runtime 저장만이 아니라 모든 쓰기 트랜잭션에 적용된다**(Economy·Combat·Quest·Social·Gm·Anomaly 전부 `BeginWriteTransactionAsync` 를 지난다) — 그래서 재시도 래퍼가 빠진 곳(R08-2)이 곧 결함이 된다는 연결을 적는다.
   잠금 순서 규칙(거래의 두 캐릭터를 번호 순으로 — R08-1 의 사례), 데드락 분류와 재시도(F03).
6. **저장 주기와 유실** — write-through(즉시) / write-behind(주기) / 이벤트 소싱 비교. 이 저장소의 선택: HP·사망은 즉시, 위치는 주기(R01 로 흩음), 버프·쿨다운·활성 NPC 는 저장 안 함.
   **"프로세스가 죽으면 잃는 것" 통합 표**(combat-system 5·aoi-implementation 5·performance-baseline 9.3 에 흩어진 것을 한 표로; 원본은 링크).
7. **먼저 열 파일·테스트** — `CharacterRepository.cs:137-205`, `EconomyRepository.cs`(거래 정산), `DatabaseContractVerification.cs` R01~R12, `FieldRuntimeLeaveTests`(V01).

### 3.6 W16 — `docs/client-prediction.md` 클라이언트 예측·보정·보간

**목차.**

1. 왜 필요한가 — 왕복 110ms 를 조작감에서 숨기는 것. 서버 권위는 그대로.
2. 세 기법 — 예측(`SendAndPredictMove`), 보정(`Reconcile`, `LastProcessedInputSequence` 가 매 주기 오는 이유 → aoi-implementation 1.3), 보간(`OnlineVision.Interpolate`). `FieldScene.cs:495-545` 를 그대로 인용.
3. 예측 계산이 서버와 같아야 하는 이유(같은 식, 같은 축 분리 판정, 같은 틱 거리) — 다르면 매 보정마다 떨린다. 2픽셀 허용치의 근거(`ReconcileToleranceSquared`).
4. 지연 보상(되감기)을 넣지 않은 이유 — PvE 만 있고 사거리 판정이 서버 위치 기준이라 필요 없다. PvP 가 생기면 무엇이 필요한가(서버가 과거 위치를 N 틱 보관).
5. 상용에서는 — 스냅샷 보간 지연(100ms 뒤를 그린다), 예측 실패 시 부드럽게 끌어당기기(smoothing), 애니메이션 동기화.
6. 먼저 열 파일 — `FieldScene.cs`, `TestClient/Networking/OnlineVision.cs`, 서버 쪽 `FieldWorld.Tick`·`PlayerState.ApplyMove`.

### 3.7 W17 — `docs/redis-patterns.md` Redis 를 쓰는 방식

**목차.**

1. **Redis 가 맡은 것과 맡지 않은 것** — 인증 토큰·계정 임대·파티·랭킹·대기열·인스턴스 자리·등록소·메시지 버스 / 캐릭터 상태(DB)·거래 세션(Field 메모리). lessons-learned 3절의 "주인" 표 링크.
2. **Lua 로 원자화한 네 곳** — 표: 파일 | 스크립트 | 무엇을 한 번에 검사하고 바꾸는가 | MULTI/WATCH 로 하면 왜 안 되는가.
   `LoginServer/Infrastructure/Redis/RedisStore.cs`(`SetLoginScript:36`, `IssueTicketScript:56`, `ReleaseIfOwnerScript:72`, `AdmitScript:165`),
   `GatewayServer/Redis/RedisTokenStore.cs`(`ConsumeScript:39`, `RenewScript:51`, `ReleaseScript:102`), `PartyStore.cs`(`JoinScript`, `LeaveScript`), `InstanceStore.cs`(`ReleaseScript:115`).
   원칙: "검사와 변경 사이에 다른 명령이 끼면 안 되는 것"만 Lua 로 간다.
3. **Pub/Sub 과 Streams** — Pub/Sub 은 at-most-once(구독자가 없으면 사라진다). 채팅·운영 명령 방송에 충분한 이유와, 우편처럼 "반드시 도착"이 필요한 것은 DB 를 지나는 이유. Streams 를 쓰면 무엇이 달라지는가(소비자 그룹·재전달)와 쓰지 않은 이유.
4. **TTL 은 안전망이다** — 정상 경로가 반납하고 TTL 이 실패를 받는다(P13, scale-out 1.3·2.2 링크). TTL 로 정상 반납을 대신하면 생기는 일(60초 동안 자리가 잠긴다).
5. **Sorted Set** — 랭킹(C06)과 대기열(X05)에서 "정렬이 곧 자료 구조"인 이유, `ZCARD` 로 세는 이유(scale-out 5.1 링크).
   **랭킹은 DB 에 원본이 없는 유일한 자료다** — `RankingService.Record` 가 `FireAndForget` 이라 Redis 쓰기 한 번의 실패는 영구 손실이고 스냅샷은 살아 있는 보드를 복사할 뿐 재계산하지 않는다.
   그것이 허용되는 이유(순위는 통계이지 소유물이 아니다)와 허용되지 않게 되는 조건(순위에 보상이 걸리는 순간)을 적는다.
6. **단일 장애점** — 게임 Redis 한 대(production-gap 1.4), 등록소 이중화(P04)가 가능한 조건(작고 멱등한 자료)과 게임 자료가 안 되는 이유, Sentinel 이 답인 이유. runbook 9.3 링크.
7. **키 목록과 TTL** — 표: 키 패턴 | 주인 | TTL | 없으면 무엇이 새는가.

### 3.8 W18 — `docs/backpressure.md` 배압과 상한 큐의 지도

**목차.**

1. **원칙** — 무제한 큐는 메모리로 실패를 미루는 것이다. 상한을 두면 "넘쳤을 때 무엇을 할 것인가"를 정해야 하고 그 선택지가 셋이다: 거절(호출자에게 알림) / 폐기(오래된 것 또는 새 것) / 차단(생산자를 기다리게). 각각 언제 옳은가.
2. **큐 지도** — 표 한 장. 위치 | 크기 | 넘치면 | 지표 | 왜 그 정책인가.

   | 위치 | 크기 | 넘치면 | 지표 |
   | --- | --- | --- | --- |
   | Gateway `PacketDispatcher` 샤드 큐 | 무제한 컬렉션 + `PacketQueueSoftLimit`(기본 10,000) 소프트 상한 | 외부 패킷 폐기(`:91`) | 샤드 깊이 게이지 |
   | Gateway `SessionRateLimiter` | 세션별 토큰 버킷 | 조용히 버림 + 계수 | `ForwardDropped` 류 |
   | Gateway `FieldAdmissionProcessor._commands` | `FieldAdmissionQueueCapacity` | `TryAdd` 실패 → 입장 거절 | — |
   | Gateway `RedisProcessor` | 무제한 | (확인해 적는다) | — |
   | Field `_commands` | 8,192 | 거절 + `field.queue.rejected` | 깊이 게이지 |
   | Field `_publicPackets` | 16,384 (+세션당 24) | 시야 주기 건너뜀 / 거절 | `field.aoi.cycle.skipped` |
   | Field `_transferRequests` | 256 | 전이 시작 안 함 | — |
   | Field `DbOperationProcessor` | 64 → R02: 64/256/128 | `Overloaded` 즉시 반환 | `field.db.queue.rejected{lane}` |
   | Field·Gateway `GameLogClient` | 4,096, `DropWrite` | 새 로그 버림 + 계수 | `Dropped` |
   | DBWorker `GameLogWriter` | 8,192, `DropWrite` | 새 로그 버림 | `dropped` |
   | DBWorker `DbRequestLimiter` | 8(SQLite) / 64 | 503 `Overloaded` | `limiter.rejected` |
   | DBWorker `RankingService` | 상위 1,000 | 잘림 | — |

   (표의 값은 기준 커밋 시점이다. 작성 시 코드에서 다시 읽어 채운다.)
3. **우선순위** — "급한 것과 급하지 않은 것이 한 줄에 서 있으면"(P09)을 이론으로: 헤드오브라인 블로킹, 레인 분리(R02), 우선순위 큐의 굶주림 문제.
4. **버려도 세어라** — lessons-learned 1절 링크. 지표가 0 이 아닌 큐가 곧 조사 대상이라는 운영 규칙.
5. **상용에서는** — 클라이언트로 되돌리는 배압(송신 버퍼 상한 → 연결 종료), 회로 차단기, 적응형 저장 주기.

### 3.9 W19 — 기존 문서에 더하는 이론 절

- `network-protocol.md` 앞에 **"0. 전송 선택"** — TCP 를 고른 이유(신뢰·순서가 필요한 상태 동기화, MMO 에서 TCP 가 통하는 이유와 HOL 블로킹의 대가), UDP 위의 신뢰 계층을 쓰는 게임이 무엇을 얻는가,
  MemoryPack 을 protobuf·MessagePack 대신 고른 이유(무할당 직렬화·C# 전용이라는 대가), SuperSocketLite 선택과 TLS 부재가 낳은 P01 의 설계(security 3.3 링크).
- `aoi-implementation.md` 1.6 옆에 **"그리드 대신 쿼드트리를 안 쓴 이유"** — 밀도가 고르고 엔티티 수가 수백인 맵에서 격자의 O(1) 갱신이 트리의 재균형보다 싸다, 섹터 512px(타일 8칸)·`NearRadius` 640px 의 근거(이동 속도 240px/s × 시야 주기, 화면 크기 1600×900).
- `observability.md` 7절 앞에 **"SLO 와 경보"** — 틱 지연 p99 < 10ms, `field.db.queue.rejected` = 0, `field.save.failed` = 0, `field.leave.save_failed` = 0, `gateway.forward.dropped` 노는 동안 0, readiness 실패 = 즉시.
  각 항목에 "넘으면 먼저 볼 것"(7절의 순서로 링크). Prometheus 경보 규칙 파일은 만들지 않는다(관측 스택 미실행 — production-gap 1.5).

---

## 4. 문서 정합성 상세 (H)

전부 조사에서 `grep` 으로 확인한 줄이다. 고칠 때 "그때 이랬고 지금은 이렇다"로 바꾸되, 역사 설명이 이미 다른 절에 있으면 그쪽 링크로 대신한다.

### 4.1 H01 — 보안·아키텍처·로드맵의 P01·P02 이전 서술

- `docs/security.md:101-102` 3.1 표 — "클라이언트 ↔ Gateway (TCP) | 평문 | **여전히 평문**", "Login (HTTP) | 평문 | 여전히 평문". Gateway 행은 "ECDHE + AES-GCM (P01, 3.3절)"로, Login 행은 R04 뒤에 "HTTPS 지문 고정 (R04)"로.
- `docs/security.md:275` 4.6 절 — "**여전히 안 한 것**: 쌍별 분리, 회전 절차… 위 4.5의 위험은 그대로다" ↔ 4.5 가 P02 완료를 설명한다. 문장을 "Vault·KMS 연동만 남았다"로.
- `docs/architecture.md:46-47` 전체 구성도 `NPC -->|snapshot| Field1/2` — G05 에서 제거된 경로. NPC → DBWorker 만 남긴다.
- `docs/architecture.md:61` Gateway 행 "Token Redis만 직접 사용" — 지금은 Party·Instance·Handover·Pub/Sub 도 쓴다.
- `docs/architecture.md:63` NPCServer 행 "월드 NPC owner 획득" — X02 이후 맵 단위 lease.
- `docs/architecture.md:281` "클라이언트 구간 TLS는 아직 없다" — P01 로 닫힘.
- `docs/production-roadmap.md:65-66` S02 "(클라이언트 구간은 미적용)", S03 "(시크릿 분리·회전은 O 단계로)" — "→ P01 로 닫힘", "→ P02 로 닫힘" 을 덧붙인다(완료 줄은 지우지 않는다).
- `docs/production-roadmap.md` 1.3 판정표 — 전부 X 인 표 위에 "이 표는 로드맵 시작 시점(2026-09-09)의 스냅샷이다"를 적는다.

### 4.2 H02 — 스킬·전투 문서의 사라진 참조

- `docs/skill-system.md:17` `database/schema/sqlite/master.sql:61-75` — 디렉터리가 삭제됨(data-pipeline 1절). 마이그레이션 `database/migrations/*/master/0003_skill.sql` 로.
- `docs/skill-system.md:37` `005-skill.sql`, `database/fixtures/skills.json` — 실제 경로는 `master/0003_skill.sql`, 자료 원본은 `data/master/skill.csv`.
- `docs/skill-system.md:263-288, 305` 시퀀스·클래스 다이어그램·프로젝트 구조의 `NpcClient`·`NPCServer DamageAsync` — `FieldServer/Infrastructure/NpcClient.cs` 는 없다(G05). `FieldNpc` 직접 타격으로 바꾼다.
- `docs/skill-system.md:315` "이미 있는 `SkillId`는 재시딩으로 덮어써지지 않는다" — 정책이 반대다(data-pipeline 4.1 "덮어쓴다").
- `docs/combat-system.md:92` `008-combat-game.sql` → `game/0004_combat_game.sql`.
- `docs/combat-system.md:460` "파티는 6단계 C02다"와 13절의 "데이터 검증은 C07에서" — 완료됐다. 현재형으로.

### 4.3 H03 — 사용 안내와 API 표

- `docs/usage.md:59, 144` "13개 프로세스" → 15개(scale-out 1.4). `Start-Servers.ps1` 의 `-Map1Channels` 옵션도 적는다.
- `docs/usage.md` 배포 절의 환경변수 4개 → runbook 2.2 로 링크하고 목록은 한 곳(런북)에만 둔다.
- `docs/usage.md` Login API 표와 `LoginServer/docs/http-api.md` — `EnterFieldQueue`(P16, SSE), `ClientVersion` 필드(X05), `/ops/*`(O05·P10~P12) 없음. 추가한다.

### 4.4 H04 — 서버별 README 와 Gateway ARCHITECTURE

- `GatewayServer/README.md` — "Field route 목록을 설정"(X02 가 `FieldRoutes` 제거), 암호화(P01)·유입 제한(S03)·재개(N05)·인계(P03) 없음.
- `NPCServer/README.md` — "월드 owner 임대를 하나만" → 맵 단위(X02). `DBWorkerServer/README.md` — `DBWorker:InternalKey` → `InternalKeys:{역할}`(P02), 전투·소셜·우편·퀘스트·게임로그·GM API 없음.
- `CharacterInfoServer/README.md` — `LoginInternalKey` → `InternalKeys:login`. `FieldServer/README.md` — `Field:InternalKey` → `InternalKeys:*`, AOI·채널·`SaveWorkers`(R02) 없음.
- `TestClient/README.md` — "server tick snapshot 보간"(WorldSnapshot 폐기됨), 예측·재개·지문(`MMORPG_GATEWAY_THUMBPRINT`, R04 의 `MMORPG_LOGIN_THUMBPRINT`) 없음. `LoginServer/README.md` — ops·대기열·디스커버리 없음.
- `GatewayServer/ARCHITECTURE.md:5, 321, 332` `task.md` 링크 3곳 — 파일이 없다. 링크를 지우고 근거는 문장으로 남긴다. `:13` "필드 라우팅은 아직 미구현", 9절 후속 과제, 10절 "미검증" — 갱신.
  **3절(세션 해시 샤딩 vs 공유 큐)은 이 저장소에서 스레딩 대안을 비교한 유일한 절이다. 살린다.** W13 이 링크한다.

### 4.5 H05 — 과거 문서의 격리

- `docs/final-verification-status.md`, `docs/implementation-verification.md`, `docs/implementation-plan.md`(191KB, 머리말 "모두 미완료"인데 전부 `[x]`, `WorldSnapshot`·NPC snapshot 서술) — 맨 위에
  `server-completion-review.md` 와 같은 "이 문서는 A단계까지의 과거 기록이다. 현행 기준은 production-roadmap.md 다" 배너를 단다. 내용은 고치지 않는다(역사이므로).
- `docs/architecture.md` 머리말이 `implementation-plan.md`·`implementation-verification.md` 를 현행처럼 링크한다 — 링크를 "역사 기록" 절로 옮긴다.
- W11 의 문서 지도가 네 문서를 "역사" 로 분류한다.

### 4.6 H06 — README

- 문서 절 첫 항목에 W11(`learning-path.md`)을 두고 W12~W18 을 잇는다.
- "현재 범위의 경계" 문단의 "Login HTTP는 아직 평문"을 R04 완료 뒤 지운다. "컨테이너 실행은 검증하지 않았다"는 남긴다(결정이므로).
- 문서 절에 이 문서(`next-roadmap.md`)를 "다음 로드맵"으로 잇는다(이번 조사에서 함께 한다).

---

## 5. 검증 상세 (V)

### 5.1 V01 — `FieldRuntime` 을 단위 테스트에서 돌린다

**현재.** `FieldRuntime` 은 `BackgroundService` 이고 틱 루프가 `ExecuteAsync` 안에 있어(1240-1285) 테스트가 시간을 제어할 수 없다. DBWorker 는 `DbWorkerClient(HttpClient)` 로만 온다.
그래서 `FieldWorldTickTests` 는 `FieldWorld` 까지만 시험하고, 저장·퇴장·전이처럼 **루프와 DB 왕복이 엮이는 경로는 단위 테스트가 없다.** R03 의 결함이 여기서 새어 나갔다.

**방법.**

1. `ExecuteAsync` 의 본문을 `internal void RunTick(long tickStart)` 로 뽑고 `ExecuteAsync` 는 타이머와 `RunTick` 호출만 남긴다(`previousTickStart` 는 필드로).
   `FieldServer.csproj` 에 `<InternalsVisibleTo Include="UnitTests" />` — `DBWorkerServer.csproj:11` 이 `Benchmarks` 에 같은 방식을 쓴다.
2. `tests/UnitTests/FakeDbWorkerHandler.cs` — `HttpMessageHandler` 상속. 경로별 응답 함수 + 지연 + 요청 기록 + "다음 응답을 붙잡아 두는" 게이트(`TaskCompletionSource`). runtime 저장은 메모리의 `StateVersion`/`OwnerId` 로 실제 DBWorker 규칙(획득·저장·반납·충돌)을 흉내 낸다.
3. `tests/UnitTests/FieldRuntimeFixture.cs` — `FakeTimeProvider` + `FieldOptions`(R02 의 `SaveWorkers` 포함) + `FieldWorld`·`AoiPublisher`·카탈로그(`FieldFixtures` 재사용)·`DbOperationProcessor`(가짜 핸들러)·`FieldRuntime` 을 조립한다.
   `DbOperationProcessor.StartAsync` 로 소비자를 띄우고 `Dispose` 에서 내린다. `NullLogger` 를 쓴다.
4. 테스트는 시간을 `Advance` 하고 `RunTick` 을 부르며, 루프 밖 `await` 뒤에는 `RunTick` 을 한 번 더 돌려 완료 커맨드를 처리한다.

**완료 기준.** `FieldRuntimeSaveTests`(R01)·`FieldRuntimeLeaveTests`(R03)·`DbOperationProcessorTests`(R02)가 이 위에서 서버·Redis·DB 없이 돈다. `dotnet test` 시간이 지금(292ms)의 열 배를 넘지 않는다.

### 5.2 V02 — 종단 검사: 퇴장 직후 재입장과 겹친 퇴장

`tests/EndToEndChecks/Program.cs` 의 기존 퇴장 시나리오 끝에 두 단언을 더한다.

1. `LeaveFieldResponse.Result == None` 을 받은 직후(대기 없이) 같은 캐릭터로 `enterField` → Gateway 입장 성공. 실패하면 `Busy` 가 새어 나온 것이다.
2. 퇴장 직전에 4.9초쯤 이동을 계속해 주기 저장과 겹치게 한 뒤 퇴장 → `Result == None`(`FieldUnavailable` 이 아니다). 타이밍이 확률적이므로 5회 반복한다.

### 5.3 V03 — `ImplementationChecks` 의 큐 검사를 레인 단위로

`tests/ImplementationChecks/Program.cs:984-1000` 의 "Field DB queue overflow" — 64건 `AcquireAsync` 로 채우던 것을 (1) 입장 레인 64 를 채워 65번째 `Overloaded`, (2) 저장 레인을 256 으로 채운 채 `AcquireAsync` 가 첫 응답 전에 완료, (3) 콘텐츠 레인 128 도 같은 방식, 세 검사로 나눈다.
`DelayedHttpHandler` 는 그대로 쓴다.

### 5.4 V04 — Login HTTPS 종단

`tools/local/Invoke-ProductionGapChecks.ps1` 에 (1) `MMORPG_LOGIN_THUMBPRINT` 가 있는 상태로 전체 `EndToEndChecks` 통과, (2) `http://127.0.0.1:25211/health/ready` 요청이 실패(예외)함, (3) 지문을 일부러 틀리게 준 `LoadClient --bots 1` 이 로그인 단계에서 실패함 — 셋을 더한다.

### 5.5 V05 — 200명·3분 짧은 확인

```powershell
.\tools\local\Invoke-LoadTest.ps1 -Bots 200 -Channels 1 -RampSeconds 60 -DurationSeconds 180
```

측정이 아니라 **확인**이다. 끝난 뒤 (1) Field 로그의 `Player runtime save failed` 0건과 `/metrics` 의 `field_db_queue_rejected_total` 0, (2) 일제 퇴장에서 Gateway 로그 `Field leave was rejected` 0건과 `field_leave_save_failed_total` 0, (3) DBWorker `limiter rejected` 값(0 이 아니면 R02 의 `SaveWorkers` 산수를 다시 본다). 결과는 `performance-baseline.md` 9.3·9.4 끝에 "R01~R03 뒤" 로 남긴다. 1,000명 재측정은 하지 않는다.

### 5.6 V06 — 문서 링크 검사

`tools/local/Test-DocLinks.ps1`(신규) — `README.md`, `docs/**/*.md`, `*/README.md`, `GatewayServer/ARCHITECTURE.md` 의 상대 링크 `](path)` 와 `](path#anchor)` 를 뽑아 파일 존재를 확인하고, 없는 것을 줄 번호와 함께 출력한다. 외부 URL 은 건너뛴다.
`Run-Checks.ps1` 의 단위 테스트 다음에 넣는다. 첫 실행에서 `GatewayServer/ARCHITECTURE.md` 의 `task.md` 3곳이 잡혀야 한다(H04 전에 넣으면 실패가 검사의 증명이 된다).

### 5.7 V07 — DB 계약 검사를 여덟 리포지토리 전부로

**현재.** `tests/ImplementationChecks/DatabaseContractVerification.cs`(3-provider 로 도는 유일한 검사)의 호출 목록(330-333)은 `VerifyRollbackAndConstraintsAsync`·`VerifyWriterAndReplayAsync`(Account·Character)·`VerifyNpcContractAsync`·`VerifyDatabaseFailureClassificationAsync` 다.
Economy·Combat·Quest·Social·Gm·Anomaly 는 SQLite 전용 `ImplementationChecks/Program.cs` 에 일부만 있다(`VerifyDbWorkerReplayAndOwnershipAsync` 의 보상 재생). R08 의 결함은 전부 이 바깥에서 살았다.

**방법.** `DatabaseContractVerification` 에 `VerifyContentContractsAsync(options)` 를 더하고 `Invoke-DB03Checks.ps1` 이 세 provider 로 돌린다. 시나리오는 R08 의 항목과 짝이다.

| 검사 | 무엇을 보는가 | R08 |
| --- | --- | --- |
| 거래 양방향 동시 정산 | 같은 두 캐릭터의 정산을 `Left/Right` 를 바꿔 동시에 넣어 교착·`Unavailable` 없이 둘 중 하나만 성공(다른 하나는 아이템 소유권 불일치로 `NotFound`) | 1 |
| 우편 동시 수령 | 같은 우편을 두 연결이 동시에 → 한 번만 지급 | (정상 확인) |
| 상점 동시 구매 | 골드가 한 번만큼만 있는데 두 번 동시 구매 → 하나만 성공 | (정상 확인) |
| 친구 추가 원자성 | 두 번째 INSERT 를 실패시키고(중복 행 미리 삽입) 첫 번째가 남지 않음 | 3 |
| 만료 lease 의 GM 이관 | `LeaseExpiresAtUnixMs` 를 과거로 두고 이관 → 성공 | 4 |
| 이상 신고 동시 삽입 | 같은 (world, character, kind) 를 동시에 두 번 → 둘 다 true, `Occurrences = 2` | 5 |
| 손실 복구 재생 | 같은 이벤트 두 번 복구 → 두 번째는 영수증 재생, 지급 1회 | 6 |
| 우편 발송·퀘스트 수락 재시도 | 첫 시도에 일시 오류를 주입(`DelayedHttpHandler` 가 아니라 DB 쪽 — SQLite 는 `DatabaseWriteGate` 점유로 흉내) → 재시도로 성공 | 2 |

### 5.8 V08 — 종단 검사의 공백

`tests/EndToEndChecks/Program.cs` 에 더한다. 각 항목은 지금 **0건**이거나 거절 경로만 있다.

- `VerifyMailAsync` — 발송 → 오프라인 수신 → 접속 후 목록 → 수령 → 같은 우편 재수령 거절. 저장소 전체 `tests/` 에 `Mail` 이 한 번도 나오지 않는다.
- `VerifyOpsToolsAsync`(623) 확장 — 지금은 "근거 없는 복구 거절"·"접속 중 이관 거절"뿐이다. 성공 경로를 더한다: 게임 로그에 손실을 만들고(아이템 버리기) 복구 → 인벤토리에 돌아옴 → 같은 이벤트 재복구는 재생(R08-6); 퇴장한 캐릭터의 이관 성공 → 새 계정 목록에 보임.
  점검 켜기 → 일반 계정 로그인 거절 → 끄기, 공지 수신, 계정 정지 → 접속 중이면 끊김. `/ops/scaling`·`/ops/anomaly` 는 키 존재만 보는데(623-635) 채널 하나를 정원 근처까지 채워 판단이 실제로 나오는지, 속도 위반 봇으로 이상 신고가 실제로 쌓이는지까지 본다.
- 퀘스트 — 수락 뒤 처치로 진행도 갱신 → 완료 → 보상(골드·경험치) 확인. 지금은 목록 → 수락까지다.
- 거래 확정 중 끊김 — 한쪽이 확정 직후 연결을 끊는다 → 아이템이 두 곳에 있지 않고 남은 쪽은 `TradeCancelled` 를 받는다.
- 계정 경계(R05) — 두 계정을 만들고 중복 키 본문으로 목록·삭제·입장을 교차 시도 → 전부 거절.
- 운영 키가 없을 때 상점·거래·운영 검사를 조용히 건너뛰는 것(571)을 없앤다 — 키가 없으면 **실패**로 끝내고, 일부러 건너뛰려면 `--skip-ops` 를 준다. 조용한 건너뜀은 [겪은 실패](lessons-learned.md) 1절의 무늬다.

### 5.9 V09 — drain 실패를 검사 안에서는 실패로

`tools/local/Stop-Servers.ps1:36-60` 과 `tools/deploy/Stop-Deployment.ps1:38-61` 은 종료 요청 실패와 시한 초과를 `Write-Warning` 으로만 남기고 `Stop-Process` 로 넘어간다. 운영에서는 맞는 선택이다(내려가는 것이 목적). 그러나 검사 스크립트가 같은 함수를 쓰면 drain 회귀가 초록불로 지나간다.
`-StrictDrain` 스위치를 두고 `Invoke-EndToEndChecks.ps1`·`Invoke-ProductionGapChecks.ps1`·`Invoke-T25Checks.ps1`·`Invoke-T26Checks.ps1` 이 켠다. 켜져 있으면 요청 실패·시한 초과가 `throw` 다. R09 뒤에는 8프로세스 전부가 이 검사를 지난다.

### 5.10 V10 — 단위 테스트 공백

| 파일(신규) | 무엇을 | 왜 지금 없나 |
| --- | --- | --- |
| `FieldAdmissionTests.cs` | `AdmissionRegistry.Join` 의 정원 초과 `Full`, 중복 `AdmissionId` 의 `SameRequest` 판정, `TakeExpired` 뒤 같은 계정 재입장 | 다른 테스트의 헬퍼로만 지나간다 |
| `LoginLockoutTests.cs` | 5분 창 10회 실패 → 잠금, 잠금 중엔 PBKDF2 를 돌리지 않음, 해제 시각 경계(`LoginService.cs:43-53`) | `IRedisStore` 가짜가 없어서 |
| `PartyRewardTests.cs`(V01 위) | `ExpShareTargets`·`ApplyPartyRewards` — 같은 맵·1200px 안 멤버만, 오프라인 멤버 제외, 분배 합이 원본을 넘지 않음 | `FieldRuntime` 을 만들 수 없어서 |
| `ForwardAllowlistTests.cs` | `FieldGameConnectionManager.ForwardableToClient` 가 `PacketId` 의 Field→클라이언트 대역을 전부 담는다 | [패킷 규약](network-protocol.md) 8절이 "없다"고 인정한 검사 |
| `CheckAuthenticatedUserTests.cs` | R05 | — |

---

## 6. 권장 진행 순서

```
0) R05  계정 경계 ★               ─  두 파일, 한 시간. 다른 무엇보다 먼저. 단위 테스트(V10 의 한 줄)까지 같이.

1) V01  FieldRuntime 테스트 발판  ─┐  R01·R03·R06·R07 의 테스트가 전부 여기 얹힌다.
2) R01  저장 흩기                 ─┤
3) R03  퇴장 경로                 ─┤  같은 파일(FieldRuntime.Persistence.cs)의 같은 경로. 연달아.
4) R07  즉시 저장 보류            ─┤  R03 이 만든 완료 커맨드에 한 줄 얹는다.
5) R02  DB 큐 레인                ─┤
6) R06  예외 격리                 ─┤  루프의 RunCommand 는 여기서. 나머지 서버의 콜백·배경 루프도 같은 규칙으로.
7) V03, V02, V05                  ─┘  레인 검사 → 종단 → 200명 확인. 여기까지가 한 묶음이고 performance-baseline 9절이 닫힌다.

8) R04  Login HTTPS               ─┐
9) V04                            ─┘  security.md 의 마지막 "남은 것" 이 닫힌다.

10) R09 종료 경로 → V09           ─┐
11) R10 SSE 상한, R11 입력 규칙   ─┤  서버별 작은 결함. 각각 반나절.
12) R08 DBWorker 묶음 → V07       ─┘  V07 을 먼저 써서 실패시키고 R08 로 통과시키면 검사가 곧 증명이다.
13) V08, V10                      ─   종단·단위 공백.

14) H01~H05, V06                  ─  낡은 서술을 먼저 고쳐야 W 문서가 낡은 문서를 링크하지 않는다.
15) W12 용어집 → W13 게임 루프 → W15 단일 writer → W14 세션 수명 → W18 배압 → W17 Redis → W16 예측 → W19 절 추가
16) W11 학습 경로 → H06 README    ─  나머지가 다 있어야 경로를 그릴 수 있다. 마지막.
```

**분기점의 의미.** 0) 이 끝나면 "남의 계정에 손댈 수 있는 상태"가 끝난다. 7) 까지 끝나면 "측정이 찾은 결함을 모두 고친 상태"가 되고, 9) 까지 끝나면 "인터넷에 여는 것을 막는 코드상의 이유가 없는 상태"가 된다.
13) 까지가 "조용히 사라지는 실패가 없는 상태"다. 15)·16) 은 코드가 아니라 **학습 프로젝트로서의 완성**이다 — 이 문서의 목적에서는 앞의 것과 무게가 같다.

W 순서의 이유: W13(루프)·W15(단일 writer)가 다른 문서의 전제이고, W11(경로)은 나머지를 가리키는 문서라 마지막이다. R 을 먼저 하는 것도 같은 이유다 — W13·W15·W18 이 R05~R09 의 결함과 수정을 **교재로** 쓴다.

---

## 7. 다음 세션 시작점

`R05부터 시작` 으로 지시한다. 그 태스크의 상세는 2.5절이고, 이어서 5.1절(V01) → 2.1절(R01) → 2.3절(R03) → 2.7절(R07) → 2.2절(R02) → 2.6절(R06)이다.

작업 규칙은 그대로다 — 태스크를 완료하면 이 문서의 체크박스, `working_log.md`, 태스크가 가리키는 기존 문서를 같은 변경에서 갱신한다.
완료 시각은 시스템 명령으로 확인한 KST 를 쓴다. 빌드는 경고 0·오류 0, 단위 테스트는 전부 통과가 전제다.

이 문서가 전부 닫히면 남는 것은 [상용과의 차이](production-gap.md) 7절이 말한 대로 **코드가 아니라 인프라와 운영**(Sentinel·앞단 프록시·오케스트레이터·수일 단위 소크 테스트)과,
[캐릭터 단위 샤딩](character-sharding-scope.md)이라는 다음 규모의 벽이다.

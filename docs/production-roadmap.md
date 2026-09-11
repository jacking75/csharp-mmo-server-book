# 실전형 게임 서버 로드맵

이 프로젝트는 **학습용이지만 실제 서비스하는 게임 서버와 최대한 같은 구조**를 목표로 한다. 이 문서는 그 목표까지 남은 작업을 조사해 정리한 것이며, 다음 세션부터 이 문서를 기준으로 구현한다.

- 조사 기준 시각: 2026-09-09 10:21 KST
- 조사 기준 커밋: `defc09c` (feat: expand and decorate the field, add data-driven skills)
- 조사 범위: 서버 6종 전체 소스, 공유 라이브러리 3종, TestClient, tests/, tools/, database/, 설정 파일, 기존 문서 8종

---

## 태스크 목록과 완료 관리

전체 **61개 태스크**다. **체크박스는 이 목록에만 둔다.** 아래 상세 명세에는 체크박스를 두지 않으므로 진행 상태는 항상 여기 한 곳만 보면 된다.

완료 규칙은 기존 `docs/implementation-plan.md`의 규칙을 그대로 따른다.

- 코드·설정·문서 반영과 해당 검증이 **모두** 끝났을 때만 `[ ]`를 `[x]`로 바꾼다.
- 완료한 줄 끝에 `완료: 실제 KST 시각, 검증: 검증 위치`를 덧붙인다. 시각은 반드시 시스템 명령으로 확인한 값을 쓴다.
- 같은 변경에서 `working_log.md`와 관련 학습 문서(W)를 함께 갱신한다.
- 정상 경로뿐 아니라 실패·중복 요청·재시작 경계를 검증해야 완료로 본다.

### 0단계 — 잠복 결함 정리 (F)

- [x] **F01** — 월드 스냅샷의 맵 필터 누락을 고친다.  완료: 2026-09-09 11:15 KST, 검증: tests/ImplementationChecks `VerifyMapScopedSnapshot`
- [x] **F02** — NPCServer가 조용히 죽는 것을 고친다.  완료: 2026-09-09 11:47 KST, 검증: tools/local/Invoke-T26Checks.ps1 NPC 복구 시나리오 + DBWorker 단절 8초/30초 실측
- [x] **F03** — 예외를 삼키는 `catch { }`를 없앤다.  완료: 2026-09-09 11:22 KST, 검증: tests/ImplementationChecks `VerifyDatabaseFailureClassificationAsync`
- [x] **F04** — 설정 불일치와 죽은 설정을 정리한다.  완료: 2026-09-09 11:03 KST, 검증: migration 006 신규/기존 DB 양쪽 적용 + Map2 환경으로 FieldServer 실기동
- [x] **F05** — 비밀번호 해시의 인코딩 결함을 고친다. (S01과 함께 처리)  완료: 2026-09-09 11:03 KST, 검증: 비ASCII 가입 거절 + 동일 해시 충돌 재현
- [x] **F06** — 큐 누수와 무제한 큐를 막는다.  완료: 2026-09-09 11:15 KST, 검증: tests/ImplementationChecks `VerifyBoundedQueuesAndTransferCancellationAsync`
- [x] **F07** — 기존 태스크 문서의 번호 충돌과 상태 불일치를 정리한다.  완료: 2026-09-09 10:55 KST, 검증: server-completion-review.md 주석·이관표, README.md 범위 절 교정

### 1단계 — 측정 기반 (Q, M)

- [x] **Q01** — xUnit 기반 테스트 프로젝트를 도입한다.  완료: 2026-09-09 13:35 KST, 검증: tests/UnitTests 31개 통과, 커버리지 리포트 생성, 1개 실패 시 나머지 30개 결과 노출 확인
- [x] **Q02** — 시간을 주입 가능하게 만든다(결정론적 테스트의 전제).  완료: 2026-09-09 13:05 KST, 검증: tests/ImplementationChecks `VerifyInjectedClock`(FakeTimeProvider), 실시간 대기 2.2초 제거
- [x] **Q03** — 헤드리스 봇 부하 클라이언트를 만든다. ★  완료: 2026-09-09 12:50 KST, 검증: 32봇 실측 후 docs/performance-baseline.md(W01) 기록
- [x] **Q04** — 공통 빌드 설정을 만든다. **CI 파이프라인은 제외한다**(아래 방침 참고).  완료: 2026-09-09 16:20 KST, 검증: `dotnet build MMORPG.slnx` 15개 프로젝트 0경고/0오류, `dotnet test` 31개 통과
- [x] **M01** — 6개 서버의 로깅을 통일하고 요청 상관 ID를 넣는다.  완료: 2026-09-09 13:12 KST, 검증: 13프로세스 인스턴스별 로그 파일 분리, 3서버 상관 추적 25건
- [x] **M02** — 메트릭을 노출한다. ★  완료: 2026-09-09 14:05 KST, 검증: 13프로세스 /metrics 200, 32봇 부하 중 틱 지연 히스토그램 수집 (Grafana 표시는 Docker 부재로 미검증)
- [x] **M03** — liveness/readiness 헬스체크를 넣는다.  완료: 2026-09-09 15:44 KST, 검증: Field 단독 기동 시 live 200 / ready 503 실측, Start-Servers.ps1 폴링 추가
- [x] **M04** — 분산 추적을 넣는다.  완료: 2026-09-09 15:44 KST, 검증: traceparent가 Field→DB 큐를 건너 DBWorker 로그까지 같은 TraceId로 유지 (Jaeger 표시는 Docker 부재로 미검증)

### 2단계 — 전투와 성장 루프 (G)

- [x] **G01** — 전투 수치를 데이터로 옮긴다.  완료: 2026-09-09 19:39 KST, 검증: migration 007/008 기존 DB·신규 DB 양쪽 적용, DB 값만 바꿔 /internal/combat/catalog 응답이 바뀌는 것 실측, tests/UnitTests `CombatStatTests`
- [x] **G02** — 능력치 합산과 피해 공식을 서버에서 계산한다.  완료: 2026-09-09 19:39 KST, 검증: tests/UnitTests `CombatStatTests`(dirty 플래그 재계산·버프 순서·최소 1 피해), 실 DB 장비로 합산 대조
- [x] **G03** — HP·사망·부활을 서버 상태로 완성하고 영속화한다.  완료: 2026-09-09 19:39 KST, 검증: tests/UnitTests `PlayerDeathTests`, DBWorker 실 SQLite로 사망 저장 후 재획득 시 사망 유지 확인
- [x] **G04** — 경험치·레벨·골드를 구현한다.  완료: 2026-09-09 19:39 KST, 검증: 같은 처치 키로 두 번 요청해도 경험치·골드·아이템이 한 번만 반영, lease 없는 요청은 OwnershipMismatch, 레벨업 반복 처리 실측
- [x] **G05** — NPC 전투 권위를 정리하고 드롭·인벤토리를 구현한다.  완료: 2026-09-09 19:39 KST, 검증: Field가 NPC 배치 7마리를 소유해 기동(로그 실측), NPCServer는 활성 맵 제외로 NpcCount=0, 인벤토리 상한 도달 시 InventoryFull·드롭 폐기, 장착 아이템 버리기 거절, tests/UnitTests `FieldNpcTests`
- [x] **G06** — 캐릭터별 스킬 습득을 구현한다.  완료: 2026-09-09 19:39 KST, 검증: 캐릭터 생성 시 시작 스킬 5개 지급 실측, 레벨업 트랜잭션에서 신규 스킬 습득, tests/UnitTests `ProgressionTests`

### 3단계 — 동기화 확장 (N)

- [x] **N01** — spatial grid와 관심 영역(AOI)을 구현한다. ★  완료: 2026-09-09 22:21 KST, 검증: tests/UnitTests `AoiTests` + 32봇 흩어짐 실측(시야 안 캐릭터 31 → 7명)
- [x] **N02** — 전체 스냅샷을 enter/delta/leave로 바꾼다. ★  완료: 2026-09-09 22:21 KST, 검증: `AoiTests` Enter/Delta/Leave 순서·내용 + EndToEndChecks 다중 Gateway 시야
- [x] **N03** — 스냅샷 직렬화의 O(N²)를 없앤다. ★  완료: 2026-09-09 22:21 KST, 검증: docs/aoi-implementation.md 2.4(200명에서 할당률 2.35 MB/s, 틱 평균 393µs)
- [x] **N04** — 대역폭을 줄인다.  완료: 2026-09-09 22:21 KST, 검증: `ProtocolCompatibilityTests` delta 24바이트 상한 + 엔티티당 88 → 15바이트 실측
- [x] **N05** — 재접속(세션 재개)을 구현한다.  완료: 2026-09-09 22:21 KST, 검증: EndToEndChecks `VerifySessionResumeAsync`(연결 강제 절단 후 재개, 토큰 재사용 거절)
- [x] **N06** — 클라이언트 예측과 서버 보정을 구현한다.  완료: 2026-09-09 22:21 KST, 검증: TestClient FieldScene 예측·보정·보간 3종 + EntityDelta의 자기 위치/입력 번호
- [x] **N07** — 목표 동접을 정하고 부하 검사를 통과한다.  완료: 2026-09-09 22:21 KST, 검증: 200봇 무붕괴(p50 111ms), docs/aoi-implementation.md 3절

### 4단계 — 보안 (S)

- [x] **S01** — 비밀번호 해시를 전환한다(F05 포함).  완료: 2026-09-09 22:21 KST, 검증: tests/UnitTests `PasswordHashTests` + migration 009를 기존 DB에 적용해 점진 이전 동작 확인
- [x] **S02** — 전송 구간을 암호화한다. 당시 클라이언트 구간은 미적용이었고 P01에서 ECDHE + AES-GCM으로 닫았다. 완료: 2026-09-09 22:21 KST, 검증: `Field game link listening. Tls=True` 실기동 + `InternalSecurityTests`
- [x] **S03** — rate limit과 시크릿 관리를 적용한다. 당시 남긴 쌍별 분리·회전은 P02에서 닫았다. 완료: 2026-09-09 22:21 KST, 검증: Gateway 세션 버킷 + Login 유입 제한 실기동, Redis 기반 계정 잠금
- [x] **S04** — 프로토콜 버저닝과 패킷 무결성을 넣는다.  완료: 2026-09-09 22:21 KST, 검증: `ProtocolCompatibilityTests` + docs/network-protocol.md 할당표
- [x] **S05** — 치팅 탐지의 기초를 넣는다.  완료: 2026-09-09 22:21 KST, 검증: tests/UnitTests `AnomalyWatchTests`(매크로 판정/사람 판정/중복 억제)

### 5단계 — 운영 (O)

- [x] **O01** — graceful shutdown과 drain을 구현한다.  완료: 2026-09-10 01:35 KST, 검증: 부하 중 `/internal/shutdown` 실행 — `Field drained. Characters=8 Failed=0`, `Gateway drained. Sessions=6 Remaining=0`, Gateway 종료 4.9초
- [x] **O02** — 컨테이너화하고 배포 절차를 만든다. (Docker 산출물은 작성만, 실행 미검증 — 지시된 경계)  완료: 2026-09-10 01:35 KST, 검증: 비-Docker 경로 전 과정 실측(publish → Invoke-Migrations → Start-Deployment 7프로세스 ReadyUrl 200 → Stop-Deployment drain 종료), docs/operations-runbook.md 2절
- [x] **O03** — 마이그레이션을 도구화한다. (DbUp/FluentMigrator 대신 자체 러너 — 아래 상세의 판단 근거 참고)  완료: 2026-09-10 01:35 KST, 검증: SQLite·MySQL·PostgreSQL 3종에서 up → down → 재up 성공, 체크섬 불일치 차단 확인, tests/ImplementationChecks DB03
- [x] **O04** — 백업·복구 절차를 만든다.  완료: 2026-09-10 01:35 KST, 검증: Invoke-RecoveryDrill.ps1 실제 수행 — 백업 1.13초 / 손상 / 복구 0.16초 / 행 수 일치, docs/operations-runbook.md 4.4
- [x] **O05** — 라이브 운영 도구(GM·점검·공지·제재)를 만든다.  완료: 2026-09-10 01:35 KST, 검증: /ops/* 10종 실호출 + OpsAuditLog 15줄(성공·실패 모두), 아이템 지급 중복 요청 1회만 반영, 지급 직후 Refresh 로 재접속 없이 반영
- [x] **O06** — 게임 로그(BI) 파이프라인을 만든다.  완료: 2026-09-10 01:35 KST, 검증: Log DB에 GameEvent 517줄 7종 적재, dropped 0, docs/game-log.md 질의 예시

### 6단계 — MMO 콘텐츠 (C)

- [x] **C01** — 채팅을 구현한다. (서버 간 메시지 버스 도입)  완료: 2026-09-10 01:35 KST, 검증: tests/EndToEndChecks `VerifyContentFeaturesAsync` — 다른 Gateway 세션 간 전체·귓속말 전달, 금칙어 필터, 채팅 버킷 제한
- [x] **C02** — 파티를 구현한다.  완료: 2026-09-10 01:35 KST, 검증: EndToEndChecks 파티 초대·수락·상태 통지, 다른 Gateway 대상 초대(online-nick 색인), 같은 시야 파티원 경험치 분배
- [x] **C03** — 친구·길드를 구현한다.  완료: 2026-09-10 01:35 KST, 검증: EndToEndChecks 친구·길드 명령 + 재기동 뒤 목록 복원, 접속 여부 표시
- [x] **C04** — 상점·우편·거래를 구현한다.  완료: 2026-09-10 01:35 KST, 검증: EndToEndChecks 구매·판매·우편 수령·2단계 확인 거래, 같은 RequestId 재요청이 한 번만 반영
- [x] **C05** — 퀘스트를 구현한다.  완료: 2026-09-10 01:35 KST, 검증: EndToEndChecks 수락·처치 진행도·완료 보상, 진행도가 처치 보상 트랜잭션과 같은 트랜잭션에서 갱신됨
- [x] **C06** — 랭킹을 구현한다.  완료: 2026-09-10 01:35 KST, 검증: EndToEndChecks 레벨·처치 수 랭킹 조회와 내 순위, 스냅샷 갱신
- [x] **C07** — 기획 데이터 파이프라인을 만든다.  완료: 2026-09-10 01:52 KST, 검증: --validate 통과(아이템 31·NPC 3·스킬 10·퀘스트 3·배치 18) 후 SQLite·MySQL·PostgreSQL 3종 반영 성공(Master 110행 / World 9행 × 2), 손으로 고친 값이 재반영에서 덮어써지는 것 확인

### 7단계 — 심화 (X)

- [x] **X01** — 채널과 인스턴스 던전을 구현한다.  완료: 2026-09-10 12:09 KST, 검증: 15프로세스(맵 1·2에 각 2채널) 실기동 후 EndToEndChecks 채널 검사(1·2채널 각각 Gateway 입장·응답 채널 일치, 없는 채널 거절), 인스턴스 자리 배정 Redis 확인(`instance-slot:1:2:1`), 단위 5건
- [x] **X02** — 서비스 디스커버리와 동적 라우팅을 구현한다.  완료: 2026-09-10 12:09 KST, 검증: Gateway 재시작 없이 3채널 Field 기동·강제 종료 → 채널 목록 [1,2]→[1,2,3]→[1,2], readiness 200 유지. NPC 맵 단위 임대는 DB03 R06(같은 맵 경합 거절·다른 맵 동시 획득)
- [x] **X03** — DB를 확장한다(인덱스·N+1·읽기 복제·샤딩).  완료: 2026-09-10 12:09 KST, 검증: migration 0008·0009 3-provider up·down·재적용(DB03), 캐릭터 생성 SQL 문 약 65 → 11, 읽기 복제·풀 상한 단위 6건
- [x] **X04** — 할당 최적화와 프로파일링을 수행한다.  완료: 2026-09-10 12:09 KST, 검증: BenchmarkDotNet 실측 — 식별자 치환 103,883ns/275,328B → 76ns/24B, 링크 프레임 63.9ns/424B → 31.1ns/0B
- [x] **X05** — 접속 대기열과 클라이언트 강제 업데이트를 구현한다.  완료: 2026-09-10 12:09 KST, 검증: 정원 1에서 2계정(둘째 result=36 순번 1, 재요청에도 순번 유지, 앞사람 이탈 뒤 통과), 낮은 버전·버전 없음 모두 result=35와 업데이트 주소, 단위 6건

### 학습 문서 (W)

- [x] **W01** — `docs/performance-baseline.md` 부하 측정 기준선과 병목 분석  완료: 2026-09-09 12:50 KST, 검증: 32봇 실측치와 재현 명령 기록
- [x] **W02** — `docs/observability.md` 로그·메트릭·추적 규약  완료: 2026-09-09 16:05 KST, 검증: 계기 이름·엔드포인트를 코드와 대조
- [x] **W03** — `docs/combat-system.md` 전투·성장 데이터 모델  완료: 2026-09-09 19:39 KST, 검증: 표 정의·권위 경계·멱등 키·트레이드오프를 코드와 대조
- [x] **W04** — `docs/aoi-implementation.md` AOI 구현 결과와 개선폭  완료: 2026-09-09 22:21 KST, 검증: 기준선 수치와 나란히 비교, 재현 명령 기록
- [x] **W05** — `docs/network-protocol.md` 패킷 규약과 호환성 규칙  완료: 2026-09-09 22:21 KST, 검증: 할당표를 PacketId.cs와 대조
- [x] **W06** — `docs/security.md` 인증 흐름과 위협 모델  완료: 2026-09-09 22:21 KST, 검증: 남은 위험을 우선순위와 함께 명시
- [x] **W07** — `docs/operations-runbook.md` 배포·장애 대응·복구 절차  완료: 2026-09-10 02:02 KST, 검증: 실제 수행 기록(drain·마이그레이션·복구 훈련 소요 시간)과 미검증 항목(컨테이너)을 명시
- [x] **W08** — `docs/data-pipeline.md` 기획 데이터 반영 절차  완료: 2026-09-10 02:02 KST, 검증: CSV·맵 형식과 검증 규칙을 코드와 대조, 3-provider 반영 결과 기록
- [x] **W09** — `docs/lessons-learned.md` 겪은 실패와 원인  완료: 2026-09-10 12:09 KST, 검증: 10개 항목 각각 "무엇이 일어났나/왜/무엇을 바꿨나/다음에 알아채는 법", 사건마다 코드·문서 근거 표기
- [x] **W10** — `docs/production-gap.md` 상용 서버와 여전히 다른 점  완료: 2026-09-10 12:09 KST, 검증: 남은 위험 5건을 우선순위로, 의도적으로 뺀 것과 못 한 것을 구분해 기술

★ 표시는 이 로드맵 전체의 분기점이 되는 태스크다. 11절의 권장 진행 순서를 참고한다.

---

## 0. 이 문서의 사용법

1. 다음 세션에서 `docs/production-roadmap.md`를 열고 **`F01부터 시작` 처럼 태스크 ID로 지시**한다.
2. 각 태스크의 상세는 아래 3~10절에 `목적 / 현재 상태(근거) / 구현 방법 / 완료 기준 / 학습 포인트` 형식으로 있다. 구현 방법에 적힌 파일 경로와 클래스 이름을 그대로 사용한다.
3. 완료 표시는 위 태스크 목록에만 한다.
4. **각 태스크 안에서는 계속 YAGNI·KISS를 지킨다.** 목표는 "실전 메커니즘을 이해할 수 있는 최소 구현"이지 상용 서버의 모든 기능을 다 만드는 것이 아니다. 태스크마다 "여기까지만 한다"는 경계를 명시했다.
5. 태스크 ID는 기존 `T01~T28`(implementation-plan.md), `DB01~DB03`, `R01~R12`(DB 계약 검사)와 겹치지 않도록 새 접두어를 쓴다.

---

## 1. 현재 기준선

### 1.1 실제로 구현되어 있는 것

| 영역 | 상태 | 핵심 근거 |
| --- | --- | --- |
| 계정·인증 | 가입·로그인·Redis 세션·일회용 입장 ticket·중복 접속 차단 | `LoginServer/Infrastructure/Redis/RedisStore.cs`(Lua 3종), `GatewayServer/Redis/RedisTokenStore.cs` |
| 캐릭터 | 월드별 목록·생성·삭제, 체형·직업, 직업별 기본 장비 21종 | `DBWorkerServer/CharacterRepository.cs` |
| 장비 | 서버 인벤토리, 소유권·슬롯·레벨·version 검증, 멱등 CommandId, 외형 전파 | `DBWorkerServer/CharacterRepository.cs:229-259`, `FieldServer/World/FieldRuntime.cs:108-143` |
| 이동 | 50ms 고정 틱 권위 이동, 입력 순번·빈도(30/s) 검증, 충돌, 대각선 정규화 | `FieldServer/World/FieldWorld.cs:19-33`, `FieldServer/World/PlayerState.cs:38-49` |
| 맵 | 2개 맵(100×64, 64×48), 지형·오브젝트 공유 자료, 포털 전이(prepare/commit/activate) | `SharedWorld/MapCatalog.cs`, `FieldServer/World/FieldRuntime.cs:288-327` |
| NPC | 월드 owner lease, 100ms 순찰, 5초 저장, 200ms Field snapshot, 피해·반격·리스폰 | `NPCServer/Simulation/NpcLoop.cs`, `NPCServer/Simulation/NpcState.cs` |
| 전투(최소) | 근접 공격(고정 10 피해), 사거리 검증, NPC 반격(고정 5) | `FieldServer/World/FieldRuntime.cs:11-12, 84-106` |
| 스킬 | Master DB `Skill` 표 기반 데이터 드리븐, 피해·회복·버프 3종, 쿨다운·사거리·직업·레벨 서버 검증 | `docs/skill-system.md` |
| 영속성 | 3-provider(SQLite/MySQL/PostgreSQL) 공통 계약, writer lease·epoch·낙관적 version, 멱등 영수증 | `SharedPersistence/`, `tests/ImplementationChecks/DatabaseContractVerification.cs` |
| 스레딩 | Gateway 세션 해시 샤딩, Field 단일 루프 + 커맨드 큐 마샬링 | `GatewayServer/Networking/PacketDispatcher.cs:83`, `FieldServer/World/FieldRuntime.cs:398-403` |
| 로컬 운영 | 13프로세스 기동/정지, PID 안전 종료, 장애 주입 E2E, 3-provider DB 계약 검증 | `tools/local/*.ps1` 9종 |

**규모**: 추적 파일 368개, `.cs` 174개 / 14,479줄. 서버 6종 합계 5,900줄, TestClient 4,465줄, 테스트 2,191줄.

이 기반은 "다중 서버형 MMORPG의 접속·이동·장비·스킬 프로토타입"으로는 완성도가 높다. 아래 3절부터가 **상용 서버와의 실제 격차**다.

### 1.2 기존 태스크 문서의 문제 (F07에서 정리)

- `docs/server-completion-review.md`의 `T00~T28`이 `docs/implementation-plan.md`의 `T01~T28`과 **번호가 완전히 충돌**한다. 같은 저장소에서 `T15`가 두 가지를 가리킨다.
- 그 문서의 체크 상태가 **최신 커밋과 어긋나 있다.** `T10`(NPC 단일 권위자), `T11`(서버 권위 기본 공격), `T15`(MapId별 맵 표시)는 이미 구현됐는데 `[ ]`로 남아 있다.
- 따라서 **이 문서를 새 기준으로 삼고**, `server-completion-review.md`는 "A단계(장비) 완료 기록"까지만 유효한 과거 문서로 취급한다.

### 1.3 "실전과 같다"의 판정 기준

아래 판정표는 로드맵을 시작한 2026-09-09 시점의 스냅샷이다. 현재 완료 상태는 문서 위쪽 체크 목록과 [상용과의 차이](production-gap.md)를 기준으로 판단한다.

상용 게임 서버가 반드시 갖는 항목으로 현재 상태를 채점하면 다음과 같다. 이 표의 X를 O로 바꾸는 것이 이 로드맵의 전부다.

| # | 상용 서버의 필수 요소 | 현재 | 담당 태스크 |
| :-: | --- | :-: | --- |
| 1 | 서버 권위 검증(이동·전투·아이템) | **O** | 유지 |
| 2 | 단일 writer·멱등·트랜잭션 영속성 | **O** | 유지 |
| 3 | 관측(구조화 로그·메트릭·추적·헬스체크) | **X** | M01~M04 |
| 4 | 자동화 테스트와 CI | **부분** | Q01, Q02, Q04. 테스트는 O, CI 파이프라인은 방침상 만들지 않는다 |
| 5 | 부하 측정과 용량 산정 | **X** | Q03, N07 |
| 6 | 관심 영역(AOI)과 delta 동기화 | **X** | N01~N04 |
| 7 | 재접속·세션 복구 | **X** | N05 |
| 8 | 전투 결과가 성장으로 이어지는 루프 | **X** | G01~G06 |
| 9 | 인증·전송 보안(해시·TLS·rate limit) | **X** | S01~S05 |
| 10 | 무중단/순차 배포와 graceful drain | **X** | O01, O02 |
| 11 | 백업·복구·마이그레이션 절차 | **부분** | O03, O04 |
| 12 | 라이브 운영 도구(GM·점검·공지·제재) | **X** | O05 |
| 13 | 게임 로그(BI) 적재와 분석 | **X** | O06 |
| 14 | 기획 데이터 파이프라인(코드 재배포 없는 밸런싱) | **부분**(스킬만) | C07 |
| 15 | MMO 상호작용(채팅·파티·길드) | **X** | C01~C03 |

---

## 2. 0단계 상세 — 잠복 결함 정리 (F)

새 기능을 얹기 전에 먼저 없앤다. 전부 작고, 전부 실전이면 장애가 되는 것들이다.

### F01 — 월드 스냅샷의 맵 필터 누락을 고친다

- **현재**: `FieldServer/World/FieldWorld.cs:34-35`의 `Snapshot()`이 `_players.Values` **전체**를 담고 `MapId`는 첫 번째 플레이어 것으로 채운다. `FieldRuntime.CreateRoutedSnapshot`(`FieldRuntime.cs:405-412`)이 나중에 `snapshot.MapId`와 `Npcs`만 덮어쓴다. 즉 한 FieldServer가 `ServedMapIds`에 맵을 2개 이상 담으면 **다른 맵 플레이어가 서로에게 보인다.** 현재 설정은 맵당 1인스턴스라 잠복 상태다.
- **방법**: `FieldWorld.Snapshot(long tick, int mapId)`로 시그니처를 바꾸고 `_players.Values.Where(p => p.MapId == mapId)`로 거른다. `MapId`는 인자로 받은 값을 쓴다. N01에서 이 자리를 AOI로 교체하므로 지금은 맵 필터만 넣는다.
- **완료 기준**: `ServedMapIds`에 맵 2개를 넣고 각 맵에 캐릭터 1명씩 넣었을 때 서로의 스냅샷에 상대가 없음을 `tests/ImplementationChecks`에서 확인한다.

### F02 — NPCServer가 조용히 죽는 것을 고친다

- **현재**: `NPCServer/Simulation/NpcLoop.cs`가 lease 획득 실패(`:16`), 로드 실패(`:19`), 저장 실패(`:36`), lease 갱신 실패(`:40`) 어느 경우든 `return`으로 루프를 끝낸다. `BackgroundService`가 끝나도 호스트는 살아 있으므로 **NPC가 영원히 멈춘 채 프로세스는 정상으로 보인다.** 실전에서 가장 위험한 종류의 장애다.
- **방법**: `ExecuteAsync`를 `while (!token.IsCancellationRequested)` 바깥 루프로 감싸고, 실패 시 로그를 남긴 뒤 백오프(1s→2s→4s, 최대 30s)로 lease 재획득부터 다시 시작한다. lease를 다른 인스턴스가 가져갔으면 standby 상태로 대기하며 주기적으로 재시도한다. M03의 readiness가 이 상태를 노출한다.
- **완료 기준**: DBWorker를 잠시 내렸다가 올려도 NPC 순찰이 스스로 복구된다. `tools/local/Invoke-T26Checks.ps1`에 이 시나리오를 추가한다.

### F03 — 예외를 삼키는 `catch { }`를 없앤다

- **현재**: DBWorker/CharacterInfo/NPC의 리포지토리 전반 20곳 이상이 `catch { }`로 모든 예외를 잡아 `DatabaseFailure`로 뭉갠다(예: `DBWorkerServer/CharacterRepository.cs:37,50,101,124,137,158,184,190,204,267`). 로그조차 남지 않고 `OperationCanceledException`까지 삼킨다. 게다가 `SharedPersistence/MySqlDatabaseDialect.cs:20-27`에 데드락(1213)·중복키(1062) 분류기 `Classify()`가 있는데 **호출처가 0건**이다.
- **방법**: (1) `catch (Exception ex)`로 바꾸고 `ILogger`로 남긴다. (2) `OperationCanceledException`은 다시 던진다. (3) `Classify()`를 실제로 호출해 데드락·타임아웃이면 재시도 대상으로, 중복키면 즉시 업무 오류로 분기한다. (4) 재시도는 `CharacterRepository.cs:398-414`의 선형 백오프를 지수+지터로 바꾼다.
- **완료 기준**: 의도적으로 데드락을 만든 검증에서 재시도 후 성공하고, 로그에 분류 결과가 남는다.

### F04 — 설정 불일치와 죽은 설정을 정리한다

- **현재**: ① `database/fixtures/worlds.json`의 월드2 `gatewayPort`가 `32551`인데 실제 월드2 Gateway는 25217이다 → 클라이언트가 WorldList로 받은 주소로 월드2에 접속하면 실패한다. ② `FieldServer/appsettings.Map2.json`은 **아무도 로드하지 않는 죽은 파일**이고 `DbWorkerUrl`도 CharacterInfoServer 포트(25212)로 잘못돼 있다.
- **방법**: worlds.json 포트를 25217로 고치고 migration을 하나 추가한다(기존 개발 DB에도 반영되도록). `appsettings.Map2.json`은 삭제하거나, 환경변수 override 대신 이 파일을 실제로 쓰도록 `Start-Servers.ps1`을 바꾼다 — **후자를 권장**한다. 프로세스별 설정이 스크립트에 흩어져 있는 현 구조가 O02(컨테이너화)에서 걸림돌이 된다.
- **완료 기준**: TestClient에서 월드2를 선택해 실제로 입장된다.

### F05 — 비밀번호 해시의 인코딩 결함을 고친다

- **현재**: `LoginServer/Domain/Security.cs:15`가 `Encoding.ASCII.GetBytes(salt + pw)`를 쓴다. **비ASCII 문자(한글·이모지)가 전부 `?`로 치환**되므로 "가나다"와 "라마바"가 같은 해시가 된다. 실제 서비스라면 계정 탈취로 직결된다.
- **방법**: S01에서 해시 알고리즘 자체를 바꿀 예정이므로 **S01과 합쳐서 한 번에** 처리한다. 여기서는 S01 전까지 신규 가입에 비ASCII 비밀번호를 거절하는 임시 검증만 넣는다.
- **완료 기준**: 비ASCII 비밀번호로 가입 시 명확한 오류 코드가 반환된다.

### F06 — 큐 누수와 무제한 큐를 막는다

- **현재**: ① `FieldRuntime.TakePublicPacketsAsync`(`:277-286`)와 `TakeTransfersAsync`(`:266-275`)가 다른 Gateway 소유 항목을 **무기한 재큐잉**한다. 그 Gateway가 영구 이탈하면 항목이 영원히 순환한다. ② `_commands`, `_publicPackets`, `_transferRequests`가 전부 무제한 `ConcurrentQueue`다. HTTP 엔드포인트가 `OnLoopAsync`로 직접 enqueue하므로 외부 요청이 바로 큐를 부풀린다. ③ `_transferReservations`는 만료 시각을 갖고도 청소 루틴이 없다.
- **방법**: 재큐잉 항목에 `EnqueuedAt`을 넣고 5초 초과분은 버리며 버린 수를 메트릭으로 남긴다(M02). 큐마다 상한을 두고 초과 시 새 항목을 거절한다. `AdmissionCleanupService`에서 만료 예약을 함께 청소한다.
- **완료 기준**: Gateway를 강제 종료한 뒤에도 Field의 큐 길이가 0으로 수렴한다.

### F07 — 기존 태스크 문서를 정리한다

- `docs/server-completion-review.md` 상단에 "이 문서의 T번호는 `implementation-plan.md`의 T번호와 다르며, 후속 계획은 `production-roadmap.md`로 이관됐다"는 주석을 넣고, 이미 구현된 T10·T11·T12·T15를 체크하거나 이관 표시한다. `README.md`의 "현재 범위의 경계" 절도 현재 구현(전투·스킬 존재)에 맞게 갱신한다.

---

## 3. 1단계 상세 — 측정 기반 (Q, M)

**이 단계를 가장 먼저 하는 이유**: AOI를 넣어도 "얼마나 좋아졌는지" 모르면 학습이 되지 않는다. 상용 서버 팀이 가장 먼저 만드는 것도 측정 수단이다. 여기가 실전과 취미 프로젝트를 가르는 지점이다.

### Q01 — xUnit 기반 테스트 프로젝트를 도입한다

- **현재**: 테스트 프레임워크가 **없다.** `tests/ImplementationChecks`(1,623줄)와 `tests/EndToEndChecks`(568줄) 모두 `OutputType=Exe` 콘솔 앱이고 `if (...) throw` 방식이다. **하나가 실패하면 뒤가 전부 실행되지 않고**, 개별 실패 보고·리포트·커버리지가 없다. 게다가 "단위 테스트"가 로컬 Redis 6379를 요구한다(`ImplementationChecks/Program.cs:628`).
- **방법**:
  1. `tests/UnitTests/UnitTests.csproj`를 만든다(xUnit + `Microsoft.NET.Test.Sdk` + coverlet). 외부 의존 없이 도는 것만 넣는다.
  2. 첫 이관 대상은 순수 로직이다 — `SkillCatalog.For/Allows`, `PlayerState`의 쿨다운·버프·피해 계산, `FieldWorld.Tick` 이동 적분, `MapCatalog.IsWalkable`, `PacketHeader` 왕복, `SqlIdentifierQuoter`.
  3. `ImplementationChecks`는 **DB·Redis가 필요한 통합 검증만 남긴다**. 이름도 `tests/IntegrationChecks`가 더 정확하다.
  4. `tools/local/Run-Checks.ps1`에 `dotnet test`를 추가한다.
- **경계**: 기존 검증을 전부 옮기려 하지 않는다. 순수 로직 20~30개 케이스로 시작한다.
- **완료 기준**: `dotnet test`가 통과하고 커버리지 리포트가 나온다. 테스트 하나가 실패해도 나머지 결과가 보인다.
- **학습 포인트**: 게임 서버에서 "테스트 가능한 코드"란 무엇인가 — 외부 의존을 경계 밖으로 밀어내는 설계.

### Q02 — 시간을 주입 가능하게 만든다

- **현재**: `Environment.TickCount64`가 게임 로직 15곳에 직접 박혀 있다(`FieldRuntime.cs:41,183,206,259,361`, `FieldWorld.cs:35,39,44`, `PlayerState.cs:24,98,100`, `NpcState.cs:19,29`, `FieldGameConnectionManager.cs:139,141,145`). 저장 주기와 전이 예약은 `DateTimeOffset.UtcNow`를 쓴다 — **두 시간축이 섞여 있다.** `TimeProvider`는 DI에 등록돼 있지만(`FieldServer/Program.cs:24`) `AdmissionRegistry`에서만 쓴다. 버프 만료·쿨다운을 테스트하려면 `Thread.Sleep(2100)`이나 `Start-Sleep -Seconds 21` 같은 실시간 대기가 필요하다.
- **방법**: `TimeProvider`를 `FieldWorld`, `PlayerState`, `FieldRuntime`, `NpcState`에 주입하고 `GetTimestamp()`/`GetElapsedTime()`으로 통일한다. 테스트는 `FakeTimeProvider`(Microsoft.Extensions.TimeProvider.Testing)로 시간을 밀어 버프 10초 만료를 **즉시** 검증한다.
- **완료 기준**: 버프 만료·쿨다운·lease 만료 테스트가 실제 대기 없이 통과한다.
- **학습 포인트**: 게임 서버 시간 축의 종류(단조 증가 tick vs 벽시계) — 로그 상관과 재현성에 왜 둘 다 필요한가.

### Q03 — 헤드리스 봇 부하 클라이언트를 만든다 ★

- **현재**: 부하 도구가 **전무하다.** BenchmarkDotNet·NBomber·k6 0건. `EndToEndChecks`가 동시 세션 최대 2개인 기능 검사일 뿐이라 **동시 접속자 수도, 틱 지연도, 대역폭도 측정된 적이 없다.** 그런데 `FieldOptions.Validate()`는 `MaxCharacters`를 **32명으로 하드 제한**한다(`FieldServer/FieldOptions.cs:22`). 즉 현재 아키텍처는 맵당 32명이 상한이고, 그 근거는 측정이 아니라 임의의 상수다.
- **방법**:
  1. `tests/LoadClient/` 프로젝트를 만든다. `EndToEndChecks`의 HTTP+TCP 클라이언트 코드를 재사용하되 MonoGame 의존은 없다.
  2. 봇 1개 = 계정 생성 → 로그인 → 입장 → **랜덤 워크 이동 입력(50~100ms 주기) + 주기적 스킬 사용** → 일정 시간 후 퇴장.
  3. `--bots 100 --duration 300 --ramp 30` 같은 인자로 램프업하며 접속시킨다.
  4. 봇이 측정할 것: 입장 성공률, 이동 입력 왕복 지연(p50/p95/p99), 수신 스냅샷 크기·주기, 초당 수신 바이트, 연결 끊김 수.
  5. 서버가 측정할 것은 M02에서 노출한다(틱 지연, 큐 깊이, GC).
- **경계**: 분산 부하 생성기까지 만들지 않는다. 단일 머신에서 수백 봇이면 학습 목적에 충분하다.
- **완료 기준**: 봇 32개(현재 상한)로 5분 부하를 돌리고 **측정값을 `docs/performance-baseline.md`에 기록한다**(W01). 이 수치가 이후 모든 최적화의 비교 기준이 된다.
- **학습 포인트**: 게임 서버 용량 산정 — "동접 N명"이라는 수치가 어떤 병목(CPU/대역폭/틱 지연) 위에서 정해지는가.

### Q04 — 공통 빌드 설정을 만든다 (CI 파이프라인 제외)

- **현재**: `.github/` 디렉터리 자체가 없다. YAML 0개. 빌드 오케스트레이션은 `tools/local/Run-Checks.ps1`의 프로젝트 배열 13줄이 전부라 **새 프로젝트를 추가하면 이 배열을 수동으로 고쳐야 한다.** 루트 솔루션 파일도 없고(`LoginServer.sln`은 LoginServer 1개만 포함), `Directory.Build.props`·`.editorconfig`·`global.json`도 없다.
- **방법**:
  1. 루트에 `MMORPG.slnx`를 만들어 전 프로젝트를 담는다. `Run-Checks.ps1`의 수동 배열을 `dotnet build MMORPG.slnx`로 대체한다.
  2. `Directory.Build.props`에 `LangVersion`, `Nullable=enable`, `TreatWarningsAsErrors=true`를 공통 적용한다. 현재 `Nullable`이 프로젝트마다 갈린다(LoginServer/GatewayServer/SharedProtocol만 `disable`).
  3. `Directory.Packages.props`로 중앙 패키지 관리를 도입한다. MemoryPack 1.21.4가 4곳, StackExchange.Redis 2.9.32가 3곳에 중복 선언돼 있다.
  4. `global.json`으로 SDK 버전을 고정한다.
  5. ~~`.github/workflows/ci.yml`~~ — **만들지 않는다.** `docs/implementation-plan.md`의 작업 방침이 "CI 파일을 생성·수정하거나 CI를 실행·진단하지 않는다"로 못박고 있다. 이 로드맵을 쓸 때 그 방침을 놓쳤다. 자동 실행 대신 `tools/local/Run-Checks.ps1`이 같은 순서(빌드 → 단위 테스트 → 통합 검증)를 로컬에서 수행한다.
- **완료 기준**: `Run-Checks.ps1` 한 번으로 전 프로젝트 빌드와 테스트가 돌고 경고가 0개로 유지된다.

### M01 — 6개 서버의 로깅을 통일하고 요청 상관 ID를 넣는다

- **현재**: Serilog가 **Gateway와 LoginServer에만** 있다. Gateway만 제대로 구성돼 있고(Async 싱크 + 일 단위 롤링 14일 보존, `GatewayServer/Program.cs:18-28`), LoginServer는 Console 싱크만이라 파일이 남지 않는다. **FieldServer·NPCServer·DBWorkerServer·CharacterInfoServer는 Serilog 참조 자체가 없고** ASP.NET Core 기본 콘솔 로거 출력을 `Start-Servers.ps1`의 stdout 리다이렉션으로 파일에 받고 있다. `Enrich.FromLogContext()`는 있지만 `LogContext.Push` 호출이 0건이라 **상관 ID가 없다** — 한 요청이 Gateway→Field→DBWorker를 지날 때 로그를 이어붙일 방법이 없다.
- **방법**:
  1. `SharedObservability` 프로젝트를 새로 만들어 Serilog 구성을 공통화한다(`AddGameServerLogging(this IHostApplicationBuilder, string serviceName)`).
  2. Serilog 설정을 코드 하드코딩에서 `appsettings.json`의 `Serilog` 섹션 + `ReadFrom.Configuration()`으로 옮긴다. 운영에서 로그 레벨을 바꾸려고 재배포하지 않기 위해서다.
  3. `RequestId`(또는 W3C `traceparent`)를 Gateway에서 생성해 Field·DBWorker HTTP 헤더로 전파하고, 각 서버에서 `LogContext.PushProperty`로 넣는다.
  4. 공통 필드 규약을 정한다: `ServiceName`, `WorldId`, `RequestId`, `AccountId`, `CharacterId`, `AdmissionId`. **토큰·비밀번호·해시는 절대 넣지 않는다.**
- **완료 기준**: 한 캐릭터의 장비 변경 요청을 `RequestId` 하나로 4개 서버 로그에서 추적할 수 있다.

### M02 — 메트릭을 노출한다 ★

- **현재**: `OpenTelemetry`·`Prometheus`·`Meter`·`ActivitySource` grep 결과 **0건**.
- **방법**: `System.Diagnostics.Metrics.Meter`로 계측하고 OpenTelemetry Prometheus exporter로 `/metrics`를 연다. 최소 지표는 다음과 같다.

  | 서버 | 지표 |
  | --- | --- |
  | Field | **틱 지연(p50/p95/p99)**, 틱당 처리 커맨드 수, 접속 캐릭터 수, 스냅샷 바이트/초, 큐 깊이(`_commands`/`_publicPackets`), DB 큐 거절 수 |
  | Gateway | 세션 수, 샤드별 큐 깊이, 패킷 처리율, 인증 실패율, Field 링크 상태 |
  | DBWorker | 요청율·지연(엔드포인트별), 동시성 리미터 거절 수, 트랜잭션 재시도 수, 데드락 수 |
  | NPC | 루프 지연, NPC 수, lease 상태, 스냅샷 전송 실패율 |
  | 공통 | GC 컬렉션 수·일시정지, 할당률, ThreadPool 큐 길이 |

- **완료 기준**: Q03의 봇 부하를 돌리는 동안 Prometheus + Grafana(docker-compose)에서 틱 지연 그래프를 볼 수 있다.
- **학습 포인트**: 게임 서버에서 **틱 지연이 왜 가장 중요한 단일 지표인가** — 틱이 밀리면 모든 플레이어의 체감이 동시에 나빠진다.

### M03 — liveness/readiness 헬스체크를 넣는다

- **현재**: `AddHealthChecks`/`MapHealthChecks` **0건**. `Start-Servers.ps1`은 프로세스를 띄운 뒤 준비 상태를 확인하지 않고 바로 PID만 기록한다.
- **방법**: `/health/live`는 프로세스와 게임 루프가 살아 있는지만(마지막 틱으로부터 N초 이내), `/health/ready`는 의존성(Redis·DBWorker·Field 라우트·NPC lease)이 준비됐는지 확인한다. **F02의 NPC standby 상태가 여기서 노출돼야 한다.** Gateway는 웹 호스트가 아니므로(`Host.CreateApplicationBuilder`) 최소 HTTP 리스너를 추가한다.
- **완료 기준**: `Start-Servers.ps1`이 각 서버의 `/health/ready`를 폴링해 준비된 뒤 다음 서버를 띄운다. O02의 컨테이너 헬스체크가 이걸 그대로 쓴다.

### M04 — 분산 추적을 넣는다

- **현재**: `ActivitySource`·traceparent 전파 0건. 서비스 간 헤더는 `X-Internal-Key`/`X-Npc-Key`뿐.
- **방법**: OpenTelemetry `ActivitySource`로 Gateway 진입 → Field → DBWorker → DB까지 span을 잇고 OTLP로 Jaeger(docker-compose)에 보낸다. M01의 `RequestId`를 TraceId로 통일한다.
- **경계**: 모든 패킷을 추적하지 않는다. 입장·장비 변경·스킬 사용 같은 **요청-응답 경로만** 계측하고 50ms 틱 루프는 제외한다(샘플링 비용).
- **완료 기준**: 느린 장비 변경 요청 하나를 Jaeger에서 단계별 소요 시간으로 볼 수 있다.

---

## 4. 2단계 상세 — 전투와 성장 루프 (G)

게임이 성립하려면 "싸운다 → 보상 → 강해진다"가 닫혀야 한다. 지금은 열려 있다.

### G01 — 전투 수치를 데이터로 옮긴다

- **현재**: 밸런스 수치가 전부 코드 상수다 — 플레이어 최대 HP 100(`PlayerState.cs:8`), 기본 공격 10(`FieldRuntime.cs:11`), 공격 사거리 80px(`:12`), 이동 12px/틱(`FieldWorld.cs:18`), NPC 최대 HP 30(`NpcLoop.cs:10`), **NPC 반격 5 고정**(`NpcState.cs:5`), 리스폰 5초(`:6`). 스킬만 데이터 드리븐이다. 밸런스를 바꾸려면 재컴파일해야 한다.
- **방법**: `docs/skill-system.md`의 `Skill` 표 방식을 그대로 확장한다.
  - Master DB에 `ClassStat`(직업·레벨별 기본 HP/공격/방어/이동속도), `NpcType`(NPC 종류별 HP·공격·방어·경험치·드롭 테이블 ID), `LevelExp`(레벨별 필요 경험치) 표를 추가한다.
  - `SkillCatalog`와 같은 구조로 `StatCatalog`, `NpcTypeCatalog`를 만들고 Field·NPC 시작 시 DBWorker에서 읽는다.
  - `PlayerState.MaxHitPoints`를 `ClassStat` 조회 결과로 바꾼다.
- **완료 기준**: DB 값만 바꾸고 서버를 재시작하면 밸런스가 바뀐다. `tests/UnitTests`가 스탯 계산식을 검증한다.

### G02 — 능력치 합산과 피해 공식을 서버에서 계산한다

- **방법**: 최종 능력치 = 직업·레벨 기본값 + 장착 장비 합계 + 버프. 장비 능력치는 Master `Item`에 이미 컬럼이 있으므로 `EquipmentStateData`를 통해 합산한다. 피해 공식은 단순하게 시작한다(`max(1, 공격 - 방어)` 또는 `공격 × (1 - 방어/(방어+K))`). **클라이언트가 보낸 피해량은 절대 쓰지 않는다**(현재 원칙 유지).
- **경계**: 크리티컬·명중·회피·속성 저항 같은 항목은 넣지 않는다. 공격/방어 두 축만으로 공식의 자리를 만든다.
- **학습 포인트**: 능력치 재계산 시점 — 장비 변경·버프 적용·레벨업마다 캐시를 갱신하는 dirty 플래그 패턴.

### G03 — HP·사망·부활을 서버 상태로 완성하고 영속화한다

- **현재**: 플레이어 HP·버프·쿨다운이 **전부 인메모리 전용**이다. `PlayerSave`가 저장하는 건 `MapId/X/Y`뿐(`FieldServer/Infrastructure/DbWorkerClient.cs:52`). 재접속하면 HP가 만피로 돌아오고 버프·쿨다운이 초기화된다. NPC HP도 저장되지 않아 NPCServer를 재시작하면 전 NPC가 만피가 된다. 현재 "사망"은 `PlayerState.ApplyDamage`에서 **HP 0이 되면 즉시 만피로 부활시켜 스폰으로 보내는** 것이 전부다(`PlayerState.cs:56`).
- **방법**: `CharacterRuntime`에 `Hp`, `DeadAt`을 추가하고 `PlayerSave`에 포함한다. 사망 상태를 만들어 입력을 막고, 부활은 (a) 일정 시간 후 자동 또는 (b) 클라이언트 부활 요청 중 하나로 정한다. 사망·부활 이벤트 패킷을 추가한다(PacketId 1406~).
- **완료 기준**: 사망 직후 재접속해도 사망 상태와 HP가 유지된다.
- **학습 포인트**: 어떤 상태를 저장하고 어떤 상태를 버릴 것인가 — 쿨다운·버프는 상용 게임에서도 저장 여부가 갈리는 설계 선택이다. 정한 이유를 문서에 남긴다.

### G04 — 경험치·레벨·골드를 구현한다

- **현재**: `Level` 표에 레벨 1행만 있고, `PlayerState.Level`은 읽기 전용이며, NPC 처치 보상 코드가 0건이다. `Character.Gold` 컬럼은 있으나 소비·획득 로직이 없다.
- **방법**: NPC 사망 판정은 Field가 하고(현재 NPCServer가 HP를 소유하므로 **소유권을 먼저 정리해야 한다** — G05 참조), 보상은 DBWorker에 **한 트랜잭션**으로 요청한다. 멱등 키는 `killId = {npcId}:{deathSequence}`로 만들어 기존 `OperationReceipt` 구조를 재사용한다. 경험치 증가와 레벨업을 같은 트랜잭션에서 처리하고 서버가 새 레벨·능력치 version을 응답한다.
- **완료 기준**: 같은 처치에 대한 보상 요청을 두 번 보내도 한 번만 반영된다. 접속 종료 직전 보상도 유실되지 않는다.
- **학습 포인트**: 게임 경제에서 **멱등성이 곧 아이템 복사 버그 방지**라는 것. 이 프로젝트에 이미 있는 `OperationReceipt` 패턴의 진짜 이유.

### G05 — NPC 전투 권위를 정리하고 드롭·인벤토리를 구현한다

- **당시 상태(2026-09-09)**: NPC HP는 NPCServer가 소유하고(`NpcState.TakeDamage`), Field는 HTTP로 피해를 요청했다(`NpcClient.DamageAsync`). G05 완료 뒤 활성 맵의 NPC 전투 권위는 Field로 이동했고 이 HTTP 왕복과 `NpcClient`는 제거됐다.
- **방법**: `docs/server-completion-review.md:123-127`이 제안한 분리를 실제로 적용한다 — **활성 맵의 NPC 전투·HP·사망은 FieldServer가 권위**를 갖고, NPCServer는 스폰 기준 자료와 비활성 맵 재생성 일정만 관리한다. 이렇게 하면 전투가 Field 틱 안에서 끝나 HTTP 왕복이 사라진다.
- 이어서 인벤토리를 만든다: 용량 상한, 스택 가능 아이템(수량), 획득·버리기. 드롭은 `DropTable`(NpcTypeId → ItemCode·확률) 표로 데이터화한다.
- **경계**: 아이템 등급별 연출·바닥 아이템 오브젝트까지 만들지 않는다. 처치 시 인벤토리에 직접 지급으로 시작한다.
- **완료 기준**: 인벤토리가 가득 찬 상태의 드롭 처리가 정의되고 검증된다. 공격에 쿨다운이 생긴다.
- **학습 포인트**: 서버 간 경계를 어디에 그을 것인가 — "네트워크 왕복이 게임 루프 안에 들어오면 안 된다"는 원칙.

### G06 — 캐릭터별 스킬 습득을 구현한다

- **현재**: `docs/skill-system.md`의 "알려진 한계" — 직업·레벨 조건만 맞으면 자동 사용 가능하고 개별 캐릭터의 습득 여부를 저장하지 않는다.
- **방법**: `CharacterSkill(CharacterId, SkillId, SkillLevel, LearnedAt)` 표를 추가하고 `FieldRuntime.AcceptSkill`의 `skill.Allows(...)` 뒤에 습득 검증을 추가한다. 레벨업 시 자동 습득 또는 스킬북 사용 중 하나로 정한다.

---

## 5. 3단계 상세 — 동기화 확장 (N)

**이 단계가 MMO 서버 학습의 본체다.** 현재 구조의 확장 한계가 여기 있다.

### N01 — spatial grid와 관심 영역(AOI)을 구현한다 ★

- **현재**: AOI가 없다. `docs/architecture.md:134-197`에 섹터 기반 AOI 설계가 그림까지 그려져 있지만 **"구현 완료를 의미하지 않는다"고 문서 스스로 명시**한다. 실제 코드는 같은 Field의 전체 `WorldSnapshot`을 100ms마다 보낸다.
- **방법**: 이미 작성된 `docs/architecture.md`의 AOI 설계(섹터 좌표, `CurrentVisibleSet`, Enter/Delta/Leave, 역방향 조회)를 그대로 구현한다. 설계 문서가 있으므로 **설계를 다시 하지 말고 구현만 한다.**
- **완료 기준**: 같은 맵에 봇 100개를 넣고 세션당 수신 바이트가 O(N)에서 O(반경 내 엔티티)로 줄어드는 것을 Q03 부하 클라이언트로 측정한다.

### N02 — 전체 스냅샷을 enter/delta/leave로 바꾼다 ★

- **현재**: 100ms마다 전체 상태를 보낸다. 변경이 없어도 보낸다.
- **방법**: `EntityEnter`(전체 상태+외형), `EntityDelta`(변경 필드만), `EntityLeave`(ID만) 패킷을 추가한다(PacketId 1210~). 엔티티마다 상태 version을 두고 마지막 전송 version과 비교한다. 느린 클라이언트를 위해 송신 큐 상한과 위치 delta 병합(오래된 위치는 최신 하나로 합침)을 넣는다.
- **학습 포인트**: Enter/Leave는 순서를 보존해야 하고 Delta는 병합해도 되는 이유 — 가시 집합의 일관성.

### N03 — 스냅샷 직렬화의 O(N²)를 없앤다 ★

- **현재**: **가장 명확한 성능 결함이다.** `FieldRuntime.GetSnapshotsAsync`(`:329-331`)가 **플레이어마다** `CreateRoutedSnapshot`을 호출하고, 그 안의 `FieldWorld.Snapshot()`(`FieldWorld.cs:34-35`)이 **매번 전체 플레이어 배열을 새로 할당**한다. 그다음 `FieldGameServer.SendSnapshotsAsync:112`가 **플레이어 수만큼 MemoryPack 직렬화를 반복**한다. 32명이면 100ms마다 1,024개 객체 생성 + 32회 직렬화다. 게다가 `:114`에서 스냅샷이 7,000바이트를 넘으면 **예외를 던져 Field 링크 전체를 끊는다** — 접속자가 늘면 그 맵의 모든 세션이 함께 죽는다.
- **방법**: N01·N02 적용 후에는 세션마다 내용이 달라지므로 완전한 공유는 불가능하다. 대신 (1) 엔티티별 직렬화 결과를 tick 단위로 캐시해 재사용하고, (2) `ArrayPool<byte>`와 `IBufferWriter`로 할당을 줄이며, (3) 7,000바이트 초과 시 예외 대신 **분할 전송**하거나 우선순위 기반으로 잘라낸다.
- **완료 기준**: 같은 접속자 수에서 Field의 할당률(GC 메트릭)과 틱 지연이 Q03 기준선 대비 개선된 수치로 기록된다.
- **학습 포인트**: C# 게임 서버의 GC 압력 관리 — `ArrayPool`, `Span`, struct, 객체 풀링. 실전 C# 서버 개발자의 핵심 역량이다.

### N04 — 대역폭을 줄인다

- **방법**: 좌표를 float(4바이트)에서 맵 크기에 맞춘 정수 양자화(2바이트)로, 방향을 sbyte 2개에서 1바이트 각도로 바꾼다. 변경 필드 비트마스크를 delta 앞에 붙인다. 스냅샷 주기를 거리에 따라 차등한다(가까운 엔티티 100ms, 먼 엔티티 500ms).
- **경계**: 커스텀 비트 스트림 직렬화기를 새로 만들지 않는다. MemoryPack 위에서 표현을 줄이는 수준까지만.
- **학습 포인트**: 대역폭 × 동접 = 회선 비용. 상용 서버가 왜 바이트 단위로 싸우는가.

### N05 — 재접속(세션 재개)을 구현한다

- **현재**: 서버 측 재접속 개념이 **없다.** 클라이언트도 `ConnectAsync`를 캐릭터 선택 화면 한 곳에서만 호출하고(`OnlineCharacterSelectScene.cs:99`), `FieldScene.ReceiveOnlineEvents`(`FieldScene.cs:653-726`)는 **`Disconnected` 이벤트를 받고도 처리하지 않고 버린다.** 끊기면 로그인부터 다시 해야 한다. 클라↔Gateway 링크에 하트비트도 없어(Ping/Pong은 Gateway↔Field 내부 링크 전용) 사실상 50ms 이동 패킷이 keepalive 역할을 한다.
- **방법**: 만료 시간이 있는 resume token을 발급하고, 재접속 시 기존 admission을 재결합한다. Field는 일정 시간(예: 60초) 캐릭터 상태를 유지한 채 "연결 없음" 상태로 둔다. 중복 접속 방어(기존 `online-account` 락)와 충돌하지 않게 설계한다. 클라이언트에 자동 재접속 + 백오프를 넣고 `Disconnected` 이벤트를 실제로 처리한다.
- **학습 포인트**: 모바일 게임에서 가장 흔한 요구사항. 지하철·엘리베이터에서 끊긴 세션을 어떻게 살리는가.

### N06 — 클라이언트 예측과 서버 보정을 구현한다

- **현재**: 클라이언트는 방향만 보내고 서버 위치를 받아 표시한다(순수 서버 권위). 지연이 그대로 조작감에 나타난다.
- **방법**: 클라이언트가 입력을 즉시 적용(prediction)하고 `LastProcessedInputSequence`(이미 스냅샷에 있다) 이후 입력을 재적용(reconciliation)한다. 원격 캐릭터는 보간(interpolation)한다.
- **학습 포인트**: 실시간 액션 게임의 표준 기법 3종(prediction / reconciliation / interpolation). 서버 권위를 유지하면서 조작감을 확보하는 방법.

### N07 — 목표 동접을 정하고 부하 검사를 통과한다

- **방법**: 먼저 목표를 문서에 적는다(예: 맵당 200명, 월드당 1,000명). `FieldOptions`의 `MaxCharacters` 32 상한을 측정 근거와 함께 올린다. Q03 봇으로 100 → 300 → 500 → 1,000 단계별로 CPU·메모리·대역폭·p95 틱 지연을 기록한다.
- **완료 기준**: `docs/performance-baseline.md`에 단계별 측정 결과와 병목 분석이 남는다.

---

## 6. 4단계 상세 — 보안 (S)

### S01 — 비밀번호 해시를 전환한다(F05 포함)

- **현재**: 솔트 + **SHA-256 1회**(`LoginServer/Domain/Security.cs:15`). bcrypt/scrypt/Argon2/PBKDF2 전부 미사용. 계산 비용이 너무 낮아 GPU 대량 크래킹에 무력하다. 게다가 `Encoding.ASCII` 결함(F05)까지 있다.
- **방법**: `Rfc2898DeriveBytes`(PBKDF2-SHA256, 반복 횟수 ≥ 210,000) 또는 Argon2id로 바꾼다. `Account` 표에 `HashAlgorithm`, `HashParams`(반복 횟수 등), `HashVersion` 컬럼을 추가한다. **기존 계정은 로그인 성공 시 새 해시로 점진 이전한다**(재가입 요구 없이). `Encoding.UTF8`로 바꾸고 비교는 `CryptographicOperations.FixedTimeEquals`를 쓴다.
- **참고**: `Security.CreateAuthToken`(`:34`)의 `bytes[i] % 36`은 모듈로 편향이 있다(256 % 36 = 4). 엔트로피가 충분해 실무상 문제는 아니지만 같이 고치면 좋다.
- **학습 포인트**: 비밀번호 해시의 요구사항이 "빠름"의 반대라는 것.

### S02 — 전송 구간을 암호화한다

- **당시 상태(2026-09-09)**: 전 구간이 평문이었고 LoginServer도 평문 HTTP로 비밀번호를 받았다. S02·P01·R04 완료 뒤 내부 게임 링크는 TLS, 클라이언트 게임 링크는 ECDHE + AES-GCM, Login은 HTTPS 지문 고정을 사용한다. 내부 키 비교와 쌍별 키 분리·회전도 S02·P02에서 닫았다.
- **방법**: Login HTTP에 TLS(개발은 dev-cert), 클라↔Gateway TCP에 `SslStream`을 적용한다. 내부 통신은 분리 네트워크 + mTLS 또는 회전 자격 증명으로 간다. 키 비교를 `CryptographicOperations.FixedTimeEquals`로 바꾼다.
- **경계**: 자체 패킷 암호화 프로토콜을 설계하지 않는다. TLS를 쓴다.

### S03 — rate limit과 시크릿 관리를 적용한다

- **현재**: rate limit이 **이동 입력에만** 있다(30/s, 3회 위반 시 이동 차단, `PlayerState.cs:41-46`). `AttackNpcRequest`·`SkillListRequest`·`EquipmentInventoryRequest`에는 없다. 특히 `AttackNpcRequest`는 쿨다운도 없어 무제한 연타가 가능하고 **매 요청이 NPCServer HTTP 왕복을 유발**한다(G05에서 함께 해결). 계정 생성·로그인에도 제한이 없다.
- **시크릿**: `tools/local/Start-Servers.ps1:39-53`이 **9개 내부 키 전부에 `$env:MMORPG_INTERNAL_KEY` 단일 값**을 주입한다. 서비스 쌍별 키 분리도, 회전도 없다. Redis에는 비밀번호가 없다.
- **방법**: ASP.NET Core Rate Limiting 미들웨어를 Login에, 패킷 종류별 토큰 버킷을 Gateway 세션에 적용한다. 로그인 실패 시 지연·계정 잠금을 넣는다. 서비스 쌍별로 키를 분리하고 회전 절차를 문서화한다.

### S04 — 프로토콜 버저닝과 패킷 무결성을 넣는다

- **현재**: 헤더 6바이트에 **버전·시퀀스·체크섬이 없다**(`SharedProtocol/PacketHeader.cs:8-23`). `[5]` Type 바이트는 항상 0이고 읽는 코드가 없다(데드 필드). MemoryPack DTO에 `MemoryPackOrder` 지정이 **0건**이라 선언 순서 기반 레이아웃이다 — **필드를 중간에 추가하면 무성 파손**된다. 클라이언트는 모르는 패킷 ID를 받으면 `InvalidDataException`으로 연결을 끊는다(`GatewayClient.cs:323`) → 전진 호환성 0.
- **방법**: 모든 패킷 DTO에 `[MemoryPackOrder(n)]`를 명시하고 "새 필드는 끝에만 추가"를 규약으로 정한다. 헤더의 놀고 있는 Type 바이트를 프로토콜 버전으로 쓰고 로그인 시 버전 협상 + 불일치 시 강제 업데이트 안내를 한다. 클라이언트는 모르는 패킷 ID를 무시하도록 바꾼다.
- **학습 포인트**: 클라이언트를 강제로 동시 업데이트할 수 없는 실서비스에서 프로토콜 호환성을 어떻게 유지하는가.

### S05 — 치팅 탐지의 기초를 넣는다

- **현재**: 이동 속도는 구조적으로 막혀 있다(서버가 적분). 하지만 공격·스킬 스팸, 자동 사냥, 비정상 패턴 탐지가 없고 행동 로그도 없다.
- **방법**: O06의 게임 로그를 기반으로 이상 지표를 정의한다(시간당 처치 수, 입력 간격의 분산 — 봇은 편차가 비정상적으로 작다, 불가능한 좌표 점프). 탐지는 하되 **자동 제재는 하지 않고 로그와 지표만 남긴다.**

---

## 7. 5단계 상세 — 운영 (O)

### O01 — graceful shutdown과 drain을 구현한다

- **현재**: Gateway만 명시적 종료 순서를 갖는다(`GatewayNetworkServer.StopAsync:98-108`). 나머지 서버는 `IHostApplicationLifetime` 사용 0건이고 `BackgroundService` 기본 취소만 탄다. **FieldServer는 종료 시 인메모리 플레이어 상태를 flush하지 않아** 최대 `SaveIntervalSeconds`(5초)만큼 진행이 유실된다.
- **방법**: `ApplicationStopping`에서 (1) 신규 입장 거부(readiness를 먼저 false로), (2) 접속자에게 안내 후 저장, (3) writer lease 반납 순으로 처리한다. Gateway는 Field drain 신호를 받아 라우팅을 멈춘다.
- **완료 기준**: 부하 중에 Field를 정상 종료해도 캐릭터 위치·HP가 유실되지 않는다.

### O02 — 컨테이너화하고 배포 절차를 만든다

- **현재**: Dockerfile·docker-compose·k8s 매니페스트·배포 스크립트가 **전부 0건**. 실행은 개발 머신의 `dotnet <dll>` 직접 호출이고, 프로세스별 차이가 `Start-Servers.ps1`의 환경변수 override에 흩어져 있다. 게다가 **출력 경로 규칙이 서버마다 다르다** — `LoginServer/bin/Debug/`, `FieldServer/bin/Debug/net10.0/`, `BinDebug/Gateway/` 세 가지가 섞여 있다.
- **방법**: 출력 경로 규칙을 `Directory.Build.props`로 통일한다(Q04). 서버별 Dockerfile + `docker-compose.yml`(Redis·MySQL·Prometheus·Grafana·Jaeger 포함)을 만들어 **한 명령으로 전체 스택이 뜨게** 한다. 설정은 환경변수로만 주입한다(12-factor).
- **완료 기준**: `docker compose up`으로 전체 시스템이 뜨고 TestClient가 접속된다. Windows PowerShell 없이도 개발 가능해진다.

### O03 — 마이그레이션을 도구화한다

- **현재**: `SchemaVersion` 표와 5단계 SQL은 있지만 **버전 사다리가 `tools/DatabaseSetup/Program.cs:134-165`에 C# `if`문으로 하드코딩**돼 있다. 더 심각한 것은 **`database/migrations/mysql/*`와 `postgresql/*` 10개 파일에 실행 코드가 전혀 없다**는 점이다(`Program.cs:16`이 `sqlite` 경로 하드코딩). 게다가 플레이스홀더 문법이 달라(`$appliedAt` vs `@appliedAt`) SQLite 실행기로는 애초에 실행이 불가능하다. 버전 번호도 파일 간 충돌한다(002/003이 둘 다 v2). 롤백 SQL은 없다.
- **방법**: DbUp 또는 FluentMigrator를 도입해 3-provider 마이그레이션을 실제로 실행 가능하게 만든다. 버전 번호 충돌을 정리하고 각 마이그레이션에 롤백을 짝지운다.
- **완료 기준**: MySQL·PostgreSQL에도 마이그레이션이 실제로 적용되고 `Invoke-DB03Checks.ps1`이 이를 검증한다.
- **실제 구현(2026-09-10)**: 제안된 두 라이브러리 대신 `tools/DatabaseMigrator`에 자체 러너를 만들었다. DbUp에는 롤백이 없어 down 사다리를 별도 저널로 다시 만들어야 했고, FluentMigrator는 C# 마이그레이션을 전제해 `database/migrations/*.sql`과 3-provider 분리라는 기존 자산을 버려야 했다. 이미 있는 `SharedPersistence`의 dialect 추상화 위에 얹으니 러너가 200줄이었다. 논리 DB(account/master/game/log)마다 사다리를 나누고 `SchemaMigration` 저널에 SHA-256 체크섬을 남긴다. `database/schema/`와 `database/fixtures/`는 삭제했다 — 스키마 원본은 마이그레이션, 자료 원본은 `data/` 하나씩만 둔다.

### O04 — 백업·복구 절차를 만든다

- **현재**: `mysqldump`/`pg_dump`/`VACUUM INTO` 0건. DB03 하네스는 매 실행마다 DB를 drop/recreate한다.
- **방법**: 백업 스크립트와 **복구 훈련 절차**를 만든다. 실전 기준은 "백업이 있다"가 아니라 "복구해 봤다"이다. 특정 시점 복구(PITR)까지 다룬다.
- **완료 기준**: 백업 → 데이터 손상 → 복구 → 서비스 재개를 실제로 한 번 수행하고 소요 시간을 기록한다.

### O05 — 라이브 운영 도구를 만든다

- **현재**: 0건. GM 명령, 점검 모드, 공지, 제재 기능이 없다.
- **방법**: 실제 게임 운영에 반드시 있는 최소 세트를 만든다.
  - **점검 모드**: 로그인 차단 + 접속자 안내 후 순차 종료. 화이트리스트(개발자 계정)는 통과.
  - **공지**: 서버 전체/월드 브로드캐스트 패킷.
  - **GM 명령**: 캐릭터 조회, 아이템 지급, 위치 이동, 강제 접속 종료. **모든 GM 행위는 감사 로그로 남긴다.**
  - **제재**: 계정 정지(기간·사유), 로그인 시 차단 응답.
- **경계**: 웹 관리자 UI까지 만들지 않는다. 내부 HTTP API + 감사 로그까지만.
- **학습 포인트**: 운영 도구는 부가 기능이 아니라 서비스 요구사항이다. CS 문의 하나를 처리하려면 무엇이 필요한가.

### O06 — 게임 로그(BI) 파이프라인을 만든다

- **현재**: 0건. 게임 내 행동이 어디에도 축적되지 않는다.
- **방법**: **Log DB를 별도로 둔다**(Account/Master/Game과 분리). 적재 대상은 접속·종료, 레벨업, 아이템 획득·소모, 재화 변동, NPC 처치, 스킬 사용, 사망이다. 게임 루프를 막지 않도록 **비동기 배치 적재**한다(`Channel` + 백그라운드 flush, 유실 허용 여부를 명시적으로 결정).
- 로그로 답할 질문을 먼저 정한다: DAU, 레벨 구간별 이탈률, 재화 인플레이션, 스킬별 사용 빈도(밸런싱), 시간당 처치 수 이상치(S05).
- **경계**: BI 대시보드까지 만들지 않는다. 적재 + SQL 질의 예시까지.
- **실제 구현(2026-09-10)**: 적재 구조와 질의 예시는 `docs/game-log.md`에 정리했다. 사건 종류마다 표를 나누지 않고 `GameEvent` 한 장 + 숫자 세 칸으로 뒀다(질의가 대부분 "기간 × 종류"로 시작하므로).
- **학습 포인트**: 상용 게임에서 로그 DB는 게임 DB만큼 중요하다. 정산·CS·밸런싱·어뷰징 탐지가 전부 여기에 의존한다.

---

## 8. 6단계 상세 — MMO 콘텐츠 (C)

여기부터는 게임 기획에 따라 범위가 달라진다. 순서보다 **각각이 서버 구조에 주는 학습**이 중요하다.

### C01 — 채팅을 구현한다

전체/맵/귓속말부터. Field 간 전달이 필요하므로 **Redis Pub/Sub로 서버 간 메시지 버스**를 처음 도입하게 된다 — 이것이 이 태스크의 진짜 학습 포인트다. rate limit과 금칙어 필터를 포함한다. (PacketId 1600번대)

### C02 — 파티를 구현한다

초대·수락·탈퇴·해산, 파티원 위치 공유, 경험치 분배. **여러 Field에 흩어진 멤버의 상태를 어디가 소유하는가**가 핵심 설계 문제다. (1700번대)

### C03 — 친구·길드를 구현한다

접속 상태 표시(Redis), 길드 가입·탈퇴·권한. 재시작 후 복원이 완료 기준이다.

### C04 — 상점·우편·거래를 구현한다

`Item.Price`와 `Character.Gold` 컬럼은 이미 있으나 사용처가 없다. **거래는 아이템 복사 버그의 온상**이므로 2단계 확인 + 단일 트랜잭션 + 멱등 처리가 필수다. 우편은 오프라인 유저에게 보상을 주는 표준 수단이다.

### C05 — 퀘스트를 구현한다

수락·진행도·완료·보상. 진행도 갱신 빈도가 높으므로 **매번 DB에 쓸 것인가, 메모리에 두고 주기 저장할 것인가**의 트레이드오프를 다룬다.

### C06 — 랭킹을 구현한다

Redis Sorted Set으로 레벨·처치 수 랭킹. **주기적 스냅샷과 실시간 순위의 차이**, 동점 처리, 대규모 랭킹의 페이징을 다룬다.

### C07 — 기획 데이터 파이프라인을 만든다

- **현재**: 맵이 **C# 코드로 하드코딩**돼 있고(`SharedWorld/MapCatalog.cs:8-12`의 static 딕셔너리), 밸런스 수치도 대부분 상수다(G01). 스킬만 DB 기반이다.
- **방법**: 실제 게임 회사의 방식을 따른다 — 기획자가 **엑셀/CSV로 데이터를 작성** → 검증 도구가 스키마·참조 무결성 검사 → 서버가 읽는 형식(JSON/DB)으로 변환 → 서버 반영. 맵 데이터도 코드에서 파일로 뺀다.
- **경계**: 전용 에디터를 만들지 않는다. CSV → 검증 → DB 적재 도구까지.
- **학습 포인트**: 프로그래머 재배포 없이 기획자가 밸런싱하는 구조. 상용 게임 개발 속도의 핵심이다.

---

## 9. 7단계 상세 — 심화 (X)

**7단계는 끝났다.** 아래는 각 태스크가 무엇을 풀려 했고 실제로 무엇을 했는지다.
구현 결과와 트레이드오프는 [확장](scale-out.md)에 있다.

### X01 — 채널과 인스턴스 던전 — 완료

**풀려던 제약**: 같은 맵의 여러 인스턴스. `FieldRouteTable`이 `MapId → 인스턴스` 1:1 딕셔너리라 같은 맵에 2개를 띄우면 라우트 검증에서 거부됐다.

**한 것**: 라우트 열쇠를 `(MapId, ChannelId)`로 바꿨다. 채널과 인스턴스 던전을 서로 다른 장치로 만들지 않았다 —
둘은 "같은 맵의 다른 사본"이고 다른 것은 **누가 사본을 고르는가**뿐이다. 맵 자료의 `instanced` 플래그가 그것을 가른다.
인스턴스 자리는 Redis가 파티 단위로 배정하고 TTL로 반납한다.

### X02 — 서비스 디스커버리와 동적 라우팅 — 완료

**풀려던 제약**: 모든 주소가 appsettings 하드코딩. Field를 한 대 더 붙이려면 Gateway를 다시 띄워야 했다.

**한 것**: Redis 등록소(`SharedDiscovery`)를 만들고 Field·DBWorker·NPC가 자기 주소를 올린다.
Gateway는 3초마다 읽어 라우트 표를 갈아 끼우고 링크를 새로 띄우거나 거둔다. `Gateway:FieldRoutes` 설정은 없앴다.
NPC 임대는 `NpcMapLease(MapId PK)`로 바꿔 월드당 1대 제약을 풀었다.

**의도한 절충**: DBWorker 주소는 **기동할 때 한 번만** 조회한다. 샤드의 주인이라 자리를 옮기는 것이 애초에 무중단 동작이 아니다.

### X03 — DB 확장 — 완료

**한 것**: 실제 질의에서 나온 색인 4개(migration 0008), 캐릭터 생성의 SQL 문 약 65 → 11(여러 줄 INSERT + 키 일괄 조회),
`OpenReadAsync`와 `ReadReplicas`(Master DB 읽기만 복제본으로), `MaxPoolSize`.

**하지 않은 것**: 캐릭터 단위 샤딩. 거래·파티 보상이 두 캐릭터를 한 트랜잭션에서 바꾸므로 샤드를 넘는 순간
분산 트랜잭션이 필요해진다. 이유는 [상용과의 차이](production-gap.md) 3절에 적었다.

### X04 — 할당 최적화와 프로파일링 — 완료

**한 것**: `tests/Benchmarks`(BenchmarkDotNet)를 만들고 고치기 전 구현을 나란히 남겨 비교했다.
식별자 치환은 103,883ns/275,328B → 76ns/24B, 서버 간 링크 프레임은 63.9ns/424B → 31.1ns/0B.

**하지 않은 것**: 시야 패킷 버퍼의 풀링. 빌린 배열은 요청 길이보다 커서 `byte[]` 필드로 직렬화하면 남는 부분까지 링크로 나간다.
이유는 [겪은 실패](lessons-learned.md) 8절에 적었다.

### X05 — 접속 대기열과 클라이언트 강제 업데이트 — 완료

**한 것**: `ClientAccess:WorldCapacity` 정원과 Redis Lua 한 번으로 끝나는 FIFO 대기열(순번 유지, 심장 박동 30초),
`ClientAccess:MinimumClientVersion` 빌드 버전 검사와 업데이트 주소 안내.
빌드 버전은 프로토콜 버전(S04)과 **다른 검사**다 — 그쪽은 패킷 배치, 이쪽은 콘텐츠다.

---

## 10. 학습 문서 상세 (W)

이 프로젝트의 목적이 학습이므로 **문서는 부산물이 아니라 산출물**이다. `docs/skill-system.md`가 좋은 형식의 예시다 — 데이터 모델 + 흐름 다이어그램 + 클래스 구조 + 확장 방법 + 알려진 한계.

| ID | 문서 | 내용 | 선행 |
| --- | --- | --- | --- |
| W01 | `docs/performance-baseline.md` | 부하 측정 기준선과 단계별 결과, 병목 분석 | Q03 |
| W02 | `docs/observability.md` | 로그·메트릭·추적 규약, 대시보드 읽는 법, 장애 시 확인 순서 | M01~M04 |
| W03 | `docs/combat-system.md` | 전투·성장 데이터 모델과 계산 흐름 (skill-system.md 형식) | G01~G06 |
| W04 | `docs/aoi-implementation.md` | AOI 구현 결과와 측정된 개선폭. `architecture.md`의 설계와 실제 구현의 차이 | N01~N03 |
| W05 | `docs/network-protocol.md` | 패킷 헤더·버저닝 규약·호환성 규칙·패킷 ID 할당표 | S04 |
| W06 | `docs/security.md` | 인증 흐름, 해시 정책, 신뢰 경계, 위협 모델 | S01~S05 |
| W07 | `docs/operations-runbook.md` | 배포·롤백·장애 대응·백업 복구 절차. **실제로 수행한 기록 포함** | O01~O05 |
| W08 | `docs/data-pipeline.md` | 기획 데이터 작성 → 검증 → 반영 절차 | C07 |
| (추가) | `docs/game-log.md` | 게임 로그 적재 구조와 BI 질의 예시. O06의 경계가 요구한 산출물이라 W 번호를 새로 만들지 않고 O06과 함께 뒀다 | O06 |
| (추가) | `docs/scale-out.md` | 채널·인스턴스, 서비스 디스커버리, DB 확장, 할당 측정, 대기열의 결과와 트레이드오프. 7단계에도 같은 이유로 산출물 문서를 뒀다 | X01~X05 |
| W09 | `docs/lessons-learned.md` | **각 단계에서 겪은 실패와 그 원인.** 학습 프로젝트에서 가장 가치 있는 문서 | 상시 |
| W10 | `docs/production-gap.md` | 상용 서버와 여전히 다른 점 정리. 무엇을 의도적으로 안 했는지와 그 이유 | 최종 |

문서 작성 규칙:

- **왜 그렇게 했는지(트레이드오프)를 반드시 남긴다.** 무엇을 했는지만 적으면 코드를 읽으면 된다.
- 측정한 수치는 조건(하드웨어·동접·설정)과 함께 적는다.
- 상용 서버라면 다르게 했을 부분은 그렇게 명시한다.

---

## 11. 권장 진행 순서

```
0단계 F01~F07  ─┐ 잠복 결함 제거 (작고 빠름, 먼저 끝낸다)
                │
1단계 Q01,Q02   ─┤ 테스트 기반
     M01,M03    ─┤ 로그·헬스체크
     Q03,M02    ─┤ 부하 클라이언트 + 메트릭 → W01 기준선 기록  ★여기가 분기점
     Q04,M04    ─┘ CI·추적
                │
2단계 G01~G06   ─┐ 게임 루프 완성 (전투→보상→성장)
                │
3단계 N01~N03   ─┤ AOI·delta·직렬화 → 개선폭을 W01 기준선과 비교  ★핵심 학습
     N04~N07    ─┘ 대역폭·재접속·예측·부하 목표
                │
4단계 S01~S05   ─  보안
5단계 O01~O06   ─  운영·배포·로그
6단계 C01~C07   ─  콘텐츠
7단계 X01~X05   ─  심화
```

**분기점의 의미**: Q03(부하 클라이언트)과 M02(메트릭)를 먼저 끝내면, 그 뒤의 모든 작업이 "숫자로 확인되는 학습"이 된다. 이것을 건너뛰면 AOI를 구현해도 무엇이 얼마나 좋아졌는지 알 수 없다. **상용 서버 팀과 취미 프로젝트의 실질적 차이가 여기다.**

우선순위를 하나만 고른다면 순서는 이렇다.

1. **F01, F02** — 잠복 장애 2개. 30분이면 끝난다.
2. **Q03 + M02** — 측정 수단. 이 로드맵 전체의 전제 조건이다.
3. **N01~N03** — 현재 구조의 명확한 한계(O(N²) 스냅샷, 32명 상한)를 실제로 돌파한다.
4. **G01~G05** — 게임이 게임이 된다.

## 12. 다음 세션 시작점

**이 로드맵의 61개 태스크가 전부 끝났다.** 0~7단계(F, Q, M, G, N, S, O, C, X)와 학습 문서 W01~W10이 완료다.
그 뒤를 이은 [상용과의 차이](production-gap.md)의 **P01~P17도 전부 끝났다.**

```
A. 서비스 전에 반드시  P01 클라이언트 구간 암호화 ★ / P02 내부 키 쌍별 분리·회전 / P03 Gateway 무중단 교체
B. 운영 견고성        P04 등록소 단일 의존 / P05 읽기 복제 실구성 / P06 영수증 보관 정책
                     P07 PITR 백업 / P08 무중단 스키마 변경 / P09 봇 1,000명·20분 부하 측정
C. 운영 기능          P10 자동 증설 판단 / P11 치팅 조치 경로 / P12 고객 지원 도구
D. 7단계 잔여         P13 인스턴스 자리 즉시 반납 / P14 게임 안 채널 변경 / P15 시야 버퍼 풀링 / P16 대기열 푸시
E. 다음 규모의 벽      P17 캐릭터 단위 샤딩 — 범위만 정했다
```

P09가 **X01 덕에 비로소 가능해진 측정**이었다 — 채널이 없던 때는 1,000명을 한 Field 에 몰아넣는 수밖에 없었고
그것은 `MaxCharactersCeiling`(500)을 넘는다. 실제로 재 보니 채널로 나누는 것이 통했고
(1,000명이 200명일 때와 같은 지연), 대신 **Field 안의 DB 작업 큐**라는 새 병목이 나왔다.
숫자와 고칠 방법은 [성능 기준선](performance-baseline.md) 9절에 있다.

**그래서 다음에 할 일은 셋 중 하나다.**

1. **P09가 찾은 병목을 고친다.** 저장을 흩고, 입장을 저장과 다른 줄에 세운다. 가장 작고 근거가 분명하다.
2. **캐릭터 단위 샤딩에 착수한다.** 범위는 [캐릭터 단위 샤딩](character-sharding-scope.md)에 정해 두었다.
   착수해도 되는지 판정하는 한 줄이 그 문서 6절에 있다.
3. **아무것도 하지 않는다.** [상용과의 차이](production-gap.md) 7절이 왜 그래도 서비스하지 않는지를 적어 두었고,
   남은 것들은 대부분 코드가 아니라 인프라와 운영이다.

컨테이너·Docker 는 **태스크가 아니다.** 쓰지 않기로 했고,
그 판단은 같은 문서의 "태스크로 두지 않은 것"에 이유와 함께 적혀 있다.

작업 규칙은 그대로다 — 태스크를 완료하면 그 목록의 체크박스, `working_log.md`, 관련 문서를 같은 변경에서 갱신한다.

# 부록 A. 용어집

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 책(4~36장)에 나온 핵심 용어를 가나다 순, 이어서 알파벳 순으로 모았다. 정의는 각 장의 "새로 나오는 말" 표와 본문에서 가져오되 이 저장소의 상징(타입·키·파일)을 붙였고, 장에서 정정된 정의를 반영했다. 저장소의 옛 `docs/glossary.md`를 그대로 베끼지 않았다.

## A.1 읽는 법

- **정의**는 한 줄이다. **상징**은 그 말이 코드·설정·저장소에서 가리키는 이름이다. 상징은 모두 소스에서 찾아 확인했다(아래 검증 참고).
- **처음 설명하는 곳**은 그 말의 정의가 처음 풀리는 절로, 각 장의 "새로 나오는 말" 표가 있는 절이다. 이름 자체는 그보다 앞 장의 코드 인용에 먼저 나올 수 있다(예: `RouteEpoch`는 4장 4.3.9의 전달 프레임에 먼저 보인다). 2장·3장에서 처음 나오는 개념은 장 파일로만 링크한다. **더 읽기**는 깊게 다루는 장이다.
- **오해하기 쉬운 점**은 같은 말이 장마다 다르게 쓰였거나, 장이 옛 문서·주석의 서술을 바로잡은 경우를 적는다.

### 장에서 정정된 정의 (용어집이 따르는 쪽)

| 용어 | 옛 서술 | 이 책이 따르는 정의 | 근거 |
| --- | --- | --- | --- |
| route epoch | 새 라우트를 덮지 못하게 하는 세대 | 입장·전이마다 Gateway가 올리는 번호. 같음/다름으로만 비교해 어긋난 패킷을 버린다 | [27장 27.3.10](../part6-concurrency/ch27-single-writer-lease-epoch.md#27310-다른-종류의-임대와-세대), [31장 31.2.2](../part7-operations/ch31-scale-out.md#3122-새로-나오는-말) |
| 게임 루프의 스레드 | "단일 스레드" | "상호 배제된 직렬 실행". 틱마다 풀 스레드가 바뀔 수 있다 | [24장 24.2.2](../part6-concurrency/ch24-thread-model.md#2422-새로-나오는-말) |
| NPCServer의 lease | 월드 lease | 맵 lease(`NpcMapLease`, 맵마다 한 행). Field와 NPCServer는 직접 통신하지 않는다 | [17장 17.2.2](../part4-field/ch17-npc.md#1722-새로-나오는-말) |
| admission | 예약·확정 | 한 캐릭터가 Field의 자리를 차지하는 절차와 그 기록. Field에 예약 단계는 없다 | [10장 10.2.2](../part3-entry/ch10-gateway-field-entry.md#1022-새로-나오는-말) |
| SnapshotVersion | AOI 수신자가 마지막으로 본 변경 버전 | 위치를 뺀 상태가 바뀔 때 오르는 번호. DB의 `StateVersion`과 다르다 | [13장 13.2.2](../part4-field/ch13-player-world-model.md#1322-새로-나오는-말), [16장 16.2.3](../part4-field/ch16-aoi.md#1623-새로-나오는-말) |
| 영수증 키 | `(종류, RequestId)` | 기본키는 `RequestId` 하나 | [21장 21.2.4](../part5-content/ch21-items-shop.md#2124-새로-나오는-말), [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말) |
| 엔티티 변경 종류 | `EntityChangeKind` | 저장소에 그런 타입이 없다. `EntityEnter`·`EntityDelta`·`EntityLeave` 세 패킷이다 | [16장 16.2.3](../part4-field/ch16-aoi.md#1623-새로-나오는-말) |

## A.2 찾아보기 (114개)

**ㄱ** — [갱신 손실(lost update)](#갱신-손실lost-update) · [게임 루프](#게임-루프) · [격리 수준](#격리-수준) · [계약 검사](#계약-검사) · [고수위·저수위(watermark)](#고수위저수위watermark) · [공개 패킷 / 내부 패킷](#공개-패킷--내부-패킷) · [교착(deadlock)](#교착deadlock) · [구조화 로그](#구조화-로그) · [긴급 저장](#긴급-저장)

**ㄴ** — [낙관적 잠금 / 비관적 잠금](#낙관적-잠금--비관적-잠금) · [논리 DB / 방언(dialect)](#논리-db--방언dialect)

**ㄷ** — [대기 입력(pending input)](#대기-입력pending-input)

**ㄹ** — [레인(lane)](#레인lane) · [루프 안 / 루프 밖](#루프-안--루프-밖)

**ㅁ** — [마샬링(marshaling)](#마샬링marshaling) · [맵 lease](#맵-lease) · [메일박스 / 액터](#메일박스--액터) · [멱등 키](#멱등-키) · [멱등(idempotent)](#멱등idempotent)

**ㅂ** — [배압(backpressure)](#배압backpressure) · [변이(mutation) 실험](#변이mutation-실험) · [보정(reconciliation) / 보간(interpolation)](#보정reconciliation--보간interpolation) · [봉인 레코드(sealed record)](#봉인-레코드sealed-record) · [불변식(invariant)](#불변식invariant)

**ㅅ** — [사가 / 2PC / 아웃박스 / 재화 원장](#사가--2pc--아웃박스--재화-원장) · [상관 ID(CorrelationId)](#상관-idcorrelationid) · [상호 배제된 직렬 실행](#상호-배제된-직렬-실행) · [샤드(shard)](#샤드shard) · [서버 권위](#서버-권위) · [서비스 등록소 / 심장 박동](#서비스-등록소--심장-박동) · [세션(session)](#세션session) · [섹터(sector)](#섹터sector) · [소프트 삭제](#소프트-삭제) · [소프트 한도](#소프트-한도) · [손교환(handshake)](#손교환handshake) · [수신 필터 / 프레이밍](#수신-필터--프레이밍) · [스냅샷 버전(SnapshotVersion)](#스냅샷-버전snapshotversion) · [시야 집합 / 시야](#시야-집합--시야) · [신뢰 경계](#신뢰-경계) · [쌍별 키](#쌍별-키)

**ㅇ** — [양자화](#양자화) · [엔티티(entity)](#엔티티entity) · [연속 실행(continuation)](#연속-실행continuation) · [영수증(OperationReceipt)](#영수증operationreceipt) · [예약(reservation)](#예약reservation) · [예측(prediction)](#예측prediction) · [요청 지문(PayloadHash)](#요청-지문payloadhash) · [유령 세션(ghost session)](#유령-세션ghost-session) · [인계(handover)](#인계handover) · [인스턴스 맵](#인스턴스-맵) · [입력 순번(Sequence)](#입력-순번sequence) · [입장(admission)](#입장admission)

**ㅈ** — [재개 토큰(ResumeToken)](#재개-토큰resumetoken) · [전용 스레드](#전용-스레드) · [전이(transfer)](#전이transfer) · [점유율(occupancy)](#점유율occupancy) · [정원](#정원) · [종단 검사](#종단-검사) · [종료 시한(ShutdownTimeout)](#종료-시한shutdowntimeout) · [지문(thumbprint)과 고정(pinning)](#지문thumbprint과-고정pinning) · [직렬화](#직렬화)

**ㅊ** — [참조 무결성](#참조-무결성) · [채널(channel)](#채널channel) · [처치자](#처치자)

**ㅋ** — [쿨다운](#쿨다운)

**ㅌ** — [타일 / 통행 격자](#타일--통행-격자) · [터널링(tunneling)](#터널링tunneling) · [토큰 버킷](#토큰-버킷) · [트랜잭션](#트랜잭션) · [티켓(EnterFieldToken)](#티켓enterfieldtoken) · [틱(tick) / 고정 틱 / 틱 예산](#틱tick--고정-틱--틱-예산)

**ㅍ** — [펜싱(fencing)](#펜싱fencing) · [프로토콜 버전](#프로토콜-버전)

**ㅎ** — [핫 리로드](#핫-리로드) · [협력적 취소(CancellationToken)](#협력적-취소cancellationtoken) · [호스티드 서비스 / composition root](#호스티드-서비스--composition-root) · [확장 / 축소 마이그레이션(expand / contract)](#확장--축소-마이그레이션expand--contract) · [활성 맵(ActiveMapIds)](#활성-맵activemapids)

**A** — [account lease(계정 lease)](#account-lease계정-lease) · [admission](#admission) · [AEAD / nonce / 태그](#aead--nonce--태그) · [AOI(관심 영역)](#aoi관심-영역)

**C** — [check-then-act / 끼어들기(interleaving)](#check-then-act--끼어들기interleaving)

**D** — [dirty 플래그](#dirty-플래그) · [drain](#drain)

**E** — [Enter / Delta / Leave](#enter--delta--leave) · [epoch / OwnerEpoch](#epoch--ownerepoch)

**F** — [Fallback](#fallback) · [FOR UPDATE](#for-update)

**G** — [Game DB / Master DB](#game-db--master-db) · [generation](#generation)

**H** — [head-of-line blocking](#head-of-line-blocking)

**L** — [lease](#lease) · [liveness / readiness](#liveness--readiness) · [Lua 스크립트(EVAL)](#lua-스크립트eval)

**M** — [MapDataVersion](#mapdataversion) · [MemoryPack](#memorypack) · [Meter / 라벨 / 카디널리티](#meter--라벨--카디널리티)

**N** — [NPC](#npc) · [NpcType / NpcSpawn / NpcState](#npctype--npcspawn--npcstate)

**P** — [pending / active](#pending--active) · [PITR(시점 복구)](#pitr시점-복구) · [prepare / commit / activate](#prepare--commit--activate) · [Pub/Sub](#pubsub)

**R** — [route epoch / RouteEpoch](#route-epoch--routeepoch) · [RPO / RTO](#rpo--rto) · [RTT / 지터](#rtt--지터)

**S** — [SLO](#slo) · [StateVersion](#stateversion)

**T** — [Task / 관측(observe)](#task--관측observe) · [TTL(time to live)](#ttltime-to-live)

**U** — [UPSERT](#upsert)

**W** — [write-behind](#write-behind) · [writer lease](#writer-lease)

## A.3 용어

### ㄱ

#### 갱신 손실(lost update)

- **정의**: 둘이 같은 값을 읽고 각자 고쳐 쓰면 나중에 쓴 쪽이 앞선 쪽의 결과를 지우는 것이다.
- **상징**: `StateVersion`, 영수증, `FOR UPDATE`
- **처음 설명하는 곳**: [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말) · 더 읽기: [29장 29.2.3](../part6-concurrency/ch29-concurrency-bugs.md#2923-새로-나오는-말)
- **오해하기 쉬운 점**: 파티 `Join`의 갱신 손실처럼 Redis 쪽에서도 생긴다. DB 트랜잭션만의 문제가 아니다(22장·29장). 파티는 지금 읽은 본문과 현재 본문이 같을 때만 쓰는 비교 후 쓰기(Lua)와 재시도로 막는다(9장 9.3.7).

#### 게임 루프

- **정의**: 틱마다 명령 큐를 비우고 월드를 한 번 갱신하는 반복이다. 이 서버에서는 `FieldRuntime.ExecuteAsync`가 돈다.
- **상징**: `FieldRuntime.ExecuteAsync`, `FieldWorld.Tick`
- **처음 설명하는 곳**: [12장 12.2.2](../part4-field/ch12-tick-loop.md#1222-새로-나오는-말) · 더 읽기: [24장 24.2.2](../part6-concurrency/ch24-thread-model.md#2422-새로-나오는-말)
- **오해하기 쉬운 점**: "전용 루프 스레드"가 있는 것이 아니다. `PeriodicTimer` 틱마다 풀 스레드에서 `RunTick`이 직렬로 돈다. 12장은 이것을 "단일 스레드"라고 썼으나 24장이 "상호 배제된 직렬 실행"으로 바로잡았다.

#### 격리 수준

- **정의**: 동시에 도는 트랜잭션이 서로 얼마나 보이는가의 약속이다(READ COMMITTED·REPEATABLE READ·SERIALIZABLE).
- **상징**: 이 저장소는 SERIALIZABLE
- **처음 설명하는 곳**: [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말)
- **오해하기 쉬운 점**: 보상·거래·장비·버리기는 SERIALIZABLE 하나에 기대고 있어 READ COMMITTED로 낮추면 조용히 깨진다(28장).

#### 계약 검사

- **정의**: 같은 요구를 여러 구현(DB 엔진 셋)에 똑같이 던져 모두 지키는지 보는 검사이다.
- **상징**: `DatabaseContractVerification`
- **처음 설명하는 곳**: [35장 35.2.5](../part7-operations/ch35-testing.md#3525-새로-나오는-말) · 더 읽기: [35장 35.3.8](../part7-operations/ch35-testing.md#3538-db-계약-검사-세-엔진에-같은-질문)
- **오해하기 쉬운 점**: 단위 테스트가 아니라 별도 실행 파일(`ImplementationChecks`)이 돌린다. `Run-Checks.ps1`을 안 돌리면 실행되지 않는다.

#### 고수위·저수위(watermark)

- **정의**: 증설을 시작하는 점유율(0.8)과 감축을 시작하는 점유율(0.25)이다. 둘을 벌려 두어 경계에서 흔들리지 않게 한다.
- **상징**: `ScalingPolicy`, `Scaling:HighWatermark`
- **처음 설명하는 곳**: [31장 31.2.2](../part7-operations/ch31-scale-out.md#3122-새로-나오는-말)
- **오해하기 쉬운 점**: 판단만 하고 실행은 하지 않는다. 실제로 프로세스를 띄우고 내리는 오케스트레이터는 로컬 스크립트뿐이다.

#### 공개 패킷 / 내부 패킷

- **정의**: 공개 패킷은 클라이언트가 보내거나 받는 패킷(번호는 `enum PacketId`)이고, 내부 패킷은 서버끼리 또는 한 프로세스 안에서만 쓰는 패킷이다.
- **상징**: `PacketId`, `InternalFieldPacketId`, `InternalPacketId`
- **처음 설명하는 곳**: [4장 4.2.3](../part2-network/ch04-packets.md#423-새로-나오는-말) · 더 읽기: [4장 4.3.3](../part2-network/ch04-packets.md#433-패킷-id-대역-번호만-보고-누구의-것인지-안다), [4장 4.3.9](../part2-network/ch04-packets.md#439-공개-패킷과-내부-패킷-field가-만든-바이트가-클라이언트에-닿기까지)
- **오해하기 쉬운 점**: "공개"는 누구나 볼 수 있다는 뜻이 아니다. 클라이언트 구간에서 쓰는 패킷이라는 뜻이고 암호화를 켜면 봉인된다. 내부 번호 8000 이상이 네트워크에서 오면 세션을 끊는다.

#### 교착(deadlock)

- **정의**: 서로가 쥔 잠금을 기다려 영원히 못 가는 상태이다. DB가 한쪽을 희생시켜 푼다.
- **상징**: MySQL 오류 1213, PostgreSQL `40001`
- **처음 설명하는 곳**: [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말)
- **오해하기 쉬운 점**: 거래 정산은 (고치기 전) 코드에서 매번 교착이 난다는 것이 28장의 실험이었고, 지금은 오름차순 `FOR UPDATE`로 줄을 세운다. 재시도가 오류 종류를 가리지 않아 영구 오류도 3번 시도하는 점은 그대로다.

#### 구조화 로그

- **정의**: 메시지에 속성(키와 값)을 붙여 남기는 로그이다. 문자열을 이어 붙이지 않고 템플릿과 값을 분리한다.
- **상징**: Serilog, `AccountId={AccountId}`
- **처음 설명하는 곳**: [32장 32.2.3](../part7-operations/ch32-observability.md#3223-새로-나오는-말)

#### 긴급 저장

- **정의**: 주기 저장(5초)을 기다리지 않고 사건 직후 곧바로 하는 저장이다. 사망·부활에 쓴다.
- **상징**: `PlayerState.RequestUrgentSave`
- **처음 설명하는 곳**: [19장 19.2.2](../part5-content/ch19-combat-growth.md#1922-새로-나오는-말)

### ㄴ

#### 낙관적 잠금 / 비관적 잠금

- **정의**: 충돌이 드물다고 보고 쓸 때 버전 조건으로 검사하는 방식과, 충돌이 잦다고 보고 읽을 때 잠그는 방식이다.
- **상징**: `StateVersion` 조건부 `UPDATE` / `FOR UPDATE`
- **처음 설명하는 곳**: [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말) · 더 읽기: [27장 27.2.4](../part6-concurrency/ch27-single-writer-lease-epoch.md#2724-새로-나오는-말)
- **오해하기 쉬운 점**: `StateVersion`은 낙관적 방식이다. 상점은 `FOR UPDATE`로 비관적 방식을 쓴다.

#### 논리 DB / 방언(dialect)

- **정의**: 코드가 쓰는 DB 이름(Account·Master·Game·Log)과, 엔진마다 다른 부분(따옴표, 시각 함수, 오류 번호, 트랜잭션 시작)을 한 인터페이스 뒤에 모은 것이다.
- **상징**: `IDatabaseDialect`, `RelationalDatabaseOptions.Connections`
- **처음 설명하는 곳**: [30장 30.2.4](../part7-operations/ch30-db-layer-migration.md#3024-새로-나오는-말)
- **오해하기 쉬운 점**: SQLite·MySQL·PostgreSQL 세 엔진을 지원하지만 PostgreSQL에서 퀘스트 완료가 전부 실패하는 결함 후보가 28장에서 재현됐다.

### ㄷ

#### 대기 입력(pending input)

- **정의**: 클라이언트가 보냈지만 서버가 반영했다고 아직 알려 주지 않은 이동 입력의 목록이다.
- **상징**: `FieldScene._pendingInputs`
- **처음 설명하는 곳**: [15장 15.2.2](../part4-field/ch15-client-prediction.md#1522-새로-나오는-말)
- **오해하기 쉬운 점**: 16장의 `pending`(Gateway가 아직 가져가지 않은 패킷 수)이나 10장의 pending(입장 결과를 기다리는 기록)과 다른 말이다.

### ㄹ

#### 레인(lane)

- **정의**: 성격이 다른 일감을 나눠 세운 줄이다. Field의 DB 호출은 Admission·Save·Content 세 레인으로 나뉜다.
- **상징**: `DbLane`
- **처음 설명하는 곳**: [26장 26.2.2](../part6-concurrency/ch26-actor-queue-backpressure.md#2622-새로-나오는-말) · 더 읽기: [12장 12.2.2](../part4-field/ch12-tick-loop.md#1222-새로-나오는-말)
- **오해하기 쉬운 점**: 일부 문서는 레인 이름을 urgent/save/content로 적었으나 코드는 Admission/Save/Content다.

#### 루프 안 / 루프 밖

- **정의**: `RunTick`과 그 안에서 실행되는 명령 람다의 안쪽을 "루프 안", 그 밖의 모든 코드(수신 연속 실행, HTTP 요청, DB 레인 소비자, `await` 뒤 코드)를 "루프 밖"이라 부른다.
- **상징**: `FieldRuntime.OnLoopAsync`
- **처음 설명하는 곳**: [24장 24.2.2](../part6-concurrency/ch24-thread-model.md#2422-새로-나오는-말) · 더 읽기: [13장](../part4-field/ch13-player-world-model.md)
- **오해하기 쉬운 점**: 12장·13장의 "루프 스레드에서"는 24장의 어휘 규칙에 따라 "루프 안에서"로 읽는다.

### ㅁ

#### 마샬링(marshaling)

- **정의**: 다른 스레드의 일을 정해진 곳(여기서는 게임 루프)으로 옮겨 실행시키는 것이다. 이 저장소에서는 큐에 람다를 넣는 것이다.
- **상징**: `FieldRuntime.OnLoopAsync`, `_commands`
- **처음 설명하는 곳**: [24장 24.2.2](../part6-concurrency/ch24-thread-model.md#2422-새로-나오는-말) · 더 읽기: [12장 12.2.2](../part4-field/ch12-tick-loop.md#1222-새로-나오는-말)

#### 맵 lease

- **정의**: "이 맵의 NPC는 지금 이 NPCServer가 맡는다"는 시한부 표시이다. 맵마다 한 행이다.
- **상징**: Game DB `NpcMapLease`, `OwnerEpoch`
- **처음 설명하는 곳**: [17장 17.2.2](../part4-field/ch17-npc.md#1722-새로-나오는-말) · 더 읽기: [27장 27.2.4](../part6-concurrency/ch27-single-writer-lease-epoch.md#2724-새로-나오는-말)
- **오해하기 쉬운 점**: "월드 lease"라고 불러서는 안 된다. 예전 `NpcWorldLease`(월드에 행 하나)는 마이그레이션 0009가 `NpcMapLease`로 바꿨다. 일부 문서·주석에 낡은 표현이 남아 있다(17장).

#### 메일박스 / 액터

- **정의**: 상태를 가진 하나의 실행 주체와 그에게 오는 메시지 큐이다. `_commands`가 Field의 메일박스다.
- **상징**: `_commands`, 샤드 큐, DB 레인
- **처음 설명하는 곳**: [24장 24.2.2](../part6-concurrency/ch24-thread-model.md#2422-새로-나오는-말), [26장 26.2.2](../part6-concurrency/ch26-actor-queue-backpressure.md#2622-새로-나오는-말)
- **오해하기 쉬운 점**: 이 저장소는 액터 프레임워크를 쓰지 않는다. 큐와 직렬 실행으로 같은 성질을 손으로 만든 것이다.

#### 멱등 키

- **정의**: 같은 명령을 다시 보내도 효과가 한 번이게 묶는 식별자이다. 이 저장소에서는 32자리 `RequestId`·`CommandId`다.
- **상징**: `RequestId`, `CommandId`
- **처음 설명하는 곳**: [8장 8.2.2](../part3-entry/ch08-world-character.md#822-새로-나오는-말) · 더 읽기: [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말), [21장 21.2.4](../part5-content/ch21-items-shop.md#2124-새로-나오는-말)
- **오해하기 쉬운 점**: 보상 요청의 멱등 키는 처치자·`OwnerEpoch`를 포함한 5요소다. 일부 문서의 3요소 설명은 옛것이다(19장).

#### 멱등(idempotent)

- **정의**: 같은 요청을 몇 번 보내도 효과가 한 번과 같은 성질이다.
- **상징**: `RequestId`, `CommandId`, `OperationReceipt`
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말), [8장 8.2.2](../part3-entry/ch08-world-character.md#822-새로-나오는-말)
- **오해하기 쉬운 점**: 재시도해도 안전하다는 뜻이지 실패하지 않는다는 뜻이 아니다. 새 `RequestId`로 재시도하면 멱등이 아니라 새 요청이다(응답 유실 뒤 이중 구매 위험, 21장).

### ㅂ

#### 배압(backpressure)

- **정의**: 일감이 처리 속도보다 빨리 들어올 때 큐 상한과 거절·폐기·건너뜀으로 들어오는 속도를 조절하는 것이다.
- **상징**: `MaxPendingCommands`(8,192), `PacketQueueSoftLimit`
- **처음 설명하는 곳**: [26장 26.2.2](../part6-concurrency/ch26-actor-queue-backpressure.md#2622-새로-나오는-말)
- **오해하기 쉬운 점**: 상한 큐라도 소프트 한도는 동시에 들어오면 조금 넘을 수 있고, 숨은 큐(링크 송신 세마포어)는 상한이 없다(26장).

#### 변이(mutation) 실험

- **정의**: 코드를 일부러 한 곳 틀리게 고쳐서 테스트가 빨개지는지 보는 실험이다. 안 빨개지면 그 줄을 지키는 테스트가 없다.
- **상징**: (방법론)
- **처음 설명하는 곳**: [35장 35.2.5](../part7-operations/ch35-testing.md#3525-새로-나오는-말) · 더 읽기: [35장 35.9](../part7-operations/ch35-testing.md#359-직접-해-보기)

#### 보정(reconciliation) / 보간(interpolation)

- **정의**: 보정은 서버의 확정 값으로 예측을 바로잡는 것(되돌리고 남은 입력을 다시 적용)이고, 보간은 남의 캐릭터를 받은 위치들 사이를 부드럽게 이어 그리는 것이다.
- **상징**: `FieldScene.Reconcile`, `ReconcileToleranceSquared`(2픽셀), `OnlineVision.Interpolate`
- **처음 설명하는 곳**: [15장 15.2.2](../part4-field/ch15-client-prediction.md#1522-새로-나오는-말)
- **오해하기 쉬운 점**: 허용 오차(2픽셀) 안의 차이는 고치지 않는다. 보간은 클라이언트 화면 처리이고 서버가 보내는 위치 자체는 바꾸지 않는다.

#### 봉인 레코드(sealed record)

- **정의**: 프레임 하나를 AES-GCM으로 암호화해 겉 헤더와 태그를 붙인 것이다. 번호 1999 `SecureFrame`으로 나간다.
- **상징**: `SecureFrame`, `ClientLinkCipher`
- **처음 설명하는 곳**: [5장 5.2.7](../part2-network/ch05-connection-crypto.md#527-새로-나오는-말) · 더 읽기: [4장 4.3.2](../part2-network/ch04-packets.md#432-엔디언과-크기-상한)
- **오해하기 쉬운 점**: 겉봉이므로 처리기가 없다. 받는 즉시 풀어 안쪽 번호로 다시 태운다.

#### 불변식(invariant)

- **정의**: 항상 참이어야 하는 문장이다(예: 파티 본문의 명단과 색인이 같다). 동시성 버그는 불변식이 깨진 채로 보인다.
- **상징**: (개념)
- **처음 설명하는 곳**: [29장 29.2.3](../part6-concurrency/ch29-concurrency-bugs.md#2923-새로-나오는-말)

### ㅅ

#### 사가 / 2PC / 아웃박스 / 재화 원장

- **정의**: 사가는 작은 트랜잭션을 이어 붙이고 실패하면 보상 트랜잭션으로 되돌리는 방식이다. 아웃박스·재화 원장은 이 저장소에 아직 없는 상용 패턴이다.
- **상징**: (없음)
- **처음 설명하는 곳**: [36장 36.2.3](../part7-operations/ch36-failures-vs-production.md#3623-새로-나오는-말) · 더 읽기: [28장 28.7.1](../part6-concurrency/ch28-transaction-idempotency.md#2871-상용과의-거리)
- **오해하기 쉬운 점**: 입장 실패 때 티켓·자리를 반납하는 보상 흐름은 사가를 닮았지만 정식 사가는 아니다. 2PC는 쓰지 않는다.

#### 상관 ID(CorrelationId)

- **정의**: 서버를 건너는 요청 하나를 가리키는 ID이다. 이 저장소에서는 추적의 `TraceId`와 같다.
- **상징**: `CorrelationId`, `traceparent`
- **처음 설명하는 곳**: [32장 32.2.3](../part7-operations/ch32-observability.md#3223-새로-나오는-말)

#### 상호 배제된 직렬 실행

- **정의**: 같은 상태를 만지는 코드가 어느 순간에도 하나뿐이라는 성질이다. 한 OS 스레드에 묶여 있다는 뜻이 아니다.
- **상징**: `FieldRuntime._commands`, `RunTick`
- **처음 설명하는 곳**: [24장 24.2.2](../part6-concurrency/ch24-thread-model.md#2422-새로-나오는-말) · 더 읽기: [12장 12.2.2](../part4-field/ch12-tick-loop.md#1222-새로-나오는-말), [13장](../part4-field/ch13-player-world-model.md)
- **오해하기 쉬운 점**: "단일 스레드"라고 쓰면 틀린다. 틱마다 다른 풀 스레드가 `RunTick`을 돌릴 수 있고 직렬이기만 하면 된다(24장이 12장·13장의 표현을 바로잡았다).

#### 샤드(shard)

- **정의**: 이 책에서 뜻이 둘이다. (1) Gateway의 세션 ID 해시로 나눈 큐 하나와 그것을 소비하는 전용 스레드 하나의 쌍. (2) 데이터를 나누는 기준(여기서는 월드)으로, 월드마다 Game DB와 DBWorker 한 벌이다.
- **상징**: `PacketDispatcher` 샤드 / 월드별 Game DB
- **처음 설명하는 곳**: [24장 24.2.2](../part6-concurrency/ch24-thread-model.md#2422-새로-나오는-말) · 더 읽기: [30장 30.2.4](../part7-operations/ch30-db-layer-migration.md#3024-새로-나오는-말), [26장 26.2.2](../part6-concurrency/ch26-actor-queue-backpressure.md#2622-새로-나오는-말)
- **오해하기 쉬운 점**: 한 책 안에서 두 뜻이 쓰이므로 문맥을 확인한다. 24·26장의 샤드는 스레드 단위, 30·31장의 샤드 키는 월드다.

#### 서버 권위

- **정의**: 게임에서 무엇이 사실인지를 서버만 정하는 원칙이다. 클라이언트는 의사(방향, 대상, 아이템 번호)만 전한다.
- **상징**: `MoveInput`(방향·순번만), `FieldRuntime` 검증
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [12장 12.2.2](../part4-field/ch12-tick-loop.md#1222-새로-나오는-말), [34장 34.2.4](../part7-operations/ch34-security-cheat.md#3424-새로-나오는-말)
- **오해하기 쉬운 점**: 클라이언트 예측은 권위가 아니다. 서버가 확정한 위치의 사본을 미리 그려 보는 것이다(15장).

#### 서비스 등록소 / 심장 박동

- **정의**: 떠 있는 프로세스 목록을 Redis에 두는 것과, 자기 등록을 주기적으로 다시 쓰는 것(TTL이 지나면 등록이 저절로 사라진다)이다.
- **상징**: `ServiceRegistry`, `ServiceHeartbeat`
- **처음 설명하는 곳**: [31장 31.2.2](../part7-operations/ch31-scale-out.md#3122-새로-나오는-말) · 더 읽기: [25장 25.2.2](../part6-concurrency/ch25-async-task-cancel.md#2522-새로-나오는-말)
- **오해하기 쉬운 점**: Redis가 5초 넘게 멈추면 박동의 `catch (RedisException)`이 `RedisTimeoutException`을 놓쳐 Field·DBWorker·NPCServer가 전부 내려간다(25장 W1).

#### 세션(session)

- **정의**: 서버가 클라이언트 연결 하나에 붙인 객체이다. `SessionID`로 구분한다.
- **상징**: `ClientSession`, `SessionID`
- **처음 설명하는 곳**: [5장 5.2.7](../part2-network/ch05-connection-crypto.md#527-새로-나오는-말) · 더 읽기: [11장 11.2.2](../part3-entry/ch11-session-lifecycle.md#1122-새로-나오는-말)
- **오해하기 쉬운 점**: 세션 ID는 TCP 연결마다 새로 붙는 값이다. 재접속하면 세션 ID는 바뀌고 입장 ID(`AdmissionId`)는 그대로일 수 있다(11장).

#### 섹터(sector)

- **정의**: 맵을 나눈 고정 크기 정사각형 칸이다. 한 변 512픽셀(타일 8칸)이다.
- **상징**: `SpatialGrid`, `Field:SectorSize`
- **처음 설명하는 곳**: [16장 16.2.3](../part4-field/ch16-aoi.md#1623-새로-나오는-말)
- **오해하기 쉬운 점**: 섹터 경계에서 2픽셀씩 왕복하면 전송량이 17배가 될 수 있다(히스테리시스 없음, 16장).

#### 소프트 삭제

- **정의**: 행을 지우지 않고 `IsDelete = 1`로 표시하는 삭제이다.
- **상징**: `Character.IsDelete`, 아이템 `Status`
- **처음 설명하는 곳**: [8장 8.2.2](../part3-entry/ch08-world-character.md#822-새로-나오는-말) · 더 읽기: [21장 21.2.4](../part5-content/ch21-items-shop.md#2124-새로-나오는-말)
- **오해하기 쉬운 점**: 로그 용도와 복구 근거를 남기려는 것이다. 다만 상점 판매·거래는 `item_loss` 로그를 남기지 않아 복구 근거가 약하다(21장).

#### 소프트 한도

- **정의**: 넘는지 확인한 뒤 넣어서, 동시에 들어오면 조금 넘을 수 있는 상한이다.
- **상징**: `PacketDispatcher`, `_commands`
- **처음 설명하는 곳**: [26장 26.2.2](../part6-concurrency/ch26-actor-queue-backpressure.md#2622-새로-나오는-말)

#### 손교환(handshake)

- **정의**: 본 통신 전에 서로를 확인하고 열쇠를 나누는 절차이다. 번호 1000·1001만 평문으로 오간다.
- **상징**: `ClientLinkClient`, `ClientLinkHandshake`
- **처음 설명하는 곳**: [5장 5.2.7](../part2-network/ch05-connection-crypto.md#527-새로-나오는-말)
- **오해하기 쉬운 점**: 클라이언트가 서버 인증서의 지문을 미리 알고 있어야 한다(지문 고정).

#### 수신 필터 / 프레이밍

- **정의**: TCP 바이트 흐름에서 프레임 하나의 경계를 잘라 내는 규칙과 그 일이다. 헤더의 `TotalSize`를 믿고 본문을 모은다.
- **상징**: `PacketReceiveFilter`
- **처음 설명하는 곳**: [4장 4.2.3](../part2-network/ch04-packets.md#423-새로-나오는-말), [5장 5.2.7](../part2-network/ch05-connection-crypto.md#527-새로-나오는-말) · 더 읽기: [4장 4.3.5](../part2-network/ch04-packets.md#435-수신-필터-헤더를-읽고-길이를-믿어-보고-본문을-모은다)
- **오해하기 쉬운 점**: 길이만 맞으면 본문 값이 거짓이어도 통과한다. 값 검증은 처리기의 일이다(4장 4.3.7).

#### 스냅샷 버전(SnapshotVersion)

- **정의**: 위치를 뺀 상태(HP·레벨·버프 등)가 바뀔 때마다 오르는 번호이다. 세션이 마지막으로 받아 간 값과 비교해 Delta에 실을지 정한다.
- **상징**: `PlayerState.SnapshotVersion`, `FieldNpc.SnapshotVersion`
- **처음 설명하는 곳**: [13장 13.2.2](../part4-field/ch13-player-world-model.md#1322-새로-나오는-말), [16장 16.2.3](../part4-field/ch16-aoi.md#1623-새로-나오는-말)
- **오해하기 쉬운 점**: `StateVersion`(DB 행의 낙관적 동시성 번호)과 이름만 비슷하고 전혀 다르다. 옛 용어집의 "AOI 수신자가 마지막으로 본 변경 버전"이라는 정의는 부정확했다.

#### 시야 집합 / 시야

- **정의**: 이번 주기에 한 세션이 볼 수 있는 엔티티 ID의 집합이다. 이미 보낸 것의 기억은 `SessionVision`이 따로 든다.
- **상징**: `AoiPublisher._visiblePlayers`, `SessionVision`
- **처음 설명하는 곳**: [16장 16.2.3](../part4-field/ch16-aoi.md#1623-새로-나오는-말) · 더 읽기: [13장 13.2.2](../part4-field/ch13-player-world-model.md#1322-새로-나오는-말)
- **오해하기 쉬운 점**: "시야 집합"(지금 보이는 것)과 `SessionVision`(이미 보낸 것)을 견주어 Enter/Delta/Leave가 나온다.

#### 신뢰 경계

- **정의**: 이쪽은 믿고 저쪽은 믿지 않는 선이다. 선을 넘는 모든 값을 검증한다.
- **상징**: Gateway의 입력 검증, 내부 키, 허용 목록
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [34장 34.2.4](../part7-operations/ch34-security-cheat.md#3424-새로-나오는-말)
- **오해하기 쉬운 점**: 프레임이 맞아도 값은 거짓일 수 있다(4장 4.3.7). 길이 검사와 값 검증은 다른 층이다.

#### 쌍별 키

- **정의**: 서버 쌍마다 따로 두는 내부 키이다. 받는 쪽은 부르는 쪽 역할마다 꾸러미를 갖는다.
- **상징**: `InternalKeyRing`, `*:InternalKeys:{역할}`
- **처음 설명하는 곳**: [33장 33.2.3](../part7-operations/ch33-deploy-shutdown-backup.md#3323-새로-나오는-말) · 더 읽기: [34장 34.2.4](../part7-operations/ch34-security-cheat.md#3424-새로-나오는-말)
- **오해하기 쉬운 점**: 회전 중에는 받는 쪽에 쉼표로 두 키를 둔다. 부르는 쪽 키가 새면 그 쌍만 위험하다.

### ㅇ

#### 양자화

- **정의**: 좌표를 float 4바이트 대신 ushort 2바이트(1픽셀 눈금)로 줄여 싣는 것이다.
- **상징**: `WorldCoordinate`
- **처음 설명하는 곳**: [16장 16.2.3](../part4-field/ch16-aoi.md#1623-새로-나오는-말)
- **오해하기 쉬운 점**: 1픽셀보다 작은 위치 차이는 전송에서 사라진다.

#### 엔티티(entity)

- **정의**: 월드에 서 있는 것, 곧 플레이어와 NPC를 뭉뚱그려 부르는 말이다.
- **상징**: `CharacterId`, `NpcId`
- **처음 설명하는 곳**: [13장 13.2.2](../part4-field/ch13-player-world-model.md#1322-새로-나오는-말) · 더 읽기: [16장 16.2.3](../part4-field/ch16-aoi.md#1623-새로-나오는-말)
- **오해하기 쉬운 점**: 코드에 `EntityId`라는 타입은 없다. 격자와 시야는 플레이어를 `CharacterId`로, NPC를 `NpcId`로 가리킨다. 옛 용어집에 있던 `EntityChangeKind`도 저장소에 없다.

#### 연속 실행(continuation)

- **정의**: `await` 뒤에 이어지는 코드이다. 어느 스레드에서 이어질지는 보장되지 않는다.
- **상징**: (개념)
- **처음 설명하는 곳**: [24장 24.2.2](../part6-concurrency/ch24-thread-model.md#2422-새로-나오는-말)
- **오해하기 쉬운 점**: "루프 밖"에 속한다. `await` 뒤에서 월드를 만지려면 `OnLoopAsync`로 다시 루프에 태워야 한다.

#### 영수증(OperationReceipt)

- **정의**: 멱등 키, 요청 지문, 완료 응답을 보관한 DB 행이다. 같은 요청이 다시 오면 응답을 재생한다.
- **상징**: Game DB `OperationReceipt`(기본키 `RequestId`)
- **처음 설명하는 곳**: [8장 8.2.2](../part3-entry/ch08-world-character.md#822-새로-나오는-말) · 더 읽기: [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말), [19장 19.2.2](../part5-content/ch19-combat-growth.md#1922-새로-나오는-말)
- **오해하기 쉬운 점**: 기본키는 `RequestId` 하나다. "(종류, 요청 ID)"라는 문서 서술과 22장 용어표의 표현은 틀리다(21장·28장). 새 `RequestId`로 재시도하면 영수증이 막아 주지 못한다.

#### 예약(reservation)

- **정의**: 도착 Field가 `TransferId`로 적어 두는 10초짜리 메모이다. activate가 소비한다.
- **상징**: `_transferReservations`
- **처음 설명하는 곳**: [18장 18.2.2](../part4-field/ch18-transition-leave-save.md#1822-새로-나오는-말) · 더 읽기: [10장 10.2.2](../part3-entry/ch10-gateway-field-entry.md#1022-새로-나오는-말)
- **오해하기 쉬운 점**: 10장의 입장(admission)에는 "예약" 단계가 없다. 옛 용어집의 "예약·확정"은 전이(18장)의 prepare/activate와 섞인 표현이다.

#### 예측(prediction)

- **정의**: 서버의 답을 기다리지 않고, 입력을 보내면서 같은 계산을 로컬에 먼저 적용하는 것이다.
- **상징**: `FieldScene.SendAndPredictMove`
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [15장 15.2.2](../part4-field/ch15-client-prediction.md#1522-새로-나오는-말)
- **오해하기 쉬운 점**: 서버와 클라이언트의 이동 식이 같아야 한다. 다르면 보정이 계속 일어난다.

#### 요청 지문(PayloadHash)

- **정의**: 요청 객체를 JSON으로 만들어 SHA-256 한 값이다. "같은 키가 정말 같은 내용인가"를 가린다.
- **상징**: `OperationReceipt.PayloadHash`, `Hash(request)`
- **처음 설명하는 곳**: [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말)
- **오해하기 쉬운 점**: 지문이 다르면 `RequestConflict`다. 재입장 뒤 같은 `CommandId`가 충돌한 이유는 지문에 `OwnerEpoch`가 들어 있기 때문이다(21장).

#### 유령 세션(ghost session)

- **정의**: 이미 닫혔는데 서버의 목록에 남은 세션이다. 접속·해제 이벤트의 순서가 보장되지 않아 생긴다.
- **상징**: `ClientConnectionRegistry`
- **처음 설명하는 곳**: [5장 5.2.7](../part2-network/ch05-connection-crypto.md#527-새로-나오는-말), [29장 29.2.3](../part6-concurrency/ch29-concurrency-bugs.md#2923-새로-나오는-말) · 더 읽기: [24장 24.5.1](../part6-concurrency/ch24-thread-model.md#2451-접속해제-이벤트의-순서-유령-세션-재현)
- **오해하기 쉬운 점**: `SyncSessionConnectedEvent = true`로 바꾸면 실험에서 사라졌다. 로그인과 겹치면 주인 없는 캐릭터가 월드에 남을 수 있다.

#### 인계(handover)

- **정의**: 내려가는 Gateway가 입장 기록을 Redis에 남기고 다른 Gateway가 이어받는 절차이다.
- **상징**: `HandoverStore`, `GatewayDrainService`
- **처음 설명하는 곳**: [11장 11.2.2](../part3-entry/ch11-session-lifecycle.md#1122-새로-나오는-말) · 더 읽기: [33장](../part7-operations/ch33-deploy-shutdown-backup.md)
- **오해하기 쉬운 점**: 재접속(resume)은 같은 Gateway에 다시 붙는 것이고, 인계는 프로세스가 바뀌는 재개다.

#### 인스턴스 맵

- **정의**: 채널을 사람이 고르지 않고 서버가 파티 단위로 배정하는 맵이다. 맵 데이터의 `instanced` 플래그로 갈린다.
- **상징**: `MapCatalog.IsInstanced`, Redis `instance-slot:*`
- **처음 설명하는 곳**: [18장 18.2.2](../part4-field/ch18-transition-leave-save.md#1822-새로-나오는-말), [31장 31.2.2](../part7-operations/ch31-scale-out.md#3122-새로-나오는-말)
- **오해하기 쉬운 점**: 인스턴스 맵에서는 채널 변경이 `NotAllowedHere`로 거절된다.

#### 입력 순번(Sequence)

- **정의**: 클라이언트가 이동 입력마다 1씩 올려 붙이는 번호이다. 서버는 이 번호가 커질 때만 받고, 처리한 마지막 번호를 ack로 돌려준다.
- **상징**: `MoveInput.Sequence`, `EntityDelta.LastProcessedInputSequence`
- **처음 설명하는 곳**: [14장 14.2.2](../part4-field/ch14-map-movement.md#1422-새로-나오는-말), [15장 15.2.2](../part4-field/ch15-client-prediction.md#1522-새로-나오는-말)
- **오해하기 쉬운 점**: 패킷 순서가 바뀌어 도착해도 오래된 번호는 버린다. 시각이 아니라 번호가 기준이다.

#### 입장(admission)

- **정의**: 한 캐릭터가 특정 Field의 자리를 차지하는 절차와 그 기록이다. `AdmissionId`로 구분한다.
- **상징**: `AdmissionId`, Gateway `FieldAdmissionProcessor`, Field `AdmissionRegistry`
- **처음 설명하는 곳**: [10장 10.2.2](../part3-entry/ch10-gateway-field-entry.md#1022-새로-나오는-말) · 더 읽기: [11장 11.2.2](../part3-entry/ch11-session-lifecycle.md#1122-새로-나오는-말)
- **오해하기 쉬운 점**: 옛 용어집은 "예약·확정"이라 썼으나 Field 쪽에는 예약 단계가 없다(10장이 바로잡았다). Gateway 쪽의 pending/active 두 칸과는 다른 층의 말이다.

### ㅈ

#### 재개 토큰(ResumeToken)

- **정의**: 이미 인증·입장된 세션이 다시 붙을 때 내미는 값이다. 입장 때 한 번 만들어 `FieldEnterResponse`로 준다.
- **상징**: `ResumeToken`, `_detached`
- **처음 설명하는 곳**: [11장 11.2.2](../part3-entry/ch11-session-lifecycle.md#1122-새로-나오는-말)
- **오해하기 쉬운 점**: "소비 후 삭제"라는 서술은 현재 코드와 다르다. 재개 유예 시간 설정 `ResumeGraceSeconds`는 Gateway 쪽만 읽힌다(11장).

#### 전용 스레드

- **정의**: `new Thread`로 만든 이름 있는 스레드이다. Gateway에만 세 종류(패킷 샤드, Redis, 입장)가 있다.
- **상징**: `FieldAdmission-{n}`, 패킷 샤드, Redis 처리기
- **처음 설명하는 곳**: [24장 24.2.2](../part6-concurrency/ch24-thread-model.md#2422-새로-나오는-말)
- **오해하기 쉬운 점**: `RedisProcessor`를 "단일 직렬 처리기"라고 쓴 문서가 있으나 실제는 전용 스레드 2개가 큐 하나를 소비한다(24·26장).

#### 전이(transfer)

- **정의**: 캐릭터를 한 Field에서 다른 Field(맵 또는 채널)로 옮기는 절차 전체이다. 포털과 채널 변경이 같은 절차를 탄다.
- **상징**: `FieldAdmissionProcessor.TransferAsync`
- **처음 설명하는 곳**: [18장 18.2.2](../part4-field/ch18-transition-leave-save.md#1822-새로-나오는-말)
- **오해하기 쉬운 점**: 목적지 Field가 없는 포털을 밟으면 `Transferring`이 풀리지 않아 캐릭터가 얼어붙는 약점이 있다(18장).

#### 점유율(occupancy)

- **정의**: `현재 캐릭터 수 / 정원`이다. Field가 심장 박동에 실어 보낸다.
- **상징**: `ServiceRegistration.Characters`, `MaxCharacters`
- **처음 설명하는 곳**: [31장 31.2.2](../part7-operations/ch31-scale-out.md#3122-새로-나오는-말)
- **오해하기 쉬운 점**: `WorldCapacity`(월드 전체 운영 정원)와 `MaxCharacters`(Field 하나의 한계)는 다른 설정이다.

#### 정원

- **정의**: 동시에 받을 인원의 상한이다. 이 책에서 둘이 있다. 월드 정원 `WorldCapacity`(운영 판단, 0이면 대기열 없음)와 Field 정원 `MaxCharacters`(프로세스가 버티는 한계).
- **상징**: `ClientAccess:WorldCapacity`, `Field:MaxCharacters`
- **처음 설명하는 곳**: [11장 11.2.2](../part3-entry/ch11-session-lifecycle.md#1122-새로-나오는-말) · 더 읽기: [31장 31.2.2](../part7-operations/ch31-scale-out.md#3122-새로-나오는-말)
- **오해하기 쉬운 점**: 대기열 점수가 갱신되지 않아 정원을 넘길 수 있는 약점이 있다(11장).

#### 종단 검사

- **정의**: 실제 프로세스를 띄우고 클라이언트처럼 처음부터 끝까지 한 시나리오를 밟는 검사이다.
- **상징**: `EndToEndChecks`, `Invoke-EndToEndChecks.ps1`
- **처음 설명하는 곳**: [35장 35.2.5](../part7-operations/ch35-testing.md#3525-새로-나오는-말) · 더 읽기: [35장 35.3.9](../part7-operations/ch35-testing.md#3539-종단-검사-서버-15개를-띄우고-클라이언트로-붙는다)
- **오해하기 쉬운 점**: 자동으로 돌지 않는다. 서버 15개를 띄워야 한다(35장).

#### 종료 시한(ShutdownTimeout)

- **정의**: 호스트가 모든 서비스를 멈추는 데 주는 시간이다. 서비스마다가 아니라 전체 하나이다. .NET 10 기본값은 30초다.
- **상징**: `HostOptions.ShutdownTimeout`
- **처음 설명하는 곳**: [25장 25.2.2](../part6-concurrency/ch25-async-task-cancel.md#2522-새로-나오는-말) · 더 읽기: [33장](../part7-operations/ch33-deploy-shutdown-backup.md)
- **오해하기 쉬운 점**: 일부 주석의 "기본 5초"는 틀렸다. 직렬 drain이 이 시한에 잘려 일부 캐릭터를 저장 못 할 수 있다(25장).

#### 지문(thumbprint)과 고정(pinning)

- **정의**: 인증서 바이트의 SHA-1 해시를 지문이라 하고, 미리 알아 둔 지문과 정확히 같은 인증서만 믿는 방식을 고정이라 한다.
- **상징**: `CertificatePin`, `InternalTls:Thumbprint`
- **처음 설명하는 곳**: [5장 5.2.7](../part2-network/ch05-connection-crypto.md#527-새로-나오는-말) · 더 읽기: [34장 34.2.4](../part7-operations/ch34-security-cheat.md#3424-새로-나오는-말)
- **오해하기 쉬운 점**: 사설 CA를 세우지 않은 학습용 단순화다. 상용이라면 사내 CA와 mTLS, 회전 절차를 둔다.

#### 직렬화

- **정의**: C# 객체를 바이트로 바꾸는 일이다. 반대는 역직렬화다. 이 저장소는 MemoryPack을 쓴다.
- **상징**: `MemoryPackSerializer`
- **처음 설명하는 곳**: [4장 4.2.3](../part2-network/ch04-packets.md#423-새로-나오는-말) · 더 읽기: [4장 4.3.4](../part2-network/ch04-packets.md#434-memorypack-직렬화)
- **오해하기 쉬운 점**: 필드 순서(`MemoryPackOrder`)가 곧 와이어 형식이다. 순서를 바꾸면 호환이 깨지는데 단위 테스트가 이를 못 잡는다(4장).

### ㅊ

#### 참조 무결성

- **정의**: 다른 표의 키를 가리키는 칸이 실제로 있는 키를 가리키는 성질이다.
- **상징**: `GameDataSet.Validate`
- **처음 설명하는 곳**: [23장 23.2.2](../part5-content/ch23-data-pipeline.md#2322-새로-나오는-말)
- **오해하기 쉬운 점**: `npc_drop`·`class_stat` 복합 키 중복은 검증이 보지 못한다(뒤 줄이 조용히 이긴다, 23장).

#### 채널(channel)

- **정의**: 같은 맵을 여러 Field 프로세스로 나눈 사본이다. 맵과 채널의 쌍이 Field 한 대를 가리킨다.
- **상징**: `Field:ChannelId`, `FieldRouteTable`
- **처음 설명하는 곳**: [18장 18.2.2](../part4-field/ch18-transition-leave-save.md#1822-새로-나오는-말), [31장 31.2.2](../part7-operations/ch31-scale-out.md#3122-새로-나오는-말)
- **오해하기 쉬운 점**: 채널은 서버 증설 단위이지 "방"이 아니다. 채널 사이에는 플레이어·NPC·시야가 섞이지 않는다.

#### 처치자

- **정의**: NPC를 죽이는 마지막 타격을 넣은 플레이어이다.
- **상징**: `FieldRuntime.Strike`
- **처음 설명하는 곳**: [19장 19.2.2](../part5-content/ch19-combat-growth.md#1922-새로-나오는-말)
- **오해하기 쉬운 점**: 경험치는 파티가 있으면 균등 분배되지만 골드·아이템·퀘스트는 처치자가 독점한다.

### ㅋ

#### 쿨다운

- **정의**: 같은 행동을 다시 하기까지 기다려야 하는 시간이다. 기본 공격은 직업별, 스킬은 스킬 ID마다 따로 센다.
- **상징**: `PlayerState.AttackReady`, `PlayerState._cooldowns`
- **처음 설명하는 곳**: [19장 19.2.2](../part5-content/ch19-combat-growth.md#1922-새로-나오는-말), [20장 20.2.2](../part5-content/ch20-skills-buffs.md#2022-새로-나오는-말)
- **오해하기 쉬운 점**: 판정은 시작 시각과 지속 시간의 경과로 한다. 일부 문서의 `ExpiresAt` 기반 설명은 틀렸다(20장). 맵 전이로 쿨다운이 사라질 수 있다(20장, 코드 도출).

### ㅌ

#### 타일 / 통행 격자

- **정의**: 맵을 이루는 정사각형 한 칸(64픽셀)과, 지형·오브젝트를 미리 합쳐 구운 `bool` 배열이다.
- **상징**: `MapDefinition.TileSize`, `MapDefinition.Blocked`
- **처음 설명하는 곳**: [14장 14.2.2](../part4-field/ch14-map-movement.md#1422-새로-나오는-말)
- **오해하기 쉬운 점**: 타일 좌표(정수 칸 번호)와 픽셀 좌표(소수)를 섞어 쓰지 않는다. `tileX = floor(x / 64)`.

#### 터널링(tunneling)

- **정의**: 한 걸음이 벽보다 커서 도착점만 검사하는 충돌이 벽을 건너뛰는 현상이다.
- **상징**: `FieldWorld.Tick`의 축 분리 충돌
- **처음 설명하는 곳**: [14장 14.2.2](../part4-field/ch14-map-movement.md#1422-새로-나오는-말) · 더 읽기: [14장 14.4.9](../part4-field/ch14-map-movement.md#1449-터널링-한-걸음이-칸보다-커지면)
- **오해하기 쉬운 점**: 걸음이 64픽셀을 넘으면 벽을 통과할 수 있다. 이동 속도 버프는 +100%를 넘지 못하게 상한을 두었다(`SkillBuffLimits`, 20장).

#### 토큰 버킷

- **정의**: 일정 속도로 토큰이 차는 통에서 일을 하나 하려면 토큰 하나를 꺼내는 속도 제한 방식이다.
- **상징**: `SessionRateLimiter`
- **처음 설명하는 곳**: [26장 26.2.2](../part6-concurrency/ch26-actor-queue-backpressure.md#2622-새로-나오는-말) · 더 읽기: [34장 34.2.4](../part7-operations/ch34-security-cheat.md#3424-새로-나오는-말)
- **오해하기 쉬운 점**: Gateway 이동 한도와 Field 입력 창이 어긋나면 정상 입력이 영구 차단될 수 있다. 예전에는 Gateway 40, Field 30이었고 지금은 둘 다 30이며 Gateway 기본값이 Field 상수 이하인지를 단위 테스트가 확인한다(2장·26장).

#### 트랜잭션

- **정의**: 여러 문을 한 일로 묶는 단위이다. 커밋하거나 롤백한다.
- **상징**: `dialect.BeginWriteTransactionAsync`
- **처음 설명하는 곳**: [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말)
- **오해하기 쉬운 점**: 재시도 루프가 오류 종류를 가리지 않아 영구 오류도 3번 시도한다(28장).

#### 티켓(EnterFieldToken)

- **정의**: LoginServer가 발급한 일회용 입장권이다. 30초 안에 한 번만 쓴다.
- **상징**: Redis `field-ticket:{해시}`, `EnterFieldToken`
- **처음 설명하는 곳**: [10장 10.2.2](../part3-entry/ch10-gateway-field-entry.md#1022-새로-나오는-말) · 더 읽기: [9장 9.2.3](../part3-entry/ch09-redis-ticket.md#923-새로-나오는-말)
- **오해하기 쉬운 점**: 로그인 토큰(`AuthToken`)과 다르다. 티켓은 Gateway가 Lua 스크립트로 소비하며 두 번 쓸 수 없다. Redis에 놓이는 값에는 Login이 붙인 HMAC 서명이 있어, Redis에 쓸 수 있는 쪽이 티켓을 위조해 넣을 수 없다(9장). 로그인 토큰도 Redis에는 해시만 저장한다(7장).

#### 틱(tick) / 고정 틱 / 틱 예산

- **정의**: 틱은 서버가 세계를 한 걸음 진행시키는 고정 간격(이 저장소는 50ms, 초당 20번)이다. 고정 틱은 틱 길이도 갱신량도 항상 같게 두는 방식이고, 틱 예산은 한 틱 안에서 계산이 쓸 수 있는 시간이다.
- **상징**: `FieldWorld.TickPeriod`, `PeriodicTimer`, `field_tick_duration_seconds`
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [12장 12.2.2](../part4-field/ch12-tick-loop.md#1222-새로-나오는-말), [16장 16.5.2](../part4-field/ch16-aoi.md#1652-직접-실행한-값-직접-실행)
- **오해하기 쉬운 점**: `PeriodicTimer`는 놓친 틱을 쌓지 않는다. duration(일한 시간)과 delay(늦게 시작한 정도)를 따로 잰다. 대량 입장 500명이면 시야 한 바퀴가 184.6ms로 틱 예산의 3.7배라는 측정이 있다(16장).

### ㅍ

#### 펜싱(fencing)

- **정의**: 낡은 주인을 울타리 밖으로 밀어내는 설계이다. 쓰기마다 토큰(`OwnerEpoch`)을 보내고 DB가 검사한다.
- **상징**: `OwnerEpoch`, 저장 SQL의 `WHERE`
- **처음 설명하는 곳**: [27장 27.2.4](../part6-concurrency/ch27-single-writer-lease-epoch.md#2724-새로-나오는-말) · 더 읽기: [29장 29.2.3](../part6-concurrency/ch29-concurrency-bugs.md#2923-새로-나오는-말)
- **오해하기 쉬운 점**: 오래 멈춘 이전 writer가 깨어나 쓰는 경우를 막는다. 27장 실험에서 A가 5.5초 멈춘 사이 B가 epoch 2를 얻자 깨어난 A의 저장이 `VersionConflict`로 거절됐다.

#### 프로토콜 버전

- **정의**: 패킷 배치가 서로 맞는지 확인하는 1바이트 번호이다. 헤더 5번째 바이트에 있다.
- **상징**: `PacketHeader.ProtocolVersion`
- **처음 설명하는 곳**: [4장 4.2.3](../part2-network/ch04-packets.md#423-새로-나오는-말) · 더 읽기: [4장 4.4.4](../part2-network/ch04-packets.md#444-버전-번호가-네-개다)
- **오해하기 쉬운 점**: "버전"이 네 가지 뜻으로 쓰인다(`ClientBuild.Version` 빌드 문자열, `PacketHeader.ProtocolVersion` 바이트 4, `GatewayHello.ProtocolVersion` 정수 1, `MapDataVersion` 맵 해시). 서로 다른 것을 지킨다(4장 4.4.4).

### ㅎ

#### 핫 리로드

- **정의**: 서버를 끄지 않고 데이터를 다시 읽는 기능이다. 이 저장소에는 없다.
- **상징**: (없음)
- **처음 설명하는 곳**: [23장 23.2.2](../part5-content/ch23-data-pipeline.md#2322-새로-나오는-말)
- **오해하기 쉬운 점**: 카탈로그는 기동 때 한 번 읽는다(DBWorker의 일부 표만 요청마다 읽는다). 데이터를 바꾸면 재기동이 필요하다.

#### 협력적 취소(CancellationToken)

- **정의**: 취소는 일을 강제로 죽이지 않는다. 일이 `CancellationToken`을 확인해야 멈춘다.
- **상징**: `CancellationToken`, `Task.Delay(delay, token)`
- **처음 설명하는 곳**: [25장 25.2.2](../part6-concurrency/ch25-async-task-cancel.md#2522-새로-나오는-말)
- **오해하기 쉬운 점**: 취소한 `LeaveAsync`처럼 부분 완료를 남길 수 있다. 월드에서는 빠졌는데 저장·반납은 안 된 상태다(25장).

#### 호스티드 서비스 / composition root

- **정의**: 호스트가 시작할 때 시작되고 종료할 때 멈추는 백그라운드 구성 요소(`IHostedService`, 장기 실행은 `BackgroundService`)와, 객체를 한곳에서 조립하는 자리이다. 이 저장소에서는 각 서버의 `Program.cs`다.
- **상징**: `IHostedService`, `BackgroundService`, `Program.cs`
- **처음 설명하는 곳**: [6장 6.2.4](../part2-network/ch06-shared-libraries.md#624-새로-나오는-말) · 더 읽기: [25장 25.2.2](../part6-concurrency/ch25-async-task-cancel.md#2522-새로-나오는-말)
- **오해하기 쉬운 점**: `BackgroundService`가 실패로 끝나면 종료 코드와 재시작 정책에 따라 되살아나지 않을 수 있다(25장 W1).

#### 확장 / 축소 마이그레이션(expand / contract)

- **정의**: 더하기만 하는 변경과 지우거나 이름을 바꾸는 변경이다. 두 단계로 나눠야 구버전과 신버전이 함께 읽는다.
- **상징**: `MigrationPhase`
- **처음 설명하는 곳**: [30장 30.2.4](../part7-operations/ch30-db-layer-migration.md#3024-새로-나오는-말) · 더 읽기: [33장](../part7-operations/ch33-deploy-shutdown-backup.md)
- **오해하기 쉬운 점**: "scale-out/in"의 확장·축소가 아니라 스키마 변경의 확장·축소다.

#### 활성 맵(ActiveMapIds)

- **정의**: Field가 맡은 맵이다. 한 월드의 Field들이 가진 `ServedMapIds`의 합집합이 NPCServer의 `ActiveMapIds`와 일치해야 한다.
- **상징**: `NPC:ActiveMapIds`, `Field:ServedMapIds`
- **처음 설명하는 곳**: [17장 17.2.2](../part4-field/ch17-npc.md#1722-새로-나오는-말)
- **오해하기 쉬운 점**: 이름과 달리 NPCServer가 활성화할 맵이 아니라 **Field에게 맡기고 NPCServer는 건드리지 않는** 맵이다. 기본값 `[1,2,3,4]`면 NPCServer가 맡는 맵이 0개다.

### A

#### account lease(계정 lease)

- **정의**: "이 계정은 지금 한 Gateway가 쓰는 중"이라는 시한부 표시이다. 중복 접속을 막는다.
- **상징**: Redis `online-account:{계정}`
- **처음 설명하는 곳**: [10장 10.2.2](../part3-entry/ch10-gateway-field-entry.md#1022-새로-나오는-말) · 더 읽기: [9장 9.2.3](../part3-entry/ch09-redis-ticket.md#923-새로-나오는-말)
- **오해하기 쉬운 점**: 계정 lease를 Login이 잡는다고 쓴 문서가 있으나 실제로는 Gateway의 소비 스크립트가 잡는다(9장).

#### admission

- **정의**: → **입장(admission)** 항목을 본다.
- **상징**: `AdmissionId`
- **처음 설명하는 곳**: [10장 10.2.2](../part3-entry/ch10-gateway-field-entry.md#1022-새로-나오는-말)

#### AEAD / nonce / 태그

- **정의**: 암호화와 무결성 검사를 한 번에 하는 방식(AES-256-GCM)과 그 입력(nonce, AAD)·출력(태그)이다.
- **상징**: `ClientLinkCipher.Seal`
- **처음 설명하는 곳**: [5장 5.2.7](../part2-network/ch05-connection-crypto.md#527-새로-나오는-말) · 더 읽기: [34장 34.2.4](../part7-operations/ch34-security-cheat.md#3424-새로-나오는-말)
- **오해하기 쉬운 점**: 방향별 순번을 nonce에 섞어 재전송·순서 바꾸기를 막는다(5장).

#### AOI(관심 영역)

- **정의**: 한 캐릭터에게 보낼 대상을 가까운 것으로 제한하는 방식 또는 그 범위이다.
- **상징**: `AoiPublisher`, `SpatialGrid`
- **처음 설명하는 곳**: [16장 16.2.3](../part4-field/ch16-aoi.md#1623-새로-나오는-말)
- **오해하기 쉬운 점**: 기본 반경 1섹터면 3×3섹터다. 가로 화면 반폭 800보다 확실히 보이는 거리(512)가 짧아 옛 설계 문서의 "화면 여유 포함"은 성립하지 않는다(16장).

### C

#### check-then-act / 끼어들기(interleaving)

- **정의**: check-then-act는 "확인하고 행동한다"는 두 줄이고, 두 줄이 한 동작으로 묶여 있지 않으면 경쟁 조건이다. 끼어들기는 두 실행의 명령이 시간 위에서 섞이는 방식이며 가능한 섞임의 수가 폭발적이라 시험으로 다 못 본다.
- **상징**: (개념)
- **처음 설명하는 곳**: [29장 29.2.3](../part6-concurrency/ch29-concurrency-bugs.md#2923-새로-나오는-말)

### D

#### dirty 플래그

- **정의**: "다시 계산해야 한다"는 표시이다. 능력치 합산을 바뀐 순간에만 다시 하게 한다.
- **상징**: `PlayerState._statsDirty`
- **처음 설명하는 곳**: [19장 19.2.2](../part5-content/ch19-combat-growth.md#1922-새로-나오는-말)
- **오해하기 쉬운 점**: `PlayerState.Dirty`(저장 필요 표시)는 쓰기만 있고 읽는 곳이 없다. 이름은 같아도 다른 것이다(13장).

#### drain

- **정의**: 새 일은 받지 않고 하던 일을 끝낸 뒤 저장하고 종료하는 절차이다.
- **상징**: `ServiceDrain`, `GatewayDrainService`, `FieldRuntime.DrainAsync`
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [11장 11.2.2](../part3-entry/ch11-session-lifecycle.md#1122-새로-나오는-말), [25장 25.2.2](../part6-concurrency/ch25-async-task-cancel.md#2522-새로-나오는-말), [33장 33.2.3](../part7-operations/ch33-deploy-shutdown-backup.md#3323-새로-나오는-말)
- **오해하기 쉬운 점**: drain 중에 readiness가 503이 아니라 응답 없음이 된다(웹 서버가 먼저 닫힌다). 오케스트레이터가 drain 중인 프로세스를 죽일 수 있다(25장).

### E

#### Enter / Delta / Leave

- **정의**: 시야에 들어옴(전체 상태) / 계속 보이며 바뀜(바뀐 것만) / 시야에서 나감(ID만)의 세 동기화이다.
- **상징**: `EntityEnter`(1210), `EntityDelta`(1211), `EntityLeave`(1212)
- **처음 설명하는 곳**: [16장 16.2.3](../part4-field/ch16-aoi.md#1623-새로-나오는-말)
- **오해하기 쉬운 점**: Delta는 바뀐 것이 없어도 매 주기 온다(빈 Delta 46바이트). "안 움직이면 0바이트"는 엔티티 몫이다.

#### epoch / OwnerEpoch

- **정의**: lease를 새로 잡을 때마다 오르는 번호이다. DB가 쓰기마다 대조하는 펜싱 토큰이다.
- **상징**: `CharacterRuntime.OwnerEpoch`, `NpcMapLease.OwnerEpoch`
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [13장 13.2.2](../part4-field/ch13-player-world-model.md#1322-새로-나오는-말), [27장 27.2.4](../part6-concurrency/ch27-single-writer-lease-epoch.md#2724-새로-나오는-말)
- **오해하기 쉬운 점**: `RouteEpoch`와 전혀 다른 번호다. 하나는 DB가 올리고 낡은 writer를 거절하는 데 쓰고, 다른 하나는 Gateway가 올리고 낡은 패킷을 거르는 데 쓴다.

### F

#### Fallback

- **정의**: 표를 읽지 못했을 때 쓰는 내장 기본값이다.
- **상징**: `NpcTypeCatalog.Fallback`, `StatCatalog.Fallback`
- **처음 설명하는 곳**: [23장 23.2.2](../part5-content/ch23-data-pipeline.md#2322-새로-나오는-말) · 더 읽기: [19장 19.2.2](../part5-content/ch19-combat-growth.md#1922-새로-나오는-말)
- **오해하기 쉬운 점**: 3회 실패 뒤 재시도가 없고 지표·readiness도 없다. 골렘 체력 30·보상 0 같은 값으로 조용히 돈다.

#### FOR UPDATE

- **정의**: 읽으면서 그 행을 쓸 사람으로 잠그는 SELECT이다. 뒤에 온 트랜잭션은 기다린다.
- **상징**: `OwnedGoldAsync` 등
- **처음 설명하는 곳**: [28장 28.2.6](../part6-concurrency/ch28-transaction-idempotency.md#2826-새로-나오는-말)
- **오해하기 쉬운 점**: (고침) 거래 정산의 앞선 읽기에 `FOR UPDATE`가 없어 오름차순이 UPDATE 순서에만 적용되던 것은, 이제 읽기 자체가 오름차순 `FOR UPDATE`다(22장·28장).

### G

#### Game DB / Master DB

- **정의**: Game DB는 한 월드의 캐릭터 원본(DBWorker만 직접 읽고 쓴다), Master DB는 기획 데이터의 원본이다(모든 월드가 공유).
- **상징**: `Connections:Game`, `Connections:Master`
- **처음 설명하는 곳**: [8장 8.2.2](../part3-entry/ch08-world-character.md#822-새로-나오는-말) · 더 읽기: [23장 23.2.2](../part5-content/ch23-data-pipeline.md#2322-새로-나오는-말), [30장 30.2.4](../part7-operations/ch30-db-layer-migration.md#3024-새로-나오는-말)
- **오해하기 쉬운 점**: 기획 데이터의 "원본"은 DB가 아니라 `data/`의 CSV 파일이다. Master DB는 거기서 반영한 사본이다(23장).

#### generation

- **정의**: 뜻이 둘이다. (1) 로그인할 때마다 새로 만드는 무작위 값으로 이전 로그인이 발급한 티켓을 무효로 만든다(`LoginGeneration`). (2) CharacterInfoServer 메모리에서 캐시 삭제가 있었는지 알아채는 단조 증가 번호이다.
- **상징**: Redis `login-generation:{계정}` / `_cacheGenerations`
- **처음 설명하는 곳**: [8장 8.2.2](../part3-entry/ch08-world-character.md#822-새로-나오는-말), [9장 9.2.3](../part3-entry/ch09-redis-ticket.md#923-새로-나오는-말)
- **오해하기 쉬운 점**: 두 값은 서로 관계없다. 9장은 `IssueTicketScript`의 죽은 인자(`login-generation`)도 언급한다.

### H

#### head-of-line blocking

- **정의**: 앞 패킷이 늦으면 뒤 패킷이 이미 와 있어도 기다리는 현상이다. TCP에서 생기고, 큐에서는 줄 맨 앞의 느린 일이 뒤의 빠른 일을 막는 현상을 가리킨다.
- **상징**: 레인으로 푼 문제(26장)
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [26장 26.2.2](../part6-concurrency/ch26-actor-queue-backpressure.md#2622-새로-나오는-말)
- **오해하기 쉬운 점**: 네트워크의 HOL과 큐의 HOL은 이름이 같고 원인이 다르다.

### L

#### lease

- **정의**: 만료 시각이 있는 소유권이다. 갱신하는 동안만 유효하고 반납을 잊어도 기간이 지나면 풀린다.
- **상징**: `LeaseExpiresAtUnixMs`
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [9장 9.2.3](../part3-entry/ch09-redis-ticket.md#923-새로-나오는-말), [27장 27.2.4](../part6-concurrency/ch27-single-writer-lease-epoch.md#2724-새로-나오는-말)
- **오해하기 쉬운 점**: 이 저장소에 lease가 세 종류다. 계정 lease(Redis), writer lease(Game DB, 캐릭터), 맵 lease(Game DB, NPC). writer lease의 만료 판정은 DB 시각 기준이다.

#### liveness / readiness

- **정의**: "프로세스가 교착 없이 살아 있나"와 "지금 새 일을 받을 준비가 됐나"이다.
- **상징**: `/health/live`, `/health/ready`
- **처음 설명하는 곳**: [32장 32.2.3](../part7-operations/ch32-observability.md#3223-새로-나오는-말) · 더 읽기: [33장 33.2.3](../part7-operations/ch33-deploy-shutdown-backup.md#3323-새로-나오는-말)
- **오해하기 쉬운 점**: `StatCatalog`의 `Loaded`를 readiness에 반영한다는 주석이 있으나 구현은 없다. readiness는 틱과 DBWorker 도달성만 본다(19·23장).

#### Lua 스크립트(EVAL)

- **정의**: Redis 서버 안에서 실행되는 짧은 프로그램이다. 실행 중에는 다른 명령이 끼어들 수 없다.
- **상징**: 로그인·티켓·lease·대기열·파티 스크립트
- **처음 설명하는 곳**: [9장 9.2.3](../part3-entry/ch09-redis-ticket.md#923-새로-나오는-말)
- **오해하기 쉬운 점**: 소비 스크립트에 대한 자동 테스트가 없다(9장 약점).

### M

#### MapDataVersion

- **정의**: 맵 파일 내용에서 계산한 해시이다. 프로세스끼리 같은 땅을 읽는지 확인하는 표이다.
- **상징**: `MapCatalog.MapDataVersion`
- **처음 설명하는 곳**: [14장 14.2.2](../part4-field/ch14-map-movement.md#1422-새로-나오는-말) · 더 읽기: [23장 23.2.2](../part5-content/ch23-data-pipeline.md#2322-새로-나오는-말)
- **오해하기 쉬운 점**: 링크 hello, `FieldEnterResponse`, 시야 패킷, `MapChanged`에 실린다(4장 4.4.4).

#### MemoryPack

- **정의**: C# 객체를 이진으로 직렬화하는 소스 생성기 기반 라이브러리이다. 이 저장소의 패킷 본문 형식이다.
- **상징**: `[MemoryPackable]`, `MemoryPackOrder`
- **처음 설명하는 곳**: [4장 4.3.4](../part2-network/ch04-packets.md#434-memorypack-직렬화)
- **오해하기 쉬운 점**: 필드 이름이 실리지 않으므로 순서가 곧 형식이다. JSON처럼 이름으로 호환을 맞출 수 없다.

#### Meter / 라벨 / 카디널리티

- **정의**: Meter는 .NET의 지표 정의 단위, 라벨은 지표에 붙는 `키=값`, 카디널리티는 한 지표가 만드는 서로 다른 시계열 수이다. 라벨 값 조합마다 시계열이 하나 생긴다.
- **상징**: `FieldMetrics`, 라벨 `queue`·`lane`
- **처음 설명하는 곳**: [32장 32.2.3](../part7-operations/ch32-observability.md#3223-새로-나오는-말)
- **오해하기 쉬운 점**: `field_db_queue_rejected_total`의 lane 라벨처럼 관측 문서 표에서 빠진 지표가 있다(26장).

### N

#### NPC

- **정의**: 이 저장소에서는 필드의 몬스터를 뜻한다. 상점·퀘스트를 주는 인물은 맵 자료의 `services`에 따로 있다.
- **상징**: `FieldNpc`, `NpcSpawnData`
- **처음 설명하는 곳**: [17장 17.2.2](../part4-field/ch17-npc.md#1722-새로-나오는-말) · 더 읽기: [21장](../part5-content/ch21-items-shop.md), [22장](../part5-content/ch22-quest-trade-party-chat.md)
- **오해하기 쉬운 점**: "NPC 서버"는 몬스터 순찰·위치 저장을 맡는다. 서버 이름의 NPC와 상점 NPC를 혼동하지 않는다.

#### NpcType / NpcSpawn / NpcState

- **정의**: NPC 종류별 능력치 표 / NPC 한 마리의 배치 / NPCServer가 저장하는 순찰 위치와 낙관적 버전이다.
- **상징**: Master `NpcType`, Game `NpcSpawn`, `NpcState`
- **처음 설명하는 곳**: [17장 17.2.2](../part4-field/ch17-npc.md#1722-새로-나오는-말) · 더 읽기: [23장 23.2.2](../part5-content/ch23-data-pipeline.md#2322-새로-나오는-말)
- **오해하기 쉬운 점**: `NpcState.Dirty`는 쓰이지 않아 멈춰 있는 NPC도 5초마다 `StateVersion`이 오른다(17장).

### P

#### pending / active

- **정의**: Gateway가 입장 기록을 두 칸으로 나눠 든다. 결과를 기다리면 pending, 확정되면 active다.
- **상징**: `FieldAdmissionProcessor._pending`, `_active`
- **처음 설명하는 곳**: [10장 10.2.2](../part3-entry/ch10-gateway-field-entry.md#1022-새로-나오는-말) · 더 읽기: [11장 11.2.2](../part3-entry/ch11-session-lifecycle.md#1122-새로-나오는-말)
- **오해하기 쉬운 점**: 16장의 `pending`(Field가 만들었으나 Gateway 링크가 아직 가져가지 않은 세션별 패킷 수)은 다른 뜻이다.

#### PITR(시점 복구)

- **정의**: 기준 백업에 변경 기록(WAL)을 얹어 원하는 시각까지만 되돌리는 것이다.
- **상징**: `tools/ops/Invoke-PitrDrill.ps1`
- **처음 설명하는 곳**: [33장 33.2.3](../part7-operations/ch33-deploy-shutdown-backup.md#3323-새로-나오는-말)

#### prepare / commit / activate

- **정의**: 전이의 세 단계이다. 도착지 예약, 출발지 저장·반납, 도착지 입장.
- **상징**: `/internal/field/transfer/*`
- **처음 설명하는 곳**: [18장 18.2.2](../part4-field/ch18-transition-leave-save.md#1822-새로-나오는-말)
- **오해하기 쉬운 점**: `cancel`은 단계가 아니라 전이를 접고 출발지의 "전이 중" 표시만 푸는 호출이다.

#### Pub/Sub

- **정의**: 구독자에게만 닿고 저장하지 않는 방송이다. 구독이 끊긴 동안의 메시지는 사라진다.
- **상징**: Redis 채널 `mmorpg:chat`, `mmorpg:party`
- **처음 설명하는 곳**: [22장 22.2.2](../part5-content/ch22-quest-trade-party-chat.md#2222-새로-나오는-말)
- **오해하기 쉬운 점**: 채팅은 맵 범위까지 전달한다("전체·귓속말"만이 아니다). 구독을 한 번만 하는 것으로 보여 끊김 복구가 확인되지 않았다(22장).

### R

#### route epoch / RouteEpoch

- **정의**: 입장 또는 전이마다 Gateway가 올리는 번호이다. Field가 보내는 패킷에 실려 오고 Gateway는 등록된 경로의 값과 같을 때만 내보낸다.
- **상징**: `FieldAdmissionCommand.RouteEpoch`, `ForwardPublicFrame`
- **처음 설명하는 곳**: [13장 13.2.2](../part4-field/ch13-player-world-model.md#1322-새로-나오는-말), [18장 18.2.2](../part4-field/ch18-transition-leave-save.md#1822-새로-나오는-말) · 더 읽기: [27장 27.3.10](../part6-concurrency/ch27-single-writer-lease-epoch.md#27310-다른-종류의-임대와-세대), [31장 31.2.2](../part7-operations/ch31-scale-out.md#3122-새로-나오는-말)
- **오해하기 쉬운 점**: 라우트 표(`FieldRouteTable`)의 세대가 아니다. 옛 용어집의 "새 라우트를 덮지 못하게 하는 세대"는 실제와 다르다. Gateway 프로세스 안 카운터(`_routeEpoch`)를 "같다/다르다"로만 비교한다(27·31장).

#### RPO / RTO

- **정의**: 복구 시점 목표(얼마까지 잃어도 되나)와 복구 시간 목표(얼마 안에 되살리나)이다.
- **상징**: `tools/ops/Invoke-RecoveryDrill.ps1`
- **처음 설명하는 곳**: [33장 33.2.3](../part7-operations/ch33-deploy-shutdown-backup.md#3323-새로-나오는-말) · 더 읽기: [36장 36.2.3](../part7-operations/ch36-failures-vs-production.md#3623-새로-나오는-말)

#### RTT / 지터

- **정의**: 왕복 지연(RTT)은 요청이 갔다가 답이 돌아오는 데 걸리는 시간이고, 지터는 같은 길인데 도착 시간이 들쭉날쭉한 정도이다.
- **상징**: (개념)
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [15장 15.2.2](../part4-field/ch15-client-prediction.md#1522-새로-나오는-말)

### S

#### SLO

- **정의**: 서비스 수준 목표이다. "틱 지연 p99 < 10ms"처럼 지표로 쓰고 어기면 알린다.
- **상징**: (문서 목표)
- **처음 설명하는 곳**: [36장 36.2.3](../part7-operations/ch36-failures-vs-production.md#3623-새로-나오는-말) · 더 읽기: [32장](../part7-operations/ch32-observability.md)
- **오해하기 쉬운 점**: 12장이 문서의 틱 지연 SLO 서술이 어긋난다고 짚었다.

#### StateVersion

- **정의**: DB 행의 낙관적 동시성 번호이다. 저장이 성공할 때마다 오른다.
- **상징**: `CharacterRuntime.StateVersion`, `NpcState.StateVersion`
- **처음 설명하는 곳**: [13장 13.2.2](../part4-field/ch13-player-world-model.md#1322-새로-나오는-말), [18장 18.2.2](../part4-field/ch18-transition-leave-save.md#1822-새로-나오는-말) · 더 읽기: [27장 27.2.4](../part6-concurrency/ch27-single-writer-lease-epoch.md#2724-새로-나오는-말)
- **오해하기 쉬운 점**: `SnapshotVersion`(시야 동기화용)과 다른 것이다. 같은 writer 안에서 겹친 저장을 막고, 낡은 writer는 `OwnerEpoch`가 막는다.

### T

#### Task / 관측(observe)

- **정의**: Task는 아직 끝나지 않았을 수 있는 일을 가리키는 객체이고, 관측은 그 예외를 누군가 읽는 것이다. 읽히지 않은 예외는 사라진다.
- **상징**: `ObservedTaskExtensions.Observe`
- **처음 설명하는 곳**: [25장 25.2.2](../part6-concurrency/ch25-async-task-cancel.md#2522-새로-나오는-말)
- **오해하기 쉬운 점**: `_savesInFlight`처럼 관측되지 않는 Task가 있다. 예외가 나면 그 캐릭터의 주기 저장이 멈춘다(25장).

#### TTL(time to live)

- **정의**: 키가 자동으로 사라질 때까지 남은 시간이다. `EX`는 초, `PX`는 밀리초로 지정한다.
- **상징**: 거의 모든 Redis 키
- **처음 설명하는 곳**: [2장](../part1-start/ch02-server-basics.md) · 더 읽기: [9장 9.2.3](../part3-entry/ch09-redis-ticket.md#923-새로-나오는-말)
- **오해하기 쉬운 점**: 키마다 TTL이 다르다. 입장 티켓은 30초(10장), 인계 기록은 12초(11장)처럼 쓰임새에 맞춰 정한다.

### U

#### UPSERT

- **정의**: 있으면 갱신(`UPDATE`), 없으면 삽입(`INSERT`)이다.
- **상징**: `GameDataImporter.UpsertAsync`
- **처음 설명하는 곳**: [23장 23.2.2](../part5-content/ch23-data-pipeline.md#2322-새로-나오는-말)
- **오해하기 쉬운 점**: 삭제는 전파하지 않는다. CSV에서 줄을 지워도 DB에는 남는다.

### W

#### write-behind

- **정의**: 상태를 메모리에서 먼저 바꾸고 DB에는 주기적으로 나중에 쓰는 방식이다.
- **상징**: `Field:SaveIntervalSeconds`(5초)
- **처음 설명하는 곳**: [18장 18.2.2](../part4-field/ch18-transition-leave-save.md#1822-새로-나오는-말) · 더 읽기: [13장](../part4-field/ch13-player-world-model.md)
- **오해하기 쉬운 점**: 경험치는 write-behind가 아니다. 보상 트랜잭션이 즉시 기록한다. 위치·상태가 5초 주기로 저장된다.

#### writer lease

- **정의**: 캐릭터 DB 상태를 고칠 수 있는 Field의 시한부 권리이다.
- **상징**: DB `CharacterRuntime.OwnerId`, `LeaseExpiresAtUnixMs`
- **처음 설명하는 곳**: [10장 10.2.2](../part3-entry/ch10-gateway-field-entry.md#1022-새로-나오는-말) · 더 읽기: [27장 27.2.4](../part6-concurrency/ch27-single-writer-lease-epoch.md#2724-새로-나오는-말)
- **오해하기 쉬운 점**: 계정 lease(Gateway가 잡는 접속 권리)와 맵 lease(NPCServer가 잡는 NPC 소유권)와 다른 층이다.

## A.4 이 용어집을 만든 방법과 검증

- 표제어 114개. 각 장의 "새로 나오는 말" 표(2장, 4~36장)에서 후보 351행을 뽑아 중복을 합치고, 이 책을 읽는 데 필요한 핵심만 남겼다.
- 장·절 링크는 책 원고의 실제 헤더를 읽어 만든 앵커이며, 없는 헤더는 스크립트가 오류로 멈추게 했다.
- 상징의 식별자(타입·키·파일 이름)는 저장소 소스(`*.cs`, `*.sql`, `*.ps1`, `*.json`, `*.csv`)에 실제로 나오는지 스크립트로 확인했다. 확인에 실패한 항목은 0개다.
- "오해하기 쉬운 점"의 숫자와 사실은 해당 장이 직접 실행하거나 코드에서 확인한 값이다. 이 부록에서 새로 재현하지는 않았다.

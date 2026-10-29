# 부록 D. 코드 읽기 지도

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 주제 하나마다 **먼저 열 파일**, **확인할 테스트**, **이 책의 장**을 짝지었다. 이 책의 7부 구성(1~36장) 전체를 주제별로 찾아볼 수 있다. 표에 적은 파일·테스트 클래스·검사 함수·스크립트는 스크립트로 실제 존재를 확인했다.

## D.1 읽는 법

- **먼저 열 파일**은 그 주제의 핵심을 가장 짧게 보여 주는 곳이다. `파일 (`심볼`)`은 그 심볼이 파일 안에 있음을 확인한 것이다.
- **확인할 테스트**는 네 종류다. 단위 테스트(`tests/UnitTests`의 클래스), 구현 검사(`tests/ImplementationChecks`의 함수), 종단 검사(`tests/EndToEndChecks`의 함수), 스크립트(`tools/…`). 자동 테스트가 없는 주제는 "없다"고 적고 그 근거 장을 붙였다. 테스트가 없다는 것은 35장 35.3.1이 `tests/`를 검색해 확인한 것이다.
- 단위 테스트는 `dotnet test tests/UnitTests`로 서버를 띄우지 않고 돈다. 구현 검사·종단 검사는 Redis나 DB, 때로는 서버 프로세스가 필요하다(35장 35.2.3).

## D.2 처음 읽는 사람을 위한 경로 세 가지

### 30분 경로 — 요청 하나의 길을 훑는다

1. [3장](../part1-start/ch03-architecture.md)에서 서버 여섯 종의 책임을 그림으로 본다.
2. [36장 36.8.1](../part7-operations/ch36-failures-vs-production.md#3681-한-번의-여정으로-보는-지도)의 "한 번의 여정" 지도로 로그인에서 이동까지를 한 번에 본다.
3. [4장 4.2.4](../part2-network/ch04-packets.md#424-패킷이-지나는-층)의 그림으로 패킷 하나가 지나는 층을 본다.
4. 코드는 네 곳만 연다: `SharedProtocol/PacketHeader.cs`(6바이트 헤더), `GatewayServer/Handlers/FieldAdmissionProcessor.cs`의 `Begin`(입장 시작), `FieldServer/World/FieldRuntime.cs`의 `RunTick`(한 틱), `DBWorkerServer/CharacterRepository.cs`의 `OwnerEpoch`(저장이 어떻게 거절되는가).

### 반나절 경로 — 한 캐릭터가 걷는 길을 따라간다

1. 환경 준비와 서버 기동: [1장](../part1-start/ch01-welcome.md).
2. 통신: [4장](../part2-network/ch04-packets.md)의 큰 그림(4.2)과 [5장](../part2-network/ch05-connection-crypto.md)의 핸드셰이크 시퀀스.
3. 입장: [10장](../part3-entry/ch10-gateway-field-entry.md) 전체를 따라가며 `FieldAdmissionProcessor`의 성공 경로를 먼저 읽고, 각 `catch`가 무엇을 반납하는지 본다.
4. 루프: [12장](../part4-field/ch12-tick-loop.md)과 [13장](../part4-field/ch13-player-world-model.md)으로 `FieldRuntime.RunTick`과 `PlayerState`를 읽는다.
5. 이동·시야: [14장](../part4-field/ch14-map-movement.md), [16장](../part4-field/ch16-aoi.md).
6. 일관성의 핵심 하나: [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)의 펜싱 시퀀스. 그다음 [24장](../part6-concurrency/ch24-thread-model.md)의 스레드 지도로 "누가 어느 스레드에서 도는가"를 본다.
7. 직접 해 보기는 각 장 끝의 실습 중 [4장 4.7](../part2-network/ch04-packets.md#47-직접-해-보기)의 실습 1, 12장 실습 2(틱 지표), 16장 실습 2(패킷 크기), 27장 실습 2(두 writer 시뮬레이션)를 고른다. 장은 직접 실행한 값과 코드에서 도출한 값을 구분해 표시했으니 그 표시를 따른다.

### 1주 경로 — 부 단위로 하루씩

| 날 | 읽을 곳 | 코드와 테스트 | 직접 해 볼 것 |
| --- | --- | --- | --- |
| 1 | 1부 [1장](../part1-start/ch01-welcome.md)~[3장](../part1-start/ch03-architecture.md) | `Start-Servers.ps1`로 전체 기동, `TestClient`로 접속 | 서버 여섯 종의 헬스 주소를 열어 본다 |
| 2 | 2부 [4장](../part2-network/ch04-packets.md)~[6장](../part2-network/ch06-shared-libraries.md) | `PacketHeaderTests`, `ClientLinkSecurityTests` | 4장 실습 1~2로 패킷을 16진수로 읽는다 |
| 3 | 3부 [7장](../part3-entry/ch07-login-account.md)~[11장](../part3-entry/ch11-session-lifecycle.md) | `FieldAdmissionTests`, `ClientAccessTests`, 종단 검사 입장 시나리오 | 같은 계정으로 두 번 입장해 본다 |
| 4 | 4부 [12장](../part4-field/ch12-tick-loop.md)~[18장](../part4-field/ch18-transition-leave-save.md) | `FieldWorldTickTests`, `AoiTests`, `FieldRuntimeLeaveTests` | 12장 실습 2(틱 지표 보기), 16장 실습 2(패킷 크기 재기) |
| 5 | 5부 [19장](../part5-content/ch19-combat-growth.md)~[23장](../part5-content/ch23-data-pipeline.md) | `CombatStatTests`, `SkillCatalogTests`, `tools/DataPipeline` | [23장 23.7](../part5-content/ch23-data-pipeline.md#237-직접-해-보기)의 실습 1~2(행 추가와 검증이 잡는 실수) |
| 6 | 6부 [24장](../part6-concurrency/ch24-thread-model.md)~[29장](../part6-concurrency/ch29-concurrency-bugs.md) | 구현 검사 `VerifyDbWorkerReplayAndOwnershipAsync`, DB 계약 검사 | 27장 실습 2(두 writer 시뮬레이션), 29장 실습 1(지연 주입으로 check-then-act 재현) |
| 7 | 7부 [30장](../part7-operations/ch30-db-layer-migration.md)~[36장](../part7-operations/ch36-failures-vs-production.md) | `RelationalDatabaseOptionsTests`, `OpsRestoreTests`, `Run-Checks.ps1` | 33장 실습 2(종료 두 방식 비교)·실습 4(백업 → 파괴 → 복구), 35장 실습 2(변이 네 건) |

## D.3 주제별 지도

### 1부 시작하기

| 주제 | 먼저 열 파일 | 확인할 테스트 | 이 책 |
| --- | --- | --- | --- |
| 프로젝트 둘러보기와 서버 한꺼번에 띄우기 | `README.md`<br>`tools/local/Start-Servers.ps1`<br>`TestClient/Program.cs` | `tools/local/Run-Checks.ps1` | [1장](../part1-start/ch01-welcome.md) |
| 서버 권위와 틱의 감각 | `FieldServer/World/FieldWorld.cs` (`TickPeriod`)<br>`FieldServer/World/FieldRuntime.cs` (`ExecuteAsync`) | `FieldWorldTickTests`<br>`PlayerInputTests` | [2장](../part1-start/ch02-server-basics.md) |
| 서버 여섯 종의 책임과 경계 | `book/part1-start/ch03-architecture.md`<br>`MMORPG.slnx`<br>`GatewayServer/Program.cs`<br>`FieldServer/Program.cs` | 구현 검사 `VerifyServerConfigurationContracts`<br>각 서버의 `Program.cs`가 그 서버의 조립도이다. | [3장](../part1-start/ch03-architecture.md) |

### 2부 통신의 기초

| 주제 | 먼저 열 파일 | 확인할 테스트 | 이 책 |
| --- | --- | --- | --- |
| 패킷 헤더와 프레이밍 | `SharedProtocol/PacketHeader.cs`<br>`SharedProtocol/PacketFrameBuffer.cs`<br>`GatewayServer/Networking/PacketReceiveFilter.cs` | `PacketHeaderTests`<br>`ProtocolCompatibilityTests`<br>구현 검사 `VerifySharedProtocol` | [4장](../part2-network/ch04-packets.md) |
| 패킷 ID와 허용 목록 | `SharedProtocol/PacketId.cs`<br>`SharedProtocol/InternalFieldPacketId.cs`<br>`GatewayServer/Field/FieldGameConnectionManager.cs` (`ForwardableToClient`) | `ForwardAllowlistTests`<br>번호별 정리는 [부록 B](b-packet-ids.md). | [4장](../part2-network/ch04-packets.md), [4장 4.3.9](../part2-network/ch04-packets.md#439-공개-패킷과-내부-패킷-field가-만든-바이트가-클라이언트에-닿기까지) |
| 클라이언트 구간 암호화(ECDHE + AES-GCM) | `SharedProtocol/ClientLinkSecurity.cs`<br>`GatewayServer/Networking/ClientLinkHandshake.cs`<br>`SharedProtocol/ClientLinkClient.cs` | `ClientLinkSecurityTests` | [5장](../part2-network/ch05-connection-crypto.md) |
| 서버 간 TLS 지문 고정과 내부 키 | `SharedProtocol/InternalSecurity.cs`<br>`SharedProtocol/InternalKeyRing.cs`<br>`SharedProtocol/PinnedHttpClient.cs` | `InternalSecurityTests`<br>`InternalKeyRingTests`<br>`PinnedHttpClientTests` | [5장](../part2-network/ch05-connection-crypto.md), [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| 공통 라이브러리와 프로젝트 의존 | `Directory.Packages.props`<br>`SharedProtocol/SharedProtocol.csproj`<br>`MMORPG.slnx` | 참조 규칙을 검사하는 테스트는 없다(6장 6.4.2) | [6장](../part2-network/ch06-shared-libraries.md) |

### 3부 입장까지

| 주제 | 먼저 열 파일 | 확인할 테스트 | 이 책 |
| --- | --- | --- | --- |
| 계정 생성과 로그인(HTTP) | `LoginServer/Program.cs`<br>`LoginServer/Api/Controllers/LoginController.cs`<br>`LoginServer/Application/Services/LoginService.cs`<br>`LoginServer/Domain/Security.cs` | `LoginInputValidationTests`<br>`LoginLockoutTests`<br>`PasswordHashTests`<br>`CheckAuthenticatedUserTests` | [7장](../part3-entry/ch07-login-account.md) |
| 월드·캐릭터 생성과 선택 | `LoginServer/Application/Services/CreateCharacterService.cs`<br>`CharacterInfoServer/CharacterInfoService.cs`<br>`DBWorkerServer/CharacterRepository.cs` | 구현 검사 `VerifyCharacterCacheFailureAndRaceAsync`<br>구현 검사 `VerifyDbWorkerReplayAndOwnershipAsync` | [8장](../part3-entry/ch08-world-character.md) |
| Redis 토큰·티켓·계정 lease | `LoginServer/Infrastructure/Redis/RedisStore.cs`<br>`GatewayServer/Redis/RedisTokenStore.cs`<br>`LoginServer/Infrastructure/Redis/RedisKeys.cs`<br>`SharedProtocol/MessageSigner.cs` | `ClientAccessTests`<br>`EnterFieldQueueControllerTests`<br>구현 검사 `VerifyRedisValueSigning`<br>Lua 소비 스크립트의 자동 테스트는 없다(9장) | [9장](../part3-entry/ch09-redis-ticket.md) |
| Gateway 접속과 Field 입장 | `GatewayServer/Handlers/LoginHandler.cs`<br>`GatewayServer/Handlers/FieldAdmissionProcessor.cs` (`Begin`)<br>`FieldServer/AdmissionRegistry.cs`<br>`FieldServer/World/FieldRuntime.cs` (`JoinAsync`) | `FieldAdmissionTests`<br>구현 검사 `VerifyAdmissionRegistry`<br>종단 검사 `VerifyGatewayEntryAndLeaveAsync`<br>종단 검사 `VerifySingleTicketConsumptionAsync` | [10장](../part3-entry/ch10-gateway-field-entry.md) |
| 재접속·인계·접속 대기열 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs` (`HandoverWaitSeconds`)<br>`GatewayServer/Redis/HandoverStore.cs`<br>`GatewayServer/Handlers/GatewayDrainService.cs`<br>`LoginServer/Api/Controllers/EnterFieldQueueController.cs` | `GatewayLifecycleTests`<br>종단 검사 `ResumeGatewayEntryAsync`<br>`tools/local/Invoke-GatewayHandoverCheck.ps1`<br>세션 수명(`_detached`·인계)을 이름으로 가리키는 단위 테스트는 없다(35장 35.3.1). | [11장](../part3-entry/ch11-session-lifecycle.md) |

### 4부 필드 안의 세계

| 주제 | 먼저 열 파일 | 확인할 테스트 | 이 책 |
| --- | --- | --- | --- |
| 고정 틱 게임 루프 | `FieldServer/World/FieldRuntime.cs` (`RunTick`)<br>`FieldServer/World/FieldWorld.cs` (`Tick`) | `FieldWorldTickTests`<br>`FieldRuntimeResilienceTests` | [12장](../part4-field/ch12-tick-loop.md) |
| 플레이어 상태와 월드 모델 | `FieldServer/World/PlayerState.cs`<br>`FieldServer/World/FieldNpc.cs`<br>`FieldServer/World/FieldWorld.cs` | `PlayerInputTests`<br>`PlayerDeathTests`<br>`FieldWorldSaveScheduleTests` | [13장](../part4-field/ch13-player-world-model.md) |
| 맵 데이터·이동·충돌 | `SharedWorld/MapCatalog.cs`<br>`SharedWorld/MapDefinition.cs`<br>`data/maps/1-village.json`<br>`FieldServer/World/FieldWorld.cs` (`ApplyMove`) | `MapCatalogTests`<br>`PlayerInputTests` | [14장](../part4-field/ch14-map-movement.md) |
| 클라이언트 예측·보정·보간 | `TestClient/Scenes/FieldScene.cs` (`Reconcile`)<br>`TestClient/Networking/OnlineVision.cs` (`Interpolate`) | 예측·보정을 이름으로 가리키는 단위 테스트는 없다. 종단 이동·보정은 `tests/EndToEndChecks`가 본다(35장 35.3.1) | [15장](../part4-field/ch15-client-prediction.md) |
| 시야(AOI) | `FieldServer/World/SpatialGrid.cs`<br>`FieldServer/World/AoiPublisher.cs`<br>`FieldServer/World/SessionVision.cs`<br>`SharedProtocol/AoiPackets.cs` | `AoiTests` | [16장](../part4-field/ch16-aoi.md) |
| NPC(Field의 FieldNpc와 NPCServer) | `FieldServer/World/FieldNpc.cs`<br>`FieldServer/World/NpcTypeCatalog.cs`<br>`NPCServer/Simulation/NpcLoop.cs`<br>`NPCServer/Simulation/NpcState.cs` | `FieldNpcTests`<br>`NpcVisualProtocolTests` | [17장](../part4-field/ch17-npc.md) |
| 맵 전이·채널 변경·퇴장과 저장 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs` (`TransferAsync`)<br>`FieldServer/World/FieldRuntime.cs` (`PrepareTransferAsync`)<br>`FieldServer/World/FieldRuntime.cs` (`LeaveAsync`) | `FieldRuntimeLeaveTests`<br>`FieldRuntimeUrgentSaveTests`<br>구현 검사 `VerifyBoundedQueuesAndTransferCancellationAsync`<br>`prepare`·`commit`·`activate`와 `TransferAsync`의 단위 테스트는 없다(18장). | [18장](../part4-field/ch18-transition-leave-save.md) |

### 5부 콘텐츠

| 주제 | 먼저 열 파일 | 확인할 테스트 | 이 책 |
| --- | --- | --- | --- |
| 전투와 성장(능력치·피해·보상) | `FieldServer/World/CombatFormula.cs`<br>`FieldServer/World/StatCatalog.cs`<br>`DBWorkerServer/CombatRepository.cs` | `CombatStatTests`<br>`PlayerDeathTests`<br>`ProgressionTests`<br>`PartyRewardTests` | [19장](../part5-content/ch19-combat-growth.md) |
| 스킬과 버프 | `FieldServer/World/SkillCatalog.cs`<br>`FieldServer/World/FieldRuntime.cs` (`AcceptSkill`)<br>`FieldServer/World/FieldRuntime.cs` (`ApplySkill`)<br>`SharedProtocol/SkillDtos.cs`<br>`SharedWorld/SkillBuffLimits.cs` | `SkillCatalogTests`<br>`PlayerSkillTests` | [20장](../part5-content/ch20-skills-buffs.md) |
| 아이템·인벤토리·장비·상점 | `FieldServer/World/FieldRuntime.cs` (`ShopAsync`)<br>`DBWorkerServer/EconomyRepository.cs`<br>`SharedProtocol/EquipmentDtos.cs` | `EquipmentAbundanceTests`<br>`ContentExpansionTests` | [21장](../part5-content/ch21-items-shop.md) |
| 퀘스트·거래·파티·채팅 | `DBWorkerServer/QuestRepository.cs`<br>`FieldServer/World/FieldRuntime.cs` (`TradeAsync`)<br>`GatewayServer/Handlers/PartyHandler.cs`<br>`GatewayServer/Handlers/ChatHandler.cs`<br>`GatewayServer/Redis/PartyStore.cs` | `ContentExpansionTests`<br>구현 검사 `VerifyPartyConcurrentJoinAsync`<br>거래·채팅·파티·퀘스트 Field 쪽 처리를 이름으로 가리키는 단위 테스트는 없다(35장 35.3.1) | [22장](../part5-content/ch22-quest-trade-party-chat.md) |
| 기획 데이터 파이프라인 | `tools/DataPipeline/Program.cs`<br>`tools/DataPipeline/GameDataSet.cs` (`Validate`)<br>`tools/DataPipeline/GameDataImporter.cs`<br>`data/master/npc_type.csv` | `AssetIntegrationTests`<br>`ContentExpansionTests` | [23장](../part5-content/ch23-data-pipeline.md) |

### 6부 멀티스레드·일관성

| 주제 | 먼저 열 파일 | 확인할 테스트 | 이 책 |
| --- | --- | --- | --- |
| 스레드 모델(전용 스레드·샤드·루프) | `GatewayServer/Networking/PacketDispatcher.cs`<br>`FieldServer/World/FieldRuntime.cs` (`OnLoopAsync`)<br>`GatewayServer/Redis/RedisProcessor.cs` | `FieldRuntimeResilienceTests`<br>`GatewayLifecycleTests` | [24장](../part6-concurrency/ch24-thread-model.md) |
| async/await·취소·정상 종료 | `SharedObservability/ObservedTaskExtensions.cs`<br>`SharedObservability/ServiceDrain.cs`<br>`FieldServer/World/FieldRuntime.cs` (`DrainAsync`) | `GatewayLifecycleTests`<br>`tools/deploy/Stop-Deployment.ps1` | [25장](../part6-concurrency/ch25-async-task-cancel.md) |
| 액터형 명령 큐와 배압 | `FieldServer/World/FieldRuntime.cs` (`MaxPendingCommands`)<br>`GatewayServer/Networking/SessionRateLimiter.cs`<br>`FieldServer/Infrastructure/DbOperationProcessor.cs`<br>`FieldServer/Infrastructure/DbLane.cs` | `SessionRateLimiterTests`<br>`DbOperationProcessorTests`<br>구현 검사 `VerifyBoundedQueuesAndTransferCancellationAsync` | [26장](../part6-concurrency/ch26-actor-queue-backpressure.md) |
| 단일 writer와 lease·epoch | `DBWorkerServer/CharacterRepository.cs` (`OwnerEpoch`)<br>`DBWorkerServer/NpcRepository.cs`<br>`FieldServer/AdmissionRegistry.cs` | 구현 검사 `VerifyDbWorkerReplayAndOwnershipAsync`<br>`FieldRuntimeLeaveTests`<br>DB 계약 검사는 `tests/ImplementationChecks/DatabaseContractVerification.cs`(35장 35.3.8). | [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md) |
| 트랜잭션·멱등·영수증 | `DBWorkerServer/CombatRepository.cs`<br>`DBWorkerServer/EconomyRepository.cs`<br>`DBWorkerServer/OperationReceiptCleanup.cs` | 구현 검사 `VerifyOperationReceiptRetentionAsync`<br>구현 검사 `VerifyDbWorkerReplayAndOwnershipAsync` | [28장](../part6-concurrency/ch28-transaction-idempotency.md) |
| 동시성 버그 사례와 검증 | `FieldServer/World/AnomalyWatch.cs`<br>`book/part7-operations/ch36-failures-vs-production.md` | `AnomalyWatchTests`<br>`FieldRuntimeResilienceTests` | [29장](../part6-concurrency/ch29-concurrency-bugs.md) |

### 7부 운영

| 주제 | 먼저 열 파일 | 확인할 테스트 | 이 책 |
| --- | --- | --- | --- |
| DB 계층과 마이그레이션 | `SharedPersistence/IDatabaseDialect.cs`<br>`SharedPersistence/RelationalDatabaseOptions.cs`<br>`tools/DatabaseMigrator/MigrationRunner.cs`<br>`database/migrations/mysql/game/0001_baseline.sql` | `RelationalDatabaseOptionsTests`<br>`SqlIdentifierQuoterTests`<br>`tools/local/Invoke-DatabaseProviderChecks.ps1` | [30장](../part7-operations/ch30-db-layer-migration.md) |
| 확장: 채널·디스커버리·샤드 | `SharedDiscovery/ServiceRegistry.cs`<br>`SharedDiscovery/ScalingAdvisor.cs`<br>`GatewayServer/Field/FieldRouteTable.cs`<br>`GatewayServer/Redis/InstanceStore.cs` | `FieldRouteTableTests`<br>`ScalingAdvisorTests`<br>구현 검사 `VerifyServiceRegistryRedundancy`<br>구현 검사 `VerifyInstanceSlotLifecycle` | [31장](../part7-operations/ch31-scale-out.md) |
| 관측: 로그·메트릭·추적·게임 로그 | `SharedObservability/GameServerLogging.cs`<br>`SharedObservability/GameServerMetrics.cs`<br>`SharedObservability/GameLogClient.cs`<br>`DBWorkerServer/GameLogWriter.cs` | `SharedObservability`를 검색하면 `tests/`에 일치하는 파일이 없다(35장 35.3.1) | [32장](../part7-operations/ch32-observability.md) |
| 배포·정상 종료·백업과 복구 | `tools/deploy/deployment.json`<br>`tools/deploy/Start-Deployment.ps1`<br>`tools/deploy/Stop-Deployment.ps1`<br>`tools/ops/Backup-Database.ps1`<br>`tools/ops/Invoke-RecoveryDrill.ps1` | `OpsRestoreTests`<br>`tools/local/Invoke-FailureRecoveryChecks.ps1` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| 보안과 치팅 대응 | `GatewayServer/Networking/SessionRateLimiter.cs`<br>`FieldServer/World/AnomalyWatch.cs`<br>`LoginServer/Api/Middleware/CheckAuthenticatedUser.cs`<br>`SharedProtocol/MessageSigner.cs`<br>`SECURITY.md` | `SessionRateLimiterTests`<br>`AnomalyWatchTests`<br>`CheckAuthenticatedUserTests`<br>구현 검사 `VerifyRedisValueSigning` | [34장](../part7-operations/ch34-security-cheat.md) |
| 테스트와 검증 체계 | `tools/local/Run-Checks.ps1`<br>`tests/UnitTests/FieldRuntimeFixture.cs`<br>`tests/ImplementationChecks/DatabaseContractVerification.cs`<br>`tests/LoadClient/LoadBot.cs` | `tools/local/Invoke-EndToEndChecks.ps1`<br>`tools/local/Invoke-LoadTest.ps1` | [35장](../part7-operations/ch35-testing.md) |
| 겪은 실패와 상용과의 거리 | `book/part7-operations/ch36-failures-vs-production.md`<br>`docs/production-gap.md`<br>`tools/local/Invoke-ProductionGapChecks.ps1` | `tools/local/Invoke-ProductionGapChecks.ps1` | [36장](../part7-operations/ch36-failures-vs-production.md) |

## D.4 큰 파일을 읽는 순서

`FieldServer/World/FieldRuntime.cs`는 1522줄이다. 위에서 아래로 입장, 입력, 클라이언트 패킷, 전투, 콘텐츠, 스킬, 맵 전이, 재개·인계, 퇴장·저장 순이고 루프(`ExecuteAsync`·`RunTick`)는 아래쪽에 있다. 아래는 이 시점의 코드에서 메서드가 시작하는 줄이다.

| 순서 | 메서드 | 줄 | 하는 일 |
| ---: | --- | ---: | --- |
| 1 | `JoinAsync` | 84 | 입장 |
| 2 | `QueueMove` | 121 | 이동 입력 큐잉 |
| 3 | `QueueClientPacketAsync` | 133 | 클라이언트 패킷 분기 |
| 4 | `AttackNpcAsync` | 252 | 전투 |
| 5 | `ShopAsync` | 515 | 콘텐츠(상점) |
| 6 | `UseSkillAsync` | 865 | 스킬 |
| 7 | `PrepareTransferAsync` | 1064 | 맵 전이 |
| 8 | `HandoverAsync` | 1139 | 인계 |
| 9 | `ResumeAsync` | 1168 | 재개 |
| 10 | `LeaveAsync` | 1242 | 퇴장·저장 |
| 11 | `ExecuteAsync` | 1297 | 루프 시작 |
| 12 | `RunTick` | 1313 | 한 틱 |
| 13 | `OnLoopAsync` | 1408 | 루프로 넘기기 |
| 14 | `PublishVision` | 1424 | 시야 |

상태를 바꾸는 코드는 모두 `OnLoopAsync`로 루프 안에 넘겨 실행하고, DB 왕복은 그 바깥에서 기다린다는 것이 읽는 열쇠이다(24장).

`GatewayServer/Handlers/FieldAdmissionProcessor.cs`는 920줄이다. 성공 경로를 먼저 따라간 뒤 각 `catch`가 무엇을 반납하는지 본다.

| 순서 | 메서드 | 줄 | 하는 일 |
| ---: | --- | ---: | --- |
| 1 | `Begin` | 180 | 입장 시작 |
| 2 | `Join` | 689 | Field 입장 호출 |
| 3 | `TransferAsync` | 563 | 전이 |
| 4 | `Disconnected` | 213 | 끊김 처리 |

## D.5 이 지도를 만든 방법

- 주제 38개. 표의 모든 파일 경로가 존재하는지, 심볼이 그 파일에 있는지, 단위 테스트 클래스가 `tests/UnitTests`에 있는지, 구현·종단 검사 함수 이름이 해당 `Program.cs`(또는 `DatabaseContractVerification.cs`)에 있는지, 스크립트가 있는지를 스크립트가 확인했다. 하나라도 없으면 생성이 멈추게 했다.
- 각 주제가 어느 테스트에 해당하는지는 35장 35.3.1의 영역별 표와 테스트 파일의 내용을 보고 골랐다. 테스트가 그 주제의 **일부만** 다룰 수 있다(예: `PlayerInputTests`는 입력 순번과 이동 입력의 PlayerState 쪽만 다룬다). 테스트 이름이 주제를 보증한다는 뜻이 아니다.
- 장 링크는 책 원고의 실제 헤더에서 만든 앵커이다.

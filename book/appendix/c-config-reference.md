# 부록 C. 설정 항목 표

> 서버 여섯 종의 `appsettings.json`과 옵션 클래스, 환경변수 키, 배포 매니페스트(`tools/deploy/deployment.json`)가 주입하는 항목을 소스에서 뽑아 표로 만들었다. 기본값은 옵션 클래스의 초기화식에서, 검증 규칙은 `Validate()` 본문에서, "읽는 곳"은 소스 검색으로 확인했다.

## C.1 이 표를 만든 방법

- **속성 추출**: 옵션 클래스 여섯 개(`GatewayOptions`, `FieldOptions`, `DbWorkerOptions`, `NpcOptions`, `CharacterInfoOptions`, `ClientAccessOptions`)에서 `public T Name { get; set; } = 기본값;` 모양의 속성을 정규식으로 뽑았다. 클래스 안으로 범위를 좁혀, 같은 파일의 `FieldRouteOptions`처럼 설정이 아닌 클래스의 속성은 뺐다.
- **appsettings 값**: 서버별 `appsettings.json`을 읽어 `섹션:키`로 펼친 뒤 대조했다. 값이 `—`이면 파일에 없고 코드 기본값이 쓰인다.
- **검증 규칙**: 각 `Validate()` 본문을 읽고 속성이 들어간 조건을 정리했다. 스크립트가 본문에서 속성별 조각을 뽑아 주었고(`Port is < 1 or > 65535` 같은 식), 문장은 사람이 다듬어 다시 대조했다.
- **읽는 곳**: 각 속성에 대해 `options.이름`, `options.Value.이름`, `gateway.이름` 같은 접근을 해당 서버 프로젝트에서 찾아 첫 위치를 적었다. `Name`·`WorldId`·`Redis`처럼 다른 클래스에도 있는 이름은 읽는 줄을 직접 열어 확인했다. **찾지 못한 속성은 "읽는 곳 없음"**으로 표시한다.
- **다루는 장**: 책 본문에서 `섹션:키`, `섹션__키`, `클래스.키` 형태나 역따옴표로 감싼 속성 이름이 나온 횟수를 세어 많은 장을 최대 둘 골랐다. 일반적인 이름(`Name`, `Port`, `Redis` 등)은 정확한 표기가 있을 때만 센다.
- **재현**: 추출 스크립트는 저장소 밖 작업 폴더에서 돌렸고 이 저장소에는 올리지 않았다. 위 규칙은 `grep -rn "options\.이름" 서버폴더 --include=*.cs`로 손쉽게 되풀이할 수 있다.

환경변수는 .NET 설정 규약에 따라 `__`(밑줄 둘)가 `:`를 대신한다. `Gateway__FieldInternalKey`는 `Gateway:FieldInternalKey`와 같은 키다. 환경변수가 `appsettings.json`을 이긴다(`deployment.json`의 `$comment`가 밝힌다).

## C.2 Gateway — `Gateway` 섹션 (`GatewayOptions.cs`)

`GatewayServer/GatewayOptions.cs`의 `GatewayOptions`. 속성 34개. `Validate()`가 있다(`GatewayOptions.cs:121`).

| 키 | 형식 | appsettings.json | 코드 기본값 | 의미 | 검증 | 읽는 곳 | 다루는 장 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `Gateway:Name` | `string` | `"GatewayServer"` | (없음; 형식 기본값) | SuperSocketLite 서버 이름(`ServerConfig.Name`) | 검증 없음 | `GatewayNetworkServer.cs:129` | — |
| `Gateway:Port` | `int` | `25215` | (없음; 형식 기본값) | 클라이언트가 접속하는 TCP 포트. `/metrics`·`/health`를 여는 관리 포트는 `Port + 1000`(`AdminPort`) | 1~65535 밖이면 기동 실패 | `GatewayNetworkServer.cs:131` | [5장](../part2-network/ch05-connection-crypto.md) |
| `Gateway:MaxConnectionNumber` | `int` | `2000` | (없음; 형식 기본값) | 동시 접속 상한. SuperSocketLite 설정과 `UserManager`의 최대 사용자 수에 그대로 쓴다 | 검증 없음 | `UserManager.cs:16` | [5장](../part2-network/ch05-connection-crypto.md) |
| `Gateway:MaxRequestLength` | `int` | `8192` | (없음; 형식 기본값) | 게임 프레임 최대 길이(바이트). 봉인 겉봉 몫(`ClientLinkCipher.Overhead`)을 더해 SuperSocketLite에 넘긴다 | 검증 없음 | `GatewayNetworkServer.cs:136` | [4장](../part2-network/ch04-packets.md), [5장](../part2-network/ch05-connection-crypto.md) |
| `Gateway:ReceiveBufferSize` | `int` | `8192` | (없음; 형식 기본값) | 세션 수신 버퍼 크기(바이트) | 검증 없음 | `GatewayNetworkServer.cs:137` | [5장](../part2-network/ch05-connection-crypto.md) |
| `Gateway:SendBufferSize` | `int` | `8192` | (없음; 형식 기본값) | 세션 송신 버퍼 크기(바이트) | 검증 없음 | `GatewayNetworkServer.cs:138` | [5장](../part2-network/ch05-connection-crypto.md) |
| `Gateway:Redis` | `string` | `"127.0.0.1:6379"` | (없음; 형식 기본값) | 토큰 Redis 접속 문자열. 입장 티켓 소비·계정 lease에 쓰고, 등록소 기본 연결도 이것이다 | 비어 있으면 기동 실패 | `GatewayServer/Program.cs:92` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `Gateway:PacketThreadCount` | `int` | `4` | (없음; 형식 기본값) | 패킷 처리 샤드(전용 스레드) 수. 0 이하이면 CPU 코어 수 | 검증 없음(0 이하는 코어 수로 대체) | `PacketDispatcher.cs:44` | — |
| `Gateway:RedisThreadCount` | `int` | `2` | (없음; 형식 기본값) | Redis 조회 워커 스레드 수. 0 이하이면 2 | 검증 없음(0 이하는 2로 대체) | `RedisProcessor.cs:53` | [24장](../part6-concurrency/ch24-thread-model.md) |
| `Gateway:AuthTimeoutSeconds` | `int` | `10` | (없음; 형식 기본값) | 접속 뒤 이 시간 안에 로그인하지 못한 세션을 끊는다. 0 이하이면 10 | 검증 없음(0 이하는 10으로 대체) | `AuthTimeoutMonitor.cs:34` | [5장](../part2-network/ch05-connection-crypto.md) |
| `Gateway:PacketQueueSoftLimit` | `int` | `10000` | (없음; 형식 기본값) | 샤드 큐 하나가 이 개수를 넘으면 유입 세션을 끊는다. 0 이하이면 10000 | 검증 없음(0 이하는 10000으로 대체) | `PacketDispatcher.cs:50` | — |
| `Gateway:WorldId` | `int` | `1` | (없음; 형식 기본값) | 이 Gateway가 맡는 월드. `ServiceIdentity:WorldId`와 다르면 기동 실패 | 0 이하이면 기동 실패 | `GatewayServer/Program.cs:41` | — |
| `Gateway:DbWorkerUrl` | `string` | `"http://127.0.0.1:25213/"` | (없음; 형식 기본값) | DBWorker 주소. 게임 로그와 친구·길드·랭킹 호출에 쓴다. 등록소에 `db-worker`가 있으면 그 주소가 우선이고 이 값은 대체값이다 | 절대 URI가 아니면 기동 실패 | `GatewayServer/Program.cs:98` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `Gateway:DbWorkerInternalKey` | `string` | — | (없음; 형식 기본값) | DBWorker를 부를 때 내미는 내부 키(호출자 역할 `gateway`). 파일에 두지 않고 환경변수로 준다 | 비어 있으면 기동 실패 | `GatewayServer/Program.cs:103` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `Gateway:FieldInternalKey` | `string` | — | (없음; 형식 기본값) | Field를 부를 때 내미는 내부 키. Field의 `Field:InternalKeys:gateway`와 짝이다 | 비어 있으면 기동 실패 | `FieldGameConnectionManager.cs:149` | [5장](../part2-network/ch05-connection-crypto.md), [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `Gateway:TicketSigningKey` | `string` | — | (없음; 형식 기본값) | 입장 티켓의 서명 키. Login이 티켓 값 뒤에 붙인 HMAC-SHA256을 이 키로 확인한다. Login의 `Security:TicketSigningKey`와 같은 값이어야 한다. 환경변수로 준다 | 비어 있으면 기동 실패 | `RedisTokenStore.cs:30` | [9장](../part3-entry/ch09-redis-ticket.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `Gateway:OpsBusKey` | `string` | — | (없음; 형식 기본값) | 운영 명령(Pub/Sub)의 서명 키. Login이 서명해 보내고 Gateway의 `OpsSubscriber`가 확인한다. Login의 `Security:OpsBusKey`와 같은 값 | 비어 있으면 기동 실패 | `OpsSubscriber.cs:35` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `Gateway:GatewayBusKey` | `string` | — | (없음; 형식 기본값) | 채팅·파티 방송(Pub/Sub)과 파티 알림의 서명 키. Gateway끼리만 공유한다 | 비어 있으면 기동 실패 | `ChatHandler.cs:33`, `ChatSubscriber.cs:32`, `PartyStore.cs:26`, `PartySubscriber.cs:30` | [22장](../part5-content/ch22-quest-trade-party-chat.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `Gateway:FieldAdmissionQueueCapacity` | `int` | `10000` | (없음; 형식 기본값) | Field 입장 명령 큐 상한 | 0 이하이면 기동 실패 | `FieldAdmissionProcessor.cs:99` | [10장](../part3-entry/ch10-gateway-field-entry.md) |
| `Gateway:FieldAdmissionWorkerCount` | `int` | `2` | (없음; 형식 기본값) | 입장 워커 전용 스레드 수(1 미만이면 1) | 0 이하이면 기동 실패 | `FieldAdmissionProcessor.cs:105` | [24장](../part6-concurrency/ch24-thread-model.md) |
| `Gateway:FieldAdmissionTimeoutSeconds` | `int` | `3` | (없음; 형식 기본값) | Field 입장 HTTP 호출 시한(초). 1~30으로 제한해 쓴다 | 0 이하이면 기동 실패 | `FieldAdmissionProcessor.cs:103` | [18장](../part4-field/ch18-transition-leave-save.md) |
| `Gateway:FieldRenewIntervalSeconds` | `int` | `5` | (없음; 형식 기본값) | Field·계정 lease 갱신 타이머 주기(초). 1 미만이면 1 | 0 이하이면 기동 실패 | `FieldAdmissionProcessor.cs:112` | [9장](../part3-entry/ch09-redis-ticket.md) |
| `Gateway:FieldRenewConfirmationSeconds` | `int` | `10` | (없음; 형식 기본값) | 이름은 "갱신 확인 대기"지만 **읽는 곳이 없다**. 검증만 받는 죽은 설정이다(27장) | 0 이하이거나 `AccountLeaseSeconds` 이상이면 기동 실패 | **읽는 곳 없음** | [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md), [36장](../part7-operations/ch36-failures-vs-production.md) |
| `Gateway:AccountLeaseSeconds` | `int` | `20` | `20` | 계정 lease 시한(초). `RedisTokenStore`가 5~120으로 제한해 쓴다 | (`FieldRenewConfirmationSeconds`가 이 값보다 작아야 한다) | `RedisTokenStore.cs:29` | [9장](../part3-entry/ch09-redis-ticket.md), [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md) |
| `Gateway:HandoverWaitSeconds` | `int` | `8` | `8` | 내려갈 때 넘긴 입장이 다른 Gateway에 이어받히기를 기다리는 시간(초) | 0~30 밖이면 기동 실패 | `FieldAdmissionProcessor.cs:365` | [11장](../part3-entry/ch11-session-lifecycle.md), [18장](../part4-field/ch18-transition-leave-save.md) |
| `Gateway:ResumeGraceSeconds` | `int` | — | `60` | 끊긴 세션을 이어 붙일 수 있는 시간(초). 그동안 캐릭터는 월드에 남는다. **실제로 읽히는 쪽은 Gateway 설정이다** | 0~600 밖이면 기동 실패 | `FieldAdmissionProcessor.cs:217` | [11장](../part3-entry/ch11-session-lifecycle.md), [36장](../part7-operations/ch36-failures-vs-production.md) |
| `Gateway:MoveInputRatePerSecond` | `int` | — | `30` | 세션 하나가 초당 보낼 수 있는 이동 입력 수(`Move` 종류). Field의 `PlayerState.MaxInputsPerSecond`(30)보다 크면 안 된다. 크면 Gateway를 통과한 정상 입력이 Field에서 한도 위반으로 쌓여 이동이 막힌다. 예전 기본값은 40이었다 | 1 미만이면 기동 실패 | `SessionRateLimiter.cs:96` | [14장](../part4-field/ch14-map-movement.md) |
| `Gateway:ActionRatePerSecond` | `int` | — | `20` | 세션 하나가 초당 보낼 수 있는 행동 요청 수(`Action` 종류) | 1 미만이면 기동 실패 | `SessionRateLimiter.cs:97` | [19장](../part5-content/ch19-combat-growth.md) |
| `Gateway:QueryRatePerSecond` | `int` | — | `5` | 세션 하나가 초당 보낼 수 있는 조회 요청 수(`Query` 종류) | 1 미만이면 기동 실패 | `SessionRateLimiter.cs:98` | — |
| `Gateway:ChatRatePerSecond` | `int` | — | `2` | 세션 하나가 초당 보낼 수 있는 채팅 수(`Chat` 종류) | 1 미만이면 기동 실패 | `SessionRateLimiter.cs:99` | — |
| `Gateway:BannedWords` | `List<string>` | — | `[]` | 채팅에서 `*`로 가릴 낱말 목록(대소문자 무시). 기본은 빈 목록이라 꺼져 있다 | 검증 없음 | `ChatHandler.cs:94` | [22장](../part5-content/ch22-quest-trade-party-chat.md) |
| `Gateway:RateLimitViolationsBeforeClose` | `int` | — | `200` | 속도 한도를 이만큼 넘긴 세션은 끊는다 | 1 미만이면 기동 실패 | `SessionRateLimiter.cs:50` | [4장](../part2-network/ch04-packets.md) |
| `Gateway:RateLimitViolationWindowSeconds` | `int` | — | `60` | 위반 횟수를 세는 시간 창(초) | 1 미만이면 기동 실패 | `SessionRateLimiter.cs:94` | [14장](../part4-field/ch14-map-movement.md) |
| `Gateway:FieldDiscoveryIntervalSeconds` | `int` | `3` | `3` | 등록소(Redis)를 다시 읽어 Field 라우트를 갱신하는 주기(초). 1~60으로 제한해 쓴다 | 1~60 밖이면 기동 실패 | `FieldRouteDiscovery.cs:32` | [31장](../part7-operations/ch31-scale-out.md) |

## C.3 Field — `Field` 섹션 (`FieldOptions.cs`)

`FieldServer/FieldOptions.cs`의 `FieldOptions`. 속성 25개. `Validate()`가 있다(`FieldOptions.cs:69`).

| 키 | 형식 | appsettings.json | 코드 기본값 | 의미 | 검증 | 읽는 곳 | 다루는 장 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `Field:WorldId` | `int` | `1` | (없음; 형식 기본값) | 이 Field가 속한 월드. `ServiceIdentity:WorldId`와 다르면 기동 실패 | 0 이하이면 기동 실패 | `AdmissionRegistry.cs:62` | — |
| `Field:ChannelId` | `int` | `1` | (없음; 형식 기본값) | 이 Field가 맡은 채널 번호(같은 맵의 사본 번호) | 0 이하이면 기동 실패 | `AdmissionRegistry.cs:62` | [31장](../part7-operations/ch31-scale-out.md) |
| `Field:MapId` | `int` | `1` | (없음; 형식 기본값) | 이 Field의 기본 맵. 입장 때 `ServedMapIds` 안인지 본다 | 0 이하이거나 `ServedMapIds`에 없으면 기동 실패 | `AdmissionRegistry.cs:33` | [31장](../part7-operations/ch31-scale-out.md) |
| `Field:SpawnX` | `float` | `1312` | (없음; 형식 기본값) | 이 맵의 기본 시작 X(픽셀) | 유한한 수가 아니면 기동 실패 | `AdmissionRegistry.cs:34` | — |
| `Field:SpawnY` | `float` | `896` | (없음; 형식 기본값) | 이 맵의 기본 시작 Y(픽셀) | 유한한 수가 아니면 기동 실패 | `AdmissionRegistry.cs:34` | — |
| `Field:MaxCharacters` | `int` | `200` | (없음; 형식 기본값) | 이 Field가 받는 캐릭터 수의 정원. 점유율의 분모이기도 하다 | 1~500(`MaxCharactersCeiling`) 밖이면 기동 실패 | `AdmissionRegistry.cs:66` | [26장](../part6-concurrency/ch26-actor-queue-backpressure.md), [31장](../part7-operations/ch31-scale-out.md) |
| `Field:LeaseSeconds` | `int` | `15` | (없음; 형식 기본값) | 입장 기록(`AdmissionRegistry`)이 갱신 없이 살아 있는 시한(초). 지나면 만료 정리 대상이다 | 0 이하이면 기동 실패 | `AdmissionRegistry.cs:195` | [18장](../part4-field/ch18-transition-leave-save.md), [25장](../part6-concurrency/ch25-async-task-cancel.md) |
| `Field:CleanupIntervalSeconds` | `int` | `1` | (없음; 형식 기본값) | 만료된 입장 기록을 치우는 주기(초) | 0 이하이면 기동 실패 | `AdmissionCleanupService.cs:9` | [10장](../part3-entry/ch10-gateway-field-entry.md) |
| `Field:ServedMapIds` | `List<int>` | `[1]` | `[]` | 이 Field 프로세스가 서빙하는 맵 번호 목록. `MapId`를 포함해야 한다 | 비었거나, `MapId`가 없거나, 0 이하 값이 있거나, 중복이 있으면 기동 실패 | `AdmissionRegistry.cs:224` | [17장](../part4-field/ch17-npc.md), [31장](../part7-operations/ch31-scale-out.md) |
| `Field:DbWorkerUrl` | `string` | `"http://127.0.0.1:25213/"` | `string.Empty` | DBWorker 주소. 등록소에 `db-worker`가 있으면 그 주소가 우선이고 이 값은 대체값이다 | 절대 URI가 아니면 기동 실패 | `FieldServer/Program.cs:60` | [25장](../part6-concurrency/ch25-async-task-cancel.md) |
| `Field:DbWorkerInternalKey` | `string` | — | `string.Empty` | DBWorker를 부를 때 내미는 내부 키(호출자 역할 `field`). 환경변수로 준다 | 비어 있으면 기동 실패 | `FieldServer/Program.cs:94` | [17장](../part4-field/ch17-npc.md), [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `Field:SaveIntervalSeconds` | `int` | `5` | `5` | 캐릭터별 저장 겸 writer lease 갱신 주기(초). 첫 저장 시각은 캐릭터마다 흩는다 | 1~30 밖이면 기동 실패 | `FieldWorld.cs:18` | [25장](../part6-concurrency/ch25-async-task-cancel.md) |
| `Field:SaveWorkers` | `int` | — | `2` | 저장 레인의 동시 소비자 수 | 1~8 밖이면 기동 실패 | `DbOperationProcessor.cs:84` | [24장](../part6-concurrency/ch24-thread-model.md), [26장](../part6-concurrency/ch26-actor-queue-backpressure.md) |
| `Field:GameTcpPort` | `int` | `25219` | `25219` | Gateway가 링크로 붙는 TCP 포트(`FieldGameServer`) | 1~65535 밖이면 기동 실패 | `FieldServer/Program.cs:73` | [31장](../part7-operations/ch31-scale-out.md) |
| `Field:Redis` | `string` | `"127.0.0.1:6379"` | `string.Empty` | 등록소가 쓰는 Redis 주소. 게임 상태는 Redis에 두지 않고 자기 주소를 알리는 데만 쓴다 | 비어 있으면 기동 실패 | `FieldServer/Program.cs:53` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `Field:AdvertiseHost` | `string` | `"127.0.0.1"` | `"127.0.0.1"` | 다른 서버가 이 프로세스를 부를 때 쓸 호스트 이름(등록소에 올리는 주소) | 비어 있으면 기동 실패 | `FieldServer/Program.cs:71` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `Field:ReviveWaitSeconds` | `int` | — | `5` | 죽은 뒤 부활 요청을 받아 주기까지 기다리는 시간(초). 부활은 클라이언트가 요청한다 | 0~300 밖이면 기동 실패 | `FieldRuntime.cs:63` | [19장](../part5-content/ch19-combat-growth.md) |
| `Field:DeferredItemLifetimeMs` | `int` | — | `5000` | 주인 Gateway가 가져가지 않은 큐 항목을 붙잡아 두는 시간(ms). 지나면 버린다 | 1~60,000 밖이면 기동 실패 | `FieldRuntime.cs:62` | [16장](../part4-field/ch16-aoi.md) |
| `Field:SectorSize` | `int` | `512` | `DefaultSectorSize` | 공간 격자 섹터 한 변(픽셀). 타일 64픽셀 기준 8칸 | 64~8192 밖이면 기동 실패 | `FieldWorld.cs:24` | [16장](../part4-field/ch16-aoi.md) |
| `Field:AoiRadius` | `int` | `1` | `1` | 내 섹터에서 몇 칸까지를 시야로 보는가. 1이면 3×3 섹터 | 0~8 밖이면 기동 실패 | `AoiPublisher.cs:64` | [16장](../part4-field/ch16-aoi.md) |
| `Field:NearRadius` | `float` | `640` | `640f` | 이 거리(픽셀) 안의 엔티티는 매 주기, 밖은 `FarUpdateIntervalCycles` 주기마다 보낸다 | 유한하지 않거나 음수이면 기동 실패 | `AoiPublisher.cs:148` | [16장](../part4-field/ch16-aoi.md) |
| `Field:AoiIntervalTicks` | `int` | `2` | `2` | 시야 갱신 주기를 게임 틱 수로 센다. 2틱 = 100ms | 1~20 밖이면 기동 실패 | `FieldRuntime.cs:1338` | [12장](../part4-field/ch12-tick-loop.md), [16장](../part4-field/ch16-aoi.md) |
| `Field:FarUpdateIntervalCycles` | `int` | `5` | `5` | 먼 엔티티를 이 시야 주기마다 한 번만 보낸다 | 1~100 밖이면 기동 실패 | `AoiPublisher.cs:105` | [16장](../part4-field/ch16-aoi.md) |
| `Field:MaxPendingAoiPacketsPerSession` | `int` | — | `24` | 한 세션이 아직 가져가지 못한 시야 패킷이 이보다 많으면 이번 주기를 건너뛴다 | 3~1000 밖이면 기동 실패 | `FieldRuntime.cs:1431` | [16장](../part4-field/ch16-aoi.md) |
| `Field:ResumeGraceSeconds` | `int` | `60` | `60` | 끊긴 세션의 캐릭터를 월드에 붙잡아 두는 시간이라고 주석이 말하지만 **읽는 곳이 없다**. 검증만 받는 죽은 설정이다(11장) | 0~600 밖이면 기동 실패(검증이 이 값의 유일한 사용처다) | **읽는 곳 없음** | [11장](../part3-entry/ch11-session-lifecycle.md), [36장](../part7-operations/ch36-failures-vs-production.md) |

## C.4 DBWorker — `DBWorker` 섹션 (`DbWorkerOptions.cs`)

`DBWorkerServer/DbWorkerOptions.cs`의 `DbWorkerOptions`. 속성 8개. `Validate()`가 있다(`DbWorkerOptions.cs:36`).

| 키 | 형식 | appsettings.json | 코드 기본값 | 의미 | 검증 | 읽는 곳 | 다루는 장 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `DBWorker:WorldId` | `int` | `1` | (없음; 형식 기본값) | 이 DBWorker가 맡는 월드(Game DB 한 벌). `ServiceIdentity:WorldId`와 다르면 기동 실패 | 0 이하이면 기동 실패 | `DBWorkerServer/Program.cs:22` | [30장](../part7-operations/ch30-db-layer-migration.md) |
| `DBWorker:AcceptedKeys` | `InternalKeyRing` | — (하위 키 `InternalKeys:*`는 C.8) | `InternalKeyRing.FromPairs([])` | 이 서버를 부를 수 있는 호출자 역할과 키. 설정 경로는 `DBWorker:InternalKeys:{역할}`이다 | `gateway`·`field`·`npc`·`character-info`·`ops` 다섯 역할의 키가 모두 있어야 한다 | `DBWorkerServer/Program.cs:17` | — |
| `DBWorker:WriterLeaseSeconds` | `int` | `20` | `20` | 캐릭터 writer lease 시한(초). acquire·renew 때 DB 시각 기준으로 더한다 | 5~120 밖이면 기동 실패 | `CharacterRepository.cs:166` | [17장](../part4-field/ch17-npc.md), [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md) |
| `DBWorker:InventoryCapacity` | `int` | `64` | `64` | 인벤토리 아이템 칸 수. 가득 차면 드롭이 버려진다 | 1~1000 밖이면 기동 실패 | `CombatRepository.cs:158` | [21장](../part5-content/ch21-items-shop.md), [22장](../part5-content/ch22-quest-trade-party-chat.md) |
| `DBWorker:Redis` | `string` | `"127.0.0.1:6379"` | `string.Empty` | 랭킹이 쓰는 Redis 주소이자 등록소 연결 | 비어 있으면 기동 실패 | `DBWorkerServer/Program.cs:57` | [3장](../part1-start/ch03-architecture.md), [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `DBWorker:AdvertiseHost` | `string` | `"127.0.0.1"` | `"127.0.0.1"` | 다른 서버가 이 프로세스를 부를 때 쓸 호스트 이름 | 비어 있으면 기동 실패 | `DBWorkerServer/Program.cs:69` | — |
| `DBWorker:OperationReceiptRetentionDays` | `int` | `14` | `14` | 멱등 영수증을 보관하는 일수. 0 이하이면 지우지 않는다 | 3650 초과이면 기동 실패(0 이하는 허용, 정리 끔) | `OperationReceiptCleanup.cs:52` | [30장](../part7-operations/ch30-db-layer-migration.md) |
| `DBWorker:OperationReceiptCleanupIntervalMinutes` | `int` | `60` | `60` | 영수증 정리를 도는 주기(분) | 1~1440 밖이면 기동 실패 | `OperationReceiptCleanup.cs:58` | — |

## C.5 NPCServer — `NPC` 섹션 (`NpcOptions.cs`)

`NPCServer/NpcOptions.cs`의 `NpcOptions`. 속성 7개. `Validate()`가 있다(`NpcOptions.cs:25`).

| 키 | 형식 | appsettings.json | 코드 기본값 | 의미 | 검증 | 읽는 곳 | 다루는 장 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `NPC:WorldId` | `int` | `1` | (없음; 형식 기본값) | 이 NPCServer가 맡는 월드. `ServiceIdentity:WorldId`와 다르면 기동 실패 | 0 이하이면 기동 실패 | `NPCServer/Program.cs:23` | [17장](../part4-field/ch17-npc.md) |
| `NPC:DbWorkerUrl` | `string` | `"http://127.0.0.1:25213/"` | `string.Empty` | DBWorker 주소. 등록소에 `db-worker`가 있으면 그 주소가 우선이고 이 값은 대체값이다 | 절대 URI가 아니면 기동 실패 | `NPCServer/Program.cs:45` | [17장](../part4-field/ch17-npc.md) |
| `NPC:InternalKey` | `string` | — | `string.Empty` | DBWorker를 부를 때 내미는 내부 키(호출자 역할 `npc`). 환경변수 `NPC__InternalKey`로 준다 | 비어 있으면 기동 실패 | `DbWorkerClient.cs:14` | [6장](../part2-network/ch06-shared-libraries.md), [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `NPC:AcceptedKeys` | `InternalKeyRing` | — (하위 키 `InternalKeys:*`는 C.8) | `InternalKeyRing.FromPairs([])` | 배포 도구(`ops`)가 정상 종료를 요청할 때 받아들일 키. 설정 경로는 `NPC:InternalKeys:{역할}` | `ops` 역할의 키가 있어야 한다 | `NPCServer/Program.cs:18` | — |
| `NPC:Redis` | `string` | `"127.0.0.1:6379"` | `string.Empty` | 등록소가 쓰는 Redis 주소 | 비어 있으면 기동 실패 | `NPCServer/Program.cs:38` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `NPC:AdvertiseHost` | `string` | `"127.0.0.1"` | `"127.0.0.1"` | 다른 서버가 이 프로세스를 부를 때 쓸 호스트 이름 | 비어 있으면 기동 실패 | `NPCServer/Program.cs:53` | — |
| `NPC:ActiveMapIds` | `List<int>` | `[1, 2, 3, 4]` | `[]` | **Field가 맡은 맵** 목록. NPCServer는 맵 자료 전체에서 이 목록을 뺀 나머지 맵을 맡는다(17장). 기본값 `[1,2,3,4]`면 맡는 맵이 0개다 | 0 이하 값이나 중복이 있으면 기동 실패 | `NPCServer/Program.cs:52` | [3장](../part1-start/ch03-architecture.md), [17장](../part4-field/ch17-npc.md) |

## C.6 CharacterInfoServer — `CharacterInfo` 섹션 (`CharacterInfoOptions.cs`)

`CharacterInfoServer/CharacterInfoOptions.cs`의 `CharacterInfoOptions`. 속성 3개. `Validate()`가 있다(`CharacterInfoOptions.cs:16`).

| 키 | 형식 | appsettings.json | 코드 기본값 | 의미 | 검증 | 읽는 곳 | 다루는 장 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `CharacterInfo:AcceptedKeys` | `InternalKeyRing` | — (하위 키 `InternalKeys:*`는 C.8) | `InternalKeyRing.FromPairs([])` | 이 서버를 부를 수 있는 호출자 역할과 키(`login`, `ops`). 설정 경로는 `CharacterInfo:InternalKeys:{역할}` | `login`·`ops` 두 역할의 키가 있어야 한다 | `CharacterInfoServer/Program.cs:16` | — |
| `CharacterInfo:CacheSeconds` | `int` | `3` | `3` | 캐릭터 목록 캐시를 Redis에 두는 시간(초) | 1~10 밖이면 기동 실패 | `CharacterInfoService.cs:24` | — |
| `CharacterInfo:Worlds` | `List<CharacterInfoWorldOptions>` | `[{ WorldId:1, DbWorkerBaseUrl:… }]` | `[]` | 월드별 DBWorker 주소와 내부 키 목록(`WorldId`, `DbWorkerBaseUrl`, `InternalKey`) | 비었거나, `WorldId`가 0 이하이거나, 주소가 절대 URI가 아니거나, `InternalKey`가 비었거나, 월드가 중복이면 기동 실패 | `DbWorkerClient.cs:13` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |

## C.7 LoginServer — `ClientAccess` 섹션 (`ClientAccessOptions.cs`)

`LoginServer/Application/ClientAccessOptions.cs`의 `ClientAccessOptions`. 속성 3개. `Validate()`가 없다.

| 키 | 형식 | appsettings.json | 코드 기본값 | 의미 | 검증 | 읽는 곳 | 다루는 장 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `ClientAccess:WorldCapacity` | `int` | `0` | (없음; 형식 기본값) | 월드 하나가 동시에 받을 인원. 0 이하이면 대기열을 쓰지 않는다 | 검증 없음 | `EnterFieldQueueController.cs:85` | [11장](../part3-entry/ch11-session-lifecycle.md), [31장](../part7-operations/ch31-scale-out.md) |
| `ClientAccess:MinimumClientVersion` | `string` | `"1.3.1"` | `string.Empty` | 이 버전보다 낮은 클라이언트는 로그인을 거절한다. 비우면 검사하지 않는다(버전을 못 읽으면 통과) | 검증 없음 | `LoginService.cs:33` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `ClientAccess:ClientUpdateUrl` | `string` | `"https://example.invalid/download"` | `string.Empty` | 업데이트를 받을 곳. 거절 응답에 실어 보낸다 | 검증 없음 | `LoginService.cs:34` | — |

`FieldServer/appsettings.Map2.json`은 맵 2용 사본이다. `Urls`, `ServiceIdentity`, `Field:MapId`(2), `SpawnX`(640)·`SpawnY`(512), `ServedMapIds`([2]), `GameTcpPort`(25221)만 `appsettings.json`과 다르고 나머지는 같다. 배포 매니페스트(C.10)는 이 사본을 쓰지 않고 같은 값을 환경변수로 덮어쓴다.

## C.8 옵션 클래스 밖의 설정 키

`GetValue`, 인덱서(`configuration["…"]`), 또는 작은 옵션 클래스로 읽는 키다. 위치는 `grep -rnE 'GetSection\(|configuration\["|GetValue'`로 모았다.

| 서버 | 키 | appsettings.json | 코드 기본값 | 의미 | 검증 | 읽는 곳 | 다루는 장 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Login | `ServerAddress` | `"http://0.0.0.0:25211"` | (필수) | Kestrel이 듣는 주소 | 없으면 기동 실패. `LoginTls`를 켰는데 `http`이거나 끄고 `https`이면 기동 실패 | `LoginServer/Program.cs:43-45` | [7장](../part3-entry/ch07-login-account.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Login | `LoginTls:CertificatePath` | — | `""` | Login HTTPS 인증서 경로. 비어 있으면 TLS를 쓰지 않는다 | 경로가 있는데 파일이 없으면 기동 실패(`InternalTlsOptions.Validate`) | `LoginServer/Program.cs:41` | [7장](../part3-entry/ch07-login-account.md) |
| Login | `LoginTls:CertificatePassword` | — | `""` | 인증서 비밀번호(환경변수로 준다) | — | `LoginServer/Program.cs:41` | [7장](../part3-entry/ch07-login-account.md) |
| Login | `RateLimit:AuthPermitPerMinute` | `30` | `30` | 인증 계열 엔드포인트의 분당 허용 수(IP별 고정 창) | 검증 없음 | `LoginServer/Program.cs:146` | [7장](../part3-entry/ch07-login-account.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Login | `RateLimit:GlobalPermitPerMinute` | `600` | `600` | 전체 엔드포인트의 분당 허용 수(IP별 고정 창) | 검증 없음 | `LoginServer/Program.cs:147` | [7장](../part3-entry/ch07-login-account.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Login | `RateLimit:QueueStreamsPerIp` | — | `3` | 입장 대기열 스트림(SSE)의 IP별 동시 접속 수 | 1~100 밖이면 기동 실패 | `LoginServer/Program.cs:148-149` | [11장](../part3-entry/ch11-session-lifecycle.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Login | `DbConfig:Redis` | `"127.0.0.1:6379"` | (필수) | Login이 쓰는 Redis(토큰·티켓·대기열) | 없으면 기동 실패 | `LoginServer/Program.cs:92` | — |
| Login | `CharacterInfo:BaseUrl` | `"http://127.0.0.1:25212"` | (필수) | CharacterInfoServer 주소 | 없으면 기동 실패 | `LoginServer/Program.cs:85` | [18장](../part4-field/ch18-transition-leave-save.md), [31장](../part7-operations/ch31-scale-out.md) |
| Login | `CharacterInfo:InternalKey` | `""` | `""` | CharacterInfoServer를 부를 때 내미는 내부 키(호출자 역할 `login`). 환경변수로 줘야 한다 | 비어 있으면 기동 실패 | `LoginServer/Program.cs:51-52` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Login | `Security:TicketSigningKey` | — | (필수) | 입장 티켓에 서명을 붙이는 키(HMAC-SHA256). Gateway의 `Gateway:TicketSigningKey`와 같은 값. 환경변수로 줘야 한다 | 비어 있으면 기동 실패 | `LoginServer/Program.cs:53-54`, `RedisStore.cs:32` | [9장](../part3-entry/ch09-redis-ticket.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Login | `Security:OpsBusKey` | — | (필수) | 운영 명령(Pub/Sub)에 서명을 붙이는 키. Gateway의 `Gateway:OpsBusKey`와 같은 값. 환경변수로 줘야 한다 | 비어 있으면 기동 실패 | `LoginServer/Program.cs:53-54`, `OpsRedisStore.cs:44` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Login | `Ops:ApiKey` | `""` | — | 운영 API(`X-Ops-Key` 헤더)의 키. 쉼표로 둘을 두면 회전할 수 있다 | —(비면 어떤 키도 맞지 않는다) | `OpsController.cs:38` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Login | `Scaling:HighWatermark` | `0.8` | `0.8` | 이 점유율 이상이면 늘릴 후보 | `ScalingPolicy.Validate`: 0 초과 1 이하, `LowWatermark`보다 커야 한다 | `ScalingAdvisor.cs:111` | [24장](../part6-concurrency/ch24-thread-model.md), [31장](../part7-operations/ch31-scale-out.md) |
| Login | `Scaling:LowWatermark` | `0.25` | `0.25` | 이 점유율 이하이면 줄일 후보 | 0 이상 1 미만, `HighWatermark`보다 작아야 한다 | `ScalingAdvisor.cs:114` | [24장](../part6-concurrency/ch24-thread-model.md), [31장](../part7-operations/ch31-scale-out.md) |
| Login | `Scaling:SamplesToAct` | `3` | `3` | 연속으로 이만큼 같은 판단이 나와야 움직인다 | 1~100 밖이면 기동 실패 | `ScalingAdvisor.cs:117` | [24장](../part6-concurrency/ch24-thread-model.md), [31장](../part7-operations/ch31-scale-out.md) |
| Login | `Scaling:CooldownSeconds` | `300` | `300` | 한 번 움직인 뒤 다음 판단까지 쉬는 시간(초) | 1~3600 밖이면 기동 실패 | `ScalingAdvisor.cs:120` | [24장](../part6-concurrency/ch24-thread-model.md), [31장](../part7-operations/ch31-scale-out.md) |
| Login | `Scaling:IntervalSeconds` | `15` | `15` | 판단을 다시 하는 주기(초) | 1~600 밖이면 기동 실패 | `ScalingAdvisor.cs:123` | [24장](../part6-concurrency/ch24-thread-model.md), [31장](../part7-operations/ch31-scale-out.md) |
| Login | `Kestrel:Limits:MaxRequestBodySize` | `65536` | (프레임워크 기본) | 요청 본문 상한(바이트) | — | Kestrel(프레임워크) | — |
| Gateway | `ClientLink:CertificatePath` | `""` | `""` | 클라이언트 구간 암호화 인증서 경로. 비어 있으면 암호화를 하지 않는다 | 경로가 있는데 파일이 없으면 기동 실패 | `ClientLinkSecurity.cs:211`(옵션), `GatewayServer/Program.cs:82` | [5장](../part2-network/ch05-connection-crypto.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Gateway | `ClientLink:CertificatePassword` | `""` | `""` | 인증서 비밀번호(환경변수로 준다) | — | `GatewayServer/Program.cs:82` | [5장](../part2-network/ch05-connection-crypto.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Gateway·Field | `InternalTls:CertificatePath` | — | `""` | 서버 간 링크(Gateway↔Field) TLS 인증서 경로. 비어 있으면 평문 | 경로가 있는데 파일이 없으면 기동 실패 | `InternalSecurity.cs:56`(옵션), `FieldServer/Program.cs:48`, `GatewayServer/Program.cs:75` | [5장](../part2-network/ch05-connection-crypto.md), [31장](../part7-operations/ch31-scale-out.md) |
| Gateway·Field | `InternalTls:CertificatePassword` | — | `""` | 인증서 비밀번호 | — | 같은 옵션 클래스 | [5장](../part2-network/ch05-connection-crypto.md), [31장](../part7-operations/ch31-scale-out.md) |
| Gateway | `InternalTls:Thumbprint` | — | `""` | Gateway가 Field 인증서를 알아보는 기준(SHA-1 지문, 대문자 16진수) | `CertificatePath`를 줬는데 비어 있으면 기동 실패 | `GatewayServer/Program.cs:77-78` | [5장](../part2-network/ch05-connection-crypto.md), [31장](../part7-operations/ch31-scale-out.md) |
| 모든 서버 | `Discovery:Redis` | `""` | `""` | 등록소가 쓸 Redis. 비면 게임 Redis를 그대로 쓰고, 쉼표로 여러 대를 적으면 이중으로 쓴다 | — | `ServiceRegistryConnections.cs:36` | [6장](../part2-network/ch06-shared-libraries.md), [31장](../part7-operations/ch31-scale-out.md) |
| Login·DBWorker | `RelationalDatabase:Provider` | `"Sqlite"` | `""` | DB 엔진: `Sqlite`·`MySql`·`PostgreSql`(대소문자 무시) | 그 밖의 값이면 기동 실패 | `RelationalDatabaseOptions.cs:9` | [6장](../part2-network/ch06-shared-libraries.md), [30장](../part7-operations/ch30-db-layer-migration.md) |
| Login·DBWorker | `RelationalDatabase:DataDirectory` | `".local-data/sqlite"` | (없음) | SQLite 파일 디렉터리. 연결 문자열의 Data Source가 이 밖을 가리키면 거절한다 | SQLite인데 비어 있으면 연결 시 실패 | `RelationalDatabaseOptions.cs:10` | [6장](../part2-network/ch06-shared-libraries.md), [30장](../part7-operations/ch30-db-layer-migration.md) |
| Login·DBWorker | `RelationalDatabase:Connections:{논리 DB}` | Login: `Account`·`Master`·`Log`, DBWorker: `Master`·`Game`·`Log` | — | 논리 DB 이름별 연결 문자열 | 하나도 없으면 기동 실패. 요청한 이름이 없으면 그 시점에 실패 | `RelationalDatabaseOptions.cs:43` | [6장](../part2-network/ch06-shared-libraries.md), [30장](../part7-operations/ch30-db-layer-migration.md) |
| Login·DBWorker | `RelationalDatabase:ReadReplicas:{논리 DB}` | — | (비어 있음) | 읽기 전용 복제본. 설정하지 않은 논리 DB는 원본에서 읽는다 | `Master` 밖의 논리 DB에 설정하고 읽으려 하면 예외 | `RelationalDatabaseOptions.cs:69` | [6장](../part2-network/ch06-shared-libraries.md), [30장](../part7-operations/ch30-db-layer-migration.md) |
| Login·DBWorker | `RelationalDatabase:MaxPoolSize` | — | `0` | 커넥션 풀 상한. 0 이하이면 드라이버 기본값. SQLite에는 적용하지 않는다 | 검증 없음 | `RelationalDatabaseOptions.cs` | [6장](../part2-network/ch06-shared-libraries.md), [30장](../part7-operations/ch30-db-layer-migration.md) |
| 모든 서버 | `ServiceIdentity:ServiceId`·`InstanceName` | 서버마다 다름 | — | 등록소와 로그에 쓰는 서비스·인스턴스 이름 | 비어 있으면 기동 실패(`ServerIdentityOptions.Validate`) | `SharedProtocol/ServerIdentityOptions.cs:12` | [6장](../part2-network/ch06-shared-libraries.md), [31장](../part7-operations/ch31-scale-out.md) |
| 모든 서버 | `ServiceIdentity:Role` | `login`·`gateway`·`field`·`db-worker`·`npc`·`character-info` | — | 서버 역할 이름 | 서버가 기대하는 역할과 같아야 한다 | 같은 곳 | [6장](../part2-network/ch06-shared-libraries.md), [31장](../part7-operations/ch31-scale-out.md) |
| 모든 서버 | `ServiceIdentity:WorldId` | Login·CharacterInfo는 `0`, 나머지는 `1` | — | 소속 월드 | 월드 서버(Gateway·Field·DBWorker·NPC)는 1 이상, 해당 서버의 `WorldId` 옵션과 같아야 한다 | 같은 곳, 각 `Program.cs` | [6장](../part2-network/ch06-shared-libraries.md), [31장](../part7-operations/ch31-scale-out.md) |
| Field·DBWorker·NPC·CharacterInfo | `Urls` | Field `http://127.0.0.1:25218`, DBWorker `…25213`, NPC `…25230`, CharacterInfo `…25212` | — | HTTP 서비스가 듣는 주소. 등록소에 올리는 주소도 여기서 만든다 | — | 각 `Program.cs`의 `ServiceAddress.Of` | [6장](../part2-network/ch06-shared-libraries.md), [31장](../part7-operations/ch31-scale-out.md) |
| Field | `Field:InternalKeys:{역할}` | — | (없음) | 이 서버를 부를 수 있는 호출자 역할별 키. 쉼표로 둘을 두면 회전할 수 있다. 필요한 역할: gateway, ops | 필요한 역할이 하나라도 없으면 기동 실패(`RequireCallers`) | 각 서버의 `Program.cs` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| DBWorker | `DBWorker:InternalKeys:{역할}` | — | (없음) | 이 서버를 부를 수 있는 호출자 역할별 키. 쉼표로 둘을 두면 회전할 수 있다. 필요한 역할: gateway, field, npc, character-info, ops | 필요한 역할이 하나라도 없으면 기동 실패(`RequireCallers`) | 각 서버의 `Program.cs` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| NPC | `NPC:InternalKeys:{역할}` | — | (없음) | 이 서버를 부를 수 있는 호출자 역할별 키. 쉼표로 둘을 두면 회전할 수 있다. 필요한 역할: ops | 필요한 역할이 하나라도 없으면 기동 실패(`RequireCallers`) | 각 서버의 `Program.cs` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| CharacterInfo | `CharacterInfo:InternalKeys:{역할}` | — | (없음) | 이 서버를 부를 수 있는 호출자 역할별 키. 쉼표로 둘을 두면 회전할 수 있다. 필요한 역할: login, ops | 필요한 역할이 하나라도 없으면 기동 실패(`RequireCallers`) | 각 서버의 `Program.cs` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Gateway | `Gateway:InternalKeys:{역할}` | — | (없음) | 이 서버를 부를 수 있는 호출자 역할별 키. 쉼표로 둘을 두면 회전할 수 있다. 필요한 역할: ops | 필요한 역할이 하나라도 없으면 기동 실패(`RequireCallers`) | 각 서버의 `Program.cs` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| Login | `Login:InternalKeys:{역할}` | — | (없음) | 이 서버를 부를 수 있는 호출자 역할별 키. 쉼표로 둘을 두면 회전할 수 있다. 필요한 역할: ops | 필요한 역할이 하나라도 없으면 기동 실패(`RequireCallers`) | 각 서버의 `Program.cs` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |

## C.9 환경변수 키

코드가 직접 읽는 환경변수와, 배포·검사 스크립트가 쓰는 환경변수를 구분했다. 목록은 저장소 전체(`*.cs`, `*.ps1`, `*.json`)에서 `MMORPG_[A-Z0-9_]+`를 찾아 만들었다.

| 환경변수 | 구분 | 의미 | 대표 위치 | 다루는 장 |
| --- | --- | --- | --- | --- |
| `MMORPG_CLIENT_LINK_CERT` | 배포 | 클라이언트 구간 암호화 인증서 경로(`ClientLink__CertificatePath`) | `deployment.json:64` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_CLIENT_LINK_CERT_PASSWORD` | 배포 | 그 인증서 비밀번호 | `deployment.json:65` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_CLIENT_SAVE_PATH` | 코드 | TestClient 저장 파일 경로. 기본은 실행 파일 폴더의 `SaveData.json` | `SaveManager.cs:26` | [35장](../part7-operations/ch35-testing.md) |
| `MMORPG_DATA_DIR` | 배포 | SQLite 데이터 디렉터리(`RelationalDatabase__DataDirectory`) | `deployment.json:80` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `MMORPG_DISCOVERY_REDIS` | 배포 | 등록소 Redis. 쉼표로 여러 대를 적으면 이중으로 쓴다. 빈 값은 배포 스크립트가 거절한다 | `deployment.json:82` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `MMORPG_GATEWAY_THUMBPRINT` | 코드 | TestClient가 Gateway 인증서를 알아보는 지문 | `ClientNetworkOptions.cs:37` | [1장](../part1-start/ch01-welcome.md), [35장](../part7-operations/ch35-testing.md) |
| `MMORPG_INTERNAL_KEY` | 스크립트 | **로컬 실행 전용** 기준 키. `Get-InternalKeyEnvironment.ps1`이 이 값에서 쌍별 키와 서명 키를 유도한다. 배포(`deployment.json`)는 이 변수를 쓰지 않는다. 예전에는 모든 서버의 `*:InternalKeys:ops`에 공통으로 주입했지만, 한 프로세스가 뚫리면 다른 서비스의 종료 경로까지 열려 서비스별 키로 나눴다 | `Get-InternalKeyEnvironment.ps1`, `Start-Servers.ps1` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [35장](../part7-operations/ch35-testing.md) |
| `MMORPG_KEY_CHARACTER_INFO_TO_DB_WORKER` | 배포 | 서버 쌍마다 따로 두는 내부 키(character-info → db-worker). 쌍별 키는 33장이 다룬다 | `deployment.json:36` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_KEY_FIELD_TO_DB_WORKER` | 배포 | 서버 쌍마다 따로 두는 내부 키(field → db-worker). 쌍별 키는 33장이 다룬다 | `deployment.json:53` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_KEY_GATEWAY_BUS` | 배포 | 채팅·파티 방송의 서명 키(`Gateway__GatewayBusKey`). Gateway끼리만 갖는다 | `deployment.json:68` | [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_KEY_GATEWAY_TO_DB_WORKER` | 배포 | 서버 쌍마다 따로 두는 내부 키(gateway → db-worker). 쌍별 키는 33장이 다룬다 | `deployment.json:61` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_KEY_GATEWAY_TO_FIELD` | 배포 | 서버 쌍마다 따로 두는 내부 키(gateway → field). 쌍별 키는 33장이 다룬다 | `deployment.json:62` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_KEY_LOGIN_TO_CHARACTER_INFO` | 배포 | 서버 쌍마다 따로 두는 내부 키(login → character-info). 쌍별 키는 33장이 다룬다 | `deployment.json:25` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_KEY_NPC_TO_DB_WORKER` | 배포 | 서버 쌍마다 따로 두는 내부 키(npc → db-worker). 쌍별 키는 33장이 다룬다 | `deployment.json:74` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_KEY_OPS_BUS` | 배포 | 운영 명령(Pub/Sub)의 서명 키(`Security__OpsBusKey`, `Gateway__OpsBusKey`). Login과 Gateway가 갖는다 | `deployment.json:29` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_KEY_TICKET_SIGNING` | 배포 | 입장 티켓의 서명 키(`Security__TicketSigningKey`, `Gateway__TicketSigningKey`). Login이 서명하고 Gateway가 확인한다 | `deployment.json:28` | [9장](../part3-entry/ch09-redis-ticket.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_LOGIN_CERT` | 배포 | Login HTTPS 인증서 경로(`LoginTls__CertificatePath`) | `deployment.json:97` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| `MMORPG_LOGIN_CERT_PASSWORD` | 배포 | 그 인증서 비밀번호 | `deployment.json:98` | — |
| `MMORPG_LOGIN_THUMBPRINT` | 코드·배포 | Login 인증서 지문. TestClient가 읽어 HTTPS로 바꿔 붙고, 배포 스크립트가 준비 확인에 쓴다 | `ClientNetworkOptions.cs:39` | [1장](../part1-start/ch01-welcome.md), [35장](../part7-operations/ch35-testing.md) |
| `MMORPG_MAP_DIR` | 코드 | 맵 JSON 디렉터리. 비면 실행 파일 위쪽에서 `data/maps`를 찾는다. 값이 가리키는 폴더가 없으면 예외 | `MapCatalog.cs:77` | [1장](../part1-start/ch01-welcome.md), [23장](../part5-content/ch23-data-pipeline.md) |
| `MMORPG_OPS_INTERNAL_KEY` | 스크립트 | 검사 스크립트가 운영 호출에 쓰는 키 | `Get-InternalKeyEnvironment.ps1:52` | [35장](../part7-operations/ch35-testing.md) |
| `MMORPG_OPS_KEY` | 배포 | 운영 API 키(`Ops__ApiKey`) | `deployment.json:27` | [34장](../part7-operations/ch34-security-cheat.md), [35장](../part7-operations/ch35-testing.md) |
| `MMORPG_POSTGRESQL_BIN` | 스크립트 | PostgreSQL 실행 파일 폴더(공급자 검사·복구 훈련) | `Invoke-DatabaseProviderChecks.ps1:45` | [31장](../part7-operations/ch31-scale-out.md) |
| `MMORPG_REDIS` | 배포 | 게임 Redis 주소. 배포 매니페스트가 `Gateway__Redis`·`Field__Redis` 등 여섯 키에 주입한다 | `deployment.json:81` | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [35장](../part7-operations/ch35-testing.md) |
| `MMORPG_REDIS_SECONDARY` | 스크립트 | 로컬 실행에서 등록소를 이중으로 쓸 두 번째 Redis | `Start-Servers.ps1:78` | [31장](../part7-operations/ch31-scale-out.md) |
| `MMORPG_SHUTDOWN_KEY_{LOGIN·CHARACTER_INFO·DB_WORKER·FIELD·GATEWAY·NPC}` (6종) | 배포 | 배포·운영 도구가 종료 엔드포인트를 부를 때 쓰는 키(`ops` 역할). **받는 서비스마다 다르다.** 각 서비스의 `Services.<이름>.Environment`에 그 서비스 몫만 들어가고, `Stop-Deployment.ps1`이 서비스별 키로 부른다 | `deployment.json:26`(login) 외 | [33장](../part7-operations/ch33-deploy-shutdown-backup.md), [34장](../part7-operations/ch34-security-cheat.md) |
| `MMORPG_DB03_*` (12종 이름 조각) | 검사 | 공급자별(`MYSQL`·`POSTGRESQL`)·논리 DB별(`ACCOUNT`·`MASTER`·`GAME1`·`GAME2`·`LOG`) 연결 문자열. DB 계약 검사가 읽는다 | `DatabaseContractVerification.cs`, `Invoke-DatabaseProviderChecks.ps1` | [35장](../part7-operations/ch35-testing.md) |

표의 환경변수는 27행이다(`MMORPG_SHUTDOWN_KEY_*`와 `MMORPG_DB03_*`는 각각 한 행으로 묶었다).

## C.10 deployment.json 이 주입하는 항목

`tools/deploy/deployment.json`은 어느 프로세스를 어떤 설정으로 띄울지 한 파일에 적은 배포 매니페스트다. 설정은 환경변수로만 주입하고(12-factor), 비밀 값은 파일에 적지 않고 `${VAR}`로 배포 머신의 환경변수를 가리킨다.

키는 그 키가 필요한 서비스에만 들어간다. 공통 `Environment`에 두면 프로세스 하나가 뚫렸을 때 모든 키가 같이 샌다. 특히 DBWorker의 `ops` 경로를 여는 종료 키는 DBWorker만 갖는다. 시작 스크립트(`Start-Deployment.ps1`)가 공통 `Environment` 위에 서비스별 `Environment`, 그 위에 프로세스별 `Environment`를 차례로 덮어쓴다.

**공통 `Environment`** (8항목, 모든 프로세스에 들어간다. 키는 없다)

| 주입 키(= 설정 키) | 값 | 받는 서버 | 비고 |
| --- | --- | --- | --- |
| `RelationalDatabase__DataDirectory` | `${MMORPG_DATA_DIR}` | Login·DBWorker |  |
| `DbConfig__Redis` | `${MMORPG_REDIS}` | Login |  |
| `Discovery__Redis` | `${MMORPG_DISCOVERY_REDIS}` | 모든 서버 |  |
| `Gateway__Redis` | `${MMORPG_REDIS}` | Gateway |  |
| `DBWorker__Redis` | `${MMORPG_REDIS}` | DBWorker |  |
| `Field__Redis` | `${MMORPG_REDIS}` | Field |  |
| `NPC__Redis` | `${MMORPG_REDIS}` | NPCServer |  |
| `CharacterInfo__Redis` | `${MMORPG_REDIS}` | CharacterInfoServer |  |

**서비스별 `Services.<이름>.Environment`** (26항목, 그 서비스의 프로세스에만 들어간다)

| 서비스 | 주입 키(= 설정 키) | 값 | 비고 |
| --- | --- | --- | --- |
| `login` | `CharacterInfo__InternalKey` | `${MMORPG_KEY_LOGIN_TO_CHARACTER_INFO}` | Login이 CharacterInfoServer를 부를 때 내미는 키 |
| `login` | `Login__InternalKeys__ops` | `${MMORPG_SHUTDOWN_KEY_LOGIN}` | 받는 쪽의 `ops` 역할 키 |
| `login` | `Ops__ApiKey` | `${MMORPG_OPS_KEY}` | 운영 API 키 |
| `login` | `Security__TicketSigningKey` | `${MMORPG_KEY_TICKET_SIGNING}` | 티켓 서명 키 |
| `login` | `Security__OpsBusKey` | `${MMORPG_KEY_OPS_BUS}` | 운영 명령 서명 키 |
| `character-info` | `CharacterInfo__InternalKeys__login` | `${MMORPG_KEY_LOGIN_TO_CHARACTER_INFO}` | 받는 쪽의 호출자 역할별 키 |
| `character-info` | `CharacterInfo__Worlds__0__InternalKey` | `${MMORPG_KEY_CHARACTER_INFO_TO_DB_WORKER}` | DBWorker를 부를 때 내미는 키 |
| `character-info` | `CharacterInfo__InternalKeys__ops` | `${MMORPG_SHUTDOWN_KEY_CHARACTER_INFO}` |  |
| `db-worker` | `DBWorker__InternalKeys__character-info` | `${MMORPG_KEY_CHARACTER_INFO_TO_DB_WORKER}` | 받는 쪽의 호출자 역할별 키 |
| `db-worker` | `DBWorker__InternalKeys__gateway` | `${MMORPG_KEY_GATEWAY_TO_DB_WORKER}` | 같음 |
| `db-worker` | `DBWorker__InternalKeys__field` | `${MMORPG_KEY_FIELD_TO_DB_WORKER}` | 같음 |
| `db-worker` | `DBWorker__InternalKeys__npc` | `${MMORPG_KEY_NPC_TO_DB_WORKER}` | 같음 |
| `db-worker` | `DBWorker__InternalKeys__ops` | `${MMORPG_SHUTDOWN_KEY_DB_WORKER}` | DBWorker는 `ops` 역할에 모든 경로를 열므로 이 키는 DBWorker 전용이다 |
| `field` | `Field__DbWorkerInternalKey` | `${MMORPG_KEY_FIELD_TO_DB_WORKER}` | DBWorker를 부를 때 내미는 키 |
| `field` | `Field__InternalKeys__gateway` | `${MMORPG_KEY_GATEWAY_TO_FIELD}` | 받는 쪽의 호출자 역할별 키 |
| `field` | `Field__InternalKeys__ops` | `${MMORPG_SHUTDOWN_KEY_FIELD}` |  |
| `gateway` | `Gateway__DbWorkerInternalKey` | `${MMORPG_KEY_GATEWAY_TO_DB_WORKER}` |  |
| `gateway` | `Gateway__FieldInternalKey` | `${MMORPG_KEY_GATEWAY_TO_FIELD}` |  |
| `gateway` | `Gateway__InternalKeys__ops` | `${MMORPG_SHUTDOWN_KEY_GATEWAY}` |  |
| `gateway` | `ClientLink__CertificatePath` | `${MMORPG_CLIENT_LINK_CERT}` | 클라이언트 구간 암호화 인증서 |
| `gateway` | `ClientLink__CertificatePassword` | `${MMORPG_CLIENT_LINK_CERT_PASSWORD}` |  |
| `gateway` | `Gateway__TicketSigningKey` | `${MMORPG_KEY_TICKET_SIGNING}` | 티켓 서명 확인 키(Login과 같은 값) |
| `gateway` | `Gateway__OpsBusKey` | `${MMORPG_KEY_OPS_BUS}` | 운영 명령 서명 확인 키(Login과 같은 값) |
| `gateway` | `Gateway__GatewayBusKey` | `${MMORPG_KEY_GATEWAY_BUS}` | 채팅·파티 방송 서명 키(Gateway끼리) |
| `npc` | `NPC__InternalKey` | `${MMORPG_KEY_NPC_TO_DB_WORKER}` | DBWorker를 부를 때 내미는 키 |
| `npc` | `NPC__InternalKeys__ops` | `${MMORPG_SHUTDOWN_KEY_NPC}` |  |

**프로세스별 `Environment`** (9개 프로세스)

| 프로세스 | 서비스 | 덮어쓰는 키 | 의미 |
| --- | --- | --- | --- |
| `login` | `login` | `ServerAddress`, `LoginTls__CertificatePath`, `LoginTls__CertificatePassword` | `ReadyUrl` 127.0.0.1:25211/health/ready |
| `character-info` | `character-info` | (없음 — `appsettings.json` 그대로) | `ReadyUrl` 127.0.0.1:25212/health/ready |
| `db-worker-world-1` | `db-worker` | (없음 — `appsettings.json` 그대로) | `ReadyUrl` 127.0.0.1:25213/health/ready |
| `field-world-1-map-1` | `field` | `Field__ServedMapIds__1`, `Field__ServedMapIds__2` | `ReadyUrl` 127.0.0.1:25218/health/ready |
| `field-world-1-map-2` | `field` | `Urls`, `ServiceIdentity__ServiceId`, `ServiceIdentity__InstanceName`, `Field__MapId`, `Field__SpawnX`, `Field__SpawnY`, `Field__ServedMapIds__0`, `Field__GameTcpPort` | `ReadyUrl` 127.0.0.1:25220/health/ready |
| `field-world-1-map-1-ch2` | `field` | `Urls`, `ServiceIdentity__ServiceId`, `ServiceIdentity__InstanceName`, `Field__ChannelId`, `Field__GameTcpPort`, `Field__ServedMapIds__1`, `Field__ServedMapIds__2` | `ReadyUrl` 127.0.0.1:25240/health/ready |
| `field-world-1-map-2-ch2` | `field` | `Urls`, `ServiceIdentity__ServiceId`, `ServiceIdentity__InstanceName`, `Field__ChannelId`, `Field__MapId`, `Field__SpawnX`, `Field__SpawnY`, `Field__ServedMapIds__0`, `Field__GameTcpPort` | `ReadyUrl` 127.0.0.1:25242/health/ready |
| `gateway-world-1` | `gateway` | (없음 — `appsettings.json` 그대로) | `ReadyUrl` 127.0.0.1:26215/health/ready |
| `npc-world-1` | `npc` | (없음 — `appsettings.json` 그대로) | `ReadyUrl` 127.0.0.1:25230/health/ready |

채널 2는 `Field__ChannelId`와 포트 세 개(`Urls`, `Field__GameTcpPort`, 서비스 이름)만 바꿔 같은 `FieldServer.dll`을 하나 더 띄운 것이다. Gateway 설정에는 Field 주소가 없다. 프로세스가 스스로 등록소에 올리고 Gateway가 읽는다.

## C.11 읽는 곳이 없는 설정

옵션 클래스 속성 중 서버 프로젝트 어디에서도 읽는 줄을 찾지 못한 것이다. 위 표에서 "읽는 곳 없음"으로 표시된 행을 모았다.

| 키 | 선언 | 하는 일 | 근거 | 장 |
| --- | --- | --- | --- | --- |
| `Gateway:FieldRenewConfirmationSeconds` | `GatewayOptions.cs:74` | 검증(`GatewayOptions.cs:131`: 양수이고 `AccountLeaseSeconds`보다 작아야 한다)만 받는다. `appsettings.json`에는 10이 적혀 있다 | 읽는 줄이 없다 | [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md), [36장 36.9.2](../part7-operations/ch36-failures-vs-production.md#3692-이-장에서-새로-찾은-것) |
| `Field:ResumeGraceSeconds` | `FieldOptions.cs:67` | 검증(`FieldOptions.cs:83`, 0~600)만 받는다. `appsettings.json`에는 60이 적혀 있다 | 같은 이름의 `Gateway:ResumeGraceSeconds`는 `FieldAdmissionProcessor.cs:217`·`:337`·`:837`에서 읽힌다. 클라이언트는 60을 상수로 복제했다 | [11장 11.8](../part3-entry/ch11-session-lifecycle.md#118-이-저장소가-단순화한-것-못-한-것-코드에서-찾은-약점), [36장 36.9.2](../part7-operations/ch36-failures-vs-production.md#3692-이-장에서-새로-찾은-것) |

판정 결과는 위 둘뿐이다. 둘 다 11장·27장·36장이 책 본문에서 따로 확인한 것과 일치한다. 이 판정은 **옵션 클래스 속성**에 한정한다. 클래스 밖의 키(C.8)와 환경변수는 위 표의 "읽는 곳"에 위치를 적었다.

## C.12 개수 요약

| 서버 | 옵션 속성 수 | 읽는 곳 없음 |
| --- | ---: | ---: |
| Gateway | 34 | 1 |
| Field | 25 | 1 |
| DBWorker | 8 | 0 |
| NPCServer | 7 | 0 |
| CharacterInfoServer | 3 | 0 |
| LoginServer | 3 | 0 |
| **합계** | **80** | **2** |

옵션 클래스 밖의 설정 키 행: 39행(하위 키를 한 행에 묶은 것 포함). 환경변수 행: 27행. 배포 매니페스트 주입 항목: 공통 8개와 서비스별 26개, 프로세스: 9개.

## C.13 더 읽을 곳

기동 시 검증이 왜 있는지는 [36장 36.9.2](../part7-operations/ch36-failures-vs-production.md#3692-이-장에서-새로-찾은-것)(죽은 설정 두 건)과 [겪은 실패](../part7-operations/ch36-failures-vs-production.md) 5절, 쌍별 내부 키와 회전은 [33장](../part7-operations/ch33-deploy-shutdown-backup.md), 등록소와 증설 판단은 [31장](../part7-operations/ch31-scale-out.md)에서 다룬다.

# 배압과 상한 큐

무제한 큐는 과부하를 해결하지 않고 메모리 고갈 시점까지 미룬다. 상한 뒤 정책은 호출자가 재시도할 수 있으면 거절, 최신 자료만 의미 있으면 오래되거나 새 자료 폐기, 생산자를 안전하게 늦출 수 있으면 차단이다.

| 위치 | 크기/상한 | 넘치면 | 관측 |
| --- | ---: | --- | --- |
| Gateway `PacketDispatcher` 샤드 | soft 10,000 | 외부 패킷 폐기 | 샤드 깊이 |
| Gateway `SessionRateLimiter` | 세션 토큰 버킷 | 패킷 폐기·계수 | forward dropped |
| Gateway `FieldAdmissionProcessor` | 설정 `FieldAdmissionQueueCapacity` | 입장 거절 | 요청 실패 |
| Gateway `RedisProcessor` | 단일 직렬 처리기 | 호출자 취소·지연 | 처리 지연 |
| Field `_commands` | 8,192 | 즉시 거절 | `field.queue.rejected`와 깊이 |
| Field `_publicPackets` | 16,384, 세션 24 | AOI 주기 건너뜀/거절 | `field.aoi.cycle.skipped` |
| Field `_transferRequests` | 256 | 전이 시작 거절 | 전이 실패 |
| Field `DbOperationProcessor` | urgent 64 / save 256 / content 128 | `Overloaded` | lane별 depth/rejected |
| Field·Gateway `GameLogClient` | 4,096 `DropWrite` | 새 로그 폐기 | dropped |
| DBWorker `GameLogWriter` | 8,192 `DropWrite` | 새 로그 폐기 | dropped |
| DBWorker `DbRequestLimiter` | SQLite 8 / 기타 64 | HTTP 503 | limiter rejected |
| DBWorker `RankingService` | 상위 1,000 | 낮은 순위 절단 | 보드 크기 |
| Login queue SSE | 계정 1 / IP 기본 3 | busy / HTTP 429 | rate limiter |

급한 저장과 느린 콘텐츠가 한 줄에 서면 앞 작업 때문에 뒤 작업이 늦는 head-of-line blocking이 생긴다. `DbLane`은 사망·퇴장 같은 urgent, 주기 save, 콘텐츠를 나눈다. 엄격한 우선순위는 낮은 레인을 굶길 수 있어 레인별 소비자와 상한을 둔다.

폐기는 반드시 센다. 유휴 상태에서 rejected/dropped가 0이 아니면 용량보다 먼저 생산 폭주나 소비 정지를 조사한다. 상용에서는 송신 버퍼 상한을 넘은 느린 클라이언트를 종료하고, 연속 503에는 회로 차단기를 쓰며, 저장 주기를 큐 깊이에 따라 조절할 수 있다. 현재 저장소는 동작을 예측하기 쉬운 고정 주기를 택한다.

먼저 `GatewayServer/Networking/PacketDispatcher.cs`, `FieldServer/Infrastructure/DbOperationProcessor.cs`, `FieldMetrics.cs`, `DBWorkerServer/DbRequestLimiter.cs`와 `DbOperationProcessorTests.cs`를 연다.

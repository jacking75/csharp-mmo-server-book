# 용어집

| 용어 | 한 줄 정의 | 이 저장소의 상징 | 처음 설명하는 문서 |
| --- | --- | --- | --- |
| admission(입장) | 한 캐릭터가 특정 Field 자리를 점유하도록 예약·확정하는 절차 | `AdmissionId`, `AdmissionRegistry` | [세션 수명](session-lifecycle.md) |
| account lease | 같은 계정의 동시 접속을 막는 만료 가능한 소유권 | `online-account:{id}` | [세션 수명](session-lifecycle.md) |
| writer lease | 캐릭터 DB 상태를 쓸 수 있는 Field의 시한부 권리 | `CharacterRuntime.OwnerId`, `LeaseExpiresAtUnixMs` | [단일 writer](single-writer-and-consistency.md) |
| owner epoch | 오래 멈춘 이전 writer의 쓰기를 막는 단조 증가 펜싱 토큰 | `OwnerEpoch` | [단일 writer](single-writer-and-consistency.md) |
| StateVersion | 같은 writer 안의 겹친 저장을 검출하는 낙관적 버전 | `StateVersion` | [단일 writer](single-writer-and-consistency.md) |
| SnapshotVersion | AOI 수신자가 마지막으로 본 엔티티 변경 버전 | `SnapshotVersion` | [AOI](aoi-implementation.md) |
| route epoch | 오래된 Gateway→Field 라우트가 새 라우트를 덮지 못하게 하는 세대 | `RouteEpoch` | [스케일 아웃](scale-out.md) |
| drain | 새 일을 받지 않고 진행 중인 일을 끝낸 뒤 종료하는 상태 | `ServiceDrain` | [운영 런북](operations-runbook.md) |
| readiness | 지금 새 트래픽을 받을 수 있는가 | `/health/ready` | [관측](observability.md) |
| liveness | 프로세스가 교착 없이 살아 있는가 | `/health/live` | [관측](observability.md) |
| 영수증 | 멱등 키의 요청 지문과 완료 응답을 보관한 DB 행 | `OperationReceipt` | [단일 writer](single-writer-and-consistency.md) |
| 멱등 키 | 같은 명령 재전송이 같은 효과만 내게 묶는 식별자 | `RequestId`, `CommandId` | [단일 writer](single-writer-and-consistency.md) |
| 사가 | 여러 서비스의 지역 트랜잭션과 실패 보상을 잇는 방식 | 입장 실패 시 ticket/slot 반납 | [샤딩 범위](character-sharding-scope.md) |
| 2PC | 여러 자원에 한 전역 커밋을 강제하는 분산 트랜잭션 | 사용하지 않음 | [샤딩 범위](character-sharding-scope.md) |
| AOI | 플레이어에게 관심 영역 안 엔티티만 보내는 방식 | `AoiPublisher` | [AOI](aoi-implementation.md) |
| 섹터 | AOI 후보를 빠르게 찾는 고정 크기 공간 셀 | `SpatialGrid` | [AOI](aoi-implementation.md) |
| vision | 한 세션이 현재 알고 있는 엔티티 집합과 버전 | `SessionVision` | [AOI](aoi-implementation.md) |
| enter/delta/leave | 시야 진입·변경·이탈을 나타내는 세 종류 동기화 | `EntityChangeKind` | [AOI](aoi-implementation.md) |
| resume | 짧은 단절 뒤 기존 Field 상태를 다시 잇는 절차 | `ResumeToken` | [세션 수명](session-lifecycle.md) |
| handover | Gateway drain 때 새 Gateway가 세션 연결 정보를 소비하는 절차 | `HandoverStore` | [세션 수명](session-lifecycle.md) |
| 채널 | 같은 맵을 복제해 수용량을 늘린 논리 공간 | `ChannelId` | [스케일 아웃](scale-out.md) |
| 인스턴스 | 파티 등이 독점하는 일시적 맵 실행 단위 | `InstanceId` | [스케일 아웃](scale-out.md) |
| 자리(slot) | 인스턴스 수용량 예약 | `InstanceStore` | [세션 수명](session-lifecycle.md) |
| spread | 부하 봇 시작을 시간에 분산하는 옵션 | `--spread` | [성능 기준선](performance-baseline.md) |
| 고수위/저수위 | 확장과 축소가 흔들리지 않게 서로 다르게 둔 임계값 | scaling high/low watermark | [스케일 아웃](scale-out.md) |
| 확장/축소 마이그레이션 | DB 스키마를 구버전과 신버전이 함께 읽는 단계로 바꾸고 정리하는 절차 | expand/contract | [운영 런북](operations-runbook.md) |
| 레인 | 긴급 저장·주기 저장·콘텐츠 작업을 서로 막지 않게 나눈 큐 | `DbLane` | [배압](backpressure.md) |

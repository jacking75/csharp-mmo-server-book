# Redis 패턴

Redis는 짧고 공유되어야 하는 인증 토큰, 계정 임대, 대기열, 파티, 랭킹, 인스턴스 자리, 서비스 등록과 방송을 맡는다. 캐릭터 소유물은 관계형 DB가 맡고 거래 세션은 단일 Field 메모리에 둔다. 자료의 주인은 [겪은 실패](lessons-learned.md)에 정리돼 있다.

## Lua로 묶는 검사와 변경

| 파일 | 대표 스크립트 | 한 번에 보장하는 것 |
| --- | --- | --- |
| `LoginServer/Infrastructure/Redis/RedisStore.cs` | login/ticket/release/admit | 로그인 세션과 세대 번호의 무조건 덮어쓰기(새 로그인이 이전 세션을 무효로 만든다), 계정 임대가 이미 있으면 티켓 발급 거절, 일회용 티켓, 주인 일치 반납, 대기열 선두 입장 |
| `GatewayServer/Redis/RedisTokenStore.cs` | consume/renew/release | 토큰 소비와 계정 임대 갱신·반납 |
| `GatewayServer/Redis/PartyStore.cs` | join/leave | 파티 명단과 `party-of` 역색인을 함께 변경하고 TTL 갱신 |
| `GatewayServer/Redis/InstanceStore.cs` | release | 예약 owner가 맞을 때만 자리 반납 |

검사와 변경 사이에 다른 명령이 끼면 안 되는 경우만 Lua를 쓴다. MULTI만으로는 앞서 읽은 값이 커밋 전 바뀌는 것을 막지 못하고 WATCH 재시도는 호출자마다 다시 구현해야 한다.

## Pub/Sub, Streams, TTL

Pub/Sub은 그 순간 구독자가 없으면 사라지는 at-most-once 방송이다. 채팅과 운영 공지는 접속자에게만 의미가 있어 적합하다. 우편처럼 오프라인에도 반드시 남아야 하는 것은 DB 행으로 저장한다. Streams는 소비자 그룹과 pending 재전달을 주지만 보관·claim 운영이 필요해 현재 요구에는 쓰지 않는다.

TTL은 정상 종료 절차의 대체물이 아니라 크래시 안전망이다. 정상 경로는 키를 즉시 반납하고 TTL은 죽은 프로세스의 계정·입장·파티·인스턴스 자리를 회수한다. TTL만 기다리면 정상 퇴장 뒤에도 사용자가 수십 초 잠긴다.

Sorted Set은 점수 순서와 순위를 한 구조로 유지한다. 대기열은 점수에 입장 순서를 두고 `ZCARD`로 위치를 세며, 랭킹은 상위 1,000개를 유지한다. 랭킹 기록은 통계라 Redis 유실을 허용하지만 보상이 걸리는 순간 DB 원본과 재계산 작업이 필요하다.

| 키 패턴 | 주인 | TTL/정리 | 없으면 생기는 일 |
| --- | --- | --- | --- |
| `online-account:{id}` | Gateway | 갱신+만료 | 중복 로그인 또는 크래시 뒤 영구 잠금 |
| 입장·재개·인계 토큰 | Login/Gateway | 일회 소비+초 단위 TTL | 재생 또는 고아 토큰 |
| `party:{id}`, `party-of:*` | Gateway | 명령마다 24시간 갱신 | 죽은 Gateway의 영구 파티 |
| 인스턴스 slot | Gateway | 정상 반납+TTL | 유령 점유 |
| service registry | 각 서비스 | heartbeat TTL | 죽은 주소로 라우팅 |
| queue/ranking ZSET | Login/DBWorker | 명시 제거·상위 절단 | 대기열 고아·무한 성장 |

게임 Redis 한 대는 아직 단일 장애점이다. 등록소처럼 작고 멱등인 자료는 이중 쓰기가 가능하지만 게임 세션 키는 split-brain을 피해야 하므로 상용에서는 Sentinel/Cluster와 장애 전환 규칙이 필요하다. [운영 런북](operations-runbook.md)을 본다.

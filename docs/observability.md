# 관측(Observability)

이 문서는 6종 서버(로컬 기본 배치 15프로세스)가 **자기 상태를 밖으로 어떻게 말하는가**를 정리한다. 로그·메트릭·헬스체크·추적 네 가지 신호의 규약, 로컬에서 보는 법, 그리고 **장애가 났을 때 무엇을 어떤 순서로 보는가**가 담겨 있다.

- 서버 구성은 [서버 아키텍처](architecture.md), 실행법은 [프로젝트 사용 안내](usage.md), 측정 기준선은 [부하 측정 기준선](performance-baseline.md)을 참고한다.

---

## 0. 왜 이것을 가장 먼저 만들었는가

이 프로젝트는 AOI나 전투 루프보다 **측정 수단을 먼저** 만들기로 했다. 이유는 하나다 — **개선폭을 숫자로 확인하지 못하면 학습이 되지 않는다.**

이 판단이 옳았다는 것이 바로 증명됐다. 부하 측정에서 "봇 32명이 5분을 못 버틴다"는 사실을 얻었지만, **왜 그런지는 클라이언트 쪽 수치만으로 알 수 없었다.** 메트릭을 넣고 나서야 "게임 루프는 틱당 114µs만 쓰고 큐도 GC도 결백하다 → 병목은 자원이 아니라 요청을 루프에 직렬로 태우는 **구조**다"라는 결론이 나왔다([기준선 4.5절](performance-baseline.md)). 메트릭이 없었다면 엉뚱한 곳을 최적화했을 것이다.

---

## 1. 공통 기반 — `SharedObservability`

네 신호를 6개 서버에 똑같이 붙이기 위해 프로젝트 하나를 뒀다. 6개 서버는 Serilog·OpenTelemetry 패키지를 **직접 참조하지 않고** 이 프로젝트만 참조한다. 관측 스택을 바꿀 때 고칠 자리를 한 곳으로 모으기 위해서다.

| 파일 | 공개 API | 신호 |
| --- | --- | --- |
| `GameServerLogging.cs` | `AddGameServerLogging(builder, serviceName)` | | 로그 |
| `GameServerRequestLogging.cs` | `UseGameServerRequestLogging(params highFrequencyPaths)` | | 로그 |
| `LogFields.cs` | 로그 속성 이름 상수 | | 로그 |
| `GameServerMetrics.cs` | `AddGameServerMetrics(builder, serviceName, params meterNames)` · `MapGameServerMetrics()` · `ScrapePath` | 메트릭 |
| `AdminEndpointHost.cs` | `AddAdminEndpoints(port, configure, map)` | 메트릭 |
| `GameServerHealthChecks.cs` | `AddServiceCheck<T>(...)` · `MapGameServerHealthChecks()` · `LivePath`/`ReadyPath` | 헬스체크 |
| `GameServerTracing.cs` | `AddGameServerTracing(builder, serviceName, ...)` | 추적 |

확장 메서드가 전부 `IHostApplicationBuilder`를 받는다. `WebApplication.CreateBuilder`(5개 서버)와 `Host.CreateApplicationBuilder`(Gateway)가 둘 다 이 인터페이스를 만족하므로 **한 벌로 6개 서버를 덮는다.**

### `AdminEndpointHost` — Gateway만 필요한 것

Gateway는 SuperSocketLite 기반 TCP 서버라 웹 호스트가 아니다. `/metrics`와 `/health`를 열 방법이 없어서, `IHostedService`로 **자기만의 작은 `WebApplication`을 `http://127.0.0.1:{port}`에 띄우는** 리스너를 만들었다.

HTTP를 직접 파싱하지 않고 진짜 `WebApplication`을 쓴 이유는, `MapPrometheusScrapingEndpoint`·`MapHealthChecks` 같은 **기존 확장을 그대로 붙이기 위해서**다. 직접 만들면 그 둘을 손으로 재구현해야 한다.

주의할 점이 하나 있다. 이 리스너는 **자기 DI 컨테이너를 갖는다.** Gateway 본체의 싱글턴(`RedisTokenStore`, `FieldGameConnectionManager`)으로 readiness를 판정해야 하므로 `configure` 콜백이 바깥 `IServiceProvider`를 함께 받는다.

---

## 2. 로그 규약

### 형식

```
{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{ServiceName}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}
```

실제 출력:

```
2026-09-09 13:12:04.318 +09:00 [INF] [gateway-world-1] [8f39d406ffb34135b32e1c97c3f0b35e] Field admission requested. AccountId=113 CharacterId=113 AdmissionId=2c371f07... Result=0
2026-09-09 13:12:04.423 +09:00 [INF] [field-world-1-map-1] [8f39d406ffb34135b32e1c97c3f0b35e] HTTP POST /internal/field/join responded 200 in 104.6999 ms
2026-09-09 13:12:04.447 +09:00 [INF] [db-worker-world-1] [8f39d406ffb34135b32e1c97c3f0b35e] HTTP POST /internal/runtime/acquire responded 200 in 23.7926 ms
```

**`outputTemplate`을 기본값 대신 명시한 이유**: Serilog 기본 템플릿은 enrich 속성을 렌더링하지 않는다. `ServiceName`과 `CorrelationId`가 로그에 실려는 있지만 파일에는 안 찍혀서 **grep이 불가능했다.**

### 공통 필드

`LogFields`에 상수로 둔다. `ServiceName`·`WorldId`·`CorrelationId`는 자동으로 붙는다. 다만 텍스트 출력 템플릿(콘솔·파일)에는 `ServiceName`과 `CorrelationId`만 찍히고, `WorldId`는 로그 이벤트의 속성으로만 붙는다(구조화 싱크를 붙일 때 쓴다). 나머지 필드는 의미 있는 지점에서만 채운다.

| 필드 | 출처 |
| --- | --- |
| `ServiceName` | `ServiceIdentity:ServiceId` — 프로세스마다 고유 |
| `WorldId` | `ServiceIdentity:WorldId` |
| `CorrelationId` | `Activity.Current.TraceId` (3절 참고) |
| `AccountId` / `CharacterId` / `AdmissionId` | 입장·장비 등 해당 흐름에서 |

> **토큰·비밀번호·해시는 절대 로그에 넣지 않는다.** 이 규약은 예외 없다. 헬스체크 응답 본문에서 예외 메시지와 설명을 뺀 것도 같은 이유다(접속 문자열이 새어 나온다).

### 파일 위치 — 인스턴스마다 다른 파일

```
LoginServer/logs/login-20260909.log
CharacterInfoServer/logs/character-info-20260909.log
DBWorkerServer/logs/db-worker-world-1-20260909.log
DBWorkerServer/logs/db-worker-world-2-20260909.log
FieldServer/logs/field-world-1-map-1-20260909.log
FieldServer/logs/field-world-1-map-2-20260909.log
FieldServer/logs/field-world-2-map-1-20260909.log
FieldServer/logs/field-world-2-map-2-20260909.log
GatewayServer/logs/gateway-world-1-20260909.log
GatewayServer/logs/gateway-world-1-b-20260909.log
GatewayServer/logs/gateway-world-2-20260909.log
NPCServer/logs/npc-world-1-20260909.log
NPCServer/logs/npc-world-2-20260909.log
```

**이 프로젝트는 한 바이너리를 여러 프로세스로 띄운다**(Field 6개, Gateway 3개, DBWorker 2개, NPC 2개). 처음에는 서버 종류당 경로 하나(`logs/field-.log`)를 설정 파일에 뒀는데, 여러 Field 프로세스가 같은 파일을 노리자 Serilog가 잠긴 파일을 피해 `_001`, `_002` 번호를 붙였다. **그 배정이 기동 순서와 재시작에 따라 달라져서** 한 파일에 서로 다른 인스턴스의 로그가 섞였다. "장애 난 인스턴스의 로그 파일을 연다"가 성립하지 않는 상태였다.

그래서 **파일 경로만 코드에서 `ServiceId`로 만든다.**

### 무엇이 설정이고 무엇이 코드인가 — 트레이드오프

`appsettings.json`의 `Serilog` 섹션에는 **운영자가 실제로 만지는 것만** 남겼다. 6개 서버가 전부 동일하다.

```json
"Serilog": {
  "MinimumLevel": {
    "Default": "Information",
    "Override": { "Microsoft": "Warning", "System.Net.Http.HttpClient": "Warning" }
  }
}
```

- **레벨은 설정** — 운영에서 로그 레벨을 바꾸려고 재배포하지 않기 위해서다. 이것이 M01의 원래 목적이다.
- **싱크 구성·경로·템플릿은 코드** — 경로는 위 이유로 코드가 결정해야 하고, 템플릿이 설정에 있으면 콘솔과 파일 두 벌이 생겨 한쪽만 고쳤을 때 조용히 어긋난다.
- **대가**: 롤링 주기와 보존 기간(일 단위, 14일)을 바꾸려면 재배포가 필요하다. 상용이라면 이것도 설정으로 뺐겠지만, 지금은 단순함을 택했다.

`System.Net.Http.HttpClient: Warning`은 필수다. `IHttpClientFactory`의 기본 로그를 그대로 두면 **2분 만에 Field 로그가 748KB로 찬다.**

### 요청 로그

정상 경로에서 어떤 서버도 요청당 로그를 남기지 않았다(리포지토리는 예외 시에만 기록). 그래서 상관 ID를 넣어도 **이을 로그 줄 자체가 없었다.** 5개 웹 서버에 `UseGameServerRequestLogging()`을 넣어 요청당 한 줄(`HTTP {Method} {Path} responded {Status} in {Elapsed} ms`)을 남긴다.

고빈도 경로는 인자로 넘겨 `Debug`로 낮춘다 — DBWorker의 `/internal/npcs/owner`가 그렇다. Field의 `/internal/npcs/snapshot`은 전투 루프를 옮기며 NPC 권위가 Field로 옮겨지며 사라졌다. Gateway는 HTTP 서버가 아니므로 `FieldAdmissionProcessor`에 입장 결과 한 줄을 직접 남긴다.

### 로그 폭주를 막는 규칙

로그가 장애를 키우면 안 된다. 같은 원인이 초당 수백 번 반복되는 자리에는 다음 규칙을 둔다.

- **DB 예외 로그는 (저장소, 작업, 종류)마다 10초에 한 번**만 스택과 함께 남긴다(`LogThrottle.Shared`). 가린 횟수는 다음 줄의 `Suppressed=`로 실린다. 전체 횟수는 `dbworker_database_errors_total`이 센다 — 이전에는 오류 한 건에 스택 13줄이 나가 요청이 초당 100건이면 초당 1,300줄이었다. `SkillRepository`도 이제 같은 카운터를 올린다.
- **큐가 가득 차 거절하는 경고**(Field `Field queue is full`)도 큐마다 10초에 한 줄이다. 거절 수는 `field_queue_rejected_total`이 센다.
- **헬스체크는 판정이 바뀐 순간만** 남긴다(5절).
- **게임 로그 전송·적재 실패는 스택 없이** 한 줄(`Error=<예외 형식>`)로 남기고 재시도 한도를 넘겨 버릴 때만 `Error`로 한 번 남긴다.
- **로그 싱크 버퍼**(10,000건)가 넘치면 버린다. 버린 수는 `log_events_dropped_total`이다.

**로그 메시지는 영어로 쓴다.** 구조화 속성 이름도 영어다. 예전에는 Gateway·DBWorker 등에 한글 템플릿이 섞여 있었다(208개 중 36개). 검색과 알림 규칙이 한 언어로 맞아야 해서 모두 영어로 통일했다. 코드 주석과 문서는 한글이다.

---

## 3. 분산 추적과 상관 ID

### 하나의 ID로 통일했다

M01은 처음에 자체 헤더 `X-Request-Id`와 전용 `DelegatingHandler`를 썼다. M04에서 **W3C `traceparent`로 갈아타고 그 코드를 전부 지웠다**(`RequestIdContext`, `RequestIdMiddleware`, `RequestIdPropagationHandler` 삭제). 상관 ID를 두 벌 유지할 이유가 없다.

- **전파**: `SocketsHttpHandler`의 진단 계층이 `traceparent`를 자동으로 실어 보낸다. 직접 만든 핸들러가 필요 없다.
- **로그 연결**: `CorrelationIdEnricher`가 `Activity.Current.TraceId`를 `CorrelationId` 속성에 넣는다. 미들웨어가 아니라 enricher인 이유는 **HTTP 밖에서도 같은 규칙이 필요하기 때문**이다 — Gateway의 TCP 처리 스레드, 각종 배경 루프가 그렇다.

> 로그 속성 이름이 `RequestId`가 아니라 `CorrelationId`인 데는 이유가 있다. `RequestId`는 이미 두 곳에서 쓰인다 — ASP.NET Core가 요청 스코프에 `HttpContext.TraceIdentifier`를 넣고, DBWorker 리포지토리가 **멱등 영수증 ID**를 그 이름으로 남긴다. Serilog의 `PushProperty`는 먼저 넣은 쪽이 이기므로 값이 아예 나타나지 않았고, 덮어쓰면 영수증 ID가 상관 ID로 바뀌어 **거짓 정보**가 된다.

### 계측 범위 — 요청·응답 경로만

**50ms 틱 루프와 100ms NPC 루프 안에서는 `Activity`를 만들지 않는다.** 샘플링 비용이 측정 대상을 왜곡한다. `/metrics`·`/health`·`/internal/npcs/owner`도 필터로 제외했다.

직접 만든 ActivitySource는 **`MMORPG.Gateway` 하나**뿐이고 세 개의 span만 연다 — `field admission`(입장), `field transfer`(맵 전이), `field renew`(5초 주기 갱신). 나머지는 `AddAspNetCoreInstrumentation` + `AddHttpClientInstrumentation` 기본 계측이 만든다. **직접 만들 이유가 없는 것은 만들지 않았다.**

### 어디까지 이어지고 어디서 끊기는가

| 흐름 | 상태 |
| --- | --- |
| **입장 · 맵 전이** | ✅ Gateway(TCP 진입, 루트 span) → Field → DBWorker → DB. 요청 체인이 끝까지 이어진다 |
| **장비 변경 · 스킬 사용** | ❌ **끊긴다.** Gateway→Field 구간이 HTTP가 아니라 TCP(`ForwardPublicAsync`)이고, 상관 ID를 실으려면 `SharedProtocol` 패킷 봉투를 바꿔야 한다. 수신 처리도 틱 루프 안이라 서버 span이 없다. 이 경로는 "Field가 DBWorker를 부르는 client span"이 루트인 별도 트레이스로 시작한다 |
| **DB 구간** | ⚠️ MySQL/PostgreSQL은 드라이버 계측(`MySqlConnector`/`Npgsql`)이 span을 만든다. **로컬 SQLite는 드라이버에 계측이 없어** DBWorker의 서버 span이 마지막 단계가 된다 |

TCP 봉투에 상관 ID를 싣는 것은 **프로토콜 버저닝·패킷 무결성 쪽의 몫**이다([패킷 규약](network-protocol.md)). 억지로 잇지 않았다. 이 구간은 여전히 끊긴다.

**요청이 없는 배경 루프는 이어 붙였다.** 게임 로그 전송(`GameLogClient`)·게임 로그 적재(`GameLogWriter`)·Field의 표 읽기 재시도는 일을 한 번 할 때마다 `BackgroundActivity.Start`로 새 루트 span을 연다(`ActivitySource` `MMORPG.Background`). 그 안의 로그와 나가는 HTTP 호출(`traceparent`)이 같은 ID를 공유하므로, 예를 들어 표 읽기 실패 때 Field의 `Catalog load failed` 로그와 DBWorker의 DB 오류 로그가 한 ID로 묶인다. 이전에는 이 로그들의 상관 ID가 비어 있었고 DBWorker는 매번 새 ID를 만들었다. 50ms 틱 루프 안에서는 쓰지 않는다.

### OTLP 내보내기

표준 환경 변수 `OTEL_EXPORTER_OTLP_ENDPOINT`가 **있을 때만** 내보내기를 켠다(기본 프로토콜 gRPC, 로컬 값은 `http://127.0.0.1:4317`). 없으면 TraceId만 만들고 버린다 — Jaeger가 없는 환경에서 닿지 않는 곳으로 재시도가 쌓이지 않게 하기 위해서다.

---

## 4. 메트릭

### `/metrics`가 어디 있는가

| 서버 | 주소 |
| --- | --- |
| Login | `127.0.0.1:25211/metrics` |
| CharacterInfo | `25212` |
| DBWorker 월드1 / 월드2 | `25213` / `25214` |
| Field w1m1 / w1m2 / w2m1 / w2m2 | `25218` / `25220` / `25222` / `25224` |
| Field w1m1-ch2 / w1m2-ch2 (채널 2) | `25240` / `25242` |
| NPC 월드1 / 월드2 | `25230` / `25231` |
| **Gateway** w1 / w1-b / w2 | **`26215` / `26216` / `26217`** (admin 리스너) |

**서비스 포트에 같이 실은 이유**: 프로세스마다 이미 포트가 고유하고 `Urls`로 갈라져 있어 충돌이 원천적으로 없다. 포트를 따로 두면 15프로세스가 15개를 더 잡는다.

**Gateway만 다른 이유**: 웹 호스트가 아니라 별도 리스너가 필요하다. 그런데 한 바이너리를 3프로세스로 띄우므로 `appsettings.json`에 고정 포트를 두면 **셋이 같은 포트를 잡는다.** 로컬 기동 스크립트가 바꿔 주는 값은 `Gateway__Port` 하나뿐이라, 거기서 유도하는 것(`Gateway:Port + 1000`)이 유일하게 충돌 없는 방법이었다.

### 계기 목록

Prometheus 노출 이름 기준이다(`.` → `_`, 단위·`_total` 접미사는 exporter가 붙인다).

**Field** — meter `MMORPG.Field`

| 이름 | 종류 | 라벨 |
| --- | --- | --- |
| `field_tick_delay_seconds` | histogram | — |
| `field_tick_duration_seconds` | histogram | — |
| `field_tick_commands` | histogram | — |
| `field_characters` | gauge | — |
| `field_queue_depth` | gauge | `queue` = command / public packet / transfer request. **읽는 순간의 값**이다(루프가 멈춰도 낡지 않는다) |
| `field_tick_failed_total` | counter | 틱 본문이 예외로 끝난 횟수. 루프는 죽지 않고 다음 틱으로 계속 돈다. 0이 아니면 로그(`Field tick failed`)를 본다 |
| `field_tick_age_seconds` | gauge | 마지막 틱이 시작된 뒤로 지난 시간. 루프가 멈추면 이 값만 계속 오른다 |
| `field_snapshot_sent_bytes_total` | counter | — |
| `field_queue_dropped_total` | counter | `queue` |
| `field_queue_rejected_total` | counter | `queue` |
| `field_db_queue_rejected_total` | counter | — |

**Gateway** — meter `MMORPG.Gateway`
`gateway_sessions`(gauge) · `gateway_queue_depth`(gauge, `shard`) · `gateway_packets_total` · `gateway_auth_total`(`result`) · `gateway_field_link`(gauge, `map`, 1=연결)
`gateway_work_queue_depth`(gauge, `queue` = redis lookup / field admission) · `gateway_work_rejected_total`(`queue`) · `gateway_field_link_send_waiting`(gauge, `map`·`channel`: 링크 송신 잠금을 기다리는 호출 수. 상한 없는 숨은 큐라 이 값이 유일한 계기다)

**DBWorker** — meter `MMORPG.DBWorker`
`dbworker_limiter_rejected_total` · `dbworker_transaction_retries_total`(`repository`) · `dbworker_database_errors_total`(`repository`, `kind`) · `gamelog_events_accepted_total` · `gamelog_events_dropped_total` · `gamelog_insert_failed_total` · `gamelog_queue_depth`

`gamelog_events_dropped_total`이 0이 아니면 게임 로그 적재가 밀리고 있다는 뜻이다. 이 파이프라인은 큐가 차면 **버리는** 것이 정책이라 오류 로그가 나지 않는다 — 이 계기가 유일한 신호다. 큐가 `DropWrite` 모드이던 때는 `TryWrite`가 가득 차도 true를 돌려줘서 이 카운터가 영영 오르지 않았다(20,000줄 중 9,592줄만 적재되고 `accepted`=20,003). 지금은 `FullMode.Wait`로 두어 `TryWrite`의 false를 센다(`GameLogQueueTests`). 자세한 것은 [게임 로그](game-log.md) 3절.

**Gateway·Field** — meter `MMORPG.GameLogClient`: `gamelog_client_dropped_total`(큐가 차거나 전송이 끝내 실패해 버린 줄) · `gamelog_client_queue_depth`. 예전에는 `GameLogClient.Dropped`가 읽을 길이 없는 프로퍼티였다.

**모든 서버** — meter `MMORPG.Logging`: `log_events_dropped_total`(로그 싱크 버퍼가 가득 차 버린 줄) · `log_buffer_depth`. 로그 싱크는 버퍼 10,000건에서 버리는 쪽(`blockWhenFull: false`)을 의식적으로 유지한다 — 로그를 지키자고 게임 스레드를 막지 않는다. 대신 버린 수를 센다.

`kind`는 F03이 넣은 `dialect.Classify()`의 분류 결과다 — **데드락 수 = `dbworker_database_errors_total{kind="Deadlock"}`**. 엔드포인트별 요청율·지연은 직접 만들지 않았다. ASP.NET Core 기본 계측의 `http_server_request_duration_seconds{http_route=...}`가 그대로 준다.

**NPC** — meter `MMORPG.NPC`
`npc_loop_delay_seconds` · `npc_count` · `npc_lease_status`(gauge, `status` = Starting/Running/Standby/Faulted, 현재 상태만 1)

`npc_count`는 **이 서버가 도는 NPC 수**이고, 전투 루프를 Field로 옮긴 뒤 Field가 맡은 맵(`NPC:ActiveMapIds`)은 여기서 빠진다. 모든 맵에 Field가 있는 개발 구성에서는 `npc_count = 0`이 정상이다 — NPC가 없다는 뜻이 아니라 전부 Field가 소유한다는 뜻이다. `npc_snapshot_sends_total`은 스냅샷 전송이 사라지며 함께 없어졌다.

**공통** — 직접 만들지 않았다. `OpenTelemetry.Instrumentation.Runtime`이 준다:
`dotnet_gc_collections_total{gc_heap_generation}` · `dotnet_gc_pause_time_seconds_total` · `dotnet_gc_heap_total_allocated_bytes_total`(할당률) · `dotnet_thread_pool_queue_length_total` · `dotnet_monitor_lock_contentions_total`

### 틱 지연 — 가장 중요한 단일 지표

틱이 밀리면 **모든 플레이어의 체감이 동시에** 나빠진다. 그래서 두 가지를 나눠서 잰다.

- **`field_tick_duration_seconds`** — 한 틱이 실제로 일한 시간(커맨드 드레인 + 월드 tick + 포털 검사 + 저장 시작)
- **`field_tick_delay_seconds`** — 직전 틱 시작부터 이번 틱 시작까지의 간격에서 50ms를 뺀 값

**왜 나누는가**: duration이 짧은데 delay만 크면 원인이 루프 **바깥**(GC 일시정지, ThreadPool 기아, 타이머 해상도)이고, 둘이 함께 커지면 루프가 감당 못 하는 것이다. **원인이 다르면 대응이 다르다.** 이 구분이 실제로 기준선의 결론을 갈랐다.

**왜 절대 예정 시각을 안 쓰는가**: `PeriodicTimer`는 놓친 틱을 쌓아 두지 않는다. `nextScheduled += 50ms`로 유지하면 한 번 크게 밀린 뒤 **영원히 어긋난 값**을 뱉는다. 인접 틱 간격 기준이면 스스로 재동기화된다.

**측정이 측정을 방해하지 않게**: 50ms 루프 안에서는 `TagList`(구조체)와 미리 만든 상수 문자열만 쓴다. 접속자 수 게이지는 루프가 밀어 넣고 스크레이프 스레드가 `Volatile.Read`로 읽는다 — 다른 스레드가 월드 자료구조(딕셔너리)를 들여다보지 않게 하려는 목적이다. 큐 깊이(`ConcurrentQueue.Count`)와 마지막 틱 나이는 스레드 안전하므로 **읽는 순간 계산**한다. 루프가 밀어 넣던 때는 루프가 멈추면 큐에 8,192건이 쌓여도 게이지가 0이었다. 히스토그램 버킷 경계는 `InstrumentAdvice<T>`로 계기 정의에 박았다(기본 버킷은 ms 기준 0~1000이라 50ms 루프에 전혀 맞지 않는다).

시계는 Q02가 주입한 `TimeProvider`를 쓴다. 새 `Stopwatch`를 만들지 않는다.

---

## 5. 헬스체크

### liveness와 readiness는 목적이 다르다

- **`/health/live`** — 프로세스와 게임 루프가 살아 있는가**만** 본다. **의존성을 보지 않는다.** liveness가 의존성 때문에 실패하면 오케스트레이터가 멀쩡한 프로세스를 죽인다.
- **`/health/ready`** — 트래픽을 받을 준비가 됐는가. 의존성을 본다.

| 서버 | `/health/live` | `/health/ready` |
| --- | --- | --- |
| Field | `field-tick` — 마지막 틱이 5초 이내 | `field-tick` + `db-worker`(DBWorker의 **`/health/ready`**를 부른다 — DBWorker의 DB가 죽으면 Field도 ready가 아니다) + `catalogs`(스킬·전투·NPC 배치 표를 모두 읽음) |
| Gateway | 프로세스 응답 | `redis` + `field-links`(모든 맵 TCP 링크 연결) |
| NPC | 프로세스 응답 | `npc-lease` — `NpcLoop.Status == Running` |
| DBWorker | 프로세스 응답 | `database` — Game·Master에 접속해 핵심 표(`Character`, `CharacterRuntime`, `OperationReceipt` / `CharacterInfo`, `Skill`, `ClassStat`, `NpcType`)가 있는지 `SchemaProbe`로 확인. 마이그레이션 전의 빈 DB는 ready가 아니다 |
| Login | 프로세스 응답 | `redis` + `database`(Account 접속과 `Account` 표 존재) |
| CharacterInfo | 프로세스 응답 | `redis` |

게임 루프 신호가 있는 서버는 Field뿐이라 나머지는 "프로세스가 응답하는가"가 그대로 liveness다.

**여기에 정상 종료(drain) 기능이 `not-draining` 체크를 하나 더 얹었다.** 여섯 서버 전부 readiness에 붙는다. 종료가 시작되면 이 체크가 즉시 실패해 앞단이 그 프로세스를 후보에서 뺀다. **liveness는 건드리지 않는다** — 마무리 중인 프로세스는 아직 정상이고, 이때 죽이면 저장이 끊긴다. 이것이 실제로 성립하도록 drain은 `IHostedLifecycleService.StoppingAsync`에서 돈다: 웹 서버가 닫히기 전이라 drain 내내 liveness는 200, readiness는 503으로 응답한다(`ServiceDrainOrderTests`). 서비스 등록소(`ServiceHeartbeat`)의 등록도 readiness를 따른다 — 준비되기 전에는 올리지 않고, 준비가 풀리면(종료 시작 포함) 1초 안에 거둔다.

**NPC의 readiness는 lease 획득 실패와 이어진다.** 예전에는 NPCServer가 lease 획득에 실패하면 `BackgroundService`가 조용히 끝나고 **프로세스는 정상으로 보였다** — 실전에서 가장 위험한 종류의 장애다. 지금은 `Standby`(다른 인스턴스가 lease 보유)나 `Faulted`가 readiness에 그대로 드러난다.

**판정이 바뀐 순간만 로그에 남는다.** 오케스트레이터가 초마다 `/health/ready`를 부르므로 503마다 로그를 남기면 장애 중에 로그가 부하가 된다. `/health` 요청 로그는 Debug이고, 걸린 검사의 이름은 `Health check failed. Check=...`(`Warning`)와 `Health check recovered`(`Information`) 한 줄씩만 남는다(`HealthTransitionLog`). 헬스체크 서비스 자체의 Error 로그(probe당 두 줄)는 끈다.

응답 본문은 상태만 싣는다. 설명과 예외 메시지는 넣지 않는다(접속 문자열 유출 방지).

```
GET /health/live  → 200 {"status":"Healthy","checks":{"field-tick":"Healthy"}}
GET /health/ready → 503 {"status":"Unhealthy","checks":{"field-tick":"Healthy","db-worker":"Unhealthy"}}
```

위 두 줄은 **DBWorker를 내린 채 Field만 띄워 실제로 받은 응답**이다. 의존성 실패가 liveness를 죽이지 않는다는 것이 여기서 확인된다.

### 기동 순서에 쓴다

`tools/local/Start-Servers.ps1`은 전에는 프로세스를 띄운 뒤 준비 상태를 확인하지 않고 바로 PID만 기록했다. 지금은 `/health/ready`를 **500ms 간격으로 폴링**하고 준비된 뒤 다음 서버를 띄운다.

빠져나오는 길이 셋이다 — ① 200 응답, ② 프로세스가 이미 죽음(즉시 실패, stderr 로그 경로 안내), ③ **기본 60초 타임아웃**. Redis가 없어 readiness가 영영 안 되는 상황에서도 무한 대기하지 않는다. 실패하면 기존 정리 경로가 띄운 프로세스를 전부 종료한다.

배포 실행(`tools/deploy/Start-Deployment.ps1`)도 같은 방식으로 `ReadyUrl`을 폴링한다.

### 종료를 시작시키는 엔드포인트

여섯 서비스(Login·CharacterInfo·DBWorker·Field·Gateway·NPC)는 `/internal/shutdown`을 받으면 drain을 시작한다. 종료 요청은 `ops` 내부 키가 필요하며, 배포 스크립트는 Gateway부터 Login까지 의존성 역순으로 이 경로를 호출한다.

```
POST /internal/shutdown   → 200  (즉시 돌아온다. 마무리는 백그라운드)
```

이 엔드포인트는 **관리 리스너**(`AdminEndpointHost`)에 붙어 있고, 게임 포트와 분리되어 있다. 관리 리스너는 자기 DI 컨테이너를 갖기 때문에, 종료를 요청할 때 **바깥 호스트의 `IHostApplicationLifetime`** 을 넘겨줘야 한다(`HostLifetime` 래퍼). 그러지 않으면 관리 리스너 자신만 멈추고 서버는 계속 돈다 — 실제로 처음에 그렇게 만들어서 Gateway가 종료되지 않았다.

종료 진행은 로그로 본다.

```
Drain started. ReadinessGraceMs=...
Field drained. Characters=8 Failed=0
Gateway drained. Sessions=6 Remaining=0
```

`Failed`가 0이 아니면 그 캐릭터의 진행이 유실됐다는 뜻이다. 절차는 [운영 런북](operations-runbook.md) 2.5절.

---

## 6. 로컬에서 보는 법

Docker 는 쓰지 않는다. 각 도구를 공식 배포판(Windows zip 또는 Linux 패키지)으로 받아 직접 실행하고, 이 저장소의 설정 파일을 가리키게 한다.

```powershell
# Prometheus — 로컬 서버 프로세스를 5초마다 긁는다
prometheus --config.file=tools/observability/prometheus.yml

# Grafana — 저장소의 데이터 소스·대시보드 정의를 읽게 한다
$env:GF_PATHS_PROVISIONING = (Resolve-Path tools/observability/grafana/provisioning).Path
$env:MMORPG_GRAFANA_DASHBOARDS = (Resolve-Path tools/observability/grafana/dashboards).Path
grafana server --homepath <Grafana 설치 경로>

# Jaeger — OTLP(4317) 로 받은 트레이스를 보여 준다
jaeger-all-in-one --collector.otlp.enabled=true
```

| 도구 | 주소 | 용도 |
| --- | --- | --- |
| Prometheus | http://localhost:9090 | 메트릭 저장·질의 |
| Grafana | http://localhost:3000 | 대시보드 |
| Jaeger | http://localhost:16686 | 트레이스 |

- `prometheus.yml`이 로컬 프로세스를 전부 scrape한다(`service`·`world`·`map` 라벨). **`scrape_interval: 5s`** — 50ms 틱을 보는데 기본 15초는 너무 성기다.
- Grafana 대시보드는 셋이다. `field-tick.json`: 틱 지연 p50/p95/p99, 틱 처리 시간 p50/p95/p99, 접속 캐릭터 수, 큐 깊이와 마지막 틱 나이, 스냅샷 대역폭. `gateway.json`: 세션, Field 링크, 샤드·작업 큐 깊이, 링크 송신 대기자, 거절·폐기, 로그인 결과. `dbworker-gamelog.json`: 요청 지연, 5xx 비율, DB 오류 분류, 재시도·리미터 거절, 게임 로그 적재·큐·폐기, 로그 싱크 폐기. 모두 `$service` 변수로 인스턴스를 고른다.
- 추적을 보려면 서버 기동 전에 `OTEL_EXPORTER_OTLP_ENDPOINT=http://127.0.0.1:4317`을 설정해야 한다.

> ⚠️ **이 구성은 실행 검증되지 않았다.** 구성 파일의 포트·엔드포인트·지표 이름이 코드와 일치하는지 **대조로만** 확인했다. 9절 참고.

---

## 6.1 SLO와 경보

| 목표 | 경보 조건 | 넘으면 먼저 볼 것 |
| --- | --- | --- |
| 틱 지연 p99 < 10ms | 5분 p99가 10ms 이상 | 아래 7절의 루프 지연→큐 깊이 순서. 상용(Linux) 기준이다 — Windows 개발 머신은 타이머 해상도 15.6ms 때문에 부하가 없어도 p99가 10~20ms로 나와 이 알림이 울린다(`docs/performance-baseline.md`) |
| DB 큐 거절 0 | `field.db.queue.rejected`가 1 이상 | lane별 깊이와 DBWorker 503 |
| 저장 실패 0 | `field.save.failed`가 1 이상 | DB 연결, owner epoch, version 충돌 |
| 퇴장 저장 실패 0 | `field.leave.save_failed`가 1 이상 | drain 시한과 urgent lane |
| 유휴 전달 폐기 0 | `gateway.forward.dropped`가 1 이상 | 세션 폭주와 샤드 큐 |
| readiness 정상 | 한 번이라도 실패 | 의존 Redis·DB와 drain 시작 여부 |

이 표를 집행하는 규칙이 `tools/observability/alerts.yml`이다(25개, `prometheus.yml`의 `rule_files`가 읽는다). SLO 표의 항목에 더해 **지표가 사라진 경우**(`up == 0`, `absent(up{...})` — DBWorker가 멈추면 `/metrics`도 멈춰서 임계값 알림은 가장 심각한 장애에서 조용해진다), 루프 정지(`field_tick_age_seconds > 5`), 표 미적재, 링크 단절·송신 대기, DB 오류·데드락, 게임 로그 폐기·적재 실패, 로그 싱크 폐기, NPC lease 오류를 담았다. severity는 `page`(사람을 깨운다)와 `ticket`(업무 시간)으로 나눴다.

**검증 수준**: YAML 문법과 지표 이름이 코드와 일치하는지만 대조했다. `promtool`과 Prometheus를 띄워 규칙이 로드·평가되는지는 확인하지 못했다(9절). `for:`와 임계값은 로컬 기준이며 상용에서는 오류 예산과 트래픽 패턴에 맞춰 정한다. readiness 실패는 Prometheus 지표가 아니라 HTTP 상태라서 규칙에 없다 — 블랙박스 프로브(blackbox exporter 등)가 `/health/ready`를 부르는 구성이 필요하다.

## 7. 장애가 났을 때 확인하는 순서

증상에서 시작해 좁혀 간다. **위에서 아래로** 본다.

### 0단계 — 무엇이 죽었는가

```powershell
# 로컬 15프로세스의 readiness를 한 번에
25211,25212,25213,25214,25218,25220,25222,25224,25230,25231,25240,25242,26215,26216,26217 | ForEach-Object {
    $r = try { (Invoke-WebRequest "http://127.0.0.1:$_/health/ready" -UseBasicParsing -TimeoutSec 2).StatusCode } catch { "DOWN" }
    "$_ : $r"
}
```

`/health/ready`가 503이면 **응답 본문의 `checks`가 어느 의존성인지 바로 알려 준다.** 여기서 대부분 끝난다.

### 1단계 — 전체가 느린가, 한 맵만 느린가

**틱 지연**을 먼저 본다. 틱이 밀리면 그 맵 전원이 동시에 나빠지므로, "여러 명이 동시에 렉을 호소한다"는 신고는 거의 항상 여기다.

```promql
histogram_quantile(0.99, sum by (le, service) (rate(field_tick_delay_seconds_bucket[1m])))
```

- **delay만 크고 duration은 작다** → 원인이 루프 바깥이다. 2단계로.
- **둘 다 크다** → 루프가 감당 못 한다. `field_tick_commands`와 `field_queue_depth`를 본다.
- **둘 다 작은데 체감이 나쁘다** → 루프는 결백하다. 3단계로. **기준선에서 실제로 이 경우였다.**

### 2단계 — 루프 바깥: GC · ThreadPool

```promql
rate(dotnet_gc_pause_time_seconds_total[1m])      # 초당 GC 정지 시간
dotnet_thread_pool_queue_length_total             # 스레드 기아
rate(dotnet_gc_heap_total_allocated_bytes_total[1m])
```

참고값: 기준선의 32봇 부하에서 **GC 정지는 100초 동안 32ms**, ThreadPool 큐 길이는 **0**이었다. 이보다 크게 벗어나면 그때는 진짜 용의자다.

### 3단계 — 어느 서버가 시간을 쓰는가

Jaeger에서 느린 요청 하나를 열어 단계별 소요 시간을 본다. **입장·맵 전이는 Gateway→Field→DBWorker 전 구간이 보인다.** 장비 변경·스킬은 3절대로 Field부터만 보인다.

트레이스가 없으면 `CorrelationId`로 로그를 잇는다:

```bash
grep -rh "8f39d406ffb34135b32e1c97c3f0b35e" */logs/*.log | sort
```

### 4단계 — DB인가

```promql
dbworker_database_errors_total{kind="Deadlock"}
dbworker_transaction_retries_total
dbworker_limiter_rejected_total          # 동시성 리미터가 거절 중이면 과부하
histogram_quantile(0.95, sum by (le, http_route) (rate(http_server_request_duration_seconds_bucket{service=~"db-worker.*"}[1m])))
```

`kind` 라벨이 데드락·중복키·타임아웃을 갈라 준다.

### 5단계 — 큐가 새는가

```promql
field_queue_depth
increase(field_queue_dropped_total[5m])    # 주인 없는 항목이 버려지는 중
increase(field_queue_rejected_total[5m])   # 큐가 꽉 차 새 항목을 거절 중
```

`dropped`가 계속 오른다면 **Gateway 하나가 사라졌는데 그 소유 항목이 남아 있다는 뜻**이다.

### 6단계 — NPC가 멈췄는가

```promql
npc_lease_status{status="Standby"}   # 다른 인스턴스가 lease 보유
npc_lease_status{status="Faulted"}   # 실패 후 백오프 중
```

`Faulted`가 지속되면 NPC 로그에서 `Result=` 코드를 본다. 현재 **NPCServer는 조용히 멈추지 않고 백오프하며 lease 재획득을 반복한다**(1s→2s→4s, 최대 30s).

---

## 8. 확장 방법

**서버에 지표를 하나 더 붙이려면**: 그 서버의 `*Metrics.cs`에 계기를 추가하고, 이미 등록된 meter 이름 아래 두면 된다. `Program.cs`는 손댈 필요 없다.

**서버를 새로 만들면**: `SharedObservability`를 참조하고 `Program.cs`에 네 줄을 넣는다.

```csharp
builder.AddGameServerLogging(identity.ServiceId);
builder.AddGameServerMetrics(identity.ServiceId, MyMetrics.MeterName);
builder.AddGameServerTracing(identity.ServiceId);
builder.Services.AddHealthChecks().AddServiceCheck<MyService>("my-dep", ...);
// ...
app.UseGameServerRequestLogging();
app.MapGameServerMetrics();
app.MapGameServerHealthChecks();
```

그리고 `tools/observability/prometheus.yml`에 scrape 대상을, `tools/local/Start-Servers.ps1`에 `ReadyUrl`을 추가한다.

**추적을 새 경로로 넓히려면**: 요청-응답 경로인지 먼저 확인한다. **틱 루프 안이면 넣지 마라.**

---

## 9. 알려진 한계와 미검증 항목

정직하게 구분한다.

### 실측으로 확인한 것
- (측정 시점 13프로세스 구성) 프로세스가 각자의 로그 파일에 쓰고 섞임 0건. 하나의 `CorrelationId`가 3서버 로그에 나타나는 사례 25건.
- (측정 시점 13프로세스 구성) 전부 `/metrics` 200 응답. 32봇 부하 2회 동안 틱 지연 히스토그램 정상 수집.
- `/health/live`·`/health/ready`의 판정 분리(DBWorker를 내린 채 Field만 띄워 확인).
- `traceparent`를 실어 보낸 요청이 Field와 DBWorker 로그에 같은 TraceId로 남는 것. **Field의 DB 큐(`DbOperationProcessor`)를 건너서도 유지된다** — 큐가 실행 흐름을 끊으므로 enqueue 시점에 `Activity.Current`를 캡처해 배경 루프에서 복원한다.
- DBWorker의 리미터 거절·DB 오류 분류·재시도 카운터를 의도적으로 유발해 수치 일치 확인.
- Redis를 띄운 상태로 Gateway·Login·CharacterInfo를 포함한 전체 기동과 `Start-Servers.ps1`의 폴링 기동을 실제로 수행했다.
- drain 로그(`Field drained. Characters=8 Failed=0`, `Gateway drained. Sessions=6 Remaining=0`)와 `/internal/shutdown` 후 4.9초 내 종료.
- 게임 로그 517줄 적재, `gamelog_events_dropped_total = 0`.

### 확인하지 못한 것
- **Prometheus·Grafana·Jaeger를 실제로 띄우지 못했다.** 이 저장소는 Docker를 쓰지 않고, 관측 도구를 따로 설치해 띄워 보지도 않았다. 따라서 **"부하 중 Grafana에서 틱 지연 그래프를 본다"와 "Jaeger에서 느린 요청을 단계별로 본다"는 미검증으로 남는다.** PromQL 식과 대시보드 렌더링도 실행 검증되지 않았다. 다만 지표 자체는 각 프로세스의 `/metrics` 응답으로 검증돼 있으므로, 화면이 필요해지면 그때 8절의 스택을 세우면 된다.
- **드롭 지표를 실제 프로세스에서 올려 보지 않았다.** 큐 모드를 `DropWrite`에서 `Wait`로 고쳐 `TryWrite`가 가득 찬 큐에서 false를 돌려주는 것은 단위 테스트(`GameLogQueueTests`)로 확인했지만, 실제 DBWorker에 20,000줄을 보내 `gamelog_events_dropped_total`이 오르는 것까지는 다시 돌려 보지 않았다(Redis·DB를 띄우지 않았다).
- **알림 규칙·새 대시보드를 로드해 보지 않았다.** `alerts.yml`은 YAML 문법과 지표 이름만 대조했고, `gateway.json`·`dbworker-gamelog.json`은 JSON 문법만 확인했다.
- **TCP 게임 링크 구간의 상관 ID는 여전히 끊긴다.** 패킷 봉투를 바꿔야 해서 손대지 않았다. 클라이언트에게 요청 ID를 돌려주지도 않는다.
- 드라이버 DB span(MySQL/PostgreSQL 인스턴스를 띄우지 않았다).
- 일부 카운터의 실제 값(`field_queue_dropped_total` 등) — 부하 중 해당 상황이 발생하지 않아 시계열이 나타나지 않았다. 카운터는 첫 증가 전까지 노출되지 않는다.

### 상용 서버라면 다르게 했을 것
- **`/metrics`를 서비스 포트에 같이 싣지 않는다.** 지금은 LoginServer만 `0.0.0.0:25211`에 바인딩된 공개 서버라 `/metrics`가 외부에서도 읽힌다(요청 수·GC 수치 수준). 나머지 12개는 127.0.0.1 전용이라 무관하다. **접근 제어 쪽에서 닫을 자리**다.
- **로그를 파일이 아니라 수집기로 보낸다**(Loki·Elasticsearch 등). 15프로세스의 파일을 사람이 grep하는 것은 학습용 규모에서만 성립한다.
- **샘플링을 건다.** 지금은 계측한 경로를 100% 추적한다. 요청량이 커지면 비용이 문제가 된다.
- **대시보드를 역할별로 더 나눈다.** 지금은 Field 틱, Gateway, DBWorker·게임 로그 셋이고 Login·CharacterInfo·NPC는 없다(게임 지표가 거의 없다).

---

## 10. 관련 문서

- [부하 측정 기준선](performance-baseline.md) — 이 관측 수단으로 얻은 첫 수치와 병목 분석
- [서버 아키텍처](architecture.md) — 프로세스 구성과 포트

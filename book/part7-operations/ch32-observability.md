# 32장 관측 — 로그·메트릭·추적·게임 로그

> 이 장은 서버가 **자기 상태를 밖으로 어떻게 말하는가**를 다룬다. 로그 한 줄이 어떤 모양으로 파일에 쌓이는지, 숫자가 어떤 이름으로 `/metrics`에 나가는지, 서버 셋을 건너는 요청 하나가 어떻게 같은 ID로 이어지는지, 오케스트레이터가 "이 프로세스에 손님을 보내도 되나"를 어떻게 묻는지를 코드로 따라간다. 그리고 서버 관측과는 목적이 다른 **게임 로그(BI)**, 곧 "게임 안에서 일어난 일을 나중에 SQL로 물어보는" 파이프라인을 끝까지 본다. 이 책 앞 장에서 "지표가 없다", "게이지가 낡는다", "버린 수를 못 센다", "readiness가 거짓이다"라고 흩어져 적어 둔 약점들이 이 장에서 한 표로 모인다(32.6절). 서버를 내리고 올리는 절차는 33장이 맡는다.

**먼저 알고 오면 좋은 것**: [12장](../part4-field/ch12-tick-loop.md)의 틱 지연과 duration(12.3.8절, 12.4.1절), [26장](../part6-concurrency/ch26-actor-queue-backpressure.md)의 큐 열다섯 곳과 지표 표(26.3.13절), [25장](../part6-concurrency/ch25-async-task-cancel.md)의 정상 종료와 W2(25.7.3절). 읽지 않았어도 이 장만으로 따라올 수 있게 필요한 사실은 그때그때 다시 적는다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 로그·메트릭·추적·헬스체크·게임 로그가 **각각 어떤 질문에 답하는지**, 그리고 한 신호로 다른 신호의 질문에 답하려 할 때 왜 실패하는지 말한다.
2. 로그 한 줄의 `[ServiceName] [CorrelationId]`가 어디서 채워지고, 서버 셋의 로그를 하나의 ID로 잇는 경로와 그 경로가 **끊기는 곳**을 코드로 짚는다.
3. 지표 이름이 코드의 `field.tick.delay`에서 `/metrics`의 `field_tick_delay_seconds`가 되는 규칙을 알고, 라벨을 아무거나 달면 왜 안 되는지 말한다.
4. liveness와 readiness가 왜 다른 질문인지, 이 저장소에서 각 서버가 무엇을 판정하는지, 그 판정이 **거짓이 되는 경우**를 실행 결과로 보인다.
5. 게임 로그를 "무엇을 물어볼지"에서 거꾸로 설계하는 법, 적재 경로(GameLogClient → DBWorker → GameLogWriter), 버리는 정책과 그 구현 결함을 안다.
6. 증상에서 출발해 **어느 신호를 먼저 볼지** 정하고, 앞 장의 실제 장애 시나리오 세 개를 지표와 로그로 직접 찾아 본다.
7. 이 저장소의 관측 공백(지표 누락, 낡은 게이지, 세지 못하는 폐기, 거짓 readiness, 로그 폭주, 알림 규칙 없음)을 한 표로 말한다.

---

## 32.1 이 장에서 풀 문제

15개 프로세스가 도는 서버를 상상해 보자. 새벽 두 시에 "필드에서 캐릭터가 다 같이 끊겨 보인다"는 신고가 들어온다. 이때 서버 개발자가 던지는 질문은 한 가지가 아니다.

- **지금 살아 있는 것은 무엇이고 죽은 것은 무엇인가?** (헬스체크가 답한다)
- **언제부터, 얼마나 나빠졌고, 어느 서버에서인가?** (메트릭이 답한다)
- **그 순간 서버가 무슨 말을 했는가?** 예외, 거절, 재시도 (로그가 답한다)
- **내 요청 하나가 Gateway에서 Field, DBWorker로 가는 동안 어디서 막혔는가?** (추적과 상관 ID가 답한다)
- **그 사이 게임 안에서는 무슨 일이 벌어졌는가?** 골드는 늘었나, 아이템은 어디서 생겼나 (게임 로그가 답한다)

학습용 서버는 대개 `Console.WriteLine`으로 끝낸다. 이 저장소는 [AGENTS.md](../../AGENTS.md)의 목표대로 **운영 수단(로그)을 기능과 함께** 갖추려 했다. 그래서 질문마다 다른 신호를 따로 만들고, 6종 서버가 모두 같은 방식으로 붙도록 `SharedObservability`라는 공통 프로젝트를 뒀다. [관측 문서](../../docs/operations-runbook.md#observability)의 0절은 이 순서를 이렇게 정당화한다. 이 프로젝트는 AOI나 전투 루프보다 **측정 수단을 먼저** 만들었다. 부하 측정에서 "봇 32명이 5분을 못 버틴다"는 사실은 클라이언트 쪽 숫자로 얻었지만 **왜**인지는 서버 지표를 붙이고서야 알았다. 게임 루프가 틱당 114µs만 쓰고 큐도 GC도 한가하니 병목은 자원이 아니라 요청을 루프에 직렬로 태우는 구조라는 결론이었다([12장 12.4.1절](../part4-field/ch12-tick-loop.md)에 그 장면이 있다).

이 장은 그 수단이 **지금 어디까지 되어 있고 어디가 비어 있는지**를 이 책의 방식대로 코드와 실행으로 확인한다. 정직하게 먼저 말하면, 이 저장소의 관측은 뼈대가 단단하다. 6종 서버가 같은 템플릿과 같은 경로와 같은 인증을 쓰고, 틱 지연을 duration과 delay로 나눠 재는 설계는 상용 수준이다. 그러나 **실제로 서버를 띄워 한 줄씩 확인해 보니 다섯 군데가 약속과 달랐다.** 게임 로그가 넘쳐도 버린 수가 세어지지 않고, Field의 `/health/ready`가 DBWorker의 DB가 죽어도 정상이라고 답하고, 종료 중 readiness가 503이 아니라 응답 없음이고, `WorldId` 로그 필드는 어디에도 찍히지 않고, 로그를 받치는 비동기 싱크는 느려지면 말없이 버린다. 모두 32.6절에서 다시 만난다.

---

## 32.2 큰 그림

### 32.2.1 다섯 신호와 그 질문

관측을 "로그, 메트릭, 추적" 셋으로 부르는 것이 흔하다. 이 저장소는 여기에 헬스체크와 게임 로그를 더해 **다섯 신호**를 따로 둔다. 각각 답하는 질문이 다르고, 비용도 다르다.

| 신호 | 답하는 질문 | 모양 | 이 저장소의 출구 | 비용과 한계 |
| --- | --- | --- | --- | --- |
| **로그** | 그때 무슨 일이 있었나, 왜 실패했나 | 사건 한 건당 텍스트 한 줄(예외는 여러 줄) | 프로세스별 `logs/*.log` 파일과 표준 출력 | 양이 많다. 합계·추세를 보려면 사람이 센다 |
| **메트릭** | 지금 얼마나, 어느 방향으로 변하는가 | 이름·라벨이 붙은 숫자 시계열 | 각 프로세스의 `GET /metrics` (Prometheus 형식) | 개별 사건의 원인은 모른다. 라벨 조합 수가 비용이다 |
| **추적** | 이 요청 하나가 서버 사이에서 어디에 시간을 썼나 | 요청 하나의 span 트리 | OTLP로 내보내기(환경 변수가 있을 때만) | 계측한 경로만 보인다. 표본 비용이 있다 |
| **헬스체크** | 지금 이 프로세스에 손님을 보내도 되나, 죽었나 | 200/503 두 상태 | `GET /health/live`, `GET /health/ready` | 두 값뿐이라 이유를 모른다(본문은 검사 이름만 준다) |
| **게임 로그** | 게임 안에서 무슨 일이 있었나(재화·아이템·접속) | DB 표의 행 | Log DB의 `GameEvent` | 서버 장애 조사가 아니라 **사업·CS·밸런싱**의 신호다. 잃어도 되는 사본이다 |

한 신호로 다른 신호의 질문에 답하려 하면 실패한다. 메트릭으로 "이 플레이어의 골드가 왜 사라졌나"를 알 수 없고, 로그를 눈으로 훑어 "틱 지연 p99가 10ms를 넘었나"를 알 수 없고, 헬스체크는 "느리다"를 표현하지 못한다. 반대로 한 사건이 있으면 대개 **네 신호에 모두 흔적**이 남는다. 이 장 뒤의 장애 조사(32.4절)는 이 사실을 이용한다. 메트릭으로 "어디가 이상한가"를 좁히고, 로그와 상관 ID로 "왜"를 찾는다.

![다섯 신호의 흐름: 6종 서버에서 로그 파일, /metrics, OTLP, /health, Log DB로 나가는 길과 각 신호를 읽는 쪽](../images/ch32-signal-flow.svg)

### 32.2.2 공통 프로젝트 `SharedObservability`

여섯 서버는 Serilog와 OpenTelemetry 패키지를 **직접 참조하지 않고** `SharedObservability`만 참조한다. 관측 스택을 바꿀 때 고칠 곳을 한 곳으로 모으려는 것이다. 이 프로젝트의 파일은 열 개이고, 파일 하나가 신호 하나에 대응한다.

| 파일 | 한 줄 설명 | 신호 |
| --- | --- | --- |
| `GameServerLogging.cs` | Serilog 구성: 출력 템플릿, 상관 ID enricher, 콘솔·파일 싱크 | 로그 |
| `GameServerRequestLogging.cs` | 받은 HTTP 요청마다 한 줄, 레벨 규칙 | 로그 |
| `LogFields.cs` | 로그 속성 이름 상수 | 로그 |
| `ObservedTaskExtensions.cs` | 기다리지 않는 Task의 실패를 로그로 | 로그 |
| `GameServerMetrics.cs` | OpenTelemetry 메트릭 + Prometheus 내보내기 | 메트릭 |
| `GameServerTracing.cs` | 추적 구성, OTLP 내보내기 | 추적 |
| `GameServerHealthChecks.cs` | `live`/`ready` 두 경로, 검사 어댑터 | 헬스 |
| `ServiceDrain.cs` | 종료 상태와 `not-draining` 검사, `/internal/shutdown` | 헬스·운영 |
| `AdminEndpointHost.cs` | 웹 호스트가 아닌 Gateway에 관리 리스너를 따로 연다 | 메트릭·헬스 |
| `GameLogClient.cs` | Gateway·Field가 게임 로그를 DBWorker로 보내는 통로 | 게임 로그 |

서버마다 `Program.cs`에서 이 확장 메서드를 부른다. 서버를 새로 만들 때 필요한 것은 몇 줄이다. 아래는 Field의 호출 순서다.

```csharp
    builder.AddGameServerLogging(identity.ServiceId);
    // /metrics는 서비스 포트(Urls)에 함께 연다. 프로세스마다 이미 고유한 포트라 충돌이 없다.
    builder.AddGameServerMetrics(identity.ServiceId, FieldMetrics.MeterName);
    // 추적은 입장·전이 같은 요청-응답 경로만 본다.
    builder.AddGameServerTracing(identity.ServiceId, []);
    // 50ms 루프가 이만큼 한 번도 돌지 않았다면 프로세스는 살아 있어도 게임은 멈춘 것이다.
    var tickTolerance = TimeSpan.FromSeconds(5);
    // liveness는 게임 루프만, readiness는 거기에 DBWorker까지 본다.
    // 첫 틱은 기동 후 50ms 안에 돌므로 "아직 틱이 없음"(SinceLastTick이 null)에 유예를 따로 두지 않는다.
    builder.Services.AddServiceDrain();
    builder.Services.AddHealthChecks()
        .AddServiceCheck<FieldRuntime>("field-tick", runtime => runtime.SinceLastTick <= tickTolerance,
            GameServerHealthChecks.LiveTag, GameServerHealthChecks.ReadyTag)
        .AddServiceCheck<DbWorkerClient>("db-worker", (client, token) => client.IsReachableAsync(token),
            GameServerHealthChecks.ReadyTag)
        // 표(스킬·전투·NPC 배치)를 못 읽은 Field는 잘못된 게임을 제공하므로 서비스에 들이지 않는다.
        .AddServiceCheck<FieldRuntime>("catalogs", runtime => runtime.CatalogsReady, GameServerHealthChecks.ReadyTag)
        // 종료가 시작되면 readiness가 먼저 내려간다.
        .AddDrainCheck();
```
*`FieldServer/Program.cs:28-46`*

여섯 서버 중 다섯은 웹 호스트(`WebApplication`)라 `/metrics`와 `/health/*`를 **서비스 포트에 함께** 연다. 프로세스마다 서비스 포트가 이미 고유해서 포트를 따로 두면 오히려 열다섯 개가 더 필요해지기 때문이다. Gateway만 SuperSocketLite TCP 서버라 웹 호스트가 아니므로, 별도 리스너(32.3.6절)로 `서비스 포트 + 1000`에 연다.

```mermaid
flowchart LR
  subgraph P["서버 프로세스 하나"]
    L["Serilog<br/>Enricher: CorrelationId·ServiceName"]
    M["Meter(게임 지표)<br/>+ 런타임·HTTP 계측"]
    T["ActivitySource<br/>+ HTTP 계측"]
    H["헬스 검사<br/>live / ready"]
  end
  L -->|"Async 싱크"| F["logs/서비스명-날짜.log<br/>+ 표준 출력"]
  M -->|"/metrics"| PR["Prometheus<br/>5초마다 scrape"]
  T -->|"OTEL_EXPORTER_OTLP_ENDPOINT<br/>있을 때만"| J["Jaeger 등 수집기"]
  H -->|"/health/*"| O["기동 스크립트·오케스트레이터"]
```

위 그림에서 한 가지를 눈여겨보자. 로그는 **파일로 떨어지고 끝**이다. 이 저장소에는 로그를 모으는 수집기가 없다. Prometheus, Grafana, Jaeger도 설정 파일만 있고 실제로 띄워 검증하지 않았다는 것이 [관측 문서](../../docs/operations-runbook.md#observability) 9절의 정직한 고백이다. 이 장의 실습도 그래서 `/metrics` 본문과 로그 파일을 직접 읽는 데까지다.

### 32.2.3 새로 나오는 말

| 말 | 뜻 | 이 저장소에서 |
| --- | --- | --- |
| **구조화 로그** | 메시지에 속성(키와 값)을 붙여 남기는 로그. 문자열을 이어 붙이지 않고 템플릿과 값을 분리한다 | Serilog. `"... Count={Count}"` 같은 템플릿 |
| **싱크(sink)** | 로그 이벤트를 받아 쓰는 출구 | 콘솔 싱크, 파일 싱크, 둘을 감싼 `Async` 싱크 |
| **Enricher** | 모든 로그 이벤트에 속성을 자동으로 덧붙이는 부품 | `ServiceName`, `WorldId`, `CorrelationId` |
| **상관 ID(CorrelationId)** | 서버를 건너는 요청 하나를 가리키는 ID. 이 저장소에서는 추적의 `TraceId`와 같다 | 로그 템플릿의 두 번째 대괄호 |
| **Meter / 계기** | .NET의 지표 정의 단위. `Counter`(늘기만), `Histogram`(분포), `ObservableGauge`(읽는 순간의 값) | `FieldMetrics` 등 서버별 클래스 |
| **라벨(label, 태그)** | 지표에 붙는 `키=값`. 라벨 값 조합마다 시계열이 하나 생긴다 | `queue="command"`, `lane="Save"` |
| **카디널리티** | 한 지표가 만드는 서로 다른 시계열 수. 라벨 값의 가짓수 곱 | 32.3.4절의 라벨 점검 |
| **scrape** | Prometheus가 주기적으로 `/metrics`를 읽어 가는 일 | `scrape_interval: 5s` |
| **ActivitySource / span** | .NET의 추적 단위 / 그 한 구간 | `MMORPG.Gateway`가 만드는 세 개 |
| **traceparent** | W3C 표준 HTTP 헤더. TraceId를 서버 사이에 실어 나른다 | HTTP 호출에 자동으로 실림 |
| **liveness / readiness** | "살아 있나" / "일을 받을 준비가 됐나" | `/health/live`, `/health/ready` |
| **drain** | 종료 전에 새 손님을 받지 않고 하던 일을 마무리하는 절차 | `not-draining` 검사(32.3.5절), 33장 |

### 32.2.4 이 저장소가 지키는 관측 규칙 다섯 가지

코드와 [관측 문서](../../docs/operations-runbook.md#observability)를 같이 읽으면 규칙이 보인다. 아래 다섯은 코드의 주석과 구조에서 확인한 것이다.

1. **측정이 측정 대상을 바꾸면 안 된다.** 50ms 틱 루프 안에서는 할당을 만들지 않고(`TagList` 구조체와 상수 문자열), `Activity`를 만들지 않는다. 게이지 값은 루프가 밀어 넣고 scrape 스레드는 읽기만 한다(`Volatile`). FieldMetrics 클래스 주석의 첫 문장이 그 약속이다(32.3.4절).
2. **라벨은 유한한 열거만 쓴다.** 캐릭터 ID나 세션 ID는 어떤 지표에도 라벨로 달리지 않는다. `queue`, `lane`, `result`, `kind`, `repository`, `shard`, `map`, `status`처럼 값의 종류가 코드로 정해진 것뿐이다(32.3.4절).
3. **비밀은 어느 신호에도 넣지 않는다.** `LogFields.cs`의 주석은 "토큰·비밀번호·해시는 어떤 이름으로도 로그에 넣지 않는다"고 못 박는다. 헬스체크 응답 본문도 검사 **이름과 상태**만 담고 예외 메시지는 뺀다. 접속 문자열이 새어 나올 수 있어서다(32.3.5절).
4. **잃어도 되는 것과 잃으면 안 되는 것을 길로 나눈다.** 게임 로그는 큐가 차면 버린다. 한 줄도 잃으면 안 되는 재화 증감은 Game DB 트랜잭션 안에서 확정하고, 로그는 그 **사본**이다(32.3.7절).
5. **레벨은 설정, 구조는 코드.** 로그 레벨은 `appsettings.json`에서 바꿔 재배포 없이 조절한다. 싱크와 파일 경로와 템플릿은 코드가 정한다. 템플릿이 설정에 있으면 콘솔과 파일 두 벌이 생겨 한쪽만 고쳤을 때 조용히 어긋나기 때문이다(32.3.1절).

---

## 32.3 코드 따라가기

### 32.3.1 구조화 로그: 한 줄의 해부

로그는 `AddGameServerLogging`이 구성한다. 먼저 출력 템플릿이다.

```csharp
    private const string OutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{ServiceName}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}";
```
*`SharedObservability/GameServerLogging.cs:17-18`*

`{Timestamp}` `[{Level:u3}]` `[{ServiceName}]` `[{CorrelationId}]` `{Message:lj}`의 다섯 칸이다. 이 템플릿을 **명시한 이유**가 있다. Serilog의 기본 출력 템플릿은 enrich로 붙인 속성을 렌더링하지 않는다. `ServiceName`과 `CorrelationId`가 로그 이벤트에 실려는 있어도 파일에는 안 찍혀서 grep이 불가능했다고 [관측 문서](../../docs/operations-runbook.md#observability) 2절이 적었다. 실제 출력은 이렇다. 아래는 이 장을 쓰며 서버를 띄워 얻은 줄이다.

```text
2026-10-22 16:58:45.564 +09:00 [INF] [db-worker-world-1] [0af7651916cd43dd8448eb211c80319d] HTTP POST /internal/runtime/acquire responded 200 in 4.4062 ms
2026-10-22 16:58:45.621 +09:00 [INF] [field-world-1-map-1] [0af7651916cd43dd8448eb211c80319d] HTTP POST /internal/field/join responded 200 in 114.0091 ms
```

![로그 한 줄의 해부: 시각, 레벨, 서비스 이름, 상관 ID, 메시지가 각각 어디서 채워지는지](../images/ch32-log-anatomy.svg)

두 줄은 서로 다른 서버(DBWorker와 Field)의 파일에서 왔지만 두 번째 대괄호가 같다. 32.3.2절이 이 ID를 따라간다. 이제 구성 코드다.

```csharp
        Log.Logger = new LoggerConfiguration()
            .ReadFrom.Configuration(builder.Configuration)
            .Enrich.FromLogContext()
            .Enrich.With(new CorrelationIdEnricher())
            .Enrich.WithProperty(LogFields.ServiceName, serviceName)
            .Enrich.WithProperty(LogFields.WorldId, worldId)
            // 동기 콘솔 싱크는 부하 시 모든 처리 스레드를 잠금 앞에 줄 세운다. 배경 스레드가 대신 쓴다.
            .WriteTo.Async(sink => sink.Console(outputTemplate: OutputTemplate))
            .WriteTo.Async(sink => sink.File(
                $"logs/{serviceName}-.log",
                outputTemplate: OutputTemplate,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14))
            .CreateLogger();
```
*`SharedObservability/GameServerLogging.cs:35-48`*

한 줄씩 읽자.

- **`ReadFrom.Configuration`**: `appsettings.json`의 `Serilog` 섹션(최소 레벨과 네임스페이스별 덮어쓰기)을 읽는다. 여섯 서버가 같은 섹션을 갖는다(아래 설정 참고).
- **`Enrich.FromLogContext()`**: `LogContext.PushProperty`로 붙인 속성을 받는 장치다. 그런데 코드 전체에서 `LogContext`와 `BeginScope`를 부르는 곳은 **한 곳도 없다**(`grep -rn "BeginScope\|PushProperty\|LogContext" --include=*.cs`가 테스트 파일의 빈 구현 하나만 찾는다). 지금은 쓰이지 않는 준비다.
- **`CorrelationIdEnricher`**: 로그 이벤트마다 `Activity.Current?.TraceId`를 `CorrelationId`로 붙인다. 활동이 없으면 **빈 문자열**이다. 이 점이 32.3.2절의 핵심이다.
- **`WithProperty(ServiceName, serviceName)`**: 프로세스 이름. `ServiceIdentity:ServiceId` 설정에서 오고 `field-world-1-map-1`처럼 월드와 맵과 채널이 이름에 들어 있다.
- **`WithProperty(WorldId, worldId)`**: 월드 번호. 그런데 **출력 템플릿에 `{WorldId}`가 없다.** 속성은 이벤트에 실려 있지만 콘솔 싱크도 파일 싱크도 이 속성을 찍지 않는다. 실제 로그 줄(위)에 월드 번호 칸이 없는 것이 그 증거다. 문서가 "`ServiceName`·`WorldId`·`CorrelationId`는 자동으로 채워진다"고 쓴 것은 이벤트 속성에 한해서만 맞고, **사람이 읽는 출력에서 `WorldId`는 보이지 않는다.** 월드 구분은 `ServiceName`(`...-world-1-...`)이 대신한다. 구조화 싱크(JSON)를 붙이면 그때 쓰이는 필드지만 지금은 죽은 필드다.
- **`WriteTo.Async(...)`**: 콘솔과 파일 쓰기를 배경 스레드에 맡긴다. 주석이 이유를 적었다. 동기 콘솔 싱크는 부하 시 모든 처리 스레드를 잠금 앞에 줄 세운다. 그러나 `Async` 래퍼의 **기본값**에는 함정이 있어 32.4.5절에서 직접 실험한다.
- **파일 경로 `logs/{serviceName}-.log`**: 인스턴스마다 다른 파일이다. 처음에는 서버 종류당 경로 하나(`logs/field-.log`)를 설정에 뒀는데, 한 바이너리를 여러 프로세스로 띄우자 Serilog가 잠긴 파일을 피해 `_001`, `_002`를 붙였고 **그 배정이 기동 순서에 따라 달라져** 한 파일에 서로 다른 인스턴스의 로그가 섞였다고 문서가 적었다. 그래서 파일 경로만 코드에서 `ServiceId`로 만든다. `RollingInterval.Day`에 `retainedFileCountLimit: 14`라 최근 14개 파일을 남긴다. 14일 보존이라는 뜻이 아니라 **파일 14개**다(프로세스가 며칠 안 떠 있었다면 14일보다 길게 남는다). 보존 기간을 바꾸려면 재배포가 필요하다.

DBWorker의 `Serilog` 설정은 아래와 같다. 최소 레벨은 `Information`이고 `Microsoft`와 `System.Net.Http.HttpClient`만 `Warning`으로 낮춘다.

```json
  "Serilog": {
    "MinimumLevel": {
      "Default": "Information",
      "Override": {
        "Microsoft": "Warning",
        "System.Net.Http.HttpClient": "Warning"
      }
    }
  },
```
*`DBWorkerServer/appsettings.json:3-11`*

`HttpClient`를 낮추는 것은 필수다. `IHttpClientFactory`의 기본 로그를 두면 2분 만에 Field 로그가 748KB로 찬다고 문서가 적었다(이 수치는 직접 재측정하지 않았다).

로그 레벨의 규약은 문서로 정해 둔 곳이 없다. 대신 `appsettings.json`의 최소 레벨(`Information`)이 모든 서버에 같고, 요청 로그의 레벨은 한 곳에서 정해진다.

```csharp
    public static IApplicationBuilder UseGameServerRequestLogging(this IApplicationBuilder app, params string[] highFrequencyPaths)
        => app.UseSerilogRequestLogging(logging => logging.GetLevel = (context, _, failure) =>
            failure is not null || context.Response.StatusCode >= 500 ? LogEventLevel.Error
            : context.Request.Path.StartsWithSegments(GameServerHealthChecks.PathPrefix)
                || context.Request.Path.StartsWithSegments(GameServerMetrics.ScrapePath)
                || highFrequencyPaths.Any(path => context.Request.Path.StartsWithSegments(path)) ? LogEventLevel.Debug
            : LogEventLevel.Information);
```
*`SharedObservability/GameServerRequestLogging.cs:12-18`*

규칙은 세 줄이다. 실패했거나 응답이 500 이상이면 `Error`, 헬스체크·`/metrics`·넘겨받은 고빈도 경로면 `Debug`, 나머지는 `Information`이다. DBWorker는 `/internal/npcs/owner`를 고빈도 경로로 넘겨 `Debug`로 낮춘다. 이 한 줄(`HTTP POST ... responded 200 in ... ms`)이 있어야 서버 사이 로그를 상관 ID로 이을 수 있다. 정상 경로에서 어느 서버도 요청당 로그를 남기지 않아서, ID를 넣어도 **이을 줄이 없었기** 때문이다.

한 가지 부작용도 있다. `StatusCode >= 500`을 `Error`로 올리므로 readiness가 503이면 **probe 한 번마다 `Error` 줄이 남는다.** 오케스트레이터가 5초마다 부르면 의존성이 죽어 있는 내내 5초마다 `Error` 두 줄(검사 실패와 요청)이 쌓인다. 32.4.2절의 실행에서 직접 봤다.

서버 코드가 부르는 로그 호출의 분포를 대충 세어 보면 레벨 감각이 보인다. 서버 프로젝트의 `.LogDebug(`, `.LogInformation(`, `.LogWarning(`, `.LogError(` 호출은 각각 3, 53, 84, 68번이다(`grep -rho "\.LogXxx("` 기준, 재현 가능한 대략의 수). **`Warning`과 `Error`가 `Information`의 세 배에 가깝다.** `Warning`을 "정상에서 벗어났지만 서비스는 계속"으로, `Error`를 "한 작업이 실패"로 쓴다고 읽히지만 문서로 못 박은 규약은 아니다. 또 첫 인자가 문자열 상수인 호출 208개 가운데 36개(17%)가 한글 메시지다(`Warning` 13, `Error` 17, `Information` 5, `Debug` 1). 나머지는 영어다. **메시지 언어가 섞여 있어** 같은 종류의 사건을 검색하는 문자열이 한 가지가 아니다. 한글 로그가 나쁜 것은 아니지만 검색어를 통일할 필요가 있다.

**한글 로그와 인코딩.** (로그 메시지 템플릿은 영어로 통일했다. 한글은 속성 값에서만 나온다. 아래 인코딩 설정은 그래도 필요하다.) `Console.OutputEncoding = Encoding.UTF8;`를 콘솔 싱크를 만들기 전에 고정한다(26행). 안 하면 Windows 콘솔 코드페이지(949)로 써져 표준 출력을 리다이렉트한 파일이 깨진다. 로그 **파일**은 UTF-8이고 **BOM이 없다.** 이 장을 쓰며 파일의 앞 세 바이트를 보니 `32 30 32`(문자 `202`, 날짜의 시작)였다. 그래서 이 파일을 읽는 쪽이 기본 인코딩을 추측하면 깨진다. Windows PowerShell 5.1에서 직접 해 보았다.

```text
기본값    : DB ?덉쇅 Kind: "Other"
-Encoding UTF8: DB 예외 Kind: "Other"
```

**[실행 확인]** 같은 로그 파일을 `Get-Content 파일`로 읽으면 첫 줄처럼 깨지고, `Get-Content 파일 -Encoding UTF8`로 읽으면 두 번째 줄처럼 읽힌다(PowerShell 5.1.26100). PowerShell 7 이상은 기본이 UTF-8이다. 로그를 사람이 읽는 도구(메모장, `Get-Content`, 오래된 편집기)가 BOM 없는 UTF-8을 CP949로 해석하는 사고는 흔하다. **파일을 열 때는 인코딩을 명시하는 것이 습관이 되어야 한다.**

마지막으로 로그를 남기는 방법 중 하나가 더 있다. 기다리지 않는 `Task`는 예외가 날 때 아무도 모른다(25장). 그래서 공통 확장이 하나 있다.

```csharp
    public static void Observe(this Task task, ILogger logger, string operation)
        => _ = ObserveAsync(task, logger, operation);

    private static async Task ObserveAsync(Task task, ILogger logger, string operation)
    {
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception exception) { logger.LogError(exception, "Background task failed. Operation={Operation}", operation); }
    }
```
*`SharedObservability/ObservedTaskExtensions.cs:8-16`*

`task.Observe(logger, "작업이름")`으로 부르면 취소는 조용히 넘기고 나머지 예외는 `Error`로 남긴다. 로그 검색에서는 `Background task failed. Operation=...`이 "누가 기다리지 않고 던져 둔 일이 실패했다"는 신호다.

### 32.3.2 상관 ID: 서버 셋의 로그를 한 줄로 잇기

앞서 본 두 줄의 `0af7651916cd43dd8448eb211c80319d`가 **상관 ID**다. 이 저장소는 요청 ID를 자체 헤더(`X-Request-Id`)로 만들다가 W3C 표준 `traceparent`로 갈아타고 자체 코드를 전부 지웠다. 상관 ID를 두 벌 유지할 이유가 없기 때문이다. 정리하면 **로그의 `CorrelationId` = 추적의 `TraceId`**다. 그래서 로그에서 본 ID를 Jaeger에 그대로 넣으면 그 요청의 span이 나온다.

ID는 이렇게 흘러간다.

![상관 ID가 서버를 건너는 모습: Gateway가 연 span의 TraceId가 traceparent로 Field와 DBWorker에 실리고 같은 값이 세 로그 파일에 찍힌다(움직이는 그림)](../images/ch32-correlation-flow.svg)

흐름을 단계로 풀면 다음과 같다.

1. **시작점은 Gateway의 입장 워커다.** 클라이언트는 TCP로 들어오므로 ASP.NET Core 계측이 만들어 주는 시작점이 없다. 입장 워커가 명령 하나를 꺼낼 때 직접 `Activity`(span)를 연다.

```csharp
        foreach (var command in _commands.GetConsumingEnumerable())
        {
            // Gateway는 TCP로 들어오므로 여기가 추적의 시작점이다. Field·DBWorker의 span과 로그가 이 TraceId로 이어진다.
            using var activity = GatewayTracing.Source.StartActivity("field admission", ActivityKind.Server);
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:640-643`*

   span을 직접 만드는 곳은 이 저장소에 **세 곳**뿐이다. 입장(`field admission`), 맵 전이(`field transfer`), 5초 주기 갱신(`field renew`). 모두 `GatewayTracing`의 `ActivitySource`에서 나온다.

```csharp
public static class GatewayTracing
{
    public const string ActivitySourceName = "MMORPG.Gateway";

    public static readonly ActivitySource Source = new(ActivitySourceName);
}
```
*`GatewayServer/GatewayTracing.cs:7-12`*

2. **Field를 부르면 `traceparent`가 자동으로 실린다.** `FieldAdmissionProcessor`가 `HttpClient`로 Field의 `/internal/field/join`을 호출할 때, OpenTelemetry의 HttpClient 계측이 현재 `Activity`의 TraceId를 `traceparent` 헤더에 싣는다. 별도 `DelegatingHandler`가 필요 없다는 주석이 생성자에 있다.
3. **Field는 받은 헤더에서 TraceId를 이어받는다.** ASP.NET Core 계측이 새 서버 span을 같은 TraceId로 만들고, 그 요청을 처리하는 동안 `Activity.Current`가 채워진다. 그 순간 Field의 `CorrelationIdEnricher`가 그 값을 로그 줄에 붙인다.
4. **큐를 건너는 곳에서 흐름이 끊길 뻔한다.** Field는 DBWorker를 부를 때 `DbOperationProcessor`의 레인 큐에 일감을 넣는다. 일감은 **다른 스레드(레인 소비자)**에서 실행되므로 `Activity.Current`는 비어 있다. 그래서 큐에 넣을 때 캡처했다가 소비자에서 되살린다.

```csharp
        // 큐를 건너면 호출자의 실행 흐름이 끊긴다. 추적 문맥을 여기서 캡처해 배경 루프에서 되살린다.
        // 이것이 없으면 DBWorker 호출이 새 트레이스로 시작해 입장 요청이 Gateway부터 이어지지 않고, 로그의 상관 ID도 끊긴다.
        var caller = Activity.Current;
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Writer(lane).TryWrite(async stop =>
        {
            var previous = Activity.Current;
            Activity.Current = caller;
            try { completion.TrySetResult(await operation(stop)); }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { Activity.Current = previous; }
        }))
```
*`FieldServer/Infrastructure/DbOperationProcessor.cs:101-112`*

   주석의 말대로 이것이 없으면 DBWorker 호출이 새 트레이스로 시작해 입장 요청이 Gateway부터 이어지지 않고 로그의 상관 ID도 끊긴다. 이 복원 코드는 [관측 문서](../../docs/operations-runbook.md#observability) 9절이 "Field의 DB 큐를 건너서도 유지된다"고 확인한 사실이다.
5. **DBWorker도 같은 방식으로 이어받는다.** 그래서 서로 다른 세 프로세스의 로그 파일이 한 ID로 이어진다.

**[실행 확인]** 이 흐름을 Gateway 없이 확인했다. Field와 DBWorker를 띄우고 캐릭터 하나를 만든 뒤, Field의 `POST /internal/field/join`에 `traceparent: 00-0af7651916cd43dd8448eb211c80319d-00f067aa0ba902b7-01` 헤더를 직접 달아 호출했다(Gateway가 하는 일을 흉내 낸 것이다). 두 서버의 로그 파일에서 그 ID를 찾으면 위에서 본 두 줄만 나온다. DBWorker의 `runtime/acquire` 줄이 먼저고 Field의 `field/join` 줄이 나중이다(응답은 호출이 끝난 뒤에 쓰이기 때문이다).

**끊기는 곳**도 정직하게 적는다.

| 구간 | 상태 | 근거 |
| --- | --- | --- |
| 입장·맵 전이: Gateway → Field → DBWorker | **이어진다** | 위 실행. Gateway가 span을 열고 HTTP로 부른다 |
| 장비 변경·스킬 사용: Gateway → Field | **끊긴다** | 이 구간은 HTTP가 아니라 TCP 게임 링크이고, 패킷 봉투에 TraceId를 싣는 칸이 없다. `SharedProtocol`에서 `traceparent`·`TraceId`를 찾는 코드가 없다. 문서도 같은 한계를 적었다 |
| 배경 루프의 로그 | **빈 상관 ID** | `Activity.Current`가 없으면 `[]`. 아래 실행 |
| 게임 로그 전송 | **배치마다 새 트레이스**(도출) | `GameLogClient`의 1초 배치 POST는 요청을 대표하는 활동 없이 시작되므로 HTTP 계측이 새 트레이스를 연다 |
| 클라이언트 | **ID를 받지 못한다** | 응답에 TraceId를 실어 주는 코드가 없어, 사용자가 "방금 오류가 났다"고 해도 어느 ID인지 서버가 모른다 |

세 번째 줄은 실제로 봤다. DBWorker의 DB가 깨진 채로 Field를 띄웠을 때, Field의 카탈로그 로드 경고는 이렇게 찍혔다.

```text
2026-10-22 16:52:24.616 +09:00 [WRN] [field-world-1-map-1] [] Skill catalog load failed. Skills are unavailable on this field.
```

같은 시각 DBWorker에는 `[05da1839f668f97bb8c2598faeaa6143]`이라는 ID가 붙은 `ERR` 줄이 있다(`[SkillRepository.List] DB 예외 Kind: "Other"`). 사람은 시각으로 짝을 맞출 수 있지만 **ID로는 이을 수 없다.** Field의 경고 줄은 기동 루프가 아무 활동 없이 남긴 줄이라 상관 ID가 비어 있다. 두 서버의 같은 사건이 서로 다른 ID로 흩어진 것이다. 이 약점은 32.6절에 올린다.

### 32.3.3 추적: span을 어디까지 만드는가

추적 구성은 한 곳이다.

```csharp
    public static void AddGameServerTracing(this IHostApplicationBuilder builder, string serviceName,
        string[] activitySourceNames, params string[] periodicPaths)
    {
        string[] excludedPaths = [.. ObservabilityPaths, .. periodicPaths];
        builder.Services.AddOpenTelemetry()
            // 서비스 이름이 Jaeger의 Service 목록이 된다. 어느 프로세스의 span인지 구분하는 근거다.
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(activitySourceNames)
                    .AddAspNetCoreInstrumentation(options =>
                        options.Filter = context => !IsExcluded(excludedPaths, context.Request.Path.Value))
                    .AddHttpClientInstrumentation(options =>
                        options.FilterHttpRequestMessage = request => !IsExcluded(excludedPaths, request.RequestUri?.AbsolutePath));

                // Jaeger가 없는 환경에서 내보내기를 켜 두면 닿지 않는 곳으로 재시도만 쌓인다.
                // 수집기 주소가 있을 때만 보낸다. 없어도 TraceId는 그대로 만들어지므로 로그 상관은 살아 있다.
                if (!string.IsNullOrWhiteSpace(builder.Configuration[OtlpEndpointVariable]))
                    tracing.AddOtlpExporter();
            });
    }
```
*`SharedObservability/GameServerTracing.cs:27-48`*

읽을 곳이 네 가지다.

- **`AddSource(activitySourceNames)`**: 서버가 직접 만드는 span의 원본 이름을 등록한다. Gateway는 `["MMORPG.Gateway"]`를, DBWorker와 Login은 `["MySqlConnector", "Npgsql"]`(드라이버 span)을, 나머지는 `[]`를 넘긴다. 등록하지 않은 `ActivitySource`는 `StartActivity`가 `null`을 돌려주므로 비용이 거의 없다.
- **`AddAspNetCoreInstrumentation` + `AddHttpClientInstrumentation`**: 서버 span(들어오는 HTTP)과 클라이언트 span(나가는 HTTP)과 `traceparent` 전파를 준다. 직접 만들 이유가 없는 것은 만들지 않는다.
- **`Filter`로 제외하는 경로**: `/metrics`와 `/health*`는 Prometheus와 오케스트레이터가 주기적으로 긁는다. 추적할 요청이 아니다. DBWorker는 `"/internal/npcs/owner"`(주기 호출)도 뺀다.
- **OTLP는 환경 변수가 있을 때만.** `OTEL_EXPORTER_OTLP_ENDPOINT`가 없으면 내보내기를 켜지 않는다. 그래도 TraceId는 만들어지므로 로그 상관은 살아 있다. Jaeger가 없는 환경에서 닿지 않는 곳으로 재시도만 쌓이는 일을 피한 것이다.

그리고 **틱 루프 안에서는 span을 만들지 않는다.** 50ms 루프와 100ms NPC 루프 안에서 `Activity`를 만들면 표본 비용이 측정 대상을 왜곡한다. 그래서 추적은 요청-응답 경로로 한정되고, 장비·스킬 같은 틱 안 경로는 위 표처럼 끊긴다. 그렇다고 이것이 "Gateway의 모든 로그에 ID가 붙는다"는 뜻은 아니다. ID가 붙는 것은 위 세 span 안에서 남기는 로그뿐이다.

표본 추출은 없다. 이 저장소는 계측한 경로를 **100% 추적한다.** 학습용 규모에서는 문제가 없지만 요청량이 커지면 비용이 문제가 되며, 상용이라면 표본 추출(32.5절)을 건다.

### 32.3.4 메트릭: 이름, 라벨, 서버별 지도

#### Prometheus 형식 읽기

각 프로세스는 `GET /metrics`로 현재 값을 **텍스트**로 내놓는다. Prometheus는 그것을 주기적으로 긁어 가 시계열로 저장한다(pull 방식). 아래는 이 장을 쓰며 띄운 Field에서 읽은 일부다. 접속자가 없는 유휴 상태다.

```text
# TYPE field_tick_delay_seconds histogram
# HELP field_tick_delay_seconds 틱이 예정보다 늦게 시작한 정도. 플레이어가 체감하는 밀림이다.
field_tick_delay_seconds_sum{otel_scope_name="MMORPG.Field"} 3.7545401
field_tick_delay_seconds_count{otel_scope_name="MMORPG.Field"} 1721
field_tick_delay_seconds_bucket{otel_scope_name="MMORPG.Field",le="0.0005"} 1433
field_tick_delay_seconds_bucket{otel_scope_name="MMORPG.Field",le="0.01"} 1437
field_tick_delay_seconds_bucket{otel_scope_name="MMORPG.Field",le="0.02"} 1721
field_tick_delay_seconds_bucket{otel_scope_name="MMORPG.Field",le="+Inf"} 1721
# TYPE field_queue_depth gauge
field_queue_depth{otel_scope_name="MMORPG.Field",queue="command"} 0
field_queue_depth{otel_scope_name="MMORPG.Field",queue="public packet"} 0
field_db_queue_depth{otel_scope_name="MMORPG.Field",lane="Save"} 0
```

읽는 법은 이렇다.

- `# TYPE`이 종류를 말한다. **히스토그램**은 `_bucket`(누적 개수, `le`는 "이 값 이하"), `_sum`(합), `_count`(개수) 셋으로 나간다. 평균은 `sum/count`로, 분위수(p99 등)는 `histogram_quantile`로 계산한다. 위 값에서 `1721`틱 동안 delay 합이 `3.7545`초이므로 **평균 2.18ms**다(실행 값). `le="0.0005"` 칸이 1433이니 **83%의 틱이 0.5ms 안에 시작했고**, `le="0.01"`에서 `le="0.02"` 사이에 284틱(16.5%)이 있다. 이 10~20ms 덩어리는 Windows 타이머 해상도 때문이라고 12장이 설명한 것과 같은 모양이다.
- **게이지**는 지금 값 하나다. `queue="command"`처럼 라벨이 시계열을 나눈다.
- `otel_scope_name`은 어느 `Meter`가 만든 지표인지다. 서비스 이름은 **지표마다 붙지 않고** 별도 `target_info` 한 줄에 실린다(`GameServerMetrics`의 주석). 그래서 Prometheus 설정이 scrape 대상마다 `service` 라벨을 붙인다(아래).

**이름 변환 규칙.** 코드에서 `field.tick.delay`로 정의한 이름은 `/metrics`에서 `field_tick_delay_seconds`가 된다.

```mermaid
flowchart LR
  A["코드<br/>field.tick.delay<br/>단위 s"] -->|"점을 밑줄로"| B["field_tick_delay"]
  B -->|"단위 s를 이름 끝에"| C["field_tick_delay_seconds"]
  C -->|"히스토그램이면"| D["_bucket · _sum · _count"]
  E["코드<br/>field.queue.dropped<br/>카운터"] -->|"점을 밑줄로"| F["field_queue_dropped"]
  F -->|"카운터는 _total"| G["field_queue_dropped_total"]
```

규칙은 점을 밑줄로 바꾸고, 단위(`s`, `By`)를 이름 끝에 붙이고(`s`는 `_seconds`, 바이트는 `_bytes`), 카운터에는 `_total`을 붙이는 것이다. `{item}`처럼 중괄호로 감싼 단위는 이름에 붙지 않는다. 코드의 이름으로 검색하다가 안 나오면 이 변환을 떠올리면 된다.

**카운터는 한 번도 증가하지 않으면 `/metrics`에 나타나지 않는다.** 12장에서 `field_command_failed_total`로 확인했고, 이 장에서는 `gamelog_events_dropped_total`로 다시 만난다(32.4.3절). 그래서 "값이 0이면 알림"은 성립하지 않는다. 알림은 `rate(...) > 0`이나 `increase(...[5m]) > 0`으로 걸어야 한다.

#### 지표를 어떻게 등록하는가

공통 등록 코드는 짧다.

```csharp
    public static void AddGameServerMetrics(this IHostApplicationBuilder builder, string serviceName, params string[] meterNames)
    {
        builder.Services.AddOpenTelemetry()
            // 서비스 이름은 Prometheus의 target_info로 나간다. 어느 프로세스의 수치인지 구분하는 근거다.
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithMetrics(metrics => metrics
                .AddMeter(meterNames)
                // GC 컬렉션·일시정지, 할당률, ThreadPool 큐 길이는 런타임 계측이 전부 준다. 직접 만들지 않는다.
                .AddRuntimeInstrumentation()
                // 엔드포인트별 요청율·지연(http.server.request.duration)과 서버 간 호출 지연도 기본 계측이 준다.
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddPrometheusExporter());
```
*`SharedObservability/GameServerMetrics.cs:18-30`*

`AddMeter(meterNames)`는 **서버가 만든 `Meter`의 이름을 수집기에 등록**한다. 이름이 어긋나면 지표가 조용히 안 나온다. `AddRuntimeInstrumentation`은 GC 횟수·정지 시간·할당률·스레드풀 큐 길이를 준다(`dotnet_gc_*`, `dotnet_thread_pool_*`). `AddAspNetCoreInstrumentation`은 엔드포인트별 요청 지연(`http_server_request_duration_seconds{http_route=...}`)을, `AddHttpClientInstrumentation`은 서버 간 호출 지연을 준다. 이 셋은 직접 만들지 않는 것이 원칙이다. LoginServer와 CharacterInfoServer는 게임 지표 없이 이 공통 지표만 낸다.

#### FieldMetrics: 틱 루프 안에서 쓰는 계측

서버마다 지표 클래스가 하나씩 있다(`FieldMetrics`, `GatewayMetrics`, `DbWorkerMetrics`, `NpcMetrics`). Field의 것이 가장 정교하다. 틱 지표의 버킷 경계는 계기 정의에 박혀 있다.

```csharp
    // 50ms 루프를 재는 히스토그램이라 기본 버킷(ms 기준 0~1000)이 전혀 맞지 않는다. 경계를 직접 준다.
    // 0.5ms부터 500ms까지 — 정상 틱(수 ms)과 완전히 밀린 틱(수백 ms)이 같은 그래프에서 보여야 한다.
    private static readonly InstrumentAdvice<double> TickSecondsAdvice = new()
    {
        HistogramBucketBoundaries = [0.0005, 0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.25, 0.5],
    };
```
*`FieldServer/Infrastructure/FieldMetrics.cs:15-20`*

OpenTelemetry의 기본 히스토그램 버킷은 밀리초 기준 0~1000이라 50ms 루프에 전혀 맞지 않는다. 그래서 0.5ms부터 500ms까지 정상 틱(수 ms)과 완전히 밀린 틱(수백 ms)이 한 그래프에 보이는 경계를 직접 줬다. 틱 하나를 기록하는 곳은 둘로 나눠 잰다.

```csharp
    public void RecordTick(TimeSpan duration, TimeSpan delay, int commands)
    {
        _tickDuration.Record(duration.TotalSeconds);
        _tickDelay.Record(delay.TotalSeconds);
        _tickCommands.Record(commands);
    }
```
*`FieldServer/Infrastructure/FieldMetrics.cs:87-92`*

`duration`은 한 틱이 **실제로 일한 시간**, `delay`는 직전 틱 시작부터 이번 틱 시작까지의 간격에서 50ms를 뺀 값이다. 둘이 다른 이야기를 하므로 따로 잰다는 것이 12장의 핵심이었다. 유휴 실행 값으로 보면 `duration` 합계 `0.0313`초를 `1721`틱으로 나눈 **평균 18µs**, `delay` 평균은 2.18ms였다. 일은 거의 안 하는데 깨어나는 것이 느린(타이머 해상도) 전형적 유휴 모양이다. 이 구분이 장애 때 어떻게 쓰이는지는 32.4.1절이다.

게이지는 반대 방향으로 값을 받는다. 접속자 수는 루프가 밀어 넣는다.

```csharp
    /// <summary>접속자 수는 권위 루프가 밀어 넣는다. 다른 스레드가 월드(딕셔너리)를 들여다보지 않게 하기 위해서다.</summary>
    public void RecordCharacters(int characters) => Volatile.Write(ref _characters, characters);
```
*`FieldServer/Infrastructure/FieldMetrics.cs`의 `RecordCharacters`*

**[고쳐짐]** 큐 깊이는 처음에는 이 방식(`RecordWorldState`가 명령·나가는 큐의 깊이를 `Volatile.Write`)이었고, 그래서 루프가 멈추면 게이지가 낡았다(26장 26.3.13절: 큐 8,192건에 게이지 0). 지금은 `ObserveLoop`가 지표를 읽는 순간 `ConcurrentQueue.Count`를 세고(전이 요청 큐도 더했다), 마지막 틱의 나이를 `field.tick.age`로 내보낸다. 아래 이 절의 서술 중 "틱 시작 시점"은 고치기 전의 의미다.

루프가 매 틱 값을 `Volatile.Write`로 밀어 넣고, scrape 스레드가 `Volatile.Read`로 읽는다. 다른 스레드가 월드 자료구조를 들여다보지 않게 하려는 설계다. 대가는 **루프가 멈추면 값이 낡는다**는 것이다. 큐에 8,192건이 쌓여 있어도 루프가 죽었다면 게이지는 마지막으로 밀어 넣은 값(0일 수도 있다)을 계속 보여 준다. 26.3.13절이 "큐가 가득 찬 채 게이지 0"을 실행으로 확인했다. 그래서 큐 깊이 게이지는 반드시 `field_tick_delay`나 헬스체크의 "마지막 틱 나이"와 **짝으로** 본다.

#### 서버별 핵심 지표 지도

코드를 전수 조사해 지표를 서버별로 모았다(`Meter`를 만드는 곳 다섯 군데, 계기 정의를 하나씩 확인했다). 그림은 "무엇이 어디서 나오고, 어떤 질문에 답하는가"를 한 장에 놓았다.

![서버별 핵심 지표 지도: Field, Gateway, DBWorker, NPC, 공통 런타임 계측과 각 지표가 답하는 질문](../images/ch32-metrics-map.svg)

표로 다시 적는다. 이름은 `/metrics`에 나오는 형태다. 라벨 칸이 **카디널리티 점검 결과**다.

| 서버 | 지표 | 종류 | 라벨(값의 가짓수) | 답하는 질문 |
| --- | --- | --- | --- | --- |
| Field | `field_tick_delay_seconds` | 히스토그램 | — | 틱이 예정보다 얼마나 늦게 시작했나 |
| Field | `field_tick_duration_seconds` | 히스토그램 | — | 한 틱이 실제로 일한 시간 |
| Field | `field_tick_commands` | 히스토그램 | — | 한 틱에서 명령을 몇 개 처리했나 |
| Field | `field_characters` | 게이지 | — | 접속자 수 |
| Field | `field_queue_depth` | 게이지 | `queue`(3) | 명령·나가는 큐·전이 요청 큐의 깊이(**읽는 순간**. 고치기 전에는 2개, 틱 시작 시점) |
| Field | `field_tick_age_seconds` | 게이지 | — | 마지막 틱이 시작된 뒤로 지난 시간(고쳐짐으로 추가. 루프가 멈추면 오른다) |
| Field | `field_db_queue_depth` | 게이지 | `lane`(3) | DB 레인 대기 수 |
| Field | `field_queue_rejected_total` / `field_queue_dropped_total` | 카운터 | `queue`(3) | 상한을 넘겨 거절 / 수명이 지나 폐기 |
| Field | `field_db_queue_rejected_total` | 카운터 | `lane`(3) | DB 레인이 가득 차 거절 |
| Field | `field_save_failed_total` | 카운터 | `result`(열거형) | 저장 실패(원인별) |
| Field | `field_leave_save_failed_total` | 카운터 | — | 퇴장 마지막 저장 실패 |
| Field | `field_command_failed_total` | 카운터 | — | 루프 안 명령 예외 |
| Field | `field_aoi_cycle_skipped_total` | 카운터 | — | 느린 세션 때문에 시야 갱신을 건너뛴 주기 |
| Field | `field_packet_oversized_total` | 카운터 | — | 프레임 상한을 넘어 버린 패킷 |
| Field | `field_anomaly_detected_total` | 카운터 | `kind` | 사람답지 않은 조작 관찰 |
| Field | `field_snapshot_sent_bytes_total` | 카운터 | — | Gateway로 보낸 바이트(대역폭) |
| Gateway | `gateway_sessions` | 게이지 | — | 접속 세션 수 |
| Gateway | `gateway_queue_depth` | 게이지 | `shard`(4) | 샤드 큐 깊이 |
| Gateway | `gateway_field_link` | 게이지 | `map`, `channel` | 맵·채널별 Field 링크 연결(1=연결) |
| Gateway | `gateway_packets_total` | 카운터 | — | 처리한 패킷 수 |
| Gateway | `gateway_auth_total` | 카운터 | `result`(오류 코드 열거형) | 로그인 결과 |
| Gateway | `gateway_rate_limited_total` | 카운터 | `kind`(4) | 속도 제한으로 버린 패킷 |
| Gateway | `gateway_session_resumed_total` | 카운터 | `result`(2) | 재접속 이어 붙이기 |
| Gateway | `gateway_forward_dropped_total` | 카운터 | — | 보낼 세션이 없어 버린 Field 패킷 |
| DBWorker | `dbworker_limiter_rejected_total` | 카운터 | — | 동시성 리미터가 거절한 요청 |
| DBWorker | `dbworker_transaction_retries_total` | 카운터 | `repository` | 트랜잭션 재시도 |
| DBWorker | `dbworker_database_errors_total` | 카운터 | `repository`, `kind` | 분류된 DB 오류(데드락은 `kind="Deadlock"`) |
| DBWorker | `gamelog_events_accepted_total` / `_dropped_total` | 카운터 | — | 게임 로그 적재 큐 입장 / 폐기 |
| NPC | `npc_loop_delay_seconds` | 히스토그램 | — | 순찰 루프 지연 |
| NPC | `npc_count` | 게이지 | — | 이 서버가 돌리는 NPC 수 |
| NPC | `npc_lease_status` | 게이지 | `status`(4) | lease 상태(현재 상태만 1) |
| 공통 | `dotnet_gc_*`, `dotnet_thread_pool_*` 등 | 런타임 계측 | — | GC 정지·할당률·스레드풀 기아 |
| 공통 | `http_server_request_duration_seconds` | 히스토그램 | `http_route` 등 | 엔드포인트별 요청율·지연 |

**라벨 카디널리티 점검.** 표의 라벨은 모두 **코드로 값이 정해진 열거**다. `queue`는 `command`·`public packet`·`transfer request`, `lane`은 `DbLane` 열거형(Admission·Save·Content), `result`는 `CharacterServiceResult`나 `GatewayErrorCode`의 `ToString()`, `shard`는 샤드 개수, `map`은 맵 개수다. 캐릭터 ID, 세션 ID, 계정 ID, IP 주소는 어느 지표에도 라벨이 아니다. 이것이 중요한 이유는 라벨 값 하나마다 시계열이 하나 늘기 때문이다. 접속자 5,000명이 있는 서버에서 `characterId`를 라벨로 달면 지표 하나가 5,000개 시계열이 되고, 캐릭터가 교체될수록 시계열이 계속 늘어 Prometheus의 메모리를 먹는다. 그래서 "누가"를 알고 싶으면 지표가 아니라 **로그**(`CharacterId=`)나 게임 로그를 본다.

`http_route`는 요청 URL이 아니라 **라우트 템플릿**(`/internal/runtime/acquire`)이라 값이 정해져 있다. 이 구분이 중요한 이유는 반대로 URL 전체(`/ops/item/restore?characterId=7`)를 라벨로 달았다면 요청마다 새 시계열이 생겼을 것이기 때문이다.

**서버 코드의 사용 여부.** 지표를 정의만 하고 아무도 부르지 않는 경우를 확인했다. 위 표의 Field 지표 열여섯 개와 Gateway 여덟 개, NPC 셋, DBWorker 셋의 기록 메서드 호출 지점이 모두 서버 코드에 한 곳 이상 있다. 정의만 있고 죽은 지표는 없다.

#### Prometheus와 Grafana 설정

수집 설정은 `tools/observability/prometheus.yml`이다.

```yaml
global:
  # 50ms 틱을 보려면 기본 15초 간격으로는 너무 성기다.
  scrape_interval: 5s
  evaluation_interval: 15s

scrape_configs:
  - job_name: field
    static_configs:
      - targets: ["127.0.0.1:25218"]
        labels: { service: field-world-1-map-1, world: "1", map: "1" }
```
*`tools/observability/prometheus.yml:4-13`*

핵심은 두 가지다. **`scrape_interval: 5s`**: 50ms 틱을 보는데 기본 15초는 너무 성기다. 5초 간격이면 `rate(...[1m])`에 12개 표본이 들어간다. **`labels: { service: ... }`**: 앞서 본 대로 지표 본문에는 서비스 이름이 없으므로 scrape 대상 설정이 `service`·`world`·`map` 라벨을 덧붙인다. 대시보드 질의의 `{service=~"$service"}`가 이 라벨에 의존한다. 즉 **라벨의 진짜 출처는 코드가 아니라 설정 파일**이다. 설정과 실제 프로세스가 어긋나면(예: 기동 스크립트가 채널을 더 띄우는데 `prometheus.yml`에는 6개뿐) 그 프로세스는 조용히 수집에서 빠진다. `Start-Servers.ps1 -Map1Channels 5`(부하 시험용)가 추가로 띄우는 채널 3~5의 Field(포트 25256·25258·25260)는 이 파일에 없다.

Grafana 대시보드는 하나(`field-tick.json`)로, 패널이 다섯이다: 틱 지연 p50/p95/p99, 틱 처리 시간 p50/p95/p99, 접속 캐릭터 수, 큐 깊이, 스냅샷 대역폭. **알림 규칙은 없다.** `rule_files`도 `alerting:` 절도 없고 `tools/observability/`에 규칙 파일이 없다. 문서(6.1절)가 의도적이라고 밝힌다. 관측 스택을 실제로 배포하지 않은 채 규칙 파일을 두면 거짓 완성도를 만들기 때문이다. 대신 6.1절에 "목표 → 경보 조건 → 먼저 볼 것"의 운영 계약 표만 있다(틱 지연 p99 10ms, DB 큐 거절 0, 저장 실패 0 등).

Prometheus는 이 PC에 설치돼 있지 않아 **설정을 실행으로 검증하지 못했다.** 대신 두 가지를 확인했다(32.7절 실습 7). `prometheus.yml`이 YAML로 읽히고 job 여섯 개와 대상 주소가 나오는지, 대시보드의 질의가 쓰는 지표 이름 다섯 개가 실제로 띄운 Field의 `/metrics`에 존재하는지다. 둘 다 통과했다. 그러나 그것은 "이름이 존재한다"까지이고 PromQL 식이 올바른 그래프를 그리는지는 확인하지 못했다.

### 32.3.5 헬스체크: live와 ready는 다른 질문이다

공통 구현은 `GameServerHealthChecks`다. 두 경로를 만든다.

```csharp
    public static void MapGameServerHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks(LivePath, OptionsFor(LiveTag));
        endpoints.MapHealthChecks(ReadyPath, OptionsFor(ReadyTag));
    }

    // 태그가 붙은 검사만 그 경로에서 돈다. 등록된 검사가 하나도 없으면 "프로세스가 응답한다"가 그대로 판정이다.
    private static HealthCheckOptions OptionsFor(string tag) => new()
    {
        Predicate = registration => registration.Tags.Contains(tag),
        ResponseWriter = WriteReportAsync,
    };
```
*`SharedObservability/GameServerHealthChecks.cs:38-49`*

`Predicate = registration => registration.Tags.Contains(tag)`가 핵심이다. 검사마다 태그(`live`, `ready`)를 달아 두면 어느 경로에서 도는지가 정해진다. **등록된 검사가 하나도 없으면 "프로세스가 응답한다"가 그대로 판정**이다(그래서 대부분의 서버에서 live는 200만 돌려주는 검사가 된다). 응답 본문은 이렇게 쓴다.

```csharp
    private static Task WriteReportAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        // 어느 검사가 걸렸는지까지만 알린다. 설명과 예외 메시지에는 접속 문자열이 섞일 수 있어 내보내지 않는다.
        var checks = report.Entries.ToDictionary(entry => entry.Key, entry => entry.Value.Status.ToString());
        return context.Response.WriteAsJsonAsync(new HealthReportView(report.Status.ToString(), checks));
    }

    private sealed record HealthReportView(string Status, IReadOnlyDictionary<string, string> Checks);
```
*`SharedObservability/GameServerHealthChecks.cs:51-59`*

주석대로 **어느 검사가 걸렸는지까지만** 알린다. 설명(Description)과 예외 메시지에는 접속 문자열이 섞일 수 있어서다. 검사 하나의 어댑터는 판정식 한 줄만 서버가 갖게 한다.

```csharp
internal sealed class ServiceHealthCheck<TService>(TService service, Func<TService, CancellationToken, Task<bool>> probe)
    : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken token)
    {
        // 의존성이 죽어 있으면 예외가 정상 경로다. 준비되지 않았다고만 답하고 끝낸다.
        try { return await probe(service, token) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy(); }
        catch (Exception exception) { return HealthCheckResult.Unhealthy(exception: exception); }
    }
}
```
*`SharedObservability/GameServerHealthChecks.cs:63-72`*

의존성이 죽어 있으면 예외가 정상 경로이므로 예외를 `Unhealthy`로 바꿔 답한다. 이 저장소가 서버마다 어떤 검사를 쓰는지는 각 `Program.cs`에서 읽었다.

| 서버 | `/health/live` | `/health/ready` |
| --- | --- | --- |
| Field | `field-tick`: 마지막 틱이 5초 이내 | `field-tick` + `db-worker` + `not-draining` |
| Gateway | (검사 없음: 프로세스가 응답하면 200) | `redis` + `field-links`(모든 맵 링크 연결) + `not-draining` |
| NPC | (검사 없음) | `npc-lease`(루프 상태가 `Running`) + `not-draining` |
| DBWorker | (검사 없음) | `database`(Game·Master DB 커넥션 열기) + `not-draining` |
| Login | (검사 없음) | `redis` + `database`(Account) + `not-draining` |
| CharacterInfo | (검사 없음) | `redis` + `not-draining` |

(`FieldServer/Program.cs:38-44` 등. 표는 여섯 서버의 `AddHealthChecks()` 호출을 읽어 정리한 것이다.)

**liveness는 의존성을 보지 않는다.** 코드 주석이 이유를 말한다. liveness가 의존성 때문에 실패하면 오케스트레이터가 멀쩡한 프로세스를 죽인다. DBWorker가 잠깐 죽었다고 Field를 재시작하면 장애가 번진다. 그래서 Field의 live는 자기 틱만 본다. 게임 루프 신호가 있는 서버는 Field뿐이라 나머지는 "프로세스가 응답한다"가 곧 liveness다.

```mermaid
flowchart TD
  Q["오케스트레이터의 질문"] --> A{"무엇을 묻는가"}
  A -->|"죽었나? 재시작할까?"| L["/health/live<br/>자기 자신만 본다"]
  A -->|"손님을 보내도 되나?"| R["/health/ready<br/>의존성 + 종료 상태를 본다"]
  L --> L1["Field: 마지막 틱 5초 이내<br/>나머지: 프로세스 응답"]
  R --> R1["Redis · DBWorker · Field 링크<br/>NPC lease · not-draining"]
  L1 --> LX["실패하면 재시작 후보"]
  R1 --> RX["실패하면 라우팅에서 빼기<br/>(재시작하지 않는다)"]
```

그림의 오른쪽 아래 줄이 readiness의 의미다. 실패하면 **라우팅에서 뺄 뿐 죽이지 않는다.** 그리고 `Program.cs`마다 `AddDrainCheck()`로 `not-draining` 검사가 `ready`에 붙는다(`ServiceDrain.cs`). 종료가 시작되면 이 검사가 즉시 실패해 앞단이 후보에서 뺀다. 종료 중인 프로세스를 `live`에서 실패시키지 않는 것도 같은 이유다. 마무리하는 중이라 아직 정상이고, 이때 죽이면 저장이 끊긴다.

**기동 스크립트도 이 경로를 쓴다.** `tools/local/Start-Servers.ps1`은 프로세스를 띄운 뒤 `/health/ready`를 500ms 간격으로 폴링해 200이 되면 다음 서버를 띄운다. 나갈 길은 셋이다: 200 응답, 프로세스가 이미 죽음, 60초 시간 초과. 배포 스크립트(`tools/deploy/deployment.json`의 `ReadyUrl`)도 같은 방식이다.

#### readiness가 거짓이 되는 경우 (실행 확인)

판정식이 참을 돌려주지만 현실은 참이 아닐 수 있다. 실제로 둘을 만났다.

**첫째, Field의 `db-worker` 검사는 DBWorker의 DB를 보지 않았다.** **[고쳐짐]** 지금 `IsReachableAsync`는 `GameServerHealthChecks.ReadyPath`(`/health/ready`)를 부른다. 그래서 DBWorker의 DB가 죽어 DBWorker의 readiness가 503이면 Field도 503이다. 이 장의 실습 7 질문("순환 의존의 위험은 없는가")의 답: DBWorker readiness는 자기 DB(접속과 핵심 표의 존재, `database`)와 종료 여부(`not-draining`)만 보고 Field를 보지 않으므로 순환은 없다. 이 검사는 `SchemaProbe`로 표까지 확인하므로, 마이그레이션 전의 빈 DB도 ready가 아니다(33장 33.11.1절 9번). 기동 순서는 DBWorker가 먼저라 `Start-Servers.ps1`의 폴링이 막히지 않는다. 아래는 고치기 전의 코드와 실행 결과다.

```csharp
    public async Task<bool> IsReachableAsync(CancellationToken token)
    {
        using var response = await _client.GetAsync(GameServerHealthChecks.LivePath, token);
        return response.IsSuccessStatusCode;
    }
```
*`FieldServer/Infrastructure/DbWorkerClient.cs:67-71`*

DBWorker의 **`/health/live`**를 부르고 성공 코드면 참이다. 그런데 DBWorker의 live는 의존성을 보지 않으므로(위 표) DBWorker가 살아 있기만 하면 200이다. DBWorker의 Game DB가 열리지 않는 상태, 즉 DBWorker 자신의 readiness가 503인 상태에서도 Field의 `db-worker` 검사는 통과한다. 이 장의 실습을 준비하다 우연히 SQLite 데이터 디렉터리를 잘못 지정한 채 DBWorker를 띄운 일이 있었는데, 그때 두 서버의 readiness를 연달아 읽은 결과는 다음과 같았다.

```text
GET DBWorker /health/ready → 503 {"status":"Unhealthy","checks":{"not-draining":"Healthy","database":"Unhealthy"}}
GET Field    /health/ready → 200 {"status":"Healthy","checks":{"field-tick":"Healthy","db-worker":"Healthy","not-draining":"Healthy"}}
```

**[실행 확인]** DBWorker는 "DB 못 연다"고 503을 말하는데 Field는 "DBWorker는 정상"이라고 200을 말한다. 이 Field로 입장을 보내면 입장은 DB 호출에서 실패한다. 판정이 의도한 "DBWorker에 닿을 수 있나"는 맞지만 의존성의 **의존성**은 보지 못한다. 이름 `db-worker`는 "DBWorker 프로세스가 응답한다"를 뜻하는데 운영자가 "DB 일을 할 수 있다"로 읽기 쉽다. (고쳐짐) 이 약점은 32.6절 표의 "readiness 허위"로 올린다.

**둘째, 종료 중 readiness가 503이 아니라 응답 없음이다.** 코드 주석(`ServiceDrain.cs`)과 문서(5절)는 "종료가 시작되면 `not-draining`이 즉시 실패하고 앞단이 빼 간다"고 쓴다. 이 점은 25장이 W2로 이미 적었고 이 장에서 다시 실행으로 확인했다. Field에 `POST /internal/shutdown`(운영 키 사용)을 보내고 곧바로 두 경로를 100ms 간격으로 읽었다.

```text
shutdown: (200, '{"result":0}')
+1.02s ready=200 live=none
+3.14s ready=none live=none
```

**[실행 확인]** 종료 시작 직후 첫 응답은 `ready=200`(그 요청 하나가 느려 1초 걸렸다), 이어서 `ready`도 `live`도 **연결이 거부되어 응답이 없다.** `not-draining`이 503을 돌려주는 창이 사실상 보이지 않는다. 호스트가 웹 서버를 `ServiceDrainService`보다 먼저 닫기 때문이다(서버 로그: `Drain started. ReadinessGraceMs=500`, 0.55초 뒤 `Field drained. Characters=0 Failed=0`, `Drain finished.`). 이 서버에서 종료는 0.55초 만에 끝났다. 접속자 8명을 저장하는 실제 drain이라면 더 길지만 웹 서버가 먼저 닫히는 순서는 같다. 오케스트레이터가 "응답 없음"을 실패로 보고 프로세스를 죽이면 마무리 저장이 끊길 수 있다. 상세와 고치는 방향은 [25장 25.7.3절의 W2](../part6-concurrency/ch25-async-task-cancel.md)에 있다. 33장이 종료 순서 전체를 다룬다.

```mermaid
stateDiagram-v2
  [*] --> 정상: 기동 완료
  정상: 정상<br/>ready=200 · live=200
  정상 --> 종료요청: POST /internal/shutdown
  종료요청: 종료 요청됨<br/>BeginDrain · 앞단이 빼 주길 기대
  종료요청 --> 웹서버닫힘: 호스트가 웹 서버를 먼저 닫는다
  웹서버닫힘: 웹 서버 닫힘<br/>ready·live 모두 응답 없음
  웹서버닫힘 --> [*]: 마무리 저장 뒤 프로세스 종료
  note right of 종료요청: 코드와 문서가 그리는 창<br/>(readiness 503)은 사실상 보이지 않는다
```

### 32.3.6 관리 엔드포인트와 `/internal` API

운영 목적의 HTTP 경로는 두 부류다: 읽기 전용 신호(`/metrics`, `/health/*`)와 행동(`/internal/shutdown`).

**Gateway의 관리 리스너.** Gateway는 웹 호스트가 아니라서 `/metrics`와 `/health`를 열 방법이 없다. 그래서 `IHostedService`로 작은 `WebApplication`을 하나 더 띄운다.

```csharp
    public async Task StartAsync(CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder();
        // 운영 엔드포인트는 바깥에 노출할 이유가 없다. 루프백에만 연다.
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        // 로그는 바깥 호스트가 이미 구성한 Serilog 한 곳으로 모은다.
        builder.Logging.ClearProviders();
        builder.Services.AddSerilog();
        configure(host, builder);

        _app = builder.Build();
        map(_app);
        await _app.StartAsync(token);
    }
```
*`SharedObservability/AdminEndpointHost.cs:26-39`*

두 가지를 눈여겨보자. `http://127.0.0.1:{port}` **루프백에만** 연다. 운영 엔드포인트를 바깥에 노출할 이유가 없다. 그리고 `WebApplication.CreateSlimBuilder()`로 새로 만들기 때문에 **자기 DI 컨테이너**를 갖는다. Gateway 본체의 싱글턴(`RedisTokenStore`, `FieldGameConnectionManager`, `ServiceDrainState`)을 `configure` 콜백으로 일일이 넘겨야 readiness가 본체를 판정한다. 종료를 요청할 때도 바깥 호스트의 `IHostApplicationLifetime`을 `HostLifetime`이라는 다른 타입으로 감싸 넘긴다. 그러지 않으면 리스너 자신만 멈추고 게임 서버는 계속 돈다. 주석이 "O01에서 실제로 겪었다"고 적었다. 포트는 `서비스 포트 + 1000`이다(`GatewayOptions.AdminPort => Port + 1000`).

**종료 엔드포인트와 인증.** 모든 서버가 같은 확장으로 `/internal/shutdown`을 연다.

```csharp
    public static IEndpointConventionBuilder MapServiceShutdown(this IEndpointRouteBuilder endpoints, InternalKeyRing acceptedKeys)
        => endpoints.MapPost(ShutdownPath, async (HttpContext context, IHostApplicationLifetime lifetime) =>
        {
            string caller = context.Request.Headers[InternalSecurity.CallerHeader].ToString();
            if (caller != InternalSecurity.OperatorRole || !acceptedKeys.Matches(caller, context.Request.Headers[InternalSecurity.KeyHeader]))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.CompleteAsync();
                return;
            }

            // 호출자가 종료 요청 수락을 확실히 받은 뒤 호스트를 멈춘다.
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsJsonAsync(new { result = 0 });
            await context.Response.CompleteAsync();
            lifetime.StopApplication();
        });
```
*`SharedObservability/ServiceDrain.cs:100-116`*

인증은 두 헤더다. `X-Internal-Caller`로 역할을 밝히고 `X-Internal-Key`로 키를 내민다. 이 경로는 **`ops` 역할만** 받는다. 주석의 이유는 "서버끼리 쓰는 키로 서로를 내릴 수 있으면 키 하나의 유출이 전체 정지로 번진다"이다. 서버 사이 키는 쌍마다 다르다(`gateway→db-worker`, `field→db-worker` 등). 받는 쪽은 `InternalKeyRing`에 역할별 키 꾸러미를 갖고, 회전 중에는 값을 쉼표로 "새키,옛키" 둘 받아 무중단으로 바꾼다.

**[실행 확인]** 잘못된 키(`bad`)와 **역할 도용**(Field가 쓰는 `field` 키를 `ops`인 척 내밀기)은 둘 다 401이었다. 올바른 `ops` 키는 200과 `{"result":0}`을 돌려주고 프로세스가 마무리를 시작했다. 응답을 먼저 쓰고 `StopApplication()`을 부르는 순서(`CompleteAsync` 뒤)라서 호출자는 수락 여부를 알 수 있다.

**`/metrics`와 `/health`에는 인증이 없다.** 이것이 마지막 점검거리다. 다섯 웹 서버 중 네 개(CharacterInfo, DBWorker, Field, NPC)는 `127.0.0.1`에만 바인딩돼 외부에서 닿지 않는다. 그러나 **LoginServer는 `0.0.0.0:25211`**에 바인딩된 공개 서버이고, 그 미들웨어가 `/metrics`와 `/health`를 인증에서 명시적으로 면제한다.

```csharp
        // 메트릭 수집과 헬스체크는 계정 인증과 무관하다.
        // 이 미들웨어는 본문의 AuthToken을 요구하므로 그대로 두면 Prometheus도 오케스트레이터도 긁을 수 없다.
        // 운영 API는 게임 계정이 아니라 운영 키로 인증한다. 본문에 AuthToken이 없으므로 이 미들웨어를 지난다.
        if (string.Equals(path, "/Login", StringComparison.Ordinal)
            || string.Equals(path, "/CreateAccount", StringComparison.Ordinal)
            || context.Request.Path.StartsWithSegments("/ops", StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, ServiceDrainExtensions.ShutdownPath, StringComparison.Ordinal)
            || string.Equals(path, GameServerMetrics.ScrapePath, StringComparison.Ordinal)
            || context.Request.Path.StartsWithSegments(GameServerHealthChecks.PathPrefix))
        {
```
*`LoginServer/Api/Middleware/CheckAuthenticatedUser.cs:36-45`*

주석의 이유는 합리적이다(이 미들웨어는 본문의 `AuthToken`을 요구하므로 그대로 두면 Prometheus도 오케스트레이터도 긁을 수 없다). 결과는 **인터넷에 노출된 로그인 서버가 요청 수·GC·엔드포인트 지연을 아무에게나 보여 준다**는 것이다. 문서도 "접근 제어 쪽에서 닫을 자리"라고 인정한다. 이 면제가 실제로 외부에서 `GET /metrics`를 열어 주는지는 이 장에서 LoginServer를 띄워 확인하지 못했다(코드 읽기로 도출).

---

### 32.3.7 게임 로그: 무엇을 물어볼지 먼저 정한다

여기서부터는 서버를 진단하는 신호가 아니라 **사업이 묻는 신호**다. 상용 게임에서 로그 DB는 게임 DB만큼 중요하다. 정산, CS(고객 문의 대응), 밸런싱, 어뷰징 탐지가 전부 여기에 의존한다. 이 저장소는 "무엇을 남길지"가 아니라 **"무엇을 물어볼지"부터** 정했다. 그러지 않으면 로그는 "일단 다 남기고 아무것도 답하지 못하는" 상태가 되기 때문이다([게임 로그 문서](../../docs/operations-runbook.md#game-log) 1절). 질문과 사건 종류의 대응을 다시 정리하면 이렇다.

| 사업이 묻는 것 | 사건 종류 | 숫자 칸(IntA, IntB, IntC) | 답하는 방식 |
| --- | --- | --- | --- |
| 오늘 몇 명이 들어왔나(DAU), 동시접속 곡선 | `login`, `logout` | `logout`의 IntA = 접속 유지 시간(초) | 날짜별 `COUNT(DISTINCT AccountId)` |
| 레벨 구간별 이탈 | `level_up` | IntA = 새 레벨 | 레벨 도달 후 다시 접속했나 |
| 재화가 늘기만 하나(인플레이션) | `currency` | IntA = 변화량(부호), IntB = 변동 뒤 잔액 | 하루 단위 유입·유출 합 |
| 아이템이 어디서 생기고 사라지나 | `item_gain`, `item_loss` | IntA = 아이템 코드, IntB = 수량, Detail = 경로 | 경로별 합 |
| 스킬 밸런싱 | `skill_use` | IntA = 스킬 ID | 스킬별 사용 횟수 |
| 시간당 처치 수 이상치(어뷰징 후보) | `npc_kill` | IntA = NPC 종류, IntB = 경험치, IntC = 골드 | 시간당 처치 수 상위 |
| 이 캐릭터에게 무슨 일이 있었나(CS) | 전부 | — | 캐릭터 ID로 최근 이력 |

사건 종류와 숫자 칸의 뜻은 코드에 상수와 주석으로 박혀 있다.

```csharp
public static class GameEventType
{
    /// <summary>접속. DAU와 동시접속 곡선의 원본이다.</summary>
    public const string Login = "login";

    /// <summary>종료. IntA=접속 유지 시간(초). 이탈률과 세션 길이가 여기서 나온다.</summary>
    public const string Logout = "logout";

    /// <summary>레벨업. IntA=새 레벨. 레벨 구간별 이탈률의 원본이다.</summary>
    public const string LevelUp = "level_up";

    /// <summary>아이템 획득. IntA=아이템 코드, IntB=수량, Detail=획득 경로.</summary>
    public const string ItemGain = "item_gain";

    /// <summary>아이템 소모·폐기. IntA=아이템 코드, IntB=수량, Detail=사유.</summary>
    public const string ItemLoss = "item_loss";

    /// <summary>재화 변동. IntA=변화량(부호 있음), IntB=변동 뒤 잔액. 재화 인플레이션을 여기서 본다.</summary>
    public const string CurrencyChange = "currency";

    /// <summary>NPC 처치. IntA=NPC 종류, IntB=경험치, IntC=골드. 시간당 처치 수 이상치 판정에 쓴다.</summary>
    public const string NpcKill = "npc_kill";

    /// <summary>스킬 사용. IntA=스킬 ID. 스킬별 사용 빈도가 밸런싱의 근거다.</summary>
    public const string SkillUse = "skill_use";

    /// <summary>사망. IntA=죽인 NPC ID.</summary>
    public const string Death = "death";
}
```
*`SharedProtocol/GameLogDtos.cs:34-62`*

**왜 표를 사건 종류마다 나누지 않고 한 장(`GameEvent`)으로 뒀는가.** 사건이 하나 늘 때마다 스키마를 바꾸지 않아도 되고, BI 질의가 대부분 "기간 × 종류"로 시작하므로 인덱스를 그 모양으로 두면 된다. 스키마는 이렇다.

```sql
CREATE TABLE GameEvent (
    EventId INTEGER NOT NULL PRIMARY KEY,
    EventType TEXT NOT NULL,
    OccurredAtUnixMs INTEGER NOT NULL,
    WorldId INTEGER NOT NULL,
    AccountId INTEGER NOT NULL DEFAULT 0,
    CharacterId INTEGER NOT NULL DEFAULT 0,
    IntA INTEGER NOT NULL DEFAULT 0,
    IntB INTEGER NOT NULL DEFAULT 0,
    IntC INTEGER NOT NULL DEFAULT 0,
    Detail TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IX_GameEvent_TypeTime ON GameEvent (EventType, OccurredAtUnixMs);
CREATE INDEX IX_GameEvent_Character ON GameEvent (CharacterId, OccurredAtUnixMs);
```
*`database/migrations/sqlite/log/0001_baseline.sql:3-16`*

대가는 **숫자 세 칸의 뜻이 종류마다 다르다**는 것이다. `IntA`가 어떤 행에서는 아이템 코드이고 어떤 행에서는 골드 변화량이다. 뜻은 위 상수 주석에만 있으므로 질의를 쓰는 사람이 `EventType`마다 외워야 한다. 문서도 "종류가 수십 개가 되면 이 선택은 바뀌어야 한다"고 적었다.

세 가지 설계 결정이 더 있다.

- **Log DB를 따로 둔다.** Account·Master·Game과 물리적으로 다른 DB다. 적재량이 훨씬 크고, 지워도 서비스가 멈추지 않으며, 정산·CS 질의는 무겁고 오래 돌아 게임 트랜잭션과 자원을 다투면 안 되기 때문이다.
- **같은 DB에 표가 둘 더 있다.** `OpsAuditLog`(GM과 운영 행위의 감사 기록)와 `AnomalyReport`(치팅 의심 관찰의 검토 목록)다. 보존 정책이 게임 로그와 다르므로 나눴다. `OpsAuditLog`는 LoginServer의 운영 API(`OpsAuditRepository`)가, `AnomalyReport`는 DBWorker의 `AnomalyRepository`가 Log DB에 직접 쓴다. 둘 다 `GameEvent`와 달리 비동기 큐를 거치지 않는다(저장소 이름과 사용처를 읽은 결과다).
- **엔진마다 열 크기가 다르다.** SQLite는 `TEXT`지만 MySQL은 `EventType VARCHAR(32)`, `Detail VARCHAR(256)`이고 `COLLATE=utf8mb4_bin`이다. 개발 환경(SQLite)에서는 통과하는 긴 값이 MySQL에서는 "Data too long"으로 실패할 수 있다. `/internal/logs/append`는 사건 종류와 `Detail`의 길이를 검증하지 않으므로(아래 코드), 한 줄의 긴 값이 같은 배치 200줄 전체의 INSERT를 실패시킬 수 있다. 이 경로는 코드 읽기로 도출한 것이고 MySQL에서 실행해 보지 않았다.

```mermaid
erDiagram
  GameEvent {
    bigint EventId PK
    string EventType "login, currency, item_gain ..."
    bigint OccurredAtUnixMs
    int WorldId
    bigint AccountId
    bigint CharacterId
    bigint IntA "뜻은 EventType마다 다르다"
    bigint IntB
    bigint IntC
    string Detail "짧은 덧말, 개인정보 금지"
  }
  OpsAuditLog {
    bigint AuditId PK
    bigint OccurredAtUnixMs
    string Actor
    string Action
    bigint TargetCharacterId
    string Reason
    string Result
  }
  AnomalyReport {
    bigint ReportId PK
    int WorldId
    bigint CharacterId
    string Kind
    int Occurrences
    string Status "pending, dismissed, sanctioned"
  }
  GameEvent ||--o{ AnomalyReport : "같은 CharacterId로 검토 근거를 찾는다"
  GameEvent ||--o{ OpsAuditLog : "운영 복구가 근거 줄(EventId)을 되짚는다"
```

그림의 두 선은 외래 키가 아니라 **쓰임새**다. 표 사이에 제약은 없다. 아이템 복구 기능(`OpsService`)은 운영자가 말한 대로 지급하지 않고 `GameEvent`의 "잃음" 줄을 `EventId`로 되짚어 그 근거가 있을 때만 복구한다. 근거 없는 지급 경로는 시간이 지나 아이템 복사 통로가 되기 때문이라고 `GameEventLookupRepository`의 주석이 말한다.

### 32.3.8 적재 경로: 두 갈래, 한 출구

사건이 생기는 곳은 둘이다.

1. **Gateway와 Field**는 접속·종료·처치·사망·스킬 사용을 안다. DB를 직접 만지지 않으므로 `GameLogClient`로 DBWorker에 보낸다.
2. **DBWorker**는 트랜잭션 안에서 확정된 사실(오른 레벨, 실제로 들어간 아이템, 변동 뒤 잔액)을 안다. 트랜잭션이 **커밋된 뒤** `GameLogWriter`에 직접 넣는다.

```mermaid
sequenceDiagram
  participant G as Gateway·Field<br/>(게임 루프)
  participant C as GameLogClient<br/>큐 4,096
  participant D as DBWorker<br/>/internal/logs/append
  participant R as 리포지토리<br/>(보상·상점 등)
  participant W as GameLogWriter<br/>큐 8,192
  participant L as Log DB
  G->>C: Enqueue(사건) 즉시 반환
  Note over C: 1초마다 최대 200줄 묶음
  C->>D: POST (X-Internal-Key)
  D->>W: Enqueue(줄들) 즉시 반환
  R->>R: DB 트랜잭션 커밋
  R->>W: Enqueue(커밋된 사실)
  Note over W: 1초마다, 큐가 빌 때까지 200줄씩
  W->>L: INSERT 배치
  Note over C,W: 큐가 차면 버린다.<br/>게임 루프는 절대 기다리지 않는다
```

![게임 로그 적재 경로: 두 큐와 폐기 지점, 세는 카운터의 위치(움직이는 그림)](../images/ch32-gamelog-pipeline.svg)

위 그림은 움직인다. 점이 큐에 쌓이다 가득 차면 새 점이 사라지는데 카운터는 올라가지 않는다는 것이 이 장이 확인한 결함이다(아래).

#### 게임 루프 쪽: `GameLogClient`

```csharp
    private const int BatchSize = 200;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(1);

    private readonly Channel<GameEventRecord> _queue = Channel.CreateBounded<GameEventRecord>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private long _dropped;

    /// <summary>버린 줄 수. 0이 아니면 적재가 밀리고 있다는 뜻이다.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    public void Enqueue(string eventType, long accountId, long characterId, long a = 0, long b = 0, long c = 0, string detail = "")
        => Enqueue(new GameEventRecord
        {
            EventType = eventType,
            OccurredAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            WorldId = options.WorldId,
            AccountId = accountId,
            CharacterId = characterId,
            IntA = a,
            IntB = b,
            IntC = c,
            Detail = detail,
        });

    public void Enqueue(GameEventRecord record)
    {
        if (!_queue.Writer.TryWrite(record)) Interlocked.Increment(ref _dropped);
    }
```
*`SharedObservability/GameLogClient.cs:31-59`*

`Enqueue`는 `TryWrite`만 하고 돌아온다. HTTP도, 직렬화도, 대기도 없다. 그래서 50ms 틱 루프 안(`FieldRuntime`이 처치·사망·스킬 사용에서 `gameLog?.Enqueue`를 부른다)에서 불러도 된다. 큐 크기는 4,096이고 가득 차면 `DropWrite`로 새 항목을 버린다. 실제 전송은 배경 루프가 한다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(FlushInterval);
        while (!token.IsCancellationRequested)
        {
            try { await timer.WaitForNextTickAsync(token); }
            catch (OperationCanceledException) { break; }
            await FlushAsync(token);
        }

        // 종료 직전에 남은 것을 한 번 더 보낸다.
        await FlushAsync(CancellationToken.None);
    }

    private async Task FlushAsync(CancellationToken token)
    {
        while (true)
        {
            var batch = new List<GameEventRecord>(BatchSize);
            while (batch.Count < BatchSize && _queue.Reader.TryRead(out var record)) batch.Add(record);
            if (batch.Count == 0) return;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "internal/logs/append")
                {
                    Content = JsonContent.Create(new GameLogAppendRequest { WorldId = options.WorldId, Events = batch }),
                };
                request.Headers.Add(InternalSecurity.KeyHeader, options.InternalKey);
                request.Headers.Add(InternalSecurity.CallerHeader, options.CallerRole);
                using var response = await client.SendAsync(request, token);
                if (response.IsSuccessStatusCode) continue;
                Interlocked.Add(ref _dropped, batch.Count);
                logger.LogWarning("Game log append was rejected. Status={Status} Count={Count}", (int)response.StatusCode, batch.Count);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                // DBWorker가 잠깐 없어도 게임은 계속 돌아야 한다. 이 배치는 버리고 다음 주기에 계속한다.
                Interlocked.Add(ref _dropped, batch.Count);
                logger.LogWarning(exception, "Game log append failed. Count={Count} Dropped={Dropped}", batch.Count, Dropped);
            }

            return;
        }
    }
```
*`SharedObservability/GameLogClient.cs:61-105`*

흐름은 이렇다. 1초 타이머마다 `FlushAsync`가 큐를 읽어 200줄씩 묶어 `internal/logs/append`로 POST한다. 성공 응답이면 큐가 빌 때까지 반복한다. 실패하면 **그 배치를 버린다**: 응답이 비성공 코드면 `Dropped`에 배치 크기를 더하고 `Warning`을 남기고, `HttpRequestException`이나 `TaskCanceledException`이어도 마찬가지다. DBWorker가 잠깐 없어도 게임은 계속 돌아야 하므로 재시도가 없다. 종료 직전에는 남은 것을 한 번 더 보낸다(`CancellationToken.None`).

주목할 점이 둘 있다.

- **`catch`가 두 종류의 예외만 잡는다.** `HttpRequestException`과 `TaskCanceledException`이다. 직렬화 중 다른 예외(예를 들어 `JsonException`이나 `InvalidOperationException`)가 나면 `FlushAsync`를 지나 `ExecuteAsync`가 끝난다. `BackgroundService`가 실패 종료하면 기본 동작이 호스트 중지이므로(.NET 6 이상) 게임 로그 한 건 때문에 서버가 내려갈 수 있다. 이것은 코드 읽기로 도출한 경로이고 재현하지 않았다. 25장 W8이 "`BackgroundService` 실패 종료 코드가 0"인 문제를 적은 것과 연결된다.
- **`Dropped`를 읽는 곳은 위 경고 로그 한 줄뿐이다.** 프로퍼티 `Dropped`(`public long Dropped => ...`)는 공개돼 있지만 지표로 내보내는 코드도, 헬스체크에 쓰는 코드도 저장소에 없다(`grep -rn "\.Dropped"`가 서버 코드에서 아무것도 못 찾는다). [운영 런북](../../docs/operations-runbook.md) 9.2절은 "`GameLogClient.Dropped`도 함께 본다", "`Dropped` 카운터"를 보라고 하지만 **운영자가 이 값을 읽을 방법이 없다.**

#### DBWorker 쪽: 받는 문과 쓰는 큐

```csharp
    app.MapPost("/internal/logs/append", (HttpRequest http, GameLogAppendRequest request, GameLogWriter logs) =>
    {
        if (!Valid(http, request.WorldId)) return UnauthorizedOrWorld(http, request.WorldId);
        if (request.Events.Count > 500) return Results.BadRequest();
        return Results.Ok(new { accepted = logs.Enqueue(request.Events) });
    });
```
*`DBWorkerServer/Program.cs:219-224`*

한 번에 500줄을 넘으면 400이다(`GameLogClient`는 200줄씩 보내므로 평소엔 닿지 않는다). 키와 월드 번호를 검사한 뒤 `GameLogWriter`에 넣고 **`accepted` 개수를 응답에 실어 돌려준다.** 응답을 읽는 `GameLogClient`는 이 숫자를 보지 않고 성공 코드만 본다. 이 `accepted`는 `GameLogWriter.Enqueue`가 `true`를 돌려준 횟수의 합이다. 아래 코드를 보자.

```csharp
    private readonly Channel<GameEventRecord> _queue = Channel.CreateBounded<GameEventRecord>(
        new BoundedChannelOptions(8192) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
```
*`DBWorkerServer/GameLogWriter.cs:31-32`*

```csharp
    /// <summary>큐에 넣고 바로 돌아온다. 가득 차 있으면 버리고 false다.</summary>
    public bool Enqueue(GameEventRecord record)
    {
        if (_queue.Writer.TryWrite(record)) { _accepted.Add(1); return true; }
        _dropped.Add(1);
        return false;
    }
```
*`DBWorkerServer/GameLogWriter.cs:50-56`*

의도는 분명하다. `TryWrite`가 성공하면 `accepted`를 올리고 실패하면 `dropped`를 올린다. 그러나 [26장 26.3.11절](../part6-concurrency/ch26-actor-queue-backpressure.md)이 확인한 대로 `FullMode = DropWrite`에서 `TryWrite`는 가득 차도 **`true`를 돌려준다**(새 항목은 버리고 "받았다"고 답한다). 그러면 `_dropped.Add(1)` 줄은 큐가 넘쳐도 실행되지 않는다. 저장소의 설명(코드 주석과 문서)과 반대로 **넘친 몫은 세어지지 않는다.** 이 장에서는 같은 결함을 실제 DBWorker 프로세스로 다시 확인했다(32.4.3절).

배경 루프는 1초마다 큐를 **비어 있을 때까지** 200줄씩 INSERT한다.

```csharp
    private async Task DrainAsync(List<GameEventRecord> batch, CancellationToken token)
    {
        while (true)
        {
            batch.Clear();
            while (batch.Count < BatchSize && _queue.Reader.TryRead(out var record)) batch.Add(record);
            if (batch.Count == 0) return;
            try { await InsertAsync(batch, token); }
            catch (Exception exception)
            {
                // 적재 실패는 서비스를 멈출 이유가 아니다. 다만 조용히 넘기면 BI가 비어 있는 것을 아무도 모른다.
                _logger.LogError(exception, "Game log batch insert failed. Count={Count}", batch.Count);
                _dropped.Add(batch.Count);
                return;
            }
        }
    }
```
*`DBWorkerServer/GameLogWriter.cs:78-94`*

INSERT가 실패하면 `Error` 로그를 남기고 **그 배치를 `dropped`에 더한 뒤 `return`한다**(남은 큐는 다음 주기에 이어서). 즉 `gamelog_events_dropped_total`이 오르는 **유일한 경로는 INSERT 실패**다. 큐 오버플로로는 오르지 않는다. 그래서 이 지표는 "DB가 로그를 못 받는다"만 알려 주고 "큐가 넘친다"는 알려 주지 않는다. 정책의 옳은 부분(게임을 멈추지 않는다)과 구현의 틀린 부분(센다는 약속)이 같은 클래스 안에 있다.

#### 트랜잭션 쪽: 커밋된 사실만 남긴다

DBWorker의 리포지토리는 트랜잭션이 **커밋된 뒤에** 로그를 넣는다. 보상 트랜잭션을 예로 보자.

```csharp
    private void LogReward(CombatRewardRequest request, CombatRewardData data, int startLevel, long now)
    {
        if (gameLog is null) return;
        var records = new List<GameEventRecord>();
        for (var level = startLevel + 1; level <= data.Level; level++)
            records.Add(Event(GameEventType.LevelUp, now, request.CharacterId, level));
        foreach (var member in data.PartyRewards.Where(member => member.LeveledUp))
            records.Add(Event(GameEventType.LevelUp, now, member.CharacterId, member.Level, 0, 0, "party"));
        foreach (var code in data.GrantedItemCodes)
            records.Add(Event(GameEventType.ItemGain, now, request.CharacterId, code, 1, 0, "npc_drop"));
        if (request.Gold > 0)
            records.Add(Event(GameEventType.CurrencyChange, now, request.CharacterId, request.Gold, data.Gold, 0, "npc_kill"));
        if (records.Count > 0) gameLog.Enqueue(records);
    }
```
*`DBWorkerServer/CombatRepository.cs:283-296`*

주석이 말한 분업이 중요하다. "여기서 남기는 것은 DBWorker만 확실히 아는 사실(실제로 오른 레벨, 실제로 들어간 아이템, 변동 뒤 잔액)뿐이다. NPC 종류·스킬처럼 Field만 아는 것은 Field가 따로 보낸다." 같은 한 번의 처치가 `npc_kill`(Field가 보냄)과 `level_up`·`item_gain`·`currency`(DBWorker가 보냄)로 나뉘어 들어온다. 질의에서 이 둘을 `CharacterId`와 시각으로 맞춰야 한다. 상점도 같은 방식이다(`EconomyRepository`의 `CommitAsync` 직후 `gameLog?.Enqueue`).

```csharp
            await transaction.CommitAsync(token);
            gameLog?.Enqueue(new GameEventRecord
            {
                EventType = GameEventType.CurrencyChange, OccurredAtUnixMs = now, WorldId = options.WorldId,
                CharacterId = request.CharacterId, IntA = result.Data!.Gold - gold.Value, IntB = result.Data.Gold,
                Detail = (ShopCommand)request.Command == ShopCommand.Buy ? "shop_buy" : "shop_sell",
            });
```
*`DBWorkerServer/EconomyRepository.cs:93-99`*

**커밋 먼저, 로그는 그 뒤.** 이 순서가 "로그는 사실의 사본"이라는 원칙의 구현이다. 로그를 먼저 넣고 트랜잭션이 롤백되면 일어나지 않은 일이 로그에 남는다. 대가는 **커밋과 `Enqueue` 사이에 프로세스가 죽으면 그 사건은 DB에는 있고 로그에는 없다**는 것이다. 또 `Enqueue`된 줄이 1초 안에 INSERT되기 전에 죽어도 사라진다. 큐가 프로세스 메모리에 있기 때문이다. 정산을 이 표만으로 하면 안 되는 이유이고, 상용은 이 간극을 아웃박스(커밋과 같은 트랜잭션에 로그 행을 쓰고 별도 프로세스가 읽어 간다)로 막는다(32.5절). 이 저장소의 `GameLogWriter`는 DB 쓰기 게이트(`DatabaseWriteGate`)도 거치지 않는다(30장 약점).

Gateway 쪽도 몇 줄 남는다. 로그인 성공 직후 `login`을 남기고, 연결이 끊길 때 접속 시각과의 차이(초)로 `logout`을 남긴다.

```csharp
    private void HandleDisconnected(NetworkPacket packet)
    {
        _pendingLogins.TryRemove(packet.SessionId, out _);
        if (_users.Find(packet.SessionId) is { } user && _loginAtUnixMs.TryRemove(packet.SessionId, out var loginAt))
        {
            var seconds = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - loginAt) / 1000;
            _gameLog.Enqueue(GameEventType.Logout, user.AccountId, user.CharacterId, seconds);
        }
        _fieldAdmission.Disconnected(packet.SessionId);
        _users.Remove(packet.SessionId);
    }
```
*`GatewayServer/Handlers/LoginHandler.cs:222-232`*

`logout`은 정상적인 끊김 이벤트에서만 나온다. Gateway 프로세스가 강제 종료되면 접속 중이던 모든 세션의 `logout`이 없다. 질의에서 `login`은 있는데 `logout`이 없는 접속은 "강제 종료나 크래시로 끝난 접속"이거나 "아직 접속 중"이다. 구분하는 방법이 이 표에는 없다. 평균 세션 길이를 `logout`으로만 구하면 짧은 세션이 빠져 **길게 편향**된다.

### 32.3.9 질의 예: SQL로 실제 질문에 답하기

이 절은 [게임 로그 문서](../../docs/operations-runbook.md#game-log) 4절의 질의를 **직접 실행**한 결과를 붙인다. 질의 본문은 그 문서의 코드 블록을 그대로 옮겼다. 데이터는 이 장을 쓰며 만든 것이다. 서버를 띄우고 `POST /internal/logs/append`로 사흘치(2026-10-19~21), 계정 5개, 154줄을 직접 넣었다(생성 스크립트의 시드를 고정해 재현 가능하다). `Detail`과 숫자 칸은 문서가 아니라 **코드가 실제로 남기는 형태**(`shop_buy`, `gm_grant` 등. 아래 참고)로 맞췄다. 숫자는 질문에 답하는 **모양**을 보이려는 것이지 게임의 실제 통계가 아니다.

**하루 접속자 수(DAU).**

```sql
SELECT date(OccurredAtUnixMs / 1000, 'unixepoch') AS Day,
       COUNT(DISTINCT AccountId) AS Dau
FROM GameEvent
WHERE EventType = 'login'
GROUP BY Day
ORDER BY Day DESC;
```
*`docs/operations-runbook.md#game-log:115-120`*

```text
Day        | Dau
2026-10-21 | 4
2026-10-20 | 4
2026-10-19 | 3
```

**[실행 확인]** `login` 줄을 계정 단위로 센 값이다. 같은 계정이 하루에 두 번 들어와도 한 번으로 센다(`COUNT(DISTINCT AccountId)`).

**재화는 어디서 생기고 어디로 빠지나.** 유입(faucet)과 유출(sink)을 날짜별로 나눈다.

```sql
SELECT date(OccurredAtUnixMs / 1000, 'unixepoch') AS Day,
       SUM(CASE WHEN IntA > 0 THEN IntA ELSE 0 END) AS Faucet,
       SUM(CASE WHEN IntA < 0 THEN -IntA ELSE 0 END) AS Sink,
       SUM(IntA) AS Net
FROM GameEvent
WHERE EventType = 'currency'
GROUP BY Day ORDER BY Day DESC;
```
*`docs/operations-runbook.md#game-log:156-162`*

```text
Day        | Faucet | Sink | Net
2026-10-21 | 477    | 290  | 187
2026-10-20 | 851    | 350  | 501
2026-10-19 | 480    | 220  | 260
```

**[실행 확인]** 하루 순증(`Net`)이 매일 양수다. 이런 모양이 계속되면 재화 인플레이션의 신호다. 어디서 생기는지는 `Detail`로 나눠 본다.

```sql
SELECT Detail, SUM(IntA) AS Net, COUNT(*) AS Rows
FROM GameEvent WHERE EventType = 'currency'
GROUP BY Detail ORDER BY ABS(SUM(IntA)) DESC;
```
*`docs/operations-runbook.md#game-log:168-170`*

```text
Detail   | Net  | Rows
npc_kill | 1608 | 47
shop_buy | -660 | 9
trade    | 0    | 2
```

**[실행 확인]** 골드가 NPC 처치에서 생기고 상점 구매로 빠진다. `trade`는 한쪽이 잃은 만큼 다른 쪽이 얻어 합이 0이다(재화가 사라지거나 생기지 않고 **옮겨 간다**). 상용에서는 이 표에서 비정상으로 큰 `Detail`(예: GM 지급)이 눈에 띈다. 코드가 남기는 `currency`의 `Detail`은 `npc_kill`, `shop_buy`, `shop_sell`, `trade`, `quest` 다섯 가지다.

**아이템은 어디서 들어오나.**

```sql
SELECT IntA AS ItemCode, Detail AS Source, SUM(IntB) AS Quantity
FROM GameEvent WHERE EventType = 'item_gain'
GROUP BY IntA, Detail ORDER BY Quantity DESC LIMIT 30;
```
*`docs/operations-runbook.md#game-log:204-206`*

```text
ItemCode | Source   | Quantity
2001     | npc_drop | 8
1002     | npc_drop | 7
1001     | npc_drop | 6
9001     | gm_grant | 3
1003     | mail     | 1
```

**[실행 확인]** `gm_grant` 경로가 다른 경로에 비해 크면 그것부터 확인한다. 이 데이터에서는 내가 넣은 3개짜리 한 줄이다.

**이 질의의 맹점이 코드에서 나왔다.** 이 질의는 `item_gain` 줄만 센다. 그런데 코드 전체에서 `item_gain`을 남기는 곳은 **세 군데**(`CombatRepository`의 `npc_drop`, `EconomyRepository`의 우편 수령 `mail`, `GmRepository`의 `gm_grant`)뿐이고, `item_loss`는 **한 군데**(`CombatRepository`의 버리기 `discard`)다. **상점 구매·판매는 `currency` 줄만 남기고 아이템 줄은 남기지 않으며**, 거래와 퀘스트 보상도 `currency`만 남긴다(`grep -rn "GameEventType.ItemGain\|GameEventType.ItemLoss"`로 확인). 게임 로그 문서(2.3절)는 `item_gain`의 경로를 `npc_drop`, `shop`, `trade`, `quest`, `gm`이라 적었는데 실제 `Detail`은 다르고(`gm_grant`, `shop_buy`, `mail`) 절반은 존재하지 않는다. 그래서 "아이템이 어디서 들어오고 나가나"라는 **설계 질문의 절반은 지금 로그로 답할 수 없다.** 이 장의 질의 결과가 깔끔해 보이는 것은 질문에 쓴 사건이 이미 있는 것만 골랐기 때문이다.

**평균 세션 길이와 CS 문의.** 같은 문서의 4.2절(평균 세션 길이: `logout`의 `IntA` 평균)과 4.8절(캐릭터 하나의 최근 이력)도 실행해 봤다. 평균 세션은 날짜별로 45.7~69.8분이 나왔고, 캐릭터 101의 이력은 40줄이 시간 역순으로 나온다(맨 위가 `item_loss`의 `discard`, 그 아래가 `logout`). 이력 질의는 `IX_GameEvent_Character` 인덱스를 쓴다.

**[실행 확인]** SQLite의 실행 계획(`EXPLAIN QUERY PLAN`)으로 인덱스 사용을 확인했다.

```text
CS 이력  : SEARCH GameEvent USING INDEX IX_GameEvent_Character (CharacterId=?)
아이템   : SEARCH GameEvent USING INDEX IX_GameEvent_TypeTime (EventType=?) + TEMP B-TREE FOR GROUP BY
DAU      : SEARCH GameEvent USING INDEX IX_GameEvent_TypeTime (EventType=?) + TEMP B-TREE FOR count(DISTINCT)
```

DAU 질의에는 시간 조건이 없어서 `login` 줄 **전체**를 훑는다. 데이터가 쌓이면 느려지므로 상용은 기간 조건을 달고(`OccurredAtUnixMs >= ?`, 복합 인덱스가 받쳐 준다) 하루 단위로 집계해 둔다.

**이 질의들로 답할 수 없는 것**도 있다. (1) 문서에 있는 레벨 구간별 이탈률은 "그 뒤 로그인하지 않은 캐릭터"를 세는데, 사흘치 데이터로는 의미가 없다(이탈 기준 기간을 정해야 한다). (2) 모든 질의가 원본 표를 훑는다. DAU처럼 매일 보는 값은 일 배치로 미리 집계해야 하지만 **집계 테이블이 없다**(문서가 BI 영역이라 경계 밖으로 뒀다고 적었다). (3) 보존 정책이 없다. 오래된 줄을 지우거나 파티션을 옮기는 절차가 없다. (4) 시각(`OccurredAtUnixMs`)은 **사건을 만든 서버의 시계**다. Gateway·Field·DBWorker 시계가 어긋나면 한 처치가 만든 `npc_kill`과 `level_up`의 순서가 뒤바뀔 수 있다.

---

## 32.4 실패했을 때 일어나는 일: 장애 조사 순서

앞 절들은 신호를 하나씩 봤다. 장애 때는 **어느 신호를 먼저 볼지**가 속도를 가른다. 원칙은 단순하다. **넓은 신호에서 좁은 신호로.** 헬스체크와 메트릭으로 "어디가 이상한가"를 좁히고, 로그와 상관 ID로 "왜"를 찾고, 필요하면 게임 로그로 "게임 안에서 무슨 일이 있었나"를 확인한다.

![장애 조사 순서도: 죽었나, 준비됐나, 느린가, 한 요청인가, 게임 안 사건인가](../images/ch32-triage-flow.svg)

증상별 첫 신호를 표로 다시 적는다.

| 증상 | 먼저 볼 신호 | 이유 | 다음 단계 |
| --- | --- | --- | --- |
| 프로세스가 응답이 없다 | `/health/live`, 로그 마지막 줄 | 죽었는지부터 | 재시작 정책, 종료 코드 |
| 일부 서버만 손님을 못 받는다 | `/health/ready` 본문의 `checks` | 어느 의존성이 걸렸는지 이름으로 나온다 | 그 의존성(Redis·DBWorker·링크)을 본다 |
| **여러 명이 동시에 렉** | 메트릭: `field_tick_delay`와 `field_tick_duration` | 틱이 밀리면 그 맵 전원이 동시에 나빠진다 | duration도 크면 루프, delay만 크면 루프 바깥(GC·스레드풀) |
| 특정 한 명만 이상 | 로그 (`CharacterId=`)와 게임 로그 | 지표는 사람을 모른다 | 그 캐릭터의 `GameEvent` 이력 |
| 입장·전이가 실패하거나 느리다 | 상관 ID로 세 서버 로그를 잇기, 추적 | 서버 셋을 건너는 요청 | 가장 먼저 `ERR`가 나온 서버 |
| 재화·아이템이 이상하다 | 게임 로그 질의 + DBWorker 로그 | 사실은 DB, 사본이 로그 | 멱등 영수증(28장), 트랜잭션 실패 |
| BI 숫자가 비어 있다 | 적재 대조(accepted 대 실제 행 수) | `dropped`를 믿을 수 없다 | 32.4.3절 |

세 가지 실제 시나리오와, 관측이 스스로 실패하는 경우를 직접 따라가 보자.

### 32.4.1 시나리오 A: "여러 명이 동시에 렉"

가장 흔한 신고다. [12장 12.4.1절](../part4-field/ch12-tick-loop.md)의 표가 결정 규칙이다: delay만 크면 루프 바깥, 둘 다 크면 루프가 감당 못 함, 둘 다 작은데 체감이 나쁘면 루프는 결백. 질의는 이렇다. 아래는 [관측 문서](../../docs/operations-runbook.md#observability) 7절의 식이다.

```promql
histogram_quantile(0.99, sum by (le, service) (rate(field_tick_delay_seconds_bucket[1m])))
```

**[실행 확인]** 정상 모양의 기준값은 이 장에서 유휴 Field 하나를 띄워 얻었다. `delay` 평균 2.18ms, `duration` 평균 18µs, 틱 중 16.5%가 10~20ms 칸(Windows 타이머 해상도)이다. 부하가 있는 값은 직접 재측정하지 않았다. 부하 상황의 참고값은 문서의 기준선(32봇 부하에서 GC 정지가 100초 동안 32ms, 스레드풀 큐 길이 0)이며 이 장에서 다시 재지 않았다. 이 구분이 중요한 이유는 같은 "렉"이 세 가지 다른 원인에서 오고 대응이 다르기 때문이다. GC가 원인이면 할당을, 루프 과부하가 원인이면 명령 수와 큐를, 둘 다 아니면 서버 바깥(네트워크, 클라이언트)을 본다.

### 32.4.2 시나리오 B: DBWorker가 느려졌다

26장의 DB 정체 실험이 만든 장면이다. 26장은 DBWorker 프로세스를 멈추고 Field의 레인 큐가 차는 것을 봤다. 여기서는 **같은 장애를 신호별로 어떻게 보는가**를 실행했다. Field와 DBWorker를 각각 띄우고, DBWorker 프로세스를 15초 정지(`NtSuspendProcess`)했다가 재개하면서 1초마다(정지 중에는 시간 초과 때문에 7초마다) 다섯 신호를 읽었다.

| 시각 | Field `/health/ready` | Field `/health/live` | DBWorker `/health/ready` | DBWorker `/metrics` | Field 틱 delay 평균(구간) |
| --- | --- | --- | --- | --- | --- |
| 정지 전 (0~7초) | 200 | 200 | 200 | 200 | 2.4~3.1ms |
| **정지 중 (8초, 15초)** | **503** | **200** | 응답 없음(2초 시간 초과) | **응답 없음** | 2.8~2.9ms (**불변**) |
| 재개 직후 (22초~) | 200 | 200 | 200 | 200 | 2.2~3.5ms |

**[실행 확인]** 해석은 이렇다.

- **Field는 멀쩡하다.** live가 200이고 틱 delay가 정지 내내 변하지 않았다(2.8ms). 렉이 아니다. 26장 실험도 같은 결과(평균 2.2ms 불변)를 냈다.
- **그런데 손님을 받을 수 없다.** Field readiness가 503이다. `db-worker` 검사가 DBWorker의 `/health/live`를 부르는데 응답이 없어 3초 만에 시간 초과로 실패한 것이다(Field의 HttpClient 시간 초과 3초). 오케스트레이터는 Field를 **라우팅에서 빼되 죽이지 않는다.** 이것이 live와 ready를 나눈 이유가 맞게 작동한 사례다.
- **DBWorker의 `/metrics`도 응답이 없다.** Prometheus의 `up{job="db-worker"} == 0`이 이 순간이다. 지표 서버가 죽은 것이지 지표 값이 나쁜 것이 아니다. "지표가 안 보인다"가 그 자체로 신호다.
- **재개하면 곧바로 회복한다.** 보류돼 있던 요청이 처리되면서 readiness가 200으로 돌아왔다(별도 복구 절차가 없다).

로그는 이렇게 남는다. 정지 중 readiness를 한 번 부를 때마다 Field에 `Error` 두 줄이 쌓였다.

```text
2026-10-22 17:00:17.051 +09:00 [ERR] [field-world-1-map-1] [afbcac9123f77fb57b59fbe0b7e1195e] Health check db-worker with status "Unhealthy" completed after 3013.7774ms with message 'null'
2026-10-22 17:00:17.051 +09:00 [ERR] [field-world-1-map-1] [afbcac9123f77fb57b59fbe0b7e1195e] HTTP GET /health/ready responded 503 in 3013.9525 ms
```

두 줄 모두 `Error` 레벨이고 상관 ID는 probe 요청마다 새 값이다. 5초 간격으로 부르면 장애가 이어지는 동안 분당 24줄이 쌓인다(산술). "원인이 무엇인가"는 두 줄 어디에도 없다. `message 'null'`이고 예외 상세는 응답 본문에서 의도적으로 뺐기 때문이다. 이 장애를 로그만으로 조사하면 DBWorker가 응답하지 않았다는 사실까지만 알 수 있고, 왜 응답하지 않는지는 DBWorker의 로그와 메트릭을 봐야 한다. 어느 서버에서 시작하는지는 **헬스체크 본문의 검사 이름**(`db-worker`)이 알려 준다.

이 장에서 접속자가 없어 확인하지 못한 것도 적는다. 접속자가 있었다면 `field_db_queue_depth{lane="Save"}`가 오르고(저장 요청이 쌓임) 레인이 가득 차면 `field_db_queue_rejected_total{lane}`이 오른다. 이 지표의 동작은 26.4.1절이 실제 접속자로 확인했다. 이 장에서는 Gateway를 띄우지 않아 재현하지 않았다.

### 32.4.3 시나리오 C: 게임 로그에 구멍이 있다

증상은 "BI 대시보드에서 오늘 오후 골드 유출이 비어 있다"이다. 운영 문서(9.2절)는 "`Dropped` 카운터를 보라"고 한다. 그런데 앞에서 확인했듯 `GameLogClient.Dropped`는 읽을 길이 없고, DBWorker의 `gamelog_events_dropped_total`은 넘침에는 반응하지 않는다. 이 장에서 실제 DBWorker 프로세스로 재현했다. 인증된 호출자 역할로 `POST /internal/logs/append`에 500줄짜리 요청 40개를 연달아 보냈다(총 20,000줄).

```text
before ['gamelog_events_accepted_total{otel_scope_name="MMORPG.DBWorker"} 3']
sent 20000 in 0.18 s; sum of response.accepted = 20000
after ['gamelog_events_accepted_total{otel_scope_name="MMORPG.DBWorker"} 20003']
rows with CharacterId=999: 9592
```

**[실행 확인]** 해석:

- 20,000줄을 0.18초에 보냈다. 큐는 8,192인데 소비자는 1초 주기라 큐가 넘쳤다.
- **응답의 `accepted`는 20,000이다.** DBWorker가 "전부 받았다"고 답했다.
- **`gamelog_events_accepted_total`은 20,003**(앞서 보낸 3줄 포함). 전부 받은 셈이다.
- **`gamelog_events_dropped_total`은 `/metrics`에 아예 나타나지 않았다.** 한 번도 증가하지 않은 카운터는 노출되지 않는다.
- 그러나 Log DB에 실제로 들어간 줄은 **9,592줄**이다. 약 10,400줄이 소리 없이 사라졌다.

위 숫자들은 결함의 모양을 보인다. 지표는 "받았다"를 말하는데 DB는 반만 갖고 있다. 대시보드가 `dropped`를 감시하고 있었다면 영원히 0(또는 부재)이라 평온했을 것이다.

**[고쳐짐]** 원인은 큐 모드였다. `GameLogWriter`·`GameLogClient`의 큐를 `FullMode.Wait`로 바꿔 가득 찬 큐에서 `TryWrite`가 `false`를 돌려주게 했다. 이제 넘친 줄은 `gamelog_events_dropped_total`(Gateway·Field는 `gamelog_client_dropped_total`)로 센다. 단위 테스트(`GameLogQueueTests`)가 8,192+10줄 중 8,192만 받아들여지는지를 고정한다. 20,000줄 버스트를 실제 DBWorker에 다시 보내 지표가 오르는 것까지는 다시 돌리지 못했다(Redis·DB를 띄우지 않았다). 배치 INSERT 실패도 이제 버리기 전에 다음 주기에 두 번 더 시도하고, 열 크기를 넘는 값은 넣기 전에 잘라 한 줄이 배치 전체를 깨뜨리지 못한다. 아래 서술과 실행 결과는 고치기 전의 값이다.

**그렇다면 어떻게 찾는가.** 지표를 믿을 수 없을 때는 **독립된 두 측정을 대조**한다. 한쪽은 "받았다"(`increase(gamelog_events_accepted_total[1h])`), 다른 쪽은 "저장됐다"(`SELECT COUNT(*) FROM GameEvent WHERE OccurredAtUnixMs >= ?`)다. 둘의 차이가 유실이다. 이 방법은 지표 구현이 틀려도 성립한다. 상용에서는 이 대조를 주기 작업으로 자동화해 차이가 임계를 넘으면 알린다(32.5절). 근본 수정은 26.3.11절이 제안한 세 가지(`FullMode.Wait`로 바꿔 `TryWrite`가 `false`일 때 센다, 넣기 전에 가득 참을 확인한다, `DropOldest`로 바꾼다) 중 하나다.

### 32.4.4 시나리오 D: 입장 요청 하나가 500이다

Gateway가 클라이언트에게 입장 실패를 알렸다고 하자. Gateway 로그에 한 줄이 있다(`Field admission requested. ... Result=`). 그 줄의 상관 ID를 세 서버의 로그 디렉터리에서 찾는다. 개발 구성에서는 서버마다 `logs/` 폴더가 따로이므로 와일드카드로 한꺼번에 읽는다.

```powershell
Get-ChildItem -Recurse -Filter *.log | Select-String "<상관 ID>" | Sort-Object { $_.Line }
```

**[실행 확인]** 이 장에서 Gateway 없이 같은 장면을 만들었다. Field를 `MMORPG_MAP_DIR` 없이 띄운 채(맵 자료를 못 찾는 상태) Field의 `/internal/field/join`을 `traceparent`와 함께 호출했다. ID로 grep한 결과는 이렇다.

```text
[INF] [db-worker-world-1] [0af7651916cd43dd8448eb211c80319c] HTTP POST /internal/runtime/acquire responded 200 in 26.1711 ms
[ERR] [field-world-1-map-1] [0af7651916cd43dd8448eb211c80319c] HTTP POST /internal/field/join responded 500 in 115.8962 ms
[ERR] [field-world-1-map-1] [0af7651916cd43dd8448eb211c80319c] Connection id "0HNPG278M1HIH", Request id "0HNPG278M1HIH:00000001": An unhandled exception was thrown by the application.
```

(시각 접두어는 줄였다.) 읽는 순서는 이렇다. DBWorker는 `200`이므로 DB 쪽은 정상이다. 시각이 가장 이른 `ERR`는 Field의 500 줄이고, 그 아래 줄이 예외다. 예외의 본문과 스택은 **ID가 없는 이어지는 줄들**이다. 위 grep은 이 줄을 못 잡고, 파일에서 그 줄 아래를 보면(`Select-String -Context 0,12`나 `grep -A12`) `System.InvalidOperationException: 맵 자료(data/maps)를 찾을 수 없다. MMORPG_MAP_DIR 환경 변수로 경로를 지정할 수 있다.`와 스택이 나온다. 원인은 서버 환경 설정이었다.

```mermaid
sequenceDiagram
  participant T as 호출자(Gateway 역할)
  participant F as Field
  participant D as DBWorker
  T->>F: POST /internal/field/join<br/>traceparent: 0af765...319c
  F->>D: POST /internal/runtime/acquire<br/>(같은 traceparent가 자동으로 실림)
  D-->>F: 200
  Note over D: DBWorker 로그 [INF] ...319c 200
  F->>F: 맵 자료 조회에서 예외
  F-->>T: 500
  Note over F: Field 로그 [ERR] ...319c 500 + 예외 줄
```

이 시나리오에서 배운 것 세 가지. (1) **상관 ID가 없었다면** 세 파일을 시각으로만 맞춰야 한다. (2) **다줄 로그의 문제**: 예외 스택은 줄이 여러 개라 ID로 grep하면 첫 줄만 나온다. JSON 한 줄 로그(구조화 싱크)라면 이 문제가 없다. (3) 같은 ID의 `ERR` 줄 중 **시각이 가장 이른 것**이 대개 원인에 가깝다. 뒤에 나오는 서버의 `ERR`는 앞 서버의 실패를 전파받은 것일 때가 많다.

### 32.4.5 관측이 스스로 실패할 때

신호를 만드는 코드도 실패한다. 이 저장소에서 확인한 것 넷을 적는다.

**로그 싱크가 말없이 버린다 (실행 확인).** `GameServerLogging`은 콘솔과 파일 싱크를 `WriteTo.Async(...)`로 감싼다. 인자는 구성 람다 하나뿐, 즉 `Serilog.Sinks.Async` 2.1.0의 **기본값**이다. 기본값은 버퍼 10,000건에 `blockWhenFull: false`이다. 싱크가 느려서 버퍼가 차면 새 이벤트를 버리고 알리지 않는다. 같은 패키지 버전을 임시 콘솔 프로젝트에 붙여 확인했다. 이벤트당 0.2ms 걸리는 느린 싱크에 5만 건을 쓴다.

```text
blockWhenFull=False: 쓰는 쪽 소요 81ms, 싱크가 받은 수 10234 / 50000
blockWhenFull=True:  쓰는 쪽 소요 8200ms, 싱크가 받은 수 50000 / 50000
```

**[실행 확인]** 기본값에서는 쓰는 쪽이 81ms에 끝나고 **싱크는 약 20%(10,234건)만 받았다.** 나머지는 사라졌다. `blockWhenFull: true`는 5만 건을 모두 받지만 쓰는 쪽(여기서는 로그를 남기는 코드, 곧 게임 스레드)이 8.2초 막힌다. 두 선택은 게임 로그의 정책과 같은 갈림길이다. 로그를 지키자고 게임을 멈출 것인가, 게임을 지키자고 로그를 버릴 것인가. 이 저장소는 게임 로그에서는 후자를 의식적으로 골랐지만 **서버 로그에서는 같은 결정을 의식하지 않은 채 기본값에 맡겼다.** 디스크가 느려지거나 로그가 폭주하면 하필 장애 직전 로그가 가장 먼저 사라진다. 그리고 버린 수를 알려 주는 장치가 없다. 이 실험은 임시 모형이고 실제 서버의 디스크 속도로 재현하지 않았다.

**[고쳐짐: 로그 싱크]** 싱크는 여전히 기본값(버퍼 10,000, 가득 차면 버림)이다. 게임 로그와 같은 선택이므로 의식적으로 유지하고, 버린 수를 `log_events_dropped_total`·대기 수를 `log_buffer_depth`로 센다(`LogSinkMonitor`, `Serilog.Sinks.Async`의 `monitor` 인자). 실제 서버의 디스크 속도로 버림이 발생하는 것은 재현하지 않았다.

**로그가 폭주한다 (실행 확인).** **[고쳐짐]** DB 예외 로그는 (저장소, 작업, 종류)마다 10초에 한 번만 스택과 함께 남기고(`LogThrottle.Shared`) 가린 횟수는 `Suppressed=`로 싣는다. `SkillRepository`도 `dbworker_database_errors_total`을 올린다. Field의 "큐 가득 참" 경고도 큐마다 10초에 한 줄이다. 헬스체크는 판정이 바뀐 순간만 한 줄 남기고, `/health` 503의 요청 로그는 Debug다. 로그 메시지는 영어로 통일했다. 아래는 고치기 전의 값이다. 접속자가 한 명도 없는 Field를 DB가 깨진 DBWorker 옆에 두고 2분 남짓 띄웠다. DBWorker 로그가 146줄이 되었다. 카탈로그 읽기를 3번씩 재시도하는 Field의 기동 루프 때문에 DBWorker가 `[ERR] ... DB 예외 Kind: "Other"`를 **스택 트레이스 12줄**과 함께 9번 남겼다. 오류 한 건이 13줄이므로 요청이 초당 100건씩 같은 오류를 만나면 초당 1,300줄이다(산술). 그리고 DBWorker는 이때 HTTP **200**으로 응답했다(`HTTP POST /internal/skills/list responded 200`). 오류를 로그에 `Error`로 남기고 응답은 성공 모양으로 보내는 경로라서, 요청 지표(`http_server_request_duration_seconds{http_response_status_code}`)로는 장애가 보이지 않는다. 장애가 보이는 곳은 로그와 `dbworker_database_errors_total{kind}`이다. 다만 이 카운터를 올리는 저장소는 일곱 개이고 `SkillRepository`는 같은 `DB 예외` 로그를 남기면서 카운터를 올리지 않는다(`grep`으로 확인, 위 로그의 스킬 카탈로그 오류가 그 경우다).

**scrape가 실패한다.** (고쳐짐: `tools/observability/alerts.yml`의 `ServiceDown`·`ServiceMetricsAbsent`가 `up == 0`·`absent()`를 본다. Prometheus에서 로드해 보지는 못했다.) DBWorker가 멈추면 `/metrics`도 멈춘다. 지표가 "나쁜 값"이 아니라 **"없음"**으로 나타난다. 알림이 "값이 임계를 넘었다"만 보고 "지표가 사라졌다"를 보지 않으면 가장 심각한 장애에서 알림이 오지 않는다. Prometheus는 `up == 0`이나 `absent()`로 이를 잡는다. 이 장을 쓸 때는 알림 규칙 자체가 없었다.

**관측 코드는 시험이 거의 없다.** (일부 고침: `GameLogQueueTests`·`LogThrottleTests`·`SchemaProbeTests`가 생겼다. `ServiceDrain`은 `ServiceDrainOrderTests`(drain이 다른 서비스의 `StopAsync`보다 먼저 도는지)와 `ServiceDrainFailureTests`(시한에 잘린 drain·저장 실패·백그라운드 실패의 종료 코드)가 따로 있다. 헬스체크 전이 로그와 `GameServerLogging`은 여전히 시험이 없다.) `tests/` 전체에서 `GameLogClient`, `GameLogWriter`, `ServiceDrain`, 헬스체크, `GameServerLogging`을 언급하는 파일은 하나도 없다(`SessionRateLimiterTests`가 `GatewayMetrics` 객체를 만들어 쓰는 것이 유일한 접점). 위의 결함 세 개(`DropWrite`의 센 값, `db-worker` 검사의 얕음, `WorldId` 미출력)는 모두 "정책의 이름과 구현의 조합을 시험하는 테스트"가 있었다면 막혔을 것이다. 반면 이 코드는 기능 하나(밖에서 보이는 게임 로그 한 줄)로 보면 단순하다. **단순해서 시험이 필요 없다고 느끼는 곳이 결함이 가장 오래 사는 곳**이다.

---

## 32.5 상용에서는 이렇게 한다

이 저장소가 한 것과 상용이 더 하는 것을 나란히 둔다. 모두 이 저장소에 **없는** 것이다.

| 주제 | 이 저장소 | 상용이라면 |
| --- | --- | --- |
| SLO와 오류 예산 | 문서에 목표 표만(틱 지연 p99 10ms, DB 큐 거절 0 등), 측정·집행 없음 | 사용자 경험 기준의 SLO(예: 입장 성공률 99.9%)를 정하고 오류 예산으로 배포 속도를 조절 |
| 알림 | 규칙 파일 없음. 오케스트레이터도 연결하지 않음 | 다중 구간 번 레이트(burn rate) 알림. 증상 기반(입장 실패율)과 원인 기반(큐 깊이)을 분리. `up == 0`과 `absent()` 포함 |
| 온콜 | 없음 | 호출 순번, 등급별 에스컬레이션, 런북 링크를 알림에 첨부, 사후 분석 문서 |
| 로그 수집 | 프로세스별 파일(14개 보존), 사람이 grep | 중앙 수집(Loki·Elasticsearch 등). 검색·보존·접근 제어. JSON 한 줄 로그 |
| 로그 보존과 PII | 개인정보는 넣지 않는다는 약속만. 보존은 파일 14개 | 보존 기간 정책, 법규(개인정보 보호)에 맞춘 마스킹과 삭제, 접근 기록 |
| 로그 폭주 | 거절·실패마다 한 줄, 스택 트레이스 전체 | 같은 오류의 속도 제한, 표본 추출, 중복 접기 |
| 로그 싱크 | `Async` 기본값(말없이 버림) | 버퍼 크기와 폐기·차단 정책을 명시하고 버린 수를 지표로 |
| 분산 추적 | 계측 경로 100%, 입장·전이만 서버 셋 연결, TCP 구간 끊김 | 표본 추출(헤드 5% 정도 + 오류·느린 요청은 꼬리 기준으로 전부), 패킷 봉투에 TraceId 실어 전 구간 연결, 클라이언트에 요청 ID 반환 |
| 메트릭 보존 | 로컬 Prometheus 기본(수 주) | 장기 저장소로 원격 쓰기, 다운샘플링 |
| 카디널리티 | 라벨이 모두 유한 열거(코드 규율) | 라벨 허용 목록과 수집 단계 상한(시계열 수 제한)으로 강제 |
| 관측 접근 제어 | `/metrics`·`/health`는 인증 없음. Login만 공개 바인딩 | 내부 네트워크 전용 포트, mTLS, 외부 노출 경로 차단 |
| 로그 레벨 | 설정으로 바꿈, 재시작 필요 | 실행 중 동적 변경(특정 요청·계정만 상세) |
| 게임 로그 전달 | 메모리 큐 + 1초 배치 + 버림 | 메시지 버스(Kafka 등) + 소비자 적재. 중요한 사건은 아웃박스로 **정확히 한 번**에 가깝게 |
| 게임 로그 분석 | 원본 표를 SQL로 직접 | 일 배치 집계 표, 컬럼 저장소 웨어하우스, BI 도구, 파티셔닝과 월 단위 아카이브 |
| 가짜 사용자 감시 | 없음(테스트 클라이언트로 수동) | 합성 모니터링: 봇이 주기적으로 로그인·입장·이동을 해 보고 실패하면 알림 |
| 시계 | 서버마다 로컬 시계 | NTP 동기를 감시하고 시각 어긋남을 지표로 |

이 표에서 가장 값이 큰 두 칸은 **알림**과 **로그 수집**이다. 지표와 로그를 아무리 잘 만들어도 사람이 새벽 두 시에 화면을 열어 보기 전에는 쓸모가 없다. 알림은 관측 신호를 "누군가가 보게 만드는" 마지막 고리다.

---

## 32.6 이 저장소가 단순화한 것과 못 한 것

### 32.6.1 학습용으로 단순화했거나 못 한 것

- **관측 스택을 실제로 띄워 검증하지 않았다.** Prometheus, Grafana, Jaeger는 설정 파일만 있다([관측 문서](../../docs/operations-runbook.md#observability) 9절). 이 장에서도 설치되지 않아 실행하지 못했다. 설정 파일의 문법과 지표 이름의 일치까지만 확인했다.
- **알림 규칙이 없다.** 문서는 의도적이라고 밝혔다. 그 결과 SLO 표는 읽기 위한 계약일 뿐 아무도 호출받지 않는다.
- **대시보드가 하나다.** 필드 틱 한 장. Gateway, DBWorker, 게임 로그 적재는 대시보드가 없다.
- **로그를 모으는 수집기가 없다.** 15개 프로세스의 파일을 사람이 grep한다.
- **추적은 요청-응답 경로 한정.** 틱 루프 안은 설계상 제외했고(좋은 결정), TCP 구간은 프로토콜 변경이 필요해 미뤘다.
- **게임 로그는 적재와 SQL 질의까지가 경계**다. BI 대시보드, 집계 표, 보존 정책은 없다.

### 32.6.2 문서와 코드가 어긋나는 곳

| 문서 | 문서의 서술 | 코드와 실행 |
| --- | --- | --- |
| `docs/operations-runbook.md#game-log` 3절, `docs/operations-runbook.md#observability` 4절, `docs/operations-runbook.md` 9.2절 | `dropped`가 0이 아니면 적재가 밀리는 것이고 "이 계기가 유일한 신호", 런북은 "`GameLogClient.Dropped`/`Dropped` 카운터를 본다" | 큐가 넘치면 `dropped`는 오르지 않는다(32.4.3절, 실행 확인). `GameLogClient.Dropped`는 지표로도 노출되지 않아 읽을 길이 없다 |
| `docs/operations-runbook.md#game-log` 2.3절 | `item_gain`의 `Detail`은 `npc_drop`·`shop`·`trade`·`quest`·`gm`, `currency`의 `Detail`은 `npc_kill`·`shop`·`trade`·`quest`. 모든 `currency`의 `IntB`는 변동 뒤 잔액 | 코드: `item_gain`은 `npc_drop`·`mail`·`gm_grant`뿐(상점·거래·퀘스트는 없음). 상점의 `currency`는 `shop_buy`·`shop_sell`. 거래의 `currency`는 `IntB`가 0 |
| `docs/operations-runbook.md#observability` 2절 | "`ServiceName`·`WorldId`·`CorrelationId`는 자동으로 채워진다" | 이벤트 속성에는 실리지만 **출력 템플릿에 `{WorldId}`가 없어** 콘솔·파일 어디에도 찍히지 않는다. `LogFields.AccountId/CharacterId/AdmissionId`는 정의만 있고 참조하는 코드가 없다 |
| `docs/operations-runbook.md#observability` 2절 | "롤링 주기와 보존 기간(일 단위, 14일)" | `retainedFileCountLimit: 14`는 **파일 14개**다. 프로세스가 매일 뜨지 않으면 14일보다 오래 남는다 |
| `docs/operations-runbook.md#observability` 4절 지표 표 | Field 지표 9개, Gateway 지표 5개를 나열 | 코드는 Field 16개, Gateway 8개. 빠진 것: `field_db_queue_depth`, `field_save_failed_total`, `field_leave_save_failed_total`, `field_command_failed_total`, `field_aoi_cycle_skipped_total`, `field_packet_oversized_total`, `field_anomaly_detected_total`, `gateway_rate_limited_total`, `gateway_session_resumed_total`, `gateway_forward_dropped_total`. `field_db_queue_rejected_total`의 `lane` 라벨도 빠졌다. `gateway_field_link`의 라벨은 문서에 `map`뿐이나 코드는 `map`과 `channel`. 같은 문서 6.1절(SLO 표)은 이 빠진 지표 몇 개를 사용한다 |
| `docs/operations-runbook.md#observability` 5절 | "종료가 시작되면 `not-draining`이 즉시 실패해 앞단이 그 프로세스를 후보에서 뺀다. liveness는 건드리지 않는다" | 웹 서버가 먼저 닫혀 readiness·liveness 모두 503이 아니라 **응답 없음**(Field 실행 확인, [25장 W2](../part6-concurrency/ch25-async-task-cancel.md)) |
| `docs/operations-runbook.md#observability` 5절 | DBWorker readiness는 "`database` — Game 커넥션 열기" | 코드는 Game과 **Master** 커넥션을 둘 다 연다(`DBWorkerServer/Program.cs:36-41`) |
| `docs/operations-runbook.md` 9.1절 | 로그의 `TraceId`로 요청을 따라간다 | 로그 템플릿에 찍히는 칸의 이름은 `CorrelationId`다. 값은 TraceId와 같지만 로그에서 `TraceId`로 검색하면 나오지 않는다 |

### 32.6.3 코드에서 찾은 관측 공백 총정리

우선순위가 높은 것부터 적었다. **확인 수준**의 뜻: **실행**은 이 장에서 서버를 띄워 재현, **앞 장**은 앞 장이 실행으로 확인한 것, **코드**는 읽고 도출한 것이다.

| # | 분류 | 약점 | 확인 수준 |
| ---: | --- | --- | --- |
| 1 | **dropped 관측 불가** | (고침: 큐를 `Wait` 모드로 바꿔 센다, `GameLogQueueTests`) 게임 로그 큐가 넘쳐도 버린 수가 세어지지 않는다(`GameLogWriter`, `GameLogClient`). 20,000줄 중 9,592줄만 적재됐는데 `accepted`=20,003이고 `dropped`는 시계열이 없다. 운영 런북이 가리키는 `Dropped`는 읽을 길이 없다 | 실행 |
| 2 | **readiness 허위** | (고침: Field가 DBWorker의 `/health/ready`를 부르고, DBWorker·Login의 ready가 핵심 표의 존재까지 본다 — `SchemaProbe`) Field의 `db-worker` 검사가 DBWorker의 `/health/live`만 부른다. DBWorker의 DB가 죽어 그쪽 readiness가 503이어도 Field는 200이다 | 실행 |
| 3 | **readiness 허위** | 종료 중 readiness·liveness가 503이 아니라 응답 없음이다(웹 서버가 먼저 닫힘). 오케스트레이터가 "응답 없음"을 이유로 마무리 중인 프로세스를 죽일 수 있다 | 실행(Field), 나머지 서버 코드 |
| 4 | **로그 폭주·소실** | (일부 고침: 싱크는 그대로 버리는 쪽이고 버린 수를 `log_events_dropped_total`로 센다) 로그 싱크가 `Serilog.Sinks.Async` 기본값(버퍼 10,000, `blockWhenFull: false`)이라 느려지면 말없이 버린다. 버린 수를 세는 장치가 없다 | 실행(임시 모형) |
| 5 | **로그 폭주** | (고침: DB 예외·큐 가득 참 경고는 10초에 한 번, 헬스체크 로그는 판정이 바뀔 때만 — `LogThrottle`, `HealthTransitionLog`) DB 장애 시 오류마다 스택 트레이스 12줄. readiness 503마다 probe당 `Error` 두 줄. 거절마다 경고 한 줄(26장). 같은 오류의 속도 제한이 없다 | 실행 + 앞 장 |
| 6 | **낡은 게이지** | (고침: 큐 깊이를 읽는 순간 계산하고 `field_tick_age_seconds`를 더했다) `field_queue_depth`는 루프가 갱신한 값이라 루프가 멈추면 낡는다(큐 8,192건인데 게이지 0). 틱 지연·마지막 틱 나이와 짝으로 봐야 한다 | 앞 장(26장 실행) |
| 7 | **지표 누락** | (고침: `gateway_work_queue_depth`·`gateway_work_rejected_total`·`gateway_field_link_send_waiting`, Field 전이 요청 큐 깊이. 링크 송신 잠금의 상한 없음은 그대로) `RedisProcessor`, `FieldAdmissionProcessor`, Gateway→Field 링크 송신 잠금은 깊이도 거절도 지표가 없다. 가장 위험한 링크 송신 잠금(상한 없는 숨은 큐)이 가장 안 보인다 | 앞 장 |
| 8 | **지표 누락(Field 표는 고침)** | 카탈로그(스킬·전투·NPC 배치) 로드 실패는 이제 `field.catalog.load.failed`·`field.catalog.loaded` 지표, `Error` 로그, `catalogs` readiness로 드러나고 Field는 성공할 때까지 재시도한다. 이 장을 처음 쓸 때는 Field가 `Skill catalog load failed`를 `Warning` 한 줄 남기고 기동을 계속했다 | 실행(고치기 전) + 코드 |
| 9 | **지표 누락** | LoginServer·CharacterInfoServer는 게임 지표가 하나도 없다(공통 HTTP·런타임 지표만). 로그인 성공·실패율은 `gateway_auth_total`로만 보인다 | 코드 |
| 10 | **알림 규칙 없음** | (고침: `tools/observability/alerts.yml` 25개 규칙, `up == 0`·`absent()` 포함. 대시보드는 셋. 로드해 보지는 못했다) 알림 규칙 파일이 없고 대시보드는 하나뿐이다. SLO 표는 읽기 계약일 뿐 집행 장치가 없다. `up == 0`, `absent()` 알림도 없다 | 코드 |
| 11 | **상관 ID 끊김** | (일부 고침: 게임 로그 전송·적재·Field 표 읽기 재시도는 `BackgroundActivity`로 상관 ID를 갖는다. TCP 링크 구간과 클라이언트로의 요청 ID 반환은 그대로) 배경 루프의 로그는 상관 ID가 비어 같은 사건이 서버마다 다른 ID로 흩어진다(실행). TCP 게임 링크 구간은 TraceId를 싣지 못한다. 클라이언트에게 요청 ID를 돌려주지 않는다 | 실행 + 코드 |
| 12 | **죽은 로그 필드** | (일부 고침: 로그 언어는 영어로 통일했다. `WorldId` 미출력 등은 그대로) `WorldId`는 템플릿에 없어 출력되지 않는다. `LogFields`의 세 상수는 쓰이지 않는다. `FromLogContext`도 쓰는 곳이 없다. 로그 메시지 언어가 한글·영어 섞여 있다(208개 중 36개가 한글) | 코드(grep) |
| 13 | **노출** | LoginServer는 `0.0.0.0`에 바인딩되고 `/metrics`·`/health`가 인증에서 면제된다. 외부에서 읽히는지는 실행하지 않았다 | 코드 |
| 14 | **게임 로그 범위** | 아이템 증감 사건이 일부 경로(`npc_drop`·`mail`·`gm_grant`, `discard`)뿐이다. 상점·거래의 아이템 이동은 로그에 남지 않는다. `Detail` 값이 문서와 다르다(`shop_buy`·`gm_grant` 대 `shop`·`gm`). 거래의 `currency`는 `IntB`(잔액)를 채우지 않는다 | 코드(grep), 질의 실행 |
| 15 | **게임 로그 정확성** | (일부 고침: 배치 INSERT 실패는 두 번 더 시도하고, `EventType`·`Detail`은 열 크기로 잘라 한 줄이 배치를 깨뜨리지 못한다. 커밋과 `Enqueue` 사이의 소실과 강제 종료 시 `logout` 없음은 그대로 — `docs/operations-runbook.md#game-log` 3절) 커밋과 `Enqueue` 사이, `Enqueue`와 INSERT 사이의 프로세스 종료에서 줄이 사라진다. `logout`은 강제 종료 시 없다. 배치 실패 시 200줄이 재시도 없이 버려진다. 엔진별 열 크기(MySQL `VARCHAR(256)`) 불일치로 한 줄이 배치 전체를 깨뜨릴 수 있다 | 코드(MySQL은 도출) |
| 16 | **게임 로그 운영** | 보존 정책도 집계 표도 없다. DAU 질의는 시간 조건이 없다. 시각은 서버 시계다 | 코드 |
| 17 | **시험 부재** | (일부 고침: `GameLogQueueTests`·`LogThrottleTests`·`SchemaProbeTests` 추가) 관측 코드(`SharedObservability`)를 시험하는 코드가 사실상 없다. 위 1·2·12번은 정책 이름과 구현 조합을 시험했다면 잡혔을 결함이다 | 코드(`tests/` 검색) |
| 18 | **검증 못 함** | Prometheus·Grafana·Jaeger 실제 실행, PromQL 결과, 대시보드 렌더링, OTLP 내보내기, MySQL/PostgreSQL에서의 게임 로그 INSERT | 미실행 |

---

## 32.7 직접 해 보기

> **표시 규칙**: **[실행 확인]** 이 장을 쓰며 직접 실행해 값을 얻었다(값은 PC마다 다르다). **[도출]** 코드에서 따져 얻은 기대값이며 실행하지 않았다. 실습 스크립트는 저장소 밖의 임시 폴더에 두었고 저장소에는 들이지 않았다. 아래 명령은 PowerShell로 옮겨 적었다. 이 장의 실행은 Python 스크립트와 `curl`로 같은 HTTP 호출을 했고, PowerShell 그대로 실행해 보지는 않았다.

### 실습 1. 최소 구성으로 서버 둘 띄우기

전체 서버를 띄우지 않고 Redis, DBWorker, Field 셋만 띄운다. 다른 서버와 포트가 겹치지 않게 6390~6399 같은 안 쓰는 대역을 고른다.

```powershell
# 1) 깨끗한 Redis를 다른 포트로 (WSL, 기본 6379는 인증이 걸려 있을 수 있다)
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port 6392 --bind 127.0.0.1 --save '' --appendonly no --daemonize yes"
# 2) 개발용 SQLite를 임시 폴더에 만든다
dotnet tools/DatabaseSetup/bin/Debug/net10.0/DatabaseSetup.dll --provider Sqlite --initialize-development --data-directory $sqlite
# 3) 서버 간 키를 만든다(스크립트가 환경 변수 묶음을 돌려준다)
$keys = ./tools/local/Get-InternalKeyEnvironment.ps1 -BaseKey "any-base-key"
foreach ($k in $keys.Keys) { [Environment]::SetEnvironmentVariable($k, $keys[$k], "Process") }
# 4) DBWorker를 띄운다(빌드된 출력 폴더를 통째로 복사해 그 폴더에서 실행하면 logs/가 거기 생긴다)
$env:Urls = "http://127.0.0.1:6393"; $env:RelationalDatabase__DataDirectory = $sqlite
$env:DBWorker__Redis = "127.0.0.1:6392"; $env:Discovery__Redis = "127.0.0.1:6392"
Start-Process dotnet -ArgumentList "DBWorkerServer.dll" -WorkingDirectory $dbwDir -WindowStyle Hidden -PassThru
# 5) Field를 띄운다
$env:Urls = "http://127.0.0.1:6394"; $env:Field__GameTcpPort = "6395"; $env:Field__Redis = "127.0.0.1:6392"
$env:Field__DbWorkerUrl = "http://127.0.0.1:6393/"; $env:MMORPG_MAP_DIR = "$PWD\data\maps"
Start-Process dotnet -ArgumentList "FieldServer.dll" -WorkingDirectory $fldDir -WindowStyle Hidden -PassThru
```

**[실행 확인]** 위와 같은 환경(Python으로 환경 변수를 같게 만들어)에서 DBWorker와 Field가 뜨고 두 서버의 `GET /health/ready`가 모두 `200`이었다. 기동 순서는 DBWorker를 먼저 띄우고 몇 초 기다린 뒤 Field를 띄웠다. Field가 시작할 때 DBWorker에서 카탈로그를 읽기 때문이다. `MMORPG_MAP_DIR`를 빠뜨리면 Field는 뜨지만 입장 때 맵 자료를 못 찾아 500을 낸다(32.4.4절). 반드시 `Start-Process`가 돌려준 PID를 적어 두었다가 끝나면 그 PID만 종료한다.

### 실습 2. `/metrics`를 읽고 이름 규칙 확인하기

```powershell
$m = (Invoke-WebRequest http://127.0.0.1:6394/metrics -UseBasicParsing).Content
$m -split "`n" | Select-String "^# HELP (field|dotnet_gc)" | Select-Object -First 12
$m -split "`n" | Select-String "^field_tick_(delay|duration)_seconds_(sum|count)"
```

**[실행 확인]** Field의 `/metrics`는 271줄이었고 `# HELP`가 40개였다. `field_tick_delay_seconds_count`가 1,721, `_sum`이 3.7545였다. 확인해 볼 것은 넷이다. (1) 코드의 `field.tick.delay`가 `field_tick_delay_seconds`로 보이는가. (2) `field_queue_depth`의 `queue` 라벨이 두 개(`command`, `public packet`)로 나뉘는가. (3) `field_db_queue_rejected_total`을 찾아라. **한 번도 오르지 않은 카운터는 없다.** (4) `target_info`가 `service_name`을 싣고 있고, 다른 지표에는 `service_name`이 없다.

### 실습 3. 로그 파일 읽기와 인코딩

```powershell
Get-Content "$dbwDir\logs\db-worker-world-1-*.log" -Encoding UTF8 -Tail 20
# 일부러 인코딩을 빼고 깨짐을 확인한다(Windows PowerShell 5.1)
Get-Content "$dbwDir\logs\db-worker-world-1-*.log" -Tail 5
```

**[실행 확인]** 로그 파일에 한글이 들어간 줄이 있으면 `-Encoding UTF8` 없이 읽은 쪽은 `DB ?덉쇅`처럼 깨졌다. 파일명 날짜(`20261022`)가 하루마다 바뀌는지, 같은 폴더에 프로세스별 파일이 따로 생기는지(`db-worker-world-1-...`, `field-world-1-map-1-...`) 확인한다. 줄의 두 번째 대괄호 `[ServiceName]`이 파일 이름과 같은 값인지 본다.

### 실습 4. 상관 ID 직접 따라가기

캐릭터 하나를 만들고 `traceparent`를 달아 Field에 입장을 요청한다. (운영 키 `ops`는 Field와 DBWorker가 모두 받는다.)

```powershell
# 캐릭터 만들기 (DBWorker, 운영 키)
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:6393/internal/characters/create -ContentType application/json `
  -Headers @{ "X-Internal-Caller"="ops"; "X-Internal-Key"=$opsKey } `
  -Body '{"worldId":1,"accountId":501,"requestId":"<새 GUID>","character":{"nickname":"Ch32Hero","bodyType":0,"classCode":0,"eye":0,"hairStyle":1003,"mustache":1007,"cloak":1004,"pants":1006,"dress":1005,"armor":1001,"helmet":1002}}'
# 입장 요청 (Field)에 traceparent를 직접 단다
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:6394/internal/field/join -ContentType application/json `
  -Headers @{ "X-Internal-Caller"="ops"; "X-Internal-Key"=$opsKey; "traceparent"="00-0af7651916cd43dd8448eb211c80319d-00f067aa0ba902b7-01" } `
  -Body $joinJson
# 두 서버 로그에서 그 ID를 찾는다
Get-ChildItem $dbwDir,$fldDir -Recurse -Filter *.log | Select-String "0af7651916cd43dd8448eb211c80319d"
```

**[실행 확인]** DBWorker 한 줄과 Field 한 줄, 총 두 줄이 같은 ID로 나왔다(32.3.2절). 입장 요청 본문(`$joinJson`)은 `sessionId`, 32자리 GUID로 된 `gatewayInstanceId`·`admissionId`·`accountAdmissionId`, `accountId`, `characterId`, `nickName`, `worldId`, `channelId`, `mapId`, `routeEpoch`를 담는다. **다음을 시도해 보라.** (1) `traceparent`를 빼고 보내면 ID가 요청마다 새로 생기는가. (2) 잘못된 키로 DBWorker의 `/internal/logs/append`를 부르면 401 줄에도 상관 ID가 붙는가. **[실행 확인]** 둘 다 붙었다(요청 로그가 인증 미들웨어보다 앞서 도는 순서 때문이다).

### 실습 5. 게임 로그 넣고 질의하기

```powershell
$body = @{ worldId=1; events=@(@{ eventType="currency"; occurredAtUnixMs=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds(); worldId=1; accountId=7; characterId=7; intA=500; intB=1500; intC=0; detail="npc_kill" }) } | ConvertTo-Json -Depth 4
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:6393/internal/logs/append -ContentType application/json `
  -Headers @{ "X-Internal-Caller"="field"; "X-Internal-Key"=$fieldKey } -Body $body
Start-Sleep 2   # GameLogWriter가 1초 주기로 비운다
sqlite3 "$sqlite\log.db" "SELECT EventType, IntA, IntB, Detail FROM GameEvent WHERE CharacterId=7;"
```

**[실행 확인]** 요청은 `{"accepted":N}`을 돌려줬고 1~2초 뒤 Log DB에 줄이 나타났다. 그 뒤 문서 4절의 질의를 그대로 붙여 실행해 32.3.9절의 표를 얻었다. SQLite 명령줄 도구가 없으면 Python의 `sqlite3` 모듈로 읽기 전용(`file:...?mode=ro`)으로 열면 된다.

### 실습 6. 버스트로 유실 확인하기

```powershell
# 500줄짜리 요청을 40번 연달아 보낸다 (총 20,000줄)
1..40 | ForEach-Object { Invoke-RestMethod -Method Post -Uri http://127.0.0.1:6393/internal/logs/append -ContentType application/json -Headers $h -Body $body500 }
Start-Sleep 6
(Invoke-WebRequest http://127.0.0.1:6393/metrics -UseBasicParsing).Content -split "`n" | Select-String "^gamelog"
sqlite3 "$sqlite\log.db" "SELECT COUNT(*) FROM GameEvent WHERE CharacterId=999;"
```

**[실행 확인]** 32.4.3절의 결과(`accepted` 20,003, `dropped` 시계열 없음, 행 9,592)가 나왔다. 값은 PC마다 다르다. 소비 속도가 느린 PC일수록 행 수가 8,192에 가까워진다. **[도출]** 요청 하나를 500줄에서 100줄로 줄이면 200개를 보내야 하므로 보내는 데 몇 초 걸려 그동안 소비자가 비워 유실이 줄어들 것이다. 해 보고 유실이 사라지는 지점을 찾아 보라.

### 실습 7. 헬스체크 세 상태와 Prometheus 설정 검증

```powershell
# (1) DBWorker를 일시 정지하고 Field의 live와 ready를 비교한다
Add-Type -Namespace Nt -Name Api -MemberDefinition '[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h); [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr h);'
[Nt.Api]::NtSuspendProcess($dbworker.Handle)
foreach ($p in "live","ready") { try { (Invoke-WebRequest "http://127.0.0.1:6394/health/$p" -UseBasicParsing -TimeoutSec 5).StatusCode } catch { $_.Exception.Response.StatusCode.value__ } }
[Nt.Api]::NtResumeProcess($dbworker.Handle)
# (2) 종료를 걸고 100ms 간격으로 readiness를 찍어 본다
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:6394/internal/shutdown -Headers @{ "X-Internal-Caller"="ops"; "X-Internal-Key"=$opsKey }
# (3) Prometheus 설정 파일을 파서로 검증한다 (Prometheus가 없을 때의 대안)
python -c "import yaml;y=yaml.safe_load(open('tools/observability/prometheus.yml',encoding='utf-8'));print([(j['job_name'],len(j['static_configs'])) for j in y['scrape_configs']])"
```

**[실행 확인]** (1)은 32.4.2절의 표다(live 200, ready 503, 틱 delay 불변). (2)는 첫 응답 `ready=200` 뒤 `ready`와 `live`가 모두 응답 없음이었다. (3)은 job 여섯 개가 나왔고(`field` 6개 대상, `gateway` 3, `npc` 2, `db-worker` 2, `login` 1, `character-info` 1), 대시보드 `field-tick.json`의 질의가 쓰는 지표 이름 다섯 개(`field_tick_delay_seconds_bucket`, `field_tick_duration_seconds_bucket`, `field_characters`, `field_queue_depth`, `field_snapshot_sent_bytes_total`)가 모두 실제 `/metrics`에 존재했다(캐릭터 한 명을 입장시킨 Field에서 확인했다. 카운터인 마지막 이름은 첫 증가 전에는 나타나지 않는다). **한계**: 이름이 존재한다는 것까지이고 PromQL이 의도한 그래프를 그리는지는 확인하지 못했다. Prometheus를 띄워 보려면 [관측 문서](../../docs/operations-runbook.md#observability) 6절의 명령을 따른다. 이 PC에서는 실행하지 못했다.

끝나면 **자기가 띄운 PID만** 종료하고 `redis-cli -p 6392 shutdown nosave`로 Redis를 정리한다(WSL의 `REDISCLI_AUTH`가 설정돼 있으면 `unset REDISCLI_AUTH`부터). 임시 폴더(복사한 출력 폴더, SQLite 파일)는 저장소 밖에 있으니 지워도 된다.

### 도전 과제

1. `GameLogWriter`의 큐 오버플로를 세도록 고친다. `FullMode.Wait`로 바꾸고 `TryWrite`가 `false`일 때 `dropped`를 올리거나, `DropWrite`를 유지하면서 넣기 전 가득 참을 판정하는 방법을 골라 본다. 고친 뒤 실습 6을 다시 돌려 `dropped` 시계열이 생기는지 본다. 어느 방법이 게임 루프에 영향이 적은지 설명해 보라.
2. Field의 `db-worker` 검사를 DBWorker의 `/health/ready`로 바꾸면 무엇이 달라지는가. 순환 의존(Field ready ← DBWorker ready ← DB)의 위험은 없는가 생각해 보라.
3. `OutputTemplate`에 `{WorldId}`를 넣거나 파일 싱크를 `CompactJsonFormatter`로 바꿔 보라. 상관 ID로 다줄 스택 트레이스까지 한 줄로 잡히는지 확인한다.
4. `Serilog.Sinks.Async`에 `blockWhenFull`을 바꿔 본다. 로그를 지킬 것인가 게임을 지킬 것인가를 서버 로그와 게임 로그에서 따로 정해 보라.
5. 라벨에 `characterId`를 달면 `/metrics`의 줄 수가 접속자 수에 따라 어떻게 늘어나는지 임시로 확인해 본다(실제 서버 코드는 고치지 말 것).

---

## 32.8 정리와 다음 장 연결

- **신호마다 답하는 질문이 다르다.** 로그는 "왜", 메트릭은 "얼마나", 추적은 "어디서", 헬스는 "받아도 되나", 게임 로그는 "게임 안에서 무슨 일이". 한 신호로 다른 신호의 질문에 답하려 하면 실패한다.
- **상관 ID는 로그와 추적을 잇는 접착제다.** 이 저장소는 `CorrelationId = TraceId`로 통일하고 `traceparent`를 HTTP 호출에 자동으로 싣는다. 입장·전이 구간은 Gateway에서 DBWorker까지 이어지는 것을 확인했다. TCP 게임 링크 구간과 배경 루프에서는 끊긴다.
- **지표 이름과 라벨이 곧 비용이다.** 점은 밑줄로, 단위는 이름 끝에, 카운터는 `_total`. 라벨은 코드로 값이 정해진 열거만 쓰고 "누가"는 로그가 맡는다.
- **live는 자신만, ready는 의존성까지.** 의존성 때문에 live가 실패하면 멀쩡한 프로세스가 죽는다. 그런데 이 저장소의 ready는 두 곳에서 거짓이 된다. Field는 DBWorker의 DB를 보지 못하고, 종료 중에는 503이 아니라 응답 없음이다.
- **게임 로그는 "무엇을 물어볼지"에서 거꾸로 설계했다.** 한 표, 숫자 세 칸, 커밋 뒤 사본, 큐가 차면 버림. 정책은 옳고 구현은 틀렸다. `DropWrite`의 `TryWrite`가 `true`를 돌려주는 바람에 20,000줄 중 약 10,400줄이 사라져도 지표는 평온했다.
- **관측 코드도 시험해야 한다.** 약점 열여덟 개 가운데 여러 개는 정책의 이름과 구현의 조합을 시험하는 테스트 하나가 있었다면 막혔을 것이다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점이 어디 있는지 알고, 그것을 신호로 드러내는 것**이다. 이 장은 그 "드러내는" 일을 서버를 직접 띄워 했다.

다음 **[33장 배포·정상 종료·백업과 복구](ch33-deploy-shutdown-backup.md)**는 이 장이 끝에서 만난 질문을 이어받는다. `/internal/shutdown`을 부르면 서버가 어떤 순서로 손님을 빼고 저장하고 닫는가, 배포 스크립트가 `/health/ready`로 무엇을 기다리고 어떤 순서로 서버를 내리는가, 그리고 모든 관측이 "무슨 일이 일어났는지"를 알려 줘도 데이터가 사라졌을 때 되돌리는 백업·복구는 어떻게 훈련하는가. 이 장의 W2(종료 중 readiness)와 `Failed=` 로그가 그 장의 출발점이다.

**함께 읽을 문서**: [관측](../../docs/operations-runbook.md#observability), [게임 로그(BI)](../../docs/operations-runbook.md#game-log), [운영 런북](../../docs/operations-runbook.md), [배압과 상한 큐](../part6-concurrency/ch26-actor-queue-backpressure.md), [성능 기준선](../../docs/performance-baseline.md), [겪은 실패와 교훈](ch36-failures-vs-production.md), [용어집](../appendix/a-glossary.md).

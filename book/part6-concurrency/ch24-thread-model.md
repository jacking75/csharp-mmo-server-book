# 24장 스레드 모델 한눈에 보기

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 6부(멀티스레드와 일관성)의 첫 장이다. 서버 6종이 **어떤 스레드와 태스크 위에서 일하는지**를 한 장의 지도로 그리고, "상태를 가진 쪽은 한 번에 하나의 실행만 만진다"는 원칙이 코드에서 어떻게 지켜지는지, 그 원칙을 **넘나드는 모든 길**이 어디에 있는지를 전수 조사로 확인한다. `async`/`await`의 함정과 취소는 [25장](ch25-async-task-cancel.md), 큐와 배압은 [26장](ch26-actor-queue-backpressure.md), 프로세스 사이의 단일 writer는 [27장](ch27-single-writer-lease-epoch.md)이 이어받는다. 이 장은 **지도**를 그리는 데 집중하고 세부는 링크한다.

**먼저 알고 오면 좋은 것**: Gateway가 세션을 샤드 스레드로 나눠 처리한다는 것([10장](../part3-entry/ch10-gateway-field-entry.md)의 10.2.3), Field 게임 루프가 50ms 틱으로 도는 것([12장](../part4-field/ch12-tick-loop.md)), 상태를 바꾸는 길이 명령 큐 하나라는 것([13장](../part4-field/ch13-player-world-model.md)의 13.5). C#의 `Task`와 `await`를 써 본 적이 있으면 좋고, 없어도 24.2.1에서 짧게 설명한다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 이 저장소의 서버 프로세스마다 **전용 스레드, 스레드 풀의 태스크, 타이머 콜백, HTTP 요청 처리**가 각각 어디에 있고, 같은 코드가 어느 쪽 위에서 도는지.
2. "단일 스레드"라는 말이 왜 부정확한지, 그리고 **"상호 배제된 직렬 실행"**이라는 정확한 표현으로 12장과 13장의 서술이 어떻게 하나가 되는지.
3. 상태가 한 쪽에만 있는데도 `lock`, `ConcurrentDictionary`, `Interlocked`, `volatile`, `Channel`, `SemaphoreSlim`이 **왜 이렇게 많은 곳에** 쓰이는지. 사용처 전부와 각각의 이유.
4. 이 저장소가 이 원칙을 **어디서 어기고 있는지**(재현한 것과 코드에서 도출한 것을 구분해서).

---

## 24.1 이 장에서 풀 문제

서버 코드를 읽다 보면 줄마다 같은 질문이 따라붙는다. **"이 줄은 지금 어느 스레드에서 도는가?"** 이 질문에 답하지 못하면 다음 질문들에도 답할 수 없다.

- 두 사람이 같은 NPC를 동시에 공격하면 HP가 두 번 깎이는가? 같은 캐릭터가 두 번 죽는가?
- Gateway가 세션 하나의 패킷을 항상 같은 순서로 처리한다고 말할 수 있는 근거는 무엇인가?
- DB 응답을 `await`하는 사이에 캐릭터가 나갔다가 같은 번호로 다시 들어오면 어떻게 되는가?
- `lock`이 필요한 곳과 필요 없는 곳을 가르는 기준은 무엇인가? 이 저장소에는 `lock`이 몇 군데이고 왜 거기인가?

앞 장들은 이 질문에 "한 스레드가 상태를 소유한다"로 답해 왔다. 12장은 "50ms마다, 한 스레드에서, 정해진 순서로"라고 썼고, 13장은 한 걸음 더 들어가 "게임 루프 전용 스레드는 없다"고 정정했다. 신입 개발자가 두 문장을 나란히 읽으면 모순처럼 보인다. 이 장은 코드로 확정한다.

> **이 책의 정설.** Field의 게임 루프는 **전용 스레드가 아니다.** `RunTick`과 명령 람다는 `PeriodicTimer`가 깨운 **스레드 풀의 아무 스레드**에서 돌고, 앞 틱이 끝나기 전에 다음 틱은 시작하지 않는다. 그래서 월드를 만지는 실행은 어느 순간에도 **하나뿐**이다. 이 성질을 이 책은 **"상호 배제된 직렬 실행"**이라 부른다. "단일 스레드"는 이 성질의 줄임말로만 쓰고, **"항상 같은 OS 스레드"라는 뜻으로는 쓰지 않는다.** 안전의 근거는 스레드의 개수가 아니라 **직렬성**이다.

이 장의 나머지는 이 문장을 증명하는 데 쓴다. 서버 전체의 지도, 코드, 직접 찍어 본 스레드 번호, 그리고 이 문장이 깨지는 자리까지.

> **앞 장 요약 (10~13장)**: Gateway는 세션 ID 해시로 패킷을 샤드 스레드에 나눠 같은 세션을 늘 같은 스레드에서 처리하고, 느린 일(Redis, HTTP)은 다른 스레드에 맡겨 결과를 "내부 패킷"으로 되돌려 받는다(10장). Field는 50ms 틱마다 명령 큐를 비우고 월드를 갱신하며(12장), 월드의 가변 상태는 이 큐를 통해서만 바뀐다(13장). 이 장은 그 두 그림을 서버 6종 전체와 동시성 도구 전체로 넓혀 하나의 지도로 합친다.

---

## 24.2 큰 그림

### 24.2.1 .NET의 스레드, 풀, Task, async (신입용 짧은 설명)

이 장에서 쓰는 도구를 한 표로 먼저 정리한다. 이미 아는 사람은 건너뛰어도 된다.

| 개념 | 한 줄 설명 | 이 저장소의 예 |
| --- | --- | --- |
| 전용 스레드 (`new Thread`) | 자기 스택을 가진 OS 스레드를 직접 만든다. 만들고 유지하는 비용이 있고, 이름을 붙일 수 있다 | `PacketDispatcher-0`, `RedisProcessor-0`, `FieldAdmission-0` |
| 스레드 풀 | .NET이 미리 만들어 두고 돌려 쓰는 작업 스레드 묶음. 일감(`Task`, 타이머 콜백, 소켓 완료)을 꺼내 실행한다. 필요하면 늘리지만 천천히 늘린다 | `async` 코드 대부분 |
| `Task` | "언젠가 끝날 일"을 가리키는 객체다. `Task` 자체는 스레드가 아니다 | `OnLoopAsync`가 돌려주는 값 |
| `async`/`await` | 일이 아직 안 끝났으면 메서드를 **중단**하고 스레드를 돌려준 뒤, 끝나면 나머지(연속 실행, continuation)를 **어딘가에서 이어 간다.** `SynchronizationContext`가 있으면 거기서, 없으면 풀에서 이어 간다. ASP.NET Core와 콘솔에는 컨텍스트가 없다 | 서버 전체 |
| 타이머 콜백 | `System.Threading.Timer`는 주기마다 풀 스레드에서 콜백을 부른다. 앞 콜백이 안 끝나도 다음이 시작될 수 있다 | `RenewOnce`, `AuthTimeoutMonitor.Sweep` |
| `PeriodicTimer` | 주기를 `await`로 기다린다. 기다리는 쪽이 한 번에 하나씩 받으므로 겹치지 않고, 놓친 틱은 쌓이지 않는다 | `FieldRuntime.ExecuteAsync` |
| `lock` | 한 번에 한 스레드만 들어가는 구역이다 | `UserManager`, `AdmissionRegistry` |
| `Interlocked`/`Volatile` | 변수 하나의 원자적 갱신과 가시성 | 카운터, 최신 시각 |
| `ConcurrentQueue`/`ConcurrentDictionary` | 여러 스레드가 동시에 넣고 빼도 깨지지 않는 컬렉션 | `_commands`, `_active` |
| `BlockingCollection`/`Channel<T>` | 생산자-소비자 큐. 앞의 것은 소비자 **스레드가 막혀서** 기다리고, 뒤의 것은 `await`로 기다린다 | 샤드 큐 / DB 레인 |

가장 중요한 줄은 `await`다. **`await` 뒤의 코드는 앞의 코드와 다른 스레드에서 돌 수 있다.** 직접 확인해 보자. 아래는 이 장을 위해 새로 쓴 임시 콘솔 프로그램이며 저장소에 들어 있지 않다(24.7의 실습 1).

```csharp
// 실험 1(임시 코드): await 전후와 TaskCompletionSource 옵션에 따른 스레드
static string Who() { var t = Thread.CurrentThread; return $"id={Environment.CurrentManagedThreadId} pool={t.IsThreadPoolThread} name={t.Name}"; }
Console.WriteLine("시작           : " + Who());
await Task.Delay(30);
Console.WriteLine("Task.Delay 뒤  : " + Who());
foreach (var asynchronous in new[] { false, true })
{
    var tcs = new TaskCompletionSource<int>(asynchronous ? TaskCreationOptions.RunContinuationsAsynchronously : TaskCreationOptions.None);
    var waiter = Task.Run(async () => { await tcs.Task; return Who(); });
    await Task.Delay(50);
    var completer = new Thread(() => tcs.SetResult(1)) { Name = "CompleterThread" };
    completer.Start(); completer.Join();
    Console.WriteLine($"RunContinuationsAsynchronously={asynchronous}: await 뒤 [{await waiter}]");
}
```

**실행 결과**(직접 실행, 2026-10-22, Windows, .NET 10, 이 장의 모든 "실행 결과"가 같은 환경이다):

```text
시작           : id=  2 pool=N name=-
Task.Delay 뒤  : id=  5 pool=Y name=.NET TP Worker
PeriodicTimer #0..#4: 전부 id=  5 pool=Y name=.NET TP Worker      (한가한 프로세스라서 같은 번호가 나왔다)
TCS RunContinuationsAsynchronously=False: SetResult 호출 스레드 [id=  9 pool=N name=CompleterThread] / await 뒤 [id=  9 pool=N name=CompleterThread]
TCS RunContinuationsAsynchronously=True : SetResult 호출 스레드 [id= 10 pool=N name=CompleterThread] / await 뒤 [id=  8 pool=Y name=.NET TP Worker]
```

세 가지를 읽어야 한다.

1. **`await` 앞은 메인 스레드(2번, 풀 아님), 뒤는 풀 스레드(5번)다.** 이 콘솔 프로그램에도 `SynchronizationContext`가 없다(실험 출력 첫 줄에 `SynchronizationContext=null`을 찍었다). 서버도 같다.
2. **`PeriodicTimer`로 돌린 반복이 전부 5번으로 나온 것은 한가하기 때문이다.** 풀이 바쁘면 달라진다(24.7 실습 2에서 40틱에 스레드 18개가 나왔다). 보장이 아니라 우연이다.
3. **`TaskCompletionSource`를 기본 옵션으로 만들면 `SetResult`를 부른 스레드가 `await` 뒤 코드를 그 자리에서 실행해 버린다.** 위 결과의 `False` 줄에서 `await` 뒤 코드가 `CompleterThread`(풀이 아닌, 결과를 채운 바로 그 스레드) 위에서 돌았다. `RunContinuationsAsynchronously`를 주면 풀로 넘어간다. 12장과 13장이 `OnLoopAsync`의 이 옵션을 강조한 이유가 이것이다. 게임 루프가 `SetResult`를 부르는 쪽이기 때문이다.

코드가 어느 스레드에서 도는지 헷갈릴 때는 다음 순서로 물으면 대부분 답이 나온다.

```mermaid
flowchart TD
  Q["이 줄은 어디서 도는가?"] --> A{"앞에 await가 있는가?"}
  A -->|"아니오"| B{"누가 이 메서드를 불렀는가?"}
  A -->|"예"| C["풀의 아무 스레드<br/>(컨텍스트 없음)"]
  B -->|"new Thread의 Run"| D["그 전용 스레드<br/>(샤드, Redis, 입장 워커)"]
  B -->|"타이머 콜백"| E["풀 스레드<br/>(겹칠 수 있다)"]
  B -->|"이벤트 핸들러"| F["이벤트를 올린 쪽<br/>(SuperSocketLite는 풀)"]
  B -->|"HTTP 엔드포인트"| G["Kestrel 요청 처리<br/>(풀, await 뒤는 다른 스레드)"]
  B -->|"OnLoopAsync의 람다"| H["루프 안: RunTick을 도는<br/>풀 스레드 하나"]
```

### 24.2.2 새로 나오는 말

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. 이 장에서만 쓰는 말을 정리한다.

| 말 | 뜻 |
| --- | --- |
| **루프 안 / 루프 밖** | `RunTick`과 그 안에서 실행되는 명령 람다의 안쪽이 "루프 안", 그 밖의 모든 코드(수신 연속 실행, HTTP 요청, DB 레인 소비자, `await` 뒤 코드)가 "루프 밖"이다. 앞 장의 "루프 스레드에서"는 "루프 안에서"로 읽는다 |
| **전용 스레드** | `new Thread`로 만든 이름 있는 스레드. Gateway에만 세 종류가 있다 |
| **샤드** | 세션 ID 해시로 나눈 큐 하나와 그것을 소비하는 전용 스레드 하나의 쌍 |
| **마샬링** | 다른 스레드의 일을 정해진 스레드(여기서는 루프)로 옮겨 실행시키는 것. 이 저장소에서는 큐에 람다를 넣는 것이다 |
| **연속 실행 (continuation)** | `await` 뒤에 이어지는 코드 |
| **상호 배제된 직렬 실행** | 같은 상태를 만지는 코드가 어느 순간에도 하나뿐이라는 성질. 한 OS 스레드에 묶여 있다는 뜻이 아니다 |
| **메일박스(액터)** | 상태를 가진 하나의 실행 주체와 그에게 메시지를 쌓는 큐. `_commands`가 Field의 메일박스다 |

### 24.2.3 서버별 스레드 지도

서버 5종(CharacterInfoServer는 LoginServer와 같은 ASP.NET Core 요청 모델이라 묶었다)의 실행 문맥을 한 장에 담았다. 색은 책 전체의 서버 색과 같다.

![서버별 스레드와 태스크 지도](../images/ch24-thread-map.svg)

같은 내용을 표로 정리한다. 기본 설정값(`appsettings.json`)은 각 서버 설정 파일이 기준이고, 코드 기본값과 다를 때는 둘 다 적었다. 실행해서 이름과 개수를 확인한 것은 `PacketDispatcher`(실습 3)뿐이고, 나머지는 코드에서 읽은 값이다.

| 서버 | 전용 스레드 | 스레드 풀 위의 태스크 | 타이머 콜백 | HTTP 요청 처리 |
| --- | --- | --- | --- | --- |
| **Gateway** | `PacketDispatcher-0..3` (4, 코드 기본은 CPU 수) · `RedisProcessor-0..1` (2) · `FieldAdmission-0..1` (2) | SuperSocketLite 세션별 수신 태스크와 이벤트 핸들러 · Field 링크마다 수신 루프와 핑 루프 · Redis Pub/Sub 구독 3종 · 맵 전이 `TransferAsync` | 입장 갱신 `RenewOnce` (5초) · 미인증 정리 `Sweep` (5초) | 관리 포트(`/metrics`, `/health`, 종료 명령)만 |
| **Field** | 없음 | **게임 루프**(`FieldRuntime.ExecuteAsync`) · Gateway 링크마다 수신 루프와 50ms 송신 루프 · DB 레인 소비자 4개 (Admission 1, Content 1, Save 2) · 정리 서비스(1초) · 게임 로그 배경 루프(1초) · 하트비트 · 이상 신고 `Task.Run` | 없음 | Gateway가 부르는 `/internal/field/*` (join, leave, renew, transfer ...) |
| **NPCServer** | 없음 | 맡은 맵마다 `RunMapAsync` 태스크 하나(100ms `PeriodicTimer`) · 하트비트 | 없음 | `/metrics`, `/health`만 |
| **DBWorkerServer** | 없음 | 게임 로그 적재 · 랭킹 스냅샷 · 영수증 정리 배경 루프 · 하트비트 | 없음 | `/internal/*` 전부. 전역 한도 `DbRequestLimiter` (SQLite 8, 그 외 64) |
| **LoginServer / CharacterInfoServer** | 없음 | `ScalingWatcher` (증설 판단 배경 루프) · 대기열 SSE 응답이 요청 태스크 안에서 1초마다 Redis를 다시 읽음 | 없음 | 모든 HTTP API. 계정 단위 요청은 Redis 분산 락으로 직렬화 |

이 표에서 눈에 띄는 것은 **전용 스레드가 Gateway에만 있다**는 점이다. Field, NPCServer, DBWorker는 전부 `async`/`await`와 스레드 풀 위에 있다. 같은 저장소의 서버인데 모양이 다른 이유는 설계 문서가 직접 밝혀 두었다. `GatewayServer/ARCHITECTURE.md` 3절은 패킷 처리와 Redis 조회를 `async`/`await` 대신 명시적 전용 스레드와 블로킹 큐(`BlockingCollection`)로 구성한다고 밝히고, Field 링크·Pub/Sub 구독·종료 처리처럼 I/O 대기가 본업인 곳에는 `async`를 쓴다고 덧붙인다. 세션 순서를 지키고 세션 상태를 잠금 없이 두려면 **세션을 스레드에 고정하는 샤딩**이 가장 직접적이기 때문이다(24.3.2). 반대로 Field 같은 서버는 DB와 네트워크를 기다리는 시간이 대부분이라 스레드를 점유하지 않는 `async`가 맞다. 대가는 24.5.4와 24.6.1에서 본다.

### 24.2.4 원칙: 상태를 가진 쪽은 한 번에 하나의 실행만 만진다

이 저장소의 거의 모든 동시성 설계는 한 문장으로 요약된다. **가변 상태마다 "그것을 만지는 실행은 하나뿐"이 되도록 구조를 짜고, 그 하나의 실행에게 일을 넘기는 길을 정해 둔다.** 구현 수단이 몇 가지로 갈린다.

| 지키는 대상 | 직렬화 수단 | 일을 넘기는 길 | 코드 |
| --- | --- | --- | --- |
| Gateway 세션 하나의 상태 (유입 제한 버킷, 로그인 진행 표식) | 세션 ID 해시 샤딩. 같은 세션은 늘 같은 전용 스레드 | `PacketDispatcher.Enqueue` | `PacketDispatcher.cs` |
| Gateway 세션 횡단 상태 (정원, 계정 색인) | `lock` 하나 | 직접 호출 | `UserManager.cs` |
| Field 월드 (`FieldWorld`, `PlayerState`, `FieldNpc`) | 명령 큐 + 틱 한 번에 한 실행 | `QueueMove`, `OnLoopAsync` | `FieldRuntime.cs` |
| Field 입장 장부 | `lock` (HTTP 요청과 루프가 나눠 쓴다) | 직접 호출 | `AdmissionRegistry.cs` |
| NPC 맵 하나의 시뮬레이션 | 맵당 태스크 하나가 `await`로 이어지는 직선 흐름 | 없음(바깥이 건드리지 않는다) | `NpcLoop.cs` |
| 링크 송신 버퍼 | `SemaphoreSlim(1, 1)` | `SendAsync` | `FieldGameServer.cs`, `FieldGameConnectionManager.cs` |
| DB 요청의 순서 | 레인마다 소비자 수가 정한다 (1명이면 완전 직렬) | `DbOperationProcessor.EnqueueAsync` | `DbOperationProcessor.cs` |
| 계정 단위 HTTP 요청 | Redis 분산 락 | 요청 미들웨어 | `CheckAuthenticatedUser.cs` |

이 표의 "직렬화 수단" 열이 이 장의 뼈대다. **세션 단위는 샤딩, 월드 단위는 큐와 틱, 작은 공유 장부는 `lock`**이다. 세 가지를 섞어 쓰는 이유는 24.4에서 전수 조사 표로 확인한다.

### 24.2.5 12·13장과의 관계: "단일 스레드"가 아니라 "상호 배제된 직렬 실행"

12장과 13장은 같은 코드를 서로 다른 해상도로 설명했다. 이 절은 둘의 표현을 하나로 맞춘다. (두 장의 본문은 이 장이 고치지 않는다. 책을 마무리할 때 아래 표를 기준으로 맞춘다.)

| 위치 | 원문 | 정확한 뜻 | 이 책의 권장 표현 |
| --- | --- | --- | --- |
| 12장 서두(12.1) | "50ms마다, **한 스레드에서**, 정해진 순서로" | 한 번에 한 실행 | "50ms마다, **한 번에 하나씩**, 정해진 순서로" |
| 12장 12.2.6 | "**게임 루프 스레드**" | 루프 안 | "루프 안" 또는 "틱 안" |
| 12장 12.3.1의 "한 스레드인가?" 상자 | "한 번에 한 스레드만 돈다. 틱마다 다른 스레드일 수 있다" | 정확하다 | 그대로 둔다 |
| 13장 13.5.2 | "게임 루프 전용 스레드는 **없고**, 풀 스레드에서 `RunTick`이 직렬로 돈다" | 정확하다 | 그대로 둔다 |
| 코드 주석과 `docs/game-loop.md` | "게임 루프 스레드에서만 부른다", 절 제목 "단일 스레드와 커맨드 큐" | 루프 안 | 설명 수준의 차이다. 틀린 말은 아니나 "스레드"를 "루프 안"으로 읽는다 |

즉 **12장과 13장은 모순이 아니다.** 12장은 "무엇이 안전을 만드는가"(직렬성)를 가르치려고 "한 스레드"라는 그림을 썼고, 13장은 그 그림을 코드로 확인하다가 "전용 스레드는 없다"는 정밀한 사실을 덧붙였다. 이 장은 그 정밀한 사실을 세 가지 증거로 확정한다.

1. **코드.** `RunTick`을 부르는 곳은 `ExecuteAsync`의 `while` 하나뿐이다(운영 코드에서 `grep`으로 확인: 호출은 `FieldRuntime.cs:1305`, 정의는 `1313`). `await timer.WaitForNextTickAsync`가 한 번에 하나씩 틱을 건네므로 앞 `RunTick`이 끝나야 다음이 시작된다.
2. **실행.** 실제 `FieldRuntime.ExecuteAsync`를 띄워 루프 안에서 스레드 번호를 찍으면, 한가한 프로세스에서도 12틱이 스레드 3개를 오갔고(앞선 실행에서는 한 번호만 나온 적도 있다) 풀이 바빠지면 40틱에 18개 번호가 나왔다(24.7 실습 2). 같은 코드가 **여러 스레드를 거치지만 한 번에 하나만** 돈다.
3. **상호 배제 실험.** 생산자 스레드 8개가 명령 16만 개를 큐에 넣고 각 명령이 보호받지 않는 `int`를 하나 올리게 했더니, 루프 안에서 끝까지 정확히 160,000이 나왔고 동시 실행은 한 번도 감지되지 않았다. 같은 횟수를 큐 없이 스레드 8개가 직접 올린 쪽은 83,839, 106,480 같은 엉뚱한 값이 나왔다(24.7 실습 2). 이 차이가 곧 이 구조가 주는 보장이다.

**그렇다면 "전용 스레드"로 바꾸면 무엇이 달라지는가?** 직렬성은 그대로이고, 틱 시작이 풀의 사정에 덜 흔들리고(스레드 풀 기아에 면역), 스레드 정적 변수를 쓸 수 있고, CPU 선호도를 고정할 수 있다. 대가는 스레드 하나를 상시 점유하고, 맵마다 하나씩 필요해진다는 것이다. 24.6의 상용 서버 비교에서 다시 본다.

**어휘 규칙** (이후 모든 장에 적용한다).

- "단일 스레드"는 단독으로 쓰지 않는다. "한 번에 하나의 실행(직렬 실행)"이라고 쓴다.
- "루프 스레드"는 "루프 안"으로 쓴다. 실제 OS 스레드를 가리킬 때만 "풀 스레드"나 "전용 스레드"라고 쓴다.
- "스레드 안전하다"는 "여러 실행이 동시에 불러도 깨지지 않는다"는 뜻으로만 쓴다.

---


## 24.3 코드 따라가기

지도의 칸을 하나씩 코드로 채운다. Gateway에서 시작해(24.3.1~24.3.4) Field(24.3.5~24.3.10)를 지나 나머지 서버(24.3.11)로 간다. 본문에서 "실행 확인"이라고 적은 것은 집필 중 직접 돌려서 확인한 것이고, 그렇지 않은 서술은 코드를 읽고 도출한 것이다.

### 24.3.1 Gateway ①: 소켓 이벤트는 어느 스레드에서 도는가

Gateway는 ASP.NET Core가 아니라 SuperSocketLite2(NuGet 0.22.0)의 `AppServer`를 상속해 TCP를 직접 받는다. 이벤트 세 개를 자기 메서드에 연결한다.

```csharp
        NewSessionConnected += OnConnected;
        SessionClosed += OnClosed;
        NewRequestReceived += OnPacketReceived;
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:84-86`*

이 세 메서드가 어느 스레드에서 불리는지가 첫 질문이다. `GatewayServer/ARCHITECTURE.md`는 "SuperSocketLite IO 스레드"라고 적었다. 패키지가 `SuperSocketLite.xml`에 남긴 설명을 읽으면 조금 다르다(패키지 소스는 없고 이 XML 문서와 동작 관찰로 확인했다).

> `ProcessReceive`: "Called by the IOCP completion thread when a ReceiveAsync completes. Advances the PipeWriter and schedules the next receive; no AppSession call here."
>
> `ProcessPipeAsync`: "Continuously reads from the PipeReader and dispatches complete requests to the AppSession. Runs as an independent Task, decoupled from the IOCP completion thread."
>
> `OnNewSessionConnected`: "By default the handler runs on the thread pool, which means a fast client's first request can be delivered before it."
>
> — `~/.nuget/packages/supersocketlite2/0.22.0/lib/net10.0/SuperSocketLite.xml`

정리하면 이렇다. **IOCP 완료 스레드는 받은 바이트를 파이프에 쓰고 다음 수신을 거는 일만 한다.** 우리가 붙인 핸들러(`NewRequestReceived`)는 세션마다 도는 **파이프 읽기 태스크**, 곧 풀 위에서 불린다. 접속 이벤트(`NewSessionConnected`)는 기본값에서 **풀에 던져져** 따로 불린다. 실제로 그런지 Gateway의 `PacketReceiveFilter`와 `PacketDispatcher`를 그대로 붙인 서버를 띄워 확인했다(실습 3, 실행 확인).

```text
NewSessionConnected session=93f8 id= 11 pool=Y name=.NET TP Worker
NewRequestReceived  session=2aea id= 13 pool=Y name=.NET TP Worker
  샤드 처리         session=2aea id=  5 pool=N name=PacketDispatcher-1
SessionClosed       session=93f8 id= 15 pool=Y name=.NET TP Worker reason=ClientClosing
세션 2aea 의 수신 이벤트 6회가 실행된 스레드 id 수: 5      (풀 스레드 5개를 오가며 불렸다)
세션 93f8: 샤드가 처리한 순번 206개, 순서대로 도착 = True
```

- 접속 3건, 수신 218건, 해제 3건의 핸들러가 **전부 풀 스레드**에서 불렸다. IO 스레드가 아니다. `ARCHITECTURE.md`의 "IO 스레드"는 풀 스레드로 읽어야 한다(24.6의 불일치 목록에 올린다).
- **같은 세션의 수신 이벤트도 매번 다른 풀 스레드에서 불렸다**(한 세션에서 최대 5개). 세션이 어떤 스레드에 묶여 있다는 가정은 이 층에서는 성립하지 않는다. 그래서 Gateway는 이 층에서 바로 처리하지 않고 **자기 전용 스레드(샤드)로 넘긴다.**
- 한 세션이 보낸 순번 206개는 샤드에 **순서대로** 도착했다. 파이프 읽기 루프가 핸들러를 하나씩 차례로 부르기 때문으로 읽힌다(순서 보장의 구현은 패키지 소스가 없어 문서 설명에 기댄다. 위 관찰은 이 한 번의 실행 결과다).

이벤트 핸들러가 하는 일은 일부러 얇다. `OnPacketReceived`의 마지막 두 줄이 전부다.

```csharp
        packet.SessionId = session.SessionID;
        _dispatcher.Enqueue(packet);
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:228-229`*

세션 ID를 붙여 디스패처 큐에 넣고 바로 돌아온다. 봉인 해제(`TryOpen`)와 손교환 검사는 그 앞에 있지만 무겁지 않다. **풀 스레드에서는 오래 걸리는 일을 하지 않는다**는 것이 이 층의 규칙이다. 이 규칙을 어기면 어떤 일이 생기는지는 24.5에서 본다.

세션 객체 자체가 여러 스레드에서 만져지는 곳도 이 층이다. 송신은 샤드 스레드, Field 링크 수신 태스크, Redis 구독 콜백, 타이머가 모두 부르고, 수신 쪽 암호기는 풀 스레드 하나가 쓴다. `ClientSession`은 이를 두 장치로 감싼다.

```csharp
    public ClientLinkCipher Cipher
    {
        get => Volatile.Read(ref _cipher);
        set => Volatile.Write(ref _cipher, value);
    }

    // 암호문 순번과 실제 송신 큐 순서는 같아야 한다. Seal 안의 잠금만으로는 두 호출 사이의 추월을 막지 못한다.
    internal void SendFrame(byte[] data)
    {
        lock (_sendGate)
        {
            if (_closed) return;
            QueueFrame(Cipher is { } cipher ? cipher.Seal(data) : data);
        }
    }
```
*`GatewayServer/Networking/ClientSession.cs:26-40`*

- **25~26행** `Cipher`를 읽고 쓸 때 `Volatile`을 쓴다. 주석(16~22행)이 이유를 말한다. 쓰는 쪽은 수신 문맥 하나, 읽는 쪽은 여러 패킷 스레드라서, 손교환 직후의 첫 응답이 다른 스레드에 안 보이면 **그 한 통만 평문으로 나가** 클라이언트가 읽지 못한다.
- **32~35행** 암호문 순번을 매기는 일과 송신 큐에 넣는 일을 **같은 `lock` 안에서** 한다. 주석(29행)대로 `Seal` 안의 잠금만으로는 두 호출 사이의 추월을 막지 못한다. 이 불변식은 `GatewayLifecycleTests.ConcurrentResponsesKeepCipherAndQueueOrderIdentical`이 256개 병렬 송신으로 지킨다(`tests/UnitTests/GatewayLifecycleTests.cs:16`). 이 저장소에서 **동시성 자체를 겨냥한 몇 안 되는 단위 테스트**다.

### 24.3.2 Gateway ②: 샤드 스레드

풀 스레드가 넘긴 패킷을 받는 쪽이 `PacketDispatcher`다. 큐 N개와 전용 스레드 N개를 만들고, 패킷을 세션 ID의 해시로 한 큐에 보낸다.

```csharp
    public void Enqueue(NetworkPacket packet)
    {
        var sessionId = packet.SessionId;
        if (sessionId == null)
        {
            _logger.LogWarning("SessionId 없는 패킷을 버린다");
            return;
        }

        var queue = _queues[ShardOf(sessionId)];

        // 내부 패킷(해제 통지, 조회 결과)은 유실되면 상태 누수가 생기므로 제한하지 않는다.
        if (!packet.IsInternal && queue.Count >= _queueSoftLimit)
        {
            _logger.LogWarning("패킷 큐 포화 — 세션 {SessionId} 종료", sessionId);
            _connections.Close(sessionId);
            return;
        }

        queue.TryAdd(packet);
    }

    private int ShardOf(string sessionId)
        => (int)((uint)sessionId.GetHashCode() % (uint)_queues.Length);

    public void Start()
    {
        for (var i = 0; i < _threads.Length; i++)
        {
            var queue = _queues[i];
            _threads[i] = new Thread(() => Run(queue))
            {
                IsBackground = true,
                Name = $"PacketDispatcher-{i}",
            };
            _threads[i].Start();
        }
    }
```
*`GatewayServer/Networking/PacketDispatcher.cs:79-116`*

- **88행** `ShardOf(sessionId)`가 큐를 고르고(101~102행), **98행** `TryAdd`로 넣는다. `BlockingCollection`은 상한이 없는 큐(생성자에 크기를 주지 않았다, 60행)라 넣는 쪽은 절대 막히지 않는다. 풀 스레드를 붙잡지 않는다는 목적에 맞는다.
- **91~96행** 대신 **소프트 상한**을 둔다. 큐가 1만 건을 넘으면 그 세션을 끊고 패킷을 버린다. 내부 패킷(Redis 결과, 해제 통지)은 면제다. 유실되면 상태 정리가 새기 때문이다.
- **109~114행** 스레드마다 `Name = $"PacketDispatcher-{i}"`, `IsBackground = true`다. 이름이 있어 덤프와 로그에서 이 스레드를 알아볼 수 있다. 실험에서 실제로 이 이름이 찍혔다.
- **102행** `GetHashCode()`는 .NET에서 **프로세스마다 다른 값**을 낸다. 같은 프로세스 안에서는 일정하므로 "같은 세션은 늘 같은 샤드"는 성립하지만, **어느 샤드로 가는지는 실행마다 다르다.** 실험에서도 세션 3개가 한 번은 샤드 1·2·2에, 한 번은 0·0·3에 갈렸다. 세션이 적으면 한 샤드에 몰리는 일이 흔하다.

샤드 스레드의 본체 `Run`은 큐를 소비하며 패킷을 처리기에 건넨다.

```csharp
    private void Run(BlockingCollection<NetworkPacket> queue)
    {
        foreach (var packet in queue.GetConsumingEnumerable())
        {
            try
            {
                var id = PacketHeader.ReadId(packet.Data);
```
*`GatewayServer/Networking/PacketDispatcher.cs:130-136`*

```csharp
                // 유입 제한은 처리기 앞에서 본다. 여기서 버리면 Field 게임 루프와 DB까지 가는 비용이 아예 없다.
                if (!packet.IsInternal && !_rateLimiter.Allow(packet.SessionId, id))
                {
                    if (_rateLimiter.ShouldClose(packet.SessionId)) _connections.Close(packet.SessionId);
                    continue;
                }

                if (_handlers.TryGetValue(id, out var handler))
                {
                    handler(packet);
                    _metrics.PacketProcessed();
                    // 접속이 끊긴 세션의 버킷은 여기서 버린다. 처리기가 먼저 정리를 끝낸 뒤라야 안전하다.
                    if (id == (ushort)InternalPacketId.ClientDisconnected) _rateLimiter.Forget(packet.SessionId);
                }
```
*`GatewayServer/Networking/PacketDispatcher.cs:146-159`*

- **132행** `GetConsumingEnumerable()`은 큐가 비면 **스레드가 막혀서** 기다린다. 이 스레드는 일이 없을 때 잔다.
- **147행** 유입 제한을 처리기 **앞**에서 한다. 버린 패킷은 Field 루프나 DB까지 가는 비용이 없다. `SessionRateLimiter`가 세션 버킷을 만지는 쪽은 늘 그 세션의 샤드 스레드라서(`SessionRateLimiter.cs:21`의 주석) 버킷 안에는 잠금이 없고, 세션을 등록하고 해제하는 바깥 사전만 `ConcurrentDictionary`다(`SessionRateLimiter.cs:26`).
- **155행** 처리기 호출은 **동기**다. 처리기가 끝나야 다음 패킷을 꺼낸다. 그래서 **샤드 스레드에서 오래 걸리는 일을 하면 같은 샤드의 모든 세션이 같이 멈춘다.** 이 약점은 24.5에서 실제 코드로 짚는다.
- **167~172행**(위 인용 밖) 처리 중 예외가 나면 그 세션을 끊는다. 스레드는 죽지 않는다. 전용 스레드에서 예외를 삼키지 않고 터뜨리면 프로세스가 죽기 때문이다.

세션 단위가 아니라 **세션을 가로지르는 상태**는 샤드 스레드 여럿이 동시에 만진다. 이쪽은 직렬화 수단이 다르다. 정원과 계정 색인을 한꺼번에 갱신해야 하므로 `lock` 하나다.

```csharp
    public GatewayErrorCode Add(string sessionId, long accountId, long characterId, string nickName, int worldId, int channelId, int mapId, string accountOwnerToken)
    {
        lock (_gate)
        {
            if (_usersBySession.ContainsKey(sessionId)) return GatewayErrorCode.DuplicateSession;
            if (_sessionByAccount.ContainsKey(accountId)) return GatewayErrorCode.AccountAlreadyConnected;
            if (_usersBySession.Count >= _maxUsers) return GatewayErrorCode.ServerFull;
            _usersBySession.Add(sessionId, new ConnectedUser(accountId, characterId, nickName, worldId, channelId, mapId, accountOwnerToken));
            _sessionByAccount.Add(accountId, sessionId);
            return GatewayErrorCode.None;
        }
    }
```
*`GatewayServer/Handlers/UserManager.cs:18-29`*

검사(중복 세션, 중복 계정, 정원)와 등록이 **한 `lock` 안에서** 끝난다. 검사와 등록을 나누면 두 샤드 스레드가 동시에 같은 계정으로 들어올 수 있다. `ConcurrentDictionary` 두 개로는 이 불변식(두 색인이 항상 짝)을 지킬 수 없어서 일반 `Dictionary` 두 개를 `lock` 하나로 감쌌다.

반대로 키가 세션인 사전은 `ConcurrentDictionary`로 충분하다.

```csharp
    // 접속 시각. 종료 로그의 "얼마나 있었나"를 여기서 뺀다. 세션마다 하나라 세션 종료 때 지운다.
    private readonly ConcurrentDictionary<string, long> _loginAtUnixMs = new();

    // 토큰 조회가 진행 중인 세션. 응답 전 재요청으로 Redis 큐가 불어나는 것을 막는다.
    // 서로 다른 세션이 다른 샤드 스레드에서 동시에 만지므로 ConcurrentDictionary를 쓴다.
    private readonly ConcurrentDictionary<string, byte> _pendingLogins = new();
```
*`GatewayServer/Handlers/LoginHandler.cs:31-36`*

주석이 이유를 적었다. 한 세션의 항목은 늘 한 샤드가 만지지만, **사전 자체**는 다른 세션을 맡은 다른 샤드 스레드들이 동시에 만진다. 사전의 내부 구조가 깨지지 않게 하는 것이 `ConcurrentDictionary`의 몫이고, 항목의 의미(같은 세션 두 번 로그인 막기)는 `TryAdd`가 원자적으로 판정한다(`LoginHandler.cs:74`).

### 24.3.3 Gateway ③: Redis 처리기와 입장 워커

샤드 스레드는 느린 일을 하지 않는 대신 **전용 스레드에 넘기고 결과를 내부 패킷으로 되돌려 받는다.** 10장에서 흐름을 봤으니 여기서는 스레드의 모양만 본다. 먼저 Redis 처리기다.

```csharp
    private void Run()
    {
        foreach (var request in _queue.GetConsumingEnumerable())
        {
            // 어떤 경우에도 요청 1건당 결과 1건을 회신한다.
            // 회신 누락 = 클라이언트 무응답 + 진행 중 로그인 표식 누수.
            TokenLookupResult result;
            try
            {
                result = new TokenLookupResult(request.SessionId, request.AccountId,
                    _tokenStore.Consume(request.AccountId, request.EnterFieldToken));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Redis 처리 중 예외 Account={AccountId}", request.AccountId);
                result = new TokenLookupResult(request.SessionId, request.AccountId,
                    new TicketConsumeResult(null, string.Empty, true, false));
            }

            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.TokenLookupResult, request.SessionId, result));
        }
    }
```
*`GatewayServer/Redis/RedisProcessor.cs:80-101`*

- 스레드는 `RedisThreadCount`개(기본 설정 2)이고 **큐 하나를 함께 소비한다.** `BlockingCollection`의 다중 소비자 안전성에 기댄다. 요청끼리 독립이고 결과는 다시 세션 샤드로 가서 직렬화되므로 순서가 필요 없다.
- **86~97행** "요청 1건에 결과 1건"을 반드시 지킨다. 예외가 나면 `StoreError`를 담은 결과를 만들어 돌려준다. 회신이 빠지면 클라이언트는 응답이 없고 `_pendingLogins` 표식이 새기 때문이다.
- **99행** 결과는 `Enqueue`로 디스패처에 들어간다. **스레드 사이의 대화는 전부 큐 삽입**이다.

입장 워커(`FieldAdmission-0..1`)는 같은 모양이다. 큐 하나를 스레드 두 개가 소비한다.

```csharp
        _commands = new BlockingCollection<FieldAdmissionCommand>(Math.Max(1, _options.FieldAdmissionQueueCapacity));
        // traceparent는 HttpClient 기본 계측이 실어 보낸다. 별도 핸들러가 필요 없다.
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.FieldAdmissionTimeoutSeconds, 1, 30)),
        };
        _workers = new Thread[Math.Max(1, _options.FieldAdmissionWorkerCount)];
        for (var i = 0; i < _workers.Length; i++)
        {
            _workers[i] = new Thread(Run) { IsBackground = true, Name = $"FieldAdmission-{i}" };
            _workers[i].Start();
        }
        _renewTimer = new Timer(_ => RenewOnce(), null,
            TimeSpan.FromSeconds(Math.Max(1, _options.FieldRenewIntervalSeconds)),
            TimeSpan.FromSeconds(Math.Max(1, _options.FieldRenewIntervalSeconds)));
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:99-113`*

- **99행** 큐 크기가 `FieldAdmissionQueueCapacity`(1만)로 **상한이 있는** `BlockingCollection`이고, 넣을 때 `TryAdd`를 쓴다(195행). 가득 차면 즉시 실패해 입장을 거절한다. 샤드 큐와 달리 여기는 상한이 곧 정책이다.
- **105~110행** 워커를 `FieldAdmissionWorkerCount`(기본 설정 2)개 만든다. 이 스레드들은 `_http.Send`(동기 HTTP)로 Field를 부른다(`FieldAdmissionProcessor.cs:704`). `async`로 쓰지 않은 이유를 10장은 "단순하고 동시 입장 수가 자연히 제한되기 때문"이라고 적었다. 대가는 느린 Field 하나가 워커를 모두 붙잡을 수 있다는 것이다.
- **111~113행** 같은 객체가 **타이머**도 하나 소유한다. 다음 절의 주제다.

> **주의할 가정.** `FieldAdmissionCommand`의 doc 주석(`FieldAdmissionProcessor.cs:22`)은 "한 세션의 일들은 들어온 순서대로 처리된다"고 쓴다. 그런데 워커가 둘이고 큐는 하나다. Join을 꺼낸 워커가 Field를 부르는 동안 같은 세션의 Leave를 다른 워커가 꺼낼 수 있다. 주석이 보증하지 못하는 순서다. 영향은 24.5.2에서 본다.

### 24.3.4 Gateway ④: 타이머 콜백, 호스티드 서비스, 그리고 다른 스레드의 개입

전용 스레드와 샤드 말고도 Gateway에는 **정해진 스레드가 없는** 실행들이 있다. 가장 헷갈리는 것이 타이머 콜백이다.

```csharp
    /// <summary>
    /// 타이머 콜백은 이전 실행이 끝나기를 기다리지 않는다. Field 응답이 주기(5초)보다 늦으면 갱신이 겹쳐
    /// 같은 입장을 두 번 정리할 수 있으므로, 앞의 실행이 남아 있으면 이번 주기는 건너뛴다.
    /// </summary>
    private void RenewOnce()
    {
        if (Interlocked.Exchange(ref _renewing, 1) == 1) return;
        try { RenewActive(); MaintainDetached(); }
        finally { Volatile.Write(ref _renewing, 0); }
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:116-125`*

`System.Threading.Timer`는 앞 콜백이 안 끝나도 다음 주기에 콜백을 또 부른다. Field 응답이 느려 5초 안에 끝나지 않으면 **갱신이 겹쳐** 같은 입장을 두 번 정리할 수 있다. 그래서 `Interlocked.Exchange`로 "진행 중" 표식을 걸어 **겹친 호출은 건너뛴다.** 락 없는 try-lock이다. 이 콜백은 풀 스레드에서 돌면서 `_http.Send`로 **스레드를 막는다**(`FieldAdmissionProcessor.cs:803`). 풀의 스레드를 블로킹 호출로 점유하는 것은 일반적으로는 피할 일이다. 5초에 한 번, Field(맵·채널) 수만큼의 요청이라 이 저장소는 감당할 수 있다고 본 것으로 읽힌다.

미인증 세션을 5초마다 훑는 타이머(`AuthTimeoutMonitor`)는 콜백 전체를 `try`/`catch`로 감싼다. `Timer` 콜백의 처리되지 않은 예외는 프로세스를 죽이기 때문이다(`AuthTimeoutMonitor.cs:46~66`, 주석 64행).

**다른 스레드가 같은 상태를 노리는 대표 사례가 강제 종료(Kick)다.** 운영 명령은 Redis Pub/Sub 콜백 스레드에서 오고, 같은 계정의 세션은 그 시각에 샤드 스레드에서 접속이 끊길 수도 있다. 둘은 같은 `_active` 사전에서 같은 항목을 빼려 한다.

```csharp
    public void Disconnected(string sessionId)
    {
        if (_pending.TryRemove(sessionId, out var pending)) { EnqueueLeave(pending); return; }
        if (!_active.TryRemove(sessionId, out var command)) return;
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:213-216`*

```csharp
    public bool BeginLeave(string sessionId)
    {
        if (!_active.TryRemove(sessionId, out var command)) return false;
        return EnqueueLeave(command);
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:281-285`*

샤드 스레드의 `Disconnected`(215~216행)와 운영 쪽의 `BeginLeave`(283행)가 모두 `_active.TryRemove`를 먼저 부른다. `ConcurrentDictionary.TryRemove`는 **하나만 성공한다.** 성공한 쪽만 `EnqueueLeave`를 하므로 반납이 두 번 일어나지 않는다. 락 대신 **원자적 소유권 이전을 중재자로 쓴 설계**다. 이 패턴(`TryRemove`가 true인 쪽만 정리한다)은 `RenewRouteGroup`(`FieldAdmissionProcessor.cs:812`)과 `CloseChannel`(`:171`)에도 반복된다.

마지막으로 호스티드 서비스다. 등록한 순서가 곧 시작 순서이고, 멈추는 순서는 거꾸로다.

```csharp
    builder.Services.AddHostedService<GatewayNetworkServer>();
    builder.Services.AddHostedService(services => services.GetRequiredService<FieldGameConnectionManager>());
    builder.Services.AddHostedService<OpsSubscriber>();
    builder.Services.AddHostedService<ChatSubscriber>();
    builder.Services.AddHostedService<PartySubscriber>();
    builder.Services.AddHostedService(services => services.GetRequiredService<GameLogClient>());
    // 마지막에 등록해야 가장 먼저 멈춘다 — 네트워크와 작업 스레드가 아직 살아 있을 때 반납해야 하기 때문이다.
    builder.Services.AddServiceDrainHandler(host => host.GetRequiredService<GatewayDrainService>().DrainAsync);
```
*`GatewayServer/Program.cs:163-170`*

`GatewayNetworkServer`는 시작할 때 샤드 스레드, Redis 스레드, 인증 타이머를 켜고 네트워크를 **마지막에** 연다(소비자가 준비된 뒤에 생산자를 연다). 종료는 거꾸로다. 가장 늦게 등록한 종료 핸들러(167행)가 **가장 먼저** 멈추고, 그때 아직 살아 있는 스레드들로 접속자의 저장·반납을 마친다. 종료 순서는 25장과 33장에서 자세히 다룬다.

Gateway의 `async`가 샤드 스레드와 닿는 곳은 **링크 전달**(`ForwardMoveAsync`)이다. 샤드 스레드가 시작하지만 기다리지 않는다.

```csharp
    private void Handle(NetworkPacket packet)
    {
        var user = _users.Find(packet.SessionId);
        if (user is null || !_admissions.IsActive(packet.SessionId, out var admissionId)) return;
        var input = MemoryPackSerializer.Deserialize<MoveInput>(packet.Data);
        if (input is null || input.DirectionX is < -1 or > 1 || input.DirectionY is < -1 or > 1) return;
        _field.ForwardMoveAsync(packet.SessionId, admissionId, input, CancellationToken.None)
            .Observe(logger, "move input forwarding");
    }
```
*`GatewayServer/Handlers/MoveInputHandler.cs:17-25`*

`ForwardMoveAsync`는 첫 `await`까지는 샤드 스레드에서 동기로 달리고, `SemaphoreSlim.WaitAsync`로 줄을 서서 쓰기 완료를 기다리는 동안 샤드 스레드를 돌려준다. 결과는 `Observe`가 로그로만 남긴다(`ObservedTaskExtensions`, 24.3.11). 이동 입력은 "보내고 잊는" 일이고, 응답이 없으며, 실패해도 다음 입력이 곧 온다. 반대로 순서는 지켜져야 하는데, 같은 세션의 입력이 `SemaphoreSlim`의 대기 순서로 링크에 쓰이는 것에 기댄다(대기자가 줄 선 순서대로 깨어나는 것으로 알려져 있지만 이 장에서 확인하지 않았고, `SemaphoreSlim`의 문서화된 보증도 아니다. 이 저장소에는 이 순서를 검사하는 테스트도 없다. 24.6에서 못 확인한 것으로 올린다).

```mermaid
sequenceDiagram
  autonumber
  participant P as 풀 스레드<br/>(수신 이벤트)
  participant S as 샤드 스레드<br/>(PacketDispatcher-n)
  participant L as 링크 쓰기<br/>(SemaphoreSlim)
  participant F as Field 링크
  P->>S: Enqueue(패킷)
  Note over S: MoveInputHandler.Handle<br/>동기 검사 후 Forward 시작
  S->>L: WaitAsync (줄 서기)
  Note over S: 기다리지 않고 다음 패킷으로
  L->>F: WriteAsync (풀 스레드에서 이어짐)
  Note over F: Field 수신 루프(풀)가 읽는다
```

---


### 24.3.5 Field ①: 호스트 구성과 실행 문맥

Field는 Gateway와 반대로 전용 스레드를 하나도 만들지 않는다. 대신 호스트에 **배경 서비스**를 여럿 등록한다.

```csharp
    builder.Services.AddSingleton<FieldRuntime>();
    builder.Services.AddSingleton<DbOperationProcessor>();
    builder.Services.AddHostedService(services => services.GetRequiredService<GameLogClient>());
    builder.Services.AddHostedService(services => services.GetRequiredService<DbOperationProcessor>());
    builder.Services.AddHostedService(services => services.GetRequiredService<FieldRuntime>());
    builder.Services.AddHostedService<AdmissionCleanupService>();
    builder.Services.AddHostedService<FieldGameServer>();
    // 마지막에 등록해야 가장 먼저 멈춘다 — 게임 루프와 DB 큐가 아직 살아 있을 때 저장해야 하기 때문이다.
    builder.Services.AddServiceDrainHandler(
        host => host.GetRequiredService<FieldRuntime>().DrainAsync,
        // Gateway가 renew 응답으로 이 Field의 이탈을 알아차릴 틈을 준다(FieldRenewIntervalSeconds보다 짧게).
        readinessGrace: TimeSpan.FromMilliseconds(500));
```
*`FieldServer/Program.cs:108-119`*

등록한 서비스는 모두 `BackgroundService`라서 `ExecuteAsync`가 풀 위의 긴 `Task` 하나가 된다. 하나씩 무엇을 하는지 정리하면 이 프로세스의 실행 문맥 지도가 거의 끝난다.

| 서비스 | 실행 문맥 | 하는 일 | 겹침 방지 |
| --- | --- | --- | --- |
| `GameLogClient` | `ExecuteAsync` 루프 (1초 `PeriodicTimer`) | 게임 로그를 묶어 DBWorker로 | `Channel` `SingleReader` |
| `DbOperationProcessor` | 레인마다 `ConsumeAsync` 태스크 | DB 요청 순서 지키기 | 레인의 소비자 수 |
| **`FieldRuntime`** | `ExecuteAsync` 루프 (50ms `PeriodicTimer`) | **게임 루프** | `await` 하나, 틱이 겹치지 않음 |
| `AdmissionCleanupService` | `ExecuteAsync` 루프 (1초 `PeriodicTimer`) | 만료 입장 정리 요청 | 같은 `await` 루프 |
| `FieldGameServer` | `AcceptTcpClientAsync` 루프 + Gateway 링크마다 태스크 | 링크 수신·송신 | 링크 안의 `await` 흐름과 송신 `SemaphoreSlim` |
| (`ServiceHeartbeat`) | `ExecuteAsync` 루프 (`Lifetime / 3`) | 등록소에 자기 주소 갱신 | 같은 `await` 루프 |

![Field 프로세스 안의 실행 문맥과 상태의 경계](../images/ch24-field-contexts.svg)

그리고 이 서비스들과 별개로 **HTTP 요청이 들어온다.** Gateway는 입장, 퇴장, 갱신, 맵 전이를 `/internal/field/*`로 부른다. Kestrel이 요청마다 풀 스레드에서 엔드포인트 람다를 호출한다.

```csharp
    app.MapPost("/internal/field/join", async (HttpRequest request, FieldJoinRequest join, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request)) return Results.Unauthorized();
        if (!IsValid(join)) return Results.BadRequest();
        return Results.Ok(await runtime.JoinAsync(join, token));
    });
```
*`FieldServer/Program.cs:130-135`*

엔드포인트 람다는 `async`이고 `runtime.JoinAsync`를 `await`한다. 요청 처리에는 루프가 낄 자리가 없다. 요청 스레드가 월드를 건드리면 안 되므로, 월드로 가는 일은 모두 `JoinAsync` 안에서 `OnLoopAsync`로 루프에 위임된다(24.3.8). 반대로 **루프를 거치지 않는** 요청도 있다.

```csharp
    app.MapPost("/internal/field/renew", (HttpRequest request, FieldRenewRequest renew, AdmissionRegistry registry) =>
    {
        if (!Authorized(request)) return Results.Unauthorized();
        if (!IsGuid(renew.GatewayInstanceId) || renew.AdmissionIds.Count > 200
            || renew.AdmissionIds.Distinct().Count() != renew.AdmissionIds.Count || renew.AdmissionIds.Any(id => !IsGuid(id)))
            return Results.BadRequest();
        return Results.Ok(registry.Renew(renew.GatewayInstanceId, renew.AdmissionIds));
    });
```
*`FieldServer/Program.cs:171-178`*

`renew`는 동기 엔드포인트다. 요청 스레드가 `AdmissionRegistry.Renew`를 **직접** 부른다(147~165행에서 `lock (_gate)`로 감싼다). 갱신은 5초마다 모든 접속자에 대해 오는데, 이것을 루프에 위임하면 접속자가 많을 때 갱신이 틱 예산을 먹는다. 월드는 건드리지 않고 장부만 갱신하므로 루프에 위임하지 않아도 된다는 판단이다. 이 장부가 **루프와 HTTP 스레드가 나눠 쓰는 유일한 가변 상태**이고, 그래서 `lock`이 필요하다(13.5.4.1이 이미 짚었다).

### 24.3.6 Field ②: 게임 루프

게임 루프 본체는 이미 12·13장에서 읽었다. 이 장의 관점은 **"이 코드는 어느 스레드에서 도는가"** 하나다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        // 카탈로그는 배경에서 읽는다. 아직 못 읽었어도 이동·전투 tick은 그대로 돈다.
        LoadCatalogsAsync(token).Observe(_logger, "catalog load");
        using var timer = new PeriodicTimer(TickPeriod);
        _runtimeCancellationToken = token;
        while (await timer.WaitForNextTickAsync(token))
        {
            RunTick(_time.GetTimestamp());
        }
    }
```
*`FieldServer/World/FieldRuntime.cs:1297-1307`*

`ExecuteAsync`의 첫 줄 실행은 호스트가 시작할 때 그 스레드에서 이루어지고(`BackgroundService.StartAsync`가 `ExecuteAsync`를 첫 `await`까지 동기로 실행한다), `WaitForNextTickAsync`에서 중단된 뒤에는 **풀의 아무 스레드**가 이어 간다. 그리고 `RunTick`은 동기 메서드라서 한 번 시작하면 끝까지 달려 같은 `Task` 안의 다음 `await`에 닿는다. 틱끼리 겹치지 않는 이유는 `while` 한 곳에서만 `RunTick`을 부르기 때문이다.

틱 안에서는 명령 큐 비우기가 가장 먼저다.

```csharp
    internal void RunTick(long tickStart)
    {
        // 밀린 정도는 "직전 틱 시작부터 이번 틱 시작까지 - 주기"로 잰다.
        // PeriodicTimer는 놓친 틱을 쌓아 두지 않으므로 절대 예정 시각을 따로 유지하면 한 번 밀린 뒤 영원히 어긋난다.
        var delay = _previousTickStart == 0 ? TimeSpan.Zero : _time.GetElapsedTime(_previousTickStart, tickStart) - TickPeriod;
        _previousTickStart = tickStart;
        // 헬스체크가 루프 밖에서 읽는다. 루프가 멈추면 이 값이 늙는 것이 곧 장애 신호다.
        Interlocked.Exchange(ref _lastTickAt, tickStart);
        _metrics.RecordCharacters(_world.Players.Count);

        var processedCommands = 0;
        while (_commands.TryDequeue(out var command)) { RunCommand(command); processedCommands++; }
        _world.Tick(_time.GetTimestamp());
```
*`FieldServer/World/FieldRuntime.cs:1313-1326`*

- **1320행** 마지막 틱 시작 시각을 `Interlocked.Exchange`로 쓴다. 읽는 쪽은 `SinceLastTick`(75~82행)의 `Interlocked.Read`다. 헬스체크가 부르는 스레드는 루프가 아니기 때문에, **루프가 쓰고 루프 밖이 읽는 단일 숫자**는 `Interlocked`/`Volatile`로 건넨다. 같은 패턴이 1335행의 `_tick` 증가, 그리고 지표 값(접속자 수) `RecordCharacters`(1322행; `FieldMetrics.cs`의 `Volatile.Write`)에 있다. 큐 깊이는 이 방식을 버리고 지표를 읽는 순간 `ConcurrentQueue.Count`를 센다(26장).
- **1325행** `while (_commands.TryDequeue(...))`. 명령 실행은 이 한 줄이다.
- **1326행** 명령을 다 비운 뒤 월드를 갱신한다. 명령 안에서 `await`를 하면 안 되는 이유가 이것이다. `await`는 틱을 빠져나가기 때문이다.

실제로 이 코드를 돌려서 루프 안에서 어느 스레드가 돌았는지 찍었다(실습 2, 실행 확인). 임시 콘솔 프로그램이 실제 `FieldRuntime`을 만들고 `StartAsync`로 띄운 뒤, 리플렉션으로 `internal EnqueueLoopCommand`를 호출해 **루프 안에서 실행되는 람다**를 넣었다.

```text
루프 명령 # 0..# 3: id=  4 pool=Y name=.NET TP Worker
루프 명령 # 4..# 7: id=  5 pool=Y name=.NET TP Worker
루프 명령 # 8      : id=  4 pool=Y name=.NET TP Worker
루프 명령 # 9..#11: id=  8 pool=Y name=.NET TP Worker
서로 다른 (스레드 id/풀 여부) 조합 수: 3 / 12회              (한가한 프로세스에서도 바뀌었다)
[풀이 바쁠 때] 40틱에서 RunTick 이 돈 서로 다른 스레드 수=18, 직전 틱과 스레드가 달라진 횟수=37
[큐 경유] 생산자 8개 x 20000 = 160000, counter=160000, 동시 실행 감지=0, 명령을 실행한 스레드 수=1
[직접 증가] 같은 횟수 160000, counter=106480
```

(위 출력은 한 번의 실행 기록이다. 숫자는 실행마다 다르지만 모양은 같다. 12장 12.3.1의 실험에서 "5번만 나왔다"는 것은 이 중 가장 한가한 경우다.)

- 한가한 프로세스에서도 12틱이 스레드 3개를 오갔다. 풀 스레드를 16개 태스크로 계속 돌리자 **40틱 중 37번이 직전 틱과 다른 스레드**였고 모두 18개 스레드가 쓰였다. 루프는 "전용 스레드"가 아니다.
- 그런데 보호받지 않는 `int`를 16만 번 올린 **큐 경유 쪽은 정확히 160,000**이다. 이번 실행에서는 명령이 모두 한 스레드에서 실행됐지만(큐를 비우는 `while`이 끊기지 않고 이어졌기 때문으로 보인다) 이 숫자가 증거는 아니다. 증거는 카운터 값과 동시 실행 감지 카운터가 0이라는 것이다. 비교 대상으로 같은 횟수를 스레드 8개가 큐 없이 직접 올린 쪽은 106,480으로 **3분의 1이 사라졌다**(다른 실행에서는 83,839로 절반 가까이 사라졌다).
- 이 두 줄이 "상호 배제된 직렬 실행"의 실증이다. 스레드가 바뀌어도 **한 번에 하나**라는 성질은 변하지 않는다.

### 24.3.7 Field ③: 루프로 들어오는 두 개의 문

바깥 실행이 월드에 닿는 문은 둘이다. 이미 13.5.1에서 읽었으므로 모양만 다시 본다.

```csharp
    public void QueueMove(string gatewayInstanceId, string sessionId, string admissionId, long routeEpoch, MoveInput input)
    {
        if (_commands.Count >= MaxPendingCommands) { ReportRejected("command"); return; }
        var timestamp = _time.GetTimestamp();
        _commands.Enqueue(() =>
        {
            if (!_world.TryGet(admissionId, out var player) || player.Admission.GatewayInstanceId != gatewayInstanceId
                || player.Admission.SessionId != sessionId || player.RouteEpoch != routeEpoch) return;
            _world.ApplyMove(admissionId, input, timestamp);
        });
    }
```
*`FieldServer/World/FieldRuntime.cs:121-131`*

```csharp
    // 외부 요청은 모두 이 길로 들어온다. 저장 완료 같은 내부 콜백은 여기를 거치지 않으므로 상한과 무관하게 항상 처리된다.
    private Task<T> OnLoopAsync<T>(Func<T> operation, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_commands.Count >= MaxPendingCommands)
        {
            ReportRejected("command");
            completion.SetException(new InvalidOperationException("Field command queue is full."));
            return completion.Task;
        }
        _commands.Enqueue(() => { try { completion.SetResult(operation()); } catch (Exception exception) { completion.SetException(exception); } });
        return completion.Task.WaitAsync(token);
    }
```
*`FieldServer/World/FieldRuntime.cs:1407-1419`*

아래 그림은 이 두 문을 **시간 축**에서 본 것이다. 여러 문맥에서 온 명령이 틱 사이에 큐에 쌓이고, 틱이 오면 한꺼번에 비워진다(8초 반복).

![명령이 큐에 쌓였다가 틱에서 한 줄로 실행되는 애니메이션](../images/ch24-command-queue.svg)

첫째 문(`QueueMove`)은 **답이 필요 없는** 명령용이다. 람다를 넣고 곧바로 돌아온다. 둘째 문(`OnLoopAsync`)은 **답이 필요한** 명령용이다. `TaskCompletionSource`로 결과를 돌려준다. 둘 다 `_commands`라는 `ConcurrentQueue<Action>`으로 들어가고, 상한 8,192를 지키며, 루프가 틱마다 비운다. 이 큐의 상한과 배압은 26장에서 다룬다.

중요한 구분이 하나 더 있다. **내부 콜백은 상한 검사 없이** 큐에 직접 넣는다(`PersistAsync`, 1362행·1365행의 `_commands.Enqueue`). 바깥 요청이 폭주해도 저장 완료 같은 내부 처리는 막히지 않게 하려는 구분이다.

실제로 누가 어느 문으로 들어오는지 한 표에 모았다. "호출 문맥"이 24.2.3 지도의 어느 칸에서 오는지를 찾아 보면 된다.

| 호출 문맥 | 부르는 메서드 | 들어오는 문 | 비고 |
| --- | --- | --- | --- |
| 링크 수신 루프 (이동) | `QueueMove` | `_commands` 직접 | 답 없음, 상한 초과 시 조용히 거절 |
| 링크 수신 루프 (그 외 클라이언트 패킷) | `QueueClientPacketAsync` → `OnLoopAsync` | `_commands` + TCS | `Observe`로 fire-and-forget |
| HTTP 요청 (`join`, `leave`, `resume`, `handover`, `refresh`, `party`, `teleport`, `transfer/*`) | `FieldRuntime`의 공개 메서드 | `OnLoopAsync` | 요청 스레드는 결과를 기다리지 않고 `await` |
| HTTP 요청 (`renew`) | `AdmissionRegistry.Renew` | **루프를 거치지 않음** | `lock` |
| 링크 송신 루프 (50ms) | `TakeOutboundAsync` | `OnLoopAsync` | 루프 왕복 한 번에 전이 요청과 패킷을 모두 가져간다 |
| `AdmissionCleanupService` (1초) | `CleanExpiredAsync` | `OnLoopAsync` | 만료 입장 추출 |
| DB 레인 완료 뒤 `await` | `CompleteSave`, 보상 반영 등 | `_commands.Enqueue` 직접 또는 `OnLoopAsync` | 내부 콜백은 상한 검사 없음 |
| 배경 `Task.Run` (이상 신고) | 없음 | 없음 | 루프 안에서 시작하고 결과를 기다리지 않는다. 월드를 만지지 않는다 |

### 24.3.8 Field ④: `await` 이후의 재진입

"상태는 루프 안에서만 만진다"는 규칙은 `await`를 만나면 시험대에 오른다. 루프 안에서는 `await`를 못 하므로, **여러 단계로 된 일은 루프 안을 여러 번 드나든다.** 입장이 대표적이다.

```csharp
    public async Task<FieldJoinResponse> JoinAsync(FieldJoinRequest request, CancellationToken token)
    {
        // 종료 중인 Field는 새 손님을 받지 않는다. Gateway는 Full을 다른 Field로 옮길 근거로 쓴다.
        if (_drain.IsDraining)
            return new FieldJoinResponse { Result = (int)FieldAdmissionResult.Full, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
        var existing = await OnLoopAsync(() => _registry.TryGetJoin(request, out var response) ? response : null, token);
        if (existing is not null) return existing;
        var owner = PlayerState.OwnerIdOf(request.AdmissionId);
        var acquired = await _dbWorker.AcquireAsync(request, owner, token);
        if (acquired.Result != 0 || acquired.Data is null) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
        var response = await OnLoopAsync(() => _registry.Join(request, acquired.Data), token);
        if (response.Result != 0)
        {
            await _dbWorker.ReleaseAsync(new PlayerSave(request.WorldId, request.CharacterId, owner, acquired.Data.OwnerEpoch, acquired.Data.StateVersion, acquired.Data.MapId, acquired.Data.PositionX, acquired.Data.PositionY, acquired.Data.Hp, acquired.Data.DeadAtUnixMs), token);
            return response;
        }

        // 입장 직후 레벨·경험치·골드와 합산된 능력치를 한 번 알려 준다. 클라이언트는 이 값으로 상태창을 채운다.
        await OnLoopAsync(() =>
        {
            if (_world.TryGet(request.AdmissionId, out var player)) QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            return 0;
        }, token);
        return response;
    }
```
*`FieldServer/World/FieldRuntime.cs:84-108`*

이 메서드는 Kestrel 요청 스레드에서 시작해 **루프 안을 세 번** 지나고 DB를 한 번 부른다.

1. **89행** `OnLoopAsync`로 "이미 같은 입장이 있는가"를 묻는다. 있으면 그 응답을 돌려주고 끝난다(멱등).
2. **92행** 루프 밖에서 DB(`AcquireAsync`)를 부른다. 이 `await` 동안 루프는 계속 돈다.
3. **94행** 다시 `OnLoopAsync`로 `_registry.Join`을 부른다. 등록이 여기서 일어난다.
4. **102~106행** 세 번째 루프 진입에서 진행 상태를 알려 주는 패킷을 큐에 넣는다.

1번과 3번 사이에는 아무 보호가 없다. 이 사이에 **같은 `AdmissionId`의 두 번째 `JoinAsync`**가 들어올 수 있다(Gateway가 시간 초과 뒤 재시도하는 경우). 두 요청이 모두 1번을 "없음"으로 통과해 DB를 부르고, 3번에서 먼저 도착한 쪽이 등록하고 나중 쪽은 이미 있는 항목을 만난다. 이때를 위해 `AdmissionRegistry.Join`이 **같은 요청의 반복은 성공으로, 다른 요청은 거절로** 답하도록 짜여 있다.

```csharp
    public FieldJoinResponse Join(FieldJoinRequest request, RuntimeData runtime)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(request.AdmissionId, out var existing))
            {
                return SameRequest(existing.Request, request)
                    ? CreateResponse(FieldAdmissionResult.None, request)
                    : CreateResponse(FieldAdmissionResult.InvalidRequest, request);
            }
```
*`FieldServer/AdmissionRegistry.cs:51-60`*

`lock` 안의 검사와 등록이 한 덩어리라 두 번째 `Join`이 첫 번째와 겹치지 않는다. 이 구조는 `await`를 건너면 "검사한 사실이 이미 낡았다"는 일반 원칙을 코드로 보여 준다. **루프 안에서 한 검사의 결과는 루프를 나갔다 들어오면 다시 확인한다.** `AttackNpcAsync`가 같은 `OnLoopAsync` 안에서 검사와 변경을 끝내고, 보상 반영 때 `current != player`를 다시 비교하는 이유(13.5.3)도 같다.

그림으로 보면 `await` 앞뒤의 스레드는 이렇다. 루프 안(앰버)과 루프 밖(회색)이 번갈아 나오고, **루프 안의 구간은 늘 풀 스레드 하나가 맡지만 같은 스레드라는 보장은 없다.**

![await 전후로 실행 문맥이 어떻게 바뀌는가: 수신 연속 실행, 루프 안, DB 레인 소비자, 다시 루프 안](../images/ch24-await-hop.svg)

같은 이야기를 시퀀스로 쓰면 다음과 같다. 참여자는 스레드가 아니라 **문맥**이다.

```mermaid
sequenceDiagram
  autonumber
  participant H as HTTP 요청<br/>(Kestrel 풀 스레드)
  participant Q as _commands
  participant L as 루프 안<br/>(RunTick, 풀 스레드)
  participant D as DB Admission 레인<br/>(소비자 1)
  H->>Q: OnLoopAsync(TryGetJoin)
  Q->>L: 다음 틱에서 실행
  L-->>H: 결과 (풀에서 이어짐)
  H->>D: AcquireAsync (큐에 넣고 await)
  Note over H,L: 이 사이 루프는 계속 돈다<br/>다른 Join · Leave · 정리가 끼어들 수 있다
  D-->>H: RuntimeData
  H->>Q: OnLoopAsync(registry.Join)
  Q->>L: 다음 틱에서 실행
  L-->>H: FieldJoinResponse
```

세 번의 루프 왕복은 각각 다음 틱의 큐 비우기를 기다리므로 왕복마다 최대 50ms가 더해진다. 입장이 빠르지 않은 이유의 하나이지만, 이 장의 목적상 중요한 것은 그 시간이 아니라 **각 왕복 사이가 열려 있다**는 사실이다.

### 24.3.9 Field ⑤: 링크 수신 루프와 송신 루프

Gateway 하나가 Field 하나에 TCP 링크를 연결하면, Field는 그 링크에 **태스크 둘**을 단다. 수신과 송신이다.

```csharp
                using var snapshotCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var snapshotTask = SendOutboundAsync(session, snapshotCancellation);
                // 송신이 실패하면 같은 토큰으로 수신도 멈춰 링크가 닫힌다 — 핑만 받고 침묵하는 링크로 두지 않는다.
                await ReceiveInputsAsync(session, snapshotCancellation.Token);
                snapshotCancellation.Cancel();
                await IgnoreCancellationAsync(snapshotTask);
```
*`FieldServer/Networking/FieldGameServer.cs:60-65`*

`SendOutboundAsync`(61행)를 먼저 시작해 두고, 같은 흐름에서 `ReceiveInputsAsync`(63행)를 `await`한다. 수신이 끝나면(링크가 닫히면) 송신 취소 토큰을 취소한다. 반대 방향도 이어져 있다. 송신 루프는 `CancellationTokenSource` 자체를 받아서 실패하면 그 토큰을 취소하고, 수신 루프가 같은 토큰으로 멈춰 링크가 닫힌다(24.5.3).

**수신 루프**는 `while` 하나가 프레임을 읽고 곧바로 큐로 넘긴다.

```csharp
            if (packetId == (ushort)InternalFieldPacketId.ForwardMoveInput)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardMoveInput>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 큐에 넣고 바로 다음 패킷을 읽는다. 여기서 기다리면 한 맵의 입력 처리량이
                // 게임 루프 주기(초당 20건)에 묶인다(docs/performance-baseline.md 4.1).
                _runtime.QueueMove(session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId, forwarded.RouteEpoch, forwarded.Input);
                continue;
            }
            if (packetId == (ushort)InternalFieldPacketId.ForwardClientPacket)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardClientPacket>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 전투·장비 요청은 DB 왕복이 섞여 있어 더더욱 수신 루프를 붙잡아서는 안 된다.
                HandleClientPacketAsync(session, forwarded, token).Observe(_logger, "field client packet");
                continue;
            }
```
*`FieldServer/Networking/FieldGameServer.cs:97-113`*

- 이동 입력은 `QueueMove`에 넣고 **바로 다음 프레임을 읽으러 간다**(103행). 한 링크의 이동 입력은 TCP로 온 순서 그대로 큐에 들어간다. 이 루프 하나가 링크의 유일한 읽는 쪽이기 때문이다.
- 클라이언트 패킷은 `HandleClientPacketAsync(...).Observe(...)`로 **기다리지 않고** 시작한다(111행). 한 링크의 클라이언트 패킷 여럿이 동시에 진행 중일 수 있다. 첫 `OnLoopAsync`에서 큐에 들어가는 순서는 도착 순서와 같지만(`QueueClientPacketAsync`가 첫 줄에서 곧바로 `OnLoopAsync`를 부른다, 137행), 그 뒤의 `await` 이후 단계는 서로 겹친다. 그래서 공격 두 개가 동시에 진행되는 일이 생기고, 24.3.8의 원칙(루프 안에서 검사와 변경을 한 번에 끝낸다)이 그것을 지킨다.

**송신 루프**는 50ms 주기 `PeriodicTimer`로 큐를 비운다.

```csharp
    private async Task SendOutboundAsync(LinkSession session, CancellationTokenSource linkCancellation)
    {
        var token = linkCancellation.Token;
        try
        {
            using var timer = new PeriodicTimer(FieldWorld.TickPeriod);
            while (await timer.WaitForNextTickAsync(token))
            {
                var outbound = await _runtime.TakeOutboundAsync(session.GatewayInstanceId, token);
                foreach (var transfer in outbound.Transfers)
                    await session.SendAsync(transfer, InternalFieldPacketId.FieldTransferRequest, token);
                foreach (var routed in outbound.Packets)
                    await session.SendForwardAsync(routed, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            // 송신이 멈추면 Gateway는 아무것도 못 받는다. 링크를 닫아 Gateway가 다시 연결하게 한다.
            _logger.LogWarning(exception, "Field game link send loop failed; closing the link. Gateway={GatewayInstanceId}", session.GatewayInstanceId);
            linkCancellation.Cancel();
        }
    }
```
*`FieldServer/Networking/FieldGameServer.cs:137-159`*

- 루프 왕복은 **링크마다 50ms에 한 번**이다(145행 `TakeOutboundAsync` → `OnLoopAsync`). 앞서 전이 요청, 공개 패킷, 스냅샷을 차례로 `await`했을 때는 한 주기에 루프 왕복이 세 번이었다는 이력이 `TakeOutboundAsync`의 주석에 있다(`FieldRuntime.cs:1006~1011`).
- 송신은 `LinkSession.SendAsync`/`SendForwardAsync`가 `SemaphoreSlim(1, 1)`을 쥔 채 한 버퍼를 되쓴다.

```csharp
    private sealed class LinkSession(Stream stream, string gatewayInstanceId)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        // 링크마다 하나씩 두고 계속 되쓴다. 송신은 자물쇠가, 수신은 루프 하나가 순서를 보장한다.
        private readonly PacketFrameBuffer _send = new();
        public PacketFrameBuffer Receive { get; } = new();
        public Stream Stream { get; } = stream;
        public string GatewayInstanceId { get; private set; } = gatewayInstanceId;
        public void Attach(string instanceId) => GatewayInstanceId = instanceId;
        public async Task SendAsync<T>(T message, InternalFieldPacketId id, CancellationToken token) where T : PacketBase
        {
            // 직렬화를 자물쇠 안에서 한다. 버퍼가 하나뿐이라 만드는 동안 남이 끼어들면 안 된다.
            await _sendLock.WaitAsync(token);
            try { await Stream.WriteAsync(_send.Write(message, (ushort)id), token); } finally { _sendLock.Release(); }
        }
```
*`FieldServer/Networking/FieldGameServer.cs:164-178`*

링크 송신 버퍼가 하나뿐이라(`_send`) 만드는 동안 남이 끼어들면 안 된다. 이 `SemaphoreSlim`은 **세 호출 경로**(핑 응답, 전이 요청, 공개 패킷)가 한 버퍼를 나눠 쓰게 하는 상호 배제다. Gateway 쪽 `Link`도 같은 모양이다(`FieldGameConnectionManager.cs:252~275`).

한 번의 이동 입력이 거치는 문맥을 처음부터 끝까지 따라가면, 이 장의 지도가 한 줄로 이어진다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant GP as Gateway 풀 스레드<br/>(수신 이벤트)
  participant GS as Gateway 샤드<br/>(전용 스레드)
  participant FR as Field 수신 루프<br/>(풀 태스크)
  participant FL as Field 루프 안<br/>(RunTick)
  participant FS as Field 송신 루프<br/>(50ms 풀 태스크)
  participant GR as Gateway 링크 수신<br/>(풀 태스크)
  C->>GP: MoveInput 프레임
  GP->>GS: Enqueue (샤드 큐)
  GS->>FR: ForwardMoveAsync (링크 쓰기)
  FR->>FL: QueueMove (_commands)
  Note over FL: 다음 틱: ApplyMove 후 FieldWorld.Tick
  FL->>FL: PublishVision (패킷을 _publicPackets에 적재)
  FS->>FL: TakeOutboundAsync (OnLoopAsync, 50ms마다)
  FL-->>FS: 패킷 묶음
  FS->>GR: SendForwardAsync (링크 쓰기)
  GR->>C: connections.Send (세션 lock 안에서 봉인 후 송신)
```

문맥 **여섯 곳**을 거친다(풀 → 전용 샤드 → 풀 → 루프 안 → 풀 → 풀). 그 가운데 **상태를 만지는 곳은 샤드 스레드(세션 단위)와 루프 안(월드)뿐**이고, 나머지는 큐와 버퍼 사이에서 바이트를 나른다.

### 24.3.10 Field ⑥: DB 레인 소비자

DB는 `DbOperationProcessor`가 **레인 세 개**로 나눈다. 레인은 `Channel<Func<CancellationToken, Task>>` 하나와 그것을 읽는 소비자 태스크들이다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _metrics.SetDbQueueDepthProvider(DbQueueDepths);
        var consumers = new List<Task> { ConsumeAsync(_admission.Reader, stoppingToken), ConsumeAsync(_content.Reader, stoppingToken) };
        for (var worker = 0; worker < _options.SaveWorkers; worker++) consumers.Add(ConsumeAsync(_save.Reader, stoppingToken));
        await Task.WhenAll(consumers);
    }

    // 각 작업의 예외는 EnqueueAsync가 TaskCompletionSource로 호출자에게 돌린다. 소비자 하나가 죽어 레인 전체가 멈추지 않는다.
    private async Task ConsumeAsync(ChannelReader<Func<CancellationToken, Task>> reader, CancellationToken token)
    {
        await foreach (var operation in reader.ReadAllAsync(token))
        {
            try { await operation(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogError(exception, "Field DB operation consumer failed."); }
        }
    }
```
*`FieldServer/Infrastructure/DbOperationProcessor.cs:80-97`*

- 소비자는 Admission 레인 1명, Content 레인 1명, Save 레인 `SaveWorkers`명(기본 2)이다. **소비자가 1명인 레인은 완전한 직렬**이고(앞 작업이 `await`로 끝나야 다음을 꺼낸다), 2명인 Save 레인은 동시에 둘이 달릴 수 있다. 같은 캐릭터의 저장끼리 겹치지 않게 하는 것은 레인이 아니라 `_savesInFlight`다(13.4.3).
- `ReadAllAsync`/`await foreach`는 큐가 비면 **스레드를 막지 않고** 중단한다. Gateway의 `GetConsumingEnumerable`과 같은 역할이지만 스레드 한 개를 상시 점유하지 않는다. 이 차이가 전용 스레드 모델과 `async` 모델의 핵심 차이다.
- **89~96행** 작업의 예외는 `EnqueueAsync`가 호출자에게 돌리므로(88행 주석) 소비자는 죽지 않는다.

호출자가 DB 응답을 기다리는 길은 이렇다.

```csharp
    private async Task<T> EnqueueAsync<T>(DbLane lane, Func<CancellationToken, Task<T>> operation, T overloaded, CancellationToken token)
    {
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
        {
            _metrics.DbQueueRejected(lane);
            return overloaded;
        }
        return await completion.Task.WaitAsync(token);
    }
```
*`FieldServer/Infrastructure/DbOperationProcessor.cs:99-118`*

- **103~111행** `Activity.Current`를 큐 바깥에서 **붙잡아** 소비자 쪽에서 되살린다. `Activity.Current`는 `AsyncLocal`이라 `await` 사이로는 따라오지만, **큐에 넣고 다른 `Task`가 실행하는 길은 건너지 못한다.** 호출자의 실행 흐름이 큐에서 끊기기 때문이다. 이 코드가 없으면 DBWorker 호출이 새 추적으로 시작해 입장 요청이 Gateway부터 이어지지 않는다. "스레드가 바뀌어도 `await` 흐름은 이어진다, 큐를 건너면 끊긴다"는 구분의 좋은 예다.
- **104행** `TaskCompletionSource`에 `RunContinuationsAsynchronously`를 준다. 소비자가 `TrySetResult`를 부르는 순간 호출자의 `await` 뒤 코드가 **소비자 스레드 위에서 이어지면** 소비자가 그 코드가 끝나기를 기다리게 된다(24.2.1의 실험 결과). 옵션이 레인을 보호한다.
- **105~116행** `TryWrite`가 실패하면(레인이 가득 참) 즉시 `Overloaded`를 돌려준다. `BoundedChannelFullMode.Wait`(138행)는 `WriteAsync`에서만 의미가 있고 `TryWrite`는 가득 차면 `false`다. 결과는 **기다리지 않는 거절**이다. 큐 상한(64/256/128)과 배압은 26장에서 다룬다.

### 24.3.11 NPCServer, DBWorker, LoginServer, 공용 라이브러리

**NPCServer**는 맡은 맵마다 `RunMapAsync` 태스크를 만든다.

```csharp
        await Task.WhenAll(maps.Select(mapId => RunMapAsync(mapId, owner, token)));
```
*`NPCServer/Simulation/NpcLoop.cs:62-62`*

맵 하나의 NPC 상태는 **그 맵의 태스크 한 흐름만** 만진다.

```csharp
    private async Task SimulateAsync(int mapId, string owner, long epoch, List<NpcState> npcs, CancellationToken token)
    {
        using var timer = new PeriodicTimer(LoopPeriod);
        // 저장·lease 갱신 주기는 "몇 시에 했는가"라 벽시계로 잡는다.
        var nextSave = time.GetUtcNow().AddSeconds(5);
        var previousStart = 0L;
        while (await timer.WaitForNextTickAsync(token))
        {
            // 밀린 정도는 "직전 시작부터 이번 시작까지 - 주기"로 잰다. 음수는 밀린 것이 아니므로 0으로 본다.
            var start = time.GetTimestamp();
            var delay = previousStart == 0 ? TimeSpan.Zero : time.GetElapsedTime(previousStart, start) - LoopPeriod;
            previousStart = start;
            metrics.LoopDelay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero);

            foreach (var npc in npcs) npc.Tick();
            if (time.GetUtcNow() < nextSave) continue;

            nextSave = time.GetUtcNow().AddSeconds(5);
            foreach (var group in npcs.Chunk(16))
            {
                var saved = await db.Save(mapId, owner, epoch, group.Select(npc => npc.Save()).ToList(), token);
                if (saved.Result != 0 || saved.Data is null) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC state save failed. Map={MapId} Result={Result}", mapId, saved.Result); return; }
                foreach (var state in saved.Data.Npcs) npcs.First(npc => npc.Data.NpcId == state.NpcId).Saved(state);
            }
            var renewed = await db.Renew(mapId, owner, epoch, token);
            if (renewed.Result != 0) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC lease renew failed. Map={MapId} Result={Result}", mapId, renewed.Result); return; }
        }
    }
```
*`NPCServer/Simulation/NpcLoop.cs:110-137`*

`await timer.WaitForNextTickAsync`와 저장 `await`(130행)가 **같은 `async` 메서드의 직선 흐름 안에 있다.** 저장 응답을 기다리는 동안에도 같은 태스크가 이 NPC들을 이어서 갖고 있고 다른 코드가 끼어들 곳이 없다. Field의 루프처럼 큐와 TCS가 필요 없는 이유다. 대신 바깥(헬스체크, 지표)이 맵 상태를 읽어야 하므로 그 부분만 `Lock`으로 감싼다.

```csharp
    // 맵 하나의 상태가 바뀌면 프로세스 전체 상태를 다시 정한다. 맵마다 다른 스레드가 부른다.
    private void SetStatus(int mapId, NpcLoopStatus status)
    {
        lock (_statusGate)
        {
            _mapStatus[mapId] = status;
            Status = _mapStatus.Values.Contains(NpcLoopStatus.Running) ? NpcLoopStatus.Running
                : _mapStatus.Values.Contains(NpcLoopStatus.Standby) ? NpcLoopStatus.Standby
                : NpcLoopStatus.Faulted;
        }
    }
```
*`NPCServer/Simulation/NpcLoop.cs:144-154`*

`SetStatus`는 맵마다 다른 태스크가 부르고 프로세스 전체 상태를 다시 계산한다(주석 144행). 맵 N개의 상태를 한 값으로 합치는 작은 구역이 `Lock`이다.

**DBWorkerServer**에는 전용 스레드가 없다. 모든 요청이 Kestrel 요청 처리로 들어오고, 전체 동시 요청 수를 `DbRequestLimiter`가 제한한다.

```csharp
public sealed class DbRequestLimiter(int capacity)
{
    private readonly SemaphoreSlim _slots = new(capacity, capacity);

    public bool TryEnter(out IDisposable lease)
    {
        if (!_slots.Wait(0))
        {
            lease = EmptyLease.Instance;
            return false;
        }

        lease = new Lease(_slots);
        return true;
    }

    private sealed class Lease(SemaphoreSlim slots) : IDisposable
    {
        private SemaphoreSlim? _slots = slots;

        public void Dispose() => Interlocked.Exchange(ref _slots, null)?.Release();
    }
```
*`DBWorkerServer/DbRequestLimiter.cs:3-24`*

`Wait(0)`은 **기다리지 않는** 시도다. 슬롯이 없으면 즉시 `false`이고 미들웨어가 503(`Overloaded`)을 돌려준다(`DBWorkerServer/Program.cs:127~133`). 요청 수를 한 곳에서 세므로 `SemaphoreSlim`이면 충분하다. `Lease.Dispose`의 `Interlocked.Exchange`는 **두 번 해제해도 슬롯이 늘어나지 않게** 하는 장치다. DB 연결 풀 크기와 이 한도(64)의 관계, 그리고 SQLite일 때 쓰기를 직렬화하는 `DatabaseWriteGate`(`SharedPersistence/DatabaseWriteGate.cs:5`, `SemaphoreSlim(1, 1)`)는 30장 DB 계층에서 다룬다.

**LoginServer**는 계정 단위 요청 직렬화를 프로세스 안의 락이 아니라 **Redis 락**으로 한다. 서버가 여러 대일 수 있기 때문이다.

```csharp
        var lockOwner = Guid.NewGuid().ToString("N");
        if (!await _redis.TryAcquireRequestLockAsync(accountId, lockOwner))
        {
            await WriteError(context, ErrorCode.AuthTokenFailSetNx);
            _logger.LogError("[CheckAuthenticatedUser] ErrorCode: {ErrorCode}", ErrorCode.AuthTokenFailSetNx);
            return;
        }

        try
        {
            await _next(context);
        }
        finally
        {
            await _redis.ReleaseRequestLockAsync(accountId, lockOwner);
        }
```
*`LoginServer/Api/Middleware/CheckAuthenticatedUser.cs:100-115`*

잠금을 못 잡으면 **기다리지 않고 오류를 돌려준다**(101행). 같은 계정의 요청 둘이 동시에 오면 하나가 거절되는 모양이다. 응답이 분 단위로 열려 있는 대기열 SSE만 이 락을 지나지 않는다(94~98행). 이 락은 프로세스 경계를 넘는 "상호 배제"의 사례이고, 27장 단일 writer와 같은 뿌리를 갖는다. LoginServer의 나머지 동시성 도구는 24.4의 표에 있다.

**공용 라이브러리**는 이 장에서 "배경으로 돌고 실패가 사라지지 않게 하는" 도구들을 제공한다. 기다리지 않는 `Task`에 붙이는 `Observe`가 대표적이다.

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

`Task`를 `await`하지 않고 버리면 예외가 **아무도 모르게 사라진다.** `Observe`는 버려진 `Task`를 다른 `async` 메서드가 `await`해 두고, 실패하면 로그에 남긴다. 이 저장소에서 기다리지 않는 `Task`는 11곳이 `Observe`를 단다(링크 전달, 이상 신고, 카탈로그 적재, 맵 전이 등 `grep -rn "\.Observe("`로 확인한 수). 취소(`OperationCanceledException`)는 정상 종료로 간주해 무시한다. 25장이 이 도구의 설계를 자세히 다룬다.

---


## 24.4 경계를 넘는 길과 동시성 도구 전수 조사

"상태는 한 번에 하나의 실행만 만진다"는 원칙은 **경계가 어디인지**를 알아야 쓸모가 있다. 경계를 넘는 길은 여덟 가지이고, 넘기는 것의 모양에 따라 맞는 도구가 다르다.

### 24.4.1 경계를 넘는 길 여덟 가지

| # | 넘는 것 | 길 | 이 저장소의 예 |
| --- | --- | --- | --- |
| 1 | 할 일 (답 불필요) | 큐에 람다·메시지 삽입 | `QueueMove`, `PacketDispatcher.Enqueue`, `GameLogClient.Enqueue` |
| 2 | 할 일 (답 필요) | 큐 삽입 + `TaskCompletionSource` | `OnLoopAsync`, `DbOperationProcessor.EnqueueAsync` |
| 3 | 비동기 결과 | 콜백이 직접 상태를 만지지 않고 **큐에 되돌려 삽입** | `PersistAsync`의 `_commands.Enqueue`, Redis 처리기의 `Enqueue(내부 패킷)` |
| 4 | 읽기 전용 사본 | 불변 `record`·바이트 사본 | `PlayerSave`, `FieldAdmissionCommand`, `ConnectedUser`, 직렬화한 패킷 |
| 5 | 통째로 바뀌는 표 | 참조 하나를 `volatile`/`Volatile`로 교체 | `FieldRouteTable._routes`, 카탈로그 |
| 6 | 숫자 하나 | `Interlocked`/`Volatile` | `_lastTickAt`, `_dropped`, `_routeEpoch` |
| 7 | 서로 짝인 여러 필드 | `lock` 구역 | `UserManager`, `AdmissionRegistry` |
| 8 | 누가 처리할지 | 원자적 소유권 이전 (`TryRemove`, `TryAdd`, `TryUpdate`) | `_active.TryRemove`, `_pendingLogins.TryAdd` |

여기에 **프로세스 경계**를 넘는 길(Redis 락, DB의 `OwnerEpoch`와 `StateVersion`)이 더 있지만 그것은 27·28장의 몫이다. 이 장은 한 프로세스 안을 다룬다.

어떤 값을 건너편으로 보내야 할 때 고르는 순서는 이렇게 정리된다.

```mermaid
flowchart TD
  S["다른 실행이 이 값을 읽거나 써야 한다"] --> A{"무엇을 넘기는가?"}
  A -->|"해야 할 일"| B["큐에 넣는다<br/>답이 필요하면 TCS로 받는다"]
  A -->|"결과가 나중에 나온다"| C["콜백에서 직접 만지지 않고<br/>큐로 되돌려 보낸다"]
  A -->|"읽기만 시킨다"| D{"통째로 바꿀 수 있나?"}
  A -->|"숫자 하나"| E["Interlocked / Volatile"]
  A -->|"여러 필드가 짝이다"| F["lock 구역을 작게"]
  A -->|"누가 정리할지 가려야 한다"| G["TryRemove · TryAdd 같은<br/>원자적 소유권 이전"]
  D -->|"예"| H["불변 사본 또는<br/>참조 교체"]
  D -->|"아니오"| F
```

### 24.4.2 동시성 도구 사용처 전수 조사

모든 서버 프로젝트와 공용 라이브러리의 운영 코드(`tests/`, `TestClient`, `LoadBot` 제외)에서 도구별로 `grep`해 사용처를 모았다. 아래 명령은 이 표의 근거다. 그대로 돌리면 같은 목록이 나온다(2026-10-22, 저장소 `main` 기준).

```bash
# 저장소 루트에서. 운영 코드만 대상으로 한다.
grep -rnE "\block\s*\(" --include=*.cs . | grep -vE "/(obj|bin)/|^./tests/|TestClient|\.local-data|LoadBot"
grep -rnE "SemaphoreSlim|ConcurrentDictionary<|ConcurrentQueue<|BlockingCollection<|Channel\.Create(Bounded|Unbounded)|Interlocked\.|Volatile\.(Read|Write)|\bvolatile\b|Lazy<|TaskCompletionSource<|PeriodicTimer\(|new Timer\(|new Thread\(|Task\.Run" --include=*.cs . | grep -vE "/(obj|bin)/|^./tests/|TestClient|\.local-data|LoadBot"
```

(`.local-data/`는 `.gitignore`에 올라 있는 로컬 작업 폴더라서 제외했다. 주석(`//`)에만 나오는 단어는 센 뒤 제외했다.)

**집계.** `lock` 21곳(파일 6개), `SemaphoreSlim` 4개, `ConcurrentDictionary` 필드 14개, `ConcurrentQueue` 3개, `BlockingCollection` 3개, `Channel` 생성 지점 3곳(DB 레인 3개와 게임 로그 2개, 채널은 모두 5개), `Interlocked` 호출 24곳(파일 6개), `Volatile.Read/Write` 22곳(파일 7개), `volatile` 필드 5개, `Lazy` 1개, `TaskCompletionSource` 2곳, `PeriodicTimer` 12곳, `System.Threading.Timer` 2곳, `new Thread` 3곳, `Task.Run` 1곳이다.

평가 열은 "정당"(없으면 실제 결함), "정당, 단 ..."(조건이 붙음), "의문"(필요한 이유를 코드에서 찾지 못함)으로 읽는다.

#### 표 A. 상호 배제: `lock`, `SemaphoreSlim`, `Lazy`, 분산 락

| 위치 | 도구 | 지키는 것 | 누가 동시에 오는가 | 평가 |
| --- | --- | --- | --- | --- |
| `GatewayServer/Handlers/UserManager.cs:20,33,44,54` | `lock (_gate)` | 세션 색인·계정 색인·정원 (짝으로 갱신) | 샤드 스레드 여럿, 갱신 타이머, 구독 콜백 | 정당. 읽기(`Find`)도 `lock` 안이다 |
| `GatewayServer/Networking/ClientSession.cs:32,43` | `lock (_sendGate)` | 암호문 순번 = 송신 큐 순서, 닫힘 표식 | 샤드, Redis 콜백, 타이머 | 정당. 테스트가 있다 |
| `SharedProtocol/ClientLinkSecurity.cs:137,157` | `Lock _sendLock`, `_receiveLock` | AES-GCM nonce 카운터와 암호화 | 송신 여러 쪽 / 수신 한 쪽 | 정당. .NET 9의 `System.Threading.Lock` |
| `FieldServer/AdmissionRegistry.cs:39,53,89,107,128,149,169,185` | `lock (_gate)` | 입장 장부 세 사전 | 루프 안, **HTTP 요청 스레드**(`Renew`, `Count`) | 정당. 락 안에서 `_world.TryAdd`를 부르므로(`Join`, 78행) 월드를 만지는 호출자는 루프 안뿐이라는 규약에 기댄다 |
| `NPCServer/Simulation/NpcLoop.cs:141,147,158` | `Lock _statusGate` | 맵별 상태·NPC 수를 한 값으로 합치기 | 맵 태스크들, 헬스체크 | 정당 |
| `LoginServer/Infrastructure/Redis/OpsRedisStore.cs:49,80` | `lock (_cacheGate)` | 점검 상태 캐시 값과 시각의 짝 | HTTP 요청들 | 정당. 락 안에서 `await`하지 않는다(`await`는 락 밖, 52행) |
| `FieldServer/Networking/FieldGameServer.cs:166` | `SemaphoreSlim(1, 1)` | 링크 송신 버퍼 하나 | 핑 응답, 전이 요청, 공개 패킷 | 정당 |
| `GatewayServer/Field/FieldGameConnectionManager.cs:254` | `SemaphoreSlim(1, 1)` | 링크 송신 버퍼 하나 (Gateway 쪽) | 샤드 스레드들의 `Forward*Async`, 핑 | 정당 |
| `DBWorkerServer/DbRequestLimiter.cs:5` | `SemaphoreSlim(capacity)` | 전체 동시 DB 요청 수 한도 | 모든 요청 | 정당. 기다리지 않고 거절한다 |
| `SharedPersistence/DatabaseWriteGate.cs:5` | `SemaphoreSlim(1, 1)` | SQLite 쓰기 하나씩 | DB 쓰기 전부 (SQLite일 때만) | 정당. 개발 구성용 |
| `SharedWorld/MapCatalog.cs:17` | `Lazy<MapSet>` (`ExecutionAndPublication`) | 맵 파일을 프로세스당 한 번만 읽기 | 첫 접근 스레드들 | 정당. 첫 접근이 루프 안이면 파일 읽기가 틱에 얹힌다 |
| `LoginServer/Api/Middleware/CheckAuthenticatedUser.cs:100~114` | Redis `SET NX` 요청 락 | 계정 단위 HTTP 요청 (서버 여러 대) | 같은 계정의 요청들 | 정당. 못 잡으면 기다리지 않고 거절 |

#### 표 B. 스레드 사이 전달: 큐와 `TaskCompletionSource`

| 위치 | 도구 | 상한 / 가득 차면 | 넣는 쪽 → 꺼내는 쪽 | 평가 |
| --- | --- | --- | --- | --- |
| `FieldServer/World/FieldRuntime.cs:41` | `ConcurrentQueue<Action> _commands` | 8,192 / 즉시 거절 | 링크 수신, HTTP, 정리 서비스, 송신 루프, DB 콜백 → **루프** | 정당. Field의 메일박스 |
| `FieldRuntime.cs:42` | `ConcurrentQueue _transferRequests` | 256 / 전이 거절 | 루프 안 → 루프 안(`TakeOutboundAsync`) | **의문.** 넣는 곳(240, 1333행)과 꺼내는 곳(1021행)이 모두 루프 안이다 |
| `FieldRuntime.cs:43` | `ConcurrentQueue _publicPackets` | 16,384 / 버림 | 루프 안(`QueuePublic`, 1497행) → 루프 안(`TakePublicPackets`, 1038행) | **의문.** 위와 같다 |
| `GatewayServer/Networking/PacketDispatcher.cs:23` | `BlockingCollection[]` (샤드마다 하나) | 없음 / 소프트 1만 | 수신 풀 스레드, Redis 스레드, 입장 워커 → **샤드 스레드** | 정당 |
| `GatewayServer/Redis/RedisProcessor.cs:29` | `BlockingCollection` | 없음 / — | 샤드 스레드 → Redis 스레드 2개 | 정당 |
| `GatewayServer/Handlers/FieldAdmissionProcessor.cs:49` | `BlockingCollection` | 1만 / 입장 거절 | 샤드, 갱신 타이머, 종료 경로 → 입장 워커 2개 | 정당 |
| `FieldServer/Infrastructure/DbOperationProcessor.cs:15~17` | `Channel` × 3 | 64 / 256 / 128, `TryWrite` 실패 시 `Overloaded` | 루프, 요청 스레드, 배경 태스크 → 레인 소비자 | 정당 |
| `SharedObservability/GameLogClient.cs:34` | `Channel` | 4,096 / 새 줄 버림 | 게임 루프 포함 어디서나 → 배경 루프 1개 | 정당. `SingleReader` |
| `DBWorkerServer/GameLogWriter.cs:31` | `Channel` | 8,192 / 새 줄 버림 | 요청 스레드들 → 배경 루프 1개 | 정당. `SingleReader` |
| `FieldRuntime.cs:1410`, `DbOperationProcessor.cs:104` | `TaskCompletionSource` (`RunContinuationsAsynchronously`) | — | 소비자 → 호출자 | 정당. 옵션이 소비자를 호출자 코드로부터 보호한다 |

#### 표 C. 공유 컬렉션: `ConcurrentDictionary`

| 위치 | 이 사전이 담는 것 | 누가 동시에 만지는가 | 평가 |
| --- | --- | --- | --- |
| `GatewayServer/Handlers/LoginHandler.cs:32,36` | 접속 시각 / 로그인 진행 표식 | 다른 세션을 맡은 샤드 스레드들 | 정당 |
| `GatewayServer/Handlers/FieldAdmissionProcessor.cs:62,63,65,67` | `_pending`, `_active`, `_detached`, `_transferring` | 샤드, 입장 워커, 갱신 타이머, Redis 콜백(Kick), 링크 수신 태스크(전이), 종료 경로 | 정당. 가장 많은 문맥이 만지는 상태다. `TryRemove`/`TryUpdate`로 중재한다 |
| `GatewayServer/Networking/ClientConnectionRegistry.cs:18` | 살아 있는 세션 | 풀 스레드(접속·해제), 샤드, 타이머, 구독 콜백 | 정당. 단 접속·해제 이벤트가 **순서 없이** 불려 유령 항목이 생긴다(24.5.1) |
| `GatewayServer/Networking/SessionRateLimiter.cs:26` | 세션별 버킷 | 세션을 맡은 샤드(버킷 사용), 다른 샤드(정리) | 정당 |
| `GatewayServer/Field/FieldGameConnectionManager.cs:33` | `(맵, 채널)` → 링크 | 링크 태스크(쓰기), 샤드(읽기), 헬스체크 | 정당 |
| `LoginServer/Infrastructure/Discovery/ScalingWatcher.cs:33,34` | 월드별 증설 판단 | 배경 루프(쓰기), 운영 API(읽기) | 정당 |
| `CharacterInfoServer/CharacterInfoService.cs:10` | 캐릭터 목록 캐시의 세대 번호 | HTTP 요청들 | 정당하나 **항목이 지워지지 않는다**(24.6) |
| `DBWorkerServer/SqlIdentifierQuoter.cs:27,28` | SQL 문 변환 결과·정규식 캐시 | 요청 스레드들 | 정당. 키가 SQL 문 수라서 성장이 유한하다 |

#### 표 D. 원자 변수와 가시성: `Interlocked`, `Volatile`, `volatile`

| 위치 | 변수 | 쓰는 쪽 → 읽는 쪽 | 평가 |
| --- | --- | --- | --- |
| `FieldRuntime.cs:66,69,79,1055,1061,1320,1335,1427` | `_droppedQueueItems`, `_rejectedQueueItems`, `_lastTickAt`, `_tick` | 루프·호출자 스레드 → 헬스체크, 지표 | 정당. `_rejectedQueueItems`는 `OnLoopAsync`를 **부른 쪽**(루프 밖)이 올린다 |
| `FieldServer/Infrastructure/FieldMetrics.cs:76,97~99,132,133` | 접속 수, 큐 깊이 | 루프 → 지표 수집 스레드 | 정당. 지표 수집이 월드를 들여다보지 않게 값을 **밀어 넣는다** |
| `GatewayServer/Handlers/FieldAdmissionProcessor.cs:122,124,194,330,332,390,392,591,656,913` | `_renewing`, `_routeEpoch`, `_pendingLeaves`, `_disposed` | 샤드, 워커, 타이머, 종료 경로 | 정당. `_renewing`은 try-lock, `_pendingLeaves`는 종료가 "저장이 끝났는가"를 보는 유일한 값 |
| `GatewayServer/Field/FieldGameConnectionManager.cs:262,263,266` | 핑 순번, 마지막 pong 시각 | 수신 루프 → 핑 루프 | 정당 |
| `SharedObservability/GameLogClient.cs:40,58,93,99` | 버린 줄 수 | 호출자들 → 지표 | 정당 |
| `SharedObservability/ServiceDrain.cs:20,23` | 종료 시작 표식 | 종료 경로 → 헬스체크, `JoinAsync` | 정당. `Exchange`가 "처음 호출한 쪽만 true"를 준다 |
| `DBWorkerServer/DbRequestLimiter.cs:23` | 슬롯 반납 | 요청 | 정당. 두 번 해제해도 슬롯이 늘지 않는다 |
| `GatewayServer/Networking/ClientSession.cs:25,26` | `Cipher` | 손교환 문맥 → 샤드들 | 정당. 첫 응답이 평문으로 나가는 것을 막는다 |
| `GatewayServer/Field/FieldRouteTable.cs:29,31,35,50,55` | `_routes` 참조 | 발견 루프 → 모든 읽는 쪽 | 정당. **통째 교체**라 읽는 쪽은 늘 일관된 한 벌을 본다(copy-on-write) |
| `NPCServer/Simulation/NpcMetrics.cs:31,39,41,45` | NPC 수, 상태 | 맵 태스크 → 지표 | 정당 |
| `FieldServer/World/NpcTypeCatalog.cs:17,18`, `SkillCatalog.cs:11`, `StatCatalog.cs:17,18` | 카탈로그 참조 (`volatile`) | 배경 태스크 → 루프 | 정당, 단 한 클래스가 **참조를 둘 이상** 따로 바꾼다. `StatCatalog.Load`는 `_stats`, `_needExp`를 차례로 쓰고 `MaxLevel`·`Loaded`는 `volatile`도 아니다. 기동 직후 한 번뿐이라 영향은 작다 |

#### 표 E. 실행을 시작하는 도구

| 도구 | 위치 | 용도 |
| --- | --- | --- |
| `new Thread` (3) | `PacketDispatcher.cs:109`, `RedisProcessor.cs:62`, `FieldAdmissionProcessor.cs:108` | 이름 있는 전용 스레드 (블로킹 큐 소비) |
| `System.Threading.Timer` (2) | `FieldAdmissionProcessor.cs:111`, `AuthTimeoutMonitor.cs:42` | 겹칠 수 있는 주기 콜백 |
| `PeriodicTimer` (12) | `FieldRuntime.cs:1301`, `FieldGameServer.cs:142`, `AdmissionCleanupService.cs:9`, `FieldGameConnectionManager.cs:241`, `FieldRouteDiscovery.cs:34`, `ServiceHeartbeat.cs:34`, `GameLogClient.cs:63`, `GameLogWriter.cs:63`, `RankingService.cs:172`, `OperationReceiptCleanup.cs:59`, `ScalingWatcher.cs:41`, `NpcLoop.cs:112` | 겹치지 않는 주기 루프 (`await`) |
| `Task.Run` (1) | `FieldRuntime.cs:1470` | 루프 안에서 시작하는 이상 신고. 기다리지 않는다 |
| 동기 대기 `GetAwaiter().GetResult()` (6) | `FieldAdmissionProcessor.cs:706,727,749,805,864`, `MasterDataProvider.cs:35` | 입장 워커·갱신 타이머의 블로킹 HTTP 응답 읽기 / 기동 시 마스터 데이터 적재 |

**표를 읽는 법.**

1. **락은 모두 작고 `await`를 품지 않는다.** 21곳 어디에도 `lock` 안에서 `await`하는 곳이 없다(C#에서는 컴파일 오류이기도 하다). 락이 지키는 것은 "짝으로 갱신해야 하는 작은 자료구조"뿐이다.
2. **큐가 가장 많다.** 스레드 사이의 대화는 대부분 큐다(표 B). `ConcurrentDictionary`는 "여러 스레드가 만지는 장부"(표 C)에만 있다.
3. **`Interlocked`와 `Volatile`은 전부 "숫자 하나를 루프 밖에 보여 주기 위해서"다**(표 D). 루프 안의 지역 상태에는 하나도 없다.
4. **동기 대기(표 E의 마지막 줄)는 Gateway 한 곳에 몰려 있다.** 전용 스레드는 막혀도 괜찮다는 설계다. 그 대가는 24.5.4에서 본다.
5. 도구를 쓴 이유를 **코드에서 찾지 못한 곳**이 `_transferRequests`와 `_publicPackets`의 `ConcurrentQueue` 둘이다. 13장 13.5.4의 표는 이 둘을 "여럿이 넣고 루프나 링크가 꺼냄"으로 적었는데, 지금 코드에서는 송신 루프가 `TakeOutboundAsync`로 **루프 안에서** 꺼낸다(24.3.9). 동작에는 문제가 없다(오히려 안전망이다). 다만 도구 선택이 설계를 설명해 주지 못하는 사례다.

### 24.4.3 동시성 도구 한 장 지도

![동시성 도구의 역할 지도](../images/ch24-tools-map.svg)

### 24.4.4 스레드 안전하지 않은 객체가 새는 곳

규약대로라면 루프 안 상태는 루프 밖에서 보이면 안 된다. 코드에서 이 규약이 **지켜지지 않거나 규약에만 기대는 자리**를 찾았다. 앞 장이 짚은 것은 링크로 두고 이 장에서 새로 확인한 것을 덧붙인다.

**① `AnomalyWatch.RecordKill`: 루프 밖에서 비스레드안전 컬렉션을 건드린다 (재현).** 13장 13.5.4.2가 코드에서 찾은 위반이다. 처치 보상을 받은 뒤의 한 줄이다.

```csharp
        if (reward.Result != 0 || reward.Data is null)
        {
            _logger.LogWarning("Kill reward failed. Character={CharacterId} Npc={NpcId} Result={Result}", player.Admission.CharacterId, kill.NpcId, reward.Result);
            return;
        }

        player.Anomalies.RecordKill(_time.GetTimestamp());
```
*`FieldServer/World/FieldRuntime.cs:324-330`*

330행은 308행 `await RewardAsync`의 **뒤**이므로 루프 밖(DB 레인의 완료 뒤 풀 스레드)에서 실행된다. 그런데 `AnomalyWatch`는 "Field 게임 루프 스레드에서만 만진다"(`AnomalyWatch.cs:16`)고 선언하고, 안은 비스레드안전 `Queue`와 `HashSet`이다.

```csharp
    public void RecordKill(long timestamp)
    {
        _kills.Enqueue(timestamp);
        while (_kills.Count > 0 && _time.GetElapsedTime(_kills.Peek(), timestamp) > KillWindow) _kills.Dequeue();
        if (_kills.Count > SuspiciousKillsPerHour) Raise("kill-rate");
    }
```
*`FieldServer/World/AnomalyWatch.cs:57-62`*

13장은 이것이 **이론상** 위험하다고 했다. 이 장은 그 위험이 얼마나 쉽게 현실이 되는지 재현했다(실습 4, 실행 확인). 실제 `AnomalyWatch` 인스턴스에 스레드 8개가 `RecordKill`을 2만 번씩 부르는 시도를 20번 했다.

> **고침 (2026-10-23)**: `RecordKill` 호출을 보상을 적용하는 `OnLoopAsync` 블록 안으로 옮겼다(13.5.4.2). 위 재현은 고치기 전 코드의 것이다.

```text
20회 시도에서 예외 63개
   43회  ArgumentException: Source array was not long enough. ...
    4회  ArgumentException: Destination array was not long enough. ...
    2회  InvalidOperationException: Operations that change non-concurrent collections must have exclusive access. ...
   14회  IndexOutOfRangeException: Index was outside the bounds of the array.
```

이 실험은 **강제로 만든 과부하**다. 실제 서버에서 같은 캐릭터의 두 처치 보상 응답이 정확히 같은 순간에 `RecordKill`에 도달해야 일어나므로 빈도는 훨씬 낮다. 확인한 사실은 "이 클래스는 동시 호출에서 **조용히 깨지지 않고 예외를 던지거나 자료가 망가진다**"까지다. 예외가 나면 `GrantKillRewardAsync` 안에서 발생해 그 뒤의 `ApplyReward`(보상 반영)까지 건너뛴다. DB에는 이미 보상이 커밋된 뒤라 메모리와 클라이언트만 맞지 않는다(13.5.3). 고치는 길은 두 가지다. 330행을 `OnLoopAsync` 안으로 옮기거나, `AnomalyWatch`를 스레드 안전하게 만드는 것이다. 단순한 쪽은 앞의 것이다.

**② `PlayerState` 참조가 루프 밖으로 나간다.** `QueueClientPacketAsync`는 첫 줄에서 `PlayerState`를 찾아 **돌려받고**(137~139행) 그 참조를 들고 루프 밖에서 `await` 몇 번을 건넌다. 13.5.4.3이 짚은 대로 이 참조로 읽는 값 가운데 `Admission.CharacterId`, `OwnerId`, `Appearance.ClassCode`는 바뀌지 않는다는 약속에 기댄다. 타입이 그 약속을 보증하지 않는다. 코드 리뷰에서 이 객체의 필드를 루프 밖에서 읽는 줄은 "정말 안 바뀌는가"를 물어야 한다.

**③ `Entry.Request`와 `PlayerState.Admission`은 같은 객체다.** 등록소 항목과 플레이어가 같은 `FieldJoinRequest`를 가리키고, 재접속과 인계가 이 객체의 `SessionId`와 `GatewayInstanceId`를 **제자리에서 바꾼다**(`AdmissionRegistry.cs:113`, 135~136행). 바꾸는 쪽은 `lock` 안이고 루프 안에서 불리며, `Renew`는 같은 `lock` 아래에서 읽는다. 루프 안의 다른 코드가 `player.Admission.GatewayInstanceId`를 읽는 것은 같은 루프라 안전하다. 안전은 **쓰는 곳이 한정되어 있다**는 사실에 기댄다.

**④ `StatCatalog.Load`의 두 참조.** 표 D에서 짚었다. 두 `volatile` 필드를 차례로 바꾸므로 읽는 쪽이 새 `_stats`와 옛 `_needExp`를 같이 볼 수 있다. 기동 직후 한 번뿐이라 결과가 크지 않다.

반대로 **잘 지킨 자리**도 있다. Gateway의 `FieldAdmissionCommand`와 `ConnectedUser`는 `record`로 불변이고, 바뀔 때는 `with`로 새 객체를 만들어 `_active.TryUpdate(key, moved, current)`로 **비교 교체**한다(`FieldAdmissionProcessor.cs:611~612`). 다른 스레드가 같은 항목을 이미 바꿨다면 `TryUpdate`가 `false`를 돌려주고 호출자는 물러난다. 불변 객체와 원자적 교체를 묶는 이 패턴이 이 저장소에서 스레드 안전성을 코드로 가장 잘 표현한 예다.

### 24.4.5 동시성을 지키는 테스트는 얼마나 있는가

이 장이 모은 지점 가운데 테스트가 **동시성 자체**를 겨냥하는 곳은 많지 않다.

| 테스트 | 무엇을 지키나 |
| --- | --- |
| `GatewayLifecycleTests.ConcurrentResponsesKeepCipherAndQueueOrderIdentical` | 256개 병렬 송신에서 암호문 순번과 송신 큐 순서가 같다 |
| `DbOperationProcessorTests` (2건) | 저장 레인이 가득 차도 입장 레인은 즉시 처리, 저장 레인의 동시 요청 수 = `SaveWorkers` |
| `FieldRuntimeResilienceTests` | 실패한 루프 명령 뒤에도 다음 명령을 처리 |
| `ImplementationChecks`의 DB 계약 검사 | 동시 캐릭터 생성의 ID 충돌, 상점 중복 구매, 영수증 중복 재생 등 **DB 쪽** 경쟁 (28장) |
| `ImplementationChecks`의 캐릭터 목록 캐시 경주 | `_cacheGenerations`의 세대 비교 (`tests/ImplementationChecks/Program.cs:869`) |

테스트가 **없는** 곳이 이 장의 약점 목록과 겹친다. `PacketDispatcher`의 샤드 불변식(같은 세션은 같은 샤드), 입장 워커 둘의 순서 가정, 접속·해제 이벤트 순서, `RecordKill` 동시 호출, 링크 송신 순서가 그렇다. 13장이 짚었듯 `RunTick`을 테스트 스레드가 직접 부르는 방식은 "여러 스레드가 동시에 들어오는" 상황을 재현하지 않는다. 이 영역의 검증은 종단 시험(35장)과 사후 검토(29장)의 몫이다.

---


## 24.5 실패했을 때 일어나는 일

지금까지는 설계가 의도한 대로 돌 때의 이야기였다. 스레드 모델의 품질은 **가정이 깨지는 자리**에서 드러난다. 이 절은 이 저장소가 스레드 모델에 대해 세운 가정 가운데 깨지는 것을 다섯 가지 찾아 정리한다. 각각 **재현한 범위**와 **코드에서 도출한 범위**를 구분해 적는다.

| # | 무엇이 깨지나 | 확인 수준 |
| --- | --- | --- |
| 24.5.1 | 접속 이벤트가 해제 이벤트보다 먼저 불린다는 가정 | **재현함**(유령 세션). 이후 연쇄는 코드 도출 |
| 24.5.2 | 한 세션의 입장 명령이 순서대로 처리된다는 가정 | 코드 도출 (재현하지 않음) |
| 24.5.3 | 링크 송신 루프가 죽지 않는다는 가정 | 고치기 전 코드에서 예외 발생까지 **재현함**, 이후는 코드 도출. 지금은 `try`/`catch`로 링크를 닫도록 고쳐져 있다(코드 읽기로 확인) |
| 24.5.4 | 샤드 스레드는 느린 일을 하지 않는다는 가정 | 코드 도출 |
| 24.5.5 | `RunTick`이 예외 없이 돈다는 가정 | 12장 12.5에서 정리, 여기서는 링크 |

### 24.5.1 접속·해제 이벤트의 순서: 유령 세션 (재현)

24.3.1에서 패키지 문서가 말한 대로 `NewSessionConnected`는 **기본값에서 풀에 던져져** 따로 불린다. 해제 이벤트(`SessionClosed`)도 풀에서 불린다. 둘은 서로 다른 풀 스레드에서 실행되므로 **순서가 보장되지 않는다.** Gateway는 둘을 이렇게 쓴다.

```csharp
    private void OnConnected(ClientSession session)
    {
        try
        {
            // 로그인 전이라 이 연결이 누구인지 모른다. 주소 단위 상한을 넘으면 등록하기 전에 끊는다.
            var address = AddressOf(session);
            if (!_addressGuard.TryAcquire(address))
            {
                _logger.LogWarning("세션 {SessionId} 주소 {Address} 동시 연결 상한 초과 — 종료", session.SessionID, address);
                session.Close();
                return;
            }
            session.CountedAddress = address;
            _connections.Register(session);
            _logger.LogInformation("세션 {SessionId} 접속", session.SessionID);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "세션 {SessionId} 접속 처리 실패", session.SessionID);
            session.Close();
        }
    }

    private void OnClosed(ClientSession session, CloseReason reason)
    {
        try
        {
            // 상한 초과로 거절된 연결은 센 적이 없으므로 돌려주지 않는다.
            if (session.CountedAddress is { } address) _addressGuard.Release(address);
            _connections.Unregister(session.SessionID);
            _dispatcher.Enqueue(NetworkPacket.ClientDisconnected(session.SessionID));
            _logger.LogInformation("세션 {SessionId} 접속 해제: {Reason}", session.SessionID, reason);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "세션 {SessionId} 접속 해제 처리 실패", session.SessionID);
        }
    }
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:147-184`*

접속에서 `Register`, 해제에서 `Unregister`다. 해제 이벤트가 접속 이벤트보다 **먼저** 실행되면 `Unregister`는 없는 항목을 지우려다 아무 일도 하지 않고, 곧이어 `Register`가 닫힌 세션을 등록한다.

```csharp
    public void Register(ClientSession session)
        => _sessions[session.SessionID] = new Entry(session, DateTime.UtcNow);

    public void Unregister(string sessionId) => _sessions.TryRemove(sessionId, out _);
```
*`GatewayServer/Networking/ClientConnectionRegistry.cs:27-30`*

그 뒤로 이 항목을 지우는 곳이 없다. `Unregister`는 해제 이벤트에서만 불리기 때문이다. `GatewayNetworkServer`의 `BuildNetworkConfig`(127~139행)에도 `SyncSessionConnectedEvent`가 없다. 패키지 문서가 "빠른 클라이언트의 첫 요청이 접속 핸들러보다 먼저 올 수 있다"고 경고한 바로 그 설정이다. 실제로 일어나는지, Gateway와 같은 구성(같은 `PacketReceiveFilter`와 `ClientConnectionRegistry`, 같은 이벤트 연결, `SyncSessionConnectedEvent` 기본값)의 서버에 16개씩 병렬로 1,500번 접속해서 패킷 하나를 보내고 즉시 닫아 보았다(실습 5, 실행 확인).

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant A as 풀 스레드 A<br/>(접속 이벤트)
  participant B as 풀 스레드 B<br/>(해제 이벤트)
  participant R as ClientConnectionRegistry
  C->>A: TCP 접속 (이벤트가 풀로 던져진다)
  C->>B: 곧바로 닫음 (이 이벤트도 풀로)
  alt 정상 순서
    A->>R: Register(세션)
    B->>R: Unregister(세션)
    Note over R: 비어 있다
  else 뒤바뀐 순서
    B->>R: Unregister(세션) - 지울 것이 없다
    A->>R: Register(세션)
    Note over R: 닫힌 세션이 남는다 (유령)
  end
```

**실행 결과** (1,500회씩, 총 세 번):

| 실행 | 수신 이벤트가 연결 이벤트보다 먼저 | 닫힘 이벤트가 연결 이벤트보다 먼저 | 모두 닫힌 뒤 레지스트리에 남은 세션 |
| --- | ---: | ---: | ---: |
| 1 | 75 | 68 | **70** |
| 2 | 78 | 75 | **91** |
| 3 | 24 | 24 | **23** |
| `SyncSessionConnectedEvent = true`, 1 | 0 | 0 | 0 |
| `SyncSessionConnectedEvent = true`, 2 | 0 | 0 | 0 |

(핸들러 첫 줄에서 시각을 찍고 다음 줄에서 `Register`를 부르므로 둘째·셋째 열과 넷째 열의 값이 정확히 같지는 않다. 마지막 두 줄을 위한 세 번째 실행은 이 환경에서 접속 오류로 중단되어 두 번만 얻었다.)

- **연결 1,500건 가운데 1.5~6%에서 순서가 뒤바뀌었고, 같은 비율의 닫힌 세션이 레지스트리에 영영 남았다.** 실험은 연결을 곧바로 RST로 닫는 **극단적인 접속**이라서 실제 클라이언트에서는 훨씬 드물다. 확인한 사실은 "순서가 지켜지지 않는다"는 것이다.
- 패키지 문서가 말한 대로 `SyncSessionConnectedEvent = true`를 주면 세 열이 모두 0이었다. 대가는 접속 처리 동안 수락 경로가 막히는 것이므로 `Register`처럼 짧은 핸들러에만 맞다.

이 유령이 낳는 결과는 두 단계로 나뉜다.

1. **(재현의 범위) 유령 항목이 쌓인다.** `gateway.sessions` 지표가 실제보다 크게 나온다. `AuthTimeoutMonitor.Sweep`은 `Snapshot()`에 든 오래된 세션 가운데 로그인하지 않은 것을 `Close`하는데(`AuthTimeoutMonitor.cs:53~60`), 닫힌 세션에 `Close`를 부르면 아무 일도 안 일어나고 항목은 지워지지 않으므로 **5초마다 같은 유령에 대해 같은 경고를 반복할 것으로 읽힌다**(코드 도출, 로그 확인은 하지 않았다).
2. **(코드 도출, 실행으로 확인하지 못함) 로그인이 겹친 경우가 더 나쁘다.** 유령이 있으면 `ClientConnectionRegistry.IsConnected`가 `true`를 돌려준다. 접속 직후 보낸 `LoginRequest`의 Redis 조회 결과가 돌아올 때 `HandleTokenLookupResult`가 "아직 접속 중"으로 판단해(`LoginHandler.cs:106`) 이미 끊긴 세션에 사용자를 등록하고 Field 입장까지 진행한다. 해제 통지는 이미 지나갔으므로 `Disconnected`를 불러 줄 곳이 없고, 갱신 타이머는 `_active`에 든 입장을 계속 갱신한다. 결과는 **주인 없는 캐릭터가 월드에 남는 것**이다. 이 연쇄는 표를 만든 실험에서 `LoginHandler`까지 올리지 못했다. Redis와 Field까지 띄운 종단 실험이 필요하다(도전 과제).

가장 작은 수정은 `SyncSessionConnectedEvent = true`를 `BuildNetworkConfig`에 더하는 것이다(위 실험이 효과를 보였다. **저장소 코드는 고치지 않았다**). 순서에 기대지 않는 수정은 `Register`가 이미 해제된 세션을 알아보는 것이다. 단위 테스트로는 만들기 어려운 종류의 결함이어서(풀에서 이벤트가 겹쳐야 한다) 이 저장소에는 이 순서를 검사하는 테스트가 없다.

> **고침 (2026-10-23)**: `BuildNetworkConfig`에 `SyncSessionConnectedEvent = true`를 넣었다. 접속 이벤트가 수락 경로에서 끝나므로 해제 이벤트가 먼저 돌지 않고, 주소별 연결 수 `CountedAddress`가 늦게 채워져 돌려받지 못하던 틈도 함께 닫힌다. `OnConnected`는 등록만 하는 짧은 핸들러라 수락 경로가 막히는 비용은 작다. 위 실험 표는 고치기 전의 것이다.

### 24.5.2 입장 워커가 둘이면 세션의 순서는? (코드 도출)

`FieldAdmissionCommand`의 주석은 "한 세션의 일들은 들어온 순서대로 처리된다"고 한다(`FieldAdmissionProcessor.cs:22`). 큐는 하나이고 워커는 둘이다(24.3.3). 세션 순서를 지키는 장치는 코드 어디에도 없다. 연결이 끊기는 순간 입장이 아직 진행 중이면 두 명령이 갈라진다.

```mermaid
sequenceDiagram
  autonumber
  participant S as 샤드 스레드
  participant W1 as 입장 워커 0
  participant W2 as 입장 워커 1
  participant F as Field
  S->>W1: Join (큐)
  W1->>F: POST join
  Note over F: AcquireAsync로 DB를 기다리는 중
  S->>S: 연결이 끊김, Disconnected: pending 제거
  S->>W2: Leave (큐)
  W2->>F: POST leave
  F-->>W2: 입장 없음, 성공으로 답함
  F-->>W1: join 완료, 장부에 등록
  W1-->>S: FieldAdmissionResult
  Note over S: IsCurrent가 false라 조용히 버린다<br/>Field에는 주인 없는 입장이 남는다
```

`Field`의 `LeaveAsync`는 입장이 없으면 `true`를 돌려주고(`FieldRuntime.cs:1253`), Gateway의 결과 처리기는 현재 입장이 아니면 조용히 버린다(`FieldAdmissionHandler.cs:16`). 아무도 Join을 되돌리지 않는다. 이 입장은 **Gateway가 갱신 대상에 넣지 않으므로** `LeaseSeconds`(15초) 뒤에 `AdmissionCleanupService`가 회수한다. 그 시간 동안 같은 계정이 다시 들어오면 장부의 `_byAccount` 검사에 걸려 `AlreadyAdmitted`로 거절된다(`AdmissionRegistry.cs:64`). 영향은 **약 15초의 재입장 불가**로 한정되고 스스로 회복된다. 심각한 결함은 아니지만, 주석이 약속한 순서가 지켜지지 않는다는 점에서 짚어 둔다.

수정은 세션 단위 순서를 샤드로 보장하는 것이다. 입장 명령도 `PacketDispatcher`처럼 세션 해시로 워커를 정하면 같은 세션은 같은 워커가 순서대로 처리한다. `FieldAdmissionWorkerCount`를 1로 두면 지금 구조에서도 성립한다. 대신 한 입장이 느리면 뒤의 모두가 기다린다.

### 24.5.3 링크 송신 루프의 죽음 (예외 재현)

24.3.9의 `SendOutboundAsync`는 50ms마다 `TakeOutboundAsync`를 `await`한다. 이것은 `OnLoopAsync`이고, `OnLoopAsync`는 큐가 가득 차면 **예외를 실어서** 돌려준다.

```csharp
    private Task<T> OnLoopAsync<T>(Func<T> operation, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_commands.Count >= MaxPendingCommands)
        {
            ReportRejected("command");
            completion.SetException(new InvalidOperationException("Field command queue is full."));
            return completion.Task;
        }
        _commands.Enqueue(() => { try { completion.SetResult(operation()); } catch (Exception exception) { completion.SetException(exception); } });
        return completion.Task.WaitAsync(token);
    }
```
*`FieldServer/World/FieldRuntime.cs:1408-1419`*

(1413행에서 `ReportRejected`를 먼저 부르고 1414행의 `SetException`으로 끝낸다. 이동 입력은 같은 상한에서 조용히 버려지지만 답을 기다리는 쪽은 예외를 받는다. 13.5.1이 의도한 구분이다.)

고치기 전의 송신 루프는 이 예외를 잡는 곳이 없었다. `while`도, `await`도 `try`/`catch` 밖이었고, `ServeAsync`는 송신 태스크를 `ReceiveInputsAsync`가 끝난 **뒤에야** 기다렸다. 그러면 이렇게 된다.

1. 명령 큐가 8,192건에 닿는다(예: 루프가 한동안 멈췄다가 돌아오는 사이에 입력이 쌓임).
2. 그 순간 `TakeOutboundAsync`가 `InvalidOperationException`을 던지고 `SendOutboundAsync` 태스크가 **실패 상태로 끝난다.**
3. 링크는 그대로 열려 있다. 핑 응답은 수신 루프(`ReceiveInputsAsync`)가 계속 처리하므로 Gateway의 핑 감시(`link.PongAge > 10s`)는 링크를 건강하다고 본다.
4. 이 링크로는 **시야 갱신도, 응답도, 전이 요청도 더는 나가지 않는다.** 큐가 다시 비어도 태스크는 되살아나지 않는다. 링크가 끊겼다가 다시 맺어져야 복구된다.

이 연쇄의 앞 두 단계는 고치기 전 코드에서 직접 재현했다(실습 4, 실행 확인). 루프를 시작하지 않은 `FieldRuntime`에 `QueueMove`를 8,200번 넣고 `TakeOutboundAsync`를 불렀다.

```text
TakeOutboundAsync 가 던진 예외: InvalidOperationException: Field command queue is full.
거절된 큐 항목 수(RejectedQueueItems)=9
```

거절 9건은 `QueueMove`의 8건(8,200 - 8,192)과 `TakeOutboundAsync`의 1건이다. 이 재현은 큐 쪽 사실(예외가 실려 나온다)만 보이며, 3·4단계(링크가 열린 채 침묵한다)는 실제 링크 위에서 돌려 보지 못했고 코드 읽기로 도출한 것이다. 큐 8,192건은 평소 부하에서는 닿지 않는 값이다(성능 기준선의 큐 깊이 0~3, `docs/performance-baseline.md`). 그러나 **한 번 닿으면 복구하지 못한다**는 점이 문제였고, 루프가 죽은 경우(12.5.3)와도 겹쳤다.

**고친 모양.** 저장소는 앞에서 고치려면 짚은 두 길 가운데 "링크를 닫아 Gateway가 다시 연결하게 한다"를 골랐다. `SendOutboundAsync`가 이제 취소 토큰이 아니라 `CancellationTokenSource` 자체를 받아서, 본문 전체를 `try`/`catch`로 감싼다.

```csharp
    private async Task SendOutboundAsync(LinkSession session, CancellationTokenSource linkCancellation)
    {
        var token = linkCancellation.Token;
        try
        {
            using var timer = new PeriodicTimer(FieldWorld.TickPeriod);
            while (await timer.WaitForNextTickAsync(token))
            {
                var outbound = await _runtime.TakeOutboundAsync(session.GatewayInstanceId, token);
                foreach (var transfer in outbound.Transfers)
                    await session.SendAsync(transfer, InternalFieldPacketId.FieldTransferRequest, token);
                foreach (var routed in outbound.Packets)
                    await session.SendForwardAsync(routed, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            // 송신이 멈추면 Gateway는 아무것도 못 받는다. 링크를 닫아 Gateway가 다시 연결하게 한다.
            _logger.LogWarning(exception, "Field game link send loop failed; closing the link. Gateway={GatewayInstanceId}", session.GatewayInstanceId);
            linkCancellation.Cancel();
        }
    }
```
*`FieldServer/Networking/FieldGameServer.cs:137-159`*

- 취소(`OperationCanceledException`)는 정상 종료이므로 조용히 빠진다. 수신이 끝나서 취소된 경우가 여기에 든다.
- 그 밖의 예외는 경고 로그를 남기고 `linkCancellation.Cancel()`을 부른다. 이 토큰은 `ServeAsync`가 수신 루프에도 같이 넘긴 것(60~63행)이라 수신 루프가 멈추고, `ServeAsync`가 링크를 닫는다. 핑에만 답하고 침묵하는 링크는 더는 만들어지지 않는다.
- Gateway는 링크가 끊긴 것을 알아차려 다시 연결한다(`FieldGameConnectionManager`의 재연결 루프). 큐가 비어 있다면 새 링크는 정상으로 일한다.
- 같은 큐 포화가 계속되면 링크가 닫혔다 열렸다를 되풀이할 수 있다. 그래도 "열린 채 침묵"보다는 낫다. 경고 로그와 큐 거절 계수(`RejectedQueueItems`)가 신호가 된다.

남은 한계도 적어 둔다. 고친 뒤의 동작(큐를 8,192건 이상 채웠다 비워서 링크가 실제로 닫히고 복구되는지)을 다루는 자동 검사는 만들지 않았다. 코드 읽기로 확인했을 뿐이다. 이 장의 실습 4는 고치기 전 재현이므로 지금 저장소에서는 `TakeOutboundAsync`가 던지는 예외까지만 같은 결과가 나오고, 그 다음에 링크가 닫히는 것은 코드에서 읽은 것이다.

### 24.5.4 샤드 스레드를 막는 호출 (코드 도출)

샤드 스레드의 규칙은 "느린 일을 하지 않는다"이다(`ARCHITECTURE.md` 4.1: "패킷 워커는 Redis에서 블로킹하지 않는다"). 그런데 처리기 가운데 이 규칙을 지키지 않는 곳이 있다. 파티 명령이다.

```csharp
    /// <summary>목록이 바뀌었다는 사실을 파티원 전원에게 알리고, 각자의 Field에 경험치 분배 대상을 밀어 넣는다.</summary>
    private void Announce(PartyStateData state)
    {
        parties.Publish(new PartyBroadcast { Kind = "state", WorldId = state.WorldId, PartyId = state.PartyId, State = state });
        var memberIds = PartyStore.MemberIds(state);
        foreach (var member in state.Members) PushMembers(member.CharacterId, memberIds);
    }

    // Field 는 Redis 를 보지 않는다. 경험치를 나눌 대상은 이 경로로만 Field 에 닿는다.
    private void PushMembers(long characterId, System.Collections.Generic.IReadOnlyList<long> memberIds)
    {
        var sessionId = users.FindSessionByCharacter(characterId);
        if (sessionId is null) return;
        if (!admissions.PushPartyMembers(sessionId, memberIds))
            logger.LogWarning("Party push to field failed. Character={CharacterId}", characterId);
    }
```
*`GatewayServer/Handlers/PartyHandler.cs:146-161`*

파티의 변경 명령(초대 수락, 탈퇴, 강퇴, 해산)은 모두 샤드 스레드에서 실행되고, 파티원마다 `PushMembers`를 부른다(수락·탈퇴·강퇴는 `Announce`가, 해산은 `Dissolve`가 부른다). `PushMembers`는 `PushPartyMembers`를 부르고, 그 안은 **동기 `HttpClient.Send`**다(`FieldAdmissionProcessor.cs:492`). `HttpClient`의 시간 제한은 3초다(`FieldAdmissionTimeoutSeconds`). 파티원이 최대 4명(`PartyStore.MaxMembers`, `PartyStore.cs:29`)이고 Field가 느리면 한 번의 파티 명령이 **그 샤드의 모든 세션을 최대 4 × 3초 = 12초** 붙잡을 수 있다. 기본 설정에서는 샤드가 4개이므로 접속자의 4분의 1이 같이 멈춘다. 샤드 스레드는 동기 호출 하나가 끝나야 다음 패킷을 꺼내기 때문이다(24.3.2의 155행).

같은 샤드 스레드에서 동기 Redis 왕복도 일어난다. 로그인 거절 경로의 `_tokenStore.Release`가 `ScriptEvaluate`를 동기로 부르고(`LoginHandler.cs:108,128,136,143,153`), 파티 명령은 `PartyStore`의 동기 `StringGet`/`ScriptEvaluate`를 여러 번 부른다. 이 값들을 측정하지는 않았다. 평소에는 한 번에 1ms 안팎일 것이다. 실제 위험은 평소가 아니라 **Field나 Redis가 느려졌을 때** 샤드가 같이 느려지는 점이다. 병목이 느려진 서버 한 대에서 **다른 서버를 쓰는 접속자에게까지 번지는** 경로다.

반대로 이동·전투 경로는 이 규칙을 잘 지킨다. 이동 입력과 전투 요청은 `ForwardMoveAsync`/`ForwardPublicAsync`를 `Observe`로 시작만 하고 샤드를 놓아 준다(24.3.4). 파티 명령처럼 드문 경로에 규칙의 예외가 남았다고 보는 것이 정확하다.

### 24.5.5 틱이 예외로 끝나면

`RunTick`에는 `try`/`catch`가 없다. 틱 안에서 예외가 나면 `while`을 벗어나 `ExecuteAsync`가 끝난다. 그 뒤 일어나는 일(저장과 lease 반납이 일어나지 않고 종료 시한에 걸림)과 상용이라면 고를 정책은 12장 12.5.2~12.5.3이 정리했다. 이 장의 지도에서 보면 이 결함의 크기는 **루프가 풀 위의 한 `Task`뿐이라는 사실**에서 나온다. 전용 스레드 모델이라면 스레드가 죽고, 풀 모델에서는 `Task`가 실패 상태로 끝난다. 어느 쪽이든 누가 이 죽음을 알아차리느냐가 핵심이고, 이 저장소는 `SinceLastTick` 헬스체크(5초)가 그 역할이다.

> **고침 (2026-10-23)**: `ExecuteAsync`가 틱마다 `RunTick`을 `try/catch`로 감싸 로그와 `field.tick.failed` 지표를 남기고 계속 돌도록 고쳤다(12.5.2~12.5.3). 위 서술은 고치기 전 상태다.

---

## 24.6 이 저장소가 단순화한 것, 못 한 것, 문서와 코드의 불일치

### 24.6.1 학습용으로 단순화했거나 못 한 것

| 항목 | 지금 상태 | 상용이라면 | 이유 |
| --- | --- | --- | --- |
| Gateway 입장 워커 | 전용 스레드 2개가 동기 HTTP로 Field를 부름 | `async` 호출 + Field별 동시성 상한 + 회로 차단기 | 단순하고 동시 입장 수가 자연히 제한된다 |
| 입장 명령의 세션 순서 | 보장 없음 (24.5.2) | 세션 해시로 워커 지정 | 워커 수가 1일 때만 성립한다 |
| 접속·해제 이벤트 순서 | 기본 설정에 맡김 (24.5.1) | `SyncSessionConnectedEvent`나 순서에 안 기대는 등록 | 순서가 뒤바뀌는 확률이 낮아 놓쳤다. **고침**: `SyncSessionConnectedEvent = true` |
| 게임 루프 | 풀 위의 `Task`, 틱 지연은 지표로만 본다 | 전용 스레드·코어 고정·우선순위, 스레드 풀 최소 스레드 조정 | 지표(`field.tick.delay`)와 성능 기준선에서 풀 기아가 없었다. `ThreadPool.*`를 부르는 코드는 한 줄도 없다 |
| 한 프로세스의 월드 병렬화 | 루프 하나가 월드 하나 | 맵 분할, 여러 루프, 잡 시스템 (12장의 "맵 하나가 한 코어") | 구조가 단순하고 동시성 버그가 적다 |
| 링크 송신 루프의 예외 | 본문 `try`/`catch`로 잡고 링크를 닫아 재연결 (24.5.3, 고침) | 같은 링크에서 다음 주기에 재시도 | 재시도는 포화가 이어지는 동안 소용없고 상태가 어긋날 수 있어, 링크를 새로 맺는 쪽이 단순하다 |
| 동시성 테스트 | 몇 건에 그침 (24.4.5) | 샤드·순서·경주 전용 테스트, 스트레스 시험 | 이벤트 겹침은 단위 테스트로 만들기 어렵다 |
| 규약의 강제 | 주석과 관례 | 분석기(Analyzer)로 "루프 밖에서 이 타입을 쓰지 말라"를 검사 | 학습용 규모에 비해 무겁다 |

### 24.6.2 상용 서버의 스레드 모델과의 거리

| 모델 | 상용에서 흔한 모양 | 이 저장소 | 거리 |
| --- | --- | --- | --- |
| **전용 게임 루프 스레드** | 월드(또는 존)마다 스레드 하나를 고정하고 코어에 묶는다. 틱 시작이 풀의 사정에 흔들리지 않는다. 스레드 정적 변수와 ThreadLocal 캐시를 쓸 수 있다 | 풀 위의 `PeriodicTimer` 루프. 직렬성은 같다 | 가깝다. 바꾸려면 `ExecuteAsync`를 `new Thread` 루프로 바꾸고 `OnLoopAsync`의 완료 알림이 풀을 거치게 하는 정도다. 단 "한 번에 하나"는 이미 지켜지므로 안전성은 늘지 않고 **지연 변동이 줄 뿐**이다 |
| **샤딩된 루프** | 맵·존·채널마다 루프 하나를 두고 여러 루프를 한 프로세스에서 돌린다 | 프로세스 하나가 채널(또는 맵 묶음) 하나의 루프 하나 | 프로세스 경계로 샤딩한다. 같은 모양이고 확장은 프로세스 증설이다(31장) |
| **액터 모델** | 엔티티(캐릭터, 파티, 방)마다 메일박스 하나, 액터는 한 번에 한 메시지만 처리한다. 프레임워크가 액터를 스레드에 배치한다 | 월드 전체가 액터 하나(`_commands`가 메일박스) | 거칠다. 구조는 같지만 단위가 월드라서 큰 맵 하나가 한 코어에 묶인다. 대신 엔티티 사이 상호작용(전투, 거래)에 락이 없다 |
| **ECS + 잡 시스템** | 데이터를 컴포넌트 배열로 두고 잡을 여러 코어에 병렬로 돌린다 | 객체 지향 `FieldWorld`와 단일 루프 | 멀다. 수천 개체를 한 월드에서 돌려야 할 때 필요한 방향이다 |
| **네트워크 I/O 분리** | IOCP·epoll 스레드가 바이트만 읽고 게임 루프에 넘긴다 | SuperSocketLite가 비슷하게 분리, Gateway는 샤드 스레드로 한 번 더 | 가깝다. 단 입장 워커의 동기 HTTP와 샤드의 일부 동기 호출은 상용이면 `async`로 바꿀 대상이다 |
| **DB I/O 분리** | 게임 루프가 DB를 직접 부르지 않고 별도 풀이나 서비스에 요청을 쌓는다 | `DbOperationProcessor` 레인 + DBWorker | 가깝다. 레인 소비자 수와 상한을 설정으로 노출한다는 점이 상용 모양이다 |

한 줄로 줄이면, **직렬성의 구조(큐와 단일 실행)는 상용과 같고, 그 아래의 스레드 배치(전용 스레드, 코어 고정, 풀 튜닝)와 안전망(분석기, 스트레스 테스트)이 학습용이다.**

### 24.6.3 문서와 코드의 불일치

| 문서 | 문서의 서술 | 코드 / 이 장의 확인 |
| --- | --- | --- |
| `GatewayServer/ARCHITECTURE.md` 2절 표, 4.2절 | `GatewayNetworkServer`와 `ClientConnectionRegistry` 접근을 "SuperSocketLite IO 스레드"로 적음 | 이벤트 핸들러는 **풀 스레드**에서 불린다(24.3.1, 실행 확인). IOCP 스레드는 파이프에 쓰기만 한다 |
| `GatewayServer/ARCHITECTURE.md` 4.1절 | "패킷 워커는 Redis에서 블로킹하지 않는다" | 로그인 거절 경로와 파티 명령은 동기 Redis·HTTP를 부른다(24.5.4) |
| `docs/backpressure.md` 표 | Gateway `RedisProcessor`를 "단일 직렬 처리기"로 적음 | 스레드 `RedisThreadCount`개(기본 설정 2)가 큐 하나를 함께 소비한다(`RedisProcessor.cs:49~65`) |
| `FieldAdmissionProcessor.cs:22` | "한 세션의 일들은 들어온 순서대로 처리된다" | 워커가 2개라 보장되지 않는다(24.5.2) |
| `docs/game-loop.md` | 절 제목 "단일 스레드와 커맨드 큐" | 설명 수준의 차이. 정확한 표현은 24.2.5 |
| 13장 13.5.4 표 | `_publicPackets`·`_transferRequests`를 "여럿이 넣고 루프나 링크가 꺼냄"으로 적음 | 지금 코드에서는 넣고 꺼내는 곳이 모두 루프 안이다(`TakeOutboundAsync`가 `OnLoopAsync` 안에서 꺼낸다, 24.4.2 표 B). 마무리 때 13장 표를 고친다 |
| 12장 12.3.1 | 스레드 번호를 찍어 보면 "같은 번호(5번)가 나왔다" | 한가한 프로세스의 우연이다. 이 장의 실험은 같은 코드가 한가한 때도 번호를 바꾸고 풀이 바쁘면 40틱에 18개를 오갔다(24.3.6) |

### 24.6.4 코드에서 찾은 약점 (이 장 기준, 우선순위순)

| # | 약점 | 확인 | 위치 |
| --- | --- | --- | --- |
| 1 | (고침) 링크 송신 루프가 큐 포화 한 번에 영구히 죽고 링크는 열린 채 침묵. 지금은 `try`/`catch`로 잡아 링크를 닫는다 | 고치기 전 예외 재현, 이후 도출. 고친 뒤는 코드 읽기 | `FieldGameServer.cs:137~159` |
| 2 | 접속·해제 이벤트 순서 비보증: 유령 세션, 더 나쁘면 주인 없는 캐릭터 | 유령 재현, 이후 도출 | `GatewayNetworkServer.cs:127~167`, `ClientConnectionRegistry.cs:27~30` |
| 3 | `RecordKill`을 루프 밖에서 호출: `Queue`가 깨지고 보상 반영이 건너뛰어짐 | 스트레스로 예외 재현 | `FieldRuntime.cs:330`, `AnomalyWatch.cs:57~62` (고침: `OnLoopAsync` 안으로 이동) |
| 4 | 파티 명령이 샤드 스레드에서 동기 HTTP·Redis를 부름 (최악 12초 정지) | 도출 | `PartyHandler.cs:146~161` |
| 5 | 입장 명령의 세션 순서 비보증: 약 15초 재입장 불가 | 도출 | `FieldAdmissionProcessor.cs:22,99~113` |
| 6 | `CharacterInfoService._cacheGenerations`는 항목이 지워지지 않아 계정 수만큼 늘어난다 | 도출 | `CharacterInfoService.cs:10,15,22,35` |
| 7 | `StatCatalog.Load`와 `NpcTypeCatalog.Load`가 참조 둘을 따로 바꾼다 | 도출 | `StatCatalog.cs:25~31` |
| 8 | 샤드 스레드 일부가 `Redis`/`HttpClient`를 동기로 부름 | 도출 | `LoginHandler.cs:108` 외 |
| 9 | 동시성 전용 테스트가 얇다 | 조사 | 24.4.5 |

**확인하지 못한 것.**

- `SuperSocketLite2`의 내부 구현(소스가 없다). 이벤트가 풀에서 불린다는 것, 같은 세션의 수신 이벤트가 순서대로 불린다는 것은 패키지 문서와 한 번의 실행 관찰로 확인했다.
- Gateway·Field·DBWorker·Redis를 모두 띄운 상태에서 **프로세스의 스레드를 이름으로 열거**하는 것. `PacketDispatcher-n` 이름은 실행으로 확인했고 `RedisProcessor-n`, `FieldAdmission-n`은 코드에서 읽었다.
- 유령 세션이 로그인과 겹쳤을 때의 연쇄(24.5.1), 입장 Join/Leave 경합(24.5.2), 송신 루프 죽음 뒤의 링크 상태와, 고친 뒤 링크가 닫혔다 다시 맺어지는 것(24.5.3).
- `SemaphoreSlim`의 대기 순서에 기댄 링크 송신 순서(24.3.4). 줄 선 순서대로 깨어나는 것으로 알려져 있지만 이 장에서 확인하지 않았고 문서화된 보증도 아니다. 순서가 뒤바뀐 입력이 Field에서 어떻게 처리되는지도 보지 않았다.
- 스레드 풀 기아가 실제 부하에서 생기는지. 성능 기준선의 `ThreadPool 큐 길이 0`(`docs/performance-baseline.md:269`)은 문서의 값이고 이 장이 재측정하지 않았다.

---


## 24.7 직접 해 보기

> **이 절의 구분**: 실습 1~6은 집필 중(2026-10-22, Windows, .NET 10) **직접 실행해서 확인한** 결과다. 실습 7은 **코드에서 도출한 기대값**이고 서버를 띄워 실행하지 않았다. 숫자는 실행마다 달라지며, 달라지지 않는 것은 모양이다. 아래 실험 코드는 모두 이 장을 위해 새로 쓴 **임시 콘솔 프로그램**이고 저장소에 들어 있지 않다. 포트는 6390~6399 중 6391, 6392를 썼다.

### 실습 준비. 임시 프로젝트 만들기

서버 프로젝트를 한 번 빌드해 두고, 빌드 산출물의 DLL을 임시 콘솔 프로젝트가 참조하게 한다. `ProjectReference`로 저장소 프로젝트를 참조하면 저장소의 `obj/`를 건드리므로 이 방식이 더 안전하다.

```powershell
# 저장소 루트에서
dotnet build GatewayServer/GatewayServer.csproj
dotnet build FieldServer/FieldServer.csproj
$probe = Join-Path $env:TEMP "ThreadProbe"
New-Item -ItemType Directory -Force "$probe\libs" | Out-Null
Copy-Item GatewayServer\bin\Debug\net10.0\*.dll "$probe\libs" -Force
Copy-Item FieldServer\bin\Debug\net10.0\*.dll   "$probe\libs" -Force
```

`$probe\ThreadProbe.csproj`는 다음과 같다.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <Reference Include="libs\FieldServer.dll" />
    <Reference Include="libs\GatewayServer.dll" />
    <Reference Include="libs\Shared*.dll" />
    <Reference Include="libs\MemoryPack.Core.dll" />
    <Reference Include="libs\SuperSocketLite.dll" />
  </ItemGroup>
</Project>
```

`Program.cs`에는 아래 실습의 코드를 하나씩 넣고 `dotnet run`으로 돌린다. 스레드를 보여 주는 공통 도우미는 이렇다.

```csharp
static string Who()
{
    var t = Thread.CurrentThread;
    return $"id={Environment.CurrentManagedThreadId} pool={t.IsThreadPoolThread} name={t.Name ?? "-"}";
}
```

### 실습 1. `await` 앞뒤의 스레드 (실행 확인)

24.2.1의 코드를 그대로 돌린다. 결과 모양은 같다. `await` 앞은 풀이 아닌 메인 스레드, 뒤는 풀 스레드이고, `TaskCompletionSource`를 기본 옵션으로 만들면 `await` 뒤 코드가 결과를 채운 스레드 위에서 돈다. 이 결과가 12장·13장이 `RunContinuationsAsynchronously`를 강조한 이유이고, 이 저장소의 `TaskCompletionSource` 두 곳(`FieldRuntime.cs:1410`, `DbOperationProcessor.cs:104`)이 모두 그 옵션을 주는 이유다.

### 실습 2. 게임 루프의 스레드와 상호 배제 (실행 확인)

실제 `FieldRuntime`을 띄우고, 리플렉션으로 `internal EnqueueLoopCommand`를 불러 **루프 안에서 실행되는 람다**를 넣는다. `FieldRuntime`은 DB를 쓰지 않는 상태로 만들었고(기동 중 카탈로그 적재는 영영 끝나지 않지만 틱은 돈다), `MMORPG_MAP_DIR`은 필요 없다.

```csharp
// 임시 코드 (요약본): 실제 FieldRuntime 을 띄워 루프 안의 스레드를 찍는다
var options = new FieldOptions { WorldId = 1, ChannelId = 1, MapId = 1, ServedMapIds = [1], SpawnX = 1312, SpawnY = 896,
    MaxCharacters = 32, LeaseSeconds = 20, CleanupIntervalSeconds = 1, DbWorkerUrl = "http://127.0.0.1:1/", DbWorkerInternalKey = "k" };
var time = TimeProvider.System;
var stats = new StatCatalog(); var npcTypes = new NpcTypeCatalog();
var world = new FieldWorld(stats, npcTypes, time, options);
var registry = new AdmissionRegistry(options, time, world);
var client = new DbWorkerClient(new HttpClient { BaseAddress = new Uri(options.DbWorkerUrl) }, options);
var processor = new DbOperationProcessor(client, options, NullLogger<DbOperationProcessor>.Instance);
var runtime = new FieldRuntime(registry, world, new AoiPublisher(world, options), new SkillCatalog(), stats, npcTypes,
    processor, options, time, NullLogger<FieldRuntime>.Instance);
var enqueue = typeof(FieldRuntime).GetMethod("EnqueueLoopCommand", BindingFlags.NonPublic | BindingFlags.Instance)!;
await runtime.StartAsync(CancellationToken.None);

// (1) 루프 안의 스레드: 55ms마다 12번
for (var i = 0; i < 12; i++) { var n = i; enqueue.Invoke(runtime, [(Action)(() => Console.WriteLine($"루프 명령 #{n}: " + Who()))]); await Task.Delay(55); }

// (2) 생산자 스레드 8개 x 2만 개, 보호받지 않는 int 하나를 올린다
var counter = 0; var inside = 0; var overlap = 0;
// 각 명령: if (Interlocked.Increment(ref inside) > 1) overlap++;  counter++;  Interlocked.Decrement(ref inside);
```

**실행 결과** (한 번의 기록):

```text
루프 명령 # 0..# 3: id=  4 pool=Y name=.NET TP Worker
루프 명령 # 4..# 7: id=  5 pool=Y name=.NET TP Worker
루프 명령 # 8      : id=  4 pool=Y name=.NET TP Worker
루프 명령 # 9..#11: id=  8 pool=Y name=.NET TP Worker
[풀이 바쁠 때] 40틱에서 RunTick 이 돈 서로 다른 스레드 수=18, 직전 틱과 스레드가 달라진 횟수=37
[큐 경유] 생산자 8개 x 20000 = 160000, counter=160000, 동시 실행 감지=0
[직접 증가] 같은 횟수 160000, counter=106480      (다른 실행에서는 83839)
```

- 풀이 바쁜 상황은 같은 프로그램에서 `Task.Run` 16개가 `await Task.Yield(); Thread.SpinWait(3000);`을 반복하게 해서 만들었다. 이 부하의 크기는 임의이고, 바뀌는 방향만 의미가 있다.
- 마지막 두 줄이 이 장의 정설을 한 번에 보여 준다. 스레드는 바뀌어도 큐를 거친 증가는 하나도 잃지 않고, 큐를 거치지 않은 증가는 3분의 1에서 절반 가까이 사라졌다. `direct` 쪽을 `lock`으로 감싸면 정확해질 것이다(실행하지 않은 예상이다). 락이든 큐든 상호 배제가 안전의 원천이다.

### 실습 3. SuperSocketLite 이벤트 스레드와 샤드 고정 (실행 확인)

Gateway가 쓰는 `PacketReceiveFilter`, `NetworkPacket`, `ClientSession`, `PacketDispatcher`를 그대로 붙인 서버를 띄운다. `NewSessionConnected`, `NewRequestReceived`, `SessionClosed` 핸들러에서 스레드를 찍고, `PacketDispatcher.Map`으로 등록한 처리기에서 샤드 스레드 이름을 찍는다.

```csharp
// 임시 코드 (요약본)
var gatewayOptions = new GatewayOptions { PacketThreadCount = 4, PacketQueueSoftLimit = 10000,
    MoveInputRatePerSecond = 1000, ActionRatePerSecond = 1000, QueryRatePerSecond = 1000, ChatRatePerSecond = 1000,
    RateLimitViolationsBeforeClose = 100000, RateLimitViolationWindowSeconds = 60 };
var opts = Options.Create(gatewayOptions);
var metrics = new GatewayMetrics();
var registry = new ClientConnectionRegistry(NullLogger<ClientConnectionRegistry>.Instance, metrics);
var limiter = new SessionRateLimiter(opts, TimeProvider.System, metrics, NullLogger<SessionRateLimiter>.Instance);
var dispatcher = new PacketDispatcher(opts, registry, limiter, NullLogger<PacketDispatcher>.Instance, metrics);
dispatcher.Map(PacketId.LeaveFieldRequest, packet => Console.WriteLine($"샤드 처리 {packet.SessionId[^4..]} " + Who()));
dispatcher.Start();

var server = new ProbeServer();   // class ProbeServer : AppServer<ClientSession, NetworkPacket> { 생성자에서 DefaultReceiveFilterFactory<PacketReceiveFilter, NetworkPacket> }
server.NewRequestReceived += (session, packet) => { packet.SessionId = session.SessionID; Console.WriteLine("수신 " + Who()); dispatcher.Enqueue(packet); };
server.Setup(new RootConfig(), new ServerConfig { Name = "probe", Ip = "127.0.0.1", Port = 6391, Mode = SocketMode.Tcp, MaxConnectionNumber = 100, MaxRequestLength = 8192 });
server.Start();
// 클라이언트: TcpClient 3개를 열고 7바이트 패킷(헤더 6 + 순번 1)을 라운드마다 보낸다. 한 연결은 200개를 한꺼번에 보낸다.
```

**실행 결과**:

```text
NewRequestReceived 218회, 서로 다른 스레드 id 수: 5, 모두 풀 스레드: True
  session=2aea 의 수신 이벤트 6회가 실행된 스레드 id 수: 5
  session=93f8 의 수신 이벤트 206회가 실행된 스레드 id 수: 3
세션 93f8 의 패킷을 처리한 샤드 스레드: PacketDispatcher-2 x206
세션 1ed6 의 패킷을 처리한 샤드 스레드: PacketDispatcher-2 x6
세션 2aea 의 패킷을 처리한 샤드 스레드: PacketDispatcher-1 x6
세션 93f8: 샤드가 처리한 순번 206개, 순서대로 도착 = True
```

읽을 것은 셋이다. 수신 이벤트는 풀 스레드에서 매번 다른 스레드로 불렸다. 같은 세션의 패킷은 **늘 같은 샤드 스레드**(이름 `PacketDispatcher-n`)에서 처리됐다. 한 세션이 한꺼번에 보낸 200개는 순서대로 도착했다. 세션 3개 중 둘이 같은 샤드에 걸렸다(해시 충돌은 흔하다).

### 실습 4. 루프 밖 `RecordKill`과 포화된 `TakeOutboundAsync` (실행 확인)

24.4.4와 24.5.3의 실험이다. 둘 다 짧다.

```csharp
// 임시 코드 (요약본) 1: AnomalyWatch.RecordKill 동시 호출
var failures = new ConcurrentBag<string>();
for (var run = 0; run < 20; run++)
{
    var watch = new AnomalyWatch(TimeProvider.System);
    try { Parallel.For(0, 8, _ => { for (var i = 0; i < 20000; i++) watch.RecordKill(TimeProvider.System.GetTimestamp()); }); }
    catch (AggregateException e) { foreach (var inner in e.InnerExceptions) failures.Add(inner.GetType().Name); }
}

// 임시 코드 (요약본) 2: 루프를 시작하지 않은 FieldRuntime 의 큐를 채운다
for (var i = 0; i < 8200; i++) runtime.QueueMove("gw", "s", new string('a', 32), 1, new MoveInput());
try { await runtime.TakeOutboundAsync("gw", CancellationToken.None); }
catch (Exception e) { Console.WriteLine($"{e.GetType().Name}: {e.Message}"); }
```

**실행 결과**: `RecordKill` 쪽은 20번 시도에서 예외 63개(`ArgumentException`, `IndexOutOfRangeException`, `InvalidOperationException: Operations that change non-concurrent collections must have exclusive access`). `TakeOutboundAsync` 쪽은 `InvalidOperationException: Field command queue is full.`이고 거절 카운터는 9다. 첫 실험은 **강제로 만든 과부하**이므로 실제 서버에서의 빈도를 말해 주지는 않는다.

### 실습 5. 접속·해제 이벤트의 순서와 유령 세션 (실행 확인)

24.5.1의 실험이다. Gateway와 같은 이벤트 연결(`NewSessionConnected`에서 `Register`, `SessionClosed`에서 `Unregister`)로 서버를 만들고 클라이언트 1,500개가 접속하자마자 패킷 하나를 보내고 **RST로 닫는다.**

```csharp
// 임시 코드 (요약본)
server.NewSessionConnected += session => { connectedAt[session.SessionID] = Stopwatch.GetTimestamp(); registry.Register(session); };
server.SessionClosed += (session, reason) => { closedAt[session.SessionID] = Stopwatch.GetTimestamp(); registry.Unregister(session.SessionID); };
server.NewRequestReceived += (session, packet) => firstRequestAt.TryAdd(session.SessionID, Stopwatch.GetTimestamp());
server.Setup(new RootConfig(), new ServerConfig { Name = "probe2", Ip = "127.0.0.1", Port = 6392, Mode = SocketMode.Tcp,
    MaxConnectionNumber = 5000, MaxRequestLength = 8192,
    SyncSessionConnectedEvent = Environment.GetEnvironmentVariable("SYNC_CONNECT") == "1" });
await Parallel.ForAsync(0, 1500, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (_, token) =>
{
    using var tcp = new TcpClient { NoDelay = true, LingerState = new LingerOption(true, 0) };   // 닫으면 RST
    await tcp.ConnectAsync("127.0.0.1", 6392, token);
    await tcp.GetStream().WriteAsync(packetBytes, token);
});
await Task.Delay(2000);
// registry.Snapshot().Count 를 읽는다. 0이어야 정상이다.
```

결과는 24.5.1의 표와 같다. `SYNC_CONNECT=1`로 돌리면 세 열이 모두 0이 된다. 환경 변수를 바꿔 가며 두 번 돌려 보면 "순서가 뒤바뀐다"가 확률이 아니라 **구성**의 문제임을 보게 된다.

### 실습 6. 동시성 도구 전수 조사 다시 해 보기 (실행 확인)

24.4.2의 표를 직접 재현한다. 저장소 루트에서 Git Bash로 돌린다(PowerShell에서는 같은 정규식을 `Select-String`에 쓴다).

```bash
# 도구별로 파일 수 세기
for pat in '\block\s*\(' 'SemaphoreSlim' 'ConcurrentDictionary<' 'BlockingCollection<' 'Interlocked\.' 'Volatile\.(Read|Write)' 'PeriodicTimer\(' 'new Thread\('; do
  echo "== $pat"
  grep -rnE "$pat" --include=*.cs . | grep -vE "/(obj|bin)/|^./tests/|TestClient|\.local-data|LoadBot" | awk -F: '{print $1}' | sort | uniq -c
done
```

**실행 결과** (일부): `lock`은 `AdmissionRegistry.cs` 8, `UserManager.cs` 4, `NpcLoop.cs` 3, `ClientSession.cs` 2, `OpsRedisStore.cs` 2, `ClientLinkSecurity.cs` 2(합 21). `new Thread`는 `PacketDispatcher.cs`, `RedisProcessor.cs`, `FieldAdmissionProcessor.cs`에 한 곳씩이다. 숫자가 이 장의 표와 다르면 그 사이에 코드가 바뀐 것이니 표를 갱신해야 한다. 그리고 맨 아래의 질문을 던져 보자. **각 사용처에서 "누가 동시에 오는가"를 코드 밖에서 설명할 수 있는가?** 설명할 수 없는 줄이 이 장이 말한 의문 목록(24.4.2의 `_transferRequests`, `_publicPackets`)이다.

### 실습 7. 서버를 띄워 스레드 이름 보기 (코드에서 도출한 기대값, 실행하지 않음)

서버 전체를 띄워 실제 프로세스에서 확인하려면 임시 로그를 심는 것이 가장 쉽다. 아래 한 줄을 `FieldRuntime.RunTick`의 첫 줄에, 다른 한 줄을 `PacketDispatcher.Run`의 `foreach` 안에 넣는다. **커밋하지 않을 임시 변경이다.**

```csharp
// FieldRuntime.RunTick 첫 줄 (임시)
_logger.LogInformation("tick {Tick} thread={Id} pool={Pool}", _tick, Environment.CurrentManagedThreadId, Thread.CurrentThread.IsThreadPoolThread);
// PacketDispatcher.Run 의 foreach 첫 줄 (임시)
_logger.LogInformation("shard thread={Name} session={SessionId}", Thread.CurrentThread.Name, packet.SessionId);
```

기대값은 이렇다(실행하지 않았다). Field 로그에는 `pool=True`가 찍히고, 서버가 한가하면 번호가 한동안 같다가 바뀐다. Gateway 로그에는 `PacketDispatcher-0`부터 `PacketDispatcher-3`까지 네 이름이 나오고 **같은 `session` 값은 늘 같은 이름과 짝을 이룬다.** 실제 서버에서 `dotnet-counters monitor`로 `threadpool-thread-count`와 `threadpool-queue-length`를 같이 보면 24.5.4의 파티 명령 같은 동기 호출이 풀 스레드와 샤드를 얼마나 붙잡는지 볼 수 있다. 이것도 실행하지 않았다.

### 도전 과제

1. **24.5.1의 연쇄를 끝까지 재현한다.** Redis, DBWorker, Field, Gateway를 띄우고 유효한 입장 티켓으로 접속하자마자 `LoginRequest`를 보내고 RST로 닫는 클라이언트를 만든다. 순서가 뒤바뀐 경우 Field에 주인 없는 캐릭터가 남는지 본다. 남는다면 `SyncSessionConnectedEvent` 한 줄 수정 전후를 비교한다.
2. **24.5.3의 수정을 검증한다.** 저장소는 링크 닫기 정책으로 고쳤다. 재시도 정책과 비교해 보고, 큐를 가득 채웠다 비워서 링크가 실제로 닫히고 복구되는지 확인하는 테스트를 작성해 본다(저장소에는 이 검사가 없다). `FieldRuntimeFixture`처럼 루프를 손으로 돌리는 방식으로 가능한가? 아니라면 어떤 방식이 필요한가?
3. **입장 명령의 세션 순서를 보장하는 패치를 쓴다.** `PacketDispatcher`처럼 세션 해시로 워커를 정하는 방법과 워커를 1로 줄이는 방법을 비교하고, 입장이 몰릴 때의 처리량이 어떻게 달라질지 예상해 본다.
4. **`ConcurrentQueue`를 `Queue`로 바꿔도 되는지 증명한다.** `_transferRequests`와 `_publicPackets`가 정말 루프 안에서만 접근되는지 검사하려면 어떤 장치가 필요한가? (힌트: 어느 OS 스레드인가로는 "루프 안"을 판별할 수 없다. 24.2.5의 실험을 떠올려 보라. 틱 시작과 끝에서 설정하는 표식이 필요하다.)
5. **전용 스레드 루프를 만들어 본다.** `ExecuteAsync`를 `new Thread` 루프로 바꾸고 12장의 틱 지연 지표(`field.tick.delay`)를 풀 위의 루프와 비교하라. 풀을 일부러 바쁘게 만든 24.7 실습 2의 부하에서 차이가 보이는가?

---

## 24.8 정리와 다음 장 연결

- **서버별 실행 문맥을 지도로 그렸다.** Gateway만 전용 스레드(`PacketDispatcher-n` 4개, `RedisProcessor-n` 2개, `FieldAdmission-n` 2개)를 쓰고, Field·NPCServer·DBWorker·LoginServer는 풀 위의 `async`다. SuperSocketLite의 이벤트는 IO 스레드가 아니라 풀에서 불린다(실행 확인).
- **정설: "단일 스레드"가 아니라 "상호 배제된 직렬 실행"이다.** Field의 게임 루프는 전용 스레드가 아니고, 풀 스레드를 번갈아 쓰면서도 한 번에 하나만 돈다. 16만 번의 보호 없는 증가가 하나도 사라지지 않았고, 큐 없이 직접 올린 쪽은 3분의 1에서 절반 가까이 사라졌다. 12장과 13장은 같은 사실의 서로 다른 해상도다.
- **상태를 지키는 수단이 상태의 모양에 따라 다르다.** 세션 단위는 샤딩, 월드는 큐와 틱, 작은 공유 장부는 `lock`, 숫자 하나는 `Interlocked`/`Volatile`, 통째 교체는 참조 교체, 누가 정리할지는 `TryRemove`다. 사용처 전수 조사(24.4.2)는 `lock` 21곳, 큐 11개(`ConcurrentQueue` 3, `BlockingCollection` 3, `Channel` 5), `ConcurrentDictionary` 필드 14개, `Interlocked`·`Volatile` 호출 46곳을 정리했고 모든 락이 짧고 `await`를 품지 않았다.
- **`await`는 루프 안을 여러 번 드나들게 만든다.** 입장은 세 번의 왕복으로 이루어지고 그 사이는 열려 있다. 그래서 루프 안에서 한 검사는 돌아와서 다시 한다.
- **원칙은 깨지는 자리가 있다.** 접속·해제 이벤트 순서 비보증(유령 세션 재현), 입장 워커 둘의 세션 순서, 링크 송신 루프의 영구 정지(지금은 고침), 파티 명령의 샤드 정지, 루프 밖 `RecordKill`(예외 재현)이다. 이 모두에 대해 테스트가 얇다.

이 장은 **"어디서 도는가"의 지도**였다. 이어지는 장들은 지도 위의 한 층씩을 깊이 판다.

- **[25장 async/await·Task·취소와 종료](ch25-async-task-cancel.md)**: 이 장에서 "기다리지 않는 `Task`", `Observe`, `RunContinuationsAsynchronously`, 호스티드 서비스의 시작·종료 순서를 가볍게 지나갔다. 25장이 `CancellationToken`의 흐름, 취소가 상태를 어디에서 끊는지(`OnLoopAsync`의 `WaitAsync`는 호출자만 풀어 준다), 정상 종료의 순서를 코드로 따라간다.
- **[26장 액터형 명령 큐와 배압](ch26-actor-queue-backpressure.md)**: 이 장이 큐를 "넘나드는 길"로만 봤다면 26장은 큐 하나하나의 **상한과 넘쳤을 때의 정책**을 본다. 8,192, 16,384, 256, 64/256/128, 1만, 소프트 상한이 왜 그 값이고 가득 찼을 때 누가 어떻게 알아차리는지, 24.5.3의 송신 루프 같은 침묵하는 실패를 어떻게 없앴는지를 다룬다.
- **[27장 단일 writer와 lease·epoch](ch27-single-writer-lease-epoch.md)**: 이 장은 한 프로세스 안의 상호 배제였다. 같은 캐릭터를 **두 프로세스가** 쓰면 무슨 일이 생기는지, lease와 `OwnerEpoch`로 프로세스 경계를 넘는 상호 배제를 어떻게 만드는지가 27장이다. 24.5.2의 "주인 없는 입장"이 lease 만료로 정리되는 것이 그 첫 사례다.

# 25장 async/await·Task·취소와 종료

> 이 장은 비동기 코드를 "시작하는 법"이 아니라 **"정확하게 끝내는 법"**을 다룬다. `await`는 한 줄이면 되지만, 그 Task가 예외로 끝나면 어디로 가는지, 취소가 무엇을 멈추는지, 서버가 내려갈 때 누가 무엇을 기다리는지는 코드를 읽어야 보인다. 6부 "멀티스레드와 일관성"의 중심 장이다.

**먼저 알고 오면 좋은 것**: C#의 `async`/`await` 문법(`Task`를 돌려주는 메서드를 `await`한다), 스레드와 스레드 풀이 무엇인지, 10장의 입장 흐름과 12장의 게임 루프. 서버마다 스레드가 몇 개 어디서 도는지, 동시성 도구에 무엇이 있는지는 [24장](ch24-thread-model.md)의 몫이다. 이 장은 그것을 다시 풀어 쓰지 않고 **그 스레드 위에서 비동기 코드를 정확하게 쓰고 끝내는 법**에 집중한다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. `await` 한 줄 전후에 코드가 어느 스레드에서 도는지, 그리고 이 저장소의 서버 코드에 `ConfigureAwait`가 한 번도 없어도 되는 이유.
2. `Task`의 예외가 사라지는 길(기다리지 않은 Task, `async void`, 타이머 콜백, `Task.WhenAny`에서 진 쪽)과, 이 저장소가 `Observe`와 `try/catch`로 막은 곳과 못 막은 곳.
3. 취소가 "협력"이라는 말의 뜻. `WaitAsync(token)`이 일을 멈추지 못하는 이유, 그리고 그 때문에 `LeaveAsync`가 월드에서 빠진 채 저장과 반납이 빠지는 경로.
4. Field·Gateway·NPCServer·DBWorker가 정상 종료할 때 서비스가 멈추는 순서, 30초 시한을 나눠 쓰는 방식, 시한이 지나면 남는 것.

---

## 25.1 이 장에서 풀 문제

Field 서버에 접속자 8명이 있고 운영자가 종료 명령을 보냈다고 하자. 서버가 해야 할 일은 겉보기에 단순하다.

- **새 손님을 받지 않는다.** 저장하는 동안 새로 들어온 사람은 저장 대상에서 빠진다.
- **진행 중인 일을 끝낸다.** 구매 도중인 사람, 저장 도중인 사람.
- **8명을 저장하고 writer lease를 반납한다.** 반납하지 않으면 그 캐릭터는 lease가 만료될 때까지 다른 Field에서 열리지 않는다.
- **정해진 시간 안에 프로세스를 끝낸다.** 오케스트레이터는 무한정 기다려 주지 않는다.

이 네 가지는 전부 비동기 코드가 하는 일이다. 그리고 비동기 코드에는 **조용히 틀리는 방법**이 세 가지 있다.

- **기다리지 않으면 사라진다.** Task가 예외로 끝나도 아무도 `await`하지 않았다면 그 예외는 호출 스택 어디에도 닿지 않는다.
- **취소는 일을 멈추는 명령이 아니다.** "그만 기다리겠다"는 신호일 뿐인 경우가 많다. 일은 계속 돌고, 부수 효과는 남는다.
- **끝나기를 무한히 기다리면 프로세스가 끝나지 않는다.** 시한을 두면 이번에는 시한이 일을 잘라 버린다.

그래서 이 장은 질문 세 개로 풀어 간다. **예외는 어디로 가는가. 취소는 무엇을 멈추는가. 종료는 누가 무엇을 기다리는가.** 앞 장들에 흩어져 있던 조각([10장](../part3-entry/ch10-gateway-field-entry.md)의 동기 블로킹 HTTP와 타이머 콜백 `try/catch`, [12장](../part4-field/ch12-tick-loop.md)의 `RunTick` 예외, [18장](../part4-field/ch18-transition-leave-save.md)의 퇴장·저장·종료 스크립트 순서)을 한 지도로 모으고, 이 저장소의 서버 코드를 끝까지 훑어 **fire-and-forget, 동기 블로킹, 취소 누락 지점을 전수 조사**한다. 직접 서버를 띄워 확인한 것과 코드에서만 도출한 것은 하나하나 구분해 표시한다.

> **24장과의 분담**: 24장은 "어떤 스레드가 어디에 있는가"(서버별 스레드·태스크 지도, 동시성 도구 전수조사)를 다룬다. 이 장은 "그 위에서 `Task`가 어떻게 살고 죽는가"를 다룬다. 같은 코드를 다른 각도에서 보므로 겹치는 인용이 있어도 질문이 다르다.

---

## 25.2 큰 그림

### 25.2.1 `await` 한 줄이 하는 일

`async` 메서드는 컴파일러가 **상태 기계(state machine)**로 바꾼다. 손으로 쓰는 코드는 위에서 아래로 한 줄씩 흐르는 것 같지만, 컴파일된 결과는 "지금 몇 번째 단계까지 왔는가"를 객체에 기억해 두고 `await`마다 잘라 놓은 조각들이다. `await x`가 하는 일은 둘 중 하나다.

- `x`가 이미 끝나 있으면 **멈추지 않고** 다음 줄로 간다.
- 끝나 있지 않으면 **"끝나면 이 조각 다음부터 이어서 실행해 달라"고 등록하고, 호출자에게 미완료 `Task`를 돌려주고 돌아간다.**

직접 확인하자. 실험 2의 첫 시험이다(실행 확인).

```csharp
async Task Threads()
{
    Log("Main 시작 (SynchronizationContext=" + (SynchronizationContext.Current?.GetType().Name ?? "없음") + ")");
    var task = Work();
    Log("Work()가 첫 await에서 돌아왔다. Task 상태=" + task.Status);
    await task;
    Log("Main 끝");

    async Task Work()
    {
        Log("Work 시작 (호출자 스레드에서 그대로 실행)");
        await Task.Delay(100);
        Log("await Task.Delay 뒤 (풀 스레드로 이어서 실행되었을 수 있다)");
        await Task.Yield();
        Log("await Task.Yield 뒤");
    }
}
```
*실험용 코드(저장소에 없다): `exp2/Program.cs` 30~46행*

```text
[   48ms t2 ] Main 시작 (SynchronizationContext=없음)
[   49ms t2 ] Work 시작 (호출자 스레드에서 그대로 실행)
[   52ms t2 ] Work()가 첫 await에서 돌아왔다. Task 상태=WaitingForActivation
[  164ms t6 ] await Task.Delay 뒤 (풀 스레드로 이어서 실행되었을 수 있다)
[  164ms t8 ] await Task.Yield 뒤
[  165ms t8 ] Main 끝
```
*실행 출력(실험 2 `threads`). 대괄호 안은 시작 후 경과 시간과 스레드 번호(`t2`)다.*

여기서 읽을 것이 네 가지다.

1. `Work()`를 부른 직후 로그(49ms)가 **호출자 스레드(t2)** 에서 찍혔다. 새 스레드가 생기지 않았다. 첫 `await`까지는 평범한 동기 호출이다.
2. 첫 `await`에서 `Work()`가 `Task`(상태 `WaitingForActivation`)를 돌려주고 호출자가 52ms에 돌아왔다. 이 시점의 `Work`는 **어느 스레드에도 올라 있지 않다.** 타이머가 끝나기를 기다릴 뿐이다.
3. 100ms 뒤 이어지는 코드는 풀 스레드 `t6`에서 실행됐다. 다시 `await Task.Yield()`를 만나자 이번에는 `t8`에서 이어졌다. **한 메서드가 `await`마다 다른 스레드에서 이어질 수 있다.**
4. `SynchronizationContext`가 **없다**. 콘솔 앱이므로 그렇고, 이 저장소의 서버(ASP.NET Core와 Generic Host)도 같다. 컨텍스트가 없으면 이어지는 코드는 아무 풀 스레드에서나 실행된다.

![await 한 줄 전후로 코드가 어느 스레드에서 도는지 보여 주는 애니메이션](../images/ch25-await-flow.svg)

파란 점이 코드의 진행을 따라가고, 정지해서 봐도 번호 순서대로 읽힌다.

개념을 코드로 옮기면 아래와 같다. **단순화한 그림이며 컴파일러가 실제로 만드는 코드와는 다르다.**

```csharp
// 단순화한 개념 그림 (실제 생성 코드가 아니다)
Task Work()
{
    var completion = new TaskCompletionSource();
    int state = 0;
    void MoveNext()
    {
        if (state == 0) { Log("Work 시작"); state = 1; var delay = Task.Delay(100); if (!delay.IsCompleted) { delay.ContinueWith(_ => MoveNext()); return; } }
        if (state == 1) { Log("await Task.Delay 뒤"); state = 2; /* Yield도 같은 방식 */ }
        completion.SetResult();
    }
    MoveNext();            // 첫 await 전까지는 호출자 스레드에서 그대로 실행된다
    return completion.Task;
}
```

이 그림에서 두 가지 성질이 나온다.

- **`await` 사이의 코드는 서로 다른 스레드에서 돈다.** 그러므로 스레드에 묶인 가정(`[ThreadStatic]`, 한 스레드가 잡고 있는 `lock`)을 `await` 너머로 가져가면 깨진다. 이 저장소가 월드 상태를 "스레드 하나가 안다"가 아니라 **"루프에 일감을 넣고 결과를 기다린다"**(`OnLoopAsync`, 25.3.2)로 다루는 이유다.
- **예외도 같은 방식으로 `Task`에 담긴다.** 위 그림의 `completion.SetException`이 그 자리다. `await`하는 쪽이 있어야 다시 던져지고, 없으면 `Task` 안에 갇힌다(25.3.1).

**`ConfigureAwait`는 한 번도 쓰지 않는다.** 서버 코드 전체를 검색하면 0건이다(`grep -rn ConfigureAwait`, 서버 프로젝트). `ConfigureAwait(false)`는 "이어지는 코드를 원래 컨텍스트로 돌려보내지 말라"는 요청인데, ASP.NET Core와 Generic Host에는 돌려보낼 컨텍스트가 없다. 쓸 일이 없는 코드를 쓰지 않는 것이 맞다. 컨텍스트가 있는 환경(WinForms, 일부 UI 프레임워크)에서는 다르며, 그때 `.Result`가 어떻게 교착을 만드는지는 25.6절에서 직접 만든다.

한 가지가 더 있다. `async` 흐름에는 `await`를 건너 따라가는 **실행 문맥**(`ExecutionContext`, `AsyncLocal`)이 있다. 분산 추적의 `Activity.Current`가 이것으로 흐른다. 그런데 일감이 **큐를 건너면** 이 흐름이 끊긴다. `DbOperationProcessor`는 그것을 알고 호출자의 `Activity`를 손으로 붙들었다가 큐 소비자 쪽에서 되살린다(25.3.2의 코드). 비동기가 곧 "같은 흐름이 이어진다"는 뜻은 아니다.

### 25.2.2 새로 나오는 말

| 말 | 뜻 | 이 저장소의 예 |
| --- | --- | --- |
| **Task** | 아직 끝나지 않았을 수 있는 일을 가리키는 객체. 결과·예외·취소를 담는다 | `Task<FieldJoinResponse> JoinAsync(...)` |
| **fire-and-forget** | Task를 만들고 기다리지 않는 것 | `ServeAsync(...).Observe(...)` |
| **관측(observe)** | Task의 예외를 누군가 읽는 것. 읽히지 않은 예외는 사라진다 | `ObservedTaskExtensions.Observe` |
| **CancellationToken** | "그만두라"는 신호를 전하는 값. 일이 스스로 보고 멈춘다 | `ExecuteAsync(CancellationToken token)` |
| **협력적 취소** | 취소는 일을 강제로 죽이지 않는다. 일이 토큰을 확인해야 멈춘다 | `Task.Delay(delay, token)` |
| **BackgroundService** | 호스트가 시작과 정지를 관리하는 장기 실행 Task | `FieldRuntime`, `NpcLoop` |
| **종료 시한(`ShutdownTimeout`)** | 호스트가 모든 서비스를 멈추는 데 주는 시간. 서비스마다가 아니라 전체 하나다 | 30초 |
| **drain** | 새 일을 받지 않고, 진행 중인 일을 끝내며 내려가는 종료 방식 | `ServiceDrainService`, `FieldRuntime.DrainAsync` |
| **상태 기계** | 컴파일러가 `async` 메서드를 `await` 단위로 잘라 만든 객체 | 25.2.1 |

정식 용어는 [용어집](../appendix/a-glossary.md)에 있다(drain·lease 포함).

### 25.2.3 이 저장소의 장기 실행 Task 지도

서버가 켜져 있는 동안 계속 도는 비동기 서비스를 전부 모으면 아래와 같다. 이 장의 모든 분석이 이 목록 위에서 이루어진다. 스레드 쪽 지도는 24장에 있으므로 여기에는 **수명과 예외 정책**만 적는다.

| 서버 | 서비스 | 종류와 주기 | 한 회차의 예외 | 정지할 때 |
| --- | --- | --- | --- | --- |
| Field | `FieldRuntime` | `PeriodicTimer` 50ms 게임 루프 | **잡지 않는다** → 서비스 실패 → 호스트 정지 | 루프 종료. 시한 안이면 기다린다 |
| Field | `AdmissionCleanupService` | `PeriodicTimer` 1초 | 회차마다 잡는다 | 회차 종료 |
| Field | `FieldGameServer` | TCP 접속 받기 루프 | 링크마다 `ServeAsync`가 잡는다 | 링크 토큰 취소 |
| Field | `DbOperationProcessor` | 채널 소비자 4개(입장 1, 콘텐츠 1, 저장 2) | 항목마다 잡는다 | 소비자 취소. 큐에 남은 항목은 버려진다 |
| Field·Gateway | `GameLogClient` | `PeriodicTimer` 1초 | HTTP 예외만 잡는다 | **마지막 flush를 새 토큰으로** |
| DBWorker | `GameLogWriter`·`OperationReceiptCleanup`·`RankingSnapshotService` | `PeriodicTimer` 1초·분·5분 | 회차마다 잡는다 | 회차 종료, 게임 로그는 마지막 비움 |
| NPCServer | `NpcLoop` | 맵마다 `PeriodicTimer` 100ms | 취소만 잡는다 | `finally`에서 lease 반납 |
| Gateway | `GatewayNetworkServer` | `IHostedService`(스레드 기반) | 스레드마다 `try/catch` | 동기로 스레드를 `Join` |
| Gateway | `FieldGameConnectionManager`·`FieldRouteDiscovery`·구독 서비스 3개 | 링크 재접속, 5초 탐색, Redis 구독 | 회차·콜백마다 잡는다 | 링크 CTS 취소 |
| Login | `ScalingWatcher` | `PeriodicTimer` | 회차마다 잡는다 | 회차 종료 |
| Field·DBWorker·NPC | `ServiceHeartbeat` | `PeriodicTimer` 5초(TTL 15초의 3분의 1) | **취소 말고는 잡지 않는다** | 등록 해제 뒤 종료 |
| 전 서버 | `ServiceDrainService` | `IHostedService`, 정지 때만 일한다 | 시한 초과만 잡는다 | 이 서비스가 하는 일이 종료 절차다 |

예외 정책 열을 훑으면 이 장의 결론 일부가 이미 보인다. "회차마다 잡는다"가 대부분인데 **가장 중요한 두 서비스(게임 루프와 등록소 심장 박동)만 잡지 않는다.** 앞의 것은 [12장 12.5절](../part4-field/ch12-tick-loop.md)이 "계속 도는가, 일부러 멈추는가"의 선택으로 설명했고, 뒤의 것은 25.4.2절에서 실제로 서버를 내려 보며 약점으로 판정한다.


---

## 25.3 코드 따라가기

### 25.3.1 Task의 예외는 어디로 가는가

`Task`가 예외로 끝나면 그 예외는 `Task` 객체 안에 **담긴다.** 던져지는 것이 아니다. 누군가 `await`(또는 `.Wait()`, `.Result`)할 때 비로소 다시 던져진다. 그러니 "Task를 만든 뒤 누가 이것을 읽는가"가 예외의 행선지를 정한다.

```mermaid
flowchart TD
  T["Task가 예외로 끝났다"] --> Q{"누가 읽었나"}
  Q -->|"await 했다"| A["호출한 쪽에서 다시 던져진다<br/>try/catch로 잡을 수 있다"]
  Q -->|"Observe로 감쌌다"| O["로그 한 줄 남는다<br/>취소는 조용히 넘어간다"]
  Q -->|"아무도 안 읽었다 _ = Task"| L["흔적이 없다<br/>GC 뒤 UnobservedTaskException<br/>기본 설정은 무시한다"]
  Q -->|"async void 또는 Timer 콜백"| P["풀 스레드의 미처리 예외<br/>프로세스가 죽는다"]
  Q -->|"BackgroundService.ExecuteAsync"| H["호스트가 로그를 남기고 StopHost<br/>종료 코드는 0"]
```

다섯 갈래를 모두 직접 만들어 봤다. 코드는 실험 2(저장소에 없는 임시 프로그램)이고 모두 실행 확인했다.

```csharp
async Task Boom(string label)
{
    await Task.Delay(50);
    throw new InvalidOperationException(label);
}

async Task Lost()
{
    var unobserved = 0;
    TaskScheduler.UnobservedTaskException += (_, e) => { unobserved++; Log($"UnobservedTaskException 발생: {e.Exception.InnerException?.Message}"); e.SetObserved(); };
    try
    {
        _ = Boom("버려진 작업");              // fire-and-forget: 아무도 기다리지 않는다
        Log("try 블록 끝. 예외는 여기서 잡히지 않는다");
    }
    catch (Exception e) { Log("catch 도달 (오면 안 됨) " + e.Message); }
    await Task.Delay(300);
    Log("0.3초 뒤에도 프로세스는 멀쩡하고 로그에는 아무것도 없다");
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    await Task.Delay(100);
    Log($"GC 뒤 UnobservedTaskException 횟수={unobserved} (이벤트를 구독했을 때만 보인다. 기본 설정에서는 흔적이 없다)");
}
```
*실험용 코드(저장소에 없다): `exp2/Program.cs` 48~69행*

```text
[   48ms t2 ] try 블록 끝. 예외는 여기서 잡히지 않는다
[  348ms t6 ] 0.3초 뒤에도 프로세스는 멀쩡하고 로그에는 아무것도 없다
[  351ms t1 ] UnobservedTaskException 발생: 버려진 작업
[  458ms t6 ] GC 뒤 UnobservedTaskException 횟수=1 (이벤트를 구독했을 때만 보인다. 기본 설정에서는 흔적이 없다)
```
*실행 출력(실험 2 `lost`). `_ = Boom(...)`의 예외는 `try/catch`로 잡히지 않고, 프로세스는 멀쩡하다.*

`try` 블록은 끝났고 `catch`에는 도달하지 않았다. 예외는 `Boom`이 만든 Task 안에 갇혀 있었고, GC가 그 Task를 정리할 때 `UnobservedTaskException` 이벤트를 **구독해 둔 경우에만** 보인다. 기본 설정에서는 이 이벤트를 아무도 듣지 않으므로 흔적이 전혀 없다. 서버에서 이 상태는 "가끔 저장이 안 된다"처럼 원인을 찾을 수 없는 증상으로 나타난다.

나머지 세 갈래는 이렇다.

```text
== async void
[   47ms t2 ] async void에서 던진다
Unhandled exception. System.InvalidOperationException: async void 예외
== Timer 콜백
Unhandled exception. System.InvalidOperationException: 타이머 콜백 예외
== BackgroundService (첫 await 뒤에 던짐)
[   75ms] Worker.ExecuteAsync 시작
[   77ms] ApplicationStarted
fail: Microsoft.Extensions.Hosting.Internal.Host[9] BackgroundService failed System.InvalidOperationException: 첫 await 뒤 예외 (루프 한 번 도는 중 터진 것)    at W…
crit: Microsoft.Extensions.Hosting.Internal.Host[10] The HostOptions.BackgroundServiceExceptionBehavior is configured to StopHost. A BackgroundService…
info: Microsoft.Hosting.Lifetime[0] Application is shutting down...
[  592ms] ApplicationStopping
[  593ms] Neighbor: 취소를 알았다
[  596ms] RunAsync 정상 반환
```
*실행 출력(실험 2·4). `async void`와 `Timer` 콜백의 예외는 프로세스를 끝낸다. `BackgroundService`는 호스트를 정지시킨다.*

```text
Timer 콜백에서 미처리 예외: 종료 코드 3762504530 (0xE0434352)
async void에서 미처리 예외: 종료 코드 3762504530 (0xE0434352)
BackgroundService가 첫 await 전에 예외: 종료 코드 0 (0x00000000)
BackgroundService가 첫 await 뒤에 예외: 종료 코드 0 (0x00000000)
(대조) 정상 종료: 종료 코드 0 (0x00000000)
```
*프로세스 종료 코드(`exitcodes.py`로 측정). `Timer`·`async void` 크래시는 `0xE0434352`, 호스트 정지는 0이다.*

표의 셋째와 넷째 줄에 주목하자. **`BackgroundService`가 예외로 끝나 호스트가 멈추면 종료 코드는 0이다**(.NET 10, 실험 4). 실패했는데 "정상 종료"로 보이는 것이다. 오케스트레이터가 비정상 종료에만 재시작하는 정책이면 이 프로세스는 되살아나지 않는다. 25.4.2절에서 실제 Field 서버에서도 0이 나온 것을 본다.

`Observe`가 이 갈래들 사이에서 어디에 서 있는지 보자. 저장소에서 가장 짧은 파일 중 하나다.

```csharp
/// <summary>기다리지 않는 작업도 실패를 로그로 남겨 관찰 가능한 실패로 만든다.</summary>
public static class ObservedTaskExtensions
{
    public static void Observe(this Task task, ILogger logger, string operation)
        => _ = ObserveAsync(task, logger, operation);

    private static async Task ObserveAsync(Task task, ILogger logger, string operation)
    {
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception exception) { logger.LogError(exception, "Background task failed. Operation={Operation}", operation); }
    }
}
```
*`SharedObservability/ObservedTaskExtensions.cs:5-17`*

- `Observe`는 `_ = ObserveAsync(...)` 한 줄이다. 이 저장소에서 "의도적으로 기다리지 않는" Task는 대부분 이 한 곳으로 모인다. 그래서 Task를 버리는 `_ =`는 서버 코드에서 이 한 줄뿐이다(검색 명령은 25.8절).
- `catch (OperationCanceledException) { }`: 취소는 오류가 아니다. 종료 때 취소된 Task가 로그를 어지럽히지 않는다. 대가는 **잘못 던져진 취소도 조용하다**는 점이다.
- 나머지 예외는 `LogError`로 기록한다. `Operation` 이름이 있어 로그에서 "어느 Task가 죽었는지"를 grep할 수 있다.
- 하지 않는 것도 분명하다. **다시 시도하지 않고, 지표를 올리지 않고, 다시 던지지 않는다.** `Observe`는 "사라지지 않게" 할 뿐 "복구"가 아니다. 복구는 호출하는 쪽이 정해야 한다.

실제 사용부를 보자. Field가 Gateway 링크를 받는 접속 루프다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        // 인증서는 한 번만 읽는다. 링크마다 다시 읽으면 파일 IO가 접속 경로에 들어간다.
        _certificate = _tls.Enabled ? InternalTls.LoadCertificate(_tls) : null;
        _logger.LogInformation("Field game link listening. Port={Port} Tls={Tls}", _options.GameTcpPort, _certificate is not null);
        var listener = new TcpListener(IPAddress.Any, _options.GameTcpPort);
        listener.Start();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token);
                ServeAsync(client, token).Observe(_logger, "field game link");
            }
        }
        finally { listener.Stop(); }
    }
```
*`FieldServer/Networking/FieldGameServer.cs:25-41`*

접속이 올 때마다 `ServeAsync(...)`를 **기다리지 않고** 띄운 뒤 곧바로 다음 접속을 받는다(37행). 기다리면 링크 하나가 끝날 때까지 다음 링크를 못 받는다. 여기서 `Observe`를 붙이는 순간 이 Task는 "이름 있는 장기 실행 Task"가 된다. 또 하나 볼 곳은 `finally`의 `listener.Stop()`이다. 토큰이 취소되면 `AcceptTcpClientAsync(token)`이 `OperationCanceledException`을 던지고, 그것이 `finally`를 거쳐 `ExecuteAsync` 밖으로 나가며 호스트가 정상 취소로 처리한다.

패킷 하나를 처리하는 곳에는 방어가 두 겹이다.

```csharp
    private async Task HandleClientPacketAsync(LinkSession session, ForwardClientPacket forwarded, CancellationToken token)
    {
        try
        {
            await _runtime.QueueClientPacketAsync(session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId,
                forwarded.RouteEpoch, forwarded.PublicPacket, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            // 이 요청 하나가 실패했을 뿐이므로 링크는 살려 둔다. 대신 조용히 사라지게는 두지 않는다.
            _logger.LogWarning(exception, "Client packet handling failed. Admission={AdmissionId}", forwarded.AdmissionId);
        }
    }
```
*`FieldServer/Networking/FieldGameServer.cs:118-131`*

안쪽 `try/catch`가 취소는 조용히 넘기고 일반 예외는 경고로 기록하며, 바깥(수신 루프의 111행)이 다시 `Observe`로 감싼다. 안쪽이 이미 모두 잡으므로 바깥은 사실상 중복이다. 중복이 해롭지는 않다. 나중에 누가 안쪽 `catch`를 지워도 예외가 사라지지는 않는다.

**회차마다 잡는 루프**는 저장소 전반의 관용구다. 가장 단순한 모양이 `AdmissionCleanupService`다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.CleanupIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await runtime.CleanExpiredAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogError(exception, "Expired admission cleanup failed."); }
        }
    }
```
*`FieldServer/AdmissionCleanupService.cs:7-16`*

세 줄의 `catch`가 각자 역할을 가진다.

- `catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }`: **종료 때문에 취소됐으면** 다시 던져 루프를 끝낸다.
- `catch (Exception)`: 그 밖의 예외는 기록하고 **다음 회차로 간다.** 한 번의 실패가 서비스를 끝내지 않는다.
- 취소인데 종료 때문이 아니라면(`when` 조건이 거짓이면) 첫 줄을 통과해 두 번째 `catch`로 간다. 예컨대 `HttpClient.Timeout`이 만든 취소가 그렇다. 이것이 25.3.3절에서 볼 `when (!token.IsCancellationRequested)` 쌍둥이다.

타이머 콜백은 사정이 다르다. `PeriodicTimer` 루프는 `async` 메서드 안이라 예외가 `ExecuteAsync`의 Task에 담기지만, `System.Threading.Timer` 콜백은 **담길 Task가 없다.** 던지면 풀 스레드의 미처리 예외가 되어 프로세스가 죽는다(위 실험). 10장이 본 `AuthTimeoutMonitor.Sweep`은 콜백 전체를 `try/catch`로 감싼 모범이다([10.3.1절](../part3-entry/ch10-gateway-field-entry.md)). 같은 Gateway의 다른 타이머는 어떤가.

```csharp
    private void RenewOnce()
    {
        if (Interlocked.Exchange(ref _renewing, 1) == 1) return;
        try { RenewActive(); MaintainDetached(); }
        finally { Volatile.Write(ref _renewing, 0); }
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:120-125`*

`try`와 `finally`만 있고 `catch`가 없다. `finally`는 "겹쳐 실행을 막는 플래그"를 되돌리려는 것이지 예외를 잡으려는 것이 아니다. `RenewActive`는 안에서 route 묶음(맵·채널 단위)마다 `try/catch`를 두지만, `MaintainDetached`의 `RefreshInstanceSlot`(`FieldAdmissionProcessor.cs:844`)은 두르지 않았다. 이 경로의 Redis 호출이 `RedisTimeoutException`을 던지면 어떻게 되는지는 25.4.2절에서 이어 본다. 이 둘의 실험 결과를 합치면 Gateway가 죽는 경로가 **코드에서 도출된다**(실제 재현은 하지 않았다).

마지막 갈래, `Task.WhenAny`의 패자다. Gateway의 Field 링크 재접속 루프를 보자.

```csharp
                using var linkCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var receive = ReceiveLoopAsync(link, linkCancellation.Token);
                var ping = PingLoopAsync(link, linkCancellation.Token);
                var completed = await Task.WhenAny(receive, ping);
                linkCancellation.Cancel();
                await completed;
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:152-157`*

수신 루프와 핑 루프 중 **먼저 끝난 쪽**을 `await completed`로 기다려 예외를 읽고, 나머지는 링크 취소 토큰(`linkCancellation.Cancel()`)으로 끝내게 한다. 그런데 진 쪽 Task는 아무도 `await`하지 않는다. 취소로 끝나면 문제가 없지만, 취소를 보고 정리하다가 다른 예외를 던지면 그 예외는 읽히지 않는다. 실험 2의 `whenany`가 이 경우를 재현했다.

```csharp
async Task WhenAnyLoser()
{
    TaskScheduler.UnobservedTaskException += (_, e) => { Log($"UnobservedTaskException: {e.Exception.InnerException?.GetType().Name}"); e.SetObserved(); };
    using var cts = new CancellationTokenSource();
    var winner = Task.Delay(100);
    var loser = Task.Run(async () => { try { await Task.Delay(System.Threading.Timeout.Infinite, cts.Token); } catch (OperationCanceledException) { await Task.Delay(50); throw new IOException("패자의 정리 중 예외"); } });
    var first = await Task.WhenAny(winner, loser);
    cts.Cancel();
    await first;                      // 이긴 쪽만 기다린다
    await Task.Delay(300);
    loser = null;
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    await Task.Delay(100);
    Log("끝");
}
```
*실험용 코드(저장소에 없다): `exp2/Program.cs` 155~169행*

```text
[  454ms t1 ] UnobservedTaskException: IOException
[  562ms t8 ] 끝
```
*실행 출력. 진 쪽이 정리 중에 던진 `IOException`이 `UnobservedTaskException`으로만 보인다.*

진 쪽이 취소에 `OperationCanceledException`으로만 반응하면 문제가 없다. 그런데 이 코드는 `using var client`가 곧바로 스트림을 닫으므로, 진 쪽이 닫힌 스트림에서 취소 외의 예외(`IOException` 등)로 끝날 수 있고 그 예외는 읽히지 않는다(가능성은 도출이며 이 코드 자체를 재현하지는 않았다). 같은 파일의 `LinkWorker.StopAsync`나 `FieldGameServer.ServeAsync`는 **취소한 Task를 `await`해서 끝까지 기다린다**(`IgnoreCancellationAsync`, 다음 절). 두 모양이 한 저장소에 공존하는 것이므로 25.5절 표에 기록한다.

### 25.3.2 취소는 협력이다

`CancellationToken`은 "그만두라"는 **신호**를 나르는 값이다. 일을 죽이는 장치가 아니다. 토큰을 받은 코드가 `token`을 `Task.Delay(token)`, `Stream.ReadAsync(token)` 같은 호출에 넘기거나 직접 `ThrowIfCancellationRequested()`를 불러야 비로소 멈춘다. 토큰을 넘기지 않은 일은 취소 신호를 영영 못 듣는다. 그래서 "취소를 지원한다"는 말의 실체는 **토큰을 끝까지 넘겼는가**다.

가장 중요한 오해를 먼저 실험으로 깨자. 호출자가 기다림에만 시한을 건 경우다.

```csharp
async Task Cancel()
{
    using var cts = new CancellationTokenSource();
    var slow = SlowWorkAsync("작업", cts.Token);
    // WaitAsync(token): 기다리는 쪽만 포기한다. 일 자체는 계속 돈다.
    var waiter = slow.WaitAsync(new CancellationTokenSource(TimeSpan.FromMilliseconds(200)).Token);
    try { await waiter; } catch (OperationCanceledException) { Log("기다리던 쪽은 200ms에 포기했다. 일의 상태=" + slow.Status); }
    await Task.Delay(500);
    Log("500ms 더 지났다. 일의 상태=" + slow.Status + " (WaitAsync 취소는 일을 멈추지 못했다)");

    var cts2 = new CancellationTokenSource();
    var cooperative = SlowWorkAsync("협력 작업", cts2.Token);
    cts2.CancelAfter(200);
    try { await cooperative; } catch (OperationCanceledException) { Log("토큰을 일에 넘기면 일이 스스로 멈춘다. 상태=" + cooperative.Status); }

    static async Task<int> SlowWorkAsync(string name, CancellationToken token)
    {
        for (var step = 1; step <= 6; step++) { await Task.Delay(100, token); }
        Console.WriteLine($"  ({name} 끝까지 갔다)");
        return 1;
    }
}
```
*실험용 코드(저장소에 없다): `exp2/Program.cs` 94~115행*

```text
[  261ms t8 ] 기다리던 쪽은 200ms에 포기했다. 일의 상태=WaitingForActivation
  (작업 끝까지 갔다)
[  765ms t8 ] 500ms 더 지났다. 일의 상태=RanToCompletion (WaitAsync 취소는 일을 멈추지 못했다)
[  972ms t8 ] 토큰을 일에 넘기면 일이 스스로 멈춘다. 상태=Canceled
```
*실행 출력(실험 2 `cancel`).*

- `slow.WaitAsync(token)`이 200ms에 취소됐고 기다리던 쪽은 `OperationCanceledException`을 받았다. 그런데 **일의 상태는 여전히 진행 중**(`WaitingForActivation`)이다. 500ms 뒤에 보니 `RanToCompletion`이다. 취소는 기다림만 풀었고 일은 끝까지 갔다.
- 토큰을 일 안(`Task.Delay(100, token)`)에 넘기면 일이 스스로 멈추고 `Canceled`로 끝난다.

이 저장소에서 이 차이가 가장 뚜렷하게 나타나는 곳이 **큐를 건너는 일**이다. 먼저 호출자의 토큰이 어디까지 닿는지 한눈에 보자.

![취소 토큰이 흐르는 길과 끊기는 곳](../images/ch25-cancel-tree.svg)

#### 호스트 토큰이 내려가는 길

Field의 게임 루프는 호스트가 준 `token`을 `WaitForNextTickAsync`에 넘긴다.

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

종료가 오면 `await timer.WaitForNextTickAsync(token)`이 `OperationCanceledException`을 던지고, 이것이 `ExecuteAsync`를 끝낸다. `BackgroundService`는 이 취소를 정상으로 본다(실패 로그가 없다). 1302행의 `_runtimeCancellationToken = token`은 주기 저장이 같은 토큰을 쓰게 하려는 것이다. 즉 주기 저장은 **루프와 함께 취소된다.** 정상 종료에서는 `DrainAsync`가 루프가 도는 동안 먼저 일하므로 문제가 없고, 그 순서가 25.3.5절의 요점이다.

링크를 맺고 푸는 쪽은 **링크 전용 토큰 출처(CTS)**를 만들어 쓴다.

```csharp
                await session.SendAsync(new FieldHello { Result = 0, FieldInstanceId = _instanceId, WorldId = _options.WorldId, ChannelId = _options.ChannelId, ServedMapIds = ServedMaps() }, InternalFieldPacketId.FieldHello, token);
                using var snapshotCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var snapshotTask = SendOutboundAsync(session, snapshotCancellation);
                // 송신이 실패하면 같은 토큰으로 수신도 멈춰 링크가 닫힌다 — 핑만 받고 침묵하는 링크로 두지 않는다.
                await ReceiveInputsAsync(session, snapshotCancellation.Token);
                snapshotCancellation.Cancel();
                await IgnoreCancellationAsync(snapshotTask);
            }
```
*`FieldServer/Networking/FieldGameServer.cs:59-66`*

`CreateLinkedTokenSource(token)`은 호스트 토큰이 취소되면 함께 취소되는 자식 토큰을 만든다. 수신이 끝나면(`ReceiveInputsAsync` 반환) 자식을 취소해 송신 루프를 멈추고, **취소한 Task를 `await`한다**(`IgnoreCancellationAsync`는 `OperationCanceledException`만 삼키는 한 줄 함수다). 취소하고 끝내 버리면 송신 루프가 아직 스트림을 쓰는 중에 `using`이 스트림을 닫을 수 있다. 취소한 뒤에도 끝나기를 기다리는 것이 "정리까지 포함한 취소"다. 반대 방향도 이어져 있다. 이제 `SendOutboundAsync`는 토큰이 아니라 이 `snapshotCancellation`(`CancellationTokenSource`) 자체를 받는다. 송신 루프가 예외로 끝나려 하면 경고 로그를 남기고 `Cancel()`을 불러, 같은 토큰을 쓰는 수신 루프를 멈추고 링크를 닫는다. 고치기 전에는 송신 루프가 혼자 죽어도 수신 루프는 핑에 계속 답해서 열린 채 침묵하는 링크가 남을 수 있었다(24.5.3). 송신 쪽 자원은 `using`이 스트림을 닫기 전에 위의 `await`가 먼저 끝나므로 같은 정리 순서가 지켜진다. Gateway 쪽 `LinkWorker`는 같은 일을 객체로 묶었다.

```csharp
    private sealed class LinkWorker(FieldRouteOptions route, CancellationToken hostToken)
    {
        private readonly CancellationTokenSource _cancellation = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        private Task _task = Task.CompletedTask;
        public FieldRouteOptions Route { get; } = route;

        public void Start(Func<FieldRouteOptions, CancellationToken, Task> run) => _task = run(Route, _cancellation.Token);

        public async Task StopAsync()
        {
            await _cancellation.CancelAsync();
            try { await _task; } catch (OperationCanceledException) { }
            _cancellation.Dispose();
        }
    }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:114-128`*

`CancelAsync()` → `await _task` → `Dispose()` 순서다. 취소 신호를 보내고, 일이 스스로 끝나기를 기다리고, 그다음에 출처를 버린다. 순서를 바꿔 `Dispose`를 먼저 하면 아직 도는 일이 이미 버려진 출처를 본다.

HTTP 엔드포인트는 ASP.NET Core가 **요청 취소 토큰**(`HttpContext.RequestAborted`)을 인자로 넣어 준다.

```csharp
    app.MapPost("/internal/field/join", async (HttpRequest request, FieldJoinRequest join, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request)) return Results.Unauthorized();
        if (!IsValid(join)) return Results.BadRequest();
        return Results.Ok(await runtime.JoinAsync(join, token));
    });
```
*`FieldServer/Program.cs:130-135`*

`CancellationToken token`은 클라이언트가 연결을 끊거나 타임아웃으로 포기하면 취소된다. 이 토큰이 `JoinAsync`로 들어가 아래의 큐 코드로 이어진다.

#### 큐를 건너는 토큰

Field는 DBWorker 호출을 `DbOperationProcessor`의 큐에 넣고 소비자가 꺼내 실행한다. 호출자의 토큰이 큐를 건너는 모양이 어떤지 보자.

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

세 가지를 읽자.

1. **`operation(stop)`에 들어가는 토큰은 호출자 것이 아니라 소비자의 `stop`이다**(109행). 호출자의 `token`은 117행 `completion.Task.WaitAsync(token)`에만 쓰인다. 호출자가 포기하면 기다림만 끝나고, 큐에 든 일은 **소비자가 나중에 꺼내 실행한다.** 위 실험 `cancel`의 앞 절반과 같은 구조다. 호출자의 취소가 DB 호출을 막지 못한다.
2. `Activity.Current`(분산 추적의 현재 구간)를 103행에서 손으로 붙들었다가 107~111행에서 소비자 스레드에 되살린다. 25.2.1절에서 말한 "큐를 건너면 실행 문맥이 끊긴다"의 해결이다. 이것이 없으면 DBWorker 호출이 새 트레이스로 시작해 Gateway부터 이어지던 추적이 끊긴다.
3. 큐가 차면(`TryWrite`가 `false`) 기다리지 않고 `Overloaded` 결과를 즉시 돌려준다(114~115행). 배압이다. 상한 값과 레인 구조는 26장의 주제다.

소비자 쪽은 이렇다.

```csharp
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
*`FieldServer/Infrastructure/DbOperationProcessor.cs:88-97`*

`catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }`가 AdmissionCleanup의 관용구와 같다. **서비스 종료에 의한 취소만** 소비자를 끝낸다. 항목 하나의 예외(예: `HttpRequestException`)는 `catch (Exception)`이 잡아 로그만 남기고 소비자는 다음 항목으로 간다. 소비자가 죽으면 그 레인이 통째로 멎기 때문이다(주석 그대로다).

게임 루프에 일을 넣는 `OnLoopAsync`도 같은 모양이다.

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

`TaskCompletionSource`에 `RunContinuationsAsynchronously`를 준 것이 중요하다. 이 옵션이 없으면 `completion.SetResult(...)`를 부른 **게임 루프 스레드**가 `await` 뒤의 코드를 그 자리에서 이어 실행할 수 있다(.NET의 기본 동작이며 이 장에서 측정하지는 않았다). 호출자의 코드가 루프를 붙잡는 것이다. 옵션을 주면 이어지는 코드는 풀 스레드로 넘어간다. 12장이 말한 "루프는 월드만 만진다"를 `async`가 깨지 못하게 하는 한 줄이다.

그리고 1418행의 `WaitAsync(token)`이 앞서 본 구조 그대로다. 호출자가 포기해도 1417행에서 큐에 넣은 일은 다음 틱에 실행된다. 이것이 어떤 결과를 낳는지 `LeaveAsync`로 확인한다.

#### 실험: 취소한 퇴장 요청도 루프에서는 실행된다

`FieldRuntime.LeaveAsync`는 `/internal/field/leave` 엔드포인트가 부른다. 그 호출 첫 줄이 `OnLoopAsync(..., token)`이다.

```csharp
    public async Task<bool> LeaveAsync(string gatewayInstanceId, string admissionId, CancellationToken token)
    {
        var (player, inFlight) = await OnLoopAsync(() =>
        {
            _pendingBySession.Remove(admissionId);
            // 나가는 사람이 거래 중이었으면 그 자리에서 깬다. 남은 쪽이 영영 기다리지 않게.
            if (_world.TryGet(admissionId, out var leaving)) CancelTrade(leaving.Admission.CharacterId);
            var left = _registry.Leave(gatewayInstanceId, admissionId);
            _savesInFlight.Remove(admissionId, out var saving);
            return (left, saving);
        }, token);
        if (player is null) return true;
        return await SaveAndReleaseAsync(player, inFlight, () => player.CreateSave(), token);
    }
```
*`FieldServer/World/FieldRuntime.cs:1242-1255`*

호출자가 틱이 돌기 전에 포기하면 어떻게 될까. 저장소의 단위 테스트 조립기(`FieldRuntimeFixture`, 가짜 DBWorker)를 빌려 임시 xunit 프로젝트에서 시험했다. 실행 확인이다.

```csharp
    // 실험 3-1: 호출자의 토큰을 취소하면 "기다림"만 취소되고, 루프에 넣은 일은 그대로 실행된다.
    [Fact]
    public async Task 취소된_퇴장_요청도_루프에서는_실행된다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();
        using var cancellation = new CancellationTokenSource();

        var leaving = fixture.Runtime.LeaveAsync(fixture.Admission.GatewayInstanceId, fixture.Admission.AdmissionId, cancellation.Token);
        cancellation.Cancel();                                                   // 틱이 돌기 전에 호출자가 포기한다
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
        output.WriteLine($"취소 직후: 월드 인원={fixture.World.Players.Count}, 저장 횟수={fixture.Handler.SaveCount}, 반납 횟수={fixture.Handler.ReleaseCount}, DB 소유자={fixture.Handler.Owner}");

        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());                    // 다음 틱이 돈다
        await Task.Delay(100);
        output.WriteLine($"다음 틱 뒤: 월드 인원={fixture.World.Players.Count}, 저장 횟수={fixture.Handler.SaveCount}, 반납 횟수={fixture.Handler.ReleaseCount}, DB 소유자={fixture.Handler.Owner}");
    }
```
*실험용 코드(저장소에 없다): `exp3/AsyncExperiments.cs` 9~25행*

```text
취소 직후: 월드 인원=1, 저장 횟수=0, 반납 횟수=0, DB 소유자=field:admission
다음 틱 뒤: 월드 인원=0, 저장 횟수=0, 반납 횟수=0, DB 소유자=field:admission
```
*실행 출력(실험 3-1).*

호출자는 `OperationCanceledException`을 받았지만 **일은 그 뒤에 실행됐다.** 취소 직후 월드 인원은 1, 다음 틱 뒤에는 0이다. 저장은 0번, 반납도 0번이고 DB 소유자(`field:admission`)는 그대로다. `LeaveAsync`의 첫 `await`(1244행)가 취소로 끝나 **월드에서 빼는 명령은 실행됐는데 그 결과(`player`)를 받지 못한 것**이다. 1254행의 저장과 반납은 영영 실행되지 않는다.

```mermaid
stateDiagram-v2
  [*] --> 요청도착
  요청도착 --> 월드에서_제거됨: 틱이 명령을 실행
  요청도착 --> 취소됨: 호출자가 토큰 취소 (명령은 큐에 남는다)
  취소됨 --> 월드에서_제거됨: 다음 틱이 명령을 실행
  월드에서_제거됨 --> 저장됨: SaveAsync 성공
  월드에서_제거됨 --> 반쪽: 취소가 저장 전에 닿으면
  저장됨 --> 반납됨: ReleaseAsync 성공
  반쪽 --> 반납됨: DB writer lease 만료 (최대 LeaseSeconds)
  반납됨 --> [*]
```

이 구멍이 실제로 닿으려면 `/internal/field/leave` 요청이 중간에 끊겨야 한다. Gateway의 `HttpClient.Timeout`(3초)이 지나면 Gateway가 연결을 닫고 Field 쪽 `token`이 취소된다(코드와 .NET 기본 동작에서 도출했고 이 경로를 실제로 끊어 보지는 않았다). 평소에는 틱이 50ms마다 돌므로 첫 `await`는 순식간에 끝난다. 루프가 밀리거나, 저장 단계(`SaveAndReleaseAsync` 안의 DB 호출)에서 같은 일이 일어날 때 닿는다. **결과는 안전망에 의해 제한된다.** DB writer lease는 `LeaseSeconds` 뒤에 만료되어 다시 열리고, 잃는 것은 마지막 주기 저장 이후의 진행(최대 5초)이다. 하지만 "반납했다고 믿었는데 안 됐다"는 상태는 만들어진다. 약점으로 25.5절 표 C5에 기록했다.

#### 취소와 시간 초과를 가르는 관용구

취소의 종류가 둘이라 `catch`가 둘로 갈린다. 하나는 **호출자가 취소한 것**, 하나는 **`HttpClient.Timeout`이 취소처럼 보이게 만든 것**이다. 둘 다 `TaskCanceledException`이다. 가르는 기준은 오직 "내 토큰이 취소됐는가"다.

```csharp
    private async Task<CharacterServiceResponse<T>> PostRequestAsync<T>(string path, object payload, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
            request.Headers.Add(InternalSecurity.KeyHeader, _options.DbWorkerInternalKey);
            request.Headers.Add(InternalSecurity.CallerHeader, "field");
            using var response = await _client.SendAsync(request, token);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>(cancellationToken: token) ?? new() { Result = (int)CharacterServiceResult.DatabaseFailure } : new() { Result = (int)CharacterServiceResult.DatabaseFailure };
        }
        catch (HttpRequestException) { return new() { Result = (int)CharacterServiceResult.DatabaseFailure }; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new() { Result = (int)CharacterServiceResult.DatabaseFailure }; }
    }
```
*`FieldServer/Infrastructure/DbWorkerClient.cs:96-108`*

`catch (OperationCanceledException) when (!token.IsCancellationRequested)`: 내 토큰이 취소되지 않았는데 취소 예외가 났다면 `HttpClient.Timeout`이다. 이것은 "DB 호출이 실패했다"(`DatabaseFailure`)는 **결과 코드**로 바꿔 돌려준다. 내 토큰이 취소됐으면 이 `catch`를 통과해 예외가 그대로 올라간다. 실험이 정확히 이 구분을 확인했다.

```csharp
async Task TimeoutDemo()
{
    // 응답하지 않는 서버를 흉내 낸다.
    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    listener.Start();
    var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(300) };
    using var caller = new CancellationTokenSource();
    try { await http.GetAsync($"http://127.0.0.1:{port}/", caller.Token); }
    catch (OperationCanceledException e) when (!caller.IsCancellationRequested)
    { Log($"HttpClient.Timeout: {e.GetType().Name}, 내 토큰 취소됨? {caller.IsCancellationRequested}, Inner={e.InnerException?.GetType().Name}"); }
    try
    {
        var pending = http.GetAsync($"http://127.0.0.1:{port}/", caller.Token);
        caller.CancelAfter(100);
        await pending;
    }
    catch (OperationCanceledException e) when (caller.IsCancellationRequested)
    { Log($"내가 취소: {e.GetType().Name}, 내 토큰 취소됨? {caller.IsCancellationRequested}"); }
    listener.Stop();
}
```
*실험용 코드(저장소에 없다): `exp2/Program.cs` 117~137행*

```text
[  395ms t6 ] HttpClient.Timeout: TaskCanceledException, 내 토큰 취소됨? False, Inner=TimeoutException
[  508ms t6 ] 내가 취소: TaskCanceledException, 내 토큰 취소됨? True
```
*실행 출력(실험 2 `timeout`). 같은 `TaskCanceledException`이지만 첫째는 `TimeoutException`이 안에 있고 내 토큰은 취소되지 않았다.*

```mermaid
flowchart TD
  X["OperationCanceledException이 났다"] --> Q{"내 토큰이 취소됐나"}
  Q -->|"예: 종료나 호출자의 포기"| R["다시 던진다<br/>호출한 쪽이 알아서 끝낸다"]
  Q -->|"아니오: HttpClient.Timeout 등"| F["실패 결과로 바꾼다<br/>DatabaseFailure 같은 코드로 돌려준다"]
```

### 25.3.3 시한, 재시도, 그리고 마무리용 새 토큰

**호출 단위 시한(`CancelAfter`)을 쓰는 코드는 서버에 하나도 없다**(`grep -rn CancelAfter`, 0건). 시한은 전부 `HttpClient.Timeout`이 맡고, 값은 거의 3초다.

```csharp
    builder.Services.AddHttpClient<DbWorkerClient>((services, client) =>
    {
        var field = services.GetRequiredService<FieldOptions>();
        if (!Uri.TryCreate(field.DbWorkerUrl, UriKind.Absolute, out var uri)) throw new InvalidOperationException("Field:DbWorkerUrl is invalid.");
        client.BaseAddress = uri;
        client.Timeout = TimeSpan.FromSeconds(3);
    });
```
*`FieldServer/Program.cs:89-95`*

Field의 DBWorker 호출, 게임 로그 전송, Gateway의 게임 로그·친구·길드, Login·NPC·CharacterInfo의 호출이 모두 3초(`client.Timeout = TimeSpan.FromSeconds(3)`)다. 예외가 하나 있다.

```csharp
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.FieldAdmissionTimeoutSeconds, 1, 30)),
        };
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:101-104`*

Gateway의 Field 입장 호출만 `FieldAdmissionTimeoutSeconds`(기본 3, 1~30으로 잘라 낸다)를 쓴다. 3초를 고른 이유는 어디에도 적혀 있지 않다. 이 값이 의미하는 바를 두 가지로 읽는다.

- **한 호출의 최악 대기**다. 25.4.1절 실험에서 DBWorker가 응답하지 않을 때 캐릭터 하나의 저장이 약 3초 만에 실패했다.
- **직렬로 쌓이는 곳에서는 곱해진다.** 입장 워커 2개가 동기 호출을 3초씩 붙잡거나, 종료 때 캐릭터를 하나씩 저장하는 곳이 그렇다.

`HttpClient.Timeout`은 **클라이언트가 포기하는 시각**일 뿐 서버 작업을 멈추는 장치가 아니다. DBWorker 쪽 엔드포인트는 요청 취소 토큰을 받아 `ExecuteNonQueryAsync(token)`에 넘기므로 연결이 끊기면 DB 명령 취소를 시도하지만, 트랜잭션이 이미 커밋된 뒤라면 응답만 사라진다. 이 "응답 유실" 때문에 재시도가 안전해야 하고, 그것이 멱등 영수증이다([28장](ch28-transaction-idempotency.md)). DB 명령 시한은 SQLite만 코드가 5초로 정한다(`RelationalDatabaseOptions.cs:121-124`). MySQL과 PostgreSQL은 드라이버 기본값을 쓰며 코드에 `CommandTimeout` 설정이 없다(드라이버 기본값 숫자는 이 장에서 확인하지 않았다).

**재시도**는 DBWorker 안에 있고 HTTP 계층에는 없다.

```csharp
    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)CharacterServiceResult.DatabaseFailure || attempt == 3)
            {
                return last;
            }

            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(RetryDelay(attempt), token);
        }

        return last!;
    }
```
*`DBWorkerServer/CharacterRepository.cs:543-560`*

- 데이터베이스 오류(`DatabaseFailure`)일 때만 최대 3회 다시 시도한다. 중복 키처럼 다시 해도 같은 결과인 오류는 재시도 대상이 아니다(주석).
- 시도 사이마다 `token.ThrowIfCancellationRequested()`로 취소를 확인하고, 대기도 `Task.Delay(…, token)`이다. **재시도 루프가 취소를 막지 않는다.**
- 간격은 지수 백오프에 지터(20·40·80ms + 0~19ms)다. 같은 순간에 실패한 요청들이 한꺼번에 다시 몰리지 않게 한다.

반대로 Field→DBWorker, Gateway→Field HTTP 호출에는 재시도가 없다. 실패는 결과 코드로 올라가고, 사용자가 다시 시도하거나 다음 주기(저장은 5초마다)가 대신한다.

**마무리는 새 토큰으로 한다.** 종료 때 마지막으로 해야 할 일이 있는데 그 일에 취소된 토큰을 넘기면 시작하자마자 취소된다. 이 저장소에는 세 곳이 이 문제를 알고 새 토큰(`CancellationToken.None`)을 쓴다.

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
```
*`SharedObservability/GameLogClient.cs:61-73`*

`GameLogClient`의 루프는 취소되면 `break`로 빠져나온 뒤 **마지막으로 한 번 더** 큐를 비운다(72행). 주석 그대로 "취소된 토큰으로는 쓸 수 없으므로" `CancellationToken.None`을 쓴다. 이 마무리의 상한은 `HttpClient.Timeout` 3초다. DBWorker의 `GameLogWriter`도 같은 모양이고(`GameLogWriter.cs:73-75`) NPCServer는 `finally`에서 lease를 반납한다.

```csharp
            await SimulateAsync(mapId, owner, epoch, npcs, token);
            return true;
        }
        finally { SetNpcCount(mapId, 0); await db.Release(mapId, owner, epoch, CancellationToken.None); }
```
*`NPCServer/Simulation/NpcLoop.cs:103-106`*

`finally`는 정상 종료든 취소든 실행되고, 그 안의 `db.Release(..., CancellationToken.None)`은 취소된 토큰에 막히지 않는다. 이것이 `NpcLoop`가 맵 lease를 **종료 때도 반납하는** 이유다. 단 이 마무리를 호스트가 기다려 주는 것은 종료 시한 안에서만이다(25.3.4절).

이 세 곳에서 원칙이 하나 읽힌다. **마무리는 취소되지 않아야 하고, 그 대신 상한이 있어야 한다.** 이 저장소에서 상한은 `HttpClient.Timeout`과 호스트의 종료 시한이다. 상한이 없는 마무리(예: 상한 없는 `Thread.Join`)는 25.5절 표 B6에 약점으로 적었다.


### 25.3.4 백그라운드 서비스의 수명

`BackgroundService`를 상속한 클래스는 `ExecuteAsync(CancellationToken stoppingToken)` 하나만 구현한다. 호스트가 해 주는 일을 먼저 정리하자.

1. 시작 때 호스트는 `StartAsync`를 **등록한 순서대로** 부르고, `StartAsync`는 `ExecuteAsync`를 부른다. **첫 `await`까지는 `StartAsync` 안에서 동기로 실행된다**(25.2.1절).
2. 정지 때 호스트는 **등록의 역순으로** `StopAsync`를 부른다. `BackgroundService.StopAsync`는 `stoppingToken`을 취소한 뒤 `ExecuteAsync`가 끝나기를 기다린다. 단 **기다리는 시간은 `StopAsync`가 받은 시한 토큰이 끝날 때까지다.**
3. `ExecuteAsync`가 예외로 끝나면 호스트가 로그를 남기고 호스트 전체를 멈춘다(기본 설정 `StopHost`).

```mermaid
stateDiagram-v2
  [*] --> 시작중: StartAsync
  시작중 --> 첫_await까지_동기: ExecuteAsync 호출
  첫_await까지_동기 --> 실행중: 첫 await에서 Task 반환
  첫_await까지_동기 --> 실패: 그 전에 예외
  실행중 --> 실패: 예외로 끝남
  실패 --> 호스트_정지: 로그 후 StopHost, 종료 코드 0
  실행중 --> 취소됨: stoppingToken 취소
  취소됨 --> 마무리: OperationCanceledException을 잡고 정리
  마무리 --> [*]: 시한 안이면 호스트가 기다린다
  호스트_정지 --> 취소됨: 남은 서비스도 같은 절차
```

두 번째 규칙이 이 장에서 가장 자주 부딪히는 사실이다. 실험으로 확인하자. `ServiceA`, `ServiceB`를 등록하고 마지막에 이 저장소의 `ServiceDrainService`(2초 일하는 척)를 등록한 뒤 종료시켜 본다. 각 서비스는 취소를 알면 1.5초의 "마무리"를 한다. 실행 확인이다.

```csharp
var port = int.Parse(args[0]);
var shortTimeout = args.Length > 1 && args[1] == "short";   // 종료 시한을 3초로 줄이고 drain을 5초 걸리게 한다
var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
builder.Logging.ClearProviders();
if (shortTimeout) builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(3));
builder.Services.AddServiceDrain();
builder.Services.AddHostedService(_ => new ServiceA(Log, PortOpen, port));
builder.Services.AddHostedService(_ => new ServiceB(Log, PortOpen, port));
builder.Services.AddServiceDrainHandler(_ => async token =>      // 가장 마지막에 등록
{
    Log($"drain 시작. 포트 열림? {PortOpen(port)}");
    await Task.Delay(TimeSpan.FromSeconds(shortTimeout ? 5 : 2), token);   // 저장하는 척
    Log("drain 끝");
});

var app = builder.Build();
var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
lifetime.ApplicationStopping.Register(() => Log("ApplicationStopping"));
lifetime.ApplicationStopped.Register(() => Log("ApplicationStopped"));
Log("IHostedService 등록 순서: " + string.Join(" → ", app.Services.GetServices<IHostedService>().Select(service => service.GetType().Name)));
Log($"HostOptions.ShutdownTimeout = {app.Services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout.TotalSeconds}초");
_ = Task.Run(async () => { await Task.Delay(1500); Log("StopApplication 호출"); lifetime.StopApplication(); });
app.Run();
Log("app.Run 반환");
```
*실험용 코드(저장소에 없다): `exp1/Program.cs` 15~39행*

```text
[  139ms] IHostedService 등록 순서: ServiceA → ServiceB → ServiceDrainService → GenericWebHostService
[  141ms] HostOptions.ShutdownTimeout = 30초
[ 1644ms] StopApplication 호출
[ 1645ms] ApplicationStopping
[ 1960ms] drain 시작. 포트 열림? False
[ 3973ms] drain 끝
[ 3974ms] B(나중에 등록).StopAsync 진입. 시한 토큰 취소됨? False
[ 4289ms] B(나중에 등록) 진입 때 포트 열림? False
[ 4290ms] B(나중에 등록) 취소를 알았다. 마무리 1.5초 시작
[ 5804ms] B(나중에 등록) 마무리 끝
[ 5806ms] B(나중에 등록).StopAsync 끝
[ 5810ms] A(먼저 등록).StopAsync 진입. 시한 토큰 취소됨? False
[ 6106ms] A(먼저 등록) 진입 때 포트 열림? False
[ 6106ms] A(먼저 등록) 취소를 알았다. 마무리 1.5초 시작
[ 7620ms] A(먼저 등록) 마무리 끝
[ 7620ms] A(먼저 등록).StopAsync 끝
[ 7620ms] ApplicationStopped
[ 7623ms] app.Run 반환
```
*실행 출력(실험 1, 기본 종료 시한). 시작은 ServiceA→ServiceB→Drain→웹 서버 순으로 등록되어 있고, 정지는 반대로 진행된다.*

여기서 읽을 것이 다섯 가지다.

1. **등록 순서 맨 끝은 `GenericWebHostService`(웹 서버)다.** 사용자가 등록한 `ServiceDrainService`보다 뒤다. 정지는 역순이므로 **웹 서버가 가장 먼저 멈춘다.** `drain 시작` 로그에서 포트가 이미 닫혀 있다(`포트 열림? False`). 이 저장소의 주석은 "drain 서비스를 마지막에 등록해야 가장 먼저 멈춘다"고 하는데, 사용자 서비스 사이에서만 참이다.
2. 정지 순서는 `ServiceDrainService` → `ServiceB` → `ServiceA`다. 등록의 역순이 맞다.
3. `ShutdownTimeout`의 기본값은 **30초**다(.NET 10 실측, `HostOptions.ShutdownTimeout = 30초`). Field와 Gateway가 코드로 명시한 30초(`FieldServer/Program.cs:46`, `GatewayServer/Program.cs:88`)는 기본값과 같은 값이다. 그 위의 주석은 "기본 종료 시한(5초)으로는 모자란다"고 쓰는데, 이 환경의 기본값은 5초가 아니다. 숫자 하나가 낡은 주석이다. 코드 동작에는 영향이 없다.
4. 서비스 하나하나가 시한을 따로 받는 것이 아니라 **하나의 토큰을 같이 쓴다.** 이 토큰은 `StopApplication` 직후부터 센다. drain이 2초를 쓰면 `ServiceB`와 `ServiceA`는 28초가 남은 토큰을 받는다.
5. 시한이 지나면 어떻게 되는지는 시한을 3초로 줄이고 drain을 5초로 늘려 본다.

```text
[  136ms] IHostedService 등록 순서: ServiceA → ServiceB → ServiceDrainService → GenericWebHostService
[  138ms] HostOptions.ShutdownTimeout = 3초
[ 1648ms] StopApplication 호출
[ 1649ms] ApplicationStopping
[ 1963ms] drain 시작. 포트 열림? False
[ 4662ms] B(나중에 등록).StopAsync 진입. 시한 토큰 취소됨? True
[ 4977ms] B(나중에 등록) 진입 때 포트 열림? False
[ 4978ms] B(나중에 등록) 취소를 알았다. 마무리 1.5초 시작
[ 4978ms] B(나중에 등록).StopAsync 끝
[ 4978ms] A(먼저 등록).StopAsync 진입. 시한 토큰 취소됨? True
[ 5278ms] A(먼저 등록) 진입 때 포트 열림? False
[ 5278ms] A(먼저 등록).StopAsync 끝
[ 5278ms] A(먼저 등록) 취소를 알았다. 마무리 1.5초 시작
[ 5278ms] ApplicationStopped
[ 5280ms] app.Run 반환
```
*실행 출력(실험 1 `short`: 시한 3초, drain 5초). drain은 잘렸고, 뒤 서비스들은 이미 취소된 토큰을 받았으며, 그들의 "마무리 1.5초"는 끝나지 않았다.*

`drain 끝`이 찍히지 않았다(3초 시한이 `Task.Delay(…, token)`을 취소했다). 이어서 `ServiceB`와 `ServiceA`의 `StopAsync`는 **이미 취소된 토큰**(`시한 토큰 취소됨? True`)을 받았고, `base.StopAsync`는 `ExecuteAsync`가 끝나기를 기다리지 않고 곧바로 돌아왔다. "마무리 1.5초 시작"은 찍혔지만 **"마무리 끝"은 한 번도 나오지 않았다.** 호스트가 `app.Run 반환`으로 프로세스를 끝냈기 때문이다. 앞의 서비스가 시한을 다 쓰면 **뒤 서비스의 마무리는 시작하기도 전에 버려진다.**

이 저장소에서 마무리가 뒤에 있는 서비스는 둘이다. `GameLogClient`의 마지막 flush와 `ServiceHeartbeat`의 등록 해제다. 게임 로그 몇 줄과 등록 TTL(15초) 정도라 손실이 가볍지만, "마무리가 뒤에 있으면 시한에 먼저 잘린다"는 규칙은 기억해야 한다.

세 번째로 **첫 `await` 전에 던지는 예외**를 보자. `FieldGameServer.ExecuteAsync`는 인증서를 읽고 `listener.Start()`로 포트를 바인딩하는데, 둘 다 첫 `await` 전이라 동기로 `StartAsync` 안에서 실행된다. 여기서 예외가 나면 호스트는 어떻게 하는가. 실험 4다.

```csharp
sealed class Worker(string mode, Action<string> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        log("Worker.ExecuteAsync 시작");
        if (mode == "before") throw new InvalidOperationException("첫 await 전 예외 (포트 바인딩 실패 같은 것)");
        await Task.Delay(500, token);
        if (mode == "after") throw new InvalidOperationException("첫 await 뒤 예외 (루프 한 번 도는 중 터진 것)");
        await Task.Delay(Timeout.Infinite, token);
    }
}
```
*실험용 코드(저장소에 없다): `exp4/Program.cs` 19~29행*

```text
[   73ms] Worker.ExecuteAsync 시작
[   75ms] ApplicationStarted
fail: Microsoft.Extensions.Hosting.Internal.Host[9] BackgroundService failed System.InvalidOperationException: 첫 await 전 예외 (포트 바인딩 실패 같은 것)    at Wor…
crit: Microsoft.Extensions.Hosting.Internal.Host[10] The HostOptions.BackgroundServiceExceptionBehavior is configured to StopHost. A BackgroundService…
info: Microsoft.Hosting.Lifetime[0] Application is shutting down...
[  103ms] ApplicationStopping
[  105ms] Neighbor: 취소를 알았다
[  109ms] RunAsync 정상 반환
```
*실행 출력(실험 4 `before`).*

"첫 `await` 전 예외"도 호스트는 **기동 실패로 처리하지 않았다.** `ApplicationStarted`가 먼저 찍힌 뒤 실패가 로그로 남고 호스트가 정지한다(.NET 10 기준). 앞의 첫 `await` 뒤 예외(`after`)와 결과가 같다. 정리하면, 포트 바인딩 실패 같은 기동 문제는 "프로세스가 올라오지 않는" 형태가 아니라 **올라온 뒤 곧바로 정상 종료하는 형태**로 나타난다. 이때 종료 코드는 0이다. [12장](../part4-field/ch12-tick-loop.md)은 이 상황을 포트 충돌(`SocketException 10048`)로 실제로 만났고 같은 결과(`StopHost`)를 기록했다. 기동 스크립트의 `Wait-ServerReady`(readiness 시한 60초)가 이것을 "시한 초과"로 잡아 준다는 점이 현재의 안전망이다.

#### Field의 등록 순서

이 구조 위에서 Field의 `Program.cs`는 이렇게 등록한다.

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

게임 로그 → DB 큐 → 게임 루프 → 정리 → Gateway 링크 → drain 순이다. 그래서 정지는 drain → 링크 → 정리 → 루프 → DB 큐 → 게임 로그 순이고, 그 앞에 웹 서버가 있다. 주석이 말하는 바가 의도다. **drain이 일하는 동안 게임 루프와 DB 큐는 살아 있다.** 이 의존이 뒤집히면(DB 큐가 먼저 멈추면) 저장을 못 한다. 시작 쪽에서는 `ServiceHeartbeat`가 `AddServiceDiscovery`(64행)에서 이보다 앞서 등록된다. 이 서비스의 정지 코드와 그 위 주석을 읽어 보자.

```csharp
    public override async Task StopAsync(CancellationToken token)
    {
        // 등록을 먼저 지운다. 그래야 종료를 시작한 프로세스로 새 요청이 흘러들지 않는다.
        registry.Withdraw(registration);
        await base.StopAsync(token);
    }
```
*`SharedDiscovery/ServiceHeartbeat.cs:49-54`*

`StopAsync`는 `Withdraw`(등록소에서 자기 등록 삭제)를 **먼저** 하고 `base.StopAsync`로 루프를 끝낸다. 주석은 "등록을 먼저 지운다. 그래야 종료를 시작한 프로세스로 새 요청이 흘러들지 않는다"고 한다. 그런데 이 서비스는 **가장 먼저 등록되었으므로 가장 나중에 멈춘다.** 같은 파일의 등록 함수 주석이 그 의도를 말한다.

```csharp
    /// <summary>
    /// 이 프로세스를 등록소에 올린다. Redis 연결은 이미 DI 에 있는 것을 쓴다.
    ///
    /// 심장 박동을 <b>가장 먼저</b> 등록한다. 호스트가 등록 역순으로 멈추므로, 먼저 등록하면
    /// 가장 나중에 멈춘다 — 종료 절차가 끝날 때까지 자기 주소가 살아 있어야 남은 요청이 도착한다.
    /// 실제로 "새 손님을 받지 않는다"는 readiness 가 알린다.
    /// </summary>
    public static IServiceCollection AddServiceDiscovery(this IServiceCollection services, ServiceRegistration registration)
    {
        services.AddSingleton<ServiceRegistry>();
        services.AddSingleton(registration);
        services.AddHostedService<ServiceHeartbeat>();
        return services;
    }
```
*`SharedDiscovery/ServiceHeartbeat.cs:61-74`*

"먼저 등록하면 가장 나중에 멈춘다 — 종료 절차가 끝날 때까지 자기 주소가 살아 있어야 남은 요청이 도착한다"고 한다. 두 주석은 서로 다른 것을 지킨다. 앞의 것의 "먼저"는 **이 서비스 안에서의** 먼저(`Withdraw` 다음 `base.StopAsync`)이고, 전체 종료 순서에서는 맨 마지막이다. 25.3.7절에서 이 순서가 "서비스 등록 해제를 먼저 한다"는 일반적인 기대와 다르다는 점을 정리한다.

### 25.3.5 정상 종료 따라가기: Field

정상 종료는 한 요청에서 시작한다.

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

배포 도구가 `POST /internal/shutdown`을 부른다. 운영자(ops) 키만 받고, 서버끼리 쓰는 키로는 열리지 않는다(키 하나가 새도 전체 정지가 번지지 않게 하려는 설계다). **응답을 먼저 보낸 뒤**(112~114행) `lifetime.StopApplication()`을 부른다. 순서를 거꾸로 하면 호출자는 "종료 요청이 받아들여졌는가"를 알 수 없다. Windows에는 밖에서 프로세스에 종료 신호를 보내는 표준 방법이 없어서(주석) 만든 길이고, 컨테이너 환경의 `preStop` 훅과 같은 역할이다.

호스트가 `StopApplication` 뒤에 하는 일을 시간 순서로 그리면 아래와 같다.

```mermaid
sequenceDiagram
  autonumber
  participant O as 배포 도구
  participant E as shutdown 엔드포인트
  participant H as 호스트
  participant K as 웹 서버
  participant D as ServiceDrainService
  participant R as FieldRuntime
  participant S as 나머지 서비스
  O->>E: POST (ops 키)
  E-->>O: 200 을 먼저 보낸다
  E->>H: StopApplication
  Note over H: ApplicationStopping, 30초 시한 시작
  H->>K: 웹 서버를 가장 먼저 멈춘다
  Note over K: 포트가 닫힌다. readiness도 응답이 없다
  H->>D: StopAsync(시한 토큰)
  D->>D: BeginDrain, 유예 0.5초
  D->>R: DrainAsync(토큰)
  R->>R: 캐릭터마다 저장하고 lease 반납
  R-->>D: Field drained
  H->>S: 등록의 역순으로 StopAsync
  H-->>O: 프로세스 종료
```

![Field 서버가 멈추는 순서](../images/ch25-shutdown-order.svg)

위 그림의 4번(웹 서버 정지)이 5번 이후(drain)보다 먼저라는 점, 즉 웹 서버가 닫힌 **뒤에** drain이 일한다는 점을 실제 Field 서버로 확인했다(실행 확인). Redis와 DBWorker, Field를 6396~6399 포트로 띄우고, 종료 요청 직후 `/health/ready`를 50ms 간격으로 찔렀다. 종료 요청 전에는 200이 세 번 나왔다.

```text
# 정상 종료 (접속자 1명, DBWorker 정상)  field.out.log 발췌
2026-10-22 15:08:30.457 +09:00 [INF] [field-world-1-map-1] [] Drain started. ReadinessGraceMs=500
2026-10-22 15:08:31.136 +09:00 [INF] [field-world-1-map-1] [] Field drained. Characters=1 Failed=0
2026-10-22 15:08:31.137 +09:00 [INF] [field-world-1-map-1] [] Drain finished.
# 종료 요청 직후 readiness 감시 (ready-poll.txt)
15:08:30.101 before-shutdown 200
15:08:30.220 before-shutdown 200
15:08:30.330 before-shutdown 200
15:08:30.458 TaskCanceledException (300ms 안에 응답 없음)
15:08:30.882 TaskCanceledException (300ms 안에 응답 없음)
```
*실행 출력(실험 7 `normal`: 실제 FieldServer와 DBWorkerServer, 접속자 1명). 종료 요청 뒤 `/health/ready`는 503이 아니라 응답이 없었다.*

`docs/operations-runbook.md#observability`는 "종료가 시작되면 readiness가 즉시 실패해 앞단이 그 프로세스를 후보에서 뺀다. **liveness는 건드리지 않는다** — 마무리 중인 프로세스는 아직 정상이고 이때 죽이면 저장이 끊긴다"고 쓴다. 코드가 그렇게 설계한 것은 맞다(`AddDrainCheck`는 readiness 태그에만 붙는다). 그러나 Field·DBWorker·NPCServer·CharacterInfo·Login은 웹 서버가 먼저 닫히므로 **readiness도 liveness도 503이 아니라 응답 없음**이 된다(Field는 위처럼 실행으로 확인했고 나머지 서버는 같은 구조라 도출했다. liveness 경로는 따로 찔러 보지 않았고 같은 웹 서버에 있으므로 같을 것이다). 앞단 입장에서 readiness 실패는 같은 결과(후보에서 제외)라 괜찮다. 문제는 liveness다. 오케스트레이터가 liveness 실패를 "죽은 프로세스"로 읽고 drain 도중에 프로세스를 죽이면 저장이 끊긴다. Gateway만 문서대로다(코드와 등록 순서에서 도출했고 실행으로 확인하지는 않았다). Gateway의 관리 리스너는 별도 `WebApplication`을 `IHostedService`로 감싼 것이라 맨 앞에 등록되어 맨 나중에 멈추고, 그래서 drain 내내 응답한다.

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

    public Task StopAsync(CancellationToken token) => _app?.StopAsync(token) ?? Task.CompletedTask;
```
*`SharedObservability/AdminEndpointHost.cs:26-41`*

(`AdminEndpointHost`가 자기 DI를 가져 `IHostApplicationLifetime`이 리스너 자신의 것이 되는 문제는 `HostLifetime` 래퍼로 풀었다. 같은 파일의 주석을 참고하라.) 다른 서버도 Gateway처럼 별도 관리 리스너를 두거나, drain을 웹 서버가 닫히기 전의 단계(예: `ApplicationStopping` 콜백)로 옮기면 문서대로 될 것이다(제안이며 시험하지 않았다). 어느 쪽이든 이 장의 범위 밖의 변경이다. 불일치는 25.7절 표에 적는다.

> **고친 뒤(O2).** 저장소는 두 번째 방법을 택했다. `ServiceDrainService`가 `IHostedLifecycleService`를 구현하고 마무리를 `StopAsync`가 아니라 **`StoppingAsync`**에서 한다(`SharedObservability/ServiceDrain.cs`). .NET 호스트는 종료할 때 어떤 서비스의 `StopAsync`도 부르기 전에 모든 서비스의 `StoppingAsync`를 먼저 부르므로, 웹 서버(Kestrel)·게임 루프·DB 큐가 모두 살아 있는 채로 drain이 돈다. 위 관찰("종료 요청 직후 readiness가 응답 없음")은 고치기 전이다. **[직접 실행]** 고친 뒤 `AddServiceDrain`·`AddDrainCheck`·`AddServiceDrainHandler`를 붙인 임시 웹 서버(drain 3초)에 종료를 걸고 0.7초 간격으로 찔렀다: `0.1s live 200 / ready 503`, `0.9s live 200 / ready 503`, `1.7s ...`, `2.4s ...`가 drain이 끝날 때까지 이어졌다. 실제 Field 프로세스로는 Redis가 없어 다시 확인하지 못했다. 순서 자체는 단위 시험 `ServiceDrainOrderTests`가 고정한다(drain이 다른 호스트 서비스의 `StopAsync`보다 먼저 끝나는지). 같은 변경으로 마무리 실패·시한 초과 시 프로세스 종료 코드가 2가 된다(W8의 일부: 마무리가 실패해도 종료 코드 0이던 것은 고쳤고, `BackgroundService` 자체가 죽는 경우의 0은 그대로다).

#### 새 손님은 어떻게 막히는가

`ServiceDrainService`의 첫 줄이 `BeginDrain`이다.

```csharp
public sealed class ServiceDrainState
{
    private int _draining;

    public bool IsDraining => Volatile.Read(ref _draining) != 0;

    /// <summary>처음 호출한 쪽에만 true를 준다. 종료 절차를 두 번 돌리지 않기 위한 것이다.</summary>
    public bool BeginDrain() => Interlocked.Exchange(ref _draining, 1) == 0;
}
```
*`SharedObservability/ServiceDrain.cs:16-24`*

`Interlocked.Exchange(ref _draining, 1) == 0`은 **처음 부른 쪽에만 `true`**를 준다. 종료 신호가 겹쳐도(두 번째 `StopApplication`) drain이 두 번 돌지 않는다. `IsDraining`은 `Volatile.Read`라 어느 스레드에서 읽어도 최신 값이다. 이 값을 읽는 코드는 두 곳이다.

```csharp
    public async Task<FieldJoinResponse> JoinAsync(FieldJoinRequest request, CancellationToken token)
    {
        // 종료 중인 Field는 새 손님을 받지 않는다. Gateway는 Full을 다른 Field로 옮길 근거로 쓴다.
        if (_drain.IsDraining)
            return new FieldJoinResponse { Result = (int)FieldAdmissionResult.Full, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
        var existing = await OnLoopAsync(() => _registry.TryGetJoin(request, out var response) ? response : null, token);
        if (existing is not null) return existing;
```
*`FieldServer/World/FieldRuntime.cs:84-90`*

`JoinAsync`는 drain 중이면 `Full`로 거절한다(주석: Gateway가 다른 Field로 옮길 근거로 쓴다). 다른 한 곳은 맵 전이 준비(`PrepareTransferAsync`, `FieldRuntime.cs:1068`)로 같은 방식으로 `false`를 돌려준다. **Gateway에는 이런 거절 코드가 없다.** `ServiceDrainState`를 읽는 곳이 readiness 점검뿐이다(`grep -rn IsDraining`). Gateway의 새 접속은 앞단이 readiness를 보고 끊어 주기를 기대하는 구조다. drain 도중에 도착한 로그인은 코드가 막지 않는다. 25.4.5절과 25.7절에서 다시 다룬다.

#### 접속자를 하나씩 저장한다

이제 Field가 drain을 시작한다.

```csharp
    public async Task DrainAsync(CancellationToken token)
    {
        var entries = await OnLoopAsync(() => _world.Players
            .Select(player => (player.Admission.GatewayInstanceId, player.Admission.AdmissionId, player.Admission.CharacterId)).ToArray(), token);
        var failed = 0;
        foreach (var (gatewayInstanceId, admissionId, characterId) in entries)
        {
            if (await LeaveAsync(gatewayInstanceId, admissionId, token)) continue;
            failed++;
            _logger.LogError("Drain failed to save a character. Character={CharacterId} Admission={AdmissionId}", characterId, admissionId);
        }

        _logger.LogInformation("Field drained. Characters={Count} Failed={Failed}", entries.Length, failed);
    }
```
*`FieldServer/World/FieldRuntime.cs:1264-1277`*

세 단계다. ① 루프 스레드에 일을 넣어(`OnLoopAsync`) 접속자 목록을 **복사본**(`ToArray()`)으로 받는다. ② 그 복사본을 `foreach`로 돌며 `LeaveAsync`를 **하나씩 `await`한다**. ③ 실패한 수를 센다.

- **복사본**이 핵심이다. `await`를 건너는 `foreach`가 원본 컬렉션을 직접 돌면 그 사이 다른 코드가 목록을 바꿔 `InvalidOperationException`이 난다(25.6절). 월드 컬렉션은 루프 스레드만 만지므로 복사도 루프 안에서 한다.
- **직렬**이다. 한 번에 한 명씩 저장하고 반납한다. 빠르지만 DBWorker가 느려지면 N배로 느려진다(25.4.1절).
- `LeaveAsync`가 `false`를 돌려주면 세고 로그를 남긴다. "조용히 잃는 것이 가장 나쁘다"(주석). 단 **예외는 잡지 않는다.** 한 명의 예외가 나머지의 저장을 건너뛰게 한다(표 E3).

한 명을 내보내는 `LeaveAsync`는 이미 앞에서 봤다(25.3.2절). 월드에서 빼고 `SaveAndReleaseAsync`로 넘어간다.

```csharp
    private async Task<bool> SaveAndReleaseAsync(PlayerState player, Task<bool>? inFlight, Func<PlayerSave> createSave, CancellationToken token)
    {
        if (inFlight is not null) { try { await inFlight; } catch (OperationCanceledException) { } }
        var save = await OnLoopAsync(createSave, token);
        if (!await PersistAsync(player, save, token))
        {
            _metrics.LeaveSaveFailed();
            _logger.LogError("Final save failed before release. Character={CharacterId} progress since the last periodic save is lost.", player.Admission.CharacterId);
        }
        var released = await _dbWorker.ReleaseAsync(save, token);
        return released.Result == 0;
    }
```
*`FieldServer/World/FieldRuntime.cs:1394-1405`*

- **진행 중인 주기 저장을 먼저 기다린다**(1396행). 기다리지 않고 최종 저장을 보내면 같은 캐릭터의 저장이 둘이 되어 버전이 충돌한다. 단위 테스트가 이것을 고정한다(`진행_중인_주기_저장을_기다린_뒤_최신_버전으로_저장하고_반납한다`).
- 이어서 **루프에 일을 넣어 최신 저장본을 만든다**(1397행). 월드 상태를 읽는 일이라 루프만 할 수 있다.
- **최종 저장이 실패해도 반납은 한다.** 1398~1402행이 실패를 기록하고(`LeaveSaveFailed`, "progress since the last periodic save is lost"), 1403행의 `ReleaseAsync`는 그 결과와 무관하게 실행된다. 단위 테스트(`마지막_저장이_실패해도_lease를_반납한다`)가 이것을 고정한다. lease를 쥔 채 죽으면 다른 Field가 한동안 이 캐릭터를 열지 못하기 때문이다.
- 반납의 성공 여부(`released.Result == 0`)가 `LeaveAsync`의 반환값이고, 그것이 `DrainAsync`의 `Failed` 집계가 된다.

한 명의 흐름을 레인과 시한까지 그리면 이렇다.

```mermaid
sequenceDiagram
  autonumber
  participant D as DrainAsync
  participant L as 게임 루프
  participant Q as DbOperationProcessor
  participant W as DBWorker
  D->>L: OnLoopAsync 월드에서 빼기
  L-->>D: 캐릭터와 진행 중 저장 Task
  D->>Q: 진행 중 저장이 끝나기를 기다린다
  D->>L: OnLoopAsync 저장본 만들기
  D->>Q: SaveAsync (입장 레인)
  Q->>W: POST save (시한 3초)
  W-->>Q: 결과 또는 시간 초과
  D->>Q: ReleaseAsync (입장 레인)
  Q->>W: POST release (시한 3초)
  Note over D: 저장이 실패해도 반납은 시도한다
```

주기 저장이 같은 요청을 만드는 방식도 알아 두자. `BeginPeriodicSave`는 Task를 **딕셔너리에 보관만** 하고(`_savesInFlight[admissionId] = PersistAsync(...)`), 퇴장 때 `await inFlight`로 읽는다.

```csharp
    private void BeginPeriodicSave(PlayerState player, PlayerSave save, CancellationToken token)
    {
        var admissionId = player.Admission.AdmissionId;
        _savesInFlight[admissionId] = PersistAsync(player, save, token, tracksInFlight: true);
    }

    private async Task<bool> PersistAsync(PlayerState player, PlayerSave save, CancellationToken token, bool tracksInFlight = false)
    {
        var saved = await _dbWorker.SaveAsync(save, tracksInFlight ? DbLane.Save : DbLane.Admission, token);
        if (saved.Result == 0 && saved.Data is not null)
        {
            _commands.Enqueue(() => CompleteSave(player, save, saved.Data, tracksInFlight, token));
            return true;
        }
        _commands.Enqueue(() => CompleteSave(player, save, null, tracksInFlight, token));
        _metrics.SaveFailed(saved.Result);
        _logger.LogWarning("Player runtime save failed. Character={CharacterId} Result={Result}", player.Admission.CharacterId, saved.Result);
        return false;
    }
```
*`FieldServer/World/FieldRuntime.cs:1351-1369`*

`PersistAsync`가 돌려주는 Task의 예외는 `LeaveAsync`가 읽을 때까지 아무도 보지 않는다. `_dbWorker.SaveAsync`가 결과 코드로 돌려주는 실패(`DatabaseFailure` 등)는 위 코드가 처리하지만 **그 밖의 예외**(저장 응답이 JSON이 아닌 경우의 `JsonException`)는 이 Task를 예외로 끝낸다. 25.4.3절에서 이 경로를 실험한다.

정상 상태의 종료는 빠르다. 위 실제 실행의 로그다.

```text
# 정상 종료 (접속자 1명, DBWorker 정상)  field.out.log 발췌
2026-10-22 15:08:30.457 +09:00 [INF] [field-world-1-map-1] [] Drain started. ReadinessGraceMs=500
2026-10-22 15:08:31.136 +09:00 [INF] [field-world-1-map-1] [] Field drained. Characters=1 Failed=0
2026-10-22 15:08:31.137 +09:00 [INF] [field-world-1-map-1] [] Drain finished.
```
*같은 실행의 `field.out.log`. 종료 요청 뒤 0.8초 만에 프로세스가 끝났다(유예 0.5초 + 저장 0.2초).*

`Characters=1 Failed=0`이 성공 판정이다.

### 25.3.6 정상 종료 따라가기: Gateway·NPCServer·DBWorker·배포 스크립트

#### Gateway

Gateway의 drain은 Field와 다른 일을 한다. Gateway는 캐릭터 상태가 아니라 **접속자를 안전하게 내려보내는 것**이 일이다.

```csharp
    public async Task DrainAsync(CancellationToken token)
    {
        await admissions.DrainAsync(Notify, token);
        foreach (var (sessionId, _) in connections.Snapshot()) connections.Close(sessionId);
    }
```
*`GatewayServer/Handlers/GatewayDrainService.cs:22-26`*

실제 일은 `FieldAdmissionProcessor.DrainAsync`가 하고, 끝나면 남은 연결을 모두 닫는다. 그 안을 보자.

```csharp
    public async Task DrainAsync(Action<string, bool> notify, CancellationToken token)
    {
        var drained = 0;
        var handedOver = new List<FieldAdmissionCommand>();

        foreach (var sessionId in _active.Keys.ToArray())
        {
            if (!_active.TryRemove(sessionId, out var command)) continue;
            // 이어받을 수 있으면 캐릭터를 월드에 그대로 둔 채 넘긴다. 저장도 재입장도 없다.
            if (TrySaveHandover(command))
            {
                notify(sessionId, true);
                _connections.Close(sessionId);
                handedOver.Add(command);
                continue;
            }

            notify(sessionId, false);
            if (EnqueueLeave(command)) drained++;
            else _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
        }

        // 끊긴 채 돌아오기를 기다리던 입장도 같이 넘긴다. 알릴 상대가 없을 뿐 사정은 같다.
        foreach (var resumeToken in _detached.Keys.ToArray())
        {
            if (!_detached.TryRemove(resumeToken, out var detached)) continue;
            if (TrySaveHandover(detached.Command)) handedOver.Add(detached.Command);
            else ReleaseDetached(detached.Command);
        }

        drained += await WaitForHandoverAsync(handedOver, token);

        while (Volatile.Read(ref _pendingLeaves) > 0 && !token.IsCancellationRequested) await Task.Delay(50, token);
        _logger.LogInformation("Gateway admissions drained. Sessions={Count} HandedOver={HandedOver} Remaining={Remaining}",
            drained, handedOver.Count, Volatile.Read(ref _pendingLeaves));
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:298-333`*

```mermaid
flowchart TD
  S["GatewayDrainService.DrainAsync"] --> A["활성 세션을 하나씩 꺼낸다<br/>(키 목록을 ToArray로 복사)"]
  A --> H{"TrySaveHandover가<br/>성공했나"}
  H -->|"예"| H1["접속자에게 인계 안내<br/>연결을 닫고<br/>인계 목록에 담는다"]
  H -->|"아니오"| H2["서버 종료 안내<br/>EnqueueLeave:<br/>워커가 Field에 leave 호출"]
  H1 --> W["WaitForHandoverAsync<br/>최대 8초, 250ms마다<br/>갱신 거절로 인계 확인"]
  H2 --> P["_pendingLeaves가 0이 될 때까지<br/>50ms마다 확인"]
  W --> P
  P --> C["남은 연결을 모두 닫는다"]
```

- `_active.Keys.ToArray()`(303행)와 `_detached.Keys.ToArray()`(321행)로 **복사한 뒤** 돌고, 하나씩 `TryRemove`로 꺼낸다. 다른 스레드(타이머의 갱신 등)가 같은 딕셔너리를 만져도 안전한 방식이다.
- 인계(handover)가 가능한 세션은 캐릭터를 월드에 **그대로 둔 채** Redis에 기록을 남기고 다른 Gateway가 이어받게 한다(11장). 저장도 재입장도 없다. 못 하는 세션은 `EnqueueLeave`로 워커 큐에 퇴장을 넣는다.
- 328행의 `WaitForHandoverAsync`는 인계된 입장이 실제로 이어받힐 때까지 기다린다. 그동안 **계속 lease를 갱신한다**(없으면 종료하는 순간 갱신이 멈춰 Field가 15초 뒤 걷어간다). 시한(`HandoverWaitSeconds`, 기본 8초, 0~30으로 제한) 안에 아무도 집지 않으면 인계 기록을 지우고 정식 퇴장으로 바꾼다.
- 330행의 **카운터와 폴링**이 "처리 중인 퇴장이 끝났는가"의 답이다. `_pendingLeaves`는 `EnqueueLeave`에서 `Interlocked.Increment`하고 워커의 `finally`에서 `Decrement`한다. 폴링 사이의 대기가 `Task.Delay(50, token)`이므로 **시한 토큰이 취소되면 폴링도 끝난다.** 이 `Task.Delay`가 취소로 끝나면 `OperationCanceledException`이 위로 올라가 `ServiceDrainService`가 "cut short" 로그를 남긴다(`ServiceDrain.cs:54-58`).

인계 대기의 본문도 읽자.

```csharp
    private async Task<int> WaitForHandoverAsync(List<FieldAdmissionCommand> handedOver, CancellationToken token)
    {
        var deadline = _time.GetTimestamp();
        var wait = TimeSpan.FromSeconds(Math.Clamp(_options.HandoverWaitSeconds, 0, 30));
        while (handedOver.Count > 0 && _time.GetElapsedTime(deadline) < wait && !token.IsCancellationRequested)
        {
            await Task.Delay(250, token);
            handedOver.RemoveAll(command =>
            {
                if (RenewOne(command) && _tokens.Renew(command.User.AccountId, command.User.AccountOwnerToken)) return false;
                _logger.LogInformation("Admission taken over by another Gateway. Character={CharacterId}", command.User.CharacterId);
                return true;
            });
        }

        var drained = 0;
        foreach (var command in handedOver)
        {
            _handover.Discard(_options.WorldId, command.ResumeToken);
            if (EnqueueLeave(command)) drained++;
            else _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
        }
        return drained;
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:362-385`*

`RemoveAll` 안에서 `RenewOne`(동기 HTTP, 최대 3초)과 `_tokens.Renew`(동기 Redis)를 부른다. `async` 메서드 안이지만 이 구간은 **블로킹 호출**이고 토큰을 볼 수 없다. 시한이 지나도 한 호출은 끝까지 간다(표 C8). 그리고 366행의 조건에 `!token.IsCancellationRequested`가 있어 루프를 빠져나오면 아래 `foreach`(378행)가 남은 인계를 정식 퇴장으로 바꾼다. 반면 368행의 `Task.Delay(250, token)`이 **취소로 던지면 이 정리 단계를 건너뛴다.** 어느 쪽이 먼저 오는가에 따라 남은 인계가 퇴장 처리되기도, 처리되지 않기도 한다. 처리되지 않으면 Field 쪽 lease 만료(15초)가 회수한다.

Gateway의 `StopAsync`는 이 모든 것이 끝난 뒤에 불린다.

```csharp
    public Task StopAsync(CancellationToken cancellationToken)
    {
        // 미인증 정리 타이머 -> 네트워크 -> Redis 스레드 -> 패킷 스레드 순으로 멈춰 남은 작업을 흘려보낸다.
        _authTimeout.Stop();
        Stop();
        _redis.Stop();
        _fieldAdmissionProcessor.Dispose();
        _dispatcher.Stop();
        _logger.LogInformation("게이트웨이 종료");
        return Task.CompletedTask;
    }
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:118-128`*

**동기**로 순서대로 멈춘다. 타이머, 네트워크, Redis 스레드, 입장 워커(`Dispose` 안에서 최대 3초씩 `Join`, `FieldAdmissionProcessor.cs:916`), 패킷 스레드(`Join`에 시한이 없다, `PacketDispatcher.cs:126`) 순서다. 시한 토큰 `cancellationToken`을 받지만 쓰지 않는다. 패킷 처리기가 멈춰 있으면 `Stop()`이 끝나지 않고 호스트의 30초가 잘라 낸다(표 B6).

Gateway의 등록 순서는 이 흐름을 받쳐 준다.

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

네트워크 → Field 링크 → 구독 3개 → 게임 로그 → drain 순이다. drain이 가장 먼저 멈추고, 그 시점에는 네트워크와 작업 스레드가 아직 살아 있다. 관리 리스너(`AddAdminEndpoints`)는 이보다 훨씬 앞(`GatewayServer/Program.cs:49`)에 등록되어 있다.

#### NPCServer와 DBWorker

NPCServer와 DBWorker에는 별도의 drain 작업이 없다.

```csharp
    builder.Services.AddSingleton<NpcLoop>();
    builder.Services.AddHostedService(services => services.GetRequiredService<NpcLoop>());
    builder.Services.AddServiceDrainHandler(readinessGrace: TimeSpan.FromMilliseconds(500));
```
*`NPCServer/Program.cs:65-67`*

`AddServiceDrainHandler(readinessGrace: 500ms)`는 drain 함수 없이 **readiness를 내리고 0.5초 기다리는 것**만 한다. NPCServer의 진짜 마무리는 앞서 본 `NpcLoop`의 `finally`(lease 반납)다. DBWorker는 유예 2초(`DBWorkerServer/Program.cs:82`) 뒤 `GameLogWriter`가 마지막으로 큐를 비운다. DBWorker도 `ServiceHeartbeat`를 가진다(`DBWorkerServer/Program.cs:64`).

#### 배포 스크립트

서버 밖의 순서는 스크립트가 정한다. `Stop-Deployment.ps1`은 서비스에 순위를 매긴다.

```powershell
function Get-DrainRank {
    param([string]$Service)
    switch ($Service) {
        "gateway" { 0 }
        "field"   { 1 }
        "npc"     { 2 }
        "db-worker" { 3 }
        "character-info" { 4 }
        "login" { 5 }
        default { 6 }
    }
}
```
*`tools/deploy/Stop-Deployment.ps1:35-46`*

Gateway(0) → Field(1) → NPC(2) → DBWorker(3) → CharacterInfo(4) → Login(5)다. 그런데 이 순위로 **무엇을 하는가**가 중요하다.

```powershell
    foreach ($record in ($records | Where-Object { -not [string]::IsNullOrWhiteSpace($_.ShutdownUrl) } | Sort-Object { Get-DrainRank $_.Service })) {
        $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
        if ($null -eq $process) { continue }
        $internalKey = Get-ShutdownKey $record.Service
        if ([string]::IsNullOrWhiteSpace($internalKey)) {
            $message = "Shutdown key for $($record.Service) is not set; $($record.Name) will be terminated without draining."
            Write-Warning $message
            $drainFailures.Add($message)
            continue
        }
        try {
            Invoke-WebRequest -Uri $record.ShutdownUrl -Method Post -Headers @{ "X-Internal-Key" = $internalKey; "X-Internal-Caller" = "ops" } `
                -UseBasicParsing -TimeoutSec 5 | Out-Null
        }
        catch {
            $message = "Graceful shutdown request failed for $($record.Name): $($_.Exception.Message)"
            Write-Warning $message
            $drainFailures.Add($message)
            continue
        }
        if ($process.WaitForExit($DrainTimeoutSeconds * 1000)) { Write-Host "$($record.Name) drained and exited." }
        else {
            $message = "$($record.Name) did not exit within $DrainTimeoutSeconds seconds. It will be terminated."
            Write-Warning $message
            $drainFailures.Add($message)
        }
    }
```
*`tools/deploy/Stop-Deployment.ps1:61-87`*

**지금의 스크립트는 하나씩 기다린다.** 61행의 `foreach`는 순위 순서대로 프로세스 하나에 종료 요청(POST)을 보내고, 그 프로세스가 끝나기를 `WaitForExit`로 기다린 뒤(81행) 다음 서비스로 간다. 서비스마다 종료 키도 다르다(`Get-ShutdownKey`, `MMORPG_SHUTDOWN_KEY_FIELD` 등). 키가 없으면 그 서비스는 drain 없이 마지막에 강제로 멈추고 실패 목록에 오른다.

이렇게 고치기 전에는 요청 루프와 기다림 루프가 둘로 나뉘어 있었다. 요청만 순위대로 연달아 보내고 기다림은 한꺼번에 했으므로, Gateway와 Field(그리고 DBWorker까지)가 **거의 동시에** drain을 시작했다. 파일 맨 위 주석("Field의 마지막 저장과 NPC의 lease 반납이 DBWorker보다 먼저 끝나야 한다")은 순서대로 끝나기를 의도한 것인데, 실제로는 시작만 순서대로였다. 이 장의 실험 결과와 합치면 다음이 도출된다(코드 도출, 이 조합의 재현은 하지 않았다). Gateway가 인계하지 못한 세션을 Field에 `leave`로 보낼 때 Field의 웹 서버는 이미 닫혔을 수 있고, 그 호출은 실패하며, DBWorker가 Field의 마지막 저장보다 먼저 닫히면 저장이 실패한다. 18장 18.5절이 실행으로 찾은 `Failed=1`이 이 설명과 이어진다. 지금 스크립트는 이 순서 문제를 없앴다. 파일 안의 주석도 "한꺼번에 요청하면 DBWorker 가 Field 의 마지막 저장보다 먼저 닫혀 저장이 실패한다"고 이유를 적는다.

남은 한계가 둘 있다. 첫째, 스크립트는 Field가 `Failed=`로 보고하는 저장 실패를 읽지 못한다. 종료가 끝났다는 것(`WaitForExit`)만 안다. 둘째, 서비스 하나의 대기 시한(`-DrainTimeoutSeconds`, 기본 60초)은 호스트의 30초보다 길어 호스트 시한이 먼저 끝나는 구조 그대로다. 서비스가 순서대로 기다리므로 전체 종료는 서비스 수만큼 시간이 더해질 수 있다.

### 25.3.7 기대한 순서와 실제 순서

흔히 정상 종료를 "서비스 등록 해제 → 새 입장 거절 → 진행 중 일 완료 → 저장 → lease 반납 → 프로세스 종료"로 그린다. 이 저장소의 코드와 대조한다.

| 단계 | 기대한 순서 | 이 저장소의 실제 | 근거 |
| --- | --- | --- | --- |
| 1 | 서비스 등록 해제 | **마지막**이다. `ServiceHeartbeat.StopAsync`가 맨 뒤에 `Withdraw`한다. 종료 중에도 등록이 살아 있어 Gateway가 계속 이 Field로 입장을 보낼 수 있고, Field가 `Full`로 거절한다(코드에서 도출) | 25.3.4절, `ServiceHeartbeat.cs:49-54` |
| 2 | 새 입장 거절 | Field는 `BeginDrain` 직후부터(`JoinAsync`, `PrepareTransferAsync`). Gateway는 **코드 거절이 없고** readiness로 앞단이 막기를 기대한다 | `FieldRuntime.cs:87`, `:1068`, `grep IsDraining` |
| 3 | 진행 중 일 완료 | Field는 `DrainAsync`가 직렬로 캐릭터마다. 이미 진행 중인 주기 저장은 `await inFlight`로 기다린다. Gateway는 `_pendingLeaves` 폴링 | 25.3.5·25.3.6절 |
| 4 | 저장 | `SaveAndReleaseAsync`의 `PersistAsync`. 실패해도 다음 단계로 간다 | `FieldRuntime.cs:1398-1402` |
| 5 | lease 반납 | 같은 함수의 `ReleaseAsync`(writer lease). Gateway는 Redis 계정 lease를 `Release`한다 | `FieldRuntime.cs:1403`, `FieldAdmissionProcessor.cs:651` |
| 6 | 프로세스 종료 | 호스트가 나머지 서비스를 역순으로 멈추고 반환한다. 30초 시한이 앞의 단계가 쓴 시간까지 합쳐 센다 | 25.3.4절 실험 1 |

1번이 가장 눈에 띄게 다르다. 등록을 먼저 지우면 Gateway가 이 Field를 후보에서 곧바로 뺄 수 있다. 이 저장소는 그렇게 하지 않고, 대신 `Full` 응답과 readiness에 맡긴다. Gateway가 `Full`을 받으면 다른 Field로 옮기는지(주석은 "Gateway는 Full을 다른 Field로 옮길 근거로 쓴다")는 이 장에서 확인하지 않았다.


---

## 25.4 실패했을 때 일어나는 일

정상 경로는 25.3절에서 따라갔다. 이 절은 **시한이 모자라거나, 의존 대상이 멈추거나, 취소가 일 중간에 닿을 때** 실제로 무슨 일이 일어나는지를 직접 서버를 띄워 확인한다. 다섯 가지를 본다.

### 25.4.1 DBWorker가 멈춘 채로 종료하면: 30초가 모자란다

종료 시점에 DBWorker가 응답하지 않는다면(프로세스가 멈췄거나 DB가 막혔다면) Field의 `DrainAsync`는 어떻게 되는가. 실제 FieldServer와 DBWorkerServer를 띄워 시험했다(실행 확인). Redis는 WSL에서 6396 포트로, DBWorker는 6397, Field는 6398·6399로 띄웠고 데이터베이스는 SQLite를 임시 폴더에 새로 만들었다. 접속자 6명은 Gateway 없이 DBWorker의 내부 API로 캐릭터를 만들고 Field의 `/internal/field/join`을 직접 불러 입장시켰다. 그런 다음 **DBWorker 프로세스를 정지**(`NtSuspendProcess`)시켰다. 프로세스는 살아 있어 TCP 연결은 받아들이지만 응답은 하지 않는다. 마지막으로 Field에 종료 요청을 보냈다.

```powershell
$db = Start-One "dbworker" "DBWorkerServer" "DBWorkerServer\bin\Debug\net10.0\DBWorkerServer.dll" "http://127.0.0.1:$dbPort"
$field = Start-One "field" "FieldServer" "FieldServer\bin\Debug\net10.0\FieldServer.dll" "http://127.0.0.1:$fieldPort"
"started: db=$($db.Id) field=$($field.Id)"
try {
    $ci = $keys["CharacterInfo__Worlds__0__InternalKey"]
    $gw = $keys["Gateway__FieldInternalKey"]
    $defaults = (Api "http://127.0.0.1:$dbPort/internal/characters/defaults" "character-info" $ci @{ WorldId = 1 }).data
    for ($n = 1; $n -le $Characters; $n++) {
        $c = @{ Nickname = "drain$n"; BodyType = $defaults.bodyType; ClassCode = $defaults.classCode; Eye = $defaults.eye; HairStyle = $defaults.hairStyle; Mustache = $defaults.mustache; Cloak = $defaults.cloak; Pants = $defaults.pants; Dress = $defaults.dress; Armor = $defaults.armor; Helmet = $defaults.helmet }
        $created = Api "http://127.0.0.1:$dbPort/internal/characters/create" "character-info" $ci @{ WorldId = 1; AccountId = 100 + $n; RequestId = [Guid]::NewGuid().ToString("N"); Character = $c }
        $characterId = $created.data
        $join = Api "http://127.0.0.1:$fieldPort/internal/field/join" "gateway" $gw @{
            GatewayInstanceId = ([Guid]::NewGuid().ToString("N")); SessionId = "s$n"; AdmissionId = ([Guid]::NewGuid().ToString("N")); AccountId = 100 + $n; CharacterId = $characterId
            NickName = "drain$n"; WorldId = 1; ChannelId = 1; MapId = 1; AccountAdmissionId = ([Guid]::NewGuid().ToString("N")); RouteEpoch = 1 }
        "join $n -> character=$characterId result=$($join.result)"
    }

    if ($Scenario -eq "suspended") {
        Add-Type -Namespace Nt -Name Api -MemberDefinition '[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h);'
        [Nt.Api]::NtSuspendProcess($db.Handle) | Out-Null
        "DBWorker suspended at $(Get-Date -Format HH:mm:ss.fff)"
    }
```
*실험용 코드(저장소에 없다): `real-drain.ps1` 50~71행*

기대값은 코드에서 먼저 계산된다. 캐릭터마다 `LeaveAsync`가 하는 DB 호출은 저장 한 번과 반납 한 번이고, 각각 `HttpClient.Timeout` 3초에 끊긴다. 최악의 경우 앞서 진행 중이던 주기 저장을 기다리는 3초가 더해져 **캐릭터 하나에 최대 9초**다. 호스트 시한이 30초이므로 서너 명이면 시한을 넘는다. 실제 결과는 다음과 같았다.

```text
# DBWorker를 멈춘 채 접속자 6명을 종료 — field.out.log 발췌(주기 저장 실패 경고는 뺐다)
2026-10-22 15:11:40.118 +09:00 [INF] [field-world-1-map-1] [] Drain started. ReadinessGraceMs=500
2026-10-22 15:11:44.175 +09:00 [ERR] [field-world-1-map-1] [] Final save failed before release. Character=1 progress since the last periodic save is lost.
2026-10-22 15:11:47.188 +09:00 [ERR] [field-world-1-map-1] [] Drain failed to save a character. Character=1 Admission=da9ab614f69c4a97a6fc2d9598a9fbc9
2026-10-22 15:11:53.177 +09:00 [ERR] [field-world-1-map-1] [] Final save failed before release. Character=2 progress since the last periodic save is lost.
2026-10-22 15:11:56.187 +09:00 [ERR] [field-world-1-map-1] [] Drain failed to save a character. Character=2 Admission=21313d4b40b541f38ee9978dc8d51e36
2026-10-22 15:11:59.278 +09:00 [ERR] [field-world-1-map-1] [] Final save failed before release. Character=3 progress since the last periodic save is lost.
2026-10-22 15:12:02.292 +09:00 [ERR] [field-world-1-map-1] [] Drain failed to save a character. Character=3 Admission=168bdeb3a7ba47359beeeb2a85376e62
2026-10-22 15:12:05.385 +09:00 [ERR] [field-world-1-map-1] [] Final save failed before release. Character=4 progress since the last periodic save is lost.
2026-10-22 15:12:08.400 +09:00 [ERR] [field-world-1-map-1] [] Drain failed to save a character. Character=4 Admission=4beb64aa08574cbfa93ec192840bf5e8
2026-10-22 15:12:10.109 +09:00 [ERR] [field-world-1-map-1] [] Drain was cut short by the shutdown timeout. Some state may not have been saved.
```
*실행 출력(실험 7 `suspended`, 접속자 6명). `field.out.log`에서 주기 저장 실패 경고를 뺀 발췌다. `Drain started`부터 마지막 줄까지 정확히 30.0초다.*

![30초 시한과 캐릭터당 6~9초: 측정한 타임라인](../images/ch25-drain-budget.svg)

읽을 것은 다섯 가지다.

1. **시한은 정확히 30.0초에 도달했다.** `Drain started`(15:11:40.118)와 `cut short`(15:12:10.109)의 차이가 29.99초다. 호스트가 만든 하나의 토큰이 `Task.Delay`나 `WaitAsync`를 끊고 `OperationCanceledException`이 `ServiceDrainService`의 `catch`에 닿았다.
2. **처리된 것은 네 명뿐이다.** 다섯째와 여섯째는 시도조차 못 했다. 직렬 `foreach`의 구조 때문이다.
3. 캐릭터 1은 저장 단계 약 3.6초(유예 0.5초 이후), 반납 단계 약 3.0초다. 캐릭터 2는 저장 단계가 **6.0초**로 길다. 로그의 간격으로 본 추정은 이렇다. 그 캐릭터는 **진행 중이던 주기 저장**(3초 시간 초과)을 먼저 기다린 뒤 최종 저장(3초)을 보냈다(`await inFlight`, 1396행). 코드에서 도출한 설명이고 단계별 시각을 따로 찍어 확인하지는 않았다.
4. **네 명 모두 `Final save failed`**다. 마지막 저장이 없으므로 마지막 주기 저장 이후의 진행은 사라진다. 이 상태에서도 반납(`ReleaseAsync`)은 시도했지만 DBWorker가 멈춰 있으니 실패했다. writer lease는 DB의 만료 시각까지 남는다.
5. 이 모든 실패가 **3초에 한 번씩** 정직하게 끝났다는 점이 `HttpClient.Timeout`의 몫이다. 시간 초과가 없었다면 첫 캐릭터의 `await`에서 30초 내내 멈췄을 것이다.

같은 구조를 프로세스 없이 단위 수준에서 재현했다(25.3.2절의 `FieldRuntimeFixture` 사용, 실험 3-2). 저장에 응답하지 않는 가짜 DBWorker에 접속자 1명을 두고 300ms 뒤 취소되는 토큰으로 `DrainAsync`를 불렀다.

```csharp
    // 실험 3-2: 종료 시한(토큰)이 지나면 DrainAsync가 중간에 끊긴다. 끊긴 캐릭터는 반납되지 않는다.
    [Fact]
    public async Task 시한이_지난_drain은_반납_없이_끊긴다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();
        fixture.Handler.HoldSaves = true;                                        // DBWorker가 저장에 답하지 않는다
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var draining = fixture.Runtime.DrainAsync(deadline.Token);
        var pumping = Task.Run(async () => { while (!draining.IsCompleted) { fixture.Runtime.RunTick(fixture.Time.GetTimestamp()); await Task.Delay(5); } });
        var error = await Record.ExceptionAsync(() => draining);
        await pumping;
        output.WriteLine($"DrainAsync 결과: {error?.GetType().Name}, 반납 횟수={fixture.Handler.ReleaseCount}, DB 소유자={fixture.Handler.Owner}");
        fixture.Handler.AllowSave.TrySetResult(true);
    }
```
*실험용 코드(저장소에 없다): `exp3/AsyncExperiments.cs` 27~42행*

```text
DrainAsync 결과: TaskCanceledException, 반납 횟수=0, DB 소유자=field:admission
```
*실행 출력(실험 3-2).*

`DrainAsync`는 `TaskCanceledException`으로 끝났고 반납은 0번, DB 소유자는 그대로다. 실제 실행과 같은 결과를 CI 안에서 몇 백 ms로 낼 수 있다는 점이 이 조립기의 가치다. 다만 **저장소의 단위 테스트에는 이 경로가 없다.** `DrainAsync`·`ServiceDrainService`·`GatewayDrainService`·`ObservedTask`를 직접 부르는 테스트는 `tests/`에 한 건도 없다(`grep -rlE "ServiceDrain|DrainAsync|ObservedTask|[.]Observe[(]" tests`, 0건). 퇴장과 저장의 규칙(`FieldRuntimeLeaveTests`)은 있지만 **그것을 접속자 수만큼 반복하는 종료 절차**는 검증되지 않는다.

**판단.** 정상 상태에서는 접속자 수십 명이 0.x초에 끝난다(0.8초는 1명, 실행 확인. 8명은 `docs/operations-runbook.md`의 측정 기록 `Characters=8 Failed=0`이 있고 이 장에서 다시 재지 않았다). 약점은 **DBWorker가 느려질 때 시한 안에 못 끝난다**는 점이다. 직렬 `foreach` 하나가 원인이다. 상용에서는 캐릭터를 병렬로(레인 한계 안에서) 저장하고, 남은 시한에 비례해 시도하며, 못 한 캐릭터는 로컬 저널에 남겨 다음 기동 때 복구한다. 25.7절에서 정리한다.

### 25.4.2 Redis가 5초 멈추면 서버가 내려간다

가장 의외의 발견이다. 등록소의 **심장 박동**은 5초마다(TTL 15초의 3분의 1) 자기 등록을 Redis에 갱신한다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        registry.Announce(Current());
        logger.LogInformation("Service announced. Role={Role} Service={ServiceId} Channel={ChannelId}",
            registration.Role, registration.ServiceId, registration.ChannelId);
        using var timer = new PeriodicTimer(Lifetime / 3);
        try
        {
            while (await timer.WaitForNextTickAsync(token)) registry.Announce(Current());
        }
        catch (OperationCanceledException) { }
    }
```
*`SharedDiscovery/ServiceHeartbeat.cs:29-40`*

루프는 `OperationCanceledException`만 잡는다. 그 안의 `Announce`를 보자.

```csharp
    public void Announce(ServiceRegistration registration)
    {
        if (!registration.IsValid()) throw new InvalidOperationException("Service registration is invalid.");
        var payload = JsonSerializer.Serialize(registration, SerializerOptions);
        var reached = 0;
        foreach (var connection in connections.All)
        {
            try
            {
                var database = connection.GetDatabase();
                database.StringSet(DetailKey(registration.WorldId, registration.Role, registration.ServiceId), payload, Lifetime);
                database.SetAdd(IndexKey(registration.WorldId, registration.Role), registration.ServiceId);
                reached++;
            }
            catch (RedisException exception)
            {
                logger.LogWarning(exception, "Service announce failed on one registry endpoint. Service={ServiceId}", registration.ServiceId);
            }
        }

        // 한 곳도 받지 못했다면 그것은 "등록소가 통째로 없다"는 뜻이라 로그의 무게가 다르다.
        if (reached == 0) logger.LogError("Service announce reached no registry endpoint. Service={ServiceId}", registration.ServiceId);
    }
```
*`SharedDiscovery/ServiceRegistry.cs:42-64`*

`Announce`는 등록소 Redis 각각에 `StringSet`을 **동기로** 부르고 `catch (RedisException)`으로 잡는다. 한 곳이 실패해도 나머지로 계속하려는 의도다(주석). 그런데 이 `catch`는 **StackExchange.Redis의 시간 초과 예외를 잡지 못한다.**

```text
[   39ms t2 ] StackExchange.Redis.RedisTimeoutException
[   41ms t2 ] System.TimeoutException
[   41ms t2 ] System.SystemException
[   41ms t2 ] System.Exception
[   41ms t2 ] System.Object
[   41ms t2 ] RedisTimeoutException은 RedisException인가? False
```
*실행 출력(실험 2 `redistype`). `RedisTimeoutException`은 `RedisException`이 아니라 `TimeoutException`의 자식이다.*

동기 호출의 기본 시간 초과는 5초다. Redis가 그보다 오래 응답하지 않으면 `RedisTimeoutException`이 `Announce`를 빠져나와 `ServiceHeartbeat.ExecuteAsync`를 끝내고, 25.3.1절에서 본 대로 **호스트가 멈춘다.** 실제로 재현했다(실행 확인). Redis가 클라이언트 명령을 12초간 받지 않게(`CLIENT PAUSE 12000 ALL`) 하고 Field와 DBWorker를 지켜봤다.

```text
# Redis CLIENT PAUSE 12000 — field.out.log 발췌
2026-10-22 15:45:16.091 +09:00 [INF] [field-world-1-map-1] [] Service announced. Role=field Service=field-world-1-map-1 Channel=1
2026-10-22 15:45:26.111 +09:00 [ERR] [field-world-1-map-1] [] BackgroundService failed
StackExchange.Redis.RedisTimeoutException: Timeout performing SETEX (5000ms), next: SETEX service:1:field:field-world-1-map-1, inst: 0, qu: 0, qs: 1, aw: False, bw: Inactive, rs: ReadAsync, ws: Idle, 
2026-10-22 15:45:26.113 +09:00 [FTL] [field-world-1-map-1] [] The HostOptions.BackgroundServiceExceptionBehavior is configured to StopHost. A BackgroundService has thrown an unhandled exception, and t
StackExchange.Redis.RedisTimeoutException: Timeout performing SETEX (5000ms), next: SETEX service:1:field:field-world-1-map-1, inst: 0, qu: 0, qs: 1, aw: False, bw: Inactive, rs: ReadAsync, ws: Idle, 
2026-10-22 15:45:26.130 +09:00 [INF] [field-world-1-map-1] [] Drain started. ReadinessGraceMs=500
2026-10-22 15:45:26.657 +09:00 [INF] [field-world-1-map-1] [] Field drained. Characters=0 Failed=0
2026-10-22 15:45:26.657 +09:00 [INF] [field-world-1-map-1] [] Drain finished.
# 같은 시각 dbworker.out.log
2026-10-22 15:45:24.601 +09:00 [ERR] [db-worker-world-1] [] BackgroundService failed
# 실행 스크립트 출력
started: db=87788 field=115188 at 15:45:16.319
redis CLIENT PAUSE 12000 at 15:45:18.351
field exit code=0 dbworker exit code=0
field exited=True dbworker exited=True after 12.4 s
```
*실행 출력(실험 5). 같은 Redis를 쓰는 Field와 DBWorker가 모두 내려갔다.*

- Redis를 멈춘 지 6.3초(DBWorker)와 7.8초(Field) 만에(첫 갱신 시도가 5초 시간 초과를 겪고) 두 프로세스의 `BackgroundService failed`가 찍혔다. 예외는 `ServiceRegistry.cs:52`의 `StringSet`에서 났다.
- 이어 호스트가 정지하고 drain이 돈다(`Drain started` → `Field drained. Characters=0`). 접속자가 있었다면 저장은 시도됐을 것이다. DB는 Redis와 무관하기 때문이다. 하지만 **서버는 사라진다.** 접속자의 연결은 끊긴다.
- 두 프로세스의 **종료 코드는 0**이다. 기동 스크립트나 오케스트레이터가 비정상 종료에만 재시작하는 정책이면 되살아나지 않는다. 심장 박동을 올리는 서버는 Field·DBWorker·NPCServer 셋(`AddServiceDiscovery` 호출처)이므로 NPCServer도 같은 운명이다(코드에서 도출).
- 코드 주석은 `ServiceHeartbeat` 위에서 "Redis가 잠깐 흔들려 한 번을 놓쳐도 등록이 사라지지 않고"라고 쓴다. **한 번을 놓치는 것이 아니라 프로세스가 내려간다.** 시한이 5초를 넘는 순간 단일 Redis 장애가 서버 정지로 번진다. 이 실험과 개발 기본 구성처럼 등록소가 게임 Redis와 같은 Redis를 쓰면 게임 Redis 한 대에 의존하는 약점([10장](../part3-entry/ch10-gateway-field-entry.md) 10.5절)과 합쳐진다.

고치는 방법은 단순하다. `catch (Exception exception) when (exception is RedisException or TimeoutException)`로 범위를 넓히거나, 루프의 한 회차 전체를 `try/catch`로 감싼다(`AdmissionCleanupService`와 같은 관용구). 수정은 이 장의 범위가 아니다. 약점으로 표 T9와 E1에 적고 25.7절의 "찾은 약점"에 올렸다.

> **고침 (2026-10-23)**: `ServiceRegistry`의 `Announce`·`Withdraw`·조회 `catch`를 `RedisException or TimeoutException`으로 넓혀 시간 초과가 심장 박동 루프를 끝내지 않게 했다. 아울러 `ServiceDrain.AddServiceDrainHandler`가 `BackgroundFailureExitCodeService`를 함께 등록해, 백그라운드 서비스가 예외로 끝나 호스트가 멈추면 종료 코드를 3(`BackgroundServiceFailedExitCode`)으로 남긴다(drain 실패 코드 2가 이미 있으면 덮어쓰지 않는다). 종료 코드 규약은 0 정상, 1 처리되지 않은 예외, 2 drain 실패, 3 백그라운드 서비스 실패다. Redis를 실제로 멈춰 다시 확인하지는 못했다(Redis가 떠 있지 않았다). 위 서술과 실험 출력은 고치기 전의 것이다.

같은 원인이 Gateway의 `PartyStore.Find`, `InstanceStore.Refresh`, `RedisTokenStore.MarkOnline`에도 있다(표 E2). 이 중 타이머 스레드에서 호출될 수 있는 경로(`RenewOnce`의 `MaintainDetached`)는 앞서 본 `catch` 없는 타이머 콜백과 만나, 프로세스를 죽일 수 있다. 이 연결은 두 실험(예외 계층, 타이머 크래시)과 코드에서 **도출한 것이고 재현하지 않았다.**

### 25.4.3 보관만 한 Task의 예외

25.3.5절에서 주기 저장 Task를 딕셔너리에 보관만 한다고 했다. 이 Task가 예외로 끝나면 누가 아는가. 저장 응답이 JSON이 아니라면(프록시의 오류 HTML 페이지 같은 경우) `ReadFromJsonAsync`가 `JsonException`을 던진다. `DbWorkerClient.PostRequestAsync`는 `HttpRequestException`과 시간 초과성 취소만 잡으므로(앞의 코드) 이 예외는 `PersistAsync`의 Task를 예외로 끝낸다. 그 뒤를 단위 수준에서 시험했다(실험 3-3, 실행 확인). 가짜 DBWorker가 첫 번째 저장에 HTML을 돌려주게 했다.

```csharp
    // 실험 3-3: 저장 응답이 JSON이 아니면(프록시 오류 페이지 등) 주기 저장 Task가 예외로 끝난다. 누가 보는가.
    [Fact]
    public async Task 주기_저장_작업의_예외는_퇴장에서야_드러난다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();
        fixture.Handler.MalformedSaveNumber = 1;
        fixture.Time.Advance(PlayerState.SaveOffset(fixture.Admission.CharacterId, TimeSpan.FromSeconds(5)));
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());                    // 주기 저장 시작
        await Task.Delay(200);
        for (var i = 0; i < 3; i++) { fixture.Time.Advance(TimeSpan.FromSeconds(6)); fixture.Runtime.RunTick(fixture.Time.GetTimestamp()); await Task.Delay(50); }
        output.WriteLine($"주기 저장 3틱 뒤: 저장 요청 수={fixture.Handler.SaveCount} (1에서 멈추면 이 캐릭터의 주기 저장이 멈춘 것)");

        var leaving = fixture.Runtime.LeaveAsync(fixture.Admission.GatewayInstanceId, fixture.Admission.AdmissionId, CancellationToken.None);
        var error = await Record.ExceptionAsync(async () => { await fixture.PumpAsync(leaving); });
        output.WriteLine($"퇴장 결과: {error?.GetType().Name ?? "예외 없음"}, 반납 횟수={fixture.Handler.ReleaseCount}, DB 소유자={fixture.Handler.Owner}");
    }
```
*실험용 코드(저장소에 없다): `exp3/AsyncExperiments.cs` 44~60행*

```text
주기 저장 3틱 뒤: 저장 요청 수=1 (1에서 멈추면 이 캐릭터의 주기 저장이 멈춘 것)
퇴장 결과: JsonException, 반납 횟수=0, DB 소유자=field:admission
```
*실행 출력(실험 3-3).*

- 주기 저장이 **한 번 시작된 뒤 다시 시작되지 않는다**(저장 요청 수가 1에서 멈췄다). 실패한 Task가 `_savesInFlight`에 남아 있으므로 그 캐릭터는 "저장 진행 중"으로 간주된다. 완료 처리(`CompleteSave`)가 큐에 들어가지 않아 해제도 안 된다. 5초마다 하던 저장이 **조용히 멈춘다.**
- 퇴장에서야 `JsonException`이 드러난다. `await inFlight`는 `OperationCanceledException`만 삼키므로(`FieldRuntime.cs:1396`) 이 예외가 `LeaveAsync` 밖으로 나가고 **반납은 실행되지 않았다**(`반납 횟수=0`, DB 소유자 유지).
- 로그에는 그 사이 아무 경고도 없다. 이 Task를 `Observe`로 감쌌다면 첫 실패가 곧바로 기록되었을 것이다.

발생 조건이 좁다(응답이 JSON이 아님). 그러나 서버 사이 HTTP에서는 로드 밸런서나 프록시가 끼는 순간 현실적인 입력이다. 표 F5, E4에 약점으로 적었다. `DrainAsync`에서 이 캐릭터의 `LeaveAsync`가 던지면 **나머지 접속자가 건너뛰어진다**(표 E3). 단위 테스트에 이 경로는 없다.

### 25.4.4 강제 종료하면 무엇이 남는가

정상 종료의 반대편이다. 프로세스를 죽이면(`Stop-Process`, 전원 차단, OOM) drain은 전혀 돌지 않는다. 남는 것을 모아 보면, **모든 항목에 만료 시각이 있고 안전망이 있다.** 새로 실험하지 않고 코드와 설정, 앞 장의 실행 기록에서 모았다.

| 남는 것 | 어디에 | 얼마나 남나 | 누가 치우나 | 근거 |
| --- | --- | --- | --- | --- |
| 캐릭터 writer lease | MySQL/SQLite `CharacterRuntime` | 마지막 저장·갱신 뒤 `WriterLeaseSeconds`(20초) | 만료 뒤 다른 Field의 `acquire`가 가져간다 | `DBWorkerServer/appsettings.json`, 18장 |
| 마지막 주기 저장 이후의 진행 | 사라진다 | 최대 `SaveIntervalSeconds`(5초). 사망은 긴급 저장으로 즉시 | 되돌릴 방법 없음 | `FieldOptions.cs`, 12장 |
| 계정 lease | Redis `online-account:{계정}` | Gateway가 5초마다 갱신. 갱신이 멈추면 TTL 20초 | 만료 | 10장 실습 3(기대값) |
| Field의 입장 등록(`AdmissionRegistry`) | Field 프로세스 메모리 | 프로세스와 함께 사라진다. 재시작한 Field는 모른다 | 새 입장이 처음부터 시작 | 10장 |
| 서비스 등록 | Redis `service:{월드}:{역할}:{id}` | TTL 15초(`ServiceRegistry.Lifetime`) | 만료. 그 사이 Gateway의 라우트 표가 죽은 Field를 가리킨다 | `ServiceRegistry.cs:31` |
| 게임 로그 큐 | Field·Gateway 메모리 4096줄, DBWorker 메모리 8192줄 | 1초 분량과 큐 잔량 | 없음(유실 허용, 지표로 드러냄) | `GameLogClient.cs:34`, `GameLogWriter.cs:31` |
| NPC 맵 lease | DB | 만료까지. 17장은 강제 종료 후 약 19초 뒤 두 번째 NPCServer가 epoch 2로 인계한 것을 실측했다 | 다른 NPCServer | [17장](../part4-field/ch17-npc.md) |
| 진행 중인 DB 트랜잭션 | DB | 커밋 전이면 롤백된다. 커밋 후 응답만 잃었으면 영수증이 남는다 | 재시도가 영수증에 닿는다 | 28장 |

이 표에서 두 가지가 읽힌다. 하나, **정상 종료가 지키려는 것은 두 가지**다. 마지막 주기 저장 이후의 진행(최대 5초)과 lease를 만료까지 기다리게 하는 시간(20초)이다. 다른 항목은 정상 종료여도 어차피 사라진다. 둘, 강제 종료가 **데이터를 망가뜨리지는 않는다.** 저장은 DB 트랜잭션이고 lease에는 만료가 있어, 최악의 경우는 "5초 전으로 돌아가고 20초 동안 접속이 안 된다"다. 이 설계가 "정상 종료가 실패해도 안전해야 한다"는 [AGENTS.md](../../AGENTS.md)의 요구를 지킨다.

### 25.4.5 종료 중에 들어오는 일, 그리고 루프가 죽을 때

세 가지가 남는다.

**1. Gateway에는 새 접속 거절이 없다.** Gateway가 drain에 들어간 뒤에도 TCP 접속과 `LoginRequest`는 처리된다. `ServiceDrainState`를 읽는 곳이 readiness 점검뿐이라서다(`grep -rn IsDraining`). drain이 이미 `_active`를 훑은 뒤에 새로 활성화된 입장은 `Leave` 대상에서 빠지고, 이어지는 `connections.Close`가 연결을 닫는다. 그 입장은 Field 쪽에서 갱신이 끊겨 만료 정리(15초)가 회수한다. 정확히 이런 경쟁이 일어나는지는 재현하지 않았다. 코드에서 도출한 가능성이다.

**2. 게임 루프가 죽으면 drain은 시한까지 기다린다.** [12장 12.5절](../part4-field/ch12-tick-loop.md)에서 본 대로 `RunTick`에 `try/catch`가 없어 틱의 예외는 `FieldRuntime.ExecuteAsync`를 끝낸다(실험 4가 보인 `StopHost` 경로). 그러면 호스트가 정지에 들어가 `DrainAsync`가 불리지만, `DrainAsync`의 첫 줄이 `OnLoopAsync`다. **그 일감을 꺼내 갈 루프가 이미 없다.** 일감은 큐에 남고 `completion.Task.WaitAsync(token)`은 시한 30초가 끝날 때까지 기다린다. 이때 접속자는 저장되지 않고 lease는 만료로만 회수된다. 12장 12.5.3절의 결론과 같다. 이 장에서는 재현하지 않았다. 앞의 25.4.1절 실험처럼 직접 보려면 `RunTick` 안에서 임시로 예외를 던져 보면 된다(25.8절 도전 과제).

**3. 시한은 서비스마다가 아니라 전체 하나다.** 25.3.4절 실험이 보였다. 한 서비스가 시한을 다 쓰면 뒤 서비스의 마무리는 버려진다. 이 저장소에서 가장 뒤에 있는 마무리는 `ServiceHeartbeat`의 등록 해제다. 그것이 잘리면 등록이 TTL 15초 동안 남아 Gateway의 라우트 표가 죽은 Field를 가리킨다.


---

## 25.5 이 저장소의 async 위험 전수조사

지금까지는 한 곳씩 따라갔다. 이제 **서버 코드 전체를 훑어** 같은 질문을 던진다. 어디서 Task를 기다리지 않고, 어디서 동기로 막고, 어디서 취소가 끊기는가. 조사는 `grep` 결과로 시작하고, 표에 올린 **모든 위치를 실제 파일에서 열어 확인했다.**

### 25.5.1 조사 방법과 건수

대상은 서버 프로젝트(`LoginServer`, `CharacterInfoServer`, `GatewayServer`, `FieldServer`, `NPCServer`, `DBWorkerServer`)와 공통 라이브러리(`Shared*`)다. `tests/`, `tools/`, `TestClient/`, 책과 문서는 뺐다. 아래 명령을 저장소 루트에서 돌리면 같은 숫자를 얻는다(25.8절에 실행 형태를 적었다).

```text
grep -rn "async void"                         # async void
grep -rnE "ConfigureAwait|CancelAfter"        # 컨텍스트 지정과 호출 단위 시한
grep -rnE "GetAwaiter[(][)][.]GetResult|[.]Wait[(]|Thread[.]Sleep"   # 동기 블로킹 대기
grep -rn "_http.Send(request"                 # 동기 HttpClient 호출
grep -rn "[.]Observe[(]"                       # 기다리지 않는 Task의 관측
grep -rnE "Task[.]Run|new Thread[(]|new Timer[(]"   # 전용 스레드와 타이머
grep -rn "PeriodicTimer"                      # 루프형 서비스
grep -rn "CancellationToken.None"             # 취소를 일부러 끊는 곳
```

| 찾은 것 | 건수 | 비고 |
| --- | ---: | --- |
| `async void` | 0 | 실험으로 이것이 프로세스를 끝낸다는 것을 확인했다(25.3.1절) |
| `ConfigureAwait` | 0 | 컨텍스트가 없는 환경이라 쓸 일이 없다 |
| `CancelAfter` | 0 | 호출 단위 시한은 전부 `HttpClient.Timeout` |
| Task를 `.Result`로 읽는 서버 코드 | 0 | `TestClient`에 2건이 있으나 완료 상태를 먼저 확인한다 |
| `GetAwaiter().GetResult()` | 6 | Gateway 5건(`FieldAdmissionProcessor`), Login 1건(기동 시) |
| 블로킹 `Task.Wait()`·`Thread.Sleep` | 0 | `SemaphoreSlim.Wait(0)`이 1건 있으나 기다리지 않는다 |
| 동기 `HttpClient.Send` | 9 | 모두 Gateway `FieldAdmissionProcessor` |
| `Thread.Join` | 3 | 패킷 스레드·Redis 스레드는 시한이 없고, 입장 워커는 3초 |
| `new Thread(` | 3 | 입장 워커 2개, 패킷 샤드, Redis 처리기 |
| `Task.Run` | 1 | 이상 행동 보고 |
| `.Observe(` 호출 | 11 | 정의 1건은 별도 |
| Task를 보관만 하는 곳 | 1 | `_savesInFlight` |
| `new Timer(` | 2 | 미인증 정리, lease 갱신 |
| `PeriodicTimer` | 12 | 루프형 서비스 |
| `CancellationToken.None` | 10 | `tools/`의 1건은 제외 |
| `lock` 안의 `await` | 0 | 컴파일러가 막는다(25.6.3절) |

`TestClient`에는 `_ = SendMoveAsync(...)`처럼 **관측 없이 Task를 버리는 코드가 15곳** 있다. 이것은 서버가 아니라 클라이언트 쪽이라 표에서 뺐지만, 같은 약점이다. 이동 전송이 실패해도 클라이언트는 알 수 없다.

### 25.5.2 항목표

판단 열의 말은 이렇게 읽는다. **허용**은 이유가 있고 안전망이 있다. **약점**은 25.7절의 목록에 올렸다. **주의**는 현재는 문제가 없지만 조건이 바뀌면 문제가 된다. 번호 접두어는 범주(F 기다리지 않음, B 블로킹, C 취소, T 타이머·콜백, E 예외 범위)다. 위치는 `파일:줄`이며 모두 열어서 확인했다.

#### F. 기다리지 않는 Task (13행)

| 번호 | 위치 | 무엇 | 위험 | 판단 |
| --- | --- | --- | --- | --- |
| F1 | `FieldServer/Networking/FieldGameServer.cs:37` | Gateway 링크 하나를 맡는 `ServeAsync`를 띄워 놓고 다음 접속을 받는다 | `ServeAsync`가 모든 예외를 스스로 잡으므로 `Observe`는 두 번째 안전망이다 | 허용 |
| F2 | `FieldServer/Networking/FieldGameServer.cs:111` | 클라이언트 패킷 하나마다 Task를 띄운다. 수신 루프가 DB 왕복을 기다리지 않게 하려는 것이다 | 같은 세션의 두 요청이 겹쳐 진행될 수 있다. 순서는 루프 큐가 지키고 이 Task는 지키지 않는다 | 허용(의도). 순서와 상한은 26장 |
| F3 | `FieldServer/World/FieldRuntime.cs:1300` | 기동 때 능력치·스킬·NPC 표를 배경에서 읽는다 | 3회 시도가 모두 실패해도 로그 한 줄뿐이고 서버는 기본값으로 계속 돈다. readiness에 반영되지 않는다 | 약점 |
| F4 | `FieldServer/World/FieldRuntime.cs:1470-1475` | 이상 행동 기록을 DBWorker에 올린다(`CancellationToken.None`) | 실패해도 게임에는 영향이 없고 `Observe`가 기록을 남긴다. 종료 때는 끊길 수 있다 | 허용(의도) |
| F5 | `FieldServer/World/FieldRuntime.cs:1354` | 주기 저장 Task를 사전에 보관만 한다. 퇴장 때만 `await`한다 | 저장 응답이 JSON이 아니면 Task가 예외로 끝나고 누구도 보지 않는다. 그 캐릭터의 주기 저장이 멈추고 퇴장이 예외를 던진다(실험 3-3) | 약점 |
| F6 | `GatewayServer/Field/FieldGameConnectionManager.cs:213` | Field가 요청한 맵 전이를 조정자 Task로 띄운다 | 전이 도중 종료되면 그 Task는 기다려지지 않는다. 마무리는 18장의 예약 만료와 취소에 맡긴다 | 허용(의도). 종료 시 한계가 있다 |
| F7 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs:630-632` | 채널 변경 실패를 알리며 원래 Field의 전이 취소를 요청한다 | 알림이 먼저 가고 취소는 비동기로 뒤따른다. 실패는 기록된다 | 허용 |
| F8 | `GatewayServer/Handlers/MoveInputHandler.cs:23-24` | 이동 입력마다 Field 링크 전송 Task를 띄운다 | 링크 쓰기는 `_sendLock`으로 직렬화된다. 순서가 어긋나도 입력 순번으로 방어한다(14장) | 허용 |
| F9 | `GatewayServer/Handlers/EquipmentHandler.cs:24-25` | 장비 요청을 Field로 전달 | 전달 실패는 로그만 남고 클라이언트는 응답을 기다리다 포기한다 | 허용. 클라이언트 재시도에 의존 |
| F10 | `GatewayServer/Handlers/FieldRequestHandler.cs:42-43` | 스킬·상점·퀘스트 등 요청을 Field로 전달 | F9와 같다 | 허용. 클라이언트 재시도에 의존 |
| F11 | `GatewayServer/Handlers/SocialHandler.cs:54` | 친구·길드 명령을 DBWorker에 묻는다 | 토큰이 없고 `HttpClient.Timeout` 3초만 시한이다. 응답이 늦으면 샤드 스레드 밖에서 보낸다 | 허용 |
| F12 | `GatewayServer/Handlers/SocialHandler.cs:99` | 랭킹 조회 | F11과 같다 | 허용 |
| F13 | `GatewayServer/Field/FieldGameConnectionManager.cs:155` | 링크 수신·핑 루프 중 먼저 끝난 쪽만 `await`하고 진 쪽은 기다리지 않는다 | 진 쪽이 닫힌 스트림에서 취소 외의 예외로 끝나면 읽히지 않는다(실험 2 `whenany`가 같은 구조를 재현) | 주의 |

#### B. 동기 블로킹 (9행)

| 번호 | 위치 | 무엇 | 위험 | 판단 |
| --- | --- | --- | --- | --- |
| B1 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs:704`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:725`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:747`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:765` | 입장·재개·인계·퇴장 HTTP를 `HttpClient.Send`로 동기 호출(입장 워커 스레드 2개와 종료 중 호출) | 느린 Field 하나가 워커 둘을 3초씩 붙잡는다. 종료 시한이 이 호출을 끊지 못한다(`HttpClient.Timeout` 3초가 상한) | 약점. 10장 10.5절에 이미 기록 |
| B2 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs:803`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:862` | lease 갱신 HTTP(5초 타이머의 풀 스레드, 종료 중 `WaitForHandoverAsync`에서도) | async 메서드 안에서 동기 HTTP를 부르므로 그 연속 실행이 풀 스레드를 최대 3초씩 점유한다 | 주의 |
| B3 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs:429`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:455`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:492` | 운영 명령(텔레포트·새로고침)과 파티 명단 전달 | Redis 구독 콜백 스레드에서 동기 HTTP. 느리면 그 구독의 다음 메시지가 밀린다 | 허용. 운영 명령은 드물다 |
| B4 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs:706`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:727`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:749`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:805`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:864` | `ReadFromJsonAsync`를 동기로 기다린다 | `HttpClient.Send`는 본문까지 버퍼링한 뒤 돌아오므로 이 대기는 곧바로 끝난다(도출). 컨텍스트가 없어 교착은 없다 | 허용하되 이유를 주석으로 남겨야 한다 |
| B5 | `LoginServer/Infrastructure/MasterData/MasterDataProvider.cs:35` | 기동 때 마스터 데이터를 읽으며 `OpenReadAsync`를 동기로 기다린다 | 기동 1회뿐이고 ASP.NET Core에는 컨텍스트가 없다 | 허용 |
| B6 | `GatewayServer/Networking/PacketDispatcher.cs:126`<br/>`GatewayServer/Redis/RedisProcessor.cs:76` | 정지 때 작업 스레드를 시한 없이 `Join`한다 | 처리기가 멈춰 있으면 `StopAsync`가 끝나지 않고 호스트 시한(30초)이 잘라낸다 | 주의 |
| B7 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs:916` | 입장 워커 정지에는 3초 상한을 둔다 | B6과 달리 시한이 있다. 모범에 가깝다 | 허용 |
| B8 | `GatewayServer/Handlers/LoginHandler.cs:108`<br/>`GatewayServer/Redis/RedisTokenStore.cs:104` | 샤드 스레드에서 동기 Redis 호출(`Release`) | Redis가 느리면 같은 샤드의 세션 전체가 기다린다. 스레드 모델은 24장 | 주의 |
| B9 | `DBWorkerServer/DbRequestLimiter.cs:9` | `SemaphoreSlim.Wait(0)`: 기다리지 않고 자리가 없으면 거절 | 블로킹이 아니라 배압 장치다(26장) | 허용 |

#### C. 취소의 누락과 끊김 (9행)

| 번호 | 위치 | 무엇 | 위험 | 판단 |
| --- | --- | --- | --- | --- |
| C1 | `GatewayServer/Field/FieldGameConnectionManager.cs:213`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:632`<br/>`GatewayServer/Handlers/MoveInputHandler.cs:23`<br/>`GatewayServer/Handlers/EquipmentHandler.cs:24`<br/>`GatewayServer/Handlers/FieldRequestHandler.cs:42` | 전이·취소 통지·이동·장비·요청 전달에 `CancellationToken.None` | 종료나 링크 끊김이 이 Task를 취소하지 않는다. 링크 오류나 `HttpClient.Timeout`으로 끝난다 | 허용(의도). 종료 때 마무리를 기다려 주지는 않는다 |
| C2 | `FieldServer/World/FieldRuntime.cs:297`<br/>`FieldServer/World/FieldRuntime.cs:1473` | 사망 긴급 저장과 이상 행동 보고에 `CancellationToken.None` | 긴급 저장은 시작되면 끝까지 가야 해서 의도적이다. 이상 보고는 유실 허용 | 허용(의도) |
| C3 | `DBWorkerServer/GameLogWriter.cs:74`<br/>`SharedObservability/GameLogClient.cs:72`<br/>`NPCServer/Simulation/NpcLoop.cs:106` | 종료 직전 마무리(게임 로그 마지막 비움, NPC lease 반납)에 새 토큰 | 이미 취소된 토큰으로는 마무리를 할 수 없어서 일부러 쓴다. 상한은 `HttpClient.Timeout`과 호스트 시한이다 | 허용(모범). 25.3.3에서 설명 |
| C4 | `FieldServer/Infrastructure/DbOperationProcessor.cs:105-112`<br/>`FieldServer/Infrastructure/DbOperationProcessor.cs:117` | 호출자 토큰을 큐 항목에 넣지 않고 기다리는 쪽에만 건다 | 호출자가 포기해도 큐에 든 DB 작업은 소비자가 나중에 실행한다(실험 3-1의 DB 쪽 짝) | 약점 |
| C5 | `FieldServer/World/FieldRuntime.cs:1417-1418` | `OnLoopAsync`도 기다림만 취소한다 | 취소 뒤에도 명령은 다음 틱에 실행된다. `LeaveAsync`는 월드에서 빠진 채 저장·반납이 안 남는다(실험 3-1) | 약점 |
| C6 | `LoginServer/Api/Controllers/LoginController.cs:24`<br/>`LoginServer/Infrastructure/CharacterInfo/CharacterInfoClient.cs:19` | 컨트롤러·서비스·저장소 전 계층에 토큰이 없다. 포트 인터페이스의 `token = default`가 누락을 가린다 | 클라이언트가 끊어도 DB·Redis·하위 HTTP는 끝까지 간다. 시한은 `HttpClient.Timeout`뿐이다 | 약점(단, 요청이 짧고 멱등) |
| C7 | `GatewayServer/Handlers/SocialHandler.cs:57`<br/>`GatewayServer/Handlers/SocialHandler.cs:102` | 친구·랭킹 처리 Task에 토큰이 없다 | 종료 때 이 Task를 취소할 방법이 없다. 3초 시한이 상한이다 | 허용 |
| C8 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs:307`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:371` | `DrainAsync` 안의 동기 단계는 토큰을 볼 수 없다 | 종료 시한이 지나도 동기 HTTP·Redis 호출 한 번은 끝까지 간다(최대 3초) | 주의 |
| C9 | 서버 코드 전체 검색 | `CancelAfter`·`CreateLinkedTokenSource(.., timeout)` 같은 호출 단위 시한이 서버 코드에 없다 | 시한은 전부 `HttpClient.Timeout`이 맡는다. HTTP가 아닌 일(Redis 동기 호출, 루프 안 작업)은 호출 단위 시한이 없다 | 사실 기록. 25.5.3절에서 판단 |

#### T. 타이머·콜백·루프의 예외 (11행)

| 번호 | 위치 | 무엇 | 위험 | 판단 |
| --- | --- | --- | --- | --- |
| T1 | `GatewayServer/Networking/AuthTimeoutMonitor.cs:42`<br/>`GatewayServer/Networking/AuthTimeoutMonitor.cs:46-67` | 미인증 정리 타이머. 콜백 전체를 `try/catch`로 감싼다 | 없음. 타이머 콜백의 미처리 예외는 프로세스를 죽인다(실험 2) | 모범 |
| T2 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs:111`<br/>`GatewayServer/Handlers/FieldAdmissionProcessor.cs:123` | lease 갱신 타이머. `try/finally`만 있고 `catch`가 없다 | `MaintainDetached`의 `RefreshInstanceSlot`이 `RedisTimeoutException`을 던지면 타이머 스레드에서 프로세스가 죽는다(도출) | 약점 |
| T3 | `GatewayServer/Handlers/FieldAdmissionProcessor.cs:677`<br/>`GatewayServer/Networking/PacketDispatcher.cs:167`<br/>`GatewayServer/Redis/RedisProcessor.cs:92` | 전용 스레드 루프 3개(입장 워커·패킷 샤드·Redis 처리기)는 항목마다 `try/catch` | 한 항목의 예외가 스레드를 끝내지 않는다 | 모범 |
| T4 | `GatewayServer/Handlers/ChatSubscriber.cs:52`<br/>`GatewayServer/Handlers/OpsSubscriber.cs:55`<br/>`GatewayServer/Handlers/PartySubscriber.cs:50` | Redis 구독 콜백 3개는 `try/catch` | 없음 | 모범 |
| T5 | `FieldServer/World/FieldRuntime.cs:1303-1306`<br/>`FieldServer/AdmissionCleanupService.cs:12-14` | Field의 루프 서비스 둘. 정리 서비스는 회차마다 잡고, 게임 루프(`RunTick`)는 잡지 않는다 | `RunTick` 예외는 `ExecuteAsync`를 끝내 호스트를 멈춘다(12장 12.5절) | 선택(계속 돈다/멈춘다)이 문서화되지 않았다(12장). 저장 없이 종료되는 점은 약점 |
| T6 | `DBWorkerServer/GameLogWriter.cs:68-70`<br/>`DBWorkerServer/OperationReceiptCleanup.cs:68-70`<br/>`DBWorkerServer/RankingService.cs:182-183` | DBWorker 루프 서비스 셋은 회차마다 예외를 잡는다 | 없음 | 모범 |
| T7 | `LoginServer/Infrastructure/Discovery/ScalingWatcher.cs:46-47` | 증설 판단 루프는 회차마다 잡는다 | 없음 | 모범 |
| T8 | `GatewayServer/Field/FieldRouteDiscovery.cs:44-45`<br/>`GatewayServer/Field/FieldGameConnectionManager.cs:160` | 라우트 탐색과 Field 링크 재접속 루프는 회차마다 잡는다 | 없음 | 모범 |
| T9 | `SharedDiscovery/ServiceHeartbeat.cs:37` | 등록소 심장 박동 루프에 `OperationCanceledException` 말고는 `catch`가 없다 | Redis 동기 호출이 5초 안에 못 끝나면 `RedisTimeoutException`이 루프를 끝내고 호스트가 멈춘다(실험 5로 재현) | 약점(높음) |
| T10 | `SharedObservability/GameLogClient.cs:96` | 게임 로그 전송 루프는 HTTP 예외만 잡는다 | 그 밖의 예외(직렬화 등)는 루프를 끝내 호스트를 멈춘다. 가능성은 낮다 | 주의 |
| T11 | `NPCServer/Simulation/NpcLoop.cs:77` | 맵별 루프가 취소 말고는 잡지 않는다 | DBWorker 응답은 결과 코드로 받으므로 예외 가능성은 낮지만, 예외가 나면 NPCServer 전체가 멈춘다 | 주의 |

#### E. 예외를 잡는 범위 (5행)

| 번호 | 위치 | 무엇 | 위험 | 판단 |
| --- | --- | --- | --- | --- |
| E1 | `SharedDiscovery/ServiceRegistry.cs:56` | `catch (RedisException)`은 `RedisTimeoutException`을 잡지 못한다(`TimeoutException` 계열, 실험으로 확인) | T9의 원인. Redis가 5초 넘게 멈추면 심장 박동 루프가 끝난다 | 약점(높음) |
| E2 | `GatewayServer/Redis/InstanceStore.cs:101`<br/>`GatewayServer/Redis/PartyStore.cs:68`<br/>`GatewayServer/Redis/RedisTokenStore.cs:74` | Gateway의 Redis 저장소 3곳이 같은 범위만 잡는다 | 타이머·스레드 경로에서 Redis 시간 초과가 새어 나올 수 있다(T2와 같은 뿌리) | 약점 |
| E3 | `FieldServer/World/FieldRuntime.cs:1269-1274` | `DrainAsync`가 캐릭터마다 `try/catch`를 두지 않는다 | 한 캐릭터의 예외가 나머지의 저장·반납을 건너뛰게 한다(코드에서 도출) | 약점 |
| E4 | `FieldServer/World/FieldRuntime.cs:1396` | 진행 중 저장을 기다리다 `OperationCanceledException`만 삼킨다 | 그 Task가 다른 예외로 끝났으면 `LeaveAsync`가 던진다(실험 3-3) | 약점 |
| E5 | `SharedObservability/ServiceDrain.cs:54` | `ServiceDrainService`가 시한 초과만 잡는다 | drain 안의 다른 예외는 호스트가 나머지 서비스를 멈춘 뒤 모아 던진다(.NET 호스트의 기본 동작이며 이 장에서 확인하지 않았다) | 허용 |

### 25.5.3 표에서 읽은 것

![서버와 범주별 전수조사 항목 수](../images/ch25-survey-map.svg)

숫자가 가장 큰 칸은 Gateway의 "기다리지 않는 Task"(8)와 "동기 블로킹"(7)이다. 둘은 같은 뿌리를 가진다. Gateway는 **SuperSocketLite 위에서 스레드와 큐로 일을 나누는** 설계(10장, 24장)이고, 느린 일(Redis, HTTP)이 패킷 스레드를 막지 않게 전용 스레드에 동기 호출을 몰아 넣었다. 그 대가로 동기 블로킹이 한 파일에 모이고, 응답을 기다리지 않는 전달은 `Observe` Task가 되었다. 두 선택 모두 이유가 있고, **표의 판단은 대부분 "허용"**이다.

전체를 읽으면 네 가지가 보인다.

**1. 설계 규칙이 일관된 부분.** 루프형 서비스 대부분은 회차마다 예외를 잡고(T3~T8), 취소는 `when (token.IsCancellationRequested) { throw; }`로 가르며(25.3.1절), 기다리지 않는 Task는 한 함수(`Observe`)로 모았다. 마무리가 필요한 곳은 새 토큰을 쓴다(C3). 이것이 이 저장소가 "예외를 삼키되 사라지지는 않게" 한다는 방침이다.

**2. 규칙에서 빠진 곳이 가장 위험하다.** 같은 규칙을 어긴 곳이 곧 약점이다. 회차 예외 처리 규칙을 따르지 않는 루프형 서비스의 대표는 둘이다(게임 루프 `RunTick`, 심장 박동 `Announce`. `GameLogClient`와 `NpcLoop`는 일부만 잡는다). 앞의 것은 12장 12.5절이 "계속 도는가, 일부러 멈추는가"의 선택으로 설명했고 뒤의 것은 25.4.2절에서 서버를 내리는 것이 확인되었다. **예외 처리 규칙이 있어도 `catch`의 범위가 틀리면 같은 결과**다(E1, E2: `RedisException`이 `RedisTimeoutException`을 놓친다).

**3. 취소는 가장 약한 고리다.** 호출 단위 시한(`CancelAfter`)은 없고, 큐를 건너는 일에 호출자 토큰이 닿지 않으며(C4, C5), LoginServer는 전 계층에 토큰이 없다(C6). 지금까지 문제가 드러나지 않은 이유는 **모든 외부 호출에 3초 시한이 있고 연산이 멱등으로 설계되었기 때문**이다. 시한이 안전망이고 취소는 거의 쓰이지 않는다. 25.3.2절의 실험 3-1이 그 안전망의 가장자리를 보였다.

**4. 테스트가 없다.** 이 장에서 다룬 종료 경로(`DrainAsync`, `ServiceDrainService`, `GatewayDrainService`), `Observe`, 취소의 부분 완료는 단위 테스트가 한 건도 없다. 있는 것은 퇴장 저장 규칙(`FieldRuntimeLeaveTests` 2건), 루프의 명령 예외 격리(1건), DB 큐 레인 분리(2건) 등과 `tests/ImplementationChecks`의 시간 초과·큐 상한 점검이다. `Stop-Deployment.ps1 -StrictDrain`과 런북의 성공 판정(`Failed=0`)이 정상 조건의 drain을 확인하지만, DBWorker 정지처럼 **어긋난 상황의 drain**은 어디서도 시험하지 않는다.

---

## 25.6 async의 흔한 버그, 이 저장소는 어떻게 했나

위 전수조사를 흔한 버그 다섯 가지의 눈으로 다시 정리한다. 각각에 대해 **피한 방식**과 **못 피한 곳**을 구분한다.

### 25.6.1 데드락: `.Result`와 컨텍스트

`async` 메서드를 `.Result`나 `.Wait()`로 **동기로 기다리면** 데드락이 날 수 있다. 조건은 `SynchronizationContext`가 이어지는 코드를 **같은 스레드로 돌려보내려** 하는데, 그 스레드가 이미 `.Result`로 막혀 있는 경우다. 컨텍스트 하나를 직접 만들어 재현했다(실험 2 `deadlock`, 실행 확인).

```csharp
void Deadlock()
{
    var context = new SingleThreadContext();
    var done = new ManualResetEventSlim();
    context.Post(_ =>
    {
        Log("단일 스레드 컨텍스트 위에서 .Result로 기다린다");
        var task = AsyncPart();
        var finished = task.Wait(1500);       // 컨텍스트 스레드를 막고 기다린다
        Log("1.5초 기다린 결과 완료 여부=" + finished + " (false면 교착)");
        done.Set();
    }, null);
    done.Wait();
    static async Task AsyncPart() { await Task.Delay(50); }   // 뒤를 컨텍스트에 되돌리려 한다
}
```
*실험용 코드(저장소에 없다): `exp2/Program.cs` 139~153행*

```csharp
sealed class SingleThreadContext : SynchronizationContext
{
    private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback, object?)> _queue = new();
    public SingleThreadContext() { new Thread(Run) { IsBackground = true }.Start(); }
    public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));
    private void Run() { SetSynchronizationContext(this); foreach (var (d, s) in _queue.GetConsumingEnumerable()) d(s); }
}
```
*실험용 코드(저장소에 없다): `exp2/Program.cs` 185~191행*

```text
[   42ms t5 ] 단일 스레드 컨텍스트 위에서 .Result로 기다린다
[ 1561ms t5 ] 1.5초 기다린 결과 완료 여부=False (false면 교착)
```
*실행 출력. 1.5초를 기다려도 `AsyncPart`가 끝나지 않았다. 이어지는 코드는 컨텍스트 스레드로 돌아오려는데 그 스레드가 `Wait`로 막혀 있다.*

**이 저장소에서는 이 데드락이 일어나지 않는다.** ASP.NET Core와 Generic Host에는 컨텍스트가 없고, 이어지는 코드는 풀 스레드에서 실행된다(25.2.1절). 기다리는 쪽 스레드가 막혀 있어도 이어지는 쪽은 다른 풀 스레드를 쓰면 되기 때문이다. 대신 **다른 문제**가 있다. 막힌 풀 스레드는 일을 못 하고, 많아지면 풀이 새 스레드를 천천히 만드는 동안 **스레드 고갈**이 난다.

```csharp
async Task Starve()
{
    ThreadPool.SetMinThreads(2, 2);                  // 풀이 처음부터 만들어 두는 스레드를 2개로 줄인다(실험용)
    var tasks = Enumerable.Range(0, 64).Select(i => Task.Run(() => { Thread.Sleep(500); return i; })).ToArray();   // 스레드를 붙잡고 기다리는 일 64개
    var watch = Stopwatch.StartNew();
    await Task.WhenAll(tasks);
    Log($"스레드를 붙잡고 기다리는 일 64개(풀 최소 2개): {watch.ElapsedMilliseconds}ms (비동기라면 약 500ms)");
    watch.Restart();
    var asyncTasks = Enumerable.Range(0, 64).Select(i => Task.Run(async () => { await Task.Delay(500); return i; })).ToArray();
    await Task.WhenAll(asyncTasks);
    Log($"비동기로 기다리는 일 64개: {watch.ElapsedMilliseconds}ms");
}
```
*실험용 코드(저장소에 없다): `exp2/Program.cs` 171~182행*

```text
[ 2086ms t22] 스레드를 붙잡고 기다리는 일 64개(풀 최소 2개): 2037ms (비동기라면 약 500ms)
[ 2591ms t23] 비동기로 기다리는 일 64개: 504ms
```
*실행 출력(`starve`). 풀의 최소 스레드를 2로 줄이고(실험용) 0.5초 대기 64개를 돌렸다. 스레드를 붙잡으면 2.0초, 비동기로 기다리면 0.5초다.*

숫자는 환경에 따라 다르다. 요점은 **스레드를 붙잡는 대기는 풀이 감당할 수 있는 만큼만 동시에 진행된다**는 것이다. 이 저장소가 동기 호출을 쓰는 곳(표 B1~B4)은 대부분 **전용 스레드**(입장 워커, Redis 처리기)에 몰려 있어 풀을 오염시키지 않는다. 풀 스레드에서 동기로 부르는 곳은 B2(5초 타이머), B3(구독 콜백), 종료 중 `WaitForHandoverAsync`이고, 타이머는 동시에 하나(`_renewing` 플래그)만 돌아 풀을 고갈시키지 않는다. B4의 `GetAwaiter().GetResult()`는 `HttpClient.Send`가 본문을 이미 버퍼링한 상태라 곧바로 끝난다(.NET 기본 동작에서 도출, 측정하지 않았다).

**판단**: 컨텍스트가 없는 환경에서 `.Result`는 "교착"이 아니라 "스레드 낭비"다. 이 저장소는 동기 대기를 전용 스레드에 가두는 것으로 피했다. 다만 10장 10.5절이 적은 대로 느린 Field 하나가 워커 둘을 붙잡는 한계는 남는다. 상용이라면 `HttpClient.SendAsync`와 Field별 동시성 상한으로 바꾼다.

### 25.6.2 `async void`

`async void`는 반환할 Task가 없어 호출자가 기다릴 수도, 예외를 받을 수도 없다. 예외는 풀 스레드의 미처리 예외가 되어 프로세스를 끝낸다(25.3.1절 실험, 종료 코드 `0xE0434352`). 이 저장소의 서버 코드에는 **0건**이다(`grep -rn "async void"`). 이벤트 핸들러가 유일한 정당한 쓰임인데, 서버는 이벤트를 `Action`으로 받아 `try/catch`로 감싼다(`ChatSubscriber.Handle`, 표 T4).

### 25.6.3 락 안의 `await`

`lock`은 **스레드가 소유하는** 잠금이다. `await` 뒤에는 다른 스레드가 이어서 실행될 수 있으니 `lock` 안에서 `await`하면 잠금의 주인이 달라진다. C# 컴파일러가 이것을 아예 막는다. 직접 확인했다.

```text
LockAwait.cs(8,13): error CS1996: lock 문의 본문에서 await를 사용할 수 없습니다.
```
*빌드 출력(실험 6). `lock (Gate) { await Task.Delay(10); }`를 컴파일하면 나오는 오류다.*

그래서 이 저장소의 `lock`(`UserManager`, `AdmissionRegistry`, `NpcLoop` 등 20곳)은 **모두 동기의 짧은 구간**이다. `await` 사이를 보호해야 하는 곳은 `SemaphoreSlim`이다.

```csharp
        public async Task SendAsync<T>(T message, InternalFieldPacketId id, CancellationToken token) where T : PacketBase
        {
            // 직렬화를 자물쇠 안에서 한다. 버퍼가 하나뿐이라 만드는 동안 남이 끼어들면 안 된다.
            await _sendLock.WaitAsync(token);
            try { await Stream.WriteAsync(_send.Write(message, (ushort)id), token); } finally { _sendLock.Release(); }
        }
```
*`FieldServer/Networking/FieldGameServer.cs:173-178`*

링크 하나의 쓰기를 직렬화하는 비동기 잠금이다. 두 가지가 정확하다. `WaitAsync(token)`이 **`try` 밖**에 있다. 취소로 `WaitAsync`가 던졌을 때 잠금을 얻지 못했으니 `finally`의 `Release`가 실행되면 안 되기 때문이다. 그리고 `Release`는 `finally`에 있어 `WriteAsync` 중에 예외가 나도 잠금이 풀린다. Gateway의 `Link.SendAsync`(`FieldGameConnectionManager.cs:268-275`)도 같은 모양이다. `DbRequestLimiter`는 `SemaphoreSlim.Wait(0)`으로 "기다리지 않는 자리 확인"을 만든 변형이다(표 B9).

### 25.6.4 컬렉션을 돌면서 `await`

`foreach (var x in list) { await ...; }`는 `await` 사이에 **다른 코드가 `list`를 바꿀 수 있다.** 바뀌면 다음 `MoveNext`가 `InvalidOperationException`을 던진다. 실험이다(실험 6, 실행 확인).

```text
처리 a
순회 중 변경: Collection was modified; enumeration operation may not execute.
처리 a
처리 b
처리 c
복사본 순회는 끝까지 갔다. 늦게 온 late는 이번 회차에서 빠진다.
```
*실행 출력. 원본을 돌면 `late`가 들어오는 순간 터지고, 복사본(`ToArray()`)을 돌면 끝까지 간다. 대신 늦게 온 항목은 이번 회차에서 빠진다.*

서버 코드에서 공유 컬렉션을 `await` 너머로 도는 `foreach`는 9곳이다. 그중 5곳이 **복사본**을 돌고, 나머지 4곳은 그 순회 동안 아무도 바꾸지 않는 컬렉션이다. DBWorker 저장소의 `foreach`는 요청 객체가 가진 목록(`request.ItemCodes` 등)이라 요청 안에서만 존재하므로 뺐다. 목록은 이렇다.

| 위치 | 돌리는 대상 | 안전한가 |
| --- | --- | --- |
| `FieldRuntime.DrainAsync` (`FieldRuntime.cs:1269`) | `OnLoopAsync`로 만든 `ToArray()` 복사본 | 안전 |
| `FieldRuntime.CleanExpiredAsync` (`:1293`) | 같은 방식의 복사본 | 안전 |
| `FieldAdmissionProcessor.DrainAsync` (`:303`, `:321`) | `_active.Keys.ToArray()`, `_detached.Keys.ToArray()` | 안전 |
| `FieldGameConnectionManager.ExecuteAsync` (`:85`) | `running.ToArray()` | 안전 |
| `FieldGameConnectionManager.ExecuteAsync`의 `finally` (`:109`) | `running.Values`를 직접 | 그 `finally`에서는 아무도 `running`을 바꾸지 않는다 |
| `NpcLoop.SimulateAsync` (`NpcLoop.cs:128`) | `npcs.Chunk(16)` (지연 평가) | 이 목록은 같은 흐름만 바꾼다 |
| `FieldGameServer.SendOutboundAsync` (`:146`, `:148`) | 이번 틱에 받은 `outbound` 결과 | 호출 사이에 바뀌지 않는다 |

**복사본 규칙**은 이 저장소의 관용구다. 단 하나 남는 약점은 복사한 뒤에 새로 들어온 항목이 이번 회차에서 빠진다는 것이다. `DrainAsync`에서는 그것이 "drain 도중 입장한 사람"이고, 25.4.5절의 첫 항목과 같다. 새 입장을 막는 장치(`BeginDrain`)가 이 구멍을 닫는다. Field는 그 장치가 있고 Gateway는 없다.

### 25.6.5 재진입과 `await` 사이의 세계

`await`하는 동안 호출한 스레드는 다른 일을 한다. 그 일이 **같은 메서드를 다시 부를 수도** 있다(재진입). 그리고 돌아왔을 때 **세계가 바뀌어 있을 수도** 있다. 이 저장소가 쓰는 장치를 모아 보자.

**겹침 방지 플래그.** 타이머 콜백은 이전 실행이 끝나기를 기다리지 않는다. 25.3.1절에서 본 `RenewOnce`가 `Interlocked.Exchange(ref _renewing, 1) == 1`로 이전 실행이 남아 있으면 이번 회차를 건너뛴다. 맵 전이는 세션별로 하나만 돈다.

```csharp
    public async Task TransferAsync(FieldTransferRequest request, CancellationToken token)
    {
        if (!Guid.TryParseExact(request.TransferId, "N", out _) || !_active.TryGetValue(request.SessionId, out var current)
            || current.AdmissionId != request.AdmissionId || current.RouteEpoch != request.RouteEpoch || current.User.MapId != request.SourceMapId
            || !_routes.TryGet(request.SourceMapId, current.User.ChannelId, out var source)) return;
        if (!_transferring.TryAdd(request.SessionId, 0)) return;
        try { await TransferAsync(request, current, source, token); }
        finally { _transferring.TryRemove(request.SessionId, out _); }
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:563-571`*

`_transferring.TryAdd(sessionId, 0)`는 **검사와 등록을 한 번에** 한다. 같은 세션의 두 번째 전이 요청은 즉시 돌아간다. `finally`의 `TryRemove`가 어떤 경로로 끝나도 표시를 지운다. `LoginHandler`의 `_pendingLogins.TryAdd`(10장)와 `ServiceDrainState.BeginDrain`(25.3.5절)이 같은 종류다. **모두 "원자적으로 한 번만 통과시키는" 연산이다.**

**`await` 뒤에 상태를 다시 확인한다.** DB 호출 사이에 접속자가 나갔을 수 있다. Field의 상점 처리가 그 모양이다.

```csharp
        // 인벤토리는 바뀐 뒤에만 다시 읽는다. 실패한 요청까지 다시 읽으면 DB 왕복이 두 배가 된다.
        var equipment = result.Result == 0 && (ShopCommand)request.Command != ShopCommand.List ? await _dbWorker.LoadEquipmentAsync(_options.WorldId, player.Admission.CharacterId, token) : null;
        await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player) return 0;
            if (result.Result == 0 && result.Data is not null && (ShopCommand)request.Command != ShopCommand.List) current.SetGold(result.Data.Gold);
```
*`FieldServer/World/FieldRuntime.cs:538-543`*

`await _dbWorker.ShopAsync(...)`와 `LoadEquipmentAsync` 사이에 시간이 지났다. 결과를 적용하는 일은 **다시 루프에 넣어서**(`OnLoopAsync`) 하고, 그 안에서 `_world.TryGet(admissionId, out var current) && current == player`를 확인한다. 나갔거나 다른 캐릭터로 바뀌었으면 아무것도 하지 않는다(`return 0`). DB에는 이미 구매가 반영되었지만 응답을 적용할 대상이 없을 뿐이다. 이 패턴은 `FieldRuntime`의 `await` 뒤 적용부 전반에 반복된다. 규칙으로 쓰면 이렇다. **`await`를 건너면 그 전에 잡은 참조를 믿지 말고 다시 찾아 확인한다.**

**못 피한 곳.** 취소와 부분 완료(25.3.2절의 `LeaveAsync`)는 이 규칙을 지키지 못한다. `await`가 던지고 나간 뒤 이미 일어난 일(월드에서 빠짐)을 되돌릴 방법이 없기 때문이다. 뒤에서 되돌릴 수 없는 단계는 앞에 두거나(저장 먼저, 제거는 나중) 보상 동작을 함께 둬야 한다. `JoinAsync`는 등록이 실패하면 방금 잡은 lease를 반납하는 보상(10장)을 두었고, `LeaveAsync`에는 그것이 없다.


---

## 25.7 이 저장소가 단순화한 것과 못 한 것

이 장의 코드는 상용 품질을 목표로 하지만([AGENTS.md](../../AGENTS.md)) 비동기 쪽에서 찾은 빈 곳을 정직하게 적는다. 전체 목록은 [production-gap](../../docs/production-gap.md)에 있고 아래는 이 장과 관련된 것이다. **이 장은 코드를 고치지 않았다.** 찾은 것을 근거와 함께 남긴다.

### 25.7.1 상용이라면 더 하는 일

| 항목 | 현재 상태 | 상용이라면 |
| --- | --- | --- |
| 종료 중 상태 노출 | (고침, O2) 처음에는 Field·DBWorker·NPCServer·CharacterInfo·Login이 웹 서버가 먼저 닫혀 drain 도중 health 점검에 응답하지 않았다. 지금은 drain이 `StoppingAsync`에서 돌아 웹 서버가 열린 채 liveness 200·readiness 503이다 | 관리 포트를 별도 리스너로 분리(Gateway 방식)하는 것도 방법이다 |
| drain의 시간 계획 | 접속자를 직렬로 저장한다. 캐릭터당 최악 9초(25.4.1절). 30초 시한 | 남은 시한에 비례해 병렬 저장하고, 못 한 캐릭터는 로컬 저널에 적어 다음 기동 때 복구한다 |
| 시한 정렬 | 호스트 30초, 배포 스크립트 60초(`-DrainTimeoutSeconds`), 오케스트레이터의 유예는 이 저장소 밖 | 세 값을 한 표로 정하고 `배포 도구 > 호스트 > 서비스 합계` 순서를 지킨다 |
| 취소 | 호출 단위 시한(`CancelAfter`)이 없고, 큐 항목에 호출자 토큰이 실리지 않는다 | `CancelAfter`와 연결 토큰을 쓰는 공통 도우미, 취소 뒤에도 일이 안전하도록 멱등 설계 |
| Task 예외 | `Observe` 한 함수로 모았지만 보관만 한 Task가 있다(`_savesInFlight`) | 모든 Task를 `Observe`나 `await`로 읽는 규칙. 전역 `UnobservedTaskException` 구독과 지표 |
| 예외 범위 | `catch (RedisException)`이 시간 초과를 놓친다 | 의존 라이브러리의 예외 계층을 표로 정리하고 루프 회차는 항상 `Exception`을 잡는다 |
| 정적 분석 | `Directory.Build.props`에 비동기 규칙이 없다. `.editorconfig`는 스타일을 `suggestion`으로만 둔다(`TreatWarningsAsErrors`와 충돌하지 않게) | 토큰 전달 누락(CA2016)이나 async 위반(예: VSTHRD 계열) 분석기를 오류로 켠다. 이 저장소에서 시험하지 않은 제안이다 |
| 종료 코드 | `BackgroundService` 실패가 종료 코드 0이다(실험 4) | 실패 종료는 0이 아니게 한다. 오케스트레이터가 재시작 정책에 쓰게 |
| 동기 HTTP | 입장 워커가 `HttpClient.Send`로 막는다(10장 10.5절) | `SendAsync`, Field별 동시성 상한, 회로 차단기 |
| 테스트 | drain·`Observe`·취소 분기 단위 테스트 없음 | 접속자 N명 drain과 DBWorker 정지 시나리오를 가짜 핸들러로 CI에서 검증(실험 3-2처럼 수백 ms에 돈다) |

### 25.7.2 학습용으로 단순화했거나 못 한 것

- **종료 순서를 서비스 등록 순서로 만든다.** 서비스 사이 의존이 코드 순서에 숨어 있다(`Program.cs`의 주석이 유일한 문서). 상용에서는 의존을 선언하고 검증하는 장치를 둔다.
- **재시도는 DBWorker 안에만 있다.** HTTP 계층의 재시도는 없고 멱등 영수증([28장](ch28-transaction-idempotency.md))이 그 자리를 대신한다. 학습에는 장점이다. 재시도 위치가 한 곳이라 추적이 쉽다.
- **Task 예외의 관측은 로그뿐이다.** 지표, 알림, 재시도가 없다. `Observe`를 지표와 묶는 것은 [32장](../part7-operations/ch32-observability.md)의 주제다.
- **취소가 협력적이라는 사실을 설계에 반영하지 못한 곳이 있다**(C4, C5). 시한과 멱등이 막아 주고 있어 문제가 드러나지 않았다.

### 25.7.3 이 장에서 찾은 약점

우선순위 순이다. 근거 열이 **재현**은 실제 서버나 임시 프로젝트로 실행해 본 것, **실험**은 단위 수준 실행, **도출**은 코드와 위 실험 결과를 합쳐 추론한 것(재현하지 않음)이다.

| 번호 | 약점 | 근거 | 위치 |
| --- | --- | --- | --- |
| W1 | **Redis가 5초 넘게 멈추면 Field·DBWorker·NPCServer가 전부 내려간다.** 심장 박동의 `catch (RedisException)`이 `RedisTimeoutException`을 놓친다. 종료 코드는 0 | 재현(실험 5). **고침**: `TimeoutException`도 잡고, 종료 코드 3 | `SharedDiscovery/ServiceRegistry.cs:56`, `ServiceHeartbeat.cs:37` |
| W2 | (고침, O2) 웹 서버가 먼저 닫혀 5개 서버가 drain 도중 liveness·readiness에 응답하지 않던 것을 drain을 `StoppingAsync`로 옮겨 고쳤다. 문서는 "liveness는 건드리지 않는다"고 쓴다 | 실험 1, 재현(실제 Field의 readiness). 나머지 서버와 liveness는 도출 | `ServiceDrain.cs`, `docs/operations-runbook.md#observability:245` |
| W3 | DBWorker가 느려지면 직렬 drain이 시한에 잘린다. 6명 중 4명만 시도하고 30.0초에 끊겼다. `DrainAsync`에는 캐릭터별 예외 격리도 없다 | 재현(실험 7), 예외 격리는 도출 | `FieldRuntime.cs:1264-1277` |
| W4 | 취소가 부분 완료를 남긴다. 취소한 `LeaveAsync`는 월드에서 빠졌는데 저장·반납이 안 된다. 호출자 토큰이 큐 항목에 실리지 않는다 | 실험(실험 3-1) | `FieldRuntime.cs:1244, 1418`, `DbOperationProcessor.cs:109, 117` |
| W5 | 주기 저장 Task가 보관만 되어 예외가 보이지 않는다. 저장 응답이 JSON이 아니면 그 캐릭터의 주기 저장이 멈추고 퇴장이 예외를 던져 반납되지 않는다 | 실험(실험 3-3) | `FieldRuntime.cs:1354, 1396` |
| W6 | Gateway `RenewOnce` 타이머가 `catch` 없이 `try/finally`뿐이다. `RedisException`만 잡는 저장소와 만나면 시간 초과가 프로세스를 죽일 수 있다 | 도출 | `FieldAdmissionProcessor.cs:123, 844`, `PartyStore.cs:68` 외 |
| W7 | (고침, O9) Gateway에 새 접속 거절 코드가 없던 것을, `LoginHandler`가 drain 중 로그인·재개 요청에 `ServerShuttingDown`으로 답하게 고쳤다(토큰을 쓰기 전과, 토큰 조회가 끝난 뒤 입장 전에 두 번 확인). `_active` 순회 뒤에 활성화될 수 있던 틈은 그만큼 좁아졌고, 남은 틈은 `DrainAsync` 끝의 연결 일괄 종료가 정리한다 | 도출 | `GatewayDrainService.cs`, `grep IsDraining` |
| W8 | `BackgroundService` 실패가 종료 코드 0이다 (**고침**: `BackgroundFailureExitCodeService`가 3으로 남긴다. 처음 구현은 생성자에서 `IEnumerable<IHostedService>`를 받아 자기 자신을 포함한 순환 의존으로 **호스트가 기동하지 못했고**, 그 결함을 `ServiceDrainOrderTests`가 드러냈다. 지금은 `IServiceProvider`를 받아 종료 시점에 서비스를 꺼내며, `ServiceDrainFailureTests`가 종료 코드를 확인한다) | 실행 확인(실험 4, 실제 Field) | 호스트 기본 동작 |
| W9 | (고침) 배포 스크립트가 순위대로 종료 요청을 연달아 보내고 기다림은 한꺼번에 했다. 지금은 서비스 하나에 요청하고 그 서비스가 끝나기를 기다린 뒤 다음으로 간다. 남은 한계: 호스트 시한(30초)이 스크립트 시한(60초)보다 짧은 점은 그대로다. 스크립트가 Field의 `Failed=`를 읽지 못하던 한계는 뒤에 고쳤다(O1): 마무리 실패·시한 초과 시 프로세스 종료 코드가 2가 되고 스크립트가 그 코드를 읽는다 | 코드 확인. 고치기 전 상태는 [18장](../part4-field/ch18-transition-leave-save.md)이 실행으로 `Failed=1` 확인 | `Stop-Deployment.ps1:61-87` |
| W10 | 시한 없는 `Thread.Join`(패킷 스레드·Redis 스레드)이 정지를 막을 수 있다 | 도출 | `PacketDispatcher.cs:126`, `RedisProcessor.cs:76` |
| W11 | LoginServer 전 계층에 토큰이 없고 포트 인터페이스의 `token = default`가 누락을 가린다 | 코드 확인 | `ICharacterInfoClient.cs`, `CharacterInfoClient.cs` |
| W12 | 종료 경로·`Observe`·취소 분기의 단위 테스트가 없다 | `grep`으로 0건 확인 | `tests/` |

### 25.7.4 문서와 코드의 불일치

| 위치 | 서술 | 실제 |
| --- | --- | --- |
| `FieldServer/Program.cs:45`, `GatewayServer/Program.cs:87` 주석 | "기본 종료 시한(5초)으로는 모자란다" | .NET 10 기본값은 30초다(실험 1 실측). 코드가 명시한 30초는 기본값과 같다 |
| `docs/operations-runbook.md#observability:245`, `SharedObservability/ServiceDrain.cs` 주석 | 종료가 시작되면 readiness가 즉시 실패하고 liveness는 건드리지 않는다 | 처음 읽었을 때는 웹 서버를 쓰는 5개 서버가 웹 서버가 먼저 닫혀 둘 다 응답이 없었다. **고쳤다(O2)**: drain이 `StoppingAsync`에서 돌아 문서대로다 |
| `SharedObservability/ServiceDrain.cs:29-30`(고치기 전 주석) | drain을 마지막에 등록하면 가장 먼저 멈춘다 | 사용자 서비스 사이에서만 참이었다. 지금은 등록 순서와 무관하게 `StoppingAsync`에서 돌고 주석도 그렇게 고쳤다 |
| `SharedDiscovery/ServiceHeartbeat.cs:51` 주석과 `:61-67` 주석 | 한쪽은 "등록을 먼저 지운다", 다른 쪽은 "가장 나중에 멈춘다" | 같은 서비스에 대한 두 주석이 서로 다르게 읽힌다. 실제 순서는 맨 마지막(정지 8번) |
| `SharedDiscovery/ServiceHeartbeat.cs:23-24` 주석 | Redis가 잠깐 흔들려 한 번을 놓쳐도 등록이 사라지지 않는다 | 시간 초과 예외로 프로세스가 내려간다(W1) |
| `docs/operations-runbook.md:133`, `tools/deploy/Stop-Deployment.ps1:34` 주석 | Field의 저장과 NPC 반납이 DBWorker보다 먼저 끝나야 한다 | 고치기 전에는 요청만 순위대로 보내고 기다림은 한꺼번에 했다. 지금은 하나씩 기다려 주석과 맞는다(W9, 고침) |
| `docs/operations-runbook.md:137` | 신규 입장·전이를 거절한다 | Field는 맞다. Gateway는 처음에 코드 거절이 없고 readiness에만 기댔다(W7). 고쳤다(O9) |
| `docs/operations-runbook.md:135-136`의 "readiness를 먼저 false로 바꾼다" | readiness를 먼저 내린다 | `BeginDrain`은 맞게 먼저 일어났지만 웹 서버가 닫히면 그 값을 HTTP로 읽을 수 없었다(W2). 고쳤다(O2) |

---

## 25.8 직접 해 보기

> **이 절의 표시.** **실행 확인**은 이 장을 쓰며 실제로 돌려 본 것이다. **기대값**은 코드에서 도출했고 돌려 보지 않은 것이다. 이 장의 임시 프로그램(실험 1~7)과 스크립트는 저장소에 없다. 코드 블록 전체가 본문에 있으므로 새 프로젝트에 붙여 쓰면 된다. 모든 실험은 저장소 루트 밖의 임시 폴더에서 했고, 서버를 띄우는 실험은 6396~6399 포트만 썼다.

### 실습 1. 호스트가 서비스를 멈추는 순서와 시한 (실행 확인)

새 웹 프로젝트를 만들고 저장소의 `SharedObservability`를 참조한다.

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="C:\github_edu\HandsOn_CSharp_MMORPG\SharedObservability\SharedObservability.csproj" />
  </ItemGroup>
</Project>
```
*실험용 코드(저장소에 없다): `exp1/exp1.csproj` 1~10행*

25.3.4절의 `Program.cs`를 붙여 넣고 실행한다.

```powershell
dotnet run --project exp1 -- 6391          # 기본 시한 30초
dotnet run --project exp1 -- 6391 short    # 시한 3초, drain 5초
```

첫 줄에 `IHostedService 등록 순서: ... → GenericWebHostService`가 나오고 `HostOptions.ShutdownTimeout = 30초`가 찍혀야 한다. `short`에서는 `마무리 끝`이 한 번도 나오지 않는다. `ServiceB`의 `await Task.Delay(1500)`을 지워 보고 어떤 서비스까지 마무리가 끝나는지 예상해 보라.

### 실습 2. Task의 예외가 가는 곳 (실행 확인)

25.3.1절 `exp2` 코드로 `lost`, `observe`, `asyncvoid`, `timer` 네 가지를 차례로 실행한다. `asyncvoid`와 `timer`는 프로세스가 죽는 것이 정상이다. 종료 코드를 보려면 파이썬으로 실행해 `returncode`를 찍는다(bash는 큰 종료 코드를 127로 보여 주고, PowerShell 5.1의 `-PassThru` 종료 코드는 믿을 수 없었다). `exitcodes.py`처럼 `subprocess.run(["dotnet", "exp2.dll", "timer"]).returncode`를 16진수로 보면 `0xE0434352`가 나온다.

### 실습 3. 취소가 멈추는 것과 멈추지 못하는 것 (실행 확인)

`exp2`의 `cancel`과 `timeout`을 실행한다. 기대 출력은 25.3.2절과 같다. 응용으로 `SlowWorkAsync`의 `Task.Delay(100, token)`을 `Task.Delay(100)`으로 바꾸고 `cts2.CancelAfter(200)`이 어떻게 달라지는지 예상한 뒤 실행해 보라. 토큰을 넘기지 않은 일은 끝까지 간다.

### 실습 4. 퇴장·저장 규칙의 단위 시험 (실행 확인)

저장소의 기존 테스트를 돌린다.

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~FieldRuntimeLeaveTests|FullyQualifiedName~FieldRuntimeResilienceTests|FullyQualifiedName~DbOperationProcessorTests"
```

5건이 통과했다(`FieldRuntimeLeaveTests` 2건, `FieldRuntimeResilienceTests` 1건, `DbOperationProcessorTests` 2건). 이 테스트들이 `FieldRuntimeFixture`로 루프를 한 틱씩 직접 돌린다는 점을 보자.

```csharp
    public async Task PumpAsync(Task task)
    {
        for (var attempt = 0; !task.IsCompleted && attempt < 100; attempt++)
        {
            Runtime.RunTick(Time.GetTimestamp());
            await Task.Delay(1);
        }
        await task;
    }
```
*`tests/UnitTests/FieldRuntimeFixture.cs:44-52`*

`PumpAsync`는 완료되지 않은 Task가 있으면 **틱을 직접 돌리며** 기다린다. 비동기 코드가 "루프가 돌아야 끝나는 `await`"를 가졌기 때문이다. 이것이 25.3.2절 실험 3-1~3-3의 바탕이다. 같은 방법으로 실험을 재현하려면 임시 xunit 프로젝트를 만든다. 어셈블리 이름을 `UnitTests`로 해야 `FieldServer`의 `internal` 멤버(`RunTick`)를 쓸 수 있고(`FieldServer.csproj`의 `InternalsVisibleTo`), `tests/UnitTests`의 `FieldRuntimeFixture.cs`, `FieldFixtures.cs`를 포함하고 `FakeDbWorkerHandler.cs`는 복사해 두 줄(저장 응답을 JSON이 아닌 HTML로 돌려주는 스위치, 반납을 멈추는 스위치)을 더한다. 맵 자료를 찾도록 환경변수 `MMORPG_MAP_DIR`에 저장소의 `data/maps`를 지정한다. 실험 3-1~3-3의 테스트 코드는 25.3.2절과 25.4절에 있다.

### 실습 5. 실제 서버의 정상 종료와 DBWorker 정지 (실행 확인)

전체 서버를 띄우는 `Start-Servers.ps1`로도 같은 것을 볼 수 있다(18장 실습 4와 같은 절차다). 접속자를 Field에 두고 다른 PowerShell 창에서 종료한다. 이 장에서는 **더 작은 구성**으로 실험했다. Redis(WSL, 6396), DBWorker(6397), Field(6398·6399)만 띄우고 Gateway는 두지 않는다. 임시 스크립트의 환경 준비 부분이다.

```powershell
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port $redisPort --bind 0.0.0.0 --save '' --appendonly no --daemonize yes" | Out-Null
Start-Sleep -Seconds 1
$keys = & (Join-Path $repo "tools\local\Get-InternalKeyEnvironment.ps1") -BaseKey ([Guid]::NewGuid().ToString("N"))
$redis = "127.0.0.1:$redisPort"
$common = @{
    "RelationalDatabase__DataDirectory" = $sqlite; "Discovery__Redis" = $redis
    "DBWorker__Redis" = $redis; "Field__Redis" = $redis
    "Field__LeaseSeconds" = "120"; "Field__DbWorkerUrl" = "http://127.0.0.1:$dbPort/"; "Field__GameTcpPort" = "$fieldTcp"
}
foreach ($k in $keys.Keys) { $common[$k] = $keys[$k] }
```
*실험용 코드(저장소에 없다): `real-drain.ps1` 18~27행*

DBWorker를 멈추는 데는 `NtSuspendProcess`를 썼다(25.4.1절의 스크립트 발췌 참고). 접속자 수를 1로 하고 DBWorker를 멈추지 않으면 `Field drained. Characters=1 Failed=0`이 0.8초 안에 나온다. 6명에 DBWorker를 멈추면 25.4.1절의 출력이 나오는지 보라. 로그 위치는 각 프로세스의 표준 출력(`field.out.log`)이다.

기대값 하나를 확인하자. 전체 서버로 하는 경우 로컬 스크립트 `Stop-Servers.ps1 -StrictDrain`은 지금도 순위 순서로 요청을 연달아 보내고 기다림을 한꺼번에 한다(25.3.6절의 고치기 전 배포 스크립트와 같은 모양이다. 배포용 `Stop-Deployment.ps1`만 하나씩 기다리도록 고쳐졌다). Field 로그의 `Failed`가 접속자 수에 따라 0이 아닌 값을 보일 수 있다(18장 실습 4가 `Failed=1`을 두 번 재현했다). 이 장에서는 전체 서버 구성을 새로 띄우지 않았으므로 이 항목은 **기대값**이다.

### 실습 6. Redis가 멈추면 서버가 내려가는가 (실행 확인)

같은 구성에서 서버가 정상 상태일 때 Redis에 명령을 12초 동안 받지 않게 한다.

```powershell
wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6396 client pause 12000 all"
```

Field와 DBWorker의 로그에 `BackgroundService failed`와 `RedisTimeoutException`이 6~8초 안에 나타나고 두 프로세스가 종료 코드 0으로 끝난다. 5초 동안만 멈추면 어떨까. 동기 호출의 기본 시간 초과가 5초이므로 `client pause 3000 all`에서는 서버가 살아남는다는 것이 기대값이다(이 값은 시험하지 않았다). 시험해 보고 `ServiceRegistry.Announce`의 `catch`를 `when (exception is RedisException or TimeoutException)`으로 넓힌 뒤 같은 12초 정지에서 어떻게 달라지는지 확인해 보라.

### 실습 7. 전수조사를 직접 다시 해 보기 (실행 확인)

25.5.1절의 건수를 한 번에 센다. 서버 코드만 대상이므로 `tests`, `tools`, `TestClient`, `book`은 뺀다.

```powershell
Set-Location C:\github_edu\HandsOn_CSharp_MMORPG
$files = Get-ChildItem -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '[\\/](obj|bin|tests|tools|book|TestClient|BenchmarkDotNet.Artifacts)[\\/]' }
foreach ($pattern in 'CancellationToken\.None', 'async void', 'ConfigureAwait', 'CancelAfter', '\.Observe\(', 'GetAwaiter\(\)\.GetResult\(\)', '_http\.Send\(request\)', 'new Thread\(', 'new Timer\(', 'PeriodicTimer\(', 'Task\.Run', 'thread\?\.Join\(\)|worker\.Join\(') {
    $count = ($files | Select-String -Pattern $pattern | Measure-Object).Count
    "{0,-45} {1}" -f $pattern, $count
}

```
*실험용 코드(저장소에 없다): `count.ps1` 1~7행*

```text
CancellationToken\.None                       10
async void                                    0
ConfigureAwait                                0
CancelAfter                                   0
\.Observe\(                                   11
GetAwaiter\(\)\.GetResult\(\)                 6
_http\.Send\(request\)                        9
new Thread\(                                  3
new Timer\(                                   2
PeriodicTimer\(                               12
Task\.Run                                     1
thread\?\.Join\(\)|worker\.Join\(             3
```
*실행 출력. 25.5.1절 표의 건수와 같다.*

`async void`, `ConfigureAwait`, `CancelAfter`는 0이어야 하고 나머지는 표와 같다. 새 기능을 넣을 때마다 이 숫자가 어떻게 바뀌는지 보는 것이 비동기 위험의 가장 값싼 감시다.

### 도전 과제

- `FieldRuntime.RunTick`의 첫 줄에 임시로 `throw`를 넣고 서버 1대와 접속자 1명으로 종료해 보라. 25.4.5절의 예측대로 `DrainAsync`가 시한까지 기다리는가, 걸리는 시간은 얼마인가. 반드시 되돌린다.
- `DrainAsync`의 `foreach`를 `Task.WhenAll`로 바꾸면 25.4.1절의 결과가 어떻게 달라질까. `DbOperationProcessor`의 입장 레인 소비자는 1개다. 병렬화가 실제로 시간을 줄이는가.
- `LeaveAsync`의 첫 `OnLoopAsync`와 `SaveAndReleaseAsync` 안의 호출에 `CancellationToken.None`을 넘기면 실험 3-1의 결과는 어떻게 되는가. 그러면 HTTP가 끊겨도 저장·반납이 끝까지 가는 대신 무엇을 잃는가.
- `AdmissionCleanupService`의 `catch` 패턴을 `ServiceHeartbeat`에 적용한 변경을 직접 써 보고, 25.4.2절 실험을 반복하라.

---

## 25.9 정리와 다음 장 연결

- **`await`는 스레드를 바꾼다.** 첫 `await`까지는 호출자 스레드, 그다음은 풀 스레드다. 서버에는 컨텍스트가 없어 `ConfigureAwait`가 필요 없고, 교착 대신 스레드 낭비가 난다. 동기 대기는 전용 스레드에 가두는 것이 이 저장소의 선택이다.
- **예외는 읽는 사람이 있어야 존재한다.** 기다리지 않는 Task는 `Observe` 한 함수로 모았고, 루프의 회차는 `Exception`을 잡고, 타이머 콜백과 `async void`는 프로세스를 죽인다. 규칙을 지킨 곳이 대부분이지만 `catch`의 **범위**가 틀리면 같은 결과다.
- **취소는 협력이고, 기다림만 취소하는 경우가 많다.** 토큰이 일에 닿았는지가 전부다. 큐를 건너는 곳에서는 닿지 않는다. 취소와 시간 초과는 둘 다 `TaskCanceledException`이고 가르는 기준은 내 토큰이다.
- **시한은 하나를 모두가 나눠 쓴다.** 호스트의 30초 안에서 웹 서버가 먼저, drain이 그다음, 나머지 서비스가 역순으로 멈춘다. 앞이 시한을 쓰면 뒤의 마무리는 버려진다. 마무리는 새 토큰을 받고 대신 상한을 가져야 한다.
- **강제 종료는 안전하다.** 남는 것에는 모두 만료가 있다. 정상 종료가 지키려는 것은 마지막 5초의 진행과 20초의 lease 대기다.
- **직접 서버를 내려 보고서야 보인 것이 있다.** Redis 5초 정지가 서버 셋을 내리는 것(W1), 웹 서버가 먼저 닫히는 것(W2), 직렬 drain이 30초에 4명만 처리하는 것(W3)은 코드를 읽는 것만으로는 확신하기 어려웠다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전망 위에 두고, 기록해 두는 것**이다.

다음 [26장 액터형 명령 큐와 배압](ch26-actor-queue-backpressure.md)은 이 장의 `OnLoopAsync`와 `DbOperationProcessor`가 사실은 같은 모양, 곧 **일감을 큐에 넣고 한 소비자가 순서대로 처리한 뒤 결과를 `TaskCompletionSource`로 돌려주는** 구조라는 점에서 출발한다. 큐 상한, 거절, 레인 분리, 샤드별 직렬화가 그 장의 주제다. 이어서 [27장](ch27-single-writer-lease-epoch.md)은 이 장에서 계속 나온 writer lease와 epoch가 왜 필요한지, [29장](ch29-concurrency-bugs.md)은 이 장의 약점 가운데 실제 경쟁 조건으로 나타난 사례를 다룬다. 종료 절차의 운영 쪽(배포 체인, 백업과 복구)은 [33장](../part7-operations/ch33-deploy-shutdown-backup.md)에서 이어진다.

**함께 읽을 문서**: [운영 런북](../../docs/operations-runbook.md)(2.5절 정상 종료), [관측](../../docs/operations-runbook.md#observability)(readiness·liveness·종료 엔드포인트), [배압과 상한 큐](ch26-actor-queue-backpressure.md), [세션 수명](../part3-entry/ch11-session-lifecycle.md), [용어집](../appendix/a-glossary.md), [상용과의 차이](../../docs/production-gap.md), [겪은 실패와 교훈](../part7-operations/ch36-failures-vs-production.md).

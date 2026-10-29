# 26장 액터형 명령 큐와 배압

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 일감이 **큐를 타고 한 소비자에게 모이는 구조**와, 소비자가 감당하지 못할 만큼 일감이 몰렸을 때 **무엇을 포기할지 미리 정해 두는 정책**을 다룬다. Gateway의 샤드 큐에서 출발해 Field의 명령 큐, DB 레인, DBWorker의 입구까지 이 저장소의 큐를 하나도 빼지 않고 따라간다. 스레드가 어디서 도는지는 [24장](ch24-thread-model.md)이, `async`를 정확히 쓰고 끝내는 법은 [25장](ch25-async-task-cancel.md)이 맡는다. 이 장은 둘을 가리킬 뿐 되풀이하지 않는다.

**먼저 알고 오면 좋은 것**: [12장](../part4-field/ch12-tick-loop.md)의 틱 루프와 명령 큐(12.2.6절, 12.3.3절), [13장](../part4-field/ch13-player-world-model.md) 13.5절의 "한 스레드만 바꾸는 구조", [10장](../part3-entry/ch10-gateway-field-entry.md) 10.2.3절의 Gateway 스레드 지도. 24장과 25장을 먼저 읽었다면 더 수월하지만 필수는 아니다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 큐에 상한이 없으면 왜 과부하를 해결하지 못하고 **메모리 고갈과 끝없는 대기를 미룰 뿐**인지 숫자로 설명한다.
2. 이 저장소의 큐 열다섯 곳이 어디에 있고, 크기가 얼마이고, 가득 차면 무엇을 하고, 어떤 지표로 보이는지 지도 없이 말한다.
3. 거절·폐기·건너뜀·차단·연결 종료 중 어떤 상황에 어떤 정책을 고를지 기준을 대고 코드로 확인한다.
4. 큐 앞단의 속도 제한(토큰 버킷)과 뒷단의 한도가 서로 다른 값이면 어떤 일이 생기는지 실행 결과로 보여 준다.
5. 소비자가 막혔을 때, 생산자가 폭주할 때, 큐가 가득 차 응답이 사라질 때의 실패 경로를 짚는다.
6. 이 장에서 찾은 코드의 약점과 문서와의 불일치를 안다.

---

## 26.1 이 장에서 풀 문제

서버는 일감이 **들어오는 속도를 정할 수 없다.** 사람이 키를 누르는 속도, 네트워크가 정체 뒤에 한꺼번에 흘려보내는 패킷, 접속 이벤트 행사에 몰리는 입장 요청이 모두 서버 바깥의 사정이다. 반면 서버가 일을 **처리하는 속도**는 CPU와 DB 왕복 시간으로 정해진다. 둘 사이의 차이는 어딘가에 쌓이고, 그 "어딘가"가 큐다. 큐를 만드는 순간부터 다음 질문이 따라온다.

- **누가 상태를 바꾸는가?** 같은 캐릭터를 건드리려는 코드가 소켓 스레드, HTTP 스레드, DB 완료 콜백에 흩어져 있다. 모두가 직접 만지면 잠금과 경쟁 조건이 따라온다. 한 소비자가 큐에서 하나씩 꺼내 처리하면 잠금이 필요 없다. 이것이 이 장 제목의 "액터형"이다.
- **일감이 처리 속도보다 빨리 오면 어디에 쌓이는가?** 상한이 없는 큐는 메모리를 먹으며 끝없이 자란다. 쌓인 일감은 늙는다. 4초 전의 이동 입력은 이미 쓸모가 없다.
- **가득 찼을 때 누구를 희생시키는가?** 새 일감을 거절할지, 오래된 일감을 버릴지, 생산자를 기다리게 할지, 아예 연결을 끊을지는 일감의 성격마다 답이 다르다.
- **줄 하나에 급한 일과 느린 일이 같이 서면?** 앞의 느린 일이 뒤의 급한 일을 막는다(head-of-line blocking). 줄을 나누면 풀리지만 줄마다 소비자와 상한을 정해야 한다.
- **큐 앞에서 막을 수는 없는가?** 큐는 이미 들어온 일을 쌓는 곳이다. 한 클라이언트가 너무 많이 보내지 못하게 하는 것은 앞단의 속도 제한이고, 앞단과 큐의 한도는 서로 맞아야 한다.

이 질문에 학습용 예제는 대개 "큐를 하나 두고 `Enqueue`한다"로 답한다. 이 저장소는 [AGENTS.md](../../AGENTS.md)의 목표대로 **실제 서비스에 투입할 수 있는 품질**을 지향하므로, 큐마다 상한과 정책과 지표를 갖추려 했다. 이 장은 그 시도가 어디까지 되어 있고 어디가 비어 있는지를 코드로 확인한다. 정직하게 먼저 말하면, 열다섯 곳 중 몇 곳은 제대로 되어 있고, 몇 곳은 불변식에 기대고 있으며, 한 곳(게임 로그)은 **버린 수를 세지 못하는 결함**이 실행으로 확인됐다.

> **배압(backpressure)**: 하류(소비자)가 느릴 때 그 사실이 상류(생산자)로 전해져 일감 유입이 줄어드는 현상, 또는 그렇게 되도록 만든 장치. 배관에서 막힌 쪽의 압력이 거슬러 올라오는 모습에서 온 말이다. 이 장에서는 "거절·폐기·건너뜀·차단·종료" 모두를 넓은 뜻의 배압 수단으로 다룬다.

> **앞 장 요약 (12·13장)**: Field의 월드 상태는 게임 루프만 바꾼다. 바깥 스레드(링크 수신, HTTP 핸들러, DB 완료 콜백)는 `FieldRuntime._commands`에 클로저를 넣는 것으로만 월드에 영향을 준다. 이동 입력처럼 답이 필요 없으면 `QueueMove`로 넣고 돌아오고, 답이 필요하면 `OnLoopAsync`가 `TaskCompletionSource`로 결과를 돌려준다. 루프는 50ms마다 큐를 끝까지 비운다. 이 장은 그 큐가 **가득 차면** 어떻게 되는지, 그리고 같은 모양의 큐가 서버 전체에 몇 개나 더 있는지를 본다.

---

## 26.2 큰 그림

### 26.2.1 한눈에 보는 큐 전수 지도

저장소 전체에서 큐와 큐 대신 쓰는 제한기를 찾았다. 찾는 방법은 단순하다. 큐를 만드는 .NET API 이름을 grep한다.

```powershell
rg -n "Channel\.CreateBounded|Channel\.CreateUnbounded|BlockingCollection<|ConcurrentQueue<|\bQueue<|SemaphoreSlim" --glob "*.cs" --glob "!**/obj/**" --glob "!tests/**" --glob "!TestClient/**" --glob "!book/**"
```

**[실행 확인]** 이 검색은 서버 코드에서 12개 파일의 21줄을 돌려줬다. 종류별로 보면 `Channel.CreateBounded`는 3곳(`GameLogWriter`, `GameLogClient`, 그리고 레인 세 개를 만드는 `DbOperationProcessor`의 도우미 한 줄), `Channel.CreateUnbounded`는 0곳, `BlockingCollection<`는 `PacketDispatcher`·`RedisProcessor`·`FieldAdmissionProcessor` 세 파일, `ConcurrentQueue<`는 `FieldRuntime`의 셋, `Queue<`는 `AnomalyWatch`의 둘, `SemaphoreSlim`은 `DbRequestLimiter`·`DatabaseWriteGate`·Field와 Gateway의 링크 송신 잠금 둘이다.

여기서 한 번 헤맸다. 처음에는 `new Queue<`와 `new SemaphoreSlim(`으로 찾았는데 `AnomalyWatch`와 `DbRequestLimiter`가 하나도 걸리지 않았다. 이 저장소는 `private readonly Queue<long> _kills = new();`처럼 **target-typed `new()`**를 쓰기 때문이다. `new 타입` 꼴로만 grep하면 이런 큐를 통째로 놓친다. **타입 이름만** 찾아야 한다(전수 조사의 첫 교훈이다).

이 목록에 큐는 아니지만 큐 노릇을 하는 것(토큰 버킷 제한기, 입력 창, ASP.NET 속도 제한기, 큐 없이 직접 `await`하는 NPCServer의 루프)을 코드를 읽어 더해 열다섯 곳으로 정리했다. `AnomalyWatch`의 `Queue` 둘은 캐릭터 한 명의 작은 기록용이라 표에서 뺐다(26.3.12절). 모두 실제 파일에서 하나씩 열어 확인했고, 각각은 26.3절에서 다시 만난다.

![큐 전수 지도: Gateway, Field, DBWorker와 로그, 로그인의 열다섯 곳과 가득 찼을 때의 정책](../images/ch26-queue-map.svg)

같은 내용을 표로 다시 적는다. 마지막 두 열이 이 장의 핵심이다. 정책은 "넘치면 무엇을 하는가"이고, 지표는 "그 일이 일어난 것을 어디서 보는가"다.

| # | 위치 | 종류와 크기 | 가득 찼을 때 | 관측 |
| ---: | --- | --- | --- | --- |
| 1 | Gateway `SessionRateLimiter` | 세션마다 토큰 버킷 4개(초당 이동 30·행동 20·조회 5·채팅 2) | 패킷 **폐기**. 60초 창에서 200번 넘치면 연결 종료 | `gateway.rate.limited{kind}` |
| 2 | Gateway `PacketDispatcher` | `BlockingCollection` 4개(샤드), 소프트 한도 10,000 | 외부 패킷이면 **세션 종료**(내부 패킷은 통과) | `gateway.queue.depth{shard}`, 경고 로그 |
| 3 | Gateway `RedisProcessor` | `BlockingCollection` **상한 없음**, 스레드 2개 | 세션당 1건 규칙이 상한을 대신함 | `gateway.work.queue.depth{queue="redis lookup"}` (고쳐짐: 이전에는 없음) |
| 4 | Gateway `FieldAdmissionProcessor` | `BlockingCollection` 10,000, 워커 2개 | `TryAdd` 실패 시 입장 **거절** | `gateway.work.queue.depth{queue="field admission"}`, `gateway.work.rejected{queue}` (고쳐짐: 이전에는 로그뿐) |
| 5 | Gateway→Field 링크 송신 | `SemaphoreSlim(1,1)`의 대기자 줄, **상한 없음** | 해당 없음(끝없이 쌓임) | `gateway.field.link.send.waiting{map,channel}` (고쳐짐: 이전에는 없음. 상한은 여전히 없다) |
| 6 | Field `_commands` | `ConcurrentQueue`, 8,192 | **거절**(이동은 소리 없이, 질의는 예외) | `field.queue.depth`, `field.queue.rejected{queue=command}` |
| 7 | Field `_publicPackets` | `ConcurrentQueue`, 전체 16,384·세션당 24 | 세션 한도는 시야 갱신 **건너뜀**, 전체 한도는 **거절** | `field.queue.depth`, `field.aoi.cycle.skipped`, `field.queue.rejected`, `field.queue.dropped` |
| 8 | Field `_transferRequests` | `ConcurrentQueue`, 256 | 전이 시작 **거절** | `field.queue.depth{queue="transfer request"}`(고쳐짐), `field.queue.rejected`, `field.queue.dropped` |
| 9 | Field `DbOperationProcessor` | `Channel` 3개: Admission 64·Save 256·Content 128 | `TryWrite` 실패 시 `Overloaded`로 **거절** | `field.db.queue.depth{lane}`, `field.db.queue.rejected{lane}` |
| 10 | Field `PlayerState` 입력 창 | 1초 창 30건 | 입력 **폐기**, 3번 쌓이면 이동 차단 | 없음 |
| 11 | DBWorker `DbRequestLimiter` | `SemaphoreSlim`, 동시 8(SQLite)·64 | HTTP 503으로 **거절** | `dbworker.limiter.rejected` |
| 12 | DBWorker `GameLogWriter` | `Channel`, 8,192, 처음에는 `DropWrite` → **`Wait` + `TryWrite`로 고침** | 새 줄 **폐기**, 이제 **센다** | `gamelog.events.accepted/dropped`, `gamelog.queue.depth` |
| 13 | Gateway·Field `GameLogClient` | `Channel`, 4,096, 처음에는 `DropWrite` → **`Wait` + `TryWrite`로 고침** | 새 줄 **폐기**, 이제 **센다** | `gamelog.client.dropped`, `gamelog.client.queue.depth` (고쳐짐: 이전에는 `Dropped` 속성이 지표로 나가지 않음) |
| 14 | NPCServer 루프 | 큐 없음. 맵마다 100ms 루프 | 밀리면 루프 지연으로 드러남 | `NpcMetrics.LoopDelay` |
| 15 | LoginServer 유입 제한 | ASP.NET 제한기: 인증 분당 30·전체 분당 600·SSE 동시 3 | HTTP 429로 **거절** | ASP.NET 기본 계측 |

숫자는 모두 코드의 현재 기본값이다. 이 표는 배압과 상한 큐의 표를 코드와 한 줄씩 대조해 고쳐 쓴 것이다. 문서와 어긋난 곳은 26.6.2절에 모았다.

### 26.2.2 새로 나오는 말

| 말 | 뜻 | 이 저장소에서 |
| --- | --- | --- |
| **액터(actor)** | 자기 상태를 혼자만 바꾸고, 바깥과는 메시지로만 이야기하는 실행 주체 | Field 게임 루프(월드 전체), Gateway 샤드 스레드(세션 상태), DB 레인 소비자 |
| **편지함(mailbox)** | 액터에게 오는 메시지가 차례로 쌓이는 큐 | `_commands`, 샤드 큐, DB 레인 |
| **상한 큐(bounded queue)** | 담을 수 있는 수가 정해진 큐 | 6·7·8·9번 등. 상한이 없는 곳은 3·5번 |
| **소프트 한도** | 넘는지 확인한 뒤 넣어서, 동시에 들어오면 조금 넘을 수 있는 상한 | `PacketDispatcher`, `_commands`(26.4.6절 실험) |
| **거절(reject)** | 새 일감을 받지 않고 호출자에게 실패를 알린다 | 4·6·8·9·11번 |
| **폐기(drop)** | 일감을 말없이 버린다. 호출자는 모를 수 있다 | 1·10·12·13번 |
| **건너뜀(skip)** | 이번 주기의 일을 통째로 생략하고 다음 주기가 따라잡게 한다 | 7번의 세션 한도 |
| **차단(block)** | 자리가 날 때까지 생산자를 기다리게 한다 | 이 저장소의 상한 큐에는 쓰지 않았다 |
| **토큰 버킷** | 일정 속도로 토큰이 차는 통. 일을 하나 하려면 토큰 하나를 꺼낸다 | 1번 |
| **레인(lane)** | 성격이 다른 일감을 나눠 세우는 줄 | 9번의 Admission·Save·Content |
| **head-of-line blocking** | 줄 맨 앞의 느린 일이 뒤의 빠른 일을 막는 현상 | 레인으로 푼 문제 |
| **샤드 키** | 일감이 어느 큐로 갈지 정하는 값 | 세션 ID의 해시 |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. 이 장의 용어(거절·폐기·건너뜀·차단)는 `docs/backpressure.md`가 쓰는 말을 따랐다.

### 26.2.3 왜 무제한 큐는 위험한가

> **실험의 성격**: 이 절의 표는 서버 코드가 아니라 이 장을 쓰며 **직접 만든 모형**의 실행 결과다. 소비자는 한 건에 200µs를 쓰고(초당 5,000건), 생산자는 초당 10,000건을 넣고, 항목은 1KB다. 서버의 실제 일감이 이렇다는 뜻이 아니라, 유입이 처리를 앞지를 때 큐의 정책별로 무슨 일이 생기는지 보이려는 것이다(Release, 한 번 실행, 값은 PC마다 다르다).

큐는 속도 차이를 흡수하는 **완충**이다. 일시적으로 유입이 처리를 앞서는 동안은 큐가 쌓였다가 줄어든다. 그러나 평균 유입이 평균 처리보다 계속 크면 어떤 크기의 큐도 결국 찬다. 큐에 상한이 없으면 "찬다"가 **"메모리가 끝없이 늘고 대기 시간이 끝없이 늘어난다"**로 번진다.

| 경과 | 무제한: 쌓인 수 | 무제한: 지금 꺼낸 요청이 기다린 시간 | 상한 1,000+거절: 쌓인 수 | 상한: 기다린 시간 | 상한: 거절 누계 |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 1초 | 5,299 | 0.53초 | 1,000 | 0.20초 | 4,260 |
| 2초 | 10,580 | 1.06초 | 1,000 | 0.21초 | 9,450 |
| 4초 | 20,860 | 2.09초 | 1,000 | 0.20초 | 19,721 |
| 8초 | 41,546 | 4.15초 | 1,000 | 0.20초 | 40,055 |

무제한 큐는 처리하는 만큼은 똑같이 처리한다(8초 동안 소비 39,413건 대 39,834건). 차이는 **기다리는 줄이 어디까지 자라느냐**다. 표의 "기다린 시간"은 그 순간 큐에서 꺼낸 요청이 큐에서 보낸 시간이다. 선입선출이므로 이것은 큐에서 가장 오래된 요청의 나이다. 8초째에는 4.15초다. 그 순간 **새로 들어온 요청**은 앞에 41,546건이 있으므로 초당 약 4,900건을 처리하는 소비자를 기다리는 데 약 8.5초가 걸린다(41,546 ÷ 4,900, 이것은 측정이 아니라 산술이다). 쌓이는 속도는 초당 약 5,200건이고 항목이 1KB라면 메모리는 초당 약 5MB씩 늘어, 이대로 한 시간이면 약 18GB다(항목 크기를 1KB로 가정한 산술이며 서버의 실제 일감 크기는 다르다). 게임에서 4초 넘게 늦게 처리되는 이동 입력은 그 사이 클라이언트가 이미 다른 위치로 보정한 뒤라 쓸모가 없다. **처리는 하는데 모두 늦는** 서버가 되는 것이다.

상한을 두면 같은 유입에서 이렇게 된다. 큐는 1,000에서 멈추고 새 요청도 앞의 1,000건만 기다리면 되므로 약 0.2초면 처리된다. 대신 들어온 일감의 약 절반(8초 동안 40,055건)을 거절한다. 거절은 아프지만 **누구를 거절하는지를 우리가 정한다.** 상한이 없으면 서버가 죽을 때까지 모두를 같은 고통에 몰아넣는다.

![큐가 차오르는 모습: 무제한 큐는 8초에 41,546건까지, 상한 1,000인 큐는 1,000에서 멈춘다](../images/ch26-queue-filling.svg)

위 그림은 이 표의 값으로 그린 것이다. 막대의 높이가 쌓인 수이고 두 큐의 눈금이 같다. 상한 큐의 막대가 거의 보이지 않는다는 것이 요점이다. 이 시간은 10초마다 처음부터 반복한다.

세 번째 정책, **차단**도 같은 모형에 넣어 봤다. 상한 1,000에 `Add`(자리가 날 때까지 기다림)를 쓰면 쌓인 수는 1,000이고 대기도 0.2초로 같지만 **거절이 0건이다.** 대신 생산자가 느려졌다. 8초 동안 생산한 수가 40,679건으로, 소비율(초당 약 5,000)에 맞춰졌다. 이것이 진짜 배압이다. 하류의 속도가 상류의 속도를 정한다. 그런데 게임 서버는 대개 이것을 쓸 수 없다. 생산자가 **게임 루프나 소켓 수신 스레드**라면 기다리는 순간 다른 모든 세션이 멈추기 때문이다(26.2.5절).

**상한은 어떻게 정하는가.** 가장 단순한 식은 `상한 ≈ 감당할 수 있는 최대 대기 시간 × 소비율`이다. 위 모형에서는 0.2초 × 5,000건/초 = 1,000이다. `FieldRuntime`의 `_commands` 상한 8,192에 대해서는 코드 주석(17행)이 "루프가 50ms마다 큐를 비우므로 이보다 쌓였다면 이미 감당하지 못하는 상태다"라고만 적었다. 8,192라는 수가 측정으로 정해졌다는 근거를 코드와 문서에서 찾지 못했다. 정직하게 말하면 **감각으로 정한 안전망**이다. 성능 기준선 문서는 이 상한을 4,096이라고 적고 있어(12장의 정리 참고) 두 값 중 어느 쪽이 현재 값인지도 코드로만 확인된다.

### 26.2.4 액터 모델과 이 저장소의 대응

**액터 모델**은 동시성 프로그램을 다루는 오래된 방식이다. 규칙은 셋이다. (1) 상태는 한 액터만 바꾼다. (2) 액터끼리는 메시지로만 이야기한다. (3) 액터는 편지함의 메시지를 한 번에 하나씩 처리한다. 셋이 지켜지면 상태에 잠금이 필요 없다. 한 번에 한 메시지만 처리하므로 "검사하고 바꾸기" 사이에 다른 코드가 끼어들 수 없다.

```mermaid
flowchart LR
  A["소켓 수신 스레드"] -->|"메시지"| M["편지함<br/>상한 있는 큐"]
  B["HTTP 핸들러"] -->|"메시지"| M
  C["DB 완료 콜백"] -->|"메시지"| M
  M --> X{{"액터<br/>상태를 혼자 바꾼다"}}
  X -->|"답장(TaskCompletionSource)"| B
  X -->|"밖으로 나가는 편지함"| O["송신 큐"]
```

이 저장소에는 액터가 한 군데가 아니라 **여러 겹**으로 있다. 같은 모양을 서로 다른 크기로 반복한다.

| 액터의 부품 | Field | Gateway | DB 레인 |
| --- | --- | --- | --- |
| 상태 소유자 | 게임 루프(월드 전체) | 샤드 스레드(그 세션들의 상태) | 레인 소비자(요청 순서) |
| 편지함 | `_commands` | 샤드 `BlockingCollection` | `Channel` |
| 메시지 | `Action` 클로저 | `NetworkPacket` | `Func<CancellationToken, Task>` |
| 답장 | `TaskCompletionSource` | 내부 패킷(`TokenLookupResult` 등) | `TaskCompletionSource` |
| 주소 | `admissionId`와 `RouteEpoch` | 세션 ID의 해시 | 레인 종류 |

완전한 액터 프레임워크(Orleans, Akka 같은 것)와 다른 점도 분명히 해 둔다. 첫째, **액터의 단위가 크다.** 캐릭터마다 액터를 두지 않고 프로세스 하나(맵·채널 하나)가 액터 하나다. 같은 맵 안의 모든 캐릭터는 한 편지함을 공유하므로 한 캐릭터의 느린 명령이 같은 맵 모두를 늦춘다(12장의 틱 예산이 그 한계다). 둘째, 메시지가 **클로저**라 직렬화되지 않고 프로세스 밖으로 보낼 수 없다. 셋째, 액터가 죽었을 때 다시 띄우는 감독(supervision)이 없다. 루프가 죽으면 프로세스가 내려간다(12장 12.5절). 이 단순함이 이 저장소의 선택이고, 대안(맵당 액터, 캐릭터당 액터, ECS)과의 비교는 [게임 루프](../part4-field/ch12-tick-loop.md)의 표가 정리해 두었다.

### 26.2.5 정책을 고르는 기준

큐가 가득 찼을 때의 정책은 네 가지(+ 마지막 수단 하나)다. 어느 것이 맞는지는 **일감의 성격**이 정한다.

| 정책 | 언제 맞나 | 이 저장소의 사례 | 위험 |
| --- | --- | --- | --- |
| **거절** | 보낸 쪽이 나중에 다시 시도해도 되는 요청 | DB 레인의 `Overloaded`, 입장 큐, `_commands`의 질의, `DbRequestLimiter`의 503 | 호출자가 실패 원인을 못 받으면 사용자는 영문을 모른다 |
| **폐기·건너뜀** | 최신 값만 의미가 있고 옛 값은 쓸모없는 일감 | AOI 시야 갱신(밀린 세션은 이번 주기를 건너뜀), 수명 지난 큐 항목, 게임 로그 | 조용히 사라지면 아무도 모른다. **반드시 센다** |
| **차단** | 생산자를 늦춰도 안전한 곳 | (이 저장소의 상한 큐에는 없음) 배치 도구, 별도 스레드의 내부 파이프 | 생산자가 게임 루프나 수신 스레드면 서버 전체가 멈춘다 |
| **연결·세션 종료** | 넘치게 만드는 쪽이 과한 클라이언트 | `PacketDispatcher`의 소프트 한도, 속도 제한 위반 200회 | 정상 사용자가 걸리면 그것대로 장애다 |

![큐가 가득 찼을 때 정책을 고르는 결정 순서](../images/ch26-policy-decision.svg)

질문은 위에서 아래로 던진다. **(1) 보낸 쪽이 다시 시도할 수 있는가?** 그렇다면 거절이다. 호출자에게 "지금은 안 된다"를 빨리 알리면 호출자가 재시도하거나 사용자에게 알릴 수 있다. DB 레인이 `Overloaded`를 즉시 돌려주는 것이 그 예다. **(2) 최신 값만 의미가 있는가?** 그렇다면 오래된 것을 버린다. AOI 시야는 "지금 무엇이 보이는가"라서 밀린 세션은 이번 주기를 통째로 건너뛰고, 다음 주기가 그동안의 차이를 한 번에 담는다. 오래된 위치 delta를 하나하나 보내지 않는다. **(3) 생산자를 늦춰도 안전한가?** 그렇다면 차단한다. 이 저장소는 이 답이 "예"인 상한 큐를 만들지 않았다. 생산자가 항상 소켓 스레드나 루프 같은 **멈추면 안 되는 스레드**이기 때문이다. **(4) 그것도 아니면** 넘치게 만드는 세션을 끊는다.

어느 정책이든 두 가지는 공통이다. **버리거나 거절한 일감은 센다.** 그리고 유휴 상태에서 그 숫자가 0이 아니면 용량을 늘리기 전에 **생산 폭주나 소비 정지**를 먼저 조사한다. 이것은 `docs/lessons-learned.md`가 "버려도 되지만 세어는 둬야 한다"로 적어 둔 교훈이다.

### 26.2.6 어떤 큐를 쓸까: `ConcurrentQueue`, `BlockingCollection`, `Channel`

세 가지는 쓰임이 다르다. 이 저장소의 선택은 **소비자가 어떻게 기다리는가**로 갈린다.

| | `ConcurrentQueue<T>` | `BlockingCollection<T>` | `Channel<T>` |
| --- | --- | --- | --- |
| 소비자 | 정해진 박자에 꺼내 본다(폴링) | 전용 스레드가 **블로킹**으로 기다린다 | `await`로 **비동기**로 기다린다 |
| 상한 | 없음. 직접 `Count`를 비교해야 한다 | 생성자 인자 | `BoundedChannelOptions` |
| 가득 찼을 때 | 해당 없음 | `TryAdd`는 즉시 `false`, `Add`는 차단 | `FullMode`와 `TryWrite`/`WriteAsync`의 조합이 정한다 |
| 이 저장소 | Field `_commands`, `_publicPackets`, `_transferRequests` | Gateway `PacketDispatcher`, `RedisProcessor`, `FieldAdmissionProcessor` | Field `DbOperationProcessor`, 게임 로그 |
| 왜 | 루프는 50ms마다 **한 번에 비운다**. 막고 기다릴 이유가 없다 | Gateway는 의도적으로 `async` 대신 전용 스레드와 블로킹을 쓴다([Gateway 설계](../../GatewayServer/ARCHITECTURE.md) 3절) | DB 호출이 `async`라 소비자도 `async`여야 스레드를 붙잡지 않는다 |

`ConcurrentQueue`는 상한이 없으므로 이 저장소는 넣기 직전에 `Count`를 비교한다(`if (_commands.Count >= MaxPendingCommands)`). 여러 스레드가 동시에 이 확인을 지나면 상한을 조금 넘길 수 있다. 이것이 "소프트 한도"의 뜻이고, 26.4.6절에서 실제로 넘는 것을 본다. `BlockingCollection`은 내부가 `ConcurrentQueue`와 두 개의 세마포어로 되어 있어 상한과 블로킹 소비를 얹어 준다.

`Channel`은 가장 주의가 필요하다. **`FullMode`와 `TryWrite`의 반환값의 뜻이 모드마다 다르기 때문이다.** `Wait` 모드의 `TryWrite`는 가득 차면 `false`를 돌려준다(거절). 그런데 `DropWrite` 모드의 `TryWrite`는 가득 차도 **`true`를 돌려주고 항목은 버린다.** 이 차이를 놓치면 "버린 수를 센다"고 믿은 코드가 아무것도 세지 못한다. 이 저장소가 정확히 그 함정에 빠져 있고, 26.3.11절에서 실행으로 확인한다. 같은 `Channel`인 DB 레인(`Wait` + `TryWrite`)은 올바르게 쓰고 있어 둘을 나란히 놓으면 차이가 선명하다.

---

## 26.3 코드 따라가기

이동 입력 패킷 하나가 클라이언트에서 Field 월드에 닿기까지 거치는 큐를 순서대로 따라간다. 도중에 곁가지(Redis 조회, 입장, DB 호출)로 빠지는 큐도 차례로 만난다. 각 절 끝에는 직접 실행한 결과를 붙였다. 실험 코드는 저장소 밖의 임시 프로젝트(`scratchpad/ch26/lab`)이고, 저장소의 실제 클래스(`PacketDispatcher`, `SessionRateLimiter`, `FieldRuntime`, `DbOperationProcessor` 등)를 프로젝트 참조로 직접 불러 썼다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant S as 샤드 스레드<br/>(PacketDispatcher)
  participant L as SessionRateLimiter
  participant K as 링크 송신 잠금<br/>(SemaphoreSlim)
  participant R as Field 수신 루프
  participant Q as _commands 큐
  participant G as 게임 루프
  C->>S: MoveInput (샤드 큐에 넣는다)
  S->>L: Allow(세션, 이동)
  L-->>S: 토큰 있음 (없으면 폐기)
  S->>K: ForwardMoveAsync (기다리지 않는다)
  K->>R: TCP로 한 프레임
  R->>Q: QueueMove (가득 차면 거절)
  Q->>G: 틱마다 끝까지 비운다
  G->>G: 검증 후 ApplyMove
```

이동 입력 하나가 지나는 큐는 **네 개**다(샤드 큐, 토큰 버킷, 링크 송신 잠금, `_commands`). 이 중 상한이 분명한 곳은 둘뿐이라는 점이 이 절의 결론을 미리 말해 준다.

### 26.3.1 첫 관문: 세션별 토큰 버킷 (`SessionRateLimiter`)

큐에 들어가기 **전에** 막는 것이 가장 싸다. `PacketDispatcher`의 처리 루프는 패킷을 핸들러에 넘기기 전에 속도 제한부터 본다. 여기서 버리면 Field 게임 루프와 DB까지 가는 비용이 아예 발생하지 않는다.

토큰 버킷의 아이디어는 이렇다. 통에 토큰이 일정 속도로 차고(초당 `rate`개), 통의 크기는 `rate`개다. 패킷 하나를 통과시키려면 토큰 하나를 꺼낸다. 토큰이 없으면 통과하지 못한다. 통이 가득 찼다면 순간적으로 `rate`개까지 몰려도 통과하고, 그 뒤에는 평균 초당 `rate`개로 줄어든다. "잠깐 몰리는 것은 통과시키고 꾸준한 과부하만 막는다"는 성질이다.

```csharp
    // 1초에 rate개를 채우고 최대 rate개까지 모아 두는 버킷. 잠깐 몰리는 것은 통과시키고 꾸준한 과부하만 막는다.
    private sealed class Bucket(int ratePerSecond, long startedAt, long timestampFrequency)
    {
        private readonly double _rate = Math.Max(1, ratePerSecond);
        private double _tokens = Math.Max(1, ratePerSecond);
        private long _lastRefill = startedAt;

        public bool Take(long timestamp)
        {
            var elapsed = (timestamp - _lastRefill) / (double)timestampFrequency;
            if (elapsed > 0)
            {
                _lastRefill = timestamp;
                _tokens = Math.Min(_rate, _tokens + elapsed * _rate);
            }
            if (_tokens < 1d) return false;
            _tokens -= 1d;
            return true;
        }
    }
```
*`GatewayServer/Networking/SessionRateLimiter.cs:119-138`*


- **122행** 한 초에 `rate`개를 채운다. `Math.Max(1, ...)`는 설정이 0이어도 버킷이 영영 막히지 않게 한다.
- **123행** 처음에는 통이 가득 찬 채로 시작한다(`_tokens = rate`). 접속 직후 몰리는 패킷이 바로 막히지 않는다.
- **128~133행** 호출될 때마다 지난 시간만큼 토큰을 채운다. 타이머가 따로 없다. 필요할 때 계산한다(lazy refill). 가득 찬 통의 크기를 넘지 않게 `Math.Min`으로 자른다.
- **134~136행** 토큰이 1 미만이면 거절(`false`), 아니면 하나 꺼내고 통과다.
- 시간은 `TimeProvider`의 단조 눈금(`GetTimestamp`)이다. 벽시계가 아니므로 시계 조정에 흔들리지 않고, 단위 테스트에서 `FakeTimeProvider`로 시간을 밀어 볼 수 있다.

버킷을 세션 안에서 종류별로 네 개 두는 이유는 호출 쪽에 있다.

```csharp
    public bool Allow(string sessionId, ushort packetId)
    {
        var kind = KindOf(packetId);
        var buckets = _sessions.GetOrAdd(sessionId, _ => new Buckets(_options, _time));
        if (buckets.Take(kind, _time.GetTimestamp())) return true;

        _metrics.RateLimited(kind.ToString());
        // 한 번 넘친 것은 조용히 버리고, 짧은 시간 안에 계속 넘치는 세션만 끊는다.
        // 화면 전환처럼 순간적으로 몰리는 정상 동작까지 끊으면 그것대로 장애다.
        if (buckets.Violations < _options.RateLimitViolationsBeforeClose) return false;
        _logger.LogWarning("세션 {SessionId} 유입 제한 초과 — 종료. Kind={Kind}", sessionId, kind);
        buckets.RequestClose = true;
        return false;
    }
```
*`GatewayServer/Networking/SessionRateLimiter.cs:41-54`*


- **43~45행** 패킷 ID로 종류(이동·행동·조회·채팅)를 정하고, 세션의 버킷 묶음을 찾거나 만들어 토큰을 꺼내 본다.
- **47행** 막히면 종류별로 센다(`gateway.rate.limited{kind}`). **폐기는 반드시 센다**의 구현이다.
- **48~53행** 한 번 넘친 것은 조용히 버리고, 짧은 시간에 계속 넘치는 세션만 끊는다. 주석이 이유를 말한다. "화면 전환처럼 순간적으로 몰리는 정상 동작까지 끊으면 그것대로 장애다." 그래서 기본값은 **60초 안에 200번**이다.

한도는 `GatewayOptions`에서 온다.

```csharp
    // 세션 하나가 초당 보낼 수 있는 패킷 수. 종류별로 나눈다.
    // 이동은 Field의 PlayerState.SetInput 한도(초당 30)보다 크면 안 된다. 크면 Gateway를 통과한 정상 입력이
    // Field에서 한도 위반으로 쌓여 이동이 영구 차단된다.
    public int MoveInputRatePerSecond { get; set; } = 30;
    public int ActionRatePerSecond { get; set; } = 20;
    public int QueryRatePerSecond { get; set; } = 5;

    // 채팅은 따로 센다. 조회와 같은 버킷에 두면 화면 한 번 열 때 채팅이 막히고,
    // 반대로 채팅에 맞춰 조회 한도를 올리면 목록 조회가 남용 통로가 된다.
    public int ChatRatePerSecond { get; set; } = 2;

    /// <summary>채팅에서 가릴 낱말. 기획 자료라 설정으로 뺀다 — 바꾸려고 재배포하지 않기 위해서다.</summary>
    public List<string> BannedWords { get; set; } = [];

    // 제한을 이만큼 넘긴 세션은 끊는다. 화면 전환처럼 잠깐 몰리는 정상 동작과 구분하기 위한 여유다.
    public int RateLimitViolationsBeforeClose { get; set; } = 200;

    // 위반 횟수는 이 시간 안의 것만 센다. 수명 내내 누적하면 오래 접속한 정상 사용자도 언젠가 끊긴다.
    public int RateLimitViolationWindowSeconds { get; set; } = 60;
```
*`GatewayServer/GatewayOptions.cs:97-115`*


| 종류 | 초당 한도 | 해당 패킷 | 이 값이 이렇게 나뉜 이유 |
| --- | ---: | --- | --- |
| 이동 | 30 | `MoveInput` | 이동은 초당 수십 번이 정상이다. 표준 클라이언트는 50ms마다(초당 20건) 보낸다. Field의 입력 창(초당 30건)을 넘으면 안 되므로 같은 값으로 맞췄다(아래 절) |
| 행동 | 20 | 공격·스킬·부활·장비·파티·상점·퀘스트·거래·채널 변경 등 | 상태를 바꾸는 명령이다. 조회와 섞으면 창 몇 개만 열어도 파티 수락이 조용히 사라졌다(교훈 문서의 "유입 제한 버킷" 사례) |
| 조회 | 5 | 그 밖의 모든 패킷(기본값) | 목록 조회는 화면을 열 때만 필요하다 |
| 채팅 | 2 | `ChatRequest` | 사람이 치는 속도가 상한이다. 조회와 섞으면 둘 중 하나는 반드시 잘못된 한도를 갖는다 |

종류를 넷으로만 나눈 것은 의도다. 소스 주석이 말한다. "더 잘게 나누면 표만 늘고 판단은 나아지지 않는다." 위반을 세는 방식도 단순하다.

```mermaid
stateDiagram-v2
  [*] --> 정상
  정상 --> 정상: 토큰 있음, 통과
  정상 --> 위반중: 토큰 없음, 패킷 폐기, 위반 +1
  위반중 --> 위반중: 토큰 없음, 폐기, 위반 +1
  위반중 --> 정상: 토큰이 다시 참, 통과
  위반중 --> 종료: 60초 창 안에서 위반 200번
  종료 --> [*]
```

위반 횟수는 **패킷이 막힐 때만** 센다. 창이 지났는지도 막히는 순간에 비교해 0으로 되돌린다(`Buckets.Take`). 단위 테스트 `SessionRateLimiterTests`가 두 가지를 고정한다. 창 안에서 계속 넘치면 끊는다. 띄엄띄엄 넘친 위반은 누적되지 않는다.

**[실행 확인]** 관련 단위 테스트를 돌렸다.

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~DbOperationProcessorTests|FullyQualifiedName~SessionRateLimiterTests|FullyQualifiedName~PlayerInputTests|FullyQualifiedName~FieldRuntimeResilienceTests"
```

`통과! - 실패: 0, 통과: 9, 건너뜀: 0, 전체: 9, 기간: 345 ms`(2026-10-22 15:03 KST).

#### 상위 한도와 하위 한도의 어긋남 (고침)

이 버킷이 막아 주는 값과 안쪽에서 막는 값은 같아야 한다. Field의 `PlayerState.SetInput`은 이동 입력을 1초 창에서 `MaxInputsPerSecond`(30)건까지만 받는다. 고치기 전에는 Gateway 쪽 기본값이 40이어서 둘이 어긋나 있었다. 아래 실험과 표는 **고치기 전(Gateway 한도 40)** 상태에서 돌린 것이다.

```csharp
    public bool SetInput(MoveInput input, long timestamp)
    {
        if (Dead || MovementBlocked || Transferring || input.DirectionX is < -1 or > 1 || input.DirectionY is < -1 or > 1 || input.Sequence <= LastInputSequence) return false;
        if (_time.GetElapsedTime(_inputWindowStart, timestamp) >= InputWindow) { _inputWindowStart = timestamp; _inputCount = 0; }
        if (++_inputCount > MaxInputsPerSecond)
        {
            if (++_inputViolations >= 3) MovementBlocked = true;
            return false;
        }
```
*`FieldServer/World/PlayerState.cs:134-142`*


- **137행** 1초가 지나면 창을 새로 연다.
- **138~142행** 창 안에서 `MaxInputsPerSecond`(30)건을 넘기면 그 입력은 버리고 위반으로 센다. 위반이 **3번** 쌓이면 `MovementBlocked`가 켜진다. 13장에서 본 대로 이 값을 끄는 코드는 없다.

고치기 전의 Gateway는 토큰 버킷(초당 40건에 최대 40개 저장)이고 Field는 고정 창(1초에 30건)이었다. **값도 다르고 방식도 다르다.** 상위가 40을 통과시키는데 하위가 30에서 막으면, 상위를 통과한 정상 입력이 하위에서 위반이 된다. 그때 실제 두 클래스를 이어 붙여 실행했다. 클라이언트가 이동 입력을 초당 N건 일정하게 10초 보낼 때, 한 초마다 Field가 받아들인 수다.

![고치기 전 Gateway 한도 40과 Field 한도 30의 어긋남을 보인 표](../images/ch26-limit-gap.svg)

| 초당 전송 | Gateway 통과 | 1초째 | 2초째 | 3초째 | 4초째 | 5초째 | 6~10초째 | 결과 |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| 20 | 20/s | 20 | 20 | 20 | 20 | 20 | 20 | 정상 |
| 30 | 30/s | 30 | 30 | 29 | 29 | 2 | 0 | 5초째에 이동 차단 |
| 35 | 35/s | 30 | 0 | 0 | 0 | 0 | 0 | 첫 1초 안에 차단 |
| 40 | 40/s | 30 | 0 | 0 | 0 | 0 | 0 | 첫 1초 안에 차단 |

**[실행 확인]** (`SessionRateLimiter`와 `PlayerState.SetInput`을 `FakeTimeProvider` 하나로 이어 붙인 임시 프로젝트, Release. Gateway 한도가 40이던 때의 결과이고, 한도를 30으로 고친 뒤에는 다시 돌리지 않았다.) 해석할 것이 세 가지다.

1. **표준 클라이언트(초당 20건)는 안전하다.** 평소에는 이 어긋남에 닿지 않는다. 두 한도가 어긋나 있어도 지금까지 사고로 드러나지 않은 이유다.
2. **정확히 30건이어도 막힌다.** 일정 간격 30건이 1초 창 경계에서 31번째가 창 안으로 끼어드는 일이 간헐적으로 생겨 위반이 쌓이고, 5초째에 세 번을 채웠다. 고정 창은 경계에서 흔들리는 성질이 있다. 실제 네트워크는 도착 간격이 이보다 훨씬 흔들린다.
3. **35건과 40건은 Gateway가 전부 통과시키는데 Field가 첫 1초에 영구 차단한다.** Gateway의 버킷은 정체 뒤 몰려온 입력을 40건까지 흘려보낸다. 정체가 풀리며 한꺼번에 도착한 정상 입력이 같은 처지다. 13장에서 코드로만 추론했던 이 약점을 실행으로 확인한 것이다.

고치는 방향은 단순하다. **하위 한도는 상위 한도보다 같거나 커야 한다.** 상위가 통과시킨 정상 입력을 하위가 위반으로 세지 않아야 하기 때문이다. 어느 값이 의도한 값인지는 고치기 전에는 코드나 문서에서 찾지 못했는데, 저장소는 **Gateway를 30으로 내리는 쪽**을 골랐다. `GatewayOptions.MoveInputRatePerSecond` 기본값이 30이 되었고(위 인용), Field 쪽의 30은 `PlayerState.MaxInputsPerSecond` 상수로 이름을 얻어 `SetInput`이 쓴다. 두 값이 따로 적혀 있으면 한쪽만 바뀌는 일이 생기므로, 둘을 잇는 단위 테스트(`Gateway_이동_한도는_Field_입력_한도를_넘지_않는다`)가 `new GatewayOptions().MoveInputRatePerSecond <= PlayerState.MaxInputsPerSecond`를 확인한다. 이 한 줄이 이 불변식을 지킨다. 누가 Gateway 값을 40으로 되돌리면 바로 깨진다.

**남은 한계.** 값을 같게 맞춰도 방식이 다르다는 점은 그대로다. Gateway는 토큰 버킷, Field는 고정 창이다. 위 표의 "초당 30건 일정하게" 줄에서 보았듯 정확히 30건을 일정하게 보내는 클라이언트도 창 경계에서 위반이 쌓일 수 있다. 이 가능성은 고치기 전 실험으로 본 것이고 한도를 30으로 고친 뒤에는 다시 돌려 보지 않았다. 표준 클라이언트(초당 20건)에는 여유가 있다. 서로 다른 방식의 한도를 어떻게 하나의 규칙으로 묶을지는 열려 있다. 이동 입력 검증은 [14장](../part4-field/ch14-map-movement.md)이 다시 다룬다.

### 26.3.2 샤드 큐: `PacketDispatcher`

토큰 버킷을 통과하기 전에 패킷은 먼저 **샤드 큐**에 들어간다. 이 큐가 Gateway 안에서 가장 중요한 편지함이다. 세션 상태를 만지는 모든 코드가 이 큐를 소비하는 스레드 위에서 돈다.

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
```
*`GatewayServer/Networking/PacketDispatcher.cs:79-102`*


- **88행** 세션 ID로 샤드를 고른다. `ShardOf`(101~102행)는 `sessionId.GetHashCode()`를 샤드 수로 나눈 나머지다. 같은 세션은 늘 같은 샤드 큐로 가고, 큐 하나는 스레드 하나가 소비하므로 **한 세션의 패킷은 도착한 순서대로** 처리된다. 순서 보장과 세션 상태의 잠금 없는 접근이 같은 장치에서 나온다. 이것이 "공유 큐 하나에 워커 N개"를 쓰지 않은 이유다(같은 세션의 `LoginRequest`와 `ClientDisconnected`가 다른 워커에서 겹칠 수 있다. [Gateway 설계](../../GatewayServer/ARCHITECTURE.md) 3.2절).
- **91~96행** 소프트 한도다. 큐 길이가 `_queueSoftLimit`(기본 10,000) 이상이면 **그 세션을 끊고** 패킷을 넣지 않는다. 문서 표는 "외부 패킷 폐기"라고만 적었지만 코드는 폐기와 함께 세션 종료까지 한다(26.6.2절).
- **90행 주석** 내부 패킷(해제 통지, Redis 조회 결과)은 한도에서 **면제**된다. 이유가 정확하다. 내부 패킷이 유실되면 상태 누수가 생긴다. 예를 들어 `ClientDisconnected`가 사라지면 그 세션의 등록을 아무도 정리하지 못한다. 그래서 바깥에서 오는 일감만 제한하고 안에서 오는 일감은 항상 받는다. Field의 `_commands`가 외부 요청과 내부 콜백을 다르게 다루는 것과 같은 원칙이다.
- **98행** `TryAdd`다. 이 큐는 상한 없는 `BlockingCollection`이라 항상 성공한다(`CompleteAdding` 뒤에만 실패). 상한은 91행의 `Count` 비교가 전부이므로 **소프트**다.

소비하는 쪽은 한 줄이다.

```csharp
    private void Run(BlockingCollection<NetworkPacket> queue)
    {
        foreach (var packet in queue.GetConsumingEnumerable())
        {
            try
            {
                var id = PacketHeader.ReadId(packet.Data);

                // 내부 전용 ID를 네트워크로 보낸 위조 패킷.
                if (!packet.IsInternal && id >= PacketIdRange.InternalStart)
                {
                    _logger.LogWarning("내부 전용 패킷 위조 Id={PacketId} Session={SessionId} — 종료", id, packet.SessionId);
                    _connections.Close(packet.SessionId);
                    continue;
                }

                // 유입 제한은 처리기 앞에서 본다. 여기서 버리면 Field 게임 루프와 DB까지 가는 비용이 아예 없다.
                if (!packet.IsInternal && !_rateLimiter.Allow(packet.SessionId, id))
                {
                    if (_rateLimiter.ShouldClose(packet.SessionId)) _connections.Close(packet.SessionId);
                    continue;
                }
```
*`GatewayServer/Networking/PacketDispatcher.cs:130-151`*


- **132행** `GetConsumingEnumerable()`은 큐가 빌 때까지 꺼내고, 비면 블로킹으로 기다린다. 전용 스레드라서 가능한 방식이다.
- **139~144행** 내부 전용 ID를 바깥에서 보낸 위조 패킷은 곧바로 세션을 끊는다.
- **146~151행** **속도 제한이 핸들러보다 앞이다.** 주석 그대로 "여기서 버리면 Field 게임 루프와 DB까지 가는 비용이 아예 없다". 위반이 쌓인 세션이면 끊는다(`ShouldClose`).
- 한 패킷의 처리 중 예외(167~172행)는 **그 세션만** 끊는다. 처리 상태를 신뢰할 수 없다는 이유다. 한 세션의 버그가 샤드 전체를 멈추지 못하게 한다.

여기에는 읽는 순간 알아채기 어려운 성질이 하나 있다. **샤드 큐는 세션 하나의 것이 아니라 샤드의 것이다.** 샤드 큐 하나를 연결 수 2,000 ÷ 샤드 4 = 평균 500세션이 같이 쓴다. 한 세션이 큐를 채웠다면 그 순간 도착하는 **다른 세션의 패킷이 먼저 한도에 걸려 끊긴다**(91행은 "누구의 패킷인가"를 보지 않는다). 그래서 세션별 토큰 버킷이 앞에서 막아 주는 것이 중요하다. 세션 하나가 보낼 수 있는 양이 초당 67건(40+20+5+2)으로 막혀 있으면 한 샤드의 최악 유입은 500 × 67 = 33,500건/초이고, 한도 10,000은 그 0.3초치다(산술이며 모든 세션이 동시에 모든 종류의 한도를 꽉 채운다는 극단 가정이다). 이 두 장치는 서로 짝이다.

**[실행 확인]** 임시 프로젝트에서 `Start()`를 부르지 않고(소비자 없이) 소프트 한도를 100으로 줄인 `PacketDispatcher`에 한 세션의 외부 패킷 150건을 넣었다.

```text
외부 패킷 150건을 한 세션에서 넣은 뒤 샤드 깊이
  gateway.queue.depth{shard=3} = 100         (다른 샤드는 0)
포화 경고 로그 수 = 50
같은 세션에 내부 패킷 50건 추가
  gateway.queue.depth{shard=3} = 150
```

100건에서 멈추고 나머지 50건은 경고 로그와 함께 버려졌다(세션 종료 시도). 이어서 내부 패킷 50건은 한도를 넘어서도 들어가 깊이가 150이 됐다. 90행의 면제가 실제로 동작한다. 세션 ID 10,000개(GUID)를 샤드 4개로 나눈 분포는 2,506 / 2,470 / 2,585 / 2,439로 고르다. 한 가지 주의점이 있다. `string.GetHashCode()`는 .NET에서 **프로세스마다 다른 시드**를 쓰므로 같은 프로세스 안에서만 일관된다. 샤드 번호를 프로세스 사이나 재기동 사이의 약속으로 쓰면 안 된다. 지금은 샤드가 프로세스 안의 큐 번호일 뿐이라 문제없다.

### 26.3.3 상한을 숫자 대신 불변식으로 둔 큐: `RedisProcessor`

핸들러가 Redis 조회를 넘기는 큐다. 만드는 줄을 보면 상한이 없다.

```csharp
    private readonly BlockingCollection<TokenLookupRequest> _queue = new();
```
*`GatewayServer/Redis/RedisProcessor.cs:29-29`*


그런데 이 큐에 넣는 쪽은 `LoginHandler` 하나이고, 넣기 전에 규칙이 있다.

```csharp
        // 이미 로그인했거나 조회가 진행 중이면 중복 요청이다.
        if (_users.Find(sessionId) != null || !_pendingLogins.TryAdd(sessionId, 0))
        {
            Reply(sessionId, GatewayErrorCode.AlreadyLoggedIn);
            return;
        }
```
*`GatewayServer/Handlers/LoginHandler.cs:73-78`*


```csharp
        // Redis 조회는 전용 스레드에 맡기고 여기서는 블로킹하지 않는다. 결과는 내부 패킷으로 돌아온다.
        if (!_redis.Enqueue(new TokenLookupRequest(sessionId, request.AccountId, request.EnterFieldToken)))
        {
            _pendingLogins.TryRemove(sessionId, out _);
            Reply(sessionId, GatewayErrorCode.TokenLookupFailed);
            _connections.Close(sessionId);
        }
```
*`GatewayServer/Handlers/LoginHandler.cs:89-95`*


- **74행** 조회가 진행 중인 세션(`_pendingLogins`)이 또 `LoginRequest`를 보내면 `AlreadyLoggedIn`으로 돌려보내고 **큐에 넣지 않는다.** 결과가 돌아올 때 `_pendingLogins`에서 지워진다.
- **90행** 넣지 못하면(`TryAdd`가 `false`, 종료 중에만 일어난다) 진행 표식을 지우고 `TokenLookupFailed`를 답한 뒤 연결을 닫는다.

따라서 이 큐에 한꺼번에 들어 있을 수 있는 요청은 **세션당 최대 1건**이고, 세션 수는 `MaxConnectionNumber`(2,000)가 막는다. **상한을 숫자로 두지 않고 불변식으로 둔 것**이다. 장점은 거절 코드가 필요 없다는 것이다. 단점도 분명하다. 불변식이 깨지면(예: 다른 경로가 이 큐에 `Enqueue`를 더하면) 조용히 무제한이 되고, 이 큐에는 깊이 지표도 없어 아무도 알아채지 못한다. 배압과 상한 큐의 표는 이 큐를 "단일 직렬 처리기, 호출자 취소·지연"이라고 적었지만 코드는 스레드 2개, 상한 없는 `BlockingCollection`이고 취소 개념도 없다(26.6.2절).

### 26.3.4 입장 큐: `FieldAdmissionProcessor`

입장·재개·퇴장 일감은 별도 큐와 워커로 간다. Field를 **동기 HTTP로 블로킹 호출**하기 때문에 샤드 스레드에서 직접 부를 수 없다(10장 10.3.6절).

```csharp
        _commands = new BlockingCollection<FieldAdmissionCommand>(Math.Max(1, _options.FieldAdmissionQueueCapacity));
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:99-99`*


```csharp
        var command = new FieldAdmissionCommand(sessionId, Guid.NewGuid().ToString("N"), user, FieldAdmissionKind.Join,
            Interlocked.Increment(ref _routeEpoch), Guid.NewGuid().ToString("N"));
        if (!_pending.TryAdd(sessionId, command) || !_commands.TryAdd(command))
        {
            _pending.TryRemove(sessionId, out _);
            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, sessionId,
                new FieldAdmissionWorkResult(sessionId, command.AdmissionId, new FieldJoinResponse(), true)));
        }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:193-200`*


- **99행** 용량은 설정 `FieldAdmissionQueueCapacity`(기본 10,000)이고 워커는 `FieldAdmissionWorkerCount`(기본 2)다.
- **195행** `_pending`에 먼저 올리고 큐에 `TryAdd`한다. `TryAdd`는 **기다리지 않는다.** 가득 찼으면 즉시 `false`다. 이때 `_pending`을 되돌리고 `Unavailable`로 표시한 결과를 내부 패킷으로 되돌려 클라이언트가 곧바로 실패를 받는다. 입장은 "다시 시도해도 되는 요청"이므로 **거절**이 맞는 정책이다.

퇴장은 한 가지가 더 있다. 종료 절차가 "저장이 끝났는가"를 이 숫자 하나로 판정한다.

```csharp
    private bool EnqueueLeave(FieldAdmissionCommand command)
    {
        Interlocked.Increment(ref _pendingLeaves);
        if (_commands.TryAdd(command with { Kind = FieldAdmissionKind.Leave })) return true;
        Interlocked.Decrement(ref _pendingLeaves);
        return false;
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:388-394`*


큐에 넣기 **전에** 세어 두고, 넣지 못하면 즉시 되돌린다. 순서를 바꿔 넣은 뒤에 세면 소비자가 먼저 처리해 음수가 될 수 있다. 호출자는 `false`를 받으면 계정 lease를 직접 반납한다(`DrainAsync`의 `else _tokens.Release(...)`).

이 큐의 10,000은 현실적으로 닿지 않는다. 한 세션이 큐에 올려 둘 수 있는 입장 일감은 `_pending`이 하나로 막고, 세션 수는 2,000이라 한꺼번에 쌓일 수 있는 양은 많아야 연결 수의 몇 배다(산술이며 퇴장 일감을 합쳐도 같은 규모다). 오히려 병목은 **워커 2개**다. 워커가 `HttpClient`의 동기 `Send`로 Field를 부르는 동안 스레드를 붙잡는다. 느린 Field 하나가 워커 둘을 모두 붙잡으면 다른 Field로 가는 입장도 같은 큐에서 기다린다(줄 하나에 여러 도착지가 섞인 head-of-line blocking이다. 10장 10.5절이 이 한계를 표에 적었다). 같은 세션의 `Join`과 `Leave`도 워커가 둘이라 순서가 보장되지 않는다는 점은 10.4.4절이 다룬다. **이 큐는 세션 해시로 나뉜 큐가 아니기 때문이다.**

이 워커 둘이 이 저장소에서 **가장 바깥의 암묵적 배압**이라는 점이 흥미롭다. Gateway 하나가 Field에 동시에 보내는 `join` 요청이 최대 2건이므로, Field는 Gateway 수 × 2건보다 많은 입장 요청을 동시에 받지 못한다(산술). 26.4.2절에서 이 사실이 왜 중요한지 본다.

### 26.3.5 눈에 보이지 않는 큐: Gateway→Field 링크의 송신 잠금

이동 입력은 샤드 스레드의 핸들러에서 Field로 전달된다.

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


- **23행** `ForwardMoveAsync`를 부르고 **기다리지 않는다.** `.Observe(...)`는 예외가 사라지지 않게 하는 도우미일 뿐이다(25장). 핸들러는 샤드 스레드에서 도는 동기 메서드이고, 기다리면 그 샤드의 모든 세션이 멈추기 때문이다.

`ForwardMoveAsync`는 링크의 `SendAsync`를 `await`한다.

```csharp
        public async Task<bool> SendAsync<T>(T message, InternalFieldPacketId id, CancellationToken token) where T : PacketBase
        {
            // 직렬화를 자물쇠 안에서 한다. 버퍼가 하나뿐이라 만드는 동안 남이 끼어들면 안 된다.
            await _sendLock.WaitAsync(token);
            try { await Stream.WriteAsync(_send.Write(message, (ushort)id), token); return true; }
            catch (IOException) { return false; }
            finally { _sendLock.Release(); }
        }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:268-275`*


- **271행** `SemaphoreSlim(1, 1)`의 `WaitAsync`다. 링크(소켓 하나)에 동시에 한 호출만 쓰게 하는 잠금이다. 직렬화 버퍼가 하나뿐이라서 필요하다(270행 주석).
- **272행** `WriteAsync`는 TCP 송신 버퍼가 가득 차면 끝나지 않는다. Field가 소켓을 읽지 못하면 이 호출이 잠금을 쥔 채 멈추고, **뒤따르는 모든 호출이 `WaitAsync`에서 줄을 선다.**

`SemaphoreSlim`의 대기자 줄은 **상한이 없는 큐**다. 코드 어디에도 "큐"라는 이름이 없지만 일감이 쌓이는 곳이고, 쌓인 일감의 비용(상태 기계와 인자)을 메모리가 진다. 이 구조를 모형으로 만들어 재 봤다.

**[실행 확인]** (저장소의 `Link` 클래스는 비공개라 같은 패턴을 흉내 낸 임시 코드다.) 루프백 TCP 한 쌍을 만들고 받는 쪽이 **한 바이트도 읽지 않는 상태**에서 `SemaphoreSlim.WaitAsync` + `NetworkStream.WriteAsync`(64바이트)를 30만 번 호출했다.

```text
300000번 호출을 던지는 데 136ms (호출자는 바로 돌아옴)
1초 뒤 완료 3056건, 대기 중 296944건, 관리 힙 증가 61.2MB
받는 쪽이 읽기 시작한다
모두 완료 300000건, 총 6.6초
```

호출자는 136ms 만에 모두 던지고 돌아왔다. 1초 뒤 실제로 나간 것은 3,056건(소켓 버퍼가 찬 만큼)이고 29만 건 남짓이 줄을 섰으며, 대기자 하나가 약 210바이트를 쥐어 힙이 61MB 늘었다(61.2MB ÷ 296,944 ≈ 216바이트). 받는 쪽이 읽기 시작하자 모두 끝났다. 이 줄은 **생산자에게 아무 신호도 주지 않는다.** 호출자가 기다리지 않으므로 느려지지도 않는다. 진짜 서버에서 이 줄이 얼마나 길어질 수 있는지는 유입을 막는 앞단(26.3.1절의 토큰 버킷, 세션당 초당 40건)이 정한다. 그래도 **누적**은 막지 못한다.

더 불편한 점이 하나 있다(**[도출]**, 실행하지 않았다). 링크에는 5초마다 `LinkPing`을 보내는 루프가 있고 `PongAge`가 10초를 넘으면 링크를 끊는다(`FieldGameConnectionManager.cs:239-249`). 그런데 그 핑도 같은 `SendAsync`를 거쳐 같은 잠금을 기다린다. 잠금이 멈춘 쓰기에 붙잡혀 있으면 핑 루프는 **`PongAge`를 검사하는 줄에 닿지도 못한다.** Field 프로세스가 죽는 경우에는 TCP가 오류를 올려 링크가 끊기지만, **살아 있는데 읽지 않는** Field(예: 일시 정지)는 이 안전망이 잡지 못한다. 상한 있는 채널과 쓰기 전용 루프를 두고 오래된 이동 입력을 버리는 것이 정석이다(26.5절).

### 26.3.6 Field의 명령 큐: `_commands`

링크 수신 루프가 프레임을 읽어 `QueueMove`를 부른다. `QueueMove`와 `OnLoopAsync`의 구조는 12장(12.3.3절)과 13장(13.5.1절)이 다뤘다. 여기서는 **가득 찼을 때**에만 집중한다. 상한은 상수 세 개로 정의돼 있다.

```csharp
    // 루프가 50ms마다 큐를 비우므로 이보다 쌓였다면 이미 감당하지 못하는 상태다. 더 받지 않고 거절한다.
    private const int MaxPendingCommands = 8192;
    // 세션마다 상한이 따로 있으므로(FieldOptions.MaxPendingAoiPacketsPerSession) 이 값은 전체 안전망이다.
    private const int MaxPendingPublicPackets = 16384;
    private const int MaxPendingTransferRequests = 256;
```
*`FieldServer/World/FieldRuntime.cs:17-21`*


`QueueMove`는 가득 차면 이동 입력을 **소리 없이 버린다**(123행: `if (_commands.Count >= MaxPendingCommands) { ReportRejected("command"); return; }`).

> 이동 입력은 호출자(수신 루프)에게 돌려줄 답이 없다. 그리고 최신 입력이 다음에 또 오므로 한 건을 잃어도 치명적이지 않다. "답이 필요 없고 최신이 중요하다"는 질문 2에 해당해 폐기가 맞는 선택이다. 다만 `ReportRejected`가 센다는 점이 **필수**다.

답이 필요한 요청(`OnLoopAsync`)은 같은 한도에서 다르게 반응한다.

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


- **1411~1416행** 가득 차면 **예외**로 알린다. 호출자가 답을 기다리는 중이므로 조용히 버리면 영원히 기다리게 된다. 질문 1(다시 시도할 수 있는가)에 해당해 거절이 맞다.
- **1407행 주석** 내부 콜백(저장 완료 등)은 이 함수를 거치지 않고 `_commands.Enqueue`를 직접 부르므로 **상한과 무관하게 항상 처리된다.** 외부 요청 폭주가 내부 완료 처리를 막지 못하게 한 비대칭이다. 거절되면 "저장 중" 표시가 영영 풀리지 않는 캐릭터가 생기기 때문이다. `PacketDispatcher`의 내부 패킷 면제와 같은 원칙이다.

루프는 큐를 이렇게 비운다(틱 시작 부분).

```csharp
        _metrics.RecordCharacters(_world.Players.Count);

        var processedCommands = 0;
        while (_commands.TryDequeue(out var command)) { RunCommand(command); processedCommands++; }
```
*`FieldServer/World/FieldRuntime.cs:1321-1325`*


- **1322행** (고쳐짐) 접속자 수만 지표 객체에 밀어 넣는다. 처음에는 여기서 큐 깊이를 **비우기 전에** 함께 밀어 넣었다("비우고 나서 읽으면 항상 0이다"라는 주석의 논리). 이 방식은 루프가 멈추면 값이 낡아서(아래 26.3.13절) 지금은 읽는 순간 큐를 센다.
- **1325행** 큐가 빌 때까지 꺼낸다. 틱 하나가 처리하는 명령 수에는 **상한도 시간 제한도 없다**(12.7절). 8,192라는 큐 상한이 간접적인 상한 노릇을 한다. 가득 찬 큐를 비우는 틱 하나는 8,192개의 `Action`을 모두 실행한다. 명령 하나가 가벼우면 괜찮지만 무거운 명령이 섞여 있으면 틱이 50ms 예산을 한참 넘긴다.

**[실행 확인]** `FieldRuntime`을 루프 없이(`StartAsync` 없이) 조립하고 `QueueMove`를 8,300번 호출했다. 이어서 같은 상태에서 `TakeOutboundAsync`를 불렀고, `RunTick`을 직접 두 번 돌렸다.

```text
RejectedQueueItems = 108                      (8,300 - 8,192 = 108)
큐 깊이 지표(루프가 아직 한 번도 돌지 않았다)
  field.queue.depth{queue=command} = 0        <- 큐에는 8,192개가 있는데도 0
거절 카운터
  field.queue.rejected{queue=command} = 108
같은 상태에서 TakeOutboundAsync
  예외: InvalidOperationException: Field command queue is full.
RunTick 1회 = 3.78ms                          (명령 8,192개, 내용은 월드에 없는 세션이라 바로 return)
첫 틱 뒤 field.queue.depth{queue=command} = 8192   (비우기 전에 읽은 값이 남는다)
두 번째 틱 뒤 field.queue.depth{queue=command} = 0
```

- 상한은 코드대로 동작한다. 108건이 거절됐고 거절 카운터가 108이다.
- **깊이 게이지는 루프가 밀어 넣는 값이라, 루프가 돌지 않으면 실제와 다르다.** 큐에 8,192개가 쌓여 있는데 게이지는 0이었다. 루프가 멈춘 것이 문제의 원인일 때 이 게이지는 오히려 "정상"을 가리킨다. 그래서 큐 깊이는 **틱 지연**과 헬스체크(마지막 틱이 얼마나 늙었나)와 함께 봐야 한다(26.3.13절).
- `OnLoopAsync`를 쓰는 요청(`TakeOutboundAsync`)은 가득 찬 큐에서 예외를 받았다. 이 사실이 26.4.4절의 중요한 결과로 이어진다.
- 한 번의 거절마다 **경고 로그 한 줄**이 남는다(`ReportRejected`, 1058~1062행). (이 실험은 `NullLogger`를 써서 로그가 쓰이지 않았지만 실제 서버라면 108줄이 남는다.) 초당 수만 건이 거절되는 폭주 상황에서는 이 로그 자체가 또 하나의 부하가 된다. 상용이라면 로그를 표본으로 줄인다(26.5절).

`ConcurrentQueue.Count` 자체의 성질도 짚어 둔다. 이 저장소는 모든 상한 검사를 `Count`로 한다.

```csharp
        if (_commands.Count >= MaxPendingCommands) { ReportRejected("command"); return; }
```
*`FieldServer/World/FieldRuntime.cs:123-123`*


**[실행 확인]** 8,192개가 든 `ConcurrentQueue`에서 `Count`를 100만 번 읽는 데 45ms(회당 약 45ns)가 걸렸다. 빈 큐는 7ms다. `Count`는 O(1)이 아니라 내부 구간을 훑는 연산이라 큐가 깊을수록 조금 비싸지만, 이 크기에서는 문제될 수준이 아니다. 문제는 속도가 아니라 **정확성**이다. `Count`를 읽고 `Enqueue`하는 사이에 다른 스레드가 끼어들 수 있다(26.4.6절).

---

### 26.3.7 나가는 큐: `_publicPackets`와 세션별 24

지금까지는 들어오는 길이었다. 게임 루프가 만든 시야 패킷과 응답 패킷은 반대로 `_publicPackets`에 쌓였다가 링크가 가져간다. 소비자는 게임 루프가 아니라 Gateway 링크의 송신 루프다. 이 큐에는 상한이 **두 겹**이다.

```csharp
    private void QueuePublic<T>(PlayerState player, T message, PacketId packetId) where T : PacketBase
    {
        if (_publicPackets.Count >= MaxPendingPublicPackets) { ReportRejected("public packet"); return; }
```
*`FieldServer/World/FieldRuntime.cs:1479-1481`*


```csharp
        _pendingBySession[player.Admission.AdmissionId] = _pendingBySession.GetValueOrDefault(player.Admission.AdmissionId) + 1;
        _publicPackets.Enqueue(new RoutedPublicPacket(player.Admission.GatewayInstanceId, player.Admission.SessionId,
            player.Admission.AdmissionId, player.RouteEpoch, buffer, frame.Length, _time.GetTimestamp()));
```
*`FieldServer/World/FieldRuntime.cs:1496-1498`*


- **1481행** 전체 한도 16,384다. 가득 차면 **어떤 패킷이든** 거절한다. 시야 패킷도, 상점·퀘스트·거래의 응답 패킷도 같은 함수(`QueuePublic`)를 지나므로 구별이 없다.
- **1496행** 세션마다 "아직 Gateway가 가져가지 않은 패킷 수"를 센다. 이 수가 두 번째 한도의 근거다.

두 번째 한도(세션별 24)는 시야를 만드는 쪽이 본다.

```csharp
    /// <summary>한 세션이 아직 가져가지 못한 AOI 패킷이 이보다 많으면 이번 주기를 건너뛴다(느린 클라이언트 대응).</summary>
    public int MaxPendingAoiPacketsPerSession { get; set; } = 24;
```
*`FieldServer/FieldOptions.cs:63-64`*


```csharp
    private void PublishVision()
    {
        var cycle = ++_aoiCycle;
        var tick = Interlocked.Read(ref _tick);
        var timestamp = _time.GetTimestamp();
        foreach (var player in _world.Players)
        {
            if (_pendingBySession.GetValueOrDefault(player.Admission.AdmissionId) >= _options.MaxPendingAoiPacketsPerSession)
            {
                // 밀린 세션은 이번 주기를 통째로 건너뛴다. 시야 기억을 갱신하지 않았으므로 다음 주기가
                // 그동안의 차이를 한 번에 담는다 — 오래된 위치 delta가 최신 하나로 합쳐지는 자리가 여기다.
                player.Vision.SkippedCycles++;
                _metrics.AoiCycleSkipped();
                continue;
            }
            player.Vision.SkippedCycles = 0;
            _aoi.Publish(player, cycle, tick, timestamp, this);
        }
    }
```
*`FieldServer/World/FieldRuntime.cs:1424-1442`*


- **1431행** 세션이 24개 이상 밀렸으면 그 세션은 이번 주기를 **통째로 건너뛴다.** 건너뛴 횟수를 세고(`SkippedCycles`, `field.aoi.cycle.skipped`) 다음으로 간다.
- **1433~1434행 주석** 시야 기억(무엇을 이미 보냈는지)을 갱신하지 않으므로 다음 주기가 **그동안의 차이를 한 번에** 담는다. 오래된 위치 delta가 최신 하나로 합쳐지는 자리가 여기다. 이것이 "폐기·건너뜀" 정책이 시야 데이터에 맞는 이유다. 밀린 클라이언트에게 낡은 상태를 하나하나 보내는 대신, 따라올 수 있게 된 순간 최신 상태를 한 번 보낸다.
- 전체 한도(16,384) ÷ 세션 한도(24) ≈ 683이다. Field는 최대 200명(`MaxCharacters`)이라 시야 패킷만으로는 전체 한도에 닿을 수 없다(200 × 24 = 4,800). 전체 한도는 응답 패킷까지 쌓인 극단 상황의 **안전망**이다.

링크가 가져가는 쪽도 정책이 있다.

```csharp
        while (_publicPackets.TryDequeue(out var packet))
        {
            if (packet.GatewayInstanceId == gatewayInstanceId) { result.Add(packet); ReleasePending(packet.AdmissionId); }
            else if (_time.GetElapsedTime(packet.EnqueuedAt, now) <= DeferredItemLifetime) deferred.Add(packet);
            // 버리는 패킷의 버퍼는 여기서 반납한다. 보내는 쪽까지 가지 못하므로 그쪽 반납 경로를 타지 않는다.
            else { dropped++; ReleasePending(packet.AdmissionId); ArrayPool<byte>.Shared.Return(packet.Buffer); }
        }
        foreach (var packet in deferred) _publicPackets.Enqueue(packet);
        ReportDropped("public packet", dropped);
```
*`FieldServer/World/FieldRuntime.cs:1038-1046`*


- **1040행** 주인 Gateway가 가져가면 `ReleasePending`으로 세션의 밀린 수를 줄인다.
- **1041행** 다른 Gateway의 항목은 큐에 도로 넣되(`deferred`), 수명이 `DeferredItemLifetimeMs`(기본 5초)를 넘으면 **버린다**(1043행). 주인 Gateway가 영구히 떠난 항목이 큐를 영원히 순환하지 않게 하는 장치이고, 버리면 `field.queue.dropped`로 센다. 이 수명 검사는 **링크가 `TakeOutboundAsync`를 부를 때에만** 일어난다.

**[실행 확인]** (실제 FieldServer와 DBWorkerServer, 26.7절 실습 2의 환경) Gateway를 띄우지 않았으므로 아무도 이 큐를 가져가지 않는다. 캐릭터 66명을 입장시키고 `/metrics`를 1초마다 읽었다.

```text
 4.6s  field_queue_depth{queue="public packet"} = 507
 5.6s                                              1233
 6.7s                                              1584     field_aoi_cycle_skipped_total = 375
 7.8s                                              1584                                     1101
 8.8s                                              1584                                     1761
 9.9s                                              1584                                     2487
 ...                                               1584  (40초 넘게 그대로)
```

큐가 **1,584에서 멈췄다.** 66명 × 24 = 1,584이고, 세션마다 정확히 24개에서 막혔다는 뜻이다. 막힌 순간부터 시야 갱신 건너뜀이 초당 약 660씩 늘었다(66세션 × 초당 10주기: 시야 주기는 2틱=100ms). 상한이 설계대로 동작했고, 유휴가 아닌 곳에서 `field.aoi.cycle.skipped`가 오르는 것이 "소비가 멈췄다"는 신호라는 것도 확인된다. 앞서 짚은 대로 Gateway가 없으니 수명 5초 검사는 일어나지 않아 큐는 그대로 남았다.

하나 짚어 둘 약점이 있다. **세션별 24는 시야 패킷만 막는다.** `PublishVision`은 세션 한도를 보지만, 상점·퀘스트·보상 같은 응답 패킷은 `QueuePublic`을 직접 부르며 한도를 보지 않는다(1496행은 모든 패킷의 수를 센다. 읽는 곳이 시야 발행 하나뿐이다). 이런 응답은 사람의 조작이 낳으므로 양이 작다. 그러나 가득 찬 전체 한도(1481행)에서는 이런 응답이 **조용히 사라진다**(26.4.3절). 또 한 가지, [16장](../part4-field/ch16-aoi.md)에서 짚은 대로 시야를 만드는 쪽(`Publish`)은 "보냈다" 기억을 **큐에 넣기 전에** 갱신하므로, 이 한도에서 패킷이 버려지면 그 변화는 다시 보내지지 않는다.

### 26.3.8 나가는 길이 들어오는 길을 쓴다: `TakeOutboundAsync`

링크가 이 큐를 비우는 방법이 눈에 띈다.

```csharp
    public Task<FieldOutbound> TakeOutboundAsync(string gatewayInstanceId, CancellationToken token)
        => OnLoopAsync(() => new FieldOutbound(TakeTransfers(gatewayInstanceId), TakePublicPackets(gatewayInstanceId)), token);
```
*`FieldServer/World/FieldRuntime.cs:1012-1013`*


`TakeOutboundAsync`는 `OnLoopAsync`로 전체 가져오기를 **게임 루프 위에서** 실행한다. 큐의 소비가 `_commands`의 한 자리를 쓴다는 뜻이다. 소비자(송신 루프)가 이 길을 부르는 곳은 한 곳이다.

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


- **143~145행** 틱 주기(50ms)마다 `TakeOutboundAsync`를 `await`한다.
- 이 루프에는 지금 **`try`/`catch`가 있다.** `OnLoopAsync`가 `_commands` 포화로 던지는 `InvalidOperationException`("Field command queue is full.", 26.3.6절에서 실행으로 확인)은 경고 로그를 남기고 링크를 닫는다(`linkCancellation.Cancel()`). 고치기 전에는 이 예외를 아무도 잡지 않아 아래 "열린 채 침묵" 경로가 있었다.

이 루프는 링크가 연결될 때 시작된다.

```csharp
                using var snapshotCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var snapshotTask = SendOutboundAsync(session, snapshotCancellation);
                // 송신이 실패하면 같은 토큰으로 수신도 멈춰 링크가 닫힌다 — 핑만 받고 침묵하는 링크로 두지 않는다.
                await ReceiveInputsAsync(session, snapshotCancellation.Token);
                snapshotCancellation.Cancel();
                await IgnoreCancellationAsync(snapshotTask);
```
*`FieldServer/Networking/FieldGameServer.cs:60-65`*


- **61행** 송신 루프를 `snapshotTask`로 시작한다. 이제 취소 토큰이 아니라 `snapshotCancellation` 자체를 넘기므로 송신 루프가 실패하면 직접 취소를 걸 수 있다. **63행**에서 같은 토큰으로 수신 루프를 `await`한다. 송신 루프가 취소를 걸면 수신 루프가 멈춰 링크가 닫힌다.
- **65행** `IgnoreCancellationAsync`는 `OperationCanceledException`만 삼킨다. 송신 루프는 이제 자기 예외를 스스로 잡으므로 여기서 실패한 채 관측되는 일은 없다.

**고치기 전**에 코드에서 도출한 결과는 이렇다(**[도출]**, `_commands`를 8,192로 채우는 일이 한 틱 안에 일어나야 하므로 서버를 띄워 재현하지 못했다. 예외가 던져지는 것까지는 26.3.6절에서 실행으로 확인했다).

```mermaid
sequenceDiagram
  autonumber
  participant G as Gateway
  participant R as Field 수신 루프
  participant S as Field 송신 루프
  participant Q as _commands (가득 참)
  G->>R: 이동 입력, 핑 (계속 도착)
  R-->>G: 핑에는 퐁으로 답한다
  S->>Q: TakeOutboundAsync (OnLoopAsync)
  Q--xS: InvalidOperationException
  Note over S: 고치기 전: catch 없음, 송신 루프 종료
  G->>R: 이동 입력 (계속 도착)
  Note over G,R: 링크는 살아 있다(핑 응답 정상)<br/>그러나 Field는 아무것도 내보내지 않는다
```

고치기 전에는 `_commands`가 한 번이라도 가득 차면 그 링크의 송신 루프가 **영구히 죽었다.** 수신 루프는 그대로 입력을 받고 핑에 퐁으로 답하므로 Gateway는 링크가 건강하다고 본다. 그러나 그 채널의 모든 접속자는 새 시야도 응답도 받지 못한다. 클라이언트에서는 화면이 얼어붙고, 서버 지표에서는 링크 연결(`gateway.field.link`)이 1이다. 나가는 큐를 비우는 일이 들어오는 큐의 한 자리를 쓰는 구조의 결과다. 원인은 두 가지가 겹친 것이었다. (1) 나가는 길이 들어오는 길의 상한을 공유하고, (2) 송신 루프가 예외를 삼키지 않고 죽는다. 저장소는 (2)를 고쳤다. 송신 루프가 예외를 잡아 경고 로그를 남기고 링크를 닫으므로 Gateway가 다시 연결한다. (1)은 그대로다. 나가는 큐를 비우는 일이 여전히 `_commands`의 한 자리를 쓴다. 그래서 포화가 이어지면 링크가 닫혔다 열리기를 되풀이할 수 있지만, 열린 채 침묵하는 상태는 없다. 고친 동작(포화 뒤 링크가 실제로 닫히고 복구되는지)을 확인하는 자동 검사는 만들지 않았고 코드 읽기로 확인했을 뿐이다.

### 26.3.9 DB 레인: `DbOperationProcessor`

Field 안에서 가장 설계가 잘 다듬어진 큐다. Field 루프는 DB 응답을 기다릴 수 없으므로 DBWorker 호출을 이 처리기에 맡긴다. 완료 결과만 호출자에게 돌아온다.

```csharp
    private readonly Channel<Func<CancellationToken, Task>> _admission = Bounded(64);
    private readonly Channel<Func<CancellationToken, Task>> _save = Bounded(256);
    private readonly Channel<Func<CancellationToken, Task>> _content = Bounded(128);
```
*`FieldServer/Infrastructure/DbOperationProcessor.cs:15-17`*


![Field의 DB 레인 구조: 입장 64칸 소비자 1, 저장 256칸 소비자 2, 콘텐츠 128칸 소비자 1](../images/ch26-db-lanes.svg)

레인을 셋으로 나눈 이유는 사건이 알려 준다. 성능 기준선 측정에서 Field 다섯 대가 5초마다 캐릭터 200명분 저장을 한 틱에 몰아 넣자 하나뿐이던 64칸 큐가 순식간에 찼고, **입장 요청까지 같은 큐에서 거절됐다**(1,000명 중 2명 입장 실패, [성능 기준선](../../docs/performance-baseline.md) 9.3절). 급한 입장이 급하지 않은 저장 뒤에 선 것이다. 그래서 큐를 나누고 저장 레인에는 소비자를 둘 두었다. 이 장의 실험은 그 수정이 실제로 동작하는지를 직접 보는 일이기도 하다.

소비자는 `ExecuteAsync`에서 시작한다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _metrics.SetDbQueueDepthProvider(DbQueueDepths);
        var consumers = new List<Task> { ConsumeAsync(_admission.Reader, stoppingToken), ConsumeAsync(_content.Reader, stoppingToken) };
        for (var worker = 0; worker < _options.SaveWorkers; worker++) consumers.Add(ConsumeAsync(_save.Reader, stoppingToken));
        await Task.WhenAll(consumers);
    }
```
*`FieldServer/Infrastructure/DbOperationProcessor.cs:80-86`*


- **83행** 입장 레인 소비자 하나와 콘텐츠 레인 소비자 하나를 시작한다.
- **84행** 저장 레인에는 `SaveWorkers`(기본 2)개를 시작한다. 같은 채널의 `Reader`를 여럿이 나눠 읽는다(`Channel`은 다중 소비자에 안전하다).

일감을 넣는 쪽이 이 장의 핵심이다.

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


- **103행, 107~111행** 추적 문맥(`Activity.Current`)을 큐에 넣기 전에 캡처해 소비자에서 되살린다. 큐가 호출 흐름을 끊기 때문이다(24·25장).
- **104행** `TaskCompletionSource`에 `RunContinuationsAsynchronously`를 준다. 호출자의 `await` 뒤 코드가 소비자 스레드 위에서 이어지는 것을 막는다(`OnLoopAsync`와 같은 이유).
- **105~116행** `TryWrite`가 실패하면 `Overloaded`를 **즉시** 돌려주고 `field.db.queue.rejected{lane}`를 올린다. 기다리지 않는다.
- **117행** 성공하면 `WaitAsync(token)`으로 결과를 기다린다.

채널은 이렇게 만든다.

```csharp
    private static Channel<Func<CancellationToken, Task>> Bounded(int capacity)
        => Channel.CreateBounded<Func<CancellationToken, Task>>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait });
```
*`FieldServer/Infrastructure/DbOperationProcessor.cs:137-138`*


여기에 이 장에서 가장 중요한 줄 하나가 있다. `FullMode`는 `Wait`인데 일감은 `TryWrite`로 넣는다. **`Wait` 모드의 `TryWrite`는 가득 차면 기다리지 않고 `false`를 돌려준다.** 모드 이름에 속지 말아야 한다. `WriteAsync`로 넣었다면 기다렸을 것이다. 이 조합이 "거절"의 정확한 구현이다. 같은 `Channel`로 "폐기"를 구현한 게임 로그(26.3.11절)와 대비해서 보라.

소비자는 이렇게 일을 한다.

```csharp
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
*`FieldServer/Infrastructure/DbOperationProcessor.cs:89-97`*


- **91행** `ReadAllAsync`로 꺼낼 때마다 일감 하나를 `await operation(token)`한다. **한 소비자는 한 번에 하나**만 DBWorker와 왕복한다. 소비자가 하나인 레인은 DB 왕복이 곧 처리 시간이다.
- **93~95행** 일감 하나의 예외는 삼켜 로그만 남기고 다음 일감으로 간다. 주석대로 호출자에게는 `EnqueueAsync`가 `TaskCompletionSource`로 예외를 돌려주므로 호출자는 안다. 소비자가 죽으면 레인 전체가 멈추므로 소비자는 죽지 않게 한다(종료 취소만 다시 던진다).
- 일감 안의 `_client.XxxAsync(..., token)`은 **서비스 종료 토큰**으로 부른다(`EnqueueAsync`의 `stop` 인자). 호출자의 토큰이 아니다. 이 사실이 아래 실험에서 중요하다.

DBWorker로 가는 HTTP 클라이언트의 시한은 3초다.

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


**[실행 확인]** 저장소의 `DbOperationProcessor`를 임시 프로젝트에서 직접 만들고, DBWorker 응답을 **무한정 붙잡는** 가짜 HTTP 핸들러를 달았다(실험 B). 소비자를 띄우기 **전에** 세 레인을 가득 채운 뒤 넘치는 요청을 넣었고, 이어서 소비자를 띄웠다.

```text
== 1. 소비자를 띄우기 전에 레인을 가득 채운다
넘친 요청 3건 응답: admission=Overloaded save=Overloaded content=Overloaded, 걸린 시간 2.92ms
거절 카운터
  field.db.queue.rejected{lane=Admission} = 1
  field.db.queue.rejected{lane=Content} = 1
  field.db.queue.rejected{lane=Save} = 1
== 2. 소비자를 띄운다. DBWorker 응답은 붙잡아 둔다
DBWorker로 실제 나간 요청 수(동시) = 4  (admission 1 + content 1 + save 2 = 4 기대)
깊이: Admission = 63, Content = 127, Save = 254
```

- 레인이 가득 차면 다음 요청은 **2.92ms 만에 세 건 모두 `Overloaded`**로 돌아왔다(기다림 없음). 거절 카운터가 레인별로 하나씩 올랐다.
- 소비자를 띄우면 동시에 나가는 요청이 정확히 4건이다(소비자 1+2+1). 깊이는 63·254·127이다. 소비자가 각자 한 건씩 꺼내 DBWorker 응답을 기다리는 중이라 64·256·128에서 하나(저장은 둘)씩 빠졌다. **소비자 수가 곧 동시성이다.** DBWorker 응답이 느려지면 레인이 줄지 않는다.

가장 중요한 세 번째 실험이다. 레인의 일감을 **호출자의 취소 토큰**으로 취소했을 때 큐에 선 일감은 어떻게 되는가.

```text
== 3. 호출자가 취소해도 큐에 선 일감은 실행되는가
취소가 호출자에게 보인 Task 수 = 448 (호출자는 기다리기를 그만두었다)
취소 직후 DBWorker 호출 수 = 4, 붙잡은 응답을 풀고 2.5초 뒤 = 448
깊이: Admission = 0, Content = 0, Save = 0
```

호출자 448명(64+256+128)이 모두 취소하고 포기했다. 그런데 DBWorker 호출은 4건에서 **448건으로 늘었다.** 호출자가 포기한 일감을 소비자가 하나도 빼지 않고 전부 실행했다. `WaitAsync(token)`은 **기다리기를 그만두게 할 뿐 큐에 선 일감을 취소하지 않는다**(`OnLoopAsync`와 같은 성질, 13.5절). 일감이 `stop`(서비스 종료 토큰)으로 호출되기 때문이다.

이것이 의미하는 바는 두 가지다. 첫째, 호출자가 시간 초과로 포기해도 DBWorker는 그 일을 **나중에라도 한다.** 입장이라면 writer lease를 잡고 응답은 이미 사라진 입장이 생긴다. [10장](../part3-entry/ch10-gateway-field-entry.md)이 이 "응답은 사라졌지만 등록은 남은" 입장을 lease 만료로 정리한다고 한 이유가 이것이다. 둘째, 이미 포기한 요청을 계속 처리하는 것은 **헛수고**다. 과부하일 때 정체를 더 오래 끈다. 상용에서는 큐에서 꺼낼 때 호출자가 이미 포기했는지(토큰 취소) 확인해 건너뛰는 편이 낫다. 그렇게 하면 한 가지 고려가 더 따른다. 호출자가 포기했다는 사실이 DBWorker의 멱등성 판단과 충돌하지 않는지 확인해야 한다([28장](ch28-transaction-idempotency.md)).

**소비자가 막혔을 때 얼마나 기다리는가.** 소비자 하나가 DBWorker 응답을 기다리다 3초 시한(`HttpClient.Timeout`)으로 실패하면 다음 일감으로 간다. 레인의 맨 끝 일감은 앞의 모든 일감이 시한까지 끝난 뒤에야 순서가 온다. 소비자가 하나인 입장 레인은 최악 64 × 3 = **192초**, 콘텐츠 레인은 128 × 3 = **384초**(약 6.4분)다(산술이다. 26.4.1절에서 소비자가 하나 막힌 상태의 실측 감소 속도로 확인한다). **큐에서 기다리는 시간에는 시한이 없다.** HTTP 시한은 DBWorker 왕복 구간만 지킨다. 이 약점은 19장도 짚었다.

입장에서 `Overloaded`가 어떻게 전달되는지도 본다.

```csharp
        var acquired = await _dbWorker.AcquireAsync(request, owner, token);
        if (acquired.Result != 0 || acquired.Data is null) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
```
*`FieldServer/World/FieldRuntime.cs:92-93`*


레인이 가득 차 `Overloaded`(`CharacterServiceResult.Overloaded`)가 돌아와도 `JoinAsync`는 **무엇이든 0이 아니면 `InvalidRequest`**로 바꿔 답한다. 과부하라는 원인이 Gateway와 클라이언트까지 닿지 못하고 "요청이 잘못됐다"가 된다. 클라이언트는 입장 거절 화면만 보게 되고, 운영자는 로그에서 이유를 가려낼 수 없다(26.4.3절).

### 26.3.10 DBWorker의 입구: `DbRequestLimiter`

Field의 레인 뒤에는 DBWorker가 서 있고, DBWorker도 자기 입구에 제한기를 둔다.

```csharp
namespace DBWorkerServer;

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
```
*`DBWorkerServer/DbRequestLimiter.cs:1-17`*


- **5행** `SemaphoreSlim(capacity, capacity)`다. 동시에 처리할 수 있는 요청 수가 `capacity`다.
- **9행** `Wait(0)`은 **기다리지 않는다.** 자리가 없으면 곧바로 `false`다. 대기열이 아니라 **문지기**다. 큐가 아니므로 "쌓이는" 일이 없고, 막힌 요청은 그 자리에서 거절된다.

미들웨어가 이것을 쓴다.

```csharp
        var limiter = context.RequestServices.GetRequiredService<DbRequestLimiter>();
        if (!limiter.TryEnter(out var lease))
        {
            metrics.LimiterRejected();
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { result = (int)CharacterServiceResult.Overloaded });
            return;
        }
```
*`DBWorkerServer/Program.cs:126-133`*


자리가 없으면 `dbworker.limiter.rejected`를 올리고 **HTTP 503**과 `Overloaded`를 돌려준다. 호출자(Field의 `DbWorkerClient`)는 이것을 실패로 받는다. 값은 SQLite일 때 8, 그 밖(MySQL)에서 64다(`DBWorkerServer/Program.cs:47`). 이 값은 Field의 소비자 수와 짝이다. Field 하나가 DBWorker에 동시에 거는 요청은 소비자 합계 4건이므로(`SaveWorkers`의 주석도 "DBWorker의 전역 리미터보다 크게 키우지 않는다"고 말한다), Field 수가 늘면 상한이 곧 차이로 나타난다. 성능 기준선 측정에서는 이 제한기가 **한 번도 닿지 않았다**(Field 쪽 레인이 먼저 막았기 때문이다). 바깥의 상한이 안쪽의 상한보다 먼저 닿는 구조다.

한 가지 더 있다. 개발용 SQLite에서는 쓰기를 한 줄로 세우는 `SemaphoreSlim`이 따로 있다(`SharedPersistence/DatabaseWriteGate.cs`).

```csharp
    private static readonly SemaphoreSlim SqliteGate = new(1, 1);
```
*`SharedPersistence/DatabaseWriteGate.cs:5-5`*


이 줄의 대기자는 상한이 없지만, 그 앞에 `DbRequestLimiter`의 8칸이 서 있어 **대기자 수가 8을 넘을 수 없다.** 큐 하나의 상한을 그 앞단의 제한기가 대신 지켜 주는 또 하나의 예다.

### 26.3.11 버리는 것이 정책인 큐와 `DropWrite`의 함정

게임 로그는 "로그 한 줄을 지키자고 전투를 멈출 수는 없다"는 판단 아래 **가득 차면 버리는** 정책을 택했다. 이 판단은 옳다. 문제는 구현이다.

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


- **32행** `FullMode = DropWrite`다. 가득 차면 **새로 쓰는 항목을 버린다.**
- **53~55행** `TryWrite`가 `true`면 `accepted`를 올리고, `false`면 `dropped`를 올리고 `false`를 돌려준다. 코드의 의도는 분명하다. "넘쳐서 버리면 `false`고 `dropped`가 오른다."

여기서 그 의도가 틀린다. 26.2.6절에서 말한 대로 **`DropWrite` 모드의 `TryWrite`는 가득 차도 `true`를 돌려준다**(항목은 버리고 "받아들였다"고 말한다). 그러면 53행이 늘 참이고, 54행은 큐가 넘쳐도 영영 실행되지 않는다. 같은 패턴이 Gateway·Field의 `GameLogClient`에도 있다.

```csharp
    private readonly Channel<GameEventRecord> _queue = Channel.CreateBounded<GameEventRecord>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
```
*`SharedObservability/GameLogClient.cs:34-35`*


```csharp
    public void Enqueue(GameEventRecord record)
    {
        if (!_queue.Writer.TryWrite(record)) Interlocked.Increment(ref _dropped);
    }
```
*`SharedObservability/GameLogClient.cs:56-59`*


**[실행 확인]** `Channel`의 기본 동작부터 확인했다(용량 4, `TryWrite` 10번).

```text
FullMode=Wait       TryWrite가 true를 돌려준 횟수=4,  실제로 남은 항목=4 [0,1,2,3]
FullMode=DropWrite  TryWrite가 true를 돌려준 횟수=10, 실제로 남은 항목=4 [0,1,2,3]
FullMode=DropOldest TryWrite가 true를 돌려준 횟수=10, 실제로 남은 항목=4 [6,7,8,9]
```

`DropWrite`는 열 번 모두 `true`를 돌려주고 항목은 네 개만 남았다. 이어 저장소의 실제 클래스로 확인했다.

```text
== 저장소의 GameLogClient(큐 4096, DropWrite)에 10,000건을 한꺼번에 넣는다
  넣은 직후 Dropped 속성 = 0
  DBWorker 쪽에 실제로 도착한 줄 수 = 4096 (넣은 10,000건 중)
  Dropped 속성 = 0
== DBWorker의 GameLogWriter(큐 8192, DropWrite)에 20,000건을 넣는다 (소비자 없음)
  Enqueue가 true를 돌려준 횟수 = 20000
  gamelog.events.accepted = 20000     (gamelog.events.dropped는 오르지 않아 지표에 나타나지도 않는다)
```

`GameLogClient`는 10,000건을 넣었는데 4,096건만 도착했고 **`Dropped`는 0이다.** 5,904건이 소리 없이 사라졌고 세어지지도 않았다. `GameLogWriter`는 20,000건을 넣어 8,192건만 남아야 하는데(소비자가 없으므로) `accepted`가 20,000이다. 문서([게임 로그](../../docs/operations-runbook.md#game-log) 3절, [관측](../../docs/operations-runbook.md#observability))가 "dropped가 0이 아니면 적재가 밀리는 것이고 이 계기가 유일한 신호"라고 한 약속은 **큐가 넘치는 경우에는 지켜지지 않는다.** `dropped`가 오르는 유일한 경우는 배치 INSERT가 실패했을 때(`GameLogWriter.cs:90`)뿐이다. 관측 문서 스스로 "드롭 지표를 실제로 올려 보지 않았다"(451행)고 적은 바로 그 부분이다. 이 장에서 처음으로 올려 보았고 오르지 않았다.

**[고쳐짐]** 아래 (1)을 골랐다. `GameLogWriter`와 `GameLogClient` 모두 `FullMode.Wait`로 바꿔 가득 찬 큐에서 `TryWrite`가 `false`를 돌려주게 했고, 그 수를 `gamelog.events.dropped`·`gamelog.client.dropped`로 센다. 시험은 `GameLogQueueTests`다(8,192+10줄을 넣으면 8,192만 받아들여지고, 클라이언트는 4,096+10줄에서 `Dropped`=10). 이 절의 실행 결과(5,904건 소실·`Dropped`=0)는 고치기 전의 값이다.

고치는 방법은 세 가지다. (1) `DbOperationProcessor`처럼 `FullMode.Wait`로 만들고 `TryWrite`가 `false`일 때 센다. 가득 차면 거절한다는 뜻이고, 로그에서는 새 줄을 버리는 것과 같다. (2) `DropWrite`를 유지하되 넣기 전에 `Reader.Count`(경계) 또는 `Writer`의 가득 참을 따로 확인한다. (3) `DropOldest`로 바꿔 오래된 로그를 버린다(최신이 더 가치 있는 로그라면). 어느 쪽이든 **`FullMode`와 `TryWrite`의 조합을 정책의 이름과 함께 시험하는 단위 테스트**가 있었다면 막았을 결함이다. 이 저장소에는 없다. 책은 코드를 고치지 않으므로 약점으로 기록한다(26.6.3절).

### 26.3.12 큐 없이 배압을 받는 곳, 그리고 불변식으로 상한이 지켜지는 작은 큐

**NPCServer**에는 큐가 없다. 맵마다 100ms `PeriodicTimer` 루프가 있고, 저장이 필요하면 루프 안에서 직접 `await`한다.

```csharp
        while (await timer.WaitForNextTickAsync(token))
        {
            // 밀린 정도는 "직전 시작부터 이번 시작까지 - 주기"로 잰다. 음수는 밀린 것이 아니므로 0으로 본다.
            var start = time.GetTimestamp();
            var delay = previousStart == 0 ? TimeSpan.Zero : time.GetElapsedTime(previousStart, start) - LoopPeriod;
            previousStart = start;
            metrics.LoopDelay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero);

            foreach (var npc in npcs) npc.Tick();
            if (time.GetUtcNow() < nextSave) continue;
```
*`NPCServer/Simulation/NpcLoop.cs:116-125`*


일감이 쌓이는 곳이 없으므로 배압은 **루프 지연**으로 나타난다. 저장이 오래 걸리면 다음 틱이 늦게 시작하고(`PeriodicTimer`는 밀린 틱을 합친다, 12장 12.4.2절), 그 정도를 `metrics.LoopDelay`가 잰다. "큐가 필요 없는 구조"이지만 대가는 분명하다. 저장이 느려지면 **NPC 순찰 자체가 늦어진다**(저장과 시뮬레이션이 같은 루프다). 그래서 배압 신호가 곧 서비스 품질 저하다.

`AnomalyWatch`의 작은 큐 둘은 상한이 **불변식**으로 지켜진다.

```csharp
    private readonly Queue<long> _kills = new();
    private readonly HashSet<string> _raised = [];
    private readonly Queue<string> _pending = new();
```
*`FieldServer/World/AnomalyWatch.cs:37-39`*


`_pending`에 신호를 넣기 전에 `HashSet`인 `_raised`로 한 번만 넣게 하므로(`Raise`) 큐에는 신호 종류 수(셋)를 넘게 들어갈 수 없다. `_kills`는 1시간 창 밖의 것을 꺼내므로 시간당 처치 수가 상한이다. 큐 상한이 없어도 안전한 구조의 좋은 예다. 26.3.3절의 `RedisProcessor`와 같은 방법이지만 이쪽은 **상한을 보증하는 불변식이 같은 클래스 안에** 있어서 깨질 위험이 훨씬 작다.

**LoginServer**는 큐 대신 ASP.NET의 속도 제한기를 쓴다.

```csharp
    builder.Services.AddRateLimiter(limiter =>
    {
        limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        limiter.AddPolicy(RateLimitPolicies.Auth, context => RateLimitPartition.GetFixedWindowLimiter(
            ClientKey(context), _ => new FixedWindowRateLimiterOptions { PermitLimit = authPermitPerMinute, Window = TimeSpan.FromMinutes(1) }));
        limiter.AddPolicy(RateLimitPolicies.QueueStream, context => RateLimitPartition.GetConcurrencyLimiter(
            ClientKey(context), _ => new ConcurrencyLimiterOptions { PermitLimit = queueStreamsPerIp, QueueLimit = 0 }));
        limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(ClientKey(context),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = globalPermitPerMinute, Window = TimeSpan.FromMinutes(1) }));
    });
```
*`LoginServer/Program.cs:152-162`*


- 인증 엔드포인트는 클라이언트(IP)별 **고정 창** 분당 30건, 전체는 분당 600건이다(둘 다 설정으로 바꿀 수 있고 부하 시험 때는 로컬 스크립트가 올린다).
- 접속 대기열 SSE는 IP별 **동시 연결 수**를 3으로 제한하고 `QueueLimit = 0`이다. 자리가 없으면 기다리지 않고 429다. 제한기에 대기열이 있으면 연결 수 제한이 대기열로 바뀌므로 0으로 두는 것이 맞다.
- 거절 상태 코드는 429(`RejectionStatusCode`)다. 게임 서버의 거절이 `Overloaded`·503으로 갈리는 것과 같은 일을 HTTP 규약에 맞게 한다.

접속 대기열(정원이 찼을 때 줄 세우는 기능)은 큐라기보다 **상한을 넘는 요청을 정중히 보류하는 제품 기능**이다. 서버 안의 배압 장치가 아니라 사용자가 보는 흐름이라 [11장](../part3-entry/ch11-session-lifecycle.md)에서 다뤘다.

### 26.3.13 지표로 큐를 보는 법

큐 이름과 지표 이름을 한 표에 모았다. Prometheus 이름은 `.`을 `_`로 바꾸고 단위 접미사를 붙인 것이다([관측](../../docs/operations-runbook.md#observability) 4절 "계기 목록").

| 무엇을 보고 싶나 | 지표 | 종류 | 정상값 |
| --- | --- | --- | --- |
| Field 명령 큐 깊이 | `field.queue.depth{queue="command"}` | 게이지(루프가 갱신) | 0~수 개 |
| Field 나가는 큐 깊이 | `field.queue.depth{queue="public packet"}` | 게이지(루프가 갱신) | 링크가 연결돼 있으면 낮음 |
| 상한을 넘어 거절한 수 | `field.queue.rejected{queue=...}` | 카운터 | 0 (라벨: `command`, `public packet`, `transfer request`) |
| 수명이 지나 버린 수 | `field.queue.dropped{queue=...}` | 카운터 | 0 (Gateway가 사라졌다는 뜻) |
| 느린 세션의 시야 건너뜀 | `field.aoi.cycle.skipped` | 카운터 | 0 |
| DB 레인 깊이·거절 | `field.db.queue.depth{lane}`, `field.db.queue.rejected{lane}` | 게이지·카운터 | 0 |
| Gateway 샤드 큐 깊이 | `gateway.queue.depth{shard}` | 게이지(값을 가진 쪽이 계기를 등록) | 낮음 |
| 속도 제한으로 버린 수 | `gateway.rate.limited{kind}` | 카운터 | 정상 클라이언트라면 0 |
| 보낼 곳을 못 찾아 버린 수 | `gateway.forward.dropped` | 카운터 | 0 |
| DBWorker 입구에서 거절한 수 | `dbworker.limiter.rejected` | 카운터 | 0 |
| 게임 로그 적재 | `gamelog.events.accepted/dropped`, `gamelog.client.dropped` | 카운터 | 0 (26.3.11절의 결함은 고쳤다) |

지표에는 알아 둘 함정이 넷 있다.

**첫째, 게이지는 누가 갱신하는가.** **[고쳐짐]** `field.queue.depth`는 처음에 루프가 매 틱 밀어 넣는 값이었다(`RecordWorldState(characters, commandQueueDepth, publicPacketQueueDepth)`가 세 값을 `Volatile.Write`로 기록). 지금은 지표를 읽는 순간 큐의 `Count`를 직접 읽는다.

```csharp
    public void ObserveLoop(Func<int> commands, Func<int> publicPackets, Func<int> transferRequests, Func<TimeSpan?> sinceLastTick)
    {
        _meter.CreateObservableGauge("field.queue.depth", () => new[]
        {
            new Measurement<int>(commands(), new TagList { { "queue", "command" } }),
            new Measurement<int>(publicPackets(), new TagList { { "queue", "public packet" } }),
            new Measurement<int>(transferRequests(), new TagList { { "queue", "transfer request" } }),
        }, "{item}", "큐에 쌓여 있는 항목 수. 읽는 순간의 값이라 게임 루프가 멈춰도 낡지 않는다.");
        _meter.CreateObservableGauge("field.tick.age", () => sinceLastTick()?.TotalSeconds ?? 0, "s",
            "마지막 틱이 시작된 뒤로 지난 시간. 정상이면 틱 주기(0.05) 안팎이고, 루프가 멈추면 계속 오른다.");
    }
```
*`FieldServer/Infrastructure/FieldMetrics.cs`의 `ObserveLoop`*

`ConcurrentQueue.Count`는 스레드 안전하므로 수집 스레드가 직접 세어도 월드(딕셔너리)를 들여다보는 일이 없다. 접속자 수(`field.characters`)만 루프가 `RecordCharacters`로 밀어 넣는다. `FieldRuntime.ExecuteAsync`가 루프를 시작하기 직전에 `ObserveLoop`를 등록한다. 마지막 틱의 나이를 `field.tick.age`로 직접 내보내므로, 루프가 멈추면 이 값이 계속 오르고 알림(`FieldLoopStalled`, `tools/observability/alerts.yml`)이 건다. 아래 문단은 고치기 전의 거동이다.


계기(`ObservableGauge`)를 읽는 스레드가 월드를 들여다보지 않게 하려는 의도다(주석이 말한다). 그러나 26.3.6절의 실행이 보인 대로 **루프가 멈추면 이 값은 낡는다.** 큐가 가득 찬 채 루프가 죽었다면 마지막으로 읽은 값(0일 수도 있다)이 남는다. 그래서 큐 깊이는 `field.tick.delay`와 헬스체크의 마지막 틱 나이(`_lastTickAt`)와 짝으로 본다. `gateway.queue.depth`와 `field.db.queue.depth`는 반대로 읽는 순간 큐의 `Count`를 직접 읽는 방식이라 이 문제가 없다.

**둘째, 카운터는 첫 증가 전에는 나타나지 않는다.** 12장에서 본 대로 한 번도 오르지 않은 카운터는 `/metrics`에 없다. 경보를 "값이 0"이 아니라 "`rate()`가 0보다 크다"로 걸어야 한다. 실험 B·C에서도 거절이 일어나기 전에는 카운터가 보이지 않았다.

**셋째, 지표가 없는 큐가 많다.** **[고쳐짐]** 아래는 고치기 전의 상태이고, 지금은 `RedisProcessor`·`FieldAdmissionProcessor`·`_transferRequests`에 깊이(와 거절)를, 링크 송신 잠금에 대기자 수를 단다(표 3·4·5·8번). 링크 송신 잠금의 상한이 없다는 점은 그대로다. 고치기 전: 표의 15곳 중 깊이를 보여 주는 곳은 6·7·9번과 Gateway 샤드(2번)뿐이다. `_transferRequests`(8번)는 거절·폐기 카운터는 있으나 깊이 게이지가 없고, `RedisProcessor`(3번), `FieldAdmissionProcessor`(4번), 링크 송신 잠금(5번)은 깊이도 거절도 보이지 않는다. 가장 위험한 5번이 가장 보이지 않는다.

**넷째, 지표 문서가 코드보다 뒤처져 있다.** [관측](../../docs/operations-runbook.md#observability)의 Field 표에는 `field_db_queue_rejected_total`의 라벨이 `—`로 적혀 있지만 코드는 `lane`을 단다. `field_db_queue_depth`, `field_aoi_cycle_skipped_total`, `field_save_failed_total`은 그 표에 없다(26.6.2절).

---

## 26.4 실패했을 때 일어나는 일

정상일 때의 큐는 아무것도 하지 않는 것처럼 보인다. 큐의 품질은 **밀릴 때** 갈린다. 이 절은 세 가지 실패(소비자가 막힘, 생산자가 폭주, 응답이 유실됨)를 실행 결과로 따라간다. 먼저 실험 환경을 밝힌다.

> **실험 환경 (실제 서버)**: 저장소의 `FieldServer`와 `DBWorkerServer`를 Debug 빌드 그대로 실제 프로세스로 띄웠다. DB는 `Initialize-Development.ps1`이 만든 개발용 SQLite, Redis는 WSL에 포트 6390으로 띄웠다(서비스 등록소용). **Gateway는 띄우지 않았다.** Field의 `/internal/field/join`을 직접 HTTP로 불러 캐릭터를 입장시키고, 입장 갱신(`/internal/field/renew`)은 4초마다 직접 보냈다. 지표는 Field의 `/metrics`를 1초마다 읽었다. DBWorker는 프로세스를 `NtSuspendProcess`로 **일시 정지**해 "연결은 받지만 응답하지 않는" 상태를 만들었다. 같은 실험을 두 번 돌렸고(첫 번째는 입장 65/거절 15, 두 번째는 66/14) 아래 값은 두 번째의 것이다.

### 26.4.1 소비자가 막혔다: DBWorker 정체

DBWorker가 느려지거나 멈추면 Field의 DB 레인 소비자가 막힌다. 레인은 차오르고, 게임 루프는 어떻게 되는가. 실험 순서는 이렇다. (A) DBWorker가 정상일 때 캐릭터 66명을 입장시킨다. (B) DBWorker를 14초 동안 정지한다. (C) 다시 푼다. (D) 정지시킨 채로 다른 캐릭터 80명의 입장을 동시에 요청한다.

![DBWorker가 멈췄을 때 레인 깊이와 틱 지연의 실측 시계열](../images/ch26-stall-timeline.svg)

| 시각 | 단계 | Save 레인 깊이 | Admission 레인 깊이 | 틱 지연 평균 |
| ---: | --- | ---: | ---: | ---: |
| 3.9초 | 입장 전(유휴) | 0 | 0 | 2.41ms |
| 7.8초 | B 시작: DBWorker 정지 | 0 | 0 | 2.27ms |
| 8.8초 | | 12 | 0 | 2.21ms |
| 9.9초 | | 26 | 0 | 2.25ms |
| 11.0초 | | 37 | 0 | 2.19ms |
| 12.1초 | | 54 | 0 | 2.21ms |
| 13.1초 | | **64** | 0 | 2.24ms |
| 14~22초 | 정체 지속 | 60~64 | 0 | 2.2~2.3ms |
| 23.9초 | C: DBWorker 재개 후 1초 | **0** | 0 | 2.26ms |
| 32.2초 | D: 정지 + 입장 80건 | 12 | **64** | 2.23ms |
| 36.5초 | | 64 | 63 | 2.23ms |
| 41.8초 | | 64 | 61 | 2.23ms |
| 44.0초 | D 종료: 재개 후 | 0 | 0 | 2.22ms |

**[실행 확인]** 읽을 것이 다섯 가지다.

1. **게임 루프는 영향을 받지 않았다.** `field.tick.delay`의 누적 평균은 정체 내내 2.2ms 안팎이었다. DB가 멈춰도 틱이 밀리지 않는다. 큐와 소비자를 게임 루프 밖에 둔 이유가 숫자로 확인된다.
2. **Save 레인은 64 근처에서 멈췄다.** 256칸이 차지 않았다. `PlayerState.TryBeginSave`가 저장 중인 캐릭터의 새 저장을 막으므로(`Saving` 플래그) **캐릭터마다 저장은 한 번에 한 건만** 대기하기 때문이다. 66명이 모두 저장을 대기 중이고 소비자 둘이 두 건을 쥐고 있으니 대기는 66 − 2 = 64건이다. 이 상한은 설정이 아니라 **불변식**이다. `MaxCharacters`(200)가 레인 크기(256)보다 작은 한 저장 레인은 가득 찰 수 없다(두 값이 이 관계를 지키는지 확인하는 코드는 없다. 26.6.3절).
3. **소비는 느리다.** 소비자 둘이 3초 시한까지 기다렸다 실패하므로 3초에 두 건씩만 줄어든다(초당 0.67건). 유입은 5초마다 66건(초당 약 13건)이라 레인이 단번에 찬다. 실패한 저장은 `field.save.failed{result=DatabaseFailure}`로 센다. 실험 전 구간에서 14건이었다.
4. **복구는 빠르다.** DBWorker를 풀자 1초 만에 62건이 0이 됐다. 막혔던 소비자가 풀리면 DBWorker는 한꺼번에 처리한다. 정체를 알아채고 고치는 것이 DB 쪽이라면 Field는 스스로 회복한다.
5. **Admission 레인은 입장 폭주(D)에서 64로 찼고 3초에 한 건씩 줄었다.** 41.8초(정지 10.5초 뒤)에 61건이다. 64에서 3건이 빠졌다. 소비자가 하나이므로 3초 시한마다 한 건씩이다. 26.3.9절의 산술(64 × 3 = 192초)이 맞는다.

종료 뒤 `field.save.failed`에는 `VersionConflict`도 8건 있었다(`DatabaseFailure` 14건 외). **[추론, 직접 확인하지 않음]** 정지 중에 Field가 3초 시한으로 포기한 저장 요청은 DBWorker의 소켓 대기열에 남아 있다가 DBWorker가 풀린 뒤에 처리됐을 것이다. 그 사이 Field는 같은 `ExpectedVersion`으로 새 저장(새 `RequestId`)을 보냈으므로 먼저 처리된 낡은 요청이 버전을 올리고 새 요청이 `VersionConflict`를 받는 것으로 설명된다. `DbWorkerClient.SaveAsync`가 요청마다 `RequestId`를 새로 만드는 것(`DbWorkerClient.cs:16`)이 이 가능성을 만든다. 저장 요청 번호를 매번 새로 만들어 응답 유실 후 영구 `VersionConflict`가 되는 경로는 [18장](../part4-field/ch18-transition-leave-save.md)이 코드로 지적한 약점이고, 멱등성은 [28장](ch28-transaction-idempotency.md)이 다룬다.

### 26.4.2 생산자가 폭주한다: 동시 입장 80건

D 단계에서 80건의 입장을 **동시에** 보내면 어떻게 되는가. 앞서 실험 B(26.3.9절)는 이 일이 가득 찬 레인에서 거절로 이어지는 것을 보였다. 실제 서버에서는 이렇게 나타났다.

```mermaid
sequenceDiagram
  autonumber
  participant H as HTTP join 요청 80건
  participant F as FieldRuntime
  participant L as Admission 레인(64칸)
  participant C as 소비자(1개)
  participant D as DBWorker(정지)
  H->>F: join 80건 (동시)
  F->>L: AcquireAsync, TryWrite 80번
  L->>C: 1건을 꺼낸다
  C->>D: acquire (응답 없음)
  Note over L: 64건이 대기, 가득 참
  L-->>F: 나머지 15건 Overloaded (즉시)
  F-->>H: InvalidRequest 15건 (원인이 뭉개진다)
  C--xD: 3초 시한, 실패 1건, 다음 1건을 꺼낸다
  Note over L,C: 이후 3초마다 1건씩 줄어든다
```

**[실행 확인]** 

```text
 31.4s DBWorker suspended
 32.2s 0.8s after sending: completed immediately=15 of 80
 42.8s after 10s stall: completed=18 of 80 (15 즉시 거절 + 3 시한 초과)
 42.8s DBWorker resumed
 44.0s Phase D results: joined=62 others=1=18 total=80 elapsed=12587ms
```

- 80건 중 **15건이 0.8초 안에 즉시 거절**됐다(레인 64 + 처리 중 1 = 65건이 들어갔다). 거절된 15건은 `field.db.queue.rejected{lane=Admission}`로 15(누적 29)가 늘었다.
- 정지 10초 동안 3건이 더 실패했다(3초 시한). 나머지 62건은 DBWorker를 풀자 **12.6초 만에** 모두 입장에 성공했다.
- 거절된 18건의 응답은 모두 결과 코드 1(`InvalidRequest`)이다. 15건은 과부하(`Overloaded`)였지만 클라이언트는 "요청이 잘못됐다"를 받았다.

정상 상태에서도 같은 일이 일어났다. **DBWorker가 멀쩡한 Phase A에서도 80건 동시 입장 중 14건이 거절됐다**(첫 번째 실행에서는 15건). 입장 레인이 65건(64+소비자가 쥔 1)만 받을 수 있는데 80건이 몇 밀리초 안에 도착했기 때문이다. 이것이 성능 기준선 측정에서 1,000명 중 2명이 입장하지 못한 사건의 구조다.

다만 이 폭주는 **인위적이다.** 이 실험은 Gateway를 건너뛰고 Field에 직접 80건을 보냈다. 실제 구성에서는 Gateway의 입장 워커가 2개라 Gateway 하나가 Field에 동시에 보내는 `join`이 2건을 넘지 못한다(26.3.4절). Field가 한꺼번에 80건을 받으려면 Gateway가 40대 필요하다. 이 저장소의 가장 바깥에 있는 암묵적 배압이 그 두 워커이고, 안쪽 레인(64)은 그 뒤의 안전망이다. 바꿔 말하면 입장 폭주 자체는 "레인이 작아서"가 아니라 **저장 폭주가 같은 줄에 섰기 때문에** 문제가 됐다(그래서 레인을 나눴다). 한편 퇴장도 같은 Admission 레인을 쓴다(`PersistAsync`의 `tracksInFlight: false` 경로, `FieldRuntime.cs:1111`). 접속자 수백 명이 한꺼번에 나가는 상황에서는 레인이 64건 만에 가득 차 퇴장 저장이 거절될 수 있다(성능 기준선 9.4절이 수정 전 구조에서 441번의 `Field leave was rejected`로 보인 것과 같은 구조다. 레인 분리 이후로 재측정하지 않았다. **[도출]**).

**이 폭주에서 얻을 교훈은 상한의 숫자가 아니라 정책의 연결이다.** 거절된 입장이 사용자에게 "다시 시도하라"로 닿으려면 `Overloaded`가 끝까지 전해져야 한다. 지금은 `InvalidRequest`에서 이유가 사라진다(26.3.9절의 92~93행).

### 26.4.3 가득 찼을 때 응답은 어디로 사라지나

상한 큐가 거절하는 방식은 큐마다 다르고, 그에 따라 **호출자가 받는 것**이 다르다. 실패를 알리는 길이 막혀 있으면 거절은 사실상 유실이 된다.

```mermaid
flowchart TD
  A["큐가 가득 찼다"] --> B{"어떤 일감인가"}
  B -->|"이동 입력 QueueMove"| C["소리 없이 폐기<br/>경고 로그 + 카운터"]
  B -->|"질의 OnLoopAsync"| D["InvalidOperationException<br/>HTTP 500 또는 경고 로그"]
  B -->|"DB 호출 EnqueueAsync"| E["Overloaded 응답<br/>JoinAsync는 InvalidRequest로 바꾼다"]
  B -->|"나가는 패킷 QueuePublic"| F["패킷 폐기<br/>응답이 사라질 수 있다"]
  B -->|"게임 로그"| G["폐기<br/>세지 못한다(결함)"]
```

- **이동 입력**은 폐기가 맞다. 최신이 다음에 또 오고 클라이언트는 응답을 기다리지 않는다.
- **질의**(`OnLoopAsync`)는 예외다. Field HTTP 엔드포인트라면 서버 오류(500)가 되고, 링크로 들어온 클라이언트 패킷(`HandleClientPacketAsync`)이라면 **로그 한 줄이 전부다.**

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


`catch (Exception exception)`(126행)이 경고를 남기고 끝낸다. 공격·스킬·장비·상점 같은 요청이 `_commands` 포화로 거절되면 **클라이언트는 응답을 받지 못한다.** 클라이언트가 응답 시한을 두고 재시도하거나 사용자에게 알리는 것은 클라이언트의 몫인데, 서버는 "거절했다"는 사실을 클라이언트에 전할 방법을 이 경로에 두지 않았다.
- **나가는 패킷**(`QueuePublic`)이 가득 차면(1481행) 어떤 패킷이든 버린다. 상점 구매가 DB에 **커밋된 뒤** 응답 패킷이 이 한도에서 버려지면 사용자는 구매가 됐는지 모른다. [21장](../part5-content/ch21-items-shop.md)이 짚은 "응답 유실 뒤 새 요청 번호로 재시도하면 이중 구매" 약점과 이어진다. 이 한도는 200명 기준으로 닿기 어렵지만(26.3.7절) 닿았을 때 영향이 큰 경로다.
- **게임 로그**는 폐기이면서 세지도 못한다. 가장 나쁜 조합이다.

**취소해도 큐의 일감은 실행된다**(26.3.9절의 실험 3)는 사실이 이 유실을 한 겹 더 어렵게 만든다. 호출자(예: Gateway의 HTTP 요청, 3초 시한)가 시한 초과로 포기해도 레인에 선 일감은 나중에 실행된다. 호출자는 "실패"를 받았는데 DBWorker는 "성공"을 기록하는 상태다.

```mermaid
sequenceDiagram
  autonumber
  participant G as 호출자(Gateway HTTP, 3초 시한)
  participant F as Field(JoinAsync)
  participant L as Admission 레인
  participant C as 소비자
  participant D as DBWorker
  G->>F: join
  F->>L: AcquireAsync (TryWrite 성공)
  Note over G: 3초가 지나 Gateway가 포기, Unavailable
  Note over F: WaitAsync(token)만 풀린다
  L->>C: 나중에 꺼낸다(서비스 종료 토큰으로 실행)
  C->>D: acquire (호출자는 이미 없다)
  D-->>C: 성공(writer lease 획득)
  Note over D: 응답은 사라졌지만 lease는 잡혔다<br/>갱신이 없으니 만료가 정리한다(10장)
```

**폭주 중의 로그도 부하다.** `ReportRejected`는 거절 한 번마다 경고 로그 한 줄을 쓴다(`FieldRuntime.cs:1058-1062`). 큐가 가득 찬 상황은 곧 초당 수천 건이 거절되는 상황이다. 그때 로그 파이프라인이 또 하나의 병목이 되거나 디스크를 채울 수 있다. 상용에서는 표본 추출(N번에 한 줄)이나 "초당 한 줄 + 건수" 형태로 줄인다. 지표는 이미 개수를 세므로 로그는 줄여도 정보를 잃지 않는다.

### 26.4.4 나가는 길이 막히면 들어오는 길이 막히는가 (송신 루프의 죽음)

26.3.8절에서 도출한 경로를 한 번 더 정리한다. 연쇄는 다음 순서다. 소비자(DB)가 느려진다 → 호출자들이 `OnLoopAsync`와 `QueueMove`로 일감을 계속 넣는다 → `_commands`가 8,192에서 찬다 → 링크의 `TakeOutboundAsync`(`OnLoopAsync`)가 예외를 받는다 → (고치기 전) 송신 루프가 `try`/`catch` 없이 죽는다 → 링크는 살아 있지만(핑 정상) 그 채널의 접속자는 시야와 응답을 받지 못한다. 첫 고리는 실험으로 확인했고(26.3.6절 실행: 예외), 마지막 고리는 코드 구조에서 도출했다. 지금은 송신 루프가 예외를 잡아 링크를 닫으므로 마지막 고리가 끊겼다. **그러나 이 경로(포화 → 링크 닫힘 → 재연결)는 여전히 어떤 단위 테스트도 지나지 않는다.** 6부 마지막 장([29장](ch29-concurrency-bugs.md))의 검증 후보로 올려 둔다.

### 26.4.5 시한 없는 대기

세 곳에서 "기다리는 시간"에 상한이 없다.

| 곳 | 기다리는 대상 | 시한 | 최악 대기 |
| --- | --- | --- | --- |
| Admission 레인 | 앞선 일감 64건 | DBWorker 왕복마다 3초, 큐 대기에는 없음 | 64 × 3 = 192초 |
| Content 레인 | 앞선 일감 128건(상점·보상·퀘스트·장비·거래) | 같음 | 128 × 3 = 384초(약 6.4분) |
| 링크 송신 잠금 | 앞선 쓰기 | 없음(`CancellationToken.None`) | 끝없음 |

앞의 두 줄은 26.4.1절의 실측(정지 10초에 3건 감소)으로 소비 속도를 확인했다. 소비자 하나가 막히면 3초에 한 건이다. 호출자가 먼저 시한(Gateway는 3초)으로 포기하더라도 큐의 일감은 남아 실행되므로(26.3.9절) **대기가 길수록 헛일이 늘어난다.** 이것이 콘텐츠 레인에서 보상·상점 요청이 6분을 기다릴 수 있다는 19장의 약점이다.

### 26.4.6 소프트 한도는 정확한 한도가 아니다

`ConcurrentQueue`에는 상한이 없으므로 이 저장소는 `Count`를 읽고 넣는다. 읽는 시점과 넣는 시점 사이에 다른 스레드가 끼어들 수 있다.

**[실행 확인]** 상한 1,000인 큐에 생산자 16개가 각각 5,000번씩(소비자 없이) `if (queue.Count >= 1000) 거절; else Enqueue`를 했다. 다섯 번 반복했다.

```text
시행 1: 상한 1000, 16개 생산자, 최종 크기 1001, 거절 78999
시행 2: 상한 1000, 16개 생산자, 최종 크기 1000, 거절 79000
시행 3: 상한 1000, 16개 생산자, 최종 크기 1000, 거절 79000
시행 4: 상한 1000, 16개 생산자, 최종 크기 1000, 거절 79000
시행 5: 상한 1000, 16개 생산자, 최종 크기 1000, 거절 79000
```

다섯 번 중 한 번은 상한을 **하나** 넘겼다(1,001). 넘는 양은 최대 동시 생산자 수 정도다. 이 저장소에서 소프트 한도의 초과는 메모리 관점에서 무시할 수 있다. 문제가 되는 경우는 "정확히 N개"를 약속해야 할 때다(예: 정원, 재고). 그런 곳에는 `Interlocked`로 먼저 예약하거나 잠금을 쓴다. `BlockingCollection`의 상한이나 `Channel`의 상한은 내부에서 원자적으로 검사하므로 이 문제가 없다. 이 장의 소프트 한도는 `PacketDispatcher`(10,000)와 `_commands`(8,192) 등이고, 모두 "안전망"이라 정확할 필요가 없다.

---

## 26.5 상용에서는 이렇게 한다

이 저장소가 한 것과 상용이 더 하는 것을 나란히 둔다. 모두 이 저장소에 **없는** 것이다.

| 주제 | 이 저장소 | 상용이라면 |
| --- | --- | --- |
| 일감의 우선순위 | 레인으로 입장·저장·콘텐츠를 나눔. 한 레인 안은 FIFO | 일감에 우선순위를 달고 높은 쪽을 먼저 꺼낸다. 전투 명령 > 이동 > 조회. 낮은 쪽이 굶지 않게 최소 몫을 보장 |
| 흐름 제어 | 클라이언트는 서버가 거절해도 모른다(15장) | 서버가 클라이언트에 "느려져라" 신호를 보내거나, 응답 시한·재시도 규약을 프로토콜에 넣는다 |
| 느린 클라이언트 | 시야는 24개 밀리면 건너뜀. 송신 버퍼 상한으로 끊는 장치는 없음 | 클라이언트별 송신 버퍼에 상한을 두고 넘으면 연결을 종료. 배압과 상한 큐 말미가 같은 말을 한다 |
| 링크 송신 | `SemaphoreSlim` 줄(상한 없음, 26.3.5절) | 링크마다 상한 있는 `Channel`과 쓰기 전용 루프. 가득 차면 가장 오래된 이동 입력을 버린다(`DropOldest`) |
| 접속 대기열 | 있음(11장): 정원이 차면 순번을 알려 준다 | 대기열의 예상 시간 안내, 우선권(이어하기 우선), 점검 중 입장 제한 |
| 회로 차단기 | 연속 503에 대한 차단기 없음 | DBWorker가 연속으로 거절하면 일정 시간 호출을 멈추고 한꺼번에 재시도하지 않게 지터를 둔다 |
| 로그 폭주 | 거절마다 경고 한 줄(26.4.3절) | 표본 추출, 속도 제한된 로그 |
| 저장 주기 | 고정 5초(캐릭터별 위상으로 분산) | 큐 깊이에 따라 주기를 늘려 저장 폭주를 줄인다(문서에도 언급되나 고정 주기를 택했다) |
| 큐 상한의 근거 | 감각(8,192) | 부하 시험과 SLO에서 거꾸로 계산한다(허용 대기 × 처리율) |
| 큐 자체 | 프로세스 메모리 | 잃으면 안 되는 일감(재화 정산, 우편)은 영속 큐(DB 아웃박스, 메시지 브로커)로. 이 저장소는 이런 일감을 DB 트랜잭션 안에서 끝내 큐를 아예 거치지 않게 했다(28장) |
| 시험 | 몇몇 큐의 오버플로 단위·통합 시험 | 카오스 시험(DB 응답 지연 주입), 포화 시험을 CI에 둔다 |

---

## 26.6 이 저장소가 단순화한 것과 못 한 것

### 26.6.1 학습용으로 단순화했거나 못 한 것

- 일감에 **우선순위가 없다.** 한 레인 안의 일감은 모두 같은 줄이다.
- 상한 정책이 **큐마다 다르게** 구현돼 있고, 한 곳에서 선언적으로 보이지 않는다(큐 하나당 `Count` 비교, `TryAdd`, `TryWrite`, 세마포어 등). 공통 추상화를 두지 않은 것은 YAGNI 원칙의 결과이지만, 그 대가로 상한 정책이 열다섯 곳에 흩어져 서로 어긋났다(40/30, 게임 로그).
- **차단 정책의 상한 큐가 없다.** 쓰지 않기로 한 것이므로 결함은 아니다.
- 큐 깊이 지표는 `_commands`·`_publicPackets`·DB 레인 셋·Gateway 샤드뿐이고 `RedisProcessor`, `FieldAdmissionProcessor`, 링크 송신 잠금은 보이지 않는다.
- 부하 시험(`tests/LoadClient`)으로 큐 포화를 일부러 만들지 않았다. 기준선 측정(성능 기준선 문서)은 큐가 넘치지 않는 구간을 재었다(`Field queue is full` 로그 없음).

### 26.6.2 문서와 코드가 어긋나는 곳

| 문서 | 문서의 서술 | 코드 |
| --- | --- | --- |
| `docs/backpressure.md` 표 | Gateway `PacketDispatcher`가 넘치면 "외부 패킷 폐기" | 폐기와 함께 **그 세션을 종료**한다(`PacketDispatcher.cs:91-96`) |
| `docs/backpressure.md` 표 | Gateway `RedisProcessor`는 "단일 직렬 처리기, 호출자 취소·지연, 처리 지연" | **스레드 2개**, 상한 없는 `BlockingCollection`, 취소 없음, 전용 지표 없음 |
| `docs/backpressure.md`, `docs/operations-runbook.md#observability` | DB 레인 이름 urgent/save/content(12장에서 이미 적음) | 코드는 Admission/Save/Content |
| `docs/backpressure.md`, `docs/operations-runbook.md#game-log` 3절, `docs/operations-runbook.md#observability` | 게임 로그가 넘치면 버리고 **`dropped`가 센다**("이 계기가 유일한 신호") | 넘친 몫은 세지 못한다(실행 확인, 26.3.11절). `GameLogClient.Dropped`는 자기 경고 로그 한 줄 말고는 읽는 곳이 없다 |
| `docs/performance-baseline.md` | `_commands` 상한 4,096(12장에서 이미 적음) | 8,192 |
| `docs/operations-runbook.md#observability` 지표 표 | `field_db_queue_rejected_total`의 라벨 없음 | `lane` 라벨. `field_db_queue_depth`·`field_aoi_cycle_skipped_total`·`field_save_failed_total`은 그 표에 없다 |
| `docs/backpressure.md` 말미 | "상용에서는 송신 버퍼 상한을 넘은 느린 클라이언트를 종료한다" | 이 저장소에는 없다(일부 서술이 구현된 것처럼 읽히지 않게 주의) |

`SuperSocketLite`(클라이언트 송신) 쪽의 큐는 이 장에서 확인하지 못했다. `ClientSession.Send`가 라이브러리 내부 송신 큐에 넣고, 설정(`SendingQueueSize`)을 코드에서 지정하지 않으므로 라이브러리 기본값이 적용된다. 기본값이 얼마이고 가득 찼을 때 `Send`가 어떻게 되는지는 이 장에서 확인하지 못했다(`ClientConnectionRegistry.Send`가 예외를 잡아 연결을 닫는 경로가 있다).

### 26.6.3 코드에서 찾은 약점

우선순위가 높은 것부터 적는다. 확인 수준을 함께 적었다.

| # | 약점 | 확인 수준 |
| ---: | --- | --- |
| 1 | (고침: `FullMode.Wait` + `TryWrite`가 false일 때 센다, `GameLogQueueTests`) **게임 로그가 `DropWrite`로 버린 수를 세지 못한다**(`GameLogWriter`, `GameLogClient`). 10,000건 중 5,904건이 소리 없이 사라지고 `Dropped`=0 | 실행 확인 |
| 2 | (일부 고침) `TakeOutboundAsync`가 `_commands`를 쓰고 송신 루프에 `catch`가 없어, 명령 큐 포화 한 번이 링크의 송신을 영구히 끊을 수 있었다. 지금은 송신 루프가 예외를 잡아 링크를 닫는다. 나가는 길이 `_commands`를 공유하는 구조는 그대로다 | 예외 발생 실행 확인(고치기 전), 루프 종료와 고친 뒤 동작은 코드 도출 |
| 3 | (일부 고침: 대기자 수를 `gateway.field.link.send.waiting`로 내보낸다. 상한은 여전히 없다) **링크 송신 잠금(`SemaphoreSlim`)이 상한 없는 숨은 큐**이고, 핑 루프도 같은 잠금을 기다려 정체를 잡지 못한다 | 같은 패턴의 모형 실행, 핑은 코드 도출 |
| 4 | (고침) Gateway 이동 한도(40, 토큰 버킷)와 Field 입력 창(30, 고정 창)이 어긋나 35·40건 일정 전송이 첫 1초에 영구 차단. 지금은 Gateway 기본값이 30이고 단위 테스트가 둘의 관계를 지킨다. 남은 한계: 방식(버킷 대 고정 창)이 달라 정확히 30건 일정 전송은 경계에서 흔들릴 수 있다 | 고치기 전 실행 확인, 고친 뒤는 단위 테스트 |
| 5 | **취소된 호출자의 일감을 DB 레인이 그대로 실행**한다. 448건이 모두 실행됨 | 실행 확인 |
| 6 | DB 레인 거절(`Overloaded`)을 `JoinAsync`가 `InvalidRequest`로 바꿔 원인이 사라진다 | 코드와 실행(26.4.2절) |
| 7 | 레인 큐 대기에 시한이 없다(최악 192초·384초). 포기한 호출자의 일감도 헛수고로 실행된다 | 소비 속도 실측 + 산술 |
| 8 | 퇴장이 Admission 레인(64)을 써서, 일제 퇴장에서 거절될 수 있다 | 코드 도출(수정 전 구조의 441건은 기준선 문서) |
| 9 | (고침: 큐 깊이를 읽는 순간 계산하고 `field.tick.age`를 더했다. `RedisProcessor`·`FieldAdmissionProcessor`·`_transferRequests`에 깊이·거절 지표를 달았다) 깊이 게이지가 루프가 갱신하는 값이라 루프가 멈추면 낡는다. 깊이·거절 지표가 없는 큐가 많다 | 실행 확인(게이지 0), 코드 |
| 10 | (고침: Field의 큐 가득 참 경고는 큐마다 10초에 한 줄, `LogThrottle`) 거절마다 경고 로그 한 줄. 폭주 시 로그가 부하 | 코드 |
| 11 | `QueuePublic`의 전체 한도가 차면 응답 패킷을 포함해 조용히 버린다 | 코드 |
| 12 | (일부 고침: 깊이 지표 `gateway.work.queue.depth{queue="redis lookup"}`를 달았다. 상한은 여전히 불변식에 기댄다) `RedisProcessor`의 무제한 큐가 불변식(`_pendingLogins`)에만 기대고, 깊이 지표가 없다 | 코드 |
| 13 | Save 레인(256)이 가득 차지 않는 근거가 `MaxCharacters`(200) < 256이라는 **우연한 관계**이고, 이를 확인하는 코드가 없다 | 코드 |
| 14 | `_commands` 상한(8,192)의 근거가 없고 틱당 처리 명령 수에 상한이 없다(12장) | 코드 |
| 15 | `PacketDispatcher` 소프트 한도, `_commands` 거절, 게임 로그 폐기, 링크 송신, `RedisProcessor`를 시험하는 코드가 없다. 시험이 있는 것은 DB 레인 오버플로(`ImplementationChecks`, `DbOperationProcessorTests`), 속도 제한(`SessionRateLimiterTests`), 큐 수명 폐기 정도다 | 코드(`tests/` 검색) |

---

## 26.7 직접 해 보기

> **표시 규칙**: **[실행 확인]** 이 장을 쓰며 직접 실행해 값을 얻었다(값은 PC마다 다르다). **[도출]** 코드에서 따져 얻은 기대값이며 실행하지 않았다. 실험 코드는 저장소 밖의 임시 프로젝트다. 저장소에 새로 들이지 않았다. 일회용 실험은 시간과 PC에 따라 값이 흔들려 회귀 시험으로는 맞지 않기 때문이다. 테스트에 남길 것은 "이걸 지우면 어떤 실제 버그를 놓치는가"를 물어 핵심만 고른다(실습 1의 두 테스트가 그 예다).

### 실습 1. 큐와 제한기의 단위 테스트 실행

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~DbOperationProcessorTests|FullyQualifiedName~SessionRateLimiterTests|FullyQualifiedName~PlayerInputTests|FullyQualifiedName~FieldRuntimeResilienceTests"
```

**[실행 확인]** 9개 모두 통과했다(345ms). 이 테스트가 무엇을 고정하는지 읽어 보라. `DbOperationProcessorTests`는 **저장 레인(256칸)이 가득 차 있어도 입장 레인은 1초 안에 통과**한다는 것을 고정한다. 이것을 지우면 놓칠 실제 버그가 명확하다. 레인을 다시 하나로 합치는 회귀다. `SessionRateLimiterTests`는 위반을 "창 안에서" 센다는 것을 고정한다. 이것을 지우면 오래 접속한 정상 사용자가 언젠가 끊기는 회귀를 놓친다.

테스트 코드에서 상한의 의미를 읽어 둘 곳이 하나 더 있다. `tests/ImplementationChecks/Program.cs`의 `VerifyBoundedQueuesAndTransferCancellationAsync`(956~1091행)는 `DbRequestLimiter(2)`의 거절과 슬롯 반납을 확인한 뒤, 세 레인을 **소비자 없이** 64·256·128건 채워 다음 요청이 `Overloaded`가 되는 것을 확인하고, 소비자를 띄워 입장이 저장 레인의 정체 속에서도 통과하는지 보고, 주인 없는 큐 항목이 수명이 지나 버려지는지까지 본다. 이 함수는 Redis가 필요한 다른 검사와 한 프로그램에 묶여 있어 이 장에서는 실행하지 않았다. 같은 논리를 26.3.9절의 실험 B가 재현한다.

### 실습 2. 실제 Field와 DBWorker로 DB 정체 만들기

26.4절의 실험 환경이다. 요점만 적는다(전체 스크립트는 저장소 밖에 있다).

```powershell
# 1) WSL에 Redis를 다른 포트로 띄운다(기본 6379는 인증이 걸려 있을 수 있다)
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port 6390 --bind 0.0.0.0 --save '' --appendonly no --daemonize yes"
# 2) 개발용 SQLite를 만들고 DBWorker, Field를 서로 겹치지 않는 포트로 띄운다(10장 10.6절, 12장 12.8절과 같은 방법)
./tools/local/Initialize-Development.ps1 -DataDirectory $sqlite
# 3) DBWorker 프로세스를 일시 정지·재개한다(Windows)
Add-Type -Namespace Nt -Name Api -MemberDefinition '[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h); [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr h);'
[Nt.Api]::NtSuspendProcess($dbworker.Handle)   # 응답이 멈춘다
[Nt.Api]::NtResumeProcess($dbworker.Handle)    # 다시 풀린다
# 4) Field /metrics를 1초마다 읽는다
(Invoke-WebRequest http://127.0.0.1:6392/metrics).Content -split "`n" | Select-String "^field_db_queue_depth|^field_queue_depth|^field_db_queue_rejected_total|^field_tick_delay_seconds_(sum|count)"
```

**[실행 확인]** 26.4.1절·26.4.2절의 표와 그림이 이 방법의 결과다. 직접 해 보면 확인할 것이 다섯 가지다. (1) 정지 중에도 `field_tick_delay_seconds`의 평균이 변하지 않는가. (2) `field_db_queue_depth{lane="Save"}`가 입장한 캐릭터 수에서 멈추는가. (3) 입장 80건 동시 요청 중 몇 건이 즉시 거절되는가. (4) 응답 코드 1(`InvalidRequest`)이 과부하와 구분되는가. (5) DBWorker를 풀면 레인이 몇 초 안에 비워지는가. 끝나면 **자기가 띄운 PID만** 종료하고 `redis-cli -p 6390 shutdown nosave`로 Redis를 정리한다. (WSL의 `REDISCLI_AUTH` 환경변수가 설정돼 있으면 인증 오류가 나므로 `unset REDISCLI_AUTH`를 먼저 한다. 이 실험에서 한 번 겪었다.)

### 실습 3. 40 대 30 어긋남 재현 (고치기 전 상태)

**[실행 확인]** 아래는 Gateway 기본값이 40이던 때의 재현이다. 지금 저장소에서 `new GatewayOptions()`를 그대로 쓰면 Gateway 한도가 30이어서 35·40건 전송은 Gateway가 먼저 5~10건을 버린다. 어긋남을 다시 보려면 `MoveInputRatePerSecond = 40`을 직접 지정한다. 임시 콘솔 프로젝트에서 `GatewayServer`와 `FieldServer`를 프로젝트 참조로 붙이고(어셈블리 이름을 `UnitTests`로 정해 `InternalsVisibleTo`를 받는다), 단위 테스트가 쓰는 `FieldFixtures.Player(time)`을 가져다 쓴다.

```text
var time = new FakeTimeProvider();
var limiter = new SessionRateLimiter(Options.Create(new GatewayOptions()), time, new GatewayMetrics(), NullLogger<SessionRateLimiter>.Instance);
var player = FieldFixtures.Player(time);
uint seq = 0;
for (var sec = 1; sec <= 10; sec++)
    for (var i = 0; i < perSecond; i++)
    {
        time.Advance(TimeSpan.FromSeconds(1.0 / perSecond));
        if (!limiter.Allow("session", (ushort)PacketId.MoveInput)) continue;               // Gateway
        player.SetInput(new MoveInput { Sequence = ++seq, DirectionX = 1 }, time.GetTimestamp());  // Field
    }
```

*단순화한 실험 코드(저장소 밖). `perSecond`를 20, 30, 35, 40으로 바꿔 돌렸다.*

고치기 전 값(40)으로 `perSecond=35`를 돌리면 첫 1초에 `MovementBlocked`가 켜진다(26.3.1절의 표). 시도해 볼 것: `GatewayOptions.MoveInputRatePerSecond`가 이제 기본 30이다. 35건 전송은 어떻게 되는가? (Gateway가 5건을 버리므로 Field 창을 넘기지 않는다. **[도출]**) 이것이 "하위 한도는 상위 한도보다 같거나 커야 한다"의 직접 확인이다.

### 실습 4. `DropWrite`의 함정 확인

**[실행 확인]**

```text
foreach (var mode in new[] { BoundedChannelFullMode.Wait, BoundedChannelFullMode.DropWrite, BoundedChannelFullMode.DropOldest })
{
    var channel = Channel.CreateBounded<int>(new BoundedChannelOptions(4) { FullMode = mode });
    var trueCount = 0;
    for (var i = 0; i < 10; i++) if (channel.Writer.TryWrite(i)) trueCount++;
    var kept = new List<int>();
    while (channel.Reader.TryRead(out var v)) kept.Add(v);
    Console.WriteLine($"{mode}: TryWrite true={trueCount}, 남은 항목={kept.Count} [{string.Join(",", kept)}]");
}
```

*단순화한 실험 코드(저장소 밖).* 출력은 26.3.11절에 있다. 이어서 `SharedObservability.GameLogClient`를 직접 만들어 `Enqueue`를 10,000번 부르고 `StartAsync`로 소비자를 띄워 DBWorker 쪽에 도착한 줄 수를 세 보라. 도착 수와 `Dropped`가 맞지 않는 것을 직접 본다.

### 실습 5. 무제한 큐와 상한 큐 비교

**[실행 확인]** 26.2.3절의 표를 낸 모형이다. 소비자가 한 건에 200µs를 쓰는 스레드(`Stopwatch` 바쁜 대기로 정확히 맞춘다), 생산자가 초당 10,000건을 넣는 스레드, 항목 1KB, `BlockingCollection`이다. 세 정책(무제한, 상한 1,000+`TryAdd` 거절, 상한 1,000+`Add` 차단)을 8초씩 돌려 1초마다 깊이·소비한 건 수·거절한 수·막 꺼낸 항목의 나이를 출력한다. 소비 속도와 상한을 바꿔 가며 "상한 ≈ 허용 대기 × 소비율"이 맞는지 확인해 보라.

### 실습 6. 부하 클라이언트로 큐 보기 (이 장에서는 실행하지 않음)

`tests/LoadClient`는 Login·Gateway·Field·DBWorker·CharacterInfo를 모두 띄워야 해서 이 장의 실험에는 쓰지 않았다(다른 장의 실험과 포트가 겹치지 않게 서버 구성을 줄여 Field와 DBWorker만 띄웠다). **[도출]** 성능 기준선 문서의 조건(`--bots 200`, 1채널, 60초 램프업)으로 돌리면 `field_queue_depth`와 `field_db_queue_depth`는 모두 0 근처이고 거절 카운터는 나타나지 않을 것이다(그 문서의 짧은 재확인이 입장 200/200, 모든 레인 깊이 0을 적었다). 큐가 차는 것을 보려면 `--bots`를 크게 올리거나, 실습 2처럼 DBWorker를 정지시켜 보라.

### 도전 과제

- 게임 로그 두 곳의 결함을 고친다면 어떻게 하겠는가? `FullMode.Wait`로 바꾸고 `TryWrite`가 `false`일 때 센다. 이 변경이 "버린 새 로그 vs 오래된 로그" 중 무엇을 유지하는지 설명하고, 이 변경을 고정하는 **가장 작은 단위 테스트**를 써 보라(저장소의 "이걸 지우면 어떤 버그를 놓치나" 기준으로).
- `FieldRuntime.TakeOutboundAsync`가 `_commands`를 쓰지 않도록 바꾼다면 무엇이 필요한가? `_publicPackets`는 `ConcurrentQueue`라 루프 밖에서 꺼내도 되지만 `ReleasePending`이 `_pendingBySession`(루프만 쓰는 `Dictionary`)을 건드린다. 이 사전을 어떻게 지킬지 설계해 보라.
- 링크 송신 잠금의 숨은 큐를 상한 있는 `Channel`로 바꾼다고 하자. 이동 입력에는 `DropOldest`, 응답 패킷에는 `Wait`를 쓰고 싶다. 한 링크에 두 정책이 필요하면 큐를 몇 개 두겠는가?
- 26.3.1절의 어긋남을 저장소는 Gateway 한도를 30으로 낮춰 고쳤다. Field 창을 늘리는 쪽과 장단을 14장의 입력 검증 목적(속도 핵 방지)에 비추어 비교하라. 버킷과 고정 창을 한 가지 방식으로 통일하면 남은 경계 문제가 사라지는가?
- DB 레인에 "호출자가 이미 포기했으면 건너뛴다"를 넣을 때, 이미 DBWorker에 보낸 요청과의 경계(보내기 직전에 확인 vs 보낸 뒤 취소)를 어디에 두겠는가? 28장의 멱등성과 어떻게 만나는가?

---

## 26.8 정리와 다음 장 연결

- **액터형이란 상태 소유자 하나와 편지함 하나다.** Field 루프, Gateway 샤드 스레드, DB 레인 소비자가 같은 모양을 서로 다른 크기로 반복한다. 한 번에 하나씩 처리하므로 잠금이 필요 없다.
- **무제한 큐는 문제를 미룰 뿐이다.** 같은 유입에서 상한 없는 큐는 8초에 41,546건과 4초 넘는 대기로 자랐고, 상한 1,000은 0.2초 대기로 멈췄다. 상한은 "허용 대기 × 소비율"로 정한다.
- **가득 찼을 때의 정책은 일감의 성격이 고른다.** 다시 시도할 수 있으면 거절, 최신만 의미가 있으면 폐기·건너뜀, 생산자를 늦춰도 안전하면 차단, 아니면 종료. 어느 쪽이든 **센다.**
- **큐 앞단의 속도 제한과 뒷단의 한도는 짝이다.** 상위(40)가 하위(30)보다 크면 정상 입력이 영구 차단이 된다는 것을 실행으로 확인했고, 저장소는 상위를 30으로 내리고 두 값을 잇는 단위 테스트를 두어 고쳤다.
- **레인은 head-of-line blocking을 푼다.** DBWorker를 멈춰도 틱 지연은 2.2ms로 변하지 않았고 저장 레인은 정체 속에서도 입장 레인을 막지 않았다. 남은 한계는 레인 안의 FIFO와 시한 없는 대기다.
- **정책의 구현은 API의 세부에 달려 있다.** `Wait` + `TryWrite`는 거절이지만 `DropWrite` + `TryWrite`는 **`true`를 돌려주며 버린다.** 이 차이를 놓쳐 게임 로그의 버린 수는 세어지지 않는다.
- **상한 없는 곳은 불변식이 지켜 주거나, 지켜 주지 못한다.** `RedisProcessor`는 세션당 1건 규칙이, 링크 송신 잠금은 아무것도 지켜 주지 못한다.

코드를 읽다 찾은 약점(게임 로그의 세지 못하는 폐기, 큐 포화가 송신 루프를 끊는 경로, 링크 송신 잠금이라는 숨은 큐, 40/30 어긋남, 취소돼도 실행되는 레인 일감)은 숨기지 않고 26.6절에 적었다. 이 가운데 송신 루프와 40/30 어긋남은 그 뒤 저장소에서 고쳐졌고, 본문은 고치기 전 실험과 고친 뒤 코드를 구분해 적는다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점이 어디 있는지 알고, 그것을 지표와 시험으로 드러내는 것**이다. 이 장은 그 "드러내는" 일을 직접 했다.

다음 **[27장 단일 writer와 lease·epoch](ch27-single-writer-lease-epoch.md)**는 이 장이 풀지 못한 질문에서 시작한다. 큐는 **한 프로세스 안에서** 일감을 한 소비자에게 모아 순서와 상호 배제를 주었다. 그런데 Field 프로세스가 둘이 되어 **같은 캐릭터**를 동시에 쓰려 하면, 프로세스 안의 큐는 아무 도움이 되지 않는다. 이 장 곳곳에서 만난 lease(writer lease, 계정 lease)와 `OwnerEpoch`, `StateVersion`이 그 문제를 푸는 방법이다.

**함께 읽을 문서**: 배압과 상한 큐, [게임 루프](../part4-field/ch12-tick-loop.md), [관측](../../docs/operations-runbook.md#observability), [성능 기준선](../../docs/performance-baseline.md), [겪은 실패와 교훈](../part7-operations/ch36-failures-vs-production.md), [Gateway 설계](../../GatewayServer/ARCHITECTURE.md), [용어집](../appendix/a-glossary.md).

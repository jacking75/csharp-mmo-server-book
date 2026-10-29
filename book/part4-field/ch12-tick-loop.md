# 12장 고정 틱 게임 루프

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 Field 서버에서 가장 중요한 코드 한 줄, `while (await timer.WaitForNextTickAsync(token))`에서 시작한다. 10장에서 캐릭터가 월드에 **서 있게** 되었다면, 이 장은 그 캐릭터를 **움직이게 하는 박자**를 다룬다. 서버가 왜 시계를 쥐어야 하는지, 왜 50ms인지, 틱 한 번 안에서 무슨 일이 어떤 순서로 일어나는지, 박자가 밀리거나 깨지거나 멈출 때 무슨 일이 생기는지를 코드와 실측으로 따라간다.

**먼저 알고 오면 좋은 것**: 서버가 여러 종류로 나뉘고 Field가 게임 상태를 든다는 것(3장), 입장한 캐릭터가 Field 월드에 등록되는 과정(10장), C#의 `Task`와 `await`. 스레드와 `async`의 깊은 이야기는 6부(24장, 25장, 26장)에서 하므로 지금은 "한 번에 하나의 실행이 루프를 돈다" 정도만 알면 된다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 서버가 시간을 소유한다는 말의 뜻, 그리고 고정 틱이 가변 `deltaTime`보다 이 서버에 맞는 이유.
2. `FieldRuntime.RunTick` 한 번이 어떤 순서로 무엇을 하고, 틱 안에서 **하면 안 되는 일**이 무엇인가.
3. 틱이 밀릴 때(`PeriodicTimer`의 동작), 틱 안에서 예외가 날 때, 서버를 끌 때 각각 무슨 일이 일어나며, 이 저장소가 어디까지 대비했고 어디가 약한가.

---

## 12.1 이 장에서 풀 문제

온라인 게임에서 캐릭터가 걸어가는 것처럼 보이는 일은 서버 안에서 이렇게 일어난다. 클라이언트가 "오른쪽 키를 누르고 있다"고 알린다. 서버는 그 캐릭터의 위치를 조금 옮긴다. 옮긴 결과를 그 캐릭터를 볼 수 있는 모든 사람에게 알린다. 이 세 줄 안에 풀어야 할 질문이 이만큼 들어 있다.

- **시간은 누가 재는가?** 클라이언트가 "3초 동안 걸었으니 여기 있다"고 말하면 서버는 믿어야 하는가. 믿으면 시계를 빠르게 돌린 클라이언트가 빨리 걷는다.
- **얼마나 자주 계산하는가?** 입력이 올 때마다 계산하는가, 일정한 박자로 계산하는가. 박자라면 몇 ms인가.
- **한 박자 안에서 무슨 일을 어떤 순서로 하는가?** 입력을 처리하기 전에 이동하면 방금 온 입력이 한 박자 늦는다. 이동하기 전에 시야를 보내면 한 박자 전의 위치가 나간다. 순서는 곧 결과다.
- **박자가 밀리면 어떻게 하는가?** 계산이 50ms보다 오래 걸렸다. 밀린 박자를 몰아서 따라잡는가, 건너뛰는가.
- **한 번에 하나의 실행이 돌리는데 DB는 어떻게 부르는가?** DB 응답을 기다리는 동안 루프가 서 있으면 맵 전체가 멈춘다.
- **루프가 죽으면?** 혹은 **끌 때는?** 접속자의 진행이 저장되지 않은 채 사라지면 안 된다.

> **앞 장 요약 (10장)**: Gateway가 티켓을 소비하고 Field의 `join`을 부르면 Field는 DBWorker에서 writer lease를 얻고 `AdmissionRegistry`에 입장 항목을 등록한다. 그 결과 캐릭터가 `FieldWorld`의 `PlayerState`로 존재하게 된다. 이 장은 그렇게 월드에 들어와 있는 `PlayerState`들을 **누가, 언제, 어떤 순서로** 갱신하는지를 다룬다. 입장 뒤의 재접속과 인계는 [11장](../part3-entry/ch11-session-lifecycle.md)에서 다룬다.

이 장의 중심 질문은 하나다. **"월드를 바꾸는 코드는 언제 실행되는가?"** 이 서버의 답은 단순하다. *50ms마다, 한 번에 하나씩, 정해진 순서로.* 나머지 절은 이 한 문장이 어떻게 코드가 되고, 깨질 때 어떻게 버티는지를 풀어 쓴 것이다.

---

## 12.2 큰 그림

### 12.2.1 한눈에 보는 흐름

세로선이 지금 시각이고 파란 점이 움직이는 패킷이다. 정지해서 봐도 위에서 아래로 읽힌다.

![50ms 틱 8개 구간에서 입력이 큐에 쌓이고 루프가 일정한 박자로 비우는 모습](../images/ch12-tick-timeline.svg)

1. 클라이언트의 이동 입력이 Gateway를 거쳐 Field의 **수신 스레드**에 도착한다. 도착 시각은 제각각이다(위쪽 파란 번호).
2. 수신 스레드는 입력을 처리하지 않고 **`_commands` 큐에 일감으로 넣고** 바로 다음 패킷을 읽으러 간다.
3. 일감은 다음 틱이 올 때까지 큐에서 기다린다(노란 막대). 기다림은 최대 50ms, 평균 25ms다.
4. **게임 루프**가 50ms마다 깨어나 큐를 **전부 비우고**, 월드를 한 걸음 갱신하고, 두 틱에 한 번 시야(AOI) 패킷을 만든다.
5. 만들어진 패킷은 `_publicPackets` 큐에 놓인다. Gateway로 가는 링크가 다음 틱의 커맨드 단계에서 그것을 **가져간다**.

핵심은 가운데 두 줄이다. **월드를 만지는 스레드는 게임 루프 하나뿐이고, 나머지 스레드는 큐에 일감을 넣거나 결과를 가져갈 뿐이다.** 그래서 월드 상태에는 잠금이 없다.

### 12.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **틱(tick)** | 게임 루프가 한 번 도는 단위. 이 서버는 50ms(초당 20번)다 | `FieldWorld.TickPeriod` |
| **고정 틱** | 틱의 길이를 항상 같은 값으로 두고, 한 틱의 갱신량도 같은 값으로 계산하는 방식 | `FieldWorld.Tick` |
| **가변 `deltaTime`** | 지난 프레임에서 흐른 실제 시간을 곱해 갱신량을 계산하는 방식. 클라이언트 렌더링에 흔하다 | 이 저장소 서버에는 없다 |
| **게임 루프** | 틱마다 일감을 비우고 월드를 갱신하는, 한 번에 하나씩 도는 반복(상호 배제된 직렬 실행, [24장](../part6-concurrency/ch24-thread-model.md)) | `FieldRuntime.ExecuteAsync` |
| **커맨드 큐** | 다른 스레드가 월드를 바꾸고 싶을 때 일감(`Action`)을 넣는 줄. 루프가 틱마다 비운다 | `FieldRuntime._commands` |
| **단일 writer** | 어떤 상태를 바꿀 수 있는 주체를 하나로 제한하는 설계 | [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)에서 깊이 다룬다 |
| **틱 예산** | 한 틱 안에서 쓸 수 있는 시간. 50ms 중 계산이 쓰는 몫 | 12.4절 |
| **duration / delay** | 한 틱이 **일한 시간** / 한 틱이 예정보다 **늦게 시작한 정도**. 둘을 따로 잰다 | `field_tick_duration_seconds`, `field_tick_delay_seconds` |
| **`PeriodicTimer`** | .NET이 주는 주기 타이머. 놓친 틱을 쌓지 않는다 | `FieldRuntime.ExecuteAsync` |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. 이 저장소의 결정과 근거를 한 장으로 줄인 문서가 고정 틱 게임 루프이고, 이 장은 그 문서를 코드로 풀어 읽는다.

### 12.2.3 서버가 시간을 소유한다

가장 먼저 정할 일은 "위치를 누가 계산하는가"다. 두 가지 설계를 나란히 놓아 보자.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant S as 서버
  Note over C,S: 설계 A - 클라이언트가 위치와 시간을 말한다
  C->>S: 나는 (900, 500)에 있다. 마지막 입력 후 3.2초 지났다
  S-->>C: 알았다 (검증 없이 저장)
  Note over C,S: 설계 B - 클라이언트는 입력만, 시간과 위치는 서버가 쓴다
  C->>S: 순번 41번, 방향 (오른쪽, 없음)
  Note over S: 서버 시계 기준 다음 틱에서<br/>속도 x 50ms 만큼만 이동
  S-->>C: 세계의 변화를 시야 패킷으로 통보
```

설계 A는 구현이 쉽지만 클라이언트가 한 말이 곧 사실이 된다. 시계를 두 배로 돌리거나, 3.2초라고 속이거나, 벽 너머의 좌표를 보내면 서버가 막을 방법이 없다. 설계 B에서 클라이언트가 보낼 수 있는 것은 "어느 방향 키를 눌렀다"뿐이고, 한 걸음이 얼마인지는 서버 시계와 서버가 가진 속도표가 정한다.

이 저장소는 설계 B다. 증거는 이동 입력 패킷 자체에 있다.

```csharp
public partial class MoveInput : PacketBase
{
    [MemoryPackOrder(3)] public uint Sequence { get; set; }
    [MemoryPackOrder(4)] public sbyte DirectionX { get; set; }
    [MemoryPackOrder(5)] public sbyte DirectionY { get; set; }
}
```
*`SharedProtocol/Messages.cs:170-175`*
`Sequence`(순번)와 방향 두 값(-1, 0, 1)이 전부다. **좌표도, 시각도, 속도도 없다.** 패킷에 필드가 없으면 클라이언트는 그 값을 속일 수도 없다. 서버가 받은 입력은 `PlayerState.SetInput`이 검증한다.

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
        LastInputSequence = input.Sequence; DirectionX = input.DirectionX; DirectionY = input.DirectionY; LastInputTimestamp = timestamp;
        Facing = WorldCoordinate.EncodeFacing(input.DirectionX, input.DirectionY, Facing);
        Anomalies.RecordInput(timestamp);
        return true;
    }
```
*`FieldServer/World/PlayerState.cs:134-147`*
- **136행** 죽었거나, 이동이 막혔거나, 전이 중이거나, 방향이 -1~1을 벗어났거나, 순번이 이미 본 값 이하이면 버린다. 순번은 **오래된 패킷의 재생**을 막는다.
- **137~142행** 1초 창(`InputWindow`) 안에 `MaxInputsPerSecond`(30)개를 넘게 보내면 거절하고, 세 번 위반하면 `MovementBlocked`로 이동을 막는다. 입력 빈도 제한이다. 이 30은 `PlayerState`의 상수 하나이고, Gateway의 이동 유입 한도(`MoveInputRatePerSecond`)도 같은 30이다(14장). 예전에는 Gateway가 40이라 정상 입력도 Field의 위반으로 쌓일 수 있었고, 지금은 Gateway 한도를 Field 이하로 맞췄다.
- **143행** 방향과 함께 저장하는 `LastInputTimestamp`는 클라이언트가 말한 시각이 아니라 `timestamp` 인자, 곧 **서버가 패킷을 받은 순간의 시각**이다. 이 값은 12.3.4절의 `InputExpiry`(250ms)에 쓰인다.

이 한 함수 안에 "서버가 시간을 소유한다"의 실체가 있다. 시각은 서버가 붙이고, 순번은 서버가 비교하고, 속도는 서버가 곱한다. 보안 쪽 근거는 [보안 문서의 서버 권위 절](../part7-operations/ch34-security-cheat.md)에 이어진다.

### 12.2.4 고정 틱과 가변 `deltaTime`

서버가 시간을 쥔다고 해서 곧바로 "고정 틱"이 되는 것은 아니다. 입력이 올 때마다 `deltaTime`을 곱해 움직일 수도 있다. 이 서버가 고정 틱을 고른 이유는 표로 정리된다.

| | 고정 틱 (이 서버) | 가변 `deltaTime` |
| --- | --- | --- |
| 한 번에 움직이는 양 | 늘 같다 (240px/s x 50ms = 12px) | 마지막 계산 이후 흐른 시간에 비례한다 |
| 같은 입력의 결과 | 같은 초기 상태와 입력 순서면 같은 결과 | 지연이 끼면 이동량과 충돌 판정 순서가 달라진다 |
| 클라이언트 예측 | 클라이언트가 같은 식을 같은 간격으로 돌려 결과를 맞춘다([15장](ch15-client-prediction.md)) | 서버와 클라이언트의 프레임이 달라 어긋남이 쌓인다 |
| 충돌 검사 | 한 걸음이 항상 작아서 도착점만 검사해도 된다 | 한 번에 크게 움직이면 벽을 건너뛸 수 있다 |
| 부하가 몰리면 | 틱을 건너뛰어 **게임이 느려진다** | 계산은 따라가지만 **걸음이 커져** 판정이 거칠어진다 |

표의 네 번째 줄은 이 저장소 코드에서 직접 확인되는 사실이라 한 번 풀어 보자. 이동 충돌은 이렇게 검사한다.

```csharp
            if (MapCatalog.IsWalkable(player.MapId, x, player.Y)) player.MoveTo(x, player.Y);
            if (MapCatalog.IsWalkable(player.MapId, player.X, y)) player.MoveTo(player.X, y);
```
*`FieldServer/World/FieldWorld.cs:108-109`*
`IsWalkable`은 **도착한 한 점**만 본다. 출발점과 도착점 사이를 훑지 않는다. 타일 한 칸은 64픽셀이고(맵 자료의 `tileSize: 64`), 속도 240px/s에 50ms면 한 걸음은 12픽셀이다. 한 걸음이 타일 한 칸보다 훨씬 작으니 "도착점이 막혀 있지 않으면 사이도 막혀 있지 않다"는 가정이 성립한다. 만약 `deltaTime`이 0.5초로 튀면 걸음은 120픽셀이 되고, 폭이 64픽셀인 벽 한 줄을 도착점 검사만으로 **통과**할 수 있다. 고정 틱은 이 가정을 시간 쪽에서 지켜 주는 장치다.

> **직접 계산해 본 값(코드에서 도출)**: 걸음이 64픽셀 이상이 되려면 속도가 1,280px/s 이상이어야 한다(240px/s의 5.3배). 이동 속도 버프는 백분율로 걸음을 늘리므로(`FieldWorld.cs:105`) 버프 상한이 이 가정을 지켜 주는지는 20장(스킬과 버프)에서 확인한다. 이 장을 처음 쓸 때 월드 갱신 쪽에는 속도 상한을 검증하는 코드가 없었다. 지금은 이동 속도 버프가 스킬 표 검증과 `PlayerState.ApplyBuff`의 `Clamp`로 100%까지만 허용된다(20장). 직업 기본 속도에는 여전히 상한 검사가 없다(14장).

고정 틱의 대가는 맨 아래 줄이다. **서버가 힘들면 게임이 느려진다.** 12.4절에서 이것을 실험으로 본다.

### 12.2.5 왜 50ms인가

주기 값들은 서로 맞물려 있다. `docs/game-loop.md`의 표에 코드의 출처를 붙여 다시 쓰면 이렇다.

| 주기 | 값 | 코드의 근거 |
| --- | ---: | --- |
| 게임 틱 | 50ms (20Hz) | `FieldWorld.TickPeriod` (`FieldWorld.cs:10`) |
| 입력 상한 | 초당 30개 | `PlayerState.SetInput`의 `_inputCount > MaxInputsPerSecond` (`PlayerState.cs:138`, 상수는 13행) |
| 가까운 AOI | 100ms | `FieldOptions.AoiIntervalTicks = 2` (틱 수로 센다) |
| 먼 엔티티 | 500ms | `FarUpdateIntervalCycles = 5` (AOI 주기 5번) |
| 위치 저장 | 5초 | `SaveIntervalSeconds = 5` (캐릭터별 위상으로 분산) |

그러면 왜 20Hz인가. `docs/game-loop.md`는 "CPU·대역폭과 MMO 조작 응답의 균형"이라고 쓴다. 이 균형을 숫자로 확인해 보자.

- **입력이 반영되기까지 기다리는 시간**: 입력은 다음 틱까지 큐에서 기다린다. 틱이 50ms면 평균 25ms, 최대 50ms다. 30Hz면 평균 17ms, 60Hz면 평균 8ms다.
- **한 걸음의 크기**: 240px/s에서 20Hz는 12px, 60Hz는 4px다. 걸음이 작을수록 화면은 부드럽지만 서버가 계산할 횟수는 3배가 된다.
- **서버가 쓰는 시간**: 12.4절의 측정에서 틱 한 번이 쓰는 시간은 200명 기준 평균 1ms 안팎이다. 50ms 예산의 몇 퍼센트에 불과하다. **CPU가 20Hz를 강제하지는 않는다.**

마지막 항목이 중요하다. 이 저장소의 측정만 놓고 보면 50ms는 계산이 벅차서 고른 값이 아니다. 정직하게 적어 둔다. 50ms는 MMO에서 흔한 관례적 절충이고, **이 저장소는 33ms나 16ms로 바꿔 측정한 기록이 없다.** 바꿔 보려 해도 걸림돌이 있다.

1. `TickPeriod`는 코드 상수(`static readonly`)이고 `FieldOptions`에 없다. 서버 설정만으로 바꿀 수 없다.
2. 클라이언트 예측 식이 같은 값을 가정한다. 서버만 바꾸면 15장에서 다룰 예측이 어긋난다.
3. AOI 주기가 **틱 수**로 세어진다(`AoiIntervalTicks`). 틱을 빠르게 하면 AOI 주기도 함께 짧아져 송신량이 늘어난다. 시야 주기를 그대로 두려면 `AoiIntervalTicks`도 같이 올려야 한다.

설정으로 열어 두지 않은 것은 YAGNI에 따른 선택이지만, "틱 길이와 AOI 길이가 묶여 있다"는 사실은 알아 두어야 한다.

### 12.2.6 한 번에 하나의 실행과 큐

루프 안에서만 월드를 만진다면 소켓 스레드, HTTP 스레드, DB 완료 콜백은 어떻게 월드에 영향을 줄까. 모두 **큐에 일감을 넣는 것**으로만 영향을 준다.

```mermaid
flowchart LR
  A["수신 스레드<br/>(Gateway 링크)"] -->|"QueueMove"| Q["_commands<br/>상한 8,192"]
  B["HTTP 핸들러<br/>(join·leave·resume)"] -->|"OnLoopAsync"| Q
  D["DB 완료 콜백<br/>(저장·보상)"] -->|"커맨드로 되돌림"| Q
  Q --> L{{"게임 루프(틱 안)<br/>RunTick"}}
  L -->|"시야 패킷"| P["_publicPackets<br/>상한 16,384"]
  L -->|"전이 요청"| T["_transferRequests<br/>상한 256"]
  L -->|"저장 요청"| DB["DbOperationProcessor<br/>레인 3개"]
  P -->|"TakeOutboundAsync<br/>(이것도 커맨드)"| G["Gateway 링크 송신"]
  DB -->|"HTTP 왕복 후"| D
```

화살표를 따라가면 **월드로 들어오는 길은 `_commands` 하나뿐**이다. 읽기 요청(질의)도 이 길을 탄다. 12.3.3절에서 볼 `OnLoopAsync`가 그 문이다. 나가는 길은 목적에 따라 셋으로 나뉜다. 클라이언트에게 갈 바이트는 `_publicPackets`, 맵 전이 요청은 `_transferRequests`, DB에 쓸 것은 `DbOperationProcessor`다. 어느 쪽이든 **루프는 내놓고 기다리지 않는다.** 큐별 상한과 넘쳤을 때의 정책은 [배압과 상한 큐](../part6-concurrency/ch26-actor-queue-backpressure.md)에 표로 있다.

이 구조는 한 actor가 mailbox를 순차 처리하는 모델과 같다. 대안(공유 상태와 잠금, 맵당 actor, ECS와 잡 시스템)과의 비교는 `docs/game-loop.md`의 표가 정리해 두었고, 스레드 모델 전체는 [24장](../part6-concurrency/ch24-thread-model.md), 큐와 배압은 [26장](../part6-concurrency/ch26-actor-queue-backpressure.md)에서 깊이 다룬다.

---

## 12.3 코드 따라가기

![RunTick 한 번의 내부 순서. 측정 준비, 커맨드, NPC, 이동, 격자, 포털, 시야, 이상 관찰, 저장, 기록의 열 단계](../images/ch12-loop-pipeline.svg)

위 그림이 이 절의 지도다. 열 단계를 위에서 아래로 한 번 지나가는 것이 틱 한 번이고, 아래 소절은 그 순서대로 코드를 따라간다. 단계 번호는 그림의 번호다.

### 12.3.1 시작: `ExecuteAsync`

루프의 시작점은 `FieldRuntime`이 상속한 `BackgroundService`의 `ExecuteAsync`다. 호스트가 프로세스를 띄울 때 호출하고, 종료할 때 `token`을 취소한다.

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
- **1300행** 카탈로그(스킬 표, 전투 능력치 표, NPC 배치)를 읽는 `LoadCatalogsAsync`를 **기다리지 않고** 시작한다. `Observe`는 이 작업이 예외로 끝나면 로그를 남기는 확장 메서드다(`SharedObservability/ObservedTaskExtensions.cs:8-9`). DBWorker가 아직 안 떠 있어도 틱은 돈다. 카탈로그 읽기는 1초, 2초 간격으로 세 번 시도한 뒤 포기한다(`FieldRuntime.cs:961-1001`). NPC 배치는 읽은 뒤 `OnLoopAsync`로 루프에 넣는다(995행).
- **1301행** `PeriodicTimer`를 만든다. 주기는 `TickPeriod`, 곧 50ms다.
- **1302행** 취소 토큰을 필드에 보관한다. 주기 저장을 시작하는 곳(`BeginPeriodicSave`)은 `RunTick` 안에서 토큰을 인자로 받을 길이 없어서 이 필드를 쓴다.
- **1303행** 이 서버의 심장이다. `WaitForNextTickAsync(token)`은 다음 틱이 올 때까지 **스레드를 점유하지 않고** 기다린다. 틱이 오면 `true`를 돌려주고, 타이머가 해제되면 `false`, 토큰이 취소되면 `OperationCanceledException`을 던진다. 마지막 경우가 종료 경로다(12.6절).
- **1305행** 시각은 `_time.GetTimestamp()`로 얻는다. `TimeProvider`를 주입받아 쓰므로 단위 테스트는 `FakeTimeProvider`로 시간을 직접 흘리며 `RunTick`을 부를 수 있다.

왜 `Task.Delay(50)`을 반복하거나 `System.Threading.Timer`를 쓰지 않았을까. 세 방식을 비교하면 `PeriodicTimer`를 고른 이유가 보인다.

| 방식 | 주기 | 겹침 | 놓친 틱 |
| --- | --- | --- | --- |
| `while { 일; await Task.Delay(50); }` | 50ms **+ 일한 시간 + 깨어나는 지연**. 주기가 밀려 흐른다 | 없다 | 개념 없음 |
| `System.Threading.Timer` 콜백 | 일정하다 | 콜백이 아직 도는 중에 다음 콜백이 **겹쳐 실행될 수 있다**. 잠금이 필요해진다 | 겹쳐서 실행됨 |
| `PeriodicTimer` + `await` (이 서버) | 일정하다(일한 시간과 무관) | 없다(`await` 한 곳) | **쌓지 않고 하나만 기억한다** |

세 번째 줄이 이 서버가 원하는 성질이다. 주기는 일한 시간과 무관하게 일정하고, 틱은 절대 겹치지 않으며, 과부하일 때 틱이 쌓여 폭주하지 않는다. 마지막 성질은 12.4절에서 실험으로 본다.

> **한 스레드인가?** "한 스레드가 루프를 돈다"는 정확히는 **한 번에 한 스레드만** 돈다는 뜻이다. `await` 뒤의 코드는 ASP.NET Core에서 동기화 컨텍스트가 없으므로 스레드풀 스레드에서 이어지고, 틱마다 다른 스레드일 수 있다. `RunTick`은 한 번 시작하면 끝까지 동기로 달려 다음 `await`에 닿을 때까지 다른 틱과 겹치지 않는다. 그래서 월드 상태에 잠금이 필요 없다. 반대로 **특정 스레드에 묶인 자료**(스레드 정적 변수 등)는 쓸 수 없다. 12.4절의 실험 루프로 스레드 번호를 찍어 보면 같은 번호(5번)가 나왔지만, 이것은 우연이고 보장이 아니다(24장의 실험에서는 한가한 프로세스에서도 번호가 바뀌었다). 이 책이 "한 스레드"라는 말을 어떻게 정리해 쓰는지는 [24.2.5](../part6-concurrency/ch24-thread-model.md#2425-1213장과의-관계-단일-스레드가-아니라-상호-배제된-직렬-실행)에 있다.

### 12.3.2 단계 1: 측정 준비

`RunTick`의 첫 부분은 월드를 건드리기 전에 **지금 이 틱이 얼마나 늦었는지**를 계산하고 바깥에 알릴 값을 갱신한다.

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
```
*`FieldServer/World/FieldRuntime.cs:1313-1322`*
- **1317행** 밀린 정도(`delay`)는 `직전 틱 시작부터 이번 틱 시작까지의 간격 - 주기`다. 첫 틱은 비교 대상이 없으므로 0이다.
- **1316행 주석**이 중요한 설계 결정을 담고 있다. "절대 예정 시각"을 따로 유지하면 안 된다. `PeriodicTimer`는 놓친 틱을 쌓지 않으므로 `다음 예정 += 50ms`로 계산하면 한 번 크게 밀린 뒤 **영원히 어긋난 값**이 나온다. 인접 틱 간격으로 재면 한 번 밀린 뒤 스스로 원래 값으로 돌아온다. 이 선택은 12.4절 실험에서 그대로 확인된다.
- **1320행** 마지막 틱 시작 시각을 `Interlocked.Exchange`로 기록한다. 이 값은 **루프 밖**의 헬스체크 스레드가 읽는다. 루프가 멈추면 이 값이 늙는 것이 곧 장애 신호다(12.3.8절).
- **1322행** 접속 캐릭터 수를 지표용 변수에 **밀어 넣는다**(`RecordCharacters`). 루프가 값을 쓰고 지표 수집 스레드가 `Volatile.Read`로 읽는 방식이라, 수집 스레드가 월드 자료구조(딕셔너리)를 들여다보는 일이 없다. 큐 깊이는 예전에는 여기서 함께 밀어 넣었다(비우기 전 값). 그 방식은 루프가 멈추면 게이지가 낡아 큐가 8,192건 쌓여도 0이었으므로, 지금은 `ExecuteAsync`가 `ObserveLoop`로 **읽는 순간** 큐의 `Count`를 세게 했다(26장 26.3.13절). 마지막 틱의 나이도 `field.tick.age`로 내보낸다.

### 12.3.3 단계 2: 커맨드 — 월드로 들어오는 유일한 문

이제 큐를 비운다.

```csharp
        var processedCommands = 0;
        while (_commands.TryDequeue(out var command)) { RunCommand(command); processedCommands++; }
```
*`FieldServer/World/FieldRuntime.cs:1324-1325`*
한 줄이지만 이 서버에서 가장 많은 일이 여기서 일어난다. 이동 입력, 공격, 스킬, 입장과 퇴장, 저장 완료의 반영이 모두 `_commands`의 `Action`이다. 큐에 일감이 어떻게 들어오는지부터 보자. 이동 입력이 가장 단순한 예다.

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
- **123행** 큐가 8,192개 이상이면 **받지 않고 거절**하고 센다(`ReportRejected`). 루프가 50ms마다 큐를 비우므로 이보다 쌓였다면 이미 감당하지 못하는 상태라는 것이 코드 주석(17행)의 논리다.
- **124행** 시각은 **큐에 넣는 순간** 읽는다. 입력 빈도 제한(30개/초)은 처리 시각이 아니라 **도착 시각**으로 판정해야 하기 때문이다. 만약 처리 시각을 쓰면 루프가 잠깐 밀렸을 때 도착이 몰린 입력이 한꺼번에 "초당 30개 초과"로 오판된다.
- **125~130행** 일감은 클로저다. 검증(주인 Gateway, 세션, route epoch 일치)을 **큐에 넣을 때가 아니라 실행할 때** 한다. 큐에서 기다리는 사이 캐릭터가 나갔거나 다른 Gateway로 인계됐을 수 있기 때문이다. 월드 상태를 읽는 코드는 항상 루프 안에서만 돌아야 하므로, 검사도 루프 안으로 가져간다.
- **함수 주석(113~120행)** 은 이 모양이 되기까지의 사연이다. 예전에는 수신 루프가 입력 하나를 넣고 게임 루프가 처리해 줄 때까지 **기다렸다.** 그 결과 한 틱에 입력 하나, 곧 맵 전체가 초당 20건이라는 상한이 생겼다([성능 기준선 4.1절](../../docs/performance-baseline.md)). 이동 입력은 돌려줄 답이 없으므로 기다릴 이유가 없었다. 수신 스레드는 이 함수를 부르고 곧바로 다음 패킷을 읽는다(`FieldGameServer.cs:96-104`).

답이 필요한 요청은 다른 문으로 들어온다. `OnLoopAsync`다.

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
- **1410행** `TaskCompletionSource`에 `RunContinuationsAsynchronously`를 준다. 이 옵션이 없으면 루프가 `SetResult`를 부르는 순간 **호출자의 `await` 뒤 코드가 루프 안에서 곧바로 이어진다.** 임의의 호출자 코드가 게임 루프 안에서 도는 셈이고, 그 코드가 오래 걸리거나 기다리면 틱이 멈춘다. 옵션을 주면 `SetResult`는 이어질 코드를 스레드풀에 맡기고 즉시 돌아온다.
- **1411~1416행** 큐가 가득 찼으면 호출자에게 **예외로 알린다.** 이동 입력과 달리 이쪽은 돌려줄 길이 있으므로 조용히 버리지 않는다.
- **1417행** 일감을 `try/catch`로 감싸 결과나 예외를 `completion`에 넣는다. 호출자의 일감이 던진 예외가 루프를 건드리지 않고 호출자에게 돌아간다.
- **1418행** `WaitAsync(token)`은 호출자가 **기다리기를 그만두게** 할 뿐 큐에 들어간 일감을 **취소하지 않는다.** HTTP 요청이 시간 초과로 끊겨도 이미 큐에 넣은 일감은 루프가 그대로 실행한다. 호출자는 포기했는데 월드는 바뀌어 있는 경우다. 10장의 `JoinAsync`에서 "응답은 사라졌지만 등록은 남은" 입장을 lease 만료가 정리해 주는 이유가 이것이다.
- **1407행 주석**의 마지막 문장도 놓치기 쉽다. 저장 완료 같은 **내부 콜백은 이 함수를 거치지 않고 `_commands.Enqueue`를 직접 부른다**(1362행, 1365행). 그래서 외부 요청이 큐를 가득 채워도 내부 완료는 거절되지 않는다. 거절되면 "저장 중" 표시가 영영 풀리지 않는 캐릭터가 생기므로 일부러 만든 비대칭이다.

일감 하나가 던지는 예외는 `RunCommand`가 막는다.

```csharp
    private void RunCommand(Action command)
    {
        try { command(); }
        catch (Exception exception)
        {
            _metrics.CommandFailed();
            _logger.LogError(exception, "Field command failed.");
        }
    }
```
*`FieldServer/World/FieldRuntime.cs:1380-1388`*
실패한 커맨드는 로그와 `field.command.failed` 지표에 남기고 **다음 커맨드로 간다.** 이 한 줄(`try { command(); } catch`)이 "일감 하나의 실패가 루프 전체를 멈추면 안 된다"는 규칙의 구현이다. 단위 테스트 하나가 이것을 보증한다(12.5절).

마지막으로 비우는 방식을 보자. 1325행은 `while (_commands.TryDequeue(...))`다. **큐가 빌 때까지** 돈다. 비우는 도중에 스레드풀의 `await` 뒤 코드가 새 일감을 넣으면 그것도 같은 틱에서 처리된다. 틱마다 처리할 커맨드 수에 **상한이 없다**는 뜻이고, 시간 상한도 없다. 큐 상한(8,192)이 간접적인 상한 노릇을 할 뿐이다. 12.7절에서 다시 짚는다.

### 12.3.4 단계 3~5: 월드 갱신 `FieldWorld.Tick`

커맨드를 다 비웠으면 월드를 한 걸음 움직인다. 1326행의 `_world.Tick(...)` 한 줄이 아래 함수를 부른다.

```csharp
    public void Tick(long timestamp)
    {
        foreach (var npc in _npcs.Values)
        {
            npc.Tick(timestamp);
            // 죽은 NPC는 격자에서 빼 둔다. 그러면 시야 계산이 살아 있는 NPC만 후보로 본다.
            if (npc.Alive) _npcGrid.Place(npc.NpcId, npc.MapId, npc.X, npc.Y);
            else _npcGrid.Remove(npc.NpcId);
        }

        foreach (var player in _players.Values)
        {
            player.ExpireBuffs(timestamp);
            if (player.Dead || _time.GetElapsedTime(player.LastInputTimestamp, timestamp) > InputExpiry || (player.DirectionX == 0 && player.DirectionY == 0)) continue;
            var scale = player.DirectionX != 0 && player.DirectionY != 0 ? 0.70710678f : 1f;
            // 한 tick에 나아가는 거리는 능력치 표의 초당 이동 속도에서 온다. 이동 속도 버프가 백분율로 더해진다.
            var distance = player.MoveSpeed * (float)TickPeriod.TotalSeconds * (1f + player.BuffValue(SkillBuffKind.MoveSpeed) / 100f) * scale;
            var x = player.X + player.DirectionX * distance;
            var y = player.Y + player.DirectionY * distance;
            if (MapCatalog.IsWalkable(player.MapId, x, player.Y)) player.MoveTo(x, player.Y);
            if (MapCatalog.IsWalkable(player.MapId, player.X, y)) player.MoveTo(player.X, y);
        }

        // 위치가 확정된 뒤에 격자를 갱신한다. 섹터를 넘지 않은 이동은 여기서 아무 일도 하지 않는다.
        foreach (var player in _players.Values) _playerGrid.Place(player.Admission.CharacterId, player.MapId, player.X, player.Y);
    }
```
*`FieldServer/World/FieldWorld.cs:89-114`*
- **91~97행(단계 3)** NPC를 먼저 갱신한다. `FieldNpc.Tick`이 순찰 이동과 사망한 NPC의 리스폰을 처리한다(`FieldNpc.cs:37-59`). 갱신 뒤 살아 있으면 격자에 위치를 놓고, 죽었으면 격자에서 뺀다. 그러면 시야 계산이 살아 있는 NPC만 후보로 본다.
- **99~110행(단계 4)** 플레이어를 하나씩 이동시킨다. 먼저 버프 만료를 정리하고(101행), 102행의 세 조건 중 하나라도 맞으면 이번 틱은 이동하지 않는다. 죽었거나, **마지막 입력으로부터 250ms(`InputExpiry`)가 지났거나**, 방향이 (0, 0)이다.
- **103행** 대각선 이동은 `0.70710678`(1/√2)을 곱해 속도를 정규화한다. 정규화하지 않으면 두 축으로 각각 12px을 가므로 대각선이 직선보다 41% 빨라진다.
- **105행** 한 틱의 이동 거리는 `속도 x 50ms x (1 + 버프%) x 대각선 보정`이다. 틱 길이가 식에 상수로 들어 있다. **실제로 흐른 시간은 어디에도 곱하지 않는다.** 이것이 고정 틱의 정의다.
- **108~109행** 축을 나눠서 이동한다. x 방향으로 갈 수 있으면 x만 가고, y 방향으로 갈 수 있으면 y만 간다. 벽에 비스듬히 부딪혀도 벽을 따라 미끄러지고, 막힌 축만 멈춘다. 단위 테스트가 이것을 고정한다(아래).
- **113행(단계 5)** 위치가 확정된 **뒤에** 격자를 한 번에 갱신한다. 섹터를 넘지 않은 이동은 격자가 아무 일도 하지 않으므로 대부분의 틱에서 이 줄은 싸다.

입력 유효기간의 의미를 다시 짚자. 클라이언트가 "오른쪽"을 한 번 보내면 서버는 그 방향을 **최대 250ms(5틱) 동안** 유지한다. 250ms 안에 다음 입력이 오지 않으면 멈춘다. 클라이언트는 키를 누르는 동안 입력을 주기적으로 다시 보내야 한다(15장). 서버가 1초쯤 멈췄다 깨어나면 그 사이 쌓인 입력은 도착 시각이 오래돼서 **한 걸음도 못 가고 멈춘다.** 이것이 시각 기준 규칙과 틱 기준 규칙이 섞인 결과이며 12.4.3절에서 다시 다룬다.

단위 테스트가 이 규칙들을 고정한다. 대각선 정규화와 250ms 경계를 보자.

```csharp
    [Fact]
    public void Tick_대각선_이동은_한_축_거리를_정규화한다()
    {
        var (world, time, player) = Spawn();
        var now = time.GetTimestamp();
        Move(world, now, 1, 1);

        world.Tick(now);

        // 정규화하지 않으면 축마다 12씩 움직여 대각선이 직선보다 빨라진다.
        Assert.Equal(1312f + Diagonal, player.X, 0.001f);
        Assert.Equal(896f + Diagonal, player.Y, 0.001f);
    }
```
*`tests/UnitTests/FieldWorldTickTests.cs:28-40`*
```csharp
    [Fact]
    public void Tick_입력이_250ms를_넘게_끊기면_멈춘다()
    {
        var moving = Spawn();
        Move(moving.World, moving.Time.GetTimestamp(), 1, 0);
        moving.Time.Advance(TimeSpan.FromMilliseconds(250));
        moving.World.Tick(moving.Time.GetTimestamp());
        Assert.Equal(1312f + FieldWorld.TickMoveDistance, moving.Player.X, 0.001f);

        var stopped = Spawn();
        Move(stopped.World, stopped.Time.GetTimestamp(), 1, 0);
        stopped.Time.Advance(TimeSpan.FromMilliseconds(251));
        stopped.World.Tick(stopped.Time.GetTimestamp());
        Assert.Equal(1312f, stopped.Player.X, 0.001f);
    }
```
*`tests/UnitTests/FieldWorldTickTests.cs:55-69`*
두 번째 테스트는 경계가 정확히 어디인지 보여 준다. 마지막 입력으로부터 **250ms**가 지난 틱은 아직 움직이고(+12), **251ms**가 지난 틱은 멈춘다. `FakeTimeProvider`로 시간을 1ms 단위로 흘릴 수 있어서 가능한 시험이다. 시계를 주입받는 설계의 효용이다.

플레이어 순회 순서(`Dictionary`의 열거 순서)는 결과에 영향을 주지 않는다. 이 서버에는 **플레이어끼리의 충돌이 없기** 때문이다. 순서가 결과를 바꾸는 곳은 플레이어와 NPC 사이인데 이는 "NPC 먼저, 플레이어 나중"으로 고정되어 있다.

### 12.3.5 전투는 틱의 어디에 있나

여기서 흔한 설명과 **코드가 다른 곳**을 바로잡아야 한다. "틱 안에서 명령을 처리하고, 이동하고, 전투하고, NPC를 움직이고, 시야를 보낸다"고 설명하기 쉽다. 코드를 따라가 보면 `RunTick`에는 **전투라는 별도 단계가 없다.** 공격과 스킬은 클라이언트가 보낸 요청이고, 요청은 커맨드이므로 **단계 2(커맨드 비우기) 안에서** 처리된다. 그리고 NPC 갱신(단계 3)은 플레이어 이동(단계 4)보다 **앞**이다. 실제 순서는 그림의 열 단계가 맞다.

공격이 처리되는 모습을 보자.

```csharp
    private async Task AttackNpcAsync(string admissionId, PlayerState player, long npcId, CancellationToken token)
    {
        var kill = await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player || player.Dead || player.Transferring) return null;
            var now = _time.GetTimestamp();
            // 쿨다운·대상·사거리에서 걸린 공격을 세어 둔다. 정상 클라이언트는 이런 요청을 거의 보내지 않는다.
            if (!player.AttackReady(now)) { player.Anomalies.RecordRejectedAttack(now); return null; }
            if (!_world.TryGetNpc(npcId, out var npc) || npc.MapId != player.MapId || !npc.Alive) { player.Anomalies.RecordRejectedAttack(now); return null; }
            var dx = npc.X - player.X;
            var dy = npc.Y - player.Y;
            if (dx * dx + dy * dy > player.AttackRange * player.AttackRange) { player.Anomalies.RecordRejectedAttack(now); return null; }

            player.StartAttackCooldown(now);
            return Strike(player, npc, player.Attack, now);
        }, token);

        if (kill is not null) await GrantKillRewardAsync(admissionId, player, kill, token);
    }
```
*`FieldServer/World/FieldRuntime.cs:252-270`*
- **254행** `OnLoopAsync` 안의 클로저는 **루프 안에서 단계 2에 실행**된다. 쿨다운(259행), 대상 존재(260행), 사거리(261~263행)를 검사하고, 걸리면 `Anomalies.RecordRejectedAttack`으로 센 뒤 버린다. 정상 클라이언트는 이런 요청을 거의 보내지 않으므로 이 숫자가 곧 치팅 관찰값이다(`ReportAnomalies`, 12.3.6절).
- **256행** 두 번째 확인이다. `_world.TryGet(...)`과 `current != player`로 이 `PlayerState`가 지금도 월드에 있는 그 객체인지 다시 본다. 이 함수가 바로 앞에서 한 번 `OnLoopAsync`를 거쳐 `player`를 얻었는데(`FieldRuntime.cs:137-140`), 두 `OnLoopAsync` 사이에 틱이 흘러 캐릭터가 나갔을 수 있어서다.
- **266행** 피해 계산과 반격은 `Strike`가 한다.

```csharp
    /// <summary>Field 루프에서만 호출한다. NPC에 피해를 넣고, 살아 있으면 반격을 받는다. 처치했으면 처치 정보를 돌려준다.</summary>
    private Kill? Strike(PlayerState player, FieldNpc npc, int attackPower, long timestamp)
    {
        var dealt = npc.TakeDamage(CombatFormula.Damage(attackPower, npc.Type.Defence), timestamp);
        if (dealt == 0) return null;
        if (npc.Alive) { Retaliate(player, npc, timestamp); return null; }
        return new Kill(npc.NpcId, npc.Type, npc.DeathSequence);
    }

    /// <summary>NPC는 맞았을 때만 반격한다. 추적·선공 AI는 넣지 않는다.</summary>
    private void Retaliate(PlayerState player, FieldNpc npc, long timestamp)
    {
        if (!npc.TryBeginAttack(timestamp)) return;
        player.ApplyDamage(CombatFormula.Damage(npc.Type.Attack, player.Defence), _time.GetUtcNow().ToUnixTimeMilliseconds(), out var died);
        if (died) OnPlayerDied(player, npc.NpcId);
    }
```
*`FieldServer/World/FieldRuntime.cs:272-287`*
피해를 넣은 NPC가 살아 있으면 **같은 커맨드 안에서 즉시 반격**한다(277행, `Retaliate`). NPC의 반격은 NPC 갱신 단계가 아니라 **맞은 순간**에 일어난다. NPC에는 추적·선공 AI가 없고(281행 주석), 틱의 NPC 단계는 순찰과 리스폰만 한다. 처치하면 `Kill` 정보를 돌려주고, 보상은 틱 밖에서 DB로 요청한다(`GrantKillRewardAsync`, 19장에서 다룬다).

여기서 코드만 읽고 알 수 있는 비용이 하나 있다. 공격 요청 하나가 `OnLoopAsync`를 **두 번** 지난다. 한 번은 세션과 캐릭터를 확인하려고(`QueueClientPacketAsync`), 한 번은 공격을 처리하려고(`AttackNpcAsync`). `OnLoopAsync`는 호출할 때마다 다음 틱의 커맨드 단계를 기다린다. 두 번째 호출이 같은 틱의 비우기 도중에 들어갈 가능성도 있지만, 보통은 다음 틱이다. 그러므로 공격 하나가 서버 안에서 **1~2틱(대략 25~100ms)** 기다릴 수 있다고 읽힌다. 이것은 코드에서 도출한 추론이고 직접 재지는 않았다. `OnLoopAsync` 왕복을 줄이는 구조는 26장에서 다시 만난다.

### 12.3.6 단계 6~8: 포털, 시야 발행, 이상 관찰

월드 갱신 뒤에는 세 가지 일이 이어진다. 먼저 포털이다.

```csharp
        foreach (var player in _world.Players)
        {
            if (player.Transferring || player.Dead || !MapCatalog.TryGetPortal(player.MapId, player.X, player.Y, out var portal)) continue;
            // 상한을 넘겼으면 전이를 시작하지 않는다. 시작해 두고 요청을 버리면 플레이어가 전이 상태에 갇힌다.
            if (_transferRequests.Count >= MaxPendingTransferRequests) { ReportRejected("transfer request"); continue; }
            if (!player.BeginTransfer()) continue;
            _transferRequests.Enqueue((new FieldTransferRequest { TransferId = Guid.NewGuid().ToString("N"), SessionId = player.Admission.SessionId, AdmissionId = player.Admission.AdmissionId, RouteEpoch = player.RouteEpoch, SourceMapId = player.MapId, TargetMapId = portal.TargetMapId, TargetX = portal.TargetX, TargetY = portal.TargetY }, _time.GetTimestamp()));
        }
```
*`FieldServer/World/FieldRuntime.cs:1327-1334`*
포털 위에 선 캐릭터는 맵 전이를 시작한다. 18장에서 상세히 다룰 것이므로 여기서는 **검사 순서**만 본다. 1331행이 큐 상한을 먼저 확인하고, 1332행의 `BeginTransfer()`가 그 **다음**이다. 코드 주석(1330행)이 이유를 말한다. "시작해 두고 요청을 버리면 플레이어가 전이 상태에 갇힌다." 상태를 바꾸는 일과 요청을 내놓는 일이 한 쌍이면, **실패할 수 있는 쪽을 먼저** 검사해야 한다.

다음은 틱 카운터와 시야 발행이다. 1335행에서 `_tick`을 올리고, 1338행에서 `_tick % AoiIntervalTicks == 0`일 때만 `PublishVision`을 부른다. 기본값 2이므로 **두 틱(100ms)에 한 번** 시야가 나간다.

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
- **1431~1438행** 세션마다 **아직 Gateway가 가져가지 않은 패킷 수**(`_pendingBySession`)를 본다. 24개(`MaxPendingAoiPacketsPerSession`) 이상 밀려 있으면 그 세션은 이번 주기를 통째로 건너뛴다. 느린 클라이언트 하나가 맵 전체의 메모리를 불리는 것을 막는 배압이다.
- **1433~1434행 주석** 건너뛴 세션은 **시야 기억을 갱신하지 않았으므로**, 다음 주기가 그동안의 변화를 한 번에 담는다. 오래된 위치 변화가 최신 하나로 합쳐지는 자리다.
- **1440행** 실제 계산과 직렬화는 `AoiPublisher.Publish`가 한다(16장). 결과 바이트는 `QueuePublic`이 `_publicPackets`에 놓는다.

`QueuePublic`은 바이트 버퍼 관리가 흥미롭다.

```csharp
    private void QueuePublic<T>(PlayerState player, T message, PacketId packetId) where T : PacketBase
    {
        if (_publicPackets.Count >= MaxPendingPublicPackets) { ReportRejected("public packet"); return; }
        // 프레임 상한을 넘는 패킷은 버린다. 예전에는 여기서 예외가 나 그 맵의 링크 전체가 끊겼다.
        // 나눠 보내는 것은 만드는 쪽(AoiPublisher)의 몫이고, 여기는 그것이 실패했을 때의 마지막 방어선이다.
        if (!_publicFrame.TryWrite(message, (ushort)packetId, out var frame))
        {
            _metrics.PacketOversized();
            _logger.LogError("Dropped an oversized packet. Id={PacketId}", packetId);
            return;
        }

        // 직렬화 버퍼는 게임 루프 하나만 쓰므로 계속 되쓰고, 큐에 실을 사본만 풀에서 빌린다.
        // 빌린 배열은 요청한 길이보다 클 수 있어 길이를 함께 들고 다닌다 — 링크로는 그 길이만 나간다.
        var buffer = ArrayPool<byte>.Shared.Rent(frame.Length);
        frame.Span.CopyTo(buffer);
        _metrics.SnapshotSent(frame.Length);
        _pendingBySession[player.Admission.AdmissionId] = _pendingBySession.GetValueOrDefault(player.Admission.AdmissionId) + 1;
        _publicPackets.Enqueue(new RoutedPublicPacket(player.Admission.GatewayInstanceId, player.Admission.SessionId,
            player.Admission.AdmissionId, player.RouteEpoch, buffer, frame.Length, _time.GetTimestamp()));
    }
```
*`FieldServer/World/FieldRuntime.cs:1479-1499`*
- **1481행** 전체 큐가 16,384개를 넘으면 버리고 센다. 세션당 24개 제한이 있으므로 이 값은 **전체 안전망**이다.
- **1484~1489행** 한 프레임에 담기지 않는 패킷은 버리고 `field.packet.oversized`를 올린다. 코드 주석(1482행)에 사연이 있다. 예전에는 여기서 예외가 나서 **그 맵의 링크 전체가 끊겼다.** 지금은 만드는 쪽(`AoiPublisher`)이 나눠 보내고, 여기는 마지막 방어선이다.
- **1493~1494행** 직렬화 버퍼(`_publicFrame`)는 루프 하나만 쓰므로 계속 되쓰고, 큐에 실을 **사본만** 풀(`ArrayPool`)에서 빌린다. 틱마다 새 배열을 만들면 GC가 일을 하기 때문이다. 빌린 배열은 보낸 쪽이 쓰고 곧바로 반납한다(`FieldGameServer.cs:184-199`).

이제 만들어 둔 바이트를 **누가 어떻게 가져가는지** 보자. 가져가는 쪽은 Gateway 링크의 송신 루프다.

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
```
*`FieldServer/Networking/FieldGameServer.cs:137-157`*
여기에 **두 번째 `PeriodicTimer`**가 있다. 링크마다 `TickPeriod`(50ms)로 도는 자기 타이머를 갖고, 틱마다 `TakeOutboundAsync`를 부른다. 이 함수는 `OnLoopAsync(...)`의 래퍼이므로(`FieldRuntime.cs:1012-1013`) **가져가는 일도 커맨드**다. 두 가지가 따라 나온다.

1. 송신 루프의 타이머는 게임 루프의 타이머와 **위상이 맞춰져 있지 않다.** 가져가기 커맨드는 다음 게임 틱의 단계 2에서 실행된다.
2. 따라서 틱 N의 끝에서 만들어진 시야 패킷은 대체로 **틱 N+1의 단계 2**에서 링크에 건너간다. 만든 뒤 가져갈 때까지 **약 한 틱(50ms)**이 걸린다고 읽힌다(맨 위 타임라인 그림의 점선 화살표).

송신 루프 전체는 `try`/`catch`로 감싸여 있다. 이전 코드는 `SendAsync`가 예외를 던지면 이 작업만 조용히 죽고, 수신 쪽은 Gateway의 핑에 계속 답하는 **침묵하는 링크**가 될 수 있었다. 지금은 취소가 아닌 예외를 경고 로그로 남기고 `linkCancellation.Cancel()`로 링크를 닫는다. 수신 루프도 같은 토큰을 쓰므로 함께 멈추고, Gateway가 다시 연결한다.

입력이 서버 안에서 반영되기까지 들이는 시간을 합쳐 보면 입력 대기(0~50ms), 시야 발행 대기(0~100ms), 가져가기(약 50ms)가 겹친다. [성능 기준선](../../docs/performance-baseline.md)이 측정한 이동 왕복 p50 111~127ms는 이 구성과 모순되지 않는다. 다만 위 분해는 코드에서 도출한 것이고 단계마다 따로 재지는 않았다.

세 번째 일은 이상 관찰이다(1339행). 사람답지 않은 흔적(거절된 공격 수, 입력 빈도)을 로그와 지표로 남기고, 사람이 볼 수 있는 검토 목록에도 올린다. 여기서 눈여겨볼 곳은 **기다리지 않는** 방식이다.

```csharp
    private void ReportAnomalyToReviewQueue(int worldId, long accountId, long characterId, string kind)
        => Task.Run(async () =>
        {
            var request = new AnomalyReportRequest { WorldId = worldId, AccountId = accountId, CharacterId = characterId, Kind = kind };
            if (!await _dbWorker.ReportAnomalyAsync(request, CancellationToken.None))
                _logger.LogWarning("Anomaly report was not stored. Character={CharacterId} Kind={Kind}", characterId, kind);
        }).Observe(_logger, "anomaly report");
```
*`FieldServer/World/FieldRuntime.cs:1469-1475`*
`Task.Run`으로 스레드풀에 던지고 `Observe`로 실패만 로그에 남긴다. 루프는 결과를 기다리지 않는다. 틱 안에서 HTTP를 `await`하면 DBWorker가 느려질 때 맵 전체가 같이 느려지기 때문이다. 대가도 있다. 이상 신고가 쏟아지면 `Task.Run`이 틱마다 스레드풀 작업을 만든다. 상한이 없는 `Task.Run`은 12.7절의 약점 목록에 올라 있다.

### 12.3.7 단계 9: 주기 저장은 틱을 막지 않는다

틱의 아홉 번째 일은 5초마다 캐릭터의 위치와 HP를 DB에 저장하는 일을 **시작**하는 것이다. "시작"이라는 말이 중요하다. 루프는 저장이 끝나기를 기다리지 않는다.

```mermaid
sequenceDiagram
  autonumber
  participant L as 게임 루프
  participant W as 월드(PlayerState)
  participant Q as 저장 레인(DbOperationProcessor)
  participant D as DBWorker
  L->>W: CollectDueSaves (저장할 차례인 캐릭터 고르기)
  Note over W: 차례를 먼저 다음 주기로 옮긴다
  L->>Q: SaveAsync 큐에 넣기 (기다리지 않음)
  Note over L: 틱의 나머지를 계속 진행
  Q->>D: HTTP runtime/save (소비자 스레드)
  D-->>Q: 결과
  Q-->>L: _commands.Enqueue(CompleteSave)
  Note over L: 다음 틱의 단계 2에서<br/>Saved/SaveFailed 반영
```

코드를 따라가자. 먼저 "누구를 저장할 차례인가"를 고르는 곳이다.

```csharp
    public void CollectDueSaves(long timestamp, List<(PlayerState Player, PlayerSave Save)> due)
    {
        foreach (var player in _players.Values)
        {
            if (!player.IsSaveDue(timestamp)) continue;
            player.ScheduleSave(timestamp, _saveInterval);
            if (player.TryBeginSave(out var save)) due.Add((player, save));
        }
    }
```
*`FieldServer/World/FieldWorld.cs:53-61`*
- **57행** 저장 시각이 안 됐으면 건너뛴다.
- **58행** 저장을 시작하기 **전에** 차례를 다음 주기로 옮긴다. 주석(50~52행)이 이유를 말한다. DB가 느려도 주기가 밀리지 않게 하려는 것이다. 저장이 끝난 뒤에 다음 차례를 잡으면 DB가 느려질수록 저장이 점점 늦어진다.
- **59행** `TryBeginSave`는 이미 저장 중이면(`Saving`) `false`를 준다. 한 캐릭터의 저장은 **동시에 하나만** 진행된다. 느린 DB가 같은 캐릭터의 저장을 쌓아 올리지 않는다.

시작과 완료는 이렇게 이어진다.

```csharp
    private void BeginPeriodicSave(PlayerState player, PlayerSave save, CancellationToken token)
    {
        var admissionId = player.Admission.AdmissionId;
        _savesInFlight[admissionId] = PersistAsync(player, save, token, tracksInFlight: true);
    }
```
*`FieldServer/World/FieldRuntime.cs:1351-1355`*
```csharp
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

    private void CompleteSave(PlayerState player, PlayerSave save, RuntimeData? runtime, bool tracksInFlight, CancellationToken token)
    {
        if (runtime is not null) player.Saved(runtime, save);
        else player.SaveFailed();
        if (tracksInFlight) _savesInFlight.Remove(player.Admission.AdmissionId);
        // 주기 저장 도중 사망·부활했다면 그 결과는 앞 저장에 없으므로, 바로 최신 상태를 한 번 더 보낸다.
        if (player.UrgentSavePending && player.TryBeginSave(out var urgent)) BeginPeriodicSave(player, urgent, token);
    }
```
*`FieldServer/World/FieldRuntime.cs:1357-1378`*
- **1354행** `PersistAsync`가 돌려준 `Task`를 `_savesInFlight`에 **보관**한다. 기다리지는 않지만 잃어버리지도 않는다. 캐릭터가 나갈 때 `SaveAndReleaseAsync`가 이 `Task`를 기다려서 진행 중인 저장이 끝난 뒤 마지막 저장을 하게 한다(1396행). 저장 둘이 겹쳐 오래된 값이 새 값을 덮어쓰는 일을 막는다.
- **1359행** `_dbWorker.SaveAsync`는 `DbOperationProcessor`의 저장 레인(`DbLane.Save`)에 일감을 넣는다. 가득 찼으면 곧바로 `Overloaded`를 돌려주므로 틱이 막히지 않는다.
- **1362행, 1365행** 성공하든 실패하든 결과는 `_commands.Enqueue`로 **루프에 되돌려** `CompleteSave`가 반영한다. DB 응답을 처리하는 스레드풀 스레드는 월드를 건드리지 않는다. 결과를 월드에 쓰는 일은 루프 안의 몫이다.
- **1377행** 저장하는 사이 사망이나 부활이 있었다면 앞 저장에는 그 결과가 없으므로 곧바로 한 번 더 저장한다.

저장 시점은 캐릭터마다 흩어 놓는다.

```csharp
    public static TimeSpan SaveOffset(long characterId, TimeSpan interval)
    {
        var intervalMilliseconds = (ulong)interval.TotalMilliseconds;
        var spread = ((ulong)characterId * 2654435761UL) % intervalMilliseconds;
        return TimeSpan.FromMilliseconds(spread);
    }
```
*`FieldServer/World/PlayerState.cs:287-292`*
`2654435761`은 곱셈 해시에 흔히 쓰는 상수(2^32를 황금비로 나눈 값)다. 캐릭터 번호에 곱해 5,000ms로 나눈 나머지를 **첫 저장까지의 시간**으로 삼는다. 연속된 번호의 캐릭터들도 5초 안에 퍼진다. 단위 테스트가 이 성질을 고정한다.

```csharp
    [Fact]
    public void 연속_캐릭터의_첫_저장은_어느_50ms_창에도_20명_이상_몰리지_않는다()
    {
        var buckets = Enumerable.Range(1, 200)
            .Select(id => (int)(PlayerState.SaveOffset(id, SaveInterval).TotalMilliseconds / 50))
            .GroupBy(bucket => bucket)
            .Select(group => group.Count());

        Assert.All(buckets, count => Assert.InRange(count, 1, 19));
    }
```
*`tests/UnitTests/FieldWorldSaveScheduleTests.cs:14-23`*
번호 1~200으로 직접 계산해 보면 5초(100개의 50ms 칸) 중 65칸에 퍼지고 한 칸에 최대 5명이다(번호 1~500이면 98칸, 최대 9명). 테스트의 기준(어느 칸에도 20명 미만)은 이보다 느슨하다. "고르게"가 아니라 "몰리지 않게"가 정확한 표현이다. 이 분산에는 사연이 있다. 분산을 넣기 전에는 5초마다 **한 틱 안에서 200명분 저장을 한꺼번에 밀어 넣었고** 64칸짜리 큐가 즉시 차서 나머지가 거절됐다([성능 기준선](../../docs/performance-baseline.md)의 병목 기록). 지금은 분산에 더해 DB 큐를 입장·저장·콘텐츠 세 레인으로 나눠 두었다.

### 12.3.8 단계 10: 틱 시간을 재는 법

마지막 줄은 이번 틱의 기록이다.

```csharp
        // 음수 delay(타이머가 조금 일찍 깬 경우)는 밀린 것이 아니므로 0으로 본다.
        _metrics.RecordTick(_time.GetElapsedTime(tickStart), delay > TimeSpan.Zero ? delay : TimeSpan.Zero, processedCommands);
```
*`FieldServer/World/FieldRuntime.cs:1343-1344`*
`GetElapsedTime(tickStart)`는 **틱을 시작한 순간부터 지금까지**, 곧 `RunTick` 전체가 일한 시간(duration)이다. 1317행에서 구한 `delay`는 음수일 수 있다. 타이머가 조금 일찍 깨면 간격이 50ms보다 짧기 때문이다. 이것은 밀린 것이 아니므로 0으로 본다.

왜 둘로 나누어 재는가. 지표를 정의한 곳의 주석이 답한다.

```csharp
    /// <summary>
    /// 한 틱에서 "실제로 일한 시간"과 "예정보다 늦게 시작한 정도"를 나눠 잰다.
    /// duration이 짧은데 delay만 크면 원인은 이 루프 바깥(GC 일시정지·ThreadPool 기아·타이머 정밀도)이고,
    /// 둘이 함께 커지면 루프가 들어오는 일을 감당하지 못하는 것이다. 원인이 다르면 대응도 다르므로 따로 잰다.
    /// </summary>
    public void RecordTick(TimeSpan duration, TimeSpan delay, int commands)
    {
        _tickDuration.Record(duration.TotalSeconds);
        _tickDelay.Record(delay.TotalSeconds);
        _tickCommands.Record(commands);
    }
```
*`FieldServer/Infrastructure/FieldMetrics.cs:82-92`*
duration이 짧은데 delay만 크면 원인은 루프 **바깥**(GC 일시정지, 스레드풀 기아, 타이머 정밀도)이다. 둘이 함께 커지면 루프가 **들어오는 일을 감당하지 못하는** 것이다. 원인이 다르면 대응도 다르므로 따로 잰다. 이 구분이 기준선 문서의 결론을 갈랐다. 게임 루프는 틱당 114µs만 쓰는데도 이동 왕복이 느렸고, 그 원인은 루프가 아니라 요청을 루프에 직렬로 태우는 구조였다.

히스토그램의 칸 경계도 직접 정했다.

```csharp
    // 50ms 루프를 재는 히스토그램이라 기본 버킷(ms 기준 0~1000)이 전혀 맞지 않는다. 경계를 직접 준다.
    // 0.5ms부터 500ms까지 — 정상 틱(수 ms)과 완전히 밀린 틱(수백 ms)이 같은 그래프에서 보여야 한다.
    private static readonly InstrumentAdvice<double> TickSecondsAdvice = new()
    {
        HistogramBucketBoundaries = [0.0005, 0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.25, 0.5],
    };
```
*`FieldServer/Infrastructure/FieldMetrics.cs:15-20`*
기본 버킷은 밀리초 기준 0~1,000이라 50ms 루프를 재기에 맞지 않는다. 0.5ms부터 500ms까지 두어, 정상 틱(수 ms)과 완전히 밀린 틱(수백 ms)이 **같은 그래프에서** 보이게 했다.

지표 이름은 `field.tick.duration`, `field.tick.delay`, `field.tick.commands`로 정의하고(`FieldMetrics.cs:49-54`), Prometheus에서는 `field_tick_duration_seconds`처럼 보인다. 이 지표들이 틱 지연 알람의 근거다. 값이 어떻게 수집되고 알람이 되는지는 [관측 문서](../../docs/operations-runbook.md#observability)와 32장이 다룬다.

틱이 살아 있는지는 헬스체크가 지표와 별도로 본다.

```csharp
    // 50ms 루프가 이만큼 한 번도 돌지 않았다면 프로세스는 살아 있어도 게임은 멈춘 것이다.
    var tickTolerance = TimeSpan.FromSeconds(5);
    // liveness는 게임 루프만, readiness는 거기에 DBWorker까지 본다.
    // 첫 틱은 기동 후 50ms 안에 돌므로 "아직 틱이 없음"(SinceLastTick이 null)에 유예를 따로 두지 않는다.
    builder.Services.AddServiceDrain();
    builder.Services.AddHealthChecks()
        .AddServiceCheck<FieldRuntime>("field-tick", runtime => runtime.SinceLastTick <= tickTolerance,
            GameServerHealthChecks.LiveTag, GameServerHealthChecks.ReadyTag)
```
*`FieldServer/Program.cs:33-40`*
```csharp
    /// <summary>
    /// 마지막 틱이 시작된 뒤로 지난 시간. 아직 첫 틱을 돌지 않았으면 null이다.
    /// 헬스체크가 게임 루프의 생사를 이 값 하나로 본다. 눈금은 루프가 쓰는 것과 같은 TimeProvider다.
    /// </summary>
    public TimeSpan? SinceLastTick
    {
        get
        {
            var lastTickAt = Interlocked.Read(ref _lastTickAt);
            return lastTickAt == 0 ? null : _time.GetElapsedTime(lastTickAt);
        }
    }
```
*`FieldServer/World/FieldRuntime.cs:71-82`*
`SinceLastTick`은 1320행이 기록한 시각으로부터 지난 시간이다. **5초** 안에 틱이 한 번도 돌지 않았으면 liveness가 실패한다. 아직 틱이 없으면(`null`) `null <= 5초`는 `false`이므로 기동 직후 첫 틱까지는 실패로 본다. 첫 틱은 기동 후 50ms 안에 돌아서 유예를 따로 두지 않았다(Program.cs 36행 주석). 프로세스가 살아 있어도 루프가 멈췄으면 오케스트레이터가 재시작할 근거가 된다. 이 값이 `Interlocked.Exchange`로 쓰이고 `Interlocked.Read`로 읽히는 것은 쓰는 스레드(루프)와 읽는 스레드(헬스체크)가 다르기 때문이다.

**직접 관찰한 값** (집필 중 Field 서버 한 대를 띄우고 `/metrics`를 두 번 읽었다. 접속자 0명, NPC 0마리, Debug 빌드, 약 52초, 1,034틱이다. 12.8절에서 재현 방법을 적는다).

| 지표 | 관찰 | 읽는 법 |
| --- | --- | --- |
| 틱 수 | 두 번 읽은 사이 612틱이 30.6초에 지났다 | 초당 20.0틱이다. 박자는 맞는다 |
| `duration` 평균 | 22.8µs, 1,032틱(99.8%)이 0.5ms 이하 | 빈 맵의 틱은 거의 공짜다 |
| `delay` 평균 | 2.15ms | 아래 분포가 이단이다 |
| `delay` 분포 | 0.5ms 이하 80.0%, 10~20ms **13.9%**, 20~50ms 1틱 | 중간 값이 거의 없다 |
| 틱당 커맨드 | 합계 51건 / 1,034틱 | 초당 약 1건이다 |

`delay` 분포가 "대부분 0, 일부는 10~20ms"로 갈라지는 모양은 [성능 기준선](../../docs/performance-baseline.md)의 200명 부하 측정과 같다. 문서는 이것을 Windows 타이머 해상도(약 15.6ms)로 읽는다. 부하가 없는 빈 맵에서도 같은 모양이 나온 것은 그 해석과 모순되지 않지만, 이 장에서 타이머 해상도를 따로 바꿔 보며 **증명하지는 않았다.** 틱당 커맨드 약 1건은 부하가 없는데도 일감이 있다는 뜻이다. 범인은 만료된 입장을 1초마다 정리하는 `AdmissionCleanupService`(`CleanupIntervalSeconds: 1`)가 `OnLoopAsync`로 넣는 일감으로 보이며, 51초에 51건이라는 숫자가 이 추정과 맞는다(도출).

---

## 12.4 틱이 밀릴 때

고정 틱은 박자가 일정할 때만 의미가 있다. 박자가 깨지면 무슨 일이 생기는지 따져 보자. 이 절은 세 질문에 차례로 답한다. 밀림에는 어떤 종류가 있는가, 밀리면 **타이머가 어떻게 행동하는가**(실험), 그 행동이 게임에 어떤 결과를 주는가.

### 12.4.1 두 종류의 밀림

"틱이 밀린다"는 말은 두 가지 서로 다른 사건을 가리킨다. 12.3.8절에서 duration과 delay를 따로 재는 이유다.

| 관찰 | 뜻 | 의심할 곳 | 대응 |
| --- | --- | --- | --- |
| duration 작고, **delay만 크다** | 루프는 일을 빨리 끝내는데 **깨어나는 것이 늦다** | GC 일시정지, 스레드풀 기아, 타이머 해상도, 같은 머신의 다른 프로세스 | 루프 바깥을 본다(GC 지표, 스레드풀 큐 길이) |
| duration도 크고, delay도 크다 | 루프가 **들어오는 일을 감당하지 못한다** | 커맨드 폭주(`field_tick_commands`), 큐 깊이, 시야 발행 비용 | 어느 단계가 비싼지 본다(12.4.4절) |
| 둘 다 작은데 체감이 나쁘다 | 루프는 결백하다 | 요청을 루프에 직렬로 태우는 구조, 네트워크, 클라이언트 | 루프 밖으로 눈을 돌린다 |

세 번째 줄은 가정이 아니다. 이 저장소의 첫 부하 측정에서 실제로 일어난 일이다. 게임 루프는 틱당 114µs만 썼고 큐도 GC도 한가했는데 이동 왕복은 느렸다. 원인은 루프 안이 아니라 `OnLoopAsync` 왕복을 직렬로 타는 구조였다. 단계별 PromQL과 판단 순서는 [관측 문서의 지연 진단 절](../../docs/operations-runbook.md#observability)에 있다.

### 12.4.2 실험: `PeriodicTimer`는 밀린 틱을 어떻게 다루는가

`PeriodicTimer`가 "놓친 틱을 쌓지 않는다"는 말은 .NET 문서에 있고 이 저장소의 코드 주석(1316행)도 그 사실에 기댄다. 말로만 믿지 말고 같은 모양의 루프를 직접 돌려 확인했다. 아래는 **저장소에 없는, 이 장을 쓰려고 만든 실험 코드**다. `FieldRuntime.ExecuteAsync`와 같은 구조에 일하는 시간만 조작했다. 10번째 틱에서 일부러 180ms를 잠들게 한다.

```csharp
using System.Diagnostics;
// FieldRuntime.ExecuteAsync 와 같은 모양의 루프. 일 시간만 조작한다.
var period = TimeSpan.FromMilliseconds(50);
using var timer = new PeriodicTimer(period);
var origin = Stopwatch.GetTimestamp();
long prev = 0; int tick = 0;
var stall = new Dictionary<int,int> { [10] = int.Parse(args.Length > 0 ? args[0] : "180") };
while (await timer.WaitForNextTickAsync())
{
    var start = Stopwatch.GetTimestamp();
    var interval = prev == 0 ? 0 : Stopwatch.GetElapsedTime(prev, start).TotalMilliseconds;
    var delay = prev == 0 ? 0 : Math.Max(0, interval - 50);
    prev = start; tick++;
    Console.WriteLine($"tick {tick,2}  시작={Stopwatch.GetElapsedTime(origin, start).TotalMilliseconds,7:F1}ms  간격={interval,6:F1}ms  delay={delay,6:F1}ms");
    if (stall.TryGetValue(tick, out var ms)) Thread.Sleep(ms);
    if (tick == 20) break;
}
Console.WriteLine($"틱 20개 실제 경과 {Stopwatch.GetElapsedTime(origin).TotalMilliseconds:F0}ms (이상적: 1000ms)");
```
*저장소 밖의 실험 코드(집필용, .NET 10 콘솔 프로젝트). `delay` 식은 `FieldRuntime.cs:1317`과 같다*

실행 결과(**직접 실행해 확인한 값**, Release 빌드, Windows 11)는 이렇다. 틱 8번부터 14번까지만 옮긴다.

| 틱 | 시작(ms) | 직전 틱과의 간격(ms) | delay(ms) | 설명 |
| ---: | ---: | ---: | ---: | --- |
| 8 | 403.9 | 55.1 | 5.1 | 평소의 흔들림 |
| 9 | 453.0 | 49.0 | 0.0 | |
| 10 | 497.5 | 44.6 | 0.0 | **여기서 180ms 잠든다** (497.5~677.5) |
| 11 | 688.0 | **190.5** | **140.5** | 잠에서 깨자 곧바로 시작 |
| 12 | 703.9 | **15.9** | 0.0 | 밀린 틱을 **한 번 따라잡았다** |
| 13 | 751.7 | 47.7 | 0.0 | 원래 격자로 복귀 |
| 14 | 798.4 | 46.7 | 0.0 | |

마지막 줄의 요약은 `틱 20개 실제 경과 1101ms (이상적: 1000ms)`였다. 아래 그림은 같은 결과를 시간축에 그린 것이다.

![10번째 틱이 180ms 걸릴 때 예정된 세 번의 틱이 하나로 합쳐지고 이후 원래 격자로 돌아오는 실측 타임라인](../images/ch12-tick-overrun.svg)

이 숫자에서 읽을 수 있는 것은 네 가지다.

1. **밀린 틱은 쌓이지 않고 하나로 합쳐진다.** 틱 10이 끝날 때까지(677.5ms) 예정 시각이 550, 600, 650ms로 세 번 지나갔지만 틱 11은 한 번만 일어났다. `PeriodicTimer`는 "아직 처리하지 않은 틱이 있다"는 사실 하나만 기억한다.
2. **한 번 밀려도 원래 격자로 돌아온다.** 틱 13부터는 다시 약 50ms 간격이다. 절대 예정 시각을 누적해 쫓아가는 코드가 없는 이유이고, 12.3.2절에서 `delay`를 인접 틱 간격으로 잰 이유다. `delay` 값은 틱 11에서만 140.5ms로 크게 올랐다가 곧바로 0으로 돌아온다.
3. **밀린 직후에는 한 틱을 곧바로 이어서 처리할 수 있다.** 틱 12가 15.9ms 뒤에 시작했다. 다만 이것은 700ms 예정 시각이 그 사이 도착했기 때문이고 타이머가 일부러 따라잡아 주는 것이 아니다. 같은 실험을 다시 돌리면 값은 조금 달라진다. 두 번째 실행에서는 틱 12가 63.3ms 뒤에 시작했다(틱 11의 delay는 138.2ms로 비슷했다). 일정한 것은 "한 번으로 합쳐진다"는 성질이고 따라붙는 간격은 실행마다 다르다. 70ms를 잠재웠을 때도 틱 11의 delay가 29.3ms, 틱 12의 간격이 16.3ms로 같은 모양이었다.
4. **그 결과 게임 시간이 벽시계보다 느려진다.** 20틱이 1,000ms가 아니라 1,101ms에 걸렸다. 180ms 동안 지나간 세 번의 예정이 한 번으로 합쳐졌으므로 두 틱이 **사라졌다.** 첫 틱이 60.8ms에 시작했으니 20번째 틱은 약 1,010ms에 와야 했는데 1,101ms에 왔다. 차이는 약 91ms, 곧 두 틱이다.

> **`docs/game-loop.md`와 비교**: 문서는 "예산을 넘으면 타이머가 과거 틱을 무한히 따라잡지 않고 다음 실제 틱으로 진행한다"고 쓴다. 틀린 말은 아니지만 실험 결과가 더 정확하다. **쌓이는 것은 최대 한 틱**이고, 그것이 곧바로 이어져 처리될 수 있다.

### 12.4.3 건너뛰기 정책이 게임에 주는 결과

이 서버는 세 가지 선택지 중 첫째를 택했다.

| 정책 | 동작 | 얻는 것 | 잃는 것 |
| --- | --- | --- | --- |
| **건너뛰기** (이 서버) | 놓친 틱은 버린다. 월드는 실행한 틱 수만큼만 전진한다 | 과부하가 틱 폭주로 번지지 않는다. 구현이 단순하다 | 서버 게임 시간이 벽시계보다 **느려진다** |
| 따라잡기 (누적기) | 흐른 시간을 쌓아 두고 틱 여러 번을 몰아서 돈다 | 월드 시간이 벽시계와 같다 | 따라잡는 동안 더 느려져 **죽음의 나선**이 될 수 있다. 상한(예: 한 번에 최대 N틱)이 필요하다 |
| 가변 `deltaTime` | 한 번 계산하되 흐른 시간만큼 크게 움직인다 | 틱 수가 일정하다 | 걸음이 커져 도착점 충돌 검사가 깨지고 결정론이 사라진다(12.2.4절) |

건너뛰기가 이 서버에 맞는 이유는 숫자에 있다. 12.4.4절에서 보듯 틱이 쓰는 시간은 예산의 몇 퍼센트다. 박자가 밀리는 원인은 계산이 아니라 **바깥의 잡음**(GC, 타이머 해상도)이고 이런 밀림은 짧다. 짧은 밀림을 몰아서 따라잡는 코드는 평소에 거의 실행되지 않으면서 가장 위험한 순간에 도는 코드가 된다. `docs/game-loop.md`의 표현을 빌리면 지연이 "입력 판정과 lease 갱신까지 연쇄"되는 것을 막는 쪽을 택했다.

대가로 알아 둘 일이 있다. 이 서버의 규칙은 **두 가지 시간축**이 섞여 있다.

| 틱 수(틱이 가야 전진) | 시각(벽시계로 전진) |
| --- | --- |
| 이동 거리(속도 x 50ms), NPC 순찰 걸음(`FieldNpc.cs:52`) | 입력 유효기간 250ms, 쿨다운, 버프 지속, NPC 리스폰 시간, 부활 대기 |
| 시야 주기(`_tick % AoiIntervalTicks`) | 위치 저장 주기(5초), 전이 예약 만료 |

서버가 1초 동안 박자를 잃으면 월드의 이동은 20틱 분량(약 240px)을 덜 가는데 10초짜리 버프는 벽시계대로 줄어든다. 입력 유효기간(250ms)은 시각 기준이라, 1초쯤 멈췄다 깨어나면 그 사이 쌓인 입력은 이미 만료되어 **한 걸음도 가지 못한다**(12.3.4절). 이 불일치는 짧은 밀림에서는 드러나지 않고, 긴 정지 뒤에만 이상한 모양으로 보인다. 모든 규칙을 한 시간축으로 맞추는 것은 이 저장소가 하지 않은 일이다(12.7절).

### 12.4.4 틱 예산 분해

틱이 얼마나 쓰는지 직접 재 보았다. 저장소의 지표(`field.tick.duration`)는 `RunTick` **전체**의 시간만 알려 주고 단계별로 나누지 않는다. 그래서 이 장을 쓰면서 **일회용 측정 코드**(저장소 밖)를 만들었다. `FieldRuntime`을 DB 없이 조립하고(테스트가 쓰는 조립법과 같다) 수동 시계를 50ms씩 직접 올리며 `RunTick`을 2,400번(120초분) 돌렸다. 조건은 다음과 같다.

- Release 빌드, 서버 GC, 이 PC의 한 프로세스. 네트워크도 DB도 없다.
- NPC 100마리가 순찰한다.
- 플레이어는 스폰 근처에 무작위로 놓고, **틱마다 인원의 1/6이 무작위 방향으로 입력**한다(200명이면 틱당 33개로 12.3.8절의 실서버 평균 33.4와 비슷하다). 플레이어는 계속 움직인다.
- Gateway 링크가 큐를 가져가는 일(`TakeOutboundAsync`)도 매 틱 흉내 낸다. 가져가지 않으면 세션당 24개 제한에 걸려 시야 발행이 멈추기 때문이다.
- 시야 발행은 짝수 틱에서 일어나므로(`_tick % 2 == 0`) 홀수 틱과 짝수 틱을 나눠 쟀다. 처음 200틱은 워밍업으로 버렸다.

| 조건 | 홀수 틱(시야 없음) 평균 | 짝수 틱(시야 발행) 평균 | 짝수 틱 p99 | `world.Tick` 단독 평균 | 전체 평균 | 50ms 대비 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 0명 + NPC 100 | 15.0µs | 14.1µs | 23.4µs | 13.7µs | 14.5µs | 0.03% |
| 32명, 반경 ±1300x1000px | 52.7µs | 464.8µs | 1,210µs | 32.8µs | 258.8µs | 0.52% |
| 200명, 반경 ±1300x1000px | 93.2µs | 1,575.9µs | 3,786µs | 20.3µs | 834.6µs | 1.67% |
| 200명, 반경 ±600x400px (밀집) | 86.8µs | 2,299.5µs | 3,749µs | 26.0µs | 1,193.1µs | 2.39% |
| 500명, 반경 ±1300x1000px | 215.4µs | 7,441.4µs | 13,125µs | 52.9µs | 3,828.4µs | 7.66% |

*(이상은 **직접 실행해 측정한 값**이다. 한 번씩만 돌렸고 PC 상태에 따라 달라진다. 최댓값은 GC나 JIT 잡음이 섞여 있어 표에서 뺐다.)*

![50ms 예산 칸 위에서 틱이 차지하는 크기와 시야 발행이 있는 틱의 분해](../images/ch12-tick-budget.svg)

표와 그림에서 읽을 점이 네 가지다.

1. **예산은 대부분 비어 있다.** 200명이 계속 움직여도 평균 틱은 50ms의 1.7~2.4%, 상한선(`MaxCharactersCeiling = 500`)에서도 7.7%다. 짝수 틱 p99도 13ms로 50ms 안이다. 서버를 포화시키는 것은 틱 계산이 아니다.
2. **시뮬레이션은 공짜에 가깝다.** `FieldWorld.Tick` 단독은 200명에서 20~26µs, 500명에서 53µs다. 이동·충돌은 짝수 틱 비용의 1~2%다.
3. **비용은 시야 발행이 지배한다.** 200명에서 짝수 틱이 홀수 틱의 17~26배다. 200명에서 틱 비용의 약 94~96%가 `PublishVision`이다(짝수 틱 평균에서 홀수 틱 평균을 뺀 근사). 그래서 예산이 부족해지면 `docs/game-loop.md`가 말하듯 **먼 엔티티의 AOI 빈도를 낮추는 것**이 첫 번째 수단이다.
4. **인원이 늘면 시야 비용이 선형보다 빠르게 는다.** 200명에서 500명으로 2.5배일 때 짝수 틱은 1.58ms에서 7.44ms로 4.7배다. 이유를 이 장에서 분석하지는 않았다. 16장(시야)에서 다룬다.

**기준 문서의 수치와 어긋나는 점**: [AOI 구현 문서](../../docs/performance-baseline.md#aoi-measurements)의 실서버 측정(최대 200명, 914초)은 틱 처리 평균이 **393µs**이고 위 표의 200명 평균은 835~1,193µs다. 두 값은 조건이 다르다. 문서의 값은 Debug 빌드의 실제 서버에 봇 200개가 접속해 움직인 것이고(가만히 서 있는 봇이 많으면 델타가 줄어든다), 위 값은 Release 빌드이지만 **모든 플레이어가 계속 움직이는** 조건이다. 어느 쪽이 "실제"에 가까운지는 이 장에서 가릴 수 없다. 두 값 모두 50ms 예산의 몇 퍼센트라는 결론은 같다.

예산이 정말 모자라지는 순간의 대응 순서는 `docs/game-loop.md`가 적어 둔다. 먼 AOI 빈도를 낮추고, 그다음에 맵 분할이나 잡 시스템을 검토한다. 결정론적 입력 로그를 남기면 장애를 **리플레이**할 수 있지만 이 저장소는 그 비용(모든 입력을 기록하고 월드 상태를 결정론적으로 만드는 일)을 택하지 않았다.

### 12.4.5 밀림이 번지는 길

틱이 밀리면 틱 안에서 시작하는 모든 일이 같이 늦는다.

- **모든 플레이어가 동시에 느껴진다.** 한 맵의 월드는 한 루프가 돌리므로 한 사람이 아니라 맵 전체가 같은 순간에 끊긴다. "여러 명이 동시에 렉을 호소한다"는 신고는 거의 틱 지연이다.
- **입력이 큐에서 오래 기다린다.** 큐가 8,192개를 넘으면 새 이동 입력은 **거절**된다(123행). 거절되는 입력은 센다(`field.queue.rejected`).
- **저장 시작이 늦어진다.** 주기 저장은 틱 안에서 시작하고, 이 저장이 캐릭터의 **writer lease 갱신**도 겸한다(`FieldOptions.cs:25` 주석). 루프가 오래 멈추면 갱신이 끊긴다. 문서는 갱신 5초, 만료 20초로 적는다. 그러므로 루프가 15~20초쯤 서면 DB 쪽에서 이 Field의 쓰기 권리가 만료될 수 있다고 읽힌다. 만료 판정은 DBWorker에서 하므로 이 장에서 실행해 확인하지는 않았다(도출).
- **입장 lease 갱신은 틱과 무관하다.** Gateway의 입장 유지 요청(`/internal/field/renew`)은 `AdmissionRegistry.Renew`를 **루프 밖에서 직접** 부른다(`Program.cs:168-175`). `docs/game-loop.md`의 "지연이 입력 판정과 lease 갱신까지 연쇄된다"는 문장은 writer lease에는 맞지만 입장(admission) lease에는 맞지 않는다. 두 lease를 구분해서 읽어야 한다.
- **헬스체크가 5초 뒤에 알린다.** `SinceLastTick`이 5초를 넘으면 liveness가 실패한다. 5초 미만의 정지는 알람 없이 지나간다. 틱 지연 지표(delay)가 그 구간을 메운다.

---

## 12.5 루프의 예외 처리와 복구

루프에서 예외가 나면 어떻게 되는가. 이 서버는 예외가 **어디서** 나느냐에 따라 세 가지로 갈라진다.

```mermaid
flowchart TD
  E["예외 발생"] --> Q{"어디서?"}
  Q -->|"커맨드(Action) 안"| C["RunCommand의 try/catch가 삼킨다<br/>로그 + field.command.failed<br/>다음 커맨드로 계속"]
  Q -->|"OnLoopAsync 일감 안"| O["completion.SetException<br/>호출자에게 예외가 돌아간다<br/>루프는 영향 없음"]
  Q -->|"틱 본문<br/>(world.Tick, 시야 발행 등)"| T["RunTick 밖으로 탈출<br/>ExecuteAsync가 예외로 끝난다"]
  T --> H["호스트: BackgroundService 실패<br/>StopHost 동작"]
  H --> S["프로세스 종료 시도<br/>(정상 종료 절차가 돈다)"]
  S --> R["오케스트레이터가 재시작<br/>writer lease는 만료로 회수"]
```

### 12.5.1 첫째와 둘째: 커맨드 안의 예외

12.3.3절에서 본 `RunCommand`와 `OnLoopAsync`가 두 겹의 방어선이다. 이동 입력처럼 `_commands`에 직접 들어간 `Action`은 `RunCommand`의 `try/catch`가 삼키고, `OnLoopAsync`로 들어간 일감은 클로저 안의 `try/catch`가 호출자에게 돌려준다. 단위 테스트가 첫째를 고정한다.

```csharp
    [Fact]
    public async Task 실패한_루프_커맨드_뒤에도_다음_커맨드를_처리한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        var ran = false;

        fixture.Runtime.EnqueueLoopCommand(() => throw new InvalidOperationException("test failure"));
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());

        fixture.Runtime.EnqueueLoopCommand(() => ran = true);
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());

        Assert.True(ran);
    }
```
*`tests/UnitTests/FieldRuntimeResilienceTests.cs:7-20`*
실패하는 커맨드를 넣고 틱을 돌린 뒤, 다음 틱에 넣은 커맨드가 실행되었는지 본다. 테스트가 시간을 직접 흘리며 `RunTick`을 부를 수 있는 것은 12.3.1절에서 본 대로 루프 한 번을 타이머와 분리했기 때문이다. 이 파일에는 **테스트가 이것 하나뿐**이다. 12.5.3절에서 이유를 설명한다.

이 정책의 대가는 "삼킨다"는 말 안에 있다. 커맨드가 **상태를 반쯤 바꾸고** 던졌다면, 월드는 반쯤 바뀐 채로 계속 돈다. 이 서버는 가용성을 우선해 계속 돌리는 쪽을 택했고, 반쯤 바뀐 상태를 알아볼 장치는 `field.command.failed` 지표와 로그뿐이다. 그래서 이 지표가 0이 아니면 반드시 사람이 본다.

### 12.5.2 셋째: 틱 본문의 예외

`RunTick`의 나머지 부분, 곧 `_world.Tick`, 포털 검사, `PublishVision`, `ReportAnomalies`, `CollectDueSaves`에는 `try/catch`가 **없다.** 이 안에서 예외가 나면 `RunTick`을 탈출하고, `ExecuteAsync`의 `while`을 탈출하고, `ExecuteAsync`가 예외로 끝난다.

그러면 호스트는 어떻게 하는가. 이 장을 쓰던 중 우연히 같은 상황을 만났다. 이미 다른 Field가 같은 포트를 쓰고 있어서 **`FieldGameServer`(게임 TCP 링크를 여는 다른 `BackgroundService`)가 시작하다가 예외로 끝난** 것이다. 그때의 로그를 그대로 옮긴다(집필 중 실제 로그, 일부 생략).

```text
2026-10-22 12:12:11.327 +09:00 [ERR] [field-world-1-map-1] [] BackgroundService failed
System.Net.Sockets.SocketException (10048): 각 소켓 주소(프로토콜/네트워크 주소/포트)는 하나만 사용할 수 있습니다.
   at FieldServer.Networking.FieldGameServer.ExecuteAsync(CancellationToken token) in ...\FieldServer\Networking\FieldGameServer.cs:line 31
2026-10-22 12:12:11.328 +09:00 [FTL] [field-world-1-map-1] [] The HostOptions.BackgroundServiceExceptionBehavior is configured to StopHost. A BackgroundService has thrown an unhandled exception, and the IHost instance is stopping. ...
2026-10-22 12:12:11.347 +09:00 [FTL] [field-world-1-map-1] [] 필드 서버가 예기치 않게 종료되었습니다
```

.NET의 기본 동작이 `StopHost`다. 어떤 `BackgroundService`가 처리되지 않은 예외로 끝나면 **호스트 전체가 멈춘다.** 마지막 줄은 `Program.cs`의 `catch`가 남긴 것이다(`Program.cs:207-210`). `FieldRuntime.ExecuteAsync`도 같은 `BackgroundService`이므로 같은 길을 탄다고 **읽힌다.** 다만 `FieldRuntime`의 틱 본문에서 일부러 예외를 일으켜 확인하지는 않았다. 위 로그는 같은 메커니즘의 다른 서비스에서 우연히 본 것이다.

대조해 볼 만한 코드가 같은 프로젝트에 있다.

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
이 루프는 반복마다 `try/catch`로 감싸서 **예외가 나도 다음 반복으로 간다.** 취소만 다시 던진다(13행). 같은 프로젝트에서 두 `BackgroundService`가 다른 정책을 쓴다. 정리 루프는 한 번 실패해도 1초 뒤 다시 하면 되지만, 게임 루프는 상태를 반쯤 바꾼 채 이어 돌리는 일이 위험하다는 판단이 있었을 수 있다. **그러나 코드와 주석에는 그런 의도가 적혀 있지 않다.** 틱 본문이 일부러 fail-fast인 것인지 그냥 빠뜨린 것인지는 코드만으로 알 수 없다.

### 12.5.3 루프가 죽은 뒤에 일어나는 일 (코드에서 도출)

틱 본문에서 예외가 나서 호스트가 멈추기 시작했다고 하자. 정상 종료 절차(12.6절)가 돌 것이다. 이때 문제가 생긴다고 읽힌다.

1. 종료가 시작되면 `ServiceDrainService`가 가장 먼저 멈추고 `FieldRuntime.DrainAsync`를 부른다(`Program.cs:112-116`).
2. `DrainAsync`의 첫 줄은 `OnLoopAsync`다(`FieldRuntime.cs:1266`). 이 함수는 커맨드 큐에 일감을 넣고 **루프가 비워 주기를 기다린다.**
3. 루프는 이미 죽었다. 일감을 비울 스레드가 없다.
4. 기다림은 호스트의 종료 시한(`ShutdownTimeout`, 30초, `Program.cs:46`)에 취소로 끝난다. `ServiceDrainService`가 "Drain was cut short by the shutdown timeout. Some state may not have been saved."를 에러로 남긴다(`ServiceDrain.cs:54-58`).

결과적으로 **루프가 죽으면 접속 중인 모든 캐릭터의 마지막 저장과 writer lease 반납이 일어나지 않는다.** 마지막 주기 저장 이후 최대 5초의 진행(위치·HP·경험치)이 사라지고, lease는 만료로 회수되기를 기다린다. 이 서버의 정상 종료 경로는 "루프가 살아 있다"를 전제로 하는데, 루프가 죽는 것이 바로 가장 도움이 필요한 사고다. 정직하게 약점으로 적어 둔다.

그리고 이 약점에는 **테스트가 없다.** 12.5.1절에서 본 `FieldRuntimeResilienceTests`는 커맨드 하나의 실패만 확인하고 틱 본문의 예외는 다루지 않는다. `ExecuteAsync` 자체를 도는 테스트도, `SinceLastTick`이나 delay 계산을 확인하는 테스트도 없다(`grep`으로 확인했다. `RunTick`은 보조 테스트의 장치로만 쓰인다).

상용이라면 둘 중 하나를 선택하고 문서화해야 한다. 틱 본문 전체를 `try/catch`로 감싸 지표와 로그를 남기고 **계속 도는** 쪽은 가용성이 높지만 반쯤 바뀐 상태로 계속 돌 위험이 있다. 일부러 **fail-fast**로 두는 쪽은 상태가 오염되지 않지만, 종료 경로가 루프 없이도 접속자를 저장할 수 있어야 한다(예: 종료 때 루프가 죽어 있으면 월드의 마지막 상태를 읽어 직접 저장하는 보조 경로). 이 저장소는 어느 쪽도 완성하지 않았다.

> **고침 (2026-10-23)**: 가용성 쪽으로 확정했다. `ExecuteAsync`가 틱마다 `RunTick`을 `try/catch`로 감싸 `Field tick failed` 로그와 지표 `field.tick.failed`를 남기고 **다음 틱으로 계속 돈다**(`RunCommand`와 같은 정책이다). 루프가 살아 있으므로 정상 종료의 `DrainAsync`가 접속자를 저장하고 lease를 반납한다. 대가는 틱 본문이 상태를 반쯤 바꾸고 던졌을 때 그 상태로 계속 도는 것이고, 그 신호는 `field.tick.failed`가 0이 아닌 것이다. 틱 본문의 예외를 일으켜 보는 단위 테스트는 아직 없다(`ExecuteAsync`가 `PeriodicTimer`에 묶여 있고, 본문에 실패를 주입할 이음매가 없다).

---

## 12.6 정상 종료와 루프 정지

정상 종료는 이 서버가 "끌 때 접속자의 진행을 잃지 않는다"는 약속을 지키는 경로다. 루프는 이 경로에서 **아직 살아 있어야 하는** 마지막 부품이다.

```mermaid
sequenceDiagram
  autonumber
  participant Ops as 배포 도구(ops)
  participant H as 호스트
  participant Dr as ServiceDrainService
  participant R as FieldRuntime(루프)
  participant DB as DBWorker
  Ops->>H: POST /internal/shutdown
  H-->>Ops: 200 (응답을 먼저 보낸다)
  H->>Dr: StopAsync (등록 역순이라 가장 먼저)
  Note over Dr: readiness를 즉시 내린다<br/>새 입장은 Full로 거절
  Dr->>Dr: 500ms 기다린다(앞단이 알아차릴 틈)
  Dr->>R: DrainAsync
  loop 접속자 한 명씩
    R->>R: OnLoopAsync로 월드에서 제거
    R->>DB: 마지막 저장 + lease 반납
  end
  Dr-->>H: Drain finished
  H->>R: StopAsync (토큰 취소)
  Note over R: WaitForNextTickAsync가<br/>OperationCanceledException<br/>호스트는 정상 종료로 본다
```

### 12.6.1 종료를 시작하는 길

종료를 알리고 마무리 작업을 돌리는 것은 `ServiceDrainService`다.

```csharp
    public async Task StopAsync(CancellationToken token)
    {
        if (!state.BeginDrain()) return;
        logger.LogInformation("Drain started. ReadinessGraceMs={ReadinessGraceMs}", (int)readinessGrace.TotalMilliseconds);
        try
        {
            if (readinessGrace > TimeSpan.Zero) await Task.Delay(readinessGrace, token);
            if (drain is not null) await drain(token);
            logger.LogInformation("Drain finished.");
        }
        catch (OperationCanceledException)
        {
            // 종료 시한을 넘겼다. 남은 상태가 저장되지 않았을 수 있으므로 조용히 지나가지 않는다.
            logger.LogError("Drain was cut short by the shutdown timeout. Some state may not have been saved.");
        }
    }
```
*`SharedObservability/ServiceDrain.cs:44-59`*
- **46행** `BeginDrain()`은 처음 부른 쪽에만 `true`를 준다. 종료 신호가 두 번 와도 마무리는 한 번만 돈다.
- **50행** `readinessGrace`(Field는 500ms) 동안 기다린다. 앞단의 로드밸런서나 오케스트레이터가 "이 인스턴스는 빼자"를 알아차릴 틈이다. 이 시간 동안 readiness는 이미 내려가 있다(`AddDrainCheck`).
- **51행** 그다음에야 실제 마무리(`drain`)를 부른다. Field에서는 `FieldRuntime.DrainAsync`다.
- **54~58행** 종료 시한(30초)을 넘으면 취소 예외가 오고, **조용히 지나가지 않고** 에러 로그를 남긴다. "일부 상태가 저장되지 않았을 수 있다"는 문장이 그것이다.

이 서비스가 **가장 먼저** 멈추도록 `Program.cs`는 일부러 가장 마지막에 등록한다.

```csharp
    // 마지막에 등록해야 가장 먼저 멈춘다 — 게임 루프와 DB 큐가 아직 살아 있을 때 저장해야 하기 때문이다.
    builder.Services.AddServiceDrainHandler(
        host => host.GetRequiredService<FieldRuntime>().DrainAsync,
        // Gateway가 renew 응답으로 이 Field의 이탈을 알아차릴 틈을 준다(FieldRenewIntervalSeconds보다 짧게).
        readinessGrace: TimeSpan.FromMilliseconds(500));
```
*`FieldServer/Program.cs:115-119`*
호스트는 `IHostedService`를 **등록 역순**으로 멈춘다. 마지막에 등록한 `ServiceDrainService`가 가장 먼저 멈추고, 그때는 게임 루프(`FieldRuntime`)와 DB 큐(`DbOperationProcessor`)가 **아직 살아 있다.** 마무리 작업이 돌 수 있는 유일한 자리다. 새 입장을 막는 것은 `JoinAsync`의 첫 줄이다.

```csharp
        // 종료 중인 Field는 새 손님을 받지 않는다. Gateway는 Full을 다른 Field로 옮길 근거로 쓴다.
        if (_drain.IsDraining)
            return new FieldJoinResponse { Result = (int)FieldAdmissionResult.Full, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
```
*`FieldServer/World/FieldRuntime.cs:86-88`*
### 12.6.2 마무리: `DrainAsync`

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
- **1266~1267행** 접속자 목록을 **루프에서** 뽑는다(`OnLoopAsync`). 월드는 루프만 읽어야 하므로 목록을 만드는 일도 루프 안에서 한다.
- **1269~1274행** 한 명씩 `LeaveAsync`를 부른다. 이 함수가 월드에서 제거하고, 진행 중인 저장을 기다리고, 마지막 저장을 하고, writer lease를 반납한다(`SaveAndReleaseAsync`, 1394~1405행). 실패한 캐릭터는 **로그에 남긴다.** 코드 주석이 말하듯 조용히 잃는 것이 가장 나쁘다.
- **순차 처리다.** `foreach` 안의 `await`이므로 접속자 한 명의 저장·반납이 끝나야 다음 사람으로 간다. 캐릭터당 DB 왕복이 두 번(저장, 반납)이므로 DB가 느려지면 시간이 인원에 비례해 늘어난다. 호스트의 종료 시한이 30초이므로 인원과 DB 지연의 곱이 그 안에 들어와야 한다. 200명이 모두 최악의 3초 시간 초과(`DbWorkerClient`의 `Timeout`)를 맞으면 30초를 넘는다(도출). 병렬로 처리하는 길은 열려 있지만 DB 레인 상한과 맞물려 아직 하지 않았다(12.7절).

### 12.6.3 루프 정지

마무리가 끝나면 호스트가 나머지 서비스를 등록 역순으로 멈춘다. `FieldRuntime`이 멈출 차례에 호스트는 `token`을 취소한다. 12.3.1절의 `WaitForNextTickAsync(token)`이 `OperationCanceledException`을 던지고 `while`이 끝난다. 호스트는 **종료 중에 나온 취소 예외를 오류로 취급하지 않는다.** 실패가 아니라 정상 종료이기 때문이다.

두 가지를 기억해 두자. **진행 중인 틱은 끊기지 않는다.** `RunTick`은 동기 코드이므로 취소 토큰이 와도 한 틱은 끝까지 간다. 취소는 다음 `await`, 곧 **틱과 틱 사이**에서만 효력이 있다. 또 **큐에 남은 일감은 실행되지 않고 사라진다.** 마무리에서 접속자를 모두 빼 두었으므로 문제없지만, 마무리가 실패한 접속자의 일감(예: 저장 완료)은 반영되지 않는다.

**직접 확인한 정상 종료 로그**(집필 중 Field 서버 한 대를 띄우고 `/internal/shutdown`을 불렀다. 접속자 0명이라 마무리는 빠르다).

```text
12:15:15.044 [INF] HTTP POST /internal/shutdown responded 200 in 6.2136 ms
12:15:15.052 [INF] Drain started. ReadinessGraceMs=500
12:15:15.616 [INF] Field drained. Characters=0 Failed=0
12:15:15.616 [INF] Drain finished.
```

응답(200)이 먼저 나가고, 8ms 뒤 마무리가 시작되고, 500ms의 유예를 지난 뒤 약 0.56초 만에 끝났다. 이 로그는 접속자가 없는 경우라서 "접속자를 한 명씩 저장하는" 부분은 **실행해 확인하지 못했다.** 접속자가 있는 종료는 `tools/local/Invoke-FailureRecoveryChecks.ps1` 같은 종단 검사가 다루며 33장에서 본다.

---

## 12.7 이 저장소가 단순화한 것과 못 한 것

이 장의 코드는 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 부족한 곳은 부족하다고 적는다. 전체 목록은 [production-gap](../../docs/production-gap.md)에 있고, 아래는 이 장의 코드를 읽다가 직접 찾은 것이다.

| 항목 | 현재 상태 | 상용이라면 |
| --- | --- | --- |
| 틱 본문의 예외 | **고침**: `ExecuteAsync`가 틱을 `try/catch`로 감싸 로그와 `field.tick.failed`를 남기고 계속 돈다. 고치기 전에는 `try/catch`가 없었다. 예외가 나면 호스트가 멈추고(`StopHost`), 정상 종료 경로는 죽은 루프에 기대 30초 뒤 시한 초과로 끝난다(12.5.3절, 코드에서 도출). 테스트도 없다 | 의도를 문서화해 둘 중 하나로 확정: 틱 전체를 감싸 계속 돌거나, fail-fast하되 루프 없이도 접속자를 저장하는 경로를 둔다 |
| 틱 길이 | 코드 상수(`FieldWorld.TickPeriod`)다. 클라이언트 예측과 시야 주기(`AoiIntervalTicks`)가 이 값에 묶여 있다. 다른 값으로 측정한 기록이 없다 | 설정으로 열고 클라이언트에 서버가 알려 주는 협상 절차를 둔다. 값은 측정으로 정한다 |
| 두 시간축 | 이동과 시야 주기는 틱 수 기준, 입력 유효기간·쿨다운·버프·리스폰·저장은 시각 기준이다(12.4.3절). 긴 정지 뒤에 서로 어긋난다 | 한 시간축(서버 틱 번호)으로 통일하거나, 정지 뒤 보정 규칙을 둔다 |
| 커맨드 비우기 | 큐가 빌 때까지 돈다. 한 틱에 처리하는 개수·시간에 상한이 없다. 큐 상한(8,192)이 간접적으로만 막는다 | 틱 예산을 넘기면 남은 일감을 다음 틱으로 넘기는 예산 기반 비우기 |
| 틱 단계별 계측 | `duration`은 `RunTick` 전체뿐이다. 어느 단계가 비싼지는 코드를 고쳐 따로 재야 한다(12.4.4절에서 일회용 측정 코드를 썼다) | 단계별 히스토그램(비용이 무시할 수준인지 먼저 측정) |
| 과부하 대응 | 지표와 건너뛰기뿐이다. 과부하를 감지해 먼 AOI 빈도를 자동으로 낮추는 일은 없다 | 단계적 품질 저하(AOI 빈도, 저장 주기)와 입장 제한 |
| 링크 송신 루프의 타이머 | 게임 루프와 위상이 맞지 않아 시야 패킷이 만들어진 뒤 약 한 틱을 기다린다(12.3.6절, 도출) | 틱 끝에서 바로 알려 주는 방식(조건 변수·채널) |
| 이상 신고 | 틱마다 `Task.Run`을 상한 없이 만든다(12.3.6절). 신고가 폭주하면 스레드풀 작업이 쌓인다 | 상한 있는 채널 하나에 모으고 한 소비자가 보낸다 |
| 종료 마무리 | 접속자를 **순차로** 저장한다. DB가 느리면 30초 시한을 넘을 수 있다(12.6.2절, 도출) | 레인 상한 안에서 병렬로 저장하고, 시한 안에 못 한 접속자를 목록으로 남긴다 |
| 맵 하나가 한 코어 | 맵 하나의 틱은 한 번에 하나씩 돈다. 단일 맵이 예산을 넘으면 그 맵을 쪼개야 한다 | 맵 분할, 샤딩, 잡 시스템(`docs/game-loop.md`가 이미 대안으로 적었다) |
| 장애 재현 | 입력을 기록하지 않아 틱 단위 리플레이가 불가능하다 | 결정론적 입력 로그와 상태 스냅샷 |
| 측정 | 부하 수치는 한 PC에서 Release/Debug를 섞어 한 번씩 잰 값이다. 500명 이상, 여러 맵 동시, 실제 네트워크는 측정하지 않았다 | 분리된 부하 생성기와 반복 측정 |

### 문서와 코드가 어긋나는 곳

이 장의 코드를 읽으면서 `docs/`의 서술과 현재 코드가 맞지 않는 곳을 찾았다. 문서를 고치는 것은 이 장의 일이 아니므로 사실만 적는다.

| 문서의 서술 | 코드와 실측 |
| --- | --- |
| `docs/backpressure.md`: DB 레인은 "urgent 64 / save 256 / content 128"이고 `DbLane`이 "사망·퇴장 같은 urgent"를 나눈다 | 코드의 레인은 `Admission`, `Save`, `Content`다(`DbLane.cs`). 사망 즉시 저장은 `Save` 레인으로 가고(`OnPlayerDied`가 `BeginPeriodicSave`를 부른다), 퇴장 마지막 저장은 `Admission` 레인이다(`PersistAsync`의 기본값). 이름만 다른 것이 아니라 사망 저장이 "급한 줄"에 서지 않는다 |
| `docs/operations-runbook.md#observability`: `field_tick_duration`은 "커맨드 드레인 + 월드 tick + 포털 검사 + 저장 시작"이다 | 코드의 duration은 `RunTick` 시작부터 끝까지이므로 **시야 발행과 이상 관찰도 포함**한다(12.4.4절 측정에서 시야 발행이 지배적이다). `FieldMetrics.cs:50`의 설명도 같은 누락이다 |
| `docs/operations-runbook.md#observability` 6.1절: SLO "틱 지연 p99 < 10ms" | 부하 없는 Windows에서 직접 관찰한 `delay`의 13.9%가 10~20ms였다. p99가 10ms를 넘는다. 기준선 문서도 같은 분포를 타이머 해상도로 설명한다. 이 SLO는 Windows 개발 환경에서는 항상 어긴 것으로 나오고, 타이머 해상도가 1ms 안팎인 환경(주로 Linux)을 가정한 값으로 읽어야 한다 |
| `docs/game-loop.md`: "지연이 입력 판정과 lease 갱신까지 연쇄된다" | 입장(admission) lease 갱신은 루프 밖에서 직접 처리된다(`Program.cs:168-175`). **writer lease** 갱신만 주기 저장에 실려 루프의 영향을 받는다(12.4.5절) |
| `docs/game-loop.md`: 예산을 넘으면 "다음 실제 틱으로 진행한다" | 실험에서 쌓이는 것은 **최대 한 틱**이고 곧바로 이어 처리될 수 있다(12.4.2절). 틀린 서술은 아니지만 "밀린 틱은 모두 버려진다"로 읽으면 부정확하다 |
| `docs/game-loop.md`: 20Hz는 "CPU·대역폭과 MMO 조작 응답의 균형" | 측정상 틱의 CPU는 예산의 몇 퍼센트이고 대역폭은 틱이 아니라 AOI 주기가 정한다(12.2.5절). 50ms는 측정이 아니라 관례에서 온 값이다 |
| `docs/performance-baseline.md` 4.5절: 큐 상한 "4,096" | 현재 코드의 `MaxPendingCommands`는 **8,192**다(`FieldRuntime.cs:18`). 기준선 측정 시점의 값으로 보이며, 문서가 측정 당시의 기록이라는 점은 맞다 |

이런 어긋남은 대부분 코드가 문서보다 먼저 바뀐 결과로 보인다. 신입 개발자에게 줄 교훈은 하나다. **문서의 숫자와 이름은 코드에서 한 번 더 확인한다.**

---

## 12.8 직접 해 보기

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. 이 절에서 **집필 중 직접 실행해 확인한 것**과 **코드와 문서에서 도출한 기대값**을 구분해 표시한다.

> **표시 규칙**: **[실행 확인]** 집필 중 직접 실행해 값을 얻었다(값은 PC마다 다르다). **[도출]** 코드에서 따져 얻은 기대값이며 실행해 보지 않았다.

### 실습 1. 틱 규칙을 고정한 단위 테스트 실행

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~FieldWorldTickTests|FullyQualifiedName~FieldRuntimeResilienceTests|FullyQualifiedName~FieldWorldSaveScheduleTests"
```

**[실행 확인]** 8개가 모두 통과했다(`통과: 8, 실패: 0`, 175ms). `FieldWorldTickTests`는 대각선 정규화, 이동 속도 버프, 250ms 입력 유효기간, 막힌 축만 멈추기를 고정하고, `FieldRuntimeResilienceTests`는 실패한 커맨드 뒤에도 다음 커맨드가 처리되는 것을 고정한다. 남은 `FieldWorldSaveScheduleTests`는 저장 주기를 다룬다.

### 실습 2. Field 서버 한 대를 띄워 틱 지표 보기

전체 서버를 띄우지 않아도 Field 한 대만으로 틱 지표를 볼 수 있다. DBWorker가 없으면 카탈로그 읽기가 실패하지만(경고 세 줄) 틱은 돈다. Redis는 필요하다(서비스 등록소가 쓴다). WSL의 Redis를 기본 포트가 아닌 곳에 띄우는 예다.

```powershell
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port 6390 --bind 0.0.0.0 --save '' --appendonly no --daemonize yes"
dotnet build FieldServer/FieldServer.csproj -c Debug
$env:Urls = "http://127.0.0.1:35218"          # 전체 서버가 25218을 쓰고 있다면 다른 포트로
$env:Field__GameTcpPort = "35219"
$env:Field__DbWorkerInternalKey = "k1"
$env:Field__InternalKeys__gateway = "k2"
$env:Field__InternalKeys__ops = "k3"
$env:Field__Redis = "127.0.0.1:6390"
$env:Discovery__Redis = "127.0.0.1:6390"
dotnet FieldServer/bin/Debug/net10.0/FieldServer.dll
```

다른 PowerShell 창에서 확인한다.

```powershell
Invoke-RestMethod http://127.0.0.1:35218/health/live
(Invoke-WebRequest http://127.0.0.1:35218/metrics).Content -split "`n" | Select-String "^field_tick_(delay|duration)_seconds_(sum|count)|^field_tick_commands_(sum|count)"
```

**[실행 확인]** 위와 같은 환경변수로(Git Bash로 실행했다. PowerShell 문법으로 옮겨 적었고, PowerShell 그대로 실행해 보지는 않았다) 서버를 띄우고 30초 간격으로 `/metrics`를 두 번 읽었다. `/health/live`는 `{"status":"Healthy","checks":{"field-tick":"Healthy"}}`였고 `field_tick_duration_seconds_count`가 30.6초 동안 612 늘었다(초당 20.0). `duration` 평균은 22.8µs, `delay` 평균은 2.15ms, 10~20ms 칸이 13.9%였다. 12.3.8절의 표가 이 값이다. 확인해 볼 것은 세 가지다.

1. `count`가 초당 20씩 오르는가. 이것이 50ms 박자다.
2. `duration`은 아주 작은데 `delay`는 몇 ms인 이유. 12.4.1절의 표로 설명해 보라.
3. `field_command_failed_total`을 찾아보라. **[실행 확인]** 한 번도 올라가지 않은 카운터는 `/metrics`에 **나타나지 않는다.** 그래서 이 지표의 경보는 "값이 0"이 아니라 "`rate()`가 0보다 크다"로 걸어야 한다.

정상 종료도 볼 수 있다.

```powershell
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:35218/internal/shutdown -Headers @{ "X-Internal-Caller" = "ops"; "X-Internal-Key" = "k3" }
```

**[실행 확인]** 응답(HTTP 200) 뒤에 서버 로그에 `Drain started`, `Field drained. Characters=0 Failed=0`, `Drain finished`가 순서대로 나오고 프로세스가 끝났다(12.6.3절의 로그). 끝나면 Redis도 정리한다(`wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6390 shutdown nosave"`).

### 실습 3. `PeriodicTimer`가 밀린 틱을 합치는 것 보기

`dotnet new console`로 새 프로젝트를 만들고 12.4.2절의 코드를 `Program.cs`에 붙인다. 인자로 잠드는 시간을 바꿔 가며 실행한다.

```powershell
dotnet run -c Release -- 180
dotnet run -c Release -- 70
dotnet run -c Release -- 400
```

**[실행 확인]** 180과 70은 12.4.2절에서 실행했다. 틱 11의 `delay`가 각각 140.5ms와 29.3ms로 "잠든 시간 - 50ms"에 가까웠고, 틱 12가 곧바로 이어졌다. **[도출]** 400ms를 주면 예정 시각이 일곱 번쯤 지나가지만 틱은 한 번만 일어나고 `delay`는 350ms 안팎일 것이다. 해 보고 20틱이 걸린 전체 시간이 어떻게 변하는지 보라. 예상과 다르면 `PeriodicTimer`의 동작을 다시 읽어 보는 계기가 된다.

### 실습 4. 틱 예산을 코드로 재 보기 (도전)

`tests/UnitTests/FieldRuntimeFixture.cs`는 DB 없이 `FieldRuntime`을 조립한다. 이 조립 코드를 빌려 `FieldFixtures.Admission()` 변형으로 플레이어를 여럿 등록하고 `Runtime.RunTick(...)`에 `Stopwatch`를 대면 12.4.4절의 표를 재현할 수 있다. 짝수 틱과 홀수 틱을 나눠 재면 시야 발행의 비중이 보인다. 이 저장소의 테스트에 넣을 것은 아니고(단위 테스트가 시간을 재면 흔들린다) 학습용 일회성 스크립트로만 써야 한다. 이 실습은 **[도출]** 이다. 12.4.4절의 측정에는 같은 방법을 쓴 별도 프로젝트를 사용했다.

### 실습 5. 접속자가 있을 때 지표 보기

**[도출]** 전체 서버(`./tools/local/Start-Servers.ps1`)를 띄우고 TestClient로 접속해 캐릭터를 움직이면 Field의 `/metrics`에서 다음을 볼 수 있을 것이다. `field_characters`가 1, `field_tick_commands`의 합이 입력 횟수만큼 증가, `field_snapshot_sent_bytes_total`이 시야 주기(100ms)에 맞춰 증가한다. 가만히 서 있으면 송신량이 거의 늘지 않아야 한다(변화가 없으면 델타를 보내지 않는다. 16장). 이 실습은 집필 중 실행하지 않았다.

### 도전 과제

- `FieldWorld.TickPeriod`를 25ms로 바꾸면 어떤 테스트가 깨지는가? `TickMoveDistance = 12f` 상수와 `FieldWorldTickTests`의 기대값을 따라가 보고, 클라이언트 쪽에서 같은 가정을 하는 곳(15장)을 찾아라. 실행해 볼 때는 반드시 되돌린다.
- `RunTick`의 `_world.Tick(...)` 줄에 일부러 `throw new InvalidOperationException()`을 넣고 서버를 띄운 뒤 로그를 보라. 12.5.2절의 도출(`StopHost`)이 맞는지, 종료에 얼마나 걸리는지 확인하라(30초 시한을 기다리게 된다). 반드시 되돌린다.
- `FieldRuntimeResilienceTests`에 틱 본문 예외를 다루는 테스트를 추가한다면 무엇을 보증해야 하는가? 12.5.3절의 두 정책(계속 돌기 / fail-fast) 중 어느 쪽을 택하느냐에 따라 달라진다. 먼저 어느 쪽이 맞는지 정하고 그 이유를 한 단락으로 써 보라.
- 시야 발행이 전체 틱 비용의 94~96%라면, `AoiIntervalTicks`를 2에서 4로 올렸을 때 평균 틱 비용은 얼마나 줄겠는가? 12.4.4절의 표로 예측하고 측정 코드로 확인해 보라.

---

## 12.9 정리와 다음 장 연결

- **서버가 시간을 소유한다.** 이동 입력에는 좌표도 시각도 없고(`MoveInput`), 서버가 받은 시각으로 유효기간을 판정한다. 시계를 속일 수 있는 자리를 패킷에서 없앴다.
- **고정 틱은 계산을 결정론적이고 작게 만든다.** 한 걸음이 늘 12px이므로 도착점만 검사하는 충돌이 성립한다. 대가는 과부하 때 게임이 **느려지는** 것이다.
- **월드를 만지는 길은 `_commands` 하나다.** 소켓·HTTP·DB 완료는 일감을 큐에 넣고, 루프가 틱마다 비운다. 그래서 월드에 잠금이 없다. 응답이 필요한 요청은 `OnLoopAsync`로 들어오며 한 번 지날 때마다 다음 틱을 기다린다.
- **틱 안에서는 기다리지 않는다.** 느린 일(저장, 이상 신고, 시야 전달)은 큐에 넣고 돌아오고, 결과는 다음 틱의 커맨드로만 월드에 들어온다.
- **틱 순서는 열 단계다.** 측정 준비, 커맨드(전투 포함), NPC, 플레이어 이동, 격자, 포털, 시야 발행(두 틱마다), 이상 관찰, 저장 시작, 기록. 전투는 별도 단계가 아니라 커맨드다.
- **밀린 틱은 쌓이지 않고 합쳐진다(실험).** `PeriodicTimer`는 최대 한 틱만 기억하고 원래 격자로 돌아온다. 그래서 `delay`를 인접 틱 간격으로 잰다.
- **틱 예산은 거의 비어 있다.** 200명에서 평균 틱은 50ms의 1.7~2.4%이고, 비용의 94~96%가 시야 발행이다. 시뮬레이션은 공짜에 가깝다.
- **약점도 있다.** 틱 본문의 예외는 방어가 없어 호스트가 멈추고 종료 마무리가 죽은 루프에 기댄다. 두 시간축이 섞여 있고 틱 길이는 상수이며 문서와 코드가 어긋난 곳이 있다. 12.7절에 모두 적었다.

코드를 읽다 찾은 약점은 숨기지 않고 12.7절에 적었다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전망 위에 두고, 기록해 두는 것**이다.

다음 **13장 플레이어 상태와 필드 월드 모델**은 이 루프가 매 틱 돌리는 **대상**을 본다. `FieldWorld`가 `PlayerState`와 `FieldNpc`를 어떻게 담는지, 세션과 엔티티가 어떤 관계인지, 상태를 한 번에 하나의 실행만 바꾼다는 규칙이 자료구조에서 어떻게 지켜지는지를 다룬다. 이 장의 `_players`와 `_playerGrid`, `PlayerState`의 `Saving`·`Dirty`·`Transferring` 같은 표시가 그 장의 출발점이다. 이어서 14장(맵·이동·충돌)은 12.3.4절의 `IsWalkable` 한 줄을 풀어 쓰고, 15장(클라이언트 예측)은 "서버와 클라이언트가 같은 식을 같은 간격으로 돌려야 하는 이유"를 이 장의 고정 틱에서 이어받는다.

**함께 읽을 문서**: 고정 틱 게임 루프, [배압과 상한 큐](../part6-concurrency/ch26-actor-queue-backpressure.md), [관측성](../../docs/operations-runbook.md#observability), [성능 기준선](../../docs/performance-baseline.md), [AOI 구현](../../docs/performance-baseline.md#aoi-measurements), [단일 writer와 일관성](../part6-concurrency/ch27-single-writer-lease-epoch.md), [운영 런북](../../docs/operations-runbook.md), [용어집](../appendix/a-glossary.md).

# 15장 클라이언트 예측·보정·보간

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 키보드를 누른 손가락에서 시작한다. 서버가 권위를 쥔 게임에서 캐릭터는 서버가 움직여 준 만큼만 움직여야 하지만, 서버의 답이 돌아올 때까지 기다리면 조작감이 죽는다. 그래서 클라이언트는 **서버가 계산할 결과를 먼저 그려 보고**, 서버의 확정 값이 오면 **틀린 만큼만 고치고**, 남의 캐릭터는 **받은 값 사이를 메워서** 그린다. 이 장은 그 세 가지가 `FieldScene`과 `OnlineVision`에서 어떤 코드로 일어나는지, 서버 쪽 `PlayerState.SetInput`과 `FieldWorld.Tick`이 거기에 어떻게 맞물리는지, 그리고 어디서 어긋나면 화면이 떨리는지를 따라간다.

**먼저 알고 오면 좋은 것**: 서버 권위와 지연이 왜 설계를 지배하는지(2장), 50ms 고정 틱과 두 틱마다 시야 패킷이 나가는 구조(12장), `PlayerState`가 서버 메모리에서 위치를 든다는 것(13장). 서버가 이동 입력을 어떻게 검증하고 충돌을 푸는지는 [14장](ch14-map-movement.md)에서 다루므로 이 장은 그 식을 간단히 요약만 한다. 어떤 엔티티가 언제 시야에 들어오고 나가는지는 [16장](ch16-aoi.md)의 몫이다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 왕복 지연이 있을 때 "서버 응답만 그리는" 캐릭터가 왜 늦게 반응하고, 예측이 그것을 어떻게 없애는지. 그리고 예측이 **서버 권위를 해치지 않는** 이유.
2. 입력 순번, 대기 입력 목록, `Reconcile`의 "확정된 입력 버리기 → 서버 위치로 되돌리기 → 남은 입력 다시 적용하기"가 정확히 무엇을 하는지, 그리고 2픽셀 허용 오차가 **실제로 언제** 작동하는지.
3. 서버 이동 식과 클라이언트 이동 식이 같아야 하는 이유, 이 저장소에서 둘이 어긋나는 곳(클래스별 속도·이동 속도 버프·입력 타이밍), 그리고 PvP·지연 보상이 이 저장소에 없는 이유와 상용에서의 설계 방향.

---

## 15.1 이 장에서 풀 문제

키를 누르면 캐릭터가 걷는다. 이 당연한 일에는 함정이 하나 있다. 이 서버는 **클라이언트가 보낸 위치를 믿지 않는다**(12장). 클라이언트가 보내는 것은 "오른쪽을 누르고 있다"는 **방향**과 입력 **순번**뿐이고, 위치는 서버의 `FieldWorld.Tick`이 50ms마다 계산한다. 그러면 화면의 캐릭터는 서버가 새 위치를 알려 줄 때까지 움직일 수 없다.

얼마나 늦을까. 왕복 지연(RTT)이 110ms라고 하자(저장소 문서가 예로 드는 값이다). 다음 그림은 키를 누른 순간부터 서버가 움직인 결과가 화면에 나타나기까지를 같은 시간 축에 그린 것이다.

![예측이 없을 때와 있을 때 입력 반응 시간 비교](../images/ch15-latency-compare.svg)

위쪽 A는 서버의 답만 그리는 경우다. 입력이 서버까지 가고(55ms), 서버의 다음 틱을 기다리고(0~50ms), 그 결과가 시야 패킷에 실리는 두 틱 중 하나를 기다리고(0~50ms), 링크가 그 패킷을 가져가기를 기다리고(0~50ms), 다시 돌아오는(55ms) 동안 화면은 가만히 있다. 이 단순 모델로 평균 약 185ms, 최소 110ms에서 최대 260ms다. 실제로는 이보다 길다. 저장소 문서가 **네트워크 지연이 없는 루프백**(서버와 부하 봇이 같은 머신)에서 잰 "입력을 보낸 뒤 서버 반영 결과를 볼 때까지"는 p50 112ms였다([부하 측정 기준선](../../docs/performance-baseline.md) 9.2절. 이 책이 다시 재지는 않았다). 네트워크가 0인데도 110ms가 드는 것이다. 여기에 RTT 110ms를 더하면 220ms 안팎이 된다. 사람이 "이 게임은 반응이 굼뜨다"고 느끼기 충분한 값이다.

아래쪽 B가 예측이다. 클라이언트는 입력을 보내는 **그 순간** 서버가 할 계산을 같은 식으로 먼저 해 화면에 적용한다. 반응은 다음 송신 눈금까지 기다리는 0~50ms로 줄어든다. 대신 새 문제가 줄줄이 생긴다.

- **서버가 다르게 계산하면?** 클라이언트가 그려 둔 위치가 틀렸다. 어떻게 알고, 어떻게 고치는가. → **보정(reconciliation)**
- **서버의 답은 과거의 답이다.** 서버가 "x=36"이라고 알려 줬을 때 클라이언트는 이미 그 뒤로 두 걸음을 더 걸었다. 그 두 걸음을 버리면 화면이 뒤로 튄다. → 서버가 아직 모르는 입력을 **다시 적용**
- **남의 캐릭터는 예측할 수 없다.** 남이 다음에 어느 키를 누를지는 내 클라이언트가 모른다. 그저 서버가 100ms마다 알려 주는 위치를 부드럽게 이어 그릴 뿐이다. → **보간(interpolation)**
- **식이 서로 다르면?** 매 서버 응답마다 조금씩 틀리고, 조금씩 고치고, 화면이 떨린다.
- **서버가 입력을 거절하면?** 클라이언트는 어떻게 알아채는가.
- **공격은?** 내 화면에서는 맞았는데 서버의 표적은 이미 움직였다면 누구 말이 맞는가(지연 보상).

> **앞 장 요약 (12~14장)**: Field 서버의 게임 루프는 50ms마다 커맨드 큐를 비우고 월드를 한 걸음 갱신하며, 두 틱에 한 번(`AoiIntervalTicks = 2`, 100ms) 시야 패킷을 만든다(12장). 한 틱의 이동은 `FieldWorld.Tick`이 입력 방향·능력치의 이동 속도·축 분리 충돌로 계산하고 그 위치를 `PlayerState`가 들고 있다(13·14장). 이 장은 그 결과가 **클라이언트 화면에서 어떻게 먼저 그려지고 나중에 고쳐지는지**를 다룬다.

이 장의 중심 질문은 하나다. **"서버가 권위를 가진 채로, 어떻게 클라이언트가 서버의 답을 기다리지 않을 수 있는가?"** 이 저장소의 답은 표준적인 세 기법의 조합이다. 그리고 그 구현이 어디서는 충분하고 어디서는 얇은지를 솔직히 짚는 것이 이 장의 나머지다.

---

## 15.2 큰 그림

### 15.2.1 한눈에 보는 흐름

파란 점이 클라이언트가 보내는 입력이고 주황 점이 서버가 돌려보내는 확인(delta)이다. 파란 세로선이 지금 시각이며 10초마다 처음부터 반복한다. 정지해서 봐도 시간 순서로 읽힌다.

![예측과 보정 타임라인: 입력은 즉시 움직이고 서버의 확인은 뒤늦게 돌아온다](../images/ch15-prediction-timeline.svg)

1. 클라이언트가 50ms마다 입력(방향과 순번)을 보낸다. **보내는 순간** 같은 입력을 로컬 위치에 적용한다(예측). 그림 아래쪽 파란 계단이 화면 위치다.
2. 입력이 55ms 걸려 서버에 도착한다. 서버는 이것을 `_commands` 큐에 넣고, 다음 틱에서 방향을 읽어 한 걸음씩 움직인다. 주황 계단이 서버의 권위 위치다. 서버는 늘 클라이언트의 파란 계단보다 **약 두 걸음 뒤**에 있다.
3. 서버는 두 틱마다 시야 패킷 `EntityDelta`를 만든다. 안에는 **마지막으로 처리한 입력 순번**(`LastProcessedInputSequence`)과 **내 위치**(`SelfX`, `SelfY`)가 들어 있다.
4. delta가 55ms 걸려 돌아온다. 그림의 235ms 시점에 도착한 delta는 `ack=3, x=36`이다. 클라이언트는 이 시점에 입력 5번까지 보냈으므로 서버가 아직 모르는 입력은 4번과 5번이다.
5. 클라이언트는 확정된 입력(1~3)을 목록에서 지우고, 위치를 서버가 알려 준 36으로 되돌린 뒤, 남은 입력 4·5를 다시 적용해 36 → 48 → 60에 도착한다. 처음 예측과 같다. **식이 같으면 화면은 한 픽셀도 움직이지 않는다.**

핵심은 5번이다. 보정은 "서버가 말한 위치로 순간이동하는 것"이 아니라 **"서버가 말한 위치에서 내 미래를 다시 계산하는 것"**이다. 서버가 틀리지 않은 한, 다시 계산한 결과는 이미 그려 둔 결과와 같으므로 사용자는 보정이 일어났는지조차 모른다.

### 15.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **예측(prediction)** | 서버의 답을 기다리지 않고, 입력을 보내면서 같은 계산을 로컬에 먼저 적용하는 것 | `FieldScene.SendAndPredictMove` |
| **입력 순번** | 클라이언트가 이동 입력마다 1씩 올려 붙이는 번호. 서버는 이 번호가 커질 때만 받는다 | `MoveInput.Sequence`, `FieldScene._moveSequence` |
| **대기 입력(pending input)** | 보냈지만 서버가 반영했다고 아직 알려 주지 않은 입력의 목록 | `FieldScene._pendingInputs` |
| **권위 위치** | 서버가 정한 위치. 클라이언트 화면은 이것의 예측 사본일 뿐이다 | `PlayerState.X/Y`, `EntityDelta.SelfX/SelfY` |
| **ack(마지막 처리 순번)** | 서버가 "이 번호까지는 받았다"고 알려 주는 값 | `EntityDelta.LastProcessedInputSequence` |
| **보정(reconciliation)** | 서버의 확정 값으로 예측을 바로잡는 것. 되돌리고 남은 입력을 다시 적용한다 | `FieldScene.Reconcile` |
| **허용 오차** | 이보다 작은 차이는 고치지 않는 문턱. 2픽셀 | `ReconcileToleranceSquared` |
| **보간(interpolation)** | 남의 캐릭터를 받은 위치들 사이를 부드럽게 이어 그리는 것 | `OnlineVision.Interpolate` |
| **지연 보상(lag compensation)** | 서버가 과거 위치를 기억해 두었다가 "발사한 그 순간"의 표적 위치로 판정하는 것 | 이 저장소에 없음 (15.5절) |

용어 정의는 [용어집](../appendix/a-glossary.md)을 따른다. 예측은 점치기가 아니라 **서버와 같은 식을 먼저 돌려 보는 것**이다. 점치기라면 틀리는 것이 정상이지만, 같은 식이라면 틀리는 것은 입력이 서버에서 달리 처리됐다는 신호다.

### 15.2.3 세 가지 기법의 역할 분담과 스레드

화면에 보이는 캐릭터는 두 부류다. 이 장의 모든 코드는 이 분담 위에 서 있다.

| 대상 | 화면 위치의 출처 | 이유 |
| --- | --- | --- |
| **내 캐릭터** | `FieldScene._worldPos` (로컬 예측 + 보정) | 내 입력은 내가 알고 있다. 즉시 반응해야 조작감이 산다 |
| **다른 플레이어·NPC** | `OnlinePlayerView.Position`, `OnlineNpcView.Position` (보간) | 남의 입력은 모른다. 서버가 준 위치를 따라갈 뿐이다 |

한 화면에 두 시간대가 섞인다는 점을 기억해 두자. 내 캐릭터는 **현재**(+서버가 아직 모르는 몇 걸음)를 그리고, 남은 **약 0.2초 전**을 그린다(15.3.9절에서 수치로 본다). 이 어긋남은 상용 게임에서도 근본적으로 피할 수 없고, 15.5절의 지연 보상이 필요한 이유이기도 하다.

같은 흐름을 **어느 스레드가 무엇을 하는가**로 다시 그리면 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant U as 클라이언트<br/>Update(게임 스레드)
  participant R as 클라이언트<br/>수신 루프(비동기 태스크)
  participant G as Gateway
  participant L as Field<br/>링크 수신 루프
  participant F as Field<br/>게임 루프(틱 스레드)
  U->>U: 순번 부여 + 대기 입력에 추가 + 로컬 이동(예측)
  U-)G: MoveInput(순번, 방향) 비동기 송신
  G-)L: ForwardMoveInput
  L->>F: _commands에 SetInput 일감 넣기(기다리지 않음)
  Note over F: 다음 틱: 일감 실행 후 방향대로 한 걸음
  F->>F: 두 틱마다 PublishVision
  F-)G: EntityDelta(ack, 내 위치)
  G-)R: EntityDelta
  R->>U: 이벤트 큐(ConcurrentQueue)에 넣기
  Note over U: 다음 Update: ReceiveOnlineEvents → Reconcile
```

두 곳에서 "스레드 경계"가 있다. 클라이언트에서는 네트워크 수신 루프가 이벤트 큐에 넣고 게임 스레드가 꺼내는 곳(9번), 서버에서는 링크 수신 루프가 `_commands`에 일감을 넣고 틱 스레드가 꺼내는 곳(4번)이다. 양쪽 모두 **상태를 직접 만지지 않고 큐로 넘긴다.** 그래서 `_worldPos`와 `_pendingInputs`에는 잠금이 없다. 이 방식은 6부(24·26장)에서 깊이 다룬다.

### 15.2.4 서버의 이동 식 (요약)

예측이 서버와 "같은 식"이려면 먼저 서버의 식이 무엇인지 알아야 한다. 자세한 설명은 [14장](ch14-map-movement.md)에 있고 여기서는 이 장의 논리에 필요한 부분만 적는다.

- 한 틱(50ms)에 나아가는 거리는 `속도(px/s) × 0.05 × (1 + 이동 속도 버프 %) × 대각선 보정(0.7071)`이다. 기본 속도 240px/s면 한 틱 12px, 대각선이면 약 8.49px이다.
- X축과 Y축을 **따로** 움직이며 각 축마다 `MapCatalog.IsWalkable`로 걸을 수 있는 칸인지 본다. 막힌 축만 멈추고 다른 축은 미끄러진다.
- 입력은 "한 번 보내면 한 걸음"이 아니라 **"방향을 알려 주면 서버가 그 방향으로 틱마다 한 걸음씩 간다."** 마지막 입력이 250ms 넘게 끊기면 멈춘다(15.3.4절). 이 차이가 15.4절의 여러 문제의 뿌리다.

---

## 15.3 코드 따라가기

### 15.3.1 입력 만들기: 50ms 송신 눈금

온라인 모드에서 `FieldScene.Update`는 매 프레임 키보드를 읽어 방향 `dx`, `dy`를 만든다. 입력은 장비창이 열려 있거나 서비스 대화 중이거나 **죽었으면** 막힌다(156행의 `!_dead`). 방향을 만든 뒤 아래 조건으로 입력을 **50ms마다 한 번** 보낸다.

```csharp
            if (_leaveTask is null && !_reconnecting && gameTime.TotalGameTime >= _nextMoveSend)
            {
                _nextMoveSend = gameTime.TotalGameTime + TimeSpan.FromMilliseconds(ServerTickMs);
                SendAndPredictMove((sbyte)Math.Sign(dx), (sbyte)Math.Sign(dy));
            }
```
*`TestClient/Scenes/FieldScene.cs:198-202`*

- **198행** 재접속 중이거나 퇴장 중이 아니고, 지난 송신에서 50ms가 지났을 때만 보낸다.
- **200행** 다음 송신 시각을 **지금 + 50ms**로 잡는다. 이전 예정 시각에 50ms를 더하는 방식(`+=`)이 아니다. 그래서 프레임이 한 번 지연되면 그만큼 눈금이 밀리고, 늦은 만큼 따라잡는 **몰아 보내기가 없다.** 입력 빈도 상한(Gateway 초당 40, 플레이어당 초당 30)을 넘는 일이 없는 장점이 있지만, 15.4.5절에서 보듯 눈금이 밀리면 예측 이동량도 줄어드는 단점이 있다.
- **201행** `Math.Sign`으로 방향을 -1, 0, 1로 만든다. 방향 성분은 `sbyte`다. 키를 **누르고 있지 않아도**(0, 0) 입력을 보낸다. 즉 가만히 서 있는 클라이언트도 초당 20개의 이동 입력을 보낸다. "정지"가 서버에도 입력으로 전달되어야 서버가 멈추고, 순번이 계속 올라가야 서버의 `LastProcessedInputSequence`도 올라가 보정 기준이 갱신되기 때문이다.

이 눈금에는 알아 둘 부작용이 하나 있다. **로컬 이동이 이 송신 눈금에서만 일어난다는 것**이다(다음 절). 오프라인 모드는 프레임마다 `MoveSpeed * dt`만큼 움직이지만(224~228행) 온라인 모드는 그 분기를 타지 않는다. 그래서 온라인에서 내 캐릭터는 60fps로 부드럽게 미끄러지지 않고 **초당 20번, 12px씩 계단으로** 움직인다. 서버와 같은 눈금에 맞춘 대가이며, 15.6절의 한계 목록에 들어간다.

### 15.3.2 예측: 순번, 대기 입력, 로컬 이동

저장소가 예측에 쓰는 상태는 다음 두 줄이 전부다.

```csharp
    // 서버가 아직 반영했다고 알려 주지 않은 내 입력. 보정할 때 이 목록을 다시 적용한다.
    private readonly List<(uint Sequence, sbyte X, sbyte Y)> _pendingInputs = [];
    private uint _moveSequence;
```
*`TestClient/Scenes/FieldScene.cs:43-45`*

`_pendingInputs`가 "서버가 아직 반영했다고 알려 주지 않은 입력" 목록이다. 항목은 `(Sequence, X, Y)` 튜플로, 순번과 방향 두 성분만 담는다. 이 목록이 15.3.7절의 `Reconcile`이 "다시 적용할 입력"의 원본이다. 예측이 쓰는 상수는 셋이다.

```csharp
    private const float MoveSpeed = 240f; // 픽셀/초
    private const float ServerTickMs = 50f;          // 서버 게임 루프 주기. 예측이 서버와 같은 눈금으로 움직여야 한다.
    private const float ReconcileToleranceSquared = 4f; // 2픽셀. 이보다 작은 차이는 보정하지 않는다.
```
*`TestClient/Scenes/FieldScene.cs:79-81`*

- **79행** 클라이언트가 기억하는 이동 속도다. 240이라는 **상수 하나**다. 서버는 클래스·레벨별 능력치 표에서 속도를 읽는데(15.3.10절), 클라이언트는 그것을 모른다.
- **80행** 서버의 게임 루프 주기. 한 번 보낼 때 서버의 한 틱만큼만 움직이기 위해 쓴다.
- **81행** 2픽셀의 **제곱**이다(4). 거리를 비교할 때 제곱근 계산을 피하려고 제곱끼리 비교한다.

입력 한 번의 처리는 다음 함수다.

```csharp
    private void SendAndPredictMove(sbyte x, sbyte y)
    {
        var sequence = ++_moveSequence;
        _pendingInputs.Add((sequence, x, y));
        ApplyInput(x, y);
        _ = SendMoveAsync(sequence, x, y);
    }
```
*`TestClient/Scenes/FieldScene.cs:566-572`*

- **568행** 순번을 먼저 하나 올린다. `_moveSequence`는 이 씬이 살아 있는 동안 계속 커지기만 한다. 서버가 "더 큰 번호만 받는다"는 규칙으로 중복과 역순을 걸러 내기 때문이다.
- **569행** 대기 입력에 추가한다. **보내기 전에** 기록한다는 점이 중요하다. 전송이 아무리 늦어도 이 입력은 이미 "서버가 모르는 입력"으로 목록에 올라 있다.
- **570행** 로컬 위치에 적용한다. 이것이 **예측**이다.
- **571행** 전송은 `_ =`로 기다리지 않고 던진다. 게임 스레드는 네트워크 쓰기를 기다리지 않는다.

전송 함수는 예외를 삼킨다.

```csharp
    private async Task SendMoveAsync(uint sequence, sbyte x, sbyte y)
    {
        try { await Ctx.Gateway.SendMoveInputAsync(sequence, x, y, CancellationToken.None); }
        catch (Exception) { }
    }
```
*`TestClient/Scenes/FieldScene.cs:574-578`*

`catch (Exception) { }`는 의도된 선택이다. 이동 입력은 초당 20번 나가고 하나가 사라져도 다음이 곧 온다. 연결이 정말 끊겼다면 수신 루프가 `Disconnected` 이벤트를 올려 재접속 절차로 간다(11장). 다만 **조용히 삼키므로** 송신 실패를 지표로 셀 수 없다는 점은 짚어 둔다.

로컬 이동 식은 다음과 같다.

```csharp
    private void ApplyInput(sbyte x, sbyte y)
    {
        if (x == 0 && y == 0) return;
        var scale = x != 0 && y != 0 ? 0.70710678f : 1f;
        var distance = MoveSpeed * (ServerTickMs / 1000f) * scale;
        var nextX = _worldPos.X + x * distance;
        if (CanStand(nextX, _worldPos.Y)) _worldPos.X = nextX;
        var nextY = _worldPos.Y + y * distance;
        if (CanStand(_worldPos.X, nextY)) _worldPos.Y = nextY;
    }
```
*`TestClient/Scenes/FieldScene.cs:581-590`*

- **583행** (0, 0) 입력은 위치를 바꾸지 않는다.
- **584행** 대각선이면 0.70710678을 곱한다. 서버와 **같은 상수**다.
- **585행** 한 걸음의 거리는 `240 × 0.05 = 12px`다.
- **586~589행** X를 먼저, Y를 나중에 움직이되 **축마다 `CanStand`로 막힌 칸인지 본다.** `CanStand`는 `MapCatalog.IsWalkable`을 부르며(544행), 이 클래스는 서버가 쓰는 것과 같은 `SharedWorld` 라이브러리의 같은 맵 자료를 읽는다. **충돌 판정의 코드와 자료를 서버와 클라이언트가 공유한다**는 것이 이 구조의 가장 큰 보증이다.

### 15.3.3 입력이 서버 월드에 닿기까지

입력 패킷은 작다. 순번 하나와 방향 두 개가 전부다.

```csharp
[MemoryPackable]
public partial class MoveInput : PacketBase
{
    [MemoryPackOrder(3)] public uint Sequence { get; set; }
    [MemoryPackOrder(4)] public sbyte DirectionX { get; set; }
    [MemoryPackOrder(5)] public sbyte DirectionY { get; set; }
}
```
*`SharedProtocol/Messages.cs:169-175`*

**위치 필드가 없다.** 이 한 가지가 이동 핵(위치를 조작해 순간이동하는 부정)을 구조적으로 막는다(15.4.7절). 서버로 가는 길은 다음과 같다.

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

- **20행** 인증된 사용자이고 Field 입장이 **활성(active)**인 세션만 통과한다(10장의 pending/active 구분이 여기서 쓰인다). 입장 중이거나 끝난 세션의 입력은 조용히 버린다.
- **22행** 방향 값이 -1~1을 벗어나면 버린다. 서버에도 같은 검사가 한 번 더 있다(15.3.4절). 방어를 한 곳에만 두지 않는다.
- **23~24행** Field 링크로 전달하고 기다리지 않는다. `.Observe(...)`는 비동기 작업의 예외를 로그로 남기는 도우미다(25장).

Field 쪽 링크 수신 루프는 이것을 게임 루프의 큐에 **넣기만 하고** 다음 패킷을 읽으러 간다.

```csharp
            if (packetId == (ushort)InternalFieldPacketId.ForwardMoveInput)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardMoveInput>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 큐에 넣고 바로 다음 패킷을 읽는다. 여기서 기다리면 한 맵의 입력 처리량이
                // 게임 루프 주기(초당 20건)에 묶인다(docs/performance-baseline.md 4.1).
                _runtime.QueueMove(session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId, forwarded.RouteEpoch, forwarded.Input);
                continue;
```
*`FieldServer/Networking/FieldGameServer.cs:97-104`*

주석이 이유를 말한다. 예전에는 수신 루프가 입력 하나를 넣고 게임 루프가 처리할 때까지 **기다렸고**, 그러면 한 맵의 입력 처리량이 틱 주기에 묶여 초당 20건이 상한이었다. 이동 입력에는 돌려줄 답이 없으니 기다릴 이유가 없다([부하 측정 기준선](../../docs/performance-baseline.md) 4.1절). 이 수정으로 맵당 처리량이 약 2,400건/초가 됐다고 문서가 기록한다. 큐에 넣는 쪽은 다음이다.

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

- **123행** 큐가 가득 차면 입력을 **버린다**(`ReportRejected`). 이동 입력은 버려도 다음이 오므로 안전한 선택이다. 배압은 26장이 다룬다.
- **124행** 시각을 **받은 순간**에 찍는다. 처리되는 틱의 시각이 아니다. 나중에 입력 빈도 제한을 도착 시각으로 판정하기 위해서다(주석 117~120행).
- **127~128행** 검증(주인 Gateway·세션·route epoch)은 **큐에서 실행될 때** 틱 스레드가 한다. 기다리는 사이 캐릭터가 나갔을 수 있기 때문이다(12장에서 같은 이유를 봤다).
- **129행** 마침내 `ApplyMove` → `PlayerState.SetInput`이다.

### 15.3.4 서버는 입력을 어떻게 소비하는가: 방향 래치

여기가 이 장에서 가장 중요한 서버 쪽 코드다. 서버가 입력을 받는 방식을 이해하지 못하면 예측과 보정이 왜 이렇게 생겼는지, 왜 어긋나는지를 알 수 없다.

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

- **136행** 한 줄에 거절 조건이 모두 있다. 죽었거나(`Dead`), 이동이 차단됐거나(`MovementBlocked`), 맵 전이 중이거나(`Transferring`), 방향이 -1~1을 벗어났거나, **순번이 마지막 순번 이하**면(`input.Sequence <= LastInputSequence`) 거절한다. 거절은 `false` 반환뿐이고 클라이언트에게 알리지 않는다.
- **137~142행** 1초 창에서 입력이 `MaxInputsPerSecond`(30)개를 넘으면 거절하고, 위반이 3번 쌓이면 이동을 영구 차단한다(`MovementBlocked`). 클라이언트는 초당 20개를 보내므로 정상이면 걸리지 않는다. 이 한도는 Gateway의 토큰 버킷(초당 30, `GatewayOptions.cs:93`)과 **이중**으로 걸려 있고, 두 숫자는 같은 30으로 맞춰져 있다.
- **143행** 받아들인 입력은 **순번, 방향 X·Y, 도착 시각** 네 값을 덮어쓴다. 입력을 큐에 쌓지 않는다. **마지막 입력 하나만** 남는다.
- **144~145행** 바라보는 방향을 갱신하고 입력 간격 이상 징후를 기록한다(15.4.7절).

입력 하나가 `SetInput`에서 지나는 판정을 순서대로 그리면 다음과 같다. 위쪽 두 거절은 **클라이언트에게 알리지 않는다**는 점을 기억해 두자(15.4.4절).

```mermaid
flowchart TD
  A[SetInput 호출] --> B{"죽음 · 이동 차단 · 전이 중 ·<br/>방향 범위 밖 · 순번 ≤ 마지막 순번?"}
  B -- 예 --> R1["거절: false 반환<br/>클라이언트에 통지 없음"]
  B -- 아니오 --> C{"1초 창의 입력 수 > 30?"}
  C -- 예 --> V["거절 + 위반 횟수 1 증가"]
  V --> W{"위반 ≥ 3?"}
  W -- 예 --> BL["MovementBlocked = true<br/>코드에서 풀리지 않음"]
  W -- 아니오 --> R1
  C -- 아니오 --> D["순번 · 방향 · 도착 시각을 덮어쓴다"]
  D --> E["이후 틱마다 그 방향으로 한 걸음<br/>250ms 넘게 입력이 없으면 정지"]
```

이것이 **방향 래치**다. 서버는 "입력 하나 = 한 걸음"으로 처리하지 않는다. 입력은 **"지금부터 이 방향으로 가라"는 상태 설정**이고, 실제 이동은 틱이 한다.

```csharp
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
```
*`FieldServer/World/FieldWorld.cs:99-110`*

- **102행** 죽었거나, **마지막 입력이 250ms를 넘게 지났거나**, 방향이 (0, 0)이면 이번 틱은 이동하지 않는다. 250ms는 상수 `InputExpiry`(13행)다. 입력이 끊겨도(예: 클라이언트가 죽어도) 캐릭터가 영원히 걸어가지 않게 하는 안전장치이면서, 입력이 한두 개 늦어도 멈추지 않는 여유다. `FieldWorldTickTests`가 이것을 고정한다(250ms는 이동, 251ms는 정지).
- **103~105행** 거리 계산. **능력치 표의 속도**(`player.MoveSpeed`)와 **이동 속도 버프**가 들어간다. 클라이언트에는 둘 다 없다.
- **106~109행** 축 분리 충돌.

이제 15.2.1절의 그림이 왜 그렇게 생겼는지 알 수 있다. 서버는 입력이 오지 않은 틱에도 **계속 걷는다.** 걷는 횟수는 **틱 수**로 정해지고, 클라이언트가 예측한 걸음 수는 **보낸 입력 수**로 정해진다. 둘이 평균적으로 같은 것은 둘 다 50ms 주기이기 때문이지, 입력과 걸음이 1:1로 묶여 있어서가 아니다. 이 구조는 단순하고 입력 유실에 관대하지만, 도착 간격이 흔들릴 때 예측과 서버가 한 걸음(12px)씩 어긋나는 원인이 된다(15.4.3절).

입력 순번과 빈도 제한은 단위 테스트가 고정한다. 아래는 순번 규칙을 보이는 테스트다.

```csharp
    [Fact]
    public void SetInput_순번이_커져야_받는다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        var now = time.GetTimestamp();

        Assert.True(player.SetInput(Input(5), now));
        Assert.False(player.SetInput(Input(5), now));
        Assert.False(player.SetInput(Input(4), now));
        Assert.Equal(5u, player.LastInputSequence);

        Assert.True(player.SetInput(Input(6), now));
        Assert.Equal(6u, player.LastInputSequence);
    }
```
*`tests/UnitTests/PlayerInputTests.cs:12-26`*

같은 순번(5)을 두 번 보내면 두 번째는 거절되고, 더 작은 순번(4)도 거절되며, 마지막 순번은 5로 남는다. 이 규칙이 **중복 전송과 순서 뒤바뀜을 모두 무해하게 만든다**(15.4.2절).

### 15.3.5 서버의 답: `EntityDelta`

서버가 클라이언트에게 돌려주는 확인은 시야 패킷(16장)의 한 종류인 `EntityDelta`에 실려 간다. 이동 보정에 쓰이는 필드는 둘이다.

```csharp
/// <summary>
/// 이번 tick에 바뀐 것들. 바뀐 것이 없어도 매 주기 보낸다 —
/// <see cref="LastProcessedInputSequence"/>가 클라이언트 예측 보정의 기준이라 끊기면 안 된다.
/// </summary>
[MemoryPackable]
public partial class EntityDelta : PacketBase
{
    [MemoryPackOrder(3)] public int MapId { get; set; }
    [MemoryPackOrder(4)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(5)] public long ServerTick { get; set; }

    /// <summary>서버가 마지막으로 반영한 내 입력 번호. 이 번호 뒤의 입력만 다시 적용한다.</summary>
    [MemoryPackOrder(6)] public uint LastProcessedInputSequence { get; set; }

    /// <summary>내 권위 위치. 남의 위치와 달리 양자화하지 않는다 — 보정 기준이라 오차가 그대로 떨림이 된다.</summary>
    [MemoryPackOrder(7)] public float SelfX { get; set; }
    [MemoryPackOrder(8)] public float SelfY { get; set; }
```
*`SharedProtocol/AoiPackets.cs:61-77`*

- **62~63행** 주석이 이 패킷의 설계 원칙을 말한다. **바뀐 것이 없어도 매 주기 보낸다.** 시야에 변화가 없는 가만히 선 캐릭터도 delta를 받아야 `LastProcessedInputSequence`가 갱신되고, 클라이언트의 대기 입력이 비워진다. 아래 `AoiTests`가 이것을 고정한다.
- **72~73행** 서버가 마지막으로 반영한 입력 번호.
- **75~77행** **내 권위 위치**. 남의 위치와 달리 `ushort`로 양자화하지 않고 `float` 그대로 보낸다. 주석이 이유를 말한다. 보정의 기준이라 오차가 그대로 떨림이 되기 때문이다([네트워크 프로토콜](../part2-network/ch04-packets.md)의 좌표 표).

패킷은 이렇게 만들어진다.

```csharp
    // 바뀐 것이 없어도 한 통은 반드시 보낸다. 클라이언트 예측 보정이 이 패킷의 입력 번호를 기준으로 삼는다.
    private void EmitDeltas(PlayerState viewer, long tick, IAoiPacketSink sink)
    {
        var index = 0;
        var npcIndex = 0;
        do
        {
            var players = Slice(_playerDeltas, ref index, MaxPlayerDeltasPerPacket);
            var npcs = Slice(_npcDeltas, ref npcIndex, MaxNpcDeltasPerPacket);
            sink.QueueAoiPacket(viewer, new EntityDelta
            {
                MapId = viewer.MapId,
                RouteEpoch = viewer.RouteEpoch,
                ServerTick = tick,
                LastProcessedInputSequence = viewer.LastInputSequence,
                SelfX = viewer.X,
                SelfY = viewer.Y,
                Players = players,
                Npcs = npcs,
            }, PacketId.EntityDelta);
        }
        while (index < _playerDeltas.Count || npcIndex < _npcDeltas.Count);
    }
```
*`FieldServer/World/AoiPublisher.cs:190-212`*

- **204행** `viewer.LastInputSequence`가 ack다. `SetInput`이 받아들인 **마지막** 순번이다(15.3.4절).
- **205~206행** 위치는 `viewer.X`, `viewer.Y` 그대로다. 틱이 끝난 **그 시점**의 값이다.
- **195~211행** `do ... while`이라 보이는 엔티티가 많아 여러 패킷으로 쪼개져도 **최소 한 통은** 나간다. 쪼개진 각 통에는 같은 ack와 위치가 반복해서 들어가고, 클라이언트는 통마다 `Reconcile`을 부른다. 같은 값이므로 두 번째부터는 아무 일도 하지 않는다.

delta가 나가는 시점은 틱 루프에 있다.

```csharp
        if (_tick % _options.AoiIntervalTicks == 0) PublishVision();
```
*`FieldServer/World/FieldRuntime.cs:1338-1338`*

`_tick`을 올린 직후 `AoiIntervalTicks`(기본 2)마다 한 번이다. 즉 **100ms에 한 번**, 입력이 반영된 틱의 결과를 내보낸다. 12장에서 본 대로 이 패킷은 `_publicPackets` 큐에 쌓이고 링크가 다음 틱에 가져간다.

바뀐 것이 없어도 delta가 나간다는 약속은 테스트로 고정되어 있다.

```csharp
    [Fact]
    public void 바뀐_것이_없어도_Delta는_매_주기_나간다()
    {
        // 클라이언트 예측 보정이 이 패킷의 LastProcessedInputSequence를 기준으로 삼기 때문이다.
        var options = Options();
        var time = new FakeTimeProvider();
        var world = NewWorld(options, time);
        var publisher = new AoiPublisher(world, options);
        var sink = new RecordingSink();
        var viewer = Add(world, characterId: 1, x: 1312, y: 896);

        publisher.Publish(viewer, cycle: 1, tick: 1, time.GetTimestamp(), sink);
        sink.Clear();
        publisher.Publish(viewer, cycle: 2, tick: 2, time.GetTimestamp(), sink);

        var delta = Assert.Single(sink.Deltas);
        Assert.Empty(delta.Players);
        Assert.Equal(1312f, delta.SelfX);
    }
```
*`tests/UnitTests/AoiTests.cs:90-108`*

`Assert.Single(sink.Deltas)`는 변화가 없는데도 delta가 정확히 한 통 나갔음을, `Assert.Empty(delta.Players)`는 엔티티 목록이 비었음을, `Assert.Equal(1312f, delta.SelfX)`는 내 위치가 실려 있음을 확인한다.

### 15.3.6 클라이언트가 답을 받는 길

수신 루프는 delta를 역직렬화해 **이벤트 큐에 넣을 뿐**이다(`GatewayClient.cs:382-385`). 게임 스레드가 `Update` 안에서 큐를 비우며 분기한다.

```csharp
            else if (networkEvent.Type == GatewayEventType.EntityDelta && networkEvent.Delta is not null)
            {
                if (networkEvent.Delta.MapId != _mapId) continue;
                if (_vision.IsStale(networkEvent.Delta.RouteEpoch, networkEvent.Delta.ServerTick)) continue;
                ObserveHealth(networkEvent.Delta, (float)gameTime.TotalGameTime.TotalSeconds);
                _vision.Apply(networkEvent.Delta);
                Reconcile();
            }
```
*`TestClient/Scenes/FieldScene.cs:994-1001`*

- **996행** 다른 맵의 패킷이면 버린다. 맵 전이 직후 늦게 도착한 패킷이다.
- **997행** `IsStale`이 route epoch와 서버 틱으로 **지나간 패킷**을 걸러 낸다. 아래에서 본다.
- **999행** `Apply`가 ack와 내 위치를 `OnlineVision`에 저장한다.
- **1000행** 곧바로 `Reconcile`이다. delta마다 한 번씩, 즉 100ms마다 보정이 일어난다.

stale 판정과 저장은 다음과 같다.

```csharp
    /// <summary>지나간 route의 패킷인가. 맵 전이 직후에 늦게 도착한 것들을 걸러 낸다.</summary>
    public bool IsStale(long routeEpoch, long serverTick)
        => routeEpoch < RouteEpoch || (routeEpoch == RouteEpoch && serverTick < ServerTick);
```
*`TestClient/Networking/OnlineVision.cs:52-54`*

```csharp
    public void Apply(EntityDelta delta)
    {
        if (IsStale(delta.RouteEpoch, delta.ServerTick)) return;
        Advance(delta.MapId, delta.RouteEpoch, delta.ServerTick);
        // Enter를 아직 못 받은 엔티티의 delta는 버린다. 만들 수 있는 정보가 없다.
        foreach (var player in delta.Players)
            if (Players.TryGetValue(player.CharacterId, out var view)) view.Apply(player);
        foreach (var npc in delta.Npcs)
            if (Npcs.TryGetValue(npc.NpcId, out var view)) view.Apply(npc);
        LastProcessedInputSequence = delta.LastProcessedInputSequence;
        SelfPosition = new Vector2(delta.SelfX, delta.SelfY);
        HasServerState = true;
    }
```
*`TestClient/Networking/OnlineVision.cs:72-84`*

- **53~54행** `routeEpoch`가 현재보다 작으면(옛 route의 패킷) 버린다. 같은 route에서 `serverTick`이 이미 본 것보다 **작으면** 버린다. 같은 틱은 통과한다. 위의 쪼개진 패킷이 같은 틱을 가지기 때문이다.
- **81~83행** 이 세 줄이 보정의 재료다. 마지막 처리 순번, **양자화하지 않은** 내 위치, 그리고 "서버 기준을 한 번이라도 받았는가"를 표시하는 `HasServerState`다.
- **76~80행** 아직 `Enter`를 받지 못한 엔티티의 delta는 버린다. 시야 집합은 16장에서 다룬다.

delta를 **순서대로** 받는다는 가정은 TCP 위에서 성립한다. 15.4.2절에서 이것을 다시 본다.

### 15.3.7 보정: `Reconcile` 한 줄씩

드디어 이 장의 이름이 붙은 함수다.

```csharp
    private void Reconcile()
    {
        if (!_vision.HasServerState) return;
        _pendingInputs.RemoveAll(input => input.Sequence <= _vision.LastProcessedInputSequence);
        if (Vector2.DistanceSquared(_worldPos, _vision.SelfPosition) <= ReconcileToleranceSquared) return;

        _worldPos = _vision.SelfPosition;
        foreach (var input in _pendingInputs) ApplyInput(input.X, input.Y);
    }
```
*`TestClient/Scenes/FieldScene.cs:596-604`*

한 줄씩 읽는다.

- **598행** 서버 기준을 아직 못 받았으면(`HasServerState`가 false) 아무것도 하지 않는다. 입장 직후나 맵 전이·재접속 직후가 그렇다. 15.3.6절의 코드 경로에서는 `Apply`가 이 값을 true로 만든 뒤에 호출하므로 이 가드는 실제로는 **방어용**이다.
- **599행** **확정된 입력을 버린다.** 순번이 `LastProcessedInputSequence` 이하인 입력은 서버가 이미 반영했다. 남는 것은 서버가 **아직 모르는** 입력뿐이다. 이 줄은 위치 비교보다 **앞에** 있다는 점에 주의하자. 허용 오차 안이라 보정을 건너뛰는 경우에도 대기 입력은 항상 정리된다.
- **600행** 현재 로컬 위치와 서버 위치의 거리 제곱이 4 이하면 **아무것도 하지 않고 돌아간다.**
- **602행** 위치를 **서버가 알려 준 위치로 되돌린다.** 이 순간 `_worldPos`는 서버가 확인한 과거 시점의 위치다.
- **603행** 남은 대기 입력을 **오래된 것부터 차례로** `ApplyInput`으로 다시 적용한다. 서버가 아직 모르는 걸음만큼 "미래"를 다시 쌓는 것이다.

602행과 603행은 **같은 프레임 안**에서 연달아 일어난다. 화면은 한 프레임 동안에도 서버 위치로 물러난 모습을 그리지 않는다. `Draw`는 `Update`가 끝난 뒤에 불리고, 그때 `_worldPos`는 이미 재적용이 끝난 값이다.

판정의 흐름만 따로 그리면 다음과 같다.

```mermaid
flowchart TD
  A[EntityDelta 도착] --> B{"같은 맵이고<br/>지나간 패킷이 아닌가?"}
  B -- 아니오 --> X[버린다]
  B -- 예 --> C["Apply: 마지막 처리 순번과<br/>내 위치 저장"]
  C --> D["대기 입력에서<br/>순번 ≤ ack 삭제"]
  D --> E{"예측 위치와 서버 위치의<br/>거리 제곱 ≤ 4?"}
  E -- 예 --> F["아무것도 하지 않는다<br/>(이동 중에는 거의 해당 없음)"]
  E -- 아니오 --> G["위치 = 서버 위치"]
  G --> H["남은 대기 입력을<br/>순서대로 재적용"]
```

다음은 15.2.1절의 235ms 시점을 단계별로 쪼갠 그림이다.

![Reconcile이 대기 입력 큐와 위치를 바꾸는 네 단계](../images/ch15-reconcile-steps.svg)

- ① delta 도착 직전: 대기 입력은 [3, 4, 5], 로컬 위치 60. delta는 `ack=3, x=36`.
- ② `RemoveAll(Sequence <= 3)`: 3번이 지워지고 [4, 5]가 남는다.
- ③ 거리 제곱 `|60-36|² = 576 > 4`이므로 보정한다. 위치를 36으로 되돌린다.
- ④ 입력 4, 5를 다시 적용해 36 → 48 → 60. **처음 예측(60)과 같다.**

입력 하나의 수명을 상태도로 그리면 다음과 같다.

```mermaid
stateDiagram-v2
  [*] --> 대기: SendAndPredictMove<br/>(목록에 추가 + 로컬 적용)
  대기 --> 확정: delta의 ack >= 순번<br/>(RemoveAll로 삭제)
  대기 --> 폐기: 맵 전이 · 재접속 · 입장<br/>(Clear)
  대기 --> 대기: 서버가 거절<br/>(ack가 멈춰 영영 안 지워짐)
  확정 --> [*]
  폐기 --> [*]
```

"대기 → 대기" 화살표가 이 설계의 약점이다. 서버가 입력을 거절하면 ack가 멈추고, 클라이언트의 대기 입력은 **서버가 아직 모르는 입력**으로 영원히 남는다. 15.4.4절에서 시뮬레이션으로 본다.

Reconcile이 불리기까지의 프레임 순서도 정리해 둔다. 한 프레임 안에서 **보정이 새 예측보다 먼저** 일어난다는 점이 중요하다.

```mermaid
flowchart LR
  A[키보드 읽기<br/>dx, dy] --> B[ReceiveOnlineEvents<br/>큐 비우기]
  B --> C{delta?}
  C -- 예 --> D[Apply 후 Reconcile]
  C -- 아니오 --> E
  D --> E[Interpolate<br/>남의 캐릭터]
  E --> F{50ms 눈금?}
  F -- 예 --> G[SendAndPredictMove<br/>새 입력 예측]
  F -- 아니오 --> H[Draw]
  G --> H
```

보정(D)이 끝난 위치 위에 새 입력(G)이 쌓이므로, 방금 서버 위치에서 다시 계산한 값이 곧바로 다음 예측의 출발점이 된다.

### 15.3.8 허용 오차 2픽셀의 진짜 역할

`docs/client-prediction.md`는 이렇게 설명한다. "차이가 2픽셀 이하면 작은 부동소수점 차이로 보고 보정하지 않아 떨림을 줄인다." 코드의 주석(594행)도 같은 취지다. 그런데 600행이 비교하는 것은 **`_worldPos`(대기 입력이 이미 반영된 예측 위치)와 `SelfPosition`(대기 입력이 반영되지 않은 서버 위치)**다. 대기 입력이 한 개라도 있으면 두 값은 **정상이어도** 12px 이상 다르다.

따라서 다음이 성립한다.

- **이동 중**(대기 입력이 평균 2개, RTT 110ms에서 약 24px 차이)에는 600행의 비교가 **거의 항상 "허용 오차 초과"로 판정**되어 602~603행이 매번 실행된다. 식이 같으면 재적용 결과가 원래 위치와 같으므로 화면은 변하지 않는다. 허용 오차는 아무 역할도 하지 않는다.
- **정지 중**(대기 입력이 0 또는 방향 (0, 0)뿐)에는 두 위치가 거의 같으므로 허용 오차가 작동한다. 이때 허용 오차는 부동소수점 오차나 식 차이로 생긴 **2픽셀 미만의 잔여 오차를 그대로 두는** 역할을 한다.

이 판정이 시뮬레이션에서 어떻게 나왔는지는 15.4.1절의 표(A, L행)에 있다. RTT 110ms로 1초를 걷는 동안 delta 26개 중 11개가 보정 경로(재설정 + 재적용)를 탔지만 **실제로 위치가 바뀐 것은 0번**이었고, 허용 오차를 0으로 바꿔도(L행) 결과가 같았다. 즉 "허용 오차를 0으로 바꿔 떨림을 본다"는 학습 과제(`docs/learning-path.md`)는 **식이 정확히 같을 때는 아무 차이도 보여 주지 못한다.** 떨림이 보이려면 식이 어긋나야 한다(15.4.5절).

더 정확한 구현은 **재적용한 결과**와 현재 위치를 비교하는 것이다. 단순화한 스케치는 다음과 같다(이 저장소의 코드가 아니다).

```csharp
// 단순화한 스케치. 저장소에 없다.
var corrected = serverPosition;
foreach (var input in _pendingInputs) corrected = Apply(corrected, input);
if (Vector2.DistanceSquared(_worldPos, corrected) <= ToleranceSquared) return; // 같은 시점끼리 비교
_worldPos = corrected;
```

이렇게 하면 허용 오차가 "이동 중에도" 의미 있는 문턱이 된다. 지금 구현이 동작에 문제를 일으키지는 않는다(재적용은 같은 값을 만들 뿐이다). 다만 **문서가 설명하는 허용 오차의 효과가 코드가 실제로 하는 일과 다르다**는 점은 기록해 둔다(15.6절).

### 15.3.9 다른 플레이어·NPC: 보간

남의 캐릭터는 입력을 모르므로 예측할 수 없다. 서버가 100ms마다 알려 주는 위치를 부드럽게 따라갈 뿐이다. 받는 쪽은 다음과 같다.

```csharp
    public void Apply(PlayerDeltaData delta)
    {
        Target = Decode(delta.X, delta.Y);
        Facing = delta.Facing;
        // State가 비어 있으면 위치만 바뀐 주기다. 나머지는 그대로 둔다.
        if (delta.State is not { } state) return;
```
*`TestClient/Networking/OnlineVision.cs:147-152`*

delta를 받으면 **위치를 바로 쓰지 않고 `Target`에 저장한다.** `Position`(화면에 그려지는 값)은 별도로 움직인다. 매 프레임 `FieldScene.Update`가 `_vision.Interpolate(dt)`를 부르면 다음이 실행된다.

```csharp
    public void Interpolate(float elapsedSeconds)
    {
        Age += elapsedSeconds;
        HitAge += elapsedSeconds;
        AttackAge += elapsedSeconds;
        CastAge += elapsedSeconds;
        Position = Vector2.Lerp(Position, Target, MathHelper.Clamp(elapsedSeconds / .1f, 0f, 1f));
    }
```
*`TestClient/Networking/OnlineVision.cs:168-175`*

- **174행** 이것이 보간의 전부다. `Position`을 `Target`으로 **`dt / 0.1` 비율만큼** 끌어당긴다. 60fps라면 `dt = 1/60`이므로 프레임마다 남은 거리의 약 6분의 1씩 다가간다. `Clamp`는 프레임이 100ms를 넘게 늘어져도 목표를 지나치지 않게 한다.
- **169~173행** 나머지는 애니메이션 시계(`Age`, `HitAge` 등)를 올린다. 피격·공격 연출의 시간 축이다.

NPC도 같은 식이다.

```csharp
    public void Interpolate(float elapsedSeconds)
    {
        Age += elapsedSeconds;
        AttackAge += elapsedSeconds;
        HitAge += elapsedSeconds;
        Position = Vector2.Lerp(Position, Target, MathHelper.Clamp(elapsedSeconds / .1f, 0f, 1f));
    }
```
*`TestClient/Networking/OnlineVision.cs:219-225`*

이 방식에는 두 가지 사실이 따라온다. 둘 다 코드와 문서가 이야기하는 것이 약간 다르다.

**첫째, 두 스냅샷 사이를 보간하지 않는다.** `docs/client-prediction.md`는 "받은 두 스냅샷 사이를 보간한다"고 쓰지만, 코드는 **지수적으로 목표에 접근**하는 방식(exponential smoothing)이다. 두 스냅샷 사이의 보간은 "과거 시각 t₀의 위치와 t₁의 위치를 알고, 그 사이의 시각 t에서의 위치를 선형으로 계산"하는 것이다. 그러려면 **스냅샷을 버퍼에 쌓고 일정 시간(보통 100ms) 뒤쪽 시각을 그리는** 구조가 필요하다. 이 저장소는 버퍼가 없고 `Target`이 늘 **마지막 값 하나**다.

**둘째, "의도적인 지연"이 아니라 접근 지연이다.** 문서는 "의도적으로 약간 늦다"고 쓰는데, 코드에 의도한 지연 시간을 두는 부분은 없다. 늦음은 세 가지가 **우연히 합쳐진** 결과다. 그림은 이 식을 60fps로 계산한 곡선이다(측정이 아니라 식의 계산이다).

![받은 위치(계단)를 따라가는 화면 위치와 서버 실제 위치의 비교](../images/ch15-interpolation.svg)

가정은 한쪽 전송 55ms, 서버 발행 간격 100ms다. 주황 계단은 마지막으로 받은 delta의 위치(`Target`)이고, 파란 곡선이 화면 위치(`Position`), 점선이 서버의 실제 위치다. 1초 이후 화면은 서버 실제 위치보다 **평균 약 192ms(187~200ms)** 뒤처진다.

- 전송 지연 55ms
- 계단이 평균 50ms 묵은 값이라는 것(100ms 간격으로 발행하므로)
- 계단을 따라잡는 데 드는 약 90ms(프레임당 1/6씩 접근하는 시간 상수)

그래서 내 캐릭터는 **현재**를, 남은 **약 0.2초 전**을 그린다. 15.2.3절에서 짚은 어긋남의 크기가 이것이다. 앞의 55ms는 네트워크가 정하는 몫이고, 나머지 140ms는 이 코드가 정한다. 상용 클라이언트가 "일정한 지연(예: 100ms)을 **의도적으로** 두고 두 스냅샷 사이를 선형 보간"하는 이유는 이 지연을 **일정하게 만들기 위해서**다. 지수 접근은 구현이 한 줄이고 패킷이 늦어도 멈추지 않지만, 늦음의 크기가 프레임률과 도착 간격에 따라 흔들린다.

위치가 `ushort`로 양자화되어 올 때의 오차도 있다.

```csharp
    public static ushort Encode(float value)
        => !float.IsFinite(value) ? (ushort)0 : (ushort)Math.Clamp(MathF.Round(value), 0f, MaxPixel);

    public static float Decode(ushort value) => value;
```
*`SharedProtocol/WorldCoordinate.cs:23-26`*

좌표를 1픽셀 눈금으로 반올림해 `ushort`에 담는다(24행). 최대 오차는 0.5픽셀이고 240px/s로 걸을 때 2ms분이다. 보간이 이 계단을 어차피 부드럽게 만드므로 눈에 띄지 않는다. **내 위치는 양자화하지 않는다**(15.3.5절). 보정은 이 오차마저 떨림으로 만들 수 있기 때문이다.

한 가지 더, 이 보간은 **충돌을 모른다.** `Target`을 향해 직선으로 당길 뿐이어서, 서버가 벽을 따라 도는 경로를 보냈더라도 100ms 구간 안에서는 직선으로 그려진다. 100ms는 24px(한 타일의 몇 분의 일)이라 보이지 않는다.

### 15.3.10 같은 식이어야 한다: 어긋나는 곳 세 군데

주석(563~564행)은 "예측 계산은 서버의 이동 계산과 같은 식이어야 한다. 다르면 매번 보정이 일어나 캐릭터가 떨린다"고 말한다. 이유를 15.2.1절의 그림으로 다시 보자. 보정은 "서버 위치 + 남은 입력의 재적용"이 **처음 예측과 같다**는 가정 위에서 눈에 안 보인다. 한 입력의 재적용 결과가 서버의 처리 결과와 `δ`만큼 다르면, 대기 입력이 평균 2개일 때 delta마다 화면은 약 `2δ`씩 튄다. 서버 식과 클라이언트 식을 나란히 놓으면 다음과 같다.

| 항목 | 서버 (`FieldWorld.Tick`) | 클라이언트 (`ApplyInput`) | 같은가 |
| --- | --- | --- | --- |
| 한 걸음의 시간 | `TickPeriod` 50ms | `ServerTickMs` 50f (손으로 쓴 상수) | 같음. 서버 값을 바꾸면 클라이언트도 바꿔야 한다 |
| 대각선 보정 | `0.70710678f` | `0.70710678f` | 같음 |
| 축 분리 충돌 | X 이동 후 Y 이동, 각각 `IsWalkable` | 같은 순서 `CanStand` | 같음 (같은 `MapCatalog`) |
| 기본 속도 | **클래스·레벨별 능력치 표**(`player.MoveSpeed`) | **240f 상수** | **다름** |
| 이동 속도 버프 | `(1 + BuffValue(MoveSpeed) / 100)` 곱 | 없음 | **다름** |
| 한 걸음이 일어나는 횟수 | 입력이 유효한 **틱 수** | **보낸 입력 수** | 평균은 같고 순간은 다름 |

**어긋남 1. 클래스별 속도.** `data/master/class_stat.csv`의 `MoveSpeed`는 전사 240, 마법사 250(12행), 궁수 260(22행)이다. 서버는 이것을 읽는다(`PlayerState.MoveSpeed`). 클라이언트는 240으로 고정되어 있다. 마법사와 궁수는 **입장하자마자** 예측이 서버보다 느리다.

**어긋남 2. 이동 속도 버프.** `data/master/skill.csv`에 마법사의 `신속`(7행, 이동 속도 +50%, 8초)과 모든 직업이 쓰는 `질주`(11행, +35%, 6초)가 있다. 서버는 버프 값을 곱하고(105행) 클라이언트는 모른다. 버프가 켜진 동안 서버는 최대 1.5배로 걸어가는데 클라이언트는 240으로 걷는다. (이동 속도 버프의 값은 이제 스킬 표 검증과 `PlayerState.ApplyBuff`의 `Clamp`가 100%로 묶으므로 이 어긋남의 상한은 최대 2배다. 20장에서 다시 본다.)

**어긋남 3. 입력 타이밍.** 15.3.4절에서 본 대로 서버는 틱마다, 클라이언트는 입력마다 걷는다. 입력 간격이 정확히 50ms라면 같지만 흔들리면 어긋난다.

각각 얼마나 어긋나는지는 15.4.5절의 시뮬레이션이 보여 준다. 해법은 두 가지가 있다. 하나는 클라이언트가 서버의 이동 속도(능력치 + 버프)를 **알려 받아** 같은 식을 쓰는 것이다(입장 응답과 버프 이벤트에 속도를 싣는다). 다른 하나는 식을 **한 곳에서 공유**하는 것이다. 충돌과 맵 자료는 `SharedWorld`를 공유하는데 이동 거리 계산은 양쪽에 따로 쓰여 있다. 예를 들어 `SharedWorld`에 `MovementStep.Compute(speed, buffPercent, dx, dy)` 같은 함수를 두고 서버와 클라이언트가 같이 부르면 "손으로 맞춘 상수"가 사라진다. 이것은 개선 제안이고 이 저장소의 코드가 아니다.

### 15.3.11 큰 보정: 이 저장소는 순간이동, 상용은 끌어당긴다

602행은 위치를 **한 번에** 덮어쓴다. 차이가 작으면 눈에 띄지 않지만 차이가 크면 캐릭터가 순간이동한다. 이 저장소에서 큰 차이가 생기는 상황은 15.4절에서 본다. 상용 클라이언트는 보통 다음처럼 한다.

1. 서버 위치와 예측 위치의 차이를 **오차 벡터**로 저장한다.
2. 캐릭터의 실제 위치는 곧바로 서버 기준(예측 재적용 결과)으로 옮기되, **화면에 그리는 위치에는 오차 벡터를 더하고** 이 벡터를 프레임마다 줄여 나간다(예: 0.1~0.2초에 걸쳐 0으로 지수 감쇠).
3. 오차가 **너무 크면**(예: 몇 미터 이상) 끌어당기지 않고 즉시 이동시킨다. 끌어당기는 동안 벽을 통과해 보일 수 있기 때문이다.
4. 달리기 애니메이션은 실제 이동 속도가 아니라 **화면 위치의 속도**에 맞춘다. 오차를 줄이는 동안 발이 미끄러지지 않는다.

단순화한 스케치는 다음과 같다(이 저장소의 코드가 아니다).

```csharp
// 단순화한 스케치. 저장소에 없다.
var corrected = ReplayFrom(serverPosition, _pendingInputs);
var error = _drawPosition - corrected;           // 지금 화면이 어긋난 정도
_worldPos = corrected;                            // 논리 위치는 즉시 맞춘다
_visualOffset = error.LengthSquared() > Big ? Vector2.Zero : error;   // 너무 크면 순간이동
...
_visualOffset *= MathF.Exp(-dt / 0.1f);           // 프레임마다 감쇠
var drawPosition = _worldPos + _visualOffset;
```

논리 위치(충돌·공격 거리·카메라가 따라갈 값)는 즉시 정확하고, **보이는 위치만** 부드럽다. 이 저장소가 이것을 하지 않는 이유는 단순하다. 보정이 일어나는 상황이 드물어야 하는 설계인데(식이 같으면 보정이 눈에 안 보인다), 15.3.10절의 어긋남 세 군데를 고치지 않은 채 끌어당기기만 넣으면 **어긋남을 감추게** 된다. 순간이동은 어긋남을 눈에 띄게 드러내므로 개발 중에는 더 낫다. 상용 전에는 어긋남을 고치고 **그 위에** 끌어당기기를 넣어야 한다.

맵 전이와 부활처럼 **서버가 위치를 정당하게 바꾸는** 순간은 순간이동이 맞다. 그 코드는 15.4.6절에서 본다.

---
## 15.4 실패했을 때 일어나는 일

예측과 보정의 품질은 서버와 클라이언트가 **같은 입력을 같은 때에** 보았을 때가 아니라, 입력이 늦거나 몰려오거나 거절될 때 갈린다. 정상 경로에서는 15.2.1절의 그림처럼 보정이 화면에 아무 흔적도 남기지 않는다. 이 절은 그 약속이 깨지는 경우를 하나씩 본다. 그전에 이 절의 숫자를 어디서 가져왔는지부터 밝힌다.

### 15.4.1 먼저, 이 절의 숫자는 어디서 왔나

보정이 언제 일어나는지는 코드만 읽어서는 정확히 알기 어렵다. 서버 틱, 두 틱마다의 delta, 네트워크 지연, 대기 입력이 한꺼번에 얽히기 때문이다. 그래서 집필 중에 **일회용 시뮬레이션**을 만들어 돌렸다. 이 프로그램은 저장소에 없다. 책의 산출물이 아니라 집필 도구이고, 같은 방법을 독자가 따라 해 볼 수 있게 아래에 구조를 적는다.

- **서버 쪽**은 저장소의 실제 `FieldWorld`와 `PlayerState`를 그대로 호출한다(프로젝트 참조). 입력은 `world.ApplyMove`로 넣고 틱은 `world.Tick`으로 돌린다. 시계는 `FakeTimeProvider`다. 능력치 표의 이동 속도와 이동 속도 버프만 시나리오마다 바꾼다.
- **클라이언트 쪽**은 `FieldScene`의 `SendAndPredictMove`, `ApplyInput`, `Reconcile` 논리를 **옮겨 적은** 것이다(MonoGame의 `Vector2` 대신 `System.Numerics`, `CanStand` 대신 `MapCatalog.IsWalkable` 직접 호출). 옮겨 적은 것이라 원본과 미세하게 다를 수 있다.
- **네트워크**는 한쪽 지연 + 균일 지터의 FIFO 모델이다. TCP처럼 순서는 보장하고 유실은 없다. Gateway는 거치지 않는다.
- **조건**: 맵 1의 (1312, 896)에서 오른쪽 키를 1초(200~1200ms) 누른다. 입력은 50ms마다(누르지 않을 때도 (0,0)을 보낸다). 서버 틱 위상은 25ms, 두 틱마다 delta. 지터는 시드를 고정했다. **각 시나리오를 한 번씩 돌렸다.**
- **한계**: 실제 네트워크, MonoGame 프레임 루프, Gateway의 토큰 버킷, 실제 클라이언트의 이벤트 처리 순서는 모델에 없다. 임계값(몇 ms 정체에서 무엇이 일어나는가)은 서버 틱 위상과 입력 빈도 창의 위상에 따라 달라진다.

시나리오별 결과를 한 표에 모은다. "보정 경로"는 `Reconcile`이 600행의 허용 오차를 넘어 602~603행(되돌리고 재적용)까지 간 횟수, "위치가 바뀐 보정"은 그중 **재적용한 결과가 직전 위치와 0.01px 넘게 달랐던** 횟수다.

| 시나리오 | 조건 | 보정 경로 / delta | 위치가 바뀐 보정 | 최대 보정량 | 보정을 껐을 때 종료 위치(예측 vs 서버) |
| --- | --- | ---: | ---: | ---: | --- |
| A 정상 | RTT 110ms, 지터 0 | 11 / 26 | 0 | 0px | 1552 vs 1552 (같다) |
| C 지터 | RTT 110ms, 지터 0~20ms | 11 / 26 | 0 | 0px | 1552 vs 1552 |
| H 큰 지터 | RTT 200ms, 지터 0~60ms | 13 / 25 | 5 | 12px | (돌리지 않음) |
| E 송신 눈금 66.7ms | RTT 110ms, 입력이 3프레임 아닌 4프레임마다 | 11 / 26 | 5 | 12px | 1492 vs 1552 (60px 모자람) |
| N 궁수 | 서버 속도 260, 클라이언트 240 | 11 / 26 | 10 | 평균 1.9px, 최대 2.0px | 1552 vs 1572 (20px 모자람) |
| O 마법사 신속 | 서버 250 × 1.5, 클라이언트 240 | 11 / 26 | 10 | 평균 13.5px, 최대 20.25px | (돌리지 않음) |
| M 거절 | 서버가 600ms에 입력을 거절, 클라이언트는 모름 | 25 / 26 | **0** | 0px | 1552 vs 1396 (**156px 갈라짐**) |
| S400 정체 | 600ms부터 400ms 동안 양방향 정체(키는 2초 누름) | 21 / 36 | 4 | 96px | (돌리지 않음. 보정 켠 종료 위치는 1756 vs 1756) |
| S700 정체 | 600ms부터 700ms 동안 양방향 정체(키는 2초 누름) | 34 / 36 | 6 | 168px | (돌리지 않음. 보정 켠 종료 위치는 1744 vs 1720, **이동차단 = True**) |

시나리오 A에서 **보정 경로를 탄 11번 모두 위치가 바뀌지 않았다**는 점에 주목하자. 15.3.8절에서 말한 "식이 같으면 보정은 눈에 보이지 않는다"의 실측이다. 아래 소절들이 각 시나리오를 풀어 쓴다.

### 15.4.2 패킷 유실과 순서 뒤바뀜: TCP가 가려 주는 것

"입력 패킷이 유실되면?" 이 질문의 답은 **전송 계층에 달려 있다.** 이 저장소의 클라이언트와 Gateway 사이도, Gateway와 Field 사이도 **TCP 스트림**이다(클라이언트는 `_stream`에 쓰고, Field 링크는 `Stream.WriteAsync`로 쓴다). TCP 연결 안에서는 바이트가 **순서대로, 빠짐없이** 도착한다. 그러므로 UDP 게임이 고민하는 두 가지가 여기서는 일어나지 않는다.

- **유실**: 일어나지 않는다. 대신 **지연**으로 나타난다. 패킷 하나가 없어지면 그 뒤의 모든 바이트가 재전송을 기다린다(head-of-line blocking). 그 뒤 입력과 delta가 **몰려서** 도착한다.
- **순서 뒤바뀜**: 한 연결 안에서는 일어나지 않는다. 다만 클라이언트가 입력을 `_ = SendMoveAsync(...)`로 **기다리지 않고 던지기** 때문에, 두 송신이 동시에 진행 중이면 `_sendLock`을 잡는 순서가 이론상 바뀔 수 있다(`SemaphoreSlim`은 대기자의 순서를 문서상 보장하지 않는다). 송신은 50ms 간격이고 쓰기는 보통 그보다 훨씬 빨리 끝나므로 현실적으로 드물다.

만약 뒤바뀌면 어떻게 될까. 서버는 `Sequence <= LastInputSequence`인 입력을 **버린다**(`PlayerState.cs:136`). 순번 7이 6보다 먼저 오면 6은 버려진다. 서버는 방향 래치(15.3.4절)라 최신 입력(7)의 방향이 이미 반영되어 있으므로 피해는 한 틱 이내다. 다만 ack는 이제 7이라서 클라이언트가 6을 "처리됨"으로 대기 입력에서 지운다. 서버가 6을 버렸다는 사실은 클라이언트가 알 수 없다. 이 정도 차이는 입력 한 개의 방향이 두 입력 사이에서 같았다면 아무 영향이 없고, 달랐다면 한 걸음(12px)의 보정이 한 번 일어난다.

UDP를 쓰는 게임이라면 입력 패킷마다 **직전 N개 입력을 함께 실어** 보내고(유실에 대비), 서버가 순번으로 **중복을 제거**하며, 서버의 ack가 오래 안 오면 재전송한다. 이 저장소는 TCP이므로 필요 없다. 대신 TCP는 정체가 길어지면 15.4.3절의 문제를 만든다. 순번 규칙이 중복도 막는다는 것은 단위 테스트가 고정한다(15.3.4절의 `PlayerInputTests`).

### 15.4.3 도착 간격이 흔들릴 때: 지터와 정체

**지터(H 시나리오)**: RTT 200ms에 지터가 최대 60ms이면 서버가 입력을 받는 간격이 50ms에서 벗어나 어떤 틱에는 입력이 두 개 오고 어떤 틱에는 하나도 안 온다. 서버는 입력이 오든 말든 래치된 방향으로 **틱마다** 한 걸음 가고, 클라이언트는 delta를 받았을 때 "아직 못 받은 입력 수 × 12px"만큼을 앞에 쌓는다. 입력 수와 틱 수가 순간적으로 어긋나면 그 차이만큼 **12px 보정**이 일어난다. 시나리오 H에서 1초 동안 5번이었고 한 번에 12px(한 걸음)씩이었다. RTT 110ms에 지터 20ms(C)까지는 일어나지 않았다. 지터가 틱 주기(50ms)에 가까워져야 나타난다. 서버가 입력을 틱마다 **하나씩 소비**하는 구조라면(입력 버퍼 + 1틱 1입력) 이 어긋남은 사라진다. 대신 입력이 늦으면 서버가 "입력이 없는" 틱을 만나 멈춰야 하고, 그 쪽이 더 나쁠 수도 있다. 이 저장소의 래치 방식은 그 선택에서 "관대한 쪽"을 골랐다.

**정체(S 시나리오)**: 모바일 회선이나 Wi-Fi에서 흔한, 몇백 ms 동안 패킷이 멈췄다가 한꺼번에 흐르는 상황이다. 시뮬레이션은 600ms에 양방향 전송이 멈췄다가 정체 시간이 지난 뒤 쌓인 것이 한꺼번에 도착하는 모델이다. 서버의 시선에서 일어나는 일은 이렇다.

1. 정체 직전에 도착한 마지막 입력의 방향이 래치되어 있다. 서버는 **250ms 동안**(`InputExpiry`) 그 방향으로 계속 간다.
2. 250ms가 지나면 서버는 멈춘다. 정체가 풀릴 때까지 멈춰 있다.
3. 정체가 풀리면 쌓인 입력이 한꺼번에 들어오고 서버는 다시 걷는다. **멈춰 있던 틱은 따라잡지 않는다.**

클라이언트의 시선은 다르다. 클라이언트는 delta가 안 오니 정체 내내 입력을 예측해 계속 걸어간다. 정체가 풀려 delta가 오면 서버 위치에서 대기 입력을 다시 적용한 위치로 **한 번에** 돌아간다. 이것이 흔히 말하는 **러버밴딩(rubber-banding)**이다. 시뮬레이션은 400ms 정체에서 **한 번에 최대 96px**(8걸음), 700ms 정체에서 **최대 168px**(14걸음)를 되돌렸다. 정체를 300·400·500·600·700ms로 바꿔 돌렸더니 최대 보정량이 72·96·120·144·168px로, 정체 100ms마다 24px(걷는 속도)씩 늘었다. 궤적은 한꺼번에 몰려온 delta를 어떤 순서로 처리하느냐에 좌우되어 단조롭지 않다. 300ms 정체에서는 정체가 풀린 직후 화면이 72px 앞으로 튀었다가 50ms 뒤에 되돌아왔다(시뮬레이션 기록). 즉 러버밴딩은 한 번의 되돌림이 아니라 앞뒤로 흔들리는 모양일 수 있다.

여기서 더 나쁜 일이 겹친다. 정체가 풀리며 **한꺼번에 도착한 입력이 서버의 빈도 제한에 걸린다.**

```csharp
        if (_time.GetElapsedTime(_inputWindowStart, timestamp) >= InputWindow) { _inputWindowStart = timestamp; _inputCount = 0; }
        if (++_inputCount > MaxInputsPerSecond)
        {
            if (++_inputViolations >= 3) MovementBlocked = true;
            return false;
        }
```
*`FieldServer/World/PlayerState.cs:137-142`*

1초 창에서 입력이 30개를 넘으면 그 입력을 버리고 위반 횟수를 **1씩** 올리며, 위반이 3번이 되면 `MovementBlocked`가 켜진다. 위반은 "창 하나"가 아니라 **초과 입력 하나**를 센다. 즉 한 창 안에서 초과 입력이 3개만 나와도 영구 차단이다. 시뮬레이션에서 700ms 정체(S700)는 **이동차단 = True**로 끝났다. 클라이언트는 평소처럼 초당 20개만 보냈는데도 정체가 풀리며 몰려온 입력 때문에 차단됐다. 같은 설정에서 정체 600ms까지는 차단되지 않았고 700ms부터 차단됐다. 이 임계값은 1초 고정 창이 어느 위상에서 시작했는지에 따라 달라지므로 "700ms"라는 숫자 자체보다 **정상 클라이언트의 1초 미만 정체가 영구 차단까지 갈 수 있다**는 사실이 핵심이다.

이 설계에는 **정책 불일치**가 하나 숨어 있다. Gateway의 입력 한도는 토큰 버킷이다(`SessionRateLimiter.cs`의 `Bucket`, 주석: "잠깐 몰리는 것은 통과시키고 꾸준한 과부하만 막는다"). 한 단계 안쪽 Field는 **고정 1초 창에서 30개**를 넘으면 차단 쪽으로 간다. 이 장을 처음 쓸 때는 Gateway 용량이 40이라 숫자 자체도 어긋나 있었고, 저장소에서 Gateway 기본값을 30으로 낮춰 같은 값으로 맞췄다(`PlayerState.MaxInputsPerSecond`, 단위 테스트가 대소를 지킨다). 그러나 **모양의 차이는 그대로**다. 버킷은 가득 찬 30개를 한 번에 내주고 그 뒤에도 초당 30개를 채우므로, 정체 뒤 몰려온 10~20개와 새 입력이 한 창에 겹치는 시나리오를 바깥 문이 막지 못한다. 바깥 문이 통과시킨 몰림을 안쪽 문이 위반으로 세는 구조가 남아 있다. 시뮬레이션은 Gateway를 거치지 않았고, 이 몰림(10~20개 안팎)을 버킷이 막지 않으리라는 것은 **코드에서 예상한 것**이다(직접 확인하지는 않았다).

게다가 `MovementBlocked`는 코드 어디에서도 **풀리지 않는다.** `true`로 만드는 곳은 두 군데(`PlayerState.cs:140`, 302)뿐이고 `false`로 되돌리는 곳은 없다. 새 `PlayerState`가 만들어지는 재입장까지 그 캐릭터는 못 걷는다. 그리고 15.4.4절에서 보듯 클라이언트는 이 사실을 **통보받지 않는다.**

개선 방향은 여러 가지다. 어느 것이든 "정상 클라이언트의 짧은 정체가 계정 단위 불이익이 되지 않게" 하는 것이 목표다.

- 두 한도를 같은 정책(토큰 버킷)으로 맞춘다. 숫자는 이미 맞췄으므로 남은 일은 모양이다.
- 위반을 **초과 입력 개수**가 아니라 **연속된 창 횟수**로 센다. 한두 번의 몰림은 무시하고 지속적인 과다만 차단한다.
- 차단에 **만료 시간**을 두거나, 정당한 정체로 보이면 한도를 넘는 입력을 **버리기만** 하고 위반으로 세지 않는다.
- 차단을 클라이언트에게 알린다(15.4.4절).

### 15.4.4 서버가 입력을 거절할 때

서버는 입력을 거절할 이유가 여섯 가지 있다. 15.3.4절의 133행과 135~138행이다.

| 거절 사유 | 정상 클라이언트가 보낼 수 있나 | 클라이언트가 아는 방법 |
| --- | --- | --- |
| 죽었다(`Dead`) | 죽음을 알기 전의 몇 입력 | `PlayerDied` 이벤트 → `_dead`로 입력을 막는다 |
| 맵 전이 중(`Transferring`) | 포털을 밟은 직후의 몇 입력 | 곧 오는 `MapChanged`가 대기 입력을 비운다 |
| 이동 차단(`MovementBlocked`) | **정체가 풀릴 때** (15.4.3절) | **없다** |
| 방향 범위 밖 | 보내지 않는다 | 해당 없음 |
| 순번이 작거나 같다 | TCP에서는 거의 없다 | **없다** |
| 1초에 30개 초과 | 정체가 풀릴 때 | **없다** |

처음 두 줄은 이벤트가 클라이언트에게 알려 주므로 안전하다. 문제는 아래 줄들이다. 서버는 `false`를 돌려줄 뿐 `LastInputSequence`를 올리지 않는다. 그러면 delta의 `LastProcessedInputSequence`가 **멈춘다.** 클라이언트는 그 뒤 보낸 입력이 모두 "서버가 아직 모르는 입력"이라고 믿고 대기 입력에 쌓으며, **보정할 때마다 그 전부를 서버 위치에서 다시 적용한다.** 결과는 이렇다.

![예측과 서버 위치가 갈라지는 세 장면](../images/ch15-divergence.svg)

세 번째 장면(M)이 이 경우다. 서버는 600ms에 입력을 거절하기 시작했고(사망으로 모의) 클라이언트는 그것을 모른다. 이후 `Reconcile`은 **25번 실행됐지만 위치를 한 번도 바꾸지 않았다.** 서버 위치에서 대기 입력을 재적용한 결과가 이미 그려 둔 위치와 같기 때문이다. 그래서 클라이언트는 서버가 1396에서 서 있는 동안 1552까지 걸어가고 **156px 갈라진 채** 끝난다. 보정이 "틀리지 않은 것"이 아니라 **틀린 것을 틀리지 않게 재현한 것**이다.

이것은 이 설계의 구조적인 약점이다. 보정은 "서버가 반영한 입력은 버리고 나머지를 다시 적용한다"는 규칙인데, 서버가 입력을 **반영하지도 않고 알리지도 않으면** 클라이언트는 영원히 "나머지"를 쌓는다. 가능한 대응은 다음과 같다.

- **서버가 알린다.** 거절하면 사유와 현재 위치를 담은 패킷(예: `MoveRejected { Sequence, X, Y }`)을 보내고, 클라이언트는 대기 입력을 비우고 그 위치로 스냅한다. 상용 서버의 일반적인 방식이다.
- **클라이언트가 의심한다.** ack가 일정 시간(예: 1초) 안 올라가는데 대기 입력이 계속 쌓이면 서버 위치로 강제 스냅하고 대기 입력을 비운다. 서버를 바꾸지 않고도 넣을 수 있는 최소한의 방어다.
- **차단을 `EntityDelta`에 싣는다.** 위치를 뺀 상태 묶음(`PlayerStateDelta`)에 `MovementBlocked` 비트를 넣는 식이다.

대기 입력이 20개/초로 **무한히 쌓인다**는 부수 문제도 있다. 항목이 작고(순번 4바이트 + 방향 2바이트) 시간당 7만 개 정도라 메모리 부담은 작지만, `Reconcile`이 매 delta마다 전체를 `foreach`로 재적용하므로 목록이 길수록 비용이 늘어난다. 상한이 없다는 점은 기록해 둔다.

### 15.4.5 식이 어긋날 때: 떨림이 생기는 순간

15.3.10절에서 짚은 어긋남 세 가지의 크기를 시뮬레이션으로 쟀다.

**클래스별 속도(N)**: 궁수는 서버 속도 260, 클라이언트 240이다. 한 걸음이 서버 13px, 클라이언트 12px이라 걸음마다 1px씩 뒤처진다. delta마다(2틱, 입력 2개) 평균 1.9px 앞으로 당겨졌고 1초 동안 10번이었다. 보정을 끄면(P) 1초 뒤 **20px** 모자란 채 끝난다. 눈에 거슬릴 만큼은 아니지만 **초당 10번씩 2px씩 앞으로 튀는 것**이 떨림이다. 마법사는 250이라 절반 정도(1px)다.

**이동 속도 버프(O)**: 마법사의 `신속`(+50%)이 켜지면 서버는 한 걸음 18.75px, 클라이언트는 12px이다. delta마다 **평균 13.5px, 최대 20px**를 앞으로 당겼다. 초당 10번이다. 버프가 켜져 있는 8초 동안 캐릭터는 100ms마다 한 걸음 가까이 앞으로 뛴다. 이것은 "떨림"보다 "끊기며 달리기"에 가깝다. 모든 직업이 쓰는 `질주`(+35%)도 같다.

**반대 방향(I, J)**: 클라이언트가 서버보다 빠른 경우(250 대 240)도 돌려 봤다. 이때는 delta마다 평균 약 1px씩 **뒤로** 당긴다. 이 시나리오에서 허용 오차의 진짜 역할이 보인다. 허용 오차가 2px일 때(I) 키를 놓은 뒤 예측은 서버보다 0.5px 앞선 1552.5에서 멈췄고, 허용 오차가 0일 때(J) 정확히 1552.0에서 멈췄다. **정지 후 남는 2px 미만의 잔여 오차를 그냥 두는 것**이 허용 오차가 하는 일의 전부다. 이동 중에는 15.3.8절에서 본 대로 효과가 없다.

**송신 눈금(E)**: 시뮬레이션에서 입력이 50ms가 아니라 66.7ms마다(60fps에서 3프레임이 아니라 4프레임마다) 나간다고 가정하면 클라이언트는 같은 시간에 걸음이 줄어든다(1초에 20걸음이 아니라 15걸음). 보정을 끄면 60px 모자라고, 켜면 5번의 12px 보정이 일어난다. 이것은 실제 클라이언트가 그렇게 동작한다는 뜻이 **아니다.** 15.3.1절의 `_nextMoveSend = now + 50ms`는 MonoGame의 고정 시간 단계 기본값(60Hz, 프레임 16.67ms)에서 세 프레임마다 나간다고 **기대되지만** 이 장에서 확인하지는 못했다. 프레임률이 떨어지거나 `TargetElapsedTime`을 바꾸면 눈금이 밀리고, 그만큼 걸음이 줄어 서버보다 뒤처진다. 서버는 틱마다 걷고 클라이언트는 입력마다 걷는 구조(15.3.4절)의 직접적인 귀결이다.

### 15.4.6 맵 전이·재접속·사망·부활

서버가 위치를 **정당하게 통째로 바꾸는** 순간은 보정이 아니라 새 기준이 필요하다. 클라이언트는 이런 사건마다 보정 상태를 정리한다.

```csharp
            else if (networkEvent.Type == GatewayEventType.MapChanged && networkEvent.MapChanged is not null)
            {
                _mapId = networkEvent.MapChanged.MapId;
                if (networkEvent.MapChanged.ChannelId > 0) _channelId = networkEvent.MapChanged.ChannelId;
                _map = MapFor(_mapId);
                _service = null;
                _vision.Reset(_mapId, networkEvent.MapChanged.RouteEpoch);
                _effects.Clear();
                _pendingInputs.Clear();
                _worldPos = new Vector2(networkEvent.MapChanged.SpawnX, networkEvent.MapChanged.SpawnY);
            }
```
*`TestClient/Scenes/FieldScene.cs:1007-1017`*

- **1013행** `_vision.Reset`이 시야 집합과 `HasServerState`(→ false)를 비우고 route epoch를 새 값으로 올린다. 옛 route의 늦은 패킷은 `IsStale`이 걸러 낸다.
- **1015~1016행** 대기 입력을 비우고 위치를 서버가 알려 준 스폰 지점으로 **덮어쓴다.** 이 순간이동은 정당하다.

`Reset`과 `Clear`가 비우는 것은 다음과 같다.

```csharp
    public void Clear()
    {
        Players.Clear();
        Npcs.Clear();
        ServerTick = 0;
        HasServerState = false;
    }

    public void Reset(int mapId, long routeEpoch)
    {
        Clear();
        MapId = mapId;
        RouteEpoch = routeEpoch;
    }
```
*`TestClient/Networking/OnlineVision.cs:37-50`*

`Clear`는 `ServerTick`을 0으로, `HasServerState`를 false로 돌린다. 그래서 새 route의 **첫 delta가 오기 전까지** `Reconcile`은 598행에서 돌아간다. 첫 delta가 오면 대기 입력이 비어 있으므로 위치를 **서버 값으로 그대로** 맞춘다. 맵 전이 직후 클라이언트가 서버와 완전히 같은 곳에서 다시 시작하는 이유다.

재접속도 같은 방식이다.

```csharp
        _pendingInputs.Clear();
        _vision.Clear();
        _effects.Clear();
```
*`TestClient/Scenes/FieldScene.cs:624-626`*

`BeginReconnect`는 대기 입력과 시야를 비운다. 연결이 되살아나 첫 delta가 오면 위치가 서버 값으로 맞춰진다. 한편 `_moveSequence`는 **비우지 않는다.** 재접속에서 캐릭터는 서버 월드에 그대로 남아 있었고 `PlayerState.LastInputSequence`도 그대로이므로, 클라이언트 순번이 계속 커져야 서버가 받아 준다. 만약 재접속에서 순번을 0으로 되돌리면 서버는 `Sequence <= LastInputSequence`로 모든 입력을 거절한다. 반대로 맵 전이는 도착지 Field에 **새 `PlayerState`**가 만들어져 `LastInputSequence`가 0에서 시작하므로 클라이언트의 큰 순번이 그대로 통한다.

사망은 한 가지가 빠져 있다.

```csharp
            else if (networkEvent.Type == GatewayEventType.PlayerDied && networkEvent.PlayerDied is not null
                     && networkEvent.PlayerDied.CharacterId == _onlineEntry.CharacterId)
            {
                _dead = true;
                _effects.Play(Ctx, "fx_death", _worldPos, (float)_elapsed.TotalSeconds);
                _reviveAllowedAt = _elapsed + TimeSpan.FromMilliseconds(networkEvent.PlayerDied.ReviveWaitMs);
                ShowSkillMessage("사망했습니다. R 키로 부활합니다.", gameTime);
            }
```
*`TestClient/Scenes/FieldScene.cs:1070-1077`*

```csharp
        if (_hp > 0) return dealt;
        DeadAtUnixMs = nowUnixMs;
        DirectionX = 0;
        DirectionY = 0;
        Dirty = true;
        died = true;
        return dealt;
```
*`FieldServer/World/PlayerState.cs:164-170`*

서버는 사망하면 방향을 (0, 0)으로 만들고(166~167행) 이후 입력을 거절한다(136행의 `Dead`). 클라이언트는 `PlayerDied`를 받으면 `_dead`만 올린다(1073행). **대기 입력과 위치는 건드리지 않는다.** 죽음을 알기 전까지 보낸 몇 걸음(RTT 110ms면 2~3걸음)은 서버가 거절했으므로 ack가 올라가지 않고, 클라이언트는 그 걸음을 재적용해 **서버의 사망 위치보다 앞에 시체를 놓는다.** 부활하면 서버가 알려 준 위치로 덮어쓴다.

```csharp
            else if (networkEvent.Type == GatewayEventType.PlayerRevived && networkEvent.PlayerRevived is not null
                     && networkEvent.PlayerRevived.CharacterId == _onlineEntry.CharacterId)
            {
                var revived = networkEvent.PlayerRevived;
                if (revived.Result == (short)ReviveResult.None)
                {
                    _dead = false;
                    _worldPos = new Vector2(revived.X, revived.Y);
                    _effects.Play(Ctx, "fx_revive", _worldPos, (float)_elapsed.TotalSeconds);
                    ShowSkillMessage("부활했습니다.", gameTime);
                }
                else if (revived.Result == (short)ReviveResult.TooEarly) ShowSkillMessage("아직 부활할 수 없습니다.", gameTime);
```
*`TestClient/Scenes/FieldScene.cs:1078-1089`*

**1085행**이 정당한 순간이동이다. 다만 `_pendingInputs`는 여기서도 비워지지 않는다. 부활 뒤 첫 입력이 서버에 받아들여지면 ack가 한꺼번에 올라가 목록이 정리되므로 실제 해는 없다. 사망 직후 24~36px 앞에 시체가 있는 정도가 눈에 보이는 전부다(코드에서 도출한 것이며 화면으로 확인하지는 않았다).

### 15.4.7 클라이언트가 거짓말을 할 때

이 장의 주제는 예측이 아니라 서버 권위를 **해치지 않는 예측**이다. 서버가 위치를 믿지 않으므로 클라이언트가 할 수 있는 거짓말은 제한적이다.

- **위치 조작**: 패킷에 위치 필드가 없다(15.3.3절). 순간이동이나 벽 통과 위조는 구조적으로 불가능하다.
- **속도 조작**: 서버가 틱마다 자기 속도로 간다. 입력을 더 자주 보내도 걸음이 늘지 않는다. 오히려 빈도 제한(1초 30개, Gateway도 초당 30개)에 걸린다.
- **방향 위조**: -1~1 밖의 값은 Gateway와 Field가 모두 버린다.
- **이상 징후 표시**: 서버는 입력 간격의 **편차가 너무 작으면**(매크로처럼 늘 같은 간격) 이상 징후를 올린다.

```csharp
    public void RecordInput(long timestamp)
    {
        if (_lastInputTimestamp != 0)
        {
            _intervals[_intervalCount % IntervalSamples] = _time.GetElapsedTime(_lastInputTimestamp, timestamp).TotalMilliseconds;
            _intervalCount++;
            if (_intervalCount >= IntervalSamples && _intervalCount % IntervalSamples == 0 && StdDev() < SuspiciousIntervalStdDevMs)
                Raise("input-cadence");
        }
        _lastInputTimestamp = timestamp;
    }
```
*`FieldServer/World/AnomalyWatch.cs:45-55`*

64개 표본에서 간격의 표준편차가 2ms 미만이면 `input-cadence`를 올린다(상수는 21행과 24행). 자동 제재는 하지 않고 지표와 로그만 남기도록 설계되어 있다(클래스 주석). 그런데 이 장에서 본 공식 클라이언트는 **50ms 눈금으로 입력을 보내고 쉴 때도 (0, 0)을 보낸다.** 입력이 고정 간격이라는 것은 정확히 이 탐지가 찾는 특징이다. 서버가 재는 것은 **도착 시각의 간격**이라 네트워크 지터(보통 수 ms 이상)가 섞이면 편차가 2ms를 넘겠지만, 같은 머신이나 안정적인 LAN에서는 정상 클라이언트도 이 이상 징후를 올릴 가능성이 있다. 코드에서 도출한 가능성이며 측정하지 않았다. 게임 로그가 쌓인 뒤 임계값을 다시 정한다는 클래스 주석의 방침이 이 경우에 해당한다. 보안과 치팅 대응 전체는 [34장](../part7-operations/ch34-security-cheat.md)에서 다룬다.

---
## 15.5 PvP와 지연 보상: 이 저장소에 없는 것

15.2.3절에서 한 화면에 두 시간대가 섞인다고 했다. 내 캐릭터는 현재를, 남은 약 0.2초 전을 그린다. 이동만 보면 이것은 눈속임으로 충분하다. 그런데 **공격**이 끼면 이 시간차가 판정의 문제가 된다. 내 화면에서 표적이 정확히 칼끝 앞에 있다. 클릭한다. 서버가 요청을 받았을 때 표적은 이미 0.2초를 더 걸어갔다. 누구 말이 맞는가.

### 15.5.1 이 저장소는 지금 어떻게 하는가

공격 요청은 NPC 하나를 가리킬 뿐이다.

```csharp
[MemoryPackable]
public partial class AttackNpcRequest : PacketBase
{
    [MemoryPackOrder(3)] public long NpcId { get; set; }
}
```
*`SharedProtocol/Messages.cs:177-181`*

**시각도 틱 번호도 없다.** 서버는 이 요청이 도착한 순간의 **서버 월드**로 판정한다.

```csharp
            var dx = npc.X - player.X;
            var dy = npc.Y - player.Y;
            if (dx * dx + dy * dy > player.AttackRange * player.AttackRange) { player.Anomalies.RecordRejectedAttack(now); return null; }
```
*`FieldServer/World/FieldRuntime.cs:261-263`*

- **261~262행** NPC의 **현재** 서버 위치와 플레이어의 **현재** 서버 위치의 차이를 구한다.
- **263행** 거리 제곱이 사거리 제곱보다 크면 거절하고 이상 징후 지표에 센다(`RecordRejectedAttack`).

그래서 클라이언트 화면에서는 사거리 안에 있는 NPC도 서버에서는 이미 사거리 밖일 수 있다(NPC는 서버가 움직이는 엔티티이고 화면에는 약 0.2초 전 모습이 그려진다). 이 경우 공격은 **조용히 거절된다.** 반대로 화면에서 사거리 밖이어도 서버에서는 안일 수 있다. 서버가 항상 옳으므로 안전하고, 상대가 NPC라서 사용자가 입는 손해는 "한 번 헛친다"에 그친다. `docs/client-prediction.md`가 "현재는 PvE이며 공격 사거리를 서버 현재 위치로 판정하므로 지연 보상용 되감기를 넣지 않았다"고 쓴 이유다. 되감기용 위치 이력도 시간 동기도 필요 없으니 YAGNI에도 맞는 선택이다. 다만 PvE에서도 약한 형태의 불일치(화면의 NPC는 과거, 서버 판정은 현재)는 이미 있다는 점을 기록해 둔다.

### 15.5.2 PvP를 넣으면 무엇이 달라지는가

표적이 NPC가 아니라 **사람**이 되면 두 가지가 바뀐다. 첫째 표적도 예측으로 움직이므로 그 사람의 화면과 서버가 일치하지 않는다. 둘째 **지연이 큰 사람이 불리해진다.** 서버 현재 위치로만 판정하면 RTT가 200ms인 사람은 항상 0.2초 전의 표적을 겨누고 있으니 움직이는 표적을 거의 못 맞힌다. 반대로 지연이 작은 사람이 유리하다. 상용 서버는 이것을 **지연 보상(lag compensation)**으로 푼다. 설계 방향은 다음과 같다.

1. **위치 이력을 보관한다.** 서버가 틱마다 모든 캐릭터의 위치를 링 버퍼에 쌓는다. 예를 들어 최근 10틱(500ms)이다. 200명 맵이라면 틱당 200개 위치뿐이라 메모리는 문제가 아니다.
2. **발사 시점을 서버 틱 번호로 알린다.** 공격 요청에 "내 화면이 마지막으로 반영한 서버 틱"을 싣는다. 이 저장소의 `EntityDelta`에는 이미 `ServerTick`이 있다(`AoiPackets.cs:70`). 클라이언트가 이 값을 요청에 되돌려 보내면 서버는 "이 사람이 보던 세계가 어느 틱의 것이었는지"를 안다. 클라이언트가 **시각**(밀리초)을 보내게 하면 시계를 속여 과거를 임의로 고를 수 있으므로 서버가 이미 아는 틱 번호를 쓰는 편이 안전하다.
3. **되감을 폭을 제한한다.** 요청한 틱이 `현재 틱 − 한도`보다 과거면 한도로 **자른다**. 한도가 없으면 일부러 지연을 크게 만들어 이미 도망간 표적을 맞히는 부정이 가능해진다. 한도는 게임마다 다르다. 100~250ms 안팎을 쓰는 경우가 많다는 것이 일반적인 관행이며 이 저장소에 근거는 없다.
4. **되감은 위치로 판정하고 피해는 현재에 적용한다.** 명중 여부만 과거 위치로 정하고, HP를 깎는 일은 현재 상태에서 한다. 월드를 실제로 되감는 것이 아니다.
5. **지연이 한도를 넘은 사람은 보상받지 못한다.** 그 이상의 지연은 서비스가 감당할 수 없고, 그 사람이 불리한 것이 정당하다.

흐름을 그리면 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant A as 공격자 클라이언트
  participant S as Field 서버
  participant T as 표적 클라이언트
  Note over S: 틱마다 모든 캐릭터 위치를<br/>링 버퍼(최근 N틱)에 저장
  A->>S: 공격(표적, 내가 본 서버 틱 N)
  S->>S: N을 [현재 틱 - 한도, 현재 틱]으로 자른다
  S->>S: 틱 N 시점의 표적 위치로 사거리·명중 판정
  S->>S: 피해는 현재 상태에 적용
  S-->>A: 명중 결과
  S-->>T: 피해 반영 (그 사이 표적은 이미 움직였을 수 있다)
```

되감기의 비용도 함께 알아야 한다. 이 방식은 **공격자에게 유리하다.** 표적은 벽 뒤로 숨었는데 공격자의 화면에서는 아직 노출되어 있었다면 "벽 뒤에서 맞았다"는 불만이 생긴다. 상용 게임은 이 불공평을 **지연이 작은 쪽의 손해**와 맞바꾸는 것으로 받아들이고, 한도를 조정하며, 피격 연출을 서버 결과에 맞춘다. 정답이 있는 문제가 아니라 **누가 불리해도 되는가를 정하는 문제**다. 이 저장소에 PvP가 들어오면 이 정책 결정이 코드보다 먼저 필요하다.

설계 스케치를 한 줄로 줄이면 다음과 같다(이 저장소의 코드가 아니다).

```csharp
// 단순화한 스케치. 저장소에 없다.
var rewindTick = Math.Clamp(request.SeenServerTick, currentTick - MaxRewindTicks, currentTick);
if (!history.TryGetPosition(target.CharacterId, rewindTick, out var targetPosition)) return Reject();
var hit = DistanceSquared(attacker.Position, targetPosition) <= attacker.AttackRange * attacker.AttackRange;
```

이동 입력은 되감지 않는다. 되감는 것은 **판정에 쓰이는 표적의 위치**뿐이고, 입력과 이동은 계속 현재 시각으로 처리한다. NPC 표적도 같은 방식으로 보상할 수 있다. NPC 위치도 `FieldWorld.Tick`이 틱마다 갱신하므로(`FieldWorld.cs:91-97`) 같은 이력에 넣으면 된다. NPC의 시뮬레이션이 NPCServer와 어떻게 나뉘는지는 [17장](ch17-npc.md)에서 다룬다.

---

## 15.6 이 저장소가 단순화한 것과 못 한 것

이 장의 코드는 **표준 기법을 학습하기 좋게 최소한으로 구현한** 것이다. 상용 수준에서 보면 아래가 비어 있거나 얇다. `docs/production-gap.md`가 일반론을 다루고, 여기서는 이 장의 코드에서 직접 찾은 것을 적는다.

| 항목 | 이 저장소 | 상용이라면 | 근거 |
| --- | --- | --- | --- |
| 남의 캐릭터 보간 | 목표에 지수 접근, **스냅샷 버퍼 없음** | 스냅샷 버퍼 + 고정 지연(약 100ms) 선형 보간 + 외삽 한도 | `OnlineVision.cs:174` |
| 내 캐릭터 이동 | 송신 눈금(20Hz)에서만 12px씩 이동, **프레임 보간 없음** | 렌더링을 프레임마다 보간하고 논리 위치는 틱 단위 | `FieldScene.cs:198-202` |
| 큰 보정 | **순간이동**(위치 덮어쓰기) | 오차 벡터를 0.1~0.2초에 걸쳐 감쇠, 임계 초과 시에만 스냅 | `FieldScene.cs:602` |
| 이동 속도 | **고침**: `EntityDelta.SelfMoveSpeed`(직업·버프 반영, `PlayerState.EffectiveMoveSpeed`)를 클라이언트가 받아 쓴다. 240은 첫 delta 전의 초기값뿐이다. 고치기 전에는 클라이언트 **240 상수**였다. 클래스(250·260)와 버프(+35~50%)를 몰랐다 | 서버가 속도를 통지하거나 계산식을 공유 | `FieldScene.cs:79`, `FieldWorld.cs:105` |
| 허용 오차 비교 | 대기 입력을 반영하지 않은 서버 위치와 비교(이동 중 무효) | 재적용 결과와 비교 | `FieldScene.cs:600` |
| 거절 통지 | **없다**(패킷은 아직 없다). ack만 멈춘다. 클라이언트는 대기 입력이 40개를 넘으면 거절 중으로 보고 서버 위치로 되돌린다 | 거절 사유와 위치를 담은 패킷 + 스냅 | `PlayerState.cs:136-142` |
| 대기 입력 상한 | **고침**: 40개(2초치) 초과 시 비우고 서버 위치로 스냅(`MaxPendingInputs`). 고치기 전에는 없었다. 거절이 계속되면 무한히 쌓였다 | 상한 + ack 정체 감지 | `FieldScene.cs:569` |
| 입력 한도 정책 | Gateway 토큰 버킷(30, 예전 40에서 낮춤) vs Field 고정 창(30, 초과 입력 3개에 **영구 차단**) | 정책 통일, 차단은 만료·통지 | `SessionRateLimiter.cs`, `PlayerState.cs:137-142` |
| 서버의 입력 소비 | **방향 래치** + 250ms 관성. 지터에 12px 보정 | 입력 버퍼를 두고 틱마다 하나씩 소비하거나 정책을 명시 | `FieldWorld.cs:102` |
| 시계 동기 | 클라이언트가 서버 틱을 stale 판정에만 쓴다 | 서버 틱 추정 + 입력에 목표 틱 | `OnlineVision.cs:53-54` |
| 지연 보상 | 없다(PvE) | 15.5절 | `FieldRuntime.cs:261-263` |
| 이상 징후 | 고정 50ms 입력이 `input-cadence`에 걸릴 수 있다 | 클라이언트 입력 타이머에 의도적 지터 또는 탐지 규칙 재설계 | `AnomalyWatch.cs:51` |
| 예측·보정 테스트 | **직접 검증하는 테스트가 없다**(아래) | 클라이언트 로직을 렌더링에서 분리해 단위 테스트 | `tests/UnitTests` |

마지막 줄을 설명한다. `tests/UnitTests`에는 서버 쪽 규칙(입력 순번·빈도, 틱 이동, delta가 매 주기 나가는 것)을 고정하는 테스트가 있지만 `FieldScene.Reconcile`이나 `ApplyInput`을 직접 부르는 테스트는 **없다.** `FieldScene`이 MonoGame의 `Scene`을 상속하고 `Ctx`와 렌더링에 깊이 묶여 있어서다. 종단 검사 도우미(`tests/EndToEndChecks/ServiceNavigation.cs`)도 서버의 ack와 위치를 이용해 걸을 뿐 클라이언트 예측을 검증하지 않는다. 즉 이 장의 15.4절에서 본 문제들은 **지금은 사람이 화면으로 보거나 이 장의 시뮬레이션으로만 드러난다.** 예측과 보정 로직을 `Vector2`와 `CanStand`를 주입받는 작은 클래스로 분리하면 단위 테스트가 가능하다. 이는 개선 제안이다.

### 코드와 문서가 서로 다른 곳

| 문서의 말 | 코드가 하는 일 | 위치 |
| --- | --- | --- |
| "받은 두 스냅샷 사이를 보간한다" (`client-prediction.md`) | 마지막 값 하나를 목표로 지수 접근한다. 두 스냅샷 사이의 보간이 아니다 | `OnlineVision.cs:174` |
| "보간은 의도적으로 약간 늦다" | 의도한 지연 상수는 없다. 약 0.2초의 늦음은 전송·발행 주기·접근 시간이 합쳐진 결과다 | `OnlineVision.cs:168-175` |
| "차이가 2픽셀 이하면 작은 부동소수점 차이로 보고 보정하지 않는다" | 비교 대상이 재적용 이전 위치라 이동 중에는 항상 초과다. 허용 오차는 **정지 후 잔여 오차**에만 작동한다 | `FieldScene.cs:600` |
| "예측 식은 서버의 속도·충돌·틱 거리와 같아야 한다" | 충돌·틱 거리·대각선 보정은 같고, **속도는 클래스·버프 때문에 이미 다르다** | `FieldScene.cs:79`, `FieldWorld.cs:105` |
| "보정 허용치를 0으로 바꿔 떨림을 본다" (`learning-path.md`) | 식이 같으면 허용치를 0으로 해도 변화가 없다(15.4.1절 L). 떨림은 식을 어긋나게 해야 보인다 | 15.4.5절 |
| 코드 주석 "남의 캐릭터는 두 갱신 사이를 메워 그린다" | 같은 오해를 부른다. 두 갱신 "사이"가 아니라 마지막 갱신을 "향해" 간다 | `FieldScene.cs:169` |

문서가 틀렸다기보다 **단순화된 설명**이다. 학습 문서는 표준 용어를 쓰고, 코드는 가장 짧은 구현을 택했다. 책은 이 간격을 숨기지 않고 여기에 적는다. 상용으로 가려면 문서의 서술이 사실이 되도록 코드를 고치는 쪽이 맞다.

---

## 15.7 직접 해 보기

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. 이 절은 실행한 것과 코드에서 도출한 기대값을 구분해 표시한다.

> **표기**: **[직접 실행]**은 집필 중 이 환경에서 실제로 돌려 확인한 것이다. **[기대값]**은 코드와 설정에서 도출한 값이며 직접 실행하지 않았다. 그래픽 클라이언트(`TestClient`)와 전체 서버(MySQL·Redis·여섯 서버)는 이 장에서 띄우지 않았다.

### 실습 1. 서버 쪽 규칙 고정 테스트 돌려 보기 [직접 실행]

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~PlayerInputTests|FullyQualifiedName~FieldWorldTickTests|FullyQualifiedName~AoiTests"
```

집필 중 실행한 결과는 **통과 14개, 실패 0개**(PlayerInputTests 4, FieldWorldTickTests 4, AoiTests 6)였다. 각 테스트가 이 장의 어느 주장을 고정하는지 읽어 보자.

- `PlayerInputTests.SetInput_순번이_커져야_받는다`: 같은 순번·작은 순번을 거절한다(15.3.4, 15.4.2절).
- `PlayerInputTests.SetInput_빈도_위반이_3번_쌓이면_이동이_차단된다`: 15.4.3절의 영구 차단 규칙. 이 테스트가 규칙을 고정하므로 15.4.3절의 문제는 **버그가 아니라 설계된 동작**이다.
- `FieldWorldTickTests.Tick_입력이_250ms를_넘게_끊기면_멈춘다`: 방향 래치의 관성(15.3.4절).
- `FieldWorldTickTests.Tick_이동속도_버프만큼_한_tick_거리가_늘어난다`: 서버가 버프를 곱한다는 사실. 클라이언트에는 대응 코드가 없다(15.3.10절).
- `AoiTests.바뀐_것이_없어도_Delta는_매_주기_나간다`: ack 갱신이 끊기지 않는다는 약속(15.3.5절).

### 실습 2. 보정이 일어나는 횟수를 직접 세 보기 [직접 실행 방법, 집필 중 실행함]

15.4.1절의 시뮬레이션을 따라 해 볼 수 있다. 저장소에는 없으므로 콘솔 프로젝트를 새로 만든다.

1. `dotnet new console`로 프로젝트를 만들고 `FieldServer`, `SharedWorld`, `SharedProtocol` 프로젝트를 참조한다. `Microsoft.Extensions.TimeProvider.Testing` 패키지(버전은 `Directory.Packages.props`의 것)도 넣는다. `internal`로 막힌 타입이 있으면 어셈블리 이름을 `UnitTests`로 두면 접근된다(`FieldServer.csproj`의 `InternalsVisibleTo`). 집필 중 시뮬레이션은 그렇게 만들었다.
2. 맵 자료 경로를 `MMORPG_MAP_DIR` 환경 변수로 `data/maps`에 맞춘다.
3. `FieldFixtures.cs`(테스트 도우미)의 입장 정보와 능력치 표를 복사해 `FieldWorld`에 플레이어를 넣는다.
4. 1ms 단위 루프로 클라이언트 송신(50ms), 서버 틱(50ms, 위상 25ms), delta(두 틱마다), 지연을 직접 구현한다. 클라이언트 쪽은 15.3.2절과 15.3.7절의 세 함수를 옮겨 적는다.

**기대값** 시나리오 A(RTT 110ms, 지터 0)에서 delta 26개 중 11개가 보정 경로를 타고 위치가 바뀐 것은 0번이다. 클라이언트 속도를 250으로 바꾸면(시나리오 I) 위치가 바뀐 보정이 10번 나온다. 이 값들은 집필 중 실제 실행 결과이며 서버 틱 위상(25ms)과 지터 시드에 따라 약간 달라질 수 있다.

### 실습 3. 클라이언트 속도를 바꿔 어긋남 만들기 [기대값]

1. 전체 서버를 띄우고(10장의 절차) `TestClient`로 **궁수**(CharacterClass `Archer`)로 입장한다.
2. 평평한 맵에서 한 방향으로 계속 걷는다. 걷는 것 자체는 부드럽지만 눈을 가까이 대면 **초당 10번 약 2px씩 앞으로 당겨지는** 미세한 끊김이 생긴다. 15.4.5절의 N 시나리오다.
3. 마법사로 `신속`(스킬 2003)을 쓰고 걷는다. 버프가 켜진 8초 동안 **100ms마다 한 걸음 가까이 앞으로 뛴다.**
4. `FieldScene.cs`의 `MoveSpeed`(79행)를 250이나 260으로 바꾸고 다시 해 본다. 기대값은 해당 클래스에서 끊김이 사라지고 전사에서는 거꾸로 생기는 것이다. **확인한 뒤에는 반드시 되돌린다.**

### 실습 4. 허용 오차를 0으로 바꿔 보기 [기대값]

`FieldScene.cs:81`의 `4f`를 `0f`로 바꾸고 실습 3의 어긋남이 **없는** 전사로 걷는다. 기대값은 **아무 차이도 보이지 않는 것**이다(시나리오 L). 이어서 실습 3의 궁수로 걷다가 멈춰 보면, 허용 오차가 4f일 때는 멈춘 위치가 서버보다 1px쯤 어긋나 있을 수 있고 0f일 때는 곧 서버 위치로 맞는 것을 로그나 디버거로 볼 수 있다. 차이는 눈으로 구별하기 어려운 1px 안팎이다.

### 실습 5. 서버 거절을 클라이언트가 모르는 상황 만들기 [기대값]

서버의 `PlayerState.cs:136`에 거절 조건을 하나 임시로 넣는다(예: 특정 키 이후 모든 입력을 `false`로 돌려준다). 클라이언트로 걸으면 **서버 쪽 캐릭터는 서 있는데 내 화면 캐릭터는 계속 걷는다**. 다른 클라이언트로 같은 맵에 들어가 있으면 그쪽 화면에는 서 있는 모습으로 보인다(시나리오 M). **실행한 뒤에는 반드시 되돌린다.**

### 도전 과제

- `Reconcile`의 허용 오차 비교를 "재적용한 결과"와 현재 위치의 비교로 바꿔 보라(15.3.8절의 스케치). 시뮬레이션의 N 시나리오에서 보정 횟수가 어떻게 변하는가.
- ack가 1초 넘게 멈추고 대기 입력이 쌓이면 서버 위치로 스냅하고 대기 입력을 비우는 방어를 넣어 보라(15.4.4절). 시나리오 M에서 갈라짐이 사라지는가.
- 클라이언트가 서버의 이동 속도를 알 수 있도록 입장 응답이나 delta에 속도(또는 버프 비율)를 싣는 방법을 설계하라. 패킷 크기와 갱신 주기에 어떤 영향이 있는가.
- 남의 캐릭터 보간을 "스냅샷 두 개를 버퍼에 쌓고 100ms 전 시각을 선형 보간"하는 방식으로 바꿔 본다면 `OnlineVision`의 어떤 구조가 달라지는가. 패킷이 늦어 버퍼가 비면 어떻게 해야 하는가.
- `MovementBlocked`를 풀어 주는 조건(시간 만료, 정체 감지)을 제안해 보고 `PlayerInputTests`의 어떤 테스트가 바뀌어야 하는지 적어 보라.

---

## 15.8 정리와 다음 장 연결

**한 장 요약**

- 지연이 있으면 서버의 답만 그리는 캐릭터는 입력 후 100~250ms 뒤에 반응한다. 예측은 입력을 보내는 순간 **서버와 같은 식**으로 로컬을 먼저 움직여 이것을 없애고, 서버 권위는 그대로다(15.1~15.2절).
- 입력에 순번을 붙이고, 보낸 입력을 대기 목록에 두며, 서버 delta의 `LastProcessedInputSequence`와 내 위치가 오면 `Reconcile`이 **확정된 입력 버리기 → 서버 위치로 되돌리기 → 남은 입력 다시 적용하기**를 한다. 식이 같으면 화면은 변하지 않는다(15.3.2~15.3.7절).
- 서버는 입력 하나를 한 걸음으로 처리하지 않는다. **방향을 래치하고 틱마다 한 걸음, 250ms 입력이 끊기면 정지**한다. 이 차이가 지터와 정체에서 12px 단위의 어긋남을 만든다(15.3.4, 15.4.3절).
- 남의 캐릭터와 NPC는 delta 위치를 목표로 **지수 접근**해 그린다. 스냅샷 버퍼가 없고, 화면은 서버 실제 위치보다 약 0.2초 늦다(15.3.9절).
- 서버와 클라이언트의 이동 식이 어긋나는 곳이 이미 있다. **클래스별 속도, 이동 속도 버프, 입력 타이밍**이다. 어긋나면 매 delta마다 앞으로 당겨져 떨림과 끊김이 된다(15.3.10, 15.4.5절).
- 큰 보정은 이 저장소에서 순간이동이다. 상용은 오차 벡터를 감쇠시킨다(15.3.11절).
- 실패 경로에서 **서버가 입력을 거절해도 클라이언트는 모른다**(15.4.4절). 정체가 풀리며 몰려온 입력이 1초 30개 한도에 걸려 **영구 이동 차단**까지 갈 수 있다(15.4.3절). 예측을 해도 서버 권위는 유지되고 위치 조작은 구조적으로 불가능하다(15.4.7절).
- PvE에서는 서버 현재 위치로 판정한다. PvP를 넣으면 **위치 이력 + 발사 틱 + 되감기 한도**의 지연 보상이 필요하다(15.5절).

**이 저장소가 한 것과 못 한 것**은 15.6절의 두 표에 있다. 코드에서 찾은 가장 중요한 약점은 셋이다. 첫째 `MovementBlocked`가 풀리지 않고 클라이언트에 통보되지 않는다. 둘째 클라이언트가 클래스 속도와 버프를 몰라 마법사·궁수에서 상시 어긋난다. 셋째 예측·보정 로직을 직접 검증하는 테스트가 없다.

**다음 장에서는** 이 장이 "서버가 보내 주는 delta"를 당연한 것으로 쓴 부분을 연다. [16장](ch16-aoi.md)은 delta가 **어떤 엔티티를, 언제, 얼마나 담는지**를 다룬다. 시야 격자(`SpatialGrid`), 세션별 시야 기억(`SessionVision`), 입장·이탈·변화 세 종류의 패킷, 먼 엔티티를 덜 자주 보내는 주기, 느린 세션의 delta를 한꺼번에 합치는 방법이다. 이 장에서 보정이 의존한 "바뀐 것이 없어도 매 주기 나가는 delta"가 그 구조 안에서 어떻게 보장되는지도 거기서 확인한다.

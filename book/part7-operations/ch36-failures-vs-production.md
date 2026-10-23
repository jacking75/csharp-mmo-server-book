# 36장 겪은 실패와 상용과의 거리

> 이 장은 책의 본문 마지막 장이다. 새 코드를 읽는 장이 아니라 **지금까지 읽은 것을 뒤돌아보는 장**이다. 7~35장에서 만난 실패와 약점을 "같은 뿌리"로 묶어 지도를 만들고, 그 가운데 고쳐진 것과 아직 남은 것을 영역과 심각도로 나누고, 이 저장소가 상용 서비스와 얼마나 떨어져 있는지를 정직하게 적는다. 그리고 이 저장소로 다음에 해 볼 학습 과제와, 코드를 읽을 때 가져갈 사고방식을 정리한다. 저장소 스스로 적은 기록은 [겪은 실패와 그 원인](../../docs/lessons-learned.md)과 [상용과의 차이](../../docs/production-gap.md)이고, 이 장은 그 두 문서에 **이 책이 코드를 읽고 실험하며 새로 찾은 것**을 더해 한 장으로 합친다.

**먼저 알고 오면 좋은 것**: 7~35장 가운데 마음에 걸렸던 장 몇 개. 이 장은 장마다 확인된 사실만 쓰고 숫자를 인용할 때는 해당 장의 조건을 함께 적으므로, 숫자가 이상하면 표의 장 링크를 따라 원문을 본다. 모든 장을 외우고 올 필요는 없다.

**이 장을 읽고 나면** 다음을 스스로 할 수 있다.

1. 이 저장소에서 겪은 실패를 **여섯 뿌리**(조용한 실패, 응답 유실과 재시도, 시간·시계 가정, 순서 가정, 한 규칙의 두 사본, 검증이 못 보는 곳)로 묶고, 새 코드를 읽을 때 같은 뿌리를 알아본다.
2. 앞 장들이 찾은 약점 62건을 **일곱 영역 × 세 심각도**의 지도에서 찾고, 그 가운데 여러 장이 따로 확인한 결함 여섯 가지가 무엇인지, 그리고 그 뒤 저장소가 무엇을 고쳤고 무엇이 열려 있는지 말한다.
3. 같은 "상용과 다르다"를 **의도적으로 하지 않은 것, 하려 했으나 못 한 것, 이 책이 새로 발견한 것**으로 가르고, 상용에서는 같은 문제를 어떻게 푸는지 한 줄씩 비교한다.
4. 초급·중급·고급 학습 과제 열한 개 가운데 자기 수준에 맞는 것을 골라 **무엇을 고치고, 무엇으로 완료를 판정하는지** 적는다.
5. 코드를 읽을 때 쓰는 열 가지 사고방식과, 7~35장을 한 줄씩 요약한 표를 가지고 이 책을 덮는다.

---

## 36.1 이 장에서 풀 문제

### 36.1.1 왜 되돌아보는가

7장부터 35장까지 스물아홉 개 장을 읽는 동안 약점과 실패를 수십 번 만났다. 각 장은 자기 주제 안에서 그것을 정직하게 적었다. 그런데 장마다 따로 읽으면 놓치는 것이 있다. **같은 모양의 실패가 장을 건너뛰어 되풀이된다**는 사실이다. 게임 로그 큐가 버린 수를 세지 못하는 것(26·32장)과, Gateway가 허용 목록에 없는 패킷을 말없이 버리는 것(18장)은 다른 코드지만 같은 실수다. "버렸는데 세지 않았다."

약점을 하나씩 외우면 이 저장소에서만 쓸모가 있다. **뿌리로 묶으면 다음에 읽을 모르는 코드에서도 쓸모가 있다.** 신입 서버 개발자가 이 저장소에서 가져가야 할 것은 약점 목록이 아니라, 약점이 생기는 모양을 알아보는 눈이다.

두 번째 이유는 정직함이다. 이 프로젝트의 목적은 [AGENTS.md](../../AGENTS.md)에 이렇게 적혀 있다. 학습용이되 **상용 서비스에 투입할 수 있는 품질**을 목표로 하고, **못 한 것은 감추지 않고 이유와 함께 문서에 남긴다.** 저장소는 그 원칙대로 [겪은 실패](../../docs/lessons-learned.md)와 [상용과의 차이](../../docs/production-gap.md)를 적어 두었다. 이 책은 그 위에서 코드를 직접 읽고 임시 프로젝트와 복사본에서 실험했고, 그 결과 **저장소의 문서가 아직 말하지 않은 것**을 적잖이 찾았다. 그것을 한곳에 모아 두는 것이 이 장의 두 번째 일이다.

### 36.1.2 풀어야 할 다섯 질문

1. **같은 뿌리의 실패가 어디서 반복되었는가.** (36.3절)
2. **무엇이 고쳐졌고 무엇이 남았으며, 남은 것은 얼마나 확실하고 얼마나 심각한가.** 특히 여러 장이 서로 모르고 같은 결함을 따로 확인한 것은 무엇인가. (36.4절)
3. **상용과 얼마나 떨어져 있는가.** 의도해서 떨어진 것과 못 해서 떨어진 것과 몰라서 떨어진 것은 어떻게 다른가. 상용 게임사는 같은 문제를 어떻게 푸는가. (36.5절)
4. **이 저장소로 다음에 무엇을 해 볼 수 있는가.** (36.6절)
5. **이 저장소를 읽으며 무엇을 가져가야 하는가.** (36.7~36.8절)

### 36.1.3 읽는 약속

- 사실의 확인 수준을 세 가지로 구분한다. **[재현]**은 이 책의 장이 실행하거나 실험해서 확인한 것(모형·복사본 실험 포함, 조건은 그 장에 있다)이다. **[코드 확인]**은 코드나 문서를 읽어 확인한 정적 사실이다. **[도출]**은 읽고 추론했을 뿐 실행하지 않은 것이다. 확인되지 않은 것을 확정처럼 쓰지 않는다.
- 앞 장의 주장은 그 장의 절로 링크하고 **그 장에서 확인된 것만** 쓴다. 이 장이 새로 한 일은 36.9와 36.10에 따로 모았다.
- 어조는 저장소를 깎아내리는 쪽이 아니다. "학습 프로젝트로서 이만큼 와 있고, 이런 것이 남았다"이다. 방어가 잘 작동하는 곳도 함께 적는다.
- **보안 약점은 방어 관점의 개선 과제로만 쓴다.** 어떻게 악용하는지는 쓰지 않고, 무엇을 막아야 하는지와 어디까지 막혀 있는지만 쓴다.

---

## 36.2 큰 그림

### 36.2.1 세 개의 장부

이 장은 세 개의 장부를 한 장으로 합친다. 장부마다 쓴 사람과 쓴 시점과 믿을 수 있는 정도가 다르다.

```mermaid
flowchart LR
  A["겪은 실패 기록<br/>docs/lessons-learned.md<br/>개발하며 틀렸던 것 13항목"] --> D["이 장의 지도"]
  B["상용과의 차이<br/>docs/production-gap.md<br/>의도한 것과 못 한 것의 선"] --> D
  C["책 7~35장의 약점 절<br/>읽고 실험하며 새로 찾은 것"] --> D
  D --> E["실패 뿌리 지도<br/>36.3"]
  D --> F["남은 일 지도<br/>36.4"]
  D --> G["상용과의 거리<br/>36.5"]
  E --> H["학습 과제와<br/>사고방식 36.6~36.7"]
  F --> H
  G --> H
```

- **겪은 실패 기록**은 개발하는 동안 실제로 틀렸던 것이다. 값이 큰 만큼 범위가 좁다. 이 장의 다섯 장면(조용한 실패, 설정, 검증 환경, 이름 충돌, 본문 두 번 읽기)이 거기서 왔다.
- **상용과의 차이**는 저장소가 스스로 그은 선이다. "구멍이 있다"에서 "운영이 없다"로 이유가 옮겨 갔다고 적었다(그 문장은 36.5.2절에서 다시 본다).
- **책 7~35장의 약점 절**은 코드를 처음 읽는 사람의 눈으로 찾은 것이다. 저장소가 이미 알던 것과 몰랐던 것이 섞여 있다. 앞의 두 장부에 없는 것이 이쪽에 많다.

### 36.2.2 저장소는 어떻게 여기까지 왔는가

커밋 이력으로 보면 이 저장소의 진화는 한눈에 들어온다.

![커밋 날짜로 본 저장소의 진화. 6월 첫 커밋부터 10월 공개 전 리뷰까지의 열 개 지점과 .cs 파일 수](../images/ch36-timeline.svg)

`git log`와 `git ls-tree`로 직접 센 값이다([36.10절](#3610-직접-해-보기) 실습 5). `.cs` 파일은 8월 7일 96개에서 9월 7일 끝 161개를 거쳐 9월 11일 302개, 10월 22일 334개가 된다. **늘어난 것의 대부분이 9월 7일부터 11일 사이**다. 이 속도로 쌓은 구조라면 약점이 남는 것이 오히려 자연스럽다. 이 사실을 깎아내리는 데 쓰지 않고 이렇게 읽는다. **짧은 기간에 상용 모양의 구조를 거의 다 세웠고, 그 위의 검증과 정리가 아직 따라오는 중이다.**

저장소가 스스로 적은 개발 순서(잠복 결함 → 측정 → 게임 루프 → 동기화 → 보안 → 운영 → 콘텐츠 → 확장)도 이 이력과 맞는다. `787ffee`(로드맵 0·1단계)가 `9b07ed9`(3·4단계)보다 앞서고, `74dbd05`(7단계)는 9월 10일에 있다. [겪은 실패](../../docs/lessons-learned.md) 12절이 "하고 싶은 것부터 하지 않은 것이 제일 잘한 결정"이라고 적은 순서가 커밋 이력으로 확인된다.

그리고 마지막 두 커밋이 중요하다. 10월 21일의 `a568a9d`와 22일의 `b0c0135`는 새 기능이 아니라 **공개 전 보안·결함 수정과 문서 정비**다. 이 책이 처음 읽은 코드는 그 직후의 `HEAD`(`b0c0135`)이고, 이 책이 찾은 약점은 그 뒤에도 열려 있던 것들이다. 그 뒤 작업 트리에서 저장소가 이 약점 가운데 47건을 완전히 고쳤고 15건을 일부 고쳤으며(36.4.1절), 이 장은 **고친 뒤의 코드**를 기준으로 다시 썼다. 고친 것은 "고쳐짐"으로 표시하고 고친 경위를 남긴다. 29장이 그 두 커밋의 결함 수정 다섯 건 가운데 네 건에 회귀 시험이 없다고 적은 것([29장 29.4.5](../part6-concurrency/ch29-concurrency-bugs.md))이 이 맥락의 한 사실이다.

### 36.2.3 새로 나오는 말

| 말 | 뜻 | 어디서 |
| --- | --- | --- |
| **뿌리** | 겉으로 다른 실패 여럿이 공유하는 같은 원인. 이 장의 분류 단위이고 필자의 분류다 | 36.3 |
| **조용한 실패** | 예외·경고 없이 실패가 성공처럼 보이는 것. 버렸는데 세지 않은 것까지 포함한다 | [겪은 실패](../../docs/lessons-learned.md) 1절 |
| **아웃박스** | 변경과 같은 트랜잭션에 "보낼 사건"을 행으로 남기고 별도 일꾼이 전달하는 방식. 커밋과 부수 효과가 어긋나지 않는다 | [28장 28.7.1](../part6-concurrency/ch28-transaction-idempotency.md) |
| **재화 원장** | 재화 변동을 추가 전용 행으로 남기고 잔액을 그 합으로 보는 방식. 어긋나면 원장이 진실이다 | [28장 28.7.1](../part6-concurrency/ch28-transaction-idempotency.md) |
| **사가** | 작은 트랜잭션을 이어 붙이고, 실패하면 보상 트랜잭션으로 되돌리는 방식 | [캐릭터 샤딩 범위](../../docs/character-sharding-scope.md) 3.2절 |
| **카나리·블루그린** | 새 버전을 일부에게만 열어 지표로 판정하는 방식, 새 버전 군을 따로 띄워 한꺼번에 넘기는 방식 | [33장 33.12](ch33-deploy-shutdown-backup.md) |
| **SLO** | 서비스 수준 목표. "틱 지연 p99 < 10ms"처럼 지표로 쓰고 어기면 알린다 | [32장 32.5](ch32-observability.md) |
| **카오스 테스트** | 운영과 같은 환경에서 프로세스를 죽이고 지연을 주입해 장애 대응을 시험하는 것 | [29장 29.9.5](../part6-concurrency/ch29-concurrency-bugs.md) |
| **변이 테스트** | 코드를 일부러 바꿔 보아 테스트가 잡는지 보는 것. 통과가 방어의 증거인지 시험한다 | [35장 35.8.2](ch35-testing.md) |
| **RPO·RTO** | 복구 시점 목표(얼마까지 잃어도 되나)와 복구 시간 목표(얼마 안에 되살리나) | [33장 33.11.1](ch33-deploy-shutdown-backup.md) |

위 표에서 "상용에서는 보통"으로 묘사하는 기법은 모두 **일반적으로 알려진 방식**이다. 이 장에서 어떤 제품도 실행하거나 버전을 확인하지 않았다.

---

## 36.3 겪은 실패 지도: 같은 뿌리가 어디서 반복되었나

### 36.3.1 지도

아래 그림은 7~35장을 가로로, 여섯 뿌리를 세로로 놓고 **그 장의 "약점" 절이 이 뿌리의 사례를 다룬 곳**에 점을 찍은 것이다. 한 줄을 따라가면 같은 뿌리가 어느 장에서 되풀이되는지, 한 장을 따라 내려가면 그 장의 약점이 어느 뿌리에서 왔는지 보인다. 애니메이션은 여섯 뿌리를 차례로 강조한다. 정지해서 보아도 점의 위치만으로 읽힌다.

![실패 뿌리 지도: 여섯 뿌리 × 7~35장 점 도표. 여섯 줄을 차례로 강조하는 애니메이션](../images/ch36-root-map.svg)

점의 분류는 필자의 판단이다. 한 사례가 두 뿌리에 걸치는 일이 흔하다. 예컨대 저장 응답 유실 뒤 영구 충돌은 "응답 유실"이면서 "검증이 못 보는 곳"이다. 그래서 점의 개수를 세어 어느 뿌리가 더 나쁜지 가리는 데 쓰지 않고, **이 뿌리들이 책 전체에 퍼져 있다**는 사실을 보는 데 쓴다.

### 36.3.2 뿌리 1. 조용한 실패

[겪은 실패](../../docs/lessons-learned.md) 1절은 "이 프로젝트에서 시간을 가장 많이 먹은 결함은 하나도 예외 없이 오류를 내지 않는 결함이었다"고 적는다. 사건 일곱 개(Gateway 전달 허용 목록, 유입 제한 버킷, MemoryPack 다형 직렬화, 시야 Enter 유실, `catch { }` 19곳, `.gitignore`의 `[Ll]og/`, 전이 중 lease 갱신)를 표로 묶고, 처방을 이렇게 적었다. **버려도 되지만 세어는 둬야 한다.** 개수가 0이 아닌 지표는 그 자체로 조사할 이유라는 말도 함께 있다.

저장소는 이 처방을 일부에 적용했다(`ReportRejected`, `QueueDropped`가 코드에 있다). 이 책은 같은 처방이 **닿지 않은 자리**를 장마다 찾았다.

| 사례 | 장 | 왜 조용했나 | 확인 |
| --- | --- | --- | --- |
| 링크 송신 루프의 예외 | [24장 24.5.3](../part6-concurrency/ch24-thread-model.md), [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md) | 태스크가 죽어도 핑은 계속 처리되어 링크가 살아 있는 것처럼 보였다. **고쳐짐**: 이제 경고 로그를 남기고 링크를 닫는다(36.4.3절 ③) | 재현(예외까지), 이후 연쇄는 도출 |
| 게임 로그가 버린 수 (**고침**: `Wait` + `TryWrite`) | [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md), [32장 32.6.3](ch32-observability.md) | `DropWrite` 큐에서 `TryWrite`가 가득 차도 `true`를 돌려준다 | 재현 |
| 큐 깊이 게이지 | [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md) | 루프가 갱신하는 값이라 루프가 멈추면 낡는다(큐 8,192건에 게이지 0) | 재현 |
| `ChannelChangeResponse`의 허용 목록 누락 | [18장 18.7.2](../part4-field/ch18-transition-leave-save.md), [35장 35.8.2](ch35-testing.md) | Gateway가 말없이 버리고, `ForwardAllowlistTests`가 그 누락을 정답으로 고정한다 | 코드 확인 |
| `MapDataVersion` 불일치 | [14장 14.5.2](../part4-field/ch14-map-movement.md) | 로그 없이 링크를 닫고 클라이언트도 조용히 무시한다 | 코드 확인 |
| 카탈로그 Fallback | [17장](../part4-field/ch17-npc.md), [19장 19.6.3](../part5-content/ch19-combat-growth.md), [23장 23.4.4](../part5-content/ch23-data-pipeline.md) | **고침.** (고치기 전: 표 로딩이 3회 실패하면 기본값으로 조용히 돌았다.) 지금은 성공할 때까지 재시도하고 지표·readiness·입장 거절로 드러낸다 | 재현(고치기 전), 코드(현재) |
| 정의되지 않은 스킬 `Kind` | [20장 20.4.7](../part5-content/ch20-skills-buffs.md) | `default` 가지에서 조용히 버프로 저장·전파됐다. **고쳐짐**: 표 검증이 `Kind` 0~2 밖을 import 전에 거절한다(D8) | 재현 |
| 파티 명단이 Field 사본으로 가는 길 | [22장 22.5.6](../part5-content/ch22-quest-trade-party-chat.md) | 전이·재입장 시 빈 사본이 되어 경험치 분배가 조용히 사라진다 | 코드 확인 |
| 처치 보상 요청의 실패 | [19장 19.6.3](../part5-content/ch19-combat-growth.md) | 경고 로그 한 줄 뒤 재시도·보관 없이 사라진다 | 재현 |
| 시야 `Publish`의 "보냈다" 기억 | [16장 16.6.1](../part4-field/ch16-aoi.md) | 큐에 넣기 전에 기억을 갱신해서 유실되면 영영 안 보인다([겪은 실패](../../docs/lessons-learned.md) 1절의 "시야 Enter 유실"과 같은 계열) | 코드 확인 |
| 운영 API 감사 로그 | [33장 33.11.1](ch33-deploy-shutdown-backup.md), [34장 34.9](ch34-security-cheat.md) | 401·조회는 남지 않고, 쓰기 실패는 삼키고, 기록은 행위 뒤에 쓴다 | 재현 |
| 구현 검사의 통과 건수 | [35장 35.8.2](ch35-testing.md) | **고쳐짐(T6).** 단계와 DB 계약 단언의 통과 건수를 세고 `ExpectedSteps`와 다르면 실패한다. 인라인 검사는 세지 않는다. Redis가 없어 전체 경로의 건수는 확인하지 못했다 | 코드 확인 |

이 가운데 가장 교과서적인 것이 게임 로그다. 코드를 직접 보자.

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

**[고쳐짐]** 지금은 큐를 `FullMode.Wait`로 만들어 `TryWrite`의 false가 곧 "가득 참"이다(`GameLogQueueTests`). 아래는 고치기 전의 설명이다.

`Enqueue`는 "가득 차 있으면 버리고 `false`다"라고 약속한다. 그런데 큐를 `DropWrite`로 만들었다. .NET의 이 모드에서 `TryWrite`는 가득 차도 **성공으로 보고하고 새 항목을 조용히 버린다.** 그래서 `_dropped.Add(1)`이 있는 줄은 **큐가 넘칠 때는 실행되지 않는다.** 이 줄이 실행되는 때는 배치 INSERT가 실패한 때뿐이다(`GameLogWriter.cs:90`). 26장은 이 약점을 이렇게 확인했다(**재현**). `GameLogClient`에 10,000건을 넣었더니 4,096건만 도착하고 `Dropped`는 0이었다. 32장은 20,000줄을 보냈더니 응답은 `accepted` 20,003인데 Log DB에는 9,592줄만 들어 있었다. 지표 이름까지 만들어 두고 정작 오르지 않는 지표가 된 것이다. **세어 둔다는 처방이 코드 모양으로는 있는데 동작으로는 없는 경우**이고, 이것이 조용한 실패가 가장 오래 숨는 모양이다.

> **다음에 알아채는 법.** "여기서 버려도 되나?"라는 질문에 "된다"고 답했다면 곧바로 "누가 그 사실을 알 수 있는가?"를 묻는다. 지표 이름이 있다는 것과 지표가 실제로 오른다는 것은 다르다. 한 번은 일부러 넘치게 해서 올라가는지 본다. 26장이 한 일이 이것이다.

### 36.3.3 뿌리 2. 응답 유실과 재시도

"한 번 더 보내도 안전하다"는 가정은 서버 개발에서 가장 자주 깨지는 가정이다. 서버가 처리했는데 응답이 도중에 사라지면 보낸 쪽은 실패로 안다. 이 저장소는 이를 막으려고 **멱등 영수증**(8장·28장)을 만들었다. 같은 `RequestId`로 다시 오면 처음의 결과를 재생한다. 그런데 장치가 완벽해도 **보내는 쪽이 같은 번호를 다시 쓰지 않으면** 소용이 없다.

```mermaid
sequenceDiagram
  participant F as Field
  participant W as DBWorker
  participant D as DB
  F->>W: 저장(요청 R1, 기대 버전 v0)
  W->>D: UPDATE v0에서 v1로, 커밋
  W--xF: 응답이 사라진다
  Note over F: 실패로 안다. 자기 버전은 v0
  F->>W: 저장(새 요청 R2, 기대 버전 v0)
  W-->>F: VersionConflict (DB는 v1)
  Note over F: 이후 모든 저장이 같은 이유로 거절된다
  F->>W: 같은 R1로 다시 보내면
  W-->>F: 영수증이 첫 성공을 재생한다
```

위 그림은 27장이 SQLite와 PostgreSQL 18.6에서 **재현**한 장면을 줄인 것이다([27장 27.5.3](../part6-concurrency/ch27-single-writer-lease-epoch.md), 18장이 가짜 DB로 먼저 보았다). **DB 쪽 장치는 완벽하게 작동했고 Field가 그것을 쓰지 않아서** 영구 충돌이 된다. 같은 뿌리가 책 곳곳에 있다.

| 사례 | 장 | 모양 | 확인 |
| --- | --- | --- | --- |
| 캐릭터 생성의 `RequestId`를 서버가 만든다 | [8장 8.3.5](../part3-entry/ch08-world-character.md) | 응답 유실 뒤 클라이언트가 재시도하면 영수증이 이어 주지 못하고 오류 29를 받는다 | 재현 |
| 시야 `Publish` 유실 | [16장 16.6.1](../part4-field/ch16-aoi.md) | 재동기화 경로가 없다 | 코드 확인 |
| `RewardAsync` 실패 | [17장](../part4-field/ch17-npc.md), [19장 19.6.3](../part5-content/ch19-combat-growth.md) | 재시도·보관 없이 사라진다. 퀘스트 진행도도 함께 사라진다([22장 22.9](../part5-content/ch22-quest-trade-party-chat.md)) | 재현 |
| 저장 응답 유실 | [18장 18.5.7](../part4-field/ch18-transition-leave-save.md), [27장 27.5.3](../part6-concurrency/ch27-single-writer-lease-epoch.md) | 위 그림. 새 `RequestId`가 영구 충돌을 만든다 | 재현 |
| 상점 응답 번호 혼용 | [21장 21.5.1](../part5-content/ch21-items-shop.md) | Field의 결과 번호를 클라이언트가 다른 표로 읽어 "아이템을 찾을 수 없다"로 표시한다. 응답 유실 때 새 `CommandId`로 다시 사면 이중 구매다 | 재현 |
| 거래 정산의 `commandId` | [29장 29.9.3](../part6-concurrency/ch29-concurrency-bugs.md) | **고침.** (고치기 전: 호출마다 새로 만들어 영수증이 중복 정산을 막지 못했다.) 지금은 거래 세션의 `TradeId`다 | 도출 |
| 재시도 정책 | [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md), [30장 30.5.2](ch30-db-layer-migration.md) | 오류 종류를 보지 않고 3회 시도하며, 같은 함수가 여섯 저장소에 복사되어 있다. 영수증 14일 뒤 재전송은 본체를 다시 실행한다(이중 구매 재현) | 재현 |

**다음에 알아채는 법.** 응답을 기다리는 모든 호출에 "응답이 안 오면 호출자는 무엇을 하는가, 그때 호출자가 보낼 요청은 이전 요청과 같은 키를 쓰는가"를 묻는다. 서버 쪽 멱등 장치를 만든 날, **호출하는 쪽 코드도 같은 날 확인**해야 한다.

### 36.3.4 뿌리 3. 시간·시계 가정

시간은 조용한 곳에서 깨진다. 숫자 하나, 주석 한 줄이 환경과 맞지 않아도 정상 경로에서는 아무 일이 없다.

| 사례 | 장 | 어긋난 것 | 확인 |
| --- | --- | --- | --- |
| 재개 유예 설정 | [11장 11.8](../part3-entry/ch11-session-lifecycle.md) | `FieldOptions.ResumeGraceSeconds`는 검증만 하고 읽는 곳이 없다. 클라이언트는 60초를 상수로 복제했다 | 코드 확인(36.10절에서 다시 확인) |
| 틱 지연 SLO | [12장 12.7](../part4-field/ch12-tick-loop.md) | 문서의 "p99 < 10ms"가 Windows 타이머 해상도에서는 항상 어긋난다. 기준이 환경 조건 없이 적혀 있다 | 재현 |
| 서버 정체 700ms | [15장 15.4](../part4-field/ch15-client-prediction.md) | 15장의 모형에서 정체가 풀려 쌓인 입력이 한꺼번에 도착하자 `MovementBlocked`가 켜졌다(시나리오 S700) | 재현(모형) |
| 쿨다운·버프의 시간 표현 | [20장 20.6](../part5-content/ch20-skills-buffs.md) | 문서는 `ExpiresAt` 기반, 코드는 `StartedAt`+`Duration` 경과 판정 | 코드 확인 |
| 종료 시한 | [25장 25.7.4](../part6-concurrency/ch25-async-task-cancel.md) | 주석은 "기본 5초"인데 .NET 10 기본은 30초. 호스트 시한 30초가 스크립트 시한 60초보다 짧다 | 재현 |
| 큐 대기 시한 | [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md) | 레인 큐 대기에 시한이 없다(최악 입장 192초, 콘텐츠 384초). 호출자는 3초에 포기한다 | 실측 + 산술 |
| 시한만 지난 주인의 저장 | [27장 27.5.5](../part6-concurrency/ch27-single-writer-lease-epoch.md) | `LeaseExpiresAtUnixMs >= @now` 조건은 안전에 필수가 아닌데 회복 가능한 정지를 영구 실패로 만든다 | 재현 |
| 영수증 보관 14일 | [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md) | 14일이 곧 멱등의 유효 기간이고, 영수증 완료 시각은 앱 서버 시계다 | 재현 |
| 결정적 시계 | [29장 29.9.3](../part6-concurrency/ch29-concurrency-bugs.md) | `FakeTimeProvider`로 못 미는 시계가 남아 있다(`GameLogClient`, `ClientConnectionRegistry`) | 코드 확인 |
| DB 시한 | [30장 30.5.2](ch30-db-layer-migration.md) | 호출자 시한 3초, DB 연결 15초·문장 30초, 풀 상한 100이 서로 다른 곳에서 정해진다 | 코드 확인 |
| 등록 TTL | [31장 31.10](ch31-scale-out.md) | Field 한 대의 죽음이 그 등록의 TTL 동안 Gateway 전체의 readiness를 내린다(강제 종료한 Field의 키가 약 12초 뒤 사라지는 것은 실험으로 보았다) | 도출 |

이 뿌리에서 저장소가 **잘한 곳**도 분명하다. 만료를 **DB 시각**으로 판정한다(27장, DB 계약 검사가 지킨다). 응용 서버끼리 시계가 달라도 lease 판정은 어긋나지 않는다. 시계 가정이 깨지는 곳은 이 한 가지 원칙이 닿지 않은 주변부(주석, 설정, 타이머 사이의 관계)에 모여 있다.

### 36.3.5 뿌리 4. 순서 가정

"A 다음에 B가 온다"고 쓴 코드는 A와 B가 다른 스레드나 프로세스에서 올 때 깨진다.

| 사례 | 장 | 가정 | 확인 |
| --- | --- | --- | --- |
| 접속·해제 이벤트 | [24장 24.5.1](../part6-concurrency/ch24-thread-model.md) | 접속 이벤트가 해제 이벤트보다 먼저 불린다고 가정. 연결을 곧바로 RST로 닫는 극단적인 실험(1,500회씩)에서 1.5~6%의 닫힌 세션이 레지스트리에 영영 남았다 | 재현 |
| 입장 워커가 둘 | [24장 24.5.2](../part6-concurrency/ch24-thread-model.md) | 같은 세션의 `Join`과 `Leave`가 순서대로 처리된다고 주석이 적었다 | 도출 |
| 전이 중 lease 갱신 | [18장 18.5.8](../part4-field/ch18-transition-leave-save.md), [29장 29.4.1](../part6-concurrency/ch29-concurrency-bugs.md) | Field commit 뒤 목적지 activate 전에 갱신이 가면 "없음"을 받아 세션을 닫는다(`b0c0135`에서 고침) | 커밋 |
| 거래 확정 재전송 | [22장 22.4.4](../part5-content/ch22-quest-trade-party-chat.md), [29장 29.3.1](../part6-concurrency/ch29-concurrency-bugs.md) | 정산 중 `Confirm`이 다시 오면 정산이 두 번 나갔다(`a568a9d`에서 고침) | 커밋, 모형 |
| 취소의 부분 완료 | [25장 25.7.3](../part6-concurrency/ch25-async-task-cancel.md) | 취소한 `LeaveAsync`는 월드에서는 빠지고 저장·반납은 0이다 | 실험 |
| 종료 순서 | [33장 33.11.1](ch33-deploy-shutdown-backup.md) | 요청은 순위대로, 대기는 한꺼번에. Field의 저장이 DBWorker 종료 뒤에 시도된다 | 재현 |
| 배포 여섯 걸음 | [33장 33.11.1](ch33-deploy-shutdown-backup.md) | 순서를 지키는 것은 사람이고 스크립트가 강제하지 않는다 | 코드 확인 |

[겪은 실패](../../docs/lessons-learned.md) 12절의 "되돌아보면 순서가 가장 중요했다"는 **개발 순서**의 이야기다(측정이 있어야 개선폭을 말하고, 정상 종료가 있어야 무중단 증설을 시험한다). 위 표는 **실행 순서**의 이야기다. 둘이 같은 교훈의 두 얼굴이다. 개발할 때 순서를 정해서 지켰듯 런타임에서도 **순서를 코드가 강제하는지, 사람이나 우연이 지키는지**를 물어야 한다.

### 36.3.6 뿌리 5. 한 규칙의 두 사본

같은 규칙이 두 곳에 있으면 어느 날 서로 달라진다. 그리고 두 곳을 따로 시험하면 둘 다 통과한다. [겪은 실패](../../docs/lessons-learned.md) 7절("규칙이 갈리면 검증도 갈려야 한다")과 13절("같은 본문을 두 번 읽으면 두 번 검증해야 한다")이 이 뿌리의 처방이다. 이 책이 가장 많이 만난 뿌리이고, 대표 사례가 이동 입력 한도다.

```csharp
    // 세션 하나가 초당 보낼 수 있는 패킷 수. 종류별로 나눈다.
    // 이동은 Field의 PlayerState.SetInput 한도(초당 30)보다 크면 안 된다. 크면 Gateway를 통과한 정상 입력이
    // Field에서 한도 위반으로 쌓여 이동이 영구 차단된다.
    public int MoveInputRatePerSecond { get; set; } = 30;
```
*`GatewayServer/GatewayOptions.cs:97-100`*

```csharp
        if (_time.GetElapsedTime(_inputWindowStart, timestamp) >= InputWindow) { _inputWindowStart = timestamp; _inputCount = 0; }
        if (++_inputCount > MaxInputsPerSecond)
        {
            if (++_inputViolations >= 3) MovementBlocked = true;
            return false;
        }
```
*`FieldServer/World/PlayerState.cs:137-142`*

**고치기 전**에는 Gateway가 세션마다 **초당 40건**까지 이동 입력을 통과시켰고, Field는 `++_inputCount > 30`이라고 상수를 코드에 박아 **1초 창에서 30건**을 넘는 입력을 거절했다. 거절이 세 번 쌓이면 `MovementBlocked`가 켜진다. 하위(Field)가 상위(Gateway)보다 좁았으므로 정상 입력이 31~40건 도착해도 Gateway는 통과시키고 Field는 거절하며 위반을 쌓았다. 그리고 `MovementBlocked`를 되돌리는 코드와 클라이언트에게 알리는 경로는 없다(13장 [13장 13.9.1](../part4-field/ch13-player-world-model.md)). 앞 장들이 서로 다른 방법으로 이것을 확인했다.

| 장 | 어떻게 확인했나 (고치기 전 코드) |
| --- | --- |
| [13장 13.9.1](../part4-field/ch13-player-world-model.md) | 코드를 읽고 추론했다 |
| [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md) | 실제 `SessionRateLimiter`와 `PlayerState.SetInput`을 이어 붙여 실행: 35건·40건/초 일정 전송이 첫 1초에 영구 차단 |
| [34장 34.12](ch34-security-cheat.md) | 한꺼번에 40개를 보내면 30개 수락, 33번째 입력에서 이동 차단. 5초 뒤에도 풀리지 않음 |
| [35장 35.8.2](ch35-testing.md) | 두 한도를 이은 단위 테스트를 복사본에 썼더니 빨갛고, Gateway 한도를 30으로 낮추면 녹색 |

**지금은 고쳐졌다.** 위 코드가 고친 뒤의 모양이다. Gateway의 `MoveInputRatePerSecond` 기본값이 30으로 내려갔고, Field의 30은 `PlayerState.MaxInputsPerSecond`라는 이름 붙은 상수가 되어 `SetInput`이 그것을 쓴다. 35장이 "먼저 필요하다"고 적은 제품 결정은 "Gateway를 낮춘다"로 내려졌다. 그리고 두 값을 잇는 시험이 `SessionRateLimiterTests`에 정식으로 들어왔다. 이 시험은 두 한도를 한 시계로 이어 붙여 입력을 흘려 보내는 것이 아니라 `new GatewayOptions().MoveInputRatePerSecond <= PlayerState.MaxInputsPerSecond`라는 **부등식 하나**를 지킨다. 어느 한쪽 숫자만 고치면 빨갛게 되므로 "한 규칙의 두 사본"을 묶는 데는 충분하다. 다만 `MovementBlocked`를 풀거나 클라이언트에게 알리는 경로는 여전히 없다. 한도를 맞췄을 뿐 한도를 넘었을 때의 복구는 열려 있다.

이 사례의 교훈은 한 줄이다. **규칙이 두 곳에 있으면 두 곳을 이어 붙인 시험이 필요하다.** 부품을 각각 시험하는 단위 테스트는 둘 다 통과한다. 35장이 이 시험을 저장소에 넣지 않은 이유는 "Gateway를 낮출지 Field를 올릴지"라는 **제품 결정**이 먼저였기 때문이다. 그 결정이 내려지자 시험도 같이 들어왔다.

같은 뿌리의 다른 사례를 모으면 이렇다.

| 사례 | 장 | 두 사본 |
| --- | --- | --- |
| 클라이언트 속도 상수 240 | [15장 15.6](../part4-field/ch15-client-prediction.md) | 서버는 클래스별 속도·버프를 쓰고 클라이언트는 상수를 쓴다 |
| 재개 유예 60초 | [11장 11.8](../part3-entry/ch11-session-lifecycle.md) | `FieldOptions.ResumeGraceSeconds`(읽는 곳 없음), `GatewayOptions.ResumeGraceSeconds`(실제로 쓰임), 클라이언트 상수 60. 세 사본 가운데 하나만 살아 있다(36.10절 실습 1) |
| 오류 번호 표 | [21장 21.5.1](../part5-content/ch21-items-shop.md) | Field의 `CharacterServiceResult` 번호를 클라이언트가 `EconomyResult`로 읽는다 |
| 순찰 규칙·스폰 좌표 | [17장](../part4-field/ch17-npc.md), [23장 23.4.4](../part5-content/ch23-data-pipeline.md) | `FieldNpc.Tick`과 `NpcState.Tick`에 복제, NPCServer와 Field가 다른 위치에서 시작할 수 있다 |
| 검증과 로더 | [23장 23.4.4](../part5-content/ch23-data-pipeline.md) | 검증이 통과시킨 값(`Kind=300`)을 로더가 거절한다 |
| 재시도 함수 | [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md) | 같은 함수가 여섯 저장소에 복사되어 있다 |
| SQL 식별자 목록 | [30장 30.5.2](ch30-db-layer-migration.md) | SQL 문자열과 `SqlIdentifiers` 목록을 손으로 따로 맞춘다. PostgreSQL 퀘스트 결함의 원인이었다(36.4.3절). 두 이름을 더해 고쳤지만 두 사본을 손으로 맞추는 구조는 그대로다 |
| 허용 목록 시험 | [35장 35.8.2](ch35-testing.md) | `ForwardAllowlistTests`가 목록을 베껴 변경 감지만 한다 |
| 본문 두 번 읽기 | [7장 7.3.10](../part3-entry/ch07-login-account.md) | 인증 미들웨어와 모델 바인더가 같은 본문을 따로 파싱한다([겪은 실패](../../docs/lessons-learned.md) 13절, 고침) |
| 문서와 코드 | 각 장의 "문서와 코드가 어긋나는 곳" | 주석·문서·코드가 서로 다르다. 7~35장이 장마다 두세 건에서 열 건 안팎씩 적었다 |

마지막 줄이 가장 많다. 문서와 주석도 **규칙의 사본**이다. 코드가 바뀌면 사본이 낡는다. 36.7절의 "주석을 의심한다"가 여기서 나온다.

### 36.3.7 뿌리 6. 검증이 못 보는 곳

앞의 다섯 뿌리가 "왜 결함이 생기는가"라면 이 뿌리는 "왜 결함이 늦게 발견되는가"다. 이 저장소가 검증을 소홀히 했다는 말이 아니다. 단위 193건과 DB 계약 검사와 구현 검사와 종단 검사와 부하 시험이 모두 있고, 35장이 이를 높이 평가했다. 그런데도 검증은 **자기가 보는 줄만** 지킨다.

| 모양 | 사례 | 장 |
| --- | --- | --- |
| 시험 자체가 없다 | 거래, 맵 전이의 prepare·commit·activate, 접속·해제 순서, `SharedObservability`(게임 로그·헬스·drain), 입장 Lua, 세션 수명 판정 | [35장 35.7](ch35-testing.md)의 25건 |
| 있어도 한 겹의 약화를 못 본다 | `OwnerEpoch` 조건만 지워도 DB 계약 검사가 통과한다(방어가 겹쳐서). `RecordInput` 호출을 지워도 단위 192건(실험 당시)이 통과한다(배선을 시험하지 않아서) | [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md), [35장 35.8.2](ch35-testing.md) |
| 정기적으로 돌지 않는다 | PostgreSQL 계약 검사가 세 장에서 같은 줄에서 실패한 채 방치됐다(지금은 고쳐졌다). CI를 두지 않은 것은 의도이고, 그 대가가 이것이었다. **T1로** 예약 작업(`Register-ContractChecksTask.ps1`)과 릴리스 전 게이트(`Test-ContractCheckFreshness.ps1`)를 더했다. 알림은 없고, 성공 경로는 Redis·PostgreSQL이 없는 환경이라 실행해 보지 못했다 | [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md), [30장 30.5.2](ch30-db-layer-migration.md), [35장 35.7](ch35-testing.md) |
| 고칠 때 시험을 안 붙인다 | 공개 전 결함 수정 5건 중 4건에 회귀 시험이 없었다. 이번 수정에서는 이동 한도(단위 시험 1건), 파티 동시 가입·Redis 값 서명(구현 검사 2건)에는 시험이 같이 붙었고, PostgreSQL 식별자와 송신 루프에는 붙지 않았다 | [29장 29.4.5](../part6-concurrency/ch29-concurrency-bugs.md) |
| 가짜가 진짜보다 관대하다 | `FakeDbWorkerHandler`가 epoch를 늘 1로 답하고 요청의 epoch·시한을 보지 않았다. **T4로 고침**: 진짜처럼 보고, 남은 차이(영수증 본문 해시, 정산 내용)는 클래스 주석에 적었다 | [35장 35.8.2](ch35-testing.md) |
| 검증이 낡았다 | `ImplementationChecks`의 픽스처, 장비 단언, 귀속 거래가 동시성 검사를 깬 일([겪은 실패](../../docs/lessons-learned.md) 9절, 29장 사례 4.2) | [29장 29.4.2](../part6-concurrency/ch29-concurrency-bugs.md) |
| 조건을 안 바꿔 본다 | 격리 수준을 READ COMMITTED로 낮춰 본 검사, 구매 도중 실패 주입, 마이그레이션 체크섬 위반 | [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md), [30장 30.5.2](ch30-db-layer-migration.md), [21장 21.6.1](../part5-content/ch21-items-shop.md) |

가장 강한 한 문장은 35장이 적은 이것이다. **검증이 통과해도 방어가 살아 있다는 보증은 아니다.** 변이 실험 일곱 건 가운데 둘이 살아남았다(실험 당시의 결과이고, 그 뒤 고친 곳에는 다시 돌리지 않았다). 반대로 29장이 센 것에도 눈여겨볼 대목이 있다. 사례 30건 가운데 **막힘 6건은 모두 판정을 원자 연산 한 번(DB 한 문장, Redis Lua 한 번)에 맡긴 곳**이다. 남은 19건은 대부분 메모리 상태와 프로세스 사이의 약속(타이머, 큐, 링크, 클라이언트와 서버)에 모여 있다([29장 29.2.5](../part6-concurrency/ch29-concurrency-bugs.md)). 방어가 잘 되는 곳과 안 되는 곳의 경계가 선명하다는 뜻이고, 이 저장소에서 가장 값진 발견 가운데 하나다.

### 36.3.8 뿌리 밖의 교훈: 실패가 아니라 처방

[겪은 실패](../../docs/lessons-learned.md)의 13항목 가운데 몇 개는 "이렇게 틀렸다"보다 "이렇게 하면 된다"에 가깝다. 이것들은 위 지도에 점이 없다. 대신 이 책의 어느 장에서 그 처방이 쓰였는지를 짝지어 두면 읽기 쉽다.

| 처방 | 저장소의 기록 | 이 책에서 쓰인 곳 |
| --- | --- | --- |
| **측정을 먼저 한다.** 원인을 짐작하면 틀린다 | 32봇 붕괴: 지표가 전부 결백했고 병목은 구조였다(2절) | 틱 예산이 대부분 비어 있다는 [12장 12.4.4](../part4-field/ch12-tick-loop.md), DBWorker를 멈춰도 틱 지연이 2.2ms로 변하지 않았다는 [26장 26.4](../part6-concurrency/ch26-actor-queue-backpressure.md), 같은 현상(약 2.8ms)을 다시 본 [32장 32.4](ch32-observability.md) |
| **상태의 주인을 먼저 정한다** | 파티는 Redis, 거래는 Field 메모리, 퀘스트 진행도는 보상 트랜잭션(3절) | [13장](../part4-field/ch13-player-world-model.md), [22장](../part5-content/ch22-quest-trade-party-chat.md), [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md). 주인을 정하지 못한 곳이 36.3.4~36.3.5의 사례들이다 |
| **기본값은 기존 행에 의미를 부여한다** | `DEFAULT 0`이 모든 캐릭터를 죽은 상태로 만든다(4절) | [30장](ch30-db-layer-migration.md)의 expand·contract 판정, 마이그레이션 down은 모양만 되돌리고 데이터는 되돌리지 않는다는 [30장 30.3.9](ch30-db-layer-migration.md) |
| **"할 일이 없음"과 "고장"을 가른다** | 맡을 맵이 0개인 NPCServer가 `Faulted`로 readiness를 막았다(6절) | [17장](../part4-field/ch17-npc.md)(환경변수로 맡을 맵을 줄일 수 없다), [31장 31.10](ch31-scale-out.md)(등록은 live만 뜻한다), [33장 33.11.1](ch33-deploy-shutdown-backup.md)(빈 DB 파일로도 ready) |
| **최적화는 이득을 먼저 재고, 못 재면 안 한다** | `ArrayPool` 사연과 후일담(8절) | [16장](../part4-field/ch16-aoi.md)의 전송량 비교, [35장 35.3.10](ch35-testing.md)의 부하 숫자는 조건과 함께 읽는다는 원칙 |
| **측정 도구가 재는 것을 안다** | psql 기동 시간 190ms를 복제 지연으로 읽었다(11절) | 같은 복제 지연이 문서 0.38ms, 30장 0.54ms, 31장 0.44ms로 다르게 나왔다(36.7절) |

---

## 36.4 남은 일 지도

36.3절이 "왜 생기는가"의 지도라면 이 절은 "무엇이 고쳐졌고 무엇이 남았는가"의 지도다. 앞 장들의 "약점" 절을 모아 중복을 접고, 영역 일곱 개와 심각도 셋에 놓았다. 모두 62건이다. 이 집계는 `b0c0135`에서 처음 읽은 상태 기준이고, 그 뒤 저장소가 62건 전부에 손을 댔다. 완전히 고쳐진 것이 47건, 일부만 고쳐진 것이 15건이고 손대지 않은 채 열려 있는 것은 없다. 고쳐진 항목은 표에서 **고쳐짐**으로, 일부만 고쳐진 것은 **일부 고쳐짐**으로 표시했고 남은 한계를 함께 적었다. "고쳐짐" 뒤에 붙은 "한계로 남긴 것"은 설계상 받아들인 한계이고 열린 결함이 아니다.

### 36.4.1 분류 기준

**영역**은 일곱이다. 보안, 일관성·복원력(돈·상태가 어긋나거나 한 번의 실패가 번지는 것), 운영(배포·종료·백업), 관측(로그·지표·알림), 테스트, 데이터 검증(기획 자료), 클라이언트-서버 일치.

**심각도**는 영향으로 정한다. 이 저장소가 아니라 이 책의 판단이다.

| 심각도 | 기준 |
| --- | --- |
| 높음 | 돈·진행 데이터를 잃는다, 서버나 연결 전체가 멈춘다, 권한이 넓어진다, 정상 사용자가 영구히 막힌다 |
| 중간 | 일부 기능이 오동작하거나 복구 가능한 손상이 생긴다. 우회로가 있다 |
| 낮음 | 표시·문서·드문 조건 |

**확인 수준**은 36.1.3절의 세 가지다. 재현 41건, 코드 확인 16건, 도출 5건이다. 높음은 21건, 중간은 37건, 낮음은 4건이다. 높음 가운데 상당수가 **재현**이라는 점이 이 지도의 무게다. 책이 추측으로 겁을 준 것이 아니라, 대부분 실제로 돌려 본 것이다.

**그 뒤 고쳐진 것.** 집계 시점의 62건 가운데 **47건이 완전히 고쳐졌고**(높음 16, 중간 27, 낮음 4), **15건이 일부만 고쳐졌으며**(높음 5, 중간 10), 손대지 않은 채 열려 있는 것은 없다. 높음 21건 가운데 일부만 고쳐진 다섯은 S3(Redis 값 서명: 서명하지 않는 Redis 값이 남음), C5(처치 보상 재시도: 프로세스가 죽으면 사라짐), C8(Redis 정지: 실제 정지 재현 미확인), T2·T3(회귀 시험이 일부만 추가됨)이다. 중간의 열 건은 S4·S5·S7(보안), C9, O6·O8(운영), M5·M6(관측), D6, X2이고, 각각 무엇이 남았는지는 아래 표에 있다. 이 집계는 작업 문서의 체크박스(`[x]` 완료, `[~]` 부분, `[ ]` 열림)를 다시 센 것이다. 높음에서 처음부터 고쳐진 채 시작한 것은 C1·C7·D1·X1·S2이고, 중간은 C11·D8이다.

![남은 일 지도: 일곱 영역 × 심각도 세 칸, 약점 번호를 확인 수준에 따라 다른 모양으로 표시](../images/ch36-remaining-map.svg)

금색 테두리(아래 표에서는 번호 옆의 ★)는 **여러 장이 따로 확인한** 항목이다(36.4.3절). 그림의 번호 칸 모서리에는 처리 상태가 표시돼 있다(초록 체크 = 고쳐짐, 반쪽 원 = 일부 고쳐짐, 표시 없음 = 열림). 칸의 색과 모양은 집계 시점의 심각도와 확인 수준 그대로다. 번호 `C1`은 아래 영역별 표의 같은 번호다. 표는 심각도 순으로 정렬했다.

### 36.4.2 영역별 표

각 표의 마지막 칸은 근거가 있는 장과 절이다. 약점의 상세와 고치는 방향은 그 절에 있다. 보안 항목은 **무엇이 비어 있는지와 어느 방향으로 막아야 하는지**만 적었다. 약점 칸의 **고쳐짐**은 `b0c0135` 뒤에 저장소가 고친 것이고, 뒤에 남은 한계를 적었다.

#### 보안

| 번호 | 심각도 | 확인 | 약점 | 근거 |
| --- | --- | --- | --- | --- |
| **S1** | 높음 | 재현 | **고쳐짐.** 로그인 토큰을 Redis에 평문으로 두던 것을 SHA-256 해시로 바꿨고, `POST /Logout`(세션·세대 키 삭제)과 설정 수명(`Login:TokenLifetimeMinutes`, 기본 1440, 5~10080)을 더했다. 한계로 남긴 것: 만료는 수명 고정이고 슬라이딩 갱신이 없으며, 로그아웃해도 이미 접속한 세션은 끊기지 않는다 | [34장 34.3.4](ch34-security-cheat.md) |
| **S2** | 높음 | 도출 | **고쳐짐.** 배포 매니페스트가 모든 프로세스에 모든 키를 주던 것을 서비스별 `Environment`로 나눴고 종료(ops) 키도 서비스마다 다르다. Gateway 한 대가 뚫려도 DBWorker의 운영 경로를 못 연다. 남은 것: DBWorker가 ops 역할에 모든 경로를 여는 코드는 그대로다(그 키가 DBWorker 전용이 됐을 뿐) | [34장 34.4.8](ch34-security-cheat.md) |
| **S3** | 높음 | 코드 | **고쳐짐(일부).** 입장 티켓, 운영 Pub/Sub 명령, 채팅·파티 방송에 HMAC-SHA256 서명을 붙였고, 이제 `MessageSigner`가 키 꾸러미(`"새키,옛키"`)로 겹침 회전을 하며 방송은 발행 시각·nonce로 재생을 거절한다(60초 창, 본 번호는 프로세스 메모리). 남은 것: 서명하지 않는 Redis 값(로그인 토큰 해시 항목, 계정 lease, 파티 상태, 점검 키, 인계 기록 - 경합하는 상태 값이라 서명이 맞지 않고 Redis ACL·네트워크 격리가 답이다), 대칭 키, 재시작 직후의 재생 창 | [34장 34.4.9](ch34-security-cheat.md), [34장 34.11](ch34-security-cheat.md) |
| **S4** | 중간 | 코드 | **고쳐짐(일부).** `LoginTls`·`InternalTls`·`ClientLink`는 인증서가 없으면 `Security:AllowPlaintext=true`를 명시하지 않는 한 기동을 거부한다(조용히 평문으로 뜨지 않는다). 남은 것: 서버 간 HTTP와 DB 연결의 TLS는 없거나 강제하지 않는다(DB 연결 설정은 운영 작업 몫이라 손대지 않았다) | [34장 34.4.1](ch34-security-cheat.md), [30장 30.5.2](ch30-db-layer-migration.md) |
| **S5** | 중간 | 재현 | **고쳐짐(대부분).** 사람별 운영 키(`Ops:ActorKeys:{이름}`)로 행위자를 키 주인에 묶고, 감사 로그가 401(`auth-denied`)·조회·검증 거절을 남기며, 쓰기 실패는 응답을 `AuditFailed`로 바꾸고, 제재 기간을 빠뜨리면 거절한다. 남은 것: 공용 키(`Ops:ApiKey`)가 열려 있으면 자기 신고이고, 감사는 명령 뒤에 쓴다(write-ahead 아님) | [33장 33.11.1](ch33-deploy-shutdown-backup.md), [34장 34.9](ch34-security-cheat.md) |
| **S6** | 중간 | 재현 | **고쳐짐.** 없는 이메일도 더미 솔트로 PBKDF2를 한 번 돌리고 8을 돌려줘 로그인 응답에서 코드·계산 비용으로는 구분되지 않는다(수정 뒤 응답 시간을 재지는 않았다). 한계로 남긴 것: 계정 생성이 중복 이메일을 알려 준다 | [34장 34.3.3](ch34-security-cheat.md) |
| **S7** | 중간 | 재현 | **고쳐짐(일부).** `ClientAddressGuard`가 주소당 동시 연결(기본 20)과 분당 손교환(기본 60)을 제한한다. 남은 것: 프로세스 안의 값이라 Gateway 대수만큼 실효 한도가 늘고 NAT·프록시 뒤는 한 주소로 보인다 | [34장 34.6.4](ch34-security-cheat.md) |
| **S8** | 중간 | 코드 | **고쳐짐.** 이메일과 재개 토큰은 로그에 `LogMask.Fingerprint` 지문으로만 남고, 재개 토큰은 인계 Redis 키에 SHA-256 해시로 들어간다. 틀린 비밀번호는 Warning으로 낮췄다 | [34장 34.3.6](ch34-security-cheat.md), [34장 34.10.1](ch34-security-cheat.md) |
| **S9** | 낮음 | 도출 | **고쳐짐.** OWASP Password Storage Cheat Sheet를 직접 대조해 PBKDF2-HMAC-SHA256 권고가 600,000회임을 확인하고, 반복 횟수를 600,000(`HashVersion` 3)으로 올렸다. 행의 `HashParams`로 옛 행(210,000회)을 확인하고 로그인 때 새 정책으로 다시 저장한다. 주석·문서를 맞췄다 | [7장 7.5](../part3-entry/ch07-login-account.md), [34장 34.12](ch34-security-cheat.md) |

보안 표에서 두 가지를 짚어 둔다. 첫째, S2·S3의 뿌리는 같았다. **신뢰 경계가 프로세스가 아니라 환경변수와 Redis 접근 권한에 걸려 있었다.** 서버 간 키를 쌍별로 나눈 것(`production-gap` 1.2절)은 맞는 설계인데, 배포 매니페스트가 모든 프로세스에 모든 키를 복사하면 그 설계의 효과가 사라졌다. 코드가 아니라 **배포 구성**이 신뢰 경계를 무너뜨린 예다. 저장소는 매니페스트를 서비스별로 나누고 Redis에 올라가는 값에 서명을 붙이는 것으로 두 곳을 고쳤다(둘 다 34장). 둘째, S6·S7처럼 응답 코드·시간·접속 수의 **관측 가능한 차이**는 개별로는 작지만 방어를 설계할 때 "무엇이 외부에서 보이는가"를 목록으로 만드는 습관이 필요하다는 신호다.

#### 일관성·복원력

| 번호 | 심각도 | 확인 | 약점 | 근거 |
| --- | --- | --- | --- | --- |
| **C1** ★ | 높음 | 재현 | **고쳐짐.** PostgreSQL에서 퀘스트 완료가 전부 실패하던 것(식별자 목록에 LevelExp·NeedExp 누락, SQLite·MySQL은 따옴표 없이도 돌아 드러나지 않음). 두 이름을 목록에 더해 세 엔진 계약 검사가 통과한다. 목록을 손으로 맞추는 구조는 그대로다 | [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md), [30장 30.5.2](ch30-db-layer-migration.md), [35장 35.3.8](ch35-testing.md) |
| **C2** | 높음 | 재현 | **고쳐짐.** 정산이 끝나면(성공·실패·결과 불명) 두 사람의 골드와 가방을 DB에서 다시 읽어 맞춘다. (고치기 전: 거래 정산이 실패해도 Field의 골드가 바뀌었다 — Field는 alice 900/bob 600, DB는 1000/500) | [22장 22.4.9](../part5-content/ch22-quest-trade-party-chat.md) |
| **C3** | 높음 | 재현 | **고쳐짐.** 정산이 두 캐릭터를 오름차순 `FOR UPDATE`로 잠그며 주인·epoch·시한을 확인하고, `commandId`는 거래 세션마다 하나(`TradeId`)라 Field가 같은 번호로 재전송한다. MySQL 계약 검사에서 교착 없이 통과했고 PostgreSQL은 이 환경에서 돌리지 못했다. (고치기 전: 거래 정산이 주인·epoch·시한을 보지 않고, 같은 두 캐릭터의 두 정산이 겹치면 매번 충돌한다(MySQL 교착 15/15, PostgreSQL 직렬화 실패 15/15, 재시도로 흡수되고 정합성은 지켜짐). commandId를 호출마다 새로 만드는 점은 도출) | [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md), [29장 29.9.3](../part6-concurrency/ch29-concurrency-bugs.md) |
| **C4** | 높음 | 재현 | **고쳐짐.** 결과를 모르는 저장을 같은 RequestId·같은 내용으로 다음 저장 앞에 먼저 다시 보낸다(단위 테스트 `FieldRuntimeSaveReplayTests`). (고치기 전: 저장 응답이 유실된 뒤 새 RequestId로 다시 저장하면 영구 VersionConflict가 된다 — 가짜 DB 실험) | [18장 18.5.7](../part4-field/ch18-transition-leave-save.md), [27장 27.5.3](../part6-concurrency/ch27-single-writer-lease-epoch.md) |
| **C5** | 높음 | 재현 | **고쳐짐(부분).** 결과를 모르는 실패는 같은 RequestId로 약 1분 재시도하고 끝내 못 넣으면 요청 내용을 오류 로그와 `field.reward.lost`로 남긴다. 남은 것: 보관이 Field 메모리뿐(outbox 없음), Field 보상 재시도 경로의 단위 테스트 없음. (고치기 전: 처치 보상 요청이 실패하면 재시도·보관 없이 사라지고, 재시도 3회 한도가 경합에서 보상을 소실시켰다) | [19장 19.6.3](../part5-content/ch19-combat-growth.md), [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md) |
| **C6** | 높음 | 재현 | **고쳐짐.** Field가 DBWorker에 닿지 못해 만드는 상점·우편·거래 실패는 `EconomyResult.Unavailable`로 나가고, TestClient는 확정 결과가 아닌 번호를 끝난 실패로 보지 않고 같은 CommandId로 재확인한다. (고치기 전: 상점 응답 번호를 클라이언트가 다르게 읽어, 응답 유실 때 새 CommandId로 이중 구매가 가능했다) | [21장 21.5.1](../part5-content/ch21-items-shop.md) |
| **C7** ★ | 높음 | 재현 | **고쳐짐.** 링크 송신 루프에 catch가 없어, 명령 큐 포화 한 번의 예외로 링크 송신이 침묵하던 것(예외까지 재현, 이후 연쇄는 도출). 이제 경고 로그를 남기고 링크를 닫아 Gateway가 다시 붙게 한다. 남은 것: 송신 쪽 깊이·거절 지표(M3) | [24장 24.5.3](../part6-concurrency/ch24-thread-model.md), [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md) |
| **C8** | 높음 | 재현 | **일부 고쳐짐.** 서비스 등록소의 Redis 시간 초과(`TimeoutException`)를 잡고, 백그라운드 서비스가 죽으면 종료 코드 3으로 끝나게 했다. 남은 것: 실제 Redis 정지(`CLIENT PAUSE`)를 재현해 종료 코드 3을 확인하지는 못했고, Gateway의 `catch (RedisException)`(25장 W6)은 그대로다. 고치기 전의 서술: Redis가 5초 넘게 멈추면 Field·DBWorker·NPCServer가 모두 내려가고, 종료 코드는 0이다 | [25장 25.7.3](../part6-concurrency/ch25-async-task-cancel.md) |
| **C9** | 중간 | 재현 | **고쳐짐(부분).** 보상·거래 정산에 `FOR UPDATE`를 더했고(장비·버리기는 조건부 UPDATE), DBWorker가 시작할 때 쓰기 격리 수준을 DB에 물어 Serializable이 아니면 시작을 거부한다. 남은 것: 격리 수준을 낮춘 동시 실험이 검증에 없다. (고치기 전: 보상·거래·장비가 Serializable 격리 하나에 기대고, 낮추면 조용히 깨지는데 지키는 장치가 없었다) | [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md) |
| **C10** | 중간 | 재현 | **고쳐짐.** game 마이그레이션 0011이 세 엔진에 `CHECK (Gold >= 0)`을 건다(SQLite는 트리거). 가산은 `GoldMath.TryAdd`가 넘침을 거절한다. PostgreSQL 마이그레이션은 이 환경에서 못 돌렸다. (고치기 전: 세 DB 모두 음수를 받고 가산 오버플로 검사가 없었다) | [21장 21.4.7](../part5-content/ch21-items-shop.md), [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md) |
| **C11** ★ | 중간 | 재현 | **고쳐짐.** 파티 Join이 읽고 고쳐 통째로 써서 동시 수락의 한쪽이 사라지던 것. 이제 읽은 원문이 그대로일 때만 쓰는 Lua(비교 후 쓰기)이고 어긋나면 최대 5회 다시 한다 | [9장 9.5](../part3-entry/ch09-redis-ticket.md), [22장 22.5.5](../part5-content/ch22-quest-trade-party-chat.md), [29장 29.3.3](../part6-concurrency/ch29-concurrency-bugs.md) |
| **C12** | 중간 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). 접속·해제 이벤트 순서가 보장되지 않아 닫힌 세션이 레지스트리에 남는다(유령 세션) | [24장 24.5.1](../part6-concurrency/ch24-thread-model.md) |
| **C13** | 중간 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). RecordKill이 루프 밖에서 Queue를 건드려 동시 호출에서 컬렉션이 깨진다 | [13장 13.5.4.2](../part4-field/ch13-player-world-model.md), [24장 24.4.4](../part6-concurrency/ch24-thread-model.md) |
| **C14** | 중간 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). 도착 Field가 없는 포털을 밟으면 캐릭터가 포털 위에서 Transferring으로 얼어붙는다 | [18장 18.5.9](../part4-field/ch18-transition-leave-save.md) |
| **C15** | 중간 | 도출 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). RunTick에 try/catch가 없어 틱 본문 예외 한 번에 저장·반납 없이 종료 시한에 걸린다 | [12장 12.5](../part4-field/ch12-tick-loop.md), [24장 24.5.5](../part6-concurrency/ch24-thread-model.md) |

이 표에서 눈에 띄는 것은 **돈과 직결된 항목이 거래·보상·상점에 몰려 있다**는 점이다(C2~C6). 앞 장들이 이 저장소의 방어를 높이 평가한 곳(영수증, 낙관적 동시성, 한 문장 조건부 `UPDATE`)과 바로 이웃해 있다. 방어는 "한 번의 DB 요청"을 단위로 정확하고, 약점은 그 요청을 **부르는 쪽의 조립**(응답 유실 뒤의 재시도, 실패 뒤의 메모리 갱신, 새 키 생성)에 있다.

#### 운영

| 번호 | 심각도 | 확인 | 약점 | 근거 |
| --- | --- | --- | --- | --- |
| **O1** ★ | 높음 | 재현 | **고쳐짐.** 종료 스크립트가 요청은 순위대로 보내고 대기는 한꺼번에 해서 접속자의 마지막 저장이 실패하는데도 성공으로 보고하던 것. 이제 프로세스 하나에 종료를 요청하고 끝나길 기다린 뒤 다음으로 간다. **그 뒤 고쳐짐:** 마무리 실패·시한 초과 시 서버가 종료 코드 2로 끝나고 스크립트가 그 코드를 읽는다. 한계로 남긴 것: 몇 명이 실패했는지는 로그로만 알고 Gateway의 부분 실패는 세지 않는다 | [18장 18.5](../part4-field/ch18-transition-leave-save.md), [25장 25.7.3](../part6-concurrency/ch25-async-task-cancel.md), [33장 33.11.1](ch33-deploy-shutdown-backup.md) |
| **O2** | 중간 | 재현 | **고쳐짐.** drain 중 liveness·readiness가 응답하지 않아 오케스트레이터가 마무리 중인 프로세스를 죽일 수 있던 것(Field 실행 확인, 나머지는 도출)을, drain을 `StoppingAsync`로 옮겨 웹 서버가 열린 채 돌게 고쳤다(임시 서버 실행: liveness 200·readiness 503, 순서는 `ServiceDrainOrderTests`) | [25장 25.7.3](../part6-concurrency/ch25-async-task-cancel.md), [33장 33.11.1](ch33-deploy-shutdown-backup.md) |
| **O3** | 중간 | 재현 | **고쳐짐.** publish가 출력 폴더를 지워 롤백용 산출물이 없고 돌고 있는 배포 위에서는 폴더가 반쯤 지워지던 것을, staging에 만들고 다 된 뒤 바꿔 끼우며 이전 산출물을 `.prev-<시각>`으로 남기고(최근 3개) 돌고 있는 배포가 있으면 빌드 전에 거부하게 고쳤다 | [33장 33.3.1](ch33-deploy-shutdown-backup.md), [33장 33.11.1](ch33-deploy-shutdown-backup.md) |
| **O4** | 중간 | 코드 | **고쳐짐.** deployment.json이 DB 종류·내부 링크 TLS·광고 주소를 주입하지 않아 SQLite·평문·127.0.0.1 기본값으로 뜨던 것을 모두 주입하게 하고, `Start-Deployment.ps1`이 서비스별 필수 키와 대조하는 린트를 한다 | [33장 33.11.1](ch33-deploy-shutdown-backup.md) |
| **O5** | 중간 | 재현 | **고쳐짐.** PID 기록이 무관한 프로세스를 가리켜도 `-Force`가 죽이던 것을, 기록에 실행 파일·DLL 경로를 남기고 둘 다 맞을 때만 다루게 고쳤다(`ping.exe` 시뮬레이션으로 확인) | [33장 33.11.1](ch33-deploy-shutdown-backup.md) |
| **O6** | 중간 | 재현 | **고쳐짐(일부).** 해시(manifest의 SHA-256)·암호화·원격 복사·보관 개수·주기 등록(`Register-BackupTask.ps1`)·복구 전 현재 상태 보관·서비스 정지 확인을 더했고, 복구 훈련은 전 DB 손상과 모든 표의 내용 지문 대조, 변조 백업 거부 확인으로 강화했다. 남은 것: 백업은 여전히 전체뿐이고(증분·로그 보관 없음), MySQL·PostgreSQL 경로는 실행하지 못했다 | [33장 33.11.1](ch33-deploy-shutdown-backup.md) |
| **O7** | 중간 | 재현 | **고쳐짐.** MySQL은 마이그레이션을 문장 단위로 실행하고 진행을 `SchemaMigrationStep`에 기록해 고쳐서 다시 돌리면 이어서 진행하고, 연결 3초·문장 10초·풀 64를 기본값으로 정했다. MySQL 서버로는 실행하지 못했고 같은 경로를 SQLite에서 시험했다 | [30장 30.4.1](ch30-db-layer-migration.md), [30장 30.5.2](ch30-db-layer-migration.md) |
| **O8** | 중간 | 재현 | **고쳐짐(일부).** 점검 상태의 원본을 Account DB(`MaintenanceState`)에 두고 Redis를 사본으로 쓰게 고쳐 Redis를 재시작해도 풀리지 않는다(Redis가 없어 실행 검증은 못 했다). 남은 것: 게임 Redis는 한 대이고, 증설의 실행은 오케스트레이터 몫이다 | [33장 33.5.1](ch33-deploy-shutdown-backup.md), [31장 31.10](ch31-scale-out.md) |
| **O9** | 중간 | 도출 | **고쳐짐.** Gateway가 drain 중 로그인·재개 요청에 `ServerShuttingDown`으로 답하고, 서비스 등록이 readiness를 따르게 고쳤다(`ServiceHeartbeat`). 실행 검증과 Gateway 단위 시험은 만들지 못했다 | [25장 25.7.3](../part6-concurrency/ch25-async-task-cancel.md), [31장 31.10](ch31-scale-out.md) |

#### 관측

| 번호 | 심각도 | 확인 | 약점 | 근거 |
| --- | --- | --- | --- | --- |
| **M1** ★ | 높음 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). 게임 로그 큐가 넘쳐도 버린 수를 세지 못한다(dropped가 오르지 않는다) | [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md), [32장 32.6.3](ch32-observability.md) |
| **M2** | 중간 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). 큐 깊이 게이지가 루프가 갱신하는 값이라 루프가 멈추면 낡는다(큐 8,192건에 게이지 0) | [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md) |
| **M3** | 중간 | 코드 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). RedisProcessor·FieldAdmissionProcessor·링크 송신 잠금에는 깊이·거절 지표가 없다 | [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md), [32장 32.6.3](ch32-observability.md) |
| **M4** | 중간 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). readiness가 얕다: DBWorker의 DB가 깨져도 Field는 ready 200이고, 표가 없는 빈 DB 파일로도 서버 4개가 ready다 | [32장 32.4](ch32-observability.md), [33장 33.11.1](ch33-deploy-shutdown-backup.md) |
| **M5** | 중간 | 코드 | **일부 고쳐짐.** 알림 규칙 25개(`tools/observability/alerts.yml`)와 대시보드 둘(`gateway.json`, `dbworker-gamelog.json`)을 파일로 만들었고 배경 루프의 상관 ID를 이었다. 남은 것: 실제 Prometheus에 올려 보지는 못했고, TCP 링크 구간의 상관 ID는 프로토콜 변경이 필요해 그대로다. 고치기 전의 서술: 알림 규칙이 없고 대시보드가 1개이며, 배경 루프·TCP 링크 구간에서 상관 ID가 끊긴다 | [32장 32.6.3](ch32-observability.md) |
| **M6** | 중간 | 도출 | **일부 고쳐짐.** INSERT에 실패한 배치를 비우지 않고 다음 주기에 다시 보내며(세 번째 실패에서만 버리고 센다) 열 크기를 넘는 값은 잘라서 한 줄이 배치를 깨지 못하게 했다. 남은 것: 커밋과 `Enqueue` 사이 크래시의 줄 소실과 강제 종료 때 `logout`이 없는 것은 outbox 설계가 필요해 그대로다. 고치기 전의 서술: 게임 로그 정확성: 커밋과 Enqueue 사이 크래시의 줄 소실, 강제 종료 시 logout 없음, 배치 실패 시 200줄 폐기 | [32장 32.6.3](ch32-observability.md) |
| **M7** | 낮음 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). 로그 폭주(DB 장애 시 오류 한 건에 스택 13줄, 거절마다 경고 한 줄)와 로그 언어 혼재 | [32장 32.4.5](ch32-observability.md), [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md) |

#### 테스트

| 번호 | 심각도 | 확인 | 약점 | 근거 |
| --- | --- | --- | --- | --- |
| **T1** ★ | 높음 | 재현 | **고쳐짐.** PostgreSQL 계약 검사를 정기적으로 돌리는 장치가 없어, 실패하는 채로 방치되던 것(CI 없음은 의도적). 실패한 이유(C1)는 고쳐져 세 엔진이 통과하고, 다음 실패가 방치되지 않게 하는 장치는 T1로 더했다(예약 작업 + 릴리스 전 게이트, 알림 없음) | [28장 28.7.3](../part6-concurrency/ch28-transaction-idempotency.md), [30장 30.5.2](ch30-db-layer-migration.md), [35장 35.7](ch35-testing.md) |
| **T2** | 높음 | 코드 | **일부 고쳐짐(T2).** 최근 결함 수정 5건 중 4건에 회귀 시험이 없던 것 중 거래 중복 정산 가드에 시험을 더했다(`TradeSettlementTests`, 가드를 지우면 빨개짐). 전이 중 갱신 경쟁과 갱신 오류 격리·타이머 재진입은 `FieldAdmissionProcessor`의 private 갱신 경로가 Redis 저장소·HTTP·연결 관리자에 직접 묶여 있어 주입 지점을 먼저 만들어야 해서 못 했고, HTTP 스레드의 월드 수정은 경로가 지워져 시험할 대상이 없다 | [29장 29.4.5](../part6-concurrency/ch29-concurrency-bugs.md) |
| **T3** | 높음 | 재현 | **일부 고쳐짐.** 거래 중복 정산(`TradeSettlementTests`)과 마이그레이션 체크섬(`MigrationRunnerStepTests` 2건)은 시험을 더했다. 두 이동 한도를 묶는 시험은 `SessionRateLimiterTests`에 있다(X1). 접속 해제 순서(`ClientConnectionRegistry`)는 C12 수정(묘비)이 먼저라 못 했다 - 지금 시험을 넣으면 빨갛다 | [35장 35.7](ch35-testing.md), [35장 35.8.2](ch35-testing.md) |
| **T4** | 중간 | 코드 | **고쳐짐.** 가짜 FakeDbWorkerHandler가 epoch를 늘 1로 답하고 시한을 보지 않아 진짜보다 관대하던 것을 진짜처럼 다루게 했다(캐릭터별 상태, acquire마다 epoch 증가, 저장·반납의 owner·epoch 대조, 저장의 시한 대조) | [35장 35.8.2](ch35-testing.md) |
| **T5** | 중간 | 재현 | **고쳐짐.** 변이 실험에서 RecordInput 호출 제거와 OwnerEpoch 조건 제거가 시험을 통과하던 것을 막았다. `PlayerInputTests`의 배선 시험과 DB 계약 검사의 같은 owner 재acquire 뒤 낡은 epoch 저장 검사를 더했고, 두 변이를 실제로 넣어 빨개지는 것을 확인한 뒤 되돌렸다 | [35장 35.8.2](ch35-testing.md) |
| **T6** | 중간 | 코드 | **고쳐짐.** SharedObservability·drain·취소 분기를 쓰는 시험이 0개이고 구현 검사가 통과 건수를 세지 않던 것에 `ServiceDrainFailureTests`(시한에 잘린 drain, 저장 실패 표시, 백그라운드 실패 종료 코드)를 더하고 구현 검사가 단계·단언 수를 세게 했다. `ServiceDrainOrderTests`는 `BackgroundFailureExitCodeService`가 자기 자신을 포함한 `IEnumerable<IHostedService>`를 받아 순환 의존으로 실패하던 **실제 기동 결함**을 드러내 고쳤다 | [35장 35.8.2](ch35-testing.md), [25장 25.7.3](../part6-concurrency/ch25-async-task-cancel.md) |
| **T7** | 중간 | 코드 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). ForwardAllowlistTests가 ChannelChangeResponse의 누락을 정답으로 고정한다 | [35장 35.8.2](ch35-testing.md), [18장 18.7.2](../part4-field/ch18-transition-leave-save.md) |

#### 데이터 검증

| 번호 | 심각도 | 확인 | 약점 | 근거 |
| --- | --- | --- | --- | --- |
| **D1** | 높음 | 재현 | **고쳐짐.** skill.csv의 Kind=300이 검증·import를 통과해 스킬 10개가 전부 로드에 실패하고 퀘스트 완료도 Unavailable이 되던 것. 이제 `Validate`가 `Kind` 0~2 밖을 거절한다 | [23장 23.4.4](../part5-content/ch23-data-pipeline.md) |
| **D2** | 높음 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). class_stat.csv의 ClassCode=300이 전투 표 4개의 로드를 통째로 실패시킨다(Enabled=0 재import로 복구) | [23장 23.4.4](../part5-content/ch23-data-pipeline.md) |
| **D3** | 높음 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). 표 로딩 3회 실패 뒤 기본값으로 조용히 동작한다(골렘 체력 30·보상 0). 재시도·지표·readiness가 없다 | [19장 19.6.3](../part5-content/ch19-combat-growth.md), [23장 23.4.4](../part5-content/ch23-data-pipeline.md) |
| **D4** | 높음 | 재현 | **고쳐짐.** MoveSpeed·BuffValue에 상한이 없어 걸음이 64px을 넘으면 벽을 통과하던 것. 이제 스킬 버프는 `SkillBuffLimits`(이동 속도 100%, 방어 100%, 공격력 300%)를 표 검증과 `PlayerState.ApplyBuff`의 clamp가 함께 지킨다. 한계로 남긴 것: 클래스 기본 이동 속도(`class_stat.csv`)와 NPC 속도는 범위를 검사하지 않는다 | [14장 14.4.9](../part4-field/ch14-map-movement.md), [14장 14.6.1](../part4-field/ch14-map-movement.md), [20장 20.4.6](../part5-content/ch20-skills-buffs.md) |
| **D5** | 중간 | 코드 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). 보스 드롭이 9개 이상이면 보상 전체가 거절된다(경험치·골드 포함) | [19장 19.5.1](../part5-content/ch19-combat-growth.md), [19장 19.6.3](../part5-content/ch19-combat-growth.md) |
| **D6** | 중간 | 재현 | **일부 고쳐짐.** CSV에서 없어진 `NpcDrop` 줄은 DB에서 지우고 `NpcSpawn`은 `Enabled=0`으로 끄며, 반영은 Master와 모든 월드를 한 번에 커밋하고, 복합 키 중복(`class_stat`·`npc_drop`)과 UTF-8이 아닌 파일은 거절한다. 남은 것: 다른 표가 참조하는 표(`Item`·`NpcType`·`ClassStat` 등)의 삭제는 전파하지 않는 정책이고, 커밋 단계 자체의 실패는 틈으로 남는다. 고치기 전의 서술: 삭제가 DB에 전파되지 않고, 월드 반영이 원자적이지 않고, 복합 키 중복을 뒤 줄이 조용히 덮고, 인코딩 검증이 없다 | [23장 23.4.4](../part5-content/ch23-data-pipeline.md) |
| **D7** | 중간 | 코드 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). Spawn·포털 도착 좌표가 걸을 수 있는 칸인지 로드 시점에 검사하지 않는다 | [14장 14.6.3](../part4-field/ch14-map-movement.md) |
| **D8** | 중간 | 재현 | **고쳐짐.** 스킬 표는 SkillId 중복만 검사해 음수 쿨다운·Kind=9·Target=7 같은 행이 통과하던 것. 이제 `Kind` 0~2, `Target` 0~1, `BuffKind` 0~3, 음수 금지, 피해 스킬의 적 대상·사거리, 버프 스킬의 `BuffKind`·지속을 검사한다 | [20장 20.4.7](../part5-content/ch20-skills-buffs.md) |
| **D9** | 낮음 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). 검증 오류 메시지의 질: 헤더 오타 하나가 연쇄 오류 15건을 내고, 줄 번호가 0이거나 없다 | [23장 23.4.4](../part5-content/ch23-data-pipeline.md) |

#### 클라이언트-서버 일치

| 번호 | 심각도 | 확인 | 약점 | 근거 |
| --- | --- | --- | --- | --- |
| **X1** ★ | 높음 | 재현 | **고쳐짐.** Gateway 이동 한도(초당 40)와 Field 입력 창(30)이 어긋나, 정상 입력도 MovementBlocked로 영구 차단되던 것. 이제 둘 다 30이고 시험이 지킨다. 남은 것: `MovementBlocked`를 풀거나 알리는 경로는 없다 | [13장 13.9.1](../part4-field/ch13-player-world-model.md), [26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md), [34장 34.12](ch34-security-cheat.md), [35장 35.8.2](ch35-testing.md) |
| **X2** | 중간 | 코드 | **일부 고쳐짐.** 서버가 실제 이동 속도를 `EntityDelta.SelfMoveSpeed`로 본인에게 알려 클라이언트가 예측에 쓰고(240은 첫 delta 전 초기값), 대기 입력이 40개를 넘으면 서버 위치로 맞춘다. 남은 것: 서버가 거절 사유를 담아 보내는 별도 패킷은 없고 클라이언트는 ack 정체로만 감지한다. 고치기 전의 서술: 클라이언트 속도 상수 240이 서버의 클래스별 속도·버프와 다르고, 서버가 입력을 거절해도 클라이언트는 모른다 | [15장 15.6](../part4-field/ch15-client-prediction.md) |
| **X3** | 중간 | 코드 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). ChannelChangeResponse(Busy 등)가 Gateway 전달 허용 목록에 없어 버려진다 | [18장 18.7.2](../part4-field/ch18-transition-leave-save.md), [35장 35.8.2](ch35-testing.md) |
| **X4** | 중간 | 코드 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). 시야 Publish가 "보냈다"는 기억을 큐에 넣기 전에 갱신해, 유실되면 재동기화 경로가 없다 | [16장 16.6.1](../part4-field/ch16-aoi.md), [16장 16.7](../part4-field/ch16-aoi.md) |
| **X5** | 중간 | 코드 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). MapDataVersion 불일치를 로그 없이 링크를 닫고, 클라이언트도 조용히 무시한다 | [14장 14.5.2](../part4-field/ch14-map-movement.md), [23장 23.4.4](../part5-content/ch23-data-pipeline.md) |
| **X6** | 낮음 | 재현 | **고쳐짐.** 아래는 고치기 전의 서술이다(고친 방법은 근거 장). 부하 봇이 포털을 몰라 --spread 900에서 8명 중 1명이 맵 3으로 넘어가 기준선의 "전원 같은 맵" 조건이 흔들린다 | [35장 35.8.2](ch35-testing.md) |

### 36.4.3 여러 장이 따로 확인한 결함 여섯 가지

7~35장은 장마다 자기 실험을 새로 했다. 앞 장의 결과를 받아 쓴 곳도 있지만, 대부분의 장은 자기 주제를 직접 돌려 보았다. 그런데도 같은 결함이 여러 장에서 **각자의 실험으로** 다시 나타났다. 서로 다른 조건에서 같은 결론이 나왔다는 사실이 확신의 근거다. 아래 그림이 여섯 가지를 모은 것이다. 그림은 **고치기 전** 상태를 기준으로 했다.

그 뒤 저장소는 여섯 가운데 **여섯을 모두 고쳤다**(PostgreSQL 퀘스트 완료, 배포 종료 저장 실패, 이동 한도, 게임 로그 소실, 링크 송신 루프, 파티 `Join`). 게임 로그는 가득 찬 큐가 버린 줄을 세게 됐고(M1) 일시 오류의 배치 폐기를 막았지만, 커밋과 `Enqueue` 사이에 프로세스가 죽을 때의 줄 소실은 outbox 설계가 필요해 남았다(M6). 아래 항목은 "당시"와 "고친 뒤"를 나누어 쓴다. 증거의 가치는 고쳐진 뒤에도 그대로다. 서로 다른 장이 따로 본 결함이 실제로 고칠 가치가 있는 결함이었음을 이 수정이 확인해 준다.

![여러 장에서 따로 확인된 결함 여섯 가지: PostgreSQL 퀘스트 완료, 배포 종료 저장 실패, 이동 한도 40 대 30, 게임 로그 소실, 링크 송신 루프, 파티 Join](../images/ch36-repro-evidence.svg)

각 장의 조건(DB 종류, 환경, 복사본인지)이 다르므로 **숫자를 서로 비교하지 않는다.** 같은 결론이 나왔다는 사실만 쓴다. 40↔30과 게임 로그는 36.3절에서 이미 보았으므로 나머지 넷을 본다. (40↔30의 수정은 36.3.6절에 있다.)

#### ① PostgreSQL에서 퀘스트 완료가 전부 실패했다 (C1, T1) — 고쳐짐

가장 선명한 사례다. 28장이 DB 계약 검사에서 처음 만났고, 30장이 세 엔진에서 계약 검사를 돌리다 독립적으로 같은 줄(`ContentExpansionContracts.cs:107`)에서 만났고, 35장이 세 번째로 두 번 연속 재현했다. 원인은 코드 두 군데에 있었다. 아래 첫 코드는 **고친 뒤**의 목록이고, 끝의 `"LevelExp", "NeedExp"` 두 이름이 이 결함을 닫으려고 더해진 것이다. 고치기 전 목록은 `"ImageNumber"`에서 끝났다.

```csharp
    private static readonly string[] SqlIdentifiers =
    [
        "AcceptedAtUnixMs", "CompletedAtUnixMs", "CharacterQuest", "OperationReceipt", "RewardItemCode",
        "RequiredLevel", "CharacterItem", "CharacterId", "TargetCount", "ResponseJson", "PayloadHash",
        "RewardGold", "RewardExp", "RequestId", "Operation", "Character", "TargetId", "MaxStack",
        "Progress", "Enabled", "QuestId", "Status", "Quest", "Level", "Gold", "Item", "Code", "Name",
        "Kind", "Exp", "IsDelete", "Quantity", "CharacterRuntime", "OwnerId", "OwnerEpoch", "LeaseExpiresAtUnixMs", "ClassCode", "CharacterSkill", "SkillId", "SkillLevel", "LearnedAtUnixMs", "Type", "ImageNumber", "LevelExp", "NeedExp"
    ];
```
*`DBWorkerServer/QuestRepository.cs:36-43`*

```csharp
        await ReadAsync(connection, null, "SELECT Level,NeedExp FROM LevelExp", token,
            reader => levels[Convert.ToInt32(reader.GetValue(0))] = Convert.ToInt64(reader.GetValue(1)));
```
*`DBWorkerServer/QuestRepository.cs:270-271`*

`SqlIdentifierQuoter.Quote`는 SQL 문자열에서 `SqlIdentifiers` 목록에 있는 이름에만 따옴표를 입힌다. PostgreSQL은 따옴표 없는 이름을 소문자로 접으므로(`LevelExp` → `levelexp`), 목록에 없는 이름이 나오면 `relation "levelexp" does not exist`(오류 `42P01`)가 난다. 고치기 전 목록에는 `Level`과 `Exp`는 있지만 **`LevelExp`와 `NeedExp`가 없었다.** 그런데 270행의 질의가 바로 그 두 이름을 쓴다. 같은 표를 읽는 `CombatRepository`의 목록에는 두 이름이 모두 들어 있다(`CombatRepository.cs:29`). 목록을 **저장소마다 손으로** 맞추는 방식이라 한 곳이 빠졌던 것이다.

SQLite와 MySQL은 따옴표가 없어도 이름을 대소문자 무관하게 받으므로 같은 코드가 조용히 통과한다. 그래서 이 누락은 **PostgreSQL 계약 검사를 돌리는 사람만** 알 수 있었다. 28장은 복사본에서 두 이름을 목록에 더하자 통과함을 확인했다. 저장소는 책이 처음 읽은 시점에는 고치지 않았고, 그 뒤 **같은 두 이름을 목록에 더해** 고쳤다. 고친 뒤 SQLite·MySQL·PostgreSQL 세 엔진의 DB 계약 검사가 모두 통과한다.

```mermaid
flowchart TD
  A["QuestRepository 식별자 목록에<br/>LevelExp, NeedExp 누락"] --> B["SQLite·MySQL<br/>따옴표 없이도 통과"]
  A --> C["PostgreSQL<br/>42P01 relation does not exist"]
  C --> D["퀘스트 완료가 Unavailable(7)로 번역된다<br/>검사는 InventoryFull(6)을 기대"]
  B --> E["일상 검증은 SQLite 계약 검사<br/>통과하므로 알 수 없다"]
  D --> F["정기적으로 PostgreSQL 검사를 돌리는<br/>장치가 없다 (CI를 두지 않음)"]
  E --> F
  F --> G["28장 30장 35장이<br/>각자 같은 줄에서 발견"]
```

위 그림에서 두 가지를 읽는다. 하나는 **원인과 증상의 거리**다. 원인은 SQL 식별자 따옴표인데 증상은 계약 검사의 `"Full bag lost protected boss reward."`라는 전혀 다른 메시지로 나타났다. 검사가 `QuestRepository`를 로거 없이 만들어 DB 예외 로그가 버려졌기 때문이다(28장이 복사본에 로거를 붙이고서야 `42P01`을 보았다). 퀘스트 완료는 `InventoryFull`(6)을 기대했는데 `Unavailable`(7)이 왔다(30장). 다른 하나는 **방치의 구조**다. 어떤 개별 결함이 아니라 "한 엔진만 실패하는 결함이 정기 검사 없이 남는다"는 구조가 문제다. 그리고 저장소의 문서 몇 곳(`docs/scale-out.md` 349행, `docs/usage.md`, `docs/operations-runbook.md` 11절)은 세 엔진 계약 검사의 통과를 적고 있다. 그 서술은 책이 처음 읽은 `HEAD`에서는 성립하지 않았고, 이번 수정으로 다시 참이 되었다. 같은 구조("한 엔진만 실패하는 결함이 정기 검사 없이 남는다")를 막는 장치, 곧 목록의 완전성을 지키는 시험이나 PostgreSQL 검사를 정기적으로 돌리는 장치는 **아직 없다.**

> **확인 수준.** 계약 검사의 PostgreSQL 실패는 세 장이 **재현**했다(고치기 전). "두 이름을 더하면 통과"는 28장이 복사본에서 확인했고, 저장소의 수정 뒤 세 엔진 통과는 저장소 쪽 검증 기록에 따른 것이다(이 장은 다시 돌리지 않았다). 퀘스트 완료가 사용자에게 어떻게 보이는지는 재현하지 않았다. 36.10절 실습 3에서 지금의 목록에 두 이름이 있는 것을 확인한다.

#### ② 배포 종료 때 마지막 저장이 실패했다 (O1) — 순서는 고쳐짐, 감지는 열림

18장이 `Stop-Servers.ps1 -StrictDrain`으로 접속자 1명일 때 `Characters=1 Failed=1`을 두 번 재현했다. 25장은 DBWorker가 느릴 때 직렬 drain이 30.0초에 잘려 6명 중 4명만 저장을 시도하는 것을 재현했다(W3). 33장은 배포 체인의 `Stop-Deployment.ps1`로 접속자 4명을 두고 비교했다. 아래 그림의 왼쪽이 **고치기 전** 스크립트다.

```mermaid
flowchart TB
  subgraph A["고치기 전 스크립트: 15.4초와 19.0초, Failed 2와 4"]
    direction TB
    A1["종료 요청 Gateway"] --> A2["종료 요청 Field"] --> A3["종료 요청 NPC"] --> A4["종료 요청 DBWorker"]
    A4 --> A5["대기는 한꺼번에"]
    A5 --> A6["DBWorker가 먼저 끝나<br/>Field의 마지막 저장 실패"]
    A6 --> A7["스크립트는 성공으로 끝남"]
  end
  subgraph B["대조: 하나씩 기다림, 6.5초, Failed=0"]
    direction TB
    B1["Gateway 대기"] --> B2["Field 저장·반납 대기"] --> B3["NPC 대기"] --> B4["DBWorker"]
  end
```

세 장의 증상이 다르다는 점이 중요하다. 18장은 저장 실패, 25장은 시한 절단, 33장은 최종 저장 실패와 `OwnerId`가 남는 것을 보았는데 **뿌리는 같다.** 종료 요청은 순위대로 보내지만 끝나길 기다리지는 않는다는 것이다. 33장의 대조군은 **코드를 바꾸지 않고 순서만 지켜서** `Failed=0`을 얻었다. 결함의 성질이 Field의 `DrainAsync`가 아니라 종료 오케스트레이션에 있다는 결론이 세 장 모두에서 같다. 그리고 두 번째 문제가 겹쳤다. 스크립트는 `Failed=`를 읽지 않아 `-StrictDrain`을 줘도 "drained and exited"로 끝난다. 실패가 성공으로 보고되는 **조용한 실패**다. 다만 33장도 한 가지는 설명하지 못했다. 1회차에서 `Failed=2`였는데 `OwnerId`가 4명 모두 남은 이유다(미해결). 한 결함 아래에 더 있을 수 있다는 단서다.

**고친 뒤.** (뒤에 `Failed=`를 종료 코드로 읽게 한 것은 이 단락 끝의 "그 뒤"를 본다.) 저장소는 `Stop-Deployment.ps1`을 대조군과 같은 모양으로 고쳤다. 종료 요청을 보낸 뒤 `WaitForExit`로 그 프로세스가 끝나길 기다리고 나서 다음으로 넘어간다(gateway → field → npc → db-worker → character-info → login). 그래서 위 왼쪽 그림의 "DBWorker가 먼저 끝나 Field의 마지막 저장 실패"로 가는 경로는 코드 위에서 없어졌다. 33장 표의 `Failed=2`·`Failed=4`는 **고치기 전 결과**이고, 고친 뒤의 스크립트로는 이 장이 다시 실험하지 않았다. 코드를 읽어 확인한 것은 순서뿐이다. **그 뒤(O1·O5).** 처음 남았던 한계 둘도 고쳤다. 서버가 마무리에 실패하거나 시한에 잘리면 프로세스 종료 코드 2로 끝나고(`ServiceDrainService`), 스크립트가 그 코드를 읽어 "drained and exited"가 저장 성공까지 뜻하게 했다(임시 서버로 정상 0·실패 2를 확인). 기록된 PID가 같은 프로세스인지도 실행 파일·DLL 경로로 확인한다(O5). 남은 한계는 몇 명이 실패했는지는 로그(`Failed=`)로만 알 수 있고 Gateway의 부분 실패는 세지 않는다는 것이다.

#### ③ 링크 송신 루프의 침묵 (C7) — 고쳐짐

24장이 Field의 링크 송신 루프를 따라가다, 26장이 같은 곳을 큐 상한 쪽에서 만났다. 같은 파일에서 두 함수를 비교하면 한눈에 들어왔다. 아래 두 번째 코드는 **고치기 전**에는 `try/catch` 없이 `while`만 있던 함수이고, 지금 보이는 것은 고친 뒤의 모양이다.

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

위 함수(수신 쪽 요청 하나를 처리하는 `HandleClientPacketAsync`)는 `catch (Exception)`으로 "이 요청 하나가 실패했을 뿐이므로 링크는 살려 둔다. 대신 조용히 사라지게는 두지 않는다"고 주석까지 달아 두었다. 아래 함수(송신 루프)는 **고치기 전**에는 `try/catch`가 없었다. `TakeOutboundAsync`가 명령 큐를 쓰므로(`OnLoopAsync`), 큐가 8,192건에 닿은 순간 `InvalidOperationException: Field command queue is full.`을 던질 수 있다. 24장이 이 예외를 거절 카운터 9건과 함께 **재현**했다. 예외가 `while` 밖으로 나가면 태스크가 끝나고, 링크는 핑만 처리하며 살아 있는 것처럼 보인다. 이 마지막 연쇄는 실제 링크에서 돌려 보지 못했고 **도출**이다. 같은 파일 안에서 한쪽은 지켰고 한쪽은 빠뜨렸다. 이것이 뿌리 5("한 규칙의 두 사본")와 뿌리 1이 만나는 자리다. "링크는 요청 하나의 실패로 죽지 않는다"는 규칙이 수신 쪽에만 구현되었다.

**고친 뒤.** 송신 함수가 `CancellationToken` 대신 `CancellationTokenSource`를 받아 `try/catch`로 감쌌다. 취소는 조용히 끝내고, 그 밖의 예외는 경고 로그(`Field game link send loop failed; closing the link.`)를 남긴 뒤 `linkCancellation.Cancel()`로 링크를 닫는다. 수신 루프가 같은 토큰으로 돌므로(`FieldGameServer.cs:61-63`) 송신이 죽으면 수신도 함께 멈춰, "핑만 받고 침묵하는 링크"는 생기지 않는다. 24장이 제안한 두 정책 가운데 (b) 링크 전체를 닫아 Gateway가 재연결하게 하는 쪽을 골랐다. 이 수정에는 회귀 시험이 붙지 않았고, 송신 쪽 깊이·거절 지표도 아직 없다(M3).

#### ④ 파티 `Join`의 갱신 손실 (C11) — 고쳐짐

세 장이 정확히 **같은 모양의 결과**를 점점 더 큰 규모로 얻었다. 9장은 Lua를 손으로 이어 붙여 재현했다(C# 코드를 거치지 않았다). 22장은 `PartyStore.Join`을 실제 코드 그대로 세 명이 동시에 50번 불렀고 **50번 모두** 본문에 두 명만 남았다. 29장은 같은 실험을 다섯 번 더, 모두 250라운드를 돌렸고 **본문이 4명이 된 라운드는 0**이었다. 같은 읽기-수정-쓰기를 "읽은 값이 그대로일 때만 쓴다"(비교 후 쓰기)로 바꾼 모형은 250라운드 모두 4명을 보존했다. 29장은 이 실험이 한 프로세스의 풀 스레드가 겹치는 환경이라 실제보다 경쟁이 훨씬 심하다는 단서도 달았다. 이 사례는 재현의 질이 높은 것(고치는 방향까지 모형으로 검증)이지만, **실제 운영에서 자주 일어난다는 뜻은 아니다**. 9장도 실제 경로에서 두 `Accept`가 동시에 일어나는 것은 드물다고 적었다.

**고친 뒤.** 저장소는 29장의 모형이 가리킨 방향 그대로 고쳤다. `PartyStore`의 `Join`과 `Leave`가 읽은 원문을 기억해 두었다가, 쓸 때 Lua가 "현재 원문이 읽은 원문과 같을 때만 쓴다"를 확인한다(비교 후 쓰기). 어긋나면 `-2`를 돌려주고 호출하는 쪽이 다시 읽어 최대 5회 시도한다. 구현 검사에 `VerifyPartyConcurrentJoinAsync`가 새로 들어왔다. 파티장 한 명에 세 명을 동시에 가입시키는 30라운드에서 매번 4명이 남는지 본다. 진짜 Redis에서 도는 이 검사는 통과한 것으로 저장소 쪽에 기록되어 있다.

### 36.4.4 잘 막고 있는 곳

지도는 약점만 모으므로 균형을 잡아 둔다. 같은 책이 **방어가 실제로 작동하는 것**을 확인한 곳이다.

- **판정을 원자 연산 한 번에 맡긴 곳.** 여덟 writer가 같은 캐릭터를 동시에 `acquire`하는 30라운드에서 라운드마다 성공은 정확히 1이었다(SQLite·PostgreSQL 18.6 동일, [27장 27.5](../part6-concurrency/ch27-single-writer-lease-epoch.md)). 같은 `ExpectedVersion`으로 동시에 저장하는 20라운드에서도 매번 정확히 1건만 성공했다. 29장의 "막힘 6건"이 모두 이런 곳이다.
- **낡은 주인의 저장.** A가 5.5초 멈춘 사이 B가 epoch 2를 얻으면 깨어난 A의 저장은 `VersionConflict`로 거절된다(27장). 같은 `OwnerId`에 epoch만 다른 저장도 거절된다.
- **위조 프레임.** 손교환 없는 평문, 봉인 프레임 1바이트 변조, 같은 프레임 재전송, 내부 전용 ID(8001), 모르는 ID, 프로토콜 버전 99, 길이 60,000, 길이 3인 헤더가 모두 **연결 종료**로 끝났다. 보안 단위 테스트 52개가 통과했고, `UnitTests`와 `GatewayServer`에 알려진 취약 패키지가 없었다([34장 34.14](ch34-security-cheat.md)).
- **Redis 값 서명.** 고친 뒤 구현 검사 `VerifyRedisValueSigning`이 서명한 메시지는 풀리고, 서명 없는 메시지·다른 키로 서명한 메시지·끝 글자를 바꾼 메시지는 모두 거절되는 것을 본다(`MessageSigner`, 34장).
- **키 회전.** 3단계 회전에서 옛 키는 200/200/401, 새 키는 401/200/200으로 겹침 기간 어느 단계에서도 재시작 순서가 문제되지 않았다([33장](ch33-deploy-shutdown-backup.md)).
- **방언 층의 설계 의도.** 복제본은 코드의 허용 목록에서 Master만 허용하고, 그 방어를 설정이 아니라 코드에 두었다([상용과의 차이](../../docs/production-gap.md) 3.1절).

그래서 이 저장소의 약점은 "방어가 없다"가 아니라 **"방어의 경계 바깥이 비어 있다"**에 가깝다. 방어한 곳은 정확하고, 방어가 닿지 않은 조립 지점이 비어 있다.

### 36.4.5 이 지도의 한계

- **심각도와 뿌리는 이 책의 판단이다.** 저장소의 우선순위와 다를 수 있다.
- **고쳐진 것은 코드를 읽어 반영했을 뿐 다시 재지 않았다.** 이 책은 `HEAD`(`b0c0135`)를 기준으로 처음 쓰였고, 그 뒤 저장소가 고친 항목(완전히 47건, 일부 15건)을 코드로 확인해 이 장에 반영했다. 고친 뒤의 재현 실험(33장의 종료 비교, 28장의 PostgreSQL 검사 등)은 이 장이 다시 돌리지 않았다. 앞으로 저장소가 더 고쳐질 수 있으므로 36.10절의 확인 명령으로 다시 본다.
- **빈도를 모른다.** [재현]은 "일어날 수 있다"를 보였지, "얼마나 자주 일어난다"를 보이지 않았다. 대부분 실제 운영에서의 빈도는 재지 않았다.
- **중복을 접었다.** 한 결함이 여러 장에 있어도 한 줄로 합쳤다. 같은 표에 줄 수가 적은 영역이 안전하다는 뜻이 아니다.
- **모든 약점이 같은 비용으로 고쳐지지 않는다.** 높음이라도 고치기 쉬운 것(송신 루프의 `try/catch`)과 어려운 것(거래 정산 재설계)이 섞여 있다. 36.6절이 이를 학습 과제의 순서로 다시 나눈다.

---

## 36.5 상용과의 거리

### 36.5.1 세 장부로 가른다

[상용과의 차이](../../docs/production-gap.md)는 "의도적으로 하지 않은 것"과 "하려 했지만 처음에는 못 했던 것"을 구분했다. 이 책은 세 번째 칸을 더한다. **이 책이 새로 발견한 것**이다. 같은 "상용과 다르다"라도 이유가 다르면 대응도 다르다.

![상용과의 거리: 의도적으로 하지 않은 것, 하려 했으나 못 했던 것, 이 책이 새로 발견한 것 세 열과 각 줄 아래 상용에서의 방식](../images/ch36-production-distance.svg)

| 칸 | 정의 | 이 저장소의 예 | 대응 |
| --- | --- | --- | --- |
| **의도적으로 하지 않음** | 배울 것보다 운영할 것이 늘거나 이 프로젝트의 목적 밖이라 뺐다. 지금도 그대로다 | 컨테이너·CI, Consul·etcd, Vault·KMS, 결제·PvP·지역 분산, 자동 제재, 제대로 된 클라이언트 | **하지 않는다.** 이유를 기억해 두면 된다. 필요해지는 날 만든다 |
| **하려 했으나 못 했던 것** | 환경이 없었거나 시간이 모자랐다. 대부분 이후에 구현했다 | 구간 암호화, 키 쌍별 분리, Gateway 인계, 등록소 이중화, 1,000명 20분, 읽기 복제, PITR, 증설 판단은 **구현함**. 캐릭터 샤딩(범위만 정의), 게임 Redis 이중화, 다중 머신·장시간 측정은 **아직** | 이미 한 것은 확인하고, 못 한 것은 이유를 읽는다 |
| **이 책이 새로 발견함** | 선 긋기 안에 없던 약점. 의도도 미완도 아닌, 몰랐던 것 | 종료 오케스트레이션 순서, 방언 식별자 누락, 버린 것을 세지 못함, 한도·번호의 두 사본, 거래 정산, 데이터 검증 구멍. 이 가운데 종료 순서·식별자 누락·이동 한도·스킬 표 검증은 이후 고쳐졌다 | **고친다.** 36.6절의 과제가 이쪽이다 |

세 번째 칸이 중요한 이유는 하나다. 앞의 두 칸은 저장소가 **알고 적은** 것이고, 세 번째 칸은 **몰랐던** 것이다. 상용과의 거리를 이야기할 때 첫 두 칸만 말하면 "하려 했던 것은 다 했고 의도한 것만 남았다"는 인상을 주기 쉽다. 이 책이 읽어 보니 그렇지 않았다.

### 36.5.2 저장소 스스로의 선과 이 책이 본 현재

[상용과의 차이](../../docs/production-gap.md)는 구현했다고 적은 항목마다 근거를 달아 두었다. 이 책은 같은 항목을 코드와 실험으로 다시 보았다. 아래는 서술과 현재를 나란히 둔 것이다. 대부분 서술은 맞고, 단서가 붙는 곳이 있다.

| 문서의 서술 | 이 책이 본 현재 |
| --- | --- |
| 1.1 클라이언트 구간이 암호화되고 평문 클라이언트는 거절한다 | 위조 프레임이 모두 연결 종료로 끝났다(34장). 단 Gateway 인증서와 `InternalTls`를 빠뜨리면 조용히 평문으로 뜬다(S4). 서버 간 HTTP는 TLS가 없다 |
| 1.2 키가 쌍마다 다르고 무중단으로 회전한다 | 회전 3단계는 재현됐다(33장). 책이 처음 읽었을 때는 배포 매니페스트가 모든 프로세스에 모든 키를 줘서 분리의 효과가 약했다(S2). 지금은 서비스별로 나뉘어 문서와 맞는다. 다만 Redis 값 서명 키는 회전 때 겹침이 없다(S3) |
| 1.3 Gateway가 내려가며 세션을 넘긴다 | 인계는 입장을 넘기는 것이고 TCP 연결은 다시 붙는다(문서도 적었다). 종료 순서 문제가 Field의 마지막 저장에서 나타났다(O1). 지금은 스크립트가 하나씩 기다리고 종료 코드로 마무리 실패를 안다 |
| 1.4 등록소가 한 대 죽어도 산다 | 이중화가 죽은 Redis와 멈춘 Redis를 구분하지 못한다. 한 대가 죽으면 호출마다 약 5초가 지연되고, 한 대가 멈추면 `Announce`가 시간 초과 예외를 던져 Field가 내려간다([31장 31.10](ch31-scale-out.md) ⑥). 같은 뿌리가 C8이다. Redis가 5초 넘게 멈추면 Field·DBWorker·NPCServer가 모두 내려간다 |
| 3.3 시점 복구를 한다 | PITR 훈련은 재현됐다(기준 백업 14.9초, 복구 11.88초, 500/0행, [33장](ch33-deploy-shutdown-backup.md)). MySQL PITR 훈련은 없다. 백업은 전체뿐이다(O6: 해시·암호화·원격 복사·주기 등록은 더했다) |
| 4.1 증설·축소를 판단한다 | `ScalingAdvisor`의 표본 37개 → 60초에 ScaleOut, 495초에 ScaleIn이 재현됐다. 단 채널 점유율을 안 보고 합산만 본다([31장 31.10](ch31-scale-out.md)) |
| 4.2 치팅 탐지 신호가 사람 앞까지 온다 | 경로는 있다. 단 `input-cadence`가 현실 입력(50ms 타이머, 표준편차 약 6ms)에서 안 잡히고 임계값에 근거 자료가 없다([34장 34.8](ch34-security-cheat.md)) |
| scale-out 문서 349행: PostgreSQL 18.6 계약 검사 전 항목 통과 | **책이 처음 읽은 `HEAD`에서는 성립하지 않았다**(C1). 식별자 두 개를 고친 지금은 성립한다 |
| 7절: "그래도 열지 않는다. 이유가 '구멍이 있다'에서 '운영이 없다'로 옮겨 갔다" | 이 책이 읽기에는 **두 이유가 다 남아 있다.** 운영이 없다는 말은 맞다. 구멍이 없다는 말은 36.4절의 높음 21건이 반박했다. 그중 열여섯 건이 그 뒤 완전히 고쳐지고 다섯 건(S3·C5·C8·T2·T3)이 일부만 고쳐져 구멍은 크게 줄었지만 모두 닫힌 것은 아니다 |

마지막 줄을 비판으로 읽지는 않는다. 문서는 어느 시점의 판단을 적은 것이고, 그 뒤 코드가 바뀌었으며, 새로 쓴 눈이 다른 것을 찾았다. 저장소가 "못 한 것은 감추지 않고 문서에 남긴다"는 원칙을 가졌기에 이 대조 자체가 가능했다. 대조할 서술이 없었다면 이 표도 없었다.

### 36.5.3 상용 게임사는 같은 문제를 어떻게 푸는가

아래는 이 책에서 만난 문제마다 **상용에서 보통 하는 방식**을 한 줄씩 붙인 것이다. 일반적으로 알려진 방식이고 이 장에서 어떤 제품·프레임워크도 실행하거나 확인하지 않았다. 해당 장에 더 자세한 비교표가 있다.

| 문제 | 이 저장소 | 상용에서는 보통 | 읽을 점 |
| --- | --- | --- | --- |
| 틱 실행 모델 | 풀 위의 `PeriodicTimer` 루프 하나가 월드 전체를 돈다. 직렬성은 큐와 단일 실행으로 얻는다 | 월드·존마다 전용 틱 스레드를 코어에 고정하거나, 엔티티마다 메일박스를 갖는 액터 프레임워크를 쓴다 | 직렬성의 구조는 같다. 아래 배치와 안전망이 다르다([24장 24.6.2](../part6-concurrency/ch24-thread-model.md)) |
| 돈·보상의 일관성 | DB 트랜잭션 한 번 + 커밋 뒤 메모리 큐 로그. 큐가 차면 버리고 죽으면 사라진다 | 변경과 같은 트랜잭션에 **아웃박스** 행을 남기고 별도 일꾼이 전달한다. 재화는 **추가 전용 원장**으로 남긴다 | 로그가 정확하지 않으면 운영 도구의 복구 근거가 무너진다(M1, M6, [28장 28.7.1](../part6-concurrency/ch28-transaction-idempotency.md)) |
| 여러 DB를 넘는 거래 | 단일 Game DB 트랜잭션. 샤딩하면 샤드를 넘는다 | 사가 + 멱등 영수증. 2PC는 조정자 장애가 데이터 잠금이 되어 피한다 | 저장소도 사가를 골랐고 범위만 정했다([샤딩 범위](../../docs/character-sharding-scope.md)) |
| 배포 | 내렸다가 올린다. 무중단은 Gateway 인계 하나 | **블루그린**(새 군을 따로 띄워 한꺼번에 넘김), **카나리**(일부에게만 열고 지표로 판정) | 재료(`/metrics`, 인계)는 있고 판정을 자동으로 하는 장치와 알림 규칙이 없다([33장 33.12](ch33-deploy-shutdown-backup.md)) |
| 안티치트 | 서버 권위 + 검증 + `AnomalyWatch` 신호 + 사람의 검토 | 클라이언트 무결성, 행동 모델, 다계정 연관 분석, 신고·제재 자동화 | 코드를 더 쓴다고 풀리지 않는 조직과 절차의 문제가 대부분이다([34장 34.13](ch34-security-cheat.md)) |
| 관측 | 지표·로그·추적은 있고 알림 규칙·SLO 집행이 없다 | 증상 기반 SLO와 번 레이트 알림, 온콜, 합성 모니터링 | "새벽 두 시에 누가 보는가"까지 닿아야 관측이다([32장 32.5](ch32-observability.md)) |
| 장애 시험 | 정해진 시나리오의 복구 검사(Field 링크 끊김, Gateway 강제 종료, DBWorker 재시작) | **카오스 테스트**: 운영과 같은 환경에서 무작위로 프로세스를 죽이고 지연을 주입한다 | 이 책의 재현 대부분이 사람이 장애를 만든 것이다([29장 29.9.5](../part6-concurrency/ch29-concurrency-bugs.md)) |
| 비밀 관리 | 환경변수 주입 | Vault·KMS, 프로세스별 최소 주입, 자동 회전 | 주입 지점이 한 곳(`InternalKeyRing`)이라 바꾸기는 쉽다([상용과의 차이](../../docs/production-gap.md) 1.2절) |
| 검증의 자동화 | 사람이 돌리는 `Run-Checks.ps1`(약 104초) | CI 게이트, 야간 3종 DB 검사, 변이 테스트 도구 | 이미 CI의 관문 모양이라 옮기기 쉽다([35장 35.5.2](ch35-testing.md)) |

가장 설명이 필요한 줄은 아웃박스다. 상용이 말하는 모양을 이 저장소의 모양과 나란히 놓으면 이렇다.

```mermaid
flowchart LR
  subgraph A["이 저장소: 커밋 뒤 큐"]
    A1["DB 트랜잭션 커밋"] --> A2["메모리 큐에 로그 넣기"]
    A2 --> A3["1초 배치로 Log DB"]
    A2 -. "큐가 차면 버림<br/>죽으면 사라짐" .-> A4["줄 소실"]
  end
  subgraph B["상용: 아웃박스"]
    B1["DB 트랜잭션 한 번<br/>본체 변경 + 이벤트 행"] --> B2["별도 일꾼이<br/>이벤트 행을 읽어 전달"]
    B2 --> B3["전달 확인 뒤 표시<br/>실패하면 재전송"]
  end
```

이 저장소는 일부러 후자를 만들지 않았고, 그 이유(메시지 버스를 세우면 배울 것보다 운영할 것이 는다)는 타당하다. 그러나 **운영 도구가 이 로그를 복구의 근거로 쓴다**는 사실이 문제를 키운다. 아이템 복구는 게임 로그에 잃은 기록이 있어야 허용되는데([상용과의 차이](../../docs/production-gap.md) 4.3절), 그 로그가 줄을 잃을 수 있다. 28장이 `item_loss`를 지목한 이유가 이것이다. 그리고 32장은 `item_loss`를 남기는 곳이 `discard`(버리기) 하나뿐이라고 적었다. 상점 판매와 거래는 그 근거가 아예 없다는 뜻이다.

### 36.5.4 상용이라면 숫자도 다르게 읽는다

[상용과의 차이](../../docs/production-gap.md) 2절의 측정은 이 저장소의 자랑이다. 1,000명(채널 5개 × 200명)을 20분 돌려 이동 왕복 p50 112.16ms, p95 159.95ms, 서버 CPU는 20코어의 16.4%였다. 그리고 저장 폭주가 입장을 막은 병목(`Player runtime save failed. Result=8`이 174,776번)을 찾아 기록했다. 이 장은 **이 숫자를 다시 재지 않았다.** 그리고 문서 스스로 적었듯 이 숫자는 이런 조건 안에서만 읽힌다.

- 한 머신 안에서 루프백으로 통신한 18개 프로세스다. 실제 네트워크가 들어가면 달라진다.
- 20분이다. 누수와 힙 단편화는 그 시간에 드러나지 않는다.
- 봇은 걷고 때린다. 거래·우편·상점·길드가 섞인 실제 부하는 DB 쪽 모양이 다르다.
- Debug 빌드에 SQLite다. 절대치를 상용 용량 산정에 옮겨 쓸 수 없다.

상용에서는 이 네 조건을 **하나씩 지우는 것**이 부하 시험의 일이다. 그래서 숫자를 외울 때는 숫자와 조건을 한 묶음으로 외운다(36.7절).

---

## 36.6 다음에 해 볼 학습 과제

이 저장소로 다음에 해 볼 일을 세 계단으로 나눈다. 순서의 원리는 하나다. **앞 계단의 과제가 뒤 계단의 전제를 만든다.** 쉬운 것부터 하면 시험이 먼저 생기고, 그 시험이 어려운 과제의 안전망이 된다. 이 장은 과제를 **제안**할 뿐이며 저장소를 고치지 않았다. 아래 과제 가운데 B1·B2·B3·C1·C3은 저장소가 그 사이 일부를 먼저 했으므로 **남은 부분**만 적었다. 코드를 바꾸는 과제는 먼저 실패하는 시험을 만든 뒤에 고친다.

![학습 과제 로드맵: 초급, 중급, 고급 세 계단과 관련 장. 표시가 계단을 차례로 오르는 애니메이션](../images/ch36-learning-roadmap.svg)

### 36.6.1 초급: 읽고 고친다

코드를 거의 바꾸지 않는다. 읽고 확인하고 정정한다. 처음 이 저장소에 기여하는 사람에게 맞다.

**A1. 죽은 설정을 정리한다.**

- **목적**: 읽는 곳이 없는 설정과 필드를 지운다. [겪은 실패](../../docs/lessons-learned.md) 5절이 "설정은 실제로 쓰이기 전까지 틀린 채로 남는다"고 했다.
- **후보**: `FieldOptions.ResumeGraceSeconds`(검증만 하고 읽지 않는다, [11장 11.8](../part3-entry/ch11-session-lifecycle.md)), `GatewayOptions.FieldRenewConfirmationSeconds`(검증만 한다, [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)), `WorldId` 로그 속성(출력 템플릿에 없어 찍히지 않는다, [32장 32.6.2](ch32-observability.md)), `FromLogContext`(사용처가 없다).
- **방법**: 각 이름을 `grep`으로 찾아 읽는 곳이 없음을 확인한 뒤(36.10절 실습 1) 지운다. 설정 파일(`appsettings*.json`)과 검증 코드(`Validate()`)도 함께 지운다.
- **완료 기준**: 빌드 성공, 단위 193건과 DB 계약 검사(SQLite) 통과. 지운 이름이 `grep`에서 0건이다. 한 줄 요약으로 어떤 설정이 왜 죽어 있었는지 적는다.

**A2. 낡은 주석과 문서를 정정한다.**

- **목적**: 코드와 어긋난 서술을 코드 쪽 사실에 맞춘다.
- **후보**: `FieldServer/Program.cs:45`·`GatewayServer/Program.cs:87` 주석의 "기본 종료 시한 5초"(.NET 10 기본은 30초, [25장 25.7.4](../part6-concurrency/ch25-async-task-cancel.md)), `ServiceDrain.cs:80`·`docs/observability.md:245`의 "readiness는 실패하고 liveness는 건드리지 않는다"(웹 서버가 먼저 닫혀 둘 다 응답이 없다), `FieldAdmissionProcessor.cs:22`의 "한 세션의 일들은 순서대로 처리된다"(워커 2개라 보장되지 않는다, [24장 24.6.3](../part6-concurrency/ch24-thread-model.md)), 용어집의 route epoch 정의([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md), [31장 31.4.5](ch31-scale-out.md)). PBKDF2의 "OWASP 권고 하한" 문구는 먼저 **원문 대조**부터 한다.
- **방법**: 장마다 있는 "문서와 코드가 어긋나는 곳" 표에서 하나를 골라 코드를 열어 확인하고 고친다. 고칠 때는 어느 쪽이 맞는지가 아니라 **실행해서 확인된 쪽**을 따른다.
- **완료 기준**: 고친 줄마다 어느 장의 어느 표 항목인지 커밋 메시지에 적는다.

**A3. `grep`으로 어긋남을 찾는 연습.**

- **목적**: 문서가 "이 파일을 열어라"라고 한 곳이 실제로 그런지 확인하는 습관을 들인다.
- **방법**: [상용과의 차이](../../docs/production-gap.md)나 [보안](../../docs/security.md) 문서에서 줄 번호가 붙은 서술 열 개를 골라 코드와 대조한다. 어긋나는 것은 이 장의 36.10절 실습 6처럼 표로 정리한다.
- **완료 기준**: 열 개 중 몇 개가 맞았는지 숫자로 적는다. 이 책의 각 장이 한 일과 같은 일이다.

### 36.6.2 중급: 고치고 시험을 붙인다

코드를 바꾼다. **고치기 전에 실패하는 시험을 만든다.** 이 계단의 모든 과제가 "시험이 빨갛게 시작해서 녹색으로 끝난다"를 완료 기준으로 갖는다.

**B1. PostgreSQL 식별자의 회귀 시험을 붙인다** (C1, T1) — 식별자는 저장소가 고쳤다

- **목적**: 36.4.3절 ①을 **다시 생기지 않게** 막는다. 두 이름을 더하는 수정은 저장소가 이미 했다(`QuestRepository.SqlIdentifiers`).
- **방법**: 이름 두 개를 더한 데서 멈추지 않고, **목록의 완전성을 지키는 시험**을 만든다. 저장소 SQL 문자열에서 식별자를 스캔해 목록과 비교하는 단위 시험이거나, 목록을 SQL에서 자동으로 뽑는 방식이다([35장 35.7](ch35-testing.md)의 1번, [30장 30.5.2](ch30-db-layer-migration.md)). 지금은 `SqlIdentifierQuoterTests`가 따옴표를 입히는 동작만 지키고 목록이 SQL을 다 덮는지는 지키지 않는다.
- **완료 기준**: 목록에서 이름 하나를 일부러 지우면 새 시험이 빨갛게 변한다(변이 실험). PostgreSQL 계약 검사(`Invoke-DatabaseProviderChecks.ps1`)가 계속 통과한다.

**B2. 이동 한도의 `MovementBlocked` 복구를 정한다** (X1) — 한도와 시험은 저장소가 고쳤다

- **목적**: 36.3.6절의 사례에서 남은 절반을 닫는다. 저장소는 제품 결정을 "Gateway를 30으로 낮춘다"로 내렸고 `PlayerState.MaxInputsPerSecond`를 만들었으며, `SessionRateLimiterTests`가 `Gateway 한도 <= Field 한도`를 지킨다.
- **남은 일**: 정상 입력이 아니라 **클라이언트의 폭주**가 한도를 넘었을 때 `MovementBlocked`가 영구하다는 점이다. 푸는 방법(시간 경과, 통지)과 클라이언트가 이를 아는 경로를 정한다(13장 [13장 13.9.1](../part4-field/ch13-player-world-model.md), 15장). 또 지금의 시험은 두 값의 크기만 비교하므로, 한 시계로 두 한도를 이어 붙여 입력을 흘려 보내는 시험(35장 실습 4)을 더하면 창의 모양 차이(토큰 버킷 대 고정 창)까지 지킨다.
- **완료 기준**: 폭주 뒤 일정 시간이 지나면 이동이 풀리거나 클라이언트가 차단을 통지받는다. 한 쪽 한도를 어긋나게 바꾸면 시험이 빨갛게 변하는 것은 이미 만족한다.

**B3. 데이터 검증을 보강한다** (D2, D5~D7, D9) — 스킬 표(D1·D4·D8)는 저장소가 고쳤다

- **목적**: 23장의 "검증이 통과시키는 나쁜 값" 총정리표를 더 줄인다.
- **이미 된 것**: `GameDataSet.Validate`가 스킬 표를 검사한다(`Kind` 0~2, `Target` 0~1, `BuffKind` 0~3, 음수 금지, 피해 스킬은 적 대상과 사거리, 버프 스킬은 `BuffKind`와 지속, 버프 값은 `SkillBuffLimits` 상한). `PlayerState.ApplyBuff`는 같은 상한으로 한 번 더 clamp한다.
- **방법**: 남은 것을 `validate` 단계에 넣는다. `class_stat.csv`의 `ClassCode` 범위(D2), NPC당 드롭 수(8개 이하, D5), 복합 키 중복(D6), `Spawn`·포털 도착이 걸을 수 있는 칸인지(D7)다. 한 번에 하나씩 하고 각각 실패하는 CSV 한 줄을 시험 자료로 둔다.
- **완료 기준**: [23장 23.4.4](../part5-content/ch23-data-pipeline.md)의 표에 있는 남은 행(`ClassCode=300`, 드롭 9개)이 import 전에 **줄 번호가 있는 오류**로 거절된다. 헤더 오타 하나가 연쇄 오류 15건을 내는 문제(D9)도 같은 작업에서 줄인다.

**B4. 게임 로그의 버린 수를 센다** (M1)

- **목적**: 36.3.2절의 사례를 닫는다.
- **방법**: `TryWrite`의 반환값 대신 **큐 깊이를 직접 보고** 가득 차 있으면 `dropped`를 올리거나, `FullMode`를 `Wait` 계열로 바꾸고 별도의 시한을 둔다. `GameLogClient`에도 같은 작업이 필요하고, `Dropped`를 읽을 길(지표)도 연다.
- **완료 기준**: 26장의 실험(10,000건을 넣고 4,096건 도착)이 `Dropped = 5,904`에 가까운 숫자를 돌려준다. 이 시험은 저장소에 영구 단위 테스트로 남긴다. "지우면 놓칠 버그"가 구체적이다(지표가 거짓말한다).

### 36.6.3 고급: 설계를 바꾼다

설계 결정이 따른다. 중급 과제가 만든 시험을 안전망으로 삼는다.

**C1. 링크 송신 루프의 지표와 회귀 시험** (C7) — 복원력은 저장소가 고쳤다

- **목적**: 36.4.3절 ③에서 남은 부분을 닫는다. 저장소는 송신 루프에 `try/catch`를 두고 실패하면 경고 로그를 남기고 링크를 닫게 했다(24장이 제안한 (b)).
- **방법**: 송신 쪽 지표(깊이·거절)를 달고([26장 26.6.3](../part6-concurrency/ch26-actor-queue-backpressure.md)의 3번), 이 복원 동작에 **회귀 시험**을 붙인다. 이 수정에는 시험이 붙지 않았다. 송신 태스크가 죽었을 때 수신 루프도 같은 토큰으로 멈추는지를 가짜 링크로 본다.
- **완료 기준**: 명령 큐를 일부러 8,192건에 채워 24장의 예외를 다시 만들어도 링크가 닫히고 Gateway가 다시 붙는 것을 시험이 보인다. 시험에서 `catch`를 지우면 빨갛게 변한다.

**C2. 거래 정산을 고친다** (C2, C3) — 아래 (1)~(4)는 저장소가 해냈다. (5) 받는 사람 가방 용량 검사만 남았다.

- **목적**: 이 저장소에서 돈이 가장 위험한 곳을 닫는다.
- **방법**: 다섯 가지를 한 번에 하지 않고 차례로 한다. (1) 정산 실패 뒤 Field 골드를 바꾸지 않는다(`Result == 0`일 때만 갱신, [22장 22.4.9](../part5-content/ch22-quest-trade-party-chat.md)). (2) `commandId`를 호출마다 새로 만들지 않고 **거래 세션에서 정한 번호**를 쓴다. (3) 정산에 writer lease·epoch 확인을 넣는다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)). (4) 읽기에 잠금을 넣어 교착을 줄인다(28장이 선잠금 임시 수정으로 MySQL을 15건에서 0~3건으로 줄였다). (5) 받는 사람 가방 용량을 검사한다.
- **완료 기준**: 각 단계마다 실패하는 시험이 먼저 있다. (1)은 22장 실습 1의 `alice 900/bob 600` 시나리오, (2)는 응답 유실 뒤 같은 요청의 재생, (3)은 lease를 잃은 Field의 정산 거절이다. DB 계약 검사(세 엔진)가 통과한다. **샤딩 과제(C4)의 전제**이기도 하다. 거래가 사가로 바뀌려면 먼저 이 단계가 필요하다.

**C3. 종료 결과의 판정** (O1) — 순서는 저장소가 고쳤다

- **목적**: 36.4.3절 ②에서 남은 부분을 닫는다. `Stop-Deployment.ps1`은 이제 프로세스를 하나씩 기다린다. 남은 것은 **결과를 읽는 일**이다.
- **방법(대부분 해냈다)**: `Failed > 0`이면 **비정상 종료 코드**로 끝낸다(O1, 코드 2), 기록된 PID가 같은 프로세스인지 확인한다(O5), drain 중에도 liveness가 응답하게 drain을 `StoppingAsync`로 옮긴다(O2). 남은 것은 호스트 시한(30초)과 스크립트 시한(60초)을 한 곳에서 정하는 일이다.
- **완료 기준**: 33장의 접속자 4명 비교를 고친 스크립트로 다시 돌려 `Failed=0`을 얻고, 일부러 DBWorker를 먼저 죽이면 스크립트가 **실패로 보고**한다.

**C4. 캐릭터 단위 샤딩의 0번 작업: 한 월드 DB의 한계를 잰다**

- **목적**: [캐릭터 단위 샤딩 범위](../../docs/character-sharding-scope.md)가 적은 "0번 작업"이다. 그 문서의 마지막 줄은 "0번이 'DB가 한계다'라고 말하기 전에는 시작하지 않는다"이다. 이 저장소에서 가장 먼저 꺾이는 것은 지금 DB가 아니라 Field 프로세스 수라고 문서는 보고 있다. 그 판단을 곡선으로 확인한다.
- **방법**: 캐릭터 수, 초당 트랜잭션, 응답 시간의 **곡선**을 그리고 어디서 꺾이는지 찾는다. 읽기 복제 훈련(`Invoke-ReadReplicaDrill.ps1`)처럼 **재현 가능한 스크립트**로 만든다. 조건을 반드시 함께 기록한다. 연결 풀 상한(기본 100), 연결·문장 시한(15초·30초), 제한기(8/64), 호출자 시한(3초)이 곡선의 모양을 바꾼다([30장 30.5.2](ch30-db-layer-migration.md)). 그리고 [겪은 실패](../../docs/lessons-learned.md) 11절의 교훈을 지킨다. **재는 대상이 스스로 말하는 값을 읽는다.** 바깥의 시계에 도구의 고정 비용이 섞이지 않게 한다.
- **완료 기준**: 곡선과 조건이 문서에 있다. 꺾이는 지점이 DB인지 아닌지를 한 문장으로 답한다. 어느 답이어도 성공이다. "필요 없다"고 증명하는 것도 0번 작업의 결과다.

### 36.6.4 시작 순서 제안

| 순서 | 과제 | 전제 | 이유 |
| ---: | --- | --- | --- |
| 1 | A1, A2 | 없음 | 가장 싸고, 코드를 읽는 연습이 된다 |
| 2 | B1 | A2 | 식별자는 고쳐졌고, 목록 완전성 시험이 남은 가장 값진 일이다 |
| 3 | B2 | B1 | 한도는 맞춰졌고 `MovementBlocked` 복구 정책이 남았다. 제품 결정이 걸린다 |
| 4 | B4, B3 | B1 | 지표와 검증은 서로 독립이다. 어느 쪽이든 시험이 먼저다 |
| 5 | C1 | B4 | 송신 루프는 고쳐졌고 지표와 회귀 시험이 남았다. 지표가 있어야 고쳐졌음을 안다 |
| 6 | C3 | C1 | 종료 순서는 고쳐졌고 결과 판정이 남았다. 33장의 훈련이 통과 기준이 된다 |
| 7 | C2 | B1, B2 | 돈이 걸려 있어 가장 신중해야 한다. 앞의 시험들이 안전망이다 |
| 8 | C4 | C2 | 샤딩 이전에 거래가 먼저 단단해야 한다 |

---

## 36.7 이 저장소를 읽을 때 가져갈 사고방식 열 가지

약점의 목록은 이 저장소에서만 쓸모가 있다. 아래 열 가지는 **다른 저장소에서도 쓰는 읽는 방법**이다. 각각 이 책의 어느 사례에서 나왔는지를 함께 적었다.

**1. 실패 경로부터 읽는다.** 정상 경로는 누구나 쓰고 누구나 시험한다. 10장이 적은 대로 상용 서버의 품질은 정상 경로가 아니라 실패 경로에서 갈린다([10장 10.1](../part3-entry/ch10-gateway-field-entry.md)). 함수를 읽을 때 첫 질문은 "이 호출이 실패하면, 시간 초과하면, 응답이 사라지면 어디까지 되돌려지는가"다. 36.4.3절 ③의 두 함수가 이 읽기의 교재다. 수신 쪽 `HandleClientPacketAsync`는 실패 경로를 쓴 코드였고, 송신 쪽 `SendOutboundAsync`는 (고치기 전에는) 정상 경로만 쓴 코드였다. 같은 파일에서 한눈에 구별됐고, 저장소는 송신 쪽에 같은 처리를 더하는 것으로 고쳤다.

**2. 불변식을 찾는다.** "이 값은 언제나 이렇다"를 한 문장으로 적어 본다. 이 저장소의 불변식은 이런 것들이다. 한 캐릭터의 writer는 한 번에 하나다. `OwnerEpoch`는 단조 증가한다. 영수증 키 하나는 한 번만 반영된다. 서버가 아는 시야 집합과 클라이언트가 아는 집합은 같다. 약점은 **불변식이 두 곳에 걸쳐 있을 때** 생겼다(한도 40과 30). 반대로 불변식을 **원자 연산 한 번**에 담은 곳은 막혔다. 29장의 "막힘 6건"이 전부 그런 곳이다. 새 기능을 읽을 때 "이 기능의 불변식은 무엇이고, 그것을 지키는 한 줄은 어디인가"를 먼저 찾는다.

**3. 주석을 의심한다.** 주석과 문서는 규칙의 사본이고, 코드가 바뀌면 사본이 낡는다. 이 책이 본 사례를 하나만 들면, 주석은 "기본 종료 시한 5초"라고 적었고 .NET 10의 실제 기본값은 30초였다([25장 25.7.4](../part6-concurrency/ch25-async-task-cancel.md)). 그렇다고 "코드가 언제나 맞다"고 쓰지도 않는다. 문서가 맞고 코드가 틀린 일도 있었다(문서가 적은 "오름차순으로 잠근다"는 말을 코드가 지키지 못했다, [28장 28.3.12](../part6-concurrency/ch28-transaction-idempotency.md)). 그래서 **주석을 믿고 읽기를 시작하되, 결정에 쓰기 전에 한 번 실행해서 확인한다.** 어긋남을 찾으면 그 자리에서 표에 적는 것을 습관으로 한다. 이 책의 각 장이 "문서와 코드가 어긋나는 곳" 표를 가진 이유다.

**4. 숫자는 조건과 함께 기억한다.** "1,000명에서 p50 112ms"는 한 머신에서 루프백으로 20분간 걷고 때리는 봇이 Debug 빌드와 SQLite 위에서 낸 값이다(36.5.4절). 숫자만 기억하면 거짓이 된다. 같은 읽기 복제 지연이 문서에서는 p50 0.38ms·p95 0.55ms·max 10.42ms였고, 30장에서는 0.54·2.34·9.85ms(49표본), 31장에서는 0.44·2.11·51.16ms였다. 가운데 값은 같은 자릿수이고 꼬리가 다르다. 어느 쪽도 틀리지 않았고, 조건과 표본이 다를 뿐이다. 그리고 숫자가 **도구의 고정 비용과 비슷하면 의심**한다. [겪은 실패](../../docs/lessons-learned.md) 11절의 190ms가 그렇다.

**5. 버려도 되지만 세어 둔다.** 버리는 자리마다 "누가 그 사실을 알 수 있는가"를 묻는다. 지표 이름이 있다는 것과 지표가 오른다는 것은 다르다. 한 번은 일부러 넘치게 해서 본다. 게임 로그가 이 가르침의 반례이자 교재다(36.3.2절).

**6. 규칙은 한 곳에 둔다. 두 곳이면 이어 붙인 시험으로 묶는다.** 한도 40과 30, SQL 문자열과 식별자 목록, 재개 유예의 세 사본이 같은 모양이다. 두 숫자를 묶는 시험 한 줄(`SessionRateLimiterTests`)이 저장소에 들어오기 전에는 부품마다의 시험이 둘 다 통과했다는 사실이 이 원칙의 증명이다. 35장이 복사본에 쓴 합성 시험은 고치기 전 코드에서 실제로 빨갰다.

**7. 통과를 의심한다.** 시험이 녹색인 것과 방어가 살아 있는 것은 다르다. 한 줄을 지워 보고 시험이 빨개지는지 보면(변이) 안다. 35장의 실험에서 `RecordInput` 호출을 지워도 (당시) 192건이 통과했다(지금은 시험이 막는다). 가짜는 진짜보다 관대하고, 정기적으로 돌지 않는 검사는 실패해도 방치된다(PostgreSQL 계약 검사. 지금은 고쳐졌고 예약 작업 스크립트가 있으나 알림은 없다). [지침](../../AGENTS.md)의 질문이 여기서도 쓰인다. **"이걸 지우면 어떤 실제 버그를 놓칠까?"**

**8. 상태의 주인을 먼저 묻는다.** 주인을 늦게 정하면 반드시 두 벌이 생긴다([겪은 실패](../../docs/lessons-learned.md) 3절). 이 책의 약점 가운데 상태가 두 벌인 곳은 이렇다. 정산 실패 뒤의 Field 골드와 DB 골드, Field의 파티 사본과 Redis의 파티, NPCServer의 위치와 Field의 스폰 좌표다.

**9. 응답이 사라진다고 가정한다.** 서버 쪽에 멱등 장치를 만든 날 호출하는 쪽의 코드도 같은 날 확인한다. 같은 요청에 같은 키를 쓰는가, 응답이 안 오면 무엇을 하는가를 본다. 36.3.3절의 그림이 한 장면이다. DB는 완벽했고 Field가 그것을 쓰지 않았다.

**10. 못 한 것을 적는다.** 이 저장소의 가장 좋은 습관이 이것이다. [AGENTS.md](../../AGENTS.md)가 "못 한 것은 감추지 않고 이유와 함께 문서에 남긴다"고 적었고, [겪은 실패](../../docs/lessons-learned.md) 8절의 후일담이 보여 준다. 그만둘 때 "왜 그만두는지"와 "다시 하려면 무엇을 해야 하는지"를 함께 적어 두면, 그것이 다음 사람의 착수 문서가 된다. 이 책도 같은 약속을 지켰다. 확인되지 않은 것은 [도출]이라고 적고, 고치지 못한 것은 이유와 함께 남겼다. 이 책이 쓰일 수 있었던 것은 저장소가 먼저 적어 두었기 때문이다.

한 가지를 덧붙인다. **약점을 찾는 것과 약점을 쓰는 것은 다르다.** 이 책은 보안 약점을 방어 관점에서만 적었다. 무엇이 비어 있는지와 어느 방향으로 막을지만 적고, 어떻게 악용하는지는 적지 않았다. 코드를 읽으며 약점을 찾는 습관은 가져가되, 찾은 것은 고치는 쪽으로 쓴다.

---

## 36.8 책 전체를 한 장으로

### 36.8.1 한 번의 여정으로 보는 지도

이 책은 요청 하나가 지나는 길을 따라 쓰였다. 로그인에서 시작해 필드에 서고, 움직이고, 싸우고, 저장하고, 끝낼 때까지다. 뒤쪽 부는 그 길을 받치는 것(동시성, 운영, 보안, 검증)이다.

```mermaid
flowchart TB
  A["7~8장<br/>계정과 캐릭터"] --> B["9장<br/>티켓과 lease"]
  B --> C["10~11장<br/>입장과 세션"]
  C --> D["12~13장<br/>틱과 상태"]
  D --> E["14~16장<br/>이동 예측 시야"]
  E --> F["17~18장<br/>NPC 전이 저장"]
  F --> G["19~23장<br/>전투와 콘텐츠 데이터"]
  G --> H["24~29장<br/>스레드와 일관성"]
  H --> I["30~33장<br/>DB 확장 관측 배포"]
  I --> J["34~35장<br/>보안과 검증"]
  J --> K["36장<br/>돌아보기"]
```

### 36.8.2 장별 한 줄 요약

1~6장은 이 장을 쓰는 시점에 아직 쓰이는 중이라 목차 기준으로 한 줄만 적는다.

| 부 | 장 | 한 줄 | 가져갈 것 |
| --- | --- | --- | --- |
| 1부 시작하기 | [1장](../part1-start/ch01-welcome.md) | 프로젝트를 둘러보고 서버를 띄워 본다 | 읽는 순서와 "직접 해 보기" 약속 |
| | [2장](../part1-start/ch02-server-basics.md) | 서버 권위, TCP, 틱, 지연이 왜 설계를 지배하는가 | 클라이언트를 믿지 않는 이유 |
| | [3장](../part1-start/ch03-architecture.md) | 여섯 서버의 책임과 데이터 소유 | 상태의 주인이 곳곳에 정해져 있다 |
| 2부 통신의 기초 | [4장](../part2-network/ch04-packets.md) | 패킷 헤더, ID 대역, 직렬화, 호환성 | 모양이 어긋나면 조용히 버려진다 |
| | [5장](../part2-network/ch05-connection-crypto.md) | 연결, 프레이밍, 서버 간 TLS 지문, 클라이언트 구간 암호화 | 암호화는 두 지점에만 있다 |
| | [6장](../part2-network/ch06-shared-libraries.md) | 공통 라이브러리 지도 | 의존 방향이 한쪽이다 |
| 3부 입장까지 | [7장](../part3-entry/ch07-login-account.md) | 계정 생성·로그인·토큰 | 한 요청을 두 계층이 읽으면 같은 값인지 확인한다 |
| | [8장](../part3-entry/ch08-world-character.md) | 월드·캐릭터 생성과 멱등 영수증 | 응답 유실은 재시도 키가 이어 준다 |
| | [9장](../part3-entry/ch09-redis-ticket.md) | Redis의 티켓·토큰·계정 lease와 Lua | 판정은 원자 연산 한 번에 |
| | [10장](../part3-entry/ch10-gateway-field-entry.md) | Gateway 접속과 Field 입장 | 붙잡은 것은 실패 경로에서 회수한다 |
| | [11장](../part3-entry/ch11-session-lifecycle.md) | 재접속·인계·대기열 | 시계가 여럿이면 문서에 적는다 |
| 4부 필드 | [12장](../part4-field/ch12-tick-loop.md) | 50ms 고정 틱 루프 | 예산은 대부분 비어 있고 병목은 구조다 |
| | [13장](../part4-field/ch13-player-world-model.md) | 월드 상태와 직렬 실행 | 한 번에 하나만 만진다. 경계의 예외를 찾는다 |
| | [14장](../part4-field/ch14-map-movement.md) | 맵·타일·충돌·입력 검증 | 걸음이 벽보다 크면 통과한다 |
| | [15장](../part4-field/ch15-client-prediction.md) | 예측·보정·보간 | 식이 같아야 보정이 보이지 않는다 |
| | [16장](../part4-field/ch16-aoi.md) | AOI와 delta 전송 | "보냈다"는 기억은 틀릴 수 있다 |
| | [17장](../part4-field/ch17-npc.md) | NPC와 맵 lease | 한 맵 한 주인은 약속이 아니라 장치여야 한다 |
| | [18장](../part4-field/ch18-transition-leave-save.md) | 전이·퇴장·저장 | 마지막 저장과 반납이 가장 중요한 한 줄 |
| 5부 콘텐츠 | [19장](../part5-content/ch19-combat-growth.md) | 전투·성장·보상 한 트랜잭션 | 보상 실패를 어디에 두는가 |
| | [20장](../part5-content/ch20-skills-buffs.md) | 데이터로 정의하는 스킬·버프 | 표가 통과시키는 값이 곧 서버가 받는 값이다 |
| | [21장](../part5-content/ch21-items-shop.md) | 아이템·인벤토리·상점 | 오류 번호도 계약이다 |
| | [22장](../part5-content/ch22-quest-trade-party-chat.md) | 퀘스트·거래·파티·채팅 | 상태의 주인에 따라 구조가 달라진다 |
| | [23장](../part5-content/ch23-data-pipeline.md) | 기획 데이터 파이프라인 | 검증은 로더보다 엄격해야 한다 |
| 6부 동시성 | [24장](../part6-concurrency/ch24-thread-model.md) | 스레드 모델: 상호 배제된 직렬 실행 | 단일 스레드가 아니라 한 번에 하나 |
| | [25장](../part6-concurrency/ch25-async-task-cancel.md) | async·취소·종료 | 취소와 종료는 부분 완료를 남긴다 |
| | [26장](../part6-concurrency/ch26-actor-queue-backpressure.md) | 액터형 큐와 배압 | 큐에는 상한과 지표가 함께 있어야 한다 |
| | [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md) | 단일 writer, lease, epoch | 토큰을 쓰는 대상이 검사한다 |
| | [28장](../part6-concurrency/ch28-transaction-idempotency.md) | 트랜잭션·멱등·동시성 제어 | 격리 수준에만 기대지 않는다 |
| | [29장](../part6-concurrency/ch29-concurrency-bugs.md) | 동시성 버그 열 유형과 사례 30건 | 사례를 유형으로 묶으면 리뷰 체크리스트가 된다 |
| 7부 운영 | [30장](ch30-db-layer-migration.md) | DB 계층·방언·마이그레이션 | 방언은 그 엔진에서 돌려야 안다 |
| | [31장](ch31-scale-out.md) | 채널·디스커버리·증설 판단 | 판단과 실행은 다르다 |
| | [32장](ch32-observability.md) | 로그·지표·추적·게임 로그 | 관측이 스스로 실패할 때를 안다 |
| | [33장](ch33-deploy-shutdown-backup.md) | 배포·정상 종료·백업과 복구 | 종료 순서는 오케스트레이션이다 |
| | [34장](ch34-security-cheat.md) | 신뢰 경계·입력 검증·치팅 | 방어는 겹치고, 경계 바깥을 본다 |
| | [35장](ch35-testing.md) | 다섯 층의 검증 | 통과는 방어가 살아 있다는 보증이 아니다 |
| | 36장(이 장) | 실패 지도, 남은 일, 상용과의 거리 | 같은 뿌리를 알아본다 |

### 36.8.3 한 문단으로 줄이면

이 책이 따라간 서버는 **상용의 구조를 거의 다 갖춘 학습용 서버**다. 서버 권위, 단일 writer, lease와 epoch, 멱등 영수증, 액터형 큐와 배압, 방언 계층, 정상 종료와 복구 훈련이 있다. 그 구조들이 **방어가 한 번의 원자 연산에 담긴 곳에서는 정확하게** 작동한다. 약점은 구조가 없어서가 아니라 구조 **사이의 조립**에 있다. 호출하는 쪽이 같은 키를 다시 쓰지 않는 곳, 두 한도가 서로 모르던 곳, 종료 스크립트가 기다리지 않던 곳, 버렸는데 세지 않는 곳이다. 이 가운데 한도와 종료 순서는 저장소가 이미 고쳤다. 그리고 검증은 자기가 보는 줄만 지킨다. 이 저장소는 그 약점을 감추지 않고 문서에 적는 습관을 가졌고, 그 위에서 이 책이 더 찾았다. **상용과의 거리는 구조의 거리가 아니라 운영과 검증의 거리다.** 그리고 그 거리는 줄일 수 있다. 36.6절의 열한 개 과제가 그 방법이다.

---

## 36.9 이 장이 단순화한 것, 확인하지 못한 것, 새로 찾은 것

### 36.9.1 학습용으로 단순화했거나 하지 않은 것

- **이 장은 새 실험을 하지 않았다.** 앞 장이 확인한 것만 모아 분류했다. 36.10절의 명령은 저장소의 현재 상태에서 몇 가지 정적 사실을 다시 확인한 것이다.
- **분류와 심각도는 필자의 판단이다.** 점의 개수나 영역별 줄 수로 저장소의 우열을 가리지 않는다.
- **약점 62건은 앞 장의 표를 접은 것이다.** 한 줄에 여럿이 합쳐진 것도 있다. 각 장의 원문에 더 많은 세부가 있다.
- **상용 비교는 일반적으로 알려진 방식**이다. 어떤 제품·프레임워크도 실행하거나 버전을 확인하지 않았다.
- **이 장 자체는 저장소의 파일을 수정하지 않았다.** 이 장의 제안(36.6절)은 모두 제안이다. 적용 여부는 저장소 주인이 정하며, 일부는 그 사이 저장소가 먼저 고쳤다.

### 36.9.2 이 장에서 새로 찾은 것

| # | 내용 | 확인 |
| ---: | --- | --- |
| 1 | `FieldOptions.ResumeGraceSeconds`는 검증에만 쓰이고 읽는 곳이 없다. 이름이 같은 `GatewayOptions.ResumeGraceSeconds`는 실제로 쓰이고(`FieldAdmissionProcessor.cs:217`, `:837`), 클라이언트는 60을 상수로 복제했다(`FieldScene.cs:82`). 한 설정의 세 사본 가운데 하나만 산다. 11장이 죽은 설정이라고 적은 것과 일치한다 | 직접 확인(`git grep`) |
| 2 | [겪은 실패](../../docs/lessons-learned.md) 5절은 `Validate()`가 "틀린 값이면 조용히 다르게 도는" 설정을 막으려고 있다고 적었다. 그런데 `GatewayOptions.FieldRenewConfirmationSeconds`는 `Validate()`가 값이 양수이고 `AccountLeaseSeconds`보다 작을 것을 강제하는데 **읽는 곳이 없다.** 검증이 죽은 설정을 살려 둔다 | 직접 확인 |
| 3 | 책이 처음 읽은 `HEAD`에서는 PostgreSQL 식별자 목록에 `LevelExp`·`NeedExp`가 없었고, 이동 한도는 40(Gateway)과 30(Field)이었다. 작업 트리에서는 둘 다 고쳐졌다. 목록 끝에 두 이름이 있고(`QuestRepository.cs:36-43`), 이동 한도는 Gateway `GatewayOptions.cs:93`이 30, Field `PlayerState.cs:13`의 `MaxInputsPerSecond`가 30이다 | 직접 확인 |
| 4 | 서버 코드에 맨 `catch { }`는 0건이다(`git grep`). [겪은 실패](../../docs/lessons-learned.md) 1절의 "없앴다"가 이 뜻으로는 맞다. 맨 `catch`는 `TestClient`에 4곳 남아 있다(한 곳은 다시 던지고, 세 곳은 원인을 버리고 화면 메시지만 낸다). 형식을 지정한 빈 `catch (X) { }`는 22곳이고 그중 3곳이 `RedisException`이다(8장의 캐시 코드). 22곳을 전부 읽지는 않았다 | 직접 확인(건수), 도출(의도) |
| 5 | 같은 `HandleClientPacketAsync`(수신)와 `SendOutboundAsync`(송신)가 한 파일에서 실패 경로를 다르게 다뤘다(송신 쪽은 이후 고쳐졌다). 앞 장들이 각자 본 것을 이 장이 같은 화면에 놓았다 | 직접 확인(코드) |
| 6 | [겪은 실패](../../docs/lessons-learned.md)의 13항목에는 **응답 유실·시간 가정·순서 가정**이 독립 항목으로 없다. 이 세 뿌리는 개발 중 겪은 기록이 아니라 이 책이 읽고 실험하며 찾은 것이 대부분이다. 문서에 항목으로 추가할 가치가 있다(제안) | 직접 확인(문서) |
| 7 | 같은 읽기 복제 지연이 문서 0.38/0.55/10.42ms, 30장 0.54/2.34/9.85ms(49표본), 31장 0.44/2.11/51.16ms로 적혔다. 가운데 값은 같은 자릿수이고 꼬리가 다르다 | 장 본문 대조 |
| 8 | 저장소가 적은 개발 순서(0·1단계 → 2단계 → 3·4단계 → 5·6단계 → 7단계)가 커밋 날짜와 제목에서 확인된다(`787ffee`, `4ee2e1b`, `9b07ed9`, `b9cda09`, `74dbd05`) | 직접 확인(`git log`) |
| 9 | `.cs` 파일 수가 8월 7일 96개, 9월 7일 끝 161개, 9월 11일 302개, 10월 22일 334개다. 늘어난 것의 대부분이 9월 7일~11일에 있다 | 직접 확인(`git ls-tree`) |

### 36.9.3 문서와 코드가 어긋나는 곳

앞 장들이 이미 찾은 것은 다시 쓰지 않았다. 이 장에서 새로 본 것만 적는다.

- **[상용과의 차이](../../docs/production-gap.md) 7절**은 "열지 않는 이유가 '구멍이 있다'에서 '운영이 없다'로 옮겨 갔다"고 적었다. 36.4절의 높음 21건 가운데 보안 S1~S3, 종료 O1, 일관성 C1~C8처럼 **구멍에 가까운 것**이 있었다. 36.5.2절에서 다루었다. 문서가 쓰일 때의 판단과 처음 읽은 시점의 코드가 달랐던 것이고, S1·S2·O1·C1~C4·C6·C7은 이후 고쳐졌고 S3·C5는 일부만 고쳐졌으며 C8은 종료 코드와 시간 초과 처리를 고쳤지만 실제 Redis 정지 재현은 하지 못했다.
- **[`docs/scale-out.md`](../../docs/scale-out.md) 349행**은 "SQLite·MySQL 8.0·PostgreSQL 18.6 계약 검사 전 항목 통과"를 적었다. 책이 처음 읽은 `HEAD`에서는 성립하지 않았다. 앞 장들이 `usage.md`와 런북 11절도 같은 문제로 짚었다. 식별자 두 개를 고친 지금은 이 서술이 다시 맞는다.
- **[겪은 실패](../../docs/lessons-learned.md) 5절**의 `Validate()` 설명은 위 표 2번과 어긋난다. 틀린 서술이 아니라 **적용 범위가 불완전**하다.
- **`GatewayServer/GatewayOptions.cs:87`의 주석**("Field 쪽 `ResumeGraceSeconds`와 뜻이 같지만 …")은 Field 쪽이 읽히지 않는 지금 낡았다.
- **[책 목차](../README.md)**는 36장에 "그림: 성숙도 지도"를 계획했다. 이 장은 성숙도를 한 축으로 매기는 대신 **영역 × 심각도의 남은 일 지도**와 **세 장부의 거리 표**로 바꿨다. 한 점수로 줄이면 "이 저장소는 70점"처럼 읽혀 이 장의 어조와 맞지 않아서다.

### 36.9.4 확인하지 못한 것

- **1~6장의 본문.** 이 장을 쓰는 시점에 쓰이는 중이라 읽지 않았다. 36.8절의 한 줄은 목차에 근거한다.
- **앞 장 숫자의 재측정.** 인용한 숫자는 해당 장의 원문과 대조했지만 다시 재지 않았다. 각 장의 조건을 따른다.
- **고친 뒤의 재실험.** 저장소가 고친 항목은 코드를 읽어 확인했고, 단위 193건·세 엔진 DB 계약 검사·구현 검사의 통과는 저장소 쪽 기록에 따른다. 33장의 접속자 4명 종료 비교처럼 장이 재현했던 실험은 고친 코드로 다시 돌리지 않았다.
- **PBKDF2의 "OWASP 권고 하한" 값.** 34장이 600,000회라고 적었고 7장이 "원문 대조 필요"라고 남겼다. 이 장은 외부 문서를 대조하지 않았다.
- **빈도.** 재현된 결함이 실제 운영에서 얼마나 자주 일어나는지는 어느 장도 재지 않았다.
- **상용 도구의 현재 동작.** 36.5.3절 표의 "상용에서는 보통"은 일반 지식이다.

---

## 36.10 직접 해 보기

이 절의 명령은 모두 **저장소를 읽기만 한다.** 파일을 바꾸지 않는다. 저장소 루트에서 실행한다. 이 장을 쓰며 실제로 돌려 본 출력이고, `git grep`은 추적하는 파일만 보므로 `bin`과 `obj`가 섞이지 않는다.

### 실습 1. 죽은 설정을 찾는다 [직접 실행]

```powershell
git grep -n "ResumeGraceSeconds" -- '*.cs'
git grep -n "FieldRenewConfirmationSeconds" -- '*.cs'
```

**관찰.** 첫 명령에서 `FieldServer/FieldOptions.cs`는 67행(선언)과 83행(`Validate`의 범위 검사)에만 나온다. 읽는 곳이 없다. 반면 `GatewayServer/Handlers/FieldAdmissionProcessor.cs`는 217·337·837행에서 같은 이름의 설정을 **읽는다.** `TestClient/Scenes/FieldScene.cs:82`에는 `const int ResumeGraceSeconds = 60`이 있다. 둘째 명령은 `GatewayOptions.cs`의 선언(74행)과 `Validate`의 조건(131행), 그리고 `tests/ImplementationChecks/Program.cs:947`의 설정 값 대입만 보여 준다. 서버 코드에서 읽는 곳이 없다.

**확인할 것.** 첫 명령 결과 11줄 중 어느 줄이 "읽는" 줄이고 어느 줄이 "선언·검증·주석"인지 나눠 본다. 읽는 줄이 있는 설정과 없는 설정을 한 문장으로 구별하자. 이것이 A1 과제의 첫 걸음이다.

### 실습 2. `catch`가 삼키는 곳을 센다 [직접 실행]

```powershell
git grep -nE 'catch\s*\{' -- '*.cs'
(git grep -nE 'catch \(\w+\) \{ \}' -- '*.cs' | Measure-Object -Line).Lines
(git grep -nE 'catch \(RedisException\) \{ \}' -- '*.cs' | Measure-Object -Line).Lines
```

**관찰.** 맨 `catch`는 네 줄이고 모두 `TestClient`다. `AssetLibrary.cs:53`은 정리하고 다시 던지고(`throw;`), 나머지 셋은 화면 메시지만 바꾼다. 형식을 지정한 빈 `catch`는 22곳이고 그중 3곳이 `RedisException`(`CharacterInfoService.cs`의 캐시 읽기·쓰기·삭제)이다.

**확인할 것.** 22곳 가운데 취소(`OperationCanceledException`)를 받는 곳과 그 밖의 것을 나눠 본다. "버려도 되는가"를 "세어 두는가"로 바꿔 읽어 보자(36.7절 5번).

### 실습 3. PostgreSQL 식별자 목록을 눈으로 본다 [직접 실행]

```powershell
git grep -n "LevelExp\|NeedExp" -- DBWorkerServer/QuestRepository.cs DBWorkerServer/CombatRepository.cs
git diff HEAD -- DBWorkerServer/QuestRepository.cs
```

**관찰.** `CombatRepository.cs`는 29행의 식별자 목록에 두 이름을 갖고 있고 54·334행의 질의에서 쓴다. `QuestRepository.cs`는 36~43행의 목록 **끝에** 두 이름이 있고 270행의 질의에서 쓴다. 둘째 명령은 `b0c0135` 이후 작업 트리에서 이 목록 끝에 `"LevelExp", "NeedExp"`가 더해진 한 줄 변경을 보여 준다(커밋된 뒤에는 `git log -p`로 본다). 36.4.3절 ①의 원인이 이렇게 닫혔다.

**확인할 것.** 목록에서 두 이름을 지우면 PostgreSQL에서 무엇이 달라질지 예측해 본다(28장이 같은 실패를 재현했다). **저장소를 고치지 말고 복사본에서** 해 본다면 B1 과제(목록의 완전성 시험)의 시작이다.

### 실습 4. 두 한도를 한 화면에 놓는다 [직접 실행]

```powershell
git grep -n "MoveInputRatePerSecond { get; set; }" -- GatewayServer
git grep -n "MaxInputsPerSecond" -- FieldServer tests
```

**관찰.** `GatewayOptions.cs:93`의 `= 30;`이 나오고, `PlayerState.cs`에서 `MaxInputsPerSecond = 30`의 선언(13행)과 사용(138행 `_inputCount > MaxInputsPerSecond`), `SessionRateLimiterTests.cs`에서 두 값을 비교하는 시험이 나온다. 36.3.6절의 사례가 이 한 화면으로 닫혔다. 고치기 전에는 40과 30이었다.

**확인할 것.** 이 두 값 사이의 관계가 문서에 적혀 있는가(`docs/network-protocol.md` 7절의 이동 한도가 30으로 적혀 있다). 시험이 두 값의 **크기만** 비교하므로 창의 모양(토큰 버킷 대 고정 창)이 같은지는 지키지 않는다는 점도 확인하자.

### 실습 5. 커밋 이력으로 저장소의 진화를 센다 [직접 실행]

```powershell
foreach ($c in 'a077314','8027ace','104cb53','b0c0135') { "{0} {1} {2}" -f $c, (git log -1 --format=%ad --date=short $c), (git ls-tree -r $c --name-only | Where-Object { $_ -like '*.cs' }).Count }
```

**관찰.** 네 줄이 `a077314 2026-08-07 96`, `8027ace 2026-09-07 161`, `104cb53 2026-09-11 302`, `b0c0135 2026-10-22 334`로 나온다. 36.2.2절의 그림과 같은 값이다.

**확인할 것.** `git log --format='%h %ad %s' --date=short`로 전체 38개 커밋의 제목을 읽고, 36.2.2절의 열 개 지점에 넣지 않은 커밋이 무엇인지 찾아 본다.

### 실습 6. 어긋남을 표로 정리하는 연습 [읽기 연습]

저장소 문서 한 편(예: [상용과의 차이](../../docs/production-gap.md) 1절)에서 "~했다"고 적은 서술 열 개를 골라 아래 표를 채운다. 이 책의 각 장이 한 일과 같다. 첫 두 줄은 이 장이 채운 예다.

| 문서의 서술 | 확인한 코드·실행 | 판정 |
| --- | --- | --- |
| `docs/scale-out.md` 349행: PostgreSQL 18.6 계약 검사 전 항목 통과 | `b0c0135`의 `QuestRepository.cs:36-43` 목록에 두 이름 없음(실습 3). 28·30·35장이 실패를 재현. 작업 트리에서는 두 이름이 더해짐 | 처음 읽은 `HEAD`에서는 성립하지 않았고 고친 뒤에는 성립 |
| `docs/lessons-learned.md` 5절: `Validate()`가 틀린 설정을 막는다 | `FieldRenewConfirmationSeconds`는 검증하지만 읽는 곳이 없음(실습 1) | 불완전 |
| (이어서 열 개를 채운다) | | |

### 도전 과제

1. 한 장을 골라 36.3절 표처럼 **자기 뿌리 지도**를 그린다. 그 장의 "약점" 절의 각 항목이 여섯 뿌리 중 어디에 속하는지, 어디에도 안 속하는지 적는다. 안 속하는 것이 있으면 일곱 번째 뿌리의 후보다.
2. 36.6절의 중급 과제(B1~B4)에서 **남은 부분** 가운데 하나를 **저장소의 복사본에서** 한다. 먼저 실패하는 시험을 만들고 그 빨간 출력을 기록한 뒤 고쳐서 녹색을 기록한다. 이 책이 한 일과 같은 방식이다.
3. [겪은 실패](../../docs/lessons-learned.md)에 이 장의 세 뿌리(응답 유실·시간 가정·순서 가정)를 **항목으로** 추가하는 초안을 쓴다. 형식은 문서의 규약(무엇이 일어났나 / 왜 그랬나 / 무엇을 바꿨나 / 다음에 어떻게 알아챌까)을 따른다. "무엇을 바꿨나"는 아직 바꾸지 않았으니 "무엇을 바꿔야 하는가"로 적는다.

---

## 36.11 정리와 책을 마치며

이 장이 한 일을 한 줄씩 줄인다.

- **실패는 여섯 뿌리로 묶인다.** 조용한 실패, 응답 유실과 재시도, 시간·시계 가정, 순서 가정, 한 규칙의 두 사본, 검증이 못 보는 곳. 점은 7~35장 어디에나 있다.
- **약점은 62건으로 집계했고 일곱 영역에 있다.** 높음 21건 가운데 18건이 재현이다. 여러 장이 따로 확인한 결함이 여섯이다(PostgreSQL 퀘스트 완료, 배포 종료 저장 실패, 이동 한도 40 대 30, 게임 로그 소실, 링크 송신 루프, 파티 `Join`). **그 뒤 저장소가 62건 전부에 손을 대, 47건을 완전히 고치고 15건을 일부 고쳤다. 손대지 않고 열려 있는 것은 없다.** 여섯 모두 고쳐졌고 게임 로그는 크래시 때 줄 소실(M6)만 남았다. 보안 ★★★ 네 가지(토큰 해시, 키 분리, Redis 값 서명, 버프 상한)는 로그아웃·수명 설정과 키 회전 겹침·방송 재생 방지까지 더해 고쳤고, 서명하지 않는 Redis 값(S3)과 서버 간 TLS의 강제 범위(S4) 같은 한계가 남았다.
- **방어는 한 번의 원자 연산에 담긴 곳에서 정확하다.** 약점은 구조 사이의 조립(호출하는 쪽, 두 한도 사이, 종료 순서, 버린 수 세기)에 있다.
- **상용과의 거리는 세 칸이다.** 의도적으로 하지 않은 것, 하려 했으나 못 했던 것, 이 책이 새로 발견한 것. 세 번째 칸이 고칠 일이다. 거리는 구조가 아니라 **운영과 검증**에 있다.
- **학습 과제는 세 계단이다.** 초급(죽은 설정 정리, 문서 정정), 중급(식별자 목록 완전성 시험, `MovementBlocked` 복구, 남은 데이터 검증 보강, 게임 로그의 버린 수 세기), 고급(송신 루프 지표와 회귀 시험, 거래 정산, 종료 결과 판정, 샤딩 0번 작업). 앞의 둘은 저장소가 일부를 먼저 했으므로 남은 부분만이다.
- **사고방식은 열 가지다.** 실패 경로부터 읽기, 불변식 찾기, 주석 의심하기, 숫자는 조건과 함께, 버려도 세어 두기, 규칙은 한 곳에, 통과를 의심하기, 상태의 주인 먼저, 응답은 사라진다고 가정하기, 못 한 것을 적기.

책을 마치며 한 가지를 정직하게 적는다. 이 저장소는 **완성된 상용 서버가 아니다.** 그리고 **쓸 만하지 않은 예제도 아니다.** 그 사이 어디쯤에서, 어디가 어떻게 다른지 근거와 함께 말할 수 있는 학습 프로젝트다. [상용과의 차이](../../docs/production-gap.md)가 마지막에 적은 문장이 이 책의 마지막 문장이어도 좋다. **구조가 같다는 것과 서비스할 수 있다는 것은 다르다.** 이 책이 더한 것은 그 선이 있는 자리를 이제 장마다의 근거로 조금 더 정확히 말할 수 있다는 것이다.

신입 서버 개발자가 이 책에서 가져가야 할 것은 이 저장소의 약점 목록이 아니다. 요청 하나가 어느 서버·스레드·저장소를 지나는지 스스로 따라가는 눈, 그 길에서 실패가 어디서 생기고 어디서 사라지는지 보는 눈, 그리고 읽고 확인한 것과 추측한 것을 구분해서 적는 습관이다. 다음에 모르는 서버 코드를 열 때 첫 질문으로 "이 호출이 실패하면 무엇이 남는가"를 던질 수 있다면, 이 책은 할 일을 했다.

본문은 여기서 끝난다. 이어지는 부록(용어집, 패킷 ID 표, 설정 항목 표, 코드 읽기 지도)이 이 책의 용어와 파일을 다시 찾는 도구가 되어 줄 것이다.

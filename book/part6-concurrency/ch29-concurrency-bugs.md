# 29장 동시성 버그 사례와 검증

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 6부(멀티스레드와 일관성)의 마지막 장이다. 24~28장은 "어떻게 지키는가"를 설계 쪽에서 보았다. 이 장은 거꾸로 **"어떻게 깨졌는가"**를 모은다. 7~27장을 쓰면서 장마다 찾은 동시성·일관성 버그와 약점, 그리고 저장소의 커밋 이력에서 실제로 고친 버그를 **열 가지 유형**으로 다시 분류한다. 같은 유형을 코드 리뷰에서 알아보는 체크리스트, 재현 도구, 이 저장소의 검증 계층(단위·구현 검사·DB 계약 검사·종단 검사·부하)이 **어느 유형을 잡고 어느 유형을 못 잡는지**의 지도를 만든다. `async`와 취소의 세부는 [25장](ch25-async-task-cancel.md), 트랜잭션과 멱등의 세부는 [28장](ch28-transaction-idempotency.md)이 맡으므로 여기서는 링크로 넘긴다.

**먼저 알고 오면 좋은 것**: 상태를 한 번에 하나의 실행만 만진다는 원칙([24장](ch24-thread-model.md)), 명령 큐와 배압([26장](ch26-actor-queue-backpressure.md)), writer lease와 `StateVersion`([27장](ch27-single-writer-lease-epoch.md)). 이 장은 그 장들의 실험 결과를 많이 가져다 쓰지만 사실관계는 각 장에서 확인된 것만 쓰고, 이 장에서 새로 한 일은 "직접 실행"이라고 따로 밝힌다.

**이 장을 읽고 나면** 다음을 스스로 할 수 있다.

1. 동시성 버그를 열 가지 유형으로 나누고, 유형마다 **어떤 가정이 깨졌는지** 한 문장으로 말한다.
2. 이 저장소에서 나온 사례 30건이 어느 유형이고, 그중 **고친 것·설계가 막고 있는 것·아직 열려 있는 것**이 무엇인지 안다.
3. 저장소의 커밋 이력에서 고쳐진 버그 네 건을 diff로 따라가며 "증상 → 원인 → 고침 → 고친 뒤에도 남은 것"을 설명한다.
4. 신입이 짜 온 코드를 리뷰할 때 쓰는 동시성 체크리스트를 쓰고, 드문 버그를 **결정적으로 재현**하는 도구 여섯 가지를 고른다.
5. 이 저장소의 검증 다섯 계층이 열 유형 가운데 어디를 잡고 어디를 못 잡는지 표로 말하고, **아직 없는 시험** 가운데 만들 가치가 있는 것을 가려낸다.

---

## 29.1 이 장에서 풀 문제

### 29.1.1 동시성 버그는 시험을 통과한다

이 저장소에서 `dotnet test tests/UnitTests/UnitTests.csproj`를 돌리면 단위 시험 192건이 약 0.7초에 모두 통과한다(이 장을 쓰며 직접 실행, 2026-10-22. 그 뒤 이동 한도를 잇는 시험 1건이 늘어 지금 저장소는 193건이다). 그런데 같은 저장소에서 24장은 닫힌 세션이 레지스트리에 영영 남는 것을 재현했고, 26장은 정상 입력이 영구 차단되는 값의 어긋남을 재현했고, 27장은 응답 한 번의 유실이 영구 충돌이 되는 것을 재현했다. 시험이 틀려서가 아니다. **동시성 버그에는 "시간"이라는 입력이 하나 더 있기 때문이다.**

| | 보통 버그 | 동시성 버그 |
| --- | --- | --- |
| 입력 | 인자와 상태 | 인자와 상태와 **두 실행의 끼어드는 순서** |
| 재현 | 같은 입력이면 매번 | 같은 입력이어도 가끔(순서가 맞아야 일어난다) |
| 시험이 하는 일 | 입력을 고정해 부른다 | 보통은 **순서까지 고정**해 버려 끼어들기가 일어날 자리가 없다 |
| 증상 | 예외, 틀린 값 | 예외가 없다. 값이 "그럴듯하게" 틀리거나, 한참 뒤에 다른 곳에서 터진다 |
| 로그 | 스택 트레이스가 범인을 가리킨다 | 로그가 없거나, 사건 순서를 재구성해야 한다 |

마지막 두 줄이 비용이다. `docs/lessons-learned.md`의 1절은 이 프로젝트에서 시간을 가장 많이 먹은 결함이 **하나도 예외 없이 오류를 내지 않는 결함**이었다고 적는다([겪은 실패와 그 원인](../part7-operations/ch36-failures-vs-production.md)). 터지는 버그는 스택 트레이스가 범인을 가리키지만 조용한 버그는 "왜인지 화면이 비어 있다"에서 출발해야 한다. 동시성 버그는 조용한 버그의 대표 종류다.

### 29.1.2 풀어야 할 네 질문

- **분류**: 겉으로 달라 보이는 버그들(유령 세션, 파티 명단 누락, 포털에서 얼어붙음)을 같은 이름으로 부를 수 있는가. 이름이 같으면 고치는 방법과 막는 방법도 같아진다.
- **발견**: 코드를 읽는 사람이 어떤 모양을 보고 "여기가 위험하다"고 알아채는가. 이 장은 그것을 질문 목록으로 만든다.
- **재현**: 가끔만 일어나는 버그를 어떻게 **매번** 일어나게 만드는가.
- **검증**: 이 저장소가 가진 시험과 검사는 어떤 유형에 빨간불을 켜고 어떤 유형 앞에서는 파란불인 채로 있는가.

> **앞 장 요약 (24~28장)**: 24장은 "단일 스레드"가 아니라 **상호 배제된 직렬 실행**이 정설이며, 안전의 근거는 스레드 수가 아니라 직렬성이라고 정리했다([24.2.5](ch24-thread-model.md)). 25장은 `await` 한 줄이 상태를 바꾸는 틈을 만들고 취소가 부분 완료를 남길 수 있음을 보였다. 26장은 큐 상한과 거절 정책, 그리고 큐가 가득 찼을 때 응답이 조용히 사라지는 자리를 보였다. 27장은 락을 쥔 프로세스가 멈췄다 깨어나도 DB가 낡은 쓰기를 거절하는 펜싱을 보였다. 28장은 영수증과 트랜잭션으로 재시도를 안전하게 만드는 법을 다룬다. 이 장은 그 방어들이 **뚫린 자리**를 한곳에 모은다.

---

## 29.2 큰 그림

### 29.2.1 모든 동시성 버그의 뼈대: 가정과 틈

동시성 버그는 한 문장으로 줄일 수 있다.

> **한 실행이 세운 가정을, 다른 실행이 틈에서 깨뜨린다.**

"가정"은 코드에 쓰여 있지 않은 믿음이다. 틈은 두 줄 사이, 또는 `await` 앞뒤, 또는 확인과 사용 사이다. 이 저장소에서 나온 버그를 모두 늘어놓고 **어떤 가정이 깨졌는가**로 묶으면 네 갈래가 된다.

| 깨진 가정 | 쉬운 말로 | 해당 유형 |
| --- | --- | --- |
| **값을 믿었다** | 내가 읽은 값은 아직 맞다. 내 사본은 원본과 같다 | 1 경쟁 조건, 3 읽기-수정-쓰기, 9 상태 불일치 |
| **순서·시각을 믿었다** | 이벤트는 내가 생각한 순서로 온다. 시계는 내 생각대로 흐른다 | 2 순서 가정, 5 시계·시간 |
| **한 번·끝까지를 믿었다** | 이 호출은 한 번만 간다. 잡은 것은 내가 돌려준다. 끝나는 길도 안전하다 | 4 멱등·재시도, 7 자원 반납, 10 종료·취소 |
| **나만 쓴다·받아 준다를 믿었다** | 이 객체는 내 스레드만 만진다. 큐는 언제나 받아 준다 | 6 락·스레드 경계, 8 배압·큐 포화 |

![열 가지 유형을 네 가지 가정으로 묶은 지도. 유형마다 이 저장소의 사례 세 건과 처리 상태를 점으로 보인다](../images/ch29-taxonomy-map.svg)

그림의 점 색은 처리 상태다. 초록은 코드가 바뀐 것, 파랑은 설계가 이미 막고 있는 것, 빨강은 **아직 열려 있는 것**이다. 열 장의 카드 중 빨간 점이 압도적으로 많다는 것이 이 장의 현실 인식이다. 이 저장소는 학습용으로 상용 수준을 목표로 하지만, 찾은 약점이 다 닫힌 것은 아니다. 닫히지 않은 것은 감추지 않고 이유와 함께 적는다.

### 29.2.2 유형 열 가지 한 줄 정의

| 번호 | 유형 | 한 줄 정의 | 대표 증상 | 절 |
| ---: | --- | --- | --- | --- |
| 1 | 경쟁 조건 (check-then-act) | 조건을 확인한 뒤 행동하는 사이에 조건이 바뀐다 | 같은 일이 두 번 일어난다, 한 번만 일어나야 하는 것이 둘이다 | 29.3.1 |
| 2 | 순서 가정 위반 | 이벤트가 만들어진 순서대로 처리된다고 믿는다 | 닫힌 것이 열려 있다, 지운 것이 되살아난다 | 29.3.2 |
| 3 | 읽기-수정-쓰기 갱신 손실 | 읽은 값에 더해 통째로 쓰는 사이에 남이 쓴 것을 덮는다 | 명단·합계에서 몇 명이 사라진다 | 29.3.3 |
| 4 | 멱등·재시도·응답 유실 | 응답이 사라지면 같은 일을 다시 하거나, 다시 못 한다 | 이중 지출, 영구 충돌 | 29.3.4 |
| 5 | 시계·시간 가정 | 시각의 출처와 창(window)의 경계를 믿는다 | 정상 입력이 차단된다, 만료가 어긋난다 | 29.3.5 |
| 6 | 락 누락·스레드 경계 누출 | 한 스레드만 만지는 객체를 다른 스레드가 만진다 | 컬렉션이 깨진다, 가끔 예외 | 29.3.6 |
| 7 | 자원 누수·반납 누락 | 잡은 lease·슬롯·플래그를 돌려주지 않는 길이 있다 | 얼어붙는다, 자리가 안 난다 | 29.3.7 |
| 8 | 배압·큐 포화 | 큐가 차면 어떻게 되는지 정하지 않았거나 센 곳이 없다 | 소리 없이 사라진다, 한 번 막히면 안 풀린다 | 29.3.8 |
| 9 | 상태 불일치 | 같은 사실의 사본 둘(Field와 DB, 클라이언트와 서버)이 어긋난다 | 화면과 DB가 다르다 | 29.3.9 |
| 10 | 종료·취소 경로 | 정상 경로만 시험하고 끝나는 길의 중간 상태를 놓친다 | 저장 없이 종료, 부분 완료 | 29.3.10 |

유형 사이의 경계는 겹친다. (고치기 전의) 파티 `Join`은 3번이면서(읽기-수정-쓰기) 9번의 결과(역색인과 본문 불일치)를 낳는다. 분류는 **고치는 방법**이 같은 것끼리 묶는 도구이므로 한 사례를 대표 유형 하나에만 놓았고 겹치는 곳은 본문에서 밝힌다.

### 29.2.3 새로 나오는 말

| 용어 | 뜻 |
| --- | --- |
| 끼어들기(interleaving) | 두 실행의 명령이 시간 위에서 섞이는 방식. 가능한 섞임의 수가 폭발적이라 시험으로 다 못 본다 |
| check-then-act | "확인하고 행동한다"는 두 줄. 두 줄이 한 동작으로 묶여 있지 않으면 경쟁 조건 |
| 갱신 손실(lost update) | 둘이 같은 값을 읽고 각자 고쳐 쓰면 나중에 쓴 쪽이 앞선 쪽의 결과를 지우는 것 |
| 불변식(invariant) | 항상 참이어야 하는 문장(예: 파티 본문의 명단과 색인이 같다). 동시성 버그는 불변식이 깨진 채로 보인다 |
| 유령 세션(ghost session) | 이미 닫혔는데 레지스트리에 남은 세션. [24.5.1](ch24-thread-model.md) |
| 고아(orphan) | 주인(Gateway) 없이 월드에 서 있는 캐릭터. 갱신해 주는 쪽이 없다 |
| 펜싱 토큰 | 낡은 쓰기를 거절하려고 쓰기마다 보내는 단조 증가 번호. [27장](ch27-single-writer-lease-epoch.md) |
| 결정적 재현 | 순서를 도구로 고정해 버그가 **매번** 나게 하는 것 |
| flaky | 같은 코드가 어떤 때는 통과하고 어떤 때는 실패하는 시험. 대개 순서를 고정하지 못한 시험이다 |

**확인 수준**은 앞 장들과 같은 네 단계로 적는다. **재현**은 실제 서버나 실제 클래스를 띄워 증상을 본 것, **실험**은 가짜 외부를 붙인 단위 수준 실행, **도출**은 코드 읽기로 추론했을 뿐 실행하지 않은 것, **커밋**은 저장소의 변경 이력이 그 버그가 있었고 고쳐졌음을 증언하는 것이다. 이 장에서 새로 실행한 것은 "직접 실행"이라고 적는다.

### 29.2.4 사례를 읽는 틀

사례마다 같은 다섯 칸으로 적는다.

1. **증상**: 사용자나 운영자가 보는 것.
2. **원인**: 어떤 가정이 어디서 깨지는가(코드 위치).
3. **재현**: 어떻게 보았는가(또는 못 보았는가).
4. **이 저장소의 방어·공백**: 이미 막은 곳과 비어 있는 곳.
5. **교훈**: 다음에 같은 모양을 알아보는 법.

### 29.2.5 사례 지도: 30건 한눈에

아래 표는 이 장이 다루는 사례의 목록이다. 출처는 사실관계가 확인된 장이고, 상태는 위 그림의 점과 같다(고침 / 막힘 / 남음).

| 유형 | 사례 | 출처 | 확인 | 상태 |
| --- | --- | --- | --- | --- |
| 1 | 거래 확정이 정산을 두 번 부른다 | 커밋 `a568a9d`, [22장](../part5-content/ch22-quest-trade-party-chat.md) | 커밋, 직접 실행(모형) | 고침 |
| 1 | 티켓 소비·계정 lease 획득을 Lua 한 번이 판정(GET 후 SET은 열 명 모두 성공) | [9장](../part3-entry/ch09-redis-ticket.md) 9.3.3, 종단 검사 | 나쁜 예는 재현, 방어는 종단 검사 | 막힘 |
| 1 | 여덟 writer가 같은 캐릭터를 동시에 acquire | [27장](ch27-single-writer-lease-epoch.md) 실험 E1 | 실험 | 막힘 |
| 2 | 접속·해제 이벤트가 뒤바뀌어 유령 세션 | [24장](ch24-thread-model.md) 24.5.1 | 재현 | 남음 |
| 2 | 입장 워커가 둘이라 Join/Leave가 갈림 | 24장 24.5.2 | 도출 | 남음 |
| 2 | 전이 중 세션이 끝나면 고아가 15초 서 있다 | [18장](../part4-field/ch18-transition-leave-save.md) 18.5.8 | 도출 | 남음 |
| 3 | 파티 `Join`의 갱신 손실 | 22장 22.5.5, 직접 실행 | 고치기 전 재현, 고친 뒤 구현 검사 | 고침 |
| 3 | 같은 `ExpectedVersion`의 겹친 저장 | 27장 실험 E5 | 실험 | 막힘 |
| 3 | 서로 다른 요청 둘이 같은 골드를 읽음 | [21장](../part5-content/ch21-items-shop.md) 21.4.2 | DB 계약 검사 | 막힘 |
| 4 | 저장 응답 유실 뒤 영구 `VersionConflict` | 18장 18.5.7, 27장 27.5.3 | 실험(가짜 DB, 진짜 DB 두 종류), 고친 뒤 단위 테스트 | 고침 |
| 4 | 상점 오류 번호가 섞여 이중 지출 | 21장 21.5.1 | 실험 | 고침(서버 번역 + 클라이언트 보수적 해석) |
| 4 | 같은 `RequestId`는 영수증이 재생 | 21장 21.4.1, DB 계약 검사 | DB 계약 검사 | 막힘 |
| 5 | Gateway 한도 40과 Field 창 30의 어긋남 | [26장](ch26-actor-queue-backpressure.md) 26.3.1 | 고치기 전 재현(실제 두 클래스) | 고침 |
| 5 | 시한만 지난 주인의 저장 거절 | 27장 27.5.5 | 실험 | 남음 |
| 5 | 만료를 DB 시각으로 판정 | 27장 27.3.2 | DB 계약 검사 | 막힘 |
| 6 | `RecordKill`이 루프 밖에서 `Queue`를 고침 | 24장 24.4.4, 13장, 직접 실행 | 재현 | 남음 |
| 6 | lease 갱신이 HTTP 스레드에서 월드를 고침 | 커밋 `a568a9d` | 커밋 | 고침 |
| 6 | `StatCatalog.Load`가 참조 둘을 따로 바꿈 | 24장 24.6.4 | 도출 | 남음 |
| 7 | 도착 Field가 없는 포털에서 얼어붙음 | 18장 18.5.9 | 재현 | 남음 |
| 7 | 도착지가 막혔을 때 전이를 접는다 | 커밋 `a568a9d` | 커밋 | 고침 |
| 7 | `JoinAsync`의 보상이 등록소 거절만 덮음 | [13장](../part4-field/ch13-player-world-model.md) | 도출 | 남음 |
| 8 | 링크 송신 루프의 침묵 | 24장 24.5.3, 26장 | 고치기 전 예외까지 재현, 이후 도출. 고친 뒤는 코드 읽기 | 고침 |
| 8 | `DropWrite`가 버린 수를 못 센다 | 26장 26.3.11 | 실험 | 고쳐짐(`Wait` + `TryWrite`, `GameLogQueueTests`) |
| 8 | 저장 폭주가 입장을 막음 | `docs/performance-baseline.md` 9절 | 부하 시험 | 고침 |
| 9 | 거래 정산 실패 뒤 Field 골드만 바뀜 | 22장 22.4.9 | 실험 | 고침 |
| 9 | 전이 중 갱신이 떠나온 Field의 "없음"으로 세션을 닫음 | 커밋 `b0c0135`, 18장 18.5.8 | 커밋 | 고침 |
| 9 | 클라이언트 이동 속도 상수와 서버 속도 | [15장](../part4-field/ch15-client-prediction.md) | 코드 비교 | 남음 |
| 10 | `RunTick`에 예외 처리가 없다 | [12장](../part4-field/ch12-tick-loop.md), 24장 24.5.5 | 도출 | 남음 |
| 10 | 취소한 퇴장이 저장·반납 없이 월드에서만 빠짐 | [25장](ch25-async-task-cancel.md) 25.7.3 W4 | 실험 | 남음 |
| 10 | Redis가 5초 넘게 멈추면 서버가 내려감 | 25장 25.7.3 W1 | 재현 | 남음 |

집계하면 30건 가운데 **고침 8건, 막힘 6건, 남음 16건**이다. 이 장을 쓸 때는 고침 5건, 막힘 6건, 남음 19건이었다. 그 뒤 저장소에서 파티 `Join`의 갱신 손실(3.1), 한도 40 대 30(5.1), 링크 송신 루프의 침묵(8.1) 세 건이 고쳐져 "남음"에서 "고침"으로 옮겼다. 본문은 이 세 사례를 고치기 전 증상과 고친 뒤 코드로 나눠 적는다. 막힘 6건은 모두 **판정을 원자 연산 한 번(DB 한 문장, Redis Lua 한 번)에 맡긴 곳**이다. 방어가 동시성 위에서 실제로 작동한다는 증거이고, 이 저장소에서 가장 값진 부분이다. 남음 16건은 대부분 **메모리 상태, 그리고 프로세스 사이의 약속(타이머, 큐, 링크, 클라이언트와 서버)**에 모여 있다. 원자 연산 하나로 줄일 수 없는 곳이 뚫린다는 뜻이다.

---

## 29.3 유형별 사례 따라가기

이 절은 열 유형을 하나씩 따라간다. 사례의 사실관계는 각 장에서 확인된 것만 쓰고, 코드는 지금 저장소의 파일에서 그대로 인용한다. 이 절에서 새로 실행한 것은 29.10에 모아 두었으므로 여기서는 결과만 가져다 쓰고 "직접 실행"이라고 표시한다.

### 29.3.1 유형 1. 경쟁 조건 (check-then-act)

**정의.** `if (조건) { 행동 }`에서 조건을 본 시각과 행동하는 시각 사이에 다른 실행이 조건을 바꾼다. 이 저장소처럼 "한 번에 하나씩" 도는 게임 루프(24장)에서도 일어난다. **`await`가 확인과 행동 사이에 끼면** 직렬 실행의 보호가 끊기기 때문이다. 확인은 루프 일감 하나, 행동은 `await` 뒤의 다른 일감이면 두 일감 사이에 다른 일감이 몇 개든 끼어들 수 있다([25.6.5](ch25-async-task-cancel.md)).

**사례 1.1. 거래 확정이 정산을 두 번 부른다 (고침, 커밋 `a568a9d`).**

- **증상.** 두 사람이 모두 확정하면 DBWorker에 정산 요청이 나간다. 정산은 DB 왕복이라 게임 루프 밖에서 기다린다. 그 사이 한쪽이 확정을 한 번 더 보내면(더블클릭, 재전송) 같은 거래의 정산 요청이 **한 번 더** 나간다.
- **원인.** `ApplyTradeCommand`는 루프 안에서 확정을 받고 양쪽 확정이 되었으면 세션을 돌려주어 정산하게 한다. 정산이 끝나서 세션을 지우기 전까지 `BothConfirmed`는 계속 참이다. 고치기 전의 코드는 이 줄이었다.

```diff
@@ -754,6 +754,7 @@ public sealed class FieldRuntime(AdmissionRegistry registry, FieldWorld world, A
         }
 
         if (!_trades.TryGetValue(characterId, out var trade)) { QueueTradeError(player, EconomyResult.NotFound); return null; }
+        if (trade.Settling) { QueueTradeError(player, EconomyResult.PartnerBusy); return null; }
 
         switch (command)
         {
@@ -779,7 +780,9 @@ public sealed class FieldRuntime(AdmissionRegistry registry, FieldWorld world, A
         }
 
         NotifyTrade(trade, EconomyResult.None, closed: false);
-        return trade.BothConfirmed ? trade : null;
+        if (!trade.BothConfirmed) return null;
+        trade.Settling = true;
+        return trade;
     }
 
     private void NotifyTrade(TradeSession trade, EconomyResult result, bool closed)
```
*`git show a568a9d -- FieldServer/World/FieldRuntime.cs`에서 변경 덩어리를 그대로 옮겼다(diff 형식, 줄 번호는 그 커밋 시점의 것)*

두 덩어리의 뜻은 이렇다. 아래 덩어리가 확정이 끝난 순간 세션에 "정산 중" 표시를 켜고, 위 덩어리가 표시가 켜져 있으면 어떤 명령도 받지 않는다. 지금 코드의 해당 줄은 다음과 같다.

```csharp
        if (!_trades.TryGetValue(characterId, out var trade)) { QueueTradeError(player, EconomyResult.NotFound); return null; }
        if (trade.Settling) { QueueTradeError(player, EconomyResult.PartnerBusy); return null; }
```
*`FieldServer/World/FieldRuntime.cs:756-757`*

```csharp
        NotifyTrade(trade, EconomyResult.None, closed: false);
        if (!trade.BothConfirmed) return null;
        trade.Settling = true;
        return trade;
```
*`FieldServer/World/FieldRuntime.cs:782-785`*

이 표시가 무엇을 막는지 세션 쪽 주석이 직접 적는다.

```csharp
    /// <summary>
    /// 양쪽 확정이 끝나 DBWorker 정산이 나간 상태. 정산은 루프 밖에서 끝나므로 그 사이 들어온
    /// 확정·제안을 받아 주면 같은 거래가 두 번 정산된다. 이 동안은 어떤 명령도 받지 않는다.
    /// </summary>
    public bool Settling { get; set; }
```
*`FieldServer/World/FieldContent.cs:22-26`*

```mermaid
sequenceDiagram
  autonumber
  participant R as 오른쪽 클라이언트
  participant L as 게임 루프
  participant T as TradeAsync
  participant D as DBWorker
  R->>L: Confirm (왼쪽은 이미 확정)
  L-->>T: 양쪽 확정이라 세션을 돌려줌
  T->>D: 정산 요청 (commandId는 호출마다 새로 만든다)
  R->>L: Confirm 한 번 더 (정산이 DB에서 도는 중)
  Note over L: 수정 전: BothConfirmed가 여전히 참이라 세션을 또 돌려줌<br/>수정 후: Settling이 참이라 PartnerBusy로 거절
  L-->>T: (수정 전만) 두 번째 정산 일감
  T->>D: (수정 전만) 두 번째 정산 요청
```

- **재현.** 코드를 고치기 전 상태는 저장소에 없으므로 실제 클래스로는 재현하지 못했다. 같은 구조를 **모형**으로 만들어 직접 실행했다(29.10 실습 1). 루프를 `Channel` 하나로 흉내 내고 정산을 `Task.Delay(100)`으로 흉내 낸 모형에서, 정산 중에 오른쪽이 확정을 한 번 더 보내면 `Settling` 보호가 없을 때 정산이 **2번**, 있을 때 **1번** 불렸다.
- **방어·공백.** DB 쪽은 이 중복을 **일부만** 막는다. 정산 요청의 `commandId`는 호출마다 `Guid.NewGuid()`로 새로 만들기 때문에(`FieldRuntime.cs:709`) 영수증이 두 번째 요청을 같은 요청으로 알아보지 못한다. 아이템이 걸린 거래라면 두 번째 정산이 "내놓은 아이템이 아직 본인 것인가" 검사에서 `NotFound`로 떨어진다. **아이템 없이 골드만 오가는 거래는 두 번째 정산을 막는 조건이 DB에 없어 보인다**(코드에서 도출. `EconomyRepository.cs:402-418`의 `TradeSideAsync`는 골드가 충분한지만 본다. 실행하지 않았다). 그리고 `Settling`은 이 한 곳의 문지기이고 이것을 시험하는 코드는 없다(29.7).
- **같은 틈이 낳는 둘째 문제(코드 도출).** `TradeAsync`는 정산 결과를 받은 뒤 `settle.RightGold - settle.LeftGold`로 골드 변화량을 계산한다(`FieldRuntime.cs:718-719`). `settle`은 **살아 있는 세션 객체**다. 고치기 전에는 정산이 도는 동안 한쪽이 `Offer`로 제안을 바꾸면 세션의 값이 바뀌고, DB는 요청 시점의 옛 제안으로 정산했는데 Field는 바뀐 제안으로 골드를 갱신했을 것이다.
- **교훈.** `await` 하나가 직렬 실행의 보호를 끊는다. 막는 방법은 둘이다. (a) **루프 안에서 "처리 중" 표시를 먼저 켜고** 밖으로 나간다(`Settling`). (b) 판정을 원자 연산에 맡긴다. 그리고 `await` 뒤에서 **살아 있는 객체를 읽지 말고** 요청 시점의 사본을 쓴다.

**사례 1.2. 계정 lease를 GET 후 SET으로 잡으면 (재현한 나쁜 예, 막혀 있음).** 9장 9.3.3절은 같은 계정을 두 Gateway가 동시에 잡으려는 상황을 `redis-cli` 열 개로 재현했다. "키가 있나 보고(`GET`) 없으면 쓴다(`SET`)"로 짠 경우 **열 명 모두** 성공했다고 믿었고 키에는 마지막에 쓴 한 명만 남았다. 이 저장소는 판정을 Lua 한 번에 묶어서 같은 실험에서 정확히 한 명만 성공했다. 종단 검사의 "같은 티켓을 두 Gateway에 동시에"(`tests/EndToEndChecks/Program.cs:1080-1108`)가 실제 서버에서 이를 확인한다.

**사례 1.3. 여덟 writer가 같은 캐릭터를 동시에 acquire (막혀 있음).** 27장 실험 E1은 여덟 writer가 같은 캐릭터를 동시에 acquire하는 것을 30번 되풀이해 **라운드마다 성공이 정확히 1**임을 SQLite와 PostgreSQL 18.6에서 확인했다. 판정이 `UPDATE ... WHERE (OwnerId IS NULL OR 시한 지남)` 한 문장이어서다.

**이 유형의 공통점.** 막힌 사례(1.2, 1.3)는 판정이 **원자 연산 하나**이고, 뚫렸던 사례(1.1)는 판정이 **두 일감에 걸쳐** 있었다. 리뷰에서 `await`를 보면 "이 `await` 앞에서 확인한 것이 뒤에서도 참인가"를 묻는다.

### 29.3.2 유형 2. 순서 가정 위반

**정의.** "이벤트 A가 이벤트 B보다 먼저 처리된다"를 보증하는 장치가 없는데 그렇게 믿는다. 이벤트가 서로 다른 스레드에서 오면 도착한 순서와 처리된 순서가 다르다.

**사례 2.1. 접속·해제 이벤트가 뒤바뀌어 유령 세션 (재현, 남음).**

- **증상.** 이미 닫힌 세션이 Gateway의 `ClientConnectionRegistry`에 영영 남는다. 접속 수 지표가 실제보다 크다.
- **원인.** SuperSocketLite의 접속 이벤트와 해제 이벤트는 기본값에서 서로 다른 풀 스레드로 던져진다. `Unregister`가 먼저 실행되면 지울 것이 없어 아무 일도 안 하고, 곧이어 `Register`가 닫힌 세션을 등록한다.

```csharp
    public void Register(ClientSession session)
        => _sessions[session.SessionID] = new Entry(session, DateTime.UtcNow);

    public void Unregister(string sessionId) => _sessions.TryRemove(sessionId, out _);
```
*`GatewayServer/Networking/ClientConnectionRegistry.cs:27-30`*

- **재현.** 24장 24.5.1은 같은 구성의 서버에 16개씩 병렬로 1,500번 접속해 패킷 하나를 보내고 즉시 RST로 닫았다. 세 번 돌려 **닫힌 세션이 레지스트리에 70개, 91개, 23개** 남았고, `SyncSessionConnectedEvent = true`를 주면 0이었다. 극단적인 접속이라 실제 빈도는 훨씬 낮다는 단서가 붙어 있다. 이후의 연쇄(로그인과 겹치면 주인 없는 캐릭터가 월드에 남음)는 도출이다.
- **직접 실행(모형).** 이 장은 같은 구조의 모형에서 해제가 접속보다 **먼저 실행되도록 순서를 일부러 뒤집어**(지연 주입) 1,000건을 돌렸다. 고치기 전 구조는 1,000개가 남았고, "이미 닫힌 세션 번호를 기억해 두었다가 `Register`가 거절하는" 수선(묘비, tombstone)을 얹은 구조는 0개였다(29.10 실습 3).
- **방어·공백.** 이 순서를 검사하는 시험이 없다. 풀에서 두 이벤트가 겹쳐야 일어나서 단위 시험으로 만들기 어렵다.
- **교훈.** **순서에 기대지 말고 상태에 기대라.** "이 세션 번호는 이미 닫혔다"는 사실을 기억해 두면 어느 순서로 와도 같은 결과가 된다. 이 저장소에도 같은 발상의 방어가 있다. 캐릭터 목록 캐시의 세대 번호(`_cacheGenerations`)는 "느린 조회가 끝나기 전에 삭제가 먼저 끝난" 경주를 세대 비교로 막고, 이를 지연 주입으로 시험한다(`tests/ImplementationChecks/Program.cs:869-904`).

**사례 2.2. 입장 워커가 둘이라 Join과 Leave가 갈린다 (도출, 남음).** `FieldAdmissionProcessor`의 주석은 "한 세션의 일들은 들어온 순서대로 처리된다"고 하지만 큐는 하나이고 워커는 둘이다. 연결이 끊기는 순간 입장이 아직 진행 중이면 `Join`을 처리하는 워커와 `Leave`를 처리하는 워커가 다르다. `Leave`가 먼저 "입장 없음, 성공"으로 끝나고 뒤늦게 `Join`이 등록되면 아무도 갱신하지 않는 입장이 Field에 남아 15초 뒤 만료 정리에 걷힌다(24.5.2). 영향은 약 15초의 재입장 불가로 한정되고 스스로 회복된다. 재현하지 않았다.

**사례 2.3. 전이 중 세션이 끝나면 고아가 15초 서 있다 (도출, 남음).** 연결이 끊기면 `Disconnected`가 `_active`에서 세션을 꺼내 정리하는데, 진행 중인 전이는 그 사실을 모르고 끝까지 간다. 도착 Field가 캐릭터를 세우지만 이를 갱신해 줄 Gateway의 세션은 이미 없다. 18장 18.5.8의 표가 단계별 결과를 정리했고 실제 서버로는 확인하지 않았다.

**이 유형의 공통점.** 세 사례 모두 **서로 다른 스레드가 만드는 두 이벤트**가 원인이고, 모두 "나중에 온 쪽이 이미 끝난 일을 되살리는" 모양이다. 리뷰에서 이벤트 두 개가 한 상태를 만지면 "순서가 뒤집히면 무엇이 남는가"를 묻는다.

### 29.3.3 유형 3. 읽기-수정-쓰기 갱신 손실

**정의.** 값을 읽고(`Read`), 메모리에서 고치고, 통째로 쓴다(`Write`). 읽기와 쓰기 사이에 남이 같은 값을 고쳐 썼다면 내 쓰기가 그 결과를 덮는다. 개수를 세는 일, 명단에 더하는 일, 잔액을 더하고 빼는 일이 전부 이 모양이다.

**사례 3.1. 파티 `Join`의 갱신 손실 (고치기 전 재현, 고침).**

- **증상(고치기 전).** 파티에 동시에 수락한 세 사람 가운데 마지막에 쓴 한 사람만 본문에 남는다. 나머지 둘은 "이 캐릭터의 파티" 색인에는 있어서 자기가 파티에 있다고 믿지만, 파티원 명단에서는 빠져 파티 채팅과 경험치 분배를 못 받는다.
- **원인(고치기 전).** Lua 스크립트는 "이미 다른 파티에 있는가"만 원자적으로 보고, 본문은 C#이 읽어서 고친 JSON을 통째로 덮어썼다. 고치기 전의 스크립트와 `Join`은 이랬다.

```csharp
    private const string JoinScript = @"
if redis.call('EXISTS', KEYS[2]) == 1 then return 0 end
local raw = redis.call('GET', KEYS[1])
if not raw then return -1 end
redis.call('SET', KEYS[1], ARGV[1], 'EX', ARGV[3])
redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3])
return 1";
```
*고치기 전 `GatewayServer/Redis/PartyStore.cs` (지금 저장소에는 없는 코드)*

스크립트가 본문을 읽는 곳(`local raw = redis.call('GET', KEYS[1])`)은 **존재 확인**일 뿐 새 본문(`ARGV[1]`)이 그 읽은 값 위에서 만들어졌는지 보지 않았다. 읽기는 C#의 `Read`에서, 쓰기는 스크립트 호출에서 일어나므로 둘 사이가 틈이었다.

![고치기 전: 세 사람이 같은 본문을 읽고 각자 통째로 쓰면 마지막에 쓴 사람만 본문에 남는 애니메이션](../images/ch29-lost-update.svg)

- **재현(고치기 전).** 22장 22.5.5는 `PartyStore.Join`을 그대로 동시에 불러 50번 되풀이했고 50번 모두 본문에 파티장과 한 명만 남았다. 이 장은 같은 실험을 다섯 번 더 돌렸다(직접 실행, 29.10 실습 2). 한 번에 50라운드이고 라운드마다 세 명이 동시에 `Join`한다. **250라운드 가운데 본문이 4명(파티장과 세 명)이 된 라운드는 0**이었다. 다섯 번 모두 50라운드 전부 본문이 2명(파티장과 한 명)이었다. 시험 삼아 앞서 돌린 다른 실행에서는 3명인 라운드가 1~8개 섞인 적이 있다. 한 프로세스의 풀 스레드가 겹치는 환경이라 실제보다 경쟁이 훨씬 심하다는 단서가 22장에도 있다. 이 수치는 모두 **고치기 전 코드**의 것이다.
- **고침.** 저장소는 이 장이 모형(CAS)으로 보인 방식, 곧 **읽은 값이 그대로일 때만 쓴다**(compare-and-set)를 Lua 안에서 하도록 고쳤다. 스크립트가 본문을 읽었을 때의 원문(`ARGV[4]`)을 함께 받아 지금 값과 다르면 `-2`(`ConflictResult`)를 돌려주고, C#은 다시 읽어 최대 5번(`MaxWriteAttempts`) 재시도한다.

```csharp
    // 읽은 뒤 쓰기까지 사이에 다른 Gateway가 본문을 바꾸면 그 변경을 덮어쓴다(갱신 손실).
    // 그래서 본문을 읽었을 때의 값(ARGV[4])과 지금 값이 같을 때만 쓰고, 다르면 -2로 알려 호출자가 다시 읽게 한다.
    private const int MaxWriteAttempts = 5;
    private const long ConflictResult = -2;

    // 파티 본문을 쓰고 "이 캐릭터의 파티" 색인을 함께 건다. 이미 다른 파티에 속해 있으면 아무것도 하지 않는다.
    private const string JoinScript = @"
if redis.call('EXISTS', KEYS[2]) == 1 then return 0 end
local raw = redis.call('GET', KEYS[1])
if not raw then return -1 end
if raw ~= ARGV[4] then return -2 end
redis.call('SET', KEYS[1], ARGV[1], 'EX', ARGV[3])
redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3])
return 1";
```
*`GatewayServer/Redis/PartyStore.cs:34-47`*

```csharp
    public PartyStateData Join(string partyId, int worldId, long characterId, string name)
    {
        try
        {
            // 읽은 값이 그대로일 때만 쓴다. 다른 사람이 먼저 들어왔으면(-2) 다시 읽어 그 위에 더한다.
            for (var attempt = 0; attempt < MaxWriteAttempts; attempt++)
            {
                var raw = ReadRaw(partyId);
                var state = raw is null ? null : JsonSerializer.Deserialize<PartyStateData>(raw);
                if (state is null || state.WorldId != worldId || state.Members.Count >= MaxMembers) return null;
                if (state.Members.Any(member => member.CharacterId == characterId)) return state;
                state.Members.Add(new PartyMemberData { CharacterId = characterId, Name = name });

                var result = (long)redis.GetDatabase().ScriptEvaluate(JoinScript,
                    [PartyKey(partyId), MemberKey(worldId, characterId)],
                    [JsonSerializer.Serialize(state), partyId, (long)PartyLifetime.TotalSeconds, raw]);
                if (result == ConflictResult) continue;
                if (result != 1) return null;
                RefreshLifetime(state);
                return state;
            }
            logger.LogWarning("Party join gave up after repeated conflicts. Party={PartyId} Character={CharacterId}", partyId, characterId);
            return null;
        }
        catch (Exception exception) when (exception is RedisException or JsonException)
        {
            logger.LogWarning(exception, "Party join failed. Character={CharacterId}", characterId);
            return null;
        }
    }
```
*`GatewayServer/Redis/PartyStore.cs:142-171`*

`Leave`도 같은 모양이다(`LeaveScript`가 원문이 같을 때만 지우거나 줄여 쓴다). 이제 정원 판정(`state.Members.Count >= MaxMembers`)도 "읽은 원문이 그대로"라는 조건 아래에서만 유효하다. 고치기 전에는 갱신 손실이 정원 초과를 우연히 막아 주고 있었지만, 지금은 충돌이 나면 다시 읽어 새 인원수로 다시 판정한다.
- **재검증.** 저장소는 이 고침을 실제 Redis에서 확인하는 구현 검사 `VerifyPartyConcurrentJoinAsync`(`tests/ImplementationChecks/Program.cs:243`)를 더했다. 파티를 만들고 세 명이 `Task.WhenAll`로 동시에 `Join`하는 일을 30라운드 되풀이해, 매 라운드 본문이 4명인지 본다. 저장소 수정 시점의 검증 기록으로 통과했다(이 장에서 다시 돌린 출력은 아니다). 이 검사는 이 장의 실습 2와 같은 모양이고, 29.8의 T7이 바로 이것이다.
- **남은 한계.** 재시도는 5번에서 멈추고 포기하면 `null`을 돌려주며 경고 로그만 남긴다. 한 파티에 동시 수락이 5명 넘게 몰리는 일은 정원 4명 때문에 일어나기 어렵지만, 충돌이 이어지면 가입이 조용히 실패할 수 있다. 정원 판정이 스크립트 밖의 C#에 남아 있는 점도 그대로다. 다만 원문 비교 덕분에 틀린 값으로 쓰이지는 않는다. `PartyStore`의 단위 시험은 여전히 없다.
- **교훈.** 쓰는 쪽이 "내가 읽은 값 위에서 고쳤다"는 증거를 같이 보내야 한다. 이 저장소의 `StateVersion`(`WHERE StateVersion=@expected`)이 정확히 그 증거이고, 파티는 이제 원문 비교(`ARGV[4]`)가 그 증거 역할을 한다.

**사례 3.2. 같은 `ExpectedVersion`의 겹친 저장 (막혀 있음).** 같은 주인이 같은 버전을 들고 저장 두 개를 동시에 보내면 DB가 **정확히 하나만** 받는다. 27장 실험 E5가 20라운드 매번 성공 1(`min=1 max=1`)을 SQLite와 PostgreSQL에서 확인했다.

**사례 3.3. 서로 다른 요청 둘이 같은 골드를 읽는다 (막혀 있음).** 상점 구매 두 건이 서로 다른 `CommandId`로 동시에 오면 영수증은 둘 다 새 요청으로 본다. 이 저장소는 쓰기 트랜잭션을 `Serializable`로 하고 골드를 읽는 질의에 행 잠금(`FOR UPDATE`)을 걸어 한쪽이 끝날 때까지 다른 쪽을 기다리게 한다. DB 계약 검사의 "골드가 정확히 10이고 가격도 10인 캐릭터에 구매 둘을 동시에" 검사가 **성공 하나와 `NotEnoughGold` 하나**를 확인한다(`tests/ImplementationChecks/DatabaseContractVerification.cs:469-474`, 21장 21.4.2). 28장이 트랜잭션 격리를 자세히 다룬다.

**이 유형의 공통점.** 막힌 곳은 **쓰기에 조건이 붙은 곳**(`WHERE StateVersion=...`, `FOR UPDATE`, 그리고 고친 뒤의 파티 원문 비교)이고 뚫려 있던 곳은 **조건 없이 통째로 쓰는 곳**이었다. 리뷰에서 `Read` 다음에 `Set`/`Save`/`Write`가 오면 "쓸 때 읽은 값이 아직 그대로인지 누가 확인하는가"를 묻는다.

### 29.3.4 유형 4. 멱등·재시도·응답 유실

**정의.** 네트워크는 응답을 잃는다. 그러면 호출한 쪽은 "됐는지 안 됐는지" 모른다. 다시 보내면 두 번 일어날 수 있고(이중 반영), 다시 못 보내면 영영 모른다(영구 불확실). 방어는 **같은 요청이 다시 오면 같은 결과를 돌려주고 다시 실행하지 않는 것**이다(영수증, [28장](ch28-transaction-idempotency.md)).

**사례 4.1. 저장 응답이 사라지면 이후 모든 저장이 영구 충돌한다 (실험, 고침).**

> **지금.** Field가 결과를 모르는 저장을 기억했다가 다음 저장 앞에 같은 `RequestId`·같은 내용으로 먼저 다시 보낸다(`FieldRuntime.SendSaveAsync`, 18.5.7). 아래는 고치기 전의 분석이다. `FieldRuntimeSaveReplayTests`가 `[1, 1, 2]` 순서의 저장으로 이를 확인한다.

- **증상.** 저장이 DB에서 성공했는데 응답이 Field에 닿지 못하면, 이후 그 캐릭터의 저장이 영영 `VersionConflict`로 거절되고 약 10초 뒤 이동이 막힌다. 퇴장 저장도 못 해서 마지막 주기 저장 이후의 진행을 잃는다.
- **원인.** Field는 저장 때마다 **새 `RequestId`**를 만든다.

```csharp
    public async Task<CharacterServiceResponse<RuntimeData>> SaveAsync(PlayerSave state, CancellationToken token)
        => await PostAsync<RuntimeData>("save", new RuntimeSaveRequest { WorldId = state.WorldId, RequestId = Guid.NewGuid().ToString("N"), CharacterId = state.CharacterId, OwnerId = state.OwnerId, OwnerEpoch = state.OwnerEpoch, ExpectedVersion = state.Version, MapId = state.MapId, PositionX = state.X, PositionY = state.Y, Hp = state.Hp, DeadAtUnixMs = state.DeadAtUnixMs }, token);
```
*`FieldServer/Infrastructure/DbWorkerClient.cs:15-16`*

영수증은 같은 `RequestId`일 때만 결과를 재생하므로 새 번호는 이 보호를 비켜 간다. Field의 `StateVersion`은 응답을 받아야 갱신되는데 응답을 못 받았으니 DB(v1)보다 낡은 v0에 머문다. 이후 저장은 모두 `expect=v0`로 나가 영원히 충돌한다.

- **재현.** 18장 18.5.7은 가짜 DBWorker로, 27장 27.5.3은 SQLite와 PostgreSQL 18.6의 실제 DB 두 종류로 재현했다. 새 `RequestId`로 세 번 재시도하면 세 번 모두 `VersionConflict`이고, **같은 `RequestId`로 다시 보내면 영수증이 첫 결과(`version=1`)를 재생**해 성공한다. 실제 DBWorker에서 응답 유실이 얼마나 일어나는지는 재 보지 않았다(두 장 모두 단서를 달았다).
- **방어·공백.** DB 쪽 장치(영수증, `StateVersion`)는 완벽히 작동하는데 **Field가 그것을 쓰지 않아서** 영구 충돌이 된다. `docs/single-writer-and-consistency.md`는 "충돌을 받은 쪽은 재조회하거나 세션을 종료해야 한다"고 쓰지만 Field는 둘 다 하지 않는다.
- **교훈.** **멱등은 서버만의 일이 아니다.** 재시도하는 쪽이 같은 요청 번호를 **유지**해야 서버의 멱등이 작동한다. 새 번호를 만드는 순간 서버의 방어를 우회한다.

**사례 4.2. 상점 오류 번호가 섞여 이중 지출 (실험, 고침).**

> **지금.** Field가 DBWorker에 닿지 못해 만드는 상점·우편·거래의 실패는 `EconomyResult.Unavailable`(9)로 나가고, `TestClient`는 상점의 확정 결과가 아닌 번호를 끝난 실패로 보지 않고 같은 `CommandId`로 재확인한다(21.5.1). 아래는 고치기 전의 분석이다. 클라이언트의 재시도 설계는 "불확실한 결과(`Unavailable`=9)이면 같은 요청을 다시 보낸다"다. 그런데 Field가 DB 호출 실패를 알릴 때 쓰는 `CharacterServiceResult`의 7(`DatabaseFailure`)·8(`Overloaded`)이 상점 응답에 **숫자 그대로** 실려 가고, 클라이언트는 이를 `EconomyResult`로 읽어 7=`AlreadyClaimed`, 8=`Expired`로 해석해 "아이템을 찾을 수 없다"를 보여 주며 대기를 푼다. 사용자가 다시 구매를 누르면 **새 `CommandId`**로 새 구매가 시작된다. 복제는 아니지만 의도하지 않은 이중 지출이다(21장 21.5.1, 임시 단위 테스트로 확인). 사례 4.1과 같은 뿌리다. **재시도 설계의 전제(불확실하면 같은 요청으로 다시 확인한다)를 번호 한 칸의 어긋남이 우회한다.**

**사례 4.3. 같은 `RequestId`는 영수증이 재생한다 (막혀 있음).** DB 계약 검사는 같은 저장을 **동시에** 두 번 보내고(`concurrentReplay`) 둘 다 성공하며 같은 `StateVersion`을 돌려주는지, 이미 커밋된 뒤에 다시 보내도 같은지, 같은 `RequestId`에 다른 내용을 보내면 `RequestConflict`인지를 확인한다.

```csharp
        var concurrentReplay = await Task.WhenAll(
            repository.SaveAsync(save, CancellationToken.None),
            repository.SaveAsync(save, CancellationToken.None));
        Require(concurrentReplay.All(result => result.Result == 0)
                && concurrentReplay.Select(result => result.Data?.StateVersion).Distinct().Count() == 1,
            $"idempotency: concurrent save replay changed the result: {string.Join(',', concurrentReplay.Select(result => $"{result.Result}:{result.Data?.StateVersion}"))}");
        var saved = concurrentReplay[0];
        var replayed = await repository.SaveAsync(save, CancellationToken.None);
        Require(replayed.Result == 0 && saved.Data?.StateVersion == replayed.Data?.StateVersion,
            "idempotency: committed save replay changed the result.");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:720-729`*

**이 유형의 공통점.** 서버 쪽 방어는 튼튼한데 **호출하는 쪽의 규약**(번호 유지, 오류 번호 해석)이 틈이다. 리뷰에서 외부 호출을 보면 "이 호출의 응답이 사라지면 호출자는 무엇을 하고, 그때 같은 요청 번호를 쓰는가"를 묻는다.

### 29.3.5 유형 5. 시계·시간 가정

**정의.** 시각의 출처가 하나라고 믿거나, 시간 창(window)의 경계에서 일어나는 일을 놓친다. 시계가 어긋난 두 머신, 고정 창의 경계, 시한이 지난 직후와 직전.

**사례 5.1. Gateway 한도 40과 Field 창 30의 어긋남 (고치기 전 재현, 고침).**

- **증상(고치기 전).** 클라이언트가 이동 입력을 초당 35건 또는 40건 일정하게 보내면 첫 1초 안에 이동이 영구 차단된다. 정확히 30건을 보내도 5초째에 차단된다. 초당 20건(표준 클라이언트)은 정상이다.
- **원인(고치기 전).** Gateway는 토큰 버킷(초당 40건, 최대 40개 저장)이고 Field는 1초 고정 창(30건)이다. 값도 방식도 다르다. 상위가 통과시킨 정상 입력을 하위가 위반으로 센다. Field 쪽은 지금도 이렇다.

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

창 안에서 `MaxInputsPerSecond`(30)건을 넘기면 위반으로 세고 위반이 **3번** 쌓이면 `MovementBlocked`가 켜지는데 이를 끄는 코드는 없다.

- **재현(고치기 전).** 26장 26.3.1은 실제 `SessionRateLimiter`와 `PlayerState.SetInput`을 하나의 `FakeTimeProvider`로 이어 붙여 10초씩 돌렸다. 초당 20건은 정상, 30건은 5초째 차단, 35건과 40건은 첫 1초에 차단이었다. 이 수치는 Gateway 한도가 40이던 때의 것이다.
- **고침.** 저장소는 Gateway 쪽을 내려 두 값을 맞췄다. `GatewayOptions.MoveInputRatePerSecond` 기본값이 30이 되었고(주석이 "Field의 `SetInput` 한도보다 크면 안 된다"고 이유를 적는다), Field의 30은 `PlayerState.MaxInputsPerSecond` 상수가 되어 `SetInput`이 쓴다. 둘을 잇는 단위 시험 `SessionRateLimiterTests.Gateway_이동_한도는_Field_입력_한도를_넘지_않는다`가 `new GatewayOptions().MoveInputRatePerSecond <= PlayerState.MaxInputsPerSecond`를 확인한다. 값 두 개를 따로 시험하던 부품 시험이 못 보던 "사이"를 상수 비교 한 줄로 지키는 것이다.
- **방어·공백(지금).** 이 시험은 **기본값의 관계**만 본다. 운영 설정이 `MoveInputRatePerSecond`를 덮어쓰면 시험은 그것을 보지 못한다. 방식의 차이(버킷 대 고정 창)도 남아 있어, 정확히 30건을 일정하게 보내는 클라이언트가 창 경계에서 위반을 쌓을 수 있다는 위 실험의 관찰은 한도를 30으로 고친 뒤에는 다시 확인하지 않았다. 표준 클라이언트(초당 20건)에는 여유가 있다.
- **교훈.** 하위 한도는 상위 한도보다 **같거나 커야** 한다. 시간 창을 쓰는 두 장치를 이을 때는 이어 붙인 채로 시험한다. 고정 창은 경계에서 흔들리므로 토큰 버킷이나 슬라이딩 창이 낫다. 두 값이 따로 적혀 있으면 한쪽만 바뀌므로 하나는 다른 하나를 가리키는 상수로 둔다.

**사례 5.2. 시한만 지나도 저장이 거절된다 (실험, 남음).** 27장 27.5.5의 실험 E4는 시한이 지났지만 아무도 가져가지 않은 경우를 만들었다. 주인·epoch·버전이 모두 맞는데 저장이 `VersionConflict`이고, 같은 이름으로 다시 acquire하면(epoch 2) 성공했다. 안전만 따지면 `LeaseExpiresAtUnixMs>=@now` 조건은 필수가 아니다. 이 보수적 규칙의 비용은 **회복 가능한 정지를 영구 실패로 바꾼다**는 것이고, Field에는 다시 acquire하는 코드가 없다. 시계의 **경계**(막 지났을 때)가 정책이 된 사례다.

**사례 5.3. 만료를 DB 시각으로 판정 (막혀 있음).** 서버 머신들의 시계가 어긋나면 만료 판정이 갈린다. 이 저장소는 writer lease의 만료를 앱 서버 시계가 아니라 **DB의 시각**으로 판정한다(27장 27.3.2). 기준 시계를 하나로 두는 설계가 시계 오차를 없앤다. 대가는 DB의 시계가 곧 단일 기준이 된다는 것(복제 failover로 시계가 뒤처진 서버로 바뀌면 만료가 어긋남, 27장 27.5.8, 도출)이다.

**직접 실행: 결정적 시계로 경계를 겨눈다.** 사례 5.2와 이어지는 `AdmissionRegistry`의 입장 lease를 `FakeTimeProvider`로 밀어 보았다(29.10 실습 4, 실제 클래스). 입장 lease는 15초다.

| 시각 | 동작 | 결과 |
| --- | --- | --- |
| 0초 | `Join` | 성공, 등록 1건 |
| +10초, +4초, +1초, +1초 (누적 16초) | 그때마다 `Renew` | 매번 갱신됨(마지막 갱신 기준 시한이 계속 밀린다) |
| 이후 +15초 (갱신 없음) | `Renew` | **Missing**, 그런데 `Renew` 직후에도 등록은 **1건 그대로** |
| 이어서 | `TakeExpired` | 1명을 회수, 등록 0건 |

마지막 두 줄이 요점이다. 만료된 입장에 `Renew`가 오면 "없음"으로만 답하고 **월드를 건드리지 않는다.** 제거는 게임 루프의 `TakeExpired`가 한다. 이 구분이 29.4.3의 커밋이 고친 것이다. 시계를 손으로 밀 수 있으니 15초를 기다리지 않고 경계(14.9초와 15초)를 정확히 겨눌 수 있다. 저장소의 `VerifyInjectedClock`(`tests/ImplementationChecks/Program.cs:528-550`)이 같은 방법으로 입장 lease 경계를 시험하고, 단위 시험 15개 파일이 `FakeTimeProvider`를 쓴다.

### 29.3.6 유형 6. 락 누락·스레드 경계 누출

**정의.** "이 객체는 한 곳에서만 만진다"는 규칙이 코드가 아니라 **주석**에만 있다. 어느 날 다른 스레드에서 부르는 코드가 한 줄 들어오면 규칙이 깨지고, 컴파일러도 시험도 모른다. 24장이 "경계를 넘는 길 여덟 가지"를 전수 조사한 이유다.

**사례 6.1. `RecordKill`이 루프 밖에서 `Queue`를 고친다 (재현, 남음).**

- **증상.** 평소에는 없다. 한 캐릭터의 처치 보상 태스크가 겹칠 때 `Queue`가 깨져 예외가 나거나 보상 이후의 기록이 건너뛰어진다.
- **원인.** `AnomalyWatch`의 주석은 "Field 게임 루프 스레드에서만 만진다"고 한다(`FieldServer/World/AnomalyWatch.cs:16`). 그런데 `RecordKill`은 이렇다.

```csharp
    public void RecordKill(long timestamp)
    {
        _kills.Enqueue(timestamp);
        while (_kills.Count > 0 && _time.GetElapsedTime(_kills.Peek(), timestamp) > KillWindow) _kills.Dequeue();
        if (_kills.Count > SuspiciousKillsPerHour) Raise("kill-rate");
    }
```
*`FieldServer/World/AnomalyWatch.cs:57-62`*

호출하는 곳은 보상 응답을 `await`한 **뒤**에 있다.

```csharp
        if (reward.Result != 0 || reward.Data is null)
        {
            _logger.LogWarning("Kill reward failed. Character={CharacterId} Npc={NpcId} Result={Result}", player.Admission.CharacterId, kill.NpcId, reward.Result);
            return;
        }

        player.Anomalies.RecordKill(_time.GetTimestamp());
```
*`FieldServer/World/FieldRuntime.cs:324-330`*

`await` 뒤는 루프 안이 아니다. 풀의 아무 스레드에서 `RecordKill`이 돌고, 일반 `Queue<long>`을 만진다. 같은 캐릭터의 보상 태스크 둘이 겹치면 비스레드 안전 컬렉션을 동시에 고친다.

- **재현.** 24장 실습 4는 `RecordKill`을 8개 스레드에서 20번 시도해 예외 63개를 얻었다. 이 장은 같은 실험을 여덟 번 다시 돌렸다(직접 실행, 29.10 실습 5). **20번 시도당 예외는 22개에서 68개 사이**였고(정리해 둔 네 번은 50개, 49개, 40개, 57개) 종류는 `ArgumentException`, `IndexOutOfRangeException`, `InvalidOperationException: Operations that change non-concurrent collections must have exclusive access`로 이전과 같았다. 강제로 만든 과부하이므로 실제 서버의 빈도를 말해 주지 않는다. 13장은 정상 플레이에서 터질 가능성이 "매우 낮다"고 평가했다.
- **방어·공백.** 이 클래스를 시험하는 `AnomalyWatchTests`는 한 스레드에서 부른다. 규칙을 지키는 장치(예: 호출을 `OnLoopAsync`로 감싼다)가 없다.
- **교훈.** 리뷰에서 `await` 뒤에 상태 객체를 만지는 줄을 보면 **"이 줄은 이제 어느 스레드인가"**를 묻는다. 규칙은 주석이 아니라 구조로 지킨다.

**사례 6.2. lease 갱신이 HTTP 스레드에서 월드를 고쳤다 (고침, 커밋 `a568a9d`).** 바로 사례 6.1과 같은 모양이다. 고쳐진 과정을 diff로 29.4.3에서 따라간다.

**사례 6.3. `StatCatalog.Load`가 참조 둘을 따로 바꾼다 (도출, 남음).**

```csharp
    public void Load(IEnumerable<ClassStatData> stats, IEnumerable<LevelExpData> levels)
    {
        _stats = stats.ToDictionary(stat => (stat.ClassCode, stat.Level));
        _needExp = levels.ToDictionary(level => level.Level, level => level.NeedExp);
        MaxLevel = _needExp.Count == 0 ? 1 : _needExp.Keys.Max();
        Loaded = true;
    }
```
*`FieldServer/World/StatCatalog.cs:25-31`*

`_stats`와 `_needExp`는 `volatile` 참조이지만 **두 개를 따로** 바꾼다. 읽는 쪽(게임 루프)이 두 대입 사이에 끼면 새 능력치 표와 옛 레벨 경험치 표를 섞어 읽는다. 한 번에 한 쪽만 바뀌는 일이 아니라 "두 참조가 한 쌍"인데 쌍을 한 번에 바꾸는 장치가 없다. 로딩이 기동 직후 한 번(3회 실패 시 재시도 없음, 19장)이라 영향은 작을 것으로 읽힌다. 재현하지 않았다. 고치려면 두 표를 하나의 불변 객체에 담아 참조 하나를 바꾼다.

**이 유형의 공통점.** 세 사례 모두 스레드 안전이 **호출 규약**에 의존한다. 리뷰에서 "이 클래스를 부르는 곳이 전부 같은 일감 안인가"를 `grep`으로 확인한다. 24장의 전수 조사 표(lock 21곳, `SemaphoreSlim` 4곳, `ConcurrentDictionary` 필드 14개 등)가 그 출발점이다.

### 29.3.7 유형 7. 자원 누수·반납 누락

**정의.** lease, 슬롯, 플래그, 예약을 **잡는 길은 하나인데 돌려주는 길이 여럿**이고, 그중 하나가 빠졌다. 정상 경로는 반납하고 예외·취소·타임아웃 경로가 빠지는 것이 전형이다.

**사례 7.1. 도착 Field가 없는 포털에서 얼어붙는다 (재현, 남음).**

- **증상.** 포털을 밟았는데 맵이 바뀌지 않고 그 자리에서 움직이지 않는다. 연결이 끊어지거나 서버가 내려갈 때까지 풀리지 않는다.
- **원인.** 포털을 밟으면 Field가 캐릭터에 "전이 중" 표시를 켠다. `Transferring`이 켜진 캐릭터는 입력을 거절한다.

```csharp
    public bool BeginTransfer() { if (Transferring) return false; Transferring = true; return true; }
    public void CancelTransfer() => Transferring = false;
```
*`FieldServer/World/PlayerState.cs:312-313`*

켜는 길(`BeginTransfer`)은 하나인데 끄는 길(`CancelTransfer`)을 부르는 자리는 **사건마다 따로 흩어져** 있다. Gateway의 `TransferAsync`에서 도착 Field를 찾지 못하면 아무 일도 하지 않고 돌아간다.

```csharp
        var chosenChannel = request.TargetChannelId > 0;
        var targetChannelId = chosenChannel ? request.TargetChannelId : ResolveChannel(request.TargetMapId, current.User);
        if (targetChannelId == 0 || !_routes.TryGet(request.TargetMapId, targetChannelId, out var target))
        {
            // 사람이 고른 채널이 없으면 그 사실을 알려야 한다. 포털은 알릴 상대가 없어 조용히 접는다.
            if (chosenChannel) ReplyChannelChange(request.SessionId, ChannelChangeResult.ChannelNotFound, current.User.ChannelId, request.SourceMapId, current);
            return;
        }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:577-584`*

"포털은 알릴 상대가 없어 조용히 접는다"는 주석 그대로다. 접으면서 **출발 Field에 cancel을 보내지 않는다.**

```mermaid
stateDiagram-v2
  [*] --> 걷는다
  걷는다 --> 전이중: 포털을 밟음 (BeginTransfer)
  전이중 --> 걷는다: cancel 도착 (CancelTransfer)
  전이중 --> 사라짐: commit 성공 (출발 Field에서 빠짐)
  전이중 --> 전이중: 도착 Field 없음 (cancel이 안 간다)
  사라짐 --> [*]
```

위 그림의 가운데 줄이 빠져 있던 간선이다. 같은 증상을 만드는 길이 코드에 네 곳 있다(도착 Field를 모름, prepare 호출이 예외로 끝남, 맨 앞 가드에 걸림, 주인 Gateway가 5초 안에 요청을 가져가지 않음).

- **재현.** 18장 18.5.9는 15개 프로세스를 띄우고 맵 2를 맡은 Field 둘을 먼저 내린 뒤 포털까지 걸어가게 했다. 이동 입력을 71번 보냈는데 서버가 처리한 마지막 번호는 45에서 그대로였고 어느 Field의 로그에도 `transfer/prepare`·`commit`·`cancel` 요청이 0줄이었다(실제 서버 실행).
- **방어·공백.** Gateway가 **살아 있는데** 도착 Field만 없으면 입장 항목이 만료되지 않아 정리 주기도 구해 주지 않는다. 배포 중에 맵 하나의 Field를 잠시 내리면 그 맵으로 가는 포털 앞의 사람들이 얼어붙을 수 있다. 운영 수단은 `/ops/kick`뿐이다(18장).
- **교훈.** "플래그를 켠다"와 "끈다"를 짝으로 보고 **켠 뒤의 모든 `return`과 `throw`**를 세어 본다. 가장 확실한 구조는 켜는 자리에서 `try`/`finally`로 끄는 길을 하나만 두는 것이다. 이 장의 29.4.1에서 이와 같은 구조(`_transferring`의 `try`/`finally`)가 Gateway 쪽에는 이미 있는 것을 볼 수 있다.

**사례 7.2. 목적지가 막혔을 때 전이를 접는다 (고침, 커밋 `a568a9d`).** 같은 플래그의 다른 누수가 이 커밋에서 고쳐졌다. 도착 좌표가 걸을 수 없는 칸이면 출발 Field의 `CommitTransferAsync`가 `false`만 돌려주고 출발 캐릭터의 `Transferring`을 끄지 않았다.

```diff
@@ -1096,7 +1099,13 @@ public sealed class FieldRuntime(AdmissionRegistry registry, FieldWorld world, A
             _savesInFlight.Remove(transfer.AdmissionId, out var saving);
             return (value, saving);
         }, token);
-        if (player is null || !MapCatalog.IsWalkable(transfer.TargetMapId, transfer.TargetX, transfer.TargetY)) return false;
+        if (player is null) return false;
+        // 목적지가 막혀 있으면 전이를 접고 원래 자리로 돌려 놓는다. 그대로 두면 "전이 중"에 갇혀 이동도 전투도 못 한다.
+        if (!MapCatalog.IsWalkable(transfer.TargetMapId, transfer.TargetX, transfer.TargetY))
+        {
+            await OnLoopAsync(() => { player.CancelTransfer(); return 0; }, token);
+            return false;
+        }
         if (inFlight is not null) { try { await inFlight; } catch (OperationCanceledException) { } }
         var save = await OnLoopAsync(() => player.CreateSave(transfer.TargetMapId, transfer.TargetX, transfer.TargetY), token);
         var saved = await _dbWorker.SaveAsync(save, DbLane.Admission, token);
```
*`git show a568a9d -- FieldServer/World/FieldRuntime.cs`에서 변경 덩어리를 그대로 옮겼다(diff 형식, 줄 번호는 그 커밋 시점의 것)*

`CancelTransfer`를 부르는 한 줄이 추가되었다. 재미있는 점은 이 줄이 **게임 루프 일감**(`OnLoopAsync`)으로 감싸여 있다는 것이다. `CancelTransfer`가 `PlayerState`를 고치기 때문이다. 같은 커밋의 사례 6.2와 규칙이 같다. `tests/ImplementationChecks/Program.cs:1092`의 `CancelTransferAsync` 시험(`Prepared transfer failure did not resume the source player`)은 취소 경로 자체를 겨누지만, 걸을 수 없는 도착 칸이라는 **이 분기**를 겨누지는 않는다.

**사례 7.3. `JoinAsync`의 보상이 일부 경로만 덮는다 (도출, 남음).** 입장은 DB에서 writer lease를 먼저 잡고(`AcquireAsync`) 등록소에 넣는다. 등록소가 거절하면 lease를 곧바로 반납한다.

```csharp
        var owner = PlayerState.OwnerIdOf(request.AdmissionId);
        var acquired = await _dbWorker.AcquireAsync(request, owner, token);
        if (acquired.Result != 0 || acquired.Data is null) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
        var response = await OnLoopAsync(() => _registry.Join(request, acquired.Data), token);
        if (response.Result != 0)
        {
            await _dbWorker.ReleaseAsync(new PlayerSave(request.WorldId, request.CharacterId, owner, acquired.Data.OwnerEpoch, acquired.Data.StateVersion, acquired.Data.MapId, acquired.Data.PositionX, acquired.Data.PositionY, acquired.Data.Hp, acquired.Data.DeadAtUnixMs), token);
            return response;
        }
```
*`FieldServer/World/FieldRuntime.cs:91-99`*

반납(97행)은 `response.Result != 0`일 때만 가고, 94행의 `await`가 예외나 취소로 끝나면 **lease가 DB에 남는다.** 그러면 writer lease 시한(기본 20초, `DBWorkerServer/DbWorkerOptions.cs:13`)만큼 같은 캐릭터가 입장하지 못한다(13장이 "중간" 위험으로 추론했다). 재현하지 않았다.

**사례 7.4. 유령 세션과 고아.** 사례 2.1·2.3이 자원 관점에서는 이 유형에도 속한다. 유령 세션은 레지스트리 자리를, 고아는 월드의 한 칸을 15초 동안 쥔다.

**`Settling`은 새지 않는가.** 사례 1.1의 `Settling`은 정산 호출이 예외로 끝나면 켜진 채 남을 수 있다. 다만 퇴장(`FieldRuntime.cs:1248`)과 만료 정리(`FieldRuntime.cs:1288`)가 `CancelTrade`로 세션을 지우므로 영구 누수는 아니다(코드에서 도출, 재현하지 않았다). **반납 길이 하나 더 있어서 누수가 영구가 되지 않은 경우**다. 길이 여럿이라는 사실이 이 유형의 방어책이기도 하다.

### 29.3.8 유형 8. 배압·큐 포화

**정의.** 큐는 가득 찰 수 있다. 가득 찼을 때 (1) 어떻게 할지 정하지 않았거나, (2) 정했는데 **센 곳이 없어서** 일어났는지 모르거나, (3) 한 번 가득 찬 뒤 **스스로 회복하지 못한다.** 26장이 이 유형의 전수 조사다.

**사례 8.1. 링크 송신 루프의 침묵 (고치기 전 재현 일부, 고침).** Field가 Gateway로 패킷을 보내는 `SendOutboundAsync` 루프에는 고치기 전에 `try`/`catch`가 없었다.

`TakeOutboundAsync`는 내부에서 명령 큐(`_commands`)를 쓴다. 큐가 상한(8,192건)에 닿으면 예외를 **실어서** 돌려준다(`FieldRuntime.cs:1411-1416`의 `OnLoopAsync`). 고치기 전에는 예외가 `while` 밖으로 나가면 송신 태스크가 실패 상태로 끝나고, 링크는 열린 채 핑 응답은 수신 루프가 계속 처리하므로 Gateway는 링크를 건강하다고 보았다. 이후 이 링크로는 시야 갱신도 응답도 전이 요청도 나가지 않고 **큐가 비어도 되살아나지 않았다.** 24장은 예외 발생까지, 이 장이 가리키는 이후의 침묵은 코드 도출이다. 평소 부하에서 큐 깊이는 0~3이라(`docs/performance-baseline.md`) 한 번에 닿지는 않지만 **닿으면 복구하지 못한다**는 점이 문제였다. 유형 8의 세 번째 위험(회복 불능)의 전형이다.

**고침.** 저장소는 송신 루프가 `CancellationTokenSource`를 받아 본문 전체를 `try`/`catch`로 감싸게 했다. 예외가 나면 경고 로그를 남기고 `linkCancellation.Cancel()`을 불러, 같은 토큰을 쓰는 수신 루프를 멈추고 링크를 닫는다. Gateway가 다시 연결한다.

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

이제 "열린 채 침묵"은 없고 "닫혔다가 다시 연결"이 된다. **남은 한계**는 둘이다. 첫째, 나가는 큐를 비우는 일이 여전히 `_commands`의 한 자리를 쓰므로(26장) 포화가 이어지면 링크가 닫혔다 열리기를 되풀이할 수 있다. 둘째, 이 동작(포화 뒤 링크가 닫히고 복구되는지)을 확인하는 자동 검사가 없다. 29.8의 T13이 그 자리이고 만들지 않았다.

**사례 8.2. `DropWrite`가 버린 수를 못 센다 (실험, 고쳐짐).** (고쳐짐: 두 큐를 `FullMode.Wait`로 바꿨다. 아래는 고치기 전의 코드와 설명이다.) 게임 로그 큐는 가득 차면 새 항목을 버리는 `DropWrite` 정책이다. 코드는 버린 수를 세려고 한다.

```csharp
    public void Enqueue(GameEventRecord record)
    {
        if (!_queue.Writer.TryWrite(record)) Interlocked.Increment(ref _dropped);
    }
```
*`SharedObservability/GameLogClient.cs:56-59`*

그런데 `BoundedChannelFullMode.DropWrite`에서는 가득 찬 채널의 `TryWrite`가 **`true`**를 돌려준다(26장 26.3.11이 세 정책을 나란히 실행해 확인). 항목을 버렸는데도 `Dropped`는 오르지 않는다. 26장은 `GameLogClient`에 10,000건을 넣었을 때 4,096건만 도착하고 `Dropped`는 0이었다고 적었다. **버리기로 한 정책이 버린 것을 세지 못하는 지표**다. `lessons-learned`의 "버려도 되지만 세어는 둬야 한다"가 지켜지지 않은 자리다.

**사례 8.3. 저장 폭주가 입장을 막았다 (부하 시험이 잡음, 고침).** 이 저장소에서 부하 계층이 실제로 동시성 결함을 잡은 기록이다. 채널 5개에 봇 1,000명을 20분 돌린 측정(`docs/performance-baseline.md` 9절)에서 입장이 998/1,000이었다. 원인은 DB도 DBWorker도 아니었다. Field의 DB 큐가 **64칸에 소비자 하나**였고, Field가 5초마다 한 틱 안에서 200명분 저장을 한꺼번에 밀어 넣어 64칸이 즉시 차고 나머지는 `Overloaded`로 거절되었다. 입장(`acquire`)도 같은 큐를 써서 **저장이 밀린 것이 입장을 막았다.** Field 5대가 거절당한 저장은 합계 174,776건이었고 DBWorker는 503을 한 번도 보내지 않았다. 고친 방법은 주기 저장을 캐릭터별로 흩고(몰림 제거) DB 큐를 입장·저장·콘텐츠 세 레인(64·256·128)으로 나눈 것이다(레인 설계는 26장 26.3.9). 이 사례는 29.7에서 "부하 시험만이 잡을 수 있는 유형이 있다"는 근거가 된다.

**이 유형의 공통점.** 질문은 항상 같다. "가득 차면 누가 알고, 누가 풀며, 풀리고 나면 정상으로 돌아오는가." 그리고 거절·폐기마다 **센다**.

### 29.3.9 유형 9. 상태 불일치

**정의.** 같은 사실의 사본이 둘이다. Field의 메모리와 DB, 클라이언트와 서버. 사본 하나가 바뀌고 다른 사본이 따라가지 못하면 어긋난다. 어느 쪽이 **원본**인지 정해 두지 않으면 어느 쪽을 믿을지도 모른다([lessons-learned](../part7-operations/ch36-failures-vs-production.md) 3절이 "누가 이 상태의 주인인가를 먼저 정하라"고 한 이유).

**사례 9.1. 거래 정산이 실패해도 Field의 골드는 바뀐다 (실험, 고침).**

> **지금.** 정산이 끝나면(성공이든 실패든 결과를 모르든) 두 사람의 골드와 가방을 DB에서 다시 읽어 맞춘다(`RefreshTraded`). 거래 정산의 `CommandId`는 세션마다 하나라 Field가 같은 번호로 재전송한다(22.4.6). 아래는 고치기 전의 분석이다.

- **증상.** 정산이 실패했는데(`Result=9`) 클라이언트에는 "실패, 거래 종료"가 가고 상태창의 골드는 거래가 성사된 것처럼 바뀌어 있다.
- **원인.** `TradeAsync`는 결과가 0이든 아니든 `RefreshTraded`를 부른다. 그 함수는 결과를 보지 않고 골드 차이를 더한다.

```csharp
    // 거래가 끝난 두 사람의 메모리 상태를 DB와 다시 맞춘다. 골드는 오간 만큼만 더한다.
    private void RefreshTraded(long characterId, CharacterServiceResponse<EquipmentStateData>? equipment, long goldDelta)
    {
        if (!_world.TryGetByCharacter(characterId, out var member)) return;
        member.SetGold(member.Gold + goldDelta);
        if (equipment is { Result: 0, Data: not null })
        {
            member.ChangeEquipment(equipment.Data);
            QueuePublic(member, new EquipmentInventoryResponse { Result = 0, State = member.Equipment }, PacketId.EquipmentInventoryResponse);
        }

        QueuePublic(member, member.Progress(), PacketId.CharacterProgress);
    }
```
*`FieldServer/World/FieldRuntime.cs:810-822`*

14번째 줄(`member.SetGold(member.Gold + goldDelta)`)이 무조건 실행된다. 인벤토리는 성공일 때만 다시 읽는다(`equipment`가 `null`이면 건너뜀).

```mermaid
sequenceDiagram
  autonumber
  participant F as Field 메모리 (골드의 캐시)
  participant D as DB (골드의 원본)
  participant C as 클라이언트 화면
  Note over F,D: alice 1000 / bob 500, alice가 100을 내놓음
  F->>D: 정산 요청
  D--xF: 실패 (Result=9)
  F->>F: RefreshTraded: alice 900, bob 600 (결과를 안 봄)
  F-->>C: 거래 종료(실패) + 골드 900
  Note over D: DB는 alice 1000 / bob 500 그대로
```

- **재현.** 22장 22.4.9는 가짜 DBWorker가 `Unavailable`을 돌려주게 하고 같은 Field 안에서 거래를 끝까지 진행했다. 결과는 `alice.Gold=900, bob.Gold=600`인데 DB는 1000/500이었다(실험).
- **방어·공백.** 상점·우편·퀘스트는 DB 응답의 골드로 **덮어쓰기**(`SetGold(result.Data.Gold)`) 때문에 다음 이용에서 맞춰지고, 저장(`PlayerSave`)은 골드를 쓰지 않으므로 복제로 이어지지는 않는다. 그 사이 사용자는 틀린 골드를 본다.
- **교훈.** 캐시는 **원본의 응답으로 갱신**한다. 변화량(`delta`)을 더하는 방식은 한 번이라도 어긋나면 영영 어긋난 채 간다. 고치는 방법은 `result.Result == 0`일 때만 더하거나 DB의 값을 다시 읽는 것이다. 이 저장소는 뒤쪽(DB 재조회)을 택했다. 성공했지만 응답이 유실된 정산도 맞기 때문이다.

**사례 9.2. 전이 중 갱신이 세션을 닫았다 (고침, 커밋 `b0c0135`).** 두 사본은 Gateway의 `_active`와 Field의 등록소이고, 전이의 틈(commit 뒤 activate 전)에 두 사본이 **정당하게** 어긋난다. 이 정당한 어긋남을 "잃었다"로 읽은 것이 버그였다. 29.4.1에서 diff로 따라간다.

**사례 9.3. 클라이언트 이동 속도 상수와 서버 속도 (코드 비교, 남음).** 클라이언트는 `private const float MoveSpeed = 240f;`(`TestClient/Scenes/FieldScene.cs:79`)로 예측하고 서버는 직업별 표와 버프로 속도를 계산한다(`PlayerState.cs:103`의 `_base.MoveSpeed`). 두 값이 어긋나면 클라이언트의 예측이 서버 판정과 계속 달라져 보정이 반복된다(15장 약점). 서버 권위 구조에서 클라이언트 사본은 **예측**일 뿐이라는 약속이 이 사례의 방어선이고, 상수를 공유하는 장치는 없다.

**이 유형의 공통점.** 원본이 어디인지 이름을 붙이고, 사본은 **원본의 응답으로만** 고친다.

### 29.3.10 유형 10. 종료·취소 경로

**정의.** 정상 경로만 시험하고 **끝나는 길**(예외, 취소, 시한 초과, 종료)의 중간 상태를 놓친다. 25장이 이 유형의 전수 조사이므로 사례만 정리한다.

| 사례 | 증상과 원인 | 출처, 확인 |
| --- | --- | --- |
| `RunTick`에 `try`/`catch`가 없다 | 틱 안에서 예외가 나면 `ExecuteAsync`의 `while`을 벗어나 루프가 끝난다. 저장도 lease 반납도 없이 종료 시한(30초)에 걸린다 | 12장 12.5, 24장 24.5.5. 도출 |
| 취소한 퇴장 요청도 루프에서는 실행된다 | 호출자 토큰이 큐 항목에 실리지 않아 취소한 `LeaveAsync`가 월드에서는 빠졌는데 저장·반납이 안 된다 | 25장 25.7.3 W4. 실험 |
| DBWorker가 느리면 직렬 drain이 시한에 잘린다 | 6명 중 4명만 시도하고 30.0초에 끊겼다. 캐릭터별 예외 격리도 없다 | 25장 W3. 재현 |
| Redis가 5초 넘게 멈추면 서버가 내려간다 | 심장 박동의 `catch (RedisException)`이 `RedisTimeoutException`을 놓친다. 종료 코드 0 | 25장 W1. 재현 |
| 종료 스크립트가 순위별로 기다리지 않는다 (고침) | 접속자가 있는 정상 종료에서 `Failed=1`(고치기 전 2회 재현). 지금 `Stop-Deployment.ps1`은 서비스를 하나씩 종료 요청하고 끝나기를 기다린다. 스크립트가 Field의 `Failed=`를 읽지는 못한다 | 18장, 25장 W9 |

루프 코드가 보여 주는 것은 단순하다.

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

`RunTick`이 예외를 던지면 `while`이 끝난다. 이 루프는 풀 위의 한 `Task`이므로 전용 스레드 모델이라면 스레드가 죽겠지만 여기서는 **태스크가 조용히 실패 상태로 끝난다**(24장 24.5.5). 누가 이 죽음을 알아채느냐가 핵심이고 이 저장소는 `SinceLastTick` 헬스체크(5초)가 그 역할이다.

**이 유형의 공통점.** 모든 비정상 경로에서 **"지금 무엇이 반쯤 끝나 있는가"**를 적어 본다. 월드에서는 빠졌고 DB에는 저장이 안 된 상태가 "부분 완료"다. 정상 종료 순서는 25장과 33장이 맡는다.

---

## 29.4 커밋 이력으로 따라가기: 실제로 고친 버그 다섯 건

앞 절의 사례 가운데 "고침"으로 표시한 것은 저장소의 변경 이력이 증언한다. 이 절은 diff를 한 줄씩 읽으며 **증상 → 원인 → 고침 → 고친 뒤에도 남은 것**을 따라간다. 먼저 이력의 모양을 밝힌다.

`git log --oneline`은 38개 커밋을 보여 준다(2026-10-22 기준). 그중 메시지에 **결함 수정**을 적은 커밋은 둘이다.

| 커밋 | 날짜 | 이 장과 관련된 설명 |
| --- | --- | --- |
| `a568a9d` | 2026-10-21 | 공개 준비. 결함 수정: "Field lease 갱신이 게임 루프 밖에서 월드를 수정하던 문제", "Gateway lease 갱신에서 Field 하나의 실패가 다른 맵 접속자까지 끊던 문제와 타이머 재진입", "거래 확정 중복 정산, 귀속 아이템 거래 허용", "포털 전이 실패 시 전이 중 상태에 갇히던 문제" |
| `b0c0135` | 2026-10-22 | 공개 전 리뷰 반영. "Gateway lease 갱신이 맵·채널 전이(commit 뒤 activate 전) 중인 세션을 떠나온 Field의 `없음` 응답으로 닫던 경쟁 수정", 거래 계약 검사 회귀 수정 |

나머지 36개는 `feat: complete T16 to T20 field runtime` 같은 **기능 단위** 커밋이라 그 안에서 고쳐진 버그가 이력에 따로 보이지 않는다. 저장소가 겪은 실패의 더 넓은 기록은 `docs/lessons-learned.md`가 맡는다. 이 절의 다섯 건은 모두 **공개를 준비하던 마지막 이틀의 두 커밋**에서 고쳐졌다. 발견 방법은 커밋 설명에 적혀 있지 않지만 `b0c0135`의 제목이 "공개 전 리뷰 반영"이고, 시험이 같이 들어가지 않았다는 정황(29.4.5)으로 보아 시험이 아니라 읽기와 점검에서 나온 것으로 보인다. 만든 사람이 쓰면서 못 본 것을 다시 읽다가 찾았다는 뜻이고, 29.5의 체크리스트가 존재하는 이유다.

diff 읽는 법: `-`로 시작하는 줄이 지워진 줄, `+`가 추가된 줄, 공백으로 시작하는 줄이 그대로인 앞뒤 문맥이다. `@@ -63,6 +63,8 @@`는 "옛 파일 63행부터 6줄이 새 파일 63행부터 8줄이 되었다"는 뜻이다. 아래 diff는 `git show 해시 -- 경로`의 출력에서 변경 덩어리(hunk)를 **그대로** 옮긴 것이다. 줄 번호는 그 커밋 시점의 것이라 현재 파일과 다르다. 현재 코드는 29.3의 인용을 본다.

### 29.4.1 `b0c0135`: 전이 중 lease 갱신 경쟁 (유형 9, 1)

**증상.** 포털이나 채널 이동 중에 가끔 연결이 끊긴다. 경고 로그는 없다(`docs/lessons-learned.md` 1절 표의 마지막 행).

**원인.** Gateway는 5초마다 자기가 쥔 모든 입장을 Field에 갱신한다. 이 타이머는 맵·채널 전이와 **무관하게** 돈다. 전이는 prepare → commit → activate 세 단계(18장)이고, commit 단계에서 출발 Field가 캐릭터를 저장하고 반납하고 등록소에서 지운다. commit이 끝나고 activate가 끝나기 전에는 이 캐릭터가 **어느 Field에도 정식으로 없다**. 이 틈에 갱신 타이머가 출발 Field에 `renew`를 보내면 출발 Field는 "없음(Missing)"이라고 답한다. 옛 코드는 "없음"을 "Field가 이 입장을 잃었다"로만 읽었다.

![commit과 activate 사이 틈에 갱신이 끼어들 때 수정 전에는 세션이 닫히고 수정 뒤에는 건너뛰는 애니메이션](../images/ch29-renew-race.svg)

위 애니메이션은 시간을 0~300ms로 확대한 것이다(각 시각은 설명을 위해 가정한 값이다). 위쪽이 수정 전, 아래쪽이 수정 뒤다. 파란 세로선이 흐르는 시간이고 8번째 초쯤 끝난다.

**고침.** 변경은 세 덩어리다.

```diff
@@ -63,6 +63,8 @@ public sealed class FieldAdmissionProcessor : IDisposable
     private readonly ConcurrentDictionary<string, FieldAdmissionCommand> _active = new();
     // 끊겼지만 아직 돌아올 수 있는 입장. 키는 재개 토큰이다.
     private readonly ConcurrentDictionary<string, DetachedAdmission> _detached = new();
+    // 맵·채널 전이가 진행 중인 세션. 떠나온 Field 의 commit 뒤 목적지 activate 전까지는 어느 Field 에도 정식으로 없다.
+    private readonly ConcurrentDictionary<string, byte> _transferring = new();
     private readonly Thread[] _workers;
     private readonly string _gatewayInstanceId = Guid.NewGuid().ToString("N");
     private readonly Timer _renewTimer;
@@ -563,7 +565,13 @@ public sealed class FieldAdmissionProcessor : IDisposable
         if (!Guid.TryParseExact(request.TransferId, "N", out _) || !_active.TryGetValue(request.SessionId, out var current)
             || current.AdmissionId != request.AdmissionId || current.RouteEpoch != request.RouteEpoch || current.User.MapId != request.SourceMapId
             || !_routes.TryGet(request.SourceMapId, current.User.ChannelId, out var source)) return;
+        if (!_transferring.TryAdd(request.SessionId, 0)) return;
+        try { await TransferAsync(request, current, source, token); }
+        finally { _transferring.TryRemove(request.SessionId, out _); }
+    }
 
+    private async Task TransferAsync(FieldTransferRequest request, FieldAdmissionCommand current, FieldRouteOptions source, CancellationToken token)
+    {
         // 사람이 채널을 골랐으면 그 번호를 그대로 쓴다. 그러지 않았으면 맵 종류가 정한다 —
         // 보통 맵은 지금 채널을 그대로 따라가고, 인스턴스 맵은 파티 단위로 빈 자리를 배정받는다.
         var chosenChannel = request.TargetChannelId > 0;
@@ -800,7 +808,8 @@ public sealed class FieldAdmissionProcessor : IDisposable
             || result.RenewedAdmissionIds.Intersect(result.MissingAdmissionIds).Any()) { Close(routeGroup); return; }
         foreach (var item in routeGroup.Where(item => result.MissingAdmissionIds.Contains(item.Value.AdmissionId)))
         {
-            _active.TryRemove(item.Key, out _);
+            // 전이 중이거나 이미 다른 Field 로 옮겨 갔으면 떠나온 Field 에 없는 것이 정상이다. 끊으면 이동하던 사람이 튕긴다.
+            if (_transferring.ContainsKey(item.Key) || !_active.TryRemove(item)) continue;
             _tokens.Release(item.Value.User.AccountId, item.Value.User.AccountOwnerToken);
             _connections.Close(item.Key);
         }
```
*`git show b0c0135 -- GatewayServer/Handlers/FieldAdmissionProcessor.cs`에서 변경 덩어리를 그대로 옮겼다(diff 형식, 줄 번호는 그 커밋 시점의 것)*

세 덩어리를 차례로 읽는다.

1. **첫 덩어리.** "전이가 진행 중인 세션" 집합 `_transferring`이 새로 생겼다. 주석이 이유를 적는다. 떠나온 Field의 commit 뒤 목적지 activate 전까지는 어느 Field에도 정식으로 없다.
2. **둘째 덩어리.** `TransferAsync`가 둘로 갈라졌다. 앞 메서드는 가드와 `_transferring` 관리만 하고(`TryAdd`로 넣고 `finally`에서 뺀다), 실제 일은 안쪽 `TransferAsync(request, current, source, token)`가 한다. `TryAdd`가 실패하면 **같은 세션의 두 번째 전이 요청은 버린다.** 이것은 이 커밋이 같이 심은 부수 효과다. 같은 세션의 전이 요청이 겹쳐 와도 하나만 진행한다(check-then-act를 `TryAdd` 한 번의 원자 연산으로 푼 사례, 유형 1).
3. **셋째 덩어리.** 갱신 응답에서 "없음"을 받은 세션을 처리하는 곳이다. 옛 코드는 무조건 `_active`에서 지우고 계정 lease를 반납하고 연결을 닫았다. 새 코드는 `if (_transferring.ContainsKey(item.Key) || !_active.TryRemove(item)) continue;`로 **건너뛴다.** 앞 조건은 "전이 중이면 없음이 정상"이다. 뒤 조건 `_active.TryRemove(item)`은 `KeyValuePair`를 받는 `TryRemove`로, **키와 값이 모두 같을 때만** 지운다. 이 갱신이 시작된 뒤 전이가 끝나 `_active`의 값이 새 경로로 바뀌었다면 값이 달라 지우지 않는다. 낡은 값을 들고 이미 옮겨 간 세션을 닫는 일을 막는 조건이다(18장 18.5.8).

**고친 뒤에도 남은 것.**

- **반대편은 그대로다.** 전이 도중에 세션이 **끊기는** 경우는 다른 코드(`Disconnected`)가 맡는데 전이는 그 사실을 모르고 끝까지 간다. 도착 Field의 캐릭터가 아무 Gateway도 갱신해 주지 않는 고아로 15초 서 있다(사례 2.3, 18장 18.5.8, 도출).
- **시험이 없다.** 이 커밋의 변경 파일에는 전이·갱신을 다루는 시험이 없다. `FieldAdmissionProcessor`를 만드는 단위 시험은 `Dispose` 한 건(`GatewayLifecycleTests.AdmissionProcessorCanBeDisposedByStopAndContainer`)뿐이고 갱신·전이 로직은 부르지 않는다(`tests/`를 `RenewActive`, `RenewOnce`, `_transferring`으로 검색해 0건, 직접 실행).
- **발생 확률은 계산값이다.** 18장은 틈의 길이와 갱신 주기에서 "약 2~4%의 전이"를 계산했다고 적었고 재 보지 않았다고 밝혔다. 이 장도 재지 않았다.

**교훈.** "없음"이라는 응답은 뜻이 둘이다. **잃었다**와 **옮겨 가는 중이다.** 응답 하나에 뜻이 둘이면 판정하는 쪽이 상태 표시(`_transferring`)로 둘을 가려야 한다. 그리고 정당한 일시적 불일치를 오류로 읽는 판정은 **드물게** 틀리므로 로그도 시험도 없이 오래 남는다.

### 29.4.2 `a568a9d`와 `b0c0135`: 귀속 아이템 규칙이 동시성 검사를 깨뜨렸다 (유형 1, 검증의 낡음)

이 건은 동시성 버그라기보다 **동시성 시험이 도메인 규칙의 변경에 낡은** 사례다. `a568a9d`는 "귀속 아이템 거래 허용"이라는 결함을 고쳤다. 정산이 내놓은 아이템이 **귀속(`Tradable=0`) 아이템이 아닌지**를 보게 한 것이다.

```diff
@@ -407,12 +407,14 @@ public sealed class EconomyRepository(IRelationalConnectionFactory connections,
         if (owned < gold) return null;
         if (characterItemId <= 0) return owned;
 
-        // 내놓은 아이템이 본인 것이고, 정상 상태이며, 장착 중이 아니어야 한다.
-        if (await ScalarAsync(connection, transaction, "SELECT CharacterItemId FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
-                ("@item", characterItemId), ("@id", characterId)) is null) return null;
+        // 내놓은 아이템이 본인 것이고, 정상 상태이며, 장착 중이 아니고, 귀속(Tradable=0)이 아니어야 한다.
+        var code = await ScalarAsync(connection, transaction, "SELECT Code FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
+            ("@item", characterItemId), ("@id", characterId));
+        if (code is null) return null;
         if (await ScalarAsync(connection, transaction, "SELECT Slot FROM CharacterEquipment WHERE CharacterId=@id AND CharacterItemId=@item", token,
                 ("@id", characterId), ("@item", characterItemId)) is not null) return null;
-        return owned;
+        var item = await ItemAsync(Convert.ToInt32(code), token);
+        return item is { Tradable: true } ? owned : null;
     }
 
     private async Task ApplyTradeSideAsync(DbConnection connection, DbTransaction transaction, long characterId,
```
*`git show a568a9d -- DBWorkerServer/EconomyRepository.cs`에서 변경 덩어리를 그대로 옮겼다(diff 형식, 줄 번호는 그 커밋 시점의 것)*

규칙이 생기자 DB 계약 검사의 거래 시험이 걸렸다. 그 시험은 두 캐릭터가 서로의 아이템을 **동시에** 정산하려는 경쟁을 시험한다(`tradeA`, `tradeB`를 `Task.WhenAll`로 동시에 보내 하나는 성공, 하나는 `NotFound`를 기대한다). 준비 데이터는 왼쪽 캐릭터의 아이템 2101만 거래 가능(`Tradable=1`)으로 만들고 오른쪽 캐릭터의 아이템 2102는 그대로 두었다. 2102가 귀속이었다면 새 규칙에서 **두 정산이 모두 `NotFound`**가 되어 "성공 하나" 기대가 깨진다. 커밋 설명("거래 계약 검사 준비 데이터를 귀속 아이템 차단에 맞추고")과 아래 diff가 2102를 거래 가능 목록에 더한 것으로 보아 그렇게 읽는다(추론이다. 그 시점의 검사를 돌려 보지는 않았다). 다음 날 `b0c0135`가 준비 데이터를 고치고 **귀속 아이템 거절을 직접 겨누는 검사를 추가**했다.

```diff
@@ -400,17 +400,17 @@ internal static partial class DatabaseContractVerification
         var characters = new CharacterRepository(connections, dialect, options);
         var leftId = await CreateCharacterAsync(characters, 1, accountId, $"L{Guid.NewGuid():N}"[..8]);
         var rightId = await CreateCharacterAsync(characters, 1, accountId + 1, $"R{Guid.NewGuid():N}"[..8]);
-        Require(leftId > 0 && rightId > 0, "V07 content character setup failed.");
+        Require(leftId > 0 && rightId > 0, "content contract: content character setup failed.");
 
         var q = dialect.QuoteIdentifier;
         await using (var master = await allConnections.OpenAsync("Master"))
         {
-            await ExecuteAsync(master, $"UPDATE {q("Item")} SET {q("Price")}=10,{q("Tradable")}=1 WHERE {q("Code")}=2101");
+            await ExecuteAsync(master, $"UPDATE {q("Item")} SET {q("Price")}=10,{q("Tradable")}=1 WHERE {q("Code")} IN (2101,2102)");
             await ExecuteAsync(master,
                 $"INSERT INTO {q("Item")} ({q("Code")},{q("Type")},{q("Name")},{q("Hp")},{q("Mp")},{q("Tradable")},{q("Price")},{q("LimitLevel")},{q("Attack")},{q("Defence")},{q("ImageNumber")}) VALUES (2104,'Hat','Contract Hat',0,0,1,10,2,0,4,4)");
             await ExecuteAsync(master,
                 $"INSERT INTO {q("Quest")} ({q("QuestId")},{q("Name")},{q("Kind")},{q("TargetId")},{q("TargetCount")},{q("RequiredLevel")},{q("RewardExp")},{q("RewardGold")},{q("RewardItemCode")},{q("Enabled")}) "
-                + $"SELECT 7001,'V07 Quest',0,1,1,1,1,1,0,1 WHERE NOT EXISTS (SELECT 1 FROM {q("Quest")} WHERE {q("QuestId")}=7001)");
+                + $"SELECT 7001,'Contract Quest',0,1,1,1,1,1,0,1 WHERE NOT EXISTS (SELECT 1 FROM {q("Quest")} WHERE {q("QuestId")}=7001)");
         }
         long leftItemId;
         long rightItemId;
@@ -441,14 +441,29 @@ internal static partial class DatabaseContractVerification
         var trades = await Task.WhenAll(tradeA, tradeB);
         Require(trades.Count(result => result.Result == 0) == 1
             && trades.Count(result => result.Result == (int)EconomyResult.NotFound) == 1,
-            $"V07 trade lock/order contract failed: {string.Join(',', trades.Select(result => result.Result))}");
+            $"content contract: trade lock/order contract failed: {string.Join(',', trades.Select(result => result.Result))}");
+
+        // 귀속(Tradable=0) 아이템은 거래에 내놓을 수 없다. 위 거래로 2101은 오른쪽 캐릭터 소유가 됐다.
+        long boundItemId;
+        await using (var game = await allConnections.OpenAsync("Game1"))
+        {
+            await ExecuteAsync(game, $"INSERT INTO {q("CharacterItem")} ({q("CharacterId")},{q("Code")},{q("Quantity")}) VALUES (@id,2103,1)", ("@id", leftId));
+            boundItemId = Convert.ToInt64(await ScalarAsync(game,
+                $"SELECT {q("CharacterItemId")} FROM {q("CharacterItem")} WHERE {q("CharacterId")}=@id AND {q("Code")}=2103 ORDER BY {q("CharacterItemId")} DESC LIMIT 1", ("@id", leftId)));
+        }
+        var boundTrade = await economy.TradeSettleAsync(new TradeSettleRequestData
+        {
+            WorldId = 1, CommandId = Guid.NewGuid().ToString("N"), LeftCharacterId = leftId,
+            LeftCharacterItemId = boundItemId, RightCharacterId = rightId, RightCharacterItemId = leftItemId,
+        }, CancellationToken.None);
+        Require(boundTrade.Result == (int)EconomyResult.NotFound, $"content contract: bound item was tradable. Result={boundTrade.Result}");
 
         var owner = "field:v07";
         var acquired = await characters.AcquireAsync(new RuntimeAcquireRequest
         {
             WorldId = 1, CharacterId = leftId, OwnerId = owner, RequestId = Guid.NewGuid().ToString("N"),
         }, CancellationToken.None);
-        Require(acquired.Result == 0 && acquired.Data is not null, "V07 runtime acquire failed.");
+        Require(acquired.Result == 0 && acquired.Data is not null, "content contract: runtime acquire failed.");
         var ownerEpoch = acquired.Data!.OwnerEpoch;
 
         var purchases = await Task.WhenAll(
```
*`git show b0c0135 -- tests/ImplementationChecks/DatabaseContractVerification.cs`에서 변경 덩어리를 그대로 옮겼다(diff 형식, 줄 번호는 그 커밋 시점의 것)*

**읽을 것.** (1) 준비 데이터를 `Code=2101`에서 `Code IN (2101,2102)`로 넓혔다. (2) 새 검사는 `Tradable=0`인 2103을 새로 넣고 그 아이템을 내놓은 정산이 `NotFound`인지 확인한다(`bound item was tradable`).

**교훈.** 동시성 시험은 **준비 데이터와 규칙에 이중으로 묶여** 있다. 도메인 규칙이 바뀌면 시험의 준비 데이터가 낡고, 낡은 준비 데이터는 시험을 "경쟁이 막혔는가"가 아니라 "준비가 맞는가"로 바꾼다. `docs/lessons-learned.md` 9절의 "검증이 실패하면 두 번째로 의심할 것은 검증 자신"이다. 이 사례가 좋은 점은 검사의 회귀가 **다음 커밋(하루 뒤)에서 고쳐졌다**는 것이다. 규칙을 바꾼 쪽이 검사의 낡음을 놓치지 않았다.

### 29.4.3 `a568a9d`: lease 갱신이 HTTP 스레드에서 월드를 고쳤다 (유형 6)

**증상.** 없다. 드물게 `Dictionary` 손상이나 사라지지 않는 캐릭터가 생길 수 있었다(코드에서 도출. 재현하지 않았다).

**원인.** Gateway의 `renew` 요청은 Field의 HTTP 엔드포인트(Kestrel 스레드)에서 처리된다(`FieldServer/Program.cs:168-175`, `registry.Renew(...)`를 부른다). 옛 `AdmissionRegistry.Renew`는 맨 앞에서 `RemoveExpiredUnsafe()`를 불렀고 그 함수는 **만료된 입장을 월드에서 제거**했다(`_world.Remove(id, out _)`). `FieldWorld`는 일반 `Dictionary` 세 개를 가진 **게임 루프 전용** 객체다(`FieldWorld.cs:19-21`). 그러니 HTTP 스레드가 루프와 동시에 월드의 사전을 고친 셈이다(사례 6.1과 같은 모양).

```mermaid
sequenceDiagram
  autonumber
  participant G as Gateway
  participant H as Field HTTP 스레드
  participant R as AdmissionRegistry
  participant L as 게임 루프 (풀의 한 스레드)
  participant W as FieldWorld (Dictionary)
  G->>H: POST renew
  H->>R: Renew
  Note over R: 옛 코드: 앞머리에서 RemoveExpiredUnsafe()
  R->>W: Remove(만료 입장)  [HTTP 스레드]
  L->>W: Tick가 사전을 순회  [루프]
  Note over W: 두 스레드가 같은 Dictionary를 동시에 고친다
```

**고침.**

```diff
@@ -141,16 +140,20 @@ public sealed class AdmissionRegistry : SharedDiscovery.IServiceLoadProbe
         }
     }
 
+    /// <summary>
+    /// Gateway 의 lease 갱신. HTTP 스레드에서 불리므로 월드를 건드리지 않는다 —
+    /// 이미 만료된 입장은 "없음"으로만 답하고, 제거와 마지막 저장은 루프의 <see cref="TakeExpired"/> 가 맡는다.
+    /// </summary>
     public FieldRenewResponse Renew(string gatewayInstanceId, IReadOnlyCollection<string> admissionIds)
     {
         lock (_gate)
         {
-            RemoveExpiredUnsafe();
+            var now = _timeProvider.GetTimestamp();
             var response = new FieldRenewResponse();
             foreach (var admissionId in admissionIds)
             {
                 if (_entries.TryGetValue(admissionId, out var entry)
-                    && entry.Request.GatewayInstanceId == gatewayInstanceId)
+                    && entry.Request.GatewayInstanceId == gatewayInstanceId && !IsExpired(entry, now))
                 {
                     _entries[admissionId] = entry with { LastRenewedTimestamp = _timeProvider.GetTimestamp() };
                     response.RenewedAdmissionIds.Add(admissionId);
@@ -161,21 +164,15 @@ public sealed class AdmissionRegistry : SharedDiscovery.IServiceLoadProbe
         }
     }
 
-    public void RemoveExpired()
-    {
-        lock (_gate) RemoveExpiredUnsafe();
-    }
-
     public IReadOnlyList<PlayerState> TakeExpired()
     {
         lock (_gate)
         {
             var expired = new List<PlayerState>();
             var now = _timeProvider.GetTimestamp();
-            var lease = TimeSpan.FromSeconds(_options.LeaseSeconds);
             foreach (var (id, entry) in _entries.ToArray())
             {
-                if (_timeProvider.GetElapsedTime(entry.LastRenewedTimestamp, now) < lease) continue;
+                if (!IsExpired(entry, now)) continue;
                 expired.Add(entry.Player);
                 RemoveUnsafe(id, entry);
             }
```
*`git show a568a9d -- FieldServer/AdmissionRegistry.cs`에서 변경 덩어리를 그대로 옮겼다(diff 형식, 줄 번호는 그 커밋 시점의 것)*

두 덩어리를 읽는다.

1. **`Renew`**에서 `RemoveExpiredUnsafe()`가 사라지고, 대신 항목이 **만료되었는지 보고** 만료되었으면 "없음"으로만 답한다(`!IsExpired(entry, now)`). 월드는 건드리지 않는다. 주석이 새 규칙을 적는다. "HTTP 스레드에서 불리므로 월드를 건드리지 않는다."
2. **제거는 `TakeExpired`가 맡는다.** `RemoveExpired()`라는 공개 메서드(루프 밖에서도 부를 수 있던 길)가 **없어졌다.** 길을 지워서 규칙을 지킨 방식이다. `TakeExpired`는 `FieldRuntime.CleanExpiredAsync`가 `OnLoopAsync` 안에서 부르므로(`FieldRuntime.cs:1279-1295`) 루프 안이다. 마지막 저장과 lease 반납도 거기서 한다.

29.3.5의 직접 실행 표가 이 구분을 눈으로 보여 준다. 만료된 입장에 `Renew`가 오면 Missing으로 답하는데 `Renew` 직후에도 등록이 1건 그대로고, 이어서 `TakeExpired`가 회수한다(실제 `AdmissionRegistry`, `FakeTimeProvider`).

**고친 뒤에도 남은 것.**

- 규칙은 여전히 **주석과 공개 메서드의 부재**로 지켜진다. 컴파일러가 막지 않으므로 누군가 `_world.Remove`를 다시 HTTP 경로에서 부르면 같은 버그가 돌아온다.
- 시험이 없다. `registry.Renew`를 부르는 시험은 ImplementationChecks의 한 줄(`tests/ImplementationChecks/Program.cs:503`)뿐이고 만료된 항목의 응답이나 월드 불변은 겨누지 않는다.

**교훈.** 스레드 경계를 지키는 가장 강한 방법은 **경계를 넘는 길 자체를 없애는 것**(메서드를 지운다)이고, 그다음이 주석, 그다음이 시험이다. 이 수정은 첫째 방법을 썼다.

### 29.4.4 `a568a9d`: 한 Field의 실패가 다른 맵 접속자를 끊고, 타이머가 겹쳤다 (유형 6, 1)

이 커밋은 Gateway의 `RenewActive` 한 곳에서 **두 가지 결함**을 함께 고쳤다.

**결함 A. 한 Field의 실패가 번진다.** Gateway의 입장 목록 `_active`를 200개씩 묶어(`Chunk(200)`) 처리하는데, 한 묶음에는 **여러 맵·채널의 접속자가 섞인다.** 맵·채널마다 담당 Field가 다르므로 묶음 안을 다시 (맵, 채널) 단위로 나눠 Field마다 HTTP 호출을 한다. 옛 코드는 한 Field가 비성공 응답을 주거나 응답 형식이 어긋나면 `Close(group)`을 불렀다. `group`은 **묶음 전체**다. 하나의 Field가 실패하면 같은 묶음에 든 **다른 Field의 접속자까지** 연결이 닫혔다.

```diff
-                    if (!response.IsSuccessStatusCode) { Close(group); continue; }
-                    var result = response.Content.ReadFromJsonAsync<FieldRenewResponse>().GetAwaiter().GetResult();
-                    var requested = routeGroup.Select(item => item.Value.AdmissionId).ToHashSet();
-                    if (result is null || result.Result != 0 || !requested.SetEquals(result.RenewedAdmissionIds.Concat(result.MissingAdmissionIds))
-                        || result.RenewedAdmissionIds.Intersect(result.MissingAdmissionIds).Any()) { Close(group); continue; }
```
*`git show a568a9d -- GatewayServer/Handlers/FieldAdmissionProcessor.cs`에서 변경 덩어리를 그대로 옮겼다(diff 형식, 줄 번호는 그 커밋 시점의 것)*

`Close(group)`이 두 군데에 있다. 지금 코드는 `Close(routeGroup)`이라 실패한 Field의 접속자만 닫는다.

또 하나가 옛 `try`의 위치다. 옛 코드는 `try`가 **모든 묶음을 감싸고** 있어 한 묶음에서 예외가 나면 남은 묶음의 갱신이 통째로 건너뛰어졌다(`catch`가 마지막에 한 번). 새 코드는 묶음마다 `try`/`catch`를 두어 하나가 실패해도 다음을 이어 간다.

```diff
@@ -743,61 +762,64 @@ public sealed class FieldAdmissionProcessor : IDisposable
     {
         // 5초 주기라 표본 비용이 문제되지 않는다. 갱신 실패를 로그에서 이어 읽으려면 상관 ID가 있어야 한다.
         using var activity = GatewayTracing.Source.StartActivity("field renew", ActivityKind.Internal);
-        try
+        var active = _active.ToArray();
+        if (active.Length == 0) return;
+        foreach (var group in active.Chunk(200))
         {
-            var active = _active.ToArray();
-            if (active.Length == 0) return;
-            foreach (var group in active.Chunk(200))
+            // 맵·채널마다 담당 Field 가 다르다. 한 Field 의 실패가 다른 Field 접속자에게 번지지 않게 묶음별로 따로 처리한다.
+            foreach (var routeGroup in group.GroupBy(item => (item.Value.User.MapId, item.Value.User.ChannelId)))
             {
-                var routeGroups = group.GroupBy(item => (item.Value.User.MapId, item.Value.User.ChannelId));
-                foreach (var routeGroup in routeGroups)
```
*`git show a568a9d -- GatewayServer/Handlers/FieldAdmissionProcessor.cs`에서 변경 덩어리를 그대로 옮겼다(diff 형식, 줄 번호는 그 커밋 시점의 것)*

**결함 B. 타이머가 겹친다.** 갱신은 `System.Threading.Timer`가 5초마다 부른다. 타이머 콜백은 **앞의 호출이 끝나기를 기다리지 않는다.** Field 응답이 5초보다 느리면 두 번째 호출이 첫 번째와 겹쳐 같은 입장을 두 번 정리할 수 있다. 같은 `_active`를 두 스레드가 순회하며 `TryRemove`·`Close`를 하는 모양이다. 수정은 `Interlocked.Exchange`로 "이미 돌고 있으면 이번 주기는 건너뛴다"를 한 줄에 넣은 것이다.

```diff
@@ -105,11 +106,22 @@ public sealed class FieldAdmissionProcessor : IDisposable
             _workers[i] = new Thread(Run) { IsBackground = true, Name = $"FieldAdmission-{i}" };
             _workers[i].Start();
         }
-        _renewTimer = new Timer(_ => { RenewActive(); MaintainDetached(); }, null,
+        _renewTimer = new Timer(_ => RenewOnce(), null,
             TimeSpan.FromSeconds(Math.Max(1, _options.FieldRenewIntervalSeconds)),
             TimeSpan.FromSeconds(Math.Max(1, _options.FieldRenewIntervalSeconds)));
     }
 
+    /// <summary>
+    /// 타이머 콜백은 이전 실행이 끝나기를 기다리지 않는다. Field 응답이 주기(5초)보다 늦으면 갱신이 겹쳐
+    /// 같은 입장을 두 번 정리할 수 있으므로, 앞의 실행이 남아 있으면 이번 주기는 건너뛴다.
+    /// </summary>
+    private void RenewOnce()
+    {
+        if (Interlocked.Exchange(ref _renewing, 1) == 1) return;
+        try { RenewActive(); MaintainDetached(); }
+        finally { Volatile.Write(ref _renewing, 0); }
+    }
+
     public int WorldId => _options.WorldId;
     public string GatewayInstanceId => _gatewayInstanceId;
 
```
*`git show a568a9d -- GatewayServer/Handlers/FieldAdmissionProcessor.cs`에서 변경 덩어리를 그대로 옮겼다(diff 형식, 줄 번호는 그 커밋 시점의 것)*

`Interlocked.Exchange(ref _renewing, 1) == 1`이 check-then-act를 **한 번의 원자 연산**으로 바꾼다. 읽고 쓰는 두 줄이면 겹치는데 교환(exchange)은 이전 값을 돌려주면서 새 값을 쓰므로 둘 중 하나만 0을 본다. 현재 코드(`FieldAdmissionProcessor.cs:120-125`)가 그대로 이 모양이다.

**고친 뒤에도 남은 것.** (코드 읽기, 재현하지 않았다.)

- **비성공 응답이 여전히 묶음 전체를 닫는다.** `RenewRouteGroup`은 `!response.IsSuccessStatusCode`이면 `Close(routeGroup)`을 부른다. 예외는 견디게 되었지만 Field가 일시적으로 503(종료 중)을 돌려주거나 설정 불일치로 401을 돌려주면 **그 (맵, 채널)의 접속자 전원이 닫힌다.** 일시 오류와 영구 거절을 가르지 않는 것이다. 영향 범위는 해당 Field 하나로 좁아졌으나 **그 Field의 접속자에게는 여전히 전체 끊김**이다.
- 시험이 없다(`RenewActive`, `RenewOnce` 검색 0건). 시험을 넣으려 했으나 `FieldAdmissionProcessor`의 갱신 경로가 private이고 Redis 저장소(`HandoverStore`)·연결 관리자·HTTP 클라이언트를 구체 타입으로 쥐고 있어 주입 지점이 먼저 필요하다(T2에서 못 한 것).

**교훈.** (1) **일괄 처리의 오류 격리 단위는 일의 단위(여기서는 Field)여야 한다.** 묶음의 단위(200개)가 오류의 단위가 되면 무관한 것이 같이 죽는다. (2) **타이머 콜백은 재진입한다.** 타이머를 쓰는 곳마다 "이 콜백이 겹치면?"을 묻는다. 25장 25.5 전수조사의 T 항목(타이머·콜백·루프의 예외, 11행)이 같은 질문의 목록이다.

### 29.4.5 다섯 건에서 읽는 공통 패턴

| 건 | 유형 | 고쳐진 시점 | 고침의 방식 | 시험 동반 |
| --- | --- | --- | --- | --- |
| 거래 확정 중복 정산 (29.3.1) | 1 | `a568a9d` 공개 준비 | 상태 표시(`Settling`)를 루프 안에서 켠다 | 없음 |
| 전이 중 갱신 경쟁 (29.4.1) | 9, 1 | `b0c0135` 공개 전 리뷰 반영 | 상태 표시(`_transferring`)와 값까지 비교하는 `TryRemove` | 없음 |
| 귀속 규칙과 검사 회귀 (29.4.2) | 검증 | `a568a9d`, 다음 날 `b0c0135` | 준비 데이터를 고치고 직접 겨누는 검사를 추가 | **있음** (이 건만) |
| HTTP 스레드의 월드 수정 (29.4.3) | 6 | `a568a9d` 공개 준비 | 경계를 넘는 길을 지운다 | 없음 |
| 갱신 오류 격리·타이머 재진입 (29.4.4) | 6, 1 | `a568a9d` 공개 준비 | 오류 격리 단위를 줄이고 `Interlocked.Exchange` | 없음 |

세 가지가 눈에 들어온다.

1. **고치는 방식이 두 가지로 모인다.** 상태 표시를 달아 틈을 닫거나(`Settling`, `_transferring`), 경계를 넘는 길을 없앤다(`RemoveExpired` 삭제, `Interlocked.Exchange`). 둘 다 **조건부 판정을 한 번의 원자적 동작에 넣는 것**이다.
2. **다섯 건 중 네 건에는 회귀 시험이 같이 들어가지 않았다.** 코드는 고쳐졌고 같은 버그가 돌아와도 알려 줄 장치는 없다. 단위 시험 지침("이걸 지우면 어떤 실제 버그를 놓칠까")으로 보면 이 네 건은 **시험을 만들 가치가 있는 쪽**이다. 이 건들이 놓칠 버그가 구체적이기 때문이다. 어떤 시험이 어울리는지는 29.8에서 다룬다.
3. **시험이 같이 오지 않았다는 사실이 발견 경로를 말해 준다.** 이 건들은 시험이 빨간불을 켜서가 아니라 읽고 점검하다가 찾은 것으로 보인다. 그래서 체크리스트가 다음 절이다.

---

## 29.5 신입이 쓰는 동시성 코드 리뷰 체크리스트

앞 절의 다섯 건은 시험이 아니라 읽기에서 나왔다. 그렇다면 읽는 법을 연습할 수 있다. 리뷰에서 찾는 것은 버그가 아니라 **가정**이다. 코드 한 줄이 "이 값은 이대로다", "이 일은 한 번만 일어난다", "이 객체는 나만 만진다"를 암묵적으로 믿고 있는지 본다. 아래 표는 29.3의 열 유형에서 뽑은 **"이 모양을 보면 이렇게 묻는다"** 목록이다. 마지막 열은 이 저장소에서 그 모양이 실제로 문제였던 자리다.

| # | 이 모양을 보면 | 이렇게 묻는다 | 이 저장소의 예 |
| ---: | --- | --- | --- |
| 1 | `if (...) { ... }` 사이에 **`await`** | 이 `await` 앞에서 확인한 것이 뒤에서도 참인가. 사이에 다른 일감이 끼면 무엇이 달라지나 | 거래 `BothConfirmed` (29.3.1) |
| 2 | 루프 일감 하나가 끝나고 **다른 일감**에서 이어받는 상태 | 두 일감 사이에 "처리 중" 표시가 있는가 | `Settling`, `_transferring` |
| 3 | `ContainsKey`/`TryGetValue` 뒤에 쓰기 | 두 호출 사이에 다른 스레드가 같은 키를 쓰면. `TryAdd`·`GetOrAdd` 한 번으로 줄일 수 있나 | `_transferring.TryAdd` (29.4.1) |
| 4 | 이벤트 핸들러 둘이 같은 컬렉션을 만진다 | 이벤트 순서가 뒤집히면 무엇이 남나. "이미 끝났다"를 기억하는가 | `Register`/`Unregister` (29.3.2) |
| 5 | 이벤트가 **다른 스레드(풀)**에서 온다 | 순서가 보증된다는 근거가 문서에 있는가 | SuperSocketLite 접속·해제 |
| 6 | `Read` → 고친다 → `Set`/`Save` | 쓸 때 읽은 값이 그대로인지 누가 확인하나. 조건 없는 통째 쓰기인가 | 고치기 전의 `PartyStore.Join` (29.3.3) |
| 7 | 합계·카운터를 `+=`로 | 두 번 불리면 두 번 더해지나. 원본의 응답으로 덮어쓰나 | `RefreshTraded`의 `SetGold(Gold + delta)` |
| 8 | 외부 호출의 **요청 번호**를 매번 `Guid.NewGuid()` | 응답이 사라져 재시도하면 같은 번호를 쓰나. 새 번호면 서버의 멱등이 무력화된다 | `DbWorkerClient.SaveAsync` (29.3.4) |
| 9 | 오류 번호를 **그대로** 다른 계층에 싣는다 | 받는 쪽이 같은 열거형으로 읽는가 | 상점 응답의 7·8 (29.3.4) |
| 10 | "불확실하면 다시 보낸다"는 설계 | 다시 보내는 요청이 정말 같은 요청인가(번호, 지문) | 영수증 지문의 `OwnerEpoch` |
| 11 | 시각을 **두 곳**에서 읽는다 | 같은 시계인가. 두 한도의 값과 방식이 같은가 | 한도 40 대 30 (29.3.5, 고침) |
| 12 | 고정 창(`>= 1초`)으로 횟수를 센다 | 창 경계에서 한 건이 끼면. 토큰 버킷이 낫지 않나 | `PlayerState.SetInput` |
| 13 | 만료·시한 비교 `>=` 와 `>` | 경계값에서 어느 쪽이 살아남나. 시계를 밀어 시험하나 | `IsExpired` (29.3.5) |
| 14 | 클래스 주석의 **"~에서만 만진다"** | 그 규칙을 깨는 호출이 `grep`으로 하나도 없나. `await` 뒤에서 부르는 곳은 | `AnomalyWatch.RecordKill` (29.3.6) |
| 15 | HTTP 핸들러·타이머 콜백에서 **공유 상태**를 만진다 | 이 스레드는 게임 루프가 아니다. 월드를 직접 만지나 | `Renew` 옛 코드 (29.4.3) |
| 16 | `Timer`/`System.Threading.Timer` 콜백 | 앞 호출이 안 끝났는데 다음이 시작하면. 예외가 새면 프로세스가 죽는다 | `RenewOnce`, `Sweep`의 `catch` |
| 17 | 두 필드를 따로 바꾼다 | 읽는 쪽이 두 대입 사이에 끼면. 한 객체에 담아 참조 하나를 바꿀 수 있나 | `StatCatalog.Load` (29.3.6) |
| 18 | 플래그를 **켠다**(`BeginX`, `Settling = true`) | 켠 뒤의 모든 `return`·`throw`에서 끄는가. `try`/`finally`로 끄는 길이 하나인가 | `Transferring` (29.3.7) |
| 19 | 두 단계 획득(DB lease → 등록소) | 둘째가 실패·예외·취소일 때 첫째를 돌려주는가 | `JoinAsync` (29.3.7) |
| 20 | 큐 `TryWrite`·`Enqueue` | 가득 차면 어떻게 되나. 버린 수를 **세는가**. 한 번 가득 찬 뒤 스스로 회복하나 | 송신 루프, `DropWrite` (29.3.8) |
| 21 | 응답을 큐에 넣는데 **상한 하나를 요청과 공유** | 요청이 응답 자리를 먹을 수 있나 | `QueuePublic` 전체 한도(26장) |
| 22 | 같은 사실이 **두 곳**에 있다 | 어느 쪽이 원본인가. 사본은 원본의 응답으로만 고치나 | Field 골드 대 DB (29.3.9) |
| 23 | `catch`가 없는 `while (await ...)` 루프 | 예외가 한 번 나면 이 루프는 영영 끝나나. 누가 알아채나 | `RunTick`, 송신 루프 |
| 24 | `await token` 취소 후 | 월드에서는 빠졌고 저장은 안 된 중간 상태가 있나 | 취소한 `LeaveAsync` (25장) |
| 25 | 일괄 처리 `foreach` 안의 호출 | 한 건의 실패가 나머지를 건너뛰게 하나. 오류의 단위가 일의 단위인가 | 갱신 `Close(group)` (29.4.4) |

**읽는 순서.** 25개를 다 외울 필요는 없다. 아래 순서대로 세 질문만 던져도 대부분 걸린다.

```mermaid
flowchart TD
  A["이 코드는 공유 상태를 바꾸는가?"] -->|아니오| Z["동시성 문제 없음"]
  A -->|예| B["이 줄은 어느 스레드·프로세스에서 도는가?"]
  B -->|"한 곳(게임 루프, 한 샤드)"| C["await 앞뒤에 확인-행동이 걸쳐 있는가?"]
  B -->|"여러 곳"| D["보호가 있는가?<br/>(lock, 원자 연산, 조건부 쓰기)"]
  C -->|예| E["처리 중 표시 또는 원자 연산으로 묶는다"]
  C -->|아니오| F["그 호출이 두 번 오거나 응답이 사라지면?"]
  D -->|없다| G["규칙(주석)만 있나, 구조가 막나?"]
  D -->|있다| F
  F --> H["끝나는 길(예외·취소·종료)에서 반쯤 끝난 상태가 남나?"]
```

**기계로 먼저 걸러 보기.** 사람이 읽기 전에 `grep` 몇 줄이 의심 자리를 줄여 준다. 이 장을 쓰며 저장소 루트에서 직접 실행한 것이다.

```bash
# 재시도해도 새 번호가 나가는 자리 (체크리스트 8번)
grep -rn -E '(RequestId|CommandId)\s*=\s*Guid\.NewGuid' --include=*.cs FieldServer GatewayServer
# 타이머 콜백 (16번)
grep -rn 'new Timer(' --include=*.cs . | grep -v /obj/ | grep -v tests
```

첫 줄은 `FieldServer/Infrastructure/DbWorkerClient.cs`의 세 줄(`acquire`, `save`, `release`)만 찾는다. 모두 **재시도 없이 한 번 부르는** 호출이므로 새 번호 자체는 문제가 아니고, 문제는 사례 4.1에서 본 대로 **저장이 재시도되지 않아서** 응답 유실이 영구 충돌이 되는 것이다. 둘째 줄은 `FieldAdmissionProcessor`의 갱신 타이머와 `AuthTimeoutMonitor`의 정리 타이머 둘을 찾는다. 앞의 것은 겹치면 안 되는 콜백이라 `RenewOnce`가 막고, 뒤의 것은 `Close`가 멱등이라 겹쳐도 해가 없고 `catch`로 예외를 삼킨다(`AuthTimeoutMonitor.cs:46-67`의 주석 "Timer 콜백의 미처리 예외는 프로세스를 죽인다"). 같은 질문의 **서로 다른 답**을 나란히 보는 것이 이 목록의 쓸모다.

> **체크리스트의 한계.** 위 목록은 이 저장소가 겪은 모양에서 뽑았으므로 이 저장소가 겪지 않은 모양(교착, 메모리 모델 재배치, 기아)은 약하다. 교착은 이 저장소가 `lock` 안에서 `await`를 하지 않고(25장 25.6.3), 두 캐릭터를 잠글 때 순서를 맞추는 것(`EconomyRepository.cs:365-378`)으로 피하고 있다. 체크리스트 26번으로 "두 개 이상의 자물쇠를 같은 순서로 잡는가"를 덧붙여 두면 좋다.

---

## 29.6 재현 도구와 기법

버그를 고치기 전에 **한 번은 매번 일어나게** 만들어야 고쳤는지 안다. 드문 버그를 결정적으로 만드는 여섯 가지 기법을 정리하고, 각각이 이 저장소의 어디에 이미 있는지 가리킨다.

![재현 도구 여섯 가지: 결정적 시계, 지연 주입, 프로세스 정지, 스트레스 반복, DB 동시 세션, 가짜 외부 서버](../images/ch29-repro-toolbox.svg)

```mermaid
flowchart TD
  S["재현하고 싶은 것"] --> T{"시간(시각·만료)이<br/>핵심인가?"}
  T -->|예| T1["결정적 시계<br/>FakeTimeProvider"]
  T -->|아니오| U{"순서(누가 먼저)가<br/>핵심인가?"}
  U -->|예| U1["지연 주입<br/>TaskCompletionSource, Task.Delay"]
  U -->|아니오| V{"외부 서버가 느리거나<br/>응답이 사라지는 상황인가?"}
  V -->|예| V1["가짜 외부 서버<br/>또는 프로세스 정지"]
  V -->|아니오| W{"DB 한 문장이 막는지가<br/>핵심인가?"}
  W -->|예| W1["DB 동시 세션<br/>실제 DB 3종"]
  W -->|아니오| X["스트레스 반복<br/>확률을 올린다"]
```

### 29.6.1 결정적 시계: `FakeTimeProvider`

시각을 읽는 코드가 `TimeProvider`를 받으면 시험이 시계를 **손으로 민다**. 15초를 기다리지 않고 14.9초와 15초를 정확히 겨눈다. 저장소의 입장 lease 경계 시험이 이 방법이다.

```csharp
// 시간에 걸린 규칙은 실제로 기다리지 않고 FakeTimeProvider로 시계를 밀어 경계 시점을 그대로 확인한다.
// 버프·쿨다운 만료 경계는 tests/UnitTests가 본다. 여기는 Field 입장 lease만 본다.
static void VerifyInjectedClock()
{
    var time = new FakeTimeProvider();

    // 입장 lease는 LeaseSeconds가 지나야 회수된다.
    var options = new FieldOptions
    {
        WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896,
        MaxCharacters = 1, LeaseSeconds = 15, CleanupIntervalSeconds = 1,
    };
    var registry = new AdmissionRegistry(options, time);
    var join = new FieldJoinRequest
    {
        GatewayInstanceId = Guid.NewGuid().ToString("N"), AdmissionId = Guid.NewGuid().ToString("N"),
        AccountId = 2, CharacterId = 20, NickName = "Lease", WorldId = 1, ChannelId = 1,
    };
    if (registry.Join(join).Result != 0 || registry.Count != 1) throw new InvalidOperationException("lease 검증 준비에 실패했다.");
    time.Advance(TimeSpan.FromSeconds(options.LeaseSeconds - 1));
    if (registry.TakeExpired().Count != 0 || registry.Count != 1) throw new InvalidOperationException("lease가 만료 전에 회수됐다.");
    time.Advance(TimeSpan.FromSeconds(1));
    if (registry.TakeExpired().Count != 1 || registry.Count != 0) throw new InvalidOperationException("lease가 만료된 뒤에도 남아 있다.");
}

```
*`tests/ImplementationChecks/Program.cs:526-549`*

단위 시험 15개 파일이 같은 도구를 쓴다. 이 방법이 어울리는 것은 유형 5(시계)와 만료·쿨다운·속도 제한이다. **한계**는 시계를 읽는 모든 곳이 `TimeProvider`일 때만 통한다는 것이다. `Stopwatch.GetTimestamp()`나 `DateTime.UtcNow`를 직접 읽는 곳은 못 민다. 이 저장소에도 후자가 남아 있다. 게임 로그가 `DateTimeOffset.UtcNow`를 직접 읽고(`SharedObservability/GameLogClient.cs:46`), 레지스트리가 접속 시각을 `DateTime.UtcNow`로 적는다(`ClientConnectionRegistry.cs:28`). 이 둘은 시험에서 밀 수 없다.

### 29.6.2 지연 주입: 드문 끼어들기를 일부러 늦춰서 매번 일어나게

경쟁 조건이 드문 이유는 틈이 마이크로초이기 때문이다. **틈을 일부러 늘리면** 드문 일이 매번 된다. 저장소의 캐릭터 목록 캐시 경주 검사가 정석이다. 느린 목록 조회를 `deferList: true`로 **붙잡아 두고**, 그 사이에 삭제를 끝낸 뒤 조회를 풀어 결과를 본다.

```csharp
    var handler = new CharacterInfoHandler(deferList: true);
    var raceService = new CharacterInfoService(new DbWorkerClient(new TestHttpClientFactory(handler), options), options, redis);
    const long accountId = 7011;
    var cacheKey = $"characters:1:{accountId}:list";
    await redis.GetDatabase().KeyDeleteAsync(cacheKey);
    var list = raceService.ListAsync(new CharacterListRequest { WorldId = 1, AccountId = accountId }, CancellationToken.None);
    await handler.ListRequested.Task.WaitAsync(TimeSpan.FromSeconds(3));
    var deleted = await raceService.DeleteAsync(new CharacterDeleteRequest { WorldId = 1, AccountId = accountId, CharacterId = 1, NickName = "Race", RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
    if (deleted.Result != 0) throw new InvalidOperationException($"Character delete race setup failed. Result={deleted.Result}.");
    handler.ReleaseList();
    if ((await list).Result != 0 || (await redis.GetDatabase().StringGetAsync(cacheKey)).HasValue)
        throw new InvalidOperationException("Character cache generation race verification failed.");
```
*`tests/ImplementationChecks/Program.cs:892-903`*

`handler.ListRequested`(조회가 시작됐다는 신호)를 기다리고, 삭제를 끝낸 뒤, `ReleaseList()`로 조회를 풀어 준다. 순서가 **코드로 고정**되어 있다. 마찬가지로 `FieldRuntimeLeaveTests`는 가짜 DBWorker의 `HoldSaves`와 `TaskCompletionSource`로 "주기 저장이 진행 중인 사이에 퇴장이 들어오는" 순서를 만든다(`tests/UnitTests/FieldRuntimeLeaveTests.cs:9-28`). 게임 루프를 `RunTick`으로 **손으로 한 틱씩** 돌리는 것(`FieldRuntimeFixture.PumpAsync`)도 같은 발상이다. 이 장의 모형도 `Task.Delay(100)`으로 정산 틈을 늘렸다(29.10 실습 1).

**한계.** 주입할 틈(가짜 핸들러, 신호)을 코드가 미리 열어 놓아야 한다. `FieldAdmissionProcessor`처럼 외부 호출이 `HttpClient.Send`와 Redis 호출로 **굳어 있는** 클래스는 틈이 없어 시험하기 어렵다. 이것이 29.4.1·29.4.4의 수정에 시험이 같이 오지 않은 현실적인 이유일 것이다(추측이다).

### 29.6.3 프로세스 정지: `NtSuspendProcess`

외부 서버를 **죽이지 않고** "연결은 받지만 응답이 없는" 상태로 만든다. 죽이면 연결이 거부되어 다른 오류 경로(연결 실패)를 타지만 멈추면 시간 초과 경로를 탄다. 26장은 DBWorker를 14초 정지해 Save 레인이 64 근처까지 차는 것을 보았다.

```powershell
# Windows 전용. 자기가 띄운 프로세스 개체($dbworker)에만 쓴다.
Add-Type -Namespace Nt -Name Api -MemberDefinition '[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h); [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr h);'
[Nt.Api]::NtSuspendProcess($dbworker.Handle)   # 응답이 멈춘다
[Nt.Api]::NtResumeProcess($dbworker.Handle)    # 다시 풀린다
```
*26장 26.7 실습 2의 명령(그 장이 실행으로 확인)을 옮겼다. 이 장에서는 이 명령을 따로 실행하지 않았다.*

어울리는 것은 배압, 시간 초과, 종료, 응답 유실 유형이다. **한계**는 정지 시간(몇 초)에 결과가 좌우되고 이식성이 없다는 것이다(Linux는 `kill -STOP`). 정지가 풀린 뒤 몰려오는 요청도 한 변수다.

### 29.6.4 스트레스 반복: 확률을 올린다

같은 코드를 여러 스레드로 수천 번 겹쳐 돌린다. `Parallel.For`와 `Task.WhenAll`이면 충분하다.

```csharp
    var failures = new ConcurrentBag<string>();
    for (var run = 0; run < 20; run++)
    {
        var watch = new AnomalyWatch(TimeProvider.System);
        try { Parallel.For(0, 8, _ => { for (var i = 0; i < 20000; i++) watch.RecordKill(TimeProvider.System.GetTimestamp()); }); }
        catch (AggregateException e) { foreach (var inner in e.InnerExceptions) failures.Add(inner.GetType().Name); }
    }
```
*이 장이 실행한 임시 코드(저장소 밖)의 발췌: `Program.cs:171-177`*

24장 실습 4와 같은 실험이다.

사례 6.1에서 본 대로 20번 시도에 예외 22~68개가 나왔다(이 장에서 여덟 번 돌린 범위). **통과해도 "없다"의 증거가 못 된다**는 점이 가장 큰 한계다. 스트레스는 있다는 것은 증명하고 없다는 것은 증명하지 못한다. 그리고 실행 환경(코어 수)에 의존한다. 같은 실험이 22개에서 68개까지 흔들린 것이 그 증거다.

### 29.6.5 DB 동시 세션: 한 문장이 정말 막는지

DB가 판정을 맡는 방어(유형 1·3·4의 막힌 사례)는 **실제 DB 엔진에서 동시에 호출**해 확인한다. 저장소의 DB 계약 검사가 `Task.WhenAll`로 같은 요청 둘을 동시에 보내는 것이 이 방법이다(`tests/ImplementationChecks/DatabaseContractVerification.cs:694-703`의 writer 경쟁, 같은 파일 720-729행의 저장 재생, 469-474행의 상점 동시 구매).

```csharp
        var competition = await Task.WhenAll(
            repository.AcquireAsync(acquireRequest, CancellationToken.None),
            repository.AcquireAsync(new RuntimeAcquireRequest
            {
                WorldId = 1,
                CharacterId = characterId,
                OwnerId = "db03:competitor",
                RequestId = Guid.NewGuid().ToString("N")
            }, CancellationToken.None));
        Require(competition.Count(result => result.Result == 0) == 1, "writer lease: writer competition did not select one owner.");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:694-703`*

한계는 둘이다. SQLite는 `DatabaseWriteGate`가 프로세스 안에서 쓰기를 줄 세워서 **DB 자체의 원자성이 아니라 줄 세우기를 시험**하게 된다(27장 27.6.4와 27.8 실습 2의 한계). 그래서 이 방법의 진짜 값은 MySQL과 PostgreSQL에서 나온다. `Run-Checks.ps1`의 기본 실행은 SQLite로, `tools/local/Invoke-DatabaseProviderChecks.ps1`은 MySQL과 PostgreSQL을 띄워 같은 검사를 돌린다. 그리고 요청 둘의 동시 호출은 **두 개**라서 27장의 여덟 writer × 30라운드 같은 반복은 없다.

### 29.6.6 가짜 외부 서버: 원하는 순간에 원하는 실패를

`FakeDbWorkerHandler`는 저장을 몇 번째에 실패시킬지(`FailSaveNumber`), 저장을 붙잡을지(`HoldSaves`), 어느 버전을 받아들일지를 정한다(`tests/UnitTests/FakeDbWorkerHandler.cs:33-130`). 27장의 응답 유실 실험(E6)은 이 방법의 변형으로 "반영하고 실패로 답한다"를 만들었다. 어울리는 것은 재시도, 자원 반납, 실패 경로다. **한계**는 가짜가 현실과 다르면 **거짓 안심**을 준다는 것이다. 가짜 핸들러가 `VersionConflict`를 돌려주는 조건은 이 장을 쓸 때 실제 DB의 다섯 조건 중 둘(`_owner != save.OwnerId || save.ExpectedVersion != _version`)뿐이었다(27장 27.3.4). 지금은 owner·epoch·버전·lease 시한 네 가지를 본다(T4). 남은 하나는 캐릭터 존재/삭제 여부다.

### 29.6.7 도구를 고르는 법

| 알고 싶은 것 | 도구 | 이유 |
| --- | --- | --- |
| 이 시한 경계에서 무슨 일이 | 결정적 시계 | 시계를 밀면 정확히 겨눈다 |
| 이 두 일이 이 순서면 | 지연 주입 | 순서를 코드로 고정한다 |
| 서버가 멈추면 | 프로세스 정지 | 시간 초과 경로를 탄다 |
| 동시에 부르면 깨지나 | 스트레스 반복 | 확률을 올린다. 증명은 못 한다 |
| DB가 막아 주나 | DB 동시 세션 | 실제 엔진이어야 한다 |
| 이 실패가 오면 어떻게 되나 | 가짜 외부 서버 | 실패를 원하는 곳에 낸다 |

**도구의 조합.** 가장 강한 재현은 보통 조합이다. 지연 주입으로 순서를 고정하고 결정적 시계로 시각을 고정하면 시험이 **flaky하지 않다.** 스트레스 반복은 위 도구들로 원인을 찾은 뒤가 아니라 찾기 **전**에 의심 영역을 좁힐 때 쓴다.

---

## 29.7 이 저장소의 검증 계층 지도

이 저장소에는 검증이 다섯 층이다. 층마다 **무엇을 입력으로 삼는지**가 다르고, 그 입력이 동시성 버그가 필요로 하는 "시간"을 가졌는지가 잡는 유형을 가른다.

| 층 | 실행 | 규모 | 외부 의존 | 시간(순서)을 어떻게 다루나 |
| --- | --- | --- | --- | --- |
| 단위 시험 | `dotnet test tests/UnitTests/UnitTests.csproj` | xunit 192건, 약 0.7초(이 장을 쓸 때의 직접 실행. 지금은 193건) | 없음 | `FakeTimeProvider`와 손으로 돌리는 틱. **순서가 고정된다** |
| 구현 검사 | `tests/ImplementationChecks`의 실행 파일(`tools/local/Run-Checks.ps1`이 단위 시험과 문서 링크 검사 뒤에 돌린다) | `Program.cs`의 `Verify*` 함수 14개 | Redis와 개발용 DB | 같다. 일부는 지연 주입으로 순서를 고정 |
| DB 계약 검사 | `DatabaseContractVerification`. 같은 실행 파일이 맨 앞에서 기본 SQLite로 돌리고(`ImplementationChecks/Program.cs:34`), `tools/local/Invoke-DatabaseProviderChecks.ps1`이 MySQL·PostgreSQL을 띄워 `--provider`로 다시 돌린다 | provider마다 같은 검사 | 각 DB | `Task.WhenAll`로 **실제 동시 호출**(2~4개) |
| 종단 검사 | `tools/local/Invoke-EndToEndChecks.ps1`가 서버를 띄우고 `EndToEndChecks`를 돌린 뒤 `Stop-Servers.ps1 -StrictDrain`으로 내림. 실패·재시작은 `Invoke-FailureRecoveryChecks.ps1` | 실제 프로세스 15개 | 전부 | **실제 타이밍.** 같은 코드가 매번 같은 순서는 아니다 |
| 부하 시험 | `tools/local/Invoke-LoadTest.ps1`와 `tests/LoadClient` | 봇 최대 1,000명, 20분(기록) | 전부 | 실제 타이밍과 **많은 동시 세션** |

**동시성을 겨냥하는 시험 목록.** 저장소에서 "동시에"가 들어간 시험을 전수 조사하면 이렇다(이 장에서 `grep`과 읽기로 확인).

| 시험 | 층 | 무엇을 지키나 |
| --- | --- | --- |
| `GatewayLifecycleTests.ConcurrentResponsesKeepCipherAndQueueOrderIdentical` | 단위 | 256개 병렬 송신에서 암호문 순번과 송신 큐 순서가 같다 |
| `FieldRuntimeLeaveTests`(2건) | 단위 | 주기 저장이 진행 중일 때 퇴장하면 최신 버전으로 저장하고 반납, 마지막 저장이 실패해도 반납 |
| `DbOperationProcessorTests`(2건) | 단위 | 저장 레인이 가득 차도 입장은 즉시 처리, 동시 저장 수 = 소비자 수 |
| `VerifyCharacterCacheFailureAndRaceAsync` | 구현 검사 | 조회가 느린 사이에 삭제가 끝난 경주를 세대 번호가 막는다 |
| `VerifyBoundedQueuesAndTransferCancellationAsync` | 구현 검사 | DB 레인 오버플로, 전이 취소, 남의 패킷 폐기 |
| `VerifyInjectedClock` | 구현 검사 | 입장 lease 만료 경계 |
| writer 경쟁, 저장 동시 재생, 상점 동시 구매, 거래 잠금 순서, 계정 동시 생성, 캐릭터 ID 충돌 | DB 계약 | DB 한 문장의 판정(위 29.6.5) |
| `VerifySingleTicketConsumptionAsync` | 종단 | 같은 티켓을 두 Gateway에 동시에 내밀면 하나만 입장 |
| `VerifyLeaveAndImmediateReentryAsync` | 종단 | 퇴장 직후 재입장, 퇴장과 주기 저장이 겹치는 경로 5번 |
| 실패·재시작 검사 | 종단 | Field 링크 끊김, Gateway 강제 종료, DBWorker 재시작 후 NPC 복구 |
| 1,000명 · 20분 | 부하 | 큐 포화, 틱 지연, 끊김(실제로 입장 거절 2건을 찾아냄, 29.3.8) |

### 29.7.1 계층이 유형을 잡는 정도

이 표를 한 장으로 그린 것이 아래 그림이다. 칸의 근거를 표로 풀어 쓴다.

![다섯 검증 계층이 열 가지 유형을 잡는 정도의 표](../images/ch29-coverage-matrix.svg)

| 유형 | 잡는 곳(●) | 일부만(◐) | 못 잡는 곳(✕)과 이유 |
| --- | --- | --- | --- |
| 1 경쟁 조건 | DB 계약(writer 경쟁, 동시 구매), 종단(티켓 동시 소비) | 단위(`FieldRuntimeLeaveTests`가 순서 하나를 고정), 구현 검사 | 부하. 그리고 **거래 확정 겹침**(`Settling`)은 어느 층에도 없다 |
| 2 순서 가정 | | 종단(Gateway 강제 종료·인계), 부하(대량 접속) | 단위·구현·DB. 풀 스레드 이벤트가 겹쳐야 일어나서 순서를 고정하는 층은 못 본다. **접속·해제 순서 시험은 없다** |
| 3 읽기-수정-쓰기 | DB 계약(`StateVersion`, 상점 동시 구매), 구현(파티 동시 가입 `VerifyPartyConcurrentJoinAsync`) | | 단위·종단·부하. `PartyStore`의 단위 시험은 없고 `Leave` 쪽 동시성은 시험이 없다 |
| 4 멱등·재시도 | DB 계약(영수증 재생, 동시 재생, 지문 충돌) | 구현(DBWorker 재생·소유 검사) | 단위·종단·부하. **Field의 재시도는 시험이 없다**(새 `RequestId`) |
| 5 시계·시간 | | 단위(속도 제한, 쿨다운·버프 경계를 `FakeTimeProvider`로 부품마다), 구현(입장 lease), DB 계약(시한을 0으로 만들어 만료 흉내) | 종단·부하. **두 부품 사이 값의 어긋남**은 부품 시험 둘이 각자 통과해서 못 본다. 40 대 30은 고쳐졌고 기본값 비교 시험 한 줄이 지키지만 실제로 이어 붙인 시험은 없다 |
| 6 락·스레드 경계 | | 단위(256 병렬 송신), 부하(스레드 풀 큐 길이 표본) | 구현·DB·종단. **`RecordKill`·`StatCatalog.Load`·HTTP 스레드의 월드 수정**을 겨누는 시험은 없다 |
| 7 자원 반납 | 종단(퇴장·재입장, `-StrictDrain`) | 단위(실패해도 반납), 구현(슬롯 반납, 전이 취소), DB 계약(낡은 release), 부하(끊김 0) | **포털·`JoinAsync`의 실패 경로 대부분이 비어 있다** |
| 8 배압·큐 포화 | 구현(DB 레인 오버플로), 부하(1,000명에서 포화 발견) | 단위(레인·속도 제한) | DB 계약·종단. **송신 루프, 게임 로그 큐, `PacketDispatcher` 한도는 시험이 없다** |
| 9 상태 불일치 | DB 계약(DB 쪽 일관) | 단위, 종단(거래·상점 결과 확인) | 구현·부하. **실패를 주입해 Field와 DB를 비교하는 시험은 없다** |
| 10 종료·취소 | 종단(정상 종료 `-StrictDrain`, 실패·재시작) | 단위, 구현(취소) | DB 계약·부하. **도중 실패·시한 초과는 시험이 없다** |

읽을 것이 셋이다.

1. **DB 계약 검사가 가장 값지다.** 유형 1·3·4의 "막힘" 6건이 모두 여기에 기댄다. 입력이 **실제 DB 엔진의 실제 동시 호출**이라 시간이라는 입력을 가졌기 때문이다.
2. **단위 시험은 시간을 고정하므로 유형 2·6을 못 본다.** 192건(지금은 193건)이 0.7초에 통과하는 것은 장점이자 한계다. 끼어들기가 일어날 자리가 없다.
3. **종단 검사는 시간을 가졌지만 가끔만 걸린다.** 같은 검사를 같은 순서로 한 번 돌리면 2~4%의 틈(29.4.1)은 통과한다. 반복 횟수가 곧 탐지율이다. 이 저장소가 반복하는 것은 퇴장+주기 저장 경로 5번(위 `VerifyLeaveAndImmediateReentryAsync`)뿐이다.

**부하 시험의 몫.** 부하는 시간과 동시성을 **둘 다** 가진 유일한 층이다. 29.3.8의 사례 8.3이 그 증거(`Overloaded` 174,776건)이고, `docs/lessons-learned.md` 2절의 "32봇 붕괴"도 CPU·GC가 아니라 **구조**였음을 지표로 밝혔다. 다만 1,000명 20분은 25분이 걸려 일상 검증에 넣지 못하고(`Invoke-ProductionGapChecks.ps1`의 주석: "부하 시험은 25분이 걸리므로 여기에 넣지 않는다") 마지막 재측정은 1채널 200명 4분이었다(`docs/performance-baseline.md` 9절).

---

## 29.8 아직 없는 시험: 만들 가치가 있는 것과 없는 것

이 저장소의 단위 시험 지침은 "이걸 지우면 어떤 실제 버그를 놓칠까?"를 먼저 묻는다([AGENTS.md와 사용자 지침](../../AGENTS.md)의 정신). 같은 질문을 **거꾸로** 던진다. "이 시험이 있었다면 어떤 실제 버그를 잡았을까?" 아래 후보는 모두 앞에서 실제로 나온 버그에 대응하므로 답이 구체적이다.

| # | 만들 시험 | 잡을 버그 | 방법 | 층 | 가치 |
| ---: | --- | --- | --- | --- | --- |
| T1 | 정산 중 확정·제안 재전송이 정산을 한 번만 부른다 | 거래 중복 정산(29.3.1) | **저장소에 들어갔다(`TradeSettlementTests`).** `FakeDbWorkerHandler`에 거래 정산 손잡이(`HoldTradeSettle`)를 더해 붙잡은 채 확정을 한 번 더 보낸다. `Settling` 가드를 지우면 정산 호출이 3번이 되어 빨개진다 | 단위 | **높음.** 돈이 걸리고 한 줄 가드가 유일한 방어 |
| T2 | 전이 중에 갱신이 와도 세션을 닫지 않는다 | 전이 중 갱신 경쟁(29.4.1) | `FieldAdmissionProcessor`의 `_http`·`_routes`·`_tokens`를 주입 가능하게 하거나 가짜 Field 서버를 띄운다. commit 뒤 activate 전에 `RenewActive`를 부르고 `_connections.Close`가 불리지 않았는지 본다 | 구현 검사 | **높음.** 사용자가 튕기는 버그. 단 주입 지점이 없어 코드를 먼저 고쳐야 한다 |
| T3 | 만료된 입장에 `Renew`가 와도 월드를 건드리지 않는다 | HTTP 스레드의 월드 수정(29.4.3) | `FakeTimeProvider`로 만료 시킨 뒤 `Renew` 응답이 Missing이고 `registry.Count`·`world`가 그대로임을 확인(29.10 실습 4가 이미 이것) | 단위 | **중간.** 싸고 결정적이지만 "스레드"가 아니라 "순서"만 시험한다. 월드를 HTTP 스레드에서 부르는지는 못 본다 |
| T4 | 한 Field의 갱신 실패가 다른 Field의 접속자를 닫지 않는다 | 갱신 오류 번짐(29.4.4) | 가짜 Field 둘(하나는 500, 하나는 정상)을 두고 `RenewActive` 뒤 둘째의 접속자가 살아 있는지 확인 | 구현 검사 | 높음. T2와 같은 주입 지점을 공유한다 |
| T5 | 갱신 타이머가 겹치지 않는다 | 타이머 재진입(29.4.4) | 첫 갱신을 `TaskCompletionSource`로 붙잡고 두 번째 `RenewOnce`를 불러 `RenewActive` 호출 수 1을 확인 | 단위 | 중간. `RenewOnce`가 `private`이고 한 줄짜리라 가치가 작다 |
| T6 | 접속·해제 이벤트가 뒤바뀌어도 레지스트리가 비워진다 | 유령 세션(29.3.2) | `ClientConnectionRegistry`에 `Unregister` 먼저 `Register` 나중에 부르고 `Snapshot()`이 비었는지 본다. **수정(묘비)이 먼저 필요하다** | 단위 | 높음. 지금 코드로는 이 시험이 **실패해야** 하고 그것이 버그의 증거다 |
| T7 | 파티에 동시에 N명이 `Join`해도 전부 남는다 | 파티 갱신 손실(29.3.3) | 실제 Redis에 `Task.WhenAll`로 3명 `Join`(29.10 실습 2). **만들어졌다.** `ImplementationChecks`의 `VerifyPartyConcurrentJoinAsync`(30라운드 x 3명) | 구현 검사 | 높음. 수정과 함께 들어갔고 고치기 전 코드에서는 실패했을 시험이다 |
| T8 | 같은 epoch·다른 `OwnerId`가 아니라 **같은 `OwnerId`·다른 epoch**의 저장이 거절된다 | epoch 효과 분리(27장 E3) | DB 계약 검사에 acquire 두 번(같은 owner) 뒤 낡은 epoch 저장을 추가 | DB 계약 | 중간. 27장이 지적. 지금은 `OwnerId`가 달라 이름 불일치와 구분이 안 된다 |
| T9 | 한도 40과 30이 이어 붙었을 때 정상 입력이 차단되지 않는다 | 한도 어긋남(29.3.5) | `SessionRateLimiter`와 `PlayerState.SetInput`을 `FakeTimeProvider` 하나로 이어 20·30·35건 전송(26장 실습 3이 이미 이것). **절반 만들어졌다.** 저장소에는 두 기본값을 비교하는 시험 한 줄(`Gateway_이동_한도는_Field_입력_한도를_넘지_않는다`)이 들어갔고, 실제로 이어 붙여 보내는 시험은 아직 없다 | 단위 | 높음. 두 부품의 합성이라는 **통합 단위 시험** |
| T10 | `AnomalyWatch.RecordKill`을 루프 밖에서 부르면 실패한다 | 스레드 경계(29.3.6) | 스트레스 시험이지만 **수정이 먼저**(호출을 루프 안으로 옮김). 수정 뒤에는 루프 안에서만 부르는지를 **구조**로 막는 편이 낫다 | — | 낮음. 시험보다 구조 수정이 낫다 |
| T11 | 저장 응답이 유실된 뒤에도 Field가 버전을 따라잡는다 | 영구 `VersionConflict`(29.3.4) | `FakeDbWorkerHandler`가 "반영하고 실패로 답하게" 확장해 5초 주기를 네 번 돌린다(18장 E3). 수정(같은 `RequestId` 재전송)이 먼저 필요하다 | 단위 | 높음. 지금은 실패해야 한다 |
| T12 | 도착 Field가 없는 포털에서도 `Transferring`이 풀린다 | 포털 얼어붙음(29.3.7) | 가짜 라우트 표에 도착을 비우고 `TransferAsync` 뒤 출발 캐릭터가 걸을 수 있는지 확인. 수정이 먼저 필요하다 | 구현 검사 | 높음 |
| T13 | 송신 루프가 큐 포화 뒤에도 살아난다 | 송신 루프 침묵(29.3.8) | `_commands`를 8,192건 채운 뒤 `TakeOutboundAsync` 예외를 `FieldGameServer.SendOutboundAsync`가 넘어 다음 주기에 재시도하는지 확인 | 구현 검사 | 중간. 수정이 먼저 필요하다 |
| T14 | 게임 로그 큐가 버린 수를 센다 | `DropWrite` 오집계(29.3.8) | `GameLogClient`에 10,000건을 넣고 `Dropped`가 5,904 근처인지 확인(26장 실습 4) | 단위 | 중간. 지표의 정확성 |

**지금 코드에서 실패해야 하는 시험이 많다.** T6, T11, T12가 그렇다(T7은 수정과 함께 들어가 이제 녹색이다). 시험을 먼저 쓰면 **빨간불이 버그의 증거**가 되고 수정이 녹색으로 만든다. 이 순서(시험 먼저)가 가장 설득력 있는 수정이다. 반면 T3, T5는 **수정이 이미 들어간** 곳의 회귀 시험이라 처음부터 녹색이다.

**만들지 않을 것.** 지침이 말하듯 모든 후보가 가치 있는 것은 아니다.

- T10(`RecordKill` 스트레스): 이 시험은 통과해도 안심이 안 되고(확률), 근본 수정(호출을 루프 안으로, 또는 `AnomalyWatch`를 `lock`)이 시험보다 낫다. 시험이 지킬 불변식은 "루프 밖에서 부르지 않는다"인데 이는 시험이 아니라 **구조**로 지킨다.
- 열 유형을 하나씩 대응시키는 "유형별 시험 풀세트": 사소한 입력 차이로 케이스를 쪼갠 시험이 된다.
- 종단 검사에 확률적 경쟁을 겨냥한 반복을 넣는 것: 실행 시간이 늘고 불안정성이 커서, 결정적으로 만들 수 있는 것(T2, T4, T6)은 단위나 구현 검사로 내리는 것이 낫다.

**먼저 만들 세 가지를 꼽는다면** T1(돈), T6(수정과 함께 한 번에 닫힘, 가장 싼 시험), T9(이미 있는 두 부품을 이어 붙이기만 하면 됨)다. 이유는 모두 **싸고, 결정적이고, 놓칠 버그가 구체적이다**.

---

## 29.9 이 저장소가 단순화한 것, 못 한 것, 새로 찾은 약점, 상용과의 거리

### 29.9.1 학습용으로 단순화했거나 하지 못한 것

- **동시성을 겨냥한 시험 층이 따로 없다.** 단위 시험은 시간을 고정하고(29.7) 종단 검사는 한 번씩만 돈다. 끼어들기를 체계적으로 만드는 도구(29.9.4)도 쓰지 않는다. 앞 장들의 실험은 모두 **집필 중 임시 코드**였고 저장소에 들어오지 않았다.
- **결함을 고칠 때 회귀 시험을 같이 넣는 규칙이 없다.** 29.4.5의 다섯 건 중 네 건이 시험 없이 들어갔다. 프로젝트 목적에 "기능 하나를 넣을 때는 ... 검증(단위 테스트·DB 계약 검사·종단 검사)을 함께 갖춘다"고 적혀 있는데([AGENTS.md](../../AGENTS.md)) 결함 수정에는 이 원칙이 지켜지지 않았다.
- **검증이 사람이 돌릴 때만 돈다.** 커밋 이력에 `docs: drop the CI pipeline from Q04 scope`(`e4c2b45`)가 있다. 자동으로 매 변경마다 검사를 돌리는 장치가 범위에서 빠졌다. 29.4.2의 검사 회귀가 다음 날에야 고쳐진 것도 이 맥락에서 읽을 수 있다(추측이다).
- **부하 시험이 일상 검증에 들어가 있지 않다.** 1,000명 20분은 25분이 걸려 `Invoke-ProductionGapChecks.ps1`에서도 뺐다. 그런데 29.3.8의 사례 8.3처럼 **부하만이 잡는 유형**이 있다.
- **사후 재구성 수단이 약하다.** 전이 전용 지표가 없고(18장), 큐 거절마다 경고 로그 한 줄이라 폭주 때 로그가 부하가 되고(26장), 게임 로그가 버린 수를 못 센다(사례 8.2). 동시성 버그는 로그가 곧 증거인데 증거가 가장 필요한 순간에 사라진다. 7부의 32장이 이어받는다.

### 29.9.2 열려 있는 약점의 우선순위

29.2.5의 "남음" 19건(이 장을 쓸 때 기준. 이 가운데 세 건은 그 뒤 고쳐졌다)을 **영향 × 재현 가능성**으로 줄 세워 아래 10건을 뽑는다. 앞 장들의 우선순위(review-notes)와 이 장의 분류를 합친 것이고 순서는 이 장의 판단이다.

| 순위 | 약점 | 유형 | 영향 | 고치는 방향 |
| ---: | --- | --- | --- | --- |
| 1 | (고침) 저장 응답 유실 뒤 영구 `VersionConflict` (사례 4.1) | 4 | 한 번의 유실이 이동 차단과 진행 소실로 이어지고 회복이 없었다 | 저장소가 같은 `RequestId`·같은 내용으로 먼저 재전송하도록 고쳤다 |
| 2 | (고침) 거래 정산 실패 뒤 Field 골드 (사례 9.1) | 9 | 틀린 골드가 보였다. 정산이 lease를 확인하지 않는 문제와 겹쳤다(22·27장) | 저장소가 DB 재조회와 lease 확인으로 고쳤다 |
| 3 | (고침) 파티 `Join` 갱신 손실 (사례 3.1) | 3 | 경험치 분배와 채팅에서 조용히 빠졌다 | 저장소가 원문 비교 Lua와 재시도로 고쳤다 |
| 4 | 도착 Field 없는 포털에서 얼어붙음 (사례 7.1) | 7 | 배포 중 포털 앞 접속자가 멈춘다 | `TransferAsync` 전체를 `try`로 감싸 cancel을 한 곳에 |
| 5 | (고침) 링크 송신 루프의 침묵 (사례 8.1) | 8 | 한 번 닿으면 링크가 복구되지 않았다 | 저장소가 루프 본문에 `try`/`catch`를 두고 링크를 닫도록 고쳤다 |
| 6 | (고침) 한도 40 대 30 (사례 5.1) | 5 | 정상 입력이 영구 차단될 수 있었다 | 저장소가 Gateway 기본값을 30으로 내리고 비교 시험을 더했다 |
| 7 | 접속·해제 이벤트 순서 (사례 2.1) | 2 | 유령 세션, 주인 없는 캐릭터(도출) | `SyncSessionConnectedEvent` 또는 묘비 |
| 8 | (고침) 상점 오류 번호 혼용 (사례 4.2) | 4 | 이중 지출 | 저장소가 응답 번역과 클라이언트의 보수적 해석으로 고쳤다 |
| 9 | `RunTick`에 예외 처리 없음 (29.3.10) | 10 | 틱 예외 한 번에 저장 없이 종료 | 틱 안 예외 격리 정책 |
| 10 | `DropWrite` 손실 미집계 (사례 8.2) | 8 | 지표가 거짓말한다 | `TryWrite` 반환값 대신 별도 집계 |

### 29.9.3 이 장에서 새로 찾은 것

이 장을 쓰면서 앞 장에 없던 것을 찾았다. 확인 수준을 함께 적는다.

| # | 내용 | 확인 |
| ---: | --- | --- |
| 1 | **거래 정산의 `commandId`가 호출마다 새로 만들어져** 영수증이 중복 정산을 막지 못한다. 아이템이 걸린 거래는 DB의 소유 검사가 막지만 골드만 오가는 거래는 막는 조건이 DB에 없어 보인다(29.3.1) | 코드에서 도출(`FieldRuntime.cs:709`, `EconomyRepository.cs:402-418`). 실행하지 않음 |
| 2 | `TradeAsync`는 `await` 뒤에서 **살아 있는 세션 객체**를 읽는다(`FieldRuntime.cs:718-719`). `Settling` 보호가 없던 때의 이야기이므로 지금은 정산 중 `Offer`가 거절되어 문제가 없다. 보호가 풀리면 DB와 Field의 골드 갱신이 어긋난다 | 코드에서 도출 |
| 3 | Gateway 갱신이 **비성공 응답(5xx, 401)에 그 (맵, 채널)의 접속자 전원을 닫는다**(`RenewRouteGroup`). 예외는 견디게 됐지만 일시 오류와 영구 거절을 가르지 않는다(29.4.4) | 코드 읽기. 재현하지 않음 |
| 4 | **`FakeTimeProvider`로 못 미는 시계가 남아 있다.** 게임 로그의 `DateTimeOffset.UtcNow`(`GameLogClient.cs:46`), 접속 레지스트리의 `DateTime.UtcNow`(`ClientConnectionRegistry.cs:28`)(29.6.1) | 코드 읽기 |
| 5 | **고친 버그 다섯 건 중 네 건에 회귀 시험이 없다.** 같은 버그가 돌아와도 알려 줄 장치가 없다(29.4.5) | 변경 파일 목록과 `tests/` 검색으로 확인 |
| 6 | 고치기 전 파티 `Join`을 `Task.WhenAll`로 동시에 부르면 **250라운드 모두 본문에 세 명이 다 남지 않았다.** 22장의 50회 결과를 다섯 배로 재확인했다. 한 번도 4명이 되지 않았다. 이 결함은 그 뒤 저장소에서 고쳐졌다 | 직접 실행(고치기 전 코드) |
| 7 | `RecordKill` 스트레스 예외는 20번 시도당 22~68개로 **실행마다 크게 흔들린다.** 24장의 63개는 그 범위 안이다 | 직접 실행 |
| 8 | **DB 계약 검사(SQLite)가 약 10초, 구현 검사 전체가 약 1분 36초에 통과한다.** 일상 검증으로 충분히 싸다(29.10 실습 6) | 직접 실행 |

### 29.9.4 문서와 코드가 어긋나는 곳

앞 장들이 이미 찾은 불일치(review-notes)는 다시 쓰지 않고, 이 장에서 새로 본 것만 적는다.

- **22장 22.4.4의 서술과 `TradeSession.Offer`.** 22장은 "`Settling` 없이는 정산 중에 한쪽이 `Offer`로 제시를 바꾸거나 `Confirm`을 다시 보내 같은 거래를 두 번 정산시킬 수 있다"고 적었다. 코드의 `TradeSession.Offer`는 제안이 바뀌면 **양쪽 확정을 함께 푼다**(`FieldContent.cs:38-45`). 그래서 `Offer`만으로는 두 번째 정산이 나가지 않는다. 두 번째 정산을 부르는 것은 `Confirm` 재전송이다. `Offer`는 두 번째 정산이 아니라 **정산 뒤 골드 갱신이 읽는 값**을 바꾸는 쪽이다(위 표 2번, 도출). 22장은 이 장이 고치지 않는다.
- **`AGENTS.md`의 원칙과 결함 수정의 실제.** "기능 하나를 넣을 때는 ... 검증(단위 테스트·DB 계약 검사·종단 검사)을 함께 갖춘다"는 기능에는 지켜졌지만 결함 수정 다섯 건 중 네 건에는 지켜지지 않았다(29.4.5). 원칙을 "기능과 결함 수정 모두"로 확장하거나, 시험이 어려운 이유(주입 지점 부재, 29.6.2)를 문서에 남겨야 정직하다.
- **`docs/lessons-learned.md` 1절의 마지막 행**은 "전이 중인 세션은 그 판정에서 뺀다"고만 적었다. 코드는 **이미 다른 Field로 옮겨 간 세션**도 뺀다(`_active.TryRemove(item)`이 값까지 비교, 29.4.1). 틀린 서술은 아니고 불완전하다.

### 29.9.5 상용과의 거리

아래는 일반적으로 알려진 기법들이다. 이 장에서 실행하거나 그 도구의 현재 버전을 확인하지 않았다. 이 저장소와의 거리만 읽는다.

| 기법 | 하는 일 | 이 저장소와의 거리 |
| --- | --- | --- |
| **카오스 테스트** | 운영과 같은 환경에서 프로세스를 죽이고 지연·패킷 손실을 주입해 장애 대응을 시험한다 | `Invoke-FailureRecoveryChecks.ps1`이 Field 링크 끊김·Gateway 강제 종료·DBWorker 재시작을 **정해진 시나리오**로 돌린다. 무작위 주입과 운영 환경 실행은 없다 |
| **동시성 퍼저·체계적 탐색** | 비동기 코드의 끼어들기 순서를 도구가 체계적으로(또는 무작위로) 바꿔 가며 버그를 찾는다. .NET에는 Microsoft Coyote가 이런 일을 한다고 알려져 있다 | 없다. 이 장의 지연 주입은 순서를 **손으로** 하나 고정하는 수준이다 |
| **Jepsen류 일관성 검사** | 분산 시스템에 장애를 주입하며 동시에 읽고 쓴 기록이 일관성 모델(선형화 가능성 등)을 지키는지 사후 검사한다 | DB 계약 검사가 "정확히 한 건 성공"을 보는 것이 가장 가깝다. 이력(history)을 기록해 검사하는 틀은 없다 |
| **리플레이·결정적 시뮬레이션** | 입력과 시각을 기록해 같은 순서로 다시 돌려 버그를 재현한다. 일부 DB와 게임 서버가 쓴다고 알려져 있다 | **씨앗은 있다.** 게임 루프의 한 걸음이 `RunTick(long tickStart)`로 타이머와 분리되어 있고 시계가 `TimeProvider`다(`FieldRuntime.cs:1313`, 12장). 입력 로그를 기록하는 장치는 없다 |
| **불변식 상시 감시** | 운영 중에 "접속 수 = 레지스트리 항목 수" 같은 불변식을 지표로 감시하고 어긋나면 경보한다 | 일부(`gateway.sessions`, 입장 점유율)만 있고 유령 세션 같은 어긋남을 직접 재는 지표는 없다. 32장 |
| **속성 기반 시험** | 입력 조합을 도구가 무작위로 만들어 불변식을 시험한다 | 없다. 28장의 영수증 지문이나 `TradeSession` 상태 기계가 좋은 후보다 |
| **동시성 경고 도구** | 컴파일러와 분석기가 "이 객체를 다른 스레드가 만진다"를 검출한다 | 없다. 규칙은 주석이다(29.3.6) |

한 줄로 줄이면, **상용은 "시험이 순서를 고르게" 하고 이 저장소는 "사람이 순서를 고른다."** 그 차이가 29.7의 빈칸(유형 2, 6)이다. 다만 학습 프로젝트가 **일부러** 고르는 지점도 있다. 도구를 늘리기 전에 이 장이 한 것처럼 버그를 유형으로 분류하고 코드 리뷰와 결정적 재현으로 먼저 줄이는 것이 YAGNI에 맞다.

---

## 29.10 직접 해 보기

이 절의 실험은 모두 **저장소 밖의 임시 프로젝트**에서 돌렸다. 저장소의 코드를 고치지 않는다. 결과 표기는 앞 장과 같다. **[직접 실행]**은 이 장을 쓰며 실제로 돌려 출력을 얻은 것, **[모형]**은 구조를 흉내 낸 코드를 실행한 것, **[도출]**은 코드 읽기로 낸 기대값, **[실행하지 않음]**은 돌리지 않은 것이다.

### 실습 0. 준비

```powershell
# 1) 저장소 루트에서 시작한다. 임시 폴더를 만들고 공통 빌드 설정을 복사한다(패키지 버전을 중앙에서 관리한다).
$env:RepoRoot = (Get-Location).Path
$work = Join-Path $env:TEMP "ch29exp"
New-Item -ItemType Directory -Force $work, "$work\exp" | Out-Null
Copy-Item Directory.Build.props, Directory.Packages.props $work
# (아래 Exp.csproj와 Program.cs를 $work\exp에 만든다)

# 2) 포트 6393에 Redis를 띄운다(6390~6399 중 다른 사람과 겹치지 않는 값). 다른 포트를 쓰면 코드의 6393도 바꾼다.
wsl -d Ubuntu-24.04 -- redis-server --port 6393 --save "" --appendonly no --bind 127.0.0.1 --daemonize yes

# 3) 실험 프로젝트를 빌드하고, 실행할 때 맵 자료 위치를 알려 준다(실습 4가 필요로 한다).
cd "$work\exp"
dotnet build -c Release
$env:MMORPG_MAP_DIR = "$env:RepoRoot\data\maps"
dotnet bin\Release\net10.0\UnitTests.dll all
```

프로젝트 파일은 이렇다. 어셈블리 이름을 `UnitTests`로 정한 이유는 `FieldServer`와 `GatewayServer`가 `InternalsVisibleTo`로 `UnitTests`에게만 내부 멤버를 열어 주기 때문이다(26장 실습 3과 같은 방법).

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>UnitTests</AssemblyName>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Extensions.TimeProvider.Testing" />
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <ProjectReference Include="$(RepoRoot)\SharedProtocol\SharedProtocol.csproj" />
    <ProjectReference Include="$(RepoRoot)\FieldServer\FieldServer.csproj" />
    <ProjectReference Include="$(RepoRoot)\GatewayServer\GatewayServer.csproj" />
  </ItemGroup>
</Project>
```
*이 장이 실행한 임시 코드(저장소 밖): `Exp.csproj` 전체*

`Program.cs`의 맨 앞은 실험을 `e1`~`e5` 인자로 골라 돌리는 진입부다. 실습 1의 모형이 쓰는 보조 클래스는 파일 맨 아래에 둔다.

```csharp
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StackExchange.Redis;
using FieldServer;
using FieldServer.World;
using GatewayServer.Redis;
using SharedProtocol;

Console.OutputEncoding = new System.Text.UTF8Encoding(false);
var which = args.Length > 0 ? args[0] : "all";
if (which is "all" or "e1") await E1_CheckThenActAsync();
if (which is "all" or "e2") await E2_LostUpdateAsync();
if (which is "all" or "e3") await E3_EventOrderAsync();
if (which is "all" or "e4") E4_DeterministicClock();
if (which is "all" or "e5") E5_RecordKillStress();
```
*이 장이 실행한 임시 코드(저장소 밖)의 발췌: `Program.cs:1-17`*

```csharp
sealed class TradeModel { public bool LeftConfirmed, RightConfirmed, Settling; }

/// <summary>게임 루프 모형: 한 번에 하나씩 순서대로 실행한다.</summary>
sealed class LoopModel : IDisposable
{
    private readonly System.Threading.Channels.Channel<Action> _queue = System.Threading.Channels.Channel.CreateUnbounded<Action>();
    private readonly Task _pump;
    public LoopModel() => _pump = Task.Run(async () => { await foreach (var a in _queue.Reader.ReadAllAsync()) a(); });
    public Task<T> RunAsync<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Writer.TryWrite(() => tcs.SetResult(f()));
        return tcs.Task;
    }
    public void Dispose() { _queue.Writer.Complete(); _pump.Wait(); }
}
```
*이 장이 실행한 임시 코드(저장소 밖)의 발췌: `Program.cs:181-196`*

끝나면 **자기가 띄운 것만** 정리한다. Redis는 `wsl -d Ubuntu-24.04 -- redis-cli -p 6393 shutdown nosave`로 내린다(`REDISCLI_AUTH` 환경변수가 설정돼 있으면 인증 오류가 나므로 `unset REDISCLI_AUTH`를 먼저 한다, 26장).

### 실습 1. check-then-act를 지연 주입으로 재현한다 [모형, 직접 실행]

게임 루프를 "한 번에 하나씩 일감을 실행하는 큐"로, 정산을 `Task.Delay(100)`으로 흉내 낸다. 확정 명령이 정산 가능한 세션을 돌려주는 부분은 `ApplyTradeCommand`의 모양을 그대로 따랐다(`guard`가 `Settling`의 유무다).

```csharp
    foreach (var guard in new[] { false, true })
    {
        var loop = new LoopModel();
        var trade = new TradeModel();
        var settleCalls = 0;

        // 루프 안: 확정 명령을 처리하고, 정산할 세션이 있으면 돌려준다 (ApplyTradeCommand 모형)
        TradeModel? Apply(string side)
        {
            if (guard && trade.Settling) return null;
            if (side == "L") trade.LeftConfirmed = true; else trade.RightConfirmed = true;
            if (!(trade.LeftConfirmed && trade.RightConfirmed)) return null;
            if (guard) trade.Settling = true;
            return trade;
        }

        async Task CommandAsync(string side)
        {
            var settle = await loop.RunAsync(() => Apply(side));
            if (settle is null) return;
            Interlocked.Increment(ref settleCalls);
            await Task.Delay(100);           // DB 왕복 (지연 주입)
        }

        var a = CommandAsync("L");
        await Task.Delay(10);
        var b = CommandAsync("R");           // 양쪽 확정 -> 정산 시작
        await Task.Delay(30);
        var c = CommandAsync("R");           // 정산 중에 오른쪽이 확정을 한 번 더 보낸다
        await Task.WhenAll(a, b, c);
        Console.WriteLine($"Settling guard={guard}: DB settle calls={settleCalls}");
        loop.Dispose();
    }
```
*이 장이 실행한 임시 코드(저장소 밖)의 발췌: `Program.cs:23-55`*

실행 결과(두 번 돌려 같았다).

| `Settling` 보호 | DB 정산 호출 수 |
| --- | ---: |
| 없음 (`guard=False`) | **2** |
| 있음 (`guard=True`) | **1** |

**확인할 것.** 정산 중(`Task.Delay` 100ms 동안)에 오른쪽이 확정을 한 번 더 보낸 `c`가 보호가 없을 때만 두 번째 정산을 만든다. `Task.Delay(30)`은 두 번째 확정이 정산이 끝나기 **전**에 도착하게 만든 **지연 주입**이다. 이 모형은 실제 `FieldRuntime`이 아니므로 실제 코드의 빈도는 말해 주지 않는다. 실제 코드로 시험을 쓰는 것은 29.8의 T1이다.

### 실습 2. 읽기-수정-쓰기 갱신 손실을 실제 `PartyStore`로 본다 [직접 실행, 고치기 전 코드]

**이 실습은 `PartyStore`를 원문 비교 Lua로 고치기 전의 코드에서 돌렸다.** 지금 저장소의 `PartyStore`로 같은 코드를 돌리면 매 라운드 4명이 남는 것이 정상이다(저장소의 `VerifyPartyConcurrentJoinAsync`가 같은 일을 한다). 고치기 전의 결과를 보려면 고치기 전 `PartyStore`(위 사례 3.1의 스크립트)가 필요하다. 아래는 그때 **실제 `GatewayServer.Redis.PartyStore`**를 그대로 부른 것이다. 파티를 만들고 세 사람이 같은 순간 `Join`한다. 비교를 위해 같은 일을 "읽은 값이 그대로일 때만 쓴다"로 바꾼 모형(`CAS`)도 돌린다.

```csharp
    for (var round = 0; round < 50; round++)
    {
        var leader = 1000 + round * 10;
        var party = parties.Create(1, leader, "L")!;
        var ids = new[] { leader + 1, leader + 2, leader + 3 };
        await Task.WhenAll(ids.Select(id => Task.Run(() => parties.Join(party.PartyId, 1, id, "m" + id))));
        var body = parties.Read(party.PartyId)!;
        distribution[body.Members.Count] = distribution.GetValueOrDefault(body.Members.Count) + 1;
        var indexed = ids.Count(id => parties.Find(1, id) is not null);
        if (indexed != 3 || body.Members.Count != 4) mismatch++;
    }
    Console.WriteLine("members in body (leader+joiners): " + string.Join(", ", distribution.Select(p => $"{p.Key}명={p.Value}회")));
    Console.WriteLine($"rounds where body != 4 members or index != 3: {mismatch}/50");
```
*이 장이 실행한 임시 코드(저장소 밖)의 발췌: `Program.cs:66-78`*

```csharp
    for (var round = 0; round < 50; round++)
    {
        var key = $"ch29:cas:{round}";
        await db.StringSetAsync(key, JsonSerializer.Serialize(new List<long> { 1 }));
        await Task.WhenAll(new long[] { 2, 3, 4 }.Select(id => Task.Run(async () =>
        {
            while (true)
            {
                string old = (await db.StringGetAsync(key))!;
                var list = JsonSerializer.Deserialize<List<long>>(old)!;
                list.Add(id);
                var tran = db.CreateTransaction();
                tran.AddCondition(Condition.StringEqual(key, old));
                _ = tran.StringSetAsync(key, JsonSerializer.Serialize(list));
                if (await tran.ExecuteAsync()) return;
            }
        })));
        var count = JsonSerializer.Deserialize<List<long>>((string)(await db.StringGetAsync(key))!)!.Count;
        dist2[count] = dist2.GetValueOrDefault(count) + 1;
    }
    Console.WriteLine("CAS model members: " + string.Join(", ", dist2.Select(p => $"{p.Key}명={p.Value}회")));
```
*이 장이 실행한 임시 코드(저장소 밖)의 발췌: `Program.cs:83-103`*

실행 결과(다섯 번 돌려 모두 같았다).

| 실행 | 본문 인원 분포 (파티장+가입자) | 본문 4명이 아닌 라운드 | CAS 모형: 4명 |
| ---: | --- | ---: | ---: |
| 1~5 | 2명 = 50라운드 | 50 / 50 | 50 / 50 |

**확인할 것(고치기 전).** 세 명이 동시에 수락했는데 **어느 라운드에서도 4명이 되지 않았다.** 본문에는 파티장과 한 명뿐이다. 역색인(`party-of`)은 세 명 모두에게 있어서 `Find`가 파티를 돌려준다. CAS 모형은 같은 일을 50라운드 모두 4명으로 만들었다. 한 프로세스의 풀 스레드가 겹치는 환경이라 실제 서버(Gateway 둘 이상)보다 경쟁이 훨씬 심하다. 앞서 시험 삼아 돌린 다른 실행에서는 3명이 남은 라운드가 섞이기도 했다. 22장의 50회 결과가 한 번도 4명이 아니었다는 점은 재확인됐다.

### 실습 3. 이벤트 순서를 뒤집어 유령 세션을 만든다 [모형, 직접 실행]

접속 이벤트(`Register`)와 해제 이벤트(`Unregister`)가 서로 다른 풀 스레드에서 온다. 순서를 **일부러 뒤집어**(해제가 먼저) 천 건을 돌린다. `tombstone` 변형은 "이미 닫힌 세션 번호"를 기억해 두었다가 `Register`가 거절한다.

```csharp
    foreach (var variant in new[] { "as-is", "tombstone" })
    {
        var sessions = new ConcurrentDictionary<string, DateTime>();
        var closed = new ConcurrentDictionary<string, byte>();
        void Register(string id)
        {
            if (variant == "tombstone" && closed.ContainsKey(id)) return;
            sessions[id] = DateTime.UtcNow;
        }
        void Unregister(string id)
        {
            closed[id] = 0;
            sessions.TryRemove(id, out _);
        }
        // 지연 주입: 해제 이벤트가 접속 이벤트보다 먼저 실행되도록 순서를 일부러 뒤집는다
        var tasks = Enumerable.Range(0, 1000).Select(async i =>
        {
            var id = "s" + i;
            await Task.Run(() => Unregister(id));
            Register(id);
        });
        await Task.WhenAll(tasks);
        Console.WriteLine($"{variant}: closed sessions left in registry = {sessions.Count}");
    }
```
*이 장이 실행한 임시 코드(저장소 밖)의 발췌: `Program.cs:112-135`*

| 변형 | 모두 닫힌 뒤 레지스트리에 남은 세션 |
| --- | ---: |
| `as-is` (`ClientConnectionRegistry`와 같은 모양) | **1000** |
| `tombstone` | **0** |

**확인할 것.** 이 모형은 순서를 **100% 뒤집었으므로** 빈도를 말해 주지 않는다. 실제 SuperSocketLite로 1,500번 접속해 닫힌 세션이 23~91개 남은 것은 24장 실습 5의 결과다. 이 실습이 보여 주는 것은 "순서가 뒤집혔을 때의 결과"와 "상태를 기억하면 순서가 상관없어진다"는 것이다. 묘비는 영구히 쌓이면 새는 자원이므로 실제로 쓰려면 TTL이 필요하다(교훈의 대가).

### 실습 4. 결정적 시계로 만료 경계를 겨눈다 [직접 실행]

**실제 `FieldServer.AdmissionRegistry`**를 `FakeTimeProvider`로 민다. 입장 lease는 15초다.

```csharp
    var time = new FakeTimeProvider();
    var options = new FieldOptions
    {
        WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896,
        MaxCharacters = 1, LeaseSeconds = 15, CleanupIntervalSeconds = 1,
    };
    var registry = new AdmissionRegistry(options, time);
    var join = new FieldJoinRequest
    {
        GatewayInstanceId = "gw", AdmissionId = Guid.NewGuid().ToString("N"),
        AccountId = 2, CharacterId = 20, NickName = "Lease", WorldId = 1, ChannelId = 1,
    };
    Console.WriteLine($"join result={registry.Join(join).Result} count={registry.Count}");
    foreach (var seconds in new[] { 10, 4, 1, 1 })
    {
        time.Advance(TimeSpan.FromSeconds(seconds));
        var renew = registry.Renew("gw", [join.AdmissionId]);
        Console.WriteLine($"+{seconds}s: renewed={renew.RenewedAdmissionIds.Count} missing={renew.MissingAdmissionIds.Count} count={registry.Count}");
    }
    time.Advance(TimeSpan.FromSeconds(15));
    var renewLate = registry.Renew("gw", [join.AdmissionId]);
    Console.WriteLine($"+15s (no renew): renewed={renewLate.RenewedAdmissionIds.Count} missing={renewLate.MissingAdmissionIds.Count} count-after-Renew={registry.Count}");
    Console.WriteLine($"TakeExpired -> {registry.TakeExpired().Count}, count={registry.Count}");
```
*이 장이 실행한 임시 코드(저장소 밖)의 발췌: `Program.cs:142-164`*

실행 결과(두 번 같았다).

```text
join result=0 count=1
+10s: renewed=1 missing=0 count=1
+4s: renewed=1 missing=0 count=1
+1s: renewed=1 missing=0 count=1
+1s: renewed=1 missing=0 count=1
+15s (no renew): renewed=0 missing=1 count-after-Renew=1
TakeExpired -> 1, count=0
```
*이 장이 직접 실행한 출력*

**확인할 것.** 갱신을 계속하면 시한이 계속 밀리고(누적 16초가 지났는데도 살아 있다), 갱신 없이 15초가 지나면 `Renew`는 `Missing`으로 답하지만 **`Renew` 직후에도 `count`는 1**이다. 회수는 `TakeExpired`가 한다. 실제로 15초를 기다리지 않았고 경계를 정확히 겨눴다. 14초 경계(`+14s`로 바꿔 보라)에서는 `renewed=1`일 것이다(도출).

### 실습 5. 루프 밖 `RecordKill`을 스트레스로 깨뜨린다 [직접 실행]

**실제 `FieldServer.World.AnomalyWatch`**를 여덟 스레드에서 20,000번씩 부른다. 20번 시도한다.

```csharp
    var failures = new ConcurrentBag<string>();
    for (var run = 0; run < 20; run++)
    {
        var watch = new AnomalyWatch(TimeProvider.System);
        try { Parallel.For(0, 8, _ => { for (var i = 0; i < 20000; i++) watch.RecordKill(TimeProvider.System.GetTimestamp()); }); }
        catch (AggregateException e) { foreach (var inner in e.InnerExceptions) failures.Add(inner.GetType().Name); }
    }
    Console.WriteLine($"exceptions in 20 runs: {failures.Count}  kinds: {string.Join(", ", failures.GroupBy(f => f).Select(g => $"{g.Key}x{g.Count()}"))}");
```
*이 장이 실행한 임시 코드(저장소 밖)의 발췌: `Program.cs:171-178`*

실행 결과(네 번의 출력).

| 실행 | 20번 시도 중 예외 수 | 종류 |
| ---: | ---: | --- |
| 1 | 50 | `ArgumentException` 45, `InvalidOperationException` 4, `IndexOutOfRangeException` 1 |
| 2 | 49 | `ArgumentException` 47, `InvalidOperationException` 1, `IndexOutOfRangeException` 1 |
| 3 | 40 | `ArgumentException` 38, `InvalidOperationException` 2 |
| 4 | 57 | `ArgumentException` 38, `IndexOutOfRangeException` 16, `InvalidOperationException` 3 |

**확인할 것.** 예외 수가 실행마다 40~57개로 흔들린다(이 장에서 시험 삼아 돌린 다른 실행은 22~68개). **스트레스 시험은 "있다"를 보이고 "없다"를 보이지 못한다**는 것을 숫자가 직접 보여 준다. 그리고 이 실험은 강제 과부하이므로 **실제 서버에서의 빈도가 아니다.** 같은 코드가 어느 시도에서는 멀쩡했다는 뜻도 된다(출력의 예외 수는 `AggregateException` 안의 내부 예외 수이지 깨진 시도의 수가 아니다).

### 실습 6. 저장소의 검증 계층을 직접 돌려 본다 [직접 실행, 종단은 실행하지 않음]

```powershell
# 단위 시험
dotnet test tests/UnitTests/UnitTests.csproj
# DB 계약 검사만 (SQLite, Redis 없이)
dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll --provider Sqlite --database-only
# 구현 검사 전체 (Redis 필요: MMORPG_REDIS로 위치를 알려 준다)
$env:MMORPG_REDIS = "127.0.0.1:6393"
dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll
```

| 층 | 결과 | 걸린 시간 |
| --- | --- | --- |
| 단위 시험 | 통과 192, 실패 0 | 시험 시간 679ms |
| DB 계약 검사 (SQLite) | `DB03 all except Redis contract checks passed for Sqlite.` | 약 9.8초(벽시계) |
| 구현 검사 전체 | 종료 코드 0 | 약 1분 36초(벽시계) |
| 종단 검사 | **실행하지 않음.** 15개 프로세스를 띄워야 하고 다른 작업과 포트가 겹칠 수 있다 | — |
| 부하 시험 | **실행하지 않음.** 25분이 걸린다 | — |
| MySQL·PostgreSQL | **실행하지 않음.** 별도 DB 서버 기동이 필요하다 | — |

**확인할 것.** 위 세 층은 모두 **통과**한다. 29.3의 "남음"(이 장을 쓸 때 19건, 지금은 16건)이 있는 채로 통과한다는 것이 이 장의 요지다. 시험이 통과하는 것과 동시성 버그가 없는 것은 다른 문제다. 통과한 검사를 읽다가 29.7의 지도와 맞는지 확인해 보라. 예를 들어 `VerifyBoundedQueuesAndTransferCancellationAsync`는 **유형 8의 한 칸**을 지킨다.

### 실습 7. 체크리스트로 코드 읽기 [도출]

`GatewayServer/Handlers/PartyHandler.cs`를 열어 29.5의 25개 질문 중 **1번, 6번, 14번, 20번**만 던져 본다. 22장이 이 파일에서 찾은 문제(샤드 스레드에서 동기 HTTP·Redis, 갱신 손실)를 질문만으로 다시 찾을 수 있는지 확인한다. 못 찾았다면 그 질문을 어떻게 고치면 좋을지 적어 둔다.

### 도전 과제

1. **T6을 닫아라.** `ClientConnectionRegistry`에 묘비(TTL 포함)를 넣고, `Unregister`를 먼저 부르는 단위 시험을 먼저 쓴다. 수정 전에 빨간불인지 확인한다. 묘비가 영구히 쌓이지 않게 하는 방법을 정한다.
2. **T9를 마저 만들어라.** 저장소에는 두 기본값을 비교하는 시험 한 줄만 있다. `SessionRateLimiter`와 `PlayerState.SetInput`을 `FakeTimeProvider` 하나로 이어 붙인 시험으로 넓힌다(26장 실습 3이 재료다). 상위 한도가 30이면 통과하는지, 40이면 실패하는지, 정확히 30건 일정 전송이 창 경계에서 흔들리는지 확인한다.
3. **T1을 만들어라(저장소에 `TradeSettlementTests`로 들어갔다. 읽고 변이를 직접 넣어 보라).** `FakeDbWorkerHandler`에 거래 정산 경로를 추가하고 정산을 붙잡은 채 확정을 한 번 더 보낸다. 정산 호출 수가 1인지 확인한다. `Settling` 한 줄을 지우면 빨간불이 되는지 확인한다(이 시험이 지우면 놓치는 버그가 구체적이어서 만들 가치가 있다).
4. **파티 수정을 비교하라.** 저장소는 `PartyStore.Join`을 "원문이 같을 때만 쓰는 Lua + 5번 재시도"로 고쳤다. 실습 2의 CAS 모형(`Condition.StringEqual`)과 이 방식의 차이(Lua 한 번 대 트랜잭션)를 비교하고, 정원 판정(`MaxMembers`)까지 스크립트 안으로 옮기면 무엇이 달라지는지 설계한다. 재시도를 5번으로 한 것이 충분한지도 따져 본다.
5. **29.4.4의 남은 약점을 설계하라.** `RenewRouteGroup`이 비성공 응답에 접속자 전원을 닫는 것을 일시 오류와 영구 거절로 가르는 방법을 쓴다. 몇 번 연속 실패하면 닫을지, 어떤 상태 코드를 어느 쪽에 둘지 정한다.
6. **저장 재전송을 만들어라.** `DbWorkerClient.SaveAsync`가 시간 초과 때 **같은 `RequestId`로 한 번** 다시 보내게 하고, 18장 E3(`FakeDbWorkerHandler`가 반영하고 실패로 답하는 변형)로 `StateVersion`이 따라잡는지 확인한다.

---

## 29.11 정리와 다음 부 연결

이 장이 한 일을 한 줄씩 줄인다.

- **동시성 버그는 "가정과 틈"이다.** 열 유형은 네 가지 가정(값, 순서·시각, 한 번·끝까지, 나만 쓴다·받아 준다)의 깨짐으로 묶인다.
- **이 저장소의 사례 30건은 고침 8, 막힘 6, 남음 16이다**(이 장을 쓸 때는 5·6·19였고 그 뒤 세 건이 고쳐졌다). 막힌 것은 모두 판정을 원자 연산 한 번에 맡긴 곳이고, 열린 것은 메모리와 프로세스 사이의 약속에 모여 있다.
- **커밋 이력의 다섯 건은 두 방식으로 고쳐졌다.** 상태 표시로 틈을 닫거나, 경계를 넘는 길을 없앴다. 다섯 건 중 네 건에는 회귀 시험이 없다.
- **재현 도구 여섯 가지**(결정적 시계, 지연 주입, 프로세스 정지, 스트레스 반복, DB 동시 세션, 가짜 외부 서버)는 유형마다 어울리는 짝이 있다. 가장 강한 재현은 조합이다.
- **검증 다섯 계층의 지도**에서 DB 계약 검사가 가장 값지고, 단위 시험은 시간을 고정해 유형 2·6을 못 보고, 종단 검사는 반복해야 걸리며, 부하만이 잡는 유형이 있다.
- **만들 가치가 있는 시험**은 놓칠 버그가 구체적인 것(T1, T6, T9)이고 만들지 않을 것은 확률에 기댄 것(T10)이다.

6부의 흐름으로 돌아가면, 24장이 "상태는 한 번에 하나의 실행이 만진다"를 세우고, 25장이 `await`의 틈과 종료를, 26장이 큐와 배압을, 27장이 프로세스 사이의 단일 writer를, 28장이 DB의 트랜잭션과 멱등을 맡았다. 이 장은 그 모든 방어가 **어디서 어떻게 뚫렸는지**를 모았다. 한 문장으로 줄이면 이렇다. **방어는 한 곳에 모아 원자적으로 만들수록 튼튼하고, 흩어진 약속일수록 뚫린다.**

다음 부는 **7부 운영하는 서버**다. 이 장이 남긴 질문이 그대로 이어진다.

- 사후에 버그를 재구성하려면 무엇이 로그와 지표에 있어야 하는가: [32장 관측](../part7-operations/ch32-observability.md).
- 종료·배포·복구 경로의 "반쯤 끝난 상태"를 어떻게 줄이는가: [33장 배포·정상 종료·백업과 복구](../part7-operations/ch33-deploy-shutdown-backup.md).
- 동시성 버그를 입력으로 하는 시험을 어디까지 갖추는가: [35장 테스트와 검증](../part7-operations/ch35-testing.md).
- 이 저장소가 겪은 실패와 상용의 거리: [36장 겪은 실패와 상용과의 거리](../part7-operations/ch36-failures-vs-production.md).

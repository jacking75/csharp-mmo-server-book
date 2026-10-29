# 16장 시야(AOI)

> 이 장은 한 질문에서 시작한다. **"맵에 사람이 200명 있을 때, 한 사람의 화면에 무엇을 보내야 하는가?"** 12장이 서버의 박자를, 13~15장이 캐릭터의 상태와 움직임을 다뤘다면, 이 장은 그 움직임을 **누구에게, 무엇만, 얼마나 자주** 알리는지를 코드와 측정으로 따라간다. 전체를 모두에게 보내는 가장 단순한 방법이 왜 인원의 제곱으로 늘어나는지, 공간 격자·세션별 기억·차이만 보내기가 그것을 어떻게 줄이는지, 그리고 그 기억이 어긋났을 때 무슨 일이 생기는지를 다룬다.

**먼저 알고 오면 좋은 것**: 50ms 틱과 그 안의 처리 순서(12장), `PlayerState`와 `FieldWorld`가 월드 상태를 든다는 것(13장), 이동이 서버에서 확정된다는 것(14장). 클라이언트가 남의 캐릭터를 어떻게 그리는지는 15장에서 다루므로 이 장에서는 "받아서 집합을 맞춘다"까지만 본다. MemoryPack과 패킷 헤더는 4장에서 다뤘다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 전체 상태를 모두에게 보내는 방식이 왜 O(N²)이고, 공간 격자와 delta가 그 어느 부분을 각각 줄이는가.
2. `SpatialGrid`·`SessionVision`·`AoiPublisher`가 한 주기에 Enter·Delta·Leave를 어떻게 만들고, 캐릭터가 섹터 경계를 넘을 때 무슨 일이 일어나는가.
3. 서버의 "보냈다"는 기억이 어긋나는 경로(패킷을 중간에서 버림, 대량 입장, 경계 떨림)와 이 저장소가 그것을 어디까지 막았고 어디가 약한가.

---

## 16.1 이 장에서 풀 문제

캐릭터가 걸어가는 모습이 다른 사람의 화면에 보이려면 서버가 그 위치를 알려 줘야 한다. 12장의 마지막 줄이 그 일이다. 틱마다 위치를 옮기고, 옮긴 결과를 **그 캐릭터를 볼 수 있는 모든 사람**에게 알린다. 이 한 줄에는 풀어야 할 질문이 이만큼 들어 있다.

- **"볼 수 있는 모든 사람"이란 누구인가?** 같은 맵의 전원인가, 화면에 들어오는 사람만인가. 화면 크기는 클라이언트마다 다르다. 서버가 화면을 어떻게 아는가.
- **무엇을 보내는가?** 상대의 이름·외형·체력·위치를 매번 전부 보내는가, 바뀐 것만 보내는가. 바뀐 것만 보내려면 "이 사람이 마지막으로 무엇을 받았는지"를 서버가 알아야 한다.
- **얼마나 자주 보내는가?** 틱마다(초당 20번)인가, 그보다 드물게인가. 가까운 사람과 먼 사람이 같은 빈도여야 하는가.
- **누가 그 기억을 들고 있는가?** 서버가 세션마다 "보낸 것"을 기억한다면 그 기억이 틀리는 순간 화면이 영원히 틀린다. 틀릴 수 있는 길은 어디인가.
- **받는 쪽이 느리면?** 한 클라이언트가 못 따라온다고 서버 전체가 늦어지면 안 된다.
- **새로 들어오는 사람은?** 200명이 한꺼번에 입장하거나 한 지점에 모이면 그 순간의 전송량은 평소의 몇 배인가.

> **앞 장 요약 (12장)**: 게임 루프는 50ms마다 커맨드 큐를 비우고 `FieldWorld.Tick`으로 월드를 갱신한 뒤, **두 틱에 한 번(100ms)** `PublishVision`을 불러 세션마다 시야 패킷을 만든다. 만들어진 바이트는 `_publicPackets` 큐에 놓이고 Gateway 링크가 다음 틱에 가져간다. 12장은 이 단계가 틱 비용의 대부분(200명에서 약 94~96%)이라는 것까지 보였다. 이 장은 그 `PublishVision` **안쪽**을 연다.

이 장의 중심 문장은 이것이다. **서버는 세션마다 "이미 보낸 값"을 기억하고, 주기마다 "지금 보이는 값"과 비교해 차이만 보낸다.** 나머지 절은 이 한 문장이 코드가 되는 과정, 그것이 얼마나 효과가 있는지, 그리고 이 기억이 틀리는 길을 다룬다.

---

## 16.2 큰 그림

### 16.2.1 왜 전체를 모두에게 보내면 안 되는가

가장 단순한 방법부터 보자. 맵 안의 모든 캐릭터의 현재 상태를 한 통에 담아 맵 안의 모든 사람에게 보낸다. 이 저장소도 AOI를 넣기 전에는 정확히 그렇게 했다(`FieldWorld.Snapshot`이 그 맵의 **모든** 플레이어를 담고, 모든 플레이어에게 보냈다). 이때의 대역폭을 계산해 보자.

한 사람 몫이 `s`바이트이고 맵에 `N`명이 있다고 하자. 한 통에는 `N`명분이 들어간다(`N × s`). 그 통을 `N`명 모두에게 보낸다. 주기마다 보내는 총량은 `N × N × s`다. **인원이 2배가 되면 총량은 4배가 된다.**

이 저장소의 기준선 측정이 그 식을 실제로 확인했다. [성능 기준선](../../docs/performance-baseline.md) 4.3절은 같은 맵의 인원을 바꿔 가며 스냅샷 크기를 쟀고, 결과는 완전한 직선이었다.

| 맵 안 플레이어 수 | 스냅샷 크기 | 1명 증가분 |
| --- | --- | --- |
| 1 | 313~317 B | - |
| 2 | 404.8 B | +88 B |
| 8 | 933.5 B | +88 B |
| 16 | 1,637.9 B | +88 B |

*`docs/performance-baseline.md` 4.3절 표의 일부 — 기준선 문서의 실측 값을 옮긴 것이다. 이 장에서 다시 측정하지 않았다.*

**스냅샷 크기 ≈ 317 + 88 × (N−1) 바이트**, 그리고 초당 약 7.2회 보냈다. 이 식으로 인원을 늘리면 다음과 같다. 32명은 문서가 직접 외삽한 값이고, 200명과 1,000명은 **이 장이 같은 식으로 계산한 값**이다(측정이 아니다).

| 맵 인원 N | 스냅샷 한 통 | 사람 하나가 받는 양 (×7.2/초) | 맵 전체 하향 대역 |
| --- | ---: | ---: | ---: |
| 32 | 3,045 B | 약 21.9 KB/s | 약 700 KB/s |
| 200 | 17,829 B | 약 128 KB/s | 약 25.7 MB/s (205 Mbps) |
| 1,000 | 88,229 B | 약 635 KB/s | 약 635 MB/s (5.1 Gbps) |

이 표는 두 가지를 말해 준다. 첫째, **한 사람이 받는 양이 인원에 비례해 늘어난다.** 접속자 한 명은 같은 회선인데 맵이 붐빌수록 자기 회선이 터진다. 둘째, **서버가 내보내는 총량은 인원의 제곱이라 서버 쪽 회선이 먼저 터진다.** 1,000명이 한 맵에 있을 때 5 Gbps는 서버 한 대의 회선 한계 근처다.

그런데 이 숫자에는 낭비가 두 겹으로 들어 있다.

1. **공간의 낭비**: 화면은 1600×900픽셀인데 맵은 가로 6,400픽셀이다. 맵 반대편의 사람은 화면에 그려지지도 않는다. 그런데도 그 사람의 상태를 매 주기 받는다.
2. **시간의 낭비**: 가만히 서 있는 사람의 상태는 지난 주기와 같다. 같은 88바이트를 초당 7번 다시 받는다. 이미 아는 것을 되풀이하는 것이다.

AOI(Area Of Interest, 관심 영역)는 첫 번째를, **delta**(바뀐 것만 보내기)는 두 번째를 겨냥한다. 이 두 가지는 서로 독립이라서 따로 효과를 잴 수 있다. 16.5절에서 그렇게 나눠 본다.

정리하면 줄이는 길이 세 겹이다.

| 단계 | 줄이는 낭비 | 방법 |
| --- | --- | --- |
| 전체 상태를 맵 전원에게 매 주기 | (출발점) | - |
| → 시야 안 엔티티만 | 공간 | 공간 격자(AOI) |
| → 바뀐 것만 | 시간 | Enter·Delta·Leave와 세션별 기억 |
| → 엔티티 한 명분 88B → 15B | 표현 | 좌표 양자화, 상태 묶음을 `null` 표식으로 |

### 16.2.2 한눈에 보는 흐름

가장 중요한 장면은 **캐릭터가 섹터 경계를 넘는 순간**이다. 아래 그림은 10초 반복이고, 4초에 경계를 넘는다. 멈춰서 봐도 B열은 "사라짐", E열은 "새로 보임", C·D열은 "유지"로 읽힌다.

![캐릭터가 C열에서 D열로 넘어가자 시야 창이 한 칸 이동하고 Leave·Enter·Delta가 나뉘는 모습](../images/ch16-sector-movement.svg)

1. 맵을 같은 크기의 정사각형 **섹터**로 나눈다. 이 저장소는 한 변 512픽셀이다.
2. 시야는 **내 섹터와 그 둘레 한 칸**, 즉 3×3섹터다(`AoiRadius = 1`).
3. 캐릭터가 같은 섹터 안에서 움직이는 동안 시야 창은 그대로다. 격자는 아무 일도 하지 않는다.
4. 경계를 넘는 주기에 서버는 **지난번에 보낸 집합**과 **지금 보이는 집합**을 비교한다.
5. 지금은 안 보이는 것(B열)은 `EntityLeave`로 ID만 보낸다. 새로 보이는 것(E열)은 `EntityEnter`로 전체 상태를 보낸다. 계속 보이는 것(C·D열)은 바뀐 것만 `EntityDelta`로 보낸다.

중요한 것은 4번이다. **서버는 "경계를 넘었다"는 사건을 기억하지 않는다.** 매 주기 집합을 새로 비교하기만 한다. 그래서 경계를 넘든, 순간 이동을 하든, 몇 주기를 건너뛰었든 같은 코드가 같은 방식으로 정확한 차이를 만든다. 16.3.4절에서 이 선택이 가져온 이점과 대가를 본다.

### 16.2.3 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **AOI** (관심 영역) | 한 캐릭터에게 보낼 대상을 가까운 것으로 제한하는 방식 또는 그 범위 | `AoiPublisher` |
| **섹터** | 맵을 나눈 고정 크기 정사각형 칸. 한 변 512픽셀(타일 8칸) | `SpatialGrid` |
| **`AoiRadius`** | 내 섹터에서 몇 칸까지를 시야로 보는가. 1이면 3×3섹터 | `FieldOptions.AoiRadius` |
| **시야 집합** | 이번 주기에 이 세션이 볼 수 있는 엔티티 ID의 집합 | `AoiPublisher._visiblePlayers` |
| **`SessionVision`** | 한 세션에 **이미 보낸** 엔티티와 그 값의 기억 | `PlayerState.Vision` |
| **Enter / Delta / Leave** | 시야에 들어옴(전체 상태) / 계속 보이며 바뀜(바뀐 것만) / 시야에서 나감(ID만) | `EntityEnter` 등 |
| **`SnapshotVersion`** | 엔티티의 "위치 말고 보이는 상태"가 바뀔 때마다 오르는 번호 | `PlayerState`, `FieldNpc` |
| **AOI 주기** (cycle) | 시야 패킷을 만드는 단위. `AoiIntervalTicks`틱마다 한 번(기본 2틱 = 100ms) | `FieldRuntime._aoiCycle` |
| **양자화** | 좌표를 float 4바이트 대신 ushort 2바이트(1픽셀 눈금)로 줄여 싣는 것 | `WorldCoordinate` |
| **pending** | Field가 만들었으나 Gateway 링크가 아직 가져가지 않은 세션별 패킷 수 | `FieldRuntime._pendingBySession` |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. 이 저장소가 AOI에서 무엇을 만들었고 숫자로 얼마나 달라졌는지는 [AOI 구현과 측정된 개선폭](../../docs/performance-baseline.md#aoi-measurements)이 기록하고, 이 장은 그것을 코드로 풀어 읽는다.

### 16.2.4 공간 격자: 후보를 빨리 찾는다

"누가 보이는가"를 구하려면 후보를 모아야 한다. 맵의 모든 엔티티를 훑어 거리를 재면 사람 하나의 시야를 구하는 데 `N`번의 계산이 든다. 세션 `N`개에 대해 하면 `N²`이다. 이것이 CPU 쪽의 제곱이다.

**공간 격자**는 이것을 맵이 아니라 **주변의 밀도**에 비례하게 만든다. 엔티티를 섹터에 넣어 두고, 내 섹터와 이웃 섹터의 목록만 합치면 된다. 자료 구조는 사전 두 개다.

![섹터 사전(_cells)과 역방향 사전(_placement)과 좌표에서 섹터를 구하는 계산](../images/ch16-grid-structure.svg)

- `_cells`: `(MapId, X, Y)` 섹터 → 그 섹터에 있는 엔티티 ID 집합. 시야 계산이 읽는다.
- `_placement`: 엔티티 ID → 지금 있는 섹터. 엔티티가 움직일 때 읽는다. **역방향이 있어야** 이전 섹터를 찾으려고 격자 전체를 뒤지지 않는다.

맵 ID가 섹터 키의 일부라는 점이 눈에 띈다. 이 설계 덕분에 "같은 맵만 보인다"는 규칙이 별도의 필터 없이 조회 단계에서 저절로 지켜진다. [AOI 문서](../../docs/performance-baseline.md#aoi-measurements)는 예전에 스냅샷을 만들 때 `Where(player => player.MapId == mapId)`로 걸렀는데 그 필터를 빠뜨린 것이 실제 결함이었다고 적는다. 구조로 막을 수 있는 규칙은 코드 규율이 아니라 구조로 막는 편이 낫다는 사례다.

### 16.2.5 섹터 크기는 어떻게 정하는가

섹터 크기와 `AoiRadius`는 한 쌍으로 정한다. 둘이 시야의 모양을 결정한다. 이 저장소의 값은 512픽셀, 반경 1이다. 이 값이 어떤 조건을 만족하는지 계산해 보자. (아래 계산은 코드의 상수에서 이 장이 도출한 것이다.)

**조건 1. 한 주기에 움직이는 거리보다 커야 한다.** 캐릭터는 초당 240픽셀로 움직인다(`FieldWorld.TickMoveDistance`의 주석: 240px/s × 50ms = 12px). AOI 주기 100ms에는 24픽셀이다. 섹터가 24픽셀보다 작으면 한 주기에 여러 섹터를 건너뛸 수 있지만, 512는 그보다 훨씬 크다. (이 조건이 필요한 것은 아니다. 이 서버의 시야 계산은 경계를 건너뛴 횟수와 무관하게 매번 집합을 새로 만들기 때문이다. 다만 격자 `Place`가 한 번에 한 칸 옮기는 비용이 일정하다는 점에서 작은 이동은 싸다.)

**조건 2. 화면보다 넉넉해야 한다.** 이 부분이 계산해 볼 가치가 있다. 시야는 "내 섹터 + 둘레 한 칸"이므로, 캐릭터가 섹터 안 어디에 있느냐에 따라 **어느 방향으로든 최소 한 섹터(512픽셀)는 확실히 본다.** 섹터 한가운데에 있으면 사방 768픽셀(256 + 512)을 본다.

| 캐릭터 위치 | 좌우로 보이는 거리 | 상하로 보이는 거리 |
| --- | --- | --- |
| 섹터의 가장자리 | 한쪽 512, 반대쪽 1,024 | 한쪽 512, 반대쪽 1,024 |
| 섹터의 한가운데 | 양쪽 768 | 양쪽 768 |

TestClient의 화면은 1600×900이고(`GameClient.cs`의 `ScreenWidth`, `ScreenHeight`) 카메라는 캐릭터를 화면 중앙에 둔다(`FieldScene.CameraFor`, 맵 가장자리에서만 한계로 묶는다). 그래서 좌우 800픽셀, 상하 450픽셀이 화면에 보인다. **상하는 450 < 512라 항상 안전하다. 좌우는 800 > 768이라 모자란다.** 캐릭터가 섹터 한가운데에 있어도 화면 좌우 끝의 32픽셀은 시야 밖이고, 가장자리에 있으면 최대 288픽셀이다. 그 폭 안의 엔티티는 화면에 있는데도 서버가 아직 보내지 않은 상태가 된다. 맵 가장자리에서는 더 나빠진다. 카메라가 한계에 묶여 캐릭터가 화면 중앙을 벗어나므로, 예를 들어 맵 왼쪽 끝 근처(x=100)에서는 화면이 오른쪽으로 1,500픽셀 가까이 펼쳐지는데 서버가 보내는 것은 최대 1,024픽셀까지다.

이것은 [AOI 문서](../../docs/performance-baseline.md#aoi-measurements)가 섹터 512를 정당화하며 쓴 "1600×900 화면 주변 여유까지 포함한다"와 다르다. 이 장의 계산이 맞는다면 **가로로는 포함하지 않는다.** 단, 이 장은 클라이언트를 띄워 화면 끝에서 엔티티가 튀어나오는지 눈으로 확인하지 않았다. 이 부분은 코드 상수에서 도출한 것이다. 또 클라이언트가 화면 해상도를 다르게 쓰면 달라진다. 서버가 화면 크기를 모르기 때문에 시야는 클라이언트와 독립인 월드 좌표의 상자로 정한다. 그 상자가 화면보다 작을 수 있다는 것이 이 방식의 구조적 약점이다.

**조건 3. 후보 수가 너무 늘지 않아야 한다.** 시야 상자의 면적은 `(2r+1)² × s²`이다(평균적으로). 섹터를 키우면 후보가 제곱으로 늘어난다.

| 섹터 크기 s | 반경 r | 훑는 섹터 수 | 확실히 보는 거리 | 시야 상자 한 변(최대) | 상자 면적 |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 256 | 2 | 25 | 512 | 1,280 | 1.6 M px² |
| **512** | **1** | **9** | **512** | **1,536** | **2.4 M px²** |
| 256 | 3 | 49 | 768 | 1,792 | 3.2 M px² |
| 1,024 | 1 | 9 | 1,024 | 3,072 | 9.4 M px² |

같은 "확실히 보는 거리" 512를 놓고 보면 256×반경 2는 상자는 작지만(후보가 적다) 섹터 사전을 25번 찾아야 하고, 512×반경 1은 9번만 찾는다. 이 저장소는 사전 조회 횟수를 줄이는 쪽을 골랐다. 1,024×반경 1은 안전하지만 상자 면적이 4배라 사람이 모인 곳에서 후보가 4배가 된다. **섹터 크기는 정답이 있는 값이 아니라 "사전 조회 횟수"와 "불필요하게 많이 보내는 면적"을 맞바꾸는 다이얼이다.** [AOI 문서](../../docs/performance-baseline.md#aoi-measurements)가 "밀도와 화면 크기가 달라지면 상수가 아니라 후보 수·송신량 측정으로 다시 정한다"고 적은 이유다. `FieldOptions.Validate`는 `SectorSize`를 64~8,192, `AoiRadius`를 0~8로 제한한다.

### 16.2.6 AOI 주기와 틱

시야 패킷은 틱마다가 아니라 `AoiIntervalTicks`틱마다 만든다. 기본값이 2이므로 50ms 틱 두 번에 한 번, 100ms 간격이다. 12장이 보였듯 이 주기는 **틱 수로 센다.** 틱 길이를 바꾸면 AOI 간격도 함께 바뀐다.

```mermaid
sequenceDiagram
  autonumber
  participant L as 게임 루프
  participant W as FieldWorld
  participant A as AoiPublisher
  participant Q as _publicPackets 큐
  Note over L: 틱 1 (홀수)
  L->>W: 커맨드 처리 + Tick (이동·격자 갱신)
  Note over L: 시야는 만들지 않는다
  Note over L: 틱 2 (짝수)
  L->>W: 커맨드 처리 + Tick (이동·격자 갱신)
  L->>A: PublishVision — 세션마다 Publish
  A->>Q: Leave → Enter → Delta 패킷
  Note over L: 틱 3
  L->>Q: 링크가 TakeOutbound로 가져간다
```

선택은 두 가지를 맞바꾼다. 주기를 늘리면(예: 3틱) 대역폭과 CPU가 줄지만 남의 움직임이 더 거칠게 보이고, 클라이언트 예측 보정에 쓰는 `LastProcessedInputSequence`도 더 드물게 온다(15장). 주기를 줄이면 반대다. 12장이 말한 대로 AOI 주기가 곧 대역폭을 정하고 틱은 CPU 비용을 정한다.

`FarUpdateIntervalCycles`는 거리에 따른 두 번째 주기다. 시야 안이라도 `NearRadius`(640픽셀) 밖의 먼 엔티티는 위치만 바뀌었을 때 5주기(500ms)에 한 번만 보낸다. 상태(HP 등)가 바뀐 것은 거리와 무관하게 바로 보낸다. 16.3.6절에서 코드로 본다.

---
## 16.3 코드 따라가기

한 주기에 일어나는 일을 먼저 한 장으로 본다. 아래는 `PublishVision`이 세션 하나에 대해 하는 일이다.

```mermaid
flowchart TD
  S["세션 하나"] --> P{"pending ≥ 24?<br/>(링크가 못 가져감)"}
  P -->|"예"| K["이번 주기 건너뜀<br/>vision은 그대로"]
  P -->|"아니오"| C["CollectVisible<br/>3x3 섹터의 후보 집합"]
  C --> L["vision에만 있는 것<br/>→ Leave 목록"]
  L --> E["집합에만 있는 것<br/>→ Enter 목록"]
  E --> D["둘 다 있고 바뀐 것<br/>→ Delta 목록"]
  D --> O["Leave → Enter → Delta<br/>순서로 패킷을 만든다"]
  O --> Q["QueuePublic<br/>_publicPackets 큐에 적재"]
```

### 16.3.1 `SpatialGrid`: 섹터 사전

격자는 한 줄짜리 설계 의도를 주석 맨 위에 적어 둔다.

```csharp
public sealed class SpatialGrid(int sectorSize)
{
    private readonly int _sectorSize = sectorSize > 0 ? sectorSize : 512;
    private readonly Dictionary<Cell, HashSet<long>> _cells = [];
    private readonly Dictionary<long, Cell> _placement = [];

    private readonly record struct Cell(int MapId, int X, int Y);

    public int SectorSize => _sectorSize;
```
*`FieldServer/World/SpatialGrid.cs:14-22`*

- `Cell`은 `record struct`다. 값 형식이라 사전의 키로 쓸 때 힙 할당이 없고, `record`가 `Equals`와 `GetHashCode`를 맞춰 준다.
- `sectorSize > 0 ? sectorSize : 512`는 방어적인 기본값이다. 설정 검증(`FieldOptions.Validate`)이 이미 64~8,192로 막지만 이 클래스가 혼자 쓰여도 0으로 나누는 일이 없다.
- 두 사전이 같은 정보를 반대 방향으로 든다. **한쪽만 고치면 어긋난다.** 그래서 쓰기는 아래 `Place`와 `Remove` 둘로만 한다.

엔티티가 움직일 때마다 부르는 `Place`가 핵심이다.

```csharp
    /// <summary>엔티티의 현재 위치를 반영한다. 섹터가 그대로면 아무것도 하지 않는다.</summary>
    public void Place(long entityId, int mapId, float x, float y)
    {
        var cell = CellOf(mapId, x, y);
        if (_placement.TryGetValue(entityId, out var current))
        {
            if (current == cell) return;
            RemoveFrom(current, entityId);
        }

        _placement[entityId] = cell;
        if (!_cells.TryGetValue(cell, out var occupants)) _cells[cell] = occupants = [];
        occupants.Add(entityId);
    }
```
*`FieldServer/World/SpatialGrid.cs:24-37`*

- **`if (current == cell) return;`** 한 줄이 이 클래스의 성능 근거다. 캐릭터가 초당 20번 움직여도 섹터를 넘는 것은 512픽셀에 한 번이다(초당 240픽셀로 곧게 걸으면 약 2초에 한 번). 나머지 움직임에서는 사전 조회 한 번(`_placement`)과 비교 한 번으로 끝난다. 이 조건이 없으면 매 틱 집합에서 지우고 넣는 일이 생긴다.
- 섹터가 바뀌면 이전 칸에서 빼고(`RemoveFrom`) 새 칸에 넣는다. 새 칸이 처음이면 집합을 만든다(`occupants = []`).
- 좌표에서 섹터를 구하는 식은 맨 아래에 있다.

```csharp
    private void RemoveFrom(Cell cell, long entityId)
    {
        if (!_cells.TryGetValue(cell, out var occupants)) return;
        occupants.Remove(entityId);
        // 빈 섹터를 남겨 두면 넓은 맵을 한 번 훑고 지나간 뒤 격자가 영원히 커진 채로 남는다.
        if (occupants.Count == 0) _cells.Remove(cell);
    }

    private Cell CellOf(int mapId, float x, float y)
        => new(mapId, (int)MathF.Floor(x / _sectorSize), (int)MathF.Floor(y / _sectorSize));
```
*`FieldServer/World/SpatialGrid.cs:67-76`*

두 가지를 짚는다. 하나, **빈 섹터를 사전에서 지운다.** 지우지 않으면 한 캐릭터가 맵 구석구석을 걷는 동안 빈 `HashSet`이 섹터 수만큼 쌓여 사전이 줄지 않는다. 둘, `MathF.Floor`를 쓴다. 정수로 그냥 자르면(`(int)x`) 음수 좌표에서 0 쪽으로 잘려 섹터 0이 두 배 넓어진다. 이 서버의 좌표는 0 이상이지만(`WorldCoordinate.Encode`가 0으로 묶는다) 격자는 그 가정에 기대지 않는다.

시야 계산이 부르는 조회는 `CollectNear`다.

```csharp
    /// <summary>
    /// (<paramref name="mapId"/>, <paramref name="x"/>, <paramref name="y"/>)가 속한 섹터와
    /// 그 둘레 <paramref name="radius"/>칸 안의 엔티티를 모은다. 다른 맵의 엔티티는 애초에 다른 섹터라 섞이지 않는다.
    /// </summary>
    public void CollectNear(int mapId, float x, float y, int radius, HashSet<long> into)
    {
        var center = CellOf(mapId, x, y);
        for (var dy = -radius; dy <= radius; dy++)
        {
            for (var dx = -radius; dx <= radius; dx++)
            {
                if (_cells.TryGetValue(new Cell(mapId, center.X + dx, center.Y + dy), out var occupants))
                    into.UnionWith(occupants);
            }
        }
    }
```
*`FieldServer/World/SpatialGrid.cs:50-65`*

반경 1이면 사전 조회 9번이다. 결과는 호출자가 넘긴 `into` 집합에 합친다. **결과 집합을 호출자가 소유한다**는 점이 이 시그니처의 요점이다. 이 메서드는 주기마다 세션 수만큼 불리는데, 매번 새 `HashSet`을 만들면 그만큼 쓰레기가 생긴다. `AoiPublisher`가 집합 두 개를 필드로 들고 되쓴다(16.3.5절).

이 조회에는 거리 검사가 없다. 후보는 "3×3섹터 안에 있는 전부"이지 "반경 안"이 아니다. 시야 상자는 원이 아니라 사각형이다.

> 모든 코드는 게임 루프에서만 부른다는 가정이 주석에 있다("이 자료는 Field 게임 루프 스레드에서만 만진다. 잠금이 없는 이유다"). 사전과 `HashSet`은 스레드 안전하지 않으므로 이 가정을 어기면 틱 도중에 예외가 나거나 조용히 틀린 결과가 나온다. 13장이 이 단일 스레드 규칙의 근거를 다뤘다.

### 16.3.2 격자를 누가 갱신하는가

격자는 `FieldWorld`가 가진다. 플레이어와 NPC가 **서로 다른 격자**다.

```csharp
    // 플레이어와 NPC를 따로 담는다. 두 ID 공간이 겹칠 수 있어 한 격자에 섞으면 서로를 지운다.
    private readonly SpatialGrid _playerGrid = new(options?.SectorSize ?? FieldOptions.DefaultSectorSize);
    private readonly SpatialGrid _npcGrid = new(options?.SectorSize ?? FieldOptions.DefaultSectorSize);
```
*`FieldServer/World/FieldWorld.cs:23-25`*

플레이어 ID는 `CharacterId`, NPC ID는 `NpcId`이고 둘 다 `long`이다. 값이 겹칠 수 있다. 하나의 격자에 넣으면 `_placement[entityId]`가 서로를 덮어쓴다. 주석이 그 이유를 적어 둔 만큼 이 분리는 지켜야 할 규칙이다.

격자 갱신은 세 곳에서 일어난다.

**① 입장과 퇴장.** `TryAdd`가 입장 때 `Place`하고(`FieldWorld.cs:33`) `Remove`가 퇴장 때 격자에서 뺀다(`:44`). 퇴장 때 빼지 않으면 나간 사람의 ID가 다른 사람의 시야에 영원히 남아 `TryGetByCharacter`에서 실패한 채 건너뛰는 유령이 된다.

**② 틱의 이동 뒤.** 이동은 `FieldWorld.Tick`이 처리한다. 격자 갱신은 **이동이 모두 끝난 뒤**, 틱의 마지막에 한 번에 한다.

```csharp
        // 위치가 확정된 뒤에 격자를 갱신한다. 섹터를 넘지 않은 이동은 여기서 아무 일도 하지 않는다.
        foreach (var player in _players.Values) _playerGrid.Place(player.Admission.CharacterId, player.MapId, player.X, player.Y);
    }

    /// <summary>
    /// 이 캐릭터에게 지금 보이는 것들을 모은다. 자기 자신도 포함된다 —
    /// 클라이언트가 남과 같은 규칙으로 자기 엔티티를 만들 수 있어야 코드가 갈리지 않는다.
    /// </summary>
    public void CollectVisible(PlayerState viewer, int radius, HashSet<long> players, HashSet<long> npcs)
    {
        players.Clear();
        npcs.Clear();
        _playerGrid.CollectNear(viewer.MapId, viewer.X, viewer.Y, radius, players);
        _npcGrid.CollectNear(viewer.MapId, viewer.X, viewer.Y, radius, npcs);
    }
```
*`FieldServer/World/FieldWorld.cs:112-126`*

- 이동 중간에 격자를 갱신하지 않고 틱 끝에 한꺼번에 하는 이유는 이동 코드를 격자와 무관하게 유지하기 위해서다. 이 구조에서는 `PlayerState.MoveTo`가 격자를 모른다.
- **자기 자신도 시야 집합에 들어간다.** 주석의 이유가 흥미롭다. 클라이언트가 자기 캐릭터도 남과 똑같은 Enter·Delta 규칙으로 만들 수 있어야 한다는 것이다. 그래서 `Publish`의 집합에는 항상 자기가 있고, 16.5절의 시야 안 인원 측정에서도 "자기를 뺀 수"를 센다(`players[i].Vision.Players.Count - 1`).
- 매개변수로 받은 집합을 `Clear()`부터 하고 채운다. 호출자가 되쓰는 집합이 이전 주기의 결과를 들고 있을 수 있어서다.

**③ 순간 이동.** 부활·운영 이동(텔레포트)은 `Tick`을 거치지 않고 위치를 바꾸므로 `Reposition`을 직접 부른다(`FieldRuntime.cs:431`, `:1236`). `Reposition`은 `Place`를 부르는 한 줄짜리 메서드다. 다만 이 두 호출은 커맨드 단계에서 실행되고 같은 틱의 `FieldWorld.Tick`이 끝에서 모든 플레이어를 다시 `Place`하므로(위 ②), 빠뜨려도 시야를 만드는 시점에는 바로잡혀 있다. 코드에서 도출한 결론이다. 그래서 이 호출은 격자를 항상 위치와 맞춰 두려는 이중 안전장치에 가깝다. 반대로 커맨드 단계에서 시야 집합을 읽는 코드가 생긴다면 이 호출이 없는 경로는 한 틱 낡은 격자를 읽게 된다.

NPC는 틱에서 이동한 뒤 곧바로 `Place`하거나 `Remove`한다.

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
```
*`FieldServer/World/FieldWorld.cs:89-97`*

"살아 있는 NPC만 보인다"는 규칙을 시야 계산이 알 필요가 없다. 죽으면 격자에서 사라지고, 다음 주기에 **Leave**가 나가고, 되살아나면 다시 `Place`되어 **Enter**가 나간다. 격자가 "누가 보일 수 있는가"를 이미 걸러 놓았기 때문이다. 17장이 NPC 시뮬레이션을 다룬다.

### 16.3.3 주기: `PublishVision`

시야 주기는 틱 루프 안에서 시작된다. 12장이 순서를 보였으므로 여기서는 해당 줄만 본다.

```csharp
        Interlocked.Increment(ref _tick);
        // 시야 계산과 직렬화를 게임 루프 안에서 한다. 월드 상태를 만지는 유일한 스레드라 잠금이 없고,
        // Gateway 링크는 만들어진 바이트를 큐에서 가져가기만 하면 된다.
        if (_tick % _options.AoiIntervalTicks == 0) PublishVision();
```
*`FieldServer/World/FieldRuntime.cs:1335-1338`*

`_tick`이 `AoiIntervalTicks`의 배수일 때만 부른다. 이 줄은 `world.Tick`(이동과 격자 갱신)이 끝난 **뒤**에 있다. 순서가 중요하다. 시야는 이번 틱에 확정된 위치로 만든다. 순서가 반대라면 한 틱 전 위치가 나간다.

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

- `cycle`은 AOI 주기 번호다. 틱 번호와 다르다. 먼 엔티티의 "5주기마다"를 세는 데 쓰인다(16.3.7절).
- `tick`은 패킷에 실려 클라이언트가 늦게 도착한 옛 패킷을 걸러 내는 기준이 된다(16.3.11절).
- **`timestamp`를 한 번만 읽는다.** 세션마다 읽으면 같은 주기 안에서 시각이 조금씩 달라진다. 버프 남은 시간(`BuffSnapshot(timestamp)`)이 이 값으로 계산되므로 같은 주기의 모든 세션이 같은 시각을 기준으로 삼는다.
- 이 `foreach`는 모든 세션을 **한 스레드에서 차례로** 돈다. 세션이 200개면 `Publish`를 200번 부르는 비용이 한 틱 안에서 든다. 12장이 보인 "비용의 대부분이 이 단계"의 정체다.
- 건너뜀 조건은 16.6.2절에서 따로 다룬다. 지금은 **"건너뛰어도 vision(기억)을 건드리지 않는다"**는 것만 기억해 두자.

### 16.3.4 `SessionVision`: 세션이 아는 것

기억하는 자료는 놀랄 만큼 작다.

```csharp
public sealed class SessionVision
{
    /// <summary>이 세션에 이미 보낸 엔티티 한 개의 마지막 모습.</summary>
    public readonly record struct Seen(ushort X, ushort Y, byte Facing, long StateVersion, long SentCycle);

    private readonly Dictionary<long, Seen> _players = [];
    private readonly Dictionary<long, Seen> _npcs = [];

    public Dictionary<long, Seen> Players => _players;
    public Dictionary<long, Seen> Npcs => _npcs;

    /// <summary>보내지 못하고 밀린 주기 수. 게이트웨이가 가져가지 못하면 늘어난다.</summary>
    public int SkippedCycles { get; set; }

    /// <summary>재접속·맵 전이 뒤에는 클라이언트가 아무것도 모르는 상태다. 다음 주기가 전부 Enter로 다시 보낸다.</summary>
    public void Reset()
    {
        _players.Clear();
        _npcs.Clear();
        SkippedCycles = 0;
    }
}
```
*`FieldServer/World/SessionVision.cs:13-34`*

엔티티 하나당 `Seen` 하나다. 담는 값은 **서버가 이 세션에 마지막으로 보낸 값 그 자체**다.

| 필드 | 의미 | 용도 |
| --- | --- | --- |
| `X`, `Y` | 마지막으로 보낸 양자화 좌표(ushort) | 지금 좌표와 비교해 움직였는지 판단 |
| `Facing` | 마지막으로 보낸 방향(byte) | 방향만 바뀌어도 움직인 것으로 본다 |
| `StateVersion` | 마지막으로 보낸 `SnapshotVersion` | 상태가 바뀌었는지 판단 |
| `SentCycle` | 마지막으로 보낸 AOI 주기 번호 | 먼 엔티티를 5주기에 한 번만 보내려고 |

**왜 "사건"이 아니라 "값"을 기억하는가.** 두 설계를 비교해 보자.

- **사건 큐 방식**: 엔티티가 움직일 때마다 "이 세션에게 위치 변경을 보내라"를 세션 큐에 쌓는다. 보낼 때 큐를 비운다. 세션이 느려 못 비우면 큐가 쌓인다. 오래된 위치 사건을 최신 하나로 합치는 코드를 따로 써야 한다. 큐가 넘치면 어떤 사건을 버릴지 정해야 하고, 버리면 기억이 어긋난다.
- **값 기억 방식**(이 저장소): 사건을 쌓지 않는다. 주기마다 "내가 마지막으로 보낸 값"과 "지금 값"을 비교해 차이를 그 자리에서 만든다. 세션이 느려 몇 주기를 건너뛰어도 다음 주기가 **그동안의 모든 변화를 한 번에** 담는다. 병합 코드가 필요 없다. 오래된 위치 자체를 만들지 않기 때문이다.

대가도 있다. 이 방식은 **매 주기 모든 시야 안 엔티티를 훑는다.** 사건 큐 방식은 움직인 것만 건드리지만 이 방식은 안 움직인 것도 비교 한 번은 한다(`seen.X != x ...`). 그래서 비용이 "시야 안 인원"에 비례한다. 16.5절의 측정에서 밀집 조건이 느린 이유다. 또 "1번 엔티티가 2주기 전에 3칸 갔다 돌아왔다" 같은 **중간 경로는 사라진다.** 위치만 보내는 이 서버에서는 문제가 없지만, 상태 변화가 "맞았다가 회복됨" 같은 사건이어야 하는 콘텐츠(데미지 숫자 표시 등)는 이 경로로 보내면 안 된다. 실제로 이 저장소는 스킬 사용·사망·부활 같은 사건은 Delta가 아니라 별도 패킷(`SkillUsed`, `PlayerDied`, `PlayerRevived`)으로 보낸다. 시야 동기화는 "지금 이 순간의 모습"만 책임진다.

`Reset()`은 기억을 지운다. 재접속이나 인계 뒤 클라이언트가 빈 화면이므로 서버도 "아무것도 안 보냈다"고 기억해야 다음 주기에 전부 Enter로 다시 보낸다. 호출하는 곳은 `ResumeAsync`와 `HandoverAsync`(`FieldRuntime.cs:1144`, `:1172`)와 입장 확정 직후다(16.6.3절).

`SkippedCycles`는 건너뛴 횟수를 센다. 이 장을 쓰며 저장소 전체를 찾아봤는데, **이 값을 읽는 코드는 없다.** 늘리고 0으로 되돌릴 뿐이다. 건너뜀의 관측은 지표(`field.aoi.cycle.skipped`)가 맡는다. 앞으로 "N주기 연속 건너뛰면 세션을 끊는다" 같은 정책을 넣을 자리로 남겨 둔 것으로 보이지만, 코드에는 그 정책이 없다.

### 16.3.5 `Publish` 1: 시야 집합과 Leave

`AoiPublisher.Publish`가 이 장의 중심이다. 첫 부분은 후보를 모으고 지난번에 보낸 집합과 비교해 **사라진 것**을 구한다.

```csharp
    public void Publish(PlayerState viewer, long cycle, long tick, long timestamp, IAoiPacketSink sink)
    {
        var vision = viewer.Vision;
        _world.CollectVisible(viewer, _options.AoiRadius, _visiblePlayers, _visibleNpcs);

        _playerEnterPool.Reset();
        _npcEnterPool.Reset();
        _playerDeltaPool.Reset();
        _npcDeltaPool.Reset();
        _leftPlayers.Clear();
        _leftNpcs.Clear();
        _playerEnters.Clear();
        _npcEnters.Clear();
        _playerDeltas.Clear();
        _npcDeltas.Clear();

        // 1) 사라진 것 — 알고 있었는데 이제 안 보이는 엔티티.
        foreach (var (characterId, _) in vision.Players)
            if (!_visiblePlayers.Contains(characterId)) _leftPlayers.Add(characterId);
        foreach (var (npcId, _) in vision.Npcs)
            if (!_visibleNpcs.Contains(npcId)) _leftNpcs.Add(npcId);
        foreach (var characterId in _leftPlayers) vision.Players.Remove(characterId);
        foreach (var npcId in _leftNpcs) vision.Npcs.Remove(npcId);
```
*`FieldServer/World/AoiPublisher.cs:61-83`*

- **그릇 재사용.** `_visiblePlayers`, `_leftPlayers`, `_playerEnters`와 `Pool<T>`가 모두 클래스 필드다. 주기마다 `Clear()`/`Reset()`만 한다. `AoiPublisher`는 싱글톤이고 `Publish`는 세션을 **차례로** 처리하므로(`FieldRuntime.PublishVision`의 `foreach`) 한 번에 한 세션만 이 그릇을 쓴다. 병렬 처리로 바꾸면 이 구조가 깨진다.
- **Leave 구하기**는 "기억에는 있는데 지금 집합에는 없는 것"이다. 기억 사전을 돌며 집합 `Contains`를 묻는다. 집합이 `HashSet`이라 `Contains`는 평균 O(1)이다.
- **순회 중 삭제 금지.** `foreach (var ... in vision.Players)` 안에서 `vision.Players.Remove`를 부르면 .NET은 `InvalidOperationException`을 던진다. 그래서 먼저 `_leftPlayers`에 모은 뒤 **루프가 끝나고** 지운다(82~83행). 초보가 자주 밟는 함정이다.
- 지울 때 `vision`에서 항목을 **즉시** 지운다. 이 시점에서 Leave 패킷은 아직 만들어지지 않았다(마지막에 `EmitLeaves`가 만든다). 기억을 먼저 고치고 패킷을 나중에 만드는 이 순서가 16.6.1절 "기억과 현실의 어긋남"의 뿌리다.

### 16.3.6 `Publish` 2: Enter와 Delta

이어서 지금 보이는 것을 하나씩 훑는다. 플레이어 쪽만 본다. NPC 쪽은 같은 모양이다.

```csharp
        // 2) 새로 보이는 것과 3) 바뀐 것.
        foreach (var characterId in _visiblePlayers)
        {
            if (!_world.TryGetByCharacter(characterId, out var target)) continue;
            var x = WorldCoordinate.Encode(target.X);
            var y = WorldCoordinate.Encode(target.Y);

            if (!vision.Players.TryGetValue(characterId, out var seen))
            {
                var enter = _playerEnterPool.Take();
                target.FillEnter(enter, timestamp);
                _playerEnters.Add(enter);
                vision.Players[characterId] = new SessionVision.Seen(x, y, target.Facing, target.SnapshotVersion, cycle);
                continue;
            }

            var stateChanged = seen.StateVersion != target.SnapshotVersion;
            var moved = seen.X != x || seen.Y != y || seen.Facing != target.Facing;
            if (!stateChanged && !moved) continue;
            // 멀리 있는 엔티티는 주기를 늘려 보낸다. 상태가 바뀐 것은 거리와 상관없이 바로 보낸다.
            if (!stateChanged && IsFar(viewer, target.X, target.Y) && cycle - seen.SentCycle < _options.FarUpdateIntervalCycles) continue;

            var delta = _playerDeltaPool.Take();
            target.FillDelta(delta, stateChanged, timestamp);
            _playerDeltas.Add(delta);
            vision.Players[characterId] = new SessionVision.Seen(x, y, target.Facing, target.SnapshotVersion, cycle);
        }
```
*`FieldServer/World/AoiPublisher.cs:85-111`*

한 엔티티에 대한 판단을 흐름도로 그리면 다음과 같다.

```mermaid
flowchart TD
  A["지금 보이는 엔티티 하나"] --> B{"세션 기억에<br/>있는가?"}
  B -->|"없다"| E["Enter 목록에 추가<br/>기억에 현재 값 기록"]
  B -->|"있다"| C{"상태 버전이 다르거나<br/>위치·방향이 다른가?"}
  C -->|"둘 다 같다"| N["아무것도 안 보낸다"]
  C -->|"바뀌었다"| F{"상태는 같고<br/>멀고(640px 밖)<br/>5주기가 안 지났나?"}
  F -->|"예"| N2["이번엔 건너뜀<br/>기억은 그대로"]
  F -->|"아니오"| D["Delta 목록에 추가<br/>기억을 현재 값으로 갱신"]
```

- **양자화한 값끼리 비교한다.** `x`, `y`는 `WorldCoordinate.Encode`로 반올림한 ushort다. 실제 위치가 12.3에서 12.4로 변해도 `Encode`는 둘 다 12이므로 `moved`가 거짓이다. 눈에 안 보이는 변화에 패킷을 쓰지 않는다. 비교 기준을 보내는 값과 같은 표현에 맞춘 것이 요점이다. 보내는 값이 달라지지 않을 때 보내지 않는다는 규칙이 이것으로 완결된다.
- **방향도 "움직임"이다.** `seen.Facing != target.Facing`이다. 제자리에서 방향만 바꿔도 Delta가 나간다.
- **Enter가 아닌 경우의 `continue`는 모두 "보낼 것이 없다"는 뜻이다.** 그래서 가만히 서 있는 사람은 시야 안 사람에게 **0바이트**를 쓴다. 옛 방식이 모든 사람에게 초당 7번 88바이트를 보냈던 것과 가장 큰 차이다.
- **먼 엔티티의 감속**은 위치만 바뀐 경우에만 걸린다(`!stateChanged`). `cycle - seen.SentCycle < 5`가 거짓이 되면, 즉 마지막으로 보낸 지 5주기가 지나면 그때 비로소 보낸다. 건너뛰는 동안 `seen`을 갱신하지 않으므로(Delta 목록에 넣지 않는 경로라 아래 `vision.Players[...] =` 줄에 닿지 않는다) 다음 비교에서 여전히 "움직였다"로 남고, 5주기째에 그때까지의 최종 위치가 한 번에 나간다. 클라이언트는 500ms에 한 번 갱신되는 먼 사람을 보간(`OnlineVision.Interpolate`, 15장)으로 이어 그린다.
- **`FillDelta`가 위치를 늘 싣는다.** 상태가 바뀌어 보내는 Delta라도 위치는 포함한다. 위치 칸이 1바이트도 안 되는 비용이라 "상태만 보내기"를 따로 만들지 않았다(YAGNI).

`FillEnter`와 `FillDelta`는 `PlayerState`에 있다. 그릇을 받아 값을 채우는 모양이다(그릇 재사용).

```csharp
    /// <summary>이미 보이는 상대에게 보낼 변화를 채운다. 위치는 늘 싣고 나머지는 바뀌었을 때만 싣는다.</summary>
    public void FillDelta(PlayerDeltaData data, bool includeState, long timestamp)
    {
        data.CharacterId = Admission.CharacterId;
        data.X = WorldCoordinate.Encode(X);
        data.Y = WorldCoordinate.Encode(Y);
        data.Facing = Facing;
        data.State = includeState
            ? new PlayerStateDelta { Hp = Hp, Level = Level, Dead = Dead, Buffs = BuffSnapshot(timestamp), AttackSequence = AttackSequence }
            : null;
    }
```
*`FieldServer/World/PlayerState.cs:360-370`*

`data.State`에 새 객체를 만들거나 `null`을 넣는다. 이 `null`이 15바이트의 비밀이다(16.3.8절). 그릇은 재사용하지만 `State`는 상태가 바뀐 주기에만 새로 만든다. 상태 변화는 드물어서 할당이 적다.

### 16.3.7 `SnapshotVersion`: 위치 말고 바뀐 것을 알아내는 법

위치와 방향은 값을 직접 비교한다. 체력·레벨·생사·버프·공격 번호는 어떻게 "바뀌었는가"를 알아내는가? 필드마다 이전 값을 따로 들고 있으면 `Seen`이 커진다. 대신 **하나의 번호**로 묶었다.

```csharp
    /// <summary>위치를 뺀 상태가 바뀌었다고 알린다. 이 값이 오른 세션에만 delta에 상태 묶음이 실린다.</summary>
    private void Touch() => SnapshotVersion++;
```
*`FieldServer/World/PlayerState.cs:151-152`*

위치를 뺀 상태가 바뀔 때마다 `Touch()`가 번호를 1 올린다. 세션의 `Seen.StateVersion`과 다르면 "이 세션이 못 본 상태 변화가 있다"는 뜻이다. 번호 하나로 "무엇이 바뀌었는지"는 모르지만 "뭔가 바뀌었다"는 알 수 있고, 그때는 `PlayerStateDelta` 묶음 전체(HP·레벨·생사·버프·공격 번호)를 보낸다.

**이것은 DB 행의 `StateVersion`과 다르다.** 이름이 비슷해 헷갈린다. DB의 `StateVersion`은 낙관적 동시성 제어용 행 버전이고(27장), 여기의 `SnapshotVersion`은 메모리에서 시야 비교용으로만 쓰는 번호다. 서버를 재시작하면 0부터 다시 센다. `PlayerState.cs:34-36`의 주석이 이 구분을 적어 두었다.

번호가 오르는 곳은 `Touch()`를 부르는 모든 곳이다. 피해(`ApplyDamage`), 회복(`Heal`), 부활(`Revive`), 보상 반영(`ApplyReward`), 공격 쿨다운 시작, 버프 적용과 만료, 장비 변경, 골드 설정이다. NPC는 `SnapshotVersion++`를 직접 쓴다(피해 `FieldNpc.cs:67`, 반격 `:79`, 부활 `:89`).

**여기서 이 장이 찾은 약점이 하나 있다.** 번호는 "보이는 상태"가 바뀔 때 올라야 하는데, `SetGold`와 `ChangeEquipment`와 `ApplyReward`는 골드·경험치·장비처럼 **Delta의 상태 묶음에 들어 있지 않은 값**을 바꾸면서도 `Touch()`를 부른다. 결과로 골드만 바뀌어도 그 캐릭터를 보는 모든 세션에 36바이트짜리 상태 묶음(체력·레벨·생사·버프를 그대로 다시 실은 것)이 나간다. 이 장에서 직접 확인했다(16.8절 실습 5).

```csharp
    public void SetGold(long gold) { Gold = gold; Touch(); }
```
*`FieldServer/World/PlayerState.cs:74-74`*

몬스터를 잡을 때마다 `ApplyReward`가 불리고, 그때마다 시야 안 모든 사람이 36바이트를 받는다. 치명적이지는 않다. 한 번 보내고 끝이며 내용이 틀리지도 않는다. 하지만 "바뀐 것만 보낸다"는 원칙에 어긋나고, 이 번호가 아무 필드나 건드리면 오른다는 규율이 코드 어디에도 강제되지 않는다는 점이 문제다. 새 필드를 추가하는 사람은 `Touch()`를 부를지 말지를 매번 판단해야 한다. 부르지 않으면 그 필드는 **Enter 때만 가고 Delta로는 영영 안 간다.** 부르면 이런 낭비가 생긴다.

### 16.3.8 패킷 모양과 15바이트

세 패킷의 정의는 `SharedProtocol/AoiPackets.cs`에 있다. 먼저 사건의 의미를 파일 맨 위 주석이 정리한다.

```csharp
// 관심 영역(AOI) 안에서 일어난 변화를 세 가지 사건으로 나눠 보낸다.
//
//   EntityEnter — 시야에 처음 들어온 엔티티. 전체 상태와 외형을 담는다.
//   EntityDelta — 계속 보이는 엔티티 중 상태가 바뀐 것. 바뀐 필드만 담는다.
//   EntityLeave — 시야에서 사라진 엔티티. ID만 담는다.
//
// 한 tick의 사건을 종류별로 한 통씩 묶어 보낸다. 엔티티마다 패킷을 따로 보내면
// 6바이트 헤더와 TCP 프레이밍이 내용보다 커진다. Leave → Enter → Delta 순서로 보내
// 클라이언트의 가시 집합이 항상 서버와 같은 순서로 바뀐다.
```
*`SharedProtocol/AoiPackets.cs:5-13`*

엔티티 한 명분의 모양이 중요하다. 처음 볼 때는 `PlayerEnterData`, 계속 보며 바뀔 때는 `PlayerDeltaData`다.

```csharp
[MemoryPackable]
public partial class PlayerDeltaData
{
    [MemoryPackOrder(0)] public long CharacterId { get; set; }
    [MemoryPackOrder(1)] public ushort X { get; set; }
    [MemoryPackOrder(2)] public ushort Y { get; set; }
    [MemoryPackOrder(3)] public byte Facing { get; set; }
    [MemoryPackOrder(4)] public PlayerStateDelta? State { get; set; }
}

/// <summary>위치를 뺀 나머지 상태. 바뀐 주기에만 실린다.</summary>
[MemoryPackable]
public partial class PlayerStateDelta
{
    [MemoryPackOrder(0)] public int Hp { get; set; }
    [MemoryPackOrder(1)] public int Level { get; set; }
    [MemoryPackOrder(2)] public bool Dead { get; set; }
    [MemoryPackOrder(3)] public PlayerBuffData[] Buffs { get; set; } = [];
    [MemoryPackOrder(4)] public long AttackSequence { get; set; }
}
```
*`SharedProtocol/AoiPackets.cs:91-110`*

![엔티티 한 명분 88B(Enter), 15B(Delta), 36B(Delta+State), 8B(Leave)와 패킷 한 통의 고정 틀](../images/ch16-packet-size.svg)

15바이트의 내역은 다음과 같다. MemoryPack은 객체 앞에 멤버 수를 나타내는 1바이트를 쓴다. `CharacterId` 8, `X` 2, `Y` 2, `Facing` 1, 그리고 `State`가 `null`일 때의 표식 1바이트로 합이 15다. 이 15바이트 실측은 `ProtocolCompatibilityTests`(`위치만_바뀐_delta는_전체_상태보다_훨씬_작다`)가 24바이트 상한으로 못 박아 두었고, 이 장에서 직접 `MemoryPackSerializer`로 재서 **15바이트**를 확인했다. 상태 묶음이 붙으면 36바이트다.

**좌표를 ushort로 줄이는 근거**는 `WorldCoordinate`에 있다.

```csharp
/// 좌표는 float 4바이트 대신 ushort 2바이트로 보낸다. 가장 큰 맵이 6,400 × 4,096 픽셀이라
/// 1픽셀 눈금으로도 ushort(0~65,535) 안에 들어간다. 캐릭터가 초당 240픽셀로 움직이므로
/// 1픽셀의 오차는 4밀리초분의 이동이고, 클라이언트는 어차피 두 스냅샷 사이를 보간해 그린다.
```
*`SharedProtocol/WorldCoordinate.cs:8-10`*

**내 위치는 양자화하지 않는다.** `EntityDelta.SelfX/SelfY`는 float 그대로다(`AoiPackets.cs:75-77`의 주석: "보정 기준이라 오차가 그대로 떨림이 된다"). 남의 위치는 화면에 그리기만 하면 되지만 내 위치는 클라이언트 예측을 서버 값으로 바로잡는 기준이다. 같은 값을 용도에 따라 다른 정밀도로 보낸다(15장).

**"변경 필드 비트마스크"가 실패한 이야기**는 [AOI 문서](../../docs/performance-baseline.md#aoi-measurements) 1.4절에 있다. 처음에는 필드마다 `int? Hp`, `bool? Dead` 같은 nullable을 두어 바뀌지 않은 필드를 비우려 했다. 그런데 MemoryPack은 `Nullable<T>`를 구조체째로 적는다. `int?` 하나가 비어 있어도 8바이트다. 측정해 보니 위치만 바뀐 delta가 36바이트였고, 위치를 뺀 나머지를 **중첩 객체 하나로 묶고 참조를 `null`로 두는** 방식으로 바꾸자 15바이트가 됐다. 참조가 `null`이면 MemoryPack은 1바이트 표식만 쓴다. 직렬화기 위에 얹은 비트마스크는 그 직렬화기가 실제로 바이트를 빼 줄 때만 의미가 있다. 이 사례는 **설계를 먼저 믿지 말고 바이트를 직접 재라**는 교훈이다.

### 16.3.9 묶어 보내기: 한 통에 몇 명까지

`Publish`의 마지막 세 줄은 목록을 패킷으로 만든다.

```csharp
        EmitLeaves(viewer, tick, sink);
        EmitEnters(viewer, tick, sink);
        EmitDeltas(viewer, tick, sink);
```
*`FieldServer/World/AoiPublisher.cs:139-141`*

**순서가 Leave → Enter → Delta**다. 클라이언트는 패킷을 받는 순서대로 가시 집합을 고친다. Leave와 Enter는 집합 자체를 바꾸고 Delta는 집합 안의 값만 고친다. 집합을 먼저 맞춰야 Delta가 없는 엔티티를 가리키지 않는다. 클라이언트도 이 가정에 기댄다. `OnlineVision.Apply(EntityDelta)`는 `Players.TryGetValue`가 실패하면(아직 Enter를 못 받은 엔티티) 그 항목을 버린다.

한 통에 담는 개수에는 상한이 있다.

```csharp
    // 한 패킷에 담는 최대 개수. 최악의 항목 크기를 곱해도 프레임 상한(8,192B) 안에 들어가게 잡았다.
    // 예전 코드는 7,000바이트를 넘으면 예외를 던져 그 맵의 링크 전체를 끊었다 — 접속자가 늘수록
    // 반드시 터지는 구조였다. 지금은 넘칠 일 자체가 없도록 나눠 보낸다.
    private const int MaxPlayerEntersPerPacket = 20;
    private const int MaxNpcEntersPerPacket = 100;
    private const int MaxPlayerDeltasPerPacket = 40;
    private const int MaxNpcDeltasPerPacket = 150;
    private const int MaxLeavesPerPacket = 300;
```
*`FieldServer/World/AoiPublisher.cs:35-42`*

프레임 상한 8,192바이트(`PacketHeader.MaxFrameSize`)와 항목 크기에서 거꾸로 정한 값이다. 이 장에서 잰 값으로 확인하면 Enter 20명(닉네임 `Tester1`~`Tester20`, 기본 외형)이 1,829바이트, Delta 40명이 646바이트다. 상태 묶음이 모두 붙은 Delta 40명(버프 한 개씩 포함)도 2,046바이트다. 8,192에는 한참 못 미친다. 최악 경우(닉네임 8글자 한글 24바이트, 버프 3종이 모두 붙은 20명)를 이 장은 직접 재지 않았고 계산으로는 대략 3~4KB다. 상한이 보수적이라는 의미다. 그만큼 패킷 수가 늘어 틀(고정 46바이트 안팎)을 더 낸다는 대가가 있다.

묶는 코드는 `Slice`로 목록을 상한 크기로 잘라 반복한다.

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

`while`이 아니라 `do ... while`이다. **목록이 비어 있어도 한 번은 반드시 돈다.** 그래서 아무것도 안 바뀌어도 Delta 한 통(46바이트)이 나간다. 이유는 주석대로다. 이 패킷이 `LastProcessedInputSequence`(서버가 마지막으로 반영한 내 입력 번호)와 `SelfX/SelfY`(내 권위 위치)를 나르기 때문이다. 클라이언트 예측 보정(15장)이 이 패킷의 도착을 기준으로 삼으므로 끊기면 안 된다. 그 대가를 따져 보자. 가만히 서 있는 접속자도 초당 10번 × 46바이트 = **460 B/s**를 받는다(1,000명 맵이면 맵 전체로 460 KB/s). [AOI 문서](../../docs/performance-baseline.md#aoi-measurements) 2.3절이 "안 움직이면 0바이트"라고 한 것은 엔티티 몫이고, 이 통 틀은 별개다.

다른 패킷의 틀은 더 작다(Leave 34바이트). 엔티티가 한 명도 안 나갈 때는 `EmitLeaves`의 `while`이 돌지 않아 Leave 통은 만들지 않는다. Enter도 마찬가지다.

`Slice`는 `new T[count]`로 매번 새 배열을 만든다. 그릇(`PlayerEnterData`)은 재사용하지만 이 슬라이스 배열은 주기마다 새로 할당된다. 크지 않고 [AOI 문서](../../docs/performance-baseline.md#aoi-measurements) 2.4절의 할당률(200명에서 2.35 MB/s)에 이미 포함되어 있다. 더 줄이려면 `ArrayPool`을 쓰겠지만 문서가 "프로파일러가 지목하면 그때 한다"고 적은 것과 같은 이유로 하지 않았다.

### 16.3.10 큐에 싣기와 Gateway로

만든 패킷은 `IAoiPacketSink`를 통해 `FieldRuntime.QueuePublic`으로 간다.

```csharp
    void IAoiPacketSink.QueueAoiPacket<T>(PlayerState viewer, T message, PacketId id) => QueuePublic(viewer, message, id);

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
*`FieldServer/World/FieldRuntime.cs:1477-1499`*

- **두 곳에서 버릴 수 있다.** 큐 전체 상한(16,384개, `MaxPendingPublicPackets`)을 넘었을 때와 직렬화한 프레임이 상한을 넘었을 때다. 두 경우 모두 **조용히 return**한다(지표와 로그는 남긴다). **이때 `SessionVision`은 이미 "보냈다"고 고쳐져 있다.** 16.6.1절이 이것을 다룬다.
- **직렬화는 이 시점에 끝난다.** `TryWrite`가 바이트로 만든다. 그 뒤로는 바이트 덩어리가 큐를 오간다. `ArrayPool`에서 빌린 배열에 복사해 큐에 싣는다.
- `_pendingBySession`이 세션마다 "큐에 있는 패킷 수"를 센다. `PublishVision`의 건너뜀 판단이 이 수를 읽는다.

Gateway 링크는 틱마다 이 큐를 비운다. 이 길의 전체가 다음 그림이다.

```mermaid
sequenceDiagram
  autonumber
  participant L as 게임 루프
  participant Q as _publicPackets 큐
  participant S as 링크 송신 루프
  participant G as Gateway
  participant C as 클라이언트
  L->>Q: QueuePublic (pending +1)
  Note over L: 다음 틱의 커맨드 단계
  S->>L: TakeOutboundAsync (루프 왕복 1회)
  L->>Q: 큐를 비워 내보낼 것을 건넨다 (pending -1)
  S->>G: ForwardPublicPacket
  Note over G: 활성(active) 세션만 통과<br/>아니면 ForwardDropped
  G->>C: 암호화해 전송
```

`TakeOutboundAsync`는 12장에서 본 "루프 왕복 1회" 그것이다(`FieldRuntime.cs:1012`). 큐에서 꺼낼 때 `ReleasePending`으로 세션별 수를 줄인다(`:1040`). 주인 Gateway가 아닌 패킷은 `DeferredItemLifetimeMs`(5초) 동안 다시 큐에 넣어 두었다가 그래도 아무도 안 가져가면 버린다(`:1041-1043`). Gateway는 전달받은 패킷을 **활성 세션**에만 내보낸다.

```csharp
    public bool TryGetDeliveryRoute(string sessionId, string admissionId, out FieldAdmissionCommand route)
        => _active.TryGetValue(sessionId, out route!) && route.AdmissionId == admissionId;
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:163-164`*

활성이 아니면(입장 절차가 끝나기 전이거나 이미 끊긴 세션) `ForwardDropped`로 세고 버린다(`FieldGameConnectionManager.cs`의 `ReceiveLoopAsync`). 이 규칙이 필요한 이유와 그 후유증은 16.6.3절에서 다룬다.

### 16.3.11 받는 쪽: `OnlineVision`

TestClient의 `OnlineVision`이 세 패킷을 받아 "지금 화면에 있어야 할 것"을 만든다. 서버의 `SessionVision`과 짝을 이루는 클라이언트 쪽 자료다.

```csharp
    /// <summary>지나간 route의 패킷인가. 맵 전이 직후에 늦게 도착한 것들을 걸러 낸다.</summary>
    public bool IsStale(long routeEpoch, long serverTick)
        => routeEpoch < RouteEpoch || (routeEpoch == RouteEpoch && serverTick < ServerTick);

    public void Apply(EntityEnter enter)
    {
        if (IsStale(enter.RouteEpoch, enter.ServerTick)) return;
        Advance(enter.MapId, enter.RouteEpoch, enter.ServerTick);
        foreach (var player in enter.Players) Players[player.CharacterId] = new OnlinePlayerView(player);
        foreach (var npc in enter.Npcs) Npcs[npc.NpcId] = new OnlineNpcView(npc);
    }

    public void Apply(EntityLeave leave)
    {
        if (IsStale(leave.RouteEpoch, leave.ServerTick)) return;
        Advance(leave.MapId, leave.RouteEpoch, leave.ServerTick);
        foreach (var characterId in leave.Players) Players.Remove(characterId);
        foreach (var npcId in leave.Npcs) Npcs.Remove(npcId);
    }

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
*`TestClient/Networking/OnlineVision.cs:52-84`*

- **`Enter`는 덮어쓰고 `Leave`는 지운다.** `Players[id] = new ...`이므로 같은 ID의 Enter가 두 번 와도(서버가 `Reset` 후 다시 보내는 경우) 안전하다. 멱등이다. `Remove`도 없는 키에 불러도 안전하다.
- **`Delta`는 모르는 엔티티를 버린다.** "Enter가 없는 Delta"는 서버 쪽 기억이 어긋났다는 신호지만, 클라이언트에는 그것을 서버에 알릴 길이 없다. 클라이언트는 조용히 버릴 뿐이다. 화면에 안 보이는 엔티티가 서버 입장에서는 "보냈다"인 상태가 이것이다.
- **`IsStale`**은 맵 전이 직후 늦게 도착한 옛 맵의 패킷을 버린다. `(RouteEpoch, ServerTick)` 쌍이 앞서지 못하면 낡은 것이다. 메서드 주석이 "맵 전이 직후에 늦게 도착한 것들"을 걸러 낸다고 적었다. 맵 전이는 18장에서 다룬다.
- **클라이언트는 받은 것을 확인해 주지 않는다.** ACK가 없다. 서버는 "큐에 넣었다"는 시점에 "보냈다"로 기억한다. 이 설계가 가능한 것은 TCP가 순서와 도착을 보장하고, 중간 단계(Field 큐, Gateway)가 버리는 길이 계측되기 때문이다. 그 길이 어디인지가 16.6절의 주제다.

### 16.3.12 시야에 기대는 다른 기능

`SessionVision`은 시야 패킷만의 자료가 아니다. 전투·스킬 사건을 **누구에게 보낼지** 정하는 데도 쓴다.

```csharp
    private IEnumerable<PlayerState> ViewersOf(PlayerState actor)
        => _world.Players.Where(viewer => viewer == actor || viewer.Vision.Players.ContainsKey(actor.Admission.CharacterId));
```
*`FieldServer/World/FieldRuntime.cs:461-462`*

"이 캐릭터가 자기 시야에 있는 세션"이 대상이다. 스킬 사용 효과·부활 알림·외형 변경이 이 목록에게 간다. 이 구현은 시야 계산을 다시 하지 않고 **이미 보낸 기억**에 묻는다. 효율적이지만 기억이 틀리면 그 영향이 시야 밖으로 번진다. 어떤 세션이 Enter를 영영 못 받았다면 그 세션은 남의 스킬 이펙트도 못 본다. 그래서 16.6절의 어긋남이 눈에 보이는 문제가 된다.

### 16.3.13 AOI를 정하는 설정

지금까지 나온 상수는 대부분 `FieldOptions`에서 온다.

```csharp
    // ---- 관심 영역(AOI) --------------------------------------------------------------------

    /// <summary>공간 격자의 섹터 한 변(픽셀).</summary>
    public int SectorSize { get; set; } = DefaultSectorSize;

    /// <summary>내 섹터에서 몇 칸까지를 시야로 볼 것인가. 1이면 3×3 섹터다.</summary>
    public int AoiRadius { get; set; } = 1;

    /// <summary>이 거리(픽셀) 안의 엔티티는 매 주기, 밖은 <see cref="FarUpdateIntervalCycles"/>주기마다 보낸다.</summary>
    public float NearRadius { get; set; } = 640f;

    /// <summary>시야 갱신 주기를 게임 틱 수로 센다. 2틱 = 100ms다.</summary>
    public int AoiIntervalTicks { get; set; } = 2;

    /// <summary>먼 엔티티는 이만큼의 시야 주기마다 한 번만 보낸다. 5주기 = 500ms.</summary>
    public int FarUpdateIntervalCycles { get; set; } = 5;

    /// <summary>한 세션이 아직 가져가지 못한 AOI 패킷이 이보다 많으면 이번 주기를 건너뛴다(느린 클라이언트 대응).</summary>
    public int MaxPendingAoiPacketsPerSession { get; set; } = 24;
```
*`FieldServer/FieldOptions.cs:46-64`*

| 설정 | 기본값 | 허용 범위(`Validate`) | 올리면 | 내리면 |
| --- | ---: | --- | --- | --- |
| `SectorSize` | 512 | 64~8,192 | 시야가 넓어지고 후보가 제곱으로 늘어난다 | 시야가 좁아져 화면 가장자리가 비기 쉽다 |
| `AoiRadius` | 1 | 0~8 | 조회 칸 수가 `(2r+1)²`로 늘고 시야가 넓어진다 | 0이면 내 섹터만 본다 |
| `NearRadius` | 640 | 0 이상 | 더 먼 엔티티까지 매 주기 갱신 | 먼 엔티티가 늘어 500ms 갱신이 많아진다 |
| `AoiIntervalTicks` | 2 | 1~20 | 대역폭·CPU 감소, 남의 움직임이 거칠어짐 | 반대 |
| `FarUpdateIntervalCycles` | 5 | 1~100 | 먼 엔티티 갱신이 드물어짐 | 1이면 거리 감속이 꺼진다 |
| `MaxPendingAoiPacketsPerSession` | 24 | 3~1,000 | 링크가 밀려도 더 오래 만든다 | 더 일찍 건너뛴다 |

`Validate`가 범위 밖의 값은 서버 시작 때 예외로 막는다(`FieldOptions.cs:69-88`). 이 값들이 `appsettings.json`에 드러나 있어서 운영이 코드 수정 없이 바꿀 수 있지만, **맵마다 다르게 줄 수는 없다.** Field 프로세스 하나가 맵 하나(또는 채널 하나)를 맡으므로 프로세스별 설정으로는 다르게 줄 수 있으나, 한 맵 안에서 좁은 실내와 넓은 야외를 나눠 줄 수는 없다. [AOI 문서](../../docs/performance-baseline.md#aoi-measurements) 5절이 "알려진 한계"로 적은 부분이다.

---

## 16.4 시야 집합 따라가기

코드를 다 읽었으니 한 엔티티가 한 세션의 기억 안에서 거치는 상태를 정리해 보자. 세션 기준으로 어떤 엔티티는 "모름"이거나 "아는 중"이다.

```mermaid
stateDiagram-v2
  [*] --> 모름
  모름 --> 아는중: Enter<br/>(시야 집합에 처음 들어옴)
  아는중 --> 아는중: Delta<br/>(위치·방향·상태가 바뀜)
  아는중 --> 모름: Leave<br/>(시야 집합에서 빠짐)
  아는중 --> 모름: Reset<br/>(재접속·인계·입장 확정)
```

이 상태는 **서버가 세션마다** 든다(`SessionVision`). 클라이언트의 `OnlineVision`도 같은 상태를 든다. 두 쪽이 같은 순서로 같은 전이를 겪는 한 같은 상태다. 한쪽만 전이하면 어긋난다(16.6절).

세 사람이 있는 장면 하나를 주기별로 따라가 보자. 아래는 이 장이 코드에서 도출한 시나리오이고, 바이트는 16.5.2절에서 잰 크기(Enter 한 명 88 B + 통 틀 38 B, Delta 한 명 15 B + 통 틀 46 B, Leave 한 명 8 B + 통 틀 34 B)로 맞춘 값이다. 섹터는 512픽셀, 반경 1이다. 보는 사람 A는 `(400, 900)`(섹터 X=0)에서 시작해 오른쪽으로 걷는다. B는 `(700, 900)`(X=1)에, C는 `(1700, 900)`(X=3)에 서 있다. 보는 사람 자신도 시야 집합에 들어 있으므로 A가 움직이는 주기에는 A 자신의 위치 Delta(15 B)가 함께 나간다.

| 주기 | 일어난 일 | A의 시야 섹터 → 집합 | A가 받는 패킷 | 바이트 |
| --- | --- | --- | --- | ---: |
| 1 | A가 입장한 직후(기억이 비어 있다) | X=0~1 → {A, B} | Enter {A, B}, 빈 Delta | 214 + 46 = 260 |
| 2 | 모두 가만히 있다 | X=0~1 → {A, B} | 빈 Delta | 46 |
| 3 | B가 제자리에서 방향만 바꿈 | X=0~1 → {A, B} | Delta {B} | 46 + 15 = 61 |
| 4 | A가 걸어서 섹터 X=1로 넘어감 | X=0~2 → {A, B} | Delta {A 자신} | 61 |
| 5 | A가 섹터 X=2로 넘어감 | X=1~3 → {A, B, C} | Enter {C}, Delta {A 자신} | 126 + 61 = 187 |
| 6 | C가 섹터 X=4로 이동(A는 가만히) | X=1~3 → {A, B} | Leave {C}, 빈 Delta | 42 + 46 = 88 |

이 표에서 읽을 점이 셋 있다.

- **섹터 경계를 넘는 것 자체는 사건이 아니다.** 4번 줄에서 A는 경계를 넘었지만 시야 집합이 같아 Enter도 Leave도 없다. 사건은 **집합이 달라질 때**만 나온다(5번, 6번 줄).
- **Leave는 상대가 멀어져도(6번 줄) 내가 멀어져도 생긴다.** 두 경우 모두 "내 시야 집합에서 빠졌다"는 같은 판정이다. 누가 움직였는지는 상관이 없다.
- **같은 시야 집합 변화를 모든 세션이 각자 겪는다.** C가 X=4로 가면 C를 보던 모든 세션에게 각각 Leave가 나가고, 새로 C를 보게 된 세션에게는 Enter가 나간다. 한 사건이 시야 안 인원 수만큼의 패킷이 된다.

![세션이 기억한 집합과 지금 보이는 집합의 차이가 Leave, Enter, Delta로 나뉘는 모습](../images/ch16-visible-set.svg)

---

## 16.5 얼마나 줄었는가: 측정

이 절의 숫자는 출처가 셋이다. 구분해서 읽자.

- **[문서]**: 저장소 `docs/`의 측정 기록을 옮긴 값이다. 이 장에서 다시 재지 않았다.
- **[직접 실행]**: 이 장을 쓰며 이 머신에서 실제로 돌려 얻은 값이다.
- **[계산]**: 코드나 문서의 식에서 도출한 값이다. 측정이 아니다.

### 16.5.1 문서의 측정: 기준선과 AOI 이후 [문서]

[AOI 구현 문서](../../docs/performance-baseline.md#aoi-measurements) 2.1절의 표다. 조건은 같은 머신, Debug 빌드, SQLite, 서버 13개 프로세스, 부하는 `tests/LoadClient`의 봇이다. 봇이 서로 얼마나 흩어졌는지(`--spread`)가 측정 조건에 들어간다.

| 봇 수 | 지속 | 끊김 (이전 → 지금) | 이동 RTT p50 | 봇당 초당 바이트 (이전 → 지금) |
| --- | --- | --- | --- | --- |
| 1 | 60초 | 0 → 0 | 124.7ms → 109.2ms | 2,291 → 691 B/s |
| 32 | 300초 | **31 → 0** | (붕괴) → 109.6ms | (붕괴) → 4,847 B/s |
| 200 | 120초 | (불가능) → 0 | — → 111.3ms | — → 2,526 B/s |

*`docs/performance-baseline.md#aoi-measurements` 2.1절 표의 일부.*

32봇 행에서 기준선은 램프업 중 T+18초에 `Field link ping timed out.`이 나고 접속자가 한꺼번에 끊겼다. 기준선 문서 4.2절의 분석대로라면 원인은 이동 입력을 게임 루프에 직렬로 태우던 구조이고, AOI 문서 1.5절은 같은 변경에서 수신 루프가 게임 루프를 기다리지 않게 고쳤다고 적었다. 즉 AOI·delta의 직접 효과가 아니다. 문서도 요약에서 둘을 구분해 적었다. 이 장의 주제인 대역폭만 보면 다음 표가 더 정확하다.

| 조건 (문서 2.2절) | 시야 안 캐릭터 p50 / p95 / max | 주기당 수신 | 봇당 초당 바이트 |
| --- | --- | --- | --- |
| 32봇, 스폰에 밀집(`--spread 0`) | 31 / 31 / 31 | 465.5 B | 4,847 B/s |
| 32봇, 흩어짐(`--spread 2400`) | 7 / 14 / 18 | 121.9 B | 1,271 B/s |
| 200봇, 흩어짐(`--spread 2400`) | 52 / 106 / 112 | 220.7 B | 2,526 B/s |

*`docs/performance-baseline.md#aoi-measurements` 2.2절 표.*

**밀집 조건에서 AOI는 아무것도 줄이지 않는다.** 31명이 모두 시야 안이므로 줄일 것이 없다. 그런데도 기준선 외삽치(21.9 KB/s)의 1/4.5다. 이 차이는 전부 delta와 표현 축소에서 왔다. 흩어지면 같은 32명인데 보이는 사람이 31명에서 7명으로 줄고 받는 양도 3.8배 줄었다. 이것이 **AOI의 몫**이다.

또 하나의 문서 측정이 있다. [성능 기준선](../../docs/performance-baseline.md) 9절은 **1,000명을 맵 하나에 채널 5개로 나눠(채널마다 200명)** 20분간 돌렸다. 시야 패킷은 평균 408.8바이트에 초당 10회, 시야 주기 간격은 p50 97.75ms, p95 119.18ms였고(목표 100ms), 봇당 수신은 4,795.8 B/s였다. 이 측정은 `--spread 900`이라 보이는 인원이 중앙값 128명으로 200명 기준값(52명)보다 빽빽했다. 조건표에 빌드 종류가 적혀 있지 않다. 이 문서의 수치는 Field 증설과 채널이 같이 들어간 값이므로 AOI 단독 효과로 읽으면 안 된다.

### 16.5.2 직접 실행한 값 [직접 실행]

문서 수치를 믿기만 하지 않고 이 장에서 네 가지를 직접 돌렸다. 환경은 20논리코어 Windows 머신, .NET 10이다.

**① 엔티티 한 명분 크기.** 저장소 밖에 만든 작은 프로그램이 `FieldServer`와 `SharedProtocol`을 참조해 `MemoryPackSerializer`로 직렬화한 크기를 쟀다. 닉네임은 `Tester`, 외형은 기본값이다.

| 항목 | 크기 |
| --- | ---: |
| `PlayerEnterData` (처음 볼 때) | **88 B** |
| `PlayerDeltaData` (위치만) | **15 B** |
| `PlayerDeltaData` (위치 + 상태 묶음) | 36 B |
| `EntityLeave` 항목 하나 (ID) | 8 B |
| 빈 `EntityDelta` 한 통 | 46 B |
| `EntityDelta` + 위치 항목 1개 | 61 B |
| `EntityLeave` 항목 1개 한 통 | 42 B |
| `EntityEnter` 항목 1개 한 통 | 126 B |

문서의 "88 B에서 15 B"가 그대로 재현된다. 다만 한 가지를 덧붙여야 한다. **88바이트는 AOI 이전 스냅샷 한 명분의 값이기도 하고 이번 Enter 한 명분의 값이기도 하다.** 처음 볼 때(Enter)는 크기가 그대로이고, 이후 계속 볼 때의 크기가 88에서 15(또는 0)로 줄었다. "엔티티 한 명분 88→15"는 정확히 "처음이 아닌 매 주기의 한 명분"이다. 그리고 항목 크기와 별개로 **한 통의 틀**(46바이트)이 있어서, 항목이 하나뿐인 통에서는 틀이 내용의 3배다. 이것이 한 통에 많이 묶는 이유다.

**② 같은 장면에서 전송량 비교.** 실제 서버 대신 `AoiPublisher`를 직접 부르는 시뮬레이션을 돌렸다(세션 하나가 주기마다 받는 바이트를 `MemoryPackSerializer`로 직렬화한 길이로 센다). 이동 모델은 [LoadBot](../../tests/LoadClient/LoadBot.cs)을 흉내 냈다. 각자 `spread` 안의 무작위 지점을 중심으로 한 변 800픽셀 사각형 안에서 초당 240픽셀로 배회하고 평균 1초(20틱)마다 방향을 새로 고른다(3×3 방향 중 하나이고 제자리도 포함이다). 시야 주기는 틱 2개마다(100ms), 3초 예열 뒤 30초(300주기)를 쟀다. 서버는 Release 빌드다. 표의 "밀집"은 전원이 스폰(1312, 896) 둘레에서 배회하는 배치이고, "2400 분산"은 `LoadBot`의 `--spread 2400`과 같은 범위(스폰에서 ±2400, 맵 안으로 제한)에 흩어진 배치다. 같은 조건의 "전체 상태" 막대는 **맵 전원의 `PlayerEnterData`를 매 주기 모두에게 보낼 때의 크기를 계산한 값**이다. 옛 코드의 실측이 아니다.

측정의 뼈대는 두 조각이다. 먼저 "전체 상태" 막대의 계산이다. 맵 전원의 `PlayerEnterData`를 한 통에 20명씩 담아 직렬화한 길이를 더한다.

```csharp
    // 반사실: AOI도 delta도 없이, 맵 전원의 전체 상태를 매 주기 모두에게 보낸다(현재 Enter 표현으로).
    var fullPerSession = 0L;
    for (var start = 0; start < n; start += 20)
    {
        var chunk = players.Skip(start).Take(20).Select(p => { var d = new PlayerEnterData(); p.FillEnter(d, 0); return d; }).ToArray();
        fullPerSession += MemoryPackSerializer.Serialize(new EntityEnter { MapId = 1, Players = chunk }).Length;
    }
```
*`aoisim/Program.cs:155-161` (저장소 밖 측정 프로그램의 일부)*

AOI 쪽은 `AoiPublisher.Publish`를 직접 부르되 패킷을 실제 큐 대신 이 `Sink`가 받는다. 큐에 싣는 것과 같은 방식으로(`MemoryPackSerializer.Serialize`) 바이트 수를 센다.

```csharp
sealed class Sink : IAoiPacketSink
{
    public long Bytes, EnterEntities, DeltaEntities, LeaveEntities;
    public void Reset() { Bytes = EnterEntities = DeltaEntities = LeaveEntities = 0; }
    public void QueueAoiPacket<T>(PlayerState viewer, T message, PacketId id) where T : PacketBase
    {
        Bytes += MemoryPackSerializer.Serialize(message).Length;
        switch (message)
        {
            case EntityEnter e: EnterEntities += e.Players.Length + e.Npcs.Length; break;
            case EntityDelta d: DeltaEntities += d.Players.Length + d.Npcs.Length; break;
            case EntityLeave l: LeaveEntities += l.Players.Length + l.Npcs.Length; break;
        }
    }
}
```
*`aoisim/Program.cs:168-182` (저장소 밖 측정 프로그램의 일부)*

| N | 배치 | 시야 안 p50 / p95 / max | AOI 주기당 받는 양 | 초당(10주기) | 전체 상태(계산) 초당 |
| ---: | --- | --- | ---: | ---: | ---: |
| 32 | 밀집 | 30 / 31 / 31 | 462 B | 4.6 KB | 29.2 KB |
| 200 | 밀집 | 196 / 199 / 199 | 2,714 B | 27.1 KB | 181.8 KB |
| 1,000 | 밀집 | 981 / 999 / 999 | 13,305 B | 133.0 KB | 909.0 KB |
| 32 | 2400 분산 | 6 / 12 / 14 | 139 B | 1.4 KB | 29.2 KB |
| 200 | 2400 분산 | 31 / 58 / 68 | 473 B | 4.7 KB | 181.8 KB |
| 1,000 | 2400 분산 | 167 / 285 / 330 | 2,143 B | 21.4 KB | 909.0 KB |

![맵 인원 32·200·1,000명에서 전체 상태와 AOI(밀집·분산)의 세션당 초당 바이트를 로그 눈금으로 비교한 막대 그래프](../images/ch16-bandwidth.svg)

이 표에서 **AOI와 delta의 효과를 따로 읽을 수 있다.**

- **밀집 배치는 AOI가 줄일 시야가 거의 없다.** 시야 안 인원이 N−1에 가깝다. 그런데도 "전체 상태"의 1/6.3(32명), 1/6.7(200명), 1/6.8(1,000명)이다. 이것이 **delta와 표현 축소만의 효과**다. 매 주기 모두의 88바이트가 움직인 사람의 15바이트가 되었고, 가만히 있는 사람은 0이 되었다.
- **분산 배치에서는 거기에 AOI가 더해진다.** 같은 1,000명에서 밀집 133.0 KB/s가 분산 21.4 KB/s가 된다(6.2배). 전체 상태 대비로는 **1/42**다.
- 세 열 모두 **N에 비례**한다. AOI도 delta도 O(N²)를 O(N)으로 바꿨을 뿐 "밀집하면 여전히 인원에 비례해 커진다"는 점은 그대로다. 문서가 "시야 안 인원에 상한이 없다"고 적은 한계다(16.7절).
- 밀집 열 중 32명 행에서 `enter`/`leave`가 주기마다 0.35개씩 나왔다(1,000명 행은 10.5개). 한 곳에 모여 있어도 섹터 경계가 그 사이를 지나면 서로 시야에 들락날락한다는 뜻이다. 16.6.5절의 경계 떨림이 이것의 극단이다.

**③ CPU.** 같은 시뮬레이션에서 `Publish` 한 번의 평균 시간(Release, 직렬화 포함, 큐 적재 제외)은 다음과 같다.

| N | 밀집 | 2400 분산 |
| ---: | ---: | ---: |
| 32 | 9.3 µs/세션 → 주기당 0.30 ms | 0.7 µs/세션 → 0.02 ms |
| 200 | 13.4 µs/세션 → 주기당 2.7 ms | 3.1 µs/세션 → 0.6 ms |
| 1,000 | 68.5 µs/세션 → 주기당 68 ms | 13.4 µs/세션 → 13 ms |

12장이 200명 틱 평균을 835~1,193µs로 쟀고 그 94~96%가 `PublishVision`이라고 했다. 시야 주기는 두 틱에 한 번이므로 그 값은 "짝수 틱"의 비용이다. 이 장의 200명 분산 0.6 ms와 밀집 2.7 ms가 같은 크기의 범위 안에 있다. **1,000명 밀집은 한 주기에 68 ms다.** 이것은 한 틱 예산 50 ms(12장)를 넘는다. 단, `FieldOptions.MaxCharactersCeiling`이 500이라 Field 한 대에 1,000명은 들어가지 못한다. 이 숫자는 "밀집하면 이 단계가 한 틱을 통째로 먹는다"는 경향을 보인 것이다.

**④ 실서버의 소규모 측정.** 로컬에 서버를 띄우고 `tests/LoadClient`로 16봇을 돌렸다(램프업 10초, 측정 30초, 클라이언트 구간 암호화, Gateway 1대, 채널 1개).

| 항목 | `--spread 0` | `--spread 2400` |
| --- | ---: | ---: |
| 입장 / 끊김 | 16/16, 0 | 16/16, 0 |
| 맵 분포 | map 1=5, **map 3=11** | map 1=15, map 3=1 |
| 시야 안 인원 p50 / p95 / max | 11 / 14 / 15 | 4 / 8 / 9 |
| 시야 패킷 (주기당 평균) | 181.3 B | 99.1 B |
| 시야 주기 간격 p50 / p95 | 95.4 / 111.5 ms | 95.4 / 111.3 ms |
| 봇당 수신 | 1,909 B/s | 1,047 B/s |
| 이동 RTT p50 / p95 | 111.4 / 158.9 ms | 111.3 / 158.8 ms |

**이 표에는 측정 조건이 흐트러진 곳이 있다.** `--spread 0`에서 봇 16개 중 11개가 맵 3으로 넘어갔다. 현재 맵 1의 데이터에는 포털이 두 개 있다. 하나는 (2176, 1280)이고 `LoadBot`이 피하게 해 둔 것이 이쪽이다. 다른 하나는 **(1536, 832)이고 스폰(1312, 896)에서 약 233픽셀**이다. 400픽셀 반경으로 배회하는 봇이 밟기 쉽다(이 실행에서 16개 중 11개가 넘어갔다). 부하 시험 도구가 맵 데이터의 변화를 따라가지 못해, 문서의 "봇 전원이 맵 1에 있음" 조건이 지금은 `--spread 0`에서 재현되지 않는다. `--spread 2400`은 상당수가 포털에서 멀어 15명이 맵 1에 남았다. 그러므로 위 두 열을 문서 2.2절의 "밀집 대 분산" 비교와 같은 의미로 읽으면 안 된다. 그래도 흐름은 같다. 시야 안 인원이 줄면 받는 양이 줄고(1,909 → 1,047 B/s), 지연은 그대로이며(111ms대), 시야 주기는 100ms 목표에 가깝다(p50 95ms).

`field.aoi.cycle.skipped`와 `field.packet.oversized`는 이 실행의 Field `/metrics` 출력에 **이름 자체가 나타나지 않았다.** 한 번도 증가하지 않은 카운터는 내보내지 않기 때문이다. 문서가 같은 결과를 "한 번도 올라가지 않았다"고 적었다. 정상 부하에서는 건너뜀과 상한 초과가 없다는 뜻이다.

### 16.5.3 이 측정이 말하지 못하는 것

- 위의 시뮬레이션은 실제 클라이언트가 아니다. 이동 입력의 불규칙함, 스킬 사용, NPC, 연결 끊김은 없다. 비율은 믿어도 절대값은 아니다.
- 실서버 측정은 16봇이라 시야 안 인원이 작다. 200봇 이상의 측정은 문서에 있고 이 장에서 다시 재지 않았다.
- 서버와 부하 클라이언트가 같은 머신이다.
- 지연 측정은 루프백이다. 실제 지연은 여기에 왕복 네트워크 지연을 더해야 한다.

---

## 16.6 실패했을 때 일어나는 일

시야 동기화의 실패는 대부분 **조용하다.** 서버에 오류가 나지 않고, 클라이언트는 예외 없이 그냥 어떤 캐릭터가 안 보인다. 그래서 어디서 틀어질 수 있는지를 먼저 알아 두어야 한다.

### 16.6.1 "보냈다"는 기억과 현실이 어긋나는 길

이 설계의 핵심 가정은 **"서버가 `SessionVision`에 적은 값은 클라이언트가 실제로 받은 값이다"**이다. 이 가정이 깨지면 그 세션의 그 엔티티는 **영구히** 어긋난다. 이유를 따라가 보자. 서버는 이미 보냈다고 믿으므로 다시 Enter를 보내지 않고, 이후 Delta만 보낸다. 클라이언트는 Enter를 받은 적이 없어 Delta를 버린다(`OnlineVision.Apply(EntityDelta)`의 `TryGetValue` 실패). 영영 안 보인다.

기억은 `Publish` 안에서 **패킷을 큐에 싣기 전에** 갱신된다(16.3.5·16.3.6절). 그 뒤의 어느 단계든 패킷을 버리면 이 어긋남이 생긴다. 코드에서 찾은 길은 다음과 같다.

| # | 어디서 | 조건 | 어떻게 세는가 | 어긋남이 남는가 |
| --- | --- | --- | --- | --- |
| 1 | `QueuePublic` (Field) | `_publicPackets`가 16,384개 이상 | `field.queue.rejected`, WARN 로그 | **남는다** |
| 2 | `QueuePublic` (Field) | 직렬화한 프레임이 8,192바이트 초과 | `field.packet.oversized`, ERROR 로그 | **남는다** |
| 3 | `TakePublicPackets` (Field) | 주인 Gateway가 5초 안에 못 가져감 | `field.queue.dropped`, WARN 로그 | 남는다 |
| 4 | `ReceiveLoopAsync` (Gateway) | 활성 세션이 아니거나 RouteEpoch가 다르거나 연결이 없음 | `gateway.forward.dropped` | **남는다** |
| 5 | 클라이언트 `IsStale` | 옛 route의 패킷 | 계측 없음 | 의도된 폐기(맵 전이) |

1·2번은 만드는 쪽의 상한이다. 코드 주석이 "마지막 방어선"이라 부르듯 정상 부하에서는 타지 않아야 한다. 하지만 **이 두 곳에서 버릴 때 `SessionVision`을 되돌리는 코드가 없다.** 버리고 나서도 `vision.Players[characterId] = new Seen(...)`은 이미 실행됐다. 호출 순서가 `Publish` 안에서 `Emit*`보다 앞이라 `QueuePublic`의 반환값(성공/실패)도 `Publish`가 모른다(`QueueAoiPacket`은 `void`다).

**복구는 있는가.** 기억을 지워 전부 다시 보내게 하는 `Vision.Reset()`은 재접속(`ResumeAsync`), Gateway 인계(`HandoverAsync`), 입장 확정(`VisionReset`)에서만 불린다. **주기적인 전체 재동기화도, 클라이언트가 "내 화면이 이상하다"고 서버에 알리는 패킷도 없다.** 이 장을 쓰며 저장소에서 resync·refresh에 해당하는 것을 찾아봤고 없었다. 그래서 위 표의 1·2·3·4번 중 어느 것이 한 번이라도 일어나면 그 세션은 재접속하기 전까지 그 엔티티를 못 보거나(Enter 유실), 이미 사라진 엔티티를 계속 본다(Leave 유실).

그 가운데 실제로 정상 운영에서 일어날 수 있는 것은 4번이다. 세션이 끊기는 중간에는 한두 주기 동안 정상적으로 일어난다(그 세션은 어차피 사라진다). 그러나 이 표의 경로가 한 번 열리면 되돌릴 수 없다는 점은 그대로이고, 문서도 그래서 `gateway.forward.dropped`가 노는 동안 올라가면 장애 신호라고 적었다.

**앞으로 고친다면.** 방법은 둘이다. 하나, `QueueAoiPacket`이 성공 여부를 돌려주게 하고, 실패하면 `Publish`가 그 엔티티의 기억을 지워(`Reset`처럼) 다음 주기에 다시 보내게 한다. 둘, 기억을 큐에 싣는 **성공 뒤에** 갱신한다. 둘 다 이 장에서 구현하지 않았다. 못 한 일로 16.7절에 적는다.

> **고침 (2026-10-23)**: 첫 방법으로 고쳤다. `IAoiPacketSink.QueueAoiPacket`이 큐에 실었는지를 `bool`로 돌려주고(`QueuePublic`이 상한·프레임 초과로 버리면 `false`), `AoiPublisher.Publish`가 실패한 종류별로 기억을 되돌린다. Leave를 잃으면 사라진 엔티티의 기억을 도로 남겨 다음 주기가 Leave를 다시 보내게 하고, Enter·Delta를 잃으면 해당 엔티티의 기억을 지워 다음 주기가 Enter로 다시 보내게 한다(클라이언트의 `Apply(EntityEnter)`는 덮어쓰므로 중복돼도 안전하다). 표 1·2번(Field 큐)이 닫혔고, 3·4번(Gateway 쪽에서 버림)은 Field가 모르므로 여전히 남는다. `AoiTests`에 "큐에 못 실린 Enter는 다음 주기에 다시 나간다"를 추가했다.

### 16.6.2 느린 클라이언트와 주기 건너뜀

설계 문서가 가장 신경 쓰는 실패는 "느린 클라이언트가 서버 전체를 늦추는 것"이다. 이 저장소의 대응이 `MaxPendingAoiPacketsPerSession`이다. 코드를 다시 보자.

```csharp
            if (_pendingBySession.GetValueOrDefault(player.Admission.AdmissionId) >= _options.MaxPendingAoiPacketsPerSession)
            {
                // 밀린 세션은 이번 주기를 통째로 건너뛴다. 시야 기억을 갱신하지 않았으므로 다음 주기가
                // 그동안의 차이를 한 번에 담는다 — 오래된 위치 delta가 최신 하나로 합쳐지는 자리가 여기다.
                player.Vision.SkippedCycles++;
                _metrics.AoiCycleSkipped();
                continue;
            }
```
*`FieldServer/World/FieldRuntime.cs:1431-1438`*

이 코드가 **보는 것**이 무엇인지 정확히 읽어야 한다. `_pendingBySession`은 **Field가 큐에 넣었으나 Gateway 링크가 아직 가져가지 않은** 패킷 수다. 값은 `QueuePublic`이 올리고(`:1496`) `TakePublicPackets`가 링크에 건넬 때 내린다(`:1040`). 링크는 틱마다 큐를 비운다. 그러므로 24개가 쌓였다는 것은 다음 중 하나다.

- 그 세션의 주인 Gateway와 Field 사이 링크가 막혔다(예: Gateway 쪽이 느림, 링크 끊김).
- 한 주기에 24개 이상의 패킷을 한꺼번에 만들었다(예: 입장 직후 대량 Enter, 16.6.4절). 이 경우는 곧 풀린다.

**클라이언트의 TCP 수신 속도는 이 수에 반영되지 않는다.** 클라이언트가 느려서 Gateway→클라이언트 구간이 막혀도 Field→Gateway 링크는 계속 비워지고 `pending`은 0에 가깝다. 이 구간의 대응은 Gateway의 `ClientConnectionRegistry.Send`가 `SendFrame`에서 던지는 예외를 잡아 세션을 닫는 것(전송 타임아웃)이고, 세션별 보낼 양의 상한은 코드에 없다. 송신 큐 상한은 SuperSocketLite의 설정에 맡겨 있다. 이 장은 그 기본값을 읽거나 실험하지 않았다.

이것은 [설계 문서](../part1-start/ch03-architecture.md)와 다르다. 설계 문서는 "세션의 송신 속도가 생성 속도보다 느리면 ... 병합 후에도 큐 상한을 넘으면 해당 **연결을 종료**해 한 클라이언트의 지연이 Field tick이나 다른 세션으로 전파되지 않게 한다"고 적었다. 구현은 연결을 종료하지 않고 그 주기를 건너뛸 뿐이며, 건너뜀의 기준도 클라이언트가 아니라 링크다. [배압 문서](../part6-concurrency/ch26-actor-queue-backpressure.md)의 표도 "`_publicPackets` 16,384, 세션 24 → AOI 주기 건너뜀/거절"이라고 구현에 맞게 적었고, 마지막 문단은 "상용에서는 송신 버퍼 상한을 넘은 느린 클라이언트를 종료한다"고 한다. 상용에서 더 하는 일로 남겨 둔 것이다.

**건너뛴 주기에 무엇이 안 가는가.** 건너뛰면 그 세션에게는 **빈 Delta조차 가지 않는다.** 빈 Delta가 나르던 `LastProcessedInputSequence`와 `SelfX/SelfY`도 한 주기 늦어진다. 클라이언트 예측 보정(15장)이 한 주기 동안 서버 확인을 받지 못한다는 뜻이다. 건너뜀이 1~2주기면 눈에 띄지 않겠지만 계속되면 클라이언트는 보정 없이 예측만으로 움직인다. 코드에서 도출한 결론이고 이 장은 직접 건너뜀을 일으켜 보지 않았다. **건너뜀 경로에는 단위 테스트가 없다.** `tests/`에서 `MaxPendingAoiPacketsPerSession`이나 `SkippedCycles`를 찾아봤으나 없었다. 이 장이 코드에서 읽어 설명하는 동작이 자동으로 지켜지지 않는다는 뜻이다.

### 16.6.3 입장 직후의 Enter 유실: 이 저장소가 실제로 겪은 사건

[AOI 문서](../../docs/performance-baseline.md#aoi-measurements) 4.2절은 "가장 오래 붙잡은 문제"라며 이 사건을 적었다. 두 Gateway에 한 명씩 붙였더니 **한쪽만 상대를 못 봤다.** 위 16.6.1절의 4번 길이 정상 경로에서 열린 사례다.

```mermaid
sequenceDiagram
  autonumber
  participant F as Field
  participant G as Gateway
  participant C as 클라이언트
  F->>F: 입장 수락 직후부터 시야를 만든다<br/>vision에 "보냈다" 기록
  F->>G: Enter 패킷
  Note over G: 아직 pending이라 활성 아님<br/>ForwardDropped 로 버림
  G->>C: FieldEnterResponse (입장 확정)
  Note over G: Activate: pending에서 active로
  G->>F: VisionReset (resume)
  F->>F: Vision.Reset() — 기억 삭제
  F->>G: 다음 주기에 전부 다시 Enter
  G->>C: 이번엔 활성이라 전달
```

원인은 시간 차이다. Field는 입장을 받아들인 순간부터 그 세션의 시야를 만들기 시작하는데, Gateway가 자기 쪽 등록(`Activate`)을 마치는 것은 그보다 뒤다. 그 사이의 패킷을 Gateway가 버렸다. Field는 "이미 보냈다"고 기억하므로 그 엔티티는 두 번 다시 Enter되지 않는다.

**첫 번째 고침은 틀렸다.** "등록 중인 세션에도 내보내자"고 하자 이번에는 월드 상태가 입장 응답보다 먼저 도착해서, 클라이언트는 자기가 어느 맵의 어디에 있는지도 모르는 상태로 시야 패킷을 받았다. **최종 해법**은 순서를 지키고 공백을 메우는 것이다. Gateway는 활성 세션에만 내보내고(입장 응답이 먼저), 입장이 확정되면 Field에 "이 세션은 아무것도 모른다"고 알린다.

```csharp
    public void Activate(string sessionId, string admissionId)
    {
        if (!_pending.TryGetValue(sessionId, out var command) || command.AdmissionId != admissionId) return;
        _active.TryAdd(sessionId, command);
        _pending.TryRemove(sessionId, out _);
        // 접속 표시는 여기서 바로 건다. 갱신 주기(기본 5초)를 기다리면 그동안 이 사람은
        // 다른 Gateway 에게 "접속 중이 아님"으로 보이고, 파티 초대나 친구 목록이 그를 놓친다.
        _tokens.MarkOnline(_options.WorldId, command.User.AccountId, command.User.CharacterId, command.User.NickName);
        _commands.TryAdd(command with { Kind = FieldAdmissionKind.VisionReset });
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:517-526`*

마지막 줄이 `VisionReset`을 큐에 넣는다. Field는 그것을 재접속(`resume`)과 같은 경로로 처리해 `Vision.Reset()`을 부른다. **재접속이 쓰려고 만든 경로를 그대로 재사용했다.** 두 상황은 사실 같다. 클라이언트가 아무것도 모르는 상태로 돌아왔다는 점에서다. 이 사건에서 얻는 교훈은 문서에 이미 있다. 상태 기반 delta에서는 "보냈다"의 기억이 실제로 전달됐을 때만 참이므로 중간 단계가 조용히 버릴 수 있는 곳이 하나라도 있으면 영구 손실이 된다.

**이 고침에도 약한 곳이 있다.** 마지막 줄 `_commands.TryAdd(...)`의 반환값을 확인하지 않는다. 큐가 가득 차 있으면 `VisionReset`이 사라지고, 그러면 이 세션은 입장 직후에 버려진 Enter를 영영 못 받는다. 10장이 같은 지점을 약점으로 적었다(`VisionReset` 유실). 입장 시점에 큐가 가득 차는 상황은 드물지만 대량 입장이 바로 그 상황이다.

**코드의 주석이 서로 어긋난다.** 같은 규칙을 다루는 주석이 두 곳에서 정반대를 말한다. `FieldGameConnectionManager.ReceiveLoopAsync`의 주석은 "입장 절차가 아직 끝나지 않은(pending) 세션의 패킷도 내보낸다"(`FieldGameConnectionManager.cs:220`)라고 적었는데, 바로 아래 코드가 쓰는 `TryGetDeliveryRoute`는 **활성 세션만** 통과시킨다. `FieldAdmissionProcessor`는 같은 메서드 위에 "활성 세션만 통과시킨다 ... 내보내지 않지만 잃어버리지도 않는다"고 적었다. 두 번째가 코드의 실제 동작이고 첫 번째 주석은 "최초 고침(틀린 것)" 때의 흔적으로 보인다. 같은 파일에서 `Activate` 위에는 같은 뜻의 `summary`가 두 번 겹쳐 있다(`FieldAdmissionProcessor.cs:505-516`). 규칙이 미묘한 곳에서 주석이 코드와 어긋나 있으면 다음 수정자가 틀린 쪽을 믿는다.

### 16.6.4 대량 입장과 밀집

"처음 보는 사람이 많을수록 비싸다"는 Enter의 구조적 비용이다. 한 지점에 N명이 한꺼번에 모이는 장면(예: 이벤트 시작, 서버 점검 뒤 일제 접속)을 생각해 보자. 이 순간 모든 세션이 **아무것도 모르는 상태에서 N−1명을 한꺼번에** 받아야 한다.

[직접 실행] 시뮬레이션으로 N명이 같은 곳에 있고 세션 전원의 기억이 비어 있을 때 첫 `Publish`를 전원에게 한 번씩 부른 결과다(JIT 예열 한 번 뒤의 값이고 큐 적재 비용은 제외했다).

| N | 만든 패킷 수 | 총 바이트 | 세션당 | 세션당 패킷 | `Publish` 전원 한 바퀴 |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 50 | 200 | 230,500 | 4,610 B | 4.0 | 2.3 ms |
| 200 | 2,200 | 3,645,200 | 18,226 B | 11.0 | 29.4 ms |
| 500 | 13,000 | 22,748,000 | 45,496 B | 26.0 | **184.6 ms** |

숫자를 읽어 보자.

- 세션 하나가 받는 첫 Enter는 N에 비례한다. 500명이면 45 KB가 한 주기에 간다. 평소(분산 배치)의 주기당 수백 바이트와 비교하면 약 100배다.
- 패킷 수는 `ceil((N−1)/20)`개의 Enter에 Delta 1개를 더한 것이다(`MaxPlayerEntersPerPacket = 20`). 500명이면 26개로, 세션당 상한 24(`MaxPendingAoiPacketsPerSession`)를 한 번에 넘는다. 그러나 이 상한은 **다음 주기의 `Publish` 앞에서** 검사하므로, 링크가 그 사이에 큐를 비우면(틱마다 비운다) 건너뛰지 않는다. 링크가 그 양을 100ms 안에 못 보내면 사정이 달라진다. 총 22.7 MB는 1 Gbps 회선에서 약 180 ms다. 링크의 송신 루프가 아직 전송 중이어서 `TakeOutbound`를 못 부르면 세션 전원의 `pending`이 24를 넘은 채 다음 주기를 맞아, **세션 전원이 그 주기를 건너뛴다.** 위는 코드에서 도출한 시나리오이고 직접 일으켜 보지 않았다.
- **전체 패킷 수 13,000개는 큐 상한 16,384개에 가깝다.** 상한이 16,384이고 Field의 정원 최대치가 500(`MaxCharactersCeiling`)이므로 이 장면은 상한 안에 간신히 들어간다. 다만 같은 시점에 다른 패킷(스킬·NPC 사건 등)이 큐에 있으면 넘칠 수 있고, 넘치면 16.6.1절의 1번 길이 열려 Enter 유실이 일어난다. 이 장은 큐를 실제로 넘겨 보지 않았고 위는 산수에서 도출한 위험이다.
- **`Publish` 전원 한 바퀴가 184.6ms**다. 한 틱 예산 50ms의 3.7배다. 500명이 한 지점에 모인 순간 이 단계 하나가 틱 3~4개 분량을 먹는다. 12장의 틱 밀림 설명이 그대로 적용된다. 밀린 틱은 합쳐지고(`PeriodicTimer`), 그동안 입력은 큐에 쌓인다.

200명 시나리오는 29.4ms로 예산 안이다. [AOI 문서](../../docs/performance-baseline.md#aoi-measurements)의 200명 실서버 측정이 문제없이 끝난 이유와 맞는다. 500명은 `MaxCharactersCeiling`에서 허용하는 값이지만 **문서가 시험한 적이 없다**(문서 3절: "500을 시험하지 않은 이유").

이 위험을 줄이는 방법은 상용 서버가 흔히 쓴다. 한 주기에 새로 보내는 Enter 수를 상한으로 묶어(세션당 N개씩) 여러 주기에 나눠 보내는 것, 입장 속도를 제한하는 것, 가까운 순으로 우선 보내는 것이다. 이 저장소에는 없다. 문서 5절도 "시야 안 인원에 상한이 없다. 한 곳에 200명이 모이면 200명분을 그대로 보낸다. 지금은 나눠 보내기만 할 뿐 잘라내지는 않는다"고 적었다.

### 16.6.5 섹터 경계의 떨림

섹터 격자에는 **히스테리시스가 없다.** 시야 집합이 섹터 경계를 기준으로 즉시 바뀐다. 캐릭터가 경계 위에서 왔다 갔다 하면 시야 집합이 매 주기 바뀐다. 직접 확인해 보자. [직접 실행] 시청자 한 명이 섹터 경계(x=1024)를 사이에 두고 1픽셀씩 오가고(x=1023, 1025가 번갈아), 시청자가 섹터 2에 있을 때만 시야에 드는 섹터 3에 정지한 캐릭터 20명이 있다.

```csharp
    // 섹터 경계(x=1024)에서 1픽셀씩 오가는 시청자 한 명과, 시청자가 섹터 2에 있을 때만 시야에 드는 섹터 3(x 1536~2047)의 정지한 20명.
    var viewer = Add(1, 1023, 896);
    for (var i = 0; i < 20; i++) Add(100 + i, 1600 + i * 10, 800 + i * 5); // 섹터 3 (x 1536~2047)
    var pub = new AoiPublisher(w, o); var sk = new Sink();
    long total = 0, enters = 0, leaves = 0;
    for (var c = 1; c <= 21; c++)
    {
        viewer.MoveTo(c % 2 == 0 ? 1025 : 1023, 896); w.Reposition(viewer); // 섹터 1(x<1024)과 2(x>=1024)
        sk.Reset(); pub.Publish(viewer, c, c, Stopwatch.GetTimestamp(), sk);
        if (c > 1) { total += sk.Bytes; enters += sk.EnterEntities; leaves += sk.LeaveEntities; }
```
*`aoisim/Program.cs:35-44` (저장소 밖 측정 프로그램의 일부)*

결과는 다음과 같다.

| 주기 | 시청자 x | 받은 바이트 | Enter | Leave |
| ---: | ---: | ---: | ---: | ---: |
| 1 | 1023 | 173 | 1 | 0 |
| 2 | 1025 | **1,879** | 20 | 0 |
| 3 | 1023 | 255 | 0 | 20 |
| 4 | 1025 | **1,879** | 20 | 0 |
| 5 | 1023 | 255 | 0 | 20 |

2픽셀 왕복으로 **주기마다 20명이 들어왔다 나갔다 한다.** 21주기 중 20주기 평균은 1,067 B/주기이고, 경계를 넘지 않을 때의 61 B/주기(시청자 하나만 보일 때)의 17배다. 매번 Enter는 20명의 전체 상태(약 1.8 KB)를 다시 보낸다. 클라이언트에는 20명이 화면에서 지워졌다 다시 만들어진다(`OnlinePlayerView` 생성, 보간 상태 초기화). 눈에 보이는 깜빡임이 생길 수 있다. 이 장은 클라이언트에서 깜빡임을 눈으로 확인하지 않았다.

현실의 플레이어가 2픽셀을 오가는 일은 드물다. 하지만 **섹터 경계 위에서 서성이는 캐릭터**나 **경계를 따라 달리는 캐릭터**는 현실에 있다. 상용 서버의 해법은 시야에 **들어올 때와 나갈 때의 기준을 다르게** 두는 것이다. 예를 들어 Enter는 반경 1칸 안에서, Leave는 반경 2칸 밖에서만 낸다. 그러면 경계를 오가도 두 기준 사이에서는 아무 일도 일어나지 않는다. 이 저장소는 YAGNI에 따라 넣지 않았다. 비용은 위 표의 17배다.

### 16.6.6 그 밖의 실패

| 실패 | 어떻게 되는가 | 근거 |
| --- | --- | --- |
| 세션이 끊기고 재접속 | 캐릭터는 월드에 남아 있고(재개 유예), 재접속하면 `Vision.Reset()`으로 기억을 지워 다음 주기가 전부 Enter로 다시 보낸다 | `FieldRuntime.ResumeAsync`(`:1172`), 11장 |
| Gateway 인계(drain) | 새 Gateway가 세션을 받아 같은 방식으로 `Reset` | `FieldRuntime.HandoverAsync`(`:1144`), 11장 |
| 맵 전이 | 새 Field의 새 `PlayerState`는 빈 `SessionVision`을 가지므로 새 맵의 모두가 Enter로 온다. 클라이언트는 `RouteEpoch`가 바뀐 옛 패킷을 `IsStale`로 거른다 | `OnlineVision.IsStale`, 18장 |
| 엔티티가 죽음/퇴장 | NPC는 `Remove`로 격자에서 빠져 다음 주기 Leave, 플레이어는 `FieldWorld.Remove`가 격자에서 뺀다 | `FieldWorld.cs:44`, `:94-96` |
| 시야 안 인원이 매우 많음 | 상한이 없다. 전부 보낸다 | 16.7절 |
| 한 주기에 여러 섹터를 건너뜀(순간 이동 등) | 문제없다. 매 주기 집합을 새로 비교하므로 사이의 섹터를 거치지 않아도 같은 규칙으로 Leave·Enter가 나온다 | 16.3.6절 |
| `AoiPublisher`가 병렬로 호출됨 | 그릇(`_visiblePlayers`, `Pool<T>`)이 필드 하나라 데이터가 섞인다. 호출자가 게임 루프 하나라는 전제 | `AoiPublisher.cs` 주석 |

---

## 16.7 이 저장소가 단순화한 것과 못 한 것

이 장의 코드는 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 부족한 곳은 부족하다고 적는다. 전체 목록은 [production-gap](../../docs/production-gap.md)에 있고 아래는 이 장과 관련된 것이다.

| 항목 | 현재 상태 | 상용이라면 |
| --- | --- | --- |
| 유실 뒤 복구 | **고침(Field 큐에서 버린 경우)**: `QueueAoiPacket`이 성공 여부를 돌려주고 `Publish`가 기억을 되돌린다. Gateway에서 버린 경우(16.6.1 표 3·4번)는 남아 있다. 기억과 실제의 어긋남(16.6.1)을 복구하는 길이 Reset 경로(재접속·인계·입장)뿐이다. 주기 재동기화도, 클라이언트 요청도 없다. `QueuePublic`이 버려도 `Publish`는 모른다 | 성공 뒤에 기억 갱신, 혹은 주기적 체크섬·재동기화 |
| 시야 안 인원 상한 | 없다. 한 곳에 몰리면 전부 보낸다(500명에서 한 주기 `Publish` 184ms) | 거리·중요도 순 상위 N명 우선, 신규 Enter 속도 제한, 여러 주기에 분산 |
| 느린 클라이언트 | 건너뜀의 기준이 클라이언트가 아니라 Field→Gateway 링크다. 연결 종료도 없다. 건너뜀 경로에 테스트가 없다 | 세션별 송신 버퍼 상한과 초과 시 종료 |
| 섹터 경계 | 히스테리시스가 없어 경계에서 떨리면 Enter·Leave가 매 주기 반복된다 | 들어올 때와 나갈 때 기준을 다르게 |
| 시야 범위 | 월드 좌표 사각형이라 화면보다 좁을 수 있다. 맵마다·상황마다 다르게 줄 수 없다 | 클라이언트가 시야 반경을 알리고(상한 검증), 맵별 설정 |
| 거리별 갱신 | 가깝다/멀다 두 단계(`NearRadius`)뿐이다 | 거리 구간별 빈도, 중요도(파티원·적·보스) 우선순위 |
| 보이는 상태 번호 | `SnapshotVersion`이 `SetGold` 등 보이지 않는 값에도 오른다. 규율이 코드에 없다 | 필드별 변경 비트 또는 상태 묶음의 해시 비교 |
| 엔티티 ID | `CharacterId`가 8바이트다. delta 15바이트 중 8바이트가 이것이다 | 세션별 짧은 핸들(2~4바이트). 문서가 이유를 적었다 |
| 패킷 버퍼 | 항목 그릇은 재사용하지만 `Slice` 배열은 주기마다 새로 만든다 | `ArrayPool`·`IBufferWriter`. 문서가 "프로파일러가 지목하면"이라 적었다 |
| 직렬화 | 세션마다 따로 직렬화한다. AOI가 세션마다 내용이 달라 공유할 수 없다 | 같은 섹터 묶음을 한 번 직렬화해 공유하는 구조(어렵다) |
| 측정 | 전부 Debug 루프백. 서버와 부하 생성기가 같은 머신. 500·1,000명(단일 Field)은 시험하지 않았다 | 별도 부하 생성기와 실제 네트워크 |

### 문서와 코드가 어긋나는 곳

| 문서의 서술 | 실제 코드·측정 |
| --- | --- |
| [AOI 문서](../../docs/performance-baseline.md#aoi-measurements): 섹터 512는 "1600×900 화면 주변 여유까지 포함한다" | 가로로는 포함하지 않는다. 확실히 보는 거리가 512, 화면 반폭이 800(16.2.5절, 코드 상수에서 도출) |
| [설계 문서](../part1-start/ch03-architecture.md): 느린 클라이언트는 병합하고, 병합 후에도 큐 상한을 넘으면 연결을 종료 | 병합 자리는 있으나(값 기억 방식) 연결 종료는 없다. 건너뜀의 기준도 링크의 미전달 수다(16.6.2절) |
| 설계 문서: "세션 AOI 상태 — 현재 Sector, `VisibleEntityIds`, 마지막 전송 version" | 현재 섹터는 기억하지 않는다. `Seen`에 위치·방향·버전·주기가 있다 |
| [용어집](../appendix/a-glossary.md): enter/delta/leave는 `EntityChangeKind` | 저장소에 `EntityChangeKind`가 없다. 세 패킷 클래스가 직접 구분한다 |
| 용어집: `SnapshotVersion` — "AOI 수신자가 마지막으로 본 엔티티 변경 버전" | 엔티티가 가진 번호다. 수신자가 마지막으로 본 값은 `SessionVision.Seen.StateVersion`이다 |
| AOI 문서 2.3절: 처음 볼 때 "약 70~90 B", 나갈 때 "8 B", 안 움직이면 "0 B" | 항목 몫은 맞다. 한 통의 틀(Delta 46 B, Leave 34 B, Enter 38 B)이 별도로 든다. 가만히 서 있어도 세션은 빈 Delta로 초당 460 B를 받는다 |
| 코드 주석(`FieldGameConnectionManager.cs:220`): pending 세션의 패킷도 내보낸다 | `TryGetDeliveryRoute`는 활성 세션만 통과시킨다. `FieldAdmissionProcessor`의 주석과 AOI 문서 4.2절이 맞다(16.6.3절) |
| 기준선 문서 5절·AOI 문서: 봇이 맵 1에 머문다(포털 회피) | 맵 1에 포털이 (1536, 832)에 하나 더 생겼고 `LoadBot`이 모른다. `--spread 0`이면 봇 대부분이 맵 3으로 간다(16.5.2절 ④) |
| `SessionVision.SkippedCycles` 주석: "게이트웨이가 가져가지 못하면 늘어난다" | 맞지만 읽는 코드가 없어 쓰이는 곳이 없다 |

이 모든 불일치를 이 장에서 고치지는 않았다. 코드와 문서는 별개의 수정이고, 이 장은 어디가 어긋났는지를 적었다.

---

## 16.8 직접 해 보기

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. 아래 실습 1·2·4·5는 서버 없이 `dotnet test`나 작은 프로그램으로 돌아간다. 실습 3만 서버가 필요하다.

> **이 절의 값은 두 종류다.** 표에서 **[직접 실행]**이라 표시한 값은 집필 중 실제로 돌려 얻은 것이다. **[도출]**이라 표시한 값은 코드에서 계산한 기대값이고 직접 확인하지 않았다.

### 실습 1. AOI 단위 테스트 읽고 돌리기 [직접 실행]

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~AoiTests|FullyQualifiedName~ProtocolCompatibility"
```

집필 중 실행 결과는 13개 통과, 실패 0이었다(이 두 클래스의 합계). `AoiTests`의 여섯 테스트가 이 장의 규칙을 하나씩 못 박는다.

| 테스트 | 확인하는 규칙 |
| --- | --- |
| `시야는_섹터_반경_안의_캐릭터만_담는다` | 같은 섹터는 보이고 먼 섹터는 안 보인다 |
| `시야는_같은_맵의_캐릭터만_담는다` | 좌표가 같아도 다른 맵은 안 섞인다 |
| `처음_보이면_Enter_계속_보이며_움직이면_Delta_벗어나면_Leave가_나간다` | 세 사건의 전이와 `State`가 null인 것 |
| `바뀐_것이_없어도_Delta는_매_주기_나간다` | 빈 Delta |
| `상태가_바뀌면_Delta에_상태_묶음이_함께_실린다` | `SnapshotVersion` |
| `재접속하면_시야를_비워_다음_주기에_전부_Enter로_다시_보낸다` | `Vision.Reset()` |

`RecordingSink`가 객체를 그대로 받지 않고 **바이트를 거쳐** 되읽는 것이 눈에 띈다(`AoiTests.cs`의 `RecordingSink`). [AOI 문서](../../docs/performance-baseline.md#aoi-measurements) 4.1절이 적은 "빈 껍데기 패킷" 사건 때문이다. MemoryPack은 컴파일 시점의 타입으로 직렬화하므로 `PacketBase`로 좁아지면 파생 필드가 빠진다. 객체 비교 테스트는 이것을 못 잡는다.

**빠진 것을 찾아 보자.** 이 여섯 테스트는 건너뜀(`MaxPendingAoiPacketsPerSession`), 먼 엔티티 감속(`FarUpdateIntervalCycles`), 한 통에 담는 개수 상한, 격자의 `Place`/`Remove`를 직접 다루지 않는다. 이 중 하나를 골라 "이걸 지우면 어떤 실제 버그를 놓칠까"를 자문해 보자. 건너뜀은 16.6.2절의 약점 때문에 테스트 가치가 크다.

### 실습 2. 패킷 크기 직접 재기 [직접 실행]

`ProtocolCompatibilityTests`의 `위치만_바뀐_delta는_전체_상태보다_훨씬_작다`가 15바이트(상한 24)를 확인한다. 직접 재려면 `FieldServer`와 `SharedProtocol`을 참조하는 임시 콘솔 프로젝트를 만들어 다음처럼 쟀다(이 코드는 저장소에 없다).

```csharp
    int L<T>(T v) => MemoryPackSerializer.Serialize(v).Length;
    Console.WriteLine($"PlayerDeltaData(position only)={L(new PlayerDeltaData { CharacterId = 1, X = 1312, Y = 896, Facing = 64 })}");
```
*`aoisim/Program.cs:9-10` (저장소 밖 측정 프로그램의 일부)*

실행 결과는 16.5.2절 ① 표와 같다(`15`, 상태 포함 `36`, `PlayerEnterData` `88`, 빈 `EntityDelta` `46`). `State`에 값을 넣어 보고, `Players`에 항목 40개를 담아 8,192바이트에서 얼마나 떨어져 있는지 보자. 한 통 상한이 얼마나 보수적인지 알 수 있다.

### 실습 3. 서버를 띄워 AOI 지표 보기 [직접 실행]

Redis가 `6379`가 아니면 `MMORPG_REDIS`로 지정한다(이 장은 WSL의 Redis를 6390번대 포트로 따로 띄웠다).

```powershell
dotnet build MMORPG.slnx -c Debug
$env:MMORPG_REDIS = "127.0.0.1:6397"
$env:MMORPG_INTERNAL_KEY = "load-key"
./tools/local/Start-Servers.ps1 -SkipChecks
./tools/local/Invoke-LoadTest.ps1 -Bots 16 -Channels 1 -Spread 2400 -DurationSeconds 30 -RampSeconds 10
```

출력에서 `Vision packets`(주기당 평균 바이트, 초당 주기 수), `Visible entities`(시야 안 인원), `Received bytes`를 본다. 이 장의 실행값은 16.5.2절 ④ 표다. `--spread 0`과 `2400`을 바꿔 가며 같은 값을 비교한다. **`--spread 0`에서는 봇이 포털로 빠져나가는 것을 `Map distribution` 줄에서 확인하자**(16.5.2절의 조건 흐트러짐).

Field의 지표는 다음처럼 본다(맵 1 채널 1 Field의 포트는 `25218`).

```powershell
curl http://127.0.0.1:25218/metrics | Select-String "aoi|oversized|snapshot"
```

`field_snapshot_sent_bytes_total`이 올라가는 것을 볼 수 있다. `field_aoi_cycle_skipped_total`과 `field_packet_oversized_total`은 증가한 적이 없으면 출력에 나타나지 않는다. 끝나면 서버를 정리한다.

```powershell
./tools/local/Stop-Servers.ps1
```

### 실습 4. 섹터 경계 떨림 재현하기 [직접 실행]

16.6.5절의 코드를 테스트로 옮겨 본다. `AoiTests`의 `Add`와 `RecordingSink`를 재사용하면 된다(`AoiTests.cs`의 비공개 도우미라 같은 클래스 안에서 쓴다). 시청자를 `x=1023`과 `1025`로 번갈아 옮기고 `world.Reposition(viewer)`를 부른 뒤 `Publish`한다. 시야에 드는 쪽에 캐릭터 20명을 `x=1600~1790`에 세워 둔다.

기대값은 16.6.5절의 표와 같다(이 장의 실행: 짝수 주기마다 Enter 20명 약 1,879 B, 홀수 주기마다 Leave 20명 255 B). `AoiRadius`를 0으로 바꾸면 어떻게 되는지 예측해 보고 확인하자. **[도출]** 반경 0이면 내 섹터만 보이므로 20명(섹터 3)은 시청자가 섹터 2에 있어도 안 보이고, 이 실험의 Enter·Leave는 일어나지 않는다. 대신 시야가 내 섹터 하나로 줄어 경계를 오갈 때마다 양쪽 섹터의 사람이 통째로 바뀌므로, 두 섹터에 사람이 있으면 떨림은 오히려 커진다.

### 실습 5. `SetGold`가 시야에 미치는 영향 [직접 실행]

16.3.7절의 약점을 직접 확인한다. 시야 안의 다른 캐릭터에게 `SetGold(12345)`를 부르고 `Publish`한다.

```csharp
    // 골드만 바뀌어도 보는 사람에게 상태 묶음이 가는가.
    var other = (w.TryGetByCharacter(100, out var o100), o100).o100;
    viewer.MoveTo(1025, 896); w.Reposition(viewer);
    sk.Reset(); pub.Publish(viewer, 100, 100, Stopwatch.GetTimestamp(), sk);
    sk.Reset(); pub.Publish(viewer, 101, 101, Stopwatch.GetTimestamp(), sk);
    Console.WriteLine($"settled: bytes={sk.Bytes}");
    other.SetGold(12345);
    sk.Reset(); pub.Publish(viewer, 102, 102, Stopwatch.GetTimestamp(), sk);
    Console.WriteLine($"after SetGold on entity 100: bytes={sk.Bytes} deltaEntities={sk.DeltaEntities}");
```
*`aoisim/Program.cs:48-56` (저장소 밖 측정 프로그램의 일부)*

이 장의 실행 결과는 `settled: bytes=46`(빈 Delta만), `after SetGold ...: bytes=82 deltaEntities=1`이다. 아무것도 보이게 바뀌지 않았는데 36바이트가 늘었다. 이 약점을 고치려면 어디를 바꿔야 할지 생각해 보자. `ChangeEquipment`와 `ApplyReward`도 같은지 확인하고, 고친다면 어떤 테스트를 먼저 쓸지 정해 보자.

### 실습 6. 대량 입장 비용 재 보기 [직접 실행]

16.6.4절의 표를 재현한다. N명을 한 곳에 세우고 모든 세션의 첫 `Publish`를 부르는 프로그램이다(저장소에 없다).

```csharp
    var pub = new AoiPublisher(w, o); var sk = new Counting();
    foreach (var v in all) pub.Publish(v, 1, 1, Stopwatch.GetTimestamp(), sk); // 예열(JIT) 한 번
    foreach (var v in all) v.Vision.Reset();
    sk = new Counting();
    var t0 = Stopwatch.GetTimestamp();
    foreach (var v in all) pub.Publish(v, 1, 1, Stopwatch.GetTimestamp(), sk);
    var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
```
*`aoisim/Program.cs:74-80` (저장소 밖 측정 프로그램의 일부)*

`Counting`은 패킷마다 직렬화한 길이를 더하는 `IAoiPacketSink`다. N을 50, 200, 500으로 바꿔 보자. **[도출]** 패킷 수는 `N × (ceil((N−1)/20) + 1)`이다. 500명이면 `500 × (25 + 1) = 13,000`으로 표와 같다. 한 번 더 생각해 보자. 이 값이 16,384에 닿는 N은 얼마인가. `N × (ceil((N−1)/20) + 1) ≥ 16,384`를 풀면 대략 N = 562다(561명이면 16,269개, 562명이면 16,860개). Field 정원 상한(500) 안에서는 닿지 않지만 여유가 25%뿐이다(계산이고 직접 확인하지 않았다).

### 도전 과제

1. **히스테리시스.** `AoiPublisher.Publish`가 Leave는 반경 2에서, Enter는 반경 1에서 판정하게 바꿔 보자. `CollectNear`를 두 번 부르면 되는가, 아니면 Leave 판정만 다른 집합을 쓰면 되는가. 실습 4의 시나리오에서 Enter·Leave가 사라지는지 확인한다.
2. **유실 복구.** `IAoiPacketSink.QueueAoiPacket`이 `bool`을 돌려주게 하고, 실패하면 `Publish`가 해당 엔티티를 `Seen`에서 지우게 해 보자. 어떤 순서로 코드를 바꿔야 하는가. 단위 테스트는 어떻게 쓰는가(큐를 일부러 가득 채우는 가짜 sink).
3. **건너뜀 테스트.** `MaxPendingAoiPacketsPerSession`을 3으로 줄인 `FieldRuntime`에서 링크가 안 비우는 상황을 만들어 `SkippedCycles`가 오르고 `Vision`이 변하지 않는 것을 확인하는 테스트를 써 보자(`FieldRuntimeFixture`를 읽는다).
4. **신규 Enter 분산.** 한 주기에 세션당 새 Enter를 최대 40개까지만 보내도록 바꿔 보자. 나머지는 어떻게 다음 주기로 넘기는가. `Seen`에 기록하지 않으면 다음 주기에 자연히 다시 Enter 후보가 되는가. 실습 6의 184ms가 어떻게 바뀌는가.
5. **섹터 크기 실험.** `SectorSize`를 256, `AoiRadius`를 2로 바꾸고 16.5.2절의 시뮬레이션을 다시 돌려 보자. 같은 "확실히 보는 거리" 512에서 조회 칸 수가 9에서 25로 늘고 후보 수는 줄어든다는 16.2.5절의 계산이 CPU와 바이트에서 어떻게 나타나는가.

---

## 16.9 정리와 다음 장 연결

이 장은 서버가 틱마다 월드를 바꾸는 일(12~14장) 다음 단계, 곧 **바뀐 월드를 누구에게 어떻게 알리는가**를 다뤘다. 핵심을 다시 적는다.

1. **전체를 모두에게 보내면 O(N²)다.** 한 통이 N명분이고 받는 사람이 N명이다. 1,000명이면 계산상 5 Gbps다. 이것을 공간(AOI)·시간(delta)·표현(양자화·null 표식)의 세 겹으로 줄인다.
2. **`SpatialGrid`가 후보를 찾는다.** 섹터 사전과 역방향 사전. 같은 섹터 안의 이동은 비용이 사실상 없다. 섹터 크기는 사전 조회 횟수와 불필요하게 보내는 면적을 맞바꾸는 다이얼이다.
3. **`SessionVision`이 "이미 보낸 값"을 기억한다.** 사건을 쌓지 않고 주기마다 두 집합을 비교한다. 건너뛴 주기가 있어도 다음 주기가 차이를 한 번에 담고, 병합 코드가 필요 없다. 대가로 시야 안 인원에 비례하는 비교 비용이 든다.
4. **Enter·Delta·Leave는 이 순서로 나간다.** 집합을 먼저 맞춘 뒤 값을 고친다. 한 명분은 처음 88바이트, 이후 움직이면 15바이트, 안 움직이면 0, 나갈 때 8바이트다. 한 통의 틀은 46바이트 안팎이다.
5. **이 설계는 "보냈다 = 받았다"에 기댄다.** 만드는 쪽에서 큐가 넘치거나 프레임이 크거나 Gateway가 활성으로 보지 않으면 조용히 어긋나고, 재접속·인계·입장 확정 말고는 복구하는 길이 없다. 이 저장소가 실제로 한 번 겪었고(입장 직후 Enter 유실) 고쳤으며, 만든 쪽에서의 실패는 아직 막지 못했다.
6. **밀집은 여전히 비싸다.** 500명을 한 곳에 모으면 한 주기 `Publish`가 184ms다. 상한과 분산은 없다.

**함께 읽을 문서**: [AOI 구현과 측정된 개선폭](../../docs/performance-baseline.md#aoi-measurements), [성능 기준선](../../docs/performance-baseline.md), [서버 아키텍처의 AOI 설계](../part1-start/ch03-architecture.md), [배압과 상한 큐](../part6-concurrency/ch26-actor-queue-backpressure.md), [패킷 규약](../part2-network/ch04-packets.md), [고정 틱 게임 루프](ch12-tick-loop.md), [용어집](../appendix/a-glossary.md), [production-gap](../../docs/production-gap.md).

**다음 장 연결**: 이 장에서 NPC는 "격자에 들어가는 또 하나의 엔티티"로만 다뤘다. [17장 NPC](ch17-npc.md)는 그 NPC가 어디서 어떻게 움직이고 반격하는지, 왜 NPCServer가 Field와 따로 도는지를 다룬다. 이 장의 `FieldNpc.SnapshotVersion`이 거기서 오르는 값이다. 그리고 `SessionVision.Reset()`이 맵 전이에서 어떻게 쓰이는지는 [18장](ch18-transition-leave-save.md)에서 이어 본다. 클라이언트 쪽에서 이 패킷을 받아 보정·보간하는 것은 [15장](ch15-client-prediction.md)이 다뤘다. 서버가 `LastProcessedInputSequence`를 왜 매 주기 싣는지는 거기서 이유가 나온다.

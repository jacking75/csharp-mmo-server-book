# 18장 맵 전이·채널 변경·퇴장과 저장

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 4부 "필드 안의 세계"의 마지막 장이다. 캐릭터 한 명이 Field의 월드에 서 있는 동안의 이야기(틱, 상태, 이동, 시야)는 앞 장에서 끝났다. 이 장은 그 **상태가 월드를 떠나는 세 가지 길**을 따라간다. 포털을 밟아 다른 맵으로 넘어가는 길, 같은 맵의 다른 채널로 옮기는 길, 게임을 그만두거나 서버가 죽어서 나가는 길이다. 어느 길이든 마지막에는 같은 질문이 남는다. **지금 이 캐릭터의 진짜 상태는 어디에 있고, 그것을 고칠 수 있는 서버는 누구인가.**

**먼저 알고 오면 좋은 것**: 입장 절차와 lease(10장), 세션 수명(11장), 틱 루프와 명령 큐(12장), `PlayerState`와 저장되는 값(13장), HTTP 호출과 JSON(2·3장). 모르는 말이 나오면 [용어집](../appendix/a-glossary.md)을 같이 연다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 포털 한 칸을 밟는 순간부터 새 맵에서 `MapChanged`를 받기까지, Field 둘과 Gateway와 DBWorker가 주고받는 호출과 그때마다 누가 무엇을 쥐고 있는지.
2. 전이의 각 단계에서 서버가 죽거나 응답이 사라졌을 때 캐릭터가 어디에 남고, 무엇이 저절로 되돌려지고, 무엇이 사용자 눈에 보이는 실패로 남는지.
3. 정상 퇴장·만료·정상 종료·비정상 종료가 각각 마지막 저장을 하는지, 하지 못하면 어디까지 되돌아가는지.
4. 이 저장소가 전이와 저장에서 학습용으로 단순화한 곳, 코드에서 찾은 약점, 상용이라면 더 해야 할 일.

> **이 장의 근거**: 코드를 읽어 따라간 것에 더해, 집필 중 서버를 실제로 띄워 전이·채널 변경·퇴장·종료의 로그를 받았다(18.3.9, 18.5.9, 18.8절). 코드에서만 도출했고 실행하지 못한 것은 그렇게 표시했다. 저장소의 기존 `docs/`는 베끼지 않고 링크로만 이어 두었다.

---

## 18.1 이 장에서 풀 문제

포털 위에 서면 화면이 바뀌고 마을에서 던전으로 간다. 클라이언트에게는 로딩 화면 한 번이다. 그러나 서버 안에서는 캐릭터의 **살아 있는 상태**가 한 프로세스에서 다른 프로세스로 넘어가야 한다. 마을을 맡은 Field와 던전을 맡은 Field는 서로 다른 프로세스이고 메모리를 공유하지 않는다.

이 한 걸음에서 풀어야 할 질문은 다음과 같다.

- **누가 옮기는가?** Field A는 B의 존재를 직접 알지 못하고, B도 A를 모른다. 둘 사이를 아는 쪽이 필요하다.
- **상태가 두 군데 존재하는 순간이 있는가?** A가 아직 이 캐릭터를 월드에 두고 있는데 B가 같은 캐릭터를 만들어 쓰기 시작하면, 두 곳에서 움직이고 두 번 저장한다. 아이템 복제 같은 사고의 출발점이다(9장, 10장에서 본 "한 시점에 writer는 하나").
- **상태가 어디에도 없는 순간이 있는가?** A가 캐릭터를 지웠는데 B가 만들기 전에 죽으면 진행을 잃는다.
- **중간에 실패하면 어디로 돌아가는가?** 도착지가 가득 찼거나 죽어 있으면, 사람은 원래 자리에 그대로 서 있어야 한다.
- **나갈 때는 무엇을 저장하는가?** 로그아웃, 연결 끊김, 서버 정상 종료, 서버 크래시가 모두 "나가는 것"인데, 마지막 저장을 하는 길과 못 하는 길이 갈린다.
- **같은 맵의 다른 채널로 옮기는 것은 포털과 같은 일인가?** 다르다면 어디가 다른가.

앞의 두 질문은 서로 반대편을 본다. 복제를 막으려면 "먼저 지우고 나중에 만든다", 손실을 막으려면 "먼저 만들고 나중에 지운다"가 되기 쉽다. 이 장의 중심은 **이 모순을 이 저장소가 어떻게 푸는가**이다. 답을 먼저 말하면 **정본을 DB 한 곳에 두고 쓰기 권리(writer lease)만 한 프로세스에서 다른 프로세스로 넘긴다.** 사람이 잠깐 어디에도 없는 구간은 있지만, 상태는 그동안에도 DB에 있다.

> **앞 장 요약 (10~13장)**: 입장 때 Gateway가 Field에 `join`을 요청하면 Field가 DBWorker에서 **writer lease**를 얻고(`OwnerEpoch` 증가) 캐릭터를 월드에 세운다(10장). 끊긴 연결은 60초 동안 붙잡아 두고 재개 토큰으로 이어 붙인다(11장). Field의 모든 상태 변경은 50ms 틱 루프 하나가 하고, 저장은 5초마다 틱을 막지 않고 시작한다(12장). `PlayerState`는 입장 때 DB 값으로 만들어지는 사본이고, 위치·HP·맵만 저장되며 버프·쿨다운은 메모리에만 있다(13장). 이 장은 그 객체가 월드를 떠나는 모든 길을 닫는다.

---

## 18.2 큰 그림

### 18.2.1 한눈에 보는 포털 전이

가장 흔한 전이는 마을(맵 1)의 포털을 밟아 훈련장(맵 2)으로 넘어가는 것이다. 파란 점이 지금 움직이는 호출이다. 정지해서 봐도 번호 순서대로 읽힌다. 가운데 붉은 띠는 DB의 writer lease가 비어 있고 어느 Field에도 캐릭터가 없는 구간이다.

![포털 전이 열한 단계. 출발 Field의 전이 요청, 도착 Field의 prepare, 출발 Field의 저장·반납, 도착 Field의 activate와 lease 획득, 클라이언트의 MapChanged](../images/ch18-transfer-sequence.svg)

1. 출발 Field A의 틱이 캐릭터가 포털 위에 있음을 보고 `Transferring`을 켠 뒤, 전이 요청을 Gateway로 보낸다.
2. Gateway가 도착 Field B에 `prepare`를 보낸다. B는 자리가 있으면 10초짜리 **예약**을 만든다.
3. B가 `ok`로 답한다.
4. Gateway가 A에 `commit`을 보낸다. "지금 상태를 도착지 값으로 저장하고 넘겨라"는 뜻이다.
5. A가 DBWorker에 `Save`를 보낸다. 위치와 맵은 **현재 값이 아니라 도착지 값**이다.
6. A가 DBWorker에 `Release`를 보내 writer lease를 반납한다.
7. A가 월드에서 캐릭터를 지우고 Gateway에 `ok`로 답한다.
8. Gateway가 B에 `activate`를 보낸다.
9. B가 DBWorker에서 lease를 새로 얻는다(`OwnerEpoch + 1`).
10. B가 캐릭터를 월드에 세우고 `FieldJoinResponse`로 답한다.
11. Gateway가 새 route epoch가 담긴 `MapChanged`를 클라이언트에 보낸다.

이 열한 단계를 세 묶음으로 읽으면 쉽다. 1~3은 **도착지가 받을 수 있는지 확인**하는 단계(prepare)이고 아직 아무것도 바뀌지 않았다. 4~7은 **되돌릴 수 없는 한 걸음**(commit)이다. 8~11은 도착지가 캐릭터를 **세우는** 단계(activate)다. 이름 그대로 prepare, commit, activate다. 어느 단계에서 실패하든 "아직 아무 일도 없었다"로 접을 수 있는 경계는 5단계의 저장이 성공하는 순간이다.

### 18.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **전이(transfer)** | 캐릭터를 한 Field에서 다른 Field(맵 또는 채널)로 옮기는 절차 전체. 포털과 채널 변경이 같은 절차를 탄다 | `FieldAdmissionProcessor.TransferAsync` |
| **prepare / commit / activate** | 전이의 세 단계. 도착지 예약, 출발지 저장·반납, 도착지 입장 | Field의 `/internal/field/transfer/*` 엔드포인트 |
| **cancel** | 전이를 접고 출발지의 "전이 중" 표시만 푸는 호출 | `/internal/field/transfer/cancel` |
| **TransferId** | 전이 한 번을 가리키는 32자리 16진수. 예약의 열쇠다 | `FieldTransferRequest.TransferId` |
| **Transferring** | `PlayerState`의 불리언. 켜져 있으면 이동·전투·채널 변경을 받지 않는다 | `PlayerState.cs:307` |
| **예약(reservation)** | 도착 Field가 `TransferId`로 적어 두는 10초짜리 메모. activate가 소비한다 | `_transferReservations` |
| **조정자** | 전이의 세 단계를 순서대로 부르는 쪽. 이 저장소에서는 캐릭터의 접속을 쥔 Gateway다 | `FieldAdmissionProcessor` |
| **route epoch** | 입장 또는 전이마다 Gateway가 올리는 번호. 옛 경로에서 늦게 온 패킷을 가려낸다 | `FieldAdmissionCommand.RouteEpoch` |
| **채널** | 같은 맵을 여러 Field 프로세스로 나눈 사본. 맵과 채널의 쌍이 Field 한 대를 가리킨다 | `FieldRouteTable` |
| **인스턴스 맵** | 채널을 사람이 고르지 않고 서버가 파티 단위로 배정하는 맵 | `MapCatalog.IsInstanced` |
| **OwnerEpoch** | lease를 새로 얻을 때마다 DB가 올리는 번호. 낡은 writer의 저장을 거절하는 펜싱 토큰이다 | `CharacterRuntime.OwnerEpoch` |
| **StateVersion** | 저장이 성공할 때마다 오르는 번호. 같은 writer의 저장끼리 겹치는 것을 막는다 | `CharacterRuntime.StateVersion` |
| **write-behind** | 상태를 메모리에서 먼저 바꾸고 DB에는 주기적으로 나중에 쓰는 방식 | 5초 주기 저장 |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. `OwnerEpoch`와 `StateVersion`의 차이는 [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)에서 깊이 다루고, 이 장에서는 쓰이는 자리마다 한 줄씩 설명한다.

### 18.2.3 왜 맵을 넘는 것이 어려운가

은행 송금에 빗대면 쉽다. A 계좌에서 100원을 빼고 B 계좌에 100원을 넣는다. 순서를 어떻게 잡아도 문제가 남는다.

| 순서 | 중간에 죽으면 | 게임에서는 |
| --- | --- | --- |
| B에 먼저 넣고 A에서 뺀다 | 돈이 두 곳에 있다 | 캐릭터가 두 Field에서 동시에 움직이고 아이템이 복제된다 |
| A에서 먼저 빼고 B에 넣는다 | 돈이 사라진다 | 캐릭터의 진행이 사라진다 |

은행은 이 문제를 **원장(ledger)**으로 푼다. 두 계좌의 잔액이 아니라 원장 한 곳이 정본이고, 이체는 원장의 한 줄 기록이다. 이 저장소의 방식도 같은 모양이다.

![전이 동안의 보유물 시간표. 계정 lease, 전이 중 표시, 출발 입장 항목, 출발 DB lease, 도착 예약, 도착 DB lease, 도착 입장 항목이 각각 언제 생기고 사라지는지](../images/ch18-holdings.svg)

- **정본은 DB의 `CharacterRuntime` 행이다.** Field의 `PlayerState`는 그 행에서 읽어 온 **사본**이다(13장). 사본이 사라져도 정본은 남는다.
- **쓰기 권리(writer lease)가 한 시점에 한 Field에만 있다.** 그림의 보라색 두 막대, 곧 `DB writer lease A`와 `B`는 **겹치지 않는다**. A가 반납(③)하고 나서야 B가 획득(⑤)한다. 같은 시각에 쓰는 쪽이 둘이 되는 일은 DB가 막는다.
- **그 사이에 사람이 어디에도 없는 구간(④~⑤)이 있다.** 그러나 그동안에도 상태는 ③에서 저장한 대로 DB에 있다. 이 구간에서 어느 쪽이 죽어도 **잃는 것은 없고**, 사람이 잠깐 튕길 뿐이다.

이 방식의 대가는 세 가지다.

1. **지연이 있다.** 실행해 보니 prepare 시작부터 activate 응답까지 0.3초 남짓이었다(18.3.9). 그 대부분은 DB 호출이 아니라 틱 경계를 기다리는 시간이다.
2. **도착지가 받아 주지 못하면 사람이 튕길 수 있다.** commit 뒤에는 DB가 이미 도착 맵이므로, activate가 실패하면 출발지로 돌아갈 길이 없다(18.5.4).
3. **조정자가 필요하다.** 세 단계를 순서대로 부르고 실패를 처리하는 쪽이 Gateway에 있어서, Gateway의 코드 품질이 곧 전이의 안전성이다.

`docs/production-gap.md#sharding-scope`는 이 모양을 **사가(saga)**와 같다고 적는다. 여러 서버에 걸친 작업을 하나의 큰 트랜잭션으로 묶는 대신, 작은 단계들로 나누고 단계마다 보상(되돌리는) 동작을 둔다는 뜻이다. 분산 트랜잭션(2PC)은 조정자와 복구 절차라는 새로운 장치를 요구하므로 쓰지 않았다고 문서가 이유를 밝힌다. 다만 이 사가는 **보상이 있는 단계와 없는 단계가 섞여 있다**. commit 전까지는 cancel로 되돌릴 수 있지만 commit 이후는 되돌리지 않고 앞으로만 간다. 이 점이 실패 분기(18.5)의 뼈대다.

### 18.2.4 맵 전이, 채널 변경, 재접속, 재입장

비슷해 보이는 네 가지가 서버 안에서는 서로 다른 일이다. 표로 먼저 구분해 두면 이후 코드를 읽을 때 헷갈리지 않는다.

| | 맵 전이(포털) | 채널 변경 | 재접속([11장](../part3-entry/ch11-session-lifecycle.md)) | 재입장 |
| --- | --- | --- | --- | --- |
| 시작하는 쪽 | **서버**. 틱이 포털 위의 캐릭터를 찾는다 | **클라이언트**. `ChannelChangeRequest` | 클라이언트(연결만 끊겼다 돌아옴) | 클라이언트(로그아웃 뒤 다시 로그인) |
| 도착지 | 포털에 적힌 맵·좌표 | **같은 맵**의 다른 채널, 서 있던 좌표 | 같은 Field, 같은 자리 | DB에 저장된 맵·좌표 |
| Field 프로세스 | 바뀔 수 있다(같은 프로세스가 두 맵을 서빙하기도 한다) | **항상 다른 프로세스** | 그대로 | 다시 정해진다 |
| `PlayerState` | **새로 만든다** | **새로 만든다** | 그대로(세션 ID만 교체) | 새로 만든다 |
| writer lease | 반납하고 새 epoch로 획득 | 반납하고 새 epoch로 획득 | 그대로 | 반납하고 새 epoch로 획득 |
| `AdmissionId` | **그대로** | **그대로** | 그대로 | 새로 발급 |
| 클라이언트 연결 | 그대로 | 그대로 | **새로 맺는다** | 새로 맺는다 |
| 저장 | commit에서 도착지 값으로 | commit에서 같은 값으로 | 없음 | 퇴장 때 마지막 저장 |
| 잃는 것 | 버프·쿨다운 | 버프·쿨다운 | 시야 기억 | 버프·쿨다운 |

`PlayerState`를 새로 만드는지가 갈림길이다. 전이는 객체를 새로 만들기 때문에 **버프와 쿨다운이 사라진다**. 13장이 코드 구조와 단위 실험으로 보인 사실이다. 채널 변경이 포털과 같은 절차를 타는 이유는 한 줄이다. 다른 프로세스로 옮겨 가는 것은 맵을 넘는 것과 똑같기 때문이다. 다른 점은 도착지 맵이 지금 맵과 같다는 것, 좌표가 포털이 정한 값이 아니라 **서 있던 자리 그대로**라는 것, 시작을 클라이언트가 한다는 것이다.

```mermaid
flowchart TD
  A["틱: 포털 위에 서 있다<br/>FieldRuntime.RunTick"] --> C["전이 요청 큐<br/>_transferRequests"]
  B["ChannelChangeRequest 수신<br/>FieldRuntime.ChangeChannelAsync"] --> C
  C --> D["Field 링크가 Gateway로 전달<br/>FieldTransferRequest"]
  D --> E["Gateway.TransferAsync<br/>prepare, commit, activate"]
  E -->|"성공"| F["MapChanged 전송<br/>_active 경로 교체"]
  E -->|"prepare·commit 실패"| G["cancel<br/>Transferring 해제"]
```

두 갈래의 입구가 하나의 큐로 합쳐진다. 이후 코드는 둘을 구분하지 않고, 구분은 요청 안의 값(`TargetMapId`와 `TargetChannelId`) 하나뿐이다.

---

## 18.3 코드 따라가기: 전이

### 18.3.1 시작은 둘이다: 포털과 채널 변경 요청

**포털**은 서버가 시작한다. 12장에서 본 틱의 여섯 번째 일이다.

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

- **1329행** 이미 전이 중이거나 죽었거나 포털 위가 아니면 건너뛴다. `TryGetPortal`은 캐릭터의 좌표가 포털 사각형 안에 있는지 본다. 포털의 도착 맵과 도착 좌표(`TargetMapId`, `TargetX`, `TargetY`)는 맵 자료에 적혀 있고 클라이언트는 이 값을 정할 수 없다.
- **1331행** 요청 큐(상한 256)가 가득 차면 전이를 **시작하지 않는다**. 순서가 중요하다. 플래그를 켠 뒤에 요청을 버리면 캐릭터가 영영 "전이 중"에 갇힌다.
- **1332행** `BeginTransfer()`가 `Transferring`을 켠다. 이미 켜져 있으면 `false`라 같은 틱에 두 번 시작하지 않는다.
- **1333행** `TransferId`를 새로 만들고, 요청에 **현재** `RouteEpoch`와 현재 `SessionId`, `AdmissionId`를 싣는다. 이 값들은 뒤에서 Gateway와 출발 Field가 "그 사람이 아직 그 자리에 있는가"를 확인하는 근거가 된다.

`Transferring`이 켜지면 이 캐릭터의 입력은 받아들여지지 않는다(`PlayerState.SetInput`이 첫 줄에서 거른다, 13장). 이동도 전투도 멈춘 채 서 있는 시간이 전이 한 번의 길이만큼 이어진다. 18.3.9에서 재 보니 0.3초대였다.

**채널 변경**은 클라이언트가 시작한다. 요청이 Gateway를 지나 Field에 도착하면 `ChangeChannelAsync`가 "옮길 수 있는 상태인가"를 본다.

```csharp
    private Task ChangeChannelAsync(PlayerState player, int targetChannelId, CancellationToken token)
        => OnLoopAsync(() =>
        {
            var result = ChannelChangeResult.None;
            if (MapCatalog.IsInstanced(player.MapId)) result = ChannelChangeResult.NotAllowedHere;
            else if (targetChannelId <= 0 || targetChannelId == _options.ChannelId) result = ChannelChangeResult.InvalidRequest;
            else if (player.Dead || player.Transferring) result = ChannelChangeResult.Busy;
            else if (_transferRequests.Count >= MaxPendingTransferRequests) { ReportRejected("transfer request"); result = ChannelChangeResult.Failed; }
            else if (!player.BeginTransfer()) result = ChannelChangeResult.Busy;

            if (result != ChannelChangeResult.None)
            {
                QueuePublic(player, new ChannelChangeResponse { Result = (short)result, ChannelId = _options.ChannelId }, PacketId.ChannelChangeResponse);
                return 0;
            }

            _transferRequests.Enqueue((new FieldTransferRequest
            {
                TransferId = Guid.NewGuid().ToString("N"), SessionId = player.Admission.SessionId, AdmissionId = player.Admission.AdmissionId,
                RouteEpoch = player.RouteEpoch, SourceMapId = player.MapId, TargetMapId = player.MapId,
                TargetX = player.X, TargetY = player.Y, TargetChannelId = targetChannelId,
            }, _time.GetTimestamp()));
            return 0;
        }, token);
```
*`FieldServer/World/FieldRuntime.cs:224-247`*

- **228행** 인스턴스 맵이면 `NotAllowedHere`. 인스턴스 맵의 채널은 서버가 파티 단위로 배정하므로 사람이 고르지 못한다.
- **229행** 번호가 0 이하이거나 지금 채널과 같으면 `InvalidRequest`.
- **230행** 죽었거나 이미 전이 중이면 `Busy`.
- **231~232행** 큐가 가득 찼거나 `BeginTransfer()`가 실패하면 `Failed`·`Busy`.
- **234~238행** 하나라도 걸리면 `ChannelChangeResponse`를 클라이언트에 보내려 한다(`QueuePublic`). 이 응답이 실제로 닿는지는 18.5.9에서 따로 본다.
- **240~245행** 통과하면 같은 모양의 `FieldTransferRequest`를 큐에 넣는다. 포털과 다른 곳이 두 군데다. `TargetMapId`가 **지금 맵**이고, 좌표가 `player.X`, `player.Y`, 곧 **서 있던 자리 그대로**다. 그리고 `TargetChannelId`에 사람이 고른 번호가 들어간다. 포털은 이 값이 0이다.

이 메서드의 주석(215~222행)이 이유를 밝힌다. 이 요청이 Field까지 오는 이유는 **지금 서 있는 좌표를 아는 것이 월드를 들고 있는 이 프로세스뿐**이기 때문이다. Gateway가 시작했다면 스폰 지점으로 되돌리는 수밖에 없다. 그리고 "어느 채널이 떠 있는지"는 여기서 보지 않는다. 등록소를 읽는 것은 Gateway의 몫이고, 없는 채널은 Gateway가 거절한다.

### 18.3.2 Field에서 Gateway로: 전이 요청이 가는 길

Field는 Gateway를 HTTP로 부르지 않는다. 10장에서 본 Gateway와 Field 사이의 **TCP 링크**가 이미 있고, Field는 틱 주기(50ms)마다 그 링크로 내보낼 것을 모아서 보낸다.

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

송신 루프 전체가 `try`/`catch`로 감싸여 있다는 점을 눈여겨보자. 이 장을 처음 쓸 때의 코드에는 이 `catch`가 없었다. `SendAsync`가 예외를 던지면 이 작업만 조용히 끝나고, 전이 요청도 시야 패킷도 더는 나가지 않는데 수신 쪽은 Gateway의 핑에 계속 답하는 **침묵하는 링크**가 생길 수 있었다(전이 요청이 큐에 쌓이다 버려지고 사람은 포털 앞에서 얼어붙는다). 저장소에서 이것을 고쳤다. 취소가 아닌 예외는 경고 로그를 남기고 `linkCancellation.Cancel()`로 링크를 닫으며, 수신 루프(`ReceiveInputsAsync`)가 같은 토큰으로 돌기 때문에 함께 멈춘다. Gateway는 링크가 끊긴 것을 보고 다시 연결한다.

`TakeOutboundAsync`는 `OnLoopAsync`를 한 번 거쳐 게임 루프 스레드에서 두 큐를 비운다. 전이 요청 큐를 비우는 곳은 `TakeTransfers`다.

```csharp
    private FieldTransferRequest[] TakeTransfers(string gatewayInstanceId)
    {
        var now = _time.GetTimestamp();
        var result = new List<FieldTransferRequest>();
        var deferred = new List<(FieldTransferRequest Request, long EnqueuedAt)>();
        var dropped = 0;
        while (_transferRequests.TryDequeue(out var queued))
        {
            if (queued.Request.SessionId.Length > 0 && _world.TryGet(queued.Request.AdmissionId, out var player) && player.Admission.GatewayInstanceId == gatewayInstanceId) result.Add(queued.Request);
            else if (_time.GetElapsedTime(queued.EnqueuedAt, now) <= DeferredItemLifetime) deferred.Add(queued);
            else dropped++;
        }
        foreach (var queued in deferred) _transferRequests.Enqueue(queued);
        ReportDropped("transfer request", dropped);
        return result.ToArray();
    }
```
*`FieldServer/World/FieldRuntime.cs:1015-1030`*

- **1023행** 요청은 **그 캐릭터의 주인 Gateway가 가져간다**(`player.Admission.GatewayInstanceId == gatewayInstanceId`). Gateway가 여러 대일 때 엉뚱한 Gateway가 남의 전이를 조정하지 않게 하는 확인이다.
- **1024행** 주인 Gateway의 링크가 아직 없으면(예: 링크가 막 끊겼다 다시 붙는 중) 5초(`DeferredItemLifetimeMs`)까지는 큐에 되돌려 놓고 기다린다.
- **1025행** 5초가 지나도 아무도 가져가지 않으면 **버린다**(`ReportDropped`로 개수만 센다). 그런데 버려진 요청이 켜 둔 `Transferring`은 아무도 끄지 않는다. 주인 Gateway가 영구히 사라진 경우라면 캐릭터는 곧 갱신이 끊겨 15초 뒤 만료 정리로 회수되므로(18.4.6) 문제가 없다. 그러나 이 점은 "큐에 넣은 쪽이 플래그를 켠다"는 규칙의 약한 고리이고 18.7절에 정리한다.

Gateway는 링크의 수신 루프에서 이 패킷을 받는다.

```csharp
            if (packetId == (ushort)InternalFieldPacketId.FieldTransferRequest)
            {
                var transfer = MemoryPackSerializer.Deserialize<FieldTransferRequest>(link.Receive.Frame.Span);
                if (transfer is not null)
                    _admissions.TransferAsync(transfer, CancellationToken.None).Observe(_logger, "field transfer request handling");
                continue;
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:209-214`*

수신 루프는 `TransferAsync`를 **기다리지 않고** `Task`로 띄운 뒤 다음 프레임을 읽으러 간다. 전이는 HTTP 세 번이라 수백 ms가 걸리는데, 그동안 같은 링크의 다른 패킷(시야, 이동 입력 전달)이 멈추면 안 되기 때문이다. 대신 이 `Task`의 예외는 `Observe`가 로그로만 남긴다. 이 한 줄이 18.5.9의 실험 결과와 이어진다.

### 18.3.3 Gateway의 조정자: `TransferAsync`

Gateway의 `TransferAsync`는 두 메서드가 겹쳐 있다. 바깥 메서드는 "이 전이를 지금 시작해도 되는가"를 가리고, 안쪽 메서드가 세 단계를 부른다. 바깥 쪽부터 보자.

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

- **565~567행** 여섯 가지를 한꺼번에 확인한다. `TransferId`가 32자리 16진수 모양인지, 이 세션이 `_active`(입장을 마친 세션 집합, 10장)에 있는지, 그 입장의 `AdmissionId`와 같은지, **`RouteEpoch`가 현재 경로의 것과 같은지**, 지금 맵이 요청의 출발 맵과 같은지, 출발 맵·채널의 Field 주소를 아는지. 하나라도 틀리면 **조용히 돌아간다**. 늦게 도착한 옛 요청(이미 한 번 전이한 뒤에 도착한 요청)이 새 전이를 망치지 못하게 하는 장치다. 요청에 `RouteEpoch`를 싣는 이유가 여기서 보인다.
- **568행** `_transferring.TryAdd`는 **세션 하나당 전이는 동시에 하나**임을 보장한다. 이 사전은 `ConcurrentDictionary`이고 원자적이다. 같은 세션에 요청이 두 개 도착해도 하나만 통과한다.
- **569~570행** `try`/`finally`로 사전에서 반드시 뺀다. 안쪽 메서드가 예외를 던져도 세션이 "전이 중"으로 남지 않는다. 이 `_transferring`은 저장소의 최근 커밋(`b0c0135`)에서 생긴 장치이고, 18.5.8에서 왜 필요했는지 설명한다.

안쪽 메서드의 첫 부분은 **도착지를 정한다**.

```csharp
        // 사람이 채널을 골랐으면 그 번호를 그대로 쓴다. 그러지 않았으면 맵 종류가 정한다 —
        // 보통 맵은 지금 채널을 그대로 따라가고, 인스턴스 맵은 파티 단위로 빈 자리를 배정받는다.
        var chosenChannel = request.TargetChannelId > 0;
        var targetChannelId = chosenChannel ? request.TargetChannelId : ResolveChannel(request.TargetMapId, current.User);
        if (targetChannelId == 0 || !_routes.TryGet(request.TargetMapId, targetChannelId, out var target))
        {
            // 사람이 고른 채널이 없으면 그 사실을 알려야 한다. 포털은 알릴 상대가 없어 조용히 접는다.
            if (chosenChannel) ReplyChannelChange(request.SessionId, ChannelChangeResult.ChannelNotFound, current.User.ChannelId, request.SourceMapId, current);
            return;
        }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:575-584`*

- **577행** `TargetChannelId > 0`이면 사람이 채널을 골랐다는 뜻이다(`chosenChannel`).
- **578행** 고르지 않았다면 맵 종류가 정한다. `ResolveChannel`은 보통 맵이면 **지금 채널을 그대로 이어서** 돌려주고, 인스턴스 맵이면 Redis의 `InstanceStore`에서 파티 단위로 빈 자리를 배정받는다(0이면 자리가 없다).
- **579~584행** 채널이 0이거나 그 `(맵, 채널)`을 맡은 Field의 주소를 모르면 전이를 시작조차 하지 않는다. 사람이 채널을 골랐으면 `ChannelNotFound`를 알린다. 포털은 "알릴 상대가 없어 조용히 접는다"고 주석이 말한다. **여기에는 `cancel` 호출이 없다.** 출발 Field에 켜 둔 `Transferring`은 풀리지 않는다. 이 한 줄이 18.5.9의 실험으로 확인한 약점이다.

다음은 세 단계에서 쓸 요청 두 개를 만드는 줄이다.

```csharp
        // prepare/commit/activate 3회 호출을 하나의 요청으로 묶는다.
        using var activity = GatewayTracing.Source.StartActivity("field transfer", ActivityKind.Server);
        var transfer = new FieldTransferCommitRequest
        {
            TransferId = request.TransferId, GatewayInstanceId = _gatewayInstanceId, SessionId = request.SessionId, AdmissionId = request.AdmissionId,
            RouteEpoch = Interlocked.Increment(ref _routeEpoch), TargetMapId = request.TargetMapId, TargetX = request.TargetX, TargetY = request.TargetY,
            AccountId = current.User.AccountId, CharacterId = current.User.CharacterId, NickName = current.User.NickName, WorldId = current.User.WorldId, ChannelId = targetChannelId,
        };
        var sourceTransfer = new FieldTransferCommitRequest { TransferId = transfer.TransferId, GatewayInstanceId = transfer.GatewayInstanceId, SessionId = transfer.SessionId, AdmissionId = transfer.AdmissionId, RouteEpoch = current.RouteEpoch, TargetMapId = transfer.TargetMapId, TargetX = transfer.TargetX, TargetY = transfer.TargetY };
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:586-594`*

- **587행** 세 번의 HTTP 호출을 하나의 추적(trace)으로 묶는다. 18.3.9의 로그에서 세 호출과 DBWorker 호출이 같은 추적 ID로 이어져 있는 이유다.
- **588~593행** `transfer`는 **도착지용**이다. 계정, 캐릭터, 닉네임, 월드, 도착 채널, 도착 맵·좌표가 들어 있다. 클라이언트가 보낸 값은 하나도 없고 모두 Gateway가 이미 아는 값이다.
- **591행** `RouteEpoch = Interlocked.Increment(ref _routeEpoch)`. 이 전이가 성공하면 이 사람의 새 route epoch가 된다. 입장 때 쓰는 카운터와 **같은 카운터**라 Gateway 안에서 항상 단조 증가한다.
- **594행** `sourceTransfer`는 **출발지용**이다. 같은 `TransferId`지만 `RouteEpoch`는 **현재 경로의 것**(`current.RouteEpoch`)이다. 출발 Field는 자기가 아는 번호로 그 사람을 찾기 때문이다. 두 요청의 epoch가 다른 것은 실수가 아니라 "옛 경로에서 새 경로로"를 표현하는 것이다.

### 18.3.4 1단계 prepare: 받을 수 있는가

```csharp
        if (!await PostOkAsync(new Uri(new Uri(target.HttpBaseUrl), "internal/field/transfer/prepare"), new FieldTransferPrepareRequest { TransferId = request.TransferId, WorldId = current.User.WorldId, TargetMapId = request.TargetMapId, TargetChannelId = targetChannelId }, token))
        {
            await PostOkAsync(new Uri(new Uri(source.HttpBaseUrl), "internal/field/transfer/cancel"), sourceTransfer, token);
            if (chosenChannel) ReplyChannelChange(request.SessionId, ChannelChangeResult.Failed, current.User.ChannelId, request.SourceMapId, current);
            return;
        }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:595-600`*

도착 Field의 `prepare`를 부른다. 응답이 `false`(HTTP 실패 상태)면 **출발 Field에 `cancel`**을 보내 `Transferring`을 풀고, 채널 변경이었다면 클라이언트에 `Failed`를 알린 뒤 끝낸다. 다만 이 분기는 **응답이 실패 상태일 때**만 탄다. `PostOkAsync`는 예외를 잡지 않으므로, 도착 Field가 죽어 있거나 응답이 시간 초과(`FieldAdmissionTimeoutSeconds`, 기본 3초)되어 **예외**가 나면 이 분기를 지나치고 cancel도 없다(18.5.9). 도착 Field에서 일어나는 일은 이렇다.

```csharp
    public Task<bool> PrepareTransferAsync(FieldTransferPrepareRequest request, CancellationToken token)
        => OnLoopAsync(() =>
        {
            // 종료 중이면 전이도 받지 않는다. 받아 두고 곧 저장·반납해 버리면 이동한 쪽이 튕긴다.
            if (_drain.IsDraining) return false;
            // 채널까지 본다. 인스턴스 맵은 Gateway 가 자리를 골라 주는데, 그 자리가 이 Field 가 아니면
            // 예약만 쌓이고 입장은 거절된다 — 예약 단계에서 막는 편이 원인을 훨씬 빨리 드러낸다.
            if (request.WorldId != _options.WorldId || !_options.ServedMapIds.Contains(request.TargetMapId)
                || (request.TargetChannelId != 0 && request.TargetChannelId != _options.ChannelId)
                || !Guid.TryParseExact(request.TransferId, "N", out _)) return false;
            if (_world.Players.Count >= _options.MaxCharacters) return false;
            _transferReservations[request.TransferId] = _time.GetUtcNow().AddSeconds(10);
            return true;
        }, token);
```
*`FieldServer/World/FieldRuntime.cs:1064-1077`*

- **1068행** 종료 중인 Field는 새 전이를 받지 않는다. 주석이 이유를 말한다. 받아 두고 곧 저장·반납해 버리면 이동한 쪽이 튕긴다.
- **1071~1073행** 월드가 맞는지, 이 Field가 그 맵을 **서빙하는지**(`ServedMapIds`), 도착 채널이 이 Field의 채널과 같은지(0이면 상관없다), `TransferId`가 올바른 모양인지 본다. 채널까지 보는 것은 인스턴스 맵 때문이다. 자리를 Gateway가 골라 주는데 그 자리가 이 Field가 아니면, 예약만 쌓이고 입장은 거절된다. 예약 단계에서 막는 편이 원인이 훨씬 빨리 드러난다고 주석이 적었다.
- **1074행** 정원을 본다(`MaxCharacters`, 기본 200). 다만 **현재 월드에 있는 사람 수**만 센다. 이미 prepare를 받아 예약만 해 둔 사람은 세지 않는다. 같은 순간에 여러 전이가 몰리면 정원을 넘겨 예약될 수 있고, 그 사람들은 3단계에서 `Full`을 받는다(18.7절).
- **1075행** 예약은 `TransferId`를 열쇠로 한 사전의 한 칸이고 **10초 뒤에 만료**된다. 이 사전은 일반 `Dictionary`다. 잠금이 없는 이유는 이 람다가 `OnLoopAsync` 안, 곧 게임 루프 스레드에서만 실행되기 때문이다(12장).

같은 `TransferId`로 prepare를 두 번 보내면 예약이 덮어써질 뿐이다. **prepare는 멱등하다**. 쓰이지 않은 예약은 아무도 회수하지 않으므로 정리 주기가 함께 치운다.

```csharp
    // 쓰이지 않은 예약은 아무도 회수하지 않으므로 정리 주기에 함께 지운다.
    private void RemoveExpiredReservations()
    {
        var now = _time.GetUtcNow();
        foreach (var transferId in _transferReservations.Where(reservation => reservation.Value < now).Select(reservation => reservation.Key).ToArray())
            _transferReservations.Remove(transferId);
    }
```
*`FieldServer/World/FieldRuntime.cs:1079-1085`*

이 함수는 `CleanExpiredAsync` 안에서 불리고, 그 메서드는 `AdmissionCleanupService`가 `CleanupIntervalSeconds`(기본 1초)마다 부른다(18.4.6). 따라서 예약이 만료된 뒤 최대 1초 안에 사라진다.

### 18.3.5 2단계 commit: 되돌릴 수 없는 한 걸음

```csharp
        if (!await PostOkAsync(new Uri(new Uri(source.HttpBaseUrl), "internal/field/transfer/commit"), sourceTransfer, token))
        {
            // 원래 Field 가 아직 이 사람을 "전이 중"으로 붙잡고 있을 수 있다. 풀어 주지 않으면 재접속 전까지 움직이지 못한다.
            // 이미 저장·퇴장까지 끝난 뒤 응답만 잃은 경우라면 취소는 대상이 없어 아무 일도 하지 않는다.
            if (chosenChannel) ReplyChannelChange(request.SessionId, ChannelChangeResult.Failed, current.User.ChannelId, request.SourceMapId, current);
            else await PostOkAsync(new Uri(new Uri(source.HttpBaseUrl), "internal/field/transfer/cancel"), sourceTransfer, token);
            return;
        }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:601-608`*

prepare가 성공하면 **출발** Field에 `commit`을 보낸다(`sourceTransfer`). 실패했을 때의 분기를 주석이 설명한다. 원래 Field가 아직 "전이 중"으로 붙잡고 있을 수 있으니 풀어 주어야 하고, 이미 저장·퇴장까지 끝난 뒤 응답만 잃은 경우라면 취소는 대상이 없어 아무 일도 하지 않는다. 출발 Field의 `CommitTransferAsync`는 이 전이의 핵심이다. 길어서 네 토막으로 읽는다.

```csharp
    public async Task<bool> CommitTransferAsync(FieldTransferCommitRequest transfer, CancellationToken token)
    {
        var (player, inFlight) = await OnLoopAsync(() =>
        {
            var value = _world.TryGet(transfer.AdmissionId, out var found) && found.Admission.GatewayInstanceId == transfer.GatewayInstanceId
                && found.Admission.SessionId == transfer.SessionId && found.RouteEpoch == transfer.RouteEpoch && found.Transferring ? found : null;
            _savesInFlight.Remove(transfer.AdmissionId, out var saving);
            return (value, saving);
        }, token);
        if (player is null) return false;
```
*`FieldServer/World/FieldRuntime.cs:1093-1102`*

- **1095~1101행** 한 번의 루프 왕복으로 두 가지를 한다. 이 요청이 가리키는 `PlayerState`를 **다섯 조건이 모두 맞을 때만** 꺼낸다. 입장 주소(`AdmissionId`)로 찾고, 주인 Gateway가 같고, 세션이 같고, route epoch가 같고, **`Transferring`이 켜져 있다**. `Transferring`을 요구하는 것은 "prepare까지 마치고 전이를 시작한 사람만 commit할 수 있다"는 뜻이다. 그리고 진행 중인 주기 저장을 `_savesInFlight`에서 꺼낸다(13장).
- **1102행** 못 찾으면 `false`다. 이미 commit이 한 번 끝나 월드에서 빠진 뒤의 두 번째 commit이 여기에 해당한다. 그래서 **commit은 멱등하지 않다**. 두 번째 호출은 성공이 아니라 `false`를 받는다(18.5.7).

```csharp
        // 목적지가 막혀 있으면 전이를 접고 원래 자리로 돌려 놓는다. 그대로 두면 "전이 중"에 갇혀 이동도 전투도 못 한다.
        if (!MapCatalog.IsWalkable(transfer.TargetMapId, transfer.TargetX, transfer.TargetY))
        {
            await OnLoopAsync(() => { player.CancelTransfer(); return 0; }, token);
            return false;
        }
```
*`FieldServer/World/FieldRuntime.cs:1103-1108`*

저장하기 **전에** 도착 좌표가 걸을 수 있는 칸인지 확인한다. 막혀 있으면 `CancelTransfer()`로 플래그를 풀고 `false`를 돌려준다. DB에 쓰기 전에 거르는 이유는 단순하다. 걸을 수 없는 칸을 저장해 버리면 도착 Field의 입장이 거절되고, 그때는 되돌릴 길이 없다. **되돌릴 수 있을 때 검사한다.**

```csharp
        if (inFlight is not null) { try { await inFlight; } catch (OperationCanceledException) { } }
        var save = await OnLoopAsync(() => player.CreateSave(transfer.TargetMapId, transfer.TargetX, transfer.TargetY), token);
        var saved = await _dbWorker.SaveAsync(save, DbLane.Admission, token);
        if (saved.Result != 0 || saved.Data is null) { await OnLoopAsync(() => { player.CancelTransfer(); return 0; }, token); return false; }
```
*`FieldServer/World/FieldRuntime.cs:1109-1112`*

- **1109행** 진행 중인 주기 저장이 있으면 끝나기를 기다린다. 그 저장이 `StateVersion`을 올릴 것이므로, 이 저장은 **그 다음 버전**으로 만들어야 하기 때문이다.
- **1110행** 저장본을 루프에서 만든다. `CreateSave(mapId, x, y)`에 **도착지의 맵과 좌표**를 넣는다. 현재 위치가 아니다. 저장되는 시점의 `Hp`, `DeadAtUnixMs`, `StateVersion`, `OwnerEpoch`는 `PlayerState`의 현재 값이다.
- **1111행** 저장은 `DbLane.Admission` 레인으로 보낸다. 주기 저장이 쓰는 `Save` 레인(13장)이 밀려 있어도 전이가 그 뒤에 줄을 서지 않게 한다.
- **1112행** 저장이 실패하면(`Result != 0`) `CancelTransfer()`로 플래그를 풀고 `false`다. **이 줄이 commit의 경계다.** 여기까지의 모든 실패는 "아무 일도 없었다"로 접힌다. DB는 그대로이고 캐릭터는 원래 자리에 있다.

```csharp
        await _dbWorker.ReleaseAsync(save, token);
        await OnLoopAsync(() => { _registry.Leave(transfer.GatewayInstanceId, transfer.AdmissionId); return 0; }, token);
        return true;
    }
```
*`FieldServer/World/FieldRuntime.cs:1113-1116`*

- **1113행** `ReleaseAsync`로 writer lease를 반납한다. **반환값을 보지 않는다.** 반납이 실패해도 다음 줄로 간다. 실패했다면 DB의 lease는 시한(기본 20초)까지 남고, 도착 Field의 `Acquire`가 `Busy`를 받아 3단계가 실패한다(18.5.4, 18.7절).
- **1114행** 루프에서 등록소의 `Leave`를 부른다. 앞서 13장에서 본 `RemoveUnsafe`가 입장 항목, 계정 색인, 캐릭터 색인, 월드와 격자를 한꺼번에 지운다. 이 순간이 그림의 ④다. `PlayerState`가 이 프로세스에서 사라지고, 버프·쿨다운·시야 기억·입력 순번도 함께 사라진다.
- **1115행** `true`를 돌려준다. HTTP 응답이 200이다.

정상 경로의 루프 왕복은 세 번이다(1095, 1110, 1114행). 각 왕복은 명령 큐에 들어가 **다음 틱 경계에서 처리**되므로 평균 25ms, 최대 50ms를 기다린다(12장). 18.3.9의 로그에서 commit이 DB 호출 합 8ms인데 118~124ms 걸린 까닭이다.

### 18.3.6 3단계 activate: 도착지가 세운다

```csharp
        var activated = await PostAsync<FieldJoinResponse>(new Uri(new Uri(target.HttpBaseUrl), "internal/field/transfer/activate"), transfer, token);
        if (activated is not { Result: 0 } || activated.MapId != request.TargetMapId) { _active.TryRemove(request.SessionId, out _); _connections.Close(request.SessionId); return; }
        var moved = current with { User = current.User with { MapId = request.TargetMapId, ChannelId = targetChannelId }, RouteEpoch = transfer.RouteEpoch };
        if (!_active.TryUpdate(request.SessionId, moved, current)) return;
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:609-612`*

commit이 성공하면 **도착** Field에 `activate`를 부른다. 응답이 올바른 `FieldJoinResponse`가 아니거나(`Result != 0`) 도착 맵이 요청과 다르면 `_active`에서 세션을 빼고 **연결을 닫는다**. 이 줄에는 "되돌린다"가 없다. commit을 지난 뒤에는 출발지로 돌아갈 곳이 없기 때문이다. 이 분기의 결과는 18.5.4에서 자세히 본다. 도착 Field의 엔드포인트는 `FieldTransferCommitRequest`를 `FieldJoinRequest`로 바꿔 입장 코드에 넘긴다.

```csharp
    app.MapPost("/internal/field/transfer/activate", async (HttpRequest request, FieldTransferCommitRequest transfer, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request) || !IsGuid(transfer.TransferId) || !IsGuid(transfer.GatewayInstanceId) || !IsGuid(transfer.AdmissionId)) return Results.Unauthorized();
        var join = new FieldJoinRequest { GatewayInstanceId = transfer.GatewayInstanceId, SessionId = transfer.SessionId, AdmissionId = transfer.AdmissionId, AccountId = transfer.AccountId, CharacterId = transfer.CharacterId, NickName = transfer.NickName, WorldId = transfer.WorldId, ChannelId = transfer.ChannelId, MapId = transfer.TargetMapId, AccountAdmissionId = transfer.AdmissionId, RouteEpoch = transfer.RouteEpoch };
        return Results.Ok(await runtime.ActivateTransferAsync(transfer, join, token));
    });
```
*`FieldServer/Program.cs:202-207`*

- **202행** 변환이 핵심이다. `AdmissionId = transfer.AdmissionId`, `AccountAdmissionId = transfer.AdmissionId`. **입장 번호가 전이 전과 같다.** 입장 번호는 writer lease의 주인 이름(`field:{AdmissionId}`, `PlayerState.OwnerIdOf`)의 재료이므로, 전이 앞뒤의 lease가 **같은 주인 이름에 다른 epoch**를 갖게 된다. 이름으로 구분하지 않고 epoch로 구분하는 것이 펜싱의 요점이다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)).
- **202행** `MapId = transfer.TargetMapId`, `RouteEpoch = transfer.RouteEpoch`. 새 epoch가 도착 Field의 `PlayerState.RouteEpoch`가 된다.

그다음이 도착 Field의 `ActivateTransferAsync`다.

```csharp
    public async Task<FieldJoinResponse> ActivateTransferAsync(FieldTransferCommitRequest transfer, FieldJoinRequest join, CancellationToken token)
    {
        var prepared = await OnLoopAsync(() => _transferReservations.Remove(transfer.TransferId, out var expiry) && expiry >= _time.GetUtcNow(), token);
        return !prepared ? new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest } : await JoinAsync(join, token);
    }
```
*`FieldServer/World/FieldRuntime.cs:1087-1091`*

예약을 `Remove`로 꺼내면서 **만료 시각을 본다**(`expiry >= now`). 꺼내는 것과 지우는 것이 한 번이므로 예약은 **한 번만 쓸 수 있다**. 예약이 없거나 만료됐으면 `InvalidRequest`다. 클라이언트가 보낸 입장 요청이 아니라 Gateway가 보낸 `TransferId`를 예약 열쇠로 쓰므로, 예약을 거치지 않고 도착 Field에 바로 입장하는 길은 이 엔드포인트로는 없다. 예약이 확인되면 평범한 입장(`JoinAsync`)이다. 10장에서 본 코드이고, 전이에서는 이렇게 읽힌다.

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
```
*`FieldServer/World/FieldRuntime.cs:84-99`*

- **87~88행** 종료 중인 Field는 `Full`로 답한다. prepare가 이미 걸렀지만 prepare와 activate 사이에 종료가 시작될 수 있다.
- **89~90행** 같은 요청이 이미 처리됐으면 그 결과를 그대로 돌려준다. 입장은 이 수준에서 **멱등**하다(`TryGetJoin`).
- **91~93행** writer lease를 얻는다. 출발 Field가 반납했으므로 DB의 `OwnerId`는 `NULL`이고, 획득이 성공하며 `OwnerEpoch`가 오른다. 반납이 실패했다면 여기서 `Busy`가 되어 `InvalidRequest`로 돌아온다.
- **94~99행** 등록소가 거절하면(`WorldOrChannelMismatch`, `AlreadyAdmitted`, `Full`, `InvalidRequest`) lease를 반납하고 답한다. 등록소의 검사 중 이 장에 중요한 것은 `runtime.MapId != request.MapId`다. **commit이 저장한 맵과 Gateway가 요청한 도착 맵이 같아야 한다.** 둘이 어긋나면 입장은 거절된다. DB가 정본이라는 말이 코드에서 보이는 자리다.

입장에 성공하면 응답에 도착 맵과 스폰 좌표(방금 commit이 저장한 값)가 담겨 Gateway로 간다.

### 18.3.7 마무리: 경로를 바꾸고 알린다

```csharp
        var moved = current with { User = current.User with { MapId = request.TargetMapId, ChannelId = targetChannelId }, RouteEpoch = transfer.RouteEpoch };
        if (!_active.TryUpdate(request.SessionId, moved, current)) return;
        // 떠나온 맵이 인스턴스였으면 그 자리에서 빠진 것이다. 목적지 자리는 ResolveChannel 이 이미 잡았다.
        ReleaseInstanceSlot(current.User, request.SourceMapId, current.User.ChannelId);
        // 채널을 고른 쪽에는 결과를 먼저 알린다. 그다음 오는 MapChanged 가 실제 도착지다.
        if (chosenChannel) ReplyChannelChange(request.SessionId, ChannelChangeResult.None, targetChannelId, request.TargetMapId, moved);
        var changed = MemoryPack.MemoryPackSerializer.Serialize(new MapChanged { MapId = activated.MapId, MapDataVersion = SharedWorld.MapCatalog.MapDataVersion, RouteEpoch = transfer.RouteEpoch, SpawnX = activated.SpawnX, SpawnY = activated.SpawnY, ChannelId = targetChannelId });
        PacketHeader.Write(changed, PacketId.MapChanged);
        _connections.Send(request.SessionId, changed);
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:611-619`*

- **611행** 새 `FieldAdmissionCommand`를 만든다. 사용자 정보의 맵·채널과 `RouteEpoch`가 새 값이다. `with` 식이라 나머지(세션, 입장 번호, 재개 토큰)는 그대로다.
- **612행** `_active.TryUpdate(세션, moved, current)`는 **현재 값이 아직 `current`일 때만** 바꾼다. 그 사이 세션이 끊겨 `_active`에서 빠졌다면 `false`이고, 그냥 돌아간다. 이 한 줄이 "전이 중 세션이 끝났을 때"의 경로이며 18.5.8에서 다시 본다.
- **614행** 떠나온 맵이 인스턴스였다면 그 자리에서 빠진 것이므로 Redis의 인스턴스 자리를 반납한다(마지막 한 명이 나갈 때 풀린다).
- **616~619행** 채널을 고른 쪽에는 결과(`None`)를 먼저 알리고, 그다음 `MapChanged`를 보낸다. `MapChanged`에는 도착 맵, 맵 자료 버전, **새 route epoch**, 스폰 좌표, 채널이 들어 있다.

route epoch의 쓰임새는 Field에서 오는 패킷을 걸러내는 줄에서 보인다.

```csharp
            if (!_admissions.TryGetDeliveryRoute(forwarded.SessionId, forwarded.AdmissionId, out var route)
                || route.RouteEpoch != forwarded.RouteEpoch || !_connections.IsConnected(forwarded.SessionId))
            {
                _metrics.ForwardDropped();
                continue;
            }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:226-231`*

Field가 클라이언트로 보내는 패킷에는 그 사람의 route epoch가 붙어 있다(`RoutedPublicPacket.RouteEpoch`). Gateway는 `_active`의 현재 epoch와 다르면 **버린다**(`ForwardDropped` 지표). 전이가 끝난 뒤 출발 Field의 큐에 남아 있던 시야 패킷이 새 맵 화면에 섞이는 것을 막는다. 반대 방향도 같다. 클라이언트의 이동 입력은 `ForwardMoveInput`에 **경로의 epoch**를 싣고 가고, Field의 `QueueMove`가 `player.RouteEpoch`와 맞는지 확인한다(`FieldRuntime.cs:128`). 전이 직후 옛 경로로 가던 입력은 거기서 떨어진다.

### 18.3.8 cancel: 전이를 접는다

```csharp
    public Task<bool> CancelTransferAsync(FieldTransferCommitRequest transfer, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(transfer.AdmissionId, out var player)
                || player.Admission.GatewayInstanceId != transfer.GatewayInstanceId
                || player.Admission.SessionId != transfer.SessionId
                || player.RouteEpoch != transfer.RouteEpoch)
            {
                return false;
            }

            player.CancelTransfer();
            return true;
        }, token);
```
*`FieldServer/World/FieldRuntime.cs:1118-1131`*

`CancelTransferAsync`는 단순하다. 같은 입장·Gateway·세션·route epoch인 `PlayerState`를 찾아 `CancelTransfer()`(`Transferring = false`)를 부른다. 두 가지를 눈여겨보자.

- **`Transferring`이 켜져 있는지는 보지 않는다.** 그래서 **cancel은 멱등**이고 여러 번 보내도 안전하다. 이미 풀려 있으면 그대로 두고 `true`다. commit 응답이 사라진 뒤에도 안심하고 보낼 수 있는 이유다.
- **캐릭터가 없으면 `false`다.** commit이 실제로는 끝나 캐릭터가 월드에서 빠졌다면 cancel은 대상이 없다. Gateway의 주석이 말한 "이미 저장·퇴장까지 끝난 뒤 응답만 잃은 경우"다. 이때 `false`는 오류가 아니라 정보다.

Gateway가 cancel을 보내는 자리는 세 곳이다. prepare 실패(597행), 포털의 commit 실패(606행), 그리고 채널 변경의 실패 응답을 만드는 `ReplyChannelChange`다.

```csharp
    private void ReplyChannelChange(string sessionId, ChannelChangeResult result, int channelId, int mapId, FieldAdmissionCommand command)
    {
        if (result != ChannelChangeResult.None && _routes.TryGet(mapId, command.User.ChannelId, out var route))
            PostOkAsync(new Uri(new Uri(route.HttpBaseUrl), "internal/field/transfer/cancel"),
                new FieldTransferCommitRequest { TransferId = Guid.NewGuid().ToString("N"), GatewayInstanceId = _gatewayInstanceId, SessionId = sessionId, AdmissionId = command.AdmissionId, RouteEpoch = command.RouteEpoch },
                CancellationToken.None).Observe(_logger, "field transfer cancellation");
        var data = MemoryPack.MemoryPackSerializer.Serialize(new ChannelChangeResponse { Result = (short)result, ChannelId = channelId });
        PacketHeader.Write(data, PacketId.ChannelChangeResponse);
        _connections.Send(sessionId, data);
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:627-636`*

결과가 `None`이 아니면(곧 실패면) **먼저 cancel을 보내고**, 그다음 클라이언트에 `ChannelChangeResponse`를 보낸다. 주석의 말대로 실패해서 제자리에 남은 사람은 출발 Field가 아직 "전이 중"으로 붙잡고 있으므로 함께 풀어 준다. 포털의 실패 경로(18.3.4의 `prepare` 실패, 18.3.5의 `commit` 실패)는 이 함수를 쓰지 않고 `PostOkAsync`로 직접 cancel을 보낸다. cancel을 부르는 자리가 두 형태로 갈라져 있다는 점은 18.7절에서 다시 짚는다.

### 18.3.9 실행으로 확인한 전이

집필 중 전체 서버(15개 프로세스, 월드 1·2)를 띄우고 저장소의 종단 검사(`EndToEndChecks`)를 돌렸다. 이 검사에는 채널 변경과 포털 전이가 들어 있다. 종료 코드는 0이었고 콘솔의 해당 줄은 다음과 같다.

```text
In-game channel change check passed (1 -> 2).
Portal transfer and Map 2 re-entry check passed for character 1.
Local HTTP, world isolation, multi-Gateway admission, and normal leave checks passed.
```
*실행 결과(집필 중 실행, 2026-10-22)*

전이는 Field 쪽 요청 로그(`HTTP POST ... responded`)가 `[대괄호 안의 추적 ID]`와 함께 남는다. 같은 추적 ID로 묶으면 prepare·commit·activate와 DBWorker의 저장·반납·획득이 한 줄로 이어진다. 로그를 시각순으로 정렬해 앞의 시각·서버·추적 ID를 줄이고 옮긴 것이다. 먼저 **채널 변경**(맵 1의 채널 1에서 2로)이다.

```text
13:18:51.210 field-world-1-map-1-ch2  POST /internal/field/transfer/prepare   200   15.1 ms
13:18:51.294 db-worker-world-1        POST /internal/runtime/save             200    5.0 ms
13:18:51.298 db-worker-world-1        POST /internal/runtime/release          200    3.4 ms
13:18:51.336 field-world-1-map-1      POST /internal/field/transfer/commit    200  124.1 ms
13:18:51.421 db-worker-world-1        POST /internal/runtime/acquire          200    5.1 ms
13:18:51.510 field-world-1-map-1-ch2  POST /internal/field/transfer/activate  200  171.5 ms
```
*실행 로그에서 발췌(추적 ID 14e45ded…로 묶음)*

다음은 **포털 전이**(맵 1에서 맵 2로)다.

```text
13:18:56.163 field-world-1-map-2      POST /internal/field/transfer/prepare   200   54.8 ms
13:18:56.240 db-worker-world-1        POST /internal/runtime/save             200    3.4 ms
13:18:56.243 db-worker-world-1        POST /internal/runtime/release          200    2.9 ms
13:18:56.284 field-world-1-map-1      POST /internal/field/transfer/commit    200  118.1 ms
13:18:56.374 db-worker-world-1        POST /internal/runtime/acquire          200    4.6 ms
13:18:56.464 field-world-1-map-2      POST /internal/field/transfer/activate  200  177.3 ms
```
*실행 로그에서 발췌(추적 ID 63bf1ad9…로 묶음)*

읽을 것이 다섯 가지다.

1. **순서가 그림 그대로다.** prepare → (저장, 반납) → commit 응답 → 획득 → activate 응답. 저장과 반납이 commit 응답보다 먼저, 획득이 activate 응답보다 먼저 나온다.
2. **DB 호출은 몇 ms인데 단계는 100ms를 넘는다.** commit은 저장 3.4~5.0ms와 반납 2.9~3.4ms를 합쳐도 8ms 남짓인데 118~124ms가 걸렸다. 나머지는 루프 왕복의 대기다. 왕복 세 번이 평균 25ms에서 최대 50ms씩이라는 18.3.5절의 계산과 맞는다(이 수치는 로그와 코드에서 맞춰 본 추정이고 틱 대기 시간을 따로 재지는 않았다). activate도 획득 5ms에 비해 171~177ms인데, `ActivateTransferAsync`의 예약 확인, `JoinAsync`의 `TryGetJoin`과 등록소 `Join`, 입장 직후 `CharacterProgress` 발행이 각각 루프 왕복(네 번)이기 때문이다.
3. **전체 시간은 0.3초대다.** prepare가 끝난 시각(51.210, 56.163)에서 prepare 응답 시간을 빼면 시작 시각을 얻고, activate 응답 시각과의 차가 채널 변경은 약 315ms(51.195→51.510), 포털은 약 356ms(56.108→56.464)다. 이 값은 로컬 한 대에서 한 번씩 잰 것이고 부하나 네트워크 지연이 없다.
4. **저장은 주기 저장이 아니다.** commit 안의 저장은 `runtime/save` 한 건이다. 같은 캐릭터의 주기 저장(5초마다) 로그와는 추적 ID가 다르다.
5. **추적 ID가 서버 셋을 가로질러 같다.** Gateway가 만든 span이 HTTP 헤더로 Field와 DBWorker에 전해진다(32장). 전이 한 번이 어디서 얼마나 걸렸는지 한 번에 찾을 수 있다.

종단 검사는 채널 변경 전에 **없는 채널**을 먼저 요청한다. 이때의 로그는 다음 한 줄뿐이다.

```text
13:18:51.146 field-world-1-map-1      POST /internal/field/transfer/cancel    200   34.8 ms
```
*실행 로그에서 발췌(추적 ID 5058a174…)*

prepare도 commit도 없이 cancel만 한 번 있다. Gateway가 `ChannelNotFound`로 거절하며 `ReplyChannelChange`가 출발 Field의 `Transferring`을 풀어 준 것이다. 18.3.3의 579~584행과 18.3.8의 코드가 실제로 그렇게 도는 증거다.

전이가 끝났을 때 DB의 상태도 확인했다. 이 종단 검사가 쓴 캐릭터 한 명의 `CharacterRuntime` 행이다(SQLite, 검사 직후).

```text
CharacterId=1 MapId=2 PositionX=1004 PositionY=512 StateVersion=57 OwnerEpoch=20 OwnerId=NULL LeaseExpiresAtUnixMs=NULL
```
*실행 결과(집필 중 실행, `game-world-1.db`)*

마지막 퇴장 뒤라 `OwnerId`가 `NULL`이다(lease 반납됨). `OwnerEpoch=20`은 이 캐릭터에 대해 lease를 얻은 횟수이고, `StateVersion=57`은 저장이 성공한 횟수이다. 두 숫자가 별개로 오르는 것이 18.4.4에서 볼 DB 쪽 규칙이다.

---

## 18.4 퇴장과 저장

전이가 "다른 Field로 가며 저장하는" 길이라면, 퇴장은 "월드에서 나가며 저장하는" 길이다. 마지막 저장과 lease 반납이라는 같은 일을 하지만 **시작하는 쪽이 여럿**이다. 사용자가 나갈 수도, 연결이 끊길 수도, 운영자가 끊을 수도, Gateway가 사라질 수도, 서버가 내려갈 수도 있다.

### 18.4.1 퇴장은 여러 길, 저장은 한 곳

```mermaid
flowchart TD
  A["정식 퇴장<br/>LeaveFieldRequest"] --> G1["Gateway.BeginLeave"]
  B["연결 끊김 + 재개 유예 없음<br/>Disconnected"] --> G1
  B2["재개 유예 만료·갱신 실패<br/>MaintainDetached"] --> G2["Gateway.ReleaseDetached"]
  C["운영자 강퇴<br/>Kick"] --> G1
  D["Gateway 정상 종료<br/>DrainAsync"] --> G1
  G1 --> W["Leave 워커<br/>POST /internal/field/leave"]
  G2 --> W
  W --> F["FieldRuntime.LeaveAsync"]
  E["Field 정상 종료<br/>DrainAsync"] --> F
  H["갱신이 끊김 15초<br/>CleanExpiredAsync"] --> S
  F --> S["SaveAndReleaseAsync<br/>마지막 저장, lease 반납"]
```

그림의 입구가 여럿이어도 Field 안의 출구는 둘이고(`LeaveAsync`, `CleanExpiredAsync`), 그 둘이 모두 `SaveAndReleaseAsync`로 모인다. 나가는 방법 가운데 이 함수를 **거치지 않는** 것은 전이의 commit 하나뿐이다(그쪽은 저장 값이 도착지 값이어서 따로 만든다, 18.3.5).

이 구조에서 지켜지는 규칙은 하나다. **캐릭터를 월드에서 빼는 일(등록소에서 제거)이 마지막 저장보다 먼저다.** 뺀 뒤에는 틱이 이 `PlayerState`를 더 건드리지 않으므로 저장이 끝나기 전에 값이 바뀌지 않는다. 이 순서는 13장(13.4.2, 13.4.4)에서 코드로 읽었다. 이 장은 다시 베끼지 않고 요약만 한다.

| 순서 | 일 | 근거 |
| --- | --- | --- |
| 1 | 루프 안에서 거래 취소, 등록소에서 제거, 진행 중인 주기 저장 Task를 꺼낸다 | `LeaveAsync` 1244~1252행 |
| 2 | 이미 없으면 `true`로 끝낸다(멱등) | 1253행 |
| 3 | 진행 중인 저장이 끝나기를 기다린다 | `SaveAndReleaseAsync` 1396행 |
| 4 | 루프에서 **최신 버전**으로 저장본을 만든다 | 1397행 |
| 5 | 저장한다. **실패해도** 로그만 남기고 계속 간다 | 1398~1402행 |
| 6 | writer lease를 **반드시** 반납한다. 성공 여부를 호출자에게 돌려준다 | 1403~1404행 |

여섯 번째 칸이 중요하다. 마지막 저장이 실패해도 lease는 반납한다. 반납하지 않으면 다음 입장이 20초 동안 `Busy`가 되기 때문이다. 대신 마지막 주기 저장 이후의 변화는 잃는다. **정합성(두 writer가 없다)을 가용성(방금 변화)보다 앞에 둔 선택**이다. 이 선택은 테스트 두 개가 고정한다.

```csharp
    public async Task 진행_중인_주기_저장을_기다린_뒤_최신_버전으로_저장하고_반납한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();
        fixture.Time.Advance(PlayerState.SaveOffset(fixture.Admission.CharacterId, TimeSpan.FromSeconds(5)));
        fixture.Handler.HoldSaves = true;
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
        await fixture.Handler.SaveStarted.Task;

        var leaving = fixture.Runtime.LeaveAsync(fixture.Admission.GatewayInstanceId, fixture.Admission.AdmissionId, CancellationToken.None);
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
        fixture.Handler.HoldSaves = false;
        fixture.Handler.AllowSave.SetResult(true);
        await fixture.PumpAsync(leaving);

        Assert.True(await leaving);
        Assert.Equal([1, 2], fixture.Handler.SaveVersions);
        Assert.Equal(1, fixture.Handler.ReleaseCount);
    }
```
*`tests/UnitTests/FieldRuntimeLeaveTests.cs:10-28`*

- **14~17행** 가짜 시간(`FakeTimeProvider`)을 저장 시각까지 돌리고, 저장을 일부러 붙잡아 둔 채(`HoldSaves`) 틱을 돌려 **주기 저장을 진행 중으로 만든다**.
- **19행** 그 상태에서 퇴장을 시작한다. 퇴장이 진행 중인 저장을 기다린다는 것을 보이려는 장면이다.
- **21~23행** 붙잡은 저장을 놓아 준다.
- **26~27행** 저장 버전이 `[1, 2]`다. 주기 저장이 버전 1, 퇴장 저장이 그다음 버전 2로 **차례로** 나갔고, 반납은 한 번이다. 두 저장이 같은 버전으로 겹쳐 하나가 `VersionConflict`로 실패하는 일이 없다.

같은 파일의 둘째 테스트(`마지막_저장이_실패해도_lease를_반납한다`)가 위 5·6번을 고정한다.

```mermaid
sequenceDiagram
  autonumber
  participant L as 게임 루프
  participant P as 주기 저장 Task
  participant X as 퇴장 호출 (HTTP 스레드)
  participant D as DBWorker
  L->>P: 주기 저장 시작 (버전 1로 요청)
  P->>D: Save(ExpectedVersion=1)
  X->>L: LeaveAsync: 월드에서 제거, 저장 Task 꺼냄
  Note over X: 저장이 끝나기를 기다린다
  D-->>P: 버전 2로 성공
  P-->>X: 저장 완료
  X->>L: 최신 버전(2)으로 저장본 만들기
  X->>D: Save(ExpectedVersion=2)
  X->>D: Release
```

이 그림에서 퇴장이 **기다리지 않고** 바로 저장했다면 `Save(ExpectedVersion=1)`이 두 번 나가 하나는 실패하고, 실패한 쪽이 마지막 저장이면 진행을 잃는다. 기다리는 한 줄(`await inFlight`)이 이 사고를 막는다.

### 18.4.2 정식 퇴장: 클라이언트에서 DB까지

사용자가 "나가기"를 누르면 `LeaveFieldRequest` 패킷이 Gateway에 온다.

```csharp
    private void HandleRequest(NetworkPacket packet)
    {
        if (!admissions.BeginLeave(packet.SessionId))
        {
            Send(packet.SessionId, GatewayErrorCode.FieldEntryRejected);
            return;
        }
    }

    private void HandleResult(NetworkPacket packet)
    {
        var result = (FieldAdmissionWorkResult)packet.Payload;
        if (!result.IsLeave) return;
        Send(result.SessionId, result.Unavailable ? GatewayErrorCode.FieldUnavailable : GatewayErrorCode.None);
        connections.Close(result.SessionId);
```
*`GatewayServer/Handlers/LeaveFieldHandler.cs:16-30`*

- **18~22행** `BeginLeave`는 이 세션이 입장을 마친(`_active`) 상태일 때만 성공한다. 입장 중이거나 이미 나가는 중인 세션이 퇴장을 요청하면 `FieldEntryRejected`로 거절한다.
- **25~30행** 결과(`FieldLeaveResult` 내부 패킷)가 돌아오면 클라이언트에 `LeaveFieldResponse`를 보내고 **연결을 닫는다.** Field가 응답하지 못했으면 `FieldUnavailable`이다.

`BeginLeave`는 한 줄이다.

```csharp
    public bool BeginLeave(string sessionId)
    {
        if (!_active.TryRemove(sessionId, out var command)) return false;
        return EnqueueLeave(command);
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:281-285`*

`_active.TryRemove`가 **원자적으로 꺼낸다.** 같은 세션이 퇴장을 두 번 요청해도 한 번만 성공하고, 그 순간부터 이 세션은 `_active`에 없으므로 이동 입력이나 Field에서 오는 패킷도 더는 통과하지 못한다. 꺼낸 입장은 입장 워커 큐에 `Leave` 명령으로 들어간다. 워커의 처리가 퇴장의 핵심 순서를 정한다.

```csharp
                if (command.Kind == FieldAdmissionKind.Leave)
                {
                    try
                    {
                        Leave(command);
                        _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
                        _tokens.MarkOffline(_options.WorldId, command.User.AccountId, command.User.CharacterId, command.User.NickName);
                        _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldLeaveResult, command.SessionId,
                            new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, new FieldJoinResponse(), false, true)));
                    }
                    finally { Interlocked.Decrement(ref _pendingLeaves); }
                    continue;
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:646-657`*

- **650행** 먼저 Field에 퇴장을 요청한다(`Leave(command)`, 아래에서 읽는다). **이 호출이 예외를 던지면 651~654행이 실행되지 않는다.**
- **651행** Field가 저장과 반납을 끝낸 뒤에야 Redis의 **계정 lease를 반납**한다. 순서가 중요하다. 계정 lease를 먼저 풀면 같은 계정이 곧바로 다시 로그인해 새 입장을 시작할 수 있는데, 그때 이전 입장의 저장이 아직 끝나지 않았을 수 있다. 계정 lease를 **마지막에** 풀면 "새 로그인은 이전 저장이 끝난 뒤에만" 보장된다.
- **652행** 접속 표시(친구·파티가 보는 온라인 표시)를 끈다.
- **653~654행** 결과 패킷을 샤드 스레드에 돌려준다.
- **656행** `finally`에서 남은 반납 수(`_pendingLeaves`)를 줄인다. 종료 절차가 이 값 하나로 "저장이 끝났는가"를 판정한다(18.4.6).

Field를 부르는 `Leave`는 이렇다.

```csharp
    private void Leave(FieldAdmissionCommand command)
    {
        // 자리를 먼저 반납한다. Field 가 대답하지 못해도 이 사람이 나간 것은 사실이라,
        // 반납을 응답에 매달면 Field 가 흔들릴 때마다 자리가 TTL 까지 잠긴다.
        ReleaseInstanceSlot(command.User, command.User.MapId, command.User.ChannelId);
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route)) return;
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/leave"))
        {
            Content = JsonContent.Create(new FieldLeaveRequest { GatewayInstanceId = _gatewayInstanceId, AdmissionId = command.AdmissionId }),
        };
        request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Field leave was rejected.");
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:753-766`*

- **757행** **인스턴스 자리를 먼저 반납한다.** 주석이 이유를 말한다. Field가 대답하지 못해도 이 사람이 나간 것은 사실이라, 반납을 응답에 매달면 Field가 흔들릴 때마다 자리가 TTL(60초)까지 잠긴다.
- **758행** 이 맵·채널의 Field 주소를 모르면(예: 채널이 내려갔다) **조용히 돌아간다.** Field에 알리지 못했으니 그 Field(살아 있다면)의 캐릭터는 갱신이 끊겨 15초 뒤 만료 정리가 저장·반납한다. 호출자는 성공으로 알고 계정 lease를 놓는다.
- **765~766행** Field가 성공이 아닌 상태를 돌려주면 예외를 던진다. Field의 `/internal/field/leave` 엔드포인트는 `LeaveAsync`가 `false`(곧 반납이 실패했을 때)면 503을 돌려준다. 이 예외가 650행을 빠져나가 651~652행을 건너뛰게 한다(18.7절).

실행으로 본 정상 퇴장의 로그다(종단 검사 중 퇴장 한 건, 추적 ID로 묶음).

```text
13:15:57.347 db-worker-world-1  POST /internal/runtime/save      200  4.3 ms
13:15:57.351 db-worker-world-1  POST /internal/runtime/release   200  2.8 ms
13:15:57.352 field-world-1-map-1 POST /internal/field/leave      200 87.8 ms
```
*실행 로그에서 발췌(집필 중 종단 검사, 추적 ID c23cb782…)*

퇴장 한 건의 DB 시간은 합쳐 7ms인데 전체는 88ms다. 전이의 commit과 같은 이유다. 루프 왕복(`LeaveAsync`의 첫 호출, `SaveAndReleaseAsync`의 저장본 만들기)이 틱 경계를 기다린다. 클라이언트가 `LeaveFieldResponse`를 받는 시점은 **Field의 저장과 반납이 끝난 뒤**이므로, 응답을 받았다면 진행은 DB에 있다.

### 18.4.3 DB가 하는 일: acquire, save, release

지금까지 "저장한다", "lease를 얻는다", "반납한다"로 뭉뚱그린 세 호출은 DBWorker의 한 줄짜리 SQL 세 개로 구현된다. 정본을 지키는 규칙이 모두 이 SQL의 `WHERE` 절에 있으므로 하나씩 읽어 둘 가치가 있다. 먼저 **획득**이다.

```csharp
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token); var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET OwnerId=@owner, OwnerEpoch=OwnerEpoch+1, LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)", token, ("@owner", request.OwnerId), ("@expiry", expiry), ("@id", request.CharacterId), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.Busy); }
```
*`DBWorkerServer/CharacterRepository.cs:166-168`*

- **166행** 시각은 **DB가 자기 시계로** 읽는다(`GetDatabaseUnixMillisecondsAsync`). Field나 DBWorker 머신의 시계가 어긋나도 만료 판정은 흔들리지 않는다. 만료 시각은 `now + WriterLeaseSeconds`(20초)다.
- **167행** 갱신 조건은 `OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now`다. **주인이 없거나**(반납됨) **시한이 지났을 때**만 얻는다. 그리고 `OwnerEpoch = OwnerEpoch + 1`로 번호를 올린다. 이 한 문장이 원자적이므로 두 Field가 동시에 얻으려 해도 한쪽만 영향 행이 1이다(`DatabaseContractVerification`의 "writer competition"이 이를 검사한다).
- **168행** 영향 행이 1이 아니면 `Busy`다.

**저장**은 조건이 가장 많다.

```csharp
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token); var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET MapId=@map,PositionX=@x,PositionY=@y,Hp=@hp,DeadAtUnixMs=@dead,StateVersion=StateVersion+1,LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now", token, ("@map", request.MapId), ("@x", request.PositionX), ("@y", request.PositionY), ("@hp", request.Hp), ("@dead", request.DeadAtUnixMs), ("@expiry", expiry), ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@version", request.ExpectedVersion), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.VersionConflict); }
```
*`DBWorkerServer/CharacterRepository.cs:192-194`*

- **193행** `WHERE` 절이 네 가지를 **동시에** 요구한다. `OwnerId=@owner`(내가 주인이다), `OwnerEpoch=@epoch`(내가 얻은 번호 그대로다), `StateVersion=@version`(내가 읽은 버전 그대로다), `LeaseExpiresAtUnixMs>=@now`(시한이 안 지났다). 하나라도 틀리면 영향 행이 0이다.
- **193행** 성공하면 `StateVersion=StateVersion+1`로 버전을 올리고 `LeaseExpiresAtUnixMs=@expiry`로 **시한을 지금 + 20초로 연장**한다. 그래서 **5초마다 하는 주기 저장이 곧 DB lease의 심장 박동**이다. 저장이 멈추면 20초 뒤 lease가 만료된다.
- **194행** 영향 행이 0이면 `VersionConflict` 하나로 답한다. 주인이 아니어서, epoch가 낡아서, 버전이 낡아서, 시한이 지나서의 네 이유를 **구분하지 않고** 한 코드로 돌려준다. 호출자가 구분해서 할 수 있는 일이 없기 때문이다(재시도해도 같다).

**반납**은 가장 느슨하다.

```csharp
        try { using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token); await using var c = await connections.OpenAsync("Game", token); await ExecuteAsync(c, null, "UPDATE CharacterRuntime SET OwnerId=NULL, LeaseExpiresAtUnixMs=NULL WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch", token, ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch)); return Ok<object>(new()); }
```
*`DBWorkerServer/CharacterRepository.cs:207-207`*

`OwnerId=@owner AND OwnerEpoch=@epoch`가 맞을 때만 `NULL`로 만든다. **영향 행이 0이어도 성공으로 답한다**(`Ok`를 돌려준다). 이미 반납됐거나, 다른 Field가 이어받았을 때(epoch가 다르다) 반납은 아무것도 바꾸지 않는다. 그래서 **반납은 멱등**이고, 낡은 writer가 뒤늦게 반납을 보내도 새 writer의 lease를 뺏지 못한다. `DatabaseContractVerification`의 "stale release changed the current owner"가 이것을 검사한다.

세 SQL의 성격을 한 표로 모으면 이렇다.

| | 조건 | 성공하면 | 아닐 때 | 멱등한가 |
| --- | --- | --- | --- | --- |
| acquire | 주인이 없거나 시한이 지났다 | epoch + 1, 시한 = 지금 + 20초 | `Busy` | 아니다(같은 주인도 `Busy`) |
| save | 주인·epoch·버전·시한이 모두 맞다 | 버전 + 1, 시한 연장 | `VersionConflict` | 요청 번호가 같을 때만(18.5.7) |
| release | 주인·epoch가 맞다 | 주인과 시한을 `NULL`로 | (영향 0이어도 성공) | 그렇다 |

이 규칙이 실제로 지켜지는지 저장소의 DB 계약 검사를 직접 돌려 확인했다.

```powershell
dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll --database-only
```

```text
DB03 all except Redis contract checks passed for Sqlite.
```
*실행 결과(집필 중 실행, SQLite)*

이 검사가 다루는 것은 앞의 표와 정확히 겹친다. 같은 캐릭터를 두 owner가 동시에 얻으려 하면 하나만 성공하고, 같은 요청 번호의 저장을 두 번 보내면 같은 결과를 돌려주고(내용이 다르면 `RequestConflict`), `LeaseExpiresAtUnixMs`를 0으로 만들면 새 owner가 얻으며 epoch가 오르고, 낡은 owner의 저장은 `VersionConflict`이며 낡은 owner의 반납은 새 owner를 바꾸지 못한다. 단, 이 검사에서 낡은 writer와 새 writer의 `OwnerId`는 다른 문자열이다(`db03:first`, `db03:replacement`). 전이에서는 **주인 이름이 같고 epoch만 다르다**(18.3.6). 이 경우를 고정하는 검사는 이 저장소에 없다. SQL의 `OwnerEpoch=@epoch` 조건이 그 몫을 하는 것이 코드로 분명하지만 검사로 박혀 있지는 않다(18.7절).

Field가 이 호출을 만드는 모양도 봐 두자.

```csharp
    public async Task<CharacterServiceResponse<RuntimeData>> SaveAsync(PlayerSave state, CancellationToken token)
        => await PostAsync<RuntimeData>("save", new RuntimeSaveRequest { WorldId = state.WorldId, RequestId = Guid.NewGuid().ToString("N"), CharacterId = state.CharacterId, OwnerId = state.OwnerId, OwnerEpoch = state.OwnerEpoch, ExpectedVersion = state.Version, MapId = state.MapId, PositionX = state.X, PositionY = state.Y, Hp = state.Hp, DeadAtUnixMs = state.DeadAtUnixMs }, token);

    public Task<CharacterServiceResponse<object>> ReleaseAsync(PlayerSave state, CancellationToken token)
        => PostAsync<object>("release", new RuntimeLeaseRequest { WorldId = state.WorldId, RequestId = Guid.NewGuid().ToString("N"), CharacterId = state.CharacterId, OwnerId = state.OwnerId, OwnerEpoch = state.OwnerEpoch }, token);
```
*`FieldServer/Infrastructure/DbWorkerClient.cs:15-19`*

`RequestId = state.RequestId`. 번호는 **저장 한 건(`PlayerSave`)이 태어날 때 한 번** 정해진다(`PlayerState.CreateSave`의 `Guid.NewGuid()`). 예전에는 이 줄이 호출할 때마다 `Guid.NewGuid()`를 불러, Field가 같은 저장을 다시 보내도 번호가 달랐고 영수증은 DBWorker **안**의 재시도(`RetryDatabaseFailureAsync`, 최대 3회, 20ms부터 지수 증가에 지터)를 안전하게 만드는 데만 쓰였다. 그 약점이 응답 유실 시나리오(18.5.7)였고, 지금은 번호를 저장이 들고 다니므로 Field가 **같은 저장을 같은 번호로** 다시 보낼 수 있다.

(발췌의 `Guid.NewGuid()` 위치는 위 인용과 줄이 다르다. 인용은 고치기 전의 `DbWorkerClient.SaveAsync`다. 현재 `SaveAsync`는 `RequestId = state.RequestId`이고 `ReleaseAsync`만 `Guid.NewGuid()`를 쓴다 — 반납은 `OwnerId`·`OwnerEpoch` 조건으로 이미 멱등하다.)

### 18.4.4 주기 저장과 저장되는 값, 안 되는 값

주기 저장의 장치(5초 주기, 캐릭터별 위상 분산, 한 캐릭터에 한 번에 하나, 틱을 막지 않음, 사망·부활 긴급 저장)는 [12장 12.3.7절](ch12-tick-loop.md)과 [13장 13.4.3절](ch13-player-world-model.md)이 코드로 읽었다. 여기서는 **전체 그림에서 무엇이 저장되는가**를 한 표로 모은다. 같은 질문을 "서버가 지금 죽으면 이 값은 어디로 돌아가는가"로 바꿔 읽으면 쉽다.

| 값 | 어디에 있나 | 언제 DB에 쓰나 | 크래시 직후 돌아가는 곳 |
| --- | --- | --- | --- |
| 위치(X, Y)·맵·HP·사망 시각 | `PlayerState`(메모리)와 `CharacterRuntime`(DB) | **5초 주기 저장(write-behind)**, 사망·부활 직후 긴급 저장, 전이 commit(도착지 값), 퇴장 | **마지막 성공 저장** 값. 최대 약 5초의 이동·HP 변화를 잃는다 |
| 경험치·레벨·골드·드롭 | DB가 원본, `PlayerState`는 사본 | 처치 보상 **트랜잭션이 즉시**(DBWorker) | 잃지 않는다(커밋된 것은 그대로) |
| 아이템·장비·퀘스트·우편·거래 결과 | DB | 각 명령의 트랜잭션이 즉시 | 잃지 않는다 |
| 버프·쿨다운·입력 순번·시야 기억 | `PlayerState`(메모리)만 | 저장하지 않는다 | **전부 초기화** |
| NPC의 현재 HP·전투 상태 | Field 메모리 | 저장하지 않는다 | 재시작하면 스폰 자료의 상태로([17장](ch17-npc.md)) |

![Field가 갑자기 죽으면 마지막 저장 시점으로 돌아간다. 5초마다의 저장, 즉시 커밋되는 보상, lease 만료까지의 Busy 구간](../images/ch18-save-recovery.svg)

그림의 시나리오는 이렇다. 15초에 마지막 저장이 성공하고 17.5초에 Field가 죽었다. 12초에 한 처치의 보상은 그때 이미 DB에 있다. 위치는 15초 값으로 돌아가므로 캐릭터는 몇 걸음 뒤에 서 있다. 같은 캐릭터의 입장은 DB lease가 만료되는 35초까지 `Busy`다. **저장되는 값을 고르는 기준은 "잃으면 안 되는가"가 아니라 "한 번 쓰는 데 얼마나 비싼가"**다. 위치는 초당 20번 바뀌고 한 번 틀려도 몇 걸음 뒤로 돌아갈 뿐이라 5초에 한 번이면 충분하다. 골드와 아이템은 잃으면 복구가 안 되므로 명령마다 트랜잭션을 건다. 이 구분은 `docs/single-writer-and-consistency.md`의 저장 정책 표가 한 번 정리한 것인데, 그 표에는 코드와 맞지 않는 한 칸이 있다(경험치, 18.7절).

저장 값을 만드는 시점에도 주의점이 있다. `CreateSave`는 `TryBeginSave`가 불리는 **그 순간**의 값을 읽는다(13장). DB 호출이 끝날 때의 값이 아니다. 그래서 `Saved`가 저장한 값과 지금 값이 같을 때만 `Dirty`를 끄는 것이다. 저장이 나가는 동안 움직인 만큼은 다음 주기 몫이다.

### 18.4.5 만료 정리: 아무도 반납하지 않을 때

Gateway가 죽거나 갱신 호출이 끊기면 아무도 `Leave`를 부르지 않는다. 이때 Field는 스스로 캐릭터를 걷어 간다. Gateway는 5초마다 자기가 쥔 입장들을 Field에 `renew`한다.

```csharp
    /// <summary>
    /// Gateway 의 lease 갱신. HTTP 스레드에서 불리므로 월드를 건드리지 않는다 —
    /// 이미 만료된 입장은 "없음"으로만 답하고, 제거와 마지막 저장은 루프의 <see cref="TakeExpired"/> 가 맡는다.
    /// </summary>
    public FieldRenewResponse Renew(string gatewayInstanceId, IReadOnlyCollection<string> admissionIds)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetTimestamp();
            var response = new FieldRenewResponse();
            foreach (var admissionId in admissionIds)
            {
                if (_entries.TryGetValue(admissionId, out var entry)
                    && entry.Request.GatewayInstanceId == gatewayInstanceId && !IsExpired(entry, now))
                {
                    _entries[admissionId] = entry with { LastRenewedTimestamp = _timeProvider.GetTimestamp() };
                    response.RenewedAdmissionIds.Add(admissionId);
                }
                else response.MissingAdmissionIds.Add(admissionId);
            }
            return response;
        }
    }
```
*`FieldServer/AdmissionRegistry.cs:143-165`*

- 갱신은 HTTP 스레드에서 불리므로 월드를 **건드리지 않는다.** 등록소의 사전만 `lock` 안에서 고치고 마지막 갱신 시각을 적는다. 이미 만료된 입장은 `MissingAdmissionIds`로 답한다(주석: 제거와 마지막 저장은 루프의 `TakeExpired`가 맡는다).
- 만료 판정은 `IsExpired`, 곧 `LeaseSeconds`(15초) 동안 갱신이 없었는지다(`AdmissionRegistry.cs:194-195`). Gateway의 갱신 주기는 5초이므로 **갱신 두 번을 놓쳐도** 견딘다.

만료된 입장을 걷어 가는 것은 별도 서비스가 1초마다 부르는 `CleanExpiredAsync`다.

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

```csharp
    public async Task CleanExpiredAsync(CancellationToken token)
    {
        var expired = await OnLoopAsync(() =>
        {
            RemoveExpiredReservations();
            var players = _registry.TakeExpired();
            return players.Select(player =>
            {
                _pendingBySession.Remove(player.Admission.AdmissionId);
                CancelTrade(player.Admission.CharacterId);
                _savesInFlight.Remove(player.Admission.AdmissionId, out var saving);
                return (Player: player, InFlight: saving);
            }).ToArray();
        }, token);
        foreach (var (player, inFlight) in expired)
            await SaveAndReleaseAsync(player, inFlight, () => player.CreateSave(), token);
    }
```
*`FieldServer/World/FieldRuntime.cs:1279-1295`*

- **1283행** 쓰이지 않은 전이 **예약**도 여기서 치운다(18.3.4).
- **1284행** 루프 안에서 `TakeExpired`가 만료된 항목을 모두 제거하고 돌려준다. 퇴장과 같은 규칙(월드에서 먼저 뺀다)이다.
- **1288~1289행** 거래 중이었다면 취소하고, 진행 중인 주기 저장을 꺼낸다.
- **1293~1294행** 각자 `SaveAndReleaseAsync`다. 정식 퇴장과 **같은 함수**이므로 마지막 저장과 반납이 똑같이 일어난다. 크래시한 Gateway의 사용자도 15~16초 뒤에는 저장되고 반납된다는 뜻이다. 다만 **순차 처리**다(`foreach` 안의 `await`). 만료가 한꺼번에 몰리면(예: Gateway 한 대가 죽어 수백 명이 같은 순간에 만료) DB가 느릴수록 뒤쪽 사람의 반납이 늦어진다.

![Gateway가 죽으면 세 lease가 풀리는 순서. Field 입장 항목은 15초 만료와 정리 주기, DB writer lease는 정리의 반납, Redis 계정 lease는 20초 TTL로 풀린다](../images/ch18-three-leases.svg)

세 lease가 **서로 다른 시한과 서로 다른 갱신자**를 가진다는 점이 이 장의 숨은 설계다.

| lease | 어디에 | 누가 갱신하나 | 주기 | 시한 | 놓칠 때 |
| --- | --- | --- | --- | --- | --- |
| 계정 lease | Redis `online-account:{계정}` | Gateway(`_tokens.Renew`) | 5초 | 20초 TTL | 풀려서 다시 로그인할 수 있다 |
| 입장 항목 | Field `AdmissionRegistry` | Gateway(`renew` HTTP) | 5초 | 15초 | 만료 정리가 저장하고 반납한다 |
| writer lease | DB `CharacterRuntime` | **Field 자신의 저장** | 5초 | 20초 | 다른 Field가 새 epoch로 얻는다 |

입장 항목의 시한(15초)이 계정 lease(20초)보다 **짧다.** 그래서 Field가 먼저 캐릭터를 저장·반납하고, 그다음에야 계정이 다시 로그인할 수 있게 된다. 순서가 뒤집히면(계정 lease가 먼저 풀리면) 새 로그인이 이전 입장의 저장이 끝나기 전에 들어올 수 있다. 시한 두 값의 차(5초)가 곧 "정리 주기 1초 + 저장·반납 시간 + 흔들림"의 여유다. 이 구조는 10장 10.3.9절에서 갱신 쪽을 읽었고, 여기서는 **풀리는 쪽**에서 본 것이다. 두 값은 서로 다른 서버의 설정(`FieldOptions.LeaseSeconds`, `GatewayOptions.AccountLeaseSeconds`)이라서 한쪽만 바꿔도 이 순서가 깨질 수 있고, 둘을 맞춰 보는 검사는 없다. Gateway 쪽에 `FieldRenewConfirmationSeconds >= AccountLeaseSeconds`를 거르는 줄(`GatewayOptions.cs:121`)이 있을 뿐이다(18.7절).

### 18.4.6 정상 종료: 마지막으로 모두 내보낸다

정상 종료의 장치(drain 상태, readiness 유예, 등록 역순 정지, `DrainAsync`가 접속자를 한 명씩 `LeaveAsync`)는 [12장 12.6절](ch12-tick-loop.md)이 읽었고, 배포 절차 쪽은 [운영 런북](../../docs/operations-runbook.md)의 2.5절이 설명한다. 이 장에서는 **저장 관점의 결과**만 본다. Gateway가 먼저 내려가며 접속자를 어떻게 하는지(`DrainAsync`)는 Gateway 쪽에 있다.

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

- **303~318행** 접속자를 하나씩 `_active`에서 **꺼낸다.** 다른 Gateway가 이어받을 수 있으면(`TrySaveHandover`, 재개 토큰과 Redis 기록) 캐릭터를 **월드에 그대로 둔 채** 넘기고, 클라이언트에게는 "다른 Gateway로 다시 붙어라"(결과 1012)를 알린다. 저장도 재입장도 없다. 이어받을 수 없으면 "서버가 내려간다"를 알리고 `Leave` 명령을 넣는다(`EnqueueLeave`).
- **320~326행** 끊긴 채 재개를 기다리던 입장도 같은 방식으로 처리한다.
- **328행** 넘긴 입장이 **이어받아질 때까지** 기다린다(`WaitForHandoverAsync`, 최대 `HandoverWaitSeconds` = 8초). 그동안 Field와 계정 lease를 계속 갱신해 준다. 기다려도 아무도 집지 않으면 기록을 지우고 **정식으로 `Leave`한다**(저장 포함).
- **330행** 남은 반납이 0이 될 때까지 기다린다. 이 줄이 종료 시 저장이 끝나기 전에 프로세스가 죽는 것을 막는다.

Field는 그다음에 `DrainAsync`로 남은 접속자를 모두 저장한다. 접속자 한 명을 두고 이 전체 경로를 **실제로 돌려 보았다**(18.8절 실습 4에 재현 방법). 같은 접속자 한 명, 같은 로컬 서버 구성으로 종료 방식만 달랐다.

| 종료 방식 | Field 로그 | 결과 |
| --- | --- | --- |
| 종단 검사 끝의 `Stop-Servers.ps1`(접속자 0명) | `Field drained. Characters=0 Failed=0` | 저장할 것이 없었다 |
| **`Stop-Servers.ps1 -StrictDrain` (접속자 1명)**, 전체 15개에 종료 요청을 연달아 보냄(한 번은 연결이 끊긴 채 붙잡힌 접속자, 한 번은 연결된 접속자) | `Final save failed before release … progress since the last periodic save is lost.` → **`Field drained. Characters=1 Failed=1`** | 마지막 저장 실패, 두 번 모두 같은 결과 |
| Gateway 셋을 먼저 내리고 끝나길 기다린 뒤 Field, 그다음 나머지(`-Name`으로 나눠 호출) | `Gateway admissions drained. Sessions=1 HandedOver=1`, `field/leave 200`(Gateway가 8초 기다린 뒤 보낸 퇴장), `Field drained. Characters=0 Failed=0` | 정상 저장·반납 |

둘째 줄이 이 장의 가장 중요한 실험 결과 가운데 하나다. 그 실행의 로그를 시각순으로 놓으면(접속자 1명, 같은 구성) 다음과 같다.

```text
13:35:10.941 gateway-world-1   Drain started. ReadinessGraceMs=0
13:35:10.953 gateway-world-1   세션 … 접속 해제: ServerClosing
13:35:11.118 field-world-1-map-1  POST /internal/shutdown  200
13:35:11.129 field-world-1-map-1  Drain started. ReadinessGraceMs=500
13:35:11.601 db-worker-world-1    POST /internal/shutdown  200
13:35:11.613 db-worker-world-1    Drain started. ReadinessGraceMs=2000
13:35:13.241 gateway-world-1   Detached admission renewal failed … 연결을 거부했으므로 (127.0.0.1:25218)
13:35:13.241 gateway-world-1   Admission taken over by another Gateway. Character=1
13:35:13.601 db-worker-world-1    Drain finished.
13:35:13.785 field-world-1-map-1  Player runtime save failed. Character=1 Result=7
13:35:13.785 field-world-1-map-1  Final save failed before release. Character=1 progress since the last periodic save is lost.
13:35:15.815 field-world-1-map-1  Drain failed to save a character. Character=1 Admission=…
13:35:15.815 field-world-1-map-1  Field drained. Characters=1 Failed=1
```
*실행 로그에서 발췌(집필 중 실행, 서버별 시각을 합쳐 정렬, 2026-10-22)*

읽는 순서는 이렇다.

1. **종료 요청이 거의 동시에 간다.** Field에 11.118, DBWorker에 11.601이다. `Stop-Servers.ps1`은 모든 프로세스에 `shutdown` 요청을 순서대로 **보내기만** 하고, 요청마다 해당 프로세스가 끝나길 기다리지 않는다(요청 루프가 끝난 뒤에야 `WaitForExit` 루프가 돈다, `tools/local/Stop-Servers.ps1:41-84`). 이 장을 쓸 때는 배포용 `tools/deploy/Stop-Deployment.ps1`도 같은 모양이었다. 그 뒤 배포 스크립트는 고쳐졌다(아래). 로컬 스크립트는 그대로다. 스크립트의 **순서**(Gateway, Field, DBWorker)는 요청을 보내는 순서일 뿐 **끝나는 순서**가 아니다.
2. **Field는 유예 500ms 뒤에야 저장을 시작하는데, DBWorker는 그보다 먼저 닫힌다.** DBWorker의 `Drain started`는 11.613, `Drain finished`는 13.601이다. 그 사이 Field의 저장이 DBWorker에서 응답을 받은 흔적(`runtime/save responded`)이 DBWorker 로그에 한 줄도 없다. 저장은 13.785에 `Result=7`(`DatabaseFailure`)로 끝났다. Gateway의 갱신이 Field의 HTTP 포트(25218)에서 "연결 거부"를 받은 것도 이 사이(13.241)다. **프로세스는 `/internal/shutdown`을 받는 즉시 새 HTTP 연결을 받지 않는 것으로 보인다**(`lifetime.StopApplication()`, `SharedObservability/ServiceDrain.cs:115`). 이것을 따로 확인했다. 서버를 띄우고 DBWorker의 HTTP 포트(25213)에 원시 TCP로 `GET /health/live`를 보내 보았다. 종료 요청 전에는 `HTTP/1.1 200 OK`였는데, 종료 요청이 응답한 34ms 뒤부터 14초 동안 30번 모두 300ms 안에 연결이 맺어지지 않았다. DBWorker의 유예 2초 동안도 마찬가지였다. 그렇다면 DBWorker의 `ReadinessGraceMs=2000`은 "그 시간 동안 계속 응답한다"가 아니라 앞단이 알아차릴 틈이라는 뜻일 뿐이다. 다만 Field의 `HttpClient`는 기존 연결을 재사용할 수 있어서, 새 연결을 거절한다는 사실만으로 이 실행의 저장 실패를 모두 설명하지는 못한다. 요청이 DBWorker 쪽에 닿았지만 응답을 못 받다가 프로세스가 끝나는 때(13.785)에 `Result=7`로 끝난 것으로 읽는다. 이 부분은 추정이다.
3. **Gateway가 갱신 실패를 "다른 Gateway가 이어받았다"로 읽는다.** 13.241의 두 줄이다. `WaitForHandoverAsync`가 갱신(`RenewOne`)이 실패하면 무조건 "이어받혔다"고 판단해 `Leave`를 보내지 않는다(371~374행). 갱신 실패의 원인은 이어받힘 말고도 많다. 이 경우는 Field가 이미 HTTP를 닫은 것이다.
4. **결과적으로 마지막 저장은 Field의 `DrainAsync`만 남았고 그것이 실패했다.** 로그가 "진행을 잃는다"고 스스로 적는다. `Failed=1`이 남았다는 것이 12장과 런북이 말한 "조용히 잃지 않는다"의 실제 모습이다. 다만 **잃은 양은 이 실험에서 작았다**(저장 주기 5초 이내의 위치 변화).

표의 셋째 줄에서 보듯 같은 서버를 **순서대로 기다리며** 내리면 같은 접속자가 정상 저장되고 반납된다. 그러므로 이 결함의 성질은 Field의 `DrainAsync`가 아니라 **종료 오케스트레이션**에 있다. 운영 런북은 "Field의 마지막 저장과 NPC lease 반납이 DBWorker보다 먼저 **끝나야** 한다"고 쓰고 측정 기록에도 `Characters=8 Failed=0`이 있는데, 위 스크립트 두 개는 "끝나기를 기다리지 않고" 다음 종류에 요청을 보낸다. 이 장은 이것을 코드 읽기에서 한 번, 실행에서 두 번 확인했고(둘 다 같은 결과), 문서의 측정 조건은 확인하지 못했다. 고치는 방법은 단순하다. 순위대로 요청을 보내되 **끝나기를 기다리고서** 다음으로 넘어가면 된다.

**배포 스크립트는 이 방법으로 고쳐졌다.** `tools/deploy/Stop-Deployment.ps1`은 이제 순위(gateway, field, npc, db-worker, character-info, login) 순으로 프로세스를 **하나씩** 요청하고, `WaitForExit`로 그 프로세스가 끝나길 기다린 뒤 다음으로 간다(요청은 72행, 기다림은 81행). 그래서 DBWorker는 Field의 마지막 저장이 끝난 뒤에야 종료 요청을 받는다. 남은 한계는 두 가지다. 로컬 스크립트 `Stop-Servers.ps1`은 아직 보내기만 하는 모양이라 위 로그가 지금도 로컬에서는 재현될 수 있다. 그리고 두 스크립트 모두 Field 로그의 `Failed=`를 읽지 못해서, 마지막 저장이 실패해도 스크립트는 성공으로 끝날 수 있다. 33장에서 배포 절차로 다시 다룬다.

---

## 18.5 실패했을 때 일어나는 일

이 장이 "상용 서버의 품질은 실패 경로에서 갈린다"는 말을 가장 크게 시험하는 곳이다. 정상 경로(18.3)는 그림 하나로 외워지지만, 실패 경로는 단계마다, 죽는 프로세스마다 다르다. 아래 내용은 세 가지 근거를 섞어 쓴다. **코드를 읽고 낸 것**, **단위 수준에서 직접 돌려 본 것**(집필 중 저장소 밖에 만든 실험용 xUnit 프로젝트, 저장소의 `FieldRuntime`을 그대로 쓰고 DBWorker 자리에 가짜 핸들러를 둔다), **서버를 띄워 직접 돌려 본 것**이다. 각 절에서 어느 것인지 밝힌다.

### 18.5.1 단계별 실패 분기

![전이의 다섯 상태와 단계별 실패 분기. 성공 경로는 파란 화살표, cancel로 돌아오는 경로와 연결 종료로 끝나는 경로는 붉은 화살표](../images/ch18-failure-branches.svg)

그림의 뼈대는 "**commit의 저장이 성공하기 전까지는 접을 수 있고 그 뒤로는 앞으로만 간다**"이다. 이를 표로 펼치면 다음과 같다.

| 실패한 곳 | 일어나는 일 | 되돌리는 쪽 | 사용자가 보는 것 | 잃는 것 |
| --- | --- | --- | --- | --- |
| prepare 거절(정원·종료 중·맵 아님) | 출발 Field에 cancel | Gateway | 채널 변경은 실패 응답, 포털은 제자리에서 곧 재시도 | 없음 |
| prepare 때 도착 Field가 없거나 시간 초과(**예외**) | **cancel이 없다** | 없음 | **그 자리에 얼어붙는다**(18.5.9) | 없음 |
| commit 거절(막힌 도착 칸·저장 실패·전이 중 아님) | 출발 Field가 스스로 플래그를 푼다 | Field | 제자리 | 없음 |
| commit 반납 실패 | commit은 성공으로 답한다 | 없음 | activate가 `Busy`로 실패, 연결 종료 | 없음 |
| commit 응답 유실 | 출발 Field는 이미 넘겼다 | Gateway 갱신 | 5초 안에 연결 종료 | 없음 |
| activate 실패 | 연결 종료 | Gateway | 연결 종료 | 없음(DB는 도착지) |
| 프로세스 크래시 | lease 만료와 정리 | 시한(TTL) | 연결 종료 | 마지막 저장 이후 |

표에서 "없음"이 많은 것이 이 설계의 성과다. DB가 정본이고 commit의 저장이 경계이므로 **어느 단계에서 실패해도 잃는 것은 없거나 한 주기(5초)가 전부**다. 대가는 그 많은 "연결 종료"다. 사람이 튕기는 것은 고쳐 쓸 수 있지만 사람의 진행을 잃는 것은 고칠 수 없다는 판단이 이 구조에 깔려 있다. 그 판단은 합리적이다. 다만 "되돌리는 쪽이 없는" 두 줄(예외, 반납 실패)은 설계 의도라기보다 빠진 곳이고 18.7절에 약점으로 적는다.

### 18.5.2 prepare가 실패할 때

prepare가 `false`를 돌려주는 이유는 18.3.4에서 본 여섯 가지다. 이때 Gateway는 출발 Field에 cancel을 보낸다. 실제로 이 경로가 도는 것을 종단 검사에서 확인했다. 없는 채널을 요청하면(18.3.9의 마지막 로그) prepare 없이 cancel 한 줄만 남는다. 그 사이 도착 Field에는 **아무것도 만들어지지 않았다**. 예약은 prepare가 성공해야 생기기 때문이다.

prepare가 성공했는데 그 뒤가 이어지지 않으면 **예약만 남는다**. 예약은 `TransferId`로 열쇠가 걸려 있어 activate 말고는 쓸 곳이 없고 10초 뒤 만료된다. 다음 정리 주기(1초)가 지우므로 예약이 쌓여 메모리를 먹는 일은 없다. 다만 예약은 **정원을 차지하지 않는다**(18.3.4). 그래서 도착 Field가 거의 찼을 때 prepare를 여러 건 동시에 통과한 뒤 activate에서 `Full`을 받는 사람이 나올 수 있다. 이 틈은 코드에서 읽은 것이고 재현하지 않았다.

포털이라면 한 가지가 더 있다. 거절된 사람은 **여전히 포털 위에 서 있다.** cancel이 `Transferring`을 풀면 다음 틱이 같은 포털 검사를 다시 하고(`RunTick`의 `TryGetPortal`) 같은 전이를 **다시 시작한다.** 도착 Field가 계속 가득 차 있거나 도착 칸이 막혀 있으면 이 순환이 사람이 움직여 포털을 벗어날 때까지 돈다. 한 바퀴에 틱 경계를 기다리는 구간이 여러 번이라 초당 몇 건 수준일 것으로 추정한다(측정하지 않았다). 상한이나 지연(백오프)을 두는 코드는 찾지 못했다. 채널 변경은 클라이언트가 한 번 요청하고 한 번 실패하는 것으로 끝나므로 이런 순환이 없다.

### 18.5.3 commit이 실패할 때

commit 하나에서 세 갈래의 실패가 나온다.

**첫째, commit이 거절된다.** 출발 Field의 `CommitTransferAsync`가 `false`를 돌려주는 경우는 세 가지다. 요청이 가리키는 캐릭터를 못 찾았거나 `Transferring`이 켜져 있지 않은 경우(1102행), 도착 칸이 걸을 수 없는 칸인 경우(1104~1108행), 저장이 실패한 경우(1112행)다. 뒤의 둘은 **Field 스스로 `CancelTransfer()`를 부르고** 돌아온다. 그래서 Gateway가 cancel을 보내지 못해도 출발지의 `Transferring`은 풀린다. 단위 수준에서 직접 확인했다(실험용 프로젝트의 E1).

```text
commit, Transferring=false 인 채로 = False
Transferring=True, 월드 인원=1
commit #1 = True  (저장 버전들=1, 반납=1, 월드 인원=0)
commit #2 = False
```
*실행 결과(집필 중 단위 수준 실험 E1, 가짜 DBWorker)*

전이 중 표시가 없으면 거절되고, 한 번 성공한 뒤에는 월드에서 빠졌으므로 두 번째 호출이 `false`다. **commit은 멱등하지 않다.** 두 번째 호출이 "성공"이 아니라 "실패"로 보이므로, 재시도하는 쪽이 "아까 성공했다"와 "처음부터 실패했다"를 구분하지 못한다. 이 저장소는 commit을 재시도하지 않으므로 문제가 드러나지 않을 뿐이다.

**둘째, 반납이 실패한다.** 1113행의 `ReleaseAsync`는 결과를 보지 않는다. 이 경우를 가짜 DB가 반납을 한 번 실패시키게 해서 돌려 보았다(E2).

```text
commit = True (반납은 실패했는데도)
activate Result=1 (1=InvalidRequest), 월드 인원=0
DB 로그: save#1 expected=1 -> db version 2 map=1 x=1312 | release#1 -> DatabaseFailure (owner stays)
```
*실행 결과(집필 중 단위 수준 실험 E2)*

commit은 성공으로 답하고 출발지에서는 캐릭터가 사라졌는데, DB에는 주인이 남아 있어서 도착지의 `Acquire`가 `Busy`를 받고 activate가 `InvalidRequest`로 끝난다. 이 뒤는 18.5.4와 같다. 사람은 튕기고, 같은 캐릭터의 입장은 lease 시한(20초)이 지나야 가능하다. 이 시나리오는 가짜 핸들러가 만든 것이고 실제 DBWorker가 반납에서 실패하는 일이 얼마나 흔한지는 재 보지 않았다. 다만 **반환값을 버리는 한 줄이 성공 경로를 실패로 바꾼다는 것**은 코드와 실험이 같이 보여 준다.

**셋째, 응답이 사라진다.** commit은 HTTP 요청 하나이고 Gateway의 시간 제한은 3초(`FieldAdmissionTimeoutSeconds`)다. DB가 느려 출발 Field가 3초 안에 답하지 못하면 Gateway는 포기하지만 출발 Field는 **계속 일한다.**

```mermaid
sequenceDiagram
  autonumber
  participant G as Gateway
  participant A as Field A (출발)
  participant D as DBWorker
  G->>A: commit
  A->>D: Save (도착지 값)
  A->>D: Release
  A->>A: 등록소에서 제거
  A--xG: 응답이 3초 안에 도착하지 못함
  Note over G: PostOkAsync가 예외를 던진다<br/>TransferAsync가 끝난다 (cancel 없음)
  G->>A: 5초 뒤 renew
  A-->>G: Missing (이 입장이 없다)
  Note over G: _transferring은 비어 있다<br/>세션을 닫고 계정 lease 반납
```

Gateway의 `PostOkAsync`는 `HttpClient`의 시간 초과 예외를 **잡지 않으므로** 601행의 `false` 분기(cancel)를 타지 않고 예외가 `TransferAsync` 밖으로 나가 `Observe`가 로그로만 남긴다. 그 순간 `_transferring`의 키는 `finally`로 사라진다. 다음 갱신(최대 5초 뒤)에서 출발 Field가 "없음"으로 답하면 18.5.8의 판정이 이 세션을 **정상적으로** 닫고 계정 lease를 반납한다. 결과를 정리하면 출발 Field가 commit을 끝까지 마쳤다면 DB는 도착지이고 lease는 비어 있어서 사용자는 5초 안에 튕긴 뒤 다시 로그인하면 **도착 맵에서** 시작한다. 잃는 것이 없다. 출발 Field가 도중에 저장이 실패했다면 스스로 `CancelTransfer()`를 불렀을 것이므로 역시 일관된다. **commit 요청 자체가 출발 Field에 닿지 못했다면**(도착 전에 실패) 출발 Field에는 `Transferring`이 켜진 채 남고, 그 사정은 18.5.9의 "얼어붙기"와 같다.

### 18.5.4 activate가 실패할 때

commit 뒤의 실패는 되돌릴 곳이 없다. DB는 이미 도착 맵이다. Gateway가 activate의 실패를 받는 모양이 둘이고, 그 뒷정리가 서로 다르다.

| 실패의 모양 | 원인의 예 | Gateway의 반응 | 계정 lease |
| --- | --- | --- | --- |
| 응답은 왔고 `Result != 0` 또는 맵이 다르다(610행) | 예약이 없거나 만료(10초), 도착 Field가 종료 중(`Full`), 정원(`Full`), `Busy`(앞 절의 반납 실패), 도착 칸이 막힘(`InvalidRequest`) | **즉시** `_active`에서 빼고 연결을 닫는다 | **반납하지 않는다**. `Disconnected`가 `_active`에서 찾지 못해 아무것도 하지 않는다. 20초 TTL이 푼다 |
| 요청이 예외로 끝난다(연결 거부·시간 초과) | 도착 Field가 죽었다, 3초 안에 답하지 못했다 | 예외가 `TransferAsync` 밖으로 나가 끝난다. `_active`는 옛 경로 그대로 | 다음 갱신이 "없음"을 받아 세션을 닫으면서 **반납한다**(최대 5초) |

첫 줄의 "반납하지 않는다"는 코드를 따라 얻은 결론이고 실행으로 확인하지는 않았다. 확인할 방법은 도착 Field를 `Full`로 만들어 놓고 전이하는 것인데, 실습 6에 넣었다. 이 결론이 맞다면 도착 Field가 거절한 사람은 **같은 계정으로 최대 20초 동안 다시 로그인하지 못한다.** 둘째 줄의 사람은 5초 뒤에 풀린다. 어느 경로든 DB는 도착지이므로 다시 들어가면 도착 맵에서 선다.

![전이 동안의 보유물 시간표](../images/ch18-holdings.svg)

그림을 다시 보면 이 경우가 어디인지 보인다. ④(등록소 제거)와 ⑤(activate) 사이, 곧 **사람이 어느 Field에도 없는 구간**에서 도착지가 받아 주지 않으면 사람은 갈 곳이 없다. 이 구간의 길이는 정상일 때 100~200ms이고, 그동안 상태는 DB에 안전하게 있다.

### 18.5.5 중간에 서버가 죽는다

프로세스가 죽는 경우를 **누가, 언제** 죽는지로 나눠 본다. 이 절의 결과는 모두 **코드에서 도출한 것이다.** 서버를 띄워 죽여 보지는 않았다. 근거가 되는 DB 쪽 규칙(lease 만료 뒤 새 주인이 얻으면 낡은 주인의 저장은 `VersionConflict`)은 DB 계약 검사로 확인했다(18.4.3).

먼저 출발 Field A가 죽는 경우다.

```mermaid
flowchart TD
  A["Field A가 죽었다"] --> B{"commit의 Save가<br/>DB에 커밋됐나"}
  B -->|"아니오"| C["DB는 마지막 주기 저장 값<br/>위치·HP는 최대 약 5초 손실"]
  B -->|"예"| D{"Release까지<br/>갔나"}
  D -->|"예"| E["DB는 도착 맵, lease 없음<br/>손실 없음, 즉시 입장 가능"]
  D -->|"아니오"| F["DB는 도착 맵, lease 남음<br/>손실 없음, 입장은 lease 만료 뒤"]
  C --> G["입장은 마지막 저장 + 20초 뒤"]
```

어느 가지든 Gateway는 A와의 링크가 끊긴 것을 알고(`CloseChannel`) 그 채널에 서 있던 사람의 계정 lease를 반납하며 연결을 닫는다. 그러므로 사용자는 곧바로 튕기고, 다시 로그인하면 DB가 말하는 자리에서 선다.

| 죽는 쪽, 시점 | DB의 캐릭터 | 같은 캐릭터의 재입장 | 잃는 것 |
| --- | --- | --- | --- |
| A, commit의 저장 전 | 마지막 주기 저장 값 | A의 lease 만료(마지막 저장 + 20초) 뒤 | 위치·HP 최대 약 5초 |
| A, 저장 뒤 반납 전 | **도착 맵**·좌표 | lease 만료(저장 + 20초) 뒤. 도착 맵에서 선다 | 없음 |
| A, 반납 뒤 | 도착 맵·좌표, lease 없음 | 즉시 | 없음 |
| B, activate 중 `Acquire` 뒤 | 도착 맵, lease는 B의 새 epoch | B의 lease 만료(≤20초) 뒤 | 없음 |
| B, activate 전 | 도착 맵, lease 없음 | 즉시(도착 Field가 다시 떠 있어야 한다) | 없음 |
| Gateway, commit 전 | A가 계속 쥔다(`Transferring`이 켜진 채) | A의 입장 항목이 15초 만료 → 정리 주기가 **현재 위치**(포털 위)로 저장·반납 | 거의 없음 |
| Gateway, commit 뒤 | 도착 맵, lease 없음 | 즉시(DB 쪽). 계정 lease는 20초 TTL | 없음 |
| Gateway, activate 뒤 | B가 쥔 입장 항목이 15초 만료 → 정리 주기가 저장·반납 | 15~16초 뒤 | 거의 없음 |
| DBWorker, commit의 저장 | 저장 실패 → `CancelTransfer`, 제자리 | 영향 없음(전이만 실패) | 없음 |
| DBWorker, 저장은 됐고 반납이 실패 | 도착 맵, lease 남음 | lease 만료(20초) 뒤 | 없음 |

표에서 눈여겨볼 곳이 둘이다. 하나는 **Gateway가 commit 전에 죽는 경우**다. 정리 주기는 `CreateSave()`로 만든 **현재 위치**를 저장한다. 도착지 값이 아니다(전이는 아직 일어나지 않았으므로). 그런데 그 위치는 **포털 위**이므로, 사용자가 다시 로그인하면 입장 직후 같은 포털을 밟은 채 시작해 곧바로 전이가 다시 시작된다. 이상하지는 않은 동작이지만 알고 있어야 하는 모양이다. 또 하나는 **DB의 lease 시한이 곧 재입장 가능 시점**이라는 점이다. 크래시 뒤에 사용자가 다시 들어오는 속도를 정하는 것은 서버가 얼마나 빨리 되살아나느냐가 아니라 lease의 20초다. 이 값을 줄이면 복구는 빨라지지만 일시적으로 멈춘 프로세스(GC, 네트워크 지연)를 죽은 것으로 오판할 위험이 커진다. 27장이 이 트레이드오프를 이어서 다룬다.

### 18.5.6 비정상 종료: 마지막 저장으로 돌아간다

크래시한 Field를 새로 띄우면 월드는 비어 있다. `PlayerState`, 버프, 쿨다운, NPC의 현재 HP는 모두 사라지고 NPC는 스폰 자료에서 다시 만들어진다. **캐릭터가 돌아오는 자리는 `CharacterRuntime`의 마지막 성공 저장**이다. 18.4.4의 그림이 시나리오를 보여 준다.

복구 절차를 단계로 쓰면 이렇다.

1. 사용자가 다시 로그인한다(새 티켓, 새 `AdmissionId`).
2. 새 `Join`이 `Acquire`를 부른다. 죽은 Field의 lease가 남아 있으면(`LeaseExpiresAtUnixMs >= now`) `Busy`로 거절된다. 만료되면 새 주인이 얻고 `OwnerEpoch`가 오른다.
3. 새 `PlayerState`가 DB의 위치·HP·맵으로 만들어진다. 저장된 위치가 막힌 칸이면 그 맵의 스폰으로 옮겨 세운다(`AdmissionRegistry.Join`).
4. 만약 죽은 줄 알았던 프로세스가 사실은 멈춰 있었다가 깨어나 저장을 시도하면, **주인 이름이나 epoch가 달라서** `VersionConflict`로 거절된다. 두 writer가 같은 캐릭터에 쓰는 일은 DB가 막는다.

여기서 이 저장소가 하지 않은 일이 하나 있다. 위의 4번의 낡은 writer는 **자기가 낡았다는 것을 알 방법이 없다.** `VersionConflict`를 받아도 Field는 그 이유를 구분하지 못하고 `SaveFailed()`를 부를 뿐이다. 세션을 끝내는 처리가 없어서 낡은 Field의 캐릭터는 이동이 막힌 채(`MovementBlocked`, 13.8.1) 월드에 남고, 갱신이 끊기면 정리 주기에 걸려 `SaveAndReleaseAsync`가 저장을 다시 시도(실패)하고 반납을 시도한다(반납은 epoch가 달라 아무것도 바꾸지 못한다). 정합성은 지켜지지만 그 캐릭터의 사용자에게 보이는 증상은 "이동이 멈추고 얼마 뒤 튕김"이다.

DB가 오래 멈추는 경우도 비슷하다. 저장 SQL의 `LeaseExpiresAtUnixMs>=@now` 조건 때문에 **DB가 20초 넘게 저장을 받지 못하면 Field가 멀쩡히 살아 있어도 lease가 만료된다.** 그 뒤의 저장은 모두 `VersionConflict`가 되고(만료된 lease로는 저장할 수 없다), Field가 lease를 되찾는 길(재획득, 재조회)은 없다. 10초 뒤에는 `MovementBlocked`가 켜진다(13.8.1). 이것도 SQL과 `PlayerState` 코드에서 도출한 것이고 재현하지 않았다.

### 18.5.7 멱등과 재시도

네트워크는 응답을 잃을 수 있으므로 같은 호출이 두 번 가도 안전한가를 호출마다 따져야 한다. 아래 표의 "실행"은 단위 수준 실험(E1, 가짜 DBWorker)으로 확인한 것이고 나머지는 코드에서 읽었다.

| 호출 | 두 번 부르면 | 확인 | 누가 다시 부르나 |
| --- | --- | --- | --- |
| prepare | 예약을 덮어쓸 뿐이다. 결과 `true` | 실행 | Gateway는 재시도하지 않는다 |
| commit | 두 번째는 `false`(캐릭터가 이미 없다) | 실행 | 재시도하지 않는다 |
| activate | 두 번째는 `InvalidRequest`(예약이 일회용). 예약을 거치지 않고 `JoinAsync`만 두 번 부르면 같은 결과를 돌려준다(`TryGetJoin`, 이 뒷문장은 코드) | 실행(앞부분) | 재시도하지 않는다 |
| cancel | 캐릭터가 있으면 `true`, 이미 풀려 있어도 그대로. 캐릭터가 없으면 `false` | 실행(있는 경우) | 실패 경로에서 한 번만 |
| leave | 없으면 `true`(멱등) | 코드 | Gateway는 한 번, 실패하면 TTL이 받는다 |
| DB acquire | 아니다(같은 주인이어도 `Busy`) | 코드 | DBWorker 안에서 3회 |
| DB save | **같은 요청 번호**면 영수증이 같은 결과를 재생한다 | DB 계약 검사, 단위 테스트 | DBWorker 안에서 3회. Field는 결과를 모르면(`DatabaseFailure`·`Overloaded`) **같은 저장을 같은 번호로** 다음 저장 앞에 먼저 다시 보낸다 |
| DB release | 멱등(영향 행 0도 성공) | DB 계약 검사 | 없음 |

"누가 다시 부르나" 칸이 거의 비어 있다는 것이 요점이다. **Gateway는 전이의 어떤 호출도 재시도하지 않는다.** 재시도 없이 실패를 TTL과 정리 주기가 받아 준다는 것이 이 저장소의 전략이고, 그래서 재시도가 안전한가보다 **재시도하지 않을 때 어디서 멈추는가**가 중요해진다. 그 답이 18.5.3~18.5.5의 절들이다.

그 전략이 한 곳에서 새는 것을 실험으로 찾았고 지금은 고쳤다(아래 "지금"). 다음은 **고치기 전**의 실험이다. 저장은 DBWorker 안에서는 영수증으로 멱등이지만, Field는 같은 저장을 같은 요청 번호로 다시 보내지 않았다(예전 `RequestId = Guid.NewGuid()`). DB는 저장을 **커밋했는데 응답이 Field에 닿지 못한** 경우를 생각해 보자. DB의 `StateVersion`은 2가 되었는데 Field는 실패로 알고 자기 버전을 1로 둔다. 다음 저장은 `ExpectedVersion=1`로 나가고 `StateVersion=@version` 조건에서 거절된다. 이것을 가짜 DBWorker로 재현했다(E3). 첫 저장의 응답을 잃게 한 뒤 5초 주기를 네 번 돌렸다.

```text
시작: Field의 StateVersion=1
주기 1 뒤: Field의 StateVersion=1, MovementBlocked=False, 저장 시도=1
주기 2 뒤: Field의 StateVersion=1, MovementBlocked=True, 저장 시도=2
주기 3 뒤: Field의 StateVersion=1, MovementBlocked=True, 저장 시도=3
주기 4 뒤: Field의 StateVersion=1, MovementBlocked=True, 저장 시도=4
퇴장 = True, 반납=1
  DB: save#1 expected=1 -> db version 2 map=1 x=1312
  DB: save#2 expected=1 db=2 -> VersionConflict
  DB: save#3 expected=1 db=2 -> VersionConflict
  DB: save#4 expected=1 db=2 -> VersionConflict
  DB: save#5 expected=1 db=2 -> VersionConflict
  DB: release#1 ok
```
*실행 결과(집필 중 단위 수준 실험 E3, 가짜 DBWorker. 첫 저장은 DB에 반영했지만 응답은 `DatabaseFailure`로 돌려주게 한 것이다)*

읽을 곳은 넷이다.

1. **Field의 버전은 영영 1이다.** 이후의 모든 저장(2~4번)이 `VersionConflict`로 실패한다. Field가 자기 버전을 DB에서 다시 읽어 맞추는 코드가 없기 때문이다.
2. **두 번째 주기 뒤에 이동이 막힌다**(`MovementBlocked=True`). 마지막 성공 저장 이후 10초가 지났다는 13장의 규칙이다. 그 상태는 풀리지 않는다.
3. **퇴장도 마지막 저장은 못 한다**(`save#5` 충돌). 그러나 `release#1`은 나간다. 정합성은 지켜지고 그 세션의 5번 저장(마지막 주기 저장 이후의 진행)은 잃는다. 사용자가 보는 것은 "한 번의 불운한 응답 유실 뒤 이동이 막힌다"이다.
4. **이 실험은 가짜 DB 핸들러가 "반영하고 실패로 답한다"를 흉내 낸 것이다.** 실제 DBWorker에서 저장의 응답이 Field에 닿지 못하는 일이 얼마나 일어나는지는 재 보지 않았다. 3초 시간 초과(`FieldServer/Program.cs`의 DbWorker `HttpClient`)와 DBWorker의 지연이 겹치면 가능하다고 읽을 뿐이다.

`docs/single-writer-and-consistency.md`는 같은 상황의 대응을 "충돌을 받은 쪽은 자기 사본으로 덮지 말고 재조회하거나 세션을 종료해야 한다"고 쓴다. 고치기 전 코드는 덮어쓰지는 않지만 재조회도 종료도 하지 않았다.

**지금.** 가장 작은 수정, 곧 **같은 요청 번호로 저장을 다시 보내는 것**을 넣었다. DBWorker의 영수증이 첫 번째 결과(새 버전 포함)를 그대로 재생하므로 Field가 버전을 따라잡는다. 이미 있는 장치를 쓰는 길이다.

- `PlayerSave`가 `RequestId`를 들고 다닌다. `PlayerState.CreateSave`가 저장마다 한 번 만든다.
- 저장이 `DatabaseFailure`·`Overloaded`(응답을 못 받았거나 DB가 결과를 정해 주지 못함)로 끝나면 Field가 그 저장을 `PlayerState.UnconfirmedSave`로 기억한다(`FieldRuntime.SendSaveAsync`).
- 다음 저장(주기 저장, 퇴장 저장, 전이 commit의 저장 모두 같은 `SendSaveAsync`를 지난다)은 새 저장보다 **먼저 기억한 저장을 같은 번호·같은 내용으로** 보낸다. DB가 이미 반영했다면 영수증이 새 `StateVersion`을 돌려주어 Field가 받아들이고(`AdoptSavedVersion`), 그 버전으로 새 저장이 나간다. 반영되지 않았다면 이제 반영되고 새 저장이 이어진다. 같은 번호에 **내용이 다르면** 영수증이 `RequestConflict`로 거절하므로 반드시 같은 내용을 다시 보낸다(새 위치로 덮어쓴 저장을 같은 번호로 보내지 않는다).
- 다시 보낸 저장도 결과를 모르면 새 저장을 보내지 않고 이번 주기를 실패로 센다(`SaveFailed`). 버전 충돌처럼 확정적으로 거절되면 기억을 버리고 새 저장으로 넘어간다.

같은 실험 E3를 단위 테스트로 저장소에 넣었다(`tests/UnitTests/FieldRuntimeSaveReplayTests.cs`). 가짜 핸들러가 첫 저장을 반영하되 응답은 `DatabaseFailure`로 돌려주고 같은 `RequestId`의 재전송에는 첫 결과를 재생한다. 퇴장을 부르면 저장 버전이 `[1, 1, 2]`로 나간다. 1번은 응답이 유실된 저장, 2번은 같은 번호의 재전송(영수증이 버전 2를 알려 준다), 3번은 그 버전으로 나가는 새 저장이고, 모두 성공해 DB 버전이 3이 되고 반납이 한 번 나간다. 고치기 전에는 같은 상황에서 이후 모든 저장이 `VersionConflict`였다.

한계가 둘 있다. 이 검증은 가짜 DB 핸들러이고 실제 DBWorker에서 저장 응답이 얼마나 유실되는지는 재 보지 않았다. 또 기억은 Field 메모리에만 있어, 응답이 유실된 직후 Field 프로세스가 죽으면 새 프로세스는 DB의 새 버전을 입장 때 `acquire`로 읽으므로 문제가 없고(입장은 DB의 `StateVersion`을 가져온다) 마지막 5초의 진행만 잃는다.

### 18.5.8 전이 중 세션이 끝나면

**회귀로 있었던 문제.** 최근 커밋(`b0c0135`)의 설명이 "맵·채널 전이 중 lease 갱신이 떠나온 Field의 `없음` 응답으로 세션을 닫던 경쟁 수정"이라고 적었다. 문제는 이렇게 생겼다. Gateway는 5초마다 자기가 쥔 모든 입장을 Field에 갱신한다. 그 타이머는 전이와 **무관하게** 돈다.

```mermaid
sequenceDiagram
  autonumber
  participant T as 갱신 타이머
  participant G as TransferAsync
  participant A as Field A (출발)
  participant B as Field B (도착)
  G->>A: commit (저장, 반납, 등록소에서 제거)
  A-->>G: ok
  T->>A: renew (이 입장 아직 살아 있나?)
  A-->>T: Missing (이미 넘겼다)
  Note over T: 수정 전: 없으니 세션을 닫는다<br/>계정 lease도 반납한다
  G->>B: activate
  B-->>G: ok
  Note over G: 세션은 이미 닫혔다<br/>이동하던 사람이 튕겼다
```

commit이 끝난 뒤 activate가 끝나기 전의 **100~200ms** 사이에 갱신 타이머가 출발 Field에 `renew`를 보내면 출발 Field는 "그 입장 없음"이라고 답하고, 옛 코드는 그것을 "Field가 이 입장을 잃었다"로 읽어 세션을 닫았다. 5초에 한 번 열리는 100~200ms의 틈이므로 가끔만(약 2~4%의 전이에서) 일어나고 경고 로그도 없었다(`docs/lessons-learned.md`의 표에 "포털·채널 이동 중 가끔 연결이 끊긴다"로 적혀 있다). 이 확률은 틈의 길이와 갱신 주기에서 계산한 것이고 재 보지 않았다. 수정은 두 줄의 조건이다.

```csharp
        foreach (var item in routeGroup.Where(item => result.MissingAdmissionIds.Contains(item.Value.AdmissionId)))
        {
            // 전이 중이거나 이미 다른 Field 로 옮겨 갔으면 떠나온 Field 에 없는 것이 정상이다. 끊으면 이동하던 사람이 튕긴다.
            if (_transferring.ContainsKey(item.Key) || !_active.TryRemove(item)) continue;
            _tokens.Release(item.Value.User.AccountId, item.Value.User.AccountOwnerToken);
            _connections.Close(item.Key);
        }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:809-815`*

- **812행** 앞의 조건 `_transferring.ContainsKey(item.Key)`는 18.3.3에서 본 그 사전이다. 이 세션이 전이 중이면 "없음"은 정상이므로 건너뛴다.
- **812행** 뒤의 조건 `!_active.TryRemove(item)`은 `KeyValuePair`를 받는 `TryRemove`다. **키와 값이 모두 같을 때만** 지운다. 이 갱신이 시작된 뒤 전이가 끝나 `_active`의 값이 새 경로(`moved`)로 바뀌었다면 값이 다르므로 지우지 않고 건너뛴다. 전이가 이미 끝난 세션을 낡은 값으로 닫는 일을 막는 조건이다.
- **813~814행** 둘 다 통과한 세션만, 곧 진짜로 Field에서 사라진 세션만 계정 lease를 반납하고 연결을 닫는다.

이 수정은 **세션이 전이 중에 정상적으로 살아 있는 경우**를 고쳤다. 반대편인 **세션이 전이 중에 끊기는 경우**는 다른 코드가 맡는다. 연결이 끊기면 `Disconnected`가 불린다.

```csharp
    public void Disconnected(string sessionId)
    {
        if (_pending.TryRemove(sessionId, out var pending)) { EnqueueLeave(pending); return; }
        if (!_active.TryRemove(sessionId, out var command)) return;
        if (_options.ResumeGraceSeconds <= 0 || command.ResumeToken.Length == 0)
        {
            EnqueueLeave(command);
            return;
        }
        _detached[command.ResumeToken] = new DetachedAdmission(command, _time.GetTimestamp());
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:213-223`*

`_active.TryRemove`는 세션의 **현재** 입장(옛 경로)을 꺼내 재개 유예 명단(`_detached`)에 넣거나 즉시 `Leave`한다. 그런데 전이는 이 사실을 모르고 계속 간다. `TransferAsync`에는 전이 도중에 세션이 사라졌는지 다시 보는 곳이 612행의 `TryUpdate` 하나뿐이다. 그래서 끊긴 세션의 전이는 **끝까지 진행된다.** 코드에서 읽은 결과는 이렇다.

| 끊기는 시점 | 일어나는 일 |
| --- | --- |
| prepare 전·후, commit 전 | 전이는 그대로 진행된다. commit이 끝나면 DB는 도착지, 출발 Field에는 캐릭터가 없다 |
| commit 뒤 | 같다. 그리고 activate까지 가서 도착 Field가 캐릭터를 세운다 |
| 어느 경우든 612행 | `_active.TryUpdate`가 `false`라 조용히 끝난다. 도착 Field의 캐릭터는 **아무 Gateway도 갱신해 주지 않는** 고아다 |
| 그 뒤 | `_detached`에는 **옛 경로**(출발 Field)의 입장이 있어 `MaintainDetached`가 출발 Field에 갱신을 시도하고 "없음"을 받아 `ReleaseDetached`로 정리한다. 도착 Field의 고아는 15초 만료 정리가 저장·반납한다 |

결국 모든 것이 정리되지만 **고아가 15초 동안 월드에 서 있다**는 점이 남는다. 그동안 그 캐릭터는 다른 사용자의 눈에 보이고 맞을 수도 있다. 사용자가 재개 토큰으로 60초 안에 돌아오면 `TryBeginResume`이 옛 경로(출발 Field)로 재개를 시도해 실패한다. 이 장면은 코드에서 도출한 것이고 서버를 띄워 확인하지 않았다. 고치는 방법은 `TransferAsync`의 마지막(612행)에서 "세션이 이미 없다"를 확인하고 도착 Field에 `Leave`를 보내는 것이다.

### 18.5.9 실험: 목적지 Field가 없을 때, 그리고 응답 없는 거절

18.3.3에서 포털의 도착 Field를 찾지 못하면 cancel 없이 조용히 돌아간다고 읽었다. 이것이 사실인지 서버를 띄워 확인했다. 방법은 이렇다. 15개 프로세스를 띄운 뒤 **맵 2를 맡은 Field 둘을 먼저 내린다.** 맵 2는 인스턴스 맵이라 채널을 Redis의 자리 배정에서 받는데, 맡은 Field가 없으면 `ResolveChannel`이 0을 돌려준다. 그 상태에서 종단 검사의 클라이언트 코드(`EndToEndChecks`의 세션 헬퍼를 복사해 이 실험용으로 고친 임시 프로그램, 저장소에는 넣지 않았다)로 맵 1에 입장해 포털까지 걸어가고, 이동 입력을 더 보내고, 채널 변경을 요청했다.

```text
PROBE start Map=1 Self=(1312,896)
PROBE no MapChanged within 10 s (map 2 has no Field)
PROBE standing  Map=1 Self=(2209,1325) lastSeq=45
PROBE after 2 s of moving west  Self=(2209,1325) lastSeq=45 sent=71
PROBE ChangeChannel(2): no ChannelChangeResponse within 10 s
```
*실행 결과(집필 중 실행, 2026-10-22. `lastSeq`는 서버가 처리한 마지막 입력 번호, `sent`는 클라이언트가 보낸 마지막 입력 번호)*

읽는 순서는 이렇다.

1. **사람이 포털 위(2209, 1325)에 선 채 움직이지 않는다.** 서쪽으로 2초간 입력을 보냈는데(`sent=71`) 서버가 처리한 마지막 번호는 45에서 그대로이고 좌표도 같다. 서버가 입력을 **무시**하고 있다. `Transferring`이 켜진 `PlayerState`는 입력을 거절한다(`PlayerState.cs:133`). 이 실행에서 도착 Field가 하나도 없었으므로 `MapChanged`도 오지 않았다.
2. **어느 Field의 로그에도 `transfer/prepare`, `commit`, `cancel` 요청이 한 줄도 없다.** 이 실행에서 Field들의 `HTTP POST /internal/field/transfer/` 로그는 0줄이었다. Gateway가 `prepare`조차 부르지 않고 579~584행에서 돌아갔다는 증거다. 그러므로 출발 Field에 cancel도 가지 않았다.
3. **DB에는 포털 위의 위치가 그대로다.** 이 실험의 마지막에 서버를 정상 종료(순서대로 기다리며)하자 Gateway가 퇴장을 보내 정상 저장됐고, `CharacterRuntime`은 `MapId=1, PositionX=2209, PositionY=1325, StateVersion=9, OwnerEpoch=1, OwnerId=NULL`이었다. `Transferring`은 메모리의 플래그라 저장되지 않으므로 다시 로그인하면 이 자리에서 시작한다. 그 도착 Field가 그때까지 돌아와 있다면 곧바로 전이가 다시 시작된다.
4. **마지막 줄은 다른 문제다.** 채널 변경 요청에 응답이 오지 않았다. 아래에서 따로 본다.

이 첫 실험의 결론은 이렇다. **도착 Field가 없는 포털을 밟으면 캐릭터가 그 자리에 얼어붙고, 연결이 끊어지거나 서버가 내려갈 때까지 풀리지 않는다.** 원인은 579~584행 한 곳이 아니다. 같은 증상을 만드는 길이 코드에 네 곳 있다.

> **고침 (2026-10-23)**: 네 길을 이렇게 막았다. (1) 도착 Field를 모르는 포털은 Gateway `TransferAsync`가 `Portal target has no Field` 경고를 남기고 출발 Field에 cancel을 보낸다. (2) 공개 `TransferAsync`가 내부 호출의 예외를 잡아 cancel을 보낸 뒤 다시 던진다(이미 commit됐다면 cancel은 대상이 없어 아무 일도 하지 않는다). (3) 첫 가드(낡은 요청)는 그대로 둔다. 그 요청의 세션은 이미 바뀌었고 출발 Field의 항목도 같이 사라졌다고 보기 때문이다. (4) Field `TakeTransfers`가 5초 안에 가져가지 않아 버린 요청의 캐릭터는 `Transferring`을 끈다. 취소된 직후 포털 위에서 곧바로 전이를 다시 시작해 Gateway를 두드리지 않도록 `PlayerState.PortalRetryNotBefore`로 3초 쉰다. 도착 Field가 돌아오면 3초 안에 다시 전이된다. 서버를 띄운 실험으로 다시 확인하지는 못했다.

| 길 | 어디서 | 왜 cancel이 안 가나 |
| --- | --- | --- |
| 도착 `(맵, 채널)`의 Field를 모른다 | `TransferAsync` 579~584행(포털) | 포털은 "알릴 상대가 없다"며 `return`만 한다 |
| prepare 호출이 예외로 끝난다 | 595행 | `PostOkAsync`가 예외를 잡지 않아 596~599행의 cancel을 지나친다 |
| 맨 앞의 가드가 걸린다 | 565~567행 | 낡은 요청이라고 보고 조용히 돌아가는데, Field는 그 사실을 모른다 |
| 주인 Gateway가 5초 안에 가져가지 않는다 | `TakeTransfers` 1025행 | 요청을 버리지만 켠 플래그는 그대로다 |

넷째 길은 Field 쪽에서 직접 실험했다(E6). 요청을 다른 Gateway만 가져가게 하고 시간을 흘렸다.

```text
틱 직후: Transferring=True
… (1~5초: 다른 Gateway가 가져간 전이 요청=0, 버려진 항목 누계=0)
6초: 다른 Gateway가 가져간 전이 요청=0, 버려진 항목 누계=5, Transferring=True
그 뒤 틱: Transferring=True (아무도 끄지 않는다)
뒤늦게 진짜 주인 Gateway가 가져가 보니: 전이 요청=0, 패킷=4
```
*실행 결과(집필 중 단위 수준 실험 E6. 버려진 5는 전이 요청 1건과 같은 큐 순환 안의 시야 패킷 4건으로 읽는다)*

5초가 지나면 요청은 사라지고 `Transferring`은 켜진 채다. 이 길은 주인 Gateway가 영영 돌아오지 않는 경우이고 그때는 어차피 15초 뒤 만료 정리가 캐릭터를 거두므로 가장 덜 위험하다. 첫째·둘째 길은 Gateway가 **살아 있는데** 도착 Field만 없는 경우이고, 이쪽은 정리 주기가 구해 주지 않는다. Gateway가 계속 갱신하므로 입장 항목이 만료되지 않기 때문이다. 배포 중에 맵 하나의 Field를 잠시 내리거나 한 Field가 크래시하는 순간, 그 맵으로 가는 포털 앞의 사람들이 얼어붙는 장면이 가능하다는 뜻이다. 고치는 방법은 단순하다. `TransferAsync` 전체를 `try`로 감싸 **"세 단계가 끝까지 성공하지 못했고 commit도 못 했다면 cancel을 보낸다"**를 한 곳에 두는 것이다. 지금은 cancel을 보내는 자리가 사건마다 따로 흩어져 있어서 빠진 곳이 생겼다.

**둘째 실험은 마지막 줄이다.** 얼어붙은 상태에서 채널 변경을 요청하니 응답이 오지 않았다. Field는 분명히 `Busy`(3)를 답하게 되어 있다(`ChangeChannelAsync` 230행). 이것을 단위 수준에서 확인했다(E4). 전이 중인 캐릭터에게 `ChannelChangeRequest`를 보내고 Field가 Gateway로 내보낼 패킷을 꺼내 보았다.

```text
Field가 Gateway로 내보낼 패킷: EntityEnter
Field가 Gateway로 내보낼 패킷: EntityDelta
Field가 Gateway로 내보낼 패킷: CharacterProgress
Field가 Gateway로 내보낼 패킷: EntityDelta
Field가 Gateway로 내보낼 패킷: ChannelChangeResponse
  ChannelChangeResponse Result=3 (3=Busy), ChannelId=1
```
*실행 결과(집필 중 단위 수준 실험 E4)*

Field는 `Busy` 응답을 만들었다. 그런데 클라이언트에는 오지 않았다. Gateway가 Field에서 온 패킷을 클라이언트로 내보낼 때 **허용 목록**(`ForwardableToClient`, 10장·11장에서 본 "말없이 버려지는" 사건의 그 목록)에 있는 것만 통과시키는데, 그 목록에 `ChannelChangeResponse`가 없다.

```csharp
    private static readonly HashSet<ushort> ForwardableToClient =
    [
        (ushort)PacketId.EntityEnter, (ushort)PacketId.EntityDelta, (ushort)PacketId.EntityLeave,
        (ushort)PacketId.MapChanged, (ushort)PacketId.EquipmentInventoryResponse, (ushort)PacketId.ChangeEquipmentResponse,
        (ushort)PacketId.AppearanceChanged, (ushort)PacketId.SkillListResponse, (ushort)PacketId.SkillUsed,
        (ushort)PacketId.PlayerDied, (ushort)PacketId.PlayerRevived, (ushort)PacketId.CharacterProgress,
        (ushort)PacketId.NpcKilled, (ushort)PacketId.DiscardItemResponse,
        // 6단계 콘텐츠.
        (ushort)PacketId.ShopCommandResponse, (ushort)PacketId.MailListResponse, (ushort)PacketId.MailClaimResponse,
        (ushort)PacketId.QuestListResponse, (ushort)PacketId.QuestCommandResponse, (ushort)PacketId.TradeStateNotice,
    ];
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:183-193`*

목록의 20개 항목 가운데 `ChannelChangeResponse`는 없다. 232행의 검사(`if (!ForwardableToClient.Contains(...)) continue;`)는 **지표도 로그도 남기지 않고** 건너뛴다. 앞서 본 226~231행의 `ForwardDropped`와 달리 이 줄에는 세는 곳이 없다. 이 목록을 고정하는 단위 테스트(`ForwardAllowlistTests`)는 기대 목록을 코드와 똑같이 20개로 적어 두었으므로 **누락을 잡지 못하고 오히려 고정한다.** 결과적으로 `ChannelChangeResponse` 가운데 **Gateway가 직접 만든 것**(`ChannelNotFound`, `Failed`, `None`; 18.3.8의 `ReplyChannelChange`)만 클라이언트에 닿고, **Field가 만든 것**(`Busy`, `InvalidRequest`, `NotAllowedHere`, 큐가 가득 찬 `Failed`)은 닿지 않는다. 사용자가 채널 변경 단추를 눌렀는데 아무 일도 일어나지 않는 이유가 이것일 수 있다. 종단 검사가 정상 성공 경로와 없는 채널(Gateway가 직접 거절)만 시험하므로 이 누락을 지나친다. 그리고 TestClient(`GatewayClient.cs:459`)에는 이 응답을 처리하는 분기가 있어서, 클라이언트는 응답을 **받으면 쓰도록** 만들어져 있다.

> **고침 (2026-10-23)**: `ForwardableToClient`에 `ChannelChangeResponse`를 더하고 `ForwardAllowlistTests`의 기대 목록도 21개로 고쳤다. 테스트가 코드를 베낀 목록이라는 한계는 그대로다. 이 테스트는 "허용 목록을 바꿀 때 이 파일도 같이 고친다"는 의식을 강제할 뿐 누락 자체를 찾지는 못한다.

---

## 18.6 상용에서 더 하는 일

이 저장소의 목표는 상용 품질이다. 그 기준으로 이 장의 내용을 보면 "구조는 갖췄고 빈 곳이 있다"가 정확한 평가다. 구조(DB 정본, 단일 writer lease, prepare/commit/activate, TTL 안전망)는 상용에서도 같은 모양이다. 상용이 더 하는 일은 대부분 **구조 위에 빠진 곳을 메우고 지켜보는 장치를 다는 것**이다. 이 장에서 찾은 빈 곳과 하나씩 짝지으면 다음과 같다.

| 상용이 더 하는 일 | 이 저장소에서 빠진 곳 |
| --- | --- |
| **전이 한 건의 상태를 내구 저장소에 적는다.** `Prepared`, `Committed`, `Activated`를 Redis나 DB에 한 줄로 적고, 조정자가 죽으면 복구 작업이 `Committed`에서 멈춘 건을 이어서 끝낸다 | 상태는 Gateway의 `ConcurrentDictionary`(`_transferring`)와 Field의 불리언(`Transferring`)뿐이다. Gateway가 죽으면 정리는 TTL에 맡긴다 |
| **모든 종료 경로에서 cancel을 보낸다.** 예외, 시간 초과, 조기 `return`을 한 곳(`finally`)에서 처리한다 | cancel을 부르는 자리가 사건마다 흩어져 있고 넷은 빠졌다(18.5.9) |
| **호출을 같은 `TransferId`로 재시도한다.** 이를 위해 commit과 activate가 "두 번째 호출"에 "이미 끝났다"를 구분해서 답한다 | 재시도가 없고 commit의 두 번째 호출은 그냥 `false`다 |
| **자리를 prepare에서 센다.** 예약도 정원에 포함한다 | 예약은 정원을 차지하지 않는다 |
| **포털 거절에 쿨다운을 둔다.** 같은 포털을 다시 시도하기 전에 기다리고, 사용자에게 "지금 들어갈 수 없다"를 알린다 | 거절된 사람이 포털 위에 있으면 매 틱 다시 시작한다 |
| **저장을 같은 요청 번호로 재전송한다.** 응답 유실 뒤에도 Field의 버전이 DB를 따라잡는다. 충돌의 원인(낡은 epoch, 만료, 낡은 버전)을 구분해 세션을 정리한다 | **재전송은 한다**(`SendSaveAsync`). 충돌의 원인 구분은 없다. `VersionConflict`는 한 코드다 |
| **lease 만료 임박을 경보한다.** 저장 성공이 N초 끊기면 알람을 울린다 | `field.save.failed`와 `field.leave.save_failed` 지표가 있지만 lease 잔여 시간 지표는 없다 |
| **종료는 순위 단위로 기다린다.** 같은 순위가 모두 끝난 뒤 다음 순위에 요청한다. 인원이 많으면 병렬로 저장하되 DB 레인 한도 안에서 한다 | 요청만 순서대로 보내고 기다리지 않는다. Field의 `DrainAsync`는 순차다 |
| **전이·채널 변경·퇴장의 지표와 로그를 모은다.** 성공률, 단계별 지연, cancel 수, 얼어붙은 캐릭터(전이 중 상태 시간이 길다) 수 | 요청 로그와 일반 지표만 있다. 전이 전용 지표는 없다 |
| **위치 손실을 줄여야 한다면 저널을 둔다.** 5초 손실이 용납되지 않는 게임이면 위치 변화를 로컬 디스크나 Redis 스트림에 짧은 주기로 적고 크래시 뒤에 재생한다 | 메모리 값을 5초마다 DB에 쓸 뿐이다 |
| **전이 중 프로세스를 죽이는 시험을 자동화한다.** 단계마다 kill을 주입하고 "잃는 것이 없다"를 검사한다 | 정상 경로의 종단 검사와 Field 링크 끊김·Gateway 강제 종료 검사만 있다 |

운영 수단으로는 얼어붙은 사람을 구하는 길이 필요하다. 이 저장소에는 `/ops/kick`(강제 접속 종료)이 있고, Kick은 `BeginLeave`와 같은 길을 타므로 얼어붙은 캐릭터도 정상 저장되고 풀린다. 그 점이 있어서 18.5.9의 얼어붙기가 "치명"이 아니라 "운영 개입이 필요한" 정도로 평가된다. 코드로 도출한 것이고 실행으로 확인하지는 않았다(`FieldAdmissionProcessor.Kick`이 `BeginLeave`를 부른다, 405행).

---

## 18.7 이 저장소가 단순화한 것과 못 한 것

### 18.7.1 학습용으로 단순화했거나 하지 못한 것

- **전이를 한 건씩 기록하지 않는다.** 조정자(Gateway)가 죽으면 전이는 "그냥 사라진다". 그 뒤 일관성은 TTL과 정리 주기와 DB의 정본이 맞춘다. 학습용으로는 읽기 쉬운 선택이지만 상용에서는 복구 작업이 필요하다(18.6).
- **호출을 재시도하지 않는다.** 한 번 실패하면 그것으로 끝이다. 재시도가 없으니 멱등성 문제도 드러나지 않는다.
- **전이 전용 지표가 없다.** 단서는 `field.queue.dropped`(전이 요청 큐의 항목 버림), `field.save.failed`, `field.leave.save_failed`, `ForwardDropped`뿐이다. 얼어붙은 캐릭터를 알리는 지표는 없다.
- **저장 정책은 두 층이다.** 위치·HP는 write-behind 5초, 소유물은 즉시 트랜잭션이다. 손실 한도(최대 한 주기)를 문서화했지만 줄이는 장치(저널)는 없다.
- **Field의 `Dirty` 플래그를 쓰지 않는다.** 위치가 하나도 안 바뀐 캐릭터도 5초마다 저장한다. 이 저장이 lease의 박동을 겸하므로 일부러 그렇게 되었을 수 있으나 코드에 그 의도가 적혀 있지는 않다(13장).
- **만료 정리와 종료 저장이 순차다.** 인원과 DB 지연의 곱이 시한 안에 들어와야 한다.

### 18.7.2 코드와 실험에서 찾은 약점

각 항목의 근거를 **실행**(서버를 띄워 확인), **단위 실험**(저장소 밖의 실험 프로젝트로 `FieldRuntime`을 직접 구동), **코드**(읽어서 도출, 재현하지 않음)로 구분했다.

| # | 위치 | 약점 | 영향 | 근거 |
| ---: | --- | --- | --- | --- |
| 1 | `FieldAdmissionProcessor.cs:579-584, 565-567, 595` / `FieldRuntime.cs:1025` | 포털에서 도착 Field가 없거나 prepare가 예외로 끝나면 **cancel이 가지 않아** 출발지 `Transferring`이 켜진 채 남는다 | 캐릭터가 포털 위에서 얼어붙는다. 연결이 끊기거나 정상 종료, `/ops/kick`이 있어야 풀린다 | **실행**(18.5.9), 큐 버림 길은 **단위 실험** |
| 2 | `FieldGameConnectionManager.cs:183-193, 232` | Field가 만든 `ChannelChangeResponse`(`Busy`·`InvalidRequest`·`NotAllowedHere`·큐 가득 `Failed`)가 허용 목록에 없어 **조용히 버려진다**. 세는 곳도 없다 | 채널 변경 단추를 눌러도 아무 반응이 없다 | **단위 실험**(Field가 응답을 만든다), **실행**(클라이언트에 응답이 오지 않는다) |
| 3 | `tools/local/Stop-Servers.ps1:41-84` (배포용 `tools/deploy/Stop-Deployment.ps1:61-91`은 고침) | 로컬 스크립트는 종료 요청을 순위대로 **보내기만** 하고 각 순위가 끝나길 기다리지 않는다. 배포 스크립트는 프로세스마다 끝나길 기다리도록 고쳐졌다. Field의 마지막 저장이 DBWorker가 닫힌 뒤에 시도되어 실패한다 | 정상 종료인데 접속자의 마지막 저장을 잃는다(`Failed=1`) | **실행**(2회, 같은 결과). 새 연결 거절은 **실행**, 그 이후 세부 경로는 추정 |
| 4 | `FieldRuntime.cs:1113` | commit의 `ReleaseAsync` 결과를 무시한다 | 반납이 실패하면 lease가 남아 activate가 `Busy`로 실패하고 사람이 튕긴다 | **단위 실험**(가짜 DB) |
| 5 | `DbWorkerClient.cs:15-16`, `PlayerState.SaveFailed` | 저장이 DB에는 반영됐는데 응답이 유실되면 Field의 `StateVersion`이 DB보다 낡아 **이후 저장이 영구히 `VersionConflict`**다 | 이동이 막히고(10초 뒤) 마지막 저장을 잃는다 | **단위 실험**(가짜 DB가 "반영하고 실패로 답함"을 흉내) |
| 6 | `FieldAdmissionProcessor.cs:369-374` | 갱신이 실패하면 무조건 "다른 Gateway가 이어받았다"로 읽는다 | Gateway 종료 중 Field가 먼저 HTTP를 닫으면 `Leave`를 보내지 않는다 | **실행**(로그 문구) |
| 7 | `FieldAdmissionProcessor.cs:610` | activate가 실패 응답을 받으면 연결을 닫지만 계정 lease는 반납하지 않는다(갱신 경로와 다르다) | 같은 계정이 최대 20초 다시 로그인하지 못한다 | **코드** |
| 8 | `FieldAdmissionProcessor.cs:612` | 전이 중 세션이 끊기면 도착 Field의 캐릭터를 아무도 정리하지 않는다 | 고아가 15초 월드에 남는다. 재개는 실패한다 | **코드** |
| 9 | `FieldRuntime.cs:1327-1334`, `FieldAdmissionProcessor.cs:595-600` | 포털 거절 뒤 같은 포털 위에서 매 틱 같은 전이를 다시 시작한다. 쿨다운이 없다 | 도착지가 막혀 있는 동안 전이 요청이 반복된다 | **코드** |
| 10 | `FieldRuntime.cs:1074` | prepare가 정원에 예약을 세지 않는다 | 동시에 몰리면 정원을 넘겨 예약되고 activate에서 `Full`이 된다 | **코드** |
| 11 | `FieldAdmissionProcessor.cs:650-652` | `Leave`가 예외를 던지면 계정 lease 반납과 오프라인 표시를 건너뛴다 | 같은 계정이 최대 20초 막힌다 | **코드** |
| 12 | `CharacterRepository.cs:193` | DB가 20초 넘게 저장을 못 받으면 살아 있는 Field도 lease를 잃고, Field가 되찾는 길이 없다 | 그 Field의 캐릭터들이 저장 불능, 이동 차단이 된다 | **코드**(SQL의 조건) |
| 13 | `CharacterRepository.cs:193-194` | 저장 실패 이유 넷(주인, epoch, 버전, 시한)을 `VersionConflict` 하나로 답한다 | 낡은 writer가 자신이 낡았음을 알 수 없다 | **코드** |
| 14 | `ImplementationChecks/DatabaseContractVerification.cs:751-782` | 낡은 writer와 새 writer의 주인 이름이 다르다. 전이에서 실제로 쓰는 **같은 이름, 다른 epoch** 경우를 고정하는 검사가 없다 | SQL의 `OwnerEpoch=@epoch`가 지키지만 검사로는 증명되지 않는다 | **코드** |
| 15 | `FieldRuntime.cs:1109-1112` | commit이 `_savesInFlight`를 꺼낸 뒤에도 틱이 이 캐릭터의 주기 저장을 새로 시작할 수 있다(전이 중에도 저장 대상이다). 새 주기 저장이 먼저 DB에 닿으면 commit의 저장이 `VersionConflict`로 실패한다 | 드물게 전이가 실패한다(포털은 자동 재시도, 채널 변경은 `Failed`가 닿지 않으므로 무반응) | **코드**(재현하지 않음) |

15번은 한 줄을 더 설명한다. `LeaveAsync`는 `_registry.Leave`(월드에서 제거)와 `_savesInFlight.Remove`를 **같은 루프 명령 안에서** 하므로 그 뒤로 새 주기 저장이 시작될 수 없다. commit은 캐릭터를 월드에 둔 채 저장 Task만 꺼내므로(1095~1101행) 그 사이에 `CollectDueSaves`가 새 저장을 시작할 수 있다. 그 저장이 commit의 저장보다 먼저 DB에 닿으면 `StateVersion`이 올라 commit의 저장은 `ExpectedVersion`이 낡아 거절된다. 이 창은 몇 틱(수십~백 ms)이고 주기가 5초이므로 확률은 1~2% 수준일 것이다(계산한 추정, 재 보지 않았다).

### 18.7.3 문서와 코드의 불일치

| 문서 | 문서의 내용 | 코드·실행 |
| --- | --- | --- |
| [세션 수명](../part3-entry/ch11-session-lifecycle.md) | `AdmissionCleanupService`는 "확정되지 않은 입장 예약을 정리한다" | 실제로는 **갱신이 15초 끊긴 입장을 저장·반납**하고 쓰이지 않은 **전이 예약**을 지운다(`CleanExpiredAsync`). 입장에는 예약 단계가 없다(10장이 지적한 것과 같은 표현) |
| [단일 writer와 일관성](../part6-concurrency/ch27-single-writer-lease-epoch.md) | 저장 정책 표에 "위치·경험치 5초 write-behind" | 경험치는 보상 트랜잭션이 즉시 쓴다(13장이 지적, 이 장의 18.4.4도 같다) |
| 같은 문서 | 같은 writer의 저장이 겹치면 "충돌을 받은 쪽은 자기 사본으로 덮지 말고 **재조회하거나 세션을 종료**해야 한다" | Field는 덮어쓰지는 않지만 재조회도 종료도 하지 않는다. 이동만 막는다(18.5.7) |
| [운영 런북](../../docs/operations-runbook.md) 2.5절 | "순서가 전부다 … Field의 마지막 저장과 NPC lease 반납이 DBWorker보다 먼저 **끝나야** 한다", 측정 `Field drained. Characters=8 Failed=0` | 로컬 스크립트가 끝나길 **기다리지 않는다**(배포 스크립트는 기다리도록 고쳐졌다). 접속자 1명으로 `Failed=1`이 두 번 나왔다(18.4.6). 문서의 측정 조건은 확인하지 못했다 |
| [아키텍처](../part1-start/ch03-architecture.md)의 "맵 전이" 시퀀스 | 첫 화살표 `S->>G: transfer prepare 요청`, 마지막 `T-->>G: 새 route epoch snapshot`, "준비 단계가 실패하고 source가 아직 세션을 유지할 수 있으면 cancel" | 출발 Field가 보내는 것은 prepare가 아니라 **전이 요청**(`FieldTransferRequest`)이고 prepare는 Gateway가 도착 Field에 부른다. activate의 응답은 snapshot이 아니라 `FieldJoinResponse`(맵·스폰)이며 새 route epoch는 Gateway가 만들어 `MapChanged`에 싣는다. cancel은 commit 실패에서도 가고, 예외로 끝나는 경우에는 가지 않는다 |
| [배압](../part6-concurrency/ch26-actor-queue-backpressure.md) 표 | Field `_transferRequests` 256 — "전이 시작 거절", 실패 효과 "전이 실패" | 포털은 조용히 시작하지 않는다. 채널 변경은 `Failed`를 답하려 하지만 그 응답이 Gateway 허용 목록에서 버려져 **사용자에게는 무반응**이다 |

### 18.7.4 코드와 테스트의 거리

전이와 저장이 어떤 검사에 걸려 있는지 정리했다.

| 대상 | 검사 | 비고 |
| --- | --- | --- |
| 퇴장과 주기 저장의 겹침, 마지막 저장 실패 시 반납 | `FieldRuntimeLeaveTests` 둘 | 단위, 실행해 통과 확인(18.8) |
| 사망 중 저장의 재저장 | `FieldRuntimeUrgentSaveTests` | 단위 |
| 저장 시각의 분산 | `FieldWorldSaveScheduleTests` 셋 | 단위 |
| lease 획득·저장·반납 규칙, 영수증 | `DatabaseContractVerification`(`ImplementationChecks --database-only`) | DB 계약, 실행해 통과 확인(18.4.3) |
| **cancel 하나**, 남의 Gateway 항목의 큐 수명 | `ImplementationChecks`의 `VerifyBoundedQueuesAndTransferCancellationAsync` | 구현 검사. 이 장에서는 실행하지 않았다 |
| 포털 전이 한 번, 채널 변경 한 번(성공), 없는 채널 거절 | `EndToEndChecks` | 종단, 실행해 통과 확인(18.3.9) |
| **prepare·commit·activate**, Gateway의 `TransferAsync` 가드, 갱신 경쟁 수정 | **없음** | 정상 경로만 종단 검사가 지난다 |
| 전이 중 프로세스 크래시, 반납 실패, 응답 유실 | **없음** | 이 장의 단위 실험이 처음이다 |

`b0c0135`가 고친 갱신 경쟁도 그 수정과 함께 들어간 시험이 없다(그 커밋의 변경 파일에 전이·갱신을 다루는 테스트가 없다). 18.5.8의 설명대로 **100~200ms 틈의 경쟁**은 종단 검사가 우연히 맞닥뜨리기 어렵다. 이런 종류의 결함이 `docs/lessons-learned.md`에 "가끔 연결이 끊긴다"로 남은 이유다.

---

## 18.8 직접 해 보기

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. 요약하면 Redis를 띄우고 저장소 루트의 PowerShell(5.1)에서 다음을 실행한다. 이 장의 실행은 Redis를 기본 포트가 아닌 곳(WSL의 6392)에 띄우고 `MMORPG_REDIS`로 알려 주었다.

```powershell
dotnet build MMORPG.slnx -c Debug
$env:MMORPG_REDIS = "127.0.0.1:6392"      # 기본 6379를 쓰면 생략한다
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
```

> **각 실습 제목 옆에 근거를 적었다.** **(실행 확인)**은 집필 중 이 환경에서 직접 돌려 같은 결과를 본 것이다. **(기대값)**은 코드에서 도출한 값이고 실행하지 않았다. 로그의 시각·ID·밀리초는 사람마다 다르게 나온다.

### 실습 1. 퇴장과 저장의 단위 시험 (실행 확인)

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~FieldRuntimeLeaveTests|FullyQualifiedName~FieldRuntimeUrgentSaveTests|FullyQualifiedName~FieldWorldSaveScheduleTests|FullyQualifiedName~FieldAdmissionTests|FullyQualifiedName~FieldRuntimeResilienceTests"
```

집필 중 이 명령은 8개 테스트가 모두 통과했다(통과 8, 실패 0, 1초 남짓). 먼저 `FieldRuntimeLeaveTests.진행_중인_주기_저장을_기다린_뒤_최신_버전으로_저장하고_반납한다`를 읽고, `await inFlight` 한 줄(`FieldRuntime.cs:1396`)을 주석 처리한 뒤 다시 돌려 어떤 단언이 깨지는지 예상해 보자(되돌리는 것을 잊지 않는다). 기대하는 깨짐은 `Assert.Equal([1, 2], SaveVersions)`다. 두 저장이 같은 버전으로 나가기 때문이다.

### 실습 2. DB 계약 검사로 lease 규칙 보기 (실행 확인)

```powershell
dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll --database-only
```

SQLite로 DBWorker의 `acquire`·`save`·`release`와 영수증 규칙을 검사한다. 집필 중 마지막 줄은 `DB03 all except Redis contract checks passed for Sqlite.`였다. 코드에서 `DatabaseContractVerification.cs:751-782`를 열어, `LeaseExpiresAtUnixMs`를 0으로 만든 뒤 새 owner가 얻고 낡은 owner의 저장이 `VersionConflict`가 되는 장면을 찾아 보자. 그 검사의 owner 이름이 서로 다르다는 점(18.7의 14번)을 직접 확인해 보고, 이름을 같게 하고 epoch만 다르게 한 검사를 추가해 보는 것이 좋은 연습이다.

### 실습 3. 전이와 채널 변경의 흔적 찾기 (실행 확인)

종단 검사를 서버 기동부터 종료까지 한 번에 돌린다.

```powershell
./tools/local/Invoke-EndToEndChecks.ps1
```

로그는 기본으로 `.local-data/server-logs/`에 남는다. 전이 로그를 찾는다.

```powershell
Select-String -Path .local-data/server-logs/field-*.stdout.log -Pattern "transfer/"
```

`prepare`는 도착 Field의 로그에, `commit`은 출발 Field의 로그에, `activate`는 도착 Field의 로그에 나온다. 줄 앞의 `[32자리 추적 ID]`를 복사해 `db-worker-world-1.stdout.log`에서도 찾으면 같은 전이의 `runtime/save`, `runtime/release`, `runtime/acquire`가 시각순으로 나온다. 18.3.9의 표와 같은 모양이어야 한다. 채널 변경 검사의 **없는 채널** 요청은 `cancel` 한 줄만 남는다.

### 실습 4. 종료 순서가 저장에 미치는 영향 (실행 확인)

서버를 띄우고(`./tools/local/Start-Servers.ps1 -SkipChecks`) TestClient로 로그인해 필드에 들어간 채로 둔다. 다른 PowerShell에서 같은 환경변수(`MMORPG_INTERNAL_KEY`, `MMORPG_REDIS`)를 넣고 종료한다.

```powershell
./tools/local/Stop-Servers.ps1 -StrictDrain
```

Field 로그에서 `Field drained.` 줄을 찾는다.

```powershell
Select-String -Path .local-data/server-logs/field-world-1-map-1.stdout.log -Pattern "Field drained|Final save failed|Drain failed"
```

집필 중 환경에서는 `Characters=1 Failed=1`과 `Final save failed before release`가 나왔다. **같은 상황을 순서대로 기다리며 내리면** 정상이다. 서버를 다시 띄우고 접속한 채로 다음 순서로 실행하면 퇴장이 저장되어 `field/leave` 요청이 200으로 남는다.

```powershell
./tools/local/Stop-Servers.ps1 -Name gateway-world-1,gateway-world-1-b,gateway-world-2 -StrictDrain
./tools/local/Stop-Servers.ps1 -Name field-world-1-map-1,field-world-1-map-2,field-world-1-map-1-ch2,field-world-1-map-2-ch2,field-world-2-map-1,field-world-2-map-2 -StrictDrain
./tools/local/Stop-Servers.ps1 -StrictDrain
```

Gateway를 내리는 데 약 15초가 걸렸다. 접속자를 다른 Gateway가 이어받길 기다리는 시간(`HandoverWaitSeconds` 8초)이기 때문이다. 이 값을 읽고, 기다리지 않으면 어떤 일이 일어날지 18.4.6의 표와 함께 설명해 보자.

### 실습 5. 전이 호출의 멱등성과 저장 응답 유실 (실행 확인, 단위 수준)

이 실습은 이 장을 쓰며 만든 실험이고 저장소에는 넣지 않았다. 새 xUnit 프로젝트(어셈블리 이름을 `UnitTests`로 해야 `FieldServer`의 `internal` 멤버를 쓸 수 있다)를 만들어 `FieldServer`와 `SharedProtocol`, `SharedWorld`를 참조하고, `tests/UnitTests`의 `FieldRuntimeFixture.cs`, `FieldFixtures.cs`, `FakeDbWorkerHandler.cs`를 복사한다. 맵 자료를 찾도록 `MMORPG_MAP_DIR=저장소/data/maps`를 지정한다. 가짜 핸들러를 두 군데 고친다. 저장 처리에서 `_version++` 바로 뒤에 `if (saveNumber == LoseSaveResponseNumber) return Response(new CharacterServiceResponse<RuntimeData> { Result = (int)CharacterServiceResult.DatabaseFailure });`를 넣고, 반납 처리에서 한 번 실패를 돌려주는 스위치를 넣는다.

- **멱등성(E1)**: `Join` 뒤 `player.BeginTransfer()`, 그리고 `PrepareTransferAsync` 두 번, `CommitTransferAsync` 두 번, `ActivateTransferAsync` 두 번, `CancelTransferAsync` 두 번을 부르고 결과를 찍는다. 기대 결과는 `true, true / false(전이 중 아님), true, false / 0, 1 / true, true`다.
- **저장 응답 유실(E3)**: `LoseSaveResponseNumber = 1`로 두고 `Time.Advance(5초)`와 `RunTick`을 네 번 반복한 뒤 `LeaveAsync`를 부른다. **고치기 전**에는 `Field의 StateVersion`이 1에서 멈추고 이후 저장이 모두 `VersionConflict`가 됐다. 지금은 저장소의 `FieldRuntimeSaveReplayTests`가 이 장면을 덮는다. 가짜 핸들러에 `LoseResponseOfSaveNumber`와 요청 번호별 영수증이 들어 있어 이 실습을 위해 핸들러를 고치지 않아도 된다.

위 결과는 모두 집필 중 직접 얻은 값이다(18.5.3, 18.5.7). 같은 방식으로 `QueueClientPacketAsync`에 `ChannelChangeRequest`를 넣고 `TakeOutboundAsync`로 꺼내면 `Busy` 응답이 만들어지는 것(E4)도 볼 수 있다.

### 실습 6. 저장이 곧 lease의 박동임을 DB에서 보기 (실행 확인)

서버를 띄우고 TestClient로 입장해 **가만히 서 있는다.** 다른 창에서 `CharacterRuntime` 행을 2초마다 읽는다. SQLite 파일은 읽기 전용으로 열면 서버가 쓰는 중에도 읽을 수 있다. 아래는 이 장을 위해 만든 보조 스크립트(실행한 것을 줄인 것)이고 저장소에는 없다.

```python
import sqlite3, time
db = r".local-data/sqlite/game-world-1.db"
for _ in range(10):
    c = sqlite3.connect(f"file:{db}?mode=ro", uri=True)
    for r in c.execute("select CharacterId,StateVersion,OwnerEpoch,OwnerId,LeaseExpiresAtUnixMs from CharacterRuntime where OwnerId is not null"):
        print(time.strftime("%H:%M:%S"), "version", r[1], "epoch", r[2], "lease 남은 시간", round((r[4] - time.time() * 1000) / 1000, 1))
    time.sleep(2)
```

집필 중 가만히 서 있는 캐릭터 하나로 읽은 값이다(2초 간격, 이동 없음).

```text
13:59:21  StateVersion=0  OwnerEpoch=1  leaseRemaining=19.1s
13:59:23  StateVersion=1  OwnerEpoch=1  leaseRemaining=18.0s
13:59:25  StateVersion=1  OwnerEpoch=1  leaseRemaining=16.0s
13:59:27  StateVersion=2  OwnerEpoch=1  leaseRemaining=19.0s
13:59:29  StateVersion=2  OwnerEpoch=1  leaseRemaining=17.0s
13:59:31  StateVersion=3  OwnerEpoch=1  leaseRemaining=20.0s
13:59:33  StateVersion=3  OwnerEpoch=1  leaseRemaining=18.0s
13:59:35  StateVersion=3  OwnerEpoch=1  leaseRemaining=16.0s
```
*실행 결과(집필 중 실행, 2026-10-22, `Pos`는 계속 (1312, 896)이라 생략)*

세 가지를 읽는다. **`StateVersion`이 4~5초마다 1씩 오른다.** 캐릭터가 한 걸음도 움직이지 않았는데도 오른다. 위치가 바뀌지 않아도 저장하기 때문이다(`Dirty`를 보지 않는다, 13장). **저장 직후 lease의 남은 시간이 19~20초로 되돌아가고** 이후 1초에 1씩 줄어든다. 저장이 시한을 연장하는 것이 눈에 보인다. **`OwnerEpoch`는 1에서 변하지 않는다.** 저장이 아무리 많아도 epoch는 획득할 때만 오른다. 마지막으로 서버를 순서대로 내린 뒤(Gateway 먼저, 접속자가 퇴장) 같은 질의를 하면 주인이 있는 행이 하나도 없다(반납됨, 실행으로 확인).

### 실습 7. 도착 Field가 없는 포털에서 얼어붙기 (실행 확인은 임시 도구로, 아래 절차는 기대값)

18.5.9의 실험은 종단 검사의 세션 헬퍼를 복사한 임시 프로그램으로 했다. TestClient로 따라 하려면 다음과 같이 한다.

```powershell
./tools/local/Start-Servers.ps1 -SkipChecks
./tools/local/Stop-Servers.ps1 -Name field-world-1-map-2,field-world-1-map-2-ch2 -StrictDrain
```

TestClient로 로그인해 마을의 동굴 포털(마을 스폰에서 남쪽으로 조금, 동쪽으로 멀리 간 곳, `data/maps/1-village.json`의 `portals`)까지 걸어간다. 기대하는 것은 세 가지다. 포털 위에서 화면이 바뀌지 않고, 방향키를 눌러도 캐릭터가 움직이지 않으며, `.local-data/server-logs/field-*.stdout.log`에 `transfer/`가 하나도 나오지 않는다. 구하려면 `POST /ops/kick`(런북의 운영 API 절)으로 강제 접속 종료한 뒤 다시 로그인한다. 같은 자리에서 시작하고(DB에 포털 위의 위치가 저장되어 있다) 도착 Field가 다시 떠 있으면 곧바로 전이가 시작된다.

### 도전 과제

- `TransferAsync` 전체를 `try`로 감싸 "commit에 성공하지 못했다면 cancel을 보낸다"를 한 곳에 두어 보라. 18.5.9의 네 길 가운데 어느 것이 고쳐지고 어느 것이 남는가? 실습 7로 확인하고, 저장소의 기존 동작을 바꾸므로 시험이 끝나면 되돌린다.
- `ForwardableToClient`에 `ChannelChangeResponse`를 넣고, `ForwardAllowlistTests`의 기대 목록도 고쳐 보라. 테스트가 "기대 목록을 코드와 똑같이 적는 것"의 한계(18.5.9)를 어떻게 보여 주는지 한 문단으로 정리해 보라.
- commit의 `ReleaseAsync` 결과를 확인해 한 번 재시도하는 코드를 쓰고, 실습 5의 E2를 단위 시험으로 만들어 보라. 이 시험은 "이걸 지우면 어떤 실제 버그를 놓칠까?"에 명확히 답한다(반납 실패 때 도착지 입장이 막히는 결함).
- `Stop-Servers.ps1`의 `Invoke-GracefulShutdown`을 순위 단위로 기다리도록 고쳐 보라. 어떤 순위 경계를 두어야 하는가? (힌트: 런북 2.5절의 순서와 `Get-DrainRank`)
- (이 수정은 들어갔다.) `FieldRuntimeSaveReplayTests`의 `[1, 1, 2]`를 읽고, 재전송을 빼면 어디서 `VersionConflict`가 나는지 확인해 보라. 재전송하는 저장의 내용을 현재 위치로 바꿔 보내면 왜 `RequestConflict`가 되는지도 확인해 보라.
- 18.7의 7번 약점(activate가 실패 응답을 받으면 계정 lease를 반납하지 않는다)이 사실인지 확인하는 방법을 설계해 보라. 도착 Field의 정원을 채우는 방법, 두 전이를 같은 순간에 시작하는 방법, 그리고 `redis-cli`로 `online-account:{계정}`의 `TTL`을 읽는 시점을 정해야 한다. 이 장은 코드로만 도출했고 실행하지 않았다.

---

## 18.9 정리와 다음 장 연결

- **전이는 소유권의 이동이고 정본은 DB다.** 캐릭터를 복사하지 않는다. 출발 Field가 도착 값으로 저장하고 lease를 반납한 뒤에야 도착 Field가 새 epoch로 lease를 얻는다. 두 writer가 겹치는 순간은 없고, 어디에도 없는 순간(수십~백 ms)은 있다.
- **세 단계에는 경계가 있다.** prepare는 확인, commit은 저장(되돌릴 수 없다), activate는 입장이다. commit의 저장 전까지의 실패는 접을 수 있고 그 뒤는 앞으로만 간다.
- **포털과 채널 변경은 같은 절차다.** 다른 것은 시작하는 쪽, 도착 맵, 좌표(서 있던 자리)뿐이다. `PlayerState`를 새로 만들므로 버프·쿨다운이 사라진다.
- **퇴장은 입구가 여럿이고 저장은 한 곳이다.** Field 안의 두 출구(`LeaveAsync`, `CleanExpiredAsync`)가 `SaveAndReleaseAsync`로 모인다. 월드에서 먼저 빼고, 진행 중인 저장을 기다리고, 최신 버전으로 저장하고, 실패해도 lease는 반납한다.
- **정상 경로가 반납하고 TTL이 실패를 받는다.** 세 lease(계정 20초, 입장 항목 15초, DB writer 20초)가 서로 다른 시한과 갱신자를 가져서, 어느 프로세스가 죽어도 사람은 영원히 갇히지 않는다.
- **비정상 종료는 마지막 저장으로 돌아간다.** 위치·HP는 최대 한 주기(5초), 소유물은 즉시 저장이라 잃지 않는다. 버프·쿨다운은 메모리 전용이라 잃는다.
- **이 장의 실험이 찾아낸 것들.** 도착 Field가 없는 포털 앞에서 얼어붙는 것, 채널 변경의 Field 거절 응답이 사용자에게 닿지 않는 것, 접속자가 있는 상태의 정상 종료에서 마지막 저장이 실패하는 것. 모두 구조가 아니라 **빠진 한 줄**(cancel, 허용 목록 한 칸, 순위 대기)이 원인이다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전망 위에 두고, 기록해 두는 것**이다.

4부는 여기서 맺는다. 입장한 캐릭터가 틱 안에서 움직이고(12~15장), 시야를 얻고(16장), NPC와 만나고(17장), 맵을 건너고 나가는(18장) 전 과정을 코드로 따라왔다. 다음 5부는 그 위에 **콘텐츠**를 올린다. **19장 전투와 성장**은 처치 보상을 한 트랜잭션으로 지급하는데, 이 장에서 본 저장 정책의 "즉시" 쪽(DB가 원본, Field는 사본)이 왜 필요한지 가장 선명하게 보여 준다. 6부(24~29장)는 이 장이 곳곳에서 미뤄 둔 질문, 곧 단일 writer와 lease·epoch(27장), 트랜잭션과 멱등(28장), 이번 장 같은 경쟁 조건 사례(29장)를 정면으로 다룬다. 이 장에서 찾은 약점들은 6부의 실제 재료다.

**함께 읽을 문서**: [세션 수명](../part3-entry/ch11-session-lifecycle.md), [단일 writer와 일관성](../part6-concurrency/ch27-single-writer-lease-epoch.md), [확장 — 채널·디스커버리·DB·할당·대기열](../part7-operations/ch31-scale-out.md), [운영 런북](../../docs/operations-runbook.md), [아키텍처](../part1-start/ch03-architecture.md)(맵 전이), [캐릭터 샤딩 범위](../../docs/production-gap.md#sharding-scope)(사가), [겪은 실패와 교훈](../part7-operations/ch36-failures-vs-production.md), [용어집](../appendix/a-glossary.md).
**관련 장**: [10장](../part3-entry/ch10-gateway-field-entry.md), [11장](../part3-entry/ch11-session-lifecycle.md), [12장](ch12-tick-loop.md), [13장](ch13-player-world-model.md), [19장](../part5-content/ch19-combat-growth.md), [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md), [28장](../part6-concurrency/ch28-transaction-idempotency.md), [29장](../part6-concurrency/ch29-concurrency-bugs.md), [33장](../part7-operations/ch33-deploy-shutdown-backup.md).

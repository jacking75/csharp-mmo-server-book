# 13장 플레이어 상태와 필드 월드 모델

> 12장이 "50ms마다 무엇이 돌아가는가"였다면 이 장은 "그 루프가 **무엇을 만지는가**"다. 캐릭터 한 명의 상태가 어떤 필드로 이루어졌고, 그중 무엇이 DB에 남고 무엇이 프로세스와 함께 사라지는지, 그리고 누가 그것을 바꿀 수 있는지를 코드로 끝까지 따라간다. 틱이 시간이라면 이 장은 공간과 소유권이다.

**먼저 알고 오면 좋은 것**: 입장 절차와 `AdmissionId`·writer lease(10장), 50ms 틱 루프의 윤곽(12장), C#의 `Dictionary`와 `record`. 틱 안에서 무슨 순서로 일이 일어나는지는 [12장](ch12-tick-loop.md)에 맡기고, 이 장은 틱이 다루는 **상태 자체**에 집중한다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. `FieldWorld`가 쥐고 있는 것과, 이름과 달리 `FieldWorld` 밖(`FieldRuntime`·`AdmissionRegistry`)에 있는 것을 구분한다.
2. `PlayerState`의 필드를 "DB에 저장된다 / 메모리에서만 산다 / 필요할 때 다시 계산한다"로 분류하고 그 이유를 댄다.
3. `SessionId`·`AdmissionId`·`CharacterId`가 각각 언제 바뀌고 무엇의 열쇠인지, 입장부터 퇴장까지 엔티티가 거치는 상태를 그린다.
4. "상태 변경은 한 스레드에서만 일어난다"는 문장의 정확한 뜻, 그것을 지키는 장치, 그리고 코드에서 실제로 지켜지지 않는 경계를 짚는다.
5. 이 저장소가 이 영역에서 학습용으로 단순화했거나 놓친 곳을 말한다.

---

## 13.1 이 장에서 풀 문제

접속자 200명이 한 맵에서 움직이는 서버를 생각하자. 서버는 매 틱 200명의 위치를 갱신하고, 몬스터를 때리고, 시야에 들어온 상대를 알려 주고, 5초마다 저장한다. 이 모든 일이 **같은 객체들**을 읽고 쓴다. 그래서 상태를 어떻게 모델링하느냐가 서버의 나머지 품질을 정한다. 풀어야 할 질문은 다섯 가지다.

- **무엇이 상태인가?** 위치와 HP는 당연하다. 그렇다면 "마지막으로 받은 입력 순번", "아직 남은 쿨다운", "이 클라이언트가 이미 받은 엔티티 목록"도 상태인가? 이런 것들은 어디에 둘까?
- **그 상태의 주인은 누구인가?** 접속 중인 캐릭터의 HP는 Field 메모리에 있다. 그런데 레벨·경험치·골드는 DB가 원본이다. 같은 `PlayerState` 안에 있어도 원본이 다르다. 주인이 둘이면 누가 이기는가?
- **무엇이 프로세스와 함께 죽는가?** 서버가 비정상 종료하면 사용자는 무엇을 잃는가? 그 목록을 코드에서 정확히 말할 수 있어야 한다.
- **누가 바꿀 수 있는가?** 소켓 스레드, HTTP 스레드, DB 응답 콜백, 타이머가 모두 "이 캐릭터를 고쳐야 한다"고 말한다. 같은 객체를 동시에 고치면 어떻게 되는가?
- **하나의 캐릭터를 부르는 이름은 왜 여럿인가?** 세션, 입장, 캐릭터. 각각 무엇을 가리키고 언제 바뀌는가?

이 질문에 대한 이 저장소의 답은 한 문장으로 줄일 수 있다. **"접속 중인 캐릭터의 살아 있는 상태는 Field 메모리의 `PlayerState` 객체 하나가 쥐고, 그 객체는 게임 루프만 고치며, 그중 잃으면 아픈 것만 DB에 흘려보낸다."** 이 장은 그 문장의 각 부분을 코드로 확인한다.

> **앞 장 요약 (10~12장)**: 입장 절차는 Field가 DB에서 writer lease를 잡고(`OwnerEpoch` 발급) 등록소에 입장 항목을 만들면서 끝난다(10장). Field는 `FieldRuntime`이라는 `BackgroundService` 하나가 50ms 주기로 명령 큐를 비우고 월드를 한 틱 전진시키며(12장), 그 결과를 시야 단위로 Gateway에 내보낸다. 이 장은 그 루프가 만지는 `FieldWorld`와 `PlayerState` 안으로 들어간다.

---

## 13.2 큰 그림

### 13.2.1 상태 소유 지도

먼저 "접속 중인 캐릭터에 대한 사실" 열세 가지가 어디에 있는지 한눈에 본다. 열은 클라이언트, Gateway와 Redis, Field 메모리, DB다. 속이 찬 원이 **원본(권위)**이고 빈 원은 사본이다.

![상태 소유 지도: 열세 가지 상태의 원본이 어디에 있는가](../images/ch13-state-ownership.svg)

이 그림에서 읽어야 할 것이 셋이다.

1. **Field 메모리가 원본인 줄은 위치·HP·버프·쿨다운·입력·시야 기억·NPC·거래 세션이다.** 게임이 1초에 20번 바꾸는 값들이다. DB가 이 속도를 따라올 수 없고, 따라올 필요도 없다. 대신 이 줄은 **프로세스가 죽으면 마지막 저장 이후의 변화를 잃는다.**
2. **DB가 원본인 줄은 레벨·경험치·골드·장비·습득 스킬이다.** 이 값들은 한 번 잃으면 재산 손실이라 DBWorker의 트랜잭션이 바꾸고, Field는 결과를 받아 사본을 맞춘다. Field가 이 값을 스스로 계산해서 덮어쓰는 길은 없다.
3. **DB가 "늦은 저장본"을 쥔 줄(위치·HP)이 이 장의 가장 흥미로운 부분이다.** 원본은 Field인데 DB에도 값이 있다. 재입장할 때 쓰는 값이기 때문이다. 둘이 어긋나는 시간(최대 5초)이 곧 크래시의 손실 한도다. 13.3.4에서 코드로 확인한다.

### 13.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **엔티티** | 월드에 서 있는 것. 플레이어와 NPC를 뭉뚱그려 부르는 말이다. 코드에 `EntityId`라는 타입은 **없다**. 격자와 시야는 플레이어를 `CharacterId`로, NPC를 `NpcId`로 가리킨다 | `SpatialGrid`, `SessionVision` |
| **`FieldWorld`** | 한 Field 프로세스가 맡은 맵의 플레이어·NPC·공간 격자를 담은 가변 상태 묶음. 게임 루프만 만진다 | `FieldServer/World/FieldWorld.cs` |
| **`PlayerState`** | 접속 중인 캐릭터 한 명의 살아 있는 상태. 입장할 때 만들어지고 퇴장할 때 버려진다 | `FieldServer/World/PlayerState.cs` |
| **`FieldNpc`** | 이 Field가 소유한 몬스터 한 마리의 상태 | `FieldServer/World/FieldNpc.cs` |
| **`SessionVision`** | 한 클라이언트가 "이미 받았다"고 서버가 기억하는 엔티티 목록. 16장의 AOI가 이것과 현재 상태를 견주어 Enter·Delta·Leave를 만든다 | `PlayerState.Vision` |
| **`SnapshotVersion`** | 위치를 뺀 상태(HP·레벨·버프 등)가 바뀔 때마다 오르는 번호. 세션이 마지막으로 받아 간 값과 비교한다 | `PlayerState`, `FieldNpc` |
| **`StateVersion`** | DB 행의 낙관적 동시성 번호. 위의 `SnapshotVersion`과 **이름만 비슷한 전혀 다른 것**이다 | `PlayerState`, `CharacterRuntime` |
| **`OwnerEpoch`** | writer lease를 잡을 때마다 오르는 펜싱 토큰. 입장 하나 동안 바뀌지 않는다 | `PlayerState` |
| **`RouteEpoch`** | Gateway가 경로(어느 Field로 가는가)를 바꿀 때 올리는 세대. 늦게 도착한 옛 경로의 패킷을 버리는 근거다 | `PlayerState`, 패킷 |

`SnapshotVersion`과 `StateVersion`은 처음 읽을 때 반드시 헷갈린다. 하나는 "**클라이언트에게** 무엇을 다시 보내야 하는가"를, 다른 하나는 "**DB에** 겹친 저장이 없었는가"를 판정한다. 변수 이름에서 목적지를 읽자. 앞은 시야(snapshot)이고 뒤는 저장(state)이다.

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다.

### 13.2.3 클래스 관계

이제 객체들이 서로를 어떻게 쥐고 있는지 본다. 이 그림을 머리에 넣고 코드를 읽으면 `FieldWorld`와 `FieldRuntime`과 `AdmissionRegistry`의 역할이 뒤섞이지 않는다.

![FieldRuntime, AdmissionRegistry, FieldWorld, PlayerState, FieldNpc, 두 격자, SessionVision의 관계](../images/ch13-class-relations.svg)

그림에서 눈에 띄는 점 두 가지.

- **`FieldWorld`는 상태를 "담기만" 한다. 명령 큐도, 거래 세션도, 저장 중인 Task도 `FieldWorld`에 없다.** 그것들은 `FieldRuntime`이 들고 있다. "월드 모델"이라는 이름이 모든 상태를 뜻하지 않는다는 점은 13.3.7에서 따로 짚는다.
- **`AdmissionRegistry`와 `FieldWorld`는 같은 `PlayerState`를 가리키는 두 개의 목록이다.** 하나는 "누가 입장했는가"의 장부(`lock`으로 보호)이고 다른 하나는 "누가 틱에서 움직이는가"의 목록(루프만 접근)이다. 둘이 어긋나면 사고가 나므로 입장·퇴장 때 **항상 같은 호출 안에서 함께** 고친다.

같은 구조를 Mermaid로 한 번 더, 이번에는 "누가 누구의 목록에 열쇠로 들어 있는가"의 관점으로 보자.

```mermaid
flowchart TD
  RT["FieldRuntime<br/>루프의 주인"] --> W["FieldWorld"]
  RT --> R["AdmissionRegistry<br/>입장 장부"]
  W -->|"AdmissionId"| P["PlayerState"]
  W -->|"CharacterId"| P
  W -->|"NpcId"| N["FieldNpc"]
  R -->|"AdmissionId"| P
  W --> G1["플레이어 격자<br/>CharacterId"]
  W --> G2["NPC 격자<br/>NpcId"]
  P --> V["SessionVision<br/>받아 간 것의 기억"]
```

`PlayerState`로 들어가는 화살표가 세 개(월드의 두 사전, 등록소의 항목)다. **같은 객체에 대한 참조가 세 곳에 있다**는 뜻이고, 퇴장 때 세 곳에서 모두 빼야 한다는 뜻이다. 빠뜨리면 메모리 누수(객체가 영영 안 풀림)나 유령 캐릭터(틱이 계속 움직임)가 된다. 13.4절에서 그 정리를 코드로 확인한다.

### 13.2.4 식별자: 하나의 캐릭터를 부르는 이름들

같은 캐릭터를 부르는 이름이 세 개 이상이다. 언제 바뀌는지를 구간별로 그리면 다음과 같다.

![첫 입장, 재접속, 맵 전이, 재로그인에서 식별자가 바뀌고 이어지는 모습](../images/ch13-identifiers.svg)

- **`CharacterId`** 캐릭터의 영구 번호다. 격자와 시야 기억의 열쇠이고(`_playerGrid`, `SessionVision.Players`) 평생 바뀌지 않는다. 같은 캐릭터가 두 곳에 있으면 안 되므로 `AdmissionRegistry._byCharacter`가 중복을 막는다.
- **`AdmissionId`** "이번 입장"의 번호다. `Guid`의 `"N"` 형식(하이픈 없는 32자리 16진수)이고 `FieldWorld._players`의 열쇠다. 재접속(resume)해도 같고, 로그아웃 후 다시 로그인하면 새로 생긴다. writer lease의 주인 이름도 여기서 만든다(`field:{AdmissionId}`).
- **`SessionId`** 클라이언트 연결 하나의 번호다. Gateway가 붙이고 연결이 끊겼다 돌아오면 **바뀐다**. `PlayerState.Admission.SessionId`는 "지금 이 캐릭터의 화면은 어느 연결에 붙어 있는가"를 가리키며, 패킷을 보낼 때 이 값이 목적지가 된다.

그림 속 ②와 ③의 차이를 놓치지 말자. **재접속은 같은 `PlayerState` 객체를 유지한다.** 세션 번호만 갈아 끼우고 시야 기억만 비운다(`ResumeAsync`, 13.4). **맵 전이는 객체를 버리고 새로 만든다.** 원래 Field가 저장하고 lease를 반납한 뒤 목적지 Field가 `JoinAsync`로 처음부터 만든다. 그래서 전이를 지나면 `PlayerState`에만 있던 **버프와 쿨다운이 사라진다.** 이 문장은 `PlayerState`를 만드는 곳이 `FieldWorld.TryAdd` 하나이고 그 재료가 DB의 `RuntimeData`뿐이라는 코드에서 도출한 것이다(13.3.4). 맵 전이를 실제로 실행해 확인하지는 않았다.

---

## 13.3 코드 따라가기

### 13.3.1 `FieldWorld`가 소유하는 것

`FieldWorld`는 클래스 선언과 필드 몇 줄이 곧 전체 설계다. 먼저 그 부분을 읽는다.

```csharp
public sealed class FieldWorld(StatCatalog stats, NpcTypeCatalog npcTypes, TimeProvider time, FieldOptions? options = null)
{
    /// <summary>Field 게임 루프의 주기. NPC 이동 거리 계산도 이 값을 쓴다.</summary>
    public static readonly TimeSpan TickPeriod = TimeSpan.FromMilliseconds(50);

    // 입력이 끊긴 뒤 관성으로 움직이는 시간. 경과 시간이라 단조 증가 눈금으로 잰다.
    private static readonly TimeSpan InputExpiry = TimeSpan.FromMilliseconds(250);

    private readonly StatCatalog _stats = stats;
    private readonly NpcTypeCatalog _npcTypes = npcTypes;
    private readonly TimeProvider _time = time;
    private readonly TimeSpan _saveInterval = TimeSpan.FromSeconds(options?.SaveIntervalSeconds ?? 5);
    private readonly Dictionary<string, PlayerState> _players = [];
    private readonly Dictionary<long, PlayerState> _playersByCharacter = [];
    private readonly Dictionary<long, FieldNpc> _npcs = [];

    // 플레이어와 NPC를 따로 담는다. 두 ID 공간이 겹칠 수 있어 한 격자에 섞으면 서로를 지운다.
    private readonly SpatialGrid _playerGrid = new(options?.SectorSize ?? FieldOptions.DefaultSectorSize);
    private readonly SpatialGrid _npcGrid = new(options?.SectorSize ?? FieldOptions.DefaultSectorSize);
```
*`FieldServer/World/FieldWorld.cs:7-25`*

- **7행** 기본 생성자로 네 가지를 받는다. 능력치 표(`StatCatalog`), NPC 종류 표(`NpcTypeCatalog`), **시간 공급자**(`TimeProvider`), 설정. 시간을 `DateTime.UtcNow`로 직접 읽지 않고 주입받는다. 그래서 테스트가 `FakeTimeProvider`로 시계를 손으로 움직이며 "250ms 동안 입력이 없으면 멈춘다" 같은 규칙을 시험할 수 있다(13.10 실습 1).
- **10행** `TickPeriod`. 50ms는 `FieldWorld`에 상수로 있고 `FieldRuntime`도 이 값을 가져다 쓴다. NPC의 이동 거리 계산도 같은 값을 쓰므로 주기가 한 곳에서 정해진다.
- **12~13행** `InputExpiry`. 마지막 입력 후 250ms가 지나면 캐릭터는 관성 이동을 멈춘다. "얼마나 지났나"를 재는 값이라 벽시계가 아니라 **단조 증가 눈금**(`GetTimestamp`)으로 잰다고 주석이 말한다. 시스템 시계가 뒤로 가도(NTP 보정 등) 경과 시간이 음수가 되지 않는다.
- **19~21행** 사전 셋. 같은 `PlayerState`를 `AdmissionId`(`_players`)와 `CharacterId`(`_playersByCharacter`) 두 열쇠로 색인한다. 바깥 세계가 말하는 언어가 둘이기 때문이다. Gateway와 내부 HTTP 호출은 `AdmissionId`로 말하고(`QueueMove`의 인자, `/internal/field/leave` 등), 시야·파티·거래는 `CharacterId`로 말한다. 한쪽 열쇠로 다른 쪽을 찾으려면 모든 플레이어를 훑어야 한다. **조회 비용을 입장 때 중복 등록으로 미리 낸다.** NPC는 `NpcId` 하나뿐이다.
- **23~25행** 격자가 **두 개**다. 주석이 이유를 말한다. 플레이어(`CharacterId`)와 NPC(`NpcId`)의 번호 공간이 겹칠 수 있어서 한 격자에 섞으면 서로를 지운다. 13.10 실습 2에서 둘 다 번호가 1인 플레이어와 NPC를 한 월드에 놓고 확인한다.

입장·조회·퇴장 세 메서드가 이 사전들을 함께 고친다.

```csharp
    public bool TryAdd(FieldJoinRequest request, RuntimeData runtime)
    {
        if (!_players.TryAdd(request.AdmissionId, new PlayerState(request, runtime, _stats, _time))) return false;
        var player = _players[request.AdmissionId];
        player.ScheduleSave(_time.GetTimestamp(), PlayerState.SaveOffset(request.CharacterId, _saveInterval));
        _playersByCharacter[request.CharacterId] = player;
        _playerGrid.Place(request.CharacterId, player.MapId, player.X, player.Y);
        return true;
    }

    public bool TryGet(string admissionId, out PlayerState player) => _players.TryGetValue(admissionId, out player!);
    public bool TryGetByCharacter(long characterId, out PlayerState player) => _playersByCharacter.TryGetValue(characterId, out player!);

    public bool Remove(string admissionId, out PlayerState player)
    {
        if (!_players.Remove(admissionId, out player!)) return false;
        _playersByCharacter.Remove(player.Admission.CharacterId);
        _playerGrid.Remove(player.Admission.CharacterId);
        return true;
    }
```
*`FieldServer/World/FieldWorld.cs:27-46`*

- **29행** `_players.TryAdd`가 중복 `AdmissionId`를 막는다. 같은 입장이 두 번 들어오면 `false`다. 다만 `new PlayerState(...)`가 `TryAdd`의 인자라서 **중복이면 만들자마자 버려지는 객체가 하나 생긴다.** 정상 경로에서는 일어나지 않지만(등록소가 먼저 걸러 준다) 코드가 그렇게 생겼다는 점은 알아 두자.
- **31행** 첫 주기 저장 시각을 캐릭터마다 흩는다(`SaveOffset`, 13.4.3). 200명이 같은 순간에 저장 요청을 쏟아내지 않게 한다.
- **32행** `_playersByCharacter[...] = player`는 `TryAdd`가 아니라 **대입**이다. 같은 `CharacterId`가 이미 있으면 조용히 덮어쓴다. 그러면 앞 입장의 `PlayerState`가 이 색인에서 사라지는데 `_players`에는 남는다. `Remove`(43행)는 `CharacterId`만 보고 색인을 지우므로 나중에 앞 입장이 퇴장하면 **뒤 입장의 색인까지 지운다.** 이런 일이 없는 이유는 `FieldWorld` 자신이 아니라 **등록소**가 `_byCharacter`로 같은 캐릭터의 중복 입장을 먼저 거절하기 때문이다. 불변식이 두 클래스에 나뉘어 있다는 뜻이고 13.9의 약점 목록에 넣는다.
- **42~45행** `Remove`는 세 곳(사전, 캐릭터 색인, 격자)에서 지운다. 13.2.3의 "참조 세 곳"을 정리하는 곳이다(셋째는 등록소 항목이고 `AdmissionRegistry.RemoveUnsafe`가 지운다).

> **용어**: `Dictionary`는 한 스레드에서만 쓸 때 가장 빠르고 단순하다. 두 스레드가 동시에 고치면 내부 구조가 깨져 무한 루프나 예외가 날 수 있다. 이 클래스에 잠금이 없는 것은 "한 스레드만 만진다"는 약속에 기대기 때문이다. 그 약속을 어떻게 지키는지가 13.5절이다.

### 13.3.2 입장: 상태가 생기는 순간

[10장](../part3-entry/ch10-gateway-field-entry.md)은 입장을 Gateway의 눈으로 따라갔다. 이번에는 `PlayerState`가 **태어나는 순간**을 Field 안에서 본다.

```mermaid
sequenceDiagram
  autonumber
  participant H as HTTP 요청 스레드
  participant D as DBWorker
  participant L as 게임 루프
  participant R as AdmissionRegistry
  participant W as FieldWorld
  H->>D: AcquireAsync (writer lease)
  D-->>H: RuntimeData (위치 HP 레벨 장비 OwnerEpoch)
  H->>L: OnLoopAsync(Join) 큐에 넣고 기다림
  L->>R: Join (lock 안)
  R->>R: 월드 채널 맵 중복 정원 검사
  R->>W: TryAdd (PlayerState 생성)
  W->>W: 두 사전 등록 + 격자 배치
  R->>R: 세 사전에 항목 등록
  L-->>H: FieldJoinResponse
```

DB에서 가져오는 재료는 `RuntimeData`(`SharedProtocol/RuntimeServiceDtos.cs:14~31`)다. `PlayerState`가 DB와 맺는 **입구**이므로 필드를 읽어 두자.

- 위치(`MapId`, `PositionX/Y`), 체력(`Hp`, `DeadAtUnixMs`), 성장(`Level`, `Exp`, `Gold`), 습득 스킬, 장비. 여기 **없는 것**이 중요하다. 방향·입력 순번·버프·쿨다운·시야 기억은 DB에서 오지 않는다. 입장하면 모두 초기값이다.
- `StateVersion`과 `OwnerEpoch`는 저장할 때 DB에 되돌려 보낼 번호다(13.3.4).
- 이 클래스는 `{ get; set; }`투성이인 **가변 DTO**다. 13.6절에서 이 점을 다시 다룬다.

등록소가 검사를 마치고 월드에 넣는 부분이다.

```csharp
            if (!MapCatalog.IsWalkable(runtime.MapId, runtime.PositionX, runtime.PositionY)
                || !_world.TryAdd(request, runtime) || !_world.TryGet(request.AdmissionId, out var player))
                return CreateResponse(FieldAdmissionResult.InvalidRequest, request, runtime);
            _entries.Add(request.AdmissionId, new Entry(request, _timeProvider.GetTimestamp(), player));
            _byAccount.Add(request.AccountId, request.AdmissionId);
            _byCharacter.Add(request.CharacterId, request.AdmissionId);
            return CreateResponse(FieldAdmissionResult.None, request, runtime);
```
*`FieldServer/AdmissionRegistry.cs:77-83`*

- **77~79행** 마지막 방어선이다. 저장된 위치가 걸을 수 없는 칸이면(앞선 71~75행에서 기본 스폰으로 한 번 보정하고도) 실패한다. `_world.TryAdd`가 `false`여도 실패다. 이 조건 중 하나라도 걸리면 `InvalidRequest`이고, 10장에서 본 대로 `JoinAsync`가 writer lease를 곧바로 반납한다.
- **80~82행** 월드에 들어간 **뒤에** 세 사전에 등록한다. 이 모두가 `lock (_gate)` 안이다. 등록소와 월드가 한 호출 안에서 함께 바뀐다.

`PlayerState`의 생성자 뒤에서 "무엇이 초기값인가"가 정해진다. 다음 절의 주제다.

### 13.3.3 `PlayerState`의 필드 하나하나

`PlayerState`는 382줄이다. 필드를 성격별로 묶어 읽는다. 먼저 전체 지도다.

| 묶음 | 필드 | 누가 바꾸나 | 저장 | 메모 |
| --- | --- | --- | --- | --- |
| 신원 | `Admission`, `RouteEpoch`, `OwnerEpoch` | 입장 때 정해진다(`Admission`의 `SessionId`·`GatewayInstanceId`만 재접속·인계 때 바뀐다) | 아니오 | 읽기 전용 속성 |
| 저장 버전 | `StateVersion` | 저장 성공 때 `Saved` | DB 쪽 값이 원본 | 낙관적 동시성 |
| 위치 | `MapId`, `X`, `Y` | `MoveTo` (틱, 부활, 텔레포트) | **예(주기)** | `Dirty` 표시 |
| 방향·입력 | `DirectionX/Y`, `Facing`, `LastInputSequence`, `LastInputTimestamp` | `SetInput` | 아니오 | 1~2틱 뒤면 의미 없는 값 |
| 체력 | `_hp`, `Hp`, `MaxHp`, `DeadAtUnixMs`, `Dead` | `ApplyDamage`, `Heal`, `Revive` | **예(사건 즉시 + 주기)** | `Hp`는 읽을 때 보정 |
| 성장 | `Level`, `Exp`, `Gold`, `_learnedSkills` | `ApplyReward`, `SetGold`, `ChangeEquipment` | **DB가 원본** | Field는 사본 |
| 장비 | `Equipment` | `ChangeEquipment` | DB가 원본 | 능력치 합산의 재료 |
| 파생 능력치 | `_base`, `_maxHp`, `_attack`, `_defence`, `_statsDirty` | `EnsureStats`가 다시 계산 | 아니오 | 캐시 |
| 전투 시간 | `_cooldowns`, `_lastAttackTimestamp`, `AttackSequence` | `StartCooldown`, `StartAttackCooldown` | 아니오 | |
| 버프 | `_buffs` | `ApplyBuff`, `ExpireBuffs`, `Revive` | 아니오 | |
| 시야 | `SnapshotVersion`, `Vision` | `Touch`, AOI | 아니오 | |
| 감시 | `Anomalies`, `_inputCount`, `_inputViolations` | `SetInput`, 전투 | 아니오 | 로그와 지표만 |
| 저장 진행 | `Saving`, `UrgentSavePending`, `_saveAnchorTimestamp`, `_saveDelay`, `_lastSuccessfulSaveTimestamp` | 저장 흐름 | 아니오 | 13.4.3 |
| 상태 플래그 | `Transferring`, `MovementBlocked`, `Dirty` | 아래 참조 | 아니오 | |
| 파티 | `PartyMemberIds` | Gateway가 밀어 넣음 | 아니오 | |

이제 코드로 확인하자. 먼저 생성자 바로 아래의 속성들이다.

```csharp
    public FieldJoinRequest Admission { get; } = admission;
    public long RouteEpoch { get; } = admission.RouteEpoch;
    public long StateVersion { get; private set; } = runtime.StateVersion;
    public long OwnerEpoch { get; } = runtime.OwnerEpoch;
    public int MapId { get; private set; } = runtime.MapId;
    public int Level { get; private set; } = Math.Max(1, runtime.Level);
    public long Exp { get; private set; } = runtime.Exp;
    public long Gold { get; private set; } = runtime.Gold;
    public float X { get; private set; } = runtime.PositionX;
    public float Y { get; private set; } = runtime.PositionY;
    public uint LastInputSequence { get; private set; }
    public sbyte DirectionX { get; private set; }
    public sbyte DirectionY { get; private set; }
```
*`FieldServer/World/PlayerState.cs:19-31`*

- **19~22행** 입장 정보(`Admission`)와 세 번호. `{ get; }`만 있는 읽기 전용이다. 생성자의 인자(`admission`, `runtime`)에서 곧바로 초기화된다.
- **21행** `StateVersion`만 `private set`이다. 저장이 성공하면 DB가 돌려준 새 번호로 바뀐다(`Saved`).
- **23~28행** 위치와 레벨·경험치·골드. `Level`은 `Math.Max(1, runtime.Level)`로 보정한다. DB에 0이 들어 있어도 1레벨로 시작한다는 방어다.
- **29~31행** `LastInputSequence`, `DirectionX`, `DirectionY`는 초기값 식이 없다. 입장 직후는 **정지한 상태, 입력 순번 0**이다.

다음은 시야와 감시, 상태 플래그, 사망 시각이다(`PlayerState.cs:33~60`).

- **34행** `Facing`(바라보는 방향)은 1바이트 각도다. "멈추면 마지막 방향을 유지한다"는 주석처럼 입력이 끊겨도 값이 남는다.
- **40행** `SnapshotVersion`. 위치를 뺀 나머지(HP·레벨·생사·버프)가 바뀔 때마다 오른다. 주석이 `StateVersion`과 다른 것이라고 못 박는다.
- **43~46행** `Vision`과 `Anomalies`가 `PlayerState` 안에 **통째로 들어 있다.** 시야 기억은 "이 캐릭터의 화면"에 대한 상태라서 `PlayerState`의 일부다. 별도 사전(세션 → 시야)으로 두지 않아 조회가 필요 없고 수명이 자동으로 같다.
- **47~51행** 플래그들. `Dirty`, `MovementBlocked`, `Transferring`, `Saving`. 13.4와 13.8에서 각각의 수명을 본다.
- **55~56행** `DeadAtUnixMs`는 이 클래스에서 **벽시계 시각**(Unix ms)을 쥐는 유일한 필드다. 파일 맨 위 주석(7~8행)이 이유를 말한다. 나머지는 모두 "얼마나 지났나"를 재는 단조 눈금이지만, 사망 시각은 DB에 저장되어 **재접속을 건너 살아남아야** 하므로 프로세스가 바뀌어도 의미가 있는 벽시계여야 한다. 단조 눈금은 프로세스마다 기준점이 다르다.
- **60행** `_learnedSkills`는 `HashSet<int>`. 입장할 때 `runtime.LearnedSkillIds`를 복사해 만든다.

> **한 걸음 더**: 이 클래스의 시간 필드가 단조 눈금과 벽시계로 갈리는 이유는 일반 원칙이다. "지금부터 N초"는 단조 시계로, "언제 일어났는지를 기록으로 남겨야 한다"는 벽시계로 잰다. 한 필드에 두 용도를 섞으면 시계가 조정될 때 버프가 갑자기 만료되거나 부활 대기가 거꾸로 간다.

능력치는 읽을 때마다 합산하지 않고 **바뀐 순간에만** 다시 계산한다.

```csharp
    private void EnsureStats()
    {
        if (!_statsDirty) return;
        _statsDirty = false;
        _base = _stats.For(Appearance.ClassCode, Level);
        var equipped = Equipment.Equipped.Where(slot => slot.CharacterItemId != 0).Select(slot => slot.CharacterItemId).ToHashSet();
        var items = Equipment.Items.Where(item => equipped.Contains(item.CharacterItemId)).ToArray();
        _maxHp = Math.Max(1, _base.MaxHp);
        _attack = _base.Attack + items.Sum(item => item.Attack);
        _defence = _base.Defence + items.Sum(item => item.Defence);
        if (_hpRestored) return;
        _hpRestored = true;
        // 저장된 HP가 0 이하인데 살아 있다면 아직 한 번도 저장한 적이 없는 캐릭터다. 최대치로 채운다.
        // 최대 HP는 능력치 표에서 오므로 표를 읽은 지금이 이 판단을 할 수 있는 첫 시점이다.
        if (_hp <= 0 && !Dead) _hp = _maxHp;
    }
```
*`FieldServer/World/PlayerState.cs:117-132`*

- **87, 119~120행** `_statsDirty`가 `true`인 동안만 다시 계산한다. 장비가 바뀔 때(`ChangeEquipment`, 308행), 레벨이 오를 때(`ApplyReward`, 208행), 부활할 때(`Revive`, 191행) 이 플래그를 `true`로 되돌린다.
- **121행** 기본 능력치는 직업·레벨로 표를 조회한다(`StatCatalog.For`). 표에 없으면 낮은 레벨을 거쳐 `Fallback`으로 떨어진다(13.3.8).
- **122~126행** 장착한 아이템의 공격·방어를 더한다. LINQ(`Where`, `ToHashSet`, `Sum`)를 쓰므로 이 계산은 할당이 있다. 그래서 매 틱이 아니라 바뀔 때만 한다.
- **127~131행** HP 초기화. 저장된 HP가 0 이하인데 죽은 상태가 아니면 "아직 한 번도 저장한 적 없는 캐릭터"로 보고 최대치로 채운다. 최대 HP를 알 수 있는 것은 능력치 표를 읽은 뒤이므로 **첫 `EnsureStats` 호출 시점에 판단한다**(주석). `_hpRestored`가 한 번만 하게 막는다.
- 읽는 쪽은 `Hp`(106~113행)처럼 `EnsureStats()`를 먼저 부르고 `Math.Clamp(_hp, 0, _maxHp)`로 **보정해서 돌려준다.** 저장된 `_hp`가 새 최대 HP(레벨업·장비 해제로 바뀐)보다 커도 밖으로는 최대치 이하만 보인다. 내부 값과 외부 값이 다른 필드의 예다.

입력은 상태 변경의 가장 흔한 입구다.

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

    public void MoveTo(float x, float y) { X = x; Y = y; Dirty = true; }
```
*`FieldServer/World/PlayerState.cs:134-149`*

- **136행** 다섯 가지를 한 줄에서 거른다. 죽었다, 이동이 차단됐다, 전이 중이다, 방향이 -1~1 범위를 벗어났다, **순번이 마지막 순번 이하**다. 순번 검사(`input.Sequence <= LastInputSequence`)는 늦게 도착한 옛 입력과 재전송을 막는다. 클라이언트 입력을 믿지 않는다는 원칙이 필드의 가드로 구현된 것이다. 입력 검증은 [14장](ch14-map-movement.md)이 자세히 다룬다.
- **137~142행** 1초 창 안에 30건을 넘으면 거절하고 위반 횟수를 센다. 위반이 3번이면 `MovementBlocked = true`. **이 플래그를 되돌리는 코드가 없다**(13.8과 13.9에서 다시 다룬다).
- **143~145행** 통과한 입력만 상태를 바꾼다. 방향, 시각, 바라보는 방향, 이상 징후 기록.
- **149행** `MoveTo`는 좌표를 쓰고 `Dirty = true`로 표시한다. 틱이 이동을 확정하는 입구(`FieldWorld.Tick`의 108~109행)이고 부활·텔레포트도 이 메서드를 쓴다.

HP를 깎는 곳은 **상태 변경의 모범 사례**다.

```csharp
    /// <summary>위치를 뺀 상태가 바뀌었다고 알린다. 이 값이 오른 세션에만 delta에 상태 묶음이 실린다.</summary>
    private void Touch() => SnapshotVersion++;

    /// <summary>실제로 깎인 HP를 돌려준다. 이 피해로 죽었으면 <paramref name="died"/>가 true다.</summary>
    public int ApplyDamage(int damage, long nowUnixMs, out bool died)
    {
        died = false;
        if (Dead) return 0;
        // 방어 버프는 받는 피해를 백분율로 줄이지만 최소 1은 들어간다.
        var reduced = CombatFormula.Reduce(damage, BuffValue(SkillBuffKind.Defense));
        var dealt = Math.Min(Hp, reduced);
        _hp = Hp - dealt;
        Touch();
        if (_hp > 0) return dealt;
        DeadAtUnixMs = nowUnixMs;
        DirectionX = 0;
        DirectionY = 0;
        Dirty = true;
        died = true;
        return dealt;
    }
```
*`FieldServer/World/PlayerState.cs:151-171`*

- **155~158행** 이미 죽었으면 0을 돌려주고 아무것도 안 바꾼다. **죽은 사람을 또 죽이지 못한다.** 이중 사망 처리나 이중 보상을 막는 가장 아래층의 방어다.
- **160~162행** 방어 버프를 반영한 피해량을 구하고, **실제로 깎인 양**(`dealt`)을 돌려준다. 호출자가 "얼마가 들어갔나"를 알아야 로그와 반격 판정을 할 수 있다.
- **163행** `Touch()`는 `SnapshotVersion++`다. HP가 바뀌었다는 사실을 AOI에 알리는 **유일한 신호**다. 여기서 빠뜨리면 상대 클라이언트의 HP바가 갱신되지 않는다. `Heal`(실제로 회복했을 때), `ApplyBuff`, `ApplyReward`, `ChangeEquipment`도 `Touch()`를 부른다.
- **165~169행** 죽음은 사망 시각 기록, 이동 정지(`DirectionX/Y = 0`), `Dirty`, `died = true` 출력이다. 저장과 알림은 **호출하는 쪽**(`FieldRuntime.OnPlayerDied`)이 한다. `PlayerState`는 DB나 네트워크를 모른다. 순수한 상태 객체로 남겨 단위 테스트가 쉽다(`PlayerDeathTests`).

쿨다운과 버프는 사전 하나씩이 전부다.

```csharp
    public void ApplyBuff(SkillData skill, long timestamp)
    {
        // 표 검증이 막지만, 표가 어떻게 들어오든 이동 속도 버프가 벽 통과 걸음이 되지 않도록 한 번 더 묶는다.
        var value = Math.Clamp(skill.BuffValue, 0, SkillBuffLimits.MaxPercent(skill.BuffKind));
        _buffs[skill.BuffKind] = new ActiveBuff(skill.SkillId, value, timestamp, TimeSpan.FromMilliseconds(skill.DurationMs));
        Touch();
    }

    public void ExpireBuffs(long timestamp)
    {
        foreach (var kind in _buffs.Where(buff => Remaining(buff.Value, timestamp) <= TimeSpan.Zero).Select(buff => buff.Key).ToArray())
        {
            _buffs.Remove(kind);
            Touch();
        }
    }
```
*`FieldServer/World/PlayerState.cs:239-254`*

- 쿨다운은 `SkillId → (시작 시각, 길이)`이다. **끝났나**를 "시작 이후 경과 ≥ 길이"로 판정하므로 별도의 해제 이벤트나 타이머가 없다. 누가 지울 필요도 없다. 다만 끝난 항목도 사전에 남는다. 스킬 종류가 유한해서 문제가 되지 않는다.
- 버프는 **종류(`BuffKind`)마다 최대 하나**다(`Dictionary<byte, ActiveBuff>`). 같은 종류를 다시 걸면 덮어써서 지속 시간을 새로 시작한다(238행 주석). 만료는 틱이 `ExpireBuffs`로 챙긴다. `ApplyBuff`는 값을 `SkillBuffLimits.MaxPercent(종류)`로 `Math.Clamp`한 뒤 저장한다(241~242행). 스킬 표 검증(23장)이 막는 값을 표가 어떻게 들어오든 한 번 더 묶는 이중 방어이며, 이동 속도 버프가 벽을 건너뛰는 걸음이 되지 않게 한다(14장, 20장).
- **247행** `ExpireBuffs`는 `Where`·`Select`·`ToArray`로 만료 후보를 만든다. 접속자 200명이면 틱마다 200번 LINQ 반복자가 생긴다. 이 저장소가 다른 곳(AOI의 그릇 재사용 등)에서 할당을 줄이는 데 공을 들인 것과 대조되는 곳이라 개선 여지로 적어 둔다(13.9). 측정한 것은 아니다.
- 이 둘은 **메모리에만 있다.** 재입장하면 쿨다운은 모두 끝난 상태이고 버프는 없다. "스킬을 쓰고 로그아웃했다가 다시 들어오면 쿨다운이 초기화된다"는 뜻이다. 이것은 의도한 선택이다. [단일 writer와 일관성](../part6-concurrency/ch27-single-writer-lease-epoch.md)의 저장 정책 표가 "버프·쿨다운: 메모리 전용"이라고 밝히고, [전투와 성장 시스템](../part5-content/ch19-combat-growth.md)의 "무엇을 저장하고 무엇을 버리는가" 표가 이유를 적는다. 버프를 접속 종료 너머로 이어 붙이면 "로그아웃으로 버프 아끼기"가 생기고, 쿨다운을 저장하면 재접속마다 서버 시각 동기화 비용이 든다는 것이다. 다만 이 이유들은 **로그아웃**을 다룬다. 맵 전이와 채널 변경도 같은 이유로 버프와 쿨다운을 잃는다는 것(13.2.4)은 문서에 적혀 있지 않다. 코드에서 도출한 것이며 실행으로 확인하지는 않았다.

### 13.3.4 저장되는 것과 안 되는 것

`PlayerState` 필드 중 DB로 가는 것은 `PlayerSave`라는 `record`가 정한다.

```csharp
public sealed record PlayerSave(int WorldId, long CharacterId, string OwnerId, long OwnerEpoch, long Version, int MapId, float X, float Y, int Hp, long DeadAtUnixMs);
```
*`FieldServer/Infrastructure/DbWorkerClient.cs:111`*

열 개 값이다. 신원 네 가지(`WorldId`, `CharacterId`, `OwnerId`, `OwnerEpoch`), 낙관적 동시성 번호(`Version`), 그리고 **상태 다섯 가지: `MapId`, `X`, `Y`, `Hp`, `DeadAtUnixMs`**. 레벨·경험치·골드·버프·쿨다운·방향·입력 순번은 **없다.** 이 `record`가 "주기 저장이 지키는 것"의 전부다. 만드는 곳은 `PlayerState`다.

```csharp
    /// <summary>
    /// DBWorker 의 쓰기 임대(writer lease)를 쥔 주인 이름.
    ///
    /// <b>Gateway 이름을 넣지 않는다</b>. 이 임대를 쥔 것은 캐릭터를 들고 있는 Field 이지 Gateway 가
    /// 아니고, Gateway 는 무중단 교체 중에 바뀔 수 있다. 이름에 그 값을 섞으면 주인이 바뀐 순간
    /// 저장이 전부 "남의 것"으로 거절된다 — 그 증상은 퇴장할 때 캐릭터가 저장되지 않는 것이다.
    /// 입장 번호(AdmissionId)는 그 입장이 끝날 때까지 바뀌지 않으므로 이름의 재료로 알맞다.
    /// </summary>
    public static string OwnerIdOf(string admissionId) => $"field:{admissionId}";

    /// <summary>월드 상태를 한 묶음으로 읽으므로 게임 루프 스레드에서만 부른다.</summary>
    public PlayerSave CreateSave(int mapId, float x, float y) => new(Admission.WorldId, Admission.CharacterId, OwnerIdOf(Admission.AdmissionId), OwnerEpoch, StateVersion, mapId, x, y, Hp, DeadAtUnixMs);
    public PlayerSave CreateSave() => CreateSave(MapId, X, Y);
```
*`FieldServer/World/PlayerState.cs:315-327`*

- **323행** `OwnerIdOf`는 `field:{AdmissionId}`다. 주석(315~322행)이 중요한 설계 결정을 설명한다. **Gateway 이름을 넣지 않는다.** Gateway는 무중단 교체 중에 바뀔 수 있고, 그러면 주인 이름이 바뀌어 저장이 모두 "남의 것"으로 거절된다. 증상은 "퇴장할 때 캐릭터가 저장되지 않는 것"이다. 입장 번호는 입장 하나 동안 바뀌지 않으므로 이름의 재료로 알맞다.
- **325~327행** `CreateSave`는 **월드 상태를 한 묶음으로 읽으므로 게임 루프 안에서만 부른다**고 주석이 말한다. `Hp` 같은 값은 읽을 때마다 보정되고, 위치와 HP와 `StateVersion`이 서로 맞는 시점의 사진이어야 하기 때문이다. 이 메서드가 돌려주는 `record`는 **불변 스냅샷**이다. 이후 DB 큐를 따라 다른 스레드로 가도 아무도 고치지 못한다(13.6).

DB에서 이 값들이 어떻게 반영되는지 한 줄을 읽자.

```csharp
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET MapId=@map,PositionX=@x,PositionY=@y,Hp=@hp,DeadAtUnixMs=@dead,StateVersion=StateVersion+1,LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now", token, ("@map", request.MapId), ("@x", request.PositionX), ("@y", request.PositionY), ("@hp", request.Hp), ("@dead", request.DeadAtUnixMs), ("@expiry", expiry), ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@version", request.ExpectedVersion), ("@now", now));
```
*`DBWorkerServer/CharacterRepository.cs:193`*

- `SET MapId=@map, PositionX=@x, PositionY=@y, Hp=@hp, DeadAtUnixMs=@dead, StateVersion=StateVersion+1, LeaseExpiresAtUnixMs=@expiry`. 저장 한 번이 **상태 다섯 개를 쓰고, 버전을 올리고, lease 만료 시각을 연장한다.**
- `WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now`. 주인(`OwnerId`)과 세대(`OwnerEpoch`), 낙관적 버전, lease 유효성 **넷을 모두** 맞는 경우에만 갱신된다. 영향 행이 1이 아니면(194행) 롤백하고 실패한다. 한 writer만 쓸 수 있게 하는 펜싱이 SQL 한 줄에 있다(27장).
- 또한 **주기 저장이 곧 writer lease 갱신이다.** 위치가 하나도 안 바뀐 캐릭터도 5초마다 저장해야 lease가 이어진다. 13.9에서 `Dirty`가 쓰이지 않는 이유와 연결된다.

그렇다면 레벨·경험치·골드는 어떻게 저장되는가? **보상 트랜잭션이 직접 쓴다.**

```csharp
            await ExecuteAsync(connection, transaction, "UPDATE Character SET Exp=@exp,Level=@level,Gold=@gold WHERE CharacterId=@id", token,
                ("@exp", exp), ("@level", level), ("@gold", gold), ("@id", request.CharacterId));
```
*`DBWorkerServer/CombatRepository.cs:125-126`*

처치 보상(`RewardAsync`)이 DB 트랜잭션 안에서 `Character` 테이블의 `Exp`, `Level`, `Gold`를 갱신한다. 경험치를 계산하는 것도 **DB 쪽**이다. 107행의 `ProgressAsync`가 DB의 현재 값을 읽어 오고(주인이 맞지 않으면 108~112행에서 롤백한다) 119~120행에서 더하고 레벨업 반복(123행)까지 한 뒤 125~126행에서 쓴다. Field는 결과(`CombatRewardData`)를 받아서 `ApplyReward`로 메모리 사본을 맞출 뿐이다. 그래서 크래시가 나도 이미 지급된 보상은 잃지 않고, Field는 레벨·경험치를 자기 마음대로 올릴 수 없다.

이제 "저장되는가"를 판정하는 흐름을 하나로 줄이자.

```mermaid
flowchart TD
  S["상태 하나"] --> A{"DB 트랜잭션이<br/>직접 쓰는가"}
  A -->|"예 레벨 경험치 골드<br/>장비 스킬"| DB1["즉시 저장<br/>커밋되면 안 잃는다"]
  A -->|"아니오"| B{"PlayerSave에<br/>들어 있는가"}
  B -->|"예 위치 맵 HP 사망시각"| DB2["사건 즉시 + 5초 주기<br/>크래시 시 최대 약 5초 손실"]
  B -->|"아니오"| C{"입장할 때 DB에서<br/>다시 만들 수 있는가"}
  C -->|"예 능력치 캐시"| RE["다시 계산한다<br/>저장할 필요 없다"]
  C -->|"아니오 버프 쿨다운 입력 시야"| LOST["재입장하면 사라진다"]
```

"재입장하면 사라진다"로 떨어지는 것들의 목록은 `PlayerSave`와 `RuntimeData`에 없는 것을 코드에서 하나씩 대조해 만들었다. 이 판정을 말로 하지 않고 **실행해서** 확인한 결과가 13.10의 실습 2다. 요지만 미리 적는다.

| 항목 | 저장하기 전 | 저장값으로 새로 만든 뒤 |
| --- | --- | --- |
| 위치 `X, Y` | 1400, 900 | 1400, 900 (저장본이 이어진다) |
| `Hp` | 70 | 70 |
| 마지막 입력 순번 | 5 | 0 |
| 방향 `DirectionX` | 1 | 0 |
| 7번 스킬 쿨다운 끝났나 | 아니오 | 예 |
| 방어 버프 값 | 20 | 0 |

(집필 중 `PlayerState`를 직접 만들고 `CreateSave`로 저장값을 뽑아 새 `PlayerState`를 만든 실험의 출력이다. 경험치는 `PlayerSave`에 열이 없다는 것으로 설명되므로 표에서 뺐다. 실험 코드는 13.10에 있다.)

### 13.3.5 `FieldNpc`: 같은 모델의 단순한 사촌

NPC는 `PlayerState`의 축소판이다. 같은 원칙(가변, 루프만 고침, `SnapshotVersion` 올림)을 더 작은 규모로 보여 준다. 클래스 선언과 속성은 `FieldNpc.cs:6~35`에 있다.

- **6~10행의 주석**은 역사를 말한다. 예전에는 NPCServer가 HP를 소유해 공격 한 번마다 서버 간 HTTP 왕복이 있었고 그 왕복이 게임 루프 안에 있었다. 지금은 **Field가 자기 맵의 NPC를 소유한다.** NPCServer는 Field가 맡지 않은 맵만 시뮬레이션한다(17장).
- **13~17행** 비공개 시간·순찰 상태. **19~35행** 공개 속성은 모두 `private set`이다(`NpcId`, `MapId`, `Type`은 `{ get; }`). 밖에서는 읽기만 하고, 바꾸는 길은 `Tick`, `TakeDamage`, `TryBeginAttack`, `Respawn` 네 메서드뿐이다. 캡슐화가 곧 "누가 바꿀 수 있는가"의 코드 표현이다.
- **24행** `Hp`는 `type.MaxHp`로 시작한다. NPC의 최대 HP는 표(`NpcTypeData`)에서 온다. 표를 읽기 전에 만든 NPC는 `Fallback`(HP 30)이다. 그래서 `LoadCatalogsAsync`가 NPC 배치를 **전투 수치 뒤에** 읽는다고 주석이 말한다(`FieldRuntime.cs:989`).
- **31~35행** `SnapshotVersion`과 `DeathSequence`. 뒤의 것은 "몇 번째 죽음인가"로 **보상 멱등 키의 일부**다(`KillRequestId`). 같은 시체로 두 번 보상받을 수 없게 한다.

피해와 부활을 본다.

```csharp
    /// <summary>실제로 들어간 피해를 돌려준다. 이미 죽었으면 0이다.</summary>
    public int TakeDamage(int damage, long timestamp)
    {
        if (!Alive) return 0;
        var dealt = Math.Min(Hp, Math.Max(1, damage));
        Hp -= dealt;
        SnapshotVersion++;
        if (Hp == 0) { _diedAtTimestamp = timestamp; DeathSequence++; }
        return dealt;
    }
```
*`FieldServer/World/FieldNpc.cs:61-70`*

```csharp
    private void Respawn()
    {
        Hp = Type.MaxHp;
        X = _spawn.SpawnX;
        Y = _spawn.SpawnY;
        _patrolTarget = 0;
        SnapshotVersion++;
    }
```
*`FieldServer/World/FieldNpc.cs:83-90`*

- `TakeDamage`는 이미 죽었으면 0을 돌려주고(64행), 실제 들어간 피해만 반환하며(65~66행), `SnapshotVersion`을 올리고(67행), 0이 되는 순간 사망 시각과 `DeathSequence`를 기록한다(68행). 플레이어의 `ApplyDamage`와 같은 모양이다.
- `Respawn`은 HP를 채우고 스폰 위치로 돌아가 `SnapshotVersion`을 올린다. 위치가 순간이동했다는 사실은 AOI가 좌표 비교로 감지하고, HP가 찼다는 사실은 `SnapshotVersion` 비교로 감지한다. 위치와 나머지를 **다른 장치로 감지**하는 이유다(16장).
- NPC의 사망 시각은 **단조 눈금**(`_diedAtTimestamp`)이다. 플레이어와 달리 저장하지 않으므로 벽시계가 필요 없다.

NPC의 생애를 상태도로 그리면 이렇다.

```mermaid
stateDiagram-v2
  [*] --> 살아있음: LoadNpcs로 배치
  살아있음 --> 살아있음: Tick 순찰 이동
  살아있음 --> 살아있음: TakeDamage 피해 일부
  살아있음 --> 죽음: TakeDamage 후 HP 0<br/>DeathSequence 증가
  죽음 --> 죽음: Tick 리스폰 시간 대기
  죽음 --> 살아있음: RespawnMs 경과<br/>HP 최대로 스폰 위치
```

그리고 NPC의 상태는 **어디에도 저장되지 않는다.** [단일 writer와 일관성](../part6-concurrency/ch27-single-writer-lease-epoch.md)의 저장 정책 표가 "활성 NPC 상태: Field 권위 메모리, 재시작 시 스폰 정의로 복구"라고 쓴다. 코드로 확인하면 `FieldWorld.LoadNpcs`(71~84행)가 시작할 때 **스폰 정의**에서 NPC를 새로 만든다. 서버가 재시작하면 모든 NPC가 가득 찬 HP로 스폰 위치에 다시 선다. 죽어서 리스폰을 기다리던 것도 즉시 살아난다.

### 13.3.6 격자 두 개와 시야 기억

공간 격자는 "이 근처에 누가 있는가"를 주변 밀도에 비례하는 비용으로 답하는 색인이다. [16장](ch16-aoi.md)이 자세히 다루므로 여기서는 **상태로서의 모습**만 본다.

```csharp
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
*`FieldServer/World/SpatialGrid.cs:25-37`*

- **17~18행**(`SpatialGrid.cs`, 위 인용 앞쪽) 자료 구조 두 개. `_cells`는 셀 → 엔티티 집합, `_placement`는 **엔티티 → 현재 셀**의 역방향 조회다. 후자 덕에 이동 때 격자 전체를 뒤지지 않고 이전 셀에서 빼고 새 셀에 넣는다.
- **25~37행** `Place`는 **멱등**하다. 같은 셀이면 아무것도 하지 않는다(30행). 그래서 `FieldWorld.Tick`이 틱마다 모든 플레이어에 대해 `Place`를 불러도(113행) 섹터 경계를 넘은 극소수만 실제 일을 한다.
- 이 클래스의 주석(12행)이 말한다. "이 자료는 Field 게임 루프 안에서만 만진다. 잠금이 없는 이유다."

격자는 **엔티티의 위치에서 파생된 색인**이다. 원본은 `PlayerState.X/Y`이고 격자는 그것을 빠르게 찾기 위한 사본이다. 사본이므로 위치를 직접 바꾸는 곳(`MoveTo`)이 있으면 격자를 함께 갱신해야 한다. `FieldWorld.Tick`은 이동이 끝난 뒤 한꺼번에 갱신하고(112행 주석), 부활·텔레포트처럼 위치가 통째로 바뀌는 경로는 `Reposition`(129행)을 따로 부른다(`ReviveAsync`, `TeleportAsync`). **`MoveTo`를 부르고 `Reposition`을 빠뜨리면 격자가 낡은 셀을 가리킨다.** 컴파일러가 잡아 주지 않는 약속이다(13.9).

시야 기억 `SessionVision`은 더 이상한 상태다. 이것은 **게임 월드의 상태가 아니라 클라이언트가 가진 지식에 대한 서버의 기록**이다.

```csharp
/// <summary>
/// 한 세션이 "지금까지 무엇을 얼마만큼 알고 있는가"다.
///
/// 담는 것은 전송한 값 자체다. 전송한 값을 들고 있으면 이번 tick의 진짜 상태와 비교하는 것만으로
/// Enter·Delta·Leave가 그대로 나온다. 사건을 큐에 쌓아 두는 방식과 달리, 보내지 못한 주기를
/// 통째로 건너뛰어도 다음 주기가 알아서 밀린 차이를 한 번에 담는다 — 느린 세션의 위치 delta 병합이
/// 따로 구현할 것 없이 여기서 나온다.
///
/// Field 게임 루프 스레드에서만 만진다.
/// </summary>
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
```
*`FieldServer/World/SessionVision.cs:3-33`*

- **16행** `Seen`은 `readonly record struct`다. 마지막으로 **보낸** X·Y(압축된 `ushort`), 바라보는 방향, 상태 버전, 보낸 주기. 진짜 상태가 아니라 "이 클라이언트가 알고 있을 값"이다.
- **주석(3~12행)의 설계 요지**: 사건을 큐에 쌓지 않고 **보낸 값 자체**를 기억한다. 그러면 이번 틱의 진짜 상태와 비교하는 것만으로 Enter·Delta·Leave가 나온다. 보내지 못한 주기를 통째로 건너뛰어도 다음 주기가 밀린 차이를 한 번에 담는다. 느린 클라이언트의 위치 델타 병합이 **따로 구현할 것 없이** 나온다. 상태를 "무엇이 일어났나"의 이벤트 목록이 아니라 "지금 어떤 모습인가"의 스냅샷으로 모델링하면 생기는 이점이다.
- **28~33행** `Reset`은 재접속·맵 전이 뒤에 부른다. 클라이언트가 아무것도 모르는 상태이므로 기억을 비우면 다음 주기가 전부 Enter로 다시 보낸다(`ResumeAsync`, `HandoverAsync`).

### 13.3.7 월드 밖에 있는 콘텐츠 상태

`FieldServer/World/` 폴더에는 `FieldContent.cs`라는 파일이 있다. 파일 이름만 보면 "필드 콘텐츠 상태"의 본체 같지만 열어 보면 `TradeSession` 하나가 들어 있다(`FieldContent.cs:5~18`의 클래스 주석이 거래 세션을 한 Field 안에 두는 이유를 설명한다).

그리고 이 객체를 쥐는 곳은 **`FieldWorld`가 아니라 `FieldRuntime`**이다.

```csharp
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly ConcurrentQueue<(FieldTransferRequest Request, long EnqueuedAt)> _transferRequests = new();
    private readonly ConcurrentQueue<RoutedPublicPacket> _publicPackets = new();
    // 클라이언트 패킷을 만드는 자리. 게임 루프 스레드만 쓰므로 하나를 계속 되쓴다.
    private readonly PacketFrameBuffer _publicFrame = new();
    private readonly Dictionary<string, DateTimeOffset> _transferReservations = [];
    // 진행 중인 거래. 캐릭터 번호 -> 세션. 두 사람이 같은 세션을 가리킨다.
    private readonly Dictionary<long, TradeSession> _trades = [];
    // 세션마다 아직 Gateway가 가져가지 않은 패킷 수. 밀린 세션의 시야 갱신을 건너뛰는 근거다.
    private readonly Dictionary<string, int> _pendingBySession = [];
    private readonly List<(PlayerState Player, PlayerSave Save)> _dueSaves = [];
    // 등록·해제 모두 게임 루프 커맨드에서 이뤄진다. 같은 캐릭터의 주기 저장과 마지막 저장을 직렬화한다.
    private readonly Dictionary<string, Task<bool>> _savesInFlight = [];
```
*`FieldServer/World/FieldRuntime.cs:41-53`*

- **41행** `_commands`는 13.5절의 주인공인 명령 큐다. 큐는 월드의 상태가 아니라 **월드로 들어가는 문**이다.
- **42~43행** 전이 요청과 Gateway로 나갈 패킷의 큐. 나가는 문이다.
- **46행** `_transferReservations`. 맵 전이를 위한 10초짜리 자리 예약이다(`PrepareTransferAsync`). 10장에서 "예약 단계는 없다"고 한 **입장**과는 다르다. 전이에는 prepare·commit·activate 3단계가 있고 그 첫 단계가 예약이다(18장).
- **48행** `_trades`는 `CharacterId → TradeSession`이고 두 사람이 **같은 세션 객체**를 가리킨다. 거래에 "서로 가까이 있어야 한다"는 제약이 있어서 두 사람은 반드시 같은 Field에 있다. 그래서 거래 세션을 Redis에 둘 이유가 없고 루프가 잠금 없이 다룬다(위 클래스 주석). [22장](../part5-content/ch22-quest-trade-party-chat.md)의 주제다.
- **50행** `_pendingBySession`은 Gateway가 아직 가져가지 않은 패킷 수다. 느린 클라이언트의 시야 갱신을 건너뛰는 근거이고(12장), 상태는 아니지만 월드에 대한 정책 결정이 이 숫자에 의존한다.
- **53행** `_savesInFlight`는 "지금 DB로 저장 중인 Task"다. 주기 저장과 마지막 저장을 **직렬화**하려는 장치이고(13.4.3), `PlayerState.Saving`과 짝이다.

이 목록이 말하는 것은 "게임 루프가 소유하는 상태"가 `FieldWorld`보다 넓다는 점이다. 이름은 `FieldWorld`지만 모델 전체는 **`FieldRuntime` + `FieldWorld` + `AdmissionRegistry`** 셋이다. 이 구분은 코드를 고칠 때 중요하다. 새 상태를 추가할 때 "`FieldWorld`에 넣을까 `FieldRuntime`에 넣을까"의 기준은 "틱이나 AOI가 읽는가"이다. 읽으면 `FieldWorld`, 명령 처리 중의 임시 장부이면 `FieldRuntime`이 자연스럽다. 이 기준은 코드 주석에 적힌 것이 아니라 현재 배치에서 읽어 낸 경험칙이다.

### 13.3.8 읽기 전용 표: 카탈로그

능력치·NPC 종류·스킬은 DB의 표를 시작할 때 한 번 읽어 메모리에 두는 **읽기 전용 자료**다.

```csharp
    private volatile IReadOnlyDictionary<(byte ClassCode, int Level), ClassStatData> _stats = new Dictionary<(byte, int), ClassStatData>();
    private volatile IReadOnlyDictionary<int, long> _needExp = new Dictionary<int, long>();

    public bool Loaded { get; private set; }

    /// <summary>표에 있는 가장 높은 레벨. 여기서 경험치는 더 이상 쌓이지 않는다.</summary>
    public int MaxLevel { get; private set; } = 1;

    public void Load(IEnumerable<ClassStatData> stats, IEnumerable<LevelExpData> levels)
    {
        _stats = stats.ToDictionary(stat => (stat.ClassCode, stat.Level));
        _needExp = levels.ToDictionary(level => level.Level, level => level.NeedExp);
        MaxLevel = _needExp.Count == 0 ? 1 : _needExp.Keys.Max();
        Loaded = true;
    }
```
*`FieldServer/World/StatCatalog.cs:17-31`*

- **`volatile`로 선언한 사전 참조**(17~18행)를 통째로 교체한다(`Load`, 27~28행). 읽는 쪽은 참조를 한 번 읽으면 **그 순간 사전은 아무도 고치지 않는 자료**다. 상태를 고치는 대신 새 사전을 만들어 포인터를 바꾸는 방식이다. 잠금 없이 안전한 이유다.
- 이 표는 `FieldRuntime.LoadCatalogsAsync`가 **게임 루프가 아닌 배경 태스크**에서 `Load`한다(`FieldRuntime.cs:957~1019`, 호출은 `ExecuteAsync`의 1318행). 루프가 읽는 중에 다른 스레드가 쓰는 드문 경우인데 참조 교체 하나라 안전하다.
- 다만 두 사전(`_stats`, `_needExp`)을 **따로 교체**하고 `Loaded`와 `MaxLevel`은 `volatile`이 아닌 일반 속성이라, 아주 짧은 순간에 새 능력치 표와 옛 경험치 표를 같이 볼 수 있다. 시작 직후 한 번이라 실제 위험은 작다고 판단하지만, "한 묶음으로 바뀌어야 하는 둘"이 따로 바뀐다는 점은 기록해 둔다(13.9).
- 못 읽는 동안은 `Fallback`(MaxHp 100, MoveSpeed 240 등)이 되지만, 그 구간의 Field는 readiness가 503이고 입장을 받지 않는다(`CatalogsReady`). 읽을 때까지 재시도한다(23장 23.5.4절).

---

## 13.4 수명: 입장에서 퇴장까지

### 13.4.1 엔티티 하나의 생애

`PlayerState`는 입장할 때 태어나서 퇴장할 때 버려진다. 그 사이에 몇 가지 단계를 거치고, 단계마다 "누가 이 객체를 붙들고 있는가"가 달라진다. 먼저 상태도로 본다.

```mermaid
stateDiagram-v2
  [*] --> 입장요청: JoinAsync
  입장요청 --> 거절: 등록소 거절<br/>lease 반납
  입장요청 --> 활성: 등록소 월드 격자에 등록
  활성 --> 전이중: BeginTransfer<br/>포털 또는 채널 변경
  전이중 --> 활성: CancelTransfer
  전이중 --> 퇴장처리: CommitTransfer 성공
  활성 --> 퇴장처리: LeaveAsync
  활성 --> 퇴장처리: 갱신 끊겨 TakeExpired
  활성 --> 퇴장처리: DrainAsync 종료
  퇴장처리 --> 저장반납: 월드에서 제거됨
  저장반납 --> [*]
  거절 --> [*]
```

같은 이야기를 "무엇이 언제부터 언제까지 존재하는가"로 다시 그린 것이 다음 그림이다. 세로 점선이 지금 단계이고 12초마다 처음으로 돌아간다. 정지해서 봐도 왼쪽에서 오른쪽으로 읽힌다.

![엔티티 하나의 수명과 보유물을 여섯 단계로 보여 주는 애니메이션](../images/ch13-entity-lifecycle.svg)

그림에서 놓치기 쉬운 것이 세 가지다.

1. **DB의 writer lease가 월드 등록보다 먼저 생기고 나중에 사라진다.** lease를 잡은 뒤에야 등록하고, 월드에서 뺀 뒤에야 마지막 저장하고 반납한다. 남의 상태를 건드릴 수 없는 구간이 항상 우리 상태 구간을 감싼다.
2. **월드에서 빠진 뒤에도 `PlayerState` 객체는 살아 있다.** ⑤에서 월드와 등록소가 객체를 놓지만 ⑥의 마지막 저장은 그 객체에서 `PlayerSave`를 만든다. 객체의 수명이 월드 소속 기간보다 길다.
3. **남의 시야 기억은 월드에서 빠진 뒤에야 지워진다.** 다음 AOI 주기(2틱)에 `Leave`가 나가야 상대 클라이언트 화면에서 사라진다. 월드에서 빠지는 순간과 화면에서 사라지는 순간 사이에 짧은 틈이 있다.

### 13.4.2 전이 중, 퇴장, 저장: 코드로 확인

**입장 실패의 보상**은 [10장](../part3-entry/ch10-gateway-field-entry.md)에서 봤다. `JoinAsync`의 94~99행이 등록소 거절 때 writer lease를 곧바로 반납한다.

**전이 중 플래그**는 틱이 켠다. 포털 위에 서 있으면 `BeginTransfer`로 `Transferring`을 `true`로 바꾸고 전이 요청 큐에 넣는다.

```csharp
        foreach (var player in _world.Players)
        {
            if (player.Transferring || player.Dead || !MapCatalog.TryGetPortal(player.MapId, player.X, player.Y, out var portal)) continue;
            // 상한을 넘겼으면 전이를 시작하지 않는다. 시작해 두고 요청을 버리면 플레이어가 전이 상태에 갇힌다.
            if (_transferRequests.Count >= MaxPendingTransferRequests) { ReportRejected("transfer request"); continue; }
            if (!player.BeginTransfer()) continue;
```
*`FieldServer/World/FieldRuntime.cs:1327-1332`*

- **1329행** 이미 전이 중이거나 죽었거나 포털 위가 아니면 건너뛴다. 죽은 사람은 포털을 못 탄다.
- **1331행** 요청 큐가 가득 차면 **전이를 시작하지 않는다.** 주석이 이유를 말한다. `BeginTransfer`로 플래그를 켠 뒤 요청을 버리면 플레이어가 영영 "전이 중"에 갇혀 이동도 전투도 못 한다. 플래그를 켜는 순서가 곧 정합성이다.
- **1332행** `BeginTransfer()`는 이미 전이 중이면 `false`를 돌려주므로 같은 틱에 두 번 시작되지 않는다.

`Transferring`이 켜지는 동안 `SetInput`은 입력을 거절하고(136행) `FieldRuntime`의 명령도 대부분 이 플래그를 본다. 전이가 끝나면 `CommitTransferAsync`(`FieldRuntime.cs:1093~1116`)가 저장하고 lease를 반납하고 등록소에서 뺀다. 전이 절차 전체는 [18장](ch18-transition-leave-save.md)이 다루고, 여기서는 **이 한 메서드가 `PlayerState`를 어떻게 다루는지**만 읽는다.

- **1097~1098행** 확인 조건이 다섯이다. 입장 주소, Gateway, 세션, route epoch, 그리고 **지금 전이 중인가**(`found.Transferring`). 하나라도 틀리면 `player`가 `null`이라 `false`다.
- **1103~1108행** 목적지가 막혀 있으면 전이를 접고 `CancelTransfer`로 플래그를 푼다. 주석이 이유를 말한다. 그대로 두면 "전이 중"에 갇힌다.
- **1109행** 진행 중인 주기 저장이 있으면 끝나기를 기다린다. 두 저장이 겹쳐 `StateVersion`이 충돌하지 않게 한다.
- **1110~1112행** 저장 값은 **현재 위치가 아니라 목적지(`TargetMapId`, `TargetX`, `TargetY`)**로 만든다(`CreateSave(mapId, x, y)`). 저장이 실패하면 전이를 접는다.
- **1113~1114행** lease를 반납하고 등록소에서 뺀다. 이 순간 이 Field에서의 `PlayerState`는 월드 소속이 끝난다. 목적지 Field는 `JoinAsync`로 **새 `PlayerState`**를 만든다(13.2.4).

**퇴장**은 네 갈래가 한 곳으로 모인다. 사용자 퇴장·Gateway의 정리(`LeaveAsync`), 갱신 끊김(`CleanExpiredAsync`), 종료(`DrainAsync`), 전이(`CommitTransferAsync`). 앞의 셋은 모두 같은 모양이다.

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

- **1244~1252행** 루프 안에서 한 번에 세 가지를 한다. 대기 패킷 수 정리, 진행 중인 거래 취소(주석: 남은 쪽이 영영 기다리지 않게), **등록소에서 제거**(`_registry.Leave`가 월드·색인까지 지운다), 진행 중인 저장 Task 가져오기. 돌려주는 값은 **제거된 `PlayerState`와 진행 중이던 저장**이다.
- **1253행** 이미 없으면 `true`다. 이 호출은 **멱등**하다. Gateway가 재시도해도 안전하다.
- **1254행** 월드에서 이미 뺀 `PlayerState`로 `SaveAndReleaseAsync`를 부른다. 이 시점부터 이 객체는 **틱이 더 이상 건드리지 않으므로** 저장이 끝날 때까지 안전하게 들고 있다.

세 사전에서 지우는 곳은 등록소의 이 메서드다.

```csharp
    private void RemoveUnsafe(string id, Entry entry)
    {
        _entries.Remove(id);
        _byAccount.Remove(entry.Request.AccountId);
        _byCharacter.Remove(entry.Request.CharacterId);
        _world.Remove(id, out _);
    }
```
*`FieldServer/AdmissionRegistry.cs:197-203`*

- 항목, 계정 색인, 캐릭터 색인, 그리고 `_world.Remove`(월드의 두 사전과 격자). **네 군데를 한 호출에서** 지운다. 13.2.3에서 말한 "참조 세 곳을 모두 빼야 한다"가 여기서 지켜진다. 이 메서드의 이름이 `RemoveUnsafe`인 이유는 `lock` 안에서만 불러야 하기 때문이다. 호출자(`Leave`, `TakeExpired`)가 `lock (_gate)` 안에서 부른다.

`SaveAndReleaseAsync`는 13.4.4에서 본다. 한 가지만 먼저 짚자. **전이 중 플래그(`Transferring`)와 `Dead`, `Saving`은 모두 `PlayerState` 객체 안의 불리언이다.** 상태 기계를 `enum`으로 만들지 않고 독립된 플래그 여러 개로 둔 설계다. 장점은 "죽은 채로 전이 중인" 같은 조합을 자연스럽게 표현한다는 것이고, 단점은 **허용되지 않는 조합**(예: 죽은 채 포털 통과)을 막으려면 곳곳에 검사가 필요하다는 것이다. 위 1329행의 `player.Dead` 검사가 그 예다. 어디선가 검사를 빠뜨리면 컴파일러가 알려 주지 않는다.

### 13.4.3 저장의 상태 기계

저장은 "마지막에 한 번"이 아니라 **주기적으로, 그리고 사건 때마다** 일어난다. `PlayerState`에는 저장 진행을 위한 상태가 따로 있다(`PlayerState.cs:261~282`).

- **264행** `Saving`이 켜져 있으면 새 저장을 시작하지 않는다. **한 캐릭터당 진행 중인 저장은 최대 하나다.** 둘이 겹치면 같은 `StateVersion`으로 두 요청이 나가 하나가 낙관적 버전 충돌로 실패한다.
- **265~267행** `Saving`을 켜고, 급한 저장 표시를 내리고, **그 순간의** `PlayerSave`를 만든다. 사진을 먼저 찍고 보내는 순서다.
- **271~274행** `UrgentSavePending`은 "진행 중인 저장이 끝난 뒤 한 번 더 저장해야 하는" 사건 표시다. 사망·부활이 주기 저장 도중에 일어나면 그 결과는 이미 나간 저장에 없다.
- **276~282행** 주기를 결정한다. 기준 시각과 간격이다.
- **287~292행** `SaveOffset`은 캐릭터 번호에 곱셈 해시(`2654435761`은 Knuth의 곱셈 해시 상수다)를 써서 첫 저장 시각을 0~5초 사이로 흩는다. 연속 번호가 뭉치지 않게 한 것이다. `FieldWorldSaveScheduleTests`가 "연속 200명의 첫 저장이 어느 50ms 창에도 20명 이상 몰리지 않는다"를 검증한다(13.10).

저장이 끝났을 때의 처리는 다음 두 메서드다.

```csharp
    public void Saved(RuntimeData runtimeData, PlayerSave saved)
    {
        StateVersion = runtimeData.StateVersion;
        if (X == saved.X && Y == saved.Y && MapId == saved.MapId && Hp == saved.Hp && DeadAtUnixMs == saved.DeadAtUnixMs) Dirty = false;
        Saving = false;
        _lastSuccessfulSaveTimestamp = _time.GetTimestamp();
    }

    public void SaveFailed() { Saving = false; if (_time.GetElapsedTime(_lastSuccessfulSaveTimestamp) >= SaveFailureLimit) MovementBlocked = true; }
```
*`FieldServer/World/PlayerState.cs:294-302`*

- **294~300행** `Saved`는 저장 성공 때 부른다. DB가 돌려준 새 `StateVersion`을 받고, 저장한 값과 지금 값이 같으면 `Dirty`를 끄고, `Saving`을 끈다. **저장하는 동안 위치가 바뀌었으면 `Dirty`가 남는다.**
- **302행** `SaveFailed`는 `Saving`을 끄고, **마지막 성공 저장 이후 10초가 지났으면 `MovementBlocked = true`**로 바꾼다. DB가 10초 넘게 응답하지 않으면 새 이동을 받지 않는다는 보호다. 돌려놓는 코드는 없다(13.8).

월드 쪽에서 "누가 지금 저장할 차례인가"를 고르는 곳은 한 메서드다.

```csharp
    /// <summary>
    /// 이번 틱에 저장할 차례인 캐릭터를 고른다. 차례를 먼저 다음 주기로 옮겨 DB가 느려도 주기가 밀리지 않는다.
    /// </summary>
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
*`FieldServer/World/FieldWorld.cs:50-61`*

- **55~60행** 플레이어를 훑으며 차례가 된 캐릭터를 모은다. **차례를 먼저 다음 주기로 옮기고**(58행) 그다음에 저장을 시작한다(59행). 주석이 이유를 말한다. DB가 느려도 주기가 밀리지 않는다. 저장이 끝나기를 기다렸다가 다음 주기를 세면 느린 DB 한 번에 모든 캐릭터의 일정이 한없이 늦춰진다.
- **57행** `IsSaveDue`만 보고 `Dirty`는 **보지 않는다.** 위치가 하나도 안 바뀐 캐릭터도 5초마다 저장 대상이다. 앞에서 본 대로 저장이 lease 갱신을 겸하므로 필요한 동작이지만, 그렇다면 `Dirty` 필드는 읽는 곳이 없다. 13.9에서 다시 다룬다.

저장 결과를 월드에 반영하는 것은 **큐를 거쳐 루프로 돌아온 뒤**에 한다.

```csharp
    private void CompleteSave(PlayerState player, PlayerSave save, RuntimeData? runtime, bool tracksInFlight, CancellationToken token)
    {
        if (runtime is not null) player.Saved(runtime, save);
        else player.SaveFailed();
        if (tracksInFlight) _savesInFlight.Remove(player.Admission.AdmissionId);
        // 주기 저장 도중 사망·부활했다면 그 결과는 앞 저장에 없으므로, 바로 최신 상태를 한 번 더 보낸다.
        if (player.UrgentSavePending && player.TryBeginSave(out var urgent)) BeginPeriodicSave(player, urgent, token);
    }
```
*`FieldServer/World/FieldRuntime.cs:1371-1378`*

- **1359행**(`PersistAsync`, `FieldRuntime.cs:1357~1369`) 저장은 `await`로 DB를 기다린다. 이 줄 뒤의 코드는 **루프가 아닌 스레드**에서 돈다.
- **1362, 1365행** 결과로 `PlayerState`를 고치지 않고 `_commands`에 **완료 커맨드를 넣는다.** 다음 틱에 루프가 꺼내 `CompleteSave`를 실행한다(1371~1378행). 비동기 완료가 상태를 직접 바꾸지 않고 큐를 다시 거치는 것이 13.5절의 핵심 규칙이다.
- **1367행** 실패 로그에서 `player.Admission.CharacterId`를 읽는다. 루프 밖에서 `PlayerState`를 읽는 한 예다. 읽는 값이 입장 동안 안 바뀌는 값이라 안전하지만 타입이 보장하는 것은 아니다(13.5.4).
- **1377행** `CompleteSave`는 `UrgentSavePending`이면 곧바로 한 번 더 저장한다. 사망이 저장 도중에 일어난 경우를 구한다. `FieldRuntimeUrgentSaveTests`가 이 경로를 시험한다.

### 13.4.4 마지막 저장과 반납

월드에서 뺀 뒤의 마지막 일이다.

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

- **1396행** 진행 중인 저장을 먼저 기다린다. 그 저장이 `StateVersion`을 올릴 것이므로, 이 저장을 만들 때는 **그 뒤의 최신 버전**이어야 한다.
- **1397행** `OnLoopAsync(createSave)`로 루프에서 저장본을 만든다. 월드에서는 빠졌지만 객체는 살아 있으므로 `CreateSave`가 가능하다. 주석(`PlayerState.cs:325`)대로 `CreateSave`는 루프에서만 부른다.
- **1398~1402행** 마지막 저장이 실패해도 **로그를 남기고 계속 간다.** "마지막 주기 저장 이후의 진행을 잃는다"고 적는다.
- **1403~1404행** 저장 성공 여부와 상관없이 **lease를 반납한다.** 실패한 저장 때문에 lease를 쥔 채 두면 다음 입장이 20초 동안 `Busy`가 되기 때문이다. 대신 그 사이 쌓인 변화는 잃는다. 정합성(두 writer가 없다)이 가용성(방금 변화)보다 앞선다는 선택이다. 테스트 `FieldRuntimeLeaveTests`가 "마지막 저장이 실패해도 lease를 반납한다"를 확인한다.

### 13.4.5 재접속: 객체는 그대로, 세션만 바뀐다

끊겼던 사용자가 돌아오면 `PlayerState`는 월드에 그대로 서 있다. 바뀌는 것은 **세션 번호**와 **시야 기억**뿐이다.

```csharp
    public bool Rebind(string gatewayInstanceId, string admissionId, string sessionId, out PlayerState player)
    {
        lock (_gate)
        {
            player = null!;
            if (string.IsNullOrEmpty(sessionId) || !_entries.TryGetValue(admissionId, out var entry)
                || entry.Request.GatewayInstanceId != gatewayInstanceId) return false;
            // Entry.Request는 PlayerState.Admission과 같은 객체다. 여기만 고치면 양쪽이 함께 바뀐다.
            entry.Request.SessionId = sessionId;
            _entries[admissionId] = entry with { LastRenewedTimestamp = _timeProvider.GetTimestamp() };
            player = entry.Player;
            return true;
        }
    }
```
*`FieldServer/AdmissionRegistry.cs:105-118`*

- **110~111행** 세션 번호가 비어 있지 않고, 입장 항목이 있고, **그 입장의 주인 Gateway가 맞을 때만** 다시 묶는다. 남의 입장을 자기 것이라 우기지 못한다.
- **112~113행** 주석이 눈여겨볼 사실을 알려 준다. **`Entry.Request`는 `PlayerState.Admission`과 같은 객체**다. 여기서 `SessionId`만 고치면 양쪽이 함께 바뀐다. `FieldJoinRequest`는 `{ get; set; }`의 가변 클래스이므로 가능한 일이다. 이 객체가 등록소와 `PlayerState` 사이에서 **공유되는 가변 상태**라는 점을 13.6에서 다시 다룬다.
- **114행** `LastRenewedTimestamp`도 함께 새로 쓴다. 재접속 직후에 만료로 걷히지 않게 한다.

`ResumeAsync`(1168~1189행)는 이 호출 뒤에 `player.Vision.Reset()`(1172행)을 부르고 진행 상황·스킬 목록·장비를 다시 보낸다. 클라이언트 화면이 비어 있으므로 **그 클라이언트가 안다고 믿던 것을 지우고** 처음부터 알려 준다. 이것이 `SessionVision`이 "월드의 상태가 아니라 클라이언트 지식의 기록"이라는 말의 의미다. 클라이언트 쪽이 바뀌면 서버 쪽 기억을 지워야 한다.

`HandoverAsync`(1139~1162행)도 같은 모양이다. 다른 점은 입장의 **주인 Gateway 이름까지** 바꾼다는 것이다(`AdmissionRegistry.Handover`). [11장](../part3-entry/ch11-session-lifecycle.md)이 다룬다.

---

## 13.5 한 스레드만 바꾸는 구조와 그 경계

### 13.5.1 명령 큐: 상태로 들어가는 유일한 문

이 장에서 가장 중요한 그림이다. 여러 스레드에서 오는 요청이 하나의 큐를 거쳐 게임 루프로 들어가고, 바깥으로는 사본만 나간다.

![여러 스레드의 요청이 명령 큐를 거쳐 게임 루프로 들어가고 바이트 사본과 저장 레코드만 나가는 애니메이션](../images/ch13-thread-boundary.svg)

이 구조는 **액터 모델**과 같은 모양이다. 상태를 가진 하나의 실행 주체(루프)가 있고, 바깥은 그 상태를 직접 만지지 않고 **메시지(명령)를 보낸다.** 이동 입력 같은 "답이 필요 없는" 명령은 동작만 큐에 넣고 돌아온다.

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

- **123행** 큐가 이미 8,192건이면 **거절하고 돌아온다.** 이동 입력은 돌려줄 답이 없으므로 소리 없이 버려진다(`ReportRejected`가 지표로는 센다). 큐를 무한히 쌓지 않는 배압이다(26장).
- **124행** 도착한 순간의 시각을 **지금** 읽는다. 주석이 이유를 말한다. 입력 빈도 제한이 처리 시각이 아니라 도착 시각으로 판정되어야 한다. 루프가 밀려 늦게 처리해도 클라이언트가 보낸 빈도는 변하지 않는다.
- **125~130행** 큐에 넣는 것은 **람다 하나**다. 검증(주인 Gateway·세션·route epoch, 127~128행)과 상태 변경(`ApplyMove`, 129행)이 모두 **루프 안에서** 실행된다. 이 호출이 하는 일은 큐에 넣는 것뿐이다.

질문에 답이 필요한 명령은 `TaskCompletionSource`로 결과를 돌려받는다.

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

- **1410행** `TaskCompletionSource<T>`에 `RunContinuationsAsynchronously`를 준다. 이 옵션이 없으면 `SetResult`를 부르는 **루프가 `await` 이후의 코드를 그 자리에서 실행**해 버린다. 호출자의 이어지는 코드(DB 호출 등)가 루프 안에서 돌아 틱이 길어진다. 옵션 하나가 루프를 보호한다.
- **1411~1416행** 큐가 가득 차면 `InvalidOperationException`을 실어 돌려준다. 호출자는 예외를 받는다. 이동 입력처럼 조용히 버리지 않는다. 답을 기다리는 쪽은 실패를 알아야 하기 때문이다.
- **1417행** 람다는 `try`/`catch`로 `operation()`의 예외를 `SetException`으로 호출자에게 넘긴다. **루프가 이 람다 때문에 죽지 않는다.**
- **1418행** `WaitAsync(token)`으로 호출자의 취소를 받는다. 이 취소는 **기다리는 쪽만** 풀어 준다. 큐에 들어간 람다는 취소와 상관없이 **그대로 실행된다.** 호출자가 취소해도 상태 변경은 일어난다는 뜻이다(13.5.4).
- 위 주석(1407행)에 "저장 완료 같은 내부 콜백은 여기를 거치지 않으므로 상한과 무관하게 항상 처리된다"고 있다. 내부 콜백은 `_commands.Enqueue`로 직접 넣는다. 바깥 요청 폭주가 내부 완료 처리를 막지 못하게 한 구분이다.

루프는 한 틱에 큐를 **통째로 비운다.**

```csharp
        var processedCommands = 0;
        while (_commands.TryDequeue(out var command)) { RunCommand(command); processedCommands++; }
        _world.Tick(_time.GetTimestamp());
```
*`FieldServer/World/FieldRuntime.cs:1324-1326`*

한 줄이 말하는 것이 많다. `TryDequeue`가 `false`가 될 때까지 계속 꺼내므로 **틱이 시작한 이후에 들어온 명령까지 같은 틱에서 처리될 수 있다.** 큐 처리량이 틱당 제한 없이 흘러가는 대신 폭주하면 틱이 늘어난다는 뜻이다. [12장](ch12-tick-loop.md)이 그 효과를 다룬다. 명령 하나는 `RunCommand`가 감싸 예외를 삼키고 지표로 센다.

**예외를 삼킨다는 것**은 그 명령이 절반만 상태를 바꿨다면 그대로 남는다는 뜻이다. 루프를 죽이지 않는 대가다(13.8). 이 보호는 `FieldRuntimeResilienceTests`가 "실패한 루프 커맨드 뒤에도 다음 커맨드를 처리한다"로 확인한다.

### 13.5.2 "한 스레드"는 무슨 뜻인가

주석과 문서는 "게임 루프 **스레드**에서만"이라고 쓴다. 정확히 읽어야 한다.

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

- **1301~1306행** 루프는 `PeriodicTimer`를 `await`한다. `await` 뒤의 코드는 **스레드 풀의 아무 스레드**에서 돈다. 따라서 이 서버에는 "게임 루프 전용 스레드"가 **없다.** 틱마다 다른 풀 스레드에서 `RunTick`이 실행될 수 있다.
- 그런데도 안전한 이유는 `RunTick`이 **동기 메서드**라는 점과 틱이 **겹치지 않는다**는 점이다. `while`이 `await timer.WaitForNextTickAsync`를 한 번에 하나씩 기다리고, 다음 `RunTick`은 앞 `RunTick`이 끝난 뒤에야 시작한다. `await`는 앞 틱의 쓰기가 다음 틱에 **보이도록** 메모리 순서도 보장한다.
- 즉 "한 스레드"의 정확한 뜻은 **"어느 순간에도 이 상태를 만지는 코드가 하나뿐이다"(상호 배제)**이지 "항상 같은 OS 스레드"가 아니다. 대부분의 설명이 두 뜻을 섞어 쓰는데, 코드를 읽을 때는 뒤의 뜻을 기억하자. 전용 스레드로 바꾸면 얻는 것(스레드 선호도, 지연 변동 감소)과 잃는 것(스레드 하나를 상시 점유)은 [24장](../part6-concurrency/ch24-thread-model.md)에서 서버 전체의 스레드 지도로 비교한다.
- **1300행** 카탈로그 읽기는 `.Observe(...)`를 붙여 배경으로 돌린다. 이 태스크의 예외가 조용히 사라지지 않게 하는 도우미다(25장).

한 가지가 더 있다. **상태를 만지는 코드는 반드시 큐를 거쳐 루프로 돌아와야 한다.** `await` 뒤에는 루프가 아니기 때문이다. 이 규칙을 보여 주는 가장 좋은 예가 NPC 공격이다.

### 13.5.3 비동기 결과가 돌아올 때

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

- **254~267행** 검사와 변경이 **모두 한 번의 `OnLoopAsync` 안**에서 끝난다. 쿨다운 확인(259행), NPC 확인(260행), 사거리 확인(263행), 쿨다운 시작(265행), 피해(266행)가 사이에 `await` 없이 이어진다. **검사하고 바꾸기 사이에 다른 명령이 끼어들 수 없다.** 락 없이 얻는 원자성이다.
- **256행** `current != player`가 낯설다. 이미 `_world.TryGet`으로 찾았는데 왜 **참조까지** 비교할까?
- **269행** 이 줄부터는 루프가 아니다. 처치했으면 `GrantKillRewardAsync`가 DB 왕복을 한다.

참조 비교의 이유는 DB 왕복이 끝나고 돌아오는 코드에 있다.

```csharp
        await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player) return 0;
            var leveledUp = reward.Data.LeveledUp;
            current.ApplyReward(reward.Data);
```
*`FieldServer/World/FieldRuntime.cs:338-342`*

보상이 DB에 커밋된 뒤 루프로 돌아오는 자리다. **340행에서 다시 한 번 월드를 조회하고 `current != player`로 같은 객체인지 확인한다.** DB를 기다린 사이에 그 캐릭터가 나갔을 수도 있고, 나갔다가 같은 `AdmissionId`로 다시 들어왔을 수도 있다. 열쇠(`AdmissionId`)만 같고 **객체는 다른** 경우를 구분하는 것이 참조 비교다. 앞서 본 대로 맵·채널 전이는 `AdmissionId`를 유지하면서 `PlayerState`를 새로 만든다(13.2.4). 그러므로 같은 Field로 돌아오는 전이가 이론상 가능하고, 이때 옛 객체의 보상 결과가 새 객체에 적용되는 일을 이 한 줄이 막는다.

```mermaid
sequenceDiagram
  autonumber
  participant L as 게임 루프
  participant X as 보상 태스크
  participant D as DBWorker
  L->>L: OnLoopAsync 공격 검사와 피해
  L-->>X: Kill 정보 (처치함)
  X->>D: RewardAsync (경험치 골드 드롭, 멱등 키)
  Note over L: 그동안 루프는 계속 돈다<br/>이 캐릭터가 나갈 수도 있다
  D-->>X: CombatRewardData
  X->>L: OnLoopAsync 요청
  L->>L: TryGet 후 current == player 인가
  alt 같은 객체
    L->>L: ApplyReward 와 알림
  else 나갔거나 다른 객체
    L->>L: 아무것도 하지 않는다
  end
```

이 확인이 "아무것도 하지 않는다"로 끝나는 경우에도 **DB에는 이미 보상이 반영되었다**(멱등 키와 `OwnerEpoch`가 보호한다). 메모리와 클라이언트만 반영이 안 되는 것이고, 다음 입장 때 DB의 값으로 다시 시작하므로 나중에 맞춰진다. 이것이 "원본은 DB, Field는 사본"인 항목(레벨·경험치·골드)의 이점이다. 틱에서 직접 숫자를 올렸다면 이런 복구가 없다.

같은 패턴이 다른 곳에도 있다. 상점·우편·퀘스트·거래가 부르는 `CanUseServiceAsync`도 `current == player`를 쓴다(`FieldRuntime.cs:510~513`).

### 13.5.4 경계의 예외들: 정말 한 스레드만 바꾸는가

"루프만 만진다"는 규칙은 코드베이스 전체에서 **관례**다. 컴파일러가 강제하지 않는다. 읽으면서 찾은 예외를 모두 적는다.

| 상태 | 만지는 스레드 | 보호 방법 | 평가 |
| --- | --- | --- | --- |
| `FieldWorld` 사전·격자, `PlayerState`, `FieldNpc` | 루프 | 직렬 실행 | 규칙대로 |
| `AdmissionRegistry` 항목·색인 | 루프 + **HTTP 스레드**(`Renew`) | `lock (_gate)` | 안전. 13.5.4.1 |
| `_tick`, `_lastTickAt`, `_droppedQueueItems` 같은 카운터 | 루프가 쓰고 헬스체크 등이 읽음 | `Interlocked` | 안전 |
| 세 카탈로그 | 배경 태스크가 쓰고 루프가 읽음 | `volatile` 참조 교체 | 안전. 단 13.3.8의 틈 |
| `_commands` | 여럿이 넣고 루프가 꺼냄 | `ConcurrentQueue` | 안전 |
| `_publicPackets`, `_transferRequests` | 현재 코드에서는 넣는 곳과 꺼내는 곳이 모두 루프 안(`TakeOutboundAsync`가 `OnLoopAsync` 안에서 꺼낸다) | `ConcurrentQueue` | 동작에는 해가 없다. 다만 `ConcurrentQueue`가 필요한지는 의문이다([24장 24.4.2](../part6-concurrency/ch24-thread-model.md)가 코드로 따진다) |
| `PlayerState.Anomalies.RecordKill` | **루프가 아닌 스레드** | 없음 | **위반. 13.5.4.2 (고침: `OnLoopAsync` 안으로 이동)** |
| `PlayerState`의 읽기 전용 값 | 루프 밖에서 읽음 | 관례 | 동작하지만 타입이 보장 안 함. 13.5.4.3 |

#### 13.5.4.1 등록소는 두 스레드가 나눠 쓴다

Gateway의 갱신은 HTTP로 들어오며 루프를 거치지 않는다.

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

`registry.Renew`를 **`FieldRuntime`을 거치지 않고** 직접 부른다(174행). 그래서 `AdmissionRegistry`는 자체 `lock`으로 사전을 지키고, `Renew`는 **월드를 건드리지 않는다.** `AdmissionRegistry.Renew`(`AdmissionRegistry.cs:143~165`)의 주석이 이를 명시한다.

- **144~146행 주석** HTTP 스레드에서 불리므로 월드를 건드리지 않는다. 이미 만료된 입장은 "없음"으로만 답하고 **제거와 마지막 저장은 루프의 `TakeExpired`가 맡는다.**
- **155~158행** 갱신은 `LastRenewedTimestamp`만 바꾼다. 월드의 `PlayerState`는 읽지도 쓰지도 않는다.
- 이 분업이 중요한 이유는 갱신이 **루프가 막혀도 계속 와야** 하기 때문이다. 루프가 한 틱 밀렸다고 갱신 응답까지 밀리면 Gateway가 "이 Field는 죽었다"고 오판할 수 있다.

이 때문에 등록소와 월드의 **일관성 조건**은 한 가지 약속에 기댄다. **등록소를 바꾸는 `Join`·`Leave`·`TakeExpired`·`Rebind`·`Handover`는 모두 `OnLoopAsync` 안에서 호출한다.** 그래야 등록소를 바꾸면서 월드도 함께 바꿀 때 월드는 루프만 만진다. 이 약속은 코드 구조(호출자가 모두 `FieldRuntime`)에서 지켜지고 있고, 등록소 클래스 자체는 호출 스레드를 검사하지 않는다.

#### 13.5.4.2 코드에서 찾은 위반: `RecordKill`

앞의 처치 보상 코드를 다시 보자. `RewardAsync`를 `await`한 **뒤**의 줄이다.

```csharp
        var drops = _npcTypes.RollDrops(kill.Type.NpcTypeId, Random.Shared);
        var partyMembers = await OnLoopAsync(() => ExpShareTargets(player), token);
        var reward = await _dbWorker.RewardAsync(new CombatRewardRequest
        {
            WorldId = _options.WorldId,
            RequestId = KillRequestId(_options.WorldId, kill.NpcId, kill.DeathSequence,
                player.Admission.CharacterId, player.OwnerEpoch),
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            ClassCode = player.Appearance.ClassCode,
            NpcTypeId = kill.Type.NpcTypeId,
            Exp = kill.Type.ExpReward,
            Gold = kill.Type.GoldReward,
            ItemCodes = [.. drops],
            PartyMemberIds = partyMembers,
        }, token);

        if (reward.Result != 0 || reward.Data is null)
        {
            _logger.LogWarning("Kill reward failed. Character={CharacterId} Npc={NpcId} Result={Result}", player.Admission.CharacterId, kill.NpcId, reward.Result);
            return;
        }

        player.Anomalies.RecordKill(_time.GetTimestamp());
```
*`FieldServer/World/FieldRuntime.cs:306-330`*

**330행**의 `player.Anomalies.RecordKill(...)`은 308행의 `await _dbWorker.RewardAsync(...)` 뒤에 있다. 루프가 아닌 스레드에서 실행된다는 뜻이다. 그런데 `AnomalyWatch`는 이렇게 선언한다.

```csharp
/// Field 게임 루프 스레드에서만 만진다.
```
*`FieldServer/World/AnomalyWatch.cs:16`*

그리고 `RecordKill`은 비공개 `Queue<long>`(`_kills`)을 고치고(59~60행) 조건에 따라 `Raise`로 `HashSet`과 `Queue<string>`(`_raised`, `_pending`)을 고친다(61, 84행). 반대편에서 루프의 `ReportAnomalies`는 같은 `_pending`에서 `Dequeue`한다(`AnomalyWatch.cs:77`). **한 쪽은 풀 스레드, 한 쪽은 루프에서 같은 `Queue`를 동시에 고칠 수 있다.**

- **영향의 크기**: `Raise`는 시간당 600처치를 넘길 때만, 그것도 종류마다 한 번만 큐에 넣는다(`_raised`). 평소에는 `_kills`만 고치고 `_kills`를 읽는 곳은 `RecordKill`뿐이라 같은 캐릭터의 두 보상 태스크가 겹쳐야 문제가 된다. 그래서 **정상 플레이에서 터질 가능성은 매우 낮다.**
- **하지만 주석은 거짓이 되었다.** 이 클래스의 주석이 "루프에서만 만진다"고 말하는데 코드는 그렇지 않다. 규칙이 코드 구조가 아니라 주석에 있다는 사실이 드러나는 지점이다.
- 고치는 법은 간단하다. 330행을 `OnLoopAsync` 안(보상을 적용하는 338행 이후의 블록)으로 옮기면 된다. 다음 장들에서 고치지는 않고 약점 표에 적는다(13.9).
- **이 지적은 코드를 읽고 낸 것이며 재현하지 않았다.** 확인하려면 같은 캐릭터가 거의 동시에 둘 이상 처치하게 하고 시간당 600처치 임계를 낮춰서 `Queue` 손상을 노려야 한다. 재현이 어려운 종류의 버그라는 점이 이 항목이 6부(29장)의 소재인 이유이기도 하다.
> **고침 (2026-10-23)**: `RecordKill`을 `ApplyKillRewardAsync`의 `OnLoopAsync` 블록 안(`current.Anomalies.RecordKill(...)`, 플레이어가 아직 월드에 있을 때만)으로 옮겼다. 이제 `AnomalyWatch`는 주석대로 루프에서만 만져진다. 아래 줄 번호는 고치기 전 기준이다.


#### 13.5.4.3 `PlayerState` 참조가 루프 밖으로 나간다

`QueueClientPacketAsync`는 `OnLoopAsync`로 `PlayerState`를 찾아 **그 참조를 받아 와서** 이후 `await`하는 메서드들에 넘긴다(`FieldRuntime.cs:137~139`). `GrantKillRewardAsync`가 그 예다. 위 인용의 312~316행에서 루프가 아닌 곳에서 `player.Admission.CharacterId`, `player.OwnerEpoch`, `player.OwnerId`, `player.Appearance.ClassCode`를 읽는다. 대부분 입장 동안 바뀌지 않는 값이라 지금은 안전하다. 그러나 `Appearance`는 `Equipment` 속성에서 오고 이것은 `ChangeEquipment`가 루프에서 **교체**한다. 참조 읽기는 원자적이므로 찢어진 값은 읽지 않겠지만 **낡은 값**은 읽을 수 있다.

이 구조를 깨끗하게 하는 방법은 `PlayerState` 참조 대신 **루프가 만든 불변 값**(`AdmissionId`, `CharacterId`, `OwnerId`, `OwnerEpoch`, `ClassCode`)을 넘기는 것이다. `PlayerSave`가 이미 그렇게 한다. 상용 서버라면 이 방식으로 바꿔 타입 시스템이 경계를 강제하게 하는 편이 낫다. 이 저장소는 단순함을 택했다.

#### 13.5.4.4 테스트는 이 경계를 검증하지 않는다

`RunTick`은 `internal`이고 `UnitTests`에 공개되어(`FieldServer.csproj`의 `InternalsVisibleTo`) **테스트 스레드에서 직접 호출**된다. 테스트가 시간을 손으로 움직이며 결정적으로 도는 장점이 있고(12장), 대신 "여러 스레드가 동시에 들어오는" 상황은 재현하지 않는다. 13.5.4.2의 위반이 테스트에 잡히지 않는 이유다. 이 영역의 동시성 검증은 종단 시험(35장)과 사후 검토(29장)의 몫이다.

### 13.5.5 상태 변경 진입점 한눈에 보기

`FieldRuntime`의 공개 메서드가 곧 바깥에서 상태로 들어오는 문이다. 호출 스레드와 변경 대상을 한 표로 모은다. 모두 `OnLoopAsync`나 `_commands.Enqueue`를 거쳐 루프에서 실행된다는 점이 공통이다.

| 진입점 | 줄 | 어디서 오나 | 바꾸는 것 |
| --- | ---: | --- | --- |
| `JoinAsync` | 84 | Gateway HTTP | 등록소·월드·격자에 `PlayerState` 추가 |
| `QueueMove` | 121 | Gateway 게임 링크 | `PlayerState` 방향·입력 순번 |
| `QueueClientPacketAsync` | 133 | Gateway 게임 링크 | 전투·스킬·장비·상점·거래·퀘스트·채널 변경 |
| `PrepareTransferAsync` | 1064 | Gateway HTTP | 전이 예약 |
| `ActivateTransferAsync` | 1087 | Gateway HTTP | 예약 소비 후 `JoinAsync` |
| `CommitTransferAsync` | 1093 | Gateway HTTP | 저장 후 등록소에서 제거 |
| `CancelTransferAsync` | 1118 | Gateway HTTP | `Transferring` 해제 |
| `HandoverAsync` | 1139 | Gateway HTTP | 주인 Gateway·세션, 시야 초기화 |
| `ResumeAsync` | 1168 | Gateway HTTP | 세션, 시야 초기화 |
| `RefreshInventoryAsync` | 1195 | 운영 HTTP | 장비·소지품 사본 |
| `SetPartyAsync` | 1217 | Gateway HTTP | `PartyMemberIds` |
| `TeleportAsync` | 1229 | 운영 HTTP | 좌표, 격자 재배치 |
| `LeaveAsync` | 1242 | Gateway HTTP | 제거, 마지막 저장, lease 반납 |
| `DrainAsync` | 1264 | 종료 처리기 | 접속자 전원 `LeaveAsync` |
| `CleanExpiredAsync` | 1279 | 1초 타이머 | 만료 입장 제거와 저장 |
| `RunTick` | 1313 | 50ms 타이머 | 명령 처리, 이동, NPC, AOI, 저장 선택 |
| `CompleteSave` | 1371 | 저장 완료 콜백(큐 경유) | `StateVersion`, `Saving`, `Dirty` |

표의 마지막 열을 따라 읽으면 **어떤 필드를 누가 바꾸는가**의 역지도가 나온다. `LastInputSequence`를 고치는 길은 `QueueMove` 하나이고, `Transferring`을 고치는 길은 틱의 포털 검사, 채널 변경, `CancelTransferAsync`, `CommitTransferAsync`의 취소 경로뿐이다. 새 기능을 넣을 때 "이 필드를 바꾸는 진입점이 어디인가"를 이 표에서 먼저 찾는다.

---

## 13.6 불변 스냅샷과 가변 상태

"루프만 고친다"는 규칙이 지켜지려면 **루프 밖으로 나가는 것은 아무도 고치지 못해야** 한다. 이 저장소의 객체들을 가변 여부와 경계 통과 여부로 나눠 본다.

| 객체 | 가변? | 누가 고치나 | 루프 밖으로 나가나 |
| --- | --- | --- | --- |
| `PlayerState`, `FieldNpc` | 가변 | 루프 | 참조가 새기도 한다(13.5.4.3) |
| `SessionVision` | 가변 | 루프(AOI) | 아니오 |
| `PlayerSave` (`record`) | **불변** | 만든 뒤 아무도 | **예**: DB 큐를 따라 다른 스레드로 |
| `AdmissionRegistry.Entry` (`record`) | **불변** | `with`로 통째로 교체 | 아니오(등록소 안) |
| `SessionVision.Seen` (`readonly record struct`) | **불변** | 새 값으로 교체 | 아니오 |
| `RoutedPublicPacket` (`record`) | 불변(바이트는 가변) | 만든 뒤 아무도 | **예**: Gateway 링크로 |
| `RuntimeData` (DB 응답 DTO) | **가변** | 등록소가 위치를 보정한다 | 입장 때 한 번 들어온다 |
| `FieldJoinRequest` | **가변, 공유** | 등록소(`Rebind`, `Handover`) | `PlayerState.Admission`과 같은 객체 |
| 세 카탈로그의 사전 | 불변(교체만) | 배경 태스크가 참조를 바꾼다 | 아니오 |
| AOI 그릇(`PlayerEnterData` 등) | 가변, **재사용** | AOI | 같은 호출 안에서 직렬화되어 사본이 된다 |

표에서 패턴이 보인다. **경계를 넘는 것은 불변이거나 사본이다.** 반대로 가변인 것은 경계 안에 머문다. 그 예외 두 곳을 먼저 코드로 확인하고, 규칙이 잘 지켜지는 곳을 본다.

**불변의 예: 등록소의 `Entry`.** `AdmissionRegistry.cs:12`의 `private sealed record Entry(FieldJoinRequest Request, long LastRenewedTimestamp, PlayerState Player)`가 그것이다. 등록소는 항목을 고치지 않고 **새로 만들어 교체**한다.

`LastRenewedTimestamp`를 갱신하는 곳(`Rebind`의 114행, `Renew`의 158행)은 모두 `_entries[id] = entry with { LastRenewedTimestamp = ... }`다. `with`는 값을 복사해 일부만 바꾼 새 `record`를 만든다. 이렇게 하면 `lock` 밖에서 옛 `Entry`를 쥐고 있는 코드가 있어도 찢어진 값을 보지 않는다. 다만 `Entry` 안의 `Request`와 `Player`는 **참조**이므로 그 객체까지 불변이 되는 것은 아니다.

**가변 DTO의 예: 등록소가 `RuntimeData`를 고친다.** DB에서 받은 위치가 걸을 수 없는 칸이면 등록소가 그 값을 직접 덮어쓴다.

```csharp
            // 맵 자료가 바뀌어 저장된 위치가 막히면 그 맵의 기본 Spawn으로 보정해 입장시킨다.
            if (!MapCatalog.IsWalkable(runtime.MapId, runtime.PositionX, runtime.PositionY) && MapCatalog.TryGet(runtime.MapId, out var map))
            {
                runtime.PositionX = map.SpawnX;
                runtime.PositionY = map.SpawnY;
            }
```
*`FieldServer/AdmissionRegistry.cs:70-75`*

- **73~74행** 호출자(`JoinAsync`)가 넘긴 `runtime` 객체의 위치를 **제자리에서** 고친다. 이어서 `_world.TryAdd`가 이 객체로 `PlayerState`를 만들고(`runtime.PositionX`를 읽으므로) 응답 `CreateResponse`도 같은 객체를 읽는다. 순서가 같은 호출 안이라 문제는 없다.
- 그러나 `JoinAsync`의 95~99행은 입장이 실패했을 때 `acquired.Data.PositionX` 등으로 `PlayerSave`를 만들어 lease를 반납한다. 이때 `acquired.Data`가 이미 **보정된 위치**로 바뀌어 있을 수 있다. 반납에 쓰는 저장본의 위치가 DB에 있던 값과 다를 수 있다는 뜻이다. 반납은 위치를 쓰지 않으므로(`ReleaseAsync`는 주인과 epoch로 판정한다) 실질적 피해는 없다고 읽었지만 **받은 입력 DTO를 고치는 코드**는 이런 숨은 결합을 만든다. 보정한 값을 별도 지역 변수로 두는 편이 낫다(13.9).

**공유 가변 객체: `FieldJoinRequest`.** 13.4.5에서 본 대로 등록소의 `Entry.Request`와 `PlayerState.Admission`은 같은 객체이고 재접속·인계가 이 객체의 `SessionId`와 `GatewayInstanceId`를 제자리에서 바꾼다. 안전한 이유는 쓰는 곳이 모두 `OnLoopAsync` 안이고, 등록소의 다른 스레드 접근(`Renew`)은 같은 `lock` 아래에서 읽기 때문이다. 이 안전은 **쓰는 곳이 한정되어 있다는 사실**에 기댄다. 코드를 고치는 사람이 이 약속을 모르면 깨진다.

**규칙이 가장 잘 지켜지는 곳: `PlayerSave`와 패킷.** 앞(13.3.4)에서 `PlayerSave`가 `record`라는 것을 봤다. 패킷은 그 형제다.

`RoutedPublicPacket`(`FieldRuntime.cs:1514~1522`)도 `record`다. 다만 `Buffer`는 `ArrayPool`에서 빌린 **배열**이므로 "불변"은 약속이다. 주석이 규칙을 적는다. 링크로 나가는 길이도, 돌려줄 때 세는 길이도 `Length`이고, 보낸 쪽이 프레임을 쓴 뒤 곧바로 반납한다. 만든 뒤에는 아무도 고치지 않고, 반납 뒤에는 아무도 읽지 않는 것이 규칙이다. 풀을 쓰는 순간 "불변"은 타입이 아니라 **수명 규칙**이 된다.

AOI의 그릇은 더 극단적이다. 주기마다 새로 만들지 않고 계속 **재사용**한다(`AoiPublisher.cs:28~29`의 주석: 32명이면 주기마다 1,000개가 넘는 객체가 생기던 자리다).

재사용하는 가변 객체가 새지 않는 이유는 같은 호출 안에서 직렬화되어 **바이트 사본**이 되기 때문이다(`QueuePublic`, 13.7). 그릇은 다음 주기에 바로 덮어써진다.

정리하면 이렇다. 상태가 클수록 한 곳(루프)에 가둬 가변으로 두고, 바깥으로는 **작은 불변 값**을 내보낸다. 같은 원칙을 `PlayerState` 참조에도 적용하지 못한 곳이 13.5.4.3이다.

---

## 13.7 상태가 밖으로 나가는 길

가둔 상태는 어떻게 바깥과 만나는가. 나가는 길은 다섯 개이고 모두 루프가 **복사해서** 내보낸다.

| 길 | 나가는 것 | 만드는 곳 | 받는 곳 | 불변식 |
| --- | --- | --- | --- | --- |
| 시야 | 다른 엔티티의 Enter·Delta·Leave | `AoiPublisher`, `PlayerState.FillEnter/FillDelta` | 해당 세션의 클라이언트 | 보인 것만, 바뀐 것만 |
| 개인 알림 | `CharacterProgress`, 스킬 목록, 장비 사본 | `Progress()`, `QueuePublic` | **본인** 세션만 | 남의 경험치·골드는 안 나간다 |
| 저장 | `PlayerSave` | `CreateSave` | DBWorker | 루프에서 만든 한 장의 사진 |
| 전이 요청 | `FieldTransferRequest` | 틱의 포털 검사 | Gateway | 번호·좌표만 |
| 관측 | 틱 지표, 큐 깊이, 게임 로그, 이상 신호 | `RecordCharacters`·`ObserveLoop`, `gameLog`, `ReportAnomalies` | 지표·로그 시스템 | 숫자와 문자열만 |

Redis로는 **나가지 않는다.** `FieldOptions`가 못 박는다.

```csharp
    /// <summary>등록소가 쓰는 Redis 주소. Field 는 게임 상태를 Redis 에 두지 않는다 — 자기 주소를 알리는 데만 쓴다.</summary>
    public string Redis { get; set; } = string.Empty;
```
*`FieldServer/FieldOptions.cs:31-32`*

Field는 게임 상태를 Redis에 두지 않는다. 등록소가 쓰는 Redis는 자기 주소를 알리는 데만 쓴다. 접속 중인 캐릭터의 상태가 **Field 메모리와 DB 둘뿐**이라는 뜻이고, 그래서 13.2.1의 지도에 Redis 열은 파티 명단과 계정 lease만 갖는다.

**시야로 나가는 상태**는 `PlayerState`가 직접 포장한다.

```csharp
    public void FillEnter(PlayerEnterData data, long timestamp)
    {
        data.CharacterId = Admission.CharacterId;
        data.NickName = Admission.NickName;
        data.X = WorldCoordinate.Encode(X);
        data.Y = WorldCoordinate.Encode(Y);
        data.Facing = Facing;
        data.Appearance = Appearance;
        data.Hp = Hp;
        data.MaxHp = MaxHp;
        data.Level = Level;
        data.Dead = Dead;
        data.Buffs = BuffSnapshot(timestamp);
        data.AttackSequence = AttackSequence;
    }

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
*`FieldServer/World/PlayerState.cs:344-370`*

- **344~358행** `FillEnter`는 **처음 보이는 상대에게** 전체 상태를 채운다. 번호, 닉네임, 좌표, 방향, 외형, HP, 최대 HP, 레벨, 사망 여부, 버프, 공격 순번. **경험치·골드·`Equipment` 전체·능력치 세부는 없다.** 남이 알 필요가 없는 값은 이 함수에서 걸러진다. 새 필드가 `PlayerState`에 생겨도 여기에 쓰지 않으면 나가지 않는다. **나가는 목록을 한 곳에서 명시**하는 구조다.
- **361~370행** `FillDelta`는 이미 보이는 상대에게 변화를 채운다. 위치는 **늘** 싣고(363~366행) `State`는 `includeState`일 때만 싣는다(367~369행). `includeState`는 AOI가 `SessionVision`에 적힌 `StateVersion`과 `SnapshotVersion`을 비교해 정한다(`AoiPublisher.cs:101`). 위치를 뺀 상태가 바뀌지 않았다면 HP·레벨·버프 배열을 안 보낸다.
- **384~386행**(위 인용 밖) `BuffSnapshot`은 남은 시간을 **지금 시점**으로 계산해 `RemainMs`로 보낸다. 서버의 단조 눈금을 클라이언트에 보내지 않는다. 프로세스마다 기준점이 다른 값을 밖으로 내보내지 않는다는 원칙이다.

본인에게만 가는 알림은 따로 만든다.

`Progress()`(`PlayerState.cs:372~382`)는 `Exp`, `NeedExp`, `Gold`와 **합산된 능력치**(`MaxHp`, `Attack`, `Defence`)를 담는다. 이것이 상태창을 채운다. `QueuePublic(player, player.Progress(), ...)`로 **본인 세션에만** 간다. 레벨업이나 보상 뒤에만 보내므로(13.5.3) 이 값은 사건이 일어났을 때 한 번 간다.

모든 패킷은 `QueuePublic`(`FieldRuntime.cs:1479~1499`)을 지나 바이트 사본이 된다.

- **1481행** 큐가 16,384건이면 **버린다.** 지표로 센다. 클라이언트가 못 따라오는 상황에서 메모리를 지킨다.
- **1484~1489행** 프레임 상한을 넘는 패킷은 버리고 로그를 남긴다. 주석이 말한다. 예전에는 여기서 예외가 나 그 맵의 링크 전체가 끊겼다. 나눠 보내는 것은 만드는 쪽(`AoiPublisher`)이고 여기는 마지막 방어선이다.
- **1493~1494행** `ArrayPool`에서 배열을 빌려 **사본을 만든다.** 직렬화 버퍼(`_publicFrame`)는 루프 하나만 쓰므로 계속 되쓴다. 사본이 큐에 들어가면 루프의 버퍼는 다음 패킷에 바로 쓸 수 있다.
- **1496행** 세션별 대기 수를 올린다. Gateway가 가져가면 `ReleasePending`이 내린다. 이 숫자가 24건 이상이면 그 세션의 시야 갱신을 건너뛴다(`MaxPendingAoiPacketsPerSession`, 12장).
- **1497~1498행** 패킷이 목적지를 **들고 다닌다.** 만든 시점의 Gateway, 세션, 입장, `RouteEpoch`다. 나중에 세션이 바뀌었어도(재접속) 옛 세션으로 가는 패킷은 Gateway가 버린다. 상태 변경이 아니라 **패킷에 붙은 열쇠**가 정합성을 지킨다.

큐에서 Gateway로 가져가는 것은 한 번의 루프 왕복이다.

```csharp
    public Task<FieldOutbound> TakeOutboundAsync(string gatewayInstanceId, CancellationToken token)
        => OnLoopAsync(() => new FieldOutbound(TakeTransfers(gatewayInstanceId), TakePublicPackets(gatewayInstanceId)), token);
```
*`FieldServer/World/FieldRuntime.cs:1012-1013`*

`TakeOutboundAsync`는 `OnLoopAsync` 안에서 **전이 요청과 패킷을 한꺼번에** 꺼낸다. 예전에는 전이 요청, 공개 패킷, 스냅샷을 차례로 `await`해서 주기마다 루프 왕복이 세 번이었다(메서드 위 주석, [성능 기준선](../../docs/performance-baseline.md)). 이제 한 번이다. 나가는 길도 **큐를 거쳐 루프를 한 번 통과**하는 것이 일관된 모양이다.

---

## 13.8 실패했을 때 일어나는 일

상태 모델의 품질은 무엇을 잃는지를 정확히 아는 데서 드러난다. 아래 표의 "잃는 것"을 코드에서 하나씩 확인했다.

| 상황 | 일어나는 일 | 잃는 것 | 근거 |
| --- | --- | --- | --- |
| Field 프로세스가 갑자기 죽음 | 버프·쿨다운·입력·시야 기억·NPC 상태가 사라진다. DB의 writer lease는 시한(기본 20초, `DbWorkerOptions.WriterLeaseSeconds`)이 지나야 풀린다 | 위치·HP는 **마지막 성공 저장 이후**(최대 약 5초, 사망·부활은 즉시 저장했으므로 그 사건은 안 잃는다). 커밋된 경험치·골드·아이템은 **안 잃는다** | 13.3.4 |
| 명령 큐가 8,192건 | 이동 입력은 **조용히 버려진다**. `OnLoopAsync`는 예외를 던진다. 지표 `RejectedQueueItems`가 오른다 | 그 입력, 그 요청 | `FieldRuntime.cs:123, 1411~1416` |
| 명령 안에서 예외 | `RunCommand`가 삼키고 로그·지표로 남기고 **다음 명령으로 간다** | 그 명령이 **하다 만 상태 변경**이 남는다 | `FieldRuntime.cs:1380~1388` |
| 저장 실패 | `SaveFailed`. 마지막 성공 이후 10초가 넘으면 `MovementBlocked` | 이동. 풀리지 않는다 | `PlayerState.cs:302` |
| 입력이 1초에 30건 초과를 3번 | `MovementBlocked` | 이동. 풀리지 않는다 | `PlayerState.cs:137~142` |
| DB 응답이 늦게 도착 | `current != player` 확인으로 무시한다 | 메모리·클라이언트 반영(DB는 이미 반영) | `FieldRuntime.cs:340` |
| 같은 캐릭터의 이중 입장 | `AlreadyAdmitted`로 거절 | 없음 | `AdmissionRegistry.cs:64~65` |
| 마지막 저장 실패 | 로그를 남기고 **lease는 반납** | 마지막 주기 저장 이후의 변화 | `FieldRuntime.cs:1398~1404` |

### 13.8.1 `MovementBlocked`는 영영 풀리지 않는다

이동 차단은 두 경로(입력 폭주, 저장 실패)로 켜지고 **끄는 곳이 없다.** 13.3.3에서 본 대로 `MovementBlocked = true`를 쓰는 곳은 137~142행과 302행뿐이고 `false`를 쓰는 곳은 코드 전체에서 없다.

이 사실을 실행으로 확인했다(13.10 실습 2의 4번). 같은 순간에 33건의 입력을 넣으면 `MovementBlocked`가 켜지고, **10분이 지나도** 새 입력을 받지 않는다.

```text
== 4. MovementBlocked 는 풀리지 않는다 ==
33건 직후 MovementBlocked=True
10분 뒤 입력 수락=False MovementBlocked=True
```

이 상태가 풀리는 길은 `PlayerState` 객체가 **새로 만들어지는 것**뿐이다. 재접속(resume)은 객체를 유지하므로 풀지 못한다. 로그아웃 후 재로그인이나 맵 전이(새 객체)는 풀 것이다. 맵 전이로 풀린다는 부분은 코드 구조에서 도출한 것이고 실행으로 확인하지 않았다.

이 절을 처음 쓸 때는 걱정되는 장면이 하나 더 있었다. **Gateway와 Field의 한도가 어긋나** 있었다. Gateway는 세션마다 이동 입력에 토큰 버킷을 두는데 기본값이 초당 40이었고, Field의 `SetInput`은 1초 창에서 30건을 넘으면 위반으로 센다. 정상 클라이언트가 초당 31~40건을 보내면 Gateway는 통과시키고 Field는 영구 차단하는 구조였다. 이 불일치는 저장소에서 고쳤다. Field의 한도를 `PlayerState.MaxInputsPerSecond = 30` 상수로 이름 붙이고, Gateway 기본값도 같은 30으로 낮췄다.

```csharp
    // 이동은 Field의 PlayerState.SetInput 한도(초당 30)보다 크면 안 된다. 크면 Gateway를 통과한 정상 입력이
    // Field에서 한도 위반으로 쌓여 이동이 영구 차단된다.
    public int MoveInputRatePerSecond { get; set; } = 30;
```
*`GatewayServer/GatewayOptions.cs:98-100`*

주석이 이유를 적는다. 이동 한도가 Field보다 크면 Gateway를 통과한 정상 입력이 Field에서 한도 위반으로 쌓여 이동이 영구 차단된다. `SessionRateLimiterTests`에는 `GatewayOptions`의 기본값이 `PlayerState.MaxInputsPerSecond` 이하인지 확인하는 시험이 생겼다. 누가 한쪽 숫자만 고치면 시험이 깨진다.

다만 **한도의 숫자가 같아졌을 뿐, 두 장치의 모양은 여전히 다르다.** Gateway의 `Bucket`은 토큰 버킷이다. 가득 찬 30개를 한꺼번에 쓸 수 있고 초당 30개씩 다시 채운다. 한동안 조용하던 클라이언트가 1초 안에 최대 60건 가까이를 통과시킬 수 있다는 뜻이다(저장된 30건 + 그 사이 채워진 30건). 반면 Field는 입력이 처음 온 순간부터 시작하는 **1초 고정 창**에서 30건을 센다. 그래서 정체 뒤 입력을 몰아 보내는 클라이언트는 이론상 여전히 Gateway를 통과하고 Field의 창에서 초과분을 위반으로 쌓을 수 있다(`_inputViolations`는 창이 아니라 초과 입력 건수를 센다). 꾸준히 초당 30건 이하로 보내는 정상 클라이언트는 안전하다. 그러나 정체가 풀리며 입력이 한꺼번에 몰려오는 경우는 숫자를 맞춰도 남는다. 정체 전에 쌓인 입력과 새 입력이 한 창에 겹치면 Gateway 버킷은 통과시키고 Field는 초과분을 위반으로 센다(15장의 시뮬레이션에서는 700ms 정체에서 차단되었다). 이 경계 추론은 코드에서 낸 것이며 재현하지 않았다. 위반을 세 번 쌓으면 `MovementBlocked`가 풀리지 않는다는 앞 절의 사실은 그대로다. 입력 검증은 [14장](ch14-map-movement.md)이 다시 다룬다.

### 13.8.2 명령이 하다 만 상태

`RunCommand`가 예외를 삼키는 것은 루프를 지키는 올바른 선택이다. 대가는 **롤백이 없다**는 것이다. 한 명령이 `PlayerState`를 절반만 바꾸고 예외를 던지면 그대로 남는다. 다행히 이 저장소의 명령은 대부분 **검사를 앞에 몰고 변경을 뒤에** 두는 모양이라(13.5.3의 `AttackNpcAsync`) 중간에 터질 자리가 적다. 그래도 `ApplyReward`처럼 여러 필드를 연달아 고치는 곳(`PlayerState.cs:199~210`)은 중간 예외 시 일관성이 깨질 수 있다. 상용이라면 명령 하나가 만진 상태를 되돌릴 수 있게 하거나 최소한 그 캐릭터를 격리(`MovementBlocked` 같은 보호 상태 + 알림)하는 정책이 필요하다. 이 저장소는 로그와 지표로 드러내는 데서 멈춘다.

### 13.8.3 입장 도중 예외가 나면 lease가 남는다

[10장](../part3-entry/ch10-gateway-field-entry.md)은 `JoinAsync`가 **등록소 거절** 때 writer lease를 반납하는 것을 확인했다(`FieldRuntime.cs:95~99`). 그런데 `JoinAsync`의 94행 `await OnLoopAsync(...)`가 **예외**를 던지면 어떻게 될까. 명령 큐가 가득 찬 경우(`InvalidOperationException`)가 그렇다. 이 줄은 `try`/`catch` 밖에 있다. 예외가 `JoinAsync` 밖으로 나가 HTTP 500이 되고, 91~93행에서 잡은 **writer lease는 DB에 남는다.**

Gateway는 `Unavailable`로 처리하고 `Leave`를 시도하지만 Field의 `LeaveAsync`는 등록소에 없으면 `true`를 돌려주고(`FieldRuntime.cs:1253`) **lease 반납을 하지 않는다.** 결국 lease는 시한이 지나야 풀린다. 그동안 같은 캐릭터의 재입장은 `Busy`로 막힐 것이다. 같은 이유로 호출자가 취소해서 `WaitAsync(token)`이 예외를 던져도(13.5.1) 큐에 들어간 `Join`은 그대로 실행되어 등록소에 항목이 남을 수 있다. 이 항목은 갱신이 없으므로 15초 뒤 만료되어 회수된다.

**이 두 시나리오는 코드를 읽고 낸 추론이며 재현하지 않았다.** 재현하려면 명령 큐를 가득 채운 상태에서 `join`을 보내야 한다. 10장의 "정상 경로가 반납하고 TTL이 실패를 받는다"는 원칙이 이번에도 마지막 안전망이다. 보상 범위를 `JoinAsync` 전체로 넓히는 것이 정석이다(13.9).

---

## 13.9 단순화한 것, 못 한 것, 문서와의 불일치

이 장의 코드는 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 읽으면서 찾은 약점을 숨기지 않는다. 심각도는 코드에서 판단한 것이고 실측하지 않았다.

### 13.9.1 코드에서 찾은 약점

| 번호 | 위치 | 내용 | 영향 | 확인 |
| --- | --- | --- | --- | --- |
| 1 | `FieldRuntime.cs:330` | `RecordKill`이 `await` 뒤(루프 밖)에서 `AnomalyWatch`를 고친다. 클래스 주석(16행)은 루프에서만 만진다고 한다 | 낮음(드문 조건에서 `Queue` 경쟁). **고침**: `OnLoopAsync` 안으로 이동 | 코드 읽기 |
| 2 | `FieldRuntime.cs:304~322` | `PlayerState` 참조가 루프 밖으로 나가 읽힌다. `Equipment`는 교체될 수 있다 | 낮음(지금은 불변 값만 읽음) | 코드 읽기 |
| 3 | `PlayerState.cs:48` | `Dirty`는 쓰기만 있고 **읽는 곳이 없다**(`MoveTo`, `ApplyDamage`, `Saved`). 저장은 `Dirty`와 상관없이 5초마다 일어난다 | 혼동. 저장 최적화를 하려는 사람이 `Dirty`가 쓰인다고 오해 | 코드 읽기 + 실험 3 |
| 4 | `PlayerState.cs:140, 302` | `MovementBlocked`를 끄는 곳이 없다. Gateway 한도와 Field 한도는 이제 같은 30이지만, 토큰 버킷과 1초 고정 창이라 경계에서 정상 입력도 영구 차단될 수 있다(위 추론) | 중간(사용자는 재로그인) | 실험 4, 나머지는 추론 |
| 5 | `FieldWorld.cs:32, 43` | `_playersByCharacter`는 대입이고 `Remove`는 `CharacterId`로만 지운다. 불변식을 등록소가 지킨다 | 낮음(등록소가 막음) | 코드 읽기 |
| 6 | `FieldWorld.cs:129` | 위치를 통째로 바꾸는 경로가 `MoveTo` 뒤에 `Reposition`을 **따로** 불러야 한다. 빠뜨리면 격자가 낡은 셀을 가리킨다 | 낮음(현재 두 호출처는 지킴) | 코드 읽기 |
| 7 | `PlayerState.cs:247` | `ExpireBuffs`가 틱마다 모든 플레이어에게 LINQ를 돌린다 | 낮음(측정하지 않음) | 코드 읽기 |
| 8 | `StatCatalog.cs:27~28` | 서로 짝인 두 사전을 따로 교체한다 | 매우 낮음(시작 직후 한 번) | 코드 읽기 |
| 9 | `FieldRuntime.cs:94` | `JoinAsync`의 보상이 등록소 거절만 덮고 예외·취소는 덮지 않는다 | 중간(최대 lease 시한만큼 재입장 막힘) | 추론 |
| 10 | `FieldRuntime.cs:307, 380` | 새 `PlayerState`는 `PartyMemberIds`가 비어 있고 Field에 명단을 밀어 넣는 호출은 파티 변경 경로(`PartyHandler.Announce`·`PushMembers`) 하나뿐이다. 재로그인이나 맵 전이로 객체가 새로 생기면 다음 파티 변경까지 경험치를 나누지 못할 것이다 | 중간(22장에서 확인) | 추론 |
| 11 | `AdmissionRegistry.cs:73~74` | 입력 DTO(`RuntimeData`)를 제자리에서 고친다 | 낮음 | 코드 읽기 |
| 12 | `FieldContent.cs` | 파일 이름이 "필드 콘텐츠"인데 `TradeSession`만 있고 `FieldWorld`가 쥐지도 않는다. 이름이 구조를 오해하게 한다 | 낮음(가독성) | 코드 읽기 |

3번의 이유를 더 설명한다. `Dirty`는 "마지막 저장 뒤 바뀌었나"를 나타내려고 만든 필드로 보인다. 읽는 곳이 없는 이유는 13.3.4에서 본 대로 **주기 저장이 lease 갱신을 겸하기 때문**이다. `Dirty`가 `false`인 캐릭터의 저장을 건너뛰면 lease가 끊긴다. 저장 최적화(변하지 않은 캐릭터는 DB 쓰기를 줄이기)를 하려면 **lease 갱신을 저장과 분리**하는 API가 먼저 필요하다. 지금은 모든 캐릭터가 5초마다 `StateVersion`이 오르며 DB 쓰기가 일어난다. 접속자 200명이면 초당 40건 쓰기다(200 ÷ 5초, 계산만 한 값이고 측정하지 않았다).

### 13.9.2 문서와 코드의 불일치

| 문서 | 문서의 말 | 코드 |
| --- | --- | --- |
| [단일 writer와 일관성](../part6-concurrency/ch27-single-writer-lease-epoch.md) 저장 정책 표 | "위치·경험치: 5초 write-behind, 캐릭터별 분산" | **경험치는 주기 저장에 없다.** `PlayerSave`에 열이 없고(`FieldServer/Infrastructure/DbWorkerClient.cs:111`) 보상 트랜잭션이 즉시 쓴다(`CombatRepository.cs:125`). [전투와 성장 시스템](../part5-content/ch19-combat-growth.md)은 "경험치·레벨·골드·아이템: 저장, DBWorker 트랜잭션이 원본을 갱신한다"라고 써서 **두 문서가 서로 어긋난다** |
| `FieldRuntime.cs:1260~1262` (`DrainAsync` 주석) | "마지막 저장 이후의 진행 — 최대 5초만큼의 위치·HP·경험치 — 이 그냥 사라졌다" | 같은 이유로 경험치 부분이 낡았다. 이 주석은 "예전에는"의 설명이라 그때는 맞았을 수도 있으나 지금 코드로는 경험치가 사라지지 않는다 |
| [아키텍처](../part1-start/ch03-architecture.md) 56, 60, 103, 113, 123, 253행 | "snapshot"으로 상태를 보낸다 | 맵 전체 스냅샷 패킷은 **폐기**되었다(`SharedProtocol/PacketId.cs:37`). 지금은 `EntityEnter`·`EntityDelta`·`EntityLeave`다. 문서의 "snapshot"은 옛 이름이다. 코드에도 `FieldMetrics.SnapshotSent`가 같은 흔적으로 남아 있다 |
| [고정 틱 게임 루프](ch12-tick-loop.md) | "단일 스레드와 커맨드 큐", `ExecuteAsync`가 순서대로 돈다 | 전용 스레드는 없고 `PeriodicTimer`의 풀 스레드에서 `RunTick`이 직렬로 돈다(13.5.2). 순서는 `ExecuteAsync`가 아니라 `RunTick`이 정한다. 설명 수준의 차이이고 틀린 말은 아니다 |
| [용어집](../appendix/a-glossary.md) admission | "예약·확정하는 절차" | 10장에서 지적했듯 입장에 별도의 예약 단계는 없다. 맵 전이에는 예약(`_transferReservations`)이 있다 |

### 13.9.3 학습용으로 단순화한 것

| 항목 | 현재 | 상용이라면 |
| --- | --- | --- |
| 상태 소유권 | 관례(주석)로만 보호한다 | 불변 값 객체를 경계로 넘기고, 루프 전용 상태는 타입으로 구분 |
| 명령 실패 | 예외를 삼키고 다음으로 | 명령 단위 롤백 또는 해당 캐릭터 격리 |
| 버프·쿨다운 | 메모리 전용 | 맵 전이에서는 이어 붙이고 로그아웃에서만 버림 |
| 저장 | 모든 캐릭터를 5초마다 | 변화가 없는 캐릭터는 lease 갱신만 따로 |
| 상태 플래그 | 불리언 여러 개 | 허용 조합을 한 곳에서 정의한 상태 기계 |
| 루프 스레드 | 풀 스레드 위에서 직렬 | 전용 스레드와 코어 고정 검토(24장) |

---

## 13.10 직접 해 보기

> **이 절의 구분**: 실습 1과 2는 집필 중 **직접 실행해서 확인한** 결과다(2026-10-22, Windows, .NET 10). 실습 3은 **코드에서 도출한 기대값**이고 서버를 띄워 실행하지 않았다. 숫자가 있는 곳은 어느 쪽인지 표시했다.

### 실습 1. 상태 모델의 규칙을 단위 테스트로 보기 (실행 확인)

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~FieldWorldTickTests|FullyQualifiedName~FieldWorldSaveScheduleTests|FullyQualifiedName~PlayerDeathTests|FullyQualifiedName~PlayerInputTests|FullyQualifiedName~FieldNpcTests|FullyQualifiedName~ProgressionTests|FullyQualifiedName~AoiTests|FullyQualifiedName~FieldAdmissionTests|FullyQualifiedName~FieldRuntimeLeaveTests|FullyQualifiedName~FieldRuntimeUrgentSaveTests|FullyQualifiedName~FieldRuntimeResilienceTests"
```

**실행 결과**: 통과 45, 실패 0, 건너뜀 0.

각 테스트 묶음이 이 장의 무엇을 지키는지 정리하면 다음과 같다.

| 테스트 묶음 | 이 장의 어느 규칙을 확인하나 |
| --- | --- |
| `FieldWorldTickTests` | 대각선 정규화, 이동 속도 버프, 250ms 입력 만료, 막힌 축만 멈춤(13.3.1의 `InputExpiry`) |
| `FieldWorldSaveScheduleTests` | 첫 저장 시각 분산(200명이 어느 50ms 창에도 20명 미만), 저장 후 정확히 한 주기마다 다시 선택(13.4.3) |
| `PlayerDeathTests` | 죽은 사람은 또 안 죽고 입력·회복 불가, 사망 시각과 HP가 저장값에 들어가고 재입장해도 이어짐, 한 번도 저장 안 한 캐릭터는 만피(13.3.3, 13.3.4) |
| `PlayerInputTests` | 순번이 커져야 수락, 초당 30건 상한, 위반 3번에 차단(13.3.3, 13.8.1) |
| `FieldNpcTests` | 최대 HP와 보상은 표에서, 죽으면 남은 HP까지만, 리스폰은 표의 시간, 반격 쿨다운(13.3.5) |
| `ProgressionTests` | 레벨업 시 능력치 캐시 갱신과 만피, 죽은 채 받은 보상은 되살리지 않음(13.3.3) |
| `FieldRuntimeLeaveTests` | 마지막 저장은 진행 중인 저장을 기다린 뒤 최신 버전으로, 실패해도 lease 반납(13.4.4) |
| `FieldRuntimeUrgentSaveTests` | 주기 저장 중 사망하면 완료 직후 사망 상태를 다시 저장(13.4.3) |
| `FieldRuntimeResilienceTests` | 실패한 루프 명령 뒤에도 다음 명령 처리(13.5.1) |
| `AoiTests`, `FieldAdmissionTests` | 시야 기억과 입장 경계(16장, 10장) |

> **환경 주의**: 처음에 빌드 산출물을 저장소 밖(`--artifacts-path`)에 두고 돌렸더니 45건 중 13건이 `맵 자료(data/maps)를 찾을 수 없다`로 실패했다. `MapCatalog`가 실행 파일 위치에서 위로 거슬러 올라가며 `data/maps`를 찾기 때문이다. `MMORPG_MAP_DIR` 환경 변수에 저장소의 `data/maps` 절대 경로를 주면 전부 통과한다(`SharedWorld/MapCatalog.cs:80~95`). 저장소 기본 빌드 폴더에서는 이 문제가 없다. 테스트 실행 환경에 **파일 시스템 의존**이 숨어 있다는 작은 증거다.

### 실습 2. 저장되는 것과 안 되는 것을 직접 실행해 보기 (실행 확인)

13.3.4의 판정을 말이 아니라 **실행**으로 확인하는 실험이다. 아래는 집필 중 직접 만든 임시 콘솔 프로그램이며 저장소에 들어 있지 않다(저장소 코드의 인용이 아니라 이 장을 위해 새로 쓴 프로그램이다). `FieldServer.csproj`를 `ProjectReference`로 참조하는 .NET 10 콘솔 프로젝트에 넣고 `MMORPG_MAP_DIR`을 지정해 `dotnet run`으로 돌린다.

```csharp
using FieldServer.World;
using SharedProtocol;

// 실험 2: 저장하고 새로 만들면 무엇이 남나
var time = new ManualTime();
var p = new PlayerState(Req("a1", 1), Rt(), Stats(), time);
p.SetInput(new MoveInput { Sequence = 5, DirectionX = 1, DirectionY = 0 }, time.GetTimestamp());
p.MoveTo(1400, 900);
p.ApplyDamage(30, 1000, out _);
p.StartCooldown(7, 3000, time.GetTimestamp());
p.ApplyBuff(new SkillData { SkillId = 9, BuffKind = (byte)SkillBuffKind.Defense, BuffValue = 20, DurationMs = 10000 }, time.GetTimestamp());
p.ApplyReward(new CombatRewardData { Level = 1, Exp = 90, Gold = 12 });
var save = p.CreateSave();
var rt = new RuntimeData { MapId = save.MapId, PositionX = save.X, PositionY = save.Y, Hp = save.Hp, DeadAtUnixMs = save.DeadAtUnixMs,
                           StateVersion = save.Version + 1, Level = 1, Exp = 40, Gold = 7 };
var q = new PlayerState(Req("a2", 1), rt, Stats(), time);   // 재입장 = 저장값으로 새 객체
Console.WriteLine($"before: X={p.X} Y={p.Y} Hp={p.Hp} Exp={p.Exp} LastInputSeq={p.LastInputSequence} DirX={p.DirectionX} SkillReady(7)={p.SkillReady(7, time.GetTimestamp())} DefBuff={p.BuffValue(SkillBuffKind.Defense)}");
Console.WriteLine($"after : X={q.X} Y={q.Y} Hp={q.Hp} Exp={q.Exp} LastInputSeq={q.LastInputSequence} DirX={q.DirectionX} SkillReady(7)={q.SkillReady(7, time.GetTimestamp())} DefBuff={q.BuffValue(SkillBuffKind.Defense)}");

static FieldJoinRequest Req(string adm, long ch) => new() { GatewayInstanceId = "gw", AdmissionId = adm, SessionId = "s1", AccountId = ch, CharacterId = ch, NickName = "T" + ch, WorldId = 1, ChannelId = 1, MapId = 1, AccountAdmissionId = adm };
static RuntimeData Rt() => new() { MapId = 1, PositionX = 1312, PositionY = 896, Level = 1, Exp = 40, Gold = 7, Hp = 100 };
static StatCatalog Stats()
{
    var c = new StatCatalog();
    c.Load([new ClassStatData { ClassCode = 1, Level = 1, MaxHp = 100, Attack = 10, Defence = 5, MoveSpeed = 240f, AttackRange = 80f, AttackCooldownMs = 600 }],
           [new LevelExpData { Level = 1, NeedExp = 100 }]);
    return c;
}

// 시계를 손으로 움직이는 TimeProvider (13.3.1에서 시간을 주입받기에 가능하다)
sealed class ManualTime : TimeProvider
{
    private long _ticks;
    public override long TimestampFrequency => 1_000;
    public override long GetTimestamp() => _ticks;
    public void Advance(TimeSpan span) => _ticks += (long)span.TotalMilliseconds;
}
```

위 코드는 2번 실험만 따로 뗀 것이고 그대로 돌려도 컴파일되어 아래 출력의 2번 두 줄과 같은 값(출력 형식만 `Gold` 항목이 없다)을 낸다. 실제로는 여섯 가지 실험을 한 파일에서 돌려 아래 출력을 얻었다.

```text
== 1. PlayerSave 의 필드 ==
WorldId, CharacterId, OwnerId, OwnerEpoch, Version, MapId, X, Y, Hp, DeadAtUnixMs
== 2. 저장하고 다시 만들면 무엇이 남나 ==
before: X=1400 Y=900 Hp=70 Exp=90 Gold=12 LastInputSeq=5 DirX=1 SkillReady(7)=False DefBuff=20
after : X=1400 Y=900 Hp=70 Exp=40 Gold=7 LastInputSeq=0 DirX=0 SkillReady(7)=True DefBuff=0
== 3. Dirty 와 주기 저장 ==
Dirty=False
가만히 있어도 저장 대상 수=1
== 4. MovementBlocked 는 풀리지 않는다 ==
33건 직후 MovementBlocked=True
10분 뒤 입력 수락=False MovementBlocked=True
== 5. 격자는 둘이다 ==
players=[1] npcs=[1] (둘 다 ID 1)
== 6. 등록소와 월드는 함께 움직인다 ==
Join result=0 registry=1 world=1
Rebind: 같은 객체=True SessionId=s2 RouteEpoch=0
16초 뒤 TakeExpired=1 registry=0 world=0
```

읽는 법이다. 번호는 위 출력 줄의 번호다.

1. **`PlayerSave`는 열 개 값뿐이다.** 레벨·경험치·골드·버프·쿨다운·입력이 없다(13.3.4).
2. **저장하고 새로 만들면** 위치(1400, 900)와 HP(70)는 이어지고, 마지막 입력 순번(5 → 0)·방향(1 → 0)·쿨다운(`SkillReady(7)` False → True)·방어 버프(20 → 0)는 초기화된다. `Exp=90`이 `40`으로 돌아간 것은 **실험에서 재입장 때 넣은 DB 값(40)이 그대로 나왔을 뿐**이다. 진짜 서버에서는 보상 트랜잭션이 이미 DB를 90으로 바꾸어 두었을 것이다. 이 숫자가 보여 주는 것은 "`PlayerSave`에는 경험치가 없다"는 점이다.
3. **아무 입력이 없는 캐릭터도**(`Dirty=False`) 시간이 되면 저장 대상이 된다(13.9.1의 3번). `Dirty`가 저장 선택에 쓰이지 않는다는 실행 증거다.
4. **33건의 입력을 한 순간에** 넣으면 `MovementBlocked=True`가 되고 10분 뒤에도 입력을 받지 않는다(13.8.1).
5. **플레이어 `CharacterId=1`과 NPC `NpcId=1`이 한 월드에 공존**하고 `CollectVisible`이 각 집합에 따로 담는다. 격자가 둘이어야 하는 이유다(13.3.1).
6. **등록소와 월드가 같은 호출 안에서 함께 바뀐다.** `Join` 뒤 둘 다 1명, 재접속(`Rebind`)은 **같은 객체**에서 `SessionId`만 `s1`에서 `s2`로 바꾼다(`RouteEpoch`는 그대로다), 16초 뒤 `TakeExpired`가 등록소와 월드를 함께 비운다(13.4).

### 실습 3. 서버를 띄워 주기 저장의 흔적 보기 (코드에서 도출한 기대값, 실행하지 않음)

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. 서버를 띄우고 TestClient로 입장한 뒤 **캐릭터를 가만히 둔다.** 개발 환경의 Game DB에서 다음을 반복해서 조회한다(테이블 이름은 `DBWorkerServer/CharacterRepository.cs:193`).

```sql
SELECT StateVersion, PositionX, PositionY, Hp, LeaseExpiresAtUnixMs
FROM CharacterRuntime WHERE CharacterId = <입장한 캐릭터 번호>;
```

기대값은 다음과 같다. 코드에서 도출한 것이며 직접 실행해 보지 않았다.

- `StateVersion`이 **약 5초마다 1씩 오른다.** 캐릭터가 움직이지 않아도 `CollectDueSaves`가 `Dirty`를 보지 않고(`FieldWorld.cs:57`) 저장 SQL이 `StateVersion=StateVersion+1`을 쓰기 때문이다(`CharacterRepository.cs:193`).
- `PositionX`·`PositionY`·`Hp`는 그대로이고 `LeaseExpiresAtUnixMs`가 5초마다 앞으로 밀린다. 이 열이 갱신된다는 것이 "주기 저장이 곧 lease 갱신"의 증거다.
- 캐릭터를 움직이면 `PositionX/Y`가 **최대 5초 늦게** 따라온다.
- TestClient에서 몬스터를 때려 사망하게 하면(HP가 0이 되면) 사망은 **즉시 저장**되므로 `Hp=0`과 `DeadAtUnixMs`가 5초를 기다리지 않고 DB에 나타난다(`OnPlayerDied`, `FieldRuntime.cs:296~297`).
- Field 프로세스를 강제 종료하면 `LeaseExpiresAtUnixMs`가 더는 오르지 않고, 시한이 지나야 같은 캐릭터가 다시 입장할 수 있다([10장](../part3-entry/ch10-gateway-field-entry.md) 실습 3과 같은 모양).

### 도전 과제

1. `Dirty`를 **쓰이게** 하려면 무엇을 바꿔야 하는가? 힌트: 저장과 lease 갱신을 분리하는 API가 먼저다. `CharacterRepository.cs:193`의 SQL을 보고 "lease만 연장하는" 쿼리를 설계해 보라.
2. 330행의 `RecordKill`을 루프 안으로 옮기는 패치를 쓰고, 이 경계가 지켜지는지 확인하는 테스트를 설계해 보라. 힌트: 테스트가 `RunTick`을 직접 부르는 한 "다른 스레드가 만진다"는 상황을 만들려면 일부러 `Task.Run`에서 호출해야 한다. 이런 테스트의 가치를 [단위 테스트 지침](../../AGENTS.md)의 질문("이걸 지우면 어떤 실제 버그를 놓칠까?")으로 따져 보라.
3. `MovementBlocked`를 풀어 주는 정책을 설계해 보라. 시간이 지나면 풀 것인가, 서버가 알린 뒤 클라이언트가 요청해야 풀 것인가, 저장 실패에서 회복한 경우와 입력 폭주를 구분할 것인가?
4. 새 `PlayerState`가 만들어질 때(`JoinAsync`) 파티 명단을 Gateway에서 다시 받아 오게 한다면 어디에 호출을 넣겠는가? 약점 10번이 사실인지 먼저 코드로 확인하고 [22장](../part5-content/ch22-quest-trade-party-chat.md)을 읽은 뒤 판단하라.

---

## 13.11 정리와 다음 장 연결

- **접속 중인 캐릭터의 살아 있는 상태는 `PlayerState` 객체 하나에 있고 원본이 필드마다 다르다.** 위치·HP는 Field 메모리가 원본이고 DB는 늦은 저장본이다. 레벨·경험치·골드·장비·스킬은 DB가 원본이고 Field는 사본이다. 버프·쿨다운·입력·시야 기억은 메모리에만 있어 프로세스와 함께 사라진다.
- **모델은 `FieldWorld`보다 넓다.** `FieldRuntime`(큐·거래·저장 중인 작업), `AdmissionRegistry`(입장 장부), `FieldWorld`(플레이어·NPC·격자) 셋이 합쳐서 월드다. 같은 `PlayerState`를 세 곳이 참조하므로 입장·퇴장은 한 호출 안에서 함께 고친다.
- **세 번호를 구분한다.** `CharacterId`는 영구, `AdmissionId`는 입장 하나, `SessionId`는 연결 하나다. 재접속은 객체를 유지하고 맵 전이는 객체를 새로 만든다.
- **상태 변경은 명령 큐 하나로 직렬화된다.** "한 스레드"는 전용 스레드가 아니라 **어느 순간에도 하나뿐**이라는 상호 배제다. 비동기 결과는 큐를 다시 거쳐 루프에서 반영하고, 반영 전에 참조 비교로 같은 객체인지 확인한다.
- **경계를 넘는 것은 불변이거나 사본이다.** `PlayerSave`와 직렬화된 패킷이 그렇다. 반대로 `PlayerState` 참조가 새는 곳과 `RecordKill` 같은 위반이 있고, 규칙이 코드가 아니라 주석에 있다는 점이 이 영역의 가장 큰 약점이다.
- **못 한 것을 적었다.** `Dirty`가 죽은 필드이고, `MovementBlocked`가 풀리지 않으며, 입장 예외에 lease가 남을 수 있고, 문서 두 곳이 코드와 다르다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전망 위에 두고, 기록해 두는 것**이다.

다음 **[14장](ch14-map-movement.md) 맵·이동·충돌**은 이 장의 `PlayerState.SetInput`과 `FieldWorld.Tick`의 이동 부분을 확대해서 본다. 입력 순번과 속도 상한이 왜 있는지, 축을 나눠 충돌을 푸는 `IsWalkable` 두 줄이 어떻게 벽을 미끄러지게 하는지, 맵 데이터가 어떤 형식으로 클라이언트와 서버에 공유되는지를 다룬다. 이 장에서 상태를 **누가 어디에 쥐는가**를 정했다면 14장은 그 상태의 **위치 값이 어떻게 바뀌는가**를 다룬다.

**함께 읽을 문서**: [아키텍처](../part1-start/ch03-architecture.md), [고정 틱 게임 루프](ch12-tick-loop.md), [단일 writer와 일관성](../part6-concurrency/ch27-single-writer-lease-epoch.md), [전투와 성장 시스템](../part5-content/ch19-combat-growth.md), [AOI 구현](../../docs/performance-baseline.md#aoi-measurements), [용어집](../appendix/a-glossary.md), [겪은 실패와 교훈](../part7-operations/ch36-failures-vs-production.md).

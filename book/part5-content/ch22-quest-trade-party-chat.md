# 22장 퀘스트·거래·파티·채팅

> 이 장은 캐릭터가 월드에 서 있다는 사실에서 시작해, **사람과 사람, 사람과 NPC 사이에 오가는 약속**을 서버가 어떻게 지키게 하는지를 따라간다. 퀘스트는 "NPC가 한 약속", 거래는 "두 사람이 한 약속", 파티는 "여럿이 함께 있다는 약속", 채팅은 "말이 전해진다는 약속"이다. 앞의 셋은 틀리면 아이템과 골드가 복제되거나 사라지고, 마지막 하나는 틀려도 말 한마디가 사라질 뿐이다. 그 차이가 네 기능을 서로 다른 저장소에 앉힌 이유다.

**먼저 알고 오면 좋은 것**: 캐릭터를 쓸 수 있는 곳이 하나뿐이라는 writer lease(10장), Redis의 Lua와 Pub/Sub(9장), 전투 보상이 한 트랜잭션이라는 것(19장). 상점과 인벤토리는 21장에서 자세히 다루며 이 장은 링크만 건다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 퀘스트 진행도가 왜 따로 저장되지 않고 **전투 보상 트랜잭션에 얹혀** 올라가는가, 그리고 수락·진행·수령이 각각 어디서 무엇을 검증하는가.
2. 거래가 **신청 → 수락 → 제안 → 확정**의 2단계 확인으로 가는 이유, 세션이 Field 메모리에 있다는 것의 대가, 정산이 DB 한 트랜잭션인 이유와 그 트랜잭션이 막아 주지 못하는 것.
3. 파티 명단이 Redis에 있고 Field에는 사본만 있는 이유, 그리고 사본이 낡을 수 있는 경로.
4. 채팅이 Redis Pub/Sub 위에서 어떻게 여러 Gateway에 흩어진 사람에게 닿는지, 속도 제한과 금칙어가 어디까지 지켜 주는지.
5. 이 저장소가 이 기능들에서 학습용으로 단순화한 곳과, 코드를 읽다가 찾은 약점.

---

## 22.1 이 장에서 풀 문제

네 기능은 서로 달라 보이지만 풀어야 할 질문은 같은 뼈대를 가진다.

- **누가 이 요청을 믿을 수 있는 사실로 바꾸는가?** 클라이언트는 "퀘스트를 끝냈다", "이 아이템을 내놓는다", "저 사람은 내 파티원이다"라고 말할 수 있다. 서버는 그 말을 **자기가 가진 사실과 대조**해야 한다.
- **상태가 어디에 있는가?** 한 프로세스의 메모리, 공유 캐시(Redis), 영속 저장소(MySQL) 가운데 어디에 두느냐가 장애 때 무엇이 남는지를 정한다.
- **두 사람 이상의 상태를 한꺼번에 바꿀 때 중간에 멈추면 어떻게 되는가?** 거래는 두 캐릭터의 인벤토리를 맞바꾼다. 한쪽만 바뀐 채 멈추면 아이템이 복제되거나 사라진다.
- **같은 요청이 두 번 오면?** 네트워크는 응답을 잃을 수 있다. 사용자는 버튼을 다시 누른다.
- **상대가 사라지면?** 거래 도중 한쪽이 접속을 끊거나 맵을 옮긴다. 파티원이 로그아웃한다. 채팅을 받을 사람이 다른 Gateway에 붙어 있다.

앞의 세 기능은 **소유물**(골드·아이템·진행도)을 바꾸므로 "복제와 소실이 없는가"가 품질의 기준이다. 채팅은 소유물을 건드리지 않으므로 기준이 "남용을 얼마나 막는가"로 바뀐다. 이 장은 네 기능을 이 기준으로 한 줄에 놓고 읽는다.

> **앞 장 요약 (19~21장)**: NPC를 처치하면 Field가 보상 요청을 만들고, DBWorker가 경험치·골드·드롭·퀘스트 진행도를 한 트랜잭션에 쓴다(19장). 스킬은 데이터로 정의된 처리기로 돈다(20장). 아이템은 `CharacterItem` 행 하나가 하나의 소유 단위이고 상점은 `OperationReceipt`로 멱등하다(21장). 이 장의 퀘스트·거래는 그 위에 얹힌다.

---

## 22.2 큰 그림

### 22.2.1 네 기능의 상태는 어디에 있는가

그림이 이 장 전체의 지도다. 각 칸이 왜 그 색인지가 이 장의 내용이다.

![퀘스트, 거래, 파티, 채팅의 상태가 Field 메모리, Redis, MySQL 중 어디에 있는지 보여 주는 표](../images/ch22-state-owners.svg)

- **퀘스트는 전부 MySQL이다.** 정의(`Quest`)는 기획 자료로 Master DB에, 진행도(`CharacterQuest`)는 캐릭터의 소유 상태로 Game DB에 둔다. Field는 요청을 중계할 뿐 퀘스트 상태를 들고 있지 않다.
- **거래는 두 곳에 걸친다.** 진행 중인 "협상"은 Field 메모리에 있고, 성사되는 순간만 DBWorker의 한 트랜잭션이다. 협상은 사라져도 되는 상태이고 성사는 사라지면 안 되는 상태이기 때문이다.
- **파티는 Redis가 주인이고 Field에는 사본이 있다.** 파티원이 여러 Gateway와 Field에 흩어져 있기 때문이다(9장). Field는 Redis를 보지 않고 경험치 분배에 필요한 명단만 Gateway에게서 받는다.
- **채팅은 아무 데도 저장하지 않는다.** Redis Pub/Sub는 방송만 하고 기록하지 않는다. 받는 사람이 그 순간 없으면 말은 사라진다.

### 22.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **퀘스트 상태** (`QuestStatus`) | 0 진행 중, 1 완료 가능, 2 보상 완료. 행이 없으면 아직 수락 전(응답에서는 -1) | `CharacterQuest.Status` |
| **TradeSession** | 두 캐릭터의 진행 중인 거래. 제안 내용과 확정 여부를 든다 | Field 메모리(`_trades`) |
| **Settling** | 양쪽 확정이 끝나 DB 정산이 나간 상태. 이 동안 모든 거래 명령을 거절한다 | `TradeSession.Settling` |
| **영수증** (`OperationReceipt`) | `(종류, 요청 ID)`별로 요청 지문과 완료 응답을 저장해 같은 요청의 재처리를 막는다 | MySQL `OperationReceipt` |
| **역색인** | "이 캐릭터가 어느 파티인가"를 가리키는 키 | Redis `party-of:{월드}:{캐릭터}` |
| **Pub/Sub** | 구독자에게만 닿고 저장하지 않는 방송 | Redis 채널 `mmorpg:chat`, `mmorpg:party` |

정식 정의는 [용어집](../../docs/glossary.md)에 있다.

### 22.2.3 요청이 지나는 길: Field를 거치는 것과 거치지 않는 것

같은 "사람이 보낸 명령"인데 어떤 것은 Gateway가 직접 처리하고 어떤 것은 Field를 지난다. 가르는 기준은 하나다. **캐릭터의 골드·인벤토리·퀘스트 진행도를 바꾸는가.** 그것을 바꾸려면 writer lease(`OwnerId`, `OwnerEpoch`)가 필요하고, 그 lease를 쥔 것은 Field다.

```mermaid
flowchart TD
  C["클라이언트 패킷"] --> G["Gateway<br/>(샤드 스레드)"]
  G -->|"소유 상태를 바꾼다<br/>퀘스트·거래·상점·우편"| F["Field<br/>(lease 보유)"]
  F --> D["DBWorker<br/>(MySQL 트랜잭션)"]
  G -->|"소유 상태를 안 바꾼다<br/>파티·채팅"| R["Redis<br/>(Pub/Sub·키)"]
  G -->|"친구·길드·랭킹"| D
  R -->|"방송"| G2["모든 Gateway의<br/>구독자"]
```

`FieldRequestHandler`의 머리 주석이 이 규칙을 그대로 적고 있다. 그 아래 등록 목록에서 퀘스트와 거래가 Field로 넘어가는 줄을 확인한다.

```csharp
/// 캐릭터가 소유한 상태(HP·인벤토리·골드·퀘스트)를 건드리는 요청을 Field로 넘긴다.
///
/// 왜 Gateway가 직접 DBWorker를 부르지 않는가: 이 요청들은 모두 writer lease를 요구하고,
/// 그 lease를 쥔 곳은 Field다. Gateway는 OwnerId·OwnerEpoch를 알지 못한다.
/// 반대로 친구·길드·랭킹은 소유 상태를 건드리지 않으므로 Gateway가 DBWorker에 바로 묻는다.
/// </summary>
public sealed class FieldRequestHandler(FieldAdmissionProcessor admissions, FieldGameConnectionManager field, ILogger<FieldRequestHandler> logger)
{
    private readonly FieldAdmissionProcessor _admissions = admissions;
    private readonly FieldGameConnectionManager _field = field;

    public void RegisterTo(PacketDispatcher dispatcher)
    {
        dispatcher.Map(PacketId.AttackNpcRequest, Handle);
        dispatcher.Map(PacketId.SkillListRequest, Handle);
        dispatcher.Map(PacketId.UseSkillRequest, Handle);
        dispatcher.Map(PacketId.ReviveRequest, Handle);
        dispatcher.Map(PacketId.DiscardItemRequest, Handle);
        // 6단계 콘텐츠도 같은 이유로 Field를 지난다.
        dispatcher.Map(PacketId.ShopCommandRequest, Handle);
        dispatcher.Map(PacketId.MailListRequest, Handle);
        dispatcher.Map(PacketId.MailClaimRequest, Handle);
        dispatcher.Map(PacketId.QuestCommandRequest, Handle);
        dispatcher.Map(PacketId.TradeCommandRequest, Handle);
        // 채널 변경도 Field 를 지난다 — 지금 서 있는 좌표를 아는 것은 Field 뿐이다.
        dispatcher.Map(PacketId.ChannelChangeRequest, Handle);
    }

    private void Handle(NetworkPacket packet)
    {
        if (!_admissions.IsActive(packet.SessionId, out var admissionId)) return;
        _field.ForwardPublicAsync(packet.SessionId, admissionId, packet.Data, CancellationToken.None)
            .Observe(logger, "field request forwarding");
    }
```
*`GatewayServer/Handlers/FieldRequestHandler.cs:11-44`*

- **11~15행(주석)** 소유 상태를 건드리는 요청은 lease를 요구하고 lease를 쥔 곳이 Field라서 Field로 넘긴다. Gateway는 `OwnerId`·`OwnerEpoch`를 모른다.
- **33~34행** `QuestCommandRequest`와 `TradeCommandRequest`가 `Handle`로 들어간다.
- **39~44행** `Handle`은 입장이 활성인 세션만 골라 패킷을 **그대로** Field에 전달한다(`ForwardPublicAsync`). Gateway는 퀘스트 번호나 거래 상대를 읽지 않는다.

파티·채팅은 이 목록에 없다. 파티 명령은 `PartyHandler`, 채팅은 `ChatHandler`가 Gateway 안에서 처리한다. 이 구분이 22.5와 22.6의 출발점이다.

그리고 모든 명령이 지나는 입구가 하나 더 있다. 세션마다 종류별 토큰 버킷으로 유입을 제한하는 `SessionRateLimiter`다. 퀘스트·거래·파티 명령은 모두 "행동"(초당 20), 채팅은 별도(초당 2) 버킷이다.

```csharp
    private static RateKind KindOf(ushort packetId) => (PacketId)packetId switch
    {
        PacketId.MoveInput => RateKind.Move,
        PacketId.AttackNpcRequest or PacketId.UseSkillRequest or PacketId.ReviveRequest
            or PacketId.ChangeEquipmentRequest or PacketId.DiscardItemRequest
            // 6단계 콘텐츠 명령도 행동이다. 목록 조회 버킷에 같이 두면 창을 몇 개 여는 것만으로
            // 파티 수락이나 거래 확정이 조용히 사라진다.
            or PacketId.PartyCommandRequest or PacketId.SocialCommandRequest or PacketId.ShopCommandRequest
            or PacketId.MailClaimRequest or PacketId.QuestCommandRequest or PacketId.TradeCommandRequest
            // 채널 변경은 전이 절차를 통째로 돌린다. 연타로 그것을 돌리게 두면 안 된다.
            or PacketId.ChannelChangeRequest => RateKind.Action,
        // 채팅은 사람이 치는 속도가 상한이다. 조회와 섞으면 둘 중 하나가 반드시 잘못된 한도를 갖는다.
        PacketId.ChatRequest => RateKind.Chat,
        _ => RateKind.Query,
    };
```
*`GatewayServer/Networking/SessionRateLimiter.cs:61-75`*

- **64~71행** 파티·친구/길드·상점·우편·퀘스트·거래·채널 변경이 모두 `RateKind.Action`이다. 주석이 이유를 말한다. 조회 버킷(초당 5)에 두면 창을 몇 개 여는 것만으로 **파티 수락이나 거래 확정이 조용히 사라졌다.** 실제로 겪은 문제를 분류 변경으로 고친 흔적이다([패킷 규약 7절](../../docs/network-protocol.md)).
- **73행** 채팅은 사람이 치는 속도가 상한이므로 따로 센다.

---

## 22.3 퀘스트: NPC가 한 약속

퀘스트는 네 기능 가운데 가장 단순하다. 두 사람 사이의 합의도 없고 서버 사이를 흩어 놓을 상태도 없다. 그런데도 한 가지는 어렵다. **"몇 마리 잡았는가"라는 진행도를 어디에 두느냐**다. 이 절은 그 선택에서 출발한다.

### 22.3.1 데이터 모델: 정의는 CSV, 진행도는 행 하나

퀘스트 정의의 원본은 `data/master/quest.csv`다. 일곱 줄이 전부다.

```text
QuestId,Name,Kind,TargetId,TargetCount,RequiredLevel,RewardExp,RewardGold,RewardItemCode,Enabled
1,슬라임 퇴치,0,1,5,1,60,30,3001,1
2,늑대 사냥,0,2,5,2,150,60,3002,1
3,허수아비 실전 훈련,0,3,3,3,400,150,3003,1
4,동굴 정찰,0,5,6,2,240,100,2504,1
5,늪의 약탈자,0,6,6,3,360,180,2405,1
6,대지의 수호자,0,4,1,5,700,300,2509,1
7,오우거 왕좌,0,7,1,7,1200,600,2511,1
```
*`data/master/quest.csv:1-8`*

- `Kind`는 지금 `0`(NPC 처치) 한 종류뿐이다. `QuestData.Kind`의 주석이 "지금은 이 한 종류뿐이다"라고 적고 있다(`SharedProtocol/QuestDtos.cs:43`).
- `TargetId`는 처치 대상의 `NpcTypeId`다. 1 슬라임, 2 들개, 3 허수아비, 5 박쥐, 6 고블린, 4 골렘(중간 보스), 7 오우거(최종 보스)다.
- 보상은 경험치·골드·확정 아이템 한 개(`RewardItemCode`, 0이면 없음)다. 1~3번은 재료(3001~3003), 4·5번은 상점에서도 파는 장비, 6·7번은 보스 장비다.
- 이 CSV가 Master DB의 `Quest` 표로 들어가는 과정은 [23장](ch23-data-pipeline.md)이 다룬다. 코드는 `Quest.Enabled=1`인 행만 읽는다.

반면 **진행도는 캐릭터의 소유 상태**라 Game DB에 있다.

```sql
-- 캐릭터별 퀘스트 진행(C05).
-- 진행도는 처치 보상 트랜잭션 안에서 함께 갱신한다. 이미 그 트랜잭션이 열려 있으므로
-- 왕복이 늘지 않고, 보상과 진행도가 따로 커밋되어 어긋나는 일도 없다.
CREATE TABLE CharacterQuest (CharacterId BIGINT NOT NULL, QuestId INT NOT NULL, Progress INT NOT NULL DEFAULT 0, Status INT NOT NULL DEFAULT 0 CHECK (Status IN (0, 1, 2)), AcceptedAtUnixMs BIGINT NOT NULL, CompletedAtUnixMs BIGINT NOT NULL DEFAULT 0, PRIMARY KEY (CharacterId, QuestId), CONSTRAINT FK_CharacterQuest_Character FOREIGN KEY (CharacterId) REFERENCES `Character`(CharacterId)) ENGINE=InnoDB;
```
*`database/migrations/mysql/game/0007_quest.sql:1-4`*

- **기본키가 `(CharacterId, QuestId)`다.** 한 캐릭터가 같은 퀘스트를 두 번 가질 수 없다. "캐릭터당 1회"라는 규칙이 코드가 아니라 **스키마**에 있다.
- `Status`는 0·1·2만 허용한다(`CHECK`). 행이 없는 것이 "수락 전"이다. 응답에서는 이것을 -1로 바꿔 보낸다(22.3.2).
- 이 표의 머리 주석이 이 장 퀘스트 절 전체의 설계를 요약한다. **진행도는 처치 보상 트랜잭션 안에서 함께 갱신한다.**

| 상태 | 값 | 의미 | 바뀌는 때 |
| --- | ---: | --- | --- |
| 수락 전 | (행 없음, 응답 -1) | | |
| 진행 중 `Active` | 0 | `Progress < TargetCount` | 수락 |
| 완료 가능 `Completable` | 1 | 목표를 채웠다 | 마지막 처치가 보상 트랜잭션에서 올릴 때 |
| 보상 완료 `Rewarded` | 2 | 보상까지 받았다 | 수령 |

![퀘스트 한 건의 일생: 목록, 수락, 처치 진행, 수령 네 단계와 Status가 바뀌는 모습](../images/ch22-quest-flow.svg)

### 22.3.2 목록: 어디서든 볼 수 있다

목록 요청(`QuestCommand.List`)은 Field가 DBWorker에서 **정의와 내 진행도를 함께** 읽어 합쳐 돌려준다. NPC 근처가 아니어도 된다.

```csharp
    private async Task QuestAsync(string admissionId, PlayerState player, QuestCommandRequest request, CancellationToken token)
    {
        if (!Enum.IsDefined((QuestCommand)request.Command))
        {
            await OnLoopAsync(() => { QueuePublic(player, new QuestCommandResponse { Result = (short)QuestResult.InvalidRequest, CommandId = request.CommandId }, PacketId.QuestCommandResponse); return 0; }, token);
            return;
        }

        if ((QuestCommand)request.Command == QuestCommand.List)
        {
            var list = await _dbWorker.QuestListAsync(new QuestListRequestData { WorldId = _options.WorldId, CharacterId = player.Admission.CharacterId }, token);
            await OnLoopAsync(() =>
            {
                if (!_world.TryGet(admissionId, out var current) || current != player) return 0;
                QueuePublic(current, BuildQuestList(list), PacketId.QuestListResponse);
                return 0;
            }, token);
            return;
        }
```
*`FieldServer/World/FieldRuntime.cs:614-632`*

`QuestAsync`는 `Enum.IsDefined`로 명령 값을 먼저 걸러낸다(616행). 목록은 DB 응답을 기다리는 동안 루프를 붙잡지 않고(`await _dbWorker...`), 응답이 오면 **다시 루프 일감으로** 돌아와 `QueuePublic`한다(625~630행). 돌아온 뒤 `_world.TryGet(...) && current == player`로 "그 사이 그 사람이 나가지 않았는가"를 확인하는 것이 이 코드베이스가 반복해서 쓰는 모양이다(13장).

정의와 진행도를 합치는 `BuildQuestList`는 진행도 행이 없으면 `Status = -1`을 넣는다(`FieldRuntime.cs:693`). 클라이언트는 `-1`이면 "수락", `1`이면 "보상 받기" 버튼을 보인다(`TestClient/Scenes/FieldScene.Services.cs:92-96`).

### 22.3.3 수락: Field가 위치를, DBWorker가 나머지를

수락과 수령은 NPC에게 말을 거는 행동이라 **NPC 반경 안에 있어야** 한다. Field가 그것을 확인한다.

```csharp
    private Task<bool> CanUseServiceAsync(string admissionId, PlayerState player, int serviceId, bool quests, CancellationToken token)
        => OnLoopAsync(() => _world.TryGet(admissionId, out var current) && current == player
            && !current.Dead && !current.Transferring && MapCatalog.TryGet(current.MapId, out var map)
            && map.Services.Any(service => service.Id == serviceId && service.GivesQuests == quests && service.InRange(current.X, current.Y)), token);
```
*`FieldServer/World/FieldRuntime.cs:510-513`*

- 살아 있고(`!Dead`), 맵 전이 중이 아니고(`!Transferring`), 지금 맵에 `GivesQuests == true`인 서비스 NPC가 있고, 그 NPC의 반경 192픽셀 안(`InRange`)이어야 한다. `InRange`는 NaN·무한대 좌표도 걸러낸다(`SharedWorld/TownService.cs:16-17`).
- 마지막 인자 `quests`가 `service.GivesQuests == quests`와 비교된다. **상점 NPC에게 퀘스트를 받을 수 없고 반대도 마찬가지다.**
- 서비스 ID는 클라이언트가 보내지만 **좌표는 서버가 들고 있는 값**이다. 클라이언트가 "나는 NPC 앞이다"라고 주장할 방법이 없다.

이 검사를 통과하면 Field가 `QuestAcceptAsync`/`QuestCompleteAsync`를 DBWorker로 보낸다. 요청에는 **lease 정보(`OwnerId`, `OwnerEpoch`)**가 실린다.

```csharp
        if (!await CanUseServiceAsync(admissionId, player, request.ServiceId, true, token))
        {
            await OnLoopAsync(() => { QueuePublic(player, new QuestCommandResponse { Result = (short)QuestResult.InvalidRequest, CommandId = request.CommandId }, PacketId.QuestCommandResponse); return 0; }, token);
            return;
        }

        var command = new QuestCommandRequestData
        {
            WorldId = _options.WorldId, CommandId = request.CommandId, CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId, OwnerEpoch = player.OwnerEpoch, Command = request.Command, QuestId = request.QuestId,
        };
        var result = (QuestCommand)request.Command == QuestCommand.Accept
            ? await _dbWorker.QuestAcceptAsync(command, token)
            : await _dbWorker.QuestCompleteAsync(command, token);
```
*`FieldServer/World/FieldRuntime.cs:634-647`*

여기서부터는 DBWorker의 일이다. 수락 쪽 본문이다.

```csharp
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<QuestCommandResultData>(connection, transaction, request.CommandId, "quest-accept", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "quest-accept", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId); }
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var level = await ScalarAsync(connection, transaction,
                "SELECT Character.Level FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
                + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
                + " AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
                + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"), token,
                ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now));
            if (level is null) { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.NotFound, request.CommandId); }
            if (Convert.ToInt32(level) < definition.RequiredLevel)
            { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.LevelTooLow, request.CommandId); }

            var active = Convert.ToInt32(await ScalarAsync(connection, transaction,
                "SELECT COUNT(*) FROM CharacterQuest WHERE CharacterId=@id AND Status<2", token, ("@id", request.CharacterId)));
            if (active >= MaxActiveQuests) { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId); }

            // 이미 수락했거나 보상까지 받은 퀘스트는 다시 수락하지 않는다. PRIMARY KEY 가 그것을 막는다.
            var rows = await ExecuteAsync(connection, transaction,
                "INSERT INTO CharacterQuest (CharacterId,QuestId,Progress,Status,AcceptedAtUnixMs)"
                + " SELECT @id,@quest,0,0,@now WHERE NOT EXISTS (SELECT 1 FROM CharacterQuest WHERE CharacterId=@id AND QuestId=@quest)", token,
                ("@id", request.CharacterId), ("@quest", request.QuestId), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.AlreadyAccepted, request.CommandId); }
```
*`DBWorkerServer/QuestRepository.cs:81-106`*

차례로 읽자.

- **81~85행 영수증.** `OperationReceipt`에서 같은 `CommandId`를 찾는다. 있으면 **저장된 응답을 그대로 재생**하고(`existing`), 본문이 다르면 `RequestConflict`다. 없으면 자리를 예약한다. 21장 상점과 같은 모양이다.
- **86~95행 lease와 레벨.** `Character`와 `CharacterRuntime`을 조인해 **이 Field가 지금 writer인지**(`OwnerId`·`OwnerEpoch`·`LeaseExpiresAtUnixMs >= now`)를 한 쿼리에서 확인하고 레벨을 읽는다. MySQL에서는 `FOR UPDATE`로 행을 잠근다. 행이 없으면(남의 lease거나 만료) `NotFound`, 레벨이 모자라면 `LevelTooLow`다. 시각은 애플리케이션이 아니라 **DB 시각**(`GetDatabaseUnixMillisecondsAsync`)이다.
- **97~99행 진행 중 한도.** 상태가 2 미만인 퀘스트가 `MaxActiveQuests`(10, `QuestRepository.cs:31`) 이상이면 거절한다. 지금 정의가 일곱 개뿐이라 이 한도는 닿을 일이 없다(기획이 늘 때를 대비한 상한이다).
- **101~106행 중복 수락.** `INSERT ... SELECT ... WHERE NOT EXISTS`로 **행이 없을 때만** 넣는다. 영향받은 행이 1이 아니면 `AlreadyAccepted`다. 기본키가 한 번 더 막아 주지만 코드가 먼저 판정해 오류 대신 의미 있는 결과 코드를 준다.

검증을 순서로 놓으면 사다리가 된다.

```mermaid
flowchart TD
  A["QuestCommandRequest<br/>(Accept)"] --> B{"명령 값이 정의돼 있나<br/>(Field)"}
  B -- 아니오 --> X1["InvalidRequest"]
  B -- 예 --> C{"살아 있고 퀘스트 NPC<br/>반경 192px 안인가 (Field)"}
  C -- 아니오 --> X1
  C -- 예 --> D{"같은 CommandId가<br/>이미 처리됐나 (DBWorker)"}
  D -- 예, 본문 같음 --> R1["저장된 응답 재생"]
  D -- 예, 본문 다름 --> X2["RequestConflict"]
  D -- 아니오 --> E{"내가 writer이고<br/>레벨이 충분한가"}
  E -- 아니오 --> X3["NotFound / LevelTooLow"]
  E -- 예 --> F{"행이 없을 때만 INSERT"}
  F -- 이미 있음 --> X4["AlreadyAccepted"]
  F -- 삽입됨 --> OK["Status = 0 으로 수락"]
```

실패한 경로가 모두 `RollbackAsync`로 끝나므로 **영수증 예약도 함께 사라진다.** 레벨이 오른 뒤 같은 `CommandId`로 다시 보내면 새로 판정받는다. 반대로 성공한 응답은 영수증에 남아 재전송 때 그대로 돌아간다.

### 22.3.4 처치 진행: 이미 열린 트랜잭션에 얹는다

이 장의 퀘스트 설계에서 가장 중요한 결정이다. `QuestRepository` 머리 주석이 문제를 정확히 적고 있다.

```csharp
/// <summary>
/// 퀘스트.
///
/// <b>진행도를 어디에 둘 것인가</b>가 이 기능의 설계 문제다. 처치할 때마다 DB에 쓰면 왕복이 늘고,
/// 메모리에 두고 주기 저장하면 서버가 죽을 때 그만큼 사라진다.
///
/// 여기서는 세 번째 답을 골랐다 — <b>이미 열려 있는 트랜잭션에 얹는다.</b>
/// NPC를 처치하면 어차피 보상 트랜잭션(<see cref="CombatRepository"/>)이 한 번 돈다.
/// 그 안에서 진행도를 함께 갱신하면 왕복이 늘지 않고, 보상과 진행도가 따로 커밋되어 어긋나지도 않으며,
/// 프로세스가 죽어도 "보상은 받았는데 진행도는 없다"가 생기지 않는다.
/// 진행도 갱신이 처치보다 잦은 종류(채집·이동 등)가 생기면 그때는 다시 판단해야 한다.
/// </summary>
```
*`DBWorkerServer/QuestRepository.cs:13-24`*

선택지는 셋이다.

1. **처치마다 따로 DB에 쓴다.** 왕복이 늘고, "보상은 들어갔는데 진행도는 안 올랐다"가 생길 수 있다.
2. **메모리에 두고 주기 저장한다.** 서버가 죽으면 그만큼 진행도가 사라진다. 5초마다 저장하는 위치와 달리 진행도는 사용자가 "분명히 잡았는데"라고 항의할 대상이다.
3. **이미 열려 있는 트랜잭션에 얹는다.** 처치하면 어차피 보상 트랜잭션(19장)이 한 번 돈다. 그 안에서 진행도를 함께 올리면 왕복이 늘지 않고, **보상과 진행도가 한 번에 커밋되거나 한 번에 롤백**된다.

저장소는 세 번째를 골랐다. 호출 지점은 `CombatRepository.RewardAttemptAsync`의 안쪽이다.

```csharp
            // 퀘스트 진행도를 같은 트랜잭션에서 올린다. 이미 열려 있는 트랜잭션이라 왕복이 늘지 않는다.
            if (request.NpcTypeId > 0)
                await quests.AdvanceKillProgressAsync(connection, transaction, request.CharacterId, request.NpcTypeId, questDefinitions, token);
```
*`DBWorkerServer/CombatRepository.cs:165-167`*

`NpcTypeId > 0`일 때만 부른다. 그리고 진행도를 올리는 본문은 이렇다.

```csharp
    /// <summary>
    /// NPC 종류 하나를 처치했을 때 오르는 진행도. <b>보상 트랜잭션 안에서</b> 불린다.
    /// 목표를 채우면 그 자리에서 "완료 가능"으로 바꾼다 — 따로 훑는 배치가 필요 없다.
    /// </summary>
    public async Task AdvanceKillProgressAsync(DbConnection connection, DbTransaction transaction, long characterId, int npcTypeId,
        IReadOnlyList<QuestData> definitions, CancellationToken token)
    {
        foreach (var quest in definitions.Where(quest => quest.Kind == 0 && quest.TargetId == npcTypeId))
        {
            await ExecuteAsync(connection, transaction,
                "UPDATE CharacterQuest SET Progress=Progress+1 WHERE CharacterId=@id AND QuestId=@quest AND Status=0", token,
                ("@id", characterId), ("@quest", quest.QuestId));
            await ExecuteAsync(connection, transaction,
                "UPDATE CharacterQuest SET Status=1 WHERE CharacterId=@id AND QuestId=@quest AND Status=0 AND Progress>=@target", token,
                ("@id", characterId), ("@quest", quest.QuestId), ("@target", quest.TargetCount));
        }
    }
```
*`DBWorkerServer/QuestRepository.cs:222-238`*

- **229행** 이 NPC 종류를 목표로 하는 `Kind == 0` 퀘스트를 모두 찾는다. 같은 NPC를 목표로 하는 퀘스트가 둘이어도 둘 다 오른다.
- **231~233행** `Progress = Progress + 1`을 **`Status = 0`일 때만** 한다. 아직 수락하지 않은 캐릭터(행이 없다)나 이미 목표를 채운 캐릭터(상태 1·2)에게는 0행이 바뀐다. 그래서 **"수락 이전의 처치는 소급되지 않는다"**와 **"목표를 넘겨서 올라가지 않는다"**가 코드 한 줄의 조건에서 따라 나온다.
- **234~236행** 목표에 닿았으면(`Progress >= @target`) 같은 자리에서 상태를 1로 바꾼다. "완료 가능을 찾아내는 배치"가 따로 없다.

전체 흐름을 한 장으로 보면 진행도가 어느 줄에 얹히는지가 분명하다.

```mermaid
sequenceDiagram
  autonumber
  participant F as Field
  participant D as DBWorker
  participant M as MySQL
  F->>D: RewardAsync (처치자, NpcTypeId, 경험치·골드·드롭)
  D->>M: BEGIN + 영수증 예약
  D->>M: 경험치·골드·레벨 UPDATE, 드롭 INSERT
  D->>M: 진행도 Progress + 1 (Status 0만), 목표 도달이면 Status = 1
  D->>M: 영수증 완료 + COMMIT
  D-->>F: CombatRewardData
  Note over F,M: 수령은 나중에 별도 요청(Complete)이고 별도 트랜잭션이다
```

이 방식이 **중복 처치에 안전한 이유**도 확인해 두자. 같은 시체에 대한 보상 요청이 두 번 와도 보상 전체가 영수증으로 한 번만 처리된다(19장). 진행도는 그 트랜잭션의 일부이므로 영수증이 재생될 때는 `AdvanceKillProgressAsync`가 아예 다시 실행되지 않는다. 그래서 진행도가 이중으로 오르지 않는다. DB 계약 검사가 이것을 직접 확인한다. 보스를 처치하는 같은 요청을 두 번 보내고도 진행도가 정확히 1인지 본다.

```csharp
        var combat = new CombatRepository(connections, dialect, options, quests);
        var boss = data.NpcTypes.Single(npc => npc.NpcTypeId == 4);
        var kill = new CombatRewardRequest
        {
            WorldId = 1, CharacterId = characterId, OwnerId = "expansion-contract", OwnerEpoch = epoch,
            RequestId = Guid.NewGuid().ToString("N"), NpcTypeId = boss.NpcTypeId,
            Exp = boss.ExpReward, Gold = boss.GoldReward, ClassCode = 0,
        };
        Require((await combat.RewardAsync(kill, default)).Result == 0 && (await combat.RewardAsync(kill, default)).Result == 0,
            "Boss kill replay failed.");
        var list = await quests.ListAsync(new QuestListRequestData { WorldId = 1, CharacterId = characterId }, default);
        Require(list.Data!.Progress.Single(quest => quest.QuestId == 6) is { Progress: 1, Status: 1 }, "Boss quest progress was duplicated.");
```
*`tests/ImplementationChecks/ContentExpansionContracts.cs:90-101`*

**누가 진행도를 얻는가**도 코드에 있다. `GrantKillRewardAsync`는 처치한 캐릭터 한 명의 `CharacterId`·`NpcTypeId`만 요청에 싣는다.

```csharp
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
```
*`FieldServer/World/FieldRuntime.cs:308-322`*

파티원은 `PartyMemberIds`로 **경험치만** 나눠 받는다(19장). 진행도는 이 요청의 `CharacterId`, 곧 막타를 넣은 사람에게만 오른다. [콘텐츠 규칙](../../docs/content-expansion.md)의 "퀘스트 처치 진행은 마지막 타격 캐릭터 기준이다"가 이 코드다. 둘이 같이 사냥해도 막타를 친 쪽만 목표에 가까워진다는 뜻이고, 이 규칙이 파티 사냥에서 불만이 될 수 있음을 22.3.7에서 적는다.

### 22.3.5 수령: 조건부 UPDATE가 문지기다

수령은 반대로 **여러 가지를 한꺼번에 준다.** 경험치·골드·아이템·(레벨업으로 생기는) 스킬 습득이 한 트랜잭션이다. 문지기는 가장 먼저 나오는 조건부 UPDATE다.

```csharp
            // 완료 표시를 조건부로 건다. 두 요청이 동시에 들어와도 여기서 하나만 통과한다.
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);


            int level;
            int classCode;
            long exp;
            long gold;
            await using (var command = Command(connection, transaction,
                "SELECT Character.Level,Character.Exp,Character.Gold,Character.ClassCode FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
                + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner AND CharacterRuntime.OwnerEpoch=@epoch"
                + " AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
                + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE")))
            {
                Add(command, "@id", request.CharacterId); Add(command, "@owner", request.OwnerId); Add(command, "@epoch", request.OwnerEpoch); Add(command, "@now", now);
                await using var reader = await command.ExecuteReaderAsync(token);
                if (!await reader.ReadAsync(token))
                { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId); }
                level = Convert.ToInt32(reader.GetValue(0));
                exp = Convert.ToInt64(reader.GetValue(1));
                gold = Convert.ToInt64(reader.GetValue(2));
                classCode = Convert.ToInt32(reader.GetValue(3));
            }

            var completed = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterQuest SET Status=2,CompletedAtUnixMs=@now WHERE CharacterId=@id AND QuestId=@quest AND Status=1", token,
                ("@now", now), ("@id", request.CharacterId), ("@quest", request.QuestId));
            if (completed != 1) { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.NotCompletable, request.CommandId); }
```
*`DBWorkerServer/QuestRepository.cs:142-169`*

- **150~164행** 수락과 같은 lease 확인 쿼리에서 레벨·경험치·골드·직업을 읽는다. 읽고 나면(MySQL에서는 `FOR UPDATE`) 이 캐릭터 행은 트랜잭션이 끝날 때까지 잠겨 있다.
- **166~169행** `UPDATE ... SET Status=2 ... WHERE Status=1`. **상태가 1일 때만** 2로 바꾸고 영향받은 행이 1이 아니면 `NotCompletable`로 롤백한다. 두 요청이 거의 동시에 들어와도 **하나만** 1행을 바꾼다. 이미 수령했거나 아직 못 채웠거나 수락하지도 않은 경우가 전부 이 한 줄에서 걸린다.

그 뒤가 보상이다.

```csharp
            if (definition.RewardItemCode > 0)
            {
                var owned = Convert.ToInt32(await ScalarAsync(connection, transaction,
                    "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", request.CharacterId)));
                if (owned + 1 > options.InventoryCapacity)
                { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.InventoryFull, request.CommandId); }
                await ExecuteAsync(connection, transaction, "INSERT INTO CharacterItem (CharacterId,Code,Quantity) VALUES (@id,@code,@quantity)", token,
                    ("@id", request.CharacterId), ("@code", definition.RewardItemCode), ("@quantity", Math.Min(1, maxStack)));
            }

            exp += definition.RewardExp;
            gold += definition.RewardGold;
            while (levels.TryGetValue(level, out var need) && need > 0 && exp >= need) { exp -= need; level++; }
            await ExecuteAsync(connection, transaction, "UPDATE Character SET Exp=@exp,Level=@level,Gold=@gold WHERE CharacterId=@id", token,
                ("@exp", exp), ("@level", level), ("@gold", gold), ("@id", request.CharacterId));
```
*`DBWorkerServer/QuestRepository.cs:171-185`*

- **173~176행** 가방 검사. 보유 아이템(`Status=0`)이 `InventoryCapacity`(기본 64, `DbWorkerOptions.cs:16`)를 넘으면 `InventoryFull`로 **전체를 롤백**한다. 방금 2로 바꾼 상태도 되돌아가 퀘스트는 완료 가능(1) 그대로 남는다. 가방을 비우고 다시 누르면 된다. [콘텐츠 규칙](../../docs/content-expansion.md)이 말하는 "확정 보상이 일반 드롭처럼 버려지지 않게 한다"가 이 줄이다.
- **177~178행** 아이템은 항상 **수량 1**(`Math.Min(1, maxStack)`)로 한 행을 만든다.
- **181~185행** 경험치를 더하고 레벨을 올리는 반복은 19장의 보상과 같은 모양이다.

그 아래에서 같은 트랜잭션이 레벨업으로 새로 자격이 생긴 스킬을 `CharacterSkill`에 넣고(187~195행), 응답을 영수증에 저장한 뒤 커밋한다(208~209행). 커밋 뒤에야 게임 로그를 큐에 올린다(211~215행). **롤백된 보상이 로그에 남으면 정산이 어긋나므로** 로그는 항상 커밋 뒤다.

Field는 응답을 받아 메모리 상태를 맞춘다. 서버가 계산한 `Level`·`Exp`·`Gold`와 습득한 스킬을 그대로 적용하고, 아이템이 있으면 인벤토리를 다시 읽는다.

```csharp
        // 완료 보상은 경험치·골드·아이템을 함께 준다. 바뀐 것을 그 자리에서 다시 읽어 보낸다.
        var rewarded = result.Result == 0 && (QuestCommand)request.Command == QuestCommand.Complete;
        var equipment = rewarded && result.Data?.RewardItemCode > 0
            ? await _dbWorker.LoadEquipmentAsync(_options.WorldId, player.Admission.CharacterId, token) : null;
        await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player) return 0;
            if (rewarded && result.Data is not null)
            {
                current.ApplyReward(new CombatRewardData { Level = result.Data.Level, Exp = result.Data.Exp, Gold = result.Data.Gold, LearnedSkillIds = result.Data.LearnedSkillIds });
                QueueSkillList(current);
                if (equipment is { Result: 0, Data: not null })
                {
                    current.ChangeEquipment(equipment.Data);
                    QueuePublic(current, new EquipmentInventoryResponse { Result = 0, State = current.Equipment }, PacketId.EquipmentInventoryResponse);
                }

                QueuePublic(current, current.Progress(), PacketId.CharacterProgress);
            }

            QueuePublic(current, new QuestCommandResponse
            {
                Result = (short)result.Result, CommandId = request.CommandId, QuestId = request.QuestId,
                Status = result.Data?.Status ?? 0, Progress = result.Data?.Progress ?? 0,
            }, PacketId.QuestCommandResponse);
            return 0;
        }, token);
```
*`FieldServer/World/FieldRuntime.cs:649-675`*

- **650~652행** 보상이 아이템을 포함할 때만 인벤토리를 다시 읽는다(DB 왕복 한 번 더).
- **656~658행** `ApplyReward`는 19장의 처치 보상과 **같은 함수**다. 퀘스트 보상과 처치 보상이 한 경로로 합쳐지는 자리다.
- **669~673행** 응답에는 결과 코드와 `CommandId`가 실린다. 클라이언트는 자기가 보낸 `CommandId`와 비교해 "내 요청에 대한 응답"임을 안다.

### 22.3.6 클라이언트가 응답을 모를 때

네트워크가 응답을 잃으면 클라이언트는 성공했는지 실패했는지 모른다. TestClient는 이때 **같은 요청을 같은 `CommandId`로 다시 보낸다.** 영수증이 있어서 안전하다.

```csharp
        if (received.Quest is { } result)
        {
            if (_pendingQuest?.CommandId == result.CommandId)
            {
                if ((QuestResult)result.Result != QuestResult.Unavailable) _pendingQuest = null;
                _serviceMessage = result.Result == 0 ? "의뢰 처리가 완료되었다." : QuestMessage(result.Result);
                if (result.Result == 0) _ = RequestQuestsAsync();
            }
            return true;
        }
```
*`TestClient/Scenes/FieldScene.Services.cs:194-203`*

- **198행** 결과가 `Unavailable`(DB가 일시적으로 못 받음)이 **아닐 때만** 대기 중인 요청을 지운다. `Unavailable`이면 `_pendingQuest`가 남고 같은 `CommandId`로 재전송 대상이 된다.
- 새 버튼을 누를 때만 `Guid.NewGuid()`로 새 `CommandId`가 만들어진다(`FieldScene.Services.cs:93-97`).

서버 쪽에서 보면 같은 `CommandId`가 **처음 처리 중**인데 또 오는 경우(동시 두 번)는 `ReserveReceiptAsync`가 키 중복으로 거절해 `Unavailable`을 돌려준다(`QuestRepository.cs:294-306`). 클라이언트는 곧 같은 요청으로 재확인하고, 첫 요청이 끝난 뒤라면 저장된 응답을 받는다. 그 응답으로 성공이 확정되면 클라이언트는 목록을 다시 요청해 화면을 맞춘다(`FieldScene.Services.cs:200`).

여기서 코드가 말해 주는 한계도 하나 있다. 목록은 **처치 직후 서버가 밀어 주지 않는다.** 퀘스트 진행도를 알리는 패킷이 `PacketId`에 없고(`QuestListResponse`, `QuestCommandResponse`뿐이다) 클라이언트는 NPC 창을 열 때와 명령이 성공한 뒤에만 목록을 다시 읽는다. 사냥하는 동안 화면의 진행도가 낡아 있을 수 있다. 상용이라면 진행도 갱신 알림을 따로 보낸다.

### 22.3.7 보스 처치와의 연결

보스는 이 시스템에서 **별도 코드가 없다.** 골렘(`NpcTypeId` 4)과 오우거(7)는 `npc_type.csv`의 한 줄이고, 6번(`TargetId=4, TargetCount=1`)과 7번 퀘스트(`TargetId=7, TargetCount=1`)가 그 처치를 목표로 한다. 수락 → 처치 → 완료 가능 → 수령이 일반 퀘스트와 완전히 같은 길을 간다.

특별한 것은 **보상 아이템이 귀속**이라는 점이다. `item.csv`에서 6번 보상 2509(대지 파괴자)와 7번 보상 2511(서리 지배자)은 `Tradable=0`이고 장착 요구 레벨이 7·9다. [콘텐츠 규칙](../../docs/content-expansion.md)은 이유를 이렇게 적는다. 일반 드롭은 가방이 차면 **드롭을 포기**하는데, 보스의 확정 장비가 그렇게 사라지면 안 되므로 드롭이 아니라 퀘스트 보상으로 보호한다. 가방이 가득 차면 22.3.5의 `InventoryFull` 롤백이 보상을 지켜 준다. 귀속은 거래(22.4)와 상점 판매(21장)가 막는다.

종단 검사는 이 전체 여정을 실제 서버로 확인한다. 아래는 보스 처치 뒤 마을로 돌아와 퀘스트를 수령하고 **같은 `CommandId`로 한 번 더 보내 보는** 부분이다.

```csharp
                foreach (var questId in new[] { 6, 7 })
                {
                    var commandId = Guid.NewGuid().ToString("N");
                    await session.SendQuestAsync(QuestCommand.Complete, questId, commandId);
                    var completed = await session.WaitForQuestCommandAsync();
                    Require(completed.Result == 0 && completed.Status == 2, $"Boss quest {questId} completion failed.");
                    var before = await session.RequestEquipmentAsync();
                    var beforeProgress = session.CombatProgress;
                    await session.SendQuestAsync(QuestCommand.Complete, questId, commandId);
                    Require((await session.WaitForQuestCommandAsync()).Result == 0, "Quest completion replay failed.");
                    var after = await session.RequestEquipmentAsync();
                    Require(before.Gold == after.Gold && before.Items.Length == after.Items.Length
                        && beforeProgress.Level == session.CombatProgress.Level && beforeProgress.Exp == session.CombatProgress.Exp,
                        "Quest replay granted duplicate currency, experience or items.");
                }
```
*`tests/EndToEndChecks/BossPlaythrough.cs:93-107`*

- **101~106행** 같은 `commandId`로 다시 보내고 골드·아이템 수·레벨·경험치가 하나도 바뀌지 않는지 확인한다. 영수증이 재생을 보증한다.

### 22.3.8 퀘스트가 틀어질 때

| 상황 | 일어나는 일 | 근거 |
| --- | --- | --- |
| NPC에서 멀리 떨어진 채 수락 | Field가 `InvalidRequest` | `CanUseServiceAsync` |
| 레벨 부족 | `LevelTooLow`, 롤백 | `QuestRepository.cs:94-95` |
| 이미 수락/보상 받은 퀘스트 | `AlreadyAccepted` | 101~106행 |
| 목표 미달에서 수령 | `NotCompletable`, 롤백 | 166~169행 |
| 가방이 가득 찬 채 수령 | `InventoryFull`, **퀘스트는 완료 가능 유지** | 173~176행 |
| 같은 요청을 다시 보냄 | 저장된 응답 재생 | 영수증 |
| 같은 ID에 다른 내용 | `RequestConflict` | `ReceiptAsync` |
| Field가 lease를 잃은 뒤 요청 | `NotFound`/`Unavailable`로 거절 | lease 조인 쿼리, `ContentExpansionContracts.cs:146-147`이 검증 |
| DB가 일시 실패 | `Unavailable`, DBWorker가 최대 3번 재시도(`RetryDatabaseFailureAsync`) 뒤 클라이언트가 같은 요청으로 재확인 | 351~364행 |
| 처치 보상 요청 자체가 실패 | 진행도도 함께 사라진다. **재시도가 없다** | 19장 약점 |
| 사냥 중 NPC 정의가 사라짐/`Enabled=0` | 진행이 멈추고 수령은 `NotFound` | `DefinitionsAsync`가 `Enabled=1`만 읽음 |

마지막 두 줄이 이 설계의 **대가**다. 진행도를 보상 트랜잭션에 얹었으므로 보상이 사라지면 진행도도 사라진다. 19장이 정리한 "보상 요청 실패 시 재시도·보관 없이 사라짐"이 퀘스트에도 그대로 번진다. 그리고 파티 사냥에서 막타 규칙이 진행도에 적용된다는 점, 처치 직후 진행도 알림이 없다는 점이 사용자 경험 쪽 약점이다.

---

## 22.4 거래: 두 사람이 한 약속

퀘스트는 한 사람의 상태를 바꾼다. 거래는 **서로 모르는 두 사람의 상태를 한 번에 바꾼다.** 이 절이 이 장의 중심이다. 틀리면 아이템이 복제되거나 사라지고, 그것이 온라인 게임 경제를 망치는 가장 흔한 길이기 때문이다.

### 22.4.1 거래가 어려운 이유

두 사람이 아이템을 맞바꾼다고 하자. 가장 순진한 구현은 "A가 내놓으면 서버가 A의 아이템을 지우고, B가 내놓으면 B의 것을 지운 뒤 서로에게 준다"다. 이 구현은 세 군데에서 무너진다.

1. **먹튀.** A가 먼저 내놓았는데 B가 내놓지 않고 끊으면 A만 손해다. 그래서 **양쪽이 모두 확정한 순간에 한 번에** 맞바꿔야 한다.
2. **바꿔치기.** B가 "이 검과 바꾸자"고 제시하고 A가 확정한 직후 B가 제시를 싸구려로 바꾼다. A가 본 것과 실제로 교환되는 것이 달라진다. 그래서 **제시가 바뀌면 이미 한 확정이 모두 풀려야** 한다.
3. **중간에 멈춤.** 정산 도중 서버가 죽거나 DB가 끊기면 한쪽만 바뀔 수 있다. 그래서 정산은 **한 트랜잭션**이어야 한다.

이 저장소의 설계는 이 세 가지에 각각 답한다. 협상은 Field 메모리의 상태 기계(1·2번), 정산은 DBWorker의 한 트랜잭션(3번)이다.

### 22.4.2 세션이 Field 메모리에 있는 이유와 한계

거래 세션을 어디에 둘 것인가는 파티와 정반대의 결론으로 갔다. `TradeSession`의 머리 주석이 이유를 말한다.

```csharp
/// <summary>
/// 같은 Field 안의 두 사람이 진행 중인 거래.
///
/// 거래에 "서로 가까이 있어야 한다"는 제약을 걸었으므로 두 사람은 반드시 같은 Field에 있다.
/// 그래서 세션을 Redis에 나눠 둘 이유가 없고, 게임 루프 스레드가 잠금 없이 다룰 수 있다.
///
/// 상태 기계는 네 칸이다: 신청 → 수락 → (각자 제안·확정) → 성사.
/// <b>제안이 바뀌면 양쪽 확정이 함께 풀린다.</b> 그러지 않으면 "상대가 확정한 뒤 몰래 바꾸기"가 통한다.
/// </summary>
```
*`FieldServer/World/FieldContent.cs:5-13`*

요지는 이렇다. 거래에 **"서로 가까이 있어야 한다"**는 제약을 걸었으므로(`TradeRadius = 300f`, `FieldRuntime.cs:27`) 두 사람은 반드시 **같은 Field**에 있다. 같은 프로세스 안이면 상태를 나눠 가질 이유가 없고, 파티처럼 Redis에 둘 이유도 없다. 세션은 게임 루프 스레드만 만지므로 **잠금이 필요 없다**(12·13장).

이 선택의 **대가**를 정직하게 적어 둔다.

| 얻은 것 | 치른 것 |
| --- | --- |
| 잠금 없는 단일 스레드 상태 기계 | 맵·Field를 넘는 거래는 불가능 |
| Redis 왕복·분산 상태 없음 | Field 프로세스가 죽으면 진행 중인 거래가 사라진다 |
| 코드가 짧다 | **"같은 Field에 있다"는 전제를 신청 때 한 번만 확인한다**(22.4.9) |

두 번째 항목은 괜찮은 대가다. 거래는 **정산 전까지 아무것도 옮기지 않으므로**, 세션이 사라져도 아이템이나 골드는 그대로다. 협상은 잃어도 되는 상태이고 정산은 잃으면 안 되는 상태이므로 두 상태를 다른 저장소에 둔 것이다. 세 번째 항목은 실제 약점이라 22.4.9에서 다룬다.

### 22.4.3 상태 기계: 신청, 수락, 제안, 확정

세션 객체는 이렇게 생겼다.

```csharp
public sealed class TradeSession
{
    public required string TradeId { get; init; }
    public required long LeftCharacterId { get; init; }
    public required long RightCharacterId { get; init; }

    public bool Accepted { get; set; }

    /// <summary>
    /// 양쪽 확정이 끝나 DBWorker 정산이 나간 상태. 정산은 루프 밖에서 끝나므로 그 사이 들어온
    /// 확정·제안을 받아 주면 같은 거래가 두 번 정산된다. 이 동안은 어떤 명령도 받지 않는다.
    /// </summary>
    public bool Settling { get; set; }
    public long LeftItemId { get; private set; }
    public long LeftGold { get; private set; }
    public bool LeftConfirmed { get; private set; }
    public long RightItemId { get; private set; }
    public long RightGold { get; private set; }
    public bool RightConfirmed { get; private set; }

    public bool Involves(long characterId) => characterId == LeftCharacterId || characterId == RightCharacterId;
    public long PartnerOf(long characterId) => characterId == LeftCharacterId ? RightCharacterId : LeftCharacterId;
    public bool BothConfirmed => LeftConfirmed && RightConfirmed;

    public void Offer(long characterId, long itemId, long gold)
    {
        if (characterId == LeftCharacterId) { LeftItemId = itemId; LeftGold = gold; }
        else { RightItemId = itemId; RightGold = gold; }
        // 제안이 바뀌면 확정은 처음부터 다시 받는다.
        LeftConfirmed = false;
        RightConfirmed = false;
    }

    public void Confirm(long characterId)
    {
        if (characterId == LeftCharacterId) LeftConfirmed = true;
        else RightConfirmed = true;
    }
```
*`FieldServer/World/FieldContent.cs:14-51`*

- **16~18행** 세션 번호와 두 참여자. 신청한 쪽이 `Left`, 받는 쪽이 `Right`다.
- **20행 `Accepted`** 받는 쪽이 수락했는가.
- **26행 `Settling`** 22.4.4의 정산 중 표시다. 주석이 이유를 적는다. 정산은 루프 밖에서 끝나므로 그 사이 들어온 확정·제안을 받으면 **같은 거래가 두 번 정산**된다.
- **27~32행** 양쪽의 제시(아이템 한 개 + 골드)와 확정 여부. 아이템은 `CharacterItemId` 하나뿐이다.
- **38~45행 `Offer`** 제시를 바꾸면 **양쪽 확정을 모두 푼다**(43~44행). 이것이 바꿔치기를 막는 한 줄이다. 누가 바꿨든 둘 다 다시 확정해야 한다.
- **47~51행 `Confirm`** 자기 쪽 확정을 세운다.

![거래 세션의 상태 기계. 신청, 수락, 제안, 한쪽 확정, 정산 중, 종료로 가며 제안이 바뀌면 확정이 풀려 제안 단계로 돌아간다](../images/ch22-trade-states.svg)

상태 전이는 한 함수 `ApplyTradeCommand`에 모여 있다. 신청부터 본다.

```csharp
    // Field 루프에서만 호출한다. 성사시켜야 하면 그 세션을 돌려준다.
    private TradeSession? ApplyTradeCommand(string admissionId, PlayerState player, TradeCommandRequest request)
    {
        if (!_world.TryGet(admissionId, out var current) || current != player) return null;
        var characterId = player.Admission.CharacterId;
        var command = (TradeCommand)request.Command;

        if (command == TradeCommand.Request)
        {
            if (_trades.ContainsKey(characterId)) { QueueTradeError(player, EconomyResult.PartnerBusy); return null; }
            var partner = _world.Players.FirstOrDefault(other => other.Admission.NickName == request.Target);
            if (partner is null || partner == player || partner.MapId != player.MapId) { QueueTradeError(player, EconomyResult.NotFound); return null; }
            if (_trades.ContainsKey(partner.Admission.CharacterId)) { QueueTradeError(player, EconomyResult.PartnerBusy); return null; }
            var dx = partner.X - player.X;
            var dy = partner.Y - player.Y;
            if (dx * dx + dy * dy > TradeRadius * TradeRadius) { QueueTradeError(player, EconomyResult.NotFound); return null; }

            var session = new TradeSession
            {
                TradeId = Guid.NewGuid().ToString("N"),
                LeftCharacterId = characterId,
                RightCharacterId = partner.Admission.CharacterId,
            };
            _trades[characterId] = session;
            _trades[partner.Admission.CharacterId] = session;
            NotifyTrade(session, EconomyResult.None, closed: false);
            return null;
        }
```
*`FieldServer/World/FieldRuntime.cs:727-754`*

- **730행** 이 일감을 만든 `player`가 지금도 월드에 있는 바로 그 객체인지 확인한다(`current != player`면 무시). 요청이 큐에서 기다리는 사이 사람이 나갔을 수 있다.
- **736행** 내가 이미 거래 중이면 `PartnerBusy`.
- **737~738행** 닉네임으로 상대를 찾는다. 같은 맵이어야 하고 자기 자신이면 안 된다. 없으면 `NotFound`다. **존재하지 않는 사람과 멀리 있는 사람이 같은 답**이라 서버가 접속자 목록을 새게 하지 않는다.
- **739행** 상대가 이미 거래 중이어도 `PartnerBusy`.
- **740~742행** 거리 제곱이 `TradeRadius²`를 넘으면 거절. 제곱근을 피해 비교한다.
- **744~752행** 세션을 만들어 **두 캐릭터 번호 모두**에 등록한다(`_trades[A] = _trades[B] = session`). 한 사람이 동시에 두 거래를 가질 수 없는 이유다. 양쪽에 상태를 알린다.

신청 이후의 명령은 이렇다.

```csharp
        if (!_trades.TryGetValue(characterId, out var trade)) { QueueTradeError(player, EconomyResult.NotFound); return null; }
        if (trade.Settling) { QueueTradeError(player, EconomyResult.PartnerBusy); return null; }

        switch (command)
        {
            case TradeCommand.Accept:
                // 신청한 쪽이 스스로 수락할 수는 없다.
                if (characterId == trade.LeftCharacterId) { QueueTradeError(player, EconomyResult.InvalidRequest); return null; }
                trade.Accepted = true;
                break;
            case TradeCommand.Offer:
                if (!trade.Accepted) { QueueTradeError(player, EconomyResult.NotConfirmed); return null; }
                if (request.Gold < 0) { QueueTradeError(player, EconomyResult.InvalidRequest); return null; }
                trade.Offer(characterId, request.CharacterItemId, request.Gold);
                break;
            case TradeCommand.Confirm:
                if (!trade.Accepted) { QueueTradeError(player, EconomyResult.NotConfirmed); return null; }
                trade.Confirm(characterId);
                break;
            case TradeCommand.Cancel:
                _trades.Remove(trade.LeftCharacterId);
                _trades.Remove(trade.RightCharacterId);
                NotifyTrade(trade, EconomyResult.None, closed: true);
                return null;
        }

        NotifyTrade(trade, EconomyResult.None, closed: false);
        if (!trade.BothConfirmed) return null;
        trade.Settling = true;
        return trade;
    }
```
*`FieldServer/World/FieldRuntime.cs:756-786`*

- **756행** 내가 속한 세션이 없으면 `NotFound`. **세션 없이는 아무 명령도 통하지 않는다.**
- **757행** `Settling`이면 무조건 `PartnerBusy`. 정산 중에는 어떤 명령도 받지 않는다.
- **763행** 신청한 쪽이 **스스로 수락**할 수 없다. 수락은 받는 쪽의 몫이다.
- **767~769행** 제안은 수락된 뒤에만, 골드는 음수가 아니어야 한다. 골드가 실제로 충분한지는 **여기서 보지 않는다.** DB가 정산할 때 본다(22.4.5).
- **772행** 수락 전에는 확정할 수 없다.
- **775~779행** 취소는 어느 쪽이든 할 수 있다. 세션을 지우고 `Closed = true`로 알린다.
- **783~785행** 양쪽이 확정했으면 `Settling = true`로 바꾸고 세션을 돌려준다. 이것이 정산의 방아쇠다.

각 사람에게 가는 통지(`TradeStateNotice`)는 **내 쪽과 상대 쪽을 나눠** 담는다(`ViewFor`, `FieldContent.cs:66-82`). 클라이언트는 받은 값을 그대로 그리면 된다. 서버가 "내가 확정했는가", "상대가 확정했는가"를 계산해 주므로 클라이언트가 상태를 추측할 필요가 없다.

정상 경로를 순서로 그리면 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant A as 클라이언트 A
  participant F as Field (루프)
  participant B as 클라이언트 B
  participant D as DBWorker
  A->>F: Request(B 닉네임)
  F-->>A: TradeStateNotice (신청됨)
  F-->>B: TradeStateNotice (A가 신청)
  B->>F: Accept
  F-->>A: Accepted = true
  A->>F: Offer(아이템, 골드)
  F-->>B: 상대 제시 갱신, 확정 모두 해제
  A->>F: Confirm
  B->>F: Confirm
  Note over F: 양쪽 확정, Settling = true
  F->>D: TradeSettle (루프 밖)
  D-->>F: Result = 0
  F-->>A: Closed = true (골드·인벤토리 갱신)
  F-->>B: Closed = true (골드·인벤토리 갱신)
```

### 22.4.4 확정과 정산 호출

`ApplyTradeCommand`가 세션을 돌려주면 `TradeAsync`가 정산을 이어간다.

```csharp
    private async Task TradeAsync(string admissionId, PlayerState player, TradeCommandRequest request, CancellationToken token)
    {
        if (!Enum.IsDefined((TradeCommand)request.Command)) return;
        var settle = await OnLoopAsync(() => ApplyTradeCommand(admissionId, player, request), token);
        if (settle is null) return;

        // 성사는 루프 밖에서 한다. DB 왕복 동안 게임 루프를 붙잡아 둘 수 없다.
        var commandId = Guid.NewGuid().ToString("N");
        var result = await _dbWorker.TradeSettleAsync(settle.ToSettleRequest(_options.WorldId, commandId), token);
        var left = result.Result == 0 ? await _dbWorker.LoadEquipmentAsync(_options.WorldId, settle.LeftCharacterId, token) : null;
        var right = result.Result == 0 ? await _dbWorker.LoadEquipmentAsync(_options.WorldId, settle.RightCharacterId, token) : null;

        await OnLoopAsync(() =>
        {
            _trades.Remove(settle.LeftCharacterId);
            _trades.Remove(settle.RightCharacterId);
            RefreshTraded(settle.LeftCharacterId, left, settle.RightGold - settle.LeftGold);
            RefreshTraded(settle.RightCharacterId, right, settle.LeftGold - settle.RightGold);
            NotifyTrade(settle, (EconomyResult)result.Result, closed: true);
            return 0;
        }, token);
        _logger.LogInformation("Trade finished. Left={Left} Right={Right} Result={Result}",
            settle.LeftCharacterId, settle.RightCharacterId, result.Result);
    }
```
*`FieldServer/World/FieldRuntime.cs:702-725`*

- **705행** 상태 변경은 **게임 루프 일감**(`OnLoopAsync`)으로 한다. 세션을 잠금 없이 만지는 근거가 이 한 줄이다.
- **706행** 정산할 것이 없으면(`null`) 끝낸다. 신청·수락·제안·한쪽 확정은 여기서 끝난다.
- **708~712행** 정산은 **루프 밖**에서 한다. 주석 그대로 DB 왕복 동안 게임 루프를 붙잡을 수 없다. `commandId`는 **서버가 새로 만든다**(709행). 상점·퀘스트는 클라이언트가 만든 `CommandId`를 쓰지만 거래는 두 사람이 걸려 있어 어느 쪽의 ID도 쓸 수 없다. 성공했을 때만 두 사람의 인벤토리를 다시 읽는다(711~712행).
- **714~722행** 결과가 오면 다시 루프 일감으로 돌아와 세션을 지우고 두 사람의 메모리 상태를 DB와 맞추고 `Closed = true`를 알린다.

이 구조의 핵심은 **정산하는 동안 `Settling`이 문을 잠근다**는 것이다. 정산이 DB에서 도는 동안 게임 루프는 계속 돌고 사람들은 계속 패킷을 보낸다. `Settling` 없이는 정산 중에 한쪽이 `Confirm`을 다시 보내 **같은 거래를 두 번 정산**시킬 수 있다(`Offer`로 제시를 바꾸는 것은 양쪽 확정을 풀어 버리므로 두 번째 정산을 부르지 못하고, 정산 중 제시가 바뀌어 화면과 어긋나는 문제만 만든다). 757행의 한 줄이 그것을 막는다.

### 22.4.5 DBWorker의 한 트랜잭션

정산 요청에는 두 사람의 ID와 제시만 있다.

```csharp
public sealed class TradeSettleRequestData
{
    public int WorldId { get; set; }
    public string CommandId { get; set; } = string.Empty;

    public long LeftCharacterId { get; set; }
    public long LeftCharacterItemId { get; set; }
    public long LeftGold { get; set; }

    public long RightCharacterId { get; set; }
    public long RightCharacterItemId { get; set; }
    public long RightGold { get; set; }
}
```
*`SharedProtocol/EconomyDtos.cs:131-143`*

`TradeSettleAttemptAsync`가 이것을 한 트랜잭션으로 처리한다. 앞부분(검증과 영수증)부터 본다.

```csharp
    private async Task<CharacterServiceResponse<object>> TradeSettleAttemptAsync(TradeSettleRequestData request, CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.LeftCharacterId <= 0 || request.RightCharacterId <= 0
            || request.LeftCharacterId == request.RightCharacterId || request.LeftGold < 0 || request.RightGold < 0)
            return Fail<object>(EconomyResult.InvalidRequest, request.CommandId);

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<object>(connection, transaction, request.CommandId, "trade", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "trade", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.Unavailable, request.CommandId); }

            var left = await TradeSideAsync(connection, transaction, request.LeftCharacterId, request.LeftCharacterItemId, request.LeftGold, token);
            var right = await TradeSideAsync(connection, transaction, request.RightCharacterId, request.RightCharacterItemId, request.RightGold, token);
            if (left is null || right is null)
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.NotFound, request.CommandId); }
```
*`DBWorkerServer/EconomyRepository.cs:340-360`*

- **342~344행** 입구 검사: `CommandId`가 `N` 형식 GUID여야 하고, 두 캐릭터가 같으면 안 되며, 골드가 음수면 안 된다. **Field가 이미 걸렀어도 DBWorker는 다시 확인한다.** 내부 서버의 입력도 믿지 않는 습관이다(34장).
- **348행** `DatabaseWriteGate`는 DB 제공자별 쓰기 진입 제어다. SQLite처럼 쓰기가 하나뿐인 DB에서 직렬화한다.
- **350행** 쓰기 트랜잭션을 연다. Serializable이다([단일 writer와 일관성](../../docs/single-writer-and-consistency.md)).
- **351~355행** 영수증 조회와 예약이다. 같은 `CommandId`의 앞선 결과가 있으면 그것을 돌려주고 끝낸다.

본문은 이렇다.

```csharp
            var left = await TradeSideAsync(connection, transaction, request.LeftCharacterId, request.LeftCharacterItemId, request.LeftGold, token);
            var right = await TradeSideAsync(connection, transaction, request.RightCharacterId, request.RightCharacterItemId, request.RightGold, token);
            if (left is null || right is null)
            { await transaction.RollbackAsync(token); return Fail<object>(EconomyResult.NotFound, request.CommandId); }

            // 소유권을 서로 옮긴다. 아이템 행을 지우고 새로 만들지 않는 것이 중요하다 —
            // 새로 만들면 그 순간 세상에 같은 아이템이 둘이 되고, 중간에 실패하면 둘 다 남는다.
            // 교착을 피하려면 어느 요청에서든 같은 두 캐릭터를 같은 순서로 잠가야 한다.
            if (request.LeftCharacterId < request.RightCharacterId)
            {
                await ApplyTradeSideAsync(connection, transaction, request.LeftCharacterId, request.RightCharacterId,
                    request.LeftCharacterItemId, left.Value - request.LeftGold + request.RightGold, token);
                await ApplyTradeSideAsync(connection, transaction, request.RightCharacterId, request.LeftCharacterId,
                    request.RightCharacterItemId, right.Value - request.RightGold + request.LeftGold, token);
            }
            else
            {
                await ApplyTradeSideAsync(connection, transaction, request.RightCharacterId, request.LeftCharacterId,
                    request.RightCharacterItemId, right.Value - request.RightGold + request.LeftGold, token);
                await ApplyTradeSideAsync(connection, transaction, request.LeftCharacterId, request.RightCharacterId,
                    request.LeftCharacterItemId, left.Value - request.LeftGold + request.RightGold, token);
            }

            var response = Ok<object>(new(), request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            gameLog?.Enqueue(
            [
                new GameEventRecord { EventType = GameEventType.CurrencyChange, OccurredAtUnixMs = now, WorldId = options.WorldId, CharacterId = request.LeftCharacterId, IntA = request.RightGold - request.LeftGold, Detail = "trade" },
                new GameEventRecord { EventType = GameEventType.CurrencyChange, OccurredAtUnixMs = now, WorldId = options.WorldId, CharacterId = request.RightCharacterId, IntA = request.LeftGold - request.RightGold, Detail = "trade" },
            ]);
            _logger.LogInformation("Trade settled. Left={Left} Right={Right} Command={CommandId}",
                request.LeftCharacterId, request.RightCharacterId, request.CommandId);
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<object>(exception, nameof(TradeSettleAsync), request.CommandId); }
    }
```
*`DBWorkerServer/EconomyRepository.cs:357-396`*

- **357~360행** 양쪽의 제시가 **사실인지** 확인한다(`TradeSideAsync`). 하나라도 어긋나면 `NotFound`로 롤백한다. 이유를 구분하지 않고 한 가지 답을 주는 것은 상대에게 정보를 흘리지 않기 위해서다.
- **362~364행(주석)** 아이템 행을 **지우고 새로 만들지 않는다.** 새로 만들면 그 순간 같은 아이템이 둘이 되고 중간에 실패하면 둘 다 남는다. 소유자 컬럼만 바꾸면 아이템은 언제나 정확히 한 행이다.
- **365~378행** 두 캐릭터를 **`CharacterId` 오름차순**으로 갱신한다. 어느 쪽이 신청했든 같은 두 캐릭터는 같은 순서로 만진다. 이것이 교착(두 거래가 서로 상대가 가진 행을 기다림)을 피하는 장치다. 22.4.9에서 이 순서가 완전한지 다시 본다.
- **380~382행** 응답을 영수증에 저장하고 **한 번에 커밋**한다.
- **384~389행** 게임 로그는 커밋 **뒤에** 큐에 올린다. 롤백된 거래가 로그에 남으면 안 된다.
- **395행** 예외는 `FailFromDatabase`로 `Unavailable`을 돌려준다.

양쪽 제시를 확인하는 함수가 어뷰징 방어의 핵심이다.

```csharp
    private async Task<long?> TradeSideAsync(DbConnection connection, DbTransaction transaction, long characterId, long characterItemId, long gold, CancellationToken token)
    {
        var value = await ScalarAsync(connection, transaction, "SELECT Gold FROM Character WHERE CharacterId=@id AND IsDelete=0", token, ("@id", characterId));
        if (value is null) return null;
        var owned = Convert.ToInt64(value);
        if (owned < gold) return null;
        if (characterItemId <= 0) return owned;

        // 내놓은 아이템이 본인 것이고, 정상 상태이며, 장착 중이 아니고, 귀속(Tradable=0)이 아니어야 한다.
        var code = await ScalarAsync(connection, transaction, "SELECT Code FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
            ("@item", characterItemId), ("@id", characterId));
        if (code is null) return null;
        if (await ScalarAsync(connection, transaction, "SELECT Slot FROM CharacterEquipment WHERE CharacterId=@id AND CharacterItemId=@item", token,
                ("@id", characterId), ("@item", characterItemId)) is not null) return null;
        var item = await ItemAsync(Convert.ToInt32(code), token);
        return item is { Tradable: true } ? owned : null;
    }

    private async Task ApplyTradeSideAsync(DbConnection connection, DbTransaction transaction, long characterId,
        long receivingCharacterId, long characterItemId, long gold, CancellationToken token)
    {
        if (characterItemId > 0)
            await ExecuteAsync(connection, transaction, "UPDATE CharacterItem SET CharacterId=@to WHERE CharacterItemId=@item", token,
                ("@to", receivingCharacterId), ("@item", characterItemId));
        await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
            ("@gold", gold), ("@id", characterId));
    }
```
*`DBWorkerServer/EconomyRepository.cs:402-428`*

- **404~407행** 그 캐릭터가 존재하고 삭제되지 않았으며(`IsDelete=0`) **내놓은 골드 이상을 가졌는가.** 골드 검증은 여기서 DB의 값으로 한다. 클라이언트가 "골드 100을 내놓는다"고 해도 가진 것이 99면 `NotFound`다.
- **408행** 아이템을 내놓지 않았으면(`characterItemId <= 0`) 골드만 오간다.
- **411~413행** 그 아이템이 **본인 것**이고(`CharacterId=@id`) 정상 상태(`Status=0`)인가.
- **414~415행** **장착 중이 아닌가.** 장착 중인 아이템을 거래로 빼면 캐릭터가 존재하지 않는 장비를 들고 있게 된다.
- **416~417행** 마스터 데이터의 `Tradable`이 1인가. `Tradable=0`인 귀속 아이템이면 `null`이다.
- **420~428행** 교환 자체는 단 두 줄의 `UPDATE`다. 아이템은 `CharacterItem.CharacterId`를 받는 사람으로, 골드는 `Character.Gold`를 계산한 값으로 바꾼다.

골드 계산을 눈여겨보자(367~377행). `left.Value - LeftGold + RightGold`, 즉 **각자 가진 골드에서 내놓은 것을 빼고 받은 것을 더한다.** 읽은 값에서 새 값을 계산해 쓰므로 읽은 뒤 다른 곳에서 골드가 바뀌면 덮어쓴다. 이 트랜잭션이 Serializable이라 읽은 행이 끝까지 보호된다는 전제가 있고, 그 전제가 22.4.9의 약점 하나와 연결된다.

![거래 정산의 DBWorker 트랜잭션. 영수증 예약, 양쪽 읽기와 검사, 소유자 교환, 영수증 완료와 커밋 순서와 행이 어떻게 바뀌는지](../images/ch22-trade-settle.svg)

이 트랜잭션을 확인하는 DB 계약 검사가 있다. **같은 두 아이템을 반대 방향으로 동시에 거래**시키는 시나리오다.

```csharp
        var tradeA = economy.TradeSettleAsync(new TradeSettleRequestData
        {
            WorldId = 1, CommandId = Guid.NewGuid().ToString("N"), LeftCharacterId = leftId,
            LeftCharacterItemId = leftItemId, RightCharacterId = rightId, RightCharacterItemId = rightItemId,
        }, CancellationToken.None);
        var tradeB = economy.TradeSettleAsync(new TradeSettleRequestData
        {
            WorldId = 1, CommandId = Guid.NewGuid().ToString("N"), LeftCharacterId = rightId,
            LeftCharacterItemId = rightItemId, RightCharacterId = leftId, RightCharacterItemId = leftItemId,
        }, CancellationToken.None);
        var trades = await Task.WhenAll(tradeA, tradeB);
        Require(trades.Count(result => result.Result == 0) == 1
            && trades.Count(result => result.Result == (int)EconomyResult.NotFound) == 1,
            $"content contract: trade lock/order contract failed: {string.Join(',', trades.Select(result => result.Result))}");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:431-444`*

두 요청은 같은 두 아이템을 서로 반대 방향으로 옮기려 한다. 어느 쪽이 먼저 커밋하든 **하나만 성공하고 하나는 `NotFound`**여야 한다. 먼저 커밋한 쪽이 아이템 소유자를 바꾸면 늦은 쪽의 "이 아이템은 내 것인가" 검사가 실패하기 때문이다. 아이템이 둘이 되지도 사라지지도 않는다. 귀속 아이템 거절도 같은 검사에 있다(454~459행).

### 22.4.6 멱등 영수증은 정확히 무엇을 막는가

`OperationReceipt`는 `(RequestId)`에 요청 지문과 완료 응답을 저장해 **같은 요청의 재처리가 두 번째 효과를 내지 못하게** 한다. 퀘스트에서는 이것이 분명히 효과를 낸다. 클라이언트가 같은 `CommandId`로 다시 보내기 때문이다.

거래에서는 사정이 다르다. `commandId`를 **Field가 정산 직전에 새로 만들고**(`FieldRuntime.cs:709`) Field→DBWorker 호출에는 **재시도가 없다**(`DbWorkerClient.PostRequestAsync`는 한 번 보내고 실패를 `DatabaseFailure`로 바꿀 뿐이다). 그래서 영수증이 실제로 막는 것은 다음이다.

1. **DBWorker 안의 재시도.** `RetryDatabaseFailureAsync`가 일시 오류에서 같은 요청을 다시 돌릴 때(`EconomyRepository.cs:337-338`) 앞선 시도가 사실은 커밋됐다면 영수증이 이를 알아본다.
2. **같은 `commandId`가 동시에 두 번 도착하는 경우.** 두 번째는 영수증 예약이 키 중복으로 실패해 `Unavailable`이 된다.

반대로 **막지 못하는 것**도 있다. Field가 응답을 못 받은 경우(HTTP 타임아웃)다. DB는 이미 커밋했는데 Field는 `DatabaseFailure`를 본다. Field는 같은 `commandId`로 재확인할 방법이 없다. 새 `commandId`를 쓰는 새 정산 요청은 애초에 없다(세션은 닫힌다). 이 경우 DB와 Field 메모리가 어긋난다. 이것은 22.4.9의 첫 번째 약점과 같이 맞물려 있다.

| 거래 방식 | `CommandId`를 누가 만드나 | 응답 유실 시 복구 |
| --- | --- | --- |
| 상점·퀘스트·우편 | 클라이언트(버튼마다 새로) | 같은 ID로 재전송하면 영수증이 응답을 재생 |
| 거래 정산 | Field(정산마다 새로) | **복구 경로 없음**. 사용자가 인벤토리를 새로 열어 확인해야 함 |

### 22.4.7 취소, 타임아웃, 연결 끊김

거래가 정상으로 끝나지 않는 길은 네 가지다.

```mermaid
flowchart TD
  S["진행 중인 TradeSession"] --> A{"무슨 일이 생겼나"}
  A -->|"한쪽이 Cancel"| C["세션 삭제<br/>Closed 통지 (Result 0)"]
  A -->|"한쪽이 연결을 끊음"| D["세션 유지<br/>캐릭터는 월드에 남는다 (60초 유예)"]
  D -->|"유예 안에 재접속"| S
  D -->|"유예 만료 또는 정상 퇴장"| E["CancelTrade<br/>남은 쪽에 Unavailable 통지"]
  A -->|"정산 중 DB 실패"| F["세션 삭제<br/>Closed + 실패 코드"]
  A -->|"한쪽이 포털로 맵 이동"| G["세션이 남는다 (약점)<br/>남은 쪽은 Cancel을 보내야 풀림"]
  A -->|"아무도 아무것도 안 함"| H["영원히 유지 (타임아웃 없음)"]
```

**Cancel**은 22.4.3에서 봤다. **정상 퇴장과 유예 만료**는 두 곳에서 세션을 깬다.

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

- **1247~1248행** 나가는 사람이 거래 중이었으면 **그 자리에서** 깬다. 주석이 이유를 적는다. 남은 쪽이 영영 기다리지 않게 하려는 것이다. 통지는 `CancelTrade`가 `Unavailable`로 보낸다(`FieldRuntime.cs:799-805`).
- `CleanExpiredAsync`(`FieldRuntime.cs:1285-1290`)가 같은 일을 **Gateway의 갱신이 끊겨 만료된 입장**에 한다(Gateway가 죽은 경우 등). 사용자의 끊김 유예(60초)는 Gateway가 쥐고 있다가 지나면 정상 퇴장(`LeaveAsync`)으로 이어진다(11장).

**연결이 끊긴 경우**는 흥미롭다. 끊기는 것은 Gateway와 클라이언트 사이의 일이다. Field에서 캐릭터는 월드에 그대로 있으므로(11장) **세션도 그대로**다. 종단 검사가 이것을 실제로 확인한다.

```csharp
        var receiverItem = (await second.RequestEquipmentAsync()).Items.First(item => item.CharacterItemId == tradable.CharacterItemId);
        await second.SendTradeAsync(TradeCommand.Request, nickname, 0, 0);
        await first.WaitForTradeAsync(state => state.PartnerName == secondNickname);
        await first.SendTradeAsync(TradeCommand.Accept, string.Empty, 0, 0);
        await second.WaitForTradeAsync(state => state.Accepted);
        await second.SendTradeAsync(TradeCommand.Offer, string.Empty, receiverItem.CharacterItemId, 0);
        await first.WaitForTradeAsync(state => state.PartnerItemId == receiverItem.CharacterItemId);
        await second.SendTradeAsync(TradeCommand.Confirm, string.Empty, 0, 0);
        await first.WaitForTradeAsync(state => state.PartnerConfirmed);
        var secondResumeToken = second.Entry.ResumeToken;
        second.AbortConnection();
        await Task.Delay(500);
        await using var resumedSecond = await ResumeGatewayEntryAsync(gatewayHost, secondaryGatewayPort,
            secondAccountId, secondResumeToken, secondCharacterId);
        var inventoryAfterCancel = await resumedSecond.RequestEquipmentAsync();
        if (inventoryAfterCancel.Items.All(item => item.CharacterItemId != receiverItem.CharacterItemId))
            throw new InvalidOperationException("Trade disconnect moved or lost the offered item.");
        await resumedSecond.LeaveAsync();
        var cancelled = await first.WaitForTradeAsync(state => state.Closed);
        if (cancelled.Result != (short)EconomyResult.Unavailable)
            throw new InvalidOperationException($"Trade disconnect was not cancelled when the resumed player left: {cancelled.Result}.");
        await first.LeaveAsync();
```
*`tests/EndToEndChecks/Program.cs:776-797`*

- **783~784행** B가 확정하고 A가 그것을 본다. A는 아직 확정하지 않았다.
- **786행** B의 연결을 끊는다. **거래는 취소되지 않는다.** 거래 중이던 B의 아이템은 그대로다(790~792행).
- **788~793행** B가 재개 토큰으로 돌아와 인벤토리를 확인한 뒤 **정상 퇴장**하면 그제서야 거래가 `Unavailable`로 닫힌다(794~796행).

**타임아웃은 없다.** 세션을 만든 뒤 아무도 `Accept`도 `Cancel`도 하지 않아도 연결이 살아 있는 한 세션은 영원히 남는다. 직접 확인했다(22.10 실습 1, 실험 B). 신청만 걸어 두고 방치한 사람 한 명 때문에 **신청을 받은 사람은 다른 거래를 받을 수 없다**(상대가 `PartnerBusy`를 받는다). 받은 사람이 `Cancel`을 보내면 풀리지만 클라이언트가 그 버튼을 만들었는지에 달려 있다. 22.4.9에서 약점으로 정리한다.

### 22.4.8 어뷰징을 막는 층

거래에서 사람이 시도할 수 있는 일과 서버의 답을 정리한다.

| 시도 | 막는 곳 | 어떻게 |
| --- | --- | --- |
| 자기 자신과 거래 | Field `ApplyTradeCommand` 738행, DBWorker 343행 | 양쪽에서 거절 |
| 멀리 있는 사람과 거래 | Field 740~742행 | 300px 이내. **신청 때 한 번만** |
| 남의 아이템을 내놓음 | DBWorker 411~413행 | `CharacterId=@id` 조건 |
| 가진 것보다 많은 골드 | DBWorker 406~407행 | DB의 골드와 비교 |
| 음수 골드로 상대의 골드를 훔침 | Field 768행, DBWorker 343행 | 양쪽에서 `< 0` 거절 |
| 장착 중인 아이템 | DBWorker 414~415행 | `CharacterEquipment`에 있으면 거절 |
| 귀속 아이템(`Tradable=0`) | DBWorker 416~417행 | 마스터 데이터로 판정 |
| 제시를 확정 직전에 바꿈 | `TradeSession.Offer` 43~44행 | 양쪽 확정을 모두 풀어 버림 |
| 정산 중 명령을 끼워 넣음 | Field 757행 | `Settling` 동안 `PartnerBusy` |
| 같은 정산을 두 번 | 영수증 | `commandId` 중복이면 재생 |
| 신청 연타 | `SessionRateLimiter` | 행동 버킷(초당 20) |
| 레벨이 낮은 사람에게 고레벨 장비 | **막지 않는다** | 장착 시점에 `LimitLevel`을 본다(`CharacterRepository.cs:265`) |

마지막 줄에 주목하자. **거래는 받는 사람의 레벨을 보지 않는다.** 장비를 받는 것은 허용하고 **쓰는 것**을 장착 시점에 막는다. 이것은 의도적인 분리다. 저레벨 부캐에게 고레벨 장비를 넘겨 두는 것은 정상적인 플레이이고 막을 이유가 없다. 레벨 제한이라는 하나의 규칙을 "소유"가 아니라 "사용"에 건 것이다.

`Tradable`은 마스터 데이터 열이라 기획이 CSV에서 바꾼다(`item.csv`의 `Tradable`). 퀘스트 4·5번 보상(강철 무기 2504, 룬 방패 2405)은 거래 가능하고 6·7번 보스 무기는 귀속이다. 가격을 가진 아이템을 거래로 사고팔아 상점 가격을 우회하는 것은 막지 않는다. 거래가 곧 개인 간 시장이기 때문이다.

### 22.4.9 거래 코드에서 찾은 약점

코드를 읽고 가능한 곳은 직접 실행해 확인했다. **직접 실행해 확인한 것**과 **코드에서 도출한 것**을 구분해 적는다.

**약점 1. 정산이 실패해도 메모리의 골드가 오간 것처럼 바뀐다 (직접 실행으로 확인).**

`TradeAsync`의 714~722행을 다시 보자. 결과가 0이든 아니든 `RefreshTraded`를 부른다. 그 함수는 이렇다.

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

- **814행** `member.SetGold(member.Gold + goldDelta)`가 **결과를 보지 않고** 골드 차이를 더한다. 인벤토리는 성공일 때만 다시 읽지만(`equipment`가 null이면 815행이 건너뛴다) 골드 계산은 무조건이다.

정산이 실패하면 DB의 골드는 그대로인데 Field 메모리의 골드는 제시 차이만큼 바뀐다. 가짜 DBWorker가 `Unavailable`을 돌려주게 하고 같은 Field 안에서 거래를 끝까지 진행해 직접 확인했다(22.10 실습 1). 앨리스(골드 1000)가 100을 내놓고 밥(골드 500)이 0을 내놓은 거래의 정산이 실패했을 때 결과는 이렇다.

```
-> alice: Result=9 ... Closed=True
-> bob:   Result=9 ... Closed=True
정산 요청 횟수=1, 응답 Result=9
alice.Gold=900 (DB는 1000 그대로), bob.Gold=600 (DB는 500 그대로)
```

클라이언트에게는 "실패, 거래 종료"가 가는데 상태창의 골드는 변해 있다. **실제 소유물은 DB가 쥐고 있고 Field의 `Gold`는 캐시**다. 저장(`PlayerSave`)은 골드를 쓰지 않고(`FieldServer/Infrastructure/DbWorkerClient.cs:111`의 `PlayerSave` 정의) 상점·우편·퀘스트는 DB 응답의 골드로 덮어쓰므로(`SetGold(result.Data.Gold)`) **복제로 이어지지는 않는다.** 다음 상점 이용이나 재접속에서 맞춰진다. 하지만 사용자는 그 사이 틀린 골드를 보고 있고, 같은 정산이 **성공**했는데 응답이 유실된 경우(22.4.6)에는 이 버그 덕분에 우연히 맞는다. 고치는 방법은 `result.Result == 0`일 때만 골드를 더하는 것이다.

**약점 2. 받는 사람의 가방 용량을 보지 않는다 (코드에서 도출).**

상점(`EconomyRepository.cs:123`), 우편(300행), 운영 지급(`GmRepository.cs:102`), 퀘스트(`QuestRepository.cs:175`), 전투 드롭(`CombatRepository.cs:158`)은 모두 `InventoryCapacity`를 확인한다. 거래 정산(340~396행)에는 **그 검사가 없다.** `ApplyTradeSideAsync`는 `CharacterItem.CharacterId`만 바꾼다. 가방이 가득 찬 사람에게 아이템을 한쪽으로 몰아 줄 수 있고(예: 받는 사람은 아무것도 내놓지 않는 선물), 그 결과 한계(기본 64)를 넘은 상태가 영속된다. 아이템이 복제되거나 사라지지는 않으므로 경제 사고는 아니지만 **용량이라는 불변식이 한 경로에서 깨진다.** 이후 그 캐릭터는 드롭·상점 구매·퀘스트 보상을 모두 `InventoryFull`로 거절당한다.

**약점 3. 정산이 writer lease를 확인하지 않는다 (코드에서 도출).**

상점·퀘스트·우편은 `OwnerId`·`OwnerEpoch`·`LeaseExpiresAtUnixMs`를 조인해 "이 요청을 보낸 Field가 지금 writer인가"를 확인한다(퀘스트는 22.3.3에서 봤다). `TradeSettleRequestData`(22.4.5)에는 **그 필드가 아예 없다.** 정산은 두 캐릭터의 ID만 믿는다. 어떤 Field가 이미 lease를 잃었는데(긴 정지 뒤 깨어난 낡은 프로세스) 세션을 쥐고 있었다면 새 Field가 쥔 캐릭터의 인벤토리를 바꿀 수 있어 보인다(실행하지 않았다). [단일 writer와 일관성](../../docs/single-writer-and-consistency.md)이 막으려는 바로 그 상황이다. 두 캐릭터 모두의 lease를 한 트랜잭션에서 확인해야 하므로 설계가 단순하지는 않다. 내부 서버만 부를 수 있는 엔드포인트라는 신뢰 경계가 현재 방어선이다.

**약점 4. 아이템 이동이 게임 로그에 남지 않는다 (코드에서 도출).**

정산 뒤 로그는 두 개의 `CurrencyChange`뿐이다(`EconomyRepository.cs:385-389`). 아이템이 어디로 옮겨 갔는지를 나타내는 `ItemGain`/`ItemLoss`가 **없다.** 우편 수령은 `ItemGain`을 남긴다(`EconomyRepository.cs:325-328`). 사고가 났을 때 운영자는 거래로 아이템이 오간 기록을 로그에서 볼 수 없다. 운영 도구의 복구는 `item_loss` 이벤트의 ID를 받아 실행되므로(종단 검사 `tests/EndToEndChecks/Program.cs:766-768`) 거래로 잃은 아이템은 복구 근거 이벤트가 없다.

**약점 5. 타임아웃이 없다 (직접 실행으로 확인).**

가짜 시계를 3시간 앞으로 돌리고 게임 루프를 돌렸는데 신청만 걸린 세션이 남아 있었다. 제3자가 신청을 받은 사람에게 거래를 걸면 `PartnerBusy`가 돌아온다.

```
[B 신청 직후] dave, carol 에게 Closed=False 통지
[B 3시간 뒤 제3자가 carol 에게 신청]
    -> erin: Result=10 ... Closed=True       # 10 = PartnerBusy
```

**약점 6. 한쪽이 포털로 맵을 옮기면 세션이 남는다 (직접 실행으로 확인).**

맵 전이는 `CommitTransferAsync`가 `_registry.Leave`로 월드에서 빼는 것으로 끝난다.

```csharp
        var save = await OnLoopAsync(() => player.CreateSave(transfer.TargetMapId, transfer.TargetX, transfer.TargetY), token);
        var saved = await _dbWorker.SaveAsync(save, DbLane.Admission, token);
        if (saved.Result != 0 || saved.Data is null) { await OnLoopAsync(() => { player.CancelTransfer(); return 0; }, token); return false; }
        await _dbWorker.ReleaseAsync(save, token);
        await OnLoopAsync(() => { _registry.Leave(transfer.GatewayInstanceId, transfer.AdmissionId); return 0; }, token);
        return true;
```
*`FieldServer/World/FieldRuntime.cs:1110-1115`*

여기에도, 전이의 다른 단계에도 `CancelTrade` 호출이 없다(`FieldRuntime.cs`에서 `CancelTrade`는 `LeaveAsync`와 `CleanExpiredAsync` 두 곳에서만 불린다). 거래를 하다가 한쪽이 포털로 맵을 옮기면 **그 사람만 월드에서 빠지고 세션은 `_trades`에 남는다.** 같은 Field 안에서 두 사람이 거래 중이었을 때를 재현했다.

```
전이 확정 결과=True, frank 가 월드에 남아 있는가=False
[C hank 가 gina 에게 신청]
    -> hank: Result=10 ... Closed=True        # gina 는 이미 사라진 frank 와의 거래에 묶여 PartnerBusy
[C gina 가 취소]
    -> gina: Result=0 ... Closed=True         # 취소 통지는 gina 에게만 간다
[C 취소 후 다시 신청]
    -> hank/gina: Closed=False                # 이제 신청이 통한다
```

남은 사람은 `Cancel`을 보내야 풀린다. 떠난 사람이 이 Field로 돌아오면 같은 `_trades[캐릭터]` 항목 때문에 `PartnerBusy`일 것이다(코드에서 도출, 실행하지 않음). 그리고 신청 때 확인한 "같은 Field, 300px 이내"라는 전제가 이후에는 **한 번도 다시 확인되지 않는다.** 신청한 뒤 멀리 걸어가도 거래는 성사된다(코드에서 도출).

**약점 7. 교착 회피가 읽기 순서까지는 덮지 못할 수 있다 (코드에서 도출, 검증하지 못함).**

`docs/single-writer-and-consistency.md`는 "거래의 두 캐릭터는 항상 `CharacterId` 오름차순으로 잠가 역할이 뒤집혀도 교착 순서를 같게 한다"고 쓴다. 코드에서 오름차순인 것은 365~378행의 **`UPDATE` 순서**다. 그 앞의 읽기(`TradeSideAsync` 357~358행)는 `Left` 다음 `Right`라 **신청한 쪽이 먼저**이고 `FOR UPDATE`도 없다. MySQL의 Serializable에서는 일반 `SELECT`가 공유 잠금 읽기가 되므로(일반 규칙에 따른 추론이다), 서로 반대 방향의 두 거래가 같은 두 행에 공유 잠금을 쥐고 서로 쓰기 잠금을 기다리는 상황이 가능해 보인다. MySQL은 교착을 감지해 한쪽을 롤백하고 코드는 이를 `Unavailable`로 바꿔 재시도하며(`RetryDatabaseFailureAsync`) 계약 검사(22.4.5)는 "하나만 성공"을 확인한다. 즉 **안전은 유지되지만 문서의 "오름차순으로 잠근다"는 설명은 정확하지 않을 수 있다.** 이 저장소의 MySQL 계약 검사(`Invoke-ContentMySqlChecks.ps1`)를 이 절에서 실행하지는 않았다.

**약점 8. 거래에 대한 단위 테스트가 없다.**

`TradeSession`·`ApplyTradeCommand`·`TradeAsync`는 `UnitTests`에 테스트가 없다(`Trade`를 다루는 단위 테스트는 `ForwardAllowlistTests`가 `TradeStateNotice`의 포워딩 허용 목록 포함 여부를 보는 것뿐이다). 약점 1·6은 이 장을 쓰며 만든 **실험 코드로만** 드러났다. DBWorker 쪽은 계약 검사(동시 반대 거래, 귀속 거절)와 종단 검사(정상 성사, 끊김 취소)가 있다.

### 22.4.10 상용과의 거리: 거래

- **거래 로그와 감사.** 상용은 거래마다 참여자·아이템 스냅샷·시각을 영구 기록하고 사기 신고를 이 기록으로 조사한다. 이 저장소는 골드 변동 로그만 남긴다(약점 4).
- **사기 방지 UX.** 확정 전 지연(몇 초), 고가 아이템 경고, 최근 가입 계정의 거래 제한, 거래 가능 일일 한도를 둔다. 여기에는 없다.
- **교환소·우편 거래.** 직접 마주 보고 하는 거래 외에 우편 거래, 경매(22.7)가 있다. 한 번에 한 쌍만 협상하는 모델은 가장 단순한 형태다.
- **거래 중 장애 복구.** 응답이 유실된 정산(22.4.6)을 복구하는 조회 경로, 즉 `commandId`로 정산 결과를 되묻는 API가 필요하다.

---

## 22.5 파티: 여럿이 함께 있다는 약속

파티는 거래와 반대 방향으로 풀린 문제다. 거래는 "두 사람이 같은 Field에 있다"는 제약으로 상태를 메모리에 가뒀다. 파티원은 **같은 Field에 있을 필요가 없다.** 한 사람은 마을에, 한 사람은 던전에 있고, 접속한 Gateway마저 다를 수 있다. 그래서 어느 프로세스의 메모리도 파티의 주인이 될 수 없다.

### 22.5.1 상태의 주인과 키 세 개

주인은 Redis다(`PartyStore` 머리 주석, 9장). 키는 셋이다.

| 키 | 내용 | 수명 |
| --- | --- | --- |
| `party:{파티ID}` | 파티 본문(JSON: 파티장, 멤버 목록) | 24시간, 명령마다 갱신 |
| `party-of:{월드}:{캐릭터}` | **역색인**. 이 캐릭터가 어느 파티인가 | 24시간, 명령마다 갱신 |
| `party-invite:{월드}:{캐릭터}` | 초대장 | 60초, 수락할 때 `GETDEL`로 한 번만 읽고 지운다 |

본문과 역색인을 **함께** 고쳐야 한다는 점과 그 쓰기를 Lua로 묶는 이유, 그리고 읽고-고치고-쓰는 방식이 만드는 **갱신 손실**은 [9장 9.3.7절](../part3-entry/ch09-redis-ticket.md)이 코드와 실험으로 다뤘다. 그 갱신 손실은 이 책을 쓴 뒤 저장소에서 고쳐졌고, 고친 모양은 22.5.5절에 있다. 이 절은 그것을 되풀이하지 않고, 9장이 다루지 않은 **초대에서 수락, 탈퇴, 그리고 Gateway와 Field로 퍼지는 길**을 따라간다.

![파티 초대에서 명단 전파까지의 시퀀스. 파티장이 초대하면 Redis에 파티와 초대장이 만들어지고 Pub/Sub으로 알려지며, 수락하면 명단이 갱신되고 모든 파티원의 Field에 푸시된다](../images/ch22-party-sequence.svg)

### 22.5.2 초대

`PartyHandler`는 Gateway의 샤드 스레드에서 돈다. 파티 명령 여섯 가지(`Invite`·`Accept`·`Decline`·`Leave`·`Kick`·`Disband`) 중 초대부터 보자.

```csharp
    private void Invite(string sessionId, ConnectedUser user, string targetName)
    {
        // 초대 대상은 다른 Gateway 에 붙어 있을 수 있다. 그래서 이 프로세스의 세션 목록이 아니라
        // Redis 의 접속 색인에서 찾는다.
        var targetCharacterId = tokens.FindOnlineCharacter(options.WorldId, targetName);
        if (targetCharacterId == 0 || targetCharacterId == user.CharacterId)
        {
            Reply(sessionId, PartyResult.TargetOffline, parties.Find(options.WorldId, user.CharacterId));
            return;
        }

        // 초대하는 쪽에 파티가 없으면 이 자리에서 만든다. "파티 만들기"를 따로 두지 않는 이유는
        // 혼자만 있는 파티에는 아무 뜻이 없기 때문이다.
        var state = parties.Find(options.WorldId, user.CharacterId) ?? parties.Create(options.WorldId, user.CharacterId, user.NickName);
        if (state is null) { Reply(sessionId, PartyResult.Unavailable, null); return; }
        if (state.LeaderCharacterId != user.CharacterId) { Reply(sessionId, PartyResult.NotLeader, state); return; }
        if (state.Members.Count >= PartyStore.MaxMembers) { Reply(sessionId, PartyResult.Full, state); return; }
        if (parties.Find(options.WorldId, targetCharacterId) is not null) { Reply(sessionId, PartyResult.AlreadyInParty, state); return; }

        if (!parties.Invite(options.WorldId, targetCharacterId, state.PartyId)) { Reply(sessionId, PartyResult.Unavailable, state); return; }
        parties.Publish(new PartyBroadcast
        {
            Kind = "invite", WorldId = options.WorldId, PartyId = state.PartyId,
            TargetCharacterId = targetCharacterId, InviterName = user.NickName,
        });
        Reply(sessionId, PartyResult.None, state);
    }
```
*`GatewayServer/Handlers/PartyHandler.cs:54-80`*

- **58~63행** 대상을 **이 프로세스의 세션 목록이 아니라 Redis의 접속 색인**(`online-nick:{월드}:{닉네임}`)에서 찾는다. 대상은 다른 Gateway에 붙어 있을 수 있기 때문이다. 접속 표시는 입장이 활성화되는 순간 바로 건다(`FieldAdmissionProcessor.Activate`, 524행의 `MarkOnline`). 갱신 주기를 기다리면 방금 입장한 사람이 다른 Gateway에게 "접속 중 아님"으로 보여 파티 초대를 놓친다는 주석이 있다. 자기 자신이거나 접속 중이 아니면 `TargetOffline`이다.
- **65~68행** 초대하는 쪽에 파티가 없으면 **그 자리에서 만든다.** "파티 만들기"라는 명령이 따로 없다. 혼자뿐인 파티에는 뜻이 없기 때문이다.
- **69행** 초대는 파티장만 할 수 있다(`NotLeader`).
- **70행** 정원은 4명(`PartyStore.MaxMembers`)이다.
- **71행** 대상이 이미 다른 파티에 있으면 `AlreadyInParty`다.
- **73행** 초대장을 남긴다(`SET ... EX 60`). 수락은 **이 초대장이 살아 있을 때만** 통한다.
- **74~79행** 초대 사실을 Pub/Sub으로 방송하고 초대한 사람에게 답한다. 방송에는 대상 캐릭터와 초대한 사람의 이름만 실린다.

초대 방송을 받는 쪽은 `PartySubscriber`다. 모든 Gateway가 같은 방송을 받고 **자기 세션 중 대상자가 있을 때만** 클라이언트에게 내보낸다.

```csharp
    private void HandleCore(ChannelMessage message)
    {
        PartyBroadcast broadcast;
        if (!_signer.TryUnwrap(message.Message.ToString(), out var payload)) { logger.LogWarning("Party broadcast had an invalid signature and was ignored."); return; }
        try { broadcast = JsonSerializer.Deserialize<PartyBroadcast>(payload); }
        catch (JsonException exception) { logger.LogWarning(exception, "Party broadcast was not valid JSON."); return; }
        if (broadcast is null || broadcast.WorldId != options.WorldId) return;

        if (broadcast.Kind == "invite")
        {
            var sessionId = users.FindSessionByCharacter(broadcast.TargetCharacterId);
            if (sessionId is null) return;
            var invite = MemoryPackSerializer.Serialize(new PartyInviteNotice { InviterName = broadcast.InviterName });
            PacketHeader.Write(invite, PacketId.PartyInviteNotice);
            connections.Send(sessionId, invite);
            return;
        }

        // 해산은 그 순간의 명단 전원에게, 목록 변경은 새 명단 전원에게 간다.
        // 추방당한 한 명에게만 보내는 빈 목록은 TargetCharacterId 로 구분한다.
        var members = broadcast.State?.Members ?? [];
        var notice = MemoryPackSerializer.Serialize(new PartyStateNotice
        {
            Result = (short)PartyResult.None,
            LeaderCharacterId = broadcast.Kind == "disband" ? 0 : broadcast.State?.LeaderCharacterId ?? 0,
            Members = broadcast.Kind == "disband" ? [] : [.. members.Select(member => new PartyMemberEntry { CharacterId = member.CharacterId, Name = member.Name })],
        });
        PacketHeader.Write(notice, PacketId.PartyStateNotice);

        var receivers = broadcast.TargetCharacterId != 0
            ? [broadcast.TargetCharacterId]
            : members.Select(member => member.CharacterId).ToArray();
        foreach (var characterId in receivers)
        {
            var sessionId = users.FindSessionByCharacter(characterId);
            if (sessionId is not null) connections.Send(sessionId, notice);
        }
    }
```
*`GatewayServer/Handlers/PartySubscriber.cs:56-93`*

- **59행** 서명을 먼저 확인한다. `MessageSigner.TryUnwrap`이 Gateway끼리만 아는 키(`GatewayBusKey`)로 붙인 서명을 검증하고, 서명이 없거나 틀린 방송은 경고만 남기고 버린다. Redis에 쓸 수 있는 아무나 파티 방송을 위조해 남의 화면에 초대나 명단을 띄우지 못하게 하려는 것이다. 이 장을 처음 쓸 때는 이 줄이 없었다.
- **60~62행** 서명을 벗긴 본문을 JSON으로 읽는다. 읽지 못하거나 **다른 월드의 방송**이면 버린다. 한 Redis를 여러 월드가 공유해도 월드 ID로 구분한다.
- **64~72행** `invite`는 대상 캐릭터의 세션을 이 Gateway가 가졌을 때만 `PartyInviteNotice`를 보낸다. 가지지 않았으면 조용히 버린다(`sessionId is null`). **대상이 어느 Gateway에 있든 그 Gateway만 반응**하는 구조다.
- **74~83행** `state`와 `disband`는 명단을 `PartyStateNotice`로 만든다. 해산이면 파티장 0과 빈 명단을 보낸다.
- **85~92행** 받는 사람은 `TargetCharacterId`가 있으면 그 한 명, 없으면 명단 전원이다. 이 값으로 **추방당한 한 명에게만** 빈 목록을 보낼 수 있다(`PartyHandler.Kick`이 쓴다). 이 Gateway에 세션이 있는 사람에게만 보낸다.

### 22.5.3 수락과 탈퇴

수락은 초대장을 **한 번만** 읽는 것에서 시작한다.

```csharp
    private void Accept(string sessionId, ConnectedUser user)
    {
        var partyId = parties.TakeInvite(options.WorldId, user.CharacterId);
        if (partyId is null) { Reply(sessionId, PartyResult.NotFound, null); return; }
        if (parties.Find(options.WorldId, user.CharacterId) is not null) { Reply(sessionId, PartyResult.AlreadyInParty, null); return; }

        var state = parties.Join(partyId, options.WorldId, user.CharacterId, user.NickName);
        if (state is null) { Reply(sessionId, PartyResult.Unavailable, null); return; }
        Announce(state);
    }

    private void Leave(string sessionId, ConnectedUser user)
    {
        var current = parties.Find(options.WorldId, user.CharacterId);
        if (current is null) { Reply(sessionId, PartyResult.NotFound, null); return; }
        var remaining = parties.Leave(current.PartyId, options.WorldId, user.CharacterId);
        // 나간 사람에게는 빈 파티를, 남은 사람에게는 새 목록을 보낸다.
        Reply(sessionId, PartyResult.None, null);
        PushMembers(user.CharacterId, []);
        if (remaining is not null) Announce(remaining);
        else Dissolve(current);
    }
```
*`GatewayServer/Handlers/PartyHandler.cs:82-103`*

- **84행** `TakeInvite`는 `GETDEL`이다. 읽는 즉시 지우므로 같은 초대장으로 두 번 수락할 수 없고, 60초가 지나면 초대장이 사라져 낡은 초대로 남의 파티에 끼는 일도 없다. 없으면 `NotFound`다.
- **86행** 이미 다른 파티에 속했으면 거절한다. 초대장은 이미 소비됐으므로 다시 초대받아야 한다.
- **88~89행** `Join`이 Redis Lua로 본문과 역색인을 함께 고친다(읽은 원문과 현재 원문이 같을 때만 쓰고 달라졌으면 다시 읽는 방식이다. 22.5.5). 파티가 그 사이 사라졌거나 정원이 찼으면 `Unavailable`이다. **결과 코드가 "파티 없음"이 아니라 "일시 불가"**라는 점은 22.5.6에서 다시 본다.
- **90행** `Announce`가 새 명단을 파티원 전원에게 알린다(22.5.4).
- **93~103행 `Leave`** 나가는 사람에게는 빈 파티를, 남은 사람에게는 새 목록을 보낸다. 남은 사람이 없으면 `Dissolve`다.

탈퇴를 처리하는 Redis 쪽은 이렇다.

```csharp
    /// <summary>파티에서 뺀다. 남은 사람이 한 명 이하면 파티를 지운다 — 혼자 남은 파티는 파티가 아니다.</summary>
    public PartyStateData Leave(string partyId, int worldId, long characterId)
    {
        try
        {
            for (var attempt = 0; attempt < MaxWriteAttempts; attempt++)
            {
                var raw = ReadRaw(partyId);
                var state = raw is null ? null : JsonSerializer.Deserialize<PartyStateData>(raw);
                if (state is null) return null;
                state.Members.RemoveAll(member => member.CharacterId == characterId);
                var survives = state.Members.Count >= 2;
                if (survives && state.LeaderCharacterId == characterId) state.LeaderCharacterId = state.Members[0].CharacterId;

                var result = (long)redis.GetDatabase().ScriptEvaluate(LeaveScript,
                    [PartyKey(partyId), MemberKey(worldId, characterId)],
                    [survives ? JsonSerializer.Serialize(state) : string.Empty, partyId, (long)PartyLifetime.TotalSeconds, raw]);
                if (result == ConflictResult) continue;
                if (survives) { RefreshLifetime(state); return state; }
                // 마지막 한 명의 색인도 함께 걷는다. 그러지 않으면 사라진 파티를 가리키는 색인이 남는다.
                foreach (var member in state.Members) redis.GetDatabase().KeyDelete(MemberKey(worldId, member.CharacterId));
                return null;
            }
            logger.LogWarning("Party leave gave up after repeated conflicts. Party={PartyId} Character={CharacterId}", partyId, characterId);
            return null;
        }
        catch (Exception exception) when (exception is RedisException or JsonException)
        {
            logger.LogWarning(exception, "Party leave failed. Character={CharacterId}", characterId);
            return null;
        }
    }
```
*`GatewayServer/Redis/PartyStore.cs:173-204`*

- **178~181행** 최대 `MaxWriteAttempts`(5)번까지 **읽고 → 고치고 → 쓰기**를 되풀이한다. 매번 본문 **원문**(`raw`)을 읽어 둔다. 이 루프와 원문은 이 장을 처음 쓴 뒤에 들어온 것이다(22.5.5).
- **183~185행** 멤버를 빼고 남은 인원이 둘 이상이면 파티가 **유지**된다. 나간 사람이 파티장이었으면 **남은 목록의 첫 번째 사람이 새 파티장**이 된다(185행). 파티장 위임은 자동이고 가입 순서가 기준이다.
- **187~190행** `LeaveScript`는 역색인이 이 파티를 가리킬 때만, 그리고 **본문이 읽었던 원문(`ARGV[4]`)과 같을 때만** 지우고 본문을 갱신한다. 본문이 그 사이 바뀌었으면 `-2`(`ConflictResult`)를 돌려주고 `continue`로 처음부터 다시 읽는다.
- **191~194행** 남은 사람이 한 명 이하면 파티를 지운다. "혼자 남은 파티는 파티가 아니다"라는 주석 그대로다. 마지막 한 명의 역색인도 함께 걷는다. 그러지 않으면 사라진 파티를 가리키는 색인이 남는다.

직접 실행으로 이 흐름을 확인했다. 실제 Redis를 띄우고 `PartyStore`를 직접 불러 키와 명단을 찍었다(22.10 실습 2).

```
Create(11): leader=11 members=[11]
Invite(12): True  키: party-invite:1:12(ttl=60s), party-of:1:11(ttl=86400s), party:...(ttl=86400s)
TakeInvite(12) 1회차=partyId, 2회차=null
Join(12): leader=11 members=[11,12]
Join(13): leader=11 members=[11,12,13]
Join(14): leader=11 members=[11,12,13,14]
Join(15) 5번째: null
Leave(11 파티장): leader=12 members=[12,13,14]
Find(11) 나간 뒤: null
Leave(12): leader=13 members=[13,14]
Leave(13): null   남은 키: (없음)
Find(14) 해산 뒤: null
```

- 초대장은 한 번만 쓰이고(`TakeInvite` 두 번째는 null), 정원은 4명이며, 파티장이 나가면 남은 첫 번째 사람(12)이 파티장이 된다. 둘이 남은 상태에서 한 명이 나가면 파티는 해산되고 **키가 하나도 남지 않는다.**

### 22.5.4 파티 정보가 퍼지는 두 길

파티 상태가 바뀔 때 Gateway는 두 일을 한다. 하나는 클라이언트에게 알리는 것(Pub/Sub), 다른 하나는 **Field에 경험치 분배 대상을 밀어 넣는 것**이다.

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

- **147~152행 `Announce`** 먼저 `state` 방송을 올린다. 그리고 명단의 **각 파티원마다** `PushMembers`를 부른다.
- **154~161행 `PushMembers`** 그 캐릭터의 세션을 이 Gateway에서 찾아(`FindSessionByCharacter`) `PushPartyMembers`로 넘긴다. **세션이 이 Gateway에 없으면 조용히 돌아간다**(158행). 다른 Gateway에 붙은 파티원의 Field 사본은 **그 Gateway가 이 변경을 직접 처리하지 않으면 갱신되지 않는다.**

마지막 문장은 이 구조의 핵심 구멍이다. 확인해 보자. `Announce`를 부르는 것은 **명령을 받은 Gateway 하나뿐**이다. 수락이라면 수락한 사람이 붙은 Gateway다. `PushMembers`는 거기서 `users.FindSessionByCharacter`로 **이 Gateway에 붙은** 파티원만 찾는다. Pub/Sub으로 방송되는 `state` 알림은 `PartySubscriber`가 받지만, 그 코드(22.5.2)는 **클라이언트에게 알림만 보낼 뿐 Field로 명단을 밀지 않는다.** 결과적으로 파티장이 Gateway A에, 수락한 파티원이 Gateway B에 있으면 B가 처리한 `Announce`는 B에 붙은 파티원의 사본만 채우고 **A에 붙은 파티장의 Field 사본은 비어 있는 채로 남는다.** 처치 보상 요청의 명단은 **처치한 사람 자신의 사본**에서 나오므로(`ExpShareTargets(player)`), 이때 파티장이 처치하면 경험치가 나뉘지 않는다. 종단 검사는 파티원 두 명이 **서로 다른 Gateway**에 붙은 상태에서 명단이 양쪽 **클라이언트**에 도착하는 것까지만 본다(`tests/EndToEndChecks/Program.cs:654-662`). Field 사본이 갱신되는지는 검사하지 않는다. 이 단락은 코드에서 도출한 것이며 두 Gateway를 띄운 종단 실험으로 확인하지는 못했다.

Gateway는 그 HTTP 호출을 **샤드 스레드에서 동기로** 한다.

```csharp
    public bool PushPartyMembers(string sessionId, IReadOnlyList<long> memberCharacterIds)
    {
        if (!_active.TryGetValue(sessionId, out var command)) return false;
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route)) return false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.HttpBaseUrl), "internal/field/party"))
            {
                Content = JsonContent.Create(new FieldPartyRequest
                {
                    GatewayInstanceId = _gatewayInstanceId,
                    AdmissionId = command.AdmissionId,
                    MemberCharacterIds = [.. memberCharacterIds],
                }),
            };
            request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
            using var response = _http.Send(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Party member push failed. Session={SessionId}", sessionId);
            return false;
        }
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:475-500`*

- **477~478행** 입장이 활성이고 라우트가 있어야 한다.
- **481~491행** `internal/field/party`로 `FieldPartyRequest`(입장 ID와 명단)를 POST한다. 내부 키 헤더가 붙는다.
- **492행** `_http.Send(request)`는 **동기** 호출이다. 10장이 강조한 규칙, 곧 느린 일은 샤드 스레드를 붙잡지 않는다는 규칙을 파티 경로는 따르지 않는다. 파티원이 네 명이면 `Announce` 한 번이 샤드 스레드를 최대 네 번의 HTTP 왕복 동안 붙잡는다(Redis 호출도 동기이므로 `Invite`는 `FindOnlineCharacter`·`Find`·`Create`·`Invite` 순으로 Redis 왕복을 이어서 한다).
- **495~499행** 실패하면 로그 한 줄이 전부다. **재시도가 없다.**

Field는 이것을 받아 해당 입장의 `PlayerState`에 명단을 넣는다.

```csharp
    public Task<bool> SetPartyAsync(FieldPartyRequest request, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(request.AdmissionId, out var player) || player.Admission.GatewayInstanceId != request.GatewayInstanceId) return false;
            player.SetPartyMembers(request.MemberCharacterIds);
            return true;
        }, token);
```
*`FieldServer/World/FieldRuntime.cs:1217-1223`*

- **1220행** 입장 ID와 Gateway 인스턴스가 모두 맞아야 한다. 낡은 Gateway가 보낸 푸시를 거른다.
- **1221행** `PlayerState.SetPartyMembers`로 명단을 **통째로 교체**한다. 이 명단이 처치 보상 요청의 `PartyMemberIds`를 만든다(19장 19.3.13).

이 사본이 낡는 경로가 둘 더 있다. `PlayerState`는 입장(`Join`)마다 새로 만들어지고 `PartyMemberIds`의 초깃값은 빈 목록이다(`FieldServer/World/PlayerState.cs:63`). 명단을 채우는 곳은 `SetPartyAsync` 하나뿐이고(`grep`으로 확인) 그것을 부르는 곳은 `PartyHandler.PushMembers` 하나뿐이다. 그래서 **파티를 유지한 채 포털로 맵을 옮기거나 채널을 바꾸면**(새 입장이 만들어진다, 18장) 새 `PlayerState`는 빈 명단을 갖고, 다음 파티 변경이 있을 때까지 **경험치 분배가 조용히 사라진다.** 짧은 끊김 뒤 재개(11장)는 같은 `PlayerState`를 다시 묶으므로 영향이 없다. 이 단락은 코드에서 도출한 것이며 서버를 띄워 확인하지 못했다. 19장이 "파티 구성은 Gateway가 파티가 바뀔 때마다 Field로 밀어 넣는다"고 서술한 그 문장의 뒷면이다.

```mermaid
flowchart TD
  P["파티 명령<br/>(Gateway A의 샤드 스레드)"] --> R["Redis<br/>party:{id}, party-of, invite"]
  P -->|"1 방송 (state)"| B["Pub/Sub mmorpg:party"]
  B --> GA["Gateway A 구독자<br/>-> 자기 세션 클라이언트 알림"]
  B --> GB["Gateway B 구독자<br/>-> 자기 세션 클라이언트 알림"]
  P -->|"2 이 Gateway의 파티원마다<br/>동기 HTTP"| FA["Field: SetPartyMembers<br/>(경험치 분배 사본)"]
  GB -.->|"명단을 Field로 밀지 않는다"| FB["Field B의 사본<br/>(갱신 안 될 수 있음)"]
```

### 22.5.5 갱신 손실: 9장의 약점과 그 수리

9장은 `Join`이 읽고 → 고치고 → 통째로 쓰기 때문에 두 명이 동시에 수락하면 한쪽이 파티 본문에서 사라진다고 서술하고 Lua를 직접 호출해 손으로 재현했다. 이 장에서는 한 걸음 더 나아가 **C# `PartyStore.Join`을 그대로 동시에** 불러 확인했다. 파티장 한 명이 만든 파티에 세 명이 동시에 `Join`을 호출하는 것을 50번 반복했다(22.10 실습 2, 한 프로세스 안의 스레드 풀 작업이라 실제보다 경쟁이 훨씬 심하다).

**처음 쓸 때의 결과(고치기 전)**는 이랬다.

```
본문 인원 분포: 2명=50회
3명이 동시에 Join: 본문 인원이 4가 아닌 라운드 50/50, 역색인과 본문 불일치 라운드 50/50
```

50번 모두 본문에는 파티장과 한 명만 남았다. 세 명이 같은 순간에 본문을 읽고 각자 `[파티장, 자기]`를 쓰므로 마지막 쓴 사람만 남는다. 나머지 두 명은 역색인(`party-of`)은 있지만 본문에는 없었다. 그 사람은 `Find`가 파티를 돌려주므로 자기가 파티에 있다고 믿고, 파티원들의 명단에는 없으므로 파티 채팅·경험치 분배에서 빠졌다.

**저장소는 이것을 비교 후 쓰기(CAS)로 고쳤다.** `Join`과 `Leave`는 본문의 **원문**을 읽어 두고, Lua 스크립트에 그 원문을 함께 넘긴다. 스크립트는 지금 저장된 값이 넘겨받은 원문과 같을 때만 쓰고(`if raw ~= ARGV[4] then return -2 end`), 다르면 `-2`를 돌려준다. 호출자는 `-2`를 받으면 본문을 다시 읽어 그 위에 자기 변경을 더하는 일을 최대 5번(`MaxWriteAttempts`) 되풀이한다. 정원 검사(`Members.Count >= MaxMembers`)도 다시 읽은 최신 값으로 하므로 낡은 값으로 판정하지 않는다. 같은 실험을 고친 뒤 다시 돌렸다 [직접 실행].

```
본문 인원 분포: 4명=50회
3명이 동시에 Join: 본문 인원이 4가 아닌 라운드 0/50, 역색인과 본문 불일치 라운드 0/50
```

저장소의 구현 검사(`ImplementationChecks`)에도 같은 시나리오가 들어갔다(30라운드 x 3명 동시 가입). 단일 파티를 다루는 흐름 출력(`Create`, `Invite`, `Join` 1~4번째, 5번째 `null`, `Leave`)은 고치기 전과 같았다.

남은 한계도 있다. 재시도 한도를 넘기면(경합이 5번 연속으로 이어지면) `Join`은 경고를 남기고 `null`을 돌려주며, 호출자에게는 "일시 불가"로 보인다. 경합이 매우 심하면 한 명이 가입에 실패할 수 있다는 뜻이다. 그리고 이 방식은 **비교 후 쓰기**이지, 멤버 추가를 스크립트 안에서 하는 것은 아니다.

### 22.5.6 파티에서 찾은 약점

1. **[고침] 갱신 손실과 정원 판정이 스크립트 밖에 있었다.** 지금은 읽은 원문과의 비교가 스크립트 안에서 일어나므로 정원 판정도 최신 값에 대해 이루어진다. 남은 한계는 22.5.5에 적었다.
2. **파티 명단이 Field 사본으로 가는 길이 약하다**(22.5.4). 다른 Gateway의 파티원·맵 이동 뒤·재입장 뒤의 사본이 비거나 낡을 수 있다(코드에서 도출). 이로 인해 경험치 분배가 조용히 사라지는데 알림이나 로그가 없다.
3. **파티 명령이 샤드 스레드에서 동기 Redis·HTTP를 부른다.** 느린 Redis 하나가 같은 샤드의 다른 세션들(이동·전투 패킷)의 처리를 늦춘다.
4. **로그아웃·연결 끊김이 파티를 떠나게 하지 않는다.** 코드 어디에도 퇴장 경로에서 `parties.Leave`를 부르지 않는다(`parties.`를 부르는 곳은 `PartyHandler`와 `FieldAdmissionProcessor`의 인스턴스 소유 계산뿐이다). 접속하지 않은 파티원이 24시간 동안 명단에 남고, Field는 접속하지 않은 파티원을 `TryGetByCharacter`로 걸러(19장) 경험치 몫에서 제외한다. 다만 **정원은 줄지 않는다.** 4명 파티에서 한 명이 접속을 끊어도 새 사람을 초대할 수 없다. 파티장이 `Kick`해야 한다.
5. **`Decline`은 응답이 없다.** 초대를 거절해도 초대한 사람에게 알림이 없고 초대장은 60초 뒤에 사라질 뿐이다.
6. **초대 스팸을 막는 것은 행동 버킷뿐이다.** 같은 대상에게 초대를 계속 보내면 초대장만 덮어쓰고 매번 알림이 간다(초당 20회 한도).
7. **`Accept` 실패 코드가 모호하다.** 파티가 사라졌어도 정원이 찼어도 `Unavailable`이다. 원인을 알려 주지 않는다.
8. **초대로 접속 여부를 조회할 수 있다.** `TargetOffline`과 성공이 구분되므로 아무 닉네임이나 초대해 그 사람이 접속 중인지 알 수 있다. 접속 정보가 원래 공개 정보(친구 목록)라 심각하지는 않다.
9. **테스트가 거의 없다.** `PartyStore`와 `PartyHandler`의 단위 테스트는 없다. 파티 경험치 **대상 선정**(`PartyRewardTests`)과 종단 검사의 초대·수락·해산뿐이다.

### 22.5.7 상용과의 거리: 파티

- **파티 채팅·파티 UI 정보(HP 바, 위치).** 파티 채팅은 구현하지 않았고 요청을 거절한다(22.6).
- **파티 사냥 분배 규칙.** 경험치 균등 분배, 골드·아이템·퀘스트는 막타 독점이다(19장). 상용은 아이템 분배 방식(순서, 주사위, 자유)과 퀘스트 공유를 둔다.
- **매칭과 공격대.** 정원 4명, 한 월드 안, 수동 초대만이다.
- **복구.** Redis 한 대가 단일 장애점이다([프로덕션 격차](../../docs/production-gap.md)). 재시작하면 모든 파티가 사라진다. 이 저장소는 "서버 전체가 내려가면 어차피 다시 모여야 한다"는 이유로 받아들인다.

---

## 22.6 채팅: 말이 전해진다는 약속

채팅은 소유물을 건드리지 않는다. 복제될 아이템도, 사라질 골드도 없다. 그래서 설계의 무게가 "정확히 한 번"이 아니라 **"여러 Gateway에 흩어진 받는 사람에게 닿게 하는 것"과 "남용을 어디까지 막는가"**로 옮겨 간다.

### 22.6.1 범위 세 개

`ChatChannel`은 다섯 값을 정의하지만 동작하는 것은 셋이다. (이 장에서 말하는 채팅 "채널"은 이 **범위**이고, 맵을 여러 개로 나누는 Field의 채널(`ChannelId`)과는 다른 개념이다. 이름만 같다.)

| 범위 | 받는 사람 | 판정 근거 |
| --- | --- | --- |
| `All` | 같은 월드의 접속자 전원 | 월드 ID |
| `Map` | **지금 서 있는 맵이 같은 사람** | `admissions.MapOf(세션)` |
| `Whisper` | 닉네임이 대상인 사람과 **보낸 사람 본인** | 닉네임 |
| `Party`, `Guild` | (구현 없음) 요청을 거절한다 | |

![채팅 한 줄이 클라이언트 A에서 Gateway A, Redis Pub/Sub 채널을 거쳐 모든 Gateway에 방송되고 각 Gateway가 맵이 같은 세션에게만 내보내는 움직이는 그림](../images/ch22-chat-pubsub.svg)

### 22.6.2 보내는 쪽: 검사, 가림, 방송 한 번

`ChatHandler`의 머리 주석이 하는 일을 셋으로 요약한다. 검사, 금칙어 가리기, 방송이다. 누가 받는지는 모른다. 본문이다.

```csharp
    private void Handle(NetworkPacket packet)
    {
        var user = users.Find(packet.SessionId);
        if (user is null) return;

        var request = MemoryPackSerializer.Deserialize<ChatRequest>(packet.Data);
        if (request is null || !Enum.IsDefined((ChatChannel)request.Channel)) return;
        var message = Sanitize(request.Message);
        if (message.Length == 0 || message.Length > MaxMessageLength) return;

        var channel = (ChatChannel)request.Channel;
        // 파티·길드 채팅은 소속을 알아야 대상을 정할 수 있다. 그 소속은 파티·길드 기능이 들여온다.
        if (channel is ChatChannel.Party or ChatChannel.Guild)
        {
            Deny(packet.SessionId, "지금은 쓸 수 없는 채팅 범위다.");
            return;
        }

        if (channel == ChatChannel.Whisper && string.IsNullOrWhiteSpace(request.Target))
        {
            Deny(packet.SessionId, "귓속말 대상이 없다.");
            return;
        }

        var broadcast = new ChatBroadcast
        {
            Channel = request.Channel,
            WorldId = options.WorldId,
            MapId = admissions.MapOf(packet.SessionId),
            SenderCharacterId = user.CharacterId,
            SenderName = user.NickName,
            TargetName = request.Target,
            Message = Mask(message),
        };

        try
        {
            redis.GetSubscriber().Publish(RedisChannel.Literal(ChatBusChannel.Name), _signer.Wrap(JsonSerializer.Serialize(broadcast)));
        }
        catch (Exception exception)
        {
            // Redis가 죽으면 채팅만 멈춘다. 전투와 이동은 이 경로를 지나지 않는다.
            logger.LogWarning(exception, "Chat publish failed. Character={CharacterId}", user.CharacterId);
            Deny(packet.SessionId, "채팅을 보낼 수 없다.");
        }
    }
```
*`GatewayServer/Handlers/ChatHandler.cs:37-82`*

- **39~40행** 로그인한 세션이 아니면 아무 말 없이 버린다.
- **43행** 범위 값이 정의돼 있는지 본다. 모르는 값이면 버린다.
- **44~45행** 제어 문자를 제거하고(`Sanitize`) 길이가 0이거나 200자를 넘으면 **버린다.** 상수 주석은 이유를 적는다. "자르지 않는다. 자르면 보낸 사람이 잘린 줄 모른다." 그런데 **버릴 때도 보낸 사람에게는 아무 알림이 없다.** 줄을 보냈는데 아무도 못 받는 일이 소리 없이 일어난다.
- **49~53행** 파티와 길드는 거절한다. 이때만 **시스템 메시지로 이유를 되돌려 준다**(`Deny`).
- **55~59행** 귓속말에 대상이 없으면 거절한다.
- **61~70행** 방송 객체를 만든다. 두 가지가 중요하다. **보낸 사람의 이름(`SenderName`)과 번호는 클라이언트가 보낸 값이 아니라 서버가 아는 `user`의 값**이다. 클라이언트는 남의 이름으로 말할 수 없다. 그리고 맵은 **보낸 순간의 맵**(`MapOf`)을 실어 보낸다. 메시지는 **금칙어를 가린 뒤**(`Mask`) 실린다.
- **72~81행** Redis에 `PUBLISH`한다. 이때 방송 본문에 `_signer.Wrap(...)`으로 서명을 붙인다(74행). 받는 쪽 `ChatSubscriber`가 같은 키로 검증한다. 이 부분은 이 장을 처음 쓴 뒤에 들어왔다. 실패하면 "채팅을 보낼 수 없다"를 돌려준다. 주석이 지적하듯 Redis가 죽어도 **채팅만 멈추고** 이동·전투는 이 길을 지나지 않는다.

한 줄이 방송까지 가는 사다리를 그림으로 놓으면 다음과 같다. 어느 칸에서 실패하느냐에 따라 **보낸 사람이 알림을 받는지**가 갈린다.

```mermaid
flowchart TD
  A["ChatRequest"] --> B{"로그인한 세션인가"}
  B -- 아니오 --> X0["조용히 버림"]
  B -- 예 --> C{"범위 값이 정의돼 있나"}
  C -- 아니오 --> X0
  C -- 예 --> D{"제어 문자를 지운 뒤<br/>1~200자인가"}
  D -- 아니오 --> X0
  D -- 예 --> E{"파티·길드 범위인가"}
  E -- 예 --> X1["시스템 메시지로 거절"]
  E -- 아니오 --> F{"귓속말인데<br/>대상이 비었나"}
  F -- 예 --> X1
  F -- 아니오 --> G["금칙어를 별표로 가림"]
  G --> H["Redis PUBLISH"]
  H -- 실패 --> X1
  H -- 성공 --> OK["각 Gateway가 받는 쪽에서 판정"]
```

`Sanitize`와 `Mask`는 이렇다.

```csharp
    /// <summary>제어 문자를 걷어낸다. 줄바꿈 하나로 클라이언트 UI를 밀어 올리는 것을 막는다.</summary>
    private static string Sanitize(string message)
        => string.IsNullOrEmpty(message) ? string.Empty : new string([.. message.Where(character => !char.IsControl(character))]).Trim();

    /// <summary>
    /// 금칙어를 같은 길이의 *로 바꾼다. 거절하지 않고 가리는 이유는, 거절하면 보낸 사람이
    /// 어떤 단어가 걸렸는지 알아내려고 계속 시도하기 때문이다.
    /// </summary>
    private string Mask(string message)
    {
        foreach (var word in options.BannedWords)
        {
            if (string.IsNullOrWhiteSpace(word)) continue;
            var index = message.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            while (index >= 0)
            {
                message = message.Remove(index, word.Length).Insert(index, new string('*', word.Length));
                index = message.IndexOf(word, index + word.Length, StringComparison.OrdinalIgnoreCase);
            }
        }

        return message;
    }
```
*`GatewayServer/Handlers/ChatHandler.cs:84-106`*

- **86행** 제어 문자(`char.IsControl`)를 모두 지우고 앞뒤 공백을 자른다. 줄바꿈 한 개로 클라이언트 UI를 밀어 올리는 것을 막는다.
- **88~91행(주석)** 금칙어는 **거절하지 않고 가린다.** 거절하면 보낸 사람이 어떤 단어가 걸렸는지 알아내려고 계속 시도하기 때문이다.
- **94~103행** 금칙어를 하나씩 찾아 같은 길이의 `*`로 바꾼다. 대소문자를 구분하지 않는다(`OrdinalIgnoreCase`).

### 22.6.3 방송과 받는 쪽

모든 Gateway는 시작할 때 같은 채널(`mmorpg:chat`)을 구독한다. 방송이 오면 **자기 연결을 하나씩 훑어 받을 사람을 고른다.**

```csharp
    private void HandleCore(ChannelMessage message)
    {
        ChatBroadcast broadcast;
        if (!_signer.TryUnwrap(message.Message.ToString(), out var payload)) { logger.LogWarning("Chat broadcast had an invalid signature and was ignored."); return; }
        try { broadcast = JsonSerializer.Deserialize<ChatBroadcast>(payload); }
        catch (JsonException exception) { logger.LogWarning(exception, "Chat broadcast was not valid JSON."); return; }
        if (broadcast is null || broadcast.WorldId != options.WorldId) return;

        var data = MemoryPackSerializer.Serialize(new ChatMessage
        {
            Channel = broadcast.Channel,
            SenderName = broadcast.SenderName,
            Message = broadcast.Message,
        });
        PacketHeader.Write(data, PacketId.ChatMessage);

        foreach (var (sessionId, _) in connections.Snapshot())
        {
            var user = users.Find(sessionId);
            if (user is null || !Receives(broadcast, sessionId, user)) continue;
            connections.Send(sessionId, data);
        }
    }

    private bool Receives(ChatBroadcast broadcast, string sessionId, ConnectedUser user) => (ChatChannel)broadcast.Channel switch
    {
        ChatChannel.All => true,
        // 맵은 지금 서 있는 맵으로 본다. 입장 때 정한 맵을 쓰면 포탈로 옮긴 사람이 옛 맵의 대화를 계속 듣는다.
        ChatChannel.Map => admissions.MapOf(sessionId) == broadcast.MapId,
        // 귓속말은 받는 사람과 보낸 사람 둘 다에게 간다. 보낸 쪽에도 보여야 대화가 이어진다.
        ChatChannel.Whisper => string.Equals(user.NickName, broadcast.TargetName, StringComparison.Ordinal)
            || user.CharacterId == broadcast.SenderCharacterId,
        _ => false,
    };
```
*`GatewayServer/Handlers/ChatSubscriber.cs:58-91`*

- **61~64행** 서명을 확인하고(`TryUnwrap`, 61행. 틀리면 경고만 남기고 버린다) JSON을 읽고 **다른 월드의 방송은 버린다.**
- **66~72행** 클라이언트로 보낼 `ChatMessage`를 **한 번만** 만든다. 받는 사람이 아무리 많아도 직렬화는 한 번이다.
- **74~79행** `connections.Snapshot()`의 모든 연결을 훑어 **로그인한 세션**(`users.Find`)에게 `Receives`가 참일 때만 보낸다.
- **82~91행 `Receives`** 범위별 규칙이다. 전체는 모두, **맵은 지금 서 있는 맵으로 판단한다**(주석: 입장 때 맵을 쓰면 포탈로 옮긴 사람이 옛 맵의 대화를 계속 듣는다). 귓속말은 닉네임이 대상이거나 **보낸 사람 본인**이다. 보낸 쪽에도 보여야 대화가 이어지기 때문이다.

이 구조의 핵심은 **판정을 받는 쪽이 한다**는 것이다. 보내는 Gateway는 "누가 어디에 붙어 있는가"를 모르고, 각 Gateway는 자기 세션에 대해서만 안다. 그래서 방송은 그대로 흘리고 거르기만 각자 한다. 파티의 `PartySubscriber`와 같은 구조이며, 22.5.4의 구멍(Field 사본을 밀지 않음)은 이 구조에서 "받는 쪽이 클라이언트 알림만 한다"는 점에서 비롯된다.

종단 검사는 **서로 다른 Gateway에 붙은 두 사람**으로 이것을 확인한다.

```csharp
    // ---- 채팅: 다른 Gateway 에 붙은 사람에게 닿아야 한다 ----
    var allText = $"hello-{secondSuffix}";
    await first.SendChatAsync(ChatChannel.All, string.Empty, allText);
    var heardAll = await second.WaitForChatAsync(message => message.Message == allText);
    if (heardAll.SenderName != nickname) throw new InvalidOperationException("Chat sender name was not preserved across gateways.");

    var whisperText = $"psst-{secondSuffix}";
    await second.SendChatAsync(ChatChannel.Whisper, nickname, whisperText);
    await first.WaitForChatAsync(message => message.Message == whisperText && message.Channel == (byte)ChatChannel.Whisper);
```
*`tests/EndToEndChecks/Program.cs:643-651`*

- **644~647행** 전체 채팅이 다른 Gateway의 사람에게 닿고 `SenderName`이 보존되는지 본다.
- **649~651행** 반대로 귓속말이 원래 보낸 쪽 Gateway에 닿는지 본다.

### 22.6.4 속도 제한, 금칙어, 스팸: 실제로 어디까지 막는가

세 층이 있다. 각각이 **실제로 하는 일**을 정직하게 적는다.

**1. 속도 제한(`SessionRateLimiter`).** 세션마다 채팅 버킷(초당 2)이 따로 있다. 22.2.3에서 본 대로다.

```csharp
    // 채팅은 따로 센다. 조회와 같은 버킷에 두면 화면 한 번 열 때 채팅이 막히고,
    // 반대로 채팅에 맞춰 조회 한도를 올리면 목록 조회가 남용 통로가 된다.
    public int ChatRatePerSecond { get; set; } = 2;

    /// <summary>채팅에서 가릴 낱말. 기획 자료라 설정으로 뺀다 — 바꾸려고 재배포하지 않기 위해서다.</summary>
    public List<string> BannedWords { get; set; } = [];
```
*`GatewayServer/GatewayOptions.cs:97-102`*

버킷은 최대 2개까지 모아 두므로(`_tokens`의 상한이 `rate`) 순간 2줄은 통과하고 꾸준히 초당 2줄을 넘기면 넘친 줄은 **조용히 버려진다.** 한 세션이 끊기려면 한 창(60초) 안에 **넘친 횟수가 200**에 닿아야 한다(`RateLimitViolationsBeforeClose`). 실제로 이 한도가 무엇을 막는지 계산해 보자(코드에서 도출한 값이다).

| 보내는 속도 | 통과 | 넘침(버려짐) | 연결 종료 |
| --- | --- | --- | --- |
| 초당 2줄 이하 | 전부 | 0 | 없음 |
| 초당 3줄 | 약 2줄/초 | 약 1줄/초 (60초에 약 60) | **없음**(창 안에 200 미만) |
| 초당 10줄 | 약 2줄/초 | 약 8줄/초 | 약 25초 뒤 종료 |

중요한 결론이 둘이다. **초당 2줄은 영원히 통과한다.** 한 세션이 1분에 120줄의 광고를 올려도 한도 안이다. 그리고 한도를 넘긴 줄이 **버려진다는 사실을 보낸 사람이 모른다**(`Allow`가 `false`만 돌려준다). 한도는 "서버를 지키는" 장치지 "채팅 환경을 지키는" 장치가 아니다. 세션 단위라 **계정을 여러 개 만들면 곱해진다.** 계정 생성은 IP 단위 제한이 있지만([7장](../part3-entry/ch07-login-account.md), [보안](../../docs/security.md)) 이 둘은 서로 모른다.

**2. 금칙어(`Mask`).** 목록은 `GatewayOptions.BannedWords`고 **기본값은 빈 목록이다.** 어떤 `appsettings`에도 값이 들어 있지 않다(`grep`으로 확인, 환경변수로 줄 수는 있다). 즉 이 저장소를 그대로 띄우면 **금칙어 가림은 아무것도 하지 않는다.** 기획 자료를 설정으로 빼 둔 설계가 의도지만, 기본 배포에서는 꺼져 있다. 켜 보면(22.10 실습 2) 동작은 이렇다.

```
BannedWords=[]     "buy SPAM now" → "buy SPAM now"
BannedWords=[spam] "buy SPAM now" → "buy **** now"
BannedWords=[spam] "spam spam"    → "**** ****"
BannedWords=[spam] "s p a m"      → "s p a m"
BannedWords=[spam] "sp4m"         → "sp4m"
Sanitize("a\nb\u0007c  ")         → "abc"
```

대소문자는 잡지만 **공백을 끼우거나 숫자·기호로 바꾼 우회**(`s p a m`, `sp4m`)는 그대로 통과한다. 단순 부분 문자열 일치이기 때문이다. 상용 금칙어 필터는 자모 분해·정규화·치환 사전·초성 매칭을 쓴다. 여기서는 목적이 "구조를 보여 주는 것"이라 단순 일치로 두었다.

**3. 그 밖의 장치는 없다.** 코드 어디에도 다음이 없다.

- **뮤트·차단·신고.** 받는 쪽이 특정 사람의 말을 끄는 기능, 운영자의 채팅 금지(제재)가 없다.
- **채팅 로그.** `ChatHandler`는 게임 로그를 쓰지 않는다(생성자에 `GameLogWriter`/클라이언트가 없다). 사고가 났을 때 누가 무엇을 말했는지 남지 않는다.
- **도배 탐지.** 같은 문장 반복, 짧은 시간 동일 내용 탐지가 없다.

**방송은 저장하지 않는다.** Redis Pub/Sub의 성질을 직접 확인했다(22.10 실습 2).

```
구독자 0명에게 Publish → 수신자 수 = 0
구독자 1명에게 Publish → 수신자 수 = 1
받은 메시지 = [hello]
구독 해제 뒤 Publish → 수신자 수 = 0
```

구독자가 없을 때 보낸 메시지는 `PUBLISH`가 수신자 수 0을 돌려주고 **사라진다.** 채팅이 접속자에게만 의미가 있으므로 이것이 맞는 선택이다([Redis 패턴](../../docs/redis-patterns.md)이 같은 설명을 한다). 우편처럼 받는 사람이 없어도 남아야 하는 것은 DB 행으로 저장한다(22.7).

### 22.6.5 채팅에서 찾은 약점

1. **금칙어가 기본으로 꺼져 있고 쉽게 우회된다**(위에서 직접 실행).
2. **초당 2줄 스팸이 영구히 통과하고 버려진 줄을 보낸 사람이 모른다.**
3. **채팅 로그·뮤트·신고·제재가 없다.** 상용의 가장 큰 거리다.
4. **`Map` 범위가 필드 채널을 구분하지 않는다.** 판정은 `MapOf`(맵 번호) 하나라 같은 맵의 **다른 채널**에 있는 사람도 듣는다. 코드의 구조상 이렇게 되며(`Receives`의 `Map` 줄) 채널이 보통 사람을 나누는 단위(31장)라면 의도와 다를 수 있다. 이 장에서 두 채널로 나눠 직접 확인하지는 않았다.
5. **방송이 모든 Gateway의 모든 연결을 훑는다.** 한 줄마다 Gateway 수 × 연결 수만큼 `Receives`를 부른다. 접속자가 늘면 채팅 한 줄의 비용이 선형으로 커진다. 맵·귓속말처럼 대상이 좁은 범위도 같다. 상용은 범위별 구독 채널이나 맵별 색인으로 줄인다.
6. **귓속말이 Redis에 평문 JSON으로 흐른다.** Redis 접근 권한이 있으면 모든 귓속말을 볼 수 있다. 귓속말은 방송에 실리므로 **다른 Gateway가 받는 사람이 아닌 줄 알면서도 메시지 전체를 받는다.** 거르기만 한다.
7. **귓속말 대상이 없을 때 알림이 없다.** 닉네임이 틀리거나 접속하지 않았어도 보낸 사람에게는 자기 귓속말만 돌아온다(`Receives`의 `|| user.CharacterId == broadcast.SenderCharacterId`). 받는 사람이 없다는 사실을 알 길이 없다.
8. **`ChatBroadcast.GroupId`는 어디에서도 쓰이지 않는다.** `ChatHandler.cs:48`의 주석 "그 소속은 파티·길드 기능이 들여온다"는 낡았다. 파티와 길드 기능이 모두 생겼지만 그 채팅은 여전히 거절한다.
9. **맵 채팅의 `MapId`가 0일 수 있다.** 보내는 순간 입장이 활성이 아니면 `MapOf`가 0이고(`FieldAdmissionProcessor.cs:469`) 그 값이 방송에 실린다. 같은 상태의 세션만 받지만 의도한 동작은 아니다(코드에서 도출).
10. **채팅에 대한 단위 테스트가 없다.** 종단 검사가 전체·귓속말을 한 번씩 확인할 뿐이다. 맵 범위, 금칙어, 길이 제한을 확인하는 테스트는 없다.

### 22.6.6 상용과의 거리: 채팅

- **신고·제재·로그**(위). 상용은 채팅 기록을 일정 기간 보관하고 신고 접수·자동 탐지·채팅 금지를 연결한다.
- **범위의 풍부함**: 파티·길드·친구·확성기·시스템 공지. 이 저장소는 전체·맵·귓속말이다.
- **전달 보장.** 오프라인 귓속말이나 길드 공지를 쌓아 두는 곳이 없다(Pub/Sub은 at-most-once).
- **외국어·비속어 처리, 링크·광고 차단**, 번역.

---

## 22.7 길드·우편·경매: 어디까지 있고 어디부터 없는가

이 장이 다룬 네 기능 옆에 "사회 기능"이 둘 더 있고 하나는 없다.

**길드와 친구.** 소유 상태(골드·인벤토리)를 건드리지 않으므로 Gateway가 DBWorker에 **바로** 묻는다(`SocialHandler`, 22.2.3). 친구는 50명, 길드원은 30명이 상한이다(`SocialRepository.cs:26, 29`). 길드는 만들기·가입·탈퇴·추방·목록이 전부다. 가입은 이렇게 한다.

```csharp
    private async Task<SocialResult> GuildJoinAsync(DbConnection connection, SocialCommandRequestData request, CancellationToken token)
    {
        if (await ScalarAsync(connection, null, "SELECT GuildId FROM GuildMember WHERE CharacterId=@id", token, ("@id", request.CharacterId)) is not null)
            return SocialResult.AlreadyExists;
        var guild = await ScalarAsync(connection, null, "SELECT GuildId FROM Guild WHERE Name=@name", token, ("@name", request.Target));
        if (guild is null) return SocialResult.NotFound;
        var guildId = Convert.ToInt64(guild);

        // 인원을 세고 넣는 것을 한 트랜잭션으로 묶는다. 따로 하면 동시에 가입한 사람들이 같은 수를 보고 모두 들어와 상한을 넘는다.
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        if (Convert.ToInt32(await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM GuildMember WHERE GuildId=@guild", token, ("@guild", guildId))) >= MaxGuildMembers)
        {
            await transaction.RollbackAsync(token);
            return SocialResult.Full;
        }
        await ExecuteAsync(connection, transaction, "INSERT INTO GuildMember (CharacterId,GuildId,MemberRank,JoinedAtUnixMs) VALUES (@id,@guild,0,@now)", token,
            ("@id", request.CharacterId), ("@guild", guildId), ("@now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        await transaction.CommitAsync(token);
        return SocialResult.None;
    }
```
*`DBWorkerServer/SocialRepository.cs:137-156`*

- **139~142행** 이미 길드에 있으면 거절, 길드 이름이 없으면 `NotFound`다.
- **145~151행** 주석이 이유를 적는다. **인원을 세고 넣는 것을 한 트랜잭션으로 묶는다.** 따로 하면 동시에 가입한 사람들이 같은 수를 보고 모두 들어와 상한을 넘는다.

이 코드는 **22.5.5의 파티 갱신 손실과 같은 종류의 문제를 DB 트랜잭션으로 올바르게 푼 예**다. 길드 가입은 "세고 넣는" 것을 한 트랜잭션에 넣어 정원 초과를 막았다. 파티 가입은 같은 문제를 Redis에서 읽고-고치고-쓰기로 풀어 막지 못했다. 같은 저장소 안에서 두 해법이 모두 있다는 것은 **Redis Lua 안에서 하든 DB 트랜잭션 안에서 하든 "읽기와 쓰기를 한 덩어리로"가 원칙**이라는 증거다(28장).

길드의 한계도 분명하다. **가입에 초대나 승인이 없다.** 길드 이름만 알면 누구나 들어간다. 길드 채팅·길드 창고·길드 퀘스트·직책별 권한(`MemberRank`는 있으나 길드장만 특별하다)이 없다. 길드장이 나가면 가입이 가장 오래된 사람이 길드장이 된다(`SocialRepository.cs:178`).

**우편.** 수령(`MailClaimRequest`)은 영수증으로 멱등이고 가방 용량도 검사한다. 그런데 **발송은 내부 엔드포인트(`/internal/mail/send`)와 운영 도구뿐**이다. 코드에서 우편을 보내는 곳은 테스트와 운영 쪽이고 플레이어가 서로 우편을 보내는 기능은 없다. 우편은 받는 사람이 오프라인이어도 남아야 하므로 Pub/Sub이 아니라 **DB 행**(`Mail`)이다. 이 선택이 [Redis 패턴](../../docs/redis-patterns.md)의 "우편처럼 오프라인에도 반드시 남아야 하는 것은 DB 행으로 저장한다"에 그대로 적혀 있다.

**경매(거래소).** **없다.** 경매는 거래의 일반화다. 직접 마주 보는 거래가 "두 사람, 동시에 온라인, 가까이"를 요구했다면 경매는 "판매자와 구매자가 서로 다른 시각에 오프라인일 수도 있다"를 요구한다. 그러려면 다음이 필요하다.

| 필요한 것 | 직접 거래에서 받아 쓸 수 있는 것 | 새로 필요한 것 |
| --- | --- | --- |
| 아이템을 올려 두는 동안의 보관 | `CharacterItem.CharacterId` 소유 이전 | **보관 상태**(`Status`), 시스템 소유 행 |
| 구매 시 두 사람의 상태 변경 | 한 트랜잭션 정산, 영수증, 정렬된 갱신 | 구매자가 오프라인인 판매자에게 대금 전달(우편) |
| 시세와 검색 | | 가격 인덱스, 만료, 수수료, 도배 방지 |
| 사기·시세 조작 방지 | 귀속·장착 검사 | 거래 로그, 이상 탐지 |
| 샤드를 넘는 거래 | | 월드 간 거래는 사가(saga) 설계가 필요하다([프로덕션 격차](../../docs/production-gap.md)가 이 한계를 명시한다) |

거래 정산의 한 트랜잭션은 **같은 월드의 같은 DB 안에서만** 성립한다. [프로덕션 격차](../../docs/production-gap.md) 문서가 지적하듯, 거래와 파티 보상은 두 캐릭터의 상태를 한 트랜잭션에서 바꾸기 때문에 월드 샤드를 나누는 순간 가장 먼저 깨지는 기능이다.

---

## 22.8 코드와 문서가 어긋난 곳

이 장의 코드를 읽으며 `docs/`의 서술과 맞지 않았던 곳이다.

- **`docs/single-writer-and-consistency.md`**: "거래의 두 캐릭터는 항상 `CharacterId` 오름차순으로 잠가 역할이 뒤집혀도 교착 순서를 같게 한다." 코드에서 오름차순인 것은 `UPDATE`의 순서(`EconomyRepository.cs:365-378`)뿐이고 앞선 읽기(357~358행)는 신청한 쪽이 먼저다(22.4.9 약점 7).
- **`docs/architecture.md:132`**: `mmorpg:chat`을 "전체·귓속말 전달"로 적는다. 코드는 **맵 범위**도 같은 채널로 전달한다(`ChatSubscriber.cs:86`). [패킷 규약](../../docs/network-protocol.md)(172행)은 "전체/맵/귓속말"로 맞게 적었다. 문서끼리 어긋난다.
- **`docs/security.md`**: 거래와 채팅 어뷰징을 다루는 절이 없다. 채팅 한도는 [패킷 규약 7절](../../docs/network-protocol.md)에만, 거래의 검증은 코드 주석에만 있다. 이 장이 그 공백을 메우려 22.4.8과 22.6.4에 표로 정리했다.
- **`docs/redis-patterns.md`**: "게임 세션 키는 split-brain을 피해야 하므로" 등 파티를 Redis에 두는 근거는 맞다. 다만 **Field로 가는 사본**(22.5.4)의 갱신 경로는 어느 문서에도 없다.
- **`SharedProtocol/EconomyDtos.cs:152`의 `TradeSessionData`**: 저장소에서 쓰이는 곳이 없다(실제 세션은 `FieldServer/World/FieldContent.cs`의 `TradeSession`). 주석의 "맵을 넘는 거래는 할 수 없다"는 신청 때만 지켜진다(22.4.9 약점 6).
- **`ChatHandler.cs:48`** 주석의 "그 소속은 파티·길드 기능이 들여온다"와 `ChatBroadcast.GroupId`는 파티·길드가 생긴 지금 낡았다(22.6.5).
- **`docs/content-expansion.md`**: "수락·구매·판매·완료는 `OperationReceipt`로 멱등"은 맞지만 **거래(`TradeSettle`)는 Field가 `commandId`를 만들어 재확인 경로가 없다**는 차이를 쓰지 않았다(22.4.6).
- **`docs/operations-runbook.md:590`**: "Pub/Sub 구독이 끊기면 채팅·파티·공지가 함께 죽는다 → Gateway 재기동". 코드는 시작할 때 한 번 구독하고(`StartAsync`) 재구독 로직이 없다. 라이브러리의 자동 재구독에 기대는지는 확인하지 않았다.

---

## 22.9 이 장에서 찾은 약점 (우선순위 순)

**직접 실행으로 확인한 것**

1. **거래 정산이 실패해도 Field 메모리의 골드가 제시 차이만큼 바뀐다**(`FieldRuntime.cs:814`). 복제로 이어지지는 않으나 사용자가 틀린 골드를 본다.
2. **거래 세션에 타임아웃이 없다.** 신청만 걸어도 상대가 영구히 `PartnerBusy`다(받은 쪽이 `Cancel`하면 풀린다).
3. **한쪽이 포털로 맵을 옮기면 세션이 `_trades`에 남는다.** 남은 쪽은 `Cancel`을 보내야 한다.
4. **[고침] 파티 `Join`의 갱신 손실.** 처음 쓸 때 세 명이 동시에 수락하면 50번 모두 한 명만 남았다. 지금은 같은 실험에서 50번 모두 4명이 남는다(22.5.5).
5. **금칙어 기본값이 빈 목록**이다. 켜도 공백·치환 우회가 통과한다.

**코드에서 도출한 것 (실행하지 못함)**

6. **파티 명단이 Field로 가는 길이 약하다.** 수락을 처리한 Gateway에 붙은 파티원만 갱신되고, 맵 이동·재입장 뒤 `PlayerState`는 빈 명단으로 시작한다. 경험치 분배가 조용히 사라진다. 가장 우선순위가 높은 약점이다.
7. **거래 정산이 writer lease, 받는 사람의 가방 용량을 확인하지 않고, 아이템 이동을 게임 로그에 남기지 않는다.**
8. **신청 후 거리를 다시 확인하지 않는다.**
9. **파티·채팅 명령이 샤드 스레드에서 동기 Redis·HTTP 호출을 한다.**
10. **연결을 끊거나 로그아웃해도 파티를 나가지 않는다.** 정원 4명을 24시간 점유할 수 있다.
11. **채팅 로그·뮤트·신고·제재가 없고**, 초당 2줄 스팸이 영구히 통과하며, 버려진 줄을 보낸 사람이 모른다.
12. **퀘스트 진행도는 처치 직후 알려 주지 않고**, 막타 독점이며, 보상 요청이 실패하면 진행도도 사라진다.
13. **길드 가입에 승인이 없다.**
14. **거래·파티·채팅·Field 쪽 퀘스트 처리에 단위 테스트가 없다.** DB 쪽은 계약 검사가 있다.

---

## 22.10 직접 해 보기

각 실습에 **[직접 실행]**(이 장을 쓰며 실제로 돌려 본 것), **[도출]**(코드에서 계산한 기대값), **[실행하지 않음]**(명령만 적는다)을 표시했다. 포트는 **6390~6399** 가운데 아무거나 쓴다고 약속하자. 다른 세션이 쓰는 6379를 피하기 위해서다.

### 실습 1. 거래의 정산이 실패했을 때 골드가 어긋나는 것을 본다 [직접 실행]

게임 루프를 직접 돌리고 DBWorker를 흉내 낸 가짜 HTTP 핸들러를 끼운다. `UnitTests` 프로젝트가 쓰는 방식 그대로다. 실험 코드는 git이 무시하는 `.local-data/` 아래 임시 폴더에 만들어 실행하고 지웠으므로 **저장소에는 포함되어 있지 않다.** 아래가 전체다. 프로젝트 파일은 어셈블리 이름을 `UnitTests`로 한다. `FieldServer`가 `InternalsVisibleTo`로 이 이름에 `internal`을 열어 두었기 때문이다.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>UnitTests</AssemblyName>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Extensions.TimeProvider.Testing" />
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <ProjectReference Include="..\..\SharedProtocol\SharedProtocol.csproj" />
    <ProjectReference Include="..\..\SharedWorld\SharedWorld.csproj" />
    <ProjectReference Include="..\..\FieldServer\FieldServer.csproj" />
  </ItemGroup>
</Project>
```

*실험용 프로젝트 파일. 저장소에 포함되어 있지 않다. 저장소 루트의 `Directory.Packages.props`가 패키지 버전을 정하므로 저장소 안(`.local-data/` 같은 무시되는 폴더)에 둔다.*

```csharp
using System.Net;
using System.Net.Http.Json;
using FieldServer;
using FieldServer.Infrastructure;
using FieldServer.World;
using MemoryPack;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;

// 가짜 DBWorker: 거래 정산 결과를 조절한다.
var handler = new Handler();
var time = new FakeTimeProvider();
var options = new FieldOptions
{
    WorldId = 1, ChannelId = 1, MapId = 1, ServedMapIds = [1], SpawnX = 1312, SpawnY = 896,
    MaxCharacters = 32, LeaseSeconds = 20, CleanupIntervalSeconds = 1, SaveIntervalSeconds = 5,
    DbWorkerUrl = "http://worker.test/", DbWorkerInternalKey = "test-key",
};
var stats = Stats();
var npcs = new NpcTypeCatalog(); npcs.Load([], []);
var world = new FieldWorld(stats, npcs, time, options);
var registry = new AdmissionRegistry(options, time, world);
var client = new DbWorkerClient(new HttpClient(handler) { BaseAddress = new Uri(options.DbWorkerUrl) }, options);
var processor = new DbOperationProcessor(client, options, NullLogger<DbOperationProcessor>.Instance);
var runtime = new FieldRuntime(registry, world, new AoiPublisher(world, options), new SkillCatalog(), stats, npcs, processor, options, time, NullLogger<FieldRuntime>.Instance);
await processor.StartAsync(CancellationToken.None);
var stop = false;
var ticker = Task.Run(() => { while (!stop) { runtime.RunTick(time.GetTimestamp()); Thread.Sleep(5); } });

PlayerState Add(long id, string nick, long gold)
{
    var join = new FieldJoinRequest { GatewayInstanceId = "gateway", AdmissionId = nick, SessionId = nick, AccountId = id, CharacterId = id, NickName = nick, WorldId = 1, ChannelId = 1, MapId = 1 };
    handler.Golds[id] = gold;
    var r = runtime.JoinAsync(join, CancellationToken.None).GetAwaiter().GetResult();
    if (r.Result != 0) throw new Exception("join failed " + r.Result);
    world.TryGet(nick, out var p); return p;
}

async Task Send<T>(PlayerState who, PacketId id, T packet) where T : PacketBase
{
    var data = MemoryPackSerializer.Serialize(packet);
    PacketHeader.Write(data, id);
    var t = runtime.QueueClientPacketAsync("gateway", who.Admission.SessionId, who.Admission.AdmissionId, who.RouteEpoch, data, CancellationToken.None);
    await Pump(t);
}
async Task Pump(Task t) { await t.WaitAsync(TimeSpan.FromSeconds(10)); }
async Task Settle(int ticks = 40) { await Task.Delay(ticks * 5 + 200); }
Task Trade(PlayerState who, TradeCommand c, string target = "", long item = 0, long gold = 0)
    => Send(who, PacketId.TradeCommandRequest, new TradeCommandRequest { Command = (byte)c, Target = target, CharacterItemId = item, Gold = gold });

async Task<List<(string To, TradeStateNotice N)>> Drain()
{
    var o = await runtime.TakeOutboundAsync("gateway", CancellationToken.None);
    var list = new List<(string, TradeStateNotice)>();
    foreach (var p in o.Packets)
    {
        var span = p.Buffer.AsSpan(0, p.Length).ToArray();
        if (PacketHeader.ReadId(span) == (ushort)PacketId.TradeStateNotice)
            list.Add((p.AdmissionId, MemoryPackSerializer.Deserialize<TradeStateNotice>(span)!));
    }
    return list;
}
void Show(string title, List<(string To, TradeStateNotice N)> l)
{
    Console.WriteLine($"  [{title}]");
    foreach (var (to, n) in l) Console.WriteLine($"    -> {to}: Result={n.Result} Accepted={n.Accepted} My(g={n.MyGold},ok={n.MyConfirmed}) Partner(g={n.PartnerGold},ok={n.PartnerConfirmed}) Closed={n.Closed}");
}

Console.WriteLine("== 실험 A: 정산 실패 시 메모리 골드 ==");
var alice = Add(1, "alice", 1000);
var bob = Add(2, "bob", 500);
handler.SettleResult = 9; // EconomyResult.Unavailable
await Trade(alice, TradeCommand.Request, "bob");
await Trade(bob, TradeCommand.Accept);
await Trade(alice, TradeCommand.Offer, gold: 100);
await Trade(bob, TradeCommand.Confirm);
await Trade(alice, TradeCommand.Confirm);
await Settle();
Show("A 알림", await Drain());
Console.WriteLine($"  정산 요청 횟수={handler.SettleCalls}, 응답 Result={handler.SettleResult}");
Console.WriteLine($"  alice.Gold={alice.Gold} (DB는 1000 그대로), bob.Gold={bob.Gold} (DB는 500 그대로)");

Console.WriteLine("== 실험 B: 제한 시간 없음 ==");
var carol = Add(3, "carol", 0);
var dave = Add(4, "dave", 0);
await Trade(dave, TradeCommand.Request, "carol");    // dave 가 신청만 하고 방치
Show("B 신청 직후", await Drain());
time.Advance(TimeSpan.FromHours(3));
await Settle(10);
var erin = Add(5, "erin", 0);
await Trade(erin, TradeCommand.Request, "carol");
Show("B 3시간 뒤 제3자가 carol 에게 신청", await Drain());

Console.WriteLine("== 실험 C: 포털 전이로 한쪽이 빠진 뒤 ==");
var frank = Add(6, "frank", 0);
var gina = Add(7, "gina", 0);
await Trade(frank, TradeCommand.Request, "gina");
await Trade(gina, TradeCommand.Accept);
await Drain();
frank.BeginTransfer();
var commit = new FieldTransferCommitRequest
{
    TransferId = Guid.NewGuid().ToString("N"), GatewayInstanceId = "gateway", SessionId = "frank", AdmissionId = "frank",
    RouteEpoch = frank.RouteEpoch, TargetMapId = 1, TargetX = 1312, TargetY = 896, AccountId = 6, CharacterId = 6, NickName = "frank", WorldId = 1, ChannelId = 1,
};
var commitTask = runtime.CommitTransferAsync(commit, CancellationToken.None);
await Pump(commitTask);
Console.WriteLine($"  전이 확정 결과={await commitTask}, frank 가 월드에 남아 있는가={world.TryGet("frank", out _)}");
var hank = Add(8, "hank", 0);
await Trade(hank, TradeCommand.Request, "gina");
Show("C hank 가 gina 에게 신청", await Drain());
await Trade(gina, TradeCommand.Cancel);
Show("C gina 가 취소", await Drain());
await Trade(hank, TradeCommand.Request, "gina");
Show("C 취소 후 다시 신청", await Drain());


Console.WriteLine("== 실험 D: 확정한 뒤 제안이 바뀌면 ==");
var ivan = Add(9, "ivan", 300);
var jane = Add(10, "jane", 300);
await Trade(ivan, TradeCommand.Request, "jane");
await Trade(jane, TradeCommand.Accept);
await Trade(ivan, TradeCommand.Offer, gold: 10);
await Trade(jane, TradeCommand.Confirm);
await Drain();
await Trade(ivan, TradeCommand.Offer, gold: 250);   // jane 이 확정한 뒤 몰래 바꾼다
Show("D jane 이 확정한 뒤 ivan 이 제안을 바꿈", await Drain());

stop = true; await ticker;
await processor.StopAsync(CancellationToken.None);

static StatCatalog Stats()
{
    var c = new StatCatalog();
    c.Load([new ClassStatData { ClassCode = (byte)CharacterClassCode.Warrior, Level = 3, MaxHp = 140, Attack = 16, Defence = 9, MoveSpeed = 240f, AttackRange = 80f, AttackCooldownMs = 600 }],
        [new LevelExpData { Level = 3, NeedExp = 0 }]);
    return c;
}

sealed class Handler : HttpMessageHandler
{
    public Dictionary<long, long> Golds { get; } = new();
    public int SettleResult { get; set; }
    public int SettleCalls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("trade/settle")) { SettleCalls++; return Task.FromResult(R(new CharacterServiceResponse<object> { Result = SettleResult })); }
        if (path.EndsWith("/acquire"))
        {
            var req = request.Content!.ReadFromJsonAsync<RuntimeAcquireRequest>().GetAwaiter().GetResult()!;
            return Task.FromResult(R(new CharacterServiceResponse<RuntimeData> { Data = new RuntimeData { OwnerEpoch = 1, StateVersion = 1, MapId = 1, PositionX = 1312f + req.CharacterId * 20, PositionY = 896f, Level = 3, Hp = 100, Gold = Golds[req.CharacterId], LearnedSkillIds = [1] } }));
        }
        if (path.EndsWith("/save")) return Task.FromResult(R(new CharacterServiceResponse<RuntimeData> { Data = new RuntimeData { OwnerEpoch = 1, StateVersion = 2, MapId = 1 } }));
        if (path.EndsWith("/release")) return Task.FromResult(R(new CharacterServiceResponse<object> { Data = new object() }));
        return Task.FromResult(R(new CharacterServiceResponse<object> { Result = 2 }, HttpStatusCode.NotFound));
    }
    static HttpResponseMessage R<T>(CharacterServiceResponse<T> b, HttpStatusCode s = HttpStatusCode.OK) => new(s) { Content = JsonContent.Create(b) };
}
```
*실험용 코드 전체. 저장소에 포함되어 있지 않다.*

실행하면 실험 A~D가 차례로 돈다. 다음은 **실제로 찍힌 출력의 핵심**이다.

```
== 실험 A: 정산 실패 시 메모리 골드 ==
    -> alice: Result=9 Accepted=True My(g=100,ok=True) Partner(g=0,ok=True) Closed=True
    -> bob: Result=9 Accepted=True My(g=0,ok=True) Partner(g=100,ok=True) Closed=True
  정산 요청 횟수=1, 응답 Result=9
  alice.Gold=900 (DB는 1000 그대로), bob.Gold=600 (DB는 500 그대로)
== 실험 B: 제한 시간 없음 ==
    -> erin: Result=10 Accepted=False My(g=0,ok=False) Partner(g=0,ok=False) Closed=True
== 실험 C: 포털 전이로 한쪽이 빠진 뒤 ==
  전이 확정 결과=True, frank 가 월드에 남아 있는가=False
    -> hank: Result=10 Accepted=False ... Closed=True
    -> gina: Result=0 Accepted=True ... Closed=True       (gina 가 취소)
    -> hank: Result=0 Accepted=False ... Closed=False     (취소 뒤 다시 신청)
== 실험 D: 확정한 뒤 제안이 바뀌면 ==
    -> ivan: Result=0 Accepted=True My(g=250,ok=False) Partner(g=0,ok=False) Closed=False
    -> jane: Result=0 Accepted=True My(g=0,ok=False) Partner(g=250,ok=False) Closed=False
```

- **실험 A** 정산 `Result=9`(`Unavailable`)로 거래가 닫혔는데 `alice.Gold`가 900, `bob.Gold`가 600이다. 22.4.9 약점 1이다. `FieldRuntime.cs:814`의 `member.Gold + goldDelta`에 `result.Result == 0` 조건을 붙이면 사라진다.
- **실험 B** 가짜 시계를 3시간 앞당긴 뒤에도 신청만 걸린 세션이 남아 제3자(erin)가 `Result=10`(`PartnerBusy`)을 받았다. 약점 5다.
- **실험 C** 전이를 확정한 frank는 월드에서 사라졌지만 gina의 세션은 남아 hank의 신청이 `PartnerBusy`다. gina가 직접 `Cancel`하면 풀린다. 약점 6이다.
- **실험 D** ivan이 jane의 확정 **뒤에** 제안을 바꾸자 양쪽 `ok`가 모두 `False`로 돌아갔다. 바꿔치기 방어(22.4.1)가 의도대로 동작한다.

### 실습 2. 파티 흐름과 동시 가입을 Redis로 확인한다 [직접 실행]

WSL 안의 Redis를 6392번 포트로 띄운다(포트는 6390~6399 중 임의로 정했다).

```bash
wsl -d Ubuntu-24.04 -- redis-server --port 6392 --save "" --appendonly no --bind 127.0.0.1 --daemonize yes
```

실험 코드는 `GatewayServer`를 참조하는 콘솔 프로젝트에서 `PartyStore`를 직접 만들어 부른다. `PartyStore`의 생성자는 `IConnectionMultiplexer`, `GatewayOptions`(서명 키 `GatewayBusKey`를 읽는다), 로거를 받는다. 핵심 호출은 다음과 같다.

```csharp
var redis = await ConnectionMultiplexer.ConnectAsync("127.0.0.1:6392,allowAdmin=true");
var parties = new PartyStore(redis, new GatewayOptions { GatewayBusKey = "probe-key" }, NullLogger<PartyStore>.Instance);
var p = parties.Create(1, 11, "A");                 // 파티장 11
parties.Invite(1, 12, p!.PartyId);                  // 초대장 SET 60초
parties.TakeInvite(1, 12);                          // GETDEL — 두 번째는 null
parties.Join(p.PartyId, 1, 12, "B");                // 본문과 역색인
// 동시 수락: 파티를 만든 뒤 세 명이 같은 순간에 Join
await Task.WhenAll(Enumerable.Range(22, 3).Select(id => Task.Run(() => parties.Join(p2.PartyId, 1, id, "m" + id))));
```

*실험용 코드의 발췌. 저장소에 포함되어 있지 않다.*

출력은 22.5.3과 22.5.5에 실었다. 실험을 마치면 자기가 띄운 Redis를 종료한다. 이 실험에서는 `redis-cli -p 6392 shutdown nosave`였다. 같은 프로젝트에서 Pub/Sub의 수신자 수(22.6.4)와 `ChatHandler.Mask`/`Sanitize`(리플렉션으로 호출, 22.6.4)도 확인했다.

### 실습 3. DB 계약 검사로 거래·퀘스트의 DB 쪽을 본다 [직접 실행]

```powershell
dotnet run --project tests/ImplementationChecks -- --provider Sqlite --database-only
```

이 검사는 실제 SQLite에 마이그레이션을 적용하고 상점·퀘스트·거래의 계약을 확인한다. 출력의 끝에서 거래와 확장 계약이 통과한 것을 볼 수 있다(약 15초).

```
info: DBWorkerServer.EconomyRepository[0]
      Trade settled. Left=9 Right=10 Command=...
Expansion: real CSV import, starter isolation, prices/stock, shop replay, boss quest replay/full bag/binding/lease checks passed.
DB03 all except Redis contract checks passed for Sqlite.
```

`DatabaseContractVerification.cs`의 동시 반대 거래(22.4.5), 귀속 거절, `ContentExpansionContracts.cs`의 퀘스트 수락 재생·충돌·낡은 소유자 거절·가방 가득 참 롤백·1회 보상이 이 한 줄에 들어 있다.

같은 검사는 `--provider MySql`, `--provider PostgreSql`로도 돈다. 이 장의 퀘스트 완료는 레벨업 판정을 위해 `LevelExp` 표(`SELECT Level,NeedExp FROM LevelExp`)를 읽는다(`QuestRepository.LevelCurveAsync`). `QuestRepository`는 SQL의 표·칸 이름을 방언에 맞게 따옴표로 감싸는데, 감쌀 이름의 목록(`SqlIdentifiers`)에 `LevelExp`와 `NeedExp`가 빠져 있었다. PostgreSQL은 따옴표 없는 식별자를 소문자로 접으므로 이 두 이름이 빠지면 퀘스트 완료가 PostgreSQL에서만 실패한다. 저장소가 두 이름을 목록에 추가해 고쳤고, 수정 기록에 따르면 SQLite·MySQL·PostgreSQL 세 곳의 DB 계약 검사가 통과한다. 이 장의 직접 실행은 SQLite만 다뤘고 PostgreSQL 쪽은 다시 돌리지 않았다. 새 표를 읽는 쿼리를 추가할 때 이 목록을 함께 고쳐야 한다는 점은 여전히 사람이 기억해야 하는 규칙이다.

### 실습 4. 관련 단위 테스트를 돌린다 [직접 실행]

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~PartyReward|FullyQualifiedName~SessionRateLimiter|FullyQualifiedName~ForwardAllowlist"
```

결과는 **5건 통과**였다(파티 경험치 대상 선정, 유입 제한 세 건, 포워딩 허용 목록). 유입 제한 세 건 중 하나는 Gateway의 이동 한도가 Field의 입력 한도를 넘지 않는지 보는 시험으로, 이 장을 처음 쓴 뒤에 생겼다(14장). 처음 쓸 때는 4건이었다. 이 장이 다룬 거래·파티 상태·채팅·퀘스트 처리에는 단위 테스트가 없다는 것도 이 목록이 보여 준다(22.9 약점 14).

### 실습 5. 퀘스트 1번을 손으로 계산한다 [도출]

레벨 1, 경험치 0인 캐릭터가 슬라임 퀘스트(1번)를 수락하고 슬라임 5마리를 잡는다. `npc_type.csv`의 슬라임은 경험치 25·골드 3이고 `level_exp.csv`의 레벨 1 필요 경험치는 100이다.

- 처치 4번째: 경험치 100, `exp >= need`이므로 레벨 2, 경험치 0. 같은 보상 트랜잭션이 `Progress`를 4로 올린다.
- 처치 5번째: 경험치 25, `Progress`가 5가 되어 같은 트랜잭션에서 `Status`가 1이 된다. **레벨이 올랐는지와 퀘스트 완료는 서로 무관하다.**
- 수령: 퀘스트 보상 경험치 60이 더해져 25 + 60 = 85(레벨 2의 필요 경험치 240 미만이라 레벨 유지), 골드는 처치 5회의 15 + 퀘스트 30으로 45가 늘고 재료 3001(슬라임 젤리) 1개가 가방에 들어온다.
- **수락 전에** 슬라임을 잡았다면 그 처치는 진행도에 들어가지 않는다(`WHERE Status=0`이 0행을 바꾼다).

### 실습 6. 종단 검사로 전체 흐름을 본다 [실행하지 않음]

```powershell
# 이 검사만 쓰는 별도 Redis를 먼저 띄운다.
./tools/local/Invoke-ContentOnlineChecks.ps1 -RedisEndpoint 127.0.0.1:6393 -Scenario Full
./tools/local/Invoke-ContentOnlineChecks.ps1 -RedisEndpoint 127.0.0.1:6393 -Scenario Boss
```

`Full`이 채팅(전체·귓속말), 파티(초대·수락·해산), 친구·길드, 퀘스트(목록·수락·슬라임 처치·수령), 상점, 거래 성사, 거래 중 끊김의 취소를 확인한다(`tests/EndToEndChecks/Program.cs:643-797`). `Boss`는 골렘·오우거 퀘스트의 전 과정을 확인한다(`BossPlaythrough.cs`). **이 장에서는 실행하지 않았다.** 이 스크립트는 `25xxx`대의 고정 포트로 여러 서버를 함께 띄우는데, 같은 저장소에서 다른 작업이 서버를 띄우고 있을 수 있기 때문이다. 기대 결과는 두 시나리오가 `... checks and server drain passed.`로 끝나는 것이다(코드에서 도출).

### 도전 과제

1. `RefreshTraded`(`FieldRuntime.cs:810-822`)를 고쳐 정산이 성공일 때만 골드를 바꾸게 하고, 실습 1의 실험 A를 단위 테스트로 만들어 보자. 이 테스트를 지우면 어떤 실제 버그를 놓치는가? 정산 실패 후 골드 표시가 틀어지는 버그다.
2. 거래 세션에 **유휴 제한 시간**을 넣어 보자. 세션이 마지막 명령을 받은 시각을 기록하고 틱에서 오래된 세션을 닫는다. 가짜 시계로 테스트하자(`FakeTimeProvider`가 이미 있다).
3. 정산 요청에 `OwnerId`·`OwnerEpoch`를 실어 두 캐릭터의 lease를 같은 트랜잭션에서 확인해 보자. 어떤 순서로 잠가야 교착하지 않는가?
4. 저장소의 `PartyStore.Join`은 "읽은 원문과 같을 때만 쓰고 달라졌으면 다시 읽는" 비교 후 쓰기(CAS)로 고쳐졌다. 실습 2의 동시 수락 실험이 `4명`으로 나오는지 본 뒤, 같은 문제를 멤버 추가 자체를 Lua 안에서 하는 방식으로 풀면 어떻게 다른지 비교해 보자. 재시도 한도(5번)를 넘기는 경합은 어떻게 되는가?
5. 파티 변경을 모든 Gateway가 받아 **자기 세션의 Field로 명단을 밀도록** `PartySubscriber`를 바꿔 보자. 두 Gateway를 띄운 종단 검사에서 어떻게 확인하겠는가?
6. 채팅에 **뮤트 목록**을 넣어 보자. 받는 쪽 Gateway가 판정하므로 `Receives`에서 걸러야 한다. 뮤트 목록은 어디에 저장해야 하는가?

---

## 22.11 정리와 다음 장 연결

- **퀘스트는 진행도를 처치 보상 트랜잭션에 얹었다.** 왕복이 늘지 않고 보상과 진행도가 한 번에 커밋된다. 대가는 보상이 사라지면 진행도도 사라진다는 것이고, 수령은 조건부 `UPDATE`가 문지기다.
- **거래는 협상(Field 메모리)과 정산(DB 한 트랜잭션)을 나눴다.** 2단계 확인과 "제안이 바뀌면 확정 해제"가 먹튀·바꿔치기를 막고, 소유자 컬럼만 바꾸는 정산이 복제와 소실을 구조적으로 막는다.
- **거래의 약점은 협상 쪽에 몰려 있다.** 타임아웃·전이·거리 재확인이 없고 정산 실패 뒤 골드 표시가 어긋난다. 정산의 DB 쪽도 lease·용량·로그가 빠져 있다.
- **파티는 Redis가 주인이고 Field에는 사본이 있다.** 사본으로 가는 길이 가장 약하다. 갱신 손실은 길드 가입이 DB 트랜잭션으로 푼 문제와 같은 종류였고, 파티는 비교 후 쓰기(CAS)와 재시도로 고쳤다.
- **채팅은 Pub/Sub 방송이고 판정은 받는 쪽이 한다.** 구조는 단순하고 튼튼하지만 금칙어·스팸·로그·제재는 상용과 멀다.
- **약점을 숨기지 않는다.** 직접 실행한 다섯 가지와 코드에서 도출한 아홉 가지를 22.9에 정리했다.

이 장의 모든 기능이 공통으로 쓴 기법이 둘 있다. **영수증(멱등)**과 **writer lease 확인**이다. 다음 **23장 기획 데이터 파이프라인**은 이 장의 `quest.csv`와 `item.csv`의 `Tradable`처럼 기획이 바꾸는 CSV가 어떻게 검증되고 DB에 반영되는지를 다룬다. 이 장의 약점 가운데 "데이터 한 줄이 규칙을 깨는" 경우, 곧 퀘스트의 `TargetCount`나 보상 아이템 코드가 잘못되었을 때 무엇이 막아 주는가가 그 장의 질문이다. 6부(27~28장)는 이 장이 반복해서 만난 lease·epoch와 영수증·트랜잭션을 원리부터 정리한다.

**함께 읽을 문서**: [콘텐츠 규칙](../../docs/content-expansion.md), [Redis 패턴](../../docs/redis-patterns.md), [단일 writer와 일관성](../../docs/single-writer-and-consistency.md), [보안](../../docs/security.md), [패킷 규약](../../docs/network-protocol.md), [프로덕션 격차](../../docs/production-gap.md), [겪은 실패와 교훈](../../docs/lessons-learned.md).

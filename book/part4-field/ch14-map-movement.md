# 14장 맵·이동·충돌

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 캐릭터가 월드에 서 있는 순간에서 시작해, **키 하나를 누르면 서버가 캐릭터의 위치를 어떻게 바꾸는지**를 끝까지 따라간다. 땅이 어떤 자료로 적혀 있고, 그 땅 위의 한 점이 서 있을 수 있는지를 어떻게 판정하며, 클라이언트가 보낸 "오른쪽으로 간다"는 한 줄이 열 곳의 검사를 지나 12픽셀의 이동이 되는 과정이다. 12장이 **언제** 월드를 바꾸는지를, 13장이 **무엇을** 바꾸는지를 다뤘다면 이 장은 **어떻게** 바꾸는지, 그리고 **믿을 수 없는 입력을 받고도 월드가 망가지지 않는 이유**를 다룬다.

**먼저 알고 오면 좋은 것**: 서버가 시간을 쥐고 50ms마다 월드를 한 걸음 갱신한다는 것([12장](ch12-tick-loop.md)), `PlayerState`가 위치와 입력 상태를 든다는 것([13장](ch13-player-world-model.md)), 입장 후 Gateway가 클라이언트 패킷을 Field로 전달한다는 것([10장](../part3-entry/ch10-gateway-field-entry.md)). 클라이언트가 이 입력으로 자기 화면을 미리 움직이는 이야기는 [15장](ch15-client-prediction.md)이 맡으므로 여기서는 **서버 쪽 식**까지만 본다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 맵 JSON 한 장이 `MapDefinition`이 되는 과정과, `Blocked` 격자 하나로 "여기 설 수 있는가"가 한 번의 배열 읽기로 정해지는 이유.
2. `MoveInput` 패킷에 좌표가 없는데도 캐릭터가 걸어 다니는 이유, 그리고 그 패킷이 Gateway와 Field에서 거치는 검사 열 가지.
3. 왜 X와 Y를 따로 판정하는지, 벽 앞에서 왜 미끄러지는지, 도착점만 검사하는 충돌이 어디서 깨지는지(터널링).
4. 이동 입력을 위조하려는 시도가 각각 어디에서 막히고, 이 저장소가 막지 못하거나 거칠게 막는 곳은 어디인지.

---

## 14.1 이 장에서 풀 문제

캐릭터가 걷는다는 일은 단순해 보이지만 서버 입장에서는 답해야 할 질문이 줄줄이 달려 있다.

- **땅은 무엇으로 적는가?** 물, 벽, 나무, 집이 있는 6,400 x 4,096픽셀짜리 마을을 어떤 파일에 어떤 형식으로 두는가. 기획자가 한 칸을 고쳤을 때 프로그래머가 코드를 고쳐야 하는가.
- **"여기 설 수 있는가"를 얼마나 싸게 답하는가?** 이 질문은 틱마다 모든 플레이어와 NPC에 대해 던져진다. 지형과 오브젝트를 매번 따져 보면 곧 병목이 된다.
- **클라이언트는 무엇을 말해도 되는가?** 좌표를 보내게 하면 구현은 쉽지만 벽 너머로 순간 이동하는 클라이언트를 막을 수 없다. 그렇다고 아무것도 안 보내면 걸을 수 없다.
- **얼마나 자주 보내게 하고, 넘치면 어떻게 하는가?** 입력 패킷은 가장 많이 오가는 패킷이다. 상한이 없으면 한 세션이 Field 게임 루프를 채울 수 있다.
- **한 걸음이 벽에 걸리면 어떻게 하는가?** 멈출 것인가, 미끄러질 것인가, 밀려날 것인가. 비스듬히 부딪힐 때는?
- **한 걸음이 너무 크면 어떻게 되는가?** 도착점만 검사하는 충돌은 걸음이 벽보다 크면 벽을 통과한다.
- **입력이 거짓이거나 오래된 것이면 어떻게 하는가?** 순서가 뒤바뀐 패킷, 범위를 벗어난 방향, 다른 사람의 세션으로 위조한 패킷.

> **앞 장 요약 (12~13장)**: Field는 50ms마다 `FieldRuntime.RunTick`을 돌린다. 한 틱은 커맨드 큐를 비우고(`_commands`), `FieldWorld.Tick`으로 월드를 한 걸음 갱신하고, 두 틱에 한 번 시야를 만든다. 월드를 만지는 스레드는 게임 루프 하나뿐이다(12장). `PlayerState`는 위치(`X`, `Y`), 마지막으로 받은 입력 순번과 방향, 이동 차단 여부를 든다(13장). 이 장은 그 `FieldWorld.Tick` 안의 **이동 몇 줄**과, 거기까지 입력이 오는 길, 그리고 그 몇 줄이 의존하는 **맵 자료**를 풀어 쓴다.

이 장의 중심 질문은 하나다. **"클라이언트가 말하는 것은 방향뿐인데, 서버는 어떻게 위치를 정하고, 그 위치가 왜 믿을 만한가?"** 답은 세 문장으로 줄일 수 있다. *땅은 서버와 클라이언트가 같은 파일을 읽는다. 걸음 크기는 서버의 속도표가 정한다. 걸음은 늘 칸보다 작아서 한 점만 검사해도 된다.* 나머지 절은 이 세 문장이 코드에서 어디에 있는지 보이고, 어디가 느슨한지 적는다.

---

## 14.2 큰 그림

### 14.2.1 입력 한 건의 여정

키를 누른 순간부터 월드의 위치가 바뀌기까지 입력 한 건은 네 곳의 스레드를 지난다. 아래는 가장 단순한 경우(검사를 모두 통과하는 경우)다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant G as Gateway<br/>샤드 스레드
  participant R as Field<br/>수신 스레드
  participant L as Field<br/>게임 루프
  C->>G: MoveInput(순번, 방향 x, y)
  Note over G: 위조 ID·속도 제한·활성 입장·방향 범위
  G->>R: ForwardMoveInput (서버 간 링크)
  Note over R: RouteEpoch·AdmissionId 형식 검사
  R->>L: QueueMove — _commands에 일감만 넣고 돌아옴
  Note over L: 다음 틱 시작에서 일감 실행
  L->>L: 입장·세션 일치 확인 후 SetInput(순번·빈도)
  L->>L: FieldWorld.Tick — 속도·버프·맵으로 위치 계산
  L-->>C: EntityDelta(LastProcessedInputSequence, SelfX, SelfY)
```

그림의 마지막 화살표는 실제로는 Gateway를 거치고 두 틱에 한 번 나가는 시야 패킷에 실린다(16장). 이 장은 1~8번을 다룬다.

아래 그림은 같은 길을 **검사 단위**로 다시 그린 것이다. 입력이 위치가 되기까지 열 곳에서 걸러질 수 있고, 맨 마지막까지 통과해도 서버가 하는 일은 "방향을 기억해 두는 것"뿐이다. 번호 ①~⑩은 14.4절에서 코드와 함께 하나씩 읽는다.

![이동 입력 한 건이 통과하는 열 곳의 검사](../images/ch14-input-defense.svg)

### 14.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **타일(tile)** | 맵을 이루는 정사각형 한 칸. 이 서버의 한 칸은 64픽셀이다 | `MapDefinition.TileSize` |
| **타일 좌표 / 픽셀 좌표** | 칸 번호(정수) / 맵 위의 위치(소수, 칸 하나가 64) | `tileX = floor(x / 64)` |
| **지형(terrain)** | 칸마다 하나인 바닥의 종류. 물·절벽·벽·용암은 막는다 | `TileType` |
| **오브젝트(object)** | 나무·집처럼 칸 위에 얹는 개별 개체. 일부 칸을 막는다 | `MapObjectCatalog` |
| **풋프린트(footprint) / 콜리전(collision)** | 오브젝트가 그려지는 칸 / 그중 실제로 막는 칸 | `MapObjectDefinition` |
| **통행 격자 `Blocked`** | 지형과 오브젝트를 미리 합쳐 구운 `bool` 배열. 칸당 한 개 | `MapDefinition.Blocked` |
| **`MapDataVersion`** | 맵 파일 내용에서 계산한 해시. 프로세스끼리 같은 땅을 읽는지 확인한다 | `MapCatalog` |
| **`MoveInput`** | 클라이언트가 보내는 이동 입력. 순번과 방향 두 값뿐이다 | `SharedProtocol/Messages.cs` |
| **방향 입력(`DirectionX/Y`)** | -1, 0, 1 세 값. (1, 1)은 오른쪽 아래 대각선이다 | `PlayerState` |
| **입력 순번(`Sequence`)** | 클라이언트가 붙이는 증가 번호. 서버가 오래된 패킷을 버리는 기준이다 | `PlayerState.LastInputSequence` |
| **축 분리 충돌** | X 이동과 Y 이동을 따로 판정하는 방식 | `FieldWorld.Tick` |
| **터널링(tunneling)** | 한 걸음이 벽보다 커서 도착점만 검사하는 충돌이 벽을 건너뛰는 현상 | 14.4.9절 |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다.

### 14.2.3 두 좌표계: 칸과 픽셀

서버가 쓰는 위치는 **픽셀 좌표**다. `PlayerState.X`와 `Y`는 `float`이고 단위는 픽셀이다. 맵이 칸 격자이므로 어느 칸인지는 나눗셈으로 구한다.

```
tileX = floor(x / TileSize)      tileY = floor(y / TileSize)      (TileSize = 64)
```

아래 그림은 맵 1(마을) 서쪽 강가를 실제 통행 격자에서 오려 낸 것이다. 칸 하나가 64픽셀이고, 캐릭터가 한 틱에 12픽셀씩 나아가다 물 칸 앞에서 멈춘다. 14.4.6절에서 코드와 함께 다시 본다.

![맵 1 강가의 타일 좌표와 한 걸음의 판정](../images/ch14-tile-coordinates.svg)

두 좌표계를 둔 이유는 역할이 다르기 때문이다. **판정(서 있을 수 있는가)은 칸 단위의 정수 격자**가 싸고 단순하다. **이동(얼마나 가는가)은 픽셀 단위의 소수**여야 부드럽다. 칸 단위로만 움직이면 격자 게임이 되고, 픽셀 단위로 판정하면 비싸다. 이 서버는 이동은 픽셀로, 판정은 픽셀을 칸으로 바꿔서 한다.

---

## 14.3 코드 따라가기: 땅

이동을 보기 전에 이동이 부딪히는 **땅**부터 본다. 땅은 `SharedWorld` 프로젝트에 있고, **서버(Field·NPC)와 클라이언트가 같은 코드와 같은 파일을 읽는다.** 같은 판정을 두 곳에서 따로 구현하면 어긋나기 마련이고, 어긋나면 캐릭터가 서버와 클라이언트에서 다른 곳에 선다. 그래서 판정 코드가 한 곳(`MapCatalog`)에 있다.

### 14.3.1 맵 파일 한 장

맵은 `data/maps/*.json` 파일 하나가 한 장이다. 현재 네 장이 있다.

| 파일 | MapId | 크기(칸) | 픽셀 | 막힌 칸 | 비고 |
| --- | ---: | --- | --- | ---: | --- |
| `1-village.json` | 1 | 100 x 64 | 6,400 x 4,096 | 1,750 | 마을, 포털 2개 |
| `2-training.json` | 2 | 64 x 48 | 4,096 x 3,072 | 848 | 인스턴스 맵 |
| `3-frostmarsh.json` | 3 | 48 x 36 | 3,072 x 2,304 | 251 | |
| `4-ember-cave.json` | 4 | 40 x 30 | 2,560 x 1,920 | 200 | |

*(표의 크기와 막힌 칸 수는 14.7절 실습 1의 실행 결과다. 막힌 칸은 지형과 오브젝트 콜리전을 합친 값이다. 맵 1은 6,400칸 중 1,750칸, 약 27%가 막혀 있다.)*

파일의 머리와 첫 줄들은 이렇게 생겼다.

```json
{
  "mapId": 2,
  "name": "Training",
  "tileSize": 64,
  "spawnX": 640,
  "spawnY": 512,
  "instanced": true,
  "tiles": [
    "XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX",
    "XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX",
    "XXGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGXX",
    "XXGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGXX",
    "XXGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGXX",
    "XXGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGXX",
```
*`data/maps/2-training.json:1-14`*

- `mapId`, `name`, `tileSize`, `spawnX`, `spawnY`는 맵의 신원과 기본 입장 위치다. 위치는 **픽셀**이다. 위 파일의 Spawn은 (640, 512)이고 칸으로는 (10, 8)이다.
- `instanced`는 이 맵을 파티 단위로 따로 나눠 쓰는지다(18장).
- `tiles`는 **글자 한 개가 칸 한 개**인 문자열 배열이다. 줄 수가 높이, 줄 길이가 너비다. `X`는 벽, `G`는 잔디, `D`는 흙길이다. 위 파일의 맨 위 두 줄이 전부 `X`인 것은 맵을 벽으로 둘러싸기 위해서다.

이 형식의 요점은 **눈으로 보고 손으로 고칠 수 있다**는 것이다. 왜 이 형식인지는 코드 주석에 적혀 있다.

```csharp
public sealed class MapDataFile
{
    public int MapId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int TileSize { get; set; } = 64;
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }

    /// <summary>글자 한 개가 바닥 한 칸이다. 줄 수가 높이, 줄 길이가 너비다.</summary>
    public List<string> Tiles { get; set; } = [];

    public List<MapObjectEntry> Objects { get; set; } = [];
    public List<TownService> Services { get; set; } = [];
    public List<MapPortalEntry> Portals { get; set; } = [];
```
*`SharedWorld/MapDataFile.cs:18-31`*

그 아래에는 오브젝트 목록과 포털 목록이 있다. 오브젝트는 좌표 목록이고(`type`, `x`, `y`가 모두 **칸** 단위다), 포털은 **픽셀** 사각형과 도착지다.

```json
  "objects": [
    {
      "type": "Flower",
      "x": 25,
      "y": 2
    },
    {
      "type": "Flower",
      "x": 29,
      "y": 2
    },
```
*`data/maps/2-training.json:58-68`*

```json
  "portals": [
    {
      "x": 896,
      "y": 1088,
      "width": 64,
      "height": 64,
      "targetMapId": 1,
      "targetX": 2112,
      "targetY": 1216
    }
  ]
}
```
*`data/maps/2-training.json:1730-1741`*

포털은 이 맵의 (896, 1088)에서 시작하는 64 x 64픽셀 사각형이고, 밟으면 맵 1의 (2112, 1216)으로 간다. 포털을 밟았는지는 틱마다 `MapCatalog.TryGetPortal`이 사각형 안에 점이 있는지로 보며, 이후 전이 절차는 [18장](ch18-transition-leave-save.md)이 다룬다.

> **다른 단위가 섞여 있다는 점을 기억하자.** `tiles`와 `objects`는 칸 단위, `spawnX/Y`와 `portals`, 서비스 NPC의 `x/y`는 픽셀 단위다. 단위가 섞인 파일은 실수하기 쉽다. 이 저장소는 단위를 이름에 쓰지 않고 파일 형식 문서(`docs/usage.md#data-pipeline`)와 관례에 맡긴다. 14.6절에 적었다.

### 14.3.2 글자와 지형: `TileType`

글자 하나는 `TileType`이라는 열거형 값 하나로 바뀐다. 변환표는 `MapDataFile.Legend`에 있다.

```csharp
    public static IReadOnlyDictionary<char, TileType> Legend { get; } = new Dictionary<char, TileType>
    {
        ['G'] = TileType.Grass,
        ['D'] = TileType.Dirt,
        ['R'] = TileType.Road,
        ['S'] = TileType.Sand,
        ['F'] = TileType.Farmland,
        ['L'] = TileType.Floor,
        ['B'] = TileType.Bridge,
        ['W'] = TileType.Water,
        ['C'] = TileType.Cliff,
        ['X'] = TileType.Wall,
        ['V'] = TileType.Cave,
        ['A'] = TileType.Lava,
        ['N'] = TileType.Snow,
        ['M'] = TileType.Swamp,
    };
```
*`SharedWorld/MapDataFile.cs:43-59`*

그리고 각 `TileType`이 막는지는 확장 메서드 한 줄이다.

```csharp
public static class TileTypeExtensions
{
    /// <summary>이 타일이 캐릭터의 이동을 막는지 여부.</summary>
    public static bool BlocksMovement(this TileType tile) => tile is TileType.Water or TileType.Cliff or TileType.Wall or TileType.Lava;
}
```
*`SharedWorld/TileType.cs:28-32`*

막는 것은 `Water`, `Cliff`, `Wall`, `Lava` 네 가지다. 같은 열거형에 `Cave`, `Snow`, `Swamp`처럼 **걸을 수 있지만 이름만 다른** 값이 있고, `Lava`는 "피해 규칙 없이 이동만 막는다"는 주석이 붙어 있다. 즉 이 서버의 지형은 **통행 여부만** 가진다. 늪이 느리게 하거나 용암이 피해를 주는 규칙은 아직 없다. 못 한 것으로 14.6절에 적었다.

> **문서와 코드가 어긋난 곳.** `docs/usage.md#data-pipeline` 2.3절의 글자 표에는 `G D R S F L B W C X` 열 개만 있다. 코드의 `Legend`에는 `V`(동굴), `A`(용암), `N`(눈), `M`(늪)이 더 있어 모두 14개다. 맵 3과 4가 새 글자를 쓰는데 문서가 따라오지 못했다. 코드를 기준으로 읽자.

### 14.3.3 오브젝트와 충돌 사각형: `MapObjectCatalog`

나무와 집은 한 칸이 아니라 여러 칸을 차지해 그려지지만, **전부 막지는 않는다.** 나무의 잎 아래로 걸어갈 수 있어야 자연스럽다. 그래서 오브젝트 정의는 **풋프린트(그려지는 칸)**와 **콜리전(막는 칸)** 두 사각형을 갖는다.

```csharp
/// <summary>
/// 오브젝트 종류별 정의. 풋프린트는 시각 크기(타일)이고 콜리전은 풋프린트 좌상단을 기준으로 한
/// 상대 타일 사각형이다. 콜리전 폭이나 높이가 0이면 이동을 막지 않는다(꽃·작물).
/// </summary>
public readonly record struct MapObjectDefinition(int Width, int Height, int CollisionX, int CollisionY, int CollisionWidth, int CollisionHeight);

/// <summary>맵에 배치된 오브젝트 한 개. 위치는 풋프린트 좌상단 타일 좌표다.</summary>
public readonly record struct MapObjectPlacement(MapObjectType Type, int TileX, int TileY);

public static class MapObjectCatalog
{
    public static MapObjectDefinition Of(MapObjectType type) => type switch
    {
        // 나무: 잎이 크지만 밑동 한 줄만 막는다.
        MapObjectType.Tree => new(2, 3, 0, 2, 2, 1),
        MapObjectType.PineTree => new(2, 4, 0, 3, 2, 1),
        MapObjectType.Bush => new(1, 1, 0, 0, 1, 1),
        MapObjectType.Flower => new(1, 1, 0, 0, 0, 0),
        MapObjectType.Crop => new(1, 1, 0, 0, 0, 0),
        MapObjectType.Rock => new(1, 1, 0, 0, 1, 1),
        MapObjectType.Stump => new(1, 1, 0, 0, 1, 1),
        // 집·오두막: 지붕 윗줄 뒤로는 지나갈 수 있고 벽이 선 줄만 막는다.
        MapObjectType.House => new(4, 4, 0, 1, 4, 3),
```
*`SharedWorld/MapObjectCatalog.cs:37-59`*

`new(2, 3, 0, 2, 2, 1)`은 순서대로 `Width, Height, CollisionX, CollisionY, CollisionWidth, CollisionHeight`다. 나무는 2 x 3칸으로 그려지지만 풋프린트 좌상단 기준 (0, 2) 위치의 2 x 1칸, 곧 **밑동 한 줄**만 막는다. 집(`House`)은 4 x 4칸 중 위 한 줄(지붕)을 빼고 아래 3줄을 막는다. 꽃(`Flower`)은 콜리전 폭이 0이라 아무것도 막지 않는다.

이 표는 코드(`switch` 식)다. 파일이 아니라 코드에 있으므로 오브젝트 종류를 추가하려면 코드를 고쳐야 한다. 대신 컴파일러가 모든 종류에 정의가 있는지 `_ =>` 기본값으로 메운다. 마지막 줄의 `_ => new(1, 1, 0, 0, 1, 1)`은 **정의를 잊은 새 종류를 한 칸 전부 막는 것**으로 처리한다. 잊었을 때 지나갈 수 있는 쪽이 아니라 못 지나가는 쪽으로 틀리게 하는 보수적인 기본값이다.

이 절의 단위 테스트 하나가 이 표의 불변식을 지킨다. `모든_오브젝트의_충돌_사각형이_풋프린트_안에_있다`(`tests/UnitTests/AssetIntegrationTests.cs`)는 모든 종류에 대해 콜리전 사각형이 풋프린트를 벗어나지 않는지 본다.

### 14.3.4 굽기: 글자와 오브젝트에서 `Blocked` 하나로

이제 글자 격자(지형)와 오브젝트 목록이 하나의 통행 격자로 합쳐지는 곳이다. 아래 그림이 전체 과정이다. 예시는 7 x 6칸이고 나무 한 그루와 바위 하나가 있다.

![글자 격자, 지형 막힘, 오브젝트 콜리전이 Blocked 격자 하나로 합쳐지는 과정](../images/ch14-map-bake.svg)

오브젝트 하나를 놓을 때 콜리전 칸이 `_objectBlocked` 배열에 표시된다.

```csharp
    /// <summary>오브젝트를 (tileX, tileY) 풋프린트 좌상단에 배치하고 콜리전을 굽는다.</summary>
    public void Place(MapObjectType type, int tileX, int tileY)
    {
        _objects.Add(new MapObjectPlacement(type, tileX, tileY));

        var definition = MapObjectCatalog.Of(type);
        for (var dy = 0; dy < definition.CollisionHeight; dy++)
            for (var dx = 0; dx < definition.CollisionWidth; dx++)
            {
                var blockedX = tileX + definition.CollisionX + dx;
                var blockedY = tileY + definition.CollisionY + dy;
                if (InBounds(blockedX, blockedY)) _objectBlocked[blockedY * Width + blockedX] = true;
            }
    }
```
*`SharedWorld/MapBuilder.cs:45-58`*

풋프린트 좌상단 `(tileX, tileY)`에 콜리전의 상대 위치(`CollisionX`, `CollisionY`)를 더하고 폭과 높이만큼 돌며 표시한다. `if (InBounds(...))`가 있어 **맵 밖에 걸친 오브젝트의 콜리전은 조용히 잘린다.** 오류로 알리지 않는다. 오브젝트를 맵 가장자리에 잘못 놓아도 서버가 기동 중에 알려 주지 않는다는 뜻이다.

모든 오브젝트를 놓은 뒤 `Build`가 지형 막힘과 오브젝트 막힘을 합친다.

```csharp
    public MapDefinition Build(int mapId, string name, int tileSize, float spawnX, float spawnY, bool instanced, params PortalDefinition[] portals)
    {
        var blocked = new bool[_tiles.Length];
        for (var index = 0; index < _tiles.Length; index++)
            blocked[index] = _objectBlocked[index] || _tiles[index].BlocksMovement();

        var objects = _objects
            .OrderBy(item => item.TileY + MapObjectCatalog.Of(item.Type).Height)
            .ThenBy(item => item.TileX)
            .ToArray();

        return new MapDefinition(mapId, name, Width, Height, tileSize, spawnX, spawnY, _tiles, blocked, objects, portals, instanced);
    }
```
*`SharedWorld/MapBuilder.cs:87-99`*

**90~91행이 이 절의 핵심이다.** 칸마다 `_objectBlocked[index] || _tiles[index].BlocksMovement()`, 곧 오브젝트가 막거나 지형이 막으면 막힌 칸이다. 결과 `blocked` 배열이 `MapDefinition.Blocked`가 된다. 93~96행은 오브젝트를 **발치(풋프린트 아랫줄) 순으로 정렬**해 그리는 쪽이 그대로 순회하게 한다. 뒤에 있는 것부터 그려야 앞의 나무가 뒤의 집을 가리기 때문이다. 이 정렬은 충돌과 무관하고 그림 순서를 위한 것이다.

그렇게 만들어진 `MapDefinition`은 이렇게 생겼다.

```csharp
/// <summary>
/// 맵 한 장의 완성된 자료다. 클라이언트·Field·NPC가 같은 자료로 통행을 판정한다.
/// <see cref="Blocked"/>는 지형과 오브젝트 콜리전을 미리 구워 둔 격자라 판정이 항상 O(1)이고,
/// <see cref="Objects"/>는 발치(풋프린트 아랫줄) 순으로 정렬돼 있어 그리는 쪽이 그대로 순회하면 된다.
/// </summary>
public sealed record MapDefinition(
    int MapId,
    string Name,
    int Width,
    int Height,
    int TileSize,
    float SpawnX,
    float SpawnY,
    TileType[] Tiles,
    bool[] Blocked,
    IReadOnlyList<MapObjectPlacement> Objects,
    IReadOnlyList<PortalDefinition> Portals,
    bool Instanced = false)
{
    public IReadOnlyList<TownService> Services { get; init; } = [];

    public int PixelWidth => Width * TileSize;
    public int PixelHeight => Height * TileSize;

    public bool InBounds(int tileX, int tileY) => tileX >= 0 && tileX < Width && tileY >= 0 && tileY < Height;

    /// <summary>(tileX, tileY)의 바닥 타일. 맵 밖은 맵을 둘러싼 절벽으로 본다.</summary>
    public TileType TileAt(int tileX, int tileY) => InBounds(tileX, tileY) ? Tiles[tileY * Width + tileX] : TileType.Cliff;

    /// <summary>(tileX, tileY) 칸에 설 수 있는지.</summary>
    public bool IsTileWalkable(int tileX, int tileY) => InBounds(tileX, tileY) && !Blocked[tileY * Width + tileX];
}
```
*`SharedWorld/MapDefinition.cs:5-36`*

- `Tiles`는 칸마다 지형 종류를, `Blocked`는 칸마다 서 있을 수 없는지를 담는다. 둘 다 1차원 배열이고 칸 (x, y)의 색인은 `y * Width + x`(**행 우선**)다.
- `TileAt`은 맵 밖을 `Cliff`로 돌려준다. 바깥에 절벽이 둘러져 있다고 본다.
- `IsTileWalkable`은 `InBounds`를 **먼저** 검사한 뒤 `Blocked`를 읽는다. `&&`가 단락 평가이므로 맵 밖 색인으로 배열을 읽는 일은 없다. 이 한 줄이 이동 판정의 바닥이다.

`Blocked`를 파일에 담지 않는 이유가 `MapDataFile` 주석에 있다. "지형과 오브젝트 콜리전에서 항상 다시 구울 수 있고, 담아 두면 그것이 자료와 어긋나는 순간 아무도 알아채지 못한다." **파생 값을 저장하지 않는다**는 원칙이다. 지형 글자를 고치고 `Blocked` 파일을 안 고치는 사고가 구조적으로 불가능하다.

### 14.3.5 파일에서 `MapDefinition`까지: 검증

`ToDefinition`이 위 과정을 구동하면서 파일 내용을 검사한다.

```csharp
    /// <summary>파일 내용을 서버·클라이언트가 쓰는 맵으로 굽는다. 통행 격자는 여기서 다시 계산된다.</summary>
    public MapDefinition ToDefinition()
    {
        if (Tiles.Count == 0) throw new InvalidOperationException($"맵 {MapId}: 바닥 자료가 비어 있다.");
        var height = Tiles.Count;
        var width = Tiles[0].Length;
        if (Tiles.Any(row => row.Length != width))
            throw new InvalidOperationException($"맵 {MapId}: 줄마다 길이가 다르다. 첫 줄은 {width}칸이다.");

        var builder = new MapBuilder(width, height, TileType.Grass);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                if (!Legend.TryGetValue(Tiles[y][x], out var tile))
                    throw new InvalidOperationException($"맵 {MapId}: 모르는 바닥 글자 '{Tiles[y][x]}' ({x}, {y})");
                builder.FillArea(x, y, x, y, tile);
            }

        foreach (var entry in Objects) builder.Place(entry.Type, entry.X, entry.Y);
        var map = builder.Build(MapId, Name, TileSize, SpawnX, SpawnY, Instanced,
            [.. Portals.Select(portal => new PortalDefinition(portal.X, portal.Y, portal.Width, portal.Height,
                portal.TargetMapId, portal.TargetX, portal.TargetY))]);
        foreach (var service in Services)
            if (service.Id <= 0 || string.IsNullOrWhiteSpace(service.Name) || string.IsNullOrWhiteSpace(service.Dialogue)
                || !float.IsFinite(service.X) || !float.IsFinite(service.Y) || !float.IsFinite(service.Radius)
                || service.Radius is <= 0 or > 256 || service.Stock.Distinct().Count() != service.Stock.Length
                || !map.IsTileWalkable((int)MathF.Floor(service.X / TileSize), (int)MathF.Floor(service.Y / TileSize)))
                throw new InvalidOperationException($"맵 {MapId}: 서비스 NPC {service.Id} 배치가 잘못되었다.");
        if (Services.Select(service => service.Id).Distinct().Count() != Services.Count)
            throw new InvalidOperationException($"맵 {MapId}: 서비스 NPC ID가 중복되었다.");
        return map with { Services = Services.ToArray() };
    }
```
*`SharedWorld/MapDataFile.cs:77-108`*

- **80~84행** 바닥 자료가 비었거나 **줄마다 길이가 다르면** 예외다. 줄 길이가 하나라도 다르면 `y * Width + x` 색인이 한 줄씩 밀리기 때문이다.
- **90~92행** 모르는 글자는 예외이고, **메시지에 맵 번호와 칸 좌표**(`({x}, {y})`)가 들어 있다. 오타 한 글자를 찾는 데 쓰이도록 쓴 메시지다.
- **95행** 오브젝트를 모두 놓는다. 오브젝트 종류 이름이 열거형에 없으면 이 시점이 아니라 `Read`의 JSON 역직렬화에서 예외가 난다(`JsonStringEnumConverter`).
- **99~106행** 서비스 NPC(상점·퀘스트 NPC)를 검사한다. ID가 양수인지, 이름과 대사가 있는지, 좌표와 반경이 유한한지, **서 있는 칸이 걸을 수 있는 칸인지**(103행), ID가 겹치지 않는지 본다.

그런데 **무엇을 검사하지 않는가**도 중요하다. 이 함수는 `SpawnX/SpawnY`가 걸을 수 있는 칸인지, **포털의 출발·도착이 걸을 수 있는 칸인지** 보지 않는다. 그 검사는 다른 곳에 있다. 포털의 출발·도착과 NPC 배치는 오프라인 검증 도구(`tools/DataPipeline/GameDataSet.cs`)가 맵 자료를 읽어 확인하고, 단위 테스트(`ContentExpansionTests`)가 맵 1·3·4의 Spawn에서 포털과 NPC까지 **걸어서 갈 수 있는지**(너비 우선 탐색)를 본다. 맵 Spawn이 막힌 칸이어도 `MapCatalog`는 불평하지 않는다. 검증이 로드 시점이 아니라 배포 전 도구와 테스트에 있다는 점을 14.6절에 약점으로 적었다.

### 14.3.6 `MapCatalog`: 한 번 읽고, 버전을 매기고, 들고 있는다

`MapDefinition` 여러 개를 가진 곳이 `MapCatalog`다. 정적 클래스이고, **처음 쓰일 때 한 번** 디스크에서 읽는다.

```csharp
    private static MapSet Load()
    {
        var directory = ResolveDirectory();
        var maps = new Dictionary<int, MapDefinition>();
        // 파일 이름 순으로 읽는다. 버전 계산이 디렉터리 열거 순서에 흔들리지 않아야 하기 때문이다.
        var files = Directory.GetFiles(directory, "*.json").OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal).ToArray();
        if (files.Length == 0) throw new InvalidOperationException($"맵 자료가 하나도 없다: {directory}");

        var version = 2166136261u;
        foreach (var path in files)
        {
            var file = MapDataFile.Read(path);
            var map = file.ToDefinition();
            if (!maps.TryAdd(map.MapId, map)) throw new InvalidOperationException($"맵 번호가 겹친다: {map.MapId} ({path})");
            foreach (var character in File.ReadAllText(path).Where(character => !char.IsWhiteSpace(character)))
            {
                version = (version ^ character) * 16777619u;
            }
        }

        VerifyRoutes(maps);

        // 최상위 비트를 떨어뜨려 항상 양수로 만든다. 이 값이 패킷에 int로 실린다.
        return new MapSet(maps, (int)(version & 0x7FFFFFFF));
    }
```
*`SharedWorld/MapCatalog.cs:47-71`*

위 코드를 흐름으로 그리면 이렇다.

```mermaid
flowchart TD
  A["처음 쓰일 때<br/>(Lazy 한 번)"] --> B{"MMORPG_MAP_DIR<br/>환경 변수?"}
  B -->|있음| C["그 디렉터리"]
  B -->|없음| D["실행 파일 옆에서 위로 올라가며<br/>data/maps 탐색"]
  C --> E["*.json을 파일 이름 순으로"]
  D --> E
  E --> F["MapDataFile.Read +<br/>ToDefinition (검증)"]
  F --> G{"MapId 중복?"}
  G -->|예| X["예외 — 기동 실패"]
  G -->|아니오| I["공백을 뺀 글자 전체로<br/>FNV-1a 해시 = 버전"]
  I --> J["읽기 전용 사전으로 공개"]
```

- **52행** 파일 이름 순서(`StringComparer.Ordinal`)로 읽는다. 버전 해시가 **디렉터리 열거 순서**에 흔들리지 않게 하려는 것이다. 운영체제마다 열거 순서가 다를 수 있다.
- **60행** 맵 번호가 겹치면 예외다. 파일 이름의 번호가 아니라 JSON 안의 `mapId`가 기준이다.
- **61~64행** 파일 내용에서 **공백을 뺀 모든 글자**로 32비트 FNV-1a 방식의 해시를 만든다(바이트가 아니라 UTF-16 글자 하나씩 섞는다). 들여쓰기만 바꾼 파일은 같은 버전이고, 지형 한 글자만 고쳐도 다른 버전이다. 이것이 `MapDataVersion`이다. 이 체크아웃에서 계산한 값은 `1621997556`이었다(실습 1). 자료를 고칠 때마다 다르게 나오니 같은 값이 나오지 않아도 정상이다.
- **68행** 최상위 비트를 떨어뜨려 항상 양수로 만든다. 패킷에 `int`로 실리기 때문이다.

버전을 **사람이 올리는 상수가 아니라 파일에서 계산하는** 까닭이 `MapCatalog` 주석에 있다. 예전에는 상수였고 "자료를 고치고 상수를 잊는 일이 생겼다"는 것이다. 이 버전은 세 곳에서 비교된다.

- Gateway가 Field에 링크를 열 때 `GatewayHello`에 싣고, Field가 자기 값과 다르면 링크를 거절한다(`FieldServer/Networking/FieldGameServer.cs:56`).
- Field가 시야 패킷(`EntityEnter`)에 싣고, 클라이언트가 자기 값과 다르면 그 패킷을 **무시한다**(`TestClient/Scenes/FieldScene.cs:980`).
- 입장 응답과 맵 전이 응답(`MapChanged`)에도 실린다.

그래서 서버 둘이 서로 다른 지형을 읽는 반쯤 갱신된 배포가 있어도 **같은 맵에서 서로 다르게 판정하는 상태**가 만들어지지 않는다. 대신 어긋났을 때 증상이 조용하다는 것도 14.6절에 적었다.

다음은 디렉터리를 찾는 부분이다. 개발 실행과 배포 배치가 모두 같은 규칙으로 덮인다.

```csharp
    private static string ResolveDirectory()
    {
        var configured = Environment.GetEnvironmentVariable(DirectoryVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!Directory.Exists(configured)) throw new InvalidOperationException($"{DirectoryVariable} 가 가리키는 디렉터리가 없다: {configured}");
            return configured;
        }

        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "data", "maps");
                if (Directory.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException(
            $"맵 자료(data/maps)를 찾을 수 없다. {DirectoryVariable} 환경 변수로 경로를 지정할 수 있다.");
    }
```
*`SharedWorld/MapCatalog.cs:107-129`*

실행 파일 옆에서 위로 올라가며 `data/maps`를 찾고, 못 찾으면 현재 디렉터리에서 다시 올라간다. 환경 변수 `MMORPG_MAP_DIR`이 있으면 우선한다. 그 값이 없는 디렉터리를 가리키면 **조용히 다른 곳을 찾지 않고 예외**를 낸다(80행). 설정이 틀렸는데 개발용 파일을 읽어 버리는 사고를 막는 쪽으로 틀리게 했다. 이 장의 실습에서 스크래치 프로젝트가 저장소 밖에 있어서 이 환경 변수가 필요했다.

`Lazy`가 `ExecutionAndPublication` 모드이므로 여러 스레드가 동시에 처음 부르면 한 번만 읽는다. 예외로 끝난 경우도 같은 예외를 계속 던진다(.NET의 `Lazy` 동작으로, 코드에서 도출한 것이고 이 장에서 실행해 보지는 않았다). 그리고 `FieldServer`와 `GatewayServer`의 `Program.cs`에는 기동 시 `MapCatalog`를 미리 읽는 줄이 없다(`grep`으로 확인). 따라서 맵 자료가 잘못되면 **첫 사용 시점**, 곧 Gateway가 `GatewayHello`를 만들거나 Field가 첫 입장을 처리할 때 터진다. 배포 점검에서 잡히도록 `tools/DataPipeline --validate`가 있지만, 프로세스가 스스로 기동 시 막아 주지는 않는다.

### 14.3.7 한 점이 서 있을 수 있는가: `IsWalkable`

이제 이동이 매 틱 부르는 함수다.

```csharp
    public static bool IsWalkable(int mapId, float x, float y)
    {
        if (!TryGet(mapId, out var map) || !float.IsFinite(x) || !float.IsFinite(y)) return false;
        return map.IsTileWalkable((int)MathF.Floor(x / map.TileSize), (int)MathF.Floor(y / map.TileSize));
    }
```
*`SharedWorld/MapCatalog.cs:33-37`*

```mermaid
flowchart TD
  A["IsWalkable(mapId, x, y)"] --> B{"맵이 있고<br/>x, y가 유한한 수인가?"}
  B -->|아니오| N(["false"])
  B -->|예| C["tileX = floor(x / TileSize)<br/>tileY = floor(y / TileSize)"]
  C --> D{"0 ≤ tile < 맵 크기?"}
  D -->|아니오| N
  D -->|예| E{"Blocked[y * Width + x]?"}
  E -->|예| N
  E -->|아니오| Y(["true"])
```

세 가지가 눈에 띈다.

1. **`float.IsFinite` 검사(35행).** `NaN`이나 무한대는 어떤 비교에도 거짓이어서 뜻밖의 경로를 탈 수 있다. 이동 식은 속도표와 버프 곱셈이라 정상적으로는 유한하지만, 서비스 NPC와 포털 등 다른 호출자도 같은 함수를 쓰므로 입구에서 막아 둔다. 단위 테스트(`IsWalkable_없는_맵과_유한하지_않은_좌표를_거절한다`)가 `NaN`과 `PositiveInfinity`를 확인한다.
2. **`MathF.Floor` (36행).** `(int)`로 형변환하지 않고 `Floor`를 쓴다. `(int)(-1f / 64)`는 0이다. 0 쪽으로 버려서 -1픽셀이 0번 칸에 속해 버린다. `Floor(-1f / 64)`는 -1이라 정확히 맵 밖(0번 칸 왼쪽)이다. 이 장의 실습 1에서 직접 확인했다(`floor(-1/64) = -1`, 형변환은 `0`). 맵의 왼쪽 경계에서 한 칸이 더 생기는 오류를 막는 한 단어다.
3. **맵 안의 마지막 픽셀.** `x = 6399.99`는 맵 1의 마지막 칸(99번)이고 `x = 6400`은 100번 칸이라 맵 밖이다. 단위 테스트 `IsWalkable_맵_경계_밖은_설_수_없다`가 `PixelWidth`에서 거절되는 것을 본다.

이 함수는 **한 점**만 본다. 캐릭터의 몸 크기(반지름)가 없다. 14.6절에서 이것이 만드는 한계를 적는다.

---
## 14.4 코드 따라가기: 이동

### 14.4.1 클라이언트가 보내는 것: `MoveInput`

이동 입력 패킷은 필드가 세 개다.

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

`Sequence`(순번), `DirectionX`, `DirectionY`가 전부다. `MemoryPackOrder` 0~2번은 모든 패킷의 공통 머리(`PacketBase`: 크기, ID, 프로토콜 버전)가 쓴다. 직접 직렬화해 보면 12바이트다(`06 00 00 00 00 00 01 00 00 00 01 FF` — 맨 앞 `06`은 MemoryPack의 필드 수, 이어서 공통 머리 5바이트, 순번 4바이트, 방향 두 바이트다. 실습 1에서 확인).

**이 패킷에는 좌표도, 시각도, 속도도 없다.** 필드가 없으면 위조할 방법도 없다. 클라이언트가 말할 수 있는 것은 "지금 이 방향 키를 누르고 있다"와 "이것이 몇 번째 입력이다"뿐이다. `DirectionX`가 `sbyte`이므로 -128~127이 표현되는데 정상 값은 -1, 0, 1뿐이라 서버가 범위를 다시 검사한다(14.4.2절의 ⑤번, 14.4.4절의 ⑨번).

클라이언트가 이 패킷을 보내는 쪽은 `TestClient`의 `FieldScene`이다.

```csharp
            if (_leaveTask is null && !_reconnecting && gameTime.TotalGameTime >= _nextMoveSend)
            {
                _nextMoveSend = gameTime.TotalGameTime + TimeSpan.FromMilliseconds(ServerTickMs);
                SendAndPredictMove((sbyte)Math.Sign(dx), (sbyte)Math.Sign(dy));
            }
```
*`TestClient/Scenes/FieldScene.cs:198-202`*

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

- **200행** 다음 전송 시각을 `ServerTickMs`(50ms) 뒤로 잡는다. 입력을 **서버 틱과 같은 주기**로 보내는 것이다. 이유는 15장에서 본다. 서버가 한 틱에 한 걸음 움직이니 클라이언트도 한 번 보낼 때 한 걸음만 예측해서 움직인다.
- **201행** 방향은 `Math.Sign(dx)`다. 키보드의 눌림 상태(-1, 0, 1)를 그대로 보낸다.
- **568행** 순번은 보낼 때마다 1씩 오른다(`++_moveSequence`).
- 이 전송은 **키를 누르지 않을 때도** 일어난다. 198행의 조건에는 "움직이고 있다"가 없다. 가만히 서 있는 클라이언트도 50ms마다 `(0, 0)` 입력을 보낸다. 이 `(0, 0)`이 곧 "멈춘다"는 신호다. 뒤에서 볼 입력 유효기간(250ms)이 있어 이 신호가 사라져도 결국 멈추지만, 정상 경로는 `(0, 0)`을 받아서 멈추는 것이다. 이 TestClient 구현이 초당 20건을 항상 보낸다는 사실은 14.6절에 관찰로 적었다.

### 14.4.2 Gateway: 1차 검증과 속도 제한

패킷은 TCP로 Gateway에 도착해 `PacketDispatcher`의 **샤드 스레드**에서 처리된다(10장). 이동 입력이 처리기에 닿기 전에 `Run`의 앞부분이 두 번 걸러 낸다.

```csharp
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
*`GatewayServer/Networking/PacketDispatcher.cs:136-151`*

**① 내부 전용 ID 위조(138~144행).** 패킷 ID 대역 중 일부는 서버끼리 쓰는 내부 전용이다. 네트워크에서 온 패킷이 그 대역의 ID를 달고 있으면 정상 클라이언트일 수 없으므로 **세션을 끊는다.** 내부 패킷만 열 수 있는 처리기를 클라이언트가 직접 부르는 길을 닫는 것이다.

**② 유입 제한(146~151행).** `_rateLimiter.Allow`가 거짓이면 패킷을 버린다. 처리기도 Field도 보지 못한다. 코드 주석이 이유를 말한다. 여기서 버리면 **Field 게임 루프와 DB까지 가는 비용이 아예 없다.** 막는 자리가 가까울수록 싸다.

`Allow`는 세션마다 **토큰 버킷**을 둔다.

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

토큰 버킷은 "물동이에 초당 N개씩 물을 채우고, 패킷마다 한 개를 퍼 간다"는 모델이다. 동이는 N개까지만 찬다.

- 처음에 가득 차 있다(`_tokens = rate`, 123행). 접속 직후나 화면 전환 직후의 **순간 폭주는 N개까지 통과**한다.
- 시간이 흐르면 `경과 초 x rate`만큼 채워지되 N을 넘지 않는다(132행).
- 토큰이 1 미만이면 거절한다(134행).

이동 버킷의 기본값은 초당 30이다(`GatewayOptions.MoveInputRatePerSecond`, 93행). 이 숫자는 Field의 `PlayerState.MaxInputsPerSecond`(30)와 일부러 같게 맞춘 것이다. 예전 기본값은 40이었고, 그러면 Gateway를 통과한 정상 입력이 Field의 한도에 걸려 `MovementBlocked`로 이어질 수 있었다(14.6.2절 7번). 지금은 단위 테스트가 두 값의 대소를 지킨다.

```csharp
    // 세션 하나가 초당 보낼 수 있는 패킷 수. 종류별로 나눈다.
    // 이동은 Field의 PlayerState.SetInput 한도(초당 30)보다 크면 안 된다. 크면 Gateway를 통과한 정상 입력이
    // Field에서 한도 위반으로 쌓여 이동이 영구 차단된다.
    public int MoveInputRatePerSecond { get; set; } = 30;
    public int ActionRatePerSecond { get; set; } = 20;
    public int QueryRatePerSecond { get; set; } = 5;
```
*`GatewayServer/GatewayOptions.cs:97-102`*

거절됐다고 바로 끊지 않는다. 한 번 넘친 것은 **조용히 버리고**, 위반이 `RateLimitViolationsBeforeClose`(기본 200)에 닿은 세션만 끊는다. 위반 수는 `RateLimitViolationWindowSeconds`(기본 60초)가 지나야 다시 센다.

```csharp
    // 제한을 이만큼 넘긴 세션은 끊는다. 화면 전환처럼 잠깐 몰리는 정상 동작과 구분하기 위한 여유다.
    public int RateLimitViolationsBeforeClose { get; set; } = 200;

    // 위반 횟수는 이 시간 안의 것만 센다. 수명 내내 누적하면 오래 접속한 정상 사용자도 언젠가 끊긴다.
    public int RateLimitViolationWindowSeconds { get; set; } = 60;
```
*`GatewayServer/GatewayOptions.cs:111-115`*

이 숫자들이 실제로 어떻게 작동하는지 `SessionRateLimiter`를 직접 만들어 확인했다(실습 5). 기본값이 40이던 때 같은 한 순간에 240개를 보내면 40개가 통과하고 거절 200번째에 종료 표시가 섰다(`ShouldClose`가 참). 초당 20개를 60초 동안 보내면 1,200개가 **모두** 통과했다. 초당 100개를 10초 보내면 통과한 것이 439개, 약 초당 44개이고 종료 표시가 섰다. 기본값을 30으로 낮춘 뒤에는 이 시험을 다시 돌리지 않았다. 버킷 식에서 도출하면 한 순간의 240개는 30개가 통과하고 230번째 패킷(거절 200번째)에서 종료 표시가 서며, 초당 100개를 10초 보내면 통과가 330개 안팎(약 초당 33개)일 것이다. 초당 20개는 여전히 모두 통과한다. 정상 클라이언트의 초당 20건은 상한(30)의 2/3라 여유가 있고, 상한의 두 배를 지속해서 보내는 세션은 몇 초 안에 끊긴다.

이어서 처리기 `MoveInputHandler`다. 살아남은 입력만 여기에 온다.

```csharp
public sealed class MoveInputHandler(UserManager users, FieldAdmissionProcessor admissions, FieldGameConnectionManager field, ILogger<MoveInputHandler> logger)
{
    private readonly UserManager _users = users;
    private readonly FieldAdmissionProcessor _admissions = admissions;
    private readonly FieldGameConnectionManager _field = field;
    public void RegisterTo(PacketDispatcher dispatcher) => dispatcher.Map(PacketId.MoveInput, Handle);
    private void Handle(NetworkPacket packet)
    {
        var user = _users.Find(packet.SessionId);
        if (user is null || !_admissions.IsActive(packet.SessionId, out var admissionId)) return;
        var input = MemoryPackSerializer.Deserialize<MoveInput>(packet.Data);
        if (input is null || input.DirectionX is < -1 or > 1 || input.DirectionY is < -1 or > 1) return;
        _field.ForwardMoveAsync(packet.SessionId, admissionId, input, CancellationToken.None)
            .Observe(logger, "move input forwarding");
    }
}
```
*`GatewayServer/Handlers/MoveInputHandler.cs:11-26`*

- **③ 19~20행** 사용자가 등록돼 있고(`_users.Find`), 이 세션에 **활성 입장**이 있어야 한다(`IsActive`). 로그인 전이거나 입장이 아직 확정되지 않았거나(10장의 pending 단계) 이미 끝난 세션의 입력은 **조용히 버린다.** 이때의 `admissionId`가 아래 전달에 쓰인다. 클라이언트가 말하는 것이 아니라 **Gateway가 이 세션에 대해 기억하는 값**이다. 이 점이 14.5절의 위조 방어에서 중요하다.
- **④ 21행** 역직렬화한다. 입력이 깨져서 `MemoryPack`이 예외를 던지면 이 처리기에서 잡지 않는다. 앞서 본 `PacketDispatcher.Run`의 바깥 `try/catch`가 **세션을 끊는다**("처리 상태를 신뢰할 수 없다"). 역직렬화 결과가 `null`이면 22행에서 버린다.
- **⑤ 22행** 방향이 -1~1 밖이면 버린다. Field에도 같은 검사가 있다(14.4.4절). 두 번 검사하는 이유는 14.5절에서 다룬다.
- **23~24행** `ForwardMoveAsync`로 Field에 보내고 **기다리지 않는다.** 결과 `Task`는 `Observe`에 넘겨 예외가 나면 로그만 남긴다(25장). 이동 입력에는 돌려줄 답이 없다.

전체 사다리를 정리하면 이렇다.

```mermaid
flowchart TD
  A["MoveInput 도착<br/>(Gateway 샤드 스레드)"] --> B{"내부 전용 ID?"}
  B -->|예| X1["세션 종료"]
  B -->|아니오| C{"이동 버킷에<br/>토큰이 있나?"}
  C -->|없음| D{"60초 안 위반이<br/>200 이상?"}
  D -->|예| X1
  D -->|아니오| X2["조용히 버림"]
  C -->|있음| E{"사용자·활성 입장<br/>이 있나?"}
  E -->|아니오| X2
  E -->|예| F{"역직렬화<br/>성공?"}
  F -->|예외| X1
  F -->|성공| G{"방향이<br/>-1..1 안?"}
  G -->|아니오| X2
  G -->|예| H["Field로 전달<br/>(기다리지 않음)"]
```

### 14.4.3 링크를 건너 Field로: 수신 스레드와 명령 큐

`ForwardMoveAsync`는 이 세션의 입장 정보와 Field로 가는 링크를 찾아 `ForwardMoveInput`이라는 내부 패킷으로 감싸 보낸다.

```csharp
    public async Task<bool> ForwardMoveAsync(string sessionId, string admissionId, MoveInput input, CancellationToken token)
    {
        if (!_admissions.TryGetRoute(sessionId, admissionId, out var route) || !_links.TryGetValue((route.User.MapId, route.User.ChannelId), out var link)) return false;
        return await link.SendAsync(new ForwardMoveInput { SessionId = sessionId, AdmissionId = admissionId, RouteEpoch = route.RouteEpoch, Input = input }, InternalFieldPacketId.ForwardMoveInput, token);
    }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:50-54`*

감싸는 값 중 `AdmissionId`와 `RouteEpoch`는 위에서 말했듯 **Gateway가 기억하는 값**(`TryGetRoute`)이다. 클라이언트의 패킷에는 없다. 활성 입장이 없거나 링크가 끊겨 있으면 `false`를 돌려주는데, 호출한 쪽이 결과를 보지 않으므로 **그 입력은 조용히 사라진다.** 이동은 50ms 뒤에 다음 입력이 오므로 한 건이 사라지는 것은 괜찮다는 판단이다.

링크는 Gateway와 Field 사이의 TCP 연결 하나(맵·채널마다 하나)이고 보내는 쪽에 자물쇠(`SemaphoreSlim`)가 있다(`Link.SendAsync`, 268~275행). 같은 세션의 입력이 이 자물쇠를 순서대로 지나가므로 보통 보낸 순서대로 도착한다. 다만 `SemaphoreSlim`이 대기 순서를 보장한다고 **문서화되어 있지는 않다.** 순서가 뒤집혀도 다음 절의 순번 검사가 오래된 쪽을 버리므로 안전망은 이중이다.

Field는 링크마다 수신 루프 하나가 프레임을 읽는다.

```csharp
            if (packetId == (ushort)InternalFieldPacketId.ForwardMoveInput)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardMoveInput>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 큐에 넣고 바로 다음 패킷을 읽는다. 여기서 기다리면 한 맵의 입력 처리량이
                // 게임 루프 주기(초당 20건)에 묶인다(docs/performance-baseline.md 4.1).
                _runtime.QueueMove(session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId, forwarded.RouteEpoch, forwarded.Input);
                continue;
            }
```
*`FieldServer/Networking/FieldGameServer.cs:97-105`*

- **⑥ 100행** 두 가지만 본다. `RouteEpoch`가 0 이하이거나 `AdmissionId`가 32자 16진수(`"N"` 형식)의 GUID가 아니면 버린다. 이 값들은 Gateway가 만든 것이라 정상이면 항상 통과하지만, **내부 링크의 입력도 믿지 않고** 형식을 확인한다. 신뢰 경계는 프로세스 사이에도 있다는 10장의 원칙이 여기서도 이어진다.
- **101~103행** `QueueMove`를 부르고 **바로 다음 프레임을 읽으러 간다.** 주석이 이유를 적는다. 여기서 기다리면 한 맵의 입력 처리량이 게임 루프 주기(초당 20건)에 묶인다. 예전에는 실제로 그랬고 성능 기준선 문서 4.1절에 그 측정이 있다.

`QueueMove`는 일감을 큐에 넣고 돌아온다.

```csharp
    /// <summary>
    /// 이동 입력을 게임 루프에 넣고 바로 돌아온다.
    ///
    /// 예전에는 수신 루프가 입력 하나를 넣고 게임 루프가 처리해 줄 때까지 기다렸다. 그래서 한 틱에
    /// 입력 하나, 곧 맵 전체가 초당 20건이라는 상한이 생겼다(docs/performance-baseline.md 4.1).
    /// 이동 입력에는 돌려줄 답이 없으므로 기다릴 이유도 없다.
    ///
    /// 검증(주인 Gateway·세션·route epoch)은 큐에 넣은 일감 안에서 루프 스레드가 한다.
    /// 시각은 받은 순간의 것을 그대로 들고 들어간다 — 입력 빈도 제한이 처리 시각이 아니라
    /// 도착 시각으로 판정되어야 하기 때문이다.
    /// </summary>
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
*`FieldServer/World/FieldRuntime.cs:110-131`*

- **⑦ 123행** 큐가 `MaxPendingCommands`(8,192)에 닿으면 **받지 않고** 거절 지표(`ReportRejected`)만 올린다. 입력이 폭주해도 큐가 한없이 자라 메모리를 먹지 않게 하는 **배압**이다(26장). 이동 입력은 일부 잃어도 다음 것이 오므로 거절이 안전하다.
- **124행** 시각은 **받은 순간**의 것을 들고 들어간다. 주석: "입력 빈도 제한이 처리 시각이 아니라 도착 시각으로 판정되어야 하기 때문이다." 게임 루프가 밀려 일감이 한꺼번에 실행되더라도 각 입력의 도착 시각은 그대로여야 1초 창 판정이 공정하다.
- **⑧ 127~128행** 일감 안에서 **게임 루프 스레드**가 입력의 주인을 확인한다. 이 입장(`admissionId`)이 월드에 있고, 입장의 Gateway 인스턴스·세션 ID·`RouteEpoch`가 링크에서 온 값과 모두 같아야 한다. 하나라도 다르면 조용히 버린다. 입장이 끝났거나 다른 Gateway로 인계된 뒤에 늦게 도착한 입력이 새 주인의 캐릭터를 움직이지 못하게 한다.
- **129행** 통과하면 `_world.ApplyMove`다.

일감은 큐에 들어가 있다가 **다음 틱의 맨 앞**에서 실행된다. 12장에서 본 `RunTick`이다.

```csharp
        var processedCommands = 0;
        while (_commands.TryDequeue(out var command)) { RunCommand(command); processedCommands++; }
        _world.Tick(_time.GetTimestamp());
```
*`FieldServer/World/FieldRuntime.cs:1324-1326`*

큐를 전부 비우고(`while`) 곧바로 `_world.Tick`을 부른다. 입력은 평균 25ms, 최대 50ms 큐에서 기다린다(12장). 같은 틱 안에 같은 플레이어의 입력이 여럿이면 **도착한 순서대로** 모두 실행되고 마지막 것이 방향으로 남는다. 5개를 한 틱에 넣고 `Tick`을 한 번 돌리면 이동 거리는 12픽셀이다(실습 3에서 확인). **이동 거리는 입력의 수가 아니라 틱의 수에 비례한다.** 이 한 문장이 속도 핵을 막는 핵심이다. 입력을 아무리 빨리 보내도 빨리 걷지 못한다.

### 14.4.4 `SetInput`: 순번과 빈도

`ApplyMove`는 `PlayerState.SetInput`에 위임한다.

```csharp
    public void ApplyMove(string admissionId, MoveInput input, long timestamp)
    {
        if (TryGet(admissionId, out var player)) player.SetInput(input, timestamp);
    }
```
*`FieldServer/World/FieldWorld.cs:63-66`*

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

12장에서 한 번 훑은 함수를 이번에는 **검사 순서와 그 결과**에 초점을 두고 다시 읽는다.

1. **⑨ 136행, 거절 조건 다섯 가지.** 죽었거나(`Dead`), 이동이 막혔거나(`MovementBlocked`), 맵 전이 중이거나(`Transferring`), 방향이 -1~1 밖이거나, 순번이 **이미 받은 마지막 순번 이하**이면 `false`다. 순번은 **엄격히 증가**해야 한다. 같은 순번의 재전송도, 더 작은 순번도 버린다.
2. **이 거절들은 빈도 계수보다 먼저 일어나서 계수에 들어가지 않는다.** 오래된 순번을 100개 보내도 `_inputCount`는 오르지 않고 `MovementBlocked`도 되지 않는다(실습 5에서 확인). 순번 검사에 걸린 패킷은 이미 Gateway의 속도 제한(초당 30)을 통과한 것이므로 이 정도는 감당한다는 뜻이다.
3. **137행, 1초 창.** `_inputWindowStart`로부터 1초가 지나면 창을 새로 열고 계수를 0으로 되돌린다. 고정 창(fixed window)이라 **창 경계 양쪽에서 30개씩, 거의 동시에 60개**가 통과할 수 있다. 정상 클라이언트(초당 20건)에는 문제가 없고, 이 정도 부정확함은 이 용도에서 허용한 것이다.
4. **⑩ 138~142행, 31번째부터 거절하고 위반을 센다.** 이 위반은 **창이 바뀌어도 사라지지 않는다**(`_inputViolations`는 세션이 끝날 때까지 누적). **거절된 입력 한 건이 위반 한 번**이다. 세 번째 위반에서 `MovementBlocked`가 켜진다. 즉 1초 안에 **33개**를 받으면 이 플레이어는 막힌다.
5. **143~145행, 통과하면 방향과 시각을 기록한다.** 시각 `LastInputTimestamp`는 14.4.3절에서 본 **도착 시각**이다. 입력 유효기간(250ms)이 이 값을 쓴다. `Facing`은 방향에서 바라보는 각도 1바이트를 만든다(멈추면 마지막 방향을 유지). `Anomalies.RecordInput`은 입력 간격을 관찰해 매크로 의심 신호를 만든다([34장](../part7-operations/ch34-security-cheat.md)).

이 규칙을 직접 시험한 결과다(`PlayerState.SetInput`을 호출하는 스크래치 프로그램, 실습 5).

| 시험 | 결과 |
| --- | --- |
| 한 순간에 30개 | 30개 모두 수락, 차단 아님 |
| 한 순간에 31·32개 | 30개 수락, 차단 아님(위반 1, 2번) |
| 한 순간에 33개 | 30개 수락, **차단됨**(위반 3번) |
| 31개짜리 폭주를 **한 시간 간격**으로 3번 | 세 번째에 **차단됨** |
| 오래된 순번 100개 | 전부 거절, 차단 아님 |
| 순번 `uint.MaxValue` 한 번, 그 뒤 11 | 앞은 수락, 뒤는 거절 |
| 방향 (2, 0) / (-1, -1) | 거절 / 수락 |

넷째와 여섯째 줄이 14.6절의 약점이다. 넷째는 **폭주가 몇 시간 간격이어도 누적**된다는 것이고, 여섯째는 클라이언트가 자기 순번을 `uint.MaxValue`로 올리면 **그 세션은 더는 움직일 수 없다**는 것이다(남에게 해는 없고 자기만 손해다).

플레이어의 입력 상태를 상태도로 그리면 이렇다.

```mermaid
stateDiagram-v2
  [*] --> 정지
  정지 --> 이동중: 방향이 (0,0)이 아닌 입력
  이동중 --> 이동중: 새 입력(마지막 입력 시각 갱신)
  이동중 --> 정지: 방향 (0,0) 입력
  이동중 --> 정지: 250ms 동안 입력 없음
  정지 --> 이동차단: 위반 3번
  이동중 --> 이동차단: 위반 3번
  이동차단 --> [*]: 세션이 끝나야 풀림
```

`이동차단`에서 돌아오는 화살표는 **없다.** `MovementBlocked`를 `false`로 되돌리는 코드가 저장소에 없다(`grep`으로 확인). 이 플래그는 위의 입력 위반 말고 **저장 실패가 10초 이상 이어질 때**(`PlayerState.SaveFailed`)도 켜진다. 이동이 막힌 클라이언트에게 알려 주는 패킷도 없다. 클라이언트는 입력을 계속 보내고 서버는 계속 무시한다. 이 거친 정책은 14.6절에 약점으로 적었다.

### 14.4.5 틱의 이동 식: 속도, 거리, 입력 유효기간

입력이 방향으로 남았으면 `FieldWorld.Tick`이 매 틱 위치를 옮긴다. 먼저 상수 둘이다.

```csharp
{
    /// <summary>Field 게임 루프의 주기. NPC 이동 거리 계산도 이 값을 쓴다.</summary>
    public static readonly TimeSpan TickPeriod = TimeSpan.FromMilliseconds(50);

    // 입력이 끊긴 뒤 관성으로 움직이는 시간. 경과 시간이라 단조 증가 눈금으로 잰다.
    private static readonly TimeSpan InputExpiry = TimeSpan.FromMilliseconds(250);
```
*`FieldServer/World/FieldWorld.cs:8-13`*

그리고 플레이어 하나를 옮기는 부분이다. 12장에서 틱 전체의 한 단계로 봤던 것을 이번에는 **이동만** 풀어 쓴다.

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

```mermaid
flowchart TD
  S(["틱마다 플레이어 한 명"]) --> A{"죽었는가?"}
  A -->|예| Z(["이번 틱 이동 없음"])
  A -->|아니오| B{"마지막 입력 도착 후<br/>250ms를 넘었는가?"}
  B -->|예| Z
  B -->|아니오| C{"방향이 (0, 0)인가?"}
  C -->|예| Z
  C -->|아니오| D["거리 = 속도 x 0.05초<br/>x (1 + 버프%) x 대각선 보정"]
  D --> E{"X만 옮긴 점이<br/>서 있을 수 있나?"}
  E -->|예| E1["X 확정"]
  E -->|아니오| E2["X 유지"]
  E1 --> F{"새 X 기준으로 Y만 옮긴 점이<br/>서 있을 수 있나?"}
  E2 --> F
  F -->|예| F1["Y 확정"]
  F -->|아니오| F2["Y 유지"]
```

**거리의 식**(105행)은 세 인자의 곱이다.

- **`player.MoveSpeed`** 초당 픽셀 속도. 능력치 표(`class_stat.csv`)에서 직업·레벨로 온다. 이 저장소의 값은 전사 240, 마법사 250, 궁수 260이다(레벨에 따라 바뀌지 않는다). 표를 아직 읽지 못한 짧은 구간에는 `StatCatalog.Fallback`의 240을 쓰지만 그 구간의 Field는 입장을 받지 않는다. 어떤 값이든 `PlayerState.MoveSpeed`가 0~640으로 묶는다. 클라이언트가 **말하는 값이 아니다.**
- **`TickPeriod.TotalSeconds`** 0.05. 틱 길이는 상수다. **실제로 흐른 시간은 곱하지 않는다.** 서버가 틱을 놓쳐도 한 틱에 가는 거리는 같다(12장).
- **`1 + 버프%/100`** 이동 속도 버프. 마법사의 `신속`이 +50, 공용(`ClassCode` 255)인 `질주`가 +35다(`skill.csv`의 `BuffKind=2`). 버프는 종류마다 한 개만 걸린다.

**`scale`**(103행)은 대각선 보정이다. 대각선으로 갈 때 두 축 방향으로 각각 한 걸음씩 가면 실제 이동 거리는 `√2` 배라서 직선보다 41% 빨라진다. 그래서 두 방향이 모두 0이 아니면 `1/√2 ≈ 0.7071`을 곱한다. 이 보정은 **클라이언트의 예측에도 똑같이** 들어 있어야 한다(`FieldScene.ApplyInput`의 `0.70710678f`).

| 직업 | 속도(px/s) | 한 틱 직선(px) | 한 틱 대각선(px) | 한 틱 직선, 버프 +50%(px) |
| --- | ---: | ---: | ---: | ---: |
| 전사 | 240 | 12 | 8.485 | 18 |
| 마법사 | 250 | 12.5 | 8.839 | 18.75 |
| 궁수 | 260 | 13 | 9.192 | 19.5 |

*(위 표는 식에서 계산한 값이다. 대각선 8.485는 `FieldWorldTickTests`의 `Diagonal` 상수와 같고, 한 틱 12와 13은 실습 3에서 실행해 확인했다. 실제 버프는 직업별로 다른 스킬이라 +50%를 모든 직업에 거는 조합은 데이터에 없다. 식을 보이려고 쓴 값이다.)*

**입력 유효기간**(102행)도 읽어 둘 만하다. 마지막 입력의 **도착 시각**으로부터 250ms가 지나면 방향이 남아 있어도 움직이지 않는다. 왜 있는가? 클라이언트가 "멈춘다"는 `(0, 0)` 입력을 보냈는데 그 패킷이 사라졌다고 하자. 유효기간이 없으면 캐릭터가 **마지막 방향으로 영원히** 걷는다. 250ms는 입력 주기(50ms)의 5배라서 패킷이 한두 개 늦거나 사라져도 끊기지 않고, 입력이 끊기면 최대 0.25초 안에 멈춘다. 직접 실행해 보면 입력을 한 번 받은 플레이어는 **6틱, 72픽셀**을 가고 멈췄다(`t+0ms`부터 `t+250ms`까지 6번 이동, 실습 3). 250ms에 도착한 틱까지 움직이는 이유는 비교가 `>`(초과)이기 때문이다. `FieldWorldTickTests.Tick_입력이_250ms를_넘게_끊기면_멈춘다`가 250ms와 251ms의 경계를 고정한다.

이 틱 이동이 12장과 겹치는 부분(틱 전체의 순서, 틱이 밀릴 때의 정책, 두 시간축의 이야기)은 [12장](ch12-tick-loop.md)에 있다. 이 장의 관심은 그 안의 `IsWalkable` 두 줄이다.

---
### 14.4.6 축 분리 충돌: 왜 X와 Y를 따로 보는가

이동 식의 마지막 두 줄이 이 장의 가장 중요한 코드다.

```csharp
            var x = player.X + player.DirectionX * distance;
            var y = player.Y + player.DirectionY * distance;
            if (MapCatalog.IsWalkable(player.MapId, x, player.Y)) player.MoveTo(x, player.Y);
            if (MapCatalog.IsWalkable(player.MapId, player.X, y)) player.MoveTo(player.X, y);
```
*`FieldServer/World/FieldWorld.cs:106-109`*

`x`와 `y`는 이번 틱에 가려는 도착점의 각 성분이다. 보통은 한 번에 `(x, y)`를 검사하는 쪽이 자연스럽다. "도착점이 서 있을 수 있는 곳이면 가고 아니면 안 간다". 이 서버는 그러지 않고 **두 번에 나눠** 묻는다. X만 옮긴 점을 묻고(108행), 되면 X를 확정한 다음 **그 X를 기준으로** Y만 옮긴 점을 묻는다(109행). 109행의 `player.X`는 108행이 방금 확정했을 수도 있는 값이다.

둘의 차이는 **벽에 비스듬히 부딪힐 때** 나타난다. 아래 그림은 같은 입력(오른쪽 아래 대각선)을 두 방식으로 처리한 것이다. 오른쪽의 두 열은 벽이다. 걸음은 그림을 위해 과장했다.

![한 번에 검사하면 벽에 붙어 서고, 축을 나눠 검사하면 벽을 따라 미끄러지는 애니메이션](../images/ch14-axis-separation.svg)

- **A. 도착점 하나만 검사하는 방식(가정).** 벽에 닿는 틱에서 도착점 `(4.0, 3.8)`이 벽이라 이동을 **통째로 취소**한다. 방향 키를 계속 누르고 있어도 **제자리**다. 벽에 걸려 꼼짝도 못 하는 느낌이 된다.
- **B. 축을 나눠 검사하는 방식(이 서버).** 같은 틱에서 X 시도만 벽이라 취소하고(✗), Y 시도는 통과해서 확정한다(✓). 캐릭터는 벽을 따라 **아래로 미끄러진다.** 사람이 벽에 몸을 대고 걸을 때의 직관과 맞는다.

미끄러지는 방향이 벽에 평행한 것은 우연이 아니다. 벽이 세로이면 X 성분이 막히고 Y 성분은 벽과 평행이라 막히지 않는다. 벽이 가로이면 반대다. **어떤 축 정렬 벽이든 막힌 성분만 사라지고 남은 성분이 벽을 따라간다.** 격자 맵의 벽은 모두 축 정렬이라(칸 단위) 이 방식이 그대로 통한다.

이 식이 싸다는 점도 중요하다. 틱마다 움직이는 플레이어 한 명이 `IsWalkable`을 **최대 두 번** 부른다(배열 읽기 두 번). 충돌 해결에 반복 계산이나 되돌림이 없다.

같은 식이 **클라이언트에도 똑같이** 있어야 한다. `FieldScene.ApplyInput`이 같은 순서(먼저 X, 다음에 Y)로 같은 판정을 한다(`TestClient/Scenes/FieldScene.cs:581-590`).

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

주석이 요점을 말한다. "축을 나눠 판정하는 것까지 서버와 같다." 순서까지 같아야 하는 이유는 어느 쪽을 먼저 보느냐에 따라 **모서리 근처에서 결과가 달라질 수 있기** 때문이다. 이 일치가 깨지면 15장의 보정이 매번 끼어들어 캐릭터가 떨린다.

### 14.4.7 벽 슬라이딩의 세부: 모서리, 속도, 남는 틈

식은 단순하지만 몇 가지 세부가 있다. 직접 실행해 본 것과 코드에서 도출한 것을 구분해 적는다.

**① 대각선으로 벽을 따라 미끄러질 때는 직선 속도의 0.707배다.** 막힌 축의 성분이 사라지지만 `scale`(0.7071)은 이미 곱해져 있다. 맵 1의 강가 (3455, 1312)에서 오른쪽 아래(`(1, 1)`)를 누르면 X는 3455에 머물고 Y만 틱마다 **8.485**씩 늘었다(1320.485, 1328.970, 1337.456, 1345.941). 벽을 따라 내려가는 속도가 아래 방향 직선(12)보다 느리다. 사람 눈에는 자연스럽고, 클라이언트도 같은 식이라 어긋나지 않는다. `FieldWorldTickTests.Tick_막힌_축만_멈추고_다른_축은_움직인다`가 같은 위치에서 이 동작을 고정한다.

**② 벽 앞에서 한 걸음 미만의 틈이 남는다.** 도착점이 막혔으면 취소할 뿐 "벽에 닿을 때까지만 가는" 보정은 없다. (3440, 1312)에서 오른쪽으로 걸으면 첫 틱에 3452로 간 뒤, 다음 도착점 3464가 물 칸(3456부터)이라 **3452에서 영구히 멈춘다.** 물 경계까지 4픽셀이 남는다(실습 3). 걸음이 12픽셀이므로 틈은 0~11.99픽셀이다. 서버와 클라이언트가 같은 식이라 그림에서 일관되고, 틈이 한 걸음보다 작아 눈에 띄지 않는다.

**③ 홑 모서리를 스친다.** 칸 하나만 막힌 바깥 모서리를 대각선으로 지나갈 때는 이렇게 된다(코드에서 도출). 도착 칸이 막힌 대각선 칸이어도 **옆 칸 둘이 열려 있으면** X 시도는 옆 칸으로 통과하고, 그다음 Y 시도는 (새 X, 새 Y)가 막힌 칸이므로 취소된다. 결과는 X로만 이동이다. 모서리에 걸려 멈추지 않고 비껴 간다.

**④ 두 칸이 대각선으로 맞닿은 틈은 지나가지 못한다.** 막힌 칸 둘이 모서리만 맞대고 있고 그 사이로 비스듬히 지나가려 하면, X 시도와 Y 시도가 각각 막힌 칸이라 둘 다 취소된다. 직접 실행해 봤다. 칸 (3, 2)와 (2, 3)이 막히고 그 사이 대각선 틈으로 (1, 1) 입력을 넣으면 캐릭터는 틈 앞 칸 (2, 2) 안의 (189.34, 189.34)에서 멈췄다(실습 4). **점이 대각선 틈을 빠져나가는 일은 없다.** 칸 경계를 가르는 한 점은 두 축 중 하나로만 칸을 바꾸기 때문이다.

> **참고: 다른 충돌 방식.** 이 서버는 캐릭터를 **크기 없는 점**으로 보고 **정렬된 칸 격자**에서 판정하며, 막히면 **이동을 취소**한다. 상용 게임에서는 캐릭터에 반지름이나 사각 몸체(AABB)를 주고, 겹쳤다면 **겹친 만큼 밀어내거나**(침투 해소), 이동 선분이 지나는 칸을 전부 훑거나(스윕 검사), 내비게이션 메시 위를 걷게 한다. 이 서버의 방식은 가장 싸고 단순한 쪽이며, 대가는 14.6절에 적었다.

### 14.4.8 경계 처리: 맵 밖과 입장 위치

맵 가장자리는 두 겹으로 지킨다.

1. **데이터**: 맵 파일이 가장자리를 벽(`X`)이나 절벽(`C`)으로 둘러싼다. 맵 2의 맨 위 두 줄이 모두 `X`인 것이 앞 14.3.1절의 JSON에 있다. 정상적인 맵에서는 캐릭터가 가장자리에 닿기 전에 벽에서 멈춘다.
2. **코드**: 설령 맵 파일이 가장자리를 비워 뒀어도 `IsTileWalkable`이 `InBounds`를 먼저 보므로 맵 밖은 **항상 막힌 칸**이다(14.3.4절). 맵 밖은 `TileAt`이 `Cliff`를 돌려주는 것과 같은 생각이다. 데이터의 실수를 코드가 막아 준다.

그 덕에 `FieldWorld.Tick`에는 **경계를 위한 별도 코드가 없다.** 맵 밖으로 나가는 도착점은 `IsWalkable`이 거짓을 돌려주면 끝이다. 직접 확인했다. 맵 1에서 `IsWalkable(1, -1, 896)`은 거짓, `(0, 896)`도 거짓(0번 칸이 절벽 `C`), `(6399.99, 896)`도 거짓(99번 칸이 절벽)이고 `(6400, 896)`은 맵 밖이라 거짓이다. 맵 1은 가장자리가 절벽으로 둘러져 있어서 마지막 두 값은 `Blocked`가 먼저 답한 것이다. 맵 밖 판정만 따로 확인하는 단위 테스트는 `IsWalkable_맵_경계_밖은_설_수_없다`다.

경계는 **움직임**뿐 아니라 **입장**에서도 문제다. 캐릭터는 저장된 위치로 다시 입장한다. 그 사이에 맵 자료가 바뀌어 그 위치가 막힌 칸이 되었다면? `AdmissionRegistry`가 입장을 받을 때 처리한다.

```csharp
            if (runtime.MapId != request.MapId) return CreateResponse(FieldAdmissionResult.InvalidRequest, request, runtime);
            // 맵 자료가 바뀌어 저장된 위치가 막히면 그 맵의 기본 Spawn으로 보정해 입장시킨다.
            if (!MapCatalog.IsWalkable(runtime.MapId, runtime.PositionX, runtime.PositionY) && MapCatalog.TryGet(runtime.MapId, out var map))
            {
                runtime.PositionX = map.SpawnX;
                runtime.PositionY = map.SpawnY;
            }

            if (!MapCatalog.IsWalkable(runtime.MapId, runtime.PositionX, runtime.PositionY)
                || !_world.TryAdd(request, runtime) || !_world.TryGet(request.AdmissionId, out var player))
                return CreateResponse(FieldAdmissionResult.InvalidRequest, request, runtime);
```
*`FieldServer/AdmissionRegistry.cs:69-79`*

- **70~75행** 저장된 위치가 막혔으면 그 맵의 **기본 Spawn으로 보정해** 입장시킨다. 로그인 못 하는 쪽이 아니라 **살려서 들이는 쪽**으로 틀린다.
- **77~79행** 보정한 위치마저 막혀 있으면(맵 자료의 Spawn이 잘못된 경우) `InvalidRequest`로 거절한다. 이때는 어쩔 방법이 없다.

이 두 줄이 14.3.5절에서 본 "Spawn 검증이 로드 시점에 없다"는 약점의 **마지막 방어선**이다. 같은 `MapCatalog.IsWalkable`로 NPC의 순찰 지점도 판정한다(`FieldServer/World/FieldNpc.cs:55`, `NPCServer/Simulation/NpcState.cs:29`). 플레이어·NPC·클라이언트가 한 함수를 쓰므로 "NPC는 서는데 플레이어는 못 서는 칸"이 없다.

### 14.4.9 터널링: 한 걸음이 칸보다 커지면

14.4.6절의 식은 **도착점 한 곳**만 검사한다. 출발점과 도착점 사이의 칸은 보지 않는다. 걸음이 칸(64픽셀)보다 훨씬 작을 때만 이것으로 충분하다. 걸음이 벽의 두께보다 크면 한 틱에 벽 안의 어느 점에도 내리지 않고 **벽 반대편에 도착**할 수 있다. 이를 **터널링**이라 한다.

![걸음이 12, 64, 100픽셀일 때 두께 64픽셀 벽을 만나는 모습](../images/ch14-tunneling.svg)

계산은 이렇다. 벽의 두께가 가장 얇을 때(한 칸, 64픽셀)도 걸음이 **64픽셀 이하**이면 어느 출발 위치에서도 벽 안에 도착하거나 벽 앞에 머문다. 도착점이 칸 경계 사이에 끼어 벽을 건너뛰려면 걸음이 벽 두께보다 **커야** 한다. 걸음 = 속도 x 0.05초이므로 64픽셀은 **속도 1,280px/s**다. 전사의 240px/s의 5.3배다.

직접 실행했다. 한 칸 두께의 세로 벽이 있는 작은 맵을 만들고(실습 4), 속도를 바꿔 가며 벽 왼쪽 64곳(1픽셀 간격)에서 출발해 오른쪽으로 400틱 걸었다. 벽을 건넌 출발 위치의 수다.

| 속도(px/s) | 걸음(px) | 벽을 건넌 출발 위치(64곳 중) |
| ---: | ---: | ---: |
| 240 | 12 | 0 |
| 260 | 13 | 0 |
| 390 | 19.5 | 0 |
| 1,000 | 50 | 0 |
| 1,280 | 64 | 0 |
| 1,300 | 65 | 1 |
| 2,000 | 100 | 12 |
| 3,000 | 150 | 12 |

예측대로 **64픽셀까지는 한 곳도 못 건너고**, 65픽셀부터 출발 위치에 따라 건너는 곳이 생긴다. 건너는 출발 위치의 수는 걸음에 비례해 늘지 않는다(100과 150이 같은 12곳이다). 위치가 틱마다 걸음 단위로 이동하므로 벽 앞에서의 **칸 경계에 대한 나머지(위상)**가 건너뛸 수 있는지를 정하기 때문이다.

그렇다면 이 서버에서 걸음이 실제로 얼마나 커질 수 있는가. 걸음의 인자는 세 개다. **속도 표**의 값(`class_stat.csv`, 최대 260), **이동 속도 버프**(`skill.csv`의 `BuffKind=2`: +50과 +35, 버프는 종류마다 한 개만 걸림), **방향 값**(-1, 0, 1). 현재 자료로는 최대가 마법사의 `신속`(250 x 1.5 x 0.05 = 18.75px)이다. 64픽셀까지 3배 이상 여유가 있다.

이 장을 처음 쓸 때는 **여유가 코드로 보장되지 않는다**는 점이 문제였다. 세 인자에 상한을 거는 코드가 없었고, 기획자가 버프 값을 2,000으로 쓰면 서버가 벽을 건너뛰게 될 수 있었다. 이 가운데 **이동 속도 버프는 저장소에서 막았다.** 공유 상수 `SharedWorld/SkillBuffLimits.cs`가 이동 속도 버프를 100%, 방어를 100%, 공격력을 300%로 묶는다. 두 곳이 같은 상수를 쓴다. 하나는 오프라인 검증(`GameDataSet.Validate`)이 `skill.csv`의 `BuffValue`가 0~상한을 벗어나면 오류로 거절하는 것이고(23장), 다른 하나는 Field의 `PlayerState.ApplyBuff`가 표가 어떻게 들어오든 값을 `Math.Clamp`로 한 번 더 묶는 것이다. 그래서 버프가 걸린 걸음은 가장 빠른 궁수 기준으로도 260 x 2 x 0.05 = **26픽셀**을 넘지 못한다.

남은 틈이던 두 가지 중 **직업 기본 속도는 막았다.** `class_stat.csv`와 `npc_spawn.csv`의 `MoveSpeed`는 `SharedWorld/MovementLimits.MaxSpeedPerSecond`(640px/s)를 넘으면 `--validate`가 거절한다. 640은 버프 없이 한 틱 32px이고 이동 속도 버프가 최대(+100%)여도 64px, 곧 벽 한 칸을 넘지 않는 값이다. 검증을 거치지 않고 DB에 직접 들어간 값에도 `PlayerState.MoveSpeed`·`FieldNpc`·`NpcState`가 `Math.Clamp`로 한 번 더 묶는다. 남은 하나는 `FieldWorld.Tick`이 걸음을 조각내지 않고 도착점만 검사한다는 것(서브스텝 없음)이다. 즉 지금의 방어는 "속도와 버프를 각각 묶어 한 걸음이 64px을 넘지 못하게 한다"까지다.

세 번째 인자인 **방향 값**은 코드가 막고 있다. 이것이 14.4.2절의 ⑤번과 14.4.4절의 ⑨번에서 **두 번** 방향 범위를 검사하는 이유다. `DirectionX`가 `sbyte`라서 127까지 올 수 있고, 걸음에 곱해진다(`player.X + player.DirectionX * distance`). 검사가 없다면 `DirectionX = 127`인 입력 하나가 한 틱에 12 x 127 = **1,524픽셀**을 가고, 어떤 벽이든 건넌다. 방향 범위 검사는 **단순한 입력 검증이 아니라 터널링 방어선**이다. Gateway가 한 번, Field가 한 번 보는 것은 한 곳이 뚫려도(예를 들어 Gateway를 거치지 않는 경로가 생겨도) 다른 한 곳이 막아 주도록 일부러 겹친 것이다.

### 14.4.10 결과가 나가는 길

이동한 위치는 세 곳으로 흘러간다.

1. **`MoveTo`**: `X`, `Y`를 갱신하고 `Dirty = true`를 켠다(`PlayerState.cs:149`). `Dirty`는 다음 주기 저장(5초)이 이 캐릭터의 위치를 DB에 쓰게 한다(18장).
2. **공간 격자**: `Tick`의 마지막 줄이 위치가 확정된 뒤에 `_playerGrid.Place`로 섹터 소속을 갱신한다(`FieldWorld.cs:113`). 시야 계산이 이 격자를 쓴다(16장).
3. **시야 패킷**: 두 틱에 한 번 `EntityDelta`가 나가고, 그 안에 **자기 위치와 마지막으로 처리한 입력 순번**이 들어 있다.

```csharp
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
```
*`FieldServer/World/AoiPublisher.cs:199-209`*

`LastProcessedInputSequence = viewer.LastInputSequence`, `SelfX`, `SelfY`가 클라이언트 예측 보정의 재료다. 클라이언트는 "서버가 내 몇 번 입력까지 반영해서 지금 (SelfX, SelfY)에 두었다"를 받아 그 순번까지의 입력을 버리고 서버 위치에서 나머지 입력을 다시 적용한다. 이 한 쌍이 [15장](ch15-client-prediction.md)의 입구다. 바로 위 주석이 "바뀐 것이 없어도 한 통은 반드시 보낸다"고 적은 것도 이 때문이다. 입력 순번을 돌려주는 통로가 끊기면 클라이언트가 보정할 수 없다.

---

## 14.5 실패했을 때 일어나는 일: 이동 입력 위조 방어

이동 입력은 클라이언트가 만드는 **가장 많은 패킷**이라 가장 먼저 공격받는다. 이 서버의 방어는 하나의 큰 검사가 아니라 **작은 구조 선택과 얕은 검사의 겹**이다. 먼저 공격별로 어디에서 막히는지를 표로 모은다.

| 공격·실수 | 어디에서 막히나 | 막힌 결과 |
| --- | --- | --- |
| **좌표를 보내 순간 이동** | `MoveInput`에 좌표 필드가 없다 | 보낼 방법이 없다 |
| **시각을 조작해 빨리 걷기** | 시각 필드가 없다. 서버가 **도착 시각**을 쓴다(`QueueMove` 124행) | 보낼 방법이 없다 |
| **입력을 빨리·많이 보내 빨리 걷기** | 이동은 입력 수가 아니라 **틱 수에 비례**한다(14.4.3절) | 속도가 늘지 않는다. 넘치면 ②·⑩에서 버려지거나 막힌다 |
| **방향에 큰 값을 넣어 한 걸음을 키우기** | Gateway ⑤, Field ⑨ 두 곳의 범위 검사 | 입력이 버려진다 |
| **벽 통과** | 판정은 서버의 `IsWalkable`. 클라이언트가 주는 정보가 없다 | 이동이 취소된다 |
| **오래된·중복 입력 재생** | `Sequence`가 엄격히 증가해야 한다(⑨) | 거절된다(위반으로 세지 않음) |
| **남의 캐릭터를 움직이는 입력** | 패킷에 대상 필드가 없다. `AdmissionId`·세션은 **Gateway가 기억하는 값**(③, `TryGetRoute`)이고 Field가 4중으로 대조한다(⑧) | 대상이 될 수 없다 |
| **로그인·입장 전, 입장 후 오래된 세션의 입력** | Gateway ③의 활성 입장 검사와 Field ⑧의 일치 검사 | 조용히 버려진다 |
| **내부 전용 ID로 위조한 패킷** | `PacketDispatcher` ① | 세션을 끊는다 |
| **깨진 바이트열** | `MemoryPack` 예외 → `PacketDispatcher.Run`의 `catch` | 세션을 끊는다 |
| **패킷 폭주** | Gateway 버킷 ②(초당 30, 60초 안 위반 200회 종료), Field ⑩(1초 30개, 위반 3번에 이동 차단) | 버려지거나 끊기거나 이동이 막힌다 |
| **큐 폭주(여러 세션)** | `QueueMove` ⑦(8,192) | 거절되고 지표가 오른다 |
| **사람처럼 보이는 매크로** | 구조적으로 막을 수 없다. `AnomalyWatch`가 입력 간격을 **관찰만** 한다 | 신호만 남긴다([34장](../part7-operations/ch34-security-cheat.md)) |

앞의 여섯 줄이 이 장의 핵심 설계다. **막는 것이 아니라 말할 수 없게 만든다.** 좌표와 시각은 패킷에서 아예 뺐고(권위 서버, 2장), 대상 식별자는 서버가 기억한다. 검사로 막는 것은 나머지다. 범위 검사, 순번, 빈도 같은 것이다. 검사로 막으려면 빠뜨린 한 줄이 곧 구멍이지만, 없는 필드는 빠뜨릴 수가 없다.

### 14.5.1 정상 사용자가 막힐 수 있는 길

방어에서 흔히 놓치는 쪽은 **정상 사용자를 공격자로 오인하는 경로**다. 이 장에서 코드에서 도출한 위험을 하나 적는다(실제 서버로 재현하지는 않았고, 같은 규칙을 `PlayerState.SetInput`에 직접 넣은 결과로 확인한 것이다).

모바일 접속자가 지하철에서 1.5초 동안 신호가 끊겼다고 하자. 클라이언트는 50ms마다 입력을 만들어 소켓 버퍼에 넣고, 연결이 이어지면 쌓였던 30개 안팎이 **한꺼번에** 도착한다. Gateway의 버킷은 30개까지 모아 두므로 그만큼은 통과시키고 그 뒤에는 초당 30개씩 채워 준다. 그러나 Field는 **도착 시각을 기준으로 1초 창에 30개**까지만 받는다. 쌓인 입력이 30개를 넘고 거기에 새 입력까지 섞이면 31번째부터 위반이다. 거절된 입력 **하나가 위반 하나**이므로 서너 개만 넘쳐도 `MovementBlocked`가 켜지고, 그 캐릭터는 **그 세션 동안 다시 움직이지 못한다.** 막혔다는 알림도 없다.

이 시나리오가 그대로 일어나는지는 TCP 동작과 클라이언트 구현에 달려 있어 확인하지 못했다(TestClient는 연결이 끊기면 재접속 절차로 가며 `SendMoveAsync`가 예외를 삼킨다). 그러나 서버 쪽 규칙만 보면 **짧은 정상 폭주가 위반 세 번의 원인이 될 수 있고, 그 결과가 복구 없는 영구 차단**이라는 점은 사실이다. Gateway의 토큰 버킷이 "순간 폭주는 통과시키고 지속 과부하만 막는다"를 의식해서 설계되었고(소스 주석, docs/security.md 4.2절의 "위반을 수명 내내 누적하면 오래 접속한 정상 사용자가 언젠가 끊긴다"), 같은 고민이 Field의 `SetInput`에는 적용되지 않았다. 14.6절에 약점으로 적었다.

### 14.5.2 Gateway가 죽거나 링크가 끊겼을 때

이동 입력은 돌려줄 답이 없는 가장 가벼운 패킷이라 실패 경로도 가볍다.

- **링크가 끊겼다**: `ForwardMoveAsync`가 `false`를 돌려주고 입력이 사라진다. Field는 입력이 끊긴 플레이어를 **250ms 뒤에 멈춘다**(14.4.5절). 캐릭터가 마지막 방향으로 영원히 가지 않는다.
- **Gateway가 죽었다**: Field에 입력이 오지 않으니 같다. 입장은 lease 만료로 회수된다(10장).
- **Field가 틱을 놓친다**: 이동은 틱 수 기준이라 게임이 **느려질** 뿐 위치가 어긋나지 않는다(12장). 단 입력 유효기간은 시각 기준이라 오래 밀리면 한 걸음도 못 가고 멈춘다(12장의 "두 시간축").
- **큐가 가득 찼다**: 입력을 버리고 지표만 올린다(⑦). 맵 전체에 영향을 주는 상황이라 이동만 줄이는 것이 안전하다.
- **맵 자료 버전이 다르다**: Gateway가 Field에 링크를 열 때 `GatewayHello`의 `MapDataVersion`이 다르면 Field는 **로그 없이 연결을 닫는다**(`FieldGameServer.cs:56`의 `return`). Gateway는 `Field hello was rejected.` 예외를 `LogWarning`으로 남기고 1초 뒤 다시 시도한다(`FieldGameConnectionManager.cs:150, 160, 162`). 링크가 맺히지 않으니 그 채널의 입장이 거절된다. 이 상태는 지표 `LinkStates`(링크가 맺혔는지, 0이 장애 신호)에도 나타난다. **지형이 서로 다른 두 서버가 같은 맵을 다루는 상태가 만들어지지 않는다**는 보증은 지켜지지만, 원인이 맵 버전이라는 것을 알려 주는 문구는 Field 쪽에 없다.

> **고침 (2026-10-23)**: Field가 `Gateway link rejected: map data version mismatch. Gateway=… Field=…`를 `LogError`로 남기도록 고쳤다(`FieldGameServer.cs`). Gateway가 1초마다 다시 시도하므로 불일치가 이어지는 동안 이 로그가 1초 간격으로 반복된다.

---
## 14.6 이 저장소가 단순화한 것과 못 한 것

이 절은 코드를 읽다 찾은 약점과 문서와 코드의 불일치를 모은다. 상용 서비스를 목표로 하는 저장소이므로 감추지 않고 적는다. 전체 목록은 [상용과의 거리](../../docs/production-gap.md)에 있고, 여기에는 이 장의 코드에서 직접 확인한 것만 적는다.

### 14.6.1 충돌 모델의 단순화

1. **캐릭터는 크기 없는 점이다.** `IsWalkable(x, y)`는 한 점의 칸만 본다. 캐릭터 몸의 반지름이 없어서, 점이 벽 칸에서 1픽셀 떨어진 곳까지 갈 수 있다. 그림(스프라이트)은 그 점 주위에 그려지므로 **몸의 절반이 벽 칸 위에 걸쳐 보일 수 있다.** 클라이언트가 그림을 어떻게 놓느냐에 달린 문제이고 서버에는 이 개념이 없다. 상용이라면 반지름을 가진 원이나 사각 몸체로 칸 네 개를 확인한다.
2. **플레이어끼리, 플레이어와 NPC는 충돌하지 않는다.** `FieldWorld.Tick`은 다른 엔티티를 보지 않는다. 겹쳐 설 수 있다. 이 때문에 플레이어 순회 순서가 결과에 영향을 주지 않는다는 이득이 있다(12장).
3. **지형은 통행 여부만 가진다.** 늪에는 감속이, 용암에는 피해가 있어야 이름값을 하지만 `Swamp`는 "별도 감속 규칙 없이 걸을 수 있다", `Lava`는 "피해 규칙 없이 이동만 막는다"는 주석이 붙은 채다(`TileType.cs`). 이름만 있는 지형이다.
4. **벽 앞에 한 걸음 미만의 틈이 남는다(14.4.7절).** 서버·클라이언트가 같아서 어긋나지는 않지만 벽에 딱 붙지는 못한다.
5. **걸음 크기 상한은 값으로만 지킨다(14.4.9절).** 이동 속도 버프(100%)와 직업·NPC 기본 속도(640px/s)는 표 검증과 코드의 `Clamp`가 함께 묶는다. 걸음을 조각내는 서브스텝은 없다. 방향 값의 범위(-1~1)도 코드가 지킨다.

### 14.6.2 이동 입력 정책의 약점

6. **`MovementBlocked`는 평생 누적되고 복구되지 않고 알려 주지 않는다(14.4.4절).** `_inputViolations`는 세션 수명 내내 쌓이고, 위반은 **거절된 입력 한 건마다** 올라 1초에 33개를 받으면 바로 세 번이 된다. 켜진 플래그를 끄는 코드가 없고 클라이언트에 알리는 패킷도 없다. 14.5.1절의 정상 사용자 시나리오가 이 약점의 구체적인 모습이다. Gateway의 속도 제한은 같은 문제를 의식해서 위반을 60초 창으로 세지만 Field의 `SetInput`은 아니다. 단위 테스트 `SetInput_빈도_위반이_3번_쌓이면_이동이_차단된다`는 31개짜리 폭주를 **세 창에 걸쳐** 시험해서 "위반 3번"을 "창 3번"처럼 읽게 하지만, 코드의 의미는 "거절된 입력 3건"이다. 이 테스트 이름과 문서(`docs/performance-baseline.md`의 "3회 위반 시 이동 차단")를 읽는 사람이 오해하기 쉽다.
7. **한도가 두 층에 있고, 숫자는 맞췄지만 모양은 다르다.** 이 책을 처음 쓸 때 Gateway는 초당 40(`MoveInputRatePerSecond`), Field는 1초에 30(`SetInput`)이라 Gateway를 통과한 정상 입력이 Field에서 위반이 될 수 있었다. 저장소에서 이를 고쳤다. Field의 30을 `PlayerState.MaxInputsPerSecond` 상수로 이름 붙이고 Gateway 기본값을 같은 30으로 낮췄으며, `docs/network-protocol.md` 7절도 30이 되었다. 단위 테스트(`Gateway_이동_한도는_Field_입력_한도를_넘지_않는다`)가 둘의 대소를 지킨다. 다만 두 장치는 모양이 다르다. Gateway는 가득 찬 30개를 한꺼번에 내줄 수 있는 **토큰 버킷**이고, Field는 첫 입력부터 시작하는 **1초 고정 창**이다. 오래 조용하던 클라이언트가 한 번에 몰아 보내면 한 창에서 30건을 넘기는 입력이 Gateway를 통과할 수 있어서, 숫자가 같아도 경계에서는 이론상 어긋난다. 이 추론은 코드에서 낸 것이며 재현하지 않았다.
8. **순번에 상한 개념이 없다.** 클라이언트가 `uint.MaxValue`를 한 번 보내면 그 입장은 더는 움직일 수 없다(14.4.4절의 표). 남에게 영향이 없고 자기 세션이 재입장하면 풀리지만, 의도한 보호가 아니다.
9. **입력이 유실돼도 알림이 없다.** `ForwardMoveAsync`의 결과는 아무도 보지 않아서(`false`를 버린다) 링크가 끊긴 동안의 입력은 말없이 사라진다. 이동 입력에는 맞는 선택이지만 지표가 없다.
10. **TestClient는 가만히 있어도 초당 20건을 보낸다(14.4.1절).** `(0, 0)` 입력이 곧 멈춤 신호이기도 하지만, 서 있는 접속자 수만큼 Gateway와 Field에 일이 생긴다. 변화가 있을 때와 주기적 확인에만 보내는 클라이언트도 이 서버와 맞는다(유효기간 250ms를 넘기지 않으면 된다). 성능 기준선의 "봇당 초당 약 12건"은 이동 간격 50~100ms 무작위인 부하 시험이라 이 구현과는 다른 수치다.
11. **고정 창 계수(1초)다.** 창 경계 양쪽에서 거의 동시에 60개가 통과할 수 있다. 14.4.4절에서 본 대로 용도상 허용되는 부정확함이다.

### 14.6.3 맵 자료와 로딩의 약점

12. **로드 시점 검증(14.3.5절).** `ToDefinition`은 줄 길이·글자·서비스 NPC를 보고(줄 길이 오류는 몇 번째 줄인지 말한다), 맵끼리 이어지는 자료는 `MapCatalog.Load`가 부르는 `VerifyRoutes`가 본다. 기본 Spawn과 포털 출발·도착이 걸을 수 있는 칸인지, 포털이 없는 맵을 가리키지 않는지, 도착 위치가 다시 포털 안이 아닌지다(`SharedWorld/MapCatalog.cs`). 어긋난 자료는 첫 사용 때 예외로 드러난다(아래 13번). 맵 밖에 걸친 오브젝트의 콜리전은 오류 없이 잘린다(`MapBuilder.Place`의 `if (InBounds(...))`).
13. **기동 시 미리 읽지 않는다(14.3.6절).** 맵 파일이 깨져 있어도 프로세스는 뜨고, 처음 `MapCatalog`를 쓰는 순간 터진다. 한 번 터지면 같은 예외가 계속 나온다(실습에서 같은 예외 객체가 두 번 던져지는 것을 확인했다). 헬스체크가 통과한 뒤에 첫 입장에서 실패하는 모양이 될 수 있다.
14. **`MapDataVersion` 불일치의 증상이 조용하다(14.5.2절).** Field는 로그 없이 링크를 닫고 Gateway는 일반적인 "link disconnected" 경고만 남긴다. 클라이언트는 버전이 다른 `EntityEnter`를 **조용히 무시한다**(`FieldScene.cs:980`의 `continue`). 맵을 배포할 때 서버와 클라이언트가 같이 바뀌지 않으면 클라이언트는 아무것도 안 그리는 증상으로만 드러난다.

> **고침 (2026-10-23)**: Field 로그는 위처럼 고쳤고, TestClient는 버전이 다른 `EntityEnter`를 받으면 화면 아래 안내 줄에 "서버와 맵 자료 버전이 달라 다른 캐릭터를 표시할 수 없습니다."를 10초 보인다(`FieldScene.cs`).
15. **파일 안에서 단위가 섞여 있다(14.3.1절).** `tiles`·`objects`는 칸, `spawnX/Y`·`portals`·서비스 `x/y`는 픽셀이다. 필드 이름에 단위가 없다. `spawnX = 10`이라고 쓰면 칸으로 착각한 값이 되어 거의 항상 벽 쪽으로 간다.
16. **새 지형을 넣으면 두 곳을 고쳐야 한다.** `MapDataFile.Legend`(글자)와 `TileTypeExtensions.BlocksMovement`(막음)이다. 단위 테스트(`새_지형의_파일_기호와_통행_판정이_일치한다`)가 새 지형 네 개에 대해 둘이 맞는지 본다. 열거형에 값만 더하고 둘 다 잊으면 컴파일러는 알려 주지 않는다.
17. **오브젝트 정의가 코드의 `switch`다.** 새 오브젝트 종류를 추가하려면 코드를 고치고 다시 배포해야 한다. 마지막 `_ =>` 기본값이 "한 칸 전부 막음"이라 정의를 잊으면 **막힌 오브젝트**가 생긴다. 보수적이지만, 맵 파일을 고치는 사람이 알아채려면 실제 맵에서 걸어 봐야 한다.

### 14.6.4 클라이언트와의 일치

18. **클라이언트의 예측 속도는 상수 240이다.** `FieldScene`의 `MoveSpeed = 240f`(79행)는 직업별 속도(마법사 250, 궁수 260)도, 이동 속도 버프도 모른다. 서버와 같은 식이어야 한다는 원칙(주석: "다르면 매번 보정이 일어나 캐릭터가 떨린다")과 어긋난다. 궁수는 서버에서 한 틱에 13픽셀을 가는데 클라이언트는 12로 예측한다. 실행해 보니 속도 260으로 20틱을 걸으면 서버는 260픽셀, 클라이언트 예측은 240픽셀이다(실습 3). 오차는 틱마다 1픽셀씩 쌓이고, `Reconcile`이 2픽셀을 넘으면 끌어당겨 메운다. 이 보정이 어떻게 보이는지는 [15장](ch15-client-prediction.md)이 다룬다.

### 14.6.5 문서와 코드의 불일치

| 문서 | 문서가 말하는 것 | 코드 |
| --- | --- | --- |
| `docs/client-prediction.md` | 먼저 `PlayerState.ApplyMove`를 열라고 한다 | 그런 메서드는 없다. 입력은 `FieldWorld.ApplyMove` → `PlayerState.SetInput`이고 이동 계산은 `FieldWorld.Tick`에 있다 |
| `docs/usage.md#data-pipeline` 2.3절 | 글자 표가 `G D R S F L B W C X` 열 개 | `MapDataFile.Legend`에 `V A N M`이 더 있어 14개다 |
| `docs/usage.md#data-pipeline` 2.4절 | "버전이 다른 프로세스는 서로 입장을 거절한다" | Gateway↔Field 링크 단계에서 거절되고, 클라이언트는 입장 응답이 아니라 시야 패킷에서 무시한다. 말은 맞지만 "입장 거절"로 드러나지 않는다 |
| `docs/game-loop.md` | "입력 상한 초당 30" | Field의 `SetInput` 값(`MaxInputsPerSecond`)이다. Gateway 기본값도 이제 30으로 같다(14.6.2절 7번) |
| `docs/performance-baseline.md` 73행 | "3회 위반 시 이동 차단" | 거절된 입력 3건이다. 위반은 창과 무관하게 누적된다(14.6.2절 6번) |

---

## 14.7 직접 해 보기

이 절의 결과는 두 종류다. **[실행 확인]**은 집필 중 실제로 실행해 얻은 값이고, **[도출]**은 코드에서 계산한 기대값으로 실행하지 않았다. 서버 여러 개를 띄우는 실습은 하지 않았으므로 그 부분은 [도출]이다. 집필 중 띄운 서버 프로세스는 없다(이 장의 실행은 모두 서버 포트가 필요 없는 단위 시험과 콘솔이었다).

실습 1, 3, 4, 5는 **저장소에 없는 시험 코드**를 쓴다. 저장소의 `tests/UnitTests`에 아래 파일을 **잠시** 추가해 돌리고, 끝나면 지운다. 집필 중에는 저장소를 바꾸지 않으려고 `tests/UnitTests/FieldFixtures.cs`를 복사한 별도 시험 프로젝트에서 같은 코드를 실행했다.

```powershell
# 저장소 루트에서. 돌릴 때만 만들고 끝나면 지운다.
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~Practice14Tests" --logger "console;verbosity=detailed"
```

```csharp
// tests/UnitTests/Practice14Tests.cs  (저장소에 없는, 집필 중 만든 실험 코드)
using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using SharedWorld;
using Xunit;

namespace UnitTests;

public class Practice14Tests
{
    private static MoveInput Input(uint sequence, sbyte x = 1, sbyte y = 0) => new() { Sequence = sequence, DirectionX = x, DirectionY = y };

    [Fact]
    public void 물가에서_한_틱씩_걸어_본다()
    {
        var time = new FakeTimeProvider();
        var world = new FieldWorld(FieldFixtures.Stats(), FieldFixtures.NpcTypes(), time);
        world.TryAdd(FieldFixtures.Admission(), FieldFixtures.Runtime(3440f, 1312f));
        world.TryGet(FieldFixtures.AdmissionId, out var player);
        for (uint tick = 1; tick <= 4; tick++)
        {
            world.ApplyMove(FieldFixtures.AdmissionId, Input(tick), time.GetTimestamp());
            world.Tick(time.GetTimestamp());
            Console.WriteLine($"틱 {tick}: x={player.X}");
            time.Advance(TimeSpan.FromMilliseconds(50));
        }
    }

    [Fact]
    public void 한_틱_안의_입력_수는_이동_거리와_무관하다()
    {
        var time = new FakeTimeProvider();
        var world = new FieldWorld(FieldFixtures.Stats(), FieldFixtures.NpcTypes(), time);
        world.TryAdd(FieldFixtures.Admission(), FieldFixtures.Runtime(1312f, 896f));
        world.TryGet(FieldFixtures.AdmissionId, out var player);
        for (uint sequence = 1; sequence <= 5; sequence++)
            world.ApplyMove(FieldFixtures.AdmissionId, Input(sequence), time.GetTimestamp());
        world.Tick(time.GetTimestamp());
        Console.WriteLine($"입력 5개, 틱 1번: {player.X - 1312f}px 이동");
    }

    [Fact]
    public void 한_번의_폭주로도_이동이_막힌다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        for (uint sequence = 1; sequence <= 33; sequence++) player.SetInput(Input(sequence), time.GetTimestamp());
        Console.WriteLine($"33개 직후 MovementBlocked={player.MovementBlocked}");
    }

    [Fact]
    public void 맵_크기와_막힌_칸과_버전을_본다()
    {
        foreach (var id in MapCatalog.MapIds.OrderBy(i => i))
        {
            MapCatalog.TryGet(id, out var m);
            Console.WriteLine($"맵 {id}: {m.Width}x{m.Height}칸 {m.PixelWidth}x{m.PixelHeight}px, 막힌 칸 {m.Blocked.Count(b => b)}, 오브젝트 {m.Objects.Count}, 포털 {m.Portals.Count}");
        }
        Console.WriteLine($"MapDataVersion={MapCatalog.MapDataVersion}");
        Console.WriteLine($"floor(-1/64)={MathF.Floor(-1f / 64)}, (int)(-1/64)={(int)(-1f / 64)}");
        var bytes = MemoryPack.MemoryPackSerializer.Serialize(new MoveInput { Sequence = 1, DirectionX = 1, DirectionY = -1 });
        Console.WriteLine($"MoveInput {bytes.Length}바이트: {BitConverter.ToString(bytes)}");
    }
}
```

*(위 파일은 이 장의 실습을 위해 쓴 것이며 저장소 코드가 아니다. 터널링과 대각선 틈 시험은 14.7절 실습 4에서 설명한다.)*

### 실습 1. 맵을 읽어 본다 [실행 확인]

`맵_크기와_막힌_칸과_버전을_본다`를 돌린다. 집필 중 실행 결과는 이랬다.

```
맵 1: 100x64칸 6400x4096px, 막힌 칸 1750, 오브젝트 797, 포털 2
맵 2: 64x48칸 4096x3072px, 막힌 칸 848, 오브젝트 334, 포털 1
맵 3: 48x36칸 3072x2304px, 막힌 칸 251, 오브젝트 27, 포털 2
맵 4: 40x30칸 2560x1920px, 막힌 칸 200, 오브젝트 24, 포털 1
MapDataVersion=1621997556
floor(-1/64)=-1, (int)(-1/64)=0
MoveInput 12바이트: 06-00-00-00-00-00-01-00-00-00-01-FF
```

- 14.3.1절의 표가 이 값이다. 맵 파일을 한 글자 고치고 다시 돌리면 `MapDataVersion`이 **반드시** 바뀐다. 들여쓰기·줄바꿈만 바꾸면 **안 바뀐다**(공백을 빼고 해시하므로, 코드에서 도출한 기대값으로 실행해 보지는 않았다). `MapDataVersion`의 숫자는 맵 파일에 따라 달라지므로 같은 값이 안 나와도 정상이다.
- `floor`와 `(int)` 형변환의 차이가 14.3.7절에서 말한 -1과 0이다.
- `MoveInput`이 12바이트라는 것은 14.4.1절의 값이다.

### 실습 2. 이 장과 관련된 기존 단위 테스트를 돌린다 [실행 확인]

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~FieldWorldTickTests|FullyQualifiedName~PlayerInputTests|FullyQualifiedName~MapCatalogTests|FullyQualifiedName~ContentExpansionTests|FullyQualifiedName~AssetIntegrationTests"
```

집필 중 실행 결과는 `통과: 26, 실패: 0`(약 0.1초)이었다. 이 장의 규칙이 이 테스트 파일들에 박혀 있다.

- `FieldWorldTickTests`: 대각선 정규화, 이동 속도 버프, 250ms 경계, **막힌 축만 멈추기**(14.4.7절의 ①).
- `PlayerInputTests`: 순번이 커져야 받는다, 1초 30개, 1초 뒤 초기화, 위반 누적으로 차단(14.4.4절).
- `MapCatalogTests`: 맵 경계 밖, 막는 지형, 맵마다 다른 판정, `NaN`·무한대 좌표(14.3.7절).
- `ContentExpansionTests`: 맵 Spawn에서 NPC·포털·스폰 지점까지 **걸어서 갈 수 있는지** 너비 우선 탐색으로 확인한다(14.3.5절). 맵을 고칠 때 이 테스트가 가장 먼저 깨진다.
- `AssetIntegrationTests`: 새 지형의 글자와 통행 판정이 일치하고, 오브젝트의 콜리전 사각형이 풋프린트 안에 있다(14.3.3절, 14.6절 16번).

### 실습 3. 한 틱의 이동을 직접 본다 [실행 확인]

`물가에서_한_틱씩_걸어_본다`와 `한_틱_안의_입력_수는_이동_거리와_무관하다`를 돌린다. 결과는 이랬다.

```
틱 1: x=3452
틱 2: x=3452
틱 3: x=3452
틱 4: x=3452
입력 5개, 틱 1번: 12px 이동
```

- 첫 줄에서 3452로 가고 이후 움직이지 않는다(14.4.7절 ②, 남는 틈 4px).
- 입력을 다섯 번 넣어도 한 틱에 12픽셀만 간다(14.4.3절).

추가로 집필 중 쓴 스크래치 콘솔(저장소 밖)로 다음도 확인했다. 위 파일에는 넣지 않았으니 같은 방식으로 직접 써 보면 된다.

- 입력 하나를 넣고 `Tick`을 50ms 간격으로 부르면 `t+0ms`부터 `t+250ms`까지 6번 이동하고(1324에서 1384까지) 멈춘다(14.4.5절).
- 속도를 260(궁수)으로 두면 한 틱에 13, 20틱에 260픽셀이다(14.6절 18번, 클라이언트 예측 240과의 차이).
- (3455, 1312)에서 `(1, 1)`을 넣으면 X는 3455에 머물고 Y는 틱마다 8.485씩 는다(14.4.7절 ①).

### 실습 4. 터널링과 대각선 틈 [실행 확인]

저장소 맵에는 한 칸짜리 벽을 걸음 크기별로 시험할 곳이 마땅치 않아서 **작은 맵을 따로 만든다.** 임시 디렉터리를 하나 만들고 아래 파일을 `100-test.json`으로 저장한 뒤 `MMORPG_MAP_DIR`을 그 디렉터리로 지정한다. 지정하면 저장소의 맵 대신 이 맵만 읽히므로 실습 1~3과 같은 프로세스에서 섞지 말고 따로 실행한다.

```json
{"mapId":100,"name":"tunnel","tileSize":64,"spawnX":96,"spawnY":96,
 "tiles":["GGGGGGGGGGGG","GGGGGGXGGGGG","GGGGGGXGGGGG","GGGGGGXGGGGG","GGGGGGGGGGGG","GGGGGGGGGGGG"],
 "objects":[],"services":[],"portals":[]}
```

벽은 세로로 칸 6번째 열(x 384~447픽셀)이다. 속도를 바꿔 가며 (96 + 0..63, 96)에서 오른쪽으로 400틱 걸어 **벽 오른쪽(x > 448)에 도착한 출발 위치**를 세었더니 14.4.9절의 표가 나왔다(240·1,280은 0곳, 1,300은 1곳, 2,000은 12곳).

두 번째 맵은 `"name":"corner"`, `"tiles":["GGGGGGGG","GGGGGGGG","GGGXGGGG","GGXGGGGG","GGGGGGGG"]`로 칸 (3, 2)와 (2, 3)이 대각선으로 맞닿게 한다. (96, 96)에서 `(1, 1)`을 400틱 넣으면 캐릭터는 칸 (2, 2) 안의 **(189.34, 189.34)** 에 멈춘다(14.4.7절 ④).

속도를 바꾸는 방법은 `StatCatalog.Load`에 `ClassStatData`를 직접 넣는 것이다(`FieldFixtures.Stats()`의 `MoveSpeed = 240f`를 인자로 바꾼 것과 같다). 이 두 시험은 위 파일에 넣지 않았다. 직접 써 보는 것이 실습이다.

> **[도전]** 속도를 1,300으로 두고 벽 두께를 **두 칸**으로 늘리면 건너는 출발 위치가 몇 곳이 될지 예상하고 실행해 보라. 걸음이 벽 두께(128)를 넘는 속도는 얼마인가.

### 실습 5. 입력 폭주와 속도 제한 [실행 확인]

`한_번의_폭주로도_이동이_막힌다`를 돌리면 `33개 직후 MovementBlocked=True`가 나온다. 33을 31이나 32로 바꾸면 `False`다. 거절된 입력 한 건이 위반 한 번이기 때문이다(14.4.4절).

Gateway의 토큰 버킷은 `SessionRateLimiter`를 직접 만들어 확인했다(`GatewayServer`를 참조하는 스크래치 콘솔, 저장소 밖). 기존 테스트 `SessionRateLimiterTests`도 같은 클래스를 시험한다. 결과는 14.4.2절에 적었다.

| 시험 | 결과 |
| --- | --- |
| 한 순간에 240개 | 40개 통과, 거절 200번째에서 종료 표시 (기본값 40일 때 실행. 30이면 30개 통과, 도출) |
| 초당 20개를 60초 | 1,200개 모두 통과 |
| 초당 100개를 10초 | 439개 통과(약 초당 44개), 종료 표시 (기본값 40일 때 실행. 30이면 약 330개, 도출) |

### 실습 6. 서버 쪽 검증을 돌려 본다 [실행 확인] / 실제로 걸어 본다 [도출]

맵 자료를 검증하는 오프라인 도구다. 서버를 띄우지 않는다.

```powershell
dotnet build tools/DataPipeline/DataPipeline.csproj -c Debug
dotnet tools/DataPipeline/bin/Debug/net10.0/DataPipeline.dll --validate
```

집필 중 종료 코드 0, 검증 통과였다. 맵 3의 포털 도착 좌표를 막힌 칸으로 고치고 다시 돌리면 `맵 3의 포털 출발/도착이 이동 불가능하다.` 오류가 나오는 것이 코드(`GameDataSet.cs`)에서 도출한 기대값이다. 고친 것은 되돌려라.

TestClient로 직접 걸어 보는 것은 [도출]이다. TestClient는 MonoGame 창이라 이 장을 쓰며 띄워 보지 않았다. 서버를 띄우는 방법은 [10장](../part3-entry/ch10-gateway-field-entry.md)의 실습 준비를 따른다. 맵 1에서 서쪽 강가(칸 x=53 근처)로 걸어 물 앞에서 멈추는지, 방향 키 두 개를 눌러 비스듬히 부딪히면 벽을 따라 미끄러지는지 눈으로 본다. 미끄러질 때 속도가 느리게 보이는 것이 0.707배다.

### 도전 과제

- `FieldWorld.cs` 108~109행의 두 줄을 한 줄(`if (IsWalkable(x, y)) MoveTo(x, y)`)로 바꾸면 14.4.6절 그림의 A와 같이 벽에 붙어 서는지 예상해 보라. 실행할 때는 `FieldWorldTickTests.Tick_막힌_축만_멈추고_다른_축은_움직인다`가 깨지는지 보고 반드시 되돌린다.
- `SetInput`의 `_inputViolations`가 **60초 안의 것만** 세도록 바꾼다면 어디를 어떻게 고치겠는가? Gateway의 `SessionRateLimiter.Buckets.Take`가 힌트다. 그때 단위 테스트 `SetInput_빈도_위반이_3번_쌓이면_이동이_차단된다`는 무엇을 확인해야 하는가?
- 14.6절 5번의 서브스텝을 설계해 보라. 한 틱의 걸음이 칸 크기의 절반을 넘으면 몇 조각으로 나눌 것인가? 조각마다 두 축을 따로 판정하면 클라이언트의 `ApplyInput`도 바뀌어야 하는가?

---

## 14.8 정리와 다음 장 연결

- **땅은 파일이고, 서버와 클라이언트가 같은 코드로 읽는다.** JSON의 글자 격자와 오브젝트 목록이 `MapDataFile.ToDefinition`에서 `Blocked` 격자 하나로 구워진다. 파생 값은 파일에 담지 않는다.
- **"설 수 있는가"는 배열 한 번 읽기다.** `IsWalkable`이 픽셀을 `floor`로 칸으로 바꾸고 `Blocked`를 읽는다. `NaN`과 맵 밖과 음수 좌표를 입구에서 거른다.
- **`MapDataVersion`은 사람이 올리는 상수가 아니라 파일에서 계산한다.** 서버끼리, 서버와 클라이언트가 같은 땅을 읽는지 비교한다.
- **클라이언트가 말하는 것은 방향과 순번뿐이다.** 좌표·시각·속도·대상은 말할 수 없다. 위조는 막기보다 말할 수 없게 만든다.
- **이동 거리는 입력 수가 아니라 틱 수에 비례한다.** 걸음은 `속도 x 0.05초 x (1 + 버프) x 대각선 보정`이고 속도는 서버의 표가 정한다.
- **축을 나눠 판정한다.** X와 Y를 따로 묻기 때문에 막힌 축만 멈추고 벽을 따라 미끄러진다. 점 하나이고 판정이 O(1)이라 싸다.
- **도착점만 검사하는 충돌은 걸음이 칸보다 작을 때만 안전하다.** 지금은 18.75픽셀로 여유가 있고 버프는 100%로 묶였지만, 직업 기본 속도의 상한은 코드가 지키지 않는다. 방향 값의 범위 검사는 사실상 터널링 방어선이라 두 곳에서 본다.
- **약점도 있다.** 한 점 충돌, 영구 차단으로 끝나는 위반 누적(정상 사용자도 걸릴 수 있다), 직업 기본 속도 상한 부재, 얇은 로드 시점 검증, 클라이언트 예측 속도의 상수 240이다. 위 14.6절에 적었고 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고 기록해 두는 것**이다.

다음 **15장 클라이언트 예측·보정·보간**은 이 장에서 서버가 하는 일의 거울상을 본다. 클라이언트는 방향을 보내면서 **같은 식으로** 자기 캐릭터를 먼저 움직이고(`ApplyInput`), 서버가 `EntityDelta`에 실어 보낸 `LastProcessedInputSequence`와 `SelfX/Y`로 어긋남을 고친다(`Reconcile`). 이 장에서 확인한 속도 상수 240과 서버의 직업별 속도의 차이, 틱마다 12픽셀로 같아야 하는 이유, 축 분리 순서까지 같아야 하는 이유가 그 장의 출발점이다. 그 뒤 [16장 시야(AOI)](ch16-aoi.md)는 이 장에서 확정된 위치가 `_playerGrid`를 거쳐 누구에게 보이는지를 다룬다.

**함께 읽을 문서**: [게임 루프](ch12-tick-loop.md), [클라이언트 예측·보정·보간](ch15-client-prediction.md), [보안](../part7-operations/ch34-security-cheat.md), [패킷 규약의 유입 제한](../part2-network/ch04-packets.md), [데이터 파이프라인(맵 형식)](../../docs/usage.md#data-pipeline), [상용과의 거리](../../docs/production-gap.md), [용어집](../appendix/a-glossary.md).

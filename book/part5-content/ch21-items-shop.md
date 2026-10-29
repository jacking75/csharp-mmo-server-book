# 21장 아이템·인벤토리·장비·상점

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 캐릭터의 **소유물**이 서버 안에서 어떻게 저장되고, 사고팔고 입고 벗을 때 무엇이 검증되며, 그 모든 변경이 어떻게 "복제도 소실도 없이" 끝나는지를 코드로 따라간다. 상점에서 `강철 모자` 하나를 사는 요청이 클라이언트에서 DB 행 하나가 되기까지가 중심 줄기다.

**먼저 알고 오면 좋은 것**: 서버 권위와 "클라이언트를 믿지 않는다"는 원칙(2장), writer lease와 `OwnerEpoch`(10장), 멱등 영수증(8장), Field가 게임 루프 스레드 하나로 월드를 바꾼다는 것(12·13장), 맵과 서비스 NPC 위치(14장). 트랜잭션과 `SELECT ... FOR UPDATE`가 낯설면 28장의 앞부분을 먼저 읽어도 좋다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 아이템 정의(CSV)와 캐릭터의 소유(`CharacterItem`·`CharacterEquipment`·`Gold`)가 어디에 어떤 모양으로 저장되고, 둘이 어떻게 이어지는가.
2. 상점 구매 요청 하나가 클라이언트에서 DBWorker 트랜잭션까지 가는 동안 **누가 무엇을 검증하는가**, 그리고 클라이언트가 보내는 값 중 서버가 믿는 것이 거의 없는 이유.
3. 아이템 복제가 생기는 전형적인 여섯 경로와, 이 저장소가 각 경로를 **어느 장치로** 막는가. 그리고 막지 못했거나 거칠게 막은 곳은 어디인가.

---

## 21.1 이 장에서 풀 문제

MMORPG에서 아이템과 골드는 게임의 **돈**이다. 여기에 구멍이 하나 나면 며칠 안에 시장 가격이 무너지고, 복구에는 로그를 뒤져 캐릭터를 하나씩 손으로 고치는 비용이 든다. 그래서 "아이템을 산다"는 단순한 기능에도 서버는 다음 질문을 풀어야 한다.

- **가격은 누가 정하는가?** 클라이언트가 "180골드에 사겠다"고 보낸다면 "0골드에 사겠다"고 보내는 클라이언트도 있다. 가격은 서버가 가진 기획 데이터에서만 읽어야 한다.
- **같은 요청이 두 번 처리되면?** 응답이 네트워크에서 사라져서 클라이언트가 다시 보냈는데, 처음 요청이 사실은 성공했다면 두 번 산 것이 된다. 서버는 "재시도"와 "새로 사려는 것"을 구별하지 못한다.
- **두 요청이 동시에 오면?** 더블클릭이나 매크로로 구매 요청 둘이 거의 동시에 도착하면, 둘 다 "골드가 충분하다"를 읽고 나서 둘 다 차감할 수 있다. 읽기와 쓰기 사이가 틈이다.
- **골드는 빠졌는데 아이템이 안 들어오면(또는 그 반대)?** 두 변경이 따로 커밋되고 그 사이에 프로세스가 죽으면 한쪽만 남는다.
- **이 캐릭터를 지금 고칠 자격이 있는 프로세스인가?** 멈췄다 깨어난 낡은 Field가 이미 다른 곳으로 넘어간 캐릭터의 가방을 고칠 수 있다.
- **가방이 가득 차면?** 골드만 받고 아이템을 안 주면 안 된다.

이 질문들은 모두 **복제와 소실**의 다른 얼굴이다. 이 장은 정상 경로(구매·판매·장착)를 한 번 따라간 다음, 위 질문 하나하나가 코드의 어느 줄로 막히는지를 짚는다. 이 책에서 가장 일관성 규칙이 많이 모이는 곳이기도 하다. 앞 장들에서 따로따로 본 lease·epoch(10·18장), 멱등 영수증(8장), 서버가 값을 정하는 원칙(14장의 입력 검증)이 상점 한 건에서 모두 쓰인다.

> **앞 장 요약 (18·19장)**: 18장에서 본 대로 캐릭터를 고칠 수 있는 곳은 writer lease를 쥔 Field 하나뿐이고, 그 lease는 `OwnerId`와 `OwnerEpoch`로 표현된다. 19장에서는 몬스터를 잡으면 경험치·골드·드롭 아이템이 **하나의 보상 트랜잭션**으로 DB에 들어가는 것을 봤다. 이 장은 같은 규칙(소유물은 DB 트랜잭션에서만 바뀐다)을 상점과 장비에 적용한 것이고, 19장의 드롭이 가방에 쌓이는 방식은 21.3.13절에서 비교한다.

이 장이 다루지 않는 것도 적어 둔다. 플레이어끼리 하는 **거래**(2단계 확인 상태 기계)와 **우편 발송**의 상세는 22장, 몬스터 드롭 확률과 보상 트랜잭션은 19장, `Item.csv`를 DB로 반영하는 파이프라인은 23장에서 다룬다. 이 장에서는 그 기능들이 같은 규칙을 어떻게 공유하는지만 짚는다.

---

## 21.2 큰 그림

### 21.2.1 소유물이 저장되는 세 곳

캐릭터의 소유물은 세 가지 모양으로 저장된다.

![아이템 정의, 가방 칸, 장비 슬롯이 어디에 저장되는지 보여 주는 구조도](../images/ch21-inventory-model.svg)

- **아이템 정의** (`Item`): 모자인지, 얼마인지, 몇 개까지 쌓이는지 같은 **종류의 속성**이다. 기획 데이터이고 Master DB에 있다. 게임 서버는 읽기만 한다.
- **가방 칸** (`CharacterItem`): 캐릭터가 가진 아이템이다. **행 하나가 가방 한 칸**이다. 쌓이는 아이템(재료)도 한 행에 `Quantity`를 두는 한 칸이다. 칸의 상태는 `Status` 열로 표현한다(보유 0, 캐릭터 삭제 1, 버림 2, 판매 3).
- **장착** (`CharacterEquipment`): 슬롯 일곱 칸(모자·상의·하의·방패·무기·장신구·보석)이 고정으로 있고, 각 슬롯이 `CharacterItem` 행 하나를 **가리키거나** 비어 있다. 아이템 행을 복사하지 않는다.
- **골드**: `Character` 행의 `Gold` 열 하나다. 독립된 표가 아니라 숫자 한 칸이다.

Field 서버 메모리의 `PlayerState`는 이 값을 읽어 온 **사본**이다. 원본은 항상 DB이고, Field는 바뀐 뒤에만 DB에서 다시 읽는다.

### 21.2.2 표와 열

같은 구조를 표 관계로 그리면 다음과 같다. 점선 대신 관계 이름에 "다른 DB"라고 적은 선이 중요하다. `Item`은 Master DB, 나머지는 Game DB에 있으므로 DB가 보증하는 외래키를 걸 수 없다.

```mermaid
erDiagram
  Item ||--o{ CharacterItem : "Code로 찾는다(다른 DB, 외래키 없음)"
  Character ||--o{ CharacterItem : "CharacterId(외래키)"
  Character ||--|{ CharacterEquipment : "슬롯 7칸"
  CharacterItem |o--o| CharacterEquipment : "CharacterItemId(UNIQUE)"
  Character ||--|| CharacterRuntime : "OwnerId·OwnerEpoch"
  OperationReceipt {
    string RequestId PK
    string Operation
    string PayloadHash
    string ResponseJson
  }
  Item {
    int Code PK
    string Type
    int Price
    int Tradable
    int MaxStack
    int LimitLevel
  }
  CharacterItem {
    long CharacterItemId PK
    long CharacterId
    int Code
    int Quantity
    int Status
  }
  CharacterEquipment {
    long CharacterId PK
    int Slot PK
    long CharacterItemId
    long Version
  }
  Character {
    long CharacterId PK
    long Gold
    int Level
  }
```

`OperationReceipt`는 다른 표와 외래키로 이어져 있지 않다. 어떤 요청이 처리됐는지를 `RequestId` 하나로 기억하는 독립 표다. 8장에서 캐릭터 생성의 중복을 막던 바로 그 표이고, 이 장에서는 구매·판매·장비 변경·우편·버리기가 같이 쓴다.

### 21.2.3 구매 한 건의 길

가장 대표적인 경로인 구매를 한눈에 보자. 파란 점이 지금 움직이는 요청이다. 정지한 채로 봐도 번호 순서대로 읽힌다.

![구매 요청이 클라이언트, Gateway, Field, DBWorker, MySQL을 지나 응답으로 돌아오는 아홉 단계](../images/ch21-buy-sequence.svg)

1. 클라이언트가 `ShopCommandRequest`를 보낸다. **가격은 없다.** `CommandId`(요청 식별자), `ItemCode`, `Quantity`, `ServiceId`(어느 상점)뿐이다.
2. Gateway는 세션이 입장 완료(active) 상태인지만 보고 **그대로 Field에 전달**한다.
3. Field가 1차 검증을 한다. 형식, 수량 범위, 캐릭터가 살아 있는지, 그 맵의 그 NPC 반경 안에 서 있는지.
4. Field가 DBWorker에 요청하면서 `OwnerId`·`OwnerEpoch`(writer lease)를 **Field가 덧붙인다.**
5. DBWorker가 한 트랜잭션에서 영수증, lease, 가격, 행 추가, 골드 차감, 커밋을 처리한다.
6~9. 결과가 Field로 돌아오고, Field가 `Gold`를 반영하고 가방을 DB에서 다시 읽어 사본을 갱신한 뒤, 클라이언트에 응답을 보낸다.

3번과 5번이 검증의 두 겹이다. 3번은 DB를 부르기 전에 **싼 검사로 거르는** 곳이고, 5번이 **진짜 방어선**이다. 5번은 3번이 본 입력을 다시 검사한다. 다만 캐릭터가 어디에 서 있고 살아 있는지는 Field만 알아서 그 두 검사만은 3번에만 있다(21.3.6절).

### 21.2.4 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **`Item.Code`** | 아이템 **종류**의 번호. 같은 모자를 열 개 가져도 Code는 같다 | Master `Item` |
| **`CharacterItemId`** | 캐릭터가 가진 아이템 **한 칸**의 번호. 장착·판매·버리기는 이 번호로 가리킨다 | Game `CharacterItem` |
| **`Status`** | 칸의 상태. 0 보유, 1 캐릭터 삭제, 2 버림, 3 판매. 행을 지우지 않고 상태만 바꾼다 | `CharacterItem` |
| **`MaxStack`** | 한 칸에 쌓이는 최대 수량. 1이면 쌓이지 않는다(장비). 재료는 99 | `Item` |
| **`Tradable`** | 1이면 거래·판매할 수 있다. 0이면 **귀속**이다(시작 장비, 보스 확정 무기) | `Item` |
| **`LimitLevel`** | 이 아이템을 **장착**할 수 있는 최소 레벨. 사거나 파는 데는 쓰이지 않는다 | `Item` |
| **`CommandId`** | 클라이언트가 만든 요청 하나의 고유 ID(GUID). **멱등 키**다 | 요청 패킷, `OperationReceipt.RequestId` |
| **영수증** (`OperationReceipt`) | 처리한 요청의 지문과 응답을 기억하는 DB 행. 같은 요청이 다시 오면 응답을 재생한다 | Game DB |
| **`Slot` / `Version`** | 장비 슬롯 번호와, 그 슬롯의 변경 횟수(낙관적 동시성 제어용) | `CharacterEquipment` |
| **`OwnerId` / `OwnerEpoch`** | 캐릭터를 고칠 자격(writer lease)을 쥔 쪽의 이름과 번호 | `CharacterRuntime` |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. `LimitLevel`은 이름 때문에 "구매 제한 레벨"로 오해하기 쉽다. 서버가 이 값으로 요청을 거절하는 곳은 장비 변경 하나뿐이다(21.3.11절). 상점 목록은 화면에 보이라고 이 값을 실어 보낼 뿐이다.

---

## 21.3 코드 따라가기

### 21.3.1 아이템 데이터: CSV에서 Master DB까지

모든 아이템의 원본은 `data/master/item.csv`다. 열은 13개다.

```csv
Code,Type,Name,Hp,Mp,LimitLevel,Attack,Defence,ImageNumber,Rarity,MaxStack,Tradable,Price
```
*`data/master/item.csv:1-1`*

같은 파일에서 재료 세 종과 상점에서 파는 첫 모자 한 종을 보자.

```csv
3001,Material,슬라임 젤리,0,0,1,0,0,0,1,99,1,60
3002,Material,들개 가죽,0,0,1,0,0,0,1,99,1,60
3003,Material,낡은 나뭇조각,0,0,1,0,0,0,1,99,1,60
2104,Hat,강철 모자,0,0,2,0,4,4,2,1,1,180
```
*`data/master/item.csv:34-37`*

- **`Type`** 문자열이 아이템의 성격을 정한다. `Hat`·`Top`·`Bottom`·`Shield`·`Weapon`·`Accessory`·`Gem`이면 장비이고 그 이름이 곧 장착 슬롯이다(`SlotOf`, 21.3.11절). `Material`은 장착할 수 없는 재료다. `BasicLook`은 캐릭터 생성 때 외형으로 쓰는 값이라 가방 화면에 나오지 않는다.
- **`MaxStack`**: 재료는 99, 장비는 1이다. 이 값이 "한 칸에 몇 개까지"를 정한다.
- **`Tradable`과 `Price`**: 이 파일에서 `Tradable`이 1인 아이템은 66개이고 전부 `Price`가 0보다 크다. `Tradable=0`이면 **귀속**이다. 시작 장비, 보스 계열 무기(2509·2510·2511), 일부 드롭 장비가 그렇다. 194개 중 128개가 0이다(외형 11개 포함).
- **`LimitLevel`**: 장착 요구 레벨이다.
- **`Hp`·`Mp`**: 모든 행이 0이다. DataPipeline이 DB에 넣기만 하고 DBWorker·Field는 읽지 않는다. 능력치는 `Attack`·`Defence`만 장비 합산에 들어간다(21.3.12절).

전체 194개의 구성은 장비 7종이 슬롯별 24개씩(무기만 36개), `BasicLook` 11개, `Material` 3개다. 가격은 14종씩 180·360·650·950, 7종이 1400, 재료 3종이 60이다.

상점이 **무엇을 파는가**는 아이템 파일이 아니라 맵 파일의 서비스 NPC 정의에 있다.

```json
  "services": [
    {
      "id": 101,
      "name": "상인 미라",
      "visual": "npc_merchant",
      "x": 1184,
      "y": 928,
      "radius": 192,
      "givesQuests": false,
      "stock": [
        3001,
        3002,
        3003
      ],
      "dialogue": "원정 전 가방을 정리하라. 재료는 표시 가격의 절반에 매입한다."
    },
```
*`data/maps/1-village.json:4080-4095`*

`상인 미라`(101)는 재료 3종만 팔고, `대장장이 도란`(102)은 49종의 장비를 판다. 그래서 `Tradable=1`이 곧 "상점에서 살 수 있다"는 뜻은 아니다. 수호 세트와 왕실 세트(코드 끝자리 07·08, 14종)는 `Tradable=1`이고 가격도 있지만 어느 상점에도 없다. 사냥으로 얻어 **팔거나 거래할 수는 있는** 아이템이다. 계약 검사가 "드롭 전용 아이템은 살 수 없다"를 2507번으로 확인하는 이유다(21.4.4절).

이 데이터가 잘못 들어오면 게임 경제가 깨지므로 반영 전에 `DataPipeline --validate`가 검사한다(23장). `MaxStack`이 1 미만이거나 가격·레벨·능력치가 음수면 오류이고, 상점 재고에는 이런 규칙이 더 붙는다.

```csharp
                foreach (var code in service.Stock)
                    if (!Items.Any(item => item.Code == code && item.Tradable == 1 && item.Price > 0))
                        report.Error("maps", 0, $"NPC {service.Id}의 판매 품목 {code}가 없거나 판매 불가능하다.");
```
*`tools/DataPipeline/GameDataSet.cs:200-202`*

재고에는 `Tradable=1`이면서 `Price>0`인 아이템만 올릴 수 있다. 다만 검사하지 않는 것도 있다. `Tradable=1`인데 `Price=0`인 아이템을 막는 규칙은 없다. 그런 아이템은 상점에 올릴 수 없고, 팔면 0골드를 받고 사라진다. 지금 데이터에는 없다.

Master DB의 `Item` 표는 이 열들을 그대로 옮긴 것이다. `MaxStack`은 나중 마이그레이션에서 붙었다.

```sql
CREATE TABLE Item (Code INT NOT NULL PRIMARY KEY, Type VARCHAR(64) NOT NULL, Name VARCHAR(64) NOT NULL, Hp INT NOT NULL, Mp INT NOT NULL, Tradable TINYINT NOT NULL DEFAULT 0, Price INT NOT NULL DEFAULT 0, LimitLevel INT NOT NULL, Attack INT NOT NULL, Defence INT NOT NULL, ImageNumber INT NOT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
```
*`database/migrations/mysql/master/0001_baseline.sql:5-5`*

```sql
ALTER TABLE Item ADD COLUMN MaxStack INT NOT NULL DEFAULT 1;
```
*`database/migrations/mysql/master/0005_combat_master.sql:5-5`*

`Tradable`의 기본값이 0, `Price`의 기본값이 0이라는 점이 보인다. **새 아이템을 깜빡 설정하지 않으면 귀속이고 팔 수 없다**. 실수했을 때 안전한 쪽이 기본값이다.

### 21.3.2 가방 칸과 Status

캐릭터의 소유는 `CharacterItem` 표다.

```sql
CREATE TABLE CharacterItem (CharacterItemId BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY, CharacterId BIGINT NOT NULL, Code INT NOT NULL, Status INT NOT NULL DEFAULT 0, CONSTRAINT FK_CharacterItem_Character FOREIGN KEY (CharacterId) REFERENCES `Character`(CharacterId)) ENGINE=InnoDB;
```
*`database/migrations/mysql/game/0001_baseline.sql:2-2`*

```sql
ALTER TABLE CharacterItem ADD COLUMN Quantity INT NOT NULL DEFAULT 1;
```
*`database/migrations/mysql/game/0004_combat_game.sql:1-1`*

설계에서 눈여겨볼 점은 셋이다.

1. **기본키가 `CharacterItemId`다.** "이 캐릭터의 `Code` 2104" 같은 키가 아니라 칸 하나하나에 번호가 있다. 같은 모자를 둘 가져도 서로 다른 행이다. 장착·판매·버리기가 모두 이 번호로 하나를 정확히 집는다.
2. **`Code`에 외래키가 없다.** `Code`가 가리키는 `Item`은 Master DB에 있고 이 표는 Game DB에 있다. 서로 다른 DB(운영에서는 다른 서버일 수도 있다)에 걸친 외래키는 만들 수 없다. 그래서 서버 코드가 `Code`를 Master에서 읽어 확인한다(`ItemAsync`, 21.3.8절). 이 읽기는 트랜잭션 **밖에서** 한다는 점에 주의한다. 두 DB에 걸친 트랜잭션은 없고, Master는 운영 중에 바뀌지 않는 참조 자료라는 가정이 이 구조를 지탱한다.
3. **`Status`로 지우지 않는다.** 판매·버림·캐릭터 삭제는 행을 `DELETE`하지 않고 `Status`를 바꾼다.

```mermaid
stateDiagram-v2
  [*] --> 보유0 : 구매·드롭·퀘스트·우편·GM 지급
  보유0 --> 판매3 : 상점 판매 (Status=3)
  보유0 --> 버림2 : 버리기 (Status=2)
  보유0 --> 캐릭터삭제1 : 캐릭터 삭제 (Status=1)
  보유0 --> 보유0 : 거래 (CharacterId만 바뀜)
```

행을 지우지 않는 이유는 코드 주석에 적혀 있다. 판매한 행에는 `Status=3`이 "이력이 남아야 CS에 답할 수 있다"는 이유로, 버림에는 "장비 이력·수치 추적을 남기기 위해서"라는 이유로 붙었다. "내 아이템이 사라졌다"는 문의가 오면 행이 남아 있어야 답할 수 있다. 대가는 표가 계속 커진다는 것이다. 이 저장소에는 `Status`가 0이 아닌 행을 보관 기간 뒤에 정리하는 작업이 없다(21.6절). 반대로 **거래는 `Status`를 건드리지 않는다.** 행의 `CharacterId`를 받는 사람으로 바꿀 뿐이다. 새 행을 만들지 않으므로 세상에 같은 `CharacterItemId`가 둘이 될 수 없다(21.4.5절).

장착은 별도 표다.

```sql
CREATE TABLE CharacterEquipment_New (CharacterId BIGINT NOT NULL, Slot TINYINT NOT NULL CHECK (Slot BETWEEN 0 AND 6), CharacterItemId BIGINT NULL UNIQUE, Version BIGINT NOT NULL DEFAULT 0 CHECK (Version >= 0), PRIMARY KEY (CharacterId, Slot), CONSTRAINT FK_CharacterEquipmentNew_Character FOREIGN KEY (CharacterId) REFERENCES `Character`(CharacterId), CONSTRAINT FK_CharacterEquipmentNew_Item FOREIGN KEY (CharacterItemId) REFERENCES CharacterItem(CharacterItemId)) ENGINE=InnoDB;
```
*`database/migrations/mysql/game/0003_item_enhance_and_new_slots.sql:3-3`*

- 기본키가 `(CharacterId, Slot)`이라 캐릭터마다 슬롯 번호별로 **정확히 한 행**이다. 비어 있어도 행은 있고 `CharacterItemId`가 NULL이다. 그래서 장착·해제가 INSERT·DELETE가 아니라 항상 UPDATE다.
- `Slot`은 `CHECK (Slot BETWEEN 0 AND 6)`으로 일곱 칸을 DB가 강제한다.
- **`CharacterItemId`가 `UNIQUE`다.** 한 아이템이 두 슬롯에 동시에 꽂히는 일을 DB가 막는다(21.4.5절, 21.7절의 실험 6).
- `Version`은 슬롯이 바뀔 때마다 1씩 오른다. 낙관적 동시성 제어에 쓴다(21.3.11절).

마지막으로 멱등 영수증 표다.

```sql
CREATE TABLE OperationReceipt (RequestId CHAR(32) NOT NULL PRIMARY KEY, Operation VARCHAR(32) NOT NULL, PayloadHash CHAR(64) NOT NULL, ResponseJson LONGTEXT NOT NULL, CompletedAtUnixMs BIGINT NOT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
```
*`database/migrations/mysql/game/0001_baseline.sql:5-5`*

기본키가 `RequestId` 하나다. `docs/single-writer-and-consistency.md`는 이 키를 "`(종류, RequestId)`"라고 적지만 실제 키는 `RequestId` 하나다. 같은 `RequestId`로 **다른 종류의** 작업을 보내면 영수증은 "종류가 다르다"를 이유로 `RequestConflict`를 돌려준다(21.3.7절). 의미는 비슷하지만 표 구조는 문서와 다르다.

### 21.3.3 시작 인벤토리와 용량 계산

캐릭터를 만들면 가방이 비어 있지 않다. 8장에서 본 캐릭터 생성 트랜잭션은 외형 아이템과 시작 장비를 `CharacterItem`에 한꺼번에 넣고, 그 일부를 장착 슬롯에 꽂는다.

```csharp
            var appearanceCodes = new[] { fields.Dress, fields.Pants, fields.HairStyle, fields.Mustache, fields.Cloak, fields.Helmet, fields.Armor };
            var equippable = Equippable(catalog).Where(item => item.ImageNumber is >= 1 and <= 3).OrderBy(item => item.Slot).ThenBy(item => item.ImageNumber).ToList();
            await InsertCharacterItemsAsync(connection, transaction, id, [.. appearanceCodes, .. equippable.Select(item => item.Code)], token);
```
*`DBWorkerServer/CharacterRepository.cs:93-95`*

- `appearanceCodes` 7개(옷·바지·머리·수염·망토·투구·갑옷의 `BasicLook` 아이템)와 `equippable`(그림 번호 1~3인 장비 21개)를 한 번의 INSERT로 넣는다. 합계 **28행**이다.
- 이어서 슬롯 일곱 칸 중 `ClassCode + 1`번째 그림 번호의 장비를 꽂는다(궁수는 방패 슬롯을 비운다). 장비 21개를 전부 주지만 장착은 7개(궁수는 6개)이고 나머지는 가방에 있다. 시작 장비는 `Tradable=0`이라 팔 수 없다.

여기서 **용량 계산의 함정**이 나온다. 가방 용량(`InventoryCapacity`, 기본 64)은 `Status=0`인 `CharacterItem` 행의 개수로 센다. 외형 아이템 7행도 `Status=0`이다. 가방 화면에는 21개만 보이는데 서버가 세는 사용량은 28이다. 이 사실은 21.3.8절의 용량 검사를 읽은 뒤 21.7절 실습에서 실제 값으로 확인한다. 보이는 칸이 64개가 아니라 **57개**라는 뜻이다.

### 21.3.4 클라이언트가 보내는 것과 서버가 정하는 것

이제 요청 쪽을 보자. 구매·판매·목록 조회는 하나의 패킷을 쓴다.

```csharp
/// <summary>상점 매매. 가격은 서버가 정한다 — 클라이언트가 보낸 값은 쓰지 않는다.</summary>
[MemoryPackable]
public partial class ShopCommandRequest : PacketBase
{
    [MemoryPackOrder(3)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public byte Command { get; set; }
    [MemoryPackOrder(5)] public int ItemCode { get; set; }
    [MemoryPackOrder(6)] public long CharacterItemId { get; set; }
    [MemoryPackOrder(7)] public int Quantity { get; set; }
    [MemoryPackOrder(8)] public int ServiceId { get; set; }
}
```
*`SharedProtocol/ContentMessages.cs:43-53`*

보내는 것은 여섯 가지다. 가격도, 현재 골드도, 아이템 이름도, 수령할 수량도 없다. 서버는 이 중에서도 **어느 것도 그대로 믿지 않는다**.

| 클라이언트가 보내는 값 | 서버가 하는 일 | 검사하는 곳 |
| --- | --- | --- |
| `CommandId` | GUID 형식(`"N"`)이 아니면 거절. 멱등 키로 쓴다 | Field, DBWorker |
| `Command` (구매·판매·목록) | 정의된 열거값이 아니면 거절 | Field, DBWorker |
| `ItemCode` | 상점 재고 목록에 있는지, Master에 있는지, 팔 수 있는지를 서버가 확인 | DBWorker |
| `CharacterItemId` | 이 캐릭터의 `Status=0` 행인지 DB에서 조회. 남의 번호면 못 찾는다 | DBWorker |
| `Quantity` | 1~100이 아니면 거절. 판매에서는 **무시**하고 DB의 실제 수량을 쓴다 | Field, DBWorker |
| `ServiceId` | 존재하는 상점인지, 퀘스트 NPC가 아닌지, 이 캐릭터가 그 NPC 반경 안인지 | Field(반경), DBWorker(존재) |

반대로 클라이언트가 **아예 보내지 못하는** 것도 중요하다. `OwnerId`와 `OwnerEpoch`(writer lease)는 Field가 `PlayerState`에서 꺼내 붙인다. 클라이언트가 어떤 값을 보내도 그 입력이 lease 판정에 닿을 길이 없다. 가격은 DB에서만 읽는다. 클라이언트에게 가격표가 보이는 것은 `ShopEntry`로 응답에 실어 보냈기 때문이고, 화면에 표시할 뿐 구매 요청에는 되돌아오지 않는다.

장비 변경 패킷(`ChangeEquipmentRequest`, `SharedProtocol/EquipmentDtos.cs`)은 같은 원칙을 슬롯 단위로 적용한다.

`Slot`(어느 칸), `CharacterItemId`(어느 아이템. 0이면 해제), `ExpectedVersion`(내가 마지막으로 본 그 슬롯의 `Version`). 마지막이 흥미롭다. 클라이언트가 **자기가 본 상태**를 같이 보낸다. 서버는 그 상태가 아직 맞을 때만 반영한다(21.3.11절).

### 21.3.5 Gateway는 전달만 한다

상점·장비·버리기·우편 같은 요청이 Gateway를 지나는 길은 짧다.

```csharp
    private void Handle(NetworkPacket packet)
    {
        if (!_admissions.IsActive(packet.SessionId, out var admissionId)) return;
        _field.ForwardPublicAsync(packet.SessionId, admissionId, packet.Data, CancellationToken.None)
            .Observe(logger, "field request forwarding");
    }
```
*`GatewayServer/Handlers/FieldRequestHandler.cs:39-44`*

장비 요청(`EquipmentHandler`)도 같은 모양이다.

Gateway가 하는 일은 **세션이 입장 완료(active) 상태인가**를 확인하고 바이트를 그대로 Field에 넘기는 것뿐이다. 내용을 해석하지 않는다. 이 요청들이 DBWorker가 아니라 Field를 지나는 이유는 `FieldRequestHandler`의 주석이 적고 있다. 골드와 가방을 건드리려면 writer lease가 필요하고, `OwnerId`·`OwnerEpoch`를 아는 곳이 Field뿐이기 때문이다. 친구·길드·랭킹처럼 소유 상태를 건드리지 않는 요청은 Gateway가 DBWorker에 바로 묻는다.

Gateway에 남은 방어는 **속도 제한**이다. `SessionRateLimiter`가 구매·판매·장비 변경·버리기·우편 수령·퀘스트·거래 명령을 모두 `Action` 버킷 하나로 센다. 한 세션이 이 명령을 연타하면 제한에 걸리고 반복되면 연결이 끊긴다(34장).

한 가지 눈여겨볼 점은 `ForwardPublicAsync`가 `bool`을 돌려주는데 위 `Handle`이 그 값을 쓰지 않는다는 것이다. Field로 가는 링크가 없거나 라우트를 못 찾으면 요청은 **조용히 사라진다**. 클라이언트에는 아무 응답도 가지 않는다. 21.5절에서 클라이언트가 이 상황을 어떻게 견디는지 본다.

### 21.3.6 Field의 1차 검증

Field가 Gateway의 전달을 받는 곳은 `FieldGameServer`다.

```csharp
            if (packetId == (ushort)InternalFieldPacketId.ForwardClientPacket)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardClientPacket>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 전투·장비 요청은 DB 왕복이 섞여 있어 더더욱 수신 루프를 붙잡아서는 안 된다.
                HandleClientPacketAsync(session, forwarded, token).Observe(_logger, "field client packet");
                continue;
```
*`FieldServer/Networking/FieldGameServer.cs:106-112`*

주석이 말하듯 **수신 루프를 붙잡지 않는다**. 요청마다 비동기 작업을 따로 시작하고 바로 다음 패킷을 읽는다. 이 줄이 이 장의 동시성 이야기를 정한다. 같은 플레이어의 구매 요청 둘이 거의 동시에 오면 **두 작업이 동시에 DB로 내려갈 수 있다**. Field 단계에서는 같은 캐릭터의 요청을 줄 세우지 않는다는 뜻이다. 이어서 `QueueClientPacketAsync`가 패킷 번호로 처리기를 고른다.

```csharp
            case PacketId.ShopCommandRequest:
                var shop = MemoryPackSerializer.Deserialize<ShopCommandRequest>(publicPacket);
                if (shop is not null) await ShopAsync(admissionId, player, shop, token);
                return;
```
*`FieldServer/World/FieldRuntime.cs:180-183`*

`ShopAsync`는 DB를 부르기 전에 다음을 확인한다.

```csharp
    private Task<bool> CanUseServiceAsync(string admissionId, PlayerState player, int serviceId, bool quests, CancellationToken token)
        => OnLoopAsync(() => _world.TryGet(admissionId, out var current) && current == player
            && !current.Dead && !current.Transferring && MapCatalog.TryGet(current.MapId, out var map)
            && map.Services.Any(service => service.Id == serviceId && service.GivesQuests == quests && service.InRange(current.X, current.Y)), token);
```
*`FieldServer/World/FieldRuntime.cs:510-513`*

```csharp
    private async Task ShopAsync(string admissionId, PlayerState player, ShopCommandRequest request, CancellationToken token)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || !Enum.IsDefined((ShopCommand)request.Command) || request.Quantity is < 1 or > 100
            || !await CanUseServiceAsync(admissionId, player, request.ServiceId, false, token))
        {
            await OnLoopAsync(() => { QueuePublic(player, new ShopCommandResponse { Result = (short)EconomyResult.InvalidRequest, CommandId = request.CommandId, Command = request.Command, ServiceId = request.ServiceId }, PacketId.ShopCommandResponse); return 0; }, token);
            return;
        }
```
*`FieldServer/World/FieldRuntime.cs:515-522`*

`CanUseServiceAsync`는 `OnLoopAsync`로 **게임 루프 스레드에서** 월드 상태를 읽는다(12·13장). 조건은 다섯이다. 플레이어가 월드에 있고 요청한 세션 그 플레이어이며, **죽지 않았고**, **맵을 건너는 중이 아니며**, 현재 맵에 그 서비스가 있고 상점이며 **내 좌표가 그 NPC 반경 안**이다. 하나라도 어긋나면 DB를 부르지 않고 `InvalidRequest`로 응답한다. 클라이언트는 이 값을 "NPC에게 가까이 다가간 뒤 다시 시도한다"로 보여 준다(21.3.15절).

반경 판정은 `SharedWorld/TownService`에 있다.

```csharp
    public bool InRange(float x, float y)
        => float.IsFinite(x) && float.IsFinite(y) && (x - X) * (x - X) + (y - Y) * (y - Y) <= Radius * Radius;

    public static TownService? Find(int id)
        => MapCatalog.MapIds.SelectMany(mapId => MapCatalog.TryGet(mapId, out var map) ? map.Services : [])
            .SingleOrDefault(service => service.Id == id);
```
*`SharedWorld/TownService.cs:16-21`*

`float.IsFinite`로 `NaN`과 무한대를 먼저 거른다. 비교식만으로도 `NaN`은 거짓이 되지만, 반대로 쓰는 코드에서는 통과해 버리는 함정이라 명시적으로 막았다. `ContentExpansionTests`가 경계값(반경 192에서 참, 193에서 거짓)과 `NaN`·무한대로 시험한다.

> **1차 검증은 "있으면 좋은" 검사이지 "있어야 하는" 검사가 아니다.** 같은 요청이 DBWorker까지 와도 가격·재고·소유·lease는 DBWorker가 모두 다시 확인한다. 반경과 생존 여부만은 Field가 게임 월드를 알기 때문에 Field에서만 판정할 수 있다. DBWorker는 캐릭터가 어디에 서 있는지 모른다. 이 두 검사(반경·생존)는 **DB 쪽 방어가 없는 유일한 규칙**이고, 그래서 Field를 우회하는 경로가 생기면 반경 제한도 사라진다. 지금은 DBWorker의 내부 엔드포인트가 내부 키(34장)로 보호되고 Field만 부른다.

Field의 검증 순서를 그림으로 모으면 다음과 같다.

```mermaid
flowchart TD
  A["ShopCommandRequest 도착"] --> B{"세션이 active<br/>이고 같은 입장인가"}
  B -->|"아니오"| B1["조용히 버림<br/>(응답 없음)"]
  B -->|"예"| C{"CommandId가<br/>GUID 형식인가"}
  C -->|"아니오"| X["InvalidRequest 응답"]
  C -->|"예"| D{"Command가 정의된 값이고<br/>수량이 1~100인가"}
  D -->|"아니오"| X
  D -->|"예"| E{"살아 있고 맵 전이 중이 아니며<br/>NPC 반경 안인가"}
  E -->|"아니오"| X
  E -->|"예"| F["DBWorker 호출"]
```

마지막으로 DB 호출이 Field 안에서 **줄 서는 방식**을 보자. `_dbWorker.ShopAsync`는 곧바로 HTTP를 부르지 않고 레인(lane) 큐에 작업을 넣는다.

```csharp
    private readonly Channel<Func<CancellationToken, Task>> _admission = Bounded(64);
    private readonly Channel<Func<CancellationToken, Task>> _save = Bounded(256);
    private readonly Channel<Func<CancellationToken, Task>> _content = Bounded(128);
```
*`FieldServer/Infrastructure/DbOperationProcessor.cs:15-17`*

상점·장비·보상·버리기는 모두 **콘텐츠 레인**을 쓴다. 큐 크기는 128이고, 이 레인을 소비하는 작업은 **하나뿐**이다(`ExecuteAsync`의 `ConsumeAsync(_content.Reader, ...)` 한 줄, `DbOperationProcessor.cs`의 83행). 큐가 가득 차면 `TryWrite`가 실패해 `Overloaded`를 돌려준다(26장의 배압). 이 구조에서 두 가지를 알 수 있다.

1. 한 Field 프로세스 안에서는 상점·장비·보상 DB 호출이 **한 번에 하나씩** 실행된다. 앞 절에서 "두 요청이 동시에 DB로 내려갈 수 있다"고 했지만, 실제로는 이 소비자 하나가 한 줄로 세운다. 같은 캐릭터를 쓰는 writer가 Field 하나뿐이므로 같은 캐릭터의 요청 경쟁은 사실상 이 줄에서 한 번 정리된다.
2. 그럼에도 DBWorker가 **자기 안에서 다시** 동시성을 막는 이유는 이 줄이 영원하지 않기 때문이다. 소비자를 늘리면(처리량 때문에) 줄이 사라진다. 운영 도구(GM 지급, 우편)는 이 줄을 지나지 않는다. DB 계약 검사는 이 줄 없이 DBWorker만 시험한다. 방어를 한 곳에만 두면 그 한 곳이 바뀔 때 방어가 사라진다.

반대로 이 구조의 비용도 있다. 레인이 하나이므로 DB가 느린 순간 **다른 플레이어의 보상·장비 변경까지** 같은 줄에서 기다린다(앞쪽 요청이 느리면 뒤가 모두 밀린다. 줄 맨 앞 막힘, head-of-line blocking). 21.6절에 약점으로 적는다.

### 21.3.7 DBWorker: 한 트랜잭션과 영수증

요청은 `POST /internal/shop/command`로 DBWorker에 도착하고 `EconomyRepository.ShopAsync`가 받는다. 이 클래스의 머리말 주석이 이 장 전체의 요약이다.

```csharp
/// <summary>
/// 재화가 오가는 곳 — 상점, 우편, 거래.
///
/// 세 기능이 한 파일에 있는 이유는 지켜야 할 규칙이 같기 때문이다.
///   1. 값은 서버가 정한다. 가격은 <c>Item.Price</c>에서 읽고 클라이언트가 보낸 숫자는 쓰지 않는다.
///   2. 한 트랜잭션이다. 골드와 아이템이 따로 커밋되면 그 사이가 곧 복사·소실이다.
///   3. 멱등하다. 같은 CommandId 로 두 번 들어와도 한 번만 반영된다 —
///      네트워크가 끊겨 재시도하는 것과 두 번 사려는 것을 서버는 구분할 수 없다.
/// </summary>
public sealed class EconomyRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options,
    ILogger<EconomyRepository>? logger = null, DbWorkerMetrics? metrics = null, GameLogWriter? gameLog = null)
```
*`DBWorkerServer/EconomyRepository.cs:14-24`*

세 규칙은 **값은 서버가 정한다 / 한 트랜잭션이다 / 멱등하다**다. 구현은 `ShopAttemptAsync` 한 메서드에 모여 있고 순서가 중요하다. 그림으로 먼저 보고 코드로 내려간다.

![DBWorker 상점 트랜잭션의 아홉 단계와 롤백 범위](../images/ch21-shop-transaction.svg)

**① 입력 검사와 서비스 확인.**

```csharp
    private async Task<CharacterServiceResponse<ShopResultData>> ShopAttemptAsync(ShopCommandRequestData request, CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.CharacterId <= 0 || !ValidOwner(request.OwnerId) || request.OwnerEpoch <= 0
            || !Enum.IsDefined((ShopCommand)request.Command) || request.Quantity is < 1 or > 100)
            return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);

        var service = TownService.Find(request.ServiceId);
        if (service is null || service.GivesQuests) return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
```
*`DBWorkerServer/EconomyRepository.cs:48-55`*

Field가 이미 거른 값을 **DBWorker가 다시 거른다.** `CommandId`가 GUID인지, `OwnerId`가 비어 있지 않고 96자 이하인지, `OwnerEpoch`가 양수인지, `Command`가 정의된 값인지, 수량이 1~100인지를 본다. DBWorker는 Field 말고도 호출될 수 있는 서비스(운영 도구, 다른 서버)이므로 앞단을 믿지 않는다. `TownService.Find`는 맵 파일에서 서비스 NPC를 찾고, 없거나 퀘스트 NPC면 거절한다.

목록 조회(`List`)는 이 시점에 끝난다. Master DB를 읽기만 하므로 트랜잭션도 lease도 영수증도 필요 없다. `Tradable=1`이고 `Price>0`인 아이템 전부를 읽어 `CanBuy`에 "이 상점 재고에 있는가"를 표시해 돌려준다. 그래서 목록 응답에는 거래 가능한 아이템 전부가 실리고 이 상점에서 살 수 있는 것만 `CanBuy`가 참이다.

**② 쓰기 트랜잭션을 열고 영수증을 확인한다.**

```csharp
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<ShopResultData>(connection, transaction, request.CommandId, "shop", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "shop", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.Unavailable, request.CommandId); }
```
*`DBWorkerServer/EconomyRepository.cs:74-81`*

- `DatabaseWriteGate`는 SQLite에서만 의미가 있다. SQLite는 동시에 쓰는 연결이 하나뿐이라 프로세스 안에서 문을 하나로 줄인다. MySQL·PostgreSQL에서는 빈 객체다.
- `BeginWriteTransactionAsync`는 격리 수준 **Serializable**로 연다(`SharedPersistence/DatabaseDialect.cs`). "읽은 값을 바탕으로 쓰는" 읽기-쓰기 묶음에서 갱신 손실(lost update)을 막는 선택이다. 대가는 직렬화 실패로 인한 재시도 증가다.
- `payloadHash`는 요청 전체를 JSON으로 만들어 SHA-256을 낸 값이다. `CommandId`뿐 아니라 `CharacterId`, `OwnerId`, `OwnerEpoch`, `ItemCode`, `Quantity` 등 **요청의 모든 필드가 지문에 들어간다**.

영수증 확인과 예약의 구현은 다음과 같다.

```csharp
    private async Task<CharacterServiceResponse<T>?> ReceiptAsync<T>(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        await using var command = Command(c, t, "SELECT Operation,PayloadHash,ResponseJson FROM OperationReceipt WHERE RequestId=@id");
        Add(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        if (reader.GetString(0) != operation || reader.GetString(1) != hash) return Fail<T>(EconomyResult.RequestConflict, id);
        return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(reader.GetString(2));
    }

    private async Task<bool> ReserveReceiptAsync(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        try
        {
            await ExecuteAsync(c, t, "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs) VALUES (@id,@operation,@hash,@empty,0)", token,
                ("@id", id), ("@operation", operation), ("@hash", hash), ("@empty", string.Empty));
            return true;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            _logger.LogWarning(exception, "[EconomyRepository.ReserveReceipt] 같은 CommandId가 이미 진행 중이다. Operation: {Operation}", operation);
            return false;
        }
    }

    private Task CompleteReceiptAsync<T>(DbConnection c, DbTransaction t, string id, CharacterServiceResponse<T> response, CancellationToken token)
        => ExecuteAsync(c, t, "UPDATE OperationReceipt SET ResponseJson=@json,CompletedAtUnixMs=@time WHERE RequestId=@id", token,
            ("@id", id), ("@json", JsonSerializer.Serialize(response)), ("@time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
```
*`DBWorkerServer/EconomyRepository.cs:455-482`*

- `ReceiptAsync`는 `RequestId`로 영수증을 찾는다. **없으면** 새 요청이다(null). **있으면** 두 가지다. 종류(`"shop"`)나 지문이 다르면 `RequestConflict`다. "같은 번호로 다른 내용을 보냈다"는 뜻이고 클라이언트 버그이거나 공격이다. 종류와 지문이 모두 같으면 **저장해 둔 응답(`ResponseJson`)을 그대로 재생한다**. 구매를 다시 실행하지 않는다.
- `ReserveReceiptAsync`는 빈 응답으로 영수증 행을 먼저 `INSERT`한다. `RequestId`가 기본키라서 같은 번호를 동시에 INSERT하려는 두 요청 중 하나는 중복키 예외를 받고 `false`를 돌려준다. 그 요청은 `Unavailable`로 끝나 재시도 대상이 된다. 재시도할 때쯤이면 앞선 요청이 커밋했으므로 `ReceiptAsync`가 완료된 응답을 재생한다. "예약"이라는 이름은 이 INSERT가 **요청 하나가 처리 중임을 선점**하는 역할이라 붙었다.
- `CompleteReceiptAsync`는 본체가 끝난 뒤 응답 JSON과 완료 시각을 채운다.

**③ 시각과 소유권을 확인한다.**

```csharp
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var gold = await OwnedGoldAsync(connection, transaction, request.CharacterId, request.OwnerId, request.OwnerEpoch, now, token);
            if (gold is null) { await transaction.RollbackAsync(token); return Fail<ShopResultData>(EconomyResult.Unavailable, request.CommandId); }
```
*`DBWorkerServer/EconomyRepository.cs:83-85`*

`now`는 서버 시계가 아니라 **DB의 시각**이다. writer lease 만료 판정이 DBWorker 여러 대나 Field와 시계가 어긋나도 갈리지 않도록 하는 규칙이다(27장). 소유권 확인은 다음 질의다.

```csharp
    private async Task<long?> OwnedGoldAsync(DbConnection connection, DbTransaction transaction, long characterId, string ownerId, long ownerEpoch, long now, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Character.Gold FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
            + " AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", characterId); Add(command, "@owner", ownerId); Add(command, "@epoch", ownerEpoch); Add(command, "@now", now);
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? Convert.ToInt64(reader.GetValue(0)) : null;
    }
```
*`DBWorkerServer/EconomyRepository.cs:433-443`*

한 질의가 세 가지를 동시에 한다.

1. **그 캐릭터가 존재하고 삭제되지 않았는가** (`IsDelete=0`).
2. **요청한 쪽이 지금 writer인가.** `CharacterRuntime.OwnerId`, `OwnerEpoch`가 요청의 값과 같고 `LeaseExpiresAtUnixMs`가 `now` 이후여야 한다. 옛 epoch나 만료된 lease로 온 요청은 한 행도 돌려받지 못한다.
3. **현재 골드를 돌려주고 행을 잠근다.** MySQL·PostgreSQL에서는 `FOR UPDATE`가 붙어 이 캐릭터의 `Character`·`CharacterRuntime` 행을 트랜잭션이 끝날 때까지 잠근다. 다른 트랜잭션이 같은 캐릭터를 읽어 쓰려면 기다려야 한다. SQLite는 위의 쓰기 문이 대신한다.

null이 돌아오면(`gold is null`) 롤백하고 `Unavailable`을 돌려준다. 이름은 "일시적 불가"지만 이 경우의 실제 원인은 lease를 잃은 것이라 **재시도해도 계속 실패한다**. `RetryDatabaseFailureAsync`는 `Unavailable`만 보면 세 번까지 다시 시도하므로 이 경우 불필요한 두 번이 생긴다. 이름이 두 가지 원인(DB가 잠깐 안 됨, 자격 없음)을 한 값에 뭉친 결과다. 21.6절에 적는다.

> **순서가 중요하다.** 영수증 조회가 소유권 확인보다 앞에 있으므로, 이미 완료된 요청을 다시 보내면 lease가 그새 만료됐더라도 **저장된 응답이 재생된다**. 새 쓰기가 없으니 해롭지 않고, 응답을 못 받았을 뿐인 클라이언트가 결과를 영영 못 아는 상황을 피한다.

**④ 본체 실행과 커밋.**

```csharp
            var result = (ShopCommand)request.Command == ShopCommand.Buy
                ? await BuyAsync(connection, transaction, request, gold.Value, token)
                : await SellAsync(connection, transaction, request, gold.Value, token);
            if (result.Result != 0) { await transaction.RollbackAsync(token); return result; }

            await CompleteReceiptAsync(connection, transaction, request.CommandId, result, token);
            await transaction.CommitAsync(token);
```
*`DBWorkerServer/EconomyRepository.cs:87-93`*

`result.Result != 0`이면 **롤백한다.** 롤백은 본체의 INSERT·UPDATE뿐 아니라 ②에서 예약한 영수증도 함께 되돌린다. 실패한 요청은 영수증으로 남지 않는다. 같은 `CommandId`로 다시 보내면 **새 요청으로** 처음부터 실행된다. 골드가 부족해서 실패한 뒤 몬스터를 잡아 골드를 얻고 같은 요청을 재전송하면 이번에는 성공할 수 있다. 영수증이 "성공한 것"의 기록이라는 뜻이다.

성공이면 응답을 영수증에 채우고(`CompleteReceiptAsync`) **커밋**한다. 골드, 가방, 영수증이 한꺼번에 보이게 되는 시점은 이 한 줄이다. 그 전에는 어떤 실패도 흔적을 남기지 않는다.

**⑤ 커밋 뒤에만 로그를 쌓는다.** 코드의 `gameLog?.Enqueue(...)`는 `CommitAsync` 다음에 있다. 롤백된 거래가 로그에 남으면 정산이 어긋나기 때문이다. 로그는 큐가 차면 버려질 수 있는 **사본**이고(21.3.14절), 로그 적재 실패가 거래를 되돌리지 않는다.

마지막으로 일시 오류 재시도다.

```csharp
    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)EconomyResult.Unavailable || attempt == 3) return last;
            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20)), token);
        }

        return last!;
    }
```
*`DBWorkerServer/EconomyRepository.cs:522-535`*

최대 세 번, 20ms·40ms에 0~20ms 지터를 더한 지수 백오프다. **이 재시도가 안전한 이유는 앞의 설계 전체다.** 모든 시도가 같은 `CommandId`와 같은 지문을 쓰고, 실패한 시도는 롤백으로 흔적이 없으며, 성공한 시도는 영수증이 재생해 준다. 재시도가 안전하지 않은 쓰기에는 이런 재시도를 걸면 안 된다.

### 21.3.8 구매 본체

본체의 첫 부분은 "살 수 있는 것인가"를 검사한다.

```csharp
    private async Task<CharacterServiceResponse<ShopResultData>> BuyAsync(DbConnection connection, DbTransaction transaction,
        ShopCommandRequestData request, long gold, CancellationToken token)
    {
        if (TownService.Find(request.ServiceId)?.Stock.Contains(request.ItemCode) != true)
            return Fail<ShopResultData>(EconomyResult.NotTradable, request.CommandId);
        var item = await ItemAsync(request.ItemCode, token);
        if (item is null) return Fail<ShopResultData>(EconomyResult.NotFound, request.CommandId);
        var (price, tradable, maxStack) = item.Value;
        // 가격이 0인 아이템은 상점에서 팔지 않는다. 0원 구매를 허용하면 골드 없이 무한히 얻는 통로가 된다.
        if (price <= 0 || !tradable) return Fail<ShopResultData>(EconomyResult.NotTradable, request.CommandId);

        var cost = (long)price * request.Quantity;
        if (gold < cost) return Fail<ShopResultData>(EconomyResult.NotEnoughGold, request.CommandId);
```
*`DBWorkerServer/EconomyRepository.cs:106-118`*

- **재고 확인**: 요청한 `ItemCode`가 그 상점(`TownService.Find(ServiceId).Stock`)의 재고 목록에 있어야 한다. 재고는 맵 JSON에서 오고 클라이언트가 말하는 것이 아니다. 위조한 `ItemCode`나 다른 상점의 품목은 `NotTradable`이다.
- **Master 조회**: `ItemAsync`는 `Price`·`Tradable`·`MaxStack`을 Master DB에서 읽는다. 읽기 전용 연결을 **새로** 열고 Game DB 트랜잭션과 무관하게 읽는다(서로 다른 DB라 하나의 트랜잭션에 묶을 수 없다).
- **가격 0 방어**: 주석 그대로 "가격이 0인 아이템은 상점에서 팔지 않는다. 0원 구매를 허용하면 골드 없이 무한히 얻는 통로가 된다." 데이터 오류 하나(가격 칸을 비움)가 곧 무한 생성이 되지 않게 코드가 한 번 더 막는다.
- **`(long)price * request.Quantity`**: 먼저 `long`으로 올린 뒤 곱한다. `int` 가격과 수량(최대 100)의 곱이 `int`를 넘어도 넘치지 않는다. 가격은 `Item.Price INT`, 수량 상한은 100이므로 곱은 약 2,147,483,647 × 100 = 2.1×10¹¹로 `long`의 한참 아래다.
- **`gold < cost`**: 잠금으로 읽은 현재 골드와 비교한다. 이 비교가 성립하는 동안 다른 트랜잭션이 이 골드를 바꿀 수 없다는 보장이 `OwnedGoldAsync`의 `FOR UPDATE`다.

뒷부분은 용량 검사, 행 추가, 골드 차감이다.

```csharp
        var owned = Convert.ToInt32(await ScalarAsync(connection, transaction,
            "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", request.CharacterId)));
        var slots = (request.Quantity + maxStack - 1) / maxStack;
        if (owned + slots > options.InventoryCapacity) return Fail<ShopResultData>(EconomyResult.InventoryFull, request.CommandId);

        for (var remaining = request.Quantity; remaining > 0;)
        {
            var quantity = Math.Min(remaining, maxStack);
            await ExecuteAsync(connection, transaction, "INSERT INTO CharacterItem (CharacterId,Code,Quantity) VALUES (@id,@code,@quantity)", token,
                ("@id", request.CharacterId), ("@code", request.ItemCode), ("@quantity", quantity));
            remaining -= quantity;
        }

        var left = gold - cost;
        await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
            ("@gold", left), ("@id", request.CharacterId));
        return Ok(new ShopResultData { Gold = left, ItemCode = request.ItemCode, Quantity = request.Quantity }, request.CommandId);
```
*`DBWorkerServer/EconomyRepository.cs:120-136`*

- **용량 검사**: 지금 `Status=0`인 행의 수(`owned`)에 이번에 필요한 칸 수(`slots = ceil(수량 / MaxStack)`)를 더해 `InventoryCapacity`(기본 64)를 넘으면 `InventoryFull`이다. 이 검사는 **쓰기보다 앞**에 있으므로 가방이 가득하면 골드는 빠지지 않는다. 같은 트랜잭션 안이라 검사와 쓰기 사이에 다른 요청이 칸을 채울 수도 없다.
- **행 추가**: 수량을 `MaxStack` 단위로 쪼개 행을 INSERT한다. 재료 4개를 사면 한 행(수량 4), 재료 150개를 사려 해도 상한 100이라 99+1로 두 행이다. **이미 가진 같은 재료 칸에 합치지 않는다.** 이 점은 21.6절에서 짚는다. 이미 재료를 4개 가진 상태에서 4개를 더 사면 칸이 둘(4, 4)이 된다.
- **골드 차감**: `UPDATE Character SET Gold=@gold`에 **절대값**(`left = gold - cost`)을 넣는다. `Gold = Gold - @cost` 같은 상대 갱신이 아니다. 앞에서 읽은 `gold`가 잠금 아래에서 읽은 값이라 이 방식이 안전하다. 잠금이 없다면 절대값 쓰기는 갱신 손실의 전형이다. 잠금에 기대는 선택이므로 잠금이 빠지면 같이 무너진다.

이 두 쓰기(행 추가와 골드 차감)와 영수증 완료가 한 트랜잭션이므로 "골드만 빠지고 아이템이 안 들어오는" 상태는 외부에서 볼 수 없다. 다만 이를 **시험하는 방식**은 약하다. 중간에 실패를 주입해서 롤백을 확인하는 검사는 없다(21.6절).

### 21.3.9 판매 본체

판매는 클라이언트가 **어느 칸을 팔지**(`CharacterItemId`)만 알려 준다. 가격과 수량은 서버가 정한다.

```csharp
    private async Task<CharacterServiceResponse<ShopResultData>> SellAsync(DbConnection connection, DbTransaction transaction,
        ShopCommandRequestData request, long gold, CancellationToken token)
    {
        if (request.CharacterItemId <= 0) return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
        // 장착 중인 아이템은 팔 수 없다. 먼저 벗어야 한다 — 장착 상태로 사라지면 장비 슬롯이 없는 아이템을 가리킨다.
        if (await ScalarAsync(connection, transaction, "SELECT Slot FROM CharacterEquipment WHERE CharacterId=@id AND CharacterItemId=@item", token,
                ("@id", request.CharacterId), ("@item", request.CharacterItemId)) is not null)
            return Fail<ShopResultData>(EconomyResult.Equipped, request.CommandId);

        int code;
        int quantity;
        await using (var command = Command(connection, transaction,
            "SELECT Code,Quantity FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0"))
        {
            Add(command, "@item", request.CharacterItemId);
            Add(command, "@id", request.CharacterId);
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) return Fail<ShopResultData>(EconomyResult.NotFound, request.CommandId);
            code = Convert.ToInt32(reader.GetValue(0));
            quantity = Convert.ToInt32(reader.GetValue(1));
        }

        var item = await ItemAsync(code, token);
```
*`DBWorkerServer/EconomyRepository.cs:139-161`*

- `request.CharacterItemId <= 0`이면 거절한다.
- **장착 중이면 거절한다.** 장비 슬롯 표에서 이 아이템을 가리키는 행이 있으면 `Equipped`다. 주석이 이유를 말한다. 장착한 채로 사라지면 장비 슬롯이 없는 아이템을 가리키게 된다.
- **본인 소유와 정상 상태를 한 질의로 확인한다.** `WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0`. 남의 `CharacterItemId`를 보내거나 이미 판 칸이면 한 행도 안 나와 `NotFound`다. 소유 확인이 별도 검사가 아니라 **조회 조건 안에** 있다는 점이 요점이다. 남의 아이템 번호를 아는 것만으로는 아무것도 못 한다.
- 수량은 **DB에서 읽은** `quantity`를 쓴다. 요청의 `Quantity`는 판매에서 쓰이지 않는다(Field가 범위 1~100만 확인한다).

뒷부분은 판매 처리다.

```csharp
        if (item is null || !item.Value.Tradable) return Fail<ShopResultData>(EconomyResult.NotTradable, request.CommandId);

        // Status=3 이 "팔았음"이다. 지우지 않는 이유는 버리기(Status=2)와 같다 — 이력이 남아야 CS에 답할 수 있다.
        var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterItem SET Status=3 WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
            ("@item", request.CharacterItemId), ("@id", request.CharacterId));
        if (rows != 1) return Fail<ShopResultData>(EconomyResult.NotFound, request.CommandId);

        var earned = (long)item.Value.Price * quantity * SellPermille / 1000;
        var left = gold + earned;
        await ExecuteAsync(connection, transaction, "UPDATE Character SET Gold=@gold WHERE CharacterId=@id", token,
            ("@gold", left), ("@id", request.CharacterId));
        return Ok(new ShopResultData { Gold = left, ItemCode = code, Quantity = quantity }, request.CommandId);
```
*`DBWorkerServer/EconomyRepository.cs:162-173`*

- **`Tradable`이 아니면 거절**: 귀속 아이템(시작 장비, 보스 확정 무기)은 못 판다.
- **`UPDATE ... SET Status=3 WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0`와 `rows != 1` 검사.** 이것이 **두 번 파는 것을 막는 마지막 문**이다. 같은 칸을 두 요청이 동시에 팔려 해도 이 조건부 UPDATE는 먼저 도착한 쪽만 한 행을 바꾼다. 나머지는 `rows == 0`이라 `NotFound`다. 앞의 SELECT가 놓쳐도 이 UPDATE가 막는다. 방어가 겹겹이다.
- **판매가**: `(long)price * quantity * SellPermille / 1000`이다. `SellPermille`은 500으로 고정된 상수이고, 판매가는 구매가의 50%다. 사고팔기를 반복해 골드를 불리지 못하게 한다(재료 60골드 구매, 30골드 판매). 정수 나눗셈이라 소수점 이하는 버린다.
- 판매도 **Gold 절대값 쓰기**다.

판매는 NPC의 재고를 보지 않는다. 상인에게 대장장이에게서 산 모자를 팔 수 있다(21.7절의 실험 8로 확인했다). "이 NPC는 이것을 판다"와 "이 NPC는 이것을 산다"는 서로 다른 규칙이고, 이 저장소에서 사는 쪽은 `Tradable`만 본다.

### 21.3.10 결과를 Field 메모리에 반영하기

DBWorker가 응답하면 Field로 돌아와 메모리 사본을 갱신한다.

```csharp
        // 인벤토리는 바뀐 뒤에만 다시 읽는다. 실패한 요청까지 다시 읽으면 DB 왕복이 두 배가 된다.
        var equipment = result.Result == 0 && (ShopCommand)request.Command != ShopCommand.List ? await _dbWorker.LoadEquipmentAsync(_options.WorldId, player.Admission.CharacterId, token) : null;
        await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player) return 0;
            if (result.Result == 0 && result.Data is not null && (ShopCommand)request.Command != ShopCommand.List) current.SetGold(result.Data.Gold);
            if (equipment is { Result: 0, Data: not null })
            {
                current.ChangeEquipment(equipment.Data);
                QueuePublic(current, new EquipmentInventoryResponse { Result = 0, State = current.Equipment }, PacketId.EquipmentInventoryResponse);
            }

            QueuePublic(current, new ShopCommandResponse
            {
                Result = (short)result.Result, CommandId = request.CommandId, Gold = current.Gold,
                Command = request.Command, ServiceId = request.ServiceId, Entries = result.Data?.Entries ?? [],
            }, PacketId.ShopCommandResponse);
            if (result.Result == 0) QueuePublic(current, current.Progress(), PacketId.CharacterProgress);
            return 0;
        }, token);
```
*`FieldServer/World/FieldRuntime.cs:538-557`*

이 구간을 순서대로 읽는다.

1. 성공(`Result == 0`)이고 `List`가 아닐 때만 `LoadEquipmentAsync`로 가방 전체를 DB에서 **다시 읽는다**. 주석대로 실패한 요청까지 다시 읽으면 DB 왕복이 두 배가 된다.
2. 이후는 **게임 루프 스레드에서** 한다(`OnLoopAsync`). 그 사이에 플레이어가 나갔거나 다른 입장으로 바뀌었다면(`current != player`) 아무것도 하지 않는다.
3. 성공이면 응답의 `Gold`를 `SetGold`로 바로 반영한다. 그리고 재조회가 성공했으면 `ChangeEquipment`로 가방 사본을 통째로 바꾼다. `ChangeEquipment`가 `Gold = equipment.Gold`로 **DB에서 막 읽은 골드를 다시 덮어쓴다**(21.3.12절의 코드). 두 번 쓰는 것처럼 보이지만 이 덕에 영수증 재생이 낡은 `Gold`를 돌려줘도 곧바로 DB 값이 바로잡는다. 영수증에 저장된 응답에는 **그 시점의 골드**가 들어 있기 때문이다.
4. 클라이언트에는 `ShopCommandResponse`(현재 골드 포함)를 보내고, 성공이면 `CharacterProgress`도 보낸다.

여기서 **원본은 DB, Field의 값은 사본**이라는 원칙이 구체적으로 드러난다. 사본은 DB 응답이 성공했을 때만 바뀌고, 실패했을 때는 바뀌지 않는다. Field가 메모리에서 먼저 골드를 깎고 DB에 쓰는 순서였다면, DB 쓰기가 실패할 때 되돌려야 하고 되돌리기가 틀리면 복제나 소실이 된다. 이 순서(DB 먼저, 메모리는 결과로 갱신)는 그 문제를 만들지 않는다.

### 21.3.11 장비 장착과 해제

장비 변경은 같은 틀(영수증 → lease → 본체)에 본체만 다르다. 입력 검사부터 보자.

```csharp
    private async Task<CharacterServiceResponse<EquipmentStateData>> ChangeEquipmentAttemptAsync(EquipmentSaveRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.CommandId) || request.CharacterId <= 0 || !ValidOwner(request.OwnerId)
            || request.OwnerEpoch <= 0 || !Enum.IsDefined((EquipmentSlotCode)request.Slot)
            || request.CharacterItemId < 0 || request.ExpectedVersion < 0)
            return Fail<EquipmentStateData>(CharacterServiceResult.InvalidRequest, id: request.CommandId);
```
*`DBWorkerServer/CharacterRepository.cs:230-235`*

`Slot`이 정의된 열거값인지, `CharacterItemId`가 0 이상인지(0은 해제), `ExpectedVersion`이 0 이상인지를 본다. 이후 영수증 확인·예약, DB 시각까지는 21.3.7절과 같다. 다음은 소유권이다.

```csharp
            var level = await ScalarAsync(connection, transaction,
                "SELECT Level FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now",
                token, ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now));
            if (level is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<EquipmentStateData>(CharacterServiceResult.OwnershipMismatch, id: request.CommandId);
            }
```
*`DBWorkerServer/CharacterRepository.cs:250-257`*

상점은 골드를 읽으려고 lease 질의를 했고, 장비는 **레벨**을 읽으려고 한다. 같은 owner·epoch·만료 조건에 `Level`을 돌려받는다. 아래 장착 레벨 제한이 이 값을 쓴다.

본체는 세 겹이다.

```csharp
            if (request.CharacterItemId > 0)
            {
                var ownedCode = await ScalarAsync(connection, transaction,
                    "SELECT Code FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
                    ("@item", request.CharacterItemId), ("@id", request.CharacterId));
                requestedMaster = ownedCode is null ? null : catalog.SingleOrDefault(item => item.Code == Convert.ToInt32(ownedCode));
                if (requestedMaster is null || requestedMaster.Slot != request.Slot || requestedMaster.LimitLevel > Convert.ToInt32(level))
                {
                    await transaction.RollbackAsync(token);
                    return Fail<EquipmentStateData>(CharacterServiceResult.InvalidRequest, id: request.CommandId);
                }
            }

            object itemValue = request.CharacterItemId == 0 ? DBNull.Value : request.CharacterItemId;
            var rows = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterEquipment SET CharacterItemId=@item, Version=Version+1 WHERE CharacterId=@id AND Slot=@slot AND Version=@version",
                token, ("@item", itemValue), ("@id", request.CharacterId), ("@slot", request.Slot), ("@version", request.ExpectedVersion));
            if (rows != 1)
            {
                await transaction.RollbackAsync(token);
                return Fail<EquipmentStateData>(CharacterServiceResult.VersionConflict, id: request.CommandId);
            }
```
*`DBWorkerServer/CharacterRepository.cs:259-280`*

1. **아이템 검증** (`CharacterItemId > 0`일 때, 즉 장착일 때): 그 칸이 **이 캐릭터의 `Status=0` 행**이어야 한다(`ownedCode`). 그 `Code`로 Master 카탈로그에서 마스터를 찾고, 마스터의 **`Slot`이 요청의 `Slot`과 같아야** 하며, **`LimitLevel`이 캐릭터 레벨 이하**여야 한다. 하나라도 어긋나면 `InvalidRequest`다. 모자를 무기 슬롯에 끼우거나, 레벨이 모자란 아이템을 끼우거나, 남의 아이템 번호를 쓰는 일이 여기서 막힌다. `SlotOf(Type)`가 `Type` 문자열("Hat", "Weapon" 등)에서 슬롯 번호를 결정하는 표이므로 슬롯은 **아이템 종류가 정하고 클라이언트가 정하지 않는다**. 클라이언트가 보내는 `Slot`은 의도를 말하는 것이고 서버가 그 의도가 아이템과 맞는지 확인한다.
2. **해제**(`CharacterItemId == 0`): 아이템 검증을 건너뛰고 `NULL`을 쓴다.
3. **낙관적 버전 검사**: `UPDATE CharacterEquipment SET CharacterItemId=@item, Version=Version+1 WHERE CharacterId=@id AND Slot=@slot AND Version=@version`. `Version`이 요청의 `ExpectedVersion`과 같을 때만 한 행이 바뀐다. 아니면 `rows != 1`이고 `VersionConflict`다.

세 번째가 흥미롭다. 서버는 이미 lease와 트랜잭션으로 동시 쓰기를 막고 있는데 왜 또 버전을 보는가? 동시성이 아니라 **클라이언트가 낡은 화면을 보고 있는 경우**를 막으려는 것이다. 창을 둘 띄워 한쪽에서 모자를 바꾼 뒤 다른 쪽(낡은 `Version`을 가진)에서 "해제"를 누르면, 사용자는 지금 보이는 모자를 벗는 줄 알았지만 서버에는 다른 모자가 끼워져 있다. 서버가 "네가 본 상태가 아직 맞을 때만 바꾼다"고 확인하면, 낡은 화면의 행동이 현재 상태를 뒤엎지 못한다. 거절된 요청의 응답에는 **현재 상태**가 실려 가서 클라이언트가 화면을 고칠 수 있다.

**장비 변경이 확인하지 않는 것**도 있다. 직업 제한이 없다. `전사형 무기`라는 이름이 붙어 있어도 `Type`이 `Weapon`이고 레벨이 충분하면 마법사가 낄 수 있다. 시작할 때 자기 직업의 그림 번호를 고르는 것은 캐릭터 생성의 기본값이지 규칙이 아니다. 죽었거나 맵을 건너는 중인 캐릭터도 Field 쪽에서는 막지 않는다(`ChangeEquipmentAsync`는 `CanUseService` 같은 상태 검사를 하지 않는다). DB 변경으로 끝나므로 위험은 없지만, 전투 중 장비를 바꾸는 규칙이 의도라면 아직 없는 것이다.

`UNIQUE`와의 관계도 짚어 둔다. 슬롯은 **아이템 종류가 정한다**는 규칙(위 1번) 때문에 한 아이템이 두 슬롯에 갈 수 없다. `CharacterItemId`의 `UNIQUE` 제약은 그 규칙이 깨지는 버그가 생겼을 때 DB가 마지막으로 막아 주는 이중 안전장치다(21.4.5절).

### 21.3.12 능력치 합산과 Field 반영

장비가 바뀌면 능력치가 바뀌어야 한다. 계산은 Field의 `PlayerState`에 있다.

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
```
*`FieldServer/World/PlayerState.cs:117-126`*

- 기본 능력치는 직업과 레벨로 표(`StatCatalog`)에서 읽는다(19장).
- 장착한 `CharacterItemId` 집합을 만들고, 가방 목록에서 **그 번호를 가진 아이템**만 골라 `Attack`·`Defence`를 더한다. 가방에만 있고 장착하지 않은 아이템은 합산되지 않는다. 장착 슬롯이 가리키는데 가방 목록에 없는 번호는 조용히 0으로 처리된다.
- `_statsDirty`는 "다시 계산할 때가 됐다"는 표지다. 계산은 값이 **필요해질 때**(`Attack` 속성을 읽을 때) 한 번만 한다.

바꾸는 곳은 한 군데다.

```csharp
    public void ChangeEquipment(EquipmentStateData equipment)
    {
        Equipment = equipment;
        Gold = equipment.Gold;
        _statsDirty = true;
        Touch();
    }
```
*`FieldServer/World/PlayerState.cs:304-310`*

장비 상태를 통째로 갈아 끼우고 `Gold`도 같은 값으로 맞추고 표지를 켠다. 장착 변경, 상점 구매·판매, 버리기가 모두 이 메서드를 지난다. `CombatStatTests`가 이 합산을 시험한다. 장착한 장비의 공격·방어가 기본값에 더해지는지(기본 10 + 5 = 15), 가방에만 있는 장비는 더해지지 않는지를 본다.

실제 피해 계산에서 이 값이 어떻게 쓰이는지(`최종 공격력 = (직업 기본 + 장착 장비 합) × 버프`)는 19·20장이 이어서 다룬다. 여기서 확인할 것은 두 가지다. **능력치는 서버가 장비 목록에서 계산하고 클라이언트는 보낼 길이 없다.** 그리고 계산 근거인 `Equipment`는 DB에서 읽은 사본이다.

DB 변경이 끝난 뒤 Field(`FieldRuntime.ChangeEquipmentAsync`)가 하는 일은 다음과 같다.

- `player.CreateEquipmentSave(request)`가 DBWorker 요청을 만든다. `OwnerId`와 `OwnerEpoch`는 **`PlayerState`에서** 꺼내고 클라이언트의 요청에서는 `Slot`, `CharacterItemId`, `ExpectedVersion`, `CommandId`만 가져온다.
- 성공이면 `ChangeEquipment`로 사본을 바꾼다. **실패해도** `State = current.Equipment`를 응답에 싣는다. 낡은 화면을 고칠 현재 상태를 돌려주는 것이다.
- 성공했을 때만 두 가지를 더 보낸다. 시전자에게 `CharacterProgress`(새 능력치), 시야 안의 모두(`ViewersOf`)에게 `AppearanceChanged`(새 외형). 외형이 같은 맵의 모두에게 보여야 하기 때문이다. 골드와 가방은 본인에게만 간다. `PlayerAppearance.Version`이 슬롯 `Version`의 합이라 클라이언트가 외형 변경을 알아채는 데 쓸 수 있다.
- 마지막 `current.RouteEpoch != routeEpoch` 검사는 요청을 보낸 뒤 입장 경로가 바뀐(재접속·Gateway 교체) 세션이면 응답을 버리는 문이다(11장).

### 21.3.13 같은 틀을 쓰는 다른 경로: 버리기·우편·거래·드롭

상점·장비 말고도 소유물을 바꾸는 경로가 몇 있다. 모두 같은 틀의 변주다.

| 경로 | 영수증 종류 | lease 확인 | 본체의 중복 방지 | 게임 로그 |
| --- | --- | --- | --- | --- |
| 상점 구매·판매 | `shop` | 있음 (`OwnedGoldAsync`) | 판매: `Status=0` 조건부 UPDATE | `currency` |
| 장비 변경 | `equipment-change` | 있음 | `Version` 조건부 UPDATE | 없음 |
| 버리기 | `item-discard` | 있음 | `Status=0` 조건부 UPDATE | `item_loss` |
| 우편 수령 | `mail-claim` | 있음 | `ClaimedAtUnixMs=0` 조건부 UPDATE | `item_gain`(아이템만) |
| 우편 발송 | `mail-send` | 없음 (운영 도구 전용) | 영수증뿐 | 없음 |
| 거래 정산 | `trade` | **없음** | 행의 `CharacterId` 이동 | `currency`(골드만) |
| GM 지급 | `gm-item` | 없음 (운영 도구 전용) | 영수증 + 용량 | `item_gain` |
| 몬스터 보상(드롭) | `combat-reward` | 있음 | 영수증, 스택 UPDATE | `item_gain`, `currency` |

표의 몇 칸은 코드를 읽고 나서야 알 수 있는 사실이다. **버리기**는 판매와 같은 모양이다(`Status=2`로 바꾸는 조건부 UPDATE, 바뀐 행이 하나가 아니면 롤백). **우편 수령**은 아이템과 골드를 같은 트랜잭션에서 주고 `UPDATE Mail SET ClaimedAtUnixMs=@now WHERE MailId=@mail AND ClaimedAtUnixMs=0`으로 수령 표시를 **조건부로** 건다. 주석 그대로 "두 요청이 같은 우편을 동시에 열어도 여기서 하나만 통과한다." 조회에서도 그 행을 `FOR UPDATE`로 잠그지만 마지막 조건이 **잠금이 빠져도 남는 방어**다. 계약 검사가 두 수령 요청을 동시에 보내 하나만 성공하는 것을 확인한다.

**거래 정산**은 아이템을 복사하지 않고 소유자를 바꾼다.

```csharp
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
*`DBWorkerServer/EconomyRepository.cs:420-428`*

`UPDATE CharacterItem SET CharacterId=@to WHERE CharacterItemId=@item`이다. 행을 지우고 새로 만드는 대신 **같은 행의 주인만 바꾸므로** 어떤 순간에도 세상에 같은 `CharacterItemId`는 하나다. 거래 중간에 프로세스가 죽어도 트랜잭션이 롤백되므로 어느 쪽도 아이템을 잃거나 복사하지 않는다. 정산의 전체 흐름(양쪽 확인, 두 캐릭터를 같은 순서로 잠가 교착을 피하기)은 22장이 다룬다. 이 표에서 짚을 점은 **정산 메서드가 (고치기 전에는) lease를 검사하지 않았다**는 것이다. 정산 요청에 lease 쌍(`OwnerId`·`OwnerEpoch`)이 실려 있지 않아 호출하는 Field의 거래 상태 기계를 믿었다. 지금은 두 캐릭터의 lease 쌍이 요청에 실리고 DBWorker가 잠금 읽기로 확인한다(22.4.5). 21.6절에 약점으로 적는다.

**드롭**(19장)은 같은 아이템을 가진 칸에 **합쳐 넣는다.** `CombatRepository.TryStackAsync`는 `MaxStack`이 1보다 크고 `Quantity`가 아직 상한 아래인 칸을 하나 골라 `Quantity+1`을 하는 단일 UPDATE라서 읽고 쓰는 틈이 없다. 반면 상점 구매는 이 함수를 쓰지 않는다(21.3.8절). **드롭은 합치고 구매는 안 합친다**는 불일치가 지금 코드의 모습이다.

### 21.3.14 경제 로그

DBWorker는 거래가 커밋된 뒤 게임 로그에 한 줄을 쌓는다.

```csharp
            gameLog?.Enqueue(new GameEventRecord
            {
                EventType = GameEventType.CurrencyChange, OccurredAtUnixMs = now, WorldId = options.WorldId,
                CharacterId = request.CharacterId, IntA = result.Data!.Gold - gold.Value, IntB = result.Data.Gold,
                Detail = (ShopCommand)request.Command == ShopCommand.Buy ? "shop_buy" : "shop_sell",
            });
```
*`DBWorkerServer/EconomyRepository.cs:94-99`*

`CurrencyChange`(문자열 `currency`)는 `IntA`에 **변화량**(부호 있음), `IntB`에 **변화 뒤 잔액**을 담는다. `Detail`에 경로를 적는다. 로그는 별도의 Log DB로 간다(`GameLogWriter`가 큐 8,192·200줄 단위로 적재). 큐가 가득 차면 **버린다**. 조용히 사라지지 않도록 버린 수를 지표로 센다. `docs/operations-runbook.md#game-log`가 이 정책을 "한 줄도 잃으면 안 되는 것은 이 길로 보내지 않는다. 재화·아이템의 실제 증감은 Game DB 트랜잭션 안에서 확정된다. 여기 남는 로그는 사실의 사본이다"라고 적는다. 정산의 원본은 Game DB이고 로그는 분석용이라는 뜻이다.

그렇다면 로그는 **무엇을 남기는가**를 코드에서 읽어 정리해 보자.

| 경로 | 남기는 사건 | 남기지 않는 것 |
| --- | --- | --- |
| 상점 구매·판매 | `currency` (`shop_buy` / `shop_sell`, 변화량·잔액) | 아이템 획득·소멸 |
| 우편 수령 | `item_gain` (`mail`, 아이템 코드·수량) | 우편의 골드 |
| 거래 정산 | `currency` (`trade`, 변화량만, 잔액은 0) | 아이템 이동 |
| 버리기 | `item_loss` (`discard`) | — |
| 퀘스트 보상 | `currency` (`quest`) | 확정 보상 아이템 |
| 몬스터 보상 | `item_gain` (`npc_drop`), `currency` (`npc_kill`) | — |
| GM 지급 | `item_gain` (`gm_grant`) | — |
| 장비 변경 | (없음) | — |

여기서 **`docs/operations-runbook.md#game-log`와 코드가 어긋난 곳**이 나온다. 문서는 `item_gain`의 획득 경로에 `shop`이 있고 `currency`의 사유에 `shop`이 있다고 적지만 실제 상점 거래는 `item_gain`을 남기지 않고, `currency`의 `Detail`은 `shop`이 아니라 `shop_buy`·`shop_sell`이다. 판매·거래·퀘스트로 **사라지거나 들어온 아이템은 로그에 없다**. 이 사실은 운영 도구에 직접 영향을 준다. `LoginServer`의 아이템 복구(`OpsService.RestoreItemAsync`)는 **게임 로그의 `item_loss` 한 줄을 근거로** 그 아이템을 되돌려 준다. 근거 없이 지급하면 그 경로가 복사 통로가 되기 때문이다. 그런데 `item_loss`를 남기는 곳은 현재 **버리기뿐**이다. 상점에서 잘못 판 아이템은 복구 도구로 되살릴 근거가 없다.

잔액 열(`IntB`)이 있는 로그는 **재화 흐름 감사**의 재료가 된다. 한 캐릭터의 `currency` 줄을 시간순으로 놓으면 `이전 잔액 + 변화량 = 이번 잔액`이 항상 성립해야 하고, 한 줄이라도 안 맞으면 그 사이에 로그를 거치지 않은 골드 변동이 있었다는 뜻이다. 다만 현재 로그로는 이 감사를 **제대로 할 수 없다.** 거래는 잔액을 기록하지 않고(`IntB`가 0), 우편의 골드와 퀘스트·거래의 아이템은 남지 않으며, 로그 큐가 차면 줄이 버려진다. 감사 질의 자체도 저장소에 없다. 21.6절의 "상용과의 거리"에서 다시 다룬다.

### 21.3.15 클라이언트 쪽: 같은 요청을 다시 보내는 방법

지금까지 서버가 **재시도를 안전하게 받아 줄 준비**를 어떻게 했는지 봤다. 재시도를 하는 쪽은 클라이언트다. TestClient의 구매 버튼은 클릭마다 `ShopCommandRequest`를 하나 만들고(`CommandId = Guid.NewGuid()`) 응답을 기다리는 동안 `_pendingShop` 필드에 보관한다. 응답이 없을 때의 재시도는 이 **같은 객체를 다시 보낸다.**

```csharp
    private async Task SendPendingServiceAsync()
    {
        _serviceSentAt = _elapsed;
        _serviceMessage = "서버 처리 결과를 기다리는 중이다.";
        try
        {
            if (_pendingShop is not null) await Ctx.Gateway.SendShopAsync(_pendingShop, CancellationToken.None);
            else if (_pendingQuest is not null) await Ctx.Gateway.SendQuestAsync(_pendingQuest, CancellationToken.None);
        }
        catch (Exception) { _serviceMessage = "결과가 불확실하다. 같은 요청 재확인으로 중복 거래를 방지한다."; }
    }
```
*`TestClient/Scenes/FieldScene.Services.cs:154-164`*

대기 중이면 다른 거래 버튼이 막히고, 5초가 지나면 "재시도" 버튼이 켜진다. 이 버튼은 **같은 `CommandId`의 같은 요청**을 다시 보낸다. 새 구매가 아니라 "그 구매가 어떻게 됐는지 다시 알려 달라"는 뜻이고, 서버의 영수증이 이를 받아 준다. 응답이 오면 이렇게 처리한다.

```csharp
            else if (_pendingShop?.CommandId == shop.CommandId)
            {
                if (!ShopOutcomeUnknown(shop.Result)) _pendingShop = null;
                _serviceMessage = shop.Result == 0 ? $"거래 완료. 보유 골드 {shop.Gold:N0}" : ShopMessage(shop.Result);
                if (shop.Result == 0 && _equipmentState is not null) _equipmentState.Gold = shop.Gold;
            }
```
*`TestClient/Scenes/FieldScene.Services.cs:178-183`*

응답의 `CommandId`가 대기 중인 요청과 같을 때만 받아들이고, `Unavailable`이 **아니면** 대기를 풀어 다음 거래를 허용한다. `Unavailable`일 때는 대기를 유지해 다시 보내게 한다. 이 설계의 흐름이 "서버에서 `Unavailable`(결과 불확실)을 받으면 같은 요청을 재전송"이다.

여기에 **이 저장소의 약점이 하나 숨어 있다.** 다음 절(21.5)에서 확인한다. `Unavailable`은 DBWorker가 스스로 돌려주는 코드인데, Field가 DBWorker를 부르다 실패했을 때 만드는 `Overloaded`·`DatabaseFailure` 코드는 **다른 열거형(`CharacterServiceResult`)의 번호**다. 상점 응답은 이 값을 그대로 `EconomyResult`로 읽는 클라이언트에 전달한다.

장비 변경은 구매보다 단순하다. 클릭할 때마다 새 `CommandId`를 만들고(`StartEquipmentChange`), 같은 요청을 다시 보내는 UI는 없다. 응답이 오기 전까지 `_equipmentSending`이 참이라 다음 장비 변경이 막히는데, 응답이 영영 오지 않으면 이 값이 풀리는 곳은 전송 예외 처리, 응답 수신, 상태 초기화 셋뿐이다. **시간 제한이 없다.**

---

## 21.4 복제는 어디서 생기고 어디서 막히나

앞 절까지는 "정상 경로"를 코드로 따라갔다. 이제 같은 코드를 **공격자의 눈으로** 다시 읽는다. 아이템 복제와 골드 복제(통칭 "복사 버그")는 새로운 종류의 버그가 아니다. 거의 모두 다음 여섯 경로 중 하나다.

![아이템과 골드 복제가 생기는 여섯 경로가 어느 방어 장치로 막히는지 보여 주는 표](../images/ch21-dupe-defense.svg)

표의 마지막 칸처럼 이 장은 방어마다 **어떤 검사로 확인했는가**를 함께 적는다. "직접 실행"은 이 장을 쓰면서 실제로 돌려 통과를 확인했다는 뜻이다. 어떤 검사를 어디서 돌렸는지는 21.7절에 정리했다.

### 21.4.1 경로 1: 응답이 사라져 같은 요청을 다시 보낸다

가장 흔하고 가장 억울한 경로다. 구매는 DB에 커밋됐는데 응답이 중간에 사라졌다. 클라이언트는 그 사실을 모르고, 모를 수밖에 없다. 서버가 할 수 있는 올바른 일은 **"같은 요청이 다시 왔으면 같은 결과를 돌려주되 다시 실행하지 않는 것"**이다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant F as Field
  participant D as DBWorker
  C->>F: 구매 요청 (CommandId=X)
  F->>D: shop (X, 지문 H)
  Note over D: 영수증 예약, 구매, 영수증 완료, COMMIT
  D--xF: 응답이 네트워크에서 사라짐
  Note over C: 5초 뒤 재시도 버튼
  C->>F: 같은 요청 (CommandId=X)
  F->>D: shop (X, 지문 H)
  Note over D: 영수증 조회 결과 같은 지문
  D-->>F: 저장해 둔 응답을 재생 (행 추가 없음, 골드 차감 없음)
  F-->>C: 결과 (가방과 골드는 DB에서 다시 읽은 값)
```

영수증이 이 일을 한다(21.3.7절). 같은 `CommandId`·같은 지문이면 저장된 응답을 재생하고, 같은 `CommandId`에 다른 내용이면 `RequestConflict`다. 계약 검사가 두 경우를 모두 확인한다.

```csharp
        var purchase = Shop(ShopCommand.Buy, 2104);
        var bought = await economy.ShopAsync(purchase, default);
        var replay = await economy.ShopAsync(purchase, default);
        Require(bought.Result == 0 && replay.Result == 0 && replay.Data!.Gold == 9820, "Shop purchase receipt replay failed.");
        purchase.ItemCode = 2204;
        Require((await economy.ShopAsync(purchase, default)).Result == (int)EconomyResult.RequestConflict, "Shop command conflict was accepted.");
```
*`tests/ImplementationChecks/ContentExpansionContracts.cs:53-58`*

`purchase`를 실행하고 같은 객체로 한 번 더 실행해도 골드는 `9820`(10,000 − 180)이다. 아이템이 하나만 있는지는 이 검사의 66행이 확인한다(`inventory.Items.Count(item => item.Code == 2104) == 1`). 이어 같은 `CommandId`에 `ItemCode`만 바꾸면 `RequestConflict`다. 판매의 재생도 같은 모양이어서, 같은 판매 요청을 다시 보내도 골드가 두 번 늘지 않는다(`Sell replay minted gold`).

**같은 `CommandId` 두 요청이 동시에 오면?** 21.7절의 임시 실험 10은 같은 요청을 **동시에** 두 번 보내 둘 다 `Result 0`을 받았고 행은 한 개만 늘었으며 골드는 180만 줄었다(SQLite, 쓰기 문이 줄을 세운다). MySQL·PostgreSQL에서는 두 번째 요청이 영수증 INSERT에서 중복키 예외를 받아 `Unavailable`이 되고 재시도 때 완료된 영수증을 재생할 것이라고 코드에서 도출되지만, 이 환경에서 돌려 보지 못했다.

### 21.4.2 경로 2: 다른 요청 둘이 동시에 같은 골드를 읽는다

더블클릭이나 매크로다. 이 경우 두 요청은 **서로 다른 `CommandId`**를 가지므로 영수증은 둘 다 새 요청으로 본다. 잠금 없이 짠 구현이라면 다음처럼 된다(저장소에 없는 **나쁜 예**다).

```csharp
// 나쁜 예 (저장소에 없음): 읽기와 쓰기 사이가 틈이다
var gold = ReadGold(characterId);        // 요청 A와 B가 모두 180을 읽는다
if (gold < price) return NotEnoughGold;  // 둘 다 통과
WriteGold(characterId, gold - price);    // 둘 다 0을 쓴다
GiveItem(characterId, itemCode);         // 아이템은 두 개, 골드는 180만 줄었다
```

이 저장소의 방어는 21.3.7절에서 본 두 가지다. 쓰기 트랜잭션이 **Serializable**이고, 소유권을 확인하는 질의가 골드를 읽으면서 **행을 잠근다**(`FOR UPDATE`). 두 요청은 같은 캐릭터 행을 잠그려 하므로 한쪽이 끝날 때까지 다른 쪽이 기다린다. 기다렸다 풀린 쪽은 **이미 줄어든 골드**를 읽는다.

```mermaid
sequenceDiagram
  autonumber
  participant A as 요청 A (CommandId=X)
  participant B as 요청 B (CommandId=Y)
  participant DB as DB (골드 10, 가격 10)
  A->>DB: BEGIN, 영수증 X 예약
  B->>DB: BEGIN, 영수증 Y 예약
  A->>DB: 골드 읽기 FOR UPDATE (잠금 획득, 10)
  B->>DB: 골드 읽기 FOR UPDATE (잠금 대기)
  A->>DB: 아이템 INSERT, 골드=0, COMMIT
  DB-->>B: 잠금이 풀려 골드 0을 읽음
  B->>DB: 0 < 10, NotEnoughGold, ROLLBACK
```

이 그림은 행 잠금을 쓰는 DB(MySQL)의 동작이다. SQLite에서는 `DatabaseWriteGate`가 트랜잭션을 하나씩 줄 세우므로 A가 끝난 뒤 B가 시작한다(결과는 같다). 계약 검사가 이 경쟁을 시험한다.

```csharp
        var purchases = await Task.WhenAll(
            economy.ShopAsync(new ShopCommandRequestData { WorldId = 1, CharacterId = leftId, OwnerId = owner, OwnerEpoch = ownerEpoch, CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.Buy, ItemCode = 2104, Quantity = 1, ServiceId = 102 }, CancellationToken.None),
            economy.ShopAsync(new ShopCommandRequestData { WorldId = 1, CharacterId = leftId, OwnerId = owner, OwnerEpoch = ownerEpoch, CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.Buy, ItemCode = 2104, Quantity = 1, ServiceId = 102 }, CancellationToken.None));
        Require(purchases.Count(result => result.Result == 0) == 1
            && purchases.Count(result => result.Result == (int)EconomyResult.NotEnoughGold) == 1,
            $"content contract: concurrent shop purchase spent gold more than once. Results={string.Join(',', purchases.Select(result => result.Result))}");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:469-474`*

이 검사의 캐릭터는 골드가 **정확히 10**(`419`행에서 설정)이고 상품 가격도 10이다. 서로 다른 `CommandId`로 구매를 동시에 두 번 보내 **성공 하나와 `NotEnoughGold` 하나**가 나와야 통과다. 이 환경에서 SQLite로 돌려 통과를 확인했다. MySQL로는 돌리지 못했다.

> **두 겹의 줄 세우기.** 21.3.6절에서 봤듯이 Field의 콘텐츠 레인은 소비자가 하나라 같은 Field에서 온 요청은 한 번에 하나씩 DB로 내려간다. 이 경로는 **Field의 줄과 DB의 잠금이 둘 다** 막는 이중 방어이고, 계약 검사가 일부러 DBWorker만 직접 호출하는 이유도 이것이다.

### 21.4.3 경로 3: 옛 주인이 늦게 쓴다

Field A가 캐릭터 가방을 고치다가 길게 멈췄다(GC, 가상머신 일시정지). 그 사이 lease가 만료되어 Field B가 같은 캐릭터를 맡았다(`OwnerEpoch`가 하나 올랐다). A가 깨어나 멈추기 전에 받은 구매 요청을 이어서 처리하면, B가 이미 다른 값을 만든 가방과 골드를 A의 낡은 지식으로 덮어쓸 수 있다.

방어는 `OwnedGoldAsync`의 조건이다. A의 요청에는 **옛 epoch**가 실려 있고 DB의 `CharacterRuntime.OwnerEpoch`는 이미 새 번호다. 조건이 맞지 않아 질의가 한 행도 돌려주지 않고(`gold is null`) 요청은 롤백된다. A는 **자기가 아직 주인이라고 믿는 동안에도** 쓸 수 없다. 펜싱 토큰(fencing token)이라 부르는 이 방식의 일반론과 DB 시각을 쓰는 이유는 27장이 다룬다. 계약 검사는 lease를 일부러 만료시킨 뒤의 구매를 확인한다.

```csharp
        await ExecuteAsync(game, $"UPDATE {q("CharacterRuntime")} SET {q("LeaseExpiresAtUnixMs")}=0 WHERE {q("CharacterId")}=@id", ("@id", characterId));
        Require((await quests.AcceptAsync(Quest(7, QuestCommand.Accept), default)).Result != 0, "Expired owner accepted quest.");
        Require((await economy.ShopAsync(Shop(ShopCommand.Buy, 2104), default)).Result != 0, "Expired owner bought equipment.");
```
*`tests/ImplementationChecks/ContentExpansionContracts.cs:146-148`*

lease 만료 시각을 0으로 만든 뒤에는 퀘스트 수락도 상점 구매도 실패한다. 이 검사도 직접 실행해 통과를 확인했다. 다만 이 검사는 **만료**를 시험하고 **epoch 불일치**(새 주인이 이미 있는 상태)를 따로 시험하지는 않는다. 장비 변경 쪽에는 `owner`가 다른 요청을 거절하는 검사(`wrongOwner`)와 낡은 `StateVersion`으로 저장하는 검사가 따로 있다.

### 21.4.4 경로 4: 클라이언트가 값을 속인다

클라이언트가 보낼 수 있는 모든 값은 위조할 수 있다. 서버가 거절하는 경우를 검사와 함께 정리하면 다음과 같다. 모두 `ContentExpansionContracts`가 이 환경에서 확인했다.

| 위조 | 서버가 하는 일 | 결과 코드 | 확인 |
| --- | --- | --- | --- |
| 상점 재고에 없는 품목(`2507`) 구매 | 재고 목록에 없음 | `NotTradable` | 검사 59행 |
| 상인에게서 대장장이 품목 구매 | 그 서비스 재고에 없음 | `NotTradable` | 검사 60행 |
| 수량 0 구매 | 입력 검사 | `InvalidRequest` | 검사 61행 |
| 알 수 없는 서비스 번호 | `TownService.Find`가 null | `InvalidRequest` | 검사 62행 |
| 장착한 아이템 판매 | 장비 슬롯 조회 | `Equipped` | 검사 73행 |
| 귀속 보스 무기 판매 | `Tradable=0` | `NotTradable` | 검사 119행 |
| 귀속 드롭 아이템 구매 | `Tradable=0` | `NotTradable` | 검사 123행 |

**가격 위조**는 표에 없다. 요청에 가격이 없으니 위조할 칸이 없다. 남의 `CharacterItemId`를 판매·장착하려는 시도는 소유 조건이 **조회 조건 안에** 있어(`WHERE CharacterId=@id AND Status=0`) `NotFound`·`InvalidRequest`로 끝난다. "찾은 뒤 소유자를 비교"하는 두 단계가 아니라 "내 것인 행만 찾는" 한 단계라 비교를 빼먹을 자리가 없다.

### 21.4.5 경로 5: 옮기지 않고 복사하거나, 한 아이템을 두 곳에 둔다

복사 버그의 전형은 "아이템을 준다"를 **새 행 INSERT**로 구현하고, "아이템을 가져간다"를 **다른 요청**으로 구현하는 것이다. 이 두 요청 사이에 서버가 죽으면 둘 다 가진 상태가 남는다. 거래(21.3.13절)는 이를 피하려고 행의 주인만 바꾼다. 같은 이유로 판매·버림도 행을 지우지 않고 `Status`를 바꾼다. 한 행이 한 상태만 가지므로 "보유이면서 판매됨"인 상태가 만들어지지 않는다.

장착 쪽의 복제는 "한 아이템이 두 슬롯에 동시에 꽂히는" 모양이다. 앞서 봤듯이 슬롯을 아이템 종류가 정하므로 정상 경로로는 일어나지 않지만, DB가 **마지막 문**을 하나 더 지킨다. 21.7절의 임시 실험 6은 무기를 가리키는 `CharacterItemId`를 모자 슬롯에 직접 써 넣으려 했고 DB가 거절했다.

```text
SqliteException: SQLite Error 19: 'UNIQUE constraint failed: CharacterEquipment.CharacterItemId'.
```

이 출력은 실험을 직접 실행해 얻은 것이다. 코드 버그가 슬롯 규칙을 우회하더라도 **DB 제약이 같은 아이템의 이중 장착을 거절한다.** 거래에서도 같은 구조다. 계약 검사가 두 캐릭터가 역할을 뒤집어 **동시에** 같은 아이템을 맞바꾸려는 두 요청을 보내 하나만 성사되고 하나는 `NotFound`로 끝나는 것을 확인한다(`trade lock/order contract`). 이는 22장에서 자세히 본다.

### 21.4.6 경로 6: 골드와 아이템이 따로 커밋된다

구매는 "골드를 깎고 아이템을 준다"는 두 변경이다. 이 둘이 한 트랜잭션이 아니라면 그 사이에 프로세스가 죽을 때 골드만 빠지거나 아이템만 들어온다. 이 저장소에서는 두 변경이 같은 트랜잭션에 있고(21.3.8절), 영수증 완료도 같은 트랜잭션이다. 롤백되면 골드·아이템·영수증이 함께 사라지고 재시도는 처음부터 다시 실행된다.

솔직히 적어야 할 것은 **이 방어를 시험하는 방식이 약하다**는 점이다. 계약 검사 `VerifyRollbackAndConstraintsAsync`는 캐릭터 INSERT를 롤백해 사라지는지만 본다. 구매 도중, 행을 넣은 뒤 골드를 깎기 전에 예외를 일으켜 **둘 다 되돌려지는지** 확인하는 검사는 없다. 방어는 코드 구조(한 트랜잭션)로 존재하고 시험은 트랜잭션 일반의 동작에 기댄다.

### 21.4.7 골드 오버플로와 음수

"골드가 음수가 되거나 한계를 넘어 뒤집히면?"도 같은 질문의 다른 얼굴이다. 이 저장소가 막는 방식을 곱씹어 보면 의외로 **타입이나 DB가 아니라 코드의 순서**에 기대고 있다.

- **구매**: `(long)price * quantity`를 먼저 `long`으로 올려 곱한다. 가격은 `INT`이고 수량은 최대 100이라 곱은 약 2.1×10¹¹ 이하로 `long`에 한참 못 미친다. 그리고 `gold < cost`면 `NotEnoughGold`로 끝내므로 **빼기 전에 비교**한다. 잠금 아래에서 읽은 값이므로 비교와 쓰기 사이에 골드가 바뀌지 않는다. 따라서 구매로는 골드가 음수가 되지 않는다.
- **판매**: `(long)price * quantity * 500 / 1000`이다. 수량은 DB에 있는 값(가방 칸의 `Quantity`)이다. 이 열은 `INT`이고 DB에 상한 제약이 없지만 정상 경로로는 `MaxStack`(최대 99) 이하다. 가격 `INT`와 수량 `INT`의 곱을 절반으로 해도 약 2.3×10¹⁸이라 `long`(약 9.2×10¹⁸) 안이다.
- **더하기(고침)**: 예전에는 `gold + earned`, 우편의 `gold.Value + mailGold`, 거래의 `left.Value - LeftGold + RightGold`에 **오버플로 검사가 없었다.** 이 프로젝트는 `Directory.Build.props`에 `CheckForOverflowUnderflow`를 두지 않았으므로 C#의 기본인 **검사 없는(unchecked)** 산술이다. 값이 `long`을 넘으면 조용히 음수로 돌고, 우편 발송(운영 도구)은 `Gold >= 0`만 확인하고 상한이 없다. 지금은 모든 가산(판매, 우편 수령, 거래 정산, 처치 보상, 퀘스트 보상)이 `GoldMath.TryAdd`를 지난다. `balance`·`amount`가 음수이거나 합이 넘치면 `false`이고, 상점·우편·거래는 롤백하며 `EconomyResult.GoldLimit`(13)을, 처치·퀘스트 보상은 롤백하며 `InvalidRequest`를 돌려준다. 한계에 닿은 캐릭터가 영원히 보상을 못 받는 것이 이상하게 보일 수 있지만, 그 한계는 약 9.2×10¹⁸이라 정상 운영으로는 닿지 않고 닿았다면 먼저 조사할 사고다. 조용히 음수로 도는 것보다 낫다.
- **DB(고침)**: `Character.Gold`에는 예전에 `CHECK (Gold >= 0)`이 없었다. 같은 표의 `IsDelete`·`AccountId` 등에는 `CHECK`가 있는데 `Gold`에는 없었고, 21.7절의 임시 실험 5는 `UPDATE Character SET Gold=-5`가 DB에서 **그대로 받아들여지는** 것을 확인했다(SQLite, 직접 실행). 지금은 game 마이그레이션 `0011_character_gold_check`가 세 엔진에 제약을 건다. MySQL은 `ALTER TABLE ... ADD CONSTRAINT CK_Character_Gold CHECK (Gold >= 0)`, PostgreSQL도 같은 모양이다. SQLite는 기존 표에 `CHECK`를 더하는 문장이 없고 표를 다시 만들면 외래키가 걸린 부모 표를 건드려야 하므로, `BEFORE INSERT`·`BEFORE UPDATE OF Gold` 트리거 둘이 `RAISE(ABORT, ...)`로 같은 효과를 낸다. 이미 음수 골드 행이 있으면 MySQL·PostgreSQL의 마이그레이션은 실패한다(사고의 흔적이므로 조용히 고치지 않고 조사한다). DB 계약 검사가 SQLite와 MySQL에서 `UPDATE ... Gold=-5`가 거절되는 것을 확인한다. PostgreSQL은 이 환경에서 돌리지 못했다.

이제 음수 골드는 "코드가 만들지 않는다"는 약속이 아니라 "DB가 거절한다"는 보증이다. 새 기능이나 운영 스크립트가 약속을 깨도 DB가 막는다. 막힌 쓰기는 DBWorker에서 `Other`로 분류되는 예외라 `FailFromDatabase`가 `Unavailable`로 바꿔 재시도 대상이 되는 것은 남은 한계다(28.7.3).

---

## 21.5 실패했을 때 일어나는 일

정상 경로는 쉽다. 상점 코드의 품질은 **어디서 무엇이 죽었을 때 가방과 골드가 어떤 모습인가**에서 갈린다. 구매 경로를 따라 실패 지점을 하나씩 짚어 보자. 표의 "가방·골드"는 실패 직후 **DB에 남는 상태**다.

| # | 어디서 | 무슨 일이 | 가방·골드 | 클라이언트가 보는 것 | 어떻게 수습되나 |
| --- | --- | --- | --- | --- | --- |
| 1 | 클라이언트 → Gateway | 연결이 끊김, 전송 예외 | 변함 없음 | "결과가 불확실하다" 문구 | 재접속하면 인벤토리를 DB에서 새로 읽는다(재입장 때 `RuntimeData`로 온다) |
| 2 | Gateway → Field | 링크·라우트가 없어 전달이 버려짐 | 변함 없음 | 응답이 오지 않음 | 5초 뒤 "재시도" 버튼. **같은** `CommandId`로 보내므로 정상 처리된다 |
| 3 | Field 1차 검증 | 형식·거리·생존 위반 | 변함 없음 | `InvalidRequest` 문구 | 다시 시도 |
| 4 | Field의 DB 레인 | 큐 128이 가득 참 → `Overloaded` | 변함 없음(DB에 가지 않음) | `Unavailable`(9). 고치기 전에는 **번호 8** (아래 21.5.1) | 같은 `CommandId`로 재확인 |
| 5 | Field → DBWorker | HTTP 실패·시간 초과 → `DatabaseFailure` | **커밋됐을 수도, 안 됐을 수도** | `Unavailable`(9). 고치기 전에는 **번호 7** (아래 21.5.1) | 영수증이 있고 클라이언트가 같은 `CommandId`로 재확인 |
| 6 | DBWorker 트랜잭션 도중 | DB 예외 | 롤백, 변함 없음 | `Unavailable`(9, 세 번 재시도 뒤). 프로세스 크래시면 HTTP 실패라 5번과 같다 | 같은 `CommandId` 재전송이 처음부터 다시 실행 |
| 7 | 커밋 직후 | 응답 유실 | **반영됨** | 응답 없음 | 같은 `CommandId` 재전송이 영수증을 재생 |
| 8 | lease 상실 | `OwnedGold`가 null → `Unavailable` ×3 | 변함 없음 | "결과 확인이 지연되고 있다" | 재시도해도 계속 실패(21.6절) |
| 9 | 재입장 뒤 재전송 | 지문이 달라 `RequestConflict` | 이미 반영돼 있을 수 있음 | "요청이 충돌했다" 문구 | 인벤토리를 다시 본다(21.5.2) |
| 10 | 가방 가득 | `InventoryFull` | 변함 없음, 골드 안 빠짐 | 문구 | 가방을 비운다 |
| 11 | 골드 부족 | `NotEnoughGold` | 변함 없음 | 문구 | 골드를 번다 |
| 12 | Field 프로세스 크래시 | 메모리 사본 소멸 | **DB 원본 무사** | 연결 끊김 | 재입장하면 DB에서 읽는다(18장) |

6번과 7번이 이 설계의 핵심이다. **커밋 전에 죽으면 흔적이 없고, 커밋 뒤에 죽으면 영수증이 남는다.** 어느 쪽이든 같은 요청을 다시 보내는 것이 안전하다. 12번도 눈여겨볼 만하다. 소유물은 구매 즉시 DB에 커밋되므로 Field가 직후에 죽어도 구매는 사라지지 않는다. 위치와 HP처럼 **주기 저장**하는 값은 최대 몇 초를 잃을 수 있지만(13·18장, `docs/single-writer-and-consistency.md`의 저장 정책 표) 골드와 가방은 그 대상이 아니다.

### 21.5.1 [고침] 번호가 섞인다: 재시도 설계의 전제가 깨지던 곳

21.3.15절에서 본 클라이언트의 재시도 설계는 "**불확실한 결과(`Unavailable`)이면 같은 요청을 다시 보낸다**"다. 그런데 4번과 5번, 바로 **재시도가 가장 필요한 경우**에 Field가 클라이언트에 돌려주는 번호가 다른 열거형의 것이다. 두 열거형은 이렇게 생겼다.

| 번호 | `CharacterServiceResult` (Field↔DBWorker 공통) | `EconomyResult` (상점·우편·거래 응답) |
| --- | --- | --- |
| 1 | InvalidRequest | InvalidRequest |
| 2 | WorldMismatch | NotFound |
| 3 | NotFound | NotEnoughGold |
| 4 | OwnershipMismatch | InventoryFull |
| 5 | Busy | NotTradable |
| 6 | VersionConflict | Equipped |
| **7** | **DatabaseFailure** | **AlreadyClaimed** |
| **8** | **Overloaded** | **Expired** |
| 9 | RequestConflict | **Unavailable** |

*(두 열거형의 정의는 `SharedProtocol/CharacterServiceDtos.cs`의 5행과 `SharedProtocol/EconomyDtos.cs`의 12행이다. 위 표는 두 정의를 번호별로 나란히 놓은 것이다.)*

`CharacterServiceResult`는 캐릭터·장비·세션 서비스가 쓰는 번호이고 `EconomyResult`는 상점·우편·거래가 쓴다. 번호 공간이 따로인데 `ShopCommandResponse.Result`는 둘 중 어느 쪽의 값이든 **숫자 그대로** 클라이언트에 간다. Field가 DBWorker 호출 중에 직접 만들어 내는 실패는 이렇다.

```csharp
    private static CharacterServiceResponse<T> Overloaded<T>()
        => new() { Result = (int)CharacterServiceResult.Overloaded };
```
*`FieldServer/Infrastructure/DbOperationProcessor.cs:120-121`*

```csharp
        catch (HttpRequestException) { return new() { Result = (int)CharacterServiceResult.DatabaseFailure }; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new() { Result = (int)CharacterServiceResult.DatabaseFailure }; }
```
*`FieldServer/Infrastructure/DbWorkerClient.cs:106-107`*

레인이 가득 차면(`EnqueueAsync`의 `TryWrite` 실패) `CharacterServiceResult.Overloaded`(**8**), HTTP가 실패하거나 시간이 초과되면 `CharacterServiceResult.DatabaseFailure`(**7**)였다. 그런데 클라이언트는 상점 응답을 `EconomyResult`로 해석한다. `EconomyResult`에서 8은 `Expired`, 7은 `AlreadyClaimed`이고 어느 쪽도 클라이언트의 `ShopMessage`에 칸이 없었다. 위 두 인용은 **고치기 전**의 코드다.

**고치기 전의 클라이언트.** 7·8은 `ShopMessage`의 기본(`_`) 분기로 가서 "아이템을 찾을 수 없다. 목록을 다시 확인한다."가 떴다. 게다가 `HandleServiceEvent`는 `Unavailable`(9)이 **아닌** 응답에서 대기 중 요청을 풀어 버렸다(21.3.15절). 이 동작을 실제로 돌려 확인했다. 임시 단위 테스트가 `FieldRuntime`에 가짜 DBWorker(이 경로를 404로 응답)를 붙여 구매 요청을 보내고 Field가 클라이언트로 내보내는 `ShopCommandResponse`를 읽었다.

```text
PROBE1 db-failure -> Result=7 (CharacterServiceResult.DatabaseFailure=7, EconomyResult.AlreadyClaimed=7, Unavailable=9) Gold=0
PROBE2 quest-npc-as-shop -> Result=1 (InvalidRequest=1)
PROBE3 quantity0 -> Result=1
PROBE4 bad-commandid -> Result=1
```

*(저장소에 없는 임시 테스트의 출력이다. 직접 실행해 얻었다. 고치기 전 코드의 결과다. `Gold=0`은 이 테스트 캐릭터의 골드가 0이라서다. PROBE2~4는 Field 1차 검증이 형식·상점 번호·수량을 `InvalidRequest`로 거르는 것을 보여 준다.)*

결과는 이랬다. DB에서 커밋이 이미 일어났을 수 있는 5번의 경우 플레이어는 "아이템을 찾을 수 없다"를 보고 대기가 풀렸다. 플레이어가 다시 구매 버튼을 누르면 **새 `CommandId`**로 **새 구매**가 시작된다. 아이템이 공짜로 생기는 복제는 아니다. 플레이어가 **의도하지 않은 이중 지출**을 하고, 이는 CS 문의가 된다. 계산은 플레이어에게 손해이고 서버에는 일관된 상태가 남는다. 그래도 설계가 의도한 "재시도로 결과를 확인한다"는 안전 장치를 번호 불일치가 우회한다.

**지금.** 두 방향을 함께 막았다.

- **서버가 번역한다.** DBWorker에 닿지 못해 Field가 스스로 만드는 실패는 상점·우편·거래 호출에 한해 `CharacterServiceResult`의 7·8이 아니라 `EconomyResult.Unavailable`(9)로 나간다. `DbWorkerClient.PostRequestAsync`가 실패 번호를 인자로 받고(`failureResult`), 상점·우편·거래 호출은 `EconomyUnavailable`을 넘긴다. `DbOperationProcessor`의 레인 가득 참(`Overloaded<T>(result)`)도 같다. 두 열거형의 번호 공간을 합치지는 않았다. DBWorker가 정상으로 돌려주는 `AlreadyClaimed`(7)·`Expired`(8)가 우편 수령에서 쓰이므로, 번호만 보고 번역하면 안 되고 **실패가 만들어진 자리**에서 번호를 정해야 한다.
- **클라이언트가 보수적으로 읽는다.** `TestClient`는 상점이 돌려주는 확정 결과(`None`·`InvalidRequest`·`NotFound`·`NotEnoughGold`·`InventoryFull`·`NotTradable`·`Equipped`·`RequestConflict`·`GoldLimit`)만 끝난 것으로 보고 대기 요청을 지운다(`ShopOutcomeUnknown`). `Unavailable`과 상점이 보낼 리 없는 번호는 끝난 실패로 단정하지 않고 같은 `CommandId`로 재확인하는 쪽에 남긴다. 기본 분기의 문구도 "아이템을 찾을 수 없다"에서 "결과를 알 수 없다. 같은 요청으로 재확인한다"로 바꾸고, 진짜 `NotFound`만 "아이템을 찾을 수 없다"를 보인다.

```csharp
    private static bool ShopOutcomeUnknown(short result) => (EconomyResult)result is not (
        EconomyResult.None or EconomyResult.InvalidRequest or EconomyResult.NotFound or EconomyResult.NotEnoughGold
        or EconomyResult.InventoryFull or EconomyResult.NotTradable or EconomyResult.Equipped
        or EconomyResult.RequestConflict or EconomyResult.GoldLimit);
```
*`TestClient/Scenes/FieldScene.Services.cs`의 `ShopOutcomeUnknown`*

이 번역을 단위 테스트로 덮지는 않았다. 한 줄짜리 인자 전달이라 지우면 놓치는 버그가 번호 불일치 하나뿐인데, 그것을 보려면 가짜 DBWorker로 구매를 끝까지 흘려야 한다(위 PROBE1이 그 실험이었다). 마지막 확인은 서버 두 개와 클라이언트를 띄운 종단 검사의 몫이다.

### 21.5.2 재입장 뒤의 재시도: `RequestConflict`

영수증의 지문(`payloadHash`)에는 `OwnerId`와 `OwnerEpoch`가 들어 있다(21.3.7절). 클라이언트가 응답을 못 받은 채 연결이 끊겨 **재입장**하면 새 입장이므로 `AdmissionId`가 바뀌고 `OwnerId`(`field:{AdmissionId}`)도 `OwnerEpoch`도 바뀐다. 같은 `CommandId`로 요청을 다시 만들면 DBWorker가 보는 지문이 다르다. 이를 실제로 돌려 보았다(21.7절의 임시 실험 1). 같은 `CommandId`로 구매한 뒤 lease를 반납하고 다른 `OwnerId`로 다시 잡은 다음 재전송하자 결과는 `12`, 곧 `RequestConflict`였다.

```text
EXP1 first=0 reacquireEpoch=2 retryWithNewOwner=12 (EconomyResult.RequestConflict=12)
```

중복 반영이 없다는 점에서 **안전한 실패**다. 하지만 영수증이 재생해 주지 않으므로 클라이언트는 "요청이 충돌했다"를 보고 인벤토리를 직접 확인해야 한다. 재생이 먹히는 범위는 **같은 입장 안**이다. 재입장을 건너서는 "그 구매가 됐는가"에 영수증이 답해 주지 않는다. 지문에서 소유자 필드를 빼는 수정은 가능하지만, 무엇을 "같은 요청"으로 볼지의 정의를 바꾸는 일이라 영향 범위를 모두 따져야 한다. 지금의 선택(지문에 포함)이 안전한 쪽으로 틀린다는 점을 이해해 두는 것이 중요하다.

### 21.5.3 장비 변경의 실패와 응답

장비 변경은 구매와 같은 틀이지만 클라이언트 쪽이 다르다. Field가 DB 호출을 하는 경로는 같은 `EnqueueAsync`·`PostRequestAsync`이므로 4·5번 실패의 번호는 `CharacterServiceResult`(8, 7)이고, 장비 응답은 처음부터 `CharacterServiceResult`로 해석되므로 **번호 충돌이 없다**. 클라이언트는 `$"장비 변경에 실패했습니다. ({Result})"`처럼 번호를 그대로 보여 준다. 사용자 친화적이지는 않지만 어긋나지도 않는다. 대신 21.3.15절에서 본 것처럼 요청이 서버에 닿지 못했을 때 `_equipmentSending`이 풀리지 않는다.

---

## 21.6 이 저장소가 단순화한 것과 못 한 것, 코드에서 찾은 약점

이 절은 이 장을 쓰며 코드를 읽다가 찾은 것들이다. 기능이 동작하지 않는다는 뜻이 아니다. **상용으로 가려면 알고 있어야 하는 것**들이다. "확인"은 이 장을 쓰며 직접 실행해 확인했는지, 코드에서 도출했는지를 뜻한다.

### 21.6.1 약점

| # | 약점 | 영향 | 확인 |
| --- | --- | --- | --- |
| 1 | ~~Field의 DB 실패 번호(`CharacterServiceResult`)와 상점 응답 번호(`EconomyResult`)가 섞인다.~~ **고침.** 7·8이 클라이언트의 "찾을 수 없음"으로 보이고 대기가 풀리던 것(지금은 `Unavailable`로 번역하고 클라이언트도 모르는 번호는 재확인한다) | 응답 유실 때 플레이어가 새 `CommandId`로 이중 구매할 수 있다(복제 아님) | 직접 실행(PROBE1) |
| 2 | 재입장 뒤 같은 `CommandId`는 `RequestConflict`다(지문에 `OwnerId`·`OwnerEpoch` 포함) | 영수증이 있어도 "됐는가"에 답하지 못한다 | 직접 실행(EXP1) |
| 3 | 구매는 같은 재료를 **합치지 않는다**. 4개를 두 번 사면 칸이 둘이다(드롭은 합친다). 판매는 칸 전체를 한꺼번에 판다 | 가방이 빨리 찬다. 용량 64의 체감이 줄어든다 | 직접 실행(EXP2) |
| 4 | 가방 용량이 `Status=0` 행 수인데 보이지 않는 외형 행 7개가 포함된다 | 사용자에게 보이는 칸은 57개다. 가득 찼다는 안내가 화면의 개수와 어긋난다 | 직접 실행(EXP3) |
| 5 | ~~`Character.Gold`에 `CHECK (Gold >= 0)`이 없다. 가산에 오버플로 검사가 없다(unchecked)~~ **고침** | 이제 가산은 `GoldMath.TryAdd`가 넘침을 거절하고 DB는 음수를 거절한다(game 마이그레이션 0011) | 직접 실행(EXP5, 고치기 전), 계약 검사(SQLite·MySQL) |
| 6 | ~~거래 정산이 lease(`OwnerId`·`OwnerEpoch`)를 검사하지 않는다~~ **고침** | 이제 정산이 두 캐릭터의 lease를 잠금 읽기로 확인한다(22.4.5) | 코드, 계약 검사 |
| 7 | `OwnedGold`가 null일 때(lease 상실)도 `Unavailable`을 돌려주어 재시도를 세 번 한다. "DB가 잠깐 안 됨"과 "자격 없음"이 한 번호에 섞였다 | 소용없는 재시도. 클라이언트에는 "지연 중"으로 보인다 | 코드 |
| 8 | 상점·장비·보상·버리기가 Field의 **콘텐츠 레인 하나(소비자 1개)**를 쓴다. 큐 128이 차면 `Overloaded` | 느린 DB 호출 하나가 같은 Field의 모든 플레이어의 보상·장비·상점을 밀어낸다 | 코드 |
| 9 | 장비 변경 요청에는 시간 제한이 없다(TestClient). 요청이 닿지 못하면 `_equipmentSending`이 풀리지 않는다 | 장비 창이 멈춘다 | 코드 |
| 10 | 구매 도중 실패를 주입해 **롤백으로 골드와 아이템이 함께 되돌아가는지** 확인하는 검사가 없다 | 방어는 구조에 있고 시험은 일반 롤백에 기댄다 | 코드(검사 목록 조사) |
| 11 | `Status`가 0이 아닌 행(판매·버림·삭제)과 완료된 영수증 외 오래된 행의 정리 작업이 없다(영수증은 14일 뒤 정리) | `CharacterItem`이 계속 커진다. 인덱스 `(CharacterId, Status, Code)`가 이를 늦춘다 | 코드 |
| 12 | 상점 재고에 **수량 개념이 없다.** 같은 상품을 무한히 판다. 판매가율(50%)은 상수 `SellPermille`로 코드에 박혀 있다 | 경제 조정에 배포가 필요하다 | 코드 |
| 13 | 장비에 **직업 제한이 없다.** `전사형`이라는 이름은 장식이다. 장착 검사는 슬롯·레벨·소유만 본다 | 의도라면 문서에 없고, 아니라면 규칙이 없다 | 코드 |
| 14 | `item_loss`를 남기는 곳이 버리기뿐이라 운영 도구의 **아이템 복구**가 상점 판매·거래로 사라진 아이템을 되돌릴 근거를 갖지 못한다. 거래·상점의 아이템 증감이 로그에 없다 | 재화·아이템 감사가 불완전하다 | 코드 |
| 15 | 영수증 응답에 그 시점의 `Gold`가 저장된다. 재생은 낡은 `Gold`를 돌려준다 | Field가 곧바로 DB에서 가방을 다시 읽어 덮어써 고치지만 그 재조회가 실패하면 낡은 값이 남는다 | 코드 |
| 16 | `TradeSettle`의 영수증 `CommandId`를 Field가 호출마다 새로 만들고 재시도하지 않는다. 결과 번호도 같은 방식으로 `EconomyResult`로 읽힌다 | 응답이 유실되면 거래 결과가 불확실하게 남는다(22장) | 코드 |

16번은 이 장의 범위를 조금 벗어나 있어 22장에서 다시 본다. 같은 목록의 1·2·7번이 모두 "같은 요청을 다시 보낸다"는 설계 주제 근처에 몰려 있는 것은 우연이 아니다. **재시도의 안전성은 서버의 영수증 하나로 끝나지 않고 클라이언트의 해석, 번호 체계, 입장 수명까지 이어져야 완성된다.**

### 21.6.2 문서와 코드가 어긋난 곳

- `docs/single-writer-and-consistency.md`는 영수증이 `(종류, RequestId)`로 키가 잡힌다고 적지만 실제 기본키는 `RequestId` 하나다(21.3.2절).
- `docs/operations-runbook.md#game-log`의 `item_gain`(획득 경로 `shop`)과 `currency`(사유 `shop`)는 코드와 다르다. 상점은 `item_gain`을 남기지 않고 `currency`의 `Detail`은 `shop_buy`·`shop_sell`이다(21.3.14절).
- `docs/combat-system.md` 7절의 "스택: 여유 있는 기존 칸의 `Quantity`를 올린다"는 드롭에만 맞다. 상점 구매·우편 수령은 합치지 않는다(21.3.8절).
- 같은 절의 "외형 아이템은 인벤토리에 나오지 않는다"는 맞지만 그 7행이 **용량에는 센다**는 설명은 없다(21.3.3절).
- `docs/content-expansion.md`는 "응답이 불확실하면 같은 요청을 다시 보내 확인한다"고 하는데, 클라이언트가 그 요청을 다시 보낼 수 있는 경우가 21.5.1·21.5.2절에서 본 대로 제한적이다.

### 21.6.3 상용과의 거리

이 저장소의 복제 방어는 **복제가 생기는 경로를 하나씩 막는** 방식이다. 상용 서비스는 이것만으로는 안심하지 않는다. 막지 못한 경로가 어딘가에 있다고 가정하고, 생겼을 때 **빨리 발견하고 되돌릴 수단**을 준비한다. 이 저장소에 있는 것과 없는 것을 정리한다.

| 항목 | 이 저장소 | 상용이라면 |
| --- | --- | --- |
| **재화 흐름 감사** | `currency` 로그가 잔액을 담지만 거래·우편·퀘스트는 빠져 있고 큐가 차면 버려진다. 감사 질의는 문서에 없다 | 모든 증감이 원장(ledger)에 남고, 발생(source)과 소멸(sink)을 매일 대조한다. 합이 맞지 않으면 알람이 울린다 |
| **아이템 감사** | 버림만 `item_loss`, 획득도 경로별로 일부 | 모든 이동에 원본·목적지·사유. 아이템 ID 하나의 일생을 추적할 수 있다 |
| **롤백·복구 도구** | 운영 도구 `item/restore`가 `item_loss` 로그를 근거로 한 건씩 지급한다. 캐릭터 단위 시점 복구는 DB 백업 복구(33장) | 계정·캐릭터 단위로 시각을 지정해 되돌리는 도구, 부정 이득의 일괄 회수 |
| **이상 탐지** | `AnomalyWatch`가 입력 간격·시간당 처치 수·거절된 공격을 센다(34장). 구매 속도·골드 급증 같은 경제 지표 탐지는 없다 | 시간당 획득량, 거래 상대, 비정상 판매가 패턴 탐지 |
| **DB 보증** | UNIQUE·외래키·`CHECK (Gold >= 0)`(PostgreSQL 계약은 못 돌려 봄). 가산은 `GoldMath.TryAdd` | 나머지 숫자 열(`Quantity` 등)의 범위 제약 |
| **경제 균형** | 가격과 능력치는 **초기 설계값**이다(`docs/content-expansion.md`의 한계 절). 장시간 균형은 플레이테스트로 확인해야 한다고 문서가 말한다 | 데이터 배포로 조정하고 지표로 검증한다 |
| **부정 계정 격리** | 정지·강제 종료(Kick)가 있다 | 부정 의심 계정의 거래·판매를 일시 차단 |

여기서 한 가지를 분명히 해 둔다. 이 장의 어느 것도 "복제 버그가 있다"는 뜻이 아니다. 이 저장소가 막는 경로는 막혀 있고 직접 실행한 검사가 그것을 확인했다. 다만 **막지 못했을 때를 위한 안전망**(감사, 복구, 이상 탐지)이 얇다는 뜻이다. 이는 `docs/production-gap.md`가 적는 한계와 같은 선 위에 있다.

---

## 21.7 직접 해 보기

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. 이 절은 결과를 두 가지로 구분한다. **직접 실행**은 이 장을 쓰면서 이 저장소에서 실제로 돌려 얻은 결과이고(2026-10-22, Windows, SQLite), **코드에서 도출**은 코드를 읽어 도출한 기대값이다. 서버를 전부 띄우는 온라인 검사와 MySQL·PostgreSQL 검사는 돌리지 않았다.

### 실습 1. DB 계약 검사로 영수증·동시 구매·귀속 규칙 확인하기 (직접 실행)

```powershell
dotnet run --project tests/ImplementationChecks -- --provider Sqlite --database-only
```

DBWorker의 저장소 클래스를 서버 없이 직접 호출해 계약을 확인하는 검사다(35장). 상점 관련 확인은 두 파일에 있다. `ContentExpansionContracts.cs`는 목록의 가격·재고·귀속, 구매 영수증 재생과 충돌, 재고 밖 구매, 수량 0, 재료 판매(전체 스택·50%), 장착품·귀속품 거절, 만료된 owner의 구매를 본다. `DatabaseContractVerification.cs`는 **동시** 구매(골드 10으로 두 번), 거래·우편 수령의 동시 경쟁, 장비 변경의 멱등·충돌·버전·슬롯·소유·레벨 제한을 본다. 이 환경에서는 끝까지 통과했다.

```text
Expansion: real CSV import, starter isolation, prices/stock, shop replay, boss quest replay/full bag/binding/lease checks passed.
DB03 all except Redis contract checks passed for Sqlite.
```

통과 줄만 보지 말고 **실패하게 만들어 보자.** `EconomyRepository.cs`의 `SellPermille`을 `500`에서 `1000`으로 바꾸고 다시 돌리면 `Whole-stack sell or 50% price failed.`로 멈춰야 한다. 되돌리는 것을 잊지 않는다(이 변경은 직접 실행해 보지 않았다. 검사 코드에서 도출한 기대값이다).

### 실습 2. 단위 테스트로 거리·합산·허용 목록 보기 (직접 실행)

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~ContentExpansionTests|FullyQualifiedName~CombatStatTests|FullyQualifiedName~ForwardAllowlistTests"
```

이 환경에서 20개가 통과했다. `ContentExpansionTests`는 서비스 반경의 경계와 `NaN`·무한대, 모든 상점 장비가 획득 경로를 갖는지, 보스 확정 무기가 상점에 없고 귀속인지를 본다. `CombatStatTests`는 장착한 장비만 능력치에 더해지는지, `ForwardAllowlistTests`는 Field가 클라이언트로 보낼 수 있는 패킷 목록에 `ShopCommandResponse`가 있는지를 고정한다. 새 응답 패킷을 목록에 넣지 않아 응답이 조용히 사라졌던 실제 사고의 재발 방지다.

### 실습 3. 약점을 직접 재현하기: 임시 실험 (직접 실행)

이 장에서 "직접 실행"이라 쓴 숫자 대부분은 아래 임시 실험에서 나왔다. 저장소에 없는 코드다. `tests/ImplementationChecks`를 같은 깊이의 임시 폴더로 복사해(원본은 고치지 않는다. 상대 경로 `ProjectReference`가 그대로 맞는다) `ContentExpansionContracts.cs`의 마지막 두 검사(`LeaseExpiresAtUnixMs=0` 줄) **바로 앞**에 아래를 넣고 실행했다. 끝나면 폴더를 지운다.

```csharp
// 임시 실험 발췌 (저장소에 없음). q = dialect.QuoteIdentifier, game = Game DB 연결, 나머지 변수는 같은 메서드의 것이다
// 실험 3: 화면에 보이는 칸 수 vs 용량에 세는 행 수
var visibleNow = (await characters.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, default)).Data!.Items.Length;
var activeRows = await Count($"{q("Status")}=0");

// 실험 2: 같은 재료를 두 번 사면 합쳐지나
var b1 = await economy.ShopAsync(Shop(ShopCommand.Buy, 3001, 4, serviceId: 101), default);
var b2 = await economy.ShopAsync(Shop(ShopCommand.Buy, 3001, 4, serviceId: 101), default);

// 실험 1: 새 입장(다른 OwnerId, 새 epoch)에서 같은 CommandId를 다시 보낸다
var retry = Shop(ShopCommand.Buy, 2105);
var first = await economy.ShopAsync(retry, default);
await characters.ReleaseAsync(new RuntimeLeaseRequest { WorldId = 1, CharacterId = characterId, OwnerId = "expansion-contract", OwnerEpoch = epoch, RequestId = Guid.NewGuid().ToString("N") }, default);
var again = await characters.AcquireAsync(new RuntimeAcquireRequest { WorldId = 1, CharacterId = characterId, OwnerId = "expansion-contract-2", RequestId = Guid.NewGuid().ToString("N") }, default);
retry.OwnerId = "expansion-contract-2"; retry.OwnerEpoch = again.Data!.OwnerEpoch;
var replayNew = await economy.ShopAsync(retry, default);
```

`Count`(행 수 세기)와 실험 5·6·8·10의 코드, 각 `Console.WriteLine`은 지면 때문에 줄였다. 실험이 출력한 줄은 다음과 같았다.

```text
EXP3 visibleItems=26 activeRows(Status=0)=33 basicLookRows=7
EXP2 results=0,0 rows3001 before=0 after=2
EXP8 buy=0 sell=0 goldDelta=90 (price 180, 50% = 90)
EXP10 results=0,0 rowsDelta=1 goldDelta=-180
EXP6 rejected: SqliteException: SQLite Error 19: 'UNIQUE constraint failed: CharacterEquipment.CharacterItemId'.
EXP5 negative gold accepted by DB: -5
EXP1 first=0 reacquireEpoch=2 retryWithNewOwner=12 (EconomyResult.RequestConflict=12)
```

- **실험 3**: 보이는 아이템 26개, `Status=0` 행 33개다. 차이 7이 보이지 않는 외형 행이다(21.3.3, 21.6). 구매 몇 건이 쌓인 뒤의 값이고, 시작 직후에는 21개와 28행이다.
- **실험 2**: 재료 4개를 두 번 사자 행이 **2개**가 됐다. 합쳐지지 않는다(21.3.8).
- **실험 8**: 대장장이 품목인 강철 모자를 **상인에게** 팔 수 있었고 골드가 180의 절반인 90 늘었다(21.3.9).
- **실험 10**: 같은 `CommandId`를 동시에 두 번 보내도 행은 1개, 골드는 180만 줄었다(21.4.1).
- **실험 6**: 무기 행을 모자 슬롯에 직접 쓰려 하자 `UNIQUE` 위반으로 거절됐다(21.4.5).
- **실험 5**: `Gold=-5`를 DB가 그대로 받았다(21.4.7).
- **실험 1**: 재입장 뒤(다른 owner, epoch 2) 같은 `CommandId`는 `RequestConflict`(12)였다(21.5.2).

Field의 1차 검증도 비슷하게 시험했다(직접 실행). `tests/UnitTests`의 `FieldRuntimeFixture`에 가짜 DBWorker를 붙이고 구매 패킷을 `QueueClientPacketAsync`에 넣은 뒤 나가는 `ShopCommandResponse`를 읽는 임시 테스트다. 퀘스트 NPC를 상점으로 부르거나(`ServiceId=103`), 수량 0이거나, `CommandId`가 GUID가 아니면 모두 `InvalidRequest`(1)였고, 유효한 요청에서 DBWorker 호출이 실패하면 **7**이었다(21.5.1).

### 실습 4. TestClient로 상점 열어 보기 (코드에서 도출)

서버를 띄우지 않았으므로 아래는 코드에서 도출한 기대값이다.

1. 입장 직후 위치는 `(1312, 896)`이다. 상인 미라는 `(1184, 928)`이고 거리 약 **131.9**로 반경 192 안이다. **E** 키나 NPC 클릭으로 상점이 열린다.
2. 대장장이 도란은 `(1504, 928)`이고 거리 약 **194.6**이다. **반경을 3픽셀쯤 벗어나** 시작 위치에서는 상호작용할 수 없다. 이 판정은 클라이언트와 서버가 **같은 코드**(`TownService.InRange`)를 쓴다.
3. 재료를 산다. 골드가 60 줄고 재료 탭에 `슬라임 젤리` 칸이 생긴다. 한 번 더 사면 칸이 하나 더 생긴다(실험 2). 판매 모드에서 그 칸을 팔면 스택 전체가 팔리고 골드가 30씩 늘어난다.
4. 시작 장비를 팔아 보면 "이 NPC가 판매하지 않거나 거래 불가능한 아이템이다"가 뜬다(`Tradable=0`). 장착한 아이템이면 "장착한 아이템은 먼저 해제해야 한다"가 뜬다(`Equipped`가 먼저 검사된다).

### 실습 5. DB에서 흔적 보기 (코드에서 도출)

로컬 SQLite 파일(기본 `.local-data/sqlite/game-world-1.db`)을 DB 도구로 열어 구매 전후를 비교한다.

```sql
SELECT CharacterItemId, Code, Quantity, Status FROM CharacterItem WHERE CharacterId = 1 ORDER BY CharacterItemId;
SELECT Slot, CharacterItemId, Version FROM CharacterEquipment WHERE CharacterId = 1 ORDER BY Slot;
SELECT RequestId, Operation, CompletedAtUnixMs FROM OperationReceipt ORDER BY CompletedAtUnixMs DESC LIMIT 10;
```

기대값. 모자를 사면 `Code=2104`, `Status=0`인 새 행과 `Operation='shop'` 영수증이 한 줄씩 생긴다. 판매하면 그 행의 `Status`가 3이 되고(행은 남는다) 영수증이 늘어난다. 장비를 바꾸면 슬롯의 `Version`이 1 오르고 `Operation='equipment-change'` 영수증이 생긴다. `Status`가 0이 아닌 행이 쌓이는 모습(21.6절 11번)도 이 질의로 보인다.

### 도전 과제

- **번호를 합쳐 보라.** 21.5.1절의 약점을 고치는 가장 작은 변경은 무엇인가? `ShopAsync`가 Field 쪽 실패(`Overloaded`, `DatabaseFailure`)를 `EconomyResult.Unavailable`로 번역해 보내는 것이다. 번역을 어디에 두면 상점·우편·거래에 한꺼번에 적용되는가?
- **스택을 합쳐 보라.** 구매가 `TryStackAsync`처럼 기존 칸에 먼저 채우도록 `BuyAsync`를 바꾸면 용량 검사는 어떻게 바뀌어야 하는가? 합치는 UPDATE의 순서가 영수증 재생과 어떤 관계를 갖는가?
- **`CHECK (Gold >= 0)`을 걸어 보라.** (이미 들어갔다 — `0011_character_gold_check`. SQLite는 트리거로 풀었다. 표를 다시 만드는 방식이 왜 더 어려운지 비교해 보라.) SQLite는 `ALTER TABLE`로 제약을 못 붙인다. `0003` 마이그레이션이 장비 표를 어떻게 바꿨는지(새 표를 만들고 옮기고 이름 바꾸기)가 본보기다(30장).
- **MySQL에서 돌려 보라.** `tools/local/Invoke-ContentMySqlChecks.ps1`로 21.4.1절의 "동시 같은 `CommandId`" 설명(두 번째 요청이 중복키로 `Unavailable`이 되어 재생되는가)을 확인해 보라. 이 장을 쓰는 동안 돌리지 못했다.

---

## 21.8 정리와 다음 장 연결

- **소유물은 세 곳에 나뉘어 저장된다.** 아이템 정의는 Master(`Item`), 가방 칸은 Game의 `CharacterItem` 행 하나, 장착은 `CharacterEquipment` 슬롯이 그 행을 **가리키는** 것이다. 골드는 `Character`의 숫자 한 칸이다. 다른 DB 사이에는 외래키가 없어 서버 코드가 `Code`를 확인한다.
- **클라이언트가 보내는 것은 의도뿐이다.** 어느 상점·어느 아이템·어느 칸이다. 가격, 소유 여부, lease, 능력치는 서버가 정한다. 소유 확인은 "찾은 뒤 비교"가 아니라 **조회 조건 안에** 있다.
- **모든 변경은 DBWorker의 한 트랜잭션이다.** 영수증 확인 → 예약 → DB 시각 → lease 확인(+행 잠금) → 본체 → 영수증 완료 → 커밋 → 로그. 커밋 전에는 어떤 실패도 흔적이 없다.
- **복제는 여섯 경로로 온다.** 재시도(영수증), 동시 요청(트랜잭션+잠금), 낡은 writer(lease·epoch), 값 위조(서버가 결정), 복사·이중 배치(소유자 이동·UNIQUE), 분리 커밋(한 트랜잭션).
- **메모리는 사본이다.** Field의 골드와 가방은 DB 응답이 성공한 뒤에만 바뀌고 필요하면 DB에서 다시 읽는다. 능력치는 그 사본에서 서버가 계산한다.
- **솔직히 적은 약점.** Field와 상점 응답의 번호가 섞여 재시도 설계가 우회되는 것(직접 확인), 재입장 뒤 재시도의 `RequestConflict`, 구매의 스택 비합침, 보이지 않는 외형 행의 용량 소모, `Gold`에 CHECK 없음, 거래 정산의 lease 미검사, 로그와 복구 도구의 빈틈이다. 상용 품질은 약점이 없다는 뜻이 아니라 **알고, 기록하고, 막지 못했을 때를 위한 안전망을 갖추는 것**이다.

다음 **22장 퀘스트·거래·파티·채팅**은 이 장의 틀이 사람 사이로 확장되는 이야기다. 거래는 두 캐릭터의 아이템과 골드를 **한 트랜잭션에서 맞바꾸고**(21.3.13절의 `ApplyTradeSideAsync`), 그 앞에서 양쪽이 각자 확정해야 성사되는 2단계 상태 기계가 Field 메모리에서 돈다. 퀘스트 보상은 이 장의 가방 용량 검사를 그대로 쓰고, 보스 확정 무기를 드롭이 아니라 퀘스트로 주는 이유(가방이 차면 롤백하고 완료 가능 상태로 둔다)가 이 장의 `InventoryFull`과 이어진다. 그다음 **23장 기획 데이터 파이프라인**은 이 장의 출발점이던 `item.csv`가 검증을 거쳐 Master DB로 들어가는 과정을 다룬다. 6부(27·28장)에서는 이 장에서 쓴 lease·epoch와 멱등 영수증을 일반론으로 처음부터 다시 풀어 쓴다.

**함께 읽을 문서**: [콘텐츠 규칙: 상점·퀘스트·지역·보스](ch22-quest-trade-party-chat.md), [단일 writer와 일관성](../part6-concurrency/ch27-single-writer-lease-epoch.md), [전투 시스템의 인벤토리와 드롭](ch19-combat-growth.md), [게임 로그(BI) 파이프라인](../../docs/operations-runbook.md#game-log), [상용과의 거리](../../docs/production-gap.md), [보안](../part7-operations/ch34-security-cheat.md), [용어집](../appendix/a-glossary.md).

앞뒤 장: [19장 전투와 성장](ch19-combat-growth.md), [20장 스킬과 버프](ch20-skills-buffs.md), [22장 퀘스트·거래·파티·채팅](ch22-quest-trade-party-chat.md)

# 23장 기획 데이터 파이프라인

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 슬라임의 체력을 30에서 35로 바꾸려는 기획자의 손에서 시작해, 그 숫자가 **서버 안의 `Hp` 필드가 되기까지**를 따라간다. 5부에서 만난 전투·스킬·아이템·퀘스트의 숫자는 모두 코드가 아니라 파일에 있다. 이 장은 그 파일이 어떻게 검사되고, DB에 들어가고, 서버가 읽는지를 코드로 확인하고, **그 사이의 검사가 무엇을 보고 무엇을 보지 못하는지**를 숨김없이 정리한다.

**먼저 알고 오면 좋은 것**: 전투 수치와 드롭이 Master DB 표에서 온다는 것(19장), 스킬이 표의 한 줄이라는 것(20장), DB의 `PRIMARY KEY`와 `FOREIGN KEY`. 맵이 글자 격자와 통행 격자로 이뤄진다는 것(14장)을 알면 23.3.6절이 더 쉽다. 아이템 가격과 퀘스트는 [21장](ch21-items-shop.md)과 [22장](ch22-quest-trade-party-chat.md)에서 쓰는 쪽을 다루고, 이 장은 그 표를 **채우는 쪽**을 다룬다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. CSV 한 줄이 검증, 반영, 서버 적재를 거쳐 NPC의 체력·보상·드롭이 되는 길과, 각 단계가 **막는 것과 막지 못하는 것**.
2. 데이터를 잘못 고쳤을 때 어디서 잡히고(줄 번호와 함께), 어디서는 **잡히지 않은 채 조용히** 서버 동작이 달라지는가.
3. 핫 리로드가 없는 이유, 반영과 재기동 사이의 **섞인 구간**, 그리고 상용에서는 이 문제를 어떻게 다루는가.

---

## 23.1 이 장에서 풀 문제

온라인 게임의 밸런스는 출시 뒤에도 매주 바뀐다. 오우거의 체력을 1,800에서 2,000으로 올리고, 들개의 가죽 드롭 확률을 50%에서 45%로 내리고, 새 몬스터를 하나 추가한다. 이런 변경을 코드 상수로 두면 일이 이렇게 된다.

- 기획자가 프로그래머에게 요청하고, 프로그래머가 상수를 고치고, 빌드하고, 배포한다. **숫자 하나가 릴리스 한 번**이다.
- 숫자 변경이 코드 변경과 한 커밋에 섞여 "누가 언제 왜 바꿨는가"가 흐려진다.
- 숫자를 바꾸다 실수로 코드를 깨뜨릴 위험이 있다.

그래서 숫자를 **코드 밖의 데이터**로 뺀다. 기획자가 표를 고치면 프로그래머의 재배포 없이 서버가 새 값으로 동작한다. 이것이 이 저장소의 `docs/usage.md#data-pipeline`가 첫 문단에 적은 목표이고, 상용 게임 개발 속도의 핵심이다.

그런데 데이터를 밖으로 빼면 **컴파일러가 공짜로 해 주던 검사를 잃는다.** C# 코드에서 `MaxHp = "많이"`는 빌드가 막지만, CSV 칸의 `많이`는 아무도 막지 않는다. 존재하지 않는 아이템 번호를 드롭 표에 적어도 컴파일은 된다. 값 하나가 틀린 데이터를 그대로 서버에 넣으면 그 사실은 **몇 시간 뒤 게임 안의 이상한 동작으로만** 드러난다. 그래서 이 장의 질문은 이렇게 이어진다.

- **원본은 어디에 두는가?** 한 곳이어야 한다. 같은 것을 말하는 파일이 두 벌이면 반드시 한쪽이 뒤처진다.
- **무엇을 검사하는가?** 칸 수, 숫자 형식, 키 중복, 표 사이의 참조(드롭 표의 아이템 번호가 아이템 표에 있는가), 값의 범위, 맵과의 대조.
- **검사를 통과한 데이터는 어떻게 DB에 들어가는가?** 이미 있는 행은 덮어쓰고, CSV에서 사라진 행은 어떻게 하는가. 도중에 실패하면?
- **서버는 언제 새 값을 읽는가?** 기동 때 한 번인가, 요청마다인가. 그 사이에 서버끼리 값이 어긋나는 시간은 없는가.
- **읽지 못하면?** 표가 비었거나 DB가 죽었을 때 서버가 멈추는가, 기본값으로 계속 도는가. 계속 돈다면 그 사실을 운영자가 알 수 있는가.
- **맵처럼 클라이언트도 같은 데이터를 쓰는 것은?** 서버와 클라이언트가 서로 다른 맵을 들고 있으면 어떻게 알아채는가.

> **앞 장 요약 (19~20장)**: 능력치·피해 공식·경험치 곡선·드롭은 Master DB의 `ClassStat`·`LevelExp`·`NpcType`·`NpcDrop` 표에서 오고, 스킬은 `Skill` 표의 한 줄이다. Field는 시작할 때 이 표를 읽어 `StatCatalog`·`NpcTypeCatalog`·`SkillCatalog`에 담고, 표를 읽지 못하면 기본값(Fallback)으로 계속 동작한다. 이 장은 **그 표가 어떻게 채워지는가**를 다루고, 표를 못 읽을 때 무슨 일이 생기는지를 5절에서 다시 본다.

이 장이 다루지 않는 것도 적어 둔다. DB **스키마**를 바꾸는 마이그레이션은 [30장](../part7-operations/ch30-db-layer-migration.md), 배포 전체와 정상 종료는 [33장](../part7-operations/ch33-deploy-shutdown-backup.md), 클라이언트 그림 어셋의 제작은 [`docs/client-asset-production.md`](../../docs/client-asset-production.md)가 다룬다.

---

## 23.2 큰 그림

### 23.2.1 한눈에 보는 파이프라인

파란 점이 데이터 한 벌이다. 정지해서 봐도 왼쪽에서 오른쪽으로 번호 순서대로 읽힌다.

![원본에서 검증, 반영, DB, 서버 적재까지 다섯 단계와 각 단계의 실패 갈래](../images/ch23-pipeline-flow.svg)

1. **원본**: `data/master/*.csv`, `data/game/npc_spawn.csv`, `data/maps/*.json`. 기획자가 고치고 git이 이력을 보관한다.
2. **검증** (`DataPipeline --validate`): CSV를 읽으며 형식을 보고, 표 사이의 참조와 값의 범위를 보고, 맵과 대조한다. 오류는 **모아서** 한꺼번에 보고한다. 하나라도 있으면 여기서 끝이고 종료 코드는 1이다.
3. **반영** (`DataPipeline --import`): 검증을 통과한 데이터를 DB에 **덮어쓴다**(`UPDATE` 후 없으면 `INSERT`). Master DB에 한 번, 월드마다 Game DB에 한 번, 각각 별도 트랜잭션이다. **지우지는 않는다.**
4. **DB**: Master DB에 기획 표 12개, 월드별 Game DB에 `NpcSpawn`이 들어간다.
5. **서버 적재**: Field는 기동 때 한 번 읽어 메모리에 둔다. DBWorker는 요청마다 읽는다. 맵 JSON은 모든 프로세스가 기동 때 한 번 읽는다.

핵심은 **2번과 5번 사이에 서버를 막아 주는 것이 거의 없다**는 점이다. 4번까지는 도구가 하는 일이라 실패가 눈에 보이지만, 5번에서 읽지 못하면 서버는 기본값으로 **조용히** 동작한다. 이 장의 절반은 그 조용함을 다룬다.

CSV 한 줄이 서버 안에서 어디까지 번지는지는 다음 그림이 한눈에 보여 준다. 오우거 군주 한 줄이 체력, 반격, 보상, 드롭, 클라이언트 그림까지 퍼진다. 코드는 23.3절에서 한 칸씩 따라간다.

![npc_type.csv 한 줄이 Master DB와 DBWorker, Field 카탈로그를 거쳐 NPC의 체력·반격·보상·드롭·클라이언트 그림으로 번지는 길](../images/ch23-data-to-behavior.svg)

### 23.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **기획 데이터** | 코드가 아니라 파일로 두는 게임 규칙의 값(능력치·드롭·스킬·퀘스트·맵 등) | `data/` |
| **원본** | 값이 처음 적히는 단 하나의 곳. 이 저장소에서는 `data/`의 파일이다. DB가 아니다 | `data/master`, `data/game`, `data/maps` |
| **Master DB** | 전 월드가 공유하는 기획 표를 담는 논리 DB | `NpcType`·`Item`·`Skill` 등 12개 표 |
| **참조 무결성** | 다른 표의 키를 가리키는 칸이 실제로 있는 키를 가리키는 성질 | `GameDataSet.Validate` |
| **UPSERT** | 있으면 갱신(`UPDATE`), 없으면 삽입(`INSERT`) | `GameDataImporter.UpsertAsync` |
| **적재** | 서버가 DB의 표를 읽어 메모리 카탈로그에 올리는 일 | `FieldRuntime.LoadCatalogsAsync` |
| **Fallback** | 표를 읽지 못했을 때 쓰는 내장 기본값 | `NpcTypeCatalog.Fallback` 등 |
| **핫 리로드** | 서버를 끄지 않고 데이터를 다시 읽는 기능. 이 저장소에는 없다 | 23.6절 |
| **`MapDataVersion`** | 맵 JSON 내용에서 계산한 해시. 프로세스끼리 같은 맵을 들고 있는지 확인하는 표 | `SharedWorld/MapCatalog.cs` |

### 23.2.3 원본은 어디에 있나

`data/` 아래에 CSV 13개와 맵 JSON 4개가 있다. 아래 표의 행 수는 이 책을 쓰던 시점의 `data/`를 직접 센 값이다(헤더 제외).

| 파일 | 행 수 | 키 | 다른 표를 가리키는 칸 |
| --- | ---: | --- | --- |
| `master/world.csv` | 2 | `WorldId` | |
| `master/character_info.csv` | 1 | `Code` | 신규 캐릭터 기본값. 정확히 한 줄 |
| `master/level.csv` | 1 | `Code` | 레거시 표. 정확히 한 줄 |
| `master/basic_look.csv` | 11 | `Code` | 머리 외형은 `Item`의 `BasicLook` 아이템을 가리킨다 |
| `master/item_type.csv` | 7 | `Code` | |
| `master/item.csv` | 194 | `Code` | |
| `master/class_stat.csv` | 30 | `ClassCode`+`Level` | 직업 3종 × 10레벨 |
| `master/level_exp.csv` | 10 | `Level` | `NeedExp=0`인 레벨이 상한 |
| `master/npc_type.csv` | 7 | `NpcTypeId` | |
| `master/npc_drop.csv` | 139 | `NpcTypeId`+`ItemCode` | `NpcTypeId`→`NpcType`, `ItemCode`→`Item` |
| `master/skill.csv` | 10 | `SkillId` | `ClassCode`는 직업 번호(255는 모든 직업) |
| `master/quest.csv` | 7 | `QuestId` | `TargetId`→`NpcType`, `RewardItemCode`→`Item` |
| `game/npc_spawn.csv` | 32 | `NpcId` | `NpcTypeId`→`NpcType`, `MapId`→맵 JSON |
| `maps/*.json` | 4개 | `mapId` | 서비스 NPC의 `stock`→`Item`, 포털의 `targetMapId`→다른 맵 |

두 가지가 눈에 띈다. 먼저 `data/master`는 전 월드가 공유하고, `data/game/npc_spawn.csv`는 `WorldId`로 **월드마다 다른 Game DB**에 들어간다. 다음으로, **스키마의 원본은 `database/migrations/`이고 자료의 원본은 `data/`**다. 예전에는 `database/fixtures/*.sql`에도 값이 있었지만 지웠다. 값을 말하는 곳이 두 군데면 한쪽이 반드시 뒤처지기 때문이다([`docs/usage.md#data-pipeline`](../../docs/usage.md#data-pipeline) 1절).

표 사이의 관계를 그림으로 보자. **실선은 DB가 직접 강제하는 외래 키**, 점선은 **DB가 모르고 검증 도구(또는 아무도) 지키는 논리적 참조**다.

```mermaid
erDiagram
  NpcType ||--o{ NpcDrop : "FK NpcTypeId"
  Item ||--o{ NpcDrop : "FK ItemCode"
  NpcType ||..o{ Quest : "논리 TargetId"
  Item |o..o{ Quest : "논리 RewardItemCode"
  NpcType ||..o{ NpcSpawn : "논리 NpcTypeId (다른 DB)"
  ClassStat }o..o{ Skill : "논리 ClassCode"
  NpcType {
    int NpcTypeId PK
    string Name
    int MaxHp
  }
  NpcDrop {
    int NpcTypeId PK
    int ItemCode PK
    int Permille
  }
  NpcSpawn {
    long NpcId PK
    int MapId
    int NpcTypeId
  }
```

DB가 실제로 강제하는 외래 키는 `NpcDrop` 하나뿐이다(`database/migrations/sqlite/master/0005_combat_master.sql`의 `NpcDrop` 정의). `Quest`는 `TargetId`·`RewardItemCode`에 외래 키가 없고, `NpcSpawn`은 아예 **다른 DB**(Game DB)에 있어서 `NpcType`(Master DB)을 가리키는 외래 키를 걸 방법이 없다. 캐릭터가 가진 아이템(`CharacterItem.Code`)도 마찬가지로 Master의 `Item`을 가리키지만 DB는 모른다. 이 빈틈을 **검증 도구가 대신 메우는 것**이 이 파이프라인의 핵심 역할이다. 그리고 DB가 안 지켜 주는 곳에서 행을 **지우면** 가리키던 쪽이 고아가 된다. 그것이 반영 정책이 "지우지 않는다"인 이유이고 23.3.7절에서 다시 본다.

---

## 23.3 코드 따라가기

### 23.3.1 CSV 한 파일 읽는 법

가장 작은 표 `npc_type.csv`를 통째로 읽어 보자. NPC 종류 일곱 가지가 전부다.

```csv
NpcTypeId,Name,MaxHp,Attack,Defence,ExpReward,GoldReward,RespawnMs,AttackCooldownMs
1,슬라임,30,5,1,25,3,5000,1000
2,들개,45,8,2,40,6,7000,900
3,훈련 허수아비,60,0,4,15,0,3000,1500
4,동굴 수호 골렘,700,38,12,250,90,60000,1200
5,동굴 박쥐,90,20,4,65,12,8000,800
6,늪 고블린,160,28,7,100,20,12000,1000
7,오우거 군주,1800,65,22,600,220,120000,1500
```
*`data/master/npc_type.csv:1-8`*

읽는 규칙은 다섯 가지다.

1. **첫 줄은 헤더**다. 칸 이름은 DB 컬럼 이름과 같다(`NpcTypeId`, `MaxHp`, ...). 칸을 **이름으로** 찾으므로 칸 순서를 바꿔도 읽힌다. 이름 비교는 대소문자를 구분하지 않는다(`CsvTable`의 `_columns`는 `OrdinalIgnoreCase` 사전이다).
2. **둘째 줄부터가 자료**고, 모든 줄의 칸 수는 헤더와 같아야 한다.
3. **첫 칸 `NpcTypeId`가 키**다. 같은 키가 두 번 나오면 검증이 막는다. 다른 표(`npc_drop`·`quest`·`npc_spawn`)는 이 번호를 가리킨다.
4. **값은 쉼표로만 나뉜다.** 따옴표도 줄바꿈도 지원하지 않는다. 이름에 쉼표가 들어가면 칸 수가 어긋나 오류가 난다(실습에서 확인한다).
5. **줄 번호는 헤더가 1**이다. 첫 자료 줄이 2번이라 기획자가 편집기에서 보는 번호와 같다. 오류 메시지의 `npc_type.csv:9`는 편집기의 9번째 줄이다.

복합 키를 가진 표도 하나 보자. `npc_drop.csv`는 `NpcTypeId`와 `ItemCode`를 **둘 다 키로, 둘 다 참조로** 쓴다.

```csv
NpcTypeId,ItemCode,Permille
1,3001,600
1,2101,30
2,3002,500
2,2501,25
```
*`data/master/npc_drop.csv:1-5`*

슬라임(1)이 3001번 아이템을 600/1000(60%)으로, 2101번 아이템을 30/1000(3%)으로 떨어뜨린다. `Permille`은 천분율이고 **줄마다 독립적으로 판정한다**(`NpcTypeCatalog.RollDrops`가 줄마다 `random.Next(1000) < Permille`을 굴린다). 한 번 처치에서 여러 종류가 같이 나올 수 있다. NPC 종류 4(골렘)와 7(오우거)은 이런 줄이 각각 41개씩 있다.

NPC 배치는 `WorldId`가 맨 앞에 있고 좌표는 **픽셀**이다.

```csv
WorldId,NpcId,MapId,NpcTypeId,SpawnX,SpawnY,PatrolX,PatrolY,MoveSpeed
1,101,1,1,320,640,384,640,64
1,103,1,1,1376,1952,1376,2336,64
```
*`data/game/npc_spawn.csv:1-3`*

101번 NPC는 월드 1의 맵 1에서 종류 1(슬라임)이고 (320, 640)에서 (384, 640)까지 오간다. 이동 속도는 초당 64픽셀이다.

### 23.3.2 도구의 진입점

`tools/DataPipeline/Program.cs`가 전체 흐름을 한 화면에 담는다.

```csharp
    var report = new ValidationReport();
    var data = GameDataSet.Load(dataDirectory, report);
    // 읽기 오류(파일·칸 형식)가 있으면 표가 비어 있으므로 참조 검증을 돌리지 않는다. 돌리면 같은 원인이 연쇄 오류로 번진다.
    // 읽기 오류를 고치면 다음 실행에서 참조·범위 검증이 돈다.
    if (!report.HasErrors) data.Validate(report);
    if (report.HasErrors) { report.Print(); return 1; }

    Console.WriteLine($"검증 통과: 아이템 {data.Items.Count}, NPC 종류 {data.NpcTypes.Count}, 스킬 {data.Skills.Count}, "
        + $"퀘스트 {data.Quests.Count}, NPC 배치 {data.NpcSpawns.Count}");
    if (!arguments.ContainsKey("import")) return 0;

    var provider = Enum.Parse<DatabaseProvider>(Required(arguments, "provider"), ignoreCase: true);
    var worlds = data.Worlds.Select(world => world.WorldId).ToArray();
    var options = new RelationalDatabaseOptions
    {
        Provider = provider.ToString(),
        DataDirectory = arguments.GetValueOrDefault("data-directory"),
        Connections = BuildConnections(provider, arguments, worlds),
    };

    var dialect = CreateDialect(provider);
    var importer = new GameDataImporter(new RelationalConnectionFactory(Options.Create(options)), dialect);
    var summary = await importer.ImportAllAsync(data);
    Console.WriteLine($"Master 반영: {summary.MasterRows}행");
    foreach (var (worldId, rows) in summary.WorldRows)
        Console.WriteLine($"World {worldId} 반영: {rows}행");
    if (summary.RemovedRows > 0) Console.WriteLine($"CSV 에서 없어진 드롭·NPC 배치 정리: {summary.RemovedRows}행");
```
*`tools/DataPipeline/Program.cs:27-53`*

- **27~31행** 읽고(`Load`), 읽기 오류가 없을 때만 검증하고(`Validate`), 오류가 하나라도 있으면 출력하고 **종료 코드 1로 끝낸다.** `--import`를 함께 줬더라도 31행의 `return 1`이 이후를 막으므로 **DB에 한 줄도 쓰지 않는다.** 실습에서 확인한다.
- **31~33행** 통과하면 표마다 몇 줄인지 보여 주고, `--import`가 없으면 여기서 끝낸다. 검증은 늘 먼저 돈다. `--validate`는 인자를 읽지도 않는다(`--import`가 있는지만 본다).
- **35~42행** 반영 대상은 인자로 정한다. Provider(Sqlite·MySql·PostgreSql)와 접속 문자열이다. 월드 목록은 `world.csv`에서 온다. 월드가 셋이면 `--connection-world-3`도 요구한다.
- **48~52행** `ImportAllAsync` 한 번으로 Master와 모든 월드를 반영한다. 트랜잭션은 여전히 DB마다 따로지만 모두 연 채 쓰고 마지막에 커밋하므로 **한 곳이 실패하면 아무것도 반영되지 않는다.** 이 구조의 결과는 23.5.2절에서 확인한다.

이 도구는 소스 코드를 빌드하는 곳이 아니어도 `dotnet DataPipeline.dll --validate`처럼 돌 수 있게 게시(publish)된다. `Publish-Servers.ps1`이 서버 여섯 종과 마이그레이터와 함께 이 도구를 게시하고, `database/`와 `data/`를 산출물 옆에 복사한다.

```powershell
    # 마이그레이션 스크립트와 기획 자료는 어셈블리에 들어 있지 않다. 산출물 옆에 그대로 둔다.
    # 서버는 실행 파일 위치에서 위로 올라가며 data/maps 를 찾으므로 이 배치로 그대로 읽힌다.
    Copy-Item -Path (Join-Path $repositoryRoot "database") -Destination (Join-Path $OutputRoot "database") -Recurse -Force
    Copy-Item -Path (Join-Path $repositoryRoot "data") -Destination (Join-Path $OutputRoot "data") -Recurse -Force
```
*`tools/deploy/Publish-Servers.ps1:53-56`*

### 23.3.3 CSV 읽기: `CsvTable`

파서는 직접 썼다. 클래스 주석이 이유를 말한다. 기획 자료가 따옴표·줄바꿈 없는 단순한 표라서 CSV 라이브러리가 필요 없고, 자료가 복잡해지면 그때 갈아탄다(YAGNI). 핵심은 `Load`다.

```csharp
    public static CsvTable Load(string path, ValidationReport report)
    {
        var lines = File.ReadAllLines(path);
        var name = Path.GetFileName(path);
        if (lines.Length == 0)
        {
            report.Error(name, 0, "빈 파일이다. 최소한 헤더 줄이 있어야 한다.");
            return new CsvTable(name, []);
        }

        var header = Split(lines[0]);
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < header.Length; index++)
        {
            if (!columns.TryAdd(header[index], index)) report.Error(name, 1, $"헤더에 같은 이름이 두 번 있다: {header[index]}");
        }

        var table = new CsvTable(name, columns);
        for (var line = 1; line < lines.Length; line++)
        {
            if (string.IsNullOrWhiteSpace(lines[line])) continue;
            var values = Split(lines[line]);
            if (values.Length != header.Length)
            {
                report.Error(name, line + 1, $"칸 수가 헤더와 다르다. 헤더 {header.Length}칸, 이 줄 {values.Length}칸.");
                continue;
            }

            table._rows.Add(values);
        }

        return table;
```
*`tools/DataPipeline/CsvTable.cs:21-52`*

- **23행** 파일 전체를 줄로 읽는다. `File.ReadAllLines`는 **UTF-8로 읽는다**(BOM이 있으면 걷어 낸다). 다른 인코딩으로 저장한 파일은 오류 없이 깨진 글자로 읽힌다. 23.4절에서 이 약점이 실제로 어떻게 나타나는지 본다.
- **25~29행** 빈 파일은 오류다. 최소한 헤더 줄이 있어야 한다.
- **31~36행** 헤더의 이름을 칸 번호로 바꾼 사전을 만든다. 헤더에 같은 이름이 두 번 나오면 오류다.
- **41행** 빈 줄은 건너뛴다. 엑셀이 끝에 붙이는 빈 줄에 넘어지지 않게 한다.
- **43~47행** 칸 수가 헤더와 다르면 **그 줄만 버리고** 오류를 기록한 뒤 계속한다. 그 줄이 표에서 빠진 채 뒤의 검사가 이어지므로, 이 줄을 참조하는 다른 표에서 **연쇄 오류**가 날 수 있다.

값을 숫자로 바꾸는 곳은 이렇다.

```csharp
    public long Integer(string[] row, string column, int line, ValidationReport report)
    {
        var text = Text(row, column);
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) return value;
        report.Error(Name, line, $"{column} 은 정수여야 한다: '{text}'");
        return 0;
    }
```
*`tools/DataPipeline/CsvTable.cs:63-69`*

`long.TryParse`가 실패하면 줄 번호와 함께 오류를 기록하고 **0을 돌려준다.** 0으로 계속 가기 때문에 뒤따르는 검사가 "0이어서" 또 오류를 내는 일이 있다. `MaxHp`에 `많이`를 쓰면 오류 두 건이 나오는 이유다(23.7절 실습 2).

`ValidationReport`는 오류를 **모아 둔다.**

```csharp
/// <summary>
/// 검증 결과를 모은다. 첫 오류에서 멈추지 않는 것이 중요하다 —
/// 기획자가 열 개를 고치려고 열 번 돌리게 되면 이 도구를 쓰지 않게 된다.
/// </summary>
public sealed class ValidationReport
{
    private readonly List<string> _errors = [];

    public bool HasErrors => _errors.Count > 0;
    public IReadOnlyList<string> Errors => _errors;

    public void Error(string file, int line, string message) => _errors.Add($"{file}:{line}  {message}");

    public void Print()
    {
        foreach (var error in _errors) Console.Error.WriteLine(error);
        Console.Error.WriteLine($"검증 실패: 오류 {_errors.Count}건.");
    }
}
```
*`tools/DataPipeline/CsvTable.cs:85-103`*

주석이 도구의 철학을 말한다. 첫 오류에서 멈추면 기획자가 열 개를 고치려고 열 번 돌려야 하고, 그러면 이 도구를 안 쓰게 된다. 출력의 `파일:줄  메시지` 모양은 편집기나 터미널에서 바로 점프할 수 있게 하려는 것이다.

### 23.3.4 표로 옮기기: `GameDataSet.Load`

`Load`는 파일마다 같은 모양을 반복한다. 읽을 칸 이름 목록을 넘기고, 줄마다 **레코드로 바꾸는 람다**를 넘긴다. `npc_type.csv`의 것이다.

```csharp
        Read(Path.Combine(master, "npc_type.csv"), report,
            ["NpcTypeId", "Name", "MaxHp", "Attack", "Defence", "ExpReward", "GoldReward", "RespawnMs", "AttackCooldownMs"],
            (table, row, line) => data.NpcTypes.Add(new NpcTypeRow(
                (int)table.Integer(row, "NpcTypeId", line, report), table.Text(row, "Name"),
                (int)table.Integer(row, "MaxHp", line, report), (int)table.Integer(row, "Attack", line, report),
                (int)table.Integer(row, "Defence", line, report), (int)table.Integer(row, "ExpReward", line, report),
                (int)table.Integer(row, "GoldReward", line, report), (int)table.Integer(row, "RespawnMs", line, report),
                (int)table.Integer(row, "AttackCooldownMs", line, report))));
```
*`tools/DataPipeline/GameDataSet.cs:81-88`*

여기서 `table.Integer(row, "MaxHp", line, report)`가 칸 이름으로 값을 꺼내 정수로 바꾼다. 결과는 `NpcTypeRow` 레코드다(249행). 이 레코드는 DB 모양과 똑같은 **불변 값 묶음**이라 이후 검증과 반영이 모두 이것만 본다. 공통 뼈대는 `Read` 하나다.

```csharp
    private static void Read(string path, ValidationReport report, string[] columns, Action<CsvTable, string[], int> read)
    {
        if (!File.Exists(path)) { report.Error(Path.GetFileName(path), 0, "파일이 없다."); return; }
        var table = CsvTable.Load(path, report);
        table.RequireColumns(report, columns);
        for (var index = 0; index < table.Rows.Count; index++) read(table, table.Rows[index], table.LineOf(index));
    }
```
*`tools/DataPipeline/GameDataSet.cs:231-237`*

파일이 없으면 오류, 필요한 칸이 헤더에 없으면 오류(`RequireColumns`), 그다음 줄마다 람다를 부른다. 헤더 이름을 오타 내면(`MaxHp`→`MaxHP2`) **그 이름을 읽는 칸마다** 오류가 난다. 실습에서 오류 한 개짜리 실수가 열다섯 건으로 번지는 것을 볼 수 있다. 연쇄 오류는 이 도구의 사용성 약점이고 23.4절에 함께 적는다.

### 23.3.5 검증: 사다리를 한 칸씩

`Validate`는 위에서 아래로 검사를 이어 놓았다. 먼저 **기본 키 중복**이다.

```csharp
    public void Validate(ValidationReport report)
    {
        Unique("world.csv", Worlds.Select(row => (long)row.WorldId), report);
        Unique("item.csv", Items.Select(row => (long)row.Code), report);
        Unique("npc_type.csv", NpcTypes.Select(row => (long)row.NpcTypeId), report);
        Unique("skill.csv", Skills.Select(row => (long)row.SkillId), report);
        Unique("quest.csv", Quests.Select(row => (long)row.QuestId), report);
        Unique("level_exp.csv", LevelExps.Select(row => (long)row.Level), report);
        Unique("npc_spawn.csv", NpcSpawns.Select(row => row.NpcId), report);
```
*`tools/DataPipeline/GameDataSet.cs:129-137`*

일곱 개 표만 본다(`world`·`item`·`npc_type`·`skill`·`quest`·`level_exp`·`npc_spawn`). 이 목록에 **없는 표**가 있다. `npc_drop`과 `class_stat`은 복합 키인데 중복을 보지 않는다. 같은 키가 두 줄이면 반영 때 **뒤의 줄이 앞의 줄을 덮어쓴다.** 검증은 아무 말이 없고, 실습에서 확인한다.
스킬 표는 이 장을 처음 쓸 때 위 키 중복 검사만 받았다. 저장소가 스킬 행의 값 범위를 보는 반복문을 `Validate`에 넣었고, 지금은 이 순서로 검사한다.

```csharp
        foreach (var skill in Skills)
        {
            var where = $"SkillId {skill.SkillId}";
            if (skill.Kind is < 0 or > 2 || skill.Target is < 0 or > 1 || skill.BuffKind is < 0 or > 3 || skill.Enabled is < 0 or > 1)
                report.Error("skill.csv", 0, $"{where}: Kind·Target·BuffKind·Enabled 가 정의된 값이 아니다.");
            if (skill.Power < 0 || skill.RangePixels < 0 || skill.CooldownMs < 0 || skill.DurationMs < 0 || skill.RequiredLevel < 1)
                report.Error("skill.csv", 0, $"{where}: 위력·사거리·쿨다운·지속·필요 레벨이 잘못되었다.");
            if (skill.Kind == 0 && (skill.Target != 0 || skill.RangePixels <= 0))
                report.Error("skill.csv", 0, $"{where}: 피해 스킬은 대상이 적이고 사거리가 있어야 한다.");
            if (skill.Kind == 2 && (skill.BuffKind == 0 || skill.DurationMs <= 0))
                report.Error("skill.csv", 0, $"{where}: 버프 스킬은 BuffKind 와 지속 시간이 있어야 한다.");
            if (skill.BuffKind is >= 1 and <= 3 && (skill.BuffValue < 0 || skill.BuffValue > SkillBuffLimits.MaxPercent(skill.BuffKind)))
                report.Error("skill.csv", 0, $"{where}: 버프 값이 0~{SkillBuffLimits.MaxPercent(skill.BuffKind)}% 를 벗어났다: {skill.BuffValue}");
        }
```
*`tools/DataPipeline/GameDataSet.cs:156-169`*

- **159~160행** `Kind`는 0~2, `Target`은 0~1, `BuffKind`는 0~3, `Enabled`는 0~1이다. 정의되지 않은 열거형 값이 DB에 들어가는 것을 막는다.
- **161~162행** 위력·사거리·쿨다운·지속 시간은 0 이상, 필요 레벨은 1 이상이다.
- **163~164행** 피해 스킬(`Kind == 0`)은 대상이 적(`Target == 0`)이고 사거리가 양수여야 한다.
- **165~166행** 버프 스킬(`Kind == 2`)은 `BuffKind`가 0이 아니고 지속 시간이 양수여야 한다.
- **167~168행** `BuffKind`가 1~3이면 `BuffValue`는 0부터 `SkillBuffLimits.MaxPercent(BuffKind)`까지다. 이동 속도와 방어는 100%, 공격력은 300%다. 같은 상수를 Field의 `PlayerState.ApplyBuff`가 `Math.Clamp`에 한 번 더 쓰므로, 표 검증을 건너뛴 데이터가 들어와도 런타임이 막는다(14장, 20장).

이 오류들도 줄 번호 자리에 **0**이 찍힌다. `SkillRow`에 `Line` 칸이 없어 메시지 앞의 `SkillId`로 어느 행인지 찾는다(`skill.csv:0  SkillId 9901: ...`). 이 검사는 CSV 단계에서만 돌고 DB의 `Skill` 표에는 여전히 `CHECK` 제약이 없다.


다음은 **참조 무결성**과 **값 범위**다. 드롭, NPC 종류, 퀘스트 순이다.

```csharp
        foreach (var drop in NpcDrops)
        {
            if (!npcTypes.Contains(drop.NpcTypeId)) report.Error("npc_drop.csv", drop.Line, $"없는 NpcTypeId 다: {drop.NpcTypeId}");
            if (!items.Contains(drop.ItemCode)) report.Error("npc_drop.csv", drop.Line, $"없는 ItemCode 다: {drop.ItemCode}");
            if (drop.Permille is < 1 or > 1000) report.Error("npc_drop.csv", drop.Line, $"Permille 은 1~1000 이어야 한다: {drop.Permille}");
        }

        foreach (var npc in NpcTypes)
            if (npc.MaxHp <= 0 || npc.Attack < 0 || npc.Defence < 0 || npc.ExpReward < 0 || npc.GoldReward < 0 || npc.RespawnMs <= 0 || npc.AttackCooldownMs <= 0)
                report.Error("npc_type.csv", 0, $"몬스터 능력치·보상·재생성 시간이 잘못되었다: {npc.NpcTypeId}");

        foreach (var quest in Quests)
        {
            if (quest.Kind != 0 || quest.RequiredLevel < 1 || quest.RewardExp < 0 || quest.RewardGold < 0 || quest.Enabled is < 0 or > 1)
                report.Error("quest.csv", quest.Line, $"퀘스트 종류·레벨·보상·활성 설정이 잘못되었다: {quest.QuestId}");
            if (quest.Kind == 0 && !npcTypes.Contains(quest.TargetId))
                report.Error("quest.csv", quest.Line, $"처치 대상 NpcTypeId 가 없다: {quest.TargetId}");
            if (quest.TargetCount < 1) report.Error("quest.csv", quest.Line, $"TargetCount 는 1 이상이어야 한다: {quest.TargetCount}");
            if (quest.RewardItemCode != 0 && !items.Contains(quest.RewardItemCode))
                report.Error("quest.csv", quest.Line, $"없는 보상 ItemCode 다: {quest.RewardItemCode}");
        }
```
*`tools/DataPipeline/GameDataSet.cs:171-191`*

- **173~174행** 드롭이 가리키는 NPC 종류와 아이템이 있는지 본다. 외래 키가 있는 곳이지만 DB가 반영 때 터뜨리는 것보다 **먼저, 줄 번호와 함께** 알린다.
- **175행** `Permille`은 1~1000이다. 0은 막는다. 그래서 **CSV에서 드롭을 "없앨" 방법이 없다**(1이 최소). 23.5.3절의 삭제 문제와 이어진다.
- **178~180행** NPC 종류는 `MaxHp > 0`, `RespawnMs > 0`, `AttackCooldownMs > 0`, 나머지는 0 이상이다. 이 오류는 줄 번호 자리에 **0**이 찍힌다. `NpcTypeRow`에 `Line` 칸이 없기 때문이다(`npc_type.csv:0  몬스터 능력치...`). 어느 줄인지는 메시지의 ID로 찾아야 한다.
- **182~191행** 퀘스트는 종류(0만 허용)·레벨·보상·활성값 범위를 보고, 처치 대상이 실제 NPC 종류인지, 보상 아이템이 실제 있는지(0은 "보상 아이템 없음")를 본다.

그다음이 **맵과의 대조**다.

```csharp
        var serviceIds = new HashSet<int>();
        foreach (var mapId in MapCatalog.MapIds)
        {
            MapCatalog.TryGet(mapId, out var map);
            foreach (var service in map.Services)
            {
                if (!serviceIds.Add(service.Id)) report.Error("maps", 0, $"서비스 NPC ID가 중복되었다: {service.Id}");
                foreach (var code in service.Stock)
                    if (!Items.Any(item => item.Code == code && item.Tradable == 1 && item.Price > 0))
                        report.Error("maps", 0, $"NPC {service.Id}의 판매 품목 {code}가 없거나 판매 불가능하다.");
            }
            foreach (var portal in map.Portals)
                if (!MapCatalog.IsWalkable(portal.TargetMapId, portal.TargetX, portal.TargetY)
                    || !MapCatalog.IsWalkable(mapId, portal.X + portal.Width / 2, portal.Y + portal.Height / 2))
                    report.Error("maps", 0, $"맵 {mapId}의 포털 출발/도착이 이동 불가능하다.");
        }
```
*`tools/DataPipeline/GameDataSet.cs:193-208`*

맵 파일 안의 참조를 본다. 서비스 NPC(상점·퀘스트 담당)의 ID가 맵 사이에서 겹치지 않는지, 판매 품목이 실제로 거래 가능하고 값이 있는 아이템인지(201행), 포털의 출발점과 도착점이 **걸을 수 있는 칸**인지(205~207행)를 본다. 이 검사들은 데이터 파일 하나가 아니라 **파일 사이**의 약속이다. 코드로 쓰지 않으면 지킬 사람이 없다.

마지막은 NPC 배치와 한 줄짜리 표다.

```csharp
        // NPC 배치가 걸을 수 없는 칸이면 그 NPC는 게임에 나오지 않는다. 맵 자료로 여기서 확인한다.
        foreach (var spawn in NpcSpawns)
        {
            if (!npcTypes.Contains(spawn.NpcTypeId)) report.Error("npc_spawn.csv", spawn.Line, $"없는 NpcTypeId 다: {spawn.NpcTypeId}");
            if (!MapCatalog.TryGet(spawn.MapId, out _)) { report.Error("npc_spawn.csv", spawn.Line, $"없는 MapId 다: {spawn.MapId}"); continue; }
            if (!MapCatalog.IsWalkable(spawn.MapId, spawn.SpawnX, spawn.SpawnY))
                report.Error("npc_spawn.csv", spawn.Line, $"Spawn 좌표가 걸을 수 없는 칸이다: ({spawn.SpawnX}, {spawn.SpawnY})");
            if (!MapCatalog.IsWalkable(spawn.MapId, spawn.PatrolX, spawn.PatrolY))
                report.Error("npc_spawn.csv", spawn.Line, $"Patrol 좌표가 걸을 수 없는 칸이다: ({spawn.PatrolX}, {spawn.PatrolY})");
        }

        if (CharacterInfos.Count != 1) report.Error("character_info.csv", 2, "정확히 한 줄이어야 한다.");
        if (Levels.Count != 1) report.Error("level.csv", 2, "정확히 한 줄이어야 한다.");
    }
```
*`tools/DataPipeline/GameDataSet.cs:210-223`*

- **213~218행** NPC 종류가 있는지, 맵이 있는지, **Spawn과 Patrol 좌표가 걸을 수 있는 칸인지** 본다. 주석이 이유를 말한다. 걸을 수 없는 칸의 NPC는 게임에 **나오지 않는다**. 오류도 없이. 런타임의 증상은 "그 몬스터가 안 보인다"뿐이고 원인을 찾는 데 몇 시간이 든다. 같은 판정이 `FieldWorld.LoadNpcs`에도 있어서(23.3.8절) 이중 방어가 된다.
- **221~222행** `character_info.csv`와 `level.csv`는 **정확히 한 줄**이어야 한다. 신규 캐릭터 기본값이 둘이면 어느 것을 쓸지 정할 수 없기 때문이다.

이 사다리를 흐름도로 그리면 다음과 같다. 점선 끝의 상자는 이 도구가 **보지 않는 것**이다.

```mermaid
flowchart TD
  A["CSV 읽기<br/>CsvTable.Load"] --> B{"칸 수·헤더·<br/>정수 변환 오류"}
  B -->|"있음"| X["오류를 모은다<br/>(그 줄은 버리고 계속)"]
  B -->|"없음"| C["키 중복 검사<br/>7개 표"]
  C --> D["참조 검사<br/>드롭·퀘스트·배치·상점"]
  D --> E["값 범위 검사<br/>Permille·MaxStack·스킬 값 등"]
  E --> F["맵 대조<br/>Spawn·Patrol·포털"]
  F --> G["한 줄 표 검사"]
  X --> H{"오류 1건 이상"}
  G --> H
  H -->|"예"| I["오류 출력, 종료 코드 1<br/>DB에 쓰지 않음"]
  H -->|"아니오"| J["검증 통과"]
  F -.-> K["보지 않음: 능력치·경험치 값,<br/>npc_drop·class_stat 키 중복,<br/>맵의 Spawn, 순찰 경로"]
```

### 23.3.6 맵 JSON과 글자 격자

맵은 CSV가 아니라 JSON이다. 4번 맵(잿불 수호자의 동굴)의 머리와 꼬리를 보자.

```json
{
  "mapId": 4,
  "name": "잿불 수호자의 동굴",
  "tileSize": 64,
  "spawnX": 352,
  "spawnY": 352,
  "tiles": [
    "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC",
    "CVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVC",
    "CVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVC",
    "CVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVC",
    "CVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVC",
    "CVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVC",
    "CVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVC",
    "CVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVVC",
```
*`data/maps/4-ember-cave.json:1-15`*

`tiles`는 **글자 하나가 칸 하나**인 격자다. 문자열 한 줄이 맵의 한 행이다. 이 맵은 40칸 너비에 30행이고 칸 하나가 64픽셀이다(`tileSize`). `C`(절벽)로 테두리를 두르고 안쪽은 `V`(동굴 바닥)다. 그 뒤로 `objects`(바위·횃불·해골 같은 장식과 충돌체)와 `portals`가 이어진다.

```json
  "portals": [
    {
      "x": 192,
      "y": 320,
      "width": 64,
      "height": 64,
      "targetMapId": 3,
      "targetX": 2528,
      "targetY": 1760
    }
  ],
  "instanced": false
}
```
*`data/maps/4-ember-cave.json:161-173`*

포털은 사각형(`x`, `y`, `width`, `height`)이고 밟으면 `targetMapId`의 `(targetX, targetY)`로 간다. 이 맵에는 3번 맵으로 가는 포털이 하나 있다.

**왜 JSON과 글자 격자인가.** 이진 형식이나 타일 번호 배열은 지형이 눈에 안 보인다. 글자 격자는 텍스트 편집기에서 지형이 보이고, git diff가 그대로 "어디를 고쳤는가"가 된다([`docs/usage.md#data-pipeline`](../../docs/usage.md#data-pipeline) 2.3절). 전용 에디터를 만들지 않기로 한 경계와 짝이 되는 결정이다.

글자가 지형이 되는 표는 코드에 있다.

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

글자는 열네 개다(`G D R S F L B` 걸을 수 있음, `W C X`와 `A` 막힘, `V N M`은 신규 지역용 바닥). 이 표는 **문서와 다르다.** [`docs/usage.md#data-pipeline`](../../docs/usage.md#data-pipeline) 2.3절의 글자 표는 열 개만 적고 `V`·`A`·`N`·`M`이 빠졌다. 14장에서도 지적했듯 코드가 맞고 문서가 뒤처졌다. 그리고 용암(`A`)은 걸을 수 없고(`TileTypeExtensions.BlocksMovement`: 물·절벽·벽·용암) 늪(`M`)과 눈(`N`)은 걸을 수 있다. 글자만 보고 짐작하지 말고 `BlocksMovement`를 봐야 한다.

파일 한 장을 `MapDefinition`으로 굽는 곳은 `ToDefinition`이다.

```csharp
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
*`SharedWorld/MapDataFile.cs:78-108`*

- **80~84행** 줄이 하나도 없거나 줄마다 길이가 다르면 **예외**다. 이 예외 메시지는 몇 번째 줄이 어긋났는지 **알려 주지 않는다**("첫 줄은 100칸이다"까지만). 눈으로 찾아야 한다.
- **90~91행** 표에 없는 글자는 좌표와 함께 예외다. 이 도구가 가장 친절한 곳이다.
- **95행** 오브젝트를 올리면서 **콜리전을 굽는다.** 글자가 같은 칸이라도 바위나 덤불이 있으면 막힌다. 아래 그림에서 눈으로 확인한다.
- **99~106행** 서비스 NPC의 배치와 반경·재고 중복을 본다. 이 검사는 **맵을 읽는 모든 프로세스가** 로드 때 한다.

예외 하나가 로드 전체를 멈춘다는 점이 CSV 검증과 다르다. CSV 쪽은 오류를 **모으지만** 맵 쪽은 **첫 예외에서 끝난다.** `MapCatalog`가 `Lazy<MapSet>`이기 때문이다. 처음 쓰는 순간 한 번 읽고, 예외가 나면 그 예외가 **캐시되어** 이후 모든 접근에서 같은 예외가 다시 던져진다(`LazyThreadSafetyMode.ExecutionAndPublication`의 성질). 틀린 맵 파일로 뜬 프로세스는 반쯤 동작하는 상태가 아니라 맵이 필요한 모든 곳에서 실패한다. 실패를 숨기지 않는 쪽이라 적절하다.

![맵 JSON의 글자 격자가 지형 칸과 오브젝트 콜리전을 거쳐 통행 격자가 되는 과정과 맵 데이터 버전 계산](../images/ch23-map-grid.svg)

그림은 마을 맵의 한 구역이다. ①의 글자가 ②의 지형 막힘이 되고, ③에서 오브젝트의 콜리전이 더해진다. 주황색 칸이 글자는 풀(`G`)이나 모래(`S`)인데 오브젝트 때문에 막힌 칸이다. 실제로 `MapCatalog.IsWalkable`가 답하는 것은 ③이다. ③은 `MapCatalog`를 직접 불러 얻은 값이다(23.7절 실습 6).

### 23.3.7 반영: `GameDataImporter`

반영 클래스의 주석은 두 규칙으로 요약된다.

```csharp
/// <summary>
/// 검증을 통과한 기획 자료를 DB에 반영한다.
///
/// <b>덮어쓴다.</b> 예전 시딩은 "이미 있는 행은 건드리지 않는다"였다 — 개발 DB를 다시 만들 때
/// 운영자가 손으로 고친 값을 지키려는 규칙이었지만, 그 규칙이 있으면 기획자가 CSV 를 고쳐도
/// 서버에 반영되지 않는다. 파이프라인이 생긴 지금은 CSV 가 유일한 원본이고, 손으로 고친 값은
/// 다음 반영에서 사라지는 것이 맞다.
///
/// 지우지는 않는다. CSV 에서 없어진 행을 DB 에서 지우면 그 행을 참조하는 캐릭터 자료가 함께 깨진다.
/// 쓰지 않을 자료는 Enabled 를 0 으로 두는 것이 맞다.
/// </summary>
public sealed class GameDataImporter(IRelationalConnectionFactory connections, IDatabaseDialect dialect)
```
*`tools/DataPipeline/GameDataImporter.cs:7-18`*

**덮어쓴다.** 예전 시딩은 "이미 있는 행은 건드리지 않는다"였다. 개발 DB를 다시 만들 때 손으로 고친 값을 지키려는 규칙이었지만, 그 규칙이 있으면 기획자가 CSV를 고쳐도 서버에 반영되지 않는다. CSV가 유일한 원본이 된 지금은 손으로 고친 값이 다음 반영에서 사라지는 것이 맞다. `tests/ImplementationChecks`가 이 계약을 확인한다. 개발 DB의 스킬 1001의 `Power`를 999로 손으로 바꾼 뒤 파이프라인을 다시 돌려 CSV 값으로 돌아오는지 본다(`tests/ImplementationChecks/Program.cs:136-205`).

**지우지 않는다.** CSV에서 사라진 행을 DB에서 지우면 그 행을 참조하는 쪽(그 아이템을 들고 있던 캐릭터, 그 퀘스트를 진행 중이던 캐릭터)이 깨진다. 앞 절에서 본 대로 Game DB의 `CharacterItem.Code`와 `CharacterQuest.QuestId`는 Master DB를 가리키지만 DB가 지켜 주지 않기 때문이다. 쓰지 않을 자료는 `Enabled`를 0으로 둔다. **그런데 이 규칙에는 구멍이 있다.** 아래에서 다시 본다.

Master 반영은 하나의 트랜잭션이다.

```csharp
    public async Task<int> ImportMasterAsync(GameDataSet data, CancellationToken token = default)
    {
        await using var connection = await connections.OpenAsync("Master", token);
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        var rows = 0;

        foreach (var world in data.Worlds)
            rows += await UpsertAsync(connection, transaction, "World", ["WorldId"],
                [("WorldId", world.WorldId), ("WorldName", world.WorldName), ("GateWayIp", world.GatewayIp), ("GateWayPort", world.GatewayPort)], token);

```
*`tools/DataPipeline/GameDataImporter.cs:21-30`*

연결을 열고(23행), 쓰기 트랜잭션을 시작하고(24행), 표마다 줄을 하나씩 `UpsertAsync`로 쓴다. 맨 끝에서 커밋한다.

```csharp
        foreach (var skill in data.Skills)
            rows += await UpsertAsync(connection, transaction, "Skill", ["SkillId"],
                [("SkillId", skill.SkillId), ("Name", skill.Name), ("ClassCode", skill.ClassCode), ("Kind", skill.Kind),
                 ("Target", skill.Target), ("Power", skill.Power), ("RangePixels", skill.RangePixels),
                 ("CooldownMs", skill.CooldownMs), ("DurationMs", skill.DurationMs), ("BuffKind", skill.BuffKind),
                 ("BuffValue", skill.BuffValue), ("RequiredLevel", skill.RequiredLevel), ("Enabled", skill.Enabled)], token);

        foreach (var quest in data.Quests)
            rows += await UpsertAsync(connection, transaction, "Quest", ["QuestId"],
                [("QuestId", quest.QuestId), ("Name", quest.Name), ("Kind", quest.Kind), ("TargetId", quest.TargetId),
                 ("TargetCount", quest.TargetCount), ("RequiredLevel", quest.RequiredLevel), ("RewardExp", quest.RewardExp),
                 ("RewardGold", quest.RewardGold), ("RewardItemCode", quest.RewardItemCode), ("Enabled", quest.Enabled)], token);

        await transaction.CommitAsync(token);
        return rows;
```
*`tools/DataPipeline/GameDataImporter.cs:75-89`*

한 줄이라도 DB 제약(`CHECK`·`PRIMARY KEY`)에 걸려 예외를 던지면 **Master 전체가 롤백**된다. 커밋(88행)에 닿지 못하고 트랜잭션이 닫히기 때문이다. Master 표 12개가 같이 가거나 같이 안 간다. 이 점은 좋다. 월드 반영은 다른 트랜잭션이라 이 보호가 **월드 사이로는 이어지지 않는다**(23.5.2절).

실제로 줄 하나를 쓰는 `UpsertAsync`는 이렇다.

```csharp
    private async Task<int> UpsertAsync(DbConnection connection, DbTransaction transaction, string table,
        string[] keys, (string Column, object Value)[] values, CancellationToken token)
    {
        var updates = values.Where(value => !keys.Contains(value.Column)).ToArray();
        var where = string.Join(" AND ", keys.Select(key => $"{dialect.QuoteIdentifier(key)}=@{key}"));
        if (updates.Length > 0)
        {
            var set = string.Join(",", updates.Select(value => $"{dialect.QuoteIdentifier(value.Column)}=@{value.Column}"));
            var updated = await ExecuteAsync(connection, transaction,
                $"UPDATE {dialect.QuoteIdentifier(table)} SET {set} WHERE {where}", token,
                [.. values.Select(value => ($"@{value.Column}", value.Value))]);
            if (updated > 0) return updated;
        }

        var columns = string.Join(",", values.Select(value => dialect.QuoteIdentifier(value.Column)));
        var parameters = string.Join(",", values.Select(value => $"@{value.Column}"));
        return await ExecuteAsync(connection, transaction,
            $"INSERT INTO {dialect.QuoteIdentifier(table)} ({columns}) SELECT {parameters}"
            + $" WHERE NOT EXISTS (SELECT 1 FROM {dialect.QuoteIdentifier(table)} WHERE {where})", token,
            [.. values.Select(value => ($"@{value.Column}", value.Value))]);
    }
```
*`tools/DataPipeline/GameDataImporter.cs:124-144`*

- **127~128행** 키가 아닌 칸이 갱신 대상이고, `WHERE`는 키로 만든다.
- **132~135행** 먼저 `UPDATE`를 하고, **한 행이라도 맞았으면 끝**이다(`updated > 0`).
- **138~143행** 아무 행도 안 맞았으면 `INSERT ... SELECT ... WHERE NOT EXISTS`로 삽입한다. `NOT EXISTS`는 같은 키가 두 번 들어가지 않게 하는 안전장치다.
- 같은 CSV에 같은 키가 **두 줄**이면 첫 줄이 삽입하고 둘째 줄이 그것을 갱신한다. 마지막 줄이 이긴다. 검증이 이를 보지 않는 표에서 그대로 일어난다.

`MERGE`·`ON CONFLICT`를 쓰지 않는 이유가 주석(122~123행)에 있다. 세 DB(SQLite·MySQL·PostgreSQL)의 문법이 갈라지기 때문이다. 왕복이 두 번이지만 배포 때만 도는 도구라 비용이 문제되지 않는다. 반환값은 "쓴 행 수"이고, **값이 안 바뀌었어도 맞은 행은 센다.** 같은 CSV를 두 번 반영하면 같은 숫자가 나온다(SQLite에서 직접 확인했다. MySQL에서도 같은 코드가 돌지만 숫자가 어떻게 나오는지는 확인하지 못했다).

월드 반영에는 예외가 하나 있다.

```csharp
    public async Task<int> ImportWorldAsync(GameDataSet data, string connectionName, int worldId, CancellationToken token = default)
    {
        await using var connection = await connections.OpenAsync(connectionName, token);
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        var rows = 0;
        foreach (var spawn in data.NpcSpawns.Where(spawn => spawn.WorldId == worldId))
        {
            rows += await UpsertAsync(connection, transaction, "NpcSpawn", ["NpcId"],
                [("NpcId", spawn.NpcId), ("MapId", spawn.MapId), ("NpcTypeId", spawn.NpcTypeId),
                 ("SpawnX", spawn.SpawnX), ("SpawnY", spawn.SpawnY), ("PatrolX", spawn.PatrolX), ("PatrolY", spawn.PatrolY),
                 ("MoveSpeed", spawn.MoveSpeed), ("Enabled", 1)], token);

            // NpcState 는 진행 중인 위치라 덮어쓰지 않는다. 없을 때만 만든다.
            // PostgreSQL 은 인용하지 않은 식별자를 소문자로 접으므로 표·칸 이름을 모두 인용한다.
            await ExecuteAsync(connection, transaction,
                $"INSERT INTO {Q("NpcState")} ({Q("NpcId")},{Q("PositionX")},{Q("PositionY")},{Q("PatrolTarget")},{Q("StateVersion")})"
                + $" SELECT @id,@x,@y,0,0 WHERE NOT EXISTS (SELECT 1 FROM {Q("NpcState")} WHERE {Q("NpcId")}=@id)", token,
                ("@id", spawn.NpcId), ("@x", spawn.SpawnX), ("@y", spawn.SpawnY));
        }

        await transaction.CommitAsync(token);
        return rows;
    }
```
*`tools/DataPipeline/GameDataImporter.cs:96-118`*

- **이 월드의 배치만 골라 `NpcSpawn`에 UPSERT한다.** **`Enabled`는 CSV에 있는 줄에 항상 1**을 쓴다(`npc_spawn.csv`에는 `Enabled` 칸이 없다). **[고침]** 이제 같은 월드의 DB에 있으면서 CSV에는 없는 배치는 `Enabled=0`으로 꺼진다(`WriteWorldAsync`). 고치기 전에는 CSV에서 NPC를 지워도 DB의 `Enabled`는 1로 남아 NPC가 계속 나왔다. 실습 4는 고치기 전의 결과를 기록한 것이다.
- **108~113행** `NpcState`(NPC의 **현재** 위치·순찰 목표)는 **없을 때만** 만든다. 배치(`NpcSpawn`)는 기획 자료지만 현재 위치는 런타임 상태이기 때문이다. 반영할 때마다 NPC가 원위치로 순간이동하면 자료 반영이 아니라 사고다. 부작용도 있다. 스폰 좌표를 CSV에서 고쳐도 이미 `NpcState` 행이 있는 NPC는 **옛 위치**에 남는다(실습 4에서 확인했다).

이 부작용이 서버 동작으로 이어지는 길은 코드에서 읽은 것이다(실행하지 않았다). NPCServer는 `NpcState`의 위치로 시작하고(`DBWorkerServer/NpcRepository.cs:90-94`의 `COALESCE(t.PositionX,s.SpawnX)`), Field는 `SpawnX`로 시작한다(`FieldWorld.LoadNpcs`가 `PositionX = SpawnX`로 둔다). 같은 NPC를 두 서버가 서로 다른 위치에서 시작할 수 있다는 뜻이다. 17장에서 본 대로 한 맵은 둘 중 한 서버만 맡으므로 평소에는 혼선이 없지만, 맵 담당이 바뀌면 드러날 수 있다.

### 23.3.8 서버가 읽는 순간

반영이 끝난 DB를 서버가 읽는 곳은 둘이다. **Field는 기동 때 한 번 읽어 메모리에 두고, DBWorker는 요청마다 읽는다.**

Field의 `ExecuteAsync`가 게임 루프를 시작하기 직전에 카탈로그 적재를 **배경 작업으로** 띄운다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        // 카탈로그는 배경에서 읽는다. 아직 못 읽었어도 이동·전투 tick은 그대로 돈다.
        LoadCatalogsAsync(token).Observe(_logger, "catalog load");
        using var timer = new PeriodicTimer(TickPeriod);
```
*`FieldServer/World/FieldRuntime.cs:1297-1301`*

`LoadCatalogsAsync(token).Observe(...)`는 기다리지 않는다. 주석 그대로 "아직 못 읽었어도 이동·전투 틱은 그대로 돈다." 다만 **읽을 때까지 이 Field는 서비스에 나서지 않는다**(아래). 적재 코드는 이렇다.

```csharp
            await LoadUntilSucceedsAsync("skill", () => _dbWorker.SkillsAsync(_options.WorldId, token), loaded =>
            {
                _skills.Load(loaded.Skills);
                _logger.LogInformation("Skill catalog loaded. Count={Count}", loaded.Skills.Count);
                return Task.CompletedTask;
            }, token);
```
*`FieldServer/World/FieldRuntime.cs:966-971`*

```csharp
        var delay = TimeSpan.FromSeconds(1);
        for (var attempt = 1; ; attempt++)
        {
            var loaded = await read();
            if (loaded.Result == 0 && loaded.Data is not null)
            {
                await apply(loaded.Data);
                _metrics.CatalogLoaded(catalog);
                return;
            }

            _metrics.CatalogLoadFailed(catalog);
            _logger.LogError("Catalog load failed; retrying. Catalog={Catalog} Attempt={Attempt} Result={Result} RetryInSeconds={Seconds}",
                catalog, attempt, loaded.Result, delay.TotalSeconds);
            await Task.Delay(delay, token);
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
        }
```
*`FieldServer/World/FieldRuntime.cs:996-1011`*

스킬 표 → 전투 표(`ClassStat`·`LevelExp`·`NpcType`·`NpcDrop`) → NPC 배치 순으로 같은 모양으로 읽는다. 처음에는 3번만 시도하고 경고 한 줄을 남긴 채 기본값(Fallback)으로 지나갔다. **지금은 성공할 때까지 1초, 2초, 4초... 최대 30초 간격으로 계속 다시 읽는다.** 실패마다 `Error` 로그와 지표 `field.catalog.load.failed{catalog}`를 남기고, 읽은 표는 `field.catalog.loaded{catalog}`를 1로 올린다. 다 읽기 전의 상태는 `FieldRuntime.CatalogsReady`(1019행)가 false로 말하며, 그동안 `/health/ready`는 503이고(`FieldServer/Program.cs:44`) `JoinAsync`(90행)와 `PrepareTransferAsync`(1084행)는 새 손님을 받지 않는다(`Full`로 답하므로 Gateway가 다른 Field로 옮긴다). 기본 능력치로 캐릭터를 만들면 표를 읽은 뒤에도 그 값이 남기 때문이다.

```csharp
            // NPC 배치는 전투 수치보다 뒤에 읽어야 한다. NPC의 최대 HP가 NpcType 표에서 오기 때문이다.
            await LoadUntilSucceedsAsync("npc spawn", () => _dbWorker.NpcSpawnsAsync(_options.WorldId, _options.ServedMapIds, token), async loaded =>
            {
                await OnLoopAsync(() => { _world.LoadNpcs(loaded.Npcs); return 0; }, token);
                _npcSpawnsLoaded = true;
                _logger.LogInformation("NPC spawns loaded. Count={Count} Maps={Maps}", _world.NpcCount, string.Join(",", _options.ServedMapIds));
            }, token);
```
*`FieldServer/World/FieldRuntime.cs:982-988`*

NPC 배치는 **전투 표 다음에** 읽는다(982행 주석). `FieldNpc`가 만들어질 때 `NpcTypeData`를 받아서 최대 체력을 정하기 때문이다. 읽은 배치를 월드에 올리는 작업은 **게임 루프 위에서** 한다(`OnLoopAsync`). 월드를 바꾸는 코드는 루프 스레드만 실행한다는 12·13장의 규칙이다.

읽은 값을 담는 카탈로그는 모양이 같다. `NpcTypeCatalog`를 보자.

```csharp
    public static readonly NpcTypeData Fallback = new()
    {
        NpcTypeId = 0, Name = "Unknown", MaxHp = 30, Attack = 5, Defence = 0,
        ExpReward = 0, GoldReward = 0, RespawnMs = 5000, AttackCooldownMs = 1000,
    };

    private volatile IReadOnlyDictionary<int, NpcTypeData> _types = new Dictionary<int, NpcTypeData>();
    private volatile IReadOnlyDictionary<int, DropEntryData[]> _drops = new Dictionary<int, DropEntryData[]>();

    public bool Loaded { get; private set; }

    public void Load(IEnumerable<NpcTypeData> types, IEnumerable<DropEntryData> drops)
    {
        _types = types.ToDictionary(type => type.NpcTypeId);
        _drops = drops.GroupBy(drop => drop.NpcTypeId).ToDictionary(group => group.Key, group => group.OrderBy(drop => drop.ItemCode).ToArray());
        Loaded = true;
    }

    public NpcTypeData For(int npcTypeId) => _types.TryGetValue(npcTypeId, out var type) ? type : Fallback;
```
*`FieldServer/World/NpcTypeCatalog.cs:11-29`*

- **11~15행** 내장 기본값 `Fallback`이다. 체력 30, 공격 5, 방어 0, 보상 0.
- **17~18행** 표를 사전으로 들고 있다. `volatile`이라 다른 스레드가 새 사전으로 **통째로 바꿔 끼우면** 읽는 쪽이 옛 사전이나 새 사전 중 하나를 본다.
- **22~27행** `Load`는 받은 표로 사전을 새로 만들고 `Loaded = true`로 둔다.
- **29행** `For(id)`는 없는 번호에 **Fallback을 돌려준다.** 오류가 아니다.

`StatCatalog`의 Fallback은 체력 100·공격 10·방어 0이다(`FieldServer/World/StatCatalog.cs:12-15`). 처음 이 장을 쓸 때는 `Loaded` 속성을 읽는 곳이 없어 이 값들이 조용히 쓰였다. 지금은 `FieldRuntime.CatalogsReady`가 네 가지 적재 상태를 읽어 readiness와 입장 허용을 정한다. 그래서 **Fallback 값은 표를 아직 못 읽은 짧은 구간의 값일 뿐, 손님이 있는 채로 쓰이지 않는다.** 아래 실행 결과는 고치기 전에 카탈로그 객체를 직접 불러 본 것이고, 객체의 Fallback 자체는 그대로다.

이 Fallback이 실제로 무엇을 돌려주는지 **직접 실행해 확인했다.** 카탈로그를 읽지 않은 상태의 `NpcTypeCatalog`·`StatCatalog`를 만들어 불러 본 결과다.

```text
NpcTypeCatalog.Loaded=False For(4): Name=Unknown MaxHp=30 Exp=0 Gold=0
StatCatalog.Loaded=False For(0,5): MaxHp=100 Attack=10 Defence=0 NeedExp(1)=0 MaxLevel=1
```

동굴 수호 골렘(종류 4, 표에서는 체력 700·경험치 250·골드 90)이 **체력 30에 보상 0**인 `Unknown`이 되고, 5레벨 전사(표에서는 체력 180·공격 22·방어 13)가 체력 100·공격 10·방어 0이 된다. `NeedExp(1)=0`은 "최고 레벨"을 뜻하는 값이라, Field가 보내는 진행 정보에서 1레벨 캐릭터가 최고 레벨처럼 보인다. 서버는 **멀쩡히 돌고** 게임도 되지만 완전히 다른 게임이다.

한편 걸을 수 없는 칸의 NPC는 로드 때 걸러진다.

```csharp
    public void LoadNpcs(IEnumerable<NpcSpawnData> spawns)
    {
        _npcs.Clear();
        _npcGrid.Clear();
        foreach (var spawn in spawns.Where(spawn => MapCatalog.IsWalkable(spawn.MapId, spawn.SpawnX, spawn.SpawnY) && MapCatalog.IsWalkable(spawn.MapId, spawn.PatrolX, spawn.PatrolY)))
        {
            spawn.PositionX = spawn.SpawnX;
            spawn.PositionY = spawn.SpawnY;
            var npc = new FieldNpc(spawn, _npcTypes.For(spawn.NpcTypeId), _time);
            _npcs[spawn.NpcId] = npc;
            _npcGrid.Place(npc.NpcId, npc.MapId, npc.X, npc.Y);
        }
    }
```
*`FieldServer/World/FieldWorld.cs:72-84`*

검증과 같은 판정(`MapCatalog.IsWalkable`)을 런타임이 **한 번 더** 한다(76행). 맵 파일이 나중에 바뀌어 NPC가 막힌 칸에 놓이더라도 죽지 않고 **빠진다.** 다만 빠졌다는 로그가 없다. `NPC spawns loaded. Count=...`의 숫자(996행)가 유일한 단서다.

**DBWorker는 반대로 요청마다 DB를 읽는다.** 캐시가 없다. 보상 한 번이 나올 때마다 경험치 곡선(`LevelExp`)을 읽는다.

```csharp
            while (levels.TryGetValue(level, out var need) && need > 0 && exp >= need) { exp -= need; level++; }
```
*`DBWorkerServer/CombatRepository.cs:123-123`*

위 줄의 `levels`는 같은 요청 안에서 `LevelCurveAsync`(`CombatRepository.cs:330-337`)가 DB에서 읽은 값이다. 아이템의 `MaxStack`·`Price`·`Tradable`, 퀘스트 정의, 스킬의 직업별 요구 레벨도 마찬가지다. 그래서 **반영이 끝나는 순간 DBWorker는 새 값**으로 일하고, **Field는 재기동할 때까지 옛 값**으로 일한다. 이 어긋남이 아래 그림의 "섞인 구간"이다. 세로 선이 지금 시각이다.

![반영 뒤 서버 종류별로 새 값을 읽는 시점이 달라 생기는 섞인 구간](../images/ch23-mixed-window.svg)

[`docs/usage.md#data-pipeline`](../../docs/usage.md#data-pipeline) 5절은 "대부분 기동 시 한 번 읽는다"고 적었다. Field에게는 맞지만 DBWorker에게는 맞지 않다. 이 차이가 문제 되는 때는 한 변경이 **두 서버에 걸친** 값일 때다. 예를 들어 `level_exp.csv`의 필요 경험치를 바꾸면 레벨업 판정(DBWorker, `CombatRepository.cs:123`)은 새 곡선을 쓰고, Field가 클라이언트에 알리는 `NeedExp`(`PlayerState.Progress()`, `PlayerState.cs:372`)는 `StatCatalog`의 옛 곡선에서 온다. 반영과 재기동 사이에는 화면의 진행 막대와 실제 레벨업 시점이 어긋날 수 있다. **그러므로 운영 절차는 "접속을 막고, 반영하고, 모든 프로세스를 같은 릴리스로 재기동"이다**([`docs/content-expansion.md`](ch22-quest-trade-party-chat.md) 배포와 복구 절).

NPCServer는 맵의 lease를 새로 잡을 때마다 `NpcSpawn`을 읽는다(`NPCServer/Simulation/NpcLoop.cs`의 `RunCycleAsync`). 정상 운영에서는 재기동이나 인계 때가 곧 새로 읽는 시점이다.

한 가지를 코드에서 **도출했지만 실행으로는 확인하지 못했다.** `PlayerState`는 능력치를 `EnsureStats`에서 **한 번 계산하고 더러워질 때까지**(레벨업·장비 변경) 쥐고 있다(`FieldServer/World/PlayerState.cs:84-123`). Field가 막 뜬 직후 카탈로그를 읽기 전에 입장해 능력치를 한 번이라도 계산한 캐릭터는 다음 레벨업이나 장비 변경까지 Fallback 능력치를 쥘 수 있다. Field의 readiness가 카탈로그 적재를 기다리지 않으므로 이론상 가능한 창이다. 실제로 그 창에 입장해 본 적은 없다.

### 23.3.9 `MapDataVersion`과 클라이언트 호환성

맵은 CSV와 달리 **서버와 클라이언트가 같은 파일을 읽는다.** 서버는 통행 판정에, 클라이언트는 그리기와 예측 이동에 쓴다. 15장에서 본 대로 클라이언트가 서버와 같은 식으로 이동을 예측하려면 **같은 맵**을 들고 있어야 한다. 서로 다른 맵을 쓰는 순간 클라이언트는 벽이 없는 곳에서 걸어가고 서버는 그 걸음을 되돌린다.

그 일치를 확인하는 표가 `MapDataVersion`이다.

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

- **52행** 파일 이름 순서로 읽는다. 디렉터리 열거 순서가 운영체제마다 다를 수 있기 때문이다.
- **55행** `2166136261`은 **FNV-1a 32비트 해시**의 초기값이다. 암호용이 아니라 "내용이 바뀌었는가"를 가볍게 확인하는 용도다.
- **61~64행** 파일 글자에서 **공백을 뺀** 나머지를 해시에 섞는다. 들여쓰기·줄바꿈만 바꿔도 버전이 안 바뀌고, 글자 하나를 바꾸면 바뀐다.
- **68행** 최상위 비트를 떼어 양수 `int`로 만든다. 패킷에 `int`로 실린다.

예전에는 사람이 올리는 상수였고, 그래서 자료를 고치고 상수 올리는 것을 잊는 일이 생겼다(`MapCatalog.cs` 주석). 파일 내용에서 **계산**하면 잊을 수 없다.

버전이 어디서 비교되는지가 중요하다.

| 어디서 | 비교하는 코드 | 다르면 |
| --- | --- | --- |
| Gateway → Field 링크 hello | `FieldGameServer.cs:56` | Field가 **로그 없이 연결을 닫는다** |
| 클라이언트의 시야 패킷(`EntityEnter`) 처리 | `FieldScene.cs:980` | 그 패킷을 **조용히 무시한다** |

(Gateway가 클라이언트에 버전을 실어 보내는 곳은 `FieldAdmissionHandler.cs:31`이다. 비교하는 쪽이 아니라 알려 주는 쪽이다.)

```csharp
                if (hello is null || hello.ProtocolVersion != 1 || hello.WorldId != _options.WorldId || hello.MapDataVersion != MapCatalog.MapDataVersion
                    || !_acceptedKeys.Matches("gateway", hello.InternalKey) || !Guid.TryParseExact(hello.GatewayInstanceId, "N", out _)) return;
```
*`FieldServer/Networking/FieldGameServer.cs:56-57`*

Field는 Gateway가 보낸 hello의 `MapDataVersion`이 자기 것과 다르면 `return`으로 **끝낸다.** 로그도 응답도 없다. 같은 조건에서 월드 번호·내부 키·인스턴스 ID도 함께 확인하므로 거절 이유가 여럿인데 어느 것인지는 Field 쪽에 흔적이 없다. Gateway 쪽에는 "Field hello was rejected"를 담은 `IOException`이 `Field game link disconnected` 경고로 **1초마다** 찍힌다(`GatewayServer/Field/FieldGameConnectionManager.cs:150,160,162`). 이유가 키 불일치인지 월드 불일치인지 맵 버전 불일치인지는 이 로그로 구분되지 않는다.

```csharp
                if (networkEvent.Enter.MapId != _mapId || networkEvent.Enter.MapDataVersion != MapCatalog.MapDataVersion) continue;
```
*`TestClient/Scenes/FieldScene.cs:980-980`*

클라이언트는 시야 패킷의 맵 번호나 버전이 자기 것과 다르면 그 패킷을 `continue`로 **건너뛴다.** 화면에는 아무것도 나타나지 않는다. 오류 대화상자도 없다. 서버는 정상이고 클라이언트도 정상인데 **내 맵 파일만 낡은** 사용자는 텅 빈 필드를 본다. 이 저장소의 TestClient는 서버와 같은 `MapCatalog`를 쓰고 빌드 산출물 옆의 `data/maps`를 읽으므로 맵 파일이 클라이언트 빌드의 일부가 된다. 상용이라면 클라이언트 빌드 버전(`ClientBuild.Version`)과 맵 버전을 함께 올려야 하고, 그 정책이 `ClientAccess:MinimumClientVersion`이다. 맵을 고치는 배포는 **클라이언트 배포이기도 하다.**

버전이 바뀌는 범위도 알아 둘 만하다. 글자 하나 수정뿐 아니라 **서비스 NPC의 대사·상점 재고·반경·포털 좌표**가 모두 같은 JSON 안에 있어 맵 버전을 바꾼다(직접 확인: 서비스 반경 192를 191로 바꾸는 것만으로 버전이 달라진다). 반대로 `item.csv`의 가격을 고치는 일은 맵 버전을 바꾸지 않는다. 상점 **재고**는 맵 JSON에, **가격**은 CSV에 있기 때문이다. 그러므로 가격만 바꾸는 배포는 맵 버전이 같아 프로세스를 일부씩 재기동해도 링크가 거절되지 않고, 재고를 바꾸는 배포는 Gateway와 Field를 한꺼번에 같은 맵으로 맞춰야 한다.

```mermaid
flowchart LR
  A["맵 JSON 수정"] --> B["프로세스마다<br/>MapDataVersion 달라짐"]
  B --> C{"Gateway와 Field의<br/>버전이 같은가"}
  C -->|"다름"| D["Field가 로그 없이 링크를 닫음<br/>Gateway는 1초마다 경고"]
  C -->|"같음"| E{"클라이언트의 맵 파일이<br/>서버와 같은가"}
  E -->|"다름"| F["시야 패킷을 조용히 무시<br/>빈 화면"]
  E -->|"같음"| G["정상"]
```

### 23.3.10 이 파이프라인이 놓이는 자리

개발과 배포 모두 같은 도구를 지나게 해 두었다. 개발만 다른 경로로 채우면 그 경로가 곧 상용과의 차이가 되고 검증되지 않은 채 남기 때문이다.

- **개발**: `tools/local/Initialize-Development.ps1`이 `tools/DatabaseSetup`을 부른다. `DatabaseSetup`은 마이그레이션으로 스키마를 올린 뒤 **같은 `GameDataSet.Load`·`Validate`·`GameDataImporter`**를 돌려 자료를 채운다(`tools/DatabaseSetup/Program.cs:37-50`).
- **배포**: [운영 런북](../../docs/operations-runbook.md) 2절의 순서다. `Publish-Servers.ps1`(단위 테스트를 통과해야 게시) → `Invoke-Migrations.ps1`(스키마) → `DataPipeline.dll --import`(자료) → `Start-Deployment.ps1`(기동). 마이그레이션이 자료 반영보다 **먼저**고, 자료 반영이 서버 기동보다 **먼저**다. 순서가 반대면 Master 표가 빈 채로 서버가 뜬다.
- **검사 두 겹**: `tests/ImplementationChecks`가 실제 `data/`를 `Load`·`Validate`해서 오류가 있으면 실패한다(`tests/ImplementationChecks/ContentExpansionContracts.cs:15-18`). 단위 테스트는 `data/`의 CSV를 직접 읽어 확인한다. 이것이 23.4절에서 "검증이 못 보는 것을 테스트가 일부 보충한다"고 말하는 이유다.

---

## 23.4 검증이 보는 것과 보지 못하는 것

지금까지 "검증이 있다"고만 말했다. 이 절은 그 검증이 **정확히 어디까지 보는지**를 정직하게 정리한다. 앞 장들에서 데이터 한 줄이 문제를 일으킨 이야기가 여러 번 나왔다(보스 드롭 9개 이상이면 보상 거절, 이동 속도 버프 상한, 순찰 직선, 맵 Spawn, 글자 표 10개↔14개). 그것들이 모두 **검증의 같은 빈틈**에서 나왔다는 것이 이 절의 요점이다. 그중 스킬 표와 이동 속도 버프 상한은 이 장을 처음 쓴 뒤 저장소가 메웠다. 아래 표는 그 변화를 같이 적는다.

![기획 데이터가 지나는 여섯 층이 각각 무엇을 막고 무엇을 통과시키는지를 보여 주는 검증 사다리](../images/ch23-validation-ladder.svg)

위쪽일수록 일찍, 싸게 잡는다. 오른쪽 붉은 칸은 나쁜 데이터가 **그 층을 통과하는** 경우다. 아래에서 하나씩 근거와 함께 본다. 근거 표기는 두 가지다. **[실행]**은 이 장을 쓰면서 격리된 복사본에서 직접 돌려 확인한 것이고, **[코드]**는 코드를 읽어 도출했지만 실행하지 않은 것이다.

### 23.4.1 검증이 막는 것 (모두 [실행])

복사본의 `data/`에 일부러 틀린 줄을 더하고 `--validate`를 돌렸다. 아래가 잡힌 것들이다. 스킬 두 줄은 이 장을 처음 쓸 때는 **통과**했고(아래 23.4.2의 옛 2번과 4번), 저장소가 스킬 표 검증을 넣은 뒤 현재 검증기로 다시 돌려 얻은 결과다 [실행]. 두 줄 모두 종료 코드 1이었다.

| 틀린 데이터 | 출력 |
| --- | --- |
| 드롭에 없는 아이템·없는 NPC 종류 | `npc_drop.csv:141  없는 ItemCode 다: 9999` |
| `Permille`이 5000 | `npc_drop.csv:142  Permille 은 1~1000 이어야 한다: 5000` |
| 물 위에 NPC 배치 | `npc_spawn.csv:34  Spawn 좌표가 걸을 수 없는 칸이다: (3552, 1312)` |
| 없는 맵에 NPC 배치 | `npc_spawn.csv:35  없는 MapId 다: 99` |
| 칸이 모자란 줄 | `npc_type.csv:9  칸 수가 헤더와 다르다. 헤더 9칸, 이 줄 4칸.` |
| 숫자가 아닌 값 | `npc_type.csv:9  MaxHp 은 정수여야 한다: '많이'` |
| 헤더 오타 | `npc_type.csv:1  필요한 칸이 없다: MaxHp` (이후 연쇄 오류 14건) |
| 아이템을 삭제 | 그 아이템을 쓰던 드롭 2줄·퀘스트 1줄·상점 재고 1곳이 각각 오류 |
| 스킬 `Kind=300` (범위 밖 종류) | `skill.csv:0  SkillId 1004: Kind·Target·BuffKind·Enabled 가 정의된 값이 아니다.` |
| 스킬 쿨다운 -1000, `Kind=9`, `Target=7`, `BuffKind=8` | 같은 `SkillId`에 오류 두 건(정의되지 않은 값, 범위 오류) |

마지막 행이 참조 무결성 검사가 **제값을 하는 장면**이다. `item.csv`에서 3003번 아이템 한 줄을 지우자 오류가 네 건 나왔다.

```text
npc_drop.csv:5  없는 ItemCode 다: 3003
npc_drop.csv:41  없는 ItemCode 다: 3003
quest.csv:4  없는 보상 ItemCode 다: 3003
maps:0  NPC 101의 판매 품목 3003가 없거나 판매 불가능하다.
검증 실패: 오류 4건.
```

사람이 `item.csv`만 고치고 그 아이템을 참조하는 곳을 놓치는 것은 가장 흔한 실수다. 이 도구는 참조하는 모든 곳을 한 번에 알려 준다. 그리고 이 실행은 **반영이 시작되지 않았음**도 보여 준다. 같은 복사본에 `--import`까지 줘도 DB는 바뀌지 않았다.

### 23.4.2 검증이 통과시키는 것

이제 반대다. 복사본에 **나쁜 데이터**를 넣고 `--validate`를 돌렸는데 모두 `검증 통과`가 나온 것들이다. "검증 통과"를 곧 "안전하다"로 읽으면 안 되는 이유다.

| # | 나쁜 데이터 | `--validate` | 그다음에 일어나는 일 | 근거 |
| ---: | --- | --- | --- | --- |
| 1 | ~~`npc_type.csv`를 CP949(한국어 엑셀의 "CSV")로 저장~~ **[고침]** | ~~통과~~ **이제 오류 1건, 종료 코드 1** | `CsvTable.Load`가 UTF-8이 아닌 바이트를 만나면 `UTF-8 이 아니다. 편집기에서 'CSV UTF-8' 로 다시 저장해야 한다.`를 낸다(`tools/DataPipeline/CsvTable.cs`). 고치기 전에는 이름이 깨진 글자(`�`)로 DB에 들어갔다 | 고치기 전 [실행], 현재 거절 [단위 테스트] |
| 2 | ~~`skill.csv`에 `Kind=300` 한 줄(`-1`도 같다)~~ **[고침]** | ~~통과~~ **이제 오류 1건, 종료 코드 1** | 처음 쓸 때는 반영도 통과하고, DBWorker가 스킬 표를 읽는 순간 `OverflowException`이 나서 **스킬 10개 전부**를 못 읽었다. 퀘스트 완료도 같은 읽기를 쓰므로 `Unavailable`이 된다. 지금 검증기는 `--validate`에서 거절하므로 이 경로로는 DB까지 오지 않는다. 검증을 거치지 않고 DB에 직접 들어간 행에는 같은 일이 지금도 일어난다 | 고치기 전 [실행]·[코드], 현재 거절 [실행] |
| 3 | ~~`class_stat.csv`에 `ClassCode=300` 한 줄~~ **[고침]** | ~~통과~~ **이제 오류 1건, 종료 코드 1** | `Validate`가 `ClassCode`가 `CharacterClassCode`(0~2)에 정의된 값인지 보고, `Level`·`MaxHp`·`AttackCooldownMs` 같은 범위도 본다. 고치기 전에는 전투 표 읽기(`CombatRepository.CatalogAsync`)가 `Convert.ToByte`에서 실패해 `ClassStat`·`LevelExp`·`NpcType`·`NpcDrop` **전부** 못 읽었다. 검증을 거치지 않고 DB에 직접 들어간 행에는 같은 일이 지금도 일어난다(`CHECK` 제약은 아직 없다) | 고치기 전 [실행], 현재 거절 [단위 테스트] |
| 4 | ~~스킬 한 줄이 쿨다운 -1000, `Kind=9`, `Target=7`, `BuffKind=8`~~ **[고침]** | ~~통과~~ **이제 오류 2건, 종료 코드 1** | 처음 쓸 때는 로드가 성공(스킬 11개)했다. 이 스킬이 게임 안에서 무엇을 하는지는 20장이 다룬다. 지금은 CSV 단계에서 거절된다 | 고치기 전 [실행]·20장, 현재 거절 [실행] |
| 5 | `class_stat.csv`의 `MoveSpeed=9999`, `MaxHp=0` | ~~통과~~ **MoveSpeed 오류, MaxHp 오류(종료 코드 1)** **[고침]** | `MoveSpeed`는 0 초과 `MovementLimits.MaxSpeedPerSecond`(640) 이하여야 한다. 버프가 최대(+100%)여도 한 걸음이 64픽셀을 넘지 않는 값이다. `MaxHp`는 1 이상이어야 한다. 검증을 거치지 않은 값에는 `PlayerState.MoveSpeed`의 `Math.Clamp`가 한 번 더 막는다 | 고치기 전 [실행], 현재 거절 [단위 테스트] |
| 6 | NPC 배치의 `MoveSpeed=9999` / 순찰 목표를 아주 먼 곳으로 | `MoveSpeed`는 ~~통과~~ **이제 거절(같은 상한)** **[고침]**. 순찰 목표는 여전히 통과 | `FieldNpc`·`NpcState`도 `Math.Clamp`로 같은 상한을 지킨다. 순찰 직선이 벽을 가로지르는지는 아무도 보지 않는다(17장) | 현재 거절 [단위 테스트] |
| 7 | 골렘의 드롭 줄 9개를 확률 1000으로 | 통과(검증은 줄 수를 제한하지 않는다. 의도다) | ~~보상 요청이 `ItemCodes.Count > 8`에 걸려 경험치·골드까지 통째로 거절~~ **[고침]** `NpcTypeCatalog.RollDrops`가 굴린 결과가 `CombatRewardRequest.MaxItemCodes`(8)를 넘으면 무작위로 8개만 남긴다. 보상 전체는 거절되지 않는다 | 고치기 전 거절 [코드], 현재 [단위 테스트] |
| 8 | `level_exp.csv`에서 5레벨 줄 삭제 | 통과 | DBWorker의 레벨업 루프가 5레벨에서 멈춘다. 5레벨이 사실상 상한이 된다 | validate [실행], 상한 [코드] |
| 9 | `npc_drop.csv`나 `class_stat.csv`에 **같은 키를 두 줄** | ~~통과~~ **이제 오류, 종료 코드 1** **[고침]** | `Validate`가 복합 키(`class_stat`은 ClassCode+Level, `npc_drop`은 NpcTypeId+ItemCode)의 중복을 겹친 줄 번호와 함께 거절한다. 고치기 전에는 뒤의 줄이 이겨서 슬라임의 3001 드롭이 600에서 10으로 바뀌었다 | 고치기 전 [실행], 현재 거절 [단위 테스트] |
| 10 | `world.csv`의 `GatewayPort`에 글자 | 통과 | 텍스트 칸이라 아무도 안 본다. 무슨 일이 생기는지는 확인하지 않았다 | validate [실행] |
| 11 | 맵 JSON의 `spawnX/Y`를 물 위로 | ~~통과~~ **이제 맵을 읽는 순간 예외** **[고침]** | `MapCatalog.VerifyRoutes`가 맵을 처음 읽을 때 기본 Spawn과 포털 출발·도착이 걸을 수 있는 칸인지, 도착이 다시 포털 안이 아닌지를 본다. `--validate`도 `MapCatalog`를 쓰므로 같은 예외로 멈춘다. 고치기 전에는 입장 위치가 막힌 칸이 되었다 | 현재 [코드] |
| 12 | 맵 JSON의 한 줄 길이를 하나 줄임 | 오류가 아니라 **예외 한 줄** | `맵 1: 줄마다 길이가 다르다. 첫 줄은 100칸인데 N번째 줄은 99칸이다.` 몇 번째 줄인지가 이제 메시지에 들어간다 **[고침]** | [코드] |
| 13 | 새 `NpcTypeId`를 서버 표에만 추가 | 통과(서버 입장에서는 정상) | 클라이언트에 그림 정보가 없으면 회색 대체 그림과 "알 수 없는 NPC N"으로 보인다 | [코드] |

2번과 3번은 이 절에서 가장 중요한 두 줄이다. `Kind`는 서버 코드에서 `byte`로 읽는다.

```csharp
                data.Skills.Add(new SkillData
                {
                    SkillId = Convert.ToInt32(reader.GetValue(0)),
                    Name = reader.GetString(1),
                    ClassCode = Convert.ToByte(reader.GetValue(2)),
                    Kind = Convert.ToByte(reader.GetValue(3)),
                    Target = Convert.ToByte(reader.GetValue(4)),
                    Power = Convert.ToInt32(reader.GetValue(5)),
                    Range = Convert.ToSingle(reader.GetValue(6)),
                    CooldownMs = Convert.ToInt32(reader.GetValue(7)),
                    DurationMs = Convert.ToInt32(reader.GetValue(8)),
                    BuffKind = Convert.ToByte(reader.GetValue(9)),
                    BuffValue = Convert.ToInt32(reader.GetValue(10)),
                    RequiredLevel = Convert.ToInt32(reader.GetValue(11)),
                });
```
*`DBWorkerServer/SkillRepository.cs:35-49`*

`Convert.ToByte(reader.GetValue(3))`(40행)는 값이 0~255를 벗어나면 `OverflowException`을 던진다. DB의 `Skill.Kind`는 그냥 `INTEGER`라 300이 저장되고 검증도 보지 않으니, 이 변환이 **처음으로 값을 의심하는 곳**이 되어 버린다. 그리고 예외는 이 한 줄만 건너뛰지 않는다. `ListAsync` 전체가 `catch`로 빠져 `DatabaseFailure`를 돌려준다.

```text
SkillRepository.ListAsync Result=7 Skills=null
fail: DBWorkerServer.SkillRepository[0] [SkillRepository.List] DB 예외 Kind: Other System.OverflowException: Value was either too large or too small for an unsigned byte.
```

정상 데이터에서는 `Result=0 Skills=10`이었다. 한 줄이 열 줄을 지운 셈이다. 이 결과는 서버를 띄워서 얻은 것이 **아니라** `SkillRepository`를 SQLite DB에 대고 직접 호출하는 작은 확인용 프로그램으로 얻었다. Field가 이 응답을 받은 뒤 무엇을 하는지는 코드에서 읽었다(23.3.8절: 3번 재시도 뒤 스킬 없이 동작). 같은 읽기를 쓰는 퀘스트 완료는 이렇다.

```csharp
            var skills = await new SkillRepository(connections, dialect).ListAsync(token);
            if (skills.Result != 0 || skills.Data is null) return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId);
```
*`DBWorkerServer/QuestRepository.cs:129-130`*

스킬 표를 못 읽으면 퀘스트 보상을 줄 수 없다. 보상이 새 스킬을 가르칠 수 있기 때문이다. 퀘스트 표와 아무 관계 없는 `skill.csv` 한 줄이 퀘스트 완료를 막는다. 해법은 있다. 그 줄을 `Enabled=0`으로 바꾸고 다시 반영하면 `WHERE Enabled=1` 필터가 그 줄을 빼므로 `Skills=10`으로 돌아온다(직접 확인했다). **하지만 원인을 모르는 채로 서버에서 스킬이 사라진 것을 보고 있는 운영자**에게는 이 해법이 보이지 않는다.

3번(`ClassCode=300`)도 같은 구조다. `CombatRepository.CatalogAsync`가 네 표를 **한 번에** 읽는데 그중 `ClassStat` 하나의 변환이 실패하면 네 표가 모두 실패한다.

```csharp
            await ReadAsync(connection, null,
                "SELECT ClassCode,Level,MaxHp,Attack,Defence,MoveSpeed,AttackRange,AttackCooldownMs FROM ClassStat ORDER BY ClassCode,Level", token,
                reader => data.ClassStats.Add(new ClassStatData
                {
                    ClassCode = Convert.ToByte(reader.GetValue(0)),
                    Level = Convert.ToInt32(reader.GetValue(1)),
                    MaxHp = Convert.ToInt32(reader.GetValue(2)),
                    Attack = Convert.ToInt32(reader.GetValue(3)),
                    Defence = Convert.ToInt32(reader.GetValue(4)),
                    MoveSpeed = Convert.ToSingle(reader.GetValue(5)),
                    AttackRange = Convert.ToSingle(reader.GetValue(6)),
                    AttackCooldownMs = Convert.ToInt32(reader.GetValue(7)),
                }));
```
*`DBWorkerServer/CombatRepository.cs:41-53`*

```text
CombatRepository.CatalogAsync Result=7 NpcTypes=null Drops=null
```

정상 데이터에서는 `NpcTypes=7 Drops=139`였다. 이 응답을 받은 Field는 `Combat catalog load failed. Field falls back to built-in stats.`를 남기고 23.3.8절의 Fallback으로 돈다. `class_stat.csv`에 `300`을 쓴 사람은 직업 번호 `30`을 쓰려다 0을 하나 더 친 것이다. **한 글자가 서버의 모든 몬스터를 체력 30짜리로 만든다.**

### 23.4.3 테스트가 보충하는 것, 못 하는 것

검증이 안 보는 곳을 테스트가 일부 본다. 저장소에서 `data/`를 직접 읽는 테스트는 세 곳이다.

- `tests/ImplementationChecks/ContentExpansionContracts.cs:15-18`: 실제 `data/`를 `Load`·`Validate`하고 오류가 있으면 **검사 전체가 실패**한다. CSV를 고치고 `--validate`를 안 돌렸어도 통합 검사가 대신 돈다.
- `tests/ImplementationChecks/Program.cs:552-570`(`VerifyMapRoutes`): 맵 1·2의 Spawn이 걸을 수 있는 칸인지, 포털 왕복의 도착 칸이 걸을 수 있고 다시 포털이 아닌지(무한 전이 방지)를 본다. `--validate`는 이 중 **포털의 걸을 수 있음만** 보고 맵의 Spawn과 "도착 칸이 다시 포털인가"는 보지 않는다.
- `tests/UnitTests/ContentExpansionTests.cs:18-46`: 맵 1·3·4에서 Spawn으로부터 서비스 NPC·포털·**종류 4 이상의** NPC 배치까지 걸어서 갈 수 있는지를 너비 우선 탐색으로 본다. 맵 2는 이 테스트에 없다.

그리고 개수를 고정하는 테스트가 있다.

```csharp
        Assert.Equal(194, items.Length);
        Assert.Equal(194, items.Select(row => row[0]).Distinct().Count());
        Assert.Equal(180, items.Count(row => Types.Contains(row[1])));
        var added = items.Where(row => Types.Contains(row[1]) && int.Parse(row[8]) >= (row[1] == "Weapon" ? 12 : 9)).ToArray();
        Assert.Equal(121, added.Length);
        Assert.Equal(28, added.Count(row => row[11] == "1"));
        var stock = TownService.Find(102)!.Stock;
        Assert.Equal(49, stock.Length);
```
*`tests/UnitTests/EquipmentAbundanceTests.cs:81-88`*

아이템이 194개, 장비가 180개, 추가 장비가 121개, 대장장이 재고가 49종이어야 한다고 **숫자로 못 박았다.** 새 장비가 획득 경로(상점·드롭·퀘스트) 없이 들어가는 사고를 막는 데는 쓸모가 있다. 그러나 비용도 있다. **기획자가 아이템 줄 하나를 더하면 이 단위 테스트가 실패한다.** 숫자를 프로그래머가 고쳐 줘야 한다. 기획자가 프로그래머 없이 바꾸는 구조의 목적과 부딪히는 지점이다(코드를 읽고 도출했다. 실제로 줄을 더해 테스트를 돌려 보지는 않았다). 테스트가 지키려는 규칙은 "획득 경로가 있는가"인데 그 규칙은 `--validate`로 옮기는 편이 맞아 보인다.

테스트가 **못 하는** 것도 분명하다. 능력치·경험치 표의 값 범위, 능력치의 균형, 월드 2의 데이터, 그리고 무엇보다 **서버가 실제로 그 데이터를 읽어 제대로 동작하는지**다. 앞 장들에서 적은 "데이터 검증이 이것을 안 본다"는 항목은 이렇게 한곳으로 모인다.

### 23.4.4 총정리: 이 저장소의 데이터 검증 공백

앞 장들에서 따로따로 적은 것을 한 표로 모은다. 이 절에서 직접 확인한 것은 [실행]을 붙였다.

| 장 | 공백 | 이 절의 확인 |
| --- | --- | --- |
| 12·14·17장 | ~~`MoveSpeed` 범위 검사 없음~~ **고침**: 직업·NPC 배치의 `MoveSpeed`를 `MovementLimits`(640)로 막고, Field의 `PlayerState`·`FieldNpc`·`NPCServer`도 한 번 더 `Clamp`한다. 서브스텝(걸음을 조각내는 것)은 여전히 없다 | 9999가 이제 거절된다 [단위 테스트] |
| 14장 | ~~맵 Spawn이 걸을 수 있는 칸인지, 포털 도착 칸이 포털이 아닌지 로드 시점 검사 없음~~ **고침**: `MapCatalog.VerifyRoutes`가 맵을 읽을 때 본다 | Spawn이 물 위면 예외 [코드] |
| 14장 | 글자 표 문서 10개 ↔ 코드 14개 | 코드가 맞다(23.3.6절) |
| 17장 | 순찰 직선이 벽을 가로지르는지 검사 없음. (`MoveSpeed` 범위는 **고침**) | 직선은 통과 [실행] |
| 19장 | ~~NPC당 드롭 수 검사 없음(9개 이상이면 보상 전체 거절)~~ **고침**: 검증은 줄 수를 제한하지 않고, Field가 굴린 결과를 8개로 자른다 | 단위 테스트 |
| 20장 | ~~스킬 표 검증이 `SkillId` 중복뿐~~ **고침**: 열거형·범위·조합·버프 상한을 본다. DB `CHECK`는 아직 없다 | 처음엔 음수 쿨다운·`Kind=9`·`Kind=300`이 통과했고, 지금은 거절된다 [실행] |
| 17·19장 | ~~표 로딩 3회 실패 시 Fallback으로 조용히 동작, 지표·readiness 없음~~ **고침**: 성공할 때까지 재시도, `field.catalog.*` 지표, readiness·입장 거절 | 23.3.8절 |
| (이 장) | ~~`class_stat`·`npc_drop` 키 중복을 안 봄~~ **고침** | 이제 거절 [단위 테스트] |
| (이 장) | ~~한 줄의 범위 밖 값이 표 하나를 통째로 못 읽게 함~~ **고침(검증 단계)**: `ClassCode`·스킬의 `ClassCode`·`Kind`를 막는다. DB `CHECK`는 아직 없다 | `ClassCode=300`은 이제 거절된다 |
| (이 장) | ~~인코딩 검사 없음~~ **고침**: UTF-8이 아니면 거절한다 | CP949는 이제 거절된다 [단위 테스트] |
| (이 장) | 한 줄 표를 못 보는 표가 있음(키 중복은 **고침**) | `level_exp` 중간 줄 삭제가 통과 [실행]. 레벨 연속성 검사는 아직 없다 |
| (이 장) | ~~헤더 오타 하나가 연쇄 오류로 번짐, 일부 오류는 줄 번호 0~~ **고침**: 칸이 모자란 표는 줄을 읽지 않고, 읽기 오류가 있으면 참조 검증을 돌리지 않는다. 스킬·NPC 종류·외형·직업 능력치 오류에는 줄 번호가 붙고, 줄을 특정할 수 없는 오류는 `:0` 대신 파일 이름만 쓴다 | 헤더 오타는 이제 오류 한 건 [단위 테스트] |

이 공백을 메우는 방법은 어렵지 않았다. 전부 `GameDataSet.Validate`에 `foreach` 몇 개를 더하는 일이었다. 스킬 표가 그 첫 증거였고, `class_stat`(키 중복·`ClassCode`·`MaxHp > 0`·`MoveSpeed` 상한)과 `npc_drop`(키 중복), 인코딩, 헤더 오타, 줄 번호도 같은 방식으로 메웠다. NPC당 드롭 수는 검증이 아니라 보상 요청 쪽에서 처리했다(보스에게 드롭이 많은 것은 오류가 아니라 자료의 의도이기 때문이다). 남은 것은 이렇다. `class_stat`·`level_exp`의 레벨이 빠짐없이 이어지는지, `item.csv`의 `Name`에 `U+FFFD`가 없는지(UTF-8 검사가 대부분 대신한다), 순찰 직선이 벽을 가로지르는지다.

---

## 23.5 실패했을 때 일어나는 일

| 상황 | 증상 | DB·서버에 남는 것 | 회복 |
| --- | --- | --- | --- |
| 검증 오류가 있다 | 오류 목록, 종료 코드 1 | 없음(한 줄도 안 씀) | CSV를 고치고 다시 실행 |
| 반영 중 DB 제약 위반 | 예외 한 줄, 종료 코드 1 | **아무것도 반영되지 않는다.** Master와 모든 월드의 트랜잭션을 연 채 쓰고 마지막에 차례로 커밋한다(`ImportAllAsync`) | 원인을 고치고 같은 데이터로 다시 실행(멱등) |
| 월드 N번째 반영 실패 | `World 2 반영에 실패해 아무것도 반영하지 않았다: SQLite Error 1: 'no such table: NpcSpawn'.` | **없음**(Master도 월드 1도 옛 값). 커밋 단계 자체가 실패하면 어디까지 커밋됐는지를 메시지에 적는다 | 같은 데이터로 다시 실행 |
| CSV에서 행을 삭제함 | `NpcDrop` 줄은 DB에서도 지운다. `NpcSpawn` 줄은 `Enabled=0`으로 끈다. 나머지 표는 아무 일도 안 일어남 | 나머지 표의 행은 DB에 그대로 남음 | `Enabled`가 있는 표는 0, 없으면 수동 SQL(23.5.3절) |
| 서버가 표를 못 읽음 | Error 로그 + `field.catalog.load.failed` 지표 + `/health/ready` 503 | Field는 성공할 때까지 재시도하고 그동안 입장을 받지 않는다 | 원인(DBWorker·데이터)을 고치면 스스로 준비된다 |
| 맵 JSON이 프로세스마다 다름 | Gateway↔Field 링크가 거절됨 / 클라이언트에 빈 화면 | (없음) | 모든 프로세스를 같은 맵으로 재기동 |

### 23.5.1 잘못된 행

23.4절에서 본 대로 세 갈래다. (1) 검증이 줄 번호와 함께 잡는다. 가장 좋은 경우다. (2) 검증이 통과시키고 서버도 돌아가지만 **동작이 이상해진다**(드롭이 사라짐, 레벨 상한, 이름이 깨짐). 가장 나쁜 경우다. 증상이 몇 시간 뒤에 나오고 원인과 멀리 있다. (3) 검증이 통과시키지만 서버가 표를 **못 읽는다**(`ClassCode=300`. 스킬의 `Kind=300`은 이 장을 쓴 뒤 검증이 막았다). 나쁘지만 (2)보다는 낫다. 운영자가 로그에서 예외를 볼 수 있기 때문이다. 다만 그 로그가 DBWorker의 `[SkillRepository.List] DB 예외`이고 Field의 경고(`Skill catalog load failed`)와 서로 다른 프로세스의 로그라, 둘을 이어 붙여 읽어야 원인이 보인다.

### 23.5.2 부분 반영

> **[고침]** 아래는 고치기 전의 동작이다. 지금 `Program.cs`는 `GameDataImporter.ImportAllAsync`를 부른다. Master와 모든 월드의 연결과 트랜잭션을 **먼저 모두 열고**, 쓰기를 모두 끝낸 뒤에야 차례로 커밋한다. 어느 월드의 쓰기가 실패해도 아무것도 커밋되지 않으며 메시지는 `World 2 반영에 실패해 아무것도 반영하지 않았다: ...`처럼 어느 월드인지 말한다. 같은 실험을 SQLite에서 다시 했다. 월드 2의 `NpcSpawn` 표를 지우고 슬라임 체력을 바꿔 반영하자 Master의 슬라임 체력은 옛 값 그대로였다. 남는 틈은 **커밋 단계 자체의 실패**뿐이다. DB가 서로 다른 서버에 있으면 진짜 분산 트랜잭션이 아니기 때문이다. 그때는 `커밋에 실패했다. 이미 커밋된 곳: ...`로 어디까지 갔는지 적고, 같은 자료로 다시 실행하면 수렴한다. `tools/DatabaseSetup`(개발용 초기화)은 아직 `ImportMasterAsync`·`ImportWorldAsync`를 따로 부른다.

Master와 월드 반영은 **각각 다른 트랜잭션**이다. 세 번째에서 실패하면 앞의 두 번은 이미 커밋되어 있다.

```mermaid
sequenceDiagram
  autonumber
  participant T as DataPipeline
  participant M as Master DB
  participant W1 as Game DB 월드 1
  participant W2 as Game DB 월드 2
  T->>T: 검증 통과
  T->>M: 트랜잭션 1 (표 12개)
  M-->>T: 커밋
  T->>W1: 트랜잭션 2 (NpcSpawn)
  W1-->>T: 커밋
  T->>W2: 트랜잭션 3 (NpcSpawn)
  W2--xT: 실패
  Note over T: 종료 코드 1<br/>Master와 월드 1은 새 값<br/>월드 2만 옛 값
```

월드 2의 `NpcSpawn` 표를 일부러 망가뜨리고 반영해 보았다. 같은 복사본에서 슬라임의 체력(`npc_type.csv`)과 NPC 103의 스폰 좌표(`npc_spawn.csv`)를 바꾸었다. 결과는 다음과 같다(실행 결과).

```text
Master 반영: 419행
World 1 반영: 16행
SQLite Error 1: 'no such table: NpcSpawn'.
exit=1
```

DB를 조회하니 Master의 슬라임 체력과 월드 1의 NPC 103 좌표는 **이미 새 값**이었다. 월드 2는 옛 값이다. 서로 다른 월드가 서로 다른 데이터로 도는 상태다. 오류 메시지에는 **어느 월드에서** 실패했는지가 없다. 실패 직전의 `World 1 반영` 줄이 단서다.

다행히 UPSERT는 멱등이라 표를 고치고 **같은 명령을 다시 실행**하면 월드 2까지 반영되고 상태가 수렴한다(직접 확인했다). 이것이 반영을 "덮어쓰기"로 만든 이점이다. 그러나 이 수렴은 **운영자가 알아채야** 일어난다. 도구가 "월드 2가 아직 안 됐다"를 따로 알려 주지 않는다. 상용에서는 이 자리에 보통 자료 버전 기록이 있어(23.6절) 월드마다 "지금 어느 버전인가"를 볼 수 있다. 이 저장소에는 없다.

### 23.5.3 참조가 끊기는 쪽: 삭제와 롤백

> **[고침]** 아래 네 가지 중 앞의 둘은 고쳤다. (1) `npc_drop.csv`에서 지운 줄은 이제 `ImportMasterAsync`가 DB의 `NpcDrop`에서도 지운다(`RemoveAbsentAsync`). `NpcDrop`은 다른 표나 캐릭터 자료가 참조하지 않으므로 지워도 깨지는 것이 없다. (2) `npc_spawn.csv`에서 지운 배치는 그 월드의 `NpcSpawn`에서 `Enabled=0`이 된다(행은 `NpcState`가 참조하므로 지우지 않는다). 둘 다 SQLite에서 확인했다. 도구는 `CSV 에서 없어진 드롭·NPC 배치 정리: N행`으로 개수를 알려 준다. (3) 스폰 좌표를 바꿔도 `NpcState`의 위치는 그대로이고, (4) **행을 추가한 변경은 CSV를 되돌려도 롤백되지 않는다**는 것은 그대로다. (4)는 `Item`·`NpcType`처럼 캐릭터 자료가 참조하는 표라서 지우지 않는 정책이 옳기 때문이다. 그 표들에 `Enabled`를 두는 일은 아직 하지 않았다.

검증은 **추가·변경**의 참조는 잘 막는다(23.4.1절의 아이템 삭제 예). 문제는 **CSV에서 행을 삭제했을 때 DB에서는 아무 일도 안 일어난다**는 것이다. 이것은 의도다("지우지 않는다"). 그런데 이 의도가 반영 정책의 다른 부분과 부딪힌다. 복사본에서 확인한 것들이다([실행]).

- **드롭 줄 삭제**: `npc_drop.csv`에서 슬라임의 2101 드롭 줄을 지우고 반영해도 DB의 `NpcDrop`에는 `(1, 2101, 30)`이 그대로 있다. 슬라임은 계속 그 아이템을 떨어뜨린다. `Permille`의 최소가 1이라 CSV 쪽에서 "확률 0"으로 끌 수도 없다. **드롭을 없애는 방법이 현재 CSV 흐름 안에는 없다.**
- **NPC 배치 삭제**: `npc_spawn.csv`에서 101번 줄을 지워도 `NpcSpawn`의 `Enabled`는 1로 남는다. DB에서 수동으로 `Enabled=0`을 만들 수는 있다. 줄이 CSV에 없으니 반영이 건드리지 않기 때문이다. 그러나 **그 줄이 CSV에 남아 있으면 다음 반영이 `Enabled`를 1로 되돌린다.** 반영 코드가 `Enabled`를 항상 1로 쓰기 때문이다(23.3.7절 106행). 그러므로 NPC를 CSV 흐름만으로 끌 방법은 없고, 줄을 지운 뒤 **환경마다 수동 SQL**을 돌려야 한다. 이력이 남지 않는다.
- **스폰 좌표 변경**: 103번 NPC의 `SpawnX`를 1376에서 1440으로 바꾸고 반영하면 `NpcSpawn`은 새 값이 되지만 `NpcState`의 위치는 1376 그대로다(23.3.7절).
- **추가했던 행의 롤백**: 실습 1처럼 새 NPC 종류(8)·드롭·배치(117)를 추가해 반영한 뒤, CSV를 **원래대로 되돌려** 다시 반영해 보았다. 세 가지가 모두 DB에 **남았다.** NPC 117은 `Enabled=1`로 계속 나온다.

[`docs/usage.md#data-pipeline`](../../docs/usage.md#data-pipeline) 8절은 "롤백은 이전 CSV로 되돌려 다시 반영하는 것"이라고 적었다. 값을 **바꾼** 변경은 그것으로 되돌아간다. **행을 추가한** 변경은 되돌아가지 않는다. 이 문서-코드 불일치는 이 장에서 새로 찾은 것이다. 쓰지 않을 자료를 `Enabled=0`으로 두라는 같은 문서 4.1절의 안내도 `skill.csv`와 `quest.csv`에만 해당한다. 이 둘만 `Enabled` 칸이 있다.

이 한계 안에서 쓸 수 있는 실무 규칙은 이렇다. 상용에서 행을 지울 일이 생기면 한 가지 방법은 코드에 **삭제 목록을 명시**하는 것이다(`Enabled`가 없는 표를 위한 별도의 폐기 표를 두는 식이다). 이 저장소는 그렇게 하지 않았고, 그 선택의 근거(참조하는 캐릭터 자료가 깨진다)가 여전히 유효하므로 **지우지 않는 정책 자체는 옳다.** 다만 지우지 않을 거면 모든 표에 `Enabled`를 두어야 일관된다. 지금은 일부 표에만 있다.

### 23.5.4 적재 실패: 재시도하고 readiness로 드러낸다

> 이 절은 고치기 전 구조를 먼저 설명하고, 지금 구조를 뒤에 적는다. 처음 이 장을 쓸 때 이 자리는 "Fallback의 조용한 열화"였다.

DB는 정상이고 데이터도 정상인데 **읽는 순간에** 실패할 수도 있다. DBWorker가 아직 안 떴거나, 네트워크가 끊겼거나, 23.4절의 `Kind=300`처럼 값이 읽기를 깨뜨릴 때다. 고치기 전의 Field는 3번 실패하면 경고 한 줄을 남기고 **내장 기본값(Fallback)으로 재기동 전까지 다시 시도하지 않고** 돌았다. 캐릭터가 체력 100·공격 10·방어 0, 모든 NPC가 체력 30·보상 0·드롭 없음이 되는데도 틱은 20Hz로 돌고 접속도 되고 `/health/ready`는 200이었다. 서버가 멈추면 장애로 보이지만 표를 못 읽은 채 도는 서버는 **잘못된 게임**을 제공하면서 장애로 보이지 않는다. 경제에 영향을 주는 표(`NpcType`의 보상, `Item`의 가격)가 Fallback으로 도는 서버는 잘못된 보상이 나가면 롤백할 수 없으므로 내리는 편이 낫다. 이것이 고친 이유다.

지금의 동작은 이렇다.

```mermaid
stateDiagram-v2
  [*] --> 미적재: Field 기동 (readiness 503, 입장 거절)
  미적재 --> 적재중: 배경으로 LoadCatalogsAsync 시작
  적재중 --> 적재됨: 표 하나 성공 (field.catalog.loaded=1)
  적재중 --> 대기: 실패 (Error 로그, field.catalog.load.failed +1)
  대기 --> 적재중: 1초, 2초, 4초... 최대 30초 뒤 다시
  적재됨 --> 준비됨: 스킬·전투·NPC 배치 세 표를 모두 읽음
  준비됨 --> [*]: readiness 200, 입장 허용
```

| 못 읽은 표 | 로그 | 지표 | Field의 동작 |
| --- | --- | --- | --- |
| `Skill` | `Catalog load failed; retrying. Catalog=skill ...` | `field.catalog.load.failed{catalog="skill"}` | 계속 재시도. 그동안 readiness 503, 입장·전이 거절 |
| `ClassStat`·`LevelExp`·`NpcType`·`NpcDrop` | `Catalog=combat` | `{catalog="combat"}` | 같음 |
| `NpcSpawn` | `Catalog=npc spawn` | `{catalog="npc spawn"}` | 같음 |

핵심은 세 가지다. (1) **포기하지 않는다**: `LoadUntilSucceedsAsync`가 성공할 때까지 간격을 늘리며 다시 읽는다(`FieldRuntime.cs:994-1013`). DBWorker가 10초 뒤에 살아나도 Field가 스스로 준비된다. 원인이 데이터(`Kind=300` 같은 것)면 재시도는 계속 실패하고, 실패 횟수 지표와 오류 로그가 계속 쌓여 운영자가 알아챈다. (2) **readiness가 읽는다**: `FieldServer/Program.cs:44`의 `catalogs` 검사가 `FieldRuntime.CatalogsReady`를 본다. 로드밸런서나 배포 스크립트가 준비 안 된 Field를 걸러 낸다. (3) **손님을 받지 않는다**: `JoinAsync`(90행)와 `PrepareTransferAsync`(1084행)가 `CatalogsReady`가 아니면 `Full`로 거절한다. 기본 능력치로 만든 `PlayerState`는 표를 읽은 뒤에도 그 값을 들고 있기 때문에, 준비 전에는 들이지 않는 것이 안전하다. 읽기가 시작되기 전(루프를 돌리지 않는 단위 테스트)에는 이 검사를 하지 않는다.

남은 한계도 적는다. 이미 입장한 캐릭터가 있는 Field에서 표가 사라지는 일은 없다(표는 기동 때만 읽는다). 기동 후 표를 DB에서 바꾸면 여전히 **Field 재기동**이 필요하다(핫 리로드는 23.6절). `NpcTypeCatalog.For(id)`는 표에 없는 번호에 여전히 Fallback을 돌려준다. 이것은 "표를 못 읽었다"가 아니라 "표에 없는 번호를 가리키는 배치"이고, `--validate`가 `npc_spawn.csv`의 `NpcTypeId` 참조를 막는다.

### 23.5.5 맵이 서로 다를 때

23.3.9절에서 본 대로 맵 버전이 다르면 Field가 링크를 조용히 닫고 Gateway가 1초마다 경고를 낸다. 그 사이 Gateway는 그 채널의 **모든 플레이어**가 멈춘 것으로 보고(`FieldGameConnectionManager`의 `LinkStates` 주석: "링크가 끊긴 채널은 그 채널의 모든 플레이어가 멈춘 것이므로 0이 그대로 장애 신호다") 링크 상태 지표를 0으로 내린다. 그러니 **맵 불일치는 지표로는 보이는** 몇 안 되는 실패다. 다만 지표는 "링크가 끊겼다"만 말하고 "맵 버전 때문이다"는 말하지 않는다. 클라이언트의 빈 화면은 반대로 서버 어디에도 흔적이 없다.

---

## 23.6 핫 리로드가 없는 이유와 상용에서의 방식

이 저장소는 서버를 끄지 않고 데이터를 다시 읽는 기능(핫 리로드)을 **만들지 않았다.** [`docs/usage.md#data-pipeline`](../../docs/usage.md#data-pipeline) 5절의 이유는 두 가지다. 지금은 재기동이 초 단위이고, 핫 리로드는 "일부만 갱신된 상태"라는 **새 실패 모드**를 만든다. 이 장에서 읽은 코드를 보면 두 번째 이유가 구체적으로 보인다.

1. **카탈로그의 쌍이 원자적이지 않다.** `NpcTypeCatalog.Load`는 `_types`와 `_drops`를 **따로** 바꾼다(`NpcTypeCatalog.cs:24-26`). 그 사이에 읽는 스레드는 새 종류 표와 옛 드롭 표를 한꺼번에 본다. 다시 부를 수 있게 `volatile`로 만들긴 했지만(적재가 루프와 다른 스레드에서 돌기 때문이다) **쌍을 한 번에 바꾸는 장치**는 아니다.
2. **이미 만든 객체가 옛 값을 쥐고 있다.** `FieldNpc`는 만들어질 때 `NpcTypeData`를 받아 `Type`으로 들고 `Hp = type.MaxHp`로 시작한다(`FieldNpc.cs:11-24`). 카탈로그를 바꿔도 이미 필드에 서 있는 NPC는 옛 체력·옛 보상이다. `PlayerState`도 능력치를 한 번 계산해 두고(23.3.8절) 다시 계산하지 않는다.
3. **서버 사이에서도 섞인다.** 23.3.8절의 그림이 이미 보여 준다. DBWorker는 요청마다 읽고 Field는 한 번 읽는다. 핫 리로드를 한 서버에만 넣으면 섞인 구간이 오히려 **길어지고 불규칙해진다.**
4. **맵은 아예 한 덩어리다.** 맵 JSON은 `Lazy`로 한 번 읽고 해시로 프로세스 일관성을 강제한다. 맵을 핫 리로드하려면 해시를 어떻게 바꾸고 클라이언트에게 어떻게 알릴지부터 정해야 한다.

즉 "다시 읽는 함수를 하나 더 만든다"가 아니라 **"데이터 스냅샷"이라는 개념을 먼저 만들어야** 한다. 상용에서 흔한 방식은 이렇다.

- **데이터를 버전이 붙은 번들로 다룬다.** CSV들을 한 묶음으로 빌드해 **해시나 릴리스 번호**를 붙이고 모든 서버가 "나는 번들 N을 쓴다"를 안다. 이 저장소의 `MapDataVersion`이 그 개념의 맵 한정 버전이다.
- **스냅샷을 통째로, 한 번에 바꾼다.** 새 번들을 완전히 읽어 검증한 뒤 `volatile` 참조 하나를 교체한다. 쌍이 어긋나지 않는다. **새로 생기는 것**(새 세션, 새 스폰)부터 새 스냅샷을 쓰고, 이미 있는 객체는 옛 스냅샷을 끝까지 쥐는 쪽이 일반적이다. 바뀐 값을 소급 적용하면 오히려 보상이 이상해진다.
- **도구와 승인 절차가 있다.** 기획자가 스프레드시트나 전용 도구에서 고치면 서버가 검증하고 리뷰어가 승인하고 스테이징에서 검수한 뒤 운영에 낸다. 이 저장소는 git의 PR과 `--validate`가 그 자리를 대신한다. **전용 에디터는 의도적으로 두지 않았다**([`docs/usage.md#data-pipeline`](../../docs/usage.md#data-pipeline) 8절).
- **일부 서버에 먼저 낸다(카나리).** 번들 N+1을 한 월드나 한 채널에 먼저 내고 지표를 본 뒤 넓힌다. 이 저장소는 월드마다 Game DB가 따로이지만 **Master DB가 월드 사이에 공유**라 월드별 카나리가 안 된다. Master에 `world_id`별 번들을 두거나 Master를 월드마다 두어야 한다.
- **롤백은 이전 번들로 되돌리는 일이다.** 번들 단위이기 때문에 "추가한 행이 안 사라진다"(23.5.3절) 같은 문제가 없다. 번들에는 지울 행이 **빠진** 상태 그대로 저장되고 서버는 번들에 있는 것만 쓴다. 이 저장소에서는 이것이 없어서 롤백이 불완전하다.

이 저장소에 **없는** 것을 한곳에 적어 둔다. 모두 코드로 확인했다.

| 없는 것 | 영향 |
| --- | --- |
| 반영한 데이터의 **버전 기록**(어느 CSV 커밋이 지금 DB에 있는가) | 월드마다 데이터가 다를 수 있어도(23.5.2절) 볼 수 없다. Field 로그의 `Count=`가 유일한 흔적이다 |
| 삭제 전파, 모든 표의 `Enabled` | 행 삭제·롤백이 불완전(23.5.3절) |
| 월드 사이의 원자적 반영 | 부분 반영(23.5.2절) |
| 표별 값 범위 검증, 인코딩 검증 | 23.4절 |
| 카탈로그 적재 상태 지표, readiness | ~~조용한 열화(23.5.4절)~~ 이 저장소는 `field.catalog.loaded`·`field.catalog.load.failed` 지표와 `catalogs` readiness를 갖췄다. 자료 버전 기록은 아직 없다 |
| 서버가 읽은 데이터의 버전을 노출하는 곳 | 어느 서버가 옛 값인지 알 수 없다 |
| 서버 쪽 재적재, 클라이언트 쪽 `npc-visuals.json` 같은 **서버 밖 데이터와의 동기** 검증 | 23.4.2절 13번 |

이 목록은 "못 했다"를 감추지 않기 위한 것이다. 이 중 상당수는 상용 서비스를 열려면 먼저 해야 하는 일이다. [`docs/production-gap.md`](../../docs/production-gap.md)가 다루는 영역에는 데이터 파이프라인이 별도 항목으로 없다. 이 장이 그 빈칸을 채운 셈이다.

---

## 23.7 직접 해 보기

**원본 `data/`는 절대 고치지 않는다.** 모든 실습은 복사본에서 한다. 아래 명령은 PowerShell 기준이고 저장소 루트에서 실행한다. 도구가 빌드되어 있어야 한다(`dotnet build tools/DataPipeline`, `dotnet build tools/DatabaseSetup`).

실습 결과에는 두 가지 표시를 붙인다. **[실행]**은 이 장을 쓰면서 아래 명령을 그대로 돌려 얻은 출력이고, **[도출]**은 코드에서 읽은 기대값이다. [도출]은 실행으로 확인하지 못했다.

### 23.7.0 실습장 준비

```powershell
$lab = "$env:TEMP\ch23-lab"
Remove-Item $lab -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $lab | Out-Null
Copy-Item data "$lab\data" -Recurse
$env:MMORPG_MAP_DIR = "$lab\data\maps"
dotnet tools/DatabaseSetup/bin/Debug/net10.0/DatabaseSetup.dll --provider Sqlite --initialize-development --data-directory "$lab\sqlite"
$pipeline = "tools/DataPipeline/bin/Debug/net10.0/DataPipeline.dll"
function Reset-Lab { Remove-Item "$lab\data" -Recurse -Force; Copy-Item data "$lab\data" -Recurse }
function New-LabDb {
    Reset-Lab
    Remove-Item "$lab\sqlite" -Recurse -Force -ErrorAction SilentlyContinue
    dotnet tools/DatabaseSetup/bin/Debug/net10.0/DatabaseSetup.dll --provider Sqlite --initialize-development --data-directory "$lab\sqlite" | Select-Object -Last 1
}
dotnet $pipeline --validate --source "$lab\data"
```

- `MMORPG_MAP_DIR`은 검증이 **복사본의 맵**을 보게 한다. 이것이 왜 필요한지는 실습 6에서 직접 본다.
- `DatabaseSetup`은 마이그레이션으로 스키마를 올린 뒤 **원본** `data/`로 `$lab\sqlite`를 채운다. 원본은 읽기만 한다. 이 도구도 맵을 `MapCatalog`로 읽으므로 `MMORPG_MAP_DIR`이 **고친 맵을 가리키고 있으면 실패한다.** 그래서 아래 `New-LabDb`는 복사본을 되돌린 **뒤에** DB를 만든다.
- `Reset-Lab`은 복사본 `data/`를 원본 상태로 되돌리고, `New-LabDb`는 거기에 새 SQLite DB까지 만든다.

[실행] 마지막 줄의 출력은 다음과 같다.

```text
검증 통과: 아이템 194, NPC 종류 7, 스킬 10, 퀘스트 7, NPC 배치 32
```

> **인코딩 주의.** CSV는 UTF-8이어야 한다. `Add-Content`와 `Set-Content`는 Windows PowerShell 5.1에서 `-Encoding`을 안 주면 **시스템 ANSI(한국어 Windows에서는 CP949)**로 쓴다. 아래 명령은 모두 `-Encoding utf8`을 준다. 이 주의가 왜 필요한지는 실습 3에서 본다.

DB 내용을 볼 때는 `sqlite3` 명령행 도구나 DB Browser for SQLite를 쓴다. 이 장의 확인에는 파이썬의 `sqlite3` 모듈을 썼고, 질의는 모두 `SELECT`다.

### 23.7.1 실습 1: 행을 추가하는 정상 경로

새 몬스터 "서리 늑대"(NPC 종류 8)를 추가한다. 종류 한 줄, 드롭 한 줄, 배치 두 줄(월드 1과 2)이다. 3번 맵에서 체력 120, 3002번 아이템(들개 가죽)을 70% 떨어뜨린다.

```powershell
Reset-Lab
Add-Content "$lab\data\master\npc_type.csv" "8,서리 늑대,120,24,5,80,15,10000,900" -Encoding utf8
Add-Content "$lab\data\master\npc_drop.csv" "8,3002,700" -Encoding utf8
Add-Content "$lab\data\game\npc_spawn.csv" "1,117,3,8,1088,704,1280,704,70","2,217,3,8,1088,704,1280,704,70" -Encoding utf8
dotnet $pipeline --validate --source "$lab\data"
dotnet $pipeline --import --provider Sqlite --data-directory "$lab\sqlite" --source "$lab\data"
```

[실행] 출력이다.

```text
검증 통과: 아이템 194, NPC 종류 8, 스킬 10, 퀘스트 7, NPC 배치 34
검증 통과: 아이템 194, NPC 종류 8, 스킬 10, 퀘스트 7, NPC 배치 34
Master 반영: 421행
World 1 반영: 17행
World 2 반영: 17행
```

NPC 종류가 7에서 8로, 배치가 32에서 34로 늘었다(검증 줄이 두 번인 것은 `--validate`와 `--import`가 각각 한 번씩 검증하기 때문이다). Master는 419행에서 421행으로, 월드는 16행에서 17행으로 늘었다. DB를 조회하면 새 행이 있다.

```text
NpcType      (8, '서리 늑대', 120, 24, 5, 80, 15, 10000, 900)
NpcDrop      (8, 3002, 700)
NpcSpawn     (117, 3, 8, 1088.0, 704.0, 1)       -- 월드 1 DB. 마지막 1이 Enabled
NpcSpawn     (217,)                              -- 월드 2 DB
```

이 단계까지가 "서버를 재배포하지 않고" 할 수 있는 일이다. 이제 **서버가 이 행을 읽으려면** 어떻게 해야 하는지 코드로 따라가 보자. 서버를 띄워 확인하지는 않았다. [도출]

1. Field는 기동 때 `LoadCatalogsAsync`로 `NpcType`·`NpcDrop`을 읽는다(23.3.8절). **재기동하지 않으면 Field는 종류 8을 모른다.**
2. 그러나 배치(`NpcSpawn`)도 같은 시점에 읽으므로 재기동 전에는 NPC 117도 나오지 않는다. 그러므로 "종류만 아는데 배치를 모르는" 어긋남은 없다.
3. 재기동 뒤 Field가 NPC 117을 만들 때 `_npcTypes.For(8)`이 표의 행을 돌려주어 체력 120이 된다.
4. 클라이언트는 `npc-visuals.json`에 `"8"`이 없으므로 이 NPC를 회색 대체 그림과 "알 수 없는 NPC 8"로 그린다(23.4.2절 13번). **서버 데이터만으로는 새 몬스터가 완성되지 않는다.**
5. 단위 테스트에 영향이 있을 수 있다. `EquipmentAbundanceTests`는 **아이템** 개수를 고정하므로 이 실습(아이템 변경 없음)은 영향이 없다. 아이템 줄을 하나 더하면 이 테스트가 실패한다. [도출]

### 23.7.2 실습 2: 검증이 잡아 주는 실수

일부러 틀리고, 줄 번호와 함께 잡히는지 본다. 각 실험 앞에서 `Reset-Lab`으로 되돌린다.

```powershell
# (a) 없는 아이템과 없는 NPC 종류를 가리키는 드롭
Reset-Lab
Add-Content "$lab\data\master\npc_drop.csv" "8,9999,50" -Encoding utf8
dotnet $pipeline --validate --source "$lab\data"
```

[실행]

```text
npc_drop.csv:141  없는 NpcTypeId 다: 8
npc_drop.csv:141  없는 ItemCode 다: 9999
검증 실패: 오류 2건.
```

(드롭 표는 헤더와 데이터 139줄로 140줄이고 새 줄이 141번째다. NPC 종류 8을 이번에는 추가하지 않았으므로 그것도 함께 잡힌다.)

```powershell
# (b) 물 위에 놓은 NPC. 마을 맵의 (3552, 1312)는 물 타일이다
Reset-Lab
Add-Content "$lab\data\game\npc_spawn.csv" "1,150,1,1,3552,1312,3552,1312,64" -Encoding utf8
dotnet $pipeline --validate --source "$lab\data"
```

[실행]

```text
npc_spawn.csv:34  Spawn 좌표가 걸을 수 없는 칸이다: (3552, 1312)
npc_spawn.csv:34  Patrol 좌표가 걸을 수 없는 칸이다: (3552, 1312)
검증 실패: 오류 2건.
```

```powershell
# (c) 숫자 칸에 글자
Reset-Lab
Add-Content "$lab\data\master\npc_type.csv" "9,나쁜 몬스터,많이,5,0,10,1,5000,1000" -Encoding utf8
dotnet $pipeline --validate --source "$lab\data"
```

[실행]

```text
npc_type.csv:9  MaxHp 은 정수여야 한다: '많이'
npc_type.csv:0  몬스터 능력치·보상·재생성 시간이 잘못되었다: 9
검증 실패: 오류 2건.
```

오류 한 건짜리 실수가 두 건이 되었다. 정수로 못 읽은 값이 0이 되어 `MaxHp > 0` 검사에 또 걸린 것이다. 두 번째 오류의 줄 번호는 **0**이다(23.3.5절).

```powershell
# (d) 헤더 오타
Reset-Lab
(Get-Content "$lab\data\master\npc_type.csv" -Encoding utf8) -replace '^NpcTypeId,Name,MaxHp', 'NpcTypeId,Name,MaxHP2' | Set-Content "$lab\data\master\npc_type.csv" -Encoding utf8
dotnet $pipeline --validate --source "$lab\data"
```

[실행] 오류는 모두 **열다섯 건**이다. 처음 세 줄과 마지막 줄만 옮긴다.

```text
npc_type.csv:1  필요한 칸이 없다: MaxHp
npc_type.csv:2  MaxHp 은 정수여야 한다: ''
npc_type.csv:3  MaxHp 은 정수여야 한다: ''
...
검증 실패: 오류 15건.
```

첫 줄이 원인이고 나머지 열네 건(데이터 일곱 줄마다 두 건)은 그 결과다. 맨 위 오류를 고치면 모두 사라진다. 이름 비교가 대소문자를 구분하지 않는 점도 직접 확인해 보자. `MaxHP`로 바꾸면 오류가 나지 않는다.

```powershell
# (e) 이름에 쉼표
Reset-Lab
Add-Content "$lab\data\master\npc_type.csv" '8,"서리, 늑대",120,24,5,80,15,10000,900' -Encoding utf8
dotnet $pipeline --validate --source "$lab\data"
```

[실행]

```text
npc_type.csv:9  칸 수가 헤더와 다르다. 헤더 9칸, 이 줄 10칸.
검증 실패: 오류 1건.
```

따옴표로 감싸도 소용없다. 이 파서는 따옴표를 모른다. 그러나 틀린 줄이 **큰 소리로** 실패하는 점은 좋은 성질이다.

그리고 **검증이 실패하면 DB는 한 줄도 바뀌지 않는다.** 올바른 변경(슬라임 체력 30→31)과 틀린 줄(없는 아이템을 가리키는 드롭)을 함께 두고 `--import`를 줘 보자.

```powershell
New-LabDb
(Get-Content "$lab\data\master\npc_type.csv" -Encoding utf8) -replace '^1,슬라임,30,', '1,슬라임,31,' | Set-Content "$lab\data\master\npc_type.csv" -Encoding utf8
Add-Content "$lab\data\master\npc_drop.csv" "7,9999,50" -Encoding utf8
dotnet $pipeline --import --provider Sqlite --data-directory "$lab\sqlite" --source "$lab\data"
"exit=$LASTEXITCODE"
```

[실행]

```text
npc_drop.csv:141  없는 ItemCode 다: 9999
검증 실패: 오류 1건.
exit=1
```

DB를 조회하면 슬라임 체력은 `(1, 30)` 그대로고 `NpcDrop`은 139줄 그대로다. **올바른 변경도 같이 반영되지 않았다.** 한 줄이라도 틀리면 전부 안 간다. 절반만 반영된 자료가 검증 실패보다 나쁘다는 철학이다.

### 23.7.3 실습 3: 검증을 통과하는 나쁜 데이터

> **[고침 뒤 참고]** 이 실습의 일부 항목(`ClassCode=300`, 같은 키 두 줄, CP949 이름, 물 위의 Spawn)은 이제 `--validate`가 거절하거나 맵을 읽는 순간 예외가 난다. 아래 표와 출력은 고치기 전에 기록한 결과다. 지금 실행하면 "검증 통과" 대신 줄 번호가 붙은 오류와 종료 코드 1이 나온다. 같은 확인을 `tests/UnitTests/DataPipelineValidationTests.cs`가 자동으로 한다.

이번에는 **통과하는** 나쁜 데이터다. 먼저 새 DB로 시작한다(앞 실습의 흔적이 남지 않게).

```powershell
New-LabDb
```

**(a) 같은 키가 두 줄.**

```powershell
Reset-Lab
Add-Content "$lab\data\master\npc_drop.csv" "1,3001,10" -Encoding utf8
dotnet $pipeline --import --provider Sqlite --data-directory "$lab\sqlite" --source "$lab\data"
```

[실행] `검증 통과`에 이어 `Master 반영: 420행`이 나오고, 조회하면 이렇다.

```text
NpcDrop  (1, 3001, 10)         -- 원본의 첫 줄은 (1, 3001, 600)이었다
```

슬라임이 3001번 아이템을 떨어뜨릴 확률이 60%에서 1%로 바뀌었는데 검증은 아무 말이 없었다.

**(b) 범위 밖의 `Kind`.** 이 실습은 스킬 표 검증이 `SkillId` 중복뿐일 때 쓴 것이다. 현재 검증기는 아래 줄을 오류 1건(종료 코드 1)으로 거절하므로 `--import`는 시작되지 않는다. 아래 [실행] 결과는 **고치기 전의 것**이다. 지금 같은 상황을 만들려면 검증이 없던 시절 반영된 DB나 `Skill` 표에 직접 `INSERT`한 행이 필요하다. 읽는 쪽의 `Convert.ToByte`가 값을 처음 의심하는 구조는 그대로다.

```powershell
Reset-Lab
Add-Content "$lab\data\master\skill.csv" "1004,범위 밖 종류,0,300,0,25,110,3000,0,0,0,1,1" -Encoding utf8
dotnet $pipeline --import --provider Sqlite --data-directory "$lab\sqlite" --source "$lab\data"
```

[실행] 검증도 반영도 통과하고(`스킬 11`, `Master 반영: 420행`) DB에는 `(1004, 300)`이 들어간다. **여기서 서버가 스킬을 못 읽는다.** 이 부분은 서버를 띄우지 않고 DBWorker의 `SkillRepository`를 SQLite DB에 대고 직접 불러 확인했다. 저장소에 없는 임시 확인용 코드의 핵심은 다음과 같다(단순화한 예. `DBWorkerServer.dll` 등을 참조하는 콘솔 프로젝트에서 연결 설정을 만들고 부른다).

```csharp
var repository = new SkillRepository(factory, new SqliteDatabaseDialect(), logger);
var result = await repository.ListAsync(default);
Console.WriteLine($"Result={result.Result} Skills={(result.Data is null ? "null" : result.Data.Skills.Count.ToString())}");
```

[실행]

```text
SkillRepository.ListAsync Result=7 Skills=null
```

그리고 이 DB는 **고쳐지지 않은 채 남는다.** 앞서 (a)를 하던 `Reset-Lab` 뒤에 (b)의 줄이 없는 CSV로 다시 반영해도 `Skill`에는 `1004` 행이 그대로 있기 때문이다(23.5.3절). 수습하려면 그 줄을 `Enabled=0`으로 바꿔 다시 반영해야 한다.

```powershell
Reset-Lab
Add-Content "$lab\data\master\skill.csv" "1004,범위 밖 종류,0,300,0,25,110,3000,0,0,0,1,0" -Encoding utf8
dotnet $pipeline --import --provider Sqlite --data-directory "$lab\sqlite" --source "$lab\data"
```

[실행] 같은 프로그램이 이제 `Result=0 Skills=10`을 출력한다. `SkillRepository`의 쿼리가 `WHERE Enabled=1`로 걸러 내기 때문이다.

**(c) 한국어 엑셀의 CSV.** 한국어 Windows에서 엑셀이 "CSV (쉼표로 분리)"로 저장하는 인코딩은 CP949다. PowerShell로 같은 상황을 만든다.

```powershell
Reset-Lab
(Get-Content "$lab\data\master\npc_type.csv" -Encoding utf8) | Set-Content "$lab\data\master\npc_type.csv" -Encoding Default
dotnet $pipeline --validate --source "$lab\data"
```

[실행] `검증 통과`다. 이 상태로 반영하면 몬스터 이름이 깨진 글자로 들어간다(`NpcType`의 1번 이름이 `������`). 반영까지 직접 실행해 DB에서 확인했다(이 확인은 파이썬으로 CP949 파일을 만들어 같은 방식으로 했다). `-Encoding Default`가 CP949가 아닌 환경(영문 Windows 등)에서는 결과가 다를 수 있다.

### 23.7.4 실습 4: 삭제가 DB에 닿지 않는다

> **[고침 뒤 참고]** 이 실습은 고치기 전의 결과다. 지금은 `npc_drop.csv`에서 지운 줄이 DB에서도 지워지고, `npc_spawn.csv`에서 지운 배치는 `Enabled=0`이 된다. `NpcType`·`Item`처럼 다른 자료가 참조하는 표의 삭제는 그대로 전파되지 않는다.

새 DB에 원본을 반영한 뒤, CSV에서 줄을 지우고 값을 바꿔 다시 반영한다.

```powershell
New-LabDb
(Get-Content "$lab\data\master\npc_drop.csv" -Encoding utf8) | Where-Object { $_ -ne '1,2101,30' } | Set-Content "$lab\data\master\npc_drop.csv" -Encoding utf8
(Get-Content "$lab\data\game\npc_spawn.csv" -Encoding utf8) | Where-Object { $_ -ne '1,101,1,1,320,640,384,640,64' } | Set-Content "$lab\data\game\npc_spawn.csv" -Encoding utf8
(Get-Content "$lab\data\game\npc_spawn.csv" -Encoding utf8) -replace '^1,103,1,1,1376,1952,1376,2336,64$', '1,103,1,1,1440,1952,1440,2336,64' | Set-Content "$lab\data\game\npc_spawn.csv" -Encoding utf8
dotnet $pipeline --import --provider Sqlite --data-directory "$lab\sqlite" --source "$lab\data"
```

[실행]

```text
검증 통과: 아이템 194, NPC 종류 7, 스킬 10, 퀘스트 7, NPC 배치 31
Master 반영: 418행
World 1 반영: 15행
World 2 반영: 16행
```

CSV는 줄이 하나씩 줄었는데(드롭 139→138, 배치 32→31) DB를 조회하면 다음과 같다.

```text
NpcDrop    (1, 2101, 30)                    -- 지운 드롭이 그대로 있다
NpcSpawn   (101, 320.0, 640.0, 1)           -- 지운 배치가 Enabled=1로 그대로 있다
NpcSpawn   (103, 1440.0, 1952.0, 1)         -- 새 좌표
NpcState   (103, 1376.0, 1952.0)            -- 현재 위치는 옛 좌표 그대로
```

세 가지가 한꺼번에 보인다. 지운 드롭도, 지운 NPC도 DB에 남고, 스폰 좌표를 바꿔도 `NpcState`는 옛 위치다. 같은 명령을 한 번 더 돌리면 **같은 숫자**(`418행`, `15행`, `16행`)가 나온다(멱등).

한 걸음 더. 101번 NPC를 DB에서 `Enabled=0`으로 직접 바꾸면 이 NPC는 꺼진다. 101번 줄이 CSV에 **없으니** 반영이 건드리지 않기 때문이다. 그런데 **그 줄이 CSV에 남아 있으면** 반영이 `Enabled`를 도로 1로 쓴다. 반영 코드가 `("Enabled", 1)`을 UPDATE 목록에 넣기 때문이다(23.3.7절). 위 상태에서 101번 줄을 CSV에 다시 넣고 반영해 보자.

```powershell
python -c "import sqlite3; c=sqlite3.connect(r'$lab\sqlite\game-world-1.db'); c.execute('UPDATE NpcSpawn SET Enabled=0 WHERE NpcId=101'); c.commit()"
Add-Content "$lab\data\game\npc_spawn.csv" "1,101,1,1,320,640,384,640,64" -Encoding utf8
dotnet $pipeline --import --provider Sqlite --data-directory "$lab\sqlite" --source "$lab\data"
```

[실행] 반영 전에 `(101, 0)`이던 `Enabled`가 반영 뒤 `(101, 1)`이 된다. 그리고 실습 1에서 추가한 NPC 종류·드롭·배치를 CSV에서 되돌린 뒤 반영해도 세 행이 모두 DB에 남는다(이 확인은 같은 방식의 별도 복사본에서 했다).

### 23.7.5 실습 5: 부분 반영

월드 2의 Game DB를 일부러 망가뜨리고, 그 상태에서 반영한다.

```powershell
New-LabDb
(Get-Content "$lab\data\master\npc_type.csv" -Encoding utf8) -replace '^1,슬라임,30,', '1,슬라임,31,' | Set-Content "$lab\data\master\npc_type.csv" -Encoding utf8
(Get-Content "$lab\data\game\npc_spawn.csv" -Encoding utf8) -replace '^2,203,1,1,1376,1952,1376,2336,64$', '2,203,1,1,1440,1952,1440,2336,64' | Set-Content "$lab\data\game\npc_spawn.csv" -Encoding utf8
python -c "import sqlite3; c=sqlite3.connect(r'$lab\sqlite\game-world-2.db'); c.execute('ALTER TABLE NpcSpawn RENAME TO NpcSpawnBroken'); c.commit()"
dotnet $pipeline --import --provider Sqlite --data-directory "$lab\sqlite" --source "$lab\data"
"exit=$LASTEXITCODE"
```

[실행]

```text
검증 통과: 아이템 194, NPC 종류 7, 스킬 10, 퀘스트 7, NPC 배치 32
Master 반영: 419행
World 1 반영: 16행
SQLite Error 1: 'no such table: NpcSpawn'.
exit=1
```

조회하면 `NpcType`의 슬라임 체력은 **31**(이미 새 값)이다. 월드 2의 NPC 203 좌표는 옛 값이다. 이제 표를 되돌리고 같은 명령을 다시 실행한다.

```powershell
python -c "import sqlite3; c=sqlite3.connect(r'$lab\sqlite\game-world-2.db'); c.execute('ALTER TABLE NpcSpawnBroken RENAME TO NpcSpawn'); c.commit()"
dotnet $pipeline --import --provider Sqlite --data-directory "$lab\sqlite" --source "$lab\data"
```

[실행] 이번에는 `World 2 반영: 16행`까지 나오고 월드 2의 NPC 203 좌표가 1440으로 바뀐다. 상태가 수렴했다.

### 23.7.6 실습 6: 맵 데이터 버전과 통행 격자

**(a) `--source`는 맵을 바꾸지 않는다.** 마을 맵의 한 칸을 물로 바꾼다. 101번 NPC의 시작 칸이다.

```powershell
Reset-Lab
$map = "$lab\data\maps\1-village.json"
$lines = Get-Content $map -Encoding utf8
$lines[17] = $lines[17].Substring(0,10) + 'W' + $lines[17].Substring(11)
Set-Content $map $lines -Encoding utf8

# (i) 복사본의 맵으로 검증한다 ($env:MMORPG_MAP_DIR이 복사본을 가리킨다)
dotnet $pipeline --validate --source "$lab\data"

# (ii) 환경 변수를 지우고 --source만 복사본을 가리키게 한다
$env:MMORPG_MAP_DIR = $null
dotnet $pipeline --validate --source "$lab\data"
```

[실행] (i)은 실패하고 (ii)는 통과한다.

```text
npc_spawn.csv:2  Spawn 좌표가 걸을 수 없는 칸이다: (320, 640)
npc_spawn.csv:11  Spawn 좌표가 걸을 수 없는 칸이다: (320, 640)
검증 실패: 오류 2건.
---
검증 통과: 아이템 194, NPC 종류 7, 스킬 10, 퀘스트 7, NPC 배치 32
```

(ii)에서 `--source`가 복사본의 CSV만 바꿨고 **맵은 실행 파일 옆의 원본 `data/maps`를 그대로 읽었다.** `MapCatalog`가 `MMORPG_MAP_DIR`이 없으면 실행 파일 위치에서 올라가며 `data/maps`를 찾기 때문이다(`SharedWorld/MapCatalog.cs:75-97`). 이것은 `--source`의 설명([`docs/usage.md#data-pipeline`](../../docs/usage.md#data-pipeline) 4절 "다른 디렉터리를 읽을 수 있다")에 없는 제약이고, 실험 중에 **검증이 틀린 맵 기준으로 통과**하는 함정이 된다. 이 장의 모든 실습이 `MMORPG_MAP_DIR`을 먼저 설정하는 이유다.

**(b) 버전 해시.** 맵 버전은 서버를 띄우지 않고도 같은 식으로 계산해 볼 수 있다. 저장소에 없는 확인용 스크립트다.

```python
import glob, os, sys
version = 2166136261
for path in sorted(glob.glob(os.path.join(sys.argv[1], '*.json')), key=os.path.basename):
    for ch in open(path, encoding='utf-8-sig').read():
        if not ch.isspace():
            version = ((version ^ ord(ch)) * 16777619) & 0xFFFFFFFF
print(version & 0x7FFFFFFF)
```

`MapCatalog.Load`(23.3.9절)와 같은 식이다. 원본 맵에서 **`1621997556`**이 나오고, 위에서 한 칸을 W로 바꾼 복사본에서 **`401758745`**가 나온다. 두 값 모두 `MapCatalog.MapDataVersion`을 직접 찍어 본 값과 같았다(`MMORPG_MAP_DIR`을 각각 원본과 복사본으로 두고 확인했다). 들여쓰기만 바꾸면 값은 그대로다(파이썬 이식으로 확인).

**(c) 통행 격자.** 23.3.6절 그림의 ③은 `MapCatalog.TryGet(1, out var map)`로 맵을 얻어 칸마다 `map.IsTileWalkable(x, y)`를 부른 값이다. 저장소에 없는 확인용 코드이고 `MMORPG_MAP_DIR`을 원본으로 두고 돌렸다.

```csharp
MapCatalog.TryGet(1, out var map);
for (var y = 11; y <= 18; y++)
{
    var line = "";
    for (var x = 50; x <= 61; x++) line += map.IsTileWalkable(x, y) ? "." : "#";
    Console.WriteLine($"{y} {line}");
}
```

[실행]

```text
11 ##..###.....
12 ....####....
13 ............
14 ............
15 ....###..##.
16 ....###.....
17 .#..###.....
18 .#..###..#.#
```

13·14행은 다리라 강 위인데도 모두 걸을 수 있고, 강(`W`)이 있는 54~56열은 막혔다. 글자가 풀이나 모래인데도 막힌 칸(11행 50·51열 등)이 오브젝트가 막은 곳이다.

실습이 끝나면 `$env:MMORPG_MAP_DIR = $null`로 환경 변수를 지우고 `$lab` 폴더를 지운다. 원본 `data/`는 그대로여야 한다. `git status`에 `data/`가 나오면 안 된다.

---

## 23.8 정리와 다음 장 연결

이 장에서 확인한 것은 이렇다.

- **원본은 파일이다.** `data/`의 CSV와 맵 JSON이 유일한 원본이고 DB는 사본이다. 스키마의 원본은 `database/migrations/`다.
- **파이프라인은 네 칸이다.** 검증(참조·범위·맵 대조, 오류는 모아서 보고) → 반영(UPSERT, 지우지 않음, 검증 실패면 쓰지 않음) → 재기동(Field는 한 번 읽고 DBWorker는 요청마다 읽는다) → 확인.
- **검증은 DB가 못 지키는 약속을 지킨다.** 다른 DB를 가리키는 `NpcSpawn.NpcTypeId`, 외래 키가 없는 퀘스트의 참조, 맵 사이의 포털. 그러나 **값의 의미**(능력치 범위, 순찰 경로. 스킬 종류와 버프 값은 이제 본다)와 **인코딩**과 **서버가 읽는 형식**(`byte`)까지는 보지 않는다.
- **실패는 드러나야 한다.** 표를 못 읽은 Field는 이제 재시도하며 readiness가 503이다(고치기 전에는 Fallback으로 조용히 돌았다). 맵이 다른 클라이언트는 빈 화면을 본다. 맵 불일치는 서버에 흔적이 없거나 로그 한 줄이다.
- **롤백은 값을 되돌릴 뿐 행을 지우지 않는다.** 행 삭제가 DB에 닿지 않고, NPC 배치는 CSV에 줄이 남아 있는 한 `Enabled`가 항상 1로 되돌아온다.
- **핫 리로드가 없는 이유**는 스냅샷이라는 개념이 먼저 필요하기 때문이다. 상용은 버전이 붙은 번들과 원자적 교체, 카나리, 번들 단위 롤백으로 푼다.

이 장에서 새로 찾은 문서와 코드의 어긋남은 다음과 같다(코드가 맞다고 보고 책은 코드를 기준으로 썼다).

| 문서 | 어긋남 |
| --- | --- |
| [`docs/usage.md#data-pipeline`](../../docs/usage.md#data-pipeline) 3절 예시 출력 | `아이템 31, NPC 종류 3, 스킬 10, 퀘스트 3, NPC 배치 18`. 7절과 실제는 `194, 7, 10, 7, 32`다 |
| 같은 문서 2.3절 글자 표 | 열 개만 적었다. 코드는 열네 개다(`V`·`A`·`N`·`M` 누락). 14장의 지적과 같다 |
| 같은 문서 4절 `--source` | 맵은 `--source`를 따르지 않고 `MMORPG_MAP_DIR`을 따른다는 설명이 없다 |
| 같은 문서 4.1절 "쓰지 않을 자료는 `Enabled`를 0으로" | `Enabled` 칸이 있는 표는 `skill`·`quest`뿐이다. NPC 배치는 반영이 항상 1로 쓴다 |
| 같은 문서 5절 "대부분 기동 시 한 번 읽는다" | Field에는 맞고 DBWorker는 요청마다 읽는다 |
| 같은 문서 8절 "롤백은 이전 CSV로 되돌려 다시 반영" | 추가한 행은 되돌아가지 않는다 |
| 같은 문서 3.2절 "절반만 반영된 자료가 검증 실패보다 나쁘다" | ~~`--import`는 Master·월드마다 별도 트랜잭션이라 중간에 실패하면 절반만 반영된다~~ **고침**: `ImportAllAsync`가 모두 쓴 뒤 마지막에 커밋한다(커밋 단계 실패만 틈으로 남는다) |
| `StatCatalog.Fallback` 주석 | ~~"readiness로 드러낸다"고 적었으나 readiness는 카탈로그를 안 본다~~ **고침**: `catalogs` readiness 검사가 생겨 주석이 맞다 |

그리고 코드에서 찾은 약점을 우선순위 순으로 다시 적는다.

1. ~~**한 줄의 범위 밖 값이 표 하나를 통째로 못 읽게 한다.**~~ **검증 단계에서 고침.** `ClassCode`·`Kind`가 `byte`로 읽히는 표를 `Validate`가 먼저 막는다. 검증을 거치지 않고 DB에 직접 들어간 값에는 `CHECK` 제약이 아직 없다.
2. ~~**Fallback이 영구적이고 드러나지 않는다.**~~ **고침.** 성공할 때까지 재시도하고, `field.catalog.*` 지표와 `catalogs` readiness, 입장 거절로 드러낸다. 기동 거부 대신 "준비 안 됨"으로 둔 이유는 DBWorker가 늦게 뜨는 정상 배포 순서를 깨지 않기 위해서다.
3. ~~**삭제가 전파되지 않는다.**~~ **일부 고침.** 드롭은 지우고 NPC 배치는 끈다. `Enabled`가 없고 다른 자료가 참조하는 표(`Item`·`NpcType`·`ClassStat` 등)의 행은 여전히 끌 방법이 없다.
4. ~~**월드 반영이 원자적이지 않고, 실패한 월드가 오류에 안 나온다.**~~ **고침**(23.5.2절). 데이터 버전 기록은 아직 없어 월드별로 무엇이 반영됐는지 볼 수는 없다.
5. ~~**`class_stat`·`npc_drop`의 키 중복을 안 본다.**~~ **고침.**
6. ~~**인코딩을 안 본다.**~~ **고침.** UTF-8이 아니면 거절한다.
7. **`--source`가 맵을 따르지 않는다.** 검증이 틀린 맵으로 통과할 수 있다.
8. ~~**오류 메시지의 질.**~~ **고침.** 헤더 오타는 한 건, 줄 번호가 없는 오류에는 가짜 `:0`을 찍지 않고, 맵의 줄 길이 오류는 몇 번째 줄인지 말한다. 맵 버전 불일치는 Field 쪽에 로그가 없다(그대로).
9. **단위 테스트가 데이터 개수를 못 박아** 기획자의 아이템 추가가 테스트 수정을 부른다. 같은 규칙은 `--validate`로 옮기는 편이 맞다.
10. **`NpcState` 때문에 스폰 좌표 변경이 두 서버에서 다르게 보일 수 있다**(코드에서 읽었고 실행하지 않았다).

이 장은 5부의 마지막이다. 5부는 전투(19장), 스킬(20장), 아이템·상점(21장), 퀘스트·거래·파티·채팅(22장)이 모두 "코드가 규칙을 실행하고 값은 데이터가 갖는다"는 같은 모양이라는 것을 보였고, 이 장이 그 데이터가 어떻게 만들어지고 서버에 닿는지를 보였다. 기획자가 고친 숫자는 이제 서버의 한 필드까지 따라갈 수 있다.

6부는 방향을 바꾼다. 이 장에서 "기동 때 한 번 읽어 `volatile` 필드에 올려 둔다", "읽는 스레드가 새 사전과 옛 사전 중 하나를 본다", "DBWorker는 요청마다 읽는다" 같은 말이 **스레드의 눈으로 보면** 무슨 뜻인지 설명 없이 지나갔다. [24장 스레드 모델 한눈에 보기](../part6-concurrency/ch24-thread-model.md)는 서버마다 스레드가 몇 개 어디서 도는지, 상태를 한 스레드가 소유하는 이유, 스레드 사이에서 값을 넘기는 방법을 코드로 확인한다.


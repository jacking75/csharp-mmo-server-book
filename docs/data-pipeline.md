# 기획 데이터 파이프라인 — 작성 → 검증 → 반영

기획자가 **프로그래머의 재배포 없이** 밸런스를 바꾸는 구조다. 상용 게임 개발 속도의 핵심이 이것이고,
이 저장소에서 가장 늦게 갖춰진 것도 이것이다.

```
data/**/*.csv, data/maps/*.json   →   DataPipeline --validate   →   --import   →   서버 재기동
      (기획자가 고친다)                 (참조·범위 검사)            (DB 반영)      (읽는다)
```

---

## 1. 무엇이 자료가 되었나

이 태스크 전까지 게임의 원본은 세 군데에 흩어져 있었다.

| 자료 | 이전 | 지금 |
| --- | --- | --- |
| 맵 지형·오브젝트·포탈 | `SharedWorld/VillageMap.cs`의 칠하기 코드 | `data/maps/<id>-<이름>.json` |
| 아이템·NPC·스킬·퀘스트 | 일부는 상수, 일부는 `database/fixtures/*.sql` | `data/master/*.csv` |
| NPC 배치 | 고정 SQL | `data/game/npc_spawn.csv` |

`database/schema/`와 `database/fixtures/`는 **삭제했다.** 스키마의 원본은 `database/migrations/`,
자료의 원본은 `data/`다. 같은 것을 말하는 파일이 두 벌 있으면 반드시 한쪽이 뒤처진다.

---

## 2. 파일 형식

### 2.1 마스터 자료 (`data/master/*.csv`)

전 월드가 공유하는 자료다. 첫 줄이 헤더이고 칸 이름이 DB 컬럼 이름과 같다.

| 파일 | 헤더 | 비고 |
| --- | --- | --- |
| `world.csv` | `WorldId,WorldName,GatewayIp,GatewayPort` | 월드 목록. **여기 있는 월드 수만큼 Game DB에 반영한다** |
| `item.csv` | `Code,Type,Name,Hp,Mp,LimitLevel,Attack,Defence,ImageNumber,Rarity,MaxStack,Tradable,Price` | 명시적 골드 가격 — 4.4절 |
| `item_type.csv` | `Code,Type,Name` | |
| `npc_type.csv` | `NpcTypeId,Name,MaxHp,Attack,Defence,ExpReward,GoldReward,RespawnMs,AttackCooldownMs` | |
| `npc_drop.csv` | `NpcTypeId,ItemCode,Permille` | 확률은 천분율 |
| `skill.csv` | `SkillId,Name,ClassCode,Kind,Target,Power,RangePixels,CooldownMs,DurationMs,BuffKind,BuffValue,RequiredLevel,Enabled` | |
| `quest.csv` | `QuestId,Name,Kind,TargetId,TargetCount,RequiredLevel,RewardExp,RewardGold,RewardItemCode,Enabled` | |
| `class_stat.csv` | `ClassCode,Level,MaxHp,Attack,Defence,MoveSpeed,AttackRange,AttackCooldownMs` | |
| `level_exp.csv` | `Level,NeedExp` | |
| `character_info.csv` | `Code,Exp,Level,Hp,Mp,LocationX,LocationY,Gold` | 신규 캐릭터 기본값. **정확히 한 줄** |
| `level.csv` | `Code,Level,Attack,Defence,Hp,Mp,NeedExp` | 레거시 표. **정확히 한 줄** |
| `basic_look.csv` | `Code,Type,Name` | |

### 2.2 월드 자료 (`data/game/npc_spawn.csv`)

```
WorldId,NpcId,MapId,NpcTypeId,SpawnX,SpawnY,PatrolX,PatrolY,MoveSpeed
```

`WorldId`로 어느 Game DB에 들어갈지 갈린다. 좌표는 픽셀이다.

### 2.3 맵 (`data/maps/<id>-<이름>.json`)

```json
{
  "mapId": 1,
  "name": "Village",
  "tileSize": 64,
  "spawnX": 1312,
  "spawnY": 896,
  "tiles": ["CCCC...", "CCGG...", ...],
  "objects": [ { "type": "...", "x": 0, "y": 0 } ],
  "portals": [ { "x": 0, "y": 0, "width": 0, "height": 0, "targetMapId": 2, ... } ]
}
```

`tiles`는 **글자 하나가 칸 하나**인 ASCII 격자다. 모든 줄의 길이가 같아야 한다.

| 글자 | 지형 | 걸을 수 있나 |
| --- | --- | --- |
| `G` 풀 · `D` 흙 · `R` 길 · `S` 모래 · `F` 밭 · `L` 바닥 · `B` 다리 | 지면 | ○ |
| `W` 물 · `C` 절벽 · `X` 벽 | 막힘 | ✕ |

**왜 ASCII 격자인가.** 이진 형식이나 타일 인덱스 배열보다 지형이 눈에 보인다. 텍스트 diff가 그대로
"어디가 바뀌었나"가 되고, 손으로 고칠 수 있다. 전용 에디터를 만들지 않기로 한 경계와 짝이 되는
선택이다.

### 2.4 `MapDataVersion`

맵 자료의 내용 해시다. 예전에는 사람이 올리는 상수였고, 그래서 **자료를 고치고 상수를 올리는 것을
잊는** 일이 생겼다. 지금은 파일에서 계산하므로 한 칸만 고쳐도 반드시 달라진다. 버전이 다른 프로세스는
서로 입장을 거절한다 — 절반만 갱신된 배포에서 지형이 서버마다 다른 상태를 막는다.

배포 배치가 저장소 구조와 다르면 `MMORPG_MAP_DIR` 환경변수로 맵 디렉터리를 직접 지정한다.

---

## 3. 검증

**검증이 이 도구의 존재 이유다.** 잘못된 값을 그대로 DB에 넣으면 그 사실은 몇 시간 뒤 게임 안에서
"이상한 동작"으로만 드러난다. 여기서 걸리면 **파일 이름과 줄 번호**와 함께 즉시 알 수 있다.

```powershell
dotnet tools/DataPipeline/bin/Debug/net10.0/DataPipeline.dll --validate
```

```
검증 통과: 아이템 31, NPC 종류 3, 스킬 10, 퀘스트 3, NPC 배치 18
```

### 3.1 검사 항목

| 종류 | 내용 |
| --- | --- |
| 기본 키 중복 | 모든 표에서 같은 키가 두 번 나오면 오류 |
| 참조 무결성 | `npc_drop.NpcTypeId`/`ItemCode`, `quest.TargetId`/`RewardItemCode`, `npc_spawn.NpcTypeId`가 실제로 있는가 |
| 값 범위 | `Permille` 1~1000, `MaxStack` ≥ 1, `TargetCount` ≥ 1 |
| 맵 대조 | `npc_spawn`의 `MapId`가 존재하는가, **Spawn·Patrol 좌표가 걸을 수 있는 칸인가** |
| 행 수 | `character_info.csv`·`level.csv`는 정확히 한 줄 |

맵 대조가 특히 중요하다. 걸을 수 없는 칸에 배치된 NPC는 **오류 없이 그냥 게임에 나오지 않는다.**
런타임에서는 증상이 "그 몬스터가 안 보인다"뿐이고, 원인을 찾는 데 몇 시간이 든다.

### 3.2 오류가 있으면 반영하지 않는다

`--validate` 실패면 종료 코드 1이고, `--import`를 함께 줘도 **한 줄도 쓰지 않는다.** 절반만 반영된
자료가 검증 실패보다 나쁘다. 파일·칸 형식 오류(읽기 오류)가 있으면 표가 비어 있으므로 참조·범위 검증은
돌리지 않는다(같은 원인이 연쇄 오류로 번지는 것을 막는다). 읽기 오류를 고친 다음 실행에서 돈다.

검증이 보는 것에는 이런 것이 있다. 모든 CSV는 UTF-8이어야 한다(엑셀의 한국어 "CSV"는 CP949이므로 `CSV UTF-8`로 저장).
`class_stat`의 `ClassCode`는 정의된 직업이어야 하고, `class_stat`(ClassCode+Level)과 `npc_drop`(NpcTypeId+ItemCode)의
복합 키는 겹치면 안 된다. 직업·NPC 배치의 `MoveSpeed`는 0 초과 640 이하(`SharedWorld/MovementLimits.cs`: 이동 속도 버프가
최대여도 한 걸음이 벽 한 칸 64px을 넘지 않는 값)여야 한다. 오류에는 가능한 한 줄 번호가 붙고, 줄을 특정할 수 없으면 파일 이름만 쓴다.
`NpcDrop` 줄이 한 NPC에 아무리 많아도 오류가 아니다. 한 번의 처치로 받는 아이템은 Field가 8개로 자른다.

---

## 4. 반영

```powershell
# SQLite (개발)
dotnet DataPipeline.dll --import --provider Sqlite --data-directory .local-data/sqlite

# MySQL / PostgreSQL
dotnet DataPipeline.dll --import --provider MySql `
  --connection-master "Server=db;User Id=svc;Password=$env:DB_PW;Database=master;" `
  --connection-world-1 "...Database=game_world_1;" --connection-world-2 "...Database=game_world_2;"
```

- `--source <디렉터리>`로 `data/` 대신 다른 디렉터리를 읽을 수 있다.
- 접속 대상은 `world.csv`가 정한다. 월드가 셋이 되면 `--connection-world-3` 을 요구한다.
- 3개 provider 모두에서 같은 코드가 돈다. 식별자는 provider dialect로 인용한다 — PostgreSQL은 인용하지
  않은 식별자를 소문자로 접기 때문에, 인용을 빠뜨리면 `relation "npcstate" does not exist` 로 실패한다.

### 4.1 덮어쓴다 — 그리고 지우지 않는다

이 두 규칙이 반영 정책의 전부다.

**덮어쓴다.** 예전 시딩은 "이미 있는 행은 건드리지 않는다"였다. 개발 DB를 다시 만들 때 손으로 고친
값을 지키려는 규칙이었지만, 그 규칙이 있으면 **기획자가 CSV를 고쳐도 서버에 반영되지 않는다.**
파이프라인이 생긴 지금은 CSV가 유일한 원본이고, 손으로 고친 값은 다음 반영에서 사라지는 것이 맞다.

**지우지 않는다 — 단, 참조하는 곳이 없거나 끌 수 있는 표는 예외다.** CSV에서 없어진 행을 DB에서 지우면 그 행을
참조하는 캐릭터 자료가 함께 깨진다. (그 아이템을 들고 있던 캐릭터, 그 퀘스트를 진행 중이던 캐릭터.) 쓰지 않을
자료는 `Enabled`를 0으로 두는 것이 맞다. 예외는 둘이다. `NpcDrop`은 다른 표가 참조하지 않으므로 CSV에서 없어진 줄을
DB에서도 지운다. `NpcSpawn`은 `NpcState`가 참조하므로 지우지 않고 CSV에서 없어진 배치를 `Enabled=0`으로 끈다.
`Item`·`NpcType`·`ClassStat` 같은 나머지 표의 삭제는 전파하지 않는다.

### 4.1.1 한 번에 반영한다

`--import`는 Master와 모든 월드 DB의 트랜잭션을 먼저 모두 열고 쓰기를 모두 끝낸 뒤 마지막에 차례로 커밋한다
(`GameDataImporter.ImportAllAsync`). 한 월드의 쓰기가 실패하면 아무것도 반영되지 않고 어느 월드인지 메시지에 나온다.
DB가 서로 다른 서버에 있어 진짜 분산 트랜잭션은 아니다. 남는 틈은 커밋 단계 자체의 실패뿐이고, 그때는 어디까지
커밋됐는지를 메시지에 적는다. 같은 자료로 다시 실행하면 수렴한다(멱등).

### 4.2 진행 중인 상태는 예외다

`NpcState`(NPC의 현재 위치·순찰 목표)는 **없을 때만 만들고 덮어쓰지 않는다.**
NPC 임대 행은 파이프라인이 만들지 않는다 — 임대가 맵 단위가 되면서 필요한 행을 첫 획득이 직접 만든다.
배치(`NpcSpawn`)는 기획 자료지만 현재 위치는 런타임 상태다. 반영할 때마다 NPC가 원위치로 순간이동하면
그것은 자료 반영이 아니라 사고다.

### 4.3 upsert 방식

`MERGE`도 `ON CONFLICT`도 쓰지 않는다. 문법이 provider마다 갈라지기 때문이다. `UPDATE` 한 번 → 0행이면
`INSERT` 순서로 한다. 왕복이 두 번이지만 파이프라인은 배포 때만 도는 도구라 그 비용이 문제되지 않는다.

### 4.4 가격과 판매 품목을 분리한다

`item.csv.Price`가 골드 구매가의 원본이며 수입 도구는 계산 없이 DB에 저장한다. 기존 재료 가격은 60골드로 보존했다. 신규 상점 장비는 180/360/650골드다. 드롭 전용 거래 가능 장비도 매입가 계산을 위해 가격이 있지만, 상점 판매 여부는 별개다.

`data/maps/*.json`의 `services[].stock`에 등록된 코드만 해당 NPC가 판매한다. NPC ID·위치·상호작용 반경·대화도 맵 데이터에 포함되어 맵 버전으로 보호된다. 판매는 기존대로 스택 전체 가격 합계의 50%를 내림한다. 장착품·귀속품은 매입하지 않는다.

가격·재고·참조 검증을 통과한 데이터만 배포한다. 예전 CSV에는 `Price` 열이 없으므로 새 수입 도구로 읽기 전에 열을 추가해야 한다. 상세 규칙은 [콘텐츠 확장 설계](content-expansion.md)를 따른다.

---

## 5. 언제 무엇을 다시 띄워야 하나

| 고친 것 | 반영 방법 |
| --- | --- |
| `data/master/*.csv` (아이템·스킬·퀘스트·NPC 수치) | `--import` 후 해당 서버 재기동. 대부분 기동 시 한 번 읽는다 |
| `data/game/npc_spawn.csv` | `--import` 후 FieldServer 재기동 |
| `data/maps/*.json` | `--import`(검증용) + **모든** 게임 프로세스 재기동. `MapDataVersion`이 달라져 섞이면 입장이 거절된다 |
| 스키마 자체 | 이 도구가 아니라 마이그레이션. `docs/operations-runbook.md` 3절 |

자료를 기동 중에 다시 읽는 기능(핫 리로드)은 만들지 않았다. 필요해지면 그때 만든다 — 지금은
재기동이 초 단위이고, 핫 리로드는 "일부만 갱신된 상태"라는 새 실패 모드를 만든다.


Field는 기동할 때 스킬·전투·NPC 배치 표를 DBWorker에서 읽는다. 읽지 못하면 기본값으로 돌지 않고 성공할 때까지
1초에서 30초 간격으로 다시 읽는다. 그동안 `/health/ready`는 503(`catalogs` 검사 실패)이고 새 입장·전이를 받지 않는다.
상태는 지표 `field.catalog.loaded{catalog}`(1이면 읽음)와 `field.catalog.load.failed{catalog}`(실패 횟수)로 본다.
실패가 계속되면 DBWorker 로그의 `[...Repository...] DB 예외`와 함께 읽어 원인(데이터 값, DBWorker 미기동)을 찾는다.
---

## 6. 개발 환경 한 번에 만들기

```powershell
tools\local\Initialize-Development.ps1
```

이 스크립트가 `tools/DatabaseSetup`을 부르고, 그것이 **마이그레이션 → 파이프라인 반영** 순으로 돈다.
즉 개발 DB의 자료도 이 파이프라인을 지나서 들어간다. 개발만 다른 경로로 채우면 그 경로가 곧 상용과의
차이가 되고, 검증되지 않은 채 남는다.

---

## 7. 검증한 것

| 항목 | 결과 |
| --- | --- |
| `--validate` | 아이템 194, NPC 종류 7, 스킬 10, 퀘스트 7, NPC 배치 32 통과 |
| SQLite·MySQL·PostgreSQL 반영 | 세 제공자에서 같은 행 수로 반영(`Invoke-DatabaseProviderChecks.ps1`) |
| 손으로 고친 스킬 값이 재반영에서 덮어써짐 | `tests/ImplementationChecks`의 DB 계약 검사 |
| 걸을 수 없는 칸에 NPC 배치 → 오류로 걸림 | 검증 규칙 |

---

## 8. 알려진 한계

- **CSV뿐이다.** 엑셀(.xlsx) 직접 읽기는 없다. 기획자는 엑셀에서 CSV로 내보낸다.
- **버전 관리는 git뿐이다.** 누가 언제 어떤 값을 바꿨는지는 커밋 로그로 본다. 자료 전용 승인 절차는 없다.
- **부분 반영이 없다.** "이 아이템만 반영"은 못 한다. 항상 전부다.
- **롤백은 이전 CSV로 되돌려 다시 반영하는 것**이다. 값을 바꾼 변경은 되돌아가지만 `Item`·`NpcType` 같은 표에 추가한 행은 되돌아가지 않는다(지우지 않는 정책). 별도 롤백 스크립트는 없다.
- **전용 에디터가 없다.** 의도적으로 정한 경계다. 맵을 ASCII로 둔 것이 그 대신이다.

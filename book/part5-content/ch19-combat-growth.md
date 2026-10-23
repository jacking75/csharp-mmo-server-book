# 19장 전투와 성장

> 이 장은 플레이어가 NPC를 한 번 클릭하는 순간에서 시작한다. 그 클릭이 서버 안에서 **피해 숫자**가 되고, **반격**이 되고, 때로는 **죽음**이 되며, NPC가 쓰러지면 **경험치·레벨·골드·아이템**이라는 영구 기록으로 바뀌는 과정을 코드로 따라간다. 4부가 "월드가 어떻게 돌아가는가"였다면 5부는 그 월드 위에 **게임이 되는 규칙**을 올리는 이야기이고, 이 장이 그 첫 번째다. 중심 주제는 두 가지다. 하나는 **서버가 모든 숫자를 정한다**는 것, 다른 하나는 **돈이 되는 기록은 한 트랜잭션으로, 두 번 들어가지 않게** 쓴다는 것이다.

**먼저 알고 오면 좋은 것**: 50ms 틱과 "월드는 루프 스레드 하나만 바꾼다"는 규칙([12장](../part4-field/ch12-tick-loop.md)), `PlayerState`와 `FieldNpc`가 무엇을 담는지([13장](../part4-field/ch13-player-world-model.md)), 멱등 영수증이라는 생각([8장](../part3-entry/ch08-world-character.md)), writer lease([10장](../part3-entry/ch10-gateway-field-entry.md)). 시야 안에 있는 사람에게만 사건이 전달된다는 점은 [16장](../part4-field/ch16-aoi.md)에서 다뤘다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 공격 요청 하나가 쿨다운·사거리 검증, 피해 계산, NPC HP 감소, 반격을 거쳐 사망이나 처치로 이어지는 길과, 그 길 어디에도 클라이언트의 숫자가 들어가지 않는 이유.
2. 처치 보상(경험치·레벨업·골드·드롭·퀘스트·스킬)을 **DB 한 트랜잭션**으로 지급하는 이유, 그리고 `OperationReceipt` 영수증이 실제로 막아 주는 것과 막아 주지 못하는 것.
3. 보상 도중 서버가 죽거나, 두 사람이 동시에 때리거나, DB가 느릴 때 일어나는 일과, 이 저장소가 상용 전투와 얼마나 떨어져 있는지.

---

## 19.1 이 장에서 풀 문제

"NPC를 잡으면 경험치를 얻는다"는 문장은 한 줄이지만, 서버 안에서는 질문이 줄줄이 따라온다.

- **피해량은 누가 정하는가?** 클라이언트가 "내가 34만큼 때렸다"고 말하면 서버는 믿어야 하는가. 믿으면 숫자 하나를 고친 클라이언트가 모든 NPC를 한 방에 잡는다.
- **연타는 어떻게 막는가?** 공격 요청을 초당 100번 보내면 100번 맞는가. 쿨다운은 누가 재는가.
- **같은 NPC를 두 사람이 동시에 때리면?** 처치자는 누구이고, 보상은 몇 번 나가는가.
- **죽으면 무슨 일이 생기는가?** 죽자마자 접속을 끊어 사망을 지울 수 있다면 죽음에는 의미가 없다.
- **경험치·골드·아이템은 어디에 어떻게 쓰는가?** 경험치만 들어가고 아이템은 안 들어간 채 서버가 죽으면? 아이템만 두 번 들어가면 그것이 곧 복제 버그다.
- **보상을 쓰는 도중 서버가 죽으면?** 쓰기 전에 죽었는지, 쓴 뒤에 죽었는지에 따라 결과가 달라진다. 그 경계가 어디인지 알아야 한다.
- **수치를 바꾸려면 컴파일해야 하는가?** 슬라임 HP를 30에서 40으로 바꾸는 일이 코드 수정이라면 기획자는 아무것도 못 한다.

이 저장소는 전투 시스템이 들어오기 전에 세 군데가 끊겨 있었다. [전투와 성장 시스템](../../docs/combat-system.md) 문서가 정리한 표를 그대로 옮긴다.

| 끊긴 곳 | 이전 | 지금 | 이 장의 절 |
| --- | --- | --- | --- |
| **수치가 코드에 박혀 있었다** | 최대 HP 100, 공격 10, NPC HP 30, 반격 5가 전부 `const` | Master DB의 `ClassStat`·`NpcType`·`LevelExp`·`NpcDrop` 표(원본은 `data/master/*.csv`) | 19.3.1, 19.3.2 |
| **죽어도 아무 일이 없었다** | HP가 0이 되면 즉시 만피로 스폰 지점에 이동 | 사망 상태를 저장하고, 대기 시간이 지난 뒤 클라이언트가 부활을 요청해야 살아난다 | 19.3.6, 19.3.7 |
| **이겨도 얻는 것이 없었다** | 처치 보상 코드가 0건 | 경험치·레벨업·골드·드롭·퀘스트·스킬을 한 트랜잭션으로 지급 | 19.3.8, 19.3.9 |

세 단절을 닫는 데 쓴 도구는 새로운 것이 아니다. 수치는 **데이터**로 빼고(23장에서 파이프라인을 다룬다), 죽음은 **저장되는 상태**로 만들고, 보상은 8장에서 본 **멱등 영수증**을 같은 구조 그대로 재사용했다. 이 장은 새 기술을 소개하기보다, 이미 있던 도구가 전투라는 새 문제에서 어떻게 쓰이는지를 보여 준다.

> **앞 장 요약 (12~18장)**: Field는 50ms마다 도는 게임 루프 하나가 월드를 바꾸고(12장), 월드에는 `PlayerState`와 `FieldNpc`가 산다(13장). 활성 맵의 NPC는 NPCServer가 아니라 **Field가 통째로 소유**하며 이동·리스폰을 자기 틱 안에서 처리한다([17장](../part4-field/ch17-npc.md)). 캐릭터 상태는 writer lease를 쥔 Field만 저장할 수 있고([10장](../part3-entry/ch10-gateway-field-entry.md)·[18장](../part4-field/ch18-transition-leave-save.md)), 시야 안의 사람에게만 사건이 전달된다(16장). 이 장은 그 위에서 "때리고, 맞고, 죽고, 이기고, 얻는다"를 구현한 코드를 읽는다. 스킬과 버프는 [20장](ch20-skills-buffs.md), 아이템과 장비는 [21장](ch21-items-shop.md), 퀘스트와 파티는 [22장](ch22-quest-trade-party-chat.md)이 따로 다루므로 여기서는 그 장들과 만나는 자리만 짚는다.

---

## 19.2 큰 그림

### 19.2.1 한눈에 보는 흐름

파란 점이 지금 움직이는 단계다. 정지해서 봐도 번호 순서대로 읽힌다. **3~5번은 서버 간 호출이 없이 Field 한 틱 안에서 끝난다.**

![공격 한 번이 클라이언트에서 Gateway와 Field를 거쳐 보상까지 지나가는 아홉 단계](../images/ch19-combat-flow.svg)

1. 클라이언트가 `AttackNpcRequest`를 보낸다. 담긴 것은 **대상 NPC의 ID 하나**뿐이다.
2. Gateway가 세션별 행동 속도 제한(초당 20건)을 통과한 요청만 Field로 전달한다. 패킷은 해석하지 않는다.
3. Field 게임 루프가 요청을 **검증**한다. 살아 있고 전이 중이 아닌가, 기본 공격 쿨다운이 끝났는가, 대상이 살아 있고 같은 맵에 있는가, 사거리 안인가. 하나라도 걸리면 응답 없이 버리고 이상 신호만 센다.
4. **피해**를 `max(1, 내 공격 − NPC 방어)`로 계산해 NPC의 HP를 깎는다.
5. NPC가 살았으면 **반격**한다. 플레이어 HP가 줄고, 0이 되면 사망 처리와 긴급 저장이 이어진다.
6. NPC가 죽었다면 Field가 **보상 요청**을 DBWorker로 보낸다. 요청에는 처치 하나를 가리키는 **멱등 키**가 붙는다.
7. DBWorker가 **한 트랜잭션**으로 영수증 확인, lease 확인, 경험치·레벨·골드·아이템·퀘스트·스킬을 쓴다.
8. 결과(`CombatRewardData`)가 Field로 돌아온다.
9. Field가 메모리를 갱신하고 `NpcKilled`·`CharacterProgress`·`EntityDelta`를 클라이언트로 내보낸다.

핵심은 가운데 세 단계다. **공격의 판정은 전부 Field 메모리 안에서, 루프 스레드 하나가, 한 번에 끝낸다.** 보상은 DB 왕복이 필요하므로 루프 밖에서 기다리지만, 그 기다림이 틱을 막지는 않는다(19.5.4).

### 19.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **능력치(stat)** | 최대 HP·공격·방어·사거리·쿨다운. **직업·레벨 기본값 + 장착 장비 합**에 버프 배수를 곱한 결과 | `PlayerState.EnsureStats` |
| **ClassStat / LevelExp / NpcType / NpcDrop** | 밸런스 수치의 원본 표. 직업·레벨별 능력치, 레벨당 필요 경험치, NPC 종류별 능력치·보상, 드롭 확률 | Master DB, `data/master/*.csv` |
| **쿨다운** | 같은 행동을 다시 하기까지 기다려야 하는 시간. 기본 공격은 직업별(`AttackCooldownMs`)이다 | `PlayerState.AttackReady` |
| **반격(retaliate)** | NPC가 **맞았을 때만** 하는 공격. 선공·추적은 없다 | `FieldRuntime.Retaliate` |
| **`DeathSequence`** | 이 NPC가 몇 번째로 죽었는가. 처치 하나를 구분하는 번호다 | `FieldNpc.DeathSequence` |
| **처치자** | NPC를 죽이는 **마지막 타격**을 넣은 플레이어 | `FieldRuntime.Strike` |
| **보상 요청** | 처치 하나에 대한 지급 요청. `RequestId`가 곧 멱등 키다 | `CombatRewardRequest` |
| **영수증(`OperationReceipt`)** | 요청 ID와 요청 지문, 완료된 응답을 저장해 같은 요청의 재실행을 막는 표 | Game DB |
| **dirty 플래그** | "다시 계산해야 한다"는 표시. 능력치 합산을 바뀐 순간에만 다시 하게 한다 | `PlayerState._statsDirty` |
| **긴급 저장** | 주기 저장(5초)을 기다리지 않고 사건 직후 곧바로 하는 저장. 사망·부활에 쓴다 | `PlayerState.RequestUrgentSave` |
| **부활 대기** | 죽은 뒤 부활 요청을 받아 주기까지 서버가 요구하는 시간. 기본 5초 | `FieldOptions.ReviveWaitSeconds` |

정식 정의는 [용어집](../../docs/glossary.md)에 있다. 이 장의 근거 문서는 [전투와 성장 시스템](../../docs/combat-system.md)이며, 이 장은 그 문서를 코드로 풀어 읽고, 코드와 어긋나는 곳을 19.6절에 따로 모았다.

### 19.2.3 누가 무엇을 소유하는가

전투 코드를 읽기 전에 "이 숫자는 어디에 사는가"부터 정리해 두자. 이 장의 거의 모든 질문이 여기서 갈린다.

| 데이터 | 사는 곳 | 바꾸는 주체 | 서버가 죽으면 |
| --- | --- | --- | --- |
| 밸런스 수치(표) | Master DB (원본은 CSV) | 기획 데이터 파이프라인([23장](ch23-data-pipeline.md)) | 영향 없음. Field가 시작할 때 읽는다 |
| NPC의 현재 HP·위치 | **Field 메모리만** | Field 루프 | 사라진다. 재시작하면 스폰 지점에서 만피로 시작 |
| 플레이어 현재 HP·사망 시각 | Field 메모리 + `CharacterRuntime` | Field 루프, 사건 직후 긴급 저장 | 사망·부활은 거의 안 잃고, 나머지 HP 변화는 최대 약 5초 분을 잃는다 |
| 경험치·레벨·골드 | Game DB `Character` | **DBWorker 보상 트랜잭션** | 커밋됐다면 안 잃는다 |
| 아이템 | Game DB `CharacterItem` | DBWorker 보상 트랜잭션 | 커밋됐다면 안 잃는다 |
| 습득한 스킬 | Game DB `CharacterSkill` | DBWorker 보상 트랜잭션(레벨업 시) | 커밋됐다면 안 잃는다 |
| 쿨다운·버프 | Field 메모리만 | Field 루프 | 사라진다(저장하지 않기로 했다) |

규칙을 한 줄로 줄이면 이렇다. **빨리 변하고 잃어도 되는 것은 Field 메모리에, 쌓이는 것·돈이 되는 것은 DBWorker가 DB에.** Field는 경험치와 골드를 스스로 바꾸지 않는다. DBWorker가 계산해 돌려준 값을 그대로 받아 적을 뿐이다(`PlayerState.ApplyReward`).

수치가 Field까지 오는 길은 다음과 같다.

```mermaid
flowchart LR
  CSV["data/master/*.csv<br/>기획자가 고치는 원본"] --> DP["기획 데이터 파이프라인<br/>검증 후 DB 반영"]
  DP --> M[("Master DB<br/>ClassStat LevelExp<br/>NpcType NpcDrop")]
  M --> W["DBWorker<br/>CombatRepository.CatalogAsync"]
  W -->|"Field 시작 때 읽는다(실패하면 재시도)"| F["Field<br/>StatCatalog NpcTypeCatalog"]
  F --> P["PlayerState<br/>능력치 합산"]
  F --> N["FieldNpc<br/>HP 방어 보상 리스폰"]
  F -.->|"읽기 실패"| FB["성공할 때까지 재시도<br/>readiness 503, 입장 거절"]
```

수치를 바꾸려면 CSV를 고치고 파이프라인으로 반영한 뒤 Field를 다시 시작하면 된다. **재컴파일은 필요 없다.** 대가도 있다. Field는 시작할 때 표를 한 번만 읽으므로, 서비스 중에 표만 바꿔서는 이미 떠 있는 Field에 반영되지 않는다.

### 19.2.4 클라이언트가 보내는 것은 의사뿐이다

서버 권위를 증명하는 가장 쉬운 방법은 패킷을 보는 것이다. 12장에서 `MoveInput`이 좌표도 시각도 속도도 없이 방향만 담는 것을 봤듯이, 공격 패킷도 마찬가지다.

```csharp
public partial class AttackNpcRequest : PacketBase
{
    [MemoryPackOrder(3)] public long NpcId { get; set; }
}
```
*`SharedProtocol/Messages.cs:178-181`*

`NpcId` 하나가 전부다. **피해량도, 내 위치도, 시각도, 쿨다운 상태도 없다.** 패킷에 필드가 없으면 클라이언트는 그 값을 속일 방법이 없다. 서버는 요청을 받은 시각의 **서버가 아는 내 위치**, **서버가 아는 내 공격력**, **서버가 아는 NPC 상태**만으로 결과를 정한다. 반대 방향 패킷(`NpcKilled`, `CharacterProgress`)은 서버가 계산한 결과를 알려 주는 통지일 뿐이며 클라이언트는 그것을 화면에 그린다. [전투 패킷 표](../../docs/combat-system.md)의 나머지 패킷도 모두 같은 방향 규칙을 따른다.

---

## 19.3 코드 따라가기

### 19.3.1 수치는 데이터다: 표에서 카탈로그까지

밸런스의 원본은 `data/master/` 아래 CSV다. 직업·레벨별 능력치(`class_stat.csv`)와 NPC 종류별 능력치·보상(`npc_type.csv`)의 앞부분은 이렇다.

```csv
ClassCode,Level,MaxHp,Attack,Defence,MoveSpeed,AttackRange,AttackCooldownMs
0,1,100,10,5,240.0,80.0,600
0,2,120,13,7,240.0,80.0,600
0,3,140,16,9,240.0,80.0,600
```
*`data/master/class_stat.csv:1-4`*

```csv
NpcTypeId,Name,MaxHp,Attack,Defence,ExpReward,GoldReward,RespawnMs,AttackCooldownMs
1,슬라임,30,5,1,25,3,5000,1000
2,들개,45,8,2,40,6,7000,900
3,훈련 허수아비,60,0,4,15,0,3000,1500
```
*`data/master/npc_type.csv:1-4`*

한 줄이 한 행이다. `class_stat.csv`는 3직업(0 전사, 1 마법사, 2 궁수) × 10레벨 = 30행, `level_exp.csv`는 10행, `npc_type.csv`는 7종, `npc_drop.csv`는 139행이다(이 장을 쓴 시점의 저장소 기준). 1레벨 전사의 값(HP 100·공격 10·사거리 80)은 전투 시스템이 들어오기 전 코드 상수와 **일부러 같게** 잡았다. 수치를 데이터로 옮기는 변경 자체가 밸런스를 바꾸지 않게 하려는 것이다. 이 CSV가 검증을 거쳐 Master DB로 들어가는 과정은 [23장](ch23-data-pipeline.md)에서 다룬다.

Field는 시작할 때 이 표를 DBWorker에서 통째로 읽어 온다. DBWorker 쪽(`CombatRepository.CatalogAsync`)은 Master DB를 **읽기 연결**(`OpenReadAsync("Master")`)로 열어 4개 표를 차례로 `SELECT`할 뿐이다. Field 쪽 호출은 `LoadCatalogsAsync`가 맡는다.

```csharp
            await LoadUntilSucceedsAsync("combat", () => _dbWorker.CombatCatalogAsync(_options.WorldId, token), loaded =>
            {
                _stats.Load(loaded.ClassStats, loaded.LevelExps);
                _npcTypes.Load(loaded.NpcTypes, loaded.Drops);
                _logger.LogInformation("Combat catalog loaded. ClassStats={ClassStats} NpcTypes={NpcTypes} Drops={Drops}",
                    loaded.ClassStats.Count, loaded.NpcTypes.Count, loaded.Drops.Count);
                return Task.CompletedTask;
            }, token);
```
*`FieldServer/World/FieldRuntime.cs:973-980`*

- 성공할 때까지 1초, 2초, 4초... 최대 30초 간격으로 다시 읽는다(`LoadUntilSucceedsAsync`, 994행). 처음에는 3번만 시도하고 포기했다. DBWorker가 늦게 떠도 Field가 스스로 준비된다.
- 이 작업은 틱 루프를 막지 않고 **배경**에서 돈다(`ExecuteAsync`의 `LoadCatalogsAsync(token).Observe(...)`). 다만 다 읽기 전에는 readiness가 내려가 있고 새 입장을 받지 않는다.
- 읽기 전의 값이 `StatCatalog.Fallback`이다. 이제는 서비스에 나서기 전의 짧은 구간에만 보이는 값이다. 실패 횟수는 `field.catalog.load.failed{catalog="combat"}`, 적재 여부는 `field.catalog.loaded`로 본다.

```csharp
    public static readonly ClassStatData Fallback = new()
    {
        MaxHp = 100, Attack = 10, Defence = 0, MoveSpeed = 240f, AttackRange = 80f, AttackCooldownMs = 600,
    };
```
*`FieldServer/World/StatCatalog.cs:12-15`*

그리고 표에서 값을 꺼내는 함수는 이렇다.

```csharp
    /// <summary>이 직업·레벨의 기본 능력치. 표에 없으면 가장 가까운 낮은 레벨을, 그것도 없으면 기본값을 준다.</summary>
    public ClassStatData For(byte classCode, int level)
    {
        for (var candidate = Math.Max(1, level); candidate >= 1; candidate--)
            if (_stats.TryGetValue((classCode, candidate), out var stat)) return stat;
        return Fallback;
    }

    /// <summary>이 레벨에서 다음 레벨로 가는 데 필요한 경험치. 최고 레벨이면 0이다.</summary>
    public long NeedExp(int level) => _needExp.TryGetValue(level, out var need) ? need : 0;
```
*`FieldServer/World/StatCatalog.cs:33-42`*

- `For`는 표에 그 레벨이 없으면 **가장 가까운 낮은 레벨**의 행을 쓴다. 기획이 `ClassStat`에 11레벨을 아직 안 넣었는데 `LevelExp`가 먼저 늘어도 서버가 죽지 않는다.
- `NeedExp`는 표에 없으면 0을 돌려주며 0은 "최고 레벨"을 뜻한다. 이 한 가지 약속(`NeedExp = 0` → 더 못 오른다)이 19.3.9의 레벨업 반복문을 멈추게 하는 조건이다.

**여기서 찾은 약점(고침).** 처음 이 장을 쓸 때 `StatCatalog.Loaded`와 `NpcTypeCatalog.Loaded`는 아무도 읽지 않았고, `Fallback` 위의 주석("대신 로그와 readiness로 드러낸다")과 달리 readiness는 표 로딩 실패를 반영하지 않았다. 기본값으로 동작하는 Field는 방어력 0, NPC 보상 0이라 "전투는 되는데 아무도 성장하지 않는" 서버가 조용히 서 있을 수 있었고, 표를 읽기 **전에** 입장한 캐릭터는 `PlayerState`가 능력치를 캐시하므로 다음 레벨업·장비 변경 전까지 기본값을 쥐었다. 지금은 `FieldRuntime.CatalogsReady`가 `SkillCatalog`·`StatCatalog`·`NpcTypeCatalog`의 `Loaded`와 NPC 배치 적재를 모두 읽어, 준비 전에는 readiness가 503이고 입장·전이를 `Full`로 거절한다. 그래서 위의 캐시 문제도 준비 전 입장을 막아 피한다. 자세한 설명은 [23장 23.5.4절](ch23-data-pipeline.md)에 있다.

### 19.3.2 능력치 합산: 표 + 장비, 그리고 버프 배수

플레이어의 최종 능력치는 세 겹이다. 가장 바닥이 **직업·레벨 기본값**, 그 위에 **장착한 장비의 합**, 마지막으로 읽는 순간 곱해지는 **버프 배수**다.

```csharp
    public int MaxHp { get { EnsureStats(); return _maxHp; } }

    /// <summary>공격력 버프까지 반영한 최종 공격력.</summary>
    public int Attack { get { EnsureStats(); return _attack + _attack * BuffValue(SkillBuffKind.AttackPower) / 100; } }
    public int Defence { get { EnsureStats(); return _defence; } }
    public float MoveSpeed { get { EnsureStats(); return _base.MoveSpeed; } }
    public float AttackRange { get { EnsureStats(); return _base.AttackRange; } }
```
*`FieldServer/World/PlayerState.cs:98-104`*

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

- **`_statsDirty`** 가 true일 때만 `EnsureStats`가 다시 합산한다. 합산은 `Equipment.Equipped`로 **실제 장착한** 아이템 ID를 모으고, 인벤토리에 있기만 한 아이템은 제외한다(`CombatStatTests.인벤토리에만_있고_장착하지_않은_장비는_능력치에_들어가지_않는다`). 장비는 **공격과 방어만** 올린다. 최대 HP에는 장비 보너스가 들어가지 않는다(`_maxHp = Math.Max(1, _base.MaxHp)`).
- 다시 계산하는 시점은 코드에서 셋이다. 장비가 바뀔 때(`ChangeEquipment`), 레벨이 바뀔 때(`ApplyReward`), 부활할 때(`Revive`)다. 그 밖의 모든 읽기는 캐시된 값을 쓴다.
- **버프는 캐시에 넣지 않는다.** `Attack` 속성은 읽을 때마다 `_attack + _attack * BuffValue(AttackPower) / 100`을 계산한다. 버프는 매 틱 만료될 수 있어서, 캐시하면 무효화 시점이 곧 "매 틱"이 된다. 그럴 바에는 캐시하지 않고 읽을 때 곱하는 편이 단순하다. **느리게 변하는 합은 캐시하고, 빠르게 변하는 배수는 곱한다.** 정수 나눗셈이라 버프 비율의 소수점은 버려진다. 공격력 버프 값은 `SkillBuffLimits`가 300%로 묶고, 스킬 표 검증과 `ApplyBuff`의 `Clamp`가 이를 지키므로 `Attack`이 기본값의 4배를 넘지 못한다(20장).
- `Defence`에는 버프가 곱해지지 않는다. 방어 버프는 능력치가 아니라 **받는 피해를 백분율로 줄이는 효과**로 `ApplyDamage`에서 따로 적용된다(19.3.6). 그래서 클라이언트 HUD에 보이는 방어력은 방어 버프를 걸어도 변하지 않는다.
- `_hpRestored` 가드는 사연이 있다. 저장된 HP가 0 이하인데 **살아 있다면** 한 번도 저장한 적 없는 캐릭터라는 뜻이다. 마이그레이션이 새 `Hp` 컬럼을 기본값 0으로 채우므로, 이 규칙이 없으면 기존 캐릭터가 전부 HP 0으로 시작한다. 표를 읽은 뒤에야 최대 HP를 알 수 있으니 판단도 `EnsureStats` 안에서 처음 한 번만 한다.

합산 결과는 `CharacterProgress` 패킷(`Level`, `Exp`, `NeedExp`, `Gold`, `MaxHp`, `Attack`, `Defence`)으로 본인에게만 간다. 클라이언트는 이 값을 화면에 그릴 뿐 계산하지 않는다(19.3.11). 같은 값이 `ClassStat`의 어느 행과 어떻게 합산되는지는 직접 해 보기(19.7)에서 숫자로 확인한다.

### 19.3.3 공격 요청 받기: 쿨다운과 사거리 검증

공격 요청은 Gateway를 지나 Field로 간다. Gateway는 이 패킷의 뜻을 모르고, **행동 요청 버킷**으로 속도만 제한한다.

`SessionRateLimiter.KindOf`는 공격·스킬·부활을 이동과 달리 `Action` 버킷으로 분류하며 한도는 초당 20건(`GatewayOptions.ActionRatePerSecond`의 기본값, `GatewayServer/GatewayOptions.cs:86`)이다. 한 번 넘은 요청은 조용히 버리고, 짧은 시간 안에 계속 넘치면 연결을 끊는다. 이 한도는 쿨다운 검증과 **다른 계층**의 방어다. 쿨다운은 "게임 규칙"이고 속도 제한은 "서버가 폭주 요청에 질식하지 않게 하는 안전장치"다. 통과한 요청은 `FieldRequestHandler`가 활성 입장이 있을 때만 Field로 넘기고(`GatewayServer/Handlers/FieldRequestHandler.cs`), Field의 `QueueClientPacketAsync`가 패킷 ID로 분기해 `AttackNpcAsync`를 부른다(`FieldRuntime.cs:161`).

이제 이 장의 첫 번째 핵심 함수다. **검증, 쿨다운 시작, 피해, 반격이 모두 `OnLoopAsync` 안의 한 덩어리**라는 점을 눈여겨보자.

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

검증을 순서대로 그리면 이 사다리가 된다.

```mermaid
flowchart TD
  A["AttackNpcRequest 도착<br/>게임 루프에서 실행"] --> B{"이 세션의 현재 캐릭터이고<br/>살아 있고 전이 중이 아닌가"}
  B -->|"아니오"| X0["조용히 종료<br/>이상 신호는 세지 않음"]
  B -->|"예"| C{"기본 공격 쿨다운이<br/>끝났는가"}
  C -->|"아니오"| X1["거절 횟수 +1<br/>응답 없음"]
  C -->|"예"| D{"대상 NPC가 있고<br/>같은 맵에서 살아 있는가"}
  D -->|"아니오"| X1
  D -->|"예"| E{"서버가 아는 두 좌표의<br/>거리가 사거리 이내인가"}
  E -->|"아니오"| X1
  E -->|"예"| F["쿨다운 시작<br/>Strike 피해 계산과 반격"]
```

- **256행** `_world.TryGet(...)`과 `current != player`는 낡은 요청을 막는다. 요청이 큐에서 기다리는 사이 재접속이나 인계로 이 입장이 다른 `PlayerState`로 바뀌었을 수 있다. 죽었거나(`Dead`) 전이 중(`Transferring`)이면 그냥 돌아간다. 이 두 경우는 이상 신호로 세지 않는다. 죽은 직후나 전이 직전에 도착한 요청은 정상 클라이언트도 보낼 수 있기 때문으로 보인다.
- **259행** 쿨다운은 `PlayerState.AttackReady`가 본다. 시각은 `TimeProvider.GetTimestamp()`(단조 증가하는 시계)이고, 간격은 직업 표의 `AttackCooldownMs`(전사 600ms, 마법사 700ms, 궁수 500ms)다. 쿨다운을 서버가 쥐고 있으므로 클라이언트를 고쳐도 연타할 수 없다.
- **260행** 대상 검증은 셋이다. NPC가 존재하는가, `npc.MapId == player.MapId`인가, 살아 있는가. 두 번째가 없으면 다른 맵의 NPC ID를 아는 클라이언트가 맵 밖에서 때릴 수 있다. NPC ID는 월드 안에서 유일한 값이기 때문이다.
- **261~263행** 사거리 판정은 **서버가 아는 두 좌표**의 거리 제곱을 `AttackRange²`와 비교한다. 클라이언트 화면 위치는 보지 않는다. 제곱끼리 비교해 제곱근 계산을 건너뛴다.
- **위 세 검증(쿨다운·대상·사거리)에서 걸린 요청**은 모두 `RecordRejectedAttack`으로 이상 신호를 센다(19.4). 정상 클라이언트는 사거리 밖이나 쿨다운 중에 요청을 거의 보내지 않는다.
- **265행** 쿨다운은 **모든 검증을 통과한 뒤에** 시작한다. 거절된 요청은 쿨다운을 소모하지 않는다.
- **266행** `Strike`가 피해를 계산한다. 이때 쓰는 `player.Attack`은 이 줄이 실행되는 시점의 최종 공격력이다.
- **269행** 보상 요청은 `OnLoopAsync`가 끝난 **뒤**에 보낸다. 루프 안에서 DB를 기다리면 맵 전체가 멈추기 때문이다(12장). 루프는 "누가 처치했는가"만 정하고, 보상 지급은 루프 밖 비동기 흐름이 맡는다.

`OnLoopAsync`는 람다를 루프 스레드의 명령 큐에 넣고 실행 결과를 기다리는 도구다(12장). 이 람다 하나가 한 명령이므로 **검증과 피해 사이에 다른 스레드가 NPC를 바꿀 수 없다.** "사거리를 확인했는데 때리는 순간 NPC가 이미 죽어 있는" 틈이 구조적으로 없다. 잠금은 하나도 쓰지 않았다.

**알아 둘 점.** 거절된 공격에는 **응답이 없다**. 서버는 이유를 알려 주지 않고 클라이언트도 알 방법이 없다. `TestClient`는 클릭 사이 간격을 500ms로 막는데(`TestClient/Scenes/FieldScene.cs:687`), 전사의 쿨다운은 600ms, 마법사는 700ms다. 그래서 빠르게 클릭하는 전사는 일부 클릭이 서버에서 조용히 버려지고 `invalid-attack` 신호도 쌓인다. 정상 클라이언트가 이상 신호를 만들 수 있다는 뜻이며, 클라이언트의 상수가 서버의 표를 모르는 데서 온 문제다(15장에서 지적한 클라이언트 속도 상수와 같은 유형이다).

### 19.3.4 피해 공식: 두 함수와 최소 1

피해 계산은 **함수 두 개가 전부**다.

```csharp
/// <summary>
/// 피해 계산은 이 두 함수가 전부다. 플레이어→NPC, NPC→플레이어가 같은 식을 쓴다.
/// 크리티컬·명중·회피·속성은 일부러 넣지 않았다 — 공격과 방어 두 축만으로 공식의 자리를 만든다.
/// 클라이언트가 보낸 피해량은 어떤 경로로도 쓰지 않는다.
/// </summary>
public static class CombatFormula
{
    /// <summary>공격에서 방어를 뺀다. 방어가 아무리 높아도 최소 1은 들어가야 전투가 교착되지 않는다.</summary>
    public static int Damage(int attack, int defence) => Math.Max(1, attack - defence);

    /// <summary>방어 버프처럼 백분율로 깎는 감소를 적용한다. 여기서도 최소 1은 남긴다.</summary>
    public static int Reduce(int damage, int percent) => Math.Max(1, damage - damage * percent / 100);
}
```
*`FieldServer/World/CombatFormula.cs:3-15`*

- `Damage`는 공격에서 방어를 빼고 **최소 1**을 보장한다. 방어가 공격 이상이어도 1은 들어간다. 최소값이 없으면 방어가 공격보다 높아지는 순간 전투가 영원히 끝나지 않는다. 교착은 버그보다 나쁘다. 아무도 오류로 신고하지 않기 때문이다.
- `Reduce`는 방어 버프처럼 **백분율로 깎는 감소**다. 여기서도 최소 1이 남는다. 정수 나눗셈이므로 `damage * percent / 100`의 소수점은 버려진다. 예를 들어 피해 1에 30% 감소를 적용해도 `1 - 0 = 1`이다.
- **난수가 없다.** 같은 능력치로 같은 상대를 때리면 항상 같은 피해가 나온다. 크리티컬·명중·회피·속성·레벨 차 보정은 **일부러** 넣지 않았다(19.6). 공격과 방어 두 축만으로 "공식이 들어갈 자리"를 만드는 것이 이 시스템의 목표였다.

그림으로 풀면 이렇다. 위쪽이 플레이어가 NPC를 칠 때, 아래쪽이 NPC가 반격할 때다.

![플레이어 공격력과 NPC 방어, NPC 공격력과 플레이어 방어가 최소 1을 보장하는 식을 거쳐 HP를 줄이는 과정](../images/ch19-damage-calc.svg)

플레이어→NPC는 `Damage(player.Attack, npc.Type.Defence)`, 스킬이면 `Damage(player.Attack + skill.Power, npc.Type.Defence)`다. 스킬 위력은 공격력 **위에** 얹힌다(20장). NPC→플레이어는 `Reduce(Damage(npc.Type.Attack, player.Defence), 방어 버프%)`다. 같은 `Damage` 함수를 양쪽이 쓰므로 "플레이어가 맞는 규칙"과 "NPC가 맞는 규칙"이 따로 놀지 않는다.

이 식에 실제 표 값을 넣으면 밸런스의 모양이 드러난다. 아래는 `data/master`의 값만으로 **계산해 도출한** 전사(장비·버프 없음)의 표다. 서버를 띄워 측정한 값이 아니다. 칸은 `타격당 피해 / 처치까지 필요한 타격 수`이다.

| 전사 | 슬라임(HP 30, 방어 1) | 들개(45, 2) | 동굴 박쥐(90, 4) | 늪 고블린(160, 7) | 동굴 수호 골렘(700, 12) | 오우거 군주(1800, 22) |
| --- | --- | --- | --- | --- | --- | --- |
| Lv.1 (공격 10) | 9 / 4 | 8 / 6 | 6 / 15 | 3 / 54 | 1 / 700 | 1 / 1800 |
| Lv.5 (공격 22) | 21 / 2 | 20 / 3 | 18 / 5 | 15 / 11 | 10 / 70 | 1 / 1800 |
| Lv.10 (공격 37) | 36 / 1 | 35 / 2 | 33 / 3 | 30 / 6 | 25 / 28 | 15 / 120 |

반대 방향, 곧 NPC가 반격할 때 전사가 한 번 맞는 피해는 이렇다(`Damage(NPC 공격, 전사 방어)`, 방어 버프 없음).

| 전사 | 슬라임(공격 5) | 들개(8) | 동굴 박쥐(20) | 늪 고블린(28) | 동굴 수호 골렘(38) | 오우거 군주(65) |
| --- | --- | --- | --- | --- | --- | --- |
| Lv.1 (방어 5, HP 100) | 1 | 3 | 15 | 23 | 33 | 60 |
| Lv.5 (방어 13, HP 180) | 1 | 1 | 7 | 15 | 25 | 52 |
| Lv.10 (방어 23, HP 280) | 1 | 1 | 1 | 5 | 15 | 42 |

표에서 읽을 것이 세 가지다. 첫째, **슬라임은 Lv.1에 4번, Lv.10에 1번**이다. 레벨이 곧 사냥 효율이다. 둘째, 레벨이 오르면 **맞는 피해도 줄어든다**. 방어가 슬라임·들개의 공격을 1로 눌러 버린다. 셋째, Lv.1과 Lv.5 전사가 오우거 군주를 때리면 `max(1, 공격 − 22)`가 1이 되어 1,800번을 때려야 한다. 최소 1 규칙 덕에 이론상 끝은 나지만, 오우거가 한 번에 60(Lv.1)을 때리므로 현실에서는 불가능하다. **최소 1은 교착을 막는 안전장치이지 보스를 잡게 해 주는 수단이 아니다.** 보스를 "레벨이 될 때까지 못 잡게" 만드는 것은 규칙이 아니라 이 숫자들이다. 기획자가 표를 고치면 공식 코드는 그대로 두고도 이 벽의 높이를 바꿀 수 있다.

공식을 지키는 단위 테스트(`CombatStatTests`의 두 `Theory`)는 경계값 위주다. `Damage`는 정상 입력, 방어와 공격이 같을 때, 방어가 훨씬 높을 때를, `Reduce`는 중간값, 100% 감소, 0% 감소를 확인한다. 최소 1이 깨지면 전투가 교착되므로 이 테스트는 실제 결함을 막는다.

### 19.3.5 NPC가 맞는다: `Strike`와 반격

피해 계산이 끝나면 NPC의 HP가 줄고, NPC가 살았다면 반격한다. 두 동작을 묶은 것이 `Strike`다.

```csharp
    /// <summary>Field 루프에서만 호출한다. NPC에 피해를 넣고, 살아 있으면 반격을 받는다. 처치했으면 처치 정보를 돌려준다.</summary>
    private Kill? Strike(PlayerState player, FieldNpc npc, int attackPower, long timestamp)
    {
        var dealt = npc.TakeDamage(CombatFormula.Damage(attackPower, npc.Type.Defence), timestamp);
        if (dealt == 0) return null;
        if (npc.Alive) { Retaliate(player, npc, timestamp); return null; }
        return new Kill(npc.NpcId, npc.Type, npc.DeathSequence);
    }

    /// <summary>NPC는 맞았을 때만 반격한다. 추적·선공 AI는 넣지 않는다.</summary>
    private void Retaliate(PlayerState player, FieldNpc npc, long timestamp)
    {
        if (!npc.TryBeginAttack(timestamp)) return;
        player.ApplyDamage(CombatFormula.Damage(npc.Type.Attack, player.Defence), _time.GetUtcNow().ToUnixTimeMilliseconds(), out var died);
        if (died) OnPlayerDied(player, npc.NpcId);
    }
```
*`FieldServer/World/FieldRuntime.cs:272-287`*

`Strike`의 반환값에 주목하자. NPC가 **죽었을 때만** `Kill`을 돌려주고, 그 `Kill`을 돌려받은 쪽이 곧 **처치자**다. 따라서 이 시스템에서 처치자는 "NPC를 죽이는 **마지막 타격**을 넣은 사람"이다. 피해를 가장 많이 넣은 사람이 아니라 마지막 한 방이 이긴다(19.3.8, 19.5.3).

- **`dealt == 0`이면 null** 이다. 이미 죽은 NPC를 때리면 `TakeDamage`가 0을 돌려주므로 처치가 두 번 만들어지지 않는다.
- **살았다면 반격을, 죽었다면 반격 없이 `Kill`을.** 마지막 타격에는 반격이 없다.
- 반격의 피해는 `Damage(NPC 공격, 플레이어 방어)`이고, `ApplyDamage`가 방어 버프 감소를 한 번 더 적용한다(19.3.6). 최소 1이 두 번 적용되는 셈이다.

NPC 쪽 상태 변화는 `FieldNpc`가 책임진다.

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

    /// <summary>NPC는 맞았을 때만 반격한다. 쿨다운이 있어야 연타로 무한 반격을 유도할 수 없다.</summary>
    public bool TryBeginAttack(long timestamp)
    {
        if (!Alive || Type.Attack <= 0) return false;
        if (_lastAttackTimestamp != 0 && _time.GetElapsedTime(_lastAttackTimestamp, timestamp) < TimeSpan.FromMilliseconds(Type.AttackCooldownMs)) return false;
        _lastAttackTimestamp = timestamp;
        AttackSequence++;
        SnapshotVersion++;
        return true;
    }
```
*`FieldServer/World/FieldNpc.cs:61-81`*

- `TakeDamage`는 **실제로 깎인 양**을 돌려준다. `Math.Min(Hp, Math.Max(1, damage))`로 남은 HP 이상은 깎지 않는다. HP가 0이 되는 순간 `DeathSequence++`를 하는데, 이 번호가 19.3.8의 보상 멱등 키의 한 조각이 된다. 이미 죽었으면 0을 돌려주므로(`if (!Alive) return 0`) 같은 시체로 처치가 두 번 세어지지 않는다(`FieldNpcTests.죽으면_남은_HP까지만_깎이고_처치_순번이_오른다`).
- `TryBeginAttack`은 반격의 **쿨다운**이다. 마지막 반격 시각이 있고(`_lastAttackTimestamp != 0`) 쿨다운이 안 지났으면 거절한다. 첫 반격은 항상 허용된다. NPC 공격력이 0 이하인 종류(훈련 허수아비)는 영원히 반격하지 않는다. 쿨다운이 없으면 연타로 무한 반격을 유도할 수 있다(`FieldNpcTests.반격은_쿨다운_동안_한_번만_나간다`).
- **NPC는 맞은 사람만 반격한다.** 선공도, 추적도, 어그로 목록도 없다. 이 시스템의 "AI"는 `if (살았다) 맞은 사람을 한 번 친다`가 전부다. 때리고 물러나기를 반복하면 안전하게 이길 수 있고(docs의 알려진 한계), 사냥 난이도는 오직 표의 숫자에서 나온다.

리스폰은 `FieldNpc.Tick`이 맡는다. 죽은 NPC는 `RespawnMs`(슬라임 5초, 골렘 60초, 오우거 군주 120초)가 지나면 HP를 가득 채워 스폰 지점에서 되살아난다. 그 사이 NPC는 시야에서 빠진다(17장, `FieldNpcTests.죽은_NPC는_시야에서_빠지고_리스폰하면_다시_들어온다`).

### 19.3.6 플레이어가 맞는다: 사망은 저장되는 상태다

반격이 들어오면 `PlayerState.ApplyDamage`가 HP를 깎는다.

```csharp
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
*`FieldServer/World/PlayerState.cs:154-171`*

- 이미 죽어 있으면 0을 돌려주고 `died`는 false다. **죽은 사람은 다시 죽지 않는다.** 그래서 죽은 뒤에 도착한 반격이 사망 패킷을 두 번 만들지 않는다(`PlayerDeathTests.죽어_있으면_이동_입력도_회복도_받지_않는다`).
- 방어 버프의 감소는 여기서 적용된다(`CombatFormula.Reduce`). 깎이는 양은 `Math.Min(Hp, reduced)`로 남은 HP까지만이다.
- HP가 0이 되면 `DeadAtUnixMs`에 **지금의 벽시계 시각**(Unix ms)을 기록하고 이동 입력을 0으로 만든다.

사망 여부를 어떻게 표현하는지가 설계의 핵심이다.

```csharp
    /// <summary>사망 시각(Unix ms). 0이면 살아 있다. 이 값이 그대로 저장된다.</summary>
    public long DeadAtUnixMs { get; private set; } = runtime.DeadAtUnixMs;
    public bool Dead => DeadAtUnixMs > 0;
```
*`FieldServer/World/PlayerState.cs:55-57`*

`Dead`는 `Hp == 0`이 아니라 **`DeadAtUnixMs > 0`** 이다. 앞서 본 `_hpRestored` 규칙과 같은 뿌리다. `Hp` 컬럼은 마이그레이션이 기본값 0으로 채운다. 그런데 `Hp == 0`을 사망으로 읽으면 **이미 있던 모든 캐릭터가 죽은 채로 입장**한다. 사망을 별도 컬럼으로 두면 "HP가 0이고 사망 시각이 없다 = 한 번도 저장한 적이 없다 → 만피로 시작"이라는 판정이 자연스럽게 선다. 벽시계 시각을 쓰는 이유는 이 값이 **저장되어 프로세스 재시작을 건너기** 때문이다. 단조 시계(`GetTimestamp`)의 값은 프로세스가 바뀌면 의미가 없다. 반면 쿨다운처럼 메모리에서만 쓰는 시간은 단조 시계를 쓴다.

죽은 뒤에는 모든 입력 경로가 닫힌다. `SetInput`은 `Dead`면 거절하고(12장), `AttackNpcAsync`는 `player.Dead`면 돌아가고, `AcceptSkill`도 `player.Dead`면 실패하며, `Heal`은 0을 돌려준다. 채널 변경도 `Busy`다. **죽음은 한 곳의 플래그지만 막아야 할 입구가 여럿이라, 각 입구가 자기 자리에서 `Dead`를 확인한다.** 이 구조의 약점은 새 입구를 만들 때 확인을 빠뜨리기 쉽다는 것이다.

사망의 후속 처리는 `OnPlayerDied`다.

```csharp
    // 사망은 같은 맵 전체에 알리고 즉시 저장한다. 저장이 늦으면 "죽자마자 재접속"으로 사망을 지울 수 있다.
    private void OnPlayerDied(PlayerState player, long killerNpcId)
    {
        foreach (var viewer in ViewersOf(player))
            QueuePublic(viewer, new PlayerDied { CharacterId = player.Admission.CharacterId, KillerNpcId = killerNpcId, ReviveWaitMs = (int)ReviveWait.TotalMilliseconds }, PacketId.PlayerDied);
        _logger.LogInformation("Player died. Character={CharacterId} Npc={NpcId}", player.Admission.CharacterId, killerNpcId);
        gameLog?.Enqueue(GameEventType.Death, player.Admission.AccountId, player.Admission.CharacterId, killerNpcId);
        player.RequestUrgentSave();
        if (player.TryBeginSave(out var save)) BeginPeriodicSave(player, save, CancellationToken.None);
    }
```
*`FieldServer/World/FieldRuntime.cs:289-298`*

```mermaid
sequenceDiagram
  autonumber
  participant L as Field 루프
  participant V as 시야 안의 클라이언트들
  participant S as 저장 흐름(Save 레인)
  participant D as DBWorker
  L->>L: Retaliate → ApplyDamage 로 HP 0
  Note over L: DeadAtUnixMs = 지금(벽시계)<br/>입력 방향 0
  L->>V: PlayerDied(CharacterId, KillerNpcId, ReviveWaitMs)
  L->>L: 게임 로그 death 줄 큐잉
  L->>S: RequestUrgentSave + TryBeginSave
  S->>D: save(Hp=0, DeadAtUnixMs, ExpectedVersion)
  D-->>S: 새 StateVersion
  Note over L,S: 저장이 이미 진행 중이었다면<br/>끝나는 즉시 한 번 더 저장한다
```

- `PlayerDied`는 `ViewersOf(player)`에게 보낸다. **시야 안에 이 캐릭터가 있는 세션과 본인**이다. 코드 위 주석과 문서는 "같은 맵 전체"라고 쓰지만, AOI가 들어온 뒤로 실제 대상은 시야 안으로 좁아졌다(19.6의 불일치 목록). 본인은 시야와 무관하게 항상 받는다. 자기 사망은 화면 밖에서도 알아야 하기 때문이다.
- `ReviveWaitMs`는 서버 설정 `ReviveWaitSeconds`(기본 5초)다. 클라이언트는 이 값으로 "N초 후 R 키로 부활"을 표시하지만 **판정은 서버가 한다**(19.3.7).
- **즉시 저장하는 이유.** 사망을 주기 저장(5초)에만 맡기면 "죽고 4초 안에 프로세스를 끄는" 창이 남는다. 그 창에서 서버가 죽거나 사용자가 접속을 끊어 사망 기록이 날아가면 죽음에 의미가 없다.
- **`TryBeginSave`가 실패하면?** 이미 저장이 진행 중(`Saving`)이면 새 저장을 시작하지 못한다. 그때를 위해 `RequestUrgentSave`가 "끝나면 한 번 더"라는 표시를 남기고, 진행 중이던 저장이 끝나는 자리가 이를 이어받는다.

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

마지막 줄이 그 이음새다. 주석의 말대로 "주기 저장 도중 사망·부활했다면 그 결과는 앞 저장에 없으므로 바로 최신 상태를 한 번 더" 보낸다. 긴급 저장이 실패해도(`SaveFailed`) 다음 주기 저장이 같은 상태를 다시 보내므로 영구 유실은 아니다. 주기 저장은 `Dirty` 여부와 무관하게 5초마다 현재 상태를 보내기 때문이다.

저장 내용에는 `Hp`와 `DeadAtUnixMs`가 들어 있다(`PlayerState.CreateSave`). DBWorker가 이를 `CharacterRuntime`에 `UPDATE`할 때는 `OwnerEpoch`와 `StateVersion`이 맞아야 하고 lease가 유효해야 한다(18·27장). 재접속하면 이 값이 `RuntimeData`로 돌아와 `PlayerState`가 **죽은 채로** 만들어진다(`PlayerDeathTests.저장값에_HP와_사망_시각이_들어가고_재접속해도_사망_상태가_이어진다`). 로그아웃으로 사망을 지우는 길이 없다. 로그아웃 때의 최종 저장(`SaveAndReleaseAsync`)도 같은 `CreateSave`를 쓰기 때문이다.

그리고 이 저장은 **`Character`의 경험치·골드를 건드리지 않는다.** 저장 SQL은 `CharacterRuntime`의 맵·좌표·HP·사망 시각·버전·lease만 갱신하고, 경험치·레벨·골드는 보상 트랜잭션과 경제 트랜잭션만 쓴다. 쓰는 주체가 갈려 있으니 늦게 도착한 주기 저장이 방금 지급된 보상을 낡은 값으로 덮어쓰는 일이 구조적으로 없다.

---

### 19.3.7 부활: 대기 시간은 서버가 잰다

죽은 캐릭터는 스스로 살아나지 않는다. 클라이언트가 `ReviveRequest`(빈 패킷)를 보내야 하고, 서버가 대기 시간이 지났는지 판정한다. 자동 부활로 만들지 않은 이유는 서버가 플레이어의 준비 상태를 모른 채 위치를 옮기지 않게 하려는 것이다. 요청 방식이면 판정은 서버가 쥔 채 **시점만** 플레이어가 고른다.

```csharp
    private async Task ReviveAsync(string admissionId, PlayerState player, CancellationToken token)
    {
        var revived = await OnLoopAsync<(ReviveResult Result, bool Accepted)>(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player || !player.Dead) return (ReviveResult.NotDead, false);
            var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
            if (!player.ReviveReady(ReviveWait, now)) return (ReviveResult.TooEarly, false);

            var (x, y) = SpawnOf(player.MapId);
            player.Revive(x, y);
            _world.Reposition(player);
            foreach (var viewer in ViewersOf(player))
                QueuePublic(viewer, new PlayerRevived { Result = (short)ReviveResult.None, CharacterId = player.Admission.CharacterId, Hp = player.Hp, X = player.X, Y = player.Y }, PacketId.PlayerRevived);
            QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            return (ReviveResult.None, true);
        }, token);
```
*`FieldServer/World/FieldRuntime.cs:421-436`*

- 판정은 전부 `OnLoopAsync` 안이다. 죽어 있지 않으면 `NotDead`, 대기 시간이 안 지났으면 `TooEarly`를 **본인에게만** 돌려준다. 같은 요청을 두 번 보내도 두 번째는 이미 살아 있으므로 `NotDead`가 된다. 중복 부활이 없다.
- 통과하면 `PlayerState.Revive`가 상태를 되돌린다. 이어서 `SpawnOf`가 맵의 스폰 좌표를 정하고 `_world.Reposition`이 공간 격자(16장)에 새 위치를 알린다.
- 부활도 **긴급 저장**한다(`Accepted` 분기). 사망만 저장하고 부활을 저장하지 않으면 부활 직후 프로세스가 죽었을 때 다시 시체로 돌아온다.
- 결과는 두 갈래로 간다. 시야 안 모두에게는 `PlayerRevived`(새 위치·HP)가, 본인에게는 `CharacterProgress`가 간다.

```csharp
    /// <summary>부활을 받아 줄 수 있는 시각인지. 죽은 뒤 <paramref name="wait"/>가 지나야 한다.</summary>
    public bool ReviveReady(TimeSpan wait, long nowUnixMs) => Dead && nowUnixMs - DeadAtUnixMs >= (long)wait.TotalMilliseconds;

    public int ReviveRemainMs(TimeSpan wait, long nowUnixMs) => Dead ? (int)Math.Max(0, (long)wait.TotalMilliseconds - (nowUnixMs - DeadAtUnixMs)) : 0;

    public void Revive(float x, float y)
    {
        DeadAtUnixMs = 0;
        _statsDirty = true;
        _hp = MaxHp;
        _buffs.Clear();
        Touch();
        MoveTo(x, y);
    }
```
*`FieldServer/World/PlayerState.cs:183-196`*

`ReviveReady`는 `now - DeadAtUnixMs >= wait`이다. 사망 시각이 **저장**되므로 로그아웃과 재접속으로 대기 시간이 초기화되지 않는다. `Revive`는 사망 시각을 0으로 지우고, 능력치를 다시 합산하게 표시하고, HP를 최대로 채우고, **버프를 모두 지운다**(`_buffs.Clear()`). 사망의 대가가 이 버프 손실과 스폰 지점 이동, 5초 대기가 전부라는 점은 19.6에서 다시 짚는다.

```mermaid
stateDiagram-v2
  [*] --> 생존: 입장 시 저장된 사망 시각이 0
  [*] --> 사망: 입장 시 저장된 사망 시각이 0보다 큼
  생존 --> 사망: HP 0 · PlayerDied · 긴급 저장
  사망 --> 사망: 부활 요청이 대기 시간 전이면 TooEarly
  사망 --> 생존: 부활 요청이 대기 시간 후면 만피 · 스폰 이동 · 긴급 저장
  생존 --> 생존: 부활 요청은 NotDead
```

**알아 둘 점 두 가지.** 첫째, 대기 시간은 서버 **벽시계**로 잰다. 시계가 갑자기 앞뒤로 움직이거나, 사망한 Field와 부활을 받는 Field의 시계가 다르면 대기가 짧아지거나 길어진다(판정이 DB 시각이 아니다). 5초짜리 대기에서는 영향이 작지만 길게 늘리면 문제가 된다. 둘째, `TestClient`는 사망 화면을 **`PlayerDied` 패킷을 받았을 때만** 띄운다(`_dead = true`는 `FieldScene.cs`의 `GatewayEventType.PlayerDied` 처리 한 곳뿐이다). 죽은 채로 로그아웃했다가 재접속하면 서버는 `Dead = true`로 입력을 전부 거절하지만, 클라이언트는 `EntityEnter`의 `Dead` 값을 `_dead`에 옮기지 않으므로 사망 화면도 R 키 처리도 나타나지 않는다. 코드에서 도출한 것이며 직접 재현하지는 않았다.

### 19.3.8 처치 보상: Field가 요청을 만든다

NPC가 쓰러지면(`Kill`이 돌아오면) 보상 요청을 만든다. Field가 하는 일은 **무엇을 줄지 정하는 것**이고, 실제로 쓰는 것은 DBWorker다.

```csharp
    private async Task GrantKillRewardAsync(string admissionId, PlayerState player, Kill kill, CancellationToken token)
    {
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
```
*`FieldServer/World/FieldRuntime.cs:304-322`*

함수 위의 주석은 "처치 보상은 DBWorker에 한 트랜잭션으로 요청한다. `RequestId`는 처치마다 하나로 정해지므로 같은 시체에 대한 두 번째 요청은 영수증이 그대로 재생되어 보상이 두 번 들어가지 않는다"고 적었다. 한 줄씩 보자.

- **드롭 굴림은 Field가 한다.** `RollDrops`는 드롭 표의 각 줄을 **독립적으로** 굴린다(한 번 처치에 여러 종류가 같이 나올 수 있다). 난수는 `Random.Shared`이고, 결과만 요청에 담긴다.

```csharp
    /// <summary>드롭 표의 각 줄을 독립적으로 굴린다. 한 번의 처치에서 여러 종류가 같이 나올 수 있다.</summary>
    public int[] RollDrops(int npcTypeId, Random random)
    {
        if (!_drops.TryGetValue(npcTypeId, out var entries)) return [];
        return entries.Where(entry => random.Next(1000) < entry.Permille).Select(entry => entry.ItemCode).ToArray();
    }
```
*`FieldServer/World/NpcTypeCatalog.cs:31-36`*

`random.Next(1000) < entry.Permille`이므로 `Permille = 600`이면 60%, `1000`이면 반드시 나온다(`FieldNpcTests.드롭_확률이_1000이면_반드시_나오고_0인_표는_비어_있다`). 굴림을 처치 키로 시드하지 않은 이유는 문서가 설명한다. 시드하면 "저 NPC의 3번째 죽음은 항상 같은 것을 떨어뜨린다"가 되어 예측 가능해지기 때문이다. 멱등성은 영수증이 이미 보장하므로 예측 불가능 쪽을 택했다.

- **보상량은 Field의 `NpcType`에서 온다.** `Exp = kill.Type.ExpReward`, `Gold = kill.Type.GoldReward`. 클라이언트는 아무것도 말하지 않는다.
- **`OwnerId`와 `OwnerEpoch`** 는 이 Field가 이 캐릭터의 writer라는 증거다. DBWorker가 이 값으로 lease를 확인한다(19.3.9).
- **`PartyMemberIds`** 는 같은 Field에서 사거리 안에 있는 살아 있는 파티원이다. 19.3.13에서 본다.
- **`RequestId`** 가 멱등 키다. 어떻게 만드는지 보자.

```csharp
    /// <summary>처치 하나를 가리키는 32자리 멱등 키. 같은 writer lease 안의 같은 NPC 죽음이면 재시도해도 같은 값이다.</summary>
    public static string KillRequestId(int worldId, long npcId, long deathSequence)
        => KillRequestId(worldId, npcId, deathSequence, 0, 0);

    public static string KillRequestId(int worldId, long npcId, long deathSequence, long characterId, long ownerEpoch)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"kill:{worldId}:{npcId}:{deathSequence}:{characterId}:{ownerEpoch}")).AsSpan(0, 16)).ToLowerInvariant();
```
*`FieldServer/World/FieldRuntime.cs:411-417`*

`kill:{월드}:{NPC}:{몇 번째 죽음}:{처치자}:{lease 세대}`를 SHA-256으로 접어 앞 16바이트를 16진수 32자로 쓴다. 32자로 맞춘 이유는 기존 `OperationReceipt.RequestId`가 `CHAR(32)`이고 검증이 `Guid.TryParseExact(id, "N")`이기 때문이다. 새 키 형식 때문에 표와 검증을 바꾸는 대신 **캐릭터 생성·삭제·장비 변경이 쓰던 영수증 구조를 그대로** 재사용했다(8장). `DeathSequence`가 "이 NPC의 n번째 죽음"을 가리키므로, 같은 NPC가 리스폰해서 다시 죽으면 키가 달라져 새 보상이 된다(`ProgressionTests.처치_멱등키는_같은_죽음이면_같고_다음_죽음이면_다르다`).

> **문서와 다른 점.** [전투와 성장 시스템](../../docs/combat-system.md)은 키를 `kill:{world}:{npc}:{seq}` 셋으로 설명하지만 코드는 **처치자와 lease 세대까지 다섯 요소**를 넣는다. 세 요소짜리 오버로드(`KillRequestId(worldId, npcId, deathSequence)`)는 남아 있으나 쓰는 곳은 테스트와 `ImplementationChecks`뿐이다. 처치자를 키에 넣으면 "같은 시체를 서로 다른 두 캐릭터가 요청해도 따로 지급된다"는 뜻이 되므로, **같은 시체의 이중 보상을 막는 것은 키가 아니라 루프에서의 `TakeDamage` 반환값(0)** 이다(19.5.3). 영수증은 같은 캐릭터의 같은 요청이 반복될 때를 막는 두 번째 방어선이다.

보낸 뒤의 처리는 이렇게 시작한다.

```csharp
        if (reward.Result != 0 || reward.Data is null)
        {
            _logger.LogWarning("Kill reward failed. Character={CharacterId} Npc={NpcId} Result={Result}", player.Admission.CharacterId, kill.NpcId, reward.Result);
            return;
        }

        player.Anomalies.RecordKill(_time.GetTimestamp());
        // NPC 종류는 Field만 안다. DBWorker는 자기가 확실히 아는 것(레벨업·아이템·재화)만 남긴다.
        gameLog?.Enqueue(GameEventType.NpcKill, player.Admission.AccountId, player.Admission.CharacterId,
            kill.Type.NpcTypeId, kill.Type.ExpReward, kill.Type.GoldReward);
        var granted = reward.Data.GrantedItemCodes.Count > 0;
        // 아이템이 실제로 들어갔을 때만 인벤토리를 다시 읽는다. 경험치·골드만 얻은 처치는 DB 왕복이 한 번뿐이다.
        var equipment = granted ? await _dbWorker.LoadEquipmentAsync(_options.WorldId, player.Admission.CharacterId, token) : null;
```
*`FieldServer/World/FieldRuntime.cs:324-336`*

실패하면 경고 로그 한 줄을 남기고 **그대로 돌아간다.** 재시도도, 대기열도, 보상 보관도 없다. NPC는 이미 죽었고 화면에서도 사라졌는데 보상은 없는 상황이 이렇게 생긴다. 이 약점은 19.5에서 자세히 본다. 성공했다면 이상 신호 카운터(`RecordKill`)와 게임 로그 `npc_kill`을 남기고, 아이템이 실제로 들어갔을 때만 인벤토리를 DB에서 다시 읽는다. 경험치·골드만 얻은 처치는 보상 한 번으로 끝난다.

> 한 가지 걸린다. `RecordKill`은 `AnomalyWatch`의 `Queue`를 만지는데, 이 줄은 `await`로 DB를 기다린 **뒤**에 실행되므로 루프 스레드가 아니라 스레드 풀에서 돈다. `AnomalyWatch`는 "루프 스레드에서만 만진다"고 선언한 클래스다. [13장](../part4-field/ch13-player-world-model.md)에서도 지적한 문제이며 같은 플레이어의 보상이 겹쳐 완료될 때 큐가 깨질 수 있다.

### 19.3.9 DBWorker의 한 트랜잭션

여기가 이 장의 심장이다. 경험치·레벨·골드·아이템·퀘스트·스킬이 **한꺼번에 반영되거나, 하나도 반영되지 않는다.** 시퀀스로 보면 이렇다.

![Field가 보상 요청을 큐에 넣고 DBWorker가 영수증 확인부터 커밋까지 한 트랜잭션으로 처리한 뒤 결과를 돌려주는 열한 단계](../images/ch19-reward-sequence.svg)

**왜 한 트랜잭션인가.** 경험치·레벨·골드·아이템이 따로 커밋되면 중간 실패가 곧 사고다. 아이템만 들어가고 경험치가 안 들어가면 유실이고, 경험치가 들어간 채로 같은 요청이 다시 아이템을 넣으면 **복사**다. 게임 경제에서 멱등성은 곧 아이템 복사 방지다. 그래서 "받을 수 있는 모든 것"을 하나의 `BEGIN … COMMIT`에 넣었다.

`CombatRepository.RewardAsync`는 재시도 래퍼만 감싼 얇은 함수이고, 진짜 일은 `RewardAttemptAsync`가 한다. 차례로 읽는다.

**① 입력 검증과 정적 자료 읽기.**

```csharp
        if (!ValidRequestId(request.RequestId) || request.CharacterId <= 0 || !ValidOwner(request.OwnerId) || request.OwnerEpoch <= 0
            || request.Exp < 0 || request.Gold < 0 || request.ItemCodes.Count > CombatRewardRequest.MaxItemCodes
            || request.PartyMemberIds.Count > 8 || request.PartyMemberIds.Contains(request.CharacterId)
            || request.PartyMemberIds.Distinct().Count() != request.PartyMemberIds.Count)
            return Fail<CombatRewardData>(CharacterServiceResult.InvalidRequest, request.RequestId);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            // 레벨 곡선·아이템 정의·스킬 정의는 Master DB의 정적 자료다. Game 트랜잭션 밖에서 먼저 읽는다.
            var levels = await LevelCurveAsync(token);
            var stacks = await StackLimitsAsync(token);
            var skills = await ClassSkillsAsync(request.ClassCode, token);
            // 퀘스트 정의도 Master DB의 정적 자료다. 진행도 갱신은 아래 Game 트랜잭션 안에서 함께 한다.
            var questDefinitions = request.NpcTypeId > 0 ? await quests.DefinitionsAsync(token) : [];
```
*`DBWorkerServer/CombatRepository.cs:83-96`*

- 요청 ID는 32자리 16진수여야 하고, 경험치·골드는 음수일 수 없고, 아이템은 **8개 이하**, 파티원도 8명 이하이며 처치자 자신이나 중복이 들어 있으면 안 된다. **내부 서버가 보낸 값도 검증한다**(10장의 원칙이다).
- `DatabaseWriteGate`는 SQLite일 때만 쓰기를 한 줄로 세운다. MySQL·PostgreSQL에서는 아무것도 하지 않는다.
- **레벨 곡선·아이템 스택 상한·스킬 정의·퀘스트 정의는 Game 트랜잭션을 열기 _전에_ Master DB에서 읽는다.** 두 DB에 걸친 트랜잭션은 만들 수 없기 때문이다. 이 자료들은 운영 중 바뀌지 않는 정적 참조 자료라 트랜잭션 밖에서 읽어도 안전하다.
- 다만 이 읽기는 **처치마다** 네 번 일어난다(`LevelCurveAsync` 등은 캐시 없이 매번 Master에 연다). 정적 자료이니 캐시하면 처치당 DB 왕복이 줄 것이다. 측정하지는 않았다.

**② 영수증.** 트랜잭션을 열자마자 영수증부터 본다.

```csharp
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<CombatRewardData>(connection, transaction, request.RequestId, "combat-reward", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "combat-reward", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<CombatRewardData>(CharacterServiceResult.DatabaseFailure, request.RequestId); }
```
*`DBWorkerServer/CombatRepository.cs:98-104`*

```mermaid
flowchart TD
  A["RewardAsync 도착"] --> B{"입력 검증 통과"}
  B -->|"아니오"| X1["InvalidRequest"]
  B -->|"예"| C["Game 트랜잭션 시작"]
  C --> D{"같은 RequestId의<br/>영수증이 있는가"}
  D -->|"있고 지문이 같다"| R["저장된 응답을 그대로 재생<br/>아무것도 쓰지 않는다"]
  D -->|"있고 지문이 다르다"| X2["RequestConflict"]
  D -->|"없다"| E{"영수증 예약 INSERT"}
  E -->|"중복 키"| X3["DatabaseFailure<br/>호출 쪽이 최대 3번 재시도"]
  E -->|"성공"| F{"lease 확인 통과"}
  F -->|"아니오"| X4["롤백 후 OwnershipMismatch"]
  F -->|"예"| G["경험치 레벨 골드 아이템 퀘스트 스킬 쓰기"]
  G --> H["영수증 완료 후 커밋"]
```

- `ReceiptAsync`는 같은 `RequestId`가 있으면 **요청 지문**(`PayloadHash`, 요청 전체를 JSON으로 만들어 SHA-256)을 비교한다. 같으면 저장된 응답을 그대로 돌려주고 **아무것도 쓰지 않는다.** 다르면 `RequestConflict`다. 지문에는 드롭 아이템 목록도 들어 있으므로, 같은 처치를 다른 드롭으로 다시 요청하면 거절된다.
- 없으면 **예약**부터 한다. `OperationReceipt`에 빈 응답으로 한 줄을 먼저 넣고(`ResponseJson = ''`, `CompletedAtUnixMs = 0`), 같은 키가 동시에 들어오면 둘째는 중복 키 오류를 받아 `DatabaseFailure`가 된다. `RetryDatabaseFailureAsync`가 20ms부터 늘려 가며 최대 3번 재시도하고, 재시도에서는 그 사이 커밋된 영수증이 보여 재생된다.
- 이 영수증 구조는 8장의 캐릭터 생성, 장비 변경과 같다. 완료된 영수증은 14일 뒤 정리한다([단일 writer와 일관성](../../docs/single-writer-and-consistency.md)).

**③ lease 확인.**

```csharp
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var progress = await ProgressAsync(connection, transaction, request, now, token);
            if (progress is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<CombatRewardData>(CharacterServiceResult.OwnershipMismatch, request.RequestId);
            }
```
*`DBWorkerServer/CombatRepository.cs:106-112`*

```csharp
    /// <summary>lease를 쥔 소유자에게만 현재 레벨·경험치·골드를 돌려준다. 아니면 null이다.</summary>
    private async Task<(int Level, long Exp, long Gold)?> ProgressAsync(DbConnection connection, DbTransaction transaction, CombatRewardRequest request, long now, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Character.Level,Character.Exp,Character.Gold FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now");
        Add(command, "@id", request.CharacterId); Add(command, "@owner", request.OwnerId);
        Add(command, "@epoch", request.OwnerEpoch); Add(command, "@now", now);
```
*`DBWorkerServer/CombatRepository.cs:305-312`*

`ProgressAsync`의 `WHERE` 절이 핵심이다. `OwnerId`, `OwnerEpoch`가 모두 맞고 **lease가 아직 만료되지 않았을 때만**(`LeaseExpiresAtUnixMs >= @now`) 현재 레벨·경험치·골드를 돌려준다. 시각 `@now`는 서버 시계가 아니라 **DB의 시각**이다. 같은 캐릭터를 다른 Field가 이미 쥐고 있으면(펜싱 토큰 `OwnerEpoch`가 다르다) 이 쿼리가 비고 `OwnershipMismatch`로 롤백된다. 늦게 도착한 낡은 Field의 요청이 새 주인의 상태를 덮지 못한다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)).

**④ 경험치와 레벨업.**

```csharp
            var (level, exp, gold) = progress.Value;
            // 파티가 있으면 경험치를 인원수로 나눈다. 나머지는 처치자가 갖는다.
            // 골드와 아이템은 나누지 않는다 — 아이템을 나누면 그 자리가 곧 복사 버그의 통로가 된다.
            var share = request.PartyMemberIds.Count == 0 ? request.Exp : request.Exp / (request.PartyMemberIds.Count + 1);
            var ownExp = request.Exp - share * request.PartyMemberIds.Count;
            exp += ownExp;
            gold += request.Gold;
            var startLevel = level;
            // 경험치가 여러 레벨을 한 번에 넘길 수 있으므로 더 이상 넘지 못할 때까지 반복한다.
            while (levels.TryGetValue(level, out var need) && need > 0 && exp >= need) { exp -= need; level++; }

            await ExecuteAsync(connection, transaction, "UPDATE Character SET Exp=@exp,Level=@level,Gold=@gold WHERE CharacterId=@id", token,
                ("@exp", exp), ("@level", level), ("@gold", gold), ("@id", request.CharacterId));
```
*`DBWorkerServer/CombatRepository.cs:114-126`*

여기서 쓰는 `exp`, `gold`는 **Field 메모리의 값이 아니라 같은 트랜잭션 안에서 방금 읽은 DB 값**이다. 읽고 더하고 쓰는 사이에 다른 트랜잭션이 끼어들 수 없는 것(`Serializable`, [28장](../part6-concurrency/ch28-transaction-idempotency.md))이 "읽기-계산-쓰기" 패턴을 안전하게 만든다. 레벨업은 `while` 한 줄이다(19.3.10에서 따로 본다). 경험치를 나눠 갖는 파티 계산도 여기 있다(19.3.13).

**⑤ 아이템.**

```csharp
            var granted = new List<int>();
            var inventoryFull = false;
            var owned = await InventoryCountAsync(connection, transaction, request.CharacterId, token);
            foreach (var code in request.ItemCodes)
            {
                if (!stacks.TryGetValue(code, out var maxStack)) continue;
                if (await TryStackAsync(connection, transaction, request.CharacterId, code, maxStack, token)) { granted.Add(code); continue; }
                if (owned >= options.InventoryCapacity) { inventoryFull = true; continue; }
                await ExecuteAsync(connection, transaction, "INSERT INTO CharacterItem (CharacterId,Code,Quantity) VALUES (@id,@code,1)", token,
                    ("@id", request.CharacterId), ("@code", code));
                owned++;
                granted.Add(code);
            }
```
*`DBWorkerServer/CombatRepository.cs:151-163`*

- `stacks`에 없는 아이템 코드는 조용히 건너뛴다(`NpcDrop`에 외래 키가 있어 정상 데이터에서는 일어나지 않는다).
- 스택 가능한 아이템이면 `TryStackAsync`가 여유 있는 기존 칸의 `Quantity`를 올린다. 올릴 칸이 없으면 새 행을 넣는데, **인벤토리 칸 수가 상한(`InventoryCapacity`, 기본 64)이면 지급하지 못한다.**
- 가득 찼을 때 못 받은 아이템은 **버려진다.** 바닥에 떨어뜨리거나 우편으로 보내지 않는다. 응답의 `InventoryFull = true`가 그 사실을 알리고 클라이언트가 "인벤토리가 가득 차 아이템을 놓쳤습니다"를 띄운다. 바닥 아이템은 소유권·수명·습득 패킷이 모두 새 시스템이라 범위 밖으로 뒀다(21장).

**⑥ 퀘스트와 스킬.**

```csharp
            // 퀘스트 진행도를 같은 트랜잭션에서 올린다. 이미 열려 있는 트랜잭션이라 왕복이 늘지 않는다.
            if (request.NpcTypeId > 0)
                await quests.AdvanceKillProgressAsync(connection, transaction, request.CharacterId, request.NpcTypeId, questDefinitions, token);

            // 레벨업으로 새로 조건을 만족한 스킬은 그 자리에서 습득한다. 이미 배운 스킬은 PRIMARY KEY가 막는다.
            var learned = new List<int>();
            foreach (var skill in skills.Where(skill => skill.RequiredLevel > startLevel && skill.RequiredLevel <= level))
            {
                await ExecuteAsync(connection, transaction,
                    "INSERT INTO CharacterSkill (CharacterId,SkillId,SkillLevel,LearnedAtUnixMs) SELECT @id,@skill,1,@now WHERE NOT EXISTS (SELECT 1 FROM CharacterSkill WHERE CharacterId=@id AND SkillId=@skill)", token,
                    ("@id", request.CharacterId), ("@skill", skill.SkillId), ("@now", now));
                learned.Add(skill.SkillId);
            }
```
*`DBWorkerServer/CombatRepository.cs:165-177`*

퀘스트 진행도(예: "슬라임 3마리")를 **같은 트랜잭션**에서 올린다. 따로 올리면 보상과 진행도가 어긋난다(22장). 스킬은 레벨이 오르며 `RequiredLevel`이 `(이전 레벨, 새 레벨]` 구간에 든 것을 습득한다. `INSERT … WHERE NOT EXISTS`라서 이미 배운 스킬이어도 안전하다. 이 습득은 **처치자만** 한다(19.3.13의 약점).

**⑦ 영수증 완료와 커밋.**

```csharp
            var response = Ok(new CombatRewardData
            {
                Level = level,
                Exp = exp,
                NeedExp = levels.TryGetValue(level, out var nextNeed) ? nextNeed : 0,
                Gold = gold,
                LeveledUp = level > startLevel,
                GrantedItemCodes = granted,
                InventoryFull = inventoryFull,
                LearnedSkillIds = learned,
                PartyRewards = partyRewards,
            }, request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);
            // 로그와 랭킹은 커밋이 끝난 뒤에만 건드린다. 롤백된 트랜잭션의 보상이 남으면 정산과 순위가 어긋난다.
            LogReward(request, response.Data!, startLevel, now);
            ranking?.Record(request.CharacterId, level, killDelta: 1);
            foreach (var member in partyRewards) ranking?.Record(member.CharacterId, member.Level, killDelta: 0);
            return response;
```
*`DBWorkerServer/CombatRepository.cs:179-197`*

- **응답을 영수증에 저장한 뒤에** 커밋한다(`CompleteReceiptAsync`). 영수증과 보상이 같은 트랜잭션에 있으므로 "보상은 커밋됐는데 영수증이 없는" 상태나 그 반대는 존재하지 않는다. 영수증에 응답까지 있어서 재생이 가능하다.
- **로그와 랭킹은 커밋 뒤에만** 건드린다. 롤백된 트랜잭션의 보상이 로그나 순위에 남으면 정산이 어긋난다. 재생 경로(②에서 `return existing`)는 이 줄에 닿지 않으므로 **재생된 보상이 로그에 두 번 남지 않는다.**
- 커밋 자체가 예외를 던지면 바깥 `catch`가 `FailFromDatabase`로 `DatabaseFailure`를 돌려주고, 호출 쪽 재시도가 영수증을 보고 재생한다. 커밋이 실제로는 성공했더라도 같은 결과가 된다.

**알아 둘 점.** `CompleteReceiptAsync`는 완료 시각을 `DateTimeOffset.UtcNow`로 쓰고(DB 시각이 아니다) 영수증 정리 기준은 이 값이다. 14일 보존에서 몇 초 차이는 문제가 아니지만, 이 파일에서 시각의 출처가 둘(DB, 프로세스)이라는 점은 기억해 둘 만하다.

### 19.3.10 레벨업과 성장 곡선

레벨업은 `while` 한 줄이다.

```csharp
            // 경험치가 여러 레벨을 한 번에 넘길 수 있으므로 더 이상 넘지 못할 때까지 반복한다.
            while (levels.TryGetValue(level, out var need) && need > 0 && exp >= need) { exp -= need; level++; }
```
*`DBWorkerServer/CombatRepository.cs:122-123`*

`LevelExp`는 **누적 표가 아니라 구간 표**다. `NeedExp(n)`은 "n레벨에서 n+1레벨로 가는 데 필요한 양"이다. 경험치가 충분하면 빼고 레벨을 올리기를 반복한다. 반복 조건의 세 가지가 이 줄의 뜻이다.

1. **`levels.TryGetValue(level, out var need)`** 표에 그 레벨이 없으면 멈춘다.
2. **`need > 0`** `NeedExp = 0`은 최고 레벨이다. 10레벨의 `NeedExp`가 0이므로 거기서 레벨은 더 오르지 않고, 남은 경험치는 **그대로 쌓이기만 한다**(상한이 없다).
3. **`exp >= need`** 남은 경험치가 충분하면 계속 오른다. 한 번에 여러 레벨을 오를 수 있다.

예를 들어(표 값에서 도출) 1레벨에 99 경험치를 가진 전사가 슬라임(25)을 잡으면 124가 되어 2레벨(24)이 된다. 1레벨 전사가 오우거 군주(600)를 잡으면 `600 → 500(2레벨) → 260(3레벨, 430 미만이라 멈춤)`으로 한 번에 두 레벨을 오른다.

![레벨 1~9의 다음 레벨까지 필요한 경험치 막대와 누적 경험치, 슬라임·들개·박쥐 처치 수 표](../images/ch19-level-curve.svg)

곡선의 모양은 이렇다. 필요량이 100, 240, 430, 680, 1000, …, 3200으로 레벨마다 늘고, 1레벨에서 10레벨까지 누적 11,450이 필요하다. 슬라임(25)만 잡는다면 1→2레벨에 4마리, 9→10레벨에 128마리다. **서로 다른 직업이 곡선 하나를 공유한다**(`LevelExp`에는 직업 열이 없다). 몬스터와 레벨 차이에 따른 보정도 없어서, 10레벨 전사가 슬라임을 잡아도 25가 그대로 들어간다. 설계 판단이 아니라 "공식이 들어갈 자리만 만든다"는 이 시스템의 범위가 만든 모양이다.

레벨업이 일어나면 **Field가 받아 적는다.** `PlayerState.ApplyReward`가 레벨·경험치·골드를 DB가 돌려준 값으로 덮어쓰고, 레벨이 바뀌었으면 능력치를 다시 합산하게 표시하고 HP를 가득 채운다. 죽어 있는 동안 받은 보상으로는 되살아나지 않는다(`ProgressionTests.죽은_채로_보상을_받아도_되살아나지는_않는다`).

```csharp
    /// <summary>보상 결과를 그대로 반영한다. 레벨업이면 최대 HP가 오르고 가득 채운다.</summary>
    public void ApplyReward(CombatRewardData reward)
    {
        var leveled = reward.Level != Level;
        Level = reward.Level;
        Exp = reward.Exp;
        Gold = reward.Gold;
        foreach (var skillId in reward.LearnedSkillIds) _learnedSkills.Add(skillId);
        Touch();
        if (!leveled) return;
        _statsDirty = true;
        if (!Dead) _hp = MaxHp;
    }
```
*`FieldServer/World/PlayerState.cs:198-210`*

### 19.3.11 결과를 클라이언트로: 패킷과 화면

DBWorker의 응답이 돌아오면 Field는 **다시 루프로 들어가** 메모리를 갱신하고 패킷을 큐에 쌓는다.

```csharp
        var equipment = granted ? await _dbWorker.LoadEquipmentAsync(_options.WorldId, player.Admission.CharacterId, token) : null;

        await OnLoopAsync(() =>
        {
            if (!_world.TryGet(admissionId, out var current) || current != player) return 0;
            var leveledUp = reward.Data.LeveledUp;
            current.ApplyReward(reward.Data);
            if (equipment is { Result: 0, Data: not null })
            {
                current.ChangeEquipment(equipment.Data);
                QueuePublic(current, new EquipmentInventoryResponse { Result = 0, State = current.Equipment }, PacketId.EquipmentInventoryResponse);
            }

            foreach (var viewer in ViewersOfNpc(kill.NpcId, current))
            {
                QueuePublic(viewer, new NpcKilled
                {
                    NpcId = kill.NpcId,
                    KillerCharacterId = current.Admission.CharacterId,
                    Exp = kill.Type.ExpReward,
                    Gold = kill.Type.GoldReward,
                    ItemCodes = [.. reward.Data.GrantedItemCodes],
                    InventoryFull = reward.Data.InventoryFull,
                    RespawnMs = kill.Type.RespawnMs,
                }, PacketId.NpcKilled);
            }

            QueuePublic(current, current.Progress(), PacketId.CharacterProgress);
            // 레벨업으로 스킬을 배웠으면 새 목록을 그 자리에서 보낸다. 클라이언트가 다시 물어볼 필요가 없다.
            if (leveledUp) QueueSkillList(current);
            ApplyPartyRewards(reward.Data.PartyRewards);
            return 0;
        }, token);
    }
```
*`FieldServer/World/FieldRuntime.cs:336-369`*

- 루프에 들어오자마자 `_world.TryGet(admissionId)`와 `current != player`로 **그 사이 캐릭터가 나갔는지** 본다. 나갔다면 메모리 반영과 통지는 건너뛴다. DB에는 이미 보상이 있으므로 다음 입장 때 그대로 보인다.
- `ApplyReward`가 메모리를 DB 값에 맞춘다. **메모리가 DB를 앞서지 않는다.** 그래서 앞선 응답을 잃어버려 메모리가 낡았더라도, 다음 보상 응답이 DB의 누적 값을 돌려주면서 따라잡는다(19.5.2).
- 아이템이 들어갔으면 방금 다시 읽은 인벤토리로 `ChangeEquipment`를 하고 `EquipmentInventoryResponse`를 본인에게 보낸다.
- `NpcKilled`는 `ViewersOfNpc`에게, 곧 **이 NPC를 시야에 둔 세션과 처치자**에게 간다. `CharacterProgress`는 **처치자에게만** 간다. 남의 경험치·골드가 다른 플레이어에게 필요한 정보가 아니기 때문이다. 레벨업했으면 스킬 목록도 그 자리에서 보낸다. 클라이언트가 다시 물어볼 필요가 없다.

패킷의 모양은 이렇다.

```csharp
/// <summary>NPC가 죽었다. 같은 맵 전체에 보낸다. 보상 값은 처치자에게만 의미가 있다.</summary>
[MemoryPackable]
public partial class NpcKilled : PacketBase
{
    [MemoryPackOrder(3)] public long NpcId { get; set; }
    [MemoryPackOrder(4)] public long KillerCharacterId { get; set; }
    [MemoryPackOrder(5)] public int Exp { get; set; }
    [MemoryPackOrder(6)] public int Gold { get; set; }
    [MemoryPackOrder(7)] public int[] ItemCodes { get; set; } = [];
    /// <summary>인벤토리가 가득 차 드롭을 못 받았으면 true다.</summary>
    [MemoryPackOrder(8)] public bool InventoryFull { get; set; }
    [MemoryPackOrder(9)] public int RespawnMs { get; set; }
}
```
*`SharedProtocol/CombatPackets.cs:52-64`*

주석은 "같은 맵 전체"라고 쓰지만 실제 대상은 시야 안이다. 또 한 가지, **`Exp`·`Gold`·`ItemCodes`가 시야 안 모두에게 간다.** 주석은 "보상 값은 처치자에게만 의미가 있다"고 하지만 값 자체는 구경꾼에게도 도달한다. 클라이언트는 `KillerCharacterId`가 자기가 아니면 이 값을 무시할 뿐이므로, 서버가 숨기는 것이 아니라 클라이언트가 안 보여 주는 것이다. 다른 사람의 드롭을 알아도 이득은 없지만 정보 노출이라는 점은 사실이다.

Gateway는 이 패킷을 해석하지 않고 `FieldGameConnectionManager`의 **허용 목록**(`GatewayServer/Field/FieldGameConnectionManager.cs:188`)에 있는 ID만 클라이언트로 통과시킨다. 허용 목록에 새 패킷을 안 올리면 Field가 보내도 클라이언트에는 닿지 않는다.

`TestClient`는 이 패킷을 이렇게 쓴다. `CharacterProgress`가 오면 레벨이 오른 것을 감지해 레벨업 효과를 재생하고 값을 보관하며 HUD가 그대로 그린다(`EXP 24/100  골드 3  공격 10  방어 5` 같은 줄). `NpcKilled`가 오면 NPC를 시야 목록에서 지우고, **자기가 처치자일 때만** "처치! EXP +…, 골드 +…" 메시지를 띄운다(`FieldScene.cs`의 `GatewayEventType.NpcKilled` 처리).

화면에 뜨는 **피해 숫자**는 클라이언트가 계산하지 않는다. NPC·플레이어의 HP가 `EntityDelta`로 바뀐 것을 보고 그 **차이**를 그린다.

```csharp
    private void ObserveHealth(EntityDelta delta, float now)
    {
        foreach (var update in delta.Npcs)
            if (update.State is { } state && _vision.Npcs.TryGetValue(update.NpcId, out var npc))
            {
                _effects.Number(npc.Position, state.Hp - npc.Hp, now);
                if (state.Hp < npc.Hp) _effects.Play(Ctx, "fx_hit_spark", npc.Position, now);
            }
        foreach (var update in delta.Players)
            if (update.State is { } state && _vision.Players.TryGetValue(update.CharacterId, out var player))
                _effects.Number(update.CharacterId == _onlineEntry.CharacterId ? _worldPos : player.Position, state.Hp - player.Hp, now);
    }
```
*`TestClient/Scenes/FieldScene.cs:1111-1122`*

`state.Hp - npc.Hp`가 곧 표시되는 숫자다. 서버가 보낸 HP가 원본이고 숫자 연출은 그 파생물이다. 이 방식의 한계는 한 시야 갱신 주기(16장) 안에 여러 번 맞으면 숫자가 **합쳐져** 한 번에 뜬다는 것이다.

### 19.3.12 게임 로그 연동

전투는 BI(분석)용 게임 로그의 가장 큰 원천이다. 어느 서버가 무엇을 남기는지가 갈린다.

| 사건 | 남기는 곳 | 시점 | 내용(숫자 칸) |
| --- | --- | --- | --- |
| `death` | Field | `OnPlayerDied` | `IntA` = 죽인 NPC ID |
| `npc_kill` | Field | 보상 응답이 성공한 뒤 | NPC 종류, 경험치, 골드 |
| `level_up` | DBWorker | **커밋 뒤** | 새 레벨(올라간 레벨마다 한 줄, 파티는 `Detail = party`) |
| `item_gain` | DBWorker | 커밋 뒤 | 아이템 코드, 수량, 경로 `npc_drop` |
| `currency` | DBWorker | 커밋 뒤 | 변화량, 변동 뒤 잔액, 사유 `npc_kill` |

Field는 NPC 종류를 알고 DBWorker는 모르며, 반대로 실제로 오른 레벨·실제로 들어간 아이템·변동 뒤 잔액은 DBWorker만 확실히 안다. 그래서 **각자 확실히 아는 것만** 남긴다.

`CombatRepository.LogReward`가 이 줄들을 만든다. 이 로그는 **사본이지 원본이 아니다.** 재화·아이템의 실제 증감은 위의 DB 트랜잭션 안에서 확정되고, 로그 큐는 가득 차면 버린다(전투를 멈추지 않으려는 의식적인 선택, [게임 로그](../../docs/game-log.md) 3절). 정산을 이 표만으로 하면 안 된다. 그래서 `LogReward`는 커밋 뒤에만 호출되고, 재생된 보상은 이 함수에 닿지 않는다. 구조화 로그(`Player died`, `Kill reward failed`)는 장애 조사용이고 BI 로그와 목적이 다르다([32장](../part7-operations/ch32-observability.md)).

### 19.3.13 파티 경험치와 "마지막 타격자 독점"

이 시스템에는 **기여도**가 없다. 누가 얼마나 때렸는지 기록하는 곳이 어디에도 없고, 처치자는 마지막 타격을 넣은 한 사람이다. 서로 모르는 두 사람이 같은 NPC를 때려도 막타를 넣은 사람이 골드·아이템·퀘스트 진행도를 전부 가져간다.

다만 **경험치만은 파티가 있으면 나눈다.** 코드를 읽기 전에는 "파티 보상이 없다"고 생각하기 쉽지만 실제로는 구현되어 있고 조건이 까다롭다.

```csharp
    internal List<long> ExpShareTargets(PlayerState player)
    {
        if (player.PartyMemberIds.Count == 0) return [];
        var targets = new List<long>();
        foreach (var memberId in player.PartyMemberIds)
        {
            if (memberId == player.Admission.CharacterId) continue;
            if (!_world.TryGetByCharacter(memberId, out var member) || member.Dead || member.MapId != player.MapId) continue;
            var dx = member.X - player.X;
            var dy = member.Y - player.Y;
            if (dx * dx + dy * dy > ExpShareRadius * ExpShareRadius) continue;
            targets.Add(memberId);
        }

        return targets;
    }
```
*`FieldServer/World/FieldRuntime.cs:378-393`*

- 대상은 **같은 Field에 있고, 같은 맵이며, 살아 있고, 처치자로부터 1,200픽셀 이내**(`ExpShareRadius`)인 파티원이다. 이 제약이 있어야 나눈 결과를 그 자리에서 Field 메모리에 반영하고 각자에게 알릴 수 있다. 조건을 풀면 다른 Field가 들고 있는 캐릭터의 레벨을 DB에서만 바꾸게 되고, 그쪽 메모리는 낡은 레벨로 계속 싸운다.
- 파티 구성(`PartyMemberIds`)은 Gateway가 파티가 바뀔 때마다 Field로 밀어 넣는다(22장).

DBWorker 쪽 분배는 이렇다.

```csharp
            // 파티가 있으면 경험치를 인원수로 나눈다. 나머지는 처치자가 갖는다.
            // 골드와 아이템은 나누지 않는다 — 아이템을 나누면 그 자리가 곧 복사 버그의 통로가 된다.
            var share = request.PartyMemberIds.Count == 0 ? request.Exp : request.Exp / (request.PartyMemberIds.Count + 1);
            var ownExp = request.Exp - share * request.PartyMemberIds.Count;
            exp += ownExp;
```
*`DBWorkerServer/CombatRepository.cs:115-119`*

```csharp
            // 파티원 몫도 같은 트랜잭션 안에서 반영한다. 따로 커밋하면 중간 실패가 곧 경험치 유실이다.
            var partyRewards = new List<PartyRewardData>();
            foreach (var memberId in request.PartyMemberIds)
            {
                if (share <= 0) break;
                var member = await MemberProgressAsync(connection, transaction, memberId, token);
                if (member is null) continue;
                var (memberLevel, memberExp) = member.Value;
                var memberStartLevel = memberLevel;
                memberExp += share;
                while (levels.TryGetValue(memberLevel, out var need) && need > 0 && memberExp >= need) { memberExp -= need; memberLevel++; }
                await ExecuteAsync(connection, transaction, "UPDATE Character SET Exp=@exp,Level=@level WHERE CharacterId=@id", token,
                    ("@exp", memberExp), ("@level", memberLevel), ("@id", memberId));
                partyRewards.Add(new PartyRewardData
                {
                    CharacterId = memberId,
                    Level = memberLevel,
                    Exp = memberExp,
                    NeedExp = levels.TryGetValue(memberLevel, out var memberNeed) ? memberNeed : 0,
                    LeveledUp = memberLevel > memberStartLevel,
                });
            }
```
*`DBWorkerServer/CombatRepository.cs:128-149`*

- `share = Exp / (파티원 수 + 1)`, 처치자는 나머지(`Exp − share × 파티원 수`)를 가진다. 정수 나눗셈이라 나머지는 처치자에게 간다. 예를 들어 경험치 100을 파티원 2명과 나누면 한 사람당 33이고 처치자는 34다.
- **골드와 아이템은 나누지 않는다.** 아이템을 나누는 그 자리가 곧 복사 버그의 통로이기 때문이다.
- 파티원 몫도 **같은 트랜잭션**이다. 따로 커밋하면 중간 실패가 곧 경험치 유실이다.

**여기서 찾은 약점 둘.** 첫째, 파티원은 경험치로 레벨이 오를 수 있지만 **새 스킬을 배우지 못한다.** 스킬 습득은 처치자의 `startLevel`·`level`로만 계산하고(⑥), 파티원 루프는 `CharacterSkill`을 건드리지 않는다. `PartyRewardData.LearnedSkillIds` 필드는 있으나 이를 채우는 코드가 없다(저장소에서 `LearnedSkillIds`를 채우는 곳은 처치자 응답과 퀘스트 응답뿐이다). `ApplyPartyRewards`는 레벨업한 파티원에게 스킬 목록을 다시 보내지만 새 스킬은 들어 있지 않다. 둘째, DBWorker는 `PartyMemberIds`가 정말 처치자의 파티원인지, 그 캐릭터의 lease를 이 Field가 쥐었는지 **검증하지 않는다**(`MemberProgressAsync` 주석이 "lease는 보지 않는다"고 적었다). 내부 서버를 신뢰하는 구조이므로 Field가 거짓 목록을 보내면 임의 캐릭터에게 경험치가 간다. 신뢰 경계를 어디에 둘지의 문제이며 키로 서버를 구분하는 것(34장)이 그 방어선이다.

테스트는 대상 선정만 확인한다. 같은 맵·가까움·접속 중인 파티원만 고르고 나눈 결과를 메모리에 반영하는지를 본다(`PartyRewardTests`). 나눗셈과 파티원 트랜잭션은 **테스트가 하나도 없다**(`ImplementationChecks`의 보상 검사는 파티원 없는 요청만 쓴다).

---

## 19.4 서버 권위와 치팅 방어

여기까지 읽었다면 이 시스템의 방어 구조가 눈에 들어올 것이다. 새로 만든 방어 장치는 거의 없다. **애초에 클라이언트가 속일 수 있는 값을 패킷에 넣지 않았기** 때문이다. 속이고 싶은 것과 서버가 막는 방법을 한 표로 모으면 이렇다.

| 속이고 싶은 것 | 클라이언트가 보낼 수 있는가 | 서버의 방어 | 이 장의 절 |
| --- | --- | --- | --- |
| 피해량을 키운다 | 패킷에 필드가 없다 | 서버가 표와 장비로 계산 | 19.2.4, 19.3.4 |
| 공격력·방어력을 올린다 | 없다 | 표 + 서버가 아는 장착 장비 | 19.3.2 |
| 연타한다 | 요청은 얼마든지 | 서버 쿨다운 + Gateway 속도 제한 | 19.3.3 |
| 사거리 밖에서 때린다 | `NpcId`는 임의 값 | 서버가 아는 두 좌표의 거리 | 19.3.3 |
| 다른 맵의 NPC를 때린다 | `NpcId`는 임의 값 | `MapId` 비교 | 19.3.3 |
| 죽은 NPC를 다시 처치한다 | 요청 가능 | `Alive` 검사, `TakeDamage`의 0 반환 | 19.3.5 |
| 보상을 부풀린다 | 필드가 없다 | Field의 `NpcType` 표에서만 | 19.3.8 |
| 같은 처치를 두 번 받는다 | 요청 반복 | 루프의 순번 + 영수증 | 19.3.9 |
| 죽음을 지운다 | 접속 종료 | 사망 시각 저장, 긴급 저장 | 19.3.6 |
| 부활을 앞당긴다 | 요청 반복 | 서버가 대기 시간 판정 | 19.3.7 |
| 드롭을 조작한다 | 불가능 | Field가 서버에서 굴림 | 19.3.8 |

이 표의 모든 줄이 같은 구조다. **클라이언트는 의사를 말하고, 서버가 상태와 규칙으로 결과를 정한다.** 요청이 거절되어도 서버는 알려 주지 않으며(19.3.3), 정상 클라이언트는 애초에 그런 요청을 보내지 않으므로 **거절 횟수 자체가 신호**가 된다.

### 막지 못하는 것: 정상 입력으로 하는 자동화

위 방어는 "규칙을 어기는 입력"을 막는다. **규칙 안에서 하는 자동 사냥**은 못 막는다. 사거리 안에서 쿨다운마다 정확히 공격하는 봇은 모든 검증을 통과한다. 그래서 `AnomalyWatch`가 **관찰**한다.

| 신호 | 보는 것 | 기준(출발점) | 전투와의 관계 |
| --- | --- | --- | --- |
| `invalid-attack` | 쿨다운·대상·사거리에서 거절된 공격 횟수 | 1분에 60회 초과 | `RecordRejectedAttack`(19.3.3의 모든 거절 지점) |
| `kill-rate` | 1시간 이동창의 처치 수 | 시간당 600회 초과 | `RecordKill`(보상 성공 뒤, 19.3.8) |
| `input-cadence` | 입력 간격의 표준편차 | 표본 64개에서 2ms 미만 | 이동 입력 |

`AnomalyWatch`는 **자동으로 제재하지 않는다.** 지표와 로그, 그리고 사람이 검토하는 신고(`AnomalyReport`)만 남긴다. 규칙을 실제 플레이 자료 없이 정하면 반드시 틀리고, 틀린 규칙으로 계정을 막는 것이 봇을 놓치는 것보다 훨씬 비싸기 때문이다. 이 정책과 검토 절차는 [보안](../../docs/security.md) 7절과 [34장](../part7-operations/ch34-security-cheat.md)에서 다룬다. 여기서 정직하게 적어 둘 점이 둘 있다. 기준값은 "출발점"이며 실제 자료로 검증한 적이 없고, `invalid-attack`은 19.3.3에서 본 대로 정상 클라이언트도 쌓을 수 있다(오탐 빈도는 측정하지 않았다).

그리고 이 구조가 **믿는 것** 하나. DBWorker는 Field가 보낸 보상량(`Exp`, `Gold`, `ItemCodes`)을 `NpcType` 표와 **대조하지 않는다.** 검증은 "음수가 아니다", "아이템 8개 이하" 정도이고, 보상량이 맞는지는 믿는다. 내부 호출은 쌍별 키로 서버를 구분하므로(34장) 키가 새지 않는 한 클라이언트가 이 경로에 닿을 수는 없다. 하지만 Field 한 대가 뚫리면 임의의 보상을 쓸 수 있고, 런타임의 별도 경제 상한도 없다(전투 문서의 알려진 한계). 상용이라면 일일 획득 상한과 비정상 지급 탐지를 이 자리에 둔다.

---

## 19.5 실패했을 때 일어나는 일

정상 경로만 읽으면 이 시스템은 단순하다. 상용 서버의 품질은 아래 경로에서 갈린다. 이 절의 결과는 **코드에서 도출한 것**이며 장애를 주입해 확인한 것이 아니다.

### 19.5.1 보상 요청이 실패한다

`GrantKillRewardAsync`가 받을 수 있는 결과는 다섯 가지다.

| 결과 | 언제 | 보상은 | Field가 하는 일 |
| --- | --- | --- | --- |
| `Overloaded` | Content 레인 큐(128칸)가 가득 차서 넣지 못함 | 없음 | **같은 `RequestId`로 재시도**(보관) |
| `DatabaseFailure` | HTTP 3초 시한 초과, DBWorker 연결 불가·5xx, DB 오류가 3번 재시도 뒤에도 남음 | **불확실**(커밋 후 응답 유실일 수 있다) | **같은 `RequestId`로 재시도**(보관) |
| `OwnershipMismatch` | lease가 만료됐거나 다른 Field가 쥠 | 없음 | 오류 로그에 요청 내용 전체 + `field.reward.lost` |
| `InvalidRequest` | 입력 검증 위반(아이템 `CombatRewardRequest.MaxItemCodes`(8)개 초과, 골드 가산이 `long`을 넘김 등. Field가 드롭을 8개로 잘라 보내므로 데이터 때문에 걸리지 않는다) | 없음 | 오류 로그 + `field.reward.lost` |
| `RequestConflict` | 같은 키에 다른 내용 | 첫 요청의 것만 | 오류 로그 + `field.reward.lost` |

**고치기 전**에는 표의 마지막 열이 모두 같았다. 19.3.8에서 본 대로 `reward.Result != 0`이면 로그를 남기고 그대로 돌아갔고, 이 시스템의 가장 큰 약점이었다. 그때 일어나던 일을 따라가 보면 이렇다.

- NPC는 이미 죽었고 시야에서 빠진다(`FieldNpc.Alive`가 false라 시야 목록에서 사라진다).
- `NpcKilled`는 **보상이 성공한 뒤에만** 보내므로 이 처치에는 영영 가지 않는다. 처치자는 NPC가 사라지는 것을 보지만 "처치! EXP +…" 메시지도, 경험치도 받지 못한다.
- 재시도하는 곳도, 실패한 보상을 보관하는 곳도 없었다. 보상은 **사라졌다.**

**지금(고침).** 결과를 모르는 실패(`DatabaseFailure`·`Overloaded`)만 Field가 보관하고 같은 `RequestId`로 다시 보낸다.

```csharp
        var reward = await _dbWorker.RewardAsync(request, token);
        if (reward.Result == 0 && reward.Data is not null) { await ApplyKillRewardAsync(admissionId, player, kill, reward.Data, token); return; }
        if (!IsOutcomeUnknown(reward.Result)) { LogRewardLost(request, reward.Result.ToString()); return; }
        KeepRetryingKillReward(admissionId, player, kill, request);
```
*`FieldServer/World/FieldRuntime.cs`의 `GrantKillRewardAsync`*

- **요청은 한 번만 만든다.** 굴린 드롭과 파티 구성이 요청에 들어 있으므로, 재시도마다 다시 굴리면 같은 `RequestId`의 내용이 달라져 영수증이 `RequestConflict`로 거절한다.
- **재시도 간격**은 1·2·4·8·15·30초(합 약 1분)다. DBWorker 안의 3회 재시도(수십 ms)가 못 버티는 경합·장애를 넘기기 위한 것이다. 영수증이 있으므로 첫 시도가 사실은 반영됐어도 두 번 들어가지 않는다. 재시도는 게임 루프도, 이 세션의 다른 명령도 기다리게 하지 않으려고 따로 돈다(`RetryKillRewardAsync`). 성공하면 원래 성공 경로(`ApplyKillRewardAsync`)가 메모리 갱신과 `NpcKilled` 통지를 한다.
- **퇴장은 재시도를 기다린다.** lease를 반납하면 보상이 소유권 불일치로 영영 거절되므로, `SaveAndReleaseAsync`가 반납 전에 그 캐릭터의 재시도가 끝나길 최대 10초 기다린다(`WaitForRewardRetriesAsync`).
- **끝내 못 넣으면** 조용히 사라지지 않는다. 요청 내용 전체(`RequestId`·캐릭터·경험치·골드·아이템·파티원)를 오류 로그(`Kill reward lost`)에 남기고 `field.reward.lost`를 올려 운영자가 우편으로 보상할 수 있게 한다. `field.reward.retried`는 재시도 횟수다.
- **한계.** 보관은 Field 메모리에만 있다. 재시도 중에 Field가 죽으면 보상은 사라진다(로그는 남지 않는다). 상용이라면 로컬 디스크나 Redis에 적는 outbox가 필요하다. 이 환경에서는 Field 보상 재시도 경로를 단위 테스트로 덮지 못했다(`GrantKillRewardAsync`는 NPC 처치 전체를 세워야 부를 수 있다).

**그리고 실패하게 만드는 데이터가 실제로 있었다(고침).** DBWorker는 `request.ItemCodes.Count > 8`이면 **요청 전체**를 `InvalidRequest`로 거절한다(19.3.9 ①). 그런데 Field의 `RollDrops`는 드롭 표의 모든 줄을 독립적으로 굴리고 **개수를 자르지 않았다.** `npc_drop.csv`에서 동굴 수호 골렘(4번)과 오우거 군주(7번)는 **41줄**씩 가진다. 각 줄이 독립이라고 보고 9개 이상이 동시에 나올 확률을 계산하면 골렘이 약 `7.4×10⁻⁵`(약 13,500번에 한 번), 오우거가 약 `1.8×10⁻⁴`(약 5,500번에 한 번)다(확률로 계산한 값이며 재현하지는 않았다). 그 한 번에는 **경험치·골드까지 전부 사라졌다.**

고치는 길은 셋이었다. (a) 검증이 NPC당 드롭 줄 수를 막는다, (b) DBWorker가 초과분만 버리고 나머지는 받는다, (c) Field가 굴린 결과를 상한으로 자른다. 이 저장소는 **(c)를 골랐다.** (a)는 보스에게 드롭이 많은 것이 오류가 아니라 자료의 의도라서 맞지 않는다(줄 수가 많아도 확률이 낮아 한 번에 8개를 넘는 일은 드물다). (b)는 DBWorker가 입력을 믿고 일부만 처리하는 규칙을 만들어, 요청의 `ItemCodes`와 응답의 `GrantedItemCodes`가 조용히 어긋난다. (c)는 보내는 쪽이 상한을 지키게 하고 받는 쪽의 `Count > MaxItemCodes` 거절은 "클라이언트 입력을 믿지 않는" 검증으로 남긴다. 구현은 `NpcTypeCatalog.RollDrops`가 굴린 결과가 `CombatRewardRequest.MaxItemCodes`(8, `SharedProtocol/CombatDtos.cs`)를 넘으면 `Random.Shuffle`로 섞어 앞의 8개만 남기는 것이다. 표 순서(아이템 코드순)대로 자르면 코드가 앞선 흔한 아이템만 남기 때문에 섞어서 고른다. 단위 테스트 `드롭이_보상_요청_상한보다_많이_나오면_상한만큼만_남겨_보상이_거절되지_않게_한다`가 이를 지킨다.

### 19.5.2 보상 도중 서버가 죽는다

"어디서 끊겼느냐"가 결과를 정한다. 보상 하나의 시간 축에는 중요한 점이 하나 있다. **③ DB 커밋** 하나만이 보상의 존재 여부를 가른다.

![마지막 타격부터 알림 큐잉까지 다섯 시점과, 그 사이에서 서버가 죽거나 연결이 끊겼을 때의 결과](../images/ch19-crash-points.svg)

- **① ~ ② 사이, Field가 죽는다.** NPC 상태와 "누가 막타를 쳤는지"는 Field 메모리에만 있다. 메모리가 사라지면 보상 요청은 만들어지지도 않는다. **보상은 영구히 사라진다.** 재시작한 Field는 NPC를 스폰 지점에서 만피로 되살린다(활성 맵 NPC의 상태는 저장하지 않는다). 낡은 Field의 lease는 만료 시한 뒤에 다른 Field가 이어받는다(18·27장).
- **② ~ ③ 사이, 요청이 실패하거나 DBWorker가 죽는다.** DB는 트랜잭션이므로 커밋 전에 죽으면 **통째로 롤백**된다. 경험치만 들어가고 아이템은 안 들어간 반쯤 상태는 만들어질 수 없다. 대신 위 19.5.1처럼 Field는 실패를 받고 그냥 지나간다.
- **③ ~ ④ 사이, 커밋은 됐는데 응답이 안 온다.** DB에는 보상이 있다. Field는 HTTP 시한을 넘기거나 연결이 끊겨 `DatabaseFailure`를 받고 **재요청하지 않는다.** 그러면 영수증이 재생해 줄 기회도 없다. 메모리의 경험치는 낡은 값이지만, 다음 보상 응답이 DB의 누적 값을 돌려주며(`ApplyReward`가 덮어쓴다) 따라잡고, 재접속하면 `RuntimeData`가 DB 값을 가져온다. **손실이 아니라 표시 지연이다.**
- **④ ~ ⑤ 이후, 패킷이 유실된다.** 연결이 끊겨 `NpcKilled`·`CharacterProgress`를 못 받아도 DB와 메모리는 정상이다. 재접속하면 입장 직후 `CharacterProgress`를 다시 받는다.

영수증은 이 흐름에서 **무엇을 막는가**를 정확히 말해 두자. 이 저장소의 Field는 보상 요청을 **한 번만** 보낸다. 영수증이 실제로 막아 주는 것은 (1) DBWorker 내부의 재시도(`RetryDatabaseFailureAsync`)에서 커밋이 이미 됐는데 오류로 오인한 경우의 이중 지급, (2) 같은 요청이 두 번 도착하는 모든 경로다. 보상을 **지키는** 것(사라지지 않게 하는 것)은 영수증이 아니라 재전송 주체가 하는 일이며, 이 저장소에는 그것이 없다. 영수증은 재전송 주체가 생기면 비로소 완성되는 반쪽이다. 상용이라면 Field가 보상 요청을 **영속 큐(outbox)** 에 먼저 적고 성공을 확인한 뒤 지우는 방식으로 이 반쪽을 채운다.

### 19.5.3 같은 NPC를 거의 동시에 때린다

두 플레이어가 NPC의 마지막 HP를 같은 순간에 노린다고 하자. 두 요청은 각자의 처리 흐름에서 도착하지만 `OnLoopAsync`가 **같은 명령 큐에 한 줄로** 세운다.

```mermaid
sequenceDiagram
  autonumber
  participant A as 플레이어 A
  participant B as 플레이어 B
  participant Q as Field 명령 큐
  participant L as Field 루프
  participant N as FieldNpc 슬라임 HP 5
  A->>Q: AttackNpcRequest(npc 101)
  B->>Q: AttackNpcRequest(npc 101)
  Note over Q,L: 큐는 도착 순서대로 하나씩 꺼낸다
  Q->>L: A의 명령 실행
  L->>N: TakeDamage(9)
  N-->>L: dealt 5 · HP 0 · DeathSequence 1
  L-->>A: Kill 반환 → 보상 요청으로 이어짐
  Q->>L: B의 명령 실행
  L->>N: 대상 검사에서 Alive 가 false
  L-->>B: null 반환 · 이상 신호 +1 · 응답 없음
```

- 루프는 명령을 **하나씩** 실행하므로 "둘 다 처치자가 되는" 상황이 구조적으로 불가능하다. 잠금도 필요 없다.
- 두 번째 요청은 대상 검사(`!npc.Alive`)에서 걸려 조용히 버려지고 **이상 신호 한 번**이 쌓인다. 막타 직전에 정상으로 보낸 요청이 신호가 되는 것이니 억울하지만 신호의 기준이 높아서 문제가 되지 않는다.
- 처치자는 **큐에 먼저 도착한 쪽**이다. 피해량이나 요청의 발생 시각이 아니라 서버에 도착한 순서가 승부를 정한다. 지연이 짧은 쪽이 유리하다. 이것을 보정하는 지연 보상(lag compensation)은 없다.
- 같은 시체에 대한 보상이 둘이 되지 않게 하는 것은 **이 직렬 실행과 `TakeDamage`의 0 반환**이다. 19.3.8에서 본 대로 멱등 키에는 처치자가 들어 있어 키가 이 일을 하지 않는다. 이 방어는 코드 구조(루프가 월드를 바꾸는 유일한 스레드라는 12장의 규칙)에 의존한다. 그 규칙이 깨지는 날 이중 처치도 뚫린다.

같은 플레이어가 요청을 연달아 보내는 경우는 쿨다운이 막는다. 첫 요청이 쿨다운을 시작하고, 같은 루프에서 이어 실행되는 둘째는 `AttackReady`에서 걸린다.

### 19.5.4 DB가 느리다

DB가 느려지면 무엇이 영향을 받는지 두 가지로 나눠 보자.

**틱은 영향을 받지 않는다.** 보상 요청은 루프 밖에서 `await`한다(19.3.3에서 본 `AttackNpcAsync`의 마지막 줄). 루프는 "누가 처치했는지"만 정하고 다음 명령을 처리한다. DB 응답이 3초 걸려도 맵은 멈추지 않는다.

**보상은 줄 서서 기다린다.** 이것이 문제다. `DbOperationProcessor`는 레인마다 큐 하나와 **소비자 하나**를 둔다(Admission·Content는 각 1개, Save만 `SaveWorkers`개).

```csharp
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _metrics.SetDbQueueDepthProvider(DbQueueDepths);
        var consumers = new List<Task> { ConsumeAsync(_admission.Reader, stoppingToken), ConsumeAsync(_content.Reader, stoppingToken) };
        for (var worker = 0; worker < _options.SaveWorkers; worker++) consumers.Add(ConsumeAsync(_save.Reader, stoppingToken));
        await Task.WhenAll(consumers);
    }
```
*`FieldServer/Infrastructure/DbOperationProcessor.cs:80-86`*

보상·상점·우편·퀘스트·장비 변경·스킬 목록이 **모두 Content 레인의 소비자 하나**를 지난다. 요청 하나가 끝나야 다음이 시작된다. 평소에는 DB 왕복이 짧아 문제가 없지만(처치당 응답 시간은 측정하지 않았다), DBWorker가 응답하지 않으면 요청마다 HTTP 시한 3초를 다 쓰고 실패한다. 큐 상한이 128이므로, 가득 찬 큐의 마지막 요청은 **앞의 127건이 각각 3초씩 쓰는 동안**, 곧 최악 약 6분을 기다려야 자기 차례가 온다(코드에서 도출한 최악값이다). 대기하는 동안에는 시한이 없다(`completion.Task.WaitAsync(token)`은 서버 종료 토큰만 본다). 큐가 가득 차면 새 요청은 곧바로 `Overloaded`를 받아 위 19.5.1의 경로로 사라진다.

그래서 이 구조의 약점은 **보상이 늦게 지급될 수 있다**는 것보다, **느린 DB가 모든 콘텐츠 요청에 같이 번진다**는 것이다. 상점 구매가 보상에, 보상이 퀘스트 완료에 영향을 준다. 저장·입장 레인을 따로 둔 것처럼 콘텐츠도 더 쪼개거나, 소비자를 늘리거나, 요청마다 큐 안에서의 시한을 두는 것이 상용 수준의 대비다. **루프를 DB 대기에서 떼어 낸 것(12장)은 지켰고, 그 뒤의 줄은 아직 단순하다.**

### 19.5.5 그 밖의 경로

| 상황 | 일어나는 일 | 근거 |
| --- | --- | --- |
| 보상 응답이 올 때 이미 캐릭터가 나갔다 | DB에는 반영됨. 메모리·통지는 건너뜀 | `current != player`면 `return 0`(19.3.11) |
| 죽은 채로 보상을 받는다 | 경험치·레벨은 오르되 되살아나지 않음 | `ApplyReward`의 `if (!Dead)`, `ProgressionTests` |
| lease를 잃었다 | `OwnershipMismatch`로 롤백, 보상 손실. 이후 저장 실패가 쌓이면 이동이 막힌다 | `ProgressAsync` WHERE, `SaveFailed` |
| 표 로딩이 실패한다 | 성공할 때까지 재시도, `field.catalog.load.failed` 지표, readiness 503, 입장 거절(고치기 전에는 3번 뒤 기본값으로 조용히 동작) | `LoadUntilSucceedsAsync`, `CatalogsReady`(19.3.1) |
| 두 Field가 같은 캐릭터를 쥐려 한다 | 한쪽은 lease를 못 얻는다 | 10장 |
| 서버를 정상 종료한다(drain) | 진행 중 저장을 마치고 lease를 반납한다. 진행 중인 보상 요청의 취소 처리는 이 장에서 확인하지 않았다 | 18·33장 |

---

## 19.6 이 저장소가 단순화한 것과 못 한 것

학습 목적의 저장소가 **상용 품질을 목표로** 삼았기에 이 절은 길다. 못 한 것은 숨기지 않고 이유와 함께 적는다.

### 19.6.1 상용 전투와의 거리

| 항목 | 이 저장소 | 상용이라면 |
| --- | --- | --- |
| **판정** | `max(1, 공격 − 방어)`, 난수 없음. 크리티컬·명중·회피·속성 저항·레벨 차 보정 없음 | 명중·회피 굴림, 크리티컬, 피해 난수 폭, 속성 상성. 서버가 굴리고 시드를 로그로 남겨 분쟁 때 재현한다 |
| **NPC 행동** | 맞은 사람을 한 번 반격할 뿐. 선공·추적·어그로 목록 없음 | 어그로(위협치) 표, 선공 반경, 추적과 귀환, 탈주 시 리셋 |
| **기여도** | 막타 한 명 독점(경험치만 파티 균등 분배) | 피해 기여도 비율 분배, 아이템 우선권·라운드로빈, 막타 보너스 |
| **PvP** | 없음. 전투는 PvE뿐이다([상용과의 차이](../../docs/production-gap.md) 5절) | 대상이 플레이어인 판정, 무적 시간, 어뷰즈 방지, 공정한 지연 보상 |
| **사망 페널티** | 5초 대기, 버프 제거, 스폰 이동 | 경험치 손실, 내구도 감소, 제자리·마을 부활 선택 |
| **보상 전달** | 한 번 시도, 실패하면 손실 | 영속 큐(outbox)로 재시도, 지급 누락 보정 도구, 우편 보상 |
| **인벤토리 가득** | 못 받은 아이템은 버려진다 | 우편함·임시 보관함·바닥 드롭 |
| **경제 상한** | 없음 | 일일 획득 상한, 비정상 지급 탐지 |
| **NPC 상태 저장** | 메모리만. 재시작하면 만피로 되살아남 | 월드 보스처럼 상태가 의미 있는 NPC는 영속화 |
| **지연 보상** | 없음. 서버 좌표로만 판정 | 지연이 큰 플레이어의 사거리 판정을 과거 시점으로 보정 |
| **기획 데이터 검증** | 줄별 범위만 본다. NPC당 드롭 수·보상 상한은 안 본다 | 파생 지표(시간당 경험치·재화 유입)를 검증 단계에서 계산 |

비교의 요점은 **위 항목들이 이 장의 코드가 놓은 자리 위에 올라간다**는 것이다. 피해 공식에는 인자를 늘릴 자리가 있고(`CombatFormula`), `ClassStat`에는 컬럼을 추가할 수 있으며, `FieldNpc.Tick`에는 인지 반경과 추적을 넣을 수 있다. 이 저장소가 한 것은 자리를 만드는 것까지다.

### 19.6.2 코드와 문서가 어긋난 곳

이 장을 쓰며 코드와 `docs/`, 코드 주석을 대조해 찾은 불일치다.

| 위치 | 문서·주석의 말 | 실제 코드 |
| --- | --- | --- |
| [전투 문서](../../docs/combat-system.md) 6절 멱등 키 | `kill:{world}:{npc}:{seq}` 세 요소 | 처치자와 lease 세대까지 **다섯 요소**(`FieldRuntime.KillRequestId`) |
| 전투 문서 2.1절 초기 밸런스 | NPC 3종, 드롭 몇 줄 | CSV는 NPC **7종**(보스 포함), 드롭 **139줄**. 문서가 낡았다 |
| 전투 문서 5·9절, `OnPlayerDied`·`NpcKilled` 주석 | 사망·처치 알림은 "같은 맵 전체" | AOI 도입 뒤 `ViewersOf`·`ViewersOfNpc`로 **시야 안** |
| `StatCatalog.Fallback` 주석 | 표를 못 읽으면 "로그와 readiness로 드러낸다" | ~~`Loaded`를 읽는 곳이 없어 readiness에 반영되지 않는다~~ **고침**: `catalogs` readiness 검사가 생겨 주석이 맞다 |
| 전투 문서 6절 보상 시퀀스 | 경험치·레벨·골드·아이템·스킬 | 퀘스트 진행도와 파티 몫도 **같은 트랜잭션**에서 쓴다(그림에는 없다) |
| [단일 writer와 일관성](../../docs/single-writer-and-consistency.md) 저장 정책 표 | "위치·경험치 5초 write-behind" | 경험치는 보상 트랜잭션이 **즉시** 쓴다. 주기 저장은 경험치를 쓰지 않는다(13장에서도 지적) |
| `CombatStatTests`의 주석 "표에는 1~3레벨만 있다" | — | 단위 테스트 픽스처는 3레벨뿐이고 실제 CSV는 **10레벨**이다. 테스트가 보는 것은 규칙이지 CSV 값이 아니다 |

### 19.6.3 이 장에서 찾은 약점 (우선순위 순)

1. ~~**보상 손실 경로.**~~ **고침(부분).** 결과를 모르는 실패는 같은 `RequestId`로 약 1분 동안 재시도하고, 끝내 못 넣으면 요청 내용을 오류 로그와 `field.reward.lost`로 남긴다(19.5.1). 남은 것은 보관이 Field 메모리뿐이라 재시도 중 Field가 죽으면 사라진다는 점이다(outbox 없음).
2. ~~**보스 드롭 9개 이상이면 보상 전체가 거절된다.**~~ **고침.** Field가 굴린 드롭을 8개로 잘라 보낸다(19.5.1).
3. **Content 레인은 소비자 하나, 큐 안 대기에 시한 없음.** 느린 DB가 모든 콘텐츠 요청에 번지고 최악 약 6분 대기가 가능하다(19.5.4).
4. **파티원은 레벨이 올라도 새 스킬을 못 배운다.** DBWorker는 파티 목록과 lease를 검증하지 않는다(19.3.13).
5. **클라이언트와 서버의 상수 불일치.** `TestClient`의 공격 간격 500ms가 전사 600ms, 마법사 700ms보다 짧아 정상 클릭이 거절 신호로 쌓인다. 죽은 채 재접속하면 `TestClient`가 사망 화면을 못 띄운다(19.3.3, 19.3.7).
6. ~~**조용한 열화.**~~ **고침.** 표 로딩은 성공할 때까지 재시도하고 지표·readiness·입장 거절로 드러낸다(19.3.1).
7. **`AnomalyWatch.RecordKill`이 루프 밖에서 호출된다.** 루프 스레드 전용 클래스를 스레드 풀이 만진다(19.3.8, 13장).
8. **거절 무응답.** 서버가 이유를 알리지 않아 클라이언트가 자기 요청이 버려진 것을 모른다(19.3.3).
9. **`NpcKilled`의 보상 값이 시야 안 모두에게 간다.** 숨기는 쪽이 서버가 아니라 클라이언트다(19.3.11).
10. **처치마다 Master DB를 네 번 읽는다.** 정적 자료를 캐시하지 않는다(19.3.9, 측정하지 않았다).
11. **테스트 공백.** 공격·사망·부활·보상을 이어 붙이는 `FieldRuntime`의 `AttackNpcAsync`·`OnPlayerDied`·`ReviveAsync`·`GrantKillRewardAsync`를 부르는 단위 테스트는 없다. 단위 테스트는 `PlayerState`·`FieldNpc`·`CombatFormula` 같은 부품의 규칙만 본다. 종단 검사는 공격→처치→보상 성공 경로만 덮고, 부활은 부하 봇이 요청만 보낸다. 파티 몫 계산도 테스트가 없다.

---

## 19.7 직접 해 보기

> **이 절에서 표시한 것.** **[직접 실행]** 은 이 장을 쓰며 실제로 돌려 본 결과이고, **[도출]** 은 코드·CSV를 읽고 계산한 기대값이다. 전체 서버를 띄우는 종단 검사(보스 시나리오)는 **실행하지 않았다.** 같은 시기에 다른 작업이 서버를 띄우고 있어 포트가 겹칠 수 있었고, 이 검사 스크립트가 기존 로컬 서버가 있으면 거절하기 때문이다.

### 실습 1. 전투 단위 테스트 돌려 보기 [직접 실행]

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~CombatStatTests|FullyQualifiedName~PlayerDeathTests|FullyQualifiedName~ProgressionTests|FullyQualifiedName~FieldNpcTests|FullyQualifiedName~PartyRewardTests"
```

결과는 `통과: 37, 실패: 0`이었다(2026-10-22, Debug 빌드). 능력치 합산·피해 공식 경계값·사망 저장과 재접속·레벨업과 스킬 습득·멱등 키·NPC 반격 쿨다운과 리스폰·파티 대상 선정을 덮는다. 테스트 이름이 한글 문장이라 목록만 읽어도 규칙의 목록이 된다. `FieldFixtures.Stats()`가 3레벨짜리 작은 표를 쓴다는 점도 눈여겨보자. 테스트는 CSV가 아니라 **규칙**을 검증한다.

### 실습 2. 같은 처치를 두 번 보내 보기 [직접 실행]

DB 계약 검사(`ImplementationChecks`)는 실제 CSV를 SQLite에 넣고 `CombatRepository`를 직접 부른다. 같은 `RequestId`로 보상을 **두 번** 보내도 경험치·골드가 한 번만 들어가는지, 첫 레벨 필요 경험치를 한 번에 넘기면 2레벨이 되는지, 보스 처치를 두 번 재생해도 퀘스트 진행도가 한 번만 오르는지를 본다. Redis가 필요하다.

```powershell
# Redis를 다른 포트로 띄우고(WSL 등) 그 주소를 지정한다
$env:MMORPG_REDIS = "127.0.0.1:6396"
dotnet run --project tests/ImplementationChecks
```

결과는 종료 코드 0이었고, 출력에 `Expansion: real CSV import, ... boss quest replay/full bag/binding/lease checks passed.`와 `DB03 all contract checks passed for Sqlite.`가 있었다. 검사 코드(`tests/ImplementationChecks/Program.cs`의 `killRequestId` 근처)에서 같은 요청을 두 번 부르는 부분을 직접 읽어 보라. 이 검사가 쓰는 키는 세 요소 오버로드라 실제 Field가 만드는 다섯 요소 키와 모양은 다르지만 **영수증 재생** 동작은 같다.

### 실습 3. 표로 전투를 손계산하기 [도출]

`data/master/class_stat.csv`와 `npc_type.csv`를 열고 19.3.4의 표를 직접 다시 만들어 본다. 예를 들어 전사 Lv.5(공격 22)가 늪 고블린(HP 160, 방어 7)을 칠 때 피해는 `22 − 7 = 15`, 필요한 타격은 `⌈160 / 15⌉ = 11`이다. 전사 Lv.1(방어 5)이 고블린(공격 28)에게 한 번 맞는 피해는 `28 − 5 = 23`이다. 장비 공격이 +8이면 Lv.5 전사의 피해는 `30 − 7 = 23`이 되어 필요 타격이 `⌈160 / 23⌉ = 7`로 줄어든다. 방어 버프 30%를 건 고블린의 반격이 Lv.1 전사에게 주는 피해(`Reduce(23, 30)`)도 계산해 보라.

### 실습 4. 수치를 바꿔 밸런스가 움직이는 것 보기 [도출]

`npc_type.csv`에서 슬라임의 `MaxHp`를 30에서 40으로 고치고 기획 데이터 파이프라인(23장)으로 반영한 뒤 Field를 다시 시작한다. 전사 Lv.1의 필요 타격은 `⌈30/9⌉ = 4`에서 `⌈40/9⌉ = 5`로 늘어야 한다. **코드는 한 줄도 바꾸지 않았다.** 재시작 없이는 반영되지 않는다는 점(Field가 시작할 때 한 번만 읽는다)도 확인해 보라. 직접 실행하지는 않았다.

### 실습 5. 영수증과 로그 들여다보기 [도출]

서버를 띄워 NPC를 처치한 뒤 Game DB의 영수증과 Log DB의 게임 로그를 본다(SQLite 기준).

```sql
-- Game DB
SELECT RequestId, Operation, CompletedAtUnixMs, substr(ResponseJson, 1, 120)
FROM OperationReceipt WHERE Operation = 'combat-reward' ORDER BY CompletedAtUnixMs DESC LIMIT 5;
-- Log DB
SELECT EventType, IntA, IntB, IntC, Detail FROM GameEvent
WHERE CharacterId = 1 ORDER BY OccurredAtUnixMs DESC LIMIT 10;
```

기대값은 이렇다. 처치마다 `combat-reward` 영수증이 한 줄 생기고 `ResponseJson`에 `Level`·`Exp`·`Gold`가 들어 있다. 로그에는 같은 처치에 대해 `npc_kill`(Field), `currency`(Detail `npc_kill`)와 드롭이 있었다면 `item_gain`(Detail `npc_drop`), 레벨업이 있었다면 `level_up`이 한 줄씩 나온다. 서버 로그에서는 `Player died.`와 `Kill reward failed.`를 찾아 보라.

### 실습 6. 보스 시나리오 종단 검사 [실행하지 않음]

```powershell
./tools/local/Invoke-ContentOnlineChecks.ps1 -RedisEndpoint 127.0.0.1:6396 -Scenario Boss
```

격리된 SQLite와 전체 서버를 띄워 7레벨 전사가 골렘과 오우거를 실제로 처치하고, 퀘스트 보상과 재입장 뒤 진행도 유지까지 공개 패킷으로 검증한다(`tests/EndToEndChecks/BossPlaythrough.cs`). 이 검사는 전사가 **죽으면 실패로 본다**(`PlayerDied`를 받으면 예외). 사망과 부활 경로는 이 검사가 확인하지 않는다. 실행하지 않았으므로 결과를 적지 않는다.

### 도전 과제

- 19.5.1의 확률을 확인해 보라. `RollDrops`를 `Random(seed)`로 100만 번 굴려 4번과 7번 NPC에서 9개 이상 나오는 횟수를 센다. 계산값(약 74번, 약 182번)에 가까운지 본다.
- `OnPlayerDied`의 `RequestUrgentSave` 두 줄을 지우면 어떤 시나리오에서 사망이 사라지는지 예상해 보고, `PlayerDeathTests`로 막을 수 있는 부분과 없는 부분을 구분해 보라(실행해 볼 때는 반드시 되돌린다).
- 파티원이 레벨업할 때 새 스킬을 배우게 하려면 `CombatRepository`의 어느 줄을 어떻게 고쳐야 하는가? 어떤 테스트를 먼저 쓰겠는가?
- 보상 outbox를 설계해 보라. Field가 보상 요청을 어디에 적고, 누가 언제 재전송하며, 영수증이 그 흐름에서 무엇을 보장하는가? 19.5.2의 ③~④ 구간을 기준으로 그린다.

---

## 19.8 정리와 다음 장 연결

- **수치는 데이터, 규칙은 코드.** `ClassStat`·`LevelExp`·`NpcType`·`NpcDrop`이 Master DB에 있고, Field는 시작할 때 읽어 쓴다. 표를 못 읽으면 기본값으로 동작하지만 그 사실이 readiness에 드러나지 않는다.
- **서버가 모든 숫자를 정한다.** 클라이언트는 `NpcId`만 말한다. 쿨다운·사거리·피해·반격이 **루프 안의 한 명령**으로 끝나서 검증과 적용 사이에 틈이 없다.
- **피해 공식은 두 함수와 최소 1이다.** 난수가 없어서 결과가 결정적이고 테스트하기 쉽다. 크리티컬·명중·회피는 자리만 남겼다.
- **사망은 저장되는 상태다.** `DeadAtUnixMs > 0`으로 표현하고 사건 직후 긴급 저장한다. 부활은 클라이언트가 요청하고 서버가 대기 시간을 판정한다.
- **보상은 DB 한 트랜잭션, 영수증은 그 안에서.** 경험치·레벨·골드·아이템·퀘스트·스킬이 전부 반영되거나 하나도 반영되지 않는다. 영수증은 같은 요청의 재실행을 막지만, 보상을 **지키는** 재전송 주체는 아직 없다.
- **처치자는 마지막 타격자다.** 기여도는 없고 경험치만 파티 균등 분배다. 같은 시체의 이중 처치를 막는 것은 키가 아니라 직렬 루프다.
- **약점은 알고, 적어 두었다.** 보상 손실 경로(재시도·로그는 들어갔고 outbox는 없다), 보스 드롭 9개 초과, Content 레인의 단일 소비자, 파티원 스킬, 조용한 열화가 우선순위 높은 것들이다.

**다음 20장 스킬과 버프**는 이 장의 전투 위에 올라간다. 스킬 사용은 `UseSkillAsync`가 **같은 `Strike`와 `GrantKillRewardAsync`** 를 부르고(19.3.5, 19.3.8), 스킬 위력은 이 장의 피해 공식 위에 얹히며, 스킬의 쿨다운은 이 장의 기본 공격 쿨다운과 같은 방식으로 서버가 쥔다. 이 장에서 "공격력 버프는 읽을 때 곱한다"고 한 그 버프가 어떻게 걸리고 만료되는지, 스킬 정의가 어떻게 데이터가 되는지가 그 장의 주제다. 이어서 21장은 이 장의 보상이 지급한 **아이템**이 인벤토리와 장비로 이어지는 길을, 22장은 이 장이 곁눈질한 **퀘스트와 파티**를 다룬다.

**함께 읽을 문서**: [전투와 성장 시스템](../../docs/combat-system.md), [스킬 시스템](../../docs/skill-system.md), [게임 로그](../../docs/game-log.md), [단일 writer와 일관성](../../docs/single-writer-and-consistency.md), [보안](../../docs/security.md), [상용과의 차이](../../docs/production-gap.md), [용어집](../../docs/glossary.md).

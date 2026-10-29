# 17장 NPC

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 필드의 몬스터 한 마리가 **어느 프로세스의 어느 변수에 살고 있는가**라는 질문에서 시작한다. 답은 이 책의 다른 어떤 장보다 역사가 길다. 이 저장소에서는 NPC를 따로 시뮬레이션하는 서버(NPCServer)가 먼저 있었고, 그 서버가 NPC의 HP를 쥐었다가, 지금은 대부분의 일을 Field에게 돌려주었다. 그래서 이 장은 두 서버의 역할을 코드로 갈라 보고, 돌려준 이유와 그 값을 치른 곳, NPC가 맞고 죽고 돌아오는 한 사이클, NPCServer가 죽었을 때 무슨 일이 일어나는지를 직접 실행해 확인한다.

**먼저 알고 오면 좋은 것**: 서버가 여러 종류로 나뉘고 Field가 게임 상태를 든다는 것(3장), 틱 안에서 `_world.Tick`이 NPC를 먼저 갱신한다는 것([12장](ch12-tick-loop.md)), `FieldNpc`가 `PlayerState`의 축소판이라는 것([13장](ch13-player-world-model.md)). 이 장은 12장과 13장이 이미 다룬 `TakeDamage`·`Respawn`·`AttackNpcAsync`의 코드를 다시 풀지 않고 링크로 넘긴다. 대신 그 코드가 **어떤 데이터에서 시작하고 어떤 경계 안에서 도는지**를 본다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. NPC의 위치·HP·죽음 상태를 누가, 어디서, 어떤 박자로 바꾸는가. Field와 NPCServer가 NPC를 나눠 든 규칙, 그리고 두 서버 사이에 **직접 통신이 없다**는 사실.
2. 플레이어가 NPC를 한 대 때린 순간부터 반격, 처치, 보상 요청, 시야에서의 사라짐, 5초 뒤 재생성까지 한 사이클에서 어느 단계가 틱 안이고 어느 단계가 틱 밖인가.
3. NPCServer가 죽거나 Field가 재시작되거나 DBWorker가 없을 때 NPC가 어떻게 되는지, 그리고 상용 게임의 NPC AI(행동 트리·길찾기·어그로)와 이 저장소 사이의 거리.

> **이 장의 전제를 먼저 바로잡는다.** "NPCServer가 NPC를 시뮬레이션하고 Field가 그 결과를 받아 플레이어에게 보여 준다"는 그림은 이 저장소의 **과거**다. 지금 코드에서는 **Field가 맡은 맵의 NPC는 Field가 메모리에서 통째로 소유**하고, NPCServer는 Field가 맡지 않은 맵의 순찰과 위치 저장만 한다. 둘은 서로를 부르지 않는다. 그리고 "월드당 NPCServer 하나"라는 제약도 옛 이야기다. 지금은 **맵마다** 주인(lease)을 따로 정한다. 이 장은 현재 코드를 기준으로 쓰고, 과거와 다른 점과 `docs/`가 아직 옛 표현을 쓰는 곳은 그때그때 짚는다.

---

## 17.1 이 장에서 풀 문제

필드에서 슬라임이 두 점 사이를 오가고 있다. 플레이어가 다가가 칼을 휘두르면 슬라임의 HP가 줄고, 슬라임이 한 대 때리고, 몇 대 뒤 슬라임이 죽고, 경험치와 아이템이 들어오고, 5초 뒤 같은 자리에서 슬라임이 다시 나타난다. 화면에서는 몇 초 동안 벌어지는 이 일이 서버에서는 이런 질문들로 풀려야 한다.

- **슬라임의 HP는 어디에 있는가?** 한 마리의 HP가 두 곳에 있으면 "지금 저 슬라임은 몇 대 남았는가"를 한 곳에서 말할 수 없다. 두 곳이 서로 다른 값을 가지면 어느 쪽이 맞는지 정할 방법도 없다.
- **때리는 순간 응답은 얼마나 빨라야 하는가?** 공격 한 번마다 다른 서버에 물어보고 답을 기다린다면, 그 기다림이 50ms 틱 안에 들어올 때 부하가 걸리면 가장 먼저 무너진다.
- **죽은 NPC는 어떻게 사라지고, 언제 어디서 돌아오는가?** 사라짐과 돌아옴을 구경하는 다른 플레이어들에게는 무엇이 전달되는가.
- **Field를 재시작하면 NPC는 어떻게 되는가?** 위치는? HP는? 이미 죽어서 재생성을 기다리던 NPC는?
- **NPC를 맡은 서버가 죽으면?** 그 사이 NPC는 멈추는가, 누가 이어받는가, 이어받을 때 어디서부터 이어 가는가.
- **NPC는 얼마나 똑똑한가?** 플레이어를 쫓아오는가, 먼저 덤비는가, 길을 찾는가.

> **앞 장 요약 (12·13장)**: Field는 50ms마다 한 번 `RunTick`을 돌린다. 틱 안에서 커맨드 큐를 비우고, `FieldWorld.Tick`이 **NPC를 플레이어보다 먼저** 갱신하고, 두 틱에 한 번 시야(AOI)를 발행한다([12.3.4절](ch12-tick-loop.md)). 공격 요청은 커맨드이므로 틱의 커맨드 단계에서 처리되고, NPC에 피해를 넣고 살아 있으면 같은 커맨드 안에서 반격까지 끝낸다([12.3.5절](ch12-tick-loop.md)). `FieldNpc`는 `PlayerState`처럼 가변 객체이고 바꾸는 길은 `Tick`·`TakeDamage`·`TryBeginAttack`·`Respawn` 네 메서드뿐이다([13.3.5절](ch13-player-world-model.md)). 이 장은 그 객체가 **어디서 태어나고(데이터), 누가 만들며(기동), 누가 대신 들 수도 있는지(NPCServer)**를 다룬다.

이 장의 중심 질문은 하나다. **"NPC의 상태를 바꿀 수 있는 주체는 맵 하나당 누구 하나인가?"** 이 저장소의 답은 그렇다이고, 그 하나는 Field이거나(Field가 있는 맵) NPCServer다(없는 맵). 나머지 절은 이 한 문장이 어떻게 코드가 되고 깨질 때 어떻게 버티는지를 풀어 쓴 것이다.

---

## 17.2 큰 그림

### 17.2.1 한눈에 보는 소유 지도

![맵마다 NPC의 주인이 하나이고 Field와 NPCServer가 DBWorker 뒤의 표에서만 만나는 구조](../images/ch17-ownership-map.svg)

1. **월드 1에는 NPC가 열여섯 마리 있다.** 맵 1에 7, 맵 2에 2, 맵 3에 4, 맵 4에 3마리다(`data/game/npc_spawn.csv`의 월드 1 줄 수).
2. **왼쪽(기본 개발 구성)**: `tools/local/Start-Servers.ps1`은 Field를 맵 1·3·4용 한 프로세스, 맵 2용 한 프로세스로 띄운다. 모든 맵에 Field가 있으니 Field가 열여섯 마리를 전부 나눠 든다. NPCServer는 맡을 맵이 없어 **일을 하지 않는다**(`npc.count = 0`).
3. **오른쪽(가정 배치)**: 맵 1만 Field가 맡고 맵 2·3·4를 맡는 Field가 없다면, 그 맵들의 NPC만 NPCServer가 DBWorker의 **맵 lease**를 얻어 맡는다. 17.6.5절에서 이 배치를 실제로 실행해 본다.
4. **아래쪽**: 두 종류의 서버가 닿는 곳은 DBWorker와 그 뒤의 Game DB뿐이다. Field는 시작할 때 `NpcSpawn`(배치 자료)을 한 번 읽는다. NPCServer는 `NpcMapLease`(주인), `NpcSpawn`, `NpcState`(저장한 순찰 위치)를 반복해서 쓴다. **Field와 NPCServer 사이에는 HTTP 호출도 TCP 연결도 없다.**
5. 한 가지 더 눈여겨볼 것은 Field가 `NpcState`를 읽지도 쓰지도 않는다는 점이다. Field가 맡은 맵의 NPC는 위치·HP·죽음 상태가 어디에도 저장되지 않는다.

### 17.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **NPC** | 이 저장소에서는 필드의 **몬스터**를 뜻한다. 상점·퀘스트를 주는 인물은 맵 자료의 `services`에 따로 있다(21·22장) | `FieldNpc`, `NpcSpawnData` |
| **`NpcType`** | NPC 종류별 능력치 표. 최대 HP, 공격·방어, 보상, 재생성 시간, 반격 쿨다운 | Master DB `NpcType`, `data/master/npc_type.csv` |
| **`NpcDrop`** | 종류별 드롭 확률 표. 줄 하나가 아이템 하나이고 확률은 천분율이다 | `data/master/npc_drop.csv` |
| **`NpcSpawn`** | NPC 한 마리의 배치. 종류, 스폰 지점, 순찰 지점, 이동 속도 | Game DB `NpcSpawn`, `data/game/npc_spawn.csv` |
| **`NpcState`** | NPCServer가 저장하는 순찰 위치와 방향, 낙관적 버전 | Game DB `NpcState` |
| **활성 맵** | Field가 맡은 맵. 한 월드의 Field들이 가진 `ServedMapIds`의 합집합이 NPCServer의 `ActiveMapIds`와 일치해야 한다 | `FieldServer/appsettings.json`, `NpcOptions` |
| **순찰** | 스폰 지점과 순찰 지점 두 점을 오가는 이동. 이 저장소의 NPC가 하는 유일한 자발적 행동 | `FieldNpc.Tick`, `NpcState.Tick` |
| **반격** | 맞은 NPC가 때린 플레이어를 되치는 한 번의 공격. 선공·추적은 없다 | `FieldRuntime.Retaliate` |
| **재생성(리스폰)** | 죽은 NPC가 `RespawnMs` 뒤 스폰 지점에서 HP를 채우고 돌아오는 것 | `FieldNpc.Respawn` |
| **`DeathSequence`** | NPC가 몇 번째 죽었는가. 보상 멱등 키의 일부([19장](../part5-content/ch19-combat-growth.md)) | `FieldNpc.DeathSequence` |
| **맵 lease** | "이 맵의 NPC는 지금 이 NPCServer가 맡는다"는 시한부 표시. 맵마다 한 행 | Game DB `NpcMapLease` |
| **`OwnerEpoch`** | lease를 새로 얻을 때마다 오르는 번호. 옛 주인의 늦은 요청을 거르는 데 쓴다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)) | `NpcMapLease.OwnerEpoch` |
| **Standby / Running / Faulted** | NPCServer 한 맵의 상태. 남이 쥐고 있으면 대기, 맡았으면 실행, 실패하면 장애 | `NpcLoopStatus` |
| **어그로(aggro)** | NPC가 누구를 노릴지 정하는 규칙. 이 저장소에는 없다 | 17.8절 |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. NPC 전투의 결정과 근거는 [전투와 성장 시스템](../part5-content/ch19-combat-growth.md) 3절이 가장 자세하고, 이 장은 그 절을 코드로 풀어 읽는다.

### 17.2.3 왜 서버가 둘로 나뉘었다가 합쳐졌는가

저장소의 역사가 `docs/combat-system.md` 3절에 남아 있다. 이전 구조에서는 NPC의 HP와 위치 원본을 NPCServer가 들고 Field는 위치 사본만 들었다. 플레이어가 때리면 이렇게 흘렀다.

```mermaid
sequenceDiagram
  autonumber
  participant P as 플레이어
  participant F as Field (50ms 틱)
  participant N as NPCServer (100ms 루프)
  Note over P,N: 이전 구조 — HP 원본이 NPCServer에 있었다
  P->>F: AttackNpcRequest
  F->>N: HTTP POST /internal/npcs/damage
  Note over N: 큐에 넣고 100ms 루프가 처리
  N-->>F: HTTP 응답 (남은 HP)
  F-->>P: 결과를 시야 패킷으로
  Note over P,N: 지금 구조 — 활성 맵의 NPC는 Field가 소유한다
  P->>F: AttackNpcRequest
  Note over F: 같은 틱의 커맨드 단계에서<br/>피해 적용·반격까지 끝낸다
  F-->>P: 결과를 시야 패킷으로
```

문서가 이전 구조의 문제로 꼽은 것은 세 가지다.

- **왕복이 게임 루프 안에 있었다.** 공격 한 번마다 서버 간 HTTP 왕복이 50ms 틱 안에 들어와 있었다. 부하가 걸리면 이 경로가 가장 먼저 무너진다.
- **쿨다운이 없었다.** 옛 `AttackNpcRequest`에는 쿨다운조차 없어 무제한 연타가 가능했다.
- **한 마리를 두 곳이 나눠 들었다.** Field는 위치 사본을, NPCServer는 HP와 위치 원본을 들어 "지금 저 NPC의 진짜 상태"를 한 곳에서 말할 수 없었다.

세 번째가 근본이다. NPCServer 코드의 클래스 주석이 같은 이유를 한 줄로 쓴다.

```csharp
/// <summary>
/// Field가 맡지 않은 맵의 NPC 한 마리다. 순찰 위치만 다룬다 —
/// 전투·HP·사망·리스폰은 활성 맵에서는 FieldServer가, 비활성 맵에서는 아무도 하지 않는다.
/// 이렇게 나눈 이유는 한 개체에 writer가 둘이면 어느 쪽 값이 맞는지 정할 수 없기 때문이다.
/// </summary>
public sealed class NpcState(NpcSpawnData data)
```
*`NPCServer/Simulation/NpcState.cs:5-10`*


지금 구조의 대가는 표로 정리된다. 얻은 것만이 아니라 **치른 것**을 같이 적는 편이 이 장을 읽는 올바른 방식이다.

| | 얻은 것 | 치른 것 |
| --- | --- | --- |
| 전투 경로 | 공격 한 번에 서버 간 왕복이 0번. 쿨다운·사거리·반격이 모두 한 틱 안에서 끝난다 | 전투 권위가 Field로 완전히 옮겨 가서 Field가 느리면 NPC도 같이 느리다 |
| 권위 | NPC 한 마리의 writer가 하나다(Field) | 같은 일을 하는 순찰 코드가 두 군데에 복제되어 있다(17.4.2, 17.6.1) |
| 지속성 | — | Field를 재시작하면 NPC의 위치·HP·죽음 상태가 모두 초기화된다(17.7.1) |
| 서버 구성 | Field 기동이 NPCServer에 묶이지 않는다(스폰 자료는 DBWorker에서 읽는다) | `ServedMapIds`와 `ActiveMapIds`를 사람이 두 곳에 맞춰 적어야 한다(17.7.5) |
| NPCServer의 존재 | Field 없는 맵의 순찰·저장·맵 lease를 맡을 수 있다 | 개발 구성에서는 맡을 맵이 0개이고, 저장한 `NpcState`를 읽는 곳이 NPCServer 자신뿐이다(17.6.5) |

> **정직하게**: `docs/`는 NPCServer를 **처음에 왜 나눴는지**를 한 문장으로 적지 않는다. 문서가 말하는 것은 "초안은 NPCServer를 스폰 기준 자료 관리자로 그렸다"는 것과, 이전 구조가 왜 문제였는지뿐이다. 분리의 원래 동기로 **읽히는** 것은 두 가지다. NPC 시뮬레이션의 부하를 Field의 틱에서 떼어 다른 프로세스에 두려는 것, 그리고 맵이 여러 Field와 채널로 나뉘어도 NPC 상태를 월드 단위로 한 곳이 지속하려는 것이다. 둘 다 코드와 주석에서 **추정**한 것이고 문서가 확인해 주지 않는다. 상용 서버에서 NPC 시뮬레이션을 별도 프로세스로 두는 일이 드물지 않다는 것은 17.8절에서 다시 본다.

NPCServer를 아예 없애지 않은 이유는 문서에 적혀 있지 않다. 코드가 보여 주는 것은 맵 단위 lease, 순찰 저장, 장애 시 인계가 "NPC 상태를 DB에 지속하는 서버를 여러 대로 늘릴 수 있는가"에 답하는 장치로 남아 있다는 사실이다(`docs/scale-out.md` 2.5절이 이 변경을 기록한다). 17.6절에서 그 장치가 어디까지 왔는지 본다.

---
## 17.3 NPC는 데이터에서 태어난다

NPC 한 마리가 게임에 나타나기까지 필요한 정보는 세 장의 표에 나뉘어 있다. **무엇인가**(종류), **어디 있는가**(배치), **죽으면 무엇을 떨어뜨리는가**(드롭). 능력치가 코드 상수가 아니라 표에서 온다는 것이 이 절의 요점이다. 최대 HP 30이나 반격 5가 `const`로 박혀 있던 시절이 있었고, 지금은 모두 CSV에서 DB로, DB에서 메모리로 흘러 들어온다([23장](../part5-content/ch23-data-pipeline.md)).

### 17.3.1 종류 표: `npc_type.csv`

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


열은 아홉 개다. `NpcTypeId, Name, MaxHp, Attack, Defence, ExpReward, GoldReward, RespawnMs, AttackCooldownMs`가 NPC 한 종류의 전부다. 이 표만 읽어도 NPC의 성격이 드러난다.

| 종류 | HP | 공격 | 방어 | 재생성 | 반격 쿨다운 | 성격 |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| 1 슬라임 | 30 | 5 | 1 | 5초 | 1.0초 | 입문용. 약하고 빨리 돌아온다 |
| 2 들개 | 45 | 8 | 2 | 7초 | 0.9초 | 슬라임보다 조금 아프다 |
| 3 훈련 허수아비 | 60 | **0** | 4 | 3초 | 1.5초 | 공격 0 — **반격하지 않는다** |
| 4 동굴 수호 골렘 | 700 | 38 | 12 | **60초** | 1.2초 | 필드 보스급. 느리게 돌아온다 |
| 5 동굴 박쥐 | 90 | 20 | 4 | 8초 | 0.8초 | 쿨다운이 가장 짧다 |
| 6 늪 고블린 | 160 | 28 | 7 | 12초 | 1.0초 | 중급 |
| 7 오우거 군주 | **1800** | 65 | 22 | **120초** | 1.5초 | 최상급. 2분 만에 돌아온다 |

허수아비의 `Attack = 0`은 우연이 아니다. 17.5절에서 볼 `TryBeginAttack`의 첫 줄이 `Type.Attack <= 0`이면 반격을 거절하므로, **데이터 한 칸(0)이 "때려도 되받지 않는 NPC"라는 행동을 만든다.** 코드에 `if (type == 허수아비)` 같은 분기가 없다. 행동의 차이를 데이터가 만든다는 점이 이 표의 가치다.

> **직접 계산해 본 값(코드에서 도출)**: `CombatFormula.Damage`는 `Math.Max(1, attack - defence)`다. 레벨 1 전사(공격 10, 방어 5, `class_stat.csv`의 `0,1,...`)가 각 NPC를 한 번 때리면 슬라임 9, 들개 8, 허수아비 6, 박쥐 6, 고블린 3, **골렘 1, 오우거 1**이다(방어가 공격보다 높으면 최소 1). 처치까지는 슬라임 4번, 들개 6번, 박쥐 15번, 고블린 54번, **골렘 700번, 오우거 1800번**이 필요하다. 반대로 NPC의 반격은 슬라임 1, 들개 3, 박쥐 15, 고블린 23, **골렘 33, 오우거 60**이다(전사 방어 5 기준, 최소 1). 레벨 1이 골렘이나 오우거에게 가서는 안 된다는 것이 숫자로 드러난다. 코드가 막는 것이 아니라 **수치가 막는 설계**이고, 그래서 이 값들은 코드가 아니라 표에 있어야 한다.

### 17.3.2 배치 표: `npc_spawn.csv`

종류가 "무엇"이라면 배치는 "어디"다.

```csv
WorldId,NpcId,MapId,NpcTypeId,SpawnX,SpawnY,PatrolX,PatrolY,MoveSpeed
1,101,1,1,320,640,384,640,64
1,103,1,1,1376,1952,1376,2336,64
1,104,1,2,4512,1056,4512,1952,80
1,105,1,2,1952,864,3104,864,96
1,106,1,1,3232,2464,3872,2464,80
1,107,1,1,1504,1248,1696,1248,48
1,108,1,2,4832,2528,5088,2528,64
1,102,2,3,320,384,384,384,64
1,109,2,3,1952,1568,2336,1568,64
```
*`data/game/npc_spawn.csv:1-10`*


`WorldId`로 월드를 가른다. 같은 배치가 월드 2에는 `NpcId`가 100씩 큰 번호(201~216)로 한 번 더 있다. 월드마다 Game DB가 따로이므로(`NpcSpawn`의 기본 키가 `NpcId` 하나다) 번호가 겹치지 않아도 되지만 사람이 헷갈리지 않게 대역을 나눈 것이다. 이 표에서 읽을 것은 세 가지다.

- **순찰 거리가 NPC마다 다르다.** 101번 슬라임은 (320, 640)과 (384, 640) 사이 64픽셀을 속도 64로 오가고(1초), 104번 들개는 (4512, 1056)에서 (4512, 1952)까지 896픽셀을 속도 80으로 오간다(편도 11.2초). 같은 `FieldNpc.Tick` 코드가 데이터에 따라 전혀 다른 움직임을 낸다.
- **순찰은 직선 왕복이다.** 스폰 지점과 순찰 지점 두 점뿐이다. 경로(여러 점)도, 방랑(무작위 이동)도 없다.
- **배치 줄 하나가 곧 `NpcId`다.** 이 번호가 그대로 AOI 패킷과 `AttackNpcRequest.NpcId`와 보상 멱등 키에 쓰인다(`FieldNpc.NpcId`).

이 줄들은 `NpcSpawnData`로 옮겨진다.

```csharp
public sealed class NpcSpawnData { public long NpcId { get; set; } public int MapId { get; set; } public int NpcTypeId { get; set; } public float SpawnX { get; set; } public float SpawnY { get; set; } public float PatrolX { get; set; } public float PatrolY { get; set; } public float MoveSpeed { get; set; } public float PositionX { get; set; } public float PositionY { get; set; } public byte PatrolTarget { get; set; } public long StateVersion { get; set; } }
```
*`SharedProtocol/NpcServiceDtos.cs:8-8`*


한 줄이라 길지만 열두 개 속성을 나눠 읽으면 된다. `NpcId`·`MapId`·`NpcTypeId`·`SpawnX/Y`·`PatrolX/Y`·`MoveSpeed`는 CSV에서 온 **배치 자료**이고, `PositionX/Y`·`PatrolTarget`·`StateVersion`은 **NPCServer가 저장하는 상태**다. 같은 DTO 하나에 둘이 섞여 있어서 Field는 뒤의 세 값을 쓰지 않는다. 17.4.1절에서 Field가 `PositionX`를 일부러 덮어쓰는 줄을 볼 때 이 구분이 중요해진다.

기획자가 CSV를 잘못 적으면 NPC가 벽 속에 배치될 수 있다. 데이터 파이프라인의 검증이 이것을 잡는다.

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
```
*`tools/DataPipeline/GameDataSet.cs:210-219`*


종류 번호, 맵 번호, 스폰 좌표, 순찰 좌표를 검사하고 하나라도 틀리면 `--import` 전에 오류로 걸린다. 주석이 말하듯 걸을 수 없는 칸의 NPC는 **오류 없이 그냥 나오지 않기** 때문이다(17.4.1절에서 Field도 같은 이유로 걸러 낸다). 다만 이 검증이 보는 것은 **두 끝점**뿐이다.

> **코드에서 찾은 약점 (데이터 검증)**: 스폰 지점과 순찰 지점이 각각 걸을 수 있는 칸이어도 **둘 사이의 직선이 막혀 있을 수 있다**. 그러면 NPC는 벽에 닿는 틱에 목표를 반전시키고 되돌아가므로 한쪽 끝점에 영영 닿지 못한다(17.4.2절). 오류는 나지 않는다. 또 `MoveSpeed`에는 범위 검사가 없다. 14장이 `MoveSpeed`를 크게 적으면 한 걸음이 타일 한 칸(64픽셀)을 넘어 벽을 통과할 수 있다고 지적한 것과 같은 문제가 NPC에도 있다. 순찰 NPC의 한 걸음은 `MoveSpeed x 0.05`이므로 속도 1,280 이상이어야 64픽셀을 넘지만, 막는 코드는 없다.

### 17.3.3 드롭 표: `npc_drop.csv`

```csv
NpcTypeId,ItemCode,Permille
1,3001,600
1,2101,30
2,3002,500
2,2501,25
3,3003,400
5,2104,80
6,2105,70
```
*`data/master/npc_drop.csv:1-8`*


줄 하나는 "이 종류를 잡았을 때 이 아이템이 나올 확률"이다. `Permille`은 **천분율**이어서 600은 60%, 30은 3%다. 판정은 이렇게 한다.

```csharp
    /// <summary>드롭 표의 각 줄을 독립적으로 굴린다. 한 번의 처치에서 여러 종류가 같이 나올 수 있다.</summary>
    public int[] RollDrops(int npcTypeId, Random random)
    {
        if (!_drops.TryGetValue(npcTypeId, out var entries)) return [];
        return entries.Where(entry => random.Next(1000) < entry.Permille).Select(entry => entry.ItemCode).ToArray();
    }
```
*`FieldServer/World/NpcTypeCatalog.cs:31-36`*


- **줄마다 독립으로 굴린다.** `random.Next(1000) < entry.Permille`가 줄마다 따로 참 거짓이 된다. 한 번 잡았을 때 슬라임이 `3001`과 `2101`을 **둘 다** 떨어뜨릴 수도, 둘 다 안 떨어뜨릴 수도 있다. 한 처치에서 정확히 하나가 나오는 가중치 추첨이 아니라는 뜻이다.
- **`Permille`이 1000이면 반드시 나오고 0이면 나오지 않는다.** 단위 테스트가 이 경계를 고정한다(`FieldNpcTests`의 "드롭 확률이 1000이면 반드시 나오고 0인 표는 비어 있다").
- **굴림은 서버만 한다.** `NpcTypeCatalog`의 클래스 주석이 말하듯 클라이언트는 결과만 통보받는다. `Random.Shared`를 쓰므로 같은 처치를 다시 굴리면 결과가 달라질 수 있고, 이것이 보상을 두 번 주지 않는 쪽으로 작용하는 이유는 [19장](../part5-content/ch19-combat-growth.md)에서 `RequestConflict`와 함께 본다.

종류별로 줄 수와 확률 합을 세어 보면 한 번 처치로 기대되는 드롭 개수가 나온다.

| 종류 | 드롭 줄 수 | 확률 합(‰) | 처치 한 번에 기대되는 드롭 개수 |
| --- | ---: | ---: | ---: |
| 1 슬라임 | 9 | 714 | 0.71 |
| 2 들개 | 9 | 609 | 0.61 |
| 3 훈련 허수아비 | 1 | 400 | 0.40 |
| 4 동굴 수호 골렘 | 41 | 2,540 | 2.54 |
| 5 동굴 박쥐 | 15 | 1,294 | 1.29 |
| 6 늪 고블린 | 23 | 1,616 | 1.62 |
| 7 오우거 군주 | 41 | 2,790 | 2.79 |

(**[도출]**: `npc_drop.csv`를 종류별로 세어 합한 값이다. 줄이 독립이므로 기대 개수는 확률 합을 1000으로 나눈 값이다. 합 139줄은 Field 기동 로그의 `Drops=139`와 같다.)

골렘과 오우거는 확률 1000(반드시)인 줄이 있어 어떤 처치에서도 최소 한 개를 준다. 아래쪽의 `2113`, `2213` 같은 줄들은 12~20‰짜리 희귀 줄이다. 이 확률의 감각을 코드로 확인하는 연습은 17.10절의 도전 과제에 있다.

### 17.3.4 표에서 메모리까지

세 장의 표는 이렇게 Field의 메모리까지 온다.

```mermaid
flowchart LR
  CSV["CSV 세 장<br/>npc_type · npc_drop · npc_spawn"] -->|"DataPipeline<br/>--validate --import"| DB[("Master DB<br/>NpcType · NpcDrop<br/>Game DB<br/>NpcSpawn · NpcState")]
  DB --> W["DBWorker"]
  W -->|"POST /internal/combat/catalog"| F1["Field<br/>NpcTypeCatalog"]
  W -->|"POST /internal/npcs/spawns<br/>(lease 없음)"| F2["Field<br/>FieldWorld.LoadNpcs"]
  W -->|"acquire → load<br/>(맵 lease)"| N["NPCServer<br/>NpcState 목록"]
```

종류·드롭 표(`catalog`)와 배치(`spawns`)가 **두 번의 별도 호출**이라는 점이 이 장 전체에서 가장 중요한 기동 순서의 근거다. 다음 절에서 이 순서를 코드로 본다. 그리고 `DataPipeline`이 CSV를 DB에 반영할 때 `NpcState`는 **없을 때만** 만든다. 배치(`NpcSpawn`)는 기획 자료지만 현재 위치는 런타임 상태이고, 반영할 때마다 덮어쓰면 NPC가 원위치로 순간이동하기 때문이다.

```csharp
            // NpcState 는 진행 중인 위치라 덮어쓰지 않는다. 없을 때만 만든다.
            // PostgreSQL 은 인용하지 않은 식별자를 소문자로 접으므로 표·칸 이름을 모두 인용한다.
            await ExecuteAsync(connection, transaction,
                $"INSERT INTO {Q("NpcState")} ({Q("NpcId")},{Q("PositionX")},{Q("PositionY")},{Q("PatrolTarget")},{Q("StateVersion")})"
                + $" SELECT @id,@x,@y,0,0 WHERE NOT EXISTS (SELECT 1 FROM {Q("NpcState")} WHERE {Q("NpcId")}=@id)", token,
                ("@id", spawn.NpcId), ("@x", spawn.SpawnX), ("@y", spawn.SpawnY));
```
*`tools/DataPipeline/GameDataImporter.cs:108-113`*


이 `NpcState`를 실제로 읽는 쪽은 NPCServer뿐이라는 것을 17.6.5절에서 확인한다.

---

## 17.4 Field 안의 NPC

활성 맵의 NPC는 `FieldWorld`의 `_npcs` 사전(`NpcId` → `FieldNpc`)에 산다. 이 절은 그 사전이 어떻게 채워지고, 매 틱 NPC가 어떻게 움직이고, 죽었다 돌아오는 동안 무슨 일이 일어나는지를 본다. `FieldNpc`의 속성 목록과 `TakeDamage`·`Respawn`은 [13.3.5절](ch13-player-world-model.md)이 이미 설명했으므로 여기서는 반복하지 않는다.

### 17.4.1 기동: 표를 읽는 순서가 곧 정확성이다

Field가 시작하면 `ExecuteAsync`가 카탈로그 적재를 **배경 작업으로** 띄우고 곧바로 틱 루프로 들어간다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        // 카탈로그는 배경에서 읽는다. 아직 못 읽었어도 이동·전투 tick은 그대로 돈다.
        LoadCatalogsAsync(token).Observe(_logger, "catalog load");
```
*`FieldServer/World/FieldRuntime.cs:1297-1300`*


따라서 서버가 막 떴을 때는 **NPC가 아직 없을 수 있다.** 적재가 끝나기 전에 입장한 플레이어는 빈 들판에 선다. 적재 함수는 스킬, 전투 수치, NPC 배치의 순서로 읽는다. NPC 부분을 보자.

```csharp
            // NPC 배치는 전투 수치보다 뒤에 읽어야 한다. NPC의 최대 HP가 NpcType 표에서 오기 때문이다.
            for (var attempt = 1; attempt <= 3 && !token.IsCancellationRequested; attempt++)
            {
                var loaded = await _dbWorker.NpcSpawnsAsync(_options.WorldId, _options.ServedMapIds, token);
                if (loaded.Result == 0 && loaded.Data is not null)
                {
                    await OnLoopAsync(() => { _world.LoadNpcs(loaded.Data.Npcs); return 0; }, token);
                    _logger.LogInformation("NPC spawns loaded. Count={Count} Maps={Maps}", _world.NpcCount, string.Join(",", _options.ServedMapIds));
                    return;
                }
                if (attempt == 3) _logger.LogWarning("NPC spawn load failed. This field has no NPCs.");
                else await Task.Delay(TimeSpan.FromSeconds(attempt), token);
            }
```
*`FieldServer/World/FieldRuntime.cs:989-1001`*


- **989행 주석**이 순서의 이유다. NPC의 최대 HP가 `NpcType` 표에서 오므로 **종류 표를 먼저** 적재해야 한다. 순서가 뒤집히면 `FieldNpc`가 `Fallback`(HP 30)으로 만들어진다.
- **990행** 최대 3번 시도한다. 중간에 `Task.Delay(TimeSpan.FromSeconds(attempt))`로 1초, 2초 쉰다(1000행).
- **995행** 적재한 NPC를 `FieldWorld`에 넣는 일은 `OnLoopAsync`로 **게임 루프 위에서** 한다. NPC 사전을 만지는 스레드가 루프 하나뿐이라는 규칙([12장](ch12-tick-loop.md))을 기동 코드도 지킨다.
- **999행** 세 번 다 실패하면 경고 한 줄을 남기고 **그대로 끝난다.** 다시 시도하는 코드가 없으므로 이 Field는 재시작할 때까지 NPC 없이 돈다.

`FieldWorld.LoadNpcs`가 배치 자료를 `FieldNpc`로 바꾼다.

```csharp
    /// <summary>이 Field가 맡은 맵의 NPC를 배치 자료로 만든다. 시작할 때 한 번 부른다.</summary>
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
*`FieldServer/World/FieldWorld.cs:71-84`*


- **74~75행**이 `_npcs`와 `_npcGrid`(NPC 시야 격자)를 비운다. 이미 NPC가 있어도 **통째로 갈아엎는다.** 이 함수는 기동 때 한 번만 부른다.
- **76행** `Where(...)`가 스폰 지점과 순찰 지점이 걸을 수 없는 칸인 배치를 **조용히 거른다.** 로그가 없어서 CSV에 열여섯 줄을 적고 Field가 열다섯 마리만 띄우면 이유를 알 방법이 로그에 없다. 데이터 검증(17.3.2절)을 통과한 자료라면 일어나지 않아야 하지만, 맵 자료가 바뀐 뒤 CSV를 다시 검증하지 않으면 일어난다.
- **78~79행** `spawn.PositionX = spawn.SpawnX`로 **현재 위치를 스폰 지점으로 덮어쓴다.** `NpcSpawnData`에는 `PositionX`가 들어올 수 있지만(NPCServer가 저장한 값) Field가 읽는 `/internal/npcs/spawns` 응답은 그 값을 채우지 않고, 그 응답을 채웠더라도 이 두 줄이 지운다. Field의 NPC는 **언제나 스폰 지점에서 시작한다.**
- **80행** `_npcTypes.For(spawn.NpcTypeId)`가 종류를 찾는다. 모르는 번호면 `Fallback`이다. 종류 표 적재가 실패했을 때도 같다.

이 흐름에서 코드로 확인되는 약점이 둘 있다.

> **코드에서 찾은 약점 (기동 실패가 조용하다)**
> 1. ~~**종류 표 적재가 3번 실패하면 NPC는 전부 `Fallback`으로 만들어진다.**~~ **고침.** 지금 Field는 표를 읽을 때까지 NPC를 만들지 않는다. NPC 배치는 전투 표를 읽은 **뒤에** 읽고(`LoadUntilSucceedsAsync`), 전투 표 적재가 실패하면 성공할 때까지 재시도하며 readiness 503과 입장 거절로 드러낸다(23장 23.5.4절). 서버가 준비되지 않은 동안은 NPC도 없다. 다만 `FieldNpc`가 종류를 생성자에서 한 번 붙잡는다는 점은 그대로다. 배치가 가리키는 `NpcTypeId`가 표에 없으면 `Fallback`으로 만들어지며, 이는 `--validate`가 막는다.
> 2. **Field의 readiness는 NPC와 무관하다.** `AddServiceCheck`는 틱과 DBWorker 도달 가능성만 본다. NPC가 하나도 없는 Field도 `ready 200`을 낸다. Field는 NPC 수를 지표로 내지도 않는다(`NPCServer`의 `npc.count`와 대조된다). 배포 도구가 "NPC가 떴는가"를 확인할 방법은 기동 로그의 `NPC spawns loaded. Count=7`뿐이다.

**[실행 확인]** 집필 중 DBWorker와 Field를 띄워 보니 이 로그가 그대로 나왔다(맵 1만 맡은 Field 한 대).

```text
Skill catalog loaded. Count=10
Combat catalog loaded. ClassStats=30 NpcTypes=7 Drops=139
NPC spawns loaded. Count=7 Maps=1
```

종류 7, 드롭 139줄, 맵 1의 NPC 7마리다. 17.3.3절의 합계(139)와 17.2.1절의 맵 1 마리 수(7)가 로그와 일치한다.

### 17.4.2 순찰: 두 점 사이를 오가는 것이 전부다

`FieldWorld.Tick`은 NPC를 **플레이어보다 먼저** 돌린다.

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


- **91~93행** 사전의 모든 `FieldNpc`가 매 틱 `Tick`을 부른다. NPC 수만큼 틱 비용이 늘어난다(이 저장소의 규모, 맵당 몇 마리에서는 문제가 되지 않는 것으로 읽히지만 NPC 수에 따른 틱 시간은 측정하지 않았다).
- **95행** 살아 있으면 격자에 현재 위치를 **다시 놓는다.** 섹터를 넘지 않는 이동은 격자가 아무 일도 하지 않는다([16장](ch16-aoi.md)).
- **96행** 죽었으면 격자에서 **뺀다.** 그러면 시야 계산이 살아 있는 NPC만 후보로 본다. 이 한 줄이 "죽은 NPC가 구경꾼의 화면에서 사라지는" 이유다(17.5.5절).

`FieldNpc.Tick`이 한 틱의 순찰을 계산한다.

```csharp
    public void Tick(long timestamp)
    {
        if (!Alive)
        {
            if (_time.GetElapsedTime(_diedAtTimestamp, timestamp) >= TimeSpan.FromMilliseconds(Type.RespawnMs)) Respawn();
            return;
        }

        var targetX = _patrolTarget == 0 ? _spawn.SpawnX : _spawn.PatrolX;
        var targetY = _patrolTarget == 0 ? _spawn.SpawnY : _spawn.PatrolY;
        var dx = targetX - X;
        var dy = targetY - Y;
        var distance = MathF.Sqrt(dx * dx + dy * dy);
        if (distance <= 0.01f) { _patrolTarget = (byte)(1 - _patrolTarget); return; }

        var step = Math.Min(_spawn.MoveSpeed * (float)FieldWorld.TickPeriod.TotalSeconds, distance);
        var x = X + dx / distance * step;
        var y = Y + dy / distance * step;
        if (!MapCatalog.IsWalkable(MapId, x, y)) { _patrolTarget = (byte)(1 - _patrolTarget); return; }
        Facing = WorldCoordinate.EncodeFacing(x - X, y - Y, Facing);
        X = x;
        Y = y;
    }
```
*`FieldServer/World/FieldNpc.cs:37-59`*


![순찰 한 구간의 틱과 걸음, 도착 뒤 한 틱 멈춤](../images/ch17-patrol-geometry.svg)

- **39~43행** 죽어 있으면 이동하지 않고 경과 시간만 본다. `GetElapsedTime(_diedAtTimestamp, timestamp)`는 단조 증가 눈금의 차이(벽시계가 아니다)이고 `RespawnMs` 이상이면 `Respawn()`한다.
- **45~46행** 목표는 `_patrolTarget`이 0이면 스폰 지점, 1이면 순찰 지점이다.
- **49~50행** 남은 거리가 0.01 이하면 **목표만 반전하고 이동 없이 끝낸다.** 도착한 틱이 아니라 **도착한 다음 틱**에 일어난다. 그래서 끝점마다 한 틱을 제자리에 선다.
- **52행** 걸음은 `min(속도 x 틱 길이, 남은 거리)`다. 틱 길이를 `FieldWorld.TickPeriod`(50ms)에서 가져오므로 12장이 말한 "고정 틱"이 여기서도 작동한다. 남은 거리로 자르므로 끝점을 **넘지 않고 정확히 도착**한다.
- **55행** 도착점이 걸을 수 없으면 이동하지 않고 목표를 반전한다. 길찾기는 없다. 벽에 막히면 그냥 돌아선다.
- **56행** 이동 방향으로 `Facing`(1바이트 각도)을 갱신한다. 클라이언트가 NPC를 어느 쪽으로 그릴지에 쓰이고, AOI 델타가 이 값을 싣는다.

**[실행 확인]** 101번 슬라임(속도 64)의 `FieldNpc`를 `FakeTimeProvider`로 50ms씩 돌려 보았다. 틱 1에서는 x가 320.00 그대로다. **시작 목표가 스폰 지점이라 이미 도착한 상태**이기 때문이고, `FieldNpc`가 `spawn.PatrolTarget`(Field가 만드는 배치에는 0)으로 시작하는 결과다. 틱 2부터 323.2, 326.4로 틱당 3.2픽셀씩 가서 틱 21에 384.00에 도착하고, 틱 22는 384.00 그대로(목표 반전)이며, 틱 23에 380.8로 되돌아간다. 제자리에 선 틱은 1, 22, 43이었다. 한 구간이 20틱(1초)이 아니라 **21틱(1.05초)**인 이유가 이 정지 틱이다.

NPC끼리, 또는 NPC와 플레이어 사이의 **충돌은 없다.** `IsWalkable`은 지형과 정적 오브젝트만 본다. NPC는 플레이어를 통과해 지나가고, 두 NPC가 같은 자리에 겹쳐도 상관하지 않는다. 몸집이 있는 NPC나 길막이 NPC가 필요해지면 이 판정에 동적 충돌을 넣어야 하고, 그것은 틱 비용을 NPC 수의 제곱에 가깝게 키우는 변경이다.

### 17.4.3 NPC의 생애와 재생성

`FieldNpc`가 겪는 상태를 순찰 방향까지 풀어서 그리면 이렇다. 13장의 상태도가 "살아 있음/죽음" 두 상태를 그렸다면, 이 그림은 살아 있는 동안 어느 변수가 움직이는지를 더한다.

```mermaid
stateDiagram-v2
  [*] --> 스폰으로: LoadNpcs<br/>Hp = MaxHp, 위치 = 스폰
  state 살아있음 {
    스폰으로 --> 순찰지점으로: 스폰에 도착한 다음 틱<br/>목표 반전
    순찰지점으로 --> 스폰으로: 순찰 지점에 도착한 다음 틱<br/>목표 반전
    스폰으로 --> 순찰지점으로: 가는 길이 막힘<br/>목표 반전
    순찰지점으로 --> 스폰으로: 가는 길이 막힘<br/>목표 반전
  }
  살아있음 --> 죽음: TakeDamage로 HP 0<br/>DeathSequence 증가, 사망 시각 기록
  죽음 --> 스폰으로: Tick에서 RespawnMs 경과<br/>HP 최대, 스폰 위치, 목표 = 스폰
```

그림으로 보는 한 사이클의 시간 배치는 아래와 같다. 값은 위에서 직접 돌린 `FieldNpc`의 결과이고(타격 간격 600ms는 전사의 쿨다운), 세로선이 지금 시각이다.

![슬라임이 맞고 죽고 5초 뒤 돌아오는 한 사이클](../images/ch17-npc-respawn-timeline.svg)

- **죽는 순간**(1.8초): `TakeDamage`가 HP를 0으로 만들고 사망 시각과 `DeathSequence`를 남긴다. 같은 틱의 `FieldWorld.Tick`이 NPC를 격자에서 뺀다. 구경꾼에게는 다음 AOI 주기에 Leave가 간다.
- **죽어 있는 동안**: `Tick`은 아무것도 계산하지 않고 경과 시간만 비교한다. 비용은 거의 0이다.
- **돌아오는 순간**(6.8초): 틱 간격(50ms) 단위로 검사하므로 실제 재생성은 사망 후 `RespawnMs` 이상, 최대 한 틱 뒤다. `Respawn()`이 HP를 채우고 스폰 위치로 옮기고 `SnapshotVersion`을 올린다. 같은 틱의 `FieldWorld.Tick`이 다시 격자에 넣고, 다음 AOI 주기에 Enter가 간다.

**[실행 확인]** 같은 실험에서 마지막 타격 시각으로부터 50ms씩 틱을 돌렸더니 정확히 5000ms에서 `alive=True, hp=30, x=320`이 되었다(`FieldNpcTests`의 "리스폰은 표의 RespawnMs가 지나야 일어난다"가 4999ms와 5000ms의 경계를 같은 방식으로 고정한다). `SnapshotVersion`은 타격 4번(4), 반격 2번(2), 재생성 1번(1)을 합쳐 7이었다. **HP가 변하거나 반격하거나 재생성할 때마다 번호가 오르므로** 시야 계산이 "이 NPC의 상태 쪽이 바뀌었다"를 번호 비교 하나로 알 수 있다.

재생성에는 두 가지 설계 선택이 숨어 있다.

- **재생성 위치는 늘 스폰 지점이다.** 죽은 자리가 아니다. 순찰 지점 근처에서 죽어도 스폰 지점에서 돌아온다. 보스를 같은 자리에서 잡게 하려는 흔한 설계와 맞고, 죽은 자리에서 파밍하는 "자리 선점"을 막는다.
- **재생성 타이머는 Field 메모리의 시각 하나(`_diedAtTimestamp`)다.** Field가 죽으면 이 타이머도 사라진다(17.7.1절).

### 17.4.4 시야로 나가는 길

NPC가 구경꾼의 화면에 나가는 경로는 `SessionVision`과 `AoiPublisher`가 맡는다. 그 원리는 [16장](ch16-aoi.md)이 풀고, 여기서는 NPC 쪽 규칙만 짚는다. `FieldNpc`는 시야 패킷에 실릴 두 가지 모양을 만든다.

```csharp
    /// <summary>시야에 처음 들어온 상대에게 보낼 전체 상태. 담을 그릇은 호출자가 재사용한다.</summary>
    public void FillEnter(NpcEnterData data)
    {
        data.NpcId = NpcId;
        data.NpcTypeId = _spawn.NpcTypeId;
        data.X = WorldCoordinate.Encode(X);
        data.Y = WorldCoordinate.Encode(Y);
        data.Facing = Facing;
        data.Hp = Hp;
        data.MaxHp = Type.MaxHp;
        data.AttackSequence = AttackSequence;
    }
```
*`FieldServer/World/FieldNpc.cs:92-103`*


```csharp
    public void FillDelta(NpcDeltaData data, bool includeState)
    {
        data.NpcId = NpcId;
        data.X = WorldCoordinate.Encode(X);
        data.Y = WorldCoordinate.Encode(Y);
        data.Facing = Facing;
        data.State = includeState ? new NpcStateDelta { Hp = Hp, AttackSequence = AttackSequence } : null;
    }
```
*`FieldServer/World/FieldNpc.cs:105-112`*


- **`FillEnter`는 전체 상태다.** HP, 최대 HP, 종류 번호, 공격 순번까지 모두 싣는다. NPC가 시야에 처음 들어오거나 **재생성해서 다시 들어올 때** 쓰인다.
- **`FillDelta`는 위치만이 기본이고 HP·공격 순번은 `includeState`가 참일 때만 싣는다.** `AoiPublisher`는 세션이 마지막으로 본 `SnapshotVersion`과 NPC의 현재 값이 다르면 참으로 넘긴다. 위치는 거의 매 주기 바뀌지만 HP는 가끔 바뀌므로 델타의 크기를 줄이는 장치다.
- **`AttackSequence`는 "공격이 일어났다"의 표식이다.** 클라이언트(`OnlineVision.cs:213`)는 이 번호가 이전보다 커졌을 때 공격 연출을 재생한다. 서버는 "반격이 일어났다"를 이벤트 패킷으로 보내지 않고 **번호를 올려 두는 것**으로 알린다. 시야 패킷이 하나 유실되어도 다음 패킷에서 번호가 이미 올라 있으므로 상태가 맞춰진다는 장점이 있고, 번호가 한 주기 사이에 두 번 올라도 연출은 한 번만 재생된다는 단점이 있다.

NPC 한 패킷에 실리는 최대 수는 `AoiPublisher`의 `MaxNpcEntersPerPacket = 100`, `MaxNpcDeltasPerPacket = 150`이다. 한 시야에 NPC가 수백 마리 들어와도 패킷이 쪼개져 나간다.

---
## 17.5 맞으면 반격한다

이 저장소의 NPC는 **먼저 덤비지 않는다.** 순찰만 하다가 누가 때리면 되받아치고, HP가 0이 되면 죽는다. 이 절은 그 한 사이클을 "누가 어느 시점에 무엇을 하는가"로 본다. 공격 요청이 커맨드로 큐에 들어가 틱의 커맨드 단계에서 처리되는 뼈대는 [12.3.5절](ch12-tick-loop.md)이 코드로 풀었으므로, 여기서는 그 뼈대 위에서 **NPC 쪽에서 일어나는 일**과 **틱 밖으로 나가는 순간**에 집중한다.

### 17.5.1 한 사이클의 순서

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant L as Field 틱 (커맨드 단계)
  participant N as FieldNpc
  participant D as DBWorker
  C->>L: AttackNpcRequest(NpcId) — 큐에 쌓인다
  Note over L: 쿨다운·대상·사거리 검사<br/>통과하면 공격 쿨다운 시작
  L->>N: TakeDamage(max(1, 공격 - 방어))
  alt HP가 남았다
    L->>N: TryBeginAttack() — 반격 쿨다운 확인
    N-->>L: true면 AttackSequence 증가
    Note over L: player.ApplyDamage(반격 피해)<br/>HP 0이면 OnPlayerDied
  else HP가 0이 되었다
    N-->>L: DeathSequence 증가, 사망 시각 기록
    Note over L: Kill 정보를 들고 틱 밖으로
    L->>D: RewardAsync(KillRequestId, 경험치, 골드, 드롭)
    D-->>L: CombatRewardData (한 트랜잭션)
    Note over L: 다음 틱 커맨드 단계에서<br/>ApplyReward, NpcKilled 방송
  end
```

번호 1~4(검사·피해·반격 또는 사망 판정)가 **한 틱의 커맨드 단계 안**에서 끝난다. 서버 간 왕복은 하나도 없다. 5번 이후(보상)만 틱 밖에서 DBWorker를 부르고, 응답이 오면 다시 틱의 커맨드 단계에서 결과를 적용한다. 앞 절의 데이터가 이 코드에서 쓰이는 지점은 다음과 같다. 피해 식은 방어 표(`NpcType.Defence`)에서, 반격 세기는 공격 표(`NpcType.Attack`)에서, 반격 간격은 쿨다운 표(`AttackCooldownMs`)에서 온다.

### 17.5.2 반격의 코드

반격은 `Strike`가 NPC에 피해를 넣은 뒤 NPC가 아직 살아 있을 때만 부른다. 12.3.5절이 `Strike`의 전체를 보였으니 반격만 다시 본다.

```csharp
    /// <summary>NPC는 맞았을 때만 반격한다. 추적·선공 AI는 넣지 않는다.</summary>
    private void Retaliate(PlayerState player, FieldNpc npc, long timestamp)
    {
        if (!npc.TryBeginAttack(timestamp)) return;
        player.ApplyDamage(CombatFormula.Damage(npc.Type.Attack, player.Defence), _time.GetUtcNow().ToUnixTimeMilliseconds(), out var died);
        if (died) OnPlayerDied(player, npc.NpcId);
    }
```
*`FieldServer/World/FieldRuntime.cs:281-287`*


이 함수에는 **대상 선택이 없다.** `player`는 지금 NPC를 때린 바로 그 플레이어이고, NPC는 "누구를 노릴까"를 기억하지 않는다. 반격 여부는 `FieldNpc.TryBeginAttack`이 정한다.

```csharp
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
*`FieldServer/World/FieldNpc.cs:72-81`*


- **75행** 죽었거나 공격력이 0 이하면 거절한다. 17.3.1절의 허수아비(`Attack = 0`)가 반격하지 않는 이유가 이 한 줄이다.
- **76행** 쿨다운이다. `_lastAttackTimestamp`가 0이 아니고 마지막 반격 이후 `AttackCooldownMs`가 지나지 않았으면 거절한다. 주석이 이유를 말한다. 쿨다운이 없으면 연타로 "무한 반격"을 유도해 플레이어를 죽이는 길이 열린다. 거꾸로 플레이어가 NPC를 연타해도 NPC의 반격 횟수는 쿨다운이 정한 만큼만 나간다.
- **77~79행** 반격이 성립하면 마지막 반격 시각을 갱신하고 `AttackSequence`와 `SnapshotVersion`을 올린다. 올린 번호는 다음 AOI 주기에 델타로 나가 구경꾼의 화면에서 NPC가 공격 연출을 한다(17.4.4절).
- 반격 쿨다운은 **NPC 한 마리당 하나**다. 두 플레이어가 같은 NPC를 때리면 반격은 1초(슬라임이면)에 한 번만 나가고, 쿨다운이 풀린 뒤 **먼저 때린 사람**이 맞는다. 파티 사냥에서 NPC의 반격이 특정 한 명에게 고정되지 않고 쿨다운이 풀릴 때마다 가장 먼저 때린 사람에게 떨어진다는 뜻이다(코드에서 도출한 동작이고 직접 확인하지 않았다).

**[실행 확인]** 17.4.3절의 실험 결과가 이 규칙을 숫자로 보여 준다. 레벨 1 전사(공격 쿨다운 600ms)가 슬라임을 0, 600, 1200, 1800ms에 때렸을 때 타격마다 (실제 피해, 남은 HP, 반격 여부)는 (9, 21, 예), (9, 12, 아니오), (9, 3, 예), (3, 0, 해당 없음)이었다. 첫 타격은 쿨다운이 비어 있어 반격이 나갔고, 600ms 타격은 1000ms 쿨다운 안이라 못 나갔고, 1200ms 타격은 쿨다운이 지나 나갔고, 마지막 타격은 슬라임을 죽였으므로 반격할 수 없다. 슬라임의 반격은 공격 5에서 전사 방어 5를 뺀 0이지만 `Damage`가 최소 1을 보장해 **1**씩 들어간다.

### 17.5.3 반격의 거리와 대상

코드를 읽으면 반격에는 **사거리가 없다**는 것이 보인다. `Retaliate`는 거리를 검사하지 않는다. 사거리 검사는 그 앞의 `AttackNpcAsync`(기본 공격)와 스킬 사용 경로에 있고, 둘 다 **때리는 쪽**의 사거리를 본다. 레벨 1 기본 공격의 사거리는 80~120픽셀이지만 `skill.csv`에는 사거리 280, 340인 원거리 공격 스킬이 있다. 340픽셀 밖에서 쏴도 NPC에 피해가 들어가고 NPC가 살아 있으면 **340픽셀 떨어진 플레이어가 맞는다.** 이것은 코드를 읽고 도출한 동작이고(`Strike`와 `Retaliate`에 거리 검사가 없다), 직접 실행해 보지는 않았다. 원거리 직업이 근접 NPC의 반격을 받는다는 점은 게임 디자인으로는 어색하지만 코드가 의도적으로 허용한 것인지는 문서에 없다.

NPC가 때릴 수 있는 대상은 **방금 때린 사람 하나**다. 그리고 쫓아오지 않는다. 플레이어가 도망쳐도 NPC는 제자리에서 순찰을 이어 간다. 선공(플레이어가 가까이 오면 먼저 공격)도, 추적도, 어그로 목록도, 귀환(너무 멀리 나가면 돌아가기)도 없다. 코드의 주석이 이 사실을 명시한다. `Retaliate`의 주석은 "추적·선공 AI는 넣지 않는다"이다. YAGNI 원칙에 따라 필요해질 때까지 넣지 않았다는 것이 이 저장소의 입장이고, 상용에서 이것이 얼마나 먼 거리인지는 17.8절에서 본다.

### 17.5.4 사망과 보상으로 이어지는 길

HP가 0이 되면 `Strike`는 `Kill`(NPC 번호, 종류, 몇 번째 죽음인지)을 돌려주고, `AttackNpcAsync`가 틱 밖에서 `GrantKillRewardAsync`를 부른다. 이 장에서 볼 부분은 **NPC 쪽 데이터가 보상 요청에 어떻게 실리는가**뿐이다. 보상 계산·레벨업·인벤토리는 [19장](../part5-content/ch19-combat-growth.md)이 다룬다.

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
```
*`FieldServer/World/FieldRuntime.cs:306-320`*


- **드롭은 Field가 굴린다**(`RollDrops`, 17.3.3절). DBWorker는 굴려진 아이템 목록을 받아 지급만 한다.
- **경험치와 골드는 종류 표 값 그대로**다(`kill.Type.ExpReward`, `GoldReward`). 레벨 차이에 따른 보정은 없다.
- **`RequestId`가 멱등 키다.** 같은 요청이 두 번 가도 영수증이 재생되어 보상이 두 번 들어가지 않는다.

```csharp
    public static string KillRequestId(int worldId, long npcId, long deathSequence, long characterId, long ownerEpoch)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"kill:{worldId}:{npcId}:{deathSequence}:{characterId}:{ownerEpoch}")).AsSpan(0, 16)).ToLowerInvariant();
```
*`FieldServer/World/FieldRuntime.cs:415-417`*


키는 **월드, NPC, 몇 번째 죽음, 처치자 캐릭터, writer lease의 epoch**를 모두 해시에 넣는다. `DeathSequence`는 `FieldNpc`의 메모리 값이라 Field를 재시작하면 0부터 다시 시작한다(17.7.1절). 그러면 재시작 전후에 "같은 NPC의 1번째 죽음"이 두 번 생기고, 같은 캐릭터가 같은 키로 보상을 다시 받을 수 있게 된다. **`OwnerEpoch`가 키에 들어 있는 이유가 이것이다.** Field가 재시작되면 캐릭터는 다시 입장해야 하고, 입장할 때마다 writer lease의 epoch가 오르므로 키가 달라진다. 이 해석은 키 정의 위의 주석("같은 writer lease 안의 같은 NPC 죽음이면 재시도해도 같은 값")과 코드에서 도출한 것이고, 문서가 이유를 따로 적지는 않았다.

> **문서와 코드가 어긋나는 곳**: `docs/combat-system.md` 6절은 멱등 키를 `kill:{worldId}:{npcId}:{deathSequence}`의 해시로 설명한다. 실제 코드의 키는 처치자 캐릭터와 `OwnerEpoch`까지 포함한다(위 코드). 세 항짜리 `KillRequestId(worldId, npcId, deathSequence)` 오버로드가 남아 있지만 그 오버로드는 두 항을 0으로 채운 값을 내며, 보상 요청이 쓰는 것은 다섯 항 쪽이다.

처치의 **판정 시점**도 짚어 둘 만하다. 마지막으로 HP를 0으로 만든 요청의 주인이 처치자다. 데미지 비율에 따른 분배나 "먼저 때린 사람 우선권"은 없다. 파티가 있으면 경험치 일부를 파티원에게 나눈다(`ExpShareTargets`, 22장).

### 17.5.5 코드에서 읽히는 경합: `NpcKilled`와 `Leave`

처치 알림에는 **의도와 다르게 동작할 수 있는** 지점이 있다. 아래는 코드를 따라가 얻은 추론이고 실제 클라이언트로 재현하지 않았다(**[도출]**). 순서를 시간순으로 놓으면 이렇다.

1. 틱 T의 커맨드 단계에서 `Strike`가 NPC의 HP를 0으로 만든다.
2. 같은 틱의 `FieldWorld.Tick`이 죽은 NPC를 `_npcGrid`에서 뺀다(17.4.2절의 96행).
3. 가장 가까운 AOI 주기(2틱에 한 번)의 `Publish`가 각 세션의 시야에서 이 NPC가 **사라졌음**을 발견해 `Leave`를 보내고 세션의 `vision.Npcs`에서 지운다(`AoiPublisher.cs:80-83`). 클라이언트도 `Leave`를 받으면 NPC를 곧바로 지운다(`OnlineVision.cs:69`).
4. 한편 보상 경로는 `OnLoopAsync`(다음 틱의 커맨드 단계를 기다림) → DBWorker 왕복 → 필요하면 인벤토리 조회 → 다시 `OnLoopAsync`를 거친 뒤에야 `NpcKilled`를 만든다. 보통 몇 틱 뒤다.
5. `NpcKilled`는 `ViewersOfNpc`로 정해진 사람에게만 간다. 그 조건이 "처치자 본인이거나 **그 NPC가 아직 자기 시야 집합(`vision.Npcs`)에 있는 사람**"이다(`FieldRuntime.cs:464-465`). 3번에서 이미 지워졌으면 **구경꾼은 `NpcKilled`를 받지 못한다.**
6. 클라이언트는 `NpcKilled`를 받아도 그 NPC가 자기 `_vision.Npcs`에 **아직 있어야** 죽는 연출을 재생한다(`FieldScene.cs:1094`). 3번에서 이미 지웠으면 연출이 없다. 처치자 본인에게도 마찬가지다. 보상 문구("처치! EXP +25 ...")는 `NpcKilled`를 받은 처치자에게 나가지만 죽는 연출은 없을 수 있다.

HP 0인 상태가 **델타로 나가는** 길도 없다. 피해를 입히는 커맨드와 격자에서 빼는 일이 같은 틱 안에 있으므로, AOI가 "HP 0인 NPC"를 한 번도 보지 못하고 곧바로 "안 보임"으로 판단한다. 클라이언트의 `NpcRenderer`는 `Hp <= 0`이면 "death" 상태를 그리도록 되어 있지만(`NpcRenderer.cs:31`) 그 상태가 서버에서 올 길이 막혀 있다. 이 해석이 맞다면 NPC의 죽는 연출은 **보상 응답이 `Leave`보다 먼저 도착하는 운 좋은 경우에만** 보인다. 고치려면 사망 NPC를 몇 주기 동안 격자에 남겨 HP 0 델타를 보내거나, 사망 사실을 시야 집합과 무관하게 맵 전체에 방송하는 쪽으로 가야 한다. `NpcKilled`가 방송 대상을 시야 집합으로 거르는 것은 의도한 최적화인데, 보상 지연이 그 전제를 깨뜨린다.

> **코드에서 찾은 약점 (보상 실패가 조용하다)**: `GrantKillRewardAsync`는 `RewardAsync`가 실패하면 경고 로그 한 줄을 남기고 **그대로 끝난다**(`Kill reward failed`). 재시도가 없고 `NpcKilled`도 나가지 않는다. 이미 NPC는 죽었고 5초 뒤 돌아온다. 처치자는 보상을 받지 못하고, 구경꾼은 NPC가 사라지는 것만 본다. `DbLane.Content` 레인이 가득 차 `Overloaded`가 나면 같은 경로로 떨어진다. 보상 요청은 멱등 키가 있어 **다시 보내도 안전한** 구조인데, 그 안전성을 활용하는 재시도 코드는 Field 쪽에 없다.

---

## 17.6 NPCServer

이제 두 번째 주인공이다. 이름은 NPC "서버"이지만 외부에 노출하는 게임 엔드포인트가 없다. 플레이어도, Gateway도, Field도 이 프로세스에 말을 걸지 않는다. 하는 일은 하나, **맵 소유권(lease)을 얻은 맵의 NPC를 순찰시키고 위치를 저장하는 것**이다.

### 17.6.1 무엇을 맡는가

`NpcOptions`가 이 서버의 설정이고 핵심은 `ActiveMapIds`다.

```csharp
    /// <summary>배포 도구가 정상 종료를 요청할 때 수용할 키.</summary>
    public InternalKeyRing AcceptedKeys { get; set; } = InternalKeyRing.FromPairs([]);

    /// <summary>등록소가 쓰는 Redis 주소. NPCServer 도 자기 주소를 알리고 DBWorker 주소를 여기서 찾는다.</summary>
    public string Redis { get; set; } = string.Empty;

    /// <summary>다른 서버가 이 프로세스를 부를 때 쓸 호스트 이름.</summary>
    public string AdvertiseHost { get; set; } = "127.0.0.1";

    /// <summary>
    /// FieldServer가 맡고 있는 맵. 이 맵의 NPC는 Field가 메모리에서 직접 소유하므로 NPCServer는 건드리지 않는다.
    /// 여기 없는 맵 — Field가 없는 맵 — 의 순찰과 위치 저장만 이 서버가 맡는다.
    /// </summary>
    public List<int> ActiveMapIds { get; set; } = [];
```
*`NPCServer/NpcOptions.cs:10-23`*


`ActiveMapIds`는 **Field가 맡은 맵 목록**이고 이 서버는 그 맵을 건드리지 않는다. 그러면 이 서버가 맡는 맵은 "맵 자료 전체에서 Field가 맡은 맵을 뺀 나머지"다.

```csharp
    /// <summary>이 프로세스가 다툴 맵. Field 가 맡은 맵은 빼고, 맵 자료에 있는 나머지 전부다.</summary>
    private int[] OwnableMaps => [.. MapCatalog.MapIds.Where(mapId => !options.ActiveMapIds.Contains(mapId)).Order()];
```
*`NPCServer/Simulation/NpcLoop.cs:44-45`*


`MapCatalog.MapIds`는 `data/maps/*.json`에서 읽은 전체 맵 번호다. NPCServer도 Field처럼 같은 맵 자료를 읽는다(걸을 수 있는 칸인지 같은 규칙으로 판정하려는 것이다). 기본 설정(`appsettings.json`)은 `ActiveMapIds`에 `[1, 2, 3, 4]`를 적어 두었고 맵 자료도 1~4뿐이므로 **맡을 맵이 0개**가 된다. 이때 서버는 고장 난 것이 아니라고 코드가 따로 처리한다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var owner = $"npc:{Guid.NewGuid():N}";
        var maps = OwnableMaps;
        if (maps.Length == 0)
        {
            // 맡을 맵이 하나도 없다 — 모든 맵을 Field 가 소유한 배치다. 이것은 고장이 아니라 정상이므로
            // readiness 를 내리지 않는다. 다만 "왜 아무 일도 안 하는가"를 로그로 남겨 둔다.
            log.LogInformation("NPC has no map to own; every map is owned by a Field. ActiveMaps={ActiveMaps}",
                string.Join(",", options.ActiveMapIds));
            Status = NpcLoopStatus.Running;
            return;
        }

        log.LogInformation("NPC loop starting. Owner={Owner} Maps={Maps}", owner, string.Join(",", maps));
        await Task.WhenAll(maps.Select(mapId => RunMapAsync(mapId, owner, token)));
```
*`NPCServer/Simulation/NpcLoop.cs:47-62`*


- **51~59행** 맡을 맵이 없으면 이유를 로그로 남기고 상태를 `Running`으로 두고 **바로 끝낸다.** 주석이 이유를 말한다. 모든 맵을 Field가 소유하는 배치는 정상이므로 readiness를 내리면 안 된다. 이 서버는 이 로그 한 줄을 남기고 프로세스만 살려 둔다.
- **61~62행** 맡을 맵이 있으면 `owner`(프로세스마다 새 GUID)를 정하고 **맵마다 독립된 태스크**(`RunMapAsync`)를 띄운다. 맵 하나의 실패나 대기가 다른 맵을 막지 않는다.

`Program.cs`가 서버를 조립하는 모습에서 이 서버의 정체가 보인다.

```csharp
    builder.Services.AddServiceDrain();
    builder.Services.AddHealthChecks()
        // 종료가 시작되면 readiness가 먼저 내려간다. 월드 lease 반납은 NpcLoop의 finally가 이미 한다.
        .AddDrainCheck()
        .AddServiceCheck<NpcLoop>("npc-lease", loop => loop.Status == NpcLoopStatus.Running, GameServerHealthChecks.ReadyTag);
```
*`NPCServer/Program.cs:32-36`*


readiness 검사 `npc-lease`는 `loop.Status == NpcLoopStatus.Running`이다. 그래서 **Standby인 인스턴스는 readiness가 내려가고**(503) liveness는 lease를 보지 않아 살아 있다고 답한다. 배포 도구가 "준비된 인스턴스만 투입한다"고 읽으면 맞는 설계다. 그 외에 `Program.cs`에는 `MapGameServerMetrics`·`MapGameServerHealthChecks`·`MapServiceShutdown` 세 엔드포인트뿐이고 게임용 경로는 없다.

### 17.6.2 맵 하나의 사이클

맵마다 도는 사이클은 다섯 단계다. 획득, 적재, 순찰·저장, (실패 또는 종료 시) 반납, 다시 획득.

![NPCServer가 DBWorker에 acquire, load, save, renew, release를 보내는 시퀀스](../images/ch17-npcserver-cycle.svg)

바깥 루프(`RunMapAsync`)가 사이클을 끝없이 되풀이하고 사이클 사이의 대기를 조절한다.

```csharp
    private async Task RunMapAsync(int mapId, string owner, CancellationToken token)
    {
        var retryDelay = MinRetryDelay;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var progressed = await RunCycleAsync(mapId, owner, token);
                if (progressed) retryDelay = MinRetryDelay;
                await Task.Delay(retryDelay, token);
                if (!progressed) retryDelay = Backoff(retryDelay);
            }
            catch (OperationCanceledException) { return; }
        }
    }
```
*`NPCServer/Simulation/NpcLoop.cs:65-79`*


- 사이클이 **진행했으면**(`progressed`) 대기를 최소값(1초)으로 되돌리고, 진행하지 못했으면 대기를 두 배로 늘려 최대 30초까지 가는 지수 백오프다(`Backoff`).
- 사이클은 `OperationCanceledException`이 날 때만 끝난다. 정상 종료(`token` 취소)가 이 경로다.

사이클 한 번의 본문이다.

```csharp
    private async Task<bool> RunCycleAsync(int mapId, string owner, CancellationToken token)
    {
        var acquired = await db.Acquire(mapId, owner, token);
        if (acquired.Result == (int)CharacterServiceResult.Busy)
        {
            if (StatusOf(mapId) != NpcLoopStatus.Standby) log.LogInformation("NPC lease is unavailable. Map={MapId} Waiting on standby.", mapId);
            SetStatus(mapId, NpcLoopStatus.Standby);
            return true;
        }
        if (acquired.Result != 0 || acquired.Data is null) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC lease acquire failed. Map={MapId} Result={Result}", mapId, acquired.Result); return false; }
        var epoch = acquired.Data.OwnerEpoch;
        try
        {
            var loaded = await db.Load(mapId, owner, epoch, token);
            if (loaded.Result != 0 || loaded.Data is null) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC spawn load failed. Map={MapId} Result={Result}", mapId, loaded.Result); return false; }
            var npcs = loaded.Data.Npcs
                .Where(npc => MapCatalog.IsWalkable(npc.MapId, npc.PositionX, npc.PositionY) && MapCatalog.IsWalkable(npc.MapId, npc.SpawnX, npc.SpawnY) && MapCatalog.IsWalkable(npc.MapId, npc.PatrolX, npc.PatrolY))
                .Select(npc => new NpcState(npc)).ToList();
            SetNpcCount(mapId, npcs.Count);
            SetStatus(mapId, NpcLoopStatus.Running);
            log.LogInformation("NPC lease acquired. Map={MapId} OwnerEpoch={OwnerEpoch} NpcCount={NpcCount}", mapId, epoch, npcs.Count);
            await SimulateAsync(mapId, owner, epoch, npcs, token);
            return true;
        }
        finally { SetNpcCount(mapId, 0); await db.Release(mapId, owner, epoch, CancellationToken.None); }
    }
```
*`NPCServer/Simulation/NpcLoop.cs:82-107`*


- **84~90행** `Acquire`가 `Busy`(이미 남이 쥠)면 **Standby**로 두고 `true`를 돌려준다. 대기해도 "진행한 것"으로 세므로 대기가 늘지 않고 1초마다 다시 시도한다. 17.7.2절의 인계 실험에서 B가 정확히 1초 간격으로 두드리다 가져간 이유다.
- **91행** `Busy`가 아닌 다른 실패(DBWorker 다운 등)는 **Faulted**로 두고 `false`를 돌려주어 백오프를 키운다.
- **95~102행** `Load`가 맵의 NPC 목록을 가져온다. 이때 **걸을 수 있는 칸에 있지 않은 NPC는 거른다**(Field의 `LoadNpcs`와 같은 규칙, 같은 이유다).
- **103행** 순찰·저장 루프(`SimulateAsync`)로 들어가고, 이 호출이 **끝나면**(저장·갱신 실패) 정상 반환한다. 따라서 `true`를 돌려준다.
- **106행** `finally`에서 **무슨 일이 있어도** 맵 lease를 `Release`한다. 취소 중이어도 반납해야 하므로 `CancellationToken.None`을 쓴다. 정상 종료 때 lease가 남지 않는 것은 이 한 줄 덕분이다.

순찰과 저장이 도는 안쪽 루프다.

```csharp
    private async Task SimulateAsync(int mapId, string owner, long epoch, List<NpcState> npcs, CancellationToken token)
    {
        using var timer = new PeriodicTimer(LoopPeriod);
        // 저장·lease 갱신 주기는 "몇 시에 했는가"라 벽시계로 잡는다.
        var nextSave = time.GetUtcNow().AddSeconds(5);
        var previousStart = 0L;
        while (await timer.WaitForNextTickAsync(token))
        {
            // 밀린 정도는 "직전 시작부터 이번 시작까지 - 주기"로 잰다. 음수는 밀린 것이 아니므로 0으로 본다.
            var start = time.GetTimestamp();
            var delay = previousStart == 0 ? TimeSpan.Zero : time.GetElapsedTime(previousStart, start) - LoopPeriod;
            previousStart = start;
            metrics.LoopDelay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero);

            foreach (var npc in npcs) npc.Tick();
            if (time.GetUtcNow() < nextSave) continue;

            nextSave = time.GetUtcNow().AddSeconds(5);
            foreach (var group in npcs.Chunk(16))
            {
                var saved = await db.Save(mapId, owner, epoch, group.Select(npc => npc.Save()).ToList(), token);
                if (saved.Result != 0 || saved.Data is null) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC state save failed. Map={MapId} Result={Result}", mapId, saved.Result); return; }
                foreach (var state in saved.Data.Npcs) npcs.First(npc => npc.Data.NpcId == state.NpcId).Saved(state);
            }
            var renewed = await db.Renew(mapId, owner, epoch, token);
            if (renewed.Result != 0) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC lease renew failed. Map={MapId} Result={Result}", mapId, renewed.Result); return; }
        }
    }
```
*`NPCServer/Simulation/NpcLoop.cs:110-137`*


- **112행** `PeriodicTimer(100ms)`다. Field의 50ms 틱과 달리 100ms이고, 이 서버에는 플레이어 입력도 큐도 없으니 100ms면 충분하다는 판단이다.
- **114행** 저장·갱신 시각은 **벽시계**(`GetUtcNow`)로 잡는다. 주석이 이유를 말한다. 이 값은 "몇 시에 했는가"이므로 단조 눈금(경과 시간)이 아니다. 반면 지연 측정(119~122행)은 단조 눈금을 쓴다.
- **124행** 이 줄이 순찰이다. 맵의 모든 NPC가 `Tick()`을 한 번씩 부른다.
- **125행** 저장 시각이 안 됐으면 `continue`로 다음 틱을 기다린다. 틱 99%는 여기서 끝난다.
- **128~133행** 5초마다 NPC를 **16마리씩** 나눠 `Save`한다. 16은 DBWorker가 한 요청에 받는 상한과 같다(`request.Npcs.Count is 0 or > 16`). 한 번이라도 실패하면 `Faulted`로 두고 `return`해 사이클을 끝낸다. 그러면 `finally`가 lease를 반납하고 바깥 루프가 다시 획득한다.
- **134~135행** 저장이 끝나면 `Renew`로 lease 만료 시각을 뒤로 민다. 갱신이 실패하면(주인이 아니게 됨) 마찬가지로 `Faulted`로 사이클을 끝낸다.

상태를 맵마다 따로 들고 프로세스의 대표 상태를 정하는 함수도 읽어 둘 만하다.

```csharp
    // 맵 하나의 상태가 바뀌면 프로세스 전체 상태를 다시 정한다. 맵마다 다른 스레드가 부른다.
    private void SetStatus(int mapId, NpcLoopStatus status)
    {
        lock (_statusGate)
        {
            _mapStatus[mapId] = status;
            Status = _mapStatus.Values.Contains(NpcLoopStatus.Running) ? NpcLoopStatus.Running
                : _mapStatus.Values.Contains(NpcLoopStatus.Standby) ? NpcLoopStatus.Standby
                : NpcLoopStatus.Faulted;
        }
    }
```
*`NPCServer/Simulation/NpcLoop.cs:144-154`*


맵 중 **하나라도 `Running`이면 프로세스는 `Running`**, 하나도 아니고 `Standby`가 있으면 `Standby`, 그 외는 `Faulted`다. 맵 태스크마다 다른 스레드가 부르므로 `lock`으로 보호한다. 상태 전이는 이렇게 그릴 수 있다.

```mermaid
stateDiagram-v2
  [*] --> Starting: 프로세스 시작
  Starting --> Running: acquire 성공 → load 성공
  Starting --> Standby: acquire가 Busy
  Starting --> Faulted: acquire·load 실패
  Standby --> Running: 주인의 lease가 만료·반납되어 acquire 성공
  Running --> Faulted: save·renew 실패
  Faulted --> Running: 백오프 뒤 다시 acquire·load 성공
  Faulted --> Standby: 다시 시도했더니 남이 쥠
  Running --> [*]: 종료 — finally에서 release
```

`npc_lease_status` 지표가 이 네 상태 중 현재 하나를 1로 낸다. 이 상태는 **맵마다**이고, 프로세스 전체 상태는 위 규칙으로 합친 값이다.

### 17.6.3 DBWorker와의 계약

NPCServer는 Game DB에 직접 닿지 않는다. 모든 호출이 DBWorker의 `internal/npcs/*`로 간다.

```csharp
    private async Task<CharacterServiceResponse<T>> Post<T>(string action, object payload, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"internal/npcs/{action}") { Content = JsonContent.Create(payload) };
            request.Headers.Add(InternalSecurity.KeyHeader, options.InternalKey);
            request.Headers.Add(InternalSecurity.CallerHeader, "npc");
            using var response = await http.SendAsync(request, token);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>(cancellationToken: token) ?? new() { Result = 7 }
                : new() { Result = 7 };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "[DbWorkerClient.Post] DBWorker 호출 실패 Action: {Action}", action);
            return new() { Result = 7 };
        }
    }
```
*`NPCServer/Infrastructure/DbWorkerClient.cs:9-27`*


- **14~15행** 요청마다 공유 키(`InternalSecurity.KeyHeader`)와 호출자 이름(`"npc"`)을 헤더에 싣는다. DBWorker는 이 쌍이 맞는지, 요청의 `WorldId`가 자기 월드와 같은지 검사한다(34장).
- **17~19행** 성공이 아니거나 본문이 비면 `Result = 7`로 돌려준다. 7은 `CharacterServiceResult.DatabaseFailure`다. 숫자 7을 그대로 적은 것은 이 파일에서 눈에 띄는 약점이다(열거형 이름을 쓰면 읽는 사람이 바로 안다).
- **21행** 취소는 그대로 던지고, **22~26행** 그 밖의 모든 예외는 로그를 남기고 같은 `Result = 7`로 삼킨다. 상위의 `RunCycleAsync`는 DBWorker가 죽은 것과 DB가 실패한 것을 구분하지 못하고 둘 다 `Faulted`로 본다.

요청 종류와 DBWorker 쪽 처리를 표로 정리한다.

| 요청 | 보내는 때 | DBWorker가 하는 일 | 실패 응답 |
| --- | --- | --- | --- |
| `acquire` | 사이클 시작 | `NpcMapLease`에서 주인 없음·만료인 행을 내 것으로(epoch+1) | `Busy`(남이 쥠) |
| `load` | 획득 직후 | owner·epoch 확인 뒤 `NpcSpawn LEFT JOIN NpcState` | `OwnershipMismatch` |
| `save` | 5초마다, 16마리씩 | 한 트랜잭션에서 owner 확인 → 각 NPC `INSERT` 또는 버전 조건 `UPDATE` | `OwnershipMismatch`, `VersionConflict`, `NotFound` |
| `renew` | save 뒤 | `WHERE owner·epoch·만료 전`일 때만 만료 시각을 뒤로 | `OwnershipMismatch` |
| `release` | 종료·실패(`finally`) | `OwnerId`와 만료 시각을 NULL로 | (반환값을 보지 않는다) |
| `spawns` | **Field**가 시작할 때 1회 | `NpcSpawn`에서 맵 목록의 배치를 읽는다(lease 없음) | 읽기 전용 |

`acquire`의 SQL이 lease의 핵심이다.

```csharp
            // 맵마다 행 하나다. 첫 요청이 그 행을 만들고, 그 뒤로는 임대 만료만 다툰다.
            await Execute(c, t,
                "INSERT INTO NpcMapLease (MapId,OwnerEpoch) SELECT @map,0 WHERE NOT EXISTS (SELECT 1 FROM NpcMapLease WHERE MapId=@map)",
                token, ("@map", request.MapId));
            var rows = await Execute(c, t,
                "UPDATE NpcMapLease SET OwnerId=@owner,OwnerEpoch=OwnerEpoch+1,LeaseExpiresAtUnixMs=@expiry WHERE MapId=@map AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)",
                token, ("@map", request.MapId), ("@owner", request.OwnerId), ("@expiry", expiry), ("@now", now));
```
*`DBWorkerServer/NpcRepository.cs:39-45`*


- **맵마다 행 하나**다. 맵 번호가 처음 요청되면 행을 만들고(`INSERT ... WHERE NOT EXISTS`) 그 뒤로는 만료만 다툰다.
- 두 번째 문장이 lease를 가져가는 규칙이다. `OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now`일 때만 갱신된다. **영향받은 행이 하나**여야 성공이고, 0행이면 롤백하고 `Busy`다.
- `OwnerEpoch=OwnerEpoch+1`이 **획득할 때마다** 번호를 올린다. 이전 주인이 늦게 보내는 `save`·`renew`는 owner·epoch 비교에서 걸러진다(17.7.6절).
- `@now`는 DB 시각(`GetDatabaseUnixMillisecondsAsync`)이다. NPCServer 프로세스들의 벽시계가 서로 어긋나도 lease의 만료 판정은 한 시계(DB)로 하므로 일관된다. 이 주제는 [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)에서 더 본다.

### 17.6.4 저장과 낙관적 버전

NPCServer가 NPC 한 마리를 저장하는 두 함수를 본다. 하나는 순찰이고 하나는 저장 직전·직후의 상태 관리다.

```csharp
    public void Tick()
    {
        var targetX = Data.PatrolTarget == 0 ? Data.SpawnX : Data.PatrolX;
        var targetY = Data.PatrolTarget == 0 ? Data.SpawnY : Data.PatrolY;
        var dx = targetX - Data.PositionX;
        var dy = targetY - Data.PositionY;
        var distance = MathF.Sqrt(dx * dx + dy * dy);
        if (distance <= 0.01f) { Data.PatrolTarget = (byte)(1 - Data.PatrolTarget); Dirty = true; return; }

        var step = Math.Min(Data.MoveSpeed * TickSeconds, distance);
        var x = Data.PositionX + dx / distance * step;
        var y = Data.PositionY + dy / distance * step;
        if (!SharedWorld.MapCatalog.IsWalkable(Data.MapId, x, y)) { Data.PatrolTarget = (byte)(1 - Data.PatrolTarget); Dirty = true; return; }
        Data.PositionX = x;
        Data.PositionY = y;
        Dirty = true;
    }
```
*`NPCServer/Simulation/NpcState.cs:17-33`*


`FieldNpc.Tick`의 순찰 부분(17.4.2절)과 **거의 같은 코드**다. 다른 점은 틱 길이 상수(`0.1f` 대 `FieldWorld.TickPeriod`), 죽음·재생성·`Facing`·시간 처리가 없다는 것이다. 같은 규칙이 두 군데 복제되어 있으므로 한쪽을 고치면 다른 쪽도 고쳐야 한다는 점이 이 구조의 비용이다(17.9절).

```csharp
    public NpcStateData Save() => new() { NpcId = Data.NpcId, PositionX = Data.PositionX, PositionY = Data.PositionY, PatrolTarget = Data.PatrolTarget, ExpectedVersion = Data.StateVersion };

    public void Saved(NpcStateData saved)
    {
        if (saved.NpcId != Data.NpcId) return;
        Data.StateVersion = saved.StateVersion;
        Dirty = false;
    }
```
*`NPCServer/Simulation/NpcState.cs:35-42`*


`Save()`는 위치·순찰 방향과 함께 **`ExpectedVersion`**(내가 알고 있는 `StateVersion`)을 보낸다. 응답을 받으면 `Saved`가 새 버전을 기록한다. DBWorker 쪽은 이 번호로 낙관적 동시성을 지킨다.

```csharp
                var inserted = await Execute(c, t,
                    "INSERT INTO NpcState (NpcId,PositionX,PositionY,PatrolTarget,StateVersion) "
                    + "SELECT @id,@x,@y,@target,0 WHERE NOT EXISTS (SELECT 1 FROM NpcState WHERE NpcId=@id)",
                    token, ("@id", npc.NpcId), ("@x", npc.PositionX), ("@y", npc.PositionY), ("@target", npc.PatrolTarget));
                var version = inserted == 1 ? 0 : npc.ExpectedVersion + 1;
                var rows = inserted == 1
                    ? 1
                    : await Execute(c, t,
                        "UPDATE NpcState SET PositionX=@x,PositionY=@y,PatrolTarget=@target,StateVersion=StateVersion+1 "
                        + "WHERE NpcId=@id AND StateVersion=@version",
                        token, ("@id", npc.NpcId), ("@x", npc.PositionX), ("@y", npc.PositionY),
                        ("@target", npc.PatrolTarget), ("@version", npc.ExpectedVersion));
                if (rows != 1)
                {
                    await t.RollbackAsync(token);
                    return Fail<NpcSaveData>(CharacterServiceResult.VersionConflict);
```
*`DBWorkerServer/NpcRepository.cs:154-169`*


- 행이 없으면 `INSERT`하고 버전은 0이다(`inserted == 1`). 행이 있으면 `WHERE StateVersion=@version`일 때만 `UPDATE`하고 `StateVersion`을 1 올린다.
- `rows != 1`이면 **트랜잭션 전체를 롤백**하고 `VersionConflict`다. 한 요청 안의 16마리가 모두 성공하거나 모두 실패한다(`tests/ImplementationChecks`의 DB 계약 검사가 두 번째 NPC가 없는 배치를 보내 첫 번째 NPC의 위치도 기록되지 않는 것을 확인한다).
- 트랜잭션 앞쪽에서 `Owner()`로 owner·epoch를 먼저 비교하고, `Exists(...)`가 **맵까지** 확인한다(주석: 남의 맵 NPC를 자기 lease로 저장하려는 요청을 막는다).

**[실행 확인]** 아래 17.6.5절의 실험에서 한 NPC(102번)의 `StateVersion`이 5, 16으로 오르는 것을 보았다. 5초마다 한 번씩 올랐다는 뜻이다. 그리고 순찰 위치가 저장되는 동안 맵 1의 NPC는 `StateVersion 0`, 위치 = 스폰 그대로였다. 맵 1은 이 NPCServer가 맡지 않은 맵(그 Field의 몫으로 비워 둠)이기 때문이다.

> **코드에서 찾은 약점 (NPCServer의 저장)**
> - **`Dirty`는 쓰이지 않는다.** `NpcState.Dirty`는 `Tick`이 켜고 `Saved`가 끄지만, 저장 루프는 `npcs.Chunk(16)`으로 **전부** 보낸다. 멈춰 있는 NPC도 5초마다 `StateVersion`이 오른다. 심지어 `Tick`은 NPC가 제자리에 있을 때(도착 직후)도 `Dirty = true`로 켠다. 표시는 있고 읽는 코드가 없다.
> - `npcs.First(npc => npc.Data.NpcId == state.NpcId)`는 저장 응답마다 선형 탐색이다. 맵당 NPC가 몇 마리뿐이면 무의미하지만, 수백 마리를 맡는 순간 이차 시간이 된다.
> - **정상 종료에서도 마지막 저장이 없다**(17.6.5절, 17.9절의 불일치 표).

### 17.6.5 직접 돌려 본 결과

이 서버의 동작은 설명보다 실행이 빠르다. 집필 중 SQLite 개발 DB에 DBWorker 한 대(월드 1)와 NPCServer를 띄워 보았다(방법은 17.10절). 결과를 순서대로 적는다. **모두 [실행 확인]이다.**

**(1) 기본 설정 그대로는 아무것도 맡지 않는다.** NPCServer에 `NPC__ActiveMapIds__0=1`만 환경변수로 주고 띄웠다. 의도는 "맵 1만 Field가 맡고 나머지는 NPCServer가 맡는다"였다. 그런데 로그는 이랬다.

```text
NPC has no map to own; every map is owned by a Field. ActiveMaps=1,2,3,4
```

`appsettings.json`이 이미 `[1, 2, 3, 4]`를 적어 두었고, .NET 설정은 **목록을 인덱스별로 병합**하기 때문이다. 환경변수 `ActiveMapIds__0=1`은 0번 원소만 덮어쓰고 나머지 `2, 3, 4`는 설정 파일에서 그대로 남는다. 목록을 줄이는 방법은 없다. 이번에는 네 원소를 모두 덮어써서 `1, 1001, 1002, 1003`으로 두었다(존재하지 않는 맵 번호는 `ActiveMapIds`에 들어 있어도 무해하다). `tools/local/Start-Servers.ps1`의 월드 2 NPCServer가 `ActiveMapIds__0=1`, `__1=2`만 덮어쓰는 것도 같은 이유로 의도와 다른 결과(여전히 `[1,2,3,4]`)가 되지만, 그 스크립트의 Field들이 맵 3·4까지 맡기 때문에 증상이 드러나지 않는다.

**(2) 맡은 맵이 생기면 lease를 얻고 일을 시작한다.** `1, 1001, 1002, 1003`으로 띄우자 맵 2·3·4(맵 자료 1~4에서 `ActiveMapIds`의 1을 뺀 나머지)가 맡을 대상이 되었다.

```text
NPC loop starting. Owner=npc:655231271e394b10bfd3028b11609bd1 Maps=2,3,4
NPC lease acquired. Map=4 OwnerEpoch=1 NpcCount=3
NPC lease acquired. Map=3 OwnerEpoch=1 NpcCount=4
NPC lease acquired. Map=2 OwnerEpoch=1 NpcCount=2
```

세 맵이 **같은 시각(같은 밀리초)**에 각자 `epoch 1`로 lease를 얻었고 NPC는 3, 4, 2마리, 합 9마리다. `/metrics`에는 `npc_count 9`, `npc_lease_status{status="Running"} 1`이 나왔다. 약 30초 뒤 DB를 읽어 보니 `NpcMapLease`는 세 맵 모두 같은 `OwnerId`와 `OwnerEpoch = 1`, 만료까지 약 18.5초가 남아 있었다(갱신이 5초마다, 만료 20초). 그리고 `NpcState`는 맵 2·3·4의 NPC가 스폰 지점에서 순찰하다 저장된 위치(예: 102번 x = 377.6)와 `StateVersion = 5`를 가지고 있었다. 맵 1의 NPC는 위치 = 스폰, 버전 0이었다.

**(3) 두 번째 서버는 대기한다.** 같은 설정으로 두 번째 NPCServer(B)를 띄우자 세 맵 모두에서 대기에 들어갔다.

```text
NPC lease is unavailable. Map=4 Waiting on standby.
NPC lease is unavailable. Map=2 Waiting on standby.
NPC lease is unavailable. Map=3 Waiting on standby.
```

`/health/ready`는 A가 200, B가 503(`{"status":"Unhealthy","checks":{"not-draining":"Healthy","npc-lease":"Unhealthy"}}`)이었다. 17.6.1절에서 읽은 대로 Standby는 readiness가 내려간다. 눈여겨볼 점이 하나 더 있다. **B가 세 맵 전부를 놓쳤다.** 맵 단위 lease이므로 서버 두 대가 맵을 나눠 맡을 수 있다고 `docs/scale-out.md`는 쓰지만, 먼저 뜬 프로세스가 맡을 수 있는 모든 맵을 한꺼번에 가져가고 나중에 뜬 쪽은 전부 대기했다. 맵을 균등하게 나누는 코드는 어디에도 없다(17.7.3절).

**(4) 정상 종료는 lease를 반납하지만 마지막 저장은 하지 않는다.** B가 맡은 뒤(17.7.2절) 종료 엔드포인트(`/internal/shutdown`)로 B를 끄자 로그에 `Drain started`, `Drain finished`가 나왔고 프로세스가 끝났다. DB에서 세 맵의 `OwnerId`가 NULL이 되었고 `OwnerEpoch`는 2 그대로였다. 같은 NPC의 위치와 `StateVersion`은 종료 직전에 읽은 값과 **똑같았다**(102번: x = 345.6, 버전 16). 종료 순간까지 NPC는 움직였으므로 종료 시 저장이 있었다면 버전이 17로 올랐어야 한다. `NPCServer/README.md`가 쓴 "정상 종료 시 마지막 저장 뒤 현재 epoch의 임대를 해제한다"는 코드와 어긋난다. `SimulateAsync`는 취소 예외로 빠져나오고 그 뒤에는 `finally`의 `Release`만 있다.

---
## 17.7 재시작, 장애, 실패 경로

정상 경로는 짧다. 맞고, 죽고, 돌아온다. 이 장의 나머지 절반은 **무엇이 멈췄을 때 NPC가 어떻게 되는가**다.

### 17.7.1 재시작하면 NPC는 어떻게 되는가

Field와 NPCServer는 재시작에서 정반대로 행동한다.

| 무엇이 | **Field 재시작** (활성 맵) | **NPCServer 재시작** (Field 없는 맵) |
| --- | --- | --- |
| 위치 | 스폰 지점에서 다시 시작(`LoadNpcs`의 `PositionX = SpawnX`) | `NpcState`에 저장된 마지막 위치에서 이어 간다(없으면 스폰) |
| 순찰 방향 | 스폰 쪽을 향해 시작(`_patrolTarget` = 0) | 저장된 `PatrolTarget`을 이어 간다 |
| HP | 최대(`Hp = Type.MaxHp`) | 해당 없음(HP를 다루지 않는다) |
| 죽어서 재생성 대기 중이던 NPC | **즉시 살아난다.** 죽음·재생성 타이머는 메모리에만 있다 | 해당 없음 |
| `DeathSequence` | 0부터 다시 | 해당 없음 |
| 반격 쿨다운 | 초기화(첫 피격이면 바로 반격 가능) | 해당 없음 |
| 강제 종료 때 잃는 것 | 전부(NPC 상태는 저장하지 않는다) | 마지막 저장 이후 최대 5초의 이동 |

`docs/combat-system.md`가 이 비대칭을 트레이드오프로 적는다. "활성 맵의 NPC 위치는 이제 DB에 저장되지 않는다. Field를 재시작하면 NPC가 스폰 지점에서 다시 시작한다. NPC 좌표는 잃어도 플레이어에게 손해가 없는 값이고, 저장하려면 맵별 owner lease를 새로 만들어야 해서 얻는 것보다 비용이 크다." 위치에 대해서는 맞는 말이다. 순찰 위치는 몇 초 안에 어차피 다시 퍼진다.

문서는 이어서 상용의 갈림길도 짚는다. **"NPC가 죽은 상태를 재시작 후에도 유지해야 하는가(예: 필드 보스)"**가 그 갈림길이다. 이 저장소에서는 오우거 군주(재생성 120초)를 잡은 직후 Field를 재시작하면 보스가 곧바로 되살아난다. 점검 배포 한 번이 보스 쿨다운을 지우는 것이다. 보스에게 의미 있는 재생성 시간을 약속하려면 **사망 시각을 영속화**해야 하고, 그러려면 Field가 맡은 맵에도 맵 단위 쓰기 권한(lease)을 두어야 한다. 이 저장소가 NPCServer에 만들어 둔 `NpcMapLease`가 그 틀이지만 지금은 Field가 쓰지 않는다.

> **[도출]** 이 절의 Field 재시작 행들은 코드(`FieldNpc` 생성자, `LoadNpcs`)에서 도출한 것이고, 집필 중 Field를 재시작해 보지는 않았다. NPCServer 열은 17.6.5절과 17.7.2절에서 직접 확인한 값이다.

### 17.7.2 NPCServer가 죽으면 (직접 확인)

NPCServer A가 맵 2·3·4를 맡고 있고 B가 대기 중일 때 A를 강제로 끝냈다(`taskkill /F`, 정상 종료 절차 없음). 시간 순서는 이렇다.

![NPCServer A 강제 종료 뒤 lease 만료까지의 공백과 B의 인계](../images/ch17-lease-failover.svg)

| 시각 | 사건 | 근거 |
| --- | --- | --- |
| 13:16:22 | B 기동, 세 맵 모두 Standby | B의 로그 |
| 13:16:41 | A의 lease 만료까지 20.1초가 남아 있었다(방금 갱신) | DB의 `NpcMapLease` 조회 |
| 13:16:43 | A 강제 종료 | `taskkill /F` |
| 13:16:43 ~ 13:17:02 | **아무도 이 맵의 NPC를 움직이지 않는다** | lease가 만료될 때까지 B의 acquire는 계속 `Busy` |
| 13:17:02.000 | B가 세 맵 모두 `OwnerEpoch = 2`로 획득 | B의 로그 |
| 13:17:25 | B 정상 종료, lease 반납(`OwnerId` NULL, epoch 2 유지) | DB 조회 |

- **공백은 약 19초다.** A의 마지막 갱신이 13:16:41이었으므로 만료 시각은 13:17:01쯤이고 B가 1초 간격으로 두드리다 13:17:02.000에 얻었다. 최악의 공백은 "마지막 갱신 직후에 죽었을 때"의 20초(`WriterLeaseSeconds`)에 B의 시도 간격 1초를 더한 값이다. 공백을 줄이려면 lease를 짧게 하면 되지만 갱신 주기와 DB 부하를 맞바꾼다. DBWorker는 이 값을 5~120초로 제한한다.
- **세 맵이 같은 밀리초에 넘어갔다.** B의 맵 태스크 셋이 모두 1초 주기로 같은 시각에 acquire를 두드렸기 때문이다.
- **B의 저장이 `VersionConflict` 없이 계속 성공했다.** B가 `Load`에서 A가 마지막으로 저장한 `StateVersion`을 읽었다는 증거다(그렇지 않으면 첫 저장부터 충돌했을 것이다). 예컨대 102번의 버전은 A가 맡은 처음 30초 동안 5까지 올랐고, B가 이어받은 뒤 종료 직전에는 16이었다. 중간에 0으로 되돌아가거나 충돌한 적이 없다. 위치도 같은 `NpcState` 행에서 이어졌다고 읽는 것이 자연스럽지만 이어받은 직후의 좌표를 직접 비교하지는 않았다(**도출**).
- **A가 마지막으로 저장한 뒤의 최대 5초 이동은 잃는다.** 순찰 위치라면 아무 문제가 없다. 같은 방식으로 HP를 맡겼다면 그 5초가 곧 유실 창이다.

두 가지를 구분해야 한다. NPCServer가 죽어도 **Field는 아무 영향이 없다.** Field는 NPCServer를 호출하지 않으므로 알아차리지도 못한다. 활성 맵의 NPC와 전투는 그대로 돌아간다. 그리고 NPCServer가 맡던 맵은 Field가 없는 맵이므로, 이 맵의 NPC가 19초 멈추는 것을 **볼 플레이어가 없다.** 이 맵에 들어갈 수 있는 서버가 없기 때문이다. 이 구조의 장애 영향은 눈에 보이는 곳이 아니라 "DB에 저장된 상태가 19초 낡았다"는 곳에 있다. 이 저장소의 NPCServer는 **고장 나도 아무도 모르는 서버**에 가깝다는 뜻이고, 17.9절에서 이 점을 약점으로 정리한다.

### 17.7.3 "월드당 NPCServer 하나"는 옛 제약이다

이 장의 주제로 주어진 "월드당 NPCServer 하나"는 현재 코드에 맞지 않는다. 역사는 `docs/scale-out.md` 2.5절에 있다.

> `NpcWorldLease`는 `Id CHECK(Id = 1)`로 행이 하나뿐이었다. 그래서 한 월드의 NPC를 프로세스 하나가 전부 맡거나 아무것도 못 맡거나 둘 중 하나였고, **NPCServer는 월드당 1대가 강제**였다. `NpcMapLease(MapId PK, ...)`로 바꿨다(migration `0009_npc_map_lease`).

옛 설계에서는 "행이 하나"라는 DB 제약이 서버 대수를 강제했다. 지금은 맵마다 행이 하나이므로 **맵마다 주인이 하나**이고, 같은 월드에 NPCServer가 몇 대 떠도 된다. 이 변경을 코드가 어떻게 지키는지는 DB 계약 검사에서 확인된다.

```csharp
    // NPC 소유권은 맵 단위다. 같은 맵은 하나만 잡을 수 있고, 다른 맵은 동시에 잡힌다 —
    // 이 두 가지가 함께 성립해야 NPCServer 여러 대가 맵을 나눠 맡을 수 있다.
    var npcFirst = await npcs.AcquireAsync(new NpcLeaseRequest { WorldId = 1, MapId = 1, OwnerId = "npc:first", RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
    var npcSecond = await npcs.AcquireAsync(new NpcLeaseRequest { WorldId = 1, MapId = 1, OwnerId = "npc:second", RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
    var npcOtherMap = await npcs.AcquireAsync(new NpcLeaseRequest { WorldId = 1, MapId = 2, OwnerId = "npc:second", RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
```
*`tests/ImplementationChecks/Program.cs:783-787`*


주석이 두 조건을 못 박는다. **같은 맵은 하나만 잡을 수 있고, 다른 맵은 동시에 잡힌다.** 이 둘이 함께 성립해야 서버 여러 대가 맵을 나눠 맡을 수 있다. 다만 17.6.5절의 (3)에서 보았듯 **나눠 맡는 일이 저절로 일어나지는 않는다.** 먼저 뜬 프로세스가 맡을 수 있는 맵을 모두 가져가고 나중에 뜬 프로세스는 전부 대기한다. 맵을 서버에 균등하게 분배하는 코드는 없다. `docs/scale-out.md`의 "여러 대가 맵을 나눠 맡고"는 lease 단위가 가능하게 한 일이지, 코드가 하는 일이 아니다. 균등 분배가 필요해지면 각 서버가 맡는 맵 수에 상한을 두거나(`MaxMapsPerProcess`), 시작 시 맵 목록을 서로 다르게 셔플해 두는 식으로 별도 규칙을 넣어야 한다.

그래도 운영에서는 "월드마다 NPCServer 한 대"가 기본이다. `ServiceIdentity`의 월드 번호가 `NPC:WorldId`와 같아야 하고(`Program.cs`에서 검사), 서버는 한 월드만 본다. 두 번째 인스턴스는 일을 나누는 서버가 아니라 **대기하는 예비**로 쓰는 것이 지금 코드와 맞는 해석이다.

### 17.7.4 DBWorker가 없을 때

두 서버가 시작할 때 DBWorker를 만나지 못하면 다르게 망가진다. Field의 기동 흐름을 그림으로 보자.

```mermaid
flowchart TD
  A["Field 시작<br/>틱 루프는 이미 돈다"] --> B["스킬 표 읽기 (최대 3번)"]
  B --> C["전투 표 NpcType·NpcDrop 읽기 (최대 3번)"]
  C -->|성공| D["NpcTypeCatalog 적재"]
  C -->|실패| E["Error 로그·지표<br/>성공할 때까지 재시도, readiness 503"]
  D --> F["NPC 배치 읽기 (최대 3번)"]
  E --> F
  F -->|성공| G["LoadNpcs<br/>NPC가 월드에 선다"]
  F -->|3번 실패| H["경고 한 줄<br/>This field has no NPCs"]
  H --> I["NPC 없이 계속 돈다<br/>readiness는 200"]
```

- **Field**: 단계마다 성공할 때까지 다시 읽는다(1초, 2초, 4초... 최대 30초). 실패마다 Error 로그와 `field.catalog.load.failed` 지표를 남기고, 다 읽기 전에는 readiness가 503이며 입장·전이를 `Full`로 거절한다. DBWorker가 나중에 살아나면 Field가 스스로 준비된다.
- **NPCServer**: `Post`가 모든 실패를 `Result = 7`로 삼키므로 `RunCycleAsync`가 `Faulted`로 두고 `false`를 돌려주어 대기가 1초, 2초, 4초, … 최대 30초로 늘어난다(`Backoff`). 한 번 성공하면 대기가 1초로 돌아온다. **다시 시도한다는 점**에서 Field보다 낫다. 그리고 DBWorker가 죽으면 `Renew`도 실패해 실행 중이던 맵이 `Faulted`로 떨어지고(17.6.2절) 그 사이 순찰이 멈춘다. 이때 같은 프로세스가 lease를 쥔 채로 `Release`도 실패하면(DBWorker가 죽었으므로) 자기 lease가 만료될 때까지 최대 20초 자기 자신에게 `Busy`를 받는다.

### 17.7.5 중복 소유와 중복 스폰

"같은 NPC가 두 곳에서 움직이는" 길이 있는가를 하나씩 본다.

**(1) 같은 맵을 Field와 NPCServer가 모두 소유하는 경우.** 이 저장소의 약한 고리다. "한 맵 한 주인" 규칙은 **두 설정 목록이 일치한다는 운영 약속**이다. Field는 `ServedMapIds`를, NPCServer는 `ActiveMapIds`를 각각 따로 읽는다. Field는 `NpcMapLease`를 **아예 잡지 않는다**(Field의 DBWorker 클라이언트에는 `NpcSpawnsAsync` 하나뿐이다). 그래서 맵 하나를 두 목록에 어긋나게 적으면 NPCServer가 그 맵의 lease를 얻고 NPC를 100ms마다 순찰시키며 5초마다 저장한다. Field도 같은 맵의 NPC를 자기 메모리에 들고 있다. 같은 NPC가 **두 프로세스에 하나씩** 있게 되지만 클라이언트는 Field의 것만 보고 NPCServer의 것은 아무도 읽지 않으니 사용자가 보는 중복은 없다. 낭비와 혼동만 남는다. 17.6.5절의 (1)에서 본 설정 병합 함정(`ActiveMapIds__0=1`만 줘도 `[1,2,3,4]`가 남는다)이 정확히 이런 어긋남을 만들기 쉽다. 반대 방향(아무도 안 맡는 맵)은 더 조용하다. 맵 번호를 `ServedMapIds`에도 `ActiveMapIds`에도 빠뜨리면 NPC가 없는 채로 아무 서버도 불평하지 않는다.

**(2) 같은 맵을 맡은 Field가 여럿(채널)인 경우.** `Start-Servers.ps1`은 맵 1·3·4를 맡는 Field를 채널마다 하나씩 띄운다. 각 Field가 자기 메모리에 NPC를 따로 만든다. 같은 `NpcId` 101번 슬라임이 채널 1에도 채널 2에도 있고 둘은 독립이다. 채널의 목적이 사용자를 나누는 것이므로 의도된 동작이다. 보상 멱등 키에 `OwnerEpoch`와 캐릭터 번호가 들어가는 이유 중 하나이기도 하다.

**(3) 배치 줄이 중복되는 경우.** CSV에 같은 `NpcId`를 두 줄 적으면 데이터 파이프라인의 `Unique` 검사가 "기본 키가 겹친다"로 막고, 설령 DB까지 가도 `NpcSpawn`의 기본 키가 막는다.

**(4) `LoadNpcs`를 두 번 부르는 경우.** 사전과 격자를 먼저 비우므로(17.4.1절 74~75행) 중복 스폰이 되지 않고 **갈아엎는다.** 기동 흐름에서는 한 번만 부른다.

### 17.7.6 순서가 뒤바뀌면

분산 환경의 단골 질문이다. 먼저 보낸 요청이 늦게 도착하거나, 죽은 줄 알았던 서버가 돌아오면 어떻게 되는가.

- **옛 주인의 늦은 `save`.** A가 멈췄다 깨어나 저장을 보내는 사이 B가 이미 lease를 가져갔다고 하자. DBWorker는 저장 트랜잭션 안에서 먼저 `NpcMapLease`의 `OwnerId`·`OwnerEpoch`를 요청과 비교한다. 맵의 epoch가 이미 2인데 A는 1로 보내므로 `OwnershipMismatch`로 롤백한다. A는 `Faulted`가 되고 다시 획득을 시도한다. A가 깨어난 직후 보내는 `renew`도 같은 이유로 거절된다. 이것이 **epoch(펜싱 토큰)**의 역할이고, 시계가 아니라 DB의 번호가 옛 주인을 거른다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)).
- **같은 `save`를 두 번, 또는 낡은 `ExpectedVersion`으로.** `WHERE StateVersion=@version`이 맞지 않아 `rows != 1`이고 `VersionConflict`로 롤백한다. 위치를 덮어쓰는 갱신이 서로의 결과를 모르고 겹쳐 쓰는 일을 막는 낙관적 동시성이다.
- **같은 틱에 두 플레이어가 같은 NPC를 때릴 때(Field).** 커맨드 큐는 순서대로 비워진다. 첫 번째가 HP를 0으로 만들면 두 번째 `AttackNpcAsync`는 `!npc.Alive`로 거절된다(`RecordRejectedAttack`으로 이상 관찰 수치에 한 번 세어진다. 정상 플레이어가 경합에서 졌다는 이유만으로 "거절된 공격"으로 기록되는 셈이다). 설령 거절 검사를 통과해 들어와도 `TakeDamage`가 0을 돌려주고 `Strike`는 `null`이라 **보상은 한 번만** 나간다. `FieldNpcTests`의 "죽으면 남은 HP까지만 깎이고 처치 순번이 오른다"가 이 규칙을 고정한다(이미 죽은 NPC를 다시 때려도 `DeathSequence`가 두 번 오르지 않는다).
- **한 플레이어가 같은 시체의 보상을 두 번 요청할 때.** 멱등 키가 같으므로 영수증이 재생된다(17.5.4절, 19장).

---

## 17.8 상용의 NPC AI와 이 저장소의 거리

이 저장소의 NPC 행동은 상태 둘(살아 있음/죽음)과 규칙 둘(순찰, 맞으면 한 번 반격)이 전부다. 상용 MMORPG의 NPC가 하는 일과 비교하면 거리가 보인다. 아래는 **일반론**이다. 특정 게임의 구현이 아니고, 이 저장소가 그 방향으로 무엇을 가지고 있고 무엇이 없는지를 가늠하는 지도다.

| 영역 | 상용에서 흔한 모습 | 이 저장소 | 메우려면 |
| --- | --- | --- | --- |
| **행동 결정** | 행동 트리·유한 상태 기계·유틸리티 AI. 감지 → 판단 → 행동이 틱마다 돈다. 순찰·추격·공격·귀환·도주가 상태로 나뉜다 | 순찰과 죽음, 맞으면 한 번 반격 | `FieldNpc`에 상태 열거형과 전이 규칙. 지금 `Tick`은 한 가지 행동만 안다 |
| **어그로** | 위협 테이블: 대상마다 위협 수치를 쌓아 가장 높은 대상을 공격한다. 피해량·치유·도발이 수치를 바꾼다 | "방금 때린 사람"이 곧 대상. 기억 없음, 선공 없음 | NPC마다 `Dictionary<캐릭터, 위협>`. 대상이 시야 밖으로 나가거나 죽을 때 정리 규칙 |
| **감각** | 시야 반경·청각·무리 호출. 반경 안 플레이어를 틱마다(또는 몇 틱에 한 번) 탐색 | 없음. NPC는 플레이어를 모른다(`FieldNpc`는 `FieldWorld`도 모른다) | `SpatialGrid.CollectNear`로 가까운 플레이어를 찾는 호출. [16장](ch16-aoi.md)의 격자를 재사용할 수 있다 |
| **길찾기** | 격자 A*나 NavMesh. 경로를 캐시하고 여러 틱에 나눠 계산한다. 동적 장애물·NPC끼리의 분리 | 두 점 직선 왕복. 막히면 돌아선다 | 맵의 걸을 수 있는 칸 격자([14장](ch14-map-movement.md))로 A* 구현. 비용은 틱 예산 안으로 들어온다 |
| **스폰 관리** | 스폰 그룹·최대 개체 수·시간대·이벤트 조건·재생성 편차. 데이터가 정한다 | 고정 배치, 고정 재생성 시간(`RespawnMs`) | `NpcSpawn`에 그룹·조건 열을 더하고 `FieldWorld`에 스포너 객체. 플레이어가 없는 곳의 휴면도 함께 |
| **활성화 반경(LOD)** | 플레이어가 없는 지역의 NPC는 AI를 멈추거나 낮은 빈도로 돈다 | **모든 NPC를 매 틱 돌린다**(`FieldWorld.Tick`) | 격자 섹터에 플레이어가 있을 때만 `Tick`. 17.4.2절의 "NPC 수만큼 비용"이 상수가 아니게 된다 |
| **전투 능력** | 스킬 사용, 범위 공격, 버프, 소환, 보스 패턴 | 기본 공격 한 종류(`Attack`), 반격 쿨다운 | `NpcType`에 스킬 목록·패턴. 플레이어 스킬 처리기([20장](../part5-content/ch20-skills-buffs.md))의 재사용 |
| **영속성** | 필드 보스의 사망 시각 유지, 월드 이벤트 진행 | 활성 맵의 NPC 상태는 저장하지 않는다(17.7.1절) | Field가 맡은 맵에도 맵 lease를 도입 |
| **별도 AI 프로세스** | 일부 구조는 AI 계산을 별도 서버에 둔다 | 한때 그랬고 지금은 합쳤다(17.2.3절) | 결정은 분리하더라도 **상태의 권위는 한 곳**에 두는 규칙부터 |

**왜 이 정도에서 멈췄는가.** `AGENTS.md`의 YAGNI와 KISS가 이 선을 긋는다. NPC AI는 끝이 없는 영역이어서 "필요해질 것 같아서" 미리 넣기 시작하면 이 저장소의 학습 목표(서버가 시간을 어떻게 소유하고, 상태를 누가 바꾸고, 어떻게 저장하고 복구하는가)에서 멀어진다. 대신 **확장 지점**은 분명하다. 모든 NPC 행동이 `FieldNpc.Tick` 한 곳을 지나고, 그 틱은 12장이 설명한 고정 박자 안에서 단일 스레드로 돈다. 어그로나 추적을 넣는 변경이 어디에 닿는지를 17.10절의 도전 과제로 낸다.

**상용에서 NPC가 서버 비용의 큰 몫인 이유**도 이 표에서 읽힌다. 틱마다 모든 NPC가 주변을 훑고 경로를 찾으면 비용은 `NPC 수 x 탐색 비용`이다. 12장의 틱 예산 분해에서 시야 발행이 틱의 대부분(94~96%)을 쓴다고 본 것처럼, NPC AI가 들어오면 그 예산 표의 새 행이 된다. 그래서 상용 서버는 활성화 반경, 틱 분산(NPC를 번갈아 돌리는 방식), 경로 캐시 같은 비용 통제 장치를 먼저 만든다. 이 저장소가 모든 NPC를 매 틱 돌려도 되는 것은 NPC가 순찰만 하는 몇십 마리뿐이기 때문이다.

---

## 17.9 이 저장소가 단순화한 것과 못 한 것

### 학습용으로 단순화했거나 하지 않은 것

| 항목 | 상태 | 이유·근거 |
| --- | --- | --- |
| 선공·추적·귀환·어그로 | 없음 | YAGNI. `Retaliate` 주석이 명시한다 |
| 길찾기 | 없음. 벽을 만나면 돌아선다 | 위와 같다. 17.8절 |
| NPC 충돌 | 없음. NPC끼리·플레이어와 겹친다 | 동적 충돌은 틱 비용을 키운다 |
| 활성 맵 NPC의 영속성 | 없음. 재시작하면 초기화 | `docs/combat-system.md` 3절이 트레이드오프로 적었다 |
| 필드 보스의 사망 시각 유지 | 없음 | 위와 같다. 17.7.1절 |
| 동적 스폰·스폰 그룹 | 없음. CSV의 고정 배치 | 데이터 파이프라인의 범위 밖 |
| 바닥 드롭 | 없음. 인벤토리가 가득 차면 버린다 | `docs/combat-system.md`가 이유를 적었다(19장) |
| 처치 보상 실패 재시도 | 없음(17.5.5절) | 멱등 키는 재시도를 허용하는 구조인데 재시도 코드가 없다 |
| NPCServer의 균등 분배 | 없음(17.7.3절) | lease 단위만 맵으로 내려갔다 |
| Field의 NPC 지표·준비 검사 | 없음(17.4.1절) | NPCServer의 `npc.count`와 대조된다 |

### 문서와 코드가 어긋나는 곳

| 문서 | 문서가 말하는 것 | 코드가 말하는 것 |
| --- | --- | --- |
| `docs/architecture.md` 75행 | NPCServer는 "월드별 owner 임대를 얻은 단일 프로세스" | 같은 문서 271행과 코드는 맵 단위 lease. 문서 안에서도 어긋난다 |
| `docs/combat-system.md` 3절 147행 | NPCServer는 "월드 owner lease를 유지하면서" ... "개발 구성에서는 맵 1·2를 모두 Field가 맡으므로" | 코드는 맵 단위 lease. 개발 구성은 맵 1~4를 모두 Field가 맡고(`Start-Servers.ps1`) 로그가 `ActiveMaps=1,2,3,4`를 찍는다 |
| `NPCServer/Simulation/NpcMetrics.cs`, `NPCServer/Program.cs` 주석 | "월드 owner lease 상태", "월드 lease 반납" | 맵 단위 lease다 |
| `docs/combat-system.md` 6절 | 멱등 키는 `kill:{월드}:{npc}:{순번}`의 해시 | 코드의 키는 처치자 캐릭터와 `OwnerEpoch`까지 포함한다(17.5.4절) |
| `NPCServer/README.md` | "정상 종료 시 마지막 저장 뒤 현재 epoch의 임대를 해제한다" | 종료 시 저장은 없고 해제만 한다(17.6.5절 (4), 실행으로 확인) |
| `docs/scale-out.md` 2.5절 | "여러 대가 맵을 나눠 맡고" | lease 단위는 가능하게 하지만 나누는 코드는 없다. 먼저 뜬 서버가 전부 가져간다(17.6.5절 (3)) |
| `docs/usage.md#data-pipeline` | 검증 통과 요약이 "NPC 배치 18"(103행)과 "NPC 배치 32"(207행)로 같은 문서 안에서 다르다 | 현재 `npc_spawn.csv`는 32줄(월드 1·2 각 16) |

### 코드에서 찾은 약점 (우선순위 순)

1. **"한 맵 한 주인"을 두 설정 목록의 일치에만 맡긴다**(17.7.5절). Field는 맵 lease를 잡지 않으므로 어긋나면 코드가 막지 못하고 로그도 없다. 시작할 때 Field가 자기 `ServedMapIds`를 DB의 NpcMapLease와 대조하거나, NPCServer가 Redis 등록소에서 Field가 올린 `MapIds`를 읽어 `ActiveMapIds`를 **계산**하면 사라지는 문제다(등록소에는 이미 Field의 맡은 맵이 올라 있다. `Program.cs`의 `MapIds = [.. options.ServedMapIds]`).
2. **목록 설정을 환경변수로 줄일 수 없다**(17.6.5절 (1)). 병합 규칙 때문에 `ActiveMapIds__0=1`이 `[1,2,3,4]`를 `[1,2,3,4]`로 남긴다. 목록을 쉼표 문자열 하나로 받는 설정 형태가 더 안전하다.
3. ~~**NPC 표 적재 실패가 조용하다**(17.4.1절).~~ **고침.** 재시도·지표·readiness로 드러난다.
4. **처치 보상 실패에 재시도가 없고, 구경꾼의 사망 연출이 경합에 진다**(17.5.5절). 둘 다 보상 경로가 틱 밖에서 비동기로 돈다는 한 가지 사실에서 나온다.
5. **반격에 사거리가 없다**(17.5.3절). 원거리 스킬로 쏴도 NPC가 되받는다.
6. **NPCServer가 저장한 `NpcState`의 독자는 NPCServer 자신뿐이다**(17.2.3절의 표). 개발 구성에서는 맡을 맵이 0개여서 한 번도 저장하지 않는다. 가장 먼저 의심해 볼 질문은 "이 서버가 지금 가치를 만드는가"다.
7. **순찰 규칙이 두 군데에 복제되어 있다**(`FieldNpc.Tick` 대 `NpcState.Tick`). 한쪽에 고친 버그가 다른 쪽에 남는다.
8. **`NpcState.Dirty`가 쓰이지 않는다**(17.6.4절). 전량 저장이라 `StateVersion`이 불필요하게 오른다.
9. **데이터 검증이 끝점만 본다**(17.3.2절). 두 끝점 사이 직선과 `MoveSpeed` 범위는 검사하지 않는다.
10. **`LoadNpcs`가 걸을 수 없는 배치를 로그 없이 거른다**(17.4.1절).
11. **NPCServer의 DBWorker 클라이언트가 숫자 7을 그대로 쓴다**(17.6.3절).

---

## 17.10 직접 해 보기

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. 이 절에서 **집필 중 직접 실행해 확인한 것**과 **코드에서 도출한 기대값**을 구분해 표시한다.

> **표시 규칙**: **[실행 확인]** 집필 중 직접 실행해 값을 얻었다(값은 PC마다 다르다). **[도출]** 코드에서 따져 얻은 기대값이며 실행해 보지 않았다.

### 실습 1. NPC 단위 테스트 실행

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~FieldNpcTests"
```

**[실행 확인]** 8개가 모두 통과했다(`통과: 8, 실패: 0`, 144ms). 최대 HP와 보상이 종류 표에서 오는 것, 죽으면 남은 HP까지만 깎이고 처치 순번이 오르는 것, 리스폰이 `RespawnMs`(4999ms에는 아직, 5000ms에는 돌아옴)에서 일어나는 것, 반격 쿨다운(999ms에는 못 하고 1000ms에는 한다), 죽은 NPC가 시야 격자에서 빠지고 리스폰하면 다시 들어오는 것, 드롭 확률의 경계, 모르는 종류 번호가 `Fallback`으로 떨어지는 것을 고정한다. 단, 이 테스트의 드롭 표는 슬라임 확률 1000(반드시)이라 실제 데이터(600)와 다르다. 테스트는 판정 로직을 보는 것이고 확률 자체를 보지 않는다.

### 실습 2. 슬라임 한 사이클을 직접 재현하기

서버를 띄우지 않고 `FieldNpc`만 시간을 조작해 돌려 보면 17.4.3절의 타임라인을 숫자로 얻는다. 아래 코드는 **이 저장소에 없는 일회용 코드**(집필 중 쓴 것)다. `dotnet new console`로 프로젝트를 만들고 `Microsoft.Extensions.TimeProvider.Testing`(10.7.0) 패키지와 빌드된 `FieldServer.dll`·`SharedProtocol.dll`·`SharedWorld.dll`을 참조에 추가한다. `NPC.Tick`이 걸을 수 있는 칸을 보려고 맵 자료를 읽으므로 `MMORPG_MAP_DIR` 환경변수로 `data/maps` 경로를 알려 줘야 한다(알리지 않으면 "맵 자료(data/maps)를 찾을 수 없다" 오류가 난다).

```csharp
using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;

var time = new FakeTimeProvider();
var slimeType = new NpcTypeData { NpcTypeId = 1, Name = "슬라임", MaxHp = 30, Attack = 5, Defence = 1, ExpReward = 25, GoldReward = 3, RespawnMs = 5000, AttackCooldownMs = 1000 };
var spawn = new NpcSpawnData { NpcId = 101, MapId = 1, NpcTypeId = 1, SpawnX = 320, SpawnY = 640, PatrolX = 384, PatrolY = 640, MoveSpeed = 64, PositionX = 320, PositionY = 640 };

// 1) 레벨 1 전사(공격 10, 공격 쿨다운 600ms)가 0, 600, 1200, 1800ms에 슬라임을 때린다.
var slime = new FieldNpc(spawn, slimeType, time);
time.Advance(TimeSpan.FromSeconds(1)); // 타임스탬프 0은 "아직 반격한 적 없음"을 뜻하므로 피한다.
foreach (var ms in new[] { 0, 600, 1200, 1800 })
{
    var dealt = slime.TakeDamage(Math.Max(1, 10 - slimeType.Defence), time.GetTimestamp());
    var retaliated = slime.Alive && slime.TryBeginAttack(time.GetTimestamp());
    Console.WriteLine($"t={ms,4}ms dealt={dealt} hp={slime.Hp} alive={slime.Alive} retaliate={retaliated} deathSeq={slime.DeathSequence}");
    time.Advance(TimeSpan.FromMilliseconds(600));
}

// 2) 죽은 슬라임에 50ms 틱을 흘려 재생성 시점을 본다. 마지막 타격 뒤 600ms는 이미 흘렀다.
var sinceDeath = 600;
while (!slime.Alive)
{
    time.Advance(TimeSpan.FromMilliseconds(50));
    sinceDeath += 50;
    slime.Tick(time.GetTimestamp());
}
Console.WriteLine($"재생성: 사망 후 {sinceDeath}ms, hp={slime.Hp}, x={slime.X}, snapshotVersion={slime.SnapshotVersion}");

// 3) 순찰: 새 슬라임을 50ms 틱 50번 돌리며 x를 본다.
var patroller = new FieldNpc(spawn, slimeType, time);
var lastX = patroller.X;
var standingTicks = new List<int>();
for (var tick = 1; tick <= 50; tick++)
{
    patroller.Tick(time.GetTimestamp());
    if (patroller.X == lastX) standingTicks.Add(tick);
    lastX = patroller.X;
    if (tick <= 3 || tick is >= 19 and <= 23) Console.WriteLine($"tick {tick,2} x={patroller.X:F2}");
}
Console.WriteLine("제자리 틱: " + string.Join(",", standingTicks));
```


```powershell
$env:MMORPG_MAP_DIR = "C:\github_edu\HandsOn_CSharp_MMORPG\data\maps"
dotnet run -c Release
```

**[실행 확인]** 출력은 이랬다.

```text
t=   0ms dealt=9 hp=21 alive=True retaliate=True deathSeq=0
t= 600ms dealt=9 hp=12 alive=True retaliate=False deathSeq=0
t=1200ms dealt=9 hp=3 alive=True retaliate=True deathSeq=0
t=1800ms dealt=3 hp=0 alive=False retaliate=False deathSeq=1
재생성: 사망 후 5000ms, hp=30, x=320, snapshotVersion=7
tick  1 x=320.00
tick  2 x=323.20
tick  3 x=326.40
tick 19 x=377.60
tick 20 x=380.80
tick 21 x=384.00
tick 22 x=384.00
tick 23 x=380.80
제자리 틱: 1,22,43
```

확인해 볼 것은 셋이다. (1) 600ms 타격에서 반격이 안 나가는 이유를 `TryBeginAttack`의 쿨다운(1000ms)으로 설명해 보라. (2) 틱 1에서 x가 움직이지 않는 이유를 `_patrolTarget` 초깃값으로 설명해 보라. (3) `snapshotVersion=7`이 타격 4 + 반격 2 + 재생성 1임을 확인하라. 쿨다운을 공격 속도가 다른 직업의 값(`class_stat.csv`의 `AttackCooldownMs`)으로 바꿔 반격 횟수가 달라지는 것도 해 보라.

### 실습 3. NPCServer 한 대로 맵 lease 보기 (개발 DB + DBWorker + Redis)

NPCServer를 보려면 DBWorker와 Redis, 개발 DB가 필요하다. Field나 Gateway는 필요 없다. 아래 명령은 PowerShell 문법으로 옮겨 적은 것이다. 집필 중에는 같은 환경변수를 `Start-Process`로 넘기는 보조 스크립트로 실행했고, 이 명령 그대로 실행하지는 않았다. 포트는 다른 서버와 겹치지 않는 값을 쓴다.

```powershell
# 1) Redis(등록소용). 빈 포트에 띄운다.
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port 6391 --bind 0.0.0.0 --save '' --appendonly no --daemonize yes"
# 2) 개발 DB 초기화(임시 폴더에)
dotnet tools/DatabaseSetup/bin/Debug/net10.0/DatabaseSetup.dll --provider Sqlite --initialize-development --data-directory "$env:TEMP\npc-lab"
# 3) 쌍별 내부 키를 만들고 환경변수로 건다(기본 키 문자열은 아무거나)
$k = & ./tools/local/Get-InternalKeyEnvironment.ps1 -BaseKey "lab"
foreach ($n in $k.Keys) { [Environment]::SetEnvironmentVariable($n, $k[$n], "Process") }
$env:RelationalDatabase__DataDirectory = "$env:TEMP\npc-lab"
$env:DBWorker__Redis = "127.0.0.1:6391"; $env:Discovery__Redis = "127.0.0.1:6391"; $env:NPC__Redis = "127.0.0.1:6391"
# 4) DBWorker — 반드시 프로젝트 폴더에서 실행한다(appsettings.json을 현재 폴더에서 읽는다)
$env:Urls = "http://127.0.0.1:6394"
Push-Location DBWorkerServer; Start-Process dotnet bin/Debug/net10.0/DBWorkerServer.dll -PassThru; Pop-Location
# 5) NPCServer — 맵 1만 Field 몫으로 남기려면 ActiveMapIds 네 칸을 모두 덮어쓴다
$env:Urls = "http://127.0.0.1:6395"
$env:NPC__DbWorkerUrl = "http://127.0.0.1:6394/"
$env:ServiceIdentity__ServiceId = "npcA"; $env:ServiceIdentity__InstanceName = "npcA"
$env:NPC__ActiveMapIds__0 = "1"; $env:NPC__ActiveMapIds__1 = "1001"; $env:NPC__ActiveMapIds__2 = "1002"; $env:NPC__ActiveMapIds__3 = "1003"
Push-Location NPCServer; Start-Process dotnet bin/Debug/net10.0/NPCServer.dll -PassThru; Pop-Location
```

**[실행 확인]** 4단계를 프로젝트 폴더가 아닌 곳에서 실행하면 `DBWorker configuration is invalid`로 바로 죽는다(`WorldId`가 0으로 읽혀서다. 직접 겪었다). 5단계에서 `ActiveMapIds__0`만 설정했을 때는 로그가 `NPC has no map to own; ... ActiveMaps=1,2,3,4`였고, 네 칸을 모두 덮어쓰자 `Maps=2,3,4`로 세 맵의 lease를 `OwnerEpoch=1`로 얻고 `NpcCount`가 3, 4, 2였다. 30초쯤 뒤 아래를 읽어 본다. 서버가 쓰는 SQLite 파일을 읽기 전용으로 열어 보는 방법이다.

```powershell
python -c "import sqlite3; c=sqlite3.connect('file:'+r'$env:TEMP\npc-lab\game-world-1.db'+'?mode=ro',uri=True); print(c.execute('select MapId,OwnerId,OwnerEpoch from NpcMapLease').fetchall()); print(c.execute('select NpcId,PositionX,PatrolTarget,StateVersion from NpcState where NpcId in (101,102,110)').fetchall())"
```

**[실행 확인]** `NpcMapLease`에 맵 2·3·4가 같은 `OwnerId`와 `OwnerEpoch=1`로 있었고, `NpcState`의 102번은 x = 377.6, `StateVersion` = 5였다. 101번(맵 1)은 위치 = 스폰, 버전 0 그대로였다.

### 실습 4. 서버를 죽여서 인계 보기

같은 설정에 `ServiceIdentity__ServiceId`와 포트만 바꿔 두 번째 NPCServer(B)를 띄운다. 로그에서 `Waiting on standby`를 확인하고 `/health/ready`가 503인 것을 본다. 그다음 A의 프로세스를 `Stop-Process -Id <A의 PID> -Force`로 끝낸다. B의 로그에 `NPC lease acquired ... OwnerEpoch=2`가 언제 찍히는지 시각을 적는다.

**[실행 확인]** 위에서 이 순서를 실행했다. 17.7.2절의 표와 그림이 그 기록이다(A 종료 13:16:43, B의 획득 13:17:02.000, 공백 약 19초, 세 맵이 같은 밀리초에 넘어감). B의 `/health/ready`는 대기 중 503, A는 200이었다. 해 볼 때는 **lease 만료 시각이 `WriterLeaseSeconds`(기본 20초)에 묶여 있다**는 점을 눈여겨보라. `DBWorker__WriterLeaseSeconds=5`로 낮추고 같은 실험을 하면 공백이 얼마나 줄어드는가는 **[도출]**이다(마지막 갱신이 5초 안에 있고 갱신이 5초마다이므로 만료까지 5초 이하가 될 텐데, 갱신 주기와 만료가 같아지면 정상 서버도 만료 직전에 갱신해야 하는 경계가 생긴다. 직접 해 보고 `Faulted`가 뜨는지 확인해 보라).

정상 종료도 확인한다.

```powershell
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:6396/internal/shutdown -Headers @{ "X-Internal-Caller" = "ops"; "X-Internal-Key" = $k["NPC__InternalKeys__ops"] }
```

**[실행 확인]** 응답 `{"result":0}`(HTTP 200) 뒤에 `Drain started`, `Drain finished`가 나오고 프로세스가 끝났으며 세 맵의 `OwnerId`가 NULL, `OwnerEpoch`는 2였다. 끝난 서버가 남긴 `StateVersion`은 종료 직전에 읽은 값과 같았다(종료 때 저장이 없다는 증거, 17.6.5절). 실험이 끝나면 띄운 프로세스(DBWorker, NPCServer, Redis)를 모두 종료한다.

### 실습 5. Field의 NPC 적재 로그 보기

**[실행 확인]** 같은 DBWorker에 Field 한 대(`Field__ServedMapIds`는 기본 `[1]`, `Field__GameTcpPort`와 `Urls`는 빈 포트, `Field__DbWorkerInternalKey`는 위 `$k["Field__DbWorkerInternalKey"]`)를 붙이자 17.4.1절의 세 줄(`Skill catalog loaded. Count=10` / `Combat catalog loaded. ClassStats=30 NpcTypes=7 Drops=139` / `NPC spawns loaded. Count=7 Maps=1`)이 나왔다. **[도출]** DBWorker를 먼저 끄고 Field를 띄우면 각 단계의 경고가 세 번씩 나오고 `NPC spawn load failed. This field has no NPCs.`로 끝날 것이다. 이 Field의 `/health/live`는 `Healthy`일 것이다. 틱 지표는 12장의 실습을 따르면 된다.

### 도전 과제

- **반격하지 않는 NPC를 하나 더 추가해 보라.** 코드를 건드리지 않고 `npc_type.csv`에 줄 하나(`Attack = 0`)와 `npc_spawn.csv`에 줄 하나를 더한다. `--validate`가 통과하는지, `--import` 뒤 Field를 재시작하면 나타나는지 본다. 데이터만으로 새 행동이 생기는 것을 확인하는 연습이다.
- **드롭 기대값을 몬테카를로로 확인하라.** `NpcTypeCatalog.RollDrops`를 10만 번 굴려 종류 7(오우거 군주)의 평균 드롭 개수가 2.79에 가까워지는지 보라(17.3.3절의 표). 그리고 줄 하나가 600‰일 때 한 줄이 나올 비율이 0.6에 수렴하는지도 본다.
- **어그로를 넣는다면 어디를 고쳐야 하는가?** `FieldNpc`는 `FieldWorld`를 모르고 플레이어도 모른다. 선공을 넣으려면 NPC가 **주변 플레이어를 알아야 한다.** `SpatialGrid.CollectNear`를 어느 단계에서 어느 빈도로 부를지, 추적 속도가 순찰 속도와 같아도 되는지, 쫓다가 벽에 막히면 어떻게 할지, 그리고 이 모든 것이 틱 예산(12장)에 얼마를 더하는지를 먼저 한 쪽 문서로 설계해 보라. 코드를 쓰기 전에 설계부터 하는 연습이다.
- **17.5.5절의 경합을 재현하는 테스트를 설계하라.** `tests/UnitTests/FieldRuntimeFixture.cs`로 `FieldRuntime`을 조립하고, NPC를 죽인 뒤 `RunTick`을 홀수·짝수 틱에서 차례로 돌려 구경꾼 세션이 `NpcKilled`를 받는지 보면 된다. 보상 응답을 일부러 늦추려면 `FakeDbWorkerHandler`가 어떻게 바뀌어야 하는가? 이 추론이 틀렸다면 어디가 틀렸는지 확인하라.
- **`Dirty`를 쓰도록 NPCServer의 저장 루프를 고쳐 보라.** `npcs.Where(n => n.Dirty)`로 거른 뒤 `StateVersion`이 정지한 NPC에서 오르지 않는지 본다. 그런데 `Tick`이 제자리에서도 `Dirty = true`를 켜는 문제를 먼저 고쳐야 한다. 어느 줄인가?
- **`ServedMapIds`와 `ActiveMapIds`가 어긋나는 것을 시작 때 잡는 방법을 설계하라.** Redis 등록소에는 Field가 자기 맡은 맵(`MapIds`)을 올린다. NPCServer가 그것을 읽으면 `ActiveMapIds`를 설정하지 않고 **계산**할 수 있다. 어떤 시점에 읽고, Field가 늦게 뜨거나 죽으면 어떻게 하는가?

---

## 17.11 정리와 다음 장 연결

이 장에서 확인한 것을 한 줄씩 줄이면 이렇다.

1. **NPC의 주인은 맵마다 하나다.** Field가 있는 맵은 Field가, 없는 맵은 맵 lease를 얻은 NPCServer가 맡는다. 둘은 서로를 부르지 않고 DB의 표(`NpcSpawn`, `NpcState`, `NpcMapLease`)에서만 만난다.
2. **서버를 둘로 나눴다가 합친 이유는 "한 마리의 writer가 둘이면 안 되고, 전투의 왕복이 틱 안에 들어오면 안 된다"였다.** 대가는 활성 맵 NPC의 영속성 포기, 순찰 코드의 복제, 설정 두 곳의 일치라는 운영 약속이다.
3. **NPC의 행동은 순찰, 맞으면 한 번 반격, 죽음, 재생성이 전부다.** 능력치와 행동의 차이(허수아비가 반격하지 않는 것)는 코드가 아니라 데이터(`Attack = 0`)가 만든다.
4. **전투의 한 사이클은 틱의 커맨드 단계 안에서 끝나고, 보상만 틱 밖으로 나간다.** 그 틈에서 보상 실패가 조용하고 사망 연출이 경합에 지는 약점이 생긴다.
5. **NPCServer는 맵 단위 lease와 epoch로 인계한다.** 직접 확인한 공백은 약 19초이고 옛 주인의 늦은 요청은 epoch가 거른다. 정상 종료는 lease를 반납하지만 마지막 저장은 하지 않는다.
6. **"월드당 NPCServer 하나"는 옛 제약이다.** 지금은 맵 단위이지만 맵을 균등하게 나누는 코드는 없다.
7. **상용의 NPC AI(행동 트리·어그로·길찾기·활성화 반경)와는 먼 거리에 있고, 그 거리는 YAGNI로 의도한 것이다.** 확장 지점은 `FieldNpc.Tick` 한 곳이다.

NPC는 맵의 메모리에 살고, 그 맵은 한 Field가 맡는다. 그러면 플레이어가 맵을 옮기면 NPC는 어떻게 되는가. 플레이어는 다른 Field의 NPC를 만나고, 같은 맵의 다른 채널로 옮겨도 NPC는 **독립된 사본**이다. 다음 **[18장 맵 전이·채널 변경·퇴장과 저장](ch18-transition-leave-save.md)**은 캐릭터가 한 Field에서 다른 Field로 건너가는 3단계 전이(prepare, commit, activate)와 취소, 채널 변경, 퇴장 때의 저장과 lease 반납을 다룬다. 이 장의 `OwnerEpoch`가 거기서 캐릭터 이동 한복판의 펜싱 토큰으로 다시 나온다. 이 장에서 맛만 본 보상 트랜잭션과 사망·부활은 [19장 전투와 성장](../part5-content/ch19-combat-growth.md)에서 끝까지 따라간다.

# 31장 확장 — 채널·디스커버리·샤드

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 서버를 한 대 더 띄우면 접속자를 더 받을 수 있는가? 이 질문의 답은 코드가 어디에 "하나"를 박아 두었는가에 달려 있다. 이 저장소는 처음에 그 하나가 넷이었다. 이 장은 그 넷을 어떻게 풀었는지, 풀고 나서 새로 생긴 일(누가 길을 알려 주는가, 언제 늘리는가, 하나가 죽으면 무엇이 남는가)을 코드와 직접 실행으로 따라간다. 그리고 아직 풀지 못한 하나, 단일 Redis와 캐릭터 단위 샤딩이 없다는 것도 같은 무게로 적는다.

**먼저 알고 오면 좋은 것**: Redis 키와 TTL([9장](../part3-entry/ch09-redis-ticket.md)), Gateway의 입장 절차([10장](../part3-entry/ch10-gateway-field-entry.md)), 접속 대기열([11장](../part3-entry/ch11-session-lifecycle.md)), NPCServer의 맵 단위 lease([17장](../part4-field/ch17-npc.md)), 맵 전이와 채널 변경([18장](../part4-field/ch18-transition-leave-save.md)). 이 장은 DB 쪽의 월드 샤드를 다시 설명하지 않는다. 그 이야기는 [30장](ch30-db-layer-migration.md)이 했다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 같은 맵을 맡은 Field 두 대가 어떻게 구분되고, Gateway가 설정 파일 없이 그 길을 어떻게 알게 되는가.
2. Field 한 대가 죽을 때, 같은 채널을 실수로 두 프로세스가 주장할 때, 등록소가 느려질 때 라우트 표와 접속자에게 무슨 일이 일어나는가.
3. 증설과 축소를 누가 판단하고 누가 실행하는가, 그 판단이 일부러 느리고 보수적인 이유와 그 판단의 허점.
4. 이 구조가 어디서 한계에 닿는가. 단일 Redis, 채널 쏠림, 캐릭터 단위 샤딩이 없다는 것.

---

## 31.1 이 장에서 풀 문제

접속자가 늘면 서버를 더한다. 말은 쉽지만, 이 저장소는 한동안 서버를 더할 수 없게 만들어져 있었다. scale-out 문서의 첫 문단이 그 사정을 한 줄로 적는다. **하나로 강제돼 있던 것을 여러 개로 푼다.** 풀어야 했던 하나는 넷이었다.

| 하나로 박혀 있던 것 | 왜 문제였나 | 푼 방법 | 이 장의 절 |
| --- | --- | --- | --- |
| **맵당 Field 하나** | `FieldRouteTable`이 `MapId → Field`의 1:1 사전이었다. 같은 맵에 Field를 둘 띄우면 시작할 때 거부됐다. 그래서 한 맵의 인원 상한이 곧 Field 한 대의 상한(AOI 구현에서 올린 `MaxCharacters` 200)이었다 | 열쇠를 `(MapId, ChannelId)`로 바꿨다 | 31.2.3, 31.4 |
| **월드당 NPCServer 하나** | `NpcWorldLease`가 `Id CHECK(Id = 1)`로 행이 하나뿐이어서 DB 제약이 서버 대수를 강제했다 | **맵 단위** lease(`NpcMapLease`). 17장에서 이미 봤다 | 31.2.5 |
| **설정에 박힌 Field 주소** | Field를 한 대 붙이려면 Gateway 설정을 고치고 Gateway를 다시 띄워야 했고, 그 순간 접속자가 전부 끊겼다. **증설이 곧 장애**였다 | Redis를 서비스 등록소로 쓴다. Field가 자기를 알리고 Gateway가 읽는다 | 31.3, 31.4 |
| **정원 없는 입장** | 몰리면 서버가 아니라 사용자가 먼저 무너진다 | 월드 정원과 대기열, Field별 `MaxCharacters` | 31.5 |

넷을 풀고 나면 다섯 번째 질문이 남는다. **언제, 몇 대를 더 띄울 것인가.** 길이 열려도 그 길로 Field를 보내는 쪽이 사람이면 증설은 새벽 세 시의 전화가 된다. 그래서 이 저장소는 판단하는 쪽(`ScalingAdvisor`)을 따로 만들었고, 실행하는 쪽은 오케스트레이터의 몫으로 남겼다(31.6).

```mermaid
flowchart LR
  A["맵당 Field 하나"] -->|"열쇠를 (맵, 채널)로"| A2["같은 맵의 Field 여럿"]
  B["월드당 NPCServer 하나"] -->|"맵 단위 lease"| B2["NPCServer 여럿<br/>(17장)"]
  C["설정에 박힌 주소"] -->|"Redis 서비스 등록소"| C2["Field를 붙였다 떼도<br/>Gateway 재시작 없음"]
  D["정원 없는 입장"] -->|"월드 정원과 대기열"| D2["몰리면 줄을 세운다<br/>(11장)"]
  E["언제 늘릴지는 사람"] -->|"ScalingAdvisor"| E2["판단은 코드, 실행은<br/>오케스트레이터"]
```

> **앞 장 요약 (9·10·11·17·18·30장)**: Redis에는 서비스 등록소 키(`service:*`)가 있고 5초마다 갱신되는 15초짜리 TTL이다. 등록소만 여러 Redis에 이중으로 쓸 수 있지만 계정 lease·티켓·대기열은 그럴 수 없다(9장). Gateway는 입장마다 `RouteEpoch`를 하나 올려 Field로 보낸다(10장). 접속 대기열은 월드 단위 정원을 Lua 하나로 판정한다(11장). NPCServer의 lease는 월드가 아니라 맵 단위이고 먼저 뜬 서버가 맡을 수 있는 맵을 전부 가져간다(17장). 채널 변경은 맵 전이와 같은 3단계 절차를 탄다(18장). 월드마다 Game DB와 DBWorker가 한 벌씩이다(30장).

문제의 크기는 숫자로 보는 것이 빠르다. [성능 기준선](../../docs/performance-baseline.md) 9절은 맵 하나를 채널 5개로 나눠 채널마다 200명, 모두 1,000명을 20분 동안 돌렸다. 입장은 998명이었고 끊김은 0이었으며 이동 왕복 지연 p50은 112.16ms로, 200명 한 채널의 기준값 111ms와 거의 같았다. "채널로 나누는 것이 통한다"는 문서의 결론이다. 단 이 값은 이 장에서 다시 재지 않았다. 조건도 함께 읽어야 한다. 서버와 부하 생성기가 같은 머신이었고 모든 프로세스가 루프백으로 통신했다(같은 문서 1절, [production-gap](../../docs/production-gap.md) 2.3절).

---

## 31.2 큰 그림

### 31.2.1 로컬 토폴로지: 15개 프로세스

`tools/local/Start-Servers.ps1`이 띄우는 로컬 구성이 이 장의 모든 실험의 배경이다. 월드 1에는 Gateway가 둘(하나는 11장의 인계 시험용), 같은 맵을 채널별로 나눠 맡는 Field가 넷, NPCServer와 DBWorker가 하나씩 있다. 월드 2는 채널이 하나라 더 작다.

![로컬 15개 프로세스의 토폴로지. 월드 1과 월드 2, 그리고 아래의 Redis 등록소](../images/ch31-topology.svg)

프로세스를 세어 보면 Login 1, CharacterInfo 1, 월드 1의 Gateway 2·Field 4·NPC 1·DBWorker 1, 월드 2의 Gateway 1·Field 2·NPC 1·DBWorker 1로 15개다(`Start-Servers.ps1` 190~280행에서 `Start-ServerProcess`를 직접 부르는 줄이 15개이고, 채널 3 이상을 띄우는 반복문(233행)은 `-Map1Channels`를 올릴 때만 더해진다). 이 장에서 눈여겨볼 것은 두 가지다.

- Field 넷은 **같은 맵 파일 묶음(맵 1·3·4와 맵 2)을 채널 1과 2로 한 벌씩** 맡는다. 같은 `FieldServer.dll`을 환경 설정만 다르게 네 번 띄운 것이다.
- Gateway의 설정 어디에도 Field의 주소가 없다. 아래는 채널 2 Field를 띄우는 부분이다.

```powershell
    # 같은 맵의 2채널. 설정에 라우트를 적지 않는다 — 이 프로세스가 스스로 등록소에 올리고 Gateway 가 그것을 읽는다.
    Start-ServerProcess "field-world-1-map-1-ch2" "FieldServer/FieldServer.csproj" "FieldServer/bin/Debug/net10.0/FieldServer.dll" "http://127.0.0.1:25240/health/ready" @{
        "Urls" = "http://127.0.0.1:25240"
        "ServiceIdentity__ServiceId" = "field-world-1-map-1-ch2"
        "ServiceIdentity__InstanceName" = "field-map-1-ch2"
        "Field__ChannelId" = "2"
        "Field__GameTcpPort" = "25241"
        "Field__ServedMapIds__1" = "3"
        "Field__ServedMapIds__2" = "4"
    }
```
*`tools/local/Start-Servers.ps1:201-210`*

주석이 요점이다. "설정에 라우트를 적지 않는다. 이 프로세스가 스스로 등록소에 올리고 Gateway가 그것을 읽는다." 채널을 하나 더 열려면 `Field__ChannelId`와 포트만 다른 프로세스를 한 대 더 띄우면 되고, 어느 설정 파일도 고치지 않는다. 같은 스크립트의 220~234행은 `-Map1Channels` 인자로 채널 3 이상을 반복문으로 띄운다. 부하 시험에서 채널 5개를 쓴 것이 그 경로다.

### 31.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **채널(channel)** | 같은 맵의 한 사본. 사본마다 Field 프로세스가 따로 있어 플레이어·NPC·시야가 서로 섞이지 않는다 | `Field:ChannelId`, 티켓의 채널 칸 |
| **인스턴스 맵** | 채널과 같은 물건인데 **사본을 서버가 골라 준다**(파티 단위). 맵 데이터의 `instanced` 플래그 하나로 갈린다 | `MapCatalog.IsInstanced`, Redis `instance-slot:*` |
| **서비스 등록소** | 떠 있는 프로세스 목록. Redis에 둔다. Consul·etcd 대신 쓰는 이유는 "이미 있어서"다 | `SharedDiscovery/ServiceRegistry.cs` |
| **심장 박동(heartbeat)** | 자기 등록을 주기적으로 다시 쓰는 것. TTL이 지나면 등록이 저절로 사라진다 | `ServiceHeartbeat` |
| **라우트(route)와 라우트 표** | `(맵, 채널) → Field 주소` 한 줄과 그 모음. Gateway 메모리에 있다 | `FieldRouteTable` |
| **route epoch** | 라우트 표의 세대가 **아니다**. 입장·전이마다 Gateway가 올리는 번호로, 옛 경로에서 늦게 온 패킷을 가려낸다(31.4.5, 27.3.10) | `FieldAdmissionCommand.RouteEpoch` |
| **점유율(occupancy)** | `현재 캐릭터 수 / 정원`. Field가 박동에 실어 보낸다 | `ServiceRegistration.Characters`, `MaxCharacters` |
| **고수위·저수위(watermark)** | 늘릴 선(0.8)과 줄일 선(0.25). 둘을 벌려 두는 것이 히스테리시스다 | `ScalingPolicy` |
| **히스테리시스·쿨다운·떨림(flapping)** | 늘리는 선과 줄이는 선이 달라야 경계에서 왔다 갔다 하지 않는다. 방금 움직였으면 쉰다. 그러지 않아 늘렸다 줄였다를 반복하는 것이 떨림이다 | `ScalingAdvisor` |
| **오케스트레이터** | 판단을 받아 실제로 프로세스를 띄우고 내리는 쪽. 이 저장소에는 로컬 스크립트뿐이다 | `tools/ops/Invoke-AutoScale.ps1` |

용어 정의는 [용어집](../appendix/a-glossary.md)을 따랐다. 단 용어집의 `route epoch` 정의("오래된 라우트가 새 라우트를 덮지 못하게 하는 세대")는 코드가 하는 일과 다르게 읽힌다. 27.3.10절이 이미 지적했고 31.4.5에서 코드로 다시 본다.

### 31.2.3 채널과 인스턴스는 같은 물건이다

scale-out 문서 1.2절의 정리가 이 설계의 핵심이다. 채널과 인스턴스 던전을 서로 다른 장치로 만들지 않았다. **둘은 "같은 맵의 다른 사본"이라는 같은 물건이고, 다른 것은 누가 사본을 고르는가뿐이다.**

| | 보통 맵(채널) | 인스턴스 맵 |
| --- | --- | --- |
| 사본을 고르는 쪽 | 사람. 월드 선택 화면과 채널 변경 요청 | 서버. 파티 단위로 배정 |
| 이어짐 | 채널이 그대로 따라간다. 1채널 마을에서 나오면 1채널 들판이다 | 같은 파티는 같은 자리 |
| 자리 반납 | 없음 | 마지막 한 명이 나갈 때(TTL은 비정상 종료의 안전망) |
| 데이터 | `instanced: false` | `instanced: true` |

덕분에 라우트 표, Field 링크, 입장 검사는 채널과 인스턴스를 구별하지 않는다. 열쇠가 `(맵, 채널 번호)`이기만 하면 된다. 인스턴스 자리 배정(`InstanceStore`)은 9.3.7절이 코드로 읽었으므로 여기서는 반복하지 않는다. 이 장에서는 "자리를 못 얻으면 입장 자체를 시작하지 않는다"는 사실(31.5.6)만 쓴다.

채널 사이에는 **아무것도 공유되지 않는다.** 한 채널의 플레이어는 다른 채널의 플레이어를 보지 못한다(시야는 Field 안의 격자다, 16장). NPC도 채널마다 Field 메모리에 따로 만들어져서 같은 `NpcId` 슬라임이 채널 1과 채널 2에 독립된 둘로 있다(17.7.5절). 채널의 목적이 사용자를 나누는 것이므로 의도된 동작이다. 그래서 채널을 나누는 것은 **상태를 공유하지 않는 수평 확장**이고, 공유하는 것은 DB의 캐릭터 상태뿐이다. 그 공유가 깨지지 않게 하는 것이 writer lease다(27장).

### 31.2.4 누가 등록하고 누가 읽는가

등록소를 쓰는 역할이 셋이다. 코드에서 `AddServiceDiscovery`를 부르는 곳(`DBWorkerServer/Program.cs:64`, `FieldServer/Program.cs:64`, `NPCServer/Program.cs:47`)과 `Lookup`·`ResolveAtStartup`을 부르는 곳을 `grep`으로 모았다.

| 역할(`Role`) | 등록하는 쪽 | 읽는 쪽 | 읽는 때 |
| --- | --- | --- | --- |
| `field` | Field. 월드·채널·맵 목록·HTTP 주소·게임 링크 주소·점유율 | Gateway(`FieldRouteDiscovery`) | 3초마다(설정 1~60초) |
| | | Login(`WorldChannelProvider`) | 월드 목록·입장 요청마다(캐시 없음) |
| | | Login(`ScalingWatcher`) | 15초마다(설정 1~600초) |
| `db-worker` | DBWorker. HTTP 주소 | Field·Gateway·NPC·CharacterInfo | **기동할 때 한 번**(`ResolveAtStartup`) |
| `npc` | NPCServer. 맡은 맵 목록 | **없다** | 무엇이 떠 있는지 한곳에서 보기 위한 것 |

**Field 길만 동적이고 DBWorker 주소는 기동 때 한 번이다.** 의도한 차이다. Field는 늘었다 줄었다 하는 층이고, DBWorker는 샤드(월드 DB)의 주인이라 자리를 옮기는 것이 애초에 무중단 동작이 아니다. 그리고 **Gateway와 Login은 등록하지 않는다.** 그래서 클라이언트가 접속할 Gateway의 주소는 등록소가 아니라 마스터 자료에서 온다(31.7.1). Gateway를 늘리는 쪽의 확장은 이 장의 범위 밖이고 31.10에서 약점으로 적는다.

### 31.2.5 NPCServer: 맵 단위 lease

`docs/scale-out.md` 2.5절은 "여러 대가 맵을 나눠 맡고, 한 대가 죽으면 그 맵만 남은 대가 가져간다"고 쓴다. 17.7.3절이 이미 확인했듯이 **lease 단위가 가능하게 한 일이지 코드가 하는 일이 아니다.** 먼저 뜬 NPCServer가 맡을 수 있는 맵을 모두 가져가고 나중에 뜬 서버는 전부 대기한다. 그래서 운영에서는 "월드마다 한 대, 두 번째는 대기하는 예비"로 쓰는 것이 지금 코드와 맞는다. 맵을 서버에 고르게 나누는 코드는 없다. 이 장에서 NPCServer는 이 이상 다루지 않는다.

---

## 31.3 서비스 등록소: 등록하고, 읽고, 사라진다

### 31.3.1 등록 내용: 주소와 점유율

프로세스 한 대의 등록은 레코드 하나다.

```csharp
public sealed record ServiceRegistration
{
    /// <summary>서비스 종류. <c>field</c>, <c>db-worker</c>, <c>gateway</c> 처럼 ServiceIdentity 의 Role 과 같은 값이다.</summary>
    public string Role { get; init; } = string.Empty;

    /// <summary>같은 역할 안에서 이 프로세스를 가리키는 이름. ServiceIdentity 의 ServiceId 다.</summary>
    public string ServiceId { get; init; } = string.Empty;

    public int WorldId { get; init; }

    /// <summary>Field 만 쓴다. 같은 맵을 나눠 맡은 사본 번호다.</summary>
    public int ChannelId { get; init; }

    /// <summary>Field 만 쓴다. 이 프로세스가 맡은 맵 번호.</summary>
    public int[] MapIds { get; init; } = [];

    public string HttpBaseUrl { get; init; } = string.Empty;

    /// <summary>Field 만 쓴다. Gateway 가 붙는 게임 링크 주소.</summary>
    public string TcpHost { get; init; } = string.Empty;
    public int TcpPort { get; init; }

    /// <summary>
    /// 지금 이 프로세스가 들고 있는 캐릭터 수와 정원. Field 만 채운다.
    ///
    /// 심장 박동에 실어 보내는 이유는 "언제 늘릴지"를 정하려면 <b>지금 얼마나 차 있는가</b>가
    /// 필요한데, 그 값을 따로 모으려면 수집 경로를 하나 더 만들어야 하기 때문이다.
    /// 이미 3초마다 오가는 등록에 두 숫자를 얹는 편이 훨씬 싸다.
    /// </summary>
    public int Characters { get; init; }
    public int MaxCharacters { get; init; }

    public bool IsValid() => !string.IsNullOrWhiteSpace(Role) && !string.IsNullOrWhiteSpace(ServiceId)
        && WorldId > 0 && Uri.TryCreate(HttpBaseUrl, UriKind.Absolute, out _);
}
```
*`SharedDiscovery/ServiceRegistration.cs:12-46`*

필드를 읽는 순서대로 짚는다. `Role`과 `ServiceId`가 이름이고(`ServiceId`는 설정의 `ServiceIdentity`에서 온다), `WorldId`·`ChannelId`·`MapIds`는 Field만 채운다. 주소는 HTTP(내부 요청용)와 TCP(게임 링크용) 둘이다. 마지막의 `Characters`와 `MaxCharacters`가 점유율이고, 31.6의 증설 판단이 읽는 유일한 재료다. 주석이 이유를 적었다. 점유율을 따로 모으려면 수집 경로를 하나 더 만들어야 하는데, 이미 5초마다 오가는 등록에 두 숫자를 얹는 편이 훨씬 싸다.

두 가지를 눈여겨본다. **주소만 담는다.** 비밀 키는 담지 않는다. Redis를 읽을 수 있는 누구나 볼 수 있기 때문이다. 그리고 `IsValid`가 거르는 것은 이름·월드·HTTP 주소의 형식뿐이다. Field에 한해 "채널이 양수인가", "맵 목록이 비어 있지 않은가"는 여기서 보지 않고 `FieldRouteOptions.IsValid`(`GatewayServer/GatewayOptions.cs:23`)와 `FieldRouteTable.Update`가 읽는 쪽에서 거른다.

[직접 실행] Field 두 대(채널 1과 채널 2)를 띄운 Redis에서 실제 값을 꺼냈다(31.11 실습 1).

```text
{"role":"field","serviceId":"ch31-field-a","worldId":1,"channelId":1,"mapIds":[1,3,4],"httpBaseUrl":"http://127.0.0.1:27391/","tcpHost":"127.0.0.1","tcpPort":27393,"characters":0,"maxCharacters":200}
```
*실행 출력(`redis-cli GET service:1:field:ch31-field-a`). 줄바꿈은 읽기 쉽게 지웠다.*

JSON 키가 소문자로 시작하는 것은 `JsonSerializerDefaults.Web` 때문이다. 이 값 하나가 "채널 1이 맵 1·3·4를 맡고, 이 주소로 가라"는 이야기의 전부다.

### 31.3.2 두 종류의 키

| 키 | 내용 | TTL |
| --- | --- | --- |
| `service:{월드}:{역할}:{serviceId}` | 위의 등록 JSON | **15초** |
| `service-index:{월드}:{역할}` | 그 역할의 `serviceId` 집합 | **없다** |

색인을 따로 두는 이유는 조회에서 `SCAN`을 쓰지 않기 위해서다. `SCAN`은 키 공간 전체를 훑는다. 게임 트래픽이 도는 Redis에서 몇 초마다 돌릴 물건이 아니다. 대신 색인에는 **죽은 항목이 남는다.** 프로세스가 죽어 등록 키는 TTL로 사라져도 색인의 멤버는 지워 주는 사람이 없다. 그 정리를 조회가 맡는다(31.3.4). 9.3.8절이 한 줄로 적은 "TTL이 없는 구조는 정리 책임을 조회가 진다"가 이것이다.

### 31.3.3 심장 박동: 주기는 TTL의 3분의 1

등록을 쓰는 코드는 9.3.8절이 `Announce`를 이미 보였다(`ServiceRegistry.cs:42-64`). 그 호출을 되풀이하는 쪽이 `ServiceHeartbeat`다.

> **고친 뒤(O9).** 아래 코드는 책이 처음 읽은 `ServiceHeartbeat`(호스트가 뜨자마자 등록)다. 저장소는 그 뒤 등록을 **readiness를 따르게** 고쳤다. 절 끝의 "고친 뒤"를 본다.

```csharp
public sealed class ServiceHeartbeat(ServiceRegistry registry, ServiceRegistration registration,
    ILogger<ServiceHeartbeat> logger, IServiceLoadProbe? load = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        registry.Announce(Current());
        logger.LogInformation("Service announced. Role={Role} Service={ServiceId} Channel={ChannelId}",
            registration.Role, registration.ServiceId, registration.ChannelId);
        using var timer = new PeriodicTimer(Lifetime / 3);
        try
        {
            while (await timer.WaitForNextTickAsync(token)) registry.Announce(Current());
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// 지금 이 순간의 등록 내용. 주소는 기동할 때 정해지지만 점유율은 매번 다르다 —
    /// 박동마다 다시 읽지 않으면 등록소에 남는 숫자가 기동 직후의 0으로 굳는다.
    /// </summary>
    private ServiceRegistration Current()
        => load is null ? registration : registration with { Characters = load.Characters, MaxCharacters = load.MaxCharacters };

    public override async Task StopAsync(CancellationToken token)
    {
        // 등록을 먼저 지운다. 그래야 종료를 시작한 프로세스로 새 요청이 흘러들지 않는다.
        registry.Withdraw(registration);
        await base.StopAsync(token);
    }

    private static TimeSpan Lifetime => ServiceRegistry.Lifetime;
}
```
*`SharedDiscovery/ServiceHeartbeat.cs`(고치기 전 모양)*

`ExecuteAsync`의 순서는 "먼저 한 번 등록, 그다음 `Lifetime / 3`(5초)마다 되풀이"다. 주기가 TTL의 3분의 1인 것이 요점이다. Redis가 잠깐 흔들려 한두 번을 놓쳐도 등록이 사라지지 않고, 프로세스가 정말 죽으면 TTL 안에 사라진다. `Current()`는 박동마다 점유율을 **다시 읽어** 등록 레코드에 얹는다. 주석대로 다시 읽지 않으면 등록소의 숫자가 기동 직후의 0으로 굳는다. `registration with { ... }`는 C#의 `record` 복사 문법이라 원본 등록은 그대로 두고 점유율만 바꾼 사본을 만든다.

점유율을 가진 쪽은 Field의 입장 등록소(`AdmissionRegistry`)다. 박동이 알아야 하는 것은 두 숫자뿐이라 인터페이스(`IServiceLoadProbe`)는 속성 둘이고, Field가 기동할 때 그것을 박동에 이어 준다.

```csharp
    // 등록소에 점유율을 함께 싣는다. 입장 등록소가 그 값을 아는 유일한 자리다.
    builder.Services.AddSingleton<SharedDiscovery.IServiceLoadProbe>(services => services.GetRequiredService<AdmissionRegistry>());
    builder.Services.AddServiceDiscovery(new ServiceRegistration
    {
        Role = "field",
        ServiceId = identity.ServiceId,
        WorldId = options.WorldId,
        ChannelId = options.ChannelId,
        MapIds = [.. options.ServedMapIds],
        HttpBaseUrl = ServiceAddress.Of(builder.Configuration["Urls"], options.AdvertiseHost),
        TcpHost = options.AdvertiseHost,
        TcpPort = options.GameTcpPort,
    });
```
*`FieldServer/Program.cs:65-77`*

`AdvertiseHost`와 `ServiceAddress.Of`가 "어디로 오라"를 만든다. 서버는 보통 `0.0.0.0`으로 듣지만 상대에게 알려 줄 주소는 그것이 아니기 때문이다. 포트는 `Urls` 설정에서 뽑는다. 같은 값을 설정 두 곳에 적으면 언젠가 어긋나고, 그때 증상은 "왜인지 아무도 나에게 오지 않는다"라 찾기 어렵다(`ServiceAddress.cs:3-9` 주석). 반대로 로컬 기본값은 `AdvertiseHost`가 `127.0.0.1`이라서(`FieldServer/appsettings.json:38`), **Field를 다른 머신에 띄우면 이 값을 반드시 바꿔야 한다.** 바꾸지 않으면 Gateway가 자기 머신의 루프백으로 붙으려다 실패한다.

```csharp
    /// <summary>지금 이 Field 가 들고 있는 캐릭터 수.</summary>
    int SharedDiscovery.IServiceLoadProbe.Characters => Count;

    /// <summary>이 Field 의 정원. 점유율은 이 둘의 비다.</summary>
    int SharedDiscovery.IServiceLoadProbe.MaxCharacters => _options.MaxCharacters;
```
*`FieldServer/AdmissionRegistry.cs:188-192`*

189행이 점유율의 분자다. `Count`는 입장 항목 수이고, 분모는 `_options.MaxCharacters`(192행)다. **분자가 Field 프로세스 전체의 인원이라는 점**은 31.6.5에서 문제가 된다. 한 Field가 맵 1·3·4를 함께 맡으면 세 맵이 같은 숫자를 본다.

그리고 박동이 **준비(readiness)와 무관했다**는 점을 기록해 둔다(고치기 전). `ServiceHeartbeat`는 호스트가 뜨자마자 첫 줄에서 등록했다. [직접 실행] DBWorker 없이 Field를 띄운 실습에서 로그의 순서는 이랬다.

```text
16:40:14.434 [INF] Service announced. Role=field Service=ch31-field-a Channel=1
16:40:14.489 [INF] Field game link listening. Port=27393 Tls=True
16:40:23.665 [WRN] Skill catalog load failed. Skills are unavailable on this field.
16:40:32.835 [WRN] Combat catalog load failed. Field falls back to built-in stats.
16:40:41.964 [WRN] NPC spawn load failed. This field has no NPCs.
```
*실행 출력(`ch31-field-a.out.log` 발췌, 로그 한 줄의 앞쪽 시각·수준만 남겼다).*

Field는 등록을 마친 지 0.3초 뒤에 게임 링크를 열었고, 그 뒤 약 27초 동안 DBWorker가 없어 표 세 개를 읽지 못했다. 그동안 등록소에는 이 Field가 **살아 있는 서버로** 올라가 있었다. Field의 `/health/ready`는 DBWorker 도달 여부까지 본다(`FieldServer/Program.cs:35-42`). 그러나 Gateway가 길을 만드는 근거는 readiness가 아니라 **등록**이다. 즉 이 저장소에서 등록은 "여기 있다(live)"이지 "받을 준비가 됐다(ready)"가 아니다. 준비 안 된 Field로 입장이 가면 DBWorker 호출이 실패해 입장이 거절되고 사용자는 캐릭터 선택 화면으로 돌아간다(10.4절). 상용이라면 준비가 되기 전에는 등록하지 않거나, 등록 레코드에 상태 칸을 두어 읽는 쪽이 거를 것이다. 이 저장소는 그러지 않는다(31.10 약점 표).

**고친 뒤(O9).** `ServiceHeartbeat`는 이제 `HealthCheckService`로 `ready` 태그 검사 전체를 1초마다 돌려, 통과한 뒤에야 첫 등록을 하고(그 뒤 TTL/3 간격으로 갱신) 준비가 풀리면 `Withdraw`한다(`SharedDiscovery/ServiceHeartbeat.cs:41-78`). 그래서 위 실습처럼 DBWorker 없이 뜬 Field는 `db-worker`·`catalogs` 검사가 걸려 등록소에 오르지 않고, 정상 종료가 시작되면(readiness가 `not-draining`으로 내려간다) 1초 안에 등록이 거둬진다. 한계: 등록 레코드에 상태를 싣는 방식이 아니라 "준비되기 전에는 등록하지 않는" 방식이라, 읽는 쪽이 "있지만 준비 안 됨"과 "없음"을 구분하지 못한다. readiness 검사가 비싼 서버는 1초마다 그 검사를 한 번 더 돈다.

등록하는 쪽의 마지막 일은 정상 종료 때 자기 등록을 지우는 것이다. `StopAsync`가 `Withdraw`를 부르고 TTL을 기다리지 않아 다른 프로세스가 곧바로 알아차린다. 다만 이 서비스는 **호스트에서 가장 먼저 등록돼서 가장 나중에 멈춘다.** `AddServiceDiscovery`의 주석이 그 의도를 적는다.

```csharp
    /// <summary>
    /// 이 프로세스를 등록소에 올린다. Redis 연결은 이미 DI 에 있는 것을 쓴다.
    ///
    /// 심장 박동을 <b>가장 먼저</b> 등록한다. 호스트가 등록 역순으로 멈추므로, 먼저 등록하면
    /// 가장 나중에 멈춘다 — 종료 절차가 끝날 때까지 자기 주소가 살아 있어야 남은 요청이 도착한다.
    /// 실제로 "새 손님을 받지 않는다"는 readiness 가 알린다.
    /// </summary>
    public static IServiceCollection AddServiceDiscovery(this IServiceCollection services, ServiceRegistration registration)
    {
        services.AddSingleton<ServiceRegistry>();
        services.AddSingleton(registration);
        services.AddHostedService<ServiceHeartbeat>();
        return services;
    }
```
*`SharedDiscovery/ServiceHeartbeat.cs:61-74`*

종료가 끝날 때까지 자기 주소가 살아 있어야 남은 요청이 도착한다는 뜻이다. 새 손님을 막는 일은 readiness가 한다. 위 `StopAsync` 안의 주석("등록을 먼저 지운다")과 이 주석("가장 나중에 멈춘다")은 반대 방향으로 읽힌다. 25.3.4절이 실제 순서를 실험으로 확인했고, 종료 시퀀스에서 등록 해제는 **맨 마지막**이다(25.3.7절 표). 그 사이 등록이 살아 있어 Gateway가 계속 이 Field로 입장을 보낼 수 있고 Field는 `Full`로 거절한다. 이 책은 25장의 실험을 따른다.

### 31.3.4 조회: 모두 읽어 합치고, 죽은 색인을 걷어낸다

읽는 쪽의 핵심은 `ServiceRegistry.Lookup`이다. 함수의 위 주석은 세 가지를 약속한다. 모든 등록소 Redis를 읽어 합친다, 아무 데서도 답이 없으면 빈 목록이다, 빈 목록은 "모른다"로 다뤄야 한다.

```csharp
    public IReadOnlyList<ServiceRegistration> Lookup(int worldId, string role)
    {
        var found = new Dictionary<string, ServiceRegistration>(StringComparer.Ordinal);
        foreach (var connection in connections.All)
        {
            try
            {
                var database = connection.GetDatabase();
                var serviceIds = database.SetMembers(IndexKey(worldId, role));
                if (serviceIds.Length == 0) continue;

                var values = database.StringGet([.. serviceIds.Select(id => (RedisKey)DetailKey(worldId, role, id.ToString()))]);
                var stale = new List<RedisValue>();
                for (var index = 0; index < values.Length; index++)
                {
                    if (!values[index].HasValue) { stale.Add(serviceIds[index]); continue; }
                    var registration = JsonSerializer.Deserialize<ServiceRegistration>(values[index].ToString(), SerializerOptions);
                    if (registration is not null && registration.IsValid()) found[registration.ServiceId] = registration;
                }

                // 죽은 항목을 색인에서 걷어낸다. 그대로 두면 조회할 때마다 없는 키를 계속 묻게 된다.
                if (stale.Count > 0) database.SetRemove(IndexKey(worldId, role), [.. stale]);
            }
            catch (Exception exception) when (exception is RedisException or JsonException)
            {
                logger.LogWarning(exception, "Service lookup failed on one registry endpoint. World={WorldId} Role={Role}", worldId, role);
            }
        }

        return [.. found.Values];
    }
```
*`SharedDiscovery/ServiceRegistry.cs:92-122`*

한 줄씩 읽는다.

- **94행** 결과를 `serviceId`를 열쇠로 하는 사전에 모은다. 같은 등록이 두 Redis에 있으면 하나로 접힌다.
- **95~100행** 등록소 Redis마다 색인(`SetMembers`)을 읽는다. 비어 있으면 다음 Redis로 간다.
- **103행** 색인의 멤버마다 상세 키를 `StringGet`으로 **한 번에** 읽는다. N번의 왕복이 아니라 한 번이다.
- **107행** 상세 키가 없으면(TTL로 사라졌으면) 그 멤버를 `stale` 목록에 넣는다. 색인에는 남아 있고 키는 없는 바로 그 경우다.
- **109행** 내용이 있으면 JSON을 읽고 `IsValid`를 통과한 것만 받는다.
- **113행** `stale`을 색인에서 지운다. **죽은 항목의 청소가 조회에 얹혀 있다.**
- **115행** 잡는 예외는 `RedisException`과 `JsonException`뿐이다. 이 범위가 31.9.2에서 문제가 된다.

[직접 실행] 이 청소를 눈으로 확인했다. Field B를 강제 종료하고 15초가 지난 뒤, 색인에는 두 멤버가 그대로 있고 B의 상세 키는 없었다(같은 현상을 1초 간격으로 잰 그래프는 31.9.1에 있다). `Lookup`을 한 번 부르자 B만 걷혔다.

```text
index before lookup: ch31-field-a,ch31-field-b
  ch31-field-a ch=1 maps=[1,3,4] http=http://127.0.0.1:27391/ tcp=127.0.0.1:27393 load=0/200
index after lookup:  ch31-field-a
```
*실행 출력(임시 프로브 `Probe lookup`, 31.11 실습 1). 같은 날 같은 Redis에서 B 강제 종료 후 측정했다.*

`ResolveHttpBaseUrl`(124~131행)은 이 `Lookup`의 첫 결과를 돌려주는 작은 도우미다. 주석이 "월드마다 한 대인 서비스(DBWorker)에만 쓰라"고 경고한다. 고르는 규칙이 없으므로 여러 대일 때 어느 것이 나올지는 집합의 순서에 달려 있다.

### 31.3.5 등록소를 여러 Redis에 이중으로

등록소 하나가 Redis 한 대에 걸려 있으면 그 Redis가 죽는 동안 새 Gateway가 라우트를 배우지 못한다. 이미 붙은 링크는 그대로 돌지만 **그동안 증설을 할 수 없다.** 이 저장소는 등록소에 한해 이 의존을 줄였다. 설정 `Discovery:Redis`에 주소를 쉼표로 여러 개 적으면 전부에 쓰고 아무 데서나 읽는다. 비우면 게임 Redis 하나를 그대로 쓴다.

```csharp
    public static ServiceRegistryConnections Create(string? endpoints, IConnectionMultiplexer fallback, ILogger logger)
    {
        var addresses = (endpoints ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (addresses.Length == 0) return Shared(fallback);

        var connections = new List<IConnectionMultiplexer>(addresses.Length);
        foreach (var address in addresses)
        {
            var options = ConfigurationOptions.Parse(address);
            // 한 대가 죽어 있어도 기동은 계속돼야 한다. 그것을 견디는 것이 이중화의 전부다.
            options.AbortOnConnectFail = false;
            connections.Add(ConnectionMultiplexer.Connect(options));
        }

        logger.LogInformation("Service registry is using {Count} Redis endpoint(s): {Endpoints}", connections.Count, string.Join(", ", addresses));
        return new ServiceRegistryConnections([.. connections], ownsConnections: true);
    }
```
*`SharedDiscovery/ServiceRegistryConnections.cs:47-64`*

`AbortOnConnectFail = false`(58행)가 이중화의 전부라고 주석이 말한다. 한 대가 죽어 있어도 기동은 계속돼야 한다. 합의 없이 여러 곳에 같이 써도 되는 이유는 자료의 성질에 있다. 등록은 작고, 같은 값을 몇 번 써도 결과가 같고(멱등), TTL로 스스로 낫는다. 이 논리가 **게임 상태 키에는 통하지 않는다**는 것은 9.4.4절이 두 Redis에 각각 `SET NX`를 해서 주인이 둘이 되는 것으로 직접 보였다.

그러면 한 대가 죽었을 때 이중화는 얼마나 투명한가? [직접 실행] Redis 두 대(6396, 6397)를 등록소로 쓰고 한 대(6396)를 죽인 채 `Announce`와 `Lookup`을 되풀이했다.

```text
16:49:42 announce 5090 ms, lookup 5020 ms -> 1 registration(s)
16:49:54 announce 5003 ms, lookup 5002 ms -> 1 registration(s)
16:50:05 announce 5013 ms, lookup 5009 ms -> 1 registration(s)
16:50:16 announce 5007 ms, lookup 4999 ms -> 1 registration(s)
```
*실행 출력(임시 프로브 `Probe dual`). 결과는 늘 1이다. 다만 호출마다 약 5초가 걸렸다.*

**결과는 맞다.** 살아 있는 한 대에서 등록이 읽혔다. 그러나 **호출마다 약 5초가 걸렸다.** 죽은 엔드포인트로 가는 동기 호출이 기본 시간 초과(5초)까지 기다리기 때문이다. 이 코드는 엔드포인트를 차례로 돌며(`foreach`) 각각을 동기 호출하므로, 죽은 쪽이 앞에 있으면 살아 있는 쪽에 쓰기 전에 5초를 버린다. 심장 박동의 주기는 5초이고 `Announce` 한 번이 5초 걸리면 실제 갱신 간격은 약 10초가 된다. TTL 15초는 아직 넘지 않지만 **여유가 15초에서 5초로 줄었다.** 한 대가 죽어도 증설은 계속된다는 약속은 지켜지지만, 투명하지는 않다. 죽은 쪽을 병렬로 부르거나 건강 상태를 기억해 건너뛰는 것이 다음 걸음이다. 이 저장소는 거기까지 가지 않았다.

그런데 "죽은 것"과 "멈춘 것"은 다르다. 연결이 끊긴 엔드포인트는 위처럼 `RedisConnectionException`을 던지고 `Announce`가 그것을 `RedisException`으로 잡는다. 연결은 살아 있는데 응답이 없는 엔드포인트는 어떻게 되는가? [직접 실행] 두 엔드포인트가 모두 살아 있는 상태에서 한 대(6397)에 `CLIENT PAUSE 9000 ALL`을 걸고 `Announce`를 불렀다.

```text
first announce ok (both endpoints alive)
announce threw RedisTimeoutException after 5021 ms; is RedisException=False
```
*실행 출력(임시 프로브 `Probe dualpause`).*

`RedisTimeoutException`은 `RedisException`이 아니라 `TimeoutException`의 자식이다(25.4.2절이 같은 사실을 단일 Redis로 보였다). `Announce`의 `catch`가 이것을 놓쳐서 예외가 `ServiceHeartbeat.ExecuteAsync`를 빠져나가고, 25장이 재현한 대로 **호스트가 멈춘다.** 즉 이중화는 **죽은 Redis**에는 효과가 있지만 **멈춘 Redis**에는 효과가 없다. 두 대 중 한 대만 멈춰도 Field는 내려간다. 31.8.1의 표와 31.9.2가 이 구분을 이어 쓴다.

### 31.3.6 한 장으로 보기

아래 그림은 같은 이야기를 12초로 압축한 것이다. 파란 점이 등록, 초록 점이 조회다. 첫 화면만 봐도 읽히고, 4초에 채널 2의 Field가 죽는다.

![Field 두 대의 등록, Gateway와 Login의 조회, 채널 2 Field의 죽음과 TTL 만료, 표에서 채널 2가 빠지는 12초 애니메이션](../images/ch31-registry-flow.svg)

등록 하나의 일생을 상태도로 그리면 다음과 같다. 마지막 두 상태가 31.3.2의 "색인에는 남는다"를 표현한다.

```mermaid
stateDiagram-v2
  [*] --> 등록됨: 기동 직후 첫 Announce
  등록됨 --> 등록됨: 5초마다 Announce, TTL 15초로 되돌림
  등록됨 --> 철회됨: 정상 종료 Withdraw
  등록됨 --> 키만료: 박동이 끊기고 15초가 지남
  키만료 --> 색인만남음: 상세 키는 없고 색인에는 남음
  색인만남음 --> 정리됨: 다음 Lookup이 SetRemove
  철회됨 --> [*]
  정리됨 --> [*]
```

---

## 31.4 Gateway의 Field 라우팅: 길은 표가 알고, 표는 등록소를 따라간다

Gateway가 클라이언트의 이동 패킷을 어느 Field로 보낼지는 세 층으로 정해진다. **발견**(`FieldRouteDiscovery`)이 등록소를 읽어 **표**(`FieldRouteTable`)를 갈아 끼우고, **링크 감시**(`FieldGameConnectionManager`)가 표와 실제 TCP 링크를 맞춘다. 세 클래스가 서로의 상태를 직접 건드리지 않고 표 하나를 사이에 둔다.

### 31.4.1 발견: 3초마다 등록소를 읽는다

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.FieldDiscoveryIntervalSeconds, 1, 60));
        TryRefresh();
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(token)) TryRefresh();
        }
        catch (OperationCanceledException) { }
    }

    private void TryRefresh()
    {
        try { Refresh(); }
        catch (Exception exception) { logger.LogError(exception, "Field route discovery refresh failed."); }
    }
```
*`GatewayServer/Field/FieldRouteDiscovery.cs:30-46`*

`ExecuteAsync`는 시작하자마자 한 번 읽고, 그다음 설정한 주기(`FieldDiscoveryIntervalSeconds`, 기본 3초이고 1~60초로 잘린다. `GatewayOptions.cs:114`)마다 읽는다. `TryRefresh`가 모든 예외를 잡아 로그만 남기는 것이 이 클래스에서 가장 중요한 방어다. `BackgroundService`에서 처리하지 못한 예외는 호스트를 멈춘다(25장). 등록소 조회 한 번이 실패했다고 Gateway가 내려가면 안 된다.

```csharp
    private void Refresh()
    {
        var registrations = registry.Lookup(options.WorldId, FieldRole);
        if (registrations.Count == 0) return;

        var discovered = registrations
            .SelectMany(registration => registration.MapIds.Select(mapId => new FieldRouteOptions
            {
                MapId = mapId,
                ChannelId = registration.ChannelId,
                FieldInstanceName = registration.ServiceId,
                HttpBaseUrl = registration.HttpBaseUrl,
                TcpHost = registration.TcpHost,
                TcpPort = registration.TcpPort,
            }))
            .ToArray();

        if (!routes.Update(discovered)) return;
        logger.LogInformation("Field routes changed. Count={Count} Routes={Routes}",
            routes.Routes.Count, string.Join(", ", routes.Routes.Select(route => $"map{route.MapId}/ch{route.ChannelId}={route.FieldInstanceName}")));
    }
```
*`GatewayServer/Field/FieldRouteDiscovery.cs:48-68`*

- **50~51행** 등록이 하나도 없으면 **그냥 돌아간다.** 표를 비우지 않는다. 클래스 주석이 이유를 적었다. 등록소가 안 보이는 것과 Field가 죽은 것은 다른 사건인데, 표를 비우면 그 순간 모든 접속자가 끊긴다. Field가 정말 죽었다면 링크가 먼저 끊어져 그쪽 경로로 정리된다. 이 선택이 31.9.3에서 부작용을 낳는다.
- **53~63행** 등록 하나를 **(맵, 채널) 쌍들로 펼친다.** 등록은 맵 목록 `MapIds`를 가지므로 Field 한 대(맵 1·3·4)가 길 세 개가 된다. 채널은 등록 하나에 하나다. 주석이 말한다. 한 프로세스가 1채널과 2채널을 동시에 맡는 것은 "채널"이라는 말의 뜻에 어긋난다.
- **65~67행** 표가 실제로 바뀌었을 때만 로그를 남긴다. 3초마다 같은 로그를 쏟지 않는다.

### 31.4.2 표: 통째로 갈아 끼우고, 이중 주장은 둘 다 버린다

```csharp
    public bool Update(IReadOnlyCollection<FieldRouteOptions> discovered)
    {
        var accepted = discovered
            .Where(route => route.IsValid())
            .GroupBy(route => (route.MapId, route.ChannelId))
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());

        var current = Volatile.Read(ref _routes);
        if (accepted.Count == current.Count && accepted.All(entry =>
                current.TryGetValue(entry.Key, out var existing) && existing.SameEndpoint(entry.Value)))
            return false;

        Volatile.Write(ref _routes, accepted);
        return true;
    }
```
*`GatewayServer/Field/FieldRouteTable.cs:42-57`*

`Update`는 네 가지를 한다.

1. **형식 검사**(45행) `IsValid`가 거짓인 것은 버린다. 맵·채널이 양수이고 이름·주소가 형식에 맞아야 한다(`GatewayOptions.cs:23-24`).
2. **중복 제거**(46~47행) 같은 `(맵, 채널)`을 주장하는 등록이 **둘 이상이면 모두 버린다.** `Count() == 1`인 그룹만 남는다. 주석의 이유는 간단하다. 어느 쪽이 맞는지 알 방법이 없고, 아무 쪽이나 고르면 그 채널의 플레이어가 두 월드로 갈라진다. 31.9.4에서 이 선택이 무엇을 부르는지 실제로 본다.
3. **변경 감지**(50~53행) 개수가 같고 모든 항목의 주소가 같으면(`SameEndpoint`) 아무것도 하지 않고 `false`다. 이 반환값으로 링크 감시 루프가 "다시 붙을 필요가 없다"를 안다. 단위 테스트가 이 계약을 고정한다(`FieldRouteTableTests`의 `같은_목록을_다시_넣으면_바뀐_것이_없다고_답한다`).
4. **통째 교체**(55행) 사전 하나를 새로 만들어 `Volatile.Write`로 참조를 바꾼다. 읽는 쪽(링크 관리자, 입장 처리, 로그인 스레드)이 여러 스레드라서 부분 수정은 잠금이 필요하다. 통째로 바꾸면 읽는 쪽은 늘 **일관된 한 벌**을 본다. 읽는 쪽은 `Volatile.Read`로 참조를 한 번 읽고 그 사전만 쓴다(`TryGet`, `Routes`, `ChannelsOf`).

`SameEndpoint`는 HTTP 주소, TCP 주소, **그리고 `FieldInstanceName`**까지 본다(`GatewayOptions.cs:27-29`). 같은 자리에 다른 프로세스가 올라오면(주소가 같아도 `ServiceId`가 다르면) 링크를 새로 맺어야 하기 때문이다.

이중 주장을 단위 테스트가 어떻게 고정하는지 같이 본다.

```csharp
    [Fact]
    public void 같은_맵과_채널을_둘이_주장하면_둘_다_버린다()
    {
        var table = new FieldRouteTable();

        table.Update([Route(1, 1), Route(1, 1, port: 99), Route(2, 1)]);

        // 어느 쪽이 맞는지 알 방법이 없다. 아무 쪽이나 고르면 그 채널의 플레이어가 두 월드로 갈라진다.
        Assert.False(table.TryGet(1, 1, out _));
        Assert.True(table.TryGet(2, 1, out _));
    }
```
*`tests/UnitTests/FieldRouteTableTests.cs:37-47`*

`Route(1, 1, port: 99)`는 같은 `(1, 1)`을 다른 주소로 주장하는 가짜 등록이다. 둘 다 사라지고 `(2, 1)`은 남는다. 이 시험이 막는 실제 버그는 "중복 주장을 만났을 때 마지막 것이 이긴다" 같은 조용한 선택이다.

흐름 전체를 한 장으로 그리면 다음과 같다.

```mermaid
flowchart TD
  A["3초마다 Lookup(월드, field)"] --> B{"등록이<br/>하나라도 있나"}
  B -->|"없음 (또는 조회 실패)"| K["표를 그대로 둔다"]
  B -->|"있음"| C["등록마다 (맵, 채널) 쌍으로 펼친다"]
  C --> D["형식 검사 IsValid"]
  D --> E{"같은 (맵, 채널)을<br/>둘 이상이 주장?"}
  E -->|"예"| F["그 키는 둘 다 버린다"]
  E -->|"아니오"| G["그 키는 받는다"]
  F --> H{"현재 표와<br/>같은가"}
  G --> H
  H -->|"같음"| K
  H -->|"다름"| I["표를 통째로 교체"]
  I --> J["링크 감시가 1초 안에<br/>거두고 띄운다"]
```

### 31.4.3 링크 감시: 표에서 사라지면 링크를 거두고, 링크가 거두어지면 사람이 끊긴다

표를 바꾸는 것만으로 Gateway와 Field가 이어지지는 않는다. `(맵, 채널)`마다 실제 TCP 링크가 있어야 하고, 그것을 맞추는 쪽이 `FieldGameConnectionManager`다.

```csharp
                var wanted = _routes.Routes.ToDictionary(route => (route.MapId, route.ChannelId));

                foreach (var (key, worker) in running.ToArray())
                {
                    if (wanted.TryGetValue(key, out var route) && route.SameEndpoint(worker.Route)) continue;
                    _logger.LogInformation("Field link retired. Map={MapId} Channel={ChannelId} Field={FieldInstanceName}",
                        key.MapId, key.ChannelId, worker.Route.FieldInstanceName);
                    await worker.StopAsync();
                    running.Remove(key);
                }

                foreach (var (key, route) in wanted.Where(entry => !running.ContainsKey(entry.Key)))
                {
                    _logger.LogInformation("Field link starting. Map={MapId} Channel={ChannelId} Field={FieldInstanceName}",
                        key.MapId, key.ChannelId, route.FieldInstanceName);
                    var worker = new LinkWorker(route, token);
                    worker.Start(RunLinkAsync);
                    running[key] = worker;
                }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:83-101`*

1초마다 표를 읽어 원하는 상태(`wanted`)와 돌고 있는 작업(`running`)을 비교한다. 돌고 있는데 원하는 목록에 없거나 주소가 달라졌으면 **거두고**(85~92행), 원하는데 돌고 있지 않으면 **띄운다**(94~101행). 예전에는 기동 때 설정에 적힌 만큼 작업을 만들고 끝이었다. 지금은 등록소가 바뀌면 그에 맞춰 작업이 생기고 사라지므로 Field를 붙이거나 떼는 데 Gateway 재시작이 필요 없다. 링크 한 개의 생애를 보는 `RunLinkAsync`에서는 끝부분 세 줄이 중요하다.

```csharp
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception exception) { _logger.LogWarning(exception, "Field game link disconnected. Map={MapId} Channel={ChannelId}", route.MapId, route.ChannelId); }
            finally { _links.TryRemove((route.MapId, route.ChannelId), out _); _admissions.CloseChannel(route.MapId, route.ChannelId); }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:159-161`*

`finally`가 **링크가 어떻게 끝났든**(Field가 닫았든, 핑이 시간 초과든, 거두어져 취소됐든) `_links`에서 이 링크를 빼고 `CloseChannel(맵, 채널)`을 부른다. 그 함수는 이렇다.

```csharp
    /// <summary>이 채널의 Field 링크가 끊겼다. 그 채널에 서 있던 사람만 정리한다.</summary>
    public void CloseChannel(int mapId, int channelId)
    {
        foreach (var entry in _active.Where(entry => entry.Value.User.MapId == mapId && entry.Value.User.ChannelId == channelId).ToArray())
        {
            _active.TryRemove(entry.Key, out _);
            _tokens.Release(entry.Value.User.AccountId, entry.Value.User.AccountOwnerToken);
            _connections.Close(entry.Key);
        }
        // 채널이 통째로 사라졌으면 돌아올 자리도 없다. 붙잡아 둔 입장을 놓아 준다.
        foreach (var entry in _detached.Where(entry => entry.Value.Command.User.MapId == mapId && entry.Value.Command.User.ChannelId == channelId).ToArray())
            if (_detached.TryRemove(entry.Key, out var detached)) ReleaseDetached(detached.Command);
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:166-178`*

주석이 말하듯 **그 채널에 서 있던 사람만** 정리한다. `_active`에서 빼고, 계정 lease를 반납하고, 클라이언트 연결을 닫는다(169~173행). 끊긴 채 돌아오기를 기다리던 입장(`_detached`)도 "채널이 통째로 사라졌으면 돌아올 자리도 없다"며 놓아 준다(175~177행). 여기서 이 절의 가장 중요한 사실이 나온다.

> **라우트가 표에서 사라지는 것은 그 채널의 접속자가 전원 끊기는 것이다.** 표에서 빠지는 이유가 Field의 정상 종료든, TTL 만료든, 실수로 같은 채널을 둘이 주장해서든 마찬가지다. 표는 "어디로 보낼까"의 목록이면서 동시에 "누가 살아 있어도 되는가"의 목록이다.

반대 방향 문도 있다. 링크를 맺을 때 Gateway는 Field가 보낸 인사(`FieldHello`)의 월드·채널·맡은 맵이 표의 줄과 같은지 확인한다.

```csharp
    private async Task<bool> ReceiveHelloAsync(Link link, FieldRouteOptions route, CancellationToken token)
    {
        if (!await link.Receive.ReadFrameAsync(link.Stream, token)) return false;
        var hello = PacketHeader.ReadId(link.Receive.Frame.Span) != (ushort)InternalFieldPacketId.FieldHello
            ? null : MemoryPackSerializer.Deserialize<FieldHello>(link.Receive.Frame.Span);
        // 채널까지 확인한다. 설정이 어긋나 다른 채널의 Field 에 붙으면 그 사실이 드러나지 않은 채
        // 입장만 계속 거절되므로, 붙는 순간에 막는다.
        return hello is { Result: 0 } && hello.WorldId == _options.WorldId && hello.ChannelId == route.ChannelId
            && hello.ServedMapIds.Contains(route.MapId);
    }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:166-175`*

주석의 이유가 좋다. 설정이 어긋나 다른 채널의 Field에 붙으면 그 사실이 드러나지 않은 채 입장만 계속 거절되므로 **붙는 순간에** 막는다. 이 검사는 31.9.3의 "낡은 라우트"를 일부 막는다. 표가 낡아 같은 주소에 다른 채널의 Field가 올라와 있어도 링크는 맺어지지 않는다.

Gateway의 readiness는 이 링크 상태를 본다.

```csharp
    /// <summary>
    /// 발견한 Field 에 전부 붙어 있는가. readiness가 읽는다.
    ///
    /// 아직 하나도 발견하지 못했으면 준비되지 않은 것으로 본다 — 그 상태의 Gateway 는
    /// 접속을 받아도 아무도 월드에 들여보낼 수 없기 때문이다.
    /// </summary>
    public bool AllLinksConnected
    {
        get
        {
            var routes = _routes.Routes;
            return routes.Count > 0 && routes.All(route => _links.ContainsKey((route.MapId, route.ChannelId)));
        }
    }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:35-48`*

**발견한 라우트에 전부 붙어 있어야** 준비 완료이고, 하나도 발견하지 못했으면 준비되지 않은 것이다(`routes.Count > 0`). 그 상태의 Gateway는 접속을 받아도 아무도 월드에 들여보낼 수 없기 때문이다. 같은 클래스의 130~133행은 링크 상태를 `(맵, 채널)` 태그가 붙은 게이지로 내보낸다. 링크가 끊긴 채널은 그 채널의 모든 플레이어가 멈춘 것이므로 0이 그대로 장애 신호다. 이 계기를 어디서 어떻게 보는지는 32장의 몫이다.

### 31.4.4 표를 쓰는 곳

표를 읽는 자리는 많다. 이동 패킷을 보내는 길만 한 번 본다.

```csharp
    public async Task<bool> ForwardMoveAsync(string sessionId, string admissionId, MoveInput input, CancellationToken token)
    {
        if (!_admissions.TryGetRoute(sessionId, admissionId, out var route) || !_links.TryGetValue((route.User.MapId, route.User.ChannelId), out var link)) return false;
        return await link.SendAsync(new ForwardMoveInput { SessionId = sessionId, AdmissionId = admissionId, RouteEpoch = route.RouteEpoch, Input = input }, InternalFieldPacketId.ForwardMoveInput, token);
    }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:50-54`*

열쇠가 `(route.User.MapId, route.User.ChannelId)`다. **그 사람이 지금 서 있는 맵과 채널**이다. 사람마다 자기 채널이 정해져 있으므로 라우팅에는 "부하가 적은 Field를 고른다" 같은 정책이 들어갈 자리가 없다. 채널이 곧 주소다. 그리고 보내는 메시지에는 `RouteEpoch`가 실려 간다.

### 31.4.5 route epoch: 표의 세대가 아니다

이름 때문에 가장 헷갈리는 값이다. **route epoch는 라우트 표의 버전이 아니다.** 표가 갈려도 이 값은 변하지 않는다. 값이 올라가는 때는 입장 하나가 새로 시작될 때와 입장이 맵·채널을 옮길 때다. 27.3.10절이 자세히 읽었으므로 여기서는 라우팅과 만나는 지점만 본다.

```csharp
        user = user with { ChannelId = channelId };
        var command = new FieldAdmissionCommand(sessionId, Guid.NewGuid().ToString("N"), user, FieldAdmissionKind.Join,
            Interlocked.Increment(ref _routeEpoch), Guid.NewGuid().ToString("N"));
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:192-194`*

`Begin`이 입장 명령을 만들 때 `Interlocked.Increment(ref _routeEpoch)`를 부른다. 이 카운터는 **Gateway 프로세스 안의 변수**다(0에서 시작). 입장 요청에 실려 Field로 가고, Field는 그 값을 입장 항목에 붙여 두었다가 이 입장을 위한 모든 메시지를 **같음으로만** 비교한다. Gateway 쪽에서는 Field가 보낸 시야 패킷의 `RouteEpoch`가 지금 `_active`에 있는 입장의 값과 다르면 버린다.

```csharp
            if (!_admissions.TryGetDeliveryRoute(forwarded.SessionId, forwarded.AdmissionId, out var route)
                || route.RouteEpoch != forwarded.RouteEpoch || !_connections.IsConnected(forwarded.SessionId))
            {
                _metrics.ForwardDropped();
                continue;
            }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:226-231`*

Field 쪽에서는 거꾸로, Gateway가 보낸 이동 입력의 `routeEpoch`가 그 입장의 값과 다르면 일감 안에서 버린다.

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

그래서 채널 변경(18.3절)이 성공하면 이 입장의 epoch가 하나 올라가고, **옛 채널의 Field가 늦게 보낸 패킷**은 `AdmissionId`는 같아도 epoch가 달라 버려진다. 라우트 표는 "어디로"를 말하고 route epoch는 "그 길이 이 입장의 현재 길인가"를 말한다. 용어집의 "오래된 라우트가 새 라우트를 덮지 못하게" 한다는 표현은 덮는 쪽을 막는 장치처럼 읽히지만 코드는 **어긋난 패킷을 버리는 같음 비교**일 뿐이다(27장 문서 불일치 목록과 같은 지적이다).

한 가지 주의가 있다. 카운터가 Gateway 프로세스마다 0에서 시작하므로 값은 **프로세스 사이에서 유일하지 않다.** 의미가 있는 것은 `(AdmissionId, RouteEpoch)` 쌍이다. 11장의 Gateway 인계는 입장 기록에 `RouteEpoch`를 실어 새 Gateway가 그 값을 그대로 잇는다(`FieldAdmissionProcessor.cs:268`). 새 Gateway의 카운터와 우연히 같아도 입장마다 `AdmissionId`가 있어 충돌하지 않는다.

### 31.4.6 표가 바뀌는 이유와 그 결과

| 사건 | 등록소 | 표 | 링크 | 접속자 |
| --- | --- | --- | --- | --- |
| 새 Field가 뜬다 | 등록 추가 | 줄 추가 | 새 링크 | 영향 없음. 새 채널이 채널 목록에 나타난다(31.5) |
| Field가 정상 종료한다 | 등록 철회 | 줄 삭제 | 링크 거둠 | 그 채널 접속자는 먼저 drain에서 정리된다(18.4.6, 25.3.5) |
| Field가 죽는다 | 15초 TTL 뒤 사라짐 | 그때 줄 삭제 | 그 전에 소켓이 닫히면 이미 끊김 | 링크가 닫힌 순간 그 채널 접속자 연결 종료(31.9.1) |
| 같은 `(맵, 채널)`을 둘이 주장 | 등록 둘 | **둘 다 삭제** | 거둠 | 멀쩡한 쪽의 접속자도 종료(31.9.4) |
| 같은 자리에 다른 주소·다른 `ServiceId` | 등록 교체 | 줄 교체 | 끊고 다시 맺음 | 그 채널 접속자 종료 |
| 등록이 0개이거나 조회가 실패 | 없음/장애 | **그대로 둔다** | 그대로 | 그대로(31.9.2, 31.9.3) |

---

## 31.5 로그인 시 채널 배정과 정원

채널이 둘 이상 생기면 "이 사람은 어느 채널로 들어가는가"를 누군가 정해야 한다. 이 저장소에서 그 일은 LoginServer의 `EnterAsync` 한 곳에서 이루어지고, 정원은 같은 함수의 몇 줄 아래에서 확인된다. 먼저 답부터 적는다. **채널을 고르는 쪽은 사람이거나, 사람이 고르지 않았을 때는 "열려 있는 첫 채널"이다.** 점유율은 채널 배정에 쓰이지 않는다. 그 사실을 코드로 확인한 뒤 결과를 본다.

### 31.5.1 월드 목록: 열린 채널을 등록소에서 읽는다

클라이언트가 월드 선택 화면에서 보는 채널 목록은 설정이 아니라 **지금 떠 있는 Field**가 정한다.

```csharp
public sealed class WorldChannelProvider(ServiceRegistry registry) : IWorldChannelProvider
{
    public IReadOnlyList<int> ChannelsOf(int worldId)
        => [.. registry.Lookup(worldId, "field").Select(field => field.ChannelId).Where(channel => channel > 0).Distinct().Order()];
}
```
*`LoginServer/Infrastructure/Discovery/WorldChannelProvider.cs:14-18`*

`registry.Lookup(월드, "field")` 결과에서 채널 번호만 뽑아 중복을 없애고 정렬한다. 클래스 주석은 이 조회를 **캐시하지 않는다**고 쓴다. 월드 목록과 입장은 자주 오는 요청이 아니고, 캐시를 두면 "Field를 띄웠는데 목록에 안 나온다"가 캐시 수명만큼 이어져 무중단 증설의 요점을 잃기 때문이다. 대가는 31.9.2에서 본다. 조회가 느려지면 로그인 요청이 같이 느려진다.

월드 목록 응답이 담는 채널 정보는 번호뿐이다.

```csharp
public class WorldInfo
{
    public String Name { get; set; }
    public Int32 Id { get; set; }

    /// <summary>고를 수 있는 채널 번호. 비어 있으면 그 월드의 Field 가 하나도 떠 있지 않다는 뜻이다.</summary>
    public List<Int32> Channels { get; set; } = new();
}
```
*`LoginServer/Api/Dto/WorldListDto.cs:20-27`*

`WorldInfo`에는 이름, 번호, **채널 번호 목록**이 있고, 채널별 인원이나 혼잡도는 없다. 등록소에는 점유율이 있지만(31.3.1) 클라이언트로 나가는 응답에는 실리지 않는다.

### 31.5.2 `EnterAsync`: 채널을 정하는 세 갈래

입장 요청이 오면 점검·월드·캐릭터 확인을 거친 뒤 채널을 정한다.

```csharp
        // 채널은 지금 떠 있는 Field 가 정한다. 열려 있지 않은 채널을 통과시키면
        // Gateway 가 라우트를 못 찾아 입장이 조용히 실패한다 — 여기서 먼저 막는다.
        var open = _channels.ChannelsOf(worldId);
        if (open.Count == 0)
        {
            _logger.LogError("[EnterField] no field is serving world {WorldId}", worldId);
            return new EnterFieldResult { Result = ErrorCode.InvalidWorld };
        }
        var chosen = channelId > 0 ? channelId
            : open.Contains(charInfo.ChannelNum) ? charInfo.ChannelNum
            : open[0];
        if (!open.Contains(chosen)) return new EnterFieldResult { Result = ErrorCode.InvalidChannel };
```
*`LoginServer/Application/Services/EnterFieldService.cs:73-84`*

- **75행** 등록소에서 열린 채널 집합 `open`을 읽는다.
- **76~80행** 하나도 없으면 `InvalidWorld`다. 그 월드를 맡은 Field가 등록소에 없다는 뜻이다.
- **81~83행** 채널을 정하는 세 갈래다. 요청의 `channelId`가 양수면 **그 값**, 아니면 캐릭터에 저장된 `ChannelNum`이 열려 있으면 **그 값**, 둘 다 아니면 **열린 첫 채널**(`open[0]`, 번호순으로 정렬돼 있어 가장 작은 번호)이다.
- **84행** 정해진 채널이 열려 있지 않으면 `InvalidChannel`(34)이다. 주석의 이유가 이 장의 주제와 맞닿는다. 열려 있지 않은 채널을 통과시키면 Gateway가 라우트를 못 찾아 **입장이 조용히 실패한다.** 사용자가 보는 증상은 "입장이 안 된다"인데 원인은 라우트 표에 있다. 그래서 가장 앞 단계인 여기서 이름 있는 오류로 막는다. `tests/EndToEndChecks/Program.cs:412-415`가 "열려 있지 않은 채널은 입장 자체가 거절돼야 한다"를 종단으로 확인한다.

이 갈래의 입력인 `ChannelNum`은 뒤에서 문제가 된다. 31.5.4에서 이어 본다.

### 31.5.3 정원: 월드에 값 하나

채널을 정한 뒤 정원을 확인한다. 11장이 이 부분을 자세히 읽었다.

```csharp
        // 정원을 넘겼으면 여기서 줄을 선다. 티켓을 발급하기 <b>전</b>이라야 한다 —
        // 발급하고 나서 막으면 Redis 에 쓰이지 않을 티켓이 남고, 그 계정은 다음 시도에서 중복 로그인으로 걸린다.
        var admission = await _redis.TryAdmitAsync(worldId, accountId, _access.WorldCapacity);
        if (!admission.Admitted)
        {
            return new EnterFieldResult { Result = ErrorCode.LoginQueued, QueuePosition = admission.Position };
        }
```
*`LoginServer/Application/Services/EnterFieldService.cs:86-92`*

`TryAdmitAsync`는 Lua 한 번으로 "접속 집합 정리, 정원 확인, 줄 세우기"를 끝내고(11.5.2), 정원을 넘으면 티켓을 **발급하기 전에** 순번만 돌려준다. 이 정원은 월드 하나에 값 하나(`ClientAccess:WorldCapacity`)이고, 0이면 대기열이 꺼진 것이다. 기본값은 0이다. Field의 `MaxCharacters`와는 **별개의 값**이라는 점이 중요하다. 전자는 "지금 월드가 얼마를 받을 것인가"라는 운영 판단이고 후자는 "Field 한 대가 버티는 한계"다. 둘 사이에는 이어 주는 코드가 없다. 예를 들어 `WorldCapacity`를 1,000으로 두고 Field가 채널 둘(합쳐 400)뿐이면 줄이 아니라 **Field의 `Full`**이 먼저 사용자를 막는다. `WorldCapacity ≤ Σ MaxCharacters`는 운영자가 지켜야 하는 약속이고 코드는 확인하지 않는다(31.10 ②).

### 31.5.4 Field의 마지막 문, 그리고 점유율 없는 배정

티켓이 발급되고 클라이언트가 Gateway에 붙으면 Gateway가 (맵, 채널)의 Field로 `join`을 보내고, Field가 마지막 문을 지킨다.

```csharp
            if (request.WorldId != _options.WorldId || request.ChannelId != _options.ChannelId || !Serves(request.MapId))
                return CreateResponse(FieldAdmissionResult.WorldOrChannelMismatch, request);
            if (_byAccount.ContainsKey(request.AccountId) || _byCharacter.ContainsKey(request.CharacterId))
                return CreateResponse(FieldAdmissionResult.AlreadyAdmitted, request);
            if (_entries.Count >= _options.MaxCharacters)
                return CreateResponse(FieldAdmissionResult.Full, request);
```
*`FieldServer/AdmissionRegistry.cs:62-67`*

월드·채널·맵이 이 Field의 것이 아니면 `WorldOrChannelMismatch`, 이미 입장한 계정·캐릭터면 `AlreadyAdmitted`, 정원(`_options.MaxCharacters`, 로컬 기본 200)이 차 있으면 `Full`이다. 10.4.3절이 본 것처럼 이 검사는 writer lease를 먼저 얻은 **뒤**에 있어서, 거절되면 방금 얻은 lease를 곧바로 반납한다. 채널이 가득 찼을 때 입장 시도마다 lease 획득과 반납의 DB 왕복이 헛돈다는 뜻이다. 사용자는 캐릭터 선택 화면으로 돌아간다.

여기까지의 흐름을 한 장으로 그리면 아래와 같다. 왼쪽이 정상 경로이고 오른쪽이 거절되는 곳이다.

![EnterField 한 번이 채널을 정하고 자리를 얻기까지: Login의 점검·월드·채널 결정·정원, Gateway의 티켓 소비와 라우트 조회, Field의 마지막 확인](../images/ch31-channel-assign.svg)

같은 이야기를 참여자 순서로 그리면 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant L as LoginServer
  participant R as Redis
  participant G as Gateway
  participant F as Field (맵, 채널)
  C->>L: WorldList
  L->>R: 등록소 조회 (field)
  R-->>L: 등록들
  L-->>C: 월드와 채널 번호 목록
  C->>L: EnterField(월드, 채널 또는 0)
  L->>R: 등록소 조회 (열린 채널)
  Note over L: 요청값, 저장된 ChannelNum, 첫 채널 순으로 정함
  L->>R: TryAdmit (정원, 대기열)
  L->>R: 티켓 발급 (채널 포함)
  L-->>C: 티켓, ChannelId, Gateway 주소
  C->>G: LoginRequest(티켓)
  G->>G: FieldRouteTable.TryGet(맵, 채널)
  G->>F: join(채널)
  F-->>G: 입장 결과 (Full 가능)
```

**점유율을 보고 채널을 고르는 칸은 이 그림에도 코드에도 없다.** 등록소에는 점유율이 있고 Login은 등록소를 읽는데도(31.3.1, 31.5.1) 채널 결정은 그 숫자를 쓰지 않는다. 이어서 이 설계가 만드는 몇 가지 결과를 코드와 실행으로 확인한다.

**(1) `ChannelNum`은 사실상 늘 1이다.** 갈래 둘째 칸의 `charInfo.ChannelNum`은 `Character.ChannelNum`에서 온다. 스키마의 기본값이 1이다(`database/migrations/sqlite/game/0001_baseline.sql:12`의 `ChannelNum INTEGER NOT NULL DEFAULT 1`). 저장소 전체를 `ChannelNum`으로 검색하면 읽는 곳(`DBWorkerServer/CharacterRepository.cs:148`, `EnterFieldService.cs:82`)과 DTO, 스키마만 나오고 **쓰는 곳은 없다.** 채널 변경이 성공해도 DB에 기록하지 않는다. 그래서 `EnterFieldService`의 `channelId` 주석("0이면 서버가 고른다. 마지막에 있던 채널이 아직 열려 있으면 그곳")은 지금 코드가 하는 일과 다르다. 실제로는 "생성할 때의 기본값 1이 열려 있으면 1, 아니면 첫 채널"이다. 클라이언트가 0을 보내는(채널을 고르지 않는) 경로는 전부 채널 1로 간다. 이것은 코드 검색에서 도출한 것이고 실제로 채널 변경 뒤 재입장을 해 보지는 않았다.

**(2) 쏠림을 막는 장치는 Field의 `Full`뿐이다.** 모든 신규 캐릭터가 채널 1로 가면 채널 1이 가득 차고 채널 2는 비어 있는 상태가 생긴다. 이때 증설 판단은 어떻게 보는가? [직접 실행] 채널 1을 200/200, 채널 2를 0/200으로 넣고 `ScalingAdvisor`를 네 번 불렀다(31.11 실습 3).

```text
sample 1: None | 200/400 (50%) is within the watermarks
sample 2: None | 200/400 (50%) is within the watermarks
sample 3: None | 200/400 (50%) is within the watermarks
sample 4: None | 200/400 (50%) is within the watermarks
```
*실행 출력(임시 프로브 `Probe skew`).*

판단기는 맵의 모든 채널을 **합쳐** 점유율을 계산한다(31.6.3). 채널 하나가 꽉 차서 입장이 `Full`로 거절되고 있는데도 합산은 50%이므로 증설도, 알림도 나오지 않는다. 채널 3을 띄워도 입장 로직이 그리로 보내 주지 않으므로 도움이 되지 않는다. 이 둘이 함께 있어야 "채널 쏠림"이 사고가 된다.

**(3) 월드 하나에 Gateway 주소도 하나다.** 티켓 발급 응답의 Gateway 주소는 등록소가 아니라 마스터 자료의 월드 표(`worldInfo.GateWayIp`)에서 온다(31.7.1). 31.2.4에서 Gateway와 Login은 등록하지 않는다고 했다. 같은 월드에 Gateway를 여러 대 두려면 클라이언트 앞에 L4 부하 분산기(같은 주소로 받아 나눠 주는 장비)가 있어야 한다. 로컬에서 Gateway a와 b를 두는 이유는 11장의 인계 시험이지 부하 분산이 아니다.

상용의 방식은 이렇다. 입장 요청에서 채널을 서버가 고르게 하고(가장 한산한 채널, 단 5초 전의 점유율이므로 한꺼번에 몰리는 쏠림을 줄이려면 무작위 요소나 예약 카운터가 필요하다), 채널 목록에는 "원활/혼잡/가득" 같은 상태를 실어 사용자가 고르게 하며, 친구·파티를 따라 같은 채널로 들어가게 한다. 이 저장소의 등록소 구조는 첫 단계를 넣을 수 있게 되어 있다. `Lookup`이 이미 `Characters`와 `MaxCharacters`를 주기 때문이다. 하지만 그 값은 5초 늦고, 같은 순간 들어오는 사람들이 모두 같은 "가장 한산한 채널"을 고르는 쏠림을 새로 만든다. 그 설계는 이 장의 범위 밖이다.

### 31.5.5 인스턴스 맵과 채널 변경은 같은 길을 쓴다

보통 맵에서는 채널이 따라간다. 인스턴스 맵만 서버가 정한다. Gateway의 `ResolveChannel`이 그 분기다.

```csharp
    private int ResolveChannel(int mapId, ConnectedUser user)
    {
        if (!SharedWorld.MapCatalog.IsInstanced(mapId)) return user.ChannelId;
        var partyId = _parties.Find(_options.WorldId, user.CharacterId)?.PartyId ?? string.Empty;
        return _instances.Acquire(_options.WorldId, mapId, InstanceStore.OwnerOf(partyId, user.CharacterId), user.CharacterId, _routes.ChannelsOf(mapId));
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:534-539`*

보통 맵이면 `user.ChannelId`를 그대로 돌려준다. 인스턴스 맵이면 파티를 확인해 `InstanceStore.Acquire`로 Redis에서 자리를 얻는다(9.3.7절). 자리가 없으면 0을 돌려주고, `Begin`(31.4.5에서 본 함수)은 그 경우 **입장을 시작조차 하지 않고** `Full`로 거절한다. 시작해 봐야 Field가 채널 불일치로 거절하기 때문이다(`FieldAdmissionProcessor.cs:183-191`의 주석).

사람이 게임 중에 채널을 바꾸는 요청은 18장의 3단계 전이를 그대로 탄다. 갈림길은 도착 채널을 누가 정했는가다.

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

사람이 고른 채널(`TargetChannelId > 0`)이면 그 번호를 그대로 쓰고, 없으면 `ResolveChannel`이 맵 종류로 정한다. 라우트 표에 도착지가 없으면 사람이 고른 경우에만 `ChannelNotFound`로 알린다. 포털은 알릴 상대가 없어 조용히 접는다. 이 조용히 접는 경로에서 목적지 Field가 없는 포털 때문에 캐릭터가 얼어붙는 약점을 18.5.9절이 재현했다. 종단 검사 `VerifyInGameChannelChangeAsync`(`tests/EndToEndChecks/Program.cs:218-246`)가 "없는 채널은 거절되고 그 자리에 남는다, 있는 채널은 `MapChanged`로 도착한다"를 확인한다(31.11 실습 7).

---

## 31.6 증설·축소 판단: 판단은 코드가, 실행은 오케스트레이터가

서비스 등록소가 **길**을 열었다. Gateway를 재시작하지 않고 Field를 붙였다 뗄 수 있다. 남은 질문은 "언제 몇 대를 붙일 것인가"였고, 그 자리를 지켜 온 것이 사람이었다. 이 절은 그 자리를 대신하는 `ScalingAdvisor`와, 그 판단을 실행으로 옮기는 쪽의 경계를 본다.

### 31.6.1 왜 판단과 실행을 나누는가

판단하는 코드가 프로세스를 직접 띄우고 내리게 만들 수도 있었다. 이 저장소는 일부러 그러지 않았다. `ScalingWatcher`의 클래스 주석이 이유를 적는다.

- **판단은 월드마다 하나여야 한다.** Gateway마다 돌리면 같은 판단이 여러 번 나오고, Field에서 돌리면 자기 자신을 내리라는 판단을 하게 된다. Login은 월드에 속하지 않는 프로세스이고 이미 등록소를 읽고 있어 이 판단을 둘 자리로 알맞다고 본다. (이 가정의 약점은 31.9.6에서 본다.)
- **프로세스를 띄우고 내리는 것은 오케스트레이터의 일이다.** "몇 대가 필요한가"는 서버가 알고 "그 프로세스를 어디에 어떻게 띄우는가"는 배포 환경이 안다. 이 저장소에는 오케스트레이터가 없다([production-gap](../../docs/production-gap.md) 4.1절). 그래서 판단을 남기고 운영 API(`/ops/scaling`)로 내보내며, `tools/ops/Invoke-AutoScale.ps1`이 로컬 배치에서만 그것을 읽어 실제로 움직인다.

둘을 나눈 덕에 실행 쪽이 로컬 스크립트든 쿠버네티스든 판단은 그대로 쓴다. 자동 실행을 켜기 전에 "이 판단이 맞는가"를 사람이 먼저 볼 수도 있다. 스크립트가 **기본은 미리보기이고 `-Apply`를 줘야 움직이는** 이유다. 자동 판단을 처음 켤 때 며칠 지켜보는 것이 정상적인 순서라고 런북이 말한다([운영 런북](../../docs/operations-runbook.md) 5.6절).

### 31.6.2 정책: 숫자 다섯 개

판단의 기준은 설정(`appsettings.json`의 `Scaling` 섹션)이다. 출시 첫 주와 반년 뒤의 기준은 다르고, 그때마다 재배포할 일이 아니기 때문이다.

```csharp
public sealed class ScalingPolicy
{
    public const string SectionName = "Scaling";

    /// <summary>이 점유율 이상이면 늘릴 후보다.</summary>
    public double HighWatermark { get; set; } = 0.8;

    /// <summary>이 점유율 이하이면 줄일 후보다.</summary>
    public double LowWatermark { get; set; } = 0.25;

    /// <summary>연속으로 이만큼 같은 판단이 나와야 실제로 움직인다. 순간적인 몰림에 반응하지 않기 위한 것이다.</summary>
    public int SamplesToAct { get; set; } = 3;

    /// <summary>한 번 움직인 뒤 다음 판단까지 쉬는 시간(초).</summary>
    public int CooldownSeconds { get; set; } = 300;

    /// <summary>판단을 다시 하는 주기(초).</summary>
    public int IntervalSeconds { get; set; } = 15;

    public TimeSpan Cooldown => TimeSpan.FromSeconds(Math.Max(1, CooldownSeconds));

    public void Validate()
    {
        if (HighWatermark is <= 0 or > 1 || LowWatermark is < 0 or >= 1 || LowWatermark >= HighWatermark
            || SamplesToAct is < 1 or > 100 || CooldownSeconds is < 1 or > 3600 || IntervalSeconds is < 1 or > 600)
            throw new InvalidOperationException("Scaling policy is invalid.");
    }
```
*`SharedDiscovery/ScalingAdvisor.cs:106-132`*

| 값 | 기본 | 뜻 |
| --- | --- | --- |
| `HighWatermark` | 0.8 | 이 점유율 **이상**이면 늘릴 후보 |
| `LowWatermark` | 0.25 | 이 점유율 **이하**이면 줄일 후보 |
| `SamplesToAct` | 3 | 같은 판단이 이만큼 **연속**으로 나와야 실제로 움직인다 |
| `CooldownSeconds` | 300 | 한 번 움직인 뒤 쉬는 시간 |
| `IntervalSeconds` | 15 | 판단을 다시 하는 주기 |

`Validate`가 이 값을 가둔다(127~131행). `LowWatermark >= HighWatermark`이면 던지고, 표본 수·쿨다운·주기에도 범위가 있다. 설정 오타가 서버 기동 때 드러나게 하는 것이 목적이다. 위 값들이 왜 이 모양인지는 아래 코드를 읽으면 보인다.

### 31.6.3 `Evaluate`: 세 번 확인하고, 방금 움직였으면 쉬고, 빈 채널만 내린다

판단 하나는 맵 하나의 채널 목록(각 채널의 현재 인원과 정원)을 받아 결정 하나를 돌려준다. 앞부분은 합산과 쿨다운이다.

```csharp
    public ScalingDecision Evaluate(int mapId, IReadOnlyList<ChannelLoad> channels)
    {
        if (channels.Count == 0) return ScalingDecision.Idle(mapId, "no channel is serving this map");

        var capacity = channels.Sum(channel => channel.Capacity);
        if (capacity <= 0) return ScalingDecision.Idle(mapId, "channels reported no capacity");
        var characters = channels.Sum(channel => channel.Characters);
        var occupancy = (double)characters / capacity;

        var now = time.GetUtcNow();
        if (_actedAt.TryGetValue(mapId, out var actedAt) && now - actedAt < policy.Cooldown)
            return ScalingDecision.Idle(mapId, $"cooling down after the last change ({occupancy:P0} full)");

        _highSamples[mapId] = occupancy >= policy.HighWatermark ? _highSamples.GetValueOrDefault(mapId) + 1 : 0;
        _lowSamples[mapId] = occupancy <= policy.LowWatermark ? _lowSamples.GetValueOrDefault(mapId) + 1 : 0;

        if (_highSamples[mapId] >= policy.SamplesToAct)
        {
            Acted(mapId, now);
            var next = channels.Max(channel => channel.ChannelId) + 1;
            return new ScalingDecision(ScalingAction.ScaleOut, mapId, next, string.Empty,
                $"{characters}/{capacity} ({occupancy:P0}) stayed at or above {policy.HighWatermark:P0} for {policy.SamplesToAct} samples");
        }
```
*`SharedDiscovery/ScalingAdvisor.cs:52-74`*

- **54~58행** 채널이 없거나 정원이 0이면 판단하지 않는다(`Idle`). 이유 문장이 함께 온다. 주석이 말한다. 이유 없는 자동 판단은 아무도 믿지 않는다.
- **56~59행** **모든 채널의 인원과 정원을 합쳐** 점유율을 만든다. 채널 하나의 점유율이 아니다. 31.5.4가 이 합산의 대가를 보였다.
- **62~63행** 직전에 움직인 맵이 쿨다운 안이면 곧바로 돌려보낸다. 이때는 점유율을 **세지도 않는다**(65~66행의 표본 계산이 그 아래에 있다).
- **65~66행** 점유율이 고수위 이상이면 높은 표본을 하나 올리고 아니면 **0으로 되돌린다.** 낮은 표본도 같다. "연속"이라는 말이 이 `: 0`에 있다.
- **68~74행** 높은 표본이 `SamplesToAct`에 닿으면 `ScaleOut`이다. 새 채널 번호는 **지금 가장 큰 채널 번호 + 1**(71행)이다. 움직였으니 표본과 쿨다운 시각을 기록한다(`Acted`, 94~99행).

뒷부분이 축소다.

```csharp
        if (_lowSamples[mapId] >= policy.SamplesToAct && channels.Count > 1)
        {
            // 가장 한산한 채널을 고른다. 그 채널이 완전히 비어 있을 때만 내린다 —
            // 사람이 남아 있는 채널을 내리면 그 사람들은 재접속을 하게 되고, 그것은 "축소"가 아니라 "장애"다.
            var quietest = channels.OrderBy(channel => channel.Characters).ThenByDescending(channel => channel.ChannelId).First();
            if (quietest.Characters == 0)
            {
                Acted(mapId, now);
                return new ScalingDecision(ScalingAction.ScaleIn, mapId, quietest.ChannelId, quietest.ServiceId,
                    $"{characters}/{capacity} ({occupancy:P0}) stayed at or below {policy.LowWatermark:P0} and channel {quietest.ChannelId} is empty");
            }

            return ScalingDecision.Idle(mapId, $"{occupancy:P0} full but the quietest channel still holds {quietest.Characters} characters");
        }

        return ScalingDecision.Idle(mapId, $"{characters}/{capacity} ({occupancy:P0}) is within the watermarks");
    }
```
*`SharedDiscovery/ScalingAdvisor.cs:76-92`*

저수위 표본이 채워지고 채널이 둘 이상이어도, **가장 한산한 채널이 완전히 비어 있을 때만** 내린다. 주석의 이유가 이 규칙을 정당화한다. 사람이 남아 있는 채널을 내리면 그 사람들은 재접속을 하게 되고, 그것은 "축소"가 아니라 "장애"다. 가장 한산한 채널은 인원이 가장 적고, 같으면 **번호가 큰** 쪽(`ThenByDescending`)이다. 비어 있지 않으면 `Idle`로 이유만 남긴다(88행). 다음 호출에서 저수위 표본이 이미 채워져 있으므로 **채널이 비는 순간 곧바로** 내린다. 단위 테스트가 이 경계를 고정한다.

```csharp
    [Fact]
    public void 비어_있는_채널만_내린다()
    {
        var advisor = NewAdvisor(out _);
        // 전체는 한산하지만 두 채널 모두 사람이 남아 있다. 내리면 그 사람들이 튕긴다.
        var quiet = Channels((1, 20, 200), (2, 20, 200));
        for (var index = 0; index < 5; index++)
            Assert.Equal(ScalingAction.None, advisor.Evaluate(1, quiet).Action);

        // 한산한 상태는 이미 충분히 이어졌다. 비는 순간 곧바로 내린다.
        var decision = advisor.Evaluate(1, Channels((1, 40, 200), (2, 0, 200)));

        Assert.Equal(ScalingAction.ScaleIn, decision.Action);
        Assert.Equal(2, decision.ChannelId);
        Assert.Equal("field-ch2", decision.ServiceId);
    }
```
*`tests/UnitTests/ScalingAdvisorTests.cs:80-95`*

앞의 다섯 번은 두 채널 모두 20명이 남아 있어 아무것도 하지 않고, 채널 2가 비는 순간 `ScaleIn`이 나온다. 이 시험이 막는 실제 버그는 "한산하다는 이유로 사람이 있는 채널을 내린다"이다. 같은 파일의 `움직인_직후에는_쉰다`(63~78행)는 쿨다운이 지난 뒤에도 **표본을 처음부터 세 번 다시 모아야** 움직인다는 것까지 못 박는다.

### 31.6.4 그래서 시간 위에서 어떻게 움직이는가

판단 규칙은 말보다 시간 위에서 보는 편이 빠르다. [직접 실행] 가짜 시계로 15초 간격 표본 37개를 `ScalingAdvisor`에 넣었다(31.11 실습 3). 채널 인원의 변화는 시나리오가 정한 값이고, 판단과 이유 문장은 코드가 낸 것이다.

![ScalingAdvisor의 점유율 표본과 판단 타임라인. 60초에 ScaleOut, 300초 쿨다운, 495초에 ScaleIn](../images/ch31-scaling-timeline.svg)

실행 출력에서 의미 있는 줄만 추렸다.

| tick | t(초) | 채널 1 | 채널 2 | 점유율 | 판단 |
| ---: | ---: | ---: | ---: | ---: | --- |
| 3 | 30 | 165 | - | 82% | None, `165/200 (82%) is within the watermarks` (80%를 처음 넘었다. 높은 표본 1) |
| 4 | 45 | 170 | - | 85% | None, `170/200 (85%) is within the watermarks` (높은 표본 2) |
| 5 | 60 | 175 | - | 88% | **ScaleOut ch2**, `175/200 (88%) stayed at or above 80% for 3 samples` |
| 6~24 | 75~345 | | | | None, `cooling down after the last change`. 이 동안의 점유율(89%, 45%, 57%)은 세지 않는다 |
| 25 | 360 | 150 | 80 | 57% | None, `230/400 (57%) is within the watermarks` (쿨다운이 끝나 다시 센다) |
| 32 | 465 | 15 | 3 | 4% | None, `4% full but the quietest channel still holds 3 characters` (저수위 3번째, 그러나 3명이 남아 보류) |
| 33 | 480 | 10 | 2 | 3% | None, `... still holds 2 characters` |
| 34 | 495 | 8 | 0 | 2% | **ScaleIn ch2**, `stayed at or below 25% and channel 2 is empty` |

세 가지가 보인다. **ScaleOut은 세 번째 표본에서야 나온다**(80%를 처음 넘은 30초에서 60초까지 30초가 걸린다). 85%여도 한 번 튄 값이 아니라는 확인이 필요하기 때문이다. **쿨다운은 새 채널이 사람을 받기 시작한 뒤의 점유율(45%, 57%)을 무시한다.** 그 값이 낮다고 곧바로 줄이면 방금 늘린 채널을 내리게 된다. 쿨다운 300초는 사실상 "늘린 효과가 반영될 때까지 판단을 쉰다"는 약속이다. 그리고 **축소는 인원이 0이 되는 순간에야 나온다.** 점유율은 435초부터 이미 저수위 아래였지만 495초가 되어서야 채널 2가 비었다. 이 시간 동안 사람이 남은 채널은 내릴 수 없으므로 자원을 쥐고 있어야 한다. 이것은 의도한 비용이다.

### 31.6.5 `ScalingWatcher`: 등록소의 숫자를 맵별로 나눠 판단기에 넣는다

판단기는 순수한 계산이고, 그 입력을 모아 주기적으로 부르는 쪽이 Login의 `ScalingWatcher`다.

```csharp
    private void Evaluate()
    {
        foreach (var world in master.GetWorlds())
        {
            var fields = registry.Lookup(world.WorldId, "field");
            if (fields.Count == 0) continue;

            // Field 하나가 여러 맵을 맡을 수 있으므로 맵마다 따로 센다 — 정원도 부하도 맵 단위의 이야기다.
            var decisions = new List<ScalingDecision>();
            var advisor = _advisors.GetOrAdd(world.WorldId, _ => new ScalingAdvisor(policy, time));
            foreach (var group in fields.SelectMany(field => field.MapIds.Select(mapId => (MapId: mapId, Field: field)))
                                        .GroupBy(entry => entry.MapId))
            {
                var channels = group
                    .Select(entry => new ChannelLoad(entry.MapId, entry.Field.ChannelId, entry.Field.ServiceId,
                        entry.Field.Characters, entry.Field.MaxCharacters))
                    .ToArray();
                var decision = advisor.Evaluate(group.Key, channels);
                decisions.Add(decision);
                if (decision.Action != ScalingAction.None)
                    logger.LogWarning("Scaling decision. World={WorldId} Map={MapId} Action={Action} Channel={ChannelId} Reason={Reason}",
                        world.WorldId, decision.MapId, decision.Action, decision.ChannelId, decision.Reason);
            }

            _latest[world.WorldId] = decisions;
        }
    }
```
*`LoginServer/Infrastructure/Discovery/ScalingWatcher.cs:53-79`*

- **55~58행** 월드마다 등록소의 `field` 등록을 읽고, 하나도 없으면 그 월드는 건너뛴다.
- **62행** 판단기는 **월드마다 하나**이고 오래 산다. "연속 세 번"과 쿨다운이 이 인스턴스의 메모리 사전에 있기 때문이다.
- **63~64행** Field 하나가 여러 맵을 맡을 수 있으므로 등록을 **맵 단위로 펼쳐** 맵마다 묶는다. 정원도 부하도 맵 단위의 이야기라는 주석이 그 이유다.
- **66~70행** 맵마다 `ChannelLoad`(채널, 서비스 ID, 인원, 정원) 목록을 만들어 `Evaluate`에 넣는다.
- **77행** 월드의 결정 목록을 `_latest`에 **통째로 덮어쓴다.** 운영 API가 이것을 그대로 내보낸다.

이 구조에서 두 가지 허점이 코드로 드러난다.

**(1) 점유율의 분자가 프로세스 전체의 인원이다.** 31.3.3에서 본 대로 박동은 `AdmissionRegistry.Count`를 싣고, 이것은 그 Field가 맡은 **모든 맵의 인원 합**이다. 로컬 배치처럼 한 Field가 맵 1·3·4를 함께 맡으면 세 맵이 같은 분자를 본다. 마을(맵 1)이 비어 있어도 맵 3의 사냥터에 사람이 몰려 있으면 맵 1의 점유율이 높게 나온다.

**(2) 그래서 한 Field가 여러 맵을 맡으면 같은 판단이 맵 수만큼 나온다.** [직접 실행] 맵 1·3·4를 맡은 Field 한 대를 170/200으로 등록하고 진짜 `ScalingWatcher`를 1초 주기로 돌렸다(31.11 실습 4).

```text
+ 0.0s  (no decision yet)
+ 1.1s  map1:None ; map3:None ; map4:None
+ 3.1s  map1:ScaleOut ch2 ; map3:ScaleOut ch2 ; map4:ScaleOut ch2
+ 4.1s  map1:None ; map3:None ; map4:None
```
*실행 출력(임시 프로브 `Probe watcher3`, 정책은 `SamplesToAct=3`, 쿨다운 6초, 주기 1초로 줄였다).*

한 번의 점유율 상승이 맵 1·3·4에 **각각** `ScaleOut ch2`를 낳았다. `Invoke-AutoScale.ps1`이 이 목록을 그대로 실행하면 같은 채널 2를 맡는 Field가 맵마다 하나씩 모두 세 대 뜬다. 로컬 배치에서 채널 2의 기존 Field가 맵 1·3·4를 한 프로세스로 맡는 것과 모양이 다르다. 잘못된 것은 아니지만(맵 `(1,2)`, `(3,2)`, `(4,2)`는 서로 다른 키라 라우트 충돌이 없다) 의도한 한 대가 아니다. 이 판단기는 "한 맵 = 한 Field"를 암묵적으로 가정한다.

### 31.6.6 판단에서 실행까지

판단은 운영 API가 내보낸다.

```csharp
    [HttpGet("scaling")]
    public async Task<IActionResult> GetScaling([FromServices] ScalingWatcher watcher)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        await _service.AuditReadAsync(actor, "scaling-read", String.Empty);
        return Ok(new
        {
            result = OpsResult.Ok,
            worlds = watcher.Latest.Select(entry => new
            {
                worldId = entry.Key,
                decisions = entry.Value.Select(decision => new
                {
                    action = decision.Action.ToString(),
                    mapId = decision.MapId,
                    channelId = decision.ChannelId,
                    serviceId = decision.ServiceId,
                    reason = decision.Reason,
                }),
            }),
        });
    }
```
*`LoginServer/Api/Controllers/OpsController.cs:164-185`*

운영 키(`X-Ops-Key`)로 인증하고(`TryAuthorize`), `_latest`의 내용을 월드·결정(`action`, `mapId`, `channelId`, `serviceId`, `reason`) 목록으로 내보낸다. 이 API는 **판단만** 내놓는다. 이것을 읽어 실제로 Field를 띄우는 쪽이 `Invoke-AutoScale.ps1`이다. 스크립트의 `ScaleOut` 갈래에서 포트를 정하는 부분이다.

```powershell
    if ($decision.action -eq "ScaleOut") {
        # 포트는 맵·채널에서 유도한다. 사람이 표를 관리하면 채널을 늘릴 때마다 그 표를 고쳐야 한다.
        $adminPort = 25300 + ($decision.mapId * 10) + $decision.channelId
        $gamePort = $adminPort + 100
        $serviceId = "field-world-$WorldId-map-$($decision.mapId)-ch$($decision.channelId)"
```
*`tools/ops/Invoke-AutoScale.ps1:59-63`*

주석대로 포트를 **맵과 채널에서 유도한다.** 사람이 표를 관리하면 채널을 늘릴 때마다 표를 고쳐야 하기 때문이다. 이어서 Field를 `Field__MapId`, `Field__ServedMapIds__0`(= 그 맵 하나), `Field__ChannelId`, 포트 등의 환경 설정과 함께 `dotnet FieldServer.dll`로 띄운다(64~91행). Gateway나 설정 파일을 건드리지 않는다. 띄워진 Field가 스스로 등록소에 올라오고 3초 안에 Gateway가 읽는다(31.3~31.4). 축소는 반대로 흐른다.

```powershell
    if ($decision.action -eq "ScaleIn") {
        # 내릴 Field 의 관리 주소는 등록소가 알려 준 HttpBaseUrl 이지만, 여기서는 이름 규칙으로 되돌린다 —
        # 판단이 준 serviceId 가 곧 그 이름이다.
        $adminPort = 25300 + ($decision.mapId * 10) + $decision.channelId
        try {
            Invoke-WebRequest -Uri "http://127.0.0.1:$adminPort/internal/shutdown" -Method Post -UseBasicParsing -TimeoutSec 5 `
                -Headers @{ "X-Internal-Key" = $keyEnvironment["Field__InternalKeys__ops"]; "X-Internal-Caller" = "ops" } | Out-Null
            Write-Host "  drained $($decision.serviceId) (admin $adminPort)"
        }
        catch {
            Write-Warning "  could not drain $($decision.serviceId): $($_.Exception.Message)"
        }
    }
```
*`tools/ops/Invoke-AutoScale.ps1:93-105`*

내릴 Field의 주소는 등록소가 알려 준 `HttpBaseUrl`이지만 스크립트는 같은 이름 규칙(`25300 + 맵 × 10 + 채널`)으로 되돌려 `/internal/shutdown`(18장의 정상 종료와 같은 drain)을 건다. 비어 있는 채널만 고르므로 끊기는 사람이 없다는 것이 판단기의 약속이었다. 전체 흐름은 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant W as ScalingWatcher<br/>(LoginServer, 15초마다)
  participant API as /ops/scaling
  participant S as Invoke-AutoScale.ps1<br/>(오케스트레이터 역할)
  participant F as 새 Field
  participant R as Redis 등록소
  participant G as Gateway
  W->>R: Lookup(월드, field) 점유율 읽기
  W->>W: ScalingAdvisor.Evaluate(맵마다)
  Note over W: ScaleOut 결정은 한 주기 동안만<br/>_latest에 보인다
  S->>API: GET (X-Ops-Key)
  API-->>S: 월드별 결정 목록
  S->>F: dotnet FieldServer.dll (맵, 채널, 포트 환경 설정)
  F->>R: Announce 5초마다
  G->>R: Lookup 3초마다
  G->>F: 게임 링크 TCP (Gateway 재시작 없음)
```

이 흐름에서 코드를 읽다가 찾은 허점이 셋이다. 모두 실제로 실행한 것이 아니라 스크립트와 설정에서 도출한 것이다.

- **포트 규칙이 `Start-Servers.ps1`과 다르다.** 스크립트가 띄운 채널 2 Field는 포트 25240(맵 1), 25242(맵 2)를 쓴다(`Start-Servers.ps1:202,211`). `Invoke-AutoScale.ps1`의 공식은 같은 Field에 25312와 25322를 준다. 그래서 `ScaleIn` 판단이 `Start-Servers.ps1`로 띄운 채널을 가리키면 스크립트는 아무도 듣지 않는 포트에 종료 요청을 보내고 "could not drain" 경고만 남긴다. **자기가 띄운 Field만 내릴 수 있다.** 또 `맵 × 10 + 채널`은 채널 번호가 10을 넘으면 다른 맵의 번호와 겹칠 수 있다.
- **`ScaleOut` Field는 맵 하나만 맡는다**(`Field__ServedMapIds__0 = 맵`). 기존 채널의 Field가 맵 1·3·4를 한 프로세스로 맡는 것과 다르다. 31.6.5(2)의 중복 결정과 함께 보면, 판단은 "맵 단위"이고 배치는 "프로세스 단위"라는 어긋남이 있다.
- **이 스크립트는 한 번 실행하고 끝난다.** 반복하는 쪽(스케줄러)은 이 저장소에 없다. 31.6.7이 왜 이것이 문제인지 실행으로 보인다.

### 31.6.7 판단은 사건이고 상태가 아니다

`ScalingWatcher`는 주기마다 결정 목록을 **덮어쓴다**(77행). `ScaleOut`은 표본이 세 번 채워진 그 주기에만 나오고 곧바로 쿨다운으로 들어가 다음 주기에는 `None`이 된다. 그러면 운영 API를 읽는 쪽은 그 한 주기 안에 읽어야 한다. [직접 실행] 진짜 `ScalingWatcher`를 주기 1초, 쿨다운 6초로 돌리고 `Latest`가 바뀔 때만 찍었다(31.11 실습 4).

```text
+ 1.1s  None ch0 | 170/200 (85%) is within the watermarks
16:47:40 warn: ...ScalingWatcher[0] Scaling decision. World=7 Map=1 Action=ScaleOut Channel=2 Reason=170/200 (85%) stayed at or above 80% for 3 samples
+ 3.0s  ScaleOut ch2 | 170/200 (85%) stayed at or above 80% for 3 samples
+ 4.1s  None ch0 | cooling down after the last change (85% full)
+10.0s  None ch0 | 170/200 (85%) is within the watermarks
16:47:49 warn: ...ScalingWatcher[0] Scaling decision. World=7 Map=1 Action=ScaleOut Channel=2 Reason=170/200 (85%) stayed at or above 80% for 3 samples
+12.1s  ScaleOut ch2 | 170/200 (85%) stayed at or above 80% for 3 samples
+13.1s  None ch0 | cooling down after the last change (85% full)
```
*실행 출력(임시 프로브 `Probe watcher`, 진짜 `ScalingWatcher`와 `ServiceRegistry`를 그대로 썼다). 월드 7에 가짜 Field 등록을 올려 점유율을 85%로 유지했다.*

두 가지가 읽힌다. 첫째, `ScaleOut`은 3.0초에서 4.1초까지 **한 주기(1초) 동안만** 보였다. 기본 설정이면 **15초** 안에 읽어 가야 한다. 스케줄러가 20초 간격으로 스크립트를 돌리면 증설 판단의 상당수를 놓친다. 판단을 상태(현재 필요한 채널 수)로 내보내거나 "처리하지 않은 결정" 목록으로 쌓아 두는 것이 더 안전하다. 둘째, 아무도 Field를 띄우지 않으면 쿨다운(6초)이 지난 뒤 **같은 `ScaleOut ch2`가 다시 나온다**(표본을 세 번 새로 센 뒤). 기본 설정이면 쿨다운 300초가 지난 뒤 표본 세 번(30초)이 필요하므로 약 330초에서 345초 사이마다 같은 판단이 반복된다. 실행하는 쪽은 "이미 그 채널이 있으면 아무것도 하지 않는다"로 **멱등**이어야 한다. `Invoke-AutoScale.ps1`은 그런 확인 없이 `Start-Process`를 부르므로, 스크립트를 두 번 실행하면 같은 포트에 두 번째 프로세스가 떠 포트 충돌로 죽는다(코드에서 도출).

### 31.6.8 책임을 나누는 표

| 질문 | 누가 답하나 | 이 저장소에서 | 상용이라면 |
| --- | --- | --- | --- |
| 지금 점유율이 얼마인가 | Field(박동에 실어 보낸다) | `IServiceLoadProbe` → 등록소 | 지표 시스템(Prometheus 등)과 같은 숫자를 함께 쓴다(32장) |
| 늘릴까 줄일까 | `ScalingAdvisor` | Login의 `ScalingWatcher` | 같은 판단을 오케스트레이터의 자동 확장 규칙에 위임하거나, 이 판단을 지표로 내보낸다 |
| 프로세스를 어디에 어떻게 띄우나 | **오케스트레이터** | `Invoke-AutoScale.ps1`(로컬, 포트를 공식으로 정함) | 쿠버네티스·오토스케일 그룹·게임 서버 플릿 관리 서비스. 포트·주소는 플랫폼이 준다 |
| 내릴 때 사람이 끊기지 않게 하는가 | 판단기가 "빈 채널만"으로, 실행이 drain으로 | `/internal/shutdown`(정상 종료와 같다) | 종료 유예 시간 + 접속자 이관(11장의 인계) |
| 판단이 맞았는가 | 사람이 `-Apply` 없이 며칠 본다 | 미리보기 모드 | 대시보드와 알림, 비용 한도 |

---

## 31.7 월드 샤드, 읽기 복제, 그리고 캐릭터 단위 샤딩이 아직 없는 이유

지금까지는 **연산**(Field)을 늘리는 이야기였다. 데이터(DB)를 늘리는 이야기는 30장이 코드로 했다. 이 절은 그 이야기를 이 장의 맥락에서 세 줄로 이어 붙이고, 아직 하지 않은 일의 범위를 정직하게 적는다.

### 31.7.1 월드 샤드: 월드가 샤드 키다

이 저장소의 "샤딩"은 단순하다. **월드가 샤드 키이고 월드마다 Game DB와 DBWorker가 한 벌씩이다.** 월드 사이를 건너는 질의나 트랜잭션이 없다(거래·파티 보상도 한 월드 안이다). DBWorker의 구조, DB 방언, 마이그레이션은 30장이 읽었고 월드 샤드는 30.3.12절에 있다. 이 장에서는 **서버 증설 쪽에서 월드가 무엇인지**만 정리한다.

| | 월드 | 채널 |
| --- | --- | --- |
| 무엇을 나누는가 | **데이터**(캐릭터 DB) | **연산**(한 맵의 Field 프로세스) |
| 누가 고르나 | 사용자(월드 선택 화면) | 사용자 또는 서버(31.5) |
| 서로 공유하는 것 | Account·Master·Log DB, Redis | 같은 월드의 Game DB(캐릭터), writer lease로 한 곳만 쓴다 |
| 한 사람이 동시에 있을 수 있는 수 | 월드마다 별개 캐릭터 | 한 캐릭터는 한 채널에만(27장) |
| 서버를 더하는 법 | 프로세스 한 벌 + DB 한 개 + 마스터 자료 한 줄 | Field 한 대(설정 없음) |

월드를 더하는 일이 "설정 한 줄"이 아니라는 점은 마스터 자료에서 보인다. 월드의 Gateway 주소가 표에 있기 때문이다.

```text
WorldId,WorldName,GatewayIp,GatewayPort
1,Development World 1,127.0.0.1,25215
2,Development World 2,127.0.0.1,25217
```
*`data/master/world.csv:1-3`*

LoginServer는 티켓을 발급할 때 이 표의 `GatewayIp`·`GatewayPort`를 응답에 싣는다(`EnterFieldService.cs:106-113`). 31.2.4에서 말한 대로 Gateway는 등록소에 올라가지 않으므로 클라이언트가 붙을 Gateway는 **월드당 하나의 고정 주소**다. 이 표에 월드가 있는데 그 월드의 서버가 없으면 어떻게 되는가. 배포 선언 파일 `tools/deploy/deployment.json`의 주석이 이 상태를 정직하게 적는다.

```json
    "이 배포 예시는 월드 1(맵 1·2, 채널 2개)만 담는다. data/master/world.csv 와 Invoke-Migrations.ps1 은 월드 2 DB 도 만들지만",
    "여기에는 월드 2의 DBWorker·NPC·Field·Gateway 가 없으므로 WorldList 에는 월드 2가 보여도 입장할 서버가 없다.",
    "월드 2를 배포하려면 월드 1 항목을 복제해 ServiceId·포트·월드 번호 override 를 바꿔 추가한다.",
    "맵 1 Field 는 마을 Field 로서 맵 3·4 도 서빙한다 — Start-Servers.ps1 과 같은 Field__ServedMapIds 를 준다."
```
*`tools/deploy/deployment.json:16-19`*

배포 예시는 월드 1만 담고 있다(프로세스 9개: Login·CharacterInfo·DBWorker·Field 4·Gateway·NPC). 월드 2의 서버가 없으면 `WorldList`에는 월드 2가 보이지만 입장할 서버가 없다. 이때 코드는 `ChannelsOf(2)`가 빈 목록이라 `WorldInfo.Channels`가 비고(DTO 주석: "비어 있으면 그 월드의 Field가 하나도 떠 있지 않다는 뜻이다"), 입장하면 `InvalidWorld`다(31.5.2). 사용자에게는 "월드는 보이는데 들어갈 수 없다"로 나타난다. 월드 목록을 마스터 자료가 정하고 채널은 등록소가 정하는 분업의 결과다. 월드 목록에도 "지금 서비스 중인가"를 반영하려면 등록소를 보고 거르면 되지만 이 저장소는 거르지 않는다.

월드 하나를 더 여는 절차 전체는 이 책의 범위 밖이다. 요점은 두 가지다. DB 쪽은 `Invoke-Migrations.ps1`이 월드 DB를 만들고(30장), 서버 쪽은 월드 1의 항목을 복제해 `ServiceId`·포트·월드 번호만 바꾼다. 배포 선언이 이 일을 위해 존재한다.

### 31.7.2 읽기 복제: Master만, 그리고 지연은 0이 아니다

읽기 복제본 설정과 그 범위를 코드가 강제하는 방식은 30.3.12절이 코드로 읽었고, 설정을 잘못 걸었을 때의 동작은 30.4.6절이 직접 실행으로 보였다. 이 장에서 보탤 것은 하나다. 같은 머신에서 복제 훈련을 다시 돌려 숫자를 비교했다.

[직접 실행] `tools/ops/Invoke-ReadReplicaDrill.ps1`을 PostgreSQL 18.6 무설치판으로 돌렸다. 원본 한 대와 스트리밍 복제 대기 서버 한 대를 같은 머신에 세우고 200번 표본을 잰다. 로컬에서 기본 포트(55441·55442)를 다른 작업과 겹치지 않으려고 55600·55601로 바꿔 돌렸다(`-PrimaryPort`, `-StandbyPort`).

| 항목 | 이 실행(2026-10-22) | [운영 런북](../../docs/operations-runbook.md) 8절의 기록 |
| --- | --- | --- |
| 복제 지연 p50 | 0.44ms | 0.38ms |
| p95 | 2.11ms | 0.55ms |
| max | 51.16ms | 10.42ms |
| 재생을 멈춘 동안 방금 쓴 행 | 복제본에 **없음** | 복제본에 없음 |
| 기획 자료 질의 | 원본 100행 = 복제본 100행 | 같음 |

중앙값은 비슷하지만 **꼬리가 다르다.** p95가 4배, max가 5배 가까이 커졌다. 같은 머신의 루프백이어도 실행마다 꼬리가 다르다는 뜻이고, 네트워크를 건너면 더 커진다. 이것이 "지연이 작아도 써도 된다는 뜻은 아니다"라는 결론의 근거다. 재생을 멈추면 방금 쓴 행이 사라졌다. 그래서 복제본으로 읽어도 되는 것은 기동 중에 바뀌지 않는 기획 자료(Master)뿐이다.

### 31.7.3 캐릭터 단위 샤딩이 아직 없는 이유

한 월드의 DB가 한 대를 넘을 때가 다음 벽이고, 그때는 월드가 아니라 **캐릭터 번호로 샤드를 나눠야** 한다. 이 저장소는 그것을 하지 않았다. 대신 **착수 전에 범위를 못 박았다.** [캐릭터 단위 샤딩 — 범위](../../docs/production-gap.md#sharding-scope)는 구현 계획이 아니라 "무엇까지를 그 일로 볼 것인가"를 정한 문서다. 요지만 적는다.

1. **지금의 벽은 DB가 아니다.** 실측이 그렇게 말한다. 한 Field가 200명(p50 111ms), 채널로 나눈 1,000명(Field 5대, 31.1), Field 틱은 50ms 예산의 0.8%만 쓴다([성능 기준선](../../docs/performance-baseline.md), [AOI 구현](../../docs/performance-baseline.md#aoi-measurements)). 한 월드의 DB가 한 대로 모자란 순간이 언제인지는 **아직 재 보지 않았다.** 그것을 먼저 재는 것이 이 일의 0번 작업이다.
2. **샤딩 자체는 크지 않다.** 샤드 키는 계정이 아니라 **캐릭터 번호**다(계정으로 잡으면 한 계정이 쏠린다). 샤드 배정은 해시가 아니라 **표**(`CharacterShard`)로 한다(해시는 샤드를 늘리는 순간 전부 옮겨야 한다). DBWorker는 월드마다 한 대에서 **샤드마다 한 대**가 된다. 샤드의 주소를 찾는 길은 이 장의 서비스 등록소가 이미 하는 일이라 `ServiceRegistration`에 샤드 번호를 더하면 된다.
3. **샤딩이 데려오는 것이 훨씬 크다. 분산 트랜잭션이다.** 이 프로젝트에는 두 캐릭터의 상태를 한 트랜잭션에서 바꾸는 기능이 둘 있다. 거래와 파티 보상이다. 캐릭터 단위로 나누면 그 트랜잭션이 샤드를 넘는다. 문서는 2PC(두 단계 커밋) 대신 **사가(saga)**를 고른다. 이유는 이미 사가의 절반이 있어서다. 멱등 영수증(`OperationReceipt`, 28장)은 재시도를 안전하게 하고, 2단계 확인 거래(22장)는 "한쪽만 끝난 상태"를 달 수 있는 상태 기계이며, 맵 전이의 prepare/commit/activate와 cancel(18장)은 모양이 사가와 같다. 2PC는 이 셋 중 어느 것도 재사용하지 못하고 조정자와 복구 절차를 새로 들인다.
4. **하지 않을 것을 먼저 적었다.** 샤드 재분배를 자동으로 하지 않고(새 샤드는 새 캐릭터만 받는다), 샤드를 넘는 조회를 만들지 않으며(랭킹은 이미 Redis 스냅샷이다), 길드 창고 같은 새 공유 상태를 만들지 않는다.

이 절의 결론은 한 문장이다. **월드 샤드는 있고, 캐릭터 샤딩은 문서로만 있다.** 코드는 건드리지 않았다. 이 저장소의 거래·파티 보상 코드는 한 월드 안의 한 트랜잭션을 전제로 하므로, 캐릭터 샤딩을 시작하는 순간 28장의 트랜잭션 경계 설명이 그대로 다시 쓰여야 한다.

---

## 31.8 단일 Redis: 등록소만 이중화했고, 나머지는 그러지 못한다

### 31.8.1 이 장의 눈으로 본 Redis 의존

Redis가 이 시스템의 단일 실패 지점이라는 사실은 9.4.4절이 이미 정리했다([운영 런북](../../docs/operations-runbook.md) 9.3절도 "세션·입장 티켓·점검 상태·파티·랭킹·접속 색인·서버 간 메시지 버스가 전부 여기 있다"고 적는다). 이 장은 "확장" 관점에서 같은 의존을 다시 읽는다. 서버를 더하고 빼는 일이 Redis의 어느 부분에 기대는가다.

| 이 장의 기능 | Redis에 기대는 것 | Redis가 멈추면 | 이중화로 풀리는가 |
| --- | --- | --- | --- |
| Field 길 찾기 | `service:*`·`service-index:*` | Redis가 **죽으면** 새 Gateway가 길을 못 배운다. 이미 붙은 링크는 그대로 돌고 라우트 표는 비우지 않는다(31.4.1). Redis가 **멈추면**(연결은 있고 응답이 없다) 5초 뒤 Field·DBWorker·NPC가 내려간다(25.4.2, W1) | **죽은 경우만, 등록소만.** `Discovery:Redis`에 여러 대를 쓰면 증설이 계속된다. 멈춘 경우는 이중화해도 같다(31.3.5) |
| 채널 목록(Login) | 같은 등록소 | 월드 목록·입장 요청이 느려지거나 실패한다(31.9.2) | 예, 같은 방법 |
| 증설 판단 | 같은 등록소(점유율) | 판단이 멈춘다. 이미 떠 있는 채널은 영향 없음 | 예 |
| 입장 정원·대기열 | `world-online`, `login-queue*` | **통과시킨다**(fail-open, 9.4.2). 정원이 사라진다 | 아니오. 자료가 작지도 멱등하지도 않다 |
| 계정 lease·티켓·로그인 세션 | `online-account`, `field-ticket`, `login:*` | 로그인·입장 불가. 접속 중이던 세션도 다음 갱신에서 닫힌다(9.4.3) | **아니오.** 두 Redis에 각각 `SET NX`하면 주인이 둘이 된다(9.4.4) |
| 인스턴스 자리·파티 | `instance-*`, `party:*` | 자리 표시와 파티가 사라진다. 복구되지 않는다 | 아니오 |
| 채팅·공지·운영 명령 | `mmorpg:*` Pub/Sub | 한 월드가 조용해진다(런북 9.2) | 아니오 |

이 표가 말하는 것은 **이중화는 자료의 성질이 허락하는 한 곳에만 된다**는 것이다. 등록은 작고, 같은 값을 여러 번 써도 같고(멱등), TTL로 스스로 낫는다. 그래서 합의 없이 여러 곳에 같이 써도 된다. 계정 lease는 "누가 먼저 잡았는가"가 값이라서 서로 모르는 Redis 둘에 각각 쓰면 둘 다 성공한다. 이것이 9.4.4절의 실험이었고, 이 장의 31.3.5가 보인 이중화는 그 반대편에 있는 성공 사례다.

### 31.8.2 이 저장소가 한 것: 분리와 이중화

`ServiceRegistryConnections`의 주석은 줄인 의존을 둘로 나눈다. **분리**는 등록소 주소를 따로 설정하는 것이다(`Discovery:Redis`, 비우면 게임 Redis를 쓴다). **이중화**는 그 주소를 쉼표로 여러 개 적어 전부에 쓰고 아무 데서나 읽는 것이다. 로컬 실행은 `MMORPG_REDIS_SECONDARY` 환경 변수 하나로 이중화를 켠다.

```powershell
    # MMORPG_REDIS_SECONDARY 를 주면 두 대에 함께 쓴다 — 한 대가 죽어도 증설이 멈추지 않는다.
    $discoveryEndpoints = if ([string]::IsNullOrWhiteSpace($env:MMORPG_REDIS_SECONDARY)) { $redisEndpoint } else { "$redisEndpoint,$($env:MMORPG_REDIS_SECONDARY)" }
    Write-Host "Service registry endpoints: $discoveryEndpoints"
```
*`tools/local/Start-Servers.ps1:78-80`*

이렇게 얻는 것과 못 얻는 것이 분명하다. **얻는 것**은 한 대가 죽어도 증설이 계속된다는 약속이다(31.3.5의 실험이 결과가 맞다는 것을 보였다). **못 얻는 것**은 넷이다. 첫째, 게임 상태(계정 lease·티켓·대기열·파티)는 그대로 한 대다. 둘째, 이중화한 쪽이 죽었을 때 호출이 5초씩 느려진다(31.3.5의 첫 실험). 셋째, **죽은 것과 멈춘 것을 구분하지 못한다.** 두 대 중 한 대가 멈추면 `Announce`가 `RedisTimeoutException`을 던져 Field가 내려간다(31.3.5의 둘째 실험). 넷째, 이중화를 확인하는 시험이 환경에 기댄다. 종단 검사 `VerifyServiceRegistryRedundancy`(`tests/ImplementationChecks/Program.cs:334-384`)가 "살아 있는 쪽이 앞/뒤에 있을 때, 모두 죽었을 때(빈 결과)"를 확인하지만 죽은 쪽을 가정한 포트가 `127.0.0.1:6399`로 **하드코딩**돼 있어(301행), 개발 머신에서 그 포트를 다른 Redis가 쓰고 있으면 "모두 죽었을 때" 시험이 거짓으로 실패한다. 이 장을 쓰는 동안 같은 머신의 다른 작업이 6399를 쓰고 있었다.

### 31.8.3 상용에서는

게임 상태 Redis의 가용성을 높이는 방법은 대개 셋이고, 각각 이 저장소의 코드가 부딪힐 지점이 있다. 9.4.4절이 둘을 자세히 다뤘으므로 요점만 적는다.

- **복제와 자동 장애 전환(Sentinel).** 주 Redis가 죽으면 복제본이 주가 된다. 복제가 비동기라 마지막 몇 ms의 쓰기를 잃을 수 있고, 장애 전환 직후 방금 잡은 lease가 사라져 중복 접속이 한 번 생길 수 있다. 그 틈은 DB의 writer lease(27장)가 받는다. 이 저장소가 입장 등록소·writer lease·저장 버전으로 **방어선을 여러 겹**으로 만든 이유다.
- **키를 여러 서버에 나누는 클러스터(Redis Cluster).** 여러 키를 건드리는 Lua 스크립트는 모든 키가 같은 해시 슬롯에 있어야 한다. 티켓 소비 스크립트는 `field-ticket:{해시}`와 `online-account:{계정}` 같은 키를 한꺼번에 만지므로 그대로는 `CROSSSLOT`으로 거절될 가능성이 높다(9.4.4절의 분석이며 이 저장소에서 Cluster로 돌려 본 적은 없다).
- **용도별로 Redis를 나눈다.** 세션·티켓·lease(정합성), 대기열(가용성 보조), 파티·랭킹·Pub/Sub(순간 상태), 등록소(멱등)는 요구가 다르다. 한 대에 다 넣을 이유가 없다. `Discovery:Redis`는 그 방향의 **첫 걸음**이다. 등록소를 따로 떼었을 뿐이지만 "이 키들은 같은 운명이어야 하는가"를 묻는 습관이 코드에 들어 있다.

어느 쪽이든 마지막 질문은 같다. **어떤 자료가 사라져도 되는가.** 9.2.1절의 판단 순서로 이 저장소는 로그인 세션·티켓·lease를 "사라져도 다시 만들 수 있다"로 분류했고, 그 대가가 Redis 재시작 때의 접속자 튕김이다. 그 대가를 줄이려면 자료를 영속화하거나 Redis 장애 중에도 이미 있는 세션이 계속되게 하는 것(예: `Renew`가 오류와 "소유자 아님"을 구분하기, 9.5절)이 먼저다. 클러스터를 세우는 일은 그다음이다.

```mermaid
flowchart LR
  subgraph 등록소["등록소 (멱등, 이중화 가능)"]
    R1["service 키와 색인<br/>(등록소 전체)"]
  end
  subgraph 게임["게임 Redis (한 대)"]
    R2["계정 lease · 티켓 · 세션"]
    R3["대기열 · 접속 색인"]
    R4["파티 · 인스턴스 자리 · 랭킹"]
    R5["Pub/Sub (채팅 · 공지 · 운영)"]
  end
  F["Field"] -->|"등록 5초"| R1
  G["Gateway"] -->|"조회 3초"| R1
  L["Login"] -->|"조회"| R1
  G --> R2
  L --> R2
  L --> R3
  G --> R4
  G --> R5
  R1 -.->|"한 대가 죽어도 증설 계속"| OK["길 찾기 유지"]
  R2 -.->|"한 대가 죽으면"| X["로그인·입장 불가<br/>세션 갱신 실패"]
```

---

## 31.9 실패했을 때 일어나는 일

확장 구조의 품질은 서버가 늘어나는 정상 경로가 아니라 **하나가 사라질 때, 두 개가 같은 이름을 쓸 때, 길을 알려 주는 쪽이 흔들릴 때** 어떻게 되는지에서 갈린다. 아래 여섯 경우를 코드와 실행으로 따라간다. 각 경우에 **직접 실행으로 확인한 것**과 **코드에서 도출한 것**을 구분해 적었다. 접속자가 실제로 끊기는 것은 전체 서버(Gateway·DBWorker·Login 포함)를 띄워야 볼 수 있고, 이 장의 실행은 Field 두세 대와 Redis, 그리고 Gateway와 Login의 클래스를 그대로 돌리는 임시 프로브로 했다. 접속자 쪽의 결과는 코드에서 도출한 것이라고 표시했다.

### 31.9.1 Field 한 대가 죽는다

프로세스가 갑자기 사라지는 경우다(강제 종료, 머신 장애). 정상 종료(drain)가 아니므로 등록 철회도, 접속자 저장도 없다. 일은 세 갈래로 동시에 진행된다.

**(1) 등록소 쪽: 15초 안에 사라진다.** [직접 실행] Field A(채널 1)와 B(채널 2)를 띄우고 B를 강제 종료한 채 1초마다 `PTTL`을 쟀다(31.11 실습 1). B의 TTL은 박동이 끊긴 뒤 곧게 줄어 약 12초 만에 키가 사라졌다.

![Field A와 B의 TTL 톱니 모양. B를 강제 종료하면 TTL이 곧게 줄어 약 12초 뒤 키가 사라지고 색인의 멤버 수는 2로 남는다](../images/ch31-ttl-expiry.svg)

A는 5초마다 15초로 되돌아가는 톱니이고, B는 마지막 박동(16:42:24) 뒤로 줄기만 한다. 키가 사라지는 시각은 마지막 박동에서 정확히 15초 뒤이므로, 강제 종료한 시각과는 최대 5초까지 차이가 난다. 이 실행은 종료 약 2초 전에 마지막 박동이 있어 약 12초가 걸렸다. 색인의 멤버 수는 키가 사라진 뒤에도 2로 남았고, 다음 `Lookup`이 지웠다(31.3.4).

**(2) Gateway 쪽: 링크가 닫히는 순간 그 채널 접속자가 전원 끊긴다.** 코드에서 도출한 것이다. Field가 죽으면 OS가 소켓을 닫아 Gateway의 수신 루프가 곧바로 끝나고(`ReceiveLoopAsync`), 머신이 통째로 사라져 닫힘 신호가 오지 않는 경우에도 5초마다 보내는 핑이 10초 안에 응답을 받지 못하면(`PingLoopAsync`, `PongAge > 10초`) 같은 길로 간다. 둘 다 `RunLinkAsync`의 `finally`에 닿는다(31.4.3). 거기서 `_links`에서 링크를 빼고 `CloseChannel(맵, 채널)`을 불러 **그 채널의 모든 접속자의 연결을 닫고 계정 lease를 반납한다.** 반납이 된 계정은 곧바로 다시 로그인할 수 있다.

**(3) Gateway의 준비 상태: 죽은 Field의 등록이 남아 있는 동안 준비가 내려간다.** 이것도 코드에서 도출했다. 링크가 끊긴 동안에도 등록은 TTL이 지날 때까지(최대 15초) 남아 있으므로 라우트 표에 그 줄이 있고, 링크는 없다. `AllLinksConnected`는 "발견한 라우트에 **전부** 붙어 있는가"이므로 그 15초 동안 거짓이다. Gateway는 1초마다 죽은 주소로 재접속을 시도하며 경고를 남긴다(`RunLinkAsync`의 `Task.Delay(1초)`와 `LogWarning`). Gateway의 readiness가 앞단 부하 분산기나 오케스트레이터의 판단 근거라면, **Field 한 대의 죽음이 그 15초 동안 Gateway 전체를 "준비 안 됨"으로 만든다.** 다른 채널은 멀쩡한데도 그렇다. 채널이 많을수록 이 약점이 커진다. 등록이 사라지면 표에서도 줄이 빠져 준비가 돌아온다.

```mermaid
sequenceDiagram
  autonumber
  participant F as Field B (채널 2)
  participant G as Gateway
  participant R as Redis 등록소
  participant C as 채널 2 접속자
  participant D as DBWorker (DB writer lease)
  Note over F: 강제 종료
  F--xG: 소켓 닫힘 (또는 핑 10초 무응답)
  G->>G: finally: 링크 제거, CloseChannel(맵, 채널 2)
  G--xC: 연결 종료, 계정 lease 반납
  loop 1초마다
    G->>F: 재접속 시도 (등록이 남아 있는 동안)
    Note over G: AllLinksConnected = false
  end
  Note over R: 박동이 끊기고 15초 (실측 약 12초)
  R->>R: service 키 만료
  G->>R: Lookup (3초마다)
  G->>G: 표에서 채널 2 삭제, 링크 감시가 거둠
  Note over D: Field가 반납하지 못한 writer lease는 만료까지 남는다
  C->>G: 재로그인하면 채널 목록에서 2가 빠져 있다
```

**접속자의 데이터는 무사한가.** 이 장의 범위를 넘으므로 줄여 적는다. 마지막 주기 저장(기본 5초) 이후의 변화는 사라지고 캐릭터는 마지막 저장 상태로 돌아간다(18.5.6절). Field가 반납하지 못한 DB writer lease는 만료될 때까지 남고, 그 사이 다른 Field가 같은 캐릭터를 입장시키려 하면 lease를 얻지 못해 거절된다(27.3.3, 27.5절). 즉 접속자는 최대 몇 초간 입장하지 못한 채 "캐릭터 선택 화면으로 돌아갔다가 다시 시도"하게 된다. 그동안 채널 2는 채널 목록에 아직 있다. 등록이 사라진 뒤에야 `InvalidChannel`이 된다. 채널 번호를 고르지 않은 재입장은 저장된 `ChannelNum`(31.5.4에서 본 대로 사실상 1)으로 가므로 채널 2 사용자는 자연스럽게 채널 1로 간다. 이때 채널 1이 이미 가득 차 있으면 `Full`이다.

### 31.9.2 등록소가 느려지거나 죽는다

등록소를 읽고 쓰는 쪽이 넷이고, 같은 Redis 장애가 쪽마다 다르게 나타난다. "죽은 것"(연결 거절·끊김)과 "멈춘 것"(연결은 있는데 응답이 없다)을 나눠 보아야 한다. 이 구분이 이중화로 가려지지 않았다는 것을 31.3.5에서 보았다.

[직접 실행] 멈춘 쪽을 `Lookup`으로 확인했다. 연결된 Redis에 `CLIENT PAUSE 9000 ALL`을 걸고 `ServiceRegistry.Lookup`을 불렀다.

```text
lookup threw RedisTimeoutException after 5025 ms; is RedisException=False
```
*실행 출력(임시 프로브 `Probe paused`).*

`Lookup`의 `catch`는 `RedisException`과 `JsonException`만 잡으므로(31.3.4의 115행) 시간 초과는 **그대로 던져진다.** 부르는 쪽마다 결과가 갈린다.

| 읽고 쓰는 쪽 | Redis가 **죽었을 때** | Redis가 **멈췄을 때**(5초 넘게) | 근거 |
| --- | --- | --- | --- |
| Field·DBWorker·NPC의 `Announce` | 경고 로그. 서버는 계속 돈다 | **호스트가 멈춘다**(W1) | 25.4.2에서 재현. 이중화한 한 대만 멈춰도 같다(31.3.5, 직접 실행) |
| Gateway `FieldRouteDiscovery` | `Lookup`이 빈 목록. 표를 그대로 둔다 | `TryRefresh`가 모든 예외를 잡아 오류 로그. 표를 그대로 둔다 | 31.4.1, 코드 |
| Login `WorldChannelProvider` | 빈 목록 → **`InvalidWorld`**(아래) | 예외가 요청까지 올라간다 | 코드 도출(아래) |
| Login `ScalingWatcher` | 월드를 건너뛴다. 이전 판단이 `_latest`에 남는다 | `Evaluate`의 `try/catch`가 잡아 오류 로그 | 31.6.5, 코드 |

가장 눈여겨볼 곳이 Login이다. Gateway는 "등록소가 안 보이는 것"과 "Field가 없는 것"을 구분해서 표를 지킨다. Login의 `WorldChannelProvider`는 그 구분이 없다. 등록소를 읽지 못해 빈 목록이 나오면 `EnterAsync`의 76~80행이 "그 월드를 맡은 Field가 없다"로 판단해 `InvalidWorld`를 돌려준다(31.5.2). 등록소 Redis를 게임 Redis와 **분리한** 구성에서 등록소 Redis만 죽으면, Field도 Gateway도 멀쩡하고 게임 Redis도 살아 있는데 **로그인이 전부 `InvalidWorld`로 거절된다.** 기본 구성(등록소 = 게임 Redis)에서는 게임 Redis가 죽으면 어차피 로그인이 안 되므로 드러나지 않는 약점이다. 분리와 이중화의 이득이 Gateway에서는 실현되고 Login에서는 반대로 새 의존이 된다. 이 부분은 코드에서 도출했고 실제 서버로 재현하지는 않았다.

**등록소를 캐시하지 않는 선택의 대가**도 여기서 보인다(31.5.1). 등록소가 느려지면 `WorldList`와 `EnterField` 요청이 같이 느려진다. 위 실험의 5초가 그대로 로그인 응답 지연이 된다. 캐시를 두면 이 5초를 가릴 수 있지만 "Field를 띄웠는데 목록에 안 나온다"가 캐시 수명만큼 이어진다. 둘 다 이유가 있는 선택이고, 지금의 선택은 증설 즉시성이다.

### 31.9.3 라우트가 낡는다

라우트 표가 현실보다 늦게 따라가는 경우가 셋 있다.

**(1) 등록이 0개가 되면 표가 비워지지 않는다.** 31.4.1에서 의도로 보았던 `if (registrations.Count == 0) return;`의 부작용이다. [직접 실행] 31.9.4의 실험 끝부분에서 Field를 모두 죽이고 등록이 0개가 된 뒤에도 표를 계속 찍었다.

```text
16:45:24 table[3]: map1/ch1=ch31-field-a, map3/ch1=ch31-field-a, map4/ch1=ch31-field-a
16:45:40 final table count=3 (registry now has 0 registration(s))
```
*실행 출력(임시 프로브 `Probe route`, 31.11 실습 2). 16:45:12에 Field A·B를 모두 강제 종료했다. 16:45:24에 B의 등록이 먼저 사라져 A의 길만 남았고, 이후 A의 등록도 사라졌지만 표는 그대로였다.*

등록이 0개인데 표에는 **죽은 Field의 길 세 줄이 남아 있다.** 부작용은 둘이다. 하나, 링크 감시는 죽은 주소로 1초마다 재접속을 계속하고 `AllLinksConnected`가 영원히 거짓이라 Gateway의 readiness가 돌아오지 않는다. 둘, 마지막 Field를 일부러 내려도 같은 일이 생긴다. 표가 비워지지 않는다는 설계는 "등록소가 안 보이는 장애"를 견디려는 선택이지만, **"모든 Field가 정말 사라졌다"를 표현할 방법이 없다.** 이 둘을 구분하려면 조회가 "대답이 없다"와 "대답이 비었다"를 다르게 돌려줘야 한다. `Lookup`은 둘 다 빈 목록이다.

**(2) 종료 마무리가 시한에 잘리면 등록이 TTL 동안 남는다.** 25장의 교훈이다. 서비스 등록 해제는 종료 순서의 맨 뒤에 있어서, 다른 서비스가 종료 시한(30초)을 다 쓰면 등록 해제가 버려진다(25.3.4의 실험, 25.4.5의 교훈 3). 그러면 Gateway의 표가 죽은 Field를 최대 15초 가리킨다. (1)과 같은 효과가 시한만 다르다.

**(3) 낡은 주소에 다른 Field가 올라오는 경우는 링크 단계에서 막힌다.** 표의 줄이 같은 주소로 남아 있는데 그 주소에 다른 채널의 Field가 올라오면, 링크를 맺을 때 `FieldHello`의 채널·맵이 표와 달라 거절한다(31.4.3의 `ReceiveHelloAsync`). 이 검사가 없었다면 입장만 계속 거절되는 조용한 장애였을 것이다.

### 31.9.4 같은 채널을 둘이 주장한다

운영 실수로 가장 쉽게 생기는 경우다. `Field__ChannelId`를 복사해 붙이고 바꾸지 않았다. 코드는 이것을 두 방식으로 만난다. `ServiceId`가 **다르면** 등록이 둘이고 라우트 표가 둘 다 버린다. `ServiceId`까지 **같으면** 등록 키가 하나라 둘이 같은 키를 덮어쓴다.

**(1) `ServiceId`가 다른 경우.** [직접 실행] Field A(채널 1), B(채널 2)를 띄운 채 Gateway의 `FieldRouteDiscovery`와 `FieldRouteTable`을 그대로 돌려 1초마다 표를 찍고, 중간에 **채널 1을 주장하는 Field C**를 띄웠다가 껐다. 마지막에는 모두 껐다(31.11 실습 2).

![라우트 표의 변화. C가 등록하면 채널 1이 표에서 통째로 사라지고, C의 TTL이 만료돼야 돌아오며, 모든 Field를 끄면 등록이 비어도 표는 죽은 Field를 가리킨 채 남는다](../images/ch31-route-timeline.svg)

세 가지가 보인다. 첫째, **C가 등록한 순간 채널 1이 표에서 사라졌다.** 멀쩡하게 돌고 있던 A의 채널이 C 때문에 사라졌다. 둘째, 31.4.3에서 본 대로 표에서 줄이 빠지면 링크가 거두어지고 `CloseChannel`이 그 채널의 접속자를 전원 끊는다. 이 단계는 접속자를 붙이지 않은 프로브라서 **직접 보지 못했고 코드에서 도출한 것**이다. 셋째, C를 끈 뒤에도 채널 1이 돌아오기까지 **약 11초**가 걸렸다. C의 등록이 TTL로 사라질 때까지 두 주장이 겹쳐 있기 때문이다. 잘못 띄운 프로세스를 바로 지워도 사고는 약 11초 동안 이어진다.

**(2) `ServiceId`까지 같은 경우.** [직접 실행] 같은 `ServiceId`(`ch31-field-a`)와 같은 채널로 포트만 다른 Field를 한 대 더 띄우고 표를 35초 동안 찍었다.

```text
17:25:37 (둘째 프로세스를 띄운 시각)
17:25:38 Field routes changed. Count=3 ...
17:25:42 Field routes changed. Count=3 ...
17:25:43 Field routes changed. Count=3 ...
17:25:47 Field routes changed. Count=3 ...
17:25:48 Field routes changed. Count=3 ...
...
17:26:12 Field routes changed. Count=3 ...      (35초 동안 14번)
```
*실행 출력(임시 프로브 `Probe route`와 `start-fields -Only d`). 같은 키를 두 프로세스가 5초마다 번갈아 덮어써서 표가 계속 "바뀐 것"으로 읽혔다.*

표의 줄 수(3)는 그대로인데 **35초 동안 14번 바뀌었다.** 등록 키가 같아서 이중 주장으로 걸러지지 않고, 두 프로세스가 5초마다 번갈아 자기 주소를 덮어쓰는 것이다. `SameEndpoint`가 주소를 비교하므로 매번 "다른 프로세스가 올라왔다"로 보고 표를 교체한다. 링크 감시는 그때마다 링크를 끊고 다시 맺으니 코드에서 도출하면 **그 채널의 접속자는 몇 초마다 연결이 끊긴다.** `ServiceId`가 다를 때(1)는 채널이 사라지는 것이 눈에 띄지만, 같을 때는 로그의 "Field routes changed"가 반복되는 것 말고는 증상이 드러나지 않는다. 이름이 같다는 것은 같은 프로세스라는 가정이어서, 이 코드에는 그 가정을 어긴 것을 알려 주는 장치가 없다. 상용이라면 등록에 프로세스 고유 값(기동 시 만든 GUID)을 넣고 같은 `ServiceId`에 다른 값이 오면 경고하거나 거절할 것이다.

### 31.9.5 채널 쏠림

31.5.4에서 코드와 실행으로 본 것을 한 줄로 이어 쓴다. 기본 경로가 채널 1이라 신규 캐릭터가 모두 채널 1로 간다. 채널 1이 `Full`을 돌려줘도 합산 점유율은 낮으므로 증설 판단은 아무것도 말하지 않고(실행으로 확인), 새 채널도 입장에는 쓰이지 않는다. 채널 변경 요청(18장)이 있어 사람이 직접 옮길 수 있지만 서버가 빈 채널을 알려 주지는 않는다. **이 장에서 가장 눈에 띄는 설계 공백**이다. 상용에서는 가장 먼저 메울 곳이다.

### 31.9.6 증설 판단의 실패

판단기 자체의 허점이 모였다. 앞선 절들의 결과를 표로 모은다.

| 증상 | 원인 | 확인 |
| --- | --- | --- |
| 증설 판단이 나왔는데 실행되지 않는다 | `Latest`가 주기마다 덮어써지고 `ScaleOut`은 한 주기만 보인다. 실행 쪽이 15초 안에 읽지 못한다 | 직접 실행(31.6.7) |
| 같은 증설이 몇 분마다 되풀이된다 | 아무도 실행하지 않으면 쿨다운 뒤 같은 `ScaleOut ch2`가 다시 나온다. 실행 쪽이 멱등이 아니면 중복 프로세스가 뜬다 | 직접 실행(31.6.7), 스크립트 코드 도출 |
| 한 번의 점유율 상승에 Field가 여러 대 뜬다 | 한 Field가 여러 맵을 맡으면 맵마다 같은 판단이 나온다 | 직접 실행(31.6.5) |
| 채널 하나가 가득 찬 채 증설이 안 된다 | 합산 점유율만 본다 | 직접 실행(31.5.4) |
| Login을 재시작하면 판단이 초기화된다 | 표본 수와 쿨다운이 `ScalingAdvisor`의 메모리 사전에만 있다. 재시작 직후 쿨다운을 잊고 표본을 처음부터 센다 | 코드 도출(`_highSamples`, `_actedAt`) |
| Login이 여러 대면 판단이 여러 벌 나온다 | `ScalingWatcher` 주석은 "Login은 단일 프로세스"라고 가정하지만, `RedisStore`의 대기열 주석은 "로그인 서버가 여러 대이기 때문이다"라고 적는다. 두 가정이 맞지 않는다 | 코드 도출(`ScalingWatcher.cs:17-19`, `RedisStore.cs:157-158`) |
| `ScaleIn`이 실제로는 아무것도 못 한다 | 스크립트의 포트 공식이 `Start-Servers.ps1`과 달라 자기가 띄운 Field만 내린다 | 코드 도출(31.6.6) |

---

## 31.10 이 저장소가 단순화한 것, 못 한 것, 코드에서 찾은 약점

이 장의 코드도 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 전체 목록은 [production-gap](../../docs/production-gap.md)에 있고, 아래는 이 장을 쓰며 **직접 찾은 것**이다. 마지막 열은 확인 방법이다. "직접 실행"은 이 저장소의 코드를 그대로 돌려 본 것, "코드 확인"은 소스를 읽어 확인한 것, "도출"은 코드에서 논리로 끌어냈고 재현하지는 않았다는 뜻이다.

| # | 항목 | 현재 상태 | 상용이라면 | 확인 |
| --- | --- | --- | --- | --- |
| ① | **(고침, O9) 등록은 live이지 ready가 아니었다** | 처음에는 `ServiceHeartbeat`가 호스트 시작 즉시 등록했다. DBWorker가 없어 표를 못 읽는 Field도 등록소에 올라 있었고(31.3.3), Gateway는 등록만 보고 길을 냈다. **고쳤다**: 지금은 readiness 검사(`ready` 태그 전체)가 통과해야 등록하고, 1초 간격으로 다시 보며 준비가 풀리면(종료 시작 포함) 곧바로 거둔다. readiness 검사가 DI에 없으면 예전처럼 시작 즉시 올린다. Redis가 없어 실제 서버로는 확인하지 못했고 코드 변경과 빌드까지다 | 등록 레코드에 상태 칸을 두는 방법도 있다 | 직접 실행(고치기 전) |
| ② | **월드 정원과 Field 정원이 이어지지 않는다** | `ClientAccess:WorldCapacity`는 월드에 하나, `MaxCharacters`는 Field마다 따로다. 합이 맞는지 확인하는 코드가 없다(31.5.3) | 기동 때 `Σ MaxCharacters`와 비교하거나 정원을 등록소의 합으로 계산 | 코드 확인 |
| ③ | **채널 배정이 점유율을 보지 않는다** | 요청값, 저장된 `ChannelNum`, 첫 채널 순. `ChannelNum`은 쓰는 곳이 없어 사실상 늘 1. 합산 점유율만 보는 판단기와 합쳐 한 채널이 꽉 차도 증설이 없다(31.5.4, 31.9.5) | 가장 한산한 채널 추천·배정, 채널별 혼잡도 표시 | 직접 실행(판단기), 코드 확인 |
| ④ | **같은 (맵, 채널)을 둘이 주장하면 정상 쪽도 사라진다** | `ServiceId`가 다르면 둘 다 버려 멀쩡한 채널이 최대 11초 사라진다. `ServiceId`가 같으면 표가 35초에 14번 바뀐다(31.9.4) | 기동 GUID로 같은 이름의 이중 기동을 감지하고, 이중 주장은 먼저 등록한 쪽을 유지 | 직접 실행, 접속자 끊김은 도출 |
| ⑤ | **"대답 없음"과 "비었음"을 구분하지 못한다** | `Lookup`이 둘 다 빈 목록이다. 등록이 0개이면 표가 비워지지 않아 죽은 Field를 가리킨 채 남고 Gateway 준비가 영영 돌아오지 않는다(31.9.3) | 조회 결과에 "신뢰 가능 여부"를 담아 비워도 되는지 구분 | 직접 실행 |
| ⑥ | **이중화가 죽은 것과 멈춘 것을 구분하지 못한다** | 한 대가 죽으면 호출마다 약 5초 지연, 한 대가 멈추면 `Announce`가 `RedisTimeoutException`을 던져 Field가 내려간다(31.3.5, W1) | 병렬 호출·건강 상태 기억·`TimeoutException`까지 잡기 | 직접 실행 |
| ⑦ | **Login이 등록소를 읽지 못하면 로그인을 거절한다** | `WorldChannelProvider`가 빈 목록을 돌려주고 `EnterAsync`가 `InvalidWorld`로 거절한다. 등록소를 분리하면 새 의존이 된다(31.9.2). 조회를 캐시하지 않아 등록소 지연이 로그인 지연이 된다 | 마지막으로 읽은 목록을 짧게 보관하고 "읽기 실패"와 "채널 없음"을 구분 | 도출 |
| ⑧ | **증설 판단이 사건이고 멱등 보장이 없다** | `ScaleOut`은 한 주기만 `Latest`에 보이고(15초), 아무도 실행하지 않으면 쿨다운 뒤 되풀이된다. 실행 스크립트는 한 번 돌고 끝나며 이미 있는 채널인지 확인하지 않는다(31.6.7) | 필요한 채널 수를 상태로 내보내고 실행자가 수렴(reconcile)시킨다 | 직접 실행 |
| ⑨ | **판단이 프로세스 단위를 맵 단위로 읽는다** | 점유율의 분자는 프로세스 전체 인원이고, 한 Field가 맵 1·3·4를 맡으면 같은 판단이 맵마다 세 번 나온다(31.6.5) | 판단의 단위를 배치의 단위(Field 프로세스)와 맞춘다 | 직접 실행 |
| ⑩ | **판단기의 상태가 메모리에만 있고 Login이 단일 프로세스라는 가정이 있다** | 표본·쿨다운이 재시작에 사라지고, Login이 여러 대면 판단이 여러 벌이다. 대기열 쪽 주석은 "로그인 서버가 여러 대"를 전제한다(31.9.6) | 판단자를 하나로 정하는 lease, 상태의 외부 저장 | 도출 |
| ⑪ | **`Invoke-AutoScale.ps1`이 자기가 띄운 Field만 내린다** | 포트 공식(`25300 + 맵×10 + 채널`)이 `Start-Servers.ps1`과 다르다. `ScaleOut`한 Field는 맵 하나만 맡는다(31.6.6) | 등록소의 `HttpBaseUrl`로 내릴 대상을 찾고, 플랫폼이 포트를 준다 | 코드 확인, 실행은 도출 |
| ⑫ | **Field 한 대의 죽음이 Gateway 전체의 준비를 15초 내린다** | `AllLinksConnected`가 모든 라우트를 요구하고, 죽은 Field의 등록이 TTL 동안 남는다(31.9.1) | 링크가 끊긴 채널만 불량으로 표시하고 Gateway는 계속 받는다 | 도출 |
| ⑬ | **Gateway가 월드당 하나의 고정 주소다** | 클라이언트가 붙을 주소는 마스터 자료의 월드 표에서 온다. Gateway는 등록하지 않는다(31.5.4, 31.7.1) | 앞단 L4 부하 분산기 또는 등록소에서 고르는 주소 | 코드 확인 |
| ⑭ | **NPCServer는 맵을 나눠 맡지 않는다** | 먼저 뜬 서버가 맡을 수 있는 맵을 전부 가져간다(17.7.3) | 서버당 맡는 맵 수 상한과 균등 분배 | 17장에서 확인 |
| ⑮ | **자동 시험이 얇다** | 단위 시험은 `ScalingAdvisor`(7개)와 `FieldRouteTable`(5개)뿐이고 이 장의 `FieldRouteDiscovery`·`ServiceHeartbeat`·`WorldChannelProvider`·`ScalingWatcher`·`ServiceAddress`에는 직접 시험이 없다(`grep`으로 확인). 링크 감시(`FieldGameConnectionManager`)는 허용 목록 시험(`ForwardAllowlistTests`)만 있다. 종단 검사의 `ops/scaling`은 응답에 `worlds` 속성이 있는지만 본다(`EndToEndChecks/Program.cs:952-956`) | 가짜 시계와 가짜 등록소로 발견·판단 루프를 시험 | 코드 확인 |

### 문서와 코드가 어긋나는 곳

| # | 문서의 말 | 코드의 사실 |
| --- | --- | --- |
| A | scale-out 2.5절: "여러 대가 맵을 나눠 맡고, 한 대가 죽으면 그 맵만 남은 대가 가져간다" | lease 단위가 그것을 가능하게 할 뿐 균등 분배 코드는 없다(17.7.3) |
| B | [용어집](../appendix/a-glossary.md)의 route epoch: "오래된 라우트가 새 라우트를 덮지 못하게 하는 세대" | 라우트 표의 세대가 아니라 입장·전이마다 올라가는 번호이고, 하는 일은 같음 비교로 어긋난 패킷을 버리는 것이다(31.4.5, 27.3.10) |
| C | `EnterFieldService.cs:33-36`의 `channelId` 주석: "마지막에 있던 채널이 아직 열려 있으면 그곳" | `ChannelNum`을 쓰는 코드가 없어 늘 기본값이다(31.5.4). 또 그 `<param>` 주석은 `IsKnownWorld` 위에 붙어 있어 `EnterAsync`의 문서가 아니다 |
| D | [운영 런북](../../docs/operations-runbook.md) 8절: 허용 목록 밖에 복제본을 걸면 "기동이 실패한다" | 시작 검증은 복제본 목록을 보지 않고 읽으려는 첫 순간에 예외가 난다(30.4.6이 같은 지적) |
| E | `ServiceHeartbeat.StopAsync` 주석 "등록을 먼저 지운다" ↔ `AddServiceDiscovery` 주석 "가장 나중에 멈춘다" | 두 주석이 반대로 읽힌다. 25장의 실험에서 종료 시퀀스의 등록 해제는 맨 마지막이다(31.3.3) |
| F | `ScalingAdvisor` 주석: "판단을 순수 함수로 둔 이유는 그래야 시험할 수 있기 때문이다" | 계산은 시계와 입력만 받지만 클래스는 표본 수와 쿨다운 시각을 메모리 사전에 쥔 **상태 있는 객체**다. 시험이 가짜 시계를 쓰는 이유다 |
| G | `ScalingWatcher` 주석: 로그인 서버는 "단일 프로세스" | `RedisStore.cs:157-158`은 "로그인 서버가 여러 대이기 때문이다"를 전제로 대기열 Lua를 설계했다(31.9.6) |
| H | `ServiceRegistryConnections` 주석: "한 대가 죽어도 나머지로 계속 등록하고 조회한다" | 맞지만 호출마다 약 5초 지연되고, **멈춘** 엔드포인트는 호스트를 멈춘다(31.3.5) |
| I | [production-gap](../../docs/production-gap.md) 4.1절: "판단은 넷으로 막아 뒀다"(수위 두 개, 연속 3회, 쿨다운, 빈 채널만) | 코드 주석은 "규칙은 셋뿐"(차오르면 늘린다, 비면 줄인다, 방금 움직였으면 쉰다)이다. 세는 방식의 차이일 뿐 동작은 같다 |
| J | [성능 기준선](../../docs/performance-baseline.md) 9절의 복제 지연 기록과 [운영 런북](../../docs/operations-runbook.md) 8절의 p95 0.55ms | 이 장에서 다시 돌리자 p95 2.11ms, max 51.16ms였다(31.7.2). 꼬리 값은 실행마다 크게 다르다 |

### 상용과의 거리

세 가지 큰 차이가 있다. 모두 이 저장소가 일부러 하지 않은 것이고 `production-gap` 문서가 같은 이야기를 한다.

- **오토스케일 그룹과 오케스트레이터.** 상용에서는 클라우드의 자동 확장 그룹이나 쿠버네티스 같은 플랫폼이 "몇 대를, 어디에, 어떤 주소로" 띄우는 일을 맡는다. 이 저장소의 판단기는 그 입력(점유율과 필요한 채널 수)을 만드는 쪽으로는 쓸 수 있지만, `Invoke-AutoScale.ps1`의 포트 공식과 단일 머신 가정은 그대로 옮길 수 없다. 플랫폼이 서비스마다 주소를 주는 환경에서는 "등록소에 올릴 주소"를 플랫폼이 알려 주는 값(파드 주소 등)으로 바꿔야 한다.
- **서비스 디스커버리 전용 시스템과 서비스 메시.** Consul·etcd·쿠버네티스의 서비스 발견은 합의 기반의 일관된 목록, 건강 검사(ready 여부), 접속 정책을 한꺼번에 준다. 이 저장소는 "이미 있는 Redis"라는 이유로 자체 구현을 택했고 그 대가가 ①, ⑤, ⑥이다. 직접 만든 등록소를 계속 쓴다면 최소한 준비 상태와 "대답 없음"을 구분하는 것은 넣어야 한다.
- **지역 분산.** 이 저장소는 단일 리전을 전제로 하고 **앞으로도 넣지 않는다**고 적는다(`production-gap` 5절). 지역을 넘으면 등록소 하나·Redis 하나라는 가정, 지연 5초 시간 초과 같은 숫자, 월드당 고정 Gateway 주소가 모두 깨진다. 그것은 이 장의 확장이 아니라 다른 설계다.

---

## 31.11 직접 해 보기

이 실습은 **Field 두세 대와 Redis만** 띄운다. `Start-Servers.ps1`의 15프로세스 전체 구성은 쓰지 않는다. 포트와 PID 기록(`server-pids.json`)이 겹치는 데다 이 장의 대부분은 Field·등록소·Gateway와 Login의 **클래스**만 있으면 확인되기 때문이다. 각 실습 앞에 **[직접 실행]** 또는 **[코드에서 도출]**을 붙였다. 앞은 집필 중 이 저장소에서 실제로 돌려 본 것이고(2026-10-22, Windows 11, .NET SDK 10.0.400, Redis 7.4.1, PostgreSQL 18.6), 뒤는 코드에서 기대값을 읽어낸 것이다. 실행 환경의 일반 준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다.

### 실습 0. 준비

Redis 두 대를 띄운다(둘째는 실습 5에서 쓴다). 포트는 아무 번호나 된다. 단 Windows가 예약해 둔 범위(`netsh int ipv4 show excludedportrange protocol=tcp`)에 걸리면 `Permission denied`로 바인딩에 실패한다. 이 장을 쓰며 PostgreSQL 포트 55471이 그 범위(55446~55545)에 걸려 한 번 실패했다.

```powershell
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port 6396 --bind 127.0.0.1 --save '' --appendonly no --daemonize yes"
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port 6397 --bind 127.0.0.1 --save '' --appendonly no --daemonize yes"
dotnet build MMORPG.slnx -c Debug
```

Field를 최소 구성으로 띄우는 일회용 스크립트다. 이 저장소에 없다. 서버 간 키는 `Get-InternalKeyEnvironment.ps1`이 만들고, TLS 인증서는 `Start-Servers.ps1`을 한 번이라도 돌렸다면 `.local-data\certs\internal-dev.pfx`에 있다(없으면 `tools\local\New-DevCertificate.ps1`로 만든다). PowerShell 5.1은 BOM 없는 UTF-8 파일을 ANSI로 읽으므로 한글 주석이 있으면 **UTF-8 BOM으로 저장**하거나 주석을 지운다. 그리고 이 스크립트를 파이프나 `$(...)` 안에서 부르지 않는다. 숨은 자식 프로세스가 출력 핸들을 쥐고 있어 호출이 끝나지 않는다(이 장을 쓰며 겪었다).

```powershell
# 일회용 스크립트. 이 저장소에 없다. Field 한 대를 최소 구성으로 띄운다(DBWorker·Gateway·Login 없이 등록소 관찰용).
# 사용: .\start-field.ps1 -Id ch31-field-a -Channel 1 -Http 27391 -Tcp 27393
param(
    [Parameter(Mandatory = $true)][string]$Id,
    [Parameter(Mandatory = $true)][int]$Channel,
    [Parameter(Mandatory = $true)][int]$Http,
    [Parameter(Mandatory = $true)][int]$Tcp,
    [string]$Repo = "C:\github_edu\HandsOn_CSharp_MMORPG",
    [string]$Redis = "127.0.0.1:6396",          # 쉼표로 여러 대를 주면 등록소를 이중화한다
    [string]$LogDirectory = "$env:TEMP\ch31-logs"
)
$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $LogDirectory | Out-Null

# 서버 간 키는 기본 키 하나에서 유도한다(Start-Servers.ps1과 같은 방식). 값은 아무 긴 문자열이면 된다.
$keys = & "$Repo\tools\local\Get-InternalKeyEnvironment.ps1" -BaseKey "any-long-random-text-for-this-experiment"
# 서버 간 TLS 인증서. 없으면 tools\local\New-DevCertificate.ps1 -Path <경로> 로 먼저 만든다.
$pfx = "$Repo\.local-data\certs\internal-dev.pfx"
$thumbprint = (New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 ($pfx, "mmorpg-dev")).Thumbprint

$settings = @{
    "Urls"                              = "http://127.0.0.1:$Http"
    "ServiceIdentity__ServiceId"        = $Id
    "ServiceIdentity__InstanceName"     = $Id
    "Field__ChannelId"                  = "$Channel"
    "Field__GameTcpPort"                = "$Tcp"
    "Field__ServedMapIds__1"            = "3"        # 맵 1은 기본값, 3·4를 더해 로컬 배치와 맞춘다
    "Field__ServedMapIds__2"            = "4"
    "Field__Redis"                      = $Redis
    "Discovery__Redis"                  = $Redis
    "InternalTls__CertificatePath"      = $pfx
    "InternalTls__CertificatePassword"  = "mmorpg-dev"
    "InternalTls__Thumbprint"           = $thumbprint
}
foreach ($name in $keys.Keys) { $settings[$name] = $keys[$name] }
foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $settings[$name], "Process") }

$process = Start-Process -FilePath (Get-Command dotnet -CommandType Application).Source `
    -ArgumentList "$Repo\FieldServer\bin\Debug\net10.0\FieldServer.dll" -WorkingDirectory "$Repo\FieldServer" `
    -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput "$LogDirectory\$Id.out.log" -RedirectStandardError "$LogDirectory\$Id.err.log"
"$Id pid=$($process.Id)"
```
*이 저장소에 없는 일회용 코드*

DBWorker 없이 띄우면 Field는 카탈로그 읽기 실패 경고(약 30초)를 남기지만 등록은 즉시 된다. 이것이 31.3.3에서 본 "등록은 ready가 아니다"다.

등록소를 읽는 쪽을 보는 일회용 프로브다. `SharedDiscovery`·`GatewayServer`·`LoginServer`를 프로젝트 참조로 걸어 **저장소의 클래스를 그대로** 돌린다. 저장소 밖 폴더에 두고(중앙 패키지 관리를 피하려고 `ManagePackageVersionsCentrally=false`와 패키지 버전을 직접 적는다) `dotnet build -o <출력폴더>` 한 뒤 `dotnet <출력폴더>\Probe.dll <모드>`로 쓴다. 프로젝트 참조 빌드가 저장소의 `obj`를 건드리므로 다른 빌드와 겹치지 않을 때 돌린다.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="C:\github_edu\HandsOn_CSharp_MMORPG\GatewayServer\GatewayServer.csproj" />
    <ProjectReference Include="C:\github_edu\HandsOn_CSharp_MMORPG\SharedDiscovery\SharedDiscovery.csproj" />
    <ProjectReference Include="C:\github_edu\HandsOn_CSharp_MMORPG\LoginServer\LoginServer.csproj" />
    <PackageReference Include="StackExchange.Redis" Version="2.9.32" />
    <PackageReference Include="Microsoft.Extensions.Logging.Console" Version="10.0.8" />
  </ItemGroup>
</Project>
```

```csharp
// 일회용 프로브. 이 저장소에 없는 코드다. 사용법: dotnet Probe.dll <lookup|route|advisor|watcher|dual|paused> [인자]
using GatewayServer;
using GatewayServer.Field;
using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using LoginServer.Infrastructure.Discovery;
using Microsoft.Extensions.Logging;
using SharedDiscovery;
using StackExchange.Redis;

var mode = args.Length > 0 ? args[0] : "lookup";
var endpoints = Environment.GetEnvironmentVariable("PROBE_REDIS") ?? "127.0.0.1:6396"; // 쉼표로 여러 개
using var loggers = LoggerFactory.Create(b => b.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; }));

if (mode == "advisor") { RunAdvisor(); return; }

var first = ConfigurationOptions.Parse(endpoints.Split(',')[0]);
first.AbortOnConnectFail = false;
using var redis = ConnectionMultiplexer.Connect(first);
using var connections = ServiceRegistryConnections.Create(endpoints, redis, loggers.CreateLogger("discovery"));
var registry = new ServiceRegistry(connections, loggers.CreateLogger<ServiceRegistry>());

switch (mode)
{
    case "lookup": // 색인에는 남았는데 키가 없는 항목을 Lookup이 걷어내는지 본다
    {
        var index = () => string.Join(",", redis.GetDatabase().SetMembers("service-index:1:field").Select(v => v.ToString()).Order());
        Console.WriteLine($"index before: {index()}");
        foreach (var r in registry.Lookup(1, "field"))
            Console.WriteLine($"  {r.ServiceId} ch={r.ChannelId} maps=[{string.Join(",", r.MapIds)}] load={r.Characters}/{r.MaxCharacters}");
        Console.WriteLine($"index after:  {index()}");
        break;
    }
    case "route": // 진짜 FieldRouteDiscovery와 FieldRouteTable을 1초 주기로 돌리고 표가 바뀔 때만 찍는다
    {
        var table = new FieldRouteTable();
        var discovery = new FieldRouteDiscovery(new GatewayOptions { WorldId = 1, FieldDiscoveryIntervalSeconds = 1 }, table, registry, loggers.CreateLogger<FieldRouteDiscovery>());
        await discovery.StartAsync(CancellationToken.None);
        var last = "";
        for (var end = DateTime.UtcNow.AddSeconds(args.Length > 1 ? int.Parse(args[1]) : 60); DateTime.UtcNow < end; await Task.Delay(250))
        {
            var now = string.Join(", ", table.Routes.OrderBy(r => r.MapId).ThenBy(r => r.ChannelId).Select(r => $"map{r.MapId}/ch{r.ChannelId}={r.FieldInstanceName}"));
            if (now != last) Console.WriteLine($"{DateTime.Now:HH:mm:ss} table[{table.Routes.Count}]: {last = now}");
        }
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} final table={table.Routes.Count}, registry={registry.Lookup(1, "field").Count}");
        await discovery.StopAsync(CancellationToken.None);
        break;
    }
    case "watcher": // 진짜 ScalingWatcher를 1초 주기로 돌린다. 월드 7에 가짜 Field 등록을 올려 점유율을 85%로 유지한다
    {
        var maps = args.Length > 1 ? args[1].Split(',').Select(int.Parse).ToArray() : [1]; // 예: 1,3,4
        var policy = new ScalingPolicy { SamplesToAct = 3, CooldownSeconds = 6, IntervalSeconds = 1 };
        var watcher = new ScalingWatcher(registry, new FakeMaster(7), policy, TimeProvider.System, loggers.CreateLogger<ScalingWatcher>());
        var fake = new ServiceRegistration { Role = "field", ServiceId = "probe-field", WorldId = 7, ChannelId = 1, MapIds = maps,
            HttpBaseUrl = "http://127.0.0.1:1/", TcpHost = "127.0.0.1", TcpPort = 1, Characters = 170, MaxCharacters = 200 };
        registry.Announce(fake);
        await watcher.StartAsync(CancellationToken.None);
        var last = "";
        for (var end = DateTime.UtcNow.AddSeconds(14); DateTime.UtcNow < end; await Task.Delay(100))
        {
            registry.Announce(fake);
            var text = watcher.Latest.TryGetValue(7, out var list) ? string.Join(" ; ", list.OrderBy(d => d.MapId).Select(d => $"map{d.MapId}:{d.Action}")) : "(none yet)";
            if (text != last) Console.WriteLine($"{DateTime.Now:HH:mm:ss.f} {last = text}");
        }
        await watcher.StopAsync(CancellationToken.None);
        registry.Withdraw(fake);
        break;
    }
    case "dual": // PROBE_REDIS="a,b" 로 두 대를 등록소로 쓰고, 한 대를 죽이거나 CLIENT PAUSE 한 채 호출 시간과 예외를 본다
    case "paused": // 한 대짜리에서 CLIENT PAUSE 한 채 Lookup 이 무엇을 던지는지 본다
    {
        var fake = new ServiceRegistration { Role = "field", ServiceId = "probe-dual", WorldId = 8, ChannelId = 1, MapIds = [1],
            HttpBaseUrl = "http://127.0.0.1:1/", TcpHost = "127.0.0.1", TcpPort = 1 };
        for (var i = 0; i < 6; i++, await Task.Delay(2000))
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (mode == "dual") registry.Announce(fake);
                var found = registry.Lookup(8, "field");
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} ok {watch.ElapsedMilliseconds} ms, {found.Count} registration(s)");
            }
            catch (Exception e)
            {
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} {e.GetType().Name} after {watch.ElapsedMilliseconds} ms, is RedisException={e is RedisException}");
            }
        }
        break;
    }
}

// 가짜 시계로 15초 간격 표본 37개를 ScalingAdvisor에 넣는다. 채널 1·2의 인원은 시나리오가 정한 값이다.
static void RunAdvisor()
{
    var clock = new ManualClock(DateTimeOffset.Parse("2026-10-22T20:00:00Z"));
    var advisor = new ScalingAdvisor(new ScalingPolicy { CooldownSeconds = int.Parse(Environment.GetEnvironmentVariable("PROBE_COOLDOWN") ?? "300") }, clock);
    var script = new List<(int Ch1, int? Ch2)>();
    script.AddRange(new[] { 100, 150, 165, 170, 175, 178, 178 }.Select(c => (c, (int?)null)));    // 저녁 접속 몰림, 채널 1만 있다
    script.AddRange(Enumerable.Repeat((120, (int?)60), 4));                                       // 채널 2가 열려 사람이 나뉜다
    script.AddRange(Enumerable.Repeat((150, (int?)80), 18));                                      // 쿨다운이 끝나기를 기다리는 동안
    script.AddRange(new[] { 60, 30, 15, 10 }.Select(c => (c, (int?)(c / 4))));                    // 밤이 되어 빠져나간다
    script.AddRange(new[] { 8, 6, 5, 5 }.Select(c => (c, (int?)0)));                              // 채널 2가 비었다
    for (var tick = 0; tick < script.Count; tick++, clock.Advance(TimeSpan.FromSeconds(15)))
    {
        var (ch1, ch2) = script[tick];
        var loads = new List<ChannelLoad> { new(1, 1, "field-ch1", ch1, 200) };
        if (ch2 is not null) loads.Add(new(1, 2, "field-ch2", ch2.Value, 200));
        var d = advisor.Evaluate(1, loads);
        Console.WriteLine($"{tick + 1,3} t={tick * 15,3}s ch1={ch1,3} ch2={ch2?.ToString() ?? "-",3} {d.Action}{(d.Action == ScalingAction.None ? "" : " ch" + d.ChannelId)} | {d.Reason}");
    }
}

sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

sealed class FakeMaster(int worldId) : IMasterDataProvider
{
    private MasterWorldData World => new() { WorldId = worldId, WorldName = "probe", GateWayIp = "127.0.0.1", GateWayPort = "1" };
    public MasterWorldData GetWorldInfo(int id) => World;
    public bool TryGetWorldInfo(int id, out MasterWorldData world) { world = World; return true; }
    public IReadOnlyCollection<MasterWorldData> GetWorlds() => [World];
    public MasterCharacterInfo GetCharacterData(int code) => throw new NotSupportedException();
    public ErrorCode ValidateCharacterLook(CreateCharacterInfo character) => throw new NotSupportedException();
    public bool TryGetCharacterCreationDefaults(out CharacterCreationDefaults defaults) => throw new NotSupportedException();
}
```
*이 저장소에 없는 일회용 코드*

### 실습 1. Field 두 대의 등록과 강제 종료 — [직접 실행]

```powershell
.\start-field.ps1 -Id ch31-field-a -Channel 1 -Http 27391 -Tcp 27393
.\start-field.ps1 -Id ch31-field-b -Channel 2 -Http 27392 -Tcp 27394
# 10초쯤 뒤, 등록소를 본다 (redis-cli는 WSL 안에 있다)
wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6396 keys 'service*'"
wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6396 get service:1:field:ch31-field-a"
wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6396 pttl service:1:field:ch31-field-a"   # 5초마다 15000 가까이로 되돌아간다
```

관찰한 값은 이렇다. 키는 `service:1:field:ch31-field-a`, `service:1:field:ch31-field-b`, `service-index:1:field` 셋이고, 값은 31.3.1의 JSON이다. `pttl`을 1초마다 찍으면 15,000에서 줄다가 5초 만에 다시 15,000 가까이로 올라가는 톱니가 보인다(31.9.1의 그림). 이제 B를 강제 종료한다. 스크립트가 알려 준 PID로 `Stop-Process -Id <PID> -Force`를 한다.

```powershell
Stop-Process -Id <ch31-field-b의 PID> -Force
# 1초마다 b의 pttl과 색인의 멤버 수를 본다
wsl -d Ubuntu-24.04 -- bash -lc 'for i in $(seq 1 20); do redis-cli -p 6396 pttl service:1:field:ch31-field-b; redis-cli -p 6396 scard service-index:1:field; sleep 1; done'
dotnet <출력폴더>\Probe.dll lookup
```

내 실행에서 B의 `pttl`은 마지막 박동(16:42:24, 14,082ms) 뒤 곧게 줄어 16:42:38에 `-2`(키 없음)가 됐다. 강제 종료는 16:42:26경이었다. 색인의 멤버 수는 `2`로 남았고, `Probe lookup`이 `index before: ch31-field-a,ch31-field-b`를 찍은 뒤 `index after: ch31-field-a`로 줄였다(31.3.4). **예상해 볼 것**: B를 종료한 시각이 마지막 박동 직후와 직전일 때 키가 사라지는 시각은 각각 언제인가. 답: 최대 15초 뒤와 최소 10초 뒤다.

### 실습 2. 라우트 표가 따라오는 모습 — [직접 실행]

실습 1의 Field A와 B를 띄운 상태에서 `route` 모드를 돌린다. 표가 바뀔 때만 찍는다.

```powershell
dotnet <출력폴더>\Probe.dll route 110
# 다른 창에서, 이 순서로 한다
.\start-field.ps1 -Id ch31-field-c -Channel 1 -Http 27395 -Tcp 27396    # 채널 1을 둘이 주장한다 (c)
Stop-Process -Id <c의 PID> -Force
Stop-Process -Id <a의 PID>, <b의 PID> -Force
```

내 실행(시작 16:43:55 기준)에서 표는 다음 순서로 바뀌었다. 각 시각은 Field를 띄우고 끈 뒤 프로브가 처음 보고한 시각이다.

| 시각 | 사건 | 표 |
| --- | --- | --- |
| 16:43:55 | 프로브 시작 | map1·3·4/ch1 = A |
| 16:44:03 | B 기동(16:44:02) | + map1·3·4/ch2 = B |
| 16:44:23 | **C 기동**(16:44:22, 채널 1을 주장) | **ch1이 사라지고 ch2만 남음** |
| 16:44:58 | C 강제 종료(16:44:47) 후 TTL 만료 | ch1 복귀 |
| 16:45:24 | A·B 강제 종료(16:45:12), B의 TTL 만료 | ch1(A)만 남음 |
| 16:45:40 | 프로브 종료 시점, 등록 0개 | **표는 여전히 A의 길 3줄** |

그림으로 정리한 것이 31.9.4의 그래프다. 이어서 **같은 `ServiceId`로 포트만 다른 Field**를 띄워 본다. 스크립트 호출에서 `-Id ch31-field-a`와 `-Http 27397 -Tcp 27398`을 주고 `route` 모드를 35초 동안 보면 "Field routes changed"가 14번 찍힌다(31.9.4 (2)). 끝나면 띄운 Field를 모두 종료한다.

### 실습 3. `ScalingAdvisor`의 판단 시뮬레이션과 단위 시험 — [직접 실행]

서버 없이 돈다.

```powershell
dotnet <출력폴더>\Probe.dll advisor
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~ScalingAdvisorTests|FullyQualifiedName~FieldRouteTableTests"
```

`advisor` 모드는 31.6.4의 표를 그대로 낸다. 5번째 줄(60초)이 `ScaleOut ch2`, 34번째 줄(495초)이 `ScaleIn ch2`다. 단위 시험은 12개가 통과했다(`ScalingAdvisorTests` 7개와 `FieldRouteTableTests` 5개, 이 장의 실행은 이미 빌드한 산출물을 `--no-build`로 돌렸다). 시험 이름이 곧 약속이다. `한_번_차올랐다고_늘리지_않는다`, `움직인_직후에는_쉰다`, `비어_있는_채널만_내린다`, `같은_맵과_채널을_둘이_주장하면_둘_다_버린다`.

변형 둘을 해 본다. 하나, 시나리오를 **채널 1이 200/200, 채널 2가 0/200**으로 바꿔 네 번 넣어 본다(`Evaluate(1, [new ChannelLoad(1, 1, "a", 200, 200), new ChannelLoad(1, 2, "b", 0, 200)])`). [직접 실행] 네 번 모두 `None | 200/400 (50%) is within the watermarks`가 나왔다(31.5.4). 둘, 환경 변수 `PROBE_COOLDOWN=30`으로 쿨다운을 줄여 `advisor`를 다시 돌린다. **예상해 볼 것**: 두 번째 `ScaleOut`이 나오는가. 답: 나오지 않는다. [직접 실행] 75초(tick 6)는 아직 쿨다운(15초 경과)이고 90초(tick 7)부터 표본을 다시 세지만, 90초의 89%는 높은 표본 1이고 105초에 45%로 내려가 0으로 돌아가기 때문이다. 쿨다운 중의 점유율은 세지 않고, 끝난 뒤에는 세 번을 처음부터 채워야 한다.

### 실습 4. 진짜 `ScalingWatcher`: 사건 하나가 한 주기만 보인다 — [직접 실행]

등록소를 이중화하지 않은 Redis 한 대(6396)에서 `watcher` 모드를 돌린다. 모드는 월드 7에 가짜 Field 등록을 올려 점유율을 85%로 유지하고, 진짜 `ScalingWatcher`를 주기 1초·쿨다운 6초로 돌려 `Latest`가 바뀔 때만 찍는다.

```powershell
dotnet <출력폴더>\Probe.dll watcher        # 맵 1 하나를 맡은 Field
dotnet <출력폴더>\Probe.dll watcher 1,3,4  # 맵 1·3·4를 맡은 Field
```

맵 하나일 때는 `ScaleOut`이 약 3초에 한 주기(약 1초) 동안만 보이고, 쿨다운 6초 뒤에 같은 `ScaleOut`이 다시 나온다(31.6.7). `1,3,4`에서는 `map1:ScaleOut ; map3:ScaleOut ; map4:ScaleOut`가 한 번에 나온다(31.6.5). **생각해 볼 것**: 운영 API를 20초마다 읽는 스케줄러가 있다면 기본 설정(주기 15초)에서 증설 판단을 반드시 볼 수 있는가. 답: 아니다. 판단은 한 주기(15초)만 보이고, 읽는 시각 사이에 그 창이 통째로 들어가면 놓친다. 두 주기의 위상에 달려 있다.

### 실습 5. 등록소 이중화: 죽은 것과 멈춘 것 — [직접 실행]

Redis 두 대(6396, 6397)를 등록소로 쓴다. 먼저 한 대를 죽인다.

```powershell
$env:PROBE_REDIS = "127.0.0.1:6396,127.0.0.1:6397"
dotnet <출력폴더>\Probe.dll dual            # 둘 다 살아 있으면 4~50ms
wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6396 shutdown nosave"   # 다른 창에서
dotnet <출력폴더>\Probe.dll dual            # 6396이 죽은 상태
```

죽인 뒤에는 호출마다 `announce`와 `lookup`이 각각 약 5초(5,0xx ms)가 걸렸고 결과는 늘 1이었다(31.3.5). 이제 6396을 되살리고 이번에는 **멈춘** 쪽을 만든다.

```powershell
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port 6396 --bind 127.0.0.1 --save '' --appendonly no --daemonize yes"
dotnet <출력폴더>\Probe.dll dual            # 첫 호출은 정상
wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6397 client pause 9000 all"   # 프로브가 도는 동안 다른 창에서
```

내 실행에서 멈춘 동안의 호출은 `RedisTimeoutException after 5021 ms, is RedisException=False`였다(`Announce`가 던졌다). 한 대짜리에서 `PROBE_REDIS`를 하나만 주고 `paused` 모드로 같은 일을 하면 `Lookup`이 `RedisTimeoutException after 5025 ms`를 던진다(31.9.2). 두 결과가 같은 코드의 같은 허점(`RedisException`만 잡는 `catch`)을 가리킨다.

### 실습 6. 읽기 복제 훈련 — [직접 실행]

```powershell
.\tools\ops\Invoke-ReadReplicaDrill.ps1 -PostgreSqlBin "C:\WorkingDev\postgresql-18.6\pgsql\bin" -PrimaryPort 55600 -StandbyPort 55601
```

PostgreSQL 무설치판 경로는 환경마다 다르다(`MMORPG_POSTGRESQL_BIN` 환경 변수로도 준다). 내 실행의 결론 줄은 이랬다. `복제 지연: p50=0.44ms p95=2.11ms max=51.16ms`, `쓰고 바로 읽기: 재생을 멈춘 동안 방금 쓴 행이 복제본에 '없음'으로 보였고, 재생을 풀자 따라잡았다`, `기획 자료 질의: 원본 100 행 = 복제본 100 행`. 이 스크립트는 `.local-data` 안의 `p05-primary`·`p05-standby` 디렉터리를 지우고 다시 만든다. 다른 곳에서 같은 훈련이 돌고 있지 않을 때 실행한다.

### 실습 7. 채널 변경 종단 검사 — [코드에서 도출, 실행하지 않음]

전체 구성(`Start-Servers.ps1`, 15프로세스)이 떠 있어야 한다. 이 장의 집필 환경은 같은 머신에서 다른 서버가 포트를 쓰고 있어 **실행하지 않았다.** 코드에서 읽은 기대값만 적는다.

```powershell
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
.\tools\local\Start-Servers.ps1 -SkipChecks
.\tools\local\Invoke-EndToEndChecks.ps1
```

`EndToEndChecks`에서 채널과 관련된 두 검사가 있다. `VerifyChannelSelectionAsync`(`tests/EndToEndChecks/Program.cs:391-418`)는 월드 목록의 채널마다 입장해 응답의 채널이 요청과 같은지, 열려 있지 않은 채널(`최대 번호 + 7`)이 거절되는지를 본다. 통과하면 `Channel selection check passed for channels [1, 2].`를 찍는다(417행). `VerifyInGameChannelChangeAsync`(218~246행)는 채널 1로 입장해 없는 채널 변경을 거절당하고, 채널 2로 바꾸고 `MapChanged`가 같은 맵(1)·새 채널(2)로 오는지 확인한 뒤 `In-game channel change check passed (1 -> 2).`를 찍는다(245행). 입장 응답의 채널이 요청과 같다는 것이 곧 Gateway가 그 채널의 Field로 라우팅했다는 증거인 이유는, Field가 자기 채널이 아닌 입장을 `WorldOrChannelMismatch`로 거절하기 때문이다(31.5.4).

### 도전 과제

1. `Lookup`이 "대답이 없다"(예외)와 "대답이 비었다"(등록 0개)를 다르게 돌려주도록 고치고, `FieldRouteDiscovery.Refresh`가 두 경우를 다르게 다루게 하라. 등록이 정말 0개일 때 표를 비우는 정책은 어떤 위험을 새로 만드는가. `route` 모드로 확인해 보라.
2. `ServiceRegistration`에 프로세스 기동 때 만든 GUID를 넣고, 같은 `ServiceId`에 다른 GUID가 오면 로그로 경고하거나 나중 것을 거절해 보라. 31.9.4 (2)의 14번 변경이 사라지는지 `route` 모드로 확인하라.
3. `Announce`와 `Lookup`의 `catch`를 `RedisException or TimeoutException`으로 넓힌 뒤 실습 5의 `client pause` 실험을 다시 해 보라. Field가 내려가지 않을 때 `ServiceHeartbeat`의 TTL 여유(15초)가 시간 초과 5초와 만나 어떻게 줄어드는지 계산하라. (이 장은 코드를 고치지 않았다.)
4. `EnterAsync`의 `channelId == 0` 갈래에서 등록소의 `Characters/MaxCharacters`로 가장 한산한 채널을 고르게 해 보라. 같은 순간에 100명이 들어올 때 모두 같은 채널로 몰리지 않게 하려면 무엇이 필요한가(예약 카운터, 무작위)? 단위 시험으로 쏠림을 재 보라.
5. `Invoke-AutoScale.ps1`이 내릴 대상의 주소를 등록소의 `HttpBaseUrl`에서 읽도록 바꾸고(포트 공식 제거), 이미 같은 채널이 등록돼 있으면 `ScaleOut`을 건너뛰게(멱등) 만들어 보라.

---

## 31.12 정리와 다음 장 연결

- 이 저장소는 "하나로 박혀 있던 것" 넷을 풀었다. 열쇠를 **`(맵, 채널)`**로 바꿔 같은 맵의 Field를 여럿 두고, Field 주소를 설정이 아닌 **Redis 등록소**(15초 TTL, 5초 박동)로 옮겼으며, NPCServer의 lease를 맵 단위로 나누고(17장), 입장에 정원과 대기열을 달았다. 그 결과 Gateway 재시작 없이 Field를 붙였다 뗄 수 있다.
- Gateway의 라우트 표는 등록소를 3초마다 읽어 **통째로 갈아 끼운다.** 같은 `(맵, 채널)`을 둘이 주장하면 **둘 다 버리고**(정상 쪽도 사라진다), 등록이 0개이면 표를 **비우지 않는다.** 표에서 줄이 빠지면 링크가 거두어지고 그 채널의 접속자는 전원 끊긴다. route epoch는 표의 세대가 아니라 입장의 세대다.
- 채널은 사람이 고르거나 "첫 채널"이다. **점유율은 채널 배정에 쓰이지 않고**, `ChannelNum`은 기록되지 않아 사실상 늘 1이다. 합산 점유율만 보는 증설 판단은 채널 하나가 꽉 찬 상태를 보지 못한다.
- 증설 판단(`ScalingAdvisor`)은 **연속 3회, 고·저수위 분리, 300초 쿨다운, 빈 채널만 내린다**로 떨림을 막는다. 판단과 실행을 나눠 실행은 오케스트레이터의 몫이다. 단 판단은 한 주기만 보이는 **사건**이고 실행 스크립트는 멱등이 아니며 자기가 띄운 Field만 내린다.
- 단일 Redis는 여전히 SPOF다. **등록소만** 이중화할 수 있고(자료가 작고 멱등하고 TTL로 낫기 때문이다), 그 이중화도 **죽은 Redis에만** 듣고 멈춘 Redis에는 듣지 않는다. 캐릭터 단위 샤딩은 문서(`character-sharding-scope.md`)로 범위만 정했다. 벽이 DB가 아니고, 샤딩이 데려오는 분산 트랜잭션(거래·파티 보상)이 더 큰 일이기 때문이다.
- 이 장의 실행은 Field와 등록소, 그리고 Gateway·Login의 클래스를 그대로 돌린 것이다. 접속자가 실제로 끊기는 모습과 15프로세스 종단 검사는 **직접 확인하지 못했다.**

다음은 **[32장 관측: 로그·메트릭·추적·게임 로그](ch32-observability.md)**다. 이 장의 장애 신호가 어디에 어떻게 나타나는지 이어 본다. 예를 들어 Gateway의 링크 게이지(`(맵, 채널)` 태그, 0이 장애), `Field routes changed` 로그가 반복되는 것(31.9.4의 신호), `ForwardDropped` 계기(route epoch가 어긋난 패킷), `ScalingWatcher`의 경고 로그와 `/ops/scaling`. 이 장의 약점 목록 중 많은 것이 "증상이 눈에 띄지 않는다"는 공통점이 있었다. 보이지 않는 것은 고칠 수 없으므로 다음 장이 그 이야기를 한다.

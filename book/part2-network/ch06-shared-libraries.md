# 6장 공통 라이브러리 지도

> 이 장은 지금까지 "SharedProtocol에 있다", "SharedObservability가 붙인다"처럼 한 줄로 지나간 **공통 라이브러리 다섯 개**를 한자리에 모아 정리한다. 솔루션에 프로젝트가 몇 개 있고 서로 누구를 참조하는지, 라이브러리마다 무엇을 맡고 무엇을 맡지 않는지, 여섯 서버의 `Program.cs`가 그것을 어떤 순서로 붙이는지, 빌드가 무엇을 막고 무엇을 막지 못하는지를 실제 `.csproj`에서 뽑은 숫자로 확인한다. 이 장은 2부의 마지막이며, 이 장을 읽고 나면 뒤의 모든 장이 가리키는 `Shared*` 프로젝트가 **어디에 있고 왜 거기에 있는지** 지도처럼 펴 볼 수 있다. 새 코드를 어디에 둘지 판단하는 방법도 이 장에서 다룬다.

**먼저 알고 오면 좋은 것**: C# 프로젝트(`.csproj`)가 어셈블리(`.dll`) 하나를 만든다는 것, `dotnet build`가 하는 일, 서버가 여러 종류로 나뉜다는 것([3장](../part1-start/ch03-architecture.md)), 패킷이 어떻게 생겼는지([4장](ch04-packets.md)). 이 장은 연결·암호화를 다루는 [5장](ch05-connection-crypto.md)과 같은 2부에 있지만 5장을 읽지 않아도 이해된다. 3장은 아직 쓰이지 않았으므로 그 링크는 완성된 뒤에 이어지고, 5장은 집필 중이라 링크만 걸었다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 이 저장소의 프로젝트 22개가 서로 어떤 방향으로 참조하는지, 그 방향을 규칙 네 줄로 말하고 그 규칙이 **지금 지켜지는지 스크립트로 확인하는** 방법.
2. Shared 다섯 개가 각각 무엇을 맡는지, 어느 서버가 어느 것을 쓰는지, 한 라이브러리에 코드를 더할 때 누가 영향을 받는지.
3. 여섯 서버의 `Program.cs`가 공통 라이브러리를 붙이는 순서와 그 순서가 의미를 갖는 이유, 그리고 새 코드를 "어느 프로젝트에 둘 것인가"를 정하는 체크리스트.

---

## 6.1 이 장에서 풀 문제

서버 프로그램을 여러 개 만들기 시작하면 곧 같은 질문이 나온다. **"두 서버가 같은 코드를 쓰고 싶다. 어디에 두나?"** 가장 쉬운 답은 복사다. 복사는 빠르고, 한 서버의 사정을 다른 서버에 알릴 필요가 없다. 그러나 복사한 코드는 시간이 지나면 서로 달라진다. 한쪽 버그만 고쳐지고, 한쪽에만 새 필드가 생긴다. 패킷 형식처럼 **양쪽이 똑같이 알아야 하는** 것이 어긋나면 서버 두 대가 말이 통하지 않는다.

다음으로 쉬운 답은 "그럼 전부 공통 라이브러리에 넣자"다. 이쪽도 비용이 있다. 공통 라이브러리를 고치면 그것을 쓰는 **모든 서버가 다시 만들어지고 다시 배포**되어야 한다. 한 서버만 쓰는 코드까지 공통에 들어가면 라이브러리는 점점 커지고, 어느 서버가 무엇에 기대는지 아무도 모르게 된다. 서버 하나가 다른 서버의 프로젝트를 직접 참조하기 시작하면 서버끼리 얽혀 따로 배포할 수 없게 된다.

그래서 서버를 여럿 두는 프로젝트는 다음 질문에 답을 정해 두어야 한다.

- **누가 누구를 참조해도 되는가?** 참조의 방향 규칙이다. 순환이 생기면 빌드가 아예 안 된다.
- **무엇을 공통으로 두고 무엇을 각자 두는가?** 공통에 넣을 기준이다.
- **공통 코드를 바꾸면 무엇이 영향을 받는가?** 재빌드·재배포·호환성의 비용이다.
- **외부 패키지의 버전은 누가 정하는가?** 서버마다 다른 버전을 쓰면 같은 라이브러리가 서버마다 다르게 동작한다.
- **서버를 하나 더 만들면 무엇을 붙여야 하는가?** 로그·헬스·종료 같은 공통 기능을 서버마다 처음부터 다시 쓰지 않으려면 붙이는 방법이 정해져 있어야 한다.
- **이 규칙이 지켜지고 있는지 누가 확인하는가?** 규칙이 글로만 있으면 어느 날 조용히 깨진다.

앞 장들은 이 질문의 답을 이미 **사용**했다. 4장은 패킷 형식이 `SharedProtocol`에 있다고 했고([4.2.4절](ch04-packets.md#424-패킷이-지나는-층)의 그림 속 `PacketReceiveFilter`가 그 안에 있다), 30장은 DB 접근 경계가 문서가 아니라 프로젝트 참조로 강제된다고 했다([30.2.2절](../part7-operations/ch30-db-layer-migration.md#3022-접근-경계는-문서가-아니라-프로젝트-참조로-강제된다)). 32장은 여섯 서버가 Serilog와 OpenTelemetry를 직접 참조하지 않고 `SharedObservability`만 참조한다고 했다([32.2.2절](../part7-operations/ch32-observability.md#3222-공통-프로젝트-sharedobservability)). 이 장은 그 장들의 내용을 되풀이하지 않고 **그 모든 것을 한 장의 지도 위에 놓는다.** 라이브러리 안쪽의 동작은 각 장으로 보내고, 이 장은 **경계와 연결**만 본다.

> **앞 장 요약 (4·30·32장)**: 모든 패킷은 6바이트 헤더로 시작하며 그 형식과 호환성 규칙이 `SharedProtocol`에 있다(4장). `SharedPersistence`를 참조하는 서버 프로젝트는 LoginServer와 DBWorkerServer 둘뿐이고, 그래서 Field나 Gateway는 DB를 직접 열 수 없다(30장). `SharedObservability`는 파일 열 개로 로그·메트릭·추적·헬스·drain·게임 로그 전송을 맡고 서버마다 `Program.cs`에서 확장 메서드로 붙인다(32장). 이 장의 파일 수·참조 관계는 `.csproj`에서 직접 확인한 값이며, 위 세 장의 서술과 일치한다.

---

## 6.2 큰 그림

### 6.2.1 솔루션 한눈에: 22개 프로젝트

저장소에는 `.csproj`가 22개 있다. 역할로 나누면 다음과 같다.

| 구분 | 프로젝트 | 하는 일 | `MMORPG.slnx` |
| --- | --- | --- | :-: |
| 서버 6 | `LoginServer` | HTTP 공개 진입점: 계정·월드·캐릭터 API (7·8장) | 포함 |
| | `GatewayServer` | TCP 공개 진입점: 접속·인증·Field 라우팅 (10·11장) | 포함 |
| | `FieldServer` | 맵·채널 단위 50ms 권위 루프 (12장~) | 포함 |
| | `NPCServer` | Field가 맡지 않은 맵의 NPC (17장) | 포함 |
| | `DBWorkerServer` | 월드별 DB 접근 전담 (30장) | 포함 |
| | `CharacterInfoServer` | 월드를 가로지르는 캐릭터 조회 중계 (8장) | 포함 |
| Shared 5 | `SharedProtocol` `SharedWorld` `SharedPersistence` `SharedDiscovery` `SharedObservability` | 이 장의 주인공 | 포함 |
| tools 4 | `DatabaseMigrator` `DatabaseSetup` `DataPipeline` `DatabaseBackup` | 마이그레이션·초기 설정·기획 자료 반영·백업 (30·33장) | 포함 |
| tests 5 | `UnitTests` `ImplementationChecks` `EndToEndChecks` `LoadClient` `Benchmarks` | 검증 (35장) | 포함 |
| 클라이언트 2 | `TestClient` `AssetGen` | MonoGame 테스트 클라이언트와 SVG→PNG 도구 (Windows 전용) | **제외** |

서버 중 다섯은 ASP.NET Core 웹 호스트(`Microsoft.NET.Sdk.Web`)이고, `GatewayServer`만 일반 콘솔 프로젝트(`Microsoft.NET.Sdk` + `OutputType=Exe`)다. Gateway는 클라이언트 TCP를 SuperSocketLite로 받는 서버라 웹 호스트가 아니다. 이 차이가 6.3.4절 호스트 구성에서 다시 나온다.

솔루션 파일을 보자. 확장자가 `.slnx`인 것은 XML 형식의 새 솔루션 파일이다.

```xml
<!--
  저장소 전체 솔루션. `dotnet build MMORPG.slnx` 한 번으로 서버·공용 라이브러리·테스트·도구를 모두 빌드한다.

  TestClient/TestClient.csproj 와 TestClient/tools/AssetGen/AssetGen.csproj 는 일부러 뺐다.
  둘 다 Windows 전용이라 Linux CI 러너에서 빌드되지 않는다.
    - TestClient: net10.0-windows + WinForms + MonoGame.Framework.WindowsDX.
      게다가 Content/GameFont.spritefont 가 시스템 폰트 "Malgun Gothic" 을 요구해서
      한글 폰트가 없는 Windows 러너에서도 MGCB 콘텐츠 빌드가 실패한다.
    - AssetGen: SkiaSharp.NativeAssets.Win32 를 쓰는 Windows 전용 SVG->PNG 도구다.
  이 둘은 tools/local/Run-Checks.ps1 의 Windows 전용 단계가 계속 빌드한다.
-->
<Solution>
  <Folder Name="/Shared/">
    <Project Path="SharedDiscovery/SharedDiscovery.csproj" />
    <Project Path="SharedObservability/SharedObservability.csproj" />
    <Project Path="SharedPersistence/SharedPersistence.csproj" />
    <Project Path="SharedProtocol/SharedProtocol.csproj" />
    <Project Path="SharedWorld/SharedWorld.csproj" />
  </Folder>
```
*`MMORPG.slnx:1-19`*

주석 첫 줄이 약속한다. `dotnet build MMORPG.slnx` 한 번이 서버·공용 라이브러리·테스트·도구를 모두 빌드한다. 그러나 **전부는 아니다.** 4~10행의 주석은 `TestClient`와 `AssetGen`을 일부러 뺐다고 적는다. 둘 다 Windows 전용이라 Linux 러너에서 빌드되지 않기 때문이다. 이것이 6.3.7절에서 볼 **공유의 숨은 비용**의 출발점이다. `TestClient`는 `SharedProtocol`과 `SharedWorld`를 참조하는데, 솔루션 빌드는 그 참조가 깨졌는지 보지 않는다.

### 6.2.2 의존 방향: 네 줄 규칙과 그 증거

이 저장소의 `ProjectReference`는 총 57개다. 6.3.2절에서 `.csproj`를 직접 읽어 뽑는 스크립트로 센 결과, 모든 참조는 다음 네 가지 방향 중 하나이고 그 밖의 방향은 없다.

| 방향 | 개수 | 예 |
| --- | ---: | --- |
| 서버 → Shared | 24 | `FieldServer` → `SharedProtocol` |
| Shared → Shared | 1 | `SharedObservability` → `SharedProtocol` |
| 클라이언트 → Shared | 2 | `TestClient` → `SharedProtocol`, `SharedWorld` |
| tools → Shared | 4 | `DatabaseMigrator` → `SharedPersistence` |
| tools → tools | 3 | `DatabaseSetup` → `DatabaseMigrator`, `DataPipeline` |
| tests → 서버 | 11 | `ImplementationChecks` → 서버 6개 전부 |
| tests → Shared | 10 | `UnitTests` → `SharedProtocol` |
| tests → tools | 2 | `ImplementationChecks` → `DatabaseMigrator`, `DataPipeline` |

여기서 네 줄 규칙을 읽어 낼 수 있다. **이 규칙은 저장소 어디에도 글로 적혀 있지 않다.** 관찰된 사실에 이 장이 이름을 붙인 것이고, 그래서 이 규칙을 강제하는 검사도 없다(6.5절).

1. **순환이 없다.** 순환이 있으면 빌드가 시작되지 않는다(6.4.1절).
2. **서버는 다른 서버를 참조하지 않는다.** 서버 6개 사이의 `ProjectReference`는 0건이다. 서버끼리 말하는 길은 HTTP·TCP·Redis뿐이다.
3. **Shared는 Shared 말고는 아무것도 참조하지 않는다.** 서버·도구·테스트·클라이언트를 가리키는 Shared의 참조는 0건이다. Shared 사이의 참조는 `SharedObservability` → `SharedProtocol` 하나다.
4. **서버와 Shared는 tests·tools·클라이언트를 참조하지 않는다.** 서버를 참조하는 쪽은 tests뿐이다(서버 코드를 호출해 시험해야 하므로).

이 규칙들의 모양은 **층**이다. 아래에 `SharedProtocol`처럼 아무것도 참조하지 않는 **잎 라이브러리**(leaf)가 있고, 그 위에 서버, 맨 위에 테스트·도구가 있다. 참조는 위에서 아래로만 흐른다.

```mermaid
flowchart TB
  subgraph UP["참조하는 쪽"]
    TS["tests 5개"]
    TL["tools 4개"]
    TC["TestClient · AssetGen"]
  end
  SV["서버 6종"]
  SH["Shared 5종"]
  PK["NuGet 패키지<br/>(버전은 Directory.Packages.props 한 곳)"]
  TS --> SV
  TS --> SH
  TL --> SH
  TC --> SH
  SV --> SH
  SH --> PK
  SV -. "금지: 서버 → 서버" .-> SV
```

실제 모양은 아래 그림이다. 서버 여섯과 Shared 다섯 사이의 참조 24개와 Shared 사이의 참조 1개를 그렸다. 회색 선 세 묶음(Protocol·Observability·Discovery)은 **여섯 서버가 모두** 참조한다. 색 선 두 묶음은 일부만 참조한다. `SharedPersistence`는 Login과 DBWorker만, `SharedWorld`는 DBWorker·Field·Gateway·NPC만 참조한다.

![프로젝트 의존 그래프: 서버 여섯과 Shared 다섯](../images/ch06-project-graph.svg)

### 6.2.3 Shared 다섯의 책임

한눈에 보는 책임 지도다. 카드 맨 아래 "자세히"가 그 내용을 깊이 다루는 장이다. 이 장은 카드의 **경계**(무엇을 맡고, 무엇은 맡지 않는가)만 본다.

![Shared 다섯의 책임 지도](../images/ch06-shared-responsibility.svg)

카드를 읽을 때 눈여겨볼 곳이 둘 있다. 첫째, **크기가 고르지 않다.** `SharedProtocol`은 3,154줄로 나머지 넷을 합친 2,065줄보다 크다. 둘째, **상태 칸이 비어 있지 않은 곳이 셋이다.** `SharedWorld`의 `MapCatalog`는 처음 쓰일 때 파일을 읽어 정적 변수에 들고 있고, `SharedPersistence`의 `DatabaseWriteGate`는 정적 세마포어이며, `SharedObservability`는 Serilog의 전역 `Log.Logger`를 설정한다. 정적 상태가 있는 라이브러리는 "코드를 공유한다"가 아니라 **"프로세스마다 상태를 하나씩 갖는다"**를 뜻한다. 6.3.7절에서 이 점이 어떤 비용이 되는지 본다.

### 6.2.4 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **ProjectReference** | 같은 솔루션의 다른 프로젝트를 가리키는 참조. 빌드 순서와 `.dll` 복사까지 정한다 | `.csproj`의 `<ProjectReference>` |
| **PackageReference** | NuGet 패키지를 가리키는 참조. 버전은 이 저장소에서 `.csproj`에 쓰지 않는다 | `.csproj`의 `<PackageReference>` |
| **중앙 패키지 관리** (CPM) | 모든 패키지 버전을 한 파일에서 정하는 NuGet 기능 | `Directory.Packages.props` |
| **전이 의존** (transitive) | A가 B를 참조하고 B가 패키지 P를 쓰면, A도 P를 쓸 수 있게 되는 것 | 6.3.6절, 6.4.3절 |
| **잎 라이브러리** (leaf) | 다른 프로젝트를 참조하지 않는 프로젝트. 순환의 끝점이 된다 | `SharedProtocol` 등 |
| **확장 메서드** | 기존 타입에 메서드를 "붙인 것처럼" 호출하게 하는 C# 기능. 이 저장소가 공통 기능을 서버에 붙이는 방식이다 | `AddGameServerLogging` 등 |
| **호스티드 서비스** (`IHostedService`) | 호스트가 시작할 때 시작되고 종료할 때 멈추는 백그라운드 구성 요소 | 6.3.4절, [25.3.4절](../part6-concurrency/ch25-async-task-cancel.md#2534-백그라운드-서비스의-수명) |
| **composition root** | 객체와 서비스를 한곳에서 조립하는 자리. 이 저장소에서는 각 서버의 `Program.cs`다 | 6.3.4절 |

용어의 정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. 이 장의 말(ProjectReference, 전이 의존 등)은 거기에 없고 이 장이 처음 정의한다.

---
## 6.3 코드 따라가기

### 6.3.1 프로젝트 파일 하나를 읽는 법

`.csproj`는 짧은 XML이다. 서버 하나를 골라 읽어 보면 이 장의 규칙이 어떻게 파일에 새겨지는지 보인다. 가장 작은 서버 `NPCServer`다.

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\SharedObservability\SharedObservability.csproj" />
    <ProjectReference Include="..\SharedProtocol\SharedProtocol.csproj" />
    <PackageReference Include="StackExchange.Redis" />
    <ProjectReference Include="..\SharedDiscovery\SharedDiscovery.csproj" />
    <ProjectReference Include="..\SharedWorld\SharedWorld.csproj" />
  </ItemGroup>
```
*`NPCServer/NPCServer.csproj:1-9`*

- `Sdk="Microsoft.NET.Sdk.Web"`: ASP.NET Core 웹 호스트용 SDK다. 이것만으로 `Microsoft.AspNetCore.App` 공유 프레임워크가 따라온다.
- `TargetFramework`: 22개 `.csproj`가 모두 자기 파일에 `net10.0`(TestClient만 `net10.0-windows`)을 직접 적는다. `Directory.Build.props`로 한 번에 정할 수 있는 값이지만 그러지 않았다(6.5절).
- `ProjectReference` 셋과 `PackageReference` 하나. **NPCServer가 직접 들이는 NuGet 패키지는 `StackExchange.Redis` 하나뿐이다.** Serilog도 OpenTelemetry도 MemoryPack도 여기에 없다. 그런데도 `Program.cs`는 `using Serilog;`를 쓴다. 이것이 전이 의존이며 6.3.6절과 6.4.3절에서 다시 본다.
- `Version="..."`이 어디에도 없다. 버전은 `Directory.Packages.props`에서만 정한다.

### 6.3.2 의존 그래프를 `.csproj`에서 뽑는다

앞 절의 표와 그림의 숫자는 눈으로 센 것이 아니다. `.csproj`를 읽어 `ProjectReference`를 모으는 스크립트를 이 장을 위해 썼다. **이 스크립트는 저장소에 없다**(저장소의 어떤 파일도 고치지 않았다). PowerShell 5.1에서 돌며 `dotnet`을 부르지 않고 XML만 읽는다. 하는 일은 셋이다. ① 프로젝트마다 종류(server·shared·tool·test·client)를 이름과 경로로 정한다. ② 규칙 위반을 찾는다(서버 → 서버, Shared → Shared 아닌 것, 서버·Shared → tests·tools·client). ③ 깊이 우선 탐색으로 순환을 찾는다.

```powershell
param([string]$Root = ".")

$Root = (Resolve-Path $Root).Path
$projects = Get-ChildItem $Root -Recurse -Filter *.csproj |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }

function Get-Kind($project) {
    $relative = $project.FullName.Substring($Root.Length + 1).Replace('\', '/')
    if ($project.BaseName -like 'Shared*') { return 'shared' }
    if ($relative -like 'tests/*') { return 'test' }
    if ($relative -like 'tools/*') { return 'tool' }
    if ($relative -like 'TestClient*') { return 'client' }
    return 'server'
}

$kind = @{}
$edges = @{}
foreach ($project in $projects) {
    $kind[$project.BaseName] = Get-Kind $project
    $xml = [xml](Get-Content $project.FullName -Raw)
    $edges[$project.BaseName] = @($xml.SelectNodes('//ProjectReference') |
        ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Include.Replace('\', '/')) })
}

# 규칙 위반: 서버->서버, Shared->Shared 아닌 것, 서버/Shared->tests/tools/client
$violations = foreach ($from in $edges.Keys) {
    foreach ($to in $edges[$from]) {
        if ($kind[$from] -eq 'server' -and $kind[$to] -eq 'server') { "server->server  $from -> $to" }
        if ($kind[$from] -eq 'shared' -and $kind[$to] -ne 'shared') { "shared->other   $from -> $to" }
        if ($kind[$from] -in 'server', 'shared' -and $kind[$to] -in 'test', 'tool', 'client') { "prod->non-prod  $from -> $to" }
    }
}

# 순환: 깊이 우선 탐색으로 "방문 중"인 노드를 다시 만나면 순환이다.
$state = @{}
$cycles = New-Object System.Collections.ArrayList
function Visit($node, $path) {
    $state[$node] = 1
    foreach ($next in $edges[$node]) {
        if ($state[$next] -eq 1) { [void]$cycles.Add(($path + $node + $next) -join ' -> ') }
        elseif (-not $state.ContainsKey($next)) { Visit $next ($path + $node) }
    }
    $state[$node] = 2
}
foreach ($node in $edges.Keys) { if (-not $state.ContainsKey($node)) { Visit $node @() } }

"projects: $($edges.Count)  cycles: $($cycles.Count)  violations: $(@($violations).Count)"
$violations
$cycles
foreach ($name in ($edges.Keys | Sort-Object)) {
    "{0,-22} [{1,-6}] -> {2}" -f $name, $kind[$name], (($edges[$name] | Sort-Object) -join ', ')
}
```
*(이 장이 새로 쓴 스크립트다. 저장소 파일이 아니다.)*

종류를 정하는 규칙(`Get-Kind`)은 이 장이 정한 것이다. `Shared*` 이름, `tests/`·`tools/`·`TestClient` 경로가 아니면 서버로 본다. 그래서 새 서버를 `FooServer/`에 만들면 자동으로 서버로 분류된다. 순환 검사의 원리는 짧다. 노드를 방문하면 "방문 중"(1)으로 표시하고, 이웃을 따라 내려갔다가 돌아오며 "끝남"(2)으로 바꾼다. 내려가다가 **"방문 중"인 노드를 다시 만나면** 자기 자신으로 돌아오는 길이 있다는 뜻이므로 순환이다.

저장소 루트에서 실행한 결과다(직접 실행).

```text
projects: 22  cycles: 0  violations: 0
AssetGen               [client] ->
Benchmarks             [test  ] -> DBWorkerServer, SharedPersistence, SharedProtocol
CharacterInfoServer    [server] -> SharedDiscovery, SharedObservability, SharedProtocol
DatabaseBackup         [tool  ] ->
DatabaseMigrator       [tool  ] -> SharedPersistence
DatabaseSetup          [tool  ] -> DatabaseMigrator, DataPipeline, SharedPersistence
DataPipeline           [tool  ] -> DatabaseMigrator, SharedPersistence, SharedWorld
DBWorkerServer         [server] -> SharedDiscovery, SharedObservability, SharedPersistence, SharedProtocol, SharedWorld
EndToEndChecks         [test  ] -> SharedProtocol, SharedWorld
FieldServer            [server] -> SharedDiscovery, SharedObservability, SharedProtocol, SharedWorld
GatewayServer          [server] -> SharedDiscovery, SharedObservability, SharedProtocol, SharedWorld
ImplementationChecks   [test  ] -> CharacterInfoServer, DatabaseMigrator, DataPipeline, DBWorkerServer, FieldServer, GatewayServer, LoginServer, NPCServer, SharedPersistence, SharedProtocol
LoadClient             [test  ] -> SharedProtocol
LoginServer            [server] -> SharedDiscovery, SharedObservability, SharedPersistence, SharedProtocol
NPCServer              [server] -> SharedDiscovery, SharedObservability, SharedProtocol, SharedWorld
SharedDiscovery        [shared] ->
SharedObservability    [shared] -> SharedProtocol
SharedPersistence      [shared] ->
SharedProtocol         [shared] ->
SharedWorld            [shared] ->
TestClient             [client] -> SharedProtocol, SharedWorld
UnitTests              [test  ] -> DBWorkerServer, FieldServer, GatewayServer, LoginServer, SharedPersistence, SharedProtocol, SharedWorld
```

첫 줄이 요약이다. 프로젝트 22개, 순환 0, 위반 0. 같은 결과를 파이썬으로 따로 쓴 스크립트도 냈고 두 결과가 일치했다(둘 다 이 장의 도구다). 이 결과에서 서버 × Shared 소비 표를 만들면 다음과 같다. **칸이 채워진 것은 `.csproj`에 `ProjectReference`가 직접 있다는 뜻**이다.

| 서버 | Protocol | World | Persistence | Discovery | Observability | 직접 참조 수 |
| --- | :-: | :-: | :-: | :-: | :-: | :-: |
| LoginServer | ● | | ● | ● | ● | 4 |
| GatewayServer | ● | ● | | ● | ● | 4 |
| FieldServer | ● | ● | | ● | ● | 4 |
| NPCServer | ● | ● | | ● | ● | 4 |
| DBWorkerServer | ● | ● | ● | ● | ● | 5 |
| CharacterInfoServer | ● | | | ● | ● | 3 |
| **서버 소비 수** | **6** | **4** | **2** | **6** | **6** | 24 |

세 가지를 읽을 수 있다.

- **`SharedPersistence`는 Login과 DBWorker만 참조한다.** 30장이 말한 "서버로는 LoginServer와 DBWorkerServer뿐"이 `.csproj`로 확인된다. 전체 소비자를 세면 서버 2, 도구 3(`DatabaseMigrator`·`DatabaseSetup`·`DataPipeline`), 테스트 3(`Benchmarks`·`ImplementationChecks`·`UnitTests`)으로 8개다.
- **`SharedWorld`를 참조하지 않는 서버는 Login과 CharacterInfo다.** 맵 자료를 쓸 일이 없는 서버다. DBWorker가 참조하는 이유는 의외로 작다. 상점 거래를 검증하려고 마을 서비스(`TownService.Find`)를 읽는 한 파일의 두 곳이다(6.3.3절).
- **참조 수가 가장 많은 프로젝트는 `SharedProtocol`이다.** 13개 프로젝트가 직접 참조한다(서버 6, `SharedObservability` 1, 클라이언트 1, 테스트 5). 이 숫자는 6.3.7절 비용 이야기의 근거다.

"참조는 하는데 실제로는 안 쓰는" 라이브러리가 있는지도 확인했다. 각 서버 디렉터리에서 `using SharedX` 또는 `SharedX.`가 나오는 `.cs` 파일 수를 세어 보았다(grep).

| 서버 | Protocol | World | Persistence | Discovery | Observability |
| --- | ---: | ---: | ---: | ---: | ---: |
| LoginServer | 16 | 0 | 7 | 3 | 2 |
| GatewayServer | 25 | 3 | 0 | 2 | 9 |
| FieldServer | 15 | 6 | 0 | 2 | 4 |
| NPCServer | 5 | 2 | 0 | 1 | 1 |
| DBWorkerServer | 13 | 1 | 15 | 1 | 1 |
| CharacterInfoServer | 4 | 0 | 0 | 1 | 1 |

0인 칸은 앞 표에서 참조가 비어 있는 칸과 정확히 겹친다. 참조하는데 쓰지 않는 라이브러리는 없고, 쓰는데 참조하지 않는 라이브러리는 컴파일이 안 되므로 있을 수 없다. 파일 수는 어림 지표다(한 파일에서 여러 번 써도 1로 센다).

### 6.3.3 Shared 다섯, 하나씩

#### SharedProtocol: 네트워크 경계의 모든 계약

`SharedProtocol`은 가장 크고 가장 많이 참조되는 라이브러리다. 먼저 프로젝트 파일이다.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <!--
      S04에서 프로토콜 계약을 손보며 nullable을 켰다. 어떤 필드가 비어 올 수 있는지가
      계약의 일부이고, 그 사실이 이 어셈블리를 참조하는 모든 프로젝트로 전파되는 것이 옳다.
    -->
    <ImplicitUsings>disable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="MemoryPack" />
  </ItemGroup>
</Project>
```
*`SharedProtocol/SharedProtocol.csproj:1-13`*

파일이 짧아서 눈에 띄는 점이 둘 있다. 첫째, **외부 패키지가 `MemoryPack` 하나**다. 패킷을 바이트로 바꾸는 직렬화(4장) 외에는 외부에 기대지 않는다. 둘째, 주석이 "S04에서 nullable을 켰다"고 말하지만 이 파일에는 `Nullable` 요소가 없다. 설정은 `Directory.Build.props`에서 상속된다(6.3.5절). 주석이 설명하는 설정이 파일 안에 없어서 처음 읽으면 어디에 있는지 헷갈린다. `ImplicitUsings`는 `disable`이라서 이 프로젝트의 파일은 `using System;`를 직접 쓴다. 다른 Shared 넷은 `enable`이다.

이 라이브러리의 32개 파일은 네 부류로 나뉜다.

| 부류 | 파일 수 | 줄 수 | 대표 파일 | 다루는 장 |
| --- | ---: | ---: | --- | --- |
| **와이어 형식** (MemoryPack 패킷) | 10 | 1,336 | `PacketHeader.cs` `PacketId.cs` `PacketFrameBuffer.cs` `Messages.cs` `AoiPackets.cs` `ForwardPublicFrame.cs` | 4장 |
| **서버 간 HTTP DTO** (JSON) | 14 | 1,217 | `CharacterServiceDtos.cs` `EconomyDtos.cs` `OpsDtos.cs` `QuestDtos.cs` | 7~8장, 19~22장, 30장 |
| **보안** | 5 | 530 | `ClientLinkSecurity.cs` `ClientLinkClient.cs` `InternalKeyRing.cs` `InternalSecurity.cs` `PinnedHttpClient.cs` | 5장, 34장 |
| **기타** | 3 | 71 | `ServerIdentityOptions.cs` `ClientBuild.cs` `LoginApiErrorCode.cs` | 이 장, 4장 |

이 분류와 파일 수·줄 수는 이 장이 파일 이름으로 나눈 것이다. 두 가지 형식이 한 라이브러리에 섞여 있다는 점이 요점이다. **TCP 패킷은 MemoryPack 바이너리**이고 **서버 사이 HTTP 본문은 JSON**이다. `CharacterServiceDtos.cs`에는 `[MemoryPackable]`이 하나도 없고 `Messages.cs`에는 30개 있다. 서버는 이 DTO를 JSON으로 보내고 받는다. 한 예로 CharacterInfo의 DBWorker 호출은 `ReadFromJsonAsync<CharacterServiceResponse<T>>`로 응답을 읽는데(`CharacterInfoServer/DbWorkerClient.cs:23`), 그 `CharacterServiceResponse<T>`가 `CharacterServiceDtos.cs`의 타입이다.

"프로토콜"이라는 이름에 비해 안에 든 것이 넓다. 한 가지 예가 모든 서버의 `Program.cs`가 부르는 `ServerIdentityOptions`다.

```csharp
public sealed class ServerIdentityOptions
{
    public string ServiceId { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public int WorldId { get; set; }
    public string InstanceName { get; set; } = string.Empty;

    public void Validate(string expectedRole, bool requiresWorld)
    {
        if (string.IsNullOrWhiteSpace(ServiceId) || string.IsNullOrWhiteSpace(InstanceName)
            || !string.Equals(Role, expectedRole, StringComparison.Ordinal)
            || WorldId < 0 || (requiresWorld && WorldId <= 0))
        {
            throw new InvalidOperationException("ServiceIdentity configuration is invalid.");
        }
    }
}
```
*`SharedProtocol/ServerIdentityOptions.cs:5-21`*

서버가 자기 역할과 월드를 설정에서 읽어 틀리면 기동하지 않게 하는 검사다. 패킷도 DTO도 아니지만 **여섯 서버가 모두 같은 규칙으로 쓴다**는 이유로 이 라이브러리에 있다. 서버 여섯이 모두 `identity.Validate("npc", true)`처럼 부르고(NPC·Field·DBWorker·Gateway는 월드가 필요해 `true`, Login·CharacterInfo는 `false`), 그중 네 서버(DBWorker·Field·Gateway·NPC)는 이어서 "이 서버의 `WorldId`가 자기 옵션의 `WorldId`와 같은가"를 `Program.cs`에서 따로 확인한다. 그 확인 코드는 서버마다 같은 모양으로 복사되어 있다(6.3.8절).

`SharedProtocol`을 **클라이언트도 참조한다**는 점도 의미가 있다. `TestClient`가 이 라이브러리를 참조하므로 클라이언트 빌드에는 서버끼리만 쓰는 `OpsDtos`와 `InternalKeyRing`의 코드까지 함께 들어간다. 비밀 값이 들어 있지는 않다(키는 설정과 환경 변수로 들어온다). 그러나 라이브러리의 **공개 표면 전체**가 소비자에게 보인다는 사실은 바뀌지 않는다. 외부 클라이언트가 생기면 이 경계를 나누어야 한다(6.5절).

#### SharedWorld: 맵 자료와 "서 있을 수 있는가"

가장 작은 일곱 파일(528줄)이다. 맵 정의, 타일 종류, 포탈, 마을 서비스 NPC 같은 **자료 모델**과 그것을 파일에서 읽는 코드가 전부다. 외부 패키지가 없다. 소비자는 서버 4(DBWorker·Field·Gateway·NPC), `TestClient`, 도구 `DataPipeline`, 테스트다. 서버와 클라이언트가 **같은 코드로 같은 맵을 읽기 때문에** 클라이언트가 보는 나무 밑동과 서버가 막는 칸이 어긋나지 않는다(14장).

핵심 타입 `MapCatalog`는 정적 클래스다.

```csharp
public static class MapCatalog
{
    /// <summary>맵 파일이 있는 디렉터리를 직접 지정한다. 배포 배치가 저장소 구조와 다를 때 쓴다.</summary>
    public const string DirectoryVariable = "MMORPG_MAP_DIR";

    private static readonly Lazy<MapSet> Loaded = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// 맵 자료가 바뀌면 함께 바뀐다. 버전이 다른 프로세스끼리는 서로 입장을 거절한다.
    /// 예전에는 사람이 올리는 상수였고, 그래서 자료를 고치고 상수를 잊는 일이 생겼다.
    /// 지금은 파일 내용에서 계산하므로 한 칸만 고쳐도 반드시 달라진다.
    /// </summary>
    public static int MapDataVersion => Loaded.Value.Version;

    public static bool TryGet(int mapId, out MapDefinition map) => Loaded.Value.Maps.TryGetValue(mapId, out map!);

    public static IReadOnlyCollection<int> MapIds => [.. Loaded.Value.Maps.Keys];

    /// <summary>인스턴스 맵인가. 모르는 맵은 아니라고 답한다 — 라우팅이 그 위에서 결정을 내리기 때문이다.</summary>
    public static bool IsInstanced(int mapId) => TryGet(mapId, out var map) && map.Instanced;
```
*`SharedWorld/MapCatalog.cs:12-31`*

두 가지를 짚는다. 하나, `Loaded`가 **정적 `Lazy`**다. 프로세스에서 처음 `MapCatalog`를 쓰는 순간 `data/maps/*.json`을 읽어 그대로 들고 있다. 이것은 라이브러리 코드가 아니라 **프로세스의 상태**다. 둘, 읽는 위치는 실행 파일 옆에서 위로 올라가며 `data/maps`를 찾는 규칙이다(`MapCatalog.cs:75-97`). 그래서 배포할 때 이 폴더를 서버 옆에 놓아야 한다. `Publish-Servers.ps1`이 `data`와 `database` 폴더를 산출물 옆에 복사하는 이유다.

```powershell
    # 마이그레이션 스크립트와 기획 자료는 어셈블리에 들어 있지 않다. 산출물 옆에 그대로 둔다.
    # 서버는 실행 파일 위치에서 위로 올라가며 data/maps 를 찾으므로 이 배치로 그대로 읽힌다.
    Copy-Item -Path (Join-Path $repositoryRoot "database") -Destination (Join-Path $OutputRoot "database") -Recurse -Force
    Copy-Item -Path (Join-Path $repositoryRoot "data") -Destination (Join-Path $OutputRoot "data") -Recurse -Force
```
*`tools/deploy/Publish-Servers.ps1:53-56`*

`MapDataVersion`은 맵 파일 내용에서 계산한 해시이고 서버끼리 이 값이 다르면 서로 입장을 거절한다(4.4.4절, 14.3.6절). 공통 라이브러리가 **서버 사이의 호환성 검사 값을 계산해 주는** 드문 예다. 맵 형식은 14장, 자료 파이프라인은 23장이 다룬다.

DBWorker가 이 라이브러리를 참조하는 이유는 `EconomyRepository.cs` 한 파일의 두 곳(54행과 109행)이다. 54행을 보자.

```csharp
        var service = TownService.Find(request.ServiceId);
        if (service is null || service.GivesQuests) return Fail<ShopResultData>(EconomyResult.InvalidRequest, request.CommandId);
```
*`DBWorkerServer/EconomyRepository.cs:54-55`*

상점 요청이 가리키는 서비스 NPC가 실제로 있고 "상점인 NPC"인지를 DB 서버가 확인한다. 그 NPC의 위치·재고는 맵 파일에 있으므로 DB 서버가 맵 자료를 읽는다. DB를 담당하는 서버가 맵 자료에 의존한다는 것은 "공유"가 만든 숨은 연결이다. 이 연결이 틀렸다는 뜻이 아니라, **참조 하나가 늘면 DBWorker를 시험하려면 맵 자료가 필요해진다**는 비용이 따라온다는 뜻이다.

#### SharedPersistence: DB 접근의 경계

열한 파일(488줄)로 관계형 DB 접속과 방언 추상을 맡는다. 먼저 프로젝트 파일이다.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <PackageReference Include="Microsoft.Data.Sqlite" />
    <PackageReference Include="MySqlConnector" />
    <PackageReference Include="Npgsql" />
    <PackageReference Include="SqlKata" />
    <PackageReference Include="SqlKata.Execution" />
  </ItemGroup>
</Project>
```
*`SharedPersistence/SharedPersistence.csproj:1-15`*

다섯 패키지가 **세 DB 엔진**(SQLite·MySQL·PostgreSQL)과 쿼리 빌더(SqlKata)를 들인다. 8행의 `FrameworkReference Include="Microsoft.AspNetCore.App"`가 눈에 띈다. DB 라이브러리가 웹 프레임워크에 기대는 것처럼 보이지만, 코드를 보면 `IServiceCollection`·`IConfiguration`·옵션 검증 같은 **호스팅 기반**이 필요해서다(추론: 코드가 쓰는 네임스페이스에서 도출했다). 이 선언의 결과는 소비자에게 전이된다. 콘솔 도구인 `DatabaseMigrator`와 `DataPipeline`의 런타임 설정 파일에는 `Microsoft.AspNetCore.App`이 들어 있고, 이 라이브러리를 참조하지 않는 `DatabaseBackup`에는 없다(직접 확인, 6.6절 실습 6).

DB 라이브러리가 아는 **방언**의 경계는 인터페이스 하나다.

```csharp
public interface IDatabaseDialect
{
    DatabaseProvider Provider { get; }
    string QuoteIdentifier(string identifier);
    Task<DbTransaction> BeginWriteTransactionAsync(DbConnection connection, CancellationToken cancellationToken = default);
    Task<long> GetDatabaseUnixMillisecondsAsync(DbConnection connection, DbTransaction? transaction = null,
        CancellationToken cancellationToken = default);
    DatabaseErrorKind Classify(Exception exception);
}
```
*`SharedPersistence/IDatabaseDialect.cs:5-13`*

따옴표 규칙, 쓰기 트랜잭션 시작 방식, DB 시각 읽기, 예외 분류가 엔진마다 다른 곳이다. 구현은 `SqliteDatabaseDialect`·`MySqlDatabaseDialect`·`PostgreSqlDatabaseDialect` 셋이고 내용은 [30.3.4절](../part7-operations/ch30-db-layer-migration.md#3034-방언-달라지는-곳을-한-인터페이스-뒤에-가둔다)이 다룬다. 서버가 이 라이브러리를 붙이는 방법은 확장 메서드 한 줄이다.

```csharp
    public static IServiceCollection AddRelationalPersistence(this IServiceCollection services,
        IConfiguration configuration, Action<RelationalDatabaseOptions>? configureDefaults = null)
    {
        var section = configuration.GetSection(RelationalDatabaseOptions.SectionName);
        if (!section.Exists() && configureDefaults is null)
        {
            throw new InvalidOperationException("RelationalDatabase 설정이 필요하다.");
        }

        services.AddOptions<RelationalDatabaseOptions>()
            .Bind(section)
            .Validate(options => IsValid(options, out _), "RelationalDatabase 설정이 유효하지 않다.")
            .ValidateOnStart();
        if (configureDefaults is not null)
        {
            services.PostConfigure(configureDefaults);
        }
        services.AddSingleton<IRelationalConnectionFactory, RelationalConnectionFactory>();
        services.AddSingleton<IDatabaseDialect>(CreateDialect);
        return services;
    }
```
*`SharedPersistence/DatabaseRegistration.cs:8-28`*

설정 섹션을 읽어 옵션에 묶고, 틀렸으면 **기동 때**(`ValidateOnStart`) 실패하게 만든 뒤, 연결 팩토리와 방언을 싱글턴으로 등록한다. 이 저장소가 반복해서 쓰는 패턴이다. 잘못된 설정은 요청 처리 중이 아니라 시작할 때 죽어야 한다. `AddRelationalPersistence`를 부르는 서버는 `LoginServer/Program.cs:79`과 `DBWorkerServer/Program.cs:15` 둘뿐이다. 리포지터리(SQL을 실제로 쓰는 클래스)는 이 라이브러리에 **없고** DBWorker와 Login 안에 있다. 라이브러리는 "DB에 어떻게 닿는가"만 알고 "무엇을 저장하는가"는 모른다.

#### SharedDiscovery: 서비스 찾기

여섯 파일(494줄)로 서비스 등록·조회·심장 박동과 증설 판단을 맡는다. 외부 패키지는 `StackExchange.Redis` 하나, **다른 프로젝트 참조는 0개**다. `SharedProtocol`을 참조하지 않으므로 `ServiceRegistration`(등록 내용)은 라이브러리 안에 자기 타입을 따로 갖는다. 서버가 이 라이브러리를 붙이는 확장 메서드가 이 파일에 있다.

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

    /// <summary>
    /// 등록소가 쓸 Redis 연결을 만들어 DI 에 담는다.
    /// <c>Discovery:Redis</c> 를 비우면 게임 Redis 하나를 그대로 쓴다 — 예전 동작 그대로다.
    /// </summary>
    public static IServiceCollection AddServiceRegistryConnections(this IServiceCollection services,
        IConfiguration configuration, IConnectionMultiplexer gameRedis, ILogger logger)
        => services.AddSingleton(ServiceRegistryConnections.Create(
            configuration[ServiceRegistryConnections.ConfigurationKey], gameRedis, logger));

    /// <summary>
    /// 등록소에 기대지 않고 한 번만 읽는다. 기동 시점에 의존 서비스 주소를 찾을 때 쓴다.
    /// Redis 가 아직 아무것도 모르면 설정에 적힌 값을 그대로 쓴다 — 첫 기동의 씨앗이다.
    /// </summary>
    public static string ResolveAtStartup(ServiceRegistryConnections connections, ILoggerFactory loggers, int worldId, string role, string fallback)
        => new ServiceRegistry(connections, loggers.CreateLogger<ServiceRegistry>()).ResolveHttpBaseUrl(worldId, role, fallback);
}
```
*`SharedDiscovery/ServiceHeartbeat.cs:61-91`*

이 블록에서 읽을 것이 셋이다.

- `AddServiceDiscovery`: 등록소 객체, 등록 내용, 박동 서비스를 DI에 담는다. 박동을 **가장 먼저** 등록하라고 주석이 요구한다. 호스트가 등록의 역순으로 멈추므로 가장 나중에 멈추게 하려는 것이다. 이 순서가 실제로 어떻게 작동하는지는 6.3.4절에서 본다.
- `ResolveAtStartup`: 기동 시점에 의존 서비스의 주소를 **한 번** 읽는다. 등록소가 아직 비어 있으면 설정 값(씨앗)을 쓴다. CharacterInfo·Field·Gateway·NPC가 이것으로 DBWorker 주소를 찾는다.
- **`AddServiceRegistryConnections`(76~83행)는 호출하는 곳이 없다.** 저장소 전체를 검색해 정의 외의 사용처가 0건임을 확인했다. 같은 일을 하는 코드가 대신 여섯 서버의 `Program.cs`에 복사되어 있다(6.3.8절).

주소를 만드는 도우미도 이 라이브러리에 있다. 서버가 `0.0.0.0`으로 듣더라도 등록소에는 "어디로 오라"는 주소를 알려야 한다.

```csharp
public static class ServiceAddress
{
    public static string Of(string? urls, string advertiseHost)
    {
        var first = urls?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (!Uri.TryCreate(first, UriKind.Absolute, out var uri))
            throw new InvalidOperationException("Urls must contain an absolute URL so the service can announce its address.");
        if (string.IsNullOrWhiteSpace(advertiseHost))
            throw new InvalidOperationException("AdvertiseHost is required so other services know where to call.");
        return $"{uri.Scheme}://{advertiseHost}:{uri.Port}/";
    }
```
*`SharedDiscovery/ServiceAddress.cs:10-20`*

등록소의 동작(키 모양, TTL 15초, 3초 박동, 다중 Redis 이중화)은 31장이 다룬다.

#### SharedObservability: 여섯 서버가 같은 방식으로 붙이는 관측

열 파일(555줄)이다. 파일 목록과 신호별 설명은 [32.2.2절](../part7-operations/ch32-observability.md#3222-공통-프로젝트-sharedobservability)에 있어 되풀이하지 않는다. 이 장은 **이 라이브러리가 프로젝트로서 갖는 모양**만 본다.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <!-- 게임 로그 클라이언트가 GameEventRecord 를 쓴다. SharedProtocol 은 잎 라이브러리라 순환이 생기지 않는다. -->
    <ProjectReference Include="..\SharedProtocol\SharedProtocol.csproj" />
    <PackageReference Include="Serilog.AspNetCore" />
    <PackageReference Include="Serilog.Sinks.Async" />
    <PackageReference Include="OpenTelemetry.Extensions.Hosting" />
    <PackageReference Include="OpenTelemetry.Exporter.Prometheus.AspNetCore" />
    <PackageReference Include="OpenTelemetry.Exporter.OpenTelemetryProtocol" />
    <PackageReference Include="OpenTelemetry.Instrumentation.AspNetCore" />
    <PackageReference Include="OpenTelemetry.Instrumentation.Http" />
    <PackageReference Include="OpenTelemetry.Instrumentation.Runtime" />
  </ItemGroup>
</Project>
```
*`SharedObservability/SharedObservability.csproj:1-20`*

- **`SharedProtocol`을 참조한다**(10행). 이유는 주석이 적었다. 게임 로그 클라이언트가 `GameEventRecord`(DTO)를 쓰기 때문이다. `SharedProtocol`이 잎이라서 순환이 생기지 않는다. 이 참조가 **Shared 사이의 유일한 참조**다. 그 때문에 `SharedProtocol`에 DTO가 쌓이면 관측 라이브러리까지 영향을 받는다.
- **외부 패키지가 8개로 가장 많다.** Serilog 둘과 OpenTelemetry 여섯이다. 서버는 이것을 **전이로** 받는다.
- 8행의 `FrameworkReference`(ASP.NET Core)가 `GatewayServer`에도 전이된다. Gateway는 웹 호스트가 아닌데도 런타임 설정에 `Microsoft.AspNetCore.App`이 들어 있다(직접 확인, 6.6절 실습 6). 관리 리스너(`AdminEndpointHost`)가 작은 `WebApplication`을 띄우기 때문이다.

한 가지 설계 결정은 이 라이브러리 안에서 읽을 수 있다. 로그를 **어디에 쓰는지**와 **어느 수준부터 쓰는지**를 나눈 것이다.

```csharp
        // WorldId는 6개 서버가 모두 갖는 ServiceIdentity 설정에서 읽는다.
        var worldId = int.TryParse(builder.Configuration["ServiceIdentity:WorldId"], out var parsed) ? parsed : 0;

        // 부트스트랩 로거를 설정 파일 기반 로거로 교체한다.
        // 로그 레벨은 appsettings의 Serilog 섹션이 정한다 — 레벨을 바꾸려고 재배포하지 않기 위해서다.
        // 싱크는 6개 서버가 같아야 하므로 코드가 정한다. 특히 파일 경로에는 인스턴스마다 고유한 serviceName을 넣는다.
        // 한 바이너리를 여러 프로세스로 띄우기 때문에(Field 4개, Gateway 3개 …) 경로가 같으면 로그가 한 파일에 뒤섞인다.
        Log.Logger = new LoggerConfiguration()
            .ReadFrom.Configuration(builder.Configuration)
            .Enrich.FromLogContext()
            .Enrich.With(new CorrelationIdEnricher())
            .Enrich.WithProperty(LogFields.ServiceName, serviceName)
            .Enrich.WithProperty(LogFields.WorldId, worldId)
            // 동기 콘솔 싱크는 부하 시 모든 처리 스레드를 잠금 앞에 줄 세운다. 배경 스레드가 대신 쓴다.
            .WriteTo.Async(sink => sink.Console(outputTemplate: OutputTemplate))
            .WriteTo.Async(sink => sink.File(
                $"logs/{serviceName}-.log",
                outputTemplate: OutputTemplate,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14))
            .CreateLogger();
```
*`SharedObservability/GameServerLogging.cs:28-48`*

레벨은 설정 파일(`ReadFrom.Configuration`)이 정하고, 싱크(콘솔·파일)와 파일 경로는 **코드가 정한다.** 이유가 주석에 있다. 같은 바이너리를 여러 프로세스로 띄우므로(Field 4개, Gateway 3개) 경로가 같으면 한 파일에 뒤섞인다. 설정으로 열어 두면 편하지만 틀릴 수 있는 것은 코드에 가두고, 운영이 자주 바꾸는 것(레벨)만 설정에 연 것이다. 공통 라이브러리가 서버의 **자유도를 일부러 줄이는** 예다.

### 6.3.4 호스트 구성 공통 패턴

여섯 서버의 `Program.cs`는 서로 다른 일을 하는 서버인데도 앞부분이 거의 같은 모양이다. 공통 라이브러리가 서버에 **붙는 방식**이 여기에 있다. 가장 짧은 `NPCServer/Program.cs`를 위에서부터 읽어 가며 어떤 줄이 어느 Shared의 것인지 표시한다. 먼저 설정을 읽고 정체를 확인한 뒤 관측을 붙이는 부분이다.

```csharp
    var builder = WebApplication.CreateBuilder(args);
    var options = builder.Configuration.GetSection("NPC").Get<NpcOptions>() ?? new();
    options.InternalKey = builder.Configuration["NPC:InternalKey"] ?? options.InternalKey;
    options.AcceptedKeys = InternalKeyRing.FromPairs(builder.Configuration.GetSection("NPC:InternalKeys").GetChildren()
        .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty)));
    options.Validate();
    var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("npc", true);
    if (identity.WorldId != options.WorldId)
        throw new InvalidOperationException("NPC ServiceIdentity world does not match NPC world.");

    builder.AddGameServerLogging(identity.ServiceId);
    // /metrics는 서비스 포트(Urls)에 함께 연다. 프로세스마다 이미 고유한 포트라 충돌이 없다.
    builder.AddGameServerMetrics(identity.ServiceId, NpcMetrics.MeterName);
    builder.AddGameServerTracing(identity.ServiceId, []);
    // F02가 만든 lease 상태가 그대로 readiness다. Standby(다른 인스턴스가 lease를 쥠)나 Faulted면 이 인스턴스는 일하지 않는다.
    // liveness는 lease를 보지 않는다 — 대기 중인 정상 프로세스를 죽이지 않기 위해서다.
    builder.Services.AddServiceDrain();
    builder.Services.AddHealthChecks()
        // 종료가 시작되면 readiness가 먼저 내려간다. 월드 lease 반납은 NpcLoop의 finally가 이미 한다.
        .AddDrainCheck()
        .AddServiceCheck<NpcLoop>("npc-lease", loop => loop.Status == NpcLoopStatus.Running, GameServerHealthChecks.ReadyTag);
```
*`NPCServer/Program.cs:15-36`*

- 22행의 `identity.Validate(...)`가 `SharedProtocol`의 것이다. 틀리면 예외로 죽는다. 인용 밖의 `catch`(76행)가 `Log.Fatal`로 남긴다. `Program.cs` 맨 위(11행, 인용 밖)에서 **설정을 읽기도 전에** 터질 때를 위해 콘솔 부트스트랩 로거를 먼저 만든다. 이것도 여섯 서버가 같다.
- 26·28·29행: **세 신호를 한 줄씩** 붙인다. 로깅이 가장 먼저다. 이후 줄에서 문제가 생겨도 로그로 남기기 위해서다.
- 32~36행: 종료 상태(`AddServiceDrain`)를 DI에 넣고, 헬스체크에 "종료 중이면 ready가 아니다"(`AddDrainCheck`)와 서버 자신의 판정 한 줄(`AddServiceCheck<NpcLoop>`)을 등록한다. **판정식 한 줄만 서버가 쓰고 나머지 틀은 라이브러리가 준다.** `AddServiceCheck`가 하는 일이 그것이다.

다음은 등록소를 붙이는 부분이다.

```csharp
    // 등록소. NPCServer 도 자기 주소를 알리고 DBWorker 주소를 여기서 찾는다.
    var redis = ConnectionMultiplexer.Connect(options.Redis);
    builder.Services.AddSingleton<IConnectionMultiplexer>(redis);
    using (var startupLoggers = LoggerFactory.Create(logging => logging.AddSerilog()))
    {
        var registryConnections = ServiceRegistryConnections.Create(
            builder.Configuration[ServiceRegistryConnections.ConfigurationKey], redis, startupLoggers.CreateLogger("discovery"));
        builder.Services.AddSingleton(registryConnections);
        options.DbWorkerUrl = ServiceDiscoveryExtensions.ResolveAtStartup(registryConnections, startupLoggers, options.WorldId, "db-worker", options.DbWorkerUrl);
    }
    builder.Services.AddServiceDiscovery(new ServiceRegistration
    {
        Role = "npc",
        ServiceId = identity.ServiceId,
        WorldId = options.WorldId,
        MapIds = [.. options.ActiveMapIds],
        HttpBaseUrl = ServiceAddress.Of(builder.Configuration["Urls"], options.AdvertiseHost),
    });
```
*`NPCServer/Program.cs:37-54`*

`SharedDiscovery`가 일하는 곳이다. 먼저 `ResolveAtStartup`으로 DBWorker 주소를 찾고(45행), 이어서 `AddServiceDiscovery`로 자기 자신을 등록한다(47행). 등록 내용 `ServiceRegistration`에 자기 역할(`"npc"`), 담당 맵, 알릴 주소를 넣는다. 주소는 `Urls` 설정에서 포트를 뽑아 `AdvertiseHost`와 합친다(`ServiceAddress.Of`). 마지막으로 서버가 직접 만든 서비스를 등록하고 **종료 처리를 맨 뒤에 놓는다.**

```csharp
    builder.Services.AddSingleton<NpcLoop>();
    builder.Services.AddHostedService(services => services.GetRequiredService<NpcLoop>());
    builder.Services.AddServiceDrainHandler(readinessGrace: TimeSpan.FromMilliseconds(500));

    var app = builder.Build();
    app.UseGameServerRequestLogging();
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();
    app.MapServiceShutdown(options.AcceptedKeys);
    app.Run();
```
*`NPCServer/Program.cs:65-74`*

`AddServiceDrainHandler`가 맨 끝에 있다는 것(67행)이 요점이다. 왜 끝에 두는지는 공통 라이브러리 쪽 주석이 설명한다.

```csharp
/// <summary>
/// 종료를 알리고 마무리 작업을 돌린다.
///
/// 호스트는 <see cref="IHostedService"/>를 <b>등록 역순</b>으로 멈춘다. 그래서 이 서비스를 가장 마지막에 등록하면
/// 가장 먼저 멈추고, 그 시점에는 게임 루프·DB 큐·네트워크가 아직 살아 있다 — 마무리 작업이 돌 수 있는 유일한 자리다.
/// </summary>
```
*`SharedObservability/ServiceDrain.cs:26-31`*

호스트는 호스티드 서비스를 **등록 역순으로** 멈춘다. 그래서 `AddServiceDrainHandler`를 마지막에 부르면 직접 등록한 서비스 중 가장 먼저 멈추고, 그 시점에는 게임 루프·DB 큐·네트워크가 아직 살아 있어 마무리 작업(저장·반납)이 돌 수 있다. 반대로 박동(`ServiceHeartbeat`)은 앞쪽에 등록해 가장 나중에 멈추게 한다. 이 두 요구가 `Program.cs`의 **호출 순서**에 걸려 있다. 다음 그림이 12초 동안 그 순서를 보여 준다. 왼쪽 열은 `NPCServer/Program.cs`를 위에서 아래로 읽는 순서이고 오른쪽 열은 그 결과로 쌓이는 호스티드 서비스다.

![서버가 기동하며 Shared가 차례로 붙는 모습: Program.cs 호출 순서와 호스티드 서비스의 시작·종료 순서](../images/ch06-host-composition.svg)

같은 이야기를 시간 순서로 다시 그리면 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant P as Program.cs
  participant H as 호스트
  participant HB as ServiceHeartbeat<br/>(SharedDiscovery)
  participant L as NpcLoop<br/>(서버 고유)
  participant D as ServiceDrainService<br/>(SharedObservability)
  P->>H: AddServiceDiscovery (박동 등록)
  P->>H: AddHostedService(NpcLoop)
  P->>H: AddServiceDrainHandler (맨 마지막)
  Note over H: app.Run() — 등록 순서로 StartAsync
  H->>HB: StartAsync
  H->>L: StartAsync
  H->>D: StartAsync (할 일 없음)
  Note over H: 종료 신호 — 등록 역순으로 StopAsync
  H->>D: StopAsync: drain 시작, readiness 내림
  H->>L: StopAsync
  H->>HB: StopAsync: 등록소에서 지움
```

이 순서가 정말 그렇게 동작하는지는 6.6절 실습에 넣지 않았다. 호스트의 정지 순서는 [25.3.4절](../part6-concurrency/ch25-async-task-cancel.md#2534-백그라운드-서비스의-수명)이 실험으로 확인했고, 거기서 웹 서버 자체(`GenericWebHostService`)가 더 뒤에 등록되어 **가장 먼저** 멈춘다는 것도 확인했다. 그림의 "가장 먼저"는 "직접 등록한 서비스 중에서"라는 뜻이다.

여기서 이 패턴의 **약점**이 보인다. `AddServiceDrainHandler`를 "다른 호스티드 서비스보다 뒤에" 불러야 한다는 규칙은 `ServiceDrain.cs`의 주석과 각 서버의 `Program.cs`의 약속일 뿐이다. 누가 새 호스티드 서비스를 그 뒤에 등록해도 컴파일은 되고 테스트도 통과한다. 그 서비스는 drain보다 **먼저** 멈추므로, 마무리 작업이 도는 동안 이미 멈춰 있을 수 있다. 이 순서를 검사하는 코드는 저장소에 없다(`tests/`에서 `SharedObservability`를 시험하는 파일이 사실상 없다는 것은 [35장](../part7-operations/ch35-testing.md)의 공백 목록과도 같다).

여섯 서버가 어느 호출을 하는지를 한 표로 모으면 다음과 같다. 칸은 `Program.cs`에서 해당 호출이 있는가다(grep으로 확인).

| 호출 (출처 Shared) | Login | Gateway | Field | NPC | DBWorker | CharInfo |
| --- | :-: | :-: | :-: | :-: | :-: | :-: |
| `identity.Validate` (Protocol) | ● | ● | ● | ● | ● | ● |
| `AddGameServerLogging` (Observability) | ● | ● | ● | ● | ● | ● |
| `AddGameServerMetrics` | ● | ▲ | ● | ● | ● | ● |
| `AddGameServerTracing` | ● | ● | ● | ● | ● | ● |
| `AddServiceDrain` | ● | ● | ● | ● | ● | ● |
| `AddHealthChecks` + `AddDrainCheck` | ● | ▲ | ● | ● | ● | ● |
| `AddServiceDrainHandler` | ● | ● | ● | ● | ● | ● |
| `UseGameServerRequestLogging` | ● | — | ● | ● | ● | ● |
| `MapGameServerMetrics` · `MapGameServerHealthChecks` · `MapServiceShutdown` | ● | ▲ | ● | ● | ● | ● |
| `ServiceRegistryConnections.Create` (Discovery) | ● | ● | ● | ● | ● | ● |
| `ResolveAtStartup` | | ● | ● | ● | | ● |
| `AddServiceDiscovery` (자기 등록) | | | ● | ● | ● | |
| `AddRelationalPersistence` (Persistence) | ● | | | | ● | |
| `GameLogClient` 등록 (Observability) | | ● | ● | | | |

● 있음 · ▲ Gateway는 관리 리스너 안에서 호출 · — 없음(웹 호스트가 아니라 요청 로깅 미들웨어가 없다). 표에서 읽을 점 몇 가지다.

- **자기 등록(`AddServiceDiscovery`)을 하는 서버는 DBWorker·Field·NPC뿐**이다. Login·Gateway·CharacterInfo는 남을 찾기만 한다(Login은 `ServiceRegistry`를 직접 써서 채널 목록을 읽는다). CharacterInfo는 월드에 속하지 않는 전역 서비스라 등록할 자리가 없다(`CharacterInfoServer/Program.cs:32-33` 주석).
- **`ServiceRegistryConnections.Create`를 부르는 곳이 여섯 군데**이고 모두 `Program.cs`다. 거의 같은 몇 줄이 서버마다 복사되어 있다(6.3.8절).
- **`GameLogClient`를 붙이는 서버는 Field와 Gateway** 둘이다. DB에 직접 닿지 않는 서버가 게임 로그를 DBWorker로 보내는 통로다(32장).

Gateway는 구조가 다르다. 웹 호스트가 아니라서 **관측 일부를 본체에, 일부를 별도 리스너 안에** 붙인다.

```csharp
    builder.AddGameServerLogging(identity.ServiceId);
    // 추적기는 리스너가 아니라 Gateway 본체에 붙는다. span을 만드는 자리가 TCP 패킷 처리 스레드이기 때문이다.
    builder.AddGameServerTracing(identity.ServiceId, [GatewayTracing.ActivitySourceName]);
    // Gateway는 웹 호스트가 아니므로 /metrics와 /health를 열려면 최소 HTTP 리스너가 따로 필요하다.
    // 수집기도 그 리스너의 DI에 담아야 MapGameServerMetrics가 같은 MeterProvider를 읽는다.
    builder.AddAdminEndpoints(gateway.AdminPort,
        (host, admin) =>
        {
            admin.AddGameServerMetrics(identity.ServiceId, GatewayMetrics.MeterName);
```
*`GatewayServer/Program.cs:44-52`*

로깅(44행)과 추적(46행)은 Gateway 본체에 붙는다. 추적을 만드는 자리가 TCP 패킷 처리 스레드이기 때문이다. 메트릭과 헬스체크(52행~)는 `AddAdminEndpoints`가 띄우는 **별도 `WebApplication`의 DI**에 붙고, 그 안에서 본체의 싱글턴(`RedisTokenStore` 등)을 꺼내 넘긴다. 이 구조의 이유와 위험(`IHostApplicationLifetime`이 둘인 문제)은 [32.3.6절](../part7-operations/ch32-observability.md#3236-관리-엔드포인트와-internal-api)에 있다. 여기서는 **같은 확장 메서드가 서로 다른 호스트 모양에서도 같은 이름으로 쓰인다**는 점만 기억하자. 여섯 서버의 `Program.cs`를 읽는 사람이 "여기서는 로그를 어떻게 붙였지"를 찾지 않아도 된다는 것이 이 패턴의 이득이다.

---
### 6.3.5 빌드 정책: 한 곳에서 정하는 것들

규칙을 글로만 적으면 어긴다. 빌드 도구가 대신 막아 주는 규칙이 이 저장소의 빌드 정책이다. 파일은 네 개다.

**① `Directory.Build.props`: 저장소 전체의 공통 속성.**

```xml
  <!--
    저장소 전 프로젝트에 적용되는 공통 빌드 설정.
    이 파일은 .csproj 본문보다 먼저 로드되므로, 개별 프로젝트가 같은 속성을 다시 쓰면 그쪽이 이긴다.
  -->
  <PropertyGroup>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
```
*`Directory.Build.props:3-11`*

MSBuild는 프로젝트를 읽기 전에 폴더를 위로 올라가며 이 이름의 파일을 찾아 먼저 읽는다. 그래서 22개 프로젝트가 모두 이 세 줄을 받는다. 가장 무거운 줄은 `TreatWarningsAsErrors`다. **경고가 하나라도 있으면 빌드가 실패한다.** `Nullable=enable`은 "이 변수는 null일 수 있다/없다"를 컴파일러가 따지게 하는 설정이라, 켜 두면 null 관련 경고가 많이 나오고 이 경고가 오류가 된다. 아래 ④에서 보듯 이 정책은 예외를 둔 곳이 있다.

**② `Directory.Packages.props`: 패키지 버전의 한 곳.**

```xml
  <ItemGroup Label="TestClient(Windows 전용)">
    <!--
      원래 TestClient.csproj 가 3.8.* 부동 버전으로 잡고 있었지만 중앙 패키지 관리는 부동 버전을
      허용하지 않는다(NU1011). 지금 실제로 복원되던 버전 그대로 고정했다.
    -->
    <PackageVersion Include="MonoGame.Framework.WindowsDX" Version="3.8.5.1" />
    <PackageVersion Include="MonoGame.Content.Builder.Task" Version="3.8.5.1" />
    <PackageVersion Include="Svg.Skia" Version="5.1.1" />
    <PackageVersion Include="SkiaSharp.NativeAssets.Win32" Version="3.119.2" />
  </ItemGroup>
```
*`Directory.Packages.props:47-56`*

48~51행의 주석이 이 정책의 한 단면을 보여 준다. 중앙 패키지 관리는 `3.8.*`처럼 **떠다니는 버전을 허용하지 않는다**(NU1011). 그래서 그때 실제로 복원되던 버전을 그대로 못 박았다. 이 파일의 28개 `PackageVersion`은 모두 어느 `.csproj`에서든 참조되고(선언만 있고 쓰이지 않는 패키지는 0개), `.csproj`가 쓰는 `PackageReference`도 모두 여기에 선언되어 있다(짝이 없는 것은 0개). 스크립트로 두 방향을 모두 대조했다. 단 "참조된다"는 것과 "코드가 쓴다"는 것은 다르다. 6.5절에서 참조만 있고 쓰이지 않는 패키지를 찾는다.

**③ `global.json`: SDK 버전 고정.**

```json
{
  "sdk": {
    "version": "10.0.400",
    "rollForward": "latestFeature"
  }
}
```
*`global.json:1-6`*

이 저장소의 어디서든 `dotnet`은 SDK **10.0.400 이상 10.0.x 중 가장 높은 것**을 쓴다(`rollForward: latestFeature`). 그보다 낮거나 없으면 실행 자체가 안 된다(6.4.5절). 같은 컴퓨터에 SDK가 여럿 깔려 있어도(이 장을 쓴 컴퓨터에는 10.0.100-rc.1, 10.0.100, 10.0.400이 있다) 이 폴더 안에서는 10.0.400이 선택된다.

**④ 프로젝트가 정책을 되돌리는 곳.** `Directory.Build.props`의 주석이 이미 적었다. 개별 프로젝트가 같은 속성을 다시 쓰면 그쪽이 이긴다. 이 저장소에서 정책을 되돌린 곳은 네 곳이다. `grep`으로 모든 `.csproj`, `.props`, `.cs`를 찾았고(`NoWarn`과 `#pragma warning disable`는 **0건**) 예외는 아래뿐이다.

```xml
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <!--
      Directory.Build.props 의 Nullable=enable 을 여기서만 되돌린다.
      켜면 경고 22개(대부분 CS8618)가 나오고 TreatWarningsAsErrors 와 겹쳐 빌드가 깨진다.
      nullable 주석을 제대로 붙이는 마이그레이션은 별도 작업으로 남긴다.
    -->
    <Nullable>disable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
  </PropertyGroup>
```
*`GatewayServer/GatewayServer.csproj:3-13`*

| 프로젝트 | 되돌린 것 | 이유(파일의 주석) |
| --- | --- | --- |
| `GatewayServer` | `Nullable=disable`, `ImplicitUsings=disable` | 켜면 경고 22개(대부분 CS8618)가 나온다 |
| `LoginServer` | `Nullable=disable` | 켜면 경고 49개 |
| `TestClient` | `Nullable=disable` | 켜면 경고 93개 |
| `Benchmarks` | `TreatWarningsAsErrors=false` | BenchmarkDotNet의 생성 코드 경고 때문에 빌드가 멈춘다 |

세 프로젝트가 null 검사를 끄고 있다는 것은 **공통 라이브러리의 null 표시가 그 프로젝트에서 의미가 없다**는 뜻이기도 하다. `SharedProtocol`은 "이 필드는 비어 올 수 있는가"를 계약의 일부로 표시했는데, 가장 큰 두 서버(Gateway·Login)와 클라이언트가 그 표시를 읽지 않고 쓴다. 파일의 주석은 이 상태를 "별도 작업으로 남긴다"고 숨기지 않았다.

**⑤ 분석기와 스타일.** 정책에 포함되지 않은 것도 있다. `AnalysisLevel`·`EnableNETAnalyzers`·`AnalysisMode`를 설정한 곳은 없다(검색으로 확인). 컴파일러 경고와 .NET SDK의 기본 분석기만 돈다. 코드 스타일은 `.editorconfig`가 맡는데, 그 파일은 스스로 강제하지 않겠다고 적었다.

```
# 저장소 공통 코드 스타일. 지금 코드베이스에 이미 자리잡은 관례를 글로 옮긴 것이다.
#
# 스타일 규칙의 심각도는 suggestion/silent 로만 둔다.
# Directory.Build.props 가 TreatWarningsAsErrors=true 를 켜 두었으므로 여기서 warning 이상을
# 쓰면 기존 코드가 그대로 빌드 실패로 바뀐다. 스타일은 편집기에서 안내만 하고 빌드는 막지 않는다.
```
*`.editorconfig:1-5`*

스타일 규칙의 심각도가 `suggestion`·`silent`뿐이라 편집기에서 안내만 하고 빌드는 막지 않는다. `warning` 이상으로 올리는 순간 `TreatWarningsAsErrors` 때문에 기존 코드가 한꺼번에 빌드 실패로 바뀌기 때문이다. 이 선택이 틀렸다는 뜻이 아니다. 다만 **스타일이 지켜지는지는 사람이 본다**는 뜻이다.

NuGet의 취약점 점검(NuGet Audit)도 이 정책 안에 들어간다. [34.10.2절](../part7-operations/ch34-security-cheat.md#34102-공급망-어떤-코드를-가져다-쓰는가)은 "NU1901~NU1904 경고가 `TreatWarningsAsErrors` 때문에 빌드 실패로 바뀌는지는 직접 확인하지 못했다"고 적었다. 이 장이 그것을 확인했다. 알려진 취약점이 있는 패키지를 일부러 넣으면 **빌드가 실패한다**(6.4.4절).

정리하면 다음과 같다.

| 정책 | 정하는 곳 | 어기면 | 이 장에서 확인한 방법 |
| --- | --- | --- | --- |
| 경고는 오류 | `Directory.Build.props` | CS 오류로 빌드 실패 | 실험 D (6.4.6절) |
| 패키지 버전 한 곳 | `Directory.Packages.props` | `NU1008`·`NU1010` | 실험 C (6.4.4절) |
| 패키지 다운그레이드 금지 | NuGet 기본(경고) + 위 정책(오류) | `NU1605` | 실험 C4 |
| 취약 패키지 금지 | NuGet Audit + 위 정책 | `NU1903` | 실험 F |
| SDK 버전 | `global.json` | `dotnet`이 실행되지 않음 | 실험 G (6.4.5절) |
| 참조 방향 | **없음** | 아무 일도 없음 | 실험 A (6.4.2절) |

마지막 줄이 이 장의 가장 중요한 관찰이다. 빌드 정책은 **버전과 경고에는 강하고 구조(누가 누구를 참조하는가)에는 약하다.**

### 6.3.6 NuGet 패키지 지도

패키지는 28개이고 모두 `Directory.Packages.props`가 버전을 정한다. 아래 표는 `.csproj`의 `PackageReference`(직접 참조)를 스크립트로 모은 것이다. "누가"는 직접 참조하는 프로젝트다.

| 패키지 | 버전 | 용도 | 직접 참조하는 프로젝트 |
| --- | --- | --- | --- |
| MemoryPack | 1.21.4 | TCP 패킷 직렬화 (4장) | SharedProtocol, GatewayServer, TestClient, EndToEndChecks, LoadClient |
| SuperSocketLite2 | 0.22.0 | TCP 서버·세션·수신 필터 (5장) | GatewayServer |
| StackExchange.Redis | 2.9.32 | Redis 클라이언트 (9장) | 서버 6종 전부, SharedDiscovery |
| CloudStructures | 3.4.2 | Redis 위의 래퍼 | GatewayServer, LoginServer (**쓰이지 않음**, 6.5절) |
| Microsoft.Data.Sqlite | 10.0.11 | SQLite 드라이버 | SharedPersistence, EndToEndChecks, DatabaseBackup, DatabaseMigrator, DataPipeline |
| MySqlConnector | 2.6.1 | MySQL 드라이버 | SharedPersistence, LoginServer |
| Npgsql | 9.0.4 | PostgreSQL 드라이버 | SharedPersistence |
| SqlKata, SqlKata.Execution | 4.0.1 | 쿼리 빌더 | SharedPersistence, LoginServer |
| Microsoft.Extensions.Hosting | 10.0.8 | 일반 호스트 (Gateway는 웹 호스트가 아니다) | GatewayServer |
| Serilog.AspNetCore | 10.0.0 | 구조화 로그 | SharedObservability |
| Serilog.Sinks.Async | 2.1.0 | 비동기 싱크 | SharedObservability |
| OpenTelemetry.Extensions.Hosting, .Instrumentation.AspNetCore, .Instrumentation.Http, .Instrumentation.Runtime, .Exporter.OpenTelemetryProtocol | 1.18.0 | 메트릭·추적 계측과 OTLP 내보내기 | SharedObservability |
| OpenTelemetry.Exporter.Prometheus.AspNetCore | **1.18.0-beta.1** | `/metrics` 노출 (베타 버전) | SharedObservability |
| xunit, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk, coverlet.collector | 2.9.3 · 3.1.5 · 17.14.1 · 6.0.4 | 단위 테스트 | UnitTests |
| Microsoft.Extensions.TimeProvider.Testing | 10.7.0 | 가짜 시계 `FakeTimeProvider` | UnitTests, ImplementationChecks |
| BenchmarkDotNet | 0.15.4 | 마이크로 벤치마크 | Benchmarks |
| MonoGame.Framework.WindowsDX, MonoGame.Content.Builder.Task | 3.8.5.1 | 테스트 클라이언트 화면 | TestClient |
| Svg.Skia, SkiaSharp.NativeAssets.Win32 | 5.1.1 · 3.119.2 | SVG를 PNG로 바꾸는 도구 | AssetGen |

이 저장소에는 Dapper 같은 마이크로 ORM이 **없다.** DB 접근은 ADO.NET(`DbConnection`·`DbCommand`)과 SqlKata가 한다(검색으로 확인: `Dapper`는 0건). EF Core도 없다. 이 선택은 DB 방언을 직접 통제하려는 것이고 30장이 다룬다.

패키지가 **어느 프로젝트를 거쳐 서버에 오는지**를 그림으로 그리면 다음과 같다. 왼쪽 열(Shared)의 패키지는 `ProjectReference`를 따라 서버로 **전이**된다.

![NuGet 패키지 지도: Shared가 들이는 것, 서버가 직접 추가하는 것, tests·tools·클라이언트](../images/ch06-package-map.svg)

실제 패키지 목록은 `dotnet list package`가 보여 준다. 복사본에서 GatewayServer에 돌렸다(직접 실행).

```text
Project 'GatewayServer' has the following package references
   [net10.0]:
   Top-level Package                   Requested   Resolved
   > CloudStructures                   3.4.2       3.4.2
   > MemoryPack                        1.21.4      1.21.4
   > Microsoft.Extensions.Hosting      10.0.8      10.0.8
   > StackExchange.Redis               2.9.32      2.9.32
   > SuperSocketLite2                  0.22.0      0.22.0
```

`GatewayServer.csproj`가 직접 선언한 다섯 개뿐이다. Serilog와 OpenTelemetry는 이 목록에 없다. `--include-transitive`를 붙이면 전이된 것까지 나온다. FieldServer에서 그렇게 돌려 보면(직접 실행) `MemoryPack`, `MemoryPack.Core`, `MemoryPack.Generator`, `Serilog`, `Serilog.AspNetCore`, `Serilog.Extensions.Hosting` 등이 **서버의 `.csproj`에 한 줄도 없는데** 목록에 들어와 있다. 이것이 전이 의존이다.

전이 의존은 편리하지만 **계약이 아니다.** 서버의 `.csproj`만 읽어서는 그 서버가 무엇에 기대는지 모른다. 어느 날 `SharedObservability`가 Serilog를 걷어 내면 서버의 `using Serilog;`가 조용히 깨진다. 6.4.3절의 실험이 바로 이 사정을 보여 준다.

### 6.3.7 코드 공유의 비용

공유는 공짜가 아니다. 이 저장소에서 실제로 보이는 비용을 다섯 가지로 정리한다.

**비용 ① 재배포 단위가 서버마다 따로다.** 서버 여섯을 `dotnet publish`하면 각 서버 폴더가 자기가 참조하는 Shared DLL을 **사본으로** 들고 나온다. 이 장이 복사본에서 서버 여섯을 Release로 publish하고 DLL의 MD5를 비교했다(직접 실행).

![서버 폴더마다 들어 있는 Shared 사본: 같은 빌드에서 나온 사본은 같은 바이트](../images/ch06-publish-copies.svg)

표의 같은 열은 같은 바이트다. 한 번의 빌드에서 나왔기 때문이다. 그러나 배포는 서버 폴더 단위이고, 한 서버를 먼저 배포하고 다른 서버를 나중에 배포하는 시간 동안 **서버마다 다른 `SharedProtocol.dll`이 같이 돈다.** 패킷 형식과 DTO가 바뀐 라이브러리라면 그 사이에 서로의 바이트를 읽는 순간이 생긴다. 롤링 배포에서 서버끼리 어떻게 버전을 맞추는지는 [33.5.2절](../part7-operations/ch33-deploy-shutdown-backup.md#3352-서버와-클라이언트-버전의-공존)이 다룬다. 서버 사이 HTTP 본문(JSON)과 서버·클라이언트 사이 패킷(MemoryPack)의 호환 규칙은 [4.4절](ch04-packets.md#44-호환성과-버전-서버와-클라이언트는-같은-순간에-바뀌지-않는다)이 다룬다. 이 장이 보태는 사실은 하나다. **"공통 라이브러리를 고친다"는 말은 곧 "그것을 참조하는 서버 폴더 전부를 다시 만든다"는 말이다.** Shared 변경이 영향을 주는 서버 수가 표의 열마다 다르다. `SharedProtocol`은 6개, `SharedWorld`는 4개, `SharedPersistence`는 2개다.

**비용 ② 한 라이브러리가 모든 것을 끌고 간다.** `SharedProtocol`은 13개 프로젝트가 참조한다. 이 라이브러리에 DTO 한 줄을 더하면 서버 6개, `SharedObservability`, `TestClient`, 테스트 5개가 다시 컴파일된다. `SharedObservability`는 `SharedProtocol`에 기대므로 **로그 라이브러리의 빌드가 패킷 DTO 변경에 흔들린다.** `GameLogClient` 하나가 쓰는 `GameEventRecord` 때문이다.

**비용 ③ 솔루션 밖의 소비자는 깨져도 모른다.** `TestClient`는 `SharedProtocol`과 `SharedWorld`를 참조하지만 `MMORPG.slnx`에 없다(6.2.1절). `dotnet build MMORPG.slnx`는 Shared의 공개 API를 바꿔 `TestClient`가 깨져도 성공한다. 그 사실을 알려 주는 것은 `Run-Checks.ps1`의 Windows 전용 단계뿐이다.

```powershell
# MMORPG.slnx 가 전 프로젝트를 담으므로 프로젝트 목록을 여기서 관리하지 않는다.
# 단 아래 둘은 Windows 전용이라 솔루션에서 빠져 있다(이유는 MMORPG.slnx 주석 참고).
$windowsOnlyProjects = @(
    "TestClient/TestClient.csproj",
    "TestClient/tools/AssetGen/AssetGen.csproj"
)
```
*`tools/local/Run-Checks.ps1:8-13`*

```powershell
    dotnet build "MMORPG.slnx" --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Build failed: MMORPG.slnx" }

    foreach ($project in $windowsOnlyProjects) {
        dotnet build $project --no-restore
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
    }
```
*`tools/local/Run-Checks.ps1:27-33`*

즉 이 저장소의 "전체 빌드 통과"는 두 가지 뜻이 있다. 솔루션 빌드(20개 프로젝트)와 `Run-Checks.ps1`(22개 프로젝트). 이 스크립트를 돌리지 않고 `dotnet build MMORPG.slnx`만 돌린 사람은 TestClient가 깨졌는지 모른다. 이 저장소에는 CI 설정 파일이 없어서(README도 CI를 의도적으로 두지 않았다고 적었다) 이 스크립트를 돌리는 것은 사람의 몫이다.

**비용 ④ 공개 표면이 소비자 전체에 보인다.** `TestClient`는 `SharedProtocol` 전체를 참조하므로 서버끼리만 쓰는 운영 DTO(`OpsDtos`)와 내부 키 처리(`InternalKeyRing`)까지 클라이언트 빌드에 들어간다. 비밀은 들어 있지 않지만, 클라이언트를 외부에 배포하는 순간 **내부 API의 모양**이 공개된다. 상용이라면 클라이언트용 계약과 서버 내부 계약을 별도 라이브러리로 나눈다(6.5절).

**비용 ⑤ 정적 상태는 프로세스마다 하나씩 생긴다.** `MapCatalog`는 프로세스마다 맵 파일을 한 번 읽어 정적으로 든다. 같은 `SharedWorld` DLL이라도 Field와 Gateway는 **각자** 읽고 각자 `MapDataVersion`을 계산한다. 그 값이 같은지가 곧 두 프로세스가 같은 맵을 보고 있는지의 증거이고, 그래서 서버 사이 링크가 이 값을 비교한다. 다만 시험 쪽에서는 불편하다. 정적 `Lazy`는 한 프로세스에서 한 번만 읽으므로, 맵 자료를 바꿔 가며 시험하려면 환경 변수(`MMORPG_MAP_DIR`)를 바꿔 프로세스를 새로 띄워야 한다(23장 실습이 그렇게 했다). `DatabaseWriteGate`도 정적 세마포어라서 같은 프로세스 안의 SQLite 쓰기만 직렬화한다. 다른 프로세스까지는 막지 못한다(코드에서 도출). 게이트의 효과는 [30.4.5절](../part7-operations/ch30-db-layer-migration.md#3045-sqlite의-파일-잠금-게이트가-있을-때와-없을-때)이 실험으로 보였다.

### 6.3.8 중복 구현이 남은 곳

공통 라이브러리가 있는데도 복사해서 쓰는 곳이 있다. 네 가지를 찾았다. 규칙 두 번째(서버는 서로를 참조하지 않는다)가 **중복의 원인이 되는 경우**가 있어서, 원인을 함께 본다.

#### 중복 ① Redis 키 이름: LoginServer의 상수와 Gateway의 문자열

LoginServer는 Redis 키 이름을 한 클래스에 모았다.

```csharp
using System;

namespace LoginServer.Infrastructure.Redis;

// 주의: Redis 키 포맷과 TTL은 같은 Redis를 공유하는 다른 서버와 반드시 일치해야 한다.
//       값을 바꾸면 다른 서버가 토큰을 찾지 못한다.

public static class RedisKeyDefs
{
    public static String LoginKey(Int64 accountId) => $"login:{accountId}";
    public static String LoginGeneration(Int64 accountId) => $"login-generation:{accountId}";
    public static String FieldTicket(String tokenHash) => $"field-ticket:{tokenHash}";
    public static String OnlineAccount(Int64 accountId) => $"online-account:{accountId}";
    public static String HttpRequest(Int64 accountId) => $"http-request:{accountId}";
    public static String QueueStream(Int64 accountId) => $"login-queue-stream:{accountId}";
    public static String LoginFailures(String email) => $"login-failures:{email}";
    public static String LoginLock(String email) => $"login-lock:{email}";
```
*`LoginServer/Infrastructure/Redis/RedisKeys.cs:1-17`*

주석이 약속한다. "키 포맷과 TTL은 같은 Redis를 공유하는 다른 서버와 반드시 일치해야 한다." 그런데 **같은 키를 읽고 지우는 Gateway는 이 상수를 쓰지 않는다.** 문자열을 직접 쓴다.

```csharp
            var owner = Guid.NewGuid().ToString("N");
            var result = (RedisResult[])_connection.GetDatabase().ScriptEvaluate(ConsumeScript,
                [$"field-ticket:{TokenHash(ticket)}", $"login-generation:{accountId}", $"online-account:{accountId}"], [owner, _leaseMilliseconds, accountId]);
```
*`GatewayServer/Redis/RedisTokenStore.cs:40-42`*

`$"field-ticket:{TokenHash(ticket)}"`, `$"login-generation:{accountId}"`, `$"online-account:{accountId}"`가 Login의 `RedisKeyDefs.FieldTicket`·`LoginGeneration`·`OnlineAccount`와 **같은 글자**여야 한다. 53행과 104행에도 `$"online-account:{accountId}"`가 또 있다. 이 키들이 어긋나면 Gateway가 티켓을 영영 찾지 못한다(9장). 어긋남을 잡는 테스트도 없다(`tests/`에서 두 문자열을 검색해 `field-ticket`·`online-account`가 0건임을 확인했다).

왜 복사했을까. Gateway는 `LoginServer`를 참조할 수 없기 때문이다(규칙 ②).

```mermaid
flowchart LR
  subgraph L["LoginServer"]
    K["RedisKeyDefs<br/>키 이름 8개와 TTL"]
  end
  subgraph G["GatewayServer"]
    S["RedisTokenStore<br/>키 이름을 문자열로 직접 씀"]
  end
  R[("게임 Redis<br/>field-ticket:해시<br/>online-account:계정")]
  K -->|"티켓 발급: 쓴다"| R
  S -->|"티켓 소비: 읽고 지운다"| R
  G -. "LoginServer를 참조할 수 없다<br/>그래서 이름을 복사했다" .-> L
```

해결책은 키 이름과 TTL을 **둘 다 참조할 수 있는 곳**으로 옮기는 것이다. `SharedProtocol`(서버 사이의 계약을 모아 둔 곳)이 가장 가깝다. 새 라이브러리를 만드는 것은 지나치다(YAGNI). 이 장은 이것을 **제안**으로만 남기고 코드를 바꾸지 않았다.

#### 중복 ② Lua 스크립트

"내가 쥔 값일 때만 지운다" 스크립트가 두 곳에 있다. 글자만 조금 다를 뿐 같다.

```csharp
    private const string ReleaseIfOwnerScript = "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end return 0";
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:19`*

```csharp
    private const string ReleaseScript = "if redis.call('GET',KEYS[1]) == ARGV[1] then return redis.call('DEL',KEYS[1]) end return 0";
```
*`GatewayServer/Redis/RedisTokenStore.cs:18-18`*

이 두 줄은 공백 말고 같다. "갱신" 스크립트도 한 단어 차이(`EXPIRE` 대 `PEXPIRE`)로 두 곳에 있다(`RedisStore.cs:20`, `RedisTokenStore.cs:17`). 소유자 확인과 삭제를 한 번의 왕복으로 하려고 Lua로 쓴 이유는 [9.3.5절](../part3-entry/ch09-redis-ticket.md#935-계정-lease-갱신하고-소유자일-때만-반납한다)이 다룬다. 여기서는 **같은 Lua가 두 서버에 복사되어 있다**는 사실만 적는다. 키 이름과 같은 이유(서버 → 서버 참조 금지)로 생긴 중복이다.

#### 중복 ③ DB 재시도 루프: 같은 서버 안의 여섯 복사본

DBWorker의 리포지터리마다 `RetryDatabaseFailureAsync`라는 같은 이름의 메서드가 있다. 세어 보면 여섯이다(Character·Combat·Economy·Gm·Npc·Quest). 하나를 보자.

```csharp
    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)CharacterServiceResult.DatabaseFailure || attempt == 3)
            {
                return last;
            }

            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(RetryDelay(attempt), token);
        }

        return last!;
    }

    /// <summary>지수 백오프 + 지터. 같은 순간에 실패한 요청들이 한꺼번에 다시 몰리지 않게 한다.</summary>
    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20));
```
*`DBWorkerServer/CharacterRepository.cs:543-563`*

같은 메서드가 `NpcRepository.cs`에서는 한 줄 압축된 모양으로 있다.

```csharp
    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(
        Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)CharacterServiceResult.DatabaseFailure || attempt == 3) return last;
            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(RetryDelay(attempt), token);
        }

        return last!;
    }

    /// <summary>지수 백오프 + 지터. 같은 순간에 실패한 요청들이 한꺼번에 다시 몰리지 않게 한다.</summary>
    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20));
```
*`DBWorkerServer/NpcRepository.cs:303-320`*

`CombatRepository`·`EconomyRepository`·`GmRepository`·`QuestRepository`는 지연 계산식 `20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20)`을 `Task.Delay` 안에 그대로 쓴다. 여기에 `AnomalyRepository`는 지수가 아닌 선형 지연(`20 * attempt`)을 쓰는 변종이 하나 더 있다. 이 중복은 **공통 라이브러리가 필요한 중복이 아니다.** 여섯 곳이 **모두 `DBWorkerServer` 안에** 있다. 이 복사본들은 `DBWorkerServer` 안의 도우미 하나로 합치는 것이 맞고, Shared 라이브러리를 늘릴 일이 아니다(6.3.9절의 결정 가이드 1번). 재시도 정책의 약점(오류 종류를 가리지 않고 3회 재시도)은 [30.5절](../part7-operations/ch30-db-layer-migration.md#305-이-저장소가-단순화한-것과-못-한-것)이 지적했다.

#### 중복 ④ 호스트 구성 보일러플레이트

6.3.4절의 표에서 본 대로 여섯 서버의 `Program.cs`에는 같은 몇 줄이 복사되어 있다.

- **내부 키 꾸러미 읽기**: `InternalKeyRing.FromPairs(...GetChildren().Select(...))`가 여섯 서버에 한 번씩 있다.
- **ServiceIdentity 읽기와 월드 일치 검사**: `GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ...`가 여섯, 그 뒤 "월드가 옵션과 같은가" 검사가 DBWorker·Field·Gateway·NPC 네 서버에 같은 문장(`"... ServiceIdentity world does not match ... world."`)으로 있다.
- **등록소 연결 만들기와 `ResolveAtStartup`**: CharacterInfo·Field·Gateway·NPC 네 서버가 거의 같은 여섯 줄을 가지고 있다.

```csharp
    using (var startupLoggers = LoggerFactory.Create(logging => logging.AddSerilog()))
    {
        // 등록소는 게임 Redis 와 나눌 수 있고, 여러 대에 이중으로 쓸 수도 있다.
        var registryConnections = ServiceRegistryConnections.Create(
            builder.Configuration[ServiceRegistryConnections.ConfigurationKey], redis, startupLoggers.CreateLogger("discovery"));
        builder.Services.AddSingleton(registryConnections);
        foreach (var world in options.Worlds)
            world.DbWorkerBaseUrl = ServiceDiscoveryExtensions.ResolveAtStartup(registryConnections, startupLoggers, world.WorldId, "db-worker", world.DbWorkerBaseUrl);
    }
```
*`CharacterInfoServer/Program.cs:35-43`*

```csharp
    using (var startupLoggers = LoggerFactory.Create(logging => logging.AddSerilog()))
    {
        var registryConnections = ServiceRegistryConnections.Create(
            builder.Configuration[ServiceRegistryConnections.ConfigurationKey], redis, startupLoggers.CreateLogger("discovery"));
        builder.Services.AddSingleton(registryConnections);
        options.DbWorkerUrl = ServiceDiscoveryExtensions.ResolveAtStartup(registryConnections, startupLoggers, options.WorldId, "db-worker", options.DbWorkerUrl);
    }
```
*`FieldServer/Program.cs:58-64`*

두 블록은 변수 이름 몇 개만 다르다. 그런데 `SharedDiscovery`에는 이 일의 첫 줄을 대신하는 `AddServiceRegistryConnections` 확장 메서드가 **이미 있다**(6.3.3절). 아무도 쓰지 않는다. 공통화를 시작했다가 서버들이 따라오지 않은 흔적이다. 이 중복의 위험은 "한 서버에서만 고치고 나머지를 잊는 것"이다. 예를 들어 등록소 연결 생성 방식을 바꾸면 여섯 곳을 모두 찾아 고쳐야 한다.

네 가지 중복을 한 표로 모은다.

| 중복 | 복사본 | 원인 | 어디에 합칠 것인가 |
| --- | --- | --- | --- |
| Redis 키 이름과 TTL | Login(상수) ↔ Gateway(문자열) | 서버 → 서버 참조 금지 | `SharedProtocol` (제안) |
| `ReleaseIfOwner`·`RenewIfOwner` Lua | Login ↔ Gateway | 같음 | 같음 |
| DB 재시도 루프 | `DBWorkerServer` 안 6곳(+변종 1) | 한 서버 안의 복사 | `DBWorkerServer` 안 도우미 |
| `Program.cs` 보일러플레이트 | 서버 6곳(네 가지 조각) | 확장 메서드 미사용 | 이미 있는 `AddServiceRegistryConnections` 등 |

### 6.3.9 새 코드를 어디에 두는가

새 코드를 쓰기 전에 아래 순서로 물어 보면 대부분 답이 나온다. 첫 질문이 가장 중요하다. **처음에는 쓰는 곳에 둔다.** 두 번째 사용자가 생길 때 올린다. 이것이 이 저장소의 [YAGNI 원칙](../../AGENTS.md)과 같은 방향이다. "나중에 쓸 것 같아서" 공통에 두는 것은 비용 ①~⑤를 지금 지불하고 이득은 미래로 미루는 일이다.

```mermaid
flowchart TD
  A["새 코드가 필요하다"] --> B{"쓰는 프로세스 종류가<br/>하나뿐인가?"}
  B -- 예 --> B1["그 서버 프로젝트 안에 둔다<br/>(같은 서버 안의 중복도 여기서 푼다)"]
  B -- 아니오 --> C{"네트워크·프로세스 경계를<br/>넘는 계약인가?<br/>패킷·DTO·ID·키·오류 코드"}
  C -- 예 --> C1["SharedProtocol"]
  C -- 아니오 --> D{"DB 드라이버를<br/>직접 만지는가?"}
  D -- 예 --> D1["SharedPersistence<br/>참조는 Login·DBWorker로 유지"]
  D -- 아니오 --> E{"무엇에 관한 코드인가?"}
  E -- "맵·월드 자료" --> E1["SharedWorld"]
  E -- "서비스 찾기·등록" --> E2["SharedDiscovery"]
  E -- "로그·지표·헬스·종료" --> E3["SharedObservability"]
  E -- "어디에도 안 맞는다" --> F["새 Shared를 만들기 전에<br/>정말 둘 이상이 쓰는지 다시 센다"]
```

체크리스트로 쓰려면 아래 표를 쓴다. 각 질문에 "예"가 나오면 오른쪽 조치를 취한다.

| 질문 | "예"라면 |
| --- | --- |
| 쓰는 서버가 하나뿐인가? | 그 서버 프로젝트에 둔다. 공통에 올리지 않는다 |
| 네트워크로 오가는 것(바이트·JSON)의 모양인가? | `SharedProtocol`에 둔다. 양쪽이 같은 정의를 쓰는 것이 목적이다. 4장의 호환성 규칙을 먼저 읽는다 |
| 서버가 서로의 이름·키·TTL을 맞춰야 하는가? | 한 서버에 두면 다른 서버가 못 쓴다(규칙 ②). `SharedProtocol`을 먼저 의심한다 |
| DB 드라이버(`DbConnection` 등)를 만지는가? | `SharedPersistence` 또는 `DBWorkerServer`/`LoginServer` 안. **Field·Gateway·NPC·CharacterInfo가 이 참조를 얻게 되면 30장의 경계가 깨진다** |
| 정적 변수·파일 읽기·전역 설정(`Log.Logger`)이 있는가? | 비용 ⑤를 먼저 따진다. 라이브러리가 아니라 **프로세스마다** 상태가 생긴다 |
| 서버·Shared가 시험·도구 코드를 필요로 하는가? | 안 된다(규칙 ④). 시험 코드는 `tests/`에, 도구는 `tools/`에 둔다 |
| 외부 패키지가 새로 필요한가? | `Directory.Packages.props`에 `PackageVersion`을 한 줄 더하고, 그 패키지를 **가장 좁은 프로젝트**에서만 `PackageReference`로 참조한다. 넓은 Shared에 두면 모든 서버에 전이된다 |
| 클라이언트 빌드에도 들어가는가? | `SharedProtocol`·`SharedWorld`는 들어간다. 서버 전용 비밀·운영 계약은 여기에 두지 않는다 |

예를 네 개 들어 본다.

1. **새 패킷 `GuildInvite`를 추가한다.** 클라이언트와 Gateway가 모두 읽는 바이트다 → `SharedProtocol`(`Messages.cs`에 DTO, `PacketId.cs`에 번호). ID 대역 규칙([4.3.3절](ch04-packets.md#433-패킷-id-대역-번호만-보고-누구의-것인지-안다))과 호환성 규칙을 따른다.
2. **Field에서만 쓰는 시야 계산 보조 함수.** 한 서버만 쓴다 → `FieldServer` 안. 나중에 NPCServer가 같은 계산이 필요해지면 그때 `SharedWorld`로 올릴지 따진다.
3. **DB 재시도 루프 여섯 복사본을 합친다.** `DBWorkerServer` 안의 중복이다 → `DBWorkerServer`에 도우미 하나. `SharedPersistence`에 올리면 소비자가 Login까지 늘어나 의미가 달라진다.
4. **Gateway와 Login이 같은 Redis 키 이름을 쓴다.** 두 서버가 맞춰야 하는 계약이고 서로 참조할 수 없다 → `SharedProtocol`로 올리는 것을 검토한다. 이 경우만 "한 서버 안에 둔다"가 불가능하다.

---
## 6.4 실패했을 때 일어나는 일

이 장의 "실패"는 서버가 죽는 사건이 아니라 **빌드와 구조가 어긋나는 사건**이다. 복사본에서 일부러 규칙을 어겨 보고 무엇이 막아 주는지 확인했다. 아래 실험은 모두 이 장이 직접 실행한 것이고(저장소 파일은 건드리지 않았다), 오류 코드는 `dotnet`이 낸 그대로다. 메시지 언어는 환경에 따라 다르므로 `NU1008` 같은 **코드**로 찾는다.

```mermaid
flowchart LR
  A["csproj·props 수정"] --> B["복원(restore)<br/>MSB4006 · NU1008 · NU1010<br/>NU1605 · NU1903"]
  B --> C["컴파일<br/>CS 오류 · 경고→오류"]
  C --> D["테스트<br/>UnitTests · ImplementationChecks"]
  A -. "서버 → 서버 참조" .-> X["아무 단계도 막지 않는다"]
  A -. "Shared 변경이 TestClient를 깨뜨림" .-> Y["slnx 밖: Windows 단계에서만 발견"]
```

### 6.4.1 순환 참조: 복원 단계에서 멈춘다

`SharedProtocol.csproj`에 `SharedObservability` 참조를 더했다. `SharedObservability`는 이미 `SharedProtocol`을 참조하므로 둘이 서로를 가리키게 된다.

```text
error MSB4006: There is a circular dependency in the target dependency graph involving target "_GenerateRestoreProjectPathWalk". [...\SharedObservability\SharedObservability.csproj]
```

컴파일이 시작되기도 전에, **패키지 복원 단계에서** 멈춘다. 오류 메시지는 "타깃 의존 그래프에 순환이 있다"일 뿐 **어느 프로젝트와 어느 프로젝트가 순환인지는 알려 주지 않는다.** 6.3.2절의 스크립트가 같은 상태에서 순환 경로를 보여 준다.

```text
projects: 22  cycles: 1  violations: 0
LoginServer -> SharedObservability -> SharedProtocol -> SharedObservability
```

경로 앞의 `LoginServer`는 탐색이 시작된 곳일 뿐 순환의 일부가 아니다. 순환은 뒤의 `SharedObservability -> SharedProtocol -> SharedObservability`다. 그림으로 생각하면 간단하다. "잎 라이브러리가 하나라도 위쪽을 가리키면" 순환이 생긴다. 그래서 `SharedProtocol`이 잎으로 남아 있어야 `SharedObservability`가 그것을 참조할 수 있었다(`SharedObservability.csproj` 9행의 주석).

### 6.4.2 서버가 서버를 참조한다: 아무 일도 없다

`GatewayServer.csproj`에 `FieldServer` 참조를 더했다.

```text
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

**빌드가 성공한다.** 경고도 없다. 규칙 ②는 이 저장소에서 **글로도, 도구로도 강제되지 않는다.** 같은 상태에서 6.3.2절의 스크립트는 즉시 잡는다.

```text
projects: 22  cycles: 0  violations: 1
server->server  GatewayServer -> FieldServer
```

이 한 줄이 이 장이 말하는 "구조적 공백"이다. 서버 둘이 서로를 참조하기 시작하면 Gateway를 배포하려면 Field의 코드까지 같이 들고 나가야 하고(6.3.7절 비용 ①), 한 서버의 내부 타입을 다른 서버가 직접 쓰는 길이 열린다. 막는 것은 코드 리뷰뿐이다. 10장 이후 Gateway와 Field가 HTTP와 TCP로만 대화하는 것은 규칙 때문이 아니라 **지금까지 누구도 어기지 않았기 때문**이다.

### 6.4.3 참조를 빠뜨린다: 전이 의존의 정체

`CharacterInfoServer.csproj`에서 `SharedObservability` 참조를 지웠다. 서버 자신은 Serilog를 참조한 적이 없다.

```text
CharacterInfoServer\Program.cs(2,7): error CS0246: The type or namespace name 'Serilog' could not be found ...
CharacterInfoServer\Program.cs(4,7): error CS0246: The type or namespace name 'SharedObservability' could not be found ...
```

두 개의 오류가 났다. 하나는 `SharedObservability`가 없다는 것으로 당연하다. **다른 하나가 교훈이다.** `Program.cs` 2행의 `using Serilog;`가 깨졌다. 이 서버의 `.csproj`에는 Serilog가 없는데도 지금까지 컴파일된 것은 `SharedObservability`가 Serilog를 들여와 서버에 **전이**했기 때문이다. 서버 코드가 Serilog에 기대고 있다는 사실이 서버의 `.csproj` 어디에도 적혀 있지 않았다. 이 상태의 위험은 반대 방향에서 온다. 어느 날 `SharedObservability`가 Serilog를 걷어 내면, 그 라이브러리를 고친 사람의 빌드는 통과하고 **서버 여섯의 `Program.cs`가 깨진다.**

### 6.4.4 패키지 규칙을 어긴다: 복원이 막는다

세 가지를 어겨 보았다. `Directory.Packages.props`가 있는 저장소에서 NuGet은 엄격하다.

| 실험 | 한 일 | 결과 |
| --- | --- | --- |
| C1 | `NPCServer.csproj`에 `<PackageReference Include="MemoryPack" Version="1.21.0" />`처럼 **버전을 적었다** | `error NU1008`: Version을 정의할 수 없다. 중앙 패키지 관리를 쓰는 프로젝트는 `PackageVersion`에 정해야 한다 |
| C2 | `NPCServer.csproj`에 `Newtonsoft.Json`을 참조하고 **`PackageVersion`은 선언하지 않았다** | `error NU1010`: 짝이 되는 `PackageVersion`이 없다 |
| C4 | `Directory.Packages.props`의 `StackExchange.Redis`를 `2.0.601`로 **낮췄다**, GatewayServer를 빌드 | `error NU1605: Warning As Error: Detected package downgrade: StackExchange.Redis from 2.9.32 to 2.0.601` |

C4가 가장 의미 있다. 메시지의 근거는 이 목록의 첫 줄에 있다. `GatewayServer -> CloudStructures 3.4.2 -> StackExchange.Redis (>= 2.9.32)`. 즉 Gateway가 쓰는 `CloudStructures`가 "Redis 2.9.32 이상"을 요구하는데 중앙 버전을 그 밑으로 낮추자 NuGet이 **다운그레이드**라고 경고했고, `TreatWarningsAsErrors` 때문에 그 경고가 오류가 되어 빌드가 멈췄다. 같은 변경을 `NPCServer`에서만 빌드하면(실험 C3) 통과했다. NPCServer는 Redis를 직접 쓸 뿐 더 높은 하한을 요구하는 패키지가 없기 때문이다. **버전 불일치는 서버 하나만 빌드해서는 안 드러날 수 있다.** 솔루션 전체를 빌드하는 `Run-Checks.ps1`의 이유 중 하나다.

네 번째 실험은 6.3.5절에서 예고한 것이다.

| 실험 | 한 일 | 결과 |
| --- | --- | --- |
| F | 알려진 취약점이 있는 `Newtonsoft.Json 9.0.1`을 `PackageVersion`과 `NPCServer`에 더했다 | `error NU1903: Warning As Error: Package 'Newtonsoft.Json' 9.0.1 has a known high severity vulnerability, https://github.com/advisories/GHSA-5crp-9r3c-p9vr` |
| F2 | 같은 상태에서 `-p:NuGetAudit=false`를 줬다 | `Build succeeded. 0 Warning(s) 0 Error(s)` |

**취약한 패키지가 빌드를 막는다.** 점검(NuGet Audit)이 NU1903 경고를 내고 `TreatWarningsAsErrors`가 그것을 오류로 올린다. 이 점검은 NuGet.org의 취약점 목록을 복원 때 조회하므로 **인터넷이 필요하다**(이 장의 실행은 연결된 환경이었다). 점검을 끄는 `-p:NuGetAudit=false`가 통과를 만든다는 것은 우회로도 쉽게 열려 있다는 뜻이다. 34장이 "확인하지 못했다"고 적었던 질문의 답은 이렇게 나왔다.

### 6.4.5 SDK가 맞지 않는다: `dotnet`이 아예 실행되지 않는다

`global.json`의 버전을 이 컴퓨터에 없는 `10.0.900`으로 바꾸고 `dotnet --version`을 쳤다.

```text
The command could not be loaded, possibly because:
  * You intended to execute a .NET application:
      The application '--version' does not exist or is not a managed .dll or .exe.
  * You intended to execute a .NET SDK command:
      A compatible .NET SDK was not found.

Requested SDK version: 10.0.900
global.json file: ...\global.json
```

`dotnet` 명령 자체가 실행되지 않는다. 오류 메시지의 앞부분("실행하려던 것이 .NET 앱이 아니냐")은 오해를 부르지만 핵심은 "호환되는 SDK를 찾지 못했다"와 요청한 버전과 `global.json`의 위치다. 이 컴퓨터에는 `10.0.400`이 있으므로 원래의 `global.json`에서는 문제가 없다. 새 팀원이 SDK를 깔지 않았을 때 보게 될 화면이 이것이다.

### 6.4.6 경고가 오류가 된다

`SharedWorld`에 `int unused;`라는 쓰이지 않는 지역 변수를 가진 메서드를 하나 더했다.

```text
error CS0168: The variable 'unused' is declared but never used
```

경고(CS0168)여야 할 것이 오류로 나왔다. 같은 코드를 `-p:TreatWarningsAsErrors=false`로 빌드하면 `1 Warning(s), 0 Error(s)`로 통과한다. 정책이 경고를 오류로 올린다는 증거다. 비용은 6.3.5절에서 본 대로 `Nullable`을 켜지 못하는 프로젝트가 세 곳(경고 22·49·93개)이라는 것이다. 정책을 지키려고 **일부 프로젝트가 정책의 취지(null 안전)를 포기했다.**

### 6.4.7 공유 코드의 한 줄을 바꾸면 무엇이 깨지는가

비용 ①~⑤를 실감하려고 가장 작은 변경을 해 보았다. `SharedDiscovery/ServiceAddress.cs`의 메서드 이름 `Of`를 `OfX`로 바꾸고 `MMORPG.slnx` 전체를 빌드했다.

```text
NPCServer\Program.cs(53,13):      error CS0117: 'ServiceAddress' does not contain a definition for 'Of'
FieldServer\Program.cs(71,13):    error CS0117: 'ServiceAddress' does not contain a definition for 'Of'
DBWorkerServer\Program.cs(69,13): error CS0117: 'ServiceAddress' does not contain a definition for 'Of'
    0 Warning(s)
    3 Error(s)
```

라이브러리 한 줄을 고쳤을 뿐인데 **서버 셋의 `Program.cs`가 깨졌다.** 컴파일러가 영향 범위를 정확히 알려 준다는 점은 이득이다. 하지만 이것이 **공유 코드의 이름 변경이 곧 여러 서버의 동시 수정**이라는 뜻이기도 하다. 이 세 서버가 `AddServiceDiscovery`에 넘길 자기 주소를 `ServiceAddress.Of`로 만들기 때문에(6.3.4절) 영향 서버가 3개였다. 한 가지를 더 짚는다. 이 빌드 출력에는 `GatewayServer`와 `LoginServer`만 컴파일 완료 줄이 있고, 오류가 난 서버 셋에 기대는 `UnitTests`와 `ImplementationChecks`는 컴파일 단계까지 가지도 못했다. 공통 라이브러리의 컴파일 오류는 **그 위의 모든 프로젝트를 한꺼번에 가린다.**

---

## 6.5 이 저장소가 단순화한 것과 못 한 것

이 장의 코드는 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 구조에 관한 부족은 대부분 "코드가 틀렸다"가 아니라 **"규칙을 강제하는 장치가 없다"**다. 부족한 곳은 부족하다고 적는다.

### 6.5.1 학습용으로 단순화했거나 하지 못한 것

| 항목 | 현재 상태 | 상용이라면 |
| --- | --- | --- |
| 참조 규칙 강제 | 규칙 네 줄은 지켜지고 있으나 **어기면 막는 검사가 없다**(6.4.2절). `tests/`·`tools/`·`Run-Checks.ps1` 어디에도 참조 규칙을 검사하려고 `.csproj`를 읽는 코드가 없다(검색으로 확인) | 아키텍처 테스트(어셈블리 참조를 검사하는 테스트)나 CI의 의존 그래프 검사 |
| Shared의 배포 | `ProjectReference`로 소스째 참조한다. 서버마다 DLL 사본을 들고 나가고 **라이브러리 버전 번호가 없다** | 내부 NuGet 피드에 버전을 매겨 올리고 서버가 버전으로 참조(6.5.4절) |
| 클라이언트용·서버용 계약 | `SharedProtocol` 하나에 둘이 섞여 있고 `TestClient`가 전부 참조한다 | 클라이언트에 나가는 계약 어셈블리와 서버 내부 계약을 분리 |
| 패키지 잠금·자동 갱신 | 잠금 파일(`packages.lock.json`)이 없고 자동 갱신 도구가 없다([34.10.2절](../part7-operations/ch34-security-cheat.md#34102-공급망-어떤-코드를-가져다-쓰는가)). 다만 취약 패키지는 복원 때 막힌다(6.4.4절) | 잠금 파일, Dependabot·Renovate 같은 자동 갱신 |
| 분석기 | 컴파일러 경고와 기본 분석기뿐. `.editorconfig`는 안내만 한다(6.3.5절) | 분석기 패키지와 규칙 심각도를 빌드에 반영 |
| 속성 중앙화 | `TargetFramework`가 22개 `.csproj`에 각각 적혀 있다 | `Directory.Build.props`로 한 곳에 |
| 솔루션 | Windows 전용 프로젝트 둘이 `MMORPG.slnx` 밖이다. `Run-Checks.ps1`가 보충한다 | 운영체제별 CI 단계로 둘 다 자동 빌드 |
| 전이 의존 | 서버가 Serilog 같은 패키지를 전이로만 쓴다(6.4.3절) | 직접 쓰는 패키지는 직접 참조하거나, 감싸는 라이브러리 API 뒤에 숨긴다 |

### 6.5.2 코드에서 찾은 약점

| 약점 | 근거 | 영향 |
| --- | --- | --- |
| **쓰이지 않는 패키지 참조** `CloudStructures` | `GatewayServer.csproj`와 `LoginServer.csproj`가 참조하지만 소스에 `CloudStructures`라는 글자가 **0건**이다(검색). 두 프로젝트에서 참조를 지워도 빌드가 경고·오류 없이 통과했다(6.6절 실습 6) | 사용하지 않는 공급망 의존이 둘. 지금은 Gateway의 `StackExchange.Redis` 하한(≥ 2.9.32)을 정하는 부수 효과가 있다(6.4.4절) |
| **쓰이지 않는 패키지 참조** `Microsoft.Data.Sqlite`(DataPipeline) | `DataPipeline.csproj`가 직접 참조하지만 소스에 `using Microsoft.Data.Sqlite`가 0건이다. 참조를 지워도 빌드가 통과했다. `SharedPersistence`가 같은 패키지를 전이한다 | 중복 선언 |
| `coverlet.collector` | `UnitTests.csproj`가 참조하지만 수집·보고하는 곳이 저장소에 없다(검색) | 설치만 된 도구 |
| **쓰이지 않는 확장 메서드** `AddServiceRegistryConnections` | 정의 외 사용처 0건(검색). 같은 일을 여섯 서버의 `Program.cs`가 직접 한다(6.3.8절) | 공통화의 흔적만 남았고 서버 여섯이 복사본을 유지해야 한다 |
| Redis 키와 Lua의 복사 | Login ↔ Gateway(6.3.8절). 어긋남을 잡는 테스트가 없다 | 키 이름 하나가 어긋나면 티켓을 찾지 못한다 |
| DB 재시도 루프 복사 | `DBWorkerServer` 안 여섯 곳(+변종 하나) | 정책을 바꿀 때 일곱 곳을 찾아야 한다 |
| 종료 순서 약속의 미검증 | `AddServiceDrainHandler`를 "뒤에 부른다"는 규칙은 주석뿐이다(6.3.4절) | 뒤에 등록한 서비스가 drain보다 먼저 멈춘다 |
| Shared 시험 공백 | `tests/`에서 `SharedObservability`·`ServiceDrain`·`GameLogClient`·`AdminEndpointHost`가 나오는 파일이 **0개**다. `DatabaseWriteGate`와 `AddRelationalPersistence`도 0개다. `ServiceRegistry`는 `ImplementationChecks`가 Redis를 띄워 부를 뿐이다(검색) | 가장 널리 쓰이는 라이브러리 둘(Observability·Discovery)이 단위 시험 없이 여섯 서버에 붙는다 |
| 큰 `SharedProtocol` | 32파일·3,154줄에 와이어·DTO·보안·식별이 섞이고 13개 프로젝트가 참조한다 | 변경 한 줄의 영향 범위가 가장 넓다 |
| `SharedPersistence`의 프레임워크 참조 | `FrameworkReference`가 콘솔 도구에도 ASP.NET Core 런타임을 요구하게 만든다(`DatabaseMigrator`·`DataPipeline`의 런타임 설정에서 확인) | 도구를 배포하는 컴퓨터에도 ASP.NET Core 런타임이 필요하다 |
| 호스트 보일러플레이트 | 내부 키 읽기 6곳, 신원 검증 6곳, 월드 일치 검사 4곳, 등록소 연결 4곳 | 같은 수정이 서버 수만큼 필요하다 |

여기서 "쓰이지 않는 참조"가 빌드를 통과시키는 것도 같은 뿌리의 현상이다. 이 저장소의 빌드 정책은 **있는 것의 일관성**(버전·경고)에는 강하고 **없어도 되는 것을 찾아내는 일**에는 약하다.

### 6.5.3 문서와 코드가 어긋난 곳

| 문서 | 문서의 말 | 코드의 실제 |
| --- | --- | --- |
| `docs/operations-runbook.md#observability` 8절 "서버를 새로 만들면" | `Program.cs`에 네 줄(로깅·메트릭·추적·헬스)을 넣는다고 적고 `builder.AddGameServerTracing(identity.ServiceId);`를 보인다 | `AddGameServerTracing`은 `activitySourceNames` 인자가 **필수**다. 그 줄을 그대로 NPCServer에 넣어 빌드하면 `error CS7036`(필수 인자 없음)이다(복사본 실험). 또 문서의 예는 종료 상태(`AddServiceDrain`)·종료 처리(`AddServiceDrainHandler`)·종료 경로(`MapServiceShutdown`)를 빼 놓았다. 6.3.4절 표에서 보듯 실제 서버는 Shared 호출이 열 가지가 넘는다 |
| `MMORPG.slnx` 주석 | "Linux CI 러너에서 빌드되지 않는다"고 적는다 | 저장소에 CI 설정 파일이 없다. README는 CI를 의도적으로 두지 않았다고 적었다. 주석은 CI가 있다고 **가정한** 말이다 |
| `SharedProtocol.csproj` 주석 | "S04에서 … nullable을 켰다"고 적는다 | 그 파일에는 `Nullable` 요소가 없다. 설정은 `Directory.Build.props`에서 상속된다. 주석이 설명하는 것이 파일 안에 없다 |
| `ServiceDiscoveryExtensions.AddServiceDiscovery` 주석 | 박동을 "**가장 먼저** 등록한다"고 적는다 | 서버가 직접 등록하는 서비스 사이에서는 맞다. 그러나 `AddGameServerMetrics`가 OpenTelemetry 서비스를 더 앞에서 등록할 것이므로 문자 그대로 "가장 먼저"는 아니다(코드에서 도출, 호스트의 전체 등록 목록은 확인하지 못했다) |

### 6.5.4 상용과의 거리

이 절은 이 저장소의 `docs/production-gap.md`가 다루지 않는 주제라 **이 장의 의견(일반적인 지식)**이다.

- **모노레포와 멀티레포.** 이 저장소는 모든 서버·공통 라이브러리·클라이언트·도구를 한 저장소(모노레포)에 둔다. 장점은 `ProjectReference`로 공통 코드를 바로 참조하고 한 번의 커밋으로 공통 코드와 사용처를 같이 고칠 수 있다는 것이다(6.4.7절의 세 서버 동시 수정이 한 커밋으로 끝난다). 팀과 서비스가 커지면 서비스마다 저장소를 나누는(멀티레포) 선택도 흔하다. 그때는 공통 라이브러리를 **버전이 있는 패키지로** 배포해야 하고, 6.3.7절의 비용 ①이 훨씬 커진다. "서버마다 다른 시점에 다른 버전의 라이브러리로 돌아가는" 것이 정상이 되기 때문이다.
- **내부 NuGet 피드와 의미 있는 버전.** 상용 팀은 공통 라이브러리를 사내 NuGet 피드에 올리고 버전 번호를 규칙대로 매긴다(주 버전은 호환이 깨질 때). 서버는 그 버전을 가리킨다. 그러면 "어느 서버가 어느 버전의 `SharedProtocol`을 쓰는가"가 `.csproj`에 적히고, 롤링 배포의 호환 창(window)을 숫자로 관리할 수 있다. 이 저장소에는 라이브러리 버전이 없다(`ClientBuild.Version`은 클라이언트 빌드의 것이다).
- **의존 규칙의 자동 검사.** 참조 방향을 규칙으로 두었다면 그 규칙을 어기는 변경을 CI에서 막는 것이 보통이다. 어셈블리 참조를 검사하는 아키텍처 테스트 도구가 .NET에도 있다. 이 저장소에는 없으므로 6.4.2절처럼 어겨도 통과한다. 이 장의 `Get-ProjectGraph.ps1`이 하는 일을 테스트나 CI의 한 단계로 옮기는 것이 첫걸음이다.
- **패키지 공급망.** 버전 잠금 파일과 자동 갱신(Dependabot·Renovate), 취약점 점검의 CI 단계, 사내 미러. 이 저장소는 취약 패키지를 복원 때 막는 것까지는 하지만(6.4.4절) 나머지는 없다.
- **서비스 기본값 라이브러리.** 여러 서버에 같은 로그·헬스·메트릭·종료 기본값을 붙이는 라이브러리는 .NET Aspire의 "service defaults" 프로젝트처럼 흔한 패턴이다. 이 저장소의 `SharedObservability`가 그 일을 한다. 다만 상용 팀은 여기에 **서버 템플릿**(새 서버를 만들 때 `Program.cs`의 뼈대를 자동으로 만들어 주는 것)을 덧붙여, 6.3.8절의 보일러플레이트 복사 대신 템플릿 하나를 고치게 한다.
- **운영체제 매트릭스 CI.** Windows 전용 프로젝트(`TestClient`)를 Windows 러너에서, 나머지를 Linux 러너에서 돌려 `MMORPG.slnx` 밖의 소비자도 매번 빌드한다. 이 저장소에서는 사람이 `Run-Checks.ps1`을 돌려야 한다.

---

## 6.6 직접 해 보기

모든 실습은 **복사본**에서 한다. 저장소 파일을 직접 고치지 않는다. PowerShell 5.1에서 확인했고 `dotnet`은 SDK 10.0.400 이상이 필요하다. 실습 3~5와 6의 일부는 NuGet.org에 접속해야 한다.

> **이 절의 결과는 두 가지로 구분해 적었다.** **[직접 실행]**은 이 장을 쓰며 실제로 실행해 나온 출력이다. 시간·경로·해시는 환경마다 다르게 나온다. **[코드에서 도출]**은 실행하지 않고 코드에서 기대값을 끌어낸 것이다.

### 실습 0. 복사본과 도우미 함수 만들기 [직접 실행]

저장소 루트의 PowerShell에서 실행한다. `robocopy`는 성공해도 0이 아닌 종료 코드를 줄 수 있어 `Out-Null`로 버린다.

```powershell
$repo = (Resolve-Path .).Path
$lab  = Join-Path $env:TEMP "ch06-lab"
if (Test-Path $lab) { Remove-Item $lab -Recurse -Force }
robocopy $repo $lab /E /XD bin obj .local-data .git artifacts logs BenchmarkDotNet.Artifacts book node_modules .claude .playwright-cli /NFL /NDL /NJH /NJS /NP | Out-Null

# 줄 하나를 앵커 뒤에 끼워 넣는다. Windows PowerShell 5.1은 BOM 없는 UTF-8을 CP949로 읽으므로
# 한글이 든 파일(.csproj, .props)을 고칠 때는 -Encoding UTF8을 반드시 준다.
function Add-After([string]$Path, [string]$Anchor, [string]$NewLine) {
    $text = Get-Content $Path -Raw -Encoding UTF8
    if (-not $text.Contains($Anchor)) { throw "anchor not found: $Anchor" }
    $text.Replace($Anchor, $Anchor + "`n    " + $NewLine) | Set-Content $Path -Encoding utf8
}
function Restore([string]$RelativePath) { Copy-Item (Join-Path $repo $RelativePath) (Join-Path $lab $RelativePath) -Force }
function Build([string]$Project) { dotnet build (Join-Path $lab $Project) -c Debug --artifacts-path "$lab\artifacts" 2>&1 }
```

`-Encoding UTF8`을 빼면 어떻게 되는지도 실제로 겪었다. 이 장의 첫 시험에서 `Get-Content`에 인코딩을 주지 않고 `Directory.Packages.props`를 고쳤더니 한글이 든 `Label="..."` 속성이 깨지며 닫는 따옴표까지 망가졌고, 중앙 버전을 읽지 못한 빌드가 `error NU1015`(버전이 지정되지 않았다)를 쏟아 냈다. **한글이 든 파일을 PowerShell 5.1로 읽고 쓸 때는 인코딩을 명시한다.** 그래서 도우미 함수에 넣었다. `Restore`는 바이트를 그대로 복사하므로 안전하다.

`--artifacts-path`는 빌드 산출물을 복사본 안의 `artifacts\`로 모은다. 저장소의 `bin/`·`obj/`와 섞이지 않는다.

### 실습 1. 전체 빌드와 경고 0 확인 [직접 실행]

```powershell
dotnet build "$lab\MMORPG.slnx" -c Debug --artifacts-path "$lab\artifacts"
```

기대하는 마지막 줄들과 이 장의 실행 결과다(처음 실행은 복원 포함, NuGet 캐시가 따뜻한 상태).

```text
Build succeeded.
    0 Warning(s)
    0 Error(s)

Time Elapsed 00:00:10.23
```

세 번 돌린 시간이 15.0초·10.9초·10.2초였다. 중요한 것은 **경고 0, 오류 0**이다. `TreatWarningsAsErrors`가 있으므로 경고가 0이 아니면 빌드가 성공할 수 없다. 이 숫자가 0인 것이 규칙 ①이 지켜지고 있다는 뜻이다. 이 빌드는 솔루션의 20개 프로젝트만 빌드한다. `TestClient`와 `AssetGen`은 포함하지 않는다(6.2.1절).

### 실습 2. 의존 그래프를 스크립트로 뽑아 보기 [직접 실행]

6.3.2절의 `Get-ProjectGraph.ps1`을 복사해 저장한다. 한글 주석이 있어 BOM 없는 UTF-8로 저장되면 PowerShell 5.1이 주석을 깨뜨려 읽을 수 있다. 이 장에서는 BOM 없이 저장한 같은 파일이 **그대로 잘 돌았다**(깨진 것은 주석뿐이었다). 불안하면 에디터에서 "UTF-8 with BOM"으로 저장한다.

```powershell
.\Get-ProjectGraph.ps1 -Root $lab | Select-Object -First 1
```

```text
projects: 22  cycles: 0  violations: 0
```

전체 목록은 6.3.2절에 있다. 출력의 `[server]` 표시가 붙은 행에서 **서버가 참조하는 Shared**를 눈으로 세어 6.3.2절의 소비 표와 맞춰 보자. `LoginServer`의 행에 `SharedPersistence`가 있고 `GatewayServer`의 행에는 없다.

### 실습 3. 금지된 참조를 넣고 빌드와 검사를 비교하기 [직접 실행]

```powershell
Add-After "$lab\GatewayServer\GatewayServer.csproj" '<ProjectReference Include="..\SharedWorld\SharedWorld.csproj" />' '<ProjectReference Include="..\FieldServer\FieldServer.csproj" />'
Build "GatewayServer\GatewayServer.csproj" | Select-Object -Last 5
.\Get-ProjectGraph.ps1 -Root $lab | Select-Object -First 2
Restore "GatewayServer\GatewayServer.csproj"
```

```text
Build succeeded.
    0 Warning(s)
    0 Error(s)

Time Elapsed 00:00:02.84
projects: 22  cycles: 0  violations: 1
server->server  GatewayServer -> FieldServer
```

빌드는 통과하고 스크립트는 잡는다. 이것이 6.4.2절의 관찰이다. 마지막 `Restore`가 파일을 원래대로 돌려 놓는다.

### 실습 4. 순환을 만들어 보기 [직접 실행]

```powershell
Add-After "$lab\SharedProtocol\SharedProtocol.csproj" '<PackageReference Include="MemoryPack" />' '<ProjectReference Include="..\SharedObservability\SharedObservability.csproj" />'
Build "SharedProtocol\SharedProtocol.csproj" | Select-String "MSB4006" | Select-Object -First 1
.\Get-ProjectGraph.ps1 -Root $lab | Select-Object -First 2
Restore "SharedProtocol\SharedProtocol.csproj"
```

`MSB4006`(순환 의존)이 나오고 스크립트는 `cycles: 1`과 순환 경로를 보여 준다. 오류가 **어느 프로젝트 사이의 순환인지 말하지 않는다**는 점을 확인한다.

### 실습 5. 패키지 정책을 어겨 보기 [직접 실행]

NU1008 → NU1010 → NU1605 → NU1903 순서로 네 가지를 어긴다. 각 단계 뒤에 `Restore`로 되돌린다.

```powershell
# NU1008: 버전을 .csproj에 직접 적었다
Add-After "$lab\NPCServer\NPCServer.csproj" '<PackageReference Include="StackExchange.Redis" />' '<PackageReference Include="MemoryPack" Version="1.21.0" />'
Build "NPCServer\NPCServer.csproj" | Select-String "NU1008" | Select-Object -First 1
Restore "NPCServer\NPCServer.csproj"

# NU1010: PackageVersion 없이 참조했다
Add-After "$lab\NPCServer\NPCServer.csproj" '<PackageReference Include="StackExchange.Redis" />' '<PackageReference Include="Newtonsoft.Json" />'
Build "NPCServer\NPCServer.csproj" | Select-String "NU1010" | Select-Object -First 1
Restore "NPCServer\NPCServer.csproj"

# NU1605: 중앙 버전을 낮춰 다운그레이드를 만들었다 (Gateway는 CloudStructures가 하한을 건다)
$props = "$lab\Directory.Packages.props"
(Get-Content $props -Raw -Encoding UTF8).Replace('StackExchange.Redis" Version="2.9.32"', 'StackExchange.Redis" Version="2.0.601"') | Set-Content $props -Encoding utf8
Build "GatewayServer\GatewayServer.csproj" | Select-String "NU1605" | Select-Object -Last 1
Restore "Directory.Packages.props"

# NU1903: 알려진 취약 버전을 넣었다 (인터넷 필요)
Add-After $props '<ItemGroup Label="테스트">' '<PackageVersion Include="Newtonsoft.Json" Version="9.0.1" />'
Add-After "$lab\NPCServer\NPCServer.csproj" '<PackageReference Include="StackExchange.Redis" />' '<PackageReference Include="Newtonsoft.Json" />'
Build "NPCServer\NPCServer.csproj" | Select-String "NU1903" | Select-Object -First 1
dotnet build "$lab\NPCServer\NPCServer.csproj" -c Debug --artifacts-path "$lab\artifacts" -p:NuGetAudit=false 2>&1 | Select-Object -Last 4
Restore "Directory.Packages.props"; Restore "NPCServer\NPCServer.csproj"
```

기대하고 확인한 출력이다(`error` 앞의 경로는 줄였다).

```text
error NU1008: The following PackageReference items cannot define a value for Version: MemoryPack. ...
error NU1010: The following PackageReference items do not define a corresponding PackageVersion item: Newtonsoft.Json. ...
error NU1605: Warning As Error: Detected package downgrade: StackExchange.Redis from 2.9.32 to 2.0.601. ...
error NU1903: Warning As Error: Package 'Newtonsoft.Json' 9.0.1 has a known high severity vulnerability, https://github.com/advisories/GHSA-5crp-9r3c-p9vr
    0 Warning(s)
    0 Error(s)
```

마지막 두 줄은 `-p:NuGetAudit=false`를 줬을 때의 결과다. 영어 메시지는 이 장의 실행이 `DOTNET_CLI_UI_LANGUAGE=en`이었기 때문이다. 한국어 환경이면 문구가 다르고 `NU1008` 같은 **코드**는 같다. `NU1903`은 취약점 정보를 인터넷에서 받아 오므로 오프라인에서는 나오지 않을 수 있다(기대값: 나오지 않고 빌드 통과, 직접 확인하지 않았다).

### 실습 6. 패키지 목록과 전이 의존, 그리고 쓰이지 않는 참조 [직접 실행]

```powershell
dotnet list "$lab\GatewayServer\GatewayServer.csproj" package
dotnet list "$lab\FieldServer\FieldServer.csproj" package --include-transitive
```

첫 명령은 6.3.6절의 다섯 줄을, 둘째는 서버가 직접 선언하지 않은 `Serilog*`·`MemoryPack*` 등이 섞인 긴 목록을 낸다. 이어서 Shared의 `FrameworkReference`가 소비자에게 전이되는 것을 확인한다. 실습 1의 빌드 산출물에서 실행 환경 설정 파일을 읽는다.

```powershell
foreach ($p in "DatabaseMigrator", "DataPipeline", "DatabaseBackup", "GatewayServer") {
    $f = Get-ChildItem "$lab\artifacts\bin\$p\debug\$p.runtimeconfig.json"
    $j = Get-Content $f -Raw | ConvertFrom-Json
    $fw = if ($j.runtimeOptions.frameworks) { ($j.runtimeOptions.frameworks | ForEach-Object { $_.name }) -join ", " } else { $j.runtimeOptions.framework.name }
    "{0,-18} {1}" -f $p, $fw
}
```

```text
DatabaseMigrator   Microsoft.NETCore.App, Microsoft.AspNetCore.App
DataPipeline       Microsoft.NETCore.App, Microsoft.AspNetCore.App
DatabaseBackup     Microsoft.NETCore.App
GatewayServer      Microsoft.NETCore.App, Microsoft.AspNetCore.App
```

`SharedPersistence`를 참조하는 두 도구와 `SharedObservability`를 참조하는 Gateway에는 ASP.NET Core 런타임이 요구되고, 아무 Shared도 참조하지 않는 `DatabaseBackup`에는 없다. 마지막으로 쓰이지 않는 참조를 지워 본다(6.5.2절).

```powershell
$g = "$lab\GatewayServer\GatewayServer.csproj"
(Get-Content $g -Raw -Encoding UTF8) -replace '\s*<PackageReference Include="CloudStructures" />', '' | Set-Content $g -Encoding utf8
Select-String -Path $g -Pattern PackageReference | ForEach-Object { $_.Line.Trim() }
Build "GatewayServer\GatewayServer.csproj" | Select-Object -Last 4
Restore "GatewayServer\GatewayServer.csproj"
```

```text
<PackageReference Include="MemoryPack" />
<PackageReference Include="Microsoft.Extensions.Hosting" />
<PackageReference Include="StackExchange.Redis" />
<PackageReference Include="SuperSocketLite2" />
    0 Warning(s)
    0 Error(s)
```

`CloudStructures`가 목록에서 사라졌는데도 경고와 오류가 없다. `LoginServer`와 `DataPipeline`(`Microsoft.Data.Sqlite`)도 같은 방식으로 지워 보면 같은 결과가 나온다(이 장에서 직접 확인했다).

### 실습 7. publish 폴더의 Shared 사본 비교 [직접 실행]

```powershell
foreach ($s in "Login","CharacterInfo","DBWorker","Field","Gateway","NPC") {
    dotnet publish "$lab\${s}Server\${s}Server.csproj" -c Release -o "$lab\pub\$s" --artifacts-path "$lab\artifacts" | Out-Null
}
Get-ChildItem "$lab\pub" -Directory | ForEach-Object {
    "== {0} ({1} files)" -f $_.Name, (Get-ChildItem $_.FullName -File).Count
    Get-ChildItem $_.FullName -Filter "Shared*.dll" | ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm MD5).Hash.Substring(0,8).ToLower(), $_.Name }
}
```

6.3.7절 그림의 값은 이 명령의 결과다(예: DBWorker 폴더에 `SharedDiscovery`·`SharedObservability`·`SharedPersistence`·`SharedProtocol`·`SharedWorld`가 있고 CharacterInfo 폴더에는 앞의 셋만 있다). **해시 값과 파일 수는 컴퓨터와 경로마다 다르다.** 이 장의 두 번 실행에서 해시는 서로 달랐고(같은 열은 같다는 사실만 같았다) 서버 폴더의 파일 수가 한 개 달랐다. 읽을 것은 "한 번의 빌드에서 같은 열은 같은 바이트"라는 사실이다.

### 실습 8. 새 코드 둘 곳 정하기 [코드에서 도출]

6.3.9절의 가이드로 다음 다섯 가지를 판정해 보자. 답은 아래에 있다.

1. Field와 NPCServer가 모두 쓰는 "두 점 사이의 거리" 함수.
2. Gateway가 Login의 세션 만료 시간(`ExpiryTimes`)을 읽고 싶다.
3. `DBWorkerServer`의 여섯 리포지터리가 쓰는 재시도 루프.
4. 클라이언트와 Gateway가 새로 주고받는 `Emote` 패킷.
5. LoginServer와 DBWorkerServer가 같은 DB 설정 검증 규칙을 쓴다.

답. ① 두 서버가 쓰므로 후보는 `SharedWorld`(좌표·맵에 관한 코드)다. 다만 한 줄짜리 거리 계산이라면 각자 두는 편이 비용이 적다(YAGNI). ② `ExpiryTimes`는 서버 사이 계약이므로 `SharedProtocol`로 옮기는 것을 검토한다(6.3.8절). Gateway가 `LoginServer`를 참조하면 규칙 ②가 깨진다. ③ `DBWorkerServer` 안의 도우미 하나. ④ `SharedProtocol`(`Messages.cs`와 `PacketId.cs`). ⑤ 이미 `SharedPersistence`에 있다(`DatabaseRegistration`의 검증, `RelationalDatabaseOptions`).

### 도전 과제

- `Get-ProjectGraph.ps1`을 확장해 **Shared를 참조하는 서버가 `PackageReference`로 Serilog·OpenTelemetry를 직접 참조하면 경고**하게 해 보라(새 규칙을 정하는 일이다. 지금은 위반이 0건이어야 한다).
- 같은 스크립트가 낸 위반을 `dotnet test`의 한 건으로 옮기려면 어떤 입력(`.csproj` 읽기, 저장소 루트 찾기)이 필요한지 설계해 보라. 6.5.1절의 "아키텍처 테스트"가 이 설계의 목표다. 저장소에 적용하기 전에 복사본에서 시험한다.
- 6.3.8절 중복 ① Redis 키를 `SharedProtocol`에 옮기는 변경을 복사본에서 해 보라. Login과 Gateway가 같은 상수를 쓰게 한 뒤 6.4.7절처럼 **상수 이름을 바꾸어** 두 서버가 함께 깨지는지, 그리고 Lua 문자열은 어디로 옮길지 정해 보라.
- `AddServiceDrainHandler` 뒤에 호스티드 서비스를 하나 더 등록하면 종료 순서가 어떻게 바뀌는지 25.8절 실습 1의 방법으로 확인해 보라(6.3.4절의 약점).

---

## 6.7 정리와 다음 장 연결

- **프로젝트 22개, 참조 57개, 순환 0개.** 서버 6·Shared 5·tools 4·tests 5·클라이언트 2로 이루어지고, 참조는 "서버 → Shared"와 "tests → 서버" 같은 정해진 방향으로만 흐른다. 순환과 서버 사이 참조는 없다. 이 사실은 `.csproj`를 읽는 스크립트로 확인했다.
- **참조 규칙은 지켜지지만 강제되지 않는다.** 서버가 서버를 참조해도 빌드는 통과한다. 지키는 것은 사람과 리뷰다.
- **Shared 다섯은 경계가 다르다.** `SharedProtocol`(네트워크 계약, 13개 프로젝트가 참조), `SharedWorld`(맵 자료), `SharedPersistence`(DB 경계, 서버로는 Login·DBWorker만), `SharedDiscovery`(서비스 찾기), `SharedObservability`(여섯 서버가 같은 방식으로 붙이는 관측과 종료).
- **호스트 구성은 `Program.cs`의 호출 순서다.** 확장 메서드 한 줄씩으로 공통 기능을 붙이고, 종료 처리는 맨 끝에 등록해야 직접 등록한 서비스 중 가장 먼저 멈춘다. 이 순서를 검사하는 코드는 없다.
- **빌드 정책은 버전과 경고에 강하다.** 중앙 패키지 관리, SDK 고정, 경고의 오류화, 취약 패키지 차단이 실제로 빌드를 막는 것을 확인했다. 구조에는 약하다.
- **공유에는 비용이 있다.** 서버마다 DLL 사본을 들고 나가고, 한 줄 변경이 여러 서버를 깨뜨리고, 솔루션 밖의 소비자는 깨져도 모른다. 새 코드는 쓰는 곳에 먼저 두고 두 번째 사용자가 생기면 올린다.
- **중복은 남아 있다.** Redis 키·Lua(서버 → 서버 금지의 부작용), DB 재시도 루프(한 서버 안), 호스트 보일러플레이트가 그것이다. 쓰이지 않는 패키지 참조와 확장 메서드도 찾았다.

코드를 읽다 찾은 약점(6.5.2절)과 문서-코드 불일치(6.5.3절)는 숨기지 않고 적었다. 구조의 부족은 대부분 "코드가 틀렸다"가 아니라 **"규칙을 강제하는 장치가 없다"**였다.

2부는 여기서 끝난다. 4장은 바이트 한 줄이 어떻게 생겼는지를, 5장은 그 바이트가 어떻게 안전하게 오가는지를, 이 장은 그 모든 코드가 어느 프로젝트에 살고 서로 어떻게 연결되는지를 다루었다. 다음 **3부는 7장 LoginServer**에서 시작한다. 첫 서버를 코드로 따라가며 이 장의 `Program.cs` 패턴이 실제 서버에서 어떻게 조립되는지([7.3.1절](../part3-entry/ch07-login-account.md#731-조립-programcs가-계층을-잇는다))를 본다. 로그인 한 번이 계정·토큰·티켓으로 이어지는 과정이 이후 모든 장의 출발점이다.

**함께 읽을 문서**: [아키텍처](../part1-start/ch03-architecture.md), [학습 경로](../appendix/d-reading-map.md), [패킷 규약](ch04-packets.md), [관측](../../docs/operations-runbook.md#observability), [확장](../part7-operations/ch31-scale-out.md), [상용 격차](../../docs/production-gap.md), [용어집](../appendix/a-glossary.md).

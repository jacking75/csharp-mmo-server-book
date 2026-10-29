# 1장 이 책을 읽는 법과 프로젝트 둘러보기

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 책의 현관이다. 이 책이 누구를 위해 무엇을 약속하는지, 이 저장소가 어떤 문제를 풀려고 만들어졌고 어디까지 풀었는지, 폴더와 서버가 어떻게 생겼는지, 한 번의 플레이가 어떤 길을 지나가는지, 그리고 내 컴퓨터에서 빌드하고 테스트를 돌려 보는 방법까지 한 장에 담는다. 깊은 코드 분석은 하지 않는다. 대신 뒤의 서른다섯 장을 읽다가 길을 잃었을 때 돌아와서 다시 펴 볼 수 있는 **지도**를 만드는 것이 이 장의 일이다.

**먼저 알고 오면 좋은 것**: C#의 문법과 `async`/`await`를 읽을 수 있으면 된다. 서버 개발 경험은 필요 없다. 이 장은 이 책에서 유일하게 **아무것도 모르고 읽어도 되는** 장이다.

**이 장을 읽고 나면** 다음을 할 수 있다.

1. 이 책이 나에게 맞는 책인지 판단하고, 내 목적(입장까지만 / 동시성과 운영 / 처음부터)에 맞는 읽기 길을 고른다.
2. 저장소의 주요 폴더가 각각 무엇인지, 서버 여섯 종이 한 줄로 무슨 일을 하는지 말한다.
3. 로그인부터 종료까지 한 번의 플레이를 일곱 단계로 나누고, 각 단계를 다루는 장을 찾는다.
4. 내 컴퓨터에서 `dotnet build`와 단위 테스트를 돌려 **경고 0·오류 0·테스트 192건 통과**를 확인하고, 막혔을 때 어디를 볼지 안다.

---

## 1.1 이 장에서 풀 문제

낯선 코드 저장소를 처음 열었을 때 신입이 겪는 어려움은 대개 코드가 어려워서가 아니다. **어디서부터 읽어야 할지 모르는 것**이 먼저다. 이 저장소에는 서버 프로그램이 여섯 종류, 공용 라이브러리가 다섯 개, 문서가 스물여섯 편 있고 서버를 한 번 띄우면 프로세스가 열다섯 개 뜬다. 이 숫자만 봐도 압도당하기 충분하다.

그래서 이 장은 세 가지 질문에 답한다.

| 질문 | 답하는 곳 |
| --- | --- |
| 이 책은 누구를 위한 책이고, 읽고 나면 무엇이 남는가 | [1.3](#13-이-책은-누구를-위한-책인가) |
| 이 저장소는 왜 만들어졌고, 무엇을 숨기지 않겠다고 약속하는가 | [1.4](#14-이-저장소가-풀려는-문제와-정직한-경계) |
| 무엇이 어디에 있고, 서버 하나가 무슨 일을 하는가 | [1.5](#15-폴더-지도와-서버-여섯-종), [1.6](#16-한-번의-플레이-여정) |
| 이 책을 어떤 순서로, 어떤 약속을 믿고 읽는가 | [1.7](#17-이-책의-구성과-읽는-길) |
| 내 컴퓨터에서 어떻게 돌려 보는가 | [1.8](#18-개발-환경-준비), [1.9](#19-빌드와-단위-테스트-직접-실행), [1.10](#110-서버-전체-기동과-testclient-접속) |

이 장은 새로운 실험이나 깊은 코드 분석을 하지 않는다. 숫자와 명령은 두 종류로 구분해서 쓴다. **[직접 실행]**은 이 장을 쓰면서 실제로 돌려서 확인한 것이고, **[문서 근거]**는 저장소의 문서와 스크립트를 읽고 옮긴 것이다. 서버 전체 기동은 다른 작업이 같은 컴퓨터의 포트를 쓰고 있을 수 있어 이 장에서 실행하지 않았으므로 전부 [문서 근거]다.

---

## 1.2 큰 그림

### 1.2.1 한눈에 보는 이 장

```mermaid
flowchart LR
  A["이 책은 누구를 위한가<br/>(1.3)"] --> B["저장소의 목표와 경계<br/>(1.4)"]
  B --> C["폴더와 서버 지도<br/>(1.5)"]
  C --> D["플레이 여정 일곱 단계<br/>(1.6)"]
  D --> E["책의 구성과 읽는 길<br/>(1.7)"]
  E --> F["환경 준비<br/>(1.8)"]
  F --> G["빌드·테스트 직접 실행<br/>(1.9)"]
  G --> H["서버 기동과 TestClient<br/>(1.10)"]
```

앞쪽 네 칸은 읽기만 하면 된다. 뒤쪽 세 칸은 손으로 해 보는 부분이며 [1.9](#19-빌드와-단위-테스트-직접-실행)까지는 이 컴퓨터에서 이미 해 본 결과를 싣는다.

### 1.2.2 새로 나오는 말

이 장에서 처음 만나는 말을 모았다. 정식 정의는 [부록 A 용어집](../appendix/a-glossary.md)에 있고, 각 장이 처음 나올 때 다시 풀어 준다.

| 말 | 한 줄 뜻 | 깊게 다루는 곳 |
| --- | --- | --- |
| 서버 권위 | 무엇이 사실인지를 서버만 정한다. 클라이언트는 의사만 전한다 | [2장](ch02-server-basics.md) |
| 게임 루프·틱 | 서버가 세계를 고정 간격(이 저장소는 50ms)으로 한 걸음씩 진행시키는 반복 | [12장](../part4-field/ch12-tick-loop.md) |
| 단일 writer | 한 값을 고칠 수 있는 주체를 항상 하나로 만드는 설계 | [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md) |
| 멱등 | 같은 요청을 여러 번 보내도 효과가 한 번과 같은 성질 | [28장](../part6-concurrency/ch28-transaction-idempotency.md) |
| lease | 기간이 있는 독점 사용권. 반납을 잊어도 기간이 지나면 풀린다 | [9장](../part3-entry/ch09-redis-ticket.md), 27장 |
| drain | 새 일은 받지 않고 하던 일을 끝낸 뒤 저장하고 종료하는 정상 종료 | [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |
| AOI(관심 영역) | 플레이어에게 가까운 것만 보내는 시야 관리 | [16장](../part4-field/ch16-aoi.md) |

---

## 1.3 이 책은 누구를 위한 책인가

### 1.3.1 독자

이 책의 독자는 **C#은 알지만 서버 경험이 적은 신입 게임 서버 개발자**다. 구체적으로는 다음 정도를 가정한다.

- C#의 클래스·인터페이스·제네릭, `async`/`await`와 `Task`를 읽을 수 있다.
- HTTP 요청과 응답이 무엇인지 안다. SQL의 `SELECT`와 `UPDATE`를 본 적이 있다.
- 게임 서버를 만들어 본 적은 없어도 된다. TCP 소켓과 Redis는 이 책이 처음부터 설명한다.

반대로 이 책은 다음을 목표로 하지 않는다. C# 문법 입문서가 아니고, 게임 기획이나 클라이언트 그래픽을 가르치는 책도 아니며, 대규모 부하 시험의 결과를 모은 성능 보고서도 아니다.

### 1.3.2 읽고 나면 무엇이 남는가

이 책의 목표는 한 문장이다. **이 저장소를 처음 열어도 요청 하나가 어느 서버·스레드·저장소를 거치는지 스스로 따라갈 수 있게 한다.** 이 목표를 뒤집어 보면 읽고 난 뒤의 자신을 이렇게 시험해 볼 수 있다.

- 계정 이름과 비밀번호를 넣고 버튼을 누른 순간부터 캐릭터가 마을에 서 있기까지, 거치는 서버와 Redis 키와 DB 행을 순서대로 말할 수 있다.
- "같은 요청이 두 번 오면", "프로세스가 중간에 죽으면", "두 요청이 동시에 같은 값을 고치면"이라는 세 질문을 새 기능을 볼 때마다 스스로 던진다.
- 코드를 열었을 때 "이 줄이 왜 있는가"를 [겪은 실패](../part7-operations/ch36-failures-vs-production.md)나 테스트에서 찾을 수 있다.

### 1.3.3 이 책이 저장소의 `docs/`와 다른 점

저장소의 `docs/` 폴더에는 설계 문서가 이미 있다. 그 문서들은 "결정과 근거"를 압축해 둔 참고서다. 이 책은 같은 내용을 **처음부터 순서대로, 코드를 읽으며 풀어 쓴 입문서**다. 겹치는 부분은 `docs/`를 근거로 삼되 베끼지 않고 링크한다. 두 가지가 다른 점을 표로 비교하면 이렇다.

| | `docs/` 문서 | 이 책 |
| --- | --- | --- |
| 목적 | 결정과 근거를 빠짐없이 압축 | 처음 읽는 사람이 따라가게 풀어 씀 |
| 순서 | 주제별 참고서(찾아보는 용도) | 입력 하나가 지나가는 순서 |
| 코드 | 파일 이름을 가리킴 | 실제 코드를 줄 번호와 함께 인용하고 한 줄씩 읽음 |
| 실패 | 설계 결정의 일부로 서술 | 장마다 "실패했을 때 일어나는 일" 절 |
| 한계 | `production-gap.md`에 모아 둠 | 장마다 "단순화한 것과 못 한 것" 절 |

문서가 이미 있다고 이 책이 필요 없는 것은 아니다. 참고서는 답을 알고 찾는 사람에게 좋고, 입문서는 질문부터 만들어 주는 책이다.

---

## 1.4 이 저장소가 풀려는 문제와 정직한 경계

### 1.4.1 학습과 상용 품질, 두 가지를 동시에

저장소 루트의 `AGENTS.md`가 이 프로젝트의 목적을 적은 첫 대목이다.

```markdown
## 프로젝트 목적
- 이 프로젝트의 목적은 **온라인 게임 서버 개발 방법을 학습하는 것**이다.
- 단, 학습용의 품질 낮은 게임 서버가 아니라 **실제 상용 서비스에 투입할 수 있는 품질**의 게임 서버를 만든다.
- 그래서 예제 수준의 임시방편은 허용하지 않는다. 생략한 예외 처리, 검증 없이 믿는 클라이언트 입력, 하드코딩한 설정, 정리 없이 끊는 종료가 여기에 해당한다.
- 기능 하나를 넣을 때는 장애 대응(단일 writer·멱등·트랜잭션·정상 종료), 운영 수단(배포·마이그레이션·백업/복구·운영 API·로그), 검증(단위 테스트·DB 계약 검사·종단 검사)을 함께 갖춘다.
- 못 한 것은 감추지 않고 이유와 함께 문서에 남긴다.
- 동시에 학습이 목적이므로 코드는 읽어서 이해되어야 한다. 아래 구현 핵심 원칙이 그 기준이다.
```
*`AGENTS.md:3-9`*

처음 읽으면 두 문장이 서로 부딪힌다. "학습이 목적"이라면서 "예제 수준의 임시방편은 허용하지 않는다"고 한다. 보통 학습용 서버는 로그인과 이동이 되는 데서 멈춘다. 이 저장소는 그 반대로, 교재가 잘 다루지 않는 부분을 중심에 놓는다. [README](../../README.md)의 표현으로는 "같은 요청이 두 번 오거나, 프로세스가 중간에 죽거나, 클라이언트가 값을 조작해도 소유권과 재화가 어긋나지 않게 하는 방법"이다.

이 책이 앞으로 계속 쓸 기준은 두 가지다. **기능 하나를 볼 때 장애 대응·운영 수단·검증이 함께 있는지 본다.** 그리고 그것들이 **읽어서 이해될 만큼 단순한지** 본다. 두 번째 기준을 정한 것이 같은 문서의 구현 핵심 원칙이다.

```markdown
## 구현 핵심 원칙
- YAGNI (You Aren't Gonna Need It) 원칙을 중요하게 지킨다. 나중에 필요할 것이라고 '미리 짐작'해서 코드를 작성하지 않는다.
- KISS (Keep It Simple, Stupid) 원칙을 중요하게 지킨다. 코드를 작성할 때 불필요하게 장황하고 복잡하게 만드는 것을 경계한다.
- Intention-Revealing Names (Clean Code) + Self-Documenting Code — 코드 자체가 의도를 드러내게 하라.
```
*`AGENTS.md:19-22`*

YAGNI는 "나중에 필요할 것 같아서" 미리 만들지 않는 것이고, KISS는 불필요하게 복잡하게 만들지 않는 것이다. 이 두 원칙은 이 책을 읽는 방법에도 영향을 준다. 코드가 단순하기 때문에 읽을 수 있고, 일부러 단순하게 만든 곳은 "이 저장소가 단순화한 것" 절에서 상용이라면 무엇이 더 필요한지를 함께 적는다.

### 1.4.2 이 저장소가 실제로 갖춘 것

README는 다음을 구현했다고 적는다. 이 책은 이 목록을 장마다 하나씩 코드로 확인한다.

- 로그인, 월드·캐릭터 선택, 일회용 티켓으로 Gateway에 들어가 Field에 입장.
- 50ms 고정 틱의 서버 권위 이동, 시야(AOI) 기반 delta 전송, 클라이언트 예측·보정.
- NPC·전투·스킬·아이템·퀘스트·파티·거래·채팅.
- lease·epoch·version을 쓰는 단일 writer, 멱등 영수증, 트랜잭션.
- 정상 종료(drain), 마이그레이션, 백업·복구 훈련, 구조화 로그·메트릭·추적, 운영 API.
- xUnit 단위 테스트, DB 계약 검사, 15개 프로세스 종단 검사, 봇 부하 클라이언트.

### 1.4.3 정직한 경계

"상용 품질을 목표로 만들었다"는 말은 "상용이다"와 다르다. 이 책은 그 차이를 숨기지 않는 것을 가장 중요한 약속으로 삼는다. 저장소가 스스로 밝히고 있는 경계의 예가 이렇다. 모두 README의 "현재 범위의 경계" 절과 [상용과의 차이](../../docs/production-gap.md) 문서에 있는 것이다([문서 근거]).

- 캐릭터 단위 샤딩은 없다. 월드가 샤드의 단위다.
- 게임 상태를 가진 Redis 자체는 아직 단일 장애 지점이다.
- CI 파이프라인과 컨테이너(Docker)는 의도적으로 두지 않았다.
- Prometheus·Grafana 설정 파일은 있지만 대시보드 표시는 실행해서 검증하지 않았다.
- 전투는 닫힌 루프지만 폭이 좁다. NPC는 맞았을 때만 반격하고, 크리티컬·명중·회피는 없다.

이 책은 한 걸음 더 나간다. 코드를 읽는 중에 **저장소가 스스로 적지 않은 약점**도 발견했고, 그것도 해당 장의 "단순화한 것과 못 한 것" 절에 적었다. 문서와 코드가 어긋난 곳도 같은 절에 적는다. 이런 것들을 한눈에 모아 입문자의 시선으로 다시 정리한 곳이 [36장 겪은 실패와 상용과의 거리](../part7-operations/ch36-failures-vs-production.md)다. 이 장에서는 개별 결함을 나열하지 않는다. 지금은 "이 책은 저장소를 칭찬하려고 쓴 것이 아니라 이해시키려고 쓴 것이다"라는 태도만 기억하면 된다.

> **독자에게 부탁한다.** 이 저장소의 코드를 "정답"으로 외우지 말자. 이 저장소는 한 가지 합리적인 설계이고, 장마다 "다른 선택지는 무엇이었고 왜 이걸 골랐는가"를 묻는 것이 이 책의 방식이다. 코드와 책이 어긋난다면 코드가 맞고 책이 틀렸을 가능성이 높으니 알려 주기 바란다.

---

## 1.5 폴더 지도와 서버 여섯 종

### 1.5.1 폴더 지도

저장소 루트를 열면 폴더가 스무 개 남짓 보인다. 읽어야 할 곳만 추리면 아래 그림 한 장이다.

![저장소 폴더 지도: 서버 6종, 공용 라이브러리 5종, 클라이언트·검증·도구·자료](../images/ch01-repo-map.svg)

솔루션 파일 `MMORPG.slnx`가 서버·공용 라이브러리·테스트·도구 프로젝트를 한곳에 모은다. 아래가 서버 여섯 종이 솔루션에 어떻게 올라가 있는지다.

```xml
  <Folder Name="/Servers/">
    <Project Path="CharacterInfoServer/CharacterInfoServer.csproj" />
    <Project Path="DBWorkerServer/DBWorkerServer.csproj" />
    <Project Path="FieldServer/FieldServer.csproj" />
    <Project Path="GatewayServer/GatewayServer.csproj" />
    <Project Path="LoginServer/LoginServer.csproj" />
    <Project Path="NPCServer/NPCServer.csproj" />
  </Folder>
```
*`MMORPG.slnx:20-27`*

여기서 눈여겨볼 것은 **TestClient가 솔루션에 없다**는 점이다. 파일 맨 위의 주석이 이유를 적는다. TestClient는 Windows 전용(MonoGame WindowsDX와 WinForms, 그리고 시스템 폰트 "맑은 고딕")이라서 Linux에서도 서버를 빌드할 수 있도록 솔루션에서 뺐다. 그래서 TestClient는 `dotnet build TestClient/TestClient.csproj`로 따로 빌드한다. 이 사실 하나가 1.8절의 환경 표가 1단계와 2단계로 나뉘는 이유다.

공통 빌드 설정은 루트의 `Directory.Build.props` 한 곳에 있다.

```xml
  <PropertyGroup>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
```
*`Directory.Build.props:7-11`*

`TreatWarningsAsErrors`가 `true`이므로 **경고 하나가 곧 빌드 실패**다. 뒤 장에서 코드를 직접 고쳐 보는 실습을 할 때 이 설정 때문에 빌드가 깨지는 일이 있을 것이다. 이는 불편이 아니라 의도다. 경고를 쌓아 두지 않는다는 이 저장소의 태도를 보여 주는 한 줄이다.

### 1.5.2 서버 여섯 종, 한 줄씩

서버는 **프로세스가 따로 뜨는 프로그램**이다. 한 프로그램 안의 클래스가 아니라 별개로 실행되고, 서로 네트워크로 통신한다. 한 줄 소개는 README의 "저장소 지도"를 따른다. 3장에서 각각의 책임과 경계를 자세히 다룬다.

| 서버 | 한 줄 소개 | 색 | 깊게 다루는 곳 |
| --- | --- | --- | --- |
| `LoginServer` | 계정·월드·캐릭터 HTTP API와 입장 대기열(SSE). ASP.NET Core | 초록 | [7장](../part3-entry/ch07-login-account.md), [8장](../part3-entry/ch08-world-character.md) |
| `GatewayServer` | 클라이언트 TCP 접속점. 암호화 링크, 인증, 유입 제한, Field 라우팅 | 초록 | [10장](../part3-entry/ch10-gateway-field-entry.md), [11장](../part3-entry/ch11-session-lifecycle.md) |
| `FieldServer` | 맵·채널 단위 50ms 권위 루프. 이동·전투·스킬·AOI | 노랑 | [12장](../part4-field/ch12-tick-loop.md)~[18장](../part4-field/ch18-transition-leave-save.md) |
| `NPCServer` | Field가 맡지 않은 맵의 NPC 순찰·저장. 맵 lease로 분할·인계 | 노랑 | [17장](../part4-field/ch17-npc.md) |
| `DBWorkerServer` | 월드별 DB 접근 전담. 트랜잭션·멱등 영수증·writer lease | 보라 | [28장](../part6-concurrency/ch28-transaction-idempotency.md), [30장](../part7-operations/ch30-db-layer-migration.md) |
| `CharacterInfoServer` | 월드를 가로지르는 캐릭터 조회 중계와 Redis 캐시 | 회색 | [8장](../part3-entry/ch08-world-character.md) |

서버를 눈에 익히는 가장 쉬운 방법은 "누가 누구를 부르는가"를 한 번 그려 보는 것이다. 아래는 README의 상세 구조도를 이 장의 목적에 맞게 줄인 것이다. 공개 진입점 둘(Login, Gateway)만 클라이언트와 직접 이야기하고, 나머지는 안쪽에서 서로 부른다.

```mermaid
flowchart LR
  C["TestClient"]
  L["LoginServer<br/>HTTPS API"]
  G["GatewayServer<br/>암호화 TCP"]
  CI["CharacterInfoServer"]
  F["FieldServer<br/>50ms 루프"]
  N["NPCServer"]
  D["DBWorkerServer"]
  DB[("DB<br/>SQLite·MySQL·PostgreSQL")]
  R[("Redis")]
  C -->|"로그인·캐릭터"| L
  C <-->|"게임 세션"| G
  L --> CI
  CI --> D
  L --> R
  G --> R
  G <--> F
  F --> D
  N --> D
  D --> DB
```

이 그림은 **단순화한 것**이다. 실제 구조도에는 서비스 등록소(Discovery Redis), Log DB, Master DB 같은 상자가 더 있고 Gateway와 DBWorker 사이의 호출도 있다. 전체 구성도는 README의 "서버 구조 한눈에 보기"에 있고, 이 책은 [3장](ch03-architecture.md)에서 그 그림을 한 상자씩 풀어 쓴다. 프로세스 수도 짚어 둔다. 서버 종류는 여섯이지만 `Start-Servers.ps1`이 띄우는 프로세스는 **열다섯 개**다. 월드가 둘이고 Field가 맵·채널로 나뉘며 Gateway가 월드 1에 둘 있기 때문이다([문서 근거], `docs/usage.md`).

---

## 1.6 한 번의 플레이 여정

이 책의 뼈대는 한 번의 플레이다. 계정으로 로그인해서 캐릭터를 고르고 마을에 들어가 걷고 NPC를 쓰러뜨리고 접속을 종료하는, 누구나 해 본 순서다. 아래 그림의 파란 점이 일곱 단계를 차례로 지나가며 각 단계가 이 책 몇 장인지 보여 준다.

![로그인에서 종료까지 일곱 단계를 파란 점이 차례로 지나가는 플레이 여정](../images/ch01-play-journey.svg)

단계마다 거치는 곳과 책의 위치를 표로 다시 정리한다. "하는 일" 칸은 README의 구현 기능 목록에서 가져왔다.

| 단계 | 하는 일 | 주로 거치는 곳 | 책의 위치 |
| --- | --- | --- | --- |
| 1 로그인 | 계정을 만들고 로그인한다. Redis에 인증 세션이 생긴다 | Login, Redis | [7장](../part3-entry/ch07-login-account.md) |
| 2 월드·캐릭터 | 월드를 고르고 캐릭터를 만들거나 고른다. 일회용 입장 티켓이 발급된다 | Login, CharacterInfo, DBWorker, Redis | [8장](../part3-entry/ch08-world-character.md), [9장](../part3-entry/ch09-redis-ticket.md) |
| 3 Field 입장 | 티켓을 들고 Gateway에 TCP로 접속한다. 티켓이 소비되고 계정 lease가 잡히며 Field에 자리가 생긴다 | Gateway, Redis, Field, DBWorker | [10장](../part3-entry/ch10-gateway-field-entry.md), [11장](../part3-entry/ch11-session-lifecycle.md) |
| 4 이동 | 키를 누르면 서버가 50ms 틱 안에서 위치를 정하고 근처의 변화만 시야로 보낸다 | Field, 클라이언트 | [12장](../part4-field/ch12-tick-loop.md), [14장](../part4-field/ch14-map-movement.md)~[16장](../part4-field/ch16-aoi.md) |
| 5 전투 | NPC를 공격하고 스킬을 쓴다. 처치 보상이 DBWorker의 한 트랜잭션으로 들어간다 | Field, DBWorker | [17장](../part4-field/ch17-npc.md), [19장](../part5-content/ch19-combat-growth.md)~[21장](../part5-content/ch21-items-shop.md) |
| 6 저장·퇴장 | 퇴장할 때 캐릭터 상태를 저장하고 lease를 반납한다. 맵을 옮길 때도 같은 일이 일어난다 | Field, DBWorker | [18장](../part4-field/ch18-transition-leave-save.md), [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md), [28장](../part6-concurrency/ch28-transaction-idempotency.md) |
| 7 종료 | 서버가 새 일을 받지 않고 접속자를 저장한 뒤 내려간다. 데이터는 백업·복구로 지킨다 | 서버 전체 | [25장](../part6-concurrency/ch25-async-task-cancel.md), [33장](../part7-operations/ch33-deploy-shutdown-backup.md) |

그림에는 **정상 경로 한 줄**만 그렸다. 실제로는 어느 단계에서든 연결이 끊기거나 프로세스가 죽을 수 있다. 짧은 단절은 재개 토큰으로 로그인과 재입장 없이 이어지는데, 이것이 11장의 주제다. 여섯 번째 단계의 "퇴장"도 정상 퇴장 하나만 있는 것이 아니라 비정상 종료 뒤 lease가 만료되는 경로가 있다. 이 책이 장마다 "실패했을 때 일어나는 일" 절을 두는 이유는 이 한 줄 아래에 가려진 수많은 갈림길이 서버 개발의 대부분이기 때문이다. 이 감각은 [2장](ch02-server-basics.md)이 숫자와 함께 먼저 잡아 준다.

---

## 1.7 이 책의 구성과 읽는 길

### 1.7.1 7부 36장

책은 일곱 부로 나뉜다. 다음 표는 `book/README.md`의 목차와 같은 제목이다. 이 표의 장 제목은 그 목차에서 그대로 옮겼다.

| 부 | 장 | 제목 |
| --- | ---: | --- |
| 1부 시작하기 | 1장 | 이 책을 읽는 법과 프로젝트 둘러보기 |
|  | 2장 | [온라인 게임 서버 기초](ch02-server-basics.md) |
|  | 3장 | [서버 전체 구조](ch03-architecture.md) |
| 2부 통신의 기초 | 4장 | [패킷과 프로토콜](../part2-network/ch04-packets.md) |
|  | 5장 | [연결과 암호화](../part2-network/ch05-connection-crypto.md) |
|  | 6장 | [공통 라이브러리 지도](../part2-network/ch06-shared-libraries.md) |
| 3부 계정 생성에서 필드 입장까지 | 7장 | [LoginServer — 계정 생성과 로그인](../part3-entry/ch07-login-account.md) |
|  | 8장 | [월드·캐릭터 생성과 선택](../part3-entry/ch08-world-character.md) |
|  | 9장 | [Redis — 토큰·티켓·계정 lease](../part3-entry/ch09-redis-ticket.md) |
|  | 10장 | [Gateway 접속과 Field 입장](../part3-entry/ch10-gateway-field-entry.md) |
|  | 11장 | [세션 수명 — 재접속·인계·대기열](../part3-entry/ch11-session-lifecycle.md) |
| 4부 필드 안의 세계 | 12장 | [고정 틱 게임 루프](../part4-field/ch12-tick-loop.md) |
|  | 13장 | [플레이어 상태와 필드 월드 모델](../part4-field/ch13-player-world-model.md) |
|  | 14장 | [맵·이동·충돌](../part4-field/ch14-map-movement.md) |
|  | 15장 | [클라이언트 예측·보정·보간](../part4-field/ch15-client-prediction.md) |
|  | 16장 | [시야(AOI)](../part4-field/ch16-aoi.md) |
|  | 17장 | [NPC](../part4-field/ch17-npc.md) |
|  | 18장 | [맵 전이·채널 변경·퇴장과 저장](../part4-field/ch18-transition-leave-save.md) |
| 5부 콘텐츠 구현 | 19장 | [전투와 성장](../part5-content/ch19-combat-growth.md) |
|  | 20장 | [스킬과 버프](../part5-content/ch20-skills-buffs.md) |
|  | 21장 | [아이템·인벤토리·장비·상점](../part5-content/ch21-items-shop.md) |
|  | 22장 | [퀘스트·거래·파티·채팅](../part5-content/ch22-quest-trade-party-chat.md) |
|  | 23장 | [기획 데이터 파이프라인](../part5-content/ch23-data-pipeline.md) |
| 6부 멀티스레드와 일관성 | 24장 | [스레드 모델 한눈에 보기](../part6-concurrency/ch24-thread-model.md) |
|  | 25장 | [async/await·Task·취소와 종료](../part6-concurrency/ch25-async-task-cancel.md) |
|  | 26장 | [액터형 명령 큐와 배압](../part6-concurrency/ch26-actor-queue-backpressure.md) |
|  | 27장 | [단일 writer와 lease·epoch](../part6-concurrency/ch27-single-writer-lease-epoch.md) |
|  | 28장 | [트랜잭션·멱등·동시성 제어](../part6-concurrency/ch28-transaction-idempotency.md) |
|  | 29장 | [동시성 버그 사례와 검증](../part6-concurrency/ch29-concurrency-bugs.md) |
| 7부 운영하는 서버 | 30장 | [DB 계층과 마이그레이션](../part7-operations/ch30-db-layer-migration.md) |
|  | 31장 | [확장 — 채널·디스커버리·샤드](../part7-operations/ch31-scale-out.md) |
|  | 32장 | [관측 — 로그·메트릭·추적·게임 로그](../part7-operations/ch32-observability.md) |
|  | 33장 | [배포·정상 종료·백업과 복구](../part7-operations/ch33-deploy-shutdown-backup.md) |
|  | 34장 | [보안과 치팅 대응](../part7-operations/ch34-security-cheat.md) |
|  | 35장 | [테스트와 검증](../part7-operations/ch35-testing.md) |
|  | 36장 | [겪은 실패와 상용과의 거리](../part7-operations/ch36-failures-vs-production.md) |

![7부 36장 로드맵과 두 가지 추천 읽기 길](../images/ch01-book-map.svg)

부별 한 줄 요약은 이렇다.

| 부 | 한 줄 |
| --- | --- |
| 1부 시작하기 | 이 책 읽는 법, 온라인 게임 서버의 기본 생각, 서버 전체 구조 |
| 2부 통신의 기초 | 패킷의 바이트, 연결과 암호화, 서버들이 함께 쓰는 라이브러리 |
| 3부 계정 생성에서 필드 입장까지 | 로그인부터 Field에 서기까지 한 줄을 끝까지 따라간다 |
| 4부 필드 안의 세계 | 이 서버의 심장. 틱, 이동, 시야, NPC, 맵 전이와 저장 |
| 5부 콘텐츠 구현 | 전투·스킬·아이템·퀘스트·거래와 기획 데이터 |
| 6부 멀티스레드와 일관성 | 이 책의 중심. 스레드 모델에서 단일 writer, 트랜잭션, 실제 버그 사례까지 |
| 7부 운영하는 서버 | DB 계층, 확장, 관측, 배포와 종료, 보안, 테스트, 그리고 상용과의 거리 |

### 1.7.2 추천 읽기 길 세 가지

처음부터 끝까지 읽는 것이 가장 좋지만 모든 사람이 그럴 수는 없다. 2장(2.13.4절)에 목적별 길을 짧게 소개했는데, 여기서는 이 책의 모든 부를 고려해 세 길로 다시 정리한다. 로드맵 그림의 녹색·주황 점이 길 2와 길 3이다.

걸리는 시간을 기준으로 한 경로(30분·반나절·1주)는 [부록 D](../appendix/d-reading-map.md)에 따로 있다.

| 길 | 대상 | 읽는 순서 | 얻는 것 |
| --- | --- | --- | --- |
| 길 1. 처음부터 | 시간이 있고 한 번에 끝내고 싶은 사람 | 1장부터 36장까지 번호 순서 | 전체. 앞 장이 뒤 장의 전제가 되도록 배열했다 |
| 길 2. 입장까지만 | 로그인과 접속 흐름을 먼저 이해하고 싶은 사람 | 1~5장, 7~10장 (6장은 막힐 때 찾아본다, 11장은 이어서) | 요청 하나가 Login에서 Gateway를 거쳐 Field에 서기까지의 길을 코드로 따라간다 |
| 길 3. 동시성·운영 집중 | 일관성과 운영을 먼저 보고 싶은 사람 | 1~3장, 9·10장, 13장, 24~29장, 32·33장, 35·36장 | 단일 writer·lease·멱등·종료의 뼈대와 그것을 검증하는 법 |

길 3은 24장 이후가 전부 이해되려면 입장 절차(10장)에서 lease가 어디서 잡히는지, 필드 월드 모델(13장)에서 상태를 누가 바꾸는지를 먼저 알아야 해서 그 두 장을 앞에 끼웠다. 이 선택은 이 책의 판단이다. 막히면 건너뛴 장으로 돌아가면 된다.

### 1.7.3 장의 공통 구성

핵심 장은 모두 같은 모양으로 쓰였다. 모양을 알면 어느 부분을 먼저 읽을지 고를 수 있다.

```mermaid
flowchart LR
  A["이 장에서<br/>풀 문제"] --> B["큰 그림<br/>그림·새로 나오는 말"]
  B --> C["코드 따라가기<br/>줄 번호와 함께"]
  C --> D["실패했을 때<br/>일어나는 일"]
  D --> E["단순화한 것과<br/>못 한 것"]
  E --> F["직접 해 보기"]
  F --> G["정리와<br/>다음 장 연결"]
```

시간이 없으면 "풀 문제"와 "큰 그림"만 읽어도 흐름은 잡힌다. 코드를 읽는 힘을 기르고 싶으면 "코드 따라가기"를 열린 에디터 옆에 두고 읽는다. 실패 경로와 "단순화한 것과 못 한 것" 절은 이 책이 가장 아끼는 곳이다. 상용 품질이 정상 경로가 아니라 이 두 절에서 갈리기 때문이다.

### 1.7.4 표기 약속

이 책 전체가 같은 약속을 쓴다. 장을 읽다가 헷갈리면 이 표로 돌아온다.

| 표기 | 뜻 |
| --- | --- |
| 코드 블록과 그 바로 아래의 `*경로:시작줄-끝줄*` | 저장소의 그 파일 그 줄을 **그대로** 복사한 것. 열어서 대조할 수 있다. 줄 번호는 이 책을 쓴 시점의 저장소(커밋 `b0c0135`)를 기준으로 한다 |
| "단순화한 예" | 설명하려고 줄이거나 바꾼 코드. 저장소에 그대로는 없다 |
| "저장소에 없는 일회용 코드" | 실습을 위해 새로 쓴 코드. 인용 표기를 붙이지 않는다 |
| **[직접 실행]** | 이 책을 쓰면서 실제로 돌려서 확인한 출력이나 값 |
| **[도출]** (또는 [코드에서 도출]) | 코드를 읽고 계산하거나 추론한 값. 돌려 보지는 않았다 |
| **[재현]** | 문제를 일부러 일으켜 다시 만들어 본 것(변이 실험, 경쟁 조건 재현 등). 6·7부의 몇몇 장에 나온다 |
| **[문서 근거]** | 저장소의 문서·스크립트에 적힌 내용을 옮긴 것. 이 책이 확인하지 않았다 |
| 저장소 문서의 값 | 문서가 측정해 둔 숫자. 이 책이 다시 재지 않았다 |
| 표시가 없는 숫자 | 코드에 적혀 있는 상수 |
| "단순화한 것과 못 한 것" 절 | 학습용으로 줄였거나 못 한 곳, 코드와 문서의 불일치. 약점을 숨기지 않는다 |
| "(결과는 이 책이 확인하지 않았다)" | 도전 과제의 답을 저자가 모른다는 표시 |

코드 인용에 대해 한 가지를 덧붙인다. 줄 번호는 저장소가 바뀌면 어긋난다. 어긋나면 파일 이름과 함수 이름으로 찾는다. 집필이 끝난 뒤 인용을 한꺼번에 저장소와 대조하는 검수 단계가 따로 있다.

---

## 1.8 개발 환경 준비

### 1.8.1 필요한 것과 선택인 것

이 저장소는 로컬에서 서버 열다섯 개를 띄우는 것이 목표이지만, 코드를 읽고 단위 테스트를 돌리는 데는 훨씬 적은 것으로 충분하다. 그래서 환경을 단계로 나눈다.

![개발 환경 준비 체크: 1단계 빌드·테스트, 2단계 전체 서버와 TestClient, 선택 항목](../images/ch01-env-check.svg)

| 구분 | 항목 | 필요한 때 | 확인 방법 |
| --- | --- | --- | --- |
| **필수** | .NET SDK 10.0.400 이상 | 빌드, 단위 테스트, 서버 실행 | `dotnet --version` |
| **필수**(서버 기동) | Windows 11 | TestClient와 로컬 실행 스크립트 | Windows 설정의 시스템 정보 |
| **필수**(서버 기동) | Windows PowerShell 5.1 (`powershell.exe`) | 로컬 실행·검증 스크립트 | `$PSVersionTable.PSVersion` |
| **필수**(서버 기동) | Redis (`127.0.0.1:6379`, 다르면 `MMORPG_REDIS`) | 전체 서버 기동, 일부 검사 | `Start-Servers.ps1`이 기동 때 접속을 검사한다 |
| **필수**(TestClient) | 시스템 폰트 "맑은 고딕" | TestClient 빌드·실행 | Windows 기본 포함 |
| 선택 | MySQL 8, PostgreSQL | DB 계약 검사(`Invoke-DatabaseProviderChecks.ps1`), 운영 provider 전환 | 해당 DB의 클라이언트 |
| 선택 | Node.js | 어셋 갤러리 로컬 서버(`serve-gallery.mjs`) | `node --version` |
| 선택 | 웹 브라우저(Chrome 등) | 어셋 갤러리 `gallery.html`, 이 책의 SVG 애니메이션 보기 | — |

이 표는 `docs/usage.md`의 "준비 사항"을 정리한 것이다([문서 근거]). 선택 항목의 Node.js와 브라우저는 이 저장소의 서버와는 아무 상관이 없고, 클라이언트 어셋을 눈으로 확인하는 데만 쓴다. Linux에서는 서버 빌드와 단위 테스트만 된다고 문서에 적혀 있다. 이 장을 쓴 환경은 Windows 11이어서 Linux 쪽은 이 책이 확인하지 못했다.

### 1.8.2 왜 PowerShell 7이 아니고 5.1인가

처음 보면 이상한 요구다. 이 저장소의 로컬 실행·검증 스크립트는 Windows PowerShell **5.1**로 쓰였고 PowerShell 7(`pwsh`)은 지원하지 않는다. `docs/usage.md`가 이유를 적는다. Login의 자체 서명 인증서를 5.1의 `ServicePointManager` 콜백으로 고정하는데, 그 방식이 7에서는 같은 방법으로 동작하지 않기 때문이다. 스크립트가 서버를 띄우는 방법과 클라이언트가 인증서를 확인하는 방법이 얽혀 있다는 뜻이다. 이 얽힘의 내용은 [5장](../part2-network/ch05-connection-crypto.md)에서 다룬다.

### 1.8.3 DB는 무엇을 골라야 하나

기본은 **SQLite**다. 파일 하나라서 설치할 것이 없고, 서버를 띄우는 스크립트가 개발 DB를 알아서 만든다. 저장소는 MySQL 8과 PostgreSQL에도 같은 스키마와 같은 계약을 제공하고 세 엔진이 같은 검사를 통과하는지 확인하는 도구가 있다. 그러니 이 책을 읽는 동안은 SQLite만으로 충분하다. MySQL과 PostgreSQL은 [30장](../part7-operations/ch30-db-layer-migration.md)을 읽을 때 궁금해지면 설치해도 늦지 않다.

참고로 `AGENTS.md`의 "서버 기술 스택"에는 MySQL 8만 나오고 SQLite와 PostgreSQL은 없다. README와 `docs/usage.md`는 SQLite를 개발 기본으로 적고 있다. 이 불일치는 문서가 쓰인 시기가 다른 데서 온 것으로 보이며([도출]), 코드와 스크립트의 실제 기본값은 SQLite다. 이 책은 코드 쪽을 따른다.

### 1.8.4 Redis는 WSL 안에

Windows에는 Redis 공식 배포판이 없으므로 `docs/usage.md`는 WSL 안에 설치하는 방법을 권한다. WSL2의 Redis는 Windows에서 `127.0.0.1:6379`로 그대로 접속된다. 설치와 기동 명령은 1.10절에서 인용한다.

---

## 1.9 빌드와 단위 테스트 직접 실행

이 절은 이 장에서 유일하게 직접 돌려 본 실험이다. 목적은 두 가지다. 독자가 자기 컴퓨터에서 같은 결과를 보면 환경이 맞다는 확인이 되고, 같은 결과가 안 나오면 아래 설명이 원인을 좁혀 준다.

### 1.9.1 실행 환경과 약속

이 장을 쓴 환경은 Windows 11 Pro, .NET SDK 10.0.400, Windows PowerShell 5.1.26100.9711, 저장소 커밋 `b0c0135`다. 저장소의 `bin`/`obj` 폴더를 건드리지 않도록 빌드 산출물의 위치를 `--artifacts-path`로 저장소 밖에 두었다. 이 옵션은 .NET SDK의 표준 옵션으로, `bin`·`obj`·`publish` 폴더를 지정한 경로 아래로 모은다. 저장소를 받은 독자는 이 옵션이 필요 없다. 그냥 저장소 루트에서 아래 명령을 치면 된다.

SDK 버전은 `global.json`이 정한다.

```json
{
  "sdk": {
    "version": "10.0.400",
    "rollForward": "latestFeature"
  }
}
```
*`global.json:1-6`*

`rollForward: latestFeature`는 "10.0.400 이상의 10.0.x 기능 밴드 중 가장 최신"이라는 뜻이다. 10.0.400보다 낮은 SDK만 설치되어 있으면 `dotnet` 명령이 SDK를 찾지 못해 실패한다.

### 1.9.2 SDK 확인

```text
> dotnet --version
10.0.400
```

[직접 실행]

### 1.9.3 전체 빌드

`MMORPG.slnx`는 서버 6, 공용 라이브러리 5, 테스트 5, 도구 4, 이렇게 스무 개 프로젝트를 한 번에 빌드한다. 산출물을 저장소 밖에 두고 빌드한 결과다.

```text
> dotnet build MMORPG.slnx --artifacts-path <scratchpad> -nologo -v q

빌드했습니다.
    경고 0개
    오류 0개

경과 시간: 00:00:19.08
```

[직접 실행] 경고 0개, 오류 0개, 약 19초. 패키지가 이미 내려받아져 있는 컴퓨터에서 처음부터 빌드한 값이다. 1.5.1절에서 본 `TreatWarningsAsErrors`가 `true`이므로 "경고 0개"는 우연이 아니라 강제된 결과다. 패키지를 처음 받는 컴퓨터에서는 `restore`가 더 걸린다.

### 1.9.4 단위 테스트, 그리고 첫 번째 함정

`dotnet test`는 `tests/UnitTests/UnitTests.csproj`의 xUnit 테스트를 돌린다. 저장소의 로컬 종합 검사 스크립트도 같은 명령을 쓴다.

```powershell
    # 단위 테스트는 외부 의존이 없으므로 통합 검증보다 먼저 돌린다. 하나가 실패해도 나머지 결과가 함께 보인다.
    dotnet test "tests/UnitTests/UnitTests.csproj" --no-build
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }
```
*`tools/local/Run-Checks.ps1:35-37`*

위 스크립트의 주석은 "단위 테스트는 외부 의존이 없다"고 말한다. 맞는 말이다. Redis도 DB 서버도 필요 없다. 그런데 이 장에서 처음 돌렸을 때는 **192건 중 35건이 실패**했다. 이유는 외부 서비스가 아니라 **저장소의 파일**이다. 이 장의 첫 실행이 저장소 밖에 산출물을 두는 방식이었기 때문에, 테스트 실행 파일이 저장소 폴더 구조를 못 찾은 것이다.

```text
실패!  - 실패:    35, 통과:   157, 건너뜀:     0, 전체:   192, 기간: 794 ms - UnitTests.dll (net10.0)
```

[직접 실행] 대표 오류는 `System.InvalidOperationException : 맵 자료(data/maps)를 찾을 수 없다. MMORPG_MAP_DIR 환경 변수로 경로를 지정할 수 있다.`였다. 맵 자료를 읽는 `MapCatalog`가 환경 변수를 먼저 보고, 없으면 실행 파일 위치에서 위로 올라가며 `data/maps`를 찾기 때문이다.

```csharp
        var configured = Environment.GetEnvironmentVariable(DirectoryVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!Directory.Exists(configured)) throw new InvalidOperationException($"{DirectoryVariable} 가 가리키는 디렉터리가 없다: {configured}");
            return configured;
        }
```
*`SharedWorld/MapCatalog.cs:109-114`*

`MMORPG_MAP_DIR`에 저장소의 `data/maps` 절대 경로를 주면 맵 문제는 풀리지만 실패는 **16건 남았다**([직접 실행]). 남은 테스트들은 다른 방식으로 저장소 구조를 가정했다. 하나는 실행 파일에서 위로 올라가며 `MMORPG.slnx`를 찾는다.

```csharp
    private static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MMORPG.slnx"))) directory = directory.Parent;
            return directory!.FullName;
        }
    }
```
*`tests/UnitTests/EquipmentAbundanceTests.cs:13-21`*

다른 하나는 `data/master` 폴더를 찾는다. 즉 단위 테스트는 "외부 서비스에는 독립적이지만 저장소 안에서 실행된다는 사실에는 의존한다". 이 장에서는 임시 폴더에 `MMORPG.slnx` 사본과 `data`·`TestClient` 폴더로 가는 디렉터리 연결(junction), `LoginServer/appsettings.json` 사본을 두어 이 가정을 맞추고(이때 `MMORPG_MAP_DIR`은 지웠다) 다시 돌렸다. 저장소 파일은 건드리지 않았다.

```text
통과!  - 실패:     0, 통과:   192, 건너뜀:     0, 전체:   192, 기간: 942 ms - UnitTests.dll (net10.0)
```

[직접 실행] 192건 전부 통과, 테스트 실행 자체는 942ms, 명령 전체는 약 8.5초(증분 빌드 포함). 실패 건수가 35 → 16 → 12 → 0으로 줄어든 순서는 [직접 실행]이고, 12건은 위 `MMORPG.slnx`를 찾는 테스트 묶음이다.

이 일을 길게 적은 이유가 있다. 신입이 가장 먼저 만나는 "내 컴퓨터에서만 안 되는" 문제의 전형이기 때문이다. 해법은 간단하다. **저장소를 받은 그대로, 저장소 루트에서 기본 옵션으로 실행한다.** 그러면 이 문제는 생기지 않는다. 다만 테스트가 저장소 파일 배치에 의존한다는 사실은 이 장이 직접 확인한 작은 약점이며([직접 실행]), `Run-Checks.ps1`의 "외부 의존이 없다"는 주석과 어긋나는 대목이기도 하다. 35장에서 테스트의 한계를 이야기할 때 다시 만난다.

> 이 장의 검증 환경(산출물을 저장소 밖에 두는 방식)은 독자가 따라 할 필요가 없다. 독자의 기대 결과는 단순하다. 저장소 루트에서 `dotnet build MMORPG.slnx`는 경고 0·오류 0, `dotnet test tests/UnitTests/UnitTests.csproj`는 192건 통과다. 건수는 저장소가 바뀌면 달라진다. 35장도 같은 192건을 기준으로 쓴다.

---

## 1.10 서버 전체 기동과 TestClient 접속

이 절은 **[문서 근거]**다. 이 장에서 실행하지 않았다. 서버 열다섯 개가 같은 컴퓨터의 포트(예: Login `25211`)를 쓰므로, 다른 작업이 이미 서버를 띄웠을 수 있는 환경에서 겹치지 않도록 일부러 실행하지 않았다. 아래 명령은 README의 "빠르게 실행해 보기"를 그대로 옮긴 것이다.

### 1.10.1 빠른 시작 한눈에

```powershell
# 0) Redis 를 띄운다. Windows 에는 공식 배포판이 없으므로 WSL 안에 설치하는 것이 가장 간단하다
wsl sudo apt install -y redis-server
wsl redis-server --daemonize yes      # Ubuntu는 apt 설치 때 서비스가 이미 떠서 "Address already in use"가 날 수 있다. 그러면 이미 떠 있는 것이니 넘어간다

# 1) 빌드
dotnet build MMORPG.slnx -c Debug
dotnet build TestClient/TestClient.csproj -c Debug

# 2) SQLite 개발 DB 를 만들고 서버 15개 프로세스를 띄운다
./tools/local/Initialize-Development.ps1
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
./tools/local/Start-Servers.ps1 -SkipChecks

# 3) 클라이언트를 실행해 계정을 만들고 접속한다 (2단계와 같은 PowerShell 세션에서)
& ./TestClient/bin/Debug/TestClient.exe

# 4) 끝나면 이 스크립트가 띄운 프로세스만 정상 종료한다
./tools/local/Stop-Servers.ps1
```
*`README.md:32-49`*

이 흐름을 그림으로 그리면 다음과 같다.

```mermaid
sequenceDiagram
  actor U as 개발자
  participant B as dotnet build
  participant I as Initialize-Development.ps1
  participant S as Start-Servers.ps1
  participant T as TestClient.exe
  participant P as Stop-Servers.ps1
  U->>B: MMORPG.slnx와 TestClient 빌드
  U->>I: SQLite 개발 DB 생성
  U->>S: MMORPG_INTERNAL_KEY 설정 뒤 실행
  S-->>U: 서버 15개 프로세스 기동
  U->>T: 같은 PowerShell 세션에서 실행
  T-->>U: 로그인 화면
  U->>P: 끝나면 실행
  P-->>U: 띄운 프로세스만 정상 종료
```

몇 가지는 설명이 필요하다.

- **`MMORPG_INTERNAL_KEY`** — 서버 사이의 내부 통신을 인증하는 키다. 로컬에서는 무작위 값을 그 세션에서 만들어 쓴다. 설정하지 않으면 `Start-Servers.ps1`이 바로 멈춘다.

```powershell
if ([string]::IsNullOrWhiteSpace($InternalKey)) {
    throw "Set MMORPG_INTERNAL_KEY before starting local servers."
}
```
*`tools/local/Start-Servers.ps1:27-29`*

- **`-SkipChecks`** — 위에서 이미 빌드했으니 기동 전 검사를 건너뛴다는 뜻이다. 빼면 기동 전에 `Run-Checks.ps1`이 돌고 TestClient까지 빌드한다.
- **같은 PowerShell 세션** — 스크립트가 Login·Gateway 인증서의 지문을 환경 변수 `MMORPG_LOGIN_THUMBPRINT`, `MMORPG_GATEWAY_THUMBPRINT`로 현재 세션에 채운다. TestClient가 그 값을 물려받아야 서버를 믿는다. 새 창에서 TestClient를 띄우면 지문이 없어 Gateway 핸드셰이크 검증이 실패한다(`TestClient/README.md`).
- **Redis 주소** — 기본은 `127.0.0.1:6379`이고 `MMORPG_REDIS`로 바꾼다.

```powershell
# Redis 주소는 MMORPG_REDIS로 바꿀 수 있다. 6379가 이미 다른 Redis에 잡힌 개발 머신을 위한 것이다.
$redisEndpoint = if ([string]::IsNullOrWhiteSpace($env:MMORPG_REDIS)) { "127.0.0.1:6379" } else { $env:MMORPG_REDIS }
```
*`tools/local/Start-Servers.ps1:31-32`*

- **Stop-Servers.ps1** — 이 스크립트가 띄운 프로세스만 종료한다. 기록한 PID의 실행 파일과 명령행 DLL이 모두 일치해야 종료하므로, 같은 컴퓨터의 다른 `dotnet` 프로세스를 건드리지 않는다(`docs/usage.md`).

### 1.10.2 더 가볍게 시작하기

월드 하나만 있으면 되는 단순한 확인에는 `Start-MinimalServers.ps1`이 6개 프로세스(Login, CharacterInfo, DBWorker, Field, Gateway, NPC)만 띄운다. 이 경우 인증서를 만들지 않으므로 Login은 http, Gateway는 평문이고 지문이 필요 없다. 월드 목록에 World 2도 보이지만 그쪽 서버는 없으므로 World 1만 선택한다. 서버 없이 클라이언트만 보고 싶으면 TestClient 실행 폴더의 `SaveData.json`에 `"ClientOnly": true`를 둔다. TestClient의 기본값은 온라인 모드다([문서 근거], `docs/usage.md`, `TestClient/README.md`).

### 1.10.3 TestClient에서 해 볼 것

로그인 화면에서 계정을 만들고, 월드 1을 고르고, 캐릭터를 만들고, 입장한다. 방향키나 WASD로 걷고, NPC를 클릭해 공격하고, `1`~`9` 키로 스킬을 쓴다. 이 조작은 1.6절의 일곱 단계 중 1~5단계와 그대로 겹친다. 하나씩 해 보면서 그림 속 파란 점이 어디에 있는지 떠올려 보자. 입장한 뒤 `F1`을 누르면 오브젝트 충돌 표시가 켜지는데, 14장에서 읽는 충돌 판정을 눈으로 확인하는 가장 빠른 방법이다.

### 1.10.4 막혔을 때

저장소 문서와 스크립트, 그리고 이 장의 실행에서 확인된 것만 모았다. 목록에 없는 문제는 `docs/usage.md`와 각 서버의 README에서 찾는다.

| 증상 | 원인 | 해결 | 근거 |
| --- | --- | --- | --- |
| 전체 서버를 띄우려는데 Redis에 접속이 안 된다 | Redis가 안 떠 있거나 다른 포트에 있다 | WSL에서 `redis-server`를 띄운다. 포트가 다르면 `$env:MMORPG_REDIS = "127.0.0.1:6380"`처럼 지정한다 | `docs/usage.md` |
| `redis-server --daemonize yes`가 `Address already in use`를 낸다 | Ubuntu는 `apt` 설치 때 서비스가 이미 뜬다 | 이미 떠 있는 것이니 넘어간다 | README, `docs/usage.md` |
| 6379가 이미 다른 Redis에 잡혀 있다 | 개발 머신에 다른 Redis가 있다 | 다른 포트에 띄우고 `MMORPG_REDIS`로 알려 준다. 스크립트와 검증 도구가 같은 값을 본다 | `docs/usage.md`, `Start-Servers.ps1:31` |
| 스크립트가 PowerShell 7에서 이상하게 동작한다 | 지문 고정이 5.1의 `ServicePointManager`에 기댄다 | `powershell.exe`(5.1)로 실행한다. `pwsh`는 지원하지 않는다 | README, `docs/usage.md` |
| `Set MMORPG_INTERNAL_KEY before starting local servers.` | 내부 키 환경 변수가 없다 | `$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")` 한 뒤 같은 세션에서 기동한다 | `Start-Servers.ps1:27` |
| TestClient가 서버에 접속하지 못한다 | 인증서 지문 환경 변수가 없는 다른 창에서 띄웠다 | `Start-Servers.ps1`을 실행한 **같은 PowerShell 세션**에서 띄운다 | `TestClient/README.md` |
| Minimal 서버로 띄웠는데 TestClient가 접속하지 못한다 | Minimal은 인증서 없이 http·평문으로 열리는데, 지문 환경 변수가 있으면 클라이언트가 https로 바꿔 붙는다([도출]) | 지문 환경 변수가 없는 세션에서 TestClient를 띄운다 | `docs/usage.md`, `TestClient/README.md` |
| Linux에서 TestClient가 빌드되지 않는다 | Windows 전용(WindowsDX, WinForms, 맑은 고딕) | 서버 빌드와 단위 테스트만 Linux에서 한다 | `MMORPG.slnx` 주석 |
| 단위 테스트가 `맵 자료(data/maps)를 찾을 수 없다`로 실패한다 | 실행 파일에서 위로 올라가도 저장소의 `data/maps`가 없다(산출물을 저장소 밖에 둔 경우 등) | 저장소 안의 기본 빌드 폴더에서 실행한다. 또는 `MMORPG_MAP_DIR`에 절대 경로를 준다 | 1.9.4절 [직접 실행] |
| 이전에 띄운 서버가 남아 있는 것 같다 | 종료하지 않은 채 다시 기동하려 했다 | `Stop-Servers.ps1`로 이 스크립트가 띄운 프로세스를 정리한다. 서버별 포트는 `Start-Servers.ps1`에 있다(Login은 `25211`) | `docs/usage.md` |

이 순서를 하나의 질문 흐름으로 줄이면 아래 그림이 된다.

```mermaid
flowchart TD
  A["막혔다"] --> B{"빌드·단위 테스트에서<br/>막혔나"}
  B -->|예| C{"맵 자료(data/maps)를<br/>찾을 수 없다고 하나"}
  C -->|예| C1["저장소 안에서 기본 옵션으로 실행<br/>또는 MMORPG_MAP_DIR 지정"]
  C -->|아니오| C2["dotnet --version이<br/>10.0.400 이상인가"]
  B -->|아니오| D{"서버 기동에서<br/>막혔나"}
  D -->|예| E{"Redis에<br/>접속되나"}
  E -->|아니오| E1["WSL에서 redis-server 기동<br/>포트가 다르면 MMORPG_REDIS"]
  E -->|예| F{"MMORPG_INTERNAL_KEY를<br/>이 세션에 설정했나"}
  F -->|아니오| F1["같은 세션에서 설정"]
  D -->|아니오| G["TestClient: Start-Servers를 실행한<br/>같은 PowerShell 세션인가"]
```

---

## 1.11 이 책을 읽는 요령

### 1.11.1 코드를 직접 연다

이 책에 인용된 코드는 짧은 조각이다. 그 조각이 파일 전체에서 어디에 있는지는 저장소에서 열어 봐야 보인다. 인용 아래의 `경로:줄` 표시를 보고 에디터에서 그 줄로 이동하자. 처음에는 조각만 읽고, 두 번째 읽을 때 앞뒤를 읽는 것이 좋다. 큰 파일을 읽는 요령은 [학습 경로와 코드 지도](../appendix/d-reading-map.md)에도 적혀 있다. 예를 들어 `FieldRuntime.cs`는 위에서 아래로 입장, 입력, 클라이언트 패킷, 전투, 콘텐츠, 스킬, 맵 전이, 재개, 퇴장·저장, 시야 순서로 배열되어 있다는 식이다.

### 1.11.2 실험을 따라 한다

"직접 해 보기" 절의 실험은 읽는 것과 차원이 다른 이해를 준다. 명령과 기대 결과, 그리고 이 책이 실제로 돌려서 얻은 값이 함께 있으니 같은 결과가 나오는지 비교한다. 결과가 다르면 환경이 다르거나 책이 틀린 것이다. 둘 다 배울 거리다. 실험 중에는 저장소 파일을 고치는 것도 있는데, 끝나면 `git status`로 되돌렸는지 확인하는 습관을 들이자.

### 1.11.3 "단순화한 것과 못 한 것" 절을 읽는 법

장 끝에서 이 절을 읽을 때는 세 가지를 구분하면 편하다.

1. **의도한 단순화.** 학습용으로 줄였고 이유가 코드나 문서에 적혀 있다. 상용이라면 무엇이 더 필요한지 적혀 있다.
2. **못 한 것.** 아직 구현하지 못한 것. 저장소 문서가 밝힌 것도 있고 이 책이 찾은 것도 있다.
3. **문서와 코드의 불일치.** 문서가 코드와 달라진 곳. 코드가 맞다고 보고 문서를 고쳐야 할 후보다.

이 세 가지는 서로 다르게 읽어야 한다. 1번은 배울 거리이고, 2번은 숙제이며, 3번은 신뢰의 문제다.

### 1.11.4 용어는 부록 A와 용어집으로

용어는 장마다 처음 나올 때 풀어 쓰고, 한 용어는 책 전체에서 한 가지 표기만 쓴다(lease, epoch, admission 같은 말은 [부록 A](../appendix/a-glossary.md)의 표기를 따른다. 저장소의 `docs/glossary.md`와 다르게 정정한 정의는 부록 A 앞머리 표에 모았다). 낯선 말이 나오면 부록 A의 용어집을 본다. 부록은 이 장을 쓰는 시점에 집필 중이어서 아직 링크할 파일이 없다. 그때까지는 저장소의 [용어집](../appendix/a-glossary.md)이 같은 일을 한다.

### 1.11.5 막혔을 때 보는 순서

이해가 안 될 때 이 순서로 시도하면 대개 길이 열린다. 먼저 장의 "큰 그림" 그림으로 돌아가 지금 읽는 부분이 어디인지 확인한다. 그다음 용어집에서 낯선 말을 찾는다. 그래도 안 되면 앞 장의 "정리"를 다시 읽는다. 그것도 안 되면 [2장](ch02-server-basics.md)으로 돌아가 서버 권위·틱·멱등 같은 바탕 개념을 다시 읽는다. 대부분의 막힘은 코드가 아니라 바탕 개념의 빈칸에서 온다.

---

## 1.12 단순화한 것, 못 한 것, 감사와 한계

이 장은 새 코드를 읽지 않았으므로 단순화한 코드는 없다. 대신 이 장의 한계를 정직하게 적는다.

**이 장에서 확인하지 못한 것.**

- 서버 전체 기동, TestClient 접속, `Run-Checks.ps1`·종단 검사는 실행하지 않았다. 1.10절은 전부 [문서 근거]이고, 열다섯 개 프로세스가 실제로 뜨는지는 이 장이 확인하지 않았다.
- Linux에서 빌드·테스트가 되는지는 확인하지 못했다. 문서가 "된다"고 적은 것을 옮겼다.
- WSL의 Redis 설치 명령은 README와 `docs/usage.md`를 옮긴 것이다. 이 장에서 실행하지 않았다.
- 1.9절의 단위 테스트 통과(192건)는 이 장을 쓴 한 대의 컴퓨터, 한 번의 결과다. 시간(8.5초, 19초)은 컴퓨터마다 다르다.

**문서와 코드가 어긋난 곳.**

- `tools/local/Run-Checks.ps1`의 주석은 단위 테스트에 외부 의존이 없다고 하지만, 실제로는 실행 파일 위치에서 저장소 구조(`data/maps`, `data/master`, `MMORPG.slnx`, `TestClient/Assets`, `LoginServer/appsettings.json`)를 찾아 읽는 테스트가 있다(1.9.4절 [직접 실행]).
- `AGENTS.md`의 서버 기술 스택에는 MySQL 8만 있고 SQLite와 PostgreSQL이 없다. README와 `docs/usage.md`는 SQLite가 개발 기본이고 PostgreSQL도 지원한다고 적는다(1.8.3절).

**이 책에 [도출] 표시가 남는 이유.** 코드를 읽어 계산한 값을 직접 돌려 확인하는 것이 가장 좋지만, 모든 숫자를 돌릴 수는 없었다. 서버를 띄워야 하는 실험은 다른 작업과 겹칠 수 있고, 부하 시험은 이 책이 의도적으로 다루지 않는다. 그래서 돌려 본 값은 [직접 실행], 읽어서 추론한 값은 [도출], 문서에서 옮긴 값은 [문서 근거]로 구분해 표시했다. 표시는 책의 정직함을 위한 장치이니 [도출]이 남아 있다고 걱정하지 않아도 된다. 독자가 직접 돌려 확인해서 [직접 실행]으로 바꿔 주면 더 좋다.

**부록과 링크에 대하여.** 원고를 쓰는 시점에 3장과 부록은 집필 중이었다. 이 장의 3장 링크는 책의 장 파일 이름표에 정해진 경로를 따른 것이다. 통합 검수 단계에서 링크가 모두 열리는지 한꺼번에 검사한다.

**감사.** 이 책은 저장소의 `docs/` 문서와 `AGENTS.md`, README에 큰 빚을 졌다. 이 장의 목표 설명, 환경 준비, 빠른 시작은 대부분 그 문서들의 내용을 입문자의 눈높이로 다시 쓴 것이다.

---

## 1.13 직접 해 보기

> 실행 환경: Windows 11, .NET SDK 10.0.400, 저장소 루트의 Windows PowerShell 5.1. 아래 [직접 실행]은 1.9절의 값과 같은 출처다. 명령은 저장소 루트에서 실행한다.

### 실습 1. 환경 확인

```powershell
dotnet --version
$PSVersionTable.PSVersion
git rev-parse --short HEAD
```

**기대 결과**: 첫 줄이 `10.0.400` 이상. 둘째 줄이 `5.1`로 시작. 셋째 줄이 책의 인용 기준인 `b0c0135`와 같거나(다르면 줄 번호가 어긋날 수 있다).

[직접 실행] 이 장의 환경에서는 `10.0.400`, `5.1.26100.9711`, `b0c0135`였다.

### 실습 2. 빌드와 단위 테스트

```powershell
dotnet build MMORPG.slnx
dotnet test tests/UnitTests/UnitTests.csproj
```

**기대 결과**: 빌드는 경고 0개·오류 0개. 테스트는 `통과! - 실패: 0, 통과: 192`. 저장소 안의 기본 빌드 폴더를 쓰므로 맵 자료 문제는 생기지 않는다.

[직접 실행] 1.9절에 있다. 저장소 밖에 산출물을 둔 환경에서는 처음에 35건이 실패했다.

### 실습 3. 일부러 맵 자료를 못 찾게 해 보기

환경 변수를 존재하지 않는 폴더로 지정하고 테스트를 하나만 돌린다. `--filter`는 `dotnet test`의 표준 옵션으로 테스트 이름의 일부로 골라 실행한다.

```powershell
$env:MMORPG_MAP_DIR = "C:\nonexistent"
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~FieldRuntimeLeaveTests"
Remove-Item Env:MMORPG_MAP_DIR
```

**기대 결과**: `MMORPG_MAP_DIR` 가 가리키는 디렉터리가 없다는 예외로 실패. 1.9.4절의 코드(`MapCatalog.cs:112`)가 **조용히 다른 곳을 찾지 않고** 예외를 낸다는 것을 눈으로 본다.

[직접 실행] 이 장의 결과는 두 건 모두 `System.InvalidOperationException : MMORPG_MAP_DIR 가 가리키는 디렉터리가 없다: C:\nonexistent`로 실패(`실패: 2, 통과: 0`)였다. 같은 필터를 환경 변수 없이 돌리면 `통과: 2`였다. 마지막 줄의 `Remove-Item`을 잊지 말자. 환경 변수가 그 세션에 남는다.

### 실습 4. 서버 전체 기동 따라 하기 (선택, [문서 근거])

1.10절의 흐름을 따라 해 본다. Redis를 띄우고, 빌드하고, `Initialize-Development.ps1`을 실행하고, `Start-Servers.ps1 -SkipChecks`로 서버를 띄운 뒤 같은 세션에서 `TestClient.exe`를 실행한다. 끝나면 `Stop-Servers.ps1`로 정리한다.

**기대 결과**: README가 말하는 대로 로그인 화면이 뜨고 계정을 만들어 캐릭터로 입장된다. [문서 근거]이며 이 책은 실행해 보지 않았다.

### 도전 과제

1. 1.6절의 일곱 단계 각각에 대해, 그 단계에서 서버 프로세스가 갑자기 죽는다면 사용자에게 무엇이 보일지 예상해 적어 보자. 2장을 읽은 뒤와 36장을 읽은 뒤에 답을 비교해 보자. (결과는 이 책이 확인하지 않았다.)
2. `docs/learning-path.md`의 읽는 순서 표와 이 책의 목차를 비교해 보자. 어떤 순서가 다르고 왜 다르게 배열했을지 생각해 보자. (결과는 이 책이 확인하지 않았다.)
3. 저장소 루트의 폴더 중 이 장의 폴더 지도에 없는 것을 찾아 역할을 짐작해 보자. (예: `artifacts/`, `logs/`, `.local-data/`가 무엇인지 어떤 문서에서 알 수 있을까.) (결과는 이 책이 확인하지 않았다.)

---

## 1.14 정리와 다음 장 연결

이 장에서 가져갈 것을 한 줄씩 정리한다.

- **이 책의 목표**: 요청 하나가 어느 서버·스레드·저장소를 거치는지 스스로 따라가게 한다.
- **저장소의 목표**: 학습과 상용 품질을 함께. 장애 대응·운영 수단·검증을 기능과 같이 갖추고, 못 한 것은 이유와 함께 적는다. YAGNI와 KISS를 지킨다.
- **정직한 경계**: 상용 품질을 목표로 했지 상용이라고 주장하지 않는다. 이 책도 저장소의 약점을 숨기지 않는다. 한눈에 모은 곳은 36장이다.
- **폴더 지도**: 서버 6종(Login, Gateway, Field, NPC, DBWorker, CharacterInfo), 공용 라이브러리 `Shared*` 5종, `TestClient`, `tests`, `tools`, `database/migrations`, `data`, `docs`. TestClient만 솔루션 밖이다.
- **플레이 여정**: 로그인 → 월드·캐릭터 → Field 입장 → 이동 → 전투 → 저장·퇴장 → 종료. 정상 경로 한 줄이며 실제로는 실패 갈래가 훨씬 많다.
- **읽는 길**: 처음부터 / 입장까지만(1~5, 7~10장) / 동시성·운영 집중(1~3, 9·10, 13, 24~29, 32·33, 35·36장).
- **환경**: 빌드와 단위 테스트는 .NET SDK 10.0.400 이상만. 전체 서버와 TestClient는 Windows 11, PowerShell 5.1, Redis(WSL)가 더 필요하다. DB는 SQLite로 충분하다.
- **직접 실행**: `dotnet build MMORPG.slnx`는 경고 0·오류 0, 단위 테스트는 192건 통과. 저장소 밖에 산출물을 두면 35건이 실패하는 이유는 테스트가 저장소 파일 배치에 의존하기 때문이다.

**확인하지 못한 것.** 서버 전체 기동과 TestClient 접속, Linux 빌드, 다른 컴퓨터에서의 소요 시간은 확인하지 않았다.

### 다음 장

이제 지도를 손에 들었다. 코드를 읽기 전에 한 가지 바탕이 더 필요하다. [2장 온라인 게임 서버 기초](ch02-server-basics.md)에서 서버가 왜 클라이언트를 믿지 않는지, 왜 시간을 50ms 토막으로 나누는지, 왜 "두 요청이 동시에 온다"는 말이 무서운지, 왜 서버는 반드시 죽는다고 가정하고 만드는지를 숫자와 함께 다진다. 그다음 [3장 서버 전체 구조](ch03-architecture.md)에서 이 장의 서버 여섯 종을 상자 하나하나로 풀어 읽는다.

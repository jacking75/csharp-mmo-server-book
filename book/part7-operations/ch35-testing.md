# 35장 테스트와 검증

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 7부(운영하는 서버)에서 **"고쳤다는 것을 어떻게 아는가"**를 다룬다. 29장이 "어떤 버그를 어느 검증 계층이 잡는가"의 **지도**를 그렸다면, 이 장은 그 지도의 **도구 상자**를 연다. 저장소의 `tests/`에는 다섯 종류의 검증 수단이 있다. 각각이 무엇을 입력으로 받는지, 어떻게 돌리는지, 얼마나 걸리는지, 무엇을 띄워야 하는지, 실제 테스트 코드는 어떻게 생겼는지, 어떤 테스트가 값어치가 있고 어떤 것은 없는지를 코드와 직접 실행으로 확인한다. 마지막에는 책 전체(7~32장)에 흩어져 있던 "이 부분은 테스트가 없다"를 한 표로 모은다. 33장(배포·정상 종료·백업)과 34장(보안)은 [33장](ch33-deploy-shutdown-backup.md), [34장](ch34-security-cheat.md)이 맡는다.

**먼저 알고 오면 좋은 것**: 29장의 검증 계층 지도와 `FakeTimeProvider`(29.6.1, 29.7), 28장의 멱등 영수증과 DB 계약 검사, 30장의 DB 방언과 마이그레이션. 이 장은 앞 장의 사실만 인용하고, 이 장에서 새로 실행한 것은 "직접 실행"이라고 따로 밝힌다.

**이 장을 읽고 나면** 다음을 스스로 할 수 있다.

1. 다섯 검증 계층(단위·구현 검사·DB 계약 검사·종단 검사·부하와 벤치)의 **실행 명령, 필요한 환경, 걸리는 시간**을 말하고, 새 검증을 어느 계층에 둘지 정한다.
2. 이 저장소의 테스트 철학("이걸 지우면 어떤 실제 버그를 놓칠까?")으로 테스트 한 건을 읽고, 좋은 테스트와 값이 낮은 테스트를 가려낸다.
3. 가짜 시계·가짜 DBWorker·고정 시드로 시간과 순서를 고정하는 법, 그리고 그래도 남는 비결정성(타이밍·고정 포트)을 다루는 법을 설명한다.
4. 테스트가 통과하는 것과 **방어가 살아 있는 것**이 다르다는 것을 변이 실험(일부러 코드를 깨뜨려 보기)으로 직접 확인한다.
5. 부하 시험 도구의 출력을 읽는 법과, 한 번의 측정값을 어디까지 믿을지 안다.
6. 책 전체의 테스트 공백을 영역·우선순위로 보고, 어떤 공백을 먼저 메울지 고른다.

---

## 35.1 이 장에서 풀 문제

"테스트가 통과한다"는 말은 생각보다 약하다. 29장의 마지막 실습이 보여 준 것처럼, 이 저장소의 단위 테스트(29장 시점 192건, 지금은 193건)와 DB 계약 검사와 구현 검사는 **열려 있는 약점 19건이 있는 채로 모두 통과했다.** 그래서 이 장의 질문은 "테스트를 어떻게 많이 만드는가"가 아니다.

- **이 검증은 무엇을 입력으로 받는가?** 단위 테스트의 입력은 "손으로 고정한 순서"이고 종단 검사의 입력은 "실제 프로세스 15개"다. 입력이 다르면 잡는 버그가 다르다.
- **지금 이 변경을 확인하려면 무엇을 띄우고 얼마나 기다려야 하는가?** 0.7초짜리 확인과 3분짜리 확인을 구분하지 못하면 아무도 자주 돌리지 않는다.
- **이 테스트를 지우면 어떤 실제 버그를 놓치는가?** 답이 없는 테스트는 유지 비용만 낸다.
- **시간·순서·포트에 기대는 검사가 가끔 실패하면 어떻게 하는가?** 결정적으로 만들 수 있는 것은 만들고, 못 만드는 것은 한계를 적는다.
- **세 DB 엔진에서 같은 계약이 지켜지는지는 누가 어떻게 아는가?** 한 엔진에서만 터지는 결함(30장 W1)은 그 엔진에서 돌려야 잡힌다.
- **자동으로 돌려 주는 장치(CI)가 없으면 검증은 어떻게 유지되는가?** 이 저장소는 CI를 의도적으로 두지 않았다. 그 대가를 있는 그대로 본다.
- **숫자가 나오는 검사(부하)의 숫자를 어떻게 읽는가?** 같은 머신에서 잰 숫자는 서버의 한계인지 측정 도구의 한계인지부터 가려야 한다.

> **앞 장 요약 (28~30장)**: 29장은 검증 다섯 계층이 열 가지 동시성 버그 유형 가운데 어디를 잡는지(29.7)와 만들 가치가 있는 시험 14건(29.8, T1~T14)을 정리했다. 28장은 DB 계약 검사를 세 엔진에서 돌렸더니 PostgreSQL만 퀘스트 완료 검사에서 실패했다고 확인했다(`QuestRepository`의 식별자 목록 누락). 30장은 같은 사실을 독립적으로 재현했고, 이 저장소가 CI를 두지 않기로 했기 때문에 그 실패가 눈에 띄지 않았다고 지적했다. 저장소는 그 뒤 식별자 두 개를 목록에 더해 이 실패를 고쳤고, 지금은 세 엔진이 모두 통과한다(35.3.8). 이 장은 그 계층들을 **도구와 사용법** 쪽에서 풀어 쓰며, 29.7의 표를 되풀이하지 않는다.

---

## 35.2 큰 그림

### 35.2.1 이 저장소의 테스트 철학

저장소 루트의 `AGENTS.md`는 프로젝트 목적에서 검증을 기능의 일부로 못 박는다.

```markdown
- 그래서 예제 수준의 임시방편은 허용하지 않는다. 생략한 예외 처리, 검증 없이 믿는 클라이언트 입력, 하드코딩한 설정, 정리 없이 끊는 종료가 여기에 해당한다.
- 기능 하나를 넣을 때는 장애 대응(단일 writer·멱등·트랜잭션·정상 종료), 운영 수단(배포·마이그레이션·백업/복구·운영 API·로그), 검증(단위 테스트·DB 계약 검사·종단 검사)을 함께 갖춘다.
- 못 한 것은 감추지 않고 이유와 함께 문서에 남긴다.
```
*`AGENTS.md:6-8`*

이 세 줄이 말하는 것은 둘이다. 하나, **상용 품질은 정상 경로가 아니라 실패 경로에서 갈린다**(10장의 같은 문장). 그래서 검증도 "정상으로 한 번 돌았다"가 아니라 "중간에 죽거나 겹치거나 두 번 들어와도 괜찮다"를 겨눠야 한다. 둘, 못 한 것은 감추지 않는다. 이 장의 공백 표(35.7절)가 그 약속의 이행이다.

이 저장소는 여기에 **테스트를 쓰는 규율** 하나를 더 가진다. AGENTS.md와 이 저장소의 관례를 줄이면 이렇다. 테스트를 만들거나 유지하기 전에 "이걸 지우면 어떤 실제 버그를 놓칠까?"를 먼저 묻고, 답이 분명하지 않으면 만들지 않거나 지운다. "혹시 몰라서"는 이유가 되지 않는다. 테스트 개수나 커버리지를 채우는 것은 목적이 아니다. 특히 아래 여섯 종류는 만들지 않고, 있으면 지운다.

| 만들지 않을 것 | 왜 값이 없는가 | 이 저장소에서 찾아본 예(35.3.5절) |
| --- | --- | --- |
| 구현을 그대로 베낀 테스트 | 구현이 바뀌면 같이 바꾸고, 구현이 틀리면 같이 틀린다 | 가까운 것: 목록을 한 번 더 적어 두는 `ForwardAllowlistTests` |
| 모킹이 스스로 설정한 대로 동작하는지만 보는 테스트 | 가짜가 가짜를 시험한다 | 없음. 반대로 **가짜의 충실도를 시험하는 곳도 없다**(35.3.5) |
| 타입 시스템·라이브러리가 이미 보증하는 것을 재확인하는 테스트 | 직렬화 라이브러리가 값을 돌려주는지는 라이브러리가 시험한다 | 가까운 것: `FieldEnterResponse` 왕복 |
| 다른 테스트와 중복되는 테스트 | 같은 버그를 두 번 잡는다 | 해당 없음(건수가 193건뿐이다) |
| 내부 구현(호출 횟수, 내부 상태)에 과도하게 결합된 테스트 | 리팩터링할 때마다 깨진다 | `SqlIdentifierQuoter`를 리플렉션으로 부르는 것은 경계선 |
| 사소한 입력 차이로 케이스를 지나치게 쪼갠 테스트 | 하나의 규칙을 열 번 센다 | 없음 |

"만들지 않을 것"만이 규율의 전부는 아니다. 같은 질문이 **거꾸로** 쓰이기도 한다. "이 테스트가 있었다면 어떤 실제 버그를 잡았을까?"(29.8의 T1~T14가 이 질문의 답이다). 이 질문 하나가 이 장 전체를 꿰뚫는다. 아래 코드를 읽을 때마다 같은 질문을 던진다.

이 규율은 코드에도 적혀 있다. 단위 테스트 프로젝트의 파일 첫머리와 구현 검사 실행 파일의 첫머리가 **각자의 자리를 정의**한다.

```xml
  <!--
    외부 의존(DB·Redis·HTTP)이 없는 순수 로직만 담는 단위 테스트다.
    서버를 띄우거나 Redis를 켜지 않아도 dotnet test 한 번으로 전부 돈다.
  -->
```
*`tests/UnitTests/UnitTests.csproj:2-5`*

```csharp
// 여기는 외부 의존(DB·Redis·HTTP·자식 프로세스)이 필요한 통합 검증을 둔다.
// 외부 의존 없이 도는 순수 로직은 tests/UnitTests에 있으므로 새 순수 로직 검증은 그쪽에 추가한다.
```
*`tests/ImplementationChecks/Program.cs:1-2`*

경계가 분명하다. **외부 의존(DB·Redis·HTTP·자식 프로세스)이 없으면 단위 테스트, 있으면 구현 검사**다. 새로 순수 로직을 검증하고 싶으면 단위 테스트 쪽에 추가한다. 이 경계가 곧 "빠르고 매번 돌릴 수 있는 것"과 "느리고 환경이 필요한 것"의 경계다.

### 35.2.2 다섯 계층 한눈에

![검증 다섯 계층: 단위 테스트에서 부하까지, 걸리는 시간·환경·잡는 것·못 잡는 것](../images/ch35-layers.svg)

위 그림의 시간은 이 장에서 직접 잰 값이다(35.9절). 같은 도구의 **실행 명령과 입력**을 표로 풀어 쓴다. 29.7의 표가 "무엇을 잡는가" 중심이라면 이 표는 "무엇을 어떻게 돌리는가" 중심이다.

| 계층 | 프로젝트 | 실행 명령 | 입력과 옵션 | 출력과 합격 기준 |
| --- | --- | --- | --- | --- |
| 단위 | `tests/UnitTests` (xunit 2.9.3, `[Fact]`·`[Theory]`) | `dotnet test tests/UnitTests/UnitTests.csproj` | 없음 | 종료 코드 0, 실패 0건 |
| 구현 검사 | `tests/ImplementationChecks` (콘솔 실행 파일) | `dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll` | `MMORPG_REDIS`(Redis 주소) | 마지막 줄까지 출력되고 종료 코드 0. **첫 실패에서 예외로 멈춘다** |
| DB 계약 검사 | 같은 실행 파일의 `DatabaseContractVerification` | `… ImplementationChecks.dll --provider Sqlite\|MySql\|PostgreSql [--database-only]` | MySQL·PostgreSQL은 `MMORPG_DB03_<엔진>_<논리DB>` 환경변수 5개 | `DB03 … contract checks passed for <엔진>.` |
| 종단 검사 | `tests/EndToEndChecks` (콘솔) | `tools/local/Invoke-EndToEndChecks.ps1` 또는 `Start-Servers.ps1` 뒤 `EndToEndChecks.dll --gateway-thumbprint … --login-thumbprint …` | 인증서 지문, 내부 키(`MMORPG_INTERNAL_KEY`), `MMORPG_REDIS` | 마지막 줄 `Local HTTP, world isolation, … checks passed.`와 종료 코드 0 |
| 부하 | `tests/LoadClient` (콘솔) | `tools/local/Invoke-LoadTest.ps1` 또는 `LoadClient.dll --bots N --duration S --ramp S …` | 봇 수·램프·채널 수·흩어짐 | **합격 기준이 없다.** 숫자만 낸다 |
| 벤치 | `tests/Benchmarks` (BenchmarkDotNet) | `dotnet run -c Release --project tests/Benchmarks -- --filter *Quoter*` | Release 빌드 | 평균 시간과 할당량 표. 합격 기준 없음 |

세 가지를 짚는다.

1. **부하와 벤치에는 "통과/실패"가 없다.** 사람이 숫자를 읽고 판단한다. 그래서 이 계층은 회귀 방지보다 **발견**(어디가 병목인가)에 쓰인다. 29.7이 "부하만이 잡는 유형이 있다"고 한 이유다.
2. **구현 검사와 DB 계약 검사는 한 실행 파일**이다. 맨 앞 줄에서 DB 계약 검사를 기본 SQLite로 먼저 돌리고, 끝나면 나머지 구현 검사로 넘어간다(35.3.7절).
3. **종단 검사는 서버를 스스로 띄우지 않는다.** 서버를 띄우고 내리는 것은 스크립트(`Start-Servers.ps1`·`Stop-Servers.ps1`)다. 검사 본체는 "이미 떠 있는 서버에 클라이언트처럼 붙는" 프로그램일 뿐이다.

### 35.2.3 무엇을 띄워야 돌아가는가

![도구별 실행 환경 요구 표: Redis, 관계형 DB 서버, 서버 프로세스, 고정 포트, 시간](../images/ch35-environment.svg)

환경 의존을 한 줄로 줄이면 이렇다. **단위 테스트는 아무것도 필요 없고, 위로 갈수록 Redis → DB 엔진 → 서버 15개로 늘어난다.** 그리고 이 표에서 마지막으로 눈여겨볼 열은 **고정 포트**다. 종단·부하 검사는 `25211`~`25250`, `26215`~ 대의 포트를 스크립트가 박아 두었으므로 같은 머신에서 두 번 동시에 돌릴 수 없다. 이 장도 그것을 직접 겪을 뻔했다(35.9절 실습 6의 사전 점검).

### 35.2.4 새 검증을 어디에 둘까

```mermaid
flowchart TD
  A["새 규칙을 검증하고 싶다"] --> B{"외부 의존<br/>(DB·Redis·HTTP·프로세스)이<br/>필요한가?"}
  B -->|아니오| U["단위 테스트<br/>가짜 시계·고정 시드로 순서를 고정"]
  B -->|예| C{"DB 한 문장의 판정이<br/>핵심인가?"}
  C -->|예| D["DB 계약 검사<br/>세 엔진에서 같은 계약"]
  C -->|아니오| E{"여러 프로세스가<br/>함께 있어야 하는가?"}
  E -->|아니오| F["구현 검사<br/>실제 Redis·HTTP로 부품 조립"]
  E -->|예| G["종단 검사<br/>프로세스 15개"]
  G --> H{"숫자가 목적인가?<br/>(크기·병목)"}
  H -->|예| I["부하·벤치"]
```

이 흐름도의 첫 질문이 가장 중요하다. **외부 의존이 없다면 반드시 단위 테스트로 내린다.** 29.8이 "결정적으로 만들 수 있는 것(T2, T4, T6)은 단위나 구현 검사로 내리는 것이 낫다"고 한 이유가 이것이다. 위로 갈수록 느리고 불안정하기 때문이다.

### 35.2.5 새로 나오는 말

| 말 | 뜻 | 이 장에서 어디 |
| --- | --- | --- |
| **픽스처(fixture)** | 테스트마다 같은 준비를 되풀이하지 않도록 한곳에 모은 조립 코드 | `FieldFixtures`, `FieldRuntimeFixture`(35.3.2) |
| **가짜(fake)** | 실제 부품 대신 쓰는, 동작을 메모리로 흉내 낸 대용품. 호출 횟수를 검증하는 모킹과 다르다 | `FakeDbWorkerHandler`, `FakeTimeProvider` |
| **계약 검사** | 같은 요구를 여러 구현(DB 엔진 셋)에 똑같이 던져 모두 지키는지 보는 검사 | 35.3.8 |
| **종단 검사** | 실제 프로세스를 띄우고 클라이언트처럼 처음부터 끝까지 한 시나리오를 밟는 검사 | 35.3.9 |
| **변이(mutation) 실험** | 코드를 일부러 한 곳 틀리게 고쳐서 테스트가 빨개지는지 보는 실험. 안 빨개지면 그 줄을 지키는 테스트가 없다 | 35.9절 실습 2, 3 |
| **회귀(regression)** | 고쳤던 버그가 되돌아오는 것. 회귀 시험은 고칠 때 같이 넣는 시험이다 | 35.7절 |
| **플레이크(flaky)** | 코드가 그대로인데 가끔 실패하는 테스트 | 35.4절 |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다.

---

## 35.3 코드 따라가기

### 35.3.1 단위 테스트 프로젝트 둘러보기

`tests/UnitTests`는 파일 45개에 `[Fact]`·`[Theory]` 선언 165개, 실제 실행되는 케이스는 193건이다(`[Theory]`의 `InlineData` 때문에 선언보다 건수가 많다. 직접 확인: `dotnet test … --list-tests`. 이 장의 측정 시점에는 164개와 192건이었고, 저장소가 이동 한도 시험 한 건을 더해 지금의 숫자가 되었다). 테스트가 든 파일은 42개이고, 나머지 셋(`FieldFixtures.cs`, `FieldRuntimeFixture.cs`, `FakeDbWorkerHandler.cs`)은 **공용 도구**다. 테스트 파일을 영역별로 묶으면 이렇다(건수는 파일 안의 `[Fact]`·`[Theory]` 선언 수다).

| 영역 | 파일(선언 수) |
| --- | --- |
| Field 세계의 규칙 | `PlayerInputTests`(4) `PlayerDeathTests`(7) `PlayerSkillTests`(7) `ProgressionTests`(8) `CombatStatTests`(9) `FieldWorldTickTests`(4) `FieldWorldSaveScheduleTests`(3) `FieldNpcTests`(8) `AoiTests`(6) `AnomalyWatchTests`(3) `MapCatalogTests`(4) `SkillCatalogTests`(5) `PartyRewardTests`(1) |
| Field 런타임(저장·퇴장·입장) | `FieldRuntimeLeaveTests`(2) `FieldRuntimeUrgentSaveTests`(1) `FieldRuntimeResilienceTests`(1) `FieldAdmissionTests`(1) `DbOperationProcessorTests`(2) `FieldRouteTableTests`(5) |
| Gateway·Login | `SessionRateLimiterTests`(3) `GatewayLifecycleTests`(2) `ForwardAllowlistTests`(1) `ClientAccessTests`(5) `EnterFieldQueueControllerTests`(1) `LoginInputValidationTests`(4) `LoginLockoutTests`(1) `CheckAuthenticatedUserTests`(2) `PasswordHashTests`(4) |
| 프로토콜·보안 | `PacketHeaderTests`(4) `ProtocolCompatibilityTests`(7) `NpcVisualProtocolTests`(2) `ClientLinkSecurityTests`(6) `InternalKeyRingTests`(5) `InternalSecurityTests`(2) `PinnedHttpClientTests`(3) |
| DB·운영 | `SqlIdentifierQuoterTests`(3) `RelationalDatabaseOptionsTests`(6) `OpsRestoreTests`(1) `ScalingAdvisorTests`(7) |
| 콘텐츠 자료 | `ContentExpansionTests`(4) `EquipmentAbundanceTests`(6) `AssetIntegrationTests`(5) |

이 표에서 먼저 읽을 것은 **무엇이 없는가**다. 거래(`TradeSession`), 채팅, 파티(`PartyStore`), 퀘스트의 Field 쪽 처리, `SharedObservability`(게임 로그·헬스·drain), 클라이언트 예측·보정, 세션 수명(`_detached`·인계)을 이름으로 가리키는 파일이 없다. 이 장이 `tests/`에서 `SharedObservability`·`GameLogClient`·`ServiceDrain`·`GameLogWriter`를 검색했을 때 일치하는 파일이 **0개**였다(직접 확인). 공백의 전체 목록은 35.7절에 모은다.

테스트 프로젝트 파일의 주석이 말한 약속("외부 의존이 없다")을 실제로 지키는지는 프로젝트 참조로 알 수 있다. `UnitTests.csproj`는 `FieldServer`·`GatewayServer`·`LoginServer`·`DBWorkerServer` 같은 **서버 프로젝트를 직접 참조**한다. 즉 단위 테스트는 서버를 띄우지 않고 서버의 클래스를 **그냥 `new` 한다.** 30장이 말한 "접근 경계를 프로젝트 참조로 강제한다"는 서버 사이에서의 이야기이고, 테스트 프로젝트는 그 경계 밖에 서서 전부를 본다.

### 35.3.2 공용 도구: 픽스처와 가짜

Field 쪽 테스트의 뼈대는 세 파일이다. 첫째 `FieldFixtures`는 **재료**를 만든다. 전사 1~3레벨만 담은 능력치 표, 슬라임 하나만 있는 NPC 표, 입장 정보, 플레이어 상태다.

```csharp
    /// <summary>전사 1~3레벨만 담은 최소 능력치 표. 값은 database/fixtures/combat.json과 같은 규칙을 따른다.</summary>
    public static StatCatalog Stats()
    {
        var catalog = new StatCatalog();
        catalog.Load(
            [
                Stat(level: 1, maxHp: 100, attack: 10, defence: 5),
                Stat(level: 2, maxHp: 120, attack: 13, defence: 7),
                Stat(level: 3, maxHp: 140, attack: 16, defence: 9),
            ],
            [
                new LevelExpData { Level = 1, NeedExp = 100 },
                new LevelExpData { Level = 2, NeedExp = 240 },
                new LevelExpData { Level = 3, NeedExp = 0 },
            ]);
        return catalog;
    }
```
*`tests/UnitTests/FieldFixtures.cs:11-27`*

```csharp
    public static FieldJoinRequest Admission() => new()
    {
        GatewayInstanceId = "gateway",
        AdmissionId = AdmissionId,
        SessionId = "session",
        AccountId = 1,
        CharacterId = 1,
        NickName = "Tester",
        WorldId = 1,
        ChannelId = 1,
        MapId = 1,
    };

    public static RuntimeData Runtime(float x = 1312f, float y = 896f, int level = 3)
        => new() { MapId = 1, PositionX = x, PositionY = y, Level = level, LearnedSkillIds = [1, 2, 3, 4, 5] };

    public static PlayerState Player(TimeProvider time, float x = 1312f, float y = 896f, int level = 3)
        => new(Admission(), Runtime(x, y, level), Stats(), time);
```
*`tests/UnitTests/FieldFixtures.cs:50-67`*

플레이어를 만드는 마지막 줄(`Player`)을 보자. `FieldFixtures.Player(time)`은 시계를 **인자로 받는다.** 시험이 시계를 쥐고 있다는 뜻이다(35.3.6절). 이 파일에 이 장이 찾은 낡은 주석이 하나 있다. 앞의 `Stats()` 블록 첫 줄 주석이 "값은 `database/fixtures/combat.json`과 같은 규칙을 따른다"고 하는데, **그 경로는 저장소에 없다.** [사용 안내](../../docs/usage.md)가 "`database/fixtures/`도 삭제됐다"고 적은 대로다. 주석만 낡았고 값은 코드에 직접 들어 있어 시험은 영향이 없다.

둘째 `FieldRuntimeFixture`는 **진짜 `FieldRuntime`을 한 틱씩 움직이는 조립기**다. 진짜 부품과 가짜 부품이 섞이는 지점이 여기다.

```csharp
internal sealed class FieldRuntimeFixture : IAsyncDisposable
{
    public FakeTimeProvider Time { get; } = new();
    public FakeDbWorkerHandler Handler { get; }
    public FieldRuntime Runtime { get; }
    public DbOperationProcessor Processor { get; }
    public FieldWorld World { get; }
    public FieldJoinRequest Admission { get; } = FieldFixtures.Admission();

    public FieldRuntimeFixture()
    {
        var options = new FieldOptions
        {
            WorldId = 1, ChannelId = 1, MapId = 1, ServedMapIds = [1], SpawnX = 1312, SpawnY = 896,
            MaxCharacters = 32, LeaseSeconds = 20, CleanupIntervalSeconds = 1, SaveIntervalSeconds = 5,
            DbWorkerUrl = "http://worker.test/", DbWorkerInternalKey = "test-key",
        };
        World = new FieldWorld(FieldFixtures.Stats(), FieldFixtures.NpcTypes(), Time, options);
        var registry = new AdmissionRegistry(options, Time, World);
        var client = new DbWorkerClient(new HttpClient(Handler) { BaseAddress = new Uri(options.DbWorkerUrl) }, options);
        Processor = new DbOperationProcessor(client, options, NullLogger<DbOperationProcessor>.Instance);
        Runtime = new FieldRuntime(registry, World, new AoiPublisher(World, options), new SkillCatalog(), FieldFixtures.Stats(), FieldFixtures.NpcTypes(), Processor, options, Time, NullLogger<FieldRuntime>.Instance);
    }
```
*`tests/UnitTests/FieldRuntimeFixture.cs:12-34`*

조립의 요점은 셋이다.

- **시계는 `FakeTimeProvider`**(`Time`). `World`·`AdmissionRegistry`·`FieldRuntime`이 모두 같은 시계를 받는다.
- **HTTP만 가짜**다. `DbWorkerClient`는 진짜인데 그 아래 `HttpClient`의 핸들러를 `FakeDbWorkerHandler`로 갈아 끼운다. DB 계층의 직렬화·레인·재시도 코드는 진짜가 돌고 네트워크만 사라진다.
- **레인(`DbOperationProcessor`)도 진짜**다. 그래서 "저장 레인이 가득 차도 입장 레인은 즉시 처리한다" 같은 규칙이 가짜 없이 시험된다.

이어서 틱을 손으로 돌리는 도우미가 있다.

```csharp
    public async Task JoinAsync()
    {
        await Processor.StartAsync(CancellationToken.None);
        var joining = Runtime.JoinAsync(Admission, CancellationToken.None);
        await PumpAsync(joining);
        Assert.Equal(0, (await joining).Result);
    }

    public async Task PumpAsync(Task task)
    {
        for (var attempt = 0; !task.IsCompleted && attempt < 100; attempt++)
        {
            Runtime.RunTick(Time.GetTimestamp());
            await Task.Delay(1);
        }
        await task;
    }

    public ValueTask DisposeAsync() => new(Processor.StopAsync(CancellationToken.None));
```
*`tests/UnitTests/FieldRuntimeFixture.cs:36-54`*

`PumpAsync`가 핵심이다. 게임 루프는 원래 `PeriodicTimer`가 50ms마다 `RunTick`을 부른다. 시험에는 타이머가 없으므로, **기다리는 작업이 끝날 때까지 시험이 `RunTick`을 직접 부른다.** 한 번 부를 때마다 `Task.Delay(1)`로 스레드 풀에 양보해 `await` 뒤의 이어 달리기가 돌 틈을 준다. 최대 100번까지만 돌리고, 그래도 안 끝나면 마지막 `await task`가 실패를 드러낸다. 이 100번이라는 상한은 **비결정성에 대한 방어선**이다(35.3.6절). 이 흐름을 시간 순서로 그리면 다음과 같다.

```mermaid
sequenceDiagram
  participant T as 시험 본문
  participant F as FieldRuntimeFixture
  participant R as FieldRuntime(진짜)
  participant P as DbOperationProcessor(진짜)
  participant H as FakeDbWorkerHandler(가짜)
  T->>R: JoinAsync(...)
  R->>P: acquire 요청을 레인에 넣음
  loop 끝날 때까지 최대 100번
    T->>F: PumpAsync(task)
    F->>R: RunTick(가짜 시계 시각)
    R-->>R: 명령 큐 처리
    P->>H: HTTP acquire (메모리)
    H-->>P: OwnerEpoch=1 로 응답
    F->>F: Task.Delay(1) 양보
  end
  R-->>T: Result 0
```

셋째 `FakeDbWorkerHandler`는 **DBWorker의 writer lease 규칙을 메모리로 흉내 낸 가짜**다. 이 클래스의 맨 위 주석이 어디까지 흉내 내는지 적는다.

```csharp
/// <summary>
/// runtime writer lease의 핵심 규칙을 메모리로 흉내 낸다. 테스트는 HTTP·DB 없이도 저장 경합을 재현한다.
/// 진짜 <c>CharacterRepository</c>처럼 acquire마다 epoch를 올리고, 저장·반납은 소유자·epoch를, 저장은 lease 시한까지 본다.
/// (시한은 주입한 시계로 잰다. 진짜는 DB 시계로 재고 저장 성공마다 시한을 갱신한다.)
/// 캐릭터마다 상태가 따로다. 영수증은 요청 본문 해시까지 대조하는 진짜와 달리 RequestId만 본다.
/// 거래 정산은 횟수만 센다(<see cref="TradeSettleCount"/>) — 골드·아이템 이동은 흉내 내지 않는다.
/// </summary>
internal sealed class FakeDbWorkerHandler(TimeProvider? time = null, int leaseSeconds = 20) : HttpMessageHandler
{
    private sealed class CharacterState
    {
        public long Version = 1;
        public long Epoch;
        public string? Owner;
        public long LeaseExpiresAtUnixMs;
    }
```
*`tests/UnitTests/FakeDbWorkerHandler.cs:9-24`*

가짜의 **손잡이**(시험이 돌리는 스위치)가 이 아래에 있다.

| 손잡이 | 하는 일 | 쓰는 테스트 |
| --- | --- | --- |
| `HoldSaves` + `SaveStarted` + `AllowSave` | 저장 요청을 받으면 `SaveStarted`로 알리고 `AllowSave`가 열릴 때까지 응답을 붙잡는다. **"저장이 진행 중인 바로 그 순간"을 매번 만든다** | `FieldRuntimeLeaveTests`, `FieldRuntimeUrgentSaveTests`, `DbOperationProcessorTests` |
| `FailSaveNumber` | n번째 저장만 `DatabaseFailure`로 답하게 한다 | `FieldRuntimeLeaveTests` 두 번째 |
| `HoldTradeSettle` + `TradeSettleStarted` + `AllowTradeSettle` | 거래 정산을 붙잡는다. 같은 모양의 손잡이를 정산에도 달았다 | `TradeSettlementTests` |
| `SaveVersions`, `SaveDeadAtUnixMs`, `SaveCount`, `ReleaseCount`, `TradeSettleCount` | 받은 요청의 기록 | 단언에 쓴다 |
| `MaxConcurrentSaves` | 동시에 진행된 저장의 최댓값 | `DbOperationProcessorTests` 두 번째 |

저장 요청을 처리하는 가짜의 본문은 이렇다.

```csharp
                lock (_gate)
                {
                    if (_receipts.TryGetValue(save.RequestId, out var receipt)) return Response(receipt);
                    var state = StateOf(save.CharacterId);
                    if (state.Owner != save.OwnerId || save.OwnerEpoch != state.Epoch || save.ExpectedVersion != state.Version
                        || state.LeaseExpiresAtUnixMs < NowUnixMs())
                        return Response(new CharacterServiceResponse<RuntimeData> { Result = (int)CharacterServiceResult.VersionConflict });
                    state.Version++;
                    state.LeaseExpiresAtUnixMs = NowUnixMs() + leaseSeconds * 1000L;
```
*`tests/UnitTests/FakeDbWorkerHandler.cs:109-117`*

**(T4로 고친 것.)** 이 장이 처음 읽었을 때 가짜는 응답의 `OwnerEpoch`를 늘 1로 답했고 요청의 epoch와 lease 시한을 보지 않아 진짜 `CharacterRepository`보다 **관대**했다. 지금은 acquire마다 epoch를 올리고, 저장은 소유자·epoch·버전·시한을, 반납은 소유자·epoch를 진짜와 같게 본다. 그래서 이 가짜 위에서 "epoch가 달라서 거절되는" 경우와 "시한이 지나서 거절되는" 경우를 시험할 수 있다(시한은 `FakeTimeProvider`로 잰다). 남은 차이는 두 가지다. 영수증은 RequestId만 보고 본문 해시는 대조하지 않으며, 거래 정산은 호출 횟수만 세고 골드·아이템을 옮기지 않는다. 가짜와 진짜에 같은 시나리오를 던져 둘이 같은지 비교하는 계약 시험은 여전히 없다(35.3.5절).

### 35.3.3 테스트 한 건의 해부

`FieldRuntimeLeaveTests`의 첫 테스트가 위 도구를 모두 쓴다. 한 건을 뜯어 본다.

```csharp
    [Fact]
    public async Task 진행_중인_주기_저장을_기다린_뒤_최신_버전으로_저장하고_반납한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();
        fixture.Time.Advance(PlayerState.SaveOffset(fixture.Admission.CharacterId, TimeSpan.FromSeconds(5)));
        fixture.Handler.HoldSaves = true;
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
        await fixture.Handler.SaveStarted.Task;

        var leaving = fixture.Runtime.LeaveAsync(fixture.Admission.GatewayInstanceId, fixture.Admission.AdmissionId, CancellationToken.None);
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
        fixture.Handler.HoldSaves = false;
        fixture.Handler.AllowSave.SetResult(true);
        await fixture.PumpAsync(leaving);

        Assert.True(await leaving);
        Assert.Equal([1, 2], fixture.Handler.SaveVersions);
        Assert.Equal(1, fixture.Handler.ReleaseCount);
    }
```
*`tests/UnitTests/FieldRuntimeLeaveTests.cs:9-28`*

![테스트 한 건의 해부: 시험 본문, 실제 FieldRuntime, 가짜 시계와 DBWorker의 세 줄](../images/ch35-anatomy.svg)

번호 순서대로 읽는다.

1. `await fixture.JoinAsync()`: 캐릭터를 입장시켜 월드에 세운다. 이 한 줄이 위에서 본 `PumpAsync` 루프를 돈다.
2. `fixture.Time.Advance(PlayerState.SaveOffset(...))`: 가짜 시계를 **주기 저장이 도래하는 바로 그 시각**으로 민다. 캐릭터마다 저장 시점을 흩는 위상(`SaveOffset`)을 시험이 그대로 불러 쓴다. 5초를 기다리지 않는다.
3. `HoldSaves = true`, `RunTick`, `await SaveStarted`: 틱을 한 번 돌리면 주기 저장이 시작된다. 가짜가 응답을 붙잡고 `SaveStarted`로 알린다. **시험은 "저장이 진행 중"인 것을 확인하고 나서야 다음으로 간다.** 이것이 지연 주입(29.6.2)이다.
4. `LeaveAsync(...)`와 `RunTick`: 저장이 진행 중인데 퇴장 요청이 온다.
5. `HoldSaves = false`, `AllowSave.SetResult(true)`, `PumpAsync(leaving)`: 붙잡은 저장을 풀고 퇴장이 끝날 때까지 틱을 돌린다.

단언은 셋이다. 퇴장이 성공했고(`leaving`), 저장 버전 기록이 `[1, 2]`(진행 중이던 저장이 버전 1로, 퇴장의 마지막 저장이 버전 2로)이고, 반납이 정확히 한 번이다. **`[1, 2]`가 이 테스트의 핵심 증거다.** 퇴장이 진행 중인 저장을 기다리지 않고 같은 버전 1로 또 저장했다면 가짜가 `VersionConflict`를 내서 기록이 `[1, 1]`이 되거나 반납이 일어나지 않는다.

이 테스트를 지우면 **어떤 실제 버그를 놓치는가?** 29.4와 18장이 다룬 "주기 저장과 퇴장이 겹치는 경주"다. 실제로 종단 검사는 이 경로를 5번 돌리지만(35.3.9절) 확률적이고 3분이 걸린다. 이 테스트는 **0.2초 안에 매번 같은 순서로** 같은 경로를 만든다. 답이 구체적이므로 값이 있다.

### 35.3.4 좋은 테스트 읽기: 지우면 어떤 버그를 놓치나

값이 있다고 판단한 테스트 다섯 가지를 같은 질문으로 읽는다. 세 가지는 이 장에서 **일부러 코드를 깨뜨려** 실제로 빨개지는지 확인했다(35.9절 실습 2).

**① 유입 제한: 위반을 "짧은 시간 안에 계속"으로 센다** (`SessionRateLimiterTests`)

```csharp
public class SessionRateLimiterTests
{
    private static (SessionRateLimiter Limiter, FakeTimeProvider Time) Create()
    {
        var time = new FakeTimeProvider();
        var options = new GatewayOptions { ActionRatePerSecond = 1, RateLimitViolationsBeforeClose = 3, RateLimitViolationWindowSeconds = 10 };
        return (new SessionRateLimiter(Options.Create(options), time, new GatewayMetrics(), NullLogger<SessionRateLimiter>.Instance), time);
    }

    [Fact]
    public void Gateway_이동_한도는_Field_입력_한도를_넘지_않는다()
    {
        // 넘으면 Gateway를 통과한 정상 입력이 Field에서 위반으로 쌓여 이동이 영구 차단된다.
        Assert.True(new GatewayOptions().MoveInputRatePerSecond <= FieldServer.World.PlayerState.MaxInputsPerSecond);
    }

    [Fact]
    public void 창_안에서_계속_넘치면_끊는다()
    {
        var (limiter, _) = Create();
        Assert.True(limiter.Allow("s", (ushort)PacketId.AttackNpcRequest));
        for (var i = 0; i < 3; i++) Assert.False(limiter.Allow("s", (ushort)PacketId.AttackNpcRequest));

        Assert.True(limiter.ShouldClose("s"));
    }

    [Fact]
    public void 띄엄띄엄_넘친_위반은_누적되지_않는다()
    {
        var (limiter, time) = Create();
        for (var burst = 0; burst < 5; burst++)
        {
            Assert.True(limiter.Allow("s", (ushort)PacketId.AttackNpcRequest));
            Assert.False(limiter.Allow("s", (ushort)PacketId.AttackNpcRequest));
            time.Advance(TimeSpan.FromSeconds(11));
        }

        Assert.False(limiter.ShouldClose("s"));
    }
}
```
*`tests/UnitTests/SessionRateLimiterTests.cs:15-54`*

클래스의 맨 위 테스트(`Gateway_이동_한도는_Field_입력_한도를_넘지_않는다`)는 이 절의 주제와 다른 것을 지키는데, 뒤(35.8.2)에서 다룬다. 한도 값 두 개를 묶는 부등식 한 줄짜리 시험으로, 저장소가 이동 한도 불일치를 고치면서 넣었다. 나머지 두 테스트가 한 쌍으로 **경계의 양쪽**을 지킨다. 첫째는 창 안에서 계속 넘치면 끊는다. 둘째는 11초 간격으로 띄엄띄엄 넘친 위반은 쌓이지 않는다. 둘째가 없으면 "위반을 수명 내내 누적"하는 구현이 첫째를 통과한다. 클래스 주석이 말하듯 그 구현은 **오래 접속한 정상 사용자를 언젠가 끊는다.** 지우면 놓치는 버그가 분명하다. 또 시계를 `FakeTimeProvider`로 11초씩 미므로 0초 만에 돈다. 다만 한 가지를 짚는다. 이 테스트는 `RateLimitViolationsBeforeClose = 3`·`WindowSeconds = 10`이라는 **시험용 작은 값**으로 돌고, 운영 기본값은 200회·60초다(`GatewayOptions`). 논리는 같지만 기본값 자체가 적절한지는 이 테스트가 말해 주지 않는다.

**② 이동 입력 검증: 순번과 1초 창의 경계** (`PlayerInputTests`)

```csharp
    public void SetInput_순번이_커져야_받는다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        var now = time.GetTimestamp();

        Assert.True(player.SetInput(Input(5), now));
        Assert.False(player.SetInput(Input(5), now));
        Assert.False(player.SetInput(Input(4), now));
        Assert.Equal(5u, player.LastInputSequence);

        Assert.True(player.SetInput(Input(6), now));
        Assert.Equal(6u, player.LastInputSequence);
    }

    [Fact]
    public void SetInput_1초에_30번까지만_받는다()
```
*`tests/UnitTests/PlayerInputTests.cs:13-29`*

```csharp
    public void SetInput_1초가_지나면_횟수가_초기화된다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        for (uint sequence = 1; sequence <= 30; sequence++)
        {
            player.SetInput(Input(sequence), time.GetTimestamp());
        }

        time.Advance(TimeSpan.FromSeconds(1));

        Assert.True(player.SetInput(Input(31), time.GetTimestamp()));
    }
```
*`tests/UnitTests/PlayerInputTests.cs:45-57`*

서버가 클라이언트 입력을 믿지 않는다는 원칙(34장)의 가장 아래 층이다. 같은 순번(5)과 낮은 순번(4)을 거절하고, 1초 창이 정확히 1초에 열리는지(`Advance(1초)` 뒤 31번째가 받아진다) 본다. 이 테스트들은 **경계값을 정확히 겨눈다**. 아래 `SetInput`에서 `<=`를 `<`로, `>=`를 `>`로 한 글자씩 바꾸는 변이를 넣었더니 각각 **정확히 이 테스트 하나씩**이 빨개졌다(35.9절).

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

위 코드의 `MaxInputsPerSecond`(30)는 고친 뒤의 이름이다. 책이 처음 읽은 코드에서는 `> 30`이라는 숫자가 이 줄에 그대로 박혀 있었다. 변이 실험(M1·M3)은 이름이 바뀐 지금도 같은 줄에 적용된다.

**③ 퇴장: 마지막 저장이 실패해도 lease를 반납한다** (`FieldRuntimeLeaveTests` 두 번째)

```csharp
    public async Task 마지막_저장이_실패해도_lease를_반납한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();
        fixture.Handler.FailSaveNumber = 1;

        var leaving = fixture.Runtime.LeaveAsync(fixture.Admission.GatewayInstanceId, fixture.Admission.AdmissionId, CancellationToken.None);
        await fixture.PumpAsync(leaving);

        Assert.True(await leaving);
        Assert.Equal(1, fixture.Handler.ReleaseCount);
    }
}
```
*`tests/UnitTests/FieldRuntimeLeaveTests.cs:31-43`*

한 줄짜리 주장이다. 저장이 실패해도 반납은 한다. 반납을 잊으면 그 캐릭터는 lease가 만료될 때까지 다시 못 들어온다. 10장이 말한 "반쯤 끝난 상태"가 이런 것이다. 구현은 `SaveAndReleaseAsync`다.

```csharp
    private async Task<bool> SaveAndReleaseAsync(PlayerState player, Task<bool>? inFlight, Func<PlayerSave> createSave, CancellationToken token)
    {
        if (inFlight is not null) { try { await inFlight; } catch (OperationCanceledException) { } }
        var save = await OnLoopAsync(createSave, token);
        if (!await PersistAsync(player, save, token))
        {
            _metrics.LeaveSaveFailed();
            _logger.LogError("Final save failed before release. Character={CharacterId} progress since the last periodic save is lost.", player.Admission.CharacterId);
        }
        var released = await _dbWorker.ReleaseAsync(save, token);
        return released.Result == 0;
    }
```
*`FieldServer/World/FieldRuntime.cs:1394-1405`*

여기 `if (!await PersistAsync(...))` 안에 `return false;`를 한 줄 넣어 "실패하면 포기한다"는 변이를 만들었더니 이 테스트 하나만 빨개졌다(35.9절). 이 한 줄의 회귀를 **0.03초에** 잡는다.

**④ 식별자 따옴표 치환: 더 긴 이름이 먼저다** (`SqlIdentifierQuoterTests`)

```csharp
    // SqlIdentifierQuoter는 DBWorkerServer 안에서만 쓰는 internal 타입이라 리플렉션으로 부른다.
    private static readonly MethodInfo QuoteMethod = typeof(DbWorkerOptions).Assembly
        .GetType("DBWorkerServer.SqlIdentifierQuoter", throwOnError: true)!
        .GetMethod("Quote", BindingFlags.Public | BindingFlags.Static)!;

    private static string Quote(string sql, params string[] identifiers)
        => (string)QuoteMethod.Invoke(null, [sql, new SqliteDatabaseDialect(), identifiers])!;

    [Fact]
    public void Quote_식별자를_방언_따옴표로_감싼다()
        => Assert.Equal("SELECT \"SkillId\" FROM \"Skill\"", Quote("SELECT SkillId FROM Skill", "SkillId", "Skill"));

    [Fact]
    public void Quote_파라미터_이름은_감싸지_않는다()
        => Assert.Equal(
            "SELECT \"SkillId\" FROM \"Skill\" WHERE \"SkillId\"=@SkillId",
            Quote("SELECT SkillId FROM Skill WHERE SkillId=@SkillId", "SkillId", "Skill"));

    [Fact]
    public void Quote_더_긴_식별자를_먼저_바꿔_이름_일부를_건드리지_않는다()
        => Assert.Equal(
            "SELECT \"RequiredLevel\" FROM \"Skill\"",
            Quote("SELECT RequiredLevel FROM Skill", "Level", "Skill", "RequiredLevel"));
}
```
*`tests/UnitTests/SqlIdentifierQuoterTests.cs:14-37`*

30장이 설명한 방언 구조에서, SQL 안의 표·열 이름을 DB마다 다른 따옴표로 감싸는 함수다. 이 테스트는 `Level`이 `RequiredLevel`의 **일부**이므로 긴 이름을 먼저 바꿔야 한다는 경계를 지킨다. 지우면 놓치는 버그: `RequiredLevel`이 `Required"Level"`로 깨져 **그 엔진에서만** SQL이 실패한다. 그런데 이 테스트의 한계가 바로 30장의 W1이다. `Quote` 자체는 시험하지만 **각 저장소가 넘기는 목록이 완전한가**는 시험하지 않는다. `QuestRepository`의 목록에서 `LevelExp`가 빠진 결함은 이 테스트가 통과하는 채로 PostgreSQL에서 터졌다. 좋은 테스트이되 **보증 범위가 좁다.** 또 `internal` 타입을 리플렉션으로 부른다(앞 절 표의 "내부 구현 결합" 경계선).

**⑤ 전달 허용 목록: 조용한 실패를 큰 소리로** (`ForwardAllowlistTests`)

```csharp
public sealed class ForwardAllowlistTests
{
    [Fact]
    public void FieldToClientPacketBandMatchesForwardAllowlist()
    {
        ushort[] expected =
        [
            (ushort)PacketId.EntityEnter, (ushort)PacketId.EntityDelta, (ushort)PacketId.EntityLeave,
            (ushort)PacketId.MapChanged, (ushort)PacketId.EquipmentInventoryResponse, (ushort)PacketId.ChangeEquipmentResponse,
            (ushort)PacketId.AppearanceChanged, (ushort)PacketId.SkillListResponse, (ushort)PacketId.SkillUsed,
            (ushort)PacketId.PlayerDied, (ushort)PacketId.PlayerRevived, (ushort)PacketId.CharacterProgress,
            (ushort)PacketId.NpcKilled, (ushort)PacketId.DiscardItemResponse, (ushort)PacketId.ShopCommandResponse,
            (ushort)PacketId.MailListResponse, (ushort)PacketId.MailClaimResponse, (ushort)PacketId.QuestListResponse,
            (ushort)PacketId.QuestCommandResponse, (ushort)PacketId.TradeStateNotice,
        ];

        Assert.Equal(expected.Order(), FieldGameConnectionManager.ForwardablePacketIds.Order());
    }
}
```
*`tests/UnitTests/ForwardAllowlistTests.cs:7-25`*

`lessons-learned.md`의 1절 맨 위 항목이 이것이다. 새 패킷 여섯 개를 허용 목록에 넣지 않아 상점·우편 응답이 **말없이 버려졌다.** 이 테스트는 "Field에서 클라이언트로 가는 패킷 대역"과 허용 목록이 같은지를 본다. 새 패킷을 대역에 추가하고 목록을 잊으면 빨개진다. 지우면 놓치는 버그가 분명하다. 그런데 **정직하게 두 가지를 적는다.** 하나, 테스트 안의 `expected`가 구현의 목록을 **한 번 더 손으로 적은 것**이다. 구현을 베낀 테스트와 닮았다. 새 패킷을 추가할 때 두 곳을 고쳐야 한다는 불편이 곧 이 테스트의 효과다(잊으면 빨개진다)이므로 이 경우는 베낌이 장점이다. 둘, 18장이 이미 짚었듯 `ChannelChangeResponse`(Busy 등)가 이 목록에 **없어서 버려지는데**, 이 테스트가 그 빠진 상태를 **정답으로 고정**한다. 테스트가 결함을 승인한 것이다. 변경 감지 테스트(change detector)는 "의도한 변경인가"를 사람이 판단하게 할 뿐 "옳은가"를 판정하지 않는다.

### 35.3.5 값이 낮은 테스트와 가짜의 한계

위 규율로 이 저장소의 테스트를 거꾸로 읽으면 아래가 걸린다. **지우자는 것이 아니라** "지우면 무엇을 놓치나"에 답이 약하다는 관찰이다.

**(a) `AdmissionProcessorCanBeDisposedByStopAndContainer`**

```csharp
    public void AdmissionProcessorCanBeDisposedByStopAndContainer()
    {
        // 빈 작업 큐의 종료만 검사한다. Redis·HTTP 호출은 발생하지 않는다.
        var options = Options.Create(new GatewayOptions
        {
            WorldId = 1, FieldInternalKey = "unit-test-only", FieldAdmissionQueueCapacity = 4,
            FieldAdmissionWorkerCount = 1, FieldAdmissionTimeoutSeconds = 1, FieldRenewIntervalSeconds = 60,
        });
        using var processor = new FieldAdmissionProcessor(null!, null!, options,
            NullLogger<FieldAdmissionProcessor>.Instance, null!, null!, TimeProvider.System, null!, null!, null!, null!);
        processor.Dispose();
        processor.Dispose();
    }
```
*`tests/UnitTests/GatewayLifecycleTests.cs:40-52`*

생성자 인자 열한 개 가운데 **여덟 개가 `null!`**이고, 하는 일은 `Dispose`를 두 번 부르는 것뿐이다. 지우면 놓치는 것은 "`Dispose`를 두 번 불러도 예외가 나지 않는다"는 하나다. 그런 회귀가 실제로 있었을 수는 있지만(테스트 이름이 "Stop과 컨테이너가 둘 다 부른다"는 사연을 암시한다) 인자를 `null!`로 뚫어 둔 만큼 **생성자에 인자가 늘 때마다 같이 고쳐야 하는 부담**이 크다. 보증의 가치 대비 유지 비용이 높은 쪽이다.

**(b) `FieldEnterResponse` 왕복** (`ProtocolCompatibilityTests`)

```csharp
    public void 입장_패킷의_끝_필드까지_현재_규약으로_왕복한다()
    {
        // MemoryPackOrder를 명시했으므로 배치가 선언 순서가 아니라 번호로 정해진다.
        // 같은 타입 왕복으로 구버전 호환성을 판단하지 않는다. 구형 DTO 검사는 NpcVisualProtocolTests에 있다.
        var sent = MemoryPackSerializer.Serialize(new FieldEnterResponse
        {
            Result = 0, CharacterId = 42, WorldId = 1, ChannelId = 1, MapId = 1,
            SpawnX = 1312f, SpawnY = 896f, MapDataVersion = 2, ResumeToken = "token",
        });

        var received = MemoryPackSerializer.Deserialize<FieldEnterResponse>(sent);

        Assert.NotNull(received);
        Assert.Equal(42, received.CharacterId);
        Assert.Equal(1312f, received.SpawnX);
        Assert.Equal("token", received.ResumeToken);
    }
```
*`tests/UnitTests/ProtocolCompatibilityTests.cs:24-40`*

이 테스트가 **스스로 한계를 적었다**. "같은 타입 왕복으로 구버전 호환성을 판단하지 않는다." 직렬화 라이브러리(MemoryPack)가 같은 타입을 직렬화해 역직렬화하면 값이 돌아오는 것은 라이브러리가 보증한다. 이 테스트가 실제로 지키는 것은 `MemoryPackOrder`를 명시한 DTO에 **새 필드를 끝에 붙였는데 배치가 깨지지 않았는가** 정도다. "타입 시스템이나 라이브러리가 이미 보증하는 것의 재확인"에 가까워 값이 낮다. 구버전 DTO와 섞는 진짜 호환성 시험은 같은 규약을 `NpcVisualProtocolTests`가 한다고 주석이 가리킨다.

**(c) 헤더 쓰기 후 읽기** (`PacketHeaderTests` 앞 두 건)

`Write` 뒤 `ReadId`가 같은 ID를 돌려주는지, `WriteId`가 덮어쓰는지를 본다. 구현이 `Write`와 `ReadId`라는 짝으로 되어 있어서 **구현의 대칭성을 그대로 되묻는** 모양이다. 헤더에 길이(`MemoryPackStartPos`)가 실렸는지까지 보는 첫째는 약간의 값이 있고, `WriteId` 덮어쓰기는 한 줄짜리다. 반면 같은 파일의 뒤 두 건(헤더보다 작은 프레임 거절, 최대 프레임 경계 거절)은 **경계를 겨눠서** 값이 있다.

**(d) 가짜의 충실도를 시험하는 곳이 없다.**

`FakeDbWorkerHandler`는 처음에는 epoch와 시한을 비교하지 않아 실제 `CharacterRepository`보다 **관대**했다(T4로 고쳤다. 35.3.2절). 그래도 가짜는 영수증 본문 해시 대조 같은 것을 여전히 줄였으므로, 가짜 위에서 통과한 단위 테스트가 "실제 DB에서도 그렇다"를 말해 주지 않는 곳이 남아 있다. 가짜와 진짜가 같은 계약을 지키는지 비교하는 검사(두 구현에 같은 시나리오를 던지는 계약 테스트)는 없다. DB 계약 검사가 **진짜 쪽**의 계약을 지키고 단위 테스트가 **가짜 쪽**을 쓰는데, 둘이 같은지는 사람이 믿을 뿐이다.

**(e) 변이가 살아남는 곳.** 이 장은 `PlayerState.SetInput` 안의 `Anomalies.RecordInput(timestamp);` 호출을 지워 봤다. **단위 테스트 192건(측정 당시)이 모두 통과했다**(35.9절 실습 2). `AnomalyWatchTests`는 `AnomalyWatch` 자체를 시험하고 `PlayerInputTests`는 입력 검증만 시험했으므로, 둘을 **이어 붙인 줄**을 지키는 테스트가 없었다. "부품은 시험했는데 배선은 안 시험한" 전형이다. **(T5로 고침.)** `PlayerInputTests.SetInput이_받은_입력은_이상_탐지로_기록된다`가 `SetInput`으로 정확히 50ms 간격 입력을 128번 넣고 `Anomalies`에 `input-cadence` 신호가 올라오는지 본다. 호출 한 줄을 지워 이 시험이 빨개지는 것을 확인했다. 29.8의 T9(두 부품의 합성)와 같은 종류의 빈칸이다.

**(f) 실제 시간에 기대는 단위 테스트.** `DbOperationProcessorTests`의 첫 테스트는 "입장이 **1초 안에** 끝난다"를 실제 `Task.Delay(TimeSpan.FromSeconds(1))`로 겨룬다.

```csharp
            var admission = processor.AcquireAsync(FieldFixtures.Admission(), "field:new", CancellationToken.None);
            var completed = await Task.WhenAny(admission, Task.Delay(TimeSpan.FromSeconds(1)));
            Assert.Same(admission, completed);
```
*`tests/UnitTests/DbOperationProcessorTests.cs:26-28`*

258건의 저장을 붙잡아 둔 채로 입장을 넣고, 그 입장이 실제 1초 안에 끝나는지 본다. 이 테스트 하나가 이 장에서 잰 192건 중 **가장 느렸다**(약 226ms). 통과 쪽 단언이라(여유가 크다) 평소에는 안정적이지만, CPU가 심하게 막힌 CI 러너에서는 1초가 모자랄 수 있다. 시계를 가짜로 바꾸기 어려운 이유는 "다른 스레드의 진짜 레인이 돈다"는 것이어서, 이 테스트는 **결정성을 일부 포기하고 실제 레인의 동작을 택했다.**

### 35.3.6 결정적 시간, 고정 시드, 픽스처 설계

단위 테스트를 **매번 같은 결과**로 만드는 장치는 셋이다.

**① 시계는 인자로 받는다.** 시각을 읽는 클래스(`PlayerState`, `SessionRateLimiter`, `AdmissionRegistry`, `AnomalyWatch` 등)가 `TimeProvider`를 생성자로 받는다. 서버는 `TimeProvider.System`을, 시험은 `FakeTimeProvider`를 넣는다. 위에서 본 `new FakeTimeProvider()` 뒤의 `time.Advance(...)`가 전부다. 29.6.1이 설명한 한계(시계를 `TimeProvider`로 읽지 않는 곳은 못 민다)가 여기도 그대로 적용된다. 이 장이 `tests/UnitTests/`에서 `FakeTimeProvider`가 나오는 파일을 세어 보니 15개였다(29.6.1의 "15개 파일"과 같다).


```csharp
    public void 사람처럼_들쭉날쭉한_입력에는_신호를_올리지_않는다()
    {
        var time = new FakeTimeProvider();
        var watch = new AnomalyWatch(time);
        var random = new Random(17);

        for (var index = 0; index < 128; index++)
        {
            watch.RecordInput(time.GetTimestamp());
            time.Advance(TimeSpan.FromMilliseconds(random.Next(50, 101)));
        }

        Assert.False(watch.TryTakeRaised(out _));
    }
```
*`tests/UnitTests/AnomalyWatchTests.cs:31-44`*

**② 난수는 시드를 고정한다.** 위 테스트가 `new Random(17)`로 "사람처럼 들쭉날쭉한 입력"을 만든다. 시드가 고정이므로 **같은 간격 열이 매번 나온다.** 시드를 바꾸면 통과·실패가 갈릴 수 있는 경계에 있다면 그 시드는 "통과하는 시드를 골라 둔 것"이라는 의심을 받는다. 이 테스트의 단언은 "신호를 올리지 않는다"인데 간격이 50~100ms로 **넓게** 흩어져 있어서 어느 시드에서도 통과할 것으로 보인다(이 장에서 다른 시드로 확인하지는 않았다). 저장소 전체에서 시드를 고정한 곳은 `AnomalyWatchTests`(17), `FieldNpcTests`의 드롭 굴림(`new Random(1)`), 부하 봇(`new Random(index * 7919 + 17)` 등, 35.3.10절)이다. 반대로 **고정하지 않은 곳**도 있다. `ClientLinkSecurityTests`는 `Random.Shared.NextBytes`로 프레임 내용을 채우는데, 단언이 내용과 무관하게 암호화 왕복만 보므로 비결정성이 결과를 흔들지 않는다. 구현 검사는 `Random.Shared.Next(1000)`으로 월드 번호를 뽑는다(`tests/ImplementationChecks/Program.cs:245`, `:303`). 이것은 **검사끼리 같은 Redis 키를 쓰지 않게 하려는 격리용**이다.

**③ 픽스처는 작게, 값은 코드 안에.** `FieldFixtures.Stats()`는 전사 1~3레벨만 만든다. 실제 `data/` CSV를 읽지 않는다. 장점은 "자료가 바뀌어도 규칙 시험이 깨지지 않는다"이고 단점은 **자료와 규칙의 어긋남은 못 본다**는 것이다(그 일은 23장 데이터 파이프라인의 검증과 `ContentExpansionTests` 같은 자료 시험이 맡는다). 그 대가로 위에서 본 낡은 주석(존재하지 않는 `database/fixtures/combat.json`)이 생겼다. 값을 코드에 두면 **출처 주석이 낡기 쉽다.**

### 35.3.7 구현 검사: 하나의 실행 파일에 모인 통합 검증

`tests/ImplementationChecks`는 xunit이 아니라 **최상위 문장으로 쓴 콘솔 프로그램**(`Program.cs`, 약 1,200줄)이다. 순서대로 실행하다가 조건이 틀리면 `throw new InvalidOperationException(...)`으로 죽는다. 맨 위 흐름은 이렇다.

```csharp
var databasePath = Path.Combine(Path.GetTempPath(), $"shared-persistence-{Guid.NewGuid():N}.db");
var requestedProvider = GetArgument(args, "--provider", "Sqlite");

await DatabaseContractVerification.RunAsync(requestedProvider, includeRedis: !args.Contains("--database-only", StringComparer.Ordinal));
if (args.Contains("--database-only", StringComparer.Ordinal)) return;

if (!requestedProvider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine($"SharedPersistence {requestedProvider} contract checks passed.");
    return;
}

try
{
    VerifySharedProtocol();
    VerifyFieldRuntimeContracts();
    VerifyAdmissionRegistry();
    VerifyMapRoutes();
    VerifyMapScopedSnapshot();
    VerifyInjectedClock();
    VerifyServerConfigurationContracts();
    await VerifyBoundedQueuesAndTransferCancellationAsync();
    VerifyInstanceSlotLifecycle();
    VerifyServiceRegistryRedundancy();
    await VerifyPartyConcurrentJoinAsync();
    VerifyRedisValueSigning();
```
*`tests/ImplementationChecks/Program.cs:31-56`*

읽는 법이 몇 가지 있다.

- 맨 앞(`DatabaseContractVerification.RunAsync`)이 DB 계약 검사다. `--database-only`가 있으면 거기서 끝난다.
- 기본 엔진이 SQLite가 아니면(`--provider MySql` 등) "계약 검사 통과" 한 줄을 찍고 **바로 끝낸다.** 나머지 구현 검사는 SQLite 전용이다.
- 그다음 `Verify*` 함수 열두 개가 차례로 돈다. 가짜 시계로 입장 lease 경계를 보는 `VerifyInjectedClock`(29.6.1이 이미 인용했다), 입장 레지스트리, 맵 라우트, 큐 상한과 전이 취소, 서비스 레지스트리 이중화(실제 Redis) 같은 것들이다. 목록의 끝 둘은 저장소가 최근에 더한 것이다. `VerifyPartyConcurrentJoinAsync`는 실제 Redis에서 파티장 한 명에 세 명을 동시에 가입시키는 30라운드를 돌려 매번 4명이 남는지 보고(`PartyStore`의 비교 후 쓰기를 지킨다), `VerifyRedisValueSigning`은 `MessageSigner`가 서명한 메시지는 풀고 서명 없는 것·다른 키로 서명한 것·끝 글자를 바꾼 것은 거절하는지 본다. 이어서 "예전 DB" 픽스처를 만들어 마이그레이션 도구를 돌리고, DBWorker의 재생과 소유 검사, 영수증 보관 정리, 캐릭터 캐시 경주, DBWorker 시간 초과가 이어진다.
- **Redis 주소**는 `LocalRedis.Endpoint`가 정한다.

```csharp
/// 검증이 쓸 로컬 Redis 주소. 기본은 127.0.0.1:6379이고, 그 포트가 이미 다른 Redis에 잡혀 있는
/// 개발 머신에서는 MMORPG_REDIS로 바꿔 쓸 수 있다. 실행 스크립트도 같은 환경 변수를 본다.
/// </summary>
internal static class LocalRedis
{
    public static string Endpoint => Environment.GetEnvironmentVariable("MMORPG_REDIS") is { Length: > 0 } value
        ? value
        : "127.0.0.1:6379";
```
*`tests/ImplementationChecks/LocalRedis.cs:2-9`*

기본은 `127.0.0.1:6379`이고, `MMORPG_REDIS`로 바꾼다. 이 저장소를 개발하는 머신에서는 6379가 **다른 Redis에 잡혀** 있는 일이 흔해서(`lessons-learned.md`의 9절에 DB 래퍼만 주소가 고정이어서 그 머신에서 돌리지 못했던 사건이 적혀 있다) 실행 스크립트가 모두 같은 환경변수를 본다. 다만 `Run-Checks.ps1`의 주석은 아직 "Redis(127.0.0.1:6379)가 떠 있어야 한다"고 적었다(`Run-Checks.ps1:41`). 환경변수를 따르는 코드와 어긋난 주석이다.

이 구조의 **약점을 정직하게** 적는다.

1. **첫 실패에서 멈춘다.** 열 번째 검사가 실패하면 열한 번째부터는 돌지 않는다. 한 번 돌려서 실패 목록 전체를 얻을 수 없다.
2. **결과 요약이 없었다(T6으로 고침).** 이 장이 처음 읽었을 때는 몇 개를 통과했는지 세지 않았고, 종료 코드 0이면 통과였다. 그래서 "검사가 조용히 건너뛰어졌다"를 알 수 없었다. 지금은 `Step`/`StepAsync`가 통과한 단계를 세어 `SharedPersistence SQLite probe passed. Steps=16`을 찍고, 단계 수가 `ExpectedSteps`와 다르면 예외로 끝난다. DB 계약 검사는 `Require` 통과를 세어 `Assertions=N`을 찍고 0건이면 실패한다. 단계를 더하거나 뺄 때 `ExpectedSteps`를 함께 고쳐야 한다는 점이 대가다. 인라인으로 쓴 앞쪽 검사(Provider 거절·기본 CRUD·개발 DB 초기화 등)는 단계로 세지 않는다.
3. **실패 메시지의 질이 천차만별이다.** DB 계약 검사의 `Require(조건, "writer lease: stale writer save was accepted.")`는 영역 접두어를 붙인 문장이라 좋다. 앞쪽 오래된 검사들은 `"Character defaults verification failed."`처럼 짧다.
4. **xunit이 주는 것이 없다.** 병렬 실행, 필터(`--filter`), 개별 시간 측정, XML 보고서가 없다.

그렇다면 왜 xunit으로 옮기지 않았는가? 파일 첫머리의 목적에 답이 있다. 이 검사는 **외부 의존이 있는 통합 검증**이고 그래서 "한 번 돌면 환경 전체를 훑는" 스크립트에 가깝다. 다만 단위 테스트 쪽에 있는 보고·필터·병렬이 이쪽에 없는 것은 **설계 선택이 아니라 성장 경로의 결과**(처음에 작은 스크립트였다)로 보는 편이 맞다. 새로 크게 키울 때는 xunit의 `[Trait]`와 외부 의존 조건부 실행으로 옮기는 편이 낫다. 이 장은 옮기지 않는다.

### 35.3.8 DB 계약 검사: 세 엔진에 같은 질문

`DatabaseContractVerification`(약 1,100줄)은 **같은 요구를 엔진 셋에 던진다.** 진입점이 구조를 보여 준다.

```csharp
    public static async Task RunAsync(string providerName, bool includeRedis = true)
    {
        var provider = ParseProvider(providerName);
        var temporaryDirectory = Path.Combine(Path.GetTempPath(), $"db03-{provider}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            var options = CreateOptions(provider, temporaryDirectory);
            await VerifyInvalidConfigurationAsync(provider, temporaryDirectory);
            await InitializeSchemasAsync(options);
            await SeedAsync(options);
            await VerifyContractsAsync(options, includeRedis);
            Console.WriteLine($"DB03 {(includeRedis ? "all" : "all except Redis")} contract checks passed for {provider}.");
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, true);
            }
        }
    }

    private static DatabaseProvider ParseProvider(string providerName) => providerName.ToLowerInvariant() switch
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:30-54`*

순서가 곧 의미다. 설정이 잘못되면 거절되는지 → 스키마를 마이그레이션으로 만들고 → 씨앗 자료를 넣고 → 계약을 검증한다. 끝나면 임시 디렉터리를 지운다. **엔진에 따라 달라지는 것은 연결 문자열뿐이다.** SQLite는 임시 파일 다섯 개를 만들고 MySQL·PostgreSQL은 환경변수 다섯 개에서 읽는다.

```csharp
        var prefix = provider == DatabaseProvider.MySql ? "MYSQL" : "POSTGRESQL";
        var externalConnections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var logicalName in LogicalDatabases)
        {
            var environmentName = $"MMORPG_DB03_{prefix}_{logicalName.ToUpperInvariant()}";
            externalConnections[logicalName] = Environment.GetEnvironmentVariable(environmentName)
                ?? throw new InvalidOperationException($"DB03 connection environment variable is missing: {environmentName}");
        }

        return new RelationalDatabaseOptions
        {
            Provider = provider == DatabaseProvider.MySql ? "MySql" : "PostgreSql",
            Connections = externalConnections
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:83-95`*

논리 DB 다섯 개(Account, Master, Game1, Game2, Log)에 대해 `MMORPG_DB03_MYSQL_ACCOUNT` 같은 이름을 읽는다. 없으면 `"DB03 connection environment variable is missing"`으로 죽는다. 이름의 `DB03`은 이 검사를 처음 만든 작업 번호의 흔적이다.

검사의 본체는 `VerifyContractsAsync`다. 앞서 28·29장이 인용한 모양을 이 장은 **"테스트 코드로서"** 다시 읽는다. 동시성 한 군데를 본다.

```csharp
        var acquireRequest = new RuntimeAcquireRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = "db03:first",
            RequestId = Guid.NewGuid().ToString("N")
        };
        var competition = await Task.WhenAll(
            repository.AcquireAsync(acquireRequest, CancellationToken.None),
            repository.AcquireAsync(new RuntimeAcquireRequest
            {
                WorldId = 1,
                CharacterId = characterId,
                OwnerId = "db03:competitor",
                RequestId = Guid.NewGuid().ToString("N")
            }, CancellationToken.None));
        Require(competition.Count(result => result.Result == 0) == 1, "writer lease: writer competition did not select one owner.");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:687-703`*

`Task.WhenAll`로 **진짜 두 요청**을 동시에 던지고 정확히 한 건만 성공했는지 센다. 단위 테스트가 시간을 고정해 순서를 만든다면 이 검사는 **DB 엔진의 실제 잠금과 격리**가 순서를 정하게 둔다. 그래서 같은 코드가 SQLite·MySQL·PostgreSQL에서 다른 방식으로(파일 잠금, 행 잠금, 직렬화 실패 후 재시도) 같은 결과에 이른다. 이 검사가 "가장 값지다"는 29.7의 평가가 여기서 나온다.

바로 아래에서는 낡은 writer의 저장이 거절되는지 본다.

```csharp
        await ExecuteAsync(connection,
            $"UPDATE {q("CharacterRuntime")} SET {q("LeaseExpiresAtUnixMs")}=0 WHERE {q("CharacterId")}=@id", ("@id", characterId));
        var replacement = await repository.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = "db03:replacement",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(replacement.Result == 0 && replacement.Data!.OwnerEpoch > acquired.OwnerEpoch, "lease takeover: expired writer was not replaced.");
        var staleSave = await repository.SaveAsync(new RuntimeSaveRequest
        {
            WorldId = save.WorldId,
            CharacterId = save.CharacterId,
            OwnerId = owner,
            OwnerEpoch = acquired.OwnerEpoch,
            ExpectedVersion = saved.Data!.StateVersion,
            MapId = 1,
            PositionX = 100,
            PositionY = 100,
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(staleSave.Result == (int)CharacterServiceResult.VersionConflict, "writer lease: stale writer save was accepted.");
        await repository.ReleaseAsync(new RuntimeLeaseRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = owner,
            OwnerEpoch = acquired.OwnerEpoch,
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        var ownerAfterStaleRelease = Convert.ToString(await ScalarAsync(connection,
            $"SELECT {q("OwnerId")} FROM {q("CharacterRuntime")} WHERE {q("CharacterId")}=@id", ("@id", characterId)));
        Require(ownerAfterStaleRelease == "db03:replacement", "writer lease: stale release changed the current owner.");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:749-782`*

시계를 건드리지 않고 **SQL로 `LeaseExpiresAtUnixMs`를 0으로 만들어** lease 만료를 흉내 낸 뒤(5초를 기다리지 않는다), 교체자가 들어오고 낡은 writer의 저장이 `VersionConflict`로 거절되며 낡은 반납이 새 소유자를 건드리지 못하는지 본다. 29.6의 "DB 동시 세션" 기법이 쓰인 곳이다.

**이 검사가 정말로 방어를 시험하는가?** 이 장은 위 저장 SQL의 조건을 하나씩 지워 보았다. 저장소의 저장 SQL은 이렇게 생겼다.

```csharp
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET MapId=@map,PositionX=@x,PositionY=@y,Hp=@hp,DeadAtUnixMs=@dead,StateVersion=StateVersion+1,LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now", token, ("@map", request.MapId), ("@x", request.PositionX), ("@y", request.PositionY), ("@hp", request.Hp), ("@dead", request.DeadAtUnixMs), ("@expiry", expiry), ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@version", request.ExpectedVersion), ("@now", now));
```
*`DBWorkerServer/CharacterRepository.cs:193-193`*

`WHERE`에 네 조건(`OwnerId`, `OwnerEpoch`, `StateVersion`, `LeaseExpiresAtUnixMs`)이 **겹쳐** 있다. 실험 결과는 이렇다(SQLite, 직접 실행).

| 변이 | DB 계약 검사 | 읽는 법 |
| --- | --- | --- |
| M5: `OwnerEpoch` 조건만 지움 | **통과**(변이 생존) | `OwnerId`가 낡은 저장을 막아 준다. 시험은 epoch의 효과를 따로 보지 못한다 |
| M6: `OwnerId`와 `OwnerEpoch` 둘 다 지움 | **실패**: `writer lease: stale writer save was accepted.` | 낡은 저장이 통과한다 |
| M7: 조건을 전부 지움 | **실패**, 같은 메시지 | 같다 |

**방어가 겹쳐 있으면 시험이 한 겹의 약화를 못 본다.** 시험의 시나리오가 `OwnerId`와 `OwnerEpoch`를 **함께** 바꾸기 때문이다(교체자는 다른 `OwnerId`와 더 큰 epoch를 가진다). 27장·29.8의 T8이 같은 점을 짚었다("같은 `OwnerId`, 다른 epoch"의 저장을 시험해야 epoch 효과가 분리된다). 이 장이 그것을 변이 실험으로 **실측**했다. 아래 애니메이션이 이 세 경우를 차례로 보여 준다. 파란 점은 낡은 저장이고, 점이 막히는 곳이 첫 번째 남아 있는 조건이다.

![겹친 방어의 변이 실험: 원본, OwnerEpoch만 지움(검사 통과), OwnerId와 OwnerEpoch를 둘 다 지움(검사 실패)](../images/ch35-defense-overlap.svg)

그 밖에 이 검사가 하는 일은 계정 8개 동시 생성(ID가 겹치지 않는가), 캐릭터 4개 동시 생성, 닉네임 대소문자 구분과 한글, 월드 격리, 롤백과 제약, 영수증 재생·충돌, 장비·NPC·콘텐츠 계약, 마이그레이션 재적용 시 데이터 보존, DB 오류 분류(`DuplicateKey`, SQLite의 `Busy`와 재시도)다. 오류 분류 검사는 SQLite에서만 **일부러 파일 잠금을 쥐고** 다른 연결을 막아 `SQLITE_BUSY`를 만든다.

```csharp
        // SQLite에서만 두 연결이 같은 파일을 동시에 쓰게 만들어 SQLITE_BUSY를 일으킨다.
        var fastFail = new FastFailSqliteConnectionFactory(CreateWorldOptions(source, "Game1"));
        var busyLog = new CapturingLogger<CharacterRepository>();
        var busyRepository = new CharacterRepository(fastFail, dialect,
            new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 }, busyLog);
        var contended = await CreateCharacterAsync(busyRepository, 1, accountId + 2, $"B{Guid.NewGuid():N}"[..8]);
        Require(contended > 0, "error classification: lock contention setup create failed.");

        var busyKind = DatabaseErrorKind.Other;
        await using (var blocker = await factory.OpenAsync("Game1"))
        {
            await using var holding = await dialect.BeginWriteTransactionAsync(blocker);
            await using var blocked = await fastFail.OpenAsync("Game");
            try
            {
                await using var blockedTransaction = await dialect.BeginWriteTransactionAsync(blocked);
            }
            catch (DbException exception)
            {
                busyKind = dialect.Classify(exception);
            }

            await holding.RollbackAsync();
        }

        Require(busyKind == DatabaseErrorKind.Busy, $"error classification: SQLITE_BUSY was classified as {busyKind}.");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:977-1002`*

엔진마다 **만들 수 있는 실패**가 달라서 이 부분만 `if (dialect.Provider != DatabaseProvider.Sqlite) return;` 뒤에 있다. 같은 계약을 세 엔진에 던지는 것이 원칙이지만, 엔진 고유의 실패 모양(파일 잠금)은 그 엔진에서만 겨눈다.

**세 엔진을 한 번에 돌리는 래퍼**가 `Invoke-DatabaseProviderChecks.ps1`이다. 이 스크립트가 하는 일을 순서대로 적으면 이렇다.

```mermaid
flowchart TD
  A["Run-Checks.ps1 -SkipRestore<br/>(단위+구현 검사, -SkipChecks로 생략)"] --> B["MySQL 데이터 디렉터리 초기화<br/>포트 33307로 기동"]
  B --> C["PostgreSQL initdb<br/>포트 55432로 기동"]
  C --> D["논리 DB 5개씩 DROP 후 CREATE<br/>(db03_account 등)"]
  D --> E["환경변수 10개 설정<br/>(MySQL 5 + PostgreSQL 5)"]
  E --> F["ImplementationChecks.dll<br/>--provider MySql"]
  F --> G["ImplementationChecks.dll<br/>--provider PostgreSql"]
  G --> H["finally: 환경변수 복원<br/>pg_ctl stop, mysqladmin shutdown"]
```

핵심 부분은 환경변수 설정과 두 번의 실행, 그리고 `finally`의 정리다.

```powershell
    $mySqlPrefix = "Server=127.0.0.1;Port=$MySqlPort;User ID=root;Password=;SslMode=None;"
    $postgreSqlPrefix = "Host=127.0.0.1;Port=$PostgreSqlPort;Username=postgres;Password=;SSL Mode=Disable;"
    $environment = @{
        MMORPG_DB03_MYSQL_ACCOUNT = $mySqlPrefix + "Database=db03_account;"
        MMORPG_DB03_MYSQL_MASTER = $mySqlPrefix + "Database=db03_master;"
        MMORPG_DB03_MYSQL_GAME1 = $mySqlPrefix + "Database=db03_game1;"
        MMORPG_DB03_MYSQL_GAME2 = $mySqlPrefix + "Database=db03_game2;"
        MMORPG_DB03_MYSQL_LOG = $mySqlPrefix + "Database=db03_log;"
        MMORPG_DB03_POSTGRESQL_ACCOUNT = $postgreSqlPrefix + "Database=db03_account;"
        MMORPG_DB03_POSTGRESQL_MASTER = $postgreSqlPrefix + "Database=db03_master;"
        MMORPG_DB03_POSTGRESQL_GAME1 = $postgreSqlPrefix + "Database=db03_game1;"
        MMORPG_DB03_POSTGRESQL_GAME2 = $postgreSqlPrefix + "Database=db03_game2;"
        MMORPG_DB03_POSTGRESQL_LOG = $postgreSqlPrefix + "Database=db03_log;"
    }
    foreach ($name in $environment.Keys) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
        [Environment]::SetEnvironmentVariable($name, $environment[$name], "Process")
    }

    $checks = Join-Path $repositoryRoot "tests\ImplementationChecks\bin\Debug\net10.0\ImplementationChecks.dll"
    dotnet $checks --provider MySql
    if ($LASTEXITCODE -ne 0) { throw "MySQL DB03 contract checks failed." }
    dotnet $checks --provider PostgreSql
    if ($LASTEXITCODE -ne 0) { throw "PostgreSQL DB03 contract checks failed." }
    Write-Host "DB03 MySQL and PostgreSQL contract checks passed."
}
finally {
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], "Process")
    }
    if ($postgreSqlStarted) {
        & $postgreSqlControl stop "--pgdata=$postgreSqlData" --mode=fast --wait
    }
    if ($mySqlStarted -and -not $mySqlProcess.HasExited) {
        & $mySqlAdmin --protocol=TCP --host=127.0.0.1 "--port=$MySqlPort" --user=root shutdown
        $mySqlProcess.WaitForExit(10000) | Out-Null
    }
}
```
*`tools/local/Invoke-DatabaseProviderChecks.ps1:135-172`*

세 가지 설계가 눈에 띈다. 첫째, **자기 전용 인스턴스**를 띄우고(`.local-data\db03-*`) 다 쓰면 내린다. 개발자가 평소 쓰는 DB를 건드리지 않는다. 둘째, **포트가 이미 쓰이면 시작을 거부**한다(앞부분에서 `Test-NetConnection`으로 검사). 셋째, 환경변수를 `finally`에서 **복원**한다. 실패해도 프로세스 환경이 오염되지 않는다.

이 래퍼에는 한계가 둘 있다. 하나, **MySQL이 `C:\Program Files\MySQL\MySQL Server 8.0`에 설치돼 있다고 가정**한다(`-MySqlBase`로 바꿀 수 있다). 둘, 이 래퍼는 **PostgreSQL이 실패하는 상태**를 가리지 못한다. 이 장이 처음 읽은 코드(`b0c0135`)에서 같은 검사를 PostgreSQL로 돌렸더니 아래와 같이 실패했다(35.9절 실습 8, 직접 실행). 이 실패는 그 뒤 고쳐졌다. 아래는 고치기 전의 기록이다.

```text
Unhandled exception. System.InvalidOperationException: Full bag lost protected boss reward.
```

28장과 30장이 이미 보고한 같은 줄(`ContentExpansionContracts.cs:107`)이다. 원인은 `QuestRepository`의 식별자 목록에서 `LevelExp`·`NeedExp`가 빠진 것이다(28장 28.3.11절, 30장 30.5.2절 W1). 이 장이 보탠 관찰이 둘 있다. (1) 실패가 매번 같은 줄에서 재현됐다(두 번 연속). (2) 같은 실행의 콘솔에는 이 줄 앞에 PostgreSQL의 `40001: could not serialize access due to concurrent update` 로그가 찍혔다. 이 40001이 마지막 실패의 직접 원인인지 로그 노이즈인지는 **이 장에서 추적하지 않았다**(30장은 42P01을 원인으로 확인했다). **같은 검사가 두 엔진에서는 통과하고 한 엔진에서만 실패한다**는 사실이 DB 계약 검사의 존재 이유를 그대로 보여 준다. 그리고 [사용 안내](../../docs/usage.md)가 "세 provider에서 공통 저장 계약을 검증한다"고 쓴 문장은 `b0c0135`에서 **PostgreSQL에 대해 참이 아니었다.** CI가 이것을 매 변경마다 돌렸다면 결함이 들어오는 날 빨갛게 됐을 것이다.

**고친 뒤.** 저장소는 `QuestRepository.SqlIdentifiers` 끝에 `"LevelExp"`, `"NeedExp"`를 더했다(`QuestRepository.cs:36-43`). 28장이 복사본에서 확인한 바로 그 수정이다. 저장소의 검증 기록에 따르면 이 수정 뒤 SQLite·MySQL·PostgreSQL 세 엔진의 DB 계약 검사가 모두 통과한다(퀘스트 완료 포함). 이 장은 고친 코드로 PostgreSQL을 다시 돌리지 않았으므로 이 통과는 저장소 쪽 기록을 따른 것이다. 위 실패 출력과 실습 8은 고치기 전의 결과로 읽는다. 같은 구조가 다시 생기지 않게 막는 장치(목록의 완전성 시험, 정기 실행)는 없다. 그래서 "방언은 그 엔진에서 돌려야 안다"는 교훈은 그대로다.

### 35.3.9 종단 검사: 서버 15개를 띄우고 클라이언트로 붙는다

종단 검사는 두 부분이 **분업**한다. 서버를 띄우고 내리는 쪽은 PowerShell 스크립트, 시나리오를 밟는 쪽은 `tests/EndToEndChecks`다. 스크립트가 짧다.

```powershell
$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$started = $false

if ([string]::IsNullOrWhiteSpace($env:MMORPG_INTERNAL_KEY)) {
    $env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
}

try {
    & (Join-Path $PSScriptRoot "Start-Servers.ps1")
    $started = $true
    # 운영 API 키도 쌍별로 갈렸다. 검사가 /ops 를 부르려면 그쪽 키를 써야 한다.
    $internalKeys = & (Join-Path $PSScriptRoot "Get-InternalKeyEnvironment.ps1") -BaseKey $env:MMORPG_INTERNAL_KEY
    $env:MMORPG_OPS_KEY = $internalKeys["Ops__ApiKey"]
    $env:MMORPG_OPS_INTERNAL_KEY = $internalKeys["DBWorker__InternalKeys__ops"]
    # 검증도 실제 클라이언트와 같은 경로로 붙는다. Start-Servers 가 만든 지문을 그대로 쓴다.
    dotnet (Join-Path $repositoryRoot "tests\EndToEndChecks\bin\Debug\net10.0\EndToEndChecks.dll") --gateway-thumbprint $env:MMORPG_GATEWAY_THUMBPRINT --login-thumbprint $env:MMORPG_LOGIN_THUMBPRINT --log-db (Join-Path $repositoryRoot ".local-data\sqlite\log.db")
    if ($LASTEXITCODE -ne 0) { throw "End-to-end checks failed." }
}
finally {
    if ($started) {
        & (Join-Path $PSScriptRoot "Stop-Servers.ps1") -StrictDrain
    }
}
```
*`tools/local/Invoke-EndToEndChecks.ps1:1-24`*

시간 순서로 그리면 이렇다.

```mermaid
sequenceDiagram
  participant S as Invoke-EndToEndChecks.ps1
  participant B as Start-Servers.ps1
  participant X as 서버 15개
  participant E as EndToEndChecks.dll
  participant P as Stop-Servers.ps1
  S->>B: 서버 기동 (먼저 Run-Checks.ps1을 돈다)
  B->>X: 프로세스 15개 기동, ready 확인
  B-->>S: PID 기록, 지문 환경변수
  S->>E: --gateway-thumbprint, --login-thumbprint
  E->>X: 계정 생성, 로그인, 입장, 이동, 퇴장...
  E-->>S: 종료 코드 0 또는 예외
  S->>P: -StrictDrain (finally)
  P->>X: 정상 종료 요청, 30초 안에 모두 끝나야 함
```

세 가지가 설계의 핵심이다.

1. **실제 클라이언트와 같은 경로로 붙는다.** 위 스크립트의 주석(16행)이 말하듯 `Start-Servers`가 만든 인증서 지문을 그대로 받아, 손교환과 암호화를 거쳐 붙는다. 평문으로 붙는 지름길이 없다. 그 반대(평문 접속은 거절돼야 한다)는 `Invoke-ProductionGapChecks.ps1`이 따로 확인한다.
2. **`finally`에서 `-StrictDrain`.** 검사가 성공하든 실패하든 서버를 내린다. `-StrictDrain`은 정상 종료를 요청하고 시한(기본 30초) 안에 끝나지 않는 프로세스가 있으면 **스크립트 자체를 실패시킨다.** 즉 이 스크립트는 "기능이 맞는가"와 함께 **"깨끗하게 끝나는가"**(33장의 정상 종료)를 매번 시험한다. 이 장이 실제로 돌렸을 때 15개가 모두 `drained and exited`를 찍었고 "Stopped 0 recorded local server processes"(강제로 죽인 프로세스 0개)로 끝났다.
3. **`Start-Servers.ps1`는 기본으로 `Run-Checks.ps1`을 먼저 돈다.** 그래서 이 래퍼를 부르면 빌드·단위 테스트·구현 검사가 **먼저 한 번 더** 돈다(`-SkipChecks`를 주지 않았으므로). 이 장은 중복을 피하려고 `Start-Servers.ps1 -SkipChecks`로 직접 띄웠고, 래퍼 전체 시간은 재지 않았다.

검사 본체의 큰 줄거리는 `Program.cs` 위쪽에 한 줄씩 나열돼 있다.

```csharp
var enter = await RequireSuccessAsync("EnterField", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
var ticket = ReadString(enter, "enterFieldToken");
await VerifyLeaveAndImmediateReentryAsync(ticket);
var concurrentEnter = await RequireSuccessAsync("EnterField for concurrent ticket check", await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
await VerifySingleTicketConsumptionAsync(gatewayHost, gatewayPort, secondaryGatewayPort, accountId, ReadString(concurrentEnter, "enterFieldToken"));
var worldTwoEnter = await RequireSuccessAsync("EnterField world 2", await PostAsync("EnterField", new { accountId, authToken, worldId = 2, nickName = $"W{suffix}" }));
await VerifyGatewayEntryAndLeaveAsync(gatewayHost, 25217, accountId, ReadString(worldTwoEnter, "enterFieldToken"), 2, 1);
await VerifyMultiGatewaySnapshotsAndNpcAsync(worldOneCharacterId);
await VerifyContentFeaturesAsync(worldOneCharacterId);
// 채널 검사도 포털 전이보다 먼저 한다. 캐릭터가 맵 1(보통 맵)에 있어야 "고른 채널로 들어간다"를 볼 수 있다 —
// 맵 2는 인스턴스 맵이라 채널을 사람이 고르지 않고 서버가 배정한다.
await VerifyChannelSelectionAsync();
await VerifyInGameChannelChangeAsync();
// 재개 검사는 포털 전이보다 먼저 한다. 전이 검사가 캐릭터를 맵 2에 두고 끝나기 때문이다.
await VerifySessionResumeAsync(worldOneCharacterId);
await VerifyPortalTransferAndReentryAsync(worldOneCharacterId);
```
*`tests/EndToEndChecks/Program.cs:141-156`*

순서에 **뜻이 있다**는 것이 주석에 적혀 있다. 채널 검사는 포털 전이보다 먼저 해야 하고(캐릭터가 맵 1에 있어야 "고른 채널로 들어간다"를 볼 수 있다), 재개 검사도 전이보다 먼저 해야 한다(전이 검사가 캐릭터를 맵 2에 두고 끝나기 때문이다). **검사끼리 상태를 이어받는다.** 이것은 종단 검사의 비용이자 한계다. 앞 검사가 만든 상태를 뒤 검사가 쓰므로 한 검사만 따로 돌릴 수 없다. 래퍼 스크립트들(`--world2-only`, `--boss-only`, `--expansion-only`, `--queue-push`)은 그래서 **옵션으로 일부만 돌리는 별도 진입점**을 `Program.cs` 위쪽에 따로 만들어 두었다.

대표 검사 둘을 본다. 하나는 29.7이 "티켓 동시 소비"로 이름만 올린 것이다.

```csharp
static async Task VerifySingleTicketConsumptionAsync(string host, int firstPort, int secondPort, long accountId, string ticket)
{
    using var first = new TcpClient();
    using var second = new TcpClient();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await first.ConnectAsync(host, firstPort, timeout.Token);
    await second.ConnectAsync(host, secondPort, timeout.Token);
    await using var firstLink = await GatewayLink.OpenAsync(first, timeout.Token);
    await using var secondLink = await GatewayLink.OpenAsync(second, timeout.Token);

    var packet = MemoryPackSerializer.Serialize(new LoginRequest { AccountId = accountId, EnterFieldToken = ticket });
    PacketHeader.Write(packet, PacketId.LoginRequest);
    await Task.WhenAll(firstLink.SendAsync(packet, timeout.Token), secondLink.SendAsync(packet, timeout.Token));

    var firstResultTask = ReadAdmissionResultAsync(firstLink, timeout.Token);
    var secondResultTask = ReadAdmissionResultAsync(secondLink, timeout.Token);
    var results = await Task.WhenAll(firstResultTask, secondResultTask);
    if (results.Count(result => result.Accepted) != 1)
        throw new InvalidOperationException("A single field ticket was not consumed exactly once.");

    var accepted = results[0].Accepted ? (Link: firstLink, Result: results[0]) : (Link: secondLink, Result: results[1]);
    if (accepted.Result.Field is not { Result: 0, WorldId: 1, MapId: 1 })
        throw new InvalidOperationException("The accepted concurrent ticket did not enter the expected Field.");

```
*`tests/EndToEndChecks/Program.cs:1080-1103`*

같은 티켓을 **서로 다른 두 Gateway**(25215와 25216)에 `Task.WhenAll`로 동시에 내민다. 정확히 하나만 입장하고, 입장한 쪽은 기대한 월드·맵으로 들어가야 한다. 9장이 설계한 Redis Lua 한 번의 원자 소비가 **실제 두 프로세스 사이에서** 지켜지는지 보는 유일한 검사다(Lua 스크립트 단독의 자동 테스트는 없다, 9장). 지우면 놓치는 버그: 티켓이 두 번 쓰여 한 캐릭터가 두 곳에 서는 사고다. 둘째는 퇴장과 주기 저장이 겹치는 경로다.

```csharp
    // 저장 주기(5초) 바로 앞까지 입력을 보내 퇴장과 주기 저장이 겹치는 경로를 다섯 번 확인한다.
    // 이동하지 않는 입력이라 포털 전이 없이 저장 타이밍만 재현한다.
    for (var attempt = 1; attempt <= 5; attempt++)
    {
        var overlap = await RequireSuccessAsync($"EnterField for periodic-save leave {attempt}",
            await PostAsync("EnterField", new { accountId, authToken, worldId = 1, nickName = nickname }));
        await using var session = await OpenGatewayEntryAsync(gatewayHost, gatewayPort, accountId, ReadString(overlap, "enterFieldToken"), 1, 1);
        await session.MoveForAsync(0, 0, 0, TimeSpan.FromMilliseconds(4900));
        await session.LeaveAsync();
    }
}
```
*`tests/EndToEndChecks/Program.cs:1068-1078`*

주기가 5초인데 입력을 **4.9초** 보내고 퇴장한다. 퇴장이 주기 저장과 겹칠 수 있는 시점을 노리고 5번 반복한다. 29.7이 "반복 횟수가 곧 탐지율"이라 한 바로 그 줄이다. **확률적 경주를 시간으로 겨누는** 방식이어서 결정적이지 않고, 같은 경로를 단위 테스트(35.3.3절의 테스트)가 결정적으로 따로 고정한다. 두 검증이 **같은 경로를 서로 다른 방식으로** 겨누는 것은 중복이 아니라 보완이다(단위는 순서를, 종단은 실제 타이밍에서의 통합을).

종단 검사에는 두 가지 **구조적 약점**이 있다.

- **고정 포트.** `Program.cs`는 `--gateway-port`의 기본값을 `25215`로 박았고, 서버를 띄우는 `Start-Servers.ps1`도 `25211`~`25250`대를 박았다. 이 범위가 이미 쓰이면 스크립트가 중간에 실패한다. 이 장이 서버를 띄우기 전에 그 범위의 listen 포트를 센 것은 이 때문이다(실습 6).
- **15초·10초의 고정 시한.** 위의 검사들은 `WaitForAsync`가 15초, 다른 곳이 10초로 시한이 박혀 있다. 아래 35.3.13절이 이것을 어떻게 다루는지 본다.

**종단 검사 스크립트 전체 목록.** `tools/local/`에는 `Invoke-*` 스크립트가 여럿이다. 각자가 겨누는 시나리오가 다르다.

| 스크립트 | 겨누는 것 | 서버를 띄우는 방식 | 참고 |
| --- | --- | --- | --- |
| `Run-Checks.ps1` | 빌드 + 단위 + 문서 링크 + 구현 검사(+SQLite DB 계약) | 안 띄움 | 이 장 35.5절 |
| `Invoke-EndToEndChecks.ps1` | 계정·입장·이동·장비·NPC·전이·재접속 한 바퀴 | `Start-Servers.ps1` | 위 |
| `Invoke-ProductionGapChecks.ps1` | production-gap에서 "구현됨"이라 적은 것들을 한 번에: 쌍별 내부 키, 종단 검사 전체, 평문 접속 거절, 대기열 푸시, Gateway 무중단 교체 | `Start-Servers.ps1 -SkipChecks` | 부하 시험(25분)은 일부러 뺐다 |
| `Invoke-FailureRecoveryChecks.ps1` | Field·Gateway 장애, lease 만료, 전체 재기동, NPC·Map 2 복구, ClientOnly 저장 | `Start-Servers.ps1 -SkipChecks -DataDirectory`로 **격리된 SQLite**에 | 도중에 프로세스를 죽인다 |
| `Invoke-GatewayHandoverCheck.ps1` | Gateway A를 정상 종료시키고 재개 토큰만으로 Gateway B에 붙기 | 이미 떠 있는 서버 필요 | `MMORPG_INTERNAL_KEY` 필요 |
| `Invoke-QueuePushCheck.ps1` | 정원 1인 로그인 서버를 하나 더 띄워 대기열 순번 푸시 확인 | 이미 떠 있는 서버 + 25291 | 정원은 기동 때 정해지므로 별도 로그인 서버 |
| `Invoke-MultiWorldChecks.ps1` | 월드 2 입장과 준비된 티켓 | `Start-Servers.ps1` | |
| `Invoke-ContentOnlineChecks.ps1` | 콘텐츠 확장·보스 시나리오 | **격리**(별도 Redis 주소 필수, 기존 서버가 있으면 거절) | 서버를 재사용하지도 내리지도 않는다 |
| `Invoke-ContentMySqlChecks.ps1` | 콘텐츠 계약의 MySQL 실행 | 임시 MySQL(33309) | |
| `Invoke-DatabaseProviderChecks.ps1` | DB 계약 세 엔진 | 임시 MySQL·PostgreSQL | 35.3.8 |
| `Invoke-LoadTest.ps1` | 봇 부하 + CPU 비교 | 이미 떠 있는 서버 필요 | 35.3.10 |
| `Test-DocLinks.ps1` | 문서의 상대 링크가 가리키는 파일의 존재 | 안 띄움 | 약 0.3초(직접 측정) |

`Invoke-ContentOnlineChecks.ps1`의 첫 줄들이 **격리**의 모범이다. 이미 떠 있는 서버(PID 기록 파일)가 있으면 즉시 거절하고, 실행마다 `Guid`로 임시 디렉터리를 만들고, 다루는 환경변수를 모아 두었다가 끝나면 복원한다. 개발자가 평소 띄워 둔 서버를 건드리지 않겠다는 뜻이다. 반면 `Invoke-EndToEndChecks.ps1`은 그런 격리가 없다. PID 기록 파일이 이미 있으면 `Start-Servers.ps1`이 "먼저 `Stop-Servers.ps1`을 돌리라"며 거절하고, 포트가 겹치면 기동 중에 실패한다.

**기대된 실패도 시험이다.** `Invoke-ProductionGapChecks.ps1`의 한 대목은 **실패가 정상**인 검사를 한다.

```powershell
    Write-Host "`n=== A plaintext client must be refused ==="
    # 여기서는 <b>실패가 정상</b>이다. 네이티브 명령의 stderr 는 ErrorActionPreference=Stop 아래에서
    # 그 자체로 예외가 되므로, 이 한 번만 preference 를 낮추고 종료 코드로만 판정한다.
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try { & dotnet $checks *> $null } catch { }
    $ErrorActionPreference = $previousPreference
    if ($LASTEXITCODE -eq 0) { throw "The Gateway accepted a client that skipped the secure handshake." }
    Write-Host "The Gateway refused the plaintext client, as it must."
```
*`tools/local/Invoke-ProductionGapChecks.ps1:47-55`*

키 교환 없이 붙는 클라이언트가 **거절되어야** 통과다. PowerShell 5.1에서 네이티브 명령의 stderr가 `ErrorActionPreference=Stop` 아래에서 예외가 되는 사정 때문에 이 한 번만 설정을 낮추고 종료 코드로만 판정한다고 주석이 적었다. 보안 규칙(34장)의 "거절한다"를 시험하려면 거절 자체가 합격이어야 한다.

### 35.3.10 부하 시험: 숫자는 조건과 함께 읽는다

`tests/LoadClient`는 **헤드리스 봇**이다. 봇 하나가 계정 생성부터 입장·이동·스킬·퇴장까지 사람처럼 밟고, 전체가 모은 표본으로 요약을 낸다. 요약의 핵심 줄들을 코드가 이렇게 만든다.

```csharp
// 백분위는 표본 전체를 정렬해 nearest-rank로 고른다. 별도 패키지가 필요 없을 만큼 표본이 적다.
static double Percentile(double[] sorted, double percentile)
    => sorted.Length == 0 ? 0d : sorted[Math.Clamp((int)Math.Ceiling(percentile / 100d * sorted.Length) - 1, 0, sorted.Length - 1)];

static double Round(double value, int digits) => Math.Round(value, digits);
```
*`tests/LoadClient/Program.cs:138-142`*

백분위는 **모든 봇의 표본을 합쳐 정렬한 뒤 nearest-rank**로 고른다. 이 정의에서 두 가지를 읽는다. 첫째, 한 봇이 붕괴 전에 보낸 표본과 붕괴 후 살아남은 소수의 표본이 **섞인다.** `docs/performance-baseline.md`의 3.3절이 "측정 도구의 백분위 수치를 그대로 32명일 때의 지연으로 옮겨 적으면 안 된다"고 경고한 이유가 이것이다([기준선 3.3절](../../docs/performance-baseline.md)). 둘째, 봇이 끊기면 **재접속하지 않는다**(같은 문서 8절). 그래서 요약은 항상 **끊김 수와 함께** 읽어야 한다.

부하 클라이언트는 **서버와 같은 머신**에서 도는 것이 가장 큰 약점이라는 점을 `Invoke-LoadTest.ps1`이 코드로 다룬다. 서버 쪽과 클라이언트 쪽 CPU를 **나란히 기록**하고 클라이언트가 먼저 포화하면 경고한다.

```powershell
$serverPercent = [math]::Round($serverCpu / $elapsed / $cores * 100, 1)
$clientPercent = [math]::Round($clientCpu / $elapsed / $cores * 100, 1)
Write-Host ""
Write-Host "Elapsed          : $([math]::Round($elapsed, 1))s on $cores cores"
Write-Host "Server CPU       : $([math]::Round($serverCpu, 1))s  ($serverPercent% of the machine)"
Write-Host "Client CPU       : $([math]::Round($clientCpu, 1))s  ($clientPercent% of the machine)"
if ($clientPercent -ge $serverPercent) {
    Write-Host "부하 생성기가 서버만큼(또는 그보다 더) CPU 를 썼다. 이 숫자는 서버의 한계가 아니라 측정 도구의 한계에 가깝다."
}
```
*`tools/local/Invoke-LoadTest.ps1:85-93`*

`clientPercent >= serverPercent`이면 "이 숫자는 서버의 한계가 아니라 측정 도구의 한계에 가깝다"고 말한다. 숫자를 낸 도구가 **자기 한계를 스스로 신고**하는 구조다. `lessons-learned.md`의 11절("검증 도구가 재는 것이 무엇인지")과 같은 태도다.

**측정 해석: 기준선 문서의 숫자 읽기.** `docs/performance-baseline.md`는 두 시점을 담는다. 이 장은 새로 재지 않은 값은 그렇게 표시하고 인용한다.

| 측정(기록) | 조건 | 결과 | 읽는 법 |
| --- | --- | --- | --- |
| 봇 32개 × 5분(AOI 이전, 기록) | 서버 13개, Debug 빌드, SQLite, 같은 머신 | 입장 32/32, **끊김 31**. 이동 입력 처리 상한 맵당 초당 약 19건 | 입장은 되지만 입장 뒤 게임 루프 구조가 병목이었다. CPU는 20코어의 0.86%뿐이었다(자원이 아니라 구조) |
| 봇 1,000 × 20분(AOI 이후, 기록) | 맵 1을 채널 5개로 나눠 채널당 200명, 암호화 구간 | 입장 998/1,000, **끊김 0**, 이동 RTT p50 112.16ms / p95 159.95ms. 서버 CPU 16.4% : 클라이언트 8.1% | 사람을 5배로 늘려도 지연이 같다(채널 분산이 통한다). 클라이언트가 서버를 가리지 않았다 |
| 같은 1,000명 실행에서 발견 | Field 로그의 `Player runtime save failed Result=8`이 **174,776건** | `DbOperationProcessor`의 64칸 직렬 큐가 5초마다 몰리는 저장을 거절 | 지연 숫자만 보면 정상인데 **로그가 병목을 알려 준** 사례(후속 수정 후 1채널 200명 짧은 재확인만 했다) |

세 번째 줄이 부하 시험의 가치를 가장 잘 보여 준다. 평균 지연은 건강했다. 병목은 **지표 하나(`Result=8` 경고 건수)**에서 드러났다. 부하 시험이 "합격/불합격"을 안 내는 대신, 출력에 쌓인 숫자를 **사람이 의심하며 읽어야** 한다.

이 장은 부하 시험을 **소규모로만** 직접 돌렸다(실습 7: 봇 8명 30초, 램프 5초). 결과는 이랬다(직접 실행, 서버 15개, 같은 머신).

```text
Entry            : 8/8 bots (100%), disconnects=0
Map distribution : map 1=7, map 3=1
Move input RTT   : p50=111.38ms p95=158.63ms p99=162.89ms max=501.78ms (2879 samples)
Vision packets   : 102.8 bytes per cycle avg, 9.99 cycles/s per bot
Received bytes   : 1136.4 B/s per bot
```

p50이 112ms로 1,000명 기록(112.16ms)과 거의 같다. 이 숫자는 입력이 다음 틱에 반영되고 그다음 시야 패킷(주기 약 100ms)에 실려 오는 **구조적 지연**이 지배한다는 기준선 문서의 설명과 맞는다. 8명으로는 서버를 압박하지 않으므로 "한계"에 대해서는 아무것도 말해 주지 않는다. 하나 더 눈에 띈 것이 있다. **봇 8명 중 1명이 맵 3에 있었다**(`map 1=7, map 3=1`). 봇이 맵 1의 포털(1536, 832)을 밟아 넘어간 것으로 보인다(`--spread 900`으로 흩어 놓았다). 16장이 지적했듯 `LoadBot`은 이 포털을 모르고, 기준선 문서의 "봇 전원이 같은 맵" 전제가 이 조건에서는 성립하지 않는다. 숫자 해석에서 **어느 맵에 몇 명이었는지**를 항상 함께 봐야 하는 이유다.

봇의 난수는 **시드가 고정**돼 있다(봇 번호에서 계산한다). 같은 번호의 봇은 같은 걸음을 걷는다.

```csharp
        var random = new Random(index * 7919 + 17);
```
*`tests/LoadClient/LoadBot.cs:218-218`*

(아래쪽 `index * 31 + 7`도 같은 방식이다.) 같은 번호의 봇이 같은 순서로 움직이므로 두 측정을 **같은 부하 모양**으로 비교할 수 있다. 다만 서버 쪽 타이밍은 여전히 실제 시간이라 같은 숫자가 나오지는 않는다.

### 35.3.11 벤치마크: 고치기 전 구현을 나란히 남긴다

`tests/Benchmarks`는 BenchmarkDotNet이다. 이름 그대로 `Release`로 돌려야 한다. 이 프로젝트의 규칙은 **비교 대상을 코드에 남기는 것**이다. 고치기 전 구현을 그대로 옮겨 남기고 지금 구현과 나란히 잰다.

```csharp
    [Benchmark(Baseline = true, Description = "고치기 전: 식별자마다 Regex.Replace")]
    public string Previous() => PreviousQuote(Sql, _dialect, Identifiers);

    [Benchmark(Description = "지금: 묶음당 정규식 하나 + 결과 캐시")]
    public string Current() => SqlIdentifierQuoter.Quote(Sql, _dialect, Identifiers);
```
*`tests/Benchmarks/SqlIdentifierQuoterBenchmark.cs:37-41`*

`Baseline = true`가 붙은 `Previous`가 비교의 원점이다. 클래스 주석이 이유를 말한다. "비교 대상이 없으면 '빨라졌다'가 감상이 된다." 이 장은 짧은 설정(`--job short`)으로 이 벤치를 직접 돌렸다(실습 9).

| 방식 | 평균 | 할당 | 문서 기록(`scale-out.md` 4.2) |
| --- | ---: | ---: | --- |
| 고치기 전: 식별자마다 `Regex.Replace` | 101,545.73 ns | 275,328 B | 103,883.27 ns, 275,328 B |
| 지금: 묶음당 정규식 하나 + 결과 캐시 | 74.83 ns | 24 B | 76.16 ns, 24 B |

문서의 기록과 **같은 자릿수**로 재현됐다(1.4%·1.7% 차이, 한 번의 짧은 측정이다). 할당 바이트가 정확히 같은 것은 코드가 결정적으로 만드는 값이기 때문이다. 시간은 머신마다 흔들린다. `Error`(44,904 ns)가 평균의 절반 가까이 되는 것은 짧은 설정의 3회 반복 때문이니, 이 값은 **자릿수와 방향만** 믿고 숫자를 인용하지 않는 편이 낫다.

벤치 쪽에도 낡은 대목이 있다. `LinkFrameBenchmark`는 코드에서 **세 방식**(최적화 전, 링크 프레임만 되쓰기, 현재의 풀 방식)을 잰다. 그런데 `docs/scale-out.md` 4.3절의 표는 **두 방식**("프레임마다 새 `byte[]`", "링크가 버퍼 하나를 되쓴다")뿐이고, 저장소에 남은 `BenchmarkDotNet.Artifacts`(`.gitignore` 대상)의 CSV도 그 두 행이다. 벤치 클래스가 자란 뒤 문서 표가 따라오지 못했다. 이 장은 `LinkFrameBenchmark`는 돌리지 않았다.

### 35.3.12 클라이언트의 연기 검사

`TestClient`는 Windows 전용 WinForms+MonoGame 클라이언트라 솔루션(`MMORPG.slnx`)에서 빠져 있고, `Run-Checks.ps1`의 Windows 전용 단계가 따로 빌드한다. 이 클라이언트에는 화면 없이 도는 **연기 검사(smoke test)**가 `--client-only-smoke` 옵션으로 들어 있다.

```csharp
    public static void Run()
    {
        VerifyVisualState();
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MMORPG_CLIENT_SAVE_PATH")))
        {
            throw new InvalidOperationException("ClientOnly smoke requires an isolated MMORPG_CLIENT_SAVE_PATH.");
        }

        using var window = new Form { ShowInTaskbar = false };
        var windowHandle = window.Handle;
        if (windowHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException("ClientOnly smoke could not create a Windows input handle.");
        }

        using var ime = new ImeHandler(windowHandle);
```
*`TestClient/ClientOnlySmoke.cs:14-29`*

격리한 저장 경로(`MMORPG_CLIENT_SAVE_PATH`)가 **없으면 시작을 거부**한다는 첫 방어가 눈에 띈다. 개발자의 진짜 세이브를 덮어쓰지 않기 위해서다. 하는 일은 시각 상태(공격·시전·피격 자세와 **같은 델타가 두 번 와도 공격을 다시 재생하지 않는지**), 로컬 모드 세이브·장비 복원, 확장 외형 변형(24·36)이다. 15장이 지적한 "예측·보정 테스트 없음"은 이 연기 검사도 채우지 않는다. 이 검사는 **렌더링·저장 상태 쪽**을 본다. 이 장이 실행하니 두 줄(`Visual state: ... passed.`, `ClientOnly save, IME window, all slots and expanded variants 24/36 smoke check passed.`)이 나왔다(실습 10). 다만 이 검사는 `dotnet test`도 `Run-Checks.ps1`도 부르지 않는다. `Invoke-FailureRecoveryChecks.ps1`이 ClientOnly 저장을 확인하는 식으로 간접 연결돼 있을 뿐이어서(`usage.md` 설명), 사람이 따로 돌려야 하는 검증이다.

### 35.3.13 비결정적인 검사를 다루는 법

위에서 비결정성이 숨어 있는 곳은 모두 모았다. 이 저장소가 쓰는 대응을 정리한다. 원칙은 **"결정적으로 만들 수 있는 것은 아래 계층으로 내리고, 못 만드는 것은 시한을 두고 기다리되 실패하면 이유를 남긴다"**다.

| 비결정성의 근원 | 어디서 | 대응 | 남는 위험 |
| --- | --- | --- | --- |
| 시각·만료 | 단위, 구현 검사 | `FakeTimeProvider`로 시계를 손으로 민다 | 시계를 `TimeProvider`로 읽지 않는 곳(29.6.1) |
| 끼어들기 순서 | 단위 | `HoldSaves`·`TaskCompletionSource`로 "그 순간"을 붙잡는다 | 가짜의 충실도(35.3.5(d)) |
| 스레드 풀 이어 달리기 | 단위 | `PumpAsync`가 `RunTick`+`Task.Delay(1)`을 **최대 100번** 반복 | 100번이 모자라면 `await task`가 실패로 드러낸다 |
| 실제 레인·타이머 | 단위(일부) | 통과 쪽 단언에 넉넉한 시한(1초). 5초 상한 폴링(`MaxConcurrentSaves`) | 극단적으로 막힌 러너 |
| 확률적 경주 | 종단 | **반복 횟수를 올린다**(퇴장+주기 저장 5회) | 반복이 탐지율일 뿐, 보증이 아니다 |
| 네트워크 이벤트 도착 | 종단 | `WaitForAsync`가 **시한(15초) 안에 매치하는 패킷이 올 때까지** 받고, 실패하면 받은 패킷 목록을 에러에 넣는다 | 느린 머신 |
| 서버 준비 | 스크립트 | `ready` 엔드포인트를 **폴링**(`Wait-ServerReady`, 시한 60초) | 시한 |
| 고정 포트 | 종단·부하·DB 래퍼 | 사용 중이면 **시작 전에 거부**(DB 래퍼), 아니면 사전 점검 | 두 번째 실행의 실패 |
| 난수 | 단위·부하 | 시드 고정(35.3.6) | 고정하지 않은 `Random.Shared`는 단언과 무관한 곳에만 |

종단 검사의 기다림이 어떻게 쓰였는지 본다.

```csharp
    public async Task<T> WaitForAsync<T>(PacketId packetId, Func<T, bool> match) where T : PacketBase
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        // 무엇이 대신 왔는지를 함께 남긴다. "안 왔다"만으로는 어디가 막혔는지 알 수 없다.
        var seen = new List<PacketId>();
        try
        {
            while (true)
            {
                var packet = await _link.ReceiveAsync(timeout.Token);
                var received = (PacketId)PacketHeader.ReadId(packet);
                ApplyVision(packet);
                if (seen.Count < 40) seen.Add(received);
                if (received != packetId) continue;
                var message = MemoryPackSerializer.Deserialize<T>(packet);
                if (message is not null && match(message)) return message;
            }
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"Expected packet {packetId} did not arrive. Seen=[{string.Join(',', seen.Distinct())}]");
```
*`tests/EndToEndChecks/Program.cs:1618-1639`*

`Thread.Sleep(3000)` 같은 **고정 대기가 아니다.** 원하는 패킷이 도착하는 **그 즉시** 반환하고, 15초가 지나도 안 오면 `"Expected packet … did not arrive. Seen=[…]"`로 실패한다. 이 주석(「무엇이 대신 왔는지를 함께 남긴다. "안 왔다"만으로는 어디가 막혔는지 알 수 없다」)이 비결정적 검사의 핵심 원칙이다. 빠른 머신에서는 빨리 끝나고, 느린 머신에서는 시한까지 기다리며, 실패했을 때는 **원인을 좁힐 단서**를 남긴다. 반면 `MoveForAsync(…, 4900ms)`처럼 **시간 자체가 시나리오의 일부**인 곳은 줄일 수 없다. 5회 반복으로 종단 검사가 25초 가까이 쓰는 이유다.

**플레이크를 만났을 때의 절차**는 이 저장소에 문서로 있지 않다. 이 장이 제안하는 순서는 이렇다. (1) 코드를 바꾸지 말고 같은 검사를 다시 돌려 재현율을 본다. (2) 의심 구간에 로그를 더해 어느 단계인지 좁힌다. (3) 시간에 기대는 것이면 29.6의 도구로 결정적으로 만들어 단위로 내린다. (4) 못 내리면 시한을 늘리지 말고 **이유를 코드 옆에 적는다.** "한 번 더 돌리면 통과한다"를 습관으로 삼으면 진짜 경쟁 조건(2~4%의 틈, 29.4.1)도 함께 묻힌다.

---

## 35.4 실패했을 때 일어나는 일

### 35.4.1 테스트가 거짓으로 통과한다

앞에서 이미 세 가지를 봤다. 모아서 **원인별로** 정리한다.

| 유형 | 사례 | 근거 |
| --- | --- | --- |
| **겹친 방어가 서로 가린다** | writer 저장 SQL에서 `OwnerEpoch`를 지워도 DB 계약 검사가 통과 | 35.3.8, 직접 실행 |
| **부품은 시험했는데 배선은 안 시험했다** | `SetInput`에서 `AnomalyWatch.RecordInput` 호출을 지워도 192건(측정 당시) 통과 | 35.3.5(e), 직접 실행 |
| **가짜가 진짜보다 관대하다** | `FakeDbWorkerHandler`가 epoch·시한을 안 봤다(T4로 고침). 영수증 본문 해시 같은 차이는 남았다 | 35.3.2 |
| **엔진 하나에서만 깨진다** | PostgreSQL에서만 퀘스트 완료 실패(고치기 전. 지금은 고쳐짐) | 35.3.8, 직접 실행 |
| **결함을 정답으로 고정한다** | `ForwardAllowlistTests`가 `ChannelChangeResponse` 누락을 승인 | 35.3.4⑤ |
| **보증 범위가 좁다** | `SqlIdentifierQuoterTests`는 `Quote`만 보고 각 저장소의 목록은 안 본다 | 35.3.4④ |

### 35.4.2 테스트가 거짓으로 빨갛다: 검증 환경의 결함도 결함이다

`lessons-learned.md`의 9절은 **코드는 맞는데 검증이 틀린** 사건 네 가지를 적었다. "예전 DB" 픽스처가 새 마이그레이션의 열을 벗기지 못함, 포털 검사의 고정 이동 경로가 맵 장식 커밋의 장애물에 막힘, 장비 단언이 7슬롯 확장 이전의 값(15/5)으로 남음, DB 래퍼만 Redis 주소가 고정이었음. 29.4.2의 "귀속 아이템 규칙이 동시성 검사를 깨뜨렸다"(다음 날에야 고쳐짐)도 같은 줄기다. 공통 원인은 **검증도 자료가 바뀌면 같이 낡는다**는 것이다. 이 저장소가 쓰는 대응은 하나다. **검증이 실패하면 코드를 의심하되, 두 번째로 검증 자신을 의심한다.** 그리고 7절("규칙이 갈리면 검증도 갈려야 한다")이 말한 대로, 설계상 예외가 있는 규칙(인스턴스 맵은 채널을 서버가 정한다)은 **검사 코드 옆에 그 이유를 적어** 둔다.

이 장이 직접 겪은 사소한 예가 둘 있다. 하나, 단위 테스트가 쓰는 자료 경로다. `MapCatalog`는 `AppContext.BaseDirectory`와 현재 디렉터리에서 위로 올라가며 `data/maps`를 찾는다(`MapCatalog.cs:84-93`). 이 장의 실험 복사본에서는 `data/`를 함께 복사해 두었기에 통과했다. 다른 위치로 **테스트 실행 파일만 옮기면** "맵 자료를 찾을 수 없다"로 실패한다. 이때 `MMORPG_MAP_DIR`로 직접 지정한다. 둘, 이 장의 실험 환경은 셸 호출마다 환경변수가 초기화됐다. 그래서 DB 계약 검사를 PostgreSQL에서 돌릴 때 환경변수 5개를 **검사와 같은 호출 안에서** 설정해야 했다(첫 시도는 "DB03 connection environment variable is missing"으로 죽었다). 검사가 환경변수 이름을 조용히 넘기지 않고 이름을 대며 죽는 것은 좋은 실패 메시지다.

### 35.4.3 자동으로 돌지 않는다

가장 큰 실패 경로는 테스트 자체가 아니라 **돌리는 사람**이다. CI가 없으므로 검증은 누군가 명령을 치기 전까지 돌지 않는다. 29.9.1이 같은 지적을 했고, 30장은 그 직접적인 대가로 PostgreSQL 실패가 아무도 모르게 남았다고 적었다(그 실패는 이후 고쳐졌고, 정기적으로 돌리는 장치는 T1으로 더했다. 아래 35.4.3 끝). 그 설명을 이 장에서 구체화한다. 이 저장소의 CI 부재는 `docs/production-gap.md`가 "의도적이다 — 저장소에 CI 파일을 두지 않기로 했다"고 적었고, 커밋 이력에는 `docs: drop the CI pipeline from Q04 scope`(`e4c2b45`)가 있다. 즉 **알면서 뺀 것이다.** 흔적은 코드에도 남았다. 솔루션 파일 주석이 "Linux CI 러너에서 빌드되지 않는다"며 Windows 전용 프로젝트 둘을 솔루션에서 뺀 이유를 적었다. CI를 염두에 두고 구조를 짠 흔적이다. 다음 절이 "CI에서 돌리려면 무엇이 필요한가"를 이 저장소의 사실로 푼다.

**(T1로 더한 것.)** CI를 두지 않는 대신 `Register-BackupTask.ps1`과 같은 모양의 예약 작업을 더했다. `tools/local/Register-ContractChecksTask.ps1`이 `Invoke-ScheduledContractChecks.ps1`을 Windows 작업 스케줄러에 매일 등록한다(`-WhatIf`로 먼저 본다). 이 스크립트는 `Invoke-DatabaseProviderChecks.ps1`(`Run-Checks.ps1` + MySQL·PostgreSQL 계약 검사)을 돌리고 `.local-data\contract-checks\`에 전체 로그와 `last-result.json`(성패·시각·커밋)을 남긴다. 릴리스 전에는 `Test-ContractCheckFreshness.ps1`이 이 파일을 읽어 결과가 없거나 실패했거나 3일(`-MaxAgeDays`)보다 오래됐으면 예외로 멈춘다(`docs/operations-runbook.md` "릴리스 전 점검"). **한계.** 알림은 가지 않는다 - 작업 스케줄러의 `LastTaskResult`나 `last-result.json`을 운영 모니터링이 읽어야 한다. `Publish-Servers.ps1`이 이 게이트를 자동으로 부르지는 않는다(사람이 절차에서 부른다). Redis·MySQL·PostgreSQL이 실행 계정에 보여야 하고, 성공 경로는 이 저장소 환경(Redis·PostgreSQL 없음)에서 실행해 보지 못했다. 실패 경로(PostgreSQL 실행 파일이 없을 때)는 실행해 `last-result.json`의 `passed:false`와 게이트의 거절을 확인했다.

---

## 35.5 Run-Checks.ps1과 CI에서 돌리려면

### 35.5.1 Run-Checks.ps1의 구성

모든 로컬 검증의 **관문**이 이 스크립트다. 47줄이 전부다.

```powershell
param(
    [switch]$SkipRestore
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path

# MMORPG.slnx 가 전 프로젝트를 담으므로 프로젝트 목록을 여기서 관리하지 않는다.
# 단 아래 둘은 Windows 전용이라 솔루션에서 빠져 있다(이유는 MMORPG.slnx 주석 참고).
$windowsOnlyProjects = @(
    "TestClient/TestClient.csproj",
    "TestClient/tools/AssetGen/AssetGen.csproj"
)

Push-Location $repositoryRoot
try {
    if (-not $SkipRestore) {
        dotnet restore "MMORPG.slnx"
        if ($LASTEXITCODE -ne 0) { throw "NuGet restore failed: MMORPG.slnx" }

        foreach ($project in $windowsOnlyProjects) {
            dotnet restore $project
            if ($LASTEXITCODE -ne 0) { throw "NuGet restore failed: $project" }
        }
    }

    dotnet build "MMORPG.slnx" --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Build failed: MMORPG.slnx" }

    foreach ($project in $windowsOnlyProjects) {
        dotnet build $project --no-restore
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
    }

    # 단위 테스트는 외부 의존이 없으므로 통합 검증보다 먼저 돌린다. 하나가 실패해도 나머지 결과가 함께 보인다.
    dotnet test "tests/UnitTests/UnitTests.csproj" --no-build
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }

    & (Join-Path $PSScriptRoot "Test-DocLinks.ps1")

    # 통합 검증은 Redis(127.0.0.1:6379)가 떠 있어야 한다.
    dotnet "tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll"
    if ($LASTEXITCODE -ne 0) { throw "Implementation checks failed." }
}
finally {
    Pop-Location
}
```
*`tools/local/Run-Checks.ps1:1-47`*

```mermaid
flowchart TD
  A["dotnet restore MMORPG.slnx<br/>+ Windows 전용 2개 restore"] --> B["dotnet build MMORPG.slnx<br/>+ Windows 전용 2개 build"]
  B --> C["dotnet test tests/UnitTests --no-build"]
  C --> D["Test-DocLinks.ps1<br/>문서 상대 링크 확인"]
  D --> E["ImplementationChecks.dll<br/>(DB 계약 SQLite + 구현 검사)"]
  E --> F["통과: 스크립트 종료 코드 0"]
```

읽는 법.

- **순서가 빠른 것부터**다. 빌드 → 단위 테스트(외부 의존 없음) → 문서 링크(0.3초) → 구현 검사(Redis 필요, 약 1분 28초). 주석이 "단위 테스트는 외부 의존이 없으므로 통합 검증보다 먼저 돌린다"고 이유를 적었다. 이 순서는 **fail-fast**다. 단위가 빨개지면 느린 검사를 돌지 않는다.
- **솔루션이 프로젝트 목록을 쥔다.** `MMORPG.slnx` 하나가 전체를 담으므로 스크립트가 목록을 관리하지 않는다. Windows 전용 두 프로젝트만 따로 처리한다(주석이 이유를 가리킨다).
- **`$ErrorActionPreference = "Stop"`과 `$LASTEXITCODE` 점검**. 각 단계가 실패하면 즉시 `throw`한다. 종료 코드가 CI가 읽을 신호가 된다.
- **한 가지 의존이 숨어 있다.** 마지막 구현 검사는 Redis가 필요하고, 위치는 `MMORPG_REDIS` 환경변수가 정한다. 스크립트 안에는 Redis를 점검하거나 띄우는 줄이 **없다.** Redis가 없으면 구현 검사가 시간 초과로 실패하는데 메시지로 원인을 짚어 주지 않는다(다른 스크립트들은 `Test-NetConnection`으로 먼저 점검한다. 29장 실습 0·6).

이 장에서 이 스크립트를 처음부터 끝까지 돌렸더니 **약 104초**였다(복원 포함, 패키지는 이미 내려받은 상태, 빌드 산출물은 부분적으로 최신, Redis는 WSL의 별도 포트, 직접 실행). 구성 시간은 빌드 약 12초 + 단위 테스트 약 3초 + 문서 링크 0.3초 + 구현 검사 약 88초다. **개발자가 변경마다 돌릴 만하다.** 이 저장소가 사람이 돌리는 구조를 택하고도 버틸 수 있는 이유다.

### 35.5.2 CI에서 돌리려면 필요한 것

저장소에는 CI 설정 파일(GitHub Actions의 `.github/workflows`, Azure Pipelines 등)이 **없다.** 이 장은 CI 설정 파일을 만들지 않는다(요청 범위 밖이고 저장소가 의도적으로 두지 않기로 했다). 만든다면 필요한 것을 **이 저장소의 사실에서** 뽑으면 이렇다.

| 필요한 것 | 이유 | 근거 |
| --- | --- | --- |
| .NET SDK 10(`global.json` 고정) | 빌드 | `global.json`, `Directory.Build.props` |
| Redis 한 개 | 구현 검사가 필수 | `LocalRedis.cs`, `MMORPG_REDIS` |
| Windows 러너 | `TestClient`·`AssetGen`은 Windows 전용. 한글 폰트 `Malgun Gothic`을 요구한다 | `MMORPG.slnx` 주석 |
| (선택) Linux 러너 | `MMORPG.slnx`는 Linux에서 빌드되도록 일부러 Windows 전용을 뺐다 | 같은 주석 |
| MySQL 8, PostgreSQL | DB 계약 세 엔진 | `Invoke-DatabaseProviderChecks.ps1`은 **Windows 경로와 `*.exe`를 전제**한다(`mysqld.exe`, `pg_ctl.exe`). Linux에서는 스크립트를 다시 써야 한다 |
| 고정 포트 확보 | 종단·부하 | 25211~25250, 26215~ |
| 인증서 만들기 | 서버 간 TLS | `New-DevCertificate.ps1`이 `Cert:\CurrentUser\My`를 쓴다(Windows 전용) |
| 내부 키 | `MMORPG_INTERNAL_KEY`(실행마다 `Guid`로 만듦) | 스크립트가 자동 생성 |

여기서 두 번째와 다섯 번째가 중요하다. **단위 테스트와 구현 검사와 SQLite DB 계약 검사는 Linux에서도 돌 수 있도록 구조가 짜여 있지만, 종단 검사·DB 3종 래퍼·인증서 생성은 PowerShell 5.1과 Windows 도구에 묶여 있다.** 그래서 현실적인 CI 단계는 이렇게 나뉜다.

```mermaid
flowchart LR
  A["풀 리퀘스트마다<br/>(약 2분)"] --> A1["restore, build"]
  A1 --> A2["단위 테스트"]
  A2 --> A3["문서 링크"]
  A3 --> A4["구현 검사<br/>+ SQLite 계약<br/>(Redis 서비스 컨테이너)"]
  B["야간 또는 병합 뒤"] --> B1["DB 3종 계약<br/>MySQL, PostgreSQL"]
  B1 --> B2["종단 검사<br/>(서버 15개)"]
  B2 --> B3["Production-gap 검사"]
  C["주 1회 또는 릴리스 전"] --> C1["부하 소규모 + 벤치<br/>수치를 기록하고 추세 비교"]
```

- **풀 리퀘스트 관문(빠름).** `Run-Checks.ps1`이 이미 하는 일(약 104초)과 같다. 변경마다 붉은불이 켜지는 데 필요한 것은 Redis 한 개뿐이다. 29.4.2의 "검사 회귀"가 하루 뒤에야 고쳐진 일은 이 단계가 있었다면 그날 잡혔을 것이다(추측).
- **야간(중간).** DB 3종 계약과 종단 검사. 이 장이 실측한 종단 검사 시간은 서버 기동 24초 + 검사 189초이고 **PostgreSQL 계약은 이 장이 처음 읽었을 때 빨갰다**(지금은 고쳐져 통과). 야간 단계가 있었다면 30장 W1은 들어온 날 잡혔다.
- **주간·릴리스 전(느림).** 부하와 벤치. 숫자에 **합격선**이 없으므로 이전 측정과 **비교**해 크게 벗어나면 사람이 본다. 기준선 문서가 이 용도다.

그리고 이 저장소는 **의도적으로 이 설정 파일을 두지 않기로 했으므로**, 위 그림은 "필요해지면 그때 만든다"(`production-gap.md`)의 설계도일 뿐이다. 두지 않는 선택의 대가는 이미 본 것처럼 PostgreSQL 실패(지금은 고쳐짐)와 회귀 시험 부재다. 대가를 알고 고른 선택은 정당하지만, 그 대가를 **문서에 남기는 일**(이 장 35.7절)이 같이 가야 한다.

---

## 35.6 새 테스트를 쓰는 순서

위에서 본 것을 **쓰는 쪽의 순서**로 바꾼다. 새 규칙을 넣거나 결함을 고칠 때 이 순서로 묻는다.

```mermaid
flowchart TD
  A["고치거나 만든 것"] --> B["지우면 놓칠 실제 버그를<br/>한 문장으로 쓴다"]
  B --> C{"한 문장이<br/>구체적인가?"}
  C -->|아니오| X["테스트를 만들지 않는다<br/>(혹시 몰라서는 이유가 아니다)"]
  C -->|예| D{"이미 같은 버그를 잡는<br/>다른 테스트가 있는가?"}
  D -->|예| X
  D -->|아니오| E["계층을 고른다<br/>(35.2.4 흐름도)"]
  E --> F["가짜 시계·붙잡는 손잡이로<br/>순서를 고정한다"]
  F --> G["수정 전에 먼저 빨갛게 만든다"]
  G --> H["수정하고 녹색을 확인"]
  H --> I["변이: 수정한 줄을 되돌려<br/>정말 빨개지는지 본다"]
```

여섯 단계를 이 저장소의 사례로 풀면 다음과 같다.

1. **놓칠 버그를 한 문장으로.** 좋은 예: "퇴장이 진행 중인 저장을 기다리지 않고 낡은 버전으로 저장해 `VersionConflict`가 난다"(35.3.3). 나쁜 예: "Gateway 객체가 잘 만들어진다."
2. **중복 점검.** 29.8이 후보를 낼 때 "만들지 않을 것"을 따로 적은 이유다. 확률로만 잡히는 `RecordKill` 스트레스(T10)는 시험보다 구조 수정이 낫다.
3. **계층 선택.** 외부 의존이 없으면 단위다(35.2.4).
4. **순서 고정.** `FakeTimeProvider.Advance`와 `FakeDbWorkerHandler.HoldSaves` 같은 손잡이가 이미 있다. 새 손잡이가 필요하면 가짜에 **한 가지씩** 더한다(`FailSaveNumber`가 그렇게 자랐다).
5. **빨강 먼저.** 29.8이 말했듯 시험을 먼저 쓰면 "빨간불이 버그의 증거"가 되고 수정이 그것을 녹색으로 만든다. 이 장의 새 테스트(35.9절 실습 4)가 이 순서의 예다. 고치기 전 코드에서 **실제로 빨갰다.** 저장소는 이후 한도를 맞추면서 같은 규칙을 시험으로 넣었다(35.8.2).
6. **변이.** 수정한 줄을 일부러 되돌려서 테스트가 빨개지는지 본다. 35.9절 실습 2·3이 이 습관의 연습이다. 안 빨개지면 그 시험은 그 줄을 지키지 않는다.

한 가지 규율이 더 있다. AGENTS.md는 "기능 하나를 넣을 때는 … 검증을 함께 갖춘다"고 했는데, 29.9.4가 확인한 대로 **결함 수정에는 이 원칙이 잘 지켜지지 않았다**(다섯 건 중 네 건에 회귀 시험이 없다). 이 절의 순서가 결함 수정에도 적용되어야 같은 버그가 돌아오지 않는다. 이번 수정에서는 이동 한도(단위 1건), 파티 동시 가입(구현 검사), Redis 값 서명(구현 검사)에 시험이 같이 붙었고, PostgreSQL 식별자와 링크 송신 루프에는 붙지 않았다.

---

## 35.7 테스트 공백 총정리

7~32장을 쓰는 동안 장마다 "이 부분은 테스트가 없다"가 흩어졌다. 그것을 **영역별로 모아** 우선순위를 매긴다. 근거는 각 장의 본문과 `book/`의 검수 메모에서 모은 것이고, 이 장이 `tests/`를 읽어 다시 확인한 것만 "확인"이라고 적었다. **이 장은 테스트를 추가하지 않는다.** 제안만 한다(35.9절 실습 4의 복사본 시험 하나는 저장소 밖 연습이다). 표는 `b0c0135` 기준으로 만들었고, 그 뒤 저장소가 메운 칸(3번, 7번, 1번의 일부)은 **해소**로 표시했다.

**우선순위의 기준.** (1) 놓친 버그의 영향(돈, 사용자 접속 끊김, 데이터 유실), (2) 시험이 **싸고 결정적**인가, (3) "지우면 놓칠 버그"가 구체적인가. 셋이 다 높을수록 먼저다.

![검증 공백 지도: 영역 열네 개와 다섯 계층의 있음·일부·없음](../images/ch35-gap-map.svg)

위 그림은 영역별 전체 모습이고, 아래 표가 항목별 상세다. 번호는 우선순위 순이 아니라 영역 순이다.

| # | 영역 (출처) | 시험이 없는 것 | 놓칠 버그 | 우선순위 | 추가 방법(제안) | 층 |
| ---: | --- | --- | --- | :---: | --- | --- |
| 1 | 방언(30장 W1) | 각 저장소의 식별자 목록 **완전성**. PostgreSQL 계약 검사의 **정기 실행** (**일부 해소**: 실패하던 두 이름은 고쳐졌고 정기 실행은 예약 작업 스크립트(T1)로 더했다. 식별자 완전성 시험은 여전히 없다) | PostgreSQL에서만 퀘스트 완료 전체 실패(고치기 전에는 **실제로 실패 중**이었고 이 장도 재현) | **높음** | 저장소 SQL 문자열에서 식별자를 스캔해 목록과 비교하는 단위 시험, 또는 목록을 SQL에서 자동 추출. DB 3종 계약을 야간으로 | 단위 + 계약 |
| 2 | 거래(22장 약점 8, 29장 T1) | `TradeSession`·`ApplyTradeCommand`·`TradeAsync` 전체(처음 확인 당시 `tests/`에서 `TradeSession`을 부르는 파일 없음. 지금은 중복 정산 시험 한 건) | 정산 중 확정 재전송으로 중복 정산, 정산 실패 뒤 Field 골드 | **높음**(돈) | **일부 해소(T3)**: `FakeDbWorkerHandler`에 정산 손잡이를 더했고 `TradeSettlementTests`가 정산을 붙잡은 채 확정을 다시 보내 정산이 한 번인지 본다(`Settling` 가드를 지우면 3번 정산돼 빨개진다). 정산 실패 뒤 Field 골드는 C2 수정과 함께 | 단위 |
| 3 | 두 한도의 합성(13·26·29장, T9) | **해소**: Gateway 이동 한도를 30으로 낮추고 `SessionRateLimiterTests`에 `MoveInputRatePerSecond <= PlayerState.MaxInputsPerSecond` 시험이 들어왔다. 두 한도를 한 시계로 이어 붙인 동작 시험(실습 4)은 여전히 없다 | 정상 입력 폭주가 `MovementBlocked`로 영구 차단(고치기 전에는 **이 장이 시험을 써서 실제로 빨갰다**, 실습 4) | 해소 | `SessionRateLimiter` + `PlayerState.SetInput`을 한 시계로 | 단위 |
| 4 | 접속·해제 순서(24·29장, T6) | 해제 이벤트가 접속보다 먼저 와도 레지스트리가 비워지는가 | 유령 세션, 주인 없는 캐릭터 | **높음** | `ClientConnectionRegistry` 단위 시험. 수정(묘비, C12)이 먼저 필요하다. 지금 코드는 `Register`가 `Unregister` 뒤에 오면 닫힌 세션이 남으므로 시험을 먼저 넣으면 빨갛다 - 수정과 함께 넣는다(T3에서 못 한 것) | 단위 |
| 5 | 마이그레이션(30장 30.5.4) | 체크섬 위반(**해소(T3)**: `MigrationRunnerStepTests`에 끝까지 적용된 스크립트를 고치면 거절하는 시험과 줄 끝만 바뀌면 거짓 경보가 없는 시험을 더했다), 동시 실행, 제한기·영수증 정리·쓰기 게이트 | 이미 적용된 .sql을 고쳐도 모름, 두 프로세스가 같은 DB에 동시에 `--up` | **높음**(체크섬은 싸고 결정적) | 임시 SQLite로 적용 후 .sql을 바꿔 `--up`이 거절하는지. 동시 실행은 두 프로세스로 | 구현 검사 |
| 6 | 맵 전이(18장, 29장 T2·T4) | prepare·commit·activate, `TransferAsync` 가드, 갱신 경쟁 수정(b0c0135)과 오류 번짐 | 전이 중 연결 끊김, 한 Field의 오류가 다른 맵 접속자를 닫음 | **높음**(사용자 튕김) | 가짜 Field 서버 둘을 띄우는 구현 검사. 주입 지점이 없어 코드 수정이 먼저 | 구현 검사 |
| 7 | 파티(22장, 29장 T7) | **해소**: `PartyStore`가 비교 후 쓰기로 바뀌었고 구현 검사 `VerifyPartyConcurrentJoinAsync`가 실제 Redis에서 30라운드 x 3명을 동시에 가입시킨다 | 갱신 손실로 경험치 분배에서 조용히 빠짐 | 해소 | 실제 Redis에 `Task.WhenAll` 3명 | 구현 검사 |
| 8 | 저장 응답 유실(18·29장, T11) | 반영 후 실패 응답에서 Field가 버전을 따라잡는가 | 영구 `VersionConflict`로 이동 차단·진행 소실 | 높음 | **저장소에 들어갔다.** `FakeDbWorkerHandler.LoseResponseOfSaveNumber`(반영하고 실패로 답하는 손잡이)와 `FieldRuntimeSaveReplayTests` | 단위 |
| 9 | 입장 Lua(9장) | 티켓 소비·계정 lease Lua 스크립트 단독(종단 검사의 티켓 동시 소비가 **간접으로만** 지킨다) | 스크립트 수정 회귀 | 중간 | 구현 검사에서 실제 Redis에 같은 티켓 N회 동시 소비 | 구현 검사 |
| 10 | 세션 수명(11장 ⑮) | `_detached`·인계·대기열 판정(직접 단위 시험 없음) | 접속 점수 갱신 누락, 대기열이 정원을 넘김 | 중간 | 순수 판정 함수를 분리해야 시험 가능(주입 지점 부재) | 단위 |
| 11 | 클라이언트 예측·보정(15장) | 예측·보정·보간(연기 검사도 렌더링 쪽만) | 서버와 클라이언트 이동 식 어긋남 | 중간 | 클라이언트 로직을 렌더링에서 분리해 단위 | 단위 |
| 12 | AOI 건너뜀 경로(16장) | 느린 링크에서 송신을 건너뛰는 경로 | 건너뜀 뒤 복구 경로 없음 | 중간 | 가짜 링크로 건너뜀 후 다음 주기의 내용 확인 | 단위 |
| 13 | 전투→보상 이어붙임(19장 11번) | `AttackNpcAsync`·`OnPlayerDied`·`ReviveAsync`·`GrantKillRewardAsync`를 부르는 시험 | 사망·보상·부활 전이의 조립 오류 | 중간 | `FieldRuntimeFixture`에 보상 경로를 추가 | 단위 |
| 14 | 스킬 거절(20장 14번) | `ApplySkill` 거절 경로 | 거절 분기 회귀 | 낮음~중간 | 단위 | 단위 |
| 15 | 구매 도중 실패(21장) | 실패 주입 롤백 | 부분 구매 | 중간 | DB 계약에 실패 주입 변형 | DB 계약 |
| 16 | 틱 본문 예외(12장, 29.3.10) | `RunTick`에 try/catch가 없는 문제. 지금 시험은 커맨드 하나의 실패만(`FieldRuntimeResilienceTests`) | 틱 예외 한 번에 저장 없이 종료 | 중간 | 정책을 정한 뒤 단위 | 단위 |
| 17 | 큐·배압(26장, 29장 T13·T14) | `PacketDispatcher` 한도, `QueueMove` 거절, 게임 로그 폐기, `RedisProcessor`, 링크 송신(송신 루프는 고쳐졌으나 시험이 없다) | 송신 루프 침묵(고쳐짐), 버린 수 오집계 | 중간 | 단위(게임 로그), 구현 검사(송신) | 혼합 |
| 18 | 종료·취소(25장 W12) | drain·`Observe`·취소 분기(`ServiceDrain` 등. **일부 해소(T6)**: `ServiceDrainFailureTests`가 시한에 잘린 drain·저장 실패 표시·백그라운드 실패의 종료 코드를 본다) | 종료 중 부분 완료 | 중간 | 단위 | 단위 |
| 19 | 관측(32장) | `SharedObservability`(게임 로그·헬스·drain·로깅) 전체. **확인: `tests/`에 이 이름들을 쓰는 파일 0개** | 지표·로그가 거짓이어도 모름 | 중간 | 게임 로그 큐와 헬스 판정부터 단위 | 단위 |
| 20 | 확장(31장) | 디스커버리 발견·박동·`ScalingWatcher`·`WorldChannelProvider`. 지금 시험은 `ScalingAdvisor`·`FieldRouteTable`뿐 | 같은 채널 이중 주장이 정상 쪽을 지움 | 낮음~중간 | 구현 검사(실제 Redis) | 구현 검사 |
| 21 | 격리 수준(28장) | READ COMMITTED로 낮췄을 때 깨지는 것을 지키는 장치 | 보상·거래가 조용히 틀림 | 낮음~중간 | DB 계약에서 격리 수준을 바꾼 변형 | DB 계약 |
| 22 | epoch 효과 분리(27장, 29장 T8) | 같은 `OwnerId`·다른 epoch 저장 거절 - **해소(T5)**: DB 계약 검사에 같은 owner 재acquire 뒤 낡은 epoch 저장 거절을 더했고 SQL의 `OwnerEpoch` 조건을 지우면 실패하는 것을 확인했다 | `OwnerEpoch` 조건 약화를 못 봄(**이 장이 변이로 실측**) | 중간 | DB 계약에 같은 owner로 acquire 두 번 후 낡은 epoch 저장 | DB 계약 |
| 23 | **가짜의 충실도**(이 장) | `FakeDbWorkerHandler`가 진짜 `CharacterRepository`와 같은 계약을 지키는지 | 가짜 위에서 통과한 시험이 진짜에서 틀림 | 중간 | 같은 시나리오를 가짜와 진짜에 던지는 계약 시험 | 단위+계약 |
| 24 | **배선**(이 장) | `SetInput`→`AnomalyWatch.RecordInput`처럼 부품을 이은 줄 | 변이 생존(이 장 실측) | 낮음~중간 | 합성 시험 | 단위 |
| 25 | **검증의 자동 실행**(이 장, 29.9.1) | 어떤 검사도 매 변경마다 자동으로 돌지 않음. 커버리지 수집도 없음(`coverlet.collector`는 참조만) | 위 1번처럼 실패가 방치됨 | 높음 | 35.5.2의 단계형 CI | 운영 |

**먼저 메울 다섯 가지를 꼽는다면** 1(방언 목록, 터졌던 것은 고쳐졌고 완전성 시험이 남음), 5(체크섬, 싸고 결정적), 3(이 장이 짠 시험의 정신이 저장소에 들어왔다), 2(돈), 4(수정과 함께 한 번에 닫힘)였다. 이 가운데 3은 저장소가 메웠다. 이유는 모두 **싸고, 결정적이고, 놓칠 버그가 구체적**이다. 반대로 **만들지 않는 편이 나은 것**도 있다. 11번(클라이언트 예측)은 클라이언트 구조를 먼저 바꿔야 하는 큰 일이어서 시험만 얹을 수 없고, 20번은 "발견 로직이 단순해서 시험보다 읽기가 낫다"는 판단이 가능하다. 14번과 24번도 입력 차이로 케이스를 쪼개면 값이 급격히 떨어진다. **빈칸이 곧 해야 할 일은 아니다.** 지침의 질문("지우면 어떤 실제 버그를 놓칠까")을 빈칸에 거꾸로 던져서 답이 구체적인 것만 만든다.

---

## 35.8 단순화한 것, 못 한 것, 새로 찾은 약점, 상용과의 거리

### 35.8.1 학습용으로 단순화했거나 하지 못한 것

- **CI가 없다.** 의도적이다(`production-gap.md`). 대가는 35.4.3·35.7의 25번에 있다.
- **구현 검사가 직접 만든 하네스다.** 첫 실패에서 멈춘다. 통과 건수는 이제 센다(T6: 단계 `Steps=`와 DB 계약 `Assertions=`, 단계 수가 `ExpectedSteps`와 다르면 실패)(35.3.7). 새로 키울 때는 xunit으로 옮기는 것이 낫다.
- **가짜가 진짜보다 단순하고 둘을 비교하는 검사가 없다**(35.3.2, 35.3.5(d)).
- **커버리지를 재지 않는다.** `UnitTests.csproj`에 `coverlet.collector` 참조가 있지만, 이 장이 `tools/`·`docs/`·`README.md`에서 커버리지를 수집하거나 보고하는 곳을 찾지 못했다. 커버리지는 목적이 아니라는 지침과 일치하지만, 변이 실험처럼 **"이 줄을 지키는 시험이 있는가"를 묻는 도구**는 없다. 이 장의 실습이 손으로 한 일이다.
- **종단 검사는 서로 상태를 이어받는다.** 한 검사만 따로 돌리기 어렵다(35.3.9).
- **부하 시험은 합격선이 없고, 일상 검증에 들어 있지 않다.** 1,000명 20분은 25분이 걸려 `Invoke-ProductionGapChecks.ps1`에서도 일부러 뺐다. 마지막 재확인은 1채널 200명 짧은 실행이었다(기준선 9절). 부하 생성기는 서버와 같은 머신이고, 분산 생성기가 아니다.
- **DB 3종 검사는 Windows 경로와 `*.exe`에 묶여 있다**(35.5.2).
- **결함을 고칠 때 회귀 시험을 같이 넣는 규칙이 지켜지지 않았다**(29.9.1과 같음). 이번 수정에서는 일부(이동 한도, 파티 동시 가입, Redis 값 서명)에 시험이 붙었다.

### 35.8.2 이 장에서 새로 찾은 것

| # | 내용 | 확인 |
| ---: | --- | --- |
| 1 | **Gateway가 통과시킨 입력 폭주가 Field에서 이동 영구 차단으로 이어진다**를 시험으로 만들었더니 `b0c0135`의 코드에서 **실제로 빨갰다**. 매초 35건을 3초 보내면 `MovementBlocked == true`. Gateway 한도를 30으로 맞추면 같은 시험이 녹색이 된다. **저장소는 그 뒤 Gateway 기본값을 30으로 낮췄고**(`GatewayOptions.cs:93`) Field의 30을 `PlayerState.MaxInputsPerSecond`라는 이름 있는 상수로 바꿨으며, 두 값의 크기를 비교하는 단위 시험 한 건을 `SessionRateLimiterTests`에 넣었다. 지금은 통과한다 | 직접 실행(복사본), 고친 뒤는 코드 확인 |
| 2 | **`PlayerState.SetInput`에서 `Anomalies.RecordInput` 호출을 지워도 단위 192건(측정 당시)이 통과한다.** 부품은 시험하고 배선은 시험하지 않는다 | 직접 실행 |
| 3 | **writer 저장 SQL의 `OwnerEpoch` 조건만 지워도 DB 계약 검사(SQLite)가 통과했다**(T5로 막음: 같은 owner 재acquire 뒤 낡은 epoch 저장 검사를 더했다). `OwnerId`와 함께 지워야 실패한다. 방어가 겹쳐 시험이 한 겹의 약화를 못 본다(27장·T8의 지적을 변이로 실측) | 직접 실행(복사본) |
| 4 | **`FakeDbWorkerHandler`는 `OwnerEpoch`를 늘 1로 답하고 요청의 epoch·lease 시한을 보지 않았다.** 가짜 위에서는 그 규칙을 시험할 수 없는데 그 한계가 어디에도 적혀 있지 않았다 - **T4로 고침**: epoch·시한을 진짜처럼 다루고 남은 차이를 클래스 주석에 적었다 | 코드 읽기 |
| 5 | `FieldFixtures.Stats()`의 주석이 가리키는 `database/fixtures/combat.json`이 **저장소에 없다**(삭제됨) | 코드 읽기, 디렉터리 확인 |
| 6 | PostgreSQL 계약 검사가 이 장의 환경에서도 **같은 줄(`ContentExpansionContracts.cs:107`)에서 실패**했다(두 번 연속, 고치기 전). 콘솔에 `40001` 직렬화 실패 로그가 같이 찍혔으나 직접 원인인지는 추적하지 않았다. 저장소는 이후 식별자 두 개를 더해 고쳤고 세 엔진이 통과한다 | 직접 실행 |
| 7 | 8명·30초 부하 실행에서 **봇 1명이 맵 3으로 넘어갔다**(`map 1=7, map 3=1`). 부하 봇이 맵 1의 포털을 모르는 상태에서 `--spread 900`을 주면 기준선 문서의 "봇 전원이 같은 맵" 조건이 성립하지 않는다. **고침**: `LoadBot`이 `MapCatalog`의 포털 위치를 읽어 흩어질 자리와 걷는 방향에서 포털을 피한다(고친 뒤 부하 실행으로 다시 재지는 못했다) | 직접 실행 |
| 8 | `Invoke-EndToEndChecks.ps1`은 `Start-Servers.ps1`를 `-SkipChecks` 없이 부르므로 **구현 검사까지 다시 돈다.** 래퍼 하나가 사실상 `Run-Checks`+서버 15개+종단 검사다 | 코드 읽기 |
| 9 | `ForwardAllowlistTests`가 `ChannelChangeResponse` 누락을 정답으로 **고정**한다(18장이 짚은 것을 이 장이 테스트 코드 쪽에서 확인). **고침**: 목록에 `ChannelChangeResponse`를 더했다 | 코드 읽기 |
| 10 | `tests/`에서 `SharedObservability`·`GameLogClient`·`ServiceDrain`·`GameLogWriter`를 쓰는 파일이 **0개**(32장의 "사실상 없음"을 확정) | 직접 확인 |
| 11 | 구현 검사 전체(약 88초)가 **종료 코드 0이지만 통과 건수를 세지 않아** 조용히 건너뛴 검사가 있어도 알 수 없었다 - **T6으로 고침**: 단계마다 통과를 세고 기대 건수와 다르면 실패한다 | 코드 읽기 |
| 12 | `LinkFrameBenchmark`는 세 방식을 재는데 `scale-out.md` 4.3절 표는 두 방식뿐 | 코드와 문서 비교 |

### 35.8.3 문서와 코드가 어긋나는 곳

앞 장들이 이미 찾은 것(PostgreSQL 검증 서술 등)은 다시 쓰지 않고, 이 장에서 새로 본 것만 적는다.

- **`docs/scale-out.md` 6절은 "단위 111개"라고 적었다.** 현재 193건이다(이 장의 측정 당시 192건). 낡은 숫자다.
- **`tools/local/Run-Checks.ps1:41`의 주석**("Redis(127.0.0.1:6379)가 떠 있어야 한다")는 **`MMORPG_REDIS`를 따르는 코드와 어긋난다**(`LocalRedis.cs`). 코드가 맞다.
- **`docs/usage.md`**의 "`Invoke-DatabaseProviderChecks.ps1`은 SQLite·MySQL·PostgreSQL의 공통 저장 계약을 검증한다"는 `b0c0135`에서 PostgreSQL에 대해 참이 아니었다(28·30장이 이미 지적, 이 장이 세 번째로 재현). 식별자를 고친 지금은 참이다.
- **`docs/scale-out.md` 4.3절의 벤치 표**는 코드의 벤치 메서드 수(셋)와 다르다.

### 35.8.4 상용과의 거리

아래는 일반적으로 알려진 기법이다. 이 장에서 이 도구들을 실행하거나 현재 버전을 확인하지 않았다. 이 저장소와의 거리만 읽는다.

| 기법 | 하는 일 | 이 저장소와의 거리 |
| --- | --- | --- |
| **CI/CD 게이트** | 변경마다 빌드·테스트를 자동 실행하고 실패하면 병합을 막는다. 단계를 나눠(빠름/야간/주간) 돌린다 | **없다**(의도적). `Run-Checks.ps1`이 이미 약 104초의 관문 모양이어서 파이프라인으로 옮기기는 쉽다. 35.5.2의 단계형이 설계도다 |
| **카오스 테스트** | 운영과 같은 환경에서 프로세스를 죽이고 지연·손실을 주입한다 | `Invoke-FailureRecoveryChecks.ps1`이 **정해진 시나리오**로 한다(29.9.5와 같음). 무작위·운영 환경은 없다 |
| **섀도 트래픽** | 운영 요청을 복제해 새 버전에 흘려 응답을 비교하고 사용자에게는 보이지 않는다 | 없다. 이 서버는 상태 있는 TCP 세션이라 복제가 어렵고, 비교할 "정답"(게임 상태)을 만들기 어렵다. 가까운 것은 **입력 기록 재생**인데 입력 로그가 없다(29.9.5) |
| **카나리 분석** | 새 버전을 일부에게만 열고 오류율·지연 같은 지표를 기존 버전과 자동 비교해 승격·롤백을 정한다 | 없다. 지표(`/metrics`)와 Gateway 무중단 교체(`Invoke-GatewayHandoverCheck.ps1`)라는 재료는 있으나 **판정을 자동으로 하는 장치와 알림 규칙**이 없다(32장) |
| **계약 테스트** | 서비스 사이의 요청·응답 모양을 양쪽이 같은 계약으로 시험한다 | 부분적. DB는 3종 계약 검사가 있고 프로토콜은 `ProtocolCompatibilityTests`·`ForwardAllowlistTests`가 있다. 서버 사이 HTTP 계약은 종단 검사가 간접으로 지킨다 |
| **변이 테스트 도구** | 코드를 자동으로 바꿔 가며 테스트가 잡는지 점수를 낸다(.NET에는 Stryker.NET이 알려져 있다) | 없다. 이 장은 **손으로** 일곱 번 했다. 자동화하면 35.7의 24번 같은 빈칸을 체계적으로 찾는다 |
| **플레이크 격리** | 가끔 실패하는 테스트를 자동으로 가려내 별도로 돌린다 | 없다. 이 저장소는 테스트가 193건이고 실패 이력이 문서에 없다 |
| **분산 부하 생성기** | 여러 머신에서 부하를 걸어 클라이언트 병목을 없앤다 | 없다. `Invoke-LoadTest.ps1`이 같은 머신의 한계를 **신고**하는 데 그친다 |

---

## 35.9 직접 해 보기

표시: **[직접 실행]**은 이 장을 쓰면서 실제로 돌려 본 것이고, **[도출]**은 코드에서 기대값을 끌어낸 것이다(실행하지 않았다). 시간은 2026-10-22 한 머신(20논리 코어)에서 한 번씩 잰 값이라 자릿수로만 읽는다. 모든 실험은 **저장소 복사본**에서 했고 저장소의 `tests/`와 소스는 한 줄도 고치지 않았다.

### 실습 0. 준비: 복사본 만들기 [직접 실행]

```powershell
# 임의의 작업 폴더에 저장소를 복사한다(.git, 책, 로컬 데이터, 빌드 산출물은 뺀다). data/ 는 맵 자료 때문에 필요하다.
$work = "C:\work\ch35"
robocopy <저장소 루트> "$work\repo" /E /XD .git book .local-data artifacts logs bin obj node_modules
cd "$work\repo"
dotnet build tests/UnitTests/UnitTests.csproj
```

복사본의 크기는 약 15MB다(`data/`와 소스뿐이다). 이후 실습의 변이·새 테스트는 모두 이 복사본에서만 한다.

### 실습 1. 단위 테스트 전체를 돌리고 시간을 잰다 [직접 실행]

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --no-build
dotnet test tests/UnitTests/UnitTests.csproj --no-build --list-tests    # 케이스 수 확인
```

| 측정 | 값 |
| --- | --- |
| 통과 / 실패 | 192 / 0 (측정 당시. 저장소가 이동 한도 시험 한 건을 더해 지금은 193건) |
| xunit이 보고한 기간(여섯 번) | 641~983ms |
| `dotnet test`의 벽시계(호스트 기동 포함, 세 번) | 2.70~3.68초 |
| 개별 테스트 시간의 합(trx 기준) | 약 4.24초(병렬이므로 기간보다 크다) |
| 가장 느린 테스트 | `DbOperationProcessorTests.저장_레인이_가득_차도_입장_레인은_즉시_처리한다` 약 226ms |
| 그다음 | `EquipmentAbundanceTests`(`Weapon`, 36) 209ms, `FieldRuntimeLeaveTests` 첫 테스트 208ms |

**확인할 것.** 호스트 기동을 빼면 1초 안쪽이다. 빌드 12초, 문서 링크 0.3초까지 합친 `Run-Checks.ps1`의 앞쪽 절반이 **변경마다 돌릴 만한 속도**라는 것이 이 숫자의 뜻이다.

### 실습 2. 단위 테스트를 일부러 깨뜨린다: 변이 네 건 [직접 실행]

아래 임시 스크립트(저장소 밖)는 **파일 안의 문자열 하나를 바꾸고, 검사를 돌리고, 반드시 원래대로 되돌린다.** `try/finally`가 되돌림을 보장하고 실험은 복사본에서만 한다.

```powershell
param([string]$Repo)

# 파일 안의 문자열 하나를 바꾸고, 검사를 돌리고, 반드시 원래대로 되돌린다.
function Mutate($file, $old, $new, $label) {
    $path = Join-Path $Repo $file
    $original = [IO.File]::ReadAllText($path)
    if (-not $original.Contains($old)) { "NOT FOUND: $label"; return }
    [IO.File]::WriteAllText($path, $original.Replace($old, $new))
    try {
        "=== $label"
        $out = dotnet test (Join-Path $Repo "tests/UnitTests/UnitTests.csproj") -nologo 2>&1
        $out | Select-String -Pattern '^\s+(실패|Failed) ' | ForEach-Object { $_.Line.Trim() }
        $out | Select-String -Pattern '(통과!|실패!|Passed!|Failed!)' | ForEach-Object { $_.Line.Trim() }
    }
    finally { [IO.File]::WriteAllText($path, $original) }
}

function MutateDb($file, $old, $new, $label) {
    $path = Join-Path $Repo $file
    $original = [IO.File]::ReadAllText($path)
    if (-not $original.Contains($old)) { "NOT FOUND: $label"; return }
    [IO.File]::WriteAllText($path, $original.Replace($old, $new))
    try {
        "=== $label"
        dotnet build (Join-Path $Repo "tests/ImplementationChecks/ImplementationChecks.csproj") -v:q -nologo 2>&1 | Select-String 'error' | Select-Object -First 3
        $out = dotnet (Join-Path $Repo "tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll") --provider Sqlite --database-only 2>&1
        "exit $LASTEXITCODE"
        $out | Select-String -Pattern 'Unhandled exception|passed' | Select-Object -First 2 | ForEach-Object { $_.Line.Trim() }
    }
    finally { [IO.File]::WriteAllText($path, $original) }
}

$player = 'FieldServer\World\PlayerState.cs'
Mutate $player 'input.Sequence <= LastInputSequence' 'input.Sequence < LastInputSequence' 'M1 순번 비교 <= 를 < 로'
Mutate $player '>= InputWindow) { _inputWindowStart' '> InputWindow) { _inputWindowStart' 'M3 창 경계 >= 를 > 로'
Mutate 'FieldServer\World\FieldRuntime.cs' 'progress since the last periodic save is lost.", player.Admission.CharacterId);' 'progress since the last periodic save is lost.", player.Admission.CharacterId); return false;' 'M2 마지막 저장이 실패하면 반납하지 않음'
Mutate $player '        Anomalies.RecordInput(timestamp);' '' 'M4 RecordInput 호출 제거'

$save = 'WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now'
$repository = 'DBWorkerServer\CharacterRepository.cs'
MutateDb $repository $save 'WHERE CharacterId=@id AND OwnerId=@owner AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now' 'M5 저장 SQL에서 OwnerEpoch 조건 제거'
MutateDb $repository $save 'WHERE CharacterId=@id AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now' 'M6 저장 SQL에서 OwnerId와 OwnerEpoch 조건 제거'
MutateDb $repository $save 'WHERE CharacterId=@id' 'M7 저장 SQL의 조건을 전부 제거'
```
*이 장이 실행한 임시 코드(저장소 밖): `Mutate.ps1` 전체*

단위 쪽 네 건의 결과다.

| 변이 | 빨개진 테스트 | 의미 |
| --- | --- | --- |
| M1 `Sequence <= Last` → `<` | `PlayerInputTests.SetInput_순번이_커져야_받는다` **하나** | 같은 순번 재전송을 받아 버린다 |
| M3 `>= InputWindow` → `>` | `PlayerInputTests.SetInput_1초가_지나면_횟수가_초기화된다` **하나** | 창이 정확히 1초에 열리는 경계 |
| M2 마지막 저장 실패 뒤 `return false` | `FieldRuntimeLeaveTests.마지막_저장이_실패해도_lease를_반납한다` **하나** | 실패하면 반납 안 하는 회귀 |
| M4 `Anomalies.RecordInput` 호출 제거 | **없음. 192건(측정 당시) 모두 통과** | 배선을 지키는 시험이 없다 |

**확인할 것.** 한 글자 변이마다 **정확히 한 테스트**가 빨개지는 것은 이 테스트들이 겹침 없이 경계를 하나씩 맡았다는 증거다. 반대로 M4처럼 아무도 안 빨개지는 변이는 그 줄이 시험 밖에 있다는 뜻이다. 네 번째 변이에서 **살아남은 코드 줄이 무엇을 하는가**(이상 탐지의 입력 기록)를 묻는 것이 이 실험의 목적이다. 이 줄을 지우면 이상 탐지가 입력 간격을 영영 못 본다. 그런데 어떤 시험도 알려 주지 않는다.

### 실습 3. DB 계약 검사(SQLite)를 돌리고 방어를 깨뜨린다 [직접 실행]

```powershell
dotnet build tests/ImplementationChecks/ImplementationChecks.csproj
dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll --provider Sqlite --database-only
```

| 측정 | 값 |
| --- | --- |
| 출력 마지막 줄 | `DB03 all except Redis contract checks passed for Sqlite.` |
| 종료 코드 / 시간 | 0 / 8.7~9.8초(벽시계, 네 번) |

이어서 같은 스크립트의 후반(`MutateDb`)이 저장 SQL의 `WHERE`를 깨뜨린다. 결과는 35.3.8절의 표(M5 통과, M6·M7 `writer lease: stale writer save was accepted.`로 실패)와 같다. **확인할 것.** M5가 **통과**하는 것을 본 뒤, 시나리오가 `OwnerId`와 `OwnerEpoch`를 같이 바꾸기 때문이라는 설명을 코드(`VerifyWriterAndReplayAsync`의 `db03:replacement`)에서 직접 찾아 본다.

### 실습 4. 새 단위 테스트 하나를 복사본에서 쓴다 [직접 실행, 고치기 전 코드에서 빨강]

29.8의 T9(두 한도의 합성)를 실제로 쓴다. 이 테스트는 **`b0c0135`의 코드에서 실패해야** 하고 그것이 버그의 증거였다. (저장소는 그 뒤 이 불일치를 고쳤다. 아래 결과는 고치기 전 코드에서 얻은 것이고, 끝의 "고친 뒤" 문단이 지금의 모습이다.) 파일은 복사본의 `tests/UnitTests/`에 두는 것으로 가정하고, 이 장의 임시 파일이다(저장소에는 넣지 않았다).

```csharp
using GatewayServer;
using GatewayServer.Networking;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// Gateway가 통과시킨 이동 입력은 Field도 받아야 한다. 두 한도(Gateway 초당 40, Field 초당 30)를
/// 같은 시계로 이어 붙여, 한 부품씩 통과하는 시험이 못 보는 어긋남을 본다.
/// </summary>
public class LimiterContractTests
{
    [Fact]
    public void Gateway가_통과시킨_입력_폭주가_Field의_이동_차단으로_이어지지_않는다()
    {
        var time = new FakeTimeProvider();
        var limiter = new SessionRateLimiter(Options.Create(new GatewayOptions()), time, new GatewayMetrics(), NullLogger<SessionRateLimiter>.Instance);
        var player = FieldFixtures.Player(time);
        uint sequence = 1;

        // 매초 35건을 한꺼번에 보낸다. Gateway 한도 40 안이다.
        for (var second = 0; second < 3; second++)
        {
            for (var i = 0; i < 35; i++)
            {
                if (!limiter.Allow("s", (ushort)PacketId.MoveInput)) continue;
                player.SetInput(new MoveInput { Sequence = sequence++, DirectionX = 1 }, time.GetTimestamp());
            }
            time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.False(player.MovementBlocked);
    }
}
```
*이 장이 실행한 임시 코드(저장소 밖): `LimiterContractTests.cs` 전체*

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~LimiterContract"
```

결과다.

```text
실패 UnitTests.LimiterContractTests.Gateway가_통과시킨_입력_폭주가_Field의_이동_차단으로_이어지지_않는다 [47 ms]
   Assert.False() Failure
   Expected: False
   Actual:   True
실패!  - 실패:     1, 통과:     0
```

테스트가 (고치기 전 코드에서) **빨갛다.** Gateway의 이동 한도(초당 40)가 통과시킨 35건/초를 Field의 `SetInput`(초당 30)이 초과분 5건씩 거절하며 위반을 쌓아 3초 만에 `MovementBlocked`가 된다. 13장·26장·29장이 코드로 예고한 어긋남을 **테스트 한 건이 증명**한 것이다. 이어서 같은 테스트의 한 줄을 `new GatewayOptions { MoveInputRatePerSecond = 30 }`로 바꿔 보면 **녹색**이 됐다(직접 실행). 즉 이 테스트는 "하위 한도 ≥ 상위 한도"라는 규칙 하나를 지킨다. 지침의 질문에 답하면 지우면 놓치는 것이 구체적이다(정상 폭주 입력이 영구 차단). 이 장은 이 테스트를 **저장소에 넣지 않았다.** 저장소의 `tests/`를 고치지 않는다는 이 장의 범위 때문이고, 넣으려면 먼저 한도를 어떻게 맞출지(Gateway를 낮출지 Field를 올릴지)를 정해야 하는 **제품 결정**이 앞선다.

**고친 뒤.** 저장소가 그 결정을 "Gateway를 30으로 낮춘다"로 내렸다. `GatewayOptions.MoveInputRatePerSecond` 기본값이 30이 되었고, Field의 상수는 `PlayerState.MaxInputsPerSecond = 30`이 되어 `SetInput`이 쓴다. 그리고 `SessionRateLimiterTests`에 `Gateway_이동_한도는_Field_입력_한도를_넘지_않는다`가 들어왔다. 이 시험은 위 임시 시험과 모양이 다르다. 두 한도를 한 시계로 이어 붙여 입력을 흘려 보내는 대신 `new GatewayOptions().MoveInputRatePerSecond <= PlayerState.MaxInputsPerSecond`라는 **부등식 하나**를 본다. 훨씬 싸고, 어느 한쪽 숫자를 어긋나게 바꾸면 빨개진다. 반대로 창의 모양(토큰 버킷 대 고정 창)이 달라서 생기는 어긋남은 보지 못한다. 위 임시 시험을 지금의 코드에 그대로 얹으면 Gateway가 초당 30건만 통과시키므로 녹색이 될 것이다(35.8.2 1번에서 "Gateway를 30으로 낮추면 녹색"이라고 한 실험과 같다. 고친 코드로 다시 돌리지는 않았다).

### 실습 5. 구현 검사 전체와 `Run-Checks.ps1` [직접 실행]

Redis가 필요하다. 이 장은 WSL 안에 별도 포트(6397)로 띄웠다(다른 포트 아무거나 괜찮다. 6379의 기본 인스턴스가 인증을 요구하면 쓸 수 없다).

```powershell
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port 6397 --bind 0.0.0.0 --save '' --appendonly no --daemonize yes"
$env:MMORPG_REDIS = "127.0.0.1:6397"
dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll
.\tools\local\Run-Checks.ps1
# 끝나면: wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6397 shutdown nosave"
```

| 측정 | 값 |
| --- | --- |
| 구현 검사 전체 | 종료 코드 0, 약 87.7초 |
| `Run-Checks.ps1` 전체(복원 포함) | 종료 코드 0, 약 104초. 경고 0·오류 0, 단위 192건 통과(측정 당시), `Document links passed (35 files).` |

**확인할 것.** 구현 검사는 이제 통과한 단계 수를 마지막 줄 `SharedPersistence SQLite probe passed. Steps=N`에 찍는다(35.3.7, T6). 이 장의 실행 당시에는 종료 코드 0과 `SharedPersistence SQLite probe passed.`가 전부였다.

### 실습 6. 종단 검사를 한 번 돌린다 [직접 실행]

**먼저 포트를 점검한다.** 이 저장소의 종단 검사는 고정 포트(25211~25250, 26215~)를 쓰므로, 다른 서버가 떠 있으면 충돌한다. 이 장은 시작 전에 listen 중인 해당 포트 수를 세어 **0**임을 확인했다.

```powershell
Get-NetTCPConnection -State Listen | Where-Object { ($_.LocalPort -ge 25200 -and $_.LocalPort -le 25300) -or ($_.LocalPort -ge 26200 -and $_.LocalPort -le 26300) } | Measure-Object
```

아래 스크립트가 **`Invoke-EndToEndChecks.ps1`과 같은 일을, 구현 검사 중복 없이** 한다(35.3.9의 세 번째 설명). 서버를 띄우고, 시나리오를 돌리고, `-StrictDrain`으로 내린다.

```powershell
$ErrorActionPreference = "Stop"
Set-Location "C:\Users\heungbae\AppData\Local\Temp\claude\C--github-edu-HandsOn-CSharp-MMORPG\9c3a6c45-5cc8-4940-9a92-2a132c9beacd\scratchpad\ch35\repo"
$env:MMORPG_REDIS = "127.0.0.1:6397"
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
$started = $false
try {
    $t0 = Get-Date
    & .\tools\local\Start-Servers.ps1 -SkipChecks
    $started = $true
    "startup {0:N1}s" -f ((Get-Date) - $t0).TotalSeconds
    $keys = & .\tools\local\Get-InternalKeyEnvironment.ps1 -BaseKey $env:MMORPG_INTERNAL_KEY
    $env:MMORPG_OPS_KEY = $keys["Ops__ApiKey"]
    $env:MMORPG_OPS_INTERNAL_KEY = $keys["DBWorker__InternalKeys__ops"]
    $t1 = Get-Date
    dotnet tests\EndToEndChecks\bin\Debug\net10.0\EndToEndChecks.dll --gateway-thumbprint $env:MMORPG_GATEWAY_THUMBPRINT --login-thumbprint $env:MMORPG_LOGIN_THUMBPRINT --log-db (Join-Path (Get-Location) ".local-data\sqlite\log.db")
    "E2E exit $LASTEXITCODE  {0:N1}s" -f ((Get-Date) - $t1).TotalSeconds
}
finally {
    if ($started) { & .\tools\local\Stop-Servers.ps1 -StrictDrain; "stop exit $LASTEXITCODE" }
}
```
*이 장이 실행한 임시 코드(저장소 밖): `run-e2e.ps1` 전체*

| 측정 | 값 |
| --- | --- |
| 서버 15개 기동(`Start-Servers.ps1 -SkipChecks`) | 24.0초 |
| 종단 검사 | 종료 코드 0, 189.2초. 마지막 줄 `Local HTTP, world isolation, multi-Gateway admission, and normal leave checks passed.` |
| `Stop-Servers.ps1 -StrictDrain` | 15개 모두 `drained and exited`, `Stopped 0 recorded local server processes.`, 종료 코드 0 |
| 끝난 뒤 25200~25300·26200~26300대 listen 포트 | 0개 |

**확인할 것.** 중간에 나온 줄(`Ops tool checks passed`, `Chat, party, friend/guild, shop, trade, quest, and ranking checks passed.`, `Channel selection check passed`, `In-game channel change check passed (1 -> 2).`, `Session resume check passed.`, `Portal transfer and Map 2 re-entry check passed`)을 `Program.cs` 위쪽의 `Verify*` 호출 순서(35.3.9)와 대응해 본다. 그리고 **종료 시 프로세스가 하나도 강제 종료되지 않았다**는 것을 확인한다. 이 결과는 33장의 정상 종료 약속을 매번 시험한다는 뜻이다. `Invoke-EndToEndChecks.ps1` 전체(구현 검사 포함)나 `Invoke-FailureRecoveryChecks.ps1`·`Invoke-ProductionGapChecks.ps1`·`Invoke-MultiWorldChecks.ps1`은 **실행하지 않았다**.

### 실습 7. 부하 시험을 소규모로 한 번 [직접 실행]

대규모 부하는 하지 않았다. 봇 8명, 램프 5초, 측정 30초다. 같은 방식으로 서버를 띄우고 `LoadClient`를 돌린 뒤 내린다.

```powershell
$ErrorActionPreference = "Stop"
Set-Location "C:\Users\heungbae\AppData\Local\Temp\claude\C--github-edu-HandsOn-CSharp-MMORPG\9c3a6c45-5cc8-4940-9a92-2a132c9beacd\scratchpad\ch35\repo"
$env:MMORPG_REDIS = "127.0.0.1:6397"
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
$started = $false
try {
    & .\tools\local\Start-Servers.ps1 -SkipChecks
    $started = $true
    $t1 = Get-Date
    dotnet tests\LoadClient\bin\Debug\net10.0\LoadClient.dll --bots 8 --duration 30 --ramp 5 --spread 900 --gateway-thumbprint $env:MMORPG_GATEWAY_THUMBPRINT --login-thumbprint $env:MMORPG_LOGIN_THUMBPRINT --output ..\load-8.json
    "load exit $LASTEXITCODE  {0:N1}s" -f ((Get-Date) - $t1).TotalSeconds
}
finally {
    if ($started) { & .\tools\local\Stop-Servers.ps1 -StrictDrain; "stop exit $LASTEXITCODE" }
}
```
*이 장이 실행한 임시 코드(저장소 밖): `run-load.ps1` 전체*

결과는 35.3.10절의 출력 블록과 같다(입장 8/8, 끊김 0, 이동 RTT p50 111.38ms / p95 158.63ms, 표본 2,879개, `map 1=7, map 3=1`). 봇 1명이 맵 3에 간 것이 눈에 띈다. **확인할 것.** (1) `p50`이 기준선 문서의 1,000명 값과 거의 같은 이유를 구조(틱+시야 주기)로 설명해 본다. (2) 이 숫자로 **무엇을 말할 수 없는가**를 적는다(서버의 한계, 큐 포화). (3) `--spread 0`으로 다시 하면 맵 분포가 어떻게 되는지 예상해 본다(16장의 메모를 근거로 도출. 실행하지 않았다).

### 실습 8. PostgreSQL에서 DB 계약 검사 [직접 실행, 고치기 전에는 실패]

이 실습은 `b0c0135`의 코드에서 한 것이다. 저장소는 그 뒤 식별자를 고쳐서 지금은 같은 명령이 통과해야 한다(저장소 쪽 검증 기록이며 이 장은 다시 돌리지 않았다). 아래는 고치기 전의 결과다. PostgreSQL 무설치판을 **임의 포트(6396)**로 따로 띄우고 논리 DB 다섯 개를 만든 뒤 같은 검사를 돌린다. 실행한 명령을 줄여 적었다.

```powershell
$bin = "<PostgreSQL 무설치판>\pgsql\bin"
& "$bin\initdb.exe" --pgdata=$data --username=postgres --auth=trust --encoding=UTF8 --locale=C
# pg_ctl start 를 쉘에서 직접 부르면 쉘이 끝나지 않을 수 있다(30장). 별도 프로세스로 띄우고 포트를 기다린다.
foreach ($n in 'account','master','game1','game2','log') { & "$bin\createdb.exe" --host=127.0.0.1 --port=6396 --username=postgres "c35_$n" }
$p = "Host=127.0.0.1;Port=6396;Username=postgres;Password=;SSL Mode=Disable;Database="
$env:MMORPG_DB03_POSTGRESQL_ACCOUNT = $p + "c35_account"   # MASTER, GAME1, GAME2, LOG도 같은 방식, 같은 호출 안에서
dotnet tests/ImplementationChecks/bin/Debug/net10.0/ImplementationChecks.dll --provider PostgreSql --database-only
& "$bin\pg_ctl.exe" stop --pgdata=$data -m fast --wait    # 끝나면 직접 내린다
```

```text
Unhandled exception. System.InvalidOperationException: Full bag lost protected boss reward.
```

두 번 연속 같은 줄에서 실패했고(약 12.8초), 같은 환경의 SQLite는 통과했다(실습 3). 콘솔에는 `40001: could not serialize access due to concurrent update`도 찍혔다. **확인할 것.** `ContentExpansionContracts.cs:107`을 열어 이 검사가 무엇을 기대했는지(`QuestResult.InventoryFull`) 읽는다. 그리고 30장 30.5.2절 W1과 비교한다. 지금의 코드로 같은 명령을 돌려 통과하는지 확인해 보는 것도 좋은 연습이다. 이 장은 MySQL은 돌리지 않았다(30장이 통과를 확인했다).

### 실습 9. 벤치마크를 한 번 [직접 실행]

```powershell
dotnet build tests/Benchmarks/Benchmarks.csproj -c Release
dotnet run -c Release --no-build --project tests/Benchmarks -- --filter "*Quoter*" --job short
```

결과는 35.3.11절의 표다(고치기 전 101.5µs·275,328 B, 지금 74.8ns·24 B). 짧은 설정이라 약 47초 걸렸다. **확인할 것.** 할당량이 문서와 바이트까지 같은 이유(결정적)와 시간이 약간 다른 이유(머신)를 구분해 설명해 본다. `LinkFrameBenchmark`와 기본 설정(몇 분)은 돌리지 않았다.

### 실습 10. 클라이언트 연기 검사 [직접 실행]

```powershell
dotnet build TestClient/TestClient.csproj
$env:MMORPG_CLIENT_SAVE_PATH = "<격리된 임시 경로>\client-save.json"
.\TestClient\bin\Debug\TestClient.exe --client-only-smoke
```

```text
Visual state: hair, facing, attack/cast/hit and duplicate suppression passed.
ClientOnly save, IME window, all slots and expanded variants 24/36 smoke check passed.
```

`MMORPG_CLIENT_SAVE_PATH`를 **지정하지 않으면** 검사가 시작을 거부한다(35.3.12). 이 장은 종료 코드를 읽지 못했고 두 줄 출력으로 통과를 판단했다.

### 아직 실행하지 않은 것 (기대값 [도출])

- **MySQL 계약 검사**: 30장이 통과를 확인했다. `Invoke-DatabaseProviderChecks.ps1` 전체를 돌리면 먼저 `Run-Checks.ps1`(약 104초)을 돌고, MySQL을 띄워 통과한 뒤 고치기 전에는 PostgreSQL이 위 줄에서 실패해 스크립트 전체가 `PostgreSQL DB03 contract checks failed.`로 끝날 것이었다(코드에서 도출, 실행하지 않았다). 식별자를 고친 지금은 세 엔진이 통과해야 한다.
- **`Invoke-FailureRecoveryChecks.ps1`·`Invoke-ProductionGapChecks.ps1`**: 서버를 여러 번 죽이고 다시 띄운다. 각각 수 분이 걸린다고 도출된다. 실행하지 않았다.
- **1,000명·20분 부하**: 25분. 하지 않았다.

### 끝낸 뒤

이 장은 띄운 프로세스를 모두 직접 내렸다. 종단·부하 서버는 `-StrictDrain`으로, PostgreSQL은 `pg_ctl stop -m fast`로, Redis는 WSL에서 `redis-cli -p 6397 shutdown nosave`로 내렸다. 포트를 쓰고 있는 프로세스가 **내가 띄운 것인지** 확인한 뒤 종료한다. 이 머신의 6390~6392 포트는 다른 작업이 쓰고 있었으므로 건드리지 않았다.

### 도전 과제

1. **T9의 동작 시험을 저장소에 넣어라.** 한도는 저장소가 Gateway 40→30으로 맞췄고 크기 비교 시험도 있다. 그 위에 실습 4처럼 두 한도를 한 시계로 이어 붙인 시험을 넣고, `GatewayOptions` 기본값을 40으로 되돌리는 변이로 두 시험이 모두 빨개지는지 확인한다. 부등식 시험이 못 보는 창의 모양 차이를 동작 시험이 보는지 따져 본다.
2. **M4를 닫아라.** `SetInput`과 `AnomalyWatch`를 이은 합성 시험을 쓰고, `RecordInput` 호출을 지웠을 때 빨개지는지 변이로 확인한다. 이 시험이 "지우면 놓칠 버그"에 구체적으로 답하는지 먼저 자문한다.
3. **M5를 닫아라.** DB 계약 검사에 "같은 `OwnerId`로 acquire를 두 번 한 뒤 낡은 epoch의 저장이 거절되는가"를 더하고, M5(epoch 조건 제거)에서 **이번에는 실패하는지** 확인한다.
4. **30장 W1을 시험으로 막아라.** 저장소의 모든 Repository가 넘기는 식별자 목록과 SQL 문자열을 스캔해 목록에 없는 식별자를 찾는 단위 테스트를 쓰고, `QuestRepository`의 목록에서 `LevelExp`를 일부러 뺐을 때 빨개지는지 본다. 이 테스트가 **어떤 실제 버그를 잡는가**를 먼저 적는다.
5. **가짜의 충실도를 시험하라.** `FakeDbWorkerHandler`와 실제 `CharacterRepository`(SQLite)에 같은 시나리오(`acquire`, `save`, 낡은 저장)를 던지는 시험을 쓰고 결과가 같은지 비교한다. 다르면 가짜를 고친다.
6. **구현 검사에 요약을 더하라.** `Program.cs`의 각 `Verify*`를 이름과 함께 감싸 통과 목록을 출력하고 첫 실패에서 멈추지 않게 한다. 이 변경이 YAGNI에 맞는지, 아니면 xunit으로 옮기는 편이 나은지 이유와 함께 적는다.
7. **단계형 CI의 첫 단계를 설계하라.** 35.5.2의 첫 단계(풀 리퀘스트마다)를 YAML 없이 먼저 **무엇을 어떤 순서로 돌리고 어떤 환경변수가 필요한가**의 목록으로 적는다. 저장소가 CI를 두지 않기로 했으므로 설정 파일은 만들지 않는다.

---

## 35.10 정리와 다음 장 연결

이 장이 한 일을 한 줄씩 줄인다.

- **검증은 다섯 계층이고, 계층마다 입력과 비용이 다르다.** 단위(0.7초, 환경 없음), 구현 검사(약 88초, Redis), DB 계약(약 9초, 엔진별), 종단(기동 24초 + 189초, 서버 15개), 부하·벤치(합격선 없음).
- **철학은 "지우면 어떤 실제 버그를 놓칠까?"다.** 이 질문으로 좋은 테스트(경계를 하나씩 맡은 `PlayerInputTests`, 순서를 고정한 `FieldRuntimeLeaveTests`)와 값이 낮은 테스트(`null!` 여덟 개의 생성 시험, 라이브러리를 재확인하는 왕복)를 가려냈다.
- **통과는 방어가 살아 있다는 뜻이 아니다.** 변이 실험 일곱 건 가운데 둘(`RecordInput` 제거, `OwnerEpoch` 조건 제거)이 **살아남았다.** 방어가 겹치거나 배선이 시험 밖이면 시험이 못 본다.
- **가짜는 편하지만 진짜보다 관대하다.** `FakeDbWorkerHandler`가 epoch와 시한을 안 보던 것은 T4로 고쳤다. 영수증 본문 해시 같은 차이는 클래스 주석에 적었다.
- **비결정성은 아래 계층으로 내리고, 못 내리면 시한과 단서를 남긴다.** `PumpAsync`의 100번 상한, `WaitForAsync`의 "무엇이 왔는지" 메시지가 그 방식이다.
- **CI가 없다는 대가는 실재한다.** PostgreSQL 계약 검사가 이 장에서도 같은 줄에서 실패했다(저장소가 이후 고쳤고, 정기 실행 장치는 T1의 예약 작업으로 더했다. 알림은 없다). `Run-Checks.ps1`(약 104초)이 이미 CI의 관문 모양이라 옮기는 비용은 낮다.
- **공백 25건을 영역·우선순위로 모았다.** 먼저 메울 것은 방언 목록, 마이그레이션 체크섬, 두 한도의 합성(이 장이 실제로 빨간 시험을 만들었고 저장소가 이후 한도를 맞추며 시험을 넣었다), 거래, 접속·해제 순서였다. 그 뒤 두 한도와 파티 동시 가입은 시험이 들어와 해소되었고 나머지는 열려 있다.

7부의 흐름으로 돌아가면, 30장이 DB와 마이그레이션, 31장이 확장, 32장이 관측, 33장이 배포·종료·백업, 34장이 보안을 맡았다. 이 장은 그 모든 운영 장치가 **고쳐진 뒤에도 계속 옳은지**를 확인하는 수단이었다. 다음 [36장](ch36-failures-vs-production.md)은 `docs/lessons-learned.md`와 `docs/production-gap.md`를 입문자의 시선으로 재구성하며, 이 저장소가 상용과 얼마나 떨어져 있는지를 한 장으로 총괄한다. 한 문장으로 줄이면 이 장의 결론은 이렇다. **테스트는 많을수록 좋은 것이 아니라, 지웠을 때 놓칠 버그가 구체적일수록 좋고, 통과했다는 사실은 그 줄을 지키는 시험이 있을 때만 믿을 수 있다.**

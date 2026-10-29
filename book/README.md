# C# MMORPG 서버 — 신입 서버 개발자를 위한 해설서

<p align="center">
  <img src="images/cover.png" width="480" alt="C# MMORPG 서버 — 신입 서버 개발자를 위한 해설서 표지. MMORPG 세계를 떠받치는 서버 인프라를 그린 그림.">
</p>

이 저장소의 MMORPG 서버를 **처음 보는 신입 게임 서버 개발자**가 코드를 따라가며 이해하도록 쓴 해설서다. 계정 생성과 로그인에서 필드 입장까지, 필드의 이동·전투·콘텐츠, 멀티스레드와 데이터 일관성, 운영까지 **요청 하나가 어느 서버·스레드·저장소를 거치는지**를 실제 코드와 실행 결과로 보여 준다.

- 모든 코드 인용에는 `파일경로:줄번호`가 붙어 있고, 집필 중 소스와 줄 단위로 대조했다.
- 숫자와 동작은 직접 실행해 확인한 것(`[직접 실행]`, `[재현]`)과 코드를 읽고 도출한 것(`[도출]`)을 구분해 적었다.
- 이 저장소가 아직 상용 수준이 아닌 곳, 문서와 코드가 어긋난 곳, 집필 중 찾은 결함을 숨기지 않고 장마다 "약점" 절에 적었다. 총정리는 [36장](part7-operations/ch36-failures-vs-production.md)에 있다.
- 장마다 SVG(일부는 애니메이션)와 Mermaid 다이어그램이 들어 있다(SVG 185개).

처음 읽는다면 [1장](part1-start/ch01-welcome.md)부터 시작한다. 1장 1.7.2절에 목적별 읽기 길 세 가지가, [부록 D](appendix/d-reading-map.md)에 시간별 경로(30분·반나절·1주)가 있다. 낯선 말은 [부록 A 용어집](appendix/a-glossary.md)에서 찾는다.

> **분량 안내.** 본문 36개 장의 글자 수는 약 304만자다(부록 포함 전체는 산문 약 199만자, 코드 인용 약 117만자). 종이책으로 환산하면 2,000쪽을 넘으므로 한 번에 읽는 책이 아니라 **필요한 부분을 골라 읽는 참고서**로 쓰는 것을 전제로 했다.

## 목차

### 1부 시작하기

| 장 | 제목 | 분량 |
| --- | --- | ---: |
| 1장 | [이 책을 읽는 법과 프로젝트 둘러보기](part1-start/ch01-welcome.md) | 3.5만자 |
| 2장 | [온라인 게임 서버 기초](part1-start/ch02-server-basics.md) | 6.2만자 |
| 3장 | [서버 전체 구조](part1-start/ch03-architecture.md) | 8.3만자 |

### 2부 통신의 기초

| 장 | 제목 | 분량 |
| --- | --- | ---: |
| 4장 | [패킷과 프로토콜](part2-network/ch04-packets.md) | 8.5만자 |
| 5장 | [연결과 암호화](part2-network/ch05-connection-crypto.md) | 11.3만자 |
| 6장 | [공통 라이브러리 지도](part2-network/ch06-shared-libraries.md) | 8.7만자 |

### 3부 계정 생성에서 필드 입장까지

| 장 | 제목 | 분량 |
| --- | --- | ---: |
| 7장 | [LoginServer — 계정 생성과 로그인](part3-entry/ch07-login-account.md) | 7.1만자 |
| 8장 | [월드·캐릭터 생성과 선택](part3-entry/ch08-world-character.md) | 5.2만자 |
| 9장 | [Redis — 토큰·티켓·계정 lease](part3-entry/ch09-redis-ticket.md) | 6.4만자 |
| 10장 | [Gateway 접속과 Field 입장](part3-entry/ch10-gateway-field-entry.md) | 4.3만자 |
| 11장 | [세션 수명 — 재접속·인계·대기열](part3-entry/ch11-session-lifecycle.md) | 6.8만자 |

### 4부 필드 안의 세계

| 장 | 제목 | 분량 |
| --- | --- | ---: |
| 12장 | [고정 틱 게임 루프](part4-field/ch12-tick-loop.md) | 7.0만자 |
| 13장 | [플레이어 상태와 필드 월드 모델](part4-field/ch13-player-world-model.md) | 8.9만자 |
| 14장 | [맵·이동·충돌](part4-field/ch14-map-movement.md) | 7.1만자 |
| 15장 | [클라이언트 예측·보정·보간](part4-field/ch15-client-prediction.md) | 6.2만자 |
| 16장 | [시야(AOI)](part4-field/ch16-aoi.md) | 7.4만자 |
| 17장 | [NPC](part4-field/ch17-npc.md) | 8.0만자 |
| 18장 | [맵 전이·채널 변경·퇴장과 저장](part4-field/ch18-transition-leave-save.md) | 10.7만자 |

### 5부 콘텐츠 구현

| 장 | 제목 | 분량 |
| --- | --- | ---: |
| 19장 | [전투와 성장](part5-content/ch19-combat-growth.md) | 7.7만자 |
| 20장 | [스킬과 버프](part5-content/ch20-skills-buffs.md) | 8.2만자 |
| 21장 | [아이템·인벤토리·장비·상점](part5-content/ch21-items-shop.md) | 8.4만자 |
| 22장 | [퀘스트·거래·파티·채팅](part5-content/ch22-quest-trade-party-chat.md) | 12.0만자 |
| 23장 | [기획 데이터 파이프라인](part5-content/ch23-data-pipeline.md) | 8.4만자 |

### 6부 멀티스레드와 일관성

| 장 | 제목 | 분량 |
| --- | --- | ---: |
| 24장 | [스레드 모델 한눈에 보기](part6-concurrency/ch24-thread-model.md) | 10.2만자 |
| 25장 | [async/await·Task·취소와 종료](part6-concurrency/ch25-async-task-cancel.md) | 12.5만자 |
| 26장 | [액터형 명령 큐와 배압](part6-concurrency/ch26-actor-queue-backpressure.md) | 8.5만자 |
| 27장 | [단일 writer와 lease·epoch](part6-concurrency/ch27-single-writer-lease-epoch.md) | 6.1만자 |
| 28장 | [트랜잭션·멱등·동시성 제어](part6-concurrency/ch28-transaction-idempotency.md) | 9.0만자 |
| 29장 | [동시성 버그 사례와 검증](part6-concurrency/ch29-concurrency-bugs.md) | 10.5만자 |

### 7부 운영하는 서버

| 장 | 제목 | 분량 |
| --- | --- | ---: |
| 30장 | [DB 계층과 마이그레이션](part7-operations/ch30-db-layer-migration.md) | 10.2만자 |
| 31장 | [확장 — 채널·디스커버리·샤드](part7-operations/ch31-scale-out.md) | 11.0만자 |
| 32장 | [관측 — 로그·메트릭·추적·게임 로그](part7-operations/ch32-observability.md) | 9.1만자 |
| 33장 | [배포·정상 종료·백업과 복구](part7-operations/ch33-deploy-shutdown-backup.md) | 11.9만자 |
| 34장 | [보안과 치팅 대응](part7-operations/ch34-security-cheat.md) | 12.6만자 |
| 35장 | [테스트와 검증](part7-operations/ch35-testing.md) | 11.1만자 |
| 36장 | [겪은 실패와 상용과의 거리](part7-operations/ch36-failures-vs-production.md) | 7.9만자 |

### 부록

- [부록 A 용어집](appendix/a-glossary.md)
- [부록 B 패킷 ID 표](appendix/b-packet-ids.md)
- [부록 C 설정 항목 표](appendix/c-config-reference.md)
- [부록 D 코드 읽기 지도](appendix/d-reading-map.md)


## 폴더 구조

```
book/
  README.md              이 문서
  part1-start/ ... part7-operations/   본문 장 파일
  appendix/              부록 A~D
  images/                표지 PNG, SVG 원본과 애니메이션, STYLE.md(그림 스타일 규약)
```

## 이 책의 장 구성과 표기

장마다 같은 순서로 쓴다: 풀 문제 → 큰 그림 → 코드 따라가기 → 실패했을 때 일어나는 일 → 단순화한 것·약점·문서와 코드의 차이 → 직접 해 보기 → 정리와 다음 장 연결. 표기 약속과 용어 규칙은 [1장](part1-start/ch01-welcome.md)과 [부록 A](appendix/a-glossary.md) 앞머리를 따른다. 그림 스타일은 [images/STYLE.md](images/STYLE.md)에 있다.

## 실행·운영 문서와의 역할

학습 설명은 이 책에 모으고, 실행 절차와 측정 기록은 루트 [README의 문서 안내](../README.md#문서-읽는-순서)에 있는 `docs`의 5개 문서에서 관리한다. 기존 `docs` 설계·학습 문서는 아래 대응 장으로 통합했다. 책 본문의 옛 파일명·절 번호와 당시 문서의 오류에 대한 인용은 집필 시점의 이력으로 남긴다. 링크는 현재 읽을 수 있는 대응 장을 가리키며, 이력을 근거로 현재 구현이 검증됐다고 주장하지 않는다.

| 통합 전 문서 | 현재 학습 경로 |
| --- | --- |
| `architecture.md` | [03장](part1-start/ch03-architecture.md) |
| `backpressure.md` | [26장](part6-concurrency/ch26-actor-queue-backpressure.md) |
| `client-prediction.md` | [15장](part4-field/ch15-client-prediction.md) |
| `combat-system.md` | [19장](part5-content/ch19-combat-growth.md) |
| `content-expansion.md` | [22장](part5-content/ch22-quest-trade-party-chat.md) |
| `game-loop.md` | [12장](part4-field/ch12-tick-loop.md) |
| `glossary.md` | [부록](appendix/a-glossary.md) |
| `learning-path.md` | [부록](appendix/d-reading-map.md) |
| `lessons-learned.md` | [36장](part7-operations/ch36-failures-vs-production.md) |
| `network-protocol.md` | [04장](part2-network/ch04-packets.md) |
| `redis-patterns.md` | [09장](part3-entry/ch09-redis-ticket.md) |
| `scale-out.md` | [31장](part7-operations/ch31-scale-out.md) |
| `security.md` | [34장](part7-operations/ch34-security-cheat.md) |
| `session-lifecycle.md` | [11장](part3-entry/ch11-session-lifecycle.md) |
| `single-writer-and-consistency.md` | [27장](part6-concurrency/ch27-single-writer-lease-epoch.md) |
| `skill-system.md` | [20장](part5-content/ch20-skills-buffs.md) |

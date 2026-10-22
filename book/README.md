# C# MMORPG 서버 — 신입 서버 개발자를 위한 해설서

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
  review-notes.md        집필 중 발견한 문서-코드 불일치와 약점 모음(작업 메모)
  part1-start/ ... part7-operations/   본문 장 파일
  appendix/              부록 A~D
  images/                SVG 원본과 애니메이션, STYLE.md(그림 스타일 규약)
```

## 이 책의 장 구성과 표기

장마다 같은 순서로 쓴다: 풀 문제 → 큰 그림 → 코드 따라가기 → 실패했을 때 일어나는 일 → 단순화한 것·약점·문서와 코드의 차이 → 직접 해 보기 → 정리와 다음 장 연결. 표기 약속과 용어 규칙은 [1장](part1-start/ch01-welcome.md)과 [부록 A](appendix/a-glossary.md) 앞머리를 따른다. 그림 스타일은 [images/STYLE.md](images/STYLE.md)에 있다.

---

# 집필 기록

여기부터는 책을 쓰는 과정의 기록이다. 독자는 건너뛰어도 된다.

## 집필 진행표

> 집필 중인 원고의 목차이자 진행표다. 장 하나를 끝낼 때마다 체크박스를 `[x]`로 바꾸고 완료 일시(KST)를 붙인다.

- [x] T0. 목차 승인 (2026-10-22, 4부·6부 분량 확대 요청 반영)
- [x] T1. 집필 규약과 그림 공통 스타일 확정 ([규약](#집필-규약), [그림 스타일](images/STYLE.md)) — 완료 2026-10-22

**1부 시작하기**
- [x] T2. 1장 이 책을 읽는 법과 프로젝트 둘러보기 — 완료 2026-10-22
- [x] T3. 2장 온라인 게임 서버 기초 — 완료 2026-10-22
- [x] T4. 3장 서버 전체 구조 — 완료 2026-10-22

**2부 통신의 기초**
- [x] T5. 4장 패킷과 프로토콜 — 완료 2026-10-22
- [x] T6. 5장 연결과 암호화 — 완료 2026-10-22
- [x] T7. 6장 공통 라이브러리 지도 — 완료 2026-10-22

**3부 계정 생성에서 필드 입장까지**
- [x] T8. 7장 LoginServer — 계정 생성과 로그인 — 완료 2026-10-22
- [x] T9. 8장 월드·캐릭터 생성과 선택 — 완료 2026-10-22
- [x] T10. 9장 Redis — 토큰·티켓·계정 lease — 완료 2026-10-22
- [x] T11. 10장 Gateway 접속과 Field 입장 — 완료 2026-10-22 (샘플, 4.3만자. 밀도 승인 대기)
- [x] T12. 11장 세션 수명 — 재접속·인계·대기열 — 완료 2026-10-22

**4부 필드 안의 세계**
- [x] T13. 12장 고정 틱 게임 루프 — 완료 2026-10-22
- [x] T14. 13장 플레이어 상태와 필드 월드 모델 — 완료 2026-10-22
- [x] T15. 14장 맵·이동·충돌 — 완료 2026-10-22
- [x] T16. 15장 클라이언트 예측·보정·보간 — 완료 2026-10-22
- [x] T17. 16장 시야(AOI) — 완료 2026-10-22
- [x] T18. 17장 NPC — 완료 2026-10-22
- [x] T19. 18장 맵 전이·채널 변경·퇴장과 저장 — 완료 2026-10-22

**5부 콘텐츠 구현**
- [x] T20. 19장 전투와 성장 — 완료 2026-10-22
- [x] T21. 20장 스킬과 버프 — 완료 2026-10-22
- [x] T22. 21장 아이템·인벤토리·장비·상점 — 완료 2026-10-22
- [x] T23. 22장 퀘스트·거래·파티·채팅 — 완료 2026-10-22
- [x] T24. 23장 기획 데이터 파이프라인 — 완료 2026-10-22

**6부 멀티스레드와 일관성**
- [x] T25. 24장 스레드 모델 한눈에 보기 — 완료 2026-10-22
- [x] T26. 25장 async/await·Task·취소와 종료 — 완료 2026-10-22
- [x] T27. 26장 액터형 명령 큐와 배압 — 완료 2026-10-22
- [x] T28. 27장 단일 writer와 lease·epoch — 완료 2026-10-22
- [x] T29. 28장 트랜잭션·멱등·동시성 제어 — 완료 2026-10-22
- [x] T30. 29장 동시성 버그 사례와 검증 — 완료 2026-10-22

**7부 운영하는 서버**
- [x] T31. 30장 DB 계층과 마이그레이션 — 완료 2026-10-22
- [x] T32. 31장 확장 — 채널·디스커버리·샤드 — 완료 2026-10-22
- [x] T33. 32장 관측 — 로그·메트릭·추적·게임 로그 — 완료 2026-10-22
- [x] T34. 33장 배포·정상 종료·백업과 복구 — 완료 2026-10-22
- [x] T35. 34장 보안과 치팅 대응 — 완료 2026-10-22
- [x] T36. 35장 테스트와 검증 — 완료 2026-10-22
- [x] T37. 36장 겪은 실패와 상용과의 거리 — 완료 2026-10-22

**마무리**
- [x] T38. 부록 (용어집·패킷 ID 표·설정 표·읽기 지도) — 완료 2026-10-22
- [x] T39. 통합 검수 (링크·그림 렌더링·코드 인용·용어 일관성) — 완료 2026-10-22


## 장 파일 이름표

다른 장으로 링크할 때는 아래 경로만 쓴다(`book/` 기준). 이 표가 기준이다.

| 장 | 파일 |
| --- | --- |
| 1장 | `part1-start/ch01-welcome.md` |
| 2장 | `part1-start/ch02-server-basics.md` |
| 3장 | `part1-start/ch03-architecture.md` |
| 4장 | `part2-network/ch04-packets.md` |
| 5장 | `part2-network/ch05-connection-crypto.md` |
| 6장 | `part2-network/ch06-shared-libraries.md` |
| 7장 | `part3-entry/ch07-login-account.md` |
| 8장 | `part3-entry/ch08-world-character.md` |
| 9장 | `part3-entry/ch09-redis-ticket.md` |
| 10장 | `part3-entry/ch10-gateway-field-entry.md` |
| 11장 | `part3-entry/ch11-session-lifecycle.md` |
| 12장 | `part4-field/ch12-tick-loop.md` |
| 13장 | `part4-field/ch13-player-world-model.md` |
| 14장 | `part4-field/ch14-map-movement.md` |
| 15장 | `part4-field/ch15-client-prediction.md` |
| 16장 | `part4-field/ch16-aoi.md` |
| 17장 | `part4-field/ch17-npc.md` |
| 18장 | `part4-field/ch18-transition-leave-save.md` |
| 19장 | `part5-content/ch19-combat-growth.md` |
| 20장 | `part5-content/ch20-skills-buffs.md` |
| 21장 | `part5-content/ch21-items-shop.md` |
| 22장 | `part5-content/ch22-quest-trade-party-chat.md` |
| 23장 | `part5-content/ch23-data-pipeline.md` |
| 24장 | `part6-concurrency/ch24-thread-model.md` |
| 25장 | `part6-concurrency/ch25-async-task-cancel.md` |
| 26장 | `part6-concurrency/ch26-actor-queue-backpressure.md` |
| 27장 | `part6-concurrency/ch27-single-writer-lease-epoch.md` |
| 28장 | `part6-concurrency/ch28-transaction-idempotency.md` |
| 29장 | `part6-concurrency/ch29-concurrency-bugs.md` |
| 30장 | `part7-operations/ch30-db-layer-migration.md` |
| 31장 | `part7-operations/ch31-scale-out.md` |
| 32장 | `part7-operations/ch32-observability.md` |
| 33장 | `part7-operations/ch33-deploy-shutdown-backup.md` |
| 34장 | `part7-operations/ch34-security-cheat.md` |
| 35장 | `part7-operations/ch35-testing.md` |
| 36장 | `part7-operations/ch36-failures-vs-production.md` |

---


## 집필 규약

1. **코드는 실제 파일에서 인용한다.** 인용마다 `파일경로:줄번호`를 붙이고, 집필 중 코드가 바뀌었는지 마지막 검수(T33)에서 대조한다. 지어낸 코드는 쓰지 않는다. 설명용 단순화는 "단순화한 예"라고 밝힌다.
2. **장의 구성**: 이 장에서 풀 문제 → 큰 그림(다이어그램) → 코드 따라가기 → 실패했을 때 일어나는 일 → 직접 해 보기(실행 명령·확인 방법) → 정리와 다음 장 연결.
3. **그림**: 흐름·순서·상태는 Mermaid(시퀀스, 상태도, 플로차트), 구조도·타임라인·공간 그림은 직접 그린 SVG. 장마다 그림 4~10개를 목표로 한다.
4. **움직이는 그림**: SVG 애니메이션(SMIL/CSS)으로 만든다. 패킷이 서버 사이를 흐르는 모습, 틱 타이밍, AOI 섹터 경계 이동처럼 시간이 핵심인 곳에 쓴다. 장마다 0~2개. GitHub 마크다운에서 `<img src="...svg">`로 재생되는 것만 쓴다.
5. **용어**: 처음 나올 때 한 번 풀어 쓰고 부록 용어집과 연결한다. 한 용어는 책 전체에서 한 가지 표기만 쓴다(lease·epoch·admission 등은 `docs/glossary.md` 표기를 따른다).
6. **어조**: 저장소 문서와 같은 `~한다` 체로 쓴다. 친절하되 군더더기 없이 쓴다.
7. **정직함**: 이 저장소가 아직 못 한 것·학습용으로 단순화한 것은 `docs/production-gap.md`를 근거로 해당 위치에서 밝힌다.
8. 단위 테스트·부하 수치 등 숫자는 `docs/`의 측정 기록과 조건을 함께 인용하고, 직접 재측정하지 않은 값은 그렇게 표시한다.


## 진행 방식

- T1에서 규약과 SVG 공통 스타일을 확정하고, 그 위에 **샘플 한 장(10장)**을 먼저 완성해 문체·그림 밀도를 확인받는다.
- 이후 장은 서브에이전트에게 나눠 병렬로 쓴다. 이 환경은 동시에 많이 돌리면 한도에 걸리므로 **한 번에 3개 이하**로 돌린다.
- 각 에이전트는 담당 장의 코드를 직접 읽고 쓰며, 끝나면 이 표의 체크박스를 하나씩 바꾼다.
- T33에서 전체 링크·Mermaid 문법·SVG 유효성·코드 인용·용어를 한꺼번에 검수한다.

---



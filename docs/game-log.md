# 게임 로그(BI) 파이프라인

게임 안에서 일어난 일을 **나중에 질문할 수 있는 형태로** 남긴다. 상용 게임에서 로그 DB는 게임 DB만큼
중요하다 — 정산·CS·밸런싱·어뷰징 탐지가 전부 여기에 의존한다.

**경계**: 적재와 SQL 질의까지다. BI 대시보드는 만들지 않았다.

---

## 1. 로그로 답할 질문을 먼저 정했다

무엇을 남길지가 아니라 **무엇을 물어볼지**부터 정했다. 그러지 않으면 로그는 "일단 다 남기고 아무것도
답하지 못하는" 상태가 된다.

| 질문 | 쓰는 사건 |
| --- | --- |
| DAU·동시접속 곡선 | `login`, `logout` |
| 세션 길이와 레벨 구간별 이탈률 | `logout`(IntA=유지 시간), `level_up` |
| 재화 인플레이션 | `currency`(IntA=변화량, IntB=잔액) |
| 아이템이 어디서 들어오고 나가나 | `item_gain`, `item_loss` (Detail=경로) |
| 스킬 밸런싱 | `skill_use` |
| 시간당 처치 수 이상치(어뷰징 후보) | `npc_kill` |
| 이 캐릭터에게 무슨 일이 있었나(CS) | 전부 |
| 이 운영 행위는 누가 했나 | `OpsAuditLog` |

---

## 2. 구조

```
Gateway / Field ──(GameLogClient: 메모리 큐, 1초 배치)──▶ DBWorker /internal/gamelog
                                                            │
DBWorker 내부(전투·경제·퀘스트 트랜잭션) ───────────────────┤
                                                            ▼
                                              GameLogWriter (큐 8192, 1초 · 200줄 배치)
                                                            ▼
                                                        Log DB · GameEvent
```

### 2.1 Log DB를 분리한 이유

Account/Master/Game과 물리적으로 다른 DB다.

- 적재량이 게임 자료보다 훨씬 크다.
- 지워도 서비스가 멈추지 않는다(보존 기간이 다르다).
- 정산·CS·밸런싱 질의는 무겁고 오래 돈다. **그 질의가 게임 트랜잭션과 같은 자원을 다투면 안 된다.**

### 2.2 표를 하나로 둔 이유

사건 종류마다 표를 나누지 않고 `GameEvent` 한 장이다.

```sql
CREATE TABLE GameEvent (
    EventId INTEGER PRIMARY KEY,
    EventType TEXT NOT NULL,          -- 'login' | 'npc_kill' | ...
    OccurredAtUnixMs INTEGER NOT NULL,
    WorldId INTEGER NOT NULL,
    AccountId INTEGER NOT NULL DEFAULT 0,
    CharacterId INTEGER NOT NULL DEFAULT 0,
    IntA INTEGER NOT NULL DEFAULT 0,  -- 뜻은 EventType 마다 다르다
    IntB INTEGER NOT NULL DEFAULT 0,
    IntC INTEGER NOT NULL DEFAULT 0,
    Detail TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IX_GameEvent_TypeTime  ON GameEvent (EventType, OccurredAtUnixMs);
CREATE INDEX IX_GameEvent_Character ON GameEvent (CharacterId, OccurredAtUnixMs);
```

사건이 하나 늘 때마다 스키마를 바꾸지 않아도 되고, BI 질의가 대부분 "기간 × 종류"로 시작하므로
인덱스도 그 모양이면 된다. **대가는 숫자 세 칸의 뜻이 종류마다 다르다는 것**이고, 그 뜻은 코드
(`SharedProtocol/GameLogDtos.cs`의 `GameEventType`)에 주석으로 붙여 두었다. 표가 넓어지고 종류가 수십
개가 되면 이 선택은 바뀌어야 한다.

### 2.3 숫자 칸의 뜻

| EventType | IntA | IntB | IntC | Detail |
| --- | --- | --- | --- | --- |
| `login` | | | | |
| `logout` | 접속 유지 시간(초) | | | |
| `level_up` | 새 레벨 | | | `party`면 파티 경험치로 오른 것 |
| `item_gain` | 아이템 코드 | 수량 | | 획득 경로(`npc_drop`, `mail`, `gm_grant`). 상점·거래·퀘스트로 얻은 아이템은 아직 `item_gain`을 남기지 않는다 |
| `item_loss` | 아이템 코드 | 수량 | | 사유 |
| `currency` | 변화량(부호 있음) | 변동 뒤 잔액 | | 사유(`npc_kill`, `shop_buy`, `shop_sell`, `trade`, `quest`) |
| `npc_kill` | NPC 종류 | 경험치 | 골드 | |
| `skill_use` | 스킬 ID | | | |
| `death` | 죽인 NPC ID | | | |

---

## 3. 유실 정책 — 의식적으로 버린다

큐가 가득 차면 **버린다.** `Enqueue`는 절대 막히지 않는다.

- `GameLogClient`(Gateway·Field): 큐 4096, 1초마다 최대 200줄 전송. 버린 수는 `Dropped`이자 지표
  `gamelog.client.dropped`, 큐 깊이는 `gamelog.client.queue.depth`.
- `GameLogWriter`(DBWorker): 큐 8192, 1초/200줄 배치 INSERT, 지표 `gamelog.events.accepted` /
  `gamelog.events.dropped` / `gamelog.insert.failed` / `gamelog.queue.depth`.
- 두 큐 모두 `BoundedChannelFullMode.Wait` + `TryWrite`다. `DropWrite`는 가득 차도 `TryWrite`가 true를 돌려주며
  조용히 버려서 센 값이 실제와 어긋났다(20,000줄 중 9,592줄만 적재되고 `accepted`=20,003, `dropped`는 시계열 없음).

**배치 INSERT가 실패하면 버리기 전에 다시 시도한다.** `GameLogWriter`는 실패한 배치를 비우지 않고 다음 주기(1초)에 같은
줄을 다시 보내며, 3번째 실패에서야 버리고 `gamelog.events.dropped`에 더한다. `GameLogClient`도 일시 오류(연결 실패·시간 초과·5xx)에
같은 규칙을 쓰고, 거절(4xx)은 다시 보내도 같으므로 바로 버린다. 응답만 유실된 경우 같은 줄이 두 번 적재될 수 있다(최소 한 번 전달).
`EventType`(32자)·`Detail`(256자)은 넣기 전에 열 크기로 잘라, 한 줄이 같은 배치의 199줄을 함께 잃게 하지 않는다.

**한계(고치지 못한 것)**: 게임 트랜잭션 커밋과 `Enqueue` 사이, `Enqueue`와 INSERT 사이에 프로세스가 죽으면 그 줄은 사라진다
(트랜잭션 안에서 outbox 표에 쓰고 비동기로 옮기는 설계가 필요하다 — 이 저장소는 로그를 "사본"으로 보아 하지 않았다). `logout`은
Gateway가 강제 종료되면 남지 않는다. 세션 길이·DAU 질의는 `login`만 있고 짝이 되는 `logout`이 없는 세션을 "미종결"로 보아야 한다.

**로그 한 줄을 지키자고 전투를 멈추는 것이 더 나쁘다.** 대신 버린 수를 지표로 드러내므로 조용히
사라지지는 않는다. `dropped`가 0이 아니면 적재가 밀리고 있다는 신호다.

**한 줄도 잃으면 안 되는 것은 이 길로 보내지 않는다.** 재화·아이템의 실제 증감은 Game DB 트랜잭션
안에서 확정된다. 여기 남는 `currency`·`item_gain`은 그 사실의 **사본**이지 원본이 아니다. 정산을 이
표만으로 하면 안 되는 이유다.

---

## 4. 질의 예시

SQLite 기준이다. 시각은 Unix epoch 밀리초이므로, MySQL은 `FROM_UNIXTIME(OccurredAtUnixMs/1000)`,
PostgreSQL은 `to_timestamp(OccurredAtUnixMs/1000.0)`로 바꾼다.

### 4.1 DAU

```sql
SELECT date(OccurredAtUnixMs / 1000, 'unixepoch') AS Day,
       COUNT(DISTINCT AccountId) AS Dau
FROM GameEvent
WHERE EventType = 'login'
GROUP BY Day
ORDER BY Day DESC;
```

### 4.2 평균 세션 길이

```sql
SELECT date(OccurredAtUnixMs / 1000, 'unixepoch') AS Day,
       COUNT(*) AS Sessions,
       ROUND(AVG(IntA) / 60.0, 1) AS AvgMinutes
FROM GameEvent
WHERE EventType = 'logout'
GROUP BY Day ORDER BY Day DESC;
```

### 4.3 레벨 구간별 이탈률

"그 레벨에 도달한 계정 중, 그 뒤로 다시 접속하지 않은 비율."

```sql
WITH Reached AS (
    SELECT CharacterId, IntA AS Level, MIN(OccurredAtUnixMs) AS AtMs
    FROM GameEvent WHERE EventType = 'level_up' GROUP BY CharacterId, IntA
)
SELECT r.Level,
       COUNT(*) AS Reached,
       SUM(CASE WHEN NOT EXISTS (
             SELECT 1 FROM GameEvent g
             WHERE g.EventType = 'login' AND g.CharacterId = r.CharacterId AND g.OccurredAtUnixMs > r.AtMs
           ) THEN 1 ELSE 0 END) AS Churned
FROM Reached r
GROUP BY r.Level ORDER BY r.Level;
```

### 4.4 재화 인플레이션 (하루 순증)

```sql
SELECT date(OccurredAtUnixMs / 1000, 'unixepoch') AS Day,
       SUM(CASE WHEN IntA > 0 THEN IntA ELSE 0 END) AS Faucet,
       SUM(CASE WHEN IntA < 0 THEN -IntA ELSE 0 END) AS Sink,
       SUM(IntA) AS Net
FROM GameEvent
WHERE EventType = 'currency'
GROUP BY Day ORDER BY Day DESC;
```

`Detail`로 나누면 어디서 돈이 생기고 어디로 빠지는지가 보인다.

```sql
SELECT Detail, SUM(IntA) AS Net, COUNT(*) AS Rows
FROM GameEvent WHERE EventType = 'currency'
GROUP BY Detail ORDER BY ABS(SUM(IntA)) DESC;
```

### 4.5 스킬별 사용 빈도 (밸런싱)

```sql
SELECT IntA AS SkillId, COUNT(*) AS Uses,
       COUNT(DISTINCT CharacterId) AS Users
FROM GameEvent
WHERE EventType = 'skill_use' AND OccurredAtUnixMs >= ?
GROUP BY IntA ORDER BY Uses DESC;
```

쓰이지 않는 스킬은 여기서 0으로 나오지 않는다 — **아예 줄이 없다.** `Skill` 표와 LEFT JOIN 해야
"아무도 안 쓰는 스킬"이 보인다. 그것이 대개 더 중요한 정보다.

### 4.6 시간당 처치 수 이상치 (어뷰징 후보)

```sql
SELECT CharacterId,
       COUNT(*) AS Kills,
       COUNT(*) * 3600000.0 / (MAX(OccurredAtUnixMs) - MIN(OccurredAtUnixMs) + 1) AS KillsPerHour
FROM GameEvent
WHERE EventType = 'npc_kill' AND OccurredAtUnixMs >= ?
GROUP BY CharacterId
HAVING COUNT(*) >= 50
ORDER BY KillsPerHour DESC LIMIT 20;
```

이 결과는 **판정이 아니라 후보 목록**이다. 확정은 S05의 이상 탐지와 GM 확인을 거친다.

### 4.7 아이템 유입 경로

```sql
SELECT IntA AS ItemCode, Detail AS Source, SUM(IntB) AS Quantity
FROM GameEvent WHERE EventType = 'item_gain'
GROUP BY IntA, Detail ORDER BY Quantity DESC LIMIT 30;
```

`gm_grant` 경로가 다른 경로에 비해 크면 그것부터 확인한다.

### 4.8 CS 문의 대응 — 한 캐릭터의 최근 이력

```sql
SELECT OccurredAtUnixMs, EventType, IntA, IntB, IntC, Detail
FROM GameEvent
WHERE CharacterId = ?
ORDER BY OccurredAtUnixMs DESC LIMIT 200;
```

`IX_GameEvent_Character` 인덱스가 이 질의를 위해 있다.

### 4.9 운영 감사 로그

`OpsAuditLog`는 같은 Log DB의 별도 표다. 보존 정책이 다르므로 표를 나눴다.

```sql
-- 이 캐릭터에게 운영이 무엇을 했나
SELECT OccurredAtUnixMs, Actor, Action, Reason, Detail, Result
FROM OpsAuditLog WHERE TargetCharacterId = ? ORDER BY OccurredAtUnixMs DESC;

-- 실패한 운영 명령만 (왜 안 됐냐는 문의의 출발점)
SELECT OccurredAtUnixMs, Actor, Action, Detail, Result
FROM OpsAuditLog WHERE Result <> 'Ok' ORDER BY OccurredAtUnixMs DESC LIMIT 50;
```

---

## 5. 검증한 것

봇 부하와 수동 시나리오를 섞어 돌린 뒤 Log DB를 직접 조회했다(개발 머신 SQLite, 아래는 한 번의 관측값이다).

| 항목 | 결과 |
| --- | --- |
| 적재된 줄 | `GameEvent` **517줄**, 7종(`login`/`logout`/`level_up`/`item_gain`/`currency`/`npc_kill`/`skill_use`) |
| 감사 로그 | `OpsAuditLog` **15줄**, 성공·실패 모두 기록 |
| 유실 | `gamelog.events.dropped` **0** |
| 게임 루프 영향 | 적재 실패를 주입해도 전투·저장이 계속됨 |

---

## 6. 알려진 한계

- **보존 정책이 없다.** 오래된 줄을 지우거나 파티션을 옮기는 절차가 없다. 실제로는 `OccurredAtUnixMs`
  기준 파티셔닝 + 월 단위 아카이브가 필요하다.
- **적재가 DBWorker에 붙어 있다.** 상용 규모에서는 Kafka 같은 버스로 빼고 DB 적재를 소비자로 두는 편이
  맞다. 지금은 서버 수가 적어 그 복잡도를 살 이유가 없다.
- **집계 테이블이 없다.** 모든 질의가 원본 표를 훑는다. DAU처럼 매일 보는 값은 일 배치로 미리
  집계해야 하지만, 그것은 BI 영역이라 경계 밖으로 두었다.
- **개인 정보는 넣지 않는다.** `Detail`은 사람이 읽을 짧은 덧말이고, 토큰·비밀번호·IP는 담지 않는다.

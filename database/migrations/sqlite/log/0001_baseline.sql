-- 게임 로그 DB(O06). 게임 DB와 분리한다 — 적재량이 훨씬 크고, 지워도 서비스가 멈추지 않으며,
-- 정산·CS·밸런싱 질의가 게임 트랜잭션과 같은 자원을 다투면 안 되기 때문이다.
CREATE TABLE GameEvent (
    EventId INTEGER NOT NULL PRIMARY KEY,
    EventType TEXT NOT NULL,
    OccurredAtUnixMs INTEGER NOT NULL,
    WorldId INTEGER NOT NULL,
    AccountId INTEGER NOT NULL DEFAULT 0,
    CharacterId INTEGER NOT NULL DEFAULT 0,
    IntA INTEGER NOT NULL DEFAULT 0,
    IntB INTEGER NOT NULL DEFAULT 0,
    IntC INTEGER NOT NULL DEFAULT 0,
    Detail TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IX_GameEvent_TypeTime ON GameEvent (EventType, OccurredAtUnixMs);
CREATE INDEX IX_GameEvent_Character ON GameEvent (CharacterId, OccurredAtUnixMs);

-- GM 행위 감사 로그(O05). 누가·언제·무엇을·왜 했는지는 게임 로그와 보존 정책이 다르므로 표를 나눈다.
CREATE TABLE OpsAuditLog (
    AuditId INTEGER NOT NULL PRIMARY KEY,
    OccurredAtUnixMs INTEGER NOT NULL,
    Actor TEXT NOT NULL,
    Action TEXT NOT NULL,
    TargetAccountId INTEGER NOT NULL DEFAULT 0,
    TargetCharacterId INTEGER NOT NULL DEFAULT 0,
    Reason TEXT NOT NULL DEFAULT '',
    Detail TEXT NOT NULL DEFAULT '',
    Result TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IX_OpsAuditLog_Time ON OpsAuditLog (OccurredAtUnixMs);

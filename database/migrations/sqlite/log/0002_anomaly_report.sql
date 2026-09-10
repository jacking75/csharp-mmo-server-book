-- 치팅 탐지의 조치 경로(P11). 관찰 -> 검토 -> 제재의 가운데 칸이 이 표다.
--
-- 예전에는 사람답지 않은 조작을 지표와 로그로만 남겼다(S05). 그것은 "봤다"까지이고, 그다음이 없었다.
-- 자동 제재를 하지 않는다는 판단은 그대로 둔다 — 오탐의 대가가 크기 때문이다. 대신 사람이 볼 수 있는
-- 목록을 만들고, 그 목록에서 내린 결정을 기록한다.
--
-- 한 줄은 "이 캐릭터의 이 신호"다. 같은 신호가 다시 올라오면 새 줄이 아니라 횟수가 는다 —
-- 검토할 목록이 같은 이야기로 가득 차면 목록으로서 쓸모가 없어진다.
CREATE TABLE AnomalyReport (
    ReportId INTEGER NOT NULL PRIMARY KEY,
    WorldId INTEGER NOT NULL,
    AccountId INTEGER NOT NULL,
    CharacterId INTEGER NOT NULL,
    Kind TEXT NOT NULL,
    Occurrences INTEGER NOT NULL DEFAULT 1,
    FirstSeenAtUnixMs INTEGER NOT NULL,
    LastSeenAtUnixMs INTEGER NOT NULL,
    -- pending: 아직 아무도 보지 않았다. dismissed: 보고 넘겼다. sanctioned: 보고 제재했다.
    Status TEXT NOT NULL DEFAULT 'pending',
    ReviewedBy TEXT NOT NULL DEFAULT '',
    ReviewedAtUnixMs INTEGER NOT NULL DEFAULT 0,
    ReviewNote TEXT NOT NULL DEFAULT ''
);
CREATE UNIQUE INDEX UX_AnomalyReport_Signal ON AnomalyReport (WorldId, CharacterId, Kind);
CREATE INDEX IX_AnomalyReport_Status ON AnomalyReport (Status, LastSeenAtUnixMs);

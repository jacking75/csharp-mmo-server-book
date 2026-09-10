-- 치팅 탐지의 조치 경로(P11). 관찰 -> 검토 -> 제재의 가운데 칸이 이 표다.
-- 설계 근거는 sqlite 쪽 같은 번호의 스크립트에 적어 두었다.
CREATE TABLE AnomalyReport (
    ReportId BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    WorldId INT NOT NULL,
    AccountId BIGINT NOT NULL,
    CharacterId BIGINT NOT NULL,
    Kind VARCHAR(32) NOT NULL,
    Occurrences INT NOT NULL DEFAULT 1,
    FirstSeenAtUnixMs BIGINT NOT NULL,
    LastSeenAtUnixMs BIGINT NOT NULL,
    Status VARCHAR(16) NOT NULL DEFAULT 'pending',
    ReviewedBy VARCHAR(64) NOT NULL DEFAULT '',
    ReviewedAtUnixMs BIGINT NOT NULL DEFAULT 0,
    ReviewNote VARCHAR(200) NOT NULL DEFAULT ''
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
CREATE UNIQUE INDEX UX_AnomalyReport_Signal ON AnomalyReport (WorldId, CharacterId, Kind);
CREATE INDEX IX_AnomalyReport_Status ON AnomalyReport (Status, LastSeenAtUnixMs);

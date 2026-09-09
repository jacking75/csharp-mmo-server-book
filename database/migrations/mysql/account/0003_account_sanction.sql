-- 계정 제재(O05). 계정마다 살아 있는 제재는 하나다 — 여러 개를 겹치면 "지금 막혀 있는가"를 판정할 때마다
-- 우선순위 규칙이 필요해지는데, 운영 도구의 최소 세트에는 그만한 이유가 없다.
CREATE TABLE AccountSanction (
    AccountId BIGINT NOT NULL PRIMARY KEY,
    Kind VARCHAR(16) NOT NULL,
    Reason VARCHAR(256) NOT NULL DEFAULT '',
    IssuedBy VARCHAR(64) NOT NULL DEFAULT '',
    IssuedAtUnixMs BIGINT NOT NULL,
    EndsAtUnixMs BIGINT NOT NULL DEFAULT 0,
    CONSTRAINT FK_AccountSanction_Account FOREIGN KEY (AccountId) REFERENCES Account(AccountId)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

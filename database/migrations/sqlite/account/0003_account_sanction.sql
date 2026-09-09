-- 계정 제재(O05). 계정마다 살아 있는 제재는 하나다 — 여러 개를 겹치면 "지금 막혀 있는가"를 판정할 때마다
-- 우선순위 규칙이 필요해지는데, 운영 도구의 최소 세트에는 그만한 이유가 없다.
CREATE TABLE AccountSanction (
    AccountId INTEGER NOT NULL PRIMARY KEY,
    Kind TEXT NOT NULL,
    Reason TEXT NOT NULL DEFAULT '',
    IssuedBy TEXT NOT NULL DEFAULT '',
    IssuedAtUnixMs INTEGER NOT NULL,
    -- 0이면 무기한이다. 그 외에는 이 시각이 지나면 자동으로 풀린다.
    EndsAtUnixMs INTEGER NOT NULL DEFAULT 0,
    FOREIGN KEY (AccountId) REFERENCES Account(AccountId)
);

-- 우편(C04). 오프라인 유저에게 보상을 주는 표준 수단이다.
-- 수령 여부를 행 삭제가 아니라 ClaimedAtUnixMs 로 남기는 이유는, "받았는가"를 나중에 되짚을 수 있어야
-- 정산·CS 문의에 답할 수 있기 때문이다.
CREATE TABLE Mail (
    MailId INTEGER NOT NULL PRIMARY KEY,
    CharacterId INTEGER NOT NULL,
    SenderName TEXT NOT NULL,
    Title TEXT NOT NULL,
    Body TEXT NOT NULL DEFAULT '',
    ItemCode INTEGER NOT NULL DEFAULT 0,
    ItemQuantity INTEGER NOT NULL DEFAULT 0,
    Gold INTEGER NOT NULL DEFAULT 0,
    SentAtUnixMs INTEGER NOT NULL,
    ClaimedAtUnixMs INTEGER NOT NULL DEFAULT 0,
    ExpiresAtUnixMs INTEGER NOT NULL,
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId)
);
CREATE INDEX IX_Mail_Character ON Mail (CharacterId, ClaimedAtUnixMs);

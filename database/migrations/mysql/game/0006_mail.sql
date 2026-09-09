-- 우편(C04). 오프라인 유저에게 보상을 주는 표준 수단이다.
-- 수령 여부를 행 삭제가 아니라 ClaimedAtUnixMs 로 남기는 이유는, "받았는가"를 나중에 되짚을 수 있어야
-- 정산·CS 문의에 답할 수 있기 때문이다.
CREATE TABLE Mail (MailId BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY, CharacterId BIGINT NOT NULL, SenderName VARCHAR(32) NOT NULL, Title VARCHAR(64) NOT NULL, Body VARCHAR(256) NOT NULL DEFAULT '', ItemCode INT NOT NULL DEFAULT 0, ItemQuantity INT NOT NULL DEFAULT 0, Gold BIGINT NOT NULL DEFAULT 0, SentAtUnixMs BIGINT NOT NULL, ClaimedAtUnixMs BIGINT NOT NULL DEFAULT 0, ExpiresAtUnixMs BIGINT NOT NULL, INDEX IX_Mail_Character (CharacterId, ClaimedAtUnixMs), CONSTRAINT FK_Mail_Character FOREIGN KEY (CharacterId) REFERENCES `Character`(CharacterId)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

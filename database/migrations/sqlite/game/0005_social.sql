-- 친구와 길드(C03). 파티(C02)와 달리 재시작 뒤에도 남아야 하므로 Redis 가 아니라 Game DB 에 둔다.
-- 접속 여부는 여기 두지 않는다 — 그것은 순간 상태라 Redis 가 주인이다.
CREATE TABLE Friend (
    CharacterId INTEGER NOT NULL,
    FriendCharacterId INTEGER NOT NULL,
    CreatedAtUnixMs INTEGER NOT NULL,
    PRIMARY KEY (CharacterId, FriendCharacterId),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId),
    FOREIGN KEY (FriendCharacterId) REFERENCES Character(CharacterId)
);
CREATE TABLE Guild (
    GuildId INTEGER NOT NULL PRIMARY KEY,
    Name TEXT NOT NULL COLLATE BINARY UNIQUE CHECK (length(Name) BETWEEN 1 AND 16),
    LeaderCharacterId INTEGER NOT NULL,
    CreatedAtUnixMs INTEGER NOT NULL
);
CREATE TABLE GuildMember (
    CharacterId INTEGER NOT NULL PRIMARY KEY,
    GuildId INTEGER NOT NULL,
    MemberRank INTEGER NOT NULL DEFAULT 0 CHECK (MemberRank IN (0, 1, 2)),
    JoinedAtUnixMs INTEGER NOT NULL,
    FOREIGN KEY (GuildId) REFERENCES Guild(GuildId),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId)
);
CREATE INDEX IX_GuildMember_Guild ON GuildMember (GuildId);

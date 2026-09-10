-- NPC 소유권을 월드 단위에서 맵 단위로 내린다(X02).
--
-- 예전 NpcWorldLease 는 `Id CHECK(Id = 1)` 로 행이 하나뿐이었다. 그래서 한 월드의 NPC 를
-- 프로세스 하나가 전부 맡거나 아무것도 못 맡거나 둘 중 하나였고, NPCServer 는 월드당 1대가 강제였다.
-- 이제 열쇠가 MapId 라 여러 NPCServer 가 맵을 나눠 맡고, 한 대가 죽으면 그 맵만 다른 대가 가져간다.
CREATE TABLE NpcMapLease (
    MapId INTEGER NOT NULL PRIMARY KEY,
    OwnerId TEXT NULL CHECK (OwnerId IS NULL OR length(OwnerId) <= 96),
    OwnerEpoch INTEGER NOT NULL DEFAULT 0,
    LeaseExpiresAtUnixMs INTEGER NULL
);
DROP TABLE NpcWorldLease;

CREATE TABLE NpcWorldLease (
    Id INTEGER NOT NULL PRIMARY KEY CHECK (Id = 1),
    OwnerId TEXT NULL CHECK (OwnerId IS NULL OR length(OwnerId) <= 96),
    OwnerEpoch INTEGER NOT NULL DEFAULT 0,
    LeaseExpiresAtUnixMs INTEGER NULL
);
DROP TABLE NpcMapLease;

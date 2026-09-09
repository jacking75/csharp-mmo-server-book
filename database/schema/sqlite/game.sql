CREATE TABLE IF NOT EXISTS SchemaVersion (
    Version INTEGER NOT NULL PRIMARY KEY,
    AppliedAtUnixMs INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS Character (
    CharacterId INTEGER NOT NULL PRIMARY KEY,
    AccountId INTEGER NOT NULL CHECK (AccountId > 0),
    Nickname TEXT NOT NULL COLLATE BINARY UNIQUE CHECK (length(Nickname) BETWEEN 1 AND 8),
    BodyType INTEGER NOT NULL DEFAULT 0 CHECK (BodyType IN (0, 1)),
    ClassCode INTEGER NOT NULL DEFAULT 0 CHECK (ClassCode IN (0, 1, 2)),
    Exp INTEGER NOT NULL,
    Level INTEGER NOT NULL,
    Hp INTEGER NOT NULL,
    Mp INTEGER NOT NULL,
    LocationX INTEGER NOT NULL,
    LocationY INTEGER NOT NULL,
    Gold INTEGER NOT NULL,
    ChannelNum INTEGER NOT NULL DEFAULT 1,
    IsStatus INTEGER NOT NULL DEFAULT 0 CHECK (IsStatus IN (0, 1)),
    IsDelete INTEGER NOT NULL DEFAULT 0 CHECK (IsDelete IN (0, 1))
);

CREATE TABLE IF NOT EXISTS CharacterItem (
    CharacterItemId INTEGER NOT NULL PRIMARY KEY,
    CharacterId INTEGER NOT NULL,
    Code INTEGER NOT NULL,
    Status INTEGER NOT NULL DEFAULT 0,
    EnhanceLevel INTEGER NOT NULL DEFAULT 0,
    Quantity INTEGER NOT NULL DEFAULT 1 CHECK (Quantity >= 1),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId)
);

CREATE TABLE IF NOT EXISTS CharacterEquipment (
    CharacterId INTEGER NOT NULL,
    Slot INTEGER NOT NULL CHECK (Slot BETWEEN 0 AND 6),
    CharacterItemId INTEGER NULL UNIQUE,
    Version INTEGER NOT NULL DEFAULT 0 CHECK (Version >= 0),
    PRIMARY KEY (CharacterId, Slot),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId),
    FOREIGN KEY (CharacterItemId) REFERENCES CharacterItem(CharacterItemId)
);

CREATE TABLE IF NOT EXISTS CharacterLook (
    CharacterId INTEGER NOT NULL PRIMARY KEY,
    Dress INTEGER NOT NULL,
    Pants INTEGER NOT NULL,
    Eye INTEGER NOT NULL,
    HairStyle INTEGER NOT NULL,
    Mustache INTEGER NOT NULL,
    Cloak INTEGER NOT NULL,
    Helmet INTEGER NOT NULL,
    Armor INTEGER NOT NULL,
    IsDelete INTEGER NOT NULL DEFAULT 0 CHECK (IsDelete IN (0, 1)),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId)
);

CREATE TABLE IF NOT EXISTS CharacterRuntime (
    CharacterId INTEGER NOT NULL PRIMARY KEY,
    MapId INTEGER NOT NULL,
    PositionX REAL NOT NULL,
    PositionY REAL NOT NULL,
    StateVersion INTEGER NOT NULL DEFAULT 0,
    OwnerEpoch INTEGER NOT NULL DEFAULT 0,
    OwnerId TEXT NULL CHECK (OwnerId IS NULL OR length(OwnerId) <= 96),
    LeaseExpiresAtUnixMs INTEGER NULL,
    Hp INTEGER NOT NULL DEFAULT 0,
    DeadAtUnixMs INTEGER NOT NULL DEFAULT 0,
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId)
);

CREATE TABLE IF NOT EXISTS OperationReceipt (
    RequestId TEXT NOT NULL PRIMARY KEY CHECK (length(RequestId) = 32),
    Operation TEXT NOT NULL CHECK (length(Operation) <= 32),
    PayloadHash TEXT NOT NULL CHECK (length(PayloadHash) = 64),
    ResponseJson TEXT NOT NULL,
    CompletedAtUnixMs INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS NpcSpawn (
    NpcId INTEGER NOT NULL PRIMARY KEY,
    MapId INTEGER NOT NULL,
    SpawnX REAL NOT NULL,
    SpawnY REAL NOT NULL,
    PatrolX REAL NOT NULL,
    PatrolY REAL NOT NULL,
    MoveSpeed REAL NOT NULL,
    NpcTypeId INTEGER NOT NULL DEFAULT 1,
    Enabled INTEGER NOT NULL CHECK (Enabled IN (0, 1))
);

CREATE TABLE IF NOT EXISTS NpcState (
    NpcId INTEGER NOT NULL PRIMARY KEY,
    PositionX REAL NOT NULL,
    PositionY REAL NOT NULL,
    PatrolTarget INTEGER NOT NULL CHECK (PatrolTarget IN (0, 1)),
    StateVersion INTEGER NOT NULL DEFAULT 0,
    FOREIGN KEY (NpcId) REFERENCES NpcSpawn(NpcId)
);

CREATE TABLE IF NOT EXISTS NpcWorldLease (
    Id INTEGER NOT NULL PRIMARY KEY CHECK (Id = 1),
    OwnerId TEXT NULL CHECK (OwnerId IS NULL OR length(OwnerId) <= 96),
    OwnerEpoch INTEGER NOT NULL DEFAULT 0,
    LeaseExpiresAtUnixMs INTEGER NULL
);

CREATE TABLE IF NOT EXISTS CharacterSkill (
    CharacterId INTEGER NOT NULL,
    SkillId INTEGER NOT NULL,
    SkillLevel INTEGER NOT NULL DEFAULT 1 CHECK (SkillLevel >= 1),
    LearnedAtUnixMs INTEGER NOT NULL,
    PRIMARY KEY (CharacterId, SkillId),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId)
);

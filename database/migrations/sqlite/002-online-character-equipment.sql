ALTER TABLE Character ADD COLUMN BodyType INTEGER NOT NULL DEFAULT 0 CHECK (BodyType IN (0, 1));
ALTER TABLE Character ADD COLUMN ClassCode INTEGER NOT NULL DEFAULT 0 CHECK (ClassCode IN (0, 1, 2));
CREATE TABLE CharacterEquipment (
    CharacterId INTEGER NOT NULL,
    Slot INTEGER NOT NULL CHECK (Slot BETWEEN 0 AND 4),
    CharacterItemId INTEGER NULL UNIQUE,
    Version INTEGER NOT NULL DEFAULT 0 CHECK (Version >= 0),
    PRIMARY KEY (CharacterId, Slot),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId),
    FOREIGN KEY (CharacterItemId) REFERENCES CharacterItem(CharacterItemId)
);
INSERT INTO CharacterEquipment (CharacterId, Slot, CharacterItemId, Version)
SELECT CharacterId, Slot, NULL, 0
FROM Character
CROSS JOIN (SELECT 0 AS Slot UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4);
INSERT INTO SchemaVersion (Version, AppliedAtUnixMs) VALUES (2, $appliedAt);

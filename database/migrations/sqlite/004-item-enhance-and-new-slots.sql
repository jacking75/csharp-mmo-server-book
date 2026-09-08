ALTER TABLE CharacterItem ADD COLUMN EnhanceLevel INTEGER NOT NULL DEFAULT 0;

CREATE TABLE CharacterEquipment_New (
    CharacterId INTEGER NOT NULL,
    Slot INTEGER NOT NULL CHECK (Slot BETWEEN 0 AND 6),
    CharacterItemId INTEGER NULL UNIQUE,
    Version INTEGER NOT NULL DEFAULT 0 CHECK (Version >= 0),
    PRIMARY KEY (CharacterId, Slot),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId),
    FOREIGN KEY (CharacterItemId) REFERENCES CharacterItem(CharacterItemId)
);
INSERT INTO CharacterEquipment_New (CharacterId, Slot, CharacterItemId, Version)
SELECT CharacterId, Slot, CharacterItemId, Version FROM CharacterEquipment;
DROP TABLE CharacterEquipment;
ALTER TABLE CharacterEquipment_New RENAME TO CharacterEquipment;

INSERT INTO CharacterEquipment (CharacterId, Slot, CharacterItemId, Version)
SELECT CharacterId, Slot, NULL, 0
FROM Character
CROSS JOIN (SELECT 5 AS Slot UNION ALL SELECT 6);

INSERT INTO SchemaVersion (Version, AppliedAtUnixMs) VALUES (3, $appliedAt);

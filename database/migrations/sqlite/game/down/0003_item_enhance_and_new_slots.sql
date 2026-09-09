-- 슬롯 5·6에 장착된 아이템은 되돌릴 자리가 없으므로 벗긴 뒤 지운다.
DELETE FROM CharacterEquipment WHERE Slot IN (5, 6);
CREATE TABLE CharacterEquipment_Old (
    CharacterId INTEGER NOT NULL,
    Slot INTEGER NOT NULL CHECK (Slot BETWEEN 0 AND 4),
    CharacterItemId INTEGER NULL UNIQUE,
    Version INTEGER NOT NULL DEFAULT 0 CHECK (Version >= 0),
    PRIMARY KEY (CharacterId, Slot),
    FOREIGN KEY (CharacterId) REFERENCES Character(CharacterId),
    FOREIGN KEY (CharacterItemId) REFERENCES CharacterItem(CharacterItemId)
);
INSERT INTO CharacterEquipment_Old (CharacterId, Slot, CharacterItemId, Version)
SELECT CharacterId, Slot, CharacterItemId, Version FROM CharacterEquipment;
DROP TABLE CharacterEquipment;
ALTER TABLE CharacterEquipment_Old RENAME TO CharacterEquipment;
ALTER TABLE CharacterItem DROP COLUMN EnhanceLevel;

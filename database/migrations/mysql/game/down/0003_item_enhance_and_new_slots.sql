-- 슬롯 5·6에 장착된 아이템은 되돌릴 자리가 없으므로 벗긴 뒤 지운다.
DELETE FROM CharacterEquipment WHERE Slot IN (5, 6);
CREATE TABLE CharacterEquipment_Old (CharacterId BIGINT NOT NULL, Slot TINYINT NOT NULL CHECK (Slot BETWEEN 0 AND 4), CharacterItemId BIGINT NULL UNIQUE, Version BIGINT NOT NULL DEFAULT 0 CHECK (Version >= 0), PRIMARY KEY (CharacterId, Slot), CONSTRAINT FK_CharacterEquipmentOld_Character FOREIGN KEY (CharacterId) REFERENCES `Character`(CharacterId), CONSTRAINT FK_CharacterEquipmentOld_Item FOREIGN KEY (CharacterItemId) REFERENCES CharacterItem(CharacterItemId)) ENGINE=InnoDB;
INSERT INTO CharacterEquipment_Old (CharacterId, Slot, CharacterItemId, Version)
SELECT CharacterId, Slot, CharacterItemId, Version FROM CharacterEquipment;
DROP TABLE CharacterEquipment;
RENAME TABLE CharacterEquipment_Old TO CharacterEquipment;
ALTER TABLE CharacterItem DROP COLUMN EnhanceLevel;

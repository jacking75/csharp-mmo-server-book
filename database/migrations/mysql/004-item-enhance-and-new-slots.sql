ALTER TABLE CharacterItem ADD COLUMN EnhanceLevel INT NOT NULL DEFAULT 0;

CREATE TABLE CharacterEquipment_New (CharacterId BIGINT NOT NULL, Slot TINYINT NOT NULL CHECK (Slot BETWEEN 0 AND 6), CharacterItemId BIGINT NULL UNIQUE, Version BIGINT NOT NULL DEFAULT 0 CHECK (Version >= 0), PRIMARY KEY (CharacterId, Slot), CONSTRAINT FK_CharacterEquipmentNew_Character FOREIGN KEY (CharacterId) REFERENCES `Character`(CharacterId), CONSTRAINT FK_CharacterEquipmentNew_Item FOREIGN KEY (CharacterItemId) REFERENCES CharacterItem(CharacterItemId)) ENGINE=InnoDB;
INSERT INTO CharacterEquipment_New (CharacterId, Slot, CharacterItemId, Version)
SELECT CharacterId, Slot, CharacterItemId, Version FROM CharacterEquipment;
DROP TABLE CharacterEquipment;
RENAME TABLE CharacterEquipment_New TO CharacterEquipment;

INSERT INTO CharacterEquipment (CharacterId, Slot, CharacterItemId, Version)
SELECT CharacterId, slots.Slot, NULL, 0 FROM `Character` CROSS JOIN (SELECT 5 AS Slot UNION ALL SELECT 6) slots;

INSERT INTO SchemaVersion (Version, AppliedAtUnixMs) VALUES (3, @appliedAt);

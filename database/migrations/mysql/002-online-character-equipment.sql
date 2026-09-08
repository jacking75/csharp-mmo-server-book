ALTER TABLE `Character` ADD COLUMN BodyType TINYINT NOT NULL DEFAULT 0 CHECK (BodyType IN (0, 1));
ALTER TABLE `Character` ADD COLUMN ClassCode TINYINT NOT NULL DEFAULT 0 CHECK (ClassCode IN (0, 1, 2));
CREATE TABLE CharacterEquipment (CharacterId BIGINT NOT NULL, Slot TINYINT NOT NULL CHECK (Slot BETWEEN 0 AND 4), CharacterItemId BIGINT NULL UNIQUE, Version BIGINT NOT NULL DEFAULT 0 CHECK (Version >= 0), PRIMARY KEY (CharacterId, Slot), CONSTRAINT FK_CharacterEquipment_Character FOREIGN KEY (CharacterId) REFERENCES `Character`(CharacterId), CONSTRAINT FK_CharacterEquipment_Item FOREIGN KEY (CharacterItemId) REFERENCES CharacterItem(CharacterItemId)) ENGINE=InnoDB;
INSERT INTO CharacterEquipment (CharacterId, Slot, CharacterItemId, Version)
SELECT CharacterId, slots.Slot, NULL, 0 FROM `Character` CROSS JOIN (SELECT 0 AS Slot UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4) slots;
INSERT INTO SchemaVersion (Version, AppliedAtUnixMs) VALUES (2, @appliedAt);

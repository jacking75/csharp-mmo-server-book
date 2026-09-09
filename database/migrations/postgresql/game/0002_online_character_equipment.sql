ALTER TABLE "Character" ADD COLUMN "BodyType" SMALLINT NOT NULL DEFAULT 0 CHECK ("BodyType" IN (0, 1));
ALTER TABLE "Character" ADD COLUMN "ClassCode" SMALLINT NOT NULL DEFAULT 0 CHECK ("ClassCode" IN (0, 1, 2));
CREATE TABLE "CharacterEquipment" ("CharacterId" BIGINT NOT NULL REFERENCES "Character" ("CharacterId"), "Slot" SMALLINT NOT NULL, "CharacterItemId" BIGINT NULL UNIQUE REFERENCES "CharacterItem" ("CharacterItemId"), "Version" BIGINT NOT NULL DEFAULT 0 CHECK ("Version" >= 0), PRIMARY KEY ("CharacterId", "Slot"), CONSTRAINT "CK_CharacterEquipment_Slot" CHECK ("Slot" BETWEEN 0 AND 4));
INSERT INTO "CharacterEquipment" ("CharacterId", "Slot", "CharacterItemId", "Version")
SELECT "CharacterId", slots."Slot", NULL, 0 FROM "Character" CROSS JOIN (SELECT 0 AS "Slot" UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4) slots;

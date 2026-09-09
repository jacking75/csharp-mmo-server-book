ALTER TABLE "CharacterItem" ADD COLUMN "EnhanceLevel" INTEGER NOT NULL DEFAULT 0;
-- 슬롯 상한만 넓히면 되므로 표를 다시 만들지 않는다. SQLite·MySQL은 CHECK 를 따로 갈아 끼울 수 없어 표를 새로 만든다.
ALTER TABLE "CharacterEquipment" DROP CONSTRAINT "CK_CharacterEquipment_Slot";
ALTER TABLE "CharacterEquipment" ADD CONSTRAINT "CK_CharacterEquipment_Slot" CHECK ("Slot" BETWEEN 0 AND 6);
INSERT INTO "CharacterEquipment" ("CharacterId", "Slot", "CharacterItemId", "Version")
SELECT "CharacterId", slots."Slot", NULL, 0 FROM "Character" CROSS JOIN (SELECT 5 AS "Slot" UNION ALL SELECT 6) slots;

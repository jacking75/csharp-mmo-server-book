ALTER TABLE "CharacterItem" ADD COLUMN "EnhanceLevel" INTEGER NOT NULL DEFAULT 0;

CREATE TABLE "CharacterEquipment_New" ("CharacterId" BIGINT NOT NULL REFERENCES "Character" ("CharacterId"), "Slot" SMALLINT NOT NULL CHECK ("Slot" BETWEEN 0 AND 6), "CharacterItemId" BIGINT NULL UNIQUE REFERENCES "CharacterItem" ("CharacterItemId"), "Version" BIGINT NOT NULL DEFAULT 0 CHECK ("Version" >= 0), PRIMARY KEY ("CharacterId", "Slot"));
INSERT INTO "CharacterEquipment_New" ("CharacterId", "Slot", "CharacterItemId", "Version")
SELECT "CharacterId", "Slot", "CharacterItemId", "Version" FROM "CharacterEquipment";
DROP TABLE "CharacterEquipment";
ALTER TABLE "CharacterEquipment_New" RENAME TO "CharacterEquipment";

INSERT INTO "CharacterEquipment" ("CharacterId", "Slot", "CharacterItemId", "Version")
SELECT "CharacterId", slot, NULL, 0 FROM "Character" CROSS JOIN generate_series(5, 6) AS slot;

INSERT INTO "SchemaVersion" ("Version", "AppliedAtUnixMs") VALUES (3, @appliedAt);

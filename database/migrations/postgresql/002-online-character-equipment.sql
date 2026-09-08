ALTER TABLE "Character" ADD COLUMN "BodyType" SMALLINT NOT NULL DEFAULT 0 CHECK ("BodyType" IN (0, 1));
ALTER TABLE "Character" ADD COLUMN "ClassCode" SMALLINT NOT NULL DEFAULT 0 CHECK ("ClassCode" IN (0, 1, 2));
CREATE TABLE "CharacterEquipment" ("CharacterId" BIGINT NOT NULL REFERENCES "Character" ("CharacterId"), "Slot" SMALLINT NOT NULL CHECK ("Slot" BETWEEN 0 AND 4), "CharacterItemId" BIGINT NULL UNIQUE REFERENCES "CharacterItem" ("CharacterItemId"), "Version" BIGINT NOT NULL DEFAULT 0 CHECK ("Version" >= 0), PRIMARY KEY ("CharacterId", "Slot"));
INSERT INTO "CharacterEquipment" ("CharacterId", "Slot", "CharacterItemId", "Version")
SELECT "CharacterId", slot, NULL, 0 FROM "Character" CROSS JOIN generate_series(0, 4) AS slot;
INSERT INTO "SchemaVersion" ("Version", "AppliedAtUnixMs") VALUES (2, @appliedAt);

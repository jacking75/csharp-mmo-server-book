ALTER TABLE "Item" ADD COLUMN "Rarity" INTEGER NOT NULL DEFAULT 1;
UPDATE "Item" SET "Rarity" = 2 WHERE "Code" IN (2102, 2201, 2203, 2402, 2403);
UPDATE "Item" SET "Rarity" = 3 WHERE "Code" IN (2401, 2501, 2503);
UPDATE "Item" SET "Rarity" = 4 WHERE "Code" IN (2502);
INSERT INTO "SchemaVersion" ("Version", "AppliedAtUnixMs") VALUES (2, @appliedAt);

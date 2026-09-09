UPDATE "World" SET "GateWayPort" = '25217' WHERE "WorldId" = 2;
INSERT INTO "SchemaVersion" ("Version", "AppliedAtUnixMs") VALUES (4, @appliedAt);

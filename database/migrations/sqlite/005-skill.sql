CREATE TABLE IF NOT EXISTS Skill (
    SkillId INTEGER NOT NULL PRIMARY KEY,
    Name TEXT NOT NULL,
    ClassCode INTEGER NOT NULL,
    Kind INTEGER NOT NULL,
    Target INTEGER NOT NULL,
    Power INTEGER NOT NULL,
    RangePixels REAL NOT NULL,
    CooldownMs INTEGER NOT NULL,
    DurationMs INTEGER NOT NULL,
    BuffKind INTEGER NOT NULL,
    BuffValue INTEGER NOT NULL,
    RequiredLevel INTEGER NOT NULL,
    Enabled INTEGER NOT NULL DEFAULT 1 CHECK (Enabled IN (0, 1))
);
INSERT INTO SchemaVersion (Version, AppliedAtUnixMs) VALUES (3, $appliedAt);

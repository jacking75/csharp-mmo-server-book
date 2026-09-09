ALTER TABLE Account
    ADD COLUMN HashAlgorithm VARCHAR(32) NOT NULL DEFAULT 'sha256',
    ADD COLUMN HashParams VARCHAR(64) NOT NULL DEFAULT '',
    ADD COLUMN HashVersion INT NOT NULL DEFAULT 1;
INSERT INTO SchemaVersion (Version, AppliedAtUnixMs) VALUES (2, @appliedAt);

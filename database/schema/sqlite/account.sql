CREATE TABLE IF NOT EXISTS SchemaVersion (
    Version INTEGER NOT NULL PRIMARY KEY,
    AppliedAtUnixMs INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS Account (
    AccountId INTEGER NOT NULL PRIMARY KEY,
    Email TEXT NOT NULL COLLATE BINARY UNIQUE CHECK (length(Email) BETWEEN 1 AND 50),
    SaltValue TEXT NOT NULL CHECK (length(SaltValue) = 64),
    HashedPassword TEXT NOT NULL CHECK (length(HashedPassword) = 64)
);

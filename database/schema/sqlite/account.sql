CREATE TABLE IF NOT EXISTS SchemaVersion (
    Version INTEGER NOT NULL PRIMARY KEY,
    AppliedAtUnixMs INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS Account (
    AccountId INTEGER NOT NULL PRIMARY KEY,
    Email TEXT NOT NULL COLLATE BINARY UNIQUE CHECK (length(Email) BETWEEN 1 AND 50),
    SaltValue TEXT NOT NULL CHECK (length(SaltValue) = 64),
    HashedPassword TEXT NOT NULL CHECK (length(HashedPassword) = 64),
    -- 해시 방식을 행마다 들고 있어야 정책을 바꿔도 기존 계정이 로그인할 수 있다(S01).
    HashAlgorithm TEXT NOT NULL DEFAULT 'sha256',
    HashParams TEXT NOT NULL DEFAULT '',
    HashVersion INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS SchemaVersion (
    Version BIGINT NOT NULL PRIMARY KEY,
    AppliedAtUnixMs BIGINT NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

CREATE TABLE IF NOT EXISTS Account (
    AccountId BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    Email VARCHAR(50) NOT NULL UNIQUE,
    SaltValue CHAR(64) NOT NULL,
    HashedPassword CHAR(64) NOT NULL,
    -- 해시 방식을 행마다 들고 있어야 정책을 바꿔도 기존 계정이 로그인할 수 있다(S01).
    HashAlgorithm VARCHAR(32) NOT NULL DEFAULT 'sha256',
    HashParams VARCHAR(64) NOT NULL DEFAULT '',
    HashVersion INT NOT NULL DEFAULT 1
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

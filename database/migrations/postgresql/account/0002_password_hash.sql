-- 해시 방식을 행마다 들고 있어야 정책을 바꿔도 기존 계정이 로그인할 수 있다(S01).
ALTER TABLE "Account"
    ADD COLUMN "HashAlgorithm" VARCHAR(32) NOT NULL DEFAULT 'sha256',
    ADD COLUMN "HashParams" VARCHAR(64) NOT NULL DEFAULT '',
    ADD COLUMN "HashVersion" INT NOT NULL DEFAULT 1;

-- 새 PostgreSQL 개발 DB는 database/schema/postgresql의 전체 스키마 뒤 이 버전을 기록한다.
INSERT INTO "SchemaVersion" ("Version", "AppliedAtUnixMs") VALUES (1, @appliedAt);

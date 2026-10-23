-- 점검 상태의 원본(O8). 예전에는 Redis 키 하나(ops:maintenance)에만 있어서 Redis를 영속화 없이 재시작하면
-- 운영자가 켠 점검이 조용히 풀렸다. 이제 이 표가 원본이고 Redis는 로그인이 읽는 빠른 사본이다.
-- 행은 하나뿐이다(Id = 1). 상태 전체를 JSON으로 둔다 — 안내 문구와 화이트리스트가 함께 바뀌는 한 덩어리라서 열로 쪼갤 이유가 없다.
CREATE TABLE MaintenanceState (
    Id TINYINT NOT NULL PRIMARY KEY CHECK (Id = 1),
    StateJson TEXT NOT NULL,
    UpdatedAtUnixMs BIGINT NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;

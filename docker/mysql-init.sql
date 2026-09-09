-- compose 가 MySQL 을 처음 만들 때 한 번 돈다(O02). 마이그레이션은 표를 만들지만 DB 자체는 만들지 않는다 —
-- 상용에서 DB 생성은 DBA 의 몫이고, 서비스 계정에 CREATE DATABASE 권한을 주지 않기 때문이다.
CREATE DATABASE IF NOT EXISTS mmorpg_account CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;
CREATE DATABASE IF NOT EXISTS mmorpg_master CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;
CREATE DATABASE IF NOT EXISTS mmorpg_game_world_1 CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;
CREATE DATABASE IF NOT EXISTS mmorpg_log CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;

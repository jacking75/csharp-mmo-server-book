-- 아이템 번호(CharacterItemId)를 DB 자동 증가 대신 이 표에서 구간 단위로 내준다.
--
-- Field 는 드롭·구매 아이템을 DB 응답 전에 가방에 넣으므로 번호를 미리 알아야 한다. 그래서 Field 가 번호 구간을 받아 두고,
-- 그 번호 그대로 넣으라고 DBWorker 에 보낸다. 우편·퀘스트·GM 지급처럼 DBWorker 가 직접 넣는 아이템도 이 표에서 번호를 받는다.
-- 실제 번호는 (월드 번호 << 40) | NextValue 다(SharedWorld.ItemIds). 게임 DB 가 월드마다 따로이므로 월드 번호가 전체 유일성을 만든다.
--
-- 이 마이그레이션 전에 자동 증가로 만든 아이템은 번호 앞자리가 0 이라 새 번호와 겹치지 않는다. 다만 그 옛 번호는
-- 월드끼리는 겹칠 수 있다(각 월드 DB 가 1 부터 셌다).
CREATE TABLE "ItemIdSequence" ("SequenceId" INTEGER NOT NULL PRIMARY KEY, "NextValue" BIGINT NOT NULL CHECK ("NextValue" >= 1));
INSERT INTO "ItemIdSequence" ("SequenceId", "NextValue") VALUES (1, 1);

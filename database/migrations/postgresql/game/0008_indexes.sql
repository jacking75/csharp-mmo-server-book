-- 조회 조건에 맞는 색인(X03). 여기 있는 넷은 전부 실제 질의에서 나왔다 —
-- 쓰기 비용을 치르는 물건이라 "있으면 좋을 것 같은" 색인은 만들지 않는다.
--
-- 1) 캐릭터 목록·입장이 계정으로 찾는다. IsDelete·IsStatus까지 넣어 색인만으로 걸러진다.
CREATE INDEX "IX_Character_Account" ON "Character" ("AccountId", "IsDelete", "IsStatus");
-- 2) 인벤토리 조회는 이 프로젝트에서 가장 자주 도는 질의다(장비·상점·우편·거래·드롭).
--    Code까지 넣은 이유는 스택 아이템을 찾는 질의가 CharacterId+Status+Code로 좁히기 때문이다.
CREATE INDEX "IX_CharacterItem_Character" ON "CharacterItem" ("CharacterId", "Status", "Code");
-- 3) Field가 기동할 때 자기 맵의 배치만 읽는다.
CREATE INDEX "IX_NpcSpawn_Map" ON "NpcSpawn" ("MapId", "Enabled");
-- 4) 길드장 여부 판정이 LeaderCharacterId로 역방향으로 찾는다.
CREATE INDEX "IX_Guild_Leader" ON "Guild" ("LeaderCharacterId");

-- InnoDB 는 외래 키마다 색인을 요구한다. CharacterItem.CharacterId 의 외래 키가 쓰던 자동 색인은
-- 0008 에서 IX_CharacterItem_Character 를 만드는 순간 그것에 자리를 내주고 사라진다(선행 열이 같기 때문).
-- 그래서 여기서 그냥 지우면 "외래 키에 필요한 색인" 이라며 거절당한다.
-- 자동 색인이 원래 쓰던 이름(제약 이름)으로 되살린 뒤 지운다 — 되돌린 결과가 0008 이전과 같아진다.
CREATE INDEX FK_CharacterItem_Character ON CharacterItem (CharacterId);
DROP INDEX IX_Guild_Leader ON Guild;
DROP INDEX IX_NpcSpawn_Map ON NpcSpawn;
DROP INDEX IX_CharacterItem_Character ON CharacterItem;
DROP INDEX IX_Character_Account ON `Character`;

-- 복합 색인을 추가하면 InnoDB가 외래 키의 기존 보조 색인을 내부적으로 대체한다. 복합 색인을 바로
-- 지울 수 없으므로 제약을 잠시 내리고, 색인을 지운 뒤 같은 제약을 다시 만들어 단일 열 색인을 복원한다.
ALTER TABLE CharacterItem DROP FOREIGN KEY FK_CharacterItem_Character;
DROP INDEX IX_Guild_Leader ON Guild;
DROP INDEX IX_NpcSpawn_Map ON NpcSpawn;
DROP INDEX IX_CharacterItem_Character ON CharacterItem;
DROP INDEX IX_Character_Account ON `Character`;
ALTER TABLE CharacterItem ADD CONSTRAINT FK_CharacterItem_Character
    FOREIGN KEY (CharacterId) REFERENCES `Character`(CharacterId);

-- 캐릭터별 퀘스트 진행(C05).
-- 진행도는 처치 보상 트랜잭션 안에서 함께 갱신한다. 이미 그 트랜잭션이 열려 있으므로
-- 왕복이 늘지 않고, 보상과 진행도가 따로 커밋되어 어긋나는 일도 없다.
CREATE TABLE CharacterQuest (CharacterId BIGINT NOT NULL, QuestId INT NOT NULL, Progress INT NOT NULL DEFAULT 0, Status INT NOT NULL DEFAULT 0 CHECK (Status IN (0, 1, 2)), AcceptedAtUnixMs BIGINT NOT NULL, CompletedAtUnixMs BIGINT NOT NULL DEFAULT 0, PRIMARY KEY (CharacterId, QuestId), CONSTRAINT FK_CharacterQuest_Character FOREIGN KEY (CharacterId) REFERENCES `Character`(CharacterId)) ENGINE=InnoDB;

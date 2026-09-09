-- 퀘스트 정의(C05). 기획 자료라 Master DB 에 둔다. 값만 바꾸면 서버 재배포 없이 내용이 바뀐다.
CREATE TABLE Quest (
    QuestId INTEGER NOT NULL PRIMARY KEY,
    Name TEXT NOT NULL,
    Kind INTEGER NOT NULL DEFAULT 0,
    TargetId INTEGER NOT NULL,
    TargetCount INTEGER NOT NULL CHECK (TargetCount >= 1),
    RequiredLevel INTEGER NOT NULL DEFAULT 1,
    RewardExp INTEGER NOT NULL DEFAULT 0,
    RewardGold INTEGER NOT NULL DEFAULT 0,
    RewardItemCode INTEGER NOT NULL DEFAULT 0,
    Enabled INTEGER NOT NULL DEFAULT 1 CHECK (Enabled IN (0, 1))
);

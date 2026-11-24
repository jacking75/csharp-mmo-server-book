namespace DataPipeline;

// 기획 CSV 한 줄씩을 담는 행 타입들. Line 은 오류를 알릴 때 쓰는 CSV 줄 번호다.
public sealed record WorldRow(int WorldId, string WorldName, string GatewayIp, string GatewayPort, int Line = 0);

public sealed record CharacterInfoRow(int Code, int Exp, int Level, int Hp, int Mp, int LocationX, int LocationY, long Gold);

public sealed record LevelRow(int Code, int Level, int Attack, int Defence, int Hp, int Mp, long NeedExp);

public sealed record BasicLookRow(int Code, int Type, string Name, int Line = 0);

public sealed record ItemTypeRow(int Code, int Type, string Name, int Line = 0);

public sealed record ItemRow(int Code, string Type, string Name, int Hp, int Mp, int LimitLevel, int Attack, int Defence,
    int ImageNumber, int Rarity, int MaxStack, int Tradable, int Line, int Price = 0);

public sealed record ClassStatRow(int ClassCode, int Level, int MaxHp, int Attack, int Defence,
    double MoveSpeed, double AttackRange, int AttackCooldownMs, int Line = 0);

public sealed record LevelExpRow(int Level, long NeedExp, int Line = 0);

public sealed record NpcTypeRow(int NpcTypeId, string Name, int MaxHp, int Attack, int Defence,
    int ExpReward, int GoldReward, int RespawnMs, int AttackCooldownMs, int Line = 0);

public sealed record NpcDropRow(int NpcTypeId, int ItemCode, int Permille, int Line);

public sealed record SkillRow(int SkillId, string Name, int ClassCode, int Kind, int Target, int Power, double RangePixels,
    int CooldownMs, int DurationMs, int BuffKind, int BuffValue, int RequiredLevel, int Enabled, int Line = 0);

public sealed record QuestRow(int QuestId, string Name, int Kind, int TargetId, int TargetCount, int RequiredLevel,
    int RewardExp, int RewardGold, int RewardItemCode, int Enabled, int Line);

public sealed record NpcSpawnRow(int WorldId, long NpcId, int MapId, int NpcTypeId, float SpawnX, float SpawnY,
    float PatrolX, float PatrolY, float MoveSpeed, int Line);

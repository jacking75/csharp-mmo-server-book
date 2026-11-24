using System.Collections.Generic;

namespace SharedProtocol;

public enum QuestCommand : byte
{
    List = 0,
    Accept = 1,
    Complete = 2,
}

public enum QuestStatus
{
    /// <summary>진행 중.</summary>
    Active = 0,

    /// <summary>목표를 채웠다. 보상을 받을 수 있다.</summary>
    Completable = 1,

    /// <summary>보상까지 받았다.</summary>
    Rewarded = 2,
}

public enum QuestResult : short
{
    None = 0,
    InvalidRequest = 1,
    NotFound = 2,
    AlreadyAccepted = 3,
    LevelTooLow = 4,
    NotCompletable = 5,
    InventoryFull = 6,
    Unavailable = 7,
    RequestConflict = 8,
}

/// <summary>퀘스트 정의. Master DB의 Quest 표를 그대로 읽어 온다.</summary>
public sealed class QuestData
{
    public int QuestId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>0 = NPC 처치. 지금은 이 한 종류뿐이다.</summary>
    public int Kind { get; set; }

    /// <summary>처치 대상 NpcTypeId.</summary>
    public int TargetId { get; set; }

    public int TargetCount { get; set; }
    public int RequiredLevel { get; set; }
    public int RewardExp { get; set; }
    public int RewardGold { get; set; }
    public int RewardItemCode { get; set; }
    public string RewardItemName { get; set; } = string.Empty;
    public string RewardItemType { get; set; } = string.Empty;
    public int RewardItemImage { get; set; }
}

public sealed class QuestProgressData
{
    public int QuestId { get; set; }
    public int Progress { get; set; }
    public int Status { get; set; }
}

public sealed class QuestListRequestData
{
    public int WorldId { get; set; }
    public long CharacterId { get; set; }
}

/// <summary>정의와 진행도를 함께 준다. 클라이언트가 두 번 물어볼 이유가 없다.</summary>
public sealed class QuestListData
{
    public List<QuestData> Quests { get; set; } = [];
    public List<QuestProgressData> Progress { get; set; } = [];
}

public sealed class QuestCommandRequestData
{
    public int WorldId { get; set; }
    public string CommandId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public byte Command { get; set; }
    public int QuestId { get; set; }
}

public sealed class QuestCommandResultData
{
    public List<int> LearnedSkillIds { get; set; } = [];
    public int QuestId { get; set; }
    public int Status { get; set; }
    public int Progress { get; set; }

    /// <summary>완료 보상으로 받은 경험치. Field는 이 값을 더해 레벨을 다시 계산한다 — 아래 절대값에는 다른 사람의 처치로 받은
    /// 파티 경험치가 섞여 있을 수 있어서다.</summary>
    public long ExpGained { get; set; }

    /// <summary>완료 보상으로 오른 값. 수락에서는 0이다.</summary>
    public int Level { get; set; }
    public long Exp { get; set; }
    public long Gold { get; set; }
    public int RewardItemCode { get; set; }
}

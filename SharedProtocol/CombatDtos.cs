using System.Collections.Generic;

namespace SharedProtocol;

/// <summary>
/// 전투·성장 수치의 원본은 Master DB의 표다. 서버는 이 DTO로 표를 그대로 읽어 온다.
/// 값을 바꾸거나 행을 추가하면 서버를 다시 시작할 때 밸런스가 바뀐다.
/// </summary>
public sealed class ClassStatData
{
    public byte ClassCode { get; set; }
    public int Level { get; set; }
    public int MaxHp { get; set; }
    public int Attack { get; set; }
    public int Defence { get; set; }
    /// <summary>초당 이동 거리(픽셀).</summary>
    public float MoveSpeed { get; set; }
    /// <summary>기본 공격이 닿는 거리(픽셀).</summary>
    public float AttackRange { get; set; }
    public int AttackCooldownMs { get; set; }
}

/// <summary>이 레벨에서 다음 레벨로 가는 데 필요한 경험치.</summary>
public sealed class LevelExpData
{
    public int Level { get; set; }
    public long NeedExp { get; set; }
}

public sealed class NpcTypeData
{
    public int NpcTypeId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int MaxHp { get; set; }
    public int Attack { get; set; }
    public int Defence { get; set; }
    public int ExpReward { get; set; }
    public int GoldReward { get; set; }
    public int RespawnMs { get; set; }
    public int AttackCooldownMs { get; set; }
}

/// <summary>NpcTypeId를 처치했을 때 ItemCode가 나올 확률(천분율).</summary>
public sealed class DropEntryData
{
    public int NpcTypeId { get; set; }
    public int ItemCode { get; set; }
    public int Permille { get; set; }
}

public sealed class CombatCatalogRequest { public int WorldId { get; set; } }

public sealed class CombatCatalogData
{
    public List<ClassStatData> ClassStats { get; set; } = [];
    public List<LevelExpData> LevelExps { get; set; } = [];
    public List<NpcTypeData> NpcTypes { get; set; } = [];
    public List<DropEntryData> Drops { get; set; } = [];
}

/// <summary>Field가 자기가 맡은 맵의 NPC 배치를 읽어 올 때 쓴다. lease가 필요 없는 읽기 전용 조회다.</summary>
public sealed class NpcSpawnCatalogRequest
{
    public int WorldId { get; set; }
    public List<int> MapIds { get; set; } = [];
}

public sealed class NpcSpawnCatalogData { public List<NpcSpawnData> Npcs { get; set; } = []; }

/// <summary>
/// NPC 한 마리 처치에 대한 보상 요청이다. RequestId가 곧 멱등 키이며 처치마다 하나로 정해진다.
/// 경험치·레벨업·골드·아이템 지급을 한 트랜잭션에서 처리한다.
///
/// Field는 이 보상을 <b>이미 메모리에 반영한 뒤</b> 보낸다. 그래서 아이템은 "무엇을 줄지"가 아니라
/// "어느 칸에 쌓았고 어떤 번호로 새로 넣었는지"(<see cref="Items"/>)를 그대로 싣고, DBWorker는 그 결과가 DB에서도
/// 성립하는지 확인한 뒤 같은 모양으로 쓴다. 성립하지 않으면 보상 전체를 거절하고, Field는 메모리를 되돌린다.
/// </summary>
public sealed class CombatRewardRequest
{
    public int WorldId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public byte ClassCode { get; set; }

    /// <summary>처치한 NPC의 종류. 퀘스트 진행도를 이 값으로 판정한다.</summary>
    public int NpcTypeId { get; set; }

    public int Exp { get; set; }
    public int Gold { get; set; }
    /// <summary>한 번의 처치로 받을 수 있는 아이템 수의 상한. Field가 굴린 드롭을 이 수로 자르고, DBWorker는 넘는 요청을 입력 오류로 본다.</summary>
    public const int MaxItemCodes = 8;

    /// <summary>Field가 가방에 넣은 드롭. 인벤토리가 가득 차 넣지 못한 드롭은 여기 없다.</summary>
    public List<ItemGrantData> Items { get; set; } = [];

    /// <summary>
    /// 경험치를 함께 나눌 파티원. 처치자는 여기 넣지 않는다.
    /// <b>같은 Field에서 사거리 안에 있는 파티원만</b> 담긴다 — 그 제약이 있어야 Field가 결과를
    /// 자기 메모리에 바로 반영하고 각자에게 알릴 수 있다. 맵을 넘는 분배는 하지 않는다.
    /// </summary>
    public List<long> PartyMemberIds { get; set; } = [];
}

/// <summary>
/// 드롭 아이템 한 개를 가방 어디에 넣었는가. 둘 중 하나만 0이 아니다.
/// <see cref="StackOnItemId"/>면 그 칸에 1개를 쌓았고, <see cref="NewItemId"/>면 그 번호로 새 칸(수량 1)을 만들었다.
/// </summary>
public sealed class ItemGrantData
{
    public int ItemCode { get; set; }
    public long StackOnItemId { get; set; }
    public long NewItemId { get; set; }
}

/// <summary>파티원 한 명이 받은 몫. 골드·아이템은 나누지 않는다 — 처치자에게만 간다.</summary>
public sealed class PartyRewardData
{
    public long CharacterId { get; set; }
    public int Level { get; set; }
    public long Exp { get; set; }
    public long NeedExp { get; set; }
    public bool LeveledUp { get; set; }
    public List<int> LearnedSkillIds { get; set; } = [];
}

public sealed class CombatRewardData
{
    public int Level { get; set; }
    public long Exp { get; set; }
    /// <summary>다음 레벨까지 필요한 경험치. 최고 레벨이면 0이다.</summary>
    public long NeedExp { get; set; }
    public long Gold { get; set; }
    public bool LeveledUp { get; set; }
    public List<int> GrantedItemCodes { get; set; } = [];
    /// <summary>레벨업으로 새로 습득한 스킬.</summary>
    public List<int> LearnedSkillIds { get; set; } = [];

    /// <summary>파티원이 나눠 받은 경험치 결과. 파티가 없으면 비어 있다.</summary>
    public List<PartyRewardData> PartyRewards { get; set; } = [];
}

public sealed class ItemDiscardRequest
{
    public int WorldId { get; set; }
    public string CommandId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public long CharacterItemId { get; set; }
}

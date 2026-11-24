using System.Collections.Generic;

namespace SharedProtocol;

/// <summary>
/// 아이템 정의(Master DB의 Item). Field가 기동 때 읽어 둔다 — 구매·드롭을 DB 응답 전에 가방에 넣으려면
/// 가격·칸·스택 상한·레벨 제한을 Field가 먼저 알아야 하기 때문이다.
/// </summary>
public sealed class ItemMasterData
{
    public int Code { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>장착할 수 있는 칸. <see cref="EquipmentItemData.NoSlot"/>이면 장착하지 못하는 재료다.</summary>
    public byte Slot { get; set; }
    public int ImageNumber { get; set; }
    public int LimitLevel { get; set; }
    public int Rarity { get; set; }
    public int Attack { get; set; }
    public int Defence { get; set; }
    public int MaxStack { get; set; }
    public int Price { get; set; }
    public bool Tradable { get; set; }
}

public sealed class ItemCatalogRequest { public int WorldId { get; set; } }

public sealed class ItemCatalogData
{
    /// <summary>가방에 들어갈 수 있는 아이템 정의 전체. 캐릭터 외형 아이템(BasicLook)은 빠진다.</summary>
    public List<ItemMasterData> Items { get; set; } = [];

    /// <summary>캐릭터 한 명이 가질 수 있는 칸 수. DBWorker 설정이 원본이고, Field는 같은 값으로 미리 판정한다.</summary>
    public int InventoryCapacity { get; set; }
}

/// <summary>아이템 번호 구간을 받아 간다. 받은 번호는 쓰지 않아도 돌려주지 않는다 — 번호에 빈칸이 생길 뿐 겹치지는 않는다.</summary>
public sealed class ItemIdReserveRequest
{
    public int WorldId { get; set; }
    public int Count { get; set; }
}

/// <summary>[<see cref="First"/>, <see cref="First"/> + <see cref="Count"/>) 구간의 아이템 번호. 월드 번호가 이미 붙어 있다.</summary>
public sealed class ItemIdBlockData
{
    public long First { get; set; }
    public int Count { get; set; }
}

using SharedProtocol;

namespace FieldServer.World;

/// <summary>
/// 아이템 정의와 가방 크기. Field가 기동 때 한 번 읽는다.
/// 드롭·구매 아이템을 DB 응답 전에 가방에 넣으려면 칸·스택 상한·가격·레벨 제한을 Field가 먼저 알아야 한다.
/// </summary>
public sealed class ItemCatalog
{
    private volatile IReadOnlyDictionary<int, ItemMasterData> _items = new Dictionary<int, ItemMasterData>();

    public bool Loaded { get; private set; }

    /// <summary>캐릭터 한 명이 가질 수 있는 칸 수. DBWorker 설정이 원본이다.</summary>
    public int InventoryCapacity { get; private set; }

    public void Load(ItemCatalogData data)
    {
        _items = data.Items.ToDictionary(item => item.Code);
        InventoryCapacity = data.InventoryCapacity;
        Loaded = true;
    }

    public bool TryGet(int code, out ItemMasterData item) => _items.TryGetValue(code, out item!);

    /// <summary>새 칸 하나. DBWorker가 가방을 읽어 만드는 모양(CharacterRepository.BuildInventory)과 같은 값을 채운다.</summary>
    public static EquipmentItemData NewItem(long itemId, ItemMasterData master, int quantity) => new()
    {
        CharacterItemId = itemId,
        Code = master.Code,
        Slot = master.Slot,
        Name = master.Name,
        ResourceVariant = master.ImageNumber,
        LimitLevel = master.LimitLevel,
        Rarity = master.Rarity,
        Attack = master.Attack,
        Defence = master.Defence,
        Quantity = quantity,
        MaxStack = master.MaxStack,
    };
}

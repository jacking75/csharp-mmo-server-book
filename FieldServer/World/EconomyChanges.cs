using SharedProtocol;
using SharedWorld;

namespace FieldServer.World;

/// <summary>
/// 메모리에 먼저 반영하고 DB에 보내는 변경 하나. 같은 변경을 두 번 적용한다 — 보내기 전에 "보이는 상태"에, DB가 반영했다고
/// 알려 오면 "확인된 상태"에. 그래서 적용은 같은 입력에 늘 같은 결과를 내야 하고, DBWorker가 같은 요청에 하는 일과 같아야 한다.
/// </summary>
public abstract class EconomyChange
{
    /// <summary>성립하면 상태를 바꾸고 true. 성립하지 않으면 false — 이때 바뀐 상태는 버려질 사본이다.</summary>
    public abstract bool TryApply(EconomyState state, EconomyRules rules);
}

/// <summary>경험치만 받는다. 다른 사람의 처치로 받는 파티 몫이 이것이다.</summary>
public sealed class ExpGain(long exp) : EconomyChange
{
    public override bool TryApply(EconomyState state, EconomyRules rules)
    {
        state.GainExp(exp, rules);
        return true;
    }
}

/// <summary>처치 보상 — 파티와 나눈 뒤 내 몫의 경험치, 골드, 드롭. 드롭은 어느 칸에 쌓고 어떤 번호로 새로 넣을지까지 정해져 있다.</summary>
public sealed class KillReward(long exp, long gold, IReadOnlyList<ItemGrantData> items) : EconomyChange
{
    public override bool TryApply(EconomyState state, EconomyRules rules)
    {
        if (!GoldMath.TryAdd(state.Gold, gold, out var total))
        {
            return false;
        }

        state.Gold = total;
        state.GainExp(exp, rules);
        return items.All(item => Grant(state, item, rules));
    }

    private static bool Grant(EconomyState state, ItemGrantData grant, EconomyRules rules)
    {
        if (!rules.Items.TryGet(grant.ItemCode, out var master))
        {
            return false;
        }

        if (grant.StackOnItemId > 0)
        {
            var stack = state.Item(grant.StackOnItemId);
            if (stack is null || stack.Code != grant.ItemCode || stack.Quantity >= master.MaxStack)
            {
                return false;
            }

            stack.Quantity++;
            return true;
        }

        if (state.Items.Count >= rules.Items.InventoryCapacity || state.Item(grant.NewItemId) is not null)
        {
            return false;
        }

        state.Items.Add(ItemCatalog.NewItem(grant.NewItemId, master, 1));
        return true;
    }
}

/// <summary>장비 칸 하나를 바꾼다. 0이면 벗는다. DBWorker의 장착 검사(CanEquipAsync)와 같은 조건을 본다.</summary>
public sealed class EquipmentSwap(byte slot, long itemId, long expectedVersion) : EconomyChange
{
    public override bool TryApply(EconomyState state, EconomyRules rules)
    {
        var target = state.Equipped.FirstOrDefault(value => value.Slot == slot);
        if (target is null || target.Version != expectedVersion)
        {
            return false;
        }

        if (itemId != 0)
        {
            var item = state.Item(itemId);
            if (item is null || item.Slot != slot || item.LimitLevel > state.Level)
            {
                return false;
            }
        }

        target.CharacterItemId = itemId;
        target.Version++;
        state.RefreshAppearance();
        return true;
    }
}

/// <summary>아이템 한 칸을 버린다. 장착 중이면 버리지 못한다.</summary>
public sealed class ItemDiscard(long itemId) : EconomyChange
{
    public override bool TryApply(EconomyState state, EconomyRules rules)
    {
        var item = state.Item(itemId);
        return item is not null && !state.IsEquipped(itemId) && state.Items.Remove(item);
    }
}

/// <summary>상점에서 산다. 가격은 아이템 정의에서 읽고, 새 칸은 미리 받은 번호로 만든다.</summary>
public sealed class ShopPurchase(int itemCode, int quantity, IReadOnlyList<long> newItemIds) : EconomyChange
{
    public override bool TryApply(EconomyState state, EconomyRules rules)
    {
        if (!rules.Items.TryGet(itemCode, out var master) || master.Price <= 0 || !master.Tradable)
        {
            return false;
        }

        var cost = ShopPrice.BuyCost(master.Price, quantity);
        if (state.Gold < cost || newItemIds.Count != ShopPrice.Slots(quantity, master.MaxStack)
            || state.Items.Count + newItemIds.Count > rules.Items.InventoryCapacity)
        {
            return false;
        }

        state.Gold -= cost;
        var remaining = quantity;
        foreach (var itemId in newItemIds)
        {
            var stack = Math.Min(remaining, master.MaxStack);
            state.Items.Add(ItemCatalog.NewItem(itemId, master, stack));
            remaining -= stack;
        }

        return true;
    }
}

/// <summary>상점에 판다. 판매가는 그 칸의 수량 전체로 계산한다. 장착 중이면 팔지 못한다.</summary>
public sealed class ShopSale(long itemId) : EconomyChange
{
    public override bool TryApply(EconomyState state, EconomyRules rules)
    {
        var item = state.Item(itemId);
        if (item is null || state.IsEquipped(itemId) || !rules.Items.TryGet(item.Code, out var master) || !master.Tradable
            || !GoldMath.TryAdd(state.Gold, ShopPrice.SellEarning(master.Price, item.Quantity), out var total))
        {
            return false;
        }

        state.Items.Remove(item);
        state.Gold = total;
        return true;
    }
}

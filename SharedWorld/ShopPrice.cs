namespace SharedWorld;

/// <summary>상점 가격 규칙. Field가 구매·판매를 메모리에 먼저 반영하고 DBWorker가 같은 값을 DB에 쓰므로 한 곳에 둔다.</summary>
public static class ShopPrice
{
    /// <summary>판매가는 구매가의 이 비율이다(천분율). 사고파는 것을 반복해 골드를 늘리지 못하게 한다.</summary>
    public const int SellPermille = 500;

    public static long BuyCost(int price, int quantity) => (long)price * quantity;

    public static long SellEarning(int price, int quantity) => (long)price * quantity * SellPermille / 1000;

    /// <summary>수량을 스택 상한 단위로 나눌 때 필요한 칸 수.</summary>
    public static int Slots(int quantity, int maxStack) => (quantity + maxStack - 1) / maxStack;
}

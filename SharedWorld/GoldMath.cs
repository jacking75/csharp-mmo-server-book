namespace DBWorkerServer;

/// <summary>
/// 골드 가산. 이 프로젝트는 <c>CheckForOverflowUnderflow</c>를 켜지 않아 <c>long</c> 덧셈이 넘치면 조용히 음수로 돈다.
/// 음수 골드는 DB의 <c>CHECK (Gold &gt;= 0)</c>가 마지막에 막지만, 막히기 전에 코드가 먼저 거절해야 오류가 의미 있는 응답이 된다.
/// </summary>
internal static class GoldMath
{
    /// <summary>두 값을 더한다. 넘치거나 음수가 되면 false이고 <paramref name="total"/>은 쓰면 안 된다.</summary>
    public static bool TryAdd(long balance, long amount, out long total)
    {
        total = unchecked(balance + amount);
        return balance >= 0 && amount >= 0 && total >= balance;
    }
}

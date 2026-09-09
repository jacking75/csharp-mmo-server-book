namespace FieldServer.World;

/// <summary>
/// 피해 계산은 이 두 함수가 전부다. 플레이어→NPC, NPC→플레이어가 같은 식을 쓴다.
/// 크리티컬·명중·회피·속성은 일부러 넣지 않았다 — 공격과 방어 두 축만으로 공식의 자리를 만든다(G02).
/// 클라이언트가 보낸 피해량은 어떤 경로로도 쓰지 않는다.
/// </summary>
public static class CombatFormula
{
    /// <summary>공격에서 방어를 뺀다. 방어가 아무리 높아도 최소 1은 들어가야 전투가 교착되지 않는다.</summary>
    public static int Damage(int attack, int defence) => Math.Max(1, attack - defence);

    /// <summary>방어 버프처럼 백분율로 깎는 감소를 적용한다. 여기서도 최소 1은 남긴다.</summary>
    public static int Reduce(int damage, int percent) => Math.Max(1, damage - damage * percent / 100);
}

using System.Diagnostics;

namespace SharedObservability;

/// <summary>
/// 요청이 없는 배경 루프(게임 로그 전송, 표 읽기 재시도)가 한 번 일할 때 쓰는 추적 단위다.
/// 이것이 없으면 그 일의 로그는 상관 ID가 비고, 호출한 DBWorker는 매번 새 ID를 만들어 같은 사건이 서버마다 다른 ID로 흩어진다.
/// 여기서 새 루트 span을 열면 그 안의 로그와 나가는 HTTP 호출(<c>traceparent</c>)이 같은 ID를 공유한다.
/// 50ms 게임 루프 안에서는 쓰지 않는다 — 비용이 측정 대상을 왜곡한다. 초 단위 이하로 도는 배경 일감에만 쓴다.
/// </summary>
public static class BackgroundActivity
{
    public const string SourceName = "MMORPG.Background";

    private static readonly ActivitySource Source = new(SourceName);

    /// <summary>
    /// 새 루트 span을 연다. 이미 어떤 span 안이면 그 span의 자식이 되지 않게 부모를 끊는다(주기 일감이 요청 하나에 매달리지 않게).
    /// 추적이 꺼져 듣는 쪽이 없으면 null이고, 호출 쪽은 <c>using var</c>로 받아 그대로 두면 된다.
    /// </summary>
    public static Activity? Start(string name)
        => Source.StartActivity(name, ActivityKind.Internal, parentContext: default);
}

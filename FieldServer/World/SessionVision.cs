namespace FieldServer.World;

/// <summary>
/// 한 세션이 "지금까지 무엇을 얼마만큼 알고 있는가"다(N02).
///
/// 담는 것은 전송한 값 자체다. 전송한 값을 들고 있으면 이번 tick의 진짜 상태와 비교하는 것만으로
/// Enter·Delta·Leave가 그대로 나온다. 사건을 큐에 쌓아 두는 방식과 달리, 보내지 못한 주기를
/// 통째로 건너뛰어도 다음 주기가 알아서 밀린 차이를 한 번에 담는다 — 느린 세션의 위치 delta 병합이
/// 따로 구현할 것 없이 여기서 나온다.
///
/// Field 게임 루프 스레드에서만 만진다.
/// </summary>
public sealed class SessionVision
{
    /// <summary>이 세션에 이미 보낸 엔티티 한 개의 마지막 모습.</summary>
    public readonly record struct Seen(ushort X, ushort Y, byte Facing, long StateVersion, long SentCycle);

    private readonly Dictionary<long, Seen> _players = [];
    private readonly Dictionary<long, Seen> _npcs = [];

    public Dictionary<long, Seen> Players => _players;
    public Dictionary<long, Seen> Npcs => _npcs;

    /// <summary>보내지 못하고 밀린 주기 수. 게이트웨이가 가져가지 못하면 늘어난다.</summary>
    public int SkippedCycles { get; set; }

    /// <summary>재접속·맵 전이 뒤에는 클라이언트가 아무것도 모르는 상태다. 다음 주기가 전부 Enter로 다시 보낸다(N05).</summary>
    public void Reset()
    {
        _players.Clear();
        _npcs.Clear();
        SkippedCycles = 0;
    }
}

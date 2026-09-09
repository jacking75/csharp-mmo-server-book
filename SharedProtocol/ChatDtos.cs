namespace SharedProtocol;

/// <summary>
/// 채팅이 닿는 범위(C01). 범위마다 "누가 받는가"를 판정하는 근거가 다르다 —
/// 전체는 월드, 맵은 지금 서 있는 맵, 귓속말은 닉네임 하나다.
/// </summary>
public enum ChatChannel : byte
{
    All = 0,
    Map = 1,
    Whisper = 2,
    Party = 3,
    Guild = 4,
}

/// <summary>
/// 서버 사이로 채팅을 나르는 통로(C01).
///
/// 같은 월드의 사람들이 여러 Gateway에 흩어져 있고, 보낸 사람의 Gateway는 받을 사람이 어디에 붙어 있는지 모른다.
/// 그래서 Redis Pub/Sub로 방송하고 각 Gateway가 자기 세션 중 대상자에게만 내보낸다.
/// 이 저장소에서 서버 간 메시지 버스가 처음 필요해지는 자리이고, 운영 명령(O05)도 같은 버스를 쓴다.
/// </summary>
public static class ChatBusChannel
{
    public const string Name = "mmorpg:chat";
}

public sealed class ChatBroadcast
{
    public byte Channel { get; set; }
    public int WorldId { get; set; }

    /// <summary>맵 채팅에서만 쓴다. 보낸 사람이 그 순간 서 있던 맵이다.</summary>
    public int MapId { get; set; }

    public long SenderCharacterId { get; set; }
    public string SenderName { get; set; } = string.Empty;

    /// <summary>귓속말 대상 닉네임. 다른 범위에서는 비어 있다.</summary>
    public string TargetName { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    /// <summary>파티·길드 채팅에서만 쓴다. 이 묶음에 속한 사람만 받는다.</summary>
    public string GroupId { get; set; } = string.Empty;
}

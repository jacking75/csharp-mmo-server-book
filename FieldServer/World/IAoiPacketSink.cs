using SharedProtocol;

namespace FieldServer.World;

/// <summary>
/// AOI 패킷을 받아 세션 큐에 넣어 주는 쪽. Field 로직 스레드(FieldRuntime)가 구현한다.
///
/// 반드시 제네릭이어야 한다. MemoryPack은 컴파일 시점의 타입 <typeparamref name="T"/>로 직렬화하므로,
/// 여기를 <c>PacketBase</c>로 받으면 파생 타입의 필드가 통째로 빠진 6바이트짜리 껍데기가 나간다.
/// 클라이언트는 그것을 조용히 "빈 EntityEnter"로 읽는다 — 오류 하나 없이 화면만 비는 종류의 버그다.
/// </summary>
public interface IAoiPacketSink
{
    /// <summary>큐에 실었으면 true. 버렸으면(큐 가득·프레임 초과) false — 그러면 발행자가 "보냈다"는 기억을 되돌려 다음 주기에 다시 보낸다.</summary>
    bool QueueAoiPacket<T>(PlayerState viewer, T message, PacketId id) where T : PacketBase;
}

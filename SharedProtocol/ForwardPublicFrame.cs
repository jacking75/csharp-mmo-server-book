using System;
using System.Buffers.Binary;
using System.Text;

namespace SharedProtocol;

/// <summary>
/// Field 가 만든 클라이언트 패킷을 Gateway 로 넘기는 링크 프레임을 손으로 짠다.
///
/// 예전에는 <c>ForwardPublicPacket</c> 이라는 MemoryPack 타입이 이 일을 했다. 그 타입의
/// <c>byte[] PublicPacket</c> 이 문제였다 — MemoryPack 은 배열을 <b>통째로</b> 쓰므로,
/// 시야 패킷 버퍼를 <c>ArrayPool</c> 에서 빌리면 요청한 길이보다 큰 배열이 오고 그 남는 부분까지
/// 링크로 나갔다. 그래서 <c>mmorpg-server-architecture-book.html#ch03</c>·<c>#ch20</c>에 기록한 대로 풀링을 포기했었다.
///
/// 길이를 직접 다루면 그 제약이 사라진다. 빌린 배열의 <b>앞 N 바이트만</b> 프레임에 담고,
/// 나머지는 링크로 나가지 않는다. 대신 배치를 손으로 지켜야 하므로 그 배치를 여기 한 곳에만 둔다.
///
/// <code>
/// [0]      MemoryPack 자리 표시(PacketHeader 와 같은 규약)
/// [1..3)   TotalSize (u16)
/// [3..5)   PacketId  (u16) = InternalFieldPacketId.ForwardPublicPacket
/// [5]      ProtocolVersion (u8)
/// [6..22)  AdmissionId (Guid 16바이트)
/// [22..30) RouteEpoch (i64)
/// [30]     SessionId 길이 (u8)
/// [31..]   SessionId (UTF8)
/// [..끝]   클라이언트 패킷 바이트 — 길이는 TotalSize 가 정한다
/// </code>
///
/// AdmissionId 를 문자열이 아니라 16바이트로 싣는 것은 그 값이 <b>언제나 Guid</b> 이기 때문이다
/// (받는 쪽도 이미 <c>Guid.TryParseExact</c> 로 검사한다). 시야 패킷마다 오가는 값이라 32바이트를
/// 16바이트로 줄이는 것이 그대로 링크 대역폭이 된다.
/// </summary>
public static class ForwardPublicFrame
{
    private const int AdmissionIdOffset = PacketHeader.Size;
    private const int AdmissionIdSize = 16;
    private const int RouteEpochOffset = AdmissionIdOffset + AdmissionIdSize;
    private const int SessionIdLengthOffset = RouteEpochOffset + sizeof(long);

    /// <summary>클라이언트 패킷이 시작하기 전까지의 고정 부분.</summary>
    public const int FixedSize = SessionIdLengthOffset + 1;

    /// <summary>세션 ID 길이가 한 바이트라 여기까지다. SuperSocketLite 의 세션 ID 는 36자다.</summary>
    public const int MaxSessionIdBytes = 255;

    public static int FrameSize(int sessionIdByteCount, int publicPacketLength)
        => FixedSize + sessionIdByteCount + publicPacketLength;

    public static int SessionIdByteCount(string sessionId) => Encoding.UTF8.GetByteCount(sessionId);

    /// <summary>
    /// 프레임을 채운다. <paramref name="destination"/> 은 <see cref="FrameSize"/> 와 정확히 같은 길이여야 한다 —
    /// 그 길이가 곧 헤더에 새기는 TotalSize 이기 때문이다.
    /// </summary>
    public static void Write(Span<byte> destination, string sessionId, string admissionId, long routeEpoch,
        ReadOnlySpan<byte> publicPacket)
    {
        var sessionIdBytes = SessionIdByteCount(sessionId);
        if (sessionIdBytes > MaxSessionIdBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(sessionId), "Session id is too long for a link frame.");
        }

        if (destination.Length != FrameSize(sessionIdBytes, publicPacket.Length))
        {
            throw new ArgumentOutOfRangeException(nameof(destination), "Forward frame buffer does not match the frame size.");
        }

        PacketHeader.Write(destination, PacketId.MoveInput);
        PacketHeader.WriteId(destination, (ushort)InternalFieldPacketId.ForwardPublicPacket);

        if (!Guid.ParseExact(admissionId, "N").TryWriteBytes(destination.Slice(AdmissionIdOffset, AdmissionIdSize)))
        {
            throw new ArgumentException("Admission id could not be written.", nameof(admissionId));
        }

        BinaryPrimitives.WriteInt64LittleEndian(destination[RouteEpochOffset..], routeEpoch);
        destination[SessionIdLengthOffset] = (byte)sessionIdBytes;
        Encoding.UTF8.GetBytes(sessionId, destination.Slice(FixedSize, sessionIdBytes));
        publicPacket.CopyTo(destination[(FixedSize + sessionIdBytes)..]);
    }

    /// <summary>
    /// 프레임을 읽는다. 배치가 어긋나면 false 다 — 링크 프레이밍이 무너진 것이므로 그 프레임은 버린다.
    /// 돌려주는 <see cref="ForwardPublicView.PublicPacket"/> 은 <paramref name="frame"/> 을 그대로 가리킨다.
    /// 링크의 수신 버퍼는 다음 프레임에서 되쓰이므로, 보관하려면 복사해야 한다.
    /// </summary>
    public static bool TryRead(ReadOnlySpan<byte> frame, out ForwardPublicView view)
    {
        view = default;
        if (frame.Length < FixedSize)
        {
            return false;
        }

        var sessionIdBytes = frame[SessionIdLengthOffset];
        var publicOffset = FixedSize + sessionIdBytes;
        if (frame.Length < publicOffset + PacketHeader.Size)
        {
            return false;
        }

        view = new ForwardPublicView(
            Encoding.UTF8.GetString(frame.Slice(FixedSize, sessionIdBytes)),
            new Guid(frame.Slice(AdmissionIdOffset, AdmissionIdSize)).ToString("N"),
            BinaryPrimitives.ReadInt64LittleEndian(frame[RouteEpochOffset..]),
            frame[publicOffset..]);

        return true;
    }
}

/// <summary>읽어 낸 전달 프레임 하나. 패킷 바이트는 원본 버퍼를 가리키는 조각이다.</summary>
public readonly ref struct ForwardPublicView(
    string sessionId,
    string admissionId,
    long routeEpoch,
    ReadOnlySpan<byte> publicPacket)
{
    public string SessionId { get; } = sessionId;
    public string AdmissionId { get; } = admissionId;
    public long RouteEpoch { get; } = routeEpoch;
    public ReadOnlySpan<byte> PublicPacket { get; } = publicPacket;
}

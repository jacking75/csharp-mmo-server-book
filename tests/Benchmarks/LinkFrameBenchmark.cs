using System.Buffers;
using BenchmarkDotNet.Attributes;
using MemoryPack;
using SharedProtocol;

namespace Benchmarks;

/// <summary>
/// Field 가 Gateway 로 클라이언트 패킷 하나를 넘기는 비용.
///
/// 시야 갱신 주기(100ms)마다 세션 수만큼 프레임이 오간다. 200명이면 초당 2,000개다.
/// 그래서 여기서 프레임마다 배열이 하나씩 생기면 그것이 곧 서버의 주된 할당원이 된다.
///
/// 세 단계를 나란히 잰다.
///   * <see cref="Allocating"/> — 최적화 전. 시야 패킷도 링크 프레임도 매번 새 배열이었다.
///   * <see cref="ReusedLinkFrame"/> — 1차 개선. 링크 프레임만 되쓰고 시야 패킷은 여전히 새 배열이었다.
///   * <see cref="PooledPayload"/> — 현재 방식. 시야 패킷을 풀에서 빌리고 링크 프레임을 손으로 짠다.
/// </summary>
[MemoryDiagnoser]
public class LinkFrameBenchmark
{
    private const string SessionId = "0123456789abcdef0123456789abcdef";
    private const string AdmissionId = "fedcba9876543210fedcba9876543210";
    private const long RouteEpoch = 42;

    private readonly PacketFrameBuffer _linkFrame = new();
    private readonly PacketFrameBuffer _publicFrame = new();

    // 200명 기준 시야 패킷의 대표 크기다(엔티티 15바이트 × 20).
    private readonly EntityLeave _vision = new()
    {
        MapId = 1,
        RouteEpoch = RouteEpoch,
        ServerTick = 7,
        Players = new long[36],
        Npcs = [],
    };

    [Benchmark(Baseline = true, Description = "최적화 전: 시야 패킷도 링크 프레임도 새 byte[]")]
    public int Allocating()
    {
        var packet = MemoryPackSerializer.Serialize(_vision);
        PacketHeader.Write(packet, PacketId.EntityLeave);

        var frame = MemoryPackSerializer.Serialize(new LegacyForwardPublicPacket
        {
            SessionId = SessionId, AdmissionId = AdmissionId, RouteEpoch = RouteEpoch, PublicPacket = packet,
        });
        PacketHeader.Write(frame, PacketId.MoveInput);
        PacketHeader.WriteId(frame, (ushort)InternalFieldPacketId.ForwardPublicPacket);
        return frame.Length;
    }

    [Benchmark(Description = "1차 개선: 링크 프레임만 되쓴다")]
    public int ReusedLinkFrame()
    {
        var packet = MemoryPackSerializer.Serialize(_vision);
        PacketHeader.Write(packet, PacketId.EntityLeave);

        return _linkFrame.Write(new LegacyForwardPublicPacket
        {
            SessionId = SessionId, AdmissionId = AdmissionId, RouteEpoch = RouteEpoch, PublicPacket = packet,
        }, (ushort)InternalFieldPacketId.ForwardPublicPacket).Length;
    }

    [Benchmark(Description = "현재 방식: 시야 패킷을 풀에서 빌리고 프레임을 손으로 짠다")]
    public int PooledPayload()
    {
        _publicFrame.TryWrite(_vision, (ushort)PacketId.EntityLeave, out var packet);
        var buffer = ArrayPool<byte>.Shared.Rent(packet.Length);
        packet.Span.CopyTo(buffer);

        var size = ForwardPublicFrame.FrameSize(ForwardPublicFrame.SessionIdByteCount(SessionId), packet.Length);
        ForwardPublicFrame.Write(_linkFrame.Reserve(size), SessionId, AdmissionId, RouteEpoch, buffer.AsSpan(0, packet.Length));
        ArrayPool<byte>.Shared.Return(buffer);
        return size;
    }
}

/// <summary>
/// 현재 방식 이전의 전달 프레임. 비교 기준으로만 남긴다 — 서버는 더 이상 이 배치를 쓰지 않는다.
/// <c>byte[] PublicPacket</c> 이 통째로 실리는 것이 풀링을 막던 바로 그 지점이다.
/// </summary>
[MemoryPackable]
public partial class LegacyForwardPublicPacket : PacketBase
{
    [MemoryPackOrder(3)] public string SessionId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public string AdmissionId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(6)] public byte[] PublicPacket { get; set; } = [];
}

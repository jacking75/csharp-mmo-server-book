using BenchmarkDotNet.Attributes;
using MemoryPack;
using SharedProtocol;

namespace Benchmarks;

/// <summary>
/// Gateway↔Field 링크가 프레임 하나를 만드는 비용(X04).
///
/// 시야 갱신 주기(100ms)마다 세션 수만큼 프레임이 오간다. 200명이면 초당 2,000개다.
/// 그래서 여기서 프레임마다 배열이 하나씩 생기면 그것이 곧 서버의 주된 할당원이 된다.
/// </summary>
[MemoryDiagnoser]
public class LinkFrameBenchmark
{
    private readonly PacketFrameBuffer _buffer = new();
    private readonly ForwardPublicPacket _message = new()
    {
        SessionId = "0123456789abcdef0123456789abcdef",
        AdmissionId = "fedcba9876543210fedcba9876543210",
        RouteEpoch = 42,
        // 200명 기준 시야 패킷의 대표 크기다(엔티티 15바이트 × 20).
        PublicPacket = new byte[300],
    };

    [Benchmark(Baseline = true, Description = "고치기 전: 프레임마다 새 byte[]")]
    public int Allocating()
    {
        var packet = MemoryPackSerializer.Serialize(_message);
        PacketHeader.Write(packet, PacketId.MoveInput);
        PacketHeader.WriteId(packet, (ushort)InternalFieldPacketId.ForwardPublicPacket);
        return packet.Length;
    }

    [Benchmark(Description = "지금: 링크가 버퍼 하나를 되쓴다")]
    public int Reused() => _buffer.Write(_message, (ushort)InternalFieldPacketId.ForwardPublicPacket).Length;
}

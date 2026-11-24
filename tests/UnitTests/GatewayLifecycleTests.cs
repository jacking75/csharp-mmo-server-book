using System.Collections.Concurrent;
using System.Security.Cryptography;
using GatewayServer;
using GatewayServer.Handlers;
using GatewayServer.Networking;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SharedProtocol;
using Xunit;

namespace UnitTests;

public sealed class GatewayLifecycleTests
{
    [Fact]
    public void ConcurrentResponsesKeepCipherAndQueueOrderIdentical()
    {
        var keys = (RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
        // Cipher는 인자로 받은 키 버퍼를 지우므로 양 끝에 별도 버퍼를 준다.
        using var serverCipher = ClientLinkCipher.ForServer((keys.Item1.ToArray(), keys.Item2.ToArray()));
        using var clientCipher = ClientLinkCipher.ForClient(keys);
        var session = new CapturingSession { Cipher = serverCipher };

        Parallel.For(0, 256, index =>
        {
            var frame = new byte[PacketHeader.Size + sizeof(int)];
            BitConverter.TryWriteBytes(frame.AsSpan(PacketHeader.Size), index);
            PacketHeader.Write(frame, PacketId.CharacterProgress);
            session.SendFrame(frame);
        });

        var values = new HashSet<int>();
        foreach (var frame in session.Frames)
        {
            Assert.True(clientCipher.TryOpen(frame, out var opened), "Cipher counter order differed from send queue order.");
            values.Add(BitConverter.ToInt32(opened, PacketHeader.Size));
        }

        Assert.Equal(256, values.Count);
    }

    [Fact]
    public void AdmissionProcessorCanBeDisposedByStopAndContainer()
    {
        // 빈 작업 큐의 종료만 검사한다. Redis·HTTP 호출은 발생하지 않는다.
        var options = Options.Create(new GatewayOptions
        {
            WorldId = 1, FieldInternalKey = "unit-test-only", FieldAdmissionQueueCapacity = 4,
            FieldAdmissionWorkerCount = 1, FieldAdmissionTimeoutSeconds = 1, FieldRenewIntervalSeconds = 60,
        });
        using var processor = new FieldAdmissionProcessor(null!, null!, options,
            NullLogger<FieldAdmissionProcessor>.Instance, null!, null!, TimeProvider.System, new GatewayMetrics(), null!, null!, null!);

        processor.Dispose();
        processor.Dispose();
    }

    private sealed class CapturingSession : ClientSession
    {
        public ConcurrentQueue<byte[]> Frames { get; } = new();

        protected override void QueueFrame(byte[] data)
        {
            // 잠금이 봉인 뒤에 풀리면 여기서 다른 송신자가 먼저 큐에 넣을 수 있다.
            Thread.Yield();
            Frames.Enqueue(data);
        }
    }
}

using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using SharedProtocol;

using Xunit;

namespace UnitTests;

/// <summary>
/// 클라이언트 구간 암호화의 계약.
///
/// 여기서 보는 것은 넷이다 — 양쪽이 같은 키에 닿는가, 봉인한 것을 그대로 되찾는가,
/// 한 바이트라도 고치면 알아채는가, 순서가 어긋나면 알아채는가.
/// 마지막 둘이 없으면 "암호화했다"는 말은 도청만 막았다는 뜻이고 변조는 그대로 통한다.
/// </summary>
public class ClientLinkSecurityTests
{
    [Fact]
    public void 양쪽이_같은_키에_닿는다()
    {
        var (client, server) = Handshake();

        var frame = Frame(PacketId.MoveInput, 64);
        var sealedFrame = client.Seal(frame);

        Assert.True(server.TryOpen(sealedFrame, out var opened));
        Assert.Equal(frame, opened);
    }

    [Fact]
    public void 봉인은_안쪽_프레임을_감춘다()
    {
        var (client, _) = Handshake();

        var frame = Frame(PacketId.LoginRequest, 64);
        var sealedFrame = client.Seal(frame);

        Assert.Equal(ClientLinkCipher.SealedSize(frame.Length), sealedFrame.Length);
        Assert.True(SecureFrame.IsSealed(sealedFrame));

        // 겉봉의 헤더 뒤로는 원본 바이트가 그대로 남아 있지 않아야 한다.
        Assert.NotEqual(frame.AsSpan(PacketHeader.Size, 16).ToArray(), sealedFrame.AsSpan(PacketHeader.Size, 16).ToArray());
    }

    [Fact]
    public void 한_바이트만_고쳐도_거절한다()
    {
        var (client, server) = Handshake();

        var sealedFrame = client.Seal(Frame(PacketId.MoveInput, 32));
        sealedFrame[PacketHeader.Size + 3] ^= 0x01;

        Assert.False(server.TryOpen(sealedFrame, out _));
    }

    [Fact]
    public void 순서가_어긋나면_거절한다()
    {
        var (client, server) = Handshake();

        var first = client.Seal(Frame(PacketId.MoveInput, 16));
        var second = client.Seal(Frame(PacketId.MoveInput, 16));

        // 두 번째를 먼저 열면 일련번호가 맞지 않는다 — 재생 공격과 프레임 누락이 같은 방식으로 걸린다.
        Assert.False(server.TryOpen(second, out _));
        Assert.True(server.TryOpen(first, out _));
    }

    [Fact]
    public void 지문이_다른_인증서는_거절한다()
    {
        using var certificate = CreateCertificate();
        using var other = CreateCertificate();
        var transcript = new byte[] { 1, 2, 3, 4 };
        var signature = ClientLinkSecurity.Sign(certificate, transcript);

        Assert.True(ClientLinkSecurity.Verify(certificate, certificate.Thumbprint, transcript, signature));
        Assert.False(ClientLinkSecurity.Verify(certificate, other.Thumbprint, transcript, signature));
    }

    [Fact]
    public void 손교환_전문이_다르면_서명이_맞지_않는다()
    {
        using var certificate = CreateCertificate();
        var signature = ClientLinkSecurity.Sign(certificate, new byte[] { 1, 2, 3, 4 });

        Assert.False(ClientLinkSecurity.Verify(certificate, certificate.Thumbprint, new byte[] { 1, 2, 3, 5 }, signature));
    }

    /// <summary>서버와 클라이언트가 실제로 하는 것과 같은 순서로 키를 맞춘다.</summary>
    private static (ClientLinkCipher Client, ClientLinkCipher Server) Handshake()
    {
        using var clientKey = ClientLinkSecurity.CreateEphemeralKey();
        using var serverKey = ClientLinkSecurity.CreateEphemeralKey();
        var clientPublic = clientKey.PublicKey.ExportSubjectPublicKeyInfo();
        var serverPublic = serverKey.PublicKey.ExportSubjectPublicKeyInfo();

        return (ClientLinkCipher.ForClient(ClientLinkSecurity.DeriveKeys(clientKey, serverPublic, clientPublic, serverPublic)),
            ClientLinkCipher.ForServer(ClientLinkSecurity.DeriveKeys(serverKey, clientPublic, clientPublic, serverPublic)));
    }

    private static byte[] Frame(PacketId id, int bodySize)
    {
        var frame = new byte[PacketHeader.Size + bodySize];
        Random.Shared.NextBytes(frame.AsSpan(PacketHeader.Size));
        PacketHeader.Write(frame, id);

        return frame;
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=client-link-test", key, HashAlgorithmName.SHA256);

        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    }
}

using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

using MemoryPack;

namespace SharedProtocol;

/// <summary>
/// 클라이언트 쪽 손교환. TestClient 와 부하 클라이언트가 같은 절차를 쓴다 —
/// 둘이 따로 구현하면 한쪽만 고쳐지고 그 사실을 아무도 모른다.
///
/// 지문을 주지 않으면 손교환 자체를 하지 않는다(평문). 지문을 준 클라이언트는 <b>반드시</b> 봉인된
/// 연결을 얻거나 예외로 끝난다 — 그러지 않으면 중간자가 손교환 응답을 "암호화 없음"으로 바꾸는 것만으로
/// 평문으로 되돌릴 수 있다.
/// </summary>
public static class ClientLinkClient
{
    public static async Task<ClientLinkCipher?> HandshakeAsync(Stream stream, string serverThumbprint, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(serverThumbprint))
        {
            return null;
        }

        using var ephemeral = ClientLinkSecurity.CreateEphemeralKey();
        var clientPublicKey = ephemeral.PublicKey.ExportSubjectPublicKeyInfo();
        var request = MemoryPackSerializer.Serialize(new SecureHandshakeRequest { PublicKey = clientPublicKey });
        PacketHeader.Write(request, PacketId.SecureHandshakeRequest);
        await stream.WriteAsync(request, token);

        var frame = await ReadFrameAsync(stream, token);
        if (PacketHeader.ReadId(frame) != (ushort)PacketId.SecureHandshakeResponse)
        {
            throw new InvalidDataException("Gateway did not answer the secure handshake.");
        }

        var response = MemoryPackSerializer.Deserialize<SecureHandshakeResponse>(frame)
            ?? throw new InvalidDataException("Secure handshake response is invalid.");
        if (response.Result != 0)
        {
            throw new InvalidDataException($"Gateway refused the secure handshake. Result={response.Result}.");
        }

        using var certificate = X509CertificateLoader.LoadCertificate(response.Certificate);
        var transcript = ClientLinkSecurity.Transcript(clientPublicKey, response.PublicKey);
        if (!string.Equals(certificate.Thumbprint, serverThumbprint, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "Gateway certificate thumbprint did not match the pin. " +
                $"Expected={serverThumbprint}, Actual={certificate.Thumbprint}.");
        }

        if (!ClientLinkSecurity.Verify(certificate, serverThumbprint, transcript, response.Signature))
        {
            throw new InvalidDataException("Gateway handshake signature was invalid.");
        }

        return ClientLinkCipher.ForClient(
            ClientLinkSecurity.DeriveKeys(ephemeral, response.PublicKey, clientPublicKey, response.PublicKey));
    }

    /// <summary>손교환 응답 한 통만 읽는다. 이 시점에는 다른 수신 루프가 아직 돌지 않는다.</summary>
    private static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[PacketHeader.Size];
        await ReadExactAsync(stream, header, token);
        var size = PacketHeader.ReadTotalSize(header);
        if (size < PacketHeader.Size || size > SecureFrame.MaxSize)
        {
            throw new InvalidDataException("Secure handshake frame size is invalid.");
        }

        var frame = new byte[size];
        header.CopyTo(frame, 0);
        await ReadExactAsync(stream, frame.AsMemory(PacketHeader.Size), token);

        return frame;
    }

    private static async Task ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], token);
            if (read == 0)
            {
                throw new IOException("Gateway closed the connection during the secure handshake.");
            }

            offset += read;
        }
    }
}

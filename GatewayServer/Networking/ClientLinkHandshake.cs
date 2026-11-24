using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using MemoryPack;
using Microsoft.Extensions.Logging;

using SharedProtocol;

namespace GatewayServer.Networking;

/// <summary>
/// 클라이언트 구간 암호화의 서버 쪽 손교환.
///
/// <b>수신 IO 스레드에서 처리한다.</b> 패킷 처리 스레드로 넘기면 손교환 응답과 그다음 봉인 프레임 사이에
/// 틈이 생긴다 — 클라이언트가 손교환 직후 로그인을 이어 보내면 그 프레임이 아직 열쇠가 없는 상태로
/// 도착해 조용히 끊어진다. 손교환은 게임 패킷이 아니라 연결 자체의 일이므로 여기가 제자리다.
/// </summary>
public sealed class ClientLinkHandshake
{
    private readonly ClientLinkSecurityOptions _options;
    private readonly ILogger<ClientLinkHandshake> _logger;
    private readonly X509Certificate2 _certificate;

    public ClientLinkHandshake(ClientLinkSecurityOptions options, ILogger<ClientLinkHandshake> logger)
    {
        _options = options;
        _logger = logger;
        if (!options.Enabled)
        {
            return;
        }

        _certificate = X509CertificateLoader.LoadPkcs12FromFile(options.CertificatePath, options.CertificatePassword);
        _logger.LogInformation("Client link encryption is on. Thumbprint={Thumbprint}", _certificate.Thumbprint);
    }

    public bool Enabled => _options.Enabled;

    /// <summary>
    /// 손교환 요청 하나를 처리한다. 성공하면 이 연결의 봉인 상태가 만들어지고, 응답은 <b>평문</b>으로 나간다 —
    /// 열쇠를 만드는 중이므로 봉인할 것이 아직 없다.
    /// </summary>
    public bool TryComplete(ClientSession session, byte[] packet)
    {
        SecureHandshakeRequest request;
        try
        {
            request = MemoryPackSerializer.Deserialize<SecureHandshakeRequest>(packet);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Client link handshake request was invalid. Session={SessionId}", session.SessionID);
            Reply(session, new SecureHandshakeResponse { Result = (short)SecureHandshakeResult.InvalidRequest });
            return false;
        }

        if (request is null || request.PublicKey.Length == 0)
        {
            Reply(session, new SecureHandshakeResponse { Result = (short)SecureHandshakeResult.InvalidRequest });
            return false;
        }

        if (!Enabled)
        {
            // 이 Gateway 는 암호화를 하지 않는다(앞단 프록시에서 종단하는 배치). 클라이언트가 판단하도록 알린다.
            Reply(session, new SecureHandshakeResponse { Result = (short)SecureHandshakeResult.NotAvailable });
            return false;
        }

        try
        {
            using var ephemeral = ClientLinkSecurity.CreateEphemeralKey();
            var serverPublicKey = ephemeral.PublicKey.ExportSubjectPublicKeyInfo();
            var transcript = ClientLinkSecurity.Transcript(request.PublicKey, serverPublicKey);
            var keys = ClientLinkSecurity.DeriveKeys(ephemeral, request.PublicKey, request.PublicKey, serverPublicKey);

            Reply(session, new SecureHandshakeResponse
            {
                Result = (short)SecureHandshakeResult.None,
                PublicKey = serverPublicKey,
                Certificate = _certificate.RawData,
                Signature = ClientLinkSecurity.Sign(_certificate, transcript),
            });
            // 응답을 보낸 뒤에 건다. 순서를 바꾸면 이 응답 자체가 봉인돼 클라이언트가 읽지 못한다.
            session.Cipher = ClientLinkCipher.ForServer(keys);
            return true;
        }
        catch (CryptographicException exception)
        {
            // 상대가 보낸 공개키가 곡선조차 맞지 않는 경우다. 연결 하나의 문제이므로 서버는 계속 돈다.
            _logger.LogWarning(exception, "Client link handshake failed. Session={SessionId}", session.SessionID);
            Reply(session, new SecureHandshakeResponse { Result = (short)SecureHandshakeResult.InvalidRequest });
            return false;
        }
    }

    private static void Reply(ClientSession session, SecureHandshakeResponse response)
    {
        var data = MemoryPackSerializer.Serialize(response);
        PacketHeader.Write(data, PacketId.SecureHandshakeResponse);
        session.Send(data, 0, data.Length);
    }
}

/// <summary>손교환의 결과.</summary>
public enum SecureHandshakeResult
{
    None = 0,

    /// <summary>공개키가 없거나 읽을 수 없다.</summary>
    InvalidRequest = 1,

    /// <summary>이 Gateway 는 구간 암호화를 하지 않는다. 앞단에서 종단하는 배치이거나 설정이 빠졌다.</summary>
    NotAvailable = 2,
}

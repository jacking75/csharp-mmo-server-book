using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;

namespace SharedProtocol;

/// <summary>
/// 클라이언트 ↔ Gateway 구간을 암호화한다.
///
/// <b>왜 TLS 가 아닌가.</b> 이 구간은 SuperSocketLite 가 받는다. 그 라이브러리에는 TLS 종단이 없고
/// (<c>AsyncSocketSession</c> 과 <c>UdpSocketSession</c> 뿐이다), 전송을 갈아 끼우면 3단계에서 만든
/// 수신 경로를 통째로 다시 손봐야 한다. 앞단에 종단 프록시를 두는 길도 있지만 그러면
/// 이 저장소 밖의 물건이 하나 더 생기고 검증할 수 없는 채로 남는다.
///
/// 그래서 <b>프레임 위에서</b> 같은 일을 한다 — 키 교환은 ECDHE(P-256), 봉인은 AES-256-GCM 이다.
/// TLS 1.3 이 하는 것과 같은 재료를 쓰되, 협상할 것이 없으므로(양쪽 다 우리 빌드다) 협상 절차가 없다.
/// 상용에서 프록시로 종단하기로 하면 이 계층은 그대로 꺼 두면 된다.
///
/// <b>서버를 어떻게 알아보는가.</b> 서버가 자기 인증서를 보내고 손교환 전문(transcript)에 서명한다.
/// 클라이언트는 미리 받아 둔 지문으로 그 인증서를 확인한 뒤 서명을 검증한다 — 서버 간 링크와
/// 같은 고정(pinning) 방식이다. 사슬도 이름도 보지 않는 대신 그 하나를 정확히 요구한다.
/// <b>지문을 설정한 클라이언트는 평문으로 내려가지 않는다</b> — 그러지 않으면 중간자가 손교환을
/// 지워 버리는 것만으로 암호화를 무력화할 수 있다.
/// </summary>
public static class ClientLinkSecurity
{
    /// <summary>키 유도에 섞는 이름. 같은 곡선·같은 해시를 쓰는 다른 용도와 키가 겹치지 않게 한다.</summary>
    private static readonly byte[] KeyDerivationInfo = "mmorpg-client-link-v1"u8.ToArray();

    /// <summary>한 방향의 키 길이(AES-256).</summary>
    private const int KeySize = 32;

    public static ECDiffieHellman CreateEphemeralKey() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>
    /// 두 임시 공개키에서 방향별 키를 뽑는다. 양쪽이 같은 순서로 섞어야 같은 키가 나오므로
    /// <b>언제나 클라이언트 공개키가 먼저다.</b>
    /// </summary>
    public static (byte[] ClientToServer, byte[] ServerToClient) DeriveKeys(
        ECDiffieHellman ownKey,
        ReadOnlySpan<byte> otherPublicKey,
        ReadOnlySpan<byte> clientPublicKey,
        ReadOnlySpan<byte> serverPublicKey)
    {
        using var other = ECDiffieHellman.Create();
        other.ImportSubjectPublicKeyInfo(otherPublicKey, out _);
        var shared = ownKey.DeriveRawSecretAgreement(other.PublicKey);

        // 소금은 손교환 전문 그대로다. 같은 두 대가 다시 붙어도 임시 키가 바뀌므로 키가 달라진다.
        var salt = new byte[clientPublicKey.Length + serverPublicKey.Length];
        clientPublicKey.CopyTo(salt);
        serverPublicKey.CopyTo(salt.AsSpan(clientPublicKey.Length));

        var material = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, KeySize * 2, salt, KeyDerivationInfo);
        CryptographicOperations.ZeroMemory(shared);

        return (material[..KeySize], material[KeySize..]);
    }

    /// <summary>서버가 손교환 전문에 서명한다. 이 서명이 "이 인증서의 주인이 지금 응답했다"를 뜻한다.</summary>
    public static byte[] Sign(X509Certificate2 certificate, ReadOnlySpan<byte> transcript)
    {
        // 이 저장소의 개발 인증서는 RSA 이고(tools/local/New-DevCertificate.ps1), 상용은 보통 ECDSA 다.
        // 둘 다 받아 두지 않으면 인증서 종류를 바꾼 날 "손교환이 조용히 실패한다"로만 나타난다.
        using var ecdsa = certificate.GetECDsaPrivateKey();
        if (ecdsa is not null)
        {
            return ecdsa.SignData(transcript, HashAlgorithmName.SHA256);
        }

        using var rsa = certificate.GetRSAPrivateKey()
            ?? throw new InvalidOperationException("Client link certificate has no usable private key.");
        return rsa.SignData(transcript, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    /// <summary>클라이언트가 지문을 확인하고 서명을 검증한다. 둘 중 하나라도 어긋나면 false 다.</summary>
    public static bool Verify(
        X509Certificate2 certificate,
        string expectedThumbprint,
        ReadOnlySpan<byte> transcript,
        ReadOnlySpan<byte> signature)
    {
        if (!string.Equals(certificate.Thumbprint, expectedThumbprint, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        using var ecdsa = certificate.GetECDsaPublicKey();
        if (ecdsa is not null)
        {
            return ecdsa.VerifyData(transcript, signature, HashAlgorithmName.SHA256);
        }

        using var rsa = certificate.GetRSAPublicKey();
        return rsa is not null && rsa.VerifyData(transcript, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    /// <summary>서명 대상. 두 임시 공개키를 이어 붙인 것이다 — 이 손교환에만 유효한 서명이 된다.</summary>
    public static byte[] Transcript(ReadOnlySpan<byte> clientPublicKey, ReadOnlySpan<byte> serverPublicKey)
    {
        var transcript = new byte[clientPublicKey.Length + serverPublicKey.Length];
        clientPublicKey.CopyTo(transcript);
        serverPublicKey.CopyTo(transcript.AsSpan(clientPublicKey.Length));

        return transcript;
    }
}

/// <summary>
/// 연결 하나의 봉인 상태. 방향마다 키와 일련번호를 따로 둔다.
///
/// 일련번호를 <b>프레임에 싣지 않는다.</b> TCP 가 순서와 무결을 이미 보장하므로 양쪽이 같은 수를
/// 세면 그것으로 충분하고, 프레임마다 8바이트를 아낀다(TLS 1.3 도 같은 방식이다).
/// 한 번이라도 어긋나면 복호가 실패하고, 그때는 그 연결을 살릴 방법이 없으므로 끊는다.
/// </summary>
public sealed class ClientLinkCipher : IDisposable
{
    /// <summary>봉인이 덧붙이는 바이트 — 겉 프레임 헤더 6 + GCM 태그 16.</summary>
    public const int Overhead = PacketHeader.Size + TagSize;

    private const int TagSize = 16;
    private const int NonceSize = 12;

    private readonly AesGcm _send;
    private readonly AesGcm _receive;
    private readonly Lock _sendLock = new();
    private readonly Lock _receiveLock = new();
    private ulong _sendCounter;
    private ulong _receiveCounter;

    private ClientLinkCipher(byte[] sendKey, byte[] receiveKey)
    {
        _send = new AesGcm(sendKey, TagSize);
        _receive = new AesGcm(receiveKey, TagSize);
        CryptographicOperations.ZeroMemory(sendKey);
        CryptographicOperations.ZeroMemory(receiveKey);
    }

    public static ClientLinkCipher ForServer((byte[] ClientToServer, byte[] ServerToClient) keys)
        => new(keys.ServerToClient, keys.ClientToServer);

    public static ClientLinkCipher ForClient((byte[] ClientToServer, byte[] ServerToClient) keys)
        => new(keys.ClientToServer, keys.ServerToClient);

    public static int SealedSize(int frameLength) => frameLength + Overhead;

    /// <summary>
    /// 프레임 하나를 봉인해 새 프레임으로 만든다. 겉 프레임의 헤더만 평문이고 —
    /// 길이·번호·버전 — 안쪽 프레임 전체가 암호문이다. 헤더는 AAD 로 묶여 있어 고칠 수 없다.
    /// </summary>
    public byte[] Seal(ReadOnlySpan<byte> frame)
    {
        var sealedFrame = new byte[SealedSize(frame.Length)];
        Span<byte> nonce = stackalloc byte[NonceSize];

        lock (_sendLock)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], _sendCounter++);
            SecureFrame.WriteHeader(sealedFrame);
            _send.Encrypt(nonce, frame, sealedFrame.AsSpan(PacketHeader.Size, frame.Length),
                sealedFrame.AsSpan(PacketHeader.Size + frame.Length), sealedFrame.AsSpan(0, PacketHeader.Size));
        }

        return sealedFrame;
    }

    /// <summary>
    /// 봉인을 푼다. 실패하면 false — 위조이거나 순서가 어긋난 것이고, 어느 쪽이든 그 연결은 끝이다.
    /// </summary>
    public bool TryOpen(ReadOnlySpan<byte> sealedFrame, out byte[] frame)
    {
        frame = [];
        if (sealedFrame.Length < Overhead + PacketHeader.Size)
        {
            return false;
        }

        var length = sealedFrame.Length - Overhead;
        var opened = new byte[length];
        Span<byte> nonce = stackalloc byte[NonceSize];

        lock (_receiveLock)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], _receiveCounter);
            try
            {
                _receive.Decrypt(nonce, sealedFrame.Slice(PacketHeader.Size, length),
                    sealedFrame[(PacketHeader.Size + length)..], opened, sealedFrame[..PacketHeader.Size]);
            }
            catch (CryptographicException)
            {
                return false;
            }

            _receiveCounter++;
        }

        // 안쪽 프레임의 길이가 스스로 말하는 길이와 다르면 그것도 위조다.
        if (PacketHeader.ReadTotalSize(opened) != length)
        {
            return false;
        }

        frame = opened;
        return true;
    }

    public void Dispose()
    {
        _send.Dispose();
        _receive.Dispose();
    }
}

/// <summary>
/// 봉인된 프레임의 겉 헤더. 안쪽 프레임과 같은 6바이트 배치를 쓰되 번호가
/// <see cref="PacketId.SecureFrame"/> 이라, 프레이밍을 다루는 코드는 아무것도 바꾸지 않아도 된다.
/// </summary>
public static class SecureFrame
{
    /// <summary>봉인이 붙으면 겉 프레임은 안쪽보다 이만큼 길다. 수신 필터의 상한은 이 값을 봐야 한다.</summary>
    public const int MaxSize = PacketHeader.MaxFrameSize + ClientLinkCipher.Overhead;

    public static void WriteHeader(Span<byte> sealedFrame)
    {
        if (sealedFrame.Length is < PacketHeader.Size or > MaxSize)
        {
            throw new ArgumentOutOfRangeException(nameof(sealedFrame), "Sealed frame size is out of range.");
        }

        BinaryPrimitives.WriteUInt16LittleEndian(sealedFrame[PacketHeader.MemoryPackStartPos..], (ushort)sealedFrame.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(sealedFrame[(PacketHeader.MemoryPackStartPos + 2)..], (ushort)PacketId.SecureFrame);
        sealedFrame[PacketHeader.MemoryPackStartPos + 4] = PacketHeader.ProtocolVersion;
    }

    public static bool IsSealed(ReadOnlySpan<byte> frame)
        => frame.Length >= PacketHeader.Size && PacketHeader.ReadId(frame) == (ushort)PacketId.SecureFrame;
}

/// <summary>
/// Gateway 가 클라이언트 구간 암호화에 쓰는 설정.
/// <see cref="CertificatePath"/> 가 비어 있으면 암호화를 하지 않는다 — 앞단 프록시에서 종단하는 배치를 위한 것이다.
/// </summary>
public sealed class ClientLinkSecurityOptions
{
    public const string SectionName = "ClientLink";

    public string CertificatePath { get; set; } = string.Empty;
    public string CertificatePassword { get; set; } = string.Empty;

    public bool Enabled => CertificatePath.Length > 0;

    public void Validate()
    {
        if (!Enabled)
        {
            return;
        }

        if (!File.Exists(CertificatePath))
        {
            throw new InvalidOperationException($"Client link certificate was not found: {CertificatePath}");
        }
    }
}

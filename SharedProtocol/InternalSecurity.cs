using System;
using System.IO;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SharedProtocol;

/// <summary>
/// 서버끼리 서로를 알아보는 데 쓰는 것들.
/// </summary>
public static class InternalSecurity
{
    /// <summary>부르는 쪽이 내미는 키.</summary>
    public const string KeyHeader = "X-Internal-Key";

    /// <summary>
    /// 부르는 쪽이 밝히는 자기 역할. 받는 쪽은 이 값으로 어느 키 꾸러미를 볼지 정한다.
    /// 값은 <see cref="ServerIdentityOptions.Role"/> 과 같은 문자열이다 — <c>gateway</c>, <c>field</c> 처럼.
    /// </summary>
    public const string CallerHeader = "X-Internal-Caller";

    /// <summary>배포·운영 도구가 서버의 종료 엔드포인트를 부를 때 쓰는 역할 이름.</summary>
    public const string OperatorRole = "ops";

    /// <summary>
    /// 내부 서비스 키를 상수 시간으로 비교한다.
    ///
    /// <c>string.Equals</c>는 다른 글자가 나오는 즉시 끝난다. 그 시간 차이를 재면 키를 앞에서부터
    /// 한 글자씩 맞춰 갈 수 있다. 먼저 두 값을 해시해 길이까지 같게 만든 뒤 상수 시간으로 비교한다.
    /// </summary>
    public static bool KeyMatches(string? presented, string? expected)
    {
        if (string.IsNullOrEmpty(expected))
        {
            return false;
        }

        Span<byte> presentedHash = stackalloc byte[32];
        Span<byte> expectedHash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(presented ?? string.Empty), presentedHash);
        SHA256.HashData(Encoding.UTF8.GetBytes(expected), expectedHash);

        return CryptographicOperations.FixedTimeEquals(presentedHash, expectedHash);
    }
}

/// <summary>
/// 서버 간 TCP 링크에 TLS를 씌우기 위한 설정이다.
///
/// 사설 CA를 세우는 대신 인증서 지문을 고정한다(pinning). 서버 두 대가 서로만 알아보면 되는
/// 링크라 이름 검증도 신뢰 사슬도 필요 없고, 로컬 개발에서 CA를 신뢰 저장소에 넣는 절차도 없앤다.
/// 상용이라면 사내 CA에서 발급한 인증서로 mTLS를 하고 회전 절차를 둔다 — mmorpg-server-architecture-book.html#ch04 참고.
///
/// <see cref="CertificatePath"/>가 비어 있으면 TLS를 쓰지 않는다. 설정하지 않은 환경이 그대로 돌아가야 하기 때문이다.
/// </summary>
public sealed class InternalTlsOptions
{
    public string CertificatePath { get; set; } = string.Empty;
    public string CertificatePassword { get; set; } = string.Empty;

    /// <summary>연결하는 쪽이 상대 인증서를 알아보는 기준(SHA-1 지문, 대문자 16진수).</summary>
    public string Thumbprint { get; set; } = string.Empty;

    public bool Enabled => CertificatePath.Length > 0;

    public void Validate()
    {
        if (!Enabled)
        {
            return;
        }

        if (!File.Exists(CertificatePath))
        {
            throw new InvalidOperationException($"TLS certificate was not found: {CertificatePath}");
        }
    }
}

/// <summary>
/// 암호화를 켜지 않은 구간이 "설정을 빠뜨려서" 생기지 않게 한다. 평문으로 뜨려면 <c>Security:AllowPlaintext=true</c>를
/// 명시해야 하고, 그러지 않으면 기동을 거부한다. 앞단 프록시가 종단하거나 개발 PC처럼 의도한 평문만 통과한다.
/// 설정을 빠뜨린 서버가 아무 말 없이 평문으로 도는 것이 더 위험하다.
/// </summary>
public static class TransportSecurity
{
    public const string AllowPlaintextKey = "Security:AllowPlaintext";

    public static void Require(string link, bool encrypted, bool allowPlaintext)
    {
        if (encrypted || allowPlaintext)
        {
            return;
        }

        throw new InvalidOperationException(
            $"{link} is not encrypted. Configure its certificate, or set {AllowPlaintextKey}=true to run in plaintext on purpose.");
    }
}

/// <summary>지문을 고정한 TLS로 서버 간 스트림을 감싼다.</summary>
public static class InternalTls
{
    public static X509Certificate2 LoadCertificate(InternalTlsOptions options)
        => X509CertificateLoader.LoadPkcs12FromFile(options.CertificatePath, options.CertificatePassword);

    public static async Task<Stream> AuthenticateServerAsync(Stream inner, X509Certificate2 certificate, CancellationToken token)
    {
        var ssl = new SslStream(inner, leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = certificate,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ClientCertificateRequired = false,
        }, token);

        return ssl;
    }

    public static async Task<Stream> AuthenticateClientAsync(
        Stream inner,
        string host,
        string thumbprint,
        CancellationToken token)
    {
        var ssl = new SslStream(inner, leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            // 지문이 맞는 인증서 하나만 통과시킨다. 이름도 사슬도 보지 않는 대신 그 하나를 정확히 요구한다.
            RemoteCertificateValidationCallback = (_, certificate, _, _) => CertificatePin.Matches(certificate, thumbprint),
        }, token);

        return ssl;
    }
}

/// <summary>지문으로 인증서를 고정할 때 쓰는 비교 규칙이다.</summary>
public static class CertificatePin
{
    public static bool Matches(X509Certificate? certificate, string thumbprint)
        => certificate is not null
        && !string.IsNullOrWhiteSpace(thumbprint)
        && string.Equals(new X509Certificate2(certificate).Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase);
}

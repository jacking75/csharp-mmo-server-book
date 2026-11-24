using System;
using System.Net.Http;

namespace SharedProtocol;

/// <summary>
/// Login HTTPS를 지문으로 알아보는 HTTP 클라이언트다.
/// 지문을 주면 그 인증서 하나만 통과시키고, 지문 없이 HTTPS를 쓰면 운영체제 신뢰 저장소를 따른다.
/// </summary>
public static class PinnedHttpClient
{
    public static HttpClient Create(Uri baseAddress, string thumbprint, TimeSpan timeout)
    {
        if (baseAddress is null)
        {
            throw new ArgumentNullException(nameof(baseAddress));
        }

        if (string.IsNullOrWhiteSpace(thumbprint))
        {
            return new HttpClient { BaseAddress = baseAddress, Timeout = timeout };
        }

        if (baseAddress.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("A pinned Login thumbprint requires an https address.");
        }

        var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            CertificatePin.Matches(certificate, thumbprint);

        return new HttpClient(handler) { BaseAddress = baseAddress, Timeout = timeout };
    }
}

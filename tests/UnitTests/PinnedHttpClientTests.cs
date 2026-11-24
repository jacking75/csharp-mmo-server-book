using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SharedProtocol;
using Xunit;

namespace UnitTests;

public class PinnedHttpClientTests
{
    [Fact]
    public void Pinned_thumbprint_with_http_address_is_rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            PinnedHttpClient.Create(new Uri("http://127.0.0.1:25211/"), "A1", TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Certificate_pin_accepts_only_the_matching_certificate()
    {
        using var certificate = CreateCertificate();
        using var other = CreateCertificate();

        Assert.True(CertificatePin.Matches(certificate, certificate.Thumbprint));
        Assert.False(CertificatePin.Matches(certificate, other.Thumbprint));
    }

    [Fact]
    public void Empty_thumbprint_uses_the_default_http_handler()
    {
        using var client = PinnedHttpClient.Create(new Uri("https://127.0.0.1:25211/"), string.Empty, TimeSpan.FromSeconds(1));

        Assert.Equal("https://127.0.0.1:25211/", client.BaseAddress!.ToString());
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=pinned-http-test", key, HashAlgorithmName.SHA256);

        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    }
}

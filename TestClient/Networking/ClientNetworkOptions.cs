using System;
using System.IO;
using System.Text.Json;

namespace TestClient.Networking;

public sealed class ClientNetworkOptions
{
    public string LoginServerBaseUrl { get; set; } = "http://127.0.0.1:25211";
    public int HttpTimeoutSeconds { get; set; } = 10;
    public int GatewayConnectTimeoutSeconds { get; set; } = 5;
    public int GatewayLoginTimeoutSeconds { get; set; } = 12;
    public int FieldEntryTimeoutSeconds { get; set; } = 8;
    public int MaxPacketLength { get; set; } = 8192;

    /// <summary>
    /// Gateway 인증서의 지문(P01). 비우면 손교환을 하지 않고 평문으로 붙는다 —
    /// 앞단 프록시가 TLS 를 종단하는 배치를 위한 것이다.
    /// 값을 넣으면 이 클라이언트는 <b>반드시</b> 그 인증서를 내미는 Gateway 와만 통한다.
    /// </summary>
    public string GatewayCertificateThumbprint { get; set; } = string.Empty;

    public static ClientNetworkOptions Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "clientsettings.json");
        var options = File.Exists(path)
            ? JsonSerializer.Deserialize<ClientNetworkOptions>(File.ReadAllText(path), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            }) ?? new ClientNetworkOptions()
            : new ClientNetworkOptions();
        // 개발 머신마다 인증서가 다르므로 지문은 환경 변수로도 받는다(P01).
        // 로컬 실행 스크립트(tools/local/Start-Servers.ps1)가 이 값을 채운다.
        if (Environment.GetEnvironmentVariable("MMORPG_GATEWAY_THUMBPRINT") is { Length: > 0 } thumbprint)
            options.GatewayCertificateThumbprint = thumbprint;
        options.Validate();
        return options;
    }

    private void Validate()
    {
        if (!Uri.TryCreate(LoginServerBaseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || HttpTimeoutSeconds is < 1 or > 60
            || GatewayConnectTimeoutSeconds is < 1 or > 60
            || GatewayLoginTimeoutSeconds is < 1 or > 60
            || FieldEntryTimeoutSeconds is < 1 or > 60
            || MaxPacketLength is < 6 or > 8192)
        {
            throw new InvalidOperationException("clientsettings.json configuration is invalid.");
        }
    }
}

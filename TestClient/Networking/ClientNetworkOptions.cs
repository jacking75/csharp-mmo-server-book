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

    public static ClientNetworkOptions Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "clientsettings.json");
        var options = File.Exists(path)
            ? JsonSerializer.Deserialize<ClientNetworkOptions>(File.ReadAllText(path), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            }) ?? new ClientNetworkOptions()
            : new ClientNetworkOptions();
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

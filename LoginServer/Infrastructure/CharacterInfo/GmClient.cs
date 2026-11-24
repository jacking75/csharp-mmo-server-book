using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using Microsoft.Extensions.Configuration;
using SharedProtocol;

namespace LoginServer.Infrastructure.CharacterInfo;

/// <summary>
/// GM 명령을 CharacterInfoServer를 거쳐 월드별 DBWorker로 보낸다.
/// LoginServer가 DBWorker 주소를 직접 알지 않는 이유는 월드가 늘 때마다 두 곳을 고치게 되기 때문이다 —
/// 월드 -> DBWorker 지도는 CharacterInfoServer 한 곳에만 있다.
/// </summary>
public sealed class GmClient : IGmClient
{
    private const string ClientName = nameof(CharacterInfoClient);

    private readonly IHttpClientFactory _clients;
    private readonly string _internalKey;

    public GmClient(IHttpClientFactory clients, IConfiguration configuration)
    {
        _clients = clients;
        _internalKey = configuration["CharacterInfo:InternalKey"] ?? String.Empty;
    }

    public Task<CharacterServiceResponse<GmCharacterData>> CharacterAsync(Int32 worldId, Int64 characterId)
        => PostAsync<GmCharacterData>("character", new GmCharacterRequest { WorldId = worldId, CharacterId = characterId });

    public Task<CharacterServiceResponse<Object>> GrantItemAsync(GmItemGrantRequest request)
        => PostAsync<Object>("item", request);

    public Task<CharacterServiceResponse<Object>> TransferCharacterAsync(GmCharacterTransferRequest request)
        => PostAsync<Object>("character/transfer", request);

    private async Task<CharacterServiceResponse<T>> PostAsync<T>(String action, Object payload)
    {
        if (String.IsNullOrWhiteSpace(_internalKey))
        {
            return new() { Result = (Int32)CharacterServiceResult.DatabaseFailure };
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/internal/gm/{action}") { Content = JsonContent.Create(payload) };
            request.Headers.Add(InternalSecurity.KeyHeader, _internalKey);
            request.Headers.Add(InternalSecurity.CallerHeader, "login");

            using var response = await _clients.CreateClient(ClientName).SendAsync(request);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>()
                    ?? new() { Result = (Int32)CharacterServiceResult.DatabaseFailure }
                : new() { Result = (Int32)CharacterServiceResult.DatabaseFailure };
        }
        catch (HttpRequestException)
        {
            return new() { Result = (Int32)CharacterServiceResult.DatabaseFailure };
        }
        catch (TaskCanceledException)
        {
            return new() { Result = (Int32)CharacterServiceResult.DatabaseFailure };
        }
    }
}

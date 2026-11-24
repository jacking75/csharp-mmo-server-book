using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Configuration;
using SharedProtocol;

namespace LoginServer.Infrastructure.CharacterInfo;

public sealed class CharacterInfoClient(IHttpClientFactory clients, IConfiguration configuration) : ICharacterInfoClient
{
    private const string ClientName = nameof(CharacterInfoClient);
    private readonly string _internalKey = configuration["CharacterInfo:InternalKey"] ?? string.Empty;

    public Task<CharacterServiceResponse<CharacterListData>> ListAsync(int worldId, long accountId, CancellationToken token = default)
        => PostAsync<CharacterListData>("list", new CharacterListRequest { WorldId = worldId, AccountId = accountId }, token);

    public Task<CharacterServiceResponse<CharacterDefaultsData>> DefaultsAsync(int worldId, CancellationToken token = default)
        => PostAsync<CharacterDefaultsData>("defaults", new CharacterDefaultsRequest { WorldId = worldId }, token);

    public Task<CharacterServiceResponse<long>> CreateAsync(int worldId, long accountId, CreateCharacterInfo info, string requestId,
        CancellationToken token = default)
        => PostAsync<long>("create", new CharacterCreateRequest
        {
            WorldId = worldId,
            AccountId = accountId,
            RequestId = requestId,
            Character = new CharacterCreateData
            {
                Nickname = info.Nickname,
                BodyType = info.BodyType,
                ClassCode = info.ClassCode,
                Eye = info.Eye,
                HairStyle = info.HairStyle,
                Mustache = info.Mustache,
                Cloak = info.Cloak,
                Pants = info.Pants,
                Dress = info.Dress,
                Armor = info.Armor,
                Helmet = info.Helmet,
            },
        }, token);

    public Task<CharacterServiceResponse<object>> DeleteAsync(int worldId, long accountId, long characterId, string nickName,
        string requestId, CancellationToken token = default)
        => PostAsync<object>("delete", new CharacterDeleteRequest
        {
            WorldId = worldId,
            AccountId = accountId,
            CharacterId = characterId,
            NickName = nickName,
            RequestId = requestId,
        }, token);

    public Task<CharacterServiceResponse<CharacterEntryData>> EntryAsync(int worldId, long accountId, string nickName,
        CancellationToken token = default)
        => PostAsync<CharacterEntryData>("entry",
            new CharacterEntryRequest { WorldId = worldId, AccountId = accountId, NickName = nickName }, token);

    private async Task<CharacterServiceResponse<T>> PostAsync<T>(string action, object payload, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(_internalKey))
        {
            return new() { Result = (int)CharacterServiceResult.DatabaseFailure };
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/internal/characters/{action}")
            {
                Content = JsonContent.Create(payload)
            };
            request.Headers.Add(InternalSecurity.KeyHeader, _internalKey);
            request.Headers.Add(InternalSecurity.CallerHeader, "login");

            using var response = await clients.CreateClient(ClientName).SendAsync(request, token);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>(cancellationToken: token) ?? new() { Result = 7 }
                : new() { Result = 7 };
        }
        catch (HttpRequestException)
        {
            return new() { Result = 7 };
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            return new() { Result = 7 };
        }
    }
}

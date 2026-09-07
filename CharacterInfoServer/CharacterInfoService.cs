using System.Text.Json;
using SharedProtocol;
using StackExchange.Redis;

namespace CharacterInfoServer;

public sealed class CharacterInfoService(DbWorkerClient worker, CharacterInfoOptions options, IConnectionMultiplexer redis)
{
    public async Task<CharacterServiceResponse<CharacterListData>> ListAsync(CharacterListRequest request, CancellationToken token)
    {
        var key = $"characters:{request.WorldId}:{request.AccountId}:list";
        if (!request.Refresh)
        {
            try { var cached = await redis.GetDatabase().StringGetAsync(key); if (cached.HasValue) { var value = JsonSerializer.Deserialize<CharacterServiceResponse<CharacterListData>>(cached.ToString()); if (value is not null) return value; } }
            catch (RedisException) { }
        }
        var result = await worker.PostAsync<CharacterListData>(request.WorldId, "/internal/characters/list", request, token);
        if (result.Result == 0) { try { await redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(result), TimeSpan.FromSeconds(options.CacheSeconds)); } catch (RedisException) { } }
        return result;
    }
    public Task<CharacterServiceResponse<CharacterDefaultsData>> DefaultsAsync(CharacterDefaultsRequest request, CancellationToken token) => worker.PostAsync<CharacterDefaultsData>(request.WorldId, "/internal/characters/defaults", request, token);
    public async Task<CharacterServiceResponse<long>> CreateAsync(CharacterCreateRequest request, CancellationToken token) { var result = await worker.PostAsync<long>(request.WorldId, "/internal/characters/create", request, token); Invalidate(request.WorldId, request.AccountId); return result; }
    public async Task<CharacterServiceResponse<object>> DeleteAsync(CharacterDeleteRequest request, CancellationToken token) { var result = await worker.PostAsync<object>(request.WorldId, "/internal/characters/delete", request, token); Invalidate(request.WorldId, request.AccountId); return result; }
    public Task<CharacterServiceResponse<CharacterEntryData>> EntryAsync(CharacterEntryRequest request, CancellationToken token) => worker.PostAsync<CharacterEntryData>(request.WorldId, "/internal/characters/entry", request, token);
    private void Invalidate(int worldId, long accountId) { try { redis.GetDatabase().KeyDelete($"characters:{worldId}:{accountId}:list"); } catch (RedisException) { } }
}

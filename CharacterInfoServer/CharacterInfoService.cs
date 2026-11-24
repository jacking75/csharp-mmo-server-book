using System.Text.Json;
using System.Collections.Concurrent;
using SharedProtocol;
using StackExchange.Redis;

namespace CharacterInfoServer;

public sealed class CharacterInfoService(DbWorkerClient worker, CharacterInfoOptions options, IConnectionMultiplexer redis)
{
    private readonly ConcurrentDictionary<string, long> _cacheGenerations = [];

    public async Task<CharacterServiceResponse<CharacterListData>> ListAsync(CharacterListRequest request, CancellationToken token)
    {
        var key = $"characters:{request.WorldId}:{request.AccountId}:list";
        var generation = _cacheGenerations.GetOrAdd(key, 0);
        if (!request.Refresh)
        {
            var cached = await ReadCachedListAsync(key);
            if (cached is not null)
            {
                return cached;
            }
        }

        var result = await worker.PostAsync<CharacterListData>(request.WorldId, "/internal/characters/list", request, token);
        if (result.Result == 0 && generation == _cacheGenerations.GetOrAdd(key, 0))
        {
            try
            {
                await redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(result), TimeSpan.FromSeconds(options.CacheSeconds));
            }
            catch (RedisException)
            {
            }
        }

        return result;
    }

    public Task<CharacterServiceResponse<CharacterDefaultsData>> DefaultsAsync(CharacterDefaultsRequest request, CancellationToken token)
        => worker.PostAsync<CharacterDefaultsData>(request.WorldId, "/internal/characters/defaults", request, token);

    public async Task<CharacterServiceResponse<long>> CreateAsync(CharacterCreateRequest request, CancellationToken token)
    {
        var result = await worker.PostAsync<long>(request.WorldId, "/internal/characters/create", request, token);
        if (result.Result == 0)
        {
            await InvalidateAsync(request.WorldId, request.AccountId);
        }

        return result;
    }

    public async Task<CharacterServiceResponse<object>> DeleteAsync(CharacterDeleteRequest request, CancellationToken token)
    {
        var result = await worker.PostAsync<object>(request.WorldId, "/internal/characters/delete", request, token);
        if (result.Result == 0)
        {
            await InvalidateAsync(request.WorldId, request.AccountId);
        }

        return result;
    }

    public Task<CharacterServiceResponse<CharacterEntryData>> EntryAsync(CharacterEntryRequest request, CancellationToken token)
        => worker.PostAsync<CharacterEntryData>(request.WorldId, "/internal/characters/entry", request, token);

    private async Task<CharacterServiceResponse<CharacterListData>?> ReadCachedListAsync(string key)
    {
        try
        {
            var cached = await redis.GetDatabase().StringGetAsync(key);
            if (cached.HasValue)
            {
                return JsonSerializer.Deserialize<CharacterServiceResponse<CharacterListData>>(cached.ToString());
            }
        }
        catch (RedisException)
        {
        }

        return null;
    }

    private async Task InvalidateAsync(int worldId, long accountId)
    {
        var key = $"characters:{worldId}:{accountId}:list";
        _cacheGenerations.AddOrUpdate(key, 1, static (_, generation) => generation + 1);

        try
        {
            await redis.GetDatabase().KeyDeleteAsync(key);
        }
        catch (RedisException)
        {
        }
    }
}

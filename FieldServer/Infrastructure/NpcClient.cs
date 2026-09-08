using System.Net.Http.Json;
using SharedProtocol;

namespace FieldServer.Infrastructure;

public sealed class NpcClient(HttpClient client)
{
    private readonly HttpClient _client = client;

    public async Task<NpcDamageResult?> DamageAsync(long npcId, long attackerCharacterId, int damage, int worldId, CancellationToken token)
    {
        try
        {
            using var response = await _client.PostAsJsonAsync("internal/npcs/damage",
                new NpcDamageRequest { WorldId = worldId, NpcId = npcId, AttackerCharacterId = attackerCharacterId, Damage = damage }, token);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<NpcDamageResult>(cancellationToken: token) : null;
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!token.IsCancellationRequested) { return null; }
    }
}

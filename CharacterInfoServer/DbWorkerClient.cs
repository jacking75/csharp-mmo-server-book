using System.Net.Http.Json;
using SharedProtocol;

namespace CharacterInfoServer;

public sealed class DbWorkerClient(IHttpClientFactory clients, CharacterInfoOptions options)
{
    public async Task<CharacterServiceResponse<T>> PostAsync<T>(int worldId, string path, object request, CancellationToken token)
    {
        var world = options.Worlds.SingleOrDefault(x => x.WorldId == worldId);
        if (world is null) return new CharacterServiceResponse<T> { Result = (int)CharacterServiceResult.WorldMismatch };
        try
        {
            var client = clients.CreateClient(nameof(DbWorkerClient)); client.BaseAddress = new Uri(world.DbWorkerBaseUrl, UriKind.Absolute);
            using var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(request) };
            message.Headers.Add("X-Internal-Key", world.InternalKey);
            using var response = await client.SendAsync(message, token);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>(cancellationToken: token) ?? new CharacterServiceResponse<T> { Result = 7 }
                : new CharacterServiceResponse<T> { Result = 7 };
        }
        catch { return new CharacterServiceResponse<T> { Result = 7 }; }
    }
}

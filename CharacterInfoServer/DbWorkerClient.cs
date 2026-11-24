using System.Net.Http.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SharedProtocol;

namespace CharacterInfoServer;

public sealed class DbWorkerClient(IHttpClientFactory clients, CharacterInfoOptions options, ILogger<DbWorkerClient>? logger = null)
{
    private readonly ILogger _logger = logger ?? NullLogger<DbWorkerClient>.Instance;

    public async Task<CharacterServiceResponse<T>> PostAsync<T>(int worldId, string path, object request, CancellationToken token)
    {
        var world = options.Worlds.SingleOrDefault(x => x.WorldId == worldId);
        if (world is null)
        {
            return new CharacterServiceResponse<T> { Result = (int)CharacterServiceResult.WorldMismatch };
        }

        try
        {
            var client = clients.CreateClient(nameof(DbWorkerClient));
            client.BaseAddress = new Uri(world.DbWorkerBaseUrl, UriKind.Absolute);

            using var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(request) };
            message.Headers.Add(InternalSecurity.KeyHeader, world.InternalKey);
            message.Headers.Add(InternalSecurity.CallerHeader, "character-info");

            using var response = await client.SendAsync(message, token);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>(cancellationToken: token)
                    ?? new CharacterServiceResponse<T> { Result = 7 }
                : new CharacterServiceResponse<T> { Result = 7 };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "[DbWorkerClient.Post] DBWorker call failed. WorldId: {WorldId} Path: {Path}", worldId, path);
            return new CharacterServiceResponse<T> { Result = 7 };
        }
    }
}

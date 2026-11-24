using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SharedProtocol;

sealed class TestHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

sealed class CharacterInfoHandler(bool deferList = false) : HttpMessageHandler
{
    private readonly TaskCompletionSource _listRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ListRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ReleaseList() => _listRelease.TrySetResult();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.ToString().EndsWith("/list", StringComparison.Ordinal) == true)
        {
            ListRequested.TrySetResult();
            if (deferList)
            {
                await _listRelease.Task.WaitAsync(cancellationToken);
            }

            return Json(new CharacterServiceResponse<CharacterListData> { Result = 0, Data = new CharacterListData() });
        }

        if (request.RequestUri?.ToString().EndsWith("/delete", StringComparison.Ordinal) == true)
        {
            return Json(new CharacterServiceResponse<object> { Result = 0, Data = new object() });
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
    };
}

sealed class DelayedHttpHandler : HttpMessageHandler
{
    // Field·NPC의 DB 스레드는 동기 Send를 쓴다.
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        => SendAsync(request, cancellationToken).GetAwaiter().GetResult();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.AbsolutePath.EndsWith("/acquire", StringComparison.OrdinalIgnoreCase) == true)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new CharacterServiceResponse<RuntimeData>())
            });
        }

        return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken)
            .ContinueWith<HttpResponseMessage>(_ => throw new OperationCanceledException(), CancellationToken.None);
    }
}

sealed class NeverCompletingHttpHandler : HttpMessageHandler
{
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        => SendAsync(request, cancellationToken).GetAwaiter().GetResult();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("Unreachable after cancellation.");
    }
}

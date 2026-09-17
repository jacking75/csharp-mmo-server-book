using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FieldServer.Infrastructure;
using SharedProtocol;

namespace UnitTests;

/// <summary>
/// runtime writer lease의 핵심 규칙만 메모리로 흉내 낸다. 테스트는 HTTP·DB 없이도 저장 경합을 재현한다(V01).
/// </summary>
internal sealed class FakeDbWorkerHandler : HttpMessageHandler
{
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private long _version = 1;
    private string? _owner;
    private readonly object _saveMetricsGate = new();
    private int _maxConcurrentSaves;

    public List<long> SaveVersions { get; } = [];
    public List<long> SaveDeadAtUnixMs { get; } = [];
    public int ReleaseCount { get; private set; }
    public int SaveCount { get; private set; }
    public int MaxConcurrentSaves => Volatile.Read(ref _maxConcurrentSaves);
    public int FailSaveNumber { get; set; }
    public bool HoldSaves { get; set; }
    public TaskCompletionSource<bool> SaveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> AllowSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("/acquire", StringComparison.OrdinalIgnoreCase))
        {
            var acquire = await request.Content!.ReadFromJsonAsync<RuntimeAcquireRequest>(_json, token);
            if (_owner is not null)
                return Response(new CharacterServiceResponse<RuntimeData> { Result = (int)CharacterServiceResult.Busy });
            _owner = acquire!.OwnerId;
            return Response(new CharacterServiceResponse<RuntimeData>
            {
                Data = new RuntimeData { OwnerEpoch = 1, StateVersion = _version, MapId = 1, PositionX = 1312, PositionY = 896, Hp = 100, Level = 1 },
            });
        }

        if (path.EndsWith("/save", StringComparison.OrdinalIgnoreCase))
        {
            var save = await request.Content!.ReadFromJsonAsync<RuntimeSaveRequest>(_json, token);
            var concurrent = Interlocked.Increment(ref _activeSaves);
            int saveNumber;
            lock (_saveMetricsGate)
            {
                saveNumber = ++SaveCount;
                SaveVersions.Add(save!.ExpectedVersion);
                SaveDeadAtUnixMs.Add(save.DeadAtUnixMs);
                // 최대값 2를 다른 스레드가 뒤늦게 1로 덮어쓰면 정상 워커도 실패로 판정된다.
                Volatile.Write(ref _maxConcurrentSaves, Math.Max(_maxConcurrentSaves, concurrent));
            }
            try
            {
                if (HoldSaves)
                {
                    SaveStarted.TrySetResult(true);
                    await AllowSave.Task.WaitAsync(token);
                }
                if (saveNumber == FailSaveNumber)
                    return Response(new CharacterServiceResponse<RuntimeData> { Result = (int)CharacterServiceResult.DatabaseFailure });
                if (_owner != save.OwnerId || save.ExpectedVersion != _version)
                    return Response(new CharacterServiceResponse<RuntimeData> { Result = (int)CharacterServiceResult.VersionConflict });
                _version++;
                return Response(new CharacterServiceResponse<RuntimeData>
                {
                    Data = new RuntimeData { OwnerEpoch = 1, StateVersion = _version, MapId = save.MapId, PositionX = save.PositionX, PositionY = save.PositionY, Hp = save.Hp, Level = 1 },
                });
            }
            finally { Interlocked.Decrement(ref _activeSaves); }
        }

        if (path.EndsWith("/release", StringComparison.OrdinalIgnoreCase))
        {
            ReleaseCount++;
            _owner = null;
            return Response(new CharacterServiceResponse<object> { Data = new object() });
        }

        return Response(new CharacterServiceResponse<object> { Result = (int)CharacterServiceResult.NotFound }, HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Response<T>(CharacterServiceResponse<T> body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = JsonContent.Create(body) };

    private int _activeSaves;
}

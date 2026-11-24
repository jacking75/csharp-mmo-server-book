using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FieldServer.Infrastructure;
using SharedProtocol;

namespace UnitTests;

/// <summary>
/// runtime writer lease의 핵심 규칙을 메모리로 흉내 낸다. 테스트는 HTTP·DB 없이도 저장 경합을 재현한다.
/// 진짜 <c>CharacterRepository</c>처럼 acquire마다 epoch를 올리고, 저장·반납은 소유자·epoch를, 저장은 lease 시한까지 본다.
/// (시한은 주입한 시계로 잰다. 진짜는 DB 시계로 재고 저장 성공마다 시한을 갱신한다.)
/// 캐릭터마다 상태가 따로다. 영수증은 요청 본문 해시까지 대조하는 진짜와 달리 RequestId만 본다.
/// 거래 정산은 횟수만 센다(<see cref="TradeSettleCount"/>) — 골드·아이템 이동은 흉내 내지 않는다.
/// </summary>
internal sealed class FakeDbWorkerHandler(TimeProvider? time = null, int leaseSeconds = 20) : HttpMessageHandler
{
    private sealed class CharacterState
    {
        public long Version = 1;
        public long Epoch;
        public string? Owner;
        public long LeaseExpiresAtUnixMs;
    }

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly Dictionary<long, CharacterState> _characters = [];
    private readonly Dictionary<string, CharacterServiceResponse<RuntimeData>> _receipts = [];
    private int _maxConcurrentSaves;
    private int _activeSaves;
    private int _tradeSettleCount;

    public List<long> SaveVersions { get; } = [];
    public List<long> SaveDeadAtUnixMs { get; } = [];
    public int ReleaseCount { get; private set; }
    public int SaveCount { get; private set; }
    public int MaxConcurrentSaves => Volatile.Read(ref _maxConcurrentSaves);
    public int FailSaveNumber { get; set; }

    /// <summary>이 번째 저장은 DB에 반영하되 응답은 실패로 돌려준다(응답 유실). 같은 RequestId의 재전송에는 영수증이 첫 결과를 재생한다.</summary>
    public int LoseResponseOfSaveNumber { get; set; }

    public long VersionOf(long characterId)
    {
        lock (_gate)
        {
            return StateOf(characterId).Version;
        }
    }

    public bool HoldSaves { get; set; }
    public TaskCompletionSource<bool> SaveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> AllowSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int TradeSettleCount => Volatile.Read(ref _tradeSettleCount);

    /// <summary>입장 때 돌려줄 가방이자, 가방 다시 읽기가 돌려줄 DB 상태. 버리기를 흉내 내도 바뀌지 않는다.</summary>
    public EquipmentStateData? Equipment { get; set; }

    /// <summary>버리기 요청마다 차례로 돌려줄 결과. 비면 성공이다.</summary>
    public Queue<int> DiscardResults { get; } = new();

    /// <summary>경제 요청이 들어온 순서("discard:번호", "load").</summary>
    public List<string> EconomyCalls { get; } = [];

    /// <summary>true면 거래 정산이 <see cref="AllowTradeSettle"/> 이 풀릴 때까지 붙잡힌다.</summary>
    public bool HoldTradeSettle { get; set; }
    public TaskCompletionSource<bool> TradeSettleStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> AllowTradeSettle { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private long NowUnixMs() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    // _gate 안에서만 부른다.
    private CharacterState StateOf(long characterId)
    {
        if (!_characters.TryGetValue(characterId, out var state))
        {
            _characters[characterId] = state = new CharacterState();
        }

        return state;
    }

    // Field의 DB 스레드는 동기 Send를 쓴다. 흉내는 비동기 쪽 하나로 둔다.
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken token)
        => SendAsync(request, token).GetAwaiter().GetResult();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;

        if (path.EndsWith("/acquire", StringComparison.OrdinalIgnoreCase))
        {
            return await AcquireAsync(request, token);
        }

        if (path.EndsWith("/save", StringComparison.OrdinalIgnoreCase))
        {
            return await SaveAsync(request, token);
        }

        if (path.EndsWith("/release", StringComparison.OrdinalIgnoreCase))
        {
            return await ReleaseAsync(request, token);
        }

        if (path.EndsWith("/trade/settle", StringComparison.OrdinalIgnoreCase))
        {
            return await SettleTradeAsync(token);
        }

        if (path.EndsWith("/items/discard", StringComparison.OrdinalIgnoreCase))
        {
            var discard = await request.Content!.ReadFromJsonAsync<ItemDiscardRequest>(_json, token);
            int result;
            lock (_gate)
            {
                EconomyCalls.Add($"discard:{discard!.CharacterItemId}");
                result = DiscardResults.Count > 0 ? DiscardResults.Dequeue() : 0;
            }

            return Response(new CharacterServiceResponse<object> { Result = result, Data = result == 0 ? new object() : null });
        }

        if (path.EndsWith("/equipment/load", StringComparison.OrdinalIgnoreCase))
        {
            lock (_gate)
            {
                EconomyCalls.Add("load");
            }

            return Response(new CharacterServiceResponse<EquipmentStateData> { Data = Equipment ?? new EquipmentStateData() });
        }

        return Response(new CharacterServiceResponse<object> { Result = (int)CharacterServiceResult.NotFound }, HttpStatusCode.NotFound);
    }

    private async Task<HttpResponseMessage> AcquireAsync(HttpRequestMessage request, CancellationToken token)
    {
        var acquire = await request.Content!.ReadFromJsonAsync<RuntimeAcquireRequest>(_json, token);

        lock (_gate)
        {
            var state = StateOf(acquire!.CharacterId);
            if (state.Owner is not null && state.LeaseExpiresAtUnixMs >= NowUnixMs())
            {
                return Failure(CharacterServiceResult.Busy);
            }

            state.Owner = acquire.OwnerId;
            state.Epoch++;
            state.LeaseExpiresAtUnixMs = NowUnixMs() + leaseSeconds * 1000L;

            return Response(new CharacterServiceResponse<RuntimeData>
            {
                Data = new RuntimeData
                {
                    OwnerEpoch = state.Epoch, StateVersion = state.Version, MapId = 1,
                    PositionX = 1312, PositionY = 896, Hp = 100, Level = 1, Equipment = Equipment, Gold = Equipment?.Gold ?? 0,
                },
            });
        }
    }

    private async Task<HttpResponseMessage> SaveAsync(HttpRequestMessage request, CancellationToken token)
    {
        var save = await request.Content!.ReadFromJsonAsync<RuntimeSaveRequest>(_json, token);
        var concurrent = Interlocked.Increment(ref _activeSaves);

        int saveNumber;
        lock (_gate)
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
            {
                return Failure(CharacterServiceResult.DatabaseFailure);
            }

            lock (_gate)
            {
                return ApplySave(save, saveNumber);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _activeSaves);
        }
    }

    // _gate 안에서만 부른다.
    private HttpResponseMessage ApplySave(RuntimeSaveRequest save, int saveNumber)
    {
        if (_receipts.TryGetValue(save.RequestId, out var receipt))
        {
            return Response(receipt);
        }

        var state = StateOf(save.CharacterId);
        if (state.Owner != save.OwnerId || save.OwnerEpoch != state.Epoch || save.ExpectedVersion != state.Version
            || state.LeaseExpiresAtUnixMs < NowUnixMs())
        {
            return Failure(CharacterServiceResult.VersionConflict);
        }

        state.Version++;
        state.LeaseExpiresAtUnixMs = NowUnixMs() + leaseSeconds * 1000L;

        var applied = new CharacterServiceResponse<RuntimeData>
        {
            Data = new RuntimeData
            {
                OwnerEpoch = state.Epoch, StateVersion = state.Version, MapId = save.MapId,
                PositionX = save.PositionX, PositionY = save.PositionY, Hp = save.Hp, Level = 1,
            },
        };
        _receipts[save.RequestId] = applied;

        if (saveNumber == LoseResponseOfSaveNumber)
        {
            return Failure(CharacterServiceResult.DatabaseFailure);
        }

        return Response(applied);
    }

    private async Task<HttpResponseMessage> ReleaseAsync(HttpRequestMessage request, CancellationToken token)
    {
        var release = await request.Content!.ReadFromJsonAsync<RuntimeLeaseRequest>(_json, token);

        lock (_gate)
        {
            ReleaseCount++;
            var state = StateOf(release!.CharacterId);
            if (state.Owner == release.OwnerId && state.Epoch == release.OwnerEpoch)
            {
                state.Owner = null;
            }
        }

        return Response(new CharacterServiceResponse<object> { Data = new object() });
    }

    private async Task<HttpResponseMessage> SettleTradeAsync(CancellationToken token)
    {
        Interlocked.Increment(ref _tradeSettleCount);

        if (HoldTradeSettle)
        {
            TradeSettleStarted.TrySetResult(true);
            await AllowTradeSettle.Task.WaitAsync(token);
        }

        return Response(new CharacterServiceResponse<object> { Data = new object() });
    }

    private static HttpResponseMessage Failure(CharacterServiceResult result)
        => Response(new CharacterServiceResponse<RuntimeData> { Result = (int)result });

    private static HttpResponseMessage Response<T>(CharacterServiceResponse<T> body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = JsonContent.Create(body) };
}

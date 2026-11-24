using SharedProtocol;
using SharedWorld;
using FieldServer.World;

namespace FieldServer;

/// <summary>
/// 입장 등록소. 자기 점유율을 등록소에도 알린다 — 증설·축소 판단의 재료다.
/// </summary>
public sealed class AdmissionRegistry : SharedDiscovery.IServiceLoadProbe
{
    private sealed record Entry(FieldJoinRequest Request, long LastRenewedTimestamp, PlayerState Player);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new();
    private readonly Dictionary<long, string> _byAccount = new();
    private readonly Dictionary<long, string> _byCharacter = new();
    private readonly FieldOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly FieldWorld _world;

    public AdmissionRegistry(FieldOptions options, TimeProvider timeProvider, FieldWorld world)
    {
        _options = options;
        _timeProvider = timeProvider;
        _world = world;
    }

    public AdmissionRegistry(FieldOptions options, TimeProvider timeProvider)
        : this(options, timeProvider, new FieldWorld(new StatCatalog(), new NpcTypeCatalog(), timeProvider, options)) { }

    public FieldJoinResponse Join(FieldJoinRequest request)
    {
        if (request.MapId == 0)
        {
            request.MapId = _options.MapId;
        }

        return Join(request, new RuntimeData { MapId = request.MapId, PositionX = _options.SpawnX, PositionY = _options.SpawnY });
    }

    public bool TryGetJoin(FieldJoinRequest request, out FieldJoinResponse response)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(request.AdmissionId, out var entry) && SameRequest(entry.Request, request))
            {
                response = CreateResponse(FieldAdmissionResult.None, request, new RuntimeData
                {
                    MapId = entry.Player.MapId,
                    PositionX = entry.Player.X,
                    PositionY = entry.Player.Y,
                });
                return true;
            }

            response = null!;
            return false;
        }
    }

    public FieldJoinResponse Join(FieldJoinRequest request, RuntimeData runtime)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(request.AdmissionId, out var existing))
            {
                return SameRequest(existing.Request, request)
                    ? CreateResponse(FieldAdmissionResult.None, request)
                    : CreateResponse(FieldAdmissionResult.InvalidRequest, request);
            }

            if (request.WorldId != _options.WorldId || request.ChannelId != _options.ChannelId || !Serves(request.MapId))
            {
                return CreateResponse(FieldAdmissionResult.WorldOrChannelMismatch, request);
            }

            if (_byAccount.ContainsKey(request.AccountId) || _byCharacter.ContainsKey(request.CharacterId))
            {
                return CreateResponse(FieldAdmissionResult.AlreadyAdmitted, request);
            }

            if (_entries.Count >= _options.MaxCharacters)
            {
                return CreateResponse(FieldAdmissionResult.Full, request);
            }

            if (runtime.MapId != request.MapId)
            {
                return CreateResponse(FieldAdmissionResult.InvalidRequest, request, runtime);
            }

            // 맵 자료가 바뀌어 저장된 위치가 막히면 그 맵의 기본 Spawn으로 보정해 입장시킨다.
            if (!MapCatalog.IsWalkable(runtime.MapId, runtime.PositionX, runtime.PositionY)
                && MapCatalog.TryGet(runtime.MapId, out var map))
            {
                runtime.PositionX = map.SpawnX;
                runtime.PositionY = map.SpawnY;
            }

            if (!MapCatalog.IsWalkable(runtime.MapId, runtime.PositionX, runtime.PositionY)
                || !_world.TryAdd(request, runtime) || !_world.TryGet(request.AdmissionId, out var player))
            {
                return CreateResponse(FieldAdmissionResult.InvalidRequest, request, runtime);
            }

            _entries.Add(request.AdmissionId, new Entry(request, _timeProvider.GetTimestamp(), player));
            _byAccount.Add(request.AccountId, request.AdmissionId);
            _byCharacter.Add(request.CharacterId, request.AdmissionId);
            return CreateResponse(FieldAdmissionResult.None, request, runtime);
        }
    }

    public PlayerState? Leave(string gatewayInstanceId, string admissionId)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(admissionId, out var entry)
                && entry.Request.GatewayInstanceId == gatewayInstanceId)
            {
                RemoveUnsafe(admissionId, entry);
                return entry.Player;
            }

            return null;
        }
    }

    /// <summary>
    /// 재접속한 클라이언트에게 이 입장을 다시 묶는다. 캐릭터는 월드에 그대로 있으므로 세션 ID만 바뀐다.
    /// route epoch는 그대로 둔다 — 맵이 바뀐 것이 아니고, 옛 연결은 이미 닫혀 늦은 패킷이 올 곳이 없다.
    /// </summary>
    public bool Rebind(string gatewayInstanceId, string admissionId, string sessionId, out PlayerState player)
    {
        lock (_gate)
        {
            player = null!;
            if (string.IsNullOrEmpty(sessionId) || !_entries.TryGetValue(admissionId, out var entry)
                || entry.Request.GatewayInstanceId != gatewayInstanceId)
            {
                return false;
            }

            // Entry.Request는 PlayerState.Admission과 같은 객체다. 여기만 고치면 양쪽이 함께 바뀐다.
            entry.Request.SessionId = sessionId;
            _entries[admissionId] = entry with { LastRenewedTimestamp = _timeProvider.GetTimestamp() };
            player = entry.Player;
            return true;
        }
    }

    /// <summary>
    /// 이 입장의 주인 Gateway 를 바꾼다. 캐릭터는 월드에 그대로 있고 주인 이름과 세션 ID 만 바뀐다.
    ///
    /// <paramref name="previousGatewayInstanceId"/> 를 확인하는 것이 요점이다. 확인하지 않으면 누구든
    /// 남의 입장을 자기 것이라 주장할 수 있고, 그 순간 원래 주인의 갱신이 전부 "내 것이 아님"으로 떨어진다.
    /// </summary>
    public bool Handover(
        string previousGatewayInstanceId, string gatewayInstanceId, string admissionId, string sessionId, out PlayerState player)
    {
        lock (_gate)
        {
            player = null!;
            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(gatewayInstanceId)
                || !_entries.TryGetValue(admissionId, out var entry)
                || entry.Request.GatewayInstanceId != previousGatewayInstanceId)
            {
                return false;
            }

            // Entry.Request는 PlayerState.Admission과 같은 객체다. 여기만 고치면 양쪽이 함께 바뀐다.
            entry.Request.GatewayInstanceId = gatewayInstanceId;
            entry.Request.SessionId = sessionId;
            _entries[admissionId] = entry with { LastRenewedTimestamp = _timeProvider.GetTimestamp() };
            player = entry.Player;
            return true;
        }
    }

    /// <summary>
    /// Gateway 의 lease 갱신. HTTP 스레드에서 불리므로 월드를 건드리지 않는다 —
    /// 이미 만료된 입장은 "없음"으로만 답하고, 제거와 마지막 저장은 루프의 <see cref="TakeExpired"/> 가 맡는다.
    /// </summary>
    public FieldRenewResponse Renew(string gatewayInstanceId, IReadOnlyCollection<string> admissionIds)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetTimestamp();
            var response = new FieldRenewResponse();

            foreach (var admissionId in admissionIds)
            {
                if (_entries.TryGetValue(admissionId, out var entry)
                    && entry.Request.GatewayInstanceId == gatewayInstanceId && !IsExpired(entry, now))
                {
                    _entries[admissionId] = entry with { LastRenewedTimestamp = _timeProvider.GetTimestamp() };
                    response.RenewedAdmissionIds.Add(admissionId);
                }
                else
                {
                    response.MissingAdmissionIds.Add(admissionId);
                }
            }

            return response;
        }
    }

    public IReadOnlyList<PlayerState> TakeExpired()
    {
        lock (_gate)
        {
            var expired = new List<PlayerState>();
            var now = _timeProvider.GetTimestamp();

            foreach (var (id, entry) in _entries.ToArray())
            {
                if (!IsExpired(entry, now))
                {
                    continue;
                }

                expired.Add(entry.Player);
                RemoveUnsafe(id, entry);
            }

            return expired;
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>지금 이 Field 가 들고 있는 캐릭터 수.</summary>
    int SharedDiscovery.IServiceLoadProbe.Characters => Count;

    /// <summary>이 Field 의 정원. 점유율은 이 둘의 비다.</summary>
    int SharedDiscovery.IServiceLoadProbe.MaxCharacters => _options.MaxCharacters;

    private bool IsExpired(Entry entry, long now) =>
        _timeProvider.GetElapsedTime(entry.LastRenewedTimestamp, now) >= TimeSpan.FromSeconds(_options.LeaseSeconds);

    private void RemoveUnsafe(string id, Entry entry)
    {
        _entries.Remove(id);
        _byAccount.Remove(entry.Request.AccountId);
        _byCharacter.Remove(entry.Request.CharacterId);
        _world.Remove(id, out _);
    }

    private FieldJoinResponse CreateResponse(FieldAdmissionResult result, FieldJoinRequest request, RuntimeData? runtime = null) => new()
    {
        Result = (int)result,
        GatewayInstanceId = request.GatewayInstanceId,
        AdmissionId = request.AdmissionId,
        CharacterId = request.CharacterId,
        WorldId = request.WorldId,
        ChannelId = request.ChannelId,
        MapId = runtime?.MapId ?? request.MapId,
        SpawnX = runtime?.PositionX ?? _options.SpawnX,
        SpawnY = runtime?.PositionY ?? _options.SpawnY,
    };

    private static bool SameRequest(FieldJoinRequest left, FieldJoinRequest right) =>
        left.GatewayInstanceId == right.GatewayInstanceId && left.AccountId == right.AccountId
        && left.CharacterId == right.CharacterId && left.NickName == right.NickName
        && left.WorldId == right.WorldId && left.ChannelId == right.ChannelId && left.MapId == right.MapId
        && left.SessionId == right.SessionId && left.AccountAdmissionId == right.AccountAdmissionId
        && left.RouteEpoch == right.RouteEpoch;

    private bool Serves(int mapId) => (_options.ServedMapIds.Count == 0 ? mapId == _options.MapId : _options.ServedMapIds.Contains(mapId))
        && MapCatalog.TryGet(mapId, out _);
}

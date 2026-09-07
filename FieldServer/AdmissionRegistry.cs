using SharedProtocol;

namespace FieldServer;

public sealed class AdmissionRegistry
{
    private sealed record Entry(FieldJoinRequest Request, long LastRenewedTimestamp);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new();
    private readonly Dictionary<long, string> _byAccount = new();
    private readonly Dictionary<long, string> _byCharacter = new();
    private readonly FieldOptions _options;
    private readonly TimeProvider _timeProvider;

    public AdmissionRegistry(FieldOptions options, TimeProvider timeProvider)
    {
        _options = options;
        _timeProvider = timeProvider;
    }

    public FieldJoinResponse Join(FieldJoinRequest request)
    {
        lock (_gate)
        {
            RemoveExpiredUnsafe();
            if (_entries.TryGetValue(request.AdmissionId, out var existing))
            {
                return SameRequest(existing.Request, request)
                    ? CreateResponse(FieldAdmissionResult.None, request)
                    : CreateResponse(FieldAdmissionResult.InvalidRequest, request);
            }

            if (request.WorldId != _options.WorldId || request.ChannelId != _options.ChannelId)
                return CreateResponse(FieldAdmissionResult.WorldOrChannelMismatch, request);
            if (_byAccount.ContainsKey(request.AccountId) || _byCharacter.ContainsKey(request.CharacterId))
                return CreateResponse(FieldAdmissionResult.AlreadyAdmitted, request);
            if (_entries.Count >= _options.MaxCharacters)
                return CreateResponse(FieldAdmissionResult.Full, request);

            _entries.Add(request.AdmissionId, new Entry(request, _timeProvider.GetTimestamp()));
            _byAccount.Add(request.AccountId, request.AdmissionId);
            _byCharacter.Add(request.CharacterId, request.AdmissionId);
            return CreateResponse(FieldAdmissionResult.None, request);
        }
    }

    public void Leave(string gatewayInstanceId, string admissionId)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(admissionId, out var entry)
                && entry.Request.GatewayInstanceId == gatewayInstanceId)
                RemoveUnsafe(admissionId, entry);
        }
    }

    public FieldRenewResponse Renew(string gatewayInstanceId, IReadOnlyCollection<string> admissionIds)
    {
        lock (_gate)
        {
            RemoveExpiredUnsafe();
            var response = new FieldRenewResponse();
            foreach (var admissionId in admissionIds)
            {
                if (_entries.TryGetValue(admissionId, out var entry)
                    && entry.Request.GatewayInstanceId == gatewayInstanceId)
                {
                    _entries[admissionId] = entry with { LastRenewedTimestamp = _timeProvider.GetTimestamp() };
                    response.RenewedAdmissionIds.Add(admissionId);
                }
                else response.MissingAdmissionIds.Add(admissionId);
            }
            return response;
        }
    }

    public void RemoveExpired()
    {
        lock (_gate) RemoveExpiredUnsafe();
    }

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    private void RemoveExpiredUnsafe()
    {
        var now = _timeProvider.GetTimestamp();
        var lease = TimeSpan.FromSeconds(_options.LeaseSeconds);
        foreach (var (id, entry) in _entries.ToArray())
            if (_timeProvider.GetElapsedTime(entry.LastRenewedTimestamp, now) >= lease)
                RemoveUnsafe(id, entry);
    }

    private void RemoveUnsafe(string id, Entry entry)
    {
        _entries.Remove(id);
        _byAccount.Remove(entry.Request.AccountId);
        _byCharacter.Remove(entry.Request.CharacterId);
    }

    private FieldJoinResponse CreateResponse(FieldAdmissionResult result, FieldJoinRequest request) => new()
    {
        Result = (int)result,
        GatewayInstanceId = request.GatewayInstanceId,
        AdmissionId = request.AdmissionId,
        CharacterId = request.CharacterId,
        WorldId = request.WorldId,
        ChannelId = request.ChannelId,
        MapId = _options.MapId,
        SpawnX = _options.SpawnX,
        SpawnY = _options.SpawnY,
    };

    private static bool SameRequest(FieldJoinRequest left, FieldJoinRequest right) =>
        left.GatewayInstanceId == right.GatewayInstanceId && left.AccountId == right.AccountId
        && left.CharacterId == right.CharacterId && left.NickName == right.NickName
        && left.WorldId == right.WorldId && left.ChannelId == right.ChannelId;
}

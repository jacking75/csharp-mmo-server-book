using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using SharedProtocol;

namespace GatewayServer.Handlers;

// 운영 명령과 파티 변경처럼 입장한 세션에 대해 Field 에 보내는 단발성 명령.
public sealed partial class FieldAdmissionProcessor
{
    /// <summary>
    /// 운영 명령으로 이 계정을 끊는다. 입장까지 마친 세션만 대상이다 — 아직 입장 중인 세션은
    /// 잠시 뒤 어차피 정리되고, 그 사이에 끊으면 Field에 반쯤 만들어진 입장이 남는다.
    /// </summary>
    public bool Kick(long accountId, Action<string> notify)
    {
        var target = _active.FirstOrDefault(entry => entry.Value.User.AccountId == accountId);
        if (target.Key is null)
        {
            return false;
        }

        notify(target.Key);
        if (!BeginLeave(target.Key))
        {
            return false;
        }

        _connections.Close(target.Key);
        return true;
    }

    /// <summary>
    /// 운영 명령으로 캐릭터를 옮긴다. 같은 맵 안에서만 옮긴다 —
    /// 맵을 넘는 이동은 전이 절차(prepare/commit/activate) 전체를 타야 하고, 그것은 포탈이 하는 일이다.
    /// </summary>
    public bool Teleport(long characterId, int mapId, float x, float y)
    {
        var target = _active.FirstOrDefault(entry => entry.Value.User.CharacterId == characterId);
        if (target.Key is null || target.Value.User.MapId != mapId
            || !_routes.TryGet(mapId, target.Value.User.ChannelId, out var route))
        {
            return false;
        }

        try
        {
            using var request = CreateFieldPost(FieldUri(route, "internal/field/teleport"), new FieldTeleportRequest
            {
                GatewayInstanceId = _gatewayInstanceId,
                AdmissionId = target.Value.AdmissionId,
                MapId = mapId,
                X = x,
                Y = y,
            });
            using var response = _http.Send(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Ops teleport failed. Character={CharacterId} Map={MapId}", characterId, mapId);
            return false;
        }
    }

    /// <summary>
    /// Field가 들고 있는 이 캐릭터의 사본을 DB에서 다시 읽게 한다.
    /// 접속 중이 아니면 할 일이 없다 — 다음 입장에서 어차피 DB를 읽는다.
    /// </summary>
    public bool RefreshCharacter(long characterId)
    {
        var target = _active.FirstOrDefault(entry => entry.Value.User.CharacterId == characterId);
        if (target.Key is null || !_routes.TryGet(target.Value.User.MapId, target.Value.User.ChannelId, out var route))
        {
            return false;
        }

        try
        {
            using var request = CreateFieldPost(FieldUri(route, "internal/field/refresh"), new FieldRefreshRequest
            {
                GatewayInstanceId = _gatewayInstanceId,
                AdmissionId = target.Value.AdmissionId,
            });
            using var response = _http.Send(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Ops refresh failed. Character={CharacterId}", characterId);
            return false;
        }
    }

    /// <summary>
    /// 이 세션의 캐릭터와 경험치를 나눌 사람들을 Field에 밀어 넣는다.
    /// Field는 Redis를 보지 않으므로, 파티가 바뀌었다는 사실이 Field에 닿는 길은 이것뿐이다.
    /// </summary>
    public bool PushPartyMembers(string sessionId, IReadOnlyList<long> memberCharacterIds)
    {
        if (!_active.TryGetValue(sessionId, out var command))
        {
            return false;
        }

        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route))
        {
            return false;
        }

        try
        {
            using var request = CreateFieldPost(FieldUri(route, "internal/field/party"), new FieldPartyRequest
            {
                GatewayInstanceId = _gatewayInstanceId,
                AdmissionId = command.AdmissionId,
                MemberCharacterIds = [.. memberCharacterIds],
            });
            using var response = _http.Send(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Party member push failed. Session={SessionId}", sessionId);
            return false;
        }
    }
}

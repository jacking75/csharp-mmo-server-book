using System;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SharedObservability;
using SharedProtocol;

namespace GatewayServer.Handlers;

// 맵·채널 전이: 출발 Field 의 prepare/commit 과 도착 Field 의 activate 를 잇는다.
public sealed partial class FieldAdmissionProcessor
{
    public async Task TransferAsync(FieldTransferRequest request, CancellationToken token)
    {
        if (!Guid.TryParseExact(request.TransferId, "N", out _) || !_active.TryGetValue(request.SessionId, out var current)
            || current.AdmissionId != request.AdmissionId || current.RouteEpoch != request.RouteEpoch
            || current.User.MapId != request.SourceMapId
            || !_routes.TryGet(request.SourceMapId, current.User.ChannelId, out var source))
        {
            return;
        }

        if (!_transferring.TryAdd(request.SessionId, 0))
        {
            return;
        }

        try
        {
            await TransferAsync(request, current, source, token);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // 어느 단계에서 던졌든 출발 Field 는 이 사람을 "전이 중"으로 붙잡고 있을 수 있다. 풀어 주지 않으면 재접속 전까지 움직이지 못한다.
            // 이미 commit 이 끝났다면 취소는 대상이 없어 아무 일도 하지 않는다. 취소 자체의 실패는 원래 예외를 가리지 않는다.
            try
            {
                await CancelSourceTransferAsync(request, current, source, CancellationToken.None);
            }
            catch (Exception)
            {
            }

            throw;
        }
        finally
        {
            _transferring.TryRemove(request.SessionId, out _);
        }
    }

    private Task<bool> CancelSourceTransferAsync(FieldTransferRequest request, FieldAdmissionCommand current,
        FieldRouteOptions source, CancellationToken token)
        => PostOkAsync(FieldUri(source, "internal/field/transfer/cancel"), SourceTransferRequest(request, current), token);

    /// <summary>출발 Field 에 보내는 commit·cancel 요청. 출발 쪽의 경로 세대(RouteEpoch)를 싣는다.</summary>
    private FieldTransferCommitRequest SourceTransferRequest(FieldTransferRequest request, FieldAdmissionCommand current) => new()
    {
        TransferId = request.TransferId,
        GatewayInstanceId = _gatewayInstanceId,
        SessionId = request.SessionId,
        AdmissionId = request.AdmissionId,
        RouteEpoch = current.RouteEpoch,
        TargetMapId = request.TargetMapId,
        TargetX = request.TargetX,
        TargetY = request.TargetY,
    };

    private async Task TransferAsync(FieldTransferRequest request, FieldAdmissionCommand current,
        FieldRouteOptions source, CancellationToken token)
    {
        // 사람이 채널을 골랐으면 그 번호를 그대로 쓴다. 그러지 않았으면 맵 종류가 정한다 —
        // 보통 맵은 지금 채널을 그대로 따라가고, 인스턴스 맵은 파티 단위로 빈 자리를 배정받는다.
        var chosenChannel = request.TargetChannelId > 0;
        var targetChannelId = chosenChannel ? request.TargetChannelId : ResolveChannel(request.TargetMapId, current.User);
        if (targetChannelId == 0 || !_routes.TryGet(request.TargetMapId, targetChannelId, out var target))
        {
            await RejectMissingTargetAsync(request, current, source, chosenChannel, token);
            return;
        }

        // prepare/commit/activate 3회 호출을 하나의 요청으로 묶는다.
        using var activity = GatewayTracing.Source.StartActivity("field transfer", ActivityKind.Server);
        var transfer = new FieldTransferCommitRequest
        {
            TransferId = request.TransferId,
            GatewayInstanceId = _gatewayInstanceId,
            SessionId = request.SessionId,
            AdmissionId = request.AdmissionId,
            RouteEpoch = Interlocked.Increment(ref _routeEpoch),
            TargetMapId = request.TargetMapId,
            TargetX = request.TargetX,
            TargetY = request.TargetY,
            AccountId = current.User.AccountId,
            CharacterId = current.User.CharacterId,
            NickName = current.User.NickName,
            WorldId = current.User.WorldId,
            ChannelId = targetChannelId,
        };
        var sourceTransfer = SourceTransferRequest(request, current);

        var prepare = new FieldTransferPrepareRequest
        {
            TransferId = request.TransferId,
            WorldId = current.User.WorldId,
            TargetMapId = request.TargetMapId,
            TargetChannelId = targetChannelId,
        };
        if (!await PostOkAsync(FieldUri(target, "internal/field/transfer/prepare"), prepare, token))
        {
            await PostOkAsync(FieldUri(source, "internal/field/transfer/cancel"), sourceTransfer, token);
            if (chosenChannel)
            {
                ReplyChannelChange(request.SessionId, ChannelChangeResult.Failed, current.User.ChannelId, request.SourceMapId, current);
            }

            return;
        }

        if (!await PostOkAsync(FieldUri(source, "internal/field/transfer/commit"), sourceTransfer, token))
        {
            // 원래 Field 가 아직 이 사람을 "전이 중"으로 붙잡고 있을 수 있다. 풀어 주지 않으면 재접속 전까지 움직이지 못한다.
            // 이미 저장·퇴장까지 끝난 뒤 응답만 잃은 경우라면 취소는 대상이 없어 아무 일도 하지 않는다.
            if (chosenChannel)
            {
                ReplyChannelChange(request.SessionId, ChannelChangeResult.Failed, current.User.ChannelId, request.SourceMapId, current);
            }
            else
            {
                await PostOkAsync(FieldUri(source, "internal/field/transfer/cancel"), sourceTransfer, token);
            }

            return;
        }

        var activated = await PostAsync<FieldJoinResponse>(FieldUri(target, "internal/field/transfer/activate"), transfer, token);
        CompleteTransfer(request, current, activated, transfer.RouteEpoch, targetChannelId, chosenChannel);
    }

    /// <summary>도착할 Field 가 없다. 사람이 고른 채널이면 알리고, 포털이면 출발 Field 의 전이 중 표시만 푼다.</summary>
    private async Task RejectMissingTargetAsync(FieldTransferRequest request, FieldAdmissionCommand current,
        FieldRouteOptions source, bool chosenChannel, CancellationToken token)
    {
        // 사람이 고른 채널이 없으면 그 사실을 알려야 한다(ReplyChannelChange 가 취소도 함께 보낸다).
        // 포털은 알릴 상대가 없으므로 출발 Field 의 전이 중 표시만 푼다. 도착 Field 가 돌아오면 다음 틱에 다시 시도된다.
        if (chosenChannel)
        {
            ReplyChannelChange(
                request.SessionId, ChannelChangeResult.ChannelNotFound, current.User.ChannelId, request.SourceMapId, current);
        }
        else
        {
            _logger.LogWarning("Portal target has no Field. Session={SessionId} Map={SourceMapId}->{TargetMapId}",
                request.SessionId, request.SourceMapId, request.TargetMapId);
            await CancelSourceTransferAsync(request, current, source, token);
        }
    }

    /// <summary>도착 Field 가 받아들였다. 경로를 새 맵·채널로 바꾸고 클라이언트에 알린다.</summary>
    private void CompleteTransfer(FieldTransferRequest request, FieldAdmissionCommand current, FieldJoinResponse activated,
        long routeEpoch, int targetChannelId, bool chosenChannel)
    {
        if (activated is not { Result: 0 } || activated.MapId != request.TargetMapId)
        {
            _active.TryRemove(request.SessionId, out _);
            _connections.Close(request.SessionId);
            return;
        }

        var moved = current with
        {
            User = current.User with { MapId = request.TargetMapId, ChannelId = targetChannelId },
            RouteEpoch = routeEpoch,
        };
        if (!_active.TryUpdate(request.SessionId, moved, current))
        {
            return;
        }

        // 떠나온 맵이 인스턴스였으면 그 자리에서 빠진 것이다. 목적지 자리는 ResolveChannel 이 이미 잡았다.
        ReleaseInstanceSlot(current.User, request.SourceMapId, current.User.ChannelId);

        // 도착 Field 의 캐릭터는 빈 파티 명단으로 시작한다. HTTP 는 작업 스레드가 보낸다.
        TryQueue(moved with { Kind = FieldAdmissionKind.PartySync });

        // 채널을 고른 쪽에는 결과를 먼저 알린다. 그다음 오는 MapChanged 가 실제 도착지다.
        if (chosenChannel)
        {
            ReplyChannelChange(request.SessionId, ChannelChangeResult.None, targetChannelId, request.TargetMapId, moved);
        }

        var changed = MemoryPack.MemoryPackSerializer.Serialize(new MapChanged
        {
            MapId = activated.MapId,
            MapDataVersion = SharedWorld.MapCatalog.MapDataVersion,
            RouteEpoch = routeEpoch,
            SpawnX = activated.SpawnX,
            SpawnY = activated.SpawnY,
            ChannelId = targetChannelId,
        });
        PacketHeader.Write(changed, PacketId.MapChanged);
        _connections.Send(request.SessionId, changed);
    }

    /// <summary>
    /// 채널 변경의 결과를 클라이언트에 알린다. 전이가 실패해 원래 자리에 남은 경우에는
    /// 그 Field 가 이 사람을 아직 "전이 중"으로 붙잡고 있으므로 함께 풀어 준다 —
    /// 풀지 않으면 이동도 전투도 막힌 채로 남는다.
    /// </summary>
    private void ReplyChannelChange(string sessionId, ChannelChangeResult result, int channelId, int mapId, FieldAdmissionCommand command)
    {
        if (result != ChannelChangeResult.None && _routes.TryGet(mapId, command.User.ChannelId, out var route))
        {
            var cancel = new FieldTransferCommitRequest
            {
                TransferId = Guid.NewGuid().ToString("N"),
                GatewayInstanceId = _gatewayInstanceId,
                SessionId = sessionId,
                AdmissionId = command.AdmissionId,
                RouteEpoch = command.RouteEpoch,
            };
            PostOkAsync(FieldUri(route, "internal/field/transfer/cancel"), cancel, CancellationToken.None)
                .Observe(_logger, "field transfer cancellation");
        }

        var data = MemoryPack.MemoryPackSerializer.Serialize(new ChannelChangeResponse { Result = (short)result, ChannelId = channelId });
        PacketHeader.Write(data, PacketId.ChannelChangeResponse);
        _connections.Send(sessionId, data);
    }

    private async Task<bool> PostOkAsync(Uri uri, object payload, CancellationToken token)
    {
        using var request = CreateFieldPost(uri, payload);
        using var response = await _http.SendAsync(request, token);
        return response.IsSuccessStatusCode;
    }

    private async Task<T> PostAsync<T>(Uri uri, object payload, CancellationToken token)
    {
        using var request = CreateFieldPost(uri, payload);
        using var response = await _http.SendAsync(request, token);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(cancellationToken: token) : default;
    }
}

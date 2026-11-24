using FieldServer.Infrastructure;
using SharedProtocol;
using SharedWorld;

namespace FieldServer.World;

// ---- 맵·채널 전이 --------------------------------------------------------------------
// 떠나는 쪽: 포털·채널 변경으로 전이를 시작해 Gateway 에 요청하고, 확정(commit)되면 도착 자리를 저장하고 lease를 반납한다.
// 받는 쪽: 예약(prepare)을 잡아 두었다가 활성화(activate)되면 입장시킨다.
public sealed partial class FieldRuntime
{
    /// <summary>
    /// 같은 맵의 다른 채널로 옮긴다. 포털과 똑같은 전이 절차를 타되 도착지 맵이 지금 맵이다.
    ///
    /// 이 요청이 Field 로 오는 이유는 <b>지금 서 있는 자리</b> 때문이다. 채널을 바꿔도 사람은 그 자리에
    /// 그대로 있어야 하는데, 그 좌표를 아는 것은 월드를 들고 있는 이 프로세스뿐이다. Gateway 가 시작하면
    /// 스폰 지점으로 되돌리는 수밖에 없다.
    ///
    /// 어느 채널이 떠 있는지는 여기서 보지 않는다 — 등록소를 읽는 것은 Gateway 다. 여기서는 "옮길 수 있는
    /// 상태인가"만 보고, 없는 채널은 Gateway 가 거절한다.
    /// </summary>
    private void ChangeChannel(PlayerState player, int targetChannelId)
    {
        var result = ChannelChangeResult.None;
        if (MapCatalog.IsInstanced(player.MapId))
        {
            result = ChannelChangeResult.NotAllowedHere;
        }
        else if (targetChannelId <= 0 || targetChannelId == _options.ChannelId)
        {
            result = ChannelChangeResult.InvalidRequest;
        }
        else if (player.Dead || player.Transferring)
        {
            result = ChannelChangeResult.Busy;
        }
        else if (_transferRequests.Count >= MaxPendingTransferRequests)
        {
            ReportRejected("transfer request");
            result = ChannelChangeResult.Failed;
        }
        else if (!player.BeginTransfer())
        {
            result = ChannelChangeResult.Busy;
        }

        if (result != ChannelChangeResult.None)
        {
            QueuePublic(player, new ChannelChangeResponse { Result = (short)result, ChannelId = _options.ChannelId },
                PacketId.ChannelChangeResponse);
            return;
        }

        QueueTransfer(new FieldTransferRequest
        {
            TransferId = Guid.NewGuid().ToString("N"),
            SessionId = player.Admission.SessionId,
            AdmissionId = player.Admission.AdmissionId,
            RouteEpoch = player.RouteEpoch,
            SourceMapId = player.MapId,
            TargetMapId = player.MapId,
            TargetX = player.X,
            TargetY = player.Y,
            TargetChannelId = targetChannelId,
        });
    }

    /// <summary>포털 위에 선 캐릭터의 전이를 시작한다. 틱마다 부른다.</summary>
    private void StartPortalTransfers(long tickStart)
    {
        foreach (var player in _world.Players)
        {
            if (player.Transferring || player.Dead || tickStart < player.PortalRetryNotBefore
                || !MapCatalog.TryGetPortal(player.MapId, player.X, player.Y, out var portal))
            {
                continue;
            }

            // 상한을 넘겼으면 전이를 시작하지 않는다. 시작해 두고 요청을 버리면 플레이어가 전이 상태에 갇힌다.
            if (_transferRequests.Count >= MaxPendingTransferRequests)
            {
                ReportRejected("transfer request");
                continue;
            }

            if (!player.BeginTransfer())
            {
                continue;
            }

            QueueTransfer(new FieldTransferRequest
            {
                TransferId = Guid.NewGuid().ToString("N"),
                SessionId = player.Admission.SessionId,
                AdmissionId = player.Admission.AdmissionId,
                RouteEpoch = player.RouteEpoch,
                SourceMapId = player.MapId,
                TargetMapId = portal.TargetMapId,
                TargetX = portal.TargetX,
                TargetY = portal.TargetY,
            });
        }
    }

    public Task<bool> PrepareTransferAsync(FieldTransferPrepareRequest request, CancellationToken token)
        => OnLoopAsync(() =>
        {
            // 종료 중이면 전이도 받지 않는다. 받아 두고 곧 저장·반납해 버리면 이동한 쪽이 튕긴다.
            if (_drain.IsDraining || !CatalogsReady)
            {
                return false;
            }

            // 채널까지 본다. 인스턴스 맵은 Gateway 가 자리를 골라 주는데, 그 자리가 이 Field 가 아니면
            // 예약만 쌓이고 입장은 거절된다 — 예약 단계에서 막는 편이 원인을 훨씬 빨리 드러낸다.
            if (request.WorldId != _options.WorldId || !_options.ServedMapIds.Contains(request.TargetMapId)
                || (request.TargetChannelId != 0 && request.TargetChannelId != _options.ChannelId)
                || !Guid.TryParseExact(request.TransferId, "N", out _))
            {
                return false;
            }

            if (_world.Players.Count >= _options.MaxCharacters)
            {
                return false;
            }

            _transferReservations[request.TransferId] = _time.GetUtcNow().AddSeconds(10);
            return true;
        }, token);

    // 쓰이지 않은 예약은 아무도 회수하지 않으므로 정리 주기에 함께 지운다.
    private void RemoveExpiredReservations()
    {
        var now = _time.GetUtcNow();
        var expired = _transferReservations.Where(reservation => reservation.Value < now).Select(reservation => reservation.Key).ToArray();
        foreach (var transferId in expired)
        {
            _transferReservations.Remove(transferId);
        }
    }

    public Task<FieldJoinResponse> ActivateTransferAsync(FieldTransferCommitRequest transfer, FieldJoinRequest join,
        CancellationToken token)
        => OnLoopAsync<FieldJoinResponse>(done =>
        {
            var prepared = _transferReservations.Remove(transfer.TransferId, out var expiry) && expiry >= _time.GetUtcNow();
            if (prepared)
            {
                Join(join, done);
            }
            else
            {
                done(new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest });
            }
        }, token);

    public Task<bool> CommitTransferAsync(FieldTransferCommitRequest transfer, CancellationToken token)
        => OnLoopAsync<bool>(done =>
        {
            if (!_world.TryGet(transfer.AdmissionId, out var player) || player.Admission.GatewayInstanceId != transfer.GatewayInstanceId
                || player.Admission.SessionId != transfer.SessionId || player.RouteEpoch != transfer.RouteEpoch || !player.Transferring)
            {
                done(false);
                return;
            }

            // 목적지가 막혀 있으면 전이를 접고 원래 자리로 돌려 놓는다. 그대로 두면 "전이 중"에 갇혀 이동도 전투도 못 한다.
            if (!MapCatalog.IsWalkable(transfer.TargetMapId, transfer.TargetX, transfer.TargetY))
            {
                player.CancelTransfer();
                done(false);
                return;
            }

            SaveForTransfer(player, transfer, done);
        }, token);

    /// <summary>
    /// 도착 자리를 저장하고 lease를 반납한다. 두 경우에는 다음 틱마다 다시 본다.
    ///   * 진행 중인 주기 저장이 있다 — 겹쳐 보내면 두 저장이 같은 version으로 경쟁해 하나가 VersionConflict가 된다.
    ///   * 끝나지 않은 경제 요청이 있다 — 메모리에 먼저 반영한 보상·매매가 DB에 들어간 뒤에 넘겨야 도착 Field가 그것까지 읽는다.
    /// </summary>
    private void SaveForTransfer(PlayerState player, FieldTransferCommitRequest transfer, Action<bool> done)
        => SaveForTransfer(player, transfer, done, _time.GetTimestamp());

    private void SaveForTransfer(PlayerState player, FieldTransferCommitRequest transfer, Action<bool> done, long startedAt)
    {
        if (player.Saving || WaitingForEconomy(player, startedAt))
        {
            OnNextTick(() => SaveForTransfer(player, transfer, done, startedAt));
            return;
        }

        var save = player.CreateSave(transfer.TargetMapId, transfer.TargetX, transfer.TargetY);
        SendSave(player, save, DbLane.Admission, saved =>
        {
            if (saved.Result != 0 || saved.Data is null)
            {
                player.CancelTransfer();
                done(false);
                return;
            }

            _dbWorker.Release(save, _ =>
            {
                _registry.Leave(transfer.GatewayInstanceId, transfer.AdmissionId);
                done(true);
            });
        });
    }

    public Task<bool> CancelTransferAsync(FieldTransferCommitRequest transfer, CancellationToken token)
        => OnLoopAsync(() =>
        {
            if (!_world.TryGet(transfer.AdmissionId, out var player)
                || player.Admission.GatewayInstanceId != transfer.GatewayInstanceId
                || player.Admission.SessionId != transfer.SessionId
                || player.RouteEpoch != transfer.RouteEpoch)
            {
                return false;
            }

            CancelPlayerTransfer(player);
            return true;
        }, token);

    // 도착 Field 가 없어 취소된 포털 전이가 매 틱 다시 시작되며 Gateway 를 두드리지 않게, 잠시 쉬고 다시 시도한다.
    // 로직 스레드에서만 부른다.
    private void CancelPlayerTransfer(PlayerState player)
    {
        player.CancelTransfer();
        player.PortalRetryNotBefore = _time.GetTimestamp() + PortalRetryDelayTicks;
    }

    private long PortalRetryDelayTicks => (long)(_time.TimestampFrequency * 3);
}

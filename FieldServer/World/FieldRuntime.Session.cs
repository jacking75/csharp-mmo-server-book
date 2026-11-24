using FieldServer.Infrastructure;
using SharedProtocol;

namespace FieldServer.World;

// ---- 재개·주인 교체·퇴장·종료 -------------------------------------------------------------
public sealed partial class FieldRuntime
{
    /// <summary>
    /// 이 입장의 주인 Gateway 가 바뀌었다. 내려가는 Gateway 가 남긴 기록을 집은 쪽이 부른다.
    ///
    /// 하는 일은 재개와 같다 — 세션 ID 를 갈아 끼우고 시야 기억을 지운다. 다른 것은 주인 이름도
    /// 함께 바뀐다는 것이고, 그래서 이 뒤로는 새 Gateway 의 갱신만 통한다.
    /// </summary>
    public Task<FieldJoinResponse?> HandoverAsync(FieldHandoverRequest request, CancellationToken token)
        => OnLoopAsync<FieldJoinResponse?>(() =>
        {
            if (!_registry.Handover(
                request.PreviousGatewayInstanceId, request.GatewayInstanceId, request.AdmissionId, request.SessionId, out var player))
            {
                return null;
            }

            ResendStateToNewConnection(player);
            _logger.LogInformation("Admission handed over. Character={CharacterId} From={PreviousGateway} To={GatewayInstanceId}",
                player.Admission.CharacterId, request.PreviousGatewayInstanceId, request.GatewayInstanceId);
            return RebindResponse(request.GatewayInstanceId, request.AdmissionId, player);
        }, token);

    /// <summary>
    /// 끊겼던 클라이언트가 새 연결로 돌아왔다. 캐릭터는 월드에 그대로 있었으므로 세션 ID만 갈아 끼운다.
    /// 클라이언트 쪽 화면은 비어 있으니 시야 기억을 지워 다음 주기가 전부 Enter로 다시 채우게 한다.
    /// </summary>
    public Task<FieldJoinResponse?> ResumeAsync(FieldResumeRequest request, CancellationToken token)
        => OnLoopAsync<FieldJoinResponse?>(() =>
        {
            if (!_registry.Rebind(request.GatewayInstanceId, request.AdmissionId, request.SessionId, out var player))
            {
                return null;
            }

            ResendStateToNewConnection(player);
            _logger.LogInformation("Session resumed. Character={CharacterId} Admission={AdmissionId}",
                player.Admission.CharacterId, request.AdmissionId);
            return RebindResponse(request.GatewayInstanceId, request.AdmissionId, player);
        }, token);

    /// <summary>새 연결의 클라이언트는 아무것도 모른다. 시야 기억을 지우고 상태창·스킬·인벤토리를 다시 보낸다.</summary>
    private void ResendStateToNewConnection(PlayerState player)
    {
        player.Vision.Reset();
        QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
        QueueSkillList(player);
        QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
    }

    private static FieldJoinResponse RebindResponse(string gatewayInstanceId, string admissionId, PlayerState player) => new()
    {
        Result = (int)FieldAdmissionResult.None,
        GatewayInstanceId = gatewayInstanceId,
        AdmissionId = admissionId,
        CharacterId = player.Admission.CharacterId,
        WorldId = player.Admission.WorldId,
        ChannelId = player.Admission.ChannelId,
        MapId = player.MapId,
        SpawnX = player.X,
        SpawnY = player.Y,
    };

    public Task<bool> LeaveAsync(string gatewayInstanceId, string admissionId, CancellationToken token)
        => OnLoopAsync<bool>(done =>
        {
            var player = Withdraw(gatewayInstanceId, admissionId);
            if (player is null)
            {
                done(true);
            }
            else
            {
                SaveAndRelease(player, done);
            }
        }, token);

    /// <summary>등록소와 월드에서 뺀다. 거래 중이었으면 그 자리에서 깬다 — 남은 쪽이 영영 기다리지 않게.</summary>
    private PlayerState? Withdraw(string gatewayInstanceId, string admissionId)
    {
        var player = _registry.Leave(gatewayInstanceId, admissionId);
        if (player is null)
        {
            return null;
        }

        _pendingBySession.Remove(admissionId);
        CancelTrade(player.Admission.CharacterId);
        return player;
    }

    /// <summary>
    /// 종료 절차. 접속 중인 캐릭터를 모두 저장하고 writer lease를 반납한다.
    ///
    /// 이 단계가 없으면 정상 종료해도 마지막 저장 이후의 진행 — 최대 <c>SaveIntervalSeconds</c>(5초)만큼의
    /// 위치·HP·경험치 — 이 그냥 사라진다. 로직 스레드와 DB 스레드는 아직 돌고 있으므로 퇴장과 같은 절차를 그대로 쓴다.
    /// 실패한 캐릭터는 로그에 남긴다 — 조용히 잃는 것이 가장 나쁘다.
    /// </summary>
    public async Task DrainAsync(CancellationToken token)
    {
        var (count, failed) = await OnLoopAsync<(int Count, List<PlayerState> Failed)>(done =>
        {
            var leaving = _world.Players.ToArray()
                .Select(player => Withdraw(player.Admission.GatewayInstanceId, player.Admission.AdmissionId))
                .OfType<PlayerState>().ToList();
            SaveAndReleaseAll(leaving, failedPlayers => done((leaving.Count, failedPlayers)));
        }, token);

        foreach (var player in failed)
        {
            _logger.LogError("Drain failed to save a character. Character={CharacterId} Admission={AdmissionId}",
                player.Admission.CharacterId, player.Admission.AdmissionId);
        }

        // 로그 문구가 아니라 종료 코드로 배포 도구에 알린다(ServiceDrainService 가 코드를 남긴다).
        if (failed.Count > 0)
        {
            _drain.MarkFailed();
        }

        _logger.LogInformation("Field drained. Characters={Count} Failed={Failed}", count, failed.Count);
    }

    /// <summary>주인 Gateway가 갱신하지 않아 만료된 입장을 거둔다. <c>CleanupIntervalSeconds</c>마다 틱이 부른다.</summary>
    private void CleanExpired()
    {
        RemoveExpiredReservations();

        var expired = _registry.TakeExpired().ToList();
        foreach (var player in expired)
        {
            _pendingBySession.Remove(player.Admission.AdmissionId);
            CancelTrade(player.Admission.CharacterId);
        }

        // Gateway 하나가 죽으면 그쪽 접속자가 한꺼번에 만료된다. 종료 절차와 같은 이유로 함께 내보낸다.
        if (expired.Count > 0)
        {
            SaveAndReleaseAll(expired, _ => { });
        }
    }

    /// <summary>
    /// 여럿을 함께 저장·반납한다. 한 명씩 하면 1인당 DB 왕복 두 번이 그대로 더해져, 인원이 늘면 종료 시한을 넘긴다.
    /// 동시에 진행하는 수는 <see cref="DrainParallelism"/>으로 묶는다 — 종료 절차가 입장 레인 칸을 다 차지하지 않게.
    /// 모두 끝나면 실패한 캐릭터 목록을 넘긴다. 로직 스레드에서만 부르므로 셈에 잠금이 없다.
    /// </summary>
    private void SaveAndReleaseAll(List<PlayerState> players, Action<List<PlayerState>> done)
    {
        var failed = new List<PlayerState>();
        if (players.Count == 0)
        {
            done(failed);
            return;
        }

        var started = 0;
        var finished = 0;
        for (var slot = 0; slot < Math.Min(DrainParallelism, players.Count); slot++)
        {
            StartNext();
        }

        void StartNext()
        {
            var player = players[started++];
            SaveAndRelease(player, released =>
            {
                if (!released)
                {
                    failed.Add(player);
                }

                if (++finished == players.Count)
                {
                    done(failed);
                }
                else if (started < players.Count)
                {
                    StartNext();
                }
            });
        }
    }

    /// <summary>
    /// 월드에서 이미 뺀 캐릭터의 마지막 저장과 lease 반납. 마지막 저장이 실패해도 lease는 반드시 반납한다.
    ///
    /// 바로 보내지 못하는 두 경우에는 다음 틱에 다시 본다.
    ///   * 진행 중인 주기 저장이 있다 — 겹쳐 보내면 같은 version으로 경쟁한다. 끝난 뒤에 만들어야 version과 상태 묶음이 최신이다.
    ///   * 재시도 중인 처치 보상이 있다 — 반납한 뒤에는 보상이 소유권 불일치로 거절된다. 다만 퇴장을 오래 붙잡지 않도록
    ///     <see cref="RewardRetryLeaveWait"/>까지만 기다린다.
    /// </summary>
    private void SaveAndRelease(PlayerState player, Action<bool> done) => SaveAndRelease(player, done, _time.GetTimestamp());

    private void SaveAndRelease(PlayerState player, Action<bool> done, long startedAt)
    {
        var waitingForReward = _rewardRetries.ContainsValue(player.Admission.CharacterId)
            && _time.GetElapsedTime(startedAt) < RewardRetryLeaveWait;
        if (player.Saving || waitingForReward)
        {
            OnNextTick(() => SaveAndRelease(player, done, startedAt));
            return;
        }

        var save = player.CreateSave();
        Persist(player, save, DbLane.Admission, saved =>
        {
            if (!saved)
            {
                _metrics.LeaveSaveFailed();
                _logger.LogError("Final save failed before release. Character={CharacterId} progress since the last periodic save is lost.",
                    player.Admission.CharacterId);
            }

            _dbWorker.Release(save, released => done(released.Result == 0));
        });
    }
}

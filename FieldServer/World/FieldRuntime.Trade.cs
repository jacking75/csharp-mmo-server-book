using SharedProtocol;

namespace FieldServer.World;

// ---- 거래 ------------------------------------------------------------------------
public sealed partial class FieldRuntime
{
    /// <summary>
    /// 거래. 세션은 이 프로세스 메모리에 있고, 성사만 DBWorker의 한 트랜잭션이 한다.
    /// 로직 스레드에서 상태를 바꾸므로 잠금이 없다.
    /// </summary>
    private void Trade(string admissionId, PlayerState player, TradeCommandRequest request)
    {
        if (!Enum.IsDefined((TradeCommand)request.Command))
        {
            return;
        }

        var session = ApplyTradeCommand(admissionId, player, request);
        if (session is not null)
        {
            QueueSettlement(session);
        }
    }

    /// <summary>
    /// 정산을 두 사람의 경제 요청 줄에 세운다. 거래는 확정 버튼을 누르고 결과를 기다리는 흐름이라, 우편처럼 DB가 먼저 바꾼다.
    /// 둘 다 줄의 맨 앞에 왔을 때 — 두 사람 모두 떠 있는 요청이 없을 때 — 보낸다. 그래야 정산 뒤 다시 읽은 가방이 각자의 확인된 상태와
    /// 같은 시점의 것이고, 그동안 생긴 처치 보상 같은 변경은 정산이 끝난 뒤에 뒤따라 나간다.
    /// </summary>
    private void QueueSettlement(TradeSession session)
    {
        if (!_world.TryGetByCharacter(session.LeftCharacterId, out var left) || !_world.TryGetByCharacter(session.RightCharacterId, out var right))
        {
            _trades.Remove(session.LeftCharacterId);
            _trades.Remove(session.RightCharacterId);
            NotifyTrade(session, EconomyResult.NotFound, closed: true);
            return;
        }

        var request = BuildSettleRequest(session);
        var waiting = 2;
        var settled = false;
        var finishes = new List<Action<JobOutcome, int>>();
        CharacterServiceResponse<EquipmentStateData>? leftLoaded = null;
        CharacterServiceResponse<EquipmentStateData>? rightLoaded = null;

        void Ready(Action<JobOutcome, int> finish)
        {
            finishes.Add(finish);
            if (--waiting > 0)
            {
                return;
            }

            // 둘 다 차례가 오기 전에 한 사람이 나가 거래가 취소됐으면 정산하지 않는다.
            if (!_trades.TryGetValue(session.LeftCharacterId, out var current) || current != session)
            {
                finishes.ForEach(done => done(JobOutcome.Succeeded, 0));
                return;
            }

            SettleTrade(session, request, attempt: 1, (result, leftEquipment, rightEquipment) =>
            {
                settled = true;
                leftLoaded = leftEquipment;
                rightLoaded = rightEquipment;
                _trades.Remove(session.LeftCharacterId);
                _trades.Remove(session.RightCharacterId);
                NotifyTrade(session, (EconomyResult)result, closed: true);
                _logger.LogInformation("Trade finished. Left={Left} Right={Right} Result={Result}",
                    session.LeftCharacterId, session.RightCharacterId, result);
                foreach (var done in finishes)
                {
                    done(JobOutcome.Succeeded, 0);
                }
            });
        }

        EnqueueEconomy(new EconomyJob
        {
            Id = $"trade:{session.TradeId}:left",
            Player = left,
            ResyncOnFailure = false,
            Send = Ready,
            Succeeded = () =>
            {
                if (settled)
                {
                    RefreshTraded(left, leftLoaded);
                }
            },
        });
        EnqueueEconomy(new EconomyJob
        {
            Id = $"trade:{session.TradeId}:right",
            Player = right,
            ResyncOnFailure = false,
            Send = Ready,
            Succeeded = () =>
            {
                if (settled)
                {
                    RefreshTraded(right, rightLoaded);
                }
            },
        });
    }

    /// <summary>정산 요청을 만든다. 두 사람의 writer lease(주인·epoch)가 실려야 DBWorker가 낡은 Field의 정산을 거절한다. 로직 스레드에서만 부른다.</summary>
    private TradeSettleRequestData BuildSettleRequest(TradeSession session)
    {
        _world.TryGetByCharacter(session.LeftCharacterId, out var left);
        _world.TryGetByCharacter(session.RightCharacterId, out var right);
        return session.ToSettleRequest(_options.WorldId, left, right);
    }

    /// <summary>
    /// 정산을 DB 스레드에 맡긴다. 결과를 모를 때(<see cref="EconomyResult.Unavailable"/>: 응답 유실·시간 초과·DB 경합)는 <b>같은 CommandId로</b> 다시 보낸다 —
    /// CommandId가 거래 세션마다 정해지므로 첫 시도가 사실은 반영됐어도 영수증이 같은 결과를 돌려줘 두 번 정산되지 않는다.
    /// 세션은 <see cref="TradeSession.Settling"/> 이라 그동안 들어오는 확정은 거절된다.
    /// </summary>
    private void SettleTrade(TradeSession session, TradeSettleRequestData request, int attempt,
        Action<int, CharacterServiceResponse<EquipmentStateData>, CharacterServiceResponse<EquipmentStateData>> done)
        => _dbWorker.TradeSettle(request, result =>
        {
            if (result.Result == (int)EconomyResult.Unavailable && attempt < TradeSettleAttempts)
            {
                Schedule(TimeSpan.FromMilliseconds(200 * attempt), () => SettleTrade(session, request, attempt + 1, done));
                return;
            }

            // 결과가 성공이든 실패든 불확실하든, 골드와 가방은 DB에서 다시 읽어 맞춘다. 오간 만큼 더하고 빼는 계산은
            // 정산이 실패했거나 응답이 유실됐을 때 DB와 어긋난다.
            _dbWorker.LoadEquipment(_options.WorldId, session.LeftCharacterId, left =>
                _dbWorker.LoadEquipment(_options.WorldId, session.RightCharacterId, right => done(result.Result, left, right)));
        });

    // 로직 스레드에서만 호출한다. 성사시켜야 하면 그 세션을 돌려준다.
    private TradeSession? ApplyTradeCommand(string admissionId, PlayerState player, TradeCommandRequest request)
    {
        if (!_world.TryGet(admissionId, out var current) || current != player)
        {
            return null;
        }

        var command = (TradeCommand)request.Command;
        if (command == TradeCommand.Request)
        {
            StartTrade(player, request);
            return null;
        }

        return ApplyToOpenTrade(player, command, request);
    }

    /// <summary>가까이 있는 같은 맵의 상대에게 거래를 신청한다. 둘 다 다른 거래 중이 아니어야 한다.</summary>
    private void StartTrade(PlayerState player, TradeCommandRequest request)
    {
        var characterId = player.Admission.CharacterId;
        if (_trades.ContainsKey(characterId))
        {
            QueueTradeError(player, EconomyResult.PartnerBusy);
            return;
        }

        var partner = _world.Players.FirstOrDefault(other => other.Admission.NickName == request.Target);
        if (partner is null || partner == player || partner.MapId != player.MapId)
        {
            QueueTradeError(player, EconomyResult.NotFound);
            return;
        }

        if (_trades.ContainsKey(partner.Admission.CharacterId))
        {
            QueueTradeError(player, EconomyResult.PartnerBusy);
            return;
        }

        var dx = partner.X - player.X;
        var dy = partner.Y - player.Y;
        if (dx * dx + dy * dy > TradeRadius * TradeRadius)
        {
            QueueTradeError(player, EconomyResult.NotFound);
            return;
        }

        var session = new TradeSession
        {
            TradeId = Guid.NewGuid().ToString("N"),
            LeftCharacterId = characterId,
            RightCharacterId = partner.Admission.CharacterId,
        };
        _trades[characterId] = session;
        _trades[partner.Admission.CharacterId] = session;
        NotifyTrade(session, EconomyResult.None, closed: false);
    }

    /// <summary>진행 중인 거래에 수락·제안·확정·취소를 적용한다. 양쪽이 모두 확정했으면 정산할 세션을 돌려준다.</summary>
    private TradeSession? ApplyToOpenTrade(PlayerState player, TradeCommand command, TradeCommandRequest request)
    {
        var characterId = player.Admission.CharacterId;
        if (!_trades.TryGetValue(characterId, out var trade))
        {
            QueueTradeError(player, EconomyResult.NotFound);
            return null;
        }

        if (trade.Settling)
        {
            QueueTradeError(player, EconomyResult.PartnerBusy);
            return null;
        }

        switch (command)
        {
            case TradeCommand.Accept:
                // 신청한 쪽이 스스로 수락할 수는 없다.
                if (characterId == trade.LeftCharacterId)
                {
                    QueueTradeError(player, EconomyResult.InvalidRequest);
                    return null;
                }

                trade.Accepted = true;
                break;

            case TradeCommand.Offer:
                if (!trade.Accepted)
                {
                    QueueTradeError(player, EconomyResult.NotConfirmed);
                    return null;
                }

                if (request.Gold < 0)
                {
                    QueueTradeError(player, EconomyResult.InvalidRequest);
                    return null;
                }

                trade.Offer(characterId, request.CharacterItemId, request.Gold);
                break;

            case TradeCommand.Confirm:
                if (!trade.Accepted)
                {
                    QueueTradeError(player, EconomyResult.NotConfirmed);
                    return null;
                }

                trade.Confirm(characterId);
                break;

            case TradeCommand.Cancel:
                _trades.Remove(trade.LeftCharacterId);
                _trades.Remove(trade.RightCharacterId);
                NotifyTrade(trade, EconomyResult.None, closed: true);
                return null;
        }

        NotifyTrade(trade, EconomyResult.None, closed: false);
        if (!trade.BothConfirmed)
        {
            return null;
        }

        trade.Settling = true;
        return trade;
    }

    private void NotifyTrade(TradeSession trade, EconomyResult result, bool closed)
    {
        foreach (var characterId in new[] { trade.LeftCharacterId, trade.RightCharacterId })
        {
            if (!_world.TryGetByCharacter(characterId, out var member))
            {
                continue;
            }

            var partnerName = _world.TryGetByCharacter(trade.PartnerOf(characterId), out var partner)
                ? partner.Admission.NickName
                : string.Empty;
            QueuePublic(member, trade.ViewFor(characterId, partnerName, result, closed), PacketId.TradeStateNotice);
        }
    }

    /// <summary>이 캐릭터가 끼어 있던 거래를 깬다. 로직 스레드에서만 부른다.</summary>
    private void CancelTrade(long characterId)
    {
        if (!_trades.TryGetValue(characterId, out var trade))
        {
            return;
        }

        _trades.Remove(trade.LeftCharacterId);
        _trades.Remove(trade.RightCharacterId);
        NotifyTrade(trade, EconomyResult.Unavailable, closed: true);
    }

    private void QueueTradeError(PlayerState player, EconomyResult result)
        => QueuePublic(player, new TradeStateNotice { Result = (short)result, Closed = true }, PacketId.TradeStateNotice);

    // 거래가 끝난 사람의 확인된 상태를 DB에서 읽은 값으로 다시 맞춘다. 읽지 못했으면 줄의 다음 차례에 다시 읽는다.
    private void RefreshTraded(PlayerState member, CharacterServiceResponse<EquipmentStateData>? equipment)
    {
        ResetInventoryOrResync(member, equipment);
        ShowEconomy(member);
    }
}

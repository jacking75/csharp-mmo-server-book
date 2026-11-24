using System.Diagnostics;
using System.Net.Sockets;
using MemoryPack;
using SharedProtocol;

// 수신 루프. 시야·스킬·사망 패킷을 반영하고 측정값을 모은다.
sealed partial class LoadBot
{
    private async Task ReceiveAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                var packet = await ReadPacketAsync(_stream!, token);
                var now = Stopwatch.GetTimestamp();
                var measuring = now >= measureFrom && now < deadline;
                if (measuring)
                {
                    ReceivedBytes += packet.Length;
                }

                // 시야 패킷 세 종류의 바이트를 함께 센다. 예전 스냅샷 한 통에 해당하는 양이다.
                var id = (PacketId)PacketHeader.ReadId(packet);
                if (measuring && id is PacketId.EntityEnter or PacketId.EntityDelta or PacketId.EntityLeave)
                {
                    SnapshotBytes += packet.Length;
                }

                switch (id)
                {
                    case PacketId.EntityEnter:
                        HandleEnter(packet);
                        break;
                    case PacketId.EntityDelta:
                        HandleDelta(packet, now, measuring);
                        break;
                    case PacketId.EntityLeave:
                        HandleLeave(packet);
                        break;
                    case PacketId.SkillListResponse:
                        HandleSkillList(packet);
                        break;
                    case PacketId.SkillUsed:
                        HandleSkillUsed(packet, now, measuring);
                        break;
                    case PacketId.PlayerDied:
                        HandlePlayerDied(packet, now);
                        break;
                    case PacketId.PlayerRevived:
                        HandlePlayerRevived(packet);
                        break;
                    case PacketId.LeaveFieldResponse:
                        return;
                    case PacketId.ForceClose:
                        Drop("Gateway closed the session.");
                        return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (!_leaving)
            {
                Drop("The bot did not leave normally.");
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException)
        {
            if (!_leaving)
            {
                Drop(exception.Message);
            }
        }
    }

    /// <summary>연결이 끊겼다. 끊긴 시각을 남겨야 초당 수신 바이트를 접속해 있던 시간으로만 나눈다.</summary>
    private void Drop(string reason)
    {
        Disconnects++;
        Failure ??= reason;
        _droppedAt = Stopwatch.GetTimestamp();
    }

    private void HandleEnter(byte[] packet)
    {
        var enter = MemoryPackSerializer.Deserialize<EntityEnter>(packet);
        if (enter is null)
        {
            return;
        }

        MapId = enter.MapId;

        foreach (var player in enter.Players)
        {
            if (player.CharacterId != _characterId)
            {
                _visiblePlayers.Add(player.CharacterId);
            }
        }

        foreach (var npc in enter.Npcs)
        {
            _visibleNpcs[npc.NpcId] = (WorldCoordinate.Decode(npc.X), WorldCoordinate.Decode(npc.Y));
        }
    }

    private void HandleLeave(byte[] packet)
    {
        var leave = MemoryPackSerializer.Deserialize<EntityLeave>(packet);
        if (leave is null)
        {
            return;
        }

        foreach (var characterId in leave.Players)
        {
            _visiblePlayers.Remove(characterId);
        }

        foreach (var npcId in leave.Npcs)
        {
            _visibleNpcs.Remove(npcId);
        }
    }

    /// <summary>
    /// delta는 바뀐 것이 없어도 매 주기 온다. 그래서 왕복 지연과 수신 주기를 여기서 잰다 —
    /// 예전 WorldSnapshot이 하던 역할과 같은 자리다.
    /// </summary>
    private void HandleDelta(byte[] packet, long now, bool measuring)
    {
        var delta = MemoryPackSerializer.Deserialize<EntityDelta>(packet);
        if (delta is null)
        {
            return;
        }

        MapId = delta.MapId;
        foreach (var npc in delta.Npcs)
        {
            if (_visibleNpcs.ContainsKey(npc.NpcId))
            {
                _visibleNpcs[npc.NpcId] = (WorldCoordinate.Decode(npc.X), WorldCoordinate.Decode(npc.Y));
            }
        }

        _vision = new Vision(delta.SelfX, delta.SelfY, _visibleNpcs.ToArray());
        AckMoves(delta.LastProcessedInputSequence, now);

        if (!measuring)
        {
            _lastSnapshotAt = now;
            return;
        }

        SnapshotCount++;
        if (_lastSnapshotAt > 0)
        {
            SnapshotIntervalMs.Add(ElapsedMs(_lastSnapshotAt, now));
        }

        _lastSnapshotAt = now;
        VisiblePlayerSamples.Add(_visiblePlayers.Count);
        VisibleNpcSamples.Add(_visibleNpcs.Count);
    }

    private void HandleSkillList(byte[] packet)
    {
        // 쿨다운이 짧은 스킬부터 시도한다.
        var list = MemoryPackSerializer.Deserialize<SkillListResponse>(packet);
        if (list is not null)
        {
            _skills = [.. list.Skills.OrderBy(skill => skill.CooldownMs)];
        }
    }

    private void HandleSkillUsed(byte[] packet, long now, bool measuring)
    {
        var used = MemoryPackSerializer.Deserialize<SkillUsed>(packet);
        if (used is null || used.CharacterId != _characterId)
        {
            return;
        }

        var failed = used.Result != (short)SkillUseResult.None;
        if (!failed && measuring)
        {
            SkillsUsed++;
        }

        StartCooldown(used.SkillId, now, failed ? SkillRetryMs : used.CooldownMs);
    }

    private void HandlePlayerDied(byte[] packet, long now)
    {
        var died = MemoryPackSerializer.Deserialize<PlayerDied>(packet);
        if (died is not null && died.CharacterId == _characterId)
        {
            _dead = true;
            _reviveAt = now + Ticks(died.ReviveWaitMs);
            Deaths++;
        }
    }

    private void HandlePlayerRevived(byte[] packet)
    {
        var revived = MemoryPackSerializer.Deserialize<PlayerRevived>(packet);
        if (revived is not null && revived.CharacterId == _characterId && revived.Result == (short)ReviveResult.None)
        {
            _dead = false;
        }
    }

    /// <summary>서버가 처리했다고 알린 입력 번호까지를 왕복 지연 표본으로 옮긴다.</summary>
    private void AckMoves(uint acknowledged, long now)
    {
        while (_pendingMoves.TryPeek(out var pending) && pending.Sequence <= acknowledged)
        {
            if (!_pendingMoves.TryDequeue(out pending))
            {
                break;
            }

            if (pending.SentAt >= measureFrom)
            {
                MoveRttMs.Add(ElapsedMs(pending.SentAt, now));
            }
        }
    }
}

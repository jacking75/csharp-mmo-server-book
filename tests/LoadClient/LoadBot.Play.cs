using System.Diagnostics;
using SharedProtocol;

// 입장한 뒤의 행동. 맴돌 자리 주변을 걷고, 쿨다운이 끝난 스킬을 쓴다.
sealed partial class LoadBot
{
    /// <summary>이동 입력과 스킬 사용을 종료 시각까지 반복한다.</summary>
    private async Task PlayAsync(CancellationToken token)
    {
        var random = new Random(index * 7919 + 17);
        var turnTicks = Ticks(TurnIntervalMs);
        var direction = (X: (sbyte)0, Y: (sbyte)0);
        var nextTurn = 0L;

        while (Stopwatch.GetTimestamp() < deadline)
        {
            var now = Stopwatch.GetTimestamp();
            if (now >= nextTurn)
            {
                direction = ChooseDirection(random);
                nextTurn = now + turnTicks;
            }

            // 보내기 전에 큐에 넣는다. 스냅샷이 먼저 도착해 왕복 지연이 부풀려지는 일을 막는다.
            var input = new MoveInput { Sequence = ++_sequence, DirectionX = direction.X, DirectionY = direction.Y };
            _pendingMoves.Enqueue((input.Sequence, Stopwatch.GetTimestamp()));
            await SendAsync(input, PacketId.MoveInput, token);

            // 측정 구간에서 보낸 것만 센다. 왕복 지연 표본 수와 나란히 놓으면 응답받지 못한 입력이 드러난다.
            if (now >= measureFrom)
            {
                MovesSent++;
            }

            if (_dead && now >= _reviveAt)
            {
                await SendAsync(new ReviveRequest(), PacketId.ReviveRequest, token);
            }
            else if (!_dead)
            {
                await TryUseSkillAsync(now, token);
            }

            await Task.Delay(random.Next(MoveIntervalMinMs, MoveIntervalMaxMs + 1), token);
        }
    }

    /// <summary>
    /// 맴돌 자리를 정한다. spread가 0이면 전부 스폰에 몰려 기준선(AOI 이전) 조건을 그대로 재현하고,
    /// 값을 주면 봇들이 그만큼 흩어진다 — AOI는 위치에 따라 보내는 양이 달라지므로 이 값이 곧 측정 조건이다.
    /// </summary>
    private void ChooseHome()
    {
        if (spread <= 0f)
        {
            _homeX = _spawnX;
            _homeY = _spawnY;
            return;
        }

        var random = new Random(index * 31 + 7);
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var x = Math.Clamp(_spawnX + (float)(random.NextDouble() * 2 - 1) * spread, MapMinX, MapMaxX);
            var y = Math.Clamp(_spawnY + (float)(random.NextDouble() * 2 - 1) * spread, MapMinY, MapMaxY);
            if (DistanceToNearestPortal(x, y) < PortalKeepOut)
            {
                continue;
            }

            _homeX = x;
            _homeY = y;
            return;
        }

        _homeX = _spawnX;
        _homeY = _spawnY;
    }

    /// <summary>맴돌 자리에서 멀어지면 그쪽으로 돌아온다. 포털을 밟으면 맵이 바뀌어 측정 조건이 흐트러지므로 포털에도 다가가지 않는다.</summary>
    private (sbyte X, sbyte Y) ChooseDirection(Random random)
    {
        var vision = _vision;
        var dx = vision.X - _homeX;
        var dy = vision.Y - _homeY;
        if (dx * dx + dy * dy > wanderRadius * wanderRadius)
        {
            return ((sbyte)Math.Sign(-dx), (sbyte)Math.Sign(-dy));
        }

        var direction = ((sbyte)random.Next(-1, 2), (sbyte)random.Next(-1, 2));

        // 가려는 쪽이 포털 근처이고 지금보다 포털에 가까워지면 반대로 간다. 이미 포털 근처에서 멀어지는 방향은 막지 않는다.
        var ahead = DistanceToNearestPortal(vision.X + direction.Item1 * PortalLookAhead, vision.Y + direction.Item2 * PortalLookAhead);
        if (ahead < PortalKeepOut && ahead < DistanceToNearestPortal(vision.X, vision.Y))
        {
            return ((sbyte)-direction.Item1, (sbyte)-direction.Item2);
        }

        return direction;
    }

    /// <summary>지금 있는 맵의 가장 가까운 포털 가장자리까지의 거리. 포털이 없거나 맵을 모르면 무한대다.</summary>
    private float DistanceToNearestPortal(float x, float y)
    {
        if (!SharedWorld.MapCatalog.TryGet(MapId, out var map))
        {
            return float.MaxValue;
        }

        var nearest = float.MaxValue;
        foreach (var portal in map.Portals)
        {
            var dx = Math.Max(0f, Math.Max(portal.X - x, x - (portal.X + portal.Width)));
            var dy = Math.Max(0f, Math.Max(portal.Y - y, y - (portal.Y + portal.Height)));
            nearest = Math.Min(nearest, MathF.Sqrt(dx * dx + dy * dy));
        }

        return nearest;
    }

    /// <summary>쿨다운이 끝난 스킬을 하나 쓴다. 적을 겨냥하는 스킬은 사거리 안에 NPC가 있을 때만 쓴다.</summary>
    private async Task TryUseSkillAsync(long now, CancellationToken token)
    {
        foreach (var skill in _skills)
        {
            if (!SkillReady(skill.SkillId, now))
            {
                continue;
            }

            var targetNpcId = (SkillTarget)skill.Target == SkillTarget.Enemy ? NearestNpcInRange(skill.Range) : 0L;
            if ((SkillTarget)skill.Target == SkillTarget.Enemy && targetNpcId == 0)
            {
                StartCooldown(skill.SkillId, now, SkillRetryMs);
                continue;
            }

            // 서버가 SkillUsed로 실제 쿨다운을 알려 주면 그 값으로 덮어쓴다.
            StartCooldown(skill.SkillId, now, skill.CooldownMs);
            await SendAsync(new UseSkillRequest { SkillId = skill.SkillId, TargetNpcId = targetNpcId }, PacketId.UseSkillRequest, token);
            return;
        }
    }

    private bool SkillReady(int skillId, long now)
    {
        lock (_skillReadyAt)
        {
            return !_skillReadyAt.TryGetValue(skillId, out var readyAt) || now >= readyAt;
        }
    }

    private void StartCooldown(int skillId, long now, int cooldownMs)
    {
        lock (_skillReadyAt)
        {
            _skillReadyAt[skillId] = now + Ticks(cooldownMs);
        }
    }

    private long NearestNpcInRange(float range)
    {
        var vision = _vision;
        var best = 0L;
        var bestDistance = range * range;

        foreach (var (npcId, position) in vision.Npcs)
        {
            var dx = position.X - vision.X;
            var dy = position.Y - vision.Y;
            var distance = dx * dx + dy * dy;
            if (distance > bestDistance)
            {
                continue;
            }

            bestDistance = distance;
            best = npcId;
        }

        return best;
    }
}

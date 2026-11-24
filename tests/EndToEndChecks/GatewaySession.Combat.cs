using System.Diagnostics;
using MemoryPack;
using SharedProtocol;

// 보스 전투 검사용: 서버가 보낸 진행 상태·NPC HP·내 HP를 따로 들고 있다가 실제 공격·스킬로 보스를 잡는다.
sealed partial class GatewaySession
{
    private readonly Dictionary<long, NpcEnterData> _combatNpcs = [];
    private PlayerEnterData? _combatSelf;
    private CharacterProgress? _combatProgress;

    public CharacterProgress CombatProgress
        => _combatProgress ?? throw new InvalidOperationException("No authoritative character progress received.");

    private void RecordCombatState(byte[] packet)
    {
        switch ((PacketId)PacketHeader.ReadId(packet))
        {
            case PacketId.CharacterProgress:
                _combatProgress = MemoryPackSerializer.Deserialize<CharacterProgress>(packet);
                break;

            case PacketId.EntityEnter:
                RecordCombatEnter(MemoryPackSerializer.Deserialize<EntityEnter>(packet)!);
                break;

            case PacketId.EntityDelta:
                RecordCombatDelta(MemoryPackSerializer.Deserialize<EntityDelta>(packet)!);
                break;

            case PacketId.MapChanged:
                _combatNpcs.Clear();
                // 내 HP는 맵을 넘겨도 유지된다. 새 지도는 주변 엔티티만 교체한다.
                break;
        }
    }

    private void RecordCombatEnter(EntityEnter enter)
    {
        foreach (var npc in enter.Npcs)
        {
            _combatNpcs[npc.NpcId] = npc;
        }

        foreach (var player in enter.Players)
        {
            if (player.CharacterId == Entry.CharacterId)
            {
                _combatSelf = player;
            }
        }
    }

    private void RecordCombatDelta(EntityDelta delta)
    {
        foreach (var npc in delta.Npcs)
        {
            if (_combatNpcs.TryGetValue(npc.NpcId, out var current))
            {
                current.X = npc.X;
                current.Y = npc.Y;
                if (npc.State is not null)
                {
                    current.Hp = npc.State.Hp;
                }
            }
        }

        foreach (var player in delta.Players)
        {
            if (player.CharacterId == Entry.CharacterId && player.State is not null && _combatSelf is not null)
            {
                _combatSelf.Hp = player.State.Hp;
                _combatSelf.Dead = player.State.Dead;
            }
        }
    }

    public async Task<NpcKilled> FightBossAsync(long npcId, int expectedHp)
    {
        if (!_combatNpcs.TryGetValue(npcId, out var boss) || boss.Hp != expectedHp || boss.MaxHp != expectedHp || _combatSelf is null)
        {
            throw new InvalidOperationException(
                $"Boss {npcId} must start at full HP {expectedHp}: actual={boss?.Hp}/{boss?.MaxHp},"
                + $" self={_combatSelf?.CharacterId}, seen=[{string.Join(',', _combatNpcs.Keys)}].");
        }

        var watch = Stopwatch.StartNew();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var nextAttack = TimeSpan.Zero;
        var nextSkill = new Dictionary<int, TimeSpan>();
        var minimumHp = _combatSelf.Hp;
        var startingHp = minimumHp;
        var skills = 0;
        while (true)
        {
            if (watch.Elapsed >= nextAttack)
            {
                await SendAsync(new AttackNpcRequest { NpcId = npcId }, PacketId.AttackNpcRequest);
                nextAttack = watch.Elapsed + TimeSpan.FromMilliseconds(650);
            }

            await UseDueSkillsAsync(npcId, watch, nextSkill, _combatSelf.Hp);

            var packet = await _link.ReceiveAsync(timeout.Token);
            ApplyVision(packet);
            minimumHp = Math.Min(minimumHp, _combatSelf.Hp);
            switch ((PacketId)PacketHeader.ReadId(packet))
            {
                case PacketId.PlayerDied:
                    if (MemoryPackSerializer.Deserialize<PlayerDied>(packet)!.CharacterId == Entry.CharacterId)
                    {
                        throw new InvalidOperationException(
                            $"Boss {npcId} killed the test warrior after {watch.Elapsed.TotalSeconds:F1}s.");
                    }

                    break;

                case PacketId.SkillUsed:
                    var used = MemoryPackSerializer.Deserialize<SkillUsed>(packet)!;
                    if (used.CharacterId != Entry.CharacterId)
                    {
                        break;
                    }

                    if (used.Result != 0)
                    {
                        throw new InvalidOperationException($"Boss skill {used.SkillId} rejected: {used.Result}.");
                    }

                    skills++;
                    break;

                case PacketId.NpcKilled:
                    var killed = MemoryPackSerializer.Deserialize<NpcKilled>(packet)!;
                    if (killed.NpcId != npcId)
                    {
                        break;
                    }

                    if (killed.KillerCharacterId != Entry.CharacterId || killed.InventoryFull || skills == 0 || minimumHp >= startingHp)
                    {
                        throw new InvalidOperationException(
                            "Boss kill must include real skills, retaliation and successfully granted loot.");
                    }

                    Console.WriteLine(
                        $"Boss {npcId}: HP {expectedHp}->0, {watch.Elapsed.TotalSeconds:F1}s, player min HP={minimumHp},"
                        + $" successful skills={skills}, Exp={killed.Exp}, Gold={killed.Gold},"
                        + $" drops=[{string.Join(',', killed.ItemCodes)}].");
                    return killed;
            }
        }
    }

    /// <summary>쿨다운이 끝난 스킬을 쓴다. 9001은 HP가 최대치보다 20 넘게 빠졌을 때만 쓴다.</summary>
    private async Task UseDueSkillsAsync(long npcId, Stopwatch watch, Dictionary<int, TimeSpan> nextSkill, int selfHp)
    {
        foreach (var (id, cooldown) in new[] { (1002, 15200), (1003, 12200), (1001, 3200), (9001, 20200) })
        {
            if (nextSkill.TryGetValue(id, out var due) && watch.Elapsed < due)
            {
                continue;
            }

            if (id == 9001 && selfHp > CombatProgress.MaxHp - 20)
            {
                continue;
            }

            await SendAsync(new UseSkillRequest { SkillId = id, TargetNpcId = id == 1001 ? npcId : 0 }, PacketId.UseSkillRequest);
            nextSkill[id] = watch.Elapsed + TimeSpan.FromMilliseconds(cooldown);
        }
    }
}

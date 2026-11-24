using FieldServer.Infrastructure;
using SharedObservability;
using SharedProtocol;
using SharedWorld;
using System.Security.Cryptography;
using System.Text;

namespace FieldServer.World;

// ---- 전투 --------------------------------------------------------------------
// 피해 계산과 NPC HP는 모두 이 프로세스 안에 있다. 공격 한 번에 서버 간 왕복이 없다.
public sealed partial class FieldRuntime
{
    private void AttackNpc(string admissionId, PlayerState player, long npcId)
    {
        if (player.Dead || player.Transferring)
        {
            return;
        }

        var now = _time.GetTimestamp();

        // 쿨다운·대상·사거리에서 걸린 공격을 세어 둔다. 정상 클라이언트는 이런 요청을 거의 보내지 않는다.
        if (!player.AttackReady(now) || !TryGetNpcInAttackRange(player, npcId, out var npc))
        {
            player.Anomalies.RecordRejectedAttack(now);
            return;
        }

        player.StartAttackCooldown(now);
        var kill = Strike(player, npc, player.Attack, now);
        if (kill is not null)
        {
            GrantKillReward(admissionId, player, kill);
        }
    }

    private bool TryGetNpcInAttackRange(PlayerState player, long npcId, out FieldNpc npc)
    {
        if (!_world.TryGetNpc(npcId, out npc) || npc.MapId != player.MapId || !npc.Alive)
        {
            return false;
        }

        var dx = npc.X - player.X;
        var dy = npc.Y - player.Y;
        if (dx * dx + dy * dy > player.AttackRange * player.AttackRange)
        {
            return false;
        }

        return true;
    }

    /// <summary>로직 스레드에서만 호출한다. NPC에 피해를 넣고, 살아 있으면 반격을 받는다. 처치했으면 처치 정보를 돌려준다.</summary>
    private Kill? Strike(PlayerState player, FieldNpc npc, int attackPower, long timestamp)
    {
        var dealt = npc.TakeDamage(CombatFormula.Damage(attackPower, npc.Type.Defence), timestamp);
        if (dealt == 0)
        {
            return null;
        }

        if (npc.Alive)
        {
            Retaliate(player, npc, timestamp);
            return null;
        }

        return new Kill(npc.NpcId, npc.Type, npc.DeathSequence);
    }

    /// <summary>NPC는 맞았을 때만 반격한다. 추적·선공 AI는 넣지 않는다.</summary>
    private void Retaliate(PlayerState player, FieldNpc npc, long timestamp)
    {
        if (!npc.TryBeginAttack(timestamp))
        {
            return;
        }

        var damage = CombatFormula.Damage(npc.Type.Attack, player.Defence);
        player.ApplyDamage(damage, _time.GetUtcNow().ToUnixTimeMilliseconds(), out var died);
        if (died)
        {
            OnPlayerDied(player, npc.NpcId);
        }
    }

    // 사망은 같은 맵 전체에 알리고 즉시 저장한다. 저장이 늦으면 "죽자마자 재접속"으로 사망을 지울 수 있다.
    private void OnPlayerDied(PlayerState player, long killerNpcId)
    {
        foreach (var viewer in ViewersOf(player))
        {
            QueuePublic(viewer, new PlayerDied
            {
                CharacterId = player.Admission.CharacterId,
                KillerNpcId = killerNpcId,
                ReviveWaitMs = (int)ReviveWait.TotalMilliseconds,
            }, PacketId.PlayerDied);
        }

        _logger.LogInformation("Player died. Character={CharacterId} Npc={NpcId}", player.Admission.CharacterId, killerNpcId);
        _gameLog?.Enqueue(GameEventType.Death, player.Admission.AccountId, player.Admission.CharacterId, killerNpcId);

        player.RequestUrgentSave();
        if (player.TryBeginSave(out var save))
        {
            Persist(player, save, DbLane.Save);
        }
    }

    /// <summary>
    /// 처치 보상은 DBWorker에 한 트랜잭션으로 요청한다. RequestId는 처치마다 하나로 정해지므로
    /// 같은 시체에 대한 두 번째 요청은 영수증이 그대로 재생되어 보상이 두 번 들어가지 않는다.
    /// </summary>
    private void GrantKillReward(string admissionId, PlayerState player, Kill kill)
    {
        var drops = _npcTypes.RollDrops(kill.Type.NpcTypeId, Random.Shared);
        var request = new CombatRewardRequest
        {
            WorldId = _options.WorldId,
            RequestId = KillRequestId(_options.WorldId, kill.NpcId, kill.DeathSequence,
                player.Admission.CharacterId, player.OwnerEpoch),
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            ClassCode = player.Appearance.ClassCode,
            NpcTypeId = kill.Type.NpcTypeId,
            Exp = kill.Type.ExpReward,
            Gold = kill.Type.GoldReward,
            ItemCodes = [.. drops],
            PartyMemberIds = ExpShareTargets(player),
        };

        // 요청은 한 번만 만든다. 굴린 드롭·파티 구성이 바뀌면 같은 RequestId의 내용이 달라져 영수증이 충돌로 거절한다.
        _dbWorker.Reward(request, reward => OnKillReward(admissionId, player, kill, request, reward, retries: 0));
    }

    /// <summary>
    /// 처치 보상의 결과. 결과를 모르는 실패면 같은 RequestId로 간격을 늘리며 다시 보낸다 — 영수증이 있으므로 첫 시도가 사실은 반영됐어도
    /// 두 번 들어가지 않는다. 재시도하는 동안은 <see cref="_rewardRetries"/>에 올려 두어 퇴장이 lease 반납을 잠시 미루게 한다.
    /// 반납한 뒤에는 보상이 소유권 불일치로 영영 거절되기 때문이다.
    /// </summary>
    private void OnKillReward(
        string admissionId, PlayerState player, Kill kill, CombatRewardRequest request,
        CharacterServiceResponse<CombatRewardData> reward, int retries)
    {
        if (reward.Result == 0 && reward.Data is not null)
        {
            _rewardRetries.Remove(request.RequestId);
            ApplyKillReward(admissionId, player, kill, reward.Data);
            return;
        }

        var lostReason = !IsOutcomeUnknown(reward.Result) ? reward.Result.ToString()
            : retries >= RewardRetryDelays.Length ? "retries exhausted" : null;
        if (lostReason is not null)
        {
            _rewardRetries.Remove(request.RequestId);
            LogRewardLost(request, lostReason);
            return;
        }

        _rewardRetries[request.RequestId] = request.CharacterId;
        Schedule(RewardRetryDelays[retries], () =>
        {
            _metrics.RewardRetried();
            _dbWorker.Reward(request, retried => OnKillReward(admissionId, player, kill, request, retried, retries + 1));
        });
    }

    // DBWorker가 결과를 정해 주지 못한 실패다(DB 오류·경합 소진·큐 가득). 반영됐을 수도 아닐 수도 있으니 같은 RequestId로 다시 보내면 된다.
    // 그 밖의 실패(소유권 상실·잘못된 요청·키 충돌)는 다시 보내도 같다.
    private static bool IsOutcomeUnknown(int result)
        => result is (int)CharacterServiceResult.DatabaseFailure or (int)CharacterServiceResult.Overloaded;

    /// <summary>
    /// 보상을 끝내 못 넣었다. 운영자가 우편으로 보상할 수 있도록 요청 내용 전체를 오류 로그와 지표로 남긴다.
    /// 조용히 사라지는 보상이 없게 하는 것이 목적이다.
    /// </summary>
    private void LogRewardLost(CombatRewardRequest request, string reason)
    {
        _metrics.RewardLost();
        _logger.LogError(
            "Kill reward lost. Reason={Reason} RequestId={RequestId} Character={CharacterId} Npc={NpcTypeId}"
            + " Exp={Exp} Gold={Gold} Items={Items} PartyMembers={PartyMembers}",
            reason, request.RequestId, request.CharacterId, request.NpcTypeId, request.Exp, request.Gold,
            string.Join(',', request.ItemCodes), string.Join(',', request.PartyMemberIds));
    }

    private void ApplyKillReward(string admissionId, PlayerState player, Kill kill, CombatRewardData rewardData)
    {
        // NPC 종류는 Field만 안다. DBWorker는 자기가 확실히 아는 것(레벨업·아이템·재화)만 남긴다.
        _gameLog?.Enqueue(GameEventType.NpcKill, player.Admission.AccountId, player.Admission.CharacterId,
            kill.Type.NpcTypeId, kill.Type.ExpReward, kill.Type.GoldReward);

        // 아이템이 실제로 들어갔을 때만 인벤토리를 다시 읽는다. 경험치·골드만 얻은 처치는 DB 왕복이 한 번뿐이다.
        ReloadEquipmentIf(rewardData.GrantedItemCodes.Count > 0, player, equipment =>
        {
            if (!IsCurrent(admissionId, player))
            {
                return;
            }

            player.Anomalies.RecordKill(_time.GetTimestamp());
            player.ApplyReward(rewardData);
            ShowReloadedEquipment(player, equipment);

            foreach (var viewer in ViewersOfNpc(kill.NpcId, player))
            {
                QueuePublic(viewer, new NpcKilled
                {
                    NpcId = kill.NpcId,
                    KillerCharacterId = player.Admission.CharacterId,
                    Exp = kill.Type.ExpReward,
                    Gold = kill.Type.GoldReward,
                    ItemCodes = [.. rewardData.GrantedItemCodes],
                    InventoryFull = rewardData.InventoryFull,
                    RespawnMs = kill.Type.RespawnMs,
                }, PacketId.NpcKilled);
            }

            QueuePublic(player, player.Progress(), PacketId.CharacterProgress);

            // 레벨업으로 스킬을 배웠으면 새 목록을 그 자리에서 보낸다. 클라이언트가 다시 물어볼 필요가 없다.
            if (rewardData.LeveledUp)
            {
                QueueSkillList(player);
            }

            ApplyPartyRewards(rewardData.PartyRewards);
        });
    }

    /// <summary>
    /// 경험치를 나눌 파티원을 고른다. 로직 스레드에서만 부른다.
    ///
    /// <b>같은 Field·같은 맵·사거리 안·살아 있음</b>이 조건이다. 이 제약이 있어야 나눠 준 결과를
    /// 그 자리에서 메모리에 반영하고 각자에게 알릴 수 있다. 조건을 풀면 다른 Field가 들고 있는
    /// 캐릭터의 레벨을 DB에서만 바꾸게 되고, 그쪽 메모리는 낡은 레벨로 계속 싸운다.
    /// </summary>
    internal List<long> ExpShareTargets(PlayerState player)
    {
        if (player.PartyMemberIds.Count == 0)
        {
            return [];
        }

        var targets = new List<long>();
        foreach (var memberId in player.PartyMemberIds)
        {
            if (memberId == player.Admission.CharacterId)
            {
                continue;
            }

            if (!_world.TryGetByCharacter(memberId, out var member) || member.Dead || member.MapId != player.MapId)
            {
                continue;
            }

            var dx = member.X - player.X;
            var dy = member.Y - player.Y;
            if (dx * dx + dy * dy > ExpShareRadius * ExpShareRadius)
            {
                continue;
            }

            targets.Add(memberId);
        }

        return targets;
    }

    /// <summary>DB에 반영된 파티원 몫을 메모리에도 반영하고 각자에게 알린다. 로직 스레드에서만 부른다.</summary>
    internal void ApplyPartyRewards(IReadOnlyList<PartyRewardData> rewards)
    {
        foreach (var reward in rewards)
        {
            if (!_world.TryGetByCharacter(reward.CharacterId, out var member))
            {
                continue;
            }

            member.ApplyReward(new CombatRewardData
            {
                Level = reward.Level,
                Exp = reward.Exp,
                NeedExp = reward.NeedExp,
                Gold = member.Gold,
                LearnedSkillIds = reward.LearnedSkillIds,
            });
            QueuePublic(member, member.Progress(), PacketId.CharacterProgress);

            if (reward.LeveledUp)
            {
                QueueSkillList(member);
            }
        }
    }

    /// <summary>처치 하나를 가리키는 32자리 멱등 키. 같은 writer lease 안의 같은 NPC 죽음이면 재시도해도 같은 값이다.</summary>
    public static string KillRequestId(int worldId, long npcId, long deathSequence)
        => KillRequestId(worldId, npcId, deathSequence, 0, 0);

    public static string KillRequestId(int worldId, long npcId, long deathSequence, long characterId, long ownerEpoch)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"kill:{worldId}:{npcId}:{deathSequence}:{characterId}:{ownerEpoch}")).AsSpan(0, 16)).ToLowerInvariant();

    // ---- 사망과 부활 ------------------------------------------------------------------

    private void Revive(PlayerState player)
    {
        var result = !player.Dead ? ReviveResult.NotDead
            : !player.ReviveReady(ReviveWait, _time.GetUtcNow().ToUnixTimeMilliseconds()) ? ReviveResult.TooEarly
            : ReviveResult.None;
        if (result != ReviveResult.None)
        {
            QueuePublic(player, RevivedNotice(player, result), PacketId.PlayerRevived);
            return;
        }

        var (x, y) = SpawnOf(player.MapId);
        player.Revive(x, y);
        _world.Reposition(player);

        foreach (var viewer in ViewersOf(player))
        {
            QueuePublic(viewer, RevivedNotice(player, ReviveResult.None), PacketId.PlayerRevived);
        }

        QueuePublic(player, player.Progress(), PacketId.CharacterProgress);

        // 부활도 사망과 같이 즉시 저장한다. 그러지 않으면 부활 직후 프로세스가 죽었을 때 다시 시체가 된다.
        player.RequestUrgentSave();
        if (player.TryBeginSave(out var save))
        {
            Persist(player, save, DbLane.Save);
        }
    }

    private static PlayerRevived RevivedNotice(PlayerState player, ReviveResult result) => new()
    {
        Result = (short)result,
        CharacterId = player.Admission.CharacterId,
        Hp = player.Hp,
        X = player.X,
        Y = player.Y,
    };

    /// <summary>
    /// 이 사건을 볼 사람들. AOI가 들어오면서 "같은 맵 전원"이 아니라 "이 캐릭터가 시야에 들어 있는 세션"이 된다.
    /// 시전자 자신은 시야 계산과 무관하게 항상 받는다 — 자기 행동의 결과는 화면 밖에서도 알아야 한다.
    /// </summary>
    private List<PlayerState> ViewersOf(PlayerState actor)
        => ViewersAround(actor, actor.MapId, actor.X, actor.Y, viewer => viewer.Vision.Players.ContainsKey(actor.Admission.CharacterId));

    private List<PlayerState> ViewersOfNpc(long npcId, PlayerState actor)
    {
        var (x, y) = _world.TryGetNpc(npcId, out var npc) ? (npc.X, npc.Y) : (actor.X, actor.Y);
        return ViewersAround(actor, actor.MapId, x, y, viewer => viewer.Vision.Npcs.ContainsKey(npcId));
    }

    /// <summary>
    /// 맵 전원을 훑지 않고 격자에서 근처 후보만 꺼내 시야 기억으로 거른다. 사건 하나에 맵 인원만큼 도는 비용을 없앤다.
    /// 시야 기억은 마지막 시야 주기 기준이라 그 사이 섹터를 넘었을 수 있으므로, 시야 반경보다 한 칸 넓게 본다.
    /// </summary>
    private List<PlayerState> ViewersAround(PlayerState actor, int mapId, float x, float y, Func<PlayerState, bool> sees)
    {
        _world.CollectPlayersNear(mapId, x, y, _options.AoiRadius + 1, _nearbyCharacters);

        var viewers = new List<PlayerState> { actor };
        foreach (var characterId in _nearbyCharacters)
        {
            if (characterId != actor.Admission.CharacterId && _world.TryGetByCharacter(characterId, out var viewer) && sees(viewer))
            {
                viewers.Add(viewer);
            }
        }

        return viewers;
    }

    private (float X, float Y) SpawnOf(int mapId)
        => mapId == _options.MapId || !MapCatalog.TryGet(mapId, out var map)
            ? (_options.SpawnX, _options.SpawnY)
            : (map.SpawnX, map.SpawnY);

    /// <summary>처치한 NPC 한 마리. 보상 요청에 필요한 정보만 담는다.</summary>
    private sealed record Kill(long NpcId, NpcTypeData Type, long DeathSequence);
}

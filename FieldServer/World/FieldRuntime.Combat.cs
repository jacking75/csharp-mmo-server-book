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
    /// 처치 보상. 메모리에 먼저 반영해 그 자리에서 보여 주고, DB에는 경제 요청 줄(FieldRuntime.Economy.cs)로 보낸다.
    /// RequestId는 처치마다 하나로 정해지므로 같은 시체에 대한 두 번째 요청은 영수증이 그대로 재생되어 보상이 두 번 들어가지 않는다.
    ///
    /// 드롭은 "무엇을 줄지"가 아니라 "어느 칸에 쌓고 어떤 번호로 새로 넣을지"까지 여기서 정한다. DBWorker는 그 결과가 DB에서도
    /// 성립하는지 확인하고 같은 모양으로 쓴다. 파티원 몫도 각자의 메모리에 먼저 얹고, 처치자의 결과에 따라 함께 확정하거나 되돌린다.
    /// </summary>
    private void GrantKillReward(string admissionId, PlayerState player, Kill kill)
    {
        var requestId = KillRequestId(_options.WorldId, kill.NpcId, kill.DeathSequence, player.Admission.CharacterId, player.OwnerEpoch);
        var items = PlanDrops(player, _npcTypes.RollDrops(kill.Type.NpcTypeId, Random.Shared), out var inventoryFull);
        var partyMemberIds = ExpShareTargets(player);

        // 파티가 있으면 경험치를 인원수로 나누고 나머지는 처치자가 갖는다. DBWorker(CombatRepository.Reward)와 같은 계산이다.
        var share = partyMemberIds.Count == 0 ? 0 : kill.Type.ExpReward / (partyMemberIds.Count + 1);
        var ownExp = kill.Type.ExpReward - share * partyMemberIds.Count;

        var levelBefore = player.Level;
        var applied = player.TryBeginEconomy(requestId, new KillReward(ownExp, kill.Type.GoldReward, items), Rules);
        player.Anomalies.RecordKill(_time.GetTimestamp());
        foreach (var viewer in ViewersOfNpc(kill.NpcId, player))
        {
            QueuePublic(viewer, new NpcKilled
            {
                NpcId = kill.NpcId,
                KillerCharacterId = player.Admission.CharacterId,
                Exp = applied ? kill.Type.ExpReward : 0,
                Gold = applied ? kill.Type.GoldReward : 0,
                ItemCodes = applied ? [.. items.Select(item => item.ItemCode)] : [],
                InventoryFull = inventoryFull,
                RespawnMs = kill.Type.RespawnMs,
            }, PacketId.NpcKilled);
        }

        if (!applied)
        {
            // 골드가 한계를 넘는 경우뿐이다(드롭은 보이는 상태에 맞춰 정했다). DBWorker도 같은 이유로 거절하므로 보내지 않는다.
            _logger.LogWarning("Kill reward does not fit the character and was skipped. Character={CharacterId} Npc={NpcTypeId} Gold={Gold}",
                player.Admission.CharacterId, kill.Type.NpcTypeId, player.Gold);
            return;
        }

        ShowEconomy(player, inventory: items.Count > 0, skills: player.Level > levelBefore);
        var members = new List<PlayerState>();
        foreach (var memberId in partyMemberIds)
        {
            if (share > 0 && _world.TryGetByCharacter(memberId, out var member)
                && member.TryBeginEconomy(requestId, new ExpGain(share), Rules, foreign: true))
            {
                members.Add(member);
                ShowEconomy(member, inventory: false, skills: true);
            }
        }

        var request = new CombatRewardRequest
        {
            WorldId = _options.WorldId,
            RequestId = requestId,
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            ClassCode = player.Appearance.ClassCode,
            NpcTypeId = kill.Type.NpcTypeId,
            Exp = kill.Type.ExpReward,
            Gold = kill.Type.GoldReward,
            Items = items,
            PartyMemberIds = partyMemberIds,
        };
        CharacterServiceResponse<CombatRewardData>? response = null;
        EnqueueEconomy(new EconomyJob
        {
            Id = requestId,
            Player = player,
            Optimistic = true,
            Kind = EconomyRollbackKind.KillReward,
            NpcId = kill.NpcId,
            PartyMembers = members,
            Send = finish => _dbWorker.Reward(request, result =>
            {
                response = result;
                finish(Outcome(result.Result, result.Data is not null, UnknownCharacterResult(result.Result)), result.Result);
            }),
            Succeeded = () => OnKillRewardCommitted(player, kill, response!.Data!),
            Rejected = result => LogRewardLost(request, ((CharacterServiceResult)result).ToString()),
        });
    }

    /// <summary>
    /// 굴린 드롭을 가방 어디에 넣을지 정한다. 같은 아이템이 덜 찬 칸이 있으면 거기 쌓고, 없으면 미리 받은 번호로 새 칸을 만든다.
    /// 보이는 상태의 사본에 하나씩 넣어 보며 정하므로 같은 처치의 드롭끼리도 칸 계산이 맞는다. 가방이 가득 차면 그 드롭은 버린다.
    /// </summary>
    private List<ItemGrantData> PlanDrops(PlayerState player, IEnumerable<int> itemCodes, out bool inventoryFull)
    {
        inventoryFull = false;
        var draft = player.VisibleEconomy.Clone();
        var grants = new List<ItemGrantData>();
        foreach (var code in itemCodes)
        {
            if (!_items.TryGet(code, out var master))
            {
                continue;
            }

            var stack = draft.Items.Where(item => item.Code == code && item.Quantity < master.MaxStack)
                .OrderBy(item => item.CharacterItemId).FirstOrDefault();
            if (stack is not null)
            {
                stack.Quantity++;
                grants.Add(new ItemGrantData { ItemCode = code, StackOnItemId = stack.CharacterItemId });
                continue;
            }

            if (draft.Items.Count >= _items.InventoryCapacity)
            {
                inventoryFull = true;
                continue;
            }

            if (!_itemIds.TryTake(1, out var ids))
            {
                _logger.LogError("Item id pool is empty; a drop was lost. Character={CharacterId} Item={ItemCode}",
                    player.Admission.CharacterId, code);
                continue;
            }

            draft.Items.Add(ItemCatalog.NewItem(ids[0], master, 1));
            grants.Add(new ItemGrantData { ItemCode = code, NewItemId = ids[0] });
        }

        RefillItemIdsIfLow();
        return grants;
    }

    /// <summary>
    /// 처치 보상이 DB에 들어갔다. BI 로그를 남기고, DB가 알려 온 골드·레벨·경험치가 확인된 상태와 같은지 본다.
    /// 다르면 어딘가에서 어긋난 것이므로 DB를 따르고 고친 값을 보낸다.
    /// </summary>
    private void OnKillRewardCommitted(PlayerState player, Kill kill, CombatRewardData committed)
    {
        // NPC 종류는 Field만 안다. DBWorker는 자기가 확실히 아는 것(레벨업·아이템·재화)만 남긴다.
        _gameLog?.Enqueue(GameEventType.NpcKill, player.Admission.AccountId, player.Admission.CharacterId,
            kill.Type.NpcTypeId, kill.Type.ExpReward, kill.Type.GoldReward);

        var goldDiverged = player.AdoptConfirmedGold(committed.Gold, Rules, out var invalidByGold);
        DropInvalid(player, invalidByGold);
        var progressDiverged = player.AdoptConfirmedProgress(committed.Level, committed.Exp, Rules, out var invalidByProgress);
        DropInvalid(player, invalidByProgress);
        if (goldDiverged || progressDiverged)
        {
            _logger.LogWarning("Kill reward result differs from memory; following DB. Character={CharacterId} Level={Level} Exp={Exp} Gold={Gold}",
                player.Admission.CharacterId, committed.Level, committed.Exp, committed.Gold);
            ShowEconomy(player, inventory: false, skills: true);
        }
    }

    /// <summary>
    /// 보상을 끝내 넣지 못했다. 메모리의 보상은 되돌렸다. 운영자가 우편으로 보상할 수 있도록 요청 내용 전체를 오류 로그와 지표로 남긴다.
    /// 조용히 사라지는 보상이 없게 하는 것이 목적이다.
    /// </summary>
    private void LogRewardLost(CombatRewardRequest request, string reason)
    {
        _metrics.RewardLost();
        _logger.LogError(
            "Kill reward lost. Reason={Reason} RequestId={RequestId} Character={CharacterId} Npc={NpcTypeId}"
            + " Exp={Exp} Gold={Gold} Items={Items} PartyMembers={PartyMembers}",
            reason, request.RequestId, request.CharacterId, request.NpcTypeId, request.Exp, request.Gold,
            string.Join(',', request.Items.Select(item => item.ItemCode)), string.Join(',', request.PartyMemberIds));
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

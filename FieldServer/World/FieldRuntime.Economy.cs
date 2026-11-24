using SharedProtocol;

namespace FieldServer.World;

// ---- 경제 요청의 줄 세우기 ------------------------------------------------------------------
//
// 골드·가방·경험치를 바꾸는 DB 요청은 캐릭터마다 한 줄로 세우고 <b>맨 앞 하나만</b> 보낸다. 앞 요청의 결과가 와야 다음을 보낸다.
//
// 메모리에는 먼저 반영하므로(PlayerState.Economy.cs) 줄을 서도 플레이어는 기다리지 않는다. 줄을 세우는 이유는 DB가 처리하는 순서를
// 메모리에 반영한 순서와 똑같이 만들기 위해서다. 그래야
//   * 뒤 요청이 앞 요청의 결과(예: 방금 산 아이템)를 전제로 해도 DB에서 그대로 성립하고,
//   * 앞 요청이 거절되면 아직 보내지 않은 뒤 요청을 메모리에서 다시 따져 볼 수 있고,
//   * 응답에 실린 DB 값(골드·가방)이 확인된 상태와 같아야 한다는 것을 검사할 수 있다.
// 결과를 모르는 실패(DB 오류·시간 초과)는 같은 번호로 다시 보낸다. DBWorker의 영수증이 두 번 반영되는 것을 막는다.
public sealed partial class FieldRuntime
{
    private readonly ItemCatalog _items = new();
    private readonly ItemIdPool _itemIds = new();
    private EconomyRules? _economyRules;
    // 캐릭터 번호 -> DB에 보낼 경제 요청 줄. 맨 앞 하나만 떠 있다. 같은 캐릭터가 다시 들어와도 이전 입장의 요청 뒤에 선다.
    private readonly Dictionary<long, LinkedList<EconomyJob>> _economyQueues = [];

    private EconomyRules Rules => _economyRules ??= new EconomyRules(_stats, _skills, _items);

    /// <summary>단위 테스트가 표를 직접 넣을 때 쓴다. 운영에서는 기동 때 DBWorker에서 읽는다.</summary>
    internal void LoadItems(ItemCatalogData catalog, ItemIdBlockData block)
    {
        _items.Load(catalog);
        _itemIds.Add(block);
    }

    private enum JobOutcome
    {
        Succeeded,
        Rejected,

        /// <summary>DB에 반영됐는지 모른다. 같은 번호로 다시 보내면 영수증이 결과를 정한다.</summary>
        Unknown,
    }

    /// <summary>
    /// DB에 보낼 경제 요청 하나. <see cref="Optimistic"/>이면 이미 메모리에 반영했고 결과에 따라 확정하거나 되돌린다.
    /// 아니면 DB가 먼저 바꾸는 요청(우편·퀘스트·거래·다시 읽기)이라 결과가 온 뒤에 메모리를 맞춘다.
    /// </summary>
    private sealed class EconomyJob
    {
        public required string Id { get; init; }
        public required PlayerState Player { get; init; }

        /// <summary>DB에 보내고 결과를 알린다. 같은 번호로 여러 번 불릴 수 있다(결과를 모를 때 다시 보낸다).</summary>
        public required Action<Action<JobOutcome, int>> Send { get; init; }

        public bool Optimistic { get; init; }

        /// <summary>실패하면 DB를 다시 읽어 맞출 것인가. 다시 읽기 요청 자신만 false다.</summary>
        public bool ResyncOnFailure { get; init; } = true;

        public EconomyRollbackKind Kind { get; init; }
        public string CommandId { get; init; } = string.Empty;
        public long NpcId { get; init; }

        /// <summary>처치 보상이 파티원에게 얹은 경험치. 처치자의 결과에 따라 함께 확정하거나 되돌린다.</summary>
        public List<PlayerState> PartyMembers { get; init; } = [];

        /// <summary>DB가 반영한 뒤(메모리 확정 후) 할 일 — 응답, 로그, DB 값 대조.</summary>
        public Action? Succeeded { get; init; }

        /// <summary>DB가 거절했거나 끝내 결과를 모른 뒤(메모리 되돌림 후) 할 일.</summary>
        public Action<int>? Rejected { get; init; }

        public bool Sent { get; set; }
        public int Retries { get; set; }
    }

    /// <summary>이 캐릭터에게 아직 끝나지 않은 경제 요청이 있는가. 퇴장·맵 이동이 이것을 기다린다.</summary>
    private bool HasEconomyWork(PlayerState player)
        => player.HasPendingEconomy || _economyQueues.ContainsKey(player.Admission.CharacterId);

    /// <summary>
    /// 퇴장·맵 이동이 경제 요청을 더 기다려야 하는가. <see cref="EconomyLeaveWait"/>가 지나면 기다리지 않는다 — 그때 남은 요청은
    /// lease 반납 뒤 거절되고, 다음 입장은 DB에서 읽으므로 실제로 반영된 것만 남는다.
    /// </summary>
    private bool WaitingForEconomy(PlayerState player, long startedAt)
    {
        if (!HasEconomyWork(player))
        {
            return false;
        }

        if (_time.GetElapsedTime(startedAt) < EconomyLeaveWait)
        {
            return true;
        }

        _logger.LogError("Leaving with unfinished economy requests; they will be refused after the lease is released. Character={CharacterId}",
            player.Admission.CharacterId);
        return false;
    }

    private void EnqueueEconomy(EconomyJob job, bool first = false)
    {
        var characterId = job.Player.Admission.CharacterId;
        if (!_economyQueues.TryGetValue(characterId, out var queue))
        {
            queue = new LinkedList<EconomyJob>();
            _economyQueues[characterId] = queue;
        }

        // 맨 앞에 끼우는 것은 "다시 읽기"뿐이다. 떠 있는 요청이 있으면 그 바로 뒤에 선다.
        if (first && queue.First is { Value.Sent: true } head)
        {
            queue.AddAfter(head, job);
        }
        else if (first)
        {
            queue.AddFirst(job);
        }
        else
        {
            queue.AddLast(job);
        }

        PumpEconomy(characterId);
    }

    private void PumpEconomy(long characterId)
    {
        if (!_economyQueues.TryGetValue(characterId, out var queue))
        {
            return;
        }

        if (queue.First is not { } head)
        {
            _economyQueues.Remove(characterId);
            return;
        }

        if (head.Value.Sent)
        {
            return;
        }

        var job = head.Value;
        job.Sent = true;
        job.Send((outcome, result) => OnEconomyResult(job, outcome, result));
    }

    private void OnEconomyResult(EconomyJob job, JobOutcome outcome, int result)
    {
        if (outcome == JobOutcome.Unknown && job.Retries < RewardRetryDelays.Length)
        {
            _metrics.RewardRetried();
            Schedule(RewardRetryDelays[job.Retries++], () => job.Send((retried, code) => OnEconomyResult(job, retried, code)));
            return;
        }

        var characterId = job.Player.Admission.CharacterId;
        if (_economyQueues.TryGetValue(characterId, out var queue))
        {
            queue.Remove(job);
        }

        if (outcome == JobOutcome.Succeeded)
        {
            ConfirmJob(job);
        }
        else
        {
            // 메모리에 먼저 반영한 변경을 DB가 받아들이지 않았다는 것은 어딘가 어긋났다는 뜻이고, 결과를 끝내 모르면 반영됐을 수도 있다.
            // 어느 쪽이든 DB를 다시 읽어 확인된 상태를 맞춘다. 다시 읽기 자체가 실패한 것은 또 읽지 않는다.
            RejectJob(job, result, resync: job.ResyncOnFailure && (job.Optimistic || outcome == JobOutcome.Unknown));
        }

        PumpEconomy(characterId);
    }

    private void ConfirmJob(EconomyJob job)
    {
        if (job.Optimistic)
        {
            if (!job.Player.ConfirmEconomy(job.Id, Rules, out var invalid))
            {
                // DB는 받아들였는데 확인된 상태에서는 성립하지 않는다 — 메모리와 DB가 이미 어긋나 있었다. DB를 다시 읽어 맞춘다.
                _logger.LogWarning("Economy change confirmed by DB does not apply to the confirmed state; resyncing. Character={CharacterId} Id={Id}",
                    job.Player.Admission.CharacterId, job.Id);
                EnqueueInventoryResync(job.Player);
            }

            DropInvalid(job.Player, invalid);
        }

        foreach (var member in job.PartyMembers)
        {
            member.ConfirmEconomy(job.Id, Rules, out var memberInvalid);
            DropInvalid(member, memberInvalid);
        }

        job.Succeeded?.Invoke();
    }

    /// <summary>되돌린다. 메모리에 먼저 반영한 것을 빼고, 클라이언트에 알리고, 되돌린 값을 보낸다. <paramref name="resync"/>면 DB를 다시 읽는다.</summary>
    private void RejectJob(EconomyJob job, int result, bool resync)
    {
        job.Rejected?.Invoke(result);
        if (!job.Optimistic)
        {
            if (resync)
            {
                EnqueueInventoryResync(job.Player);
            }

            return;
        }

        _metrics.EconomyRolledBack(job.Kind.ToString());
        _logger.LogWarning("Economy change rolled back. Character={CharacterId} Kind={Kind} Id={Id} Result={Result}",
            job.Player.Admission.CharacterId, job.Kind, job.Id, result);

        DropInvalid(job.Player, job.Player.RevertEconomy(job.Id, Rules));
        NotifyRollback(job, result);
        foreach (var member in job.PartyMembers)
        {
            DropInvalid(member, member.RevertEconomy(job.Id, Rules));
            ShowEconomy(member, inventory: false, skills: true);
        }

        if (resync)
        {
            EnqueueInventoryResync(job.Player);
        }
    }

    /// <summary>
    /// 앞 변경이 확정되거나 되돌려져 이제 성립하지 않게 된 변경을 정리한다. 아직 보내지 않은 것이면 줄에서 빼고 되돌린다.
    /// 이미 떠 있는 것이면 그대로 둔다 — DB의 결과가 정한다.
    /// </summary>
    private void DropInvalid(PlayerState player, List<string> invalid)
    {
        if (invalid.Count == 0 || !_economyQueues.TryGetValue(player.Admission.CharacterId, out var queue))
        {
            return;
        }

        foreach (var id in invalid)
        {
            var job = queue.FirstOrDefault(candidate => candidate.Id == id && !candidate.Sent && candidate.Player == player);
            if (job is null)
            {
                continue;
            }

            queue.Remove(job);
            RejectJob(job, (int)CharacterServiceResult.InvalidRequest, resync: false);
        }
    }

    private void NotifyRollback(EconomyJob job, int result)
    {
        if (!IsCurrent(job.Player.Admission.AdmissionId, job.Player))
        {
            return;
        }

        QueuePublic(job.Player, new EconomyRollbackNotice
        {
            Kind = (byte)job.Kind,
            CommandId = job.CommandId,
            NpcId = job.NpcId,
            Result = (short)result,
        }, PacketId.EconomyRollbackNotice);
        ShowEconomy(job.Player, skills: job.Kind == EconomyRollbackKind.KillReward, appearance: job.Kind == EconomyRollbackKind.Equipment);
    }

    /// <summary>지금 보이는 골드·레벨(과 가방)을 클라이언트에 보낸다. 장비가 바뀌었을 수 있으면 같은 맵에 외형도 알린다.</summary>
    private void ShowEconomy(PlayerState player, bool inventory = true, bool skills = false, bool appearance = false)
    {
        if (!IsCurrent(player.Admission.AdmissionId, player))
        {
            return;
        }

        QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
        if (inventory)
        {
            QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
        }

        if (skills)
        {
            QueueSkillList(player);
        }

        if (appearance)
        {
            foreach (var viewer in ViewersOf(player))
            {
                QueuePublic(viewer, new AppearanceChanged
                {
                    CharacterId = player.Admission.CharacterId,
                    Appearance = player.Appearance,
                }, PacketId.AppearanceChanged);
            }
        }
    }

    /// <summary>
    /// 가방·골드를 DB에서 다시 읽어 확인된 상태로 삼는다. 줄의 다음 차례로 끼운다 — 다른 요청이 떠 있지 않을 때 읽어야
    /// 읽은 값이 확인된 상태와 같은 시점의 것이다.
    /// </summary>
    private void EnqueueInventoryResync(PlayerState player)
    {
        if (!IsCurrent(player.Admission.AdmissionId, player))
        {
            return;
        }

        CharacterServiceResponse<EquipmentStateData>? loaded = null;
        EnqueueEconomy(new EconomyJob
        {
            Id = $"resync:{Guid.NewGuid():N}",
            Player = player,
            ResyncOnFailure = false,
            Send = finish => _dbWorker.LoadEquipment(_options.WorldId, player.Admission.CharacterId, response =>
            {
                loaded = response;
                finish(response is { Result: 0, Data: not null } ? JobOutcome.Succeeded : JobOutcome.Unknown, response.Result);
            }),
            Succeeded = () =>
            {
                DropInvalid(player, player.ResetConfirmedInventory(loaded!.Data!, Rules));
                ShowEconomy(player, appearance: true);
            },
            Rejected = result => _logger.LogError(
                "Inventory resync failed; memory may differ from DB until the next entry. Character={CharacterId} Result={Result}",
                player.Admission.CharacterId, result),
        }, first: true);
    }

    // ---- 아이템 번호 ---------------------------------------------------------------------

    private void RefillItemIdsIfLow()
    {
        if (!_itemIds.NeedsRefill || !_itemIds.Loaded)
        {
            return;
        }

        _itemIds.Refilling = true;
        _dbWorker.ReserveItemIds(_options.WorldId, ItemIdPool.BlockSize, block =>
        {
            _itemIds.Refilling = false;
            if (block is { Result: 0, Data: not null })
            {
                _itemIds.Add(block.Data);
                return;
            }

            _logger.LogError("Item id block reservation failed; retrying. Available={Available} Result={Result}",
                _itemIds.Available, block.Result);
            Schedule(TimeSpan.FromSeconds(1), RefillItemIdsIfLow);
        });
    }

    private static JobOutcome Outcome(int result, bool hasData, bool unknown)
        => result == 0 && hasData ? JobOutcome.Succeeded : unknown ? JobOutcome.Unknown : JobOutcome.Rejected;

    /// <summary>캐릭터 서비스 응답 번호 중 DB에 반영됐는지 모르는 것.</summary>
    private static bool UnknownCharacterResult(int result)
        => result is (int)CharacterServiceResult.DatabaseFailure or (int)CharacterServiceResult.Overloaded;
}

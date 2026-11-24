using SharedProtocol;
using SharedWorld;

namespace FieldServer.World;

// ---- 인벤토리·장비·상점·우편·퀘스트 ----------------------------------------------
//
// 이 요청들이 Gateway가 아니라 Field를 지나는 이유는 하나다 — 캐릭터의 골드와 인벤토리를 건드리고,
// 그 writer lease를 쥐고 있는 곳이 Field이기 때문이다. Field만 OwnerId·OwnerEpoch를 안다.
// 반대로 친구·길드·랭킹처럼 소유 상태를 건드리지 않는 것은 Gateway가 DBWorker에 바로 묻는다.
public sealed partial class FieldRuntime
{
    /// <summary>
    /// 아이템을 버린다. 메모리에서 먼저 빼고 바로 응답한 뒤, DB에는 경제 요청 줄로 보낸다(FieldRuntime.Economy.cs).
    /// DB가 거절하면 되돌리고 <see cref="EconomyRollbackNotice"/>로 알린다.
    /// </summary>
    private void DiscardItem(PlayerState player, DiscardItemRequest request)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || request.CharacterItemId <= 0)
        {
            QueueDiscardResponse(player, request, CharacterServiceResult.InvalidRequest);
            return;
        }

        // 같은 번호를 다시 보냈다. 처음 것이 이미 반영됐으므로 지금 상태를 성공으로 돌려준다(DBWorker의 영수증 재생과 같은 뜻).
        if (!player.RememberCommand(request.CommandId))
        {
            QueueDiscardResponse(player, request, CharacterServiceResult.None);
            return;
        }

        var result = player.TryBeginEconomy(request.CommandId, new ItemDiscard(request.CharacterItemId), Rules)
            ? CharacterServiceResult.None
            : player.VisibleEconomy.Item(request.CharacterItemId) is null ? CharacterServiceResult.NotFound : CharacterServiceResult.InvalidRequest;
        QueueDiscardResponse(player, request, result);
        if (result != CharacterServiceResult.None)
        {
            return;
        }

        var discard = new ItemDiscardRequest
        {
            WorldId = _options.WorldId,
            CommandId = request.CommandId,
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            CharacterItemId = request.CharacterItemId,
        };
        EnqueueEconomy(new EconomyJob
        {
            Id = request.CommandId,
            Player = player,
            Optimistic = true,
            Kind = EconomyRollbackKind.Discard,
            CommandId = request.CommandId,
            Send = finish => _dbWorker.DiscardItem(discard, response =>
                finish(Outcome(response.Result, hasData: true, UnknownCharacterResult(response.Result)), response.Result)),
        });
    }

    private void QueueDiscardResponse(PlayerState player, DiscardItemRequest request, CharacterServiceResult result)
        => QueuePublic(player, new DiscardItemResponse
        {
            Result = (short)result,
            CommandId = request.CommandId,
            State = player.Equipment,
        }, PacketId.DiscardItemResponse);

    /// <summary>
    /// 장비를 바꾼다. 메모리에서 먼저 바꾸고 바로 응답·외형 알림을 보낸 뒤, DB에는 경제 요청 줄로 보낸다.
    /// DB가 반영하면 응답에 실린 가방을 확인된 상태와 대조한다.
    /// </summary>
    private void ChangeEquipment(PlayerState player, ChangeEquipmentRequest request)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || !Enum.IsDefined((EquipmentSlotCode)request.Slot))
        {
            QueueEquipmentResponse(player, request, CharacterServiceResult.InvalidRequest);
            return;
        }

        if (!player.RememberCommand(request.CommandId))
        {
            QueueEquipmentResponse(player, request, CharacterServiceResult.None);
            return;
        }

        var slot = player.VisibleEconomy.Equipped.FirstOrDefault(value => value.Slot == request.Slot);
        var result = player.TryBeginEconomy(request.CommandId,
                new EquipmentSwap(request.Slot, request.CharacterItemId, request.ExpectedVersion), Rules)
            ? CharacterServiceResult.None
            : slot is null || slot.Version != request.ExpectedVersion ? CharacterServiceResult.VersionConflict
            : CharacterServiceResult.InvalidRequest;
        QueueEquipmentResponse(player, request, result);
        if (result != CharacterServiceResult.None)
        {
            return;
        }

        // 장비가 바뀌면 능력치 합계도 바뀐다. 시전자에게 새 능력치를, 같은 맵에는 외형을 알린다.
        ShowEconomy(player, inventory: false, appearance: true);

        var save = player.CreateEquipmentSave(request);
        CharacterServiceResponse<EquipmentStateData>? response = null;
        EnqueueEconomy(new EconomyJob
        {
            Id = request.CommandId,
            Player = player,
            Optimistic = true,
            Kind = EconomyRollbackKind.Equipment,
            CommandId = request.CommandId,
            Send = finish => _dbWorker.ChangeEquipment(save, result =>
            {
                response = result;
                finish(Outcome(result.Result, result.Data is not null, UnknownCharacterResult(result.Result)), result.Result);
            }),
            Succeeded = () => AdoptCommittedInventory(player, response!.Data!),
        });
    }

    private void QueueEquipmentResponse(PlayerState player, ChangeEquipmentRequest request, CharacterServiceResult result)
        => QueuePublic(player, new ChangeEquipmentResponse
        {
            Result = (short)result,
            CommandId = request.CommandId,
            State = player.Equipment,
        }, PacketId.ChangeEquipmentResponse);

    /// <summary>
    /// DB가 알려 온 가방이 확인된 상태와 다르면 DB를 따르고 고친 값을 보낸다. 이 캐릭터의 요청은 한 번에 하나씩 나가므로
    /// 방금 끝난 요청의 응답은 확인된 상태와 같아야 한다. 다르다면 어딘가에서 어긋난 것이다.
    /// </summary>
    private void AdoptCommittedInventory(PlayerState player, EquipmentStateData committed)
    {
        if (player.ConfirmedInventoryMatches(committed))
        {
            return;
        }

        _logger.LogWarning("Inventory in DB differs from memory; following DB. Character={CharacterId}", player.Admission.CharacterId);
        DropInvalid(player, player.ResetConfirmedInventory(committed, Rules));
        ShowEconomy(player, appearance: true);
    }

    /// <summary>DB가 알려 온 골드가 확인된 상태와 다르면 DB를 따르고 고친 값을 보낸다.</summary>
    private void AdoptCommittedGold(PlayerState player, long gold)
    {
        if (!player.AdoptConfirmedGold(gold, Rules, out var invalid))
        {
            return;
        }

        _logger.LogWarning("Gold in DB differs from memory; following DB. Character={CharacterId} Gold={Gold}",
            player.Admission.CharacterId, gold);
        DropInvalid(player, invalid);
        ShowEconomy(player, inventory: false);
    }

    private static bool CanUseService(PlayerState player, int serviceId, bool quests)
        => !player.Dead && !player.Transferring && MapCatalog.TryGet(player.MapId, out var map)
            && map.Services.Any(service => service.Id == serviceId && service.GivesQuests == quests && service.InRange(player.X, player.Y));

    private void Shop(string admissionId, PlayerState player, ShopCommandRequest request)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || !Enum.IsDefined((ShopCommand)request.Command)
            || request.Quantity is < 1 or > 100 || !CanUseService(player, request.ServiceId, false))
        {
            QueueShopResponse(player, request, EconomyResult.InvalidRequest);
            return;
        }

        if ((ShopCommand)request.Command == ShopCommand.List)
        {
            ListShop(admissionId, player, request);
            return;
        }

        if (!player.RememberCommand(request.CommandId))
        {
            QueueShopResponse(player, request, EconomyResult.None);
            return;
        }

        // 사고팔기는 메모리에 먼저 반영하고 바로 응답한다. DB에는 경제 요청 줄로 보낸다.
        var result = BeginShopCommand(player, request, out var newItemIds);
        QueueShopResponse(player, request, result);
        if (result != EconomyResult.None)
        {
            return;
        }

        ShowEconomy(player);
        var command = new ShopCommandRequestData
        {
            WorldId = _options.WorldId,
            CommandId = request.CommandId,
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            Command = request.Command,
            ItemCode = request.ItemCode,
            CharacterItemId = request.CharacterItemId,
            Quantity = request.Quantity,
            ServiceId = request.ServiceId,
            NewItemIds = newItemIds,
        };
        CharacterServiceResponse<ShopResultData>? response = null;
        EnqueueEconomy(new EconomyJob
        {
            Id = request.CommandId,
            Player = player,
            Optimistic = true,
            Kind = EconomyRollbackKind.Shop,
            CommandId = request.CommandId,
            Send = finish => _dbWorker.Shop(command, shopped =>
            {
                response = shopped;
                finish(Outcome(shopped.Result, shopped.Data is not null, shopped.Result == (int)EconomyResult.Unavailable), shopped.Result);
            }),
            Succeeded = () => AdoptCommittedGold(player, response!.Data!.Gold),
        });
    }

    /// <summary>
    /// 상점 매매를 메모리에 먼저 반영한다. 성립하지 않으면 DBWorker가 같은 경우에 돌려주는 번호(EconomyRepository.BuyAsync·SellAsync)를 돌려준다.
    /// 구매는 새 칸에 붙일 번호를 미리 받은 구간에서 꺼낸다.
    /// </summary>
    private EconomyResult BeginShopCommand(PlayerState player, ShopCommandRequest request, out List<long> newItemIds)
    {
        newItemIds = [];
        var state = player.VisibleEconomy;
        if ((ShopCommand)request.Command == ShopCommand.Sell)
        {
            var item = state.Item(request.CharacterItemId);
            return request.CharacterItemId <= 0 ? EconomyResult.InvalidRequest
                : state.IsEquipped(request.CharacterItemId) ? EconomyResult.Equipped
                : item is null ? EconomyResult.NotFound
                : !_items.TryGet(item.Code, out var sold) || !sold.Tradable ? EconomyResult.NotTradable
                : player.TryBeginEconomy(request.CommandId, new ShopSale(request.CharacterItemId), Rules) ? EconomyResult.None
                : EconomyResult.GoldLimit;
        }

        if (TownService.Find(request.ServiceId)?.Stock.Contains(request.ItemCode) != true)
        {
            return EconomyResult.NotTradable;
        }

        if (!_items.TryGet(request.ItemCode, out var master))
        {
            return EconomyResult.NotFound;
        }

        var slots = ShopPrice.Slots(request.Quantity, master.MaxStack);
        if (master.Price <= 0 || !master.Tradable)
        {
            return EconomyResult.NotTradable;
        }

        if (state.Gold < ShopPrice.BuyCost(master.Price, request.Quantity))
        {
            return EconomyResult.NotEnoughGold;
        }

        if (state.Items.Count + slots > _items.InventoryCapacity)
        {
            return EconomyResult.InventoryFull;
        }

        var taken = _itemIds.TryTake(slots, out var ids);
        RefillItemIdsIfLow();
        if (!taken)
        {
            _logger.LogError("Item id pool is empty; a purchase was refused. Character={CharacterId}", player.Admission.CharacterId);
            return EconomyResult.Unavailable;
        }

        newItemIds = [.. ids];
        return player.TryBeginEconomy(request.CommandId, new ShopPurchase(request.ItemCode, request.Quantity, newItemIds), Rules)
            ? EconomyResult.None
            : EconomyResult.InvalidRequest;
    }

    /// <summary>상점 목록은 상태를 바꾸지 않으므로 줄을 서지 않고 바로 DB에 묻는다.</summary>
    private void ListShop(string admissionId, PlayerState player, ShopCommandRequest request)
    {
        var command = new ShopCommandRequestData
        {
            WorldId = _options.WorldId,
            CommandId = request.CommandId,
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            Command = request.Command,
            ServiceId = request.ServiceId,
        };
        _dbWorker.Shop(command, result =>
        {
            if (IsCurrent(admissionId, player))
            {
                QueueShopResponse(player, request, (EconomyResult)result.Result, result.Data?.Entries ?? []);
            }
        });
    }

    private void QueueShopResponse(PlayerState player, ShopCommandRequest request, EconomyResult result, ShopEntry[]? entries = null)
        => QueuePublic(player, new ShopCommandResponse
        {
            Result = (short)result,
            CommandId = request.CommandId,
            Gold = player.Gold,
            Command = request.Command,
            ServiceId = request.ServiceId,
            Entries = entries ?? [],
        }, PacketId.ShopCommandResponse);

    private void MailList(string admissionId, PlayerState player)
    {
        var request = new MailListRequestData { WorldId = _options.WorldId, CharacterId = player.Admission.CharacterId };
        _dbWorker.MailList(request, result =>
        {
            if (!IsCurrent(admissionId, player))
            {
                return;
            }

            QueuePublic(player, new MailListResponse
            {
                Result = (short)result.Result,
                Mails = result.Data is null ? [] : [.. result.Data.Mails.Select(mail => new MailEntry
                {
                    MailId = mail.MailId,
                    SenderName = mail.SenderName,
                    Title = mail.Title,
                    Body = mail.Body,
                    ItemCode = mail.ItemCode,
                    ItemQuantity = mail.ItemQuantity,
                    Gold = mail.Gold,
                    SentAtUnixMs = mail.SentAtUnixMs,
                    ExpiresAtUnixMs = mail.ExpiresAtUnixMs,
                })],
            }, PacketId.MailListResponse);
        });
    }

    /// <summary>
    /// 우편 수령. 받기 버튼을 누르고 결과를 기다리는 흐름이라 지연이 플레이를 막지 않으므로, 지금처럼 DB가 먼저 바꾼다.
    /// 다만 경제 요청 줄에는 선다 — 받은 뒤 가방을 다시 읽어 확인된 상태로 삼는데, 같은 일감 안에서 읽어야 그 사이에 다른 요청이 끼지 않는다.
    /// </summary>
    private void MailClaim(string admissionId, PlayerState player, MailClaimRequest request)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || request.MailId <= 0)
        {
            QueueMailClaimResponse(admissionId, player, request, EconomyResult.InvalidRequest);
            return;
        }

        var claim = new MailClaimRequestData
        {
            WorldId = _options.WorldId,
            CommandId = request.CommandId,
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            MailId = request.MailId,
        };
        CharacterServiceResponse<EquipmentStateData>? loaded = null;
        EnqueueEconomy(new EconomyJob
        {
            Id = request.CommandId,
            Player = player,
            Send = finish => _dbWorker.MailClaim(claim, claimed =>
            {
                if (claimed.Result != 0)
                {
                    finish(claimed.Result == (int)EconomyResult.Unavailable ? JobOutcome.Unknown : JobOutcome.Rejected, claimed.Result);
                    return;
                }

                _dbWorker.LoadEquipment(_options.WorldId, player.Admission.CharacterId, equipment =>
                {
                    loaded = equipment;
                    finish(JobOutcome.Succeeded, 0);
                });
            }),
            Succeeded = () =>
            {
                ResetInventoryOrResync(player, loaded);
                QueueMailClaimResponse(admissionId, player, request, EconomyResult.None);
                ShowEconomy(player);
            },
            Rejected = result => QueueMailClaimResponse(admissionId, player, request, (EconomyResult)result),
        });
    }

    private void QueueMailClaimResponse(string admissionId, PlayerState player, MailClaimRequest request, EconomyResult result)
    {
        if (IsCurrent(admissionId, player))
        {
            QueuePublic(player, new MailClaimResponse
            {
                Result = (short)result,
                CommandId = request.CommandId,
                MailId = request.MailId,
                Gold = player.Gold,
            }, PacketId.MailClaimResponse);
        }
    }

    /// <summary>DB가 먼저 바꾼 뒤 다시 읽은 가방을 확인된 상태로 삼는다. 읽지 못했으면 줄의 다음 차례에 다시 읽는다.</summary>
    private void ResetInventoryOrResync(PlayerState player, CharacterServiceResponse<EquipmentStateData>? loaded)
    {
        if (loaded is { Result: 0, Data: not null })
        {
            DropInvalid(player, player.ResetConfirmedInventory(loaded.Data, Rules));
        }
        else
        {
            EnqueueInventoryResync(player);
        }
    }

    private void Quest(string admissionId, PlayerState player, QuestCommandRequest request)
    {
        if (!Enum.IsDefined((QuestCommand)request.Command))
        {
            QueueQuestInvalid(player, request);
            return;
        }

        if ((QuestCommand)request.Command == QuestCommand.List)
        {
            var listRequest = new QuestListRequestData { WorldId = _options.WorldId, CharacterId = player.Admission.CharacterId };
            _dbWorker.QuestList(listRequest, list =>
            {
                if (IsCurrent(admissionId, player))
                {
                    QueuePublic(player, BuildQuestList(list), PacketId.QuestListResponse);
                }
            });
            return;
        }

        if (!CanUseService(player, request.ServiceId, true))
        {
            QueueQuestInvalid(player, request);
            return;
        }

        var command = new QuestCommandRequestData
        {
            WorldId = _options.WorldId,
            CommandId = request.CommandId,
            CharacterId = player.Admission.CharacterId,
            OwnerId = player.OwnerId,
            OwnerEpoch = player.OwnerEpoch,
            Command = request.Command,
            QuestId = request.QuestId,
        };

        // 수락은 골드·가방·경험치를 건드리지 않으므로 줄을 서지 않는다.
        if ((QuestCommand)request.Command == QuestCommand.Accept)
        {
            _dbWorker.QuestAccept(command, result =>
            {
                if (IsCurrent(admissionId, player))
                {
                    QueueQuestResponse(player, request, result.Result, result.Data);
                }
            });
            return;
        }

        CompleteQuest(admissionId, player, request, command);
    }

    /// <summary>
    /// 퀘스트 완료 보상. NPC 앞에서 결과 창을 기다리는 흐름이라 우편처럼 DB가 먼저 바꾸고, 경제 요청 줄에 선다.
    /// 경험치는 받은 양(<see cref="QuestCommandResultData.ExpGained"/>)을 더한다 — 응답의 절대값에는 다른 캐릭터의 처치로 받은 파티 경험치가
    /// 섞여 있을 수 있다. 골드는 이 캐릭터의 요청만 바꾸므로 응답 값을 그대로 확인된 상태로 삼는다.
    /// </summary>
    private void CompleteQuest(string admissionId, PlayerState player, QuestCommandRequest request, QuestCommandRequestData command)
    {
        CharacterServiceResponse<QuestCommandResultData>? completed = null;
        CharacterServiceResponse<EquipmentStateData>? loaded = null;
        EnqueueEconomy(new EconomyJob
        {
            Id = request.CommandId,
            Player = player,
            Send = finish => _dbWorker.QuestComplete(command, result =>
            {
                completed = result;
                if (result.Result != 0 || result.Data is null)
                {
                    finish(result.Result == (int)QuestResult.Unavailable ? JobOutcome.Unknown : JobOutcome.Rejected, result.Result);
                    return;
                }

                if (result.Data.RewardItemCode <= 0)
                {
                    finish(JobOutcome.Succeeded, 0);
                    return;
                }

                _dbWorker.LoadEquipment(_options.WorldId, player.Admission.CharacterId, equipment =>
                {
                    loaded = equipment;
                    finish(JobOutcome.Succeeded, 0);
                });
            }),
            Succeeded = () =>
            {
                var data = completed!.Data!;
                DropInvalid(player, player.ConfirmExpGain(data.ExpGained, data.LearnedSkillIds, Rules));
                player.AdoptConfirmedGold(data.Gold, Rules, out var invalid);
                DropInvalid(player, invalid);
                if (data.RewardItemCode > 0)
                {
                    ResetInventoryOrResync(player, loaded);
                }

                if (IsCurrent(admissionId, player))
                {
                    ShowEconomy(player, inventory: data.RewardItemCode > 0, skills: true);
                    QueueQuestResponse(player, request, 0, data);
                }
            },
            Rejected = result =>
            {
                if (IsCurrent(admissionId, player))
                {
                    QueueQuestResponse(player, request, result, completed?.Data);
                }
            },
        });
    }

    private void QueueQuestInvalid(PlayerState player, QuestCommandRequest request)
        => QueuePublic(player, new QuestCommandResponse
        {
            Result = (short)QuestResult.InvalidRequest,
            CommandId = request.CommandId,
        }, PacketId.QuestCommandResponse);

    private void QueueQuestResponse(PlayerState player, QuestCommandRequest request, int result, QuestCommandResultData? data)
        => QueuePublic(player, new QuestCommandResponse
        {
            Result = (short)result,
            CommandId = request.CommandId,
            QuestId = request.QuestId,
            Status = data?.Status ?? 0,
            Progress = data?.Progress ?? 0,
        }, PacketId.QuestCommandResponse);

    private static QuestListResponse BuildQuestList(CharacterServiceResponse<QuestListData> list)
    {
        if (list.Result != 0 || list.Data is null)
        {
            return new QuestListResponse { Result = (short)list.Result };
        }

        var progress = list.Data.Progress.ToDictionary(entry => entry.QuestId);
        return new QuestListResponse
        {
            Result = 0,
            Quests = [.. list.Data.Quests.Select(quest => new QuestEntry
            {
                QuestId = quest.QuestId,
                Name = quest.Name,
                TargetId = quest.TargetId,
                TargetCount = quest.TargetCount,
                RequiredLevel = quest.RequiredLevel,
                RewardExp = quest.RewardExp,
                RewardGold = quest.RewardGold,
                RewardItemCode = quest.RewardItemCode,
                RewardItemName = quest.RewardItemName,
                RewardItemType = quest.RewardItemType,
                RewardItemImage = quest.RewardItemImage,
                Progress = progress.TryGetValue(quest.QuestId, out var current) ? current.Progress : 0,
                // -1 은 "아직 수락하지 않음"이다. 진행도 행이 없다는 것과 같은 뜻이다.
                Status = progress.TryGetValue(quest.QuestId, out var status) ? status.Status : -1,
            })],
        };
    }
}

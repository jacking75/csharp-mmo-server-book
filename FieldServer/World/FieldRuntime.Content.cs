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
    private void DiscardItem(string admissionId, PlayerState player, DiscardItemRequest request, long routeEpoch)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || request.CharacterItemId <= 0)
        {
            QueuePublic(player, new DiscardItemResponse
            {
                Result = (short)CharacterServiceResult.InvalidRequest,
                CommandId = request.CommandId,
                State = player.Equipment,
            }, PacketId.DiscardItemResponse);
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
        _dbWorker.DiscardItem(discard, result => ReloadEquipmentIf(result.Result == 0, player, equipment =>
        {
            if (!IsCurrent(admissionId, player) || player.RouteEpoch != routeEpoch)
            {
                return;
            }

            if (equipment is { Result: 0, Data: not null })
            {
                player.ChangeEquipment(equipment.Data);
            }

            QueuePublic(player, new DiscardItemResponse
            {
                Result = (short)result.Result,
                CommandId = request.CommandId,
                State = player.Equipment,
            }, PacketId.DiscardItemResponse);
        }));
    }

    /// <summary>
    /// 바뀌었을 때만 인벤토리를 DB에서 다시 읽고, 결과를 들고 <paramref name="next"/>로 이어 간다. 읽지 않았으면 null을 넘긴다.
    /// 실패한 요청까지 다시 읽으면 DB 왕복이 두 배가 된다.
    /// </summary>
    private void ReloadEquipmentIf(bool changed, PlayerState player, Action<CharacterServiceResponse<EquipmentStateData>?> next)
    {
        if (changed)
        {
            _dbWorker.LoadEquipment(_options.WorldId, player.Admission.CharacterId, equipment => next(equipment));
        }
        else
        {
            next(null);
        }
    }

    /// <summary>다시 읽은 인벤토리를 메모리에 반영하고 클라이언트에 보낸다. 읽지 못했으면 그대로 둔다(추측해서 고치지 않는다).</summary>
    private void ShowReloadedEquipment(PlayerState player, CharacterServiceResponse<EquipmentStateData>? equipment)
    {
        if (equipment is not { Result: 0, Data: not null })
        {
            return;
        }

        player.ChangeEquipment(equipment.Data);
        QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
    }

    private void ChangeEquipment(string admissionId, PlayerState player, ChangeEquipmentRequest request, long routeEpoch)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || !Enum.IsDefined((EquipmentSlotCode)request.Slot))
        {
            QueuePublic(player, new ChangeEquipmentResponse
            {
                Result = (short)CharacterServiceResult.InvalidRequest,
                CommandId = request.CommandId,
                State = player.Equipment,
            }, PacketId.ChangeEquipmentResponse);
            return;
        }

        _dbWorker.ChangeEquipment(player.CreateEquipmentSave(request), result =>
        {
            if (!IsCurrent(admissionId, player) || player.RouteEpoch != routeEpoch)
            {
                return;
            }

            if (result.Result == 0 && result.Data is not null)
            {
                player.ChangeEquipment(result.Data);
            }

            QueuePublic(player, new ChangeEquipmentResponse
            {
                Result = (short)result.Result,
                CommandId = request.CommandId,
                State = player.Equipment,
            }, PacketId.ChangeEquipmentResponse);

            if (result.Result != 0)
            {
                return;
            }

            // 장비가 바뀌면 능력치 합계도 바뀐다. 시전자에게 새 능력치를, 같은 맵에는 외형을 알린다.
            QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            foreach (var viewer in ViewersOf(player))
            {
                QueuePublic(viewer, new AppearanceChanged
                {
                    CharacterId = player.Admission.CharacterId,
                    Appearance = player.Appearance,
                }, PacketId.AppearanceChanged);
            }
        });
    }

    private static bool CanUseService(PlayerState player, int serviceId, bool quests)
        => !player.Dead && !player.Transferring && MapCatalog.TryGet(player.MapId, out var map)
            && map.Services.Any(service => service.Id == serviceId && service.GivesQuests == quests && service.InRange(player.X, player.Y));

    private void Shop(string admissionId, PlayerState player, ShopCommandRequest request)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || !Enum.IsDefined((ShopCommand)request.Command)
            || request.Quantity is < 1 or > 100 || !CanUseService(player, request.ServiceId, false))
        {
            QueuePublic(player, new ShopCommandResponse
            {
                Result = (short)EconomyResult.InvalidRequest,
                CommandId = request.CommandId,
                Command = request.Command,
                ServiceId = request.ServiceId,
            }, PacketId.ShopCommandResponse);
            return;
        }

        var changesInventory = (ShopCommand)request.Command != ShopCommand.List;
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
        };
        _dbWorker.Shop(command, result => ReloadEquipmentIf(result.Result == 0 && changesInventory, player, equipment =>
        {
            if (!IsCurrent(admissionId, player))
            {
                return;
            }

            if (result.Result == 0 && result.Data is not null && changesInventory)
            {
                player.SetGold(result.Data.Gold);
            }

            ShowReloadedEquipment(player, equipment);
            QueuePublic(player, new ShopCommandResponse
            {
                Result = (short)result.Result,
                CommandId = request.CommandId,
                Gold = player.Gold,
                Command = request.Command,
                ServiceId = request.ServiceId,
                Entries = result.Data?.Entries ?? [],
            }, PacketId.ShopCommandResponse);

            if (result.Result == 0)
            {
                QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            }
        }));
    }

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

    private void MailClaim(string admissionId, PlayerState player, MailClaimRequest request)
    {
        if (!Guid.TryParseExact(request.CommandId, "N", out _) || request.MailId <= 0)
        {
            QueuePublic(player, new MailClaimResponse
            {
                Result = (short)EconomyResult.InvalidRequest,
                CommandId = request.CommandId,
                MailId = request.MailId,
            }, PacketId.MailClaimResponse);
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
        _dbWorker.MailClaim(claim, result => ReloadEquipmentIf(result.Result == 0, player, equipment =>
        {
            if (!IsCurrent(admissionId, player))
            {
                return;
            }

            if (result.Result == 0 && result.Data is not null)
            {
                player.SetGold(result.Data.Gold);
            }

            ShowReloadedEquipment(player, equipment);
            QueuePublic(player, new MailClaimResponse
            {
                Result = (short)result.Result,
                CommandId = request.CommandId,
                MailId = request.MailId,
                Gold = player.Gold,
            }, PacketId.MailClaimResponse);

            if (result.Result == 0)
            {
                QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            }
        }));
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
        Action<CharacterServiceResponse<QuestCommandResultData>> finish =
            result => FinishQuestCommand(admissionId, player, request, result);

        if ((QuestCommand)request.Command == QuestCommand.Accept)
        {
            _dbWorker.QuestAccept(command, finish);
        }
        else
        {
            _dbWorker.QuestComplete(command, finish);
        }
    }

    private void QueueQuestInvalid(PlayerState player, QuestCommandRequest request)
        => QueuePublic(player, new QuestCommandResponse
        {
            Result = (short)QuestResult.InvalidRequest,
            CommandId = request.CommandId,
        }, PacketId.QuestCommandResponse);

    private void FinishQuestCommand(
        string admissionId, PlayerState player, QuestCommandRequest request, CharacterServiceResponse<QuestCommandResultData> result)
    {
        // 완료 보상은 경험치·골드·아이템을 함께 준다. 바뀐 것을 그 자리에서 다시 읽어 보낸다.
        var rewarded = result.Result == 0 && (QuestCommand)request.Command == QuestCommand.Complete;
        ReloadEquipmentIf(rewarded && result.Data?.RewardItemCode > 0, player, equipment =>
        {
            if (!IsCurrent(admissionId, player))
            {
                return;
            }

            if (rewarded && result.Data is not null)
            {
                player.ApplyReward(new CombatRewardData
                {
                    Level = result.Data.Level,
                    Exp = result.Data.Exp,
                    Gold = result.Data.Gold,
                    LearnedSkillIds = result.Data.LearnedSkillIds,
                });
                QueueSkillList(player);
                ShowReloadedEquipment(player, equipment);
                QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            }

            QueuePublic(player, new QuestCommandResponse
            {
                Result = (short)result.Result,
                CommandId = request.CommandId,
                QuestId = request.QuestId,
                Status = result.Data?.Status ?? 0,
                Progress = result.Data?.Progress ?? 0,
            }, PacketId.QuestCommandResponse);
        });
    }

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

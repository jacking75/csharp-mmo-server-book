using DBWorkerServer;
using SharedPersistence;
using SharedProtocol;

// ?λ퉬: 蹂寃?紐낅졊??硫깅벑 ?ъ깮怨? 踰꾩쟾쨌二쇱씤쨌?щ’쨌?뚯쑀쨌?덈꺼 ?쒗븳 嫄곗젅.
internal static partial class DatabaseContractVerification
{
    private static async Task VerifyEquipmentContractAsync(CharacterRepository repository, IRelationalConnectionFactory factory,
        IDatabaseDialect dialect, long characterId, string owner, long ownerEpoch)
    {
        var loaded = await repository.LoadEquipmentAsync(
            new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, CancellationToken.None);
        Require(loaded.Result == 0 && loaded.Data is { Items.Length: 21, Equipped.Length: 7 }
                && loaded.Data.Appearance.Weapon == 1,
            "seed data: equipment load/default contract failed.");

        var equipment = loaded.Data!;
        var weaponSlot = equipment.Equipped.Single(value => value.Slot == (byte)EquipmentSlotCode.Weapon);
        var mageWeapon = equipment.Items.Single(value => value.Slot == (byte)EquipmentSlotCode.Weapon && value.ResourceVariant == 2);
        var command = new EquipmentSaveRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            CommandId = Guid.NewGuid().ToString("N"),
            OwnerId = owner,
            OwnerEpoch = ownerEpoch,
            Slot = (byte)EquipmentSlotCode.Weapon,
            CharacterItemId = mageWeapon.CharacterItemId,
            ExpectedVersion = weaponSlot.Version,
        };
        await VerifyEquipmentReplayAsync(repository, command);
        await VerifyEquipmentRejectionsAsync(repository, equipment, command, weaponSlot, mageWeapon);
        await VerifyEquipmentLevelLimitAsync(repository, factory, dialect, equipment, command);

        var restored = await repository.LoadEquipmentAsync(
            new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, CancellationToken.None);
        Require(restored.Result == 0 && restored.Data?.Appearance.Weapon == 2, "seed data: equipment change was not restored.");
    }

    private static async Task VerifyEquipmentReplayAsync(CharacterRepository repository, EquipmentSaveRequest command)
    {
        var concurrent = await Task.WhenAll(repository.ChangeEquipmentAsync(command, CancellationToken.None),
            repository.ChangeEquipmentAsync(command, CancellationToken.None));
        var replayedOnce = concurrent.All(value => value.Result == 0 && value.Data?.Appearance.Weapon == 2)
            && concurrent.Select(value => value.Data!.Equipped.Single(slot => slot.Slot == command.Slot).Version).Distinct().Count() == 1;
        var replayResults = string.Join(',', concurrent.Select(value =>
            $"{value.Result}:{value.Data?.Appearance.Weapon}:"
            + $"{value.Data?.Equipped.SingleOrDefault(slot => slot.Slot == command.Slot)?.Version}"));
        Require(replayedOnce, $"idempotency: equipment command replay was not idempotent: {replayResults}");

        var replay = await repository.ChangeEquipmentAsync(command, CancellationToken.None);
        Require(replay.Result == 0 && replay.Data?.Appearance.Weapon == 2, "idempotency: equipment replay changed its result.");

        var conflict = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = command.WorldId, CharacterId = command.CharacterId, CommandId = command.CommandId,
            OwnerId = command.OwnerId, OwnerEpoch = command.OwnerEpoch, Slot = command.Slot,
            CharacterItemId = 0, ExpectedVersion = command.ExpectedVersion,
        }, CancellationToken.None);
        Require(conflict.Result == (int)CharacterServiceResult.RequestConflict, "idempotency: equipment payload conflict was accepted.");
    }

    private static async Task VerifyEquipmentRejectionsAsync(CharacterRepository repository, EquipmentStateData equipment,
        EquipmentSaveRequest command, EquipmentSlotData weaponSlot, EquipmentItemData mageWeapon)
    {
        var characterId = command.CharacterId;
        var owner = command.OwnerId;
        var ownerEpoch = command.OwnerEpoch;

        var stale = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), OwnerId = owner,
            OwnerEpoch = ownerEpoch, Slot = command.Slot, CharacterItemId = 0, ExpectedVersion = weaponSlot.Version,
        }, CancellationToken.None);
        Require(stale.Result == (int)CharacterServiceResult.VersionConflict, "writer lease: stale equipment version was accepted.");

        var wrongOwner = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), OwnerId = "wrong-owner",
            OwnerEpoch = ownerEpoch, Slot = command.Slot, CharacterItemId = 0, ExpectedVersion = weaponSlot.Version + 1,
        }, CancellationToken.None);
        Require(wrongOwner.Result == (int)CharacterServiceResult.OwnershipMismatch, "writer lease: equipment owner mismatch was accepted.");

        var wrongSlot = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), OwnerId = owner,
            OwnerEpoch = ownerEpoch, Slot = (byte)EquipmentSlotCode.Hat, CharacterItemId = mageWeapon.CharacterItemId,
            ExpectedVersion = equipment.Equipped.Single(value => value.Slot == (byte)EquipmentSlotCode.Hat).Version,
        }, CancellationToken.None);
        Require(wrongSlot.Result == (int)CharacterServiceResult.InvalidRequest, "constraint: equipment slot mismatch was accepted.");

        var hatSlot = equipment.Equipped.Single(value => value.Slot == (byte)EquipmentSlotCode.Hat);
        var unowned = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), OwnerId = owner,
            OwnerEpoch = ownerEpoch, Slot = (byte)EquipmentSlotCode.Hat, CharacterItemId = long.MaxValue,
            ExpectedVersion = hatSlot.Version,
        }, CancellationToken.None);
        Require(unowned.Result == (int)CharacterServiceResult.InvalidRequest, "constraint: unowned equipment item was accepted.");
    }

    private static async Task VerifyEquipmentLevelLimitAsync(CharacterRepository repository, IRelationalConnectionFactory factory,
        IDatabaseDialect dialect, EquipmentStateData equipment, EquipmentSaveRequest command)
    {
        var characterId = command.CharacterId;
        var hatSlot = equipment.Equipped.Single(value => value.Slot == (byte)EquipmentSlotCode.Hat);
        var alternateHat = equipment.Items.First(value => value.Slot == (byte)EquipmentSlotCode.Hat
            && value.CharacterItemId != hatSlot.CharacterItemId);
        await SetCharacterLevelAsync(factory, dialect, characterId, 0);

        var levelLimited = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), OwnerId = command.OwnerId,
            OwnerEpoch = command.OwnerEpoch, Slot = (byte)EquipmentSlotCode.Hat, CharacterItemId = alternateHat.CharacterItemId,
            ExpectedVersion = hatSlot.Version,
        }, CancellationToken.None);
        Require(levelLimited.Result == (int)CharacterServiceResult.InvalidRequest, "constraint: equipment level limit was ignored.");

        await SetCharacterLevelAsync(factory, dialect, characterId, 1);
    }

    private static async Task SetCharacterLevelAsync(IRelationalConnectionFactory factory, IDatabaseDialect dialect, long characterId,
        int level)
    {
        await using var connection = await factory.OpenAsync("Game1");
        await ExecuteAsync(connection,
            $"UPDATE {dialect.QuoteIdentifier("Character")} SET {dialect.QuoteIdentifier("Level")}={level}"
            + $" WHERE {dialect.QuoteIdentifier("CharacterId")}=@id",
            ("@id", characterId));
    }
}

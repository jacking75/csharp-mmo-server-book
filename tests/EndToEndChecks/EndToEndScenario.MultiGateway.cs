using System.Text.Json;
using SharedProtocol;
using static GatewayEntry;
using static JsonResponse;

// 여러 Gateway: 서로 다른 Gateway 에 붙은 두 사람이 서로를 보고, 장비 외형 변경이 건너가고, 재접속 뒤에도 남는다.
sealed partial class EndToEndScenario
{
    private async Task VerifyMultiGatewaySnapshotsAndNpcAsync(long firstCharacterId)
    {
        var secondSuffix = Guid.NewGuid().ToString("N")[..6];
        var secondEmail = $"e2e{secondSuffix}@example.com";
        var secondNickname = $"P{secondSuffix}";
        await RequireSuccessAsync("Create second account",
            await PostAsync("CreateAccount", new { email = secondEmail, password = Password }));
        var secondLogin = await RequireSuccessAsync("Login second account",
            await PostAsync("Login", new { email = secondEmail, password = Password, clientVersion = ClientBuild.Version }));
        var secondAccountId = ReadInt64(secondLogin, "accountId");
        var secondAuthToken = ReadString(secondLogin, "authToken");

        var secondDefaults = await RequireSuccessAsync("CharacterCreationDefaults second account",
            await PostAsync("CharacterCreationDefaults", new { accountId = secondAccountId, authToken = secondAuthToken }));
        var secondCreateInfo = CharacterCreateInfo.FromDefaults(secondDefaults.GetProperty("defaults"), secondNickname,
            CharacterBodyType.Female, CharacterClassCode.Mage);
        await RequireSuccessAsync("Create second world 1 character", await PostAsync("CreateCharacter",
            new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1, createCharacterInfo = secondCreateInfo }));
        var secondCharacters = await RequireSuccessAsync("CharacterList second account",
            await PostAsync("CharacterList", new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1 }));
        var secondCharacterId = FindCharacterId(secondCharacters, secondNickname);
        await VerifyAccountBoundaryAsync(secondAccountId, secondAuthToken, secondNickname);

        var firstEnter = await EnterWorldOneAsync("EnterField first multi-Gateway player");
        var secondEnter = await RequireSuccessAsync("EnterField second multi-Gateway player", await PostAsync("EnterField",
            new { accountId = secondAccountId, authToken = secondAuthToken, worldId = 1, nickName = secondNickname }));
        await using var first = await OpenPrimaryGatewayAsync(firstEnter);
        await using var second = await OpenGatewayEntryAsync(GatewayHost, SecondaryGatewayPort, secondAccountId,
            ReadString(secondEnter, "enterFieldToken"), 1, 1);

        await VerifyRemoteAppearanceIdentityAsync(first, second, firstCharacterId, secondCharacterId);
        var replacement = await VerifyEquipmentChangeReachesOtherGatewayAsync(first, second, firstCharacterId);
        await Task.WhenAll(first.LeaveAsync(), second.LeaveAsync());

        await VerifyEquipmentRestoredAfterReconnectAsync(firstCharacterId, replacement);
    }

    private static async Task VerifyRemoteAppearanceIdentityAsync(GatewaySession first, GatewaySession second,
        long firstCharacterId, long secondCharacterId)
    {
        var expectedPlayers = new[] { firstCharacterId, secondCharacterId };
        var snapshots = await Task.WhenAll(
            first.WaitForSnapshotAsync(expectedPlayers, requireNpc: true),
            second.WaitForSnapshotAsync(expectedPlayers, requireNpc: true));
        if (snapshots.Any(snapshot => snapshot.MapId != 1))
        {
            throw new InvalidOperationException("Multi-Gateway clients did not receive the expected vision state.");
        }

        var firstAppearance = snapshots[0].Players.Single(player => player.CharacterId == firstCharacterId).Appearance;
        var secondAppearance = snapshots[1].Players.Single(player => player.CharacterId == secondCharacterId).Appearance;
        if (firstAppearance.BodyType != (byte)CharacterBodyType.Female || firstAppearance.ClassCode != (byte)CharacterClassCode.Archer
            || secondAppearance.BodyType != (byte)CharacterBodyType.Female || secondAppearance.ClassCode != (byte)CharacterClassCode.Mage)
        {
            throw new InvalidOperationException("Entity enter did not preserve server character appearance identity.");
        }
    }

    /// <summary>첫 사람이 무기를 바꾸면 다른 Gateway 의 둘째 사람에게 같은 버전의 외형이 도착한다. 바꿔 낀 아이템을 돌려준다.</summary>
    private static async Task<EquipmentItemData> VerifyEquipmentChangeReachesOtherGatewayAsync(GatewaySession first, GatewaySession second,
        long firstCharacterId)
    {
        var inventory = await first.RequestEquipmentAsync();
        if (inventory.Items.Length != 21 || inventory.Equipped.Length != 7)
        {
            throw new InvalidOperationException("Server equipment inventory did not contain the expected starter equipment.");
        }

        var weaponSlot = inventory.Equipped.Single(slot => slot.Slot == (byte)EquipmentSlotCode.Weapon);
        var replacement = inventory.Items.Single(item => item.Slot == (byte)EquipmentSlotCode.Weapon
            && item.CharacterItemId != weaponSlot.CharacterItemId && item.ResourceVariant == 2);
        var commandId = Guid.NewGuid().ToString("N");
        var changed = await first.ChangeEquipmentAsync(commandId, EquipmentSlotCode.Weapon,
            replacement.CharacterItemId, weaponSlot.Version);
        var changedWeapon = changed.Equipped.Single(slot => slot.Slot == (byte)EquipmentSlotCode.Weapon);
        if (changedWeapon.CharacterItemId != replacement.CharacterItemId || changedWeapon.Version != weaponSlot.Version + 1
            || changed.Appearance.Weapon != replacement.ResourceVariant)
        {
            throw new InvalidOperationException("Equipment change response did not contain the committed weapon appearance.");
        }

        var observed = await second.WaitForAppearanceAsync(firstCharacterId, replacement.ResourceVariant);
        if (observed.Version != changed.Appearance.Version)
        {
            throw new InvalidOperationException("Remote appearance version did not match the committed equipment state.");
        }

        return replacement;
    }

    private async Task VerifyEquipmentRestoredAfterReconnectAsync(long firstCharacterId, EquipmentItemData replacement)
    {
        var reenter = await EnterWorldOneAsync("EnterField after equipment change");
        await using var reconnected = await OpenPrimaryGatewayAsync(reenter);
        var restoredSnapshot = await reconnected.WaitForSnapshotAsync([firstCharacterId], requireNpc: true);
        var restoredAppearance = restoredSnapshot.Players.Single(player => player.CharacterId == firstCharacterId).Appearance;
        var restoredInventory = await reconnected.RequestEquipmentAsync();
        var restoredWeapon = restoredInventory.Equipped.Single(slot => slot.Slot == (byte)EquipmentSlotCode.Weapon);
        if (restoredWeapon.CharacterItemId != replacement.CharacterItemId
            || restoredInventory.Appearance.Weapon != replacement.ResourceVariant
            || restoredAppearance.Weapon != replacement.ResourceVariant)
        {
            throw new InvalidOperationException("Equipment appearance was not restored after reconnecting.");
        }

        await reconnected.LeaveAsync();
    }

    /// <summary>accountId 를 두 번 넣어 다른 계정 행세를 해도, 남의 캐릭터 목록·삭제·입장이 통과하지 않아야 한다.</summary>
    private async Task VerifyAccountBoundaryAsync(long otherAccountId, string otherAuthToken, string otherNickname)
    {
        var bodies = new[]
        {
            ("CharacterList",
                $"{{\"accountId\":{_accountId},\"accountId\":{otherAccountId},\"authToken\":\"{otherAuthToken}\",\"worldId\":1}}"),
            ("DeleteCharacter",
                $"{{\"accountId\":{_accountId},\"accountId\":{otherAccountId},\"authToken\":\"{otherAuthToken}\","
                + $"\"worldId\":1,\"nickName\":\"{otherNickname}\"}}"),
            ("EnterField",
                $"{{\"accountId\":{_accountId},\"accountId\":{otherAccountId},\"authToken\":\"{otherAuthToken}\","
                + $"\"worldId\":1,\"nickName\":\"{otherNickname}\"}}"),
        };
        foreach (var (path, json) in bodies)
        {
            using var response = await _http.PostAsync(path, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
            if (!response.IsSuccessStatusCode)
            {
                continue;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (ReadInt32(document.RootElement, "result") == 0)
            {
                throw new InvalidOperationException($"Duplicate account boundary bypassed {path}.");
            }
        }
    }
}

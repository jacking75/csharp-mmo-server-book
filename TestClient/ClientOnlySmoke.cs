using System;
using System.Linq;
using System.Windows.Forms;
using TestClient.Core;
using TestClient.Model;
using TestClient.Networking;
using TestClient.Rendering;
using SharedProtocol;

namespace TestClient;

internal static class ClientOnlySmoke
{
    public static void Run()
    {
        VerifyVisualState();
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MMORPG_CLIENT_SAVE_PATH")))
        {
            throw new InvalidOperationException("ClientOnly smoke requires an isolated MMORPG_CLIENT_SAVE_PATH.");
        }

        using var window = new Form { ShowInTaskbar = false };
        var windowHandle = window.Handle;
        if (windowHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException("ClientOnly smoke could not create a Windows input handle.");
        }

        using var ime = new ImeHandler(windowHandle);
        var character = Character.Create("Smoke", Gender.Male, CharacterClass.Warrior);
        // 기본은 온라인 모드라, 격리한 세이브를 로컬 모드로 먼저 만들어 둔다.
        SaveManager.Save(new SaveData { ClientOnly = true });
        var store = new CharacterStore();
        if (!store.ClientOnly)
        {
            throw new InvalidOperationException("ClientOnly smoke requires ClientOnly=true.");
        }
        store.Add(character);
        foreach (var slot in GameInfo.Slots)
        {
            character.Equipment[slot] = 2;
        }
        store.Save();

        var reloaded = new CharacterStore();
        var saved = reloaded.Characters.Single(value => value.Name == character.Name);
        if (!reloaded.ClientOnly || GameInfo.Slots.Any(slot => saved.Equipment[slot] != 2)
            || GameInfo.Slots.Any(slot => !saved.Equipment.ContainsKey(slot)))
        {
            throw new InvalidOperationException("ClientOnly save or equipment state was not restored.");
        }

        foreach (var slot in GameInfo.Slots) character.Equipment[slot] = slot == EquipSlot.Weapon ? 36 : 24;
        store.Save();
        var wardrobeSaved = new CharacterStore().Characters.Single(value => value.Name == character.Name);
        if (GameInfo.Slots.Any(slot => wardrobeSaved.Equipment[slot] != (slot == EquipSlot.Weapon ? 36 : 24)))
            throw new InvalidOperationException("Expanded equipment variants were not persisted.");
        Console.WriteLine("ClientOnly save, IME window, all slots and expanded variants 24/36 smoke check passed.");
    }

    private static void VerifyVisualState()
    {
        var player = new OnlinePlayerView(new PlayerEnterData { CharacterId = 1, Hp = 100, MaxHp = 100, AttackSequence = 4,
            Appearance = new PlayerAppearance { HairStyle = 3 } });
        if (player.ActionPose is not null || player.Character.HairStyle != 3) throw new InvalidOperationException("Enter replayed an old attack or lost hair.");
        var delta = new PlayerDeltaData { State = new PlayerStateDelta { Hp = 100, AttackSequence = 5 } };
        player.Apply(delta);
        if (player.ActionPose is not { AttackWeapon: true }) throw new InvalidOperationException("Confirmed attack did not start.");
        player.Interpolate(.2f);
        player.Apply(delta);
        if (player.AttackAge < .2f) throw new InvalidOperationException("Repeated delta replayed an attack.");
        player.Interpolate(.3f);
        if (player.ActionPose is not null) throw new InvalidOperationException("Attack did not end.");
        player.PlaySkill(2001);
        if (player.ActionPose is null) throw new InvalidOperationException("Cast did not start.");
        player.Apply(new PlayerDeltaData { State = new PlayerStateDelta { Hp = 90, AttackSequence = 5 } });
        if (player.HitAge != 0 || player.ActionPose is null) throw new InvalidOperationException("Hit did not start.");
        var npc = new OnlineNpcView(new NpcEnterData { NpcId = 2, AttackSequence = 8, Hp = 30 });
        npc.Apply(new NpcDeltaData { State = new NpcStateDelta { Hp = 30, AttackSequence = 9 } });
        if (npc.AttackAge != 0) throw new InvalidOperationException("NPC attack did not start.");
        if (Pose.Direction(0) != Facing.Right || Pose.Direction(64) != Facing.Down || Pose.Direction(128) != Facing.Left || Pose.Direction(192) != Facing.Up)
            throw new InvalidOperationException("Facing did not decode.");
        Console.WriteLine("Visual state: hair, facing, attack/cast/hit and duplicate suppression passed.");
    }
}

using System;
using System.Linq;
using System.Windows.Forms;
using TestClient.Core;
using TestClient.Model;

namespace TestClient;

internal static class ClientOnlySmoke
{
    public static void Run()
    {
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

        Console.WriteLine("ClientOnly save, IME window, and all equipment slots smoke check passed.");
    }
}

using System.Collections.Generic;

namespace TestClient.Model;

/// <summary>생성된 캐릭터 목록. JSON 세이브 파일과 동기화된다.</summary>
public sealed class CharacterStore
{
    /// <summary>최대 생성 가능 캐릭터 수.</summary>
    public const int MaxCharacters = 3;

    public readonly List<Character> Characters;

    public bool IsFull => Characters.Count >= MaxCharacters;

    public CharacterStore()
    {
        Characters = SaveManager.Load();
    }

    public void Add(Character c)
    {
        if (IsFull)
            return;
        Characters.Add(c);
        Save();
    }

    public void Remove(Character c)
    {
        Characters.Remove(c);
        Save();
    }

    /// <summary>현재 상태를 세이브 파일에 기록한다(장비 변경 등).</summary>
    public void Save() => SaveManager.Save(Characters);
}

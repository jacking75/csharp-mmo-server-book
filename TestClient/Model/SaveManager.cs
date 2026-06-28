using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TestClient.Model;

/// <summary>캐릭터 목록을 JSON 세이브 파일로 저장/로드한다. (서버 미연동 테스트용)</summary>
public static class SaveManager
{
    // %LocalAppData%\MMORPGTestClient\characters.json (리빌드해도 유지됨)
    public static readonly string SavePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MMORPGTestClient", "characters.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static List<Character> Load()
    {
        if (!File.Exists(SavePath))
            return new List<Character>();

        try
        {
            string json = File.ReadAllText(SavePath);
            var list = JsonSerializer.Deserialize<List<Character>>(json, Options) ?? new List<Character>();
            foreach (var c in list)
                c.NormalizeEquipment();
            return list;
        }
        catch
        {
            // 손상된 세이브는 무시하고 빈 목록으로 시작.
            return new List<Character>();
        }
    }

    public static void Save(IReadOnlyList<Character> characters)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SavePath));
        string json = JsonSerializer.Serialize(characters, Options);
        File.WriteAllText(SavePath, json);
    }
}

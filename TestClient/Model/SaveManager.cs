using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TestClient.Model;

/// <summary>세이브 파일의 루트. 클라이언트 전역 설정 + 캐릭터 목록.</summary>
public sealed class SaveData
{
    /// <summary>true면 서버와 통신하지 않고 클라이언트 단독으로 동작한다. 기본은 서버에 붙는 온라인 모드다.</summary>
    public bool ClientOnly { get; set; }

    public List<Character> Characters { get; set; } = new();
}

/// <summary>세이브 데이터를 JSON 파일로 저장/로드한다. (서버 미연동 테스트용)</summary>
public static class SaveManager
{
    // 기본 경로는 실행 파일 폴더이며 smoke 검증에서는 환경변수로 격리한다.
    public static string SavePath
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("MMORPG_CLIENT_SAVE_PATH");
            return string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(AppContext.BaseDirectory, "SaveData.json")
                : Path.GetFullPath(configured);
        }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static SaveData Load()
    {
        if (!File.Exists(SavePath))
            return new SaveData();

        SaveData data;
        try
        {
            data = Parse(File.ReadAllText(SavePath));
        }
        catch
        {
            // 손상된 세이브는 무시하고 기본값으로 시작.
            return new SaveData();
        }

        foreach (var c in data.Characters)
            c.NormalizeEquipment();
        return data;
    }

    // 현재 형식(SaveData 객체)으로 파싱한다. 캐릭터 배열만 저장하던 옛 형식은 마이그레이션한다.
    private static SaveData Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SaveData>(json, Options) ?? new SaveData();
        }
        catch (JsonException)
        {
            var list = JsonSerializer.Deserialize<List<Character>>(json, Options) ?? new List<Character>();
            // 옛 형식은 서버 연동 전의 로컬 캐릭터라 로컬 모드를 유지한다.
            return new SaveData { ClientOnly = true, Characters = list };
        }
    }

    public static void Save(SaveData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SavePath));
        string json = JsonSerializer.Serialize(data, Options);
        File.WriteAllText(SavePath, json);
    }
}

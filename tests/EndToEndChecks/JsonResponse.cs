using System.Text.Json;

/// <summary>로그인 API 의 JSON 응답에서 값을 꺼내는 도우미.</summary>
static class JsonResponse
{
    public static int ReadInt32(JsonElement element, string property) => element.GetProperty(property).GetInt32();

    public static long ReadInt64(JsonElement element, string property) => element.GetProperty(property).GetInt64();

    public static string ReadString(JsonElement element, string property) => element.GetProperty(property).GetString()
        ?? throw new InvalidOperationException($"Response property {property} is missing.");

    public static bool ContainsNickname(JsonElement response, string nickname)
        => response.GetProperty("characterInfoList").EnumerateArray().Any(character => ReadString(character, "nickName") == nickname);

    public static long FindCharacterId(JsonElement response, string nickname) => response.GetProperty("characterInfoList")
        .EnumerateArray()
        .Where(character => ReadString(character, "nickName") == nickname)
        .Select(character => ReadInt64(character, "characterId"))
        .Single();

    public static JsonElement FindCharacter(JsonElement response, string nickname) => response.GetProperty("characterInfoList")
        .EnumerateArray()
        .Single(character => ReadString(character, "nickName") == nickname);
}

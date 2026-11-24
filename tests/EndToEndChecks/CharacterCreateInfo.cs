using System.Text.Json;
using SharedProtocol;
using static JsonResponse;

/// <summary>
/// CreateCharacter 요청의 createCharacterInfo 본문. 외형은 CharacterCreationDefaults 응답의 기본값을 그대로 쓴다.
/// 로그인 API 는 웹 기본 JSON 규칙(camelCase)으로 읽으므로 속성은 nickname·bodyType·classCode… 로 나간다.
/// </summary>
sealed record CharacterCreateInfo(
    string Nickname,
    byte BodyType,
    byte ClassCode,
    int Eye,
    int HairStyle,
    int Mustache,
    int Cloak,
    int Pants,
    int Dress,
    int Armor,
    int Helmet)
{
    public static CharacterCreateInfo FromDefaults(JsonElement look, string nickname, CharacterBodyType bodyType,
        CharacterClassCode classCode)
        => new(
            nickname,
            (byte)bodyType,
            (byte)classCode,
            ReadInt32(look, "eye"),
            ReadInt32(look, "hairStyle"),
            ReadInt32(look, "mustache"),
            ReadInt32(look, "cloak"),
            ReadInt32(look, "pants"),
            ReadInt32(look, "dress"),
            ReadInt32(look, "armor"),
            ReadInt32(look, "helmet"));
}

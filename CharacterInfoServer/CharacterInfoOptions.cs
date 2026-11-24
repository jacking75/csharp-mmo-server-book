using SharedProtocol;

namespace CharacterInfoServer;

public sealed class CharacterInfoOptions
{
    /// <summary>
    /// 이 서버를 부를 수 있는 쪽과 그 키. 지금은 로그인 서버 하나다.
    /// 설정 경로는 <c>CharacterInfo:InternalKeys:login</c> 이고, 회전 중에는 쉼표로 두 키를 둔다.
    /// </summary>
    public InternalKeyRing AcceptedKeys { get; set; } = InternalKeyRing.FromPairs([]);

    public int CacheSeconds { get; set; } = 3;
    public List<CharacterInfoWorldOptions> Worlds { get; set; } = [];

    public void Validate()
    {
        AcceptedKeys.RequireCallers("CharacterInfo:InternalKeys", "login", InternalSecurity.OperatorRole);

        if (CacheSeconds is < 1 or > 10 || Worlds.Count == 0
            || Worlds.Any(x => x.WorldId <= 0 || !Uri.TryCreate(x.DbWorkerBaseUrl, UriKind.Absolute, out _)
                || string.IsNullOrWhiteSpace(x.InternalKey))
            || Worlds.Select(x => x.WorldId).Distinct().Count() != Worlds.Count)
        {
            throw new InvalidOperationException("CharacterInfo configuration is invalid.");
        }
    }
}

public sealed class CharacterInfoWorldOptions
{
    public int WorldId { get; set; }
    public string DbWorkerBaseUrl { get; set; } = string.Empty;
    public string InternalKey { get; set; } = string.Empty;
}

namespace CharacterInfoServer;

public sealed class CharacterInfoOptions
{
    public string LoginInternalKey { get; set; } = string.Empty;
    public int CacheSeconds { get; set; } = 3;
    public List<CharacterInfoWorldOptions> Worlds { get; set; } = [];
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(LoginInternalKey) || CacheSeconds is < 1 or > 10 || Worlds.Count == 0
            || Worlds.Any(x => x.WorldId <= 0 || !Uri.TryCreate(x.DbWorkerBaseUrl, UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(x.InternalKey))
            || Worlds.Select(x => x.WorldId).Distinct().Count() != Worlds.Count)
            throw new InvalidOperationException("CharacterInfo configuration is invalid.");
    }
}
public sealed class CharacterInfoWorldOptions { public int WorldId { get; set; } public string DbWorkerBaseUrl { get; set; } = string.Empty; public string InternalKey { get; set; } = string.Empty; }

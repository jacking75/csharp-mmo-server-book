namespace NPCServer;

public sealed class NpcOptions
{
    public int WorldId { get; set; }
    public string DbWorkerUrl { get; set; } = string.Empty;
    public string InternalKey { get; set; } = string.Empty;

    /// <summary>
    /// FieldServer가 맡고 있는 맵. 이 맵의 NPC는 Field가 메모리에서 직접 소유하므로(G05) NPCServer는 건드리지 않는다.
    /// 여기 없는 맵 — Field가 없는 맵 — 의 순찰과 위치 저장만 이 서버가 맡는다.
    /// </summary>
    public List<int> ActiveMapIds { get; set; } = [];

    public void Validate()
    {
        if (WorldId <= 0 || !Uri.TryCreate(DbWorkerUrl, UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(InternalKey)
            || ActiveMapIds.Any(id => id <= 0) || ActiveMapIds.Distinct().Count() != ActiveMapIds.Count)
        {
            throw new InvalidOperationException("NPC configuration is invalid.");
        }
    }
}

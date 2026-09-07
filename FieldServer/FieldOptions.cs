namespace FieldServer;

public sealed class FieldOptions
{
    public int WorldId { get; set; }
    public int ChannelId { get; set; }
    public int MapId { get; set; }
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }
    public int MaxCharacters { get; set; }
    public int LeaseSeconds { get; set; }
    public int CleanupIntervalSeconds { get; set; }

    public void Validate()
    {
        if (WorldId <= 0 || ChannelId <= 0 || MapId != 1 || MaxCharacters <= 0
            || LeaseSeconds <= 0 || CleanupIntervalSeconds <= 0
            || !float.IsFinite(SpawnX) || !float.IsFinite(SpawnY)
            || SpawnX != 1312 || SpawnY != 896)
        {
            throw new InvalidOperationException("Field configuration is invalid.");
        }
    }
}

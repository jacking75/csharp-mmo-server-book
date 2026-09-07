namespace DBWorkerServer;

public sealed class DbWorkerOptions
{
    public int WorldId { get; set; }
    public string InternalKey { get; set; } = string.Empty;
    public int WriterLeaseSeconds { get; set; } = 20;
    public void Validate()
    {
        if (WorldId <= 0 || string.IsNullOrWhiteSpace(InternalKey) || WriterLeaseSeconds is < 5 or > 120)
            throw new InvalidOperationException("DBWorker configuration is invalid.");
    }
}

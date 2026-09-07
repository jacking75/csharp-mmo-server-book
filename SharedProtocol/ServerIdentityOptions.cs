using System;

namespace SharedProtocol;

public sealed class ServerIdentityOptions
{
    public string ServiceId { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public int WorldId { get; set; }
    public string InstanceName { get; set; } = string.Empty;

    public void Validate(string expectedRole, bool requiresWorld)
    {
        if (string.IsNullOrWhiteSpace(ServiceId) || string.IsNullOrWhiteSpace(InstanceName)
            || !string.Equals(Role, expectedRole, StringComparison.Ordinal)
            || WorldId < 0 || (requiresWorld && WorldId <= 0))
        {
            throw new InvalidOperationException("ServiceIdentity configuration is invalid.");
        }
    }
}

public sealed class ServerInstance
{
    public ServerInstance(ServerIdentityOptions identity)
    {
        ServiceId = identity.ServiceId;
        InstanceName = identity.InstanceName;
        InstanceId = Guid.NewGuid().ToString("N");
    }

    public string ServiceId { get; }
    public string InstanceName { get; }
    public string InstanceId { get; }
}

using MemoryPack;
using System.Collections.Generic;

namespace SharedProtocol;

[MemoryPackable]
public partial class PacketBase
{
    public ushort TotalSize { get; set; }
    public ushort Id { get; set; }
    public byte Type { get; set; }
}

[MemoryPackable]
public partial class LoginRequest : PacketBase
{
    public long AccountId { get; set; }
    public string EnterFieldToken { get; set; }
}

[MemoryPackable]
public partial class LoginResponse : PacketBase
{
    public short Result { get; set; }
}

[MemoryPackable]
public partial class ForceCloseNotification : PacketBase
{
    public short Result { get; set; }
}

[MemoryPackable]
public partial class FieldEnterResponse : PacketBase
{
    public short Result { get; set; }
    public long CharacterId { get; set; }
    public int WorldId { get; set; }
    public int ChannelId { get; set; }
    public int MapId { get; set; }
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }
}

public enum FieldAdmissionResult
{
    None = 0,
    InvalidRequest = 1,
    WorldOrChannelMismatch = 2,
    AlreadyAdmitted = 3,
    Full = 4,
}

public sealed class FieldJoinRequest
{
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public long AccountId { get; set; }
    public long CharacterId { get; set; }
    public string NickName { get; set; } = string.Empty;
    public int WorldId { get; set; }
    public int ChannelId { get; set; }
}

public sealed class FieldJoinResponse
{
    public int Result { get; set; }
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public int WorldId { get; set; }
    public int ChannelId { get; set; }
    public int MapId { get; set; }
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }
}

public sealed class FieldLeaveRequest
{
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
}

public sealed class FieldRenewRequest
{
    public string GatewayInstanceId { get; set; } = string.Empty;
    public List<string> AdmissionIds { get; set; } = [];
}

public sealed class FieldRenewResponse
{
    public int Result { get; set; }
    public List<string> RenewedAdmissionIds { get; set; } = [];
    public List<string> MissingAdmissionIds { get; set; } = [];
}

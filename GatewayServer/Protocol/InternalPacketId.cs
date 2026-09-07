namespace GatewayServer.Protocol;

public enum InternalPacketId : ushort
{
    ClientDisconnected = 8012,
    TokenLookupResult = 8021,
    FieldAdmissionResult = 8031,
    FieldLeaveResult = 8032,
}

public static class PacketIdRange
{
    public const ushort InternalStart = 8000;
}

namespace GatewayServer.Protocol;

public enum InternalPacketId : ushort
{
    ClientDisconnected = 8012,
    TokenLookupResult = 8021,
    FieldAdmissionResult = 8031,
}

public static class PacketIdRange
{
    public const ushort InternalStart = 8000;
}

namespace SharedProtocol;

public enum PacketId : ushort
{
    LoginRequest = 1002,
    LoginResponse = 1003,
    ForceClose = 1005,
    FieldEnterResponse = 1101,
}

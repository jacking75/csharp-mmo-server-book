namespace SharedProtocol;

public enum InternalFieldPacketId : ushort
{
    GatewayHello = 2001,
    FieldHello = 2002,
    ForwardMoveInput = 2010,
    ForwardPublicPacket = 2011,
    ForwardClientPacket = 2012,
    LinkPing = 2020,
    LinkPong = 2021,
    FieldTransferRequest = 2030,
}

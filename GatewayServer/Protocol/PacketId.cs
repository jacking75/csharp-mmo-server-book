using System;

namespace GatewayServer.Protocol;

public enum PacketId : ushort
{
    // 클라이언트 <-> 게이트웨이
    LoginRequest  = 1002,
    LoginResponse = 1003,
    ForceClose    = 1005,

    // 서버 내부에서만 사용
    ClientDisconnected = 8012,
    TokenLookupResult  = 8021, // Redis 처리 스레드 -> 패킷 처리 스레드
}

public static class PacketIdRange
{
    // 이 값 이상의 PacketId는 서버 내부 전용이다. 네트워크로 수신되면 위조 패킷이다.
    public const ushort InternalStart = 8000;
}

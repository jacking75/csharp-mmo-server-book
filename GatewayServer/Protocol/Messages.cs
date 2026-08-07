using System;
using MemoryPack;

namespace GatewayServer.Protocol;

// 모든 메시지가 공유하는 헤더 필드. 직렬화 후 PacketHeader가 이 값들을 덮어쓴다.
[MemoryPackable]
public partial class PacketBase
{
    public ushort TotalSize { get; set; }
    public ushort Id { get; set; }
    public byte Type { get; set; }
}

// 클라이언트 -> 게이트웨이: 로그인 서버가 발급한 EnterFieldToken으로 인증한다.
[MemoryPackable]
public partial class LoginRequest : PacketBase
{
    public long AccountId { get; set; }
    public string EnterFieldToken { get; set; }
}

// 게이트웨이 -> 클라이언트: 로그인 결과.
[MemoryPackable]
public partial class LoginResponse : PacketBase
{
    public short Result { get; set; }
}

// 게이트웨이 -> 클라이언트: 접속을 끊으라는 통지.
[MemoryPackable]
public partial class ForceCloseNotification : PacketBase
{
    public short Result { get; set; }
}

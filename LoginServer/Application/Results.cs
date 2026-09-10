using System;
using System.Collections.Generic;
using LoginServer.Domain;

namespace LoginServer.Application;

// Application 유스케이스의 결과 타입. API 응답 DTO와 분리되어 있다.
// 에러만 반환하는 유스케이스는 ErrorCode를 그대로 반환한다.

public class LoginResult
{
    /// <summary>업데이트를 받을 곳(X05). 버전이 낮아 거절했을 때만 채워진다.</summary>
    public String ClientUpdateUrl { get; set; } = String.Empty;

    public ErrorCode Result { get; set; } = ErrorCode.None;
    public Int64 AccountId { get; set; }
    public String AuthToken { get; set; }
}

public class CharacterListResult
{
    public ErrorCode Result { get; set; } = ErrorCode.None;
    public IEnumerable<Character> Characters { get; set; } = new List<Character>();
    public List<CharacterLook> Looks { get; set; } = new();
}

public class EnterFieldResult
{
    public ErrorCode Result { get; set; } = ErrorCode.None;

    /// <summary>실제로 배정된 채널(X01).</summary>
    public Int32 ChannelId { get; set; }

    /// <summary>대기열 순번(X05). 0이면 기다리지 않았다는 뜻이다.</summary>
    public Int32 QueuePosition { get; set; }

    public String EnterFieldToken { get; set; }
    public String WorldAddressIp { get; set; }
    public String WorldAddressPort { get; set; }
}

public class WorldSummary
{
    /// <summary>지금 열려 있는 채널 번호(X01). 등록소가 알려 주므로 Field 를 띄우고 내리는 대로 바뀐다.</summary>
    public System.Collections.Generic.List<Int32> Channels { get; set; } = [];

    public Int32 Id { get; set; }
    public String Name { get; set; }
}

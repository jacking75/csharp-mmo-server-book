using System;
using System.Collections.Generic;
using LoginServer.Domain;

namespace LoginServer.Application;

// Application 유스케이스의 결과 타입. API 응답 DTO와 분리되어 있다.
// 에러만 반환하는 유스케이스는 ErrorCode를 그대로 반환한다.

public class LoginResult
{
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
    public String EnterFieldToken { get; set; }
    public String WorldAddressIp { get; set; }
    public String WorldAddressPort { get; set; }
}

public class WorldSummary
{
    public Int32 Id { get; set; }
    public String Name { get; set; }
}

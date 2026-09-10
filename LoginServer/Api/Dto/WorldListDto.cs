using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using LoginServer.Domain;

namespace LoginServer.Api.Dto;

public class PkWorldListReq
{
    [Required] public Int64 AccountId { get; set; }
    [Required] public String AuthToken { get; set; }
}

public class PkWorldListRes
{
    public List<WorldInfo> WorldList { get; set; } = new();
    public ErrorCode Result { get; set; } = ErrorCode.None;
}

public class WorldInfo
{
    public String Name { get; set; }
    public Int32 Id { get; set; }

    /// <summary>고를 수 있는 채널 번호(X01). 비어 있으면 그 월드의 Field 가 하나도 떠 있지 않다는 뜻이다.</summary>
    public List<Int32> Channels { get; set; } = new();
}

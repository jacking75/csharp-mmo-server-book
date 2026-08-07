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
}

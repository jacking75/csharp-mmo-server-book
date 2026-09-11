using System;
using System.ComponentModel.DataAnnotations;
using LoginServer.Domain;

namespace LoginServer.Api.Dto;

public class PkDeleteCharacterReq
{
    [Required] public Int64 AccountId { get; set; }
    [Required] public String AuthToken { get; set; }
    [Required, StringLength(8)] public String NickName { get; set; }
    [Required] public Int32 WorldId { get; set; }
}

public class PkDeleteCharacterRes
{
    public ErrorCode Result { get; set; } = ErrorCode.None;
}

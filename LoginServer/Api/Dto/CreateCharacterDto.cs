using System;
using System.ComponentModel.DataAnnotations;
using LoginServer.Application;
using LoginServer.Domain;

namespace LoginServer.Api.Dto;

public class PkCreateCharacterReq
{
    [Required] public Int64 AccountId { get; set; }

    [Required] public String AuthToken { get; set; }

    [Required]
    [Range(1, Int32.MaxValue, ErrorMessage = "INVALID WORLD")]
    public Int32 WorldId { get; set; }

    public CreateCharacterInfo CreateCharacterInfo { get; set; }
}

public class PkCreateCharacterResp
{
    public ErrorCode Result { get; set; } = ErrorCode.None;
}

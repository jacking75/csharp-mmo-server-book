using System;
using System.ComponentModel.DataAnnotations;
using LoginServer.Domain;

namespace LoginServer.Api.Dto;

public class PkLogoutRequest
{
    [Required] public Int64 AccountId { get; set; }
    [Required] public String AuthToken { get; set; }
}

public class PkLogoutResponse
{
    public ErrorCode Result { get; set; } = ErrorCode.None;
}

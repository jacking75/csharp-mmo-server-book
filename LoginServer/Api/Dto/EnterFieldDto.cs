using System;
using System.ComponentModel.DataAnnotations;
using LoginServer.Domain;

namespace LoginServer.Api.Dto;

public class PkEnterFieldReq
{
    [Required] public Int64 AccountId { get; set; }
    [Required] public String AuthToken { get; set; }
    [Required] public Int32 WorldId { get; set; }
    [Required] public String NickName { get; set; }
}

public class PkEnterFieldRes
{
    [Required] public ErrorCode Result { get; set; }
    [Required] public String EnterFieldToken { get; set; }
    [Required] public String WorldAddressIp { get; set; }
    [Required] public String WorldAddressPort { get; set; }
}

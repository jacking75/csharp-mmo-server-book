using System;
using System.ComponentModel.DataAnnotations;
using LoginServer.Domain;

namespace LoginServer.Api.Dto;

public class PkCreateAccountReq
{
    [Required]
    [MinLength(1, ErrorMessage = "EMAIL CANNOT BE EMPTY")]
    [StringLength(50, ErrorMessage = "EMAIL IS TOO LONG")]
    [RegularExpression("^[a-zA-Z0-9_\\.-]+@([a-zA-Z0-9-]+\\.)+[a-zA-Z]{2,6}$", ErrorMessage = "E-mail is not valid")]
    public String Email { get; set; }

    [Required]
    [StringLength(64, MinimumLength = 8, ErrorMessage = "PASSWORD MUST BE 8-64 CHARACTERS")]
    [DataType(DataType.Password)]
    public String Password { get; set; }
}

public class PkCreateAccountRes
{
    public ErrorCode Result { get; set; } = ErrorCode.None;
}

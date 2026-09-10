using System;
using System.ComponentModel.DataAnnotations;
using LoginServer.Domain;

namespace LoginServer.Api.Dto;

public class PkLoginRequest
{
    [Required]
    [MinLength(1, ErrorMessage = "EMAIL CANNOT BE EMPTY")]
    [StringLength(50, ErrorMessage = "EMAIL IS TOO LONG")]
    [RegularExpression("^[a-zA-Z0-9_\\.-]+@([a-zA-Z0-9-]+\\.)+[a-zA-Z]{2,6}$", ErrorMessage = "E-mail is not valid")]
    public String Email { get; set; }

    [Required]
    [MinLength(1, ErrorMessage = "PASSWORD CANNOT BE EMPTY")]
    [StringLength(30, ErrorMessage = "PASSWORD IS TOO LONG")]
    [DataType(DataType.Password)]
    public String Password { get; set; }

    /// <summary>클라이언트 빌드 버전(X05). 보내지 않으면 강제 업데이트 검사에서 거절된다.</summary>
    [StringLength(20)]
    public String ClientVersion { get; set; } = String.Empty;
}

public class PkLoginResponse
{
    [Required] public ErrorCode Result { get; set; } = ErrorCode.None;
    [Required] public Int64 AccountId { get; set; }
    [Required] public String AuthToken { get; set; }

    /// <summary>업데이트를 받을 곳(X05). <see cref="ErrorCode.ClientUpdateRequired"/> 일 때만 채워진다.</summary>
    public String ClientUpdateUrl { get; set; } = String.Empty;
}

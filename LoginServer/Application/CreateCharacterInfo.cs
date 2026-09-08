using System;
using System.ComponentModel.DataAnnotations;

namespace LoginServer.Application;

// 캐릭터 생성 유스케이스의 입력 데이터.
public class CreateCharacterInfo
{
    [Required]
    [MinLength(1, ErrorMessage = "NICKNAME CANNOT BE EMPTY")]
    [StringLength(8, ErrorMessage = "NICKNAME CANNOT EXCEED 8 CHARACTERS")]
    public String Nickname { get; set; }

    [Range(0, 1)]
    public Byte BodyType { get; set; }

    [Range(0, 2)]
    public Byte ClassCode { get; set; }

    public Int32 Eye { get; set; }
    public Int32 HairStyle { get; set; }
    public Int32 Mustache { get; set; }
    public Int32 Cloak { get; set; }
    public Int32 Pants { get; set; }
    public Int32 Dress { get; set; }
    public Int32 Armor { get; set; }
    public Int32 Helmet { get; set; }
}

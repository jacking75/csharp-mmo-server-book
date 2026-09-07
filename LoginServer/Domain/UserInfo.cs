using System;

namespace LoginServer.Domain;

// Redis에 보관되는 인증 사용자 세션.
// 주의: 같은 Redis를 공유하는 다른 서버(필드/게이트웨이 등)와 직렬화 호환을 유지해야 하므로
//       속성 이름/타입을 임의로 바꾸지 말 것.
public class UserInfo
{
    public Int64 AccountId { get; set; }
    public String AuthToken { get; set; }
    public Int64 CharacterId { get; set; }
    public String NickName { get; set; }
    public Int16 WorldId { get; set; }
    public String AuthTokenForField { get; set; }
    public Int32 Status { get; set; }
    public Int16 FieldChannelNum { get; set; }
    public String LoginGeneration { get; set; } = String.Empty;
    public Int32 MapId { get; set; }
}

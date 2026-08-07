namespace GatewayServer.Redis;

// Redis에 보관되는 인증 사용자 세션. 로그인 서버가 EnterField 시 기록한 것을 게이트웨이가 읽는다.
// 주의: 같은 Redis를 공유하는 로그인 서버(LoginServer.Domain.UserInfo)와 직렬화(System.Text.Json) 호환을
//       유지해야 하므로 속성 이름/타입을 임의로 바꾸지 말 것.
public sealed class UserInfo
{
    public long AccountId { get; set; }
    public string AuthToken { get; set; }
    public long CharacterId { get; set; }
    public string NickName { get; set; }
    public short WorldId { get; set; }
    public string AuthTokenForField { get; set; }
    public int Status { get; set; }
    public short FieldChannelNum { get; set; }
}

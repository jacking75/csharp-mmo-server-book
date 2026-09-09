using System;

namespace LoginServer.Domain;

public class Account
{
    public Int64 AccountId { get; set; }
    public String Email { get; set; }
    public String HashedPassword { get; set; }
    public String SaltValue { get; set; }

    /// <summary>이 행의 해시를 만든 방식. 정책을 바꿔도 기존 계정이 로그인할 수 있게 행마다 들고 있다(S01).</summary>
    public String HashAlgorithm { get; set; }
    public String HashParams { get; set; }
    public Int32 HashVersion { get; set; }
}

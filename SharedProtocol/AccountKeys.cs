using System;
using System.Security.Cryptography;
using System.Text;

namespace SharedProtocol;

/// <summary>
/// LoginServer 가 쓰고 Gateway 가 읽는 Redis 키. 두 서버가 같은 문자열을 만들어야 입장이 성립하므로
/// 한 곳에만 둔다 — 서버마다 따로 적어 두면 한쪽만 바꿔도 컴파일은 되고 입장만 실패한다.
/// </summary>
public static class AccountKeys
{
    /// <summary>로그인할 때마다 바뀌는 세대 번호. 예전 로그인으로 받은 티켓을 무효로 만든다.</summary>
    public static string LoginGeneration(long accountId) => $"login-generation:{accountId}";

    /// <summary>Field 입장 티켓. 티켓 원문 대신 해시를 키로 써서, Redis 를 읽을 수 있는 쪽도 티켓을 알 수 없게 한다.</summary>
    public static string FieldTicket(string ticket)
        => $"field-ticket:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket))).ToLowerInvariant()}";

    /// <summary>계정이 지금 어느 Gateway 에 접속해 있는가(Lease). 같은 계정의 이중 접속을 막는다.</summary>
    public static string OnlineAccount(long accountId) => $"online-account:{accountId}";
}

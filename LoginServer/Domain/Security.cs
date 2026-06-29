using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace LoginServer.Domain;

// 비밀번호 해싱과 인증 토큰 생성 같은 순수 도메인 규칙.
public static class Security
{
    private const String AllowableCharacters = "abcdefghijklmnopqrstuvwxyz0123456789";

    public static String MakeHashingPassWord(String saltValue, String pw)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(saltValue + pw));
        var stringBuilder = new StringBuilder();
        foreach (var b in hash)
        {
            stringBuilder.AppendFormat("{0:x2}", b);
        }

        return stringBuilder.ToString();
    }

    public static String SaltString()
    {
        var bytes = RandomNumberGenerator.GetBytes(64);
        return new String(bytes.Select(x => AllowableCharacters[x % AllowableCharacters.Length]).ToArray());
    }

    public static String CreateAuthToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(25);
        return new String(bytes.Select(x => AllowableCharacters[x % AllowableCharacters.Length]).ToArray());
    }
}

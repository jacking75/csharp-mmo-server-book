using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace LoginServer.Domain;

// 비밀번호 해싱과 인증 토큰 생성 같은 순수 도메인 규칙.
public static class Security
{
    private const String AllowableCharacters = "abcdefghijklmnopqrstuvwxyz0123456789";

    // ASCII 인코딩은 비ASCII 문자를 전부 '?'로 바꾼다("가나다"와 "라마바"의 해시가 같아진다).
    // 이미 저장된 해시와의 호환 때문에 여기는 그대로 두고, S01에서 알고리즘을 교체할 때까지
    // CreateAccountService가 비ASCII 비밀번호를 가입 단계에서 막는다.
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

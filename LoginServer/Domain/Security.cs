using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace LoginServer.Domain;

/// <summary>
/// 비밀번호 해싱과 인증 토큰 생성 같은 순수 도메인 규칙.
///
/// 비밀번호 해시의 요구사항은 "빠름"의 반대다. 로그인 한 번에 수십 밀리초가 드는 것은
/// 사용자에게 보이지 않지만, 유출된 표를 GPU로 훑는 쪽에는 그 배수가 그대로 비용이 된다.
/// 그래서 PBKDF2-SHA256을 <see cref="Iterations"/>회 돌린다. 반복 횟수는 해시와 함께 저장하므로
/// 나중에 올려도 기존 계정이 깨지지 않는다 — 로그인에 성공한 계정부터 새 값으로 다시 저장된다.
/// </summary>
public static class Security
{
    private const String AllowableCharacters = "abcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>현재 쓰는 해시 방식. 저장된 값이 이것과 다르면 로그인 성공 시 조용히 다시 저장한다.</summary>
    public const String Algorithm = "pbkdf2-sha256";

    /// <summary>
    /// OWASP Password Storage Cheat Sheet가 PBKDF2-HMAC-SHA256에 권고하는 반복 횟수다(600,000회).
    /// 여기를 올릴 때는 <see cref="HashVersion"/>도 함께 올린다.
    /// </summary>
    public const Int32 Iterations = 600_000;

    /// <summary>해시 정책의 세대. 알고리즘이나 반복 횟수를 바꿀 때마다 올린다. 2는 210,000회였다.</summary>
    public const Int32 HashVersion = 3;

    /// <summary>이 프로젝트가 처음에 쓰던 방식 — 솔트 + SHA-256 1회. 읽기만 하고 새로 쓰지는 않는다.</summary>
    public const String LegacyAlgorithm = "sha256";
    public const Int32 LegacyHashVersion = 1;

    // 출력 32바이트를 16진수로 적으면 64자다. 예전 SHA-256 해시와 자릿수가 같아 저장 열을 넓히지 않아도 된다.
    private const Int32 HashByteLength = 32;

    /// <summary>없는 계정의 로그인에 쓰는 더미 솔트. 결과는 버리고 계산 비용만 맞춘다.</summary>
    public const String AbsentAccountSalt = "absent-account-dummy-salt-for-constant-cost-verification";

    public static String HashParams => $"iterations={Iterations}";

    public static String MakeHashingPassWord(String saltValue, String pw, Int32 iterations = Iterations)
        => Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(pw), Encoding.UTF8.GetBytes(saltValue), iterations, HashAlgorithmName.SHA256, HashByteLength))
            .ToLowerInvariant();

    /// <summary>
    /// 저장된 <c>HashParams</c>("iterations=210000")에서 반복 횟수를 읽는다. 행마다 자기 횟수로 확인해야
    /// 정책을 올려도 기존 계정이 로그인된다. 읽지 못하면 0이고, 호출자는 이를 확인 불가로 다룬다.
    /// </summary>
    public static Int32 ParseIterations(String hashParams)
    {
        const String prefix = "iterations=";
        return hashParams is not null && hashParams.StartsWith(prefix, StringComparison.Ordinal)
            && Int32.TryParse(hashParams.AsSpan(prefix.Length), out var iterations) && iterations > 0 ? iterations : 0;
    }

    /// <summary>
    /// 예전 방식으로 만든 해시. ASCII 인코딩이라 비ASCII 문자가 전부 '?'로 뭉개졌다 —
    /// "가나다"와 "라마바"의 해시가 같았다. 옛 계정을 한 번 더 알아보기 위해서만 남아 있다.
    /// </summary>
    public static String MakeLegacyHashingPassWord(String saltValue, String pw)
        => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(saltValue + pw))).ToLowerInvariant();

    /// <summary>
    /// 해시 비교는 길이와 내용이 같은지만 알려 주고 "어디까지 같았는지"는 알려 주지 않아야 한다.
    /// 문자열 비교는 다른 곳이 나오는 즉시 끝나므로 그 시간 차이가 정보가 된다.
    /// </summary>
    public static Boolean HashesEqual(String left, String right)
        => CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(left ?? String.Empty), Encoding.UTF8.GetBytes(right ?? String.Empty));

    public static String SaltString() => RandomString(64);

    public static String CreateAuthToken() => RandomString(25);

    /// <summary>
    /// 허용 문자에서 고르게 뽑는다. 예전에는 <c>바이트 % 36</c>이라 256 % 36 = 4만큼 앞쪽 네 글자가
    /// 더 자주 나오는 편향이 있었다. 편향된 구간을 버리고 다시 뽑아 그 치우침을 없앤다.
    /// </summary>
    private static String RandomString(Int32 length)
    {
        var alphabet = AllowableCharacters.Length;
        var limit = Byte.MaxValue - (Byte.MaxValue + 1) % alphabet;
        var result = new Char[length];
        var buffer = new Byte[length];
        var filled = 0;

        while (filled < length)
        {
            RandomNumberGenerator.Fill(buffer);
            foreach (var value in buffer.Where(value => value <= limit))
            {
                result[filled++] = AllowableCharacters[value % alphabet];
                if (filled == length)
                {
                    break;
                }
            }
        }

        return new String(result);
    }
}

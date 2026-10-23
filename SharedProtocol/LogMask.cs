using System;
using System.Security.Cryptography;
using System.Text;

namespace SharedProtocol;

/// <summary>
/// 로그에 남기면 안 되는 값(이메일, 재개 토큰)을 같은 값끼리만 맞춰 볼 수 있는 짧은 지문으로 바꾼다.
/// 원문은 로그 수집 시스템과 그것을 읽는 모든 사람에게 퍼지므로, 사고 추적에는 "같은 값인가"만 필요하다.
/// 대소문자는 구분하지 않는다(이메일 철자 차이로 지문이 갈라지지 않게).
/// </summary>
public static class LogMask
{
    public static string Fingerprint(string? value)
        => string.IsNullOrEmpty(value)
            ? "(empty)"
            : "#" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.ToLowerInvariant())), 0, 4).ToLowerInvariant();
}

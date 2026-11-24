using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace SharedProtocol;

/// <summary>
/// Redis에 올라가는 값(티켓, Pub/Sub 명령)에 서명을 붙이고 확인한다.
///
/// Redis에 쓸 수 있는 쪽은 서명 없이는 아무 값이나 만들어 넣을 수 있다. 키를 아는 서버만 서명을 만들 수 있게 해서
/// Redis가 뚫려도 티켓 위조나 운영 명령 위조가 되지 않게 한다. 키는 값을 만드는 쪽과 읽는 쪽만 가진다.
///
/// <b>키 회전.</b> 키 설정은 <c>"서명에 쓰는 키,겹침 동안 더 받아 주는 키,..."</c>처럼 쉼표로 이은 꾸러미다
/// (서버 간 HTTP의 <see cref="InternalKeySet"/>과 같은 모양). 서명은 첫 키로 하고 확인은 모든 키로 한다.
/// 서명하는 쪽과 확인하는 쪽이 같은 프로세스인 채널(채팅·파티 방송)은 세 걸음으로 바꾼다.
///   1. 전 서버를 <c>"옛키,새키"</c>로 (여전히 옛 키로 서명, 새 키도 받는다)
///   2. 전 서버를 <c>"새키,옛키"</c>로 (새 키로 서명, 옛 키도 받는다)
///   3. 전 서버를 <c>"새키"</c>로
/// 어느 걸음에서도 한 번에 모든 서버가 바뀌어야 하는 순간이 없다.
///
/// <b>재생 방지.</b> <see cref="Wrap"/>이 만든 메시지는 서명되는 본문 안에 발행 시각과 한 번만 쓰는 번호(nonce)를 담는다.
/// <see cref="TryUnwrap"/>은 시각이 허용 오차(<see cref="FreshnessWindow"/>)를 벗어난 메시지와 이미 본 번호의 메시지를 거절한다.
/// 가로챈 메시지를 다시 발행해도 실행되지 않는다. 기억은 이 인스턴스의 메모리라, 재시작하면 창 안의 메시지는
/// 한 번 더 받아들여질 수 있다 — 창이 짧은 이유다. 서버 시계가 허용 오차보다 더 어긋나면 정상 메시지도 거절된다.
/// </summary>
public sealed class MessageSigner
{
    private const int SignatureLength = 64;

    /// <summary>발행 시각과 받은 시각의 허용 차이. 서버 시계 오차보다 크고 재생 기억을 오래 쥐지 않을 만큼 짧게 잡았다.</summary>
    public static readonly TimeSpan FreshnessWindow = TimeSpan.FromSeconds(60);

    private readonly byte[][] _keys;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, long> _seenNonces = new();

    public MessageSigner(string key, TimeProvider? time = null)
    {
        _keys = (key ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Encoding.UTF8.GetBytes).ToArray();
        if (_keys.Length == 0)
        {
            throw new ArgumentException("Signing key is required.", nameof(key));
        }

        _time = time ?? TimeProvider.System;
    }

    /// <summary>서명(소문자 16진수 64자)만 돌려준다. 첫 키로 만든다.</summary>
    public string Sign(string payload) => Sign(_keys[0], payload);

    /// <summary>꾸러미의 어느 키로 만든 서명이든 맞으면 true다. 모든 키를 끝까지 비교해 몇 번째 키인지 시간으로 새지 않게 한다.</summary>
    public bool Verify(string payload, string? signature)
    {
        if (signature is not { Length: SignatureLength })
        {
            return false;
        }

        var presented = Encoding.UTF8.GetBytes(signature);
        var matched = false;
        foreach (var key in _keys)
        {
            matched |= CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Sign(key, payload)), presented);
        }

        return matched;
    }

    /// <summary>"서명.시각|번호|본문" 모양으로 만든다. Pub/Sub 메시지에 쓴다. 서명은 "시각|번호|본문" 전체에 건다.</summary>
    public string Wrap(string payload)
    {
        var body = $"{_time.GetUtcNow().ToUnixTimeMilliseconds()}|{Guid.NewGuid():N}|{payload}";

        return Sign(body) + "." + body;
    }

    /// <summary>서명이 맞고, 시각이 신선하고, 처음 보는 메시지일 때만 본문을 꺼낸다.</summary>
    public bool TryUnwrap(string message, out string payload)
    {
        payload = string.Empty;
        if (message.Length <= SignatureLength + 1 || message[SignatureLength] != '.')
        {
            return false;
        }

        var body = message[(SignatureLength + 1)..];
        if (!Verify(body, message[..SignatureLength]))
        {
            return false;
        }

        var parts = body.Split('|', 3);
        if (parts.Length != 3 || !long.TryParse(parts[0], out var issuedMs))
        {
            return false;
        }

        var nowMs = _time.GetUtcNow().ToUnixTimeMilliseconds();
        if (Math.Abs(nowMs - issuedMs) > FreshnessWindow.TotalMilliseconds)
        {
            return false;
        }

        ForgetExpiredNonces(nowMs);
        if (!_seenNonces.TryAdd(parts[1], issuedMs))
        {
            return false;
        }

        payload = parts[2];
        return true;
    }

    // 창을 벗어난 번호는 어차피 시각 검사에서 거절되므로 기억할 필요가 없다. 받을 때마다 오래된 것을 치운다.
    private void ForgetExpiredNonces(long nowMs)
    {
        foreach (var (nonce, issuedMs) in _seenNonces)
        {
            if (nowMs - issuedMs > FreshnessWindow.TotalMilliseconds)
            {
                _seenNonces.TryRemove(nonce, out _);
            }
        }
    }

    private static string Sign(byte[] key, string payload)
        => Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
}

using System;
using System.Security.Cryptography;
using System.Text;

namespace SharedProtocol;

/// <summary>
/// Redis에 올라가는 값(티켓, Pub/Sub 명령)에 서명을 붙이고 확인한다.
///
/// Redis에 쓸 수 있는 쪽은 서명 없이는 아무 값이나 만들어 넣을 수 있다. 키를 아는 서버만 서명을 만들 수 있게 해서
/// Redis가 뚫려도 티켓 위조나 운영 명령 위조가 되지 않게 한다. 키는 값을 만드는 쪽과 읽는 쪽만 가진다.
/// </summary>
public sealed class MessageSigner
{
    private const int SignatureLength = 64;
    private readonly byte[] _key;

    public MessageSigner(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Signing key is required.", nameof(key));
        _key = Encoding.UTF8.GetBytes(key);
    }

    /// <summary>서명(소문자 16진수 64자)만 돌려준다.</summary>
    public string Sign(string payload)
        => Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

    public bool Verify(string payload, string? signature)
        => signature is { Length: SignatureLength }
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Sign(payload)), Encoding.UTF8.GetBytes(signature));

    /// <summary>"서명.본문" 모양으로 만든다. Pub/Sub 메시지에 쓴다.</summary>
    public string Wrap(string payload) => Sign(payload) + "." + payload;

    /// <summary>서명이 맞으면 본문을 꺼낸다. 서명이 없거나 틀리면 false다.</summary>
    public bool TryUnwrap(string message, out string payload)
    {
        payload = string.Empty;
        if (message.Length <= SignatureLength + 1 || message[SignatureLength] != '.') return false;
        var body = message[(SignatureLength + 1)..];
        if (!Verify(body, message[..SignatureLength])) return false;
        payload = body;
        return true;
    }
}

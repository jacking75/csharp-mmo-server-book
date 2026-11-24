namespace SharedDiscovery;

/// <summary>
/// 등록소에 알릴 자기 주소를 만든다.
///
/// 포트는 <c>Urls</c> 설정에서 뽑는다. 같은 값을 설정 두 곳에 적으면 언젠가 반드시 어긋나고,
/// 그때 생기는 증상은 "왜인지 아무도 나에게 오지 않는다"라 원인을 찾기가 어렵다.
/// 호스트는 따로 받는다 — 서버는 보통 <c>0.0.0.0</c> 으로 듣지만 "어디로 오라"는 말은 그것이 아니기 때문이다.
/// </summary>
public static class ServiceAddress
{
    public static string Of(string? urls, string advertiseHost)
    {
        var first = urls?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (!Uri.TryCreate(first, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("Urls must contain an absolute URL so the service can announce its address.");
        }

        if (string.IsNullOrWhiteSpace(advertiseHost))
        {
            throw new InvalidOperationException("AdvertiseHost is required so other services know where to call.");
        }

        return $"{uri.Scheme}://{advertiseHost}:{uri.Port}/";
    }
}

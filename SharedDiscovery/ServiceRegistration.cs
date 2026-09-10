namespace SharedDiscovery;

/// <summary>
/// 지금 떠 있는 프로세스 한 대(X02).
///
/// 예전에는 이 정보가 전부 상대편의 appsettings 에 박혀 있었다. Field 를 한 대 더 띄우려면
/// Gateway 설정을 고치고 Gateway 를 다시 띄워야 했다 — 그 순간 접속자가 전부 끊긴다.
/// 지금은 프로세스가 스스로 자기를 알리고, 필요한 쪽이 그것을 읽는다.
///
/// 값은 <b>주소만</b> 담는다. 비밀 키는 담지 않는다 — Redis 를 읽을 수 있는 누구나 볼 수 있기 때문이다.
/// </summary>
public sealed record ServiceRegistration
{
    /// <summary>서비스 종류. <c>field</c>, <c>db-worker</c>, <c>gateway</c> 처럼 ServiceIdentity 의 Role 과 같은 값이다.</summary>
    public string Role { get; init; } = string.Empty;

    /// <summary>같은 역할 안에서 이 프로세스를 가리키는 이름. ServiceIdentity 의 ServiceId 다.</summary>
    public string ServiceId { get; init; } = string.Empty;

    public int WorldId { get; init; }

    /// <summary>Field 만 쓴다. 같은 맵을 나눠 맡은 사본 번호다(X01).</summary>
    public int ChannelId { get; init; }

    /// <summary>Field 만 쓴다. 이 프로세스가 맡은 맵 번호.</summary>
    public int[] MapIds { get; init; } = [];

    public string HttpBaseUrl { get; init; } = string.Empty;

    /// <summary>Field 만 쓴다. Gateway 가 붙는 게임 링크 주소.</summary>
    public string TcpHost { get; init; } = string.Empty;
    public int TcpPort { get; init; }

    /// <summary>
    /// 지금 이 프로세스가 들고 있는 캐릭터 수와 정원(P10). Field 만 채운다.
    ///
    /// 심장 박동에 실어 보내는 이유는 "언제 늘릴지"를 정하려면 <b>지금 얼마나 차 있는가</b>가
    /// 필요한데, 그 값을 따로 모으려면 수집 경로를 하나 더 만들어야 하기 때문이다.
    /// 이미 3초마다 오가는 등록에 두 숫자를 얹는 편이 훨씬 싸다.
    /// </summary>
    public int Characters { get; init; }
    public int MaxCharacters { get; init; }

    public bool IsValid() => !string.IsNullOrWhiteSpace(Role) && !string.IsNullOrWhiteSpace(ServiceId)
        && WorldId > 0 && Uri.TryCreate(HttpBaseUrl, UriKind.Absolute, out _);
}

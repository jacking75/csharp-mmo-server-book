using System;

namespace LoginServer.Application;

/// <summary>
/// 신작 출시일에 필요한 두 가지. appsettings 의 <c>ClientAccess</c> 섹션에 대응한다.
///
/// 둘 다 <b>운영이 값만 바꿔서</b> 다뤄야 하는 것들이다. 정원을 바꾸려고 서버를 다시 띄우면
/// 그 순간 대기열이 통째로 사라지고, 강제 업데이트 기준을 코드에 두면 패치마다 재배포가 필요해진다.
/// </summary>
public sealed class ClientAccessOptions
{
    public const string SectionName = "ClientAccess";

    /// <summary>
    /// 월드 하나가 동시에 받을 인원. 0 이하이면 대기열을 쓰지 않는다.
    ///
    /// 이 값은 Field 의 <c>MaxCharacters</c> 와 다르다. 그쪽은 맵 하나가 버티는 한계고,
    /// 이쪽은 "지금 얼마나 받을 것인가"라는 운영 판단이다. 그래서 설정이 따로 있다.
    /// </summary>
    public int WorldCapacity { get; set; }

    /// <summary>
    /// 이 버전보다 낮은 클라이언트는 거절한다. 비우면 검사하지 않는다.
    /// 프로토콜 버전과 다른 것이다 — 그쪽은 패킷 배치가 맞는가이고, 이쪽은 콘텐츠가 맞는가다.
    /// 패킷이 그대로여도 자료가 바뀌면 옛 클라이언트를 막아야 한다.
    /// </summary>
    public string MinimumClientVersion { get; set; } = string.Empty;

    /// <summary>업데이트를 받을 곳. 거절 응답에 실어 보낸다.</summary>
    public string ClientUpdateUrl { get; set; } = string.Empty;

    /// <summary>클라이언트가 보낸 버전이 기준을 넘는가. 기준이 없으면 늘 통과다.</summary>
    public bool AcceptsClientVersion(string clientVersion)
    {
        if (string.IsNullOrWhiteSpace(MinimumClientVersion))
        {
            return true;
        }

        if (!Version.TryParse(MinimumClientVersion, out var minimum))
        {
            return true;
        }

        // 버전을 못 읽으면 거절한다. 보내지 않는 클라이언트는 검사를 켜기 전의 빌드이므로 업데이트 대상이 맞다.
        return Version.TryParse(clientVersion, out var actual) && actual >= minimum;
    }
}

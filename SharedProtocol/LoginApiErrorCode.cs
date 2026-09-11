namespace SharedProtocol;

/// <summary>
/// 클라이언트가 <b>반드시 알아보고 다르게 행동해야 하는</b> 로그인 API 결과 코드(X05).
///
/// 로그인 서버의 <c>ErrorCode</c> 전체를 여기에 옮기지는 않는다. 대부분은 클라이언트가
/// "실패했다"로 뭉뚱그려도 되고, 그 목록을 두 곳에 두면 반드시 어긋난다.
/// 여기 있는 둘만 예외다 — 하나는 화면을 바꿔야 하고(업데이트 안내), 하나는 실패가 아니라 재시도다(대기열).
/// 로그인 서버의 열거형이 이 값을 그대로 쓰므로 숫자가 갈라질 수 없다.
/// </summary>
public static class LoginApiErrorCode
{
    /// <summary>클라이언트가 너무 낮은 버전이다. 업데이트 주소가 응답에 함께 온다.</summary>
    public const int ClientUpdateRequired = 35;

    /// <summary>정원이 차서 대기열에 섰다. 순번이 응답에 함께 오고, 잠시 뒤 같은 요청을 다시 보내면 된다.</summary>
    public const int LoginQueued = 36;

    /// <summary>같은 계정이 이미 대기열 SSE 스트림을 열고 있다(R10).</summary>
    public const int QueueStreamBusy = 37;
}

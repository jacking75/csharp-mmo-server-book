using SharedProtocol;

namespace GatewayServer.Handlers;

/// <summary>작업 스레드가 할 일. 한 세션의 일들은 들어온 순서대로 처리된다.</summary>
public enum FieldAdmissionKind
{
    Join,
    Leave,

    /// <summary>끊겼던 세션을 이어 붙인다. 결과를 클라이언트에 알린다.</summary>
    Resume,

    /// <summary>
    /// 입장이 확정된 뒤 Field에게 "이 세션은 아무것도 모른다"고 알려 시야를 처음부터 다시 받게 한다.
    /// 클라이언트에 돌려줄 응답은 없다.
    /// </summary>
    VisionReset,

    /// <summary>
    /// 입장이 확정되거나 맵을 옮긴 뒤 Redis 의 파티 명단을 지금 Field 에 넣는다. 새 Field 의 캐릭터는
    /// 빈 명단으로 시작하고, 끊겨 있던 동안의 파티 변화는 Field 에 닿지 못했기 때문이다.
    /// 클라이언트에 돌려줄 응답은 없다.
    /// </summary>
    PartySync,
}

/// <param name="HandoverFrom">
/// 비어 있지 않으면 <b>다른 Gateway 에게서 이어받는</b> 입장이다. 그 값이 이전 주인의 이름이고,
/// Field 는 지금 주인이 그 이름과 같을 때만 주인을 바꿔 준다.
/// </param>
public sealed record FieldAdmissionCommand(
    string SessionId,
    string AdmissionId,
    ConnectedUser User,
    FieldAdmissionKind Kind,
    long RouteEpoch,
    string ResumeToken = "",
    string HandoverFrom = "");

public sealed record FieldAdmissionWorkResult(
    string SessionId,
    string AdmissionId,
    FieldJoinResponse Response,
    bool Unavailable,
    bool IsLeave = false,
    string ResumeToken = "");

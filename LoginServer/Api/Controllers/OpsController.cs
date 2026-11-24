using System;
using System.Threading.Tasks;
using LoginServer.Application;
using LoginServer.Application.Services;
using Microsoft.AspNetCore.Mvc;

namespace LoginServer.Api.Controllers;

/// <summary>
/// 라이브 운영 API. 사내 도구만 부르는 경로라 게임 클라이언트의 인증(AuthToken)이 아니라
/// 운영 키 헤더로 막는다. 웹 관리자 UI는 만들지 않는다 — 이 API가 경계다.
///
/// 행위자(<c>X-Ops-Actor</c>)를 요구하는 이유는 감사 로그의 첫 칸이 "누가"이기 때문이다.
/// 키만으로 호출할 수 있게 두면 감사 로그가 전부 같은 이름으로 남아 쓸모가 없어진다.
///
/// 경로는 책임별 partial 파일에 나눠 둔다 — 서버 상태(점검·공지·증설 판단), 계정 제재,
/// 캐릭터·아이템 GM 명령, 치팅 관찰 기록 검토.
/// </summary>
[ApiController]
[Route("ops")]
public partial class OpsController : ControllerBase
{
    private const string KeyHeader = "X-Ops-Key";
    private const string ActorHeader = "X-Ops-Actor";

    private readonly OpsService _service;
    private readonly OpsKeys _keys;

    public OpsController(OpsService service, OpsKeys keys)
    {
        _service = service;
        _keys = keys;
    }

    // 키 비교는 상수 시간으로 한다. 어디까지 맞았는지가 응답 시간으로 새어 나가지 않게(S02와 같은 이유).
    // 사람별 키로 들어오면 행위자는 키 주인으로 고정된다. 공용 키로 들어오면 요청 헤더의 이름을 쓴다(자기 신고).
    private bool TryAuthorize(out String actor)
    {
        actor = String.Empty;
        if (!Request.Headers.TryGetValue(KeyHeader, out var key))
        {
            return false;
        }

        var identity = _keys.Authenticate(key.ToString());
        if (identity is null)
        {
            return false;
        }

        if (identity.Length > 0)
        {
            actor = identity;
            return true;
        }

        var claimed = ClaimedActor();
        if (String.IsNullOrWhiteSpace(claimed) || claimed.Length > OpsKeys.MaxActorLength)
        {
            return false;
        }

        actor = claimed;
        return true;
    }

    private String ClaimedActor() => Request.Headers.TryGetValue(ActorHeader, out var value) ? value.ToString() : String.Empty;

    /// <summary>인증 실패를 감사 로그에 남기고 401을 돌려준다. 응답 본문에는 이유를 싣지 않는다.</summary>
    private async Task<IActionResult> DenyAsync()
    {
        await _service.AuditDeniedAsync(ClaimedActor(), Request.Method, Request.Path.Value ?? String.Empty,
            HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        return Unauthorized();
    }
}

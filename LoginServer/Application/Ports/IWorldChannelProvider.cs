using System.Collections.Generic;

namespace LoginServer.Application.Ports;

/// <summary>
/// 이 월드에 지금 열려 있는 채널 번호(X01·X02).
///
/// 채널은 설정이 아니라 <b>지금 떠 있는 Field</b>가 정한다. 그래서 목록의 원본은 등록소이고,
/// 로그인 서버는 그것을 읽어 클라이언트에게 고를 것을 보여 줄 뿐이다.
/// 채널을 하나 더 열려면 Field 를 한 대 더 띄우면 된다 — 어느 설정 파일도 고치지 않는다.
/// </summary>
public interface IWorldChannelProvider
{
    IReadOnlyList<int> ChannelsOf(int worldId);
}

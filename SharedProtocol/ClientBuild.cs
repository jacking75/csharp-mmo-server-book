namespace SharedProtocol;

/// <summary>
/// 클라이언트 빌드 버전(X05).
///
/// 프로토콜 버전(<see cref="PacketHeader.ProtocolVersion"/>)과 다른 것이다. 그쪽은 "패킷 배치가 맞는가"이고
/// 이쪽은 "콘텐츠가 맞는가"다. 패킷 한 줄 안 바뀌어도 맵·아이템 자료가 바뀌면 옛 클라이언트는 틀린 화면으로 논다.
///
/// 서버는 <c>ClientAccess:MinimumClientVersion</c> 과 견줘 낮으면 업데이트 주소와 함께 거절한다.
/// 클라이언트 자료를 바꾸는 배포에서 이 값을 올린다.
/// </summary>
public static class ClientBuild
{
    public const string Version = "1.3.1";
}

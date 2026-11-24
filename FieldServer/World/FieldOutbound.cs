using SharedProtocol;
using System.Buffers;

namespace FieldServer.World;

/// <summary>Gateway 링크가 한 번에 가져가는 것들.</summary>
public sealed record FieldOutbound(FieldTransferRequest[] Transfers, RoutedPublicPacket[] Packets);

/// <summary>
/// Gateway 로 넘길 클라이언트 패킷 하나.
///
/// <paramref name="Buffer"/> 는 <see cref="ArrayPool{T}"/> 에서 빌린 것이라 <paramref name="Length"/> 보다 클 수 있다.
/// 링크로 나가는 것도, 돌려줄 때 세는 것도 언제나 <paramref name="Length"/> 다.
/// 보낸 쪽(FieldGameServer)이 프레임을 쓴 뒤 곧바로 반납한다.
/// </summary>
public sealed record RoutedPublicPacket(string GatewayInstanceId, string SessionId, string AdmissionId, long RouteEpoch,
    byte[] Buffer, int Length, long EnqueuedAt);

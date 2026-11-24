using System;
using System.Threading;
using System.Threading.Tasks;

using MemoryPack;

using GatewayServer.Networking;
using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Handlers;

/// <summary>
/// Gateway의 종료 절차. 순서가 전부다.
///   1. readiness가 이미 false다(ServiceDrainService가 먼저 표시한다) — 앞단이 새 접속을 보내지 않는다.
///   2. 접속자에게 종료를 알린다. 클라이언트는 "서버 점검"으로 안내할 수 있다.
///   3. 입장을 Field에 반납해 캐릭터를 저장하고 Redis 계정 락을 푼다. 여기서 기다린다.
///   4. 연결을 닫는다. 이 시점의 종료는 클라이언트에게 이유가 분명한 종료다.
/// </summary>
public sealed class GatewayDrainService(FieldAdmissionProcessor admissions, ClientConnectionRegistry connections)
{
    public async Task DrainAsync(CancellationToken token)
    {
        await admissions.DrainAsync(Notify, token);

        foreach (var (sessionId, _) in connections.Snapshot())
        {
            connections.Close(sessionId);
        }
    }

    /// <param name="handedOver">
    /// true 이면 이 사람의 입장은 아직 살아 있고 다른 Gateway 가 이어받는다.
    /// 클라이언트는 재개 토큰으로 곧바로 다시 붙으면 되고, 로그인부터 다시 할 필요가 없다.
    /// </param>
    private void Notify(string sessionId, bool handedOver)
    {
        var result = handedOver ? GatewayErrorCode.GatewayHandover : GatewayErrorCode.ServerShuttingDown;
        var data = MemoryPackSerializer.Serialize(new ForceCloseNotification { Result = (short)result });
        PacketHeader.Write(data, PacketId.ForceClose);
        connections.Send(sessionId, data);
    }
}

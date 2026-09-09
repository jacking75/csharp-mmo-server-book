using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;

using GatewayServer.Protocol;

namespace GatewayServer;

// Gateway의 게임 지표.
// 계기(gauge)는 값을 가진 쪽이 직접 등록한다. 미터가 PacketDispatcher·ClientConnectionRegistry를 참조하면
// 그쪽도 미터를 참조하므로 순환 의존이 된다.
public sealed class GatewayMetrics
{
    public const string MeterName = "MMORPG.Gateway";

    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _packets;
    private readonly Counter<long> _auth;
    private readonly Counter<long> _rateLimited;
    private readonly Counter<long> _resumed;
    private readonly Counter<long> _forwardDropped;

    public GatewayMetrics()
    {
        _packets = _meter.CreateCounter<long>("gateway.packets", "{packet}",
            "샤드 스레드가 처리한 패킷 수. 초당 처리율은 rate()로 본다.");
        _auth = _meter.CreateCounter<long>("gateway.auth", "{attempt}",
            "로그인 결과 수. 인증 실패율은 result 라벨로 나눠 본다.");
        _rateLimited = _meter.CreateCounter<long>("gateway.rate.limited", "{packet}",
            "유입 제한에 걸려 버린 패킷 수. 종류는 kind 라벨로 나눈다(S03).");
        _resumed = _meter.CreateCounter<long>("gateway.session.resumed", "{session}",
            "재접속으로 이어 붙인 세션 수. result 라벨로 성공·실패를 나눈다(N05).");
        _forwardDropped = _meter.CreateCounter<long>("gateway.forward.dropped", "{packet}",
            "보낼 세션을 찾지 못해 버린 Field 패킷 수. 0이 아니면 시야 갱신이 조용히 사라지고 있다는 뜻이다.");
    }

    public void PacketProcessed() => _packets.Add(1);

    public void AuthCompleted(GatewayErrorCode result)
        => _auth.Add(1, new TagList { { "result", result.ToString() } });

    public void ForwardDropped() => _forwardDropped.Add(1);

    public void RateLimited(string kind) => _rateLimited.Add(1, new TagList { { "kind", kind } });

    public void SessionResumed(bool succeeded) => _resumed.Add(1, new TagList { { "result", succeeded ? "ok" : "rejected" } });

    public void ObserveSessions(Func<int> read)
        => _meter.CreateObservableGauge("gateway.sessions", read, "{session}", "접속해 있는 클라이언트 세션 수.");

    public void ObserveShardQueueDepth(Func<IEnumerable<Measurement<int>>> read)
        => _meter.CreateObservableGauge("gateway.queue.depth", read, "{packet}", "샤드별 패킷 큐에 쌓인 수.");

    public void ObserveFieldLinks(Func<IEnumerable<Measurement<int>>> read)
        => _meter.CreateObservableGauge("gateway.field.link", read, "{link}", "맵별 Field 게임 링크 연결 여부(1=연결).");
}

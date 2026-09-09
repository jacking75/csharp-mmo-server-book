using System;
using System.Collections.Generic;
using System.Linq;

namespace GatewayServer;

public sealed class FieldRouteOptions
{
    public int MapId { get; set; }
    public string FieldInstanceName { get; set; } = string.Empty;
    public string HttpBaseUrl { get; set; } = string.Empty;
    public string TcpHost { get; set; } = string.Empty;
    public int TcpPort { get; set; }
}

// appsettings.json 의 "Gateway" 섹션에 대응한다.
public sealed class GatewayOptions
{
    public string Name { get; set; }
    public int Port { get; set; }
    public int MaxConnectionNumber { get; set; }
    public int MaxRequestLength { get; set; }
    public int ReceiveBufferSize { get; set; }
    public int SendBufferSize { get; set; }

    // Token Redis 접속 문자열. 로그인 서버가 발급한 EnterFieldToken 검증에 쓴다.
    public string Redis { get; set; }

    // 패킷 처리 워커 스레드 수. 0 이하이면 CPU 코어 수를 사용한다.
    public int PacketThreadCount { get; set; }

    // Redis 조회 워커 스레드 수. 0 이하이면 2를 사용한다. 블로킹 조회라 RTT에 비례해 늘린다.
    public int RedisThreadCount { get; set; }

    // 접속 후 이 시간(초) 안에 로그인하지 못한 세션을 끊는다. 0 이하이면 10초.
    public int AuthTimeoutSeconds { get; set; }

    // 샤드 큐 하나가 이 개수를 넘으면 유입 세션을 끊어 메모리 폭주를 막는다. 0 이하이면 10000.
    public int PacketQueueSoftLimit { get; set; }

    public int WorldId { get; set; }

    // 게임 로그(O06)를 보낼 곳. Gateway는 DB에 직접 붙지 않으므로 접속·종료 기록을 DBWorker에 맡긴다.
    public string DbWorkerUrl { get; set; }
    public string DbWorkerInternalKey { get; set; }

    public string FieldServerUrl { get; set; }
    public string FieldInternalKey { get; set; }
    public int FieldAdmissionQueueCapacity { get; set; }
    public int FieldAdmissionWorkerCount { get; set; }
    public int FieldAdmissionTimeoutSeconds { get; set; }
    public int FieldRenewIntervalSeconds { get; set; }
    public int FieldRenewConfirmationSeconds { get; set; }
    public int AccountLeaseSeconds { get; set; } = 20;

    // 끊긴 세션을 이어 붙일 수 있는 시간(초). 이 시간 동안 캐릭터는 월드에 남아 있다(N05).
    // Field 쪽 ResumeGraceSeconds와 뜻이 같지만, 실제로 붙잡아 두는 주체는 Gateway다.
    public int ResumeGraceSeconds { get; set; } = 60;

    // 세션 하나가 초당 보낼 수 있는 패킷 수(S03). 종류별로 나눈다.
    public int MoveInputRatePerSecond { get; set; } = 40;
    public int ActionRatePerSecond { get; set; } = 20;
    public int QueryRatePerSecond { get; set; } = 5;

    // 채팅은 따로 센다(C01). 조회와 같은 버킷에 두면 화면 한 번 열 때 채팅이 막히고,
    // 반대로 채팅에 맞춰 조회 한도를 올리면 목록 조회가 남용 통로가 된다.
    public int ChatRatePerSecond { get; set; } = 2;

    /// <summary>채팅에서 가릴 낱말. 기획 자료라 설정으로 뺀다 — 바꾸려고 재배포하지 않기 위해서다.</summary>
    public List<string> BannedWords { get; set; } = [];

    // 제한을 이만큼 넘긴 세션은 끊는다. 화면 전환처럼 잠깐 몰리는 정상 동작과 구분하기 위한 여유다.
    public int RateLimitViolationsBeforeClose { get; set; } = 200;
    public string FieldGameHost { get; set; } = "127.0.0.1";
    public int FieldGamePort { get; set; } = 25219;
    public List<FieldRouteOptions> FieldRoutes { get; set; } = [];

    // Gateway는 웹 호스트가 아니라 /metrics·/health를 열 리스너를 따로 세운다(SharedObservability.AdminEndpointHost).
    // 그 포트는 게임 포트에서 유도한다. 로컬은 한 바이너리를 Gateway 3프로세스로 띄우면서 Gateway:Port만 바꾸므로,
    // 설정 파일에 고정 포트를 두면 세 프로세스가 같은 포트를 잡아 충돌한다.
    public int AdminPort => Port + 1000;

    public void Validate()
    {
        if (WorldId <= 0) throw new InvalidOperationException("Gateway:WorldId is invalid.");
        if (Port is < 1 or > 65535) throw new InvalidOperationException("Gateway:Port is invalid.");
        if (string.IsNullOrWhiteSpace(Redis)) throw new InvalidOperationException("Gateway:Redis is required.");
        if (string.IsNullOrWhiteSpace(FieldInternalKey)) throw new InvalidOperationException("Gateway:FieldInternalKey is required.");
        if (FieldAdmissionQueueCapacity <= 0 || FieldAdmissionWorkerCount <= 0 || FieldAdmissionTimeoutSeconds <= 0)
            throw new InvalidOperationException("Gateway Field admission settings are invalid.");
        if (FieldRenewIntervalSeconds <= 0 || FieldRenewConfirmationSeconds <= 0 || FieldRenewConfirmationSeconds >= AccountLeaseSeconds)
            throw new InvalidOperationException("Gateway Field renewal settings are invalid.");
        if (ResumeGraceSeconds is < 0 or > 600) throw new InvalidOperationException("Gateway:ResumeGraceSeconds is invalid.");
        if (MoveInputRatePerSecond < 1 || ActionRatePerSecond < 1 || QueryRatePerSecond < 1 || ChatRatePerSecond < 1
            || RateLimitViolationsBeforeClose < 1)
            throw new InvalidOperationException("Gateway rate limit settings are invalid.");
        if (!Uri.TryCreate(DbWorkerUrl, UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(DbWorkerInternalKey))
            throw new InvalidOperationException("Gateway:DbWorkerUrl and Gateway:DbWorkerInternalKey are required.");
        if (FieldRoutes.Count == 0) throw new InvalidOperationException("Gateway:FieldRoutes is required.");
        if (FieldRoutes.Any(route => route.MapId <= 0 || string.IsNullOrWhiteSpace(route.FieldInstanceName)
            || !Uri.TryCreate(route.HttpBaseUrl, UriKind.Absolute, out _)
            || string.IsNullOrWhiteSpace(route.TcpHost) || route.TcpPort is < 1 or > 65535)
            || FieldRoutes.Select(route => route.MapId).Distinct().Count() != FieldRoutes.Count)
            throw new InvalidOperationException("Gateway:FieldRoutes contains an invalid or duplicate route.");
    }
}

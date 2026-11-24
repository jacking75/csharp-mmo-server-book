using System;
using System.Collections.Generic;
using System.Linq;

namespace GatewayServer;

/// <summary>
/// Field 한 대로 가는 길. 설정이 아니라 등록소에서 온다 —
/// <see cref="GatewayServer.Field.FieldRouteDiscovery"/> 가 <c>ServiceRegistration</c> 을 이 모양으로 옮긴다.
/// </summary>
public sealed class FieldRouteOptions
{
    public int MapId { get; set; }

    /// <summary>같은 맵을 나눠 맡은 Field 를 구분하는 번호. 맵 번호만으로는 더 이상 하나로 좁혀지지 않는다.</summary>
    public int ChannelId { get; set; } = 1;

    public string FieldInstanceName { get; set; } = string.Empty;
    public string HttpBaseUrl { get; set; } = string.Empty;
    public string TcpHost { get; set; } = string.Empty;
    public int TcpPort { get; set; }

    public bool IsValid() => MapId > 0 && ChannelId > 0 && !string.IsNullOrWhiteSpace(FieldInstanceName)
        && Uri.TryCreate(HttpBaseUrl, UriKind.Absolute, out _) && !string.IsNullOrWhiteSpace(TcpHost) && TcpPort is >= 1 and <= 65535;

    /// <summary>주소가 같은가. 등록소가 같은 자리에 다른 프로세스를 올렸으면 링크를 다시 맺어야 한다.</summary>
    public bool SameEndpoint(FieldRouteOptions other)
        => HttpBaseUrl == other.HttpBaseUrl && TcpHost == other.TcpHost && TcpPort == other.TcpPort
        && FieldInstanceName == other.FieldInstanceName;
}

// appsettings.json 의 "Gateway" 섹션에 대응한다.
public sealed class GatewayOptions
{
    public string Name { get; set; }
    public int Port { get; set; }
    public int MaxConnectionNumber { get; set; }

    // 한 주소(IP)가 동시에 열 수 있는 연결 수. 총수만 제한하면 한 주소가 슬롯을 전부 채울 수 있다.
    // 프록시·NAT 뒤의 클라이언트는 한 주소로 보이므로 공용 망을 받는 배치에서는 올린다.
    public int MaxConnectionsPerAddress { get; set; } = 20;

    // 한 주소가 1분에 시킬 수 있는 손교환 수. 손교환 한 번이 키쌍 생성과 RSA 서명을 일으킨다.
    public int MaxHandshakesPerAddressPerMinute { get; set; } = 60;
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

    // 게임 로그를 보낼 곳. Gateway는 DB에 직접 붙지 않으므로 접속·종료 기록을 DBWorker에 맡긴다.
    public string DbWorkerUrl { get; set; }
    public string DbWorkerInternalKey { get; set; }

    public string FieldInternalKey { get; set; }

    // Redis에 올라가는 값의 서명 키. 값을 만드는 쪽과 읽는 쪽만 같은 키를 갖는다.
    // 티켓은 Login↔Gateway, 운영 명령은 Login↔Gateway, 채팅·파티 방송은 Gateway끼리다.
    public string TicketSigningKey { get; set; }
    public string OpsBusKey { get; set; }
    public string GatewayBusKey { get; set; }
    public int FieldAdmissionQueueCapacity { get; set; }
    public int FieldAdmissionWorkerCount { get; set; }
    public int FieldAdmissionTimeoutSeconds { get; set; }
    public int FieldRenewIntervalSeconds { get; set; }
    public int AccountLeaseSeconds { get; set; } = 20;

    /// <summary>
    /// 내려갈 때 넘긴 입장이 이어받히기를 기다리는 시간(초).
    ///
    /// 이 동안 Field lease 와 계정 lease 를 계속 밀어 준다. 클라이언트가 다른 Gateway 로 붙는 데
    /// 보통 1~2초면 되므로 그보다 넉넉하되, Field lease 시한(기본 15초)보다는 짧아야 한다 —
    /// 그보다 길게 잡아 봐야 Field 가 먼저 캐릭터를 걷어간다.
    /// </summary>
    public int HandoverWaitSeconds { get; set; } = 8;

    // 끊긴 세션을 이어 붙일 수 있는 시간(초). 이 시간 동안 캐릭터는 월드에 남아 있다.
    // 붙잡아 두는 주체는 Gateway다(Field는 이 값을 모르고, Gateway가 lease를 계속 밀어 주는 동안만 월드에 남긴다).
    public int ResumeGraceSeconds { get; set; } = 60;

    // 세션 하나가 초당 보낼 수 있는 패킷 수. 종류별로 나눈다.
    // 이동은 Field의 PlayerState.SetInput 한도(초당 30)보다 크면 안 된다. 크면 Gateway를 통과한 정상 입력이
    // Field에서 한도 위반으로 쌓여 이동이 영구 차단된다.
    public int MoveInputRatePerSecond { get; set; } = 30;
    public int ActionRatePerSecond { get; set; } = 20;
    public int QueryRatePerSecond { get; set; } = 5;

    // 채팅은 따로 센다. 조회와 같은 버킷에 두면 화면 한 번 열 때 채팅이 막히고,
    // 반대로 채팅에 맞춰 조회 한도를 올리면 목록 조회가 남용 통로가 된다.
    public int ChatRatePerSecond { get; set; } = 2;

    /// <summary>채팅에서 가릴 낱말. 기획 자료라 설정으로 뺀다 — 바꾸려고 재배포하지 않기 위해서다.</summary>
    public List<string> BannedWords { get; set; } = [];

    // 제한을 이만큼 넘긴 세션은 끊는다. 화면 전환처럼 잠깐 몰리는 정상 동작과 구분하기 위한 여유다.
    public int RateLimitViolationsBeforeClose { get; set; } = 200;

    // 위반 횟수는 이 시간 안의 것만 센다. 수명 내내 누적하면 오래 접속한 정상 사용자도 언젠가 끊긴다.
    public int RateLimitViolationWindowSeconds { get; set; } = 60;

    // Field 주소는 여기 없다. 등록소(Redis)가 알려 준다 — 설정에 적어 두면 Field 를 한 대 더 띄울 때마다
    // Gateway 를 다시 띄워야 하고, 그 순간 접속자가 전부 끊긴다.

    /// <summary>등록소를 다시 읽는 주기(초). 짧을수록 새 Field 를 빨리 알아보고, Redis 조회가 그만큼 잦아진다.</summary>
    public int FieldDiscoveryIntervalSeconds { get; set; } = 3;

    // Gateway는 웹 호스트가 아니라 /metrics·/health를 열 리스너를 따로 세운다(SharedObservability.AdminEndpointHost).
    // 그 포트는 게임 포트에서 유도한다. 로컬은 한 바이너리를 Gateway 3프로세스로 띄우면서 Gateway:Port만 바꾸므로,
    // 설정 파일에 고정 포트를 두면 세 프로세스가 같은 포트를 잡아 충돌한다.
    public int AdminPort => Port + 1000;

    public void Validate()
    {
        if (WorldId <= 0)
        {
            throw new InvalidOperationException("Gateway:WorldId is invalid.");
        }

        if (Port is < 1 or > 65535)
        {
            throw new InvalidOperationException("Gateway:Port is invalid.");
        }

        if (string.IsNullOrWhiteSpace(Redis))
        {
            throw new InvalidOperationException("Gateway:Redis is required.");
        }

        if (string.IsNullOrWhiteSpace(FieldInternalKey))
        {
            throw new InvalidOperationException("Gateway:FieldInternalKey is required.");
        }

        if (string.IsNullOrWhiteSpace(TicketSigningKey) || string.IsNullOrWhiteSpace(OpsBusKey) || string.IsNullOrWhiteSpace(GatewayBusKey))
        {
            throw new InvalidOperationException("Gateway:TicketSigningKey, Gateway:OpsBusKey and Gateway:GatewayBusKey are required.");
        }

        if (FieldAdmissionQueueCapacity <= 0 || FieldAdmissionWorkerCount <= 0 || FieldAdmissionTimeoutSeconds <= 0)
        {
            throw new InvalidOperationException("Gateway Field admission settings are invalid.");
        }

        if (FieldRenewIntervalSeconds <= 0 || FieldRenewIntervalSeconds >= AccountLeaseSeconds)
        {
            throw new InvalidOperationException("Gateway Field renewal settings are invalid.");
        }

        if (ResumeGraceSeconds is < 0 or > 600)
        {
            throw new InvalidOperationException("Gateway:ResumeGraceSeconds is invalid.");
        }

        if (HandoverWaitSeconds is < 0 or > 30)
        {
            throw new InvalidOperationException("Gateway:HandoverWaitSeconds is invalid.");
        }

        if (MaxConnectionsPerAddress < 1 || MaxHandshakesPerAddressPerMinute < 1)
        {
            throw new InvalidOperationException("Gateway per-address limits are invalid.");
        }

        if (MoveInputRatePerSecond < 1 || ActionRatePerSecond < 1 || QueryRatePerSecond < 1 || ChatRatePerSecond < 1
            || RateLimitViolationsBeforeClose < 1 || RateLimitViolationWindowSeconds < 1)
        {
            throw new InvalidOperationException("Gateway rate limit settings are invalid.");
        }

        if (!Uri.TryCreate(DbWorkerUrl, UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(DbWorkerInternalKey))
        {
            throw new InvalidOperationException("Gateway:DbWorkerUrl and Gateway:DbWorkerInternalKey are required.");
        }

        if (FieldDiscoveryIntervalSeconds is < 1 or > 60)
        {
            throw new InvalidOperationException("Gateway:FieldDiscoveryIntervalSeconds is invalid.");
        }
    }
}

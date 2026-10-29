# 10장 Gateway 접속과 Field 입장

> 이 장은 클라이언트 손에 **입장 티켓**이 쥐어진 순간에서 시작해, 캐릭터가 Field 서버의 월드에 **실제로 서 있게 되는** 순간에서 끝난다. 그 사이에 Gateway와 Field가 무엇을 확인하고, 무엇을 붙잡고, 어디서 실패하면 무엇을 되돌리는지를 코드로 따라간다.

**먼저 알고 오면 좋은 것**: TCP 연결과 패킷(2·4장), 서버가 여러 종류로 나뉜다는 것(3장), Redis의 `SET`·`GET`·TTL. 모르면 9장을 먼저 읽어도 된다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. `LoginRequest` 하나가 Gateway 안의 어떤 스레드와 Redis·Field·DBWorker를 거쳐 `FieldEnterResponse`가 되는가.
2. 입장 도중 어디서 서버가 죽거나 응답이 사라져도 "붙잡은 것"이 영영 남지 않는 이유.
3. 이 저장소가 입장 절차에서 학습용으로 단순화한 곳과 상용이라면 더 해야 할 일.

---

## 10.1 이 장에서 풀 문제

"접속한다"는 말은 사실 여러 일이 묶인 말이다. 버튼 하나로 캐릭터가 마을에 나타나지만, 서버 안에서는 다음 질문이 차례로 풀려야 한다.

- **이 사람이 정말 그 계정 주인인가?** 클라이언트가 보낸 `AccountId`는 믿을 수 없다. 그래서 로그인 서버가 미리 발급한 **일회용 티켓**을 내밀게 한다.
- **같은 계정이 두 곳에서 동시에 들어오지 않는가?** 한 캐릭터가 두 곳에서 움직이면 아이템 복제 같은 사고의 출발점이 된다.
- **이 캐릭터를 쓸 수 있는 곳이 하나뿐인가?** 캐릭터 저장 데이터에는 "지금 내가 쓰는 중"이라는 표시(writer lease)가 있어야 한다.
- **자리가 있는가?** Field 한 대가 받을 캐릭터 수에는 상한이 있다.
- **중간에 무엇이 죽어도 뒤처리가 되는가?** 티켓은 이미 썼고 계정은 이미 잠갔는데 Field가 응답하지 않는다면? 이 "반쯤 끝난 상태"가 남으면 사용자는 한동안 로그인조차 못 한다.

앞의 네 질문은 비교적 쉽다. 어려운 것은 마지막이다. **상용 서버의 품질은 정상 경로가 아니라 실패 경로에서 갈린다.** 이 장의 절반을 "실패했을 때 일어나는 일"에 쓰는 이유다.

> **앞 장 요약 (7~9장)**: 클라이언트는 LoginServer에 로그인하고(7장), 월드와 캐릭터를 골라(8장) `EnterField`를 요청한다. LoginServer는 Redis에 **일회용 입장 티켓**을 30초 동안 저장하고 티켓과 Gateway 주소를 돌려준다(9장). 티켓 안에는 계정·캐릭터·월드·채널·맵·닉네임이 들어 있다. 이 장은 클라이언트가 그 티켓을 들고 Gateway에 TCP로 접속한 뒤부터 시작한다.

---

## 10.2 큰 그림

### 10.2.1 한눈에 보는 흐름

파란 점이 지금 움직이는 패킷이다. 정지해서 봐도 번호 순서대로 읽힌다.

![티켓을 받은 뒤 Field 입장까지 패킷이 이동하는 열 단계](../images/ch10-admission-flow.svg)

1. 클라이언트가 `LoginRequest`에 계정 ID와 티켓을 담아 Gateway로 보낸다.
2. Gateway가 Redis에서 Lua 스크립트를 한 번 실행해 **티켓을 소비**하고 **계정 lease**를 잡는다.
3. Redis가 티켓 내용과 방금 만든 owner 값을 돌려준다.
4. Gateway가 `LoginResponse(0)`을 보낸다. "티켓이 유효하다"는 뜻일 뿐 아직 월드에 들어간 것이 아니다.
5. Gateway가 담당 Field에 HTTP로 `join`을 요청한다.
6. Field가 DBWorker에 **writer lease**를 요청한다.
7. DBWorker가 캐릭터 저장 상태와 lease 번호(`OwnerEpoch`)를 돌려준다.
8. Field가 입장 항목을 등록하고 스폰 위치를 답한다.
9. Gateway가 `FieldEnterResponse`를 보낸다. 클라이언트는 **이 패킷을 받아야** 필드 화면을 연다.
10. Gateway가 Field에 시야(AOI)를 처음부터 다시 보내라고 알린다.

### 10.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **티켓** (`EnterFieldToken`) | LoginServer가 발급한 일회용 입장권. 30초 안에 한 번만 쓴다 | Redis `field-ticket:{해시}` |
| **계정 lease** | "이 계정은 지금 한 Gateway가 쓰는 중"이라는 시한부 표시. 중복 접속을 막는다 | Redis `online-account:{계정}` |
| **admission(입장)** | 한 캐릭터가 특정 Field의 자리를 차지하는 절차와 그 기록. `AdmissionId`로 구분한다 | Gateway 메모리, Field `AdmissionRegistry` |
| **writer lease** | 캐릭터 DB 상태를 고칠 수 있는 Field의 시한부 권리 | DB `CharacterRuntime` |
| **pending / active** | Gateway가 입장 기록을 두 칸으로 나눠 든다. 결과를 기다리면 pending, 확정되면 active | `FieldAdmissionProcessor` |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. lease는 도서관 대출과 같다. 반납을 잊어도 기간이 지나면 책은 다시 빌릴 수 있게 된다.

### 10.2.3 Gateway 안의 스레드

흐름을 읽으려면 코드가 **어느 스레드에서** 도는지 알아야 한다. 느린 일(Redis, HTTP)이 빠른 일(패킷 처리)을 막지 않도록 Gateway는 일을 나눠 맡긴다.

![Gateway 안의 스레드와 큐 지도](../images/ch10-gateway-threads.svg)

- **세션 상태는 한 스레드만 바꾼다.** `PacketDispatcher`는 세션 ID의 해시로 샤드를 정하고, 한 세션의 패킷은 늘 같은 샤드 스레드에서 차례로 처리된다. 그래서 한 세션 안에서는 잠금 없이 순서가 지켜진다.
- **느린 일은 다른 스레드가 하고 결과를 "내부 패킷"으로 되돌린다.** Redis 조회도 Field 호출도 결과가 같은 세션의 샤드로 돌아온다. 스레드끼리 상태를 공유하지 않고 메시지를 주고받는 방식이며 6부(24·26장)에서 깊이 다룬다.

같은 이야기를 참여자가 **스레드**인 시퀀스로 다시 그리면 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant S as 샤드 스레드<br/>(패킷 처리)
  participant R as Redis 스레드
  participant W as 입장 워커 스레드
  participant X as Redis 서버
  participant F as Field 서버
  S->>R: TokenLookupRequest 큐에 넣기
  R->>X: Lua 실행 (블로킹)
  X-->>R: 결과
  R-->>S: TokenLookupResult 내부 패킷
  Note over S: 검증 후 pending에 등록
  S->>W: Join 명령 큐에 넣기
  W->>F: POST /internal/field/join (블로킹)
  F-->>W: join 응답
  W-->>S: FieldAdmissionResult 내부 패킷
  Note over S: 응답 전송 후 active로 이동
```

---

## 10.3 코드 따라가기

### 10.3.1 접속: 인증 전 연결은 오래 두지 않는다

TCP 접속과 암호화 손교환(5장)이 끝나도 이 연결은 **누구인지 모르는 연결**이다. 인증 안 하는 연결이 자리만 차지하지 않도록 Gateway는 5초마다 훑어서 10초 안에 로그인하지 못한 연결을 끊는다.

```csharp
    private void Sweep()
    {
        try
        {
            // 접속 시각은 레지스트리가 UTC로 기록하므로 UTC로 비교한다.
            var deadline = DateTime.UtcNow - _timeout;

            foreach (var (sessionId, connectedAtUtc) in _connections.Snapshot())
            {
                if (connectedAtUtc < deadline && _users.Find(sessionId) == null)
                {
                    _logger.LogInformation("미인증 세션 {SessionId} 타임아웃 종료", sessionId);
                    _connections.Close(sessionId);
                }
            }
        }
        catch (Exception ex)
        {
            // Timer 콜백의 미처리 예외는 프로세스를 죽인다. 반드시 여기서 삼킨다.
            _logger.LogError(ex, "미인증 세션 정리 중 예외");
        }
    }
```
*`GatewayServer/Networking/AuthTimeoutMonitor.cs:46-67`*

접속한 지 오래됐고(`connectedAtUtc < deadline`) 사용자 등록이 없는(`_users.Find(...) == null`) 세션만 닫는다. 이 메서드 전체는 `try/catch`로 감싸져 있다(62~67행). `Timer` 콜백에서 처리하지 않은 예외가 나면 **프로세스가 죽기** 때문이다. 백그라운드 타이머에서는 항상 예외를 삼키고 기록한다.

### 10.3.2 `LoginRequest` 받기

패킷은 단순하다. `SharedProtocol/Messages.cs:50-55`의 `LoginRequest`에는 `AccountId`와 `EnterFieldToken` 둘뿐이다. **캐릭터 ID가 없다**는 점이 요점이다. 어떤 캐릭터로 들어갈지는 클라이언트가 말하는 것이 아니라 티켓 안에 이미 들어 있다.

처리기 `LoginHandler`의 첫 단계는 검사하고 Redis 스레드에 조회를 넘기는 것이다.

```csharp
    private void HandleLoginRequest(NetworkPacket packet)
    {
        var sessionId = packet.SessionId;

        // 버전 협상은 로그인 한 번으로 끝낸다. 이후 패킷은 같은 클라이언트가 보내므로 매번 볼 이유가 없다.
        if (!AcceptProtocolVersion(sessionId, packet)) return;

        // 이미 로그인했거나 조회가 진행 중이면 중복 요청이다.
        if (_users.Find(sessionId) != null || !_pendingLogins.TryAdd(sessionId, 0))
        {
            Reply(sessionId, GatewayErrorCode.AlreadyLoggedIn);
            return;
        }

        var request = MemoryPackSerializer.Deserialize<LoginRequest>(packet.Data);
        if (request is null || request.AccountId <= 0 || string.IsNullOrWhiteSpace(request.EnterFieldToken))
        {
            _pendingLogins.TryRemove(sessionId, out _);
            Reply(sessionId, GatewayErrorCode.InvalidEnterFieldToken);
            _connections.Close(sessionId);
            return;
        }

        // Redis 조회는 전용 스레드에 맡기고 여기서는 블로킹하지 않는다. 결과는 내부 패킷으로 돌아온다.
        if (!_redis.Enqueue(new TokenLookupRequest(sessionId, request.AccountId, request.EnterFieldToken)))
        {
            _pendingLogins.TryRemove(sessionId, out _);
            Reply(sessionId, GatewayErrorCode.TokenLookupFailed);
            _connections.Close(sessionId);
        }
    }
```
*`GatewayServer/Handlers/LoginHandler.cs:66-96`*

- **71행** 프로토콜 버전이 서버와 다르면 강제 업데이트를 알리고 끊는다. 다른 배치의 패킷을 계속 읽으면 엉뚱한 값을 조용히 믿게 된다.
- **74행** 이미 로그인했거나 `_pendingLogins`에 있으면(조회 중) 거절한다. `TryAdd`가 **검사와 등록을 한 번에** 하므로 같은 세션이 요청을 연달아 보내도 하나만 통과한다. 없으면 `LoginRequest` 1,000개로 Redis 큐를 부풀릴 수 있다.
- **80~87행** 역직렬화 결과가 null이거나 `AccountId <= 0`이거나 티켓이 비면 거절하고 **연결을 끊는다**. 정상 클라이언트는 이런 패킷을 보내지 않는다.
- **90~95행** 조회를 전용 스레드 큐에 넣고 기다리지 않는다. 큐에 못 넣으면 `TokenLookupFailed`로 답하고 끊는다.

### 10.3.3 Redis 스레드와 티켓 소비

Redis 스레드는 큐에서 요청을 꺼내 티켓을 소비하고, 결과를 내부 패킷으로 만들어 **같은 세션의 샤드**에 넣는다.

```csharp
            TokenLookupResult result;
            try
            {
                result = new TokenLookupResult(request.SessionId, request.AccountId,
                    _tokenStore.Consume(request.AccountId, request.EnterFieldToken));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Redis 처리 중 예외 Account={AccountId}", request.AccountId);
                result = new TokenLookupResult(request.SessionId, request.AccountId,
                    new TicketConsumeResult(null, string.Empty, true, false));
            }

            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.TokenLookupResult, request.SessionId, result));
```
*`GatewayServer/Redis/RedisProcessor.cs:86-99`*

불변식은 "요청 1건에 결과 1건"이다. 결과를 빠뜨리면 클라이언트는 응답을 영영 못 받고 Gateway는 `_pendingLogins`에 그 세션을 영영 남긴다. 그래서 예외가 나도 `StoreError = true`인 결과를 반드시 만든다. 실제 소비는 `RedisTokenStore.Consume`이다.

```csharp
    public TicketConsumeResult Consume(long accountId, string ticket)
    {
        try
        {
            var owner = Guid.NewGuid().ToString("N");
            var result = (RedisResult[])_connection.GetDatabase().ScriptEvaluate(ConsumeScript,
                [$"field-ticket:{TokenHash(ticket)}", $"login-generation:{accountId}", $"online-account:{accountId}"], [owner, _leaseMilliseconds, accountId]);
            var code = result is { Length: > 0 } ? (long)result[0] : -1;
            if (code != 4 || result.Length != 2) return new(null, string.Empty, false, false);
            return TryParseTicket((string)result[1]!, _ticketSigner, out var parsed)
                ? new(parsed, owner, false, true) : new(null, string.Empty, true, false);
        }
        catch (Exception e) { _logger.LogError(e, "Field ticket consume failed. AccountId={AccountId}", accountId); return new(null, string.Empty, true, false); }
    }
```
*`GatewayServer/Redis/RedisTokenStore.cs:36-49`*

- `owner`는 이 접속에서만 쓰는 무작위 값이다. 계정 lease의 값이 되고, 나중에 갱신·반납할 때 "내가 잡은 것이 맞는가"를 확인하는 열쇠가 된다.
- 티켓 키는 티켓의 SHA-256이다(`TokenHash`). Redis에 원문을 두지 않아 덤프가 새도 재사용할 수 없다.
- `code != 4`면 실패다. 이유는 여럿(0~3, 5)이지만 Gateway는 모두 `Accepted = false`로 받는다. 10.5절에서 이 점을 짚는다.
- Redis 예외는 `StoreError = true`로 구분한다. 구분하지 않으면 Redis 장애가 "잘못된 티켓"으로 위장되어 장애 조사가 길을 잃는다.
- 스크립트가 돌려준 값은 `TryParseTicket`이 `|`로 나눠 **정확히 여덟 조각**인지, 마지막 조각(서명)이 앞 일곱 조각과 맞는지 확인한 뒤에야 티켓이 된다(`MessageSigner.Verify`, 키는 `Gateway:TicketSigningKey`). Login이 아닌 누가 Redis에 써 넣은 값은 서명이 맞지 않아 여기서 걸러진다. 걸러진 값은 `StoreError = true`로 돌아가 클라이언트에게는 장애 응답이 된다. 한 가지는 코드를 읽어 도출한 것이고 재현하지 않았다. 서명 확인이 스크립트 **뒤에** 있으므로, 위조된 티켓도 스크립트 안에서는 키를 지우고 계정 lease(`online-account`)를 잡는다. 그 owner를 호출부가 받지 못하니 lease는 반납되지 않고 TTL(기본 20초)로 풀린다. 위조 티켓의 계정에 대해 20초간 입장을 막는 부작용이 있다. 고치려면 서명이 틀렸을 때 호출부가 방금 잡은 lease를 풀어야 한다.

핵심은 Lua 스크립트다. 원문은 `RedisTokenStore.cs:16`의 한 줄이다. 읽기 어렵도록 줄바꿈과 설명만 넣은 것이 아래 **단순화한 예**다(동작은 같다).

```lua
local value = redis.call('GET', KEYS[1])            -- 티켓 내용
if not value then return {0} end                    -- 0: 없다(만료·이미 사용)
-- value는 "계정|로그인세대|캐릭터|월드|채널|맵|닉네임(base64)"
if 티켓의 계정 ~= ARGV[3] then return {5} end       -- 5: 남의 티켓
local expected = redis.call('GET', KEYS[2])         -- 계정의 현재 로그인 세대
if not expected then return {1} end                 -- 1: 로그인 기록 없음
if 티켓의 세대 ~= expected then return {2} end      -- 2: 그 뒤 다시 로그인해 낡았다
if not redis.call('SET', KEYS[3], ARGV[1], 'NX', 'PX', ARGV[2]) then
  return {3}                                        -- 3: 계정 lease가 이미 있다(중복 접속)
end
redis.call('DEL', KEYS[1])                          -- 모두 통과해야 티켓을 지운다
return {4, value}                                   -- 4: 성공
```

배울 것이 세 가지다.

1. **`EVAL` 한 번은 원자적이다.** 실행 중에 다른 명령이 끼지 못한다. "읽기 → 확인 → lease 잡기 → 삭제"가 한 덩어리라 같은 티켓을 두 Gateway가 동시에 내밀어도 한쪽만 4를 받는다. `GET`과 `SET`을 따로 부르면 그 사이가 틈이 된다(28장).
2. **티켓은 마지막에 지운다.** 중간에 실패하면 티켓이 남는다(TTL 30초가 지나면 소용없다). 스크립트 모양에서 나온 성질이다.
3. **`SET ... NX PX`가 중복 접속 차단 그 자체다.** 키가 없을 때만 만들고(`NX`) 20초 뒤 만료되게 한다(`PX`). 먼저 잡은 쪽이 이긴다.

발급 쪽(LoginServer)에도 "이미 접속 중이면 티켓을 주지 않는" 검사가 있다(`LoginServer/Infrastructure/Redis/RedisStore.cs:17`, `online-account`가 있으면 `0`). 그래서 중복 접속은 두 번 막힌다. 발급 때는 친절한 오류를 주려는 것이고, 소비 때가 진짜 방어선이다. 발급과 소비 사이의 틈을 막는다.

### 10.3.4 결과 받기: 검증 사다리

결과가 샤드 스레드로 돌아오면 `HandleTokenLookupResult`가 실행된다. 이 메서드는 **"입장을 허락해도 되는가"를 위에서 아래로 한 칸씩 확인하는 사다리**다.

```csharp
    private void HandleTokenLookupResult(NetworkPacket packet)
    {
        var result = (TokenLookupResult)packet.Payload;
        var sessionId = result.SessionId;

        _pendingLogins.TryRemove(sessionId, out _);

        // 조회하는 동안 접속이 끊겼으면 무시한다(사용자 등록 누수 방지).
        if (!_connections.IsConnected(sessionId))
        {
            if (result.Result.Accepted) _tokenStore.Release(result.AccountId, result.Result.OwnerToken);
            return;
        }

        // Redis 장애는 "토큰 없음"과 구분해 응답한다.
        if (result.Result.StoreError)
        {
            Reply(sessionId, GatewayErrorCode.TokenLookupFailed);
            return;
        }

        if (!result.Result.Accepted || result.Result.Ticket is null)
        {
            Reply(sessionId, GatewayErrorCode.InvalidEnterFieldToken);
            return;
        }
```
*`GatewayServer/Handlers/LoginHandler.cs:98-123`*

- **103행** 조회가 끝났으니 `_pendingLogins`에서 지운다. 성공이든 실패든 반드시 지운다.
- **106~110행** 조회하는 동안 클라이언트가 끊겼으면 이미 잡은 계정 lease를 되돌린다(`Release`). **잡은 것은 반드시 돌려준다**는 규칙이 코드 곳곳에 보인다.
- **113~117행** Redis 장애는 `TokenLookupFailed`로 구분해 답하고 연결은 끊지 않는다. 일시 장애일 수 있고 클라이언트가 재시도할 수 있다.
- **119~123행** 티켓이 없거나 거절이면 `InvalidEnterFieldToken`. 만료·이미 사용·낡은 티켓·중복 접속(3)이 모두 이 코드 하나로 간다. 이유를 자세히 알려 주면 공격자에게 정보를 주고, 정상 사용자에게는 어느 경우든 "로그인부터 다시"가 해법이다.

사다리의 나머지 칸은 같은 모양이다. 125행은 티켓 속 계정과 요청의 `AccountId`가 다르면, 133행은 이 Gateway의 월드가 아니면(`WorldMismatch`), 140행은 채널이 0 이하이면 거절하고 lease를 반납하고 연결을 끊는다. Lua에도 같은 검사가 있지만 **내부 서버가 준 값도 여기서 한 번 더 검증한다**.

마지막 칸은 `UserManager.Add`(`GatewayServer/Handlers/UserManager.cs:18-29`)다. `lock` 안에서 같은 세션이 있는지(`DuplicateSession`), **같은 계정이 이 Gateway에 이미 있는지**(`AccountAlreadyConnected`), 정원(`MaxConnectionNumber`, 기본 2,000)이 찼는지(`ServerFull`)를 본다. 두 번째 검사는 Redis 계정 lease가 이미 막아 주므로 사실상 보험이다. 보험이 있다는 사실이 "이 불변식은 프로세스 안에서도 지켜진다"는 확신을 준다. 실패하면(148~161행) 응답하고, lease를 반납하고, 연결을 끊는다. `ServerFull`일 때는 `ForceClose` 통지를 하나 더 보내 클라이언트가 "서버가 가득 찼다"고 보여 줄 수 있게 한다.

성공하면 **163행**에서 `LoginResponse(None)`을 보내고 곧바로 **164행**에서 `_fieldAdmission.Begin(...)`으로 입장을 시작한다. 로그인 응답을 입장이 끝날 때까지 미루지 않는다. 클라이언트에게는 "인증은 됐고 이제 `FieldEnterResponse`를 기다리면 된다"는 두 단계다.

분기를 한 장으로 모으면 다음과 같다.

```mermaid
flowchart TD
  A["TokenLookupResult 도착"] --> B{"세션이 아직<br/>연결되어 있나"}
  B -->|"끊김"| B1["계정 lease 반납하고 종료"]
  B -->|"연결됨"| C{"Redis 오류인가"}
  C -->|"예"| C1["TokenLookupFailed 응답<br/>연결 유지"]
  C -->|"아니오"| D{"티켓을 받았나"}
  D -->|"아니오"| D1["InvalidEnterFieldToken 응답"]
  D -->|"예"| E{"계정 월드 채널 일치"}
  E -->|"불일치"| E1["오류 응답 + lease 반납 + 연결 종료"]
  E -->|"일치"| F{"UserManager.Add 성공"}
  F -->|"실패"| F1["오류 응답 + lease 반납 + 연결 종료"]
  F -->|"성공"| G["LoginResponse 0<br/>FieldAdmission.Begin"]
```

### 10.3.5 입장 시작: `Begin`과 pending

```csharp
    public void Begin(string sessionId, ConnectedUser user)
    {
        if (user is null) return;
        // 로그아웃한 자리가 인스턴스 맵이면 다시 들어올 때도 자리를 배정받아야 한다.
        // 자리가 하나도 없으면 입장을 시작하지 않는다 — 시작해 봐야 Field 가 채널 불일치로 거절한다.
        var channelId = ResolveChannel(user.MapId, user);
        if (channelId == 0)
        {
            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, sessionId,
                new FieldAdmissionWorkResult(sessionId, string.Empty, new FieldJoinResponse { Result = (int)FieldAdmissionResult.Full }, false)));
            return;
        }
        user = user with { ChannelId = channelId };
        var command = new FieldAdmissionCommand(sessionId, Guid.NewGuid().ToString("N"), user, FieldAdmissionKind.Join,
            Interlocked.Increment(ref _routeEpoch), Guid.NewGuid().ToString("N"));
        if (!_pending.TryAdd(sessionId, command) || !_commands.TryAdd(command))
        {
            _pending.TryRemove(sessionId, out _);
            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, sessionId,
                new FieldAdmissionWorkResult(sessionId, command.AdmissionId, new FieldJoinResponse(), true)));
        }
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:180-201`*

- **185~191행** `ResolveChannel`은 서야 할 채널을 정한다. 보통 맵은 티켓의 채널을 쓰지만 파티 전용 **인스턴스 맵**이면 Redis에서 빈 자리를 배정받는다(22·31장). 자리가 없으면(0) Field를 부르지 않고 `Full` 결과를 만들어 돌려보낸다. 해 봐야 거절당할 일은 하지 않는다.
- **193~194행** `Guid.NewGuid().ToString("N")`이 두 번 나온다. 첫째가 이 입장의 고유 번호 **`AdmissionId`**, 둘째가 **재개 토큰**(11장)이다. `Interlocked.Increment(ref _routeEpoch)`는 입장마다 단조 증가하는 `RouteEpoch`를 매겨 오래된 경로의 패킷이 새 경로를 덮지 못하게 한다.
- **195행** `_pending` 등록 뒤 `_commands.TryAdd`로 큐에 넣는다. `_commands`는 용량이 `FieldAdmissionQueueCapacity`(기본 10,000)인 `BlockingCollection`이고, **꽉 찬 큐의 `TryAdd`는 기다리지 않고 곧바로 `false`**다. 이것이 **배압**이다. 밀려드는 요청을 무한히 쌓아 메모리를 잃는 대신 가득 차면 거절한다([배압과 상한 큐](../part6-concurrency/ch26-actor-queue-backpressure.md)).
- **197~199행** 큐에 못 넣으면 `_pending`에서 도로 빼고 `Unavailable` 결과를 돌려보낸다. **절반만 등록된 채로 두지 않는다.**

pending을 먼저 등록하는 순서에도 이유가 있다. 큐에 먼저 넣으면 워커가 결과를 만들어 돌려보냈는데 아직 `_pending`에 없는 틈이 생겨 "현재 입장이 아님"으로 버려질 수 있다. 상태를 먼저 만들고 일을 나중에 맡긴다.

### 10.3.6 입장 워커: Field를 부르는 쪽

워커 스레드는 `Run` 하나다. 큐에서 명령을 꺼내 종류별로 처리한다. 입장(Join)은 `668~675행`에서 `Join(command)`을 부르고 결과를 `FieldAdmissionResult` 내부 패킷으로 **샤드 스레드에** 돌려보낸다. 워커가 클라이언트에 직접 응답하지 않는다. 응답과 세션 상태 변경은 항상 샤드 스레드에서 한다는 규칙이 여기서도 지켜진다. 예외가 나면(677~685행) `Unavailable = true`로 같은 경로를 탄다. 반납(Leave) 분기는 10.4절에서 본다.

`Join` 자체는 단순한 HTTP 호출이다(`FieldAdmissionProcessor.cs:689-708`). 요점만 보자.

```csharp
        request.Headers.Add(InternalSecurity.KeyHeader, _options.FieldInternalKey);
        request.Headers.Add(InternalSecurity.CallerHeader, "gateway");
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Field join was rejected.");
        return response.Content.ReadFromJsonAsync<FieldJoinResponse>().GetAwaiter().GetResult()
            ?? throw new InvalidDataException("Field join response was invalid.");
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:702-707`*

- 내부 호출 인증 헤더(쌍별 내부 키)를 붙인다. 공개 입구가 아니라 서버끼리의 길이지만 열쇠 없이는 열리지 않는다(34장).
- `_http.Send`는 **동기 블로킹** 호출이다. 실패 상태면 예외를 던지고 앞의 `catch`가 `Unavailable`로 바꾼다. 시한은 `HttpClient.Timeout`(`FieldAdmissionTimeoutSeconds`, 기본 3초)이다. "응답이 왔는데 쓸 수 없다"(706행)도 실패다.
- 어느 Field로 보낼지(691행)는 설정이 아니라 서비스 등록소에서 읽은 **라우트 표**(`_routes`)가 안다(31장).

동기 블로킹이라서 한 워커가 응답을 기다리는 동안 그 워커는 다른 입장을 처리하지 못한다. 워커가 2개(`FieldAdmissionWorkerCount`)이므로 입장은 동시에 두 개까지다. 입장 폭주를 막는 장치이자 한계다(10.5절).

### 10.3.7 Field 안에서 일어나는 일

`join`은 Field의 HTTP 엔드포인트(`FieldServer/Program.cs:127-132`)가 받는다. 내부 키 인증과 `IsValid`(`Program.cs:216-219`: 닉네임 32자 이하, `AdmissionId`·`GatewayInstanceId`의 GUID 형식 등)를 통과해야 `JoinAsync`로 간다. 내부 서버가 보낸 값도 검증한다. `JoinAsync`가 입장의 중심이다.

```csharp
    public async Task<FieldJoinResponse> JoinAsync(FieldJoinRequest request, CancellationToken token)
    {
        // 종료 중인 Field는 새 손님을 받지 않는다. Gateway는 Full을 다른 Field로 옮길 근거로 쓴다.
        if (_drain.IsDraining)
            return new FieldJoinResponse { Result = (int)FieldAdmissionResult.Full, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
        var existing = await OnLoopAsync(() => _registry.TryGetJoin(request, out var response) ? response : null, token);
        if (existing is not null) return existing;
        var owner = PlayerState.OwnerIdOf(request.AdmissionId);
        var acquired = await _dbWorker.AcquireAsync(request, owner, token);
        if (acquired.Result != 0 || acquired.Data is null) return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest, AdmissionId = request.AdmissionId, GatewayInstanceId = request.GatewayInstanceId };
        var response = await OnLoopAsync(() => _registry.Join(request, acquired.Data), token);
        if (response.Result != 0)
        {
            await _dbWorker.ReleaseAsync(new PlayerSave(request.WorldId, request.CharacterId, owner, acquired.Data.OwnerEpoch, acquired.Data.StateVersion, acquired.Data.MapId, acquired.Data.PositionX, acquired.Data.PositionY, acquired.Data.Hp, acquired.Data.DeadAtUnixMs), token);
            return response;
        }
```
*`FieldServer/World/FieldRuntime.cs:84-99`*

- **87~88행** 종료 중(drain)인 Field는 새 손님을 받지 않고 `Full`로 답한다.
- **89~90행** **멱등성**의 첫 장치. 같은 `AdmissionId`에 같은 내용이 이미 처리됐으면 성공 응답을 그대로 다시 준다. 네트워크가 흔들려 같은 요청이 다시 와도 입장이 두 번 생기지 않는다. 재시도해도 안전해야 한다는 원칙을 28장에서 일반화한다.
- **91~93행** writer lease 획득. `owner`는 `field:{AdmissionId}`(`PlayerState.OwnerIdOf`)다. lease의 주인은 Gateway가 아니라 **입장**이다. Gateway가 바뀌어도 같은 입장이면 주인이 같아 인계가 가능하다(11장).
- **94행** 등록소 등록은 `OnLoopAsync` 안에서, 즉 **게임 루프 스레드**에서 한다. 월드를 건드리는 일은 루프 스레드 하나만 한다(12·24장).
- **95~99행** **보상 동작**. 등록소가 거절하면 방금 잡은 **writer lease를 곧바로 반납**한다. 이 반납이 없으면 입장은 실패했는데 DB의 lease만 20초 남아 같은 캐릭터가 바로 재입장하지 못한다.

여러 서비스에 걸친 일을 한 번에 롤백할 수 없을 때 "이미 한 일을 취소하는 동작"을 단계마다 준비하는 방식을 **사가(saga)**라 부른다. 분산 트랜잭션(2PC)은 쓰지 않는다. writer lease는 DB에서 이렇게 잡는다(`DBWorkerServer/CharacterRepository.cs:167`, 28장에서 자세히). `UPDATE CharacterRuntime SET OwnerId=@owner, OwnerEpoch=OwnerEpoch+1, ... WHERE CharacterId=@id AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)`. 아무도 안 쓰거나 앞 주인의 lease가 만료됐을 때만 갱신되고 `OwnerEpoch`가 1 오른다. 갱신된 행이 1이 아니면 `Busy`다. 시각 `@now`는 서버 시계가 아니라 **DB의 시각**이라 서버끼리 시계가 어긋나도 판정이 갈리지 않는다.

등록소의 판정 순서는 다음 코드다.

```csharp
            if (_entries.TryGetValue(request.AdmissionId, out var existing))
            {
                return SameRequest(existing.Request, request)
                    ? CreateResponse(FieldAdmissionResult.None, request)
                    : CreateResponse(FieldAdmissionResult.InvalidRequest, request);
            }

            if (request.WorldId != _options.WorldId || request.ChannelId != _options.ChannelId || !Serves(request.MapId))
                return CreateResponse(FieldAdmissionResult.WorldOrChannelMismatch, request);
            if (_byAccount.ContainsKey(request.AccountId) || _byCharacter.ContainsKey(request.CharacterId))
                return CreateResponse(FieldAdmissionResult.AlreadyAdmitted, request);
            if (_entries.Count >= _options.MaxCharacters)
                return CreateResponse(FieldAdmissionResult.Full, request);
```
*`FieldServer/AdmissionRegistry.cs:55-67`*

이 메서드는 `lock (_gate)` 한 덩어리 안에서 끝난다(53행). 같은 `AdmissionId`는 내용이 같으면 성공, 다르면 `InvalidRequest`다. 월드·채널·맵이 맞지 않으면 `WorldOrChannelMismatch`, 같은 계정이나 캐릭터가 이미 있으면 `AlreadyAdmitted`(`_byAccount`와 `_byCharacter` 두 색인으로 즉시 판정), 정원(`MaxCharacters`, 기본 200)이 차면 `Full`이다. 71~75행은 맵 자료가 바뀌어 저장 위치가 막힌 칸이면 기본 스폰으로 옮겨 입장시킨다. 캐릭터가 벽 안에 갇혀 영영 못 들어오는 일을 막는다. 77~83행은 월드에 추가하고 세 사전에 **같은 `lock` 안에서** 함께 등록한다.

```mermaid
flowchart TD
  A["join 요청"] --> B{"같은 AdmissionId가<br/>이미 있나"}
  B -->|"같은 내용"| B1["성공 (재시도 흡수)"]
  B -->|"다른 내용"| B2["InvalidRequest"]
  B -->|"없음"| C{"월드 채널 맵이<br/>맞나"}
  C -->|"아니오"| C1["WorldOrChannelMismatch"]
  C -->|"예"| D{"계정 또는 캐릭터가<br/>이미 입장했나"}
  D -->|"예"| D1["AlreadyAdmitted"]
  D -->|"아니오"| E{"정원이 찼나"}
  E -->|"예"| E1["Full"]
  E -->|"아니오"| F["월드에 추가하고<br/>세 색인에 등록<br/>성공"]
```

어떤 거절이든 `JoinAsync` 95~99행이 writer lease를 돌려준다.

### 10.3.8 응답을 클라이언트에: `FieldAdmissionHandler`와 Activate

Field의 응답이 워커를 거쳐 샤드로 돌아오면 `FieldAdmissionHandler.HandleResult`가 실행된다.

```csharp
    private void HandleResult(NetworkPacket packet)
    {
        var result = (FieldAdmissionWorkResult)packet.Payload;
        if (!processor.IsCurrent(result.SessionId, result.AdmissionId) || !connections.IsConnected(result.SessionId)) return;
        var response = result.Response;
        var error = result.Unavailable ? GatewayErrorCode.FieldUnavailable
            : response.Result != (int)FieldAdmissionResult.None ? GatewayErrorCode.FieldEntryRejected
            : GatewayErrorCode.None;
        if (error == GatewayErrorCode.None
            && (response.CharacterId <= 0 || response.WorldId != processor.WorldId || response.ChannelId <= 0
                || response.MapId <= 0 || !float.IsFinite(response.SpawnX) || !float.IsFinite(response.SpawnY)))
            error = GatewayErrorCode.FieldEntryRejected;
```
*`GatewayServer/Handlers/FieldAdmissionHandler.cs:13-24`*

- **16행** 이 결과가 **현재 입장의 것인가**(`IsCurrent`: `_pending`의 `AdmissionId`와 같은가)와 클라이언트가 **아직 연결되어 있는가**를 본다. 아니면 버린다. 그 사이 연결이 끊겼거나 입장이 정리됐을 수 있다. 오래된 응답이 새 상태를 덮지 못하게 하는 방어다.
- **17~20행** 오류 코드: Field에 닿지 못했으면 `FieldUnavailable`, Field가 거절했으면 이유와 무관하게 `FieldEntryRejected`. 거절 이유(`Full`인지 `AlreadyAdmitted`인지)는 클라이언트에 가지 않고 Gateway 로그에만 남는다.
- **21~24행** 성공이어도 응답을 한 번 더 검증한다. 캐릭터·월드 ID, 채널·맵이 양수인지, 스폰 좌표가 유한한 실수(`float.IsFinite`)인지. **NaN이 클라이언트에 흘러가면 클라이언트가 망가지므로** 문 앞에서 거른다.

응답 패킷(`FieldEnterResponse`, `Messages.cs:83-99`)은 26~34행에서 만든다. `ResumeToken`은 **성공일 때만** 채운다. 실패한 입장에는 돌아갈 자리가 없다. 그리고 마지막이 입장의 확정이다.

```csharp
        var data = MemoryPackSerializer.Serialize(packetData);
        PacketHeader.Write(data, PacketId.FieldEnterResponse);
        connections.Send(result.SessionId, data);
        if (error != GatewayErrorCode.None) connections.Close(result.SessionId);
        else processor.Activate(result.SessionId, result.AdmissionId);
```
*`GatewayServer/Handlers/FieldAdmissionHandler.cs:35-39`*

응답을 보낸 뒤 **실패면 연결을 닫고, 성공이면 `Activate`**를 부른다. `Activate`는 이 장에서 가장 미묘한 곳이다.

```csharp
    public void Activate(string sessionId, string admissionId)
    {
        if (!_pending.TryGetValue(sessionId, out var command) || command.AdmissionId != admissionId) return;
        _active.TryAdd(sessionId, command);
        _pending.TryRemove(sessionId, out _);
        // 접속 표시는 여기서 바로 건다. 갱신 주기(기본 5초)를 기다리면 그동안 이 사람은
        // 다른 Gateway 에게 "접속 중이 아님"으로 보이고, 파티 초대나 친구 목록이 그를 놓친다.
        _tokens.MarkOnline(_options.WorldId, command.User.AccountId, command.User.CharacterId, command.User.NickName);
        _commands.TryAdd(command with { Kind = FieldAdmissionKind.VisionReset });
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:517-526`*

- **520~521행** **`_active`에 먼저 넣고 `_pending`에서 뺀다.** 순서가 반대면 두 곳 어디에도 없는 찰나가 생기고, 그 사이 Field가 보낸 패킷은 "활성 세션이 아님"으로 버려진다. 시야의 enter를 한 번 잃으면 Field는 "이미 보냈다"고 기억하므로 그 엔티티는 영영 보이지 않는다. 이 사고가 실제로 있었다([겪은 실패 기록](../part7-operations/ch36-failures-vs-production.md)의 "시야 Enter 유실").
- **524행** 접속 표시(`MarkOnline`)를 바로 건다. 5초 갱신을 기다리면 그동안 다른 Gateway에서 이 사람이 "접속 중이 아님"으로 보여 파티 초대를 놓친다.
- **525행** `VisionReset`을 큐에 넣는다. 입장이 확정되기 전에 Field가 만든 시야는 버려졌으므로 처음부터 다시 보내 달라고 알린다. 이 `TryAdd`의 반환값은 확인하지 않는다(10.5절).

Gateway 안에서 한 입장이 거치는 상태는 다음과 같다.

```mermaid
stateDiagram-v2
  [*] --> Connected: TCP 접속
  Connected --> Looking: LoginRequest 수신
  Looking --> Pending: 티켓 통과 후 Begin
  Looking --> [*]: 검증 실패와 연결 종료
  Pending --> Active: join 성공 후 Activate
  Pending --> Leaving: join 실패 또는 연결 끊김
  Active --> Detached: 연결 끊김 유예 60초
  Active --> Leaving: 퇴장 요청 또는 갱신 실패
  Detached --> Active: 재개 토큰 복귀
  Detached --> Leaving: 유예 만료
  Leaving --> [*]: Field와 lease 반납
```

### 10.3.9 입장 뒤: 계속 붙잡고 있기(lease 갱신)

입장이 끝났다고 일이 끝나지 않는다. lease는 **계속 갱신하지 않으면 사라진다.** Gateway의 타이머가 5초마다 `RenewOnce`를 부르는데(`FieldAdmissionProcessor.cs:120-125`) `Interlocked.Exchange`로 "이전 실행이 아직 돌면 이번 주기는 건너뛴다". 타이머 콜백은 앞의 실행을 기다리지 않으므로 Field 응답이 5초보다 늦으면 같은 입장을 두 번 정리할 수 있기 때문이다. 갱신은 맵·채널 단위로 묶어 Field에 보낸다. Field의 응답은 **갱신된 목록(Renewed)과 없는 목록(Missing)**이다.

```csharp
        foreach (var item in routeGroup.Where(item => result.MissingAdmissionIds.Contains(item.Value.AdmissionId)))
        {
            // 전이 중이거나 이미 다른 Field 로 옮겨 갔으면 떠나온 Field 에 없는 것이 정상이다. 끊으면 이동하던 사람이 튕긴다.
            if (_transferring.ContainsKey(item.Key) || !_active.TryRemove(item)) continue;
            _tokens.Release(item.Value.User.AccountId, item.Value.User.AccountOwnerToken);
            _connections.Close(item.Key);
        }
        foreach (var item in routeGroup.Where(item => result.RenewedAdmissionIds.Contains(item.Value.AdmissionId)))
        {
            if (!_tokens.Renew(item.Value.User.AccountId, item.Value.User.AccountOwnerToken))
            {
                _active.TryRemove(item.Key, out _);
                _connections.Close(item.Key);
                continue;
            }
            // 접속 표시도 같은 주기로 밀어 넣는다. Gateway가 죽으면 TTL이 지나 저절로 사라진다.
            _tokens.MarkOnline(_options.WorldId, item.Value.User.AccountId, item.Value.User.CharacterId, item.Value.User.NickName);
            RefreshInstanceSlot(item.Value.User);
        }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:809-827`*

- **Missing**은 Field가 이 입장을 모른다는 뜻이다(Field 재시작이거나 lease가 이미 만료). Gateway도 `_active`에서 빼고 계정 lease를 반납하고 연결을 닫는다(813~814행). 단 **맵 전이 중(`_transferring`)이면 건너뛴다(812행).** 떠나온 Field에 없는 것이 정상이기 때문이고, 이 구멍을 한 번 밟았다(lessons-learned "맵·채널 전이 중 lease 갱신").
- **Renewed**이면 계정 lease도 갱신한다. 거절되면(그 사이 lease를 잃었다) 세션을 닫는다(818~823행). 접속 표시와 인스턴스 자리도 같은 주기로 다시 민다.

Field 쪽 등록소가 갱신을 받는 곳이다.

```csharp
            foreach (var admissionId in admissionIds)
            {
                if (_entries.TryGetValue(admissionId, out var entry)
                    && entry.Request.GatewayInstanceId == gatewayInstanceId && !IsExpired(entry, now))
                {
                    _entries[admissionId] = entry with { LastRenewedTimestamp = _timeProvider.GetTimestamp() };
                    response.RenewedAdmissionIds.Add(admissionId);
                }
                else response.MissingAdmissionIds.Add(admissionId);
            }
```
*`FieldServer/AdmissionRegistry.cs:153-162`*

조건은 둘이다(156행). 갱신은 **입장의 주인 Gateway만** 할 수 있고(`GatewayInstanceId` 일치), 이미 만료된 항목은 갱신해 주지 않고 `Missing`으로 답한다. 시한은 `LeaseSeconds`(기본 15초)다. 이 메서드는 HTTP 스레드에서 불리므로 월드를 건드리지 않고 사전만 `lock`으로 만진다. 제거와 마지막 저장은 게임 루프 쪽이 맡는다. `AdmissionCleanupService`가 `PeriodicTimer`로 1초(`CleanupIntervalSeconds`)마다 `CleanExpiredAsync`를 부른다(`AdmissionCleanupService.cs:5-17`).

```csharp
    public async Task CleanExpiredAsync(CancellationToken token)
    {
        var expired = await OnLoopAsync(() =>
        {
            RemoveExpiredReservations();
            var players = _registry.TakeExpired();
            return players.Select(player =>
            {
                _pendingBySession.Remove(player.Admission.AdmissionId);
                CancelTrade(player.Admission.CharacterId);
                _savesInFlight.Remove(player.Admission.AdmissionId, out var saving);
                return (Player: player, InFlight: saving);
            }).ToArray();
        }, token);
        foreach (var (player, inFlight) in expired)
            await SaveAndReleaseAsync(player, inFlight, () => player.CreateSave(), token);
    }
```
*`FieldServer/World/FieldRuntime.cs:1279-1295`*

만료된 입장을 모아(`TakeExpired`, `AdmissionRegistry.cs:167-181`) **마지막 저장과 writer lease 반납**을 한다.

> **정정해 둔다.** [세션 수명](ch11-session-lifecycle.md)은 이 서비스를 "확정되지 않은 입장 예약을 정리한다"고 쓴다. 코드로 정확히 말하면 이 서비스는 **갱신이 끊긴 입장**을 정리한다. 확정 전 입장이 대상이 되는 이유는 Gateway가 갱신을 `_active`에 대해서만 보내기 때문이다. `Activate`되지 못한 입장(예: `join` 직후 Gateway가 죽었다)은 아무도 갱신하지 않아 15초 뒤 같은 경로로 회수된다. Field에 별도의 "예약" 단계가 있는 것은 아니다. `Join`은 한 번에 등록까지 끝난다.

시한의 크기를 비교하면 설계가 보인다. 갱신 5초, Field lease 15초, 계정 lease 20초다. 갱신이 **두세 번 연속 실패해도** 바로 잃지 않아 짧은 네트워크 흔들림이 끊김으로 번지지 않고, 크래시 뒤에는 15~20초 안에 자원이 풀린다. 여유와 회수 속도의 균형이다.

![입장 과정의 보유물 시간표](../images/ch10-holdings.svg)

### 10.3.10 클라이언트 쪽에서 본 같은 흐름

TestClient는 위 열 단계를 한 함수에서 차례로 `await`한다.

```csharp
            await Ctx.Gateway.ConnectAsync(issued.Value.WorldAddressIp, port, token);
            // 끊겼을 때 같은 곳으로 다시 붙어야 하므로 주소를 남긴다.
            Ctx.Online.GatewayHost = issued.Value.WorldAddressIp;
            Ctx.Online.GatewayPort = port;
            var login = await Ctx.Gateway.AuthenticateAsync(Ctx.Online.AccountId, issued.Value.EnterFieldToken, token);
            if (login.Result != 0) throw new InvalidOperationException($"Gateway 인증에 실패했습니다. ({login.Result})");
            var entry = await Ctx.Gateway.WaitForFieldEntryAsync(token);
            if (entry.Result != 0 || entry.CharacterId != selected.CharacterId || entry.WorldId != Ctx.Online.SelectedWorldId
                || !MapCatalog.TryGet(entry.MapId, out _) || !float.IsFinite(entry.SpawnX) || !float.IsFinite(entry.SpawnY)) throw new InvalidOperationException($"필드 입장에 실패했습니다. ({entry.Result})");
            Ctx.Online.FieldEntry = entry; Ctx.Online.SelectedCharacterId = selected.CharacterId; Ctx.Online.State = OnlineConnectionState.InField;
            Ctx.Scenes.Change(new FieldScene(Ctx, Character.FromOnline(selected.NickName, selected.BodyType, selected.ClassCode), entry));
```
*`TestClient/Scenes/OnlineCharacterSelectScene.cs:109-119`*

- **109행** 티켓을 받은 Gateway 주소로 TCP 연결(과 암호화 손교환)을 한다.
- **113~114행** `AuthenticateAsync`가 `LoginRequest`를 보내고 `LoginResponse`를 기다린다. 0이 아니면 실패다. `GatewayClient.cs:58-86`에서 `TaskCompletionSource`를 `CompareExchange`로 등록해 요청을 겹쳐 보내지 못하게 하고, `GatewayLoginTimeoutSeconds`(기본 12초)까지 기다린다. 서버의 인증 시한(10초)보다 약간 길어 서버가 먼저 끊어 줄 시간을 준다.
- **115행** `WaitForFieldEntryAsync`로 `FieldEnterResponse`를 기다린다(기본 8초).
- **116~117행** 받은 응답을 **클라이언트도 다시 검증**한다. 결과 0, 캐릭터·월드가 내가 고른 것과 같은지, 알려진 맵인지, 좌표가 유한한지. 서버를 믿는다고 검증을 건너뛰지 않는다. 서버 버그가 클라이언트를 망가뜨리지 않게 하는 안전장치다.

---

## 10.4 실패했을 때 일어나는 일

| 상황 | 클라이언트가 받는 것 | 서버에 남는 것 | 회수 주체와 시점 |
| --- | --- | --- | --- |
| 티켓 만료·재사용 | `InvalidEnterFieldToken`(1001) | 없음 | 해당 없음 |
| 중복 접속 | 발급 거절 또는 1001 | 먼저 접속한 쪽의 lease | 정상 퇴장 또는 TTL 20초 |
| 자리 없음 | `FieldEntryRejected`(1102) | (writer lease는 곧바로 반납) | `JoinAsync`가 즉시 |
| 중간 크래시·타임아웃 | `FieldUnavailable`(1101) 등 | Field 입장 항목 | Gateway의 Leave, 아니면 Field가 15초 뒤 |
| 정상 반납 | `LeaveFieldResponse` | 없음 | `Leave` 절차 |

오류 코드는 `GatewayServer/Protocol/GatewayErrorCode.cs:5-35`에 있다.

### 10.4.1 티켓이 만료됐거나 이미 썼다

티켓은 30초 안에 한 번만 쓴다. 늦게 접속하거나 같은 티켓을 두 번 내밀면 Lua가 0을 돌려주고 Gateway는 `InvalidEnterFieldToken`으로 답한다. 서버에는 **아무것도 남지 않는다.** 티켓은 이미 없고 계정 lease는 잡지도 않았다. 가장 깔끔한 실패다. 클라이언트의 해법은 로그인 서버에서 새 티켓을 받는 것이다.

두 곳이 같은 티켓을 **동시에** 내밀어도(복제된 패킷) Lua가 원자적이므로 한쪽만 4를 받는다. 별도의 `lock`이 필요 없다.

### 10.4.2 같은 계정이 이미 접속 중이다

이 저장소의 정책은 **선접속 보호**다. 먼저 접속한 쪽이 이기고 나중에 온 쪽이 거절당한다. 반대 정책(나중에 온 쪽이 이기고 먼저 접속한 쪽을 끊는다)은 편하지만 계정을 훔친 사람이 정상 사용자를 밀어내고 들어올 수 있어 택하지 않았다([세션 수명](ch11-session-lifecycle.md)의 "중복 로그인과 재개").

차단은 세 겹이다. LoginServer의 발급 거절(`DuplicatedLogin`), `Consume` Lua의 `SET NX` 실패(3), `UserManager.Add`의 `AccountAlreadyConnected`. 뒤의 둘은 클라이언트에 `InvalidEnterFieldToken`이 간다.

**먼저 접속한 쪽이 죽어서 lease가 남아 있다면?** 정상 퇴장이면 Gateway가 lease를 반납한다. 크래시라면 반납은 못 하지만 `online-account`에는 **20초 TTL**이 있다. 살아 있는 Gateway는 5초마다 갱신하고, 죽으면 갱신이 끊겨 20초 안에 저절로 사라진다. 사용자에게는 "튕겼다가 20초쯤 뒤 다시 들어갈 수 있다"로 보인다.

반납에는 주인 확인이 붙는다.

```csharp
    public void Release(long accountId, string owner)
    {
        try { _connection.GetDatabase().ScriptEvaluate(ReleaseScript, [$"online-account:{accountId}"], [owner]); }
        catch (Exception e) { _logger.LogWarning(e, "Account lease release failed. AccountId={AccountId}", accountId); }
    }
```
*`GatewayServer/Redis/RedisTokenStore.cs:102-106`*

`Release`와 `Renew`는 Lua로 "저장된 값이 내 `owner`와 같을 때만" 지우거나 연장한다. 이 확인이 없으면 내 lease가 만료된 뒤 다른 사람이 같은 키를 새로 잡았을 때 **내가 그의 lease를 지워 버린다.** "내가 잡은 것만 내가 푼다"가 lease 사용의 기본 규칙이다.

### 10.4.3 자리가 없다

자리 부족은 두 군데에서 나타난다. **Gateway 정원**은 `UserManager.Add`가 `ServerFull`을 돌려준다(2,000명, Field를 부르기 전이다). **Field 정원**은 등록소가 `Full`을 돌려준다(200명). 이때는 이미 writer lease를 잡은 뒤라서 `JoinAsync`가 곧바로 반납하는 것이다. 클라이언트는 캐릭터 선택 화면으로 돌아간다. 더 나은 경험은 줄을 세우는 것이다. LoginServer에 접속 대기열이 있고 TestClient는 `LoginQueued`를 받으면 순번을 보여 주며 기다린다(`OnlineCharacterSelectScene.cs:102-106`). 대기열은 11장이다.

### 10.4.4 중간에 무엇이 죽는다

가장 어려운 질문이다. 대표 시나리오는 **Field가 입장을 처리했는데 응답이 Gateway에 닿지 못하는** 경우다.

```mermaid
sequenceDiagram
  autonumber
  participant G as Gateway
  participant F as Field
  participant D as DBWorker
  G->>F: join (AdmissionId = A)
  F->>D: writer lease 획득
  D-->>F: 성공
  Note over F: 등록소에 A 등록 완료
  F--x G: 응답이 3초 안에 못 옴
  Note over G: HTTP 시한 초과 Unavailable
  G-->>G: FieldUnavailable 응답 후 연결 닫기
  G->>F: Leave (A) 시도
  alt Leave 성공
    F->>D: 마지막 저장 후 writer lease 반납
    Note over F: A 제거됨
  else Leave도 실패
    Note over F: A는 갱신이 안 오니 15초 뒤 만료
    F->>D: CleanExpired가 저장 후 반납
  end
```

1. 워커의 `Join`이 시한(3초)을 넘겨 예외를 던지고, `Run`의 `catch`가 `Unavailable = true` 결과를 샤드로 보낸다(677~685행).
2. `HandleResult`가 `FieldUnavailable`(1101)을 보내고 **연결을 닫는다**(`FieldAdmissionHandler.cs:38`).
3. 연결이 닫히면 `ClientDisconnected` 내부 패킷이 들어오고 `LoginHandler.HandleDisconnected`가 `Disconnected`를 부른다.

```csharp
    public void Disconnected(string sessionId)
    {
        if (_pending.TryRemove(sessionId, out var pending)) { EnqueueLeave(pending); return; }
        if (!_active.TryRemove(sessionId, out var command)) return;
        if (_options.ResumeGraceSeconds <= 0 || command.ResumeToken.Length == 0)
        {
            EnqueueLeave(command);
            return;
        }
        _detached[command.ResumeToken] = new DetachedAdmission(command, _time.GetTimestamp());
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:213-223`*

   `_pending`에 남은 입장이면 `EnqueueLeave`로 **반납 명령**을 넣는다(215행). 입장을 마치지 못한 세션은 붙잡아 둘 상태가 없으니 바로 정리한다.
4. 워커가 `Leave`를 꺼내 Field의 `/internal/field/leave`를 부른다(`FieldAdmissionProcessor.cs:753-767`). Field의 `LeaveAsync`는 등록소 항목을 지우고 **마지막 저장 뒤 writer lease를 반납**한다. 항목이 이미 없으면 `true`로 끝난다. 이 호출은 멱등이라 **두 번 불러도 안전하다.**
5. Leave조차 실패하면(Field가 정말 죽었다면) 마지막 방어선이다. 이 입장은 `_active`에 못 들어갔으니 아무도 갱신하지 않고 Field의 `TakeExpired`가 15초 뒤 걷어간다. Field 자체가 죽었다면 DB의 writer lease가 20초 뒤 만료되어 다음 입장이 새 `OwnerEpoch`로 인수한다(27장).

여기서 원칙이 보인다. **정상 경로가 반납하고, TTL은 실패를 받는다.** 반납이 이중 삼중으로 준비되어 있고 마지막에는 시간이 자원을 풀어 준다.

> **코드를 읽다가 발견한 의문 하나.** `FieldAdmissionKind` 위 주석(22행)은 "한 세션의 일들은 들어온 순서대로 처리된다"고 쓴다. 그런데 `_commands`는 하나의 `BlockingCollection`이고 워커가 2개다. 두 워커가 같은 큐에서 꺼내므로 같은 세션의 `Join`과 `Leave`가 **두 워커에서 동시에** 실행될 수 있다. 그러면 `Leave`가 `Join`보다 먼저 Field에 닿아 "없는 항목이라 성공"으로 끝나고, 곧이어 `Join`이 항목을 남기는 순서가 이론상 가능하다. 그 항목은 15초 뒤 만료되어 회수되지만 그동안 같은 캐릭터가 재입장하면 `AlreadyAdmitted`를 받을 것이다. **코드를 읽고 낸 추론이며 재현해 보지 않았다.** 확인하려면 워커 2개 상태에서 `Join` 도중 연결을 끊는 종단 시험이 필요하다. 이런 곳이 6부(26·29장)의 주제다.

이 모든 회수 경로를 한 장으로 그리면 다음과 같다.

![사고별 회수 지도](../images/ch10-reclaim-map.svg)

### 10.4.5 정상 반납

사용자가 게임을 끝내거나(`LeaveFieldRequest`) 서버가 정상 종료할 때도 같은 `Leave`다.

```csharp
                if (command.Kind == FieldAdmissionKind.Leave)
                {
                    try
                    {
                        Leave(command);
                        _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
                        _tokens.MarkOffline(_options.WorldId, command.User.AccountId, command.User.CharacterId, command.User.NickName);
                        _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldLeaveResult, command.SessionId,
                            new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, new FieldJoinResponse(), false, true)));
                    }
                    finally { Interlocked.Decrement(ref _pendingLeaves); }
                    continue;
                }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:646-658`*

반납의 **순서**를 읽어야 한다. `Leave(command)`가 먼저 인스턴스 자리를 반납하고 Field에 `leave`를 보낸다(Field는 저장 후 writer lease 반납). **그 다음에** `_tokens.Release`로 계정 lease를 반납하고, `MarkOffline`으로 접속 표시를 지우고, 결과를 샤드로 돌려 클라이언트에 알린 뒤 연결을 닫는다(`LeaveFieldHandler`). `finally`의 `_pendingLeaves` 감소는 정상 종료(drain) 때 "저장이 끝났는가"를 판정하는 유일한 값이다(33장).

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant S as 샤드 스레드
  participant W as 입장 워커
  participant F as Field
  participant R as Redis
  C->>S: LeaveFieldRequest
  S->>W: Leave 명령 (BeginLeave)
  W->>F: POST leave
  F-->>W: 저장 후 writer lease 반납됨
  W->>R: 계정 lease 반납 (owner 확인)
  W->>R: 접속 표시 삭제
  W-->>S: FieldLeaveResult
  S-->>C: LeaveFieldResponse 후 연결 닫기
```

순서가 바뀌면? 계정 lease를 **먼저** 풀면 그 순간 같은 계정이 새로 로그인할 수 있고, 새 입장의 writer lease 요청이 아직 풀리지 않은 이전 lease에 막혀 `Busy`로 실패한다. 순서는 취향이 아니라 정합성이다.

---

## 10.5 이 저장소가 단순화한 것과 못 한 것

이 장의 코드는 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 부족한 곳은 부족하다고 적는다. 전체 목록은 [production-gap](../../docs/production-gap.md)에 있고 아래는 이 장과 관련된 것만이다.

| 항목 | 현재 상태 | 상용이라면 |
| --- | --- | --- |
| 실패 이유 구분 | 티켓 만료·사용됨·낡음·중복 접속이 모두 `InvalidEnterFieldToken` 하나로 간다. Gateway 로그에서도 구분되지 않는다 | 서버 로그에는 세부 코드, 클라이언트에는 필요한 만큼만 |
| 입장 워커 | 스레드 2개가 동기 블로킹 HTTP로 Field를 부른다. 단순하고 동시 입장 수가 자연히 제한되지만 느린 Field 하나가 워커를 모두 붙잡을 수 있다 | `async` 호출, Field별 동시성 상한, 회로 차단기 |
| 같은 세션의 명령 순서 | 워커 2개라 `Join`·`Leave` 순서가 보장되지 않는다는 추론(10.4.4). 안전망은 lease 만료뿐 | 세션 해시로 워커 고정 또는 세션별 직렬화 |
| `VisionReset` 유실 | `Activate`가 넣은 `VisionReset`의 `TryAdd` 결과를 보지 않는다. 큐가 가득 차면 시야가 비어 보일 수 있다 | 반환값 확인과 재시도, 계측 |
| 티켓 파싱 실패 | Lua가 성공해 계정 lease를 잡은 뒤 내용 파싱이 실패하면 `owner`를 잃어 lease가 TTL(20초)까지 남는다(`Consume` 43~44행) | 파싱 실패 시 같은 `owner`로 반납 |
| 게임 Redis 한 대 | 티켓·계정 lease가 한 대에 의존한다. 죽으면 새 입장이 안 된다(`TokenLookupFailed`). 서비스 등록소는 여러 Redis로 나눴지만 이쪽은 아니다([production-gap 1.4](../../docs/production-gap.md)) | Sentinel 등 인프라 구성(이 저장소 코드 범위 밖) |

"확정 전 입장의 예약"이라는 별도 단계는 **없다.** "예약·확정"이라는 표현을 문서에서 보더라도 코드의 실체는 **Field의 한 번에 끝나는 `Join` + Gateway의 pending → active 두 칸**이다(10.3.9의 정정).

숫자(5·15·20·30초 등)는 `appsettings.json`과 코드의 **현재 기본값**이다. 이 장에서는 부하를 측정하지 않았고 처리량 숫자를 인용하지도 않았다.

---

## 10.6 직접 해 보기

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. 요약하면 Redis를 띄운 뒤 저장소 루트의 PowerShell에서 다음을 실행한다.

```powershell
dotnet build MMORPG.slnx -c Debug
dotnet build TestClient/TestClient.csproj -c Debug
./tools/local/Initialize-Development.ps1
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
./tools/local/Start-Servers.ps1 -SkipChecks
```

Redis가 `6379`가 아닌 곳이면 `MMORPG_REDIS`에 `주소:포트`를 지정하고 아래 `redis-cli`의 `-p`도 맞춘다. TestClient는 **같은 PowerShell 세션**에서 `./TestClient/bin/Debug/TestClient.exe`로 띄운다.

> **이 절의 관찰 결과는 코드와 설정에서 도출한 기대값이다.** 집필 중 전체 서버를 띄워 직접 실행하지는 않았다(실습 4의 테스트도 실행하지 않았다). 로그 문구는 코드의 `LogInformation` 문자열 그대로이고 값은 다르게 나올 수 있다.

### 실습 1. 정상 입장의 흔적 찾기

1. TestClient로 로그인하고 캐릭터를 골라 입장한다.
2. Redis 키를 본다.

   ```powershell
   redis-cli -p 6379 KEYS "online-account:*"
   redis-cli -p 6379 PTTL "online-account:1"      # 계정 ID는 로그인한 계정으로 바꾼다
   redis-cli -p 6379 KEYS "field-ticket:*"
   ```

   `online-account:{계정}`이 하나 있고 `PTTL`이 **5초마다 20,000 가까이로 다시 오른다**(갱신). `field-ticket:*`는 비어 있다(소비되며 지워졌다).
3. Gateway 로그에서 입장 요청 줄을 찾는다.

   ```powershell
   Select-String -Path .local-data/server-logs/gateway-world-1.stdout.log -Pattern "Field admission requested"
   ```

   `AccountId`, `CharacterId`, `AdmissionId`, `Kind=Join`, `Result=0`이 보여야 한다. `Result`는 `FieldAdmissionResult`의 숫자다(0 None, 3 AlreadyAdmitted, 4 Full). 같은 `AdmissionId`가 `field-*.stdout.log`에도 나타나는지 본다.

### 실습 2. 중복 접속 막기

같은 계정으로 클라이언트를 하나 더 띄워 로그인한다. 보통 LoginServer가 티켓 발급 단계에서 거절한다(첫째 겹). `redis-cli -p 6379 GET "online-account:{계정}"`은 **첫 접속의 `owner`**가 그대로다.

### 실습 3. Gateway를 죽여 보기

입장한 상태에서 Gateway 프로세스만 강제 종료한다(PID는 `.local-data/server-pids.json`. `Stop-Servers.ps1`은 drain이 반납해 주므로 이 실습에는 맞지 않는다). `PTTL "online-account:{계정}"`을 반복해서 보면 갱신이 끊겨 20초 안에 키가 사라진다. Field 로그에서 같은 시간대에 만료 정리(저장·반납)가 일어나는지 본다(15초). 그 사이 같은 계정의 재로그인은 거절될 것이다.

### 실습 4. 단위 테스트로 등록소 경계 보기

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~FieldAdmissionTests"
```

`FieldAdmissionTests.CapacityDuplicateAndExpiryBoundariesAreEnforced`가 같은 요청의 재시도(멱등), 같은 `AdmissionId`에 다른 내용(`InvalidRequest`), 정원 초과(`Full`), 그리고 `FakeTimeProvider`로 시간을 5초 흘렸을 때 항목이 만료되어 재입장이 되는 것을 한꺼번에 확인한다. 가짜 시간으로 lease 만료를 시험하는 방법이 볼거리다.

### 도전 과제

- `JoinAsync` 95~99행의 writer lease 반납을 잠시 주석 처리하고, 정원이 찬 Field에 같은 캐릭터가 입장을 시도하면 어떻게 되는지 예상해 보라(실행해 볼 때는 반드시 되돌린다).
- `ResolveChannel`이 0을 돌려주는 경로(185~191행)는 어떤 맵에서 일어나는가? `MapCatalog.IsInstanced`를 따라가 보라.

---

## 10.7 정리와 다음 장 연결

- **티켓은 일회용이고 Redis Lua가 원자적으로 소비한다.** 소비와 계정 lease 획득이 한 덩어리라 중복 접속과 티켓 재사용이 같은 자리에서 막힌다.
- **Gateway는 느린 일을 다른 스레드에 맡기고 결과를 내부 패킷으로 받는다.** 세션 상태는 샤드 스레드 하나만 바꾼다.
- **입장은 pending → active 두 칸이고 순서(`_active`에 먼저)가 중요하다.**
- **lease는 갱신하는 동안만 유효하다.** 5초 갱신, 15~20초 시한이 흔들림을 흡수하고 크래시를 회수한다.
- **잡은 것은 반드시 돌려준다.** 단계마다 보상 동작이 있고 반납이 이중 삼중이며 마지막은 TTL이 받는다.
- **내부 서버가 준 값도 검증한다.** 신뢰 경계는 프로세스 사이에도 있다.

코드를 읽다 찾은 약점(워커 두 개의 명령 순서, `VisionReset` 유실, 파싱 실패 시 lease 잔존)은 숨기지 않고 10.5절에 적었다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전망 위에 두고, 기록해 두는 것**이다.

다음 **11장 세션 수명**은 이 입장이 **끊겼다가 돌아오는** 경우를 다룬다. 지하철에서 끊긴 사용자가 60초 안에 재개 토큰으로 로그인 없이 돌아오는 과정, Gateway가 정상 종료하며 입장을 다른 Gateway에 넘기는 과정, 정원이 찼을 때의 접속 대기열이다. 이 장의 `Disconnected`가 `_detached`에 입장을 붙잡는 장면과 `Activate`가 재개 토큰을 쥐는 장면이 그 장의 출발점이다. 4부(12장)부터는 입장한 캐릭터를 Field가 50ms 틱으로 움직이는 이야기가 이어진다.

**함께 읽을 문서**: [세션 수명](ch11-session-lifecycle.md), [아키텍처](../part1-start/ch03-architecture.md), [배압과 상한 큐](../part6-concurrency/ch26-actor-queue-backpressure.md), [용어집](../appendix/a-glossary.md), [겪은 실패와 교훈](../part7-operations/ch36-failures-vs-production.md).

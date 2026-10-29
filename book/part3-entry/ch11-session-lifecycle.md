# 11장 세션 수명 — 재접속·인계·대기열

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 10장에서 **확정된 입장이 흔들리는 세 가지 경우**를 다룬다. 연결이 끊겼다가 돌아오는 경우, 접속을 받던 Gateway 프로세스가 내려가는 경우, 그리고 정원이 차서 입장 자체를 기다려야 하는 경우다. 셋 모두 "캐릭터를 한 곳에서만 쓴다"는 약속을 깨지 않으면서 사용자에게는 가능한 한 끊김이 보이지 않게 하려는 장치다. 코드를 따라가고, 어디서 약속이 위태로워지는지도 함께 적는다.

**먼저 알고 오면 좋은 것**: 10장의 pending·active와 lease 갱신([10장](ch10-gateway-field-entry.md)), Redis의 TTL과 `GETDEL`([9장](ch09-redis-ticket.md)). 용어가 낯설면 10장 10.2.2의 표를 먼저 본다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 지하철에서 끊긴 사용자가 60초 안에 로그인 없이 같은 캐릭터로 돌아오기까지, 그 사이 Gateway·Field·Redis가 각각 무엇을 쥐고 있는가.
2. Gateway를 정상 종료할 때 캐릭터가 월드를 한 번도 떠나지 않는 이유와, 같은 Gateway가 비정상으로 죽었을 때 결과가 다른 이유.
3. 정원이 찬 월드의 접속 대기열이 순번·정원·허가를 Lua 스크립트 한 번으로 정하는 방법과, 그 결과를 서버가 클라이언트에 밀어 주는 방법.
4. 이 저장소가 세션 수명에서 학습용으로 단순화했거나 못 한 것, 그리고 코드를 읽다 찾은 약점.

---

## 11.1 이 장에서 풀 문제

서버 입장에서 "접속"은 한 번 일어나는 사건이 아니라 **한동안 이어지는 상태**다. 그 상태는 사용자가 원하지 않아도 여러 방식으로 흔들린다.

- **지하철 터널.** 3초 동안 신호가 끊겼다가 돌아온다. 사용자는 게임을 그만둔 것이 아니다.
- **앱이 죽었다.** 사용자는 앱을 다시 켜고 로그인한다. 그런데 서버에는 방금 죽은 세션의 캐릭터가 아직 서 있다.
- **배포.** 운영자가 Gateway를 새 버전으로 바꾼다. 그 Gateway에 붙어 있던 사용자가 전부 "튕긴다".
- **출시일.** 정원이 1,000명인 월드에 1,500명이 몰린다. 5백 명은 문전에서 기다려야 한다.
- **장애.** Gateway 프로세스가 아무 예고 없이 죽는다.

여기서 서버가 풀어야 할 질문은 다음과 같다.

- **끊긴 것인가, 나간 것인가?** TCP 연결이 닫혔다는 사실만으로는 구분할 수 없다. 서버는 "그만두겠다"는 의사(`LeaveFieldRequest`)를 받았을 때만 나간 것으로 확신한다.
- **끊긴 동안 캐릭터는 어떻게 되는가?** 곧바로 지우면 터널을 지나온 사용자가 로그인부터 다시 해야 한다. 오래 두면 그동안 월드에 "주인 없는 캐릭터"가 서 있다.
- **그동안 계정은 누가 지키는가?** 다른 기기가 같은 계정으로 들어오면 한 캐릭터가 두 곳에서 움직인다(10장의 중복 접속 문제).
- **돌아온 사람이 진짜 그 사람인가?** 연결은 새로 맺은 것이다. 무엇으로 "같은 사람"임을 증명하는가.
- **프로세스를 바꿔도 캐릭터는 월드에 남아야 하는가?** 남는다면 누가 "이제 내가 주인이다"를 선언하고, 옛 주인이 계속 갱신해서 충돌하는 일은 어떻게 막는가.
- **자리가 모자랄 때 누가 먼저인가?** 줄을 세우되, 줄에 선 사람을 서버가 얼마나 오래 기억해야 하는가.

이 장의 절반은 앞의 두 질문에, 나머지는 인계와 대기열에 쓴다. 10장과 마찬가지로 **정상 경로보다 실패 경로**를 더 자세히 본다. 재접속은 정상일 때보다 "반쯤 끊긴" 상태에서 사고가 난다.

> **앞 장 요약 (10장)**: Gateway는 `FieldAdmissionProcessor`에 입장을 `_pending`으로 넣고, Field가 `join`을 받아들이면 `FieldEnterResponse`를 보낸 뒤 `_active`로 옮긴다. `_active` 입장은 5초마다 Field의 입장 lease(15초)와 Redis의 계정 lease(20초)를 갱신한다. 갱신이 끊기면 Field가 15초 뒤 캐릭터를 저장하고 걷어간다. `FieldEnterResponse`에는 **재개 토큰**이 실려 있다. 이 장은 그 토큰이 쓰이는 곳에서 시작한다.

---

## 11.2 큰 그림

### 11.2.1 세션의 한 평생

Gateway 코드에는 세션 상태를 나타내는 열거형이 없다. 대신 **어느 자료 구조에 들어 있는가**가 곧 상태다. 아래 그림은 이 장이 그 소속을 상태도로 옮겨 그린 것이다(그림의 이름과 번호는 이 장이 붙였다).

![Gateway 안의 세션 상태: 접속, 토큰 확인, 입장 중, 활성, 끊김 유예, 인계 기록, 퇴장](../images/ch11-session-states.svg)

| 상태 | 들고 있는 자료 구조 | 소유자 | 나가는 길 |
| --- | --- | --- | --- |
| 접속(미인증) | `ClientConnectionRegistry` | Gateway | 10초 안에 로그인하지 못하면 `AuthTimeoutMonitor`가 닫는다(10장) |
| 토큰 확인 중 | `LoginHandler._pendingLogins` | Gateway 샤드 스레드 | Redis 결과가 돌아오면 사라진다 |
| 입장 중 | `FieldAdmissionProcessor._pending` | Gateway | Field 응답 → `_active`, 또는 실패·끊김 → 퇴장 |
| 활성 | `FieldAdmissionProcessor._active` | Gateway | 로그아웃·kick → 퇴장, 연결 끊김 → 끊김·유예, drain → 인계 기록 |
| 끊김·유예 | `FieldAdmissionProcessor._detached` | Gateway(없으면 아무도 모른다) | 재개, 60초 만료, 갱신 실패 |
| 인계 기록 | Redis `gateway-handover:{월드}:{토큰}` | Redis | 다른 Gateway가 `GETDEL`, 12초 TTL, 못 넘기면 삭제 |
| 퇴장 | 없음(Field가 저장하고 지운다) | Field | — |

이 표에서 "끊김·유예"만 **Field가 모르는 상태**라는 점을 기억해 두자. Field는 연결이 끊긴 것을 전혀 알지 못한다. Field의 눈에는 갱신이 계속 오는 입장일 뿐이다(11.3.3).

### 11.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **재개 토큰** (`ResumeToken`) | 이미 인증·입장된 세션이 다시 붙을 때 내미는 값. 입장 때 한 번 만들어 `FieldEnterResponse`로 준다 | Gateway 메모리(`_detached`의 키), 클라이언트 메모리 |
| **유예** (`ResumeGraceSeconds`) | 끊긴 입장을 월드에 남겨 두는 시간. 기본 60초 | `GatewayOptions` |
| **detach(끊김)** | 활성 입장을 `_active`에서 빼 `_detached`로 옮기는 일. 이 장이 쓰는 말이다 | `FieldAdmissionProcessor.Disconnected` |
| **인계(handover)** | 내려가는 Gateway가 입장 기록을 Redis에 남기고 다른 Gateway가 이어받는 절차 | `HandoverStore` |
| **drain** | 정상 종료의 마무리 단계. 새 입장을 막고 이미 있는 입장을 저장·반납하거나 넘긴다 | `ServiceDrainService`, `GatewayDrainService` |
| **정원** (`WorldCapacity`) | 월드 하나가 동시에 받을 인원. 0이면 대기열을 쓰지 않는다 | `ClientAccess` 설정 |
| **SSE** (Server-Sent Events) | HTTP 연결을 열어 둔 채 서버가 한 줄씩 밀어 보내는 방식 | `POST /EnterFieldQueue` |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. 이 장의 `handover`와 `resume`은 용어집의 설명과 같은 뜻이다. 다만 resume은 "짧은 단절 뒤 이어 붙이기", handover는 "프로세스가 바뀌는 이어 붙이기"로 나눠 부른다.

### 11.2.3 시계 네 개

세션 수명은 시계의 문제다. 끊긴 순간부터 누가 몇 초 안에 무엇을 해야 하는지가 정해져 있다. 코드의 기본 설정으로 그린 그림은 다음과 같다.

![끊긴 뒤 Field lease, 계정 lease, 재개 유예가 유지되고 정리되는 시간표](../images/ch11-timers.svg)

| 시계 | 값 | 어디서 정하나 | 만료되면 |
| --- | ---: | --- | --- |
| Gateway의 갱신 주기 | 5초 | `GatewayServer/appsettings.json` `FieldRenewIntervalSeconds` | — |
| Field 입장 lease | 15초 | `FieldServer/appsettings.json` `LeaseSeconds` | Field가 저장하고 입장을 지운다(정리 주기 1초) |
| Redis 계정 lease | 20초 | `GatewayServer/appsettings.json` `AccountLeaseSeconds` | TTL로 사라져 새 로그인이 가능해진다 |
| 재개 유예 | 60초 | `GatewayOptions.ResumeGraceSeconds` 기본값(설정 파일에는 없다) | Gateway가 정식 퇴장(저장·반납)을 건다 |
| 인계 기록 | 12초 | `HandoverStore.Lifetime` 상수 | Redis가 지운다 |
| 인계 대기 | 8초 | `GatewayServer/appsettings.json` `HandoverWaitSeconds` | 못 넘긴 입장은 정식 퇴장 |
| 대기열 생존 신호 | 30초 | `RedisStore.QueueHeartbeatSeconds` 상수 | 줄에서 지워진다 |

숫자 사이의 관계를 읽어 두자. 갱신(5) < Field lease(15) < 계정 lease(20) < 유예(60)다. **Field lease가 계정 lease보다 짧은** 덕분에, Gateway가 죽었을 때 캐릭터가 저장되고 쓰기 권한이 풀린 뒤에야 같은 계정의 새 로그인이 열린다. 인계에서는 순서가 하나 더 붙는다. 인계 대기(8)는 인계 기록(12)과 Field lease(15)보다 짧다. 대기가 길면 Field가 먼저 캐릭터를 걷어가 넘길 것이 없어진다(`GatewayOptions.cs:77-84`의 주석이 이 조건을 적어 두었다).

### 11.2.4 끊긴 동안 누가 무엇을 쥐고 있나

사용자가 끊긴 직후 60초 동안, 같은 캐릭터에 걸린 "붙잡기"의 소유자는 다음과 같다.

| 붙잡는 것 | 쥔 곳 | 누가 유지하나 | 근거 |
| --- | --- | --- | --- |
| 입장 항목 (`AdmissionRegistry`) | Field 메모리 | Gateway의 5초 갱신 | `MaintainDetached` |
| 캐릭터 writer lease | DB | Field(주기 저장·갱신) | 10장·27장 |
| 계정 lease (`online-account:{계정}`) | Redis | Gateway의 5초 갱신 | `MaintainDetached` |
| 인스턴스 맵 자리 | Redis | Gateway의 5초 갱신 | `RefreshInstanceSlot` |
| 재개 토큰 | Gateway 메모리 `_detached`, 클라이언트 메모리 | 그 Gateway 프로세스 | `Disconnected` |

**표의 마지막 줄이 이 장의 약점 하나를 미리 보여 준다.** 재개 토큰을 아는 곳은 그 Gateway 프로세스의 메모리뿐이다. 프로세스가 죽으면 토큰은 사라지고, 입장 항목은 15초 뒤 Field가 걷어간다. 그래서 인계라는 별도 절차가 필요했다. 접속을 받는 프로세스를 정상적으로 바꿀 때에만 토큰을 Redis로 옮길 수 있기 때문이다.

---

## 11.3 코드 따라가기 1: 끊겼다가 돌아오는 길

### 11.3.1 끊김을 아는 법

Gateway가 클라이언트가 사라진 것을 아는 방법은 하나, **소켓 이벤트**다. SuperSocketLite가 세션이 닫혔다고 알리면 `OnClosed`가 불린다.

```csharp
    private void OnClosed(ClientSession session, CloseReason reason)
    {
        try
        {
            // 상한 초과로 거절된 연결은 센 적이 없으므로 돌려주지 않는다.
            if (session.CountedAddress is { } address) _addressGuard.Release(address);
            _connections.Unregister(session.SessionID);
            _dispatcher.Enqueue(NetworkPacket.ClientDisconnected(session.SessionID));
            _logger.LogInformation("세션 {SessionId} 접속 해제: {Reason}", session.SessionID, reason);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "세션 {SessionId} 접속 해제 처리 실패", session.SessionID);
        }
    }
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:170-184`*

세션 등록을 지우고(`Unregister`), 닫힘을 **내부 패킷**(`ClientDisconnected`)으로 만들어 패킷 디스패처에 넣는다. 닫힌 이유(`CloseReason`)는 로그에만 남고 처리에는 쓰이지 않는다. 클라이언트가 정말 나간 것인지, 신호가 끊긴 것인지는 이 단계에서도 구분하지 않는다.

내부 패킷으로 넣는 이유는 10장에서 본 순서 보장이다. `PacketDispatcher`는 세션 ID의 해시로 샤드를 정하므로, 같은 세션의 패킷들이 **끊김 통지까지 포함해서** 한 샤드 스레드에서 차례로 처리된다. 끊기기 직전에 도착한 `MoveInput`이 끊김보다 늦게 처리되는 일은 없다.

```mermaid
flowchart TD
  A["TCP 연결이 닫힘<br/>SessionClosed"] --> B["OnClosed가 ClientDisconnected<br/>내부 패킷을 샤드에 넣는다"]
  B --> C["샤드 스레드<br/>LoginHandler.HandleDisconnected"]
  C --> D{"입장 상태는?"}
  D -->|"_pending (입장 중)"| E["바로 Leave 명령<br/>붙잡을 상태가 없다"]
  D -->|"_active + 재개 토큰"| F["_detached에 보관<br/>유예 60초 시작"]
  D -->|"_active + 유예 0초"| E
  D -->|"둘 다 아님"| G["할 일 없음"]
```

샤드 스레드에서 실행되는 처리기는 다음과 같다.

```csharp
    private void HandleDisconnected(NetworkPacket packet)
    {
        _pendingLogins.TryRemove(packet.SessionId, out _);
        if (_users.Find(packet.SessionId) is { } user && _loginAtUnixMs.TryRemove(packet.SessionId, out var loginAt))
        {
            var seconds = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - loginAt) / 1000;
            _gameLog.Enqueue(GameEventType.Logout, user.AccountId, user.CharacterId, seconds);
        }
        _fieldAdmission.Disconnected(packet.SessionId);
        _users.Remove(packet.SessionId);
    }
```
*`GatewayServer/Handlers/LoginHandler.cs:222-232`*

224행이 토큰 조회 중이던 표시를 지우고, 225~229행이 접속 시간을 계산해 `Logout` 게임 로그를 남긴다. 230행이 `FieldAdmissionProcessor.Disconnected`를 불러 입장의 운명을 정하고, 231행이 이 세션의 사용자 등록(`UserManager`)을 지운다. 세션 ID가 사용자 등록의 키이므로, 끊긴 세션의 등록은 반드시 지워야 새 세션이 같은 계정으로 등록될 수 있다.

> **코드를 읽다 찾은 약점 ①: 끊김은 TCP가 알려 줄 때만 안다.** Gateway의 네트워크 설정(`GatewayNetworkServer.cs:127-139`)에는 유휴 세션 정리나 응용 계층의 하트비트가 없다. 케이블이 뽑히거나 공유기가 죽어서 **FIN도 RST도 오지 않는** 반쯤 열린 연결은 운영체제의 TCP 타임아웃이 소켓 오류를 일으킬 때까지 `_active`에 남는다. 그동안 입장은 정상으로 갱신되고, 같은 사용자가 새 연결로 `ResumeRequest`를 보내도 `_detached`에 토큰이 없으므로 거절된다(11.3.4의 사다리). SuperSocketLite의 KeepAlive·유휴 정리 기본값이 이를 얼마나 줄이는지는 이 장에서 확인하지 못했다. 이 저장소의 선택이 "소켓 이벤트를 믿는다"라는 점만 코드로 확인했다.

### 11.3.2 `Disconnected`: 세 갈래

10장이 `_pending` 쪽 갈래를 다뤘으므로, 여기서는 전체 코드를 다시 보고 **활성 입장이 끊겼을 때**에 집중한다.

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

- **215행** 입장 중(`_pending`)이던 세션이면 `EnqueueLeave`로 정식 퇴장을 건다. 입장을 마치지 못했으니 돌아올 자리가 없다.
- **216행** `_active`에도 없으면(이미 정리됐거나 인증 전 연결) 할 일이 없다.
- **217~221행** 유예 시간이 0 이하이거나 재개 토큰이 없으면 예전 동작(바로 정식 퇴장)이다. `ResumeGraceSeconds = 0`이 재개 기능을 끄는 스위치다.
- **222행** 그렇지 않으면 입장 명령을 **재개 토큰을 키로** `_detached`에 보관하고 끊긴 시각을 적는다. Field에는 아무것도 알리지 않는다. Redis도 건드리지 않는다.

정식 로그아웃은 이 길을 타지 않는다. 클라이언트가 `LeaveFieldRequest`를 보내면 `LeaveFieldHandler`가 `BeginLeave`를 불러 `_active`에서 빼고 곧바로 `Leave`를 건다. **"나간다"는 의사 표시가 있어야만 유예 없이 나가는 것**이다. 의사 표시 없이 닫힌 연결은 모두 끊김으로 본다.

재개 토큰은 어디서 오는가. 입장을 시작하는 `Begin`이 한 번 만든다.

```csharp
        var command = new FieldAdmissionCommand(sessionId, Guid.NewGuid().ToString("N"), user, FieldAdmissionKind.Join,
            Interlocked.Increment(ref _routeEpoch), Guid.NewGuid().ToString("N"));
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:193-194`*

`AdmissionId`와 재개 토큰이 각각 `Guid.NewGuid().ToString("N")`이다. 무작위 128비트 값이라 추측으로 맞힐 수 없다. 이 토큰은 `FieldAdmissionHandler`가 `FieldEnterResponse`에 실어 클라이언트에 보낸다. 성공한 입장에만 싣고 실패한 입장에는 비워 둔다(`FieldAdmissionHandler.cs:32-39`, 10장).

### 11.3.3 붙잡는 동안: 두 번째 일자리

끊긴 입장을 `_detached`에 넣어 두기만 하면 15초 뒤 Field가 캐릭터를 걷어간다. 그래서 Gateway의 5초 타이머는 활성 입장뿐 아니라 끊긴 입장도 돌본다.

타이머 콜백 `RenewOnce`(`FieldAdmissionProcessor.cs:120-125`)가 `RenewActive()`에 이어 `MaintainDetached()`를 부른다. 앞의 실행이 아직 끝나지 않았으면 이번 주기를 건너뛴다는 점은 10장에서 설명했다. 첫째 일(활성 입장 갱신)은 10장이 다뤘고, 이 장은 둘째 일을 본다.

```csharp
    private void MaintainDetached()
    {
        if (_detached.IsEmpty) return;
        var grace = TimeSpan.FromSeconds(_options.ResumeGraceSeconds);
        foreach (var (token, entry) in _detached.ToArray())
        {
            var expired = _time.GetElapsedTime(entry.DetachedAtTimestamp) >= grace;
            if (!expired && RenewOne(entry.Command) && _tokens.Renew(entry.Command.User.AccountId, entry.Command.User.AccountOwnerToken))
            {
                // 돌아올 자리를 지키려면 인스턴스 자리도 함께 붙잡아야 한다.
                RefreshInstanceSlot(entry.Command.User);
                continue;
            }
            if (_detached.TryRemove(token, out var dropped)) ReleaseDetached(dropped.Command);
        }
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:834-849`*

- **837, 840행** 끊긴 시각(`DetachedAtTimestamp`)부터 유예 시간이 지났는지 `TimeProvider`로 잰다. 테스트가 가짜 시간을 넣을 수 있게 한 것이다.
- **841행** 아직 유예 안이면 **Field 입장 lease 갱신**(`RenewOne`)과 **Redis 계정 lease 갱신**을 모두 성공시켜야 유지된다. 하나라도 실패하면 유지하지 않는다.
- **844행** 인스턴스 맵에 서 있었다면 그 자리도 계속 붙잡는다.
- **847행** 유예가 끝났거나 갱신이 실패하면 `_detached`에서 빼고 `ReleaseDetached`를 부른다.

`ReleaseDetached`(`FieldAdmissionProcessor.cs:874-879`)는 10장의 정식 퇴장(`Leave`: Field가 저장하고 writer lease를 반납)을 부르고, 그다음 **계정 lease를 반납**한다. 예외가 나도 삼키고 계정 lease 반납으로 넘어간다. Field가 대답하지 못해도 계정 lease만은 풀어야 사용자가 다시 로그인할 수 있기 때문이다. 순서는 10장과 같다. 저장과 writer lease 반납이 먼저, 계정 lease가 나중이다.

그럼 Field는 이 사이에 무엇을 하고 있는가. **아무것도 모른다.** Field의 `AdmissionRegistry.Renew`는 갱신 요청에 든 입장 ID가 자기 등록소에 있고 **주인 Gateway가 맞고 만료되지 않았는지**만 본다.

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

**156행의 `GatewayInstanceId` 비교**가 중요하다. 입장 항목에는 "이 입장의 주인 Gateway"가 적혀 있다. 주인이 아닌 Gateway의 갱신은 "없음"(`MissingAdmissionIds`)으로 돌아간다. 11.4의 인계가 이 값을 바꾸는 것으로 주인을 교체한다.

끊긴 동안 캐릭터는 월드에서 **그대로 서 있다.** 틱마다 NPC와 상호작용하고, 주기 저장(5초)도 계속된다. 저장 대상을 고르는 `FieldWorld.CollectDueSaves`가 월드의 **모든 플레이어**를 훑고 세션이 연결돼 있는지는 보지 않기 때문이다(`FieldWorld.cs:53-61`). 코드에서 "끊긴 캐릭터를 무적 처리하는 곳"은 찾지 못했다(`FieldServer`·`SharedWorld`를 `무적`·`invulnerable`·`invincible`로 검색). 그러면 필드에서 몬스터에게 맞는 중에 끊긴 캐릭터는 60초 동안 맞을 수 있다는 뜻이다. 이것이 의도인지 빈틈인지는 이 장에서 판단하지 못했고, 11.8에 적어 둔다.

Field가 이 캐릭터의 시야 패킷을 계속 만들어 보내면 어떻게 되는가. 그 세션은 이미 닫혔다. Gateway가 Field 링크에서 패킷을 받아 클라이언트로 내보내는 곳에서 버린다.

```csharp
            if (!_admissions.TryGetDeliveryRoute(forwarded.SessionId, forwarded.AdmissionId, out var route)
                || route.RouteEpoch != forwarded.RouteEpoch || !_connections.IsConnected(forwarded.SessionId))
            {
                _metrics.ForwardDropped();
                continue;
            }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:226-231`*

끊긴 입장은 `_active`에 없으므로 `TryGetDeliveryRoute`가 실패하고 `ForwardDropped` 지표만 오른다. 이 지표가 유예 중인 세션 수만큼 꾸준히 오른다면 정상이다. 다음 절의 재개가 `VisionReset`을 거는 이유가 여기 있다. 버려진 `Enter`를 Field는 "이미 보냈다"고 기억하기 때문이다.

### 11.3.4 재개 요청 받기

사용자가 돌아오면 새 TCP 연결(새 세션 ID)을 맺고, 로그인 대신 `ResumeRequest`를 보낸다. 담긴 것은 계정 ID와 입장 때 받은 재개 토큰이다(`SharedProtocol/Messages.cs:63-69`).

```csharp
        var request = MemoryPackSerializer.Deserialize<ResumeRequest>(packet.Data);
        if (request is null || request.AccountId <= 0 || string.IsNullOrWhiteSpace(request.ResumeToken)
            || !_fieldAdmission.TryBeginResume(sessionId, request.AccountId, request.ResumeToken, out var user))
        {
            ReplyResume(sessionId, GatewayErrorCode.ResumeRejected);
            _connections.Close(sessionId);
            return;
        }

        // 세션 ID가 바뀌었으므로 UserManager에도 새로 등록한다. 실패하면 재결합을 진행할 수 없다.
        var addResult = _users.Add(sessionId, user.AccountId, user.CharacterId, user.NickName,
            user.WorldId, user.ChannelId, user.MapId, user.AccountOwnerToken);
        if (addResult != GatewayErrorCode.None)
        {
            ReplyResume(sessionId, addResult);
            _connections.Close(sessionId);
            return;
        }

        ReplyResume(sessionId, GatewayErrorCode.None);
    }
```
*`GatewayServer/Handlers/LoginHandler.cs:185-205`*

- **발췌 위(177~183행)** 프로토콜 버전을 먼저 보고(10장과 같다), 이 세션이 이미 사용자로 등록됐거나 로그인 조회 중이면 `AlreadyLoggedIn`으로 거절하되 **연결은 끊지 않는다**.
- **186~192행** 값이 비정상이거나 `TryBeginResume`이 거절하면 `ResumeRejected`로 답하고 **연결을 끊는다**. 정상 클라이언트는 이런 요청을 보내지 않으므로 거절과 끊기를 함께 한다.
- **195~202행** 세션 ID가 바뀌었으므로 `UserManager`에 새로 등록한다. 이 등록이 실패하면(예: 같은 계정이 이미 등록됨, 정원 초과) 거절하고 끊는다.
- **204행** 모든 검사를 통과하면 `ResumeResponse(0)`을 **즉시** 보낸다. 이 시점에 Field에는 아직 아무것도 하지 않았다. 입장 명령은 `TryBeginResume`이 큐에 넣어 두었고, 결과는 비동기로 돌아온다.

판정을 순서대로 그리면 다음과 같다.

```mermaid
flowchart TD
  R["ResumeRequest 도착"] --> P{"계정 ID와 토큰이<br/>정상 값인가"}
  P -->|아니오| X["ResumeRejected 응답 후 연결 끊기"]
  P -->|예| T{"_detached에<br/>이 토큰이 있는가"}
  T -->|있음| A{"계정 ID가 일치하고<br/>명령 큐에 넣을 수 있나"}
  A -->|아니오| Y["토큰을 _detached에 되돌려 놓고 거절"]
  A -->|예| OK["Resume 명령<br/>Field /internal/field/resume"]
  T -->|없음| H{"Redis 인계 기록을 집을 수 있고<br/>계정·월드가 일치하는가"}
  H -->|아니오| X
  H -->|예| OK2["Handover 명령<br/>Field /internal/field/handover"]
  OK --> U["UserManager에 새 세션 등록<br/>실패하면 거절 후 끊기"]
  OK2 --> U
  U --> Z["ResumeResponse 0"]
```

`TryBeginResume`이 이 사다리의 중심이다.

```csharp
    public bool TryBeginResume(string sessionId, long accountId, string resumeToken, out ConnectedUser user)
    {
        user = null;
        if (string.IsNullOrEmpty(resumeToken)) return false;
        // 내가 붙잡고 있던 것이 아니면, 내려간 Gateway 가 남긴 기록을 집어 이어받는다.
        if (!_detached.TryRemove(resumeToken, out var detached)) return TryBeginHandover(sessionId, accountId, resumeToken, out user);
        if (detached.Command.User.AccountId != accountId)
        {
            // 남의 토큰이다. 원래 주인의 자리는 그대로 둔다.
            _detached[resumeToken] = detached;
            return false;
        }

        var resumed = detached.Command with { SessionId = sessionId, Kind = FieldAdmissionKind.Resume };
        if (!_pending.TryAdd(sessionId, resumed) || !_commands.TryAdd(resumed))
        {
            _pending.TryRemove(sessionId, out _);
            _detached[resumeToken] = detached;
            return false;
        }
        user = resumed.User;
        return true;
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:229-251`*

- **234행** `_detached.TryRemove`가 **토큰을 소비**한다. `ConcurrentDictionary`의 `TryRemove`는 원자적이라 같은 토큰으로 동시에 두 요청이 와도 하나만 성공한다. 실패하면(내 메모리에 없으면) 11.4의 인계 경로로 넘어간다.
- **235~240행** 토큰은 맞는데 계정 ID가 다르면 **남의 토큰**이다. 이미 꺼냈으므로 **그대로 돌려놓고** 거절한다. 공격자가 남의 토큰을 맞혀 보는 요청 한 번으로 원래 주인의 자리를 날리지 못하게 하는 방어다.
- **242행** 원래 입장 명령을 복사하되 세션 ID만 새것으로, 종류만 `Resume`으로 바꾼다. `AdmissionId`·`RouteEpoch`·재개 토큰은 그대로다. 입장 자체는 같은 입장이다.
- **243~248행** `_pending`에 넣고 명령 큐에 넣는다. 둘 중 하나라도 실패하면(큐가 가득 참 등) 롤백하고 토큰을 되돌려 놓는다. 사용자는 거절을 받지만 다시 시도할 수 있다.

`UserManager.Add`(`UserManager.cs:18-29`)가 하는 검사도 재개 경로에서 그대로 적용된다.
세션 ID가 이미 있으면 `DuplicateSession`, **같은 계정이 이미 등록돼 있으면 `AccountAlreadyConnected`**, 정원(`MaxConnectionNumber`)을 넘으면 `ServerFull`이다. 끊긴 세션의 등록은 11.3.1에서 지워졌으므로 정상 재개는 두 번째 검사를 통과한다. 그러나 **옛 연결의 끊김이 아직 처리되지 않았다면**(반쯤 열린 연결) 이 검사에 걸린다. 11.3.1의 약점과 같은 뿌리다.

### 11.3.5 Field: 세션 ID만 갈아 끼운다

Gateway의 입장 워커 스레드가 `Resume` 명령을 꺼내 Field에 HTTP로 보낸다(`FieldAdmissionProcessor.cs:710-729`).

요청에 담기는 것은 Gateway 이름, `AdmissionId`, **새 세션 ID**뿐이다. 캐릭터 정보는 없다. 캐릭터는 Field가 이미 들고 있다. Field의 엔드포인트(`FieldServer/Program.cs:140-146`)는 HTTP 스레드에서 입장 등록소를 바꾸지 않고 **게임 루프 스레드**로 일을 넘긴다.

```csharp
    public Task<FieldJoinResponse?> ResumeAsync(FieldResumeRequest request, CancellationToken token)
        => OnLoopAsync<FieldJoinResponse?>(() =>
        {
            if (!_registry.Rebind(request.GatewayInstanceId, request.AdmissionId, request.SessionId, out var player)) return null;
            player.Vision.Reset();
            QueuePublic(player, player.Progress(), PacketId.CharacterProgress);
            QueueSkillList(player);
            QueuePublic(player, new EquipmentInventoryResponse { Result = 0, State = player.Equipment }, PacketId.EquipmentInventoryResponse);
            _logger.LogInformation("Session resumed. Character={CharacterId} Admission={AdmissionId}", player.Admission.CharacterId, request.AdmissionId);
```
*`FieldServer/World/FieldRuntime.cs:1168-1176`*

- **1169행** `OnLoopAsync`는 이 람다를 게임 루프 스레드에서 실행해 달라는 뜻이다. 월드 상태는 그 스레드 하나만 바꾸므로 잠금이 필요 없다(12·13장).
- **1171행** `Rebind`가 입장 항목을 찾아 세션 ID를 갈아 끼운다. 못 찾으면(이미 만료됨) `null`, HTTP는 409다. Gateway의 `Resume()`은 409를 `InvalidRequest`로 바꿔 돌려준다(726행).
- **1172행** `Vision.Reset()`이 시야 기억을 지운다. 클라이언트 화면은 비어 있으므로 다음 AOI 주기가 주변 엔티티를 **전부 `Enter`로 다시** 보내게 한다(16장).
- **1173~1175행** 진행도(레벨·경험치), 스킬 목록, 장비·인벤토리를 새 세션에 다시 보낸다. 이것도 클라이언트가 처음 입장할 때 받던 것들이다.
- **발췌 밖(1177~1188행)** 돌려주는 위치(`SpawnX/Y`)는 입장 때의 스폰이 아니라 **지금 캐릭터가 서 있는 곳**(`player.X/Y`)이다.

`Rebind` 자체는 짧다.

```csharp
    public bool Rebind(string gatewayInstanceId, string admissionId, string sessionId, out PlayerState player)
    {
        lock (_gate)
        {
            player = null!;
            if (string.IsNullOrEmpty(sessionId) || !_entries.TryGetValue(admissionId, out var entry)
                || entry.Request.GatewayInstanceId != gatewayInstanceId) return false;
            // Entry.Request는 PlayerState.Admission과 같은 객체다. 여기만 고치면 양쪽이 함께 바뀐다.
            entry.Request.SessionId = sessionId;
            _entries[admissionId] = entry with { LastRenewedTimestamp = _timeProvider.GetTimestamp() };
            player = entry.Player;
            return true;
        }
    }
```
*`FieldServer/AdmissionRegistry.cs:105-118`*

110~111행의 조건은 입장 ID가 있고 **주인 Gateway가 요청한 Gateway와 같을 때만** 통과시킨다는 뜻이다. 주석이 말하듯 `Entry.Request`는 `PlayerState.Admission`과 **같은 객체**라 여기만 고치면 양쪽이 함께 바뀐다(113행). `RouteEpoch`는 건드리지 않는다. 맵이 바뀐 것이 아니고 옛 연결은 이미 닫혀 늦은 패킷이 올 곳이 없기 때문이다. 마지막 갱신 시각도 새로 찍어(114행) 갱신 시한을 넉넉히 새로 시작한다.

### 11.3.6 결과가 돌아오는 길

Field의 응답은 10장에서 본 길로 돌아온다. 워커가 결과를 내부 패킷으로 만들어 샤드에 넣고, `FieldAdmissionHandler`가 클라이언트에 `FieldEnterResponse`를 보낸다. 입장과 재개가 **같은 길**이다. 갈라지는 곳은 워커가 Field의 어느 엔드포인트를 부르는가뿐이다.

```csharp
                var response = command.Kind != FieldAdmissionKind.Resume ? Join(command)
                    : command.HandoverFrom.Length > 0 ? Handover(command) : Resume(command);
                if (command.Kind == FieldAdmissionKind.Resume) _metrics.SessionResumed(response.Result == (int)FieldAdmissionResult.None);
                // 이 줄이 상관 추적의 시작점이다. Field·DBWorker의 요청 로그가 같은 상관 ID로 뒤를 잇는다.
                _logger.LogInformation("Field admission requested. AccountId={AccountId} CharacterId={CharacterId} AdmissionId={AdmissionId} Kind={Kind} Result={Result}",
                    command.User.AccountId, command.User.CharacterId, command.AdmissionId, command.Kind, response.Result);
                _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, command.SessionId,
                    new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, response, false, false, command.ResumeToken)));
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:668-675`*

668~669행이 한 줄로 세 경우를 가른다. 종류가 `Resume`이 아니면 `Join`, `Resume`인데 `HandoverFrom`(이전 주인 이름)이 있으면 `Handover`(11.4), 없으면 `Resume`이다. 670행은 재개 성공·거절을 지표(`SessionResumed`)로 센다. 입장 로그(672행)의 `Kind=Resume`이 재개와 인계를 함께 가리킨다는 점은 실습에서 확인한다.

전체 흐름은 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant G as Gateway 샤드 스레드
  participant W as 입장 워커
  participant F as Field
  Note over C,G: 연결이 끊겼고 입장은 _detached에 있다
  C->>G: 새 TCP 연결 + ResumeRequest(계정, 토큰)
  G->>G: _detached.TryRemove (토큰 소비)
  G->>W: Resume 명령 (새 세션 ID)
  G-->>C: ResumeResponse 0
  W->>F: POST /internal/field/resume
  F->>F: Rebind 세션 ID 교체 + 시야 초기화
  F-->>W: 입장 정보 (맵·현재 위치)
  W-->>G: FieldAdmissionResult
  G-->>C: FieldEnterResponse (재개 토큰 포함)
  G->>G: Activate: _active에 넣고 pending에서 제거
  G->>W: VisionReset 명령
  W->>F: POST /internal/field/resume (시야 다시)
  F-->>C: 주변 엔티티 Enter (Gateway 경유)
```

`Activate`는 10장의 것 그대로다.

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

**재개 때도 `Activate`가 `VisionReset`을 한 번 더 건다.** 그래서 Field 로그에는 한 번의 재개에 `Session resumed`가 **두 번** 찍힌다. 첫째는 세션 교체, 둘째는 `FieldEnterResponse`를 받은 뒤의 시야 초기화다. 11.4.7의 실행 로그에서 두 줄을 실제로 볼 수 있다.

> **문서와 코드가 다른 곳 ①: 재개 토큰은 "소비 후 삭제"가 아니다.** 세션 수명은 재개 토큰을 "60초 안에 한 번만 다시 잇고, 소비 후 삭제한다"고 쓴다. 코드는 약간 다르다. `_detached`에서 **꺼내는** 것은 맞다(234행). 그러나 242행의 `with`가 재개 토큰을 그대로 복사하고, `FieldAdmissionHandler`가 `result.ResumeToken`(= 같은 토큰)을 새 `FieldEnterResponse`에 다시 실어 준다. 즉 **같은 입장의 재개 토큰은 입장 내내 같은 값**이고, "끊긴 동안에만" 유효한 것이다. 같은 토큰으로 두 번 재개할 수 없다는 보증(종단 검사 `VerifySessionResumeAsync`가 확인한다)은 "이미 활성이면 `_detached`에 없다"에서 나온다. 토큰을 재개할 때마다 새로 갈지 않으므로, **유출된 토큰은 다음 끊김 때 다시 쓰일 수 있다.** 전송 구간이 암호화되어 있고(5장) 계정 ID도 함께 맞아야 하지만, 상용이라면 재개마다 토큰을 새로 발급하는 편이 안전하다.

### 11.3.7 클라이언트 쪽에서 본 재접속

서버가 아무리 붙잡아 줘도 클라이언트가 돌아오는 법을 모르면 소용없다. TestClient의 `FieldScene`은 `Disconnected` 이벤트를 받으면 재접속을 시작한다.

```csharp
            else if (networkEvent.Type == GatewayEventType.Disconnected)
            {
                // 예전에는 이 이벤트를 받고도 버렸다. 이제는 재개 토큰으로 이어 붙이기를 시도한다.
                BeginReconnect(gameTime);
            }
```
*`TestClient/Scenes/FieldScene.cs:1002-1006`*

재접속 코드는 `FieldScene.cs:608-678`에 모여 있다. 토큰이 없거나 Gateway 주소를 모르면 로그인 화면으로 간다. 있으면 재접속 상태로 들어가 **입력과 시야를 비우고**(624~626행) 서버가 붙잡아 주는 시간(`ResumeGraceSeconds = 60`) 뒤를 데드라인으로 잡는다.

- **652~659행** 데드라인 전에는 **지수 백오프**(1·2·4·8·8…초)로 `TryResumeAsync`를 반복한다. 서버가 아직 안 돌아왔는데 초당 몇 번씩 두드리면 복구를 방해하기 때문이다.
- **663~678행** 한 번의 시도는 `ConnectAsync` → `ResumeAsync` → `WaitForFieldEntryAsync`다. 서버 쪽 `ResumeResponse`가 0이고, 이어지는 `FieldEnterResponse`의 캐릭터 ID가 **원래 캐릭터와 같아야** 성공이다. 어느 단계든 예외나 비정상 코드면 `false`다.
- **644~650행** 60초가 지나면 연결을 끊고 로그인 화면으로 돌아간다.

이 클라이언트는 학습용 참고 구현이며 코드에서 눈에 띄는 단순화가 셋 있다.

- **60초가 클라이언트 상수로 복제돼 있다**(82행). 서버의 `ResumeGraceSeconds`와 연결된 곳이 없어 서버 설정을 바꾸면 클라이언트가 어긋난다. 서버가 `FieldEnterResponse`로 유예 시간을 알려 주는 편이 맞다.
- **거절 이유를 구분하지 않는다.** `ResumeRejected`(토큰이 이미 소비되었거나 만료됨)를 받아도 데드라인까지 계속 재시도한다. 토큰이 없다는 것이 확실한 경우에는 곧바로 로그인으로 가는 편이 사용자에게 낫다.
- **재개 토큰이 메모리에만 있다.** 앱이 종료되면 토큰도 사라진다. 그 사용자는 서버에 남은 캐릭터를 되찾을 방법이 없고, 유예가 끝나는 최대 60초 동안 계정 lease가 살아 있어 **자기 계정으로 로그인하지도 못한다**(중복 로그인으로 거절된다). 이 마지막 문장은 코드에서 도출한 것이고 직접 재현하지는 않았다. 근거는 `MaintainDetached`가 유예 동안 계정 lease를 계속 갱신하는 것(841행)과 LoginServer의 티켓 발급 스크립트가 `online-account`가 있으면 거절하는 것(`LoginServer/Infrastructure/Redis/RedisStore.cs:17`)이다.

---

## 11.4 코드 따라가기 2: Gateway 인계

### 11.4.1 재개와 무엇이 다른가

11.3의 재개는 **Gateway가 살아 있다**는 전제 위에 서 있다. 끊긴 입장을 붙잡는 것(`_detached`, 갱신 타이머)이 모두 그 프로세스의 메모리와 스레드이기 때문이다. 배포로 Gateway를 내리면 이 전제가 깨진다.

- 예전에는 Gateway를 내리면 붙어 있던 세션이 전부 끊겼고, 입장은 정식 퇴장(저장·반납)이 됐다. 데이터는 안전했지만 사용자에게는 "튕김"이었다(`HandoverStore.cs`의 클래스 주석이 이 역사를 적어 두었다).
- 지금은 내려가는 Gateway가 **입장을 다른 Gateway가 이어받을 수 있게 Redis에 남기고** 사라진다. 캐릭터는 Field에서 한 번도 나가지 않는다. 로그인도, 저장도, 재입장도 없다.

핵심은 "누가 주인인가"를 **Field의 입장 항목에 적힌 Gateway 이름**으로 판단한다는 점이다. 인계는 이 이름을 옛 Gateway에서 새 Gateway로 바꾸는 일이다.

### 11.4.2 종료의 순서

정상 종료의 첫 동작은 "손님을 더 받지 않는다"이고, 그 사실을 바깥에 알리는 수단이 readiness다. 모든 서버가 공통으로 쓰는 `ServiceDrainService`가 그 순서를 쥔다.

```csharp
    public async Task StopAsync(CancellationToken token)
    {
        if (!state.BeginDrain()) return;
        logger.LogInformation("Drain started. ReadinessGraceMs={ReadinessGraceMs}", (int)readinessGrace.TotalMilliseconds);
        try
        {
            if (readinessGrace > TimeSpan.Zero) await Task.Delay(readinessGrace, token);
            if (drain is not null) await drain(token);
            logger.LogInformation("Drain finished.");
```
*`SharedObservability/ServiceDrain.cs:44-52`*

`BeginDrain()`이 상태를 바꾸면(46행) readiness 검사(`AddDrainCheck`)가 즉시 실패해 앞단이 이 인스턴스를 후보에서 뺀다. 그다음 `readinessGrace`만큼 기다리고(50행) 서버별 마무리 작업(51행)을 돌린다. Gateway는 이 서비스를 **가장 마지막에** 등록한다.

```csharp
    // 마지막에 등록해야 가장 먼저 멈춘다 — 네트워크와 작업 스레드가 아직 살아 있을 때 반납해야 하기 때문이다.
    builder.Services.AddServiceDrainHandler(host => host.GetRequiredService<GatewayDrainService>().DrainAsync);
```
*`GatewayServer/Program.cs:169-170`*

.NET 호스트는 `IHostedService`를 등록 역순으로 멈춘다. 마지막에 등록한 drain이 가장 먼저 멈추고, 그 시점에는 네트워크와 입장 워커 스레드가 **아직 살아 있다.** 반납과 인계가 그 스레드와 소켓을 필요로 하기 때문이다. Gateway의 마무리는 두 단계다.

```csharp
public sealed class GatewayDrainService(FieldAdmissionProcessor admissions, ClientConnectionRegistry connections)
{
    public async Task DrainAsync(CancellationToken token)
    {
        await admissions.DrainAsync(Notify, token);
        foreach (var (sessionId, _) in connections.Snapshot()) connections.Close(sessionId);
    }
```
*`GatewayServer/Handlers/GatewayDrainService.cs:20-26`*

먼저 `admissions.DrainAsync`가 입장을 처리하고(여기서 기다린다), 그다음에야 남은 연결을 닫는다. 통지 함수 `Notify`(`GatewayDrainService.cs:28-38`)는 인계 여부로 종료 코드를 가른다. `GatewayHandover`(1012)는 "로그인부터 다시 하지 말고 재개 토큰으로 곧바로 붙으라"는 뜻이고 `ServerShuttingDown`(1010)은 "서버가 내려간다"이다. 클라이언트가 이 코드를 보고 다르게 행동할 수 있게 둘을 나눴다(`GatewayErrorCode.cs`).

### 11.4.3 입장을 Redis에 남긴다

`DrainAsync`가 이 장의 가장 긴 메서드다. 세 부분으로 나눠 읽는다.

```csharp
        foreach (var sessionId in _active.Keys.ToArray())
        {
            if (!_active.TryRemove(sessionId, out var command)) continue;
            // 이어받을 수 있으면 캐릭터를 월드에 그대로 둔 채 넘긴다. 저장도 재입장도 없다.
            if (TrySaveHandover(command))
            {
                notify(sessionId, true);
                _connections.Close(sessionId);
                handedOver.Add(command);
                continue;
            }

            notify(sessionId, false);
            if (EnqueueLeave(command)) drained++;
            else _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
        }

        // 끊긴 채 돌아오기를 기다리던 입장도 같이 넘긴다. 알릴 상대가 없을 뿐 사정은 같다.
        foreach (var resumeToken in _detached.Keys.ToArray())
        {
            if (!_detached.TryRemove(resumeToken, out var detached)) continue;
            if (TrySaveHandover(detached.Command)) handedOver.Add(detached.Command);
            else ReleaseDetached(detached.Command);
        }

        drained += await WaitForHandoverAsync(handedOver, token);

        while (Volatile.Read(ref _pendingLeaves) > 0 && !token.IsCancellationRequested) await Task.Delay(50, token);
        _logger.LogInformation("Gateway admissions drained. Sessions={Count} HandedOver={HandedOver} Remaining={Remaining}",
            drained, handedOver.Count, Volatile.Read(ref _pendingLeaves));
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:303-333`*

- **303~318행** 활성 입장 하나하나를 `_active`에서 **뺀 뒤**(305행) 인계를 시도한다. 기록을 남기는 데 성공하면(307행) 통지(`true`)를 보내고 연결을 닫는다(309~310행). 못 남기면 통지(`false`)를 보내고 정식 퇴장(`EnqueueLeave`)을 건다. 퇴장 큐에도 못 넣으면 계정 lease라도 직접 반납한다(317행).
- **321~326행** 끊긴 채 돌아오기를 기다리던 입장(`_detached`)도 **같이 넘긴다.** 알릴 상대(연결)가 없을 뿐이다. 기록을 못 남기면 `ReleaseDetached`로 정식 퇴장이다.
- **328~332행** 인계가 끝나기를 기다리고(`WaitForHandoverAsync`), `_pendingLeaves`가 0이 될 때까지 퇴장 처리도 기다린 뒤 로그를 남긴다.

**순서에 주의한다.** 307행의 기록 저장이 309행의 통지보다 **앞**이다. 클라이언트가 통지를 받자마자 다른 Gateway에 붙을 수 있으므로, 그때 기록이 이미 Redis에 있어야 한다. 순서가 반대면 "빠른 클라이언트"가 기록 없이 도착해 거절된다.

기록을 만드는 `TrySaveHandover`는 다음과 같다.

```csharp
    private bool TrySaveHandover(FieldAdmissionCommand command)
        => _options.ResumeGraceSeconds > 0 && command.ResumeToken.Length > 0
        && _handover.Save(_options.WorldId, command.ResumeToken, new HandoverRecord
        {
            AccountId = command.User.AccountId,
            CharacterId = command.User.CharacterId,
            NickName = command.User.NickName,
            WorldId = command.User.WorldId,
            ChannelId = command.User.ChannelId,
            MapId = command.User.MapId,
            AdmissionId = command.AdmissionId,
            RouteEpoch = command.RouteEpoch,
            AccountOwnerToken = command.User.AccountOwnerToken,
            PreviousGatewayInstanceId = _gatewayInstanceId,
        });
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:336-350`*

유예가 꺼져 있거나 재개 토큰이 없으면 인계도 하지 않는다. 기록에 담는 것은 **이어받는 쪽이 Field와 계정 lease를 이어받는 데 필요한 것 전부**다. 하나씩 이유가 있다.

| 필드 | 이유 |
| --- | --- |
| `AccountId`, `CharacterId`, `NickName`, `WorldId`, `ChannelId`, `MapId` | 새 Gateway의 `UserManager`·라우팅이 쓴다 |
| `AdmissionId` | Field의 입장 항목을 가리키는 열쇠 |
| `RouteEpoch` | Field가 보내는 패킷의 세대. Gateway는 `route.RouteEpoch`가 다르면 패킷을 버린다(11.3.3의 전달 검사) |
| `AccountOwnerToken` | Redis 계정 lease의 소유 토큰. 이것이 없으면 새 Gateway가 계정 lease를 **갱신할 수 없다**(`Renew` 스크립트가 소유자를 비교한다) |
| `PreviousGatewayInstanceId` | Field가 "지금 주인이 맞는가"를 확인하는 값 |

저장소의 나머지는 세 동작이다. 모두 Redis 예외를 로그로 남기고, `Save`와 `Take`는 실패 값(`false`/`null`)을 돌려준다.

```csharp
    /// <summary>
    /// 이어받을 수 있는 시간. Field 의 입장 lease(기본 15초)보다 짧아야 뜻이 있다 —
    /// 그보다 오래 걸리면 Field 가 먼저 캐릭터를 걷어가므로 기록이 남아 있어도 이어받을 것이 없다.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(12);
```
*`GatewayServer/Redis/HandoverStore.cs:35-39`*

`Lifetime`은 12초이고 `Save`가 Redis `SET`의 만료로 쓴다(`HandoverStore.cs:35-46`). 주석이 이 숫자의 제약을 적었다. Field의 입장 lease(15초)보다 짧아야 뜻이 있다. 그보다 길게 두면 Field가 먼저 캐릭터를 걷어가 기록만 남기 때문이다. 키는 `gateway-handover:{월드}:{재개 토큰}`이다(`HandoverStore.cs:27`). **재개 토큰이 키 안에 들어 있어서**, 토큰을 모르면 기록을 찾을 수 없다.

```csharp
    /// <summary>기록을 집어 온다. 한 번 집으면 사라진다 — 두 Gateway 가 같은 입장을 이어받지 못하게.</summary>
    public HandoverRecord Take(int worldId, string resumeToken)
    {
        try
        {
            var value = redis.GetDatabase().StringGetDelete(Key(worldId, resumeToken));
            return value.HasValue ? JsonSerializer.Deserialize<HandoverRecord>(value.ToString(), SerializerOptions) : null;
        }
        catch (Exception exception) when (exception is RedisException or JsonException)
        {
            logger.LogWarning(exception, "Handover take failed. Token={ResumeToken}", LogMask.Fingerprint(resumeToken));
            return null;
        }
    }
```
*`GatewayServer/Redis/HandoverStore.cs:54-67`*

`Take`가 `StringGetDelete`(`GETDEL`)를 쓰는 것이 요점이다. 읽기와 삭제가 **서버 안에서 한 명령**이라, 두 Gateway가 같은 토큰으로 동시에 오더라도 한쪽만 값을 받는다. 나머지는 `null`이고 평범한 재개 거절이 된다. `Discard`는 아무도 집어 가지 않은 기록을 치우는 데 쓴다.

### 11.4.4 기다리면서 계속 밀어 준다

기록을 남겼다고 끝나지 않는다. 지금 이 Gateway가 갱신을 멈추면 Field가 15초 뒤 캐릭터를 걷어간다. 그래서 `WaitForHandoverAsync`가 **새 주인이 나타날 때까지** lease를 계속 갱신한다.

```csharp
    private async Task<int> WaitForHandoverAsync(List<FieldAdmissionCommand> handedOver, CancellationToken token)
    {
        var deadline = _time.GetTimestamp();
        var wait = TimeSpan.FromSeconds(Math.Clamp(_options.HandoverWaitSeconds, 0, 30));
        while (handedOver.Count > 0 && _time.GetElapsedTime(deadline) < wait && !token.IsCancellationRequested)
        {
            await Task.Delay(250, token);
            handedOver.RemoveAll(command =>
            {
                if (RenewOne(command) && _tokens.Renew(command.User.AccountId, command.User.AccountOwnerToken)) return false;
                _logger.LogInformation("Admission taken over by another Gateway. Character={CharacterId}", command.User.CharacterId);
                return true;
            });
        }

        var drained = 0;
        foreach (var command in handedOver)
        {
            _handover.Discard(_options.WorldId, command.ResumeToken);
            if (EnqueueLeave(command)) drained++;
            else _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
        }
        return drained;
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:362-385`*

- **365~366행** 최대 `HandoverWaitSeconds`(기본 8초, 0~30으로 제한)까지 반복한다. 변수 이름은 `deadline`이지만 실제로는 **시작 시각**이다(364행). 읽을 때 오해하기 쉬운 이름이다.
- **368~374행** 250ms마다 남은 입장 각각의 Field lease(`RenewOne`)와 계정 lease(`Renew`)를 갱신한다. 둘 다 성공하면 아직 아무도 안 집어 간 것이다(`false`로 남긴다).
- **갱신이 실패하면 "이어받혔다"로 본다**(372~373행). 새 Gateway가 Field의 주인 이름을 바꿨으므로 옛 주인의 갱신은 "없음"으로 돌아온다. 갱신 거절이 곧 인수 통지다. 별도의 통지 채널이 없다.
- **377~383행** 시한 안에 아무도 집어 가지 않은 입장은 기록을 삭제하고(380행) **정식 퇴장**으로 돌린다. 그렇지 않으면 캐릭터가 저장되지 않은 채 남는다.

`EnqueueLeave`(`FieldAdmissionProcessor.cs:388-394`)의 `_pendingLeaves` 카운터가 "저장이 끝났는가"를 알려 주는 유일한 값이라는 점은 10장과 같다. 한 가지 한계가 더 있다. 372행은 갱신 실패를 모두 "이어받혔다"로 읽으므로 **Field의 일시 장애와 인수를 구분하지 못한다.** 그 경우 이 Gateway는 갱신을 멈추고 Field가 15초 뒤 만료로 저장·반납하므로 데이터는 안전하다. 다만 12초짜리 기록이 남아 있는 동안 도착한 재개는 항목이 없어 거절된다.

> **규모에 대한 메모(측정하지 않았다).** `RemoveAll`의 람다는 입장 하나당 동기 HTTP 호출(`RenewOne`)을 부르고 250ms마다 전부 훑는다. 활성 입장이 수천이면 한 번 훑는 데 걸리는 시간이 250ms를 넘기고, 8초 안에 이어받히지 않는 입장은 정식 퇴장이 된다. 이 부분은 부하 시험으로 확인하지 않았다. 코드 구조에서 읽은 추정이다.

### 11.4.5 새 Gateway가 집는다

클라이언트는 `ForceClose(1012)`와 연결 끊김을 받고 11.3.7의 재접속 절차를 시작한다. 이어받는 Gateway에서는 `ResumeRequest`가 **재개와 똑같이** 들어오고, `TryBeginResume`의 234행에서 `_detached`에 토큰이 없으니 인계 경로로 넘어간다.

```csharp
    private bool TryBeginHandover(string sessionId, long accountId, string resumeToken, out ConnectedUser user)
    {
        user = null;
        var record = _handover.Take(_options.WorldId, resumeToken);
        if (record is null || record.AccountId != accountId || record.WorldId != _options.WorldId) return false;

        var taken = new ConnectedUser(record.AccountId, record.CharacterId, record.NickName, record.WorldId,
            record.ChannelId, record.MapId, record.AccountOwnerToken);
        var command = new FieldAdmissionCommand(sessionId, record.AdmissionId, taken, FieldAdmissionKind.Resume,
            record.RouteEpoch, resumeToken, record.PreviousGatewayInstanceId);
        if (!_pending.TryAdd(sessionId, command) || !_commands.TryAdd(command))
        {
            _pending.TryRemove(sessionId, out _);
            return false;
        }

        _logger.LogInformation("Gateway handover accepted. Account={AccountId} Character={CharacterId} From={PreviousGateway}",
            record.AccountId, record.CharacterId, record.PreviousGatewayInstanceId);
        user = taken;
        return true;
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:259-279`*

- **262~263행** 기록을 `GETDEL`로 집는다. 없거나, **계정 ID가 다르거나, 월드가 다르면** 거절이다. 남의 토큰으로 오는 요청은 여기서 걸린다. 11.3.4의 `_detached`와 달리 이번에는 **돌려놓을 수 없다.** 기록은 이미 지워진 뒤이기 때문이다.
- **265~268행** 기록에서 사용자와 명령을 복원한다. 종류는 `Resume`, `HandoverFrom`에 **이전 주인 이름**을 넣는다. 이 값이 있으면 워커는 `/resume`이 아니라 `/handover`를 부른다(11.3.6의 668~669행).
- **269~273행** 재개와 같은 `_pending`·큐 등록이다. 실패하면 롤백하지만 기록은 이미 소비됐다.

워커가 부르는 쪽은 `Handover`다. 재개의 `Resume`과 **한 가지만** 다르다. 요청에 **이전 주인 이름**이 들어간다.

```csharp
            Content = JsonContent.Create(new FieldHandoverRequest
            {
                PreviousGatewayInstanceId = command.HandoverFrom,
                GatewayInstanceId = _gatewayInstanceId,
                AdmissionId = command.AdmissionId,
                SessionId = command.SessionId,
            }),
        };
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:737-744`*

Field의 엔드포인트(`FieldServer/Program.cs:176-183`)는 내부 키와 ID 형식을 확인한 뒤 `HandoverAsync`로 넘기고, 항목이 없거나 주인이 다르면 409를 돌려준다. 등록소가 이름을 어떻게 쓰는지 보자.

```csharp
    public bool Handover(string previousGatewayInstanceId, string gatewayInstanceId, string admissionId, string sessionId, out PlayerState player)
    {
        lock (_gate)
        {
            player = null!;
            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(gatewayInstanceId)
                || !_entries.TryGetValue(admissionId, out var entry)
                || entry.Request.GatewayInstanceId != previousGatewayInstanceId) return false;
            // Entry.Request는 PlayerState.Admission과 같은 객체다. 여기만 고치면 양쪽이 함께 바뀐다.
            entry.Request.GatewayInstanceId = gatewayInstanceId;
            entry.Request.SessionId = sessionId;
            _entries[admissionId] = entry with { LastRenewedTimestamp = _timeProvider.GetTimestamp() };
            player = entry.Player;
            return true;
        }
    }
```
*`FieldServer/AdmissionRegistry.cs:126-141`*

**133행의 `PreviousGatewayInstanceId` 비교가 이 절차의 보안 장치다.** 주석이 이유를 적었다. 확인하지 않으면 누구든 남의 입장을 자기 것이라 주장할 수 있고, 그 순간 원래 주인의 갱신이 전부 "내 것이 아님"으로 떨어진다. 이 값은 Gateway 프로세스마다 `Guid`로 만들어지므로(`FieldAdmissionProcessor.cs:69`) 외부에서 맞힐 수 없다. 비교가 통과하면 135~136행이 **주인 이름과 세션 ID를 함께** 바꾼다. 같은 객체를 고치므로 등록소와 월드가 함께 바뀐다. 이 뒤로는 옛 Gateway의 갱신이 11.3.3의 `Renew` 156행에서 "없음"이 되고, 11.4.4의 372행이 그것을 인수 신호로 읽는다.

그 위의 `FieldRuntime.HandoverAsync`는 재개와 같은 일(시야 초기화, 진행도·스킬·장비 재전송)을 한 뒤 **새 주인 이름이 박힌** 응답을 돌려준다(`FieldRuntime.cs:1139-1162`). 나머지는 재개와 같다. 워커가 결과를 샤드에 돌려주고, `FieldEnterResponse`가 가고, `Activate`가 `_active`에 넣는다. 11.3.6의 그림이 그대로 적용된다.

Field가 입장 항목을 어떻게 보는지 상태도로 정리하면 이렇다. 끊김이나 인계는 Field에게 **"같은 입장의 속성이 바뀌는 일"**일 뿐이다.

```mermaid
stateDiagram-v2
  [*] --> 등록됨: join
  등록됨 --> 등록됨: renew (주인 일치, 시한 안)
  등록됨 --> 등록됨: resume (세션 ID 교체)
  등록됨 --> 등록됨: handover (주인과 세션 ID 교체)
  등록됨 --> 만료됨: 15초 동안 갱신 없음
  등록됨 --> 제거됨: leave (주인 일치)
  만료됨 --> 제거됨: 저장 후 writer lease 반납
  제거됨 --> [*]
```

### 11.4.6 한 장으로 보기

![Gateway A가 인계 기록을 남기고 Gateway B가 집어 가는 열 단계. 캐릭터는 Field에 그대로 있다](../images/ch11-handover-sequence.svg)

1. A가 인계 기록을 Redis에 남긴다(12초 TTL).
2. A가 클라이언트에 `ForceClose(1012)`를 보내고 연결을 닫는다. TCP 연결은 여기서 끝난다.
3. A는 4~8단계 내내 250ms마다 Field에 lease 갱신을 보낸다(이 그림에서는 선 하나로 줄였다).
4. 클라이언트가 B에 새로 붙어 `ResumeRequest`를 보낸다.
5~6. B가 Redis에서 기록을 `GETDEL`로 집는다.
7~8. B가 Field에 `handover`를 요청하고, Field가 주인 이름과 세션 ID를 바꾼 뒤 응답한다.
9. B가 `ResumeResponse(0)`과 `FieldEnterResponse`를 보낸다.
10. A의 다음 갱신이 거절되고, A는 "이어받혔다"로 보고 끝난다.

### 11.4.7 실제로 일어난 일

이 절은 **직접 실행한 결과**다(2026-10-22, 이 저장소의 `tools/local/Invoke-GatewayHandoverCheck.ps1`). 검사 프로세스가 Gateway A(25215)에 입장하고, 스크립트가 A를 정상 종료시키고, 검사 프로세스가 `GatewayHandover` 통지를 받은 뒤 Gateway B(25216)로 **재개 토큰만 들고** 붙는다. 로그인도 새 티켓도 없어야 성공이다. 스크립트 출력은 다음과 같았다.

```text
Handover check is in the field on gateway-world-1.
gateway-world-1 shutdown requested.
gateway-world-1 restarted (pid 105520).
Gateway handover check passed: the character stayed in the world across a Gateway restart.
```

각 서버 로그에서 이 사건의 줄만 시간순으로 모으면 다음과 같다(발췌, 앞의 로그 접두사는 줄였다).

```text
12:10:41.375 [gateway-world-1]   Drain started. ReadinessGraceMs=0
12:10:41.517 [gateway-world-1-b] Gateway handover accepted. Account=1536 Character=1509 From=84b89718...
12:10:41.600 [field-world-1-map-1] HTTP POST /internal/field/handover responded 200 in 23.3926 ms
12:10:41.606 [gateway-world-1-b] Field admission requested. ... Kind=Resume Result=0
12:10:41.645 [field-world-1-map-1] Session resumed. Character=1509 Admission=7de31664...
12:10:41.670 [gateway-world-1]   Admission taken over by another Gateway. Character=1509
12:10:41.670 [gateway-world-1]   Gateway admissions drained. Sessions=0 HandedOver=0 Remaining=0
12:10:41.670 [gateway-world-1]   Drain finished.
```

여기서 읽을 것이 셋이다.

- **drain 시작부터 끝까지 0.3초가 걸렸다.** 클라이언트가 B에 붙고(41.517) Field가 주인을 바꾸고(41.600), A의 다음 갱신이 거절되어 A가 알아차리는 데까지(41.670)다. 11.4.4의 250ms 폴링이 그대로 보인다.
- **`Kind=Resume`이 인계에도 찍힌다.** 로그만 봐서는 재개와 인계를 구분할 수 없다. Field의 `/handover` 응답 줄과 `Gateway handover accepted`가 있어야 구분된다. 41.645의 `Session resumed`는 `Activate`가 건 `VisionReset`이 `/resume`을 부른 것이다(11.3.6).
- **`HandedOver=0`은 거짓말이다.** 이 실행에서는 한 명이 **성공적으로** 이어받혔는데 로그의 `HandedOver`는 0이다. 코드가 이 값을 `WaitForHandoverAsync`가 끝난 **뒤**의 `handedOver.Count`로 찍기 때문이다(331~332행). 그 시점의 목록에는 이어받히지 못해 정식 퇴장으로 넘어간 입장만 남아 있다. 라벨은 "넘긴 수"처럼 읽히지만 실제 의미는 "넘기지 못한 수"다. 11.8에 적었다.

이 검사 코드는 종단 검사 쪽에 있다. 핵심은 세 가지 확인이다. 통지 코드가 1012인가, 다른 Gateway에서 재개 토큰만으로 붙는가, 같은 맵에 서 있는가.

```csharp
    // 여기서부터 바깥 스크립트가 Gateway 를 내린다.
    await File.WriteAllTextAsync(handoverReadyFile, JsonSerializer.Serialize(new { accountId = handoverAccount, characterId }));
    var closeResult = await session.WaitForForceCloseAsync();
    if (closeResult != GatewayHandoverResult)
        throw new InvalidOperationException($"The Gateway closed with result {closeResult} instead of announcing a handover.");
    await session.DisposeAsync();

    // 다른 Gateway 로 붙는다. 로그인도 새 티켓도 없이 재개 토큰 하나로 이어져야 한다.
    await using var moved = await ResumeGatewayEntryAsync(gatewayHost, secondaryGatewayPort, handoverAccount, resumeToken, characterId);
    var vision = await moved.WaitForSnapshotAsync([characterId], requireNpc: false);
    if (vision.MapId != 1) throw new InvalidOperationException($"The handed-over session landed on map {vision.MapId}.");
    await moved.LeaveAsync();
```
*`tests/EndToEndChecks/Program.cs:196-207`*

### 11.4.8 인계가 하지 않는 것

- **TCP 연결을 옮기지 않는다.** 클라이언트가 새로 연결해야 한다. [상용과의 차이](../../docs/production-gap.md)가 이 한계를 적었고, 연결까지 옮기려면 L4/L7 앞단이 필요하다.
- **새 Gateway의 주소를 알려 주지 않는다.** `ForceClose(1012)`에는 결과 코드만 있다. TestClient는 로그인 때 저장한 `GatewayHost`·`GatewayPort`로 다시 붙으므로(`OnlineCharacterSelectScene.cs:111-112`), 같은 주소 뒤에 이어받을 Gateway가 이미 떠 있어야 한다. 종단 검사는 B의 포트를 코드에 직접 넣는다. **같은 주소에서 단일 Gateway를 재기동하는 배포**에서는 새 프로세스가 8초 안에 접속을 받기 시작해야 인계가 성공한다. 이것은 코드에서 도출한 조건이며 이 장에서 시험하지 않았다.
- **Field가 죽는 것은 막지 못한다.** Gateway와 Field는 다른 프로세스다. 배포 순서(`gateway → field → 나머지`)가 이 둘을 갈라 둔다([33장](../part7-operations/ch33-deploy-shutdown-backup.md)).

---

## 11.5 코드 따라가기 3: 접속 대기열

### 11.5.1 어디서 막는가

정원은 **입장 전**에 막는다. LoginServer의 `EnterAsync`가 티켓을 발급하기 직전에 정원을 본다.

```csharp
        // 정원을 넘겼으면 여기서 줄을 선다. 티켓을 발급하기 <b>전</b>이라야 한다 —
        // 발급하고 나서 막으면 Redis 에 쓰이지 않을 티켓이 남고, 그 계정은 다음 시도에서 중복 로그인으로 걸린다.
        var admission = await _redis.TryAdmitAsync(worldId, accountId, _access.WorldCapacity);
        if (!admission.Admitted)
        {
            return new EnterFieldResult { Result = ErrorCode.LoginQueued, QueuePosition = admission.Position };
        }
```
*`LoginServer/Application/Services/EnterFieldService.cs:86-92`*

주석이 순서의 이유를 적었다. 티켓을 발급한 **뒤에** 막으면 Redis에 쓰이지 않을 티켓이 남고, 그 계정은 다음 시도에서 중복 로그인으로 걸린다. 그래서 `TryAdmitAsync`의 결과가 "입장 불가"이면 `LoginQueued`(36)와 순번만 돌려준다. 티켓 발급 스크립트는 아직 부르지 않았다.

정원은 `ClientAccess:WorldCapacity`다(`ClientAccessOptions.cs:15-21`). 주석대로 이 값은 Field의 `MaxCharacters`(맵 하나가 버티는 한계)와 다르다. 운영이 "지금 얼마나 받을 것인가"를 값만 바꿔 조절하는 설정이다. 코드의 기본값과 `LoginServer/appsettings.json`의 값은 **0, 즉 대기열이 꺼져 있다.**

### 11.5.2 Lua 한 번으로 판정한다

판정은 Redis에서 **Lua 스크립트 한 번**으로 끝난다. LoginServer가 여러 대일 수 있기 때문이다. 나눠서 하면 두 서버가 같은 빈자리를 각자 발견해 정원을 넘겨 들여보낸다. 9장에서 본 원자 연산과 같은 이유다.

```csharp
    private const string AdmitScript = @"
local now = tonumber(ARGV[1])
local capacity = tonumber(ARGV[2])
local account = ARGV[3]
local stale = now - tonumber(ARGV[4])
redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', stale)
local dead = redis.call('ZRANGEBYSCORE', KEYS[3], '-inf', stale)
for i = 1, #dead do
  redis.call('ZREM', KEYS[2], dead[i])
  redis.call('ZREM', KEYS[3], dead[i])
end
local function admit()
  redis.call('ZREM', KEYS[2], account)
  redis.call('ZREM', KEYS[3], account)
  redis.call('ZADD', KEYS[1], now, account)
  return {1, 0}
end
if redis.call('ZSCORE', KEYS[1], account) then return admit() end
local online = redis.call('ZCARD', KEYS[1])
local waiting = redis.call('ZCARD', KEYS[2])
if online < capacity and waiting == 0 then return admit() end
if not redis.call('ZSCORE', KEYS[2], account) then redis.call('ZADD', KEYS[2], now, account) end
redis.call('ZADD', KEYS[3], now, account)
local rank = redis.call('ZRANK', KEYS[2], account)
if rank < capacity - online then return admit() end
return {0, rank + 1}";
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:186-211`*

스크립트가 쓰는 키는 셋이다.

| 키 | 종류 | 뜻 | 점수 |
| --- | --- | --- | --- |
| `world-online:{월드}` (KEYS[1]) | 정렬 집합 | 지금 들어와 있는 계정 | 마지막으로 본 시각(ms) |
| `login-queue:{월드}` (KEYS[2]) | 정렬 집합 | 줄 | 줄 선 시각(순번의 근거) |
| `login-queue-alive:{월드}` (KEYS[3]) | 정렬 집합 | 줄에 선 사람의 생존 신호 | 마지막으로 물은 시각 |

접속 인원을 TTL 키가 아니라 **정렬 집합**으로 세는 이유는 **세어야** 하기 때문이다. TTL 키의 개수를 세려면 키 공간을 훑어야 하는데 게임 Redis에서 할 일이 아니다. 정렬 집합은 점수로 오래된 것을 잘라내 정리하고 `ZCARD` 한 번으로 센다(`docs/scale-out.md` 5.1절이 같은 이유를 적었다).

스크립트를 줄별로 읽는다. 인자는 `ARGV[1]`=지금 시각(ms), `ARGV[2]`=정원, `ARGV[3]`=계정, `ARGV[4]`=오래됨 기준(30,000ms)이다.

- **169행** 접속 집합에서 30초 넘게 갱신되지 않은 계정을 지운다. 접속한 Gateway가 죽어 갱신이 멎은 자리를 이렇게 회수한다.
- **170~174행** 생존 신호가 30초 넘게 끊긴 사람을 줄과 생존 신호 양쪽에서 지운다. **줄을 포기한 사람**이다.
- **175~180행** `admit()`: 이 계정을 줄에서 빼고 **접속 집합에 지금 시각으로 넣고** 허가(`{1, 0}`)를 돌려준다.
- **181행** 이미 접속 집합에 있으면 곧바로 허가다. 허가된 사람이 다시 물어도, 스트림이 끊겼다 이어져도 문제없다. `admit()`이 점수를 새로 찍으므로 생존 갱신도 겸한다.
- **182~184행** 접속 인원이 정원 미만이고 **줄이 비어 있을 때만** 곧바로 허가한다. 줄이 있는데 새로 온 사람이 먼저 들어가면 새치기다.
- **185~186행** 아니면 줄에 선다. 이미 줄에 있으면 시각을 바꾸지 않고(순번 유지) 생존 신호만 갱신한다.
- **187~189행** 내 순번(`ZRANK`)이 **남은 자리**(`capacity - online`)보다 작으면 허가한다. 아니면 `{0, 순번+1}`이다. 줄 맨 앞 N명이 N개의 빈자리를 얻는 규칙이다.

C# 쪽 호출부는 짧다.

```csharp
        if (capacity <= 0) return new QueueAdmission(true, 0);
        try
        {
            var result = (RedisResult[])await _connection.GetDatabase().ScriptEvaluateAsync(AdmitScript,
                [OnlineKeys.WorldOnline(worldId), $"login-queue:{worldId}", $"login-queue-alive:{worldId}"],
                [DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), capacity, accountId, QueueHeartbeatSeconds * 1000]);
            return result is { Length: 2 } && (long)result[0] == 1
                ? new QueueAdmission(true, 0)
                : new QueueAdmission(false, (int)(long)result![1]);
        }
        catch (Exception e)
        {
            // Redis 장애로 정원을 셀 수 없다. 여기서 전원을 막으면 장애가 서비스 정지로 번지므로 통과시킨다.
            _logger.LogError(e, "Login queue admission failed. World={WorldId}", worldId);
            return new QueueAdmission(true, 0);
        }
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:219-234`*

197행의 `capacity <= 0` 단락이 "정원 0 = 대기열 없음"을 만든다. 판정이 아예 없으므로 Redis 왕복도 없다. 그리고 **207~212행의 `catch`가 허가를 돌려준다.** Redis 장애로 정원을 셀 수 없을 때 전원을 막으면 장애가 서비스 정지로 번지므로 **통과**시킨다(fail-open). 반대로 정원이 의미를 잃는다는 대가가 있고, 에러 로그가 그 사실을 남긴다.

**자리가 나면 접속 집합에 미리 넣는다**(`admit()`)는 점이 중요하다. 티켓을 받고 Gateway에 붙기까지 몇 초가 걸리는데, 그 사이를 빈자리로 세면 정원의 몇 배가 한꺼번에 통과한다. 붙지 않으면 오래된 점수로 잘려 나가므로 자리는 저절로 돌아온다.

### 11.5.3 타임라인으로 보기

위 스크립트를 **실제 Redis에서** 정원 2로 돌려 얻은 값이다(2026-10-22, Redis 7.4.1, 시각은 스크립트에 넘긴 가상 값이다). 11.9의 실습 1에 명령이 있다.

![정원 2의 월드에서 계정 101부터 105가 요청할 때 접속 집합과 줄이 바뀌는 12개의 사건](../images/ch11-queue-timeline.svg)

그림에서 읽을 것이 세 가지다.

1. **103이 두 번 물어도 줄은 그대로다**(5번째 열). 순번은 줄 선 시각이 정하고 재질의는 시각을 바꾸지 않는다.
2. **101이 나가도 104는 바로 입장하지 못한다**(7번째 열). 빈자리는 1개이고 앞에 103이 있다. **103이 다음 질의에서 자리를 가져간다**(8번째 열). 줄의 앞사람이 오래 묻지 않으면 그 자리가 낭비되는 것이 아니라, 30초 뒤 줄에서 지워지고 다음 사람에게 넘어간다. 서버가 1초마다 대신 물어 주는 SSE가 이 지연을 없앤다(11.5.4).
3. **마지막 두 열**은 30초 넘게 아무도 갱신하지 않은 경우다. 접속 집합의 102·103이 잘려 나가고, 줄의 104·105가 지워진다. 104와 105는 자리가 비었으므로 처음 온 사람처럼 바로 허가된다. 순번을 잃은 것은 아니고 줄이 비었기 때문이다.

### 11.5.4 서버가 순번을 밀어 준다

예전에는 클라이언트가 3초마다 `/EnterField`를 다시 물었다. 그 방식은 순번이 바뀐 것을 최대 3초 늦게 알고, 차례가 왔는데도 그 3초를 기다리며, **기다리는 사람들이 만드는 트래픽**이 정원과 무관하게 대기 인원에 비례해 늘어난다. 지금은 `POST /EnterFieldQueue`가 HTTP 연결을 열어 둔 채 서버가 한 줄씩 밀어 보낸다(SSE).

스트림 하나가 하는 일은 **1초마다 판정 스크립트를 부르는 것**이다. 줄의 진실은 여전히 Redis에 있고, 달라진 것은 클라이언트가 되묻지 않는다는 것이다.

```csharp
                if (!await _redis.RenewQueueStreamAsync(userInfo.AccountId, owner)) return;
                var admission = await _redis.TryAdmitAsync(request.WorldId, userInfo.AccountId, _access.WorldCapacity);
                if (admission.Admitted) break;

                var now = DateTimeOffset.UtcNow;
                if (admission.Position != lastPosition || now - lastSentAt >= KeepAliveInterval)
                {
                    lastPosition = admission.Position;
                    lastSentAt = now;
                    await WriteAsync(new PkEnterFieldRes
                    {
                        Result = ErrorCode.LoginQueued,
                        QueuePosition = admission.Position,
                        EnterFieldToken = string.Empty,
                        WorldAddressIp = string.Empty,
                        WorldAddressPort = string.Empty,
                    }, token);
                }

                // 시한을 넘겼으면 여기서 접는다. 줄에서 빠지는 것이 아니라 연결만 닫는 것이라,
                // 클라이언트가 다시 열면 Redis 에 남아 있는 순번을 그대로 이어받는다.
                if (now >= deadline) return;
                try { await Task.Delay(PollInterval, token); }
                catch (OperationCanceledException) { return; }
            }

            if (token.IsCancellationRequested) return;

            // 자리가 났다. 여기서부터는 평소의 입장 경로 그대로다 — 정원 판정은 이미 통과했으므로
            // 아래 호출 안의 대기열 검사는 곧바로 통과한다.
            var result = await _service.EnterAsync(userInfo.AccountId, request.WorldId, request.ChannelId, request.NickName, userInfo);
```
*`LoginServer/Api/Controllers/EnterFieldQueueController.cs:84-114`*

- **84행** 매 반복마다 이 스트림의 **자물쇠**(`login-queue-stream:{계정}`, 20초)를 갱신한다. 계정당 스트림은 하나이므로 같은 계정의 두 번째 스트림은 `QueueStreamBusy`(37)로 거절된다(63~67행). 갱신에 실패하면 이 스트림은 조용히 끝낸다.
- **85~86행** 판정을 부른다. 허가되면 반복을 빠져나간다.
- **89~101행** 순번이 **바뀌었거나** 마지막으로 보낸 지 15초가 지났을 때만 한 줄을 쓴다. 15초 신호는 중간 장비가 조용한 연결을 끊는 것을 막는다.
- **105행, 106~107행** 10분이 지나면 **연결만** 닫는다. 줄에서 빠지는 것이 아니다. 클라이언트가 다시 열면 Redis에 남은 순번을 그대로 이어받는다. 끊긴 동안은 판정을 부르는 사람이 없으므로 30초 이내에 다시 열어야 줄을 잃지 않는다.
- **114행** 허가되면 `EnterAsync`를 부른다. 그 안의 `TryAdmitAsync`는 이미 접속 집합에 들어 있으므로(166행) 바로 통과한다. 이후는 평소의 입장이다.

흐름은 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant L as LoginServer
  participant R as Redis
  C->>L: POST /EnterFieldQueue (SSE)
  L->>R: 스트림 자물쇠 SET NX (20초)
  loop 1초마다
    L->>R: 판정 스크립트 (정리·정원·줄)
    R-->>L: 허가 또는 순번
    L-->>C: data: result=36, queuePosition (바뀔 때와 15초마다)
  end
  R-->>L: 허가 (접속 집합에 미리 등록)
  L->>R: 티켓 발급
  L-->>C: data: result=0, 티켓과 Gateway 주소
```

클라이언트 쪽은 줄을 읽기만 한다(`TestClient/Networking/LoginApiClient.cs:99-113`). `data: ` 접두사가 붙은 줄만 JSON으로 읽고(103행) 36이면 순번을 화면에 알리고 계속 읽는다. 스트림이 끝나면(112행 주석) **실패가 아니라 "아직 줄에 서 있다"**로 보고 `LoginQueued`를 돌려주며, `OnlineCharacterSelectScene.StartEntry`가 그때만 스트림을 다시 연다(`OnlineCharacterSelectScene.cs:98-106`).

한 IP가 열 수 있는 스트림 수도 제한된다. `RateLimit:QueueStreamsPerIp`(기본 3)이고 초과하면 429다(`LoginServer/Program.cs:146-154`). 종단 검사 `VerifyQueuePositionPushAsync`가 이 429까지 확인한다. 열어 둔 연결 수에 상한이 없으면 대기열 자체가 서버 자원을 소진하는 통로가 되기 때문이다.

### 11.5.5 대기열과 Gateway의 접점

접속 집합(`world-online`)의 주인은 LoginServer(자리 허가)와 Gateway(계속 있음 신호) 둘이다. Gateway는 입장이 확정될 때와 매 갱신 주기에 이 집합을 갱신하고, 나갈 때 지운다(`RedisTokenStore.cs:59-86`).

- **`MarkOnline`의 69~70행** 점수를 **지금 시각**으로 갱신한다. 판정 스크립트(154행)가 30초 이상 지난 점수를 지우므로, 갱신이 5초마다 들어와야 자리가 유지된다.
- **`MarkOffline`의 83행** 나갈 때는 **바로** 지운다. 기다리면 대기열이 그만큼 늦게 다음 사람을 들여보낸다.
- 두 함수 모두 `FireAndForget`이다. 접속 표시가 한 번 실패해도 다음 갱신이 다시 쓴다.

이 장의 재개와 겹치는 곳이 하나 있다. 이 표시를 거는 곳은 `Activate`(재개 때도 불린다)와 활성 입장의 갱신뿐이고, **끊긴 입장을 돌보는 `MaintainDetached`는 이 표시를 갱신하지 않는다.** 그 결과가 11.8의 약점 ⑤다.

---

## 11.6 정상 종료와 강제 종료, 무엇이 다른가

같은 "Gateway가 사라짐"이라도 정상이냐 강제냐에 따라 결과가 갈린다. 둘을 나란히 놓는다.

```mermaid
flowchart TD
  S["Gateway 프로세스가 사라진다"] --> N{"정상 종료(drain)인가"}
  N -->|"예"| H1["인계 기록 저장<br/>ForceClose 1012 후 연결 닫기"]
  H1 --> H2["최대 8초 동안<br/>lease를 계속 갱신"]
  H2 --> H3{"다른 Gateway가<br/>집어 갔나"}
  H3 -->|"예"| H4["입장이 이어진다<br/>캐릭터는 그대로"]
  H3 -->|"아니오"| H5["기록 삭제 후 정식 퇴장<br/>저장과 반납"]
  N -->|"아니오: 강제 종료"| K1["갱신이 멈춘다"]
  K1 --> K2["Field가 15초 뒤 만료<br/>메모리 상태를 저장하고 반납"]
  K1 --> K3["계정 lease가<br/>20초 뒤 TTL로 소멸"]
  K2 --> K4["재로그인 가능"]
  K3 --> K4
```

강제 종료에서 **캐릭터 진행이 유실되지 않는** 이유를 짚어 둔다. Field는 살아 있고, 만료된 입장의 `PlayerState`는 Field 메모리에 그대로 있다. `CleanExpiredAsync`가 그것을 저장하고 writer lease를 반납한다(`FieldRuntime.cs:1279-1295`). 유실은 **Field**가 죽을 때 생긴다. 마지막 주기 저장(5초) 이후의 위치·HP·경험치가 그렇다(`FieldRuntime.cs`의 `DrainAsync` 주석이 "예전에는" 이 유실이 있었다고 적었다).

사건별로 정리하면 다음과 같다.

| 사건 | 누가 먼저 아나 | 캐릭터 | 계정 lease | 사용자가 겪는 것 | 근거 |
| --- | --- | --- | --- | --- | --- |
| 클라이언트 연결이 끊김 | Gateway(소켓 이벤트) | 월드에 남음(최대 60초) | Gateway가 갱신 | 재개 토큰으로 복귀 | 11.3 |
| 로그아웃 요청 | Gateway | 저장 후 제거 | 반납 | 로그인 화면 | 10.4.5 |
| Gateway 정상 종료, 인계 성공 | Gateway(drain) | 월드에 남음 | 소유 토큰이 기록에 담겨 새 Gateway가 이어서 갱신 | `1012`를 받고 다시 붙음 | 11.4 |
| Gateway 정상 종료, 인계 실패 | Gateway | 저장 후 제거 | 반납 | `1010`을 받고 로그인부터 | 11.4.3 |
| Gateway 강제 종료 | Field(갱신이 안 옴) | 15초 뒤 저장 후 제거 | 20초 뒤 TTL 소멸 | 재개 불가, 최대 20초 뒤 재로그인 | 11.2.3 |
| Field 정상 종료 | Gateway(다음 갱신에서 "없음") | Field가 저장하고 반납 | Gateway가 반납 | 연결이 닫힘 | `FieldAdmissionProcessor.cs:809-815` |
| Field 강제 종료 | Gateway는 일시 장애로 본다 | 마지막 저장 이후 유실 가능 | 입장 라우트가 사라지면 `CloseChannel`이 반납 | 연결이 닫힘 | `FieldAdmissionProcessor.cs:166-178,781-785` |

---

## 11.7 실패했을 때 일어나는 일

### 11.7.1 재개가 거절되는 경우

| 무슨 일이 | 어떻게 되는가 | 근거 |
| --- | --- | --- |
| 토큰이 `_detached`에도 인계 기록에도 없다(만료·이미 사용·Gateway 강제 종료·다른 월드) | `ResumeRejected`(1009) 후 연결 끊김. 사용자는 로그인부터 | `HandleResumeRequest` 186~192행 |
| 계정 ID가 토큰 주인과 다르다 | 거절. **토큰은 그대로 남아** 원래 주인이 쓸 수 있다 | `TryBeginResume` 235~240행 |
| 입장 큐가 가득 차 `_pending` 등록이 실패한다 | 토큰을 되돌려 놓고 거절. 다시 시도할 수 있다 | 243~248행 |
| `UserManager.Add`가 실패한다(중복 세션·같은 계정 등록 중·정원 초과) | 거절하고 **끊는다.** 이미 토큰이 소비되어 `_pending`에 들어가 있으므로, 연결이 닫히는 순간 정식 퇴장이 된다 | `HandleResumeRequest` 195~202행, `Disconnected` 215행 |
| Field가 409(항목 없음·주인 불일치)를 돌려준다 | `FieldEnterResponse` 오류 후 연결 닫힘 → 같은 경로로 정식 퇴장 | `FieldRuntime.ResumeAsync`, `FieldAdmissionHandler.cs:38` |

표의 네 번째 줄이 중요하다. **재개는 토큰을 소비한 뒤에 실패할 수 있고, 그때 입장은 되돌려지지 않는다.** 토큰을 이미 `_detached`에서 꺼냈고 `_pending`에 넣었으므로, 연결을 끊으면 그 입장이 `Disconnected`의 첫 줄(`_pending` 갈래)을 타고 정식 퇴장이 된다. 사용자 입장에서는 "재개했더니 로그인부터 다시"다. 데이터는 저장되므로 안전하지만, 일시적인 `ServerFull` 같은 이유로 입장을 잃는 것은 아쉬운 선택이다. 11.8에 적었다.

### 11.7.2 끊긴 동안 일어나는 일

- **Field가 응답하지 못한다.** `RenewOne`이 예외를 삼키고 `false`를 돌려주므로(851~872행) `MaintainDetached`가 그 입장을 정식 퇴장으로 보낸다. 퇴장 호출도 실패하면 로그만 남기고 계정 lease는 반납한다(`ReleaseDetached`). 남은 Field 쪽 항목은 갱신이 없으니 15초 뒤 Field가 걷어간다.
- **Field가 먼저 걷어갔다**(예: 갱신이 몇 번 연속 실패). 다음 갱신이 "없음"을 받으므로 같은 경로다. 이때 재개 요청이 오면 `Rebind`가 항목을 못 찾아 409이고, 위 표의 마지막 줄과 같다.
- **채널이 통째로 사라졌다.** Field 링크가 끊겨 `CloseChannel`이 불리면 끊긴 입장도 놓아 준다. 돌아올 자리가 없기 때문이다(`FieldAdmissionProcessor.cs:175-177`).
- **그 사이 다른 기기가 로그인을 시도한다.** 계정 lease가 갱신되고 있으므로 LoginServer의 티켓 발급 스크립트가 `DuplicatedLogin`(5)으로 거절한다. 선접속을 보호하는 정책이다(`docs/session-lifecycle.md`).

### 11.7.3 인계 중에 일어나는 일

- **기록 저장이 실패한다**(Redis 예외). `Save`가 `false`를 돌려주므로(`HandoverStore.cs:35-46`) 그 입장은 평범한 정식 퇴장이다. 통지도 `1010`이다.
- **아무도 집어 가지 않는다.** 8초가 지나면 기록을 지우고 정식 퇴장으로 돌린다(11.4.4의 377~383행). 늦게 도착한 클라이언트는 거절되고 로그인부터 한다. 각 시도가 곧바로 실패한다고 가정하면 클라이언트의 재접속 시도는 0·1·3·7초에 일어나므로(백오프 1·2·4·8초) 8초 안에는 네 번이다.
- **두 Gateway가 동시에 집으려 한다.** `GETDEL`이 한쪽에만 값을 준다. 나머지는 거절이다.
- **새 Gateway가 집었는데 Field 호출이 실패한다.** `Handover()`가 `InvalidRequest`를 돌려주고 `FieldEnterResponse`가 오류로 가며 연결이 닫힌다. 기록은 이미 소비됐다. 그 뒤 옛 Gateway의 갱신이 아직 통하면(주인이 안 바뀌었으니) 옛 Gateway가 시한 끝에 정식 퇴장으로 돌린다. 어느 쪽이든 캐릭터는 저장되고 쓰기 권한이 반납된다.
- **옛 Gateway가 기록을 남기고 곧바로 죽는다.** 갱신이 멈추므로 Field가 15초 뒤 걷어가고, 12초짜리 기록은 TTL로 사라진다. 그 사이 도착한 클라이언트는 기록을 집어 Field에 `handover`를 요청하지만 항목이 이미 없으면 거절된다.

### 11.7.4 대기열에서 일어나는 일

- **Redis 장애.** 정원을 셀 수 없으면 **통과**시킨다(11.5.2). 에러 로그가 남는다.
- **줄에 선 사람이 사라진다.** 30초 동안 묻지 않으면 줄에서 지워진다. 서버가 SSE로 대신 묻는 동안은 클라이언트가 사라져도 스트림이 끊길 때까지(소켓이 닫혀 `token.IsCancellationRequested`) 대신 물어 준다.
- **허가받았는데 접속하지 않는다.** 접속 집합에 미리 들어간 점수가 30초 뒤 낡아 잘려 나가고 자리가 돌아온다. Gateway가 갱신을 시작하면(`Activate`) 유지된다.
- **같은 계정이 스트림을 두 개 연다.** 두 번째는 `QueueStreamBusy`(37). 한 IP가 4개 이상 열면 429.
- **스트림이 10분을 넘긴다.** 연결만 닫히고 클라이언트가 다시 열면 순번이 이어진다.

---

## 11.8 이 저장소가 단순화한 것, 못 한 것, 코드에서 찾은 약점

이 장의 코드도 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 전체 목록은 [production-gap](../../docs/production-gap.md)에 있고, 아래는 이 장의 코드를 읽다가 **직접 찾은 것**이다. 확인 방법을 마지막 열에 구분해 적는다. "코드 확인"은 소스를 읽어 확인했다는 뜻, "추론"은 코드에서 도출했지만 재현하지 않았다는 뜻이다.

| # | 항목 | 현재 상태 | 상용이라면 | 확인 |
| --- | --- | --- | --- | --- |
| ① | 반쯤 열린 연결 감지 | 소켓 이벤트로만 끊김을 안다. 하트비트·유휴 정리를 설정하지 않았다(`GatewayNetworkServer.cs:127-139`). 이 동안 `ResumeRequest`는 거절된다 | 응용 계층 하트비트(예: 클라이언트 핑 15초, 무응답 30초에 끊김) | 코드 확인(라이브러리 기본값은 미확인) |
| ② | 끊긴 캐릭터의 무적 | 없다. 유예 60초 동안 몬스터에게 맞을 수 있다(`FieldServer`·`SharedWorld`에 무적 처리를 찾지 못했다) | 끊긴 동안은 피격 불가 또는 짧은 보호 상태, 또는 기획 판단 | 코드 확인 |
| ③ | 재개 토큰 | 입장 내내 같은 값이고 재개마다 새로 갈지 않는다. 클라이언트 메모리에만 있어 앱이 죽으면 잃는다 | 재개마다 회전, 앱 종료 뒤 같은 기기에서 복구하려면 보안 저장소 | 코드 확인 |
| ④ | 유예 설정 | `FieldOptions.ResumeGraceSeconds`는 검증만 하고 아무 데서도 읽지 않는 **죽은 설정**이다. Gateway의 값은 설정 파일에 없고 코드 기본값(60)뿐이다. 클라이언트는 60을 상수로 복제했다 | 설정 한 곳, 유예 시간을 `FieldEnterResponse`로 전달 | 코드 확인 |
| ⑤ | 끊긴 동안의 접속 표시 | `MaintainDetached`가 `MarkOnline`을 부르지 않아 접속 집합 점수가 30초 뒤, 캐릭터 접속 표시가 20초 뒤 낡는다. 그 뒤 대기열은 그 자리를 비었다고 보고 다른 사람을 들이므로 **돌아온 재개 사용자 때문에 정원을 넘을 수 있다.** 친구·파티에서는 오프라인으로 보인다 | 유예 동안도 표시를 갱신하거나, 정원 계산에 유예 입장을 포함 | 추론(코드 확인: `MarkOnline` 호출처는 `Activate`와 `RenewRouteGroup`뿐) |
| ⑥ | 로그의 `HandedOver` | 인계에 성공해도 `HandedOver=0`으로 찍는다. 인계 성공 수가 아니라 못 넘긴 수다 | 성공·실패를 따로 센다 | 직접 실행으로 확인(11.4.7) |
| ⑦ | 로그아웃 게임 로그 | 끊긴 시각에 `Logout`이 기록된다. 재개한 세션은 `_loginAtUnixMs`를 설정하지 않아(`HandleResumeRequest`) 이후 종료에 `Logout`이 남지 않는다. 한 플레이가 로그에서는 끊김 시점에 끝난 것처럼 보인다 | 재개를 별도 이벤트로 기록하고 접속 시간을 이어서 센다 | 코드 확인 |
| ⑧ | 관측 | 유예 시작·만료·인계 수락에 대한 지표가 없다. `gateway.sessions`는 소켓 수라 끊긴 입장을 세지 않는다. 재개 결과(`gateway.session.resumed`)와 로그의 `Kind=Resume`뿐이다 | 유예 중인 입장 수 게이지, 인계 성공·실패 카운터 | 코드 확인(`GatewayMetrics.cs`) |
| ⑨ | 드레인 중 신규 요청 | Gateway의 `LoginHandler`는 drain 상태를 보지 않는다. readiness가 false가 되어 앞단이 트래픽을 끊어 주는 것에 의존한다(Field는 `join`을 거부한다) | 처리기에서도 거절 | 코드 확인(`ServiceDrainState` 참조 없음) |
| ⑩ | 인계 대기 규모 | 입장 하나당 동기 HTTP 한 번을 250ms마다 순차로 보낸다. 수천 입장이면 8초 안에 끝나지 않을 수 있다 | 묶음 갱신(11.3.3의 `Renew`는 이미 묶음을 받는다) | 추론 |
| ⑪ | 재개 실패 뒤 입장 | 토큰을 소비한 뒤 `UserManager.Add` 등이 실패하면 입장이 정식 퇴장이 된다 | 실패하면 `_detached`로 되돌리고 연결만 끊기 | 코드 확인 |
| ⑫ | 인계 주소 | 새 Gateway 주소를 알리지 않고, 같은 주소에서 접속을 받는 Gateway가 8초 안에 있어야 한다 | 통지에 주소 목록 또는 앞단 L4 | 코드 확인 |
| ⑬ | 대기열 | 기본값이 꺼져 있고, 정원은 월드 하나에 값 하나이며 우선권(재접속·결제 등)이 없다. Redis 장애에는 fail-open이다 | 월드·채널별 정원, 우선 입장 | 코드 확인 |
| ⑭ | 앱 종료 후 로그인 | 재개 토큰을 잃은 사용자는 유예가 끝나는 최대 60초 동안 자기 계정으로 로그인하지 못한다 | 로그인 시 같은 계정의 끊긴 세션을 인수하는 정책(탈취 위험과 맞바꿈, `docs/session-lifecycle.md`가 선접속을 보호하는 이유) | 추론 |
| ⑮ | 단위 시험 | `_detached`·인계·대기열 판정에는 직접 단위 시험이 없다. `GatewayLifecycleTests`는 암호문 순서와 `Dispose`를 시험한다. 보증은 종단 검사와 스크립트가 맡는다 | 가짜 `TimeProvider`로 유예 만료·인계 시한을 시험 | 코드 확인 |

### 문서와 코드가 다른 곳

| # | 문서의 말 | 코드의 사실 |
| --- | --- | --- |
| A | 세션 수명: 재개 토큰은 "한 번만 다시 잇고, 소비 후 삭제한다" | `_detached`에서 꺼내기만 하고 같은 값이 `FieldEnterResponse`로 다시 나간다(11.3.6). 활성이면 쓸 수 없다는 보증은 맞다 |
| B | 같은 문서의 상태도 `Field --> ResumeGrace` | 유예를 쥔 것은 Gateway(`_detached`)이고 Field는 끊김을 모른다 |
| C | [운영 런북](../../docs/operations-runbook.md) 2.5절과 [관측](../../docs/operations-runbook.md#observability)의 `Gateway drained. Sessions=6 Remaining=0` | 코드의 문구는 `Gateway admissions drained. Sessions={…} HandedOver={…} Remaining={…}`다(`FieldAdmissionProcessor.cs:331`). `Stop-Servers.ps1`은 이 문구를 검사하지 않아 스크립트는 영향받지 않는다 |
| D | `GatewayOptions.cs:86-87` 주석: Field의 `ResumeGraceSeconds`와 "뜻이 같다" | Field 쪽 값은 읽히지 않는다(약점 ④) |

---

## 11.9 직접 해 보기

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. 요약하면 Redis를 띄운 뒤 저장소 루트의 PowerShell에서 다음을 실행한다. 실습 1은 서버 없이 Redis만 있으면 된다.

```powershell
dotnet build MMORPG.slnx -c Debug
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
./tools/local/Start-Servers.ps1 -SkipChecks
```

Redis가 `6379`가 아닌 곳이면 `MMORPG_REDIS`에 `주소:포트`를 지정한다. 아래 각 실습의 앞에 **[직접 실행]** 또는 **[코드에서 도출]**을 붙였다. 앞은 집필 중 이 저장소에서 실제로 돌려 본 것이고(2026-10-22, Windows 11, .NET SDK 10.0.400, Redis 7.4.1), 뒤는 코드에서 기대값을 읽어낸 것이다.

### 실습 1. 대기열 판정 스크립트를 손으로 돌려 보기 — [직접 실행]

`RedisStore.cs`의 `AdmitScript`(165~189행의 따옴표 안쪽, 마지막 줄의 `";`는 뺀다)를 `admit.lua`로 저장하고 정원 2로 계정을 차례로 물어본다. 인자는 지금 시각(ms), 정원, 계정, 오래됨 기준(30000)이다. 시각을 직접 넘기므로 30초를 실제로 기다릴 필요가 없다.

```powershell
redis-cli -p 6379 FLUSHALL    # 시험용 Redis에서만 한다
$s = Get-Content admit.lua -Raw
redis-cli -p 6379 EVAL $s 3 world-online:1 login-queue:1 login-queue-alive:1 1000 2 101 30000
redis-cli -p 6379 EVAL $s 3 world-online:1 login-queue:1 login-queue-alive:1 1100 2 102 30000
redis-cli -p 6379 EVAL $s 3 world-online:1 login-queue:1 login-queue-alive:1 1200 2 103 30000
```

내가 돌려 얻은 결과는 다음과 같다(`1 0`은 허가, `0 N`은 N번 대기).

| 호출(가상 시각 ms, 계정) | 결과 |
| --- | --- |
| 1000, 101 | `1 0` |
| 1100, 102 | `1 0` |
| 1200, 103 | `0 1` |
| 1300, 104 | `0 2` |
| 2000, 103 (재질의) | `0 1` |
| `ZREM world-online:1 101` (101이 나감) | — |
| 3000, 104 | `0 2` |
| 3100, 103 | `1 0` |
| 3200, 104 | `0 1` |
| 4000, 105 | `0 2` |
| 40000, 104 (30초 넘게 아무도 안 물음) | `1 0` |
| 40100, 105 | `1 0` |

마지막에 `ZRANGE world-online:1 0 -1 WITHSCORES`는 `104 40000 105 40100`이고 `login-queue:1`은 비어 있었다. 11.5.3의 그림이 이 표다. 직접 해 볼 변형으로, 101이 나간 뒤 **104를 103보다 먼저** 물으면 어떻게 되는지 예상해 보자(답: 순번 2번이라 입장하지 못한다. 순번 계산이 줄 앞 N명만 자리를 얻기 때문이다).

같은 Redis에서 인계 기록의 성질도 본다. 이 값은 `HandoverStore`가 쓰는 것과 같은 명령이다.

```powershell
redis-cli -p 6379 SET "gateway-handover:1:tok" '{"a":1}' EX 12
redis-cli -p 6379 TTL "gateway-handover:1:tok"       # 관찰: 12
redis-cli -p 6379 GETDEL "gateway-handover:1:tok"    # 관찰: {"a":1}
redis-cli -p 6379 GETDEL "gateway-handover:1:tok"    # 관찰: (nil)
```

### 실습 2. Gateway 무중단 교체 — [직접 실행]

서버를 모두 띄운 상태에서 다음을 실행한다. 검사 프로세스가 Gateway A에 입장하고, 스크립트가 A를 정상 종료시키고, 검사 프로세스가 B로 재개 토큰만 들고 붙는다.

```powershell
./tools/local/Invoke-GatewayHandoverCheck.ps1
```

관찰한 출력과 로그는 11.4.7에 있다. 로그는 `.local-data/server-logs/`에 있고 다음으로 찾는다.

```powershell
Select-String -Path .local-data/server-logs/*.stdout.log -Pattern "handover|Admission taken over|admissions drained"
```

> 이 스크립트는 끝에 Gateway A를 다시 띄우지만 **준비 완료를 기다리지 않고** 돌아온다. 바로 이어서 다른 검사(예: 실습 3)를 돌리면 A가 아직 접속을 받지 못해 `SocketException (10061)`로 실패할 수 있다. 집필 중 이 순서로 실행했다가 실제로 한 번 실패했고, 서버를 정리하고 실습 3을 따로 돌렸을 때는 통과했다. 원인은 A의 재기동이 끝나기 전에 검사가 붙은 것으로 추정하며 확인하지는 않았다.

### 실습 3. 대기열 순번 푸시 — [직접 실행]

정원 1인 LoginServer를 한 대 더 띄우고 두 계정으로 검사한다.

```powershell
./tools/local/Invoke-QueuePushCheck.ps1
```

관찰한 출력은 `Queue position push check passed (pushed positions: 1).`이었다. 앞사람이 들어가 있는 동안 뒷사람은 스트림을 열어 두고 순번 1을 받았고, 앞사람이 나가자 **같은 스트림으로** 티켓이 내려왔다. 같은 계정의 두 번째 스트림은 `QueueStreamBusy`로, 한 IP의 네 번째 스트림은 429로 거절되는 것도 같은 검사가 확인한다.

### 실습 4. 종단 검사 속의 재개 — [직접 실행]

전체 종단 검사는 서버를 스스로 띄우고 내린다(`-StrictDrain`으로 drain을 검증한다).

```powershell
./tools/local/Invoke-EndToEndChecks.ps1
```

관찰한 출력에는 `Session resume check passed.`, `In-game channel change check passed (1 -> 2).` 등이 있었고 종료 코드는 0이었다. `VerifySessionResumeAsync`(`tests/EndToEndChecks/Program.cs:424-447`)의 핵심은 세 가지다. 퇴장을 알리지 않고 연결만 끊고, 같은 토큰으로 재개해 캐릭터가 같은 맵에 돌아오고, **같은 토큰이 두 번 통하지 않는다**는 것이다.

### 실습 5. 끊긴 동안의 시계 보기 — [코드에서 도출]

TestClient로 입장한 뒤 Gateway 연결만 끊는다(예: 클라이언트의 네트워크 어댑터를 잠시 끈다). 다음을 **직접 실행해 보지는 않았다.** 기대값은 코드에서 읽었다.

```powershell
redis-cli -p 6379 PTTL "online-account:1"       # 계정 ID는 로그인한 계정으로
redis-cli -p 6379 GET  "online-account:1"
```

- `PTTL`이 5초마다 **20,000 가까이로 다시 오른다**(`MaintainDetached`의 갱신). 끊기기 전과 같은 모양이다.
- 60초 뒤 갱신이 멈추고 `ReleaseDetached`가 반납하므로 키가 사라진다. 그 사이 같은 계정으로 다른 기기에서 로그인하면 `DuplicatedLogin`(5)일 것이다.
- Gateway의 `gateway.session.resumed`는 재개에 성공할 때만 오른다. 끊김이나 유예 만료에는 로그가 없다(약점 ⑧).
- 클라이언트가 60초 안에 돌아오면 Field 로그에 `Session resumed`가 **두 번** 나와야 한다(11.3.6).

### 실습 6. Gateway를 강제로 죽여 보기 — [코드에서 도출]

입장한 상태에서 Gateway 프로세스만 강제 종료한다(PID는 `.local-data/server-pids.json`, `Stop-Servers.ps1`은 drain을 하므로 맞지 않다). 직접 실행해 보지는 않았다.

- `PTTL "online-account:{계정}"`이 더 이상 오르지 않고 20초 안에 키가 사라진다.
- Field 로그에서 15초쯤 뒤 만료 정리(저장·반납)가 일어난다. 캐릭터는 **저장된다.** Field가 살아 있기 때문이다(11.6).
- 클라이언트의 `ResumeRequest`는 어느 Gateway에서도 거절된다. 60초 데드라인까지 재시도하다 로그인 화면으로 간다(11.3.7).

### 도전 과제

- 11.8의 약점 ⑤를 확인하는 시험을 설계해 보라. 정원 1로 두고, 사용자 A를 끊은 뒤 30초가 지나 사용자 B가 들어오게 한 다음 A가 돌아오면 어떻게 되는가. `FakeTimeProvider`로 `FieldAdmissionProcessor`를 시험할 수 있는지 `GatewayLifecycleTests`를 읽고 판단해 보라.
- `HandoverStore.Save`가 실패하는(Redis가 죽은) 상황에서 `DrainAsync`의 307~316행이 어떻게 흘러가는지 따라가 보라. 사용자가 받는 코드는 무엇인가?
- 11.4.4의 `WaitForHandoverAsync`가 입장마다 `RenewOne`을 부르는 구조를 11.3.3의 묶음 `Renew`(최대 200개)를 쓰도록 바꾸면 무엇이 달라지는가? 어떤 입장이 "이어받혔다"로 판정되는지 찾는 방법이 달라진다.

---

## 11.10 정리와 다음 장 연결

- **끊긴 것과 나간 것은 서버가 구분할 수 없다.** 로그아웃 의사 표시(`LeaveFieldRequest`)가 있을 때만 즉시 나가고, 나머지는 모두 60초 유예다.
- **유예는 Gateway가 쥔다.** 입장을 `_detached`에 보관하고 5초마다 Field lease와 계정 lease를 계속 갱신한다. Field는 끊김을 모른다. 그래서 Gateway가 죽으면 유예도 끝난다.
- **재개는 세션 ID만 갈아 끼운다.** 캐릭터는 Field에서 한 번도 움직이지 않는다. 시야는 처음부터 다시 보낸다.
- **인계는 프로세스가 바뀌는 재개다.** 기록(`AdmissionId`·`RouteEpoch`·계정 lease 소유 토큰·이전 주인 이름)을 Redis에 12초만 남기고 `GETDEL`로 한 번만 집게 하며, Field는 이전 주인 이름을 확인한 뒤에만 주인을 바꾼다. 옛 Gateway는 갱신이 거절되는 것으로 인수를 안다.
- **강제 종료와 정상 종료의 차이는 토큰이 Redis로 옮겨 갔는가다.** 옮겼으면 인계, 못 옮겼으면 Field의 15초 만료와 계정 lease의 20초 TTL이 정리한다. 캐릭터는 어느 쪽이든 저장된다.
- **대기열은 Lua 한 번의 판정이다.** 접속 집합·줄·생존 신호를 한 번에 정리하고 정원과 순번으로 허가한다. 서버가 1초마다 대신 물어 순번을 밀어 준다.
- **약점은 숨기지 않았다.** 반쯤 열린 연결, 끊긴 캐릭터의 피격, 토큰 비회전, 유예 중 접속 표시 만료, 로그 라벨, 문서 불일치를 11.8에 적었다. 상용 품질은 약점이 없다는 뜻이 아니라 약점을 알고 안전망 위에 두고 기록해 두는 것이다.

이 장의 `Activate`, `VisionReset`, `Rebind`는 모두 **Field가 캐릭터를 한 곳에서 계속 돌린다**는 전제에 서 있다. 다음 4부는 그 안쪽을 연다. **12장**은 Field의 심장인 50ms 고정 틱 루프다. 재개와 인계가 요청한 일(`OnLoopAsync`)이 틱 루프의 어느 지점에서 실행되는지, 틱이 밀리면 이 요청이 얼마나 기다리는지를 코드로 따라간다([12장](../part4-field/ch12-tick-loop.md)). 시야 초기화가 왜 필요한지는 [16장](../part4-field/ch16-aoi.md), 정식 퇴장과 저장·lease 반납의 안쪽은 [18장](../part4-field/ch18-transition-leave-save.md), lease와 주인 확인이 DB에서 어떻게 펜싱되는지는 [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)에서 다룬다.

**함께 읽을 문서**: 세션 수명, [확장·대기열](../part7-operations/ch31-scale-out.md), [운영 런북](../../docs/operations-runbook.md), [상용과의 차이](../../docs/production-gap.md), [용어집](../appendix/a-glossary.md), [겪은 실패와 교훈](../part7-operations/ch36-failures-vs-production.md).

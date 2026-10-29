# 9장 Redis — 토큰·티켓·계정 lease

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 로그인에서 입장까지 **계속 나오는 Redis 키**를 따라간다. 키가 언제 만들어지고, 누가 지우고, 아무도 지우지 못하면 언제 저절로 사라지는지를 코드와 `redis-cli` 출력으로 확인한다. Gateway가 티켓을 받아 Field에 들어가는 흐름은 [10장](ch10-gateway-field-entry.md)이 다룬다. 이 장은 그 아래 층, 곧 **Redis 자료 구조·Lua 스크립트·키 설계·TTL·lease 소유권**에 집중한다.

**먼저 알고 오면 좋은 것**: Redis의 `GET`·`SET`·`DEL`과 키 하나가 문자열 값 하나를 가진다는 것, 로그인 흐름의 윤곽(7장), 서버가 여러 종류로 나뉜다는 것(3장). 정렬 집합(ZSET)과 Lua는 이 장에서 처음부터 설명한다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 이 저장소가 어떤 자료를 Redis에 두고 어떤 자료는 두지 않는가, 그리고 키마다 TTL이 왜 그 길이인가.
2. "읽고 나서 쓰기(`GET` 후 `SET`)"가 왜 위험하고, Lua 스크립트 하나로 묶으면 무엇이 달라지는가.
3. 계정 lease가 어떻게 중복 접속을 막고, 왜 **소유자가 일치할 때만** 갱신·반납하는가.
4. Redis가 느려지거나 재시작하면 로그인·입장·대기열·파티가 각각 어떻게 되는가.

---

## 9.1 이 장에서 풀 문제

온라인 게임 서버는 한 대가 아니다. 이 저장소만 해도 LoginServer가 여러 대일 수 있고, 월드마다 Gateway가 여러 대일 수 있다. 이 프로세스들이 **같은 사실을 같이 봐야 하는** 질문이 있다.

- **이 계정은 지금 로그인되어 있는가?** 로그인 요청을 받은 LoginServer와 이후 요청을 받는 LoginServer가 다를 수 있다. 서버 메모리에 두면 다른 서버는 모른다.
- **이 입장 티켓은 이미 쓰였는가?** 같은 티켓을 서로 다른 Gateway 두 곳에 동시에 내밀 수 있다. 어느 한 Gateway의 메모리로는 판정할 수 없다.
- **이 계정은 이미 접속 중인가?** 두 Gateway에 같은 계정이 들어오면 한 캐릭터가 두 곳에서 움직인다.
- **월드 정원이 찼는가? 내 순번은 몇 번인가?** 로그인 서버 여러 대가 하나의 줄을 같이 세워야 한다.
- **파티원은 누구인가? 이 인스턴스 자리는 누가 쓰는가?** 파티원이 서로 다른 Gateway와 Field에 흩어져 있다.
- **살아 있는 서버는 어디인가?** Gateway가 Field의 주소를 알아야 한다.

공통점이 있다. 모두 **짧게 살고, 여러 프로세스가 같이 보고, 틀리면 안 되는** 자료다. 관계형 DB(MySQL)에 두면 초당 수천 번 갱신되는 접속 표시가 DB를 두드린다. 서버 메모리에 두면 서로 다른 프로세스가 서로 모른다. 이 둘 사이를 메우는 것이 Redis다.

그런데 Redis에 둔다고 문제가 풀리지는 않는다. 새로 생기는 질문이 이 장의 본문이다.

- 두 서버가 **동시에** 같은 키를 읽고 쓰면 어떻게 되는가? (원자성)
- 키를 잡은 서버가 **죽으면** 그 키는 누가 치우는가? (TTL과 lease)
- 늦게 돌아온 서버가 **남의 키를** 지워 버리지는 않는가? (소유자 확인)
- Redis 자신이 **죽거나 재시작하면** 어떻게 되는가? (장애와 한계)

> **앞 장 요약 (7~8장)**: 클라이언트는 LoginServer에 이메일·비밀번호로 로그인해 `AccountId`와 `AuthToken`을 받고(7장), 월드와 캐릭터를 고른 뒤(8장) `EnterField`를 요청한다. 그 응답으로 **입장 티켓**과 Gateway 주소를 받는다. 이 장은 그 과정에서 Redis가 하는 일을 처음부터 끝까지 풀어서 보여 준다.

---

## 9.2 큰 그림

### 9.2.1 왜 Redis인가

이 저장소는 자료를 세 곳에 나눠 둔다. 어디에 둘지는 **얼마나 오래 살고, 누가 보고, 잃으면 얼마나 아픈가**로 정한다.

```mermaid
flowchart TD
  A["새 자료를 어디에 둘까"] --> B{"잃으면 복구할 수 없고<br/>플레이어 재산인가"}
  B -->|"예 (아이템 등)"| DB["MySQL<br/>트랜잭션과 백업으로 지킨다"]
  B -->|"아니오"| C{"여러 프로세스가<br/>같이 봐야 하는가"}
  C -->|"아니오"| MEM["서버 메모리<br/>(예 필드 월드, 거래 세션)"]
  C -->|"예"| D{"몇 분 안에 사라져도<br/>다시 만들 수 있는가"}
  D -->|"예"| R["Redis<br/>TTL을 걸어 둔다"]
  D -->|"아니오"| DB
```

Redis가 맡는 자료는 모두 마지막 질문에 "예"로 답한다. 로그인 세션은 다시 로그인하면 되고, 티켓은 다시 발급받으면 되고, 계정 lease는 20초면 사라진다. 파티는 서버 전체가 내려가면 어차피 다시 모여야 한다. 반대로 캐릭터의 소유물은 Redis에 없다. 이 구분은 `docs/redis-patterns.md`의 첫 문단과 [겪은 실패](../part7-operations/ch36-failures-vs-production.md)의 "자료의 주인" 표에 압축되어 있다. 이 장은 그 압축을 풀어 코드로 확인한다.

Redis가 이 용도에 맞는 이유는 세 가지다.

1. **메모리 기반이라 빠르다.** 로그인·입장·갱신처럼 잦고 짧은 요청에 알맞다.
2. **키마다 만료(TTL)를 걸 수 있다.** 키를 잡은 프로세스가 죽어도 시간이 지나면 키가 스스로 사라진다.
3. **명령을 한 줄로 차례차례 실행한다.** 이 성질 위에서 Lua 스크립트가 "검사와 변경을 한 덩어리"로 묶인다(9.3.4).

대가도 분명하다. Redis는 디스크에 저장(RDB 스냅숏·AOF)을 켜 두어도 **마지막 저장 이후는 잃을 수 있고**, 이 저장소에서는 **한 대**다. 이 저장소는 Redis 서버 설정 파일을 두지 않아 영속화 설정을 코드로 정해 두지 않았고, 운영 런북은 개발 환경에서 `redis-server --save "" --appendonly no`로 영속화를 끄고 띄우라고 안내한다. 그래서 Redis에 두는 자료는 "비어도 다시 만들 수 있는 것"이어야 한다. 이 말이 9.4절 전체의 전제다.

### 9.2.2 키 지도와 TTL

이 저장소가 Redis에 두는 키를 한 장에 모았다. 가장 먼저 눈여겨볼 것은 **거의 모든 키에 TTL이 있다**는 점이다.

![Redis 키를 세 묶음으로 나눈 지도. 키 이름, TTL, 쓰는 서버가 적혀 있다](../images/ch09-key-map.svg)

- **L**(LoginServer)과 **G**(GatewayServer)는 그 키에 **쓰는** 서버다. 키 이름 규칙의 정의는 `LoginServer/Infrastructure/Redis/RedisKeys.cs`(로그인 쪽)와 `SharedProtocol/SocialDtos.cs`의 `OnlineKeys`(접속 표시)에 모여 있다. Gateway의 `RedisTokenStore`는 `$"online-account:{accountId}"`처럼 **문자열을 직접 쓴다.** 같은 키 이름이 두 파일에 따로 적혀 있다는 뜻이다. `RedisKeys.cs` 맨 위 주석이 "형식과 TTL은 다른 서버와 반드시 일치해야 한다"고 경고하는 이유다. 9.5절에서 약점으로 다시 꼽는다.
- TTL이 **없는** 키는 둘뿐이다. ZSET(`world-online`, `login-queue`, `login-queue-alive`)은 멤버마다 시각을 점수로 달아 **오래된 멤버를 잘라 내는 방식**으로 정리한다. `service-index`(등록소 색인)는 조회할 때 죽은 항목을 걷는다. 둘 다 "키 전체"가 아니라 "그 안의 멤버"가 오래되는 구조라서 TTL이 맞지 않는다.
- 키 이름에 **월드 번호가 들어가는** 것이 많다(`online-character:{월드}:{캐릭터}`). 한 Redis를 여러 월드가 함께 써도 서로의 키를 건드리지 않게 하려는 것이다. 반대로 계정 단위 키(`login:{계정}`, `online-account:{계정}`)에는 월드가 없다. 계정은 월드를 가로질러 하나이기 때문이다.

TTL의 길이는 제각각이지만 정하는 규칙은 하나다. **"그 키를 갱신하는 주기의 몇 배"**다.

| 키 | TTL | 갱신 주기 | 비율 |
| --- | --- | --- | --- |
| `online-account:{계정}` | 20초 | 5초(Gateway) | 4배 |
| `service:{월드}:{역할}:{id}` | 15초 | 5초(심장박동) | 3배 |
| `instance-slot:*` | 60초 | 5초(lease 갱신과 함께) | 12배 |
| `login-queue-stream:{계정}` | 20초 | 1초(스트림 폴링) | 20배 |
| `field-ticket:{해시}` | 30초 | 갱신 없음(일회용) | — |

갱신 주기보다 넉넉히 길어야 한 번쯤 갱신이 늦어져도 키가 사라지지 않고, 너무 길면 프로세스가 죽었을 때 키가 오래 남아 사용자가 잠긴다. 이 균형이 곧 "죽은 서버가 남긴 흔적이 얼마 동안 남는가"다. 코드에서 이 관계를 강제하는 곳도 있다. 예컨대 `GatewayOptions.Validate()`는 `FieldRenewConfirmationSeconds`(10초)가 `AccountLeaseSeconds`(20초) 이상이면 기동을 거부한다(`GatewayServer/GatewayOptions.cs:131-132`). 확인 시한이 lease보다 길면 확인을 끝내기도 전에 lease가 사라지기 때문이다.

### 9.2.3 새로 나오는 말

| 말 | 뜻 | 이 장에서 어디에 나오나 |
| --- | --- | --- |
| **TTL** (time to live) | 키가 자동으로 사라질 때까지 남은 시간. `EX`는 초, `PX`는 밀리초로 지정한다 | 거의 모든 키 |
| **`SET ... NX`** | 키가 **없을 때만** 만든다(not exists). 이미 있으면 아무것도 하지 않고 실패를 알린다 | 계정 lease, 인스턴스 자리 |
| **Lua 스크립트 (`EVAL`)** | Redis 서버 안에서 실행되는 짧은 프로그램. 실행 중에는 다른 명령이 끼어들 수 없다 | 로그인·티켓·lease·대기열·파티 |
| **`KEYS`와 `ARGV`** | 스크립트가 만지는 **키 이름 배열**과, 그 밖의 **인자 배열** | 모든 스크립트 |
| **owner (소유자 토큰)** | lease를 잡을 때 만든 무작위 문자열. "이 키는 내가 잡았다"는 증표다 | 계정 lease, 요청 자물쇠 |
| **generation (로그인 세대)** | 로그인할 때마다 새로 만드는 무작위 값. 이전 로그인이 발급한 티켓을 무효로 만든다 | 로그인·티켓 |
| **ZSET** (정렬 집합) | 멤버마다 점수를 달아 점수순으로 유지하는 집합. 순위(`ZRANK`)와 개수(`ZCARD`)를 바로 얻는다 | 대기열, 접속 인원 |
| **lease** | 만료 시각이 있는 소유권. 갱신하는 동안만 유효하다 | 계정 lease |

용어의 공식 정의는 [용어집](../appendix/a-glossary.md)을 따른다. lease는 도서관 대출과 같다. 반납을 잊어도 기간이 지나면 책은 다시 빌릴 수 있게 된다.

### 9.2.4 한 번의 접속 동안 키가 사는 모습

로그인해서 입장하고 나갈 때까지, 한 계정의 키가 시간에 따라 어떻게 변하는지 한 장으로 본다. 파란 세로 선이 시간을 따라 움직인다.

![60초 동안 로그인 세션, 티켓, 계정 lease, 접속 표시가 만들어지고 갱신되고 사라지는 애니메이션](../images/ch09-key-lifetimes.svg)

1. 로그인 때 `login:{계정}`과 `login-generation:{계정}`이 설정 수명(기본 하루)짜리로 만들어진다.
2. `EnterField`에서 티켓이 만들어진다(`field-ticket:{해시}`, 30초). 클라이언트가 Gateway에 내밀면 **소비되며 사라진다.**
3. 같은 순간 `online-account:{계정}`(계정 lease)이 만들어진다. Gateway는 **5초마다** 이 키의 TTL을 20초로 되돌린다. 접속 표시(`online-character`, `online-nick`)와 `world-online`의 점수도 같은 주기로 다시 쓴다.
4. 정상 퇴장이면 Gateway가 즉시 반납한다. 붉은 점선은 Gateway가 죽은 경우다. 갱신이 끊기고, 남은 TTL이 0이 되는 순간 키가 사라진다.

이 그림의 요점은 붉은 점선이다. **정상 경로는 즉시 반납하고, TTL은 실패를 받는 안전망**이다. `docs/session-lifecycle.md`의 마지막 문장("정상 경로가 반납하고 TTL은 실패를 받는다")이 이 장 전체의 원칙이다.

로그인에서 입장까지 Redis 호출을 서버별로 훑으면 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant L as LoginServer
  participant R as Redis
  participant G as Gateway
  C->>L: 로그인 (이메일, 비밀번호)
  L->>R: SetLoginScript — login, login-generation 저장
  L-->>C: AccountId, AuthToken
  C->>L: EnterField (월드, 캐릭터)
  L->>R: AdmitScript — 정원 확인, 줄 세우기
  L->>R: IssueTicketScript — 이미 접속 중이면 거절, 아니면 티켓 저장
  L-->>C: 티켓과 Gateway 주소
  C->>G: LoginRequest (계정, 티켓)
  G->>R: ConsumeScript — 티켓 소비와 계정 lease 획득
  loop 5초마다
    G->>R: RenewScript, 접속 표시 갱신
  end
  G->>R: ReleaseScript — 퇴장 때 반납
```

---
## 9.3 코드 따라가기

> **이 절의 실행 결과에 대해**: 아래 "관찰" 상자의 값은 집필 중 **실제로 Redis 7.4.1(WSL, 포트 6391)을 띄우고** `redis-cli`로 이 저장소의 Lua 스크립트를 소스에서 그대로 추출해 실행한 출력이다. 전체 서버(Login·Gateway·Field)를 띄운 종단 실행이 아니라 **스크립트와 키를 직접 부른 것**이므로, C# 코드가 인자를 어떻게 만드는지는 코드에서 읽은 것이다. 같은 실험을 따라 해 볼 수 있게 9.6절에 명령을 적었다.

### 9.3.1 로그인 토큰: 두 키를 한 번에

로그인에 성공하면 LoginServer는 25자짜리 무작위 `AuthToken`을 만들고 Redis에 로그인 세션을 저장한다. 그 이후 모든 HTTP 요청은 이 토큰으로 인증한다. 저장 코드는 짧다.

```csharp
    {
        try
        {
            // Redis에는 토큰 원문이 아니라 해시만 둔다. Redis를 읽을 수 있는 쪽이 남의 토큰으로 로그인하지 못하게 한다.
            var user = new UserInfo { AccountId = accountId, AuthToken = TokenHash(token) };
            var generation = Guid.NewGuid().ToString("N");
            user.LoginGeneration = generation;
            await _connection.GetDatabase().ScriptEvaluateAsync(SetLoginScript,
                [RedisKeyDefs.LoginKey(accountId), RedisKeyDefs.LoginGeneration(accountId)],
                [JsonSerializer.Serialize(user), generation, (long)_tokenLifetime.TotalSeconds]);
            return ErrorCode.None;
        }
        catch (Exception e) { _logger.LogError(e, "Login session save failed. AccountId={AccountId}", accountId); return ErrorCode.LoginFailSetAuthToken; }
    }
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:47-60`*

`SetAccountInfo`는 세션 JSON과 새 `generation`을 만들어 스크립트 하나에 넘긴다. 스크립트 본문은 17행의 한 줄이다.

```csharp
    private const string SetLoginScript = "local session=cjson.decode(ARGV[1]); session.LoginGeneration=ARGV[2]; redis.call('SET', KEYS[1], cjson.encode(session), 'EX', ARGV[3]); redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3]); return 1";
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:17`*

한 줄로 붙어 있어 읽기 어려우니 줄바꿈과 주석만 넣어 다시 쓴다(**단순화한 예**, 동작은 같다).

```lua
local session = cjson.decode(ARGV[1])        -- 세션 JSON을 Lua 표로 푼다
session.LoginGeneration = ARGV[2]            -- 새 세대 번호를 세션에 넣는다
redis.call('SET', KEYS[1], cjson.encode(session), 'EX', ARGV[3])   -- login:{계정}
redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3])                 -- login-generation:{계정}
return 1
```

- **왜 스크립트로 묶는가.** 키 두 개(`login:{계정}`, `login-generation:{계정}`)가 **항상 같은 로그인을 가리켜야** 하기 때문이다. 나눠서 쓰면 두 번째 `SET` 전에 다른 로그인이 끼어들어 세션은 새 로그인의 것이고 세대는 옛 로그인의 것인 상태가 잠깐 생긴다. 그 순간 Gateway의 티켓 검사(9.3.4)가 엉뚱한 결과를 낸다.
- **왜 세대를 따로 한 키로 두는가.** Gateway는 로그인 세션 JSON의 모양을 모른다. 문자열 하나인 `login-generation`이면 Lua 안에서 `GET` 한 번으로 비교할 수 있다. 서로 다른 서버가 같은 자료를 볼 때는 **서로 약속할 모양을 최소로** 둔다.
- **세대가 하는 일.** 로그인할 때마다 새 값이 되므로, **이전 로그인에서 받은 티켓은 새 로그인 뒤에 쓸 수 없다**(9.3.4의 코드 2). 다른 기기에서 다시 로그인했다면 전에 받은 티켓은 죽는다.
- **TTL은 설정 수명(`Login:TokenLifetimeMinutes`, 기본 1440분 = 1일)이다.** 아래 9.5절에서 보듯 이 값은 활동 중에 늘어나지 않는다. `POST /Logout`은 두 키를 함께 지운다.

> **관찰** (Redis 7.4.1, 스크립트를 소스에서 추출해 실행)
> ```
> $ redis-cli --eval setlogin.lua login:1001 login-generation:1001 , '{"AccountId":1001,"AuthToken":"tok-AAA"}' GEN1 86400
> 1
> $ redis-cli ttl login:1001          →  86400
> $ redis-cli get login:1001          →  {"LoginGeneration":"GEN1","AuthToken":"tok-AAA","AccountId":1001}
> $ redis-cli get login-generation:1001  →  GEN1
> ```
> 넣은 JSON과 **필드 순서가 다르다.** 스크립트가 `cjson.decode` 뒤 `cjson.encode`로 다시 썼기 때문이다. 읽는 쪽이 JSON 파서라 문제가 없지만, **Lua를 거친 값은 바이트 단위로 같지 않다**는 것을 기억해 두자. 한 가지 함정이 더 있다. Redis의 `cjson`은 숫자를 유효숫자 14자리로 다시 쓴다. `123456789012345678`을 넣으면 `1.2345678901235e+17`로 나온다. 이 저장소의 `AccountId`는 자동 증가 값이라 14자리에 닿지 않지만, ID 방식을 바꿀 때(예: 큰 난수 ID) 조용히 값이 깨질 수 있는 자리다.

**토큰 확인**은 반대 방향이다. 요청마다 `login:{계정}`을 읽어, 클라이언트가 보낸 토큰의 해시와 저장된 해시가 같은지 비교한다. 비교는 `CryptographicOperations.FixedTimeEquals`로 하므로 몇 글자까지 맞았는지가 응답 시간으로 새지 않는다. 맞을 때만 `UserInfo`를 돌려주고, 미들웨어는 그 결과가 `null`인지만 본다.

```csharp
    public async Task<UserInfo> ValidAuthToken(long accountId, string token)
    {
        try
        {
            var value = await _connection.GetDatabase().StringGetAsync(RedisKeyDefs.LoginKey(accountId));
            if (!value.HasValue) return null;
            var user = JsonSerializer.Deserialize<UserInfo>(value.ToString());
            // 저장된 값은 해시다. 객체에는 해시를 그대로 두어야 이후 SetChangeUserInfo 가 원문을 다시 쓰지 않는다.
            return user is not null && !string.IsNullOrEmpty(token) && HashMatches(user.AuthToken, token) ? user : null;
        }
        catch (Exception e) { _logger.LogError(e, "Login session lookup failed. AccountId={AccountId}", accountId); return null; }
    }
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:76-87`*

```csharp
                var userInfo = await _redis.ValidAuthToken(accountId, authToken);
                context.Items[nameof(UserInfo)] = userInfo;
                // 토큰 대조는 ValidAuthToken 이 한다(Redis에는 해시만 있다). 맞지 않으면 null 이다.
                if (userInfo is null)
                {
                    await WriteError(context, ErrorCode.AuthTokenMismatch);
                    _logger.LogError("[CheckAuthenticatedUser] ErrorCode: {ErrorCode}", ErrorCode.AuthTokenMismatch);
```
*`LoginServer/Api/Middleware/CheckAuthenticatedUser.cs:71-77`*

세션이 없거나(만료나 Redis 재시작) 토큰이 다르면 `ValidAuthToken`이 `null`을 돌려주고, 미들웨어는 `AuthTokenMismatch`로 답한다. 이 경로의 Redis 장애 정책을 눈여겨보자. `ValidAuthToken`은 예외가 나면 `null`을 돌려주므로, **Redis가 안 되면 모든 인증이 실패한다.** 로그인 정보를 확인할 수 없는데 통과시킬 수는 없기 때문이다(**fail-closed**, 닫힌 채로 실패). 9.4.2에서 같은 Redis 장애에 정반대로 반응하는 곳(대기열)과 비교한다.

> **고친 경위: 토큰 평문 저장.** 예전 구현은 `login:{계정}`의 JSON에 `AuthToken` 원문을 그대로 넣었고, 미들웨어가 `userInfo.AuthToken != authToken`으로 비교했다. 문제는 Redis를 **읽을 수 있는 쪽**(덤프 파일, 같은 Redis를 쓰는 다른 프로세스, 잘못 열린 포트)이 하루 동안 유효한 토큰을 그대로 얻는다는 점이다. 그 토큰이면 남의 계정으로 HTTP 요청을 보낼 수 있다. 지금은 `SetAccountInfo`가 `TokenHash(token)`(SHA-256 16진수)만 저장하고, 원문은 로그인 응답으로 클라이언트에게만 간다. 티켓이 처음부터 해시를 키로 썼던 것(9.3.2)과 같은 방식을 로그인 토큰에도 적용한 것이다. 한 가지 세부가 있다. `ValidAuthToken`이 돌려주는 `UserInfo`에는 **해시를 그대로** 둔다. 나중에 이 객체를 다시 저장하는 코드(`SetChangeUserInfo`)가 원문을 써 넣지 않게 하려는 것이다. 남은 한계도 있다. 로그아웃 API는 여전히 없고, 세션은 활동과 관계없이 만든 지 하루 뒤에 사라진다(9.5).

**요청 자물쇠**도 같은 미들웨어에 있다. 인증이 끝나면 `http-request:{계정}`을 `SET NX`로 잡아 같은 계정의 요청을 한 번에 하나씩만 처리한다.

```csharp
    public async Task<bool> TryAcquireRequestLockAsync(long accountId, string owner)
    {
        try { return await _connection.GetDatabase().StringSetAsync(RedisKeyDefs.HttpRequest(accountId), owner, TimeSpan.FromSeconds(ExpiryTimes.AuthTokenNxSec), When.NotExists); }
        catch (Exception e) { _logger.LogError(e, "HTTP request lock acquire failed. AccountId={AccountId}", accountId); return false; }
    }
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:103-107`*

TTL 30초(`AuthTokenNxSec`)에, 값은 요청마다 새로 만든 `owner`다. 요청이 끝나면 `finally`에서 반납한다(`CheckAuthenticatedUser.cs:114`). 이 반납은 **소유자 일치 반납**이고, 같은 모양이 9.3.5의 계정 lease에도 나온다. 한 사용자가 버튼을 연타하거나 두 기기에서 동시에 `EnterField`를 눌러도 처리가 겹치지 않게 하는 장치다. 대기열 스트림 한 곳(`/EnterFieldQueue`)만 이 자물쇠를 건너뛴다. 응답이 분 단위로 열려 있어 자물쇠를 쥔 채 두면 같은 계정의 다른 요청이 전부 막히기 때문이다(`CheckAuthenticatedUser.cs`의 주석이 그 이유를 적고 있다).

### 9.3.2 티켓 발급: 이미 접속 중이면 주지 않는다

`EnterField`가 정원 판정(9.3.6)을 통과하면 LoginServer는 티켓을 만든다. 티켓은 로그인 토큰과 **같은 25자 난수**(`Security.CreateAuthToken()`)지만 쓰임이 다르다. 로그인 토큰은 하루 동안 여러 번 쓰이는 인증 정보이고, 티켓은 30초 동안 **한 번만** 쓰이는 입장권이다.

```csharp
    public async Task<ErrorCode> IssueFieldTicketAsync(UserInfo user, string ticket)
    {
        try
        {
            var payload = string.Join('|', user.AccountId, user.LoginGeneration, user.CharacterId, user.WorldId, user.FieldChannelNum, user.MapId,
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(user.NickName)));
            var result = await _connection.GetDatabase().ScriptEvaluateAsync(IssueTicketScript,
                [RedisKeyDefs.LoginGeneration(user.AccountId), RedisKeyDefs.FieldTicket(TokenHash(ticket)), RedisKeyDefs.OnlineAccount(user.AccountId)],
                [payload + "|" + _ticketSigner.Sign(payload), ExpiryTimes.FieldTicketSeconds]);
            return (long)result == 1 ? ErrorCode.None : ErrorCode.DuplicatedLogin;
        }
        catch (Exception e) { _logger.LogError(e, "Field ticket issuance failed. AccountId={AccountId}", user.AccountId); return ErrorCode.LoginFailSetAuthToken; }
    }
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:89-101`*

```csharp
    private const string IssueTicketScript = "if redis.call('EXISTS', KEYS[3]) == 1 then return 0 end; redis.call('SET', KEYS[2], ARGV[1], 'EX', ARGV[2]); return 1";
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:18`*

읽기 쉽게 다시 쓰면 다음과 같다(**단순화한 예**).

```lua
if redis.call('EXISTS', KEYS[3]) == 1 then return 0 end   -- online-account가 있다 = 이미 접속 중
redis.call('SET', KEYS[2], ARGV[1], 'EX', ARGV[2])        -- field-ticket:{해시} = 티켓 내용, 30초
return 1
```

- **Redis에는 티켓 원문이 아니라 SHA-256 해시가 키로 들어간다**(`TokenHash`). Redis 덤프가 새도 그 키로는 티켓을 만들 수 없다. 클라이언트가 가진 원문만이 키를 다시 계산할 수 있다.
- **티켓의 값은 `|`로 이은 일곱 칸 뒤에 서명 한 칸을 붙인 여덟 칸이다.** `계정|세대|캐릭터|월드|채널|맵|닉네임|서명`. 닉네임은 base64로 바꿔 넣는다. 닉네임에 `|`가 들어 있어도 칸이 어긋나지 않게 하려는 것이다. 서명은 앞 일곱 칸에 대한 HMAC-SHA256이다(`_ticketSigner.Sign(payload)`, 키는 `Security:TicketSigningKey`). 아래 관찰 상자는 스크립트만 직접 불렀으므로 서명 칸 없이 일곱 칸을 넣었다. 구분자로 이은 문자열은 **구분자가 값에 들어갈 가능성**을 항상 따져야 한다.
- **이미 접속 중이면 발급을 거절한다**(반환 0이 `ErrorCode.DuplicatedLogin`이 된다). 이것이 중복 접속의 **첫째 방어선**이고, 둘째는 Gateway가 소비할 때의 `SET NX`다([10장 10.3.3](ch10-gateway-field-entry.md#1033-redis-스레드와-티켓-소비)). 발급 때의 거절은 사용자에게 친절한 오류를 주기 위한 것이고, 진짜로 막는 곳은 소비 쪽이다. 발급 시점과 소비 시점 사이에는 틈이 있기 때문이다.

> **관찰**
> ```
> $ redis-cli --eval issue.lua login-generation:1001 field-ticket:d88806…6770 online-account:1001 , "1001|GEN1|2001|1|1|1|SGVybw==" 30
> 1
> $ redis-cli ttl field-ticket:d88806…6770   →  30
> $ redis-cli get field-ticket:d88806…6770   →  1001|GEN1|2001|1|1|1|SGVybw==
> ```
> `SGVybw==`는 `Hero`의 base64다. 해시는 `Hero`가 아니라 티켓 문자열 `TICKET-abc`의 SHA-256이다.

> **고친 경위: Redis에 쓸 수 있으면 티켓을 위조할 수 있었다.** 티켓은 Redis에 `field-ticket:{해시}` 키와 일곱 칸 값으로 놓인다. 예전에는 값에 아무 보호도 없어서, Redis에 쓸 수 있는 누군가가 `field-ticket:{임의 해시}`에 `계정|세대|캐릭터|…`를 직접 써 넣고 그 해시의 원문을 Gateway에 내밀면 입장이 통했다. 키 이름을 해시로 만든 것은 "티켓 원문을 Redis에서 읽어 내는 것"을 막을 뿐, "만들어 넣는 것"은 막지 못했다. 지금은 Login이 값 뒤에 HMAC-SHA256 서명을 붙이고(`SharedProtocol/MessageSigner.cs`), Gateway의 `TryParseTicket`이 소비한 값을 `|`로 나눠 **정확히 여덟 칸인지, 서명이 앞 일곱 칸과 맞는지**를 확인한 뒤에야 티켓으로 받아들인다. 서명 키(`TicketSigningKey`)는 티켓을 만드는 Login과 읽는 Gateway만 가진다. Login은 키가 없으면 기동을 거부하고, Gateway는 설정 검사(`Validate`)에서 필수로 본다. 서명은 `FixedTimeEquals`로 비교한다.
> 남은 한계는 두 가지다. 키가 하나뿐이라 **키를 바꾸는 동안 옛 키와 새 키를 함께 받아 주는 겹침 구간이 없다**(모든 Login·Gateway를 한꺼번에 바꿔야 한다). 그리고 서명은 "누가 만들었는가"만 보증하므로, 한 번 유효했던 티켓을 **다시 쓰는 재생(replay)** 은 서명이 막지 못한다. 그것을 막는 것은 여전히 30초 TTL과 소비 스크립트의 `DEL`이다.

코드를 읽다 두 가지를 발견했다. 정직하게 적어 둔다.

1. **`IssueTicketScript`는 `KEYS[1]`(`login-generation`)을 받기만 하고 쓰지 않는다.** 스크립트 본문이 `KEYS[2]`와 `KEYS[3]`만 만진다. 동작에는 영향이 없지만 호출부(74행)가 세 키를 넘기므로 읽는 사람이 "세대도 여기서 검사하나?" 하고 오해한다. 세대 검사는 소비 쪽에만 있다.
2. **같은 계정에 티켓이 여러 장 동시에 살 수 있다.** 발급 스크립트가 "이 계정에 이미 티켓이 있는가"를 보지 않는다. `EnterField`를 연달아 두 번 부르면 30초 동안 두 장이 유효하다. 해롭지 않은 이유는 소비 쪽 방어(같은 세대여야 하고, 계정 lease는 하나만 잡힌다)가 있기 때문이고, 실험에서도 두 번째 소비는 거절되었다(9.4.1).

### 9.3.3 GET 후 SET은 왜 위험한가

지금까지 "Lua로 묶는다"고 했다. 묶지 않으면 정확히 무엇이 어긋나는지 눈으로 본다. 같은 계정으로 두 Gateway가 **동시에** 계정 lease를 잡으려는 상황이다.

![GET 후 SET은 둘 다 성공하고 Lua 한 번은 하나만 성공하는 비교](../images/ch09-atomicity.svg)

왼쪽이 흔히 쓰는 첫 번째 생각이다. "키가 있나 보고(`GET`), 없으면 쓴다(`SET`)." 이 둘 사이에는 **틈**이 있다. 두 Gateway가 둘 다 "없음"을 읽고 나서 둘 다 쓴다. 둘 다 "내가 잡았다"고 믿고 입장하므로, 한 계정이 두 Gateway에서 동시에 움직인다.

이것은 이론이 아니다. 같은 일을 `redis-cli` 열 개를 동시에 돌려 재현했다.

> **관찰: 읽고 쓰기 열 번 vs Lua 한 번**
> ```
> ## naive: GET then SET (10 racers)        # 읽은 뒤 0.2초 쉬고 쓴다(앱 코드의 처리 시간을 흉내)
> believed they got the lease: 10
> final owner: owner-10
>
> ## lua: consume (10 racers, same ticket)
>       9 0        # 코드 0: 티켓이 이미 없다
>       1 4        # 코드 4: 성공
> final owner: owner-8
> ```
> 따로 읽고 쓰면 **열 명 모두** 성공했다고 믿었고, 키에는 마지막에 쓴 한 명만 남았다. Lua 한 번으로 묶으니 정확히 한 명만 성공했다. 앞의 실험은 처리 시간을 `sleep 0.2`로 부풀렸지만, 틈이 마이크로초라도 요청이 많으면 언젠가 걸린다. 실제로 그렇게 걸리는 경우가 **가장 찾기 어려운 버그**다. 재현이 드물고, 증상(같은 계정이 두 곳에 있다)은 한참 뒤에 다른 모양으로 나타난다.

오른쪽이 Lua 방식이다. 이것이 동작하는 이유는 Redis의 실행 모델에 있다.

- **Redis는 명령을 한 줄로 세워 차례차례 실행한다.** 두 클라이언트의 `GET`도 어느 쪽이 먼저든 한 번에 하나씩 실행된다. 명령 하나는 원자적이다.
- **`EVAL`로 보낸 스크립트는 명령 하나처럼 취급된다.** 스크립트가 끝날 때까지 다른 명령이 끼지 못한다. 스크립트 안의 `GET`·`SET`·`DEL`이 **한 덩어리**가 된다.
- **대가가 있다.** 스크립트가 도는 동안 **서버 전체의 다른 모든 명령이 기다린다.** 그래서 스크립트는 짧아야 한다. 이 저장소의 스크립트가 모두 몇 줄이고, 도는 횟수가 입력 크기에 비례하는 곳(`AdmitScript`의 죽은 항목 청소 반복)도 한 번에 잘려 나가는 양이 작다는 전제에서 쓰였다. 느린 일(HTTP 호출, 큰 반복)을 스크립트에 넣으면 Redis가 멈춘 것과 같다.
- **시각은 스크립트가 아니라 호출자가 인자로 넘긴다.** `AdmitScript`는 현재 시각을 `ARGV[1]`로 받는다. 스크립트 안에서 시계를 읽지 않으므로 같은 입력이 같은 결과를 내는 단순한 함수로 남는다. 반면 이것은 시계가 서로 어긋난 서버들이 같은 ZSET에 점수를 쓰는 문제를 낳는다(9.5절).

docs/redis-patterns.md는 `MULTI`(트랜잭션)를 쓰지 않은 이유를 이렇게 적는다. "MULTI만으로는 앞서 읽은 값이 커밋 전 바뀌는 것을 막지 못하고 WATCH 재시도는 호출자마다 다시 구현해야 한다." `MULTI`는 명령 묶음을 한꺼번에 실행해 주지만, 묶음 **안에서** 앞 명령의 결과를 보고 뒤 명령을 바꿀 수 없다. "없으면 쓴다"는 바로 그것이다. 그 자리에 `SET ... NX` 한 명령이 쓰이거나, 조건이 여러 개면 Lua가 쓰인다. 같은 문제를 DB에서는 어떻게 푸는지는 [28장](../part6-concurrency/ch28-transaction-idempotency.md)에서 비교한다.

**언제 Lua를 쓰고 언제 쓰지 않는가.** 이 저장소의 기준은 한 줄이다. **"검사와 변경 사이에 다른 명령이 끼면 안 되는 경우만"** 쓴다. 그 밖의 Redis 호출(접속 표시 `StringSet`, 초대장 `StringSet`)은 일반 명령이다. 그리고 "하나만 만들기"처럼 명령 하나로 되는 것은 `SET NX` 하나면 충분해서 스크립트가 필요 없다(인스턴스 자리 획득, 요청 자물쇠).

### 9.3.4 티켓 소비 스크립트

Gateway가 티켓을 소비하는 스크립트는 이 저장소에서 가장 중요한 한 줄이다.

```csharp
    private const string ConsumeScript = "local value=redis.call('GET',KEYS[1]); if not value then return {0} end; local first=string.find(value,'|'); local second=first and string.find(value,'|',first+1); if not second or string.sub(value,1,first-1) ~= ARGV[3] then return {5} end; local expected=redis.call('GET',KEYS[2]); if not expected then return {1} end; if string.sub(value,first+1,second-1) ~= expected then return {2} end; if not redis.call('SET',KEYS[3],ARGV[1],'NX','PX',ARGV[2]) then return {3} end; redis.call('DEL',KEYS[1]); return {4,value}";
```
*`GatewayServer/Redis/RedisTokenStore.cs:16-16`*

읽기 쉬운 모양과 줄 단위 설명은 [10장 10.3.3](ch10-gateway-field-entry.md#1033-redis-스레드와-티켓-소비)에 있으므로 여기서는 반복하지 않는다. 이 장에서는 **자료 구조 관점**으로 한 번 더 본다.

![티켓 소비 스크립트가 위에서 아래로 여섯 단계를 확인하고, 실패 코드별로 티켓이 남는지 지워지는지를 보여 주는 사다리](../images/ch09-ticket-states.svg)

스크립트가 만지는 키는 셋이고 `KEYS` 순서로 고정되어 있다. `KEYS[1]` = `field-ticket:{해시}`, `KEYS[2]` = `login-generation:{계정}`, `KEYS[3]` = `online-account:{계정}`. 인자는 `ARGV[1]` = 이 접속의 owner, `ARGV[2]` = lease 길이(밀리초), `ARGV[3]` = 요청한 계정이다.

이 사다리에서 얻을 교훈은 두 가지다.

1. **지우는 일은 맨 마지막이다.** 여섯 단계를 모두 통과해야 `DEL`이 실행된다. 중간(코드 5·1·2·3)에서 나가면 **티켓은 그대로 남는다.** 이 설계 덕에 "티켓은 지웠는데 lease는 못 잡은" 반쯤 끝난 상태가 생기지 않는다.
2. **`SET NX`가 중복 접속 차단 그 자체다.** 5번 칸이 유일하게 "다른 사람과 경쟁"하는 칸이고, 먼저 잡은 쪽이 이긴다. 나머지 칸은 티켓 자체의 유효성 검사다.

> **관찰: 여섯 가지 결과를 모두 만들어 본 값**
> ```
> consume (정상)                    → 4  1001|GEN1|2001|1|1|1|SGVybw==    # 키: online-account가 생기고 field-ticket은 사라짐
> consume (같은 티켓 다시)           → 0                                    # 이미 지워졌다
> consume (다른 owner가 같은 계정)   → 3                                    # lease가 이미 있다. 티켓은 남는다
> consume (요청 계정을 9999로 속임)  → 5                                    # 티켓은 남는다
> consume (재로그인으로 세대가 바뀜)  → 2                                    # 티켓은 남는다
> consume (login-generation 삭제)    → 1                                    # 티켓은 남는다
> ```
> 정상 소비 직후 `PTTL online-account:1001`은 `19996`(밀리초)이었다. `ARGV[2]`로 넘긴 `20000`에서 몇 밀리초 지난 값이다.

코드 3에서 티켓이 남는다는 점에 숨은 의미가 있다. 이미 접속 중이라 거절당한 사용자가, 그 접속이 **30초가 지나기 전에** 끝나면 **같은 티켓으로 다시 시도해 성공할 수도 있다.** 스크립트의 모양에서 나온 성질이고, 위험하지는 않다(티켓은 어차피 한 번만 쓰인다). 다만 Gateway는 이 경우도 코드 0과 똑같이 `InvalidEnterFieldToken`으로 답하므로 클라이언트는 "새 티켓을 받으라"는 뜻으로만 안다.

### 9.3.5 계정 lease: 갱신하고, 소유자일 때만 반납한다

소비에 성공하면 `online-account:{계정}`에 `owner`가 들어간다. 이것이 **계정 lease**다. 이 키의 존재가 "이 계정은 지금 한 Gateway가 쓰는 중"이라는 표시이고, 20초 TTL이 "그 Gateway가 죽어도 20초 뒤면 풀린다"는 보증이다. lease의 수명은 두 스크립트가 관리한다.

```csharp
    private const string RenewScript = "if redis.call('GET',KEYS[1]) == ARGV[1] then return redis.call('PEXPIRE',KEYS[1],ARGV[2]) end return 0";
    private const string ReleaseScript = "if redis.call('GET',KEYS[1]) == ARGV[1] then return redis.call('DEL',KEYS[1]) end return 0";
```
*`GatewayServer/Redis/RedisTokenStore.cs:17-18`*

- **`RenewScript`**: 저장된 값이 내 `owner`와 같으면 `PEXPIRE`로 TTL을 다시 20,000ms로 되돌린다. 같지 않으면 0이다.
- **`ReleaseScript`**: 저장된 값이 내 `owner`와 같으면 `DEL`한다. 같지 않으면 0이다.

둘 다 "**내 것일 때만**"이 핵심이다. 왜 이 한 줄이 필요한지는 다음 그림이 보여 준다.

![Gateway A가 멈춘 사이 lease가 만료되고 Gateway B가 잡은 뒤, 돌아온 A의 반납이 무시되는 과정](../images/ch09-lease-ownership.svg)

Gateway A가 오래 멈췄다고 하자(GC 정지, 네트워크 단절, 디버거). 20초 동안 갱신이 없으면 TTL이 키를 지운다. 그 틈에 Gateway B가 같은 계정으로 `SET NX`에 성공한다. 이때 A가 정신을 차리고 "나는 끝났으니 반납한다"며 **그냥 `DEL`을 보내면 B의 lease가 지워진다.** B는 접속 중인데 키가 없으니 세 번째 Gateway가 같은 계정으로 들어올 수 있다. `owner`를 비교하면 A의 낡은 반납은 `GET`한 값(B)이 인자(A)와 달라 아무 일도 하지 않는다.

> **관찰: 만료와 낡은 반납**
> ```
> consume A (OWN-A, lease 3초) → 4
> consume B 즉시 (다른 owner)   → 3        # 거절
> 1초 뒤 PTTL                   → 1982     # 줄어드는 중 (갱신이 없으니)
> 4초 뒤 EXISTS                 → 0        # TTL이 키를 거뒀다
> consume B (같은 티켓 다시)    → 4        # 이번에는 성공
> release by A (낡은 owner)     → 0        # 무시
> GET online-account            → OWN-B    # B의 lease는 무사
> ```
> 크래시한 Gateway(A)가 남긴 lease가 TTL만큼 지나야 풀린다는 것, 그 뒤 B가 같은 티켓으로 들어올 수 있다는 것, 늦게 돌아온 A의 반납이 B를 해치지 못한다는 것이 모두 확인되었다. 사용자 눈에는 "튕겼다가 20초쯤 지나 다시 들어갈 수 있다"로 보인다.

상태로 그리면 키의 일생은 단순하다.

```mermaid
stateDiagram-v2
  [*] --> 없음
  없음 --> 보유: ConsumeScript의 SET NX PX 성공
  보유 --> 보유: RenewScript 5초마다, owner가 같을 때만
  보유 --> 없음: ReleaseScript 정상 퇴장, owner가 같을 때만
  보유 --> 없음: TTL 20초 경과, 갱신이 끊김
  보유 --> 없음: Redis가 재시작해 키가 사라짐
```

**누가 언제 갱신하는가.** Gateway의 유지 보수 루프가 Field에 "이 입장들을 계속 쓰는 중"이라고 알리는 요청을 5초마다 보내고, Field가 "갱신했다"고 답한 입장에 한해 계정 lease를 갱신한다.

```csharp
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
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:816-827`*

`_tokens.Renew`가 `false`를 돌려주면 입장을 `_active`에서 빼고 연결을 닫는다. `Renew`는 **키가 없거나 owner가 다를 때** 0을, **Redis 예외일 때도** `false`를 돌려주는데(`RedisTokenStore.cs:51-55`) 호출부는 둘을 구별하지 못한다. 이것이 9.5절에서 다시 꼽을 약점이고, 9.4.3의 "Redis가 재시작하면"과 직접 이어진다. 갱신 성공 뒤에는 접속 표시(`MarkOnline`)와 인스턴스 자리(`RefreshInstanceSlot`)도 함께 밀어 넣는다. 한 주기에 한 번 하면 되는 일을 한 곳에서 묶었다.

**lease 길이는 설정이다.**

```csharp
    public RedisTokenStore(IConnectionMultiplexer connection, IOptions<GatewayOptions> options, ILogger<RedisTokenStore> logger)
    {
        _logger = logger;
        _connection = connection;
        _leaseMilliseconds = Math.Clamp(options.Value.AccountLeaseSeconds, 5, 120) * 1000;
        _ticketSigner = new MessageSigner(options.Value.TicketSigningKey);
```
*`GatewayServer/Redis/RedisTokenStore.cs:25-30`*

`AccountLeaseSeconds`(기본 20)를 5~120초로 **잘라 쓴다**(`Math.Clamp`). 설정 실수로 0초가 되면 lease가 즉시 사라져 중복 접속 방어가 꺼지고, 너무 길면 크래시 뒤 사용자가 오래 잠긴다. 범위를 코드가 강제하는 것은 "설정 값도 믿지 않는다"는 이 저장소의 원칙([AGENTS.md](../../AGENTS.md)의 "하드코딩한 설정" 경계)과 같은 방향이다.

**접속 표시.** lease와 같은 20초 TTL로 쓰는 키가 둘 더 있다. 파티 초대처럼 "이 사람이 지금 접속 중인가, 어느 캐릭터인가"를 **다른 Gateway에 붙은 사람**에게도 물을 수 있게 하는 것이다.

```csharp
    public void MarkOnline(int worldId, long accountId, long characterId, string nickName)
    {
        try
        {
            var expiry = TimeSpan.FromMilliseconds(_leaseMilliseconds);
            var database = _connection.GetDatabase();
            database.StringSet(OnlineKeys.Character(worldId, characterId), 1, expiry, flags: CommandFlags.FireAndForget);
            database.StringSet(OnlineKeys.Nickname(worldId, nickName), characterId, expiry, flags: CommandFlags.FireAndForget);
            // 접속 인원을 세는 쪽(대기열)은 TTL 키를 셀 수 없어 정렬 집합을 따로 본다.
            // 점수가 마지막으로 본 시각이라, Gateway 가 죽어도 오래된 점수로 잘려 나간다.
            database.SortedSetAdd(OnlineKeys.WorldOnline(worldId), accountId,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), CommandFlags.FireAndForget);
        }
        catch (RedisException e) { _logger.LogWarning(e, "Online mark failed. CharacterId={CharacterId}", characterId); }
    }
```
*`GatewayServer/Redis/RedisTokenStore.cs:61-75`*

- **`FireAndForget`**: 응답을 기다리지 않는다. 접속 표시는 5초 뒤 다시 쓰이므로 한 번 유실돼도 되고, Redis가 느릴 때 Gateway 스레드가 거기에 매달리지 않게 한다. 반대로 lease 갱신(`Renew`)은 결과가 필요해서 기다린다. **같은 Redis 호출도 "잃어도 되는가"로 방식을 나눈다.**
- **`world-online`(ZSET)을 따로 두는 이유**는 코드 주석이 설명한다. "TTL이 달린 키를 세려면 키 공간을 훑어야 하는데, 그것은 게임 트래픽이 도는 Redis에서 할 일이 아니다." 키가 몇 개인지 알려면 `KEYS`나 `SCAN`으로 전체를 훑어야 한다. 그래서 **세어야 하는 것은 ZSET에** 두고 `ZCARD` 한 번으로 센다. 점수는 "마지막으로 본 시각"이라 죽은 Gateway의 멤버는 오래된 점수로 잘려 나간다.

### 9.3.6 접속 대기열: ZSET 셋과 Lua 하나

월드에는 정원(`WorldCapacity`)이 있다. 정원이 차면 새 사용자는 **줄을 선다.** 이 판정을 LoginServer 여러 대가 같이 해야 한다. 두 대가 "빈자리 하나"를 동시에 보고 각자 사용자를 들여보내면 정원이 한 칸 넘친다. 그래서 대기열 전체가 Lua 하나다.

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

세 ZSET의 역할은 다음과 같다. 점수는 모두 "시각(ms)"이다.

| 키 | 멤버 | 점수 | 뜻 |
| --- | --- | --- | --- |
| `KEYS[1]` `world-online:{월드}` | 접속 중이거나 막 입장이 허락된 계정 | 마지막으로 본 시각 | 정원을 세는 대상. Gateway가 5초마다 점수를 갱신한다 |
| `KEYS[2]` `login-queue:{월드}` | 줄에 선 계정 | 줄 선 시각 | **순번 그 자체.** 점수 순서가 줄 순서다 |
| `KEYS[3]` `login-queue-alive:{월드}` | 줄에 선 계정 | 마지막으로 다시 물어본 시각 | 포기한 사람을 가려낸다. 30초 동안 안 물으면 죽은 것이다 |

줄 순서와 생존 신호를 **다른 ZSET에 나눈 이유**가 중요하다. 순번(`KEYS[2]`)의 점수는 줄 선 시각으로 고정되어야 하는데, 생존 신호는 계속 갱신되어야 한다. 하나로 합치면 갱신할 때마다 줄 순서가 뒤로 밀린다.

스크립트의 흐름은 다음과 같다.

```mermaid
flowchart TD
  A["호출: 이 계정은 입장할 수 있나"] --> B["오래된 항목 청소<br/>접속 중 점수와 생존 신호가 오래된 것"]
  B --> C{"이미 접속 집합에 있나"}
  C -->|"예"| OK["입장 허가 (재호출 흡수)"]
  C -->|"아니오"| D{"접속 수가 정원 미만이고<br/>기다리는 사람이 없나"}
  D -->|"예"| OK2["입장 허가: 접속 집합에 넣는다"]
  D -->|"아니오"| E["줄에 서고 생존 신호를 갱신한다"]
  E --> F{"내 순번이 남은 자리 수보다 앞인가"}
  F -->|"예"| OK3["입장 허가: 줄에서 빼고 접속 집합에 넣는다"]
  F -->|"아니오"| W["대기: 순번 반환"]
```

세부에는 이유가 있다.

- **허가하면 접속 집합(`KEYS[1]`)에 미리 넣는다.** 코드 주석이 이유를 적는다. 티켓을 받고 Gateway에 붙기까지 몇 초가 걸리는데 그 사이를 빈자리로 세면 정원의 몇 배가 한꺼번에 통과한다. 붙지 않으면 점수가 낡아 잘려 나가므로 자리는 저절로 돌아온다. **예약과 TTL**을 한 구조에 묶은 것이다.
- **`online < capacity and waiting == 0`** 이어야 바로 들어간다. 자리가 있어도 **기다리는 사람이 있으면** 새치기를 하지 못하고 줄에 선다. 선착순 공정성이다.
- **`rank < capacity - online`**이면 줄에서 허가한다. 한 번에 여러 자리가 비면 앞 순번 여럿이 같은 호출에서 차례로 허가된다.
- **같은 계정이 다시 물으면 같은 답을 준다**(`ZSCORE`로 이미 접속 집합에 있는지 먼저 본다). 그래서 대기 스트림 뒤에 이어지는 `EnterAsync`가 정원 판정을 한 번 더 부르는데도 문제가 없다.

> **관찰: 정원 2에 계정 4명** (`now`는 호출 시각)
> ```
> account 1 -> 1 0        # 허가
> account 2 -> 1 0        # 허가 (정원 도달)
> account 3 -> 0 1        # 대기 1번
> account 4 -> 0 2        # 대기 2번
> account 3 -> 0 1        # 다시 물어도 같은 순번
> -- account 1이 나간다 (MarkOffline의 ZREM)
> account 4 -> 0 2        # 4는 아직 2번 (3이 앞에 있다)
> account 3 -> 1 0        # 3이 허가됨. 접속 집합 = {2, 3}, 줄 = {4}
> -- 40초 동안 아무도 다시 묻지 않은 뒤 계정 5가 묻는다
> account 5 -> 1 0        # 낡은 항목이 모두 청소되어 5가 바로 허가. 접속 집합 = {5}
> ```
> 마지막 줄이 안전망이다. 모두 죽었거나 포기했다면 줄은 스스로 비워진다. 실제 서비스에서는 접속 중인 계정의 점수를 Gateway가 5초마다 갱신하므로, 이 청소가 **살아 있는 사람을 쫓아내지는 않는다**(30초 안에 갱신되기 때문이다).

**Redis가 안 될 때는 통과시킨다.** `TryAdmitAsync`의 `catch`가 그렇다.

```csharp
    public async Task<QueueAdmission> TryAdmitAsync(int worldId, long accountId, int capacity)
    {
        // 정원을 두지 않은 월드는 줄을 세우지 않는다. 판정 자체가 없으므로 왕복도 없다.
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
    }
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:216-235`*

정원을 셀 수 없을 때 모두를 막으면 Redis 장애가 곧 서비스 정지가 된다. 그래서 **정원 판정은 방어 장치일 뿐**이라며 **fail-open**(열린 채로 실패)을 택했다. 앞의 로그인 세션 확인(fail-closed)과 정반대 선택이고, 둘 다 의도된 것이다. 9.4.2에서 모아서 비교한다. `capacity <= 0`이면 판정 자체를 건너뛴다(정원 없는 월드는 왕복도 없다).

**순서에도 이유가 있다.** `EnterFieldService`는 **티켓을 발급하기 전에** 정원 판정을 한다.

```csharp
        // 정원을 넘겼으면 여기서 줄을 선다. 티켓을 발급하기 <b>전</b>이라야 한다 —
        // 발급하고 나서 막으면 Redis 에 쓰이지 않을 티켓이 남고, 그 계정은 다음 시도에서 중복 로그인으로 걸린다.
        var admission = await _redis.TryAdmitAsync(worldId, accountId, _access.WorldCapacity);
        if (!admission.Admitted)
        {
            return new EnterFieldResult { Result = ErrorCode.LoginQueued, QueuePosition = admission.Position };
        }

        userInfo.CharacterId = charInfo.CharacterId;
        userInfo.NickName = nickName;
        userInfo.WorldId = (Int16)worldId;
        userInfo.FieldChannelNum = (Int16)chosen;
        userInfo.MapId = charInfo.MapId;
        var ticket = Security.CreateAuthToken();
        errorCode = await _redis.IssueFieldTicketAsync(userInfo, ticket);
```
*`LoginServer/Application/Services/EnterFieldService.cs:86-100`*

주석 그대로다. 발급하고 나서 막으면 Redis에는 쓰이지 않을 티켓이 남는다. 그리고 그 계정이 다음 시도에서 이미 티켓(과 접속 중 표시)이 있다고 걸린다. **되돌릴 수 없는 일(티켓 발급)은 실패할 수 있는 검사를 모두 통과한 뒤에** 한다.

대기 중인 클라이언트는 `/EnterFieldQueue` 스트림으로 순번을 받는다. 서버는 1초마다 `RenewQueueStreamAsync`로 스트림 lease(20초)를 갱신하고 `TryAdmitAsync`를 다시 부른다(`EnterFieldQueueController.cs:84-85`). 같은 계정이 스트림을 두 개 열지 못하게 하는 것이 `login-queue-stream:{계정}`이며 `SET NX` + 소유자 확인 갱신·반납이다. 요청 자물쇠, 계정 lease와 **같은 패턴의 세 번째 사용**이다. 클라이언트 쪽에서 본 흐름은 [11장](ch11-session-lifecycle.md)이 다룬다.

### 9.3.7 파티와 인스턴스 자리

둘 다 **여러 프로세스가 같이 보는 상태**라서 Redis에 있다.

**파티.** `PartyStore`의 맨 위 주석이 이유를 말한다. 파티원이 여러 Field와 여러 Gateway에 흩어져 있어 어느 프로세스의 메모리도 주인이 될 수 없고, DB가 아닌 이유는 파티가 초 단위로 만들어졌다 사라지는 휘발성 상태이기 때문이다. 키는 셋이다.

- `party:{파티}`: 파티 본문(JSON, 멤버 목록, 파티장). 24시간.
- `party-of:{월드}:{캐릭터}`: **역색인**. "이 캐릭터가 어느 파티인가". 24시간.
- `party-invite:{월드}:{캐릭터}`: 초대장. 60초. 수락할 때 `GETDEL`로 **한 번만** 읽고 지운다(`TakeInvite`).

두 키(본문과 역색인)를 함께 고쳐야 하므로 쓰기는 Lua다.

```csharp
    // 파티 본문을 쓰고 "이 캐릭터의 파티" 색인을 함께 건다. 이미 다른 파티에 속해 있으면 아무것도 하지 않는다.
    private const string JoinScript = @"
if redis.call('EXISTS', KEYS[2]) == 1 then return 0 end
local raw = redis.call('GET', KEYS[1])
if not raw then return -1 end
if raw ~= ARGV[4] then return -2 end
redis.call('SET', KEYS[1], ARGV[1], 'EX', ARGV[3])
redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3])
return 1";

    // 본문과 색인을 함께 지운다. 남은 사람이 없으면 본문도 지운다.
    private const string LeaveScript = @"
if redis.call('GET', KEYS[2]) ~= ARGV[2] then return 0 end
if redis.call('GET', KEYS[1]) ~= ARGV[4] then return -2 end
redis.call('DEL', KEYS[2])
if ARGV[1] == '' then redis.call('DEL', KEYS[1]) else redis.call('SET', KEYS[1], ARGV[1], 'EX', ARGV[3]) end
return 1";
```
*`GatewayServer/Redis/PartyStore.cs:39-55`*

- **`JoinScript`**: 이 캐릭터가 이미 다른 파티에 있으면(`EXISTS KEYS[2]`) 0을 돌려주고 **아무것도 하지 않는다.** 파티가 없어졌으면(`GET KEYS[1]`이 없음) -1이다. 현재 본문이 호출자가 **읽었던 본문(`ARGV[4]`)과 다르면** -2를 돌려주고 역시 아무것도 쓰지 않는다. 셋 다 통과하면 본문을 새 내용으로 덮고 역색인을 건다. "한 캐릭터는 하나의 파티에만"이라는 불변식이 스크립트의 첫 줄이다.
- **`LeaveScript`**: 역색인이 이 파티를 가리킬 때만(`GET KEYS[2] ~= ARGV[2]`이면 0) 그리고 본문이 읽었던 값 그대로일 때만(`ARGV[4]`, 아니면 -2) 역색인을 지우고, 남은 멤버가 있으면 본문을 갱신하고 없으면 본문도 지운다. 소유자 일치 반납과 같은 모양이다. 이번의 "소유자"는 파티 번호다.

> **관찰**
> ```
> create(leader 11)                     → 1
> join(12)                              → 1
> join(12) 다시                          → 0     # 이미 파티가 있다
> join(없어진 파티)                       → -1
> join(12) 읽은 뒤 본문이 바뀐 상태      → -2    # ARGV[4]가 현재 본문과 다르다
> 키 목록: party:pa1, party-of:1:11, party-of:1:12      party:pa1 의 TTL = 86400
> party-invite SET EX 60 → TTL 60 → GETDEL → "pa1" → GETDEL 다시 → (빈 값)   # 초대장은 한 번만 쓰인다
> ```

`Join` 메서드는 이 숫자를 받아 어떻게 쓰는지 보자.

```csharp
    public PartyStateData Join(string partyId, int worldId, long characterId, string name)
    {
        try
        {
            // 읽은 값이 그대로일 때만 쓴다. 다른 사람이 먼저 들어왔으면(-2) 다시 읽어 그 위에 더한다.
            for (var attempt = 0; attempt < MaxWriteAttempts; attempt++)
            {
                var raw = ReadRaw(partyId);
                var state = raw is null ? null : JsonSerializer.Deserialize<PartyStateData>(raw);
                if (state is null || state.WorldId != worldId || state.Members.Count >= MaxMembers) return null;
                if (state.Members.Any(member => member.CharacterId == characterId)) return state;
                state.Members.Add(new PartyMemberData { CharacterId = characterId, Name = name });

                var result = (long)redis.GetDatabase().ScriptEvaluate(JoinScript,
                    [PartyKey(partyId), MemberKey(worldId, characterId)],
                    [JsonSerializer.Serialize(state), partyId, (long)PartyLifetime.TotalSeconds, raw]);
                if (result == ConflictResult) continue;
                if (result != 1) return null;
                RefreshLifetime(state);
                return state;
            }
            logger.LogWarning("Party join gave up after repeated conflicts. Party={PartyId} Character={CharacterId}", partyId, characterId);
            return null;
        }
        catch (Exception exception) when (exception is RedisException or JsonException)
        {
            logger.LogWarning(exception, "Party join failed. Character={CharacterId}", characterId);
            return null;
        }
    }
```
*`GatewayServer/Redis/PartyStore.cs:142-171`*

`Join`은 본문을 **원문 그대로(`ReadRaw`)** 읽고, 메모리에서 멤버를 추가하고, 새 JSON과 함께 **읽었던 원문을 `ARGV[4]`로** 보낸다. 스크립트가 -2(`ConflictResult`)를 돌려주면 누군가 그 사이에 본문을 바꾼 것이므로 `continue`로 **처음부터 다시 읽고** 다시 더한다. 최대 5번(`MaxWriteAttempts`)까지 시도하고, 그래도 안 되면 경고를 남기고 `null`을 돌려준다. 이런 방식을 **낙관적 동시성 제어**(비교 후 쓰기, CAS)라고 부른다. 자물쇠를 잡지 않고 쓰기 순간에만 "내가 읽은 뒤 바뀌지 않았는가"를 확인한다. 충돌이 드문 자료에서는 자물쇠보다 단순하다. `Leave`도 같은 모양의 반복문이고 `LeaveScript`가 같은 비교를 한다.

> **고친 경위: 두 수락의 갱신 손실.** 예전 `Join`은 본문을 읽어 고친 뒤 통째로 `ARGV[1]`로 보내기만 했고, Lua는 "이 캐릭터에게 이미 파티가 있는가"만 원자적으로 봤다. 두 사람이 거의 동시에 같은 파티의 초대를 수락하면 둘 다 `[파티장]`을 읽고 각자 `[파티장, 자기]`를 썼고, 나중에 쓴 쪽이 이겼다(**lost update**, 갱신 손실). 그러면 먼저 쓴 사람은 "나는 파티에 있다"(역색인)고 믿지만 파티 본문에는 없었다. 지금은 아래 실험처럼 두 번째 쓰기가 -2로 거절된다.

> **관찰: 낡은 본문으로 쓰려는 두 번째 수락** (Redis 7.4.1, `JoinScript`를 소스에서 추출해 직접 실행. C# 코드는 거치지 않았다)
> ```
> 처음 본문                                  {"Members":[11]}
> A가 [11,12]를 쓴다 (ARGV[4] = [11])        → 1
> B가 [11,13]을 쓴다 (ARGV[4] = [11], 낡음)   → -2
> 파티 본문                                  {"Members":[11,12]}
> 역색인                                     party-of:1:11, party-of:1:12      # 13은 없다. 본문과 일치한다
> B가 다시 읽고 [11,12,13]을 쓴다 (ARGV[4] = [11,12]) → 1
> ```
> C# 쪽은 저장소의 통합 검사(`VerifyPartyConcurrentJoinAsync`, `tests/ImplementationChecks/Program.cs:242-262`)가 확인한다. 파티원 3명이 **동시에** 같은 파티에 가입하는 것을 30라운드 반복해 매번 4명이 되는지 본다. 이 검사는 같은 프로세스의 스레드 여럿이 부르는 것이므로 서로 다른 Gateway 프로세스 사이의 충돌을 직접 재현한 것은 아니다. 다만 충돌을 가르는 것은 Redis 안의 Lua이므로 같은 경로를 지난다.

**인스턴스 자리.** 인스턴스 맵(파티 던전)은 채널을 사람이 고르지 않는다. 같은 파티는 같은 자리에, 다른 파티는 빈 자리에 들어가야 하고, 그 판정을 Gateway마다 따로 하면 같은 파티가 갈라진다. 그래서 Redis가 자리를 나눠 준다. 자리를 얻는 것은 `SET NX` 한 명령이다.

```csharp
    public int Acquire(int worldId, int mapId, string owner, long characterId, IReadOnlyList<int> channels)
    {
        try
        {
            var database = redis.GetDatabase();
            var existing = database.StringGet(OwnerKey(worldId, mapId, owner));
            if (existing.HasValue && int.TryParse(existing.ToString(), out var known)
                && database.StringGet(SlotKey(worldId, mapId, known)) == owner)
            {
                Enter(database, worldId, mapId, known, owner, characterId);
                return known;
            }

            foreach (var channelId in channels)
            {
                if (!database.StringSet(SlotKey(worldId, mapId, channelId), owner, SlotLifetime, When.NotExists)) continue;
                database.StringSet(OwnerKey(worldId, mapId, owner), channelId, SlotLifetime);
                Enter(database, worldId, mapId, channelId, owner, characterId);
                return channelId;
            }

            return 0;
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Instance slot acquire failed. Map={MapId} Owner={Owner}", mapId, owner);
            return 0;
        }
    }
```
*`GatewayServer/Redis/InstanceStore.cs:61-89`*

- 먼저 **이 주인(파티 또는 캐릭터)이 이미 쓰던 자리**가 있으면 그 자리를 돌려준다(`OwnerKey`로 찾고, 자리의 주인이 아직 나인지 확인). 그래서 뒤따라온 파티원이 같은 곳에 들어간다.
- 없으면 열린 채널을 차례로 `SET NX`해 본다. 먼저 잡은 쪽이 이긴다. 빈자리가 없으면 0이고, Gateway는 입장을 시작하지도 않는다(10장 `Begin`의 `Full`).
- 자리 안에 있는 캐릭터 집합(`instance-members`)에 이 캐릭터를 넣는다(`Enter`).

**반납은 "마지막 한 명이 나갈 때"** 하며 이것은 Lua다.

```csharp
    private const string ReleaseScript = @"
redis.call('SREM', KEYS[3], ARGV[2])
if redis.call('SCARD', KEYS[3]) > 0 then return 0 end
redis.call('DEL', KEYS[3])
if redis.call('GET', KEYS[1]) == ARGV[1] then
  redis.call('DEL', KEYS[1])
  redis.call('DEL', KEYS[2])
  return 1
end
return 0";
```
*`GatewayServer/Redis/InstanceStore.cs:36-45`*

나가는 사람을 집합에서 빼고(`SREM`), 집합이 비면 집합과 자리와 주인 색인을 지운다. 세 키를 한 번에 다뤄야 하는 이유는 주석 그대로다. 나눠서 하면 "비었다"를 본 뒤 지우기 전에 다른 Gateway가 새 사람을 넣을 수 있다. 자리 값이 **이 주인이 아니면 집합에서 빼기만 하고 자리는 건드리지 않는다**(`GET KEYS[1] == ARGV[1]`). 이번에도 소유자 일치 반납이다.

```mermaid
sequenceDiagram
  autonumber
  participant P1 as 파티원 11
  participant P2 as 파티원 12
  participant G as Gateway
  participant R as Redis
  P1->>G: 인스턴스 입장
  G->>R: SET instance-slot NX (소유자 = 파티)
  R-->>G: OK, 채널 1
  G->>R: SADD instance-members 11
  P2->>G: 뒤따라 입장
  G->>R: GET instance-of (이미 쓰던 자리)
  R-->>G: 채널 1
  G->>R: SADD instance-members 12
  P1->>G: 퇴장
  G->>R: ReleaseScript (집합에서 11 제거, 한 명 남음)
  R-->>G: 0 (자리 유지)
  P2->>G: 퇴장
  G->>R: ReleaseScript (집합이 빔)
  R-->>G: 1 (자리, 집합, 주인 색인 삭제)
```

이 순서는 통합 검사가 실제 Redis로 확인한다(`tests/ImplementationChecks/Program.cs:289-302`). 같은 파티의 두 사람이 같은 자리를 받는가, 한 명이 나가도 자리가 남는가, 마지막 한 명이 나가면 곧바로 풀려 다음 주인이 받는가를 본다.

```csharp
        var first = store.Acquire(worldId, mapId, party, 11, channels);
        var second = store.Acquire(worldId, mapId, party, 12, channels);
        if (first != 1 || second != 1) throw new InvalidOperationException($"같은 주인이 다른 자리를 받았다. {first} != {second}");

        if (store.Release(worldId, mapId, first, party, 11)) throw new InvalidOperationException("아직 한 명이 남아 있는데 자리가 풀렸다.");
        if (redis.GetDatabase().StringGet($"instance-slot:{worldId}:{mapId}:{first}") != party)
            throw new InvalidOperationException("남은 사람이 있는데 자리 주인이 사라졌다.");

        if (!store.Release(worldId, mapId, first, party, 12)) throw new InvalidOperationException("마지막 한 명이 나갔는데 자리가 풀리지 않았다.");
        if (redis.GetDatabase().KeyExists($"instance-slot:{worldId}:{mapId}:{first}"))
            throw new InvalidOperationException("자리를 반납했는데 Redis 키가 남았다.");

        var reused = store.Acquire(worldId, mapId, solo, 77, channels);
        if (reused != first) throw new InvalidOperationException($"풀린 자리를 다음 주인이 받지 못했다. {reused}");
```
*`tests/ImplementationChecks/Program.cs:289-302`*

`InstanceStore` 맨 위 주석에는 이 설계의 **역사**가 있다. 예전에는 자리를 TTL(60초)에만 맡겼고, 그래서 파티가 나온 뒤에도 자리가 한동안 잠겨 있었다. 자리 수가 적은 인스턴스에서는 그것이 곧 "자리 없음"이었다. 지금은 **정상 경로가 즉시 반납하고 TTL(60초)은 Gateway가 죽었을 때의 안전망**이다. 그런데 TTL만으로는 안 되는 이유도 적혀 있다. 세는 방식만 쓰면 Gateway가 죽는 순간 아무도 빼 주지 않아 자리가 영영 잠긴다. 그래서 둘은 서로를 대신하지 못한다.

### 9.3.8 인계 기록과 서비스 등록소

남은 두 가지는 짧다. 둘 다 **TTL이 핵심 자료 구조**다.

**Gateway 인계 기록.** Gateway를 내릴 때(drain) 붙어 있던 입장을 다른 Gateway가 이어받게 하는 기록을 Redis에 남긴다. 12초짜리(`HandoverStore.Lifetime`)이고, 새 Gateway가 **한 번만** 집어 간다.

```csharp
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
*`GatewayServer/Redis/HandoverStore.cs:55-67`*

`StringGetDelete`는 Redis의 `GETDEL`이다. **읽기와 삭제가 한 명령**이므로 두 Gateway가 같은 기록을 동시에 집으면 하나만 값을 받고 다른 하나는 빈 값을 받는다. 스크립트가 필요 없다. 12초는 Field의 입장 lease(15초)보다 **짧아야** 뜻이 있다. 그보다 오래 걸리면 Field가 먼저 캐릭터를 걷어가므로 기록이 남아 있어도 이어받을 것이 없다(코드 주석). 재개와 인계의 전체 흐름은 [11장](ch11-session-lifecycle.md)이다.

**서비스 등록소.** Gateway는 Field의 주소를 설정 파일이 아니라 Redis에서 읽는다. 각 서버가 `service:{월드}:{역할}:{id}`에 자기 정보를 15초 TTL로 쓰고(**심장박동**), 5초마다 다시 쓴다(TTL의 3분의 1, `ServiceHeartbeat`). 죽으면 15초 안에 사라진다.

```csharp
    public void Announce(ServiceRegistration registration)
    {
        if (!registration.IsValid()) throw new InvalidOperationException("Service registration is invalid.");
        var payload = JsonSerializer.Serialize(registration, SerializerOptions);
        var reached = 0;
        foreach (var connection in connections.All)
        {
            try
            {
                var database = connection.GetDatabase();
                database.StringSet(DetailKey(registration.WorldId, registration.Role, registration.ServiceId), payload, Lifetime);
                database.SetAdd(IndexKey(registration.WorldId, registration.Role), registration.ServiceId);
                reached++;
            }
            catch (RedisException exception)
            {
                logger.LogWarning(exception, "Service announce failed on one registry endpoint. Service={ServiceId}", registration.ServiceId);
            }
        }

        // 한 곳도 받지 못했다면 그것은 "등록소가 통째로 없다"는 뜻이라 로그의 무게가 다르다.
        if (reached == 0) logger.LogError("Service announce reached no registry endpoint. Service={ServiceId}", registration.ServiceId);
    }
```
*`SharedDiscovery/ServiceRegistry.cs:42-64`*

이 코드에서 이 저장소가 Redis에 대해 내린 가장 흥미로운 결정이 보인다. **`connections.All`을 돌며 모든 Redis에 쓴다.** 등록소만 **여러 Redis에 이중으로 쓰고, 읽을 때는 모두 읽어 합친다.** 합의 알고리즘 없이 이래도 되는 이유는 `ServiceRegistryConnections`의 주석에 있다. 등록 내용이 작고, 같은 값을 몇 번 써도 결과가 같고(**멱등**), TTL로 스스로 낫기 때문이다. 한쪽이 잠깐 못 받아도 다음 심장박동이 메운다. 이 논리가 **게임 상태 키에는 통하지 않는다**는 점을 9.4.4에서 다시 본다.

색인(`service-index`)에는 TTL이 없으므로 조회할 때 `StringGet`이 값을 못 찾은 항목을 색인에서 걷어낸다(`ServiceRegistry.cs:104-113`). TTL이 없는 구조는 **정리 책임을 조회가 진다.**

---
## 9.4 실패했을 때 일어나는 일

Redis를 쓰는 서버의 품질은 **Redis가 정상일 때가 아니라 비정상일 때** 갈린다. 비정상은 네 가지다. 키가 만료된다(정상 동작의 일부이기도 하다), Redis 호출이 느리거나 실패한다, Redis가 재시작한다, Redis가 한 대뿐이라 죽으면 끝이다.

### 9.4.1 키가 만료되었을 때

TTL은 "서버가 정리하지 못한 것을 시간이 정리해 주는" 장치라서, 만료가 일어나는 것은 사고가 아니라 **설계된 회수 경로**다. 누가 무엇을 얼마 만에 거두는지 모으면 이렇다.

| 사고 | 남는 것 | 거두는 주체 | 시한 | 사용자에게 보이는 것 |
| --- | --- | --- | --- | --- |
| 티켓을 받고 접속하지 않았다 | `field-ticket:{해시}` | TTL | 30초 | 없음 (로그인 서버에서 새 티켓을 받으면 된다) |
| Gateway가 죽었다 | `online-account`, 접속 표시 | TTL | 20초 | "튕겼다가 20초쯤 뒤 다시 들어간다" |
| 로그인 서버가 요청 도중 죽었다 | `http-request:{계정}` | TTL | 30초 | 그 30초 동안 같은 계정의 요청이 `AuthTokenFailSetNx`로 거절된다 |
| 대기 스트림 연결이 끊겼다 | `login-queue-stream:{계정}` | TTL | 20초 | 다시 열면 `QueueStreamBusy`일 수 있다 |
| 줄에 선 채 사라졌다 | `login-queue-alive`의 멤버 | 다음 `AdmitScript` 호출의 청소 | 30초 | 다른 사람의 순번이 앞당겨진다 |
| Gateway가 죽어 인스턴스 자리가 안 풀렸다 | `instance-slot:*` | TTL | 60초 | 그 자리가 60초 동안 "잠겨" 있다 |
| 드레인했는데 아무도 인계받지 않았다 | `gateway-handover:*` | TTL(또는 `Discard`) | 12초 | 재접속은 재개 대신 일반 흐름 |

이 표에서 두 가지를 읽는다.

1. **회수 시한은 "TTL의 길이"로 정해진다.** 20초 lease는 사용자가 최대 20초쯤 잠긴다는 뜻이다. 이 수치를 줄이면 빨리 풀리지만 갱신을 한두 번 놓쳐도 풀리므로 접속자가 끊길 위험이 커진다. 5초 갱신에 20초 lease는 **세 번까지 놓칠 수 있는** 여유다.
2. **멈춘 쪽이 자기 lease를 잃은 것을 스스로 알게 된다.** 앞의 `RenewRouteGroup`(9.3.5)은 `Renew`가 0이면 연결을 닫는다. Gateway가 20초 넘게 멈췄다 돌아오면(GC 정지, VM 일시 정지) 자기 lease가 이미 남에게 넘어갔을 수 있다. 그때 그대로 계속 서비스하면 **유령 접속**이 되므로, 갱신 실패를 곧 "끊는다"로 해석한다. 이것은 아래 약점(`Renew`가 일시 오류까지 같은 취급)의 반대편에 있는 **의도된 성질**이다.

만료의 한계도 있다. **TTL은 "시간이 지나면 풀린다"일 뿐 "죽었다는 증거"가 아니다.** 멈췄다 돌아온 프로세스는 자신의 lease가 만료됐는지 모른 채 쓰기를 계속할 수 있다. 그래서 Redis lease만으로는 "한 명만 쓴다"를 끝까지 보증하지 못하고, 캐릭터 저장 단계에는 **DB의 writer lease와 `OwnerEpoch` 펜싱**이 따로 있다([27장](../part6-concurrency/ch27-single-writer-lease-epoch.md)). Redis의 계정 lease는 **편의를 위한 1차 방어선**, DB는 **정합성의 최종 방어선**이다.

### 9.4.2 Redis 호출이 느리거나 실패할 때: 열 것인가, 닫을 것인가

Redis에 닿지 못할 때 코드는 두 길 중 하나를 고른다. **닫힌 채 실패(fail-closed)**는 "확인할 수 없으니 거절한다"이고, **열린 채 실패(fail-open)**는 "확인할 수 없으니 통과시킨다"다. 이 저장소는 호출마다 의도적으로 갈랐다.

| 경로 | Redis 실패 시 | 선택 | 이유 |
| --- | --- | --- | --- |
| 로그인 세션 저장 | `LoginFailSetAuthToken` | 닫힘 | 세션 없이 로그인을 줄 수 없다 |
| 토큰 확인 | `null` → `AuthTokenMismatch` | 닫힘 | 신원을 확인할 수 없다 |
| 티켓 발급 | `LoginFailSetAuthToken` | 닫힘 | 저장 못 한 티켓을 줄 수 없다 |
| 요청 자물쇠 획득 | `false` → `AuthTokenFailSetNx` | 닫힘 | 직렬화를 보증할 수 없다 |
| Gateway 티켓 소비 | `StoreError` → `TokenLookupFailed`, 연결은 유지 | 닫힘 | 중복 접속을 막을 수 없다. 일시 장애일 수 있어 연결은 끊지 않는다 |
| **정원 판정** (`TryAdmitAsync`) | 통과 | **열림** | 정원은 방어 장치다. 막으면 Redis 장애가 서비스 정지가 된다 |
| **로그인 실패 잠금** (`IsLoginLockedAsync`) | 잠기지 않은 것으로 | **열림** | 잠금은 방어 장치다. 정상 사용자가 전부 못 들어오는 쪽이 더 큰 사고다 |
| lease 반납·접속 표시·인스턴스 반납 | 경고 로그만 | 영향 없음 | TTL이 거둔다. 퇴장 절차를 막지 않는다 |
| lease 갱신 | `false` → 연결 종료 | 닫힘 | 소유를 확인할 수 없다(약점, 9.5절) |

기준을 한 문장으로 줄이면 **"이 호출이 보호하는 것이 정합성·신원이면 닫고, 가용성을 지키는 보조 장치(정원·잠금)면 연다"**다. 로그인 실패 잠금 코드의 주석(`RedisStore.cs`의 "로그인 실패 잠금" 절)과 대기열의 `catch` 주석이 이 판단을 직접 적고 있다.

```mermaid
flowchart TD
  A["Redis 호출이 실패했다"] --> B{"이 호출이 지키는 것은"}
  B -->|"신원 / 소유권 / 정합성"| C["거절한다 (fail-closed)<br/>오류 코드로 구분해 답한다"]
  B -->|"가용성 보조 장치<br/>정원, 실패 잠금"| D["통과시킨다 (fail-open)<br/>오류 로그를 남긴다"]
  B -->|"정리 작업<br/>반납, 접속 표시"| E["로그만 남긴다<br/>TTL이 거둔다"]
```

여기에 **오류의 종류를 구분해 답하는 습관**이 따라붙는다. Gateway는 "티켓이 없다/틀렸다"(`InvalidEnterFieldToken`)와 "Redis에 못 닿았다"(`TokenLookupFailed`)를 구별한다. 구별하지 않으면 Redis 장애가 "사용자가 잘못된 티켓을 냈다"로 위장되어, 장애 조사가 사용자 탓으로 흐른다([10장](ch10-gateway-field-entry.md)).

### 9.4.3 Redis가 재시작했을 때

Redis 프로세스가 죽었다 다시 뜨면 메모리의 키는 사라진다(영속화를 켜지 않았거나 마지막 저장 이후라면). 실제로 해 본 결과는 다음과 같다.

> **관찰: 재시작** (영속화를 끈 개발용 설정 `--save "" --appendonly no`)
> ```
> before dbsize:        2      # online-account:9, login-generation:9
> (shutdown nosave 후 같은 포트로 다시 기동)
> after restart dbsize: 0
> ```

키 종류마다 결과가 다르다. 아래는 **코드에서 도출한 것**이다. 전체 서버를 띄우고 Redis를 재시작해 본 것은 아니다.

| 키 | 재시작 직후 | 복구 방법 |
| --- | --- | --- |
| `login:{계정}`, `login-generation` | 사라짐. 모든 사용자의 다음 HTTP 요청이 `AuthTokenMismatch` | 다시 로그인한다. 자동 복구 없음 |
| `field-ticket:{해시}` | 사라짐. 이미 받은 티켓은 코드 0 | 새 티켓을 받는다 |
| `online-account:{계정}` | 사라짐. 접속 중이던 모든 세션의 다음 `Renew`가 0 → 연결 종료 | 다시 접속한다 |
| `online-character`, `online-nick`, `world-online` | 사라짐 | Gateway가 갱신 주기마다 다시 쓴다(`MarkOnline`). 런북도 "자동 복구된다"고 적는다 |
| `login-queue*` | 줄이 사라진다 | 사용자가 줄을 다시 선다 |
| `party:*`, `party-of:*` | 사라짐 | **복구되지 않는다.** 런북이 "설계상 순간 상태"라고 적는다 |
| `service:*` | 사라짐 | 5초 안에 각 서버의 심장박동이 다시 쓴다 |
| `instance-*` | 사라짐. 안에 있던 파티의 자리 표시가 없어진다 | 나가는 사람의 반납은 무해하게 무시된다. `Refresh`는 `KeyExpire`만 하고 키를 다시 만들지 않으므로 **자리는 되살아나지 않고**, 같은 자리를 다른 주인이 받을 수 있다(그 안에 이미 있는 파티와 겹친다) |

표에서 가장 중요한 줄은 `online-account`다. 재시작하면 **모든 접속자의 lease가 한꺼번에 사라지고**, 다음 5초 주기에 `Renew`가 0을 받아 **접속 중이던 모든 사람의 연결이 닫힌다.** Redis 한 번의 재시작이 전체 접속자의 튕김으로 번지는 구조다. `Renew`가 "키가 없다"와 "Redis 예외"를 구분하지 않는 점(9.5절)과 겹쳐, **Redis가 한 번 흔들리면 곧 접속자가 끊기는** 경로가 열려 있다.

재시작 직후의 **틈**도 살펴보자. lease가 없어진 순간부터 연결이 닫히기까지(최대 5초) 같은 계정이 다른 기기로 로그인해 티켓을 받으면, `online-account`가 비어 있으므로 발급도 소비도 통과한다. 이때 데이터를 지키는 것은 Redis가 아니라 **뒤의 방어선**이다. Field의 입장 등록소가 `_byAccount`/`_byCharacter` 두 색인으로 같은 계정·캐릭터의 두 번째 입장을 `AlreadyAdmitted`로 거절하고([10장 10.3.7](ch10-gateway-field-entry.md#1037-field-안에서-일어나는-일)), 캐릭터 저장은 DB writer lease로 한 곳만 쓴다. 한 겹이 뚫려도 다음 겹이 막는다. 다만 사용자에게는 오류로 보인다.

### 9.4.4 한 대뿐인 Redis의 한계

게임 Redis는 **한 대**다. `docs/production-gap.md`의 1.4절과 운영 런북 9.3절이 이 사실을 숨기지 않는다. 런북의 표현은 "Redis는 이 시스템의 단일 실패 지점이다. 세션·입장 ticket·점검 상태·파티·랭킹·접속 색인·서버 간 메시지 버스가 전부 여기 있다"이다.

그렇다면 두 대로 늘리면 되지 않는가? 이 저장소는 **서비스 등록소에 한해서** 이미 그렇게 했다(9.3.8). 왜 등록소만이고, 계정 lease는 안 되는지를 직접 보았다.

> **관찰: 독립된 두 Redis에 같은 `SET NX`**
> ```
> registry (dual write): A=1 B=1                  # 같은 값을 두 곳에 써도 같다 (멱등)
> gateway-1 SET NX online-account:7 g1 → OK        # Gateway 1은 Redis A에 쓴다
> gateway-2 SET NX online-account:7 g2 → OK        # Gateway 2는 Redis B에 쓴다
> A has: g1       B has: g2                        # 같은 계정, 주인이 둘
> ```
> 등록소는 **같은 값을 여러 곳에 써도 같고 TTL로 스스로 낫기** 때문에 이중 쓰기가 된다. 반면 lease는 "누가 먼저 잡았는가"가 값이다. 서로 모르는 두 Redis에 각각 `SET NX`를 하면 **둘 다 성공해** 주인이 둘이 된다(split-brain). 합의 없이 복제할 수 없는 자료다. `docs/production-gap.md`의 표현("작지도 멱등하지도 않아 같은 방법을 쓸 수 없다")과 같은 이야기다.

상용에서 이 한계를 넘는 방법과 그 대가는 다음과 같다. **이 저장소에는 구현되어 있지 않다.** 인프라 구성의 몫이라는 것이 저장소의 입장이다.

- **Sentinel(복제본 + 자동 장애 전환)**: 주 Redis가 죽으면 복제본이 주가 된다. 그런데 복제가 **비동기**라 마지막 몇 ms의 쓰기를 잃을 수 있다. 장애 전환 직후 "방금 잡은 lease"가 사라져 중복 접속이 한 번 생길 수 있고, 이 틈은 앞에서 본 DB writer lease가 받는다.
- **Redis Cluster(키를 여러 서버에 나눔)**: 여러 키를 건드리는 스크립트는 **모든 키가 같은 해시 슬롯**에 있어야 한다. 소비 스크립트는 `field-ticket:{해시}`, `login-generation:{계정}`, `online-account:{계정}`을 한꺼번에 만지는데 첫 키는 티켓 해시로 만든 이름이라 나머지와 슬롯이 다를 가능성이 높다. 그대로는 Cluster에서 거절된다. 해시 태그(`{계정}`)로 키 이름을 고치고 티켓 키도 계정을 포함하게 바꿔야 하는데, 그러면 티켓 키만 보고 소유자를 알 수 있다는 트레이드오프가 생긴다. 이것은 Redis Cluster의 알려진 규칙에서 따진 것이고, 이 저장소에서 Cluster로 돌려 본 적은 없다.
- **Redis가 죽어도 서비스가 계속되게 하는 방법**은 결국 "어떤 자료가 사라져도 되는가"를 정하는 일이다. 9.2.1의 판단 순서로 돌아가 보면 이 저장소는 로그인 세션·티켓·lease를 "사라져도 다시 만들 수 있다"로 분류했고, 그 대가가 9.4.3의 접속자 튕김이다.

---

## 9.5 이 저장소가 단순화한 것과 못 한 것

이 저장소는 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 이 장의 코드를 읽으며 찾은 약점과 문서와 코드가 다른 곳을 숨기지 않고 적는다. 표의 "확인"은 그 약점을 **어떻게 확인했는가**다. 전체 목록은 [production-gap](../../docs/production-gap.md)에 있다.

| 항목 | 현재 상태 | 확인 | 상용이라면 |
| --- | --- | --- | --- |
| **파티 `Join`·`Leave`의 재시도 한도** | 낡은 본문으로 쓰는 것은 -2로 거절하고 다시 읽는다(비교 후 쓰기). 그래도 5번 연속 충돌하면 포기하고 `null`을 돌려준다. 이 한도에서 실패한 사용자는 수락이 실패한 것으로 보인다(9.3.7) | 단위 수준: 통합 검사의 동시 가입 30라운드(`VerifyPartyConcurrentJoinAsync`)와 `redis-cli`로 `JoinScript`를 직접 실행한 실험. 서로 다른 Gateway 프로세스에서의 동시 수락은 시험하지 않았다 | 멤버 추가를 스크립트 안에서 하면 재시도가 필요 없다. 지금 방식은 충돌이 드문 자료에 맞는 단순한 선택이다 |
| **Redis 값 서명의 남은 한계** | 티켓·운영 명령·채팅/파티 방송에 HMAC 서명을 붙여 Redis에 쓸 수 있는 쪽의 위조는 막았다(9.3.2). 그러나 서명 키가 서비스마다 하나뿐이라 **키를 바꾸는 동안 옛 키와 새 키를 함께 받는 겹침 구간이 없고**, 서명은 만든 이를 보증할 뿐이라 **한 번 유효했던 메시지를 다시 보내는 재생(replay)은 막지 못한다**(티켓은 30초 TTL과 소비 스크립트의 `DEL`이 막는다. 운영 명령과 방송을 다시 보냈을 때의 영향은 따져 보지 않았다). 서명 확인이 소비 스크립트 뒤라서 위조 티켓도 잠깐 계정 lease를 잡는다(10장) | 코드 읽기. 재생·겹침 부재는 구조에서 도출했고 재현하지 않았다 | 키를 `현재,이전` 둘로 받아 확인하고, 메시지에 시각이나 번호를 넣어 재생을 거른다 |
| **`Renew`가 오류와 "소유자 아님"을 구분하지 않음** | `Renew`는 둘 다 `false`이고 호출부(`RenewRouteGroup`)는 곧바로 연결을 닫는다. Redis의 일시 오류 한 번이 접속자 한 명의 종료가 된다(9.3.5, 9.4.3) | 코드 읽기(`RedisTokenStore.cs:51-55`, `FieldAdmissionProcessor.cs:818-823`). 실제 장애를 일으켜 보지는 않았다 | 결과를 세 가지(갱신됨/소유자 아님/오류)로 나누고 오류는 lease 시한 안에서 재시도 |
| **로그인 세션 TTL 고정**(기본 1일, 설정 수명. 로그아웃은 생김) | `login:{계정}`은 만든 때부터 하루가 지나면 사라지고, 활동해도 연장하지 않는다. 연장 코드 `SetChangeUserInfo`는 테스트 대역에만 있고 서버 코드에서 부르지 않는다. 그 함수는 읽기-수정-쓰기라 원자적이지도 않다 | 코드 검색(`grep`): 호출처가 `tests/UnitTests`뿐 | 슬라이딩 만료 또는 갱신 토큰을 따로 두고, 쓰지 않는 함수는 지운다 |
| **키 이름이 두 곳에 따로 적힘** | LoginServer는 `RedisKeyDefs`, Gateway는 `$"online-account:{accountId}"` 같은 문자열을 직접 쓴다. 값을 한쪽만 바꾸면 서버가 서로 키를 찾지 못한다. `RedisKeys.cs` 주석이 경고만 한다 | 코드 대조 | 키 정의를 공유 라이브러리 한 곳에 두고 양쪽이 참조 |
| **같은 스크립트가 여러 곳에** | "내 것이면 지운다"가 `RedisStore.ReleaseIfOwnerScript`와 `RedisTokenStore.ReleaseScript`로 둘이고, 갱신도 둘이다(`RenewIfOwnerScript`와 `RenewScript`) | 코드 대조 | 공유 라이브러리의 스크립트 하나 |
| **`IssueTicketScript`의 안 쓰는 키** | `KEYS[1]`을 받고 쓰지 않는다. 같은 계정에 티켓이 여러 장 동시에 살 수 있다(9.3.2) | 스크립트 읽기, 실험 | 인자를 줄이고, 필요하면 계정당 한 장으로 제한 |
| **인스턴스 자리 획득의 틈** | `Acquire`/`Enter`는 여러 명령으로 나뉘어 있고, `Release` Lua와 겹치면 "자리 키는 지워졌는데 멤버 집합은 새로 생기는" 틈이 이론상 있다 | **추론이다.** 재현하지 않았다. 통합 검사는 순차 경로만 본다 | 획득도 Lua 하나로 |
| **대기열의 시각이 호출자의 시계** | `AdmitScript`의 `now`가 LoginServer·Gateway 각자의 `DateTimeOffset.UtcNow`다. 서버끼리 시계가 어긋나면 "30초 안에 갱신" 판정이 어긋난다. DB의 writer lease는 DB 시각을 쓴다 | 코드 읽기(`RedisStore.cs:202`, `RedisTokenStore.cs:71-72`) | Redis `TIME`을 스크립트 안에서 읽는다(복제 모드 영향을 먼저 확인) |
| **정원 예약 슬롯** | 허가하면 접속 집합에 미리 넣으므로, 티켓을 받고 접속하지 않아도 그 계정이 30초 동안 정원 한 칸을 쥔다 | 스크립트 읽기, 실험(40초 뒤 청소) | 허가 시각을 별도로 두고 짧게 |
| **게임 Redis 한 대, 영속화 설정 없음** | 9.4.3·9.4.4. 저장소에 Redis 서버 설정 파일이 없고 런북은 개발용으로 영속화를 끄라고만 안내한다 | `grep`(설정 파일 없음) | Sentinel 등, 키 이름 해시 태그 정리 |
| **스크립트 자체의 자동 테스트** | 단위 테스트는 `IRedisStore`를 가짜로 바꾼다. 실제 Lua를 도는 검사는 종단 검사의 "같은 티켓을 두 Gateway에 동시에"(`tests/EndToEndChecks/Program.cs:1080-1098`), 대기열 순번 푸시, 인스턴스 자리 통합 검사뿐이다. 소비 스크립트의 코드 5·1·2·3 각각, `AdmitScript`의 경계, 파티 스크립트를 직접 검사하는 테스트는 **찾지 못했다** | `grep`으로 테스트 폴더 검색 | 실제 Redis를 띄운 스크립트 계약 검사 |

### 문서와 코드가 다른 곳

- **[세션 수명](ch11-session-lifecycle.md)의 표**는 "로그인" 줄의 계정 임대 칸을 "Login이 획득"이라고 적는다. 코드에서 LoginServer는 `online-account`를 **읽기만** 한다(`IssueTicketScript`가 `EXISTS`로 확인). `SET NX`로 **잡는 것**은 Gateway의 소비 스크립트다. 표의 다음 줄("티켓/Gateway: Gateway가 소유·갱신")이 맞고, "로그인" 줄은 "획득" 대신 "접속 중인지 확인"이 정확하다.
- **Redis 패턴의 표**는 LoginServer 스크립트를 "기존 owner 확인과 설정"으로 요약한다. `SetLoginScript`는 owner를 확인하지 않고 세션과 세대를 **무조건 덮어쓴다**(새 로그인이 이전 로그인을 대체). owner 확인은 요청 자물쇠·대기 스트림의 반납·갱신 스크립트에 있다.

두 문서는 **의도를 압축한 것**이라 큰 방향은 맞고, 위 두 곳만 코드와 어긋난다. 이 책은 코드를 기준으로 썼다.

숫자(5·15·20·30·60초 등)는 `appsettings.json`과 코드의 **현재 기본값**이다. 이 장에서는 부하를 측정하지 않았고 처리량 숫자를 인용하지도 않았다.

---
## 9.6 직접 해 보기

> **이 절의 관찰 결과에 대해**: 실습 0~6의 출력은 집필 중 **실제로 실행한 값**이다(Redis 7.4.1, Ubuntu 24.04 on WSL2, Windows 11, 2026-10-22). 같은 환경이 아니면 PTTL처럼 시간에 따라 달라지는 값과 경주(race) 실험의 승자 이름은 다르게 나온다. 실습 7만은 전체 서버를 띄워 실행하지 않고 코드와 설정에서 도출한 기대값이며 그렇게 표시했다. 실습 8의 테스트·검사 스크립트는 **실행하지 않았다.**

이 장의 실습은 서버를 띄우지 않아도 된다. **스크립트를 소스에서 그대로 꺼내 `redis-cli`로 직접 실행하는 것**이 핵심이다. 그래서 코드가 바뀌어도 실습이 최신 스크립트를 쓴다.

### 실습 0. 준비

Windows에는 공식 Redis가 없으므로 WSL 안의 Redis를 쓴다([프로젝트 사용 안내](../../docs/usage.md)). **기본 포트 6379는 이미 다른 용도로 쓰이거나 인증을 요구할 수 있으므로** 다른 포트(6391)로 띄운다. 영속화를 끄는 것은 실습 후 흔적이 남지 않게 하려는 것이다. WSL 셸에서 저장소 루트로 이동한다.

```bash
cd /mnt/c/github_edu/HandsOn_CSharp_MMORPG        # 본인 저장소 경로로
redis-server --port 6391 --daemonize yes --save '' --appendonly no
R="redis-cli -p 6391"
$R ping                                           # PONG
```

실제 서버와 함께 쓰려면 `MMORPG_REDIS=127.0.0.1:6391`을 같은 PowerShell 세션에 지정한다(`$env:MMORPG_REDIS = "127.0.0.1:6391"`). 이 실습만 할 때는 필요 없다.

스크립트를 소스에서 파일로 꺼낸다. 한 줄짜리 상수와 여러 줄 `@"..."` 상수를 각각 꺼내는 함수다. 소스 파일의 줄바꿈이 CRLF일 수 있어 `tr -d '\r'`을 붙였다.

```bash
mkdir -p /tmp/lua
ex() { sed -n "s/.*$2 = \"\(.*\)\";\r\?\$/\1/p" "$1" | tr -d '\r'; }
vb() { sed -n "/$2 = @\"/,/\";\r\?\$/p" "$1" | tr -d '\r' | sed "s/.*$2 = @\"//; s/\";\$//"; }
LS=LoginServer/Infrastructure/Redis/RedisStore.cs ; GT=GatewayServer/Redis/RedisTokenStore.cs
ex $LS SetLoginScript   > /tmp/lua/setlogin.lua
ex $LS IssueTicketScript > /tmp/lua/issue.lua
ex $GT ConsumeScript    > /tmp/lua/consume.lua
ex $GT RenewScript      > /tmp/lua/renew.lua
ex $GT ReleaseScript    > /tmp/lua/release.lua
vb $LS AdmitScript      > /tmp/lua/admit.lua
vb GatewayServer/Redis/PartyStore.cs JoinScript > /tmp/lua/partyjoin.lua
wc -c /tmp/lua/*.lua                              # 모두 0보다 커야 한다 (consume.lua는 515바이트)
```

`redis-cli --eval 파일 키1 키2 , 인자1 인자2` 형식이다. **쉼표 앞이 `KEYS`, 뒤가 `ARGV`**이고, 쉼표 양쪽에 공백이 있어야 한다. 이 규칙은 C#의 `ScriptEvaluate(script, keys, values)`와 같다.

### 실습 1. 로그인에서 소비까지 키가 변하는 것을 본다

```bash
$R flushall >/dev/null
H() { printf '%s' "$1" | sha256sum | cut -d' ' -f1; }   # TokenHash와 같다 (SHA-256 소문자 16진수)
HT=$(H TICKET-abc)

# 로그인 (LoginServer의 SetAccountInfo가 하는 일)
$R --eval /tmp/lua/setlogin.lua login:1001 login-generation:1001 , '{"AccountId":1001,"AuthToken":"tok-AAA"}' GEN1 86400
$R keys '*' | sort ; $R ttl login:1001

# 티켓 발급 (EnterField)
$R --eval /tmp/lua/issue.lua login-generation:1001 field-ticket:$HT online-account:1001 , "1001|GEN1|2001|1|1|1|$(printf Hero | base64)" 30
$R ttl field-ticket:$HT ; $R get field-ticket:$HT

# 티켓 소비 (Gateway). ARGV = owner, lease(ms), 요청 계정
$R --eval /tmp/lua/consume.lua field-ticket:$HT login-generation:1001 online-account:1001 , OWNER1 20000 1001
$R keys '*' | sort ; $R pttl online-account:1001 ; $R get online-account:1001
```

**관찰** (실제 실행)

```
1                                  ← 로그인
login-generation:1001
login:1001
86400
1                                  ← 티켓 발급
30
1001|GEN1|2001|1|1|1|SGVybw==
4                                  ← 소비 성공 (코드 4)
1001|GEN1|2001|1|1|1|SGVybw==      ← 티켓 내용이 함께 돌아온다
login-generation:1001              ← 소비 뒤 키 목록: field-ticket은 사라졌고
login:1001
online-account:1001                ← online-account(lease)가 생겼다
19996                              ← PTTL: 20000에서 몇 ms 지난 값
OWNER1
```

**확인할 것**: 소비 전후의 `keys '*'`를 비교한다. `field-ticket:…`이 없어지고 `online-account:1001`이 생겼다. 한 번의 `EVAL`이 두 키를 함께 바꾼 것이다. 이어서 같은 소비 명령을 한 번 더 실행하면 `0`이 나온다.

### 실습 2. 같은 티켓을 열 곳이 동시에 내밀면

두 번째 실험이 이 장의 핵심 장면이다. **먼저 위험한 방식**을 돌리고, 같은 조건에서 **Lua 방식**을 돌린다.

```bash
# (a) GET 후 SET. 읽은 뒤 0.2초 쉬는 것은 앱 코드의 처리 시간을 흉내 낸 것이다
$R del online-account:7 >/dev/null ; rm -f /tmp/win_naive ; touch /tmp/win_naive
for i in $(seq 1 10); do
  ( v=$($R get online-account:7); if [ -z "$v" ]; then sleep 0.2; $R set online-account:7 owner-$i px 20000 >/dev/null; echo owner-$i >> /tmp/win_naive; fi ) &
done; wait
echo "believed they got the lease: $(wc -l < /tmp/win_naive)" ; echo "final owner: $($R get online-account:7)"

# (b) Lua 한 번. 같은 티켓으로 열 번
$R flushall >/dev/null
$R --eval /tmp/lua/setlogin.lua login:8 login-generation:8 , '{"AccountId":8,"AuthToken":"t"}' G 86400 >/dev/null
HT=$(H TK8)
$R --eval /tmp/lua/issue.lua login-generation:8 field-ticket:$HT online-account:8 , "8|G|1|1|1|1|SGVybw==" 30 >/dev/null
rm -f /tmp/win_lua ; touch /tmp/win_lua
for i in $(seq 1 10); do
  ( r=$($R --eval /tmp/lua/consume.lua field-ticket:$HT login-generation:8 online-account:8 , owner-$i 20000 8 | head -1); echo "owner-$i $r" >> /tmp/win_lua ) &
done; wait
awk '{print $2}' /tmp/win_lua | sort | uniq -c ; echo "final owner: $($R get online-account:8)"
```

**관찰** (실제 실행. 승자 이름은 실행마다 다르다)

```
believed they got the lease: 10
final owner: owner-10
      9 0
      1 4
final owner: owner-8
```

**확인할 것**: (a)에서는 열 프로세스 **모두** 성공했다고 믿었다. (b)에서는 정확히 한 프로세스만 `4`를 받았다. (a)의 `sleep 0.2`를 지워도 가끔 두 개 이상이 성공하는지 여러 번 돌려 보자. 틈이 작아질수록 드물게 걸리는데, 그래서 더 위험하다.

### 실습 3. lease가 만료되고 낡은 반납이 무시되는 것

```bash
$R flushall >/dev/null
$R --eval /tmp/lua/setlogin.lua login:5 login-generation:5 , '{"AccountId":5,"AuthToken":"t"}' G5 86400 >/dev/null
for t in TA TB; do $R --eval /tmp/lua/issue.lua login-generation:5 field-ticket:$(H $t) online-account:5 , "5|G5|1|1|1|1|SGVybw==" 30 >/dev/null; done

$R --eval /tmp/lua/consume.lua field-ticket:$(H TA) login-generation:5 online-account:5 , OWN-A 3000 5 | head -1   # lease 3초로 줄여서 본다
$R --eval /tmp/lua/consume.lua field-ticket:$(H TB) login-generation:5 online-account:5 , OWN-B 3000 5 | head -1   # 두 번째 기기
$R exists field-ticket:$(H TB)              # 거절됐는데 티켓은?
sleep 1 ; $R pttl online-account:5
sleep 3 ; $R exists online-account:5
$R --eval /tmp/lua/consume.lua field-ticket:$(H TB) login-generation:5 online-account:5 , OWN-B 3000 5 | head -1
$R --eval /tmp/lua/release.lua online-account:5 , OWN-A          # 낡은 owner의 반납
$R get online-account:5
```

**관찰**: 출력은 9.3.5의 "만료와 낡은 반납" 상자와 같은 순서다(`4`, `3`, `1`, 줄어드는 PTTL, `0`, `4`, `0`, `OWN-B`).

**확인할 것**: 거절된 티켓이 **남아 있다가** 쓸 수 있게 된 것(9.3.4 코드 3의 숨은 의미)과, 낡은 owner의 반납이 `0`을 받는 것. `release.lua` 대신 단순한 `$R del online-account:5`로 바꿔 돌리면 B의 lease가 지워지는 것도 확인해 보자.

### 실습 4. 대기열: 정원 2에 계정 4명

```bash
$R flushall >/dev/null
adm() { N=$(( $(date +%s%3N) + ${2:-0} )); echo -n "account $1 ->"; $R --eval /tmp/lua/admit.lua world-online:1 login-queue:1 login-queue-alive:1 , $N 2 $1 30000 | tr '\n' ' '; echo; }
adm 1; adm 2; adm 3; adm 4; adm 3
$R zrange world-online:1 0 -1 ; $R zrange login-queue:1 0 -1
$R zrem world-online:1 1 ; adm 4 ; adm 3        # 계정 1이 나간 뒤 (MarkOffline의 ZREM)
adm 5 40000                                      # 40초 뒤에 계정 5가 묻는 것을 흉내 낸다 (ARGV의 시각만 앞당긴다)
$R zrange world-online:1 0 -1 ; $R zrange login-queue:1 0 -1
```

**관찰**: 출력은 9.3.6의 상자와 같고, 마지막 `account 5`는 `1 0`(허가), `world-online:1`에는 `5`만 남고 `login-queue:1`은 비어 있다.

**확인할 것**: 반환 값이 `1 0`이면 허가, `0 N`이면 대기 N번이다. 같은 계정이 다시 물어도 같은 순번인 것, 그리고 40초 뒤에 낡은 멤버가 모두 청소되는 것을 확인한다. 이 호출이 **현재 시각을 인자로 받기 때문에** 시간을 흉내 낼 수 있다는 점도 눈여겨보자(9.3.3의 "시각은 호출자가 넘긴다").

### 실습 5. 파티 가입의 비교 후 쓰기

9.3.7의 `JoinScript`가 낡은 본문을 거절하는지 직접 확인한다. 두 사람이 같은 파티 본문을 읽고 각자 쓰는 상황을 손으로 이어 붙인다. 마지막 인자(`ARGV[4]`)가 "내가 읽었던 본문"이다.

```bash
$R flushall >/dev/null
$R set party:pp '{"Members":[11]}' ex 86400 >/dev/null ; $R set party-of:1:11 pp ex 86400 >/dev/null
$R --eval /tmp/lua/partyjoin.lua party:pp party-of:1:12 , '{"Members":[11,12]}' pp 86400 '{"Members":[11]}'    # A의 쓰기
$R --eval /tmp/lua/partyjoin.lua party:pp party-of:1:13 , '{"Members":[11,13]}' pp 86400 '{"Members":[11]}'    # B의 쓰기 (같은 원본을 읽은 뒤)
$R get party:pp ; $R keys 'party-of:*' | sort
$R --eval /tmp/lua/partyjoin.lua party:pp party-of:1:13 , '{"Members":[11,12,13]}' pp 86400 '{"Members":[11,12]}'   # B가 다시 읽은 뒤
```

**관찰**: 집필 중 Redis 7.4.1(WSL)에서 실행한 출력은 `1`, `-2`, 본문 `{"Members":[11,12]}`, 역색인 `party-of:1:11`·`party-of:1:12`, 마지막 줄 `1`이었다.

**확인할 것**: B의 첫 쓰기는 -2로 거절되어 본문과 역색인이 어긋나지 않았다. 스크립트의 어느 줄이 이것을 막는지 찾아보고(`raw ~= ARGV[4]`), 같은 확인을 `LeaveScript`가 어떻게 하는지 비교해 보자. 이 재현도 C# 코드를 거치지 않는다. 예전 스크립트(`ARGV[4]` 검사가 없던 것)로는 같은 순서가 `1`, `1`, 본문 `[11,13]`으로 끝나 12가 사라졌다.

### 실습 6. Redis를 재시작해 본다

```bash
$R flushall >/dev/null
$R set online-account:9 OWN px 20000 >/dev/null ; $R set login-generation:9 G ex 86400 >/dev/null
$R dbsize
$R shutdown nosave
redis-server --port 6391 --daemonize yes --save '' --appendonly no ; sleep 1
$R dbsize
```

**관찰** (실제 실행): `2` 다음에 `0`. 9.4.3 표의 모든 "사라짐"이 이 한 줄이다. 이어서 영속화를 켜고(`--save 60 1`) 같은 일을 해서 값이 남는지도 확인해 보자. 이 경우에도 **마지막 저장 이후의 변경은 잃는다**는 점이 요점이다. 영속화는 이 저장소가 정해 두지 않은 선택이다.

### 실습 7. 전체 서버에서 PTTL을 지켜보기 (코드 도출 기대값)

> 이 실습은 **전체 서버를 띄워 실행하지 않았다.** 기대값은 `appsettings.json`(`FieldRenewIntervalSeconds` 5, `AccountLeaseSeconds` 20)과 코드에서 도출했다.

[프로젝트 사용 안내](../../docs/usage.md)에 따라 서버를 띄우고 TestClient로 로그인해 입장한 뒤(`MMORPG_REDIS`가 실습 0의 주소와 같아야 한다) 다음을 반복해서 본다.

```bash
while true; do $R pttl online-account:1 ; sleep 1; done      # 계정 ID는 본인 계정으로
```

**기대**: 값이 20000 근처에서 줄어들다가 **5초마다 다시 20000 근처로 오른다**(톱니 모양, `ch09-key-lifetimes` 그림의 파란 선). Gateway 프로세스를 강제 종료하면(PID는 `.local-data/server-pids.json`, `Stop-Servers.ps1`은 drain이 반납해 주므로 이 실험에는 맞지 않는다) 톱니가 멈추고 값이 0까지 줄어 키가 사라진다(붉은 점선). `redis-cli -p 6391 keys 'online-*'`와 `zrange world-online:1 0 -1 withscores`로 접속 표시와 점수가 같은 주기로 갱신되는 것도 볼 수 있다.

### 실습 8. 저장소의 검사로 확인하기 (실행하지 않음)

이 두 검사는 **실제 Redis와 서버**를 쓴다. 이 장을 쓰며 실행하지는 않았다.

- `./tools/local/Invoke-EndToEndChecks.ps1`은 이 중 `VerifySingleTicketConsumptionAsync`(`tests/EndToEndChecks/Program.cs:1080-1098`)로 **같은 티켓을 서로 다른 두 Gateway에 동시에** 내밀어 정확히 한쪽만 입장하는지 확인한다. 실습 2(b)를 서버 전체로 확대한 것이다.
- `./tools/local/Invoke-QueuePushCheck.ps1`은 대기열 순번이 서버에서 밀려 오고, 같은 계정의 두 번째 대기 스트림이 `QueueStreamBusy`로 거절되는 것을 본다(9.3.6).

### 도전 과제

- `consume.lua`의 `SET NX`와 `DEL` 순서를 바꿔서(DEL을 먼저) 실습 3을 다시 돌려 보라. 어떤 결과가 틀려지는가? 되돌리기를 잊지 말자(`/tmp/lua`의 복사본이라 저장소에는 영향이 없다).
- 실습 2(a)에서 `GET` 후 `SET` 대신 **`SET ... NX` 한 명령**으로 바꾸면 한 명만 성공하는가? 그렇다면 이 저장소가 계정 lease에 Lua를 쓰는 이유(티켓 확인과 세대 확인을 함께 해야 한다)는 무엇인가?
- `PartyStore.Leave`가 5번 연속 충돌하면 어떻게 되는가? 마지막 한 명이 나가는 경우와 비교해, 사라진 파티를 가리키는 역색인이 남을 수 있는 순서가 있는지 코드를 읽고 따져 보라.

---

## 9.7 정리와 다음 장 연결

- **Redis에는 "짧게 살고, 여러 프로세스가 같이 보고, 사라져도 다시 만들 수 있는" 자료만 둔다.** 소유물은 DB에, 한 프로세스의 상태는 메모리에 둔다. 키 지도(9.2.2)의 거의 모든 키에 TTL이 있다.
- **TTL의 길이는 갱신 주기의 몇 배**로 정한다. 정상 경로는 즉시 반납하고, TTL은 죽은 프로세스의 흔적을 거두는 안전망이다. 둘은 서로를 대신하지 않는다.
- **"읽고 나서 쓰기"는 틈이다.** 검사와 변경 사이에 다른 요청이 끼면 안 될 때만 Lua로 묶는다. 하나의 명령으로 되는 것은 `SET NX`나 `GETDEL`로 충분하다. Lua는 도는 동안 Redis 전체를 세우므로 짧게 쓴다.
- **티켓은 사다리를 모두 통과해야 마지막에 지워진다.** 중간에 실패하면 남고, 30초 TTL이 정리한다.
- **lease는 "소유자 토큰 + TTL + 소유자 일치 갱신·반납"의 세 가지**다. 한 가지라도 빠지면 중복 접속이나 남의 lease 삭제가 생긴다.
- **Redis 장애에는 경로마다 정책이 있다.** 신원·소유권은 닫고, 방어 장치(정원·실패 잠금)는 열고, 정리 작업은 TTL에 맡긴다. 오류의 종류를 구분해 답한다.
- **Redis는 한 대다.** 재시작하면 로그인 세션과 lease가 사라져 접속자가 끊기고, 정합성은 DB writer lease가 최종적으로 지킨다. 해법(Sentinel, Cluster)은 이 저장소에 없고 키 이름 정리 같은 선행 작업이 필요하다.

코드를 읽다 찾은 약점(`Renew`의 오류 구분 없음, 안 쓰는 세션 연장 함수, 두 곳에 적힌 키 이름과 스크립트)과 문서-코드 불일치는 9.5절에 적었다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전망 위에 두고, 기록해 두는 것**이다.

다음 **[10장 Gateway 접속과 Field 입장](ch10-gateway-field-entry.md)**은 이 장에서 만든 티켓을 클라이언트가 Gateway에 내미는 순간에서 시작한다. 이 장에서 본 `ConsumeScript`가 Gateway 안의 어느 스레드에서 도는지, 소비 뒤 Field와 DBWorker를 거쳐 캐릭터가 월드에 서기까지 어떤 단계가 있고 어디서 실패하면 무엇을 되돌리는지를 따라간다. 이 장의 lease와 TTL이 거기서 "붙잡은 것은 반드시 돌려준다"는 규칙으로 이어진다. 끊겼다가 돌아오는 경우와 정상 종료 중 인계는 [11장](ch11-session-lifecycle.md), DB 쪽 writer lease와 펜싱은 [27장](../part6-concurrency/ch27-single-writer-lease-epoch.md), Redis와 DB의 원자성 분업은 [28장](../part6-concurrency/ch28-transaction-idempotency.md)에서 이어진다.

**함께 읽을 문서**: Redis 패턴, [세션 수명](ch11-session-lifecycle.md), [용어집](../appendix/a-glossary.md), [운영 런북 9.3 Redis가 멈췄을 때](../../docs/operations-runbook.md), [production-gap 1.4](../../docs/production-gap.md), [겪은 실패와 교훈](../part7-operations/ch36-failures-vs-production.md).

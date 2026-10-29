# 7장 LoginServer — 계정 생성과 로그인

> 이 장은 사용자가 이메일과 비밀번호를 입력하는 순간에서 시작해, 클라이언트가 **인증 토큰**을 쥐고 **월드 목록**을 받아 드는 순간에서 끝난다. 그 사이에 LoginServer가 무엇을 검사하고, 무엇을 저장하고, 어디서 실패하면 어떤 숫자를 돌려주는지를 코드로 따라간다.

**먼저 알고 오면 좋은 것**: HTTP 요청과 JSON(2장), 서버가 여러 종류로 나뉜다는 것(3장), C#의 `async`/`await`와 의존성 주입(DI)의 기본 개념. Redis의 `SET`·`GET`·TTL을 모르면 9장을 먼저 읽어도 된다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. `POST /CreateAccount`와 `POST /Login` 한 번이 컨트롤러, 서비스, 저장소, MySQL(또는 SQLite)과 Redis를 어떤 순서로 지나가는가.
2. 비밀번호를 왜 SHA-256 한 번이 아니라 PBKDF2로 해시하고, 솔트·반복 횟수·비교 방식이 각각 무엇을 막는가.
3. 실패한 요청이 왜 HTTP 200에 `result` 숫자로 오기도 하고, 400이나 429로 오기도 하는가.
4. 이 저장소가 로그인 구간에서 학습용으로 단순화했거나 아직 못 한 곳, 그리고 코드를 읽다가 찾은 약점은 무엇인가.

---

## 7.1 이 장에서 풀 문제

"로그인"은 아이디와 비밀번호를 비교하는 일처럼 보이지만, 공개된 인터넷에 열린 문 앞에서는 다음 질문이 한꺼번에 풀려야 한다.

- **이 사람이 정말 그 계정의 주인인가?** 비밀번호를 평문으로 저장하면 DB가 새는 순간 모든 계정이 털린다. 그렇다고 아무 해시나 쓰면 유출된 표를 GPU로 훑어 버린다.
- **같은 문을 계속 두드리는 사람은 어떻게 하는가?** 인증 전 경로는 누구나 호출할 수 있다. 비밀번호 해시는 일부러 비싼 연산이라, 막지 않으면 로그인 API 자체가 서버를 눌러 죽이는 통로가 된다.
- **로그인했다는 사실을 어디에 어떻게 기억하는가?** 이후 모든 요청에 비밀번호를 다시 보낼 수는 없다. 대신 서버가 **인증 토큰**을 발급하고 클라이언트가 그것을 들고 다닌다.
- **같은 계정으로 두 번 로그인하면 어떻게 되는가?** 먼저 들어온 쪽의 토큰은 아직 유효한가?
- **점검 중이거나 정지된 계정이거나 너무 낡은 클라이언트는?** 비밀번호가 맞아도 들여보내지 않아야 하는 경우가 있다.
- **무엇이 잘못됐는지를 클라이언트에 어떻게 알리는가?** 화면은 "비밀번호가 틀렸다"와 "업데이트가 필요하다"와 "서버가 점검 중이다"를 다르게 보여 줘야 한다.

앞의 질문들은 각각 한두 줄로 답이 나온다. 어려운 것은 **답들이 서로 얽히는 순서**다. 예를 들어 "잠긴 계정은 비밀번호를 확인하지 않는다"는 규칙은 순서의 문제다. 확인한 뒤에 잠금을 따지면 잠금이 아무 보호도 못 한다. 이 장은 그런 순서가 코드의 어느 줄에서 정해지는지를 보여 준다.

> **앞 장 요약 (1~6장)**: 이 서버는 LoginServer, Gateway, Field, NPC, CharacterInfo, DBWorker로 나뉜다(3장). 클라이언트가 처음 만나는 곳은 **LoginServer의 HTTP API**이고, 게임 패킷은 로그인 뒤 Gateway의 TCP로 간다(3·5장). 패킷은 6바이트 헤더와 MemoryPack 본문이지만(4장), LoginServer는 패킷이 아니라 **JSON over HTTP**를 쓴다. 공통 라이브러리 지도는 6장이다. 이 장은 그 가운데 LoginServer 한 프로세스만 다룬다.

---

## 7.2 큰 그림

### 7.2.1 한눈에 보는 흐름

로그인은 요청 두 개로 이루어진다. 첫째 `POST /Login`이 토큰을 만들고, 둘째 `POST /WorldList`가 그 토큰으로 월드 목록을 받는다. 파란 점이 지금 움직이는 메시지다. 정지해서 봐도 번호 순서대로 읽힌다.

![로그인에서 월드 목록까지 메시지가 움직이는 열 단계](../images/ch07-login-flow.svg)

1. 클라이언트가 이메일, 비밀번호, 클라이언트 버전을 JSON으로 보낸다.
2. LoginServer가 Redis에서 이 이메일이 **잠겨 있는지** 먼저 본다.
3. 잠겨 있지 않으면 Account DB에서 이메일로 계정 행을 찾는다.
4. 행에 든 솔트와 해시를 받아 LoginServer가 같은 방식으로 해시를 계산해 비교한다. 이 계산은 DB가 아니라 LoginServer의 CPU가 한다.
5. 맞으면 25자 인증 토큰을 만들어 Redis에 저장한다. 유효 시간은 1일이다.
6. `result: 0`과 계정 번호와 토큰을 돌려준다.
7. 클라이언트가 계정 번호와 토큰을 담아 `/WorldList`를 부른다.
8. 인증 미들웨어가 Redis에서 저장된 토큰을 찾아 대조하고, 같은 계정의 요청이 겹치지 않게 **요청 락**을 잡는다.
9. Redis가 로그인 때 저장한 `UserInfo`를 돌려준다.
10. 컨트롤러가 월드 목록을 응답한다.

계정 생성은 이보다 단순하다. 비밀번호를 해시해서 `Account` 테이블에 한 행을 넣고 끝난다. 7.3.4에서 따로 그림을 본다.

### 7.2.2 새로 나오는 말

| 말 | 뜻 | 이 장에서 어디에 있나 |
| --- | --- | --- |
| **컨트롤러** | HTTP 요청 한 종류를 받아 서비스를 부르고 응답을 만드는 클래스. 업무 판단은 하지 않는다 | `LoginServer/Api/Controllers/` |
| **DTO** | 요청·응답의 JSON 모양을 그대로 옮긴 클래스. 검증 속성이 붙는다 | `LoginServer/Api/Dto/` |
| **서비스** | 한 유스케이스(로그인, 계정 생성)의 **순서**를 정한다 | `LoginServer/Application/Services/` |
| **포트** | 서비스가 바깥 세계에 바라는 일을 적은 인터페이스(`IAccountRepository` 등) | `LoginServer/Application/Ports/` |
| **저장소(리포지토리)** | 포트의 구현. SQL이나 Redis 명령을 직접 다룬다 | `LoginServer/Infrastructure/` |
| **솔트** | 계정마다 다르게 붙이는 무작위 문자열. 같은 비밀번호도 계정마다 다른 해시가 된다 | `Security.SaltString` |
| **PBKDF2** | 비밀번호용 해시 함수. 같은 계산을 일부러 수십만 번 반복해 느리게 만든다 | `Security.MakeHashingPassWord` |
| **인증 토큰** (`AuthToken`) | 로그인에 성공했다는 증표. Redis에 있는 값과 같아야 통과한다 | Redis `login:{계정}` |
| **로그인 세대** (`LoginGeneration`) | 로그인할 때마다 새로 만드는 값. 이전 로그인이 만든 입장 티켓을 무효로 만든다 | Redis `login-generation:{계정}` |
| **요청 락** | 같은 계정의 HTTP 요청을 한 번에 하나만 처리하게 하는 짧은 Redis 락 | Redis `http-request:{계정}` |
| **result 코드** | 업무 결과를 나타내는 정수. 0이 성공이다 | `ErrorCode` |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. 이 장의 Redis 키는 9장에서 키 지도로 다시 정리한다. 이 장은 **로그인 구간에 필요한 만큼만** 다룬다.

### 7.2.3 계층 구조: 컨트롤러 → 서비스 → 저장소

LoginServer는 ASP.NET Core Web API 프로젝트이고 폴더가 곧 계층이다. 코드를 읽기 전에 이 지도부터 머리에 넣어 두자.

![LoginServer의 Api, Application, Infrastructure, Domain 계층과 바깥 저장소](../images/ch07-layers.svg)

- **Api**는 HTTP를 안다. 요청 JSON을 DTO로 바꾸고, 검증하고, 응답 JSON을 만든다. 업무 규칙은 없다.
- **Application**은 업무의 **순서**를 안다. "버전을 보고, 점검을 보고, 잠금을 보고, 그다음에 비밀번호를 본다"가 여기 있다. 그러나 SQL도 Redis 명령도 모른다. 대신 `IAccountRepository`, `IRedisStore` 같은 **포트**(인터페이스)를 부른다.
- **Infrastructure**는 포트를 구현한다. SQL과 Lua 스크립트가 여기 있다.
- **Domain**은 어디에도 의존하지 않는 규칙과 값이다. 해시 계산(`Security`), 결과 코드(`ErrorCode`), Redis 세션 모양(`UserInfo`)이 있다.

이렇게 나누는 가장 실용적인 이유는 **테스트**다. 서비스는 포트만 알기 때문에 진짜 Redis와 DB 없이 가짜 구현을 끼워 테스트할 수 있다. 7.3.8의 잠금 테스트가 그 예다. 다만 이 구조가 공짜는 아니다. 줄 수가 적은 기능에도 파일이 여럿 생긴다. 프로젝트 원칙(AGENTS.md)의 "단일 사용 코드에는 추상화를 적용하지 않는다"와 긴장이 있는 지점이다. 이 저장소는 포트를 두는 쪽을 택했고, 그 값은 DB·Redis 없이 인증 경로를 시험할 수 있다는 데서 나온다.

### 7.2.4 한 요청이 지나는 파이프라인

ASP.NET Core는 요청을 **미들웨어 사슬**에 통과시킨다. `Program.cs`가 그 순서를 정한다. 아래는 이 서버의 사슬이다. 순서가 곧 규칙이므로 7.3.3과 7.3.10에서 다시 본다.

```mermaid
flowchart LR
  A[요청 도착] --> B[요청 로깅]
  B --> C[라우팅]
  C --> D[인증 미들웨어<br/>CheckAuthenticatedUser]
  D --> E[유입 제한<br/>RateLimiter]
  E --> F[컨트롤러 선택]
  F --> G[모델 바인딩<br/>과 속성 검증]
  G --> H[컨트롤러 → 서비스]
  H --> I[응답 JSON]
```

미들웨어 `D`는 **본문을 읽어** 토큰을 확인한다. `E`가 그 뒤에 있는 이유는 7.3.3에서 설명한다.

---

## 7.3 코드 따라가기

### 7.3.1 조립: `Program.cs`가 계층을 잇는다

계층은 폴더로만 나뉘어 있지 않다. 누가 누구를 쓰는지는 `Program.cs`의 **DI 등록**이 정한다. 서비스가 `IAccountRepository`를 달라고 하면 어떤 클래스를 줄지를 여기서 적는다.

```csharp
    // Infrastructure: 포트 -> 구현체 연결
    builder.Services.AddTransient<IAccountRepository, AccountRepository>();
    builder.Services.AddHttpClient(nameof(CharacterInfoClient), client =>
    {
        client.BaseAddress = new Uri(configuration["CharacterInfo:BaseUrl"] ?? throw new InvalidOperationException("CharacterInfo:BaseUrl is required."));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddSingleton<ICharacterInfoClient, CharacterInfoClient>();
    builder.Services.AddSingleton<IGmClient, GmClient>();
```
*`LoginServer/Program.cs:82-90`*

첫 줄(`AddTransient<IAccountRepository, AccountRepository>`)이 포트와 구현을 잇는 전형적인 모양이다. 수명(lifetime)이 셋으로 갈리는 점을 눈여겨보자.

- **Transient**: 달라고 할 때마다 새로 만든다. `AccountRepository`가 이것이다. 필드가 DB 연결 팩토리·방언·로거뿐이라 만들기 싸다.
- **Scoped**: HTTP 요청 하나에 하나. 아래 서비스들이 이것이다.
- **Singleton**: 프로세스에 하나. 아래의 `RedisStore`가 이것이다.

```csharp
    // Application: 유스케이스 서비스
    builder.Services.AddScoped<LoginService>();
    builder.Services.AddScoped<CreateAccountService>();
    builder.Services.AddScoped<CreateCharacterService>();
    builder.Services.AddScoped<CharacterListService>();
    builder.Services.AddScoped<DeleteCharacterService>();
    builder.Services.AddScoped<EnterFieldService>();
    builder.Services.AddScoped<WorldListService>();
    builder.Services.AddScoped<CharacterCreationDefaultsService>();
    builder.Services.AddScoped<ServiceGate>();
```
*`LoginServer/Program.cs:123-132`*

서비스는 요청마다 새로 만든다(Scoped). 반대로 Redis를 다루는 `RedisStore`를 Singleton으로 두는 것은 사실상 필수다. StackExchange.Redis의 `ConnectionMultiplexer`는 **프로세스에 하나만 만들어 공유하라**고 설계된 객체여서, 요청마다 만들면 연결이 폭증한다. 서비스가 그 연결을 직접 들지 않고 `IRedisStore` 포트 뒤에 둔 덕에 이 수명 차이를 서비스가 몰라도 된다.

이어서 요청이 지나는 사슬이다.

```csharp
    app.UseGameServerRequestLogging();
    app.UseRouting();
    // 엔드포인트별 제한은 라우팅 뒤에서만 메타데이터를 볼 수 있다. 인증을 먼저 끝내야
    // 잘못된 토큰이 정상 사용자의 SSE 동시 접속 슬롯을 소비하지 않는다.
    app.UseMiddleware<CheckAuthenticatedUser>();
    app.UseRateLimiter();
    app.MapControllers();
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();
    app.MapServiceShutdown(shutdownKeys);
```
*`LoginServer/Program.cs:169-178`*

순서가 의미를 갖는다. `UseRouting` 다음에 인증 미들웨어, 그다음 `UseRateLimiter`다. 코드 주석이 이유를 말한다. 엔드포인트별 제한(컨트롤러에 붙은 `[EnableRateLimiting]`)은 라우팅이 끝난 뒤에야 알 수 있고, 인증을 먼저 끝내야 **잘못된 토큰이 정상 사용자의 대기열 스트림 슬롯을 차지하지 못한다**는 것이다. 이 선택의 대가는 7.5절에서 짚는다.

### 7.3.2 컨트롤러는 얇다

계정 생성 컨트롤러 전체다.

```csharp
[ApiController]
[Route("[controller]")]
// 인증 전 경로라 호출한 곳 단위로 분당 횟수를 제한한다.
[EnableRateLimiting(RateLimitPolicies.Auth)]
public class CreateAccountController : ControllerBase
{
    private readonly CreateAccountService _service;

    public CreateAccountController(CreateAccountService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<PkCreateAccountRes> Post(PkCreateAccountReq request)
    {
        var result = await _service.CreateAsync(request.Email, request.Password);
        return new PkCreateAccountRes { Result = result };
    }
}
```
*`LoginServer/Api/Controllers/CreateAccountController.cs:10-29`*

이 클래스에는 `if`가 하나도 없다. 하는 일은 셋이다.

1. `[Route("[controller]")]`가 클래스 이름에서 `Controller`를 뗀 경로(`/CreateAccount`)를 만든다. 그래서 URL을 바꾸려면 클래스 이름을 바꿔야 하고, 클라이언트가 호출하는 경로 문자열(`"CreateAccount"`)과 짝이 맞아야 한다.
2. `[EnableRateLimiting(RateLimitPolicies.Auth)]`가 이 경로에 분당 호출 한도를 건다(7.3.3).
3. `Post`는 DTO에서 값을 꺼내 서비스에 넘기고 결과 코드를 응답 DTO에 담아 돌려준다.

메서드 매개변수 `PkCreateAccountReq request`에는 `[FromBody]`가 없다. `[ApiController]`가 붙은 컨트롤러는 복합 형식 매개변수를 본문에서 바인딩하는 것이 기본이기 때문이다. `request`가 이 메서드에 도착했다는 사실이 이미 **검증을 통과했다**는 뜻이다(7.3.3).

컨트롤러가 얇아야 하는 이유는 업무 규칙이 HTTP에 묶이지 않게 하기 위해서다. 로그인 컨트롤러도 같은 모양이다.

```csharp
    [HttpPost]
    public async Task<PkLoginResponse> Post(PkLoginRequest request)
    {
        var result = await _service.LoginAsync(request.Email, request.Password, request.ClientVersion);
        return new PkLoginResponse
        {
            Result = result.Result,
            AccountId = result.AccountId,
            AuthToken = result.AuthToken,
            ClientUpdateUrl = result.ClientUpdateUrl
        };
    }
```
*`LoginServer/Api/Controllers/LoginController.cs:23-34`*

결과 객체(`LoginResult`)를 응답 DTO(`PkLoginResponse`)로 **복사하는 한 덩어리**가 이 컨트롤러의 유일한 일이다. 두 클래스가 따로 있는 이유는 `Application/Results.cs`의 주석이 말한다. 유스케이스 결과 타입은 API 응답 DTO와 분리되어 있다. 응답 JSON 모양을 바꿀 일이 생겨도 서비스를 건드리지 않는다.

인증이 필요한 경로의 컨트롤러에는 한 가지가 더 있다. 본문의 `AccountId`를 믿지 않는다.

```csharp
        var userInfo = (UserInfo)HttpContext.Items[nameof(UserInfo)];

        var result = await _service.EnterAsync(userInfo.AccountId, request.WorldId, request.ChannelId, request.NickName, userInfo);
```
*`LoginServer/Api/Controllers/EnterFieldController.cs:23-25`*

`HttpContext.Items`의 `UserInfo`는 인증 미들웨어가 Redis에서 찾아 넣어 둔 값이다(7.3.10). 서비스에는 클라이언트가 본문에 적어 보낸 `request.AccountId`가 아니라 **인증된 `userInfo.AccountId`**가 간다. 신뢰하지 않는 입력과 신뢰하는 값이 이 한 줄에서 갈린다. 이 컨트롤러는 입장 티켓을 발급하는 `EnterField`의 것이고 8장과 9장이 다룬다.

### 7.3.3 입력 검증과 유입 제한

#### 속성으로 선언하는 검증

DTO가 검증 규칙을 **선언**한다.

```csharp
public class PkCreateAccountReq
{
    [Required]
    [MinLength(1, ErrorMessage = "EMAIL CANNOT BE EMPTY")]
    [StringLength(50, ErrorMessage = "EMAIL IS TOO LONG")]
    [RegularExpression("^[a-zA-Z0-9_\\.-]+@([a-zA-Z0-9-]+\\.)+[a-zA-Z]{2,6}$", ErrorMessage = "E-mail is not valid")]
    public String Email { get; set; }

    [Required]
    [StringLength(64, MinimumLength = 8, ErrorMessage = "PASSWORD MUST BE 8-64 CHARACTERS")]
    [DataType(DataType.Password)]
    public String Password { get; set; }
}
```
*`LoginServer/Api/Dto/CreateAccountDto.cs:7-19`*

- `[Required]`는 키가 없거나 `null`이면 거절한다.
- `[StringLength(50)]`는 이메일 길이 상한이다. DB 열의 길이 제한(SQLite 스키마의 `CHECK (length(Email) BETWEEN 1 AND 50)`)과 같은 값이다.
- `[RegularExpression]`은 `이름@도메인.최상위` 모양만 통과시킨다.
- 비밀번호는 `StringLength(64, MinimumLength = 8)`, 즉 **8~64자**다.

`[ApiController]`가 붙은 컨트롤러는 모델 바인딩 직후 이 속성들을 자동으로 검사한다. 하나라도 실패하면 **컨트롤러 메서드를 부르지 않고** 400 응답을 낸다. 컨트롤러에 `if (!ModelState.IsValid)`가 없는 이유다.

로그인 요청 DTO는 같은 규칙에 `ClientVersion`이 붙는다.

```csharp
public class PkLoginRequest
{
    [Required]
    [MinLength(1, ErrorMessage = "EMAIL CANNOT BE EMPTY")]
    [StringLength(50, ErrorMessage = "EMAIL IS TOO LONG")]
    [RegularExpression("^[a-zA-Z0-9_\\.-]+@([a-zA-Z0-9-]+\\.)+[a-zA-Z]{2,6}$", ErrorMessage = "E-mail is not valid")]
    public String Email { get; set; }

    [Required]
    [StringLength(64, MinimumLength = 8, ErrorMessage = "PASSWORD MUST BE 8-64 CHARACTERS")]
    [DataType(DataType.Password)]
    public String Password { get; set; }

    /// <summary>클라이언트 빌드 버전. 보내지 않으면 강제 업데이트 검사에서 거절된다.</summary>
    [StringLength(20)]
    public String ClientVersion { get; set; } = String.Empty;
}
```
*`LoginServer/Api/Dto/LoginDto.cs:7-23`*

`ClientVersion`은 `[Required]`가 아니다. 기본값이 빈 문자열이므로 보내지 않아도 400은 아니고, **서비스가** 거절한다(7.3.6). "형식이 틀렸다"와 "업무상 받을 수 없다"를 다른 층이 맡는 예다.

검증 실패는 다음 모양으로 나온다(직접 실행한 결과, 7.6절. `traceId`는 줄였다).

```json
{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.","status":400,"errors":{"Email":["E-mail is not valid"]},"traceId":"00-…"}
```

`result` 필드가 **없다**. 이 응답은 ASP.NET Core가 만든 표준 `ValidationProblemDetails`이고 우리 `ErrorCode`와 무관하다. 클라이언트가 `result`를 기대하고 파싱하면 이 응답에서는 값을 얻지 못한다. 그래서 [HTTP API 문서](../../LoginServer/docs/http-api.md)는 400이면 상태 코드로 구분하라고 안내한다. TestClient는 상태 코드가 2xx가 아니면 `HTTP 400` 같은 문구를 만들어 돌려준다(7.3.14).

두 가지를 덧붙인다.

1. **`[Required]`를 `Int64`에 붙이는 것은 아무 일도 하지 않는다.** `PkWorldListReq.AccountId`처럼 값 형식에는 `null`이 없어서 키가 빠져도 `0`으로 채워져 통과한다. 이 서버는 계정 번호 검증을 모델 검증이 아니라 인증 미들웨어(`accountId > 0`, 7.3.10)에 맡기고 있어 실제 구멍은 아니다. 하지만 속성을 믿고 읽으면 오해하기 쉬운 부분이다.
2. **이메일 정규식은 보수적이다.** 최상위 도메인이 2~6자 영문이어야 하고 `a+b@example.com`처럼 `+`가 든 주소는 통과하지 못한다.

테스트가 비밀번호 경계를 지킨다.

```csharp
    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void PasswordLengthIsEightToSixtyFour(int length, bool valid)
    {
        var request = new PkCreateAccountReq { Email = "valid@example.com", Password = new string('p', length) };
        Assert.Equal(valid, IsValid(request));
        Assert.Equal(valid, IsValid(new PkLoginRequest
        {
            Email = request.Email,
            Password = request.Password,
            ClientVersion = ClientBuild.Version,
        }));
    }
```
*`tests/UnitTests/LoginInputValidationTests.cs:35-50`*

7·8·64·65자 네 경계에서 계정 생성 DTO와 로그인 DTO가 **같은 판정**을 내는지를 한꺼번에 본다. 한쪽만 규칙을 바꿔 둘이 어긋나는 사고를 잡는 값이 있는 테스트다. (이 테스트는 집필 중 실행했다. 7.6절.)

#### 유입 제한

인증 전 경로(`/CreateAccount`, `/Login`)는 누구나 호출할 수 있고, 로그인 한 번에 PBKDF2가 60만 번 돈다(7.3.5). 제한이 없으면 그 호출이 곧 서버 CPU를 태우는 통로다. `Program.cs`가 두 겹의 제한을 둔다.

```csharp
    var authPermitPerMinute = configuration.GetValue("RateLimit:AuthPermitPerMinute", 30);
    var globalPermitPerMinute = configuration.GetValue("RateLimit:GlobalPermitPerMinute", 600);
```
*`LoginServer/Program.cs:148-149`*

- **Auth 정책**: 컨트롤러에 `[EnableRateLimiting("auth")]`가 붙은 경로(계정 생성, 로그인)는 **IP당 분당 30회**다.
- **전역 한도**: 나머지 모든 경로는 IP당 분당 600회다.

제한의 단위는 `ClientKey`, 곧 호출한 IP다. `Program.cs` 맨 아래 주석이 한계를 밝힌다. 프록시 뒤에 두면 모든 요청이 프록시 IP로 보이므로 `X-Forwarded-For`를 신뢰하도록 바꿔야 한다. 또 이 한도는 **프로세스 안에** 있다. LoginServer를 여러 대 두면 한도가 대수만큼 커진다([security.md](../part7-operations/ch34-security-cheat.md)의 알려진 한계 4번은 Gateway 얘기지만 같은 성질이다).

한도를 넘으면 429가 나오고 **본문이 비어 있다.** 이 응답에도 `result`가 없다. 클라이언트는 400과 429를 모두 "HTTP 오류"로 취급해야 한다.

### 7.3.4 계정 생성

컨트롤러를 지나면 서비스다.

```csharp
    public async Task<ErrorCode> CreateAsync(String email, String password)
    {
        // 비ASCII 금지는 예전 해시가 ASCII 인코딩을 쓰던 시절의 임시 방어였다.
        // S01에서 UTF-8 PBKDF2로 바꿨으므로 이제 어떤 문자든 그대로 해싱된다.
        var (errorCode, accountId) = await _accounts.CreateAccountAsync(email, password);
        if (errorCode != ErrorCode.None)
        {
            return errorCode;
        }

        _logger.LogInformation("[CreateAccount] Email: {Email}, AccountId: {AccountId}", email, accountId);
        return ErrorCode.None;
    }
```
*`LoginServer/Application/Services/CreateAccountService.cs:20-32`*

서비스가 하는 일은 저장소를 부르고 결과를 로그로 남기는 것뿐이다. 첫 주석은 **지워진 규칙의 흔적**이다. 예전에는 비ASCII 비밀번호를 거절했는데, 그것은 해시가 ASCII 인코딩을 쓰던 시절의 임시 방어였다(7.3.5). 지금은 그 검사를 지웠다는 사실을 주석으로 남겨, "왜 한글 비밀번호를 허용하는가"를 묻는 사람이 이력을 볼 수 있게 했다.

![계정 생성 요청이 컨트롤러, 서비스, 저장소, DB를 지나는 열 단계](../images/ch07-create-account.svg)

실제 일은 저장소가 한다.

```csharp
    public async Task<(ErrorCode ErrorCode, Int64 AccountId)> CreateAccountAsync(String email, String pw)
    {
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(_dialect.Provider);
            var saltValue = Security.SaltString();
            var hashingPassword = Security.MakeHashingPassWord(saltValue, pw);

            await using var connection = await _connections.OpenAsync("Account");
            using var db = _connections.CreateQueryFactory(connection);
            var accountId = await db.Query("Account").InsertGetIdAsync<Int64>(new
            {
                Email = email,
                SaltValue = saltValue,
                HashedPassword = hashingPassword,
                HashAlgorithm = Security.Algorithm,
                HashParams = Security.HashParams,
                HashVersion = Security.HashVersion
            });

            return (ErrorCode.None, accountId);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[AccountRepository.CreateAccount] Email: {Email}", LogMask.Fingerprint(email));
            return (ErrorCode.CreateAccountFailException, 0);
        }
    }
```
*`LoginServer/Infrastructure/Database/AccountRepository.cs:25-52`*

위에서 아래로 읽는다.

1. `DatabaseWriteGate.EnterAsync`는 **SQLite일 때만** 전역 세마포어를 잡는다. SQLite는 동시에 쓰기를 하나만 허용하기 때문이다. MySQL이나 PostgreSQL에서는 아무 일도 하지 않는 빈 값을 돌려준다. (개발용 SQLite에서는 PBKDF2 계산도 이 락 안에서 일어나므로 계정 생성이 직렬화된다. 상용 DB에서는 해당되지 않는다.)
2. 솔트를 만들고 해시를 계산한다(`Security`, 7.3.5).
3. `InsertGetIdAsync`가 한 행을 넣고 새 `AccountId`를 돌려받는다. 그 자리에 **알고리즘 이름, 반복 횟수, 해시 정책 번호**도 함께 저장한다(7.3.7에서 이 열들이 왜 필요한지 본다).
4. **모든 예외**를 `catch`로 받아 로그를 남기고 `CreateAccountFailException`(6)으로 바꾼다.

4번이 중요한 설계 결정이다. 이 코드는 "이미 있는 이메일"을 따로 확인하지 않는다. 먼저 `SELECT`로 존재를 확인하고 `INSERT`하면 두 요청이 동시에 와서 둘 다 "없다"를 보고 둘 다 넣으려는 틈이 생긴다. 대신 DB의 `Email UNIQUE` 제약에 맡기고, 제약 위반 예외를 결과 코드로 바꾼다. **유일성은 DB가 보증하게 하고 코드는 그 결과를 해석한다**는 원칙이다(28장).

이 선택의 약점은 정직하게 적어 둔다. 중복 이메일과 DB 장애가 **같은 6번**으로 간다. 클라이언트는 "이미 가입된 이메일입니다"와 "서버 오류"를 구분해 보여 줄 수 없다. 코드는 예외를 `LogError`로 남기므로 중복 가입 시도마다 스택 트레이스가 오류 로그에 쌓인다. 직접 실행에서 같은 이메일로 두 번 가입하니 두 번째가 `{"result":6}`이었다(7.6절). 한편 계정 존재 여부를 숨기려면 둘을 같은 코드로 묶는 편이 낫다는 반론도 있어 단순히 결함이라고 할 수는 없다. 로그인 쪽은 이제 없는 이메일도 같은 코드로 답하게 고쳤지만(7.3.7), 가입이 중복 이메일을 알려 주므로 존재 여부는 여기서 여전히 드러난다. [security.md](../part7-operations/ch34-security-cheat.md)의 알려진 한계 6번이 이 맥락을 다룬다.

### 7.3.5 비밀번호를 어떻게 저장하는가: `Security`

#### 왜 SHA-256 한 번이 아닌가

[security.md 2.1](../part7-operations/ch34-security-cheat.md)이 이 저장소의 **예전 코드**를 보여 준다. `SHA256(ASCII(솔트 + 비밀번호))` 한 번이었다. 그 문서가 두 가지 결함을 짚는다.

1. **너무 빠르다.** 비밀번호 해시가 필요로 하는 것은 "빠름"의 반대다. 표가 유출되면 공격자는 GPU로 초당 수십억 개를 훑는다.
2. **`Encoding.ASCII`가 비ASCII 문자를 전부 `?`로 뭉갰다.** `"가나다"`와 `"라마바"`의 해시가 같았다. 한글 비밀번호를 쓴 사용자끼리 서로의 비밀번호로 로그인할 수 있었다는 뜻이다.

지금의 정책은 `Security` 클래스가 모은다. 클래스 머리의 주석은 "해시의 요구사항은 빠름의 반대다"로 시작해 설계 이유를 요약한다.

```csharp
    /// <summary>현재 쓰는 해시 방식. 저장된 값이 이것과 다르면 로그인 성공 시 조용히 다시 저장한다.</summary>
    public const String Algorithm = "pbkdf2-sha256";

    /// <summary>
    /// OWASP Password Storage Cheat Sheet가 PBKDF2-HMAC-SHA256에 권고하는 반복 횟수다(600,000회).
    /// 여기를 올릴 때는 <see cref="HashVersion"/>도 함께 올린다.
    /// </summary>
    public const Int32 Iterations = 600_000;

    /// <summary>해시 정책의 세대. 알고리즘이나 반복 횟수를 바꿀 때마다 올린다. 2는 210,000회였다.</summary>
    public const Int32 HashVersion = 3;

    /// <summary>이 프로젝트가 처음에 쓰던 방식 — 솔트 + SHA-256 1회. 읽기만 하고 새로 쓰지는 않는다.</summary>
    public const String LegacyAlgorithm = "sha256";
    public const Int32 LegacyHashVersion = 1;

    // 출력 32바이트를 16진수로 적으면 64자다. 예전 SHA-256 해시와 자릿수가 같아 저장 열을 넓히지 않아도 된다.
    private const Int32 HashByteLength = 32;

    /// <summary>없는 계정의 로그인에 쓰는 더미 솔트. 결과는 버리고 계산 비용만 맞춘다.</summary>
    public const String AbsentAccountSalt = "absent-account-dummy-salt-for-constant-cost-verification";

    public static String HashParams => $"iterations={Iterations}";
```
*`LoginServer/Domain/Security.cs:20-42`*

- `Algorithm = "pbkdf2-sha256"`: 알고리즘의 **이름**을 상수로 적는다. 행마다 저장되므로(7.3.4) 나중에 알고리즘을 바꿔도 옛 행이 무엇으로 만들어졌는지 알 수 있다.
- `Iterations = 600_000`: **반복 횟수**, 곧 비용이다(OWASP 권고값). PBKDF2는 같은 해시 계산을 이만큼 되풀이한다. 정직한 사용자는 로그인에 한 번 치르지만 공격자는 후보마다 치른다.
- `HashVersion = 3`: 정책의 **세대**. 알고리즘이나 반복 횟수를 바꿀 때마다 올린다(2는 210,000회였다).
- 출력은 32바이트이고 16진수로 적으면 64자다. 옛 SHA-256 해시와 자릿수가 같아 DB 열(`CHAR(64)`)을 넓힐 필요가 없었다.

한 가지 정직하게 적을 것이 있다. 이 코드는 처음에 210,000회를 "OWASP 권고(2023) 하한"이라고 적었다. OWASP Password Storage Cheat Sheet를 직접 대조하니 **PBKDF2-HMAC-SHA256의 권고는 600,000회**이고(HMAC-SHA512는 220,000회, HMAC-SHA1은 1,400,000회이며 신규 시스템에는 권하지 않는다), 21만 회 안팎은 SHA-512 쪽 수치였다. 알고리즘이 SHA-256이므로 주석의 근거와 실제 값이 어긋나 있었다. 그래서 `Iterations`를 600,000으로, `HashVersion`을 3으로 올리고 주석을 원문 근거로 고쳤다. 이미 가입한 버전 2 계정이 깨지지 않도록 `VerifyAccount`는 행의 `HashParams`에서 반복 횟수를 읽어 그 횟수로 확인하고(`ParseIterations`), 맞으면 현재 정책으로 다시 저장한다(7.3.7). 로그인 한 번의 계산이 약 3배가 되므로 인증 전 유입 제한(7.3.3)과 잠금 선검사(7.3.6)의 몫이 더 커졌다. 실제 배포 전에는 목표 하드웨어에서 로그인 지연과 서버 CPU를 함께 재야 한다.

실제 계산은 한 식이다.

```csharp
    public static String MakeHashingPassWord(String saltValue, String pw, Int32 iterations = Iterations)
        => Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(pw), Encoding.UTF8.GetBytes(saltValue), iterations, HashAlgorithmName.SHA256, HashByteLength))
            .ToLowerInvariant();
```
*`LoginServer/Domain/Security.cs:44-47`*

`Rfc2898DeriveBytes.Pbkdf2`는 .NET의 표준 PBKDF2다. 비밀번호와 솔트를 **UTF-8**로 바이트로 바꿔(옛 ASCII의 결함을 고쳤다), SHA-256 기반 HMAC을 `iterations`번(기본 60만 번) 되풀이한다. 반복 횟수는 인자로 받아, 옛 행을 자기 횟수로 확인할 수 있다. 테스트가 옛 결함의 재발을 막는다.

```csharp
    [Fact]
    public void 비ASCII_비밀번호가_서로_다른_해시를_만든다()
    {
        // 예전 방식은 ASCII 인코딩이라 비ASCII 문자가 전부 '?'로 뭉개져 두 값이 같아졌다.
        var salt = Security.SaltString();

        Assert.NotEqual(Security.MakeHashingPassWord(salt, "가나다"), Security.MakeHashingPassWord(salt, "라마바"));
        Assert.Equal(Security.MakeLegacyHashingPassWord(salt, "가나다"), Security.MakeLegacyHashingPassWord(salt, "라마바"));
    }
```
*`tests/UnitTests/PasswordHashTests.cs:11-19`*

두 번째 단언이 흥미롭다. 옛 방식으로 만든 `"가나다"`와 `"라마바"`의 해시가 **같다**는 사실을 일부러 단언한다. 새 방식이 다르다는 단언만 있으면 "옛 방식이 정말로 결함이었는가"가 코드로 남지 않는다. 결함 재현이 테스트에 박혀 있어 다음 사람이 이유를 묻지 않아도 된다.

**솔트**는 계정마다 다른 64자 무작위 문자열이다. 같은 비밀번호를 쓰는 두 사용자의 해시가 달라지고, 공격자가 흔한 비밀번호의 해시를 미리 계산해 둔 표(레인보 테이블)를 쓸 수 없다. 솔트는 비밀이 아니고 해시 옆 같은 행에 저장된다.

#### 토큰과 솔트를 어떻게 무작위로 만드는가

솔트와 인증 토큰은 같은 함수가 만든다.

```csharp
    private static String RandomString(Int32 length)
    {
        var alphabet = AllowableCharacters.Length;
        var limit = Byte.MaxValue - (Byte.MaxValue + 1) % alphabet;
        var result = new Char[length];
        var buffer = new Byte[length];
        var filled = 0;
        while (filled < length)
        {
            RandomNumberGenerator.Fill(buffer);
            foreach (var value in buffer.Where(value => value <= limit))
            {
                result[filled++] = AllowableCharacters[value % alphabet];
                if (filled == length) break;
            }
        }
        return new String(result);
    }
```
*`LoginServer/Domain/Security.cs:83-100`*

문자는 `a-z0-9` 36개다. 무작위 바이트(0~255)를 36으로 나눈 나머지로 문자를 고르면 안 된다. 256은 36으로 나누어떨어지지 않아서(256 = 36×7 + 4) 앞쪽 네 글자가 다른 글자보다 약 14% 더 자주 나온다. 그래서 `limit`(251) 이하의 바이트만 쓰고 나머지는 버려 다시 뽑는다. 이 편향은 이전 코드에 실제로 있던 결함이고, `PasswordHashTests`가 4,000개 토큰의 문자 분포를 검사해 회귀를 막는다(security.md 2.4).

토큰은 25자이므로 36²⁵ ≈ 2¹²⁹ 가지다. 난수원은 `RandomNumberGenerator`(암호학적 난수)라서 예측할 수 없다. 토큰과 솔트에 `System.Random`을 쓰지 않는 것이 기본 규칙이다.

#### 비교는 왜 따로 함수인가

```csharp
    public static Boolean HashesEqual(String left, String right)
        => CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(left ?? String.Empty), Encoding.UTF8.GetBytes(right ?? String.Empty));
```
*`LoginServer/Domain/Security.cs:71-73`*

문자열 `==`은 다른 글자가 처음 나오는 순간 끝난다. 그 시간 차이를 재서 해시를 한 글자씩 알아내는 공격이 이론상 가능하다. `FixedTimeEquals`는 내용과 무관하게 같은 시간이 걸린다. 해시 비교에 이것을 쓰는 것은 상용 기본이다. 다만 이 서버에도 상수 시간이 아닌 비교가 한 곳 있다. 7.3.10에서 인증 토큰을 `!=`로 비교하는 것을 본다.

#### 비용: 60만 번은 얼마나 드는가

비용의 감각을 위해 직접 재 보았다(7.6절). 같은 PC의 Debug 빌드에서 **없는 이메일**(PBKDF2를 안 돌린다)과 **틀린 비밀번호**(돌린다)로 5번씩 로그인했더니 curl이 잰 전체 응답 시간이 0.209~0.225초와 0.233~0.240초였다. 차이는 20ms 안팎이다. 요청 고정 비용이 대부분이라 이것은 감각용이지 성능 기준이 아니다. 읽을 수 있는 것은 둘이다. 정직한 사용자에게 20ms는 안 보이지만, 공격자는 요청마다 서버 CPU를 그만큼 쓰게 만들 수 있으므로 7.3.3의 유입 제한이 필수다.

이 차이에는 부작용이 있었다(아래는 위 측정 당시, 고치기 전 코드의 이야기다). 이메일이 없는 쪽이 항상 조금 빨라 응답 시간으로 계정 존재 여부를 짐작할 수 있었다. 지금은 없는 이메일도 더미 솔트로 같은 PBKDF2를 한 번 돌리고 틀린 비밀번호와 같은 코드(8)로 답하므로 코드와 시간 양쪽의 구분이 사라졌다(7.3.7). 남은 틈은 계정 생성 API가 중복 이메일을 알려 주는 것이다(security.md 알려진 한계 6번, 7.5절).

### 7.3.6 로그인: 순서가 곧 규칙인 사다리

이제 이 장의 중심이다. `LoginService.LoginAsync`는 "로그인해도 되는가"를 위에서 아래로 한 칸씩 확인하는 **사다리**다. 어느 칸에서든 걸리면 거기서 응답이 나가고 아래 칸은 실행되지 않는다. 그림으로 먼저 본다.

```mermaid
flowchart TD
  A[POST /Login] --> B{클라이언트 버전이<br/>최소 버전 이상인가}
  B -->|아니오| X[거절 응답<br/>result 코드]
  B -->|예| C{점검 중이고<br/>화이트리스트가 비었나}
  C -->|예| X
  C -->|아니오| D{이 이메일이<br/>잠겨 있나}
  D -->|예| X
  D -->|아니오| E{계정이 있고<br/>비밀번호가 맞나}
  E -->|아니오: 실패를 센다| X
  E -->|예: 실패 기록 삭제| F{점검 화이트리스트와<br/>제재를 통과하나}
  F -->|아니오| X
  F -->|예| G[토큰 생성 후<br/>Redis 저장]
  G --> H[result 0 + 토큰]
```

각 칸을 코드로 본다. 첫째, 비밀번호를 보기도 전에 걸러지는 세 칸이다.

```csharp
        // 버전이 낮은 클라이언트는 계정을 확인하기도 전에 돌려보낸다.
        // 자료가 바뀐 뒤의 옛 클라이언트를 들여보내면 화면이 틀린 채로 놀게 되고, 그 사실을 아무도 모른다.
        if (!_access.AcceptsClientVersion(clientVersion))
        {
            _logger.LogInformation("[Login] outdated client rejected. Version={ClientVersion} Minimum={Minimum}",
                clientVersion, _access.MinimumClientVersion);
            return new LoginResult { Result = ErrorCode.ClientUpdateRequired, ClientUpdateUrl = _access.ClientUpdateUrl };
        }

        // 화이트리스트 없는 점검이면 계정을 확인할 이유가 없다. 여기서 막으면 PBKDF2도 돌지 않는다.
        var maintenance = await _gate.CheckBeforeIdentityAsync();
        if (maintenance != ErrorCode.None) return new LoginResult { Result = maintenance };

        // 잠긴 계정은 해시 계산조차 하지 않는다. PBKDF2 60만 회는 일부러 비싼 연산이라
        // 그것을 계속 돌리게 두면 잠금이 오히려 자원 소모 통로가 된다.
        if (await _redis.IsLoginLockedAsync(email))
        {
            _logger.LogWarning("[Login] locked account attempted. Email: {Email}", LogMask.Fingerprint(email));
            return new LoginResult { Result = ErrorCode.LoginFailLocked };
        }
```
*`LoginServer/Application/Services/LoginService.cs:29-48`*

**1칸: 버전.** 낡은 클라이언트는 계정을 확인하기도 전에 돌려보낸다. 주석이 이유를 말한다. 자료(기획 데이터)가 바뀐 뒤에 옛 클라이언트를 들여보내면 화면이 틀린 채로 놀게 되고 그 사실을 아무도 모른다. 판정은 `ClientAccessOptions`가 한다.

```csharp
    public bool AcceptsClientVersion(string clientVersion)
    {
        if (string.IsNullOrWhiteSpace(MinimumClientVersion)) return true;
        if (!Version.TryParse(MinimumClientVersion, out var minimum)) return true;
        // 버전을 못 읽으면 거절한다. 보내지 않는 클라이언트는 검사를 켜기 전의 빌드이므로 업데이트 대상이 맞다.
        return Version.TryParse(clientVersion, out var actual) && actual >= minimum;
    }
```
*`LoginServer/Application/ClientAccessOptions.cs:34-40`*

세 줄의 정책이 읽힌다. 기준이 비어 있으면 검사하지 않고, 서버의 기준 자체가 해석되지 않으면(설정 오류) 통과시키고, 클라이언트가 보낸 버전을 해석하지 못하면 거절한다. **서버 설정 실수로 전원을 막지는 않되, 확인할 수 없는 클라이언트는 막는다**는 뜻이다. 이 값(`ClientAccess:MinimumClientVersion`)은 `appsettings.json`에서 `1.3.1`이고, 클라이언트 빌드의 `ClientBuild.Version`도 `1.3.1`이다. 서버를 재배포하지 않고 이 값만 바꿔도 강제 업데이트가 켜지도록 설정으로 뺀 것이다.

**2칸: 점검.** 그다음 `ServiceGate`의 `CheckBeforeIdentityAsync`다. 점검 모드이고 화이트리스트가 비어 있으면 누구도 못 들어오므로 계정을 확인할 이유가 없다. 이 칸에서 막으면 PBKDF2도 돌지 않는다.

**3칸: 잠금.** 이 이메일이 잠겨 있으면 해시 계산조차 하지 않는다. 주석이 핵심을 말한다. PBKDF2 60만 회는 일부러 비싼 연산이므로 잠긴 계정에 계속 돌리게 두면 **잠금이 오히려 자원 소모 통로가 된다.** 순서의 문제라는 말이 바로 이것이다. 비밀번호 확인을 먼저 하고 잠금을 따지면 잠금은 공격자의 CPU 소모를 줄여 주지 못한다. 이 순서를 지키는지는 7.3.8의 테스트가 확인한다.

둘째, 실제 인증이다.

```csharp
        var (errorCode, accountId) = await _accounts.VerifyAccount(email, password);
        if (errorCode != ErrorCode.None)
        {
            var locked = await _redis.RecordLoginFailureAsync(email);
            return new LoginResult { Result = locked ? ErrorCode.LoginFailLocked : errorCode };
        }

        await _redis.ClearLoginFailuresAsync(email);
```
*`LoginServer/Application/Services/LoginService.cs:50-57`*

저장소가 `(오류 코드, 계정 번호)` 튜플을 돌려준다. 실패하면 **그 실패를 Redis에 센다**. 이 호출이 "이번 실패로 잠겼는가"를 알려 주면 응답 코드를 잠금(31)으로 바꾼다. 마지막 실패를 한 요청 안에서 곧바로 잠금 응답으로 만드는 처리다. 성공하면 쌓인 실패 기록을 지운다.

셋째, 계정을 안 뒤에만 판정할 수 있는 것들과 토큰 발급이다.

```csharp
        // 계정을 알아낸 뒤에야 점검 화이트리스트와 제재를 판정할 수 있다.
        var gate = await _gate.CheckAsync(accountId);
        if (gate != ErrorCode.None)
        {
            _logger.LogInformation("[Login] blocked. AccountId: {AccountId} Reason: {Reason}", accountId, gate);
            return new LoginResult { Result = gate };
        }

        var authToken = Security.CreateAuthToken();

        errorCode = await _redis.SetAccountInfo(accountId, authToken);
        if (errorCode != ErrorCode.None)
        {
            return new LoginResult { Result = errorCode };
        }

        _logger.LogInformation("[Login] Email: {Email}, AccountId: {AccountId}", LogMask.Fingerprint(email), accountId);

        return new LoginResult { Result = ErrorCode.None, AccountId = accountId, AuthToken = authToken };
```
*`LoginServer/Application/Services/LoginService.cs:59-77`*

**점검 화이트리스트와 제재**는 계정 번호가 있어야 판정할 수 있어 비밀번호 뒤에 온다. `ServiceGate`가 두 가지를 한곳에서 판정하고 로그인과 입장(`EnterFieldService`)이 같은 규칙을 쓴다.

```csharp
    public async Task<ErrorCode> CheckBeforeIdentityAsync()
    {
        var maintenance = await _ops.GetMaintenanceAsync();
        return maintenance.Enabled && maintenance.AllowedAccountIds.Count == 0 ? ErrorCode.ServerMaintenance : ErrorCode.None;
    }

    public async Task<ErrorCode> CheckAsync(Int64 accountId)
    {
        var maintenance = await _ops.GetMaintenanceAsync();
        if (!maintenance.Allows(accountId)) return ErrorCode.ServerMaintenance;

        var sanction = await _sanctions.FindAsync(accountId);
        return sanction is not null && sanction.IsActive(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            ? ErrorCode.AccountSanctioned : ErrorCode.None;
    }
```
*`LoginServer/Application/Services/ServiceGate.cs:27-41`*

클래스 주석이 한 곳에 둔 이유를 말한다. 로그인만 막으면 점검 직전에 로그인해 둔 클라이언트가 그대로 들어오고, 입장만 막으면 정지된 계정이 캐릭터 목록까지는 계속 본다. 판정이 두 군데에 있으면 어긋난다. 점검 상태는 Redis에서 읽되 1초 캐시를 두고(`OpsRedisStore`), **Redis가 죽으면 점검이 아닌 것으로 본다.** 주석이 이유를 적었다. 점검 상태를 모른다고 "점검 중"으로 답하면 장애가 서비스 정지로 번진다.

사다리의 마지막 두 칸(토큰 생성과 저장)은 7.3.9에서 본다. 정리하면 순서는 이렇다.

| 칸 | 확인 | 걸리면 | 왜 이 자리인가 |
| ---: | --- | --- | --- |
| 1 | 클라이언트 버전 | 35 | 계정을 보기 전에도 판정 가능. 가장 싸다 |
| 2 | 점검(화이트리스트 없음) | 32 | 아무도 못 들어오면 계정을 볼 이유가 없다 |
| 3 | 로그인 잠금 | 31 | 비싼 해시 계산 전에 막는다 |
| 4 | 계정·비밀번호 | 8, 9 (또는 31). 7은 폐기 | 가장 비싼 칸 |
| 5 | 화이트리스트·제재 | 32, 33 | 계정 번호가 있어야 판정된다 |
| 6 | 토큰 저장 | 10 | 마지막. 실패하면 로그인 성공이라 말할 수 없다 |

**싼 검사는 위로, 비싼 검사는 아래로, 그리고 정보가 필요한 검사는 정보가 생긴 뒤로.** 이 원칙은 로그인뿐 아니라 어느 요청 처리에서나 쓴다.

### 7.3.7 비밀번호 확인과 해시의 점진 이전

`VerifyAccount`가 4칸의 실제 일이다.

```csharp
    public async Task<(ErrorCode ErrorCode, Int64 AccountId)> VerifyAccount(String email, String pw)
    {
        try
        {
            await using var connection = await _connections.OpenAsync("Account");
            using var db = _connections.CreateQueryFactory(connection);
            var account = await db.Query("Account")
                .Where("Email", email)
                .Select("AccountId", "HashedPassword", "SaltValue", "HashAlgorithm", "HashParams", "HashVersion")
                .FirstOrDefaultAsync<Account>();

            if (account is null)
            {
                // 없는 계정도 있는 계정과 같은 PBKDF2 비용을 치르고 같은 코드(비밀번호 불일치)로 답한다.
                // 코드나 응답 시간으로 가입 여부를 알아내지 못하게 하기 위해서다.
                Security.MakeHashingPassWord(Security.AbsentAccountSalt, pw);
                _logger.LogWarning("[AccountRepository.VerifyAccount] user not exist. Email: {Email}", LogMask.Fingerprint(email));
                return (ErrorCode.LoginFailPwNotMatch, 0);
            }

            // 저장된 행이 말하는 방식으로 확인한다. 예전 계정은 예전 방식으로 맞춰 보고,
            // 맞으면 그 자리에서 새 방식으로 다시 저장한다 — 사용자에게 재가입을 요구하지 않는다.
            var legacy = account.HashVersion <= Security.LegacyHashVersion;
            var storedIterations = Security.ParseIterations(account.HashParams);
            if (!legacy && storedIterations == 0)
            {
                _logger.LogError("[AccountRepository.VerifyAccount] unreadable HashParams. AccountId: {AccountId}", account.AccountId);
                return (ErrorCode.LoginFailPwNotMatch, 0);
            }
            var candidate = legacy
                ? Security.MakeLegacyHashingPassWord(account.SaltValue, pw)
                : Security.MakeHashingPassWord(account.SaltValue, pw, storedIterations);

            if (!Security.HashesEqual(account.HashedPassword, candidate))
            {
                _logger.LogWarning("[AccountRepository.VerifyAccount] pw not match. Email: {Email}", LogMask.Fingerprint(email));
                return (ErrorCode.LoginFailPwNotMatch, 0);
            }

            // 예전 방식이거나 현재 정책보다 반복 횟수가 적은 해시는 이 로그인에서 새 정책으로 다시 저장한다.
            if (legacy || storedIterations < Security.Iterations) await UpgradeHashAsync(email, pw);
            return (ErrorCode.None, account.AccountId);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[AccountRepository.VerifyAccount] Email: {Email}", LogMask.Fingerprint(email));
            return (ErrorCode.LoginFailException, 0);
        }
    }
```
*`LoginServer/Infrastructure/Database/AccountRepository.cs:54-102`*

흐름은 이렇다.

1. 이메일로 행을 찾는다. 없으면 더미 솔트로 PBKDF2를 한 번 돌리고(`Security.AbsentAccountSalt`, 결과는 버린다) 8번(`LoginFailPwNotMatch`)을 돌려준다. 있는 이메일의 틀린 비밀번호와 코드도 계산 비용도 같아서, 응답으로는 가입 여부를 알 수 없다. 7번(`LoginFailUserNotExist`)은 번호만 남기고 더는 내려가지 않는다.
2. 행의 `HashVersion`이 1이면(`legacy`) **옛 방식으로**, 아니면 행의 `HashParams`(`iterations=...`)가 말하는 **그 행의 반복 횟수**로 후보 해시를 계산한다. 어느 방식으로 저장됐는지를 행이 직접 말해 준다. `HashParams`를 읽지 못하면 확인하지 않고 8번이다.
3. `HashesEqual`(상수 시간 비교)로 맞춰 본다. 틀리면 8번(`LoginFailPwNotMatch`)이다.
4. 옛 방식이거나 행의 반복 횟수가 현재 정책보다 적은 해시가 맞았다면 `UpgradeHashAsync`로 현재 정책(60만 회, 버전 3)으로 **다시 저장한다.**
5. 전체가 `try/catch`에 싸여 있어 DB 예외는 9번(`LoginFailException`)이 된다.

이전 방식이 흥미롭다. 이 저장소는 SHA-256 한 번에서 PBKDF2로 해시 정책을 바꿨다. 비밀번호 평문은 어디에도 없으므로 **서버가 DB의 해시를 새 방식으로 일괄 변환할 방법이 없다.** 평문을 알 수 있는 순간은 사용자가 로그인에 성공한 그 순간뿐이다.

```csharp
    /// <summary>
    /// 로그인에 성공한 순간에만 평문 비밀번호를 알 수 있다. 그때가 옛 해시를 새 해시로 바꿔 둘 유일한 기회다.
    /// 실패해도 로그인 자체는 성공으로 둔다 — 다음 로그인에서 다시 시도된다.
    /// </summary>
    private async Task UpgradeHashAsync(String email, String pw)
    {
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(_dialect.Provider);
            var saltValue = Security.SaltString();
            await using var connection = await _connections.OpenAsync("Account");
            using var db = _connections.CreateQueryFactory(connection);
            await db.Query("Account").Where("Email", email).UpdateAsync(new
            {
                SaltValue = saltValue,
                HashedPassword = Security.MakeHashingPassWord(saltValue, pw),
                HashAlgorithm = Security.Algorithm,
                HashParams = Security.HashParams,
                HashVersion = Security.HashVersion
            });
            _logger.LogInformation("[AccountRepository.UpgradeHash] Email: {Email}", LogMask.Fingerprint(email));
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "[AccountRepository.UpgradeHash] Email: {Email}", LogMask.Fingerprint(email));
        }
    }
```
*`LoginServer/Infrastructure/Database/AccountRepository.cs:104-130`*

그래서 로그인에 성공한 계정부터 한 명씩 새 방식으로 바꿔 놓는다. 사용자는 재가입이나 비밀번호 재설정을 겪지 않는다. 바꾸는 데 실패해도 로그인은 성공으로 둔다. 다음 로그인에서 다시 시도된다.

```mermaid
sequenceDiagram
  autonumber
  participant U as 사용자
  participant S as LoginService
  participant R as AccountRepository
  participant D as Account 테이블
  U->>S: 로그인 (옛 계정)
  S->>R: VerifyAccount
  R->>D: 이메일로 행 조회
  D-->>R: HashVersion=1, 솔트, SHA-256 해시
  Note over R: 옛 방식으로 계산해 비교 (일치)
  R->>D: 새 솔트 + PBKDF2 해시 + HashVersion=3 로 UPDATE
  R-->>S: 성공, 계정 번호
  S-->>U: result 0 + 토큰
  Note over D: 다음 로그인부터 새 방식
```

이 점진 이전은 **반복 횟수를 올릴 때도 같은 길**이다. `Security`의 `Iterations`와 `HashVersion`을 올리고 이 비교 분기에 한 줄을 더하면 로그인하는 계정부터 새 비용으로 옮겨 간다([security.md 2.3](../part7-operations/ch34-security-cheat.md)). 코드의 `legacy` 판정은 지금 `HashVersion <= 1`만 보므로, **버전 3을 도입하는 날 이 분기를 일반화해야 한다.** 지금 코드는 "옛 방식과 새 방식"의 두 가지만 안다.

몇 가지를 정직하게 적는다.

- 이전 대상이 되는 계정은 **로그인하지 않는 한 영원히 옛 해시**로 남는다. 휴면 계정의 SHA-256 해시는 유출되면 약한 채로 남는다. 상용이라면 일정 기간 뒤 비밀번호 재설정을 강제하는 절차가 필요하다.
- `UpgradeHashAsync`의 `UPDATE`는 `Email`만 조건으로 건다. 같은 계정이 동시에 두 번 로그인해 둘 다 이전을 시도하면 마지막 쓰기가 이긴다. 솔트와 해시를 같은 `UPDATE`로 바꾸므로 어느 쪽이 이기든 행은 일관되게 유효하다.
- 이 이전 경로는 집필 중 직접 확인했다. SQLite 복사본에 옛 방식 행(SHA-256, ASCII, `HashVersion=1`)을 직접 넣고 로그인하니 성공했고, 같은 행의 솔트·해시·`HashAlgorithm`·`HashVersion`이 새 값(`pbkdf2-sha256`, 2)으로 바뀌어 있었다(7.6절).

### 7.3.8 로그인 실패 잠금

비밀번호를 PBKDF2로 바꿔도 **흔한 비밀번호를 계속 찔러 보는** 공격은 막지 못한다. 그래서 계정(이메일)마다 실패 횟수를 세고 기준을 넘으면 잠근다.

```csharp
    public async Task<bool> RecordLoginFailureAsync(string email)
    {
        try
        {
            var database = _connection.GetDatabase();
            var failures = await database.StringIncrementAsync(RedisKeyDefs.LoginFailures(email));
            if (failures == 1) await database.KeyExpireAsync(RedisKeyDefs.LoginFailures(email), TimeSpan.FromSeconds(ExpiryTimes.LoginFailureWindowSeconds));
            if (failures < LoginFailureLimit) return false;
            await database.StringSetAsync(RedisKeyDefs.LoginLock(email), failures, TimeSpan.FromSeconds(ExpiryTimes.LoginLockSeconds));
            await database.KeyDeleteAsync(RedisKeyDefs.LoginFailures(email));
            _logger.LogWarning("Account login locked after repeated failures. Email={Email}", LogMask.Fingerprint(email));
            return true;
        }
        catch (Exception e) { _logger.LogWarning(e, "Login failure record failed."); return false; }
    }
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:154-168`*

규칙은 이렇다. **5분(300초) 창 안에 10번 틀리면 5분 동안 잠근다**(`RedisStore`의 `LoginFailureLimit = 10`, `RedisKeys.cs`의 `LoginFailureWindowSeconds = 300`·`LoginLockSeconds = 300`). 코드를 한 줄씩 보자.

- `StringIncrementAsync`는 Redis의 `INCR`이다. 원자적이라 동시에 여러 요청이 틀려도 횟수가 틀리지 않는다.
- 첫 실패(`failures == 1`)에서만 TTL 300초를 건다. 그래서 창은 **첫 실패 시점부터** 고정된다(슬라이딩이 아니다).
- 기준에 닿으면 `login-lock:{이메일}`을 300초 TTL로 만들고 실패 카운터는 지운다. 잠금 확인(`IsLoginLockedAsync`)은 이 키가 있는지만 본다.
- 로그인에 성공하면 카운터를 지운다(`ClearLoginFailuresAsync`).
- 키가 **Redis에** 있는 이유는 주석이 말한다. LoginServer를 여러 대 두어도 같은 계정의 실패가 합산되어야 한다. 프로세스 메모리에 두면 서버 수만큼 시도가 늘어난다.

상태로 그리면 다음과 같다.

```mermaid
stateDiagram-v2
  [*] --> 정상
  정상 --> 실패누적: 비밀번호 틀림
  실패누적 --> 실패누적: 틀림 (10회 미만)
  실패누적 --> 정상: 로그인 성공 (기록 삭제)
  실패누적 --> 정상: 첫 실패로부터 300초 경과
  실패누적 --> 잠김: 10번째 실패
  잠김 --> 정상: 잠금 키 TTL 300초 만료
  잠김 --> 잠김: 시도 (해시 계산 없이 31)
```

테스트가 이 규칙, 특히 **"잠긴 뒤의 시도는 비밀번호를 확인하지 않는다"**를 박아 둔다.

```csharp
    [Fact]
    public async Task TenthFailureLocksAndLockedAttemptSkipsPasswordVerification()
    {
        var accounts = new RejectingAccounts();
        var redis = new LockoutRedis();
        var service = Create(accounts, redis);

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var result = await service.LoginAsync("user@example.com", "wrong-pass", ClientBuild.Version);
            Assert.Equal(attempt == 10 ? ErrorCode.LoginFailLocked : ErrorCode.LoginFailPwNotMatch, result.Result);
        }

        Assert.Equal(10, accounts.VerifyCount);
        Assert.Equal(ErrorCode.LoginFailLocked,
            (await service.LoginAsync("user@example.com", "wrong-pass", ClientBuild.Version)).Result);
        Assert.Equal(10, accounts.VerifyCount);

        redis.Unlock();
        Assert.Equal(ErrorCode.LoginFailPwNotMatch,
            (await service.LoginAsync("user@example.com", "wrong-pass", ClientBuild.Version)).Result);
        Assert.Equal(11, accounts.VerifyCount);
    }
```
*`tests/UnitTests/LoginLockoutTests.cs:13-35`*

가짜 `IAccountRepository`(`RejectingAccounts`)가 `VerifyAccount` 호출 횟수를 센다. 열 번째 실패에서 응답이 `LoginFailLocked`로 바뀌고, 그 뒤 한 번 더 시도하면 호출 횟수가 **10에서 늘지 않는다**(해시 계산을 안 했다). 잠금을 풀자 다시 11번째 확인이 이루어진다. 7.2.3에서 말한 포트의 값이 이것이다. 진짜 DB도 Redis도 없이 "순서가 규칙이다"를 시험했다. (이 테스트도 집필 중 실행해 통과를 확인했다. 7.6절.)

코드를 읽다 찾은 약점도 적는다.

1. **DB 장애가 잠금을 쌓는다.** `LoginService`는 저장소가 `None`이 아닌 코드를 돌려주기만 하면 실패를 센다. DB 예외로 나온 `LoginFailException`(9)도 포함이다. DB가 죽어 있는 동안 정상 사용자가 열 번 시도하면 **비밀번호가 맞아도 잠긴다.** (코드에서 도출한 것이다. 이 경로를 직접 재현하지는 않았다.)
2. **존재하지 않는 이메일에도 Redis 키가 생긴다.** 직접 실행 후 Redis를 보니 `login-failures:nobody@example.com`, `login-lock:...` 같은 키가 남아 있었다. 키는 TTL이 300초라 영구히 쌓이지는 않지만, 공격자가 임의 이메일을 흘리면 키 수가 늘어난다. IP당 분당 30회 한도가 속도를 묶는다.
3. **`INCR`과 `EXPIRE`가 따로 간다.** 첫 실패의 `INCR` 직후 `KeyExpire` 전에 프로세스가 죽으면 TTL 없는 카운터가 남는다. Lua로 묶으면 해결되지만 확률이 매우 낮아 단순하게 둔 것으로 보인다.
4. **이메일 대소문자를 구분한다.** `Book1@x.com`과 `book1@x.com`은 서로 다른 계정이고 실패 카운터도 따로다. 비교가 이진 비교이기 때문이다(SQLite는 직접 확인, MySQL은 `utf8mb4_bin`, PostgreSQL은 `"C"` 콜레이션으로 마이그레이션에서 확인).

Redis 장애 시에는 잠그지 않는 것은 약점이 아니라 선택이다(주석: 잠금은 방어 장치이고 그것 때문에 정상 사용자가 전부 못 들어오는 쪽이 더 큰 사고). 7.4절에서 모아 본다.

### 7.3.9 토큰을 만들고 저장한다

사다리를 모두 통과했다. 이제 인증 토큰이다.

```csharp
    public async Task<ErrorCode> SetAccountInfo(long accountId, string token)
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
*`LoginServer/Infrastructure/Redis/RedisStore.cs:46-60`*

세 가지가 들어 있다.

- `Security.CreateAuthToken()`이 만든 25자 토큰(7.3.5)의 **SHA-256 해시**(`TokenHash`)를 `UserInfo`에 담는다. 원문은 로그인 응답으로 클라이언트에게만 간다.
- **`LoginGeneration`**: 로그인 때마다 새로 만드는 GUID다. 이 값은 7.3.12에서 중복 로그인을 막는 데 쓰인다.
- 저장은 Lua 스크립트 한 번(`ScriptEvaluateAsync`)이다.

스크립트 원문은 한 줄이다.

```csharp
    private const string SetLoginScript = "local session=cjson.decode(ARGV[1]); session.LoginGeneration=ARGV[2]; redis.call('SET', KEYS[1], cjson.encode(session), 'EX', ARGV[3]); redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3]); return 1";
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:17`*

읽기 어려우니 줄바꿈과 설명만 넣은 **단순화한 예**로 옮긴다(동작은 같다).

```lua
local session = cjson.decode(ARGV[1])            -- 클라이언트 세션 JSON (UserInfo)
session.LoginGeneration = ARGV[2]                -- 이번 로그인의 세대
redis.call('SET', KEYS[1], cjson.encode(session), 'EX', ARGV[3])   -- login:{계정}
redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3])                 -- login-generation:{계정}
return 1
```

두 키를 **한 번에** 쓰는 이유는 둘이 쌍이기 때문이다. 세션만 새것이고 세대가 옛것이면 입장 티켓 검증이 어긋난다. Lua는 실행 중에 다른 명령이 끼어들 수 없다(원자성)는 점을 이용해 둘 다 쓰이거나 둘 다 안 쓰이게 한다. TTL은 `ExpiryTimes.AuthTokenDay * 86400`, 곧 **1일**이다.

이 세션은 이후 모든 요청의 인증에 쓰인다. `UserInfo` 클래스 머리의 주석이 중요한 제약을 말한다.

```csharp
// Redis에 보관되는 인증 사용자 세션.
// 주의: 같은 Redis를 공유하는 다른 서버(필드/게이트웨이 등)와 직렬화 호환을 유지해야 하므로
//       속성 이름/타입을 임의로 바꾸지 말 것.
public class UserInfo
```
*`LoginServer/Domain/UserInfo.cs:5-8`*

"같은 Redis를 공유하는 다른 서버와 직렬화 호환을 유지해야 하므로 속성 이름과 타입을 임의로 바꾸지 말 것." Gateway와 Field도 이 JSON 모양을 읽는다(9장). 서버끼리 **Redis에 놓인 JSON이 사실상 공개 계약**이다. 속성 이름을 고치는 리팩터링이 다른 서버를 조용히 깨뜨릴 수 있다는 뜻이다.

토큰의 성질을 정직하게 정리한다.

- **만료는 설정이고 고정이다.** 수명은 `Login:TokenLifetimeMinutes`(기본 1440분 = 하루, 허용 5~10080분, 범위를 벗어나면 기동 거부)이고, 요청할 때마다 연장되지 않는다(슬라이딩이 아니다). 수명이 지나면 활동 중이어도 다시 로그인해야 한다. (예전에는 `ExpiryTimes.AuthTokenDay`로 하루 고정이었다.) 참고로 같은 키를 다시 쓰는 `SetChangeUserInfo`(TTL을 같은 수명으로 새로 건다)가 포트와 구현에 있지만, 집필 시점의 저장소에서 이것을 부르는 곳은 찾지 못했다(`grep`). 쓰이지 않는 코드다.
- **로그아웃 API가 있다.** (예전에는 없었다.) `POST /Logout`(`LogoutController`)이 인증 미들웨어를 지난 뒤 `RevokeAccountInfo`로 `login:{계정}`과 `login-generation:{계정}`을 함께 지운다. 이후 같은 토큰은 `AuthTokenMismatch`(2)다. 이미 입장 티켓으로 접속한 세션은 끊지 않는다. 토큰은 로그아웃하거나, 수명이 지나거나, 같은 계정이 다시 로그인해 덮어써질 때까지 유효하다.
- **Redis에는 해시만 저장된다.** 예전에는 입장 티켓만 해시를 키로 쓰고(10장) 인증 토큰은 `login:{계정}`의 JSON 안에 원문이 그대로 들어 있었다. 그러면 Redis 덤프가 새거나 Redis를 읽을 수 있는 다른 프로세스가 있을 때 하루 동안 살아 있는 토큰을 그대로 쓸 수 있다. 직접 실행에서도 `GET login:{계정}`에 `AuthToken` 원문이 보였다. 그래서 `SetAccountInfo`가 `TokenHash(token)`만 저장하도록 고쳤다. 요청이 오면 `ValidAuthToken`이 보낸 토큰을 같은 방식으로 해시해 저장된 값과 `CryptographicOperations.FixedTimeEquals`로 비교한다(9.3.1에서 다시 본다). Redis를 읽는 쪽은 해시만 얻고, 해시로는 토큰 원문을 만들 수 없으므로 요청에 쓸 수 없다. 토큰이 25자 무작위(약 2¹²⁹)라 해시를 역으로 풀 수도 없다. 비밀번호와 달리 이 해시는 PBKDF2처럼 느릴 필요가 없다.
- 토큰은 25자 `a-z0-9`로 약 2¹²⁹ 가지이고 암호학적 난수라 추측으로는 맞힐 수 없다.

### 7.3.10 이후 모든 요청: 인증 미들웨어

로그인 뒤 모든 요청은 본문에 `accountId`와 `authToken`을 담아 온다. 컨트롤러가 받기 전에 미들웨어가 이 둘을 확인한다. 먼저 **누구를 건너뛰는가**다.

```csharp
        var path = context.Request.Path.Value;
        // 메트릭 수집과 헬스체크는 계정 인증과 무관하다.
        // 이 미들웨어는 본문의 AuthToken을 요구하므로 그대로 두면 Prometheus도 오케스트레이터도 긁을 수 없다.
        // 운영 API는 게임 계정이 아니라 운영 키로 인증한다. 본문에 AuthToken이 없으므로 이 미들웨어를 지난다.
        if (string.Equals(path, "/Login", StringComparison.Ordinal)
            || string.Equals(path, "/CreateAccount", StringComparison.Ordinal)
            || context.Request.Path.StartsWithSegments("/ops", StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, ServiceDrainExtensions.ShutdownPath, StringComparison.Ordinal)
            || string.Equals(path, GameServerMetrics.ScrapePath, StringComparison.Ordinal)
            || context.Request.Path.StartsWithSegments(GameServerHealthChecks.PathPrefix))
        {
            await _next(context);
            return;
        }
```
*`LoginServer/Api/Middleware/CheckAuthenticatedUser.cs:35-48`*

`/Login`과 `/CreateAccount`는 토큰이 아직 없으니 건너뛴다. 운영 API(`/ops`)는 게임 계정이 아니라 운영 키로 인증하고, 메트릭·헬스체크·종료 경로는 계정과 무관하다. **건너뛰는 목록이 문자열 비교로 하드코딩**되어 있다. 새 공개 경로를 추가하며 이 목록을 잊으면 인증 없이 열리거나, 반대로 토큰 없이 부를 수 없는 경로가 된다. 지금 구조에서는 안전한 쪽(기본이 인증 필요)으로 실패한다는 점이 다행이다.

본문을 읽어 확인하는 부분이다.

```csharp
                var userInfo = await _redis.ValidAuthToken(accountId, authToken);
                context.Items[nameof(UserInfo)] = userInfo;
                // 토큰 대조는 ValidAuthToken 이 한다(Redis에는 해시만 있다). 맞지 않으면 null 이다.
                if (userInfo is null)
                {
                    await WriteError(context, ErrorCode.AuthTokenMismatch);
                    _logger.LogError("[CheckAuthenticatedUser] ErrorCode: {ErrorCode}", ErrorCode.AuthTokenMismatch);
                    return;
                }
            }
            catch (JsonException exception)
            {
                _logger.LogError(exception, "[CheckAuthenticatedUser] ErrorCode: {ErrorCode}",
                    ErrorCode.AuthTokenFailWrongKeyword);
                await WriteError(context, ErrorCode.AuthTokenFailWrongKeyword);
                return;
            }
        }

        context.Request.Body.Position = 0;

```
*`LoginServer/Api/Middleware/CheckAuthenticatedUser.cs:71-91`*

- 이 앞에서 호출한 `EnableBuffering`과 마지막의 `Body.Position = 0`이 짝이다. 미들웨어가 본문을 먼저 읽고 되감아야 **뒤에서 모델 바인더가 같은 본문을 다시 읽을 수 있다.** 본문 스트림은 한 번밖에 읽지 못하는 것이 기본이다.
- `TryReadAuthFields`가 `AccountId`와 `AuthToken`을 꺼내고 `accountId > 0`과 빈 토큰이 아닌지를 본다(7.3.3에서 말한 계정 번호 검증이 여기다).
- `ValidAuthToken`이 Redis에서 `login:{계정}`을 읽어 보낸 토큰의 해시와 상수 시간으로 비교하고, 맞을 때만 `UserInfo`를 돌려준다. 세션이 없거나 토큰이 다르면 `null`이고 미들웨어는 2번(`AuthTokenMismatch`)으로 답한다. 미들웨어 자신은 결과가 `null`인지만 본다.

이 구조가 가진 위험이 **본문을 두 번 읽는다**는 점이다. 미들웨어는 `accountId`를 한 번 해석하고 모델 바인더는 DTO를 만들며 한 번 더 해석한다. 두 해석이 다른 값을 낳으면 **인증한 계정과 실행하는 계정이 달라진다.** 같은 이름의 키를 두 번 보내는 것(`{"AccountId":7,...,"AccountId":8}`)이 전형적인 공격이다. 그래서 두 곳 모두 중복 키를 거절한다.

```csharp
    private static JsonElement GetProperty(JsonElement root, String name)
    {
        JsonElement value = default;
        var found = false;
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                if (found) throw new JsonException($"Duplicate property: {name}");
                value = property.Value;
                found = true;
            }
        }

        if (!found) throw new KeyNotFoundException(name);
        return value;
    }
```
*`LoginServer/Api/Middleware/CheckAuthenticatedUser.cs:134-150`*

대소문자를 무시하고 이름을 찾으면서 **한 번 더 나오면 예외**를 던진다(미들웨어 쪽). MVC 쪽은 `Program.cs`의 `AddControllers().AddJsonOptions(... AllowDuplicateProperties = false)`가 맡는다(`LoginServer/Program.cs:135`). 테스트가 이 경계를 지킨다. `CheckAuthenticatedUserTests`의 첫 테스트가 중복 `AccountId`를 보내 `result:3`으로 거절되고 **컨트롤러(다음 미들웨어)가 호출되지 않음**을 확인한다. 직접 실행에서도 `{"accountId":..,"authToken":..,"AccountId":2}`가 `{"result":3}`이었다(7.6절). 컨트롤러는 한술 더 떠 본문 값이 아니라 `HttpContext.Items`의 인증된 `UserInfo`만 쓴다(7.3.2). 방어가 두 겹이다.

다음은 **요청 락**이다.

```csharp
        var lockOwner = Guid.NewGuid().ToString("N");
        if (!await _redis.TryAcquireRequestLockAsync(accountId, lockOwner))
        {
            await WriteError(context, ErrorCode.AuthTokenFailSetNx);
            _logger.LogError("[CheckAuthenticatedUser] ErrorCode: {ErrorCode}", ErrorCode.AuthTokenFailSetNx);
            return;
        }

        try
        {
            await _next(context);
        }
        finally
        {
            await _redis.ReleaseRequestLockAsync(accountId, lockOwner);
        }
```
*`LoginServer/Api/Middleware/CheckAuthenticatedUser.cs:100-115`*

같은 계정의 요청은 **한 번에 하나만** 처리된다. 요청마다 무작위 `lockOwner`로 `http-request:{계정}` 키를 `SET NX`(없을 때만)로 잡는다. 잡지 못하면 4번(`AuthTokenFailSetNx`)이다. `finally`가 응답이 끝나면 풀어 준다. 풀 때는 "값이 내 `lockOwner`일 때만 삭제"하는 Lua를 쓴다(`ReleaseIfOwnerScript`). 내 락이 TTL(30초)로 이미 만료되고 남이 새로 잡았을 때 내가 그의 락을 지워 버리는 사고를 막는 lease의 기본 규칙이다(10장).

이 락이 막는 것은 같은 계정의 **동시 요청이 만드는 경쟁 상태**다. 예를 들어 캐릭터 생성 두 건이 겹치거나 입장 요청이 겹치는 경우다. 대가는 이렇다.

- 클라이언트는 요청을 **순차로** 보내야 한다. 겹치면 뒤 요청이 4번으로 거절된다. 직접 실행에서 키를 미리 심어 놓고 `/WorldList`를 부르니 `{"result":4}`였고, 키를 지우자 정상 응답이 왔다(7.6절).
- 요청을 처리하다 프로세스가 죽으면 락은 `finally`가 못 풀고 **TTL 30초 동안** 그 계정의 다른 요청이 4번으로 거절된다.
- 장기 연결(대기열 SSE 스트림 `/EnterFieldQueue`)은 락을 건너뛴다. 코드 주석이 이유를 말한다. 응답이 분 단위로 열려 있어 락을 쥔 채로 두면 같은 계정의 다른 요청이 전부 막히기 때문이다.

토큰 비교는 예전에 미들웨어의 `userInfo.AuthToken != authToken`, 곧 일반 문자열 비교였다. 해시 비교는 상수 시간으로 하면서 토큰 비교는 아니라는 비일관이 있었는데, 해시 저장으로 바꾸면서 `ValidAuthToken` 안의 `FixedTimeEquals`로 옮겨 함께 고쳤다. 남은 약점은 순서다. 이 미들웨어는 유입 제한보다 앞이라 **형식만 맞는 가짜 토큰도 Redis 조회를 한 번 일으킨다**(security.md 알려진 한계 7번, 본문은 64KB로 제한).

### 7.3.11 오류 코드 규약

지금까지 숫자들이 계속 나왔다. 이 서버의 응답 규약을 한곳에 모으자.

![요청이 거절되는 다섯 곳과 각 단계의 응답 모양](../images/ch07-error-flow.svg)

**규약 1. 업무 결과는 HTTP 상태가 아니라 본문 `result`가 말한다.** 비밀번호가 틀려도, 점검 중이어도, 토큰이 틀려도 HTTP는 **200**이다. 실패는 `{"result": 8}` 같은 정수로 온다. 이유는 클라이언트의 단순함이다. HTTP 상태 코드는 네트워크와 프록시도 만들기 때문에(502, 504 등) 업무 오류와 섞이면 클라이언트가 "서버가 거절했다"와 "길이 끊겼다"를 구분하기 어렵다. 업무 결과는 항상 같은 필드에서 읽게 한다.

**규약 2. 단, 입력 검증 실패는 400, 한도 초과는 429다.** 이 둘은 ASP.NET Core 프레임워크가 만든 응답이라 `result`가 없다(7.3.3). 클라이언트는 "HTTP 상태가 2xx가 아니면 실패"를 먼저 보고, 2xx면 `result`를 본다. TestClient가 정확히 그렇게 한다(7.3.14).

**규약 3. `result`는 enum이고 정수로 직렬화된다.** 코드는 `LoginServer/Domain/ErrorCode.cs`의 `ErrorCode` 열거형(`LoginServer/Domain/ErrorCode.cs:4`부터)이다.

몇 가지를 읽어 낸다.

- **`None = 0`이 성공이다.** `default(ErrorCode)`가 성공이 되는 것이 위험해 보이지만, 이 서버는 모든 결과 DTO를 `Result = ErrorCode.None`으로 초기화하고 실패 경로에서 명시적으로 바꾼다.
- **숫자는 대부분 정의 순서다.** `None=0`부터 `CharacterMustacheCodeMisMatch=24`까지는 번호를 적지 않았고 순서가 곧 값이다. **중간에 항목을 끼워 넣거나 순서를 바꾸면 뒤의 값이 전부 밀려** 서버와 클라이언트가 다른 숫자를 말하게 된다. 25번 이후는 번호를 명시했는데 바로 그런 사고를 겪은 뒤의 관례로 보인다(집필자의 추정이다). [HTTP API 문서](../../LoginServer/docs/http-api.md)가 "enum에 항목이 추가·재배치되면 정수값이 바뀔 수 있다"고 경고한다. 코드 개선안으로는 앞쪽 값에도 번호를 명시하는 것이다.
- **폐기된 번호는 재사용하지 않는다.** 30(`CreateAccountFailNonAsciiPassword`)은 7.3.4에서 본 지워진 규칙의 코드다. 주석이 "번호는 재사용하지 않는다"고 밝힌다. 클라이언트 쪽에 옛 번호의 의미가 남아 있을 수 있기 때문이다. 항목 자체는 enum에 남아 있으므로 지울 때는 번호가 비는 것을 감수한다.
- **어떤 코드는 SharedProtocol이 값을 가진다.** 마지막 세 개를 보자.

```csharp
public static class LoginApiErrorCode
{
    /// <summary>클라이언트가 너무 낮은 버전이다. 업데이트 주소가 응답에 함께 온다.</summary>
    public const int ClientUpdateRequired = 35;

    /// <summary>정원이 차서 대기열에 섰다. 순번이 응답에 함께 오고, 잠시 뒤 같은 요청을 다시 보내면 된다.</summary>
    public const int LoginQueued = 36;

    /// <summary>같은 계정이 이미 대기열 SSE 스트림을 열고 있다.</summary>
    public const int QueueStreamBusy = 37;
}
```
*`SharedProtocol/LoginApiErrorCode.cs:11-21`*

`ClientUpdateRequired`(35), `LoginQueued`(36), `QueueStreamBusy`(37)는 클라이언트가 **알아보고 다르게 행동해야 하는** 코드라서 `SharedProtocol`에 숫자를 두고 서버의 `ErrorCode`가 그 상수를 값으로 쓴다. 클래스 주석이 이유를 밝힌다. 서버의 `ErrorCode` 전체를 클라이언트에 옮기면 목록이 두 곳에 생겨 반드시 어긋난다. 클라이언트에게 의미 있는 코드만 공유하면 숫자가 갈라질 수 없다. 나머지 코드는 클라이언트가 "실패했다"로 뭉뚱그려도 된다.

36번은 특이하다. **오류가 아니라 "기다리는 중"**이다(8장과 11장). 코드의 이름이 `Error`로 시작하는 enum에 성공도 실패도 아닌 상태가 들어 있는 점은 그 상태가 정말 "결과 코드"인지 한 번 생각해 볼 지점이다.

이 장의 흐름에서 자주 만나는 코드를 표로 모은다. 전체는 [HTTP API 문서의 5절](../../LoginServer/docs/http-api.md)에 있다.

| 값 | 이름 | 어디서 만들어지나 | 클라이언트가 할 일 |
| ---: | --- | --- | --- |
| 0 | None | 성공 | 진행 |
| 1 | AuthTokenNotFound | 미들웨어: 본문이 비었다 | 요청 형식 오류 |
| 2 | AuthTokenMismatch | 미들웨어: 토큰이 Redis와 다르다 | 다시 로그인 |
| 3 | AuthTokenFailWrongKeyword | 미들웨어: `accountId`·`authToken` 키가 없거나 중복 | 요청 형식 오류 |
| 4 | AuthTokenFailSetNx | 미들웨어: 같은 계정의 요청이 처리 중 | 잠시 뒤 순차로 재시도 |
| 5 | DuplicatedLogin | `IssueFieldTicketAsync`: 이미 접속 중 | 안내(중복 접속) |
| 6 | CreateAccountFailException | 저장소: 계정 생성 예외·중복 | 안내 |
| 7 | LoginFailUserNotExist | 폐기(번호만 남음). 없는 이메일도 8을 돌려준다 | - |
| 8 | LoginFailPwNotMatch | 저장소: 비밀번호 불일치 | 안내 |
| 9 | LoginFailException | 저장소: DB 예외 | 안내(서버 문제) |
| 10 | LoginFailSetAuthToken | Redis 저장 실패 | 안내(서버 문제) |
| 31 | LoginFailLocked | 잠금 | 안내(잠시 뒤) |
| 32 | ServerMaintenance | 점검 | 점검 안내 |
| 33 | AccountSanctioned | 제재 | 정지 안내 |
| 35 | ClientUpdateRequired | 버전 | 업데이트 화면 + `clientUpdateUrl` |

한 가지를 짚는다. **7과 8을 따로 주는 것은 정보 누출이었다.** 클라이언트가 "이메일이 없다"와 "비밀번호가 틀렸다"를 구분해 알 수 있어 계정 존재 여부가 공격자에게 드러났다. 지금은 없는 이메일도 8을 주므로(S6) 로그인 응답에서는 구분되지 않는다. 사용자에게 어느 쪽이 틀렸는지 안내하는 편의를 포기한 대신 존재 숨기기를 택했고, 계정 생성의 중복 이메일 응답이라는 틈은 [security.md의 알려진 한계 6번](../part7-operations/ch34-security-cheat.md)에 남아 있다.

### 7.3.12 중복 로그인은 어떻게 다루는가

"같은 계정이 두 곳에서"는 사실 **두 시점의 두 질문**이다. 이 서버는 두 시점에 서로 다른 정책을 쓴다.

**시점 1: 둘 다 아직 입장하기 전(로그인 단계).** 같은 계정으로 다시 로그인하면 `SetLoginScript`가 `login:{계정}`을 **새 토큰과 새 세대로 덮어쓴다.** 먼저 로그인한 쪽의 토큰은 그 순간 무효가 된다. 직접 실행에서 같은 계정으로 다시 로그인한 뒤 옛 토큰으로 `/WorldList`를 부르니 `{"result":2}`(AuthTokenMismatch)였고, Redis의 `login:{계정}`에는 새 토큰과 새 세대가 들어 있었다(7.6절). **마지막 로그인이 이긴다.**

덮어쓴 `LoginGeneration`에는 한 가지 일이 더 있다. 입장 티켓에 이 세대가 들어가고(`IssueFieldTicketAsync`의 `payload`), Gateway가 티켓을 소비할 때 티켓의 세대가 Redis의 현재 세대와 같은지 비교한다(`GatewayServer/Redis/RedisTokenStore.cs:16`의 Lua. 10장). 그러므로 옛 로그인이 받아 둔 티켓은 새 로그인이 일어나면 쓸 수 없다.

**시점 2: 이미 한 쪽이 입장해 있을 때(입장 단계).** 입장 티켓을 발급하는 Lua가 `online-account:{계정}`이 있는지 먼저 본다.

```csharp
    private const string IssueTicketScript = "if redis.call('EXISTS', KEYS[3]) == 1 then return 0 end; redis.call('SET', KEYS[2], ARGV[1], 'EX', ARGV[2]); return 1";
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:18`*

(`IssueFieldTicketAsync`가 이 스크립트를 부르고 결과 `1`이면 성공, `0`이면 `DuplicatedLogin`으로 바꾼다.) 스크립트를 풀어 쓰면 이렇다(읽기 위해 줄을 나눈 **단순화한 예**다).

```lua
if redis.call('EXISTS', KEYS[3]) == 1 then return 0 end   -- KEYS[3] = online-account:{계정}
redis.call('SET', KEYS[2], ARGV[1], 'EX', ARGV[2])         -- KEYS[2] = field-ticket:{해시}, 30초
return 1
```

`online-account`가 있으면 계정이 이미 어떤 Gateway에 접속 중이라는 뜻이므로 티켓을 만들지 않고 5번(`DuplicatedLogin`)이다. 이때 **기존 접속은 끊기지 않는다.** 이 서버에서 기본 정책은 "뒤에 온 쪽을 거절하고 먼저 있던 쪽을 지킨다"이다(코드에서 도출). 먼저 접속한 쪽을 쫓아내는 기능은 운영 API의 `/ops/kick`이 별도로 맡는다.

코드에서 읽은 사소한 점 하나. `IssueFieldTicketAsync`는 `KEYS[1]`로 `login-generation:{계정}`을 넘기지만 **스크립트는 `KEYS[1]`을 읽지 않는다.** 세대 비교는 발급이 아니라 Gateway의 소비 쪽 스크립트가 한다. 죽은 인자이므로 지우거나 발급 때도 세대를 확인하게 바꾸는 편이 정직하다. 지금도 안전한 이유는 발급을 부르는 요청이 이미 최신 토큰으로 인증을 통과해야 하기 때문이다(7.3.10).

그리고 이 검사는 **친절한 오류를 주기 위한 것**이다. 진짜 방어선은 Gateway가 티켓을 소비하는 순간의 `SET NX`다(10장). 발급과 소비 사이에 틈이 있기 때문이다.

```mermaid
sequenceDiagram
  autonumber
  participant A as 기기 A
  participant B as 기기 B
  participant L as LoginServer
  participant R as Redis
  A->>L: Login
  L->>R: login:{계정} = 토큰A, 세대1
  A->>L: EnterField
  L->>R: 티켓 발급 (online-account 없음)
  Note over A: Gateway에 접속해 입장 (online-account 생김)
  B->>L: Login
  L->>R: login:{계정} = 토큰B, 세대2 로 덮어씀
  A->>L: (이후 HTTP 요청, 토큰A)
  L-->>A: result 2 (토큰 불일치)
  B->>L: EnterField
  L->>R: 티켓 발급 시도 (online-account 있음)
  L-->>B: result 5 (DuplicatedLogin)
```

그림에서 눈여겨볼 곳이 있다. 기기 B가 로그인하는 순간 A의 **HTTP 세션**(토큰)은 무효가 되지만, 이미 입장한 A의 **게임 연결**(Gateway TCP)은 영향을 받지 않는다. 그 연결의 신분은 티켓 소비 때 정해졌고 이후는 `online-account` lease를 갱신하며 유지된다(10장). 그래서 B는 입장이 거절(5)된다. 같은 계정으로 두 곳에서 동시에 *플레이*하는 일은 막히고, *로그인*은 마지막이 이기는 두 정책이 공존한다. 이 비대칭이 의도임을 확인하는 설계 문서는 찾지 못했고, 코드의 동작에서 읽은 것이다.

### 7.3.13 월드 목록까지

로그인이 끝났으니 클라이언트가 월드를 고르러 간다. 컨트롤러와 서비스다.

```csharp
    [HttpPost]
    public PkWorldListRes Post(PkWorldListReq request)
    {
        var worlds = _service.GetWorlds();

        return new PkWorldListRes
        {
            WorldList = worlds.Select(w => new WorldInfo { Id = w.Id, Name = w.Name, Channels = w.Channels }).ToList()
        };
    }
```
*`LoginServer/Api/Controllers/WorldListController.cs:19-28`*

```csharp
    public IReadOnlyList<WorldSummary> GetWorlds()
    {
        // 월드는 기획 자료(Master DB)가 정하고, 그 안의 채널은 지금 떠 있는 Field 가 정한다.
        return _master.GetWorlds()
            .Select(w => new WorldSummary { Id = w.WorldId, Name = w.WorldName, Channels = [.. _channels.ChannelsOf(w.WorldId)] })
            .ToList();
    }
```
*`LoginServer/Application/Services/WorldListService.cs:18-24`*

이 컨트롤러에는 `async`가 없다. DB도 Redis도 부르지 않기 때문이다. 목록은 두 출처를 합친 값이다. **월드는 기획 자료(Master DB)**가 정하고 서버 시작 시 `MasterDataProvider.Init()`가 메모리로 읽어 둔다(`Program.cs`의 `app.Services.GetRequiredService<MasterDataProvider>().Init()`). **채널은 지금 떠 있는 Field**가 정한다. 후자를 가져오는 코드다.

```csharp
    public IReadOnlyList<int> ChannelsOf(int worldId)
        => [.. registry.Lookup(worldId, "field").Select(field => field.ChannelId).Where(channel => channel > 0).Distinct().Order()];
```
*`LoginServer/Infrastructure/Discovery/WorldChannelProvider.cs:16-17`*

서비스 등록소(`ServiceRegistry`)에서 해당 월드의 `field` 서비스 목록을 찾아 채널 번호만 뽑는다. 클래스 주석이 중요하다. **조회를 캐시하지 않는다.** 캐시를 두면 "Field를 띄웠는데 목록에 안 나온다"가 캐시 수명만큼 이어져 무중단 증설의 요점을 잃는다. 이 요청은 자주 오지 않으므로 캐시하지 않는 비용은 작다.

`Channels`가 **빈 목록**이면 그 월드의 Field가 하나도 떠 있지 않다는 뜻이다(DTO 주석). 직접 실행에서 LoginServer만 띄웠을 때 `{"worldList":[{"name":"Development World 1","id":1,"channels":[]},...],"result":0}`이었다. 월드 두 개가 보이되 채널은 비었다. 8장에서 클라이언트가 이 값을 보고 월드·채널을 고르는 과정을 본다.

이 요청도 인증 미들웨어를 지났으므로 토큰과 요청 락이 적용된다. 컨트롤러는 `PkWorldListReq`의 `AccountId`·`AuthToken`을 한 번도 읽지 않는다. 읽을 필요가 없다. 이미 인증이 끝났다는 것이 컨트롤러에 도착한 사실이 말해 준다.

### 7.3.14 클라이언트 쪽에서 본 같은 흐름

TestClient는 이 모든 것을 한 함수로 이어 붙인다.

```csharp
    private async Task<LoginAttempt> LoginAsync(string email, string password, CancellationToken cancellationToken)
    {
        var login = await Ctx.LoginApi.LoginAsync(email, password, cancellationToken);
        // 업데이트가 필요한 빌드는 "실패"가 아니라 안내다. 받을 곳을 함께 보여 준다.
        if (login.ErrorCode == SharedProtocol.LoginApiErrorCode.ClientUpdateRequired)
            return LoginAttempt.Fail($"클라이언트 업데이트가 필요하다: {login.Value?.ClientUpdateUrl}");
        if (!login.IsSuccess || login.Value.AccountId <= 0 || string.IsNullOrWhiteSpace(login.Value.AuthToken))
            return LoginAttempt.Fail(login.IsSuccess ? "로그인 응답이 올바르지 않다." : login.Message);
        var worlds = await Ctx.LoginApi.GetWorldListAsync(login.Value.AccountId, login.Value.AuthToken, cancellationToken);
        return worlds.IsSuccess ? LoginAttempt.Success(login.Value, worlds.Value) : LoginAttempt.Fail(worlds.Message);
    }
```
*`TestClient/Scenes/LoginScene.cs:89-99`*

로그인을 부르고, **업데이트가 필요하면 실패가 아니라 안내로** 처리한다(35번이면 `clientUpdateUrl`을 그대로 보여 준다). 성공하면 같은 `accountId`와 `authToken`으로 곧바로 월드 목록을 부른다. 사용자가 보는 로그인 화면 한 번에 HTTP 요청이 두 번 나가는 것이다.

호출 코드는 단순하다.

```csharp
    public Task<ApiCall<LoginResponse>> LoginAsync(string email, string password, CancellationToken cancellationToken)
    {
        return PostAsync<LoginResponse>("Login", new { email, password, clientVersion = SharedProtocol.ClientBuild.Version }, response => response.Result, cancellationToken);
    }
```
*`TestClient/Networking/LoginApiClient.cs:34-37`*

`clientVersion`에 `SharedProtocol.ClientBuild.Version`을 담는 것에 주목하자. 서버가 기대하는 최소 버전과 같은 값 정의(`1.3.1`)를 클라이언트 빌드가 들고 있다. 응답 해석은 `PostAsync`에 있고 7.3.11의 규약 두 개를 그대로 구현한다.

```csharp
            var responseJson = await response.Content.ReadAsStringAsync(timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return ApiCall<T>.Fail($"HTTP {(int)response.StatusCode}");
            }

            var payload = JsonSerializer.Deserialize<T>(responseJson, JsonOptions);
            if (payload is null)
            {
                return ApiCall<T>.Fail("서버 응답 형식이 올바르지 않다.");
            }

            var errorCode = result(payload);
            return errorCode == 0
                ? ApiCall<T>.Success(payload)
                : ApiCall<T>.Fail($"요청이 실패했다. 오류 코드: {errorCode}", errorCode, payload);
```
*`TestClient/Networking/LoginApiClient.cs:130-145`*

HTTP 상태가 2xx가 아니면(400, 429, 502 …) `HTTP 400` 같은 문구로 실패시키고, 2xx이면 JSON을 해석해 `result`가 0이 아닐 때 오류 코드와 함께 실패시킨다. `Fail`이 **본문(`payload`)을 함께 들고 있는 이유**가 중요하다. 35번의 `clientUpdateUrl`과 36번의 대기열 순번이 "실패" 응답에 실려 오기 때문이다. 실패라고 값을 버리면 안 되는 응답이 있다.

---

## 7.4 실패했을 때 일어나는 일

로그인 구간에서 실패는 네 곳에서 온다. **사용자 입력**, **업무 규칙**, **저장소(DB·Redis) 장애**, 그리고 **공격**이다. 입력과 규칙 실패는 7.3에서 모두 봤다. 여기서는 저장소가 죽었을 때를 모은다. 이 서버의 설계 철학이 선명하게 드러나는 곳이다. 같은 Redis 장애에 대해 어떤 호출은 **열어 두고(fail-open)**, 어떤 호출은 **닫는다(fail-closed)**.

| 장애 | 어디서 | 결과 | 열었나, 닫았나 |
| --- | --- | --- | --- |
| Redis가 죽었다 | 로그인 잠금 확인·기록 | 잠금 확인은 `false`, 실패 기록은 `false`를 돌려준다. 잠금이 동작하지 않는다 | **열림.** 방어를 잃어도 정상 사용자를 지킨다 |
| Redis가 죽었다 | 점검 상태 조회 | 점검이 아닌 것으로 본다 | **열림.** 장애가 서비스 정지로 번지지 않게 |
| Redis가 죽었다 | 토큰 저장 (`SetAccountInfo`) | `LoginFailSetAuthToken`(10) | **닫힘.** 토큰이 없으면 로그인했다고 할 수 없다 |
| Redis가 죽었다 | 인증 미들웨어의 토큰 조회 | 조회가 `null`을 돌려주어 2번(토큰 불일치) | **닫힘.** 인증을 확인할 수 없으면 통과시키지 않는다 |
| Redis가 죽었다 | 요청 락 획득 | 획득 실패로 4번 | **닫힘.** 락을 못 잡으면 처리하지 않는다 |
| Redis가 죽었다 | 대기열 정원 판정 | 통과 | **열림.** 정원을 못 세어 전원을 막으면 장애가 서비스 정지가 된다 |
| DB가 죽었다 | 계정 생성 | 예외가 6으로 바뀐다 | 닫힘 |
| DB가 죽었다 | 로그인 | 예외가 9로 바뀐다. **그리고 실패로 센다**(7.3.8의 약점 1) | 닫힘, 단 잠금이 쌓인다 |
| 해시 재저장 실패 | 점진 이전 | 경고만 남기고 로그인은 성공 | 열림 |
| 요청 처리 중 프로세스 사망 | 요청 락 | TTL 30초 동안 그 계정의 요청이 4번 | 닫힘, 30초 뒤 저절로 풀린다 |

이 표가 보여 주는 원칙은 이렇다. **보안을 지키는 호출(인증)은 닫고, 방어를 위한 부가 장치(잠금, 정원)는 연다.** 후자는 "이 장치가 고장 났다고 모든 사용자를 막는 것이 더 큰 사고"라는 판단이다. 이 판단이 틀릴 수 있다는 것도 알아야 한다. 예를 들어 Redis 장애 중에는 무차별 대입이 아무 제한 없이 가능하다. 유입 제한은 프로세스 안에 있어 Redis와 무관하게 동작하므로 최소한의 속도 제한은 남는다.

위 표를 한 줄로 줄이면, Redis가 완전히 죽었을 때 로그인은 잠금을 건너뛰고도 **토큰을 저장하지 못해 결국 10번으로 끝난다.** 방어(잠금)는 열었지만 핵심 기능(토큰 발급)이 Redis에 의존하는 한 서비스는 닫힌 것과 같다. "열린 곳"이 실제로는 열림이 아닐 수 있다.

재시도 정책도 짚는다. 이 서버는 **자동 재시도를 하지 않는다.** Redis나 DB 호출이 실패하면 한 번에 코드로 바꿔 응답하고, 다시 해 볼지는 사용자와 클라이언트에 맡긴다. 계정 생성이 재시도에 안전한가? UNIQUE 제약 덕에 같은 이메일을 두 번 보내도 한 행만 생기므로 **재시도가 안전하다.** 다만 두 번째가 6번을 돌려주므로 사용자는 첫 요청이 성공했는지 실패했는지 모른다. 이 모호함은 7.3.4의 약점과 같은 뿌리다.

---

## 7.5 이 저장소가 단순화한 것과 못 한 것

이 장의 코드는 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 부족한 곳은 부족하다고 적는다. 전체 목록은 [production-gap](../../docs/production-gap.md)과 [security](../part7-operations/ch34-security-cheat.md)의 알려진 한계에 있고, 아래는 이 장에서 **코드를 읽다가 직접 찾은 것**을 포함한다.

| 항목 | 현재 상태 | 상용이라면 |
| --- | --- | --- |
| PBKDF2 반복 횟수 | **고쳐짐.** 210,000회였고 주석이 "OWASP 권고 하한"이라 했으나 SHA-256의 권고는 600,000회였다. 600,000회(버전 3)로 올리고 행의 `HashParams`로 옛 행을 확인한다 | 목표 하드웨어에서 로그인 지연과 CPU를 함께 측정 |
| 계정 존재 노출 | **로그인은 고쳐짐**: 없는 이메일도 같은 PBKDF2 비용과 코드 8. 남은 것: 계정 생성이 중복 이메일을 알려 준다. 알려진 한계 6번 | 계정 생성은 이메일 확인 메일 방식 |
| 이메일 소유 확인 | 없다. 아무 이메일 주소로나 가입한다 | 확인 메일 링크 |
| 이메일 정규화 | 없다. 대소문자가 다르면 다른 계정이고 실패 카운터도 따로다 | 소문자로 정규화해 저장·조회 |
| 비밀번호 정책 | 길이 8~64만 본다. 복잡도·유출 목록 대조가 없다 | 유출 비밀번호 목록 대조 |
| 중복 이메일 응답 | DB 예외를 6으로 바꾼다. 중복과 장애를 구분할 수 없고 로그에 스택이 쌓인다 | 중복을 따로 판정(제약 위반 코드만 골라 처리) |
| DB 장애와 잠금 | DB 예외로 난 9번도 실패로 센다. 장애 중 정상 사용자가 잠긴다(코드에서 도출) | 서버 오류는 실패 횟수에서 제외 |
| 잠금 카운터 | `INCR`과 `EXPIRE`가 따로. 없는 이메일에도 키가 생긴다 | Lua로 묶고 상한 |
| 토큰 | **고쳐짐(일부).** 로그아웃 API(`POST /Logout`)와 설정 수명(`Login:TokenLifetimeMinutes`)을 두었다. 만료는 여전히 고정이다. (해시 저장과 상수 시간 비교도 고쳤다: 7.3.9) | 슬라이딩 또는 갱신 토큰 |
| 인증 미들웨어와 유입 제한 순서 | 인증이 먼저라 가짜 토큰도 Redis 조회 1회. 한도는 프로세스 안이라 서버 수만큼 늘어난다 | 앞단 L7의 IP 제한 |
| 전송 구간 | 개발 기본은 HTTP(`ServerAddress`). 비밀번호가 평문으로 간다. HTTPS 지문 고정은 설정(`LoginTls`)할 때만 | 상용은 HTTPS 필수 |
| 건너뛰는 경로 목록 | 인증 미들웨어에 문자열로 하드코딩 | 엔드포인트 특성(attribute)으로 선언 |
| 오류 코드 번호 | 앞 25개는 번호를 적지 않아 순서가 값이다. 36은 오류가 아닌 상태 | 모든 값에 번호 명시 |
| 로그 | 이메일을 그대로 남긴다. 틀린 비밀번호와 없는 계정이 `Error` 로그다 | 이메일 마스킹, 공격 트래픽은 `Warning`·메트릭으로 |
| 휴면 계정 | 옛 해시(SHA-256)를 가진 휴면 계정은 로그인 전까지 약한 채 남는다 | 기간이 지나면 재설정 강제 |

**문서와 코드가 어긋난 곳**도 적는다.

1. **PBKDF2 주석.** (고쳐짐) 코드 주석과 [security.md 2.2](../part7-operations/ch34-security-cheat.md)가 "210,000 (OWASP 2023 권고 하한)"이라 적었으나 SHA-256 기준 권고는 600,000이었다. 값과 두 문장을 원문 대조 결과에 맞게 고쳤다.
2. **응답에는 늘 `result`가 있다는 문장.** [HTTP API 문서 1절](../../LoginServer/docs/http-api.md)은 "모든 응답에는 `result` 필드가 포함된다"고 쓰는데, 같은 문서의 2절 (C)가 400에는 `result`가 없다고 인정하고, **429(유입 제한)는 문서에 아예 없다.** 직접 실행해 429가 본문 없이 온다는 것을 확인했다(7.6절).
3. **계정 생성이 중복을 "알려 준다"는 표현.** security.md 알려진 한계 6번은 "계정 생성 API가 중복 이메일을 알려 주는 한"이라고 쓰지만, 코드는 중복을 따로 판정하지 않고 일반 실패(6)로 돌려준다. 클라이언트가 중복을 정확히 알 수는 없다(여러 번 시도해 보면 추측은 가능하다).
4. **인증 실패 예시.** HTTP API 문서 2절 (B)의 예시는 `{"result": 1}`이다. 1은 "본문이 비었다"이고 흔한 인증 실패(잘못된 토큰)는 2다. 예시가 가장 드문 경우를 보여 준다.

**측정에 대해**: 이 장은 부하를 측정하지 않았고 처리량 숫자를 인용하지 않았다. 7.3.5의 응답 시간은 한 대의 PC에서 Debug 빌드로 curl이 잰 값으로, 성능 기준이 아니라 감각용이다. 숫자(30·600·10·300·30초 등)는 `appsettings.json`과 코드의 **현재 기본값**이다.

---

## 7.6 직접 해 보기

이 장의 실습은 **LoginServer 한 프로세스와 Redis 하나**만 있으면 된다. 전체 서버를 띄우는 방법은 [프로젝트 사용 안내](../../docs/usage.md)에 있고, 여기서는 일부러 가장 작은 구성을 쓴다.

> **표시 약속.** 아래 각 실습의 결과에는 둘 중 하나의 표시가 붙는다.
> - **[직접 실행]**: 집필 중 실제로 실행해 얻은 출력이다. 단 계정 번호·토큰·`traceId` 같은 값은 실행마다 다르다.
> - **[코드에서 도출]**: 코드와 설정을 읽고 예상한 값이다. 실행해 확인하지 않았다.
>
> **실행 환경**: Windows 11, Debug 빌드, SQLite(`.local-data/sqlite`의 `account.db`·`master.db`·`log.db`를 임시 폴더에 복사해 사용), Redis 7.4.1(WSL 안에서 `6390` 포트로 따로 기동), Git Bash의 `curl`. LoginServer만 띄웠고 CharacterInfoServer·Gateway·Field는 띄우지 않았다. **그래서 `EnterField`(중복 로그인 5번 포함)·HTTPS·MySQL은 실행하지 않았다.**

### 준비

저장소 루트에서 한 번 빌드하고 개발용 DB를 만든 뒤(`./tools/local/Initialize-Development.ps1`), SQLite 폴더를 복사해 쓰면 실습이 원래 데이터를 건드리지 않는다. 필요한 환경변수는 `LoginServer/README.md`의 "단독 실행" 절이 설명한다. 이 실습에서 쓴 값은 다음과 같다(Git Bash 문법이다. 값은 임의의 로컬 전용 문자열이다).

```bash
export CharacterInfo__InternalKey=k1 Login__InternalKeys__ops=k2 Ops__ApiKey=k3
export Security__TicketSigningKey=k4 Security__OpsBusKey=k5   # 티켓·운영 명령 서명 키. 없으면 기동이 거부된다
export DbConfig__Redis=127.0.0.1:6390
export RelationalDatabase__DataDirectory=/절대/경로/복사한-sqlite-폴더
export ServerAddress=http://127.0.0.1:25299
cd LoginServer && dotnet bin/Debug/net10.0/LoginServer.dll
```

Redis는 `redis-server --port 6390 --save '' --appendonly no`로 따로 띄웠다(이 환경은 기본 Redis가 인증을 요구했기 때문이다). 아래의 `R`은 `redis-cli -p 6390`의 줄임이고 `P <경로> '<JSON>'`은 `curl -s -X POST localhost:25299/<경로> -H 'content-type: application/json' -d '<JSON>'`의 줄임이다.

### 실습 1. 가입하고 로그인하기

```bash
P CreateAccount '{"email":"book1@example.com","password":"pass1234"}'
P CreateAccount '{"email":"book1@example.com","password":"pass1234"}'
P Login '{"email":"book1@example.com","password":"pass1234"}'
P Login '{"email":"book1@example.com","password":"pass1234","clientVersion":"1.3.1"}'
P Login '{"email":"nobody@example.com","password":"pass1234","clientVersion":"1.3.1"}'
P Login '{"email":"book1@example.com","password":"wrongpass1","clientVersion":"1.3.1"}'
```

**[직접 실행]** 결과는 차례로 다음과 같았다.

| 요청 | 응답 본문 | 읽는 법 |
| --- | --- | --- |
| 첫 `CreateAccount` | `{"result":0}` | 성공 |
| 같은 이메일로 다시 | `{"result":6}` | UNIQUE 위반이 6번으로 (7.3.4) |
| `clientVersion` 없이 `Login` | `{"result":35,"accountId":0,"authToken":null,"clientUpdateUrl":"https://example.invalid/download"}` | 버전 칸에서 걸림 (7.3.6) |
| 없는 이메일 | `{"result":8,...}` (고치기 전에는 7) | 7.3.7의 1단계 |
| 틀린 비밀번호 | `{"result":8,...}` | 7.3.7의 3단계 |
| 올바른 로그인 | `{"result":0,"accountId":1536,"authToken":"…25자…","clientUpdateUrl":""}` | 성공 |

버전을 보내지 않은 요청이 **비밀번호가 맞아도** 35로 거절되는 것에 주목하자. `clientUpdateUrl`이 `example.invalid`인 것은 `appsettings.json`의 의도된 자리표시자다(LoginServer README가 배포 때 바꾸라고 적었다).

한글 비밀번호도 가입·로그인되는지 확인할 수 있다. 단 Windows의 Git Bash는 명령줄의 한글을 UTF-8이 아닌 코드 페이지로 넘겨 JSON이 깨지므로(그 결과 서버는 400을 돌려준다) **UTF-8 파일에 JSON을 써서** `--data-binary @파일`로 보내야 한다. 파일로 보냈을 때 `"가나다라마바사아"`(8자)로 가입과 로그인이 모두 `result:0`이었고, 서로 다른 한글 비밀번호(`"라마바가나다사아"`)는 8번이었다. **[직접 실행]**

### 실습 2. 검증 실패의 모양

```bash
P CreateAccount '{"email":"bad","password":"pass1234"}'
P CreateAccount '{"email":"book2@example.com","password":"short"}'
P CreateAccount '{}'
```

**[직접 실행]** 세 요청 모두 HTTP **400**이고 본문이 `ValidationProblemDetails`였다. `errors`는 각각 `{"Email":["E-mail is not valid"]}`, `{"Password":["PASSWORD MUST BE 8-64 CHARACTERS"]}`, `{"Email":["The Email field is required."],"Password":["The Password field is required."]}`였다. `result` 필드는 없다. `curl -w '%{http_code}'`로 상태 코드를 같이 보면 업무 오류(200)와 구분된다.

### 실습 3. Redis에 무엇이 남았나

로그인한 뒤 Redis를 본다(`<계정>`은 응답의 `accountId`).

```bash
R get login:<계정>
R ttl login:<계정>
R get login-generation:<계정>
```

**[직접 실행, 해시 저장으로 고치기 전]** `login:<계정>`은 JSON 한 덩어리였고 `AuthToken` 값이 로그인 응답의 `authToken`과 같았다. 이 부분은 고친 뒤에 다시 실행하지 않았고 코드로 읽은 대로 적는다. 지금은 `AuthToken` 값이 응답의 토큰이 아니라 그 토큰의 SHA-256 16진수(64자)여야 한다. `printf '%s' <응답의 authToken> | sha256sum`으로 계산한 값과 비교해 보면 된다. `LoginGeneration` 값은 `login-generation:<계정>`과 같았다. `ttl`은 로그인 직후 `86387`(초)이었다. 1일(86,400초)에서 몇 초 지난 값이다(7.3.9). `CharacterId`는 `0`, `NickName`은 `null`이다. 입장 전이라 채워지지 않았다.

### 실습 4. 다시 로그인하면 옛 토큰은 죽는다

```bash
P WorldList '{"accountId":<계정>,"authToken":"<첫 토큰>"}'
P Login '{"email":"book1@example.com","password":"pass1234","clientVersion":"1.3.1"}'
P WorldList '{"accountId":<계정>,"authToken":"<첫 토큰>"}'
R get login:<계정>
```

**[직접 실행]** 첫 `WorldList`는 `{"worldList":[{"name":"Development World 1","id":1,"channels":[]},{"name":"Development World 2","id":2,"channels":[]}],"result":0}`였다. 같은 계정으로 다시 로그인한 뒤에는 옛 토큰으로 부른 `WorldList`가 `{"result":2}`였고, `login:<계정>`에는 **새 토큰과 새 `LoginGeneration`**이 들어 있었다. `channels`가 빈 것은 Field 서버를 띄우지 않았기 때문이다(7.3.13).

### 실습 5. 열 번 틀리면 잠긴다

존재하지 않는 이메일로 10번 로그인해 본다(해시 계산 없이 `result:7`이 반복되는 것을 확인할 수 있다). 분당 30회 한도(실습 7) 안에서 해야 한다.

```bash
for i in 1 2 3 4 5 6 7 8 9 10; do P Login '{"email":"lock@example.com","password":"xxxxxxxx1","clientVersion":"1.3.1"}'; done
R keys 'login-*'
R ttl login-lock:lock@example.com
P CreateAccount '{"email":"lock@example.com","password":"pass1234"}'
P Login '{"email":"lock@example.com","password":"pass1234","clientVersion":"1.3.1"}'
```

**[직접 실행]** (고치기 전 관측: 없는 이메일이 7을 돌려주던 때다. 지금은 8이다.) 아홉 번은 `result:7`, **열 번째가 `result:31`**이었다. `login-lock:lock@example.com`이 생겼고 `ttl`은 `299`였다. 그다음 같은 이메일로 **계정을 만든 뒤** 올바른 비밀번호로 로그인해도 `result:31`이었다. 잠금이 계정이 아니라 **이메일 철자**에 걸려 있다는 것(7.3.8)과, 잠금이 비밀번호 확인보다 먼저라는 것을 함께 보여 준다. 또 `R keys`에는 계정이 없는 이메일에 대한 `login-failures:...`·`login-lock:...` 키가 보였다(7.3.8의 약점 2).

### 실습 6. 요청 락이 동시 요청을 거절한다

```bash
R set http-request:<계정> other ex 30
P WorldList '{"accountId":<계정>,"authToken":"<유효한 토큰>"}'
R del http-request:<계정>
P WorldList '{"accountId":<계정>,"authToken":"<유효한 토큰>"}'
```

**[직접 실행]** 락 키를 미리 심어 두자 `{"result":4}`였고, 지운 뒤에는 정상 응답이었다. 정상 요청이 끝난 뒤 `R exists http-request:<계정>`은 `0`이었다(`finally`가 풀었다). 실제 동시 요청 두 개를 보낸 것이 아니라 락 키를 심어 흉내 냈다.

### 실습 7. 유입 제한 429

1분 창이 막 시작된 직후 같은 IP로 `Login`을 33번 연달아 보낸다.

```bash
for i in $(seq 1 33); do curl -s -o /dev/null -w '%{http_code} ' -X POST localhost:25299/Login -H 'content-type: application/json' -d '{"email":"zzz@example.com","password":"legacypass1","clientVersion":"1.3.1"}'; done
```

**[직접 실행]** 앞의 **30개는 200, 그다음 3개는 429**였다. 429의 본문은 비어 있었다. 같은 시간대에 `/WorldList`는 계속 200이었다(전역 한도는 분당 600이고 Auth 정책과 별개다).

### 실습 8. 옛 해시가 로그인하며 새 해시로 바뀐다

SQLite 복사본에 옛 방식 계정 한 행을 넣는다. 해시는 `SHA-256(ASCII(솔트 + 비밀번호))`의 16진수다.

```python
import sqlite3, hashlib
c = sqlite3.connect("복사한-sqlite-폴더/account.db")
salt = "s" * 64
h = hashlib.sha256((salt + "legacypass1").encode("ascii")).hexdigest()
c.execute("insert into Account(Email,SaltValue,HashedPassword,HashAlgorithm,HashParams,HashVersion) values('old@example.com',?,?,'sha256','',1)", (salt, h))
c.commit()
```

그다음 `P Login '{"email":"old@example.com","password":"legacypass1","clientVersion":"1.3.1"}'`을 두 번 보내고 같은 행을 다시 조회한다.

**[직접 실행]** 두 번 모두 `result:0`이었고, 조회한 행은 솔트가 새 값(앞 8자 `977l91ho`)으로 바뀌고 `HashAlgorithm=pbkdf2-sha256`, `HashParams=iterations=210000`, `HashVersion=2`가 되어 있었다(당시 정책. 지금은 `iterations=600000`, `HashVersion=3`이다). 7.3.7의 점진 이전이 의도대로 동작한다.

### 실습 9. 단위 테스트

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~PasswordHashTests|FullyQualifiedName~LoginLockoutTests|FullyQualifiedName~LoginInputValidationTests|FullyQualifiedName~CheckAuthenticatedUserTests|FullyQualifiedName~ClientAccessTests"
```

**[직접 실행]** `통과! - 실패: 0, 통과: 25, 건너뜀: 0, 전체: 25`였다(필터에 포함한 다섯 클래스의 합계이고 `ClientAccessTests`는 이 장에서 코드만 인용했다). 이 장이 인용한 테스트는 `LoginLockoutTests`(잠금과 해시 계산 생략), `PasswordHashTests`(비ASCII 구분과 토큰 분포), `LoginInputValidationTests`(비밀번호 경계), `CheckAuthenticatedUserTests`(중복 키 거절)이다.

### 도전 과제

모두 **[코드에서 도출]**한 기대값이며 실행해 확인하지 않았다. 실행할 때는 반드시 되돌린다.

1. `Security.Iterations`를 600,000으로 올리고 `HashVersion`을 3으로 올리면, 이미 가입한 버전 2 계정의 로그인은 어떻게 되는가. (이 과제의 답을 코드에 반영했다. 행의 해시는 210,000회로 만든 것이므로 후보도 그 횟수로 계산해야 하며, `VerifyAccount`가 `HashParams`를 읽어 그렇게 한다. 읽는 코드를 빼면 **전원 비밀번호 불일치(8)**가 되는 것을 직접 확인해 보라.)
2. LoginServer의 `AccountRepository.VerifyAccount`가 예외를 던지게 만들고(예: 임시로 `throw`를 넣는다) 열 번 로그인하면 어떻게 되는가. 기대: 열 번째에 `result:31`이 되고, 예외를 뺀 뒤에도 5분 동안 정상 비밀번호가 31로 거절된다(7.3.8의 약점 1).
3. 이메일을 소문자로 정규화한다면 어디를 고쳐야 하는가. 후보: DTO(요청 단계), 서비스(업무 단계), 저장소(DB 단계). 이미 대소문자가 다른 두 계정이 존재하면 어떤 이전 절차가 필요한가.
4. `CheckAuthenticatedUser`의 토큰 비교를 `Security.HashesEqual`로 바꾸면 `UserInfo`가 `null`일 때 어떻게 동작해야 하는가.

---

## 7.7 정리와 다음 장 연결

- **계층은 폴더이자 의존 방향이다.** 컨트롤러는 호출만 하고, 서비스가 업무의 순서를 정하고, 저장소가 SQL과 Redis를 안다. 포트 덕에 DB·Redis 없이 순서를 시험한다.
- **비밀번호는 느린 해시로, 계정마다 다른 솔트로, UTF-8로, 상수 시간 비교로 저장한다.** 정책은 행마다 기록해 로그인 성공 순간에 새 방식으로 옮긴다.
- **로그인은 싼 검사를 위로, 비싼 검사를 아래로 둔 사다리다.** 잠긴 계정은 해시 계산조차 하지 않는다.
- **오류는 세 모양이다.** 업무 오류는 HTTP 200 + `result`, 입력 검증은 400, 유입 제한은 429다. 클라이언트는 HTTP 상태를 먼저 보고 그다음 `result`를 본다.
- **같은 Redis 장애에 보안 호출은 닫고 방어 장치는 연다.** 그 판단이 서비스를 지킬 때도 있고, 실제로는 닫힌 것과 같을 때도 있다.
- **로그인과 입장은 중복 정책이 다르다.** 로그인은 마지막이 이기고, 입장은 먼저 있던 쪽이 이긴다.

코드를 읽다 찾은 약점(PBKDF2 횟수 근거(600,000회로 고쳤다), DB 장애가 만드는 잠금, 로그아웃 부재와 하루 고정 만료(로그아웃과 설정 수명은 고쳤다), 이메일 정규화 부재, 문서와 코드의 어긋남. 토큰 평문 저장은 고쳤고 경위를 7.3.9에 적었다)은 숨기지 않고 7.3과 7.5절에 적었다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전망 위에 두고, 기록해 두는 것**이다.

다음 **8장**은 이 토큰으로 **월드와 캐릭터를 고르는** 과정이다. `CharacterList`와 `CreateCharacter`가 LoginServer에서 CharacterInfoServer를 거쳐 월드별 DBWorker까지 가는 길, 멱등 영수증으로 중복 생성을 막는 방법을 본다. 이 장의 `CheckAuthenticatedUser`가 넣어 준 `UserInfo`와 요청 락이 그 모든 요청 앞에 서 있다. **9장**은 이 장에서 요약만 한 Redis 쪽을 키 단위로 열어, 토큰·티켓·계정 lease가 어떤 수명을 갖는지 다룬다. 그리고 10장이 티켓을 쥔 클라이언트가 Gateway에 접속하는 이야기를 이어 간다.

**함께 읽을 문서**: [LoginServer HTTP API](../../LoginServer/docs/http-api.md), [LoginServer DB 스키마](../../LoginServer/docs/db-schema.md), [보안](../part7-operations/ch34-security-cheat.md), [아키텍처](../part1-start/ch03-architecture.md), [상용과의 차이](../../docs/production-gap.md), [용어집](../appendix/a-glossary.md).

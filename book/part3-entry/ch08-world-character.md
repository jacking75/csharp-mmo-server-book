# 8장 월드·캐릭터 생성과 선택

> 이 장은 로그인에 성공한 클라이언트가 **월드 목록**을 받는 순간에서 시작해, 캐릭터 하나를 **만들고, 고르고, 지우는** 과정을 따라간다. 겉으로는 버튼 몇 개지만 서버 안에서는 요청이 서버 세 개와 저장소 둘을 지나가고, 같은 요청이 두 번 와도 캐릭터가 두 개가 되면 안 된다. 그 보장이 어디서 오고, 어디서 새는지를 코드로 확인한다.

**먼저 알고 오면 좋은 것**: HTTP 요청·응답과 JSON, 관계형 DB의 표·기본 키·외래 키·트랜잭션(모르면 6장과 28장의 앞부분), LoginServer의 계정 생성과 로그인(7장). Redis는 캐시로만 나오므로 몰라도 읽을 수 있다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. `CreateCharacter` 요청 하나가 LoginServer, CharacterInfoServer, DBWorker를 거쳐 Game DB의 여러 표에 **한 번에** 기록되는 길과, 서버가 셋으로 나뉜 이유.
2. 멱등 영수증(`OperationReceipt`)이 "같은 요청이 두 번 반영되지 않게" 하는 방식과, 이 저장소에서 그 보호가 **어느 경로까지** 닿는가.
3. 닉네임 중복, 응답 유실, 중간 장애에서 사용자와 데이터에 일어나는 일, 그리고 이 저장소가 학습용으로 단순화한 곳과 코드에서 찾은 약점.

---

## 8.1 이 장에서 풀 문제

생성 화면에서 닉네임을 쓰고 "생성"을 누르면 새 캐릭터가 목록에 나타난다. 그 뒤에서 서버가 풀어야 할 질문은 다음과 같다.

- **이 요청을 보낸 사람이 정말 그 계정 주인인가?** 본문의 `accountId`는 믿을 수 없다. 인증을 통과한 뒤 서버가 기억하는 계정 정보만 쓴다.
- **클라이언트가 보낸 값을 믿어도 되는가?** 체형·직업·외형 코드는 클라이언트가 고른다. 없는 코드, 남의 직업 장비, 9글자 닉네임을 보낼 수 있다. 기준표와 대조해야 한다.
- **월드마다 DB가 따로면 요청이 어느 DB로 가는가?** 월드가 늘 때마다 LoginServer를 고치고 싶지 않다.
- **캐릭터 한 명이 여러 표에 걸쳐 있다.** 기본 정보, 외형, 아이템 28줄, 장비 7칸, 스킬, 위치가 모두 있어야 한다. 도중에 죽어도 "반쯤 만들어진 캐릭터"가 남으면 안 된다.
- **같은 요청이 두 번 오면?** 응답이 사라지면 재시도가 일어난다. 재시도가 캐릭터를 두 개 만들면 안 된다.
- **목록은 어디서 읽는가?** 로그인 직후 모두가 읽는다. 매번 DB를 치면 DB가 먼저 지친다.

앞의 세 질문은 설계의 문제이고 뒤의 세 질문은 **장애의 문제**다. 이 저장소의 목표는 "상용 서비스에 투입할 수 있는 품질"([AGENTS.md](../../AGENTS.md))이므로 이 장도 실패 경로에 분량을 쓴다.

> **앞 장 요약 (7장)**: 클라이언트는 `POST /CreateAccount`와 `POST /Login`으로 계정 번호와 `authToken`을 받는다. 이후 모든 API 요청은 본문에 두 값을 싣고, 미들웨어가 Redis의 토큰과 대조해 통과시킨 뒤 계정 정보를 `HttpContext.Items`에 담아 컨트롤러로 넘긴다. 이 장은 그 인증을 통과한 뒤의 일이다.

---

## 8.2 큰 그림

### 8.2.1 캐릭터 생성의 아홉 단계

파란 점이 지금 움직이는 패킷이다. 정지해서 봐도 번호 순서대로 읽힌다.

![캐릭터 생성 요청이 클라이언트에서 Game DB까지 갔다 돌아오는 아홉 단계](../images/ch08-create-flow.svg)

1. 클라이언트가 LoginServer에 `CreateCharacter`를 보낸다. 본문에는 월드, 닉네임, 체형, 직업, 외형 코드가 있다.
2. LoginServer가 인증과 형식을 확인하고 CharacterInfoServer에 `create`를 요청한다. 이때 **서버가 새 `RequestId`를 만든다**(8.3.5절, 이 장의 중심 약점).
3. CharacterInfoServer가 요청의 `WorldId`로 그 월드의 DBWorker를 골라 내부 HTTP로 전달한다.
4. DBWorker가 한 트랜잭션 안에서 영수증을 예약하고 여섯 개 표에 INSERT한다.
5. 커밋하면서 영수증에 응답 JSON을 저장한다.
6. DBWorker가 `Result = 0`과 새 `CharacterId`를 돌려준다.
7. CharacterInfoServer가 그 계정의 **목록 캐시를 지운다.**
8. CharacterInfoServer가 LoginServer에 성공을 알린다.
9. LoginServer가 클라이언트에 `{ "result": 0 }`을 돌려준다.

### 8.2.2 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **월드** | 독립된 게임 세계 하나. 월드마다 Gateway·Field·DBWorker·**Game DB가 따로** 있다 | Master DB `World` 표, `world.csv` |
| **Game DB** | 한 월드의 캐릭터 원본. DBWorker만 직접 읽고 쓴다 | MySQL(개발 기본은 SQLite) |
| **Master DB** | 기획 데이터(월드·기본 외형·장비·스킬·시작 스탯)의 원본. 모든 월드가 공유한다 | `data/master/*.csv` → DB |
| **CharacterInfoServer** | LoginServer와 월드별 DBWorker 사이의 내부 중계·목록 캐시 서버 | 내부 HTTP 25212 |
| **멱등 키** (`RequestId`) | 같은 명령을 다시 보내도 효과가 한 번이게 묶는 32자리 식별자 | 요청 DTO, `OperationReceipt.RequestId` |
| **영수증** (`OperationReceipt`) | 멱등 키, 요청 지문, 완료 응답을 보관한 DB 행 | Game DB |
| **소프트 삭제** | 행을 지우지 않고 `IsDelete = 1`로 표시하는 삭제 | `Character.IsDelete` |
| **generation** | 캐시 삭제가 있었는지 알아채는 단조 증가 번호 | CharacterInfoServer 메모리 |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다. 영수증은 가게 영수증과 같다. 같은 영수증 번호로 환불을 두 번 요구하면 "이미 처리됐다"고 답해야 한다.

### 8.2.3 왜 서버가 셋으로 나뉘었는가

요청의 길을 구조로 보면 다음과 같다.

![캐릭터 요청이 LoginServer, CharacterInfoServer, 월드별 DBWorker를 거쳐 Game DB에 닿는 구조](../images/ch08-call-path.svg)

LoginServer가 Game DB를 직접 열지 않는 데는 이유가 셋 있다.

1. **신뢰 경계.** LoginServer는 인터넷에 열린 서버다. 이 서버가 뚫렸을 때 캐릭터 생성·삭제와 GM 경로가 같이 열리면 안 된다. 그래서 DBWorker는 **호출자 역할**로 경로를 좁힌다. `/internal/characters/*`는 `character-info`와 `ops`만 부를 수 있고 Login은 DBWorker를 부를 키 자체를 갖지 않는다(8.3.6절에서 코드를 본다).
2. **월드 지도.** "월드 번호 → 그 월드의 DBWorker 주소" 표가 CharacterInfoServer 한 곳에만 있다. 월드가 늘 때 LoginServer는 건드리지 않는다. 코드 주석이 같은 이유를 적고 있다(`LoginServer/Infrastructure/CharacterInfo/GmClient.cs`의 클래스 주석).
3. **목록 캐시.** 로그인이 몰리는 시간에 캐릭터 목록 조회가 DBWorker와 DB를 직격하지 않도록 Character Redis가 받아 준다.

대가도 분명하다. 홉이 하나 늘고 **오류 코드가 각 홉에서 한 번씩 번역된다.** 번역이 거칠어 사용자에게 엉뚱한 오류가 나가는 경우가 실제로 있다(8.4절, 8.5절). CharacterInfoServer의 C# 코드는 모두 합쳐 175줄이고 하는 일은 "월드 선택, 캐시, 키 보관"뿐이다. 이만한 일에 프로세스를 따로 두는 것이 과한지는 판단이 갈릴 수 있다. 이 저장소는 신뢰 경계와 운영(배포·종료 순서)을 이유로 분리를 택했다.

### 8.2.4 요청이 읽고 쓰는 곳

생성 한 번이 어떤 기준표를 읽고 어떤 표에 쓰는지가 이 장의 가장 큰 지도다.

![캐릭터 생성 한 번이 Master DB에서 읽고 Game DB에 쓰는 표들](../images/ch08-create-data.svg)

기준표는 `data/master/*.csv`가 원본이고 정식 수입 절차로 Master DB에 들어간다([기획 데이터 파이프라인](../../docs/usage.md#data-pipeline), 23장). 오른쪽 일곱 표가 **한 트랜잭션**으로 묶인다는 점이 8.3.7절의 핵심이다.

---

## 8.3 코드 따라가기

### 8.3.1 월드 목록: 기획 자료가 월드를, 떠 있는 Field가 채널을 정한다

로그인에 성공한 클라이언트가 처음 받는 것이 월드 목록이다. 응답에는 월드 번호, 이름, **고를 수 있는 채널 번호**가 있다.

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

주석이 설계를 요약한다. **월드는 기획 자료(Master DB)가 정하고, 채널은 지금 떠 있는 Field가 정한다.** 둘의 변하는 속도가 다르다. 월드는 거의 안 변하므로 `MasterDataProvider`가 시작할 때 한 번 읽어 메모리에 둔다(클래스 주석: "시작 시 1회 적재"). 그래서 `world.csv`를 고쳐 Master DB에 반영해도 **LoginServer를 다시 띄우기 전에는 목록이 바뀌지 않는다.** 채널은 Field가 서비스 등록소(Redis)에 스스로 올리는 정보에서 요청마다 읽는다.

```csharp
public sealed class WorldChannelProvider(ServiceRegistry registry) : IWorldChannelProvider
{
    public IReadOnlyList<int> ChannelsOf(int worldId)
        => [.. registry.Lookup(worldId, "field").Select(field => field.ChannelId).Where(channel => channel > 0).Distinct().Order()];
```
*`LoginServer/Infrastructure/Discovery/WorldChannelProvider.cs:14-17`*

조회를 캐시하지 않는 이유가 클래스 주석에 있다. 캐시하면 "Field를 띄웠는데 목록에 안 나온다"가 캐시 수명만큼 이어져 무중단 증설의 요점을 잃는다. 결과로 `channels`가 **비어 있을 수 있다.** 그 월드의 Field가 하나도 안 떠 있다는 뜻이다(8.6절의 실행 결과). 월드 두 개는 `data/master/world.csv`에 있다.

```csv
WorldId,WorldName,GatewayIp,GatewayPort
1,Development World 1,127.0.0.1,25215
2,Development World 2,127.0.0.1,25217
```
*`data/master/world.csv:1-3`*

월드 한 줄은 "이름 + **Gateway 주소·포트**"다. 입장 때(8.3.11절) 이 주소가 클라이언트에 전달된다. 그 월드의 DBWorker 주소는 여기 없고 CharacterInfoServer의 설정과 서비스 등록소에 있다.

### 8.3.2 월드를 고른다: 서버는 선택을 기억하지 않는다

TestClient의 `WorldSelectScene`은 월드를 고르면 곧바로 그 월드의 캐릭터 목록을 요청한다. 고른 월드와 채널은 클라이언트의 `Ctx.Online`에 남아 이후 **모든 요청에 `worldId`로 실린다.** 서버는 선택을 기억하지 않고 요청마다 그 월드가 Master에 있는지 확인한다(`_master.TryGetWorldInfo`). 상태를 서버에 두지 않는 대신 검증을 매번 하는 선택이고, LoginServer를 여러 대 띄워도 월드 선택을 공유할 필요가 없다.

### 8.3.3 생성 기본값: 서버가 정한 모양을 클라이언트가 받아 간다

생성 화면이 열리면 클라이언트는 먼저 **기본값**을 요청한다(`POST /CharacterCreationDefaults`). 머리 모양 선택지와 기본 체형·직업을 서버가 알려 줘야 하기 때문이다. LoginServer의 서비스는 월드를 가리지 않고 `DefaultsAsync(1)`로 월드 1에 묻는다(주석: "Master DB는 모든 월드가 같은 기본 외형을 쓴다"). 실제 계산은 DBWorker가 Master DB를 읽어 한다.

```csharp
    public async Task<CharacterServiceResponse<CharacterDefaultsData>> DefaultsAsync(CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenReadAsync("Master", token);
            using var db = connections.CreateQueryFactory(connection);
            var looks = (await db.Query("CharacterBasicLook").Select("Code", "Type").GetAsync<BasicLook>()).ToArray();
            var codes = looks.GroupBy(x => x.Type).ToDictionary(group => group.Key, group => group.Min(x => x.Code));
            var hairStyles = (await db.Query("Item").WhereIn("Code", looks.Where(x => x.Type == 3).Select(x => x.Code))
                .Where("Type", "BasicLook").Select("Code", "Name", "ImageNumber").OrderBy("Code").GetAsync<HairStyleOption>()).ToArray();
            if (hairStyles.Any(x => x.ImageNumber is < 0 or > 4)) throw new InvalidDataException("지원하지 않는 머리 어셋 번호다.");
            if (!Enumerable.Range(1, 7).All(codes.ContainsKey)) return Fail<CharacterDefaultsData>(CharacterServiceResult.NotFound, 26);
            return Ok(new CharacterDefaultsData { HairStyles = hairStyles, BodyType = (byte)CharacterBodyType.Male, ClassCode = (byte)CharacterClassCode.Warrior, Eye = 0, Armor = codes[1], Helmet = codes[2], HairStyle = codes[3], Cloak = codes[4], Dress = codes[5], Pants = codes[6], Mustache = codes[7] });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<CharacterDefaultsData>(exception, nameof(DefaultsAsync), 26); }
    }
```
*`DBWorkerServer/CharacterRepository.cs:47-63`*

- **53~54행** 외형 종류(`Type`)마다 **가장 작은 `Code`**가 기본값이다. 종류는 1 갑옷, 2 투구, 3 머리, 4 망토, 5 드레스, 6 바지, 7 수염이다.
- **55~56행** 머리 선택지는 종류 3 코드 가운데 `Item` 표에 `BasicLook`으로 등록된 것이다.
- **57행** 머리 그림 번호가 0~4를 벗어나면 예외를 던진다. 클라이언트에 머리 그림이 다섯 장뿐인데 기획 데이터가 여섯 번째를 넣으면 **서버가 먼저 막는다.**
- **58행** 일곱 종류 중 하나라도 비면 `NotFound`이고 사용자에게는 오류 26이 된다.
- 체형은 `Male`, 직업은 `Warrior`로 **코드에 고정**이다. 직업은 기준표가 아니라 열거형에 있다.

```csharp
public enum CharacterBodyType : byte
{
    Male = 0,
    Female = 1,
}

public enum CharacterClassCode : byte
{
    Warrior = 0,
    Mage = 1,
    Archer = 2,
}
```
*`SharedProtocol/EquipmentDtos.cs:5-16`*

외형 기준표 `basic_look.csv`의 1001~1007이 종류별 기본이고 1008~1011이 머리 선택지다. 그래서 응답의 `hairStyles`는 다섯 개(기본 1003 + 1008~1011)다(8.6절). 직업이 열거형이라는 점은 8.5절의 약점과 이어진다. 직업 하나를 더하려면 열거형, DB 제약(`ClassCode IN (0, 1, 2)`), DTO 속성(`[Range(0, 2)]`), 클라이언트를 함께 고쳐야 한다.

### 8.3.4 생성 1단계: LoginServer가 입구에서 거른다

`POST /CreateCharacter`는 계정을 요청 본문이 아니라 **인증 뒤 컨텍스트**에서 꺼낸다.

```csharp
    [HttpPost]
    public async Task<PkCreateCharacterResp> Post(PkCreateCharacterReq request)
    {
        var userInfo = (UserInfo)HttpContext.Items[nameof(UserInfo)];
        var result = await _service.CreateAsync(userInfo.AccountId, request.WorldId, request.CreateCharacterInfo);
        return new PkCreateCharacterResp { Result = result };
    }
```
*`LoginServer/Api/Controllers/CreateCharacterController.cs:20-26`*

본문에도 `AccountId`가 있지만(`PkCreateCharacterReq`) 업무 처리는 쓰지 않는다. 남의 `accountId`를 적어도 소용없다. 요청 객체에는 ASP.NET Core의 **선언적 검증** 속성이 붙어 있다.

```csharp
public class CreateCharacterInfo
{
    [Required]
    [MinLength(1, ErrorMessage = "NICKNAME CANNOT BE EMPTY")]
    [StringLength(8, ErrorMessage = "NICKNAME CANNOT EXCEED 8 CHARACTERS")]
    public String Nickname { get; set; }

    [Range(0, 1)]
    public Byte BodyType { get; set; }

    [Range(0, 2)]
    public Byte ClassCode { get; set; }

```
*`LoginServer/Application/CreateCharacterInfo.cs:7-19`*

컨트롤러에 도달하기 전에 프레임워크가 이 속성을 검사한다. 닉네임이 9자이거나 직업이 7이면 서비스는 실행되지도 않고 **HTTP 400**이 나간다(8.6절). 속성은 형식만 보고 의미(이 코드가 존재하는가)는 서비스가 본다.

```csharp
    public async Task<ErrorCode> CreateAsync(Int64 accountId, Int32 worldId, CreateCharacterInfo info)
    {
        if (info is null || string.IsNullOrWhiteSpace(info.Nickname) || info.Nickname.Trim().Length > 8
            || !Enum.IsDefined((CharacterBodyType)info.BodyType) || !Enum.IsDefined((CharacterClassCode)info.ClassCode))
        {
            return ErrorCode.CreateCharacterFailException;
        }

        var lookError = _master.ValidateCharacterLook(info);
        if (lookError != ErrorCode.None) return lookError;

        if (!_master.TryGetWorldInfo(worldId, out _))
        {
            return ErrorCode.InvalidWorld;
        }

```
*`LoginServer/Application/Services/CreateCharacterService.cs:24-39`*

모두 **DB를 건드리기 전에** 끝나는 검사다. 첫 조건(**26~27행**)은 속성 검증과 겹치지만 이 서비스가 컨트롤러 밖에서 불려도 안전하게 한다. `ValidateCharacterLook`(`LoginServer/Infrastructure/MasterData/MasterDataProvider.cs:72`부터)은 외형 코드 일곱 개가 기준표에서 **올바른 종류**인지 하나씩 비교한다. 기준표에 없는 코드는 종류 0이 되어 어느 부위와도 일치하지 않으므로 존재하지 않는 코드는 첫 비교(갑옷)에서 걸리고, 오류 코드는 부위별로 18~24다. 마지막은 월드가 Master에 있는지(`InvalidWorld`, 25)다.

### 8.3.5 RequestId를 서버가 만든다: 이 장의 중심 약점

검사를 통과하면 CharacterInfoServer를 부른다.

```csharp
        // 닉네임 유일성이 현재의 재시도 안전망이다. 다음 Login API 프로토콜 개정에서 클라이언트 RequestId를 받는다.
        var response = await _characters.CreateAsync(worldId, accountId, info, Guid.NewGuid().ToString("N"));
        var errorCode = CharacterServiceErrorMapper.ToLoginError(response.Result, response.CharacterErrorCode);
        if (errorCode != ErrorCode.None)
        {
            _logger.LogError("[CreateCharacter] ErrorCode: {ErrorCode}", errorCode);
            return errorCode;
        }

        _logger.LogInformation("[CreateCharacter] AccountId: {AccountId}, WorldId: {WorldId}, Nickname: {Nickname}",
            accountId, worldId, info.Nickname);
        return ErrorCode.None;
    }
```
*`LoginServer/Application/Services/CreateCharacterService.cs:40-52`*

주석을 천천히 읽어야 한다. **"닉네임 유일성이 현재의 재시도 안전망이다. 다음 Login API 프로토콜 개정에서 클라이언트 RequestId를 받는다."** 그리고 코드는 `Guid.NewGuid().ToString("N")`으로 **요청마다 새 `RequestId`를 만든다.**

멱등 영수증(8.3.8절)은 "같은 `RequestId`가 두 번 오면 한 번만 반영한다"는 장치다. 그런데 `RequestId`가 호출마다 새로 만들어지면 **사용자가 버튼을 두 번 눌러도, 네트워크 재시도로 같은 요청이 두 번 와도 DBWorker에게는 서로 다른 요청**이다. 이 경로에서 중복을 실제로 막는 것은 영수증이 아니라 Game DB의 `Nickname UNIQUE`다.

> **"닉네임이 UNIQUE라서 중복 생성은 어차피 안 된다"는 말은 반만 맞다.** 데이터는 안전하다(캐릭터는 하나다). 하지만 사용자는 **첫 요청이 성공했는데도 두 번째 응답으로 오류를 받는다.** 영수증이 줄 수 있는 "두 번째도 성공으로 답한다"는 성질이 이 경로에는 없다(8.4.2절).

삭제(8.3.12절)도 같다. `DeleteCharacterService`에 거의 같은 주석이 있다. 영수증은 DBWorker에 완성되어 있고 **클라이언트가 `RequestId`를 보내도록 API를 개정하는 일이 남아 있다.** `CharacterInfoClient.PostAsync`(`LoginServer/Infrastructure/CharacterInfo/CharacterInfoClient.cs`)는 내부 키와 함께 요청을 보낸다. 키가 비면 호출하지 않고, HTTP 실패와 연결 끊김과 시한 초과를 모두 `Result = 7`(`DatabaseFailure`)로 뭉갠다. 이 값이 마지막에 오류 27(`CharacterServiceUnavailable`)이 된다.

### 8.3.6 CharacterInfoServer: 얇은 중계

CharacterInfoServer의 캐릭터용 엔드포인트는 다섯 개고 모두 같은 모양이다. 호출자 역할 헤더와 키를 한 쌍으로 대조하고 맞으면 서비스를 부른다.

```csharp
    bool Authorized(HttpRequest request) => options.AcceptedKeys.Matches(
        request.Headers[InternalSecurity.CallerHeader], request.Headers[InternalSecurity.KeyHeader]);
    IResult Denied() => Results.Unauthorized();
    app.MapPost("/internal/characters/list", async (HttpRequest h, CharacterListRequest r, CharacterInfoService s, CancellationToken t) => !Authorized(h) ? Denied() : Results.Ok(await s.ListAsync(r, t)));
```
*`CharacterInfoServer/Program.cs:57-60`*

코드 주석대로 키 비교는 **상수 시간**이라 몇 글자까지 맞았는지가 응답 시간으로 새지 않는다. 키가 없거나 틀리면 `401`이다. 월드를 고르는 곳이 `DbWorkerClient`다.

```csharp
    public async Task<CharacterServiceResponse<T>> PostAsync<T>(int worldId, string path, object request, CancellationToken token)
    {
        var world = options.Worlds.SingleOrDefault(x => x.WorldId == worldId);
        if (world is null) return new CharacterServiceResponse<T> { Result = (int)CharacterServiceResult.WorldMismatch };
        try
        {
            var client = clients.CreateClient(nameof(DbWorkerClient)); client.BaseAddress = new Uri(world.DbWorkerBaseUrl, UriKind.Absolute);
            using var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(request) };
            message.Headers.Add(InternalSecurity.KeyHeader, world.InternalKey);
            message.Headers.Add(InternalSecurity.CallerHeader, "character-info");
            using var response = await client.SendAsync(message, token);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>(cancellationToken: token) ?? new CharacterServiceResponse<T> { Result = 7 }
                : new CharacterServiceResponse<T> { Result = 7 };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            _logger.LogError(exception, "[DbWorkerClient.Post] DBWorker 호출 실패 WorldId: {WorldId} Path: {Path}", worldId, path);
            return new CharacterServiceResponse<T> { Result = 7 };
        }
    }
```
*`CharacterInfoServer/DbWorkerClient.cs:11-32`*

- **13~14행** 설정의 `Worlds`에서 월드 번호로 DBWorker를 찾는다. 없으면 `WorldMismatch`(2)이고 LoginServer 번역기에서 **27**이 된다. 개발 기본 `appsettings.json`에는 월드 1만 있어서 **월드 2를 고르면 27이 난다**(8.6절). 시작할 때 서비스 등록소가 이 주소를 덮어쓰며 설정은 "등록소가 아직 비어 있을 때 쓰는 씨앗"이다(`Program.cs` 주석).
- **26행** 호출자가 취소하면 다시 던지고 그 밖의 예외(시한 초과 포함)는 `Result = 7`로 바꾼다. 취소까지 삼키면 서버 종료가 지연된다(25장). `Program.cs`가 정한 `HttpClient` 시한은 **3초**이고, 이는 호출을 포기하는 것일 뿐 DBWorker의 작업을 되돌리지 않는다(8.4.2절).

DBWorker 쪽 문지기는 `Program.cs`의 미들웨어다. 구조도의 세 단계가 이 코드다.

```csharp
    bool AllowedFor(HttpRequest request)
    {
        string caller = request.Headers[InternalSecurity.CallerHeader].ToString();
        if (caller == InternalSecurity.OperatorRole) return true;
        if (request.Path.StartsWithSegments("/internal/gm") || request.Path.StartsWithSegments("/internal/characters"))
            return caller == "character-info";
        if (request.Path.StartsWithSegments("/internal/mail/send")) return false;
        return true;
    }
```
*`DBWorkerServer/Program.cs:96-104`*

앞쪽 `AllowedFor`가 호출자 역할로 경로를 좁힌다. `/internal/characters/*`는 `character-info`(그리고 `ops`)만 통과한다. **Gateway나 Field가 탈취되어도 그 키로 캐릭터를 만들거나 지울 수 없다.** 위 코드의 첫 줄은 `ops` 역할이면 모든 경로를 통과시킨다. 그래서 `ops` 키가 새면 이 경계가 무너진다. 예전 배포는 같은 `ops` 키를 모든 프로세스에 주었기 때문에 Gateway 하나가 뚫려도 DBWorker의 `ops` 경로를 부를 수 있었다. 지금은 배포 매니페스트가 종료 키를 서비스마다 나눠(`MMORPG_SHUTDOWN_KEY_DB_WORKER` 등) DBWorker의 `ops` 키는 DBWorker 프로세스만 갖는다. `AllowedFor` 코드는 그대로이고, 키를 나눠 준 것이 이 경계를 지킨다. 이어지는 미들웨어는 키가 틀리면 401, 역할이 틀리면 403을 내고, 동시 처리 슬롯(`DbRequestLimiter`, MySQL 64개·SQLite 8개)이 가득 차면 `503`과 `Overloaded`(8)를 낸다. 줄을 세우지 않고 거절한다([배압](../part6-concurrency/ch26-actor-queue-backpressure.md)). 그런데 `DbWorkerClient`는 **HTTP 상태가 성공이 아니면 본문을 읽지 않고 `Result = 7`을 돌려준다.** DBWorker가 알려 준 `Overloaded`가 `DatabaseFailure`가 되고 사용자에게는 27이 된다. 과부하와 장애를 구분할 수 없다(8.5절).

### 8.3.7 DBWorker의 생성 트랜잭션: 캐릭터는 전부 생기거나 전혀 안 생긴다

이제 장의 심장이다. DBWorker의 `CreateAsync`는 재시도 감싸개(8.3.9절) 안에서 `CreateAttemptAsync`를 부른다. 이 메서드를 네 토막으로 읽는다. 먼저 **입구 검사**와 **준비**다.

```csharp
    private async Task<CharacterServiceResponse<long>> CreateAttemptAsync(CharacterCreateRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || request.AccountId <= 0 || string.IsNullOrWhiteSpace(request.Character.Nickname)
            || request.Character.Nickname.Trim().Length > 8 || !Enum.IsDefined((CharacterBodyType)request.Character.BodyType)
            || !Enum.IsDefined((CharacterClassCode)request.Character.ClassCode))
            return Fail<long>(CharacterServiceResult.InvalidRequest, 14);
```
*`DBWorkerServer/CharacterRepository.cs:68-73`*

`RequestId`는 32자리 16진수여야 하고 계정은 양수, 닉네임·체형·직업은 유효해야 한다. LoginServer가 이미 거른 값을 **또 검사한다.** 내부 서버가 준 값도 믿지 않는다는 원칙(10장)이다.

```csharp
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            var defaults = await DefaultsAsync(token);
            if (defaults.Result != 0 || !SameLook(defaults.Data!, request.Character)) return Fail<long>(CharacterServiceResult.InvalidRequest, 14);
            var catalog = await EquipmentCatalogAsync(token);
            if (!CompleteCatalog(catalog)) return Fail<long>(CharacterServiceResult.NotFound, 26);
```
*`DBWorkerServer/CharacterRepository.cs:76-80`*

- **76행** `DatabaseWriteGate`는 SQLite일 때만 쓰기를 한 줄로 세운다(SQLite는 writer가 하나뿐이다). MySQL·PostgreSQL에서는 빈 열쇠다. 같은 코드가 세 DB에서 도는 방법의 한 예다(30장).
- **기본값을 다시 읽어 `SameLook`으로 대조한다.** 눈·갑옷·투구·망토·드레스·바지·수염은 **기본값과 같아야** 하고 머리만 선택지 다섯 중 하나면 된다. LoginServer의 검사("종류가 맞는가")보다 **엄격하다.** 종류는 맞지만 기본값이 아닌 코드는 LoginServer를 통과하고 여기서 `InvalidRequest`로 막혀 사용자에게 외형 오류(18~24)가 아닌 번역된 27이 간다(8.5절).
- **장비 기준표**가 일곱 칸 × 변형 셋으로 완전해야 한다(`CompleteCatalog`). 불완전한 기획 데이터면 `NotFound`(26)로 끝낸다. 장비가 반쯤 빈 캐릭터를 만드는 것보다 낫다.

그다음 트랜잭션이 열린다(`BeginWriteTransactionAsync`, 격리 수준은 `Serializable`이다. 읽고 쓰는 묶음이 겹쳐도 한 줄로 실행한 것과 같은 결과를 보장하는 가장 강한 선택이고 대가는 직렬화 실패와 재시도다. 닉네임 중복 자체는 격리 수준이 아니라 `UNIQUE`가 막는다. 28장). 세 번째 토막이 **실제 쓰기**다. `BasicAsync`가 Master `CharacterInfo`의 `Code = 0` 한 줄(시작 경험치·레벨·HP·골드)을 읽고 `InsertCharacterAsync`가 `Character` 행을 넣는다. 닉네임은 `Trim()`한 값이고 새 행의 키는 DB마다 다른 방식(`LAST_INSERT_ID()`, `last_insert_rowid()`, `RETURNING`)으로 받는다. 이어서 아이템과 장비다.

```csharp
            // 캐릭터 하나를 만드는 데 왕복이 50회를 넘던 자리다. 아이템 28줄을 한 줄씩 넣고
            // 그때마다 생성된 키를 따로 물었기 때문이다. 지금은 여러 줄 INSERT 한 번 + 키 조회 한 번이다.
            var appearanceCodes = new[] { fields.Dress, fields.Pants, fields.HairStyle, fields.Mustache, fields.Cloak, fields.Helmet, fields.Armor };
            var equippable = Equippable(catalog).Where(item => item.ImageNumber is >= 1 and <= 3).OrderBy(item => item.Slot).ThenBy(item => item.ImageNumber).ToList();
            await InsertCharacterItemsAsync(connection, transaction, id, [.. appearanceCodes, .. equippable.Select(item => item.Code)], token);
            var itemIdByCode = await CharacterItemIdsByCodeAsync(connection, transaction, id, [.. equippable.Select(item => item.Code)], token);
            var equipmentRows = Enum.GetValues<EquipmentSlotCode>().Select(slot => ((byte)slot,
                fields.ClassCode == (byte)CharacterClassCode.Archer && slot == EquipmentSlotCode.Shield
                    ? (object)DBNull.Value
                    : itemIdByCode[equippable.Single(item => item.Slot == (byte)slot && item.ImageNumber == fields.ClassCode + 1).Code])).ToList();
            await InsertCharacterEquipmentAsync(connection, transaction, id, equipmentRows, token);
```
*`DBWorkerServer/CharacterRepository.cs:91-101`*

- 주석이 성능 사고의 흔적이다. 처음에는 아이템 28줄을 한 줄씩 넣고 줄마다 생성된 키를 따로 물어 왕복이 50번을 넘었다. 지금은 **여러 줄 `INSERT` 한 번과 키 조회 한 번**이다. 트랜잭션 안의 왕복은 곧 잠금을 쥐고 있는 시간이다.
- 외형 코드 일곱 개가 아이템으로 먼저 들어가고 **장비 기준표의 장비 21개**(일곱 칸 × 변형 셋)가 이어져 28줄이다.
- 장비 일곱 칸마다 **그 직업의 변형**(`ClassCode + 1`번)을 장착한다. 궁수의 방패 칸만 `DBNull`이다. 소유는 21개, 장착은 일곱 개다.

이어서 `CharacterLook`(외형 값 여덟 개)과 `CharacterRuntime`이 들어간다.

```csharp
            await ExecuteAsync(connection, transaction, "INSERT INTO CharacterRuntime (CharacterId, MapId, PositionX, PositionY) VALUES (@id,1,1312,896)", token, ("@id", id));
```
*`DBWorkerServer/CharacterRepository.cs:104`*

`CharacterRuntime`의 맵 1과 좌표 (1312, 896)이 **SQL 문자열에 직접** 들어 있다. 시작 위치가 기획 데이터가 아니라 코드다(8.5절). 마지막 토막은 스킬, 영수증 완료, 커밋이다.

```csharp
            // 시작 레벨에서 이미 조건을 만족하는 스킬은 생성과 동시에 습득 상태로 만든다.
            await InsertCharacterSkillsAsync(connection, transaction, id, await StartingSkillsAsync(fields.ClassCode, basic.Level, token), token);
            var response = Ok(id, request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<long>(exception, nameof(CreateAsync), 14, request.RequestId); }
    }
```
*`DBWorkerServer/CharacterRepository.cs:105-114`*

시작 스킬은 Master `Skill` 표에서 `Enabled = 1`, `RequiredLevel <=` 시작 레벨, 이 직업(또는 공용 255)인 것이다. 마지막 세 줄이 순서를 정한다. **응답을 만들고 → 영수증에 저장하고 → 커밋한다.** 어디서든 예외가 나면 `catch`가 오류 응답을 만들고 트랜잭션은 커밋되지 않은 채 버려진다(`await using`이 닫으며 롤백한다).

> **롤백에 정리 코드가 필요 없다.** `CreateAttemptAsync`에는 `DELETE`가 한 줄도 없다. 실패하면 커밋하지 않으면 그만이고 일곱 개 표에 쓴 내용이 한꺼번에 사라진다. 반면 [DB 문서](../../LoginServer/docs/db-schema.md)는 "생성 실패 롤백만 하드 DELETE"라고 쓰는데 현재 코드에서 `Character`를 `DELETE`하는 줄은 찾지 못했다. 문서가 예전 구현을 말하고 있다(8.5절).

Game DB의 표 관계는 다음과 같다. 영수증 표는 어느 표와도 외래 키로 이어지지 않는다.

```mermaid
erDiagram
  Character ||--|| CharacterLook : "1대1 (PK=FK)"
  Character ||--|| CharacterRuntime : "1대1 (PK=FK)"
  Character ||--o{ CharacterItem : "소유"
  Character ||--o{ CharacterEquipment : "칸 7개"
  Character ||--o{ CharacterSkill : "습득"
  CharacterItem |o--o| CharacterEquipment : "장착 (UNIQUE)"
  OperationReceipt {
    char32 RequestId PK
    varchar Operation
    char64 PayloadHash
    longtext ResponseJson
    bigint CompletedAtUnixMs
  }
  Character {
    bigint CharacterId PK
    bigint AccountId
    varchar8 Nickname UK
    tinyint BodyType
    tinyint ClassCode
    tinyint IsDelete
  }
  CharacterRuntime {
    bigint CharacterId PK
    int MapId
    float PositionX
    float PositionY
    varchar OwnerId
    bigint OwnerEpoch
    bigint StateVersion
  }
```

표 정의는 마이그레이션에 있다. 닉네임 제약만 확인해 두자.

```sql
CREATE TABLE `Character` (CharacterId BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY, AccountId BIGINT NOT NULL CHECK (AccountId > 0), Nickname VARCHAR(8) NOT NULL UNIQUE, Exp INT NOT NULL, Level INT NOT NULL, Hp INT NOT NULL, Mp INT NOT NULL, LocationX INT NOT NULL, LocationY INT NOT NULL, Gold BIGINT NOT NULL, ChannelNum INT NOT NULL DEFAULT 1, IsStatus TINYINT NOT NULL DEFAULT 0 CHECK (IsStatus IN (0, 1)), IsDelete TINYINT NOT NULL DEFAULT 0 CHECK (IsDelete IN (0, 1))) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin;
```
*`database/migrations/mysql/game/0001_baseline.sql:1`*

`Nickname VARCHAR(8) NOT NULL UNIQUE`가 8.3.5절의 "유일한 안전망"이다. 표의 `COLLATE=utf8mb4_bin`은 **대소문자를 구분**한다는 뜻이라 `Robin`과 `robin`은 다른 닉네임이다(8.6절). 또 `UNIQUE`는 **삭제된 행에도** 걸려 있다(8.3.12절).

### 8.3.8 멱등 영수증: 같은 요청을 두 번 받아도 한 번만

트랜잭션 안에서 영수증을 다루는 함수가 셋 있다. 조회부터 본다.

```csharp
    private async Task<CharacterServiceResponse<T>?> ReceiptAsync<T>(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        await using var cmd = Command(c, t, "SELECT Operation,PayloadHash,ResponseJson FROM OperationReceipt WHERE RequestId=@id"); Add(cmd, "@id", id); await using var reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        if (reader.GetString(0) != operation || reader.GetString(1) != hash) return Fail<T>(CharacterServiceResult.RequestConflict, 29, id);
        return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(reader.GetString(2));
    }
```
*`DBWorkerServer/CharacterRepository.cs:292-298`*

없으면 `null`(처음 보는 요청)이다. 있는데 **종류나 지문(`PayloadHash`)이 다르면** `RequestConflict`(9)와 오류 29다. 같으면 **저장해 둔 응답 JSON을 되살려** 돌려준다. 지문은 요청 객체 전체를 JSON으로 만들어 SHA-256을 한 값이다(`Hash` 헬퍼가 `DBWorkerServer/CharacterRepository.cs`의 573행에 있다). 요청에 `RequestId`와 `AccountId`가 들어 있으므로 키·계정·닉네임 중 하나라도 다르면 지문이 다르다. 나머지 둘은 `ReserveReceiptAsync`(영수증 행을 먼저 `INSERT`해 **자리를 예약**한다. 응답은 빈 문자열이고 완료 시각은 0이다)와 `CompleteReceiptAsync`(작업 뒤 응답 JSON과 완료 시각을 저장한다)다.

예약을 **작업 전에** 하는 이유는 동시 요청이다. 같은 `RequestId`의 두 요청이 동시에 오면 둘 다 "영수증 없음"을 보고 둘 다 작업할 수 있다. 하지만 `RequestId`가 기본 키라 `INSERT`는 **한쪽만 성공한다.** 진 쪽은 `ReserveReceiptAsync`가 `false`를 받아 롤백하고 `DatabaseFailure`로 끝나며, 재시도하면 이긴 쪽의 완료된 영수증을 읽어 같은 응답을 받는다. 영수증은 로그가 아니라 **동시성 제어 장치**이기도 하다.

![같은 RequestId가 두 번 오는 네 가지 경우와 결과](../images/ch08-receipt-cases.svg)

이 장치는 테스트가 보증한다. DB 계약 검사는 같은 요청을 두 번 보내 응답과 캐릭터 번호가 같은지 확인한다.

```csharp
            var created = await repository.CreateAsync(request, CancellationToken.None);
            Require(created.Result == 0, "Hair style character creation failed.");
            var replay = await repository.CreateAsync(request, CancellationToken.None);
            Require(replay.Result == 0 && replay.Data == created.Data, "Hair creation replay was not idempotent.");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:588-591`*

`replay.Data == created.Data`는 **새 `CharacterId`가 생기지 않고 같은 번호를 돌려받았다**는 뜻이다. 영수증은 영원히 쌓이지 않는다. `OperationReceiptCleanup`이 한 시간마다 **14일이 지난** 영수증을 2,000행씩 나눠 지운다(보관 기간은 기술이 아니라 정산·고객 지원이 확인하는 시간이 정한 정책이다. [production-gap 3.2](../../docs/production-gap.md)). 재시도가 의미 있는 시간은 몇 초뿐이라 14일 안의 재시도는 모두 재생된다.

### 8.3.9 재시도와 오류 분류

DBWorker는 생성·삭제·저장 같은 쓰기를 **세 번까지 재시도**한다.

```csharp
    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)CharacterServiceResult.DatabaseFailure || attempt == 3)
            {
                return last;
            }

            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(RetryDelay(attempt), token);
        }

        return last!;
    }

    /// <summary>지수 백오프 + 지터. 같은 순간에 실패한 요청들이 한꺼번에 다시 몰리지 않게 한다.</summary>
    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20));
```
*`DBWorkerServer/CharacterRepository.cs:543-563`*

- **재시도 대상은 `DatabaseFailure`뿐이다.** 업무 오류는 다시 해도 같은 결과라 바로 돌려준다.
- 대기는 20ms, 40ms에 0~20ms의 무작위 값을 더한다(**지수 백오프와 지터**). 같은 순간에 실패한 요청들이 같은 순간에 되돌아와 다시 부딪히는 일을 흩어 준다.
- **다시 해도 안전한 이유가 롤백과 영수증이다.** 첫 시도가 중간에 실패했다면 모든 변경이 롤백되었으니 처음과 같고, 커밋까지 갔다면 두 번째는 영수증을 읽어 응답을 재생한다. **재시도의 안전성은 원자성 + 멱등에서 나온다.**

DB 예외를 업무 결과로 바꾸는 `FailFromDatabase`(`DBWorkerServer/CharacterRepository.cs:566`)의 주석이 의도를 적는다. **중복 키는 다시 걸어도 같은 결과이므로 재시도 대상인 `DatabaseFailure`로 뭉개지 않는다.** 그래서 곧바로 `RequestConflict`로 바꾼다. 문제는 **어떤 중복 키든** 이 이름이 된다는 점이다. 영수증 표의 `RequestId` 충돌도 `Character.Nickname` 충돌도 같은 이름이라, 닉네임이 겹친 사용자가 "요청 충돌"을 본다(8.4.1절).

### 8.3.10 목록과 캐시

목록 조회는 CharacterInfoServer가 먼저 Redis를 본다.

```csharp
    public async Task<CharacterServiceResponse<CharacterListData>> ListAsync(CharacterListRequest request, CancellationToken token)
    {
        var key = $"characters:{request.WorldId}:{request.AccountId}:list";
        var generation = _cacheGenerations.GetOrAdd(key, 0);
        if (!request.Refresh)
        {
            try { var cached = await redis.GetDatabase().StringGetAsync(key); if (cached.HasValue) { var value = JsonSerializer.Deserialize<CharacterServiceResponse<CharacterListData>>(cached.ToString()); if (value is not null) return value; } }
            catch (RedisException) { }
        }
        var result = await worker.PostAsync<CharacterListData>(request.WorldId, "/internal/characters/list", request, token);
        if (result.Result == 0 && generation == _cacheGenerations.GetOrAdd(key, 0))
        {
            try { await redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(result), TimeSpan.FromSeconds(options.CacheSeconds)); } catch (RedisException) { }
        }
        return result;
    }
```
*`CharacterInfoServer/CharacterInfoService.cs:12-27`*

- **14행** 키는 월드와 계정이다. 월드마다 목록이 다르다.
- **15행** 조회를 시작할 때 **지금의 generation을 기억해 둔다.**
- **16~19행** `Refresh`가 아니면 Redis를 먼저 보고 **Redis 예외는 삼킨다.** 캐시는 속도를 위한 것이지 정확성의 근거가 아니라서 Redis가 죽어도 목록은 나와야 한다. LoginServer는 `Refresh`를 한 번도 켜지 않으므로 이 옵션은 지금 쓰는 곳이 없다.
- **22~24행** **성공했고 generation이 그대로일 때만** 캐시에 쓴다. 수명은 `CacheSeconds`(기본 3초, 설정 검증이 1~10초로 제한한다).

generation은 느린 조회가 **이미 지워진 캐시를 되살리는** 경주를 막는다.

```mermaid
sequenceDiagram
  autonumber
  participant A as 목록 조회 A
  participant S as CharacterInfo 메모리
  participant R as Redis
  participant D as DBWorker
  A->>S: generation 읽기 (0)
  A->>D: 목록 조회 (느림)
  Note over A,D: 그 사이 같은 계정이 캐릭터를 하나 만든다
  S->>S: 생성 성공, generation 0 → 1
  S->>R: 캐시 삭제
  D-->>A: 만들기 전의 옛 목록
  A->>S: generation 다시 읽기 (1)
  Note over A: 0 ≠ 1 이라서 캐시에 쓰지 않는다
```

generation이 없다면 A가 옛 목록을 Redis에 써 넣어 방금 만든 캐릭터가 3초 동안 안 보인다. 삭제는 더 나쁘다. 지운 캐릭터가 되살아나 보이고 그 캐릭터로 입장을 시도하게 된다. 무효화(`InvalidateAsync`)는 `AddOrUpdate`로 번호를 올린 **뒤에** `KeyDeleteAsync`로 키를 지운다. 번호를 먼저 올려야 지우는 사이에 도착하는 느린 조회가 막힌다.

약점이 둘 있다. `_cacheGenerations`는 **프로세스 메모리의 사전**이고 항목을 지우는 곳이 없어서 목록을 조회한 모든 (월드, 계정) 쌍이 남아 계정 수만큼 늘어난다. 또 한 프로세스 안에서만 유효해서 CharacterInfoServer를 여러 대 띄우면 서로의 generation을 모른다. 3초 TTL이 최악의 불일치 시간을 제한하니 지금은 문제가 아니지만 8.5절에 적는다.

DBWorker의 목록 조회(`CharacterRepository.ListAsync`)는 `IsDelete = 0`이고 `IsStatus = 0`인 캐릭터를 읽고 외형을 `WhereIn`으로 **한 번에** 읽는다(N+1 회피). `IX_Character_Account (AccountId, IsDelete, IsStatus)` 색인이 이 질의를 위해 있다(`0008_indexes.sql`). 그런데 `IsStatus`는 **읽는 곳은 있고 쓰는 곳이 없다.** 어디서도 1로 바꾸지 않는, 지금은 쓰이지 않는 예약 열이다.

### 8.3.11 캐릭터를 고른다: 닉네임이 열쇠다

서버는 "선택"을 따로 기억하지 않는다. 선택은 **다음 요청에 담는 닉네임**이다. 선택 화면부터 보자.

```csharp
        if (Ui.Clicked(Ctx, CreateButton) && Ctx.Online.Characters.Count < PageSize)
            Ctx.Scenes.Change(new OnlineCharacterCreateScene(Ctx));
        else if (_selectedIndex >= 0 && Ui.Clicked(Ctx, DeleteButton)) StartDelete();
        else if (_selectedIndex >= 0 && Ui.Clicked(Ctx, EnterButton)) StartEntry();
```
*`TestClient/Scenes/OnlineCharacterSelectScene.cs:46-49`*

**생성 버튼은 목록이 세 개 미만일 때만** 눌린다(`PageSize`는 3). 월드당 캐릭터 세 개라는 규칙이 여기 있다. 서버 코드에는 이 한도를 검사하는 줄이 없다(8.4.4절).

입장을 요청하면 LoginServer의 `EnterFieldService`가 CharacterInfoServer에 `entry`를 묻는다. DBWorker의 `EntryAsync`는 `Character`와 `CharacterRuntime`을 묶어 **계정 + 닉네임 + 삭제 안 됨**으로 한 줄을 찾고 계정, 캐릭터 번호, 마지막 채널(`ChannelNum`), 마지막 맵(`MapId`)을 돌려준다. 입장할 곳을 정하는 최소한이다. LoginServer는 쿼리가 이미 계정으로 찾았는데도 `charInfo.AccountId != userInfo.AccountId`를 한 번 더 본다(`EnterFieldService`). 서로 다른 서버의 코드를 믿지 않는다는 방어다. 알아 둘 점이 둘 있다.

- 목록은 `IsStatus = 0`을 걸고 입장 조회는 걸지 않는다. 규칙이 두 곳에서 다르다. 열을 쓰지 않으니 지금은 안 드러나지만 누가 쓰기 시작하면 "목록에는 안 보이는데 입장은 된다"가 생긴다.
- **writer lease를 보지 않는다.** 이 캐릭터가 이미 다른 곳에서 쓰이는 중인지는 한참 뒤 Field가 `AcquireAsync`로 lease를 잡을 때(10장) `Busy`로 드러난다. 이른 단계는 "있는 캐릭터인가"만 묻고 "지금 쓸 수 있는가"는 마지막에 원자적으로 판정한다. 중간에 확인하면 확인과 사용 사이에 틈이 생긴다(27장).

이후 티켓 발급(9장)과 Gateway 입장(10장)이 이어지며 이 장은 거기까지 가지 않는다.

### 8.3.12 캐릭터를 지운다: 소프트 삭제와 닉네임의 운명

삭제도 닉네임으로 대상을 가리킨다. LoginServer는 **목록을 먼저 읽어** 닉네임에서 캐릭터 번호를 찾는다.

```csharp
        var character = list.Data.Characters.SingleOrDefault(x => x.Nickname == nickName);
        if (character is null) return ErrorCode.CharacterNotExist;
        // 다음 Login API 프로토콜 개정에서 클라이언트 RequestId를 받아 재시도도 같은 DB 영수증을 쓰게 한다.
        var response = await _characters.DeleteAsync(worldId, accountId, character.CharacterId, nickName, Guid.NewGuid().ToString("N"));
```
*`LoginServer/Application/Services/DeleteCharacterService.cs:38-41`*

목록에 없으면 `CharacterNotExist`(12)다. **남의 닉네임을 적어도 같은 오류다.** 목록은 내 캐릭터만 담으니 "없다"와 "남의 것이다"가 구분되지 않고, 존재 여부를 알려 주지 않는 좋은 성질이다. 주석대로 여기서도 `RequestId`를 새로 만든다. 실제 삭제는 DBWorker가 한다.

```csharp
            var rows = await ExecuteAsync(connection, transaction, "UPDATE Character SET IsDelete=1 WHERE CharacterId=@id AND AccountId=@account AND Nickname=@name AND IsDelete=0 AND NOT EXISTS (SELECT 1 FROM CharacterRuntime WHERE CharacterId=@id AND OwnerId IS NOT NULL)", token, ("@id", request.CharacterId), ("@account", request.AccountId), ("@name", request.NickName));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<object>(CharacterServiceResult.OwnershipMismatch, 16, request.RequestId); }
```
*`DBWorkerServer/CharacterRepository.cs:131-132`*

핵심은 `UPDATE`의 `WHERE`다. `CharacterId`, `AccountId`, `Nickname`이 **모두** 맞아야 하고(소유 확인이 SQL 안에 있어 확인과 변경 사이에 틈이 없다) `IsDelete = 0`이어야 하며(이미 지운 캐릭터는 0행) `NOT EXISTS (... OwnerId IS NOT NULL)`로 **접속 중인 캐릭터를 지우지 못하게** 한다. 갱신이 1행이 아니면 롤백하고 `OwnershipMismatch`(4)를 돌려준다. 삭제 표시는 `Character`, `CharacterLook`, `CharacterItem`에만 하고 `CharacterEquipment`·`CharacterSkill`·`CharacterRuntime`은 그대로 둔다. 소프트 삭제라 복구가 쉽다.

여기에도 약점이 둘 있다. 첫째, `OwnershipMismatch`는 번역기에 매핑이 없어 **27**이 된다. 접속 중이라 못 지운다는 사실이 "서비스 사용 불가"로 보인다. 둘째, `OwnerId IS NOT NULL`만 보고 **lease가 만료됐는지는 보지 않는다.** Field가 비정상 종료해 lease를 반납하지 못하면 `OwnerId`가 남고 그 캐릭터는 누군가 다시 입장했다 정상 퇴장해 `OwnerId`를 비울 때까지 **지울 수 없다.** 코드에서 도출한 이 약점은 개발 DB에서 잔류 lease를 흉내 내어 실제로 확인했다(8.6절). 번역기를 보면 접힘의 규칙이 분명하다.

```csharp
    public static ErrorCode ToLoginError(int result, int characterErrorCode = 0) => result switch
    {
        0 => ErrorCode.None,
        (int)CharacterServiceResult.NotFound => ErrorCode.CharacterNotExist,
        (int)CharacterServiceResult.Busy or (int)CharacterServiceResult.VersionConflict => ErrorCode.CharacterBusy,
        (int)CharacterServiceResult.InvalidRequest when characterErrorCode == 29 => ErrorCode.InvalidRequestId,
        (int)CharacterServiceResult.RequestConflict => ErrorCode.InvalidRequestId,
        _ => ErrorCode.CharacterServiceUnavailable,
    };
```
*`LoginServer/Application/CharacterServiceErrorMapper.cs:8-16`*

아는 것(`NotFound`, `Busy`, 요청 ID 오류)만 구체적으로 번역하고 나머지는 "서비스 사용 불가"로 접는다. 새는 정보가 적다는 장점이 있지만 **사용자가 할 수 있는 일이 다른 오류까지 한 코드로 접힌다.**

| DBWorker가 말한 것 | 사용자가 받는 코드 | 실제 원인 |
| --- | --- | --- |
| `RequestConflict`(9) | 29 `InvalidRequestId` | 닉네임이 이미 있다 / 같은 키에 다른 내용 |
| `OwnershipMismatch`(4) | 27 `CharacterServiceUnavailable` | 접속 중이거나 lease가 남아 삭제 불가 |
| `Overloaded`(8), HTTP 503 | 27 | DB 슬롯이 가득 찼다 |
| `WorldMismatch`(2), `InvalidRequest`(1) | 27 | 설정에 없는 월드 / 기본값과 다른 외형 |

캐릭터의 생애를 상태도로 정리하면 삭제와 닉네임의 관계가 분명하다.

```mermaid
stateDiagram-v2
  [*] --> 활성: 생성 성공 (닉네임 점유)
  활성 --> 접속중: 입장 성공 (writer lease)
  접속중 --> 활성: 정상 퇴장 (lease 반납)
  접속중 --> 잔류lease: Field 비정상 종료
  잔류lease --> 접속중: 다른 입장이 만료된 lease를 인계
  활성 --> 삭제됨: 삭제 (IsDelete=1)
  접속중 --> 접속중: 삭제 시도는 거절
  잔류lease --> 잔류lease: 삭제 시도는 거절 (OwnerId가 남음)
  삭제됨 --> [*]: 행은 남고 닉네임은 계속 점유
```

삭제된 행에도 `Nickname UNIQUE`가 걸려 있으므로 **삭제한 닉네임은 다시 못 쓴다.** 지운 닉네임으로 새로 만들면 8.6절처럼 29가 난다. 재사용이 필요하면 삭제 시각을 넣어 유일 제약에 포함하거나 지울 때 이름을 바꾸는 방법이 있고, 어느 쪽이든 운영 정책이 먼저다. 이 저장소는 정하지 않았다.

---

## 8.4 실패했을 때 일어나는 일

| 상황 | 사용자가 받는 것 | 데이터에 남는 것 | 근거 |
| --- | --- | --- | --- |
| 닉네임이 이미 있다 | 오류 29 | 없음(롤백) | 실행 확인 |
| 닉네임 9자, 직업 7 | HTTP 400 | 없음 | 실행 확인 |
| 존재하지 않는 외형 코드 | 오류 20(부위별 18~24) | 없음 | 실행 확인 |
| 설정에 없는 월드 | 오류 27 (Master에 없으면 25) | 없음 | 실행 확인 |
| 같은 생성의 재시도 | 오류 29 | 캐릭터 1개 | 실행 확인 |
| 접속 중·잔류 lease인 캐릭터 삭제 | 오류 27 | 없음 | 잔류 lease 실험 |
| DBWorker 응답이 3초 안에 안 옴 | 오류 27 | **반영됐을 수도 있다** | 코드에서 도출 |
| 응답 후 캐시 삭제 전 장애 | 정상 응답 | 낡은 목록 최대 3초 | 코드에서 도출 |

### 8.4.1 닉네임이 이미 있다

가장 흔한 실패를 끝까지 따라가 보자. LoginServer의 검사는 모두 통과한다(닉네임이 겹치는지는 모른다). DBWorker가 트랜잭션을 열고 영수증을 예약하고 `Character` 행을 `INSERT`하는 순간 `UNIQUE` 위반이 난다. `FailFromDatabase`가 `DuplicateKey`로 분류해 `RequestConflict`(9)로 바꾸고, **예약한 영수증도 같은 트랜잭션이므로 사라진다.** 번역기가 9를 `InvalidRequestId`(29)로 바꾸면 TestClient는 "요청이 실패했다. 오류 코드: 29"만 보여 준다(`LoginApiClient.PostAsync`).

데이터는 안전하지만 **메시지가 거짓이다.** 닉네임 중복에 요청 ID 오류가 나간다. 운영 비용도 있다. DBWorker는 이 정상적인 업무 상황을 **`[ERR]` 로그와 예외 스택**으로 남긴다(실제 로그에서 확인했다). 사용자 실수가 오류 로그를 올려 정말 오류인 로그를 가린다. 상용이라면 전용 결과 코드와 `Information` 로그여야 한다. 고칠 때 주의할 점도 있다. DB 계약 검사가 이 동작을 "즉시 업무 오류"로 못박고 있어 기대값을 함께 바꿔야 한다.

```csharp
        var duplicate = await CreateCharacterResponseAsync(repository, 1, accountId + 1, nickname);
        Require(duplicate.Result == (int)CharacterServiceResult.RequestConflict,
            $"error classification: duplicate nickname was not an immediate business error: {duplicate.Result}.");
```
*`tests/ImplementationChecks/DatabaseContractVerification.cs:967-969`*

### 8.4.2 응답이 사라진 뒤의 재시도

가장 어려운 질문이다. **생성은 성공했는데 응답이 사용자에게 닿지 못하면?**

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant L as LoginServer
  participant I as CharacterInfo
  participant D as DBWorker
  C->>L: CreateCharacter Robin
  L->>I: create (RequestId = R1)
  I->>D: create (R1)
  D->>D: 트랜잭션 커밋 (캐릭터 생성됨)
  D--xI: 응답 유실 (3초 시한 초과)
  I-->>L: Result 7 (DatabaseFailure)
  L-->>C: 오류 27
  Note over C: 사용자는 실패로 안다. 다시 시도한다
  C->>L: CreateCharacter Robin
  L->>I: create (RequestId = R2, 새로 만든다)
  I->>D: create (R2)
  D-->>I: 닉네임 중복 → RequestConflict
  I-->>L: Result 9
  L-->>C: 오류 29
```

**데이터는 맞다.** 캐릭터는 하나고 `UNIQUE`가 두 번째를 막았다. 문제는 사용자가 보는 것이다. 첫 응답은 "서비스 사용 불가(27)", 재시도는 "요청 ID 오류(29)"인데 사실 **캐릭터는 이미 만들어져 있다.** 사용자는 "만들어지지 않는다"고 생각해 닉네임을 바꿔 다시 만들고, 그러면 캐릭터가 두 개가 된다. `RequestId`가 이어졌다면 두 번째 요청은 **성공으로 답했을 것이다**(8.3.8절의 ②). 해법은 코드 주석이 말하는 "다음 Login API 프로토콜 개정"이다. 클라이언트가 생성마다 GUID를 만들어 재시도에 같은 값을 쓰고 LoginServer가 그 값을 DBWorker까지 전달하면 4번째 요청이 영수증을 만나 `Result = 0`을 재생한다. 아직 하지 않았고 하려면 **API 호환성(4장의 규칙)을 함께 다뤄야 한다.**

세 번째 줄의 "3초 시한 초과"는 DBWorker의 작업을 되돌리지 않는다. `HttpClient`가 호출을 포기하면 연결이 닫히고 DBWorker의 요청 취소 토큰이 신호를 받는다. 커밋 전이면 중간에 끊겨 롤백되고 커밋이 끝났다면 되돌릴 수 없으며 **호출한 쪽은 어느 쪽인지 알 수 없다.** 코드에서 도출한 설명이고 일부러 재현하지는 않았다.

### 8.4.3 생성 도중 무엇이 죽는다

DBWorker가 트랜잭션 도중 죽으면 롤백되어 **반쯤 만들어진 캐릭터도 영수증도 없다.** 커밋 직후·응답 전에 죽으면 캐릭터와 영수증이 있고 응답만 유실되어 8.4.2의 시나리오가 된다. CharacterInfoServer가 응답을 받고 캐시를 지우기 전에 죽으면 목록 캐시가 최대 3초 낡을 뿐이다. LoginServer나 CharacterInfoServer가 DBWorker 호출 전에 죽으면 아무 일도 없었던 것이다. 캐릭터가 일곱 개 표에 걸쳐 있어도 한 트랜잭션이라 중간 상태가 밖으로 보이지 않는다. 정상 경로가 성공하고 TTL이 실패를 받는 모양은 10장과 같다.

### 8.4.4 한도를 넘는 생성

클라이언트는 세 개를 넘겨 만들지 않지만 서버는 그것을 모른다. 클라이언트를 거치지 않는 API 호출로 **같은 월드에 캐릭터를 다섯 개** 만들었고 모두 성공했다(8.6절). 한도를 서버가 집행하지 않으므로 클라이언트를 직접 만든 사용자는 한 계정으로 캐릭터를 계속 늘릴 수 있다. 행이 늘고 목록 응답이 커지는 데 서버가 제동을 걸 곳이 없다. 한도는 서버가 정하고 집행해야 하는 값이다.

---

## 8.5 이 저장소가 단순화한 것과 못 한 것

이 장의 코드는 학습용이지만 상용 품질을 목표로 한다([AGENTS.md](../../AGENTS.md)). 부족한 곳은 부족하다고 적는다. 전체 목록은 [production-gap](../../docs/production-gap.md)에 있고 아래는 이 장의 코드를 읽다 찾은 것이다. 앞의 여섯 줄은 8.6절에서 실제로 재현했다.

| 항목 | 현재 상태 | 상용이라면 |
| --- | --- | --- |
| 생성·삭제의 `RequestId` | LoginServer가 호출마다 새로 만든다. 영수증은 이 경로의 재시도를 못 막고 닉네임 `UNIQUE`가 대신 막는다. 재시도하면 성공했는데도 오류를 받는다(8.4.2). 코드 주석이 이 한계를 적어 두었다 | 클라이언트가 멱등 키를 만들어 보내고 DBWorker까지 전달(API 개정과 구버전 호환 계획 필요) |
| 오류 번역 | `RequestConflict`→29, `OwnershipMismatch`·`Overloaded`·`WorldMismatch`·외형 불일치→27로 접힌다. 닉네임 중복에 "요청 ID 오류"가 나가고 정상 상황이 `[ERR]` 로그와 스택으로 남는다 | 사용자가 할 수 있는 일마다 코드를 나누고 업무 오류는 `Information` 로그 |
| 계정당 캐릭터 한도 | 클라이언트 화면(3개)에만 있다. 서버는 다섯 개까지 만들어졌다 | 생성 트랜잭션 안에서 개수를 세어 서버가 집행 |
| 닉네임 규칙 | 길이만 본다(`Trim()` 뒤 8, UTF-16 단위). 허용 문자·금칙어·정규화가 없다. TestClient는 12글자까지 입력받아 9~12글자는 서버가 400으로 거절한다 | 허용 문자 집합, 금칙어, 유니코드 정규화, 한도 일치 |
| 삭제한 닉네임 | `UNIQUE`가 삭제된 행에도 걸려 **재사용되지 않는다**. 삭제된 행을 정리하는 절차도 없다 | 재사용·보관 정책을 정하고 제약과 정리 작업에 반영 |
| 삭제와 잔류 lease | `OwnerId IS NOT NULL`만 본다. lease가 만료됐어도 `OwnerId`가 남으면 삭제가 막힌다 | `LeaseExpiresAtUnixMs`까지 DB 시각으로 판정 |
| 시작 위치 | `CharacterRuntime`의 맵 1·좌표 (1312, 896)이 SQL에 박혀 있다. Master의 `LocationX/Y`는 `Character`에 기록만 되고 **어디서도 읽히지 않는다** | 시작 위치도 기획 데이터 한 곳에서 읽는다 |
| 기준표 읽기 | 생성 한 번에 Master DB를 다섯 번 읽는다(기본값 둘, 장비, 시작 스탯, 스킬). 캐시가 없는 대신 기획 데이터 변경이 바로 반영된다 | 시작 시 적재 + 변경 알림 |
| 직업이 열거형 | 직업 추가가 열거형·DB `CHECK`·DTO 속성·클라이언트 네 곳을 고치는 일이다 | 직업을 기획 데이터 행으로 두고 검사는 표를 참조 |
| 월드 1 고정과 갱신 | 기본값은 월드 1에만 묻고(주석: 월드별 Master가 생기면 확장), 월드 목록은 시작 시 1회 적재라 월드를 더하려면 LoginServer를 다시 띄운다 | 월드별 기준이 필요해질 때 확장, 운영 중 갱신 경로 |
| `IsStatus` | 목록은 `IsStatus = 0`만 읽고 입장 조회는 보지 않는다. 쓰는 곳은 없다 | 쓰지 않으면 열을 없애거나 두 질의를 일치시킨다 |
| generation 사전 | 항목이 지워지지 않아 계정 수만큼 늘고 한 프로세스 안에서만 유효하다 | 만료가 있는 구조 또는 Redis 쪽 원자 연산 |

**문서와 코드가 다른 곳**도 적는다. 이 장은 문서를 고치지 않고 불일치를 알린다.

- [DB 문서](../../LoginServer/docs/db-schema.md)는 "생성 실패 롤백만 하드 DELETE"라고 쓰지만 코드에 `Character`를 `DELETE`하는 줄이 없다. 생성은 한 트랜잭션이고 실패하면 커밋하지 않을 뿐이다.
- [HTTP API 문서](../../LoginServer/docs/http-api.md)는 29를 "요청 ID 형식 오류"로만 적지만 닉네임 중복도 29다. 삭제 항목의 "주요 오류: 11 소유 계정 불일치"와 달리 실제로는 없는 닉네임이 12, 접속 중이면 27이다. 생성 기본값 항목은 "체형과 직업만 선택한다"고 하지만 코드는 **머리 모양도** 다섯 개 중에서 고르게 한다(`SameLook`).

숫자(3초 시한, 3회 재시도, 3초 캐시, 14일 보관, 슬롯 64·8개)는 코드의 **현재 기본값**이다. 이 장에서는 부하를 측정하지 않았고 처리량 숫자를 인용하지도 않았다.

---

## 8.6 직접 해 보기

> **이 절의 표시.** **(실행 확인)**은 집필 중 직접 실행해 얻은 결과다. 환경은 Windows, Debug 빌드, SQLite, Redis(WSL, 6390 포트)이고 서버는 `Start-MinimalServers.ps1`로 월드 1만 띄웠다. **(기대값)**은 코드에서 도출했을 뿐 실행하지 않은 것이다. 번호·토큰·시각은 실행마다 다르다.

준비는 [프로젝트 사용 안내](../../docs/usage.md)를 따른다. Redis가 `6379`가 아니면 `MMORPG_REDIS`에 `주소:포트`를 지정한다.

```powershell
dotnet build MMORPG.slnx -c Debug
$env:MMORPG_REDIS = "127.0.0.1:6390"
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")
./tools/local/Start-MinimalServers.ps1 -SkipChecks
```

끝나면 **같은 세션에서** `./tools/local/Stop-Servers.ps1`로 내린다. 아래 `curl`은 Git Bash 기준이고 LoginServer는 `127.0.0.1:25211`이다. `A`와 `T`는 로그인 응답의 `accountId`와 `authToken`, `B`는 `http://127.0.0.1:25211`이다.

### 실습 1. 월드 목록과 생성 기본값 (실행 확인)

```bash
curl -s -X POST $B/CreateAccount -H 'Content-Type: application/json' -d '{"email":"book8@example.com","password":"pass12345"}'
curl -s -X POST $B/Login -H 'Content-Type: application/json' -d '{"email":"book8@example.com","password":"pass12345","clientVersion":"1.3.1"}'
curl -s -X POST $B/WorldList -H 'Content-Type: application/json' -d "{\"accountId\":$A,\"authToken\":\"$T\"}"
curl -s -X POST $B/CharacterCreationDefaults -H 'Content-Type: application/json' -d "{\"accountId\":$A,\"authToken\":\"$T\"}"
```

월드 목록의 실제 응답이다. **월드 2의 `channels`가 비어 있다.** 최소 구성이 월드 1의 Field만 띄웠기 때문이다(8.3.1절).

```json
{"worldList":[{"name":"Development World 1","id":1,"channels":[1]},{"name":"Development World 2","id":2,"channels":[]}],"result":0}
```

기본값 응답은 `hairStyles` 다섯 개(1003, 1008~1011)와 `bodyType` 0, `classCode` 0, 외형 코드 1001~1007 중 종류별 최소값이었다(8.3.3절과 같다).

### 실습 2. 생성, 닉네임 중복, 검증 사다리 (실행 확인)

```bash
mk() { echo "{\"accountId\":$A,\"authToken\":\"$T\",\"worldId\":$4,\"createCharacterInfo\":{\"nickname\":\"$1\",\"bodyType\":$2,\"classCode\":$3,\"eye\":0,\"hairStyle\":${5:-1008},\"mustache\":1007,\"cloak\":1004,\"pants\":1006,\"dress\":1005,\"armor\":1001,\"helmet\":1002}}"; }
cc() { curl -s -X POST $B/CreateCharacter -H 'Content-Type: application/json' -d "$1"; echo; }
cc "$(mk Robin 1 2 1)"; cc "$(mk Robin 1 2 1)"; cc "$(mk robin 1 2 1)"
```

체형 1(여성), 직업 2(궁수)의 `Robin`을 만든다. 결과는 `{"result":0}`, `{"result":29}`, `{"result":0}`이다. 같은 닉네임은 29이고 대소문자만 다르면 별개다(`utf8mb4_bin`). DBWorker 로그에는 두 번째 요청의 `Kind: DuplicateKey` 오류와 예외 스택이 `[ERR]`로 남는다(8.4.1절). 값을 하나씩 망가뜨리면 **어느 층이 거절하는지** 드러난다.

| 보낸 값 | 실제 결과 | 거절한 층 |
| --- | --- | --- |
| 닉네임 `Robin1234`(9자) | HTTP 400, `NICKNAME CANNOT EXCEED 8 CHARACTERS` | 선언적 검증(8.3.4) |
| `classCode: 7` | HTTP 400, `The field ClassCode must be between 0 and 2.` | 같은 층 |
| `hairStyle: 2101`(모자 코드) | `{"result":20}` | `ValidateCharacterLook` |
| `worldId: 9` | `{"result":25}` | Master의 월드 목록 |
| `worldId: 2`(최소 구성) | `{"result":27}` | CharacterInfo의 `DbWorkerClient` |
| 닉네임 `" Pad "` | `{"result":0}`, 목록의 이름은 `Pad` | `Trim()` 뒤 저장 |

400 응답에는 `result` 필드가 없다. `ProblemDetails` 형식이라 TestClient는 "HTTP 400"만 표시한다. 같은 서버가 오류 모양을 두 가지 갖는다.

### 실습 3. 영수증 재생을 직접 보기 (실행 확인)

LoginServer를 거치면 `RequestId`가 매번 달라지므로 **CharacterInfoServer의 내부 API를 직접** 부른다. 로컬에서는 `login` 키가 기본 키에서 유도된다.

```powershell
$e = ./tools/local/Get-InternalKeyEnvironment.ps1 -BaseKey $env:MMORPG_INTERNAL_KEY
$e["CharacterInfo__InternalKeys__login"]   # X-Internal-Key 값
```

```bash
K=위에서_얻은_login_키
newid() { python -c "import uuid;print(uuid.uuid4().hex)"; }
body() { echo "{\"worldId\":1,\"accountId\":102,\"requestId\":\"$1\",\"character\":{\"nickname\":\"$2\",\"bodyType\":0,\"classCode\":0,\"eye\":0,\"hairStyle\":1008,\"mustache\":1007,\"cloak\":1004,\"pants\":1006,\"dress\":1005,\"armor\":1001,\"helmet\":1002}}"; }
ci() { curl -s -X POST http://127.0.0.1:25212/internal/characters/create -H "X-Internal-Key: $K" -H "X-Internal-Caller: login" -H 'Content-Type: application/json' -d "$1"; echo; }
RID=$(newid)
ci "$(body $RID Replay1)"; ci "$(body $RID Replay1)"; ci "$(body $RID Replay2)"; ci "$(body $(newid) Replay1)"
```

실제 응답이다. 요청 ID와 캐릭터 번호는 실행마다 다르다.

```text
{"result":0,"characterErrorCode":0,"requestId":"4874...","data":6}      처음: 캐릭터 6 생성
{"result":0,"characterErrorCode":0,"requestId":"4874...","data":6}      같은 요청: 같은 번호를 돌려받는다
{"result":9,"characterErrorCode":29,"requestId":"4874...","data":0}     같은 키, 다른 내용: RequestConflict
{"result":9,"characterErrorCode":14,"requestId":"10a4...","data":0}     새 키, 같은 닉네임: UNIQUE 위반
```

둘째 줄이 8.3.8절의 ②다. 셋째와 넷째가 모두 `result 9`이고 `characterErrorCode`(29와 14)로만 구분된다. 번역기가 보는 것도 그 숫자다. LoginServer를 거친 재시도는 둘째 줄이 아니라 **넷째 줄**이 되며 실습 2의 둘째 결과(29)가 그것이다.

### 실습 4. 만들어진 행 들여다보기 (실행 확인)

SQLite 개발 DB는 기본 `.local-data/sqlite/game-world-1.db`다(실습에서는 `-DataDirectory`로 다른 폴더를 줬다).

```python
import sqlite3
c = sqlite3.connect(r".local-data/sqlite/game-world-1.db")
for q in ["select CharacterId,AccountId,Nickname,BodyType,ClassCode,Level,Hp,LocationX,LocationY,IsDelete from Character",
          "select * from CharacterRuntime limit 1", "select count(*) from CharacterItem where CharacterId=1",
          "select * from CharacterEquipment where CharacterId=1", "select SkillId from CharacterSkill where CharacterId=1",
          "select count(*) from OperationReceipt"]:
    print(q); print(c.execute(q).fetchall())
```

- `Character`: 레벨 1, HP 100, `LocationX/Y = 128, 128`(Master 시작값).
- `CharacterRuntime`: `(1, 1, 1312.0, 896.0, 0, 0, None, None, 0, 0)`. **맵 1, 좌표 (1312, 896), `OwnerId`는 None, HP 0.** `Character.LocationX/Y`와 다른 값이라는 점이 8.5절의 약점이다. HP 0은 "저장된 적 없는 캐릭터"이고 Field가 처음 계산할 때 최대 HP로 채운다(`FieldServer/World/PlayerState.cs:131`).
- `CharacterItem` **28줄**. `CharacterEquipment` `(1,0,10,0) … (1,3,None,0) … (1,6,28,0)`에서 칸 3(방패)만 비어 있다(궁수). `CharacterSkill`은 `3001, 3002, 9001, 9002`다.
- `OperationReceipt`: 이 실습 전체에서 **7개뿐**이었다. 생성 여섯 건과 삭제 한 건이다. 닉네임 중복으로 실패한 요청, 같은 키에 다른 내용을 보낸 요청, 재생된 요청은 영수증을 늘리지 않았다. 실패가 흔적을 남기지 않는다는 8.3.7절과 일치한다.

### 실습 5. 한도, 삭제, 닉네임 재사용 (실행 확인)

```bash
cc "$(mk Third 0 0 1)"; cc "$(mk Fourth 0 0 1)"     # 네 번째, 다섯 번째
curl -s -X POST $B/DeleteCharacter -H 'Content-Type: application/json' -d "{\"accountId\":$A,\"authToken\":\"$T\",\"worldId\":1,\"nickName\":\"Fourth\"}"
```

같은 월드에 **다섯 개**가 모두 `{"result":0}`으로 만들어졌다(서버에 한도가 없다, 8.4.4절). 삭제는 `{"result":0}`이고 목록에서 `Fourth`가 곧바로 사라진다(캐시를 지웠다). 같은 삭제를 또 하면 `{"result":12}`, 지운 닉네임 `Fourth`로 다시 만들면 `{"result":29}`다(재사용 불가, 8.3.12절). DB에는 `IsDelete = 1`로 행이 남아 있다.

### 실습 6. 잔류 lease와 캐시 (실행 확인, 개발 DB를 직접 고쳤다)

Field가 비정상 종료한 상황을 흉내 내려고 **개발용 SQLite를 직접 수정**한다. 운영 DB에서는 하지 않는다.

```python
c.execute("UPDATE CharacterRuntime SET OwnerId='field:crashed',OwnerEpoch=1,LeaseExpiresAtUnixMs=1 WHERE CharacterId=4")
c.commit()   # lease 만료 시각이 아주 옛날인데 OwnerId가 남은 상태
```

이 상태에서 `Third`를 지우면 **`{"result":27}`**이 나왔고, `OwnerId`와 만료 시각을 `NULL`로 되돌리자 `{"result":0}`이었다(8.3.12절의 분석 확인). 목록을 조회한 **직후** `redis-cli -p 6390 pttl "characters:1:$A:list"`를 보면 `2684`처럼 3000 이하의 숫자가 나왔다(캐시 수명 3초).

### 실습 7. 단위 테스트와 DB 계약 검사 (실행 확인)

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~LoginInputValidationTests"
dotnet run --project tests/ImplementationChecks/ImplementationChecks.csproj -c Debug -- --provider Sqlite --database-only
```

첫 명령은 10건이 모두 통과했다. 외형이 틀리면 CharacterInfo를 부르지 않는다는 검사(`CreateCharacterRejectsLookThatMasterDataDoesNotRecognize`)와 닉네임 길이 검사가 여기 있다. 둘째 명령은 마지막에 `DB03 all except Redis contract checks passed for Sqlite.`를 출력하고 종료 코드 0이었다. 영수증 재생(8.3.8절의 테스트), 한글 닉네임, 월드별 독립, 닉네임 대소문자 구분, 중복 키 분류가 이 안에서 검증된다. MySQL·PostgreSQL로 같은 검사를 돌리는 방법은 `tools/local/Invoke-DatabaseProviderChecks.ps1`에 있고 **실행하지 않았다(기대값: 같은 문구로 통과)**.

### 아직 실행하지 않은 것 (기대값)

- 월드 둘을 함께 띄워(`Start-Servers.ps1`) 월드 2에서 생성하는 것. `CharacterInfo:Worlds`에 월드 2가 있으면 같은 경로로 동작할 것이고, DB 계약 검사가 두 월드 DB의 격리를 확인한다.
- TestClient 화면에서의 생성·선택·삭제. 화면 코드만 읽었다.
- 응답 유실 시나리오(8.4.2절)와 같은 닉네임 동시 생성 경쟁의 재현. 중간에 지연을 넣을 장치가 없어 코드와 실습 2의 결과에서 도출했다.

### 도전 과제

- 닉네임 중복에 **전용 결과 코드**를 주려면 어디를 고쳐야 하는가? 단서: `FailFromDatabase`의 분류, `CharacterServiceResult`, `CharacterServiceErrorMapper`, `ErrorCode`, `duplicate.Result == RequestConflict`를 기대하는 DB 계약 검사.
- 서버가 월드별 3개 한도를 집행하려면 `CreateAttemptAsync`의 어디에서 개수를 세야 하는가? `Serializable`이 두 요청이 동시에 한도를 넘기는 일을 막아 주는가(28장)?
- 클라이언트가 `RequestId`를 보내도록 `PkCreateCharacterReq`를 고친다고 하자. 필드를 안 보내는 **옛 클라이언트**가 계속 동작하려면 서버는 무엇을 해야 하는가?
- `DeleteAttemptAsync`의 `NOT EXISTS` 조건을 "lease가 아직 유효한 경우만 막는다"로 바꿔 보라(`GetDatabaseUnixMillisecondsAsync`). 어떤 새 경쟁이 생기는가?

---

## 8.7 정리와 다음 장 연결

- **월드는 기획 자료가, 채널은 떠 있는 Field가 정한다.** 서버는 월드 선택을 기억하지 않고 요청마다 `worldId`를 검증한다.
- **생성은 검증 사다리다.** 선언적 속성 → 서비스 → Master 기준표 → DBWorker의 기본값 대조 → DB 제약으로 값이 좁혀진다. 같은 검사가 층마다 있는 이유는 내부 서버도 믿지 않기 때문이다.
- **서버가 셋인 이유는 신뢰 경계, 월드 지도, 목록 캐시다.** 대가는 홉과 오류 번역이다.
- **캐릭터 한 명은 일곱 개 표를 한 트랜잭션으로 쓴다.** 롤백에 정리 코드가 필요 없고 반쯤 만들어진 캐릭터가 없다.
- **멱등 영수증은 DBWorker에 완성되어 있다.** 같은 키·같은 내용은 응답을 재생하고, 같은 키·다른 내용은 거절하며, 동시 요청은 기본 키가 가른다. **그러나 LoginServer가 키를 매번 새로 만들어 이 경로에서는 쓰이지 않고 닉네임 `UNIQUE`가 대신 막는다.**
- **목록 캐시는 generation으로 되살아남을 막고**, 정확성이 아니라 속도를 위한 것이라 Redis 장애를 삼킨다.
- **삭제는 소프트 삭제이고 닉네임은 계속 점유된다.** 접속 중인 캐릭터는 못 지우지만 잔류 lease도 못 지운다.

약점(`RequestId` 서버 생성, 오류 번역 뭉침, 서버가 집행하지 않는 한도, 잔류 lease 삭제 불가, 하드코딩된 시작 위치)은 8.5절에 적었다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전한 쪽(UNIQUE, 트랜잭션)에 기대어 두고, 기록해 두는 것**이다.

다음 **9장 Redis**는 이 장이 끝나는 지점, 곧 `EnterField`가 **입장 티켓**을 발급하는 순간에서 시작한다. 티켓과 인증 토큰이 Redis에 어떤 키로 저장되고 Lua 스크립트가 어떻게 원자적으로 동작하며 계정 lease가 중복 접속을 어떻게 막는지를 따라간다. 그 뒤 10장이 티켓을 들고 Gateway로 가서 월드 안에 서는 과정을 다룬다.

**함께 읽을 문서**: [단일 writer와 일관성](../part6-concurrency/ch27-single-writer-lease-epoch.md), [아키텍처](../part1-start/ch03-architecture.md), [기획 데이터 파이프라인](../../docs/usage.md#data-pipeline), [LoginServer DB 스키마](../../LoginServer/docs/db-schema.md), [LoginServer HTTP API](../../LoginServer/docs/http-api.md), [배압](../part6-concurrency/ch26-actor-queue-backpressure.md), [보안](../part7-operations/ch34-security-cheat.md), [용어집](../appendix/a-glossary.md).

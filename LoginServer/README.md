# LoginServer

현재 계약은 HTTPS 지문 고정 공개 API, 계정 잠금·중복 JSON 키 차단, 계정 단위 인증 직렬화, 월드/캐릭터/입장 API다. 접속 대기열은 계정당 한 SSE와 IP별 동시 상한을 두며 동적 Gateway/Field 수용량으로 입장시킨다. `/ops/*`는 점검·공지·제재·GM 복구/이관·스케일링·이상 검토를 감사 로그와 함께 제공한다.

LoginServer는 공개 Login 진입점이다. 기본 개발 설정은 HTTP지만, `LoginTls__CertificatePath`를 주면 `ServerAddress=https://...`와 함께 HTTPS만 열고 인증서 지문을 고정한 클라이언트가 접속한다. Account DB에서 계정을 생성·검증하고 Master DB에서 월드 목록을 읽으며, Token Redis에 로그인 세션과 일회용 필드 입장 ticket을 저장한다. 캐릭터 조회·생성·삭제·입장 정보는 Game DB에 직접 접근하지 않고 CharacterInfoServer를 호출한다.

## 주요 API

`POST /CreateAccount`, `/Login`, `/WorldList`, `/CharacterList`, `/CharacterCreationDefaults`, `/CreateCharacter`, `/DeleteCharacter`, `/EnterField`, 대기열용 SSE `/EnterFieldQueue`를 제공한다. 운영자 API는 `/ops/*`다. 전체 요청·응답 계약은 [HTTP API](docs/http-api.md)에 정리되어 있다.

## 설정

- `RelationalDatabase`에서 SQLite·MySQL·PostgreSQL provider와 Account·Master 연결을 설정한다.
- `DbConfig:Redis`에 Token Redis 주소를 설정한다.
- `ClientAccess`에 월드 정원(`WorldCapacity`), 최소 클라이언트 버전(`MinimumClientVersion`), 업데이트 주소(`ClientUpdateUrl`)를 설정한다. `appsettings.json`의 `ClientUpdateUrl`(`https://example.invalid/download`)은 의도된 자리표시자(`.invalid`는 예약된 도메인이라 실제로 열리지 않는다)이므로 배포 때 실제 다운로드 주소로 바꿔야 한다.
- `CharacterInfo:BaseUrl`과 `CharacterInfo:InternalKey`에 내부 캐릭터 API 연결을 설정한다.
- `ServiceIdentity`는 role `login`, world `0`으로 설정한다.

내부 키와 DB 비밀번호는 설정 파일에 저장하지 않고 환경변수나 운영 비밀 저장소로 주입한다. 로컬 다중 서버 실행은 [프로젝트 사용 안내](../docs/usage.md)를 따른다.

## 단독 빌드·실행

```powershell
dotnet build LoginServer/LoginServer.csproj
dotnet run --project LoginServer/LoginServer.csproj
```

실행 전에 DB 스키마·기준 자료와 Redis, CharacterInfoServer가 준비되어 있어야 한다.

### 단독 실행에 필요한 환경변수

서버끼리 쓰는 내부 키는 쌍마다 다르고 설정 파일에는 비어 있다(`appsettings.json`은 `""`). 값이 비면 LoginServer는 `CharacterInfo:InternalKey`가 없다며 시작 예외를 던진다. 로컬에서는 기본 키 하나를 정하고, `tools/local/Get-InternalKeyEnvironment.ps1`이 그 키에서 유도한 쌍별 키 묶음을 현재 PowerShell 세션의 환경변수로 넣는다. 저장소 루트에서 실행한다.

```powershell
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")   # 로컬 전용 임의 키
$keys = & tools/local/Get-InternalKeyEnvironment.ps1 -BaseKey $env:MMORPG_INTERNAL_KEY
foreach ($name in $keys.Keys) { [Environment]::SetEnvironmentVariable($name, $keys[$name], "Process") }
$env:RelationalDatabase__DataDirectory = (Resolve-Path .local-data/sqlite).Path   # Initialize-Development.ps1 이 만든 DB
```

묶음에는 여섯 서버의 키 이름이 모두 들어 있다. 서버마다 자기가 읽는 이름만 쓰므로 어느 서버든 같은 세션에서 한 번 넣으면 된다. 상용에서는 이 방식을 쓰지 않고 쌍마다 독립적으로 만든 비밀을 저장소에서 읽는다. 상용 배포에 필요한 환경변수 이름 전체는 `tools/deploy/deployment.json`의 `Environment`에 있다.

| 이름 | 용도 |
| --- | --- |
| `CharacterInfo__InternalKey` | CharacterInfoServer 호출용 키(필수) |
| `Login__InternalKeys__ops` | 배포·운영 도구의 `/internal/shutdown` 호출 허용 |
| `Ops__ApiKey` | `/ops/*` 운영 API 키 |
| `DbConfig__Redis`, `Discovery__Redis` | Token Redis와 서비스 등록소 주소(`appsettings.json`은 `127.0.0.1:6379`, 등록소는 빈 값) |
| `RelationalDatabase__DataDirectory` | SQLite 파일 폴더 |

`appsettings.json`의 `RelationalDatabase:DataDirectory`(`.local-data/sqlite`)는 실행 시점의 현재 폴더 기준 상대 경로다. `dotnet run --project`는 프로젝트 폴더(`LoginServer/`)를 현재 폴더로 쓰므로, 저장소 루트에서 `tools/local/Initialize-Development.ps1`로 만든 DB를 쓰려면 위 예시처럼 `RelationalDatabase__DataDirectory`에 절대 경로를 준다. `Start-Servers.ps1`도 각 서버를 프로젝트 폴더에서 띄우면서 이 값을 절대 경로로 넘긴다.


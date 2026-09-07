# LoginServer

LoginServer는 공개 HTTP 진입점이다. Account DB에서 계정을 생성·검증하고 Master DB에서 월드 목록을 읽으며, Token Redis에 로그인 세션과 일회용 필드 입장 ticket을 저장한다. 캐릭터 조회·생성·삭제·입장 정보는 Game DB에 직접 접근하지 않고 CharacterInfoServer를 호출한다.

## 주요 API

`POST /CreateAccount`, `/Login`, `/WorldList`, `/CharacterList`, `/CharacterCreationDefaults`, `/CreateCharacter`, `/DeleteCharacter`, `/EnterField`를 제공한다. 전체 요청·응답 계약은 [HTTP API](docs/http-api.md)에 정리되어 있다.

## 설정

- `RelationalDatabase`에서 SQLite·MySQL·PostgreSQL provider와 Account·Master 연결을 설정한다.
- `DbConfig:Redis`에 Token Redis 주소를 설정한다.
- `CharacterInfo:BaseUrl`과 `CharacterInfo:InternalKey`에 내부 캐릭터 API 연결을 설정한다.
- `ServiceIdentity`는 role `login`, world `0`으로 설정한다.

내부 키와 DB 비밀번호는 설정 파일에 저장하지 않고 환경변수나 운영 비밀 저장소로 주입한다. 로컬 다중 서버 실행은 [로컬 서버 실행 안내](../docs/local-server-runbook.md)를 따른다.

## 단독 빌드·실행

```powershell
dotnet build LoginServer/LoginServer.csproj
dotnet run --project LoginServer/LoginServer.csproj
```

실행 전에 DB 스키마·기준 자료와 Redis, CharacterInfoServer가 준비되어 있어야 한다.

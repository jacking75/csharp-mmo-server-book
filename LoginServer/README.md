# LoginServer

현재 계약은 HTTPS 지문 고정 공개 API, 계정 잠금·중복 JSON 키 차단, 계정 단위 인증 직렬화, 월드/캐릭터/입장 API다. 접속 대기열은 계정당 한 SSE와 IP별 동시 상한을 두며 동적 Gateway/Field 수용량으로 입장시킨다. `/ops/*`는 점검·공지·제재·GM 복구/이관·스케일링·이상 검토를 감사 로그와 함께 제공한다.

LoginServer는 공개 Login 진입점이다. 기본 개발 설정은 HTTP지만, `LoginTls__CertificatePath`를 주면 `ServerAddress=https://...`와 함께 HTTPS만 열고 인증서 지문을 고정한 클라이언트가 접속한다. Account DB에서 계정을 생성·검증하고 Master DB에서 월드 목록을 읽으며, Token Redis에 로그인 세션과 일회용 필드 입장 ticket을 저장한다. 캐릭터 조회·생성·삭제·입장 정보는 Game DB에 직접 접근하지 않고 CharacterInfoServer를 호출한다.

## 주요 API

`POST /CreateAccount`, `/Login`, `/WorldList`, `/CharacterList`, `/CharacterCreationDefaults`, `/CreateCharacter`, `/DeleteCharacter`, `/EnterField`, 대기열용 SSE `/EnterFieldQueue`를 제공한다. 운영자 API는 `/ops/*`다. 전체 요청·응답 계약은 [HTTP API](docs/http-api.md)에 정리되어 있다.

## 설정

- `RelationalDatabase`에서 SQLite·MySQL·PostgreSQL provider와 Account·Master 연결을 설정한다.
- `DbConfig:Redis`에 Token Redis 주소를 설정한다.
- `ClientAccess`에 월드 정원(`WorldCapacity`), 최소 클라이언트 버전(`MinimumClientVersion`), 업데이트 주소(`ClientUpdateUrl`)를 설정한다.
- `CharacterInfo:BaseUrl`과 `CharacterInfo:InternalKey`에 내부 캐릭터 API 연결을 설정한다.
- `ServiceIdentity`는 role `login`, world `0`으로 설정한다.

내부 키와 DB 비밀번호는 설정 파일에 저장하지 않고 환경변수나 운영 비밀 저장소로 주입한다. 로컬 다중 서버 실행은 [프로젝트 사용 안내](../docs/usage.md)를 따른다.

## 단독 빌드·실행

```powershell
dotnet build LoginServer/LoginServer.csproj
dotnet run --project LoginServer/LoginServer.csproj
```

실행 전에 DB 스키마·기준 자료와 Redis, CharacterInfoServer가 준비되어 있어야 한다.

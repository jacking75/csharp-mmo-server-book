# CharacterInfoServer

현재 계약은 월드별 DBWorker를 원본으로 조회하고 Character Redis 캐시를 갱신하는 것이다. Login 호출은 `InternalKeys:login`, DBWorker 호출은 역할별 내부 키를 사용하며 겹침 기간에는 여러 키를 받을 수 있다. `/health/*`, 메트릭, 추적, 인증된 `/internal/shutdown`을 제공한다.

CharacterInfoServer는 LoginServer와 월드별 DBWorker 사이의 내부 캐시 계층이다. 캐릭터 목록은 Character Redis에서 조회하고 cache miss일 때 해당 월드 DBWorker에서 원본을 읽는다. 생성·삭제 성공 뒤에는 generation을 증가시켜 느린 이전 조회가 삭제된 데이터를 캐시에 되살리지 못하게 한다.

## 내부 API

`POST /internal/characters/list`, `/defaults`, `/create`, `/delete`, `/entry`를 제공한다. 모든 호출은 `X-Internal-Key`가 필요하며 요청의 `WorldId`로 `CharacterInfo:Worlds`의 DBWorker를 선택한다.

## 설정

- `CharacterInfo:Redis`에 Character Redis 주소를 설정한다.
- `CharacterInfo:CacheSeconds`에 목록 캐시 시간을 설정한다.
- `CharacterInfo:Worlds`에 월드별 `WorldId`, `DbWorkerBaseUrl`, `InternalKey`(DBWorker 호출용)를 등록한다.
- `CharacterInfo:InternalKeys:login`에 LoginServer 호출용 키를 설정한다. 키 교체 기간에는 쉼표로 두 키를 둔다.
- `ServiceIdentity`는 role `character-info`, world `0`으로 설정한다.

## 단독 빌드·실행

```powershell
dotnet build CharacterInfoServer/CharacterInfoServer.csproj
dotnet run --project CharacterInfoServer/CharacterInfoServer.csproj
```

로컬 전체 구성과 환경변수 예시는 [프로젝트 사용 안내](../docs/usage.md)를 따른다.

### 단독 실행에 필요한 환경변수

CharacterInfo가 읽는 환경변수는 `CharacterInfo__InternalKeys__login`, `CharacterInfo__InternalKeys__ops`, DBWorker 호출용 `CharacterInfo__Worlds__0__InternalKey`(월드 2까지 쓰면 `__1__`도), `CharacterInfo__Redis`, `Discovery__Redis`다. 기본 `Urls`는 `http://127.0.0.1:25212`다. 공통 절차(기본 키에서 쌍별 키를 유도해 환경변수로 넣는 방법)는 [LoginServer 단독 실행 환경변수](../LoginServer/README.md#단독-실행에-필요한-환경변수)를 따른다.


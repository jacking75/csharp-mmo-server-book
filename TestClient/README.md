# TestClient

TestClient는 MonoGame WindowsDX 기반 개발 클라이언트다. `SaveData.ClientOnly=true`이면 기존 로컬 캐릭터·장비 모드로 동작하고, false이면 Login HTTP → Gateway TCP → Field snapshot 흐름을 사용한다.

## 실행

```powershell
dotnet run --project TestClient/TestClient.csproj
```

`login`, `select`, `create`, `field`, `equip` 인자로 개발 시작 화면을 선택할 수 있다. `--client-only-smoke`는 격리된 `MMORPG_CLIENT_SAVE_PATH`가 설정된 경우 Win32 입력 창과 IME 연결, 로컬 세이브, 장비 왕복을 자동 검증한다.

## 온라인 흐름

계정 생성·로그인 뒤 서버 월드와 캐릭터 목록을 사용한다. 입장 ticket으로 Gateway를 인증하고 Field의 입장 성공과 첫 snapshot을 받은 뒤에만 온라인 필드 화면을 연다. 이동 입력은 서버로 보내며 화면은 최신 route epoch와 server tick snapshot을 보간한다. 정상 퇴장 뒤에는 HTTP 로그인 세션을 유지한 채 캐릭터 선택으로 돌아간다.

## 로컬 데이터와 리소스

기본 세이브는 실행 출력 폴더의 `SaveData.json`이며 온라인 세션·토큰은 저장하지 않는다. 테스트에서는 `MMORPG_CLIENT_SAVE_PATH`로 경로를 격리한다. 캐릭터·장비 PNG는 `Textures`에서 로드하고 SVG 변환 도구는 `TestClient/tools/AssetGen`에 있다.

```powershell
dotnet run --project TestClient/tools/AssetGen
dotnet run --project TestClient/tools/AssetGen -- --preview
```

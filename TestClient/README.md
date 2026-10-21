# TestClient

현재 온라인 클라이언트는 Login HTTPS와 Gateway 인증서 지문을 `MMORPG_LOGIN_THUMBPRINT`, `MMORPG_GATEWAY_THUMBPRINT`로 검증한다. 자기 캐릭터는 입력 즉시 예측한 뒤 `LastProcessedInputSequence`로 보정하고, 다른 엔티티는 AOI enter/delta/leave를 보간한다. 짧은 단절은 일회용 재개 토큰으로 로그인·입장 없이 복구한다.

TestClient는 MonoGame WindowsDX 기반 개발 클라이언트다. 기본은 온라인 모드(`SaveData.ClientOnly`의 기본값은 false)라서 Login HTTP(S) → Gateway TCP → Field snapshot 흐름을 사용한다. 서버 없이 로컬 캐릭터·장비 모드로 쓰려면 실행 폴더(`TestClient/bin/Debug/`)의 `SaveData.json`에 `"ClientOnly": true`를 넣는다.

## 실행

```powershell
dotnet run --project TestClient/TestClient.csproj
```

`login`, `select`, `create`, `field`, `equip` 인자로 개발 시작 화면을 선택할 수 있다. 맵 검수용으로 `frost`, `cave`, `dialogue`(대화 NPC 위치)가 있고, 어셋 검수용으로 `assets`, `wardrobe`, `wardrobe-back`, `wardrobe-side`, `weapons`가 있다. `--capture=<경로>`를 붙이면 30프레임째 화면을 저장한다. `equip`은 저장된 캐릭터가 없어도 테스트 캐릭터를 만들어 장비 화면을 바로 연다. `--client-only-smoke`는 격리된 `MMORPG_CLIENT_SAVE_PATH`가 설정된 경우 Win32 입력 창과 IME 연결, 로컬 세이브, 모든 장비 슬롯의 저장·복원을 자동 검증한다.

장비 그래픽만 바로 확인하려면 다음 명령을 실행한다.

```powershell
dotnet run --project TestClient/TestClient.csproj -- equip
```

오른쪽의 모자·상의·하의·방패·무기 행에서 `없음`, `전사형`, `마법형`, `궁수형`을 클릭하면 왼쪽 캐릭터에 즉시 반영된다. `필드로 돌아가기` 뒤에는 방향키 또는 WASD로 정면·후면·측면 장비 표현도 확인할 수 있다. 이 화면은 서버 없이 그래픽만 확인하는 로컬 기능이다.

## 온라인 흐름

계정 생성·로그인 뒤 서버 월드와 캐릭터 목록을 사용한다. 온라인 생성 화면에서 체형과 직업을 선택하며 서버가 검증·저장한 값을 목록과 필드 외형에 사용한다. 입장 ticket으로 Gateway를 인증하고 Field의 입장 성공과 첫 snapshot을 받은 뒤에만 온라인 필드 화면을 연다. 이동 입력은 서버로 보내며 화면은 최신 route epoch와 server tick snapshot을 보간한다.

온라인 필드의 `장비` 버튼은 서버 인벤토리를 연다. 장착 변경은 Field가 현재 세션을 확인한 뒤 DBWorker에 저장하며, 성공한 외형은 같은 맵의 다른 클라이언트에도 즉시 반영된다. 정상 퇴장 뒤에는 HTTP 로그인 세션을 유지한 채 캐릭터 선택으로 돌아간다.

## 필드 조작

| 입력 | 동작 |
| --- | --- |
| 방향키 또는 WASD | 이동. 온라인에서는 서버가 위치를 결정한다. |
| NPC 클릭 | 대상 지정과 기본 공격 |
| 1 ~ 9 | 스킬 사용. 대상이 필요한 스킬은 지정한 대상이나 사거리 안 가장 가까운 NPC를 사용한다. |
| F1 | 오브젝트 콜리전 표시 전환 |

화면 오른쪽 아래 미니맵은 맵 전체 지형과 카메라 범위, 다른 캐릭터·NPC 위치를 보여 준다. 아래 스킬 창은 쿨다운이 남은 동안 어둡게 덮이고, 왼쪽 위에는 걸려 있는 버프와 남은 시간이 표시된다.

## 로컬 데이터와 리소스

기본 세이브는 실행 출력 폴더의 `SaveData.json`이며 온라인 세션·토큰은 저장하지 않는다. 테스트에서는 `MMORPG_CLIENT_SAVE_PATH`로 경로를 격리한다. 캐릭터·장비 PNG는 `Textures`에서 로드하고 SVG 변환 도구는 `TestClient/tools/AssetGen`에 있다. `Textures`는 생성물이지만 클라이언트가 바로 읽으므로 커밋한다. 제작 규약과 전체 목록은 [클라이언트 어셋 제작 규약과 현황](../docs/client-asset-production.md)과 루트의 [gallery.html](../gallery.html)을 본다.

```powershell
dotnet run --project TestClient/tools/AssetGen
dotnet run --project TestClient/tools/AssetGen -- --preview
```

## 로컬 서버와 함께 실행

`tools/local/Start-Servers.ps1`이 서버를 띄우면서 `MMORPG_LOGIN_THUMBPRINT`와 `MMORPG_GATEWAY_THUMBPRINT`를 현재 PowerShell 세션의 환경변수로 채운다. 그래서 클라이언트도 **Start-Servers.ps1을 실행한 같은 PowerShell 세션**에서 띄운다. 새 창에서 띄우면 지문이 없어 Gateway 핸드셰이크 검증이 실패한다.

`MMORPG_LOGIN_THUMBPRINT`가 있으면 Login은 HTTPS로 부르고 해당 인증서 지문만 신뢰한다. `clientsettings.json`의 기본 `loginServerBaseUrl`은 `http://127.0.0.1:25211`(인증서 없이 뜨는 `Start-MinimalServers.ps1`용)이며, 지문이 있으면 클라이언트가 같은 호스트·포트의 `https://`로 바꿔 붙는다(`Networking/ClientNetworkOptions.cs`). Gateway 지문과 Login 지문은 역할과 노출 범위가 달라 별도로 둔다.

# 작업 로그

## 2026-06-29 16:50 KST — 캐릭터 선택: 빈 슬롯 선택 시에만 생성 버튼 활성화
- `Scenes/CharacterSelectScene.cs`: "생성" 버튼 활성화 조건을 `!Ctx.Store.IsFull`에서 `Selected == null`(빈 슬롯 선택)로 변경. Update의 클릭 가드도 동일하게 맞춤. 슬롯이 가득 차면 빈 슬롯이 없어 자연히 비활성화된다.

## 2026-06-29 16:47 KST — 새 계정 만들기 화면 추가
- `Scenes/LoginScene.cs`: 로그인 버튼을 왼쪽으로 옮기고 옆에 "새 계정 만들기" 버튼 추가, 클릭 시 `AccountCreateScene`로 전환.
- `Scenes/AccountCreateScene.cs`(신규): 아이디/비밀번호 입력 필드(IME·Tab 포커스 지원)와 생성/취소 버튼 구성. 서버 미연동이라 생성/취소 모두 로그인 화면으로 복귀(YAGNI).

## 2026-06-29 16:41 KST — IME 조합 중 글자 실시간 표시 + 진단 로그 제거
- `Core/ImeHandler.cs`: `GCS_COMPSTR`(조합 중 문자열)을 읽어 `CompositionChanged` 이벤트로 발생, `WM_IME_ENDCOMPOSITION`/확정 시 비움. `base.WndProc` 후 `EnableIme` 재연결 순서 확정으로 한/영 전환 정상화. 임시 진단 로그 제거.
- `Scenes/CharacterCreateScene.cs`, `Scenes/LoginScene.cs`: 조합 중 글자(`_composition`)를 확정 텍스트 뒤(커서 앞)에 덧붙여 실시간 표시(로그인은 포커스된 칸만).

## 2026-06-29 16:21 KST — 한글 IME 활성화 보강(WM_IME_SETCONTEXT 가로채기)
- 추가 원인: MonoGame WindowsDX는 `WM_IME_SETCONTEXT`마다 IME 컨텍스트를 떼어내, 생성 시 1회 활성화로는 부족.
- `Core/ImeHandler.cs`: `WM_IME_SETCONTEXT`(WParam==1)를 가로채 `ImmGetContext`→`ImmAssociateContext`로 매번 IME 컨텍스트를 재연결(MonoGame.IMEHelper의 WinForms 핸들러 방식). 한 번만 쓰던 `ImmAssociateContextEx`는 제거.

## 2026-06-29 16:16 KST — 한글 IME 활성화(한/영 전환 안 되던 문제, 1차 시도)
- 원인: WindowsDX 창은 IME 컨텍스트가 비활성이라 한/영 전환 자체가 안 됨.
- `ImmAssociateContextEx` 1회 호출 시도 → 불충분(아래 16:21 보강).

## 2026-06-29 16:10 KST — 한글(IME) 입력 지원
- 원인: MonoGame WindowsDX는 IME 조합을 TextInput으로 전달하지 않아 한글 입력 불가(폰트/필터는 정상).
- `Core/ImeHandler.cs` 추가: WinForms `NativeWindow`로 게임 창 서브클래싱, `WM_IME_COMPOSITION`(GCS_RESULTSTR)에서 조합 완성 문자를 `imm32` P/Invoke로 읽어 `CharComposed` 이벤트로 발생. 결과 메시지는 소비해 WM_CHAR 중복 방지. 외부 의존성 없음(UseWindowsForms 활용).
- `Core/GameContext.cs`/`GameClient.cs`: `Ime` 노출 및 창 핸들로 생성.
- `Scenes/CharacterCreateScene.cs`, `Scenes/LoginScene.cs`: TextInput(영문/백스페이스)과 IME(한글)를 공통 `OnChar`로 라우팅.

## 2026-06-29 16:03 KST — 로그인 입력 Tab 키 포커스 전환 추가
- `Scenes/LoginScene.cs`: Tab 키로 아이디 ↔ 비밀번호 포커스 토글(눌린 순간 엣지 감지).

## 2026-06-29 16:01 KST — 로그인 아이디/비밀번호 실제 입력 기능 + 커서
- `Core/Ui.cs`: 공통 `DrawTextField`(강조 테두리 + 깜빡이는 커서 + 비밀번호 '*' 마스킹) 헬퍼 추가.
- `Scenes/LoginScene.cs`: 장식용 입력란을 실제 입력으로 교체. `TextInput` 구독, 클릭으로 아이디/비밀번호 포커스 전환, 비밀번호 마스킹. (서버 미연동이라 값 검증 없이 로그인 버튼으로 진행)
- `Scenes/CharacterCreateScene.cs`: 이름칸을 공통 `DrawTextField`로 정리(중복 제거).

## 2026-06-29 15:57 KST — 텍스트 입력칸 입력 중 표시
- `Scenes/CharacterCreateScene.cs` 이름 입력칸: 입력 중임을 알 수 있도록 깜빡이는 커서(0.5초 주기, 폰트 무관하게 막대로 그림) + 강조색 테두리 적용.
- 기존 빈 칸 placeholder("_") 제거하고 커서로 대체.

## 2026-06-29 14:36 KST — 세이브에 ClientOnly 전역 설정 추가
- `Model/SaveManager.cs`: 세이브 루트를 캐릭터 배열 → `SaveData { ClientOnly, Characters }` 객체로 변경. `ClientOnly` 기본값 true(true=서버 미통신 단독 동작). 옛 배열 형식은 Load 시 자동 마이그레이션.
- `Model/CharacterStore.cs`: `SaveData` 보유, `Characters`는 그 리스트를 참조, `ClientOnly` 읽기 전용 노출. (네트워크 분기 로직은 코드가 없어 미구현 — YAGNI)
- 기존 세이브 파일을 새 객체 구조로 변환(ClientOnly:true).

## 2026-06-29 14:31 KST — 세이브 파일 위치/이름 변경
- `Model/SaveManager.cs`: 저장 경로를 `%LocalAppData%\MMORPGTestClient\characters.json` → 실행 파일과 같은 폴더(`AppContext.BaseDirectory`)의 `SaveData.json`으로 변경.
- 기존 세이브를 새 위치(`bin\Debug\SaveData.json`)로 이동해 캐릭터 데이터 보존, 빈 기존 폴더 삭제.
- 주의: `bin` 폴더를 지우면(클린) 세이브도 함께 사라짐.

## 2026-06-29 14:14 KST — 오브젝트 배치 시스템(나무·바위·동굴 입구) + 콜리전 영역
- 기존 단일타일 Object 레이어를 멀티타일 오브젝트 시스템으로 통합 대체.
- `Model/MapObject.cs` 추가: `ObjectType`(Tree/Rock/CaveEntrance) + `ObjectDef`(풋프린트 크기 + 콜리전 사각형) + `ObjectCatalog`(종류별 정의) + `MapObject`(인스턴스). 오브젝트마다 시각 크기와 다른 콜리전 영역(나무=밑동만, 동굴=윗줄만).
- `Model/MapData.cs` 수정: Object 타일레이어 제거 → `Objects` 리스트 + `Place()`(콜리전을 blocked 격자에 베이크) + `IsWalkable` O(1) 통합. `Model/TileType.cs`에서 Tree/Rock/House 제거(Wall/Cliff만 지형 타일).
- `Rendering/ObjectPalette.cs`/`ObjectRenderer.cs` 추가: 오브젝트 풋프린트 단색 렌더 + 콜리전 영역 디버그 오버레이(F1 토글). `TileRenderer`는 Ground만 그리도록 정리.
- `Scenes/FieldScene.cs`: 샘플 맵을 `Place()` 기반 오브젝트 배치로 전환, 경계는 Cliff 타일.

## 2026-06-29 14:05 KST — 타일맵 렌더러 구현 + 필드 씬 전환
- `Rendering/TilePalette.cs` 추가: `TileType → Color` 플레이스홀더 외형 테이블(스프라이트 교체 시 바꿀 단일 지점).
- `Rendering/TileRenderer.cs` 추가: 카메라 기준 화면에 걸치는 칸만 그림(컬링), Ground→Object 순서. 타일 한 칸을 그리는 `DrawTile`에 스프라이트 교체 지점 격리.
- `Scenes/FieldScene.cs` 전환: 가짜 원근(IsoFloor) 데모 → 격자 타일맵 필드. 캐릭터 화면 중앙 고정 + 맵 스크롤(카메라 클램프), `MapData.IsWalkable` 축분리 충돌, 데모 샘플 맵(40x24).

## 2026-06-29 14:00 KST — 바람의나라 스타일 타일맵 데이터 구조 설계
- `Model/TileType.cs` 추가: 타일 종류 enum + `BlocksMovement()` 확장 메서드(통행 차단 여부를 타입에서 파생).
- `Model/TileLayer.cs` 추가: 행 우선 1차원 배열 격자 한 장(Get/Set/Fill/InBounds, 범위 밖 안전 처리).
- `Model/MapData.cs` 추가: 필드 하나의 메타(이름·너비·높이·타일크기) + Ground/Object 2레이어 + 종합 `IsWalkable()`.
- 렌더링 코드는 제외. 충돌은 별도 레이어 없이 타일 타입에서 파생해 데이터 중복 제거.

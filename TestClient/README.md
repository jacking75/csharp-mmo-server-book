# C# MMORPG 테스트 클라이언트

MMO RPG 프로젝트의 테스트를 위한 클라이언트 프로그램.
서버와는 아직 통신하지 않으며(메모리 기반), 씬 흐름과 캐릭터/장비 렌더링을 검증하는 단계다.

## 기술 스택
- .NET 10 (`net10.0-windows`)
- MonoGame 3.8 (WindowsDX / DirectX)

## 실행
```
dotnet run
```
개발용으로 특정 씬에서 바로 시작할 수 있다(선택 인자):
```
dotnet run -- login | select | create | field | equip
```
종료: `Esc`

## 씬 흐름
로그인 → 캐릭터 선택(생성/삭제) → 캐릭터 생성(성별·클래스) → 필드 입장 → 인벤토리/장비

- **로그인**: 버튼만 누르면 진입(서버 미연동).
- **캐릭터 선택**: 생성한 캐릭터를 목록으로 표시(없으면 안내만), 선택 시 우측에 미리보기. 최대 3개. `생성`/`삭제`/`필드 입장`.
- **캐릭터 생성**: 남/여 + 클래스(전사/마법사/궁수) 선택, 이름 입력, 실시간 미리보기.
  클래스는 의상 색, 성별은 몸 실루엣으로 외형이 달라진다.
- **필드**: 캐릭터가 서 있고 방향키 / `A`·`D` 로 좌우 이동.
- **장비**: 5개 슬롯(모자·상의·하의·왼손 방어구·오른손 무기)을 슬롯당 3종 + 없음으로 교체. 즉시 미리보기 반영.

## 세이브 데이터
캐릭터를 생성/삭제하거나 장비를 바꾸면 JSON 세이브 파일에 즉시 저장되고, 시작 시 로드된다.
- 위치: `%LocalAppData%\MMORPGTestClient\characters.json`
- 형식: 캐릭터 배열(이름·성별·클래스·슬롯별 장비). enum 은 문자열로 저장.

## 그래픽 리소스 파이프라인 (SVG → PNG)
캐릭터/장비 이미지는 `Assets/svg/*.svg` 로 작성하고, 도구로 게임용 PNG 텍스처로 변환한다.

```
dotnet run --project tools/AssetGen            # Assets/svg/*.svg -> Textures/*.png
dotnet run --project tools/AssetGen -- --preview   # 장비 합성 미리보기(Textures/_preview.png) 생성
```
- 모든 캔버스는 `200x320` 으로 통일되어 몸통 위에 장비가 정확히 겹쳐진다(2D 페이퍼돌).
- 변환에는 `Svg.Skia`(SkiaSharp) 를 사용한다. 게임 본체에는 이 의존성이 없다.
- 생성된 PNG 는 빌드 시 출력 폴더의 `Textures/` 로 복사되어 런타임에 로드된다.
- SVG 를 수정하면 위 명령으로 PNG 를 다시 생성해야 한다.

## 프로젝트 구조
```
Assets/svg/        장비/캐릭터 SVG 원본 리소스
Textures/          SVG에서 생성된 PNG (게임 로드 대상)
Content/           SpriteFont 등 MonoGame 콘텐츠
Core/              씬 관리, 입력, UI, 에셋 로더
Model/             캐릭터/장비 데이터 모델
Rendering/         캐릭터 페이퍼돌 렌더러
Scenes/            로그인/선택/생성/필드/장비 씬
tools/AssetGen/    SVG -> PNG 변환 도구
```

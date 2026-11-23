# 클라이언트 어셋 제작 규약과 현황

TestClient가 쓰는 그림은 모두 SVG 원본에서 만든다. 이 문서는 SVG 작성 규약, PNG 생성 도구, 갤러리, 현재 수량, 어셋이 서버 상태와 연결되는 방식을 설명한다.

## 디렉터리와 생성 흐름

| 경로 | 내용 |
|---|---|
| `TestClient/Assets/svg` | SVG 원본. 애니메이션 프레임은 `svg/sheets/{키}/NN.svg` |
| `TestClient/Assets/asset-pack.json` | 기본 어셋의 원본 묶음과 키·크기·프레임·fps 목록 |
| `TestClient/Assets/wardrobe-design.json`, `wardrobe-manifest.json` | 복장·무기 확장 원본과 생성 목록. 생성기는 `tools/AssetGen/WardrobeAssets.cs` |
| `TestClient/Assets/npc-visuals.json` | NPC 종류별 이름·그림 접두어·방향 그림 유무 |
| `TestClient/Textures` | `AssetGen`이 만든 PNG와 시트 정보(JSON) |
| `gallery.html` (저장소 루트) | 전체 어셋 갤러리 |

`TestClient/Textures`는 **생성물이지만 커밋한다.** 클라이언트가 실행 시점에 이 PNG를 바로 읽으므로, 저장소를 받은 사람이 SVG를 다시 굽지 않고도 실행할 수 있어야 하기 때문이다. SVG를 고치면 다시 굽고 Textures의 변경도 함께 커밋한다. `_catalog_*.png`와 `_preview.png`는 사람이 검수하는 목록 이미지이며 런타임에서는 쓰지 않는다.

```powershell
# 프로젝트 루트에서 실행한다. SVG를 PNG로 굽고 갤러리·검수 이미지를 갱신한다.
dotnet run --project TestClient/tools/AssetGen -- --preview

# 복장·무기 확장 원본을 SVG·PNG로 재생성한다.
dotnet run --project TestClient/tools/AssetGen -- --wardrobe --preview

# 원본 묶음(asset-pack.json)과 복장 원본에서 개별 SVG를 복원한 뒤 굽는다.
dotnet run --project TestClient/tools/AssetGen -- --materialize --preview

# 게임 엔진으로 보는 검수 화면. TestClient는 서버 솔루션에서 제외되어 있으니 따로 빌드한다.
dotnet build TestClient/TestClient.csproj
dotnet run --project TestClient --no-build -- assets      # 전체 어셋
dotnet run --project TestClient --no-build -- equip       # 장비 선택
dotnet run --project TestClient --no-build -- wardrobe    # 복장 의상실
dotnet run --project TestClient --no-build -- weapons     # 무기 도감
```

`--materialize`는 묶음에 포함된 원본 파일을 덮어쓴다. 개별 SVG를 고쳤다면 `asset-pack.json`의 `files`에도 반영한 뒤 쓴다. 평소의 그림 수정은 첫 번째 명령만으로 충분하다. 새 복장 원본 번호가 기존 범위를 침범하면 생성기가 거절한다.

게임 실행에 `--capture=절대경로.png`를 더하면 30프레임 뒤 화면을 저장하고 종료한다. `MMORPG_CLIENT_SAVE_PATH`로 세이브 경로를 분리하면 기존 로컬 캐릭터와 섞이지 않는다.

## SVG 규약

- 단색 위주의 기존 팔레트를 유지한다. 새 그림은 같은 계열의 색을 쓴다.
- 캐릭터와 장비는 남녀 공용 본 좌표에 맞춘다. 본 피벗(머리·어깨·허리·엉덩이 등)이 어긋나면 장비가 몸에서 뜨므로 `_preview.png`의 피벗 표시로 확인한다.
- 지형 타일은 64px이다. `_preview.png`의 3×3 반복 배치에서 이음매가 보이지 않아야 한다.
- 오브젝트는 SVG 크기에 맞는 풋프린트와 충돌 정의를 가진다.
- 출력 PNG는 straight alpha이다. 반투명 가장자리에 색 번짐이 생기지 않는다.
- 애니메이션은 프레임 SVG를 시트 하나로 합친다. 생성기가 SVG 캔버스, 빈 그림, 연속 프레임 번호, 프레임 크기, fps, 시트 폭을 검사하고 어긋나면 실패한다.

## 갤러리

저장소 루트의 [gallery.html](../gallery.html)을 브라우저에서 바로 열면 된다. `--preview`로 굽는 동안 `gallery-template.html`에 어셋 목록을 채워 다시 만든다. 검색, 분류, 애니메이션 재생·정지, SVG·PNG 링크를 제공한다. 브라우저 자동 검사는 `TestClient/tools/AssetGen/gallery-check.js`(Playwright)와 로컬 서버 `serve-gallery.mjs`로 할 수 있다. 게임 렌더러 캡처는 `TestClient/Assets/verification`에 있다.

## 현재 수량

- 런타임 PNG는 930개다(`_` 접두 검수 이미지 제외). SVG는 개별 파일 827개와 애니메이션 시트 103개(프레임 451개)다.
- 분류: 캐릭터·장비(앞·뒤·측면, 머리 4종, 공격용 무기 그림), 장신구·보석 아이콘, 몬스터 7종과 마을 NPC 3종의 방향·상태 시트, 지형·경계·물·포털, 오브젝트, UI(아이템·스킬·버프·상태 아이콘, 등급 테두리, 버튼·패널·바·탭·초상화·커서), 연출(스킬·투사체·명중·회복·버프·피해 숫자·사망·부활·레벨업·먼지·등장).

## 장비 구성

장비 마스터는 180종이다. 모자·상의·하의·방패·장신구·보석이 각 24종, 무기가 36종이다. 여기에 BasicLook 11종과 재료 3종이 더해져 아이템 마스터는 194종(`data/master/item.csv`)이다.

- 복장은 16개 테마(번호 9~24)로 갑옷·로브·가죽·비늘의 실루엣, 머리 장식, 방패 형태와 문양을 구분한다. 번호 9~24의 복장에 무기 12~27을 짝짓고 무기 28~36은 추가 특색 무기다. 세트는 외형 조합일 뿐 세트 효과나 직업 제한은 없다.
- 활·쇠뇌·지팡이 같은 구분은 외형이다. 공격 판정·스킬·사거리는 직업 규칙을 따른다. 장신구·보석은 아이콘과 능력치로만 존재하고 몸에 붙는 렌더링은 없다.
- 신규 무기의 공격력은 `3 + 요구 레벨 × 3`이며 같은 레벨의 보스 확정 무기보다 낮다. 능력치·등급·가격은 `item.csv`가 원본이다.

| 테마(복장 번호) | 요구 레벨 | 획득 |
|---|---:|---|
| 항구 용병(9), 달빛 학자(10), 여명 기사(11), 비취 파수꾼(12) | 2/3/4/5 | 대장장이 (부위별 180/360/650/950골드) |
| 사막 유랑자(13) | 2 | 슬라임 |
| 설원 사냥꾼(14) | 3 | 들개 |
| 황동 공병(15) | 4 | 박쥐 |
| 태양 성직자(16) | 5 | 고블린 |
| 황혼 마녀(17), 홍련 무사(21) | 6 | 골렘 |
| 현무암 수호자(18), 수정 예언자(22) | 7 | 골렘 |
| 산호 해적(19), 천공 근위대(23) | 8 | 오우거 |
| 폭풍 전령(20), 흑요석 추적자(24) | 9 | 오우거 |

추가 무기 28~36(장미 결투검, 쌍날 분쇄도끼, 황동 손쇠뇌, 해신 삼지창, 영혼 등불지팡이, 사슬 파쇄추, 가시 수호검, 용각 대궁, 별무늬 룬대검)은 요구 레벨 5/6/6/7/7/8/8/9/9에 따라 고블린·골렘·오우거에게서 얻는다.

- 사냥으로 얻는 신규 93종은 모두 귀속·판매가 0이다. 일반 몬스터는 품목별 12/1000, 골렘·오우거는 20/1000 확률이며 드롭 행은 독립 판정이라 한 번에 여러 개가 나올 수 있다. 확률의 원본은 `data/master/npc_drop.csv`, 상점 재고는 `data/maps/1-village.json`이다.
- 인벤토리가 가득 차면 일반 드롭은 포기 알림을 받는다. 보스 퀘스트의 확정 보상은 별도로 보호된다. 퀘스트·상점 규칙은 [경제·사회 시스템](../mmorpg-server-architecture-book.html#ch14)을 본다.

## 어셋과 서버 상태의 연결

그림은 연출일 뿐 전투 판정을 바꾸지 않는다. 서버가 확정한 상태를 클라이언트가 읽어 그린다.

- **NPC 그림 선택**: `NpcEnterData.NpcTypeId`로 종류를 받아 `npc-visuals.json`에서 그림을 찾는다. 등록되지 않은 종류는 명시적인 대체 그림과 ID를 표시한다.
- **공격·피격 자세**: Field 루프에서 성립한 기본 공격과 NPC 반격마다 `AttackSequence`가 증가한다. Enter는 초기 기준만 설정하고 더 큰 순번의 Delta를 받아야 연출을 시작하므로 같은 Delta를 다시 받아도 재생하지 않는다. 스킬은 성공 응답으로 시전하고 HP 감소는 피격 자세를 만든다. 정면 공격은 `weapon_*_attack`을, 측면·뒷면은 해당 방향 그림을 본 회전으로 움직인다.
- **이동 먼지·등장 효과**: 이동 거리에 따라 먼지를 만들고, 시야에 새로 들어온 NPC에는 등장 효과를 쓴다. 등장 효과는 리스폰 판정이 아니라 AOI 진입 표현이다. 맵 전이와 재접속에서는 연출 목록을 비운다.
- **지형·오브젝트**: 지형 `Cave/Lava/Snow/Swamp`는 enum 끝에 추가해 저장 번호를 보존했다. 오브젝트 13종은 실제 맵에 배치한다.
- **UI**: 초상화·HP 바·미니맵 테두리·커서·인벤토리 탭 아이콘을 연결했다. 서버가 MP를 보내지 않으므로 MP 바를 가짜 값으로 그리지 않는다.
- **머리 모양**: `CharacterLook.HairStyle`은 코드 저장용으로 그대로 쓴다. 코드 `1008~1011`이 그림 번호 `1~4`에 대응하고 기존 `1003 → 0`도 유지한다. `CharacterBasicLook`과 `Item`에 등록된 머리 목록을 생성 화면에 전달하고 DBWorker가 허용 여부를 다시 검증한다. 테이블·컬럼 변경은 없다.
- **복장**: 오프라인 `EquipmentScene`의 외형 선택은 온라인 장비를 지급하지 않는다. 온라인 장착은 서버 인벤토리와 DBWorker 저장을 거친다.
- **초상화·일부 탭 표식**: 해당 UI 기능이 생길 때 연결할 제작 완료 자산이다. 퀘스트 표식도 같다.

## 버전

패킷 구조가 바뀌면 프로토콜 버전을 올리고(`SharedProtocol/PacketHeader.cs`, 현재 4), 외형·콘텐츠가 바뀌면 클라이언트 콘텐츠 버전을 올린다(`SharedProtocol/ClientBuild.cs`, 현재 1.3.1). MemoryPack 객체에 필드를 추가하면 구버전이 읽지 못하므로 서버와 클라이언트를 함께 배포한다. LoginServer의 `ClientAccess:MinimumClientVersion`(현재 `1.3.1`)을 같은 값으로 맞추고, 환경변수로 재정의한다면 그것도 맞춘다. `ClientUpdateUrl`의 예제 주소는 실제 배포 주소로 바꾼다. 패킷 규약은 [네트워크 프로토콜](../mmorpg-server-architecture-book.html#ch03)을 본다.

배포 시 서버와 클라이언트의 맵·PNG·마스터를 같은 릴리스로 반영한다. 새 아이템이나 머리 코드가 저장된 뒤에는 이전 마스터나 구버전 바이너리만으로 되돌리지 않는다. 구버전은 새 코드를 처리하지 못하므로 변환 마이그레이션이나 Master/Game의 일관된 복구 계획이 필요하다.

## 한계

- 온라인 연출(공격 자세, 등장, 먼지)은 코드 연결과 오프라인 화면 검사까지 확인했다. 사람이 직접 조작하는 온라인 실전 검수는 별도다.
- 직업별 장기 경제 균형과 모든 복장 조합의 수동 검수는 하지 않았다.

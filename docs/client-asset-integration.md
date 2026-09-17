# 게임 어셋 후속 연결

- [x] 새 지형 4종·오브젝트 13종의 공용 타입, 충돌 정의와 렌더러를 연결한다.
- [x] 공격·시전·피격 자세와 몬스터 공격·등장·이동 연출을 서버 상태에 연결한다.
- [x] 기존 UI에 초상화·커서·탭·HP 바 어셋을 연결한다(MP는 서버 상태가 없어 미표시).
- [x] 기존 CharacterLook 저장 구조를 유지하면서 머리 모양 선택·조회·외형 전송을 연결한다.
- [x] 추가 콘텐츠의 데이터·맵 배치 범위를 확정하고 반영한다([확장 기록](content-expansion.md)).
- [x] 단위 테스트·SQLite DB 계약·클라이언트 로직·오프라인 화면 검사를 수행하고 배포/복구 절차를 기록한다.
- [x] 후속 확장에서 MySQL 8 계약 및 Redis를 포함한 신규 콘텐츠 온라인 검사를 수행한다(상세 범위는 확장 기록).

## 범위

어셋 제작 기록의 미연결 항목을 이어서 처리한다. 기존 장비·전투·생성의 검증과 멱등 처리 경로를 유지한다. 1차에서는 가격·신규 퀘스트·보스 보상을 보류했다. 이후 사용자 승인에 따라 [콘텐츠 확장 설계](content-expansion.md)에 신규 규칙을 정의하고 구현했다. CI 및 서브에이전트는 사용하지 않는다. 실행 중인 서비스나 기존 DB를 임의로 갱신하지 않고, 검증에는 격리된 환경을 사용한다.

## 구현 결과

- 지형 `Cave/Lava/Snow/Swamp`를 enum 끝에 추가하여 기존 저장 번호를 보존했다. 맵 기호는 `V/A/N/M`이다. 용암은 이동을 막으며, 피해·늪 감속 같은 새 전투 규칙은 넣지 않았다. 새 오브젝트 13종은 SVG 크기에 맞춘 풋프린트와 충돌 정의를 갖는다. 타입 지원과 실제 맵 배치는 별개다.
- Field 루프에서 성립한 기본 공격과 NPC 반격의 `AttackSequence`가 증가한다. Enter는 초기 기준만 설정하고, 더 큰 순번의 Delta를 받아야 연출한다. 같은 Delta를 다시 받아도 재생을 시작하지 않는다. 스킬은 기존 성공 응답으로 시전하며 HP 감소는 피격 자세를 만든다. 다른 플레이어도 전송된 방향과 이동 상태로 그린다.
- 정면 공격은 `weapon_*_attack`을 사용하고, 측면·뒷면은 해당 방향 그림을 본 회전으로 움직인다. 이동 거리에 따른 먼지, 시야에 새로 들어온 NPC의 등장 효과를 연결했다. 등장 효과는 실제 리스폰 판정이 아니라 AOI 진입 표현이다. 맵 전이·재접속에서는 연출 목록을 비운다.
- 초상화·HP 바·미니맵 테두리·마우스 커서·6개 인벤토리 탭 아이콘을 연결했다. 테두리의 중앙을 생략할 수 있게 하여 지도와 HP를 가리지 않는다. 서버에서 MP를 보내지 않으므로 MP 바를 가짜 값으로 표시하지 않는다. 퀘스트 표식은 해당 NPC 기능을 넣을 때 연결한다.
- 기존 `CharacterLook.HairStyle`은 코드 저장용으로 그대로 사용한다. 신규 코드는 `1008~1011`, 그림 번호는 `1~4`이며 기존 `1003 → 0`도 유지한다. `CharacterBasicLook`과 `Item`에 등록된 머리 목록을 생성 화면에 전달하고 DBWorker가 허용 여부를 재검증한다. 장비를 다시 불러오거나 재입장해도 저장된 코드를 그림 번호로 해석한다. DB 테이블 추가·컬럼 변경은 없다.
- 프로토콜은 **3**, 클라이언트 빌드는 **1.2.0**이다. 외형 및 AOI 구조가 바뀌므로 서버·클라이언트를 함께 업데이트해야 한다.

## 후속 콘텐츠 반영

사용자가 새 상점·퀘스트·보스 규칙 설계까지 승인했다. 장비 38종·몬스터 4종·퀘스트 4개와 마을 서비스 NPC 3명, 신규 지역 2개를 반영했다. 상점·퀘스트 UI와 거리·재고·멱등 검증도 연결했다. 아래 검사 표와 배포 절차는 **1차 작업 당시 기록**이며, 현재 버전은 프로토콜 4·클라이언트 1.3.0이다. 최신 검사·배포·복구 조건은 [확장 기록](content-expansion.md)을 따른다. 실제 서비스 DB 배포는 수행하지 않았다.

## 검증 — 2026-09-17 11:17 KST

| 검사 | 결과 |
|---|---|
| TestClient 빌드 | 경고 0개·오류 0개 |
| 전체 단위 테스트 | 170개 통과, 실패·건너뜀 0개 |
| SQLite DB 계약 | R01~R11 통과. 머리 5개 선택·저장·재조회·멱등 재처리·잘못된 코드 거절 포함 |
| Redis R12 | 초기 실행은 로컬 Redis 접속 실패. DB 전용 모드에서는 명시적으로 제외했으며 Redis 통과로 간주하지 않음 |
| 마스터 데이터 검사 | 아이템 35개·NPC 3종·스킬 10개·퀘스트 3개·NPC 배치 18개 통과. DB에는 반영하지 않음 |
| 클라이언트 로직 검사 | 머리·4방향·공격/시전/피격·중복 억제·로컬 저장·IME 검사 통과 |
| 실제 게임 실행 | 필드·연출 검수 씬 각각 종료 코드 0, 캡처 시각 확인 |
| MySQL·온라인 종단 | 미수행. SQLite 결과를 MySQL 검증으로 대신하지 않음 |

[필드 화면](../TestClient/Assets/verification/integration-field.png), [공격·시전·피격 자세 화면](../TestClient/Assets/verification/integration-combat.png)을 남겼다.

```powershell
dotnet build TestClient/TestClient.csproj --no-restore -p:UseSharedCompilation=false
dotnet test tests/UnitTests/UnitTests.csproj --no-restore -p:UseSharedCompilation=false
dotnet run --project tests/ImplementationChecks --no-restore -p:UseSharedCompilation=false -- --provider Sqlite --database-only
dotnet run --project tools/DataPipeline --no-restore -p:UseSharedCompilation=false -- --validate
# --client-only-smoke는 MMORPG_CLIENT_SAVE_PATH를 별도 새 경로로 지정한 뒤 실행한다.
dotnet TestClient/bin/Debug/TestClient.dll --client-only-smoke
```

DB 계약 검사는 전용 임시 DB를 만들고 종료 시 삭제한다. `--database-only`를 생략하면 기존대로 Redis 검사까지 요구한다. 이번 검수에서는 실제 서비스 DB를 가져다 쓰지 않았다.

## 배포 및 복구

1. 먼저 MySQL 8 계약 및 온라인 검사 환경을 준비하고 신규/기존 캐릭터의 입장·장비 변경·머리 표시·전투·재접속을 검사한다. 이는 아직 남은 릴리스 게이트다.
2. 운영 반영 전 기존 바이너리·맵·마스터 CSV와 Master/Game DB의 일관된 백업을 확보하고, 기존 정상 종료 절차로 접속을 막고 writer 저장을 마친다. 이번 작업은 실제 배포를 수행하지 않는다.
3. 기존 마이그레이션 버전은 유지한다. `DataPipeline --validate` 후 대상 환경의 기존 `--import` 절차로 마스터의 머리 코드 4개를 반영한다. 접속 문자열을 로그나 문서에 붙여 넣지 않는다.
4. DBWorker·Login·Gateway·Field 및 클라이언트 1.2.0을 같은 릴리스로 배포한다. 운영 `ClientAccess:MinimumClientVersion`은 `1.2.0`으로 설정하고, `ClientUpdateUrl`에는 실제 배포 주소를 사용한다. 맵 파일을 변경할 후속 배포에서는 모든 프로세스에 동일 파일을 제공해야 한다.
5. 기본 머리 캐릭터가 그대로 보이는지, 새 머리 캐릭터의 재입장·외형 전송·장비 변경 시 머리가 유지되는지, 구버전 접속이 거절되는지 확인한 뒤 접속을 연다.
6. 신규 캐릭터 생성을 허용하기 전 실패했다면 백업한 바이너리와 Master 데이터를 함께 되돌린다. **신규 머리 코드가 저장된 뒤에는 단순 다운그레이드하지 않는다.** 구버전은 새 머리 목록과 코드를 처리하지 못하므로, 별도 승인된 코드 변환 마이그레이션 또는 Master/Game의 일관된 복구 계획이 필요하다. 임의 삭제나 전체 Game DB 덮어쓰기로 복구하지 않는다.

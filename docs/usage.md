# 프로젝트 사용 안내

[로컬 실행](#빠른-시작) · [검증](#로컬-검증) · [DB 전환](#관계형-db-검증과-운영-전환) · [기획 데이터 작성·반영](#data-pipeline)

로컬 개발 환경에서 데이터베이스를 준비하고 전체 서버와 TestClient를 실행하며, 필요한 검증을 수행하는 방법을 한곳에 정리한 문서다. 서버별 단독 실행 설정은 각 서버의 README를 참고한다.

## 준비 사항

- .NET SDK **10.0.400 이상**이 필요하다(`global.json`). `dotnet --version`으로 확인한다.
- **Windows PowerShell 5.1**(`powershell.exe`)이 필요하다. 로컬 실행·검증 스크립트는 5.1 기준이고 PowerShell 7(`pwsh`)은 지원하지 않는다. Login의 자체 서명 인증서를 5.1의 `ServicePointManager` 콜백으로 고정하기 때문이다.
- Windows 11이 필요하다. TestClient와 로컬 실행·검증 스크립트가 쓴다(MonoGame WindowsDX + WinForms, 한글 폰트로 시스템의 "맑은 고딕"). `Start-Servers.ps1`을 `-SkipChecks` 없이 쓰면 `Run-Checks.ps1`이 TestClient와 AssetGen까지 빌드하므로 같은 조건이 필요하다. 서버만 빌드·테스트할 때는 Linux도 된다: `dotnet build MMORPG.slnx`, `dotnet test tests/UnitTests/UnitTests.csproj`.
- Redis는 Windows에 공식 배포판이 없으므로 WSL 안에 설치해 띄우는 것이 가장 간단하다: `wsl sudo apt install redis-server` 후 `wsl redis-server --daemonize yes`(Ubuntu는 설치 때 서비스가 이미 떠서 `Address already in use`가 날 수 있다. 그러면 이미 떠 있는 것이다). WSL2는 `127.0.0.1:6379`로 Windows에서 그대로 접속된다.
- 전체 온라인 구성을 실행하려면 Redis가 `127.0.0.1:6379`에서 실행 중이어야 한다. 그 포트가 이미 다른 Redis에 잡혀 있으면 `MMORPG_REDIS` 환경변수로 주소를 바꿔 준다(예: `127.0.0.1:6380`). 실행 스크립트와 검증 도구가 같은 값을 본다.
- 서버 간 링크는 TLS로 감싼다. `Start-Servers.ps1`이 `.local-data/certs/internal-dev.pfx`를 없으면 만들어 쓰므로 따로 준비할 것은 없다. 인증서를 다시 만들려면 `tools/local/New-DevCertificate.ps1 -Force`를 쓴다.
- 기본 관계형 데이터베이스는 SQLite다. MySQL과 PostgreSQL은 provider 공통 계약을 검증하거나 운영 provider를 전환할 때만 필요하다.
- 내부 키와 DB 비밀번호는 저장소나 설정 파일에 기록하지 않고 환경변수 또는 운영 비밀 저장소로 주입한다.

## 빠른 시작

저장소 루트의 PowerShell에서 다음 순서로 실행한다.

```powershell
dotnet build MMORPG.slnx -c Debug                       # 서버·도구·테스트 (초기화 스크립트가 빌드 산출물을 쓴다)
dotnet build TestClient/TestClient.csproj -c Debug      # Windows 전용 클라이언트
./tools/local/Initialize-Development.ps1               # SQLite DB 생성·마이그레이션·기획 자료 반영
$env:MMORPG_INTERNAL_KEY = [Guid]::NewGuid().ToString("N")   # 로컬 전용 임의 키. 쌍별 내부 키를 여기서 유도한다
./tools/local/Start-Servers.ps1 -SkipChecks             # Redis 가 떠 있어야 한다. -SkipChecks 를 빼면 기동 전에 검사도 돈다
& ./TestClient/bin/Debug/TestClient.exe                # Start-Servers.ps1 을 실행한 같은 PowerShell 세션에서
```

TestClient는 `Start-Servers.ps1`을 실행한 **같은 PowerShell 세션**에서 띄운다. Login 인증서 지문 환경변수 `MMORPG_LOGIN_THUMBPRINT`를 그 세션에서 물려받는다. TestClient의 기본값은 온라인 모드다(`SaveData.ClientOnly` 기본값 false). 지문이 있으면 `clientsettings.json`의 http Login 주소를 같은 호스트·포트의 https로 바꿔 쓴다. 서버 없이 로컬로만 해 보려면 실행 폴더(`TestClient/bin/Debug`)의 `SaveData.json`에 `"ClientOnly": true`를 둔다.

`Initialize-Development.ps1`은 `.local-data/sqlite` 아래에 `account.db`, `master.db`, `game-world-1.db`, `game-world-2.db`, `log.db`를 만든다. 다시 실행하면 `SchemaVersion`과 기준 자료를 확인하면서 사용자 계정과 캐릭터는 보존한다. 다른 작업과 데이터를 격리하려면 `.local-data` 아래의 별도 경로를 `-DataDirectory`로 전달한다.

이 도구는 두 단계로 돈다 — **마이그레이션으로 스키마를 최신까지 올리고, 기획 자료 파이프라인으로 자료를 반영한다.** 이미 만들어 둔 개발 DB가 있어도 한 번 더 실행하면 부족한 마이그레이션만 적용된다. 사용자 계정과 캐릭터는 보존된다. **기존 계정의 비밀번호도 그대로 쓸 수 있다** — 다음 로그인에 성공하는 순간 새 해시로 조용히 옮겨진다.

**기준 자료는 덮어쓴다.** 아이템·스킬·NPC·퀘스트 값의 원본은 `data/` 아래의 CSV이고, 이 도구를 다시 실행하면 DB에서 직접 고친 값은 CSV 값으로 되돌아간다. 예전에는 "이미 있는 행은 건드리지 않는다"였지만, 그 규칙이 있으면 CSV를 고쳐도 서버에 반영되지 않는다. 자세한 이유는 [기획 데이터 파이프라인](usage.md#data-pipeline) 4.1절.

### 전투 수치 조정

전투 수치의 원본은 **`data/master/*.csv`** 이고, 파이프라인이 그것을 Master DB의 네 표에 반영한다. FieldServer는 시작할 때 이 표를 한 번 읽으므로 CSV를 고치고 → 반영하고 → **FieldServer를 다시 시작**하면 밸런스가 바뀐다 — 재컴파일은 필요 없다.

```powershell
dotnet tools/DataPipeline/bin/Debug/net10.0/DataPipeline.dll --validate
dotnet tools/DataPipeline/bin/Debug/net10.0/DataPipeline.dll --import --provider Sqlite --data-directory .local-data/sqlite
```

DB에서 값을 직접 고쳐도 서버는 그 값을 읽는다. 다만 다음 반영에서 CSV 값으로 되돌아간다.

| 표 | 바꾸면 달라지는 것 |
| --- | --- |
| `ClassStat` (`class_stat.csv`) | 직업·레벨별 최대 HP, 공격, 방어, 이동 속도, 기본 공격 사거리와 쿨다운 |
| `LevelExp` (`level_exp.csv`) | 레벨별 필요 경험치. `NeedExp = 0`인 레벨이 상한이다. |
| `NpcType` (`npc_type.csv`) | NPC 종류별 HP, 공격, 방어, 경험치·골드 보상, 리스폰 시간, 반격 쿨다운 |
| `NpcDrop` (`npc_drop.csv`) | NPC 종류별 드롭 아이템과 확률(천분율) |

`NpcSpawn.NpcTypeId`가 배치된 NPC와 `NpcType`을 잇는다. 자세한 내용은 [전투와 성장 시스템](../mmorpg-server-architecture-book.html#ch13)에 있다.

### 스킬 값 조정

스킬은 `data/master/skill.csv` 가 원본이고 Master DB의 `Skill` 표에 반영된다. 줄의 값을 바꾸면 다른 스킬이 되고 줄을 추가하면 새 스킬이 생긴다. `Kind`는 `0=피해, 1=회복, 2=버프`, `Target`은 `0=대상 지정, 1=자신`, `BuffKind`는 `1=공격력, 2=이동 속도, 3=방어`이며 `ClassCode`는 `0=전사, 1=마법사, 2=궁수, 255=모든 직업`이다. FieldServer는 시작할 때 표를 한 번 읽으므로 값을 바꾼 뒤에는 FieldServer를 다시 시작한다. 캐릭터는 조건을 만족하는 스킬을 생성 시점과 레벨업 시점에 습득하며, 배우지 않은 스킬은 직업·레벨이 맞아도 쓸 수 없다.

```powershell
./tools/local/Initialize-Development.ps1 -DataDirectory ./.local-data/my-run
./tools/local/Start-Servers.ps1 -DataDirectory ./.local-data/my-run
```

`Start-Servers.ps1`은 기본적으로 로컬 검사와 DB 초기화를 수행한 뒤 다음 15개 프로세스를 숨김 창으로 시작한다. `-Map1Channels`는 월드 1 Map 1의 채널 수(2 이상)다. 기본 2이고 3 이상을 주면 3번째 채널부터 FieldServer가 더 뜬다.

- 공용 LoginServer와 CharacterInfoServer를 각각 1개 시작한다.
- 월드 1과 2에 DBWorkerServer와 NPCServer를 각각 1개씩 시작한다.
- 월드 1의 Map 1과 Map 2에는 채널 1·2의 FieldServer를 각각 시작하고(`field-world-1-map-1`, `field-world-1-map-1-ch2`, `field-world-1-map-2`, `field-world-1-map-2-ch2`), 월드 2의 Map 1과 Map 2에는 FieldServer를 각각 1개씩 시작한다.
- 월드 1에 GatewayServer A/B, 월드 2에 GatewayServer A를 시작한다.

시작한 프로세스의 PID, `dotnet` 실행 파일과 DLL 경로는 `.local-data/server-pids.json`에 기록된다. 표준 출력과 오류 로그는 `.local-data/server-logs`에서 확인한다.

사용을 마치면 다음 명령으로 이 도구가 시작한 프로세스만 종료한다.

```powershell
./tools/local/Stop-Servers.ps1
```

세션에 `MMORPG_INTERNAL_KEY`가 없으면 drain 요청을 건너뛰고 경고만 남긴 채 프로세스를 강제 종료한다. 정상 종료(저장 후 종료)를 하려면 `Start-Servers.ps1`을 실행한 세션에서 호출한다.

종료 도구는 기록한 PID의 실행 파일과 명령행 DLL이 모두 일치할 때만 종료한다. 다른 `dotnet` 프로세스나 같은 포트를 사용하는 프로세스를 일괄 종료하지 않는다. 장애 확인을 위해 기록된 프로세스 하나만 종료할 때는 `-Name`을 사용한다.

### TestClient만 빠르게 확인할 때

월드 1개, Gateway 1개, Field Map 1개만 있으면 되는 단순 클라이언트 확인은 `Start-Servers.ps1` 대신 `Start-MinimalServers.ps1`로 6개 프로세스(LoginServer, CharacterInfoServer, DBWorkerServer 월드1, FieldServer 월드1 Map1, GatewayServer 월드1, NPCServer 월드1)만 시작한다. Redis가 이미 실행 중이어야 하며 주소는 `MMORPG_REDIS`를 따른다(기본 `127.0.0.1:6379`). Minimal은 인증서를 만들지 않으므로 Login은 http, Gateway는 평문으로 열리고 기동 때 readiness를 기다리지 않는다. 그래서 TestClient는 지문 없이 http 주소로 접속한다.

```powershell
./tools/local/Start-MinimalServers.ps1
& ./TestClient/bin/Debug/TestClient.exe
```

WorldList에는 World 2도 표시되지만 해당 월드용 서버는 시작하지 않으므로 World 1만 선택한다. 종료는 동일하게 `Stop-Servers.ps1`을 사용한다.

## TestClient 사용

온라인 모드에서는 계정 생성 또는 로그인, 월드 선택, 캐릭터 선택·생성, Gateway 입장, Field 이동 순서로 진행한다. 캐릭터 생성 시 체형과 직업을 선택할 수 있고, 온라인 필드의 `장비` 버튼에서 서버 인벤토리를 조회하고 장비를 변경할 수 있다. 변경된 외형은 같은 맵의 다른 클라이언트에도 전파된다.

필드에서는 방향키나 WASD로 이동하고 NPC를 클릭해 대상을 지정·공격하며 `1`~`9` 키로 직업 스킬을 사용한다. `F1`은 오브젝트 콜리전 표시를 켜고 끈다. 오른쪽 아래 미니맵으로 맵 전체와 현재 화면 범위를 확인할 수 있다.

상단 상태 표시줄에 서버가 계산한 레벨·경험치·골드와 합산된 공격·방어가 나온다. NPC를 처치하면 경험치·골드와 드롭이 들어오고 레벨업하면 능력치가 오르며 새 스킬을 배운다. HP가 0이 되면 사망 상태가 되어 이동·공격·스킬이 모두 막히고, 화면 가운데 안내가 뜬 뒤 대기 시간이 지나면 `R` 키로 부활한다. 사망 상태는 저장되므로 죽은 직후 재접속해도 그대로다. `장비` 창의 `재료` 탭에서 드롭 아이템을 확인하고 클릭해 버릴 수 있다.

개발 시작 화면은 `login`, `select`, `create`, `field`, `equip` 인자로 선택한다. 서버 없이 장비 그래픽과 로컬 저장만 확인하려면 실행 폴더의 `SaveData.json`에 `"ClientOnly": true`를 두고(기본값은 false, 온라인 모드) 다음 명령으로 장비 화면을 연다.

```powershell
dotnet run --project TestClient/TestClient.csproj -- equip
```

상세 조작법과 리소스 생성 도구는 [TestClient 안내](../TestClient/README.md)를 따른다.

## Login Server API

설정 없는 개발 기본 주소는 `http://<host>:25211`이지만, 로컬 통합 실행(`Start-Servers.ps1`)과 배포에서는 `LoginTls`를 켜 `https://<host>:25211`만 연다. 이때 `MMORPG_LOGIN_THUMBPRINT`로 서버 인증서를 고정하며, 지문을 준 클라이언트는 HTTP 주소를 거절한다(TestClient는 지문이 있으면 HTTP 주소를 같은 호스트·포트의 https로 바꿔 쓴다). `/ops/*`를 제외한 모든 엔드포인트는 `POST`와 `application/json`을 사용하고, 요청·응답 필드는 camelCase다. 업무 성공 여부는 응답 본문의 정수 `result`로 판단하며 `0`이 성공이다. 업무 오류는 HTTP 200, 입력 모델 검증 오류는 HTTP 400으로 응답한다.

| 엔드포인트 | 인증 | 설명 |
| --- | :---: | --- |
| `POST /CreateAccount` | 불필요 | 계정을 생성한다. |
| `POST /Login` | 불필요 | 로그인하고 인증 토큰을 발급한다. |
| `POST /WorldList` | 필요 | 접속 가능한 월드 목록을 조회한다. |
| `POST /CharacterList` | 필요 | 월드의 캐릭터와 체형·직업·외형을 조회한다. |
| `POST /CharacterCreationDefaults` | 필요 | 허용된 체형·직업·기본 외형 값을 조회한다. |
| `POST /CreateCharacter` | 필요 | 캐릭터와 직업별 기본 장비를 생성한다. |
| `POST /DeleteCharacter` | 필요 | 소유 캐릭터를 소프트 삭제한다. |
| `POST /EnterField` | 필요 | 일회용 필드 입장 토큰과 Gateway 주소를 발급한다. |
| `POST /EnterFieldQueue` | 필요 | 정원이 찼을 때 SSE로 대기 순번과 최종 입장 결과를 밀어 준다. |

`/Login` 요청에는 호환성 판정을 위한 `clientVersion`이 필요하다. 운영 API는 `/ops/*` 아래에 있으며 `X-Ops-Key`와 `X-Ops-Actor` 헤더를 요구한다. 점검·공지·강제 종료·제재·텔레포트·아이템 지급/복구·캐릭터 이관·스케일링·이상 신고 검토를 제공하며 상세 계약은 [LoginServer HTTP API](../LoginServer/docs/http-api.md)를 본다.

`/Login`과 `/CreateAccount`를 제외한 요청에는 `accountId`와 `authToken`이 필요하다. 일반적인 인증과 입장 순서는 다음과 같다.

1. `/CreateAccount`로 계정을 생성한다.
2. `/Login` 응답의 `accountId`와 `authToken`을 보관한다.
3. `/WorldList`와 `/CharacterList`로 월드와 캐릭터를 선택한다.
4. `/EnterField`에서 `enterFieldToken`과 Gateway 주소를 받는다.
5. Gateway TCP 연결에서 입장 토큰을 한 번만 사용한다.

인증 토큰은 Redis 세션과 비교한다. 입장 토큰은 여러 Gateway가 동시에 소비해도 하나의 요청만 성공한다. 전체 요청·응답 필드와 오류 코드는 [LoginServer HTTP API](../LoginServer/docs/http-api.md), 데이터 구조는 [DB 스키마](../LoginServer/docs/db-schema.md)를 따른다.

## 로컬 검증

전체 프로젝트 빌드와 SQLite 구현 회귀 검사는 다음 명령으로 실행한다.

```powershell
./tools/local/Run-Checks.ps1
```

온라인 구성과 장애 복구까지 확인하려면 목적에 맞는 검증 도구를 실행한다.

```powershell
./tools/local/Invoke-EndToEndChecks.ps1
./tools/local/Invoke-FailureRecoveryChecks.ps1
./tools/local/Invoke-DatabaseProviderChecks.ps1
```

- `Invoke-EndToEndChecks.ps1`은 15개 프로세스에서 계정·캐릭터·입장·이동·장비·외형 전파·NPC·맵 전이·재접속 복원을 검증한다.
- `Invoke-FailureRecoveryChecks.ps1`은 격리된 SQLite 데이터로 Field와 Gateway 장애, 임대 만료, 전체 재기동, NPC와 Map 2 복구, ClientOnly 저장을 검증한다.
- `Invoke-DatabaseProviderChecks.ps1`은 SQLite·MySQL·PostgreSQL의 공통 저장 계약을 검증한다.

각 검증 도구는 실패하더라도 자신이 기록한 서버와 격리 DB 프로세스를 정리한다.

## 관계형 DB 검증과 운영 전환

`Invoke-DatabaseProviderChecks.ps1`은 로컬 전용 MySQL과 PostgreSQL을 각각 `127.0.0.1:33307`, `127.0.0.1:55432`에서 시작한다. `db03_account`, `db03_master`, `db03_game1`, `db03_game2`, `db03_log`라는 격리된 검증 DB(이름의 `db03`은 스크립트가 쓰는 고정 접두사다)만 초기화하고 종료 시 두 프로세스를 정리한다. MySQL 기본 위치는 `C:\Program Files\MySQL\MySQL Server 8.0`이며, PostgreSQL 은 `-PostgreSqlBin` 인자 → `MMORPG_POSTGRESQL_BIN` 환경변수 → PATH 의 `postgres.exe` → `.local-data\postgresql-*\pgsql\bin` 순서로 찾는다(무설치 zip 판도 된다).

검사는 세 provider에서 스키마·Unicode·제약 조건, 자동 ID·트랜잭션·FK·월드 격리, writer lease·epoch·version, 요청 멱등성, 장비 계약, SQLite 전진 migration, NPC owner와 batch 저장을 확인한다. Redis는 관계형 provider와 별도로 `127.0.0.1:6379`에서 실행 중이어야 한다.

운영 provider는 다음 순서로 전환한다.

1. 대상 DB를 준비한다.
2. 마이그레이션을 적용한다 — `tools/deploy/Invoke-Migrations.ps1 -Provider MySql -ConnectionPrefix "..."`. `database/schema/`는 삭제됐다. 스키마의 원본은 `database/migrations/<provider>/<database>/` 하나뿐이다.
3. 기획 자료를 반영한다 — `DataPipeline.dll --import --provider MySql --connection-master "..." --connection-world-1 "..." --connection-world-2 "..."`. 월드마다 `--connection-world-N`을 요구한다(`data/master/world.csv` 기준). `database/fixtures/`도 삭제됐다.
4. `Invoke-DatabaseProviderChecks.ps1`로 공통 저장 계약을 검증한다.
5. 전체 서버를 종료한다.
6. LoginServer와 월드별 DBWorker의 provider와 연결 문자열을 변경한다.
7. 전체 서버를 시작하고 종단 흐름을 검증한다.

실행 중인 연결을 다른 엔진으로 바꾸는 hot switch와 SQLite 개발 데이터의 자동 이전은 지원하지 않는다. 기존 운영 데이터 이전은 ID, FK, 계정 hash/salt, Unicode collation, boolean 제약과 identity 다음 값을 확인하는 별도 작업으로 수행한다.

## 배포와 운영

개발 실행과 배포 실행은 스크립트가 다르다. 배포는 `bin/Debug`가 아니라 `artifacts/publish`를 띄우고,
프로세스 목록이 스크립트가 아니라 `tools/deploy/deployment.json`에 있다.

```powershell
tools\deploy\Publish-Servers.ps1                        # 테스트 통과 후 publish
tools\deploy\Invoke-Migrations.ps1 -Provider Sqlite -DataDirectory C:\mmorpg\data
tools\deploy\Start-Deployment.ps1                       # ReadyUrl 폴링하며 순서대로 기동
tools\deploy\Stop-Deployment.ps1                        # gateway -> field -> 나머지 순으로 drain 종료
```

필요한 환경변수 이름은 `tools/deploy/deployment.json`의 `${...}` 자리에 모두 적혀 있다(쌍별 내부 키 `MMORPG_KEY_*`, 서비스별 종료 키 `MMORPG_SHUTDOWN_KEY_*`, Redis 값 서명 키 `MMORPG_KEY_TICKET_SIGNING`·`MMORPG_KEY_OPS_BUS`·`MMORPG_KEY_GATEWAY_BUS`, 운영 API 키 `MMORPG_OPS_KEY`, `MMORPG_REDIS`, `MMORPG_DATA_DIR` 등).
값이 없으면 기동을 거부한다.

백업과 복구 훈련:

```powershell
tools\ops\Backup-Database.ps1 -Provider Sqlite -DataDirectory .\.local-data\sqlite
tools\ops\Invoke-RecoveryDrill.ps1        # 백업 -> 손상 -> 복구 -> 검증을 실제로 수행한다
```

절차와 장애 대응은 [운영 런북](operations-runbook.md)에 있다.

## 관련 자료

- 설계와 코드 설명은 [아키텍처·코드 해설서](../mmorpg-server-architecture-book.html)에서 찾는다.
- 배포·장애 대응·관측·게임 로그 질의는 [운영 런북](operations-runbook.md)을 따른다.
- 그래픽 제작과 재생성은 [클라이언트 어셋 규약](client-asset-production.md)을 따른다.

---

<a id="data-pipeline"></a>

## 기획 데이터 작성·검증·반영

기획자가 **프로그래머의 재배포 없이** 밸런스를 바꾸는 구조다. 상용 게임 개발 속도의 핵심이 이것이고,
이 저장소에서 가장 늦게 갖춰진 것도 이것이다.

```
data/**/*.csv, data/maps/*.json   →   DataPipeline --validate   →   --import   →   서버 재기동
      (기획자가 고친다)                 (참조·범위 검사)            (DB 반영)      (읽는다)
```

---

<a id="data-pipeline-2"></a>

### 1. 무엇이 자료가 되었나

이 태스크 전까지 게임의 원본은 세 군데에 흩어져 있었다.

| 자료 | 이전 | 지금 |
| --- | --- | --- |
| 맵 지형·오브젝트·포탈 | `SharedWorld/VillageMap.cs`의 칠하기 코드 | `data/maps/<id>-<이름>.json` |
| 아이템·NPC·스킬·퀘스트 | 일부는 상수, 일부는 `database/fixtures/*.sql` | `data/master/*.csv` |
| NPC 배치 | 고정 SQL | `data/game/npc_spawn.csv` |

`database/schema/`와 `database/fixtures/`는 **삭제했다.** 스키마의 원본은 `database/migrations/`,
자료의 원본은 `data/`다. 같은 것을 말하는 파일이 두 벌 있으면 반드시 한쪽이 뒤처진다.

---

<a id="data-pipeline-3"></a>

### 2. 파일 형식

<a id="data-pipeline-4"></a>

#### 2.1 마스터 자료 (`data/master/*.csv`)

전 월드가 공유하는 자료다. 첫 줄이 헤더이고 칸 이름이 DB 컬럼 이름과 같다.

| 파일 | 헤더 | 비고 |
| --- | --- | --- |
| `world.csv` | `WorldId,WorldName,GatewayIp,GatewayPort` | 월드 목록. **여기 있는 월드 수만큼 Game DB에 반영한다** |
| `item.csv` | `Code,Type,Name,Hp,Mp,LimitLevel,Attack,Defence,ImageNumber,Rarity,MaxStack,Tradable,Price` | 명시적 골드 가격 — 4.4절 |
| `item_type.csv` | `Code,Type,Name` | |
| `npc_type.csv` | `NpcTypeId,Name,MaxHp,Attack,Defence,ExpReward,GoldReward,RespawnMs,AttackCooldownMs` | |
| `npc_drop.csv` | `NpcTypeId,ItemCode,Permille` | 확률은 천분율 |
| `skill.csv` | `SkillId,Name,ClassCode,Kind,Target,Power,RangePixels,CooldownMs,DurationMs,BuffKind,BuffValue,RequiredLevel,Enabled` | |
| `quest.csv` | `QuestId,Name,Kind,TargetId,TargetCount,RequiredLevel,RewardExp,RewardGold,RewardItemCode,Enabled` | |
| `class_stat.csv` | `ClassCode,Level,MaxHp,Attack,Defence,MoveSpeed,AttackRange,AttackCooldownMs` | |
| `level_exp.csv` | `Level,NeedExp` | |
| `character_info.csv` | `Code,Exp,Level,Hp,Mp,LocationX,LocationY,Gold` | 신규 캐릭터 기본값. **정확히 한 줄** |
| `level.csv` | `Code,Level,Attack,Defence,Hp,Mp,NeedExp` | 레거시 표. **정확히 한 줄** |
| `basic_look.csv` | `Code,Type,Name` | |

<a id="data-pipeline-5"></a>

#### 2.2 월드 자료 (`data/game/npc_spawn.csv`)

```
WorldId,NpcId,MapId,NpcTypeId,SpawnX,SpawnY,PatrolX,PatrolY,MoveSpeed
```

`WorldId`로 어느 Game DB에 들어갈지 갈린다. 좌표는 픽셀이다.

<a id="data-pipeline-6"></a>

#### 2.3 맵 (`data/maps/<id>-<이름>.json`)

```json
{
  "mapId": 1,
  "name": "Village",
  "tileSize": 64,
  "spawnX": 1312,
  "spawnY": 896,
  "tiles": ["CCCC...", "CCGG...", ...],
  "objects": [ { "type": "...", "x": 0, "y": 0 } ],
  "portals": [ { "x": 0, "y": 0, "width": 0, "height": 0, "targetMapId": 2, ... } ]
}
```

`tiles`는 **글자 하나가 칸 하나**인 ASCII 격자다. 모든 줄의 길이가 같아야 한다.

| 글자 | 지형 | 걸을 수 있나 |
| --- | --- | --- |
| `G` 풀 · `D` 흙 · `R` 길 · `S` 모래 · `F` 밭 · `L` 바닥 · `B` 다리 | 지면 | ○ |
| `W` 물 · `C` 절벽 · `X` 벽 | 막힘 | ✕ |

**왜 ASCII 격자인가.** 이진 형식이나 타일 인덱스 배열보다 지형이 눈에 보인다. 텍스트 diff가 그대로
"어디가 바뀌었나"가 되고, 손으로 고칠 수 있다. 전용 에디터를 만들지 않기로 한 경계와 짝이 되는
선택이다.

<a id="data-pipeline-7"></a>

#### 2.4 `MapDataVersion`

맵 자료의 내용 해시다. 예전에는 사람이 올리는 상수였고, 그래서 **자료를 고치고 상수를 올리는 것을
잊는** 일이 생겼다. 지금은 파일에서 계산하므로 한 칸만 고쳐도 반드시 달라진다. 버전이 다른 프로세스는
서로 입장을 거절한다 — 절반만 갱신된 배포에서 지형이 서버마다 다른 상태를 막는다.

배포 배치가 저장소 구조와 다르면 `MMORPG_MAP_DIR` 환경변수로 맵 디렉터리를 직접 지정한다.

---

<a id="data-pipeline-8"></a>

### 3. 검증

**검증이 이 도구의 존재 이유다.** 잘못된 값을 그대로 DB에 넣으면 그 사실은 몇 시간 뒤 게임 안에서
"이상한 동작"으로만 드러난다. 여기서 걸리면 **파일 이름과 줄 번호**와 함께 즉시 알 수 있다.

```powershell
dotnet tools/DataPipeline/bin/Debug/net10.0/DataPipeline.dll --validate
```

```
검증 통과: 아이템 31, NPC 종류 3, 스킬 10, 퀘스트 3, NPC 배치 18
```

<a id="data-pipeline-9"></a>

#### 3.1 검사 항목

| 종류 | 내용 |
| --- | --- |
| 기본 키 중복 | 모든 표에서 같은 키가 두 번 나오면 오류 |
| 참조 무결성 | `npc_drop.NpcTypeId`/`ItemCode`, `quest.TargetId`/`RewardItemCode`, `npc_spawn.NpcTypeId`가 실제로 있는가 |
| 값 범위 | `Permille` 1~1000, `MaxStack` ≥ 1, `TargetCount` ≥ 1 |
| 맵 대조 | `npc_spawn`의 `MapId`가 존재하는가, **Spawn·Patrol 좌표가 걸을 수 있는 칸인가** |
| 행 수 | `character_info.csv`·`level.csv`는 정확히 한 줄 |

맵 대조가 특히 중요하다. 걸을 수 없는 칸에 배치된 NPC는 **오류 없이 그냥 게임에 나오지 않는다.**
런타임에서는 증상이 "그 몬스터가 안 보인다"뿐이고, 원인을 찾는 데 몇 시간이 든다.

<a id="data-pipeline-10"></a>

#### 3.2 오류가 있으면 반영하지 않는다

`--validate` 실패면 종료 코드 1이고, `--import`를 함께 줘도 **한 줄도 쓰지 않는다.** 절반만 반영된
자료가 검증 실패보다 나쁘다. 파일·칸 형식 오류(읽기 오류)가 있으면 표가 비어 있으므로 참조·범위 검증은
돌리지 않는다(같은 원인이 연쇄 오류로 번지는 것을 막는다). 읽기 오류를 고친 다음 실행에서 돈다.

검증이 보는 것에는 이런 것이 있다. 모든 CSV는 UTF-8이어야 한다(엑셀의 한국어 "CSV"는 CP949이므로 `CSV UTF-8`로 저장).
`class_stat`의 `ClassCode`는 정의된 직업이어야 하고, `class_stat`(ClassCode+Level)과 `npc_drop`(NpcTypeId+ItemCode)의
복합 키는 겹치면 안 된다. 직업·NPC 배치의 `MoveSpeed`는 0 초과 640 이하(`SharedWorld/MovementLimits.cs`: 이동 속도 버프가
최대여도 한 걸음이 벽 한 칸 64px을 넘지 않는 값)여야 한다. 오류에는 가능한 한 줄 번호가 붙고, 줄을 특정할 수 없으면 파일 이름만 쓴다.
`NpcDrop` 줄이 한 NPC에 아무리 많아도 오류가 아니다. 한 번의 처치로 받는 아이템은 Field가 8개로 자른다.

---

<a id="data-pipeline-11"></a>

### 4. 반영

```powershell
# SQLite (개발)
dotnet DataPipeline.dll --import --provider Sqlite --data-directory .local-data/sqlite

# MySQL / PostgreSQL
dotnet DataPipeline.dll --import --provider MySql `
  --connection-master "Server=db;User Id=svc;Password=$env:DB_PW;Database=master;" `
  --connection-world-1 "...Database=game_world_1;" --connection-world-2 "...Database=game_world_2;"
```

- `--source <디렉터리>`로 `data/` 대신 다른 디렉터리를 읽을 수 있다.
- 접속 대상은 `world.csv`가 정한다. 월드가 셋이 되면 `--connection-world-3` 을 요구한다.
- 3개 provider 모두에서 같은 코드가 돈다. 식별자는 provider dialect로 인용한다 — PostgreSQL은 인용하지
  않은 식별자를 소문자로 접기 때문에, 인용을 빠뜨리면 `relation "npcstate" does not exist` 로 실패한다.

<a id="data-pipeline-12"></a>

#### 4.1 덮어쓴다 — 그리고 지우지 않는다

이 두 규칙이 반영 정책의 전부다.

**덮어쓴다.** 예전 시딩은 "이미 있는 행은 건드리지 않는다"였다. 개발 DB를 다시 만들 때 손으로 고친
값을 지키려는 규칙이었지만, 그 규칙이 있으면 **기획자가 CSV를 고쳐도 서버에 반영되지 않는다.**
파이프라인이 생긴 지금은 CSV가 유일한 원본이고, 손으로 고친 값은 다음 반영에서 사라지는 것이 맞다.

**지우지 않는다 — 단, 참조하는 곳이 없거나 끌 수 있는 표는 예외다.** CSV에서 없어진 행을 DB에서 지우면 그 행을
참조하는 캐릭터 자료가 함께 깨진다. (그 아이템을 들고 있던 캐릭터, 그 퀘스트를 진행 중이던 캐릭터.) 쓰지 않을
자료는 `Enabled`를 0으로 두는 것이 맞다. 예외는 둘이다. `NpcDrop`은 다른 표가 참조하지 않으므로 CSV에서 없어진 줄을
DB에서도 지운다. `NpcSpawn`은 `NpcState`가 참조하므로 지우지 않고 CSV에서 없어진 배치를 `Enabled=0`으로 끈다.
`Item`·`NpcType`·`ClassStat` 같은 나머지 표의 삭제는 전파하지 않는다.

<a id="data-pipeline-13"></a>

#### 4.1.1 한 번에 반영한다

`--import`는 Master와 모든 월드 DB의 트랜잭션을 먼저 모두 열고 쓰기를 모두 끝낸 뒤 마지막에 차례로 커밋한다
(`GameDataImporter.ImportAllAsync`). 한 월드의 쓰기가 실패하면 아무것도 반영되지 않고 어느 월드인지 메시지에 나온다.
DB가 서로 다른 서버에 있어 진짜 분산 트랜잭션은 아니다. 남는 틈은 커밋 단계 자체의 실패뿐이고, 그때는 어디까지
커밋됐는지를 메시지에 적는다. 같은 자료로 다시 실행하면 수렴한다(멱등).

<a id="data-pipeline-14"></a>

#### 4.2 진행 중인 상태는 예외다

`NpcState`(NPC의 현재 위치·순찰 목표)는 **없을 때만 만들고 덮어쓰지 않는다.**
NPC 임대 행은 파이프라인이 만들지 않는다 — 임대가 맵 단위가 되면서 필요한 행을 첫 획득이 직접 만든다.
배치(`NpcSpawn`)는 기획 자료지만 현재 위치는 런타임 상태다. 반영할 때마다 NPC가 원위치로 순간이동하면
그것은 자료 반영이 아니라 사고다.

<a id="data-pipeline-15"></a>

#### 4.3 upsert 방식

`MERGE`도 `ON CONFLICT`도 쓰지 않는다. 문법이 provider마다 갈라지기 때문이다. `UPDATE` 한 번 → 0행이면
`INSERT` 순서로 한다. 왕복이 두 번이지만 파이프라인은 배포 때만 도는 도구라 그 비용이 문제되지 않는다.

<a id="data-pipeline-16"></a>

#### 4.4 가격과 판매 품목을 분리한다

`item.csv.Price`가 골드 구매가의 원본이며 수입 도구는 계산 없이 DB에 저장한다. 기존 재료 가격은 60골드로 보존했다. 신규 상점 장비는 180/360/650골드다. 드롭 전용 거래 가능 장비도 매입가 계산을 위해 가격이 있지만, 상점 판매 여부는 별개다.

`data/maps/*.json`의 `services[].stock`에 등록된 코드만 해당 NPC가 판매한다. NPC ID·위치·상호작용 반경·대화도 맵 데이터에 포함되어 맵 버전으로 보호된다. 판매는 기존대로 스택 전체 가격 합계의 50%를 내림한다. 장착품·귀속품은 매입하지 않는다.

가격·재고·참조 검증을 통과한 데이터만 배포한다. 예전 CSV에는 `Price` 열이 없으므로 새 수입 도구로 읽기 전에 열을 추가해야 한다. 상세 규칙은 [경제·사회 시스템과 기획 파이프라인](../mmorpg-server-architecture-book.html#ch14)을 따른다.

---

<a id="data-pipeline-17"></a>

### 5. 언제 무엇을 다시 띄워야 하나

| 고친 것 | 반영 방법 |
| --- | --- |
| `data/master/*.csv` (아이템·스킬·퀘스트·NPC 수치) | `--import` 후 해당 서버 재기동. 대부분 기동 시 한 번 읽는다 |
| `data/game/npc_spawn.csv` | `--import` 후 FieldServer 재기동 |
| `data/maps/*.json` | `--import`(검증용) + **모든** 게임 프로세스 재기동. `MapDataVersion`이 달라져 섞이면 입장이 거절된다 |
| 스키마 자체 | 이 도구가 아니라 마이그레이션. `docs/operations-runbook.md` 3절 |

자료를 기동 중에 다시 읽는 기능(핫 리로드)은 만들지 않았다. 필요해지면 그때 만든다 — 지금은
재기동이 초 단위이고, 핫 리로드는 "일부만 갱신된 상태"라는 새 실패 모드를 만든다.


Field는 기동할 때 스킬·전투·NPC 배치 표를 DBWorker에서 읽는다. 읽지 못하면 기본값으로 돌지 않고 성공할 때까지
1초에서 30초 간격으로 다시 읽는다. 그동안 `/health/ready`는 503(`catalogs` 검사 실패)이고 새 입장·전이를 받지 않는다.
상태는 지표 `field.catalog.loaded{catalog}`(1이면 읽음)와 `field.catalog.load.failed{catalog}`(실패 횟수)로 본다.
실패가 계속되면 DBWorker 로그의 `[...Repository...] DB 예외`와 함께 읽어 원인(데이터 값, DBWorker 미기동)을 찾는다.
---

<a id="data-pipeline-18"></a>

### 6. 개발 환경 한 번에 만들기

```powershell
tools\local\Initialize-Development.ps1
```

이 스크립트가 `tools/DatabaseSetup`을 부르고, 그것이 **마이그레이션 → 파이프라인 반영** 순으로 돈다.
즉 개발 DB의 자료도 이 파이프라인을 지나서 들어간다. 개발만 다른 경로로 채우면 그 경로가 곧 상용과의
차이가 되고, 검증되지 않은 채 남는다.

---

<a id="data-pipeline-19"></a>

### 7. 검증한 것

| 항목 | 결과 |
| --- | --- |
| `--validate` | 아이템 194, NPC 종류 7, 스킬 10, 퀘스트 7, NPC 배치 32 통과 |
| SQLite·MySQL·PostgreSQL 반영 | 세 제공자에서 같은 행 수로 반영(`Invoke-DatabaseProviderChecks.ps1`) |
| 손으로 고친 스킬 값이 재반영에서 덮어써짐 | `tests/ImplementationChecks`의 DB 계약 검사 |
| 걸을 수 없는 칸에 NPC 배치 → 오류로 걸림 | 검증 규칙 |

---

<a id="data-pipeline-20"></a>

### 8. 알려진 한계

- **CSV뿐이다.** 엑셀(.xlsx) 직접 읽기는 없다. 기획자는 엑셀에서 CSV로 내보낸다.
- **버전 관리는 git뿐이다.** 누가 언제 어떤 값을 바꿨는지는 커밋 로그로 본다. 자료 전용 승인 절차는 없다.
- **부분 반영이 없다.** "이 아이템만 반영"은 못 한다. 항상 전부다.
- **롤백은 이전 CSV로 되돌려 다시 반영하는 것**이다. 값을 바꾼 변경은 되돌아가지만 `Item`·`NpcType` 같은 표에 추가한 행은 되돌아가지 않는다(지우지 않는 정책). 별도 롤백 스크립트는 없다.
- **전용 에디터가 없다.** 의도적으로 정한 경계다. 맵을 ASCII로 둔 것이 그 대신이다.

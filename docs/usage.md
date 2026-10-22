# 프로젝트 사용 안내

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

**기준 자료는 덮어쓴다.** 아이템·스킬·NPC·퀘스트 값의 원본은 `data/` 아래의 CSV이고, 이 도구를 다시 실행하면 DB에서 직접 고친 값은 CSV 값으로 되돌아간다. 예전에는 "이미 있는 행은 건드리지 않는다"였지만, 그 규칙이 있으면 CSV를 고쳐도 서버에 반영되지 않는다. 자세한 이유는 [기획 데이터 파이프라인](data-pipeline.md) 4.1절.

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

`NpcSpawn.NpcTypeId`가 배치된 NPC와 `NpcType`을 잇는다. 자세한 내용은 [전투와 성장 시스템](combat-system.md)에 있다.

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

## 문서

- [운영 런북](operations-runbook.md) — 배포·종료·백업·복구·라이브 대응
- [기획 데이터 파이프라인](data-pipeline.md) — CSV·맵 자료 작성과 반영
- [게임 로그](game-log.md) — 적재 구조와 BI 질의 예시
- [서버 아키텍처](architecture.md) · [패킷 규약](network-protocol.md) · [보안](security.md) · [관측](observability.md)

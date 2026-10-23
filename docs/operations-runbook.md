# 운영 런북 — 배포·종료·백업·복구·라이브 대응

이 문서는 **손이 기억하지 못할 때 그대로 따라 하는 절차서**다. 설명이 아니라 순서가 목적이므로, 각 절은
"언제 하는가 → 무슨 명령 → 무엇을 보고 성공을 판정하는가" 순서로 되어 있다.

- 다루는 범위: 정상 종료(drain), 배포, 마이그레이션, 백업·복구, 라이브 운영
- 이 문서에 적힌 수치는 **실제로 수행한 기록**이다. 조건(하드웨어·규모)을 함께 적었다.
- 개발 머신 실행 절차는 `docs/usage.md`에 있다. 이 문서는 그것과 다른 **배포 산출물** 기준이다.

---

## 1. 두 가지 실행 경로

이 저장소에는 서버를 띄우는 길이 두 개 있고, 목적이 다르다.

| | 개발 실행 | 배포 실행 |
| --- | --- | --- |
| 스크립트 | `tools/local/Start-Servers.ps1` | `tools/deploy/Start-Deployment.ps1` |
| 실행 대상 | `bin/Debug/net10.0` | `artifacts/publish/<서비스>` |
| 프로세스 목록 | 스크립트 안에 하드코딩 | `tools/deploy/deployment.json` |
| 설정 주입 | 스크립트의 환경변수 override | 환경변수만(12-factor) |
| 비밀 값 | 개발 기본값 | 배포 머신 환경변수(`${VAR}`) |
| 종료 | `Stop-Servers.ps1` | `Stop-Deployment.ps1` |

**왜 나눴는가.** 예전에는 "무엇을 몇 개 띄우고 각각 무엇이 다른가"가 `Start-Servers.ps1`의 환경변수
override 로만 존재했다. 배포 대상이 늘 때마다 스크립트를 고쳐야 했고, 지금 무엇이 떠 있어야 하는지
한눈에 볼 수 없었다. 배포 토폴로지는 코드가 아니라 **자료**여야 한다. 그래서 `deployment.json` 하나에
모았다.

**컨테이너는 쓰지 않는다.** 배포 경로는 이 절차 하나다. 5.7절에 그 결정을 적었다.

---

## 2. 배포

### 2.1 산출물 만들기

```powershell
cd tools\deploy
.\Publish-Servers.ps1                 # 단위 테스트 통과 후 publish
.\Publish-Servers.ps1 -SkipTests      # 급할 때(권장하지 않음)
```

- 서버 6종 + `database-migrator` + `data-pipeline`이 `artifacts/publish/<서비스>/`로 나온다.
- 단위 테스트가 실패하면 **아무것도 publish 하지 않는다.** 반쯤 만들어진 산출물이 배포 디렉터리에
  남는 것이 가장 나쁘다.
- **출력 폴더를 지우지 않는다.** 새 산출물은 `artifacts/publish.staging`에 먼저 만들고, 다 만들어진 뒤에야
  이전 `artifacts/publish`를 `artifacts/publish.prev-<시각>`으로 옮기고 그 자리에 놓는다. 중간에 실패해도 이전
  산출물은 그대로이고, 성공하면 이전 것이 **롤백용으로 남는다**(서비스 로그도 그 안에 있어 함께 남는다).
  최근 3개만 보관한다(`-KeepPrevious`). 배포가 돌고 있으면(`deployment-pids.json`이 있으면) 빌드를 시작하기 전에
  거부한다 — 서비스가 그 폴더의 파일을 열고 있어 바꿔 끼울 수 없다.
- 마이그레이터를 함께 담는 이유는 배포 절차의 **첫 단계가 스키마 적용**이기 때문이다. 서버 산출물만
  옮겨 놓고 마이그레이션 도구를 개발 머신에서 돌리면, 두 벌의 버전이 어긋나는 순간을 만들 수 있다.
- `data-pipeline`을 담는 이유는 마이그레이션 다음 단계가 **기획 자료 반영**이기 때문이다. 이것을 빼면
  Master 표(ClassStat·NpcType 등)가 비어 서버가 뜨지 않거나 빈 월드가 된다. 개발에서는
  `Initialize-Development.ps1`이 대신 해 주어 드러나지 않는다.
- 배포 예시(`deployment.json`)는 **월드 1(맵 1·2, 채널 2개)만** 담는다. `data/master/world.csv`에는 월드 2도
  있고 `Invoke-Migrations.ps1`도 월드 2 DB를 만들지만, 월드 2의 DBWorker·NPC·Field·Gateway는 예시에 없다.
  그래서 배포에서 WorldList에 월드 2가 보여도 입장할 서버가 없다. 월드 2가 필요하면 월드 1 항목을 복제해
  `ServiceId`·포트·월드 번호 override를 바꿔 `Processes`에 추가한다. 맵 1 Field 두 항목(`field-world-1-map-1`,
  `field-world-1-map-1-ch2`)은 로컬과 같이 `Field__ServedMapIds__1=3`, `__2=4`로 맵 3·4도 서빙한다.

### 2.2 배포 머신에 필요한 환경변수

`Start-Deployment.ps1`은 `${VAR}`를 배포 머신의 환경변수로 치환하고, **값이 없으면 배포를 멈춘다.**
빈 내부 키로 뜬 서버가 뜨지 않은 서버보다 위험하다.

| 변수 | 뜻 |
| --- | --- |
| `MMORPG_SHUTDOWN_KEY_LOGIN`, `_CHARACTER_INFO`, `_DB_WORKER`, `_FIELD`, `_GATEWAY`, `_NPC` | 배포·운영 도구가 종료 엔드포인트를 부를 때 쓰는 키(ops 쌍). **받는 서비스마다 다르다.** 한 서비스가 뚫려도 그 값으로 다른 서비스의 운영 경로를 부를 수 없게 하려는 것이다 |
| `MMORPG_KEY_TICKET_SIGNING`, `MMORPG_KEY_OPS_BUS` | Redis에 올라가는 입장 티켓·운영 명령의 서명 키. Login과 Gateway만 갖는다 |
| `MMORPG_KEY_GATEWAY_BUS` | 채팅·파티 방송의 서명 키. Gateway만 갖는다 |
| `MMORPG_OPS_KEY` | 운영 API(`/ops/*`)의 키 |
| `MMORPG_REDIS` | Redis 접속 문자열 |
| `MMORPG_DISCOVERY_REDIS` | 등록소가 쓸 Redis. 쉼표로 여러 대를 적으면 이중으로 쓴다. 나누지 않을 것이면 `MMORPG_REDIS` 와 같은 값 |
| `MMORPG_DATA_DIR` | SQLite 데이터 디렉터리(관계형 provider가 Sqlite일 때) |
| `MMORPG_DB_PROVIDER` | `Sqlite` / `MySql` / `PostgreSql`. 빠뜨리면 앱이 SQLite 기본값으로 조용히 뜨므로 manifest가 필수로 요구한다 |
| `MMORPG_DB_ACCOUNT`, `_MASTER`, `_GAME_WORLD_1`, `_LOG` | 논리 DB별 연결 문자열(Sqlite면 `Data Source=account.db;Mode=ReadWrite;Foreign Keys=True`). 월드 2는 그 프로세스의 `Environment`에 `RelationalDatabase__Connections__Game`을 따로 둔다 |
| `MMORPG_INTERNAL_TLS_CERT` / `..._PASSWORD` / `..._THUMBPRINT` | Gateway↔Field 링크 TLS. Field는 인증서를 내고 Gateway는 지문으로 고정한다. 빠지면 평문으로 뜨므로 필수다 |
| `MMORPG_ADVERTISE_HOST` | 다른 서비스가 이 머신을 부를 주소(등록소에 올라간다). 앱 기본값 `127.0.0.1`은 한 머신 밖에서 닿지 않는다 |
| `MMORPG_CLIENT_LINK_CERT` / `..._PASSWORD` | 클라이언트 구간 암호화 인증서 |
| `MMORPG_LOGIN_CERT` / `..._PASSWORD` | Login HTTPS 인증서 |
| `MMORPG_LOGIN_THUMBPRINT` | Login 준비 확인과 개발 도구가 고정할 HTTPS 인증서 지문 |
| `MMORPG_KEY_LOGIN_TO_CHARACTER_INFO` 등 6종 | **쌍별** 내부 키. 이름은 `deployment.json` 에 있다 |

비밀 값은 `deployment.json`에도, 생성된 SQL에도, 로그에도 넣지 않는다.
쌍별 키는 저장소(Vault·KMS·Secrets Manager)에서 읽어 환경변수로 넣는다 — 회전 절차는 6절.

### 2.3 스키마 적용과 기획 자료 반영 (서버보다 먼저)

```powershell
.\Invoke-Migrations.ps1 -Provider Sqlite -DataDirectory C:\mmorpg\data
.\Invoke-Migrations.ps1 -Provider MySql -ConnectionPrefix "Server=db;User ID=svc;Password=$env:DB_PW;" -Status
```

- `-Status`는 적용하지 않고 현재 위치만 본다. **배포 전에 항상 먼저 본다.**
- 논리 DB 4벌(account / master / game / log)이 각각 자기 사다리를 갖는다. 자세한 것은 4절.
- 스키마가 뒤처진 채로 서버가 뜨면 첫 요청에서 알 수 없는 SQL 오류가 난다. 순서가 반대가 되지 않게
  `Start-Deployment.ps1`은 마이그레이션을 하지 않는다 — 사람이 명시적으로 먼저 돌린다.

스키마가 올라간 뒤 **기획 자료를 반영한다.** 월드마다 Game DB가 있으므로 `world.csv`의 월드 수만큼
`--connection-world-N`을 준다(없으면 `--connection-world-2 인자가 필요하다.`로 멈춘다). 저장소 루트나
`artifacts/publish`에서 실행한다 — 도구가 위로 올라가며 `data/`를 찾는다.

```powershell
dotnet artifacts\publish\data-pipeline\DataPipeline.dll --import --provider Sqlite --data-directory C:\mmorpg\data
dotnet artifacts\publish\data-pipeline\DataPipeline.dll --import --provider MySql `
  --connection-master "Server=db;User ID=svc;Password=$env:DB_PW;Database=master;" `
  --connection-world-1 "Server=db;User ID=svc;Password=$env:DB_PW;Database=game_world_1;" `
  --connection-world-2 "Server=db;User ID=svc;Password=$env:DB_PW;Database=game_world_2;"
```

- 검증에 실패하면 한 줄도 쓰지 않는다. 기준 자료는 CSV 값으로 덮어쓴다([기획 데이터 파이프라인](data-pipeline.md)).
- 자료 반영이 끝난 뒤에 서버를 띄운다. 순서가 반대면 Master 표가 비어 있는 채로 뜬다.

### 2.4 기동

```powershell
.\Start-Deployment.ps1
```

- `deployment.json`의 `Processes` 순서대로 띄우고, 각 프로세스의 `ReadyUrl`이 200이 될 때까지 기다린다
  (기본 60초, `-ReadyTimeoutSeconds`로 조정).
- 뜬 프로세스의 PID는 `artifacts/publish/deployment-pids.json`에 남는다. 이 파일이 이미 있으면 기동을
  거부한다 — 같은 배포를 두 번 띄우는 것이 유령 프로세스의 가장 흔한 원인이다. 기록에는 PID와 함께
  **실행 파일 경로(`ImagePath`)와 DLL 경로(`AssemblyPath`)**가 들어간다. 종료 스크립트가 PID가 아직 이 서버의
  것인지 확인하는 근거다.
- **manifest 린트.** 하나도 띄우기 전에 `deployment.json`이 서비스마다 필수 설정(DB 종류·연결 문자열, 내부 링크 TLS,
  광고 주소)을 주입하는지 검사하고, 빠졌으면 멈춘다. 빠진 채로 뜨면 앱의 기본값(SQLite, 평문, 127.0.0.1)으로
  조용히 뜨기 때문이다. 값이 빈 환경변수는 `${VAR}` 치환 단계에서 이미 막힌다.
- 로그는 `artifacts/logs/<프로세스>.log`.

**성공 판정**: 모든 프로세스의 `/health/ready`가 200이고 `deployment-pids.json`에 `deployment.json` 의
`Processes` 수만큼(현재 9줄) 있다. 채널을 늘리거나 줄이면 이 수도 함께 바뀐다.

### 2.5 정상 종료 (drain)

```powershell
.\Stop-Deployment.ps1                        # drain 후 종료 (기본 60초 대기)
.\Stop-Deployment.ps1 -Force                 # 기다리지 않고 죽인다 (장애 시에만)
```

종료 요청에는 서비스마다 기동 때와 같은 `MMORPG_SHUTDOWN_KEY_<서비스>`가 필요하고, Login은 자체 서명 HTTPS라 `MMORPG_LOGIN_THUMBPRINT`로
인증서를 고정한다. 기동한 창이 아닌 다른 PowerShell 창에서 내릴 때는 이 변수들을 먼저 넣는다.
스크립트는 **한 프로세스씩** 종료를 요청하고 그 프로세스가 끝나야 다음으로 넘어간다. 한꺼번에 요청하면 DBWorker가 Field의 마지막 저장보다 먼저 닫혀 저장이 실패한다.

**순서가 전부다.** `gateway → field → 나머지` 순으로 내린다. Gateway를 먼저 내려야 Field가 저장하는
동안 새 입장이 들어오지 않는다.

모든 배포 프로세스는 `ShutdownUrl`의 `/internal/shutdown`을 받고 `gateway → field → npc → db-worker → character-info → login` 순서로 움직인다. Field의 마지막 저장과 NPC lease 반납이 DBWorker보다 먼저 끝나야 하며, Login은 다른 서비스가 내려간 뒤에도 점검 상태를 답하기 위해 마지막에 내린다.

1. **readiness를 먼저 false로 바꾼다.** 앞단(로드밸런서·오케스트레이터)이 이 프로세스를 후보에서
   빼는 데 시간이 걸리므로, 마무리를 시작하기 전에 유예(`readinessGrace`)를 준다. 서비스 등록소의 등록도
   readiness를 따라 1초 안에 거둬진다(등록은 live가 아니라 ready를 뜻한다).
2. 신규 입장·전이를 거절한다. Field는 `join`·`transfer` 를 이 시점부터 거부하고, **Gateway는 새 로그인·재개 요청에
   `ServerShuttingDown`(1010)으로 답한다** — 일회용 토큰을 쓰기 전에 거절하므로 클라이언트가 같은 토큰으로
   다른 Gateway에 다시 시도할 수 있다.
3. 접속자를 저장하고 내보낸다. Field는 플레이어마다 `LeaveAsync`(저장 + lease 반납)를 하고, 실패한
   수를 따로 센다. Gateway는 세션에 안내를 보내고 남은 퇴장 처리를 기다린다.
4. 호스트를 종료한다.

drain은 `IHostedLifecycleService.StoppingAsync`에서 돈다. 호스트는 어떤 서비스의 `StopAsync`도 부르기 전에
모든 서비스의 `StoppingAsync`를 먼저 부르므로, **웹 서버(Kestrel)·게임 루프·DB 큐가 모두 살아 있는 채로** 저장을 끝낼 수 있다.
그래서 drain 내내 `/health/live`는 200, `/health/ready`는 503으로 응답한다 — 오케스트레이터가 마무리 중인 프로세스를
죽은 것으로 읽지 않는다(예전에는 drain을 `StopAsync`에서 돌려 웹 서버가 먼저 닫혀 둘 다 응답이 없었다).

**성공 판정**: 프로세스의 **종료 코드**가 0이다. 마무리가 실패했거나(Field에서 저장하지 못한 캐릭터가 있음) 호스트 종료
시한(30초)에 잘렸으면 종료 코드 2로 끝난다. 백그라운드 서비스가 예외로 끝나 호스트가 스스로 멈춘 경우(예: 처리되지 않은 예외)는 종료 코드 3이다. `Stop-Deployment.ps1`이 이 코드를 읽어 0이 아니면 경고하고 실패 목록에 올린다
(`-StrictDrain`이면 스크립트가 실패한다). "drained and exited"는 이제 저장 성공까지 뜻한다. 로그로도 확인한다:

```
Field drained. Characters=8 Failed=0
Gateway drained. Sessions=6 Remaining=0
```

`Failed`가 0이 아니면 그 캐릭터의 진행이 유실됐다는 뜻이다. 조용히 지나가지 않는다.

> **`-Force`와 PID 확인.** 마지막 정리 단계(`Stop-Process`)는 PID 기록의 `ImagePath`·`AssemblyPath`가 실제 프로세스와
> 둘 다 맞을 때만 죽인다. PID는 재사용되므로, 서버가 이미 죽었는데 기록만 남았다면 같은 번호가 무관한 프로그램의
> 것일 수 있다. 맞지 않으면 "Skipped ... it is not the recorded server" 경고를 내고 건드리지 않는다(옛 기록처럼 두 필드가
> 없는 경우도 같다).

### 2.6 롤백

이 프로젝트의 롤백은 **산출물 롤백 + 스키마 롤백**이 짝이다.

1. `Stop-Deployment.ps1` 으로 내린다.
2. 이전 산출물로 되돌린다. `Publish-Servers.ps1`이 이전 `artifacts/publish`를 `artifacts/publish.prev-<시각>`으로
   남겨 두었으므로, 현재 폴더를 치우고 그 폴더의 이름을 `artifacts/publish`로 바꾼다:
   `Move-Item artifacts\publish artifacts\publish.bad; Move-Item artifacts\publish.prev-<시각> artifacts\publish`
3. 스키마를 되돌려야 한다면 마이그레이터의 `down`을 쓴다(3.3절). **스키마 롤백은 자료를 지울 수
   있으므로 백업 확인이 선행이다.**
4. `Invoke-Migrations.ps1 -Status`로 위치를 확인하고 다시 띄운다.

> 스키마를 되돌리는 것보다 **앞으로만 가는 마이그레이션**이 상용에서는 훨씬 안전하다.
> 그 절차가 확장 → 이중 쓰기 → 축소이고, 7절에 있다. 이 저장소는 학습용이라 down을 전부 갖췄지만,
> 실제 서비스에서 down을 돌리는 상황은 배포 직후 되돌리기뿐이라고 봐야 한다.

### 2.7 릴리스 전 점검 (DB 계약 검사 게이트)

CI를 두지 않았으므로 세 엔진(SQLite·MySQL·PostgreSQL)의 계약 검사는 누가 돌리기 전까지 돌지 않는다.
PostgreSQL 검사가 실패한 채 방치된 적이 있어서, 정기 실행과 릴리스 전 확인을 스크립트로 둔다.

- **정기 실행.** `tools\local\Register-ContractChecksTask.ps1 -At 03:00 -WhatIf`로 먼저 확인하고, 옵션 없이 부르면 작업 스케줄러에
  `MMORPG-ContractChecks`가 매일 등록된다(`-Unregister`로 해제). 작업은 `Invoke-ScheduledContractChecks.ps1`이고
  `Invoke-DatabaseProviderChecks.ps1`(`Run-Checks.ps1` + MySQL·PostgreSQL 계약 검사)을 그대로 돌린다.
  결과는 `.local-data\contract-checks\`에 전체 로그(`<시각>.log`)와 `last-result.json`(`passed`·`finishedAt`·`commit`·`workingTreeDirty`)으로 남는다.
  실행 계정에 Redis(`MMORPG_REDIS` 또는 127.0.0.1:6379), MySQL 8, PostgreSQL 실행 파일(`-PostgreSqlBin`, `MMORPG_POSTGRESQL_BIN`)이 보여야 한다.
- **릴리스 전 게이트.** `Publish-Servers.ps1` 전에 `tools\local\Test-ContractCheckFreshness.ps1`을 부른다. 결과 파일이 없거나,
  마지막 실행이 실패했거나, 3일(`-MaxAgeDays`)이 넘었으면 예외로 끝난다. 통과한 커밋이 지금 HEAD와 다르면 경고만 하므로
  그 사이 DB 코드(`database/migrations`, `DBWorkerServer`)가 바뀌었는지는 사람이 본다. `Publish-Servers.ps1`이 이 스크립트를
  자동으로 부르지는 않는다.
- **알림은 없다.** 작업이 실패해도 스케줄러가 `LastTaskResult`에 남길 뿐이다. 운영 모니터링이 그 값이나 `last-result.json`의
  `passed`를 읽어 알림을 걸어야 한다(4.1절 백업 작업과 같다).

---

## 3. 마이그레이션

### 3.1 구조

```
database/migrations/<provider>/<database>/NNNN_<이름>.sql        # 적용
database/migrations/<provider>/<database>/down/NNNN_<이름>.sql   # 되돌리기
```

- provider: `sqlite` / `mysql` / `postgresql` — **세 벌 모두 같은 번호·같은 이름**을 갖는다.
- database: `account`(4) / `master`(6) / `game`(11) / `log`(2) — 논리 DB마다 사다리가 따로다. 게임 DB가
  월드 수만큼 있어도 사다리는 하나다.
- 적용 이력은 각 DB 안의 `SchemaMigration(MigrationId, Checksum, AppliedAtUnixMs)`에 남는다.

### 3.2 체크섬

적용할 때 파일의 SHA-256을 함께 저장한다. 이미 적용된 파일이 나중에 수정되면 다음 실행에서 즉시
막힌다. **"내 개발 DB에서는 되는데"의 절반은 이미 적용된 마이그레이션을 손으로 고쳐서 생긴다.**
줄바꿈은 정규화해서 계산하므로 CRLF/LF 차이로는 깨지지 않는다.

### 3.2.1 MySQL에서 중간에 실패하면

PostgreSQL·SQLite는 DDL도 트랜잭션 안이라 스크립트가 중간에 실패하면 통째로 되돌아간다. MySQL은 `ALTER TABLE`·`CREATE TABLE`이
**암묵적으로 커밋**되어 앞 문장의 결과가 남는다. 그래서 MySQL에서는 마이그레이터가 스크립트를 **문장 단위로** 실행하고,
끝난 문장을 `SchemaMigrationStep(MigrationId, StepNo, StatementHash)`에 바로 기록한다. 실패하면 오류 메시지가
"문장 3/5에서 실패, 앞 2개는 적용·기록됨"을 알려 주고, 원인을 고쳐 **그냥 다시 `--up`을 돌리면** 끝난 문장은 건너뛰고 실패한
문장부터 이어 간다("Duplicate column"으로 막히지 않는다). 마지막 문장까지 끝나면 `SchemaMigration`에 올리고 단계 기록을 지운다.

- 이미 끝난 문장의 내용을 고치면 거절한다(문장 해시 비교). 끝나지 않은 문장과 그 뒤는 자유롭게 고쳐도 된다. 주석만 고친 것은 해시에 영향이 없다.
- 한계: 문장이 끝난 직후 프로세스가 죽어 단계 기록이 남지 않은 아주 좁은 틈에서는 그 문장이 다시 실행된다. 그 문장이 "이미 있음"으로
  실패하면 그 상태를 손으로 정리해야 한다. 운영 DB에는 먼저 복제본·스테이징에서 돌려 본 뒤 적용한다.
- 문장 분리기는 따옴표·백틱·주석 안의 `;`를 경계로 보지 않는다. 저장 프로시저·트리거(`DELIMITER`)는 지원하지 않는다.

### 3.3 명령

```powershell
# 상태 보기 (--database 와 --connection 은 필수다)
dotnet DatabaseMigrator.dll --provider Sqlite --database game --connection "Data Source=game-world-1.db;Mode=ReadWrite;Foreign Keys=True" --data-directory C:\mmorpg\data --status

# 최신까지 적용
dotnet DatabaseMigrator.dll --provider Sqlite --database game --connection "Data Source=game-world-1.db;Mode=ReadWrite;Foreign Keys=True" --data-directory C:\mmorpg\data --up

# 특정 번호까지만 되돌리기(그 번호는 남는다)
dotnet DatabaseMigrator.dll --provider Sqlite --database game --connection "Data Source=game-world-1.db;Mode=ReadWrite;Foreign Keys=True" --data-directory C:\mmorpg\data --down --to 5
```

배포 머신에서는 `tools/deploy/Invoke-Migrations.ps1` 이 이 도구를 감싼다.

> **DbUp/FluentMigrator를 쓰지 않은 이유.** DbUp과 FluentMigrator 중 하나를 쓸 수도 있었지만 쓰지 않았다.
> DbUp에는 롤백이 없어서 down 사다리를 별도 저널로 다시 만들어야 했고, FluentMigrator는 C# 마이그레이션을
> 전제해 `database/migrations/*.sql`이라는 기존 자산과 3-provider 분리 규칙을 버려야 했다. 이미 있는
> `SharedPersistence`의 dialect 추상화 위에 200줄짜리 러너를 얹는 쪽이 더 적은 코드였다.

---

## 4. 백업과 복구

### 4.1 백업

```powershell
cd tools\ops
.\Backup-Database.ps1 -Provider Sqlite -DataDirectory ..\..\.local-data\sqlite
.\Backup-Database.ps1 -Provider MySql -DatabaseHost 127.0.0.1 -Port 3306 -User root
.\Backup-Database.ps1 -Provider PostgreSql -PostgreSqlBin "C:\Program Files\PostgreSQL\17\bin"
```

`.local-data/backups/<yyyyMMdd-HHmmss>/` 아래에 파일과 `manifest.json`(provider·파일·**SHA-256**·바이트·소요초)이
함께 남는다. 복구는 이 매니페스트를 읽는다 — 백업과 복구가 같은 형식을 공유해야 "어떤 백업인지"를
사람이 기억하지 않아도 된다.

선택 기능(셋 다 provider와 무관하다):

| 옵션 | 하는 일 |
| --- | --- |
| `-Encrypt` | 파일을 AES-256-CBC + HMAC-SHA256으로 암호화한다(`tools/DatabaseBackup`). 키는 환경변수 `MMORPG_BACKUP_KEY`(`-KeyVariable`로 이름 변경). **키를 잃으면 백업도 잃는다 — 키는 백업과 다른 곳에 보관한다.** |
| `-OffsiteDirectory <경로>` | 백업 폴더를 다른 디스크·네트워크 공유·마운트된 원격 저장소에 복사하고 복사본의 해시를 다시 검증한다. 같은 디스크에만 있는 백업은 디스크와 함께 사라진다 |
| `-KeepLast N` | 이 폴더에서 가장 최근 N개만 남긴다. 라벨이 붙은 백업(훈련·복구 전 보관)은 세지도 지우지도 않는다 |

**주기 실행.** 백업이 사람이 치는 명령이면 RPO의 상한이 없다. `Register-BackupTask.ps1`이 Windows 작업 스케줄러에
`Backup-Database.ps1`을 `-EveryHours` 간격으로 등록한다(`-WhatIf`로 먼저 확인). 작업이 실패하면 스케줄러가 결과를
기록할 뿐이므로, 알림은 운영 환경의 모니터링이 그 결과를 읽어 걸어야 한다.

> **못 한 것.** 증분 백업과 로그(WAL·binlog) 보관은 운영 백업에 연결하지 않았다 — 엔진별 아카이빙 인프라(pgBackRest·WAL-G,
> binlog 보관)가 필요하고 학습용 저장소의 범위를 넘는다. PostgreSQL에 한해 4.3절의 PITR 훈련이 방법을 보여 준다.
> DB 다섯 벌은 여전히 한 시점이 아니라 약 1초 간격으로 차례로 뜬다.

provider별로 방법이 다르고, 이유가 있다.

| provider | 방법 | 왜 |
| --- | --- | --- |
| SQLite | `VACUUM INTO` | 파일 복사는 WAL에만 있는 최근 트랜잭션을 놓치거나 반쯤 쓰인 페이지를 담는다 |
| MySQL | `mysqldump --single-transaction --source-data=2` | InnoDB를 잠그지 않고 일관된 스냅샷을 뜬다. `--source-data=2`가 남기는 binlog 위치가 **PITR의 출발점**이다 |
| PostgreSQL | `pg_dump --format=custom` | `pg_restore`로 표 단위 부분 복구가 된다 |

### 4.2 복구

**서비스를 멈춘 뒤에만 한다.** 돌고 있는 서버 밑에서 파일을 바꾸면 서버가 들고 있던 캐시와 DB가
어긋나 더 나쁜 상태가 된다.

```powershell
.\Restore-Database.ps1 -BackupPath ..\..\.local-data\backups\20260910-011500 -DataDirectory ..\..\.local-data\sqlite
```

SQLite 복구는 `-wal`·`-shm` 를 함께 지운다. 남겨 두면 되돌린 본체보다 그쪽이 최신으로 보인다.

복구 스크립트는 DB를 건드리기 전에 다음을 한다(하나라도 걸리면 **아무것도 되돌리지 않고** 멈춘다).

1. **서버가 떠 있으면 거부한다.** 개발(`.local-data/server-pids.json`)·배포(`artifacts/publish/deployment-pids.json`)의 PID 기록에
   살아 있는 프로세스가 있으면 시작하지 않는다. 기록이 틀렸다고 판단하면 `-IgnoreRunningServices`.
2. **백업의 SHA-256을 manifest와 대조한다.** 변조·손상된 백업은 거부한다. 해시가 없는 옛 백업은 경고만 하고 진행한다.
3. 암호화된 백업이면 임시 폴더에 푼다(HMAC이 맞지 않으면 거부). 임시 파일은 끝나면 지운다.
4. **지금 상태를 보관한다.** 백업 폴더 옆 `pre-restore-<시각>`에 SQLite 파일(`-wal`·`-shm` 포함, 손상된 파일도 증거다)을
   그대로 복사하고, MySQL·PostgreSQL은 덤프를 뜬다(`<시각>-pre-restore`). 복구는 현재 상태를 덮어쓰고 log DB도 함께
   되돌아가므로, 잘못된 백업으로 복구했거나 사고를 조사해야 할 때 이 사본이 유일한 근거다. DB가 이미 없어 보관할 것이
   없으면 `-SkipPreRestoreSnapshot`.

### 4.3 시점 복구(PITR)

**"백업이 있다"와 "그 시점으로 돌아갈 수 있다"는 다르다.** 파일 복사 백업으로는 백업 이후에 생긴
사고를 되돌릴 수 없다 — "30분 전 상태로"라는 요청에 답할 수 있어야 백업이 제 몫을 한다.

PITR 은 두 가지를 함께 둔다.

- **기준 백업(base backup)** — 어느 시점의 전체 사본.
- **WAL 보관(archive)** — 그 뒤의 모든 변경 기록.

복구는 "기준 백업을 펼치고 WAL 을 원하는 시각까지만 재생한다"이다.

#### 훈련

```powershell
.\tools\ops\Invoke-PitrDrill.ps1
```

이 스크립트는 PostgreSQL 무설치판으로 원본을 세우고, 기준 백업을 뜨고, **목표 시각 앞뒤로 자료를
나눠 넣은 뒤**, 기준 백업 + WAL 로 목표 시각까지만 복구해 **앞의 것만 남고 뒤의 것은 없는지** 확인한다.

실측(PostgreSQL 18.6 무설치판):

| 항목 | 값 |
| --- | --- |
| 기준 백업 | 13.72초 |
| 시점 복구 | 8.66초 |
| 보관한 WAL 조각 | 3개 |
| 원본 | 1,000행 (목표 시각 이전 500 + 이후 500) |
| 복구본 | 이전 500행, 이후 **0행** |

#### Windows 의 함정 하나

`archive_command` 에 `copy "%p" "보관\%f"` 를 쓰면 **성공했다고 보고하면서 아무 데도 남기지 않는다.**
`%p` 가 `pg_wal/000000010000000000000003` 처럼 슬래시 경로로 들어오고, cmd 의 `copy` 가 그 안의 `/0` 을
옵션으로 읽기 때문이다. 훈련 스크립트는 그래서 WAL 수집을 스크립트가 직접 한다.

**상용에서는 이 자리를 pgBackRest·WAL-G 같은 도구가 맡는다.** 그쪽은 보관·검증·정리를 함께 하고,
`archive_command` 를 손으로 쓰는 것보다 실수할 자리가 훨씬 적다.

#### MySQL

덤프 헤더의 `CHANGE MASTER TO MASTER_LOG_FILE/POS` 주석이 그 시점의 binlog 위치다. 복구는
`덤프 적용 → mysqlbinlog --start-position=<위치> --stop-datetime=<사고 직전> | mysql` 순서다.
이 저장소는 MySQL PITR 을 훈련으로 수행하지는 않았다.

### 4.4 복구 훈련 — 실제 수행 기록

```powershell
tools\local\Stop-Servers.ps1          # 훈련은 서버가 떠 있으면 시작을 거부한다
tools\ops\Invoke-RecoveryDrill.ps1
```

훈련 스크립트는 **진짜로 DB를 손상시키고**(훈련 대상 DB 전부의 파일을 64바이트 쓰레기로 덮어쓴다) 되돌린 뒤 판정한다.
훈련하지 않은 복구 절차는 절차가 아니다. 판정은 행 수가 아니라 **내용**이다 — 백업 시점에 모든 DB의 모든 표에 대해
행 수와 행 내용의 SHA-256(지문)을 떠 두고, 복구 뒤에 같은지와 `PRAGMA integrity_check`를 본다. 그리고 복구가 막아야 하는 것도
시험한다: **변조한 백업은 DB를 건드리기 전에 거부되어야** 하고, **복구 전 상태가 보관되어야** 한다. `-Encrypt`로 암호화한
백업으로도 훈련할 수 있다.

**측정 기록 (개발 머신 Windows 11 / SQLite 5벌, 총 1.4 MB 규모):**

| 단계 | 소요 | 비고 |
| --- | --- | --- |
| 백업 | **1.13초** | account/master/game-world-1/game-world-2/log 5벌 `VACUUM INTO` |
| 손상 | — | 5벌 전부의 파일 자리에 64바이트 쓰레기를 씀(처음 기록은 일부 표의 행을 지우는 방식이었다) |
| 복구 | **0.16초** | 파일 교체 + WAL 제거 (지금 스크립트는 복구 전 상태 보관과 해시 검증이 더해져 약 0.3초) |
| 검증 | — | 표 52개의 행 수와 내용 지문이 백업 시점과 **일치**(처음 기록은 3개 표의 행 수) |

이 규모에서 RTO는 사실상 "서버를 내리고 올리는 시간"이 지배한다. 상용 규모(수십 GB)에서는 복구가
지배적이 되고, 그때는 이 표의 숫자가 아니라 **덤프 크기 대비 복구 속도**를 다시 재야 한다.

---

## 5. 라이브 운영

### 5.1 운영 API

전부 LoginServer의 `/ops/*` 이고 `Ops__ApiKey`(배포 시 `MMORPG_OPS_KEY`)로 보호된다. **웹 관리자 UI는
만들지 않았다** — 내부 HTTP API + 감사 로그까지가 경계다.

| 메서드 | 경로 | 용도 |
| --- | --- | --- |
| GET | `/ops/maintenance` | 현재 점검 상태 |
| POST | `/ops/maintenance` | 점검 켜기/끄기, 화이트리스트 계정 지정 |
| POST | `/ops/notice` | 월드 전체 공지 |
| POST | `/ops/kick` | 강제 접속 종료 |
| POST | `/ops/ban` / `/ops/unban` | 계정 정지(기간·사유) / 해제 |
| POST | `/ops/teleport` | 캐릭터 위치 이동 |
| POST | `/ops/item` | 아이템 지급(멱등) |
| GET | `/ops/character` | 캐릭터 조회 |
| GET | `/ops/account` | 계정 제재 상태 조회 |
| GET | `/ops/scaling` | 증설·축소 판단 |
| GET | `/ops/anomaly` | 치팅 검토 목록 |
| POST | `/ops/anomaly/review` | 검토 결과 — `dismiss` 또는 `sanction` |
| POST | `/ops/item/restore` | 잃은 아이템 복구. 게임 로그의 "잃음" 한 줄이 근거다 |
| POST | `/ops/character/transfer` | 계정 이관. 접속 중이면 거절된다 |

**상태를 바꾸는 호출의 성공·실패, 검증에 걸려 거절한 호출, 조회, 인증 실패(401)가 모두 `OpsAuditLog`에 한 줄을 남긴다**(행위자는 키 이름이고, 인증 실패는 `(unauthenticated)`다. 자세한 것은 `docs/security.md` 6절). "왜 안 됐냐"는 문의에 답하려면
성공만큼 실패가 중요하다.

**호출 준비.** Login은 https 전용이고 자체 서명 인증서라 지문을 고정해야 호출된다. 아래 5.2~5.6의 예시는
이 준비를 마친 PowerShell 세션을 전제한다(Windows PowerShell 5.1).

```powershell
# 로컬(Start-Servers.ps1을 띄운 세션)
. tools/local/Use-PinnedCertificate.ps1 -Thumbprint (Get-Content .local-data/certs/login.thumbprint)
$env:MMORPG_OPS_KEY = (& tools/local/Get-InternalKeyEnvironment.ps1 -BaseKey $env:MMORPG_INTERNAL_KEY)["Ops__ApiKey"]

# 배포(Start-Deployment.ps1과 같은 환경변수)
. tools/local/Use-PinnedCertificate.ps1 -Thumbprint $env:MMORPG_LOGIN_THUMBPRINT
```

로컬 운영 키는 `Start-Servers.ps1`이 만들지 않고 `MMORPG_INTERNAL_KEY`에서 유도한다. 배포에서는
`MMORPG_OPS_KEY`가 그 값이다.

명령은 Redis Pub/Sub 채널 `mmorpg:ops`로 나가고 모든 Gateway가 구독한다. 응답의 `receivers`는 그
명령을 받은 Gateway 수다 — 0이면 명령이 아무에게도 닿지 않았다는 뜻이므로 그것만으로 이상 신호다.

### 5.2 점검 절차

```powershell
$h = @{ "X-Ops-Key" = $env:MMORPG_OPS_KEY; "X-Ops-Actor" = "hb.choi" }   # 행위자 헤더가 없으면 401
# 1) 10분 전 공지
Invoke-RestMethod -Method Post -Uri https://127.0.0.1:25211/ops/notice -Headers $h `
  -ContentType application/json -Body '{"worldId":1,"message":"10분 뒤 점검을 시작합니다."}'
# 2) 점검 켜기 (개발자 계정은 화이트리스트로 통과)
Invoke-RestMethod -Method Post -Uri https://127.0.0.1:25211/ops/maintenance -Headers $h `
  -ContentType application/json -Body '{"enabled":true,"message":"점검 중입니다.","allowedAccountIds":[1],"reason":"정기 점검"}'
# 3) 접속자가 빠진 뒤 정상 종료
tools\deploy\Stop-Deployment.ps1
```

점검을 켜면 자동으로 공지가 한 번 더 나간다. **알리지 않고 끊으면 장애와 구분되지 않는다.**

점검 상태는 로그인 경로에서 1초 캐시로 읽는다. 로그인 시도마다 Redis를 두 번 더 읽는 것이
부하 시험에서 눈에 띄었기 때문이다. 점검을 켠 뒤 최대 1초 동안은 로그인이 통과할 수 있다 —
공지·유예가 있는 절차에서는 문제가 되지 않는 값으로 골랐다.

점검 상태의 **원본은 Account DB**(`MaintenanceState` 표, 마이그레이션 `account/0004`)이고 Redis 키(`ops:maintenance`)는
로그인이 읽는 사본이다. 켜고 끌 때 DB를 먼저 쓰고 Redis를 쓴다. Redis를 영속화 없이 재시작해 키가 사라져도 다음 조회가
DB에서 되살리므로(로그에 `Maintenance state was restored from the database` 경고) 운영자가 켠 점검이 조용히 풀리지 않는다.
Redis 조회가 실패하면 DB에서 읽고, 둘 다 안 되면 "점검 아님"으로 둔다(장애가 서비스 정지로 번지지 않게).

### 5.3 GM 아이템 지급의 멱등성

`/ops/item`은 `requestId`(GUID "N" 형식)를 요구한다. 같은 `requestId`로 두 번 요청해도 한 번만
지급된다(`OperationReceipt`). 운영 도구에서 응답이 늦어 재시도하는 일은 반드시 생기고, 그때 아이템이
두 개 들어가면 그것이 사고다.

지급에 성공하면 `mmorpg:ops`로 `Refresh` 명령이 함께 나간다. Field가 인벤토리 사본을 들고 있으므로,
이것이 없으면 **재접속 전까지 지급된 아이템이 보이지 않는다.** (실제로 그렇게 동작해서 고쳤다.)

### 5.4 치팅 검토

탐지는 여전히 아무것도 막지 않는다. 막는 것은 이 절차뿐이다.

```powershell
$key = $env:MMORPG_OPS_KEY   # 5.1절의 호출 준비
$headers = @{ "X-Ops-Key" = $key; "X-Ops-Actor" = "gm-hong" }

# 1) 검토를 기다리는 목록
Invoke-RestMethod -Uri "https://127.0.0.1:25211/ops/anomaly?status=pending" -Headers $headers

# 2) 오탐이면 넘긴다
Invoke-RestMethod -Uri "https://127.0.0.1:25211/ops/anomaly/review" -Method Post -Headers $headers `
    -ContentType "application/json" -Body '{"reportId":1,"decision":"dismiss","note":"무작위 간격, 사람으로 본다"}'

# 3) 제재한다 — 계정 정지로 이어지고, 접속 중이면 그 자리에서 끊긴다
Invoke-RestMethod -Uri "https://127.0.0.1:25211/ops/anomaly/review" -Method Post -Headers $headers `
    -ContentType "application/json" -Body '{"reportId":2,"decision":"sanction","banMinutes":1440,"note":"3일 연속 kill-rate"}'
```

**목록을 볼 때 보는 것은 "몇 번"과 "언제까지"다.** 한 번 튄 신호와 사흘 이어진 신호는 다른 이야기이고,
`Occurrences`·`LastSeenAtUnixMs` 가 그 둘을 가른다. 판단의 근거를 더 보려면
[게임 로그](game-log.md)에서 그 캐릭터의 사건을 직접 질의한다.

### 5.5 고객 지원 도구

#### 아이템 복구

**근거가 있어야만 복구한다.** 운영자가 부르는 대로 지급하면 그 경로가 시간이 지나 아이템 복사 통로가 된다.

```sql
-- 1) 잃은 기록을 찾는다(Log DB)
SELECT EventId, OccurredAtUnixMs, IntA AS ItemCode, IntB AS Quantity, Detail
  FROM GameEvent
 WHERE EventType = 'item_loss' AND CharacterId = 4321
 ORDER BY OccurredAtUnixMs DESC LIMIT 20;
```

```powershell
# 2) 그 줄 번호로 복구한다. RequestId 가 멱등 키라 두 번 눌러도 한 번만 들어간다.
Invoke-RestMethod -Uri "https://127.0.0.1:25211/ops/item/restore" -Method Post -Headers $headers `
    -ContentType "application/json" `
    -Body '{"worldId":1,"characterId":4321,"eventId":9912,"requestId":"...","reason":"CS-1234"}'
```

근거가 없거나 다른 캐릭터의 기록이면 `result=2`(NotFound)로 거절된다.

#### 계정 이관

```powershell
Invoke-RestMethod -Uri "https://127.0.0.1:25211/ops/character/transfer" -Method Post -Headers $headers `
    -ContentType "application/json" `
    -Body '{"worldId":1,"characterId":4321,"targetAccountId":777,"requestId":"...","reason":"CS-1235"}'
```

- **접속 중이면 거절된다**(`result=4`, Busy). 접속 중에 주인을 바꾸면 Field 가 들고 있는 사본과 DB 가
  갈라지고, 그 캐릭터가 나갈 때 옛 계정으로 저장된다. 판정은 DBWorker 가 writer lease 로 한다.
- 먼저 `/ops/kick` 으로 내보낸 뒤 다시 시도한다.

### 5.6 증설·축소

서비스 등록소가 길을 열었고(Gateway 재시작 없이 Field 를 붙였다 뗀다), 증설 판단기가 **판단하는 쪽**을 맡는다.

```powershell
# 지금의 판단만 본다
Invoke-RestMethod -Uri "https://127.0.0.1:25211/ops/scaling" -Headers $headers

# 판단대로 실제로 움직인다(로컬 배치)
.\tools\ops\Invoke-AutoScale.ps1 -Apply
```

판단 규칙은 셋뿐이다 — 차오르면 늘리고, 비면 줄이고, 방금 움직였으면 쉰다. 기준은
`Scaling:HighWatermark`·`LowWatermark`·`SamplesToAct`·`CooldownSeconds` 로 바꾼다.

**`-Apply` 없이 먼저 며칠 지켜보는 것이 정상적인 순서다.** 자동 판단이 쓸모없어지는 이유는 대개
너무 자주 움직여서이고, 그것은 판단만 띄워 놓고 보면 미리 알 수 있다.

**줄일 때는 비어 있는 채널만 고른다.** 사람이 남아 있는 채널을 내리면 그것은 축소가 아니라 장애다.

### 5.7 컨테이너 — 쓰지 않기로 했다

이 저장소는 Docker 이미지나 compose 파일을 두지 않는다. 배포 경로는 위 2절의 `tools/deploy/*` 하나이고,
publish → 마이그레이션 → 기동 → drain 종료까지 실제로 수행해 검증했다. 검증하지 못하는 배포 경로를
함께 두면 학습자가 어느 쪽이 맞는지 판단할 수 없어서다([상용과의 차이](production-gap.md) 1.5).
컨테이너로 옮길 때 지켜야 할 것은 같다 — 설정은 `deployment.json` 의 환경변수 이름 그대로 넣고,
종료 신호를 받은 뒤 drain 이 끝날 때까지 기다려 주며(기본 10초로는 모자랄 수 있다), `data/` 와
`database/migrations/` 를 프로세스가 찾을 수 있는 자리에 둔다.

---

## 6. 내부 키 회전

내부 키는 **쌍마다 다르다.** 받는 쪽은 쌍마다 꾸러미를 갖고, 그 꾸러미에 키를 여럿 둘 수 있다.
그 덕에 회전이 세 걸음으로 끝나고, **어느 걸음에도 "전부 동시에 재시작"이 없다.**

| 걸음 | 무엇을 | 어디를 재시작 |
| --- | --- | --- |
| 1. 더한다 | 받는 쪽 값을 `"새키,옛키"` 로 | 받는 쪽만, 한 대씩 |
| 2. 옮긴다 | 부르는 쪽 값을 `"새키"` 로 | 부르는 쪽만, 한 대씩 |
| 3. 뺀다 | 받는 쪽 값을 `"새키"` 로 | 받는 쪽만, 한 대씩 |

예 — `gateway → db-worker` 쌍의 키를 바꾼다.

```powershell
# 1) DBWorker 가 두 키를 함께 받아들이게 한다
$env:MMORPG_KEY_GATEWAY_TO_DB_WORKER = "새키"
[Environment]::SetEnvironmentVariable("DBWorker__InternalKeys__gateway", "새키,옛키", "Machine")
# DBWorker 를 한 대씩 재시작

# 2) Gateway 를 새 키로 옮긴다 (deployment.json 의 Gateway__DbWorkerInternalKey)
# Gateway 를 한 대씩 재시작

# 3) 옛 키를 뺀다
[Environment]::SetEnvironmentVariable("DBWorker__InternalKeys__gateway", "새키", "Machine")
# DBWorker 를 한 대씩 재시작
```

**2단계와 3단계 사이를 서두르지 않는다.** 아직 옛 키로 부르는 프로세스가 하나라도 남아 있으면
3단계가 그 프로세스를 끊는다. 확인 방법은 받는 쪽 로그다 — 401 이 사라진 뒤에 3단계로 간다.

**Redis 값 서명 키**(`TicketSigningKey`·`OpsBusKey`·`GatewayBusKey`)도 같은 쉼표 꾸러미(`"서명 키,겹침 동안 더 받는 키"`)다. 서명은 첫 키로 하고 확인은 모든 키로 한다.
- 티켓·운영 명령(Login이 서명, Gateway가 확인): Gateway를 `"새키,옛키"` -> Login을 `"새키"` -> Gateway를 `"새키"`.
- 채팅·파티 방송(Gateway끼리): 전 Gateway를 `"옛키,새키"` -> `"새키,옛키"` -> `"새키"`. 각 단계는 한 대씩 재시작해도 된다.
- 방송은 발행 시각이 60초 안이어야 받아 준다. Gateway와 Login 서버의 시계를 동기화한다.

**운영 API 키**: 사람별 키는 `Ops__ActorKeys__{이름}`, 공용 키는 `Ops__ApiKey`다. 둘 다 쉼표로 겹침 회전을 한다. 사람별 키로 전환했으면 `Ops__ApiKey`를 비운다.

**로컬 개발에서는 회전을 흉내 내지 않는다.** `tools/local/Get-InternalKeyEnvironment.ps1` 이
기본 키 하나에서 쌍마다 다른 키를 유도한다. 상용에서는 쌍마다 독립적인 비밀을 저장소에서 읽는다.

---

## 7. 무중단 스키마 변경

스키마를 바꾸는 순서는 언제나 셋이다 — **확장 → 이중 쓰기 → 축소.**

| 단계 | 하는 일 | 옛 앱이 도는가 |
| --- | --- | --- |
| 확장(expand) | 열·표·색인을 **더한다** | 돈다 |
| 이중 쓰기 | 새 앱을 한 대씩 굴린다. 옛 모양과 새 모양이 함께 쓰인다 | 돈다 |
| 축소(contract) | 옛 모양을 **지운다** | 그때는 옛 앱이 없어야 한다 |

서비스를 멈추게 만드는 것은 **축소를 확장과 같이 배포하는 것** 하나다. 그래서 마이그레이션 도구가
축소를 자동으로 알아보고 막는다.

```powershell
# 상태를 보면 단계가 함께 나온다
.\tools\deploy\Invoke-Migrations.ps1 -Provider MySql -ConnectionPrefix "..." -Status
#   [x] 0009_npc_map_lease  [contract]
#   [ ] 0011_drop_legacy    [contract]  (되돌리기 없음)

# 확장까지는 그냥 적용된다
.\tools\deploy\Invoke-Migrations.ps1 -Provider MySql -ConnectionPrefix "..."

# 축소는 명시적인 허락이 필요하다 — 옛 모양을 쓰는 프로세스가 모두 내려간 뒤에
.\tools\deploy\Invoke-Migrations.ps1 -Provider MySql -ConnectionPrefix "..." -AllowContract
```

- 단계는 **사람의 선언이 아니라 스크립트 내용**으로 판정한다(`DROP`·`RENAME` 이 있으면 축소).
  머리말에 적게 하면 언젠가 빠뜨리고, 빠뜨린 그 한 번이 서비스를 멈추는 배포가 된다.
- 판정이 지나칠 때는 스크립트에 `-- phase: expand` 한 줄로 덮어쓴다. 그때는 **왜 안전한지를 그 자리에 함께 적는다.**
- **빈 DB 는 이 판단에서 제외한다.** 사다리를 처음부터 올리는 중에는 깨질 앱이 없다.

---

## 8. 읽기 복제본

**복제본으로 읽어도 되는 것은 기획 자료(Master)뿐이다.** 이 범위는 문서가 아니라 코드가 강제한다 —
`SharedPersistence/RelationalDatabaseOptions.cs` 의 허용 목록에 없는 논리 DB 에 복제본을 설정하면
그 DB의 읽기 연결 문자열을 처음 읽는 순간 예외가 난다(설정만 잘못돼 있으면 기동은 되고, 그 경로를 처음 탈 때 실패한다).

```powershell
# 실제 스트리밍 복제를 세우고 지연을 잰다
.\tools\ops\Invoke-ReadReplicaDrill.ps1
```

실측(원본과 복제본이 같은 머신):

| 항목 | 값 |
| --- | --- |
| 복제 지연(`pg_stat_replication.replay_lag`) | p50 0.38ms / p95 0.55ms / max 10.42ms |
| 재생을 멈춘 동안 방금 쓴 행 | 복제본에 **없음**으로 보였다 |
| 기획 자료 질의 | 원본 100행 = 복제본 100행 |

**지연이 작다는 것이 "써도 된다"는 뜻은 아니다.** 재생이 잠깐만 멈춰도 방금 쓴 것이 없는 것으로
보이고, 캐릭터 상태(Game)와 계정(Account)에는 쓰고 바로 읽는 경로가 있다. 기획 자료는 기동 중에
바뀌지 않으므로 몇 초 늦어도 답이 같다 — 그것이 이 경계의 전부다.

---

## 9. 장애 대응

### 9.1 확인 순서

무슨 장애든 이 순서로 좁힌다. 자세한 계기 이름은 `docs/observability.md`에 있다.

1. `/health/live` — 프로세스가 살아 있는가. 죽었으면 로그 마지막 줄부터 본다.
2. `/health/ready` — 살아 있지만 일을 받지 못하는가. drain 중이거나 의존 대상이 끊긴 것이다.
3. `/metrics` — 틱 지연, 큐 길이, 드롭 수.
4. 로그의 `TraceId` — 한 요청이 Gateway→Field→DBWorker 를 건너 어디서 멈췄는지.

### 9.2 증상별 조치

| 증상 | 먼저 볼 곳 | 조치 |
| --- | --- | --- |
| 로그인만 실패 | LoginServer 로그, Redis 연결 | Redis 상태 확인. 세션·잠금이 Redis에 있다(점검 상태는 DB가 원본) |
| 접속은 되는데 필드에 못 들어감 | Field `/health/ready` | drain 중이거나 lease 미획득. Field 로그의 `Owner` 줄 |
| 특정 월드만 조용함 | Gateway 로그, `mmorpg:*` 구독 | Gateway 재기동. Pub/Sub 구독이 끊기면 채팅·파티·공지가 함께 죽는다 |
| 진행이 되돌아감 | DBWorker 로그, `Failed=` | drain 실패 또는 DBWorker 큐 적체. `gamelog_client_dropped_total`(Gateway·Field)과 `gamelog_events_dropped_total`(DBWorker)도 함께 본다 |
| 아이템이 두 번 들어감 | `OperationReceipt` | 멱등 키가 빠진 경로다. 그 경로를 고치기 전까지 해당 운영 명령 중단 |
| 로그가 비어 있음 | `gamelog_client_dropped_total`·`gamelog_events_dropped_total`·`gamelog_insert_failed_total` | 적재가 밀리는 중. **로그를 지키자고 게임을 멈추지 않는다**는 정책이라 버린다 |

### 9.3 Redis가 멈췄을 때

Redis는 이 시스템의 단일 실패 지점이다. 세션·입장 ticket·점검 상태·파티·랭킹·접속 색인·서버 간
메시지 버스가 전부 여기 있다.

- 증상: 로그인 실패, 파티 초대가 항상 `TargetOffline`, 공지가 아무에게도 안 감.
- 개발 환경에서 멈춘 Redis를 되살릴 때는 영속화를 끈 채로 띄우는 편이 빠르다:
  `redis-server --save "" --appendonly no`.
- 되살아난 뒤 **접속 색인(`online-nick:*`)은 자동 복구된다** — Gateway가 세션 활성화 시점에 다시
  쓴다. 파티 상태는 복구되지 않는다(설계상 순간 상태).

---

## 10. 게임 로그로 답하기

적재 구조와 질의 예시는 `docs/game-log.md`에 따로 정리했다. 운영 중 자주 쓰는 것만 여기 둔다.

```sql
-- 지금 이상하게 빠른 사냥(어뷰징 후보): 최근 1시간 처치 수 상위
SELECT CharacterId, COUNT(*) AS Kills
FROM GameEvent
WHERE EventType = 'npc_kill' AND OccurredAtUnixMs >= (강제로 계산한 1시간 전 ms)
GROUP BY CharacterId ORDER BY Kills DESC LIMIT 20;

-- 특정 CS 문의: 이 캐릭터에게 최근 무슨 일이 있었나
SELECT EventType, OccurredAtUnixMs, IntA, IntB, IntC, Detail
FROM GameEvent WHERE CharacterId = ? ORDER BY OccurredAtUnixMs DESC LIMIT 100;

-- 이 운영 행위는 누가 했나
SELECT OccurredAtUnixMs, Actor, Action, Reason, Detail, Result
FROM OpsAuditLog WHERE TargetCharacterId = ? ORDER BY OccurredAtUnixMs DESC;
```

---

## 11. 검증 결과

| 항목 | 결과 |
| --- | --- |
| 배포 전 과정 (publish → 마이그레이션 → 기동 → drain 종료) | 성공 |
| Field drain | `Characters=8 Failed=0` |
| Gateway drain | `Sessions=6 Remaining=0`, 종료까지 4.9초 |
| 마이그레이션 up → down → 재up | SQLite·MySQL·PostgreSQL 3종 모두 성공 |
| 복구 훈련 | 백업 1.13초 / 복구 0.16초 / 행 수 일치 |
| 운영 API (현재 경로 15개 중 당시 10종) | 전부 200 + 감사 로그 15줄 |
| 게임 로그 적재 | 7종 517줄 |
| 클라이언트 구간 암호화 | 봉인된 연결로 종단 검사 전 항목 통과, 평문 접속은 거절 |
| 쌍별 키 + 회전 | 15프로세스 쌍별 키로 기동, ops 키로 drain 종료 |
| Gateway 무중단 교체 | Gateway A 종료 → 재개 토큰만으로 Gateway B 로 이어짐 |
| 등록소 이중화 | 한 대가 죽어 있어도 등록·조회 성공, 두 대에 함께 기록 |
| 읽기 복제 | 스트리밍 복제 실구성, 지연 p50 0.38ms |
| 시점 복구 | 기준 백업 13.72초 / 복구 8.66초 / 목표 시각에서 정확히 멈춤 |
| 축소 마이그레이션 차단 | 허락 없는 축소 거절, `--allow-contract` 로만 적용 |
| 1,000명 부하 20분 | 18프로세스·채널 5개, 입장 998/1000, 끊김 0, p50 112ms |
| 컨테이너 | **검증하지 않음**(쓰지 않기로 함, 5.7) |

---

## 12. 알려진 한계

- **오케스트레이터가 없다.** 죽은 프로세스를 다시 띄우는 것은 사람이 한다. `deployment-pids.json`은
  기록일 뿐 감시자가 아니다. 증설·축소는 판단까지 자동이고 실행은
  `tools/ops/Invoke-AutoScale.ps1` 이 로컬 배치에서만 대신한다.
- **Gateway 교체는 클라이언트의 재접속을 전제한다.** 입장은 넘어가지만 연결 자체는 한 번 끊긴다.
  앞단(로드 밸런서)이 새 Gateway 로 보내 주는 배치가 있어야 사용자에게 매끄럽다.
- **MySQL PITR 은 훈련하지 않았다.** PostgreSQL 은 4.3절에 실측이 있다.
- **점검 화이트리스트는 계정 ID 목록이다.** 역할(GM/QA) 개념이 없다.
- **컨테이너 경로는 검증되지 않았다.** 5.7절 참고.

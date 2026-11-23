# 운영 런북 — 배포·종료·백업·복구·라이브 대응

[배포](#2-배포) · [백업·복구](#4-백업과-복구) · [라이브 운영](#5-라이브-운영) · [키 회전](#6-내부-키-회전) · [관측·장애 진단](#observability) · [게임 로그·BI](#game-log)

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
| 실행 대상 | `bin/Debug` | `artifacts/publish/<서비스>` |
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

- 검증에 실패하면 한 줄도 쓰지 않는다. 기준 자료는 CSV 값으로 덮어쓴다([기획 데이터 파이프라인](usage.md#data-pipeline)).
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
모든 서비스의 `StoppingAsync`를 먼저 부르므로, **웹 서버(Kestrel)·Field 로직 스레드·DB 스레드가 모두 살아 있는 채로** 저장을 끝낼 수 있다.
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

**상태를 바꾸는 호출의 성공·실패, 검증에 걸려 거절한 호출, 조회, 인증 실패(401)가 모두 `OpsAuditLog`에 한 줄을 남긴다**(행위자는 키 이름이고, 인증 실패는 `(unauthenticated)`다. 자세한 것은 [운영·보안·치팅 대응](../mmorpg-server-architecture-book.html#ch19)). "왜 안 됐냐"는 문의에 답하려면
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
[게임 로그](operations-runbook.md#game-log)에서 그 캐릭터의 사건을 직접 질의한다.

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
함께 두면 학습자가 어느 쪽이 맞는지 판단할 수 없어서다.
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

무슨 장애든 이 순서로 좁힌다. 자세한 계기 이름은 `docs/operations-runbook.md#observability`에 있다.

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

적재 구조와 질의 예시는 `docs/operations-runbook.md#game-log`에 따로 정리했다. 운영 중 자주 쓰는 것만 여기 둔다.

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

---

<a id="observability"></a>

## 관측과 장애 진단

이 문서는 6종 서버(로컬 기본 배치 15프로세스)가 **자기 상태를 밖으로 어떻게 말하는가**를 정리한다. 로그·메트릭·헬스체크·추적 네 가지 신호의 규약, 로컬에서 보는 법, 그리고 **장애가 났을 때 무엇을 어떤 순서로 보는가**가 담겨 있다.

- 서버 구성은 [서버 아키텍처](../mmorpg-server-architecture-book.html#ch02), 실행법은 [프로젝트 사용 안내](usage.md)를 참고한다.

---

<a id="observability-2"></a>

### 0. 왜 이것을 가장 먼저 만들었는가

이 프로젝트는 AOI나 전투 루프보다 **측정 수단을 먼저** 만들기로 했다. 이유는 하나다 — **개선폭을 숫자로 확인하지 못하면 학습이 되지 않는다.**

이 판단이 옳았다는 것이 바로 증명됐다. 부하 측정에서 "봇 32명이 5분을 못 버틴다"는 사실을 얻었지만, **왜 그런지는 클라이언트 쪽 수치만으로 알 수 없었다.** 메트릭을 넣고 나서야 "게임 루프는 틱당 114µs만 쓰고 큐도 GC도 결백하다 → 병목은 자원이 아니라 요청을 루프에 직렬로 태우는 **구조**다"라는 결론이 나왔다. 메트릭이 없었다면 엉뚱한 곳을 최적화했을 것이다.

---

<a id="observability-3"></a>

### 1. 공통 기반 — `SharedObservability`

네 신호를 6개 서버에 똑같이 붙이기 위해 프로젝트 하나를 뒀다. 6개 서버는 Serilog·OpenTelemetry 패키지를 **직접 참조하지 않고** 이 프로젝트만 참조한다. 관측 스택을 바꿀 때 고칠 자리를 한 곳으로 모으기 위해서다.

| 파일 | 공개 API | 신호 |
| --- | --- | --- |
| `GameServerLogging.cs` | `AddGameServerLogging(builder, serviceName)` | | 로그 |
| `GameServerRequestLogging.cs` | `UseGameServerRequestLogging(params highFrequencyPaths)` | | 로그 |
| `LogFields.cs` | 로그 속성 이름 상수 | | 로그 |
| `GameServerMetrics.cs` | `AddGameServerMetrics(builder, serviceName, params meterNames)` · `MapGameServerMetrics()` · `ScrapePath` | 메트릭 |
| `AdminEndpointHost.cs` | `AddAdminEndpoints(port, configure, map)` | 메트릭 |
| `GameServerHealthChecks.cs` | `AddServiceCheck<T>(...)` · `MapGameServerHealthChecks()` · `LivePath`/`ReadyPath` | 헬스체크 |
| `GameServerTracing.cs` | `AddGameServerTracing(builder, serviceName, ...)` | 추적 |

확장 메서드가 전부 `IHostApplicationBuilder`를 받는다. `WebApplication.CreateBuilder`(5개 서버)와 `Host.CreateApplicationBuilder`(Gateway)가 둘 다 이 인터페이스를 만족하므로 **한 벌로 6개 서버를 덮는다.**

<a id="observability-4"></a>

#### `AdminEndpointHost` — Gateway만 필요한 것

Gateway는 SuperSocketLite 기반 TCP 서버라 웹 호스트가 아니다. `/metrics`와 `/health`를 열 방법이 없어서, `IHostedService`로 **자기만의 작은 `WebApplication`을 `http://127.0.0.1:{port}`에 띄우는** 리스너를 만들었다.

HTTP를 직접 파싱하지 않고 진짜 `WebApplication`을 쓴 이유는, `MapPrometheusScrapingEndpoint`·`MapHealthChecks` 같은 **기존 확장을 그대로 붙이기 위해서**다. 직접 만들면 그 둘을 손으로 재구현해야 한다.

주의할 점이 하나 있다. 이 리스너는 **자기 DI 컨테이너를 갖는다.** Gateway 본체의 싱글턴(`RedisTokenStore`, `FieldGameConnectionManager`)으로 readiness를 판정해야 하므로 `configure` 콜백이 바깥 `IServiceProvider`를 함께 받는다.

---

<a id="observability-5"></a>

### 2. 로그 규약

<a id="observability-6"></a>

#### 형식

```
{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{ServiceName}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}
```

실제 출력:

```
2026-09-09 13:12:04.318 +09:00 [INF] [gateway-world-1] [8f39d406ffb34135b32e1c97c3f0b35e] Field admission requested. AccountId=113 CharacterId=113 AdmissionId=2c371f07... Result=0
2026-09-09 13:12:04.423 +09:00 [INF] [field-world-1-map-1] [8f39d406ffb34135b32e1c97c3f0b35e] HTTP POST /internal/field/join responded 200 in 104.6999 ms
2026-09-09 13:12:04.447 +09:00 [INF] [db-worker-world-1] [8f39d406ffb34135b32e1c97c3f0b35e] HTTP POST /internal/runtime/acquire responded 200 in 23.7926 ms
```

**`outputTemplate`을 기본값 대신 명시한 이유**: Serilog 기본 템플릿은 enrich 속성을 렌더링하지 않는다. `ServiceName`과 `CorrelationId`가 로그에 실려는 있지만 파일에는 안 찍혀서 **grep이 불가능했다.**

<a id="observability-7"></a>

#### 공통 필드

`LogFields`에 상수로 둔다. `ServiceName`·`WorldId`·`CorrelationId`는 자동으로 붙는다. 다만 텍스트 출력 템플릿(콘솔·파일)에는 `ServiceName`과 `CorrelationId`만 찍히고, `WorldId`는 로그 이벤트의 속성으로만 붙는다(구조화 싱크를 붙일 때 쓴다). 나머지 필드는 의미 있는 지점에서만 채운다.

| 필드 | 출처 |
| --- | --- |
| `ServiceName` | `ServiceIdentity:ServiceId` — 프로세스마다 고유 |
| `WorldId` | `ServiceIdentity:WorldId` |
| `CorrelationId` | `Activity.Current.TraceId` (3절 참고) |
| `AccountId` / `CharacterId` / `AdmissionId` | 입장·장비 등 해당 흐름에서 |

> **토큰·비밀번호·해시는 절대 로그에 넣지 않는다.** 이 규약은 예외 없다. 헬스체크 응답 본문에서 예외 메시지와 설명을 뺀 것도 같은 이유다(접속 문자열이 새어 나온다).

<a id="observability-8"></a>

#### 파일 위치 — 인스턴스마다 다른 파일

```
LoginServer/logs/login-20260909.log
CharacterInfoServer/logs/character-info-20260909.log
DBWorkerServer/logs/db-worker-world-1-20260909.log
DBWorkerServer/logs/db-worker-world-2-20260909.log
FieldServer/logs/field-world-1-map-1-20260909.log
FieldServer/logs/field-world-1-map-2-20260909.log
FieldServer/logs/field-world-2-map-1-20260909.log
FieldServer/logs/field-world-2-map-2-20260909.log
GatewayServer/logs/gateway-world-1-20260909.log
GatewayServer/logs/gateway-world-1-b-20260909.log
GatewayServer/logs/gateway-world-2-20260909.log
NPCServer/logs/npc-world-1-20260909.log
NPCServer/logs/npc-world-2-20260909.log
```

**이 프로젝트는 한 바이너리를 여러 프로세스로 띄운다**(Field 6개, Gateway 3개, DBWorker 2개, NPC 2개). 처음에는 서버 종류당 경로 하나(`logs/field-.log`)를 설정 파일에 뒀는데, 여러 Field 프로세스가 같은 파일을 노리자 Serilog가 잠긴 파일을 피해 `_001`, `_002` 번호를 붙였다. **그 배정이 기동 순서와 재시작에 따라 달라져서** 한 파일에 서로 다른 인스턴스의 로그가 섞였다. "장애 난 인스턴스의 로그 파일을 연다"가 성립하지 않는 상태였다.

그래서 **파일 경로만 코드에서 `ServiceId`로 만든다.**

<a id="observability-9"></a>

#### 무엇이 설정이고 무엇이 코드인가 — 트레이드오프

`appsettings.json`의 `Serilog` 섹션에는 **운영자가 실제로 만지는 것만** 남겼다. 6개 서버가 전부 동일하다.

```json
"Serilog": {
  "MinimumLevel": {
    "Default": "Information",
    "Override": { "Microsoft": "Warning", "System.Net.Http.HttpClient": "Warning" }
  }
}
```

- **레벨은 설정** — 운영에서 로그 레벨을 바꾸려고 재배포하지 않기 위해서다. 이것이 M01의 원래 목적이다.
- **싱크 구성·경로·템플릿은 코드** — 경로는 위 이유로 코드가 결정해야 하고, 템플릿이 설정에 있으면 콘솔과 파일 두 벌이 생겨 한쪽만 고쳤을 때 조용히 어긋난다.
- **대가**: 롤링 주기와 보존 기간(일 단위, 14일)을 바꾸려면 재배포가 필요하다. 상용이라면 이것도 설정으로 뺐겠지만, 지금은 단순함을 택했다.

`System.Net.Http.HttpClient: Warning`은 필수다. `IHttpClientFactory`의 기본 로그를 그대로 두면 **2분 만에 Field 로그가 748KB로 찬다.**

<a id="observability-10"></a>

#### 요청 로그

정상 경로에서 어떤 서버도 요청당 로그를 남기지 않았다(리포지토리는 예외 시에만 기록). 그래서 상관 ID를 넣어도 **이을 로그 줄 자체가 없었다.** 5개 웹 서버에 `UseGameServerRequestLogging()`을 넣어 요청당 한 줄(`HTTP {Method} {Path} responded {Status} in {Elapsed} ms`)을 남긴다.

고빈도 경로는 인자로 넘겨 `Debug`로 낮춘다 — DBWorker의 `/internal/npcs/owner`가 그렇다. Field의 `/internal/npcs/snapshot`은 전투 루프를 옮기며 NPC 권위가 Field로 옮겨지며 사라졌다. Gateway는 HTTP 서버가 아니므로 `FieldAdmissionProcessor`에 입장 결과 한 줄을 직접 남긴다.

<a id="observability-11"></a>

#### 로그 폭주를 막는 규칙

로그가 장애를 키우면 안 된다. 같은 원인이 초당 수백 번 반복되는 자리에는 다음 규칙을 둔다.

- **DB 예외 로그는 (저장소, 작업, 종류)마다 10초에 한 번**만 스택과 함께 남긴다(`LogThrottle.Shared`). 가린 횟수는 다음 줄의 `Suppressed=`로 실린다. 전체 횟수는 `dbworker_database_errors_total`이 센다 — 이전에는 오류 한 건에 스택 13줄이 나가 요청이 초당 100건이면 초당 1,300줄이었다. `SkillRepository`도 이제 같은 카운터를 올린다.
- **큐가 가득 차 거절하는 경고**(Field `Field queue is full`)도 큐마다 10초에 한 줄이다. 거절 수는 `field_queue_rejected_total`이 센다.
- **헬스체크는 판정이 바뀐 순간만** 남긴다(5절).
- **게임 로그 전송·적재 실패는 스택 없이** 한 줄(`Error=<예외 형식>`)로 남기고 재시도 한도를 넘겨 버릴 때만 `Error`로 한 번 남긴다.
- **로그 싱크 버퍼**(10,000건)가 넘치면 버린다. 버린 수는 `log_events_dropped_total`이다.

**로그 메시지는 영어로 쓴다.** 구조화 속성 이름도 영어다. 예전에는 Gateway·DBWorker 등에 한글 템플릿이 섞여 있었다(208개 중 36개). 검색과 알림 규칙이 한 언어로 맞아야 해서 모두 영어로 통일했다. 코드 주석과 문서는 한글이다.

---

<a id="observability-12"></a>

### 3. 분산 추적과 상관 ID

<a id="observability-13"></a>

#### 하나의 ID로 통일했다

M01은 처음에 자체 헤더 `X-Request-Id`와 전용 `DelegatingHandler`를 썼다. M04에서 **W3C `traceparent`로 갈아타고 그 코드를 전부 지웠다**(`RequestIdContext`, `RequestIdMiddleware`, `RequestIdPropagationHandler` 삭제). 상관 ID를 두 벌 유지할 이유가 없다.

- **전파**: `SocketsHttpHandler`의 진단 계층이 `traceparent`를 자동으로 실어 보낸다. 직접 만든 핸들러가 필요 없다.
- **로그 연결**: `CorrelationIdEnricher`가 `Activity.Current.TraceId`를 `CorrelationId` 속성에 넣는다. 미들웨어가 아니라 enricher인 이유는 **HTTP 밖에서도 같은 규칙이 필요하기 때문**이다 — Gateway의 TCP 처리 스레드, 각종 배경 루프가 그렇다.

> 로그 속성 이름이 `RequestId`가 아니라 `CorrelationId`인 데는 이유가 있다. `RequestId`는 이미 두 곳에서 쓰인다 — ASP.NET Core가 요청 스코프에 `HttpContext.TraceIdentifier`를 넣고, DBWorker 리포지토리가 **멱등 영수증 ID**를 그 이름으로 남긴다. Serilog의 `PushProperty`는 먼저 넣은 쪽이 이기므로 값이 아예 나타나지 않았고, 덮어쓰면 영수증 ID가 상관 ID로 바뀌어 **거짓 정보**가 된다.

<a id="observability-14"></a>

#### 계측 범위 — 요청·응답 경로만

**50ms 틱 루프와 100ms NPC 루프 안에서는 `Activity`를 만들지 않는다.** 샘플링 비용이 측정 대상을 왜곡한다. `/metrics`·`/health`·`/internal/npcs/owner`도 필터로 제외했다.

직접 만든 ActivitySource는 **`MMORPG.Gateway` 하나**뿐이고 세 개의 span만 연다 — `field admission`(입장), `field transfer`(맵 전이), `field renew`(5초 주기 갱신). 나머지는 `AddAspNetCoreInstrumentation` + `AddHttpClientInstrumentation` 기본 계측이 만든다. **직접 만들 이유가 없는 것은 만들지 않았다.**

<a id="observability-15"></a>

#### 어디까지 이어지고 어디서 끊기는가

| 흐름 | 상태 |
| --- | --- |
| **입장 · 맵 전이** | ✅ Gateway(TCP 진입, 루트 span) → Field → DBWorker → DB. 요청 체인이 끝까지 이어진다 |
| **장비 변경 · 스킬 사용** | ❌ **끊긴다.** Gateway→Field 구간이 HTTP가 아니라 TCP(`ForwardPublicAsync`)이고, 상관 ID를 실으려면 `SharedProtocol` 패킷 봉투를 바꿔야 한다. 수신 처리도 틱 루프 안이라 서버 span이 없다. 이 경로는 "Field가 DBWorker를 부르는 client span"이 루트인 별도 트레이스로 시작한다 |
| **DB 구간** | ⚠️ MySQL/PostgreSQL은 드라이버 계측(`MySqlConnector`/`Npgsql`)이 span을 만든다. **로컬 SQLite는 드라이버에 계측이 없어** DBWorker의 서버 span이 마지막 단계가 된다 |

TCP 봉투에 상관 ID를 싣는 것은 **프로토콜 버저닝·패킷 무결성 쪽의 몫**이다([패킷 규약](../mmorpg-server-architecture-book.html#ch03)). 억지로 잇지 않았다. 이 구간은 여전히 끊긴다.

**요청이 없는 배경 루프는 이어 붙였다.** 게임 로그 전송(`GameLogClient`)·게임 로그 적재(`GameLogWriter`)·Field의 표 읽기 재시도는 일을 한 번 할 때마다 `BackgroundActivity.Start`로 새 루트 span을 연다(`ActivitySource` `MMORPG.Background`). 그 안의 로그와 나가는 HTTP 호출(`traceparent`)이 같은 ID를 공유하므로, 예를 들어 표 읽기 실패 때 Field의 `Catalog load failed` 로그와 DBWorker의 DB 오류 로그가 한 ID로 묶인다. 이전에는 이 로그들의 상관 ID가 비어 있었고 DBWorker는 매번 새 ID를 만들었다. 틱 안에서는 쓰지 않는다. Field의 표 읽기는 로직 스레드가 시도마다 span을 열고 DB 스레드가 그 문맥을 이어받아 DBWorker 호출에 싣는다.

<a id="observability-16"></a>

#### OTLP 내보내기

표준 환경 변수 `OTEL_EXPORTER_OTLP_ENDPOINT`가 **있을 때만** 내보내기를 켠다(기본 프로토콜 gRPC, 로컬 값은 `http://127.0.0.1:4317`). 없으면 TraceId만 만들고 버린다 — Jaeger가 없는 환경에서 닿지 않는 곳으로 재시도가 쌓이지 않게 하기 위해서다.

---

<a id="observability-17"></a>

### 4. 메트릭

<a id="observability-18"></a>

#### `/metrics`가 어디 있는가

| 서버 | 주소 |
| --- | --- |
| Login | `127.0.0.1:25211/metrics` |
| CharacterInfo | `25212` |
| DBWorker 월드1 / 월드2 | `25213` / `25214` |
| Field w1m1 / w1m2 / w2m1 / w2m2 | `25218` / `25220` / `25222` / `25224` |
| Field w1m1-ch2 / w1m2-ch2 (채널 2) | `25240` / `25242` |
| NPC 월드1 / 월드2 | `25230` / `25231` |
| **Gateway** w1 / w1-b / w2 | **`26215` / `26216` / `26217`** (admin 리스너) |

**서비스 포트에 같이 실은 이유**: 프로세스마다 이미 포트가 고유하고 `Urls`로 갈라져 있어 충돌이 원천적으로 없다. 포트를 따로 두면 15프로세스가 15개를 더 잡는다.

**Gateway만 다른 이유**: 웹 호스트가 아니라 별도 리스너가 필요하다. 그런데 한 바이너리를 3프로세스로 띄우므로 `appsettings.json`에 고정 포트를 두면 **셋이 같은 포트를 잡는다.** 로컬 기동 스크립트가 바꿔 주는 값은 `Gateway__Port` 하나뿐이라, 거기서 유도하는 것(`Gateway:Port + 1000`)이 유일하게 충돌 없는 방법이었다.

<a id="observability-19"></a>

#### 계기 목록

Prometheus 노출 이름 기준이다(`.` → `_`, 단위·`_total` 접미사는 exporter가 붙인다).

**Field** — meter `MMORPG.Field`

| 이름 | 종류 | 라벨 |
| --- | --- | --- |
| `field_tick_delay_seconds` | histogram | — |
| `field_tick_duration_seconds` | histogram | — |
| `field_tick_commands` | histogram | — |
| `field_characters` | gauge | — |
| `field_queue_depth` | gauge | `queue` = command / public packet / transfer request. **읽는 순간의 값**이다(루프가 멈춰도 낡지 않는다) |
| `field_tick_failed_total` | counter | 틱 본문이 예외로 끝난 횟수. 루프는 죽지 않고 다음 틱으로 계속 돈다. 0이 아니면 로그(`Field tick failed`)를 본다 |
| `field_tick_age_seconds` | gauge | 마지막 틱이 시작된 뒤로 지난 시간. 루프가 멈추면 이 값만 계속 오른다 |
| `field_snapshot_sent_bytes_total` | counter | — |
| `field_queue_dropped_total` | counter | `queue` |
| `field_queue_rejected_total` | counter | `queue` |
| `field_db_queue_rejected_total` | counter | — |

**Gateway** — meter `MMORPG.Gateway`
`gateway_sessions`(gauge) · `gateway_queue_depth`(gauge, `shard`) · `gateway_packets_total` · `gateway_auth_total`(`result`) · `gateway_field_link`(gauge, `map`, 1=연결)
`gateway_work_queue_depth`(gauge, `queue` = redis lookup / field admission) · `gateway_work_rejected_total`(`queue`) · `gateway_field_link_send_waiting`(gauge, `map`·`channel`: 링크 송신 잠금을 기다리는 호출 수. 상한 없는 숨은 큐라 이 값이 유일한 계기다)

**DBWorker** — meter `MMORPG.DBWorker`
`dbworker_limiter_rejected_total` · `dbworker_transaction_retries_total`(`repository`) · `dbworker_database_errors_total`(`repository`, `kind`) · `gamelog_events_accepted_total` · `gamelog_events_dropped_total` · `gamelog_insert_failed_total` · `gamelog_queue_depth`

`gamelog_events_dropped_total`이 0이 아니면 게임 로그 적재가 밀리고 있다는 뜻이다. 이 파이프라인은 큐가 차면 **버리는** 것이 정책이라 오류 로그가 나지 않는다 — 이 계기가 유일한 신호다. 큐가 `DropWrite` 모드이던 때는 `TryWrite`가 가득 차도 true를 돌려줘서 이 카운터가 영영 오르지 않았다(20,000줄 중 9,592줄만 적재되고 `accepted`=20,003). 지금은 `FullMode.Wait`로 두어 `TryWrite`의 false를 센다(`GameLogQueueTests`). 자세한 것은 [게임 로그](operations-runbook.md#game-log) 3절.

**Gateway·Field** — meter `MMORPG.GameLogClient`: `gamelog_client_dropped_total`(큐가 차거나 전송이 끝내 실패해 버린 줄) · `gamelog_client_queue_depth`. 예전에는 `GameLogClient.Dropped`가 읽을 길이 없는 프로퍼티였다.

**모든 서버** — meter `MMORPG.Logging`: `log_events_dropped_total`(로그 싱크 버퍼가 가득 차 버린 줄) · `log_buffer_depth`. 로그 싱크는 버퍼 10,000건에서 버리는 쪽(`blockWhenFull: false`)을 의식적으로 유지한다 — 로그를 지키자고 게임 스레드를 막지 않는다. 대신 버린 수를 센다.

`kind`는 F03이 넣은 `dialect.Classify()`의 분류 결과다 — **데드락 수 = `dbworker_database_errors_total{kind="Deadlock"}`**. 엔드포인트별 요청율·지연은 직접 만들지 않았다. ASP.NET Core 기본 계측의 `http_server_request_duration_seconds{http_route=...}`가 그대로 준다.

**NPC** — meter `MMORPG.NPC`
`npc_loop_delay_seconds` · `npc_count` · `npc_lease_status`(gauge, `status` = Starting/Running/Standby/Faulted, 현재 상태만 1)

`npc_count`는 **이 서버가 도는 NPC 수**이고, 전투 루프를 Field로 옮긴 뒤 Field가 맡은 맵(`NPC:ActiveMapIds`)은 여기서 빠진다. 모든 맵에 Field가 있는 개발 구성에서는 `npc_count = 0`이 정상이다 — NPC가 없다는 뜻이 아니라 전부 Field가 소유한다는 뜻이다. `npc_snapshot_sends_total`은 스냅샷 전송이 사라지며 함께 없어졌다.

**공통** — 직접 만들지 않았다. `OpenTelemetry.Instrumentation.Runtime`이 준다:
`dotnet_gc_collections_total{gc_heap_generation}` · `dotnet_gc_pause_time_seconds_total` · `dotnet_gc_heap_total_allocated_bytes_total`(할당률) · `dotnet_thread_pool_queue_length_total` · `dotnet_monitor_lock_contentions_total`

<a id="observability-20"></a>

#### 틱 지연 — 가장 중요한 단일 지표

틱이 밀리면 **모든 플레이어의 체감이 동시에** 나빠진다. 그래서 두 가지를 나눠서 잰다.

- **`field_tick_duration_seconds`** — 한 틱이 실제로 일한 시간(월드 tick + 포털 검사 + 시야 + 저장 시작). 패킷·DB 결과는 틱을 기다리지 않고 틱 사이에 처리되므로 여기 들어가지 않는다
- **`field_tick_delay_seconds`** — 직전 틱 시작부터 이번 틱 시작까지의 간격에서 50ms를 뺀 값
- **`field_tick_commands`** — 직전 틱 이후 로직 스레드가 처리한 일감(패킷·DB 결과·내부 요청) 수

**왜 나누는가**: duration이 짧은데 delay만 크면 원인이 틱 **바깥**(틱 사이의 일감 처리가 길어짐, GC 일시정지)이고, 둘이 함께 커지면 로직 스레드가 감당 못 하는 것이다. **원인이 다르면 대응이 다르다.** 이 구분이 실제로 기준선의 결론을 갈랐다.

**왜 절대 예정 시각을 안 쓰는가**: 로직 스레드는 밀린 틱을 몰아서 따라잡지 않는다 — 다음 틱 시각이 이미 지났으면 지금부터 한 주기 뒤로 다시 잡는다. 그래서 "원래 예정 시각"을 기준으로 재면 한 번 크게 밀린 뒤 **영원히 어긋난 값**을 뱉는다. 인접 틱 간격 기준이면 스스로 재동기화된다.

**측정이 측정을 방해하지 않게**: 로직 스레드 안에서는 `TagList`(구조체)와 미리 만든 상수 문자열만 쓴다. 접속자 수 게이지는 로직 스레드가 밀어 넣고 스크레이프 스레드가 `Volatile.Read`로 읽는다 — 다른 스레드가 월드 자료구조(딕셔너리)를 들여다보지 않게 하려는 목적이다. 큐 깊이(`ConcurrentQueue.Count`)와 마지막 틱 나이는 스레드 안전하므로 **읽는 순간 계산**한다. 루프가 밀어 넣던 때는 루프가 멈추면 큐에 8,192건이 쌓여도 게이지가 0이었다. 히스토그램 버킷 경계는 `InstrumentAdvice<T>`로 계기 정의에 박았다(기본 버킷은 ms 기준 0~1000이라 50ms 루프에 전혀 맞지 않는다).

시계는 Q02가 주입한 `TimeProvider`를 쓴다. 새 `Stopwatch`를 만들지 않는다.

---

<a id="observability-21"></a>

### 5. 헬스체크

<a id="observability-22"></a>

#### liveness와 readiness는 목적이 다르다

- **`/health/live`** — 프로세스와 Field 로직 스레드(틱)가 살아 있는가**만** 본다. **의존성을 보지 않는다.** liveness가 의존성 때문에 실패하면 오케스트레이터가 멀쩡한 프로세스를 죽인다.
- **`/health/ready`** — 트래픽을 받을 준비가 됐는가. 의존성을 본다.

| 서버 | `/health/live` | `/health/ready` |
| --- | --- | --- |
| Field | `field-tick` — 마지막 틱이 5초 이내 | `field-tick` + `db-worker`(DBWorker의 **`/health/ready`**를 부른다 — DBWorker의 DB가 죽으면 Field도 ready가 아니다) + `catalogs`(스킬·전투·NPC 배치 표를 모두 읽음) |
| Gateway | 프로세스 응답 | `redis` + `field-links`(모든 맵 TCP 링크 연결) |
| NPC | 프로세스 응답 | `npc-lease` — `NpcLoop.Status == Running` |
| DBWorker | 프로세스 응답 | `database` — Game·Master에 접속해 핵심 표(`Character`, `CharacterRuntime`, `OperationReceipt` / `CharacterInfo`, `Skill`, `ClassStat`, `NpcType`)가 있는지 `SchemaProbe`로 확인. 마이그레이션 전의 빈 DB는 ready가 아니다 |
| Login | 프로세스 응답 | `redis` + `database`(Account 접속과 `Account` 표 존재) |
| CharacterInfo | 프로세스 응답 | `redis` |

틱 신호를 liveness에 쓰는 서버는 Field뿐이라 나머지는 "프로세스가 응답하는가"가 그대로 liveness다.

**여기에 정상 종료(drain) 기능이 `not-draining` 체크를 하나 더 얹었다.** 여섯 서버 전부 readiness에 붙는다. 종료가 시작되면 이 체크가 즉시 실패해 앞단이 그 프로세스를 후보에서 뺀다. **liveness는 건드리지 않는다** — 마무리 중인 프로세스는 아직 정상이고, 이때 죽이면 저장이 끊긴다. 이것이 실제로 성립하도록 drain은 `IHostedLifecycleService.StoppingAsync`에서 돈다: 웹 서버가 닫히기 전이라 drain 내내 liveness는 200, readiness는 503으로 응답한다(`ServiceDrainOrderTests`). 서비스 등록소(`ServiceHeartbeat`)의 등록도 readiness를 따른다 — 준비되기 전에는 올리지 않고, 준비가 풀리면(종료 시작 포함) 1초 안에 거둔다.

**NPC의 readiness는 lease 획득 실패와 이어진다.** 예전에는 NPCServer가 lease 획득에 실패하면 `BackgroundService`가 조용히 끝나고 **프로세스는 정상으로 보였다** — 실전에서 가장 위험한 종류의 장애다. 지금은 `Standby`(다른 인스턴스가 lease 보유)나 `Faulted`가 readiness에 그대로 드러난다.

**판정이 바뀐 순간만 로그에 남는다.** 오케스트레이터가 초마다 `/health/ready`를 부르므로 503마다 로그를 남기면 장애 중에 로그가 부하가 된다. `/health` 요청 로그는 Debug이고, 걸린 검사의 이름은 `Health check failed. Check=...`(`Warning`)와 `Health check recovered`(`Information`) 한 줄씩만 남는다(`HealthTransitionLog`). 헬스체크 서비스 자체의 Error 로그(probe당 두 줄)는 끈다.

응답 본문은 상태만 싣는다. 설명과 예외 메시지는 넣지 않는다(접속 문자열 유출 방지).

```
GET /health/live  → 200 {"status":"Healthy","checks":{"field-tick":"Healthy"}}
GET /health/ready → 503 {"status":"Unhealthy","checks":{"field-tick":"Healthy","db-worker":"Unhealthy"}}
```

위 두 줄은 **DBWorker를 내린 채 Field만 띄워 실제로 받은 응답**이다. 의존성 실패가 liveness를 죽이지 않는다는 것이 여기서 확인된다.

<a id="observability-23"></a>

#### 기동 순서에 쓴다

`tools/local/Start-Servers.ps1`은 전에는 프로세스를 띄운 뒤 준비 상태를 확인하지 않고 바로 PID만 기록했다. 지금은 `/health/ready`를 **500ms 간격으로 폴링**하고 준비된 뒤 다음 서버를 띄운다.

빠져나오는 길이 셋이다 — ① 200 응답, ② 프로세스가 이미 죽음(즉시 실패, stderr 로그 경로 안내), ③ **기본 60초 타임아웃**. Redis가 없어 readiness가 영영 안 되는 상황에서도 무한 대기하지 않는다. 실패하면 기존 정리 경로가 띄운 프로세스를 전부 종료한다.

배포 실행(`tools/deploy/Start-Deployment.ps1`)도 같은 방식으로 `ReadyUrl`을 폴링한다.

<a id="observability-24"></a>

#### 종료를 시작시키는 엔드포인트

여섯 서비스(Login·CharacterInfo·DBWorker·Field·Gateway·NPC)는 `/internal/shutdown`을 받으면 drain을 시작한다. 종료 요청은 `ops` 내부 키가 필요하며, 배포 스크립트는 Gateway부터 Login까지 의존성 역순으로 이 경로를 호출한다.

```
POST /internal/shutdown   → 200  (즉시 돌아온다. 마무리는 백그라운드)
```

이 엔드포인트는 **관리 리스너**(`AdminEndpointHost`)에 붙어 있고, 게임 포트와 분리되어 있다. 관리 리스너는 자기 DI 컨테이너를 갖기 때문에, 종료를 요청할 때 **바깥 호스트의 `IHostApplicationLifetime`** 을 넘겨줘야 한다(`HostLifetime` 래퍼). 그러지 않으면 관리 리스너 자신만 멈추고 서버는 계속 돈다 — 실제로 처음에 그렇게 만들어서 Gateway가 종료되지 않았다.

종료 진행은 로그로 본다.

```
Drain started. ReadinessGraceMs=...
Field drained. Characters=8 Failed=0
Gateway drained. Sessions=6 Remaining=0
```

`Failed`가 0이 아니면 그 캐릭터의 진행이 유실됐다는 뜻이다. 절차는 [운영 런북]() 2.5절.

---

<a id="observability-25"></a>

### 6. 로컬에서 보는 법

Docker 는 쓰지 않는다. 각 도구를 공식 배포판(Windows zip 또는 Linux 패키지)으로 받아 직접 실행하고, 이 저장소의 설정 파일을 가리키게 한다.

```powershell
# Prometheus — 로컬 서버 프로세스를 5초마다 긁는다
prometheus --config.file=tools/observability/prometheus.yml

# Grafana — 저장소의 데이터 소스·대시보드 정의를 읽게 한다
$env:GF_PATHS_PROVISIONING = (Resolve-Path tools/observability/grafana/provisioning).Path
$env:MMORPG_GRAFANA_DASHBOARDS = (Resolve-Path tools/observability/grafana/dashboards).Path
grafana server --homepath <Grafana 설치 경로>

# Jaeger — OTLP(4317) 로 받은 트레이스를 보여 준다
jaeger-all-in-one --collector.otlp.enabled=true
```

| 도구 | 주소 | 용도 |
| --- | --- | --- |
| Prometheus | http://localhost:9090 | 메트릭 저장·질의 |
| Grafana | http://localhost:3000 | 대시보드 |
| Jaeger | http://localhost:16686 | 트레이스 |

- `prometheus.yml`이 로컬 프로세스를 전부 scrape한다(`service`·`world`·`map` 라벨). **`scrape_interval: 5s`** — 50ms 틱을 보는데 기본 15초는 너무 성기다.
- Grafana 대시보드는 셋이다. `field-tick.json`: 틱 지연 p50/p95/p99, 틱 처리 시간 p50/p95/p99, 접속 캐릭터 수, 큐 깊이와 마지막 틱 나이, 스냅샷 대역폭. `gateway.json`: 세션, Field 링크, 샤드·작업 큐 깊이, 링크 송신 대기자, 거절·폐기, 로그인 결과. `dbworker-gamelog.json`: 요청 지연, 5xx 비율, DB 오류 분류, 재시도·리미터 거절, 게임 로그 적재·큐·폐기, 로그 싱크 폐기. 모두 `$service` 변수로 인스턴스를 고른다.
- 추적을 보려면 서버 기동 전에 `OTEL_EXPORTER_OTLP_ENDPOINT=http://127.0.0.1:4317`을 설정해야 한다.

> ⚠️ **이 구성은 실행 검증되지 않았다.** 구성 파일의 포트·엔드포인트·지표 이름이 코드와 일치하는지 **대조로만** 확인했다. 9절 참고.

---

<a id="observability-26"></a>

### 6.1 SLO와 경보

| 목표 | 경보 조건 | 넘으면 먼저 볼 것 |
| --- | --- | --- |
| 틱 지연 p99 < 10ms | 5분 p99가 10ms 이상 | 아래 7절의 루프 지연→큐 깊이 순서. 상용(Linux) 기준이다 — Windows 개발 머신은 타이머 해상도 15.6ms 때문에 부하가 없어도 p99가 10~20ms로 나와 이 알림이 울린다 |
| DB 큐 거절 0 | `field.db.queue.rejected`가 1 이상 | lane별 깊이와 DBWorker 503 |
| 저장 실패 0 | `field.save.failed`가 1 이상 | DB 연결, owner epoch, version 충돌 |
| 퇴장 저장 실패 0 | `field.leave.save_failed`가 1 이상 | drain 시한과 urgent lane |
| 유휴 전달 폐기 0 | `gateway.forward.dropped`가 1 이상 | 세션 폭주와 샤드 큐 |
| readiness 정상 | 한 번이라도 실패 | 의존 Redis·DB와 drain 시작 여부 |

이 표를 집행하는 규칙이 `tools/observability/alerts.yml`이다(25개, `prometheus.yml`의 `rule_files`가 읽는다). SLO 표의 항목에 더해 **지표가 사라진 경우**(`up == 0`, `absent(up{...})` — DBWorker가 멈추면 `/metrics`도 멈춰서 임계값 알림은 가장 심각한 장애에서 조용해진다), 루프 정지(`field_tick_age_seconds > 5`), 표 미적재, 링크 단절·송신 대기, DB 오류·데드락, 게임 로그 폐기·적재 실패, 로그 싱크 폐기, NPC lease 오류를 담았다. severity는 `page`(사람을 깨운다)와 `ticket`(업무 시간)으로 나눴다.

**검증 수준**: YAML 문법과 지표 이름이 코드와 일치하는지만 대조했다. `promtool`과 Prometheus를 띄워 규칙이 로드·평가되는지는 확인하지 못했다(9절). `for:`와 임계값은 로컬 기준이며 상용에서는 오류 예산과 트래픽 패턴에 맞춰 정한다. readiness 실패는 Prometheus 지표가 아니라 HTTP 상태라서 규칙에 없다 — 블랙박스 프로브(blackbox exporter 등)가 `/health/ready`를 부르는 구성이 필요하다.

<a id="observability-27"></a>

### 7. 장애가 났을 때 확인하는 순서

증상에서 시작해 좁혀 간다. **위에서 아래로** 본다.

<a id="observability-28"></a>

#### 0단계 — 무엇이 죽었는가

```powershell
# 로컬 15프로세스의 readiness를 한 번에
25211,25212,25213,25214,25218,25220,25222,25224,25230,25231,25240,25242,26215,26216,26217 | ForEach-Object {
    $r = try { (Invoke-WebRequest "http://127.0.0.1:$_/health/ready" -UseBasicParsing -TimeoutSec 2).StatusCode } catch { "DOWN" }
    "$_ : $r"
}
```

`/health/ready`가 503이면 **응답 본문의 `checks`가 어느 의존성인지 바로 알려 준다.** 여기서 대부분 끝난다.

<a id="observability-29"></a>

#### 1단계 — 전체가 느린가, 한 맵만 느린가

**틱 지연**을 먼저 본다. 틱이 밀리면 그 맵 전원이 동시에 나빠지므로, "여러 명이 동시에 렉을 호소한다"는 신고는 거의 항상 여기다.

```promql
histogram_quantile(0.99, sum by (le, service) (rate(field_tick_delay_seconds_bucket[1m])))
```

- **delay만 크고 duration은 작다** → 원인이 틱 바깥이다. `field_tick_commands`가 함께 크면 틱 사이 일감 처리가 길어진 것이고, 아니면 2단계로.
- **둘 다 크다** → 로직 스레드가 감당 못 한다. `field_tick_commands`와 `field_queue_depth`를 본다.
- **둘 다 작은데 체감이 나쁘다** → 루프는 결백하다. 3단계로. **기준선에서 실제로 이 경우였다.**

<a id="observability-30"></a>

#### 2단계 — 틱 바깥: GC · ThreadPool

```promql
rate(dotnet_gc_pause_time_seconds_total[1m])      # 초당 GC 정지 시간
dotnet_thread_pool_queue_length_total             # 스레드 기아
rate(dotnet_gc_heap_total_allocated_bytes_total[1m])
```

참고값: 기준선의 32봇 부하에서 **GC 정지는 100초 동안 32ms**, ThreadPool 큐 길이는 **0**이었다. 이보다 크게 벗어나면 그때는 진짜 용의자다. Field의 로직 스레드와 DB 스레드는 ThreadPool이 아닌 전용 스레드라 ThreadPool 기아의 영향을 받지 않는다 — ThreadPool은 링크 I/O와 HTTP 처리를 맡는다.

<a id="observability-31"></a>

#### 3단계 — 어느 서버가 시간을 쓰는가

Jaeger에서 느린 요청 하나를 열어 단계별 소요 시간을 본다. **입장·맵 전이는 Gateway→Field→DBWorker 전 구간이 보인다.** 장비 변경·스킬은 3절대로 Field부터만 보인다.

트레이스가 없으면 `CorrelationId`로 로그를 잇는다:

```bash
grep -rh "8f39d406ffb34135b32e1c97c3f0b35e" */logs/*.log | sort
```

<a id="observability-32"></a>

#### 4단계 — DB인가

```promql
dbworker_database_errors_total{kind="Deadlock"}
dbworker_transaction_retries_total
dbworker_limiter_rejected_total          # 동시성 리미터가 거절 중이면 과부하
histogram_quantile(0.95, sum by (le, http_route) (rate(http_server_request_duration_seconds_bucket{service=~"db-worker.*"}[1m])))
```

`kind` 라벨이 데드락·중복키·타임아웃을 갈라 준다.

<a id="observability-33"></a>

#### 5단계 — 큐가 새는가

```promql
field_queue_depth
increase(field_queue_dropped_total[5m])    # 주인 없는 항목이 버려지는 중
increase(field_queue_rejected_total[5m])   # 큐가 꽉 차 새 항목을 거절 중
```

`dropped`가 계속 오른다면 **Gateway 하나가 사라졌는데 그 소유 항목이 남아 있다는 뜻**이다.

<a id="observability-34"></a>

#### 6단계 — NPC가 멈췄는가

```promql
npc_lease_status{status="Standby"}   # 다른 인스턴스가 lease 보유
npc_lease_status{status="Faulted"}   # 실패 후 백오프 중
```

`Faulted`가 지속되면 NPC 로그에서 `Result=` 코드를 본다. 현재 **NPCServer는 조용히 멈추지 않고 백오프하며 lease 재획득을 반복한다**(1s→2s→4s, 최대 30s).

---

<a id="observability-35"></a>

### 8. 확장 방법

**서버에 지표를 하나 더 붙이려면**: 그 서버의 `*Metrics.cs`에 계기를 추가하고, 이미 등록된 meter 이름 아래 두면 된다. `Program.cs`는 손댈 필요 없다.

**서버를 새로 만들면**: `SharedObservability`를 참조하고 `Program.cs`에 네 줄을 넣는다.

```csharp
builder.AddGameServerLogging(identity.ServiceId);
builder.AddGameServerMetrics(identity.ServiceId, MyMetrics.MeterName);
builder.AddGameServerTracing(identity.ServiceId);
builder.Services.AddHealthChecks().AddServiceCheck<MyService>("my-dep", ...);
// ...
app.UseGameServerRequestLogging();
app.MapGameServerMetrics();
app.MapGameServerHealthChecks();
```

그리고 `tools/observability/prometheus.yml`에 scrape 대상을, `tools/local/Start-Servers.ps1`에 `ReadyUrl`을 추가한다.

**추적을 새 경로로 넓히려면**: 요청-응답 경로인지 먼저 확인한다. **틱 루프 안이면 넣지 마라.**

---

<a id="observability-36"></a>

### 9. 알려진 한계와 미검증 항목

정직하게 구분한다.

<a id="observability-37"></a>

#### 실측으로 확인한 것
- (측정 시점 13프로세스 구성) 프로세스가 각자의 로그 파일에 쓰고 섞임 0건. 하나의 `CorrelationId`가 3서버 로그에 나타나는 사례 25건.
- (측정 시점 13프로세스 구성) 전부 `/metrics` 200 응답. 32봇 부하 2회 동안 틱 지연 히스토그램 정상 수집.
- `/health/live`·`/health/ready`의 판정 분리(DBWorker를 내린 채 Field만 띄워 확인).
- `traceparent`를 실어 보낸 요청이 Field와 DBWorker 로그에 같은 TraceId로 남는 것. **Field의 로직 스레드와 DB 스레드(`DbOperationProcessor`)를 건너서도 유지된다** — 큐가 실행 흐름을 끊으므로 HTTP 요청을 로직 큐에 넣을 때(`OnLoopAsync`)와 DB 요청을 DB 스레드 줄에 넣을 때 `Activity.Current`를 캡처해 건너편 스레드에서 복원한다.
- DBWorker의 리미터 거절·DB 오류 분류·재시도 카운터를 의도적으로 유발해 수치 일치 확인.
- Redis를 띄운 상태로 Gateway·Login·CharacterInfo를 포함한 전체 기동과 `Start-Servers.ps1`의 폴링 기동을 실제로 수행했다.
- drain 로그(`Field drained. Characters=8 Failed=0`, `Gateway drained. Sessions=6 Remaining=0`)와 `/internal/shutdown` 후 4.9초 내 종료.
- 게임 로그 517줄 적재, `gamelog_events_dropped_total = 0`.

<a id="observability-38"></a>

#### 확인하지 못한 것
- **Prometheus·Grafana·Jaeger를 실제로 띄우지 못했다.** 이 저장소는 Docker를 쓰지 않고, 관측 도구를 따로 설치해 띄워 보지도 않았다. 따라서 **"부하 중 Grafana에서 틱 지연 그래프를 본다"와 "Jaeger에서 느린 요청을 단계별로 본다"는 미검증으로 남는다.** PromQL 식과 대시보드 렌더링도 실행 검증되지 않았다. 다만 지표 자체는 각 프로세스의 `/metrics` 응답으로 검증돼 있으므로, 화면이 필요해지면 그때 8절의 스택을 세우면 된다.
- **드롭 지표를 실제 프로세스에서 올려 보지 않았다.** 큐 모드를 `DropWrite`에서 `Wait`로 고쳐 `TryWrite`가 가득 찬 큐에서 false를 돌려주는 것은 단위 테스트(`GameLogQueueTests`)로 확인했지만, 실제 DBWorker에 20,000줄을 보내 `gamelog_events_dropped_total`이 오르는 것까지는 다시 돌려 보지 않았다(Redis·DB를 띄우지 않았다).
- **알림 규칙·새 대시보드를 로드해 보지 않았다.** `alerts.yml`은 YAML 문법과 지표 이름만 대조했고, `gateway.json`·`dbworker-gamelog.json`은 JSON 문법만 확인했다.
- **TCP 게임 링크 구간의 상관 ID는 여전히 끊긴다.** 패킷 봉투를 바꿔야 해서 손대지 않았다. 클라이언트에게 요청 ID를 돌려주지도 않는다.
- 드라이버 DB span(MySQL/PostgreSQL 인스턴스를 띄우지 않았다).
- 일부 카운터의 실제 값(`field_queue_dropped_total` 등) — 부하 중 해당 상황이 발생하지 않아 시계열이 나타나지 않았다. 카운터는 첫 증가 전까지 노출되지 않는다.

<a id="observability-39"></a>

#### 상용 서버라면 다르게 했을 것
- **`/metrics`를 서비스 포트에 같이 싣지 않는다.** 지금은 LoginServer만 `0.0.0.0:25211`에 바인딩된 공개 서버라 `/metrics`가 외부에서도 읽힌다(요청 수·GC 수치 수준). 나머지 12개는 127.0.0.1 전용이라 무관하다. **접근 제어 쪽에서 닫을 자리**다.
- **로그를 파일이 아니라 수집기로 보낸다**(Loki·Elasticsearch 등). 15프로세스의 파일을 사람이 grep하는 것은 학습용 규모에서만 성립한다.
- **샘플링을 건다.** 지금은 계측한 경로를 100% 추적한다. 요청량이 커지면 비용이 문제가 된다.
- **대시보드를 역할별로 더 나눈다.** 지금은 Field 틱, Gateway, DBWorker·게임 로그 셋이고 Login·CharacterInfo·NPC는 없다(게임 지표가 거의 없다).

---

<a id="observability-40"></a>

### 10. 관련 문서

- [서버 아키텍처](../mmorpg-server-architecture-book.html#ch02) — 프로세스 구성과 포트

---

<a id="game-log"></a>

## 게임 로그와 BI 질의

게임 안에서 일어난 일을 **나중에 질문할 수 있는 형태로** 남긴다. 상용 게임에서 로그 DB는 게임 DB만큼
중요하다 — 정산·CS·밸런싱·어뷰징 탐지가 전부 여기에 의존한다.

**경계**: 적재와 SQL 질의까지다. BI 대시보드는 만들지 않았다.

---

<a id="game-log-2"></a>

### 1. 로그로 답할 질문을 먼저 정했다

무엇을 남길지가 아니라 **무엇을 물어볼지**부터 정했다. 그러지 않으면 로그는 "일단 다 남기고 아무것도
답하지 못하는" 상태가 된다.

| 질문 | 쓰는 사건 |
| --- | --- |
| DAU·동시접속 곡선 | `login`, `logout` |
| 세션 길이와 레벨 구간별 이탈률 | `logout`(IntA=유지 시간), `level_up` |
| 재화 인플레이션 | `currency`(IntA=변화량, IntB=잔액) |
| 아이템이 어디서 들어오고 나가나 | `item_gain`, `item_loss` (Detail=경로) |
| 스킬 밸런싱 | `skill_use` |
| 시간당 처치 수 이상치(어뷰징 후보) | `npc_kill` |
| 이 캐릭터에게 무슨 일이 있었나(CS) | 전부 |
| 이 운영 행위는 누가 했나 | `OpsAuditLog` |

---

<a id="game-log-3"></a>

### 2. 구조

```
Gateway / Field ──(GameLogClient: 메모리 큐, 1초 배치)──▶ DBWorker /internal/gamelog
                                                            │
DBWorker 내부(전투·경제·퀘스트 트랜잭션) ───────────────────┤
                                                            ▼
                                              GameLogWriter (큐 8192, 1초 · 200줄 배치)
                                                            ▼
                                                        Log DB · GameEvent
```

<a id="game-log-4"></a>

#### 2.1 Log DB를 분리한 이유

Account/Master/Game과 물리적으로 다른 DB다.

- 적재량이 게임 자료보다 훨씬 크다.
- 지워도 서비스가 멈추지 않는다(보존 기간이 다르다).
- 정산·CS·밸런싱 질의는 무겁고 오래 돈다. **그 질의가 게임 트랜잭션과 같은 자원을 다투면 안 된다.**

<a id="game-log-5"></a>

#### 2.2 표를 하나로 둔 이유

사건 종류마다 표를 나누지 않고 `GameEvent` 한 장이다.

```sql
CREATE TABLE GameEvent (
    EventId INTEGER PRIMARY KEY,
    EventType TEXT NOT NULL,          -- 'login' | 'npc_kill' | ...
    OccurredAtUnixMs INTEGER NOT NULL,
    WorldId INTEGER NOT NULL,
    AccountId INTEGER NOT NULL DEFAULT 0,
    CharacterId INTEGER NOT NULL DEFAULT 0,
    IntA INTEGER NOT NULL DEFAULT 0,  -- 뜻은 EventType 마다 다르다
    IntB INTEGER NOT NULL DEFAULT 0,
    IntC INTEGER NOT NULL DEFAULT 0,
    Detail TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IX_GameEvent_TypeTime  ON GameEvent (EventType, OccurredAtUnixMs);
CREATE INDEX IX_GameEvent_Character ON GameEvent (CharacterId, OccurredAtUnixMs);
```

사건이 하나 늘 때마다 스키마를 바꾸지 않아도 되고, BI 질의가 대부분 "기간 × 종류"로 시작하므로
인덱스도 그 모양이면 된다. **대가는 숫자 세 칸의 뜻이 종류마다 다르다는 것**이고, 그 뜻은 코드
(`SharedProtocol/GameLogDtos.cs`의 `GameEventType`)에 주석으로 붙여 두었다. 표가 넓어지고 종류가 수십
개가 되면 이 선택은 바뀌어야 한다.

<a id="game-log-6"></a>

#### 2.3 숫자 칸의 뜻

| EventType | IntA | IntB | IntC | Detail |
| --- | --- | --- | --- | --- |
| `login` | | | | |
| `logout` | 접속 유지 시간(초) | | | |
| `level_up` | 새 레벨 | | | `party`면 파티 경험치로 오른 것 |
| `item_gain` | 아이템 코드 | 수량 | | 획득 경로(`npc_drop`, `mail`, `gm_grant`). 상점·거래·퀘스트로 얻은 아이템은 아직 `item_gain`을 남기지 않는다 |
| `item_loss` | 아이템 코드 | 수량 | | 사유 |
| `currency` | 변화량(부호 있음) | 변동 뒤 잔액 | | 사유(`npc_kill`, `shop_buy`, `shop_sell`, `trade`, `quest`) |
| `npc_kill` | NPC 종류 | 경험치 | 골드 | |
| `skill_use` | 스킬 ID | | | |
| `death` | 죽인 NPC ID | | | |

---

<a id="game-log-7"></a>

### 3. 유실 정책 — 의식적으로 버린다

큐가 가득 차면 **버린다.** `Enqueue`는 절대 막히지 않는다.

- `GameLogClient`(Gateway·Field): 큐 4096, 1초마다 최대 200줄 전송. 버린 수는 `Dropped`이자 지표
  `gamelog.client.dropped`, 큐 깊이는 `gamelog.client.queue.depth`.
- `GameLogWriter`(DBWorker): 큐 8192, 1초/200줄 배치 INSERT, 지표 `gamelog.events.accepted` /
  `gamelog.events.dropped` / `gamelog.insert.failed` / `gamelog.queue.depth`.
- 두 큐 모두 `BoundedChannelFullMode.Wait` + `TryWrite`다. `DropWrite`는 가득 차도 `TryWrite`가 true를 돌려주며
  조용히 버려서 센 값이 실제와 어긋났다(20,000줄 중 9,592줄만 적재되고 `accepted`=20,003, `dropped`는 시계열 없음).

**배치 INSERT가 실패하면 버리기 전에 다시 시도한다.** `GameLogWriter`는 실패한 배치를 비우지 않고 다음 주기(1초)에 같은
줄을 다시 보내며, 3번째 실패에서야 버리고 `gamelog.events.dropped`에 더한다. `GameLogClient`도 일시 오류(연결 실패·시간 초과·5xx)에
같은 규칙을 쓰고, 거절(4xx)은 다시 보내도 같으므로 바로 버린다. 응답만 유실된 경우 같은 줄이 두 번 적재될 수 있다(최소 한 번 전달).
`EventType`(32자)·`Detail`(256자)은 넣기 전에 열 크기로 잘라, 한 줄이 같은 배치의 199줄을 함께 잃게 하지 않는다.

**한계(고치지 못한 것)**: 게임 트랜잭션 커밋과 `Enqueue` 사이, `Enqueue`와 INSERT 사이에 프로세스가 죽으면 그 줄은 사라진다
(트랜잭션 안에서 outbox 표에 쓰고 비동기로 옮기는 설계가 필요하다 — 이 저장소는 로그를 "사본"으로 보아 하지 않았다). `logout`은
Gateway가 강제 종료되면 남지 않는다. 세션 길이·DAU 질의는 `login`만 있고 짝이 되는 `logout`이 없는 세션을 "미종결"로 보아야 한다.

**로그 한 줄을 지키자고 전투를 멈추는 것이 더 나쁘다.** 대신 버린 수를 지표로 드러내므로 조용히
사라지지는 않는다. `dropped`가 0이 아니면 적재가 밀리고 있다는 신호다.

**한 줄도 잃으면 안 되는 것은 이 길로 보내지 않는다.** 재화·아이템의 실제 증감은 Game DB 트랜잭션
안에서 확정된다. 여기 남는 `currency`·`item_gain`은 그 사실의 **사본**이지 원본이 아니다. 정산을 이
표만으로 하면 안 되는 이유다.

---

<a id="game-log-8"></a>

### 4. 질의 예시

SQLite 기준이다. 시각은 Unix epoch 밀리초이므로, MySQL은 `FROM_UNIXTIME(OccurredAtUnixMs/1000)`,
PostgreSQL은 `to_timestamp(OccurredAtUnixMs/1000.0)`로 바꾼다.

<a id="game-log-9"></a>

#### 4.1 DAU

```sql
SELECT date(OccurredAtUnixMs / 1000, 'unixepoch') AS Day,
       COUNT(DISTINCT AccountId) AS Dau
FROM GameEvent
WHERE EventType = 'login'
GROUP BY Day
ORDER BY Day DESC;
```

<a id="game-log-10"></a>

#### 4.2 평균 세션 길이

```sql
SELECT date(OccurredAtUnixMs / 1000, 'unixepoch') AS Day,
       COUNT(*) AS Sessions,
       ROUND(AVG(IntA) / 60.0, 1) AS AvgMinutes
FROM GameEvent
WHERE EventType = 'logout'
GROUP BY Day ORDER BY Day DESC;
```

<a id="game-log-11"></a>

#### 4.3 레벨 구간별 이탈률

"그 레벨에 도달한 계정 중, 그 뒤로 다시 접속하지 않은 비율."

```sql
WITH Reached AS (
    SELECT CharacterId, IntA AS Level, MIN(OccurredAtUnixMs) AS AtMs
    FROM GameEvent WHERE EventType = 'level_up' GROUP BY CharacterId, IntA
)
SELECT r.Level,
       COUNT(*) AS Reached,
       SUM(CASE WHEN NOT EXISTS (
             SELECT 1 FROM GameEvent g
             WHERE g.EventType = 'login' AND g.CharacterId = r.CharacterId AND g.OccurredAtUnixMs > r.AtMs
           ) THEN 1 ELSE 0 END) AS Churned
FROM Reached r
GROUP BY r.Level ORDER BY r.Level;
```

<a id="game-log-12"></a>

#### 4.4 재화 인플레이션 (하루 순증)

```sql
SELECT date(OccurredAtUnixMs / 1000, 'unixepoch') AS Day,
       SUM(CASE WHEN IntA > 0 THEN IntA ELSE 0 END) AS Faucet,
       SUM(CASE WHEN IntA < 0 THEN -IntA ELSE 0 END) AS Sink,
       SUM(IntA) AS Net
FROM GameEvent
WHERE EventType = 'currency'
GROUP BY Day ORDER BY Day DESC;
```

`Detail`로 나누면 어디서 돈이 생기고 어디로 빠지는지가 보인다.

```sql
SELECT Detail, SUM(IntA) AS Net, COUNT(*) AS Rows
FROM GameEvent WHERE EventType = 'currency'
GROUP BY Detail ORDER BY ABS(SUM(IntA)) DESC;
```

<a id="game-log-13"></a>

#### 4.5 스킬별 사용 빈도 (밸런싱)

```sql
SELECT IntA AS SkillId, COUNT(*) AS Uses,
       COUNT(DISTINCT CharacterId) AS Users
FROM GameEvent
WHERE EventType = 'skill_use' AND OccurredAtUnixMs >= ?
GROUP BY IntA ORDER BY Uses DESC;
```

쓰이지 않는 스킬은 여기서 0으로 나오지 않는다 — **아예 줄이 없다.** `Skill` 표와 LEFT JOIN 해야
"아무도 안 쓰는 스킬"이 보인다. 그것이 대개 더 중요한 정보다.

<a id="game-log-14"></a>

#### 4.6 시간당 처치 수 이상치 (어뷰징 후보)

```sql
SELECT CharacterId,
       COUNT(*) AS Kills,
       COUNT(*) * 3600000.0 / (MAX(OccurredAtUnixMs) - MIN(OccurredAtUnixMs) + 1) AS KillsPerHour
FROM GameEvent
WHERE EventType = 'npc_kill' AND OccurredAtUnixMs >= ?
GROUP BY CharacterId
HAVING COUNT(*) >= 50
ORDER BY KillsPerHour DESC LIMIT 20;
```

이 결과는 **판정이 아니라 후보 목록**이다. 확정은 S05의 이상 탐지와 GM 확인을 거친다.

<a id="game-log-15"></a>

#### 4.7 아이템 유입 경로

```sql
SELECT IntA AS ItemCode, Detail AS Source, SUM(IntB) AS Quantity
FROM GameEvent WHERE EventType = 'item_gain'
GROUP BY IntA, Detail ORDER BY Quantity DESC LIMIT 30;
```

`gm_grant` 경로가 다른 경로에 비해 크면 그것부터 확인한다.

<a id="game-log-16"></a>

#### 4.8 CS 문의 대응 — 한 캐릭터의 최근 이력

```sql
SELECT OccurredAtUnixMs, EventType, IntA, IntB, IntC, Detail
FROM GameEvent
WHERE CharacterId = ?
ORDER BY OccurredAtUnixMs DESC LIMIT 200;
```

`IX_GameEvent_Character` 인덱스가 이 질의를 위해 있다.

<a id="game-log-17"></a>

#### 4.9 운영 감사 로그

`OpsAuditLog`는 같은 Log DB의 별도 표다. 보존 정책이 다르므로 표를 나눴다.

```sql
-- 이 캐릭터에게 운영이 무엇을 했나
SELECT OccurredAtUnixMs, Actor, Action, Reason, Detail, Result
FROM OpsAuditLog WHERE TargetCharacterId = ? ORDER BY OccurredAtUnixMs DESC;

-- 실패한 운영 명령만 (왜 안 됐냐는 문의의 출발점)
SELECT OccurredAtUnixMs, Actor, Action, Detail, Result
FROM OpsAuditLog WHERE Result <> 'Ok' ORDER BY OccurredAtUnixMs DESC LIMIT 50;
```

---

<a id="game-log-18"></a>

### 5. 검증한 것

봇 부하와 수동 시나리오를 섞어 돌린 뒤 Log DB를 직접 조회했다(개발 머신 SQLite, 아래는 한 번의 관측값이다).

| 항목 | 결과 |
| --- | --- |
| 적재된 줄 | `GameEvent` **517줄**, 7종(`login`/`logout`/`level_up`/`item_gain`/`currency`/`npc_kill`/`skill_use`) |
| 감사 로그 | `OpsAuditLog` **15줄**, 성공·실패 모두 기록 |
| 유실 | `gamelog.events.dropped` **0** |
| 게임 루프 영향 | 적재 실패를 주입해도 전투·저장이 계속됨 |

---

<a id="game-log-19"></a>

### 6. 알려진 한계

- **보존 정책이 없다.** 오래된 줄을 지우거나 파티션을 옮기는 절차가 없다. 실제로는 `OccurredAtUnixMs`
  기준 파티셔닝 + 월 단위 아카이브가 필요하다.
- **적재가 DBWorker에 붙어 있다.** 상용 규모에서는 Kafka 같은 버스로 빼고 DB 적재를 소비자로 두는 편이
  맞다. 지금은 서버 수가 적어 그 복잡도를 살 이유가 없다.
- **집계 테이블이 없다.** 모든 질의가 원본 표를 훑는다. DAU처럼 매일 보는 값은 일 배치로 미리
  집계해야 하지만, 그것은 BI 영역이라 경계 밖으로 두었다.
- **개인 정보는 넣지 않는다.** `Detail`은 사람이 읽을 짧은 덧말이고, 토큰·비밀번호·IP는 담지 않는다.

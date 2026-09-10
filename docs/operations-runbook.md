# 운영 런북 — 배포·종료·백업·복구·라이브 대응

이 문서는 **손이 기억하지 못할 때 그대로 따라 하는 절차서**다. 설명이 아니라 순서가 목적이므로, 각 절은
"언제 하는가 → 무슨 명령 → 무엇을 보고 성공을 판정하는가" 순서로 되어 있다.

- 대상 태스크: O01(정상 종료·drain), O02(배포), O03(마이그레이션), O04(백업·복구), O05(라이브 운영)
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

**컨테이너는 별도다.** `docker/` 아래에 `Dockerfile`·`docker-compose.yml`이 있지만 **이 저장소에서는
작성만 하고 실행 검증을 하지 않았다.** 5.4절에 그 경계를 적었다.

---

## 2. 배포

### 2.1 산출물 만들기

```powershell
cd tools\deploy
.\Publish-Servers.ps1                 # 단위 테스트 통과 후 publish
.\Publish-Servers.ps1 -SkipTests      # 급할 때(권장하지 않음)
```

- 서버 6종 + `database-migrator`가 `artifacts/publish/<서비스>/`로 나온다.
- 단위 테스트가 실패하면 **아무것도 publish 하지 않는다.** 반쯤 만들어진 산출물이 배포 디렉터리에
  남는 것이 가장 나쁘다.
- 마이그레이터를 함께 담는 이유는 배포 절차의 **첫 단계가 스키마 적용**이기 때문이다. 서버 산출물만
  옮겨 놓고 마이그레이션 도구를 개발 머신에서 돌리면, 두 벌의 버전이 어긋나는 순간을 만들 수 있다.

### 2.2 배포 머신에 필요한 환경변수

`Start-Deployment.ps1`은 `${VAR}`를 배포 머신의 환경변수로 치환하고, **값이 없으면 배포를 멈춘다.**
빈 내부 키로 뜬 서버가 뜨지 않은 서버보다 위험하다.

| 변수 | 뜻 |
| --- | --- |
| `MMORPG_INTERNAL_KEY` | 서버 간 내부 HTTP 호출의 공유 키 |
| `MMORPG_OPS_KEY` | 운영 API(`/ops/*`)의 키 |
| `MMORPG_REDIS` | Redis 접속 문자열 |
| `MMORPG_DATA_DIR` | SQLite 데이터 디렉터리(관계형 provider가 Sqlite일 때) |

비밀 값은 `deployment.json`에도, 생성된 SQL에도, 로그에도 넣지 않는다.

### 2.3 스키마 적용 (서버보다 먼저)

```powershell
.\Invoke-Migrations.ps1 -Provider Sqlite -DataDirectory C:\mmorpg\data
.\Invoke-Migrations.ps1 -Provider MySql -ConnectionPrefix "Server=db;User ID=svc;Password=$env:DB_PW;" -Status
```

- `-Status`는 적용하지 않고 현재 위치만 본다. **배포 전에 항상 먼저 본다.**
- 논리 DB 4벌(account / master / game / log)이 각각 자기 사다리를 갖는다. 자세한 것은 4절.
- 스키마가 뒤처진 채로 서버가 뜨면 첫 요청에서 알 수 없는 SQL 오류가 난다. 순서가 반대가 되지 않게
  `Start-Deployment.ps1`은 마이그레이션을 하지 않는다 — 사람이 명시적으로 먼저 돌린다.

### 2.4 기동

```powershell
.\Start-Deployment.ps1
```

- `deployment.json`의 `Processes` 순서대로 띄우고, 각 프로세스의 `ReadyUrl`이 200이 될 때까지 기다린다
  (기본 60초, `-ReadyTimeoutSeconds`로 조정).
- 뜬 프로세스의 PID는 `artifacts/publish/deployment-pids.json`에 남는다. 이 파일이 이미 있으면 기동을
  거부한다 — 같은 배포를 두 번 띄우는 것이 유령 프로세스의 가장 흔한 원인이다.
- 로그는 `artifacts/logs/<프로세스>.log`.

**성공 판정**: 모든 프로세스의 `/health/ready`가 200이고 `deployment-pids.json`에 `deployment.json` 의
`Processes` 수만큼(현재 9줄) 있다. 채널을 늘리거나 줄이면 이 수도 함께 바뀐다(X01).

### 2.5 정상 종료 (drain) — O01

```powershell
.\Stop-Deployment.ps1                        # drain 후 종료 (기본 60초 대기)
.\Stop-Deployment.ps1 -Force                 # 기다리지 않고 죽인다 (장애 시에만)
```

**순서가 전부다.** `gateway → field → 나머지` 순으로 내린다. Gateway를 먼저 내려야 Field가 저장하는
동안 새 입장이 들어오지 않는다.

`ShutdownUrl`이 있는 프로세스(Gateway·Field)는 `/internal/shutdown` 을 받고 다음 순서로 움직인다.

1. **readiness를 먼저 false로 바꾼다.** 앞단(로드밸런서·오케스트레이터)이 이 프로세스를 후보에서
   빼는 데 시간이 걸리므로, 마무리를 시작하기 전에 유예(`readinessGrace`)를 준다.
2. 신규 입장·전이를 거절한다. Field는 `join`·`transfer` 를 이 시점부터 거부한다.
3. 접속자를 저장하고 내보낸다. Field는 플레이어마다 `LeaveAsync`(저장 + lease 반납)를 하고, 실패한
   수를 따로 센다. Gateway는 세션에 안내를 보내고 남은 퇴장 처리를 기다린다.
4. 호스트를 종료한다.

drain 서비스는 **`IHostedService` 중 가장 마지막에 등록**되어 있다. .NET 호스트는 역순으로 멈추므로
가장 먼저 멈추게 되고, 그래야 게임 루프가 아직 살아 있는 동안 저장을 끝낼 수 있다.

**성공 판정**(로그):

```
Field drained. Characters=8 Failed=0
Gateway drained. Sessions=6 Remaining=0
```

`Failed`가 0이 아니면 그 캐릭터의 진행이 유실됐다는 뜻이다. 조용히 지나가지 않는다.

### 2.6 롤백

이 프로젝트의 롤백은 **산출물 롤백 + 스키마 롤백**이 짝이다.

1. `Stop-Deployment.ps1` 으로 내린다.
2. 이전 `artifacts/publish` 사본으로 되돌린다(배포는 디렉터리 복사이므로 되돌리기도 복사다).
3. 스키마를 되돌려야 한다면 마이그레이터의 `down`을 쓴다(4.3절). **스키마 롤백은 자료를 지울 수
   있으므로 백업 확인이 선행이다.**
4. `Invoke-Migrations.ps1 -Status`로 위치를 확인하고 다시 띄운다.

> 스키마를 되돌리는 것보다 **앞으로만 가는 마이그레이션**(하위 호환 컬럼 추가 → 배포 → 다음 배포에서
> 제거)이 상용에서는 훨씬 안전하다. 이 저장소는 학습용이라 down을 전부 갖췄지만, 실제 서비스에서
> down을 돌리는 상황은 배포 직후 되돌리기뿐이라고 봐야 한다.

---

## 3. 마이그레이션 (O03)

### 3.1 구조

```
database/migrations/<provider>/<database>/NNNN_<이름>.sql        # 적용
database/migrations/<provider>/<database>/down/NNNN_<이름>.sql   # 되돌리기
```

- provider: `sqlite` / `mysql` / `postgresql` — **세 벌 모두 같은 번호·같은 이름**을 갖는다.
- database: `account`(3) / `master`(6) / `game`(7) / `log`(1) — 논리 DB마다 사다리가 따로다. 게임 DB가
  월드 수만큼 있어도 사다리는 하나다.
- 적용 이력은 각 DB 안의 `SchemaMigration(MigrationId, Checksum, AppliedAtUnixMs)`에 남는다.

### 3.2 체크섬

적용할 때 파일의 SHA-256을 함께 저장한다. 이미 적용된 파일이 나중에 수정되면 다음 실행에서 즉시
막힌다. **"내 개발 DB에서는 되는데"의 절반은 이미 적용된 마이그레이션을 손으로 고쳐서 생긴다.**
줄바꿈은 정규화해서 계산하므로 CRLF/LF 차이로는 깨지지 않는다.

### 3.3 명령

```powershell
# 상태 보기
dotnet DatabaseMigrator.dll --status --provider Sqlite --data-directory C:\mmorpg\data

# 최신까지 적용
dotnet DatabaseMigrator.dll --up --provider Sqlite --data-directory C:\mmorpg\data

# 특정 번호까지만 되돌리기(그 번호는 남는다)
dotnet DatabaseMigrator.dll --down --provider Sqlite --data-directory C:\mmorpg\data --database game --target 5
```

배포 머신에서는 `tools/deploy/Invoke-Migrations.ps1` 이 이 도구를 감싼다.

> **DbUp/FluentMigrator를 쓰지 않은 이유.** 로드맵의 O03 항목은 둘 중 하나를 제안했지만 쓰지 않았다.
> DbUp에는 롤백이 없어서 down 사다리를 별도 저널로 다시 만들어야 했고, FluentMigrator는 C# 마이그레이션을
> 전제해 `database/migrations/*.sql`이라는 기존 자산과 3-provider 분리 규칙을 버려야 했다. 이미 있는
> `SharedPersistence`의 dialect 추상화 위에 200줄짜리 러너를 얹는 쪽이 더 적은 코드였다.

---

## 4. 백업과 복구 (O04)

### 4.1 백업

```powershell
cd tools\ops
.\Backup-Database.ps1 -Provider Sqlite -DataDirectory ..\..\.local-data\sqlite
.\Backup-Database.ps1 -Provider MySql -DatabaseHost 127.0.0.1 -Port 3306 -User root
.\Backup-Database.ps1 -Provider PostgreSql -PostgreSqlBin "C:\Program Files\PostgreSQL\17\bin"
```

`.local-data/backups/<yyyyMMdd-HHmmss>/` 아래에 파일과 `manifest.json`(provider·파일·바이트·소요초)이
함께 남는다. 복구는 이 매니페스트를 읽는다 — 백업과 복구가 같은 형식을 공유해야 "어떤 백업인지"를
사람이 기억하지 않아도 된다.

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

### 4.3 특정 시점 복구(PITR)

이 저장소에 자동화된 PITR 스크립트는 없다. 있는 것은 **출발점**이다.

- MySQL: 덤프 헤더의 `CHANGE MASTER TO MASTER_LOG_FILE/POS` 주석이 그 시점의 binlog 위치다. 복구는
  `덤프 적용 → mysqlbinlog --start-position=<위치> --stop-datetime=<사고 직전> | mysql` 순서다.
- PostgreSQL: `pg_dump`는 논리 백업이라 PITR을 못 한다. 실제로 하려면 `archive_mode=on` + base backup이
  필요하다. **이 저장소는 거기까지 하지 않았다.**

경계를 분명히 해 두는 이유는, "백업이 있다"와 "그 시점으로 돌아갈 수 있다"가 다르기 때문이다.

### 4.4 복구 훈련 — 실제 수행 기록

```powershell
tools\local\Stop-Servers.ps1          # 훈련은 서버가 떠 있으면 시작을 거부한다
tools\ops\Invoke-RecoveryDrill.ps1
```

훈련 스크립트는 **진짜로 DB를 손상시키고**(행을 지운다) 되돌린 뒤 행 수로 판정한다. 훈련하지 않은
복구 절차는 절차가 아니다.

**측정 기록 (2026-09-10, 개발 머신 Windows 11 / SQLite 5벌, 총 1.4 MB 규모):**

| 단계 | 소요 | 비고 |
| --- | --- | --- |
| 백업 | **1.13초** | account/master/game-world-1/game-world-2/log 5벌 `VACUUM INTO` |
| 손상 | — | `Account`·`Item`·`Character` 표의 행을 지움 |
| 복구 | **0.16초** | 파일 교체 + WAL 제거 |
| 검증 | — | 3개 표의 행 수가 백업 시점과 **일치** |

이 규모에서 RTO는 사실상 "서버를 내리고 올리는 시간"이 지배한다. 상용 규모(수십 GB)에서는 복구가
지배적이 되고, 그때는 이 표의 숫자가 아니라 **덤프 크기 대비 복구 속도**를 다시 재야 한다.

---

## 5. 라이브 운영 (O05)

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

**모든 호출은 성공이든 실패든 `OpsAuditLog`에 한 줄을 남긴다.** "왜 안 됐냐"는 문의에 답하려면
성공만큼 실패가 중요하다.

명령은 Redis Pub/Sub 채널 `mmorpg:ops`로 나가고 모든 Gateway가 구독한다. 응답의 `receivers`는 그
명령을 받은 Gateway 수다 — 0이면 명령이 아무에게도 닿지 않았다는 뜻이므로 그것만으로 이상 신호다.

### 5.2 점검 절차

```powershell
$h = @{ "X-Ops-Key" = $env:MMORPG_OPS_KEY; "X-Ops-Actor" = "hb.choi" }   # 행위자 헤더가 없으면 401
# 1) 10분 전 공지
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:25211/ops/notice -Headers $h `
  -ContentType application/json -Body '{"worldId":1,"message":"10분 뒤 점검을 시작합니다."}'
# 2) 점검 켜기 (개발자 계정은 화이트리스트로 통과)
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:25211/ops/maintenance -Headers $h `
  -ContentType application/json -Body '{"enabled":true,"message":"점검 중입니다.","allowedAccountIds":[1],"reason":"정기 점검"}'
# 3) 접속자가 빠진 뒤 정상 종료
tools\deploy\Stop-Deployment.ps1
```

점검을 켜면 자동으로 공지가 한 번 더 나간다. **알리지 않고 끊으면 장애와 구분되지 않는다.**

점검 상태는 로그인 경로에서 1초 캐시로 읽는다. 로그인 시도마다 Redis를 두 번 더 읽는 것이
부하 시험에서 눈에 띄었기 때문이다. 점검을 켠 뒤 최대 1초 동안은 로그인이 통과할 수 있다 —
공지·유예가 있는 절차에서는 문제가 되지 않는 값으로 골랐다.

### 5.3 GM 아이템 지급의 멱등성

`/ops/item`은 `requestId`(GUID "N" 형식)를 요구한다. 같은 `requestId`로 두 번 요청해도 한 번만
지급된다(`OperationReceipt`). 운영 도구에서 응답이 늦어 재시도하는 일은 반드시 생기고, 그때 아이템이
두 개 들어가면 그것이 사고다.

지급에 성공하면 `mmorpg:ops`로 `Refresh` 명령이 함께 나간다. Field가 인벤토리 사본을 들고 있으므로,
이것이 없으면 **재접속 전까지 지급된 아이템이 보이지 않는다.** (실제로 그렇게 동작해서 고쳤다.)

### 5.4 컨테이너 — 쓰지 않기로 했다

`docker/` 아래 `Dockerfile`·`docker-compose.yml`·`mysql-init.sql`·`prometheus.yml`·`.env.sample`이 있다.
`PROJECT` 빌드 인자 하나로 서버 6종을 같은 방식으로 굽는다.

**이 저장소에서는 빌드도 실행도 하지 않았다.** 그래서 다음이 미확인이다.

- 이미지 빌드 성공 여부, 레이어 크기
- compose로 Redis·MySQL·Prometheus·Grafana가 함께 뜨는지
- `stop_grace_period` 가 실제 drain 시간에 충분한지
- 컨테이너 안에서 `data/maps`·`data/master` 경로 탐색이 맞는지

compose 파일이 둘인 것은 의도한 것이다. `tools/observability/docker-compose.yml` 은 **관측 스택만**(Prometheus·Grafana·Jaeger) 띄우는 M02 산물이고, `docker/docker-compose.yml` 은 서버 6종·Redis·MySQL·마이그레이터까지 담은 **전체 스택**이다. 관측만 보고 싶으면 앞의 것을 쓴다.

비-Docker 배포 경로(`tools/deploy/*`)는 위 2절대로 **실제로 수행해 검증했다.** 그리고 이 저장소의
배포 경로는 그것 하나로 정했다 — 컨테이너는 검증 대상이 아니다([상용과의 차이](production-gap.md) 1.5).
그래서 위 파일들은 **앞으로도 미검증인 참고 자료**로 남는다. 컨테이너가 필요해지면 출발점으로 쓰되,
검증되지 않은 상태라는 것을 전제로 다뤄야 한다.

---

## 6. 장애 대응

### 6.1 확인 순서

무슨 장애든 이 순서로 좁힌다. 자세한 계기 이름은 `docs/observability.md`에 있다.

1. `/health/live` — 프로세스가 살아 있는가. 죽었으면 로그 마지막 줄부터 본다.
2. `/health/ready` — 살아 있지만 일을 받지 못하는가. drain 중이거나 의존 대상이 끊긴 것이다.
3. `/metrics` — 틱 지연, 큐 길이, 드롭 수.
4. 로그의 `TraceId` — 한 요청이 Gateway→Field→DBWorker 를 건너 어디서 멈췄는지.

### 6.2 증상별 조치

| 증상 | 먼저 볼 곳 | 조치 |
| --- | --- | --- |
| 로그인만 실패 | LoginServer 로그, Redis 연결 | Redis 상태 확인. 세션·잠금·점검 상태가 전부 Redis에 있다 |
| 접속은 되는데 필드에 못 들어감 | Field `/health/ready` | drain 중이거나 lease 미획득. Field 로그의 `Owner` 줄 |
| 특정 월드만 조용함 | Gateway 로그, `mmorpg:*` 구독 | Gateway 재기동. Pub/Sub 구독이 끊기면 채팅·파티·공지가 함께 죽는다 |
| 진행이 되돌아감 | DBWorker 로그, `Failed=` | drain 실패 또는 DBWorker 큐 적체. `GameLogClient.Dropped`도 함께 본다 |
| 아이템이 두 번 들어감 | `OperationReceipt` | 멱등 키가 빠진 경로다. 그 경로를 고치기 전까지 해당 운영 명령 중단 |
| 로그가 비어 있음 | `Dropped` 카운터 | 적재가 밀리는 중. **로그를 지키자고 게임을 멈추지 않는다**는 정책이라 버린다 |

### 6.3 Redis가 멈췄을 때

Redis는 이 시스템의 단일 실패 지점이다. 세션·입장 ticket·점검 상태·파티·랭킹·접속 색인·서버 간
메시지 버스가 전부 여기 있다.

- 증상: 로그인 실패, 파티 초대가 항상 `TargetOffline`, 공지가 아무에게도 안 감.
- 개발 환경에서 멈춘 Redis를 되살릴 때는 영속화를 끈 채로 띄우는 편이 빠르다:
  `redis-server --save "" --appendonly no`.
- 되살아난 뒤 **접속 색인(`online-nick:*`)은 자동 복구된다** — Gateway가 세션 활성화 시점에 다시
  쓴다. 파티 상태는 복구되지 않는다(설계상 순간 상태).

---

## 7. 게임 로그로 답하기 (O06)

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

## 8. 실제로 수행한 기록

| 항목 | 결과 | 언제 |
| --- | --- | --- |
| 비-Docker 배포 전 과정 (publish → 마이그레이션 → 기동 → drain 종료) | 성공 | 2026-09-10 |
| Field drain | `Characters=8 Failed=0` | 2026-09-10 |
| Gateway drain | `Sessions=6 Remaining=0`, 종료까지 4.9초 | 2026-09-10 |
| 마이그레이션 up → down → 재up | SQLite·MySQL·PostgreSQL 3종 모두 성공 | 2026-09-10 |
| 복구 훈련 | 백업 1.13초 / 복구 0.16초 / 행 수 일치 | 2026-09-10 |
| 운영 API 10종 | 전부 200 + 감사 로그 15줄 | 2026-09-10 |
| 게임 로그 적재 | 7종 517줄 | 2026-09-10 |
| 컨테이너 | **검증하지 않음**(쓰지 않기로 함, 5.4) | — |

---

## 9. 알려진 한계

- **오케스트레이터가 없다.** 죽은 프로세스를 다시 띄우는 것은 사람이 한다. `deployment-pids.json`은
  기록일 뿐 감시자가 아니다.
- **무중단 배포가 아니다.** Gateway를 내리면 접속이 끊긴다. 무중단을 하려면 Gateway를 두 벌 이상 두고
  앞단에서 빼는 절차가 필요하고, 그건 X02(서비스 디스커버리)의 영역이다.
- **PITR은 MySQL만 출발점이 있다.** 4.3절 참고.
- **점검 화이트리스트는 계정 ID 목록이다.** 역할(GM/QA) 개념이 없다.
- **컨테이너 경로는 검증되지 않았다.** 5.4절 참고.

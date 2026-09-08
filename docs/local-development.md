# 로컬 데이터베이스 개발과 운영 전환

개발 기본 provider는 SQLite이며 Account·Master·월드별 Game DB를 저장소의 `.local-data/sqlite` 아래에 둔다. 스키마와 fixture는 서버 시작의 부수효과로 만들지 않고 다음 명령으로 명시적으로 적용한다.

```powershell
./tools/local/Initialize-Development.ps1
```

생성 대상은 `account.db`, `master.db`, `game-world-1.db`, `game-world-2.db`다. 같은 명령을 다시 실행하면 `SchemaVersion`과 기준 자료를 확인하고 사용자 계정·캐릭터를 보존한다. 다른 검증과 충돌하지 않게 하려면 `-DataDirectory`에 `.local-data` 아래의 별도 경로를 전달한다.

## 세 provider 계약 검증

```powershell
./tools/local/Invoke-DB03Checks.ps1
```

이 도구는 로컬 전용 MySQL과 PostgreSQL 프로세스를 각각 `127.0.0.1:33307`, `127.0.0.1:55432`에서 시작한다. `db03_account`, `db03_master`, `db03_game1`, `db03_game2`라는 격리된 검증 DB만 초기화하고 종료 시 두 프로세스를 정리한다. MySQL 기본 위치는 `C:\Program Files\MySQL\MySQL Server 8.0`이며, PostgreSQL은 `.local-data/postgresql-*/pgsql/bin`을 찾거나 `-PostgreSqlBin`으로 지정한다. Redis는 `127.0.0.1:6379`에 별도로 실행되어 있어야 한다.

검사는 SQLite·MySQL·PostgreSQL에서 다음 공통 계약을 실행한다.

- 잘못된 provider·누락 연결·SQLite 경로 이탈을 거절한다.
- Account·Master·월드별 Game 스키마와 Unicode·대소문자·제약 조건을 확인한다.
- 병렬 자동 ID, 트랜잭션 rollback, FK, 월드 격리를 확인한다.
- writer 경쟁·epoch 교체·오래된 저장/해제 거절을 확인한다.
- 동일 `RequestId` 동시 재전송과 다른 payload 충돌을 확인한다.
- 장비 소유권·슬롯·레벨·version, `CommandId` 멱등성과 체형·직업별 기본 장비를 확인한다.
- SQLite는 기존 Game 스키마 1에서 체형·직업·다섯 장비 슬롯을 보존 migration하는 경로도 확인한다.
- NPC owner 경쟁과 batch rollback, 스키마 재적용의 데이터 보존을 확인한다.
- 관계형 provider와 무관하게 Redis가 별도 의존성으로 동작하는지 확인한다.

2026-09-07 23:10:57 KST에 SQLite, MySQL 8.0.42, PostgreSQL 18.6에서 이 계약이 모두 통과했다.

## 운영 provider 전환

운영 전환은 대상 DB 준비 → `database/schema/<provider>`와 필요한 migration 적용 → DB03 계약 검증 → 서버 전체 종료 → LoginServer와 월드별 DBWorker의 provider·연결 문자열 변경 → 전체 서버 시작·종단 검증 순서로 수행한다. 실행 중인 연결을 다른 엔진으로 바꾸는 hot switch는 지원하지 않는다.

SQLite 개발 데이터를 MySQL이나 PostgreSQL로 자동 이전하지 않는다. 기존 운영 데이터 이전은 ID, FK, 계정 hash/salt, Unicode collation, boolean 제약, identity 다음 값을 검증하는 별도 작업으로 수행한다. 비밀번호와 내부 키는 저장소에 기록하지 않는다.

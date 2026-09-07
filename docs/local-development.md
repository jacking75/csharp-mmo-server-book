# 로컬 개발 데이터 초기화

SQLite 개발 데이터는 명시적으로만 초기화한다. 서버 시작 시 스키마나 fixture를 자동 적용하지 않는다.

```powershell
./tools/local/Initialize-Development.ps1
```

기본 대상은 저장소의 `.local-data/sqlite`이며 Account·Master·월드 1·월드 2 Game DB 파일을 만든다. 같은 명령을 재실행하면 SchemaVersion과 fixture를 확인하고 사용자 계정·캐릭터를 삭제하거나 덮어쓰지 않는다.

MySQL과 PostgreSQL은 해당 provider의 `database/schema/`과 `database/migrations/`을 운영 전용 빈 대상 DB에 명시적으로 적용한다. 기존 운영 DB의 DDL, fixture, 데이터 이전은 DB03 검증과 별도 이전 작업 전에는 실행하지 않는다.

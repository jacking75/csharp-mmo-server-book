# 로컬 다중 서버 실행

로컬 전체 구성은 .NET 10, 초기화된 SQLite DB, `127.0.0.1:6379` Redis를 사용한다. 내부 키는 저장소나 설정 파일에 넣지 않고 현재 PowerShell 프로세스에만 설정한다.

## 전체 검사

```powershell
./tools/local/Run-Checks.ps1
```

이 명령은 restore 후 SharedProtocol·SharedWorld·SharedPersistence, 6종 서버, TestClient, DatabaseSetup, ImplementationChecks, EndToEndChecks를 빌드하고 SQLite 구현 회귀 검사를 실행한다. CI가 아닌 개발자 로컬 검증 도구다.

## 서버 시작과 종료

```powershell
$env:MMORPG_INTERNAL_KEY = "로컬 전용 임의 키"
./tools/local/Start-Servers.ps1
./tools/local/Stop-Servers.ps1
```

Start 도구는 SQLite를 명시적으로 초기화한 뒤 다음 13개 프로세스를 숨김 창으로 시작한다.

- 공용 LoginServer 1개와 CharacterInfoServer 1개를 시작한다.
- 월드 1·2 DBWorkerServer와 NPCServer를 각각 1개씩 시작한다.
- 월드 1·2의 Map1·Map2 FieldServer를 각각 시작한다.
- 월드 1 GatewayServer A/B와 월드 2 GatewayServer A를 시작한다.

시작한 PID, `dotnet` 실행 파일, DLL 경로만 `.local-data/server-pids.json`에 기록한다. Stop 도구는 PID의 실행 파일과 명령행 DLL이 모두 일치할 때만 종료하며 다른 `dotnet` 프로세스나 포트 소유자를 일괄 종료하지 않는다. 특정 장애 주입에는 `-Name`으로 기록된 프로세스 하나만 종료할 수 있다.

기본 SQLite 대신 격리 경로를 사용하려면 `Start-Servers.ps1 -DataDirectory <경로>`를 전달한다. 대상은 프로젝트의 `.local-data` 아래 경로를 권장한다.

## 종단 및 장애 검증

```powershell
./tools/local/Invoke-EndToEndChecks.ps1
./tools/local/Invoke-T26Checks.ps1
./tools/local/Invoke-DB03Checks.ps1
```

`Invoke-EndToEndChecks.ps1`은 13개 프로세스를 시작해 계정·월드별 캐릭터 CRUD, 체형·직업 보존, 일회용 ticket, 다중 Gateway 입장, Field 권위 이동, 서버 장비 조회·변경, 두 클라이언트 외형 전파, 장비 재접속 복원, NPC snapshot, Map1→Map2 이동·저장·재입장, 정상 퇴장을 확인한 뒤 종료한다.

`Invoke-T26Checks.ps1`은 매번 새 SQLite 경로를 사용한다. 기준 종단 흐름 뒤 월드 1 Field 링크와 Gateway를 각각 강제 종료하고, 월드 2 무영향·세션 단절·임대 만료·전체 재기동·NPC 및 Map2 복구를 확인한다. 모든 서버를 끈 뒤 격리된 세이브 경로에서 TestClient의 ClientOnly 설정, Win32 IME 창 연결, 세이브와 장비 왕복을 검사한다.

`Invoke-DB03Checks.ps1`의 DB 준비와 운영 전환 절차는 [로컬 DB 안내](local-development.md)를 따른다. 세 검증 도구는 실패하더라도 자신이 기록한 서버와 격리 DB 프로세스를 `finally`에서 정리한다.

2026-09-07 23:10:57 KST에 전체 빌드와 구현 검사, SQLite·Redis 13프로세스 종단 및 T26 장애·재시작 검사, MySQL·PostgreSQL 계약 검사가 모두 통과했다.

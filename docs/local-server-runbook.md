# 로컬 다중 서버 실행

로컬 실행은 SQLite 개발 DB와 `127.0.0.1:6379` Redis를 사용한다. 내부 키는 저장소나 설정 파일에 넣지 않으며, 현재 PowerShell 프로세스에만 설정한다.

```powershell
$env:MMORPG_INTERNAL_KEY = "개발 환경 전용 키"
./tools/local/Start-Servers.ps1
```

`Start-Servers.ps1`는 SQLite 개발 DB를 초기화한 뒤 Login, CharacterInfo, 월드별 DBWorker·Gateway·NPC, 월드별 Map1·Map2 Field 프로세스를 숨김 창으로 시작한다. 월드 1은 Gateway A/B를 포트 32451/32452로 함께 시작한다. 시작한 프로세스의 PID와 프로젝트 경로만 `.local-data/server-pids.json`에 기록한다.

```powershell
./tools/local/Stop-Servers.ps1
```

Stop 도구는 기록한 PID의 실행 파일과 프로젝트 인수를 다시 확인한 경우에만 종료한다. 다른 `dotnet` 프로세스나 포트를 일괄 종료하지 않는다.

빌드와 정적 회귀 검사는 다음 명령으로 별도 실행한다.

```powershell
./tools/local/Run-Checks.ps1
```

이 도구는 CI가 아니라 개발자 로컬 검증용이다. 실제 종단 검증에는 Redis와 MySQL·PostgreSQL 대상 DB가 모두 필요하며, DB provider를 바꿀 때는 기존 SQLite 데이터를 자동 이전하지 않는다.

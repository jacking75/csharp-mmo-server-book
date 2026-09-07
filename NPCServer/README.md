# NPCServer

NPCServer는 월드별 NPC 시뮬레이션을 담당한다. DBWorker에서 월드 owner 임대를 하나만 획득한 프로세스가 기준 배치와 저장 상태를 로드하고, 100ms 순찰 틱으로 이동한다. 5초마다 상태를 저장하고 200ms마다 담당 Field에 snapshot을 전송한다.

임대 갱신이나 저장이 실패하면 순찰과 snapshot을 중단한다. 정상 종료 시 마지막 저장 뒤 현재 epoch의 임대를 해제한다. 강제 종료 뒤에는 임대가 만료된 다음 새 프로세스가 저장 위치·순찰 목표를 복구한다. NPCServer는 Game DB에 직접 연결하지 않는다.

## 설정

`NPC:WorldId`, `DbWorkerUrl`, `FieldRoutes`를 설정한다. `NPC:InternalKey`는 환경변수로 주입한다. `ServiceIdentity`의 world는 `NPC:WorldId`와 같아야 하며 Field route의 MapId는 중복될 수 없다.

## 단독 빌드·실행

```powershell
dotnet build NPCServer/NPCServer.csproj
dotnet run --project NPCServer/NPCServer.csproj
```

같은 월드 DBWorker와 대상 FieldServer가 먼저 실행되어야 한다. 전체 구성은 [로컬 서버 실행 안내](../docs/local-server-runbook.md)를 따른다.

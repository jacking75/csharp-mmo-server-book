# FieldServer

FieldServer는 맵 단위 서버 권위 시뮬레이션을 담당한다. Gateway의 내부 입장·갱신·퇴장 요청을 관리하고, 게임 TCP 링크에서 이동 입력을 받아 50ms 틱으로 충돌·속도·순번을 검증한 위치를 계산한다. 캐릭터 runtime은 DBWorker를 통해서만 읽고 저장한다.

## 주요 동작

- 입장 시 DB writer를 획득하고 저장 위치를 로드한다.
- 이동은 대각선 정규화, 맵 경계·충돌, 초당 입력 제한을 적용한다.
- 입장 시 서버 장비 상태를 함께 로드하고, 현재 세션의 장비 변경만 DBWorker 성공 후 적용해 같은 맵 사용자에게 외형을 전파한다.
- Map1↔Map2 이동은 prepare·commit·cancel·activate 단계와 route epoch를 사용한다.
- 저장·writer 갱신 실패가 지속되면 이동을 중단하며 성공 저장을 거짓 보고하지 않는다.
- NPC snapshot은 DBWorker의 현재 owner/epoch와 sequence를 확인하고 1초 뒤 만료한다.
- DB 작업 채널은 64개로 제한하며 초과 작업은 `Overloaded`로 즉시 실패한다.

## 설정

`Field`에 WorldId, ChannelId, MapId, ServedMapIds, DBWorker URL, HTTP·게임 TCP 포트, 입장·저장 시간을 설정한다. `Field:InternalKey`, `DbWorkerInternalKey`, `NpcInternalKey`는 환경변수로 주입한다. `ServiceIdentity`의 world와 인스턴스 이름은 route 설정과 일치해야 한다.

## 단독 빌드·실행

```powershell
dotnet build FieldServer/FieldServer.csproj
dotnet run --project FieldServer/FieldServer.csproj
```

같은 월드 DBWorker가 먼저 실행되어야 한다. 다중 맵 구성은 [로컬 서버 실행 안내](../docs/local-server-runbook.md)를 따른다.

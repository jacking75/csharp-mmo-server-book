# NPCServer

현재 계약은 Field가 맡지 않은 맵만 맵 단위 owner lease로 순찰·저장하는 것이다. 활성 맵의 NPC 전투 권위는 Field에 있으며, NPCServer는 정상 종료 때 보유한 각 맵 lease를 반납한다. DBWorker 호출은 역할별 내부 키로 인증하고 Redis 자체 인증은 사용하지 않는다.

NPCServer는 **FieldServer가 맡지 않은 맵**의 NPC 순찰을 담당한다. DBWorker에서 맵별 owner lease를 획득한 프로세스가 기준 배치와 저장 상태를 로드하고, `ActiveMapIds`에 없는 맵의 NPC만 100ms 순찰 틱으로 이동시키며 5초마다 저장한다.

활성 맵의 NPC 전투·HP·사망·리스폰은 그 맵을 맡은 FieldServer가 소유한다. 공격 한 번마다 서버 간 HTTP 왕복이 생기지 않도록 경계를 Field 쪽으로 옮겼고, 그래서 이 서버에는 외부에 노출하는 게임 엔드포인트가 없다. 자세한 이유는 [NPC 아키텍처](../mmorpg-server-architecture-book.html#ch11)와 [전투와 성장 시스템](../mmorpg-server-architecture-book.html#ch13)에 있다.

임대 갱신이나 저장이 실패하면 순찰을 중단한다. 정상 종료 시 마지막 저장 뒤 현재 epoch의 임대를 해제한다. 강제 종료 뒤에는 임대가 만료된 다음 새 프로세스가 저장 위치·순찰 목표를 복구한다. NPCServer는 Game DB에 직접 연결하지 않는다.

## 설정

`NPC:WorldId`, `DbWorkerUrl`, `ActiveMapIds`를 설정한다. `ActiveMapIds`는 FieldServer가 맡은 맵 목록이며 이 서버는 그 맵을 건드리지 않는다. `NPC:InternalKey`(DBWorker 내부 키)는 환경변수로 주입한다. `ServiceIdentity`의 world는 `NPC:WorldId`와 같아야 한다.

## 단독 빌드·실행

```powershell
dotnet build NPCServer/NPCServer.csproj
dotnet run --project NPCServer/NPCServer.csproj
```

같은 월드 DBWorker가 먼저 실행되어야 한다.

### 단독 실행에 필요한 환경변수

NPC가 읽는 환경변수는 `NPC__InternalKey`, `NPC__InternalKeys__ops`, `NPC__Redis`, `Discovery__Redis`다. 기본 `Urls`는 `http://127.0.0.1:25230`이다. 공통 절차(기본 키에서 쌍별 키를 유도해 환경변수로 넣는 방법)는 [LoginServer 단독 실행 환경변수](../LoginServer/README.md#단독-실행에-필요한-환경변수)를 따른다.
 전체 구성은 [프로젝트 사용 안내](../docs/usage.md)를 따른다.

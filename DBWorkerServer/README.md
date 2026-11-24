# DBWorkerServer

현재 계약은 캐릭터 runtime/장비뿐 아니라 전투 보상, 상점·우편·거래, 친구·길드, 퀘스트, GM 명령, 이상 신고와 게임 로그를 월드별 관계형 DB에 기록하는 것이다. 모든 쓰기는 단일 writer·트랜잭션·멱등 영수증 규칙을 따르며 긴급/저장/콘텐츠 유입을 제한한다. `/health/*`, 메트릭, 추적, 마지막 로그 flush가 있는 인증된 종료를 제공한다.

DBWorkerServer는 월드별 Game DB에 직접 접근하는 유일한 게임 업무 서버다. 캐릭터 원본 CRUD, 필드 runtime writer 임대·저장, NPC 맵 단위 임대(월드가 아니라 맵마다 한 서버)·상태 저장을 담당한다. SQLite·MySQL·PostgreSQL은 같은 HTTP 계약을 사용하며 provider 차이는 SharedPersistence에서 처리한다.

## 내부 API

- `/internal/characters/*`는 목록·기본 외형·생성·삭제·입장 정보를 처리한다.
- `/internal/runtime/*`는 캐릭터 writer 획득·저장·해제를 처리한다.
- `/internal/npcs/*`는 NPC owner 획득·갱신·조회·저장·해제와 스폰 목록(`spawns`)을 처리한다.
- `/internal/equipment/*`는 장비 조회·변경, `/internal/combat/*`는 전투 기준 자료와 처치 보상, `/internal/skills/list`는 스킬 목록, `/internal/items/discard`는 아이템 버리기를 처리한다.
- `/internal/items/catalog`는 Field가 아이템을 DB 응답 전에 가방에 넣을 때 쓰는 아이템 정의와 가방 크기를, `/internal/items/reserve-ids`는 아이템 번호 구간을 내준다. 아이템 번호는 `(월드 번호 << 40) | 일련번호`라 모든 월드에서 유일하고, 일련번호는 게임 DB의 `ItemIdSequence`가 내준다. 아이템을 넣는 모든 경로(Field가 정한 드롭·구매, 우편·퀘스트·GM 지급·캐릭터 생성)가 이 번호를 쓴다 — `CharacterItem`에 번호 없이 넣으면 DB의 자동 번호가 내준 번호와 겹칠 수 있다.
- `/internal/social/command`, `/internal/shop/command`, `/internal/mail/*`, `/internal/trade/settle`, `/internal/quests/*`, `/internal/ranking/query`는 친구·길드, 상점, 우편, 거래, 퀘스트, 랭킹을 처리한다.
- `/internal/gm/*`, `/internal/anomaly/report`, `/internal/logs/append`는 GM 명령, 이상 신고, 게임 로그 적재를 처리한다.

모든 엔드포인트는 `POST`와 `X-Internal-Key`를 요구하고, 요청의 `WorldId`는 이 서버의 월드와 일치해야 한다. 요청 동시 실행 수는 SQLite 8개, 다른 provider 64개로 제한하며 초과 요청은 HTTP 503과 `Overloaded` 결과로 즉시 거절한다. 변경 요청은 writer epoch·state version과 `RequestId` 영수증을 검증한다.

## 설정

- `RelationalDatabase`에 provider와 Master·현재 월드 Game·Log 연결을 설정한다(게임 로그 적재가 Log DB를 쓴다).
- `DBWorker:WorldId`, `WriterLeaseSeconds`, `InventoryCapacity`, `Redis`, `AdvertiseHost`, `InternalKeys:{caller}`를 설정한다. 호출 역할마다 키를 분리하고 Redis 인증은 사용하지 않는다.
- `ServiceIdentity`의 world와 `DBWorker:WorldId`는 같아야 한다.

## 단독 빌드·실행

```powershell
dotnet build DBWorkerServer/DBWorkerServer.csproj
dotnet run --project DBWorkerServer/DBWorkerServer.csproj
```

스키마 초기화와 provider별 검증은 [프로젝트 사용 안내](../docs/usage.md)를 따른다.

### 단독 실행에 필요한 환경변수

DBWorker가 읽는 환경변수는 호출 역할별 `DBWorker__InternalKeys__gateway`·`__field`·`__npc`·`__character-info`·`__ops`, `DBWorker__Redis`, `Discovery__Redis`, `RelationalDatabase__DataDirectory`다. 기본 `Urls`는 `http://127.0.0.1:25213`이다. 스키마·개발 데이터는 저장소 루트에서 `tools/local/Initialize-Development.ps1`로 먼저 만든다. 공통 절차(기본 키에서 쌍별 키를 유도해 환경변수로 넣는 방법)는 [LoginServer 단독 실행 환경변수](../LoginServer/README.md#단독-실행에-필요한-환경변수)를 따른다.


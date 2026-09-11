# DBWorkerServer

현재 계약은 캐릭터 runtime/장비뿐 아니라 전투 보상, 상점·우편·거래, 친구·길드, 퀘스트, GM 명령, 이상 신고와 게임 로그를 월드별 관계형 DB에 기록하는 것이다. 모든 쓰기는 단일 writer·트랜잭션·멱등 영수증 규칙을 따르며 긴급/저장/콘텐츠 유입을 제한한다. `/health/*`, 메트릭, 추적, 마지막 로그 flush가 있는 인증된 종료를 제공한다.

DBWorkerServer는 월드별 Game DB에 직접 접근하는 유일한 게임 업무 서버다. 캐릭터 원본 CRUD, 필드 runtime writer 임대·저장, NPC 월드 임대·상태 저장을 담당한다. SQLite·MySQL·PostgreSQL은 같은 HTTP 계약을 사용하며 provider 차이는 SharedPersistence에서 처리한다.

## 내부 API

- `/internal/characters/*`는 목록·기본 외형·생성·삭제·입장 정보를 처리한다.
- `/internal/runtime/*`는 캐릭터 writer 획득·저장·해제를 처리한다.
- `/internal/npcs/*`는 NPC owner 획득·갱신·조회·batch 저장·해제를 처리한다.

모든 엔드포인트는 `POST`, `X-Internal-Key`, 일치하는 `WorldId`를 요구한다. 요청 동시 실행 수는 SQLite 8개, 다른 provider 64개로 제한하며 초과 요청은 HTTP 503과 `Overloaded` 결과로 즉시 거절한다. 변경 요청은 writer epoch·state version과 `RequestId` 영수증을 검증한다.

## 설정

- `RelationalDatabase`에 provider와 Master·현재 월드 Game 연결을 설정한다.
- `DBWorker:WorldId`, `WriterLeaseSeconds`, `InternalKeys:{caller}`를 설정한다. 호출 역할마다 키를 분리하고 Redis 인증은 사용하지 않는다.
- `ServiceIdentity`의 world와 `DBWorker:WorldId`는 같아야 한다.

## 단독 빌드·실행

```powershell
dotnet build DBWorkerServer/DBWorkerServer.csproj
dotnet run --project DBWorkerServer/DBWorkerServer.csproj
```

스키마 초기화와 provider별 검증은 [프로젝트 사용 안내](../docs/usage.md)를 따른다.

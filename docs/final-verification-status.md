> **역사 기록이다.** 이 문서는 A단계까지의 당시 검증 결과를 보존한다. 현행 기준과 남은 경계는 [상용 로드맵](production-roadmap.md)과 [상용과의 차이](production-gap.md)를 본다.

# 2026-09-07 23:17:29 KST T26·DB03·T27·T28 전체 완료

- 전체 restore와 13개 프로젝트 빌드가 경고 0개·오류 0개로 성공했고 SQLite ImplementationChecks가 통과했다.
- 실제 SQLite·MySQL 8.0.42·PostgreSQL 18.6에서 R01~R12 공통 DB 계약을 통과했다. 동일 RequestId의 동시 저장은 영수증을 먼저 선점해 한 번만 변경되고 모든 호출이 같은 결과를 받는다.
- SQLite·Redis 기반 13프로세스 종단 흐름과 Field/Gateway 강제 종료, 월드 2 무영향, 임대 만료 뒤 전체 재기동, NPC·Map2 상태 복구, ClientOnly IME·세이브·장비 검사를 통과했다.
- 6종 서버 README와 로컬 DB·다중 서버 실행 문서를 현재 구현에 맞췄다. 자동 운영 데이터 이전, 실행 중 DB hot switch, 인터넷 공개 배포, 수천 동접 성능, 전투·경제는 계속 범위 밖이다.
- 구현 계획 상단 31개 Task와 A0~B3 하위 체크리스트, 검증 기록, 작업 로그가 모두 일치한다.

# 2026-09-07 20:05:26 KST T25 완료 및 T26 검증 확대

- `Invoke-T25Checks.ps1`가 월드 1 Map 1 Field와 월드 1 DBWorker를 각각 실제 중지한 뒤에도, 미리 발급한 월드 2 ticket의 입장·정상 퇴장을 확인한다. 부분 PID 기록 직렬화도 수정해 각 장애 주입에서 대상 프로세스 1개만 종료하고 마지막에 남은 11개를 정리한다.
- DBWorker의 runtime save는 `RequestId` 영수증으로 재전송 시 최초 결과를 반환하고, 다른 payload 재사용은 충돌로 거절한다. CharacterInfo는 캐시 generation으로 느린 목록 조회가 삭제 뒤 오래된 값을 Redis에 되살리지 못하게 한다.
- EndToEndChecks는 실제 Map1→Map2 포털 전이, Map2 저장, 정상 퇴장 및 Map2 재입장을 검증한다. 이 과정에서 Gateway의 Map1 전용 입장 검증을 MapId 양수 검증으로 바로잡았다.
- 전체 빌드·ImplementationChecks, T25 자동 장애 격리, 다중 Gateway·포털 종단 검사를 통과했다. PostgreSQL이 없어 DB03은 계속 미완료이며, T26의 Field link 단절·강제 종료·ClientOnly 실기동 시나리오는 계속 남아 있다.

# 2026-09-07 19:19:46 KST 추가 검증

- `tests/EndToEndChecks`는 계정·캐릭터를 월드 1/2에 각각 만들고, 월드 1 Gateway A/B의 동일 ticket 동시 소비가 정확히 하나만 성공하는지 확인한다.
- 월드 2 Gateway 입장·정상 퇴장과, 서로 다른 Gateway로 입장한 두 계정이 동일한 월드 1 snapshot에서 서로를 수신하는 흐름을 추가로 확인했다.
- `Invoke-EndToEndChecks.ps1`를 실행해 전체 로컬 빌드, ImplementationChecks, SQLite·Redis 기반 13개 프로세스 종단 검사를 통과했다. 종료 후 PID 기록과 테스트 포트는 남지 않았다.
- Map1 NPC fixture의 순찰 위치를 충돌 타일 밖으로 수정했다. 기존 개발 DB의 NPC 상태는 초기화 도구가 보존하므로 fixture 변경은 새 개발 DB에 적용된다.
- 포털 전이·재입장, NPC 재시작, 캐시/DBWorker 장애 주입 및 PostgreSQL 계약 검증은 아직 완료하지 않았으며 T25~T28과 DB03은 계속 미완료다.

# T25~T28 및 DB03 진행 기록

- 기록 시각: 2026-09-07 18:51:58 KST
- 구현: 모든 서버에 `ServiceIdentity(ServiceId, Role, WorldId, InstanceName)` 시작 검증과 실행별 `InstanceId`를 추가했다. Gateway의 중복 Field route·임대 확인 간격, Field/NPC/CharacterInfo/DBWorker URL·키·월드 설정을 시작 시 거절한다.
- 도구: `tools/local/Run-Checks.ps1`, `Start-Servers.ps1`, `Stop-Servers.ps1`, `Invoke-EndToEndChecks.ps1`를 추가했다. Start/Stop은 DLL 직접 실행과 PID·실행 인수 확인을 사용하며, 다른 `dotnet` 프로세스나 포트를 종료하지 않는다.
- 실행 결과: SQLite와 Redis에서 Login, CharacterInfo, 월드 1·2 DBWorker/Gateway/NPC, 월드별 Map1·Map2 Field와 월드 1 Gateway A/B의 13개 로컬 프로세스를 실행했다. 포트 `11500,11700,11801,11802,11600,11602,11610,11612,32451,32452,32453` 수신을 확인했다. 자동 종단 검사는 격리된 계정·월드별 캐릭터 생성, CharacterInfo/DBWorker 조회, Gateway ticket 소비, Field 입장·정상 퇴장까지 통과했고 Stop 도구가 13개 PID와 모든 테스트 포트를 정리했다.
- 미완료: PostgreSQL이 제공되지 않아 DB03의 세 provider 실제 계약(R01~R12)을 실행하지 못했다. T26의 모든 장애·동시성 시나리오와 Field 이동·NPC 재시작 종단 시나리오도 아직 완료하지 않았으므로 T25, T26, DB03, T27, T28은 체크하지 않는다.

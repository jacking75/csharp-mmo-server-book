> **역사 기록이다.** 이 문서는 A단계 이전 계획을 보존하며 현행 작업 목록이 아니다. 현행 기준은 [상용 로드맵](production-roadmap.md)과 [다음 로드맵](next-roadmap.md)을 본다.

# 전체 MMORPG 서버 구현 Task와 상세 명세

## 전체 Task 목록과 완료 관리

**최종 범위는 README 구조도의 모든 서버 역할 구현이다.** 기존 문서는 LoginServer·GatewayServer와 최소 FieldServer만 포함했으며 Character Info API·DBWorker·NPC Server가 빠져 있었다. 이번 개정에서 누락된 서버와 필수 연동을 T11~T28로 추가했다. T01~T10은 중간 완료 단계이며, 여기서 전체 구현을 완료했다고 보고하지 않는다.

**관계형 DB는 개발 기본값 SQLite, 운영 선택값 MySQL 또는 PostgreSQL로 구현한다.** 설정과 DI로 연결·SQL 방언·DB별 동작을 선택하고 업무 서비스와 서버 API를 유지한다. AccountDB·MasterDB·월드별 GameDB 모두 대상이며 Redis는 개발 환경에서도 별도로 사용한다. 기존 Task ID를 보존하면서 DB01~DB03을 추가했으므로 전체 Task는 31개다. DB 종류 변경이 기존 데이터 자동 이전을 뜻하지는 않는다.

현재 아래 개발 Task는 모두 미완료다. 문서 작성·기존 코드 존재·빌드 명령 기재만으로 체크하지 않는다. **Task 구현과 해당 검증이 끝나면 같은 세션에서 `[ ]`를 `[x]`로 바꾸고 검증 기록을 남긴다.** 외부 DB 등이 없어 필수 검증을 못 한 Task는 미체크 상태로 유지하고 부분 완료 사유를 기록한다.

- [x] **T01 — 기존 상태와 개발 환경을 확인한다.** 기존 세 프로젝트 빌드, 지침·사용자 변경·개발 DB 정보를 기록했다. 완료: 2026-09-07 11:03:49 KST, 검증: `docs/implementation-verification.md` T01이다.
- [x] **DB01 — 관계형 DB 선택과 DI 경계를 구현한다.** SQLite·MySQL·PostgreSQL 연결/Compiler/트랜잭션 전략과 공통 저장소 사용을 구현했다. 완료: 2026-09-07 11:24:30 KST, 검증: `docs/implementation-verification.md` DB01이다.
- [x] **DB02 — DB별 스키마와 SQLite 개발 초기화를 구현한다.** Account·Master·월드 Game 파일, 3종 DDL·마이그레이션·기준 자료와 재실행 안전성을 구현했다. 완료: 2026-09-07 11:52:22 KST, 검증: `docs/implementation-verification.md` DB02다.
- [x] **T02 — 공유 프로토콜을 구현한다.** MemoryPack DTO·헤더·오류·내부 이벤트 ID를 분리하고 분할 수신을 검증한다. 상세는 5절·13절 A1이다. 완료: 2026-09-07 12:07:43 KST, 검증: `docs/implementation-verification.md` T02이다.
- [x] **T03 — LoginServer의 캐릭터 처리 오류를 수정한다.** 생성·삭제 트랜잭션, 소유자·월드·삭제 필터, 기본 외형 API를 구현한다. 상세는 6~7절·13절 A2다. 완료: 2026-09-07 12:52:50 KST, 검증: `docs/implementation-verification.md` T03이다.
- [x] **T04 — TestClient의 HTTP 통신 기반을 구현한다.** 설정·DTO·오류 분류·온라인 세션과 서비스 수명을 구현한다. 상세는 8.1~8.3절·13절 A3다. 완료: 2026-09-07 12:52:50 KST, 검증: `docs/implementation-verification.md` T04다.
- [x] **T05 — 계정 생성·로그인·월드 선택을 연결한다.** 실제 HTTP 결과에 따라 화면을 전환하고 취소·중복 클릭을 처리한다. 상세는 8.4절이다. 완료: 2026-09-07 12:52:50 KST, 검증: `docs/implementation-verification.md` T05다.
- [x] **T06 — 온라인 캐릭터 목록·생성·삭제를 연결한다.** ID 매핑·페이지·기본 외형·재조회를 구현한다. 상세는 8.5절·13절 A4다. 완료: 2026-09-07 13:44:06 KST, 검증: `docs/implementation-verification.md` T06이다.
- [x] **T07 — Gateway TCP 접속과 인증을 구현한다.** 프레임 수신·인증·계정 중복 방어·종료 처리를 연결한다. 상세는 8.6절·9절·13절 A5다. 완료: 2026-09-07 13:44:06 KST, 검증: `docs/implementation-verification.md` T07이다.
- [x] **T08 — FieldServer의 기본 입장 서비스를 구현한다.** 내부 인증·Join·Leave·Renew·임대 만료를 구현한다. 상세는 10~11절·13절 B1이다. 완료: 2026-09-07 13:44:06 KST, 검증: `docs/implementation-verification.md` T08이다.
- [x] **T09 — Gateway와 Field 입장 흐름을 연결한다.** 전용 워커·세션 샤드 결과·시간 초과·늦은 결과 정리를 구현한다. 상세는 12절·13절 B2다. 완료: 2026-09-07 13:44:06 KST, 검증: `docs/implementation-verification.md` T09이다.
- [x] **T10 — 최소 온라인 입장과 로컬 모드를 검증한다.** 1101 성공 후 화면 전환, 입장·퇴장·실패와 기존 기능을 검증한다. 상세는 13절 B3·14~15절이다. 완료: 2026-09-07 13:44:06 KST, 검증: `docs/implementation-verification.md` T10이다.
- [x] **T11 — 전체 서버용 개발 DB·Redis·마스터 자료를 준비한다.** 실제 DDL 대조, 추가 스키마, 분리 설정과 재현 가능한 fixture를 만든다. 상세는 19절이다.
- [x] **T12 — 월드별 DBWorkerServer와 캐릭터 원본 API를 구현한다.** 캐릭터 조회·생성·삭제·입장 정보 조회의 DB 책임을 옮긴다. 상세는 20.1~20.3절이다.
- [x] **T13 — DBWorker의 소유권·저장 버전·중복 실행 방지를 구현한다.** 늦은 저장 방어, 저장 확인, 재시도 결과 조회를 구현한다. 상세는 20.4~20.6절이다.
- [x] **T14 — CharacterInfoServer와 Character Redis 캐시를 구현한다.** 월드별 DBWorker 호출, 캐릭터 조회 캐시·무효화·장애 처리를 구현한다. 상세는 21.1~21.3절이다.
- [x] **T15 — LoginServer의 캐릭터 경로를 Character Info API로 전환한다.** GameDB 직접 접근과 DB 자격 증명 의존을 제거한다. 상세는 21.4절이다.
- [x] **T16 — 여러 Gateway에서 안전한 입장 토큰과 접속 수명을 구현한다.** SHA-256 ticket 일회 소비·계정 임대·조건부 갱신/해제와 정상 퇴장을 구현한다. 상세는 22절이다. 완료: 2026-09-07 16:32:45 KST, 검증: `docs/implementation-verification.md` T16이다.
- [x] **T17 — Field의 캐릭터 원본 로딩과 위치 저장을 구현한다.** DBWorker에서 상태를 불러오고 주기·퇴장 저장과 실패를 처리한다. 상세는 23.1절이다. 완료: 2026-09-07 16:32:45 KST, 검증: `docs/implementation-verification.md` T17이다.
- [x] **T18 — 공유 맵 자료와 서버 권위 이동을 구현한다.** 동일 충돌 자료·고정 틱·이동 입력 검증·맵 상태를 구현한다. 상세는 23.2~23.3절이다. 완료: 2026-09-07 16:32:45 KST, 검증: `docs/implementation-verification.md` T18이다.
- [x] **T19 — Gateway와 Field 사이의 게임 TCP 라우팅을 구현한다.** 내부 연결 인증·입력 전달·응답 전달·링크 장애를 처리한다. 상세는 23.4절이다. 완료: 2026-09-07 16:32:45 KST, 검증: `docs/implementation-verification.md` T19이다.
- [x] **T20 — TestClient의 온라인 이동·주변 캐릭터 표시를 구현한다.** 서버 스냅샷·등장·퇴장·표시 위치 보간을 연결한다. 상세는 23.5절이다. 완료: 2026-09-07 16:32:45 KST, 검증: `docs/implementation-verification.md` T20이다.
- [x] **T21 — 위치에 따른 Field 선택과 다른 Field로의 이동을 구현한다.** 저장 MapId와 포털 판정 기반 라우팅, 소유권 인계·실패 복구를 구현한다. 상세는 24절이다. 완료: 2026-09-07 17:21:36 KST, 검증: `docs/implementation-verification.md` T21이다.
- [x] **T22 — DBWorker의 NPC 기준·지속 상태 API를 구현한다.** NPC 배치·순찰 정보·저장 상태와 NPC 프로세스 소유권을 구현한다. 상세는 25.1절이다. 완료: 2026-09-07 17:21:36 KST, 검증: `docs/implementation-verification.md` T22이다.
- [x] **T23 — 월드별 NPCServer를 구현한다.** DBWorker 로딩, NPC 순찰 틱·충돌·주기 저장·종료를 구현한다. 상세는 25.2절이다. 완료: 2026-09-07 17:21:36 KST, 검증: `docs/implementation-verification.md` T23이다.
- [x] **T24 — NPCServer와 Field 상태 동기화를 구현한다.** NPC snapshot·epoch·시퀀스·만료·클라이언트 표시를 연결한다. 상세는 25.3절이다. 완료: 2026-09-07 17:21:36 KST, 검증: `docs/implementation-verification.md` T24이다.
- [x] **T25 — 여러 월드·Gateway·Field 설정과 내부 접근 제어를 완성한다.** 서버 식별·정적 라우트·키·포트·장애 격리를 검증한다. 상세는 26절이다. 완료: 2026-09-07 20:05:26 KST, 검증: `docs/implementation-verification.md` T25다.
- [x] **T26 — 전체 서버의 실패·동시성·재시작 검증을 수행한다.** 저장 재전송·오래된 writer·캐시 경쟁·필드 이동·NPC 복구를 검증한다. 상세는 27.1절이다. 완료: 2026-09-07 23:10:57 KST, 검증: `docs/implementation-verification.md` T26이다.
- [x] **DB03 — 세 DB의 동일 계약과 운영 전환을 검증한다.** 실제 SQLite·MySQL·PostgreSQL에서 CRUD·트랜잭션·소유권·중복 요청과 동일 API 동작을 검증한다. 상세는 19.10절이다. 완료: 2026-09-07 23:10:57 KST, 검증: `docs/implementation-verification.md` DB03이다.
- [x] **T27 — 모든 서버의 로컬 빌드·실행과 종단 흐름을 검증한다.** 실제 6종 서버와 DB·Redis를 실행하고 증거를 남긴다. 상세는 27.2~27.3절이다. 완료: 2026-09-07 23:10:57 KST, 검증: `docs/implementation-verification.md` T27이다.
- [x] **T28 — 전체 완료 여부와 인수인계 문서를 확정한다.** Task 체크·검증 기록·각 서버 README·작업 로그·남은 제한을 일치시킨다. 상세는 27.4절·28절이다. 완료: 2026-09-07 23:17:29 KST, 검증: `docs/implementation-verification.md` T28이다.

### Task 완료 판정과 의존 순서

한 Task의 완료에는 필요한 코드·설정·문서, Task별 정상/실패 검증, 검증 기록의 세 요소가 모두 필요하다. 체크한 줄 끝에 `완료: 실제 KST 시각, 검증: implementation-verification.md의 T번호`를 덧붙인다. 기록 파일에는 변경 파일·실행 명령·실제 결과·미실행 항목을 적는다. 기존 13절의 세부 체크박스도 해당 상위 Task와 일치시킨다. 개발하지 않은 현재 시점에는 체크할 개발 Task가 없다.

기본 구현 순서는 **T01→DB01→DB02→T02~T26→DB03→T27→T28**이다. DB02는 초기 Account/Master/Game 스키마를 먼저 제공하고 T11~T13·T22에서 추가되는 테이블까지 갱신한 후 최종 체크한다. DB03의 각 DB 검증도 기능이 추가될 때마다 누적한다. 선행 정보 부족 시 의존하지 않는 작업을 진행할 수 있으나, 미완료 의존성을 임의의 성공 응답으로 대체하지 않는다. 주요 의존성은 다음과 같다.

| Task | 필수 선행 Task |
| --- | --- |
| DB01 | T01이다 |
| DB02 초기 단계 | DB01과 현재 원본 쿼리·논리 스키마 확인이다 |
| T02~T10 | 각각 앞 단계와 13절의 A/B 순서를 따른다 |
| T03 | DB01·DB02의 초기 SQLite 스키마가 추가 선행 조건이다 |
| T11 | DB01·DB02 초기 단계이며 DB02의 전체 스키마 확장과 함께 진행한다 |
| T12 | T03·T11이다 |
| T13 | T12다 |
| T14 | T12다 |
| T15 | T14와 기존 HTTP 회귀 검증이다 |
| T16 | T07·T09·T13이다 |
| T17 | T13·T16이다 |
| T18 | T17과 공유 맵 자료다 |
| T19 | T02·T09·T18이다 |
| T20 | T19다 |
| T21 | T13·T16~T20이다 |
| T22 | T11·T13이다 |
| T23 | T18·T22다 |
| T24 | T19·T20·T23이다 |
| T25 | T15·T16·T21·T24다 |
| DB02 최종 완료 | T11·T13·T22의 전체 테이블을 세 DB 스키마에 반영한 상태다 |
| T26 | 앞선 서버 구현과 해당 검증의 실제 완료다 |
| DB03 | DB01·DB02 최종 완료와 T26이다 |
| T27 | T26·DB03이다 |
| T28 | T01~T27과 DB01~DB03 전체 완료다 |

### 전체 서버 누락 확인 결과

| README의 구성 요소 | 기존 코드 | 최초 명세 | 최종 필수 Task와 책임 |
| --- | --- | --- | --- |
| Login Server | 있다 | 포함했다 | T03·T05·T15·T16이며 계정 인증·월드 안내·입장 토큰을 담당한다 |
| Gateway Server | 있다 | 인증까지만 포함했다 | T07·T09·T16·T19·T21·T25이며 접속 인증과 Field 라우팅을 담당한다 |
| Field Server | 없다 | 입장 레지스트리만 제안했다 | T08·T09·T17~T21·T24이며 캐릭터 상태·이동·저장·NPC 표시를 담당한다 |
| Character Info API Server | 없다 | 제외했다 | T14·T15이며 DBWorker를 경유하는 캐릭터 조회·변경과 캐시를 담당한다 |
| DBWorker Server | 없다 | 제외했다 | T11~T13·T17·T22이며 월드 GameDB의 유일한 직접 접근 서버가 된다 |
| NPC Server | 없다 | 제외했다 | T22~T24이며 NPC 상태·순찰·저장·Field 동기화를 담당한다 |
| Account DB·Master DB·월드별 Game DB | 연결 코드와 추정 문서가 있다 | 실제 환경을 전제로 했다 | T11·T25에서 실제 스키마·기준 자료·월드 격리를 확인한다 |
| Token Redis·Character Redis | Token Redis 코드만 있다 | Token Redis만 사용했다 | T11·T14·T16에서 인증과 캐릭터 캐시의 분리된 역할을 구현한다 |
| TestClient | 로컬 동작 코드가 있다 | 최소 입장만 포함했다 | T04~T06·T10·T20·T24·T27로 실제 서버 동작을 확인한다 |

SQLite·MySQL·PostgreSQL과 Redis는 직접 새 서버 소프트웨어를 개발하는 대상이 아니라 구성·스키마·연동·검증 대상이다. Master DB는 구조도에 별도 상자로 표시되지 않지만 현재 LoginServer가 의존하므로 누락하지 않는다. 여러 월드의 Server 1~N은 프로젝트를 복제하지 않고 같은 실행 파일을 다른 설정으로 실행한다.

작성 시각: 2026-09-07 09:55:40 KST다.

조사 기준 커밋: `a077314ec6013b5c8ec169798367bdb7c0163596`이다.

전체 서버 범위 개정 시각: 2026-09-07 10:35:05 KST다.

DB 교체 설계 개정 시각: 2026-09-07 10:56:36 KST다.

## 1. 문서의 목적과 범위

이 문서는 다음 개발 세션에 전달하는 구현 지시서다. 현재 코드에서 확인한 사실과 앞으로 구현할 설계를 구분한다. 이 문서를 작성하는 작업에서는 프로그램 코드, DB, 실행 환경을 변경하지 않는다.

사용자의 전체 서버 확인·누락 보완 요청에 따라 **LoginServer·GatewayServer·FieldServer·CharacterInfoServer·DBWorkerServer·NPCServer의 모든 역할과 필수 연결**을 최종 구현 범위로 정한다. 4~16절은 T01~T10의 중간 단계 명세이며, 19~27절은 전체 서버를 완성하는 추가 명세다. 단계가 충돌하면 상단 Task 목록과 추가 명세의 최종 동작을 따른다. 아래 신규 이름·오류 코드·시간 제한·스키마는 현재 구현 사실이 아니라 구현을 위해 정한 계약이다.

DB 선택은 중간 단계부터 적용한다. 19.4~19.10절의 provider 명세가 기존 MySQL 전용 설명보다 우선한다. 현재 코드는 MySqlConnection/MySqlCompiler를 직접 생성하는 상태이므로, 이미 설정 교체가 가능한 것처럼 보고하지 않는다.

T01~T10에서 먼저 확인할 사용자 흐름은 다음과 같다. 최종 단계에서는 여기에 원본 DB 로딩·온라인 이동·다른 Field 이동·NPC 동기화·저장 후 재접속 복구가 추가된다.

1. 기존 로컬 모드에서는 지금처럼 서버 없이 실행한다.
2. 온라인 모드에서는 이메일과 비밀번호로 계정을 생성하고 로그인한다.
3. 서버에서 월드 목록을 받아 사용자가 월드를 선택한다.
4. 선택한 월드의 캐릭터 목록을 조회하고 캐릭터를 생성·삭제한다.
5. `/EnterField`로 입장 토큰과 Gateway 주소를 받는다.
6. Gateway TCP에 접속하여 기존 `LoginRequest`를 전송한다.
7. Gateway가 Redis 검증을 완료하면 기존 `LoginResponse`를 전송한다.
8. Gateway가 FieldServer에 해당 캐릭터를 등록한다.
9. FieldServer의 등록 확인을 받은 Gateway가 별도의 `FieldEnterResponse`를 전송한다.
10. 클라이언트는 `FieldEnterResponse` 성공 후에만 온라인 필드 화면을 연다.
11. 필드를 나가거나 연결이 끊기면 세션과 필드 등록을 정리한다.

### 1.1 완료 단계를 혼동하지 않는 규칙

| 단계 | 완료 조건 | 이 단계에서 주장할 수 없는 것 |
| --- | --- | --- |
| A: 기존 서버 연결 | HTTP 로그인·캐릭터 관리·Gateway 인증을 실제로 수행한다 | 실제 필드 서버에 입장했다고 주장할 수 없다 |
| B: 최소 필드 입장 | FieldServer 메모리에 캐릭터가 등록되고 클라이언트가 그 결과를 받는다 | 이동 동기화·저장·멀티플레이가 완성되었다고 주장할 수 없다 |
| C: 전체 서버 완성 | T11~T28에 따라 DBWorker·Character Info API·NPC와 이동·라우팅·저장을 연결한다 | 전투·경제·운영 규모 성능까지 구현했다고 주장할 수 없다 |

### 1.2 T01~T10에서만 적용하는 중간 단계 단순화

- 개발·검증 토폴로지는 월드 하나, Gateway 프로세스 하나, FieldServer 프로세스 하나다.
- 월드 목록 UI는 실제 목록을 표시하되, 온라인 입장 검증은 설정한 한 월드에서 수행한다.
- 필드 맵은 현재 샘플 맵 하나다. 맵 ID는 `1`이다.
- 온라인 필드는 서버가 지정한 시작 위치에 서 있는 기능까지만 제공한다. 온라인 이동·장비 변경 버튼은 비활성화한다.
- FieldServer는 메모리의 입장 상태만 관리한다. GameDB를 직접 읽거나 쓰지 않는다.
- Gateway와 FieldServer 사이에는 입장·퇴장·임대 갱신을 위한 내부 HTTP만 구현한다. 이동 패킷 프록시는 추가하지 않는다.
- 내부 HTTP는 기존 최종 아키텍처에서 확정된 통신 규격이 아니다. 이번 입장 기능에 한정한 제안이다.
- 이 중간 단계의 접속 해제 후 재입장은 **다시 HTTP 로그인하여 새 토큰을 받은 뒤 진행**한다. 최종 토큰·퇴장 수명은 T16에서 교체하며 자동 재접속은 계속 제외한다.
- 온라인 캐릭터의 성별·직업·장비를 현재 서버 DB에 새로 저장하지 않는다. 온라인 화면은 이름·레벨과 공통 기본 미리보기를 표시한다.
- 온라인 생성 화면은 이름과 서버 기본 외형만 사용한다. 서버가 저장하지 않는 성별·직업을 사용자가 저장 가능한 정보로 오해하게 표시하지 않는다.

위 목록 중 한 월드·한 Field, 입장 전용 HTTP, 이동 비활성, 재로그인 전용 복구, 고정 위치는 T11~T25에서 명시적으로 확장한다. 성별·직업·장비 편집·전투는 전체 서버의 최소 역할 구현과 별개이므로 계속 제외한다. 기존 A/B 단계를 최종 범위로 오해하지 않는다.

## 2. 다음 세션에서 지켜야 할 작업 규칙

1. 프로젝트 루트의 `AGENTS.md`와 작업 대상 하위 지침을 먼저 읽는다.
2. 모든 설명과 작업 로그를 한글 평서형으로 작성한다.
3. CI 파일을 생성·수정하거나 CI를 실행·진단하지 않는다. 아래 빌드와 검증 명령은 개발자가 로컬에서 실행하는 명령이다.
4. 기존 사용자 변경을 보존한다. 조사 당시 루트 `AGENTS.md`는 추적되지 않은 파일로 표시되었다.
5. 실제 구현에 필요한 만큼만 파일을 추가한다. LoginServer를 여러 프로젝트로 나누거나 전체 DI 구조를 교체하지 않는다.
6. LoginServer의 Api/Application/Domain/Infrastructure 계층과 SqlKata·CloudStructures 관례를 유지한다. 관계형 DB 드라이버는 DB01에서 SQLite·MySQL·PostgreSQL provider로 분리한다. EF Core를 추가하지 않는다.
7. Gateway 패킷 처리에는 기존 전용 스레드와 `BlockingCollection` 구조를 유지한다. 패킷 워커에서 Redis/HTTP/DB 응답을 기다리지 않는다.
8. 단계마다 완료 기준을 검증한 후 다음 단계로 진행한다. 검증하지 않은 항목을 성공으로 기록하지 않는다.
9. 작업 종료 시 루트 `working_log.md` 상단에 실제 KST 시각, 제목, 3~5줄 개요를 추가한다.
10. 훅 타임아웃이 발생하면 사용자 지침의 런북을 읽은 후 대응한다. 같은 호출을 즉시 반복하지 않는다.

## 3. 현재 코드에서 확인한 사실

파일 경로는 저장소 루트 기준이다. 라인 번호보다 아래 메서드·타입 이름을 검색하여 위치를 찾는다.

| 위치 | 현재 동작 | 필요한 구현 |
| --- | --- | --- |
| `TestClient/Model/SaveManager.cs` | `SaveData.ClientOnly`의 기본값이 true이며 실행 파일 옆 `SaveData.json`을 읽는다 | 온라인 설정과 로컬 저장 데이터를 분리한다 |
| `TestClient/Model/CharacterStore.cs` | 캐릭터 목록을 로컬 JSON과 연결하고 최대 3개를 표시한다 | 이 클래스를 온라인 캐릭터 저장소로 사용하지 않는다 |
| `TestClient/Scenes/LoginScene.cs` | 로그인 클릭 즉시 캐릭터 선택 씬으로 전환한다 | 실제 `/Login` 성공 후 전환한다 |
| `TestClient/Scenes/AccountCreateScene.cs` | 생성 클릭 즉시 로그인 화면으로 돌아간다 | 실제 `/CreateAccount` 성공 여부를 처리한다 |
| `TestClient/Scenes/CharacterSelectScene.cs` | 로컬 목록 생성·삭제·입장을 처리한다 | 온라인 목록, 월드 선택, 비동기 입장 대기를 추가한다 |
| `TestClient/Scenes/CharacterCreateScene.cs` | 이름·성별·직업으로 로컬 캐릭터를 생성한다 | 온라인에서는 서버 계약에 맞는 별도 분기를 둔다 |
| `TestClient/Scenes/FieldScene.cs` | 샘플 맵과 위치를 클라이언트에서 생성하고 로컬 이동한다 | 온라인 입장 결과를 받아 위치를 초기화한다 |
| `LoginServer/Api/Dto/CharacterListDto.cs` | 기본 목록에는 ID가 없고 외형 목록에만 `CharacterId`가 있다 | 기본 목록에도 ID를 추가하여 ID로 연결한다 |
| `LoginServer/Application/Services/CreateCharacterService.cs` | 각 저장 결과를 덮어쓰고 예외 후에도 마지막에 성공을 반환한다 | 하나의 DB 트랜잭션으로 생성하고 실제 실패를 반환한다 |
| `LoginServer/Infrastructure/Database/GameRepository.cs` | 목록은 `IsStatus != 1`, 삭제는 `IsDelete=1`을 사용한다 | 목록에 `IsDelete=0` 조건도 적용한다 |
| 같은 파일의 `MarkCharacterDeleted` | 인자로 받은 계정 ID를 캐릭터 조회 조건에 사용하지 않으며 여러 UPDATE를 따로 실행한다 | 소유자 조건과 트랜잭션을 적용한다 |
| `LoginServer/Application/Services/EnterFieldService.cs` | HTTP 토큰 발급 시점에 `Status=EnterField`로 바꾼다 | 이것을 실제 FieldServer 입장 완료 상태로 해석하지 않는다 |
| `LoginServer/Infrastructure/Redis/RedisStore.cs` | 재로그인은 `login:{accountId}`를 새 `UserInfo`로 덮어쓴다 | 최소 재시도 흐름에서 이 동작을 사용한다 |
| `GatewayServer/Handlers/LoginHandler.cs` | Redis의 필드 토큰 문자열 일치만 확인하고 사용자를 등록한다 | 빈 값·계정·캐릭터·월드 검증 및 Field 입장 요청을 추가한다 |
| `GatewayServer/Handlers/UserManager.cs` | 세션 ID별 계정 ID와 닉네임만 저장한다 | 캐릭터·월드·채널을 보관하고 같은 계정의 동시 등록을 막는다 |
| `GatewayServer/Networking/AuthTimeoutMonitor.cs` | 로그인 사용자가 없는 세션만 시간 초과로 정리한다 | 인증 후 Field 응답 대기는 별도 제한으로 정리한다 |
| 저장소 전체 | FieldServer, Character Info API, DBWorker, NPCServer 프로젝트가 없다 | T08·T12·T14·T23에서 네 서버 프로젝트를 모두 새로 만든다 |

### 3.1 문서와 실제 코드의 차이

- `TestClient/README.md`에는 옛 `%LocalAppData%` 저장 경로가 남아 있다. 실제 코드는 `AppContext.BaseDirectory/SaveData.json`이다.
- 루트 README의 전체 서버 구조는 목표 구조다. 현재 LoginServer는 GameDB에 직접 접근한다.
- 루트 README가 연결하는 `docs/architecture-review.md`와 Gateway 문서가 연결하는 `GatewayServer/task.md`는 조사 당시 파일 목록에 없다. 해당 문서를 읽었다고 가정하지 않는다.
- `LoginServer/docs/db-schema.md`는 실제 DDL이 아니라 코드에서 역으로 추정한 문서다. 기존 DB에 그대로 DDL을 적용하지 않는다.
- Gateway의 `LoginResponse.Result=0`은 현재 토큰 인증 성공만 의미한다.

### 3.2 구현 전 외부 환경에서 확인할 정보

아래 정보는 소스만으로 확정할 수 없다. 소스 구현과 분리하여 검증 기록에 남긴다.

| 정보 | 확인 방법 | 확인되지 않은 동안의 처리 |
| --- | --- | --- |
| 기존 MySQL 테이블과 엔진 | 허용된 기존 DB에서 `SHOW CREATE TABLE`로 확인한다 | 기존 DB 증분 이전 검증을 미실행으로 기록한다. 신규 SQLite 개발 DB 구현은 진행한다 |
| 테스트 월드 ID와 Gateway 주소 | 개발 MasterDB의 World 행을 확인한다 | 설정 예시의 월드 1을 실제 값으로 단정하지 않는다 |
| 유효한 기본 외형 코드 | CharacterBasicLook의 Type별 Code와 Item 존재를 확인한다 | 0 또는 클라이언트 장비 인덱스를 넣지 않는다 |
| Redis 접속 정보 | 기존 설정 키의 의미를 읽고 개발용 값을 사용한다 | 접속 문자열·인증값을 문서나 출력에 복사하지 않는다 |
| 설치된 SDK와 패키지 API | `dotnet --info`, 로컬 프로젝트·패키지 메타데이터를 확인한다 | 이 문서의 의사코드를 컴파일 확인 없이 완성 코드로 취급하지 않는다 |

## 4. 파일 변경 지도

### 4.1 새 파일

| 파일 또는 디렉터리 | 책임 |
| --- | --- |
| `SharedProtocol/SharedProtocol.csproj` | 여러 서버와 클라이언트가 공유하는 순수 네트워크 DTO 라이브러리다 |
| `SharedProtocol/PacketHeader.cs` | 기존 헤더 포맷을 그대로 옮기고 길이 검사를 보강한다 |
| `SharedProtocol/PacketId.cs` | 공개 TCP 메시지 ID를 정의한다 |
| `SharedProtocol/GatewayErrorCode.cs` | 기존 TCP 오류 코드와 신규 Field 오류 코드를 정의한다 |
| `SharedProtocol/GatewayMessages.cs` | 기존 로그인 메시지와 신규 필드 입장 응답을 정의한다 |
| `SharedProtocol/FieldAdmissionDtos.cs` | Gateway와 FieldServer가 공유하는 내부 HTTP 요청·응답을 정의한다 |
| `TestClient/Networking/LoginApiClient.cs` | LoginServer HTTP 전송과 응답 오류 분류를 담당한다 |
| `TestClient/Networking/LoginApiDtos.cs` | HTTP API 계약에 맞는 클라이언트 DTO를 정의한다 |
| `TestClient/Networking/GatewayClient.cs` | TCP 연결, 프레임 수신, 송신 직렬화, 연결 해제를 담당한다 |
| `TestClient/Networking/ClientNetworkOptions.cs` | 공개 LoginServer 주소와 시간 제한을 읽는다 |
| `TestClient/Networking/NetworkResult.cs` | 성공·업무 오류·HTTP 오류·전송 오류를 구분한다 |
| `TestClient/Model/OnlineSession.cs` | 토큰·월드·온라인 캐릭터·입장 상태를 메모리에서 관리한다 |
| `TestClient/Model/OnlineCharacter.cs` | 서버 ID·닉네임·레벨·외형 정보를 보관한다 |
| `TestClient/Scenes/WorldSelectScene.cs` | 서버 월드 선택을 제공한다 |
| `TestClient/clientsettings.json` | 공개 HTTP 주소와 클라이언트 시간 제한의 기본값을 제공한다 |
| `LoginServer/Api/Dto/CharacterCreationDefaultsDto.cs` | 온라인 생성에 사용할 기본 외형 응답을 정의한다 |
| `LoginServer/Api/Controllers/CharacterCreationDefaultsController.cs` | 기본 외형 조회 API를 제공한다 |
| `LoginServer/Application/Services/CharacterCreationDefaultsService.cs` | 마스터에서 검증된 기본 외형을 얻는다 |
| `LoginServer/Domain/CharacterCreationDefaults.cs` | 기본 외형 8개 코드의 계층 독립 데이터 모델을 정의한다 |
| `GatewayServer/Field/FieldAdmissionProcessor.cs` | 전용 워커에서 내부 HTTP를 수행하고 결과를 세션 샤드로 돌려준다 |
| `GatewayServer/Field/FieldAdmissionHandler.cs` | 세션별 입장 상태·결과·시간 초과·퇴장을 처리한다 |
| `GatewayServer/Field/FieldAdmissionMonitor.cs` | 입장 시간 초과 이벤트와 임대 갱신 작업을 예약한다 |
| `FieldServer/FieldServer.csproj` | .NET 10 ASP.NET Core Web 프로젝트다 |
| `FieldServer/Program.cs` | 설정·DI·내부 API·정리 서비스를 등록한다 |
| `FieldServer/FieldOptions.cs` | 월드·채널·맵·시작 위치·임대·정원을 정의한다 |
| `FieldServer/Admissions/AdmissionRegistry.cs` | 입장 레코드와 계정/캐릭터 중복 검사를 관리한다 |
| `FieldServer/Admissions/AdmissionCleanupService.cs` | 만료 레코드를 주기적으로 정리한다 |
| `FieldServer/Api/AdmissionEndpoints.cs` | Join·Leave·RenewBatch를 처리한다 |
| `FieldServer/appsettings.json` | 비밀값을 제외한 개발 기본 설정을 둔다 |
| `FieldServer/README.md` | 역할, 실행, 제약, 내부 API를 설명한다 |
| `tests/ImplementationChecks/` | 아래 핵심 검증을 실행하는 로컬 콘솔 프로젝트를 둔다 |

`tests/ImplementationChecks`는 외부 테스트 프레임워크 없이 실패 시 0이 아닌 종료 코드를 반환하는 작은 실행 프로젝트로 시작한다. UI를 복제하는 테스트나 내부 필드 수만 검사하는 테스트는 만들지 않는다. Windows 클라이언트 코드를 검증하는 프로젝트이므로 타깃은 `net10.0-windows`로 둔다.

### 4.2 수정할 기존 파일

- LoginServer는 DTO·Controller 매핑, `IGameRepository`, `GameRepository`, 생성·삭제 서비스, 마스터 포트·구현체, 인증 미들웨어, 오류 enum, DI를 수정한다.
- Gateway는 `Program.cs`, 프로젝트 참조, `GatewayOptions`, `LoginHandler`, `UserManager`, `NetworkPacket`, `GatewayNetworkServer`와 기존 프로토콜 참조를 수정한다.
- TestClient는 프로젝트 참조, `GameClient`, `GameContext`, 기존 로그인·계정 생성·캐릭터 선택·생성·필드 씬을 수정한다.
- `CharacterStore`, `SaveManager`, `EquipmentScene`의 로컬 저장 규칙을 온라인 처리 때문에 바꾸지 않는다.
- 관련 README와 `LoginServer/docs/http-api.md`를 최종 구현과 일치시킨다.

## 5. 공유 TCP 계약

### 5.1 프로젝트 분리 방법

1. `SharedProtocol`을 `net10.0` 클래스 라이브러리로 만든다.
2. 현재 Gateway와 같은 `MemoryPack` `1.21.4`를 사용한다. 이 작업에서 버전 업그레이드를 함께 하지 않는다.
3. `PacketBase`, `LoginRequest`, `LoginResponse`, `ForceCloseNotification`을 속성 순서·타입까지 그대로 옮긴다.
4. 네임스페이스는 `SharedProtocol`로 통일하고 모든 참조를 수정한다.
5. Gateway 실행 프로젝트를 TestClient에서 참조하지 않는다. 양쪽이 `SharedProtocol`을 참조한다.
6. 서버 내부 이벤트 ID는 `GatewayServer/Protocol/InternalPacketId.cs`에 분리한다. 공개 프로토콜 라이브러리에 세션 객체나 Redis 결과 타입을 넣지 않는다.
7. 내부 이벤트에는 `ushort` 기반 `InternalPacketId`를 사용한다. Dispatcher의 등록 키를 `ushort`로 통일하고 `Map(PacketId, ...)`, `Map(InternalPacketId, ...)`가 동일 사전에 등록하도록 한다.
8. `NetworkPacket.Internal`도 `InternalPacketId`를 받도록 바꾼다. `PacketHeader.ReadId`는 raw `ushort`를 돌려주도록 바꾸고 호출부에서 명시적으로 분류한다.
9. 기존 `IsInternal` 검사를 유지한다. 외부 수신 ID가 8000 이상이면 연결을 종료한다.

헤더 helper의 최종 서명은 `ushort ReadId(byte[] packet)`, `void Write(byte[] packet, PacketId id, byte type = 0)`, `void WriteId(byte[] packet, ushort id)`로 정한다. 내부 이벤트 생성은 `WriteId(data, (ushort)internalId)`를 사용한다. `InternalStart=8000` 경계 상수는 Gateway 내부 프로토콜 파일에 둔다. 기존 프로토콜 파일을 지우기 전에 `rg`로 `GatewayServer.Protocol`, `PacketIdRange`, `ErrorCode`, `WriteId`의 사용처를 확인하고 모두 컴파일 가능한 참조로 수정한다.

### 5.2 헤더 규격

| 바이트 오프셋 | 길이 | 의미 |
| --- | --- | --- |
| 0 | 1 | MemoryPack이 생성한 객체 헤더 바이트다 |
| 1 | 2 | 전체 프레임 길이 `ushort`, little-endian이다 |
| 3 | 2 | 메시지 ID `ushort`, little-endian이다 |
| 5 | 1 | Type이며 이번에는 0이다 |
| 6 이후 | 가변 | 해당 메시지의 추가 직렬화 데이터다 |

**6바이트 헤더를 MemoryPack 결과 앞에 별도로 붙이지 않는다.** 메시지 전체를 MemoryPack으로 직렬화한 뒤 기존처럼 오프셋 1~5를 덮어쓴다. 역직렬화에도 헤더를 포함한 전체 프레임을 전달한다. 바이트 0을 임의 상수로 덮어쓰지 않는다.

송신 시 `6 <= data.Length <= 8192`와 `data.Length <= ushort.MaxValue`를 먼저 검사한다. 길이 검사 전 `ushort` 캐스팅으로 잘라내지 않는다. 수신 시에도 길이가 범위를 벗어나면 바디 배열을 만들기 전에 연결을 종료한다.

### 5.3 공개 메시지와 정확한 속성 순서

모든 메시지는 기존 `PacketBase`의 `ushort TotalSize`, `ushort Id`, `byte Type`을 상속한다.

| ID | 타입 | 상속 필드 다음의 속성 순서 |
| --- | --- | --- |
| 1002 | `LoginRequest` | `long AccountId`, `string EnterFieldToken`이다 |
| 1003 | `LoginResponse` | `short Result`다 |
| 1005 | `ForceCloseNotification` | `short Result`다 |
| 1101 | `FieldEnterResponse` | `short Result`, `long CharacterId`, `int WorldId`, `int ChannelId`, `int MapId`, `float SpawnX`, `float SpawnY`다 |

클라이언트가 별도의 필드 입장 TCP 요청을 보내지는 않는다. Gateway 인증 성공이 해당 세션의 Field 입장 시작 조건이다. `1101` 실패 응답에서는 식별자와 위치를 0으로 둔다.

`LoginResponse`에 필드를 추가하지 않는다. 인증 응답과 필드 입장 응답을 별도 메시지로 유지해야 이미 존재하는 인증 규격의 의미를 보존할 수 있다.

### 5.4 오류 코드

HTTP `ErrorCode`와 TCP `GatewayErrorCode`는 서로 다른 코드 공간이다. 한 enum으로 합치지 않는다.

| TCP 값 | 이름 | 의미 |
| --- | --- | --- |
| 0 | `None` | 성공이다 |
| 1001 | `InvalidEnterFieldToken` | 기존 값이며 인증 정보가 유효하지 않다 |
| 1002 | `AlreadyLoggedIn` | 기존 값이며 같은 세션의 중복 요청이다 |
| 1003 | `ServerFull` | 기존 값이며 Gateway 정원 초과다 |
| 1004 | `DuplicateSession` | 기존 값이며 세션 ID 중복이다 |
| 1005 | `TokenLookupFailed` | 기존 값이며 Redis 조회 장애다 |
| 1006 | `AccountAlreadyConnected` | 다른 세션에서 같은 계정이 접속 중이다 |
| 1007 | `WorldMismatch` | Gateway 담당 월드와 토큰의 월드가 다르다 |
| 1101 | `FieldUnavailable` | Field HTTP 통신 실패 또는 내부 인증 실패다 |
| 1102 | `FieldEntryRejected` | 필드 정원·채널·중복 입장 등의 업무 거절이다 |
| 1103 | `FieldEntryTimeout` | 입장 대기 제한을 초과했다 |
| 1104 | `FieldLeaseLost` | 입장 등록이 소실되거나 임대 갱신을 확인하지 못했다 |

패킷 ID `1101`과 오류 코드 `1101`은 서로 다른 필드다. 동일 숫자를 보고 혼동하지 않는다.

기존 HTTP 오류는 `None=0`부터 `CharacterMustacheCodeMisMatch=24`까지다. 새 값은 기존 끝에 명시적 숫자로 추가한다. 제안 값은 `InvalidWorld=25`, `CharacterCreationDefaultsUnavailable=26`이다. 기존 값을 중간 삽입으로 밀지 않는다.

## 6. HTTP 계약과 온라인 데이터

### 6.1 기존 API를 그대로 사용하는 부분

모든 요청은 POST와 `application/json`을 사용한다. JSON 필드명은 camelCase다. 다음 속성 목록은 기존 DTO에서 확인한 계약이다.

| 경로 | 요청 | 성공 응답 중 사용하는 값 |
| --- | --- | --- |
| `/CreateAccount` | `email`, `password`다 | `result`다 |
| `/Login` | `email`, `password`다 | `result`, `accountId`, `authToken`이다 |
| `/WorldList` | `accountId`, `authToken`이다 | `result`, `worldList[{id,name}]`이다 |
| `/CharacterList` | 인증 필드와 `worldId`다 | `result`, `characterInfoList`, `characterLookList`다 |
| `/CreateCharacter` | 인증 필드, `worldId`, `createCharacterInfo`다 | `result`다 |
| `/DeleteCharacter` | 인증 필드, `worldId`, `nickName`이다 | `result`다 |
| `/EnterField` | 인증 필드, `worldId`, `nickName`이다 | `result`, `enterFieldToken`, `worldAddressIp`, `worldAddressPort`다 |

`worldAddressPort`는 현재 **문자열**이다. DTO를 임의로 정수로 바꾸지 않는다. 클라이언트는 `int.TryParse`와 1~65535 범위 검사에 성공한 뒤 TCP에 전달한다.

### 6.2 캐릭터 목록 수정

`CharacterInfo`에 `long CharacterId`를 추가한다. `CharacterListController.Post`의 기본 정보 매핑에서 `character.CharacterId`를 넣는다. DB 조회는 이미 CharacterId를 읽고 있으므로 이 작업을 위한 새 DB 컬럼은 필요하지 않다.

변경 후 응답 예시는 다음과 같다. ID와 외형 코드의 숫자는 구조 설명용이며 실제 마스터 유효성을 보장하는 값이 아니다.

```json
{
  "result": 0,
  "characterInfoList": [
    { "characterId": 101, "level": 1, "nickName": "검증캐릭터" }
  ],
  "characterLookList": [
    { "characterId": 101, "eye": 0, "hairStyle": 301,
      "mustache": 701, "cloak": 401, "pants": 601,
      "dress": 501, "armor": 101, "helmet": 201 }
  ]
}
```

클라이언트 매핑 규칙은 다음과 같다.

1. 기본 목록의 CharacterId가 0 이하이거나 중복이면 계약 오류로 처리한다.
2. 외형 목록을 CharacterId로 인덱싱한다. 중복 ID가 있으면 계약 오류로 처리한다.
3. 두 배열의 같은 인덱스가 같은 캐릭터라는 가정을 하지 않는다.
4. 외형이 없으면 기본 미리보기를 사용한다. 목록 전체를 예외로 중단하지 않는다.
5. 서버 외형 코드 101 등을 로컬 장비 인덱스 1~3으로 직접 변환하지 않는다.
6. `OnlineCharacter`는 `CharacterId`, `NickName`, `Level`, 외형 DTO와 표시용 `Character Preview`를 보관한다.
7. Preview는 공통 기본 캐릭터이며 서버 성별·직업을 의미하지 않는다. UI에는 성별·직업 대신 레벨을 표시한다.
8. 목록은 CharacterId 오름차순으로 정렬한다. 정렬과 무관하게 선택 유지에는 ID를 사용한다.

### 6.3 기본 외형 조회 API 추가

클라이언트는 서버 마스터 코드를 알 수 없으므로 유효한 코드 집합을 서버에서 받아야 한다. 마스터 전체 공개 대신 다음 API 하나만 추가한다.

```text
POST /CharacterCreationDefaults
요청: long accountId, string authToken
응답: int result, CharacterCreationDefaults defaults
defaults: int eye, hairStyle, mustache, cloak, pants, dress, armor, helmet
```

구현 절차는 다음과 같다.

1. 기존 인증 미들웨어를 통과시키며 익명 예외 경로에 추가하지 않는다.
2. `IMasterDataProvider`에 `TryGetCharacterCreationDefaults(out CharacterCreationDefaults defaults)`를 추가한다. 이 타입은 Domain에 두고 API DTO와 분리한다.
3. CharacterBasicLook에서 Type 1~7별로 Code 오름차순 첫 번째 유효 항목을 선택한다.
4. 각 코드는 마스터 Item에도 있어야 한다. 생성 시 CharacterItem에 삽입되므로 외형 테이블에만 있는 코드를 선택하지 않는다.
5. Type 매핑은 Armor=1, Helmet=2, HairStyle=3, Cloak=4, Dress=5, Pants=6, Mustache=7이다.
6. 현재 Eye의 타입 검증 체계는 없으므로 `Eye=0`으로 정한다. 별도 Eye 마스터를 추측하여 만들지 않는다.
7. 7개 타입 중 하나라도 유효 항목이 없으면 `CharacterCreationDefaultsUnavailable`을 반환한다.
8. 반환 전 기존 `ValidateCharacterLook`와 동일한 규칙으로 한 번 검증한다.
9. 서비스는 마스터 포트를 호출하고 Controller는 DTO 매핑만 한다.
10. 클라이언트는 이 응답을 현재 로그인 세션 동안만 캐시한다. 서버에서 생성 요청이 실패하면 그 실패를 그대로 표시한다.

`CreateCharacterInfo`의 이름 필드 JSON은 `nickname`이며 Delete/EnterField 요청 필드는 `nickName`이다. `JsonSerializerDefaults.Web`를 사용하되 C# DTO 속성 이름을 각 계약에 맞춘다.

### 6.4 클라이언트 입력과 오류 처리

- 온라인 이메일 입력은 최대 50자다. 기존 16자 공통 제한을 온라인 이메일에 적용하지 않는다.
- 비밀번호는 최대 30자다. 비밀번호에 `Trim()`을 적용하지 않는다.
- 온라인 닉네임은 공백 제거 후 1~8자다. 현재 서버의 실제 제한은 8이며 오류 문자열의 18은 잘못된 설명이다. 서버 오류 문자열도 8로 수정한다.
- IME 조합 문자열은 화면 표시용이다. 확정되지 않은 문자열을 요청에 붙이지 않는다.
- HTTP 200이어도 `result != 0`이면 실패다.
- `result`가 아예 없는 JSON을 성공 0으로 처리하지 않는다. 클라이언트 응답 DTO의 Result를 nullable로 두거나 명시적으로 필수 필드를 확인한다.
- HTTP 400은 검증 오류다. ProblemDetails의 `errors`가 있으면 사용자 입력과 관련된 첫 메시지를 표시한다.
- HTTP 500 등은 HTTP 오류다. HTML 오류 페이지를 DTO로 역직렬화하려 하지 않는다.
- 네트워크 예외·시간 초과·사용자 취소는 서로 구분한다. 사용자가 씬을 나가서 취소한 요청은 오류 창을 띄우지 않는다.
- 알 수 없는 업무 코드는 `요청에 실패했다. 오류 코드: N`으로 표시한다.
- 비밀번호, AuthToken, EnterFieldToken, 전체 로그인 응답은 로그나 세이브에 저장하지 않는다.

## 7. LoginServer 선행 수정

### 7.1 캐릭터 생성 트랜잭션

수정 대상은 `IGameRepository`, `GameRepository`, `CreateCharacterService`다.

현재 서비스의 `InsertCharacter → InsertCharacterItem → InsertCharacterLook`는 서로 다른 연결에서 실행되며 오류 코드를 덮어쓴다. 서비스에서 수동 DELETE로 보상하는 구조를 유지하지 않는다.

새 포트의 의도는 다음과 같다.

```csharp
Task<(ErrorCode ErrorCode, long CharacterId)> CreateCharacterWithDefaults(
    long accountId, int worldId, CreateCharacterInfo info);
```

구현 순서는 다음과 같다.

1. 서비스에서 null 입력, 닉네임 길이, 월드 존재, 외형 유효성을 확인한다.
2. DI로 받은 연결 팩터리에서 해당 월드의 DbConnection 하나를 만들고 연다. 저장소에서 MySqlConnection을 직접 생성하지 않는다.
3. 같은 연결에서 선택된 DB 전략으로 쓰기 트랜잭션을 시작한다. SQLite는 19.8절의 쓰기 직렬화 규칙을 적용한다.
4. 기존 마스터 초기 스탯을 사용하여 Character를 삽입하고 ID를 얻는다.
5. 같은 연결·같은 트랜잭션으로 기존 7개 코드의 CharacterItem을 삽입한다.
6. 같은 연결·같은 트랜잭션으로 CharacterLook을 삽입한다.
7. 세 저장이 모두 성공하면 Commit 후 성공과 CharacterId를 반환한다.
8. 어느 단계든 예외가 나면 Rollback하고 `CreateCharacterFailException`을 반환한다.
9. Rollback 자체가 실패하면 원래 예외와 롤백 예외를 각각 기록하고 `CreateCharacterRollbackFail`을 반환한다.
10. 서비스는 저장소 결과를 그대로 반환한다. 실패 후 성공 로그를 남기지 않는다.

SqlKata 호출마다 실제 transaction 인자를 전달해야 한다. 연결에 트랜잭션을 열기만 하고 쿼리에 넘기지 않는 구현은 허용하지 않는다. 구체적인 오버로드는 프로젝트가 참조하는 SqlKata.Execution 4.0.1 API를 확인하여 사용한다. 코드 예시를 맞추기 위해 라이브러리 버전을 올리지 않는다.

기존 분할 Insert·롤백용 Delete 메서드는 참조를 검색한 뒤 사용처가 없어진 것만 제거한다. 다른 작업이 이미 추가한 사용처를 지우지 않는다. 실제 rollback은 세 DB에서 검증하며 MySQL에서는 InnoDB를 사용한다. SQLite 검증에 MySQL 서버 설치를 선행 조건으로 두지 않는다.

이번 범위에서는 서버의 최대 캐릭터 개수 제한을 새로 도입하지 않는다. 현재 서버에는 최대 3개라는 계약이 없으므로 온라인 UI는 아래 페이지 규칙으로 서버 목록 전체를 표시한다.

### 7.2 목록과 삭제

`GetCharacterList`에는 `.Where("IsDelete", 0)`을 추가한다. 기존 `.WhereNot("IsStatus", 1)`은 의미를 확정할 근거가 없으므로 유지한다. 삭제 플래그를 대체하는 조건으로 사용하지 않는다.

`ValidCharacterId`에는 `IsDelete=0` 조건을 추가한다. 조회 결과가 없으면 `CharacterNotExist`, 소유자가 다르면 `AccountIdMismatch`를 반환한다.

`MarkCharacterDeleted`는 다음처럼 구현한다.

1. 같은 연결에서 트랜잭션을 시작한다.
2. Nickname, AccountId, IsDelete=0으로 캐릭터를 조회하고 DB별 쓰기 전략으로 경쟁 변경을 막는다. MySQL·PostgreSQL 행 잠금과 SQLite의 쓰기 트랜잭션 차이는 19.8절에 따른다. SQL은 파라미터를 사용한다.
3. 행이 없으면 변경 없이 `CharacterNotExist`를 반환한다.
4. 얻은 CharacterId를 기준으로 Character.IsDelete, CharacterLook.IsDelete, CharacterItem.Status를 갱신한다.
5. 모두 성공한 경우에만 Commit한다. 하나라도 실패하면 Rollback하고 `DeleteCharacterFail`을 반환한다.
6. 사전 소유자 검사가 이미 있더라도 실제 변경 쿼리의 소유자 조건을 생략하지 않는다.

삭제된 닉네임 재사용 정책은 현재 DB 고유 제약에 따른다. 이 작업에서 닉네임을 임의로 바꾸거나 삭제 행을 하드 DELETE하여 재사용을 허용하지 않는다.

### 7.3 월드 및 인증 미들웨어의 최소 수정

1. `IMasterDataProvider`와 구현체에 `TryGetWorldInfo(int worldId, out MasterWorldData world)`를 추가한다.
2. 월드를 받는 캐릭터 목록·생성·삭제·입장 서비스의 저장소 호출 전에 존재 여부를 검사한다. 없으면 `InvalidWorld`를 반환한다.
3. `PkCreateCharacterReq.WorldId`의 하드코딩 `[Range(1,2)]`는 양수 검사로 바꾸고 실제 존재 여부는 서비스에서 검사한다.
4. `/EnterField`는 월드 주소와 포트의 유효성을 확인한 후 Redis의 입장 정보를 변경한다. 잘못된 월드 설정 때문에 토큰 상태만 바뀌지 않게 한다.
5. `CheckAuthenticatedUser.Invoke`의 JSON 파싱은 `using`으로 수명을 관리하고 잘못된 JSON을 검증 실패로 종료한다.
6. 중복 요청 잠금을 얻은 뒤 `_next` 호출은 `try/finally`로 감싸 기존 해제 호출이 예외 경로에서도 실행되게 한다.
7. 이 변경만으로 기존 30초 Redis 잠금의 소유권·만료 경쟁이 해결됐다고 주장하지 않는다. 이번 클라이언트는 인증 HTTP 요청을 한 번에 하나씩 보낸다.
8. Redis 전체 키 삭제나 사용자 전체 세션 초기화를 장애 복구 방법으로 추가하지 않는다.

## 8. TestClient 구현

### 8.1 설정과 세션 소유권

`clientsettings.json`의 제안 기본값은 다음과 같다.

```json
{
  "loginServerBaseUrl": "http://127.0.0.1:11500",
  "httpTimeoutSeconds": 10,
  "gatewayConnectTimeoutSeconds": 5,
  "gatewayLoginTimeoutSeconds": 12,
  "fieldEntryTimeoutSeconds": 8,
  "maxPacketLength": 8192
}
```

이 파일은 `CopyToOutputDirectory=PreserveNewest`로 복사한다. 상대 경로는 `AppContext.BaseDirectory`를 기준으로 읽는다. HTTP 주소 형식과 양수 시간 제한을 시작 시 검증한다. 파일이 없으면 위 기본값을 사용하며 비밀값은 포함하지 않는다.

온라인 여부는 기존 `Ctx.Store.ClientOnly`를 사용한다. true면 네트워크 서비스에 연결을 요청하지 않는다. false면 항상 로그인 화면에서 시작한다. 온라인 모드에서 `field`, `equip`, `select` 시작 인자로 인증을 우회하지 않는다.

`GameContext`에 다음 서비스를 추가한다.

```text
LoginApiClient LoginApi
GatewayClient Gateway
OnlineSession Online
ClientNetworkOptions NetworkOptions
```

OnlineSession의 필드는 다음과 같다.

```text
long Generation                 로그인 수명 구분용 증가값이다
long AccountId
string AuthToken
List<WorldSummaryDto> Worlds
int? SelectedWorldId
List<OnlineCharacter> Characters
long? SelectedCharacterId
CharacterCreationDefaultsDto CreationDefaults
OnlineConnectionState State
FieldEnterResponse FieldEntry
```

비밀번호는 OnlineSession에 넣지 않는다. 필드 토큰은 입장 요청 작업의 지역 변수로만 사용한다. `Reset()`은 Gateway를 닫은 뒤 Generation을 증가시키고 온라인 정보를 지운다. 로컬 `Store.Characters`나 `SaveData.json`을 지우지 않는다.

`GameClient`가 서비스 수명을 소유한다. 씬마다 HttpClient나 GatewayClient를 새로 만들지 않는다. 프로그램 종료 시 현재 씬 Leave, 온라인 작업 취소, TCP Dispose, HttpClient Dispose, 기존 그래픽 리소스 정리를 수행한다.

### 8.2 게임 스레드를 멈추지 않는 비동기 처리

MonoGame `Update`와 `Draw`는 동기 메서드로 유지한다. `async void Update`, `.Wait()`, `.Result`로 HTTP 완료를 기다리는 구현을 하지 않는다.

각 온라인 작업이 있는 씬은 다음 상태를 갖는다.

```text
CancellationTokenSource _requestCancellation
Task<작업결과타입> _pendingRequest
bool _isLeaving
long _sessionGenerationAtStart
string _errorMessage
```

처리 순서는 다음과 같다.

1. Enter에서 취소 소스를 만들고 현재 Generation을 캡처한다.
2. 클릭 시 진행 중 작업이 없을 때만 비동기 메서드를 호출하여 Task를 필드에 저장한다.
3. 이 메서드는 데이터를 반환할 뿐 씬·SpriteBatch·캐릭터 목록을 직접 수정하지 않는다.
4. 다음 Update에서 Task 완료 여부를 확인한다.
5. 완료된 Task에만 `GetAwaiter().GetResult()`를 호출한다. 예외·취소를 여기서 관찰한다.
6. 현재 씬이 떠났거나 Generation이 달라졌으면 결과를 적용하지 않는다.
7. 성공 데이터 적용과 `Scenes.Change`는 게임 스레드에서만 수행한다.
8. Leave에서 취소 요청을 보내고 입력·IME 구독을 해제한다.
9. 떠난 씬의 Task도 예외가 방치되지 않도록 전송 계층에서 예외를 결과로 변환한다. Task 필드를 단순 폐기하여 미관찰 예외를 만들지 않는다.

작업 진행 중에는 같은 작업 버튼과 충돌하는 생성·삭제·입장 버튼을 함께 비활성화한다. 그리기, 창 이동, 취소는 계속 가능해야 한다. 이전 씬의 늦은 HTTP 성공 때문에 사용자가 로그인 화면으로 돌아온 뒤 다시 필드로 이동하는 일이 없어야 한다.

### 8.3 LoginApiClient

공개 메서드는 API별 구체적 메서드로 둔다.

```text
CreateAccountAsync(email, password, cancellationToken)
LoginAsync(email, password, cancellationToken)
GetWorldListAsync(accountId, authToken, cancellationToken)
GetCharacterListAsync(accountId, authToken, worldId, cancellationToken)
GetCharacterCreationDefaultsAsync(accountId, authToken, cancellationToken)
CreateCharacterAsync(accountId, authToken, worldId, info, cancellationToken)
DeleteCharacterAsync(accountId, authToken, worldId, nickName, cancellationToken)
EnterFieldAsync(accountId, authToken, worldId, nickName, cancellationToken)
```

중복되는 POST/JSON 처리는 private 공통 메서드 하나로 모은다. 공개 generic repository나 플러그인 구조를 만들지 않는다. HttpClient와 JsonSerializerOptions를 재사용한다. 요청 취소 토큰과 시간 제한을 연결한다.

인증이 필요한 요청을 동시에 보내면 현재 서버의 중복 요청 방지 키와 충돌하므로 로그인 이후 후속 요청을 순차 실행한다. 예를 들어 캐릭터 생성 직후 목록 새로고침은 생성 응답을 받은 다음에 보낸다.

테스트를 위해 `LoginApiClient` 생성자가 HttpClient를 받을 수 있게 한다. 네트워크 오류 분류는 전송 계층의 결과 값으로 반환하고 UI 문구는 씬에서 정한다.

### 8.4 로그인·계정 생성·월드 선택

`LoginScene`의 온라인 로그인 처리 순서는 다음과 같다.

1. 이메일과 비밀번호를 검증한다.
2. 이전 Gateway 연결과 온라인 상태를 정리한다.
3. `/Login`을 호출한다.
4. 성공 응답의 accountId가 양수이고 authToken이 비어 있지 않은지 확인한다.
5. 같은 작업 안에서 `/WorldList`를 이어서 호출한다.
6. 두 요청이 모두 성공하면 게임 스레드에서 OnlineSession을 채우고 WorldSelectScene으로 전환한다.
7. 월드 조회만 실패한 경우 로그인 화면에서 오류를 보여주고 재시도 시 로그인부터 다시 수행한다.
8. 비밀번호 필드를 성공 후 비운다.

`AccountCreateScene`은 `/CreateAccount`가 성공한 경우에만 로그인 씬으로 돌아간다. 성공 안내와 이메일은 전달할 수 있으나 비밀번호는 전달하지 않는다. 실패하면 입력 화면을 유지한다. 기존 로컬 모드의 동작은 그대로 유지한다.

`WorldSelectScene`은 `worldList`를 ID 오름차순으로 표시한다. 목록이 비면 선택 버튼을 비활성화하고 안내를 표시한다. 월드가 하나여도 그 월드를 표시하고 선택하게 하여 UI 동작을 일관되게 유지한다. 선택하면 SelectedWorldId를 저장하고 캐릭터 목록을 조회한 뒤 선택 씬으로 이동한다.

### 8.5 캐릭터 선택·생성·삭제

온라인 선택 화면은 로컬 Store 대신 Online.Characters를 읽는다. 기존 렌더러에는 해당 온라인 캐릭터의 Preview만 전달한다. 선택·삭제·입장에는 Preview.Name 대신 원래 OnlineCharacter의 ID와 NickName을 사용한다.

온라인 목록 페이지는 한 페이지에 기존 카드 3개를 사용한다.

- 서버 캐릭터가 3개보다 많으면 이전/다음 버튼으로 전체 목록을 표시한다.
- 생성용 빈 슬롯 하나를 목록 끝에 논리적으로 붙인다. 총 페이지 수는 `max(1, ceil((count + 1) / 3.0))`이다.
- 예를 들어 3개가 있으면 2페이지 첫 카드가 빈 생성 슬롯이다.
- 생성 버튼은 그 빈 생성 슬롯을 선택했을 때 활성화한다. 나머지 빈 카드가 있으면 동일한 생성 동작을 제공해도 된다.
- 로컬 모드는 기존 최대 3개 규칙을 유지한다. 온라인에 서버가 보장하지 않는 최대 3개를 표시하지 않는다.

온라인 생성 순서는 다음과 같다.

1. 기본 외형 캐시가 없으면 `/CharacterCreationDefaults`를 조회한다.
2. 성공 전에는 생성 버튼을 비활성화한다.
3. 온라인에서는 성별·직업 선택 UI를 숨기고 공통 기본 미리보기와 이름 입력을 보여준다.
4. 사용자가 확정한 이름과 받은 8개 외형 필드로 CreateCharacterInfo를 구성한다.
5. `/CreateCharacter`를 호출한다.
6. 성공하면 `/CharacterList`를 다시 조회한다. 클라이언트가 가짜 CharacterId를 생성하지 않는다.
7. 목록 갱신까지 성공하면 선택 씬으로 돌아가 새 닉네임의 캐릭터를 선택한다.
8. 생성은 성공했으나 목록 재조회가 실패하면 `생성은 완료되었다. 목록을 다시 불러와야 한다`고 표시하고 재조회 버튼을 제공한다. 생성 요청을 자동 재전송하지 않는다.

온라인 삭제는 선택한 캐릭터의 NickName과 현재 WorldId로 요청한다. 성공 후 목록을 새로 읽는다. 실패하면 표시 목록에서 먼저 제거하지 않는다. 응답이 시간 초과되어 실제 삭제 여부를 모르는 경우 목록 재조회로 확인한다. 생성·삭제의 네트워크 시간 초과를 자동 재시도로 해결하지 않는다.

### 8.6 GatewayClient TCP 수신과 송신

`GatewayClient`는 .NET TcpClient/NetworkStream을 사용한다. MonoGame 또는 SuperSocketLite 서버 타입에 의존하지 않는다.

수신은 다음 알고리즘으로 구현한다.

```text
연결마다 하나의 수신 루프를 시작한다.
6바이트를 정확히 채울 때까지 ReadAsync를 반복한다.
  Read가 0이면 정상 EOF로 연결 종료를 처리한다.
TotalSize를 little-endian으로 읽는다.
6 미만 또는 MaxPacketLength 초과면 연결을 종료한다.
TotalSize 크기의 배열을 만들고 읽은 헤더를 복사한다.
나머지 바이트를 정확히 채울 때까지 ReadAsync를 반복한다.
전체 프레임을 ID에 맞는 MemoryPack 타입으로 역직렬화한다.
허용 응답 ID·Type=0·역직렬화 성공·필수 값 조건을 확인한다.
파싱된 불변 결과를 완료 대기자 또는 수신 이벤트 큐에 전달한다.
다음 프레임의 헤더를 읽는다.
```

한 번의 Read가 한 패킷이라는 가정을 하지 않는다. 한 번에 두 프레임이 도착해도 각 프레임을 정확히 분리한다. 수신 루프에서 Scenes.Change를 호출하지 않는다.

공개 동작은 다음 수준으로 제한한다.

```text
ConnectAsync(host, port, cancellationToken)
AuthenticateAsync(accountId, enterFieldToken, cancellationToken)
WaitForFieldEntryAsync(cancellationToken)
TryDequeueEvent(out GatewayEvent networkEvent)
Disconnect()
Dispose()
```

각 연결은 증가하는 ConnectionGeneration을 갖는다. 이전 연결의 수신 오류가 새 연결의 완료 대기자를 실패시키지 않게 한다. LoginResponse와 FieldEnterResponse 완료 대기자는 요청을 보내기 전에 준비한다. 같은 Read 안에서 두 응답이 연달아 도착해도 Field 응답을 잃지 않아야 한다.

송신은 `SemaphoreSlim` 하나로 직렬화한다. 실제 송신은 인증 패킷 하나뿐이지만 Dispose·취소와의 경합을 일관되게 처리한다. 완료 대기자는 비동기 continuation 실행 옵션을 사용하여 수신 루프 안에서 게임 로직이 실행되지 않게 한다.

ForceClose, EOF, 손상 응답은 모든 미완료 대기자를 실패시키고 연결 해제 이벤트를 한 번만 발생시킨다. Dispose는 여러 번 호출해도 안전해야 한다. 수신 작업의 종료 예외를 관찰한다.

### 8.7 필드 입장 상태 전이

OnlineConnectionState는 다음 값만 둔다.

| 상태 | 진입 조건 | 다음 상태 |
| --- | --- | --- |
| `LoggedOut` | 초기·로그아웃·실패 후 초기화다 | HTTP 로그인 성공 시 `CharacterSelection`이다 |
| `CharacterSelection` | 인증·월드·캐릭터 목록이 준비되었다 | 입장 클릭 시 `IssuingFieldToken`이다 |
| `IssuingFieldToken` | `/EnterField`를 호출한다 | 성공 시 `ConnectingGateway`다 |
| `ConnectingGateway` | TCP 연결을 수행한다 | 성공 시 `AuthenticatingGateway`다 |
| `AuthenticatingGateway` | 1002를 보내고 1003을 기다린다 | 성공 시 `WaitingForField`다 |
| `WaitingForField` | 1101을 기다린다 | 성공 시 `InField`다 |
| `InField` | Field 등록 확인과 위치를 받았다 | 나가기·해제 시 `LoggedOut`이다 |

WorldSelectScene은 CharacterSelection 상태 안의 화면으로 취급한다. 별도의 복잡한 범용 상태 머신 라이브러리를 넣지 않는다.

입장 작업은 `/EnterField → Connect → Authenticate → WaitForFieldEntry`를 하나의 순차 Task로 구현한다. 성공 결과만 Update에서 Online.FieldEntry에 저장하고 FieldScene을 연다.

1101 성공 시 CharacterId와 WorldId가 선택값과 같은지 확인한다. ChannelId가 양수, MapId가 1, SpawnX/Y가 유한수이며 맵 범위와 통행 가능한 위치 안에 있는지도 확인한다. 일치하지 않으면 계약 오류로 연결을 종료한다.

실패·취소가 `/EnterField` 이후에 일어났다면 TCP를 닫고 OnlineSession을 초기화하여 로그인 화면으로 돌아간다. 기존 HTTP 토큰으로 `/EnterField`를 반복 호출하면 `DuplicatedLogin`에 걸릴 수 있으므로 자동 재호출하지 않는다. 로그인 화면에서 `입장 연결에 실패했다. 다시 로그인해야 한다`는 문구와 원인을 표시한다.

### 8.8 FieldScene과 기존 기능 보존

1. 기존 로컬 생성자는 유지하고 온라인 입장 결과를 받는 생성자 또는 명확한 팩터리를 추가한다.
2. `Enter()`에서 로컬 모드는 기존 위치, 온라인 모드는 서버 SpawnX/Y를 사용한다.
3. 현재 샘플 맵 크기 40×24, 타일 크기 64를 그대로 사용한다.
4. 서버의 기본 시작 위치는 `(1312, 896)`이다. 이는 기존 `20*64+32`, `14*64`와 같다.
5. 온라인 Update에서는 WASD 이동과 장비 화면 전환을 실행하지 않는다. F1 충돌 표시와 카메라·캐릭터 렌더링은 유지한다.
6. 온라인 화면에는 `온라인 필드 입장 확인 · 이동은 아직 지원하지 않는다`는 안내를 표시한다.
7. 온라인 뒤로 가기는 Gateway를 닫고 로그인 화면으로 이동한다. 기존 토큰을 가진 캐릭터 선택으로 돌아가지 않는다.
8. 로컬 뒤로 가기와 장비 변경은 기존 동작을 유지한다.
9. GameClient.Update는 온라인 연결 해제 이벤트를 확인한다. InField에서 해제되면 온라인 상태를 정리하고 원인을 가진 로그인 화면으로 이동한다.
10. 의도적 Disconnect에서 발생한 이벤트가 방금 정리한 새 화면에 중복 오류를 띄우지 않게 ConnectionGeneration과 종료 이유를 확인한다.

## 9. Gateway 인증과 사용자 상태

### 9.1 입력 검증 순서

`LoginHandler.HandleLoginRequest`는 다음 순서를 따른다.

1. 전체 프레임을 `LoginRequest`로 역직렬화한다. null 또는 손상 데이터이면 기존 Dispatcher 예외 처리로 연결을 종료한다.
2. AccountId가 0 이하이거나 EnterFieldToken이 null·빈 문자열·공백이면 `InvalidEnterFieldToken`을 반환하고 연결을 종료한다.
3. 정상 입력에 대해서만 기존 로그인 완료·pending 중복 검사를 수행한다.
4. 아직 진행 중 요청이 없으면 pending을 등록하고 RedisProcessor에 조회 요청을 넣는다.
5. RedisProcessor가 종료 중이거나 큐 추가가 거절되면 pending을 해제하고 `TokenLookupFailed`를 반환한다.
6. 기존 `_pendingLogins`에 넣고 나서 역직렬화에 실패하여 표식만 남는 순서를 피한다.

`HandleTokenLookupResult`는 다음 조건을 모두 확인한다.

```text
현재 세션에 대응하는 pending 요청이 존재한다.
현재 연결이 살아 있다.
Redis 조회 자체가 성공했다.
UserInfo가 존재한다.
UserInfo.AccountId == 요청 AccountId다.
UserInfo.CharacterId > 0이다.
UserInfo.NickName이 비어 있지 않다.
UserInfo.AuthTokenForField가 비어 있지 않다.
UserInfo.AuthTokenForField == 요청 EnterFieldToken이다.
UserInfo.Status == 1이다.
UserInfo.WorldId == GatewayOptions.WorldId다.
UserInfo.FieldChannelNum > 0이다.
```

월드 불일치는 `WorldMismatch`, Redis 장애는 `TokenLookupFailed`, 나머지 인증 데이터 오류는 `InvalidEnterFieldToken`으로 반환한다. 채널 0을 클라이언트 편의를 위해 1로 자동 보정하지 않는다. 검증용 캐릭터의 실제 ChannelNum을 개발 DB에서 확인한다.

이 중간 단계의 검증은 필드 토큰의 일회성 소비 구현이 아니다. 토큰은 기존처럼 Redis 값과 비교한다. 같은 계정의 동시 연결 방어는 아래 Gateway 등록과 Field 등록이 담당한다. 여러 Gateway의 계정 임대와 ticket 일회 소비는 필수 Task T16에서 이 부분을 교체하여 구현한다.

### 9.2 UserManager 자료구조

ConnectedUser를 다음 정보를 가진 불변 record로 확장한다.

```text
long AccountId
long CharacterId
string NickName
int WorldId
int ChannelId
```

세션 간 계정 중복을 막아야 하므로 두 사전의 갱신을 원자적으로 처리한다. 이번 규모에서는 하나의 짧은 `lock`이 가장 단순하다.

```text
object _gate
Dictionary<string, ConnectedUser> _usersBySession
Dictionary<long, string> _sessionByAccount
```

Add는 lock 안에서 다음 순서로 처리한다.

1. 같은 sessionId가 있으면 DuplicateSession을 반환한다.
2. 같은 AccountId가 있으면 AccountAlreadyConnected를 반환한다.
3. `_usersBySession.Count >= MaxConnectionNumber`이면 ServerFull을 반환한다.
4. 두 사전에 같이 넣고 성공을 반환한다.

Remove는 lock 안에서 세션을 제거한 경우에만 그 사용자의 계정 인덱스를 제거한다. 다른 새 세션을 실수로 제거하지 않도록 인덱스 값이 현재 sessionId인지도 확인한다. Find도 같은 lock 안에서 불변 record를 반환한다.

기존 `_count`와 Interlocked는 이 구조로 바꾸면 필요하지 않다. 두 사전과 별도 카운터를 함께 유지하여 세 값을 맞추는 구조로 만들지 않는다. lock 안에서 로그·소켓 전송·Redis·HTTP를 수행하지 않는다.

### 9.3 인증 성공과 입장 시작

1. UserManager.Add가 성공하면 기존 `LoginResponse(None)`을 전송한다.
2. 이어서 `FieldAdmissionHandler.Begin(sessionId, connectedUser)`를 같은 패킷 샤드에서 호출한다.
3. 클라이언트는 아직 필드 화면을 열지 않는다.
4. Add가 실패하면 Field 요청을 만들지 않는다.
5. ServerFull은 기존처럼 알림만 보내고 끝내지 말고 실제 `ClientConnectionRegistry.Close`도 호출한다. 전송 실패 또는 EOF도 클라이언트 종료 경로로 처리된다.
6. 종료 직전 응답이 상대방에게 반드시 도착한다고 가정하지 않는다. 클라이언트는 응답 또는 연결 종료 어느 쪽으로도 대기를 끝낼 수 있어야 한다.

## 10. 내부 Field HTTP 계약

### 10.1 통신 범위와 인증

FieldServer는 개발 기본값으로 `127.0.0.1:11600`에만 바인딩한다. LoginServer의 인증 미들웨어를 복사하지 않는다. 아래 세 경로는 Gateway 전용이며 클라이언트에 주소나 인증키를 전달하지 않는다.

Gateway와 FieldServer는 같은 `X-Internal-Key` 값을 환경변수로 받는다.

```text
Gateway__FieldInternalKey
Field__InternalKey
```

설정이 없거나 공백이면 시작을 실패시킨다. 인증키를 저장소 appsettings에 기본 문자열로 넣지 않는다. 헤더가 없거나 틀리면 HTTP 401을 반환하고 레지스트리를 변경하지 않는다. 키를 로그에 기록하지 않는다. 외부 호스트 배치는 이 문서의 로컬 단일 토폴로지 검증 이후 별도 설정 작업으로 다룬다.

### 10.2 공통 식별자

- Gateway 프로세스 시작마다 `GatewayInstanceId = Guid.NewGuid().ToString("N")`를 만든다.
- 세션의 필드 입장 시도마다 `AdmissionId = Guid.NewGuid().ToString("N")`를 새로 만든다.
- Gateway의 SuperSocket SessionId는 프로세스 내부 라우팅 키다.
- Field 저장 키는 `(GatewayInstanceId, AdmissionId)`다.
- AccountId·CharacterId만으로 퇴장시키지 않는다. 이전 세션의 늦은 퇴장이 새 세션을 지울 수 있기 때문이다.
- GUID 문자열은 양쪽에서 N 형식으로 검증한다. 임의의 무제한 문자열을 식별자로 받아들이지 않는다.

### 10.3 Join

```text
POST /internal/field/join
Header: X-Internal-Key

JoinRequest
  string gatewayInstanceId
  string admissionId
  long accountId
  long characterId
  string nickName
  int worldId
  int channelId

JoinResponse
  int result
  string gatewayInstanceId
  string admissionId
  long characterId
  int worldId
  int channelId
  int mapId
  float spawnX
  float spawnY
```

내부 result는 `0=성공`, `1=잘못된 요청/입장 식별 충돌`, `2=월드·채널 불일치`, `3=계정 또는 캐릭터 중복`, `4=정원 초과`로 고정한다. 공유 enum `FieldAdmissionResult`로 정의하고 HTTP와 공개 TCP 오류에 같은 enum을 사용하지 않는다.

JSON 파싱·필수 값 검증 실패는 HTTP 400이다. 정상 요청에 대한 업무 거절은 HTTP 200 + result다. 오류 응답도 gatewayInstanceId와 admissionId를 가능한 경우 그대로 돌려준다.

### 10.4 Leave

```text
POST /internal/field/leave
요청: string gatewayInstanceId, string admissionId
응답: int result
```

해당 식별자의 등록이 있으면 제거하고 성공한다. 이미 없으면 성공한다. 따라서 같은 Leave가 두 번 도착해도 안전하다. 다른 AdmissionId의 같은 계정 등록은 제거하지 않는다.

### 10.5 RenewBatch

```text
POST /internal/field/renew
요청: string gatewayInstanceId, List<string> admissionIds
응답: int result, List<string> renewedAdmissionIds, List<string> missingAdmissionIds
```

한 요청의 admissionIds는 최대 200개다. 중복 ID는 입력 오류로 처리한다. Gateway는 활성 항목을 200개씩 나눠 보낸다. 존재하는 등록만 갱신한다. **Renew는 등록을 생성하지 않는다.** 이미 Leave된 항목에 늦은 Renew가 도착해도 부활시키지 않는다.

갱신 응답의 두 목록은 요청 목록을 정확히 분할해야 한다. 알 수 없는 ID, 중복 ID, 빠진 ID가 있으면 Gateway는 해당 응답을 계약 오류로 처리하고 성공 확인 시각을 갱신하지 않는다.

### 10.6 임대와 기본 시간 제한

| 설정 | 기본값 | 목적 |
| --- | --- | --- |
| Field admission lease | 15초다 | Gateway 강제 종료 후 유령 캐릭터를 자동 제거한다 |
| Field cleanup interval | 1초다 | 만료 항목을 주기적으로 제거한다 |
| Gateway renewal interval | 5초다 | 활성 등록의 임대를 갱신한다 |
| Gateway renewal confirmation limit | 10초다 | 갱신 성공을 확인하지 못하면 클라이언트를 종료한다 |
| 내부 HTTP 한 요청 timeout | 3초다 | Field 장애로 워커가 무한 대기하지 않게 한다 |
| Gateway 입장 전체 timeout | 5초다 | 내부 큐 대기 시간까지 포함하여 입장을 제한한다 |
| 클라이언트 Field 응답 timeout | 8초다 | Gateway 실패 응답 또는 종료를 받을 여유를 둔다 |

기간 판정은 `TimeProvider.System.GetTimestamp/GetElapsedTime` 또는 Stopwatch의 단조 시간을 사용한다. 다른 프로세스의 타임스탬프를 서로 비교하지 않는다. 로그용 UTC와 경과시간 계산을 분리한다.

## 11. FieldServer 구현 절차

### 11.1 프로젝트와 시작 설정

`FieldServer.csproj`는 `Microsoft.NET.Sdk.Web`, `net10.0`을 사용한다. SharedProtocol만 프로젝트 참조한다. 입장 레지스트리 구현에는 MySQL·Redis·SuperSocketLite 패키지가 필요하지 않다. 이는 공개 게임 TCP 서버 전체를 만든다는 의미가 아니라 내부 입장 서비스만 만든다는 의미다.

설정 예시는 다음과 같다. 실제 ChannelNum은 테스트 캐릭터와 일치하도록 조정한다.

```json
{
  "Urls": "http://127.0.0.1:11600",
  "Field": {
    "WorldId": 1,
    "ChannelId": 1,
    "MapId": 1,
    "SpawnX": 1312,
    "SpawnY": 896,
    "MaxCharacters": 2000,
    "LeaseSeconds": 15,
    "CleanupIntervalSeconds": 1
  }
}
```

WorldId·ChannelId·정원·주기는 양수, MapId는 1, 좌표는 유한하고 샘플 맵의 기본 통행 위치인지 검증한다. 임의의 맵 크기나 파일 포맷을 새로 만들지 않는다. 키와 설정을 검증한 뒤에만 리슨을 시작한다.

이번 서버에는 전체 맵 충돌 데이터를 복제하지 않는다. 따라서 지원하는 시작 위치는 명세의 `(1312, 896)` 하나로 제한하고 다른 좌표 설정은 시작 오류로 처리한다. 클라이언트는 실제 샘플 맵에서도 이 위치가 통행 가능한지 추가 확인한다. 다른 시작 위치가 필요해지면 그때 맵 데이터 공유 범위를 별도 설계한다.

DI는 AdmissionRegistry singleton과 CleanupService hosted service를 등록한다. 각 HTTP 핸들러는 인증·요청 검증 후 레지스트리를 호출하고 DTO를 반환한다. 파일·DB·네트워크 작업을 레지스트리 lock 안에 넣지 않는다.

### 11.2 AdmissionRegistry

레지스트리는 하나의 lock과 다음 사전을 사용한다.

```text
Dictionary<AdmissionKey, AdmissionEntry> _entries
Dictionary<long, AdmissionKey> _byAccount
Dictionary<long, AdmissionKey> _byCharacter
```

AdmissionEntry는 식별자, AccountId, CharacterId, NickName, WorldId, ChannelId, MapId, SpawnX/Y, LastRenewedTimestamp를 보관한다. 사전 밖으로 변경 가능한 내부 객체를 노출하지 않는다. 테스트와 로그가 필요하면 복사된 snapshot이나 Count만 반환한다.

Join의 lock 내부 순서는 다음과 같다.

1. 만료된 항목을 먼저 제거한다. 청소 타이머 한 틱을 기다리느라 재입장을 불필요하게 거절하지 않는다.
2. 같은 AdmissionKey가 이미 있으면 계정·캐릭터·월드·채널·닉네임이 모두 동일한지 확인한다.
3. 동일 요청이면 기존 위치를 반환하고 임대를 갱신한다. 필드 정원은 증가시키지 않는다.
4. 식별자는 같은데 내용이 다르면 result=1로 거절한다.
5. 설정 월드·채널과 다르면 result=2로 거절한다.
6. 다른 AdmissionKey가 같은 계정 또는 캐릭터를 사용하면 result=3으로 거절한다.
7. 정원이 가득 찼으면 result=4로 거절한다.
8. 새 항목을 세 사전에 넣고 초기 임대 시간을 기록한다.
9. 설정 MapId·SpawnX/Y를 담은 성공 응답을 반환한다.

Leave는 AdmissionKey에 해당하는 항목만 지우고 두 보조 인덱스도 같은 키를 가리킬 때만 지운다. 만료 정리도 같은 private 제거 메서드를 사용한다. 인덱스 제거 코드를 세 군데에 따로 복제하지 않는다.

RenewBatch는 먼저 만료를 정리하고, 존재하는 요청 키의 임대만 갱신한다. 응답의 renewed/missing 목록을 생성한다. Join 전에 Renew가 도착해도 신규 등록이 생기지 않아야 한다.

### 11.3 정리 서비스와 종료

1. CleanupService는 1초마다 레지스트리의 만료 정리를 호출한다.
2. 테스트에서는 주입한 TimeProvider를 진행시켜 실제 15초를 기다리지 않고 만료를 확인한다.
3. 만료 조건은 경과시간이 LeaseSeconds 이상인 경우다.
4. Gateway가 죽어 Leave를 보내지 못해도 마지막 서버 갱신 후 기본값 기준 약 15~16초 안에 제거된다. 이 보장은 정리 루프가 정상 스케줄링되는 조건에서의 시간이다.
5. FieldServer 재시작 시 메모리 등록은 복구하지 않는다. 이후 Renew의 missing 응답을 통해 Gateway가 기존 클라이언트를 종료한다.
6. 프로세스 종료 시 정리 루프 취소를 관찰하고 정상 종료한다. 자동 재접속이나 임시 DB 저장을 추가하지 않는다.

## 12. Gateway와 FieldServer 연결

### 12.1 추가 Gateway 설정

기존 Gateway 섹션에 다음 값을 추가한다.

```json
{
  "WorldId": 1,
  "FieldBaseUrl": "http://127.0.0.1:11600",
  "FieldWorkerCount": 2,
  "FieldQueueCapacity": 2048,
  "FieldHttpTimeoutSeconds": 3,
  "FieldEntryTimeoutSeconds": 5,
  "FieldRenewIntervalSeconds": 5,
  "FieldRenewConfirmationSeconds": 10
}
```

FieldInternalKey는 환경변수로만 공급한다. 위 항목은 기존 Gateway 설정 전체를 대체하는 JSON이 아니라 추가할 속성이다. Redis·포트 등 기존 설정을 삭제하지 않는다.

### 12.2 FieldAdmissionProcessor

Processor는 bounded `BlockingCollection<FieldCommand>` 하나와 전용 워커 2개를 갖는다. FieldCommand는 Join, Leave, RenewBatch에 필요한 값만 보관하는 record다. HttpClient 하나를 재사용한다.

Gateway의 기존 스레드 관례에 맞춰 `PostAsJsonAsync` 등의 완료 대기는 이 전용 워커에서만 `.GetAwaiter().GetResult()`로 수행한다. PacketDispatcher의 워커나 타이머 콜백에서 이 대기를 하지 않는다.

구현 규칙은 다음과 같다.

1. `TryEnqueue`는 bool을 반환한다. 큐가 가득 차면 호출 스레드를 기다리게 하지 않는다.
2. Join 접수 실패는 즉시 세션에 FieldUnavailable 결과를 만들고 입장을 종료한다.
3. 접수된 Join 작업은 성공·HTTP 오류·예외·취소 중 어느 경로에서도 결과 이벤트 하나를 만든다.
4. Join 자동 재시도는 하지 않는다. 시간 초과는 서버 등록 여부가 불명확한 상태다.
5. Leave 실패·큐 거절은 식별자와 원인만 기록한다. 최종 정리는 임대 만료가 보장한다.
6. RenewBatch 실패는 활성 세션의 갱신 성공 시각을 바꾸지 않는다. 10초 확인 제한이 종료를 결정한다.
7. Renew 성공 결과는 각 AdmissionId의 원래 SessionId로 나누어 Dispatcher에 전달한다.
8. 수신한 HTTP DTO의 result와 식별자를 검증한다. HTTP 200만 보고 성공하지 않는다.
9. 내부 인증 실패도 FieldUnavailable로 공개 변환한다. 내부 키를 오류 메시지에 포함하지 않는다.
10. 종료 중 `CompleteAdding`과 TryAdd 경합의 `InvalidOperationException`은 접수 실패로 처리한다.

큐가 밀리면 입장을 거절하거나 임대 갱신 실패로 연결을 종료하는 것이 이번 구현의 과부하 정책이다. 2000명 설정이 목표 처리량 검증을 대신하지 않는다. 우선순위 큐나 비동기 HTTP 대량 파이프라인을 미리 추가하지 않는다.

### 12.3 세션별 입장 상태

FieldAdmissionHandler는 `ConcurrentDictionary<string, FieldAdmissionState>`를 사용한다. 같은 세션의 상태 변경은 기존 SessionId 샤드에서만 수행한다. 모니터가 읽는 값은 불변 record snapshot이다.

```text
FieldAdmissionState
  string SessionId
  string AdmissionId
  ConnectedUser User
  FieldAdmissionPhase Phase        Pending 또는 Active다
  long StartedTimestamp
  long LastRenewConfirmedTimestamp
```

Begin은 다음 순서로 실행한다.

1. 현재 세션의 입장 상태가 이미 있으면 중복 입장을 시작하지 않는다.
2. 새 AdmissionId와 Pending 상태를 등록한다.
3. Join 명령에 GatewayInstanceId와 검증된 ConnectedUser 정보를 넣는다.
4. TryEnqueue가 실패하면 등록 상태를 지우고 1101 실패 응답 후 세션을 닫는다.
5. 사용자 입력의 캐릭터 ID·월드·채널을 추가로 받거나 전달하지 않는다. 이 값들은 Redis 검증 결과에서만 온다.

### 12.4 내부 이벤트 ID와 라우팅

| 값 | 이름 | 의미 |
| --- | --- | --- |
| 8012 | `ClientDisconnected` | 기존 접속 해제 이벤트다 |
| 8021 | `TokenLookupResult` | 기존 Redis 결과다 |
| 8031 | `FieldJoinCompleted` | Join HTTP 결과다 |
| 8032 | `FieldEntryTimedOut` | 입장 기한 검사 이벤트다 |
| 8033 | `FieldRenewCompleted` | 현재 세션의 갱신 결과다 |
| 8034 | `FieldLeaseTimedOut` | 갱신 확인 기한 검사 이벤트다 |

이 값들은 반드시 `NetworkPacket.Internal`로 만들고 `IsInternal=true`, 원래 SessionId를 채운다. AdmissionId를 해시 키로 사용하면 기존 세션 순서 보장이 깨진다.

`ClientDisconnected`는 Dispatcher에서 한 핸들러만 등록한다. 기존 LoginHandler의 해제 핸들러가 `FieldAdmissionHandler.HandleDisconnected`를 호출한 다음 pending 및 UserManager를 제거하게 한다. 같은 ID를 두 번 Map하여 기존 처리를 덮어쓰지 않는다.

### 12.5 Join 결과 처리

샤드에 돌아온 결과는 다음 순서로 처리한다.

1. 상태 사전에 현재 SessionId가 있는지 확인한다.
2. 현재 AdmissionId와 결과 AdmissionId가 같은지 확인한다.
3. 상태가 Pending인지 확인한다.
4. 실제 연결이 살아 있고 UserManager에도 사용자가 있는지 확인한다.
5. Gateway 내부 입장 기한이 이미 지났으면 성공 응답이어도 시간 초과로 처리한다.
6. 성공 응답의 계정에 대응하는 CharacterId, WorldId, ChannelId가 요청과 같은지 확인한다.
7. MapId=1, 유한하고 유효한 SpawnX/Y를 확인한다.
8. 모든 조건이 맞으면 Active 불변 record로 교체하고 LastRenewConfirmedTimestamp를 현재 값으로 설정한다.
9. 클라이언트에 `FieldEnterResponse(None, ...)`를 보낸다.
10. 실패면 FieldUnavailable/FieldEntryRejected/FieldEntryTimeout 중 해당 결과를 보내고 상태를 제거하고 세션을 닫는다.

현재 상태가 없거나 AdmissionId가 다르거나 연결이 끊긴 결과는 새 세션에 적용하지 않는다. 결과가 성공이면 그 결과에 들어 있던 **옛 AdmissionId**로 best-effort Leave를 보낸다. 새로운 상태의 AdmissionId를 대신 사용하지 않는다.

Join 시간 초과·네트워크 예외는 Field에 등록이 되었는지 알 수 없다. 이때도 해당 AdmissionId로 best-effort Leave를 보낸다. Leave가 Join보다 먼저 처리되어 나중에 등록이 생기는 경우까지 즉시 삭제를 보장하지는 않는다. 활성 갱신 목록에 들어가지 않으므로 Field 임대 만료로 최종 제거된다. 이 경우 잠깐 재입장이 거절될 수 있으며 클라이언트는 자동 재시도를 하지 않는다.

### 12.6 모니터와 임대 갱신

FieldAdmissionMonitor는 1초 간격으로 상태 snapshot을 읽는다. 상태를 직접 변경하지 않는다.

1. Pending의 StartedTimestamp가 5초를 넘으면 해당 AdmissionId를 담은 FieldEntryTimedOut 이벤트를 세션 샤드에 넣는다.
2. Active의 LastRenewConfirmedTimestamp가 10초를 넘으면 FieldLeaseTimedOut 이벤트를 넣는다.
3. 5초마다 현재 Active 상태를 snapshot하여 200개씩 RenewBatch를 예약한다.
4. Pending과 이미 제거된 항목은 갱신하지 않는다.
5. 각 timeout 이벤트 핸들러는 실행 시점에 AdmissionId·Phase·현재 경과시간을 다시 확인한다.
6. 같은 시간 초과가 여러 번 큐에 들어와도 최초 한 번만 상태 제거·종료를 수행한다.
7. Renew 성공 이벤트는 현재 Active와 AdmissionId가 일치하는 경우에만 확인 시각을 갱신한다.
8. Renew의 missing 응답은 즉시 FieldLeaseLost로 종료한다.
9. 일반 갱신 통신 실패는 성공 시각을 유지한다. 확인 기한을 넘으면 종료한다.

타이머 콜백은 겹쳐 실행되지 않도록 짧은 Interlocked 실행 가드 또는 단일 전용 모니터 루프를 사용한다. 종료 시 콜백 완료를 기다려 더 이상 명령·이벤트를 생성하지 않게 한다.

### 12.7 연결 해제와 서버 종료 순서

클라이언트 연결 해제 시 동일 샤드에서 다음 순서로 처리한다.

1. 필드 상태가 있으면 제거하고 그 AdmissionId로 Leave를 예약한다.
2. pending 로그인 표식을 제거한다.
3. UserManager에서 세션과 계정 인덱스를 제거한다.
4. 이후 도착한 Redis 결과는 pending이 없으므로 무시한다.
5. 이후 도착한 Join 성공은 앞 절의 늦은 결과 정리로 처리한다.

Gateway 종료 순서는 다음과 같다.

1. 종료 플래그를 세워 새 입장·인증 시작을 거절한다.
2. AuthTimeoutMonitor와 FieldAdmissionMonitor를 멈추고 콜백 종료를 확인한다.
3. 네트워크 리스너와 클라이언트 연결을 닫아 ClientDisconnected를 큐에 넣는다.
4. Field 워커의 HTTP 취소를 요청하고 새 명령 접수를 중단한다. 처리 중·미처리 Join의 실패 결과를 Dispatcher로 반환한다.
5. RedisProcessor를 멈춰 남은 결과를 Dispatcher로 반환한다.
6. 결과 생산자가 모두 멈춘 뒤 Dispatcher 큐를 완료하고 워커를 종료한다.
7. 종료 중 Leave 예약은 거절될 수 있으며 FieldServer가 임대 만료로 정리한다.

Field 워커가 Dispatcher에 결과를 보낼 수 있는 동안 Dispatcher를 먼저 Dispose하지 않는다. Shutdown에서 모든 외부 I/O를 무한히 기다리지 않는다. Field HTTP에는 취소와 3초 제한을 적용하며 기존 Redis 종료의 실제 지연은 별도로 관찰하여 결과에 기록한다.

## 13. 구현 순서와 단계별 완료 기준

각 항목은 다음 모델이 한 작업 단위로 처리할 수 있도록 나눈 순서다. 체크박스는 실제 구현과 검증을 마친 후에만 바꾼다.

### A0. 기준 확보

- [x] `git status --short`로 사용자 변경을 기록했다.
- [x] 지침과 이 문서의 1~3절을 읽었다.
- [x] 설치된 SDK를 확인했다.
- [x] 기존 LoginServer·GatewayServer·TestClient를 각각 로컬 빌드하여 기존 실패를 구분했다.
- [x] 초기 샌드박스 접근 실패와 최종 빌드 결과를 검증 기록에 남겼다.

완료 기준은 변경 전 상태와 실행 가능한 검증 범위가 기록되어 있는 것이다. 이 문서 작성 세션에서는 위 빌드를 수행하지 않았다.

### A1. 공유 프로토콜

- [x] SharedProtocol을 만들고 기존 메시지·헤더를 옮긴다.
- [x] 공개 ID와 내부 ID를 분리하고 Dispatcher 등록 키를 정리한다.
- [x] 길이 제한과 타입별 왕복 직렬화를 검증한다.
- [x] Gateway 빌드를 확인한다.

완료 기준은 기존 1002/1003/1005의 필드 순서와 헤더 오프셋이 유지되고 내부 ID 위조 차단이 동작하는 것이다. 새 네임스페이스 자체는 와이어 데이터가 아니다.

### A2. LoginServer 필수 보완

- [x] 기본 캐릭터 목록에 CharacterId를 추가한다.
- [x] 생성·삭제 트랜잭션과 실제 실패 반환을 구현한다.
- [x] 삭제 목록 필터와 소유자 조건을 보완한다.
- [x] 월드 존재 검증과 기본 외형 조회 API를 추가한다.
- [x] 인증 미들웨어 예외 시 기존 잠금 해제 경로를 보완한다.
- [x] HTTP API 문서를 갱신한다.

완료 기준은 정상 캐릭터 생성 후 조회, 실패 시 부분 데이터 없음, 삭제 후 목록 제외를 실제 개발 DB에서 확인하는 것이다. DB가 없으면 코드·단위 검증 완료와 DB 통합 미실행을 구분한다.

### A3. 클라이언트 HTTP 기반

- [x] 설정·LoginApiDtos·LoginApiClient·NetworkResult를 구현한다.
- [x] OnlineSession을 만들고 로컬 저장소와 분리한다.
- [x] GameContext와 GameClient에 수명을 연결한다.
- [x] 성공·업무 실패·HTTP 400·누락 result·시간 초과를 검증한다.

완료 기준은 온라인 정보가 SaveData.json에 저장되지 않고 모든 HTTP 결과가 명확히 분류되는 것이다.

### A4. 로그인과 캐릭터 화면

- [x] 계정 생성과 로그인 버튼을 서버 결과에 연결한다.
- [x] WorldSelectScene을 추가한다.
- [x] 온라인 목록의 ID 연결·페이지·선택을 구현한다.
- [x] 기본 외형 생성과 삭제 후 목록 재조회를 구현한다.
- [x] 대기 중 중복 클릭과 씬 이탈 후 늦은 응답을 검증한다.

완료 기준은 온라인 CRUD가 서버 데이터를 기준으로 동작하고 로컬 모드의 3개 슬롯·성별·직업·IME가 유지되는 것이다.

### A5. Gateway TCP 연결

- [x] GatewayClient의 프레임 수신·인증·취소·종료를 구현한다.
- [x] Gateway 입력 검증과 계정 중복 등록을 보완한다.
- [x] `/EnterField` 응답 주소로 접속하여 1003 성공까지 확인한다.
- [x] 이 시점에는 실제 온라인 필드 입장 완료로 표시하지 않는다.

완료 기준은 임의 분할 TCP 응답에서도 인증 결과를 받고, 잘못된 토큰·오프라인 Gateway에서는 대기가 종료되는 것이다.

### B1. FieldServer 입장 서비스

- [x] 내부 DTO·API·키 검증·설정을 구현한다.
- [x] AdmissionRegistry의 Join·Leave·Renew·중복·정원을 구현한다.
- [x] 임대 정리 서비스를 구현한다.
- [x] 주입 시간과 병렬 요청으로 불변 조건을 검증한다.

완료 기준은 같은 계정의 서로 다른 AdmissionId 중 하나만 등록되고, Leave·만료 후 모든 인덱스가 정리되는 것이다.

### B2. Gateway 입장 연결

- [x] FieldAdmissionProcessor와 세션 샤드 결과 이벤트를 구현한다.
- [x] 인증 성공 후 Join과 1101 응답을 연결한다.
- [x] 5초 입장 기한과 늦은 결과 정리를 구현한다.
- [x] Active 갱신과 10초 확인 제한을 구현한다.
- [x] 서버 종료 순서를 반영한다.

완료 기준은 Field가 없는 상황에서 인증 성공만으로 필드 입장 성공을 보내지 않는 것이다. 연결 해제·Join 지연·Field 재시작도 정리되어야 한다.

### B3. 온라인 필드 화면과 전체 검증

- [x] 클라이언트가 1101 성공 뒤에만 FieldScene을 연다.
- [x] 서버 위치를 적용하고 온라인 이동·장비 변경을 비활성화한다.
- [x] 나가기·연결 해제 후 로그인부터 재시작한다.
- [x] 아래 검증 표를 실행하고 결과를 기록한다.
- [x] README·검증 기록·working_log를 갱신한다.

이 중간 단계의 완료 기준은 Login·Gateway·Field 서버 세 프로세스와 TestClient, DB·Redis를 이용한 입장·퇴장 흐름이 확인된 것이다. 외부 의존성 부재로 이 검증을 못 하면 구현 완료와 통합 검증 대기를 구분한다. 전체 완료에는 T27의 6종 서버 검증이 추가로 필요하다.

## 14. 검증 명세

### 14.1 프로토콜과 HTTP의 자동 검증

| ID | 입력·사전 조건 | 기대 결과 |
| --- | --- | --- |
| P01 | LoginRequest 직렬화 후 헤더를 쓴다 | TotalSize가 실제 배열 길이, ID가 1002, Type이 0이며 AccountId·토큰이 왕복 보존된다 |
| P02 | 헤더를 1+2+3바이트로 나누고 바디도 분할해 보낸다 | 한 프레임으로 복원한다 |
| P03 | LoginResponse와 FieldEnterResponse를 한 번에 보낸다 | 두 대기자가 모두 정확히 완료된다 |
| P04 | TotalSize=0,5,8193을 각각 보낸다 | 바디 대량 할당 없이 연결을 종료한다 |
| P05 | 헤더 도중 또는 바디 도중 EOF를 보낸다 | 수신 루프와 대기 작업이 종료되고 중복 해제 이벤트가 없다 |
| P06 | 정상 헤더와 손상된 MemoryPack 바디를 보낸다 | 클라이언트/서버가 해당 연결을 종료하고 프로세스는 유지된다 |
| P07 | 공개 연결로 ID 8012 또는 8031을 보낸다 | 서버 내부 이벤트로 처리하지 않고 연결을 종료한다 |
| P08 | 이전 연결 종료 이벤트를 새 연결 이후 전달한다 | 새 연결과 현재 씬을 종료하지 않는다 |
| H01 | HTTP 200 + result 0 + 유효 데이터다 | 성공 데이터가 반환된다 |
| H02 | HTTP 200 + result 8이다 | 업무 오류이며 로그인 씬이 전환되지 않는다 |
| H03 | HTTP 400 ProblemDetails다 | 입력 오류가 표시되고 작업 중 상태가 풀린다 |
| H04 | HTTP 200 + `{}` 또는 잘못된 JSON이다 | 성공으로 처리하지 않는다 |
| H05 | HTTP 요청 지연 중 씬을 떠난다 | 늦은 응답이 다른 씬을 변경하지 않는다 |
| H06 | 기본·외형 목록 순서를 서로 다르게 준다 | CharacterId로 맞게 연결한다 |
| H07 | 삭제 성공 후 목록 재조회만 실패시킨다 | 삭제 요청을 자동 재전송하지 않고 목록 재조회를 제공한다 |

TCP 검증에는 localhost TcpListener 기반 가짜 서버를 사용한다. HTTP 검증에는 가짜 HttpMessageHandler를 사용한다. 네트워크 라이브러리 전체를 추상화하는 인터페이스 계층은 추가하지 않는다.

### 14.2 DB 검증

개발 전용 계정과 구분 가능한 닉네임을 사용한다. 기존 사용자 데이터가 있는 DB에 전체 삭제·스키마 초기화를 실행하지 않는다.

| ID | 절차 | 기대 결과 |
| --- | --- | --- |
| D01 | 유효 기본 외형으로 캐릭터를 생성한다 | Character 1개, 해당 CharacterLook 1개, 기본 CharacterItem 7개가 함께 존재한다 |
| D02 | 개발 검증 환경에서 두 번째/세 번째 저장을 실패시킨다 | 생성 전체가 롤백되고 API result가 0이 아니다 |
| D03 | 생성한 캐릭터를 삭제하고 목록을 조회한다 | 삭제 캐릭터가 없고 관련 삭제 상태가 일치한다 |
| D04 | 다른 계정으로 같은 닉네임 삭제를 요청한다 | 소유자 오류이며 DB 변경이 없다 |
| D05 | 존재하지 않는 월드로 목록·생성·삭제·입장을 요청한다 | InvalidWorld이며 미처리 Dictionary 예외가 없다 |
| D06 | 삭제 갱신 도중 개발 검증용 실패를 주입한다 | 세 테이블의 부분 삭제가 남지 않는다 |
| D07 | 기본 외형에 필요한 타입/Item이 빠진 마스터 fixture다 | 생성 기본값 API가 26을 반환하고 임의 코드를 만들지 않는다 |

실패 주입은 운영 코드에 공개 설정으로 넣지 않는다. 테스트용 DB fixture·트랜잭션 검증 경로를 사용한다. 실제 스키마의 FK·기본값·채널 값이 예상과 다르면 먼저 차이를 기록하고 fixture를 맞춘다.

### 14.3 Gateway·Field 동시성과 수명 검증

| ID | 절차 | 기대 결과 |
| --- | --- | --- |
| F01 | 같은 계정으로 두 Gateway 세션이 동시에 Add한다 | 한 세션만 등록되며 계정 인덱스와 세션 개수가 일치한다 |
| F02 | Field에 같은 계정의 서로 다른 AdmissionId로 동시에 Join한다 | 하나만 성공하고 Count는 1이다 |
| F03 | 같은 AdmissionId와 같은 데이터로 Join을 반복한다 | 같은 위치를 반환하고 Count가 늘지 않는다 |
| F04 | 같은 AdmissionId의 CharacterId를 바꿔 Join한다 | 거절하고 기존 등록을 유지한다 |
| F05 | Leave를 두 번 보낸다 | 둘 다 성공하고 Count가 음수이거나 인덱스 잔존이 없다 |
| F06 | 옛 AdmissionId의 Leave를 새 입장 이후 보낸다 | 새 AdmissionId를 제거하지 않는다 |
| F07 | Join 응답 전에 클라이언트를 끊는다 | 1101을 새 세션에 보내지 않으며 옛 등록은 Leave 또는 임대 만료로 제거된다 |
| F08 | Join을 5초 이상 지연시킨다 | Gateway가 대기를 종료하고 늦은 성공으로 Active를 만들지 않는다 |
| F09 | 없는 AdmissionId를 Renew한다 | missing에 들어가고 새 등록이 생성되지 않는다 |
| F10 | FieldServer를 재시작한다 | 다음 missing 갱신 결과 또는 확인 기한으로 클라이언트가 종료된다 |
| F11 | Gateway를 강제 종료한다 | Field의 마지막 갱신 후 약 15~16초 이내에 등록이 정리된다 |
| F12 | 잘못된 내부 키로 Join/Leave/Renew를 호출한다 | HTTP 401이며 상태가 바뀌지 않는다 |
| F13 | Field 명령 큐를 가득 채운다 | 패킷 워커가 대기하지 않으며 Join은 명시적 실패로 끝난다 |
| F14 | 정원을 1로 설정하고 두 다른 계정이 Join한다 | 정확히 한 명만 등록된다 |
| F15 | 종료 도중 Redis 결과와 Join 결과가 들어온다 | 이미 Dispose된 Dispatcher를 호출하거나 무한 대기하지 않는다 |

Registry와 UserManager의 자동 검증은 실제 동시 호출을 사용하고 종료 후 보조 인덱스·정원을 함께 확인한다. 임대 시간 검증은 테스트 TimeProvider를 사용한다. HTTP·소켓 지연 통합 검증은 별도 로컬 실행으로 확인한다.

### 14.4 화면과 로컬 모드 회귀 검증

| ID | 절차 | 기대 결과 |
| --- | --- | --- |
| U01 | ClientOnly=true, 서버를 모두 끈다 | 로그인·로컬 생성·삭제·필드 이동·장비 변경·세이브가 기존대로 동작한다 |
| U02 | ClientOnly=false에서 `-- field`로 시작한다 | 온라인 인증을 우회하지 않고 로그인 화면을 연다 |
| U03 | 16자를 넘는 정상 이메일로 입력·로그인한다 | 이메일 최대 50자 규칙으로 처리한다 |
| U04 | 온라인 닉네임 8자와 9자를 입력한다 | 8자는 제출 가능하고 9자는 제출되지 않는다 |
| U05 | 로그인·생성·삭제·입장 버튼을 연타한다 | 논리 작업이 하나만 실행된다 |
| U06 | 온라인 캐릭터가 0,3,4,6개인 목록을 표시한다 | 모든 캐릭터와 생성 슬롯에 접근할 수 있다 |
| U07 | 1003만 성공하고 Field가 응답하지 않는다 | 온라인 필드 화면이 열리지 않는다 |
| U08 | 1101이 성공한다 | 서버의 ID·위치를 확인한 뒤 필드 화면을 연다 |
| U09 | 온라인에서 WASD와 장비 버튼을 사용한다 | 위치·장비가 바뀌지 않고 미지원 안내가 있다 |
| U10 | 온라인 필드를 나간 뒤 다시 로그인·입장한다 | 새 토큰으로 입장하며 로컬 캐릭터 파일이 변하지 않는다 |
| U11 | 한글 IME 입력 중 취소·씬 전환을 반복한다 | 이벤트가 중복 구독되지 않고 문자가 두 번 입력되지 않는다 |

## 15. 로컬 실행과 검증 기록

### 15.1 빌드 명령

다음은 **다음 구현 세션에서 실행할 명령**이다. 이 문서가 이 명령의 성공을 보증하지 않는다. 초기에는 존재하는 세 프로젝트만, 구현 후에는 새 프로젝트도 빌드한다.

```powershell
dotnet --info
git status --short
dotnet build LoginServer/LoginServer.csproj
dotnet build GatewayServer/GatewayServer.csproj
dotnet build TestClient/TestClient.csproj
dotnet build SharedProtocol/SharedProtocol.csproj
dotnet build FieldServer/FieldServer.csproj
dotnet run --project tests/ImplementationChecks/ImplementationChecks.csproj
```

각 명령은 따로 실행하고 실패 원인을 확인한다. 네트워크 제한으로 NuGet 복원이 실패하면 소스 컴파일 오류로 단정하지 않는다. 실제 복원이 필요한지 확인하고 허용된 개발 환경에서 해결한다. 패키지를 임의로 삭제하거나 전체 캐시를 초기화하지 않는다.

### 15.2 수동 통합 실행 순서

1. DB02로 초기화한 SQLite 파일과 개발 Redis가 준비되었는지 확인한다. MySQL·PostgreSQL 검증은 해당 provider 설정을 명시적으로 선택한다.
2. 마스터 월드 주소가 실행할 Gateway의 IP·포트와 일치하는지 확인한다.
3. Gateway와 FieldServer의 월드·채널·내부 키를 맞춘다.
4. FieldServer를 실행한다.
5. GatewayServer를 실행한다.
6. LoginServer를 실행한다.
7. TestClient 출력 폴더의 기존 SaveData.json을 보존하고 ClientOnly=false로 설정한다. Characters를 삭제하지 않는다.
8. TestClient를 실행하여 계정 생성부터 입장·퇴장까지 수행한다.
9. 별도 검증에서 Field 중지·Gateway 중지·잘못된 토큰을 재현한다.
10. 로컬 모드로 다시 실행하여 저장·렌더링 기능을 확인한다.

```powershell
dotnet run --project FieldServer/FieldServer.csproj
dotnet run --project GatewayServer/GatewayServer.csproj
dotnet run --project LoginServer/LoginServer.csproj
dotnet run --project TestClient/TestClient.csproj
```

각 서버는 별도 프로세스로 실행한다. 백그라운드 헬퍼를 Start-Process로 실행한다면 사용자 요청이 없는 한 Hidden 창을 사용한다. 기존 동작 중인 다른 개발 서버를 일괄 종료하지 않는다.

### 15.3 검증 기록 파일

구현 세션은 `docs/implementation-verification.md`를 만들고 다음 형식으로 기록한다.

```markdown
# 서버 연동 구현 검증

검증 시각은 실제 시스템 KST 시각이다.
검증 커밋 또는 작업 트리 기준을 기록한다.

| 항목 | 결과 | 근거 또는 미실행 이유 |
| --- | --- | --- |
| LoginServer 빌드 | 성공/실패/미실행 | 실제 명령과 요약을 기록한다 |
| GatewayServer 빌드 | 성공/실패/미실행 | 실제 명령과 요약을 기록한다 |
| TestClient 빌드 | 성공/실패/미실행 | 실제 명령과 요약을 기록한다 |
| FieldServer 빌드 | 성공/실패/미실행 | 실제 명령과 요약을 기록한다 |
| P01 등 | 성공/실패/미실행 | 관찰한 결과를 기록한다 |
```

실제 로그 전체를 문서에 붙이지 않는다. 토큰·비밀번호·DB 연결 문자열을 제외한 필요한 증거만 기록한다. 검증 실패를 다음 단계에서 무시한 채 체크박스를 모두 완료로 바꾸지 않는다.

## 16. 다음 개발 모델이 하기 쉬운 실수

| 잘못된 구현 | 해야 할 구현 |
| --- | --- |
| LoginResponse 성공 직후 기존 FieldScene을 연다 | FieldEnterResponse까지 기다린다 |
| 캐릭터 기본 목록과 외형 배열을 인덱스로 연결한다 | CharacterId로 연결한다 |
| 서버 외형 코드에 로컬 장비 1~3을 넣는다 | 기본 외형 API의 검증된 코드를 사용한다 |
| 생성 실패를 잡은 뒤 성공을 반환한다 | 트랜잭션 롤백과 실패 결과를 반환한다 |
| 삭제 표시만 바꾸고 목록 필터를 그대로 둔다 | IsDelete=0 조건을 추가한다 |
| HTTP result가 없는 응답을 기본 int 0으로 성공 처리한다 | result 존재와 성공 필드를 검사한다 |
| 비동기 네트워크 콜백에서 UI를 바꾼다 | Update에서 완료 결과를 적용한다 |
| 공유 헤더 6바이트를 직렬화 결과 앞에 다시 붙인다 | 기존 오프셋을 덮어쓴다 |
| TCP Read 1회를 패킷 1개로 취급한다 | 정확한 프레임 길이만큼 반복 수신한다 |
| Gateway 패킷 워커에서 HttpClient 결과를 기다린다 | Field 전용 워커로 보낸다 |
| AdmissionId로 패킷 처리 샤드를 고른다 | 원래 SessionId로 샤드를 고른다 |
| ClientDisconnected를 두 핸들러가 각각 Map한다 | 단일 해제 경로가 각 정리 작업을 호출한다 |
| 옛 Join 성공을 현재 세션 입장으로 적용한다 | AdmissionId와 Phase를 재검사한다 |
| 퇴장을 AccountId만으로 처리한다 | GatewayInstanceId와 AdmissionId로 처리한다 |
| Renew가 없어진 등록을 다시 만든다 | missing으로 반환한다 |
| 접속 실패 후 같은 토큰으로 EnterField를 반복한다 | 로그인 화면에서 새 HTTP 로그인부터 수행한다 |
| 온라인 목록을 CharacterStore에 덮어쓴다 | OnlineSession 메모리에만 보관한다 |
| 온라인 3개 제한이 서버 계약이라고 가정한다 | 목록 전체와 생성 슬롯을 페이지로 표시한다 |
| 최소 입장만 확인하고 전체 완료로 표시한다 | 상단 T01~T28과 6종 서버 종단 검증까지 완료한다 |

## 17. 전체 서버 범위로 승격한 작업과 계속 제외하는 기능

기존에 후속으로 미뤘던 DBWorker·Character Info API·NPCServer, 서버 권위 이동, 캐릭터 위치 저장, 여러 Field 라우팅과 입장 토큰 수명은 이제 T11~T25의 필수 항목이다. 상세는 19~26절에서 확정한다.

계속 제외하는 것은 성별·직업·장비 편집의 서버 저장, 전투·드롭·아이템 경제·퀘스트, 클라이언트 예측, 자동 서비스 검색, 무중단 배포와 운영 규모 부하 보장이다. NPC는 실제 순찰과 상태 저장까지 구현하므로 빈 서버 프로젝트로 완료 처리하지 않는다. 캐릭터 생성 개수 제한은 기존 온라인 페이지 정책을 유지한다.

## 18. 기존 A/B 명세와 최종 Task의 연결 규칙

상단 Task 목록을 유일한 전체 진행률 기준으로 사용한다. 13절의 A0~B3는 T01~T10의 상세 작업이며, 그 체크박스를 모두 완료해도 최종 개발 완료가 아니다. 다음 세션용 전체 지시문은 문서 마지막 28절을 사용한다.

| 중간 구현 | 최종 전환 | 적용 Task |
| --- | --- | --- |
| LoginServer가 GameRepository로 직접 조회한다 | CharacterInfoServer를 거쳐 DBWorkerServer가 GameDB에 접근한다 | T12~T15다 |
| Redis UserInfo의 토큰을 반복 비교한다 | 별도 단기 ticket을 원자적으로 소비하고 계정 임대를 확보한다 | T16이다 |
| Field가 공통 위치에 등록만 한다 | DB 상태 로딩·저장·소유권 검증을 거쳐 등록한다 | T17이다 |
| Field HTTP만 사용한다 | 입장·퇴장은 HTTP, 실시간 게임 패킷은 인증된 내부 TCP를 사용한다 | T19다 |
| MapId=1, 고정 위치, 온라인 이동 비활성이다 | 공유 맵 자료·저장 위치·서버 틱·입력/스냅샷을 사용한다 | T18~T20이다 |
| Gateway 한 개만 중복을 검사한다 | 전역 계정 임대와 DB writer 소유권을 함께 검사한다 | T13·T16이다 |
| Field 하나에 고정 연결한다 | DB MapId·서버 포털 판정에 따라 여러 Field로 라우팅한다 | T21·T25다 |
| NPC가 없다 | NPCServer가 순찰·저장하고 Field가 클라이언트로 중계한다 | T22~T24다 |
| 15절에서 네 프로세스만 실행한다 | 27절에서 서버 6종과 다중 인스턴스 검증을 수행한다 | T27이다 |

## 19. T11·DB01~DB03 — 데이터·SQLite 개발 환경·운영 DB 전환

### 19.1 데이터 소유권을 먼저 고정한다

| 데이터 | 원본 | 직접 접근하는 서버 | 다른 서버의 접근 경로 |
| --- | --- | --- | --- |
| 계정·비밀번호 검증 | AccountDB다 | LoginServer다 | 다른 서버에 비밀번호를 전달하지 않는다 |
| 월드 이름·공개 Gateway 주소 | MasterDB와 정적 월드 설정이다 | LoginServer다 | 클라이언트는 WorldList·EnterField 응답으로 받는다 |
| 캐릭터·아이템·외형·위치 | 월드별 GameDB다 | 해당 월드 DBWorkerServer만 접근한다 | Login→CharacterInfo→DBWorker, Field→DBWorker 경로다 |
| 캐릭터 생성용 마스터 | MasterDB다 | DBWorkerServer다 | CharacterInfo가 DBWorker의 기본 외형 API를 호출한다 |
| 로그인 인증·입장 ticket·계정 접속 임대 | Token Redis다 | LoginServer·GatewayServer다 | Field는 검증된 내부 입장 요청을 받는다 |
| 캐릭터 목록 캐시 | Character Redis다 | CharacterInfoServer만 접근한다 | Login은 CharacterInfo API만 호출한다 |
| 플레이어의 현재 이동 상태 | Field 메모리다 | 담당 FieldServer다 | Gateway가 입력·스냅샷을 전달한다 |
| NPC 지속 상태 | GameDB다 | DBWorkerServer다 | NPCServer가 로딩·저장 API를 호출한다 |
| NPC의 현재 이동 상태 | NPCServer 메모리다 | 월드 담당 NPCServer다 | Field가 snapshot을 받아 클라이언트에 전달한다 |

최종 구현에서는 FieldServer·NPCServer·GatewayServer에 GameDB 비밀번호를 설정하지 않는다. LoginServer의 GameDB 접속도 제거한다. CharacterInfoServer가 캐시 miss일 때 직접 DB를 읽는 우회 경로를 만들지 않는다.

### 19.2 만들 파일과 기존 스키마 확인

새 파일은 `database/schema/`, `database/migrations/`, `database/fixtures/`, `docs/usage.md`에 둔다. 실제 DDL 확보 전에는 기존 테이블을 DROP/CREATE하는 파일을 만들지 않는다. 개발 전용 신규 DB용 초기 생성 스크립트와 기존 DB용 증분 마이그레이션을 구분한다.

확인할 기존 테이블은 AccountDB.Account, MasterDB.World·CharacterInfo·CharacterBasicLook·Level·Item·ItemType, 각 GameDB.Character·CharacterItem·CharacterLook이다. 컬럼 대소문자, 기본값, FK, UNIQUE, InnoDB 여부를 기록한다. 특히 ChannelNum 기본값, LocationX/Y의 단위, IsStatus와 IsDelete 의미를 확인한다.

추가할 테이블의 논리 계약은 다음과 같다. BIGINT·FLOAT 등의 표기는 데이터 의도이며 실제 DDL은 19.7절의 DB별 매핑을 사용한다. 기존 컬럼이 존재한다고 가정하지 않는다. 임대·완료 시각은 교체 가능한 저장 표현으로 통일하기 위해 Unix epoch millisecond 정수로 정의한다.

| 테이블 | 필수 컬럼과 키 |
| --- | --- |
| `CharacterRuntime` | CharacterId BIGINT PK, MapId INT, PositionX FLOAT, PositionY FLOAT, StateVersion BIGINT NOT NULL DEFAULT 0, OwnerEpoch BIGINT NOT NULL DEFAULT 0, OwnerId VARCHAR(96) NULL, LeaseExpiresAtUnixMs BIGINT NULL이다 |
| `OperationReceipt` | RequestId CHAR(32) PK, Operation VARCHAR(32), PayloadHash CHAR(64), ResponseJson 문자열, CompletedAtUnixMs BIGINT이다 |
| `NpcSpawn` | NpcId BIGINT PK, MapId INT, SpawnX FLOAT, SpawnY FLOAT, PatrolX FLOAT, PatrolY FLOAT, MoveSpeed FLOAT, Enabled TINYINT이다 |
| `NpcState` | NpcId BIGINT PK, PositionX FLOAT, PositionY FLOAT, PatrolTarget TINYINT, StateVersion BIGINT NOT NULL DEFAULT 0이다 |
| `NpcWorldLease` | `Id INT PK` 값 1인 행 하나를 사용하며 OwnerId VARCHAR(96) NULL, OwnerEpoch BIGINT, LeaseExpiresAtUnixMs BIGINT NULL을 둔다 |

모든 테이블은 트랜잭션 지원 엔진을 사용한다. 문자열 소유자·RequestId는 대소문자 비교 정책을 고정하고 GUID N 형식의 소문자만 받는다. CharacterRuntime/NpcState의 PK는 각 원본 엔티티와 연결한다. OperationReceipt는 개발 규모에서 자동 삭제하지 않는다. 임의 TTL로 지우면 늦은 재시도 중복 실행 방지가 깨진다.

캐릭터 위치의 최종 원본은 CharacterRuntime이다. 기존 Character.LocationX/Y는 마이그레이션 입력으로만 사용하며 런타임에서 두 곳을 번갈아 읽지 않는다. 기존 위치 단위가 픽셀인지 타일인지 확인하여 한 번 변환한다. 맵 밖이나 막힌 위치는 마이그레이션 검증 실패로 기록하고 확인된 시작 위치로 보정하는 명시적 데이터 작업을 준비한다. 몰래 임의 좌표로 바꾸지 않는다.

신규 캐릭터 생성은 기존 Character·CharacterItem·CharacterLook과 CharacterRuntime 초기 행까지 같은 트랜잭션에 넣도록 T12에서 확장한다. 초기 MapId·위치는 개발 맵 spawn 설정을 검증하여 사용한다.

### 19.3 개발 fixture와 완료 조건

fixture에는 월드 1·2, 각 월드 GameDB, 유효한 생성 마스터 7종, MapId 1·2, 맵별 NPC 한 마리를 포함한다. 계정 비밀번호와 내부 키는 문서에 고정하지 않고 실행 환경에서 제공한다. AccountDB와 MasterDB, 두 월드의 GameDB를 별도 DB 이름으로 구분한다.

Token Redis와 Character Redis는 서로 다른 연결 설정 키를 사용한다. 로컬에서는 서로 다른 Redis DB 번호 또는 인스턴스를 사용할 수 있으나 같은 key namespace를 공유하지 않는다. 운영용 Redis를 fixture 초기화 대상으로 사용하지 않는다.

T11 완료는 새 SQLite 개발 DB에 fixture를 적용하고 실제 서버 쿼리에 필요한 행·기본값·FK와 생성된 스키마를 검증한 상태다. 초기 SQL 파일 작성만으로 완료하지 않는다. 기존 운영 DB의 미확인 스키마는 별도 이전 제약으로 기록하며 신규 SQLite 개발 진행을 막지 않는다. 세 DB 전체 동작은 DB03에서 추가 검증한다.

### 19.4 DB01 — DB 선택 범위와 공통 구조

DB 교체는 아래 경계에서 끝나야 한다.

```text
Application의 저장소 포트
  → 공통 Account/Game/Runtime/NPC 저장소
    → IRelationalConnectionFactory와 IDatabaseDialect
      → Sqlite / MySql / PostgreSql provider
```

HTTP Controller, 캐릭터 서비스, Field 시뮬레이션, NPC 루프에 provider 분기를 넣지 않는다. 공통 저장소의 SELECT·INSERT·UPDATE·DELETE는 가능한 한 기존 SqlKata Query를 사용한다. 엔진마다 다른 부분은 연결 생성·DDL·트랜잭션 시작·잠금·ID 반환·DB 시각·예외 분류에 한정한다.

SqlKata는 SQLite·MySQL·PostgreSQL용 Compiler를 제공하지만 Compiler 교체가 모든 엔진 동작 차이를 해결하는 것은 아니다. 이 명세는 공통 쿼리와 DB별 동작을 따로 검증하도록 구성한다. 근거는 [SqlKata Compiler 문서](https://sqlkata.com/docs/compilers)다.

DB 선택은 한 프로세스의 관계형 DB 연결 전체에 같은 Provider를 적용한다. 최초 구현에서 Account=SQLite, Master=PostgreSQL처럼 프로세스 안에서 혼합 엔진을 지원하지 않는다. 다만 연결 문자열은 Account·Master·Game별로 별도 설정한다. 전체 환경을 전환할 때 Login과 모든 DBWorker의 Provider 및 연결 대상을 함께 맞춘다.

최종 DI 적용 서버는 LoginServer와 DBWorkerServer다. T15 이전의 Login GameRepository에도 같은 공통 계층을 먼저 적용한다. CharacterInfo·Gateway·Field·NPC에는 관계형 DB 드라이버를 주입하지 않는다. Redis의 IRedisStore와 CharacterCache는 이 교체에 포함하지 않는다.

### 19.5 DB 설정과 파일 위치

새 설정 루트는 `RelationalDatabase`이며 기존 DbConfig의 관계형 연결 필드를 이 설정으로 옮긴다. DbConfig.Redis는 기존 Redis 설정으로 유지한다. 개발 SQLite와 운영 DB 설정을 한 파일에 함께 넣고 자동 추론하는 방식은 사용하지 않는다.

Login의 최종 개발 설정 예시는 다음과 같다.

```json
{
  "RelationalDatabase": {
    "Provider": "Sqlite",
    "DataDirectory": "C:/github_edu/HandsOn_CSharp_MMORPG/.local-data/sqlite",
    "Connections": {
      "Account": "Data Source=account.db;Mode=ReadWrite;Foreign Keys=True",
      "Master": "Data Source=master.db;Mode=ReadWrite;Foreign Keys=True"
    }
  }
}
```

DBWorker 월드 1은 같은 Provider·DataDirectory에 `Connections.Master`와 `Connections.Game`을 등록한다. Game의 Data Source는 `game-world-1.db`이며 월드 2는 `game-world-2.db`다. T15 이전 Login의 Game 조회를 위해서는 임시 `GameWorld1`, `GameWorld2` 연결 이름과 WorldId→연결 이름 설정을 사용하고 전환 후 제거한다.

개발 실제 경로는 초기화 도구가 선택한 저장소 루트 아래 `.local-data/sqlite`의 절대 경로를 `RelationalDatabase__DataDirectory`로 전달한다. 예시의 사용자 PC 경로를 코드에 하드코딩하지 않는다. 상대 Data Source는 선택한 DataDirectory에 결합하고 정규화한 절대 경로로 연결 문자열을 다시 만든다. 연결 문자열은 문자열 분할 대신 해당 provider의 ConnectionStringBuilder로 처리한다.

런타임에는 SQLite `Mode=ReadWrite`를 사용하여 잘못된 경로에서 빈 DB를 자동 생성하지 않게 한다. DB02의 명시적 초기화 도구만 새 파일 생성 모드를 사용한다. DB 파일은 bin/obj와 분리하여 빌드 정리 때문에 사라지지 않게 한다. SQLite DB·WAL·SHM·임시 테스트 DB를 `.gitignore`에 등록한다. 이 문서 편집 세션에서는 해당 파일을 생성하거나 ignore 설정을 변경하지 않는다.

운영 설정의 Provider 허용 값은 `MySql`, `PostgreSql`이다. ConnectionString은 환경변수 또는 배포 환경의 비밀 설정으로 공급한다. 예를 들어 Login은 `RelationalDatabase__Connections__Account`, DBWorker는 `RelationalDatabase__Connections__Game`을 받는다. SQLite에서 쓰던 DataDirectory는 운영 provider에서 사용하지 않는다.

미등록 Provider, 누락된 논리 연결, SQLite 파일 경로 충돌, 서로 다른 월드의 같은 Game 파일 지정은 시작 오류다. 운영 모드에서 연결 설정이 누락됐다고 SQLite로 자동 fallback하지 않는다. 기존 MasterDB.World의 MySQL 접속 문자열 조립은 DB01에서 설정 기반 연결 이름 선택으로 바꾸고 T15에서 Login의 해당 의존을 없앤다.

### 19.6 SharedPersistence와 DI 구현 파일

`SharedPersistence/SharedPersistence.csproj`는 .NET 10 라이브러리다. SqlKata·SqlKata.Execution과 세 드라이버를 참조하며 패키지 버전은 구현 시 .NET 10 호환 버전을 확인하여 정확한 버전으로 고정한다. 기존 MySQL/SqlKata 패키지를 이 작업과 무관하게 업그레이드하지 않는다.

| Provider | 연결 구현과 드라이버 | SqlKata Compiler |
| --- | --- | --- |
| `Sqlite` | Microsoft.Data.Sqlite의 SqliteConnection이다 | SqliteCompiler다 |
| `MySql` | 기존 MySqlConnector의 MySqlConnection이다 | MySqlCompiler다 |
| `PostgreSql` | Npgsql의 NpgsqlConnection이다 | PostgresCompiler다 |

| 파일 | 구현 책임 |
| --- | --- |
| `RelationalDatabaseOptions.cs` | Provider·DataDirectory·Connections와 검증을 정의한다 |
| `IRelationalConnectionFactory.cs` | 논리 연결 이름을 받아 새 DbConnection을 제공하는 계약이다 |
| `RelationalConnectionFactory.cs` | 선택 provider와 연결 설정으로 실제 연결을 만든다 |
| `IDatabaseDialect.cs` | 쓰기 트랜잭션 시작, 잠금 쿼리, ID 반환, DB 시각, 오류 분류의 경계다 |
| `Providers/SqliteDatabaseDialect.cs` | SQLite 전용 동작과 연결 초기화 규칙을 구현한다 |
| `Providers/MySqlDatabaseDialect.cs` | MySQL 전용 동작을 구현한다 |
| `Providers/PostgreSqlDatabaseDialect.cs` | PostgreSQL 전용 동작을 구현한다 |
| `DatabaseRegistration.cs` | `AddRelationalPersistence(configuration)`에서 provider별 DI를 선택한다 |
| `DatabaseErrorKind.cs` | DuplicateKey·ForeignKeyViolation·Busy·Deadlock·SerializationFailure·Other를 구분한다 |

포트의 최소 역할과 호출 규칙은 다음과 같다. 서명은 구현 의도를 고정하는 명세이며 외부 패키지의 기존 API 이름이라는 뜻이 아니다.

```text
IRelationalConnectionFactory.OpenAsync(logicalName, cancellationToken)
  → 열린 DbConnection을 반환한다. 호출 작업이 dispose한다.
IRelationalConnectionFactory.CreateQueryFactory(connection)
  → 선택한 Compiler를 사용하는 QueryFactory를 반환한다.
IDatabaseDialect.BeginWriteTransactionAsync(connection, cancellationToken)
  → 선택 DB의 쓰기 트랜잭션을 반환한다.
IDatabaseDialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, cancellationToken)
  → DB가 제공한 UTC wall-clock의 Unix millisecond를 반환한다.
IDatabaseDialect.Classify(exception)
  → DB별 숫자/SQLSTATE로 공통 오류 종류를 반환한다.
```

잠금 SELECT·INSERT ID 반환은 실제 필요한 쿼리만 지원하는 메서드로 추가한다. 임의 SQL 파서·범용 ORM·모든 DB 문법을 추상화하는 새 프레임워크를 만들지 않는다. SqlKata가 이미 지원하고 동일 동작을 검증한 CRUD를 provider별 저장소 3개로 복제하지 않는다.

연결 팩터리와 불변 provider 설정은 singleton으로 등록할 수 있지만 **열린 DbConnection·DbTransaction·QueryFactory는 공유 singleton으로 등록하지 않는다.** 작업마다 독립 연결을 열고 하나의 작업 안에서는 같은 연결·트랜잭션을 끝까지 사용한다. QueryFactory와 connection의 dispose 책임을 명확히 하여 transaction 종료 전에 연결을 닫지 않는다.

AccountRepository·GameRepository·MasterDataProvider의 `new MySqlConnection`, `new MySqlCompiler`를 검색하여 팩터리 사용으로 바꾼다. 이후 DBWorker로 옮기는 RuntimeRepository·OperationReceiptStore·NPC 저장소도 같은 방식을 사용한다. 저장소 인터페이스의 IAccountRepository 등은 유지하고 DI 등록에서 공통 구현을 연결한다.

DB01의 완료 기준은 3종 provider 등록과 프로젝트 컴파일, SQLite 실제 연결·기본 CRUD, 잘못된 설정의 시작 실패, 공통 저장소의 MySQL 생성 코드 제거다. 여기의 SQLite smoke 검증은 격리된 임시 파일의 작은 probe 테이블을 사용하며 DB02의 전체 애플리케이션 스키마에 의존하지 않는다. DB02 이후 실제 계정·캐릭터 저장소 검증으로 확장한다. 운영 DB의 실제 계약 검증은 DB03에서 수행하며 DB01 완료만으로 세 엔진 통합 성공을 주장하지 않는다.

### 19.7 DB별 스키마·값 표현·키 반환

다음 매핑은 신규 개발 스키마의 공통 계약이다. 기존 MySQL 스키마를 자동 변경하라는 지시가 아니다.

| 데이터 의도 | SQLite | MySQL | PostgreSQL |
| --- | --- | --- | --- |
| 자동 생성 AccountId·CharacterId | `INTEGER PRIMARY KEY`다 | `BIGINT AUTO_INCREMENT`다 | `BIGINT GENERATED BY DEFAULT AS IDENTITY`다 |
| 일반 long·버전·epoch | `INTEGER`다 | `BIGINT`다 | `BIGINT`다 |
| int/0·1 플래그 | `INTEGER`와 필요 CHECK다 | `INT` 또는 `TINYINT`와 필요 CHECK다 | `INTEGER` 또는 `SMALLINT`와 필요 CHECK다 |
| 위치·속도 | `REAL`이다 | `FLOAT`다 | `REAL`이다 |
| 이름·GUID·토큰 아닌 식별 문자열 | `TEXT`와 길이 검증이다 | 지정 길이 VARCHAR와 비교 정책이다 | 지정 길이 VARCHAR와 비교 정책이다 |
| OperationReceipt.ResponseJson | `TEXT`다 | `LONGTEXT`다 | `TEXT`다 |
| 임대·완료 시각 | Unix millisecond `INTEGER`다 | Unix millisecond `BIGINT`다 | Unix millisecond `BIGINT`다 |

ResponseJson은 DB에서 JSON 경로 검색을 하지 않으므로 이번에는 문자열로 통일한다. 공통 저장소에서 JSON/JSONB 전용 연산을 사용하지 않는다. JSON 유효성은 응답 DTO 직렬화와 역직렬화로 검사한다. 논리 플래그는 기존 코드와 맞춰 0·1을 쓰며 DB마다 bool/int 반환이 달라서 실패하지 않게 한다.

ID는 삽입 작업의 같은 연결·트랜잭션에서 반환받는다. SQLite의 last_insert_rowid, MySQL의 LAST_INSERT_ID, PostgreSQL의 RETURNING에 대응하는 provider 경로 또는 검증된 SqlKata ID 반환을 사용한다. 다른 연결에서 마지막 ID를 조회하거나 `MAX(Id)`를 사용하지 않는다. fixture가 고정 ID를 삽입한 뒤 자동 ID가 충돌하지 않는지도 DB02/DB03에서 확인한다.

PostgreSQL을 위해 테이블·컬럼 이름의 대소문자를 DDL과 쿼리에서 정확히 맞춘다. 현재 NickName/Nickname 혼용은 저장 컬럼 `Nickname`으로 정리하고 DTO의 NickName은 매핑으로 유지한다. SqlKata 식별자 quoting과 수동 SQL의 quoting이 일치해야 한다. 사용자 입력을 테이블/컬럼 이름으로 받지 않는다.

닉네임·이메일의 비교 정책은 provider 기본 collation에 맡기지 않는다. 신규 개발 fixture의 기본 계약은 이름과 이메일 저장값에 대한 대소문자 구분 비교이며 세 DB에 동일하게 적용한다. 기존 MySQL이 대소문자 비구분 정책이라면 기존 정책·충돌 데이터를 먼저 기록하고, 실제 운영 이전 전에 동일 비교 정책으로 맞추는 별도 스키마/데이터 검증을 수행한다. provider 설정 변경만으로 기존 고유성 정책을 조용히 변경하지 않는다.

게임 코드에서 입력 길이와 값 범위를 검증하고 DB 제약도 가능한 범위에서 맞춘다. SQLite의 유연한 타입 저장 때문에 잘못된 긴 문자열·0 이하 ID·잘못된 플래그가 테스트를 통과하지 않게 한다. 명시적 ORDER BY가 필요한 목록을 DB 기본 반환 순서에 의존시키지 않는다.

### 19.8 트랜잭션·잠금·시각·재시도

SQLite는 같은 DB의 동시 쓰기를 제한하므로 MySQL/PostgreSQL의 행 잠금 구문을 그대로 실행하지 않는다. SQLite provider의 쓰기 작업은 파일별 gate를 확보한 후 비지연 쓰기 트랜잭션으로 시작하고 읽기→조건 검사→변경→receipt 기록을 같은 트랜잭션 안에서 수행한다. Microsoft.Data.Sqlite의 실제 BeginTransaction 오버로드를 확인하여 이 의미를 구현한다. 근거는 [SQLite 격리 설명](https://www.sqlite.org/isolation.html)과 [Microsoft.Data.Sqlite 트랜잭션 문서](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/transactions)다.

MySQL·PostgreSQL은 read-modify-write 대상 행을 FOR UPDATE 등 해당 provider의 잠금 SELECT로 보호한다. 별도 연결에서 잠근 뒤 다른 연결로 변경하지 않는다. 새 행이 아직 없는 RequestId 경쟁은 UNIQUE 제약과 receipt 규칙으로 처리한다. 모든 provider의 UPDATE에는 필요한 OwnerId·OwnerEpoch·ExpectedVersion·미만료 조건을 그대로 유지한다.

SQLite 개발 설정은 다음과 같다.

1. 초기화 단계에서 WAL을 설정하고 실제 journal mode가 적용됐는지 확인한다. WAL이 동시 writer 수를 여러 개로 바꾸는 것으로 이해하지 않는다.
2. 연결마다 FK를 활성화하고 활성 상태를 확인한다. 초기화 연결 한 번에만 적용하고 다른 연결에서는 해제된 상태로 두지 않는다. [SQLite PRAGMA 문서](https://www.sqlite.org/pragma.html#pragma_foreign_keys)에 따라 트랜잭션 시작 전에 설정한다.
3. busy/command timeout은 SQLite 드라이버가 실제 사용하는 설정으로 명시한다. 개발 기본 잠금 대기는 1초 이내로 두고 요청 전체의 남은 시간보다 길게 대기하지 않게 한다.
4. 같은 물리 Game 파일의 정상 writer는 해당 월드 DBWorker 하나다. gate는 프로세스 내부 최적화이고 프로세스 간 정확성은 SQLite 트랜잭션·제약과 조건부 UPDATE가 담당한다.
5. Master 파일은 명시적 초기화/마이그레이션 이후 런타임에서 읽기 용도로 사용한다. 서버마다 startup seed를 실행하여 같은 파일을 경쟁 갱신하지 않는다.
6. DB 관련 작업을 MonoGame Update·Gateway 패킷 워커·Field/NPC 루프에서 직접 실행하지 않는다. Microsoft.Data.Sqlite의 Async API 이름만 보고 실제 비동기 I/O라고 가정하지 않는다. [Microsoft.Data.Sqlite 비동기 제한](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/async)을 참고한다.

DB 시각은 lease 대상 행/쓰기 권한을 확보한 **뒤**에 같은 연결에서 읽는다. provider는 UTC wall-clock을 Unix millisecond로 변환한다. PostgreSQL의 트랜잭션 시작 시각처럼 긴 트랜잭션 동안 고정되는 값을 lease 갱신 기준으로 사용하지 않는다. 필요 시 clock_timestamp에 대응하는 현재 시각 경로를 사용하고, SQLite/MySQL도 해당 문장 실행 시각의 UTC를 사용한다. DB별 시각 SQL과 정수 변환은 provider 안에 둔다.

시각 계산의 기본 식은 `expiresAt = databaseNowMs + leaseSeconds * 1000L`이며 만료는 `expiresAt <= databaseNowMs`다. 서버 로컬 문자열·문화권·클라이언트 전송 시각으로 비교하지 않는다. 테스트 시각 주입은 허용하되 기본 런타임 provider가 임의 애플리케이션 시계로 fallback하지 않게 한다.

오류와 재시도 규칙은 다음과 같다.

- 중복 RequestId 예외가 발생하면 그 트랜잭션을 끝낸 뒤 새 읽기 작업으로 receipt를 확인한다. PostgreSQL에서는 오류로 중단된 transaction을 rollback 또는 savepoint 복구 없이 계속 사용할 수 없다. 이번 설계는 전체 rollback 후 재조회 방식이다. [PostgreSQL 트랜잭션 문서](https://www.postgresql.org/docs/current/tutorial-transactions.html)를 근거로 한다.
- SQLite Busy, MySQL deadlock, PostgreSQL serialization/deadlock 등 확인된 일시 충돌만 최대 3회 재시도한다. 문장 하나가 아니라 전체 트랜잭션을 다시 시작한다.
- 전체 HTTP 요청 기한이 먼저 끝나면 재시도를 중단한다. DB01에서 provider별 timeout 동작을 확인하고 테스트에서 실제 경과시간도 측정한다.
- 원본 제약 위반·잘못된 입력·owner/epoch/version 충돌은 무조건 재시도하지 않는다.
- commit 결과가 불명확하면 T13의 동일 RequestId 결과 확인을 사용한다. 새로운 RequestId를 만들어 재실행하지 않는다.
- 예외 메시지 문자열에 의존하지 않고 provider의 오류 번호·SQLSTATE를 매핑한다. SQLite busy를 잘못된 비밀번호나 캐릭터 없음으로 반환하지 않는다.

### 19.9 DB02 — 스키마·마이그레이션·개발 초기화

파일 배치는 다음처럼 고정한다.

```text
database/schema/sqlite/{account,master,game}.sql
database/schema/mysql/{account,master,game}.sql
database/schema/postgresql/{account,master,game}.sql
database/migrations/{sqlite,mysql,postgresql}/...
database/fixtures/worlds.json
database/fixtures/character-defaults.json
database/fixtures/npcs.json
tools/DatabaseSetup/DatabaseSetup.csproj
tools/local/Initialize-Development.ps1
```

DatabaseSetup은 SharedPersistence를 사용하는 로컬 CLI다. 논리적으로 같은 fixture를 세 종류 SQL로 각각 손으로 복제하지 않고 JSON fixture를 선택한 provider의 파라미터 INSERT로 적재한다. 스키마와 DDL 변경은 DB별 파일로 관리한다.

SQLite 초기화는 account.db·master.db·game-world-1.db·game-world-2.db를 명시적으로 생성하고 스키마 버전·기준 행을 확인한다. 스키마 버전은 각 DB의 SchemaVersion 테이블에서 Version·AppliedAtUnixMs로 관리한다. 재실행은 기존 버전과 fixture 일치 여부를 확인하며 사용자 캐릭터를 지우거나 기존 마스터를 무조건 덮어쓰지 않는다.

기존 SQLite 파일이 있으나 스키마가 다르면 초기화 성공처럼 지나가지 않고 적용할 migration을 요구한다. 테스트의 임시 SQLite 디렉터리는 일반 개발 데이터와 분리한다. 기본 경로는 파일 기반이며, 연결마다 DB가 사라질 수 있는 단순 `:memory:`를 여러 연결 통합 테스트의 기본값으로 사용하지 않는다.

마이그레이션은 서버 시작 시 자동 적용하지 않는다. 특히 MySQL DDL에는 implicit commit이 발생하는 구문이 있으므로 DDL 전체가 한 rollback으로 복구된다고 가정하지 않는다. provider별 적용·실패·재실행 절차를 기록한다. 근거는 [MySQL implicit commit 문서](https://dev.mysql.com/doc/refman/8.0/en/implicit-commit.html)다.

초기화 명령의 제안 계약은 다음과 같다. 다음 구현 세션에서 도구가 만들어진 뒤 사용한다.

```powershell
dotnet run --project tools/DatabaseSetup/DatabaseSetup.csproj -- --provider Sqlite --initialize-development
dotnet run --project tests/ImplementationChecks/ImplementationChecks.csproj -- --provider Sqlite
```

DB02는 먼저 T03 실행에 필요한 초기 SQLite 스키마를 제공하고, T11·T13·T22의 Runtime·Receipt·NPC 테이블까지 추가한다. 최종 완료는 세 provider의 스키마/증분 파일, 공통 fixture, SQLite 전체 초기화·재실행·데이터 보존 검증이 끝난 상태다. MySQL·PostgreSQL의 실제 생성/이전/계약 실행은 DB03에 결과를 기록한다.

### 19.10 DB03 — 세 DB 계약 검증과 운영 전환

동일 테스트 코드를 `--provider Sqlite`, `--provider MySql`, `--provider PostgreSql` 인자로 실행하도록 ImplementationChecks를 확장한다. 테스트마다 격리된 SQLite 파일 또는 개발 전용 DB/schema를 사용한다. SqlKata가 출력한 SQL 문자열 비교만으로 엔진 검증을 대체하지 않는다.

| 검증 ID | 모든 provider에서 확인할 결과 |
| --- | --- |
| R01 | 설정한 연결/Compiler만 선택하고 미등록 provider·누락 연결·잘못된 SQLite 경로를 시작 시 거절한다 |
| R02 | Account·Master·각 월드 Game이 분리되고 다른 월드의 동일 CharacterId와 충돌하지 않는다 |
| R03 | 계정·캐릭터 생성 ID를 정확히 돌려주고 병렬 insert·fixture 고정 ID 뒤에도 키가 섞이지 않는다 |
| R04 | 생성·삭제·NPC batch 중간 실패가 전체 rollback되고 FK·삭제 필터가 동일하게 동작한다 |
| R05 | 이메일·닉네임·GUID의 비교·길이·NULL·플래그·정렬·Unicode 저장이 정한 공통 계약과 일치한다 |
| R06 | writer acquire 경쟁에서 한 번만 소유하고 옛 epoch save/release를 거절한다 |
| R07 | 동일 RequestId 동시 호출·commit 응답 소실·다른 payload 재사용에서 변경 횟수와 반환 결과가 정확하다 |
| R08 | 잠금 대기 뒤 DB 시각을 새로 읽고 임대 경계의 만료/갱신/인계를 동일하게 판정한다 |
| R09 | Busy/deadlock/serialization 충돌이 제한된 전체 transaction 재시도 또는 명시적 실패로 끝난다 |
| R10 | 스키마 초기화 재실행·증분 migration이 사용자 데이터를 보존하고 실제 엔진의 DDL 실패를 정직하게 기록한다 |
| R11 | 새 빈 대상 DB에 같은 fixture를 구성하고 Provider/연결 설정만 바꿨을 때 같은 서버 API·캐릭터 이동·저장이 동작한다 |
| R12 | SQLite를 사용해도 Token Redis·Character Redis가 그대로 동작하며 Redis를 관계형 DB로 대체하지 않는다 |

운영 전환 순서는 대상 MySQL/PostgreSQL 준비 → 해당 DDL/기준 자료 적용 → DB03 계약 검증 → 서버 프로세스 종료 → 모든 DB 접근 서버의 Provider/연결 설정 변경 → 정상 시작·종단 검증이다. 실행 중 열린 연결을 다른 엔진으로 갈아끼우는 hot switch는 구현하지 않는다.

SQLite 개발 데이터는 운영 데이터로 자동 복사하지 않는다. 기존 데이터를 이전할 필요가 생기면 ID·외래 참조·계정 hash/salt·닉네임 비교·버전·스키마 차이·자동 생성 ID 다음 값·행 수 검증을 포함한 별도 이전 작업으로 준비한다. 설정 변경으로 운영 DB가 SQLite 파일의 내용을 읽을 수 있다고 설명하지 않는다.

DB03은 실제 세 엔진에서 R01~R12 및 DB 관련 D/S 시나리오를 실행한 후 체크한다. SQLite만 사용 가능한 환경에서는 SQLite 결과를 남기고 MySQL·PostgreSQL을 미실행으로 기록하며 다른 독립 작업은 계속한다. 그 상태에서 DB03·T28 전체 완료 체크는 하지 않는다.

## 20. T12~T13 — DBWorkerServer

### 20.1 프로젝트와 파일별 책임

`DBWorkerServer/DBWorkerServer.csproj`는 .NET 10 ASP.NET Core Web 프로젝트다. SharedPersistence의 DI 등록으로 선택한 관계형 DB를 사용한다. 공통 SqlKata·Serilog 버전은 기존 프로젝트와 맞추며 provider 드라이버는 SharedPersistence에서 관리한다. 월드당 프로세스 하나이며 한 프로세스가 자신의 GameDB 하나에만 접속한다.

| 파일 | 구현할 내용 |
| --- | --- |
| `DBWorkerServer/Program.cs` | 설정 검증, DI, 내부 인증, API와 종료 수명을 등록한다 |
| `DBWorkerServer/DbWorkerOptions.cs` | WorldId·GameDb·MasterDb·호출자별 내부 인증 설정·동시 작업 제한을 둔다 |
| `DBWorkerServer/Api/CharacterEndpoints.cs` | 목록·생성·삭제·입장 정보·로딩 API를 연결한다 |
| `DBWorkerServer/Api/RuntimeEndpoints.cs` | writer 획득·갱신·해제·저장·인계 API를 연결한다 |
| `DBWorkerServer/Api/NpcEndpoints.cs` | T22에서 NPC 로딩·저장·소유권을 연결한다 |
| `DBWorkerServer/Application/CharacterService.cs` | 캐릭터 입력·원본 소유자·업무 결과를 처리한다 |
| `DBWorkerServer/Infrastructure/GameRepository.cs` | T03의 정상 트랜잭션 코드를 옮기고 원본 DB 접근을 담당한다 |
| `DBWorkerServer/Infrastructure/RuntimeRepository.cs` | owner/epoch/version 조건부 쿼리를 담당한다 |
| `DBWorkerServer/Infrastructure/OperationReceiptStore.cs` | 같은 트랜잭션의 요청 중복 방지와 결과 조회를 담당한다 |
| `DBWorkerServer/Infrastructure/MasterDataProvider.cs` | 캐릭터 생성용 마스터를 로딩·검증한다 |
| `SharedProtocol/CharacterServiceDtos.cs` | 내부 캐릭터 DTO와 명시적 오류 코드를 정의한다 |
| `SharedProtocol/RuntimeServiceDtos.cs` | 원본 상태·저장·writer 수명의 DTO를 정의한다 |

저장소 코드는 단순 복사 후 양쪽에서 계속 사용하는 형태로 남기지 않는다. T15 전환 전까지는 기존 Login 구현으로 중간 검증하고, 전환 이후 GameDB 작업 구현은 DBWorker 한 곳만 유지한다.

### 20.2 내부 HTTP 공통 규칙

모든 API는 POST JSON이며 요청에 WorldId가 들어간다. 설정 WorldId와 다르면 DB 연결 전에 거절한다. 인증 헤더의 서비스 식별자와 키를 서버 설정의 허용 호출자에 대조한다. 본문의 `callerRole` 주장으로 권한을 부여하지 않는다.

- CharacterInfo에는 캐릭터 목록·생성·삭제·입장 정보·기본 외형을 허용한다.
- Field에는 캐릭터 로딩·writer 획득/갱신/해제·저장/인계를 허용한다.
- NPC에는 NPC 로딩·소유권·저장만 허용한다.
- TCP 공개 클라이언트에 내부 API 주소·키를 노출하지 않는다.

응답은 `result`, `requestId`, 요청별 `data`를 사용한다. 공통 내부 오류는 `0=성공`, `1=잘못된 입력`, `2=월드 불일치`, `3=없음`, `4=소유자 불일치`, `5=활성 상태 충돌`, `6=버전 충돌`, `7=DB 장애`, `8=과부하`, `9=같은 RequestId의 다른 내용`이다. Character CRUD의 기존 외형 오류 등은 별도 `characterErrorCode`로 기존 HTTP enum 숫자를 보존하여 전달한다.

DBWorker는 MySQL·PostgreSQL에서 기본 64개, SQLite에서 기본 8개의 동시 DB 작업만 허용한다. SQLite의 같은 파일 쓰기는 별도 1개 gate로 직렬화한다. 대기열을 무한히 만들지 않고 즉시 접수 불가이면 HTTP 503 + result=8을 반환한다. 모든 SQL은 파라미터를 사용한다. 제한과 transaction disposal은 예외·취소에서도 finally로 해제한다. 응답을 보내기 전 DB commit이 실제 성공해야 한다.

### 20.3 캐릭터 원본 API

| 경로 | 요청의 추가 필드 | 결과 |
| --- | --- | --- |
| `/internal/characters/list` | AccountId다 | ID·닉네임·레벨·외형이 연결된 목록이다 |
| `/internal/characters/create` | RequestId·AccountId·CreateCharacterInfo다 | 생성 CharacterId와 업무 결과다 |
| `/internal/characters/delete` | RequestId·AccountId·CharacterId·NickName이다 | 소유자·삭제·접속 상태 검증 후 결과다 |
| `/internal/characters/entry` | AccountId·NickName이다 | CharacterId·ChannelId·MapId이며 캐시 없이 원본을 확인한다 |
| `/internal/characters/defaults` | 추가 필드가 없다 | T03과 같은 검증된 기본 외형이다 |
| `/internal/characters/load` | AccountId·CharacterId·OwnerId·OwnerEpoch다 | 기본 정보·외형·맵·위치·StateVersion이다 |

삭제는 대상 Runtime 행의 활성 writer 임대가 있으면 거절한다. create/delete는 AccountId 검증과 원본 행 변경을 동일 트랜잭션에서 끝낸다. entry는 삭제 여부·소유자·채널·맵을 원본에서 검사하며 클라이언트 캐시 결과를 신뢰하지 않는다.

T12 완료는 DBWorker 단독 API가 정상·실패 트랜잭션을 통과하고 WorldId가 다른 요청으로 다른 GameDB에 접근하지 않는 상태다.

### 20.4 writer 소유권과 저장 버전

Field가 캐릭터를 변경할 권한을 writer 소유권으로 관리한다. OwnerId는 필드 인스턴스·입장 시도에 대응하는 GUID이고 OwnerEpoch는 DB가 발급하는 단조 증가값이다. 클라이언트나 Gateway가 OwnerEpoch를 임의 생성하지 않는다.

| 경로 | 핵심 동작 |
| --- | --- |
| `/internal/runtime/acquire` | DB별 쓰기 트랜잭션/행 잠금으로 경쟁을 막고 임대가 비었거나 만료됐을 때 OwnerId를 지정하고 OwnerEpoch를 1 증가시킨다 |
| `/internal/runtime/renew` | CharacterId·OwnerId·OwnerEpoch가 같고 아직 만료 전인 경우에만 임대를 갱신한다 |
| `/internal/runtime/save` | 같은 writer·미만료 임대·ExpectedVersion을 확인한 뒤 맵/위치와 버전을 갱신한다 |
| `/internal/runtime/release` | 같은 writer인 경우만 owner와 임대를 비운다. OwnerEpoch는 줄이지 않는다 |
| `/internal/runtime/transfer` | 기존 writer 검증과 최종 위치 저장, 새 OwnerId·증가 epoch 설정을 하나의 트랜잭션으로 실행한다 |

기본 DB writer 임대는 20초이며 Field는 5초마다 갱신한다. DB 임대 비교에는 provider가 같은 연결에서 읽은 DB UTC 시각을 Unix millisecond 정수로 변환하여 사용한다. 긴 잠금 대기 이전에 얻은 시각을 재사용하지 않는 규칙은 19.8절에 따른다. Field가 갱신 성공을 10초 동안 확인하지 못하면 이동 처리를 중단하고 세션 종료를 시작한다. Redis 계정 임대와 DB writer는 서로 다른 보호 장치이며 한쪽 성공만으로 전체 성공을 판단하지 않는다.

Save 요청 필드는 `RequestId, WorldId, CharacterId, OwnerId, OwnerEpoch, ExpectedVersion, MapId, PositionX, PositionY`다. Runtime 쿼리는 이 owner·epoch·version·미만료 조건이 모두 맞는 경우에만 UPDATE한다. 성공 시 StateVersion을 1 증가시키고 NewVersion을 반환한다. 좌표는 유한수·지원 맵 범위 조건을 검사한다. 실제 충돌과 이동 속도는 Field가 권한을 갖고 검사한다.

이전 Field에서 늦게 도착한 저장은 OwnerEpoch가 다르므로 거절한다. 신규 owner가 생긴 뒤 이전 owner의 release가 도착해도 새 소유권을 지우지 않는다. 같은 OwnerId의 acquire 재전송은 RequestId receipt로 원래 epoch를 반환한다.

### 20.5 중복 실행 방지와 응답 소실

create/delete/save/acquire/transfer 같은 상태 변경에는 RequestId를 필수로 받는다. RequestId는 호출자가 작업 시작 시 만든 GUID N 문자열이고 **재시도 때 바꾸지 않는다**.

1. 서버가 명시적 DTO 필드 순서·InvariantCulture 숫자 표현으로 정규화한 요청의 SHA-256을 계산한다. 토큰·키는 입력 hash 대상에 넣지 않는다.
2. 같은 DB 트랜잭션에서 RequestId를 OperationReceipt에 예약한다. 이 행은 commit 전에는 완료 결과로 노출하지 않는다.
3. 실제 변경을 실행하고 ResponseJson을 채운 후 receipt와 변경을 같이 commit한다.
4. 다른 요청이 같은 RequestId를 동시에 사용하면 unique 제약에 따라 중복을 식별한다. 실패한 트랜잭션을 rollback/dispose한 뒤 새 읽기 작업으로 기존 완료 결과를 확인한다. 오류가 발생한 PostgreSQL 트랜잭션 안에서 계속 SELECT하지 않는다.
5. 이미 완료된 동일 Operation·PayloadHash이면 저장된 응답을 반환하고 변경을 반복하지 않는다.
6. 같은 RequestId인데 종류·내용이 다르면 result=9로 거절한다.
7. rollback된 요청에는 성공 receipt가 남지 않는다. 완료되지 않은 receipt를 성공으로 읽지 않는다.
8. `/internal/operations/result`는 WorldId·RequestId로 결과 존재 여부를 조회한다. 호출 권한도 원래 작업 종류에 맞게 검사한다.

HTTP timeout은 commit 실패를 뜻하지 않는다. 호출자는 같은 RequestId로 결과를 확인하거나 동일 요청을 제한적으로 재전송한다. 조회에서 잠깐 결과가 없다고 새 RequestId로 동일 변경을 실행하지 않는다.

### 20.6 Field 저장 작업 규칙과 완료 조건

캐릭터별로 저장 작업 하나만 진행한다. 현재 저장 요청의 값·RequestId·ExpectedVersion은 완료될 때까지 바꾸지 않는다. 저장 중 새 이동이 생기면 최신 메모리 상태를 dirty로 유지하고 기존 ACK 뒤 다음 요청을 만든다. 오래된 ACK가 최신 dirty 상태를 지우지 않도록 snapshot revision도 기록한다.

T13 완료 검증은 같은 save 2회에 버전 1회 증가, 응답 소실 뒤 결과 조회, 재시작된 새 Field 이후 옛 epoch 저장 거절, 만료 임대 저장 거절, 다른 월드 RequestId 격리를 포함한다.

## 21. T14~T15 — CharacterInfoServer와 Login 전환

### 21.1 파일과 외부 의존

새 프로젝트는 `CharacterInfoServer/CharacterInfoServer.csproj`이며 .NET 10 ASP.NET Core Web을 사용한다. `Program.cs`, `CharacterInfoOptions.cs`, `Api/CharacterEndpoints.cs`, `Application/CharacterService.cs`, `Infrastructure/DbWorkerClient.cs`, `Infrastructure/CharacterCache.cs`, `README.md`를 만든다. DB 접속 패키지는 추가하지 않는다. HTTP와 Character Redis만 필요하다.

`CharacterInfoOptions.Worlds`는 `{WorldId, DbWorkerBaseUrl, ServiceId, InternalKey}`의 설정 목록이다. WorldId 중복·잘못된 URL·빈 키를 시작 시 거절한다. 사용자 입력 URL로 DBWorker를 선택하지 않는다.

Login 전용 내부 API는 DBWorker와 같은 캐릭터 경로를 제공한다. Login의 인증된 AccountId·요청 정보를 받고 응답은 기존 공개 HTTP DTO에 필요한 정보만 반환한다. DBWorker의 연결 정보나 원본 내부 예외를 공개하지 않는다.

### 21.2 캐시 정책

캐시 대상은 캐릭터 목록과 외형뿐이다. entry·소유자 검사·삭제 가능 상태·writer 로딩은 캐시를 사용하지 않는다.

```text
목록 key: characters:{worldId}:{accountId}:list
세대 key: characters:{worldId}:{accountId}:generation
기본 TTL: 3초다
캐시 값: generation, readStartedAtUtc, characters다
```

읽기 순서는 generation 확인 → 유효 캐시 확인 → miss이면 DBWorker 조회 → 같은 generation일 때만 캐시 저장이다. 캐시 저장 직전에 generation 비교와 SET을 Redis Lua 한 번으로 수행하여 늦은 조회가 삭제 후 캐시를 다시 채우지 않게 한다. 캐시 TTL의 최대 기한은 DBWorker 조회 시작 후 3초다. 오래 걸린 조회 결과에 새로 3초를 붙이지 않는다.

생성·삭제 성공 후 generation 증가와 목록 삭제를 하나의 Redis 작업으로 수행한다. 요청 timeout은 DB commit 여부가 불명확하므로 해당 계정 캐시도 무효화하고 결과 확인으로 진행한다. 캐시 장애가 원본 변경을 rollback한 것으로 처리되면 안 된다.

Redis가 실패하면 목록은 DBWorker에서 읽는다. 무효화 실패 시 다른 인스턴스에 기존 캐시가 최대 남은 TTL 동안 보일 수 있음을 문서화한다. 생성·삭제 직후 목록은 `Refresh=true`로 강제 원본 조회한다. Login의 CharacterList DTO에 선택 bool Refresh를 추가하고 클라이언트는 변경 직후에만 true를 보낸다. 민감한 입장·삭제 검증은 항상 원본 조회이므로 오래된 목록으로 잘못 입장하지 않는다.

### 21.3 오류 매핑과 완료 기준

DBWorker의 characterErrorCode가 있으면 기존 Login HTTP ErrorCode를 보존한다. 공개 HTTP enum의 추가 값은 `CharacterServiceUnavailable=27`, `CharacterBusy=28`, `InvalidRequestId=29`로 정한다. 내부 인증·네트워크·503은 27, 원본 활성 writer 충돌은 28, 잘못된/다른 내용의 재사용 RequestId는 29로 변환한다. DTO 문서·클라이언트 매핑도 함께 갱신한다. 내부 서버 오류를 HTTP 성공 result=0으로 변환하지 않는다.

T14 완료 검증은 cache hit/miss, 월드·계정 key 격리, create/delete 직후 강제 갱신, 조회와 삭제 경쟁, Redis 중지 시 원본 조회, DBWorker 중지 시 명시적 실패다.

### 21.4 LoginServer의 최종 의존 전환

1. `LoginServer/Application/Ports/ICharacterInfoClient.cs`를 추가한다. 목록·생성·삭제·입장 정보·기본 외형만 선언한다.
2. `Infrastructure/CharacterInfo/CharacterInfoClient.cs`가 HttpClient로 내부 API를 호출하게 한다.
3. 기존 CharacterListService·CreateCharacterService·DeleteCharacterService·EnterFieldService·CharacterCreationDefaultsService를 새 포트에 연결한다.
4. API Controller는 현재 공개 계약을 유지한다. 서비스에서 내부 응답을 Application Result로 변환한다.
5. GameRepository와 IGameRepository의 Login 내부 사용처를 검색하고 모두 사라진 후 제거한다.
6. Login의 MasterDataProvider는 공개 월드 정보만 조회하게 줄인다. 생성 마스터와 GameDB 접속 문자열 조립은 DBWorker 책임이다.
7. 최종 Login의 MasterDB World SELECT에서 DbAddress·DbUserId·DbPassword·DbName 등 GameDB 자격 증명을 읽지 않는다.
8. Login 설정에는 AccountDb·Token Redis·MasterDB 월드 읽기·CharacterInfo URL/키만 남긴다.
9. 실제 네트워크 경로 `Login → CharacterInfo → DBWorker → GameDB`를 계정·월드·RequestId 상관 로그로 확인한다.

T15 완료는 Login에서 GameDB 접근 권한을 제거한 개발 계정으로도 캐릭터 전체 API가 동작하는 상태다. 테스트 통과를 위해 직접 DB fallback을 남기지 않는다.

## 22. T16 — 최종 입장 ticket과 접속 수명

### 22.1 A/B 인증 구조를 교체하는 범위

T01~T10의 `UserInfo.AuthTokenForField` 문자열 비교와 HTTP EnterField 시 `Status=1` 설정은 중간 구현이다. 최종 구현에서는 다음 분리된 키를 사용한다. 변경은 Login·Gateway를 함께 반영하고 이전 입장 토큰과 새 ticket을 동시에 허용하는 무기한 fallback을 만들지 않는다.

| key | 값·수명 |
| --- | --- |
| `login:{accountId}` | 기존 HTTP 인증 UserInfo와 1일 TTL이다 |
| `login-generation:{accountId}` | 로그인마다 새 GUID이며 login과 같은 TTL이다 |
| `field-ticket:{tokenHash}` | AccountId·CharacterId·WorldId·ChannelId·MapId·LoginGeneration이며 30초 TTL이다 |
| `online-account:{accountId}` | GatewayInstanceId·AdmissionId에 대응하는 OwnerToken이며 20초 임대다 |

여기서 tokenHash는 랜덤 입장 토큰의 SHA-256이다. ticket 원문·해시·인증키를 로그에 기록하지 않는다. 키 예시의 중괄호는 대입 설명이며 Redis Cluster hash tag를 뜻하지 않는다. 이번 로컬 구현은 단일 Token Redis이며 Cluster 다중 슬롯 스크립트 지원을 주장하지 않는다.

### 22.2 로그인과 ticket 발급

1. HTTP Login은 비밀번호를 확인한 뒤 활성 online-account가 있으면 중복 로그인으로 거절한다. 기존 플레이 중 세션을 새 HTTP 로그인으로 몰래 무효화하지 않는다.
2. 활성 접속이 없을 때 login과 login-generation을 같은 Redis 스크립트에서 갱신한다. 검사와 SET 사이 경쟁을 없앤다.
3. EnterField는 인증 generation, 캐릭터 원본 소유자·삭제·월드·채널·MapId를 확인한다.
4. 기존 EnterField의 `Status=EnterField` 선설정을 제거한다. HTTP 인증 레코드를 실제 필드 상태로 취급하지 않는다.
5. 30초 ticket을 저장하고 기존 EnterFieldResponse의 EnterFieldToken 필드로 원문 토큰을 반환한다.
6. ticket 발급 시 연결된 계정이면 거절한다. 재발급된 서로 다른 ticket이라도 실제 접속 확보는 다음 원자적 소비에서 하나만 성공한다.

### 22.3 Gateway의 원자적 소비와 계정 임대

Gateway는 Redis 전용 워커에서 ticket을 조회·검증한다. 잘못된 계정·담당 월드·빈 필드는 소비하지 않고 거절한다. 최종 소비는 하나의 Lua 실행에서 다음을 수행한다.

1. ticket 값이 앞서 검증한 원문과 같은지 비교한다.
2. login-generation이 ticket의 LoginGeneration과 같은지 확인한다.
3. online-account가 없을 때만 새 OwnerToken을 20초 임대로 저장한다.
4. 1~3을 모두 만족한 경우에만 ticket을 삭제한다.
5. 하나라도 실패하면 ticket을 소비하거나 다른 계정 임대를 변경하지 않는다.

Redis 반환은 성공·만료/없음·generation 불일치·계정 접속 중·저장소 장애를 구분한다. 같은 ticket을 두 Gateway가 동시에 사용해도 한 번만 성공해야 한다. 프로세스 로컬 UserManager 중복 검사는 추가 방어로 유지한다.

Gateway는 5초마다 OwnerToken 비교 후 PEXPIRE하는 스크립트로 계정 임대를 갱신한다. 해제는 같은 OwnerToken일 때만 DEL한다. 늦은 연결 해제 이벤트가 새 로그인 소유자를 지우지 않는다. 10초간 갱신 확인이 없으면 해당 클라이언트를 종료한다.

### 22.4 실패와 정상 퇴장

ticket 소비 뒤 Field 입장이 실패하면 같은 OwnerToken만 해제한다. 이미 소비한 ticket을 복원하지 않는다. 계정 임대 해제 후 사용자는 기존 HTTP 인증으로 새 EnterField ticket을 요청할 수 있다. 로그인 generation 자체가 만료됐다면 다시 로그인한다.

정상 퇴장을 위해 공개 TCP `LeaveFieldRequest=1102`와 `LeaveFieldResponse=1103`을 추가한다. 요청은 PacketBase만, 응답은 `short Result`다. OnlineConnectionState에 Leaving을 추가한다.

정상 흐름은 클라이언트 Leave 요청 → Field 입력 중지 → 최종 저장 ACK → DB writer release → Field 등록 제거 → Gateway 계정 임대 조건부 해제 → Leave 성공 → TCP 종료 → 기존 HTTP 세션의 캐릭터 선택으로 돌아가는 순서다. 저장 실패·결과 불명은 성공 퇴장으로 표시하지 않는다. 종료 이유를 표시하고 재접속 시 DB에 확인된 마지막 저장 위치만 사용한다.

비정상 EOF는 같은 정리를 best-effort로 수행한다. 강제 종료 후 account/DB 임대 만료 전 재입장은 잠깐 거절될 수 있다. Redis UserInfo 전체 삭제나 무조건 DEL로 해결하지 않는다.

### 22.5 기존 HTTP 중복 잠금 수정

기존 authToken 자체를 잠금 key로 사용하는 코드를 `http-request:{accountId}`로 바꾼다. 요청마다 별도 랜덤 잠금 소유자 값을 SET NX PX로 저장하고 finally에서 그 값이 같은 경우만 삭제한다. 기존 DelNxAsync의 무조건 삭제를 비교 삭제로 교체한다.

잠금은 외부 HTTP 중복 실행 완전 보장 수단이 아니다. DB 변경의 정확성은 T13의 RequestId receipt·트랜잭션과 원본 소유자 조건이 보장한다. 클라이언트는 생성·삭제 재시도에 사용할 선택 RequestId를 요청 최초에 만들어 같은 논리 작업에서 유지한다. Login/CharacterInfo는 이 RequestId를 DBWorker까지 그대로 전달한다.

T16 완료에는 두 Gateway 동시 ticket 소비, token 만료, 같은 계정 중복, 늦은 release, 저장 실패 퇴장, 재입장, HTTP 잠금 만료 후 옛 finally가 새 잠금을 지우지 않는 검증을 포함한다.

## 23. T17~T20 — 실제 Field 상태·이동·게임 패킷

### 23.1 캐릭터 로딩·저장과 파일 변경

다음 파일을 FieldServer에 추가한다.

| 파일 | 책임 |
| --- | --- |
| `World/FieldWorld.cs` | 맵별 플레이어와 NPC 표시 상태를 소유한다 |
| `World/PlayerState.cs` | AdmissionId·DB writer·버전·좌표·입력·dirty 상태를 보관한다 |
| `World/FieldLoop.cs` | 고정 틱과 입력/결과 큐를 처리한다 |
| `Infrastructure/DbWorkerClient.cs` | 원본 로딩·저장·writer API의 HTTP를 수행한다 |
| `Infrastructure/DbOperationProcessor.cs` | DBWorker HTTP와 결과 이벤트를 Field 루프에서 분리한다 |
| `Networking/FieldGameServer.cs` | SuperSocketLite로 내부 Gateway TCP 연결을 받는다 |
| `Networking/FieldGameSession.cs` | 인증된 GatewayInstanceId와 WorldId를 보관한다 |
| `Networking/FieldPacketReceiveFilter.cs` | 기존 공유 헤더를 사용하여 내부 TCP 프레임을 나눈다 |

T08의 Join은 이제 즉시 고정 위치를 반환하지 않는다. 검증된 Gateway JoinRequest에 `MapId`, `AccountOwnerToken` 대신 비밀이 아닌 `AccountAdmissionId`, `GatewayInstanceId`를 포함한다. 계정 임대 갱신의 비밀 OwnerToken은 Gateway에 남긴다.

Field 입장 순서는 요청 검증 → 해당 맵 담당 확인 → 새 DB OwnerId로 acquire → owner/epoch를 제시하여 load → 원본 계정·맵·위치 검증 → Field 루프의 플레이어 등록 → Join 성공이다. 어느 단계든 실패하면 부분 등록을 제거하고 같은 DB writer만 해제한다. acquire 응답이 소실되면 같은 RequestId의 결과를 확인한다.

Field는 5초마다 dirty 플레이어를 저장하고, 퇴장·필드 인계에서는 최종 저장을 기다린다. DB 작업은 별도 워커가 수행하고 완료 이벤트를 Field 루프로 돌려준다. 루프 안에서 HttpClient/DB 응답을 기다리지 않는다. 메모리 위치는 Field가 권위자이고 재시작 후 복구 위치는 DB가 ACK한 마지막 버전이다.

DBWorker 장애 중에는 dirty 데이터를 유지한다. writer 갱신 성공이 10초 이상 없으면 이동을 멈추고 종료한다. 강제 종료 시 마지막 저장 이후 최대 저장 주기 동안의 이동이 유실될 수 있다. 모든 이동의 무손실 영속화를 구현했다고 보고하지 않는다.

### 23.2 공유 맵 자료

`SharedWorld/SharedWorld.csproj`를 .NET 10 순수 라이브러리로 추가한다. `MapDefinition.cs`, `TileType.cs`, `ObjectDefinition.cs`, `MapCatalog.cs`, `CollisionMap.cs`를 둔다. MonoGame의 Vector2·Rectangle·GraphicsDevice 참조는 넣지 않는다.

기존 `TestClient/Model/MapData.cs`, `MapObject.cs`, `TileType.cs`와 `FieldScene.BuildSampleMap`의 실제 지형·오브젝트를 근거로 공유 자료를 옮긴다. 타일 enum 숫자를 보존한다. 사각형은 정수 X/Y/Width/Height를 가진 순수 record로 표현하고 클라이언트 렌더러 경계에서만 MonoGame 타입으로 변환한다.

맵별 필드는 `MapId, Name, Width, Height, TileSize, Ground[], Objects[], SpawnX, SpawnY, Portals[]`다. 최초 Map1은 기존 40×24·64px 맵을 그대로 옮긴다. Map2는 같은 크기의 통행 가능한 작은 테스트 맵을 별도 정의한다. 지원 맵 fixture의 포털 위치와 목적지 spawn은 모두 CollisionMap으로 검사한다.

클라이언트·Field·NPC가 같은 SharedWorld 자료로 충돌 판정을 수행한다. 자료를 세 프로젝트에 복사하지 않는다. 데이터 버전은 `MapDataVersion=1`로 정의하고 내부 서버 handshake와 공개 필드 초기 snapshot에 넣는다. 버전이 다른 프로세스끼리는 입장을 거절한다.

T18부터 FieldOptions의 MapId=1·좌표=(1312,896) 제한을 제거하고 ServedMapIds와 MapCatalog 검증으로 대체한다. 기본 Spawn은 신규/복구 보정에만 사용하며 정상 입장은 저장 위치를 사용한다.

### 23.3 Field 고정 틱과 이동 판정

FieldLoop는 맵별 단일 소유 루프로 시작한다. 기본 tick은 50ms, snapshot 주기는 100ms다. 각 맵의 PlayerState는 해당 루프에서만 수정한다. HTTP Join/Leave·TCP 입력·DB 결과·NPC snapshot은 불변 명령으로 같은 맵 큐에 들어간다.

공개 메시지에 다음 타입을 추가한다. 모두 PacketBase를 상속하고 표의 속성 순서를 고정한다.

| ID | 이름 | 추가 속성 |
| --- | --- | --- |
| 1201 | `MoveInput` | `uint Sequence, sbyte DirectionX, sbyte DirectionY`다 |
| 1202 | `WorldSnapshot` | `int MapId, int MapDataVersion, long RouteEpoch, long ServerTick, PlayerSnapshot[] Players, NpcSnapshot[] Npcs`다 |
| 1203 | `MapChanged` | `int MapId, int MapDataVersion, long RouteEpoch, float SpawnX, float SpawnY`다 |

PlayerSnapshot의 순서는 `long CharacterId, string NickName, float X, float Y, byte Facing, uint LastProcessedInputSequence`다. NpcSnapshot은 `long NpcId, float X, float Y, byte Facing`다. ID·좌표·방향 외의 전투 필드를 미리 넣지 않는다.

네트워크 Facing은 `Down=0, Left=1, Right=2, Up=3`으로 명시한다. 클라이언트 렌더링 enum과 숫자가 같다고 가정하지 않고 변환 메서드로 연결한다. 이 범위 밖의 값은 손상 응답으로 처리한다.

이동 규칙은 다음과 같다.

1. 한 방향 성분은 -1/0/1만 받는다. 클라이언트 절대좌표·속도·deltaTime은 받지 않는다.
2. Sequence는 한 입장 수명 동안 1부터 증가한다. 중복·역순은 무시하고 uint 최대에 도달하면 새 입장을 요구한다. 암묵적 wrap 비교를 만들지 않는다.
3. Field는 해당 틱에 접수한 가장 최신 입력 하나만 사용한다. 많은 패킷을 보낸다고 여러 번 이동시키지 않는다.
4. 두 축을 동시에 누르면 방향 벡터를 정규화하여 대각선 속도 증가를 막는다.
5. 속도는 서버 상수 240px/s, dt는 서버 tick 0.05초다. 한 tick 이동은 최대 12px다.
6. 발 위치 기준 축 분리 충돌을 수행한다. 좌표의 타일 변환은 음수에서 0으로 잘리는 정수 캐스팅 대신 floor와 범위 검사를 사용한다.
7. 250ms 동안 새 입력이 없으면 방향을 0으로 간주한다. 연결이 반쯤 끊겨도 계속 걷지 않는다.
8. tick 지연 시 한 번에 큰 dt를 적용하지 않는다. 최대 4회 catch-up 후 뒤처짐을 로그에 남기고 시간 기준을 다시 맞춘다.
9. 입력 수신 제한은 세션당 초당 30개를 기본으로 하고 초과 패킷은 거절·반복 위반 시 종료한다. 제한 카운터도 세션/맵 소유 스레드에서 관리한다.
10. 잘못된 스냅샷·NaN 입력을 정상 위치로 보정하여 신뢰하지 않는다. 허용 입력 타입에 맞게 거절한다.

이번 동작 검증의 맵 정원은 플레이어 32명·NPC 16마리로 고정한다. 전체 맵 snapshot을 100ms마다 보내며 AOI나 대규모 MMO 처리량을 주장하지 않는다. 이 정원은 Gateway TCP 최대 접속 수와 별개다. 직렬화된 공개 프레임은 내부 envelope 여유를 위해 7000바이트 이하인지 검사한다. 설정된 이름 길이·엔티티 상한에서도 초과하면 초기 설정/등록을 거절하며 배열을 조용히 잘라 유저를 숨기지 않는다.

T18 완료는 장애물·경계·대각선·오래된 입력·입력 연타·틱 지연에 대한 서버 위치 검증이다.

### 23.4 Gateway↔Field 내부 TCP

FieldServer는 내부 HTTP 호스트와 함께 SuperSocketLite TCP 리스너를 실행한다. Gateway의 Field 연결은 FieldInstance별 지속 연결 하나를 사용한다. `GatewayServer/Field/FieldGameConnection.cs`, `FieldGameConnectionManager.cs`, `FieldRouteTable.cs`를 추가한다. 연결 읽기·직렬화 송신은 전용 네트워크 처리에서 수행하고 클라이언트 패킷 워커를 블로킹하지 않는다.

내부 네트워크 ID는 2001~2099를 사용한다. 8000 이상은 계속 프로세스 내부 큐 이벤트 전용이다. 클라이언트 공개 리스너는 2001~2099의 메시지를 등록하지 않고 위반 연결을 끊는다.

| ID | 메시지 | 필드 |
| --- | --- | --- |
| 2001 | `GatewayHello` | ProtocolVersion=1, MapDataVersion, GatewayInstanceId, WorldId, 내부 인증키다 |
| 2002 | `FieldHello` | Result, FieldInstanceId, WorldId, ServedMapIds다 |
| 2010 | `ForwardMoveInput` | SessionId, AdmissionId, RouteEpoch, MoveInput 데이터다 |
| 2011 | `ForwardClientPacket` | SessionId, AdmissionId, RouteEpoch, byte[] PublicPacket이다 |
| 2020 | `LinkPing` | 증가하는 long Sequence다 |
| 2021 | `LinkPong` | 받은 Sequence다 |

Hello를 연결 후 3초 내 완료해야 한다. Field는 키를 허용 Gateway 설정과 비교하고 같은 WorldId·프로토콜·맵 자료 버전인지 확인한다. 인증 전 ForwardMoveInput을 처리하지 않는다. Hello의 키는 프레임 덤프·로그에 남기지 않는다.

Gateway 라우트 값은 `SessionId → {AdmissionId, WorldId, MapId, FieldInstanceId, RouteEpoch}`다. Field 서버는 AdmissionId의 실제 등록과 해당 TCP 연결의 GatewayInstanceId를 함께 확인한다. public MoveInput에는 캐릭터 ID나 Field 주소를 넣지 않는다.

Field는 공개 응답 프레임을 먼저 직렬화한 뒤 PublicPacket에 넣는다. Gateway는 내부 메시지를 공개 소켓으로 그대로 보내지 않고 session/admission/epoch·허용 공개 ID·길이를 확인하여 PublicPacket만 전달한다. 외부 6바이트 프레임과 내부 envelope 모두 전체 길이 8192 제한을 검사한다.

LinkPing은 5초마다 보내고 10초 동안 유효 Pong이 없으면 링크 장애로 처리한다. 해당 Field에 속한 세션만 종료·정리한다. 다른 Field 세션은 유지한다. 링크 재연결은 1초 간격으로 시도할 수 있으나 옛 세션을 자동으로 재입장시키지 않는다. 프로세스 인스턴스 ID가 바뀌면 옛 route를 폐기한다.

T19 완료는 두 Gateway의 입력·응답이 올바른 세션으로 전달되고, 가짜 내부 ID·다른 AdmissionId·과거 RouteEpoch·끊긴 링크가 잘못 전달되지 않는 것이다.

### 23.5 클라이언트 온라인 이동과 주변 표시

T20에서 8.8절의 온라인 이동 비활성을 해제한다. 장비 변경은 계속 비활성이다.

1. GatewayClient에 MoveInput 송신과 WorldSnapshot/MapChanged 수신을 추가한다.
2. FieldScene은 키 입력이 바뀔 때와 키를 유지하는 동안 50ms마다 방향을 보낸다. 프레임 렌더링 횟수만큼 패킷을 보내지 않는다.
3. 자기 위치도 서버 snapshot을 기준으로 표시한다. 클라이언트 예측·되감기는 구현하지 않는다.
4. 수신 작업은 기존 이벤트 큐를 사용하고 화면 변경은 Update에서만 한다.
5. 같은 MapId·RouteEpoch에서 증가하는 ServerTick만 적용한다. 이전 맵 snapshot을 새 맵에 적용하지 않는다.
6. snapshot은 현재 맵 전체 목록이다. 새 ID는 표시 모델을 만들고 목록에서 빠진 ID는 제거한다. 따라서 별도의 등장·퇴장 패킷 없이 실제 등장·퇴장을 확인할 수 있다.
7. 이전/새 좌표 사이 표시 보간은 100ms 이내로 수행한다. 표시 보간값을 서버에 보내거나 실제 충돌 위치로 사용하지 않는다.
8. MapChanged 수신 시 기존 표시 목록·보간 상태·미처리 입력을 비우고 새 RouteEpoch로 전환한다.
9. 공개 필드 입장 초기 결과 이후 첫 snapshot을 2초 내 받지 못하면 오류로 종료한다. 서버가 ACK만 보내고 실제 필드 동작을 하지 않는 상태를 성공으로 방치하지 않는다.

T20 완료는 두 TestClient가 같은 맵에서 서로의 입장·이동·퇴장을 보고, 로컬 모드의 이동·장비·세이브가 유지되는 것이다.

## 24. T21 — 위치 기반 라우팅과 Field 인계

### 24.1 정적 담당 맵과 초기 라우팅

월드별 Gateway 설정에 `FieldRoutes[{MapId, FieldInstanceName, HttpBaseUrl, TcpHost, TcpPort}]`를 추가한다. MapId 중복·없는 맵·WorldId 혼용을 시작 시 거절한다. 런타임 FieldInstanceId는 hello 응답으로 확인한다.

첫 입장은 DBWorker 원본에서 확인한 MapId로 담당 Field를 고른다. `/EnterField`의 공개 Gateway 주소는 기존 MasterDB의 정적 설정을 유지한다. 여러 Gateway 검증은 테스트 harness에서 같은 월드의 두 승인된 Gateway 중 하나를 명시적으로 선택하여 수행한다. 자동 로드밸런서나 서비스 검색을 추가하지 않는다.

위치 기반 다음 Field 선택은 서버가 맵의 포털 사각형 진입을 판정하여 수행한다. 클라이언트가 원하는 Field 주소를 보내는 API는 만들지 않는다. Map1과 Map2를 각각 다른 Field 프로세스가 담당하게 하여 코드만 있고 실제 다른 서버로 이동하지 않는 구현을 방지한다.

### 24.2 인계 상태와 요청

추가 파일은 `FieldServer/World/FieldTransferCoordinator.cs`, `GatewayServer/Field/FieldTransferHandler.cs`, `SharedProtocol/FieldTransferDtos.cs`다. 인계 상태는 `Active → Freezing → Prepared → Committed → ActiveOnTarget`이며, 인계마다 TransferId GUID를 만든다. 캐릭터당 동시 인계는 하나다.

내부 HTTP API는 target prepare/cancel/activate와 source transfer 결과를 담당한다. 요청에는 TransferId·WorldId·CharacterId·AccountId·GatewayInstanceId·SessionId·AdmissionId·기존 OwnerId/Epoch·대상 MapId·목적 위치·새 OwnerId가 들어간다. 필드 간 임의 사용자 이동을 허용하지 않고 인증된 Gateway의 현재 route와 source 정보를 확인한다.

### 24.3 정상 인계 순서

1. source Field가 서버 위치의 포털 진입을 확인한다.
2. source는 입력 적용을 멈추고 마지막 상태 revision을 고정한다.
3. Gateway가 설정에서 target Field를 찾아 동일 TransferId로 prepare를 요청한다.
4. target은 정원·맵·spawn·자료 버전을 확인하고 10초짜리 준비 예약만 만든다. 아직 플레이어를 시뮬레이션하지 않는다.
5. source가 DBWorker runtime/transfer를 호출한다. 같은 트랜잭션에서 마지막 상태를 저장하고 목표 MapId/위치, 새 OwnerId, 증가 OwnerEpoch를 확정한다.
6. timeout이면 같은 RequestId/TransferId로 operation result를 확인한다. 결과를 모르는 동안 source를 재개하지 않는다.
7. commit을 확인하면 target이 새 owner/epoch로 원본을 load하고 Active로 등록한다.
8. Gateway가 target 활성 ACK를 확인한 뒤 route를 바꾸고 RouteEpoch를 1 증가시킨다.
9. 클라이언트에 MapChanged와 새 맵 snapshot을 전송한다.
10. source는 옛 플레이어를 제거한다. source의 뒤늦은 save/release는 DB epoch 조건 때문에 새 owner에 영향을 주지 않는다.

계정 접속 임대는 같은 Gateway/Admission 수명으로 유지한다. Field 이동마다 새 HTTP 로그인 ticket을 만들지 않는다. DB writer의 OwnerId와 RouteEpoch는 Field 이동에 따라 바뀐다.

### 24.4 실패 복구

- prepare 거절·DB transfer 이전 실패이면 target 예약을 취소하고 source writer가 여전히 유효한지 확인한 뒤 source를 재개한다.
- DB commit 결과가 불명확하면 저장 결과를 조회하며 이동을 멈춘다. 임의로 source·target 양쪽을 Active로 만들지 않는다.
- DB transfer commit 후 target이 죽으면 source writer는 이미 무효다. source를 재개하지 않고 클라이언트를 종료한다. 재입장 시 DB에 확정된 target MapId를 사용하며 새 writer 확보는 기존 임대 해제·만료 후 수행한다.
- prepare만 한 target은 10초 뒤 예약을 지우며 DB 상태를 변경하지 않는다.
- 인계 중 client EOF는 TransferId 결과를 확인하여 현재 DB owner만 정리한다. 불명확하면 임대 만료에 맡기고 성공 퇴장으로 표시하지 않는다.

T21 완료는 다른 Field 프로세스로 실제 이동하고, prepare/commit/activate 각 단계 실패에서 동시에 두 Field가 같은 캐릭터를 움직이지 않는 상태다.

## 25. T22~T24 — NPCServer와 상태 동기화

### 25.1 DBWorker NPC API

NPCServer는 월드별 하나의 실행 프로세스다. 동일 월드에 두 프로세스가 잘못 실행되는 상황은 NpcWorldLease의 owner/epoch로 막는다. 임대는 DB writer와 같은 20초·5초 갱신·10초 확인 중단 정책을 사용한다.

| 경로 | 동작 |
| --- | --- |
| `/internal/npcs/acquire` | NpcWorldLease 행의 owner/epoch를 원자적으로 확보한다 |
| `/internal/npcs/renew` | 현재 owner/epoch의 미만료 임대를 갱신한다 |
| `/internal/npcs/load` | 설정 월드의 Enabled NpcSpawn과 NpcState를 연결하여 반환한다 |
| `/internal/npcs/save` | RequestId·owner/epoch와 NPC별 ExpectedVersion을 확인하여 상태 batch를 저장한다 |
| `/internal/npcs/release` | 현재 owner/epoch인 경우만 임대를 해제한다 |

상태 batch는 최대 16개씩 나누고 한 batch는 전체 성공 또는 전체 rollback이다. version 충돌 항목을 무시하고 일부 성공으로 반환하지 않는다. T13의 OperationReceipt를 사용하여 같은 batch 재전송이 버전을 두 번 증가시키지 않게 한다.

NpcState가 없는 신규 spawn은 spawn 좌표·PatrolTarget=1·StateVersion=0으로 같은 생성/초기화 transaction에서 만든다. NPC 서버가 임의 NpcId를 생성하지 않는다. spawn·patrol 좌표가 없는 맵·막힌 타일이면 해당 fixture를 오류로 처리하고 시작을 실패시킨다.

T22 완료는 상태 조회·batch 저장·동시 NPC 프로세스 owner 경쟁·옛 epoch 저장 거절을 검증한 상태다.

### 25.2 NPCServer 파일과 최소 동작

`NPCServer/NPCServer.csproj`는 .NET 10 Generic Host 실행 프로젝트다. SharedProtocol과 SharedWorld를 참조하며 GameDB 연결 패키지는 넣지 않는다.

| 파일 | 책임 |
| --- | --- |
| `Program.cs` | 설정·DI·NPC 루프·HTTP 워커·종료를 등록한다 |
| `NpcOptions.cs` | WorldId, DBWorker URL/키, 맵별 Field URL/키, tick·갱신 주기를 둔다 |
| `Simulation/NpcWorld.cs` | NPC 상태 사전을 단일 루프에서 소유한다 |
| `Simulation/NpcState.cs` | NpcId·맵·좌표·순찰 목표·DB 버전·dirty를 보관한다 |
| `Simulation/NpcLoop.cs` | 100ms 고정 틱으로 순찰 상태를 진행한다 |
| `Infrastructure/DbWorkerClient.cs` | owner·load·save·release를 수행한다 |
| `Infrastructure/NpcOperationProcessor.cs` | 외부 HTTP와 결과 큐를 루프에서 분리한다 |
| `Networking/FieldNpcClient.cs` | 맵별 NPC snapshot을 담당 Field에 전달한다 |
| `README.md` | 실제 동작·실행·설정·복구 제약을 설명한다 |

순찰은 spawn과 patrol 두 점 사이 왕복만 구현한다. 속도는 NpcSpawn.MoveSpeed이며 fixture는 64px/s를 사용한다. 한 tick에서 목표까지 남은 거리보다 많이 이동하지 않고 도착하면 목표를 바꾼다. SharedWorld 충돌에 막히면 정지한다. 길찾기·전투·어그로를 미리 구현하지 않는다.

NpcLoop는 100ms 틱, Field snapshot은 200ms, dirty 저장은 5초마다 수행한다. DB 저장과 Field 전송은 루프 밖에서 실행한다. writer 갱신 확인이 끊기면 순찰·snapshot 송신을 멈추고 종료를 시작한다. 정상 종료는 최종 저장 ACK 후 writer를 release한다.

T23 완료는 실제 NPC 프로세스가 DBWorker에서 상태를 읽고 순찰하며, 정상 재시작 후 저장 위치·목표에서 복구하는 것이다. 로그 한 줄만 출력하는 빈 서버는 완료가 아니다.

### 25.3 Field 동기화와 클라이언트 표시

> **이 절은 과거 설계다.** 로드맵 G05(2026-09-09 완료)에서 활성 맵의 NPC 권위가 FieldServer로 옮겨지면서 여기 적힌 snapshot 전송 경로는 제거되었다. 현재 구조는 [전투와 성장 시스템](combat-system.md) 3절을 본다.

Field에 `POST /internal/npcs/snapshot`을 추가한다. NPC 역할의 키만 허용한다. 요청은 `WorldId, MapId, NpcInstanceId, OwnerEpoch, Sequence, NpcSnapshot[]`다. 요청당 해당 맵 전체 NPC 최대 16개를 담는다.

1. NPCServer가 해당 MapId 담당 Field로만 snapshot을 보낸다. 월드가 다른 라우트는 시작 시 거절한다.
2. Field HTTP 핸들러는 DTO 검증 후 해당 맵 루프 큐에 넣고 접수 결과를 반환한다. HTTP 스레드가 맵 상태를 수정하지 않는다.
3. Field는 마지막 `(OwnerEpoch, Sequence)`보다 새로운 snapshot만 적용한다. epoch가 낮으면 거절하고, 같은 epoch의 중복·역순은 무시한다.
4. 더 높은 epoch를 처음 받으면 DBWorker의 현재 NPC owner 조회로 유효한 epoch·instance인지 비동기로 확인한 후 전환한다. 인증키만 있다고 임의 큰 epoch로 영구 덮어쓰게 하지 않는다. 이를 위해 `/internal/npcs/owner` 읽기 API를 Field에 허용한다.
5. 유효한 전체 snapshot에서 빠진 NPC는 제거한다. NPC는 Field에서 별도로 이동시키지 않는다.
6. 1초 동안 새 snapshot이 없으면 해당 맵의 NPC 표시 상태를 제거한다. 오래된 NPC가 계속 움직이는 것처럼 표시하지 않는다.
7. 다음 1202 WorldSnapshot에 NPC 배열을 포함하여 Gateway를 거쳐 TestClient에 전달한다.
8. TestClient는 NPC용 기본 도형과 ID 라벨로 표시한다. 신규 이미지 생성·복잡한 아트 제작을 서버 구현의 선행 조건으로 만들지 않는다.

T24 완료는 NPC 실제 이동·프로세스 중지 후 표시 제거·재시작 epoch 전환·옛 snapshot 거절·다른 월드 격리를 두 클라이언트에서 확인하는 것이다.

## 26. T25 — 최종 서버 구성과 월드 격리

### 26.1 서버별 기본 포트와 설정

다음은 로컬 fixture의 예시다. 이미 사용 중인 포트를 강제로 비우지 말고 사용 가능한 값으로 일관되게 조정한다.

| 프로세스 | 예시 포트 | 필수 설정 |
| --- | --- | --- |
| LoginServer 공용 | HTTP 11500이다 | AccountDB·MasterDB 월드 정보·Token Redis·CharacterInfo URL이다 |
| CharacterInfoServer 공용 | HTTP 11700이다 | Character Redis·월드별 DBWorker 라우트다 |
| DBWorker 월드 1 | HTTP 11801이다 | WorldId=1·GameDB1·MasterDB다 |
| DBWorker 월드 2 | HTTP 11802이다 | WorldId=2·GameDB2·MasterDB다 |
| Gateway 월드 1 A/B | TCP 32451/32452다 | WorldId=1·Token Redis·같은 월드 Field 라우트다 |
| Gateway 월드 2 | TCP 32551이다 | WorldId=2·Token Redis·월드 2 Field 라우트다 |
| Field 월드 1 Map1 | HTTP 11601, TCP 33451이다 | WorldId=1·ServedMapIds=[1]·DBWorker1이다 |
| Field 월드 1 Map2 | HTTP 11602, TCP 33452다 | WorldId=1·ServedMapIds=[2]·DBWorker1이다 |
| Field 월드 2 Map1 | HTTP 12601, TCP 33551이다 | WorldId=2·ServedMapIds=[1]·DBWorker2다 |
| NPC 월드 1 | 리스너 없이 outbound만 사용한다 | WorldId=1·DBWorker1·Field1/2 라우트다 |
| NPC 월드 2 | 리스너 없이 outbound만 사용한다 | WorldId=2·DBWorker2·월드 2 Field 라우트다 |

서버 종류는 6종이지만 검증용 프로세스 수는 더 많다. 6개 프로세스만 세고 다중 Field·다중 Gateway 지원을 완료했다고 판단하지 않는다. 월드 2에서 Map2를 테스트하지 않을 때도 맵 이동 fixture가 미등록 경로로 향하지 않도록 그 월드의 포털 허용 목록을 명시한다.

### 26.2 설정 검증과 접근 제어

공유 서비스 식별 설정은 `ServiceId, Role, WorldId, InstanceName`으로 구성한다. 프로세스 실행마다 InstanceId를 생성하며 InstanceName은 설정 라우트의 안정적인 이름이다. 운영 자격 증명 값을 문서나 fixture에 넣지 않는다.

내부 HTTP·Field TCP는 기본 loopback 바인딩이며, 승인된 로컬 테스트 환경에서만 실행한다. 여러 머신 배치는 내부망 바인딩·TLS/인증·포트 접근 규칙을 실제 환경에 맞게 별도 검토해야 한다. 이번 기능 테스트를 인터넷 공개 배포 승인으로 해석하지 않는다.

시작 검증 항목은 WorldId 양수, 라우트 중복 없음, 담당 맵 존재, 같은 월드의 DBWorker, API 호출자 권한, 내부 키 존재, DB/Redis 연결 설정 분리, 임대 확인 제한이 임대 자체보다 짧음이다. 잘못된 설정은 첫 로그인 때 발견하지 않고 시작 실패로 기록한다.

정상 로그에는 RequestId·AdmissionId·TransferId·WorldId·CharacterId·InstanceId·결과 코드·경과시간을 사용한다. 토큰·내부 키·비밀번호·전체 Redis 인증 객체를 기록하지 않는다. 성능 로그는 현재 큐 길이·거절 수·활성 사용자·DB pending·NPC 수를 프로세스 단위로 제공한다. 외부 모니터링 서버를 새로 만드는 Task는 없다.

T25 완료는 월드1의 Field 중지 또는 월드1 DBWorker 실패가 월드2 정상 사용자까지 일괄 종료하지 않으며, 다른 WorldId 입력이 다른 DB/Field로 전달되지 않는 것이다.

## 27. T26~T28 — 전체 서버 검증과 완료 기준

### 27.1 추가 실패·동시성 시나리오

14절의 검증은 중간 구현에 대한 것이다. 최종 검증에서는 U09의 이동 비활성 기대를 온라인 이동 성공으로 바꾸고, U10의 재로그인 전용 기대를 정상 퇴장 후 HTTP 세션 재사용으로 바꾼다. 고정 위치·단일 월드만 확인하는 테스트로 대체하지 않는다.

| ID | 시나리오 | 최종 기대 결과 |
| --- | --- | --- |
| S01 | Login의 GameDB 권한을 제거하고 캐릭터 CRUD를 수행한다 | CharacterInfo·DBWorker를 거쳐 정상 처리한다 |
| S02 | Character Redis를 중지한다 | 원본 조회가 가능하며 변경 성공을 캐시 실패로 뒤집지 않는다 |
| S03 | 느린 캐시 miss 조회와 캐릭터 삭제를 경쟁시킨다 | 이전 generation 결과가 새 캐시로 재등록되지 않는다 |
| S04 | 두 Gateway가 같은 ticket을 동시에 소비한다 | 하나만 성공하고 다른 계정/세션 임대를 덮어쓰지 않는다 |
| S05 | writer 교체 뒤 옛 Field가 save/release한다 | 새 epoch 상태를 변경하지 않는다 |
| S06 | DB commit 직후 HTTP 응답을 끊고 같은 save를 재전송한다 | 변경/버전 증가가 한 번이고 원래 결과를 반환한다 |
| S07 | 같은 RequestId에 다른 payload를 보낸다 | 명시적 충돌이며 두 번째 변경을 실행하지 않는다 |
| S08 | 벽·맵 밖·대각선·입력 폭주를 재현한다 | 서버 속도·충돌·최신 입력 규칙을 지킨다 |
| S09 | 두 클라이언트가 각각 다른 Gateway로 같은 Field에 입장한다 | 서로의 이동·퇴장을 보고 세션이 섞이지 않는다 |
| S10 | Map1→Map2로 이동한 뒤 저장·퇴장·재입장한다 | 다른 Field가 담당하고 저장된 Map2 위치를 복구한다 |
| S11 | Field transfer prepare/commit/activate 단계마다 장애를 넣는다 | 단일 writer를 유지하고 불명확한 commit에서 source를 재개하지 않는다 |
| S12 | NPC 서버 두 개를 같은 월드로 실행한다 | 하나만 owner를 확보하고 중복 순찰·저장이 없다 |
| S13 | NPC를 이동·저장한 뒤 재시작한다 | 저장 위치·목표를 복구하고 새 epoch snapshot만 표시한다 |
| S14 | NPC snapshot을 중단하거나 역순으로 보낸다 | 1초 만료·시퀀스 거절 규칙을 지킨다 |
| S15 | 월드1 캐릭터와 같은 숫자 ID를 월드2에 만든다 | 캐시·DB·라우트·NPC가 월드별로 격리된다 |
| S16 | DBWorker가 writer 갱신 시간 동안 응답하지 않는다 | Field/NPC가 변경을 중단하고 성공 저장을 거짓 보고하지 않는다 |
| S17 | 한 Field 게임 TCP 링크만 끊는다 | 해당 Field 세션만 종료되고 다른 Field/월드는 유지된다 |
| S18 | queue 한도를 넘기는 입력을 보낸다 | 메모리 무한 증가·packet worker의 외부 I/O 대기가 없다 |
| S19 | 정상 종료와 강제 종료를 각각 수행한다 | 정상 종료는 최종 ACK를 확인하고 강제 종료는 마지막 ACK 상태와 임대 만료로 복구한다 |
| S20 | 모든 서버를 끄고 ClientOnly=true로 실행한다 | 기존 로컬 모드·세이브·IME·장비가 정상이다 |

T26에서는 결과를 재현 가능한 개발 harness로 남긴다. 환경 장애를 운영 프로세스나 기존 사용자 DB에 주입하지 않는다. 32명/맵 제한 안에서 기본 부하와 큐 거절을 확인하며 목표 수천 동접 성능을 검증했다고 표현하지 않는다.

### 27.2 전체 빌드·로컬 실행 도구

추가할 도구는 `tools/local/Start-Servers.ps1`, `Stop-Servers.ps1`, `Run-Checks.ps1`와 비밀값 없는 설정 예시다. CI workflow·pipeline 파일을 만들지 않는다. Start는 이번 실행에서 시작한 PID만 기록하고 Stop은 그 PID와 실행 파일 경로를 확인하여 종료한다. `dotnet`이나 포트 소유 프로세스 전체를 일괄 종료하지 않는다. 백그라운드 프로세스는 Hidden으로 실행한다.

최종 로컬 빌드 대상은 다음과 같다.

```powershell
dotnet build SharedProtocol/SharedProtocol.csproj
dotnet build SharedWorld/SharedWorld.csproj
dotnet build SharedPersistence/SharedPersistence.csproj
dotnet build LoginServer/LoginServer.csproj
dotnet build CharacterInfoServer/CharacterInfoServer.csproj
dotnet build DBWorkerServer/DBWorkerServer.csproj
dotnet build GatewayServer/GatewayServer.csproj
dotnet build FieldServer/FieldServer.csproj
dotnet build NPCServer/NPCServer.csproj
dotnet build TestClient/TestClient.csproj
dotnet run --project tests/ImplementationChecks/ImplementationChecks.csproj
```

개발 실행 순서는 SQLite 파일/마스터 초기화와 개발 Redis 준비 → DBWorker 각 월드 → CharacterInfo → Field 각 맵 → NPC 각 월드 → Gateway 각 인스턴스 → Login → TestClient다. MySQL·PostgreSQL 검증에서는 첫 관계형 DB 준비 단계만 해당 엔진으로 바꾼다. 실제 실행 주소·프로세스 ID·종료 결과를 `docs/usage.md`에 재현 가능한 형태로 기록한다. DB 초기화는 Start-Servers의 자동 부수효과로 실행하지 않는다.

### 27.3 6종 서버 종단 완료 시나리오

1. 새 테스트 계정을 만들고 LoginServer에서 인증한다.
2. CharacterInfo 캐시 miss와 DBWorker 원본 조회로 캐릭터 목록을 받는다.
3. 캐릭터 생성·삭제·재조회가 원본과 캐시 양쪽에서 일치하는지 확인한다.
4. 새 ticket으로 Gateway에 접속하고 Field가 DB writer와 저장 위치를 로딩한 뒤 입장 성공을 받는다.
5. 다른 Gateway의 두 번째 계정으로 같은 맵에 들어가 서로의 서버 권위 이동을 확인한다.
6. NPCServer가 순찰시키는 NPC를 두 클라이언트에서 확인한다.
7. 포털 위치에 도달하여 다른 Field 프로세스로 이동한다.
8. 최종 저장 ACK 후 정상 퇴장하고, HTTP 인증을 유지하여 재입장한다.
9. 캐릭터와 NPC의 정상 재시작 복구, 강제 종료 후 마지막 ACK 복구를 구분하여 확인한다.
10. 월드2에서 같은 흐름의 기본 입장·이동·NPC를 실행하고 월드1 장애와 격리되는지 확인한다.

SQLite 개발 종단 검증은 외부 MySQL·PostgreSQL이 없어도 실행한다. Redis 등 필수 의존성이 없거나 DB03의 운영 DB 검증이 남았다면 전체 T27은 미완료이며 실행한 provider별 결과를 구분한다. mock으로 각 서버의 HTTP가 200을 반환하는 것만으로 종단 완료 처리하지 않는다.

### 27.4 Task 체크와 최종 보고

검증 기록에는 T01~T28과 DB01~DB03별 제목을 만들고 변경 파일, 실제 실행 명령, provider, 정상·실패 결과, KST 시각, 남은 제약을 남긴다. 완료 Task는 문서 상단과 하위 체크리스트를 같은 세션에서 함께 갱신한다. 미완료 Task는 이유와 다음 작업을 남기되 체크하지 않는다.

T28은 T01~T27과 DB01~DB03의 30개 선행 Task가 모두 실제 완료된 후에만 체크한다. 최종 보고는 서버 6종의 역할별 구현, SQLite 개발과 MySQL·PostgreSQL 검증, 추가 라이브러리·Redis 연결, 실제 빌드/검증, 계속 제외한 기능을 구분한다. 문서가 준비된 상태와 프로그램이 구현된 상태를 혼동하지 않는다.

## 28. 다음 세션에 복사할 전체 작업 지시문

```text
루트 AGENTS.md와 docs/implementation-plan.md를 읽는다.
상단 T01~T28과 DB01~DB03의 31개 Task를 전체 진행률의 기준으로 사용한다.
목표는 README의 6종 서버인 LoginServer, GatewayServer, FieldServer,
CharacterInfoServer, DBWorkerServer, NPCServer와 필수 연동의 구현이다.
개발은 SQLite, 운영 선택은 MySQL 또는 PostgreSQL이다.
19.4~19.10절에 따라 DB 연결과 방언·트랜잭션 차이를 DI로 분리한다.
AccountDB·MasterDB·월드별 GameDB 모두 교체 대상이며 Redis는 별도로 필요하다.

T01→DB01→DB02 초기화→T02~T26→DB03→T27→T28 순서로 구현한다.
DB02는 T11·T13·T22에서 추가되는 전체 스키마까지 갱신한 뒤 체크한다.
MySQL 전용 저장소를 먼저 완성하고 나중에 SQLite를 붙이는 순서로 진행하지 않는다.
4~16절과 A/B 단계는 최소 연결을 위한 중간 단계다.
19~27절의 원본 DB 분리, 캐시, 토큰 수명, 서버 이동, Field 인계,
NPC 순찰·저장·동기화, 다중 인스턴스 검증까지 완료해야 전체 완료다.
상충하는 중간 단계 정책은 18절의 전환 표와 최종 Task 명세를 따른다.

Task의 구현·필수 검증·검증 기록이 끝나면 즉시 상단 [ ]를 [x]로 바꾼다.
완료 KST 시각과 implementation-verification.md의 해당 T번호를 남긴다.
기존 코드가 있거나 문서만 작성됐다는 이유로 완료 체크하지 않는다.
외부 환경 부재로 필수 검증을 못 하면 미체크로 두고 다음 조치를 기록한다.

ClientOnly=true의 기존 기능과 공개 로그인 규격을 보존한다.
GameDB 직접 접근은 최종적으로 DBWorker만 수행한다.
권한·세계·세션·writer epoch를 검증하고 이전 세션의 늦은 결과를 거절한다.
실제 기존 DDL은 확인하고 새 스키마는 명시적 증분 작업으로 추가한다.
전투·경제·장비 편집·운영 규모 성능을 임의로 범위에 추가하지 않는다.

CI는 생성·수정·실행·진단하지 않는다.
각 단계의 빌드와 로컬 검증을 기록한다.
작업 종료 시 실제 시스템 KST 시각으로 working_log.md 상단을 갱신한다.
SQLite 통과로 MySQL·PostgreSQL의 동시성·트랜잭션 검증을 대신하지 않는다.
DB 선택 변경과 기존 데이터 이전은 별도 작업으로 구분한다.
T01~T27과 DB01~DB03의 실제 완료를 확인한 뒤 T28을 체크한다.
```

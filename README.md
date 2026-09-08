# C# MMORPG
`.NET 10`과 C#으로 구현하는 다중 서버형 MMORPG 예제 프로젝트다. 로그인부터 월드 입장, 서버 권위 이동, 맵 전이, NPC 동기화, 온라인 장비 변경까지 실제 서버와 데이터베이스를 연결해 검증한다.

## 현재 구현된 기능

### 계정과 접속

- 계정 생성과 로그인, Redis 기반 인증 세션을 제공한다.
- 월드 목록을 조회하고 월드별 캐릭터 데이터를 격리한다.
- 일회용 `enterFieldToken`을 발급하고 여러 Gateway가 동시에 소비해도 하나만 성공하게 처리한다.
- 중복 입장 방지, 인증 시간 제한, 정상 퇴장과 서버 측 세션 정리를 지원한다.

### 캐릭터와 장비

- 캐릭터 목록·생성·삭제와 서버 검증 기본 외형을 제공한다.
- 남성·여성 체형과 전사·마법사·궁수 직업을 안정적인 서버 코드로 저장하고 전 구간에 전달한다.
- 신규 캐릭터에게 모자·상의·하의·방패·무기별 테스트 장비 15종과 직업별 기본 장비를 지급한다.
- 서버 인벤토리 조회, 장착·해제, 아이템 소유권·슬롯·레벨·version 검증을 지원한다.
- 장비 명령은 `CommandId`로 멱등 처리하며, 재접속 뒤에도 저장된 장비와 외형을 복원한다.
- 같은 맵의 다른 클라이언트에 변경된 캐릭터 외형을 즉시 전파한다.

### 월드와 NPC

- Gateway가 현재 `MapId`와 route epoch에 따라 담당 FieldServer로 패킷을 전달한다.
- FieldServer가 50ms 고정 틱에서 입력 순서·빈도, 이동 속도, 대각선 이동과 충돌을 검증한다.
- Map 1과 Map 2 사이의 prepare·commit·cancel·activate 전이와 위치 저장·재입장을 지원한다.
- NPCServer가 월드 owner lease를 획득해 NPC 순찰 위치를 계산하고 Field snapshot으로 동기화한다.

### 데이터와 안정성

- 개발 기본 DB는 SQLite이며 MySQL 8과 PostgreSQL에도 동일한 관계형 스키마와 계약을 제공한다.
- CharacterInfoServer가 월드별 DBWorker를 원본으로 사용하고 Redis 캐시를 관리한다.
- 캐릭터 runtime은 owner·epoch·lease와 낙관적 version으로 단일 writer를 보장한다.
- 캐릭터 생성·삭제·runtime 저장·장비 변경에는 트랜잭션, 재시도와 멱등 영수증을 적용하고 NPC 상태는 version 기반 batch 트랜잭션으로 저장한다.
- 기존 SQLite Game 스키마를 체형·직업·다섯 장비 슬롯이 있는 버전으로 전진 migration한다.

### TestClient와 자동 검증

- MonoGame TestClient에서 계정·월드·캐릭터 선택, 체형·직업 생성, 필드 이동과 온라인 장비 UI를 실행할 수 있다.
- 캐릭터별 체형·직업·장비 레이어를 렌더링하고 원격 사용자의 외형 변경을 반영한다.
- 서버 없이 다섯 장비 슬롯의 그래픽과 로컬 저장·복원을 확인하는 ClientOnly 모드를 제공한다.
- SQLite·MySQL·PostgreSQL 공통 DB 계약 검사와 13개 로컬 프로세스 종단 검사를 제공한다.

## 현재 범위의 경계

기본 공격·피해·사망·부활과 경험치·보상은 아직 구현되지 않았다. 관심 영역 기반 delta 동기화, 짧은 단절의 세션 재개, 채팅·파티·길드, 공개 서비스용 TLS·비밀번호 해시 강화·관측·배포 절차도 후속 범위다.

## 기술 스택

- .NET 10, C#, ASP.NET Core Web API다.
- 공개 게임 TCP는 SuperSocketLite와 MemoryPack 프로토콜을 사용한다.
- Redis는 인증 토큰과 캐릭터 캐시에 사용한다.
- SQLite를 로컬 개발에 사용하며 MySQL 8·PostgreSQL 공통 계약을 검증한다.

## 문서

- 설치, 실행, TestClient, Login API와 로컬 검증은 [프로젝트 사용 안내](docs/usage.md)를 따른다.
- 서버 구성, 데이터 소유권과 주요 요청 흐름은 [서버 아키텍처](docs/architecture.md)에서 확인한다.
- 서버별 상세 설정은 각 프로젝트 README, 구현 검증 근거는 [작업 로그](working_log.md)에서 확인한다.

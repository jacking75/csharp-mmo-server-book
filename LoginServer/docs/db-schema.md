# LoginServer DB 스키마

LoginServer가 사용하는 데이터베이스 스키마 문서.

> 스키마의 원본은 `database/migrations/{sqlite,mysql,postgresql}/{account,game,master,log}`의 마이그레이션이다.
> 이 문서는 LoginServer 흐름(계정·캐릭터·월드)에 관련된 테이블만 요약한 것이며, 타입은 MySQL 기준이다.
> 서로 다르면 마이그레이션이 맞다. 마이그레이션 적용 절차는 [운영 런북](../../docs/operations-runbook.md)을 본다.

전체 테이블은 다음과 같다. 이 문서는 굵게 표시한 것만 다룬다.

| DB | 테이블 |
| --- | --- |
| Account | **Account**, AccountSanction |
| Game(월드별) | **Character**, **CharacterItem**, **CharacterEquipment**, **CharacterLook**, CharacterRuntime, CharacterSkill, CharacterQuest, Friend, Guild, GuildMember, Mail, OperationReceipt, NpcSpawn, NpcState, NpcMapLease |
| Master | **World**, **CharacterInfo**, **CharacterBasicLook**, **Level**, **Item**, **ItemType**, Skill, ClassStat, LevelExp, NpcType, NpcDrop, Quest |
| Log | GameEvent, OpsAuditLog, AnomalyReport |

## 데이터베이스 구성

| DB | 역할 | 연결 설정 |
| --- | --- | --- |
| **AccountDB** | 계정/인증 정보 | `RelationalDatabase:Connections:Account` |
| **GameDB** (월드별) | 캐릭터/아이템/외형 데이터. 월드마다 별도 DB | DBWorker는 자기 월드의 `RelationalDatabase:Connections:Game`, 마이그레이션·수입 도구는 `GameWorld{WorldId}` 논리 이름 |
| **MasterDB** | 정적 기준 데이터. 서버 시작 시 1회 적재 | `RelationalDatabase:Connections:Master` |

LoginServer는 AccountDB, MasterDB, LogDB만 직접 연다(LogDB는 운영 API가 이상 신고·게임 로그를 조회하고 `OpsAuditLog`를 쓰는 데 쓴다). GameDB는 CharacterInfoServer → 월드별 DBWorker를 거쳐서만 접근한다. Provider는 `RelationalDatabase:Provider`에서 프로세스 전체에 하나만 선택한다.

---

## AccountDB

### Account
계정 자격 증명. 비밀번호는 솔트와 함께 PBKDF2-SHA256(600,000회, OWASP Password Storage Cheat Sheet 권고)으로 해시해 저장한다. 해시 방식은 행마다 기록하므로 정책을 올려도 기존 계정이 로그인할 수 있고, 옛 방식(`sha256`)이거나 반복 횟수가 현재 정책보다 적은 계정(버전 2, 210,000회)은 로그인에 성공할 때 현재 정책으로 다시 저장된다. 확인은 행의 `HashParams`에 적힌 반복 횟수로 한다.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `AccountId` | BIGINT | PK, AUTO_INCREMENT | 계정 고유 ID |
| `Email` | VARCHAR(50) | UNIQUE | 로그인 이메일 (요청 최대 50자) |
| `SaltValue` | CHAR(64) | | 비밀번호 솔트 (64자 랜덤 문자열) |
| `HashedPassword` | CHAR(64) | | 해시의 16진 문자열 (64자) |
| `HashAlgorithm` | VARCHAR(32) | | `pbkdf2-sha256` 또는 옛 방식 `sha256` |
| `HashParams` | VARCHAR(64) | | 예: `iterations=600000`. 이 행을 확인할 때 쓰는 반복 횟수 |
| `HashVersion` | INT | | 해시 정책의 세대 |

- 제재(정지) 정보는 `AccountSanction`(계정당 1행)에 있다.
- 관련 코드: `LoginServer/Domain/Security.cs`, `LoginServer/Infrastructure/Database`의 계정 저장소

---

## GameDB (월드별)

### Character
캐릭터 기본 정보. 삭제는 소프트 삭제(`IsDelete`)로 처리.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `CharacterId` | BIGINT | PK, AUTO_INCREMENT | 캐릭터 고유 ID |
| `AccountId` | BIGINT | FK → AccountDB.Account | 소유 계정 (논리적 cross-DB 참조) |
| `Nickname` | VARCHAR(8) | UNIQUE | 닉네임 (요청 최대 8자) |
| `BodyType` | SMALLINT/TINYINT | | 체형 코드, 0=남성·1=여성 |
| `ClassCode` | SMALLINT/TINYINT | | 직업 코드, 0=전사·1=마법사·2=궁수 |
| `Exp` | INT | | 경험치 |
| `Level` | INT | | 레벨 |
| `Hp` | INT | | 체력 |
| `Mp` | INT | | 마나 |
| `LocationX` | INT | | 위치 X |
| `LocationY` | INT | | 위치 Y |
| `Gold` | BIGINT | | 보유 골드 |
| `ChannelNum` | INT | | 필드 입장 채널 번호 |
| `IsStatus` | TINYINT | | 캐릭터 상태 플래그 (목록 조회 시 `NOT IsStatus = 1`) |
| `IsDelete` | TINYINT(1) | | 소프트 삭제 플래그 (기본 0) |

- 관련 코드: `DBWorkerServer/CharacterRepository.cs`

### CharacterItem
캐릭터 보유 아이템. 캐릭터 생성 시 기본 외형 코드와 시작 장비가 같은 트랜잭션에서 INSERT 된다.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `CharacterItemId` | BIGINT | PK, AUTO_INCREMENT | 아이템 인스턴스 ID |
| `CharacterId` | BIGINT | FK → Character | 소유 캐릭터 |
| `Code` | INT | | 아이템 코드 (MasterDB.Item.Code 참조) |
| `Status` | INT | | 아이템 상태 (`ItemStatus` enum; 삭제 시 `ItemDelete`) |
| `EnhanceLevel` | INT | | 강화 단계 (기본 0) |
| `Quantity` | INT | | 스택 수량 (기본 1) |

- 관련 코드: `DBWorkerServer/CharacterRepository.cs`

### CharacterEquipment

캐릭터의 슬롯별 현재 장착 상태다. 슬롯은 7개이며 migration이 기존 캐릭터의 슬롯을 미착용 상태로 채운다.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `CharacterId` | BIGINT | PK, FK → Character | 대상 캐릭터 |
| `Slot` | TINYINT | PK | 0=모자, 1=상의, 2=하의, 3=방패, 4=무기, 5=장신구, 6=보석 |
| `CharacterItemId` | BIGINT | UNIQUE, FK → CharacterItem, NULL 허용 | 착용 아이템 인스턴스, NULL은 미착용 |
| `Version` | BIGINT | | 슬롯별 낙관적 동시성 버전 |

- 세 provider의 `game/0002_online_character_equipment.sql`이 `BodyType`, `ClassCode`, 이 테이블을 추가하고 `0003_item_enhance_and_new_slots.sql`이 슬롯을 7개로 늘린다.
- 장비 변경은 활성 Field writer의 소유권·epoch·lease와 아이템 소유자·상태·슬롯·레벨·version을 한 트랜잭션에서 검증한다.

### CharacterLook
캐릭터 커스텀 외형. `IsDelete`로 소프트 삭제.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `CharacterId` | BIGINT | PK, FK → Character | 대상 캐릭터 (캐릭터당 1행) |
| `Eye` | INT | | 눈 |
| `HairStyle` | INT | | 헤어스타일 |
| `Mustache` | INT | | 수염 |
| `Cloak` | INT | | 망토 |
| `Pants` | INT | | 바지 |
| `Dress` | INT | | 드레스 |
| `Armor` | INT | | 갑옷 |
| `Helmet` | INT | | 투구 |
| `IsDelete` | TINYINT(1) | | 소프트 삭제 플래그 (기본 0) |

- 각 외형 코드는 `MasterDB.CharacterBasicLook.Code`를 참조하며, 생성 시 `MasterDataProvider.ValidateCharacterLook`로 타입 일치를 검증한다.
- 관련 코드: `DBWorkerServer/CharacterRepository.cs`

---

## MasterDB

LoginServer는 서버 시작 시 `MasterDataProvider`로 필요한 테이블(월드, 기본 외형 등)을 메모리에 적재한다. 값의 원본은 `data/master/*.csv`이고 `tools/DataPipeline`이 DB에 반영한다([데이터 파이프라인](../../docs/usage.md#data-pipeline)).

### World
월드(서버) 정보와 게이트웨이 주소를 보관한다. GameDB 연결 정보는 비밀 설정으로 분리한다.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `WorldId` | INT | PK | 월드 ID |
| `WorldName` | VARCHAR | | 월드 이름 |
| `GateWayIp` | VARCHAR | | 필드 입장용 게이트웨이 IP |
| `GateWayPort` | VARCHAR | | 필드 입장용 게이트웨이 포트 |

### CharacterInfo
캐릭터 생성 모드별 초기 스탯 (`BasicMode` 등). 지금 생성 경로는 `Code=0` 행의 Exp·Level·Hp·Mp·Gold만 읽는다. 시작 위치는 이 표의 `LocationX/Y`가 아니라 DBWorker가 `CharacterRuntime`에 고정값(맵 1, 1312, 896)으로 넣는다.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `Code` | INT | PK | 생성 모드 코드 |
| `Exp` | INT | | 초기 경험치 |
| `Level` | INT | | 초기 레벨 |
| `Hp` | INT | | 초기 HP |
| `Mp` | INT | | 초기 MP |
| `LocationX` | INT | | 시작 위치 X |
| `LocationY` | INT | | 시작 위치 Y |
| `Gold` | BIGINT | | 초기 골드 |

### CharacterBasicLook
기본 외형 코드와 타입. 캐릭터 생성 시 외형 코드 유효성 검증에 사용.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `Code` | INT | PK | 외형 코드 |
| `Type` | INT | | 외형 타입 (`WeaponItemType`/`LookItemType`와 매칭) |
| `Name` | VARCHAR | | 외형 이름 |

### Level
레벨별 스탯 기준치.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `Code` | INT | PK | 코드 |
| `Level` | INT | | 레벨 |
| `Attack` | INT | | 공격력 |
| `Defence` | INT | | 방어력 |
| `Hp` | INT | | 체력 |
| `Mp` | INT | | 마나 |
| `NeedExp` | BIGINT | | 다음 레벨 필요 경험치 |

### Item
아이템 기준 데이터.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `Code` | INT | PK | 아이템 코드 |
| `Type` | VARCHAR | | 아이템 타입 |
| `Name` | VARCHAR | | 아이템 이름 |
| `Rarity` | INT | | 등급 (기본 1) |
| `Attack` | INT | | 공격력 |
| `Defence` | INT | | 방어력 |
| `Hp` | INT | | 체력 보정 |
| `Mp` | INT | | 마나 보정 |
| `Tradable` | INT | | 거래 가능 여부 |
| `Price` | INT | | 구매가 (판매가는 50%) |
| `LimitLevel` | INT | | 착용 제한 레벨 |
| `ImageNumber` | INT | | 이미지 번호 |
| `MaxStack` | INT | | 한 칸에 쌓을 수 있는 최대 개수 (기본 1) |

### ItemType
아이템 타입 정의.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `Code` | INT | PK | 타입 코드 |
| `Type` | INT | | 타입 값 |
| `Name` | VARCHAR | | 타입 이름 |

---

## 관계 요약

```
AccountDB.Account (AccountId)
        │  (논리적 참조, cross-DB)
        ▼
GameDB.Character (CharacterId, AccountId)
        │
        ├──< GameDB.CharacterItem (CharacterId)
        ├──< GameDB.CharacterEquipment (CharacterId, Slot)
        └──< GameDB.CharacterLook (CharacterId)

RelationalDatabase 설정 (GameWorld{WorldId}) ──▶ 월드별 GameDB 접속 정보 제공
MasterDB.CharacterInfo (Code) ──▶ Character 초기 스탯
MasterDB.CharacterBasicLook (Code) ──▶ CharacterLook / CharacterItem 외형 코드 검증
MasterDB.Item (Code, Type, ImageNumber) ──▶ CharacterItem.Code / 장비 슬롯·클라이언트 리소스 변형
```

## 참고 사항

- **소프트 삭제**: `Character.IsDelete`, `CharacterLook.IsDelete`, `CharacterItem.Status`(=`ItemDelete`)로 처리. 캐릭터 *삭제*는 행을 지우지 않고 플래그/상태를 갱신한다. 캐릭터 생성은 DBWorker의 트랜잭션 하나이므로 실패하면 DELETE가 아니라 트랜잭션 롤백으로 행이 남지 않는다.
- **Cross-DB 참조**: `AccountId`는 AccountDB와 GameDB에 걸쳐 있어 DB 레벨 FK가 아닌 애플리케이션 레벨 무결성으로 관리된다.
- **인덱스·제약**: 이 문서는 생략했다. `database/migrations/*/game/0008_indexes.sql`과 각 baseline 마이그레이션을 본다.

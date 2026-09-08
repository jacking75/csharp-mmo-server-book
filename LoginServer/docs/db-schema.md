# LoginServer DB 스키마

LoginServer가 사용하는 데이터베이스 스키마 문서.

> 이 문서는 코드의 쿼리(`Infrastructure/Database`)와 모델에서 **역으로 재구성**한 것이다.
> repo에 DDL이 없으므로 컬럼 타입은 사용 방식에서 추정한 값이며, 실제 스키마와 다를 수 있다.
> 실제 DDL이 확보되면 이 문서를 기준 문서로 갱신할 것.

## 데이터베이스 구성

| DB | 역할 | 연결 설정 |
| --- | --- | --- |
| **AccountDB** | 계정/인증 정보 | `RelationalDatabase:Connections:Account` |
| **GameDB** (월드별) | 캐릭터/아이템/외형 데이터. 월드마다 별도 DB | `RelationalDatabase:Connections:GameWorld{WorldId}` |
| **MasterDB** | 정적 기준 데이터. 서버 시작 시 1회 적재 | `RelationalDatabase:Connections:Master` |

연결 흐름: 클라이언트 요청의 `WorldId` → `GameWorld{WorldId}` 논리 연결 이름 → 해당 월드의 `GameDB` 접속이다. Provider는 `RelationalDatabase:Provider`에서 프로세스 전체에 하나만 선택한다.

---

## AccountDB

### Account
계정 자격 증명. 비밀번호는 솔트 + SHA-256 해시로 저장.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `AccountId` | BIGINT | PK, AUTO_INCREMENT | 계정 고유 ID |
| `Email` | VARCHAR(50) | UNIQUE | 로그인 이메일 (요청 최대 50자) |
| `SaltValue` | VARCHAR(64) | | 비밀번호 솔트 (64자 랜덤 문자열) |
| `HashedPassword` | VARCHAR(64) | | `SHA256(SaltValue + 평문)` 의 16진 문자열 (64자) |

- 관련 코드: `AccountRepository.CreateAccountAsync`, `AccountRepository.VerifyAccount`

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
| `ChannelNum` | SMALLINT | | 필드 입장 채널 번호 |
| `IsStatus` | TINYINT | | 캐릭터 상태 플래그 (목록 조회 시 `NOT IsStatus = 1`) |
| `IsDelete` | TINYINT(1) | | 소프트 삭제 플래그 (기본 0) |

- 관련 코드: `DBWorkerServer/CharacterRepository.cs`

### CharacterItem
캐릭터 보유 아이템. 캐릭터 생성 시 기본 외형 7개와 슬롯별 테스트 장비 15개가 같은 트랜잭션에서 INSERT 된다.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `CharacterItemId` | BIGINT | PK, AUTO_INCREMENT | 아이템 인스턴스 ID |
| `CharacterId` | BIGINT | FK → Character | 소유 캐릭터 |
| `Code` | INT | | 아이템 코드 (MasterDB.Item.Code 참조) |
| `Status` | INT | | 아이템 상태 (`ItemStatus` enum; 삭제 시 `ItemDelete`) |

- 관련 코드: `DBWorkerServer/CharacterRepository.cs`

### CharacterEquipment

캐릭터의 슬롯별 현재 장착 상태다. 기존 캐릭터 migration은 다섯 슬롯을 미착용 상태로 만든다.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `CharacterId` | BIGINT | PK, FK → Character | 대상 캐릭터 |
| `Slot` | SMALLINT/TINYINT | PK | 0=모자, 1=상의, 2=하의, 3=방패, 4=무기 |
| `CharacterItemId` | BIGINT | UNIQUE, FK → CharacterItem, NULL 허용 | 착용 아이템 인스턴스, NULL은 미착용 |
| `Version` | BIGINT | | 슬롯별 낙관적 동시성 버전 |

- SQLite·MySQL·PostgreSQL의 `002-online-character-equipment.sql` migration이 `BodyType`, `ClassCode`, 이 테이블을 추가한다.
- 장비 변경은 활성 Field writer의 소유권·epoch·lease와 아이템 소유자·상태·슬롯·레벨·version을 한 트랜잭션에서 검증한다.

### CharacterLook
캐릭터 커스텀 외형. `IsDelete`로 소프트 삭제.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `CharacterId` | BIGINT | FK → Character | 대상 캐릭터 |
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
- 관련 코드: `GameRepository.GetCharacterLookList / InsertCharacterLook / MarkCharacterDeleted`

---

## MasterDB

서버 시작 시 `MasterDataProvider.Init`가 전 테이블을 메모리에 적재한다.

### World
월드(서버) 정보와 게이트웨이 주소를 보관한다. GameDB 연결 정보는 비밀 설정으로 분리한다.

| 컬럼 | 타입 | 키 | 설명 |
| --- | --- | --- | --- |
| `WorldId` | INT | PK | 월드 ID |
| `WorldName` | VARCHAR | | 월드 이름 |
| `GateWayIp` | VARCHAR | | 필드 입장용 게이트웨이 IP |
| `GateWayPort` | VARCHAR | | 필드 입장용 게이트웨이 포트 |

### CharacterInfo
캐릭터 생성 모드별 초기 스탯 (`BasicMode` 등).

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
| `Attack` | INT | | 공격력 |
| `Defence` | INT | | 방어력 |
| `Hp` | INT | | 체력 보정 |
| `Mp` | INT | | 마나 보정 |
| `Tradable` | INT | | 거래 가능 여부 |
| `Price` | INT | | 가격 |
| `LimitLevel` | INT | | 착용 제한 레벨 |
| `ImageNumber` | INT | | 이미지 번호 |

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

- **소프트 삭제**: `Character.IsDelete`, `CharacterLook.IsDelete`, `CharacterItem.Status`(=`ItemDelete`)로 처리. 캐릭터 *삭제*는 행을 지우지 않고 플래그/상태를 갱신한다(생성 실패 롤백만 하드 DELETE).
- **Cross-DB 참조**: `AccountId`는 AccountDB와 GameDB에 걸쳐 있어 DB 레벨 FK가 아닌 애플리케이션 레벨 무결성으로 관리된다.
- **키 추정**: `CharacterLook`의 PK(예: `CharacterLookId`)와 각 인덱스/제약은 코드에서 드러나지 않아 생략했다. 실제 DDL 확인 후 보완 필요.

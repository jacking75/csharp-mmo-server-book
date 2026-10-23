# 패킷 규약과 호환성 규칙

## 0. 전송 선택

이 저장소는 로그인 뒤의 게임 상태를 TCP로 보낸다. 입장·인벤토리·거래처럼 순서와 신뢰가 필요한 메시지가 대부분이고, MMO의 수십 Hz 갱신에서는 구현과 운영의 단순성이 이득이다. 대가는 한 세그먼트 손실이 뒤 패킷도 기다리게 하는 head-of-line blocking이다. 빠른 액션 게임은 UDP 위에 채널별 신뢰·순서·혼잡 제어를 만들어 위치 패킷이 소유물 패킷을 막지 않게 하지만, 그 계층 자체가 큰 시스템이다.

MemoryPack은 C# 객체를 적은 할당으로 직렬화하고 고정된 이 저장소의 클라이언트·서버를 함께 바꾸기 쉽다. protobuf는 다언어와 명시적 스키마 진화가 강하고 MessagePack은 생태계가 넓지만, 여기서는 C# 전용이라는 대가를 받아 단순한 생성 코드를 택했다. 따라서 필드 순서와 버전 호환 검사가 배포 계약이다.

SuperSocketLite는 세션 수명과 프레이밍을 작게 유지하지만 TLS를 직접 제공하지 않는다. 그래서 서버 간 링크는 TLS 지문 고정, 공개 클라이언트 링크는 ECDHE 서명 검증과 AES-GCM 레코드로 봉인한다. 선택 배경은 [보안](security.md)의 전송 구간을 본다.

클라이언트는 서버와 **같은 순간에 바뀌지 않는다.** 앱 스토어 심사, 사용자의 갱신 거부, 단계적 배포 — 어느 쪽이든 옛 클라이언트와 새 서버가 한동안 같이 산다. 이 문서는 그 상태에서 무엇이 안전하고 무엇이 파손인지를 정한다.

- 관련 코드: `SharedProtocol/PacketHeader.cs`, `PacketId.cs`, `Messages.cs`, `AoiPackets.cs`

---

## 1. 프레임

한 패킷은 **6바이트 헤더 + 본문**이다. 헤더는 별도 구조체가 아니라 **MemoryPack이 만든 바이트의 앞부분을 덮어써서** 만든다. 그래서 모든 패킷 DTO는 `PacketBase`를 상속하고, 그 세 필드가 헤더 자리에 온다.

```
바이트  0        1   2        3   4        5
      ┌────────┬────────────┬────────────┬──────┐
      │ 멤버 수 │ TotalSize  │ PacketId   │ 버전 │
      │(MemoryPack)│ (ushort) │ (ushort)  │(byte)│
      └────────┴────────────┴────────────┴──────┘
                └──────────── 본문이 이어진다 ────────────
```

| 자리 | 이름 | 쓰임 |
| --- | --- | --- |
| 0 | MemoryPack 객체 헤더 | 이 객체에 실린 멤버 수. 우리가 쓰지 않는다 |
| 1~2 | `TotalSize` | 헤더를 포함한 전체 길이. 수신 필터가 본문 길이를 여기서 얻는다 |
| 3~4 | `Id` | `PacketId` |
| 5 | `Type` → **프로토콜 버전** | S04에서 용도를 정했다. 아래 참고 |

- `PacketHeader.MaxFrameSize` = 8,192바이트. 이보다 큰 **안쪽** 프레임은 만들지 않는다.
- 선로 위의 상한은 `SecureFrame.MaxSize` = 8,214바이트다 — 봉인이 겉 헤더 6바이트와
  인증 태그 16바이트를 더하기 때문이다. 수신 필터는 이 값을 본다.
- `TotalSize`가 헤더보다 작거나 상한을 넘으면 손상된 헤더로 보고 세션을 끊는다(`PacketReceiveFilter`).

### 1.2 봉인된 프레임

손교환이 끝난 연결에서는 **모든 프레임이 한 겹 더 싸여 나간다.**

```
겉 프레임(선로 위)                    안쪽 프레임(처리기가 보는 것)
┌──────────┬───────────────┬──────┐   ┌──────────┬──────────┐
│ 헤더 6B  │   암호문      │ 태그 │ → │ 헤더 6B  │  본문    │
│ Id=1999  │ (안쪽 프레임) │ 16B  │   │ Id=…     │          │
└──────────┴───────────────┴──────┘   └──────────┴──────────┘
```

- 겉 헤더만 평문이다. **안쪽 프레임 전체가 암호문**이라 패킷 번호도 보이지 않는다.
- 겉 헤더는 AEAD 의 연관 데이터(AAD)로 묶여 있어 고칠 수 없다.
- 일련번호는 **싣지 않는다.** 양쪽이 같은 수를 세고, 한 번이라도 어긋나면 복호가 실패한다.
- 봉인·해제는 Gateway 의 수신 IO 지점과 송신 지점 두 곳에만 있다. 처리기·유입 제한·위조 검사는
  암호화가 있는지조차 알지 못한다.

자세한 것은 [보안](security.md) 3.3절.

### 1.1 6번째 바이트 — 죽어 있던 필드를 살렸다

이 자리는 원래 `Type`이라는 이름으로 있었고 **항상 0이었으며 읽는 코드가 어디에도 없었다.** S04에서 프로토콜 버전으로 쓰기로 했다.

```csharp
public const byte ProtocolVersion = 4;   // SharedProtocol/PacketHeader.cs
```

**버전 협상은 로그인 한 번으로 끝낸다.** `LoginRequest`와 `ResumeRequest`의 헤더 버전이 서버와 다르면 Gateway가 `ProtocolVersionMismatch`(1008)로 응답하고 `ForceClose`를 보낸 뒤 연결을 끊는다. 이후 패킷은 같은 클라이언트가 보내므로 매번 볼 이유가 없다.

버전을 올리는 기준은 **"옛 클라이언트가 새 서버의 바이트를 잘못 읽는가"** 다. 아래 3절의 안전한 변경만 했다면 올리지 않는다.

---

## 2. 배치는 번호로 정한다

MemoryPack은 `[MemoryPackOrder]`가 없으면 **선언 순서**로 배치를 정한다. 그러면 필드를 중간에 하나만 끼워 넣어도 그 뒤 전부가 밀리고, 옛 클라이언트는 쓰레기 값을 **오류 없이** 읽는다. 무성 파손(silent corruption)이다.

프로토콜 버저닝을 넣기 전에는 이 프로젝트의 `MemoryPackOrder` 지정이 **0건**이었다. 지금은 모든 `[MemoryPackable]` DTO의 모든 멤버에 번호가 붙어 있다.

```csharp
[MemoryPackable]
public partial class MoveInput : PacketBase
{
    [MemoryPackOrder(3)] public uint Sequence { get; set; }
    [MemoryPackOrder(4)] public sbyte DirectionX { get; set; }
    [MemoryPackOrder(5)] public sbyte DirectionY { get; set; }
}
```

**상속 타입은 3부터 센다.** `PacketBase`가 0~2(TotalSize, Id, Type)를 쓰기 때문이다.

---

## 3. 무엇이 안전하고 무엇이 파손인가

| 변경 | 안전한가 | 이유 |
| --- | --- | --- |
| 필드를 **끝 번호로** 추가 | ❌ (기본 객체 형식) | 현재 일반 MemoryPack 객체는 더 많은 멤버를 가진 새 바이트를 옛 수신자가 읽지 못한다. 명시적 버전 허용 형식을 쓰기 전까지 프로토콜 버전을 올린다 |
| 새 `PacketId` 추가 | ✅ | 클라이언트가 모르는 ID를 무시한다(4절) |
| 필드 이름 변경 | ✅ | 배치는 번호로 정해진다 |
| 필드 **번호** 변경 | ❌ | 그 자리부터 전부 어긋난다 |
| 필드 삭제 후 번호 재사용 | ❌ | 위와 같다. 번호는 영구히 죽인다 |
| 필드 타입 변경 (`int` → `long` 등) | ❌ | 길이가 달라져 그 뒤가 어긋난다 |
| 중간 번호에 필드 삽입 | ❌ | 그 뒤 전부가 밀린다 |
| `PacketId` 값 재사용 | ❌ | 옛 클라이언트가 다른 패킷으로 읽는다 |

`tests/UnitTests/ProtocolCompatibilityTests.cs`가 이 규약 중 확인 가능한 것들(헤더 버전, 끝 필드 추가, 좌표·방향 표현, delta 크기 상한)을 붙잡고 있다.

어셋 적용 빌드 `1.1.0`은 `NpcEnterData` 끝 번호 6에 `NpcTypeId`를 추가했다. 후속 빌드 `1.2.0`은 `PlayerAppearance` 끝 번호 8에 `HairStyle` 그림 번호를, 플레이어·NPC Enter 및 StateDelta 끝에 `AttackSequence`를 추가했다. 콘텐츠 확장 빌드 `1.3.0`은 상점 명령의 `List=2`, 요청의 `ServiceId`, 응답의 명령·NPC ID·서버 가격 목록, 퀘스트 요청의 `ServiceId` 및 목록의 보상 이름·타입·그림 번호를 끝 번호에 추가했다. 현재 프로토콜 버전은 4이며 DBWorker·Login·Gateway·Field·TestClient를 함께 배포한다. 구버전 로그인·재개는 기존 버전 검사에서 거절한다. `NpcVisualProtocolTests`는 실제 구형 6필드 DTO로 새 바이트를 읽는 실패와 Field의 종류 ID 전달을 검증한다. 기존 같은 타입 왕복 검사는 구버전 호환성의 증거가 아니다.

공격 순번은 Field 단일 루프에서 성립한 공격에만 증가한다. Enter의 순번은 초기 기준으로 삼아 과거 공격을 재생하지 않고, StateDelta에서 더 큰 순번이 도착했을 때만 자세를 재생한다. 재접속·맵 전이는 새 Enter로 기준을 다시 잡는다. 머리 외형은 기존 `CharacterLook.HairStyle` 코드로 저장하며 DBWorker가 마스터의 `ImageNumber`로 해석하여 전송한다.

---

## 4. 모르는 패킷은 무시한다

예전 클라이언트는 모르는 패킷 ID를 받으면 `InvalidDataException`을 던져 **연결을 끊었다**(`GatewayClient.Dispatch`의 `default`). 전진 호환성이 0이라는 뜻이다 — 서버가 새 패킷을 하나 보내기 시작하는 순간 옛 클라이언트가 전부 튕긴다.

지금은 무시한다. 그래야 서버를 먼저 배포하고 클라이언트를 뒤따라 배포할 수 있다.

**서버 방향은 반대다.** Gateway는 모르는 ID를 받으면 그 세션을 끊는다(`PacketDispatcher`). 클라이언트가 보낼 수 있는 패킷은 서버가 전부 알고 있어야 하고, 모르는 것이 온다면 위조이거나 손상이다. 내부 전용 ID(8000 이상)를 네트워크로 보낸 경우도 마찬가지다.

---

## 5. 패킷 ID 할당표

번호는 한 번 쓰면 다시 쓰지 않는다. 폐기한 번호는 표에 남긴다.

### 5.1 클라이언트 ↔ Gateway (공개 패킷)

| ID | 이름 | 방향 | 내용 |
| --- | --- | --- | --- |
| 1000 | `SecureHandshakeRequest` | C → G | 임시 ECDH 공개키. **평문** |
| 1001 | `SecureHandshakeResponse` | G → C | 임시 공개키 + 인증서 + 손교환 서명. **평문** |
| 1002 | `LoginRequest` | C → G | 계정 ID + EnterFieldToken |
| 1003 | `LoginResponse` | G → C | 인증 결과 |
| 1005 | `ForceClose` | G → C | 강제 종료 사유 |
| 1006 | `ResumeRequest` | C → G | 끊긴 세션 재개 |
| 1007 | `ResumeResponse` | G → C | 재개 결과 |
| 1101 | `FieldEnterResponse` | G → C | 입장 확정. 맵·스폰·맵 자료 버전·재개 토큰 |
| 1102 | `LeaveFieldRequest` | C → G | 정상 퇴장 |
| 1103 | `LeaveFieldResponse` | G → C | 퇴장 결과 |
| 1104 | `ChannelChangeRequest` | C → G → F | 같은 맵의 다른 채널로 옮겨 달라 |
| 1105 | `ChannelChangeResponse` | G → C | 채널 변경 결과. 성공하면 뒤이어 `MapChanged` 가 온다. Field가 거절한 결과(Busy 등)도 Gateway 전달 허용 목록을 거쳐 온다 |
| 1201 | `MoveInput` | C → G → F | 이동 입력(번호 + 방향) |
| ~~1202~~ | ~~`WorldSnapshot`~~ | — | **폐기.** 맵 전체 상태를 100ms마다 보내던 패킷. 1210~로 대체 |
| 1203 | `MapChanged` | F → G → C | 맵 전이 완료 |
| 1210 | `EntityEnter` | F → G → C | 시야에 새로 들어온 엔티티(전체 상태 + 외형) |
| 1211 | `EntityDelta` | F → G → C | 바뀐 것 + 내 입력 반영 번호 + 내 현재 이동 속도(`SelfMoveSpeed`). 매 주기 온다 |
| 1212 | `EntityLeave` | F → G → C | 시야에서 사라진 엔티티(ID만) |
| 1301 | `EquipmentInventoryRequest` | C → G → F | 인벤토리 조회 |
| 1302 | `EquipmentInventoryResponse` | F → G → C | 인벤토리 + 장착 상태 |
| 1303 | `ChangeEquipmentRequest` | C → G → F | 장비 교체 |
| 1304 | `ChangeEquipmentResponse` | F → G → C | 교체 결과 |
| 1305 | `AppearanceChanged` | F → G → C | 남의 외형 변경 |
| 1401 | `AttackNpcRequest` | C → G → F | 기본 공격 |
| 1402 | `SkillListRequest` | C → G → F | 습득 스킬 목록 조회 |
| 1403 | `SkillListResponse` | F → G → C | 스킬 목록 |
| 1404 | `UseSkillRequest` | C → G → F | 스킬 사용 |
| 1405 | `SkillUsed` | F → G → C | 시전 결과 |
| 1406 | `PlayerDied` | F → G → C | 사망 |
| 1407 | `ReviveRequest` | C → G → F | 부활 요청 |
| 1408 | `PlayerRevived` | F → G → C | 부활 결과 |
| 1409 | `CharacterProgress` | F → G → C | 레벨·경험치·골드·합산 능력치 |
| 1410 | `NpcKilled` | F → G → C | NPC 처치와 보상 |
| 1411 | `DiscardItemRequest` | C → G → F | 아이템 버리기 |
| 1412 | `DiscardItemResponse` | F → G → C | 결과 |
| 1999 | `SecureFrame` | 양방향 | 봉인된 겉봉. 처리기가 없다 — 받는 즉시 풀어 안쪽 번호로 다시 태운다 |
| 1501 | `ServerNotice` | G → C | 운영 공지. 서버가 먼저 보낸다 |
| 1601 | `ChatRequest` | C → G | 채팅 입력(전체/맵/귓속말) |
| 1602 | `ChatMessage` | G → C | 채팅 전달 |
| 1701 | `PartyCommandRequest` | C → G | 초대·수락·거절·탈퇴·추방·해산 |
| 1702 | `PartyStateNotice` | G → C | 파티 구성과 멤버 상태 |
| 1703 | `PartyInviteNotice` | G → C | 받은 초대 |
| 1801 | `SocialCommandRequest` | C → G | 친구·길드 명령 |
| 1802 | `SocialStateResponse` | G → C | 친구 목록 + 길드 상태(접속 여부 포함) |
| 1901 | `ShopCommandRequest` | C → G → F | 구매·판매·목록(List=2), 서비스 NPC ID |
| 1902 | `ShopCommandResponse` | F → G → C | 결과·보유 골드·명령·NPC ID·가격 목록 |
| 1903 | `MailListRequest` | C → G → F | 우편함 조회 |
| 1904 | `MailListResponse` | F → G → C | 우편 목록 |
| 1905 | `MailClaimRequest` | C → G → F | 우편 수령 |
| 1906 | `MailClaimResponse` | F → G → C | 결과 |
| 1910 | `TradeCommandRequest` | C → G → F | 거래 제안·등록·잠금·확정·취소 |
| 1911 | `TradeStateNotice` | F → G → C | 거래창 상태 |
| 2201 | `QuestCommandRequest` | C → G → F | 수락·완료·목록 |
| 2202 | `QuestListResponse` | F → G → C | 진행 중·수락 가능 퀘스트 |
| 2203 | `QuestCommandResponse` | F → G → C | 명령 결과 |
| 2301 | `RankingRequest` | C → G | 랭킹 조회(레벨/처치 수) |
| 2302 | `RankingResponse` | G → C | 순위 목록 + 내 순위 |

#### 대역 규칙

번호를 평평하게 다 쓰지 않고 기능별 대역을 둔다. 무엇을 다루는 번호인지가 번호만 보고 드러나야
기능이 늘 때 어디에 붙일지를 고민하지 않는다.

| 대역 | 용도 |
| --- | --- |
| 1000번대 | 손교환·인증·세션 |
| 1100번대 | 입장·퇴장·채널 변경 |
| 1200번대 | 이동·시야 |
| 1300번대 | 인벤토리·외형 |
| 1400번대 | 전투·성장 |
| 1500번대 | 운영 공지 |
| 1600번대 | 채팅 |
| 1700번대 | 파티 |
| 1800번대 | 친구·길드 |
| 1900번대 | 상점·우편·거래 |
| **2000번대** | **쓰지 않는다.** Gateway↔Field 링크(`InternalFieldPacketId`)가 이 범위를 쓴다 |
| 2200번대 | 퀘스트 |
| 2300번대 | 랭킹 |
| 1999 | **봉인된 프레임**. 겉봉이라 처리기가 없다 — 받는 즉시 풀어 안쪽 번호로 다시 태운다 |

### 5.2 내부 전용

8000 이상은 Gateway 안에서만 쓰는 번호다(`InternalPacketId`). 네트워크로 이 번호가 들어오면 위조로 보고 세션을 끊는다.

Gateway ↔ Field 링크는 별도 번호 공간을 쓴다(`InternalFieldPacketId`): `GatewayHello`, `FieldHello`, `LinkPing`/`LinkPong`, `ForwardMoveInput`, `ForwardClientPacket`, `ForwardPublicPacket`(2011), `FieldTransferRequest`.

**2011 만 MemoryPack 이 아니다.** Field 가 만든 클라이언트 패킷을 Gateway 로 넘기는 프레임이고,
배치를 손으로 짠다.

```
[0..6)   PacketHeader (TotalSize, Id=2011, 버전)
[6..22)  AdmissionId (Guid 16바이트)
[22..30) RouteEpoch (i64)
[30]     SessionId 길이 (u8)
[31..]   SessionId (UTF8)
[..끝]   클라이언트 패킷 바이트 — 길이는 TotalSize 가 정한다
```

**왜 손으로 짜는가.** MemoryPack 은 `byte[]` 를 통째로 쓴다. 그래서 시야 패킷 버퍼를 `ArrayPool` 에서
빌리면 요청한 길이보다 큰 배열이 오고 **남는 부분까지 링크로 나갔다.** 길이를 직접 다루면 그 제약이
사라진다 — 빌린 배열의 앞 N 바이트만 프레임에 담는다. 배치는 `SharedProtocol/ForwardPublicFrame.cs`
한 곳에만 있다.

Field가 보낸 공개 패킷을 Gateway가 그대로 흘려보내지는 않는다.
`FieldGameConnectionManager.ForwardableToClient` 에 **명시된 번호만** 나간다. 목록에 없는 번호는
오류가 아니라 **조용히 버려진다** — 새 Field→클라이언트 패킷을 더할 때 이 목록에 넣는 것을 잊으면
서버 로그는 "보냈다"고 말하고 클라이언트는 아무것도 받지 못한다. (퀘스트 패킷을 붙이며 실제로 겪은 증상이다.)

---

## 6. 시야 패킷의 배치

`EntityDelta` 한 항목이 어떻게 15바이트가 되는지가 이 절의 핵심이다.

```csharp
[MemoryPackable]
public partial class PlayerDeltaData
{
    [MemoryPackOrder(0)] public long CharacterId { get; set; }   // 8B
    [MemoryPackOrder(1)] public ushort X { get; set; }           // 2B  (1픽셀 눈금)
    [MemoryPackOrder(2)] public ushort Y { get; set; }           // 2B
    [MemoryPackOrder(3)] public byte Facing { get; set; }        // 1B  (256등분 각도)
    [MemoryPackOrder(4)] public PlayerStateDelta? State { get; set; }  // null이면 1B
}
```

멤버 수 1B + 8 + 2 + 2 + 1 + 1 = **15바이트**. 예전 `PlayerSnapshot` 한 명분은 88바이트였다.

**`State`를 중첩 객체로 뺀 이유**는 [AOI 구현 문서 1.4절](aoi-implementation.md#14-표현-줄이기)에 있다. 요약하면 MemoryPack은 `Nullable<T>`를 구조체 통째로 적어서(`int?`가 비어도 8바이트) 필드별 nullable로는 바이트가 줄지 않는다. **참조가 null일 때만 1바이트로 끝난다.**

좌표 규칙은 `SharedProtocol/WorldCoordinate.cs` 한 곳에 모여 있다.

| 값 | 규칙 | 오차 |
| --- | --- | --- |
| 좌표 | `ushort`, 1픽셀 눈금, 0~65,535 | 최대 0.5픽셀 = 이동 속도 240px/s 기준 2ms분 |
| 방향 | `byte`, 256등분 각도 | 1.4도 |
| 내 위치 | **float 그대로** | 없음. 예측 보정의 기준이라 오차가 그대로 떨림이 된다 |

맵이 65,535픽셀을 넘으면 이 규칙을 다시 정해야 한다. 지금 가장 큰 맵은 6,400 × 4,096이다.

---

## 7. 유입 제한

프로토콜의 일부는 아니지만 클라이언트가 알아야 할 제약이다. Gateway가 세션마다 종류별 토큰 버킷으로 유입을 제한한다.

| 종류 | 기본 한도 | 해당 패킷 |
| --- | --- | --- |
| 이동 | 초당 30 | `MoveInput` |
| 행동 | 초당 20 | `AttackNpcRequest`, `UseSkillRequest`, `ReviveRequest`, `ChangeEquipmentRequest`, `DiscardItemRequest`, `PartyCommandRequest`, `SocialCommandRequest`, `ShopCommandRequest`, `MailClaimRequest`, `QuestCommandRequest`, `TradeCommandRequest`, `ChannelChangeRequest` |
| 채팅 | 초당 2 | `ChatRequest` |
| 조회 | 초당 5 | 나머지(로그인·재개·퇴장·목록 조회·랭킹) |

**콘텐츠 명령을 조회가 아니라 행동으로 분류한 이유.** 처음에는 전부 조회 버킷(초당 5)에
두었는데, 창을 몇 개 열고 랭킹을 불러오는 정도로 버킷이 비어 **파티 수락과 거래 확정이 조용히
사라졌다.** 사람이 누를 수 있는 빈도는 "상태를 바꾸는 명령"이 "목록을 여는 것"보다 훨씬 높다.

채팅을 따로 둔 이유는 상한이 사람이 치는 속도이기 때문이다. 조회와 섞으면 둘 중 하나는 반드시
잘못된 한도를 갖게 된다.

넘긴 패킷은 **조용히 버린다.** 화면 전환처럼 잠깐 몰리는 정상 동작까지 끊으면 그것대로 장애이기 때문이다. 다만 `RateLimitViolationWindowSeconds`(기본 60초) 창 안의 위반이 `RateLimitViolationsBeforeClose`(기본 200)를 넘긴 세션은 끊는다. 창이 지나면 위반 수는 0부터 다시 센다.

---

## 8. 알려진 한계

- **패킷 체크섬이 따로 없다.** 클라이언트 구간은 AEAD 태그가, 서버 간 링크는 TLS가 무결을 보장하고,
  그 아래는 TCP다. UDP를 쓰게 되면 반드시 다시 봐야 한다.
- **버전 협상이 "같으면 통과, 다르면 거절"뿐이다.** 하위 호환 범위(예: 2~3 모두 허용)를 표현할 수 없다. 실제로 여러 버전을 동시에 지원해야 할 때 이 규칙부터 늘려야 한다.
- **강제 업데이트 안내에 버전 정보가 실리지 않는다.** 클라이언트는 `ProtocolVersionMismatch`만 받는다. 최소 요구 버전이나 스토어 링크를 실으려면 `ForceCloseNotification`에 필드를 (끝 번호로) 추가한다.
- **대역 규칙이 문서와 주석에만 있다.** 5.1절의 대역표를 강제하는 검사가 없어서, 새 번호를 엉뚱한 대역에 붙여도 빌드는 통과한다. 2000번대를 피하는 규칙도 마찬가지다.
- **Field→클라이언트 허용 목록을 손으로 관리한다.** 5.2절 참고. 빠뜨리면 오류 없이 패킷만 사라진다.
- **전달 프레임(2011)의 배치를 손으로 관리한다.** 5.2절 참고. MemoryPack 이 지켜 주던 것을
  사람이 지켜야 하므로, 그 배치를 고칠 때는 읽는 쪽과 쓰는 쪽을 반드시 함께 본다.

---

## 9. 관련 문서

- [AOI 구현](aoi-implementation.md) — Enter/Delta/Leave가 왜 이 모양인지
- [보안](security.md) — 버전 검사와 유입 제한이 막는 것
- [서버 아키텍처](architecture.md) — 패킷이 지나는 경로

## 콘텐츠 확장 상호작용 규칙

- `ShopCommandRequest.ServiceId`는 맵의 비전투 NPC ID다. `Buy=0/Sell=1/List=2`이며 모든 상점 요청은 GUID N 형식 CommandId와 1~100 수량을 보낸다. 목록도 현재 맵·살아 있음·192픽셀 반경을 Field 루프에서 확인한다.
- `ShopEntry.CanBuy`는 해당 NPC의 판매 품목 여부다. 목록에는 매입가를 표시할 거래 가능 전리품도 포함되므로 클라이언트는 CanBuy 품목만 구매 탭에 표시한다. 구매 가격·재고·골드·소유권은 DBWorker가 재확인한다.
- `QuestCommandRequest.ServiceId`는 수락·완료에 필요하며 목록 조회에는 필요하지 않다. 수락과 완료 모두 명령 영수증과 유효한 writer lease로 보호한다. 완료 응답을 반영할 때 새 스킬 목록도 전송한다.
- 통신 결과가 불확실하면 같은 요청 본문과 CommandId로 재전송한다. Field가 DBWorker에 닿지 못해 스스로 돌려주는 실패는 `EconomyResult.Unavailable`(9)이다. 클라이언트는 이 번호와 상점이 보낼 리 없는 번호를 끝난 실패로 보지 말고 같은 CommandId로 재확인한다. 성공한 작업의 중복 응답은 보상을 다시 지급하지 않는다. 명령 ID를 다른 본문에 재사용하면 충돌 결과다.
- 서버·클라이언트·맵 파일을 함께 배포한다. 새 DTO를 구버전 수신자와 혼용하지 않는다.

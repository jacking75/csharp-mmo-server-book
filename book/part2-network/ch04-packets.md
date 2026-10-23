# 4장 패킷과 프로토콜

> 이 장은 클라이언트와 서버가 주고받는 **바이트 한 줄**이 어떻게 생겼는지를 처음부터 설명한다. TCP가 건네주는 바이트 흐름에서 패킷 하나를 잘라 내는 법, 그 패킷의 맨 앞 6바이트가 무엇을 뜻하는지, 번호로 패킷 종류를 가르는 법, 본문을 바이트로 바꾸는 MemoryPack, 그리고 서버와 클라이언트가 같은 순간에 바뀌지 않는다는 사실이 만드는 호환성 규칙까지를 코드로 따라간다. 뒤의 모든 장은 "패킷이 온다"고 한 줄로 쓰지만, 그 한 줄 안에 이 장의 내용이 들어 있다.

**먼저 알고 오면 좋은 것**: TCP와 UDP의 차이(2장), 서버가 여러 종류로 나뉜다는 것(3장), 16진수로 바이트 읽기. 16진수가 낯설면 `0C`는 십진수 12이고 `FF`는 255(부호 있는 1바이트로는 −1)라는 것만 알고 오면 된다. 2장과 3장은 이 책에서 아직 쓰이지 않았으므로 [2장](../part1-start/ch02-server-basics.md)과 [3장](../part1-start/ch03-architecture.md)은 완성된 뒤에 연결된다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. TCP 위에서 패킷 경계를 어떻게 만드는지, 12바이트짜리 `MoveInput`의 바이트를 16진수로 한 칸씩 읽는 법.
2. 짧은 헤더, 거짓말하는 길이, 알 수 없는 번호, 깨진 본문이 들어왔을 때 서버의 어느 층이 어떻게 반응하는가.
3. 필드 하나를 추가하거나 번호를 바꾸는 일이 왜 위험한지, 그리고 이 저장소의 호환성 검사가 **잡는 것과 못 잡는 것**.

---

## 4.1 이 장에서 풀 문제

TCP는 **바이트 스트림**이다. 수도관에 물이 흐르듯 바이트가 순서대로 흘러올 뿐, "여기서 한 메시지가 끝난다"는 표시가 없다. 보내는 쪽이 `send`를 세 번 불렀다고 받는 쪽의 `recv`가 세 번 돌아오리라는 보장도 없다. 세 번의 `send`가 한 번의 `recv`로 합쳐져 올 수도 있고, 한 번의 `send`가 두 번의 `recv`로 쪼개져 올 수도 있다. 편지로 비유하면 우체부가 편지 봉투를 건네는 것이 아니라 **편지지를 한 장씩 뜯어서 잘못된 자리에서 나눠 주는** 상황이다. 받는 쪽은 어디서 한 편지가 끝나는지를 편지 안의 단서로만 알 수 있다.

그래서 게임 서버를 만들려면 다음 질문을 하나씩 풀어야 한다.

- **어디서 끊어 읽는가?** 바이트 스트림에서 메시지 경계를 만드는 일을 **프레이밍**(framing)이라 한다. 이 저장소는 맨 앞에 **길이**를 붙이는 방식을 쓴다.
- **무슨 메시지인가?** 같은 12바이트라도 이동 입력일 수도, 퇴장 요청일 수도 있다. 메시지 종류를 알려 주는 **번호**가 필요하다.
- **본문을 어떻게 바이트로 바꾸는가?** C# 객체를 바이트로 바꾸는 일을 **직렬화**라 한다. 이 저장소는 MemoryPack을 쓴다.
- **나중에 필드가 늘면 어떻게 되는가?** 클라이언트와 서버는 같은 순간에 배포되지 않는다. 옛 클라이언트가 새 서버의 바이트를 읽는 순간이 반드시 온다.
- **누군가 일부러 깨진 바이트를 보내면?** 공개 포트로 들어오는 바이트는 한 글자도 믿을 수 없다. 길이가 거짓이거나, 번호가 엉뚱하거나, 본문이 잘려 있을 수 있다.
- **이 번호는 누가 보낼 수 있는가?** 클라이언트가 보내는 번호, 서버끼리만 쓰는 번호, 한 프로세스 안에서만 도는 번호가 섞이면 위조 방어가 무너진다.

앞 장들은 이 질문의 답을 이미 **사용**했다. 10장은 `LoginRequest`가 `AccountId`와 티켓 두 필드뿐이라는 것을 봤고([10.3.2절](../part3-entry/ch10-gateway-field-entry.md#1032-loginrequest-받기)), 14장은 `MoveInput`이 12바이트라는 것을 봤고([14.4.1절](../part4-field/ch14-map-movement.md#1441-클라이언트가-보내는-것-moveinput)), 16장은 위치만 바뀐 시야 항목이 15바이트로 줄어드는 과정을 봤다([16.3.8절](../part4-field/ch16-aoi.md#1638-패킷-모양과-15바이트)). 이 장은 그 장들의 사례를 되풀이하지 않고 **형식 자체**를 설명한다. 연결을 맺고 암호화하는 방법은 [5장](ch05-connection-crypto.md)이, 이 형식을 정의한 `SharedProtocol` 프로젝트가 다른 프로젝트와 어떻게 얽히는지는 [6장](ch06-shared-libraries.md)이 맡는다.

> **앞 장 요약 (10·14·16장)**: 클라이언트는 입장 티켓을 `LoginRequest`에 담아 Gateway로 보내고(10장), 걷기 입력은 순번과 방향 두 칸뿐인 `MoveInput`으로 보내며 직렬화하면 12바이트다(14장). Field가 만드는 시야 패킷은 한 통에 여러 엔티티를 묶고, 위치만 바뀐 한 명분은 15바이트, 아무것도 안 바뀌어도 통 틀이 46바이트다(16장). 이 장에서 쓰는 크기 값(12, 15, 46)은 그 장에서 확인된 값이다.

---

## 4.2 큰 그림

### 4.2.1 한눈에 보는 프레이밍

파란 틀이 수신 필터가 지금 읽는 자리다. 송신자가 쓴 바이트 30개(패킷 3개)가 TCP에서는 경계가 다른 조각 3개로 도착해도, 헤더의 `TotalSize`만 읽으면 같은 패킷 3개를 되찾는다. 정지해서 봐도 번호 순서대로 읽힌다.

![TCP 바이트 스트림에서 패킷 세 개가 잘려 나오는 열두 초짜리 애니메이션](../images/ch04-stream-framing.svg)

1. 헤더 6바이트가 모일 때까지 읽는다.
2. 1~2번째 바이트를 `ushort`로 읽으면 **패킷 전체 길이**(`TotalSize`)다. 본문 길이는 그 값에서 6을 뺀 것이다.
3. 본문이 다 모이면 패킷 하나를 위로 올려 보내고, 그 뒤 바이트에서 같은 일을 되풀이한다.

### 4.2.2 패킷 한 개의 모양

![12바이트짜리 MoveInput의 바이트 배치와, 봉인되어 34바이트가 되는 모습](../images/ch04-header-layout.svg)

모든 패킷의 앞 6바이트는 같다. 맨 앞 1바이트는 MemoryPack이 붙이는 "멤버 수"이고, 이어서 `TotalSize`(2바이트), `PacketId`(2바이트), 프로토콜 버전(1바이트)이 온다. 그 뒤가 본문이다. 이 모양은 클라이언트와 Gateway 사이, Gateway와 Field 사이에서 모두 같다.

### 4.2.3 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **프레이밍** | 바이트 스트림에서 메시지 하나의 경계를 정하는 일 | `PacketReceiveFilter` |
| **TotalSize** | 헤더를 포함한 패킷 전체 길이(`ushort`). 길이 접두사다 | 헤더 1~2번 바이트 |
| **PacketId** | 패킷 종류 번호(`ushort`). 처리기를 고르는 열쇠 | 헤더 3~4번 바이트, `enum PacketId` |
| **프로토콜 버전** | 패킷 배치가 서로 맞는지 확인하는 번호(1바이트) | 헤더 5번 바이트, `PacketHeader.ProtocolVersion` |
| **엔디언** | 여러 바이트 숫자를 어느 바이트부터 적는가. 이 저장소는 **리틀 엔디언**(낮은 자리 먼저) | `BinaryPrimitives.*LittleEndian` |
| **직렬화** | C# 객체를 바이트로 바꾸는 일. 반대는 역직렬화 | MemoryPack |
| **공개 패킷** | 클라이언트가 보내거나 받는 패킷 | `enum PacketId` |
| **내부 패킷** | 서버끼리, 또는 한 프로세스 안에서만 쓰는 패킷 | `InternalFieldPacketId`, `InternalPacketId` |
| **허용 목록** | Field가 만든 패킷 중 클라이언트에게 내보내도 되는 번호의 목록 | `ForwardableToClient` |

정식 용어 정의는 [용어집](../../docs/glossary.md)에 있다. 이 장의 용어(프레이밍, 직렬화 등)는 거기에 없고 이 장이 처음 정의한다.

### 4.2.4 패킷이 지나는 층

패킷 하나가 소켓에서 처리기까지 올라오는 길은 층이 여럿이다. 각 층이 **자기 몫의 검사만** 하고 나머지는 위로 넘기는 구조다.

```mermaid
sequenceDiagram
  autonumber
  participant N as 소켓<br/>(SuperSocketLite)
  participant R as 수신 필터<br/>PacketReceiveFilter
  participant S as 서버 이벤트<br/>OnPacketReceived
  participant D as 디스패처 샤드<br/>PacketDispatcher
  participant H as 처리기<br/>(예: MoveInputHandler)
  N->>R: 바이트 조각
  Note over R: 헤더 6바이트 모으기<br/>TotalSize 검사
  R->>S: NetworkPacket (헤더+본문 한 덩어리)
  Note over S: 봉인 해제(5장)<br/>손교환 전 패킷 거절
  S->>D: Enqueue
  Note over D: 8000 이상 위조 검사<br/>속도 제한<br/>처리기 찾기
  D->>H: handler(packet)
  Note over H: Deserialize<br/>값 검증
```

수신 필터는 **길이만** 안다. 번호가 무슨 뜻인지 모른다. 디스패처는 번호는 알지만 본문은 열어 보지 않는다. 본문을 처음 열어 보는 것은 맨 위 처리기다. 이 분업이 4.3절의 큰 줄거리다.

### 4.2.5 이 장이 따라가는 한 줄

이 장은 이동 입력 하나가 클라이언트에서 Field까지 갔다가 시야 패킷이 되어 돌아오는 길을 따라간다. 패킷의 **모양**이 구간마다 어떻게 달라지는지에 주목하자. 숫자는 이 장이 직접 잰 값이다.

![MoveInput이 봉인되어 Gateway에 오고, Field로 전달되고, 시야 패킷이 손으로 짠 프레임에 담겨 돌아오는 열두 초짜리 애니메이션](../images/ch04-packet-journey.svg)

1. 클라이언트가 `MoveInput`을 12바이트로 직렬화하고 헤더를 새긴다. 암호화를 켜면 34바이트로 봉인된다.
2. Gateway가 봉인을 풀고 검증한 뒤 `ForwardMoveInput`(110바이트)으로 다시 싸서 Field로 보낸다. 세션 ID와 입장 ID가 문자열로 붙기 때문에 9배가 넘게 커진다.
3. Field가 시야 패킷을 만들어 **손으로 짠 프레임**(`ForwardPublicFrame`, 이 예에서 113바이트)에 담아 돌려보낸다.
4. Gateway가 **허용 목록**에 있는 번호만 클라이언트로 내보낸다. 봉인되면 68바이트다.

---

## 4.3 코드 따라가기

### 4.3.1 6바이트 헤더: 별도 구조체가 아니라 MemoryPack 객체의 앞부분

헤더를 담는 `struct PacketHeader`가 있을 것 같지만 없다. `PacketHeader`는 **정적 도우미 클래스**이고, 헤더의 세 값(`TotalSize`, `Id`, `Type`)은 모든 패킷 DTO가 상속하는 `PacketBase`의 멤버다.

```csharp
[MemoryPackable]
public partial class PacketBase
{
    [MemoryPackOrder(0)] public ushort TotalSize { get; set; }
    [MemoryPackOrder(1)] public ushort Id { get; set; }

    /// <summary>프로토콜 버전. <see cref="PacketHeader.Write"/>가 직렬화 뒤에 덮어쓴다.</summary>
    [MemoryPackOrder(2)] public byte Type { get; set; }
}
```
*`SharedProtocol/Messages.cs:13-21`*
`[MemoryPackOrder(n)]`은 "이 멤버를 몇 번째로 직렬화하라"는 번호다. `PacketBase`가 0, 1, 2번을 차지하므로 파생 클래스의 멤버는 3번부터 센다. `MoveInput`을 보자.

```csharp
[MemoryPackable]
public partial class MoveInput : PacketBase
{
    [MemoryPackOrder(3)] public uint Sequence { get; set; }
    [MemoryPackOrder(4)] public sbyte DirectionX { get; set; }
    [MemoryPackOrder(5)] public sbyte DirectionY { get; set; }
}
```
*`SharedProtocol/Messages.cs:169-175`*
`MoveInput`을 직렬화하면 MemoryPack이 **0번 멤버부터 차례로** 바이트를 쓴다. 맨 앞에는 "이 객체에 멤버가 몇 개 실렸는가"를 뜻하는 1바이트가 온다(여기서는 6). 이어서 `TotalSize` 2바이트, `Id` 2바이트, `Type` 1바이트, `Sequence` 4바이트, `DirectionX`와 `DirectionY` 각 1바이트가 붙는다. 1+2+2+1이 헤더 6바이트고, 나머지 6바이트가 본문이다.

그런데 직렬화하는 순간 `TotalSize`·`Id`·`Type`은 아직 모두 0이다. 길이도 번호도 직렬화가 끝나야 알기 때문이다. 그래서 직렬화가 끝난 배열의 앞부분을 **덮어쓴다**. 그 일을 `PacketHeader`가 한다.

```csharp
public static class PacketHeader
{
    public const int MemoryPackStartPos = 1;
    public const int Size = 6;
    public const int MaxFrameSize = 8192;

    /// <summary>
    /// 이 빌드가 말하는 프로토콜 버전이다. 헤더의 6번째 바이트에 실린다.
    /// 전에는 늘 0이고 아무도 읽지 않는 죽은 필드였다. 패킷 배치가 바뀌면 이 값을 올린다.
    /// </summary>
    public const byte ProtocolVersion = 4;

    private const int VersionOffset = MemoryPackStartPos + 4;
```
*`SharedProtocol/PacketHeader.cs:6-18`*
`MemoryPackStartPos = 1`은 "0번 바이트(멤버 수)를 건너뛰고 1번부터가 우리 헤더"라는 뜻이다. `Size = 6`이 헤더 전체 길이이고, `MaxFrameSize = 8192`가 프레임 상한이다. 덮어쓰는 함수는 다음과 같다.

```csharp
    public static void Write(byte[] packet, PacketId id, byte version = ProtocolVersion)
    {
        EnsureFrameSize(packet);

        var span = packet.AsSpan(MemoryPackStartPos);
        BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)packet.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2), (ushort)id);
        span[4] = version;
    }
```
*`SharedProtocol/PacketHeader.cs:38-46`*
43행이 `packet.Length`를 `TotalSize`로 쓰고, 44행이 번호를, 45행이 버전을 쓴다. 호출하는 쪽은 늘 같은 두 줄이다. 클라이언트의 이동 입력 송신을 보자.

```csharp
    public async Task SendMoveInputAsync(uint sequence, sbyte directionX, sbyte directionY, CancellationToken cancellationToken)
    {
        if (_stream is null) throw new InvalidOperationException("Gateway is not connected.");
        var input = new MoveInput { Sequence = sequence, DirectionX = directionX, DirectionY = directionY };
        var packet = MemoryPackSerializer.Serialize(input);
        PacketHeader.Write(packet, PacketId.MoveInput);
        await SendAsync(packet, cancellationToken);
    }
```
*`TestClient/Networking/GatewayClient.cs:142-149`*
직렬화(146행) 다음에 헤더 쓰기(147행)가 온다. 이 두 줄을 건너뛰면 `TotalSize`가 0인 패킷이 나가고 서버는 즉시 연결을 끊는다(4.5절). 읽는 쪽 함수도 헤더 자리를 직접 가리킨다.

```csharp
    public static ushort ReadId(byte[] packet)
        => BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(MemoryPackStartPos + 2));

    /// <summary>풀에서 빌리거나 되쓰는 버퍼를 그대로 읽는다. 프레임마다 배열을 새로 만들지 않기 위한 것이다.</summary>
    public static ushort ReadId(ReadOnlySpan<byte> packet)
        => BinaryPrimitives.ReadUInt16LittleEndian(packet[(MemoryPackStartPos + 2)..]);

    /// <summary>프레임에 적힌 전체 길이. 헤더만 읽은 상태에서 남은 바디 길이를 계산할 때 쓴다.</summary>
    public static ushort ReadTotalSize(ReadOnlySpan<byte> header)
        => BinaryPrimitives.ReadUInt16LittleEndian(header[MemoryPackStartPos..]);
```
*`SharedProtocol/PacketHeader.cs:20-29`*
`ReadId`와 `ReadTotalSize`는 객체를 역직렬화하지 않고 **정해진 자리의 2바이트만** 읽는다. 수신 필터와 디스패처가 본문을 열지 않고도 번호와 길이를 아는 비결이다.

**실제 바이트로 확인한다 [직접 실행].** `MoveInput { Sequence = 7, DirectionX = 1, DirectionY = -1 }`을 직렬화하고 `PacketHeader.Write(bytes, PacketId.MoveInput)`을 부른 결과는 다음과 같았다(4.7절 실습 1).

```text
MoveInput 12B: 06 0C 00 B1 04 04 07 00 00 00 01 FF
```

| 바이트 | 값 | 뜻 |
| --- | --- | --- |
| 0 | `06` | MemoryPack 멤버 수 6 (`PacketBase` 3개 + `MoveInput` 3개) |
| 1~2 | `0C 00` | `TotalSize` = 0x000C = **12** (리틀 엔디언: 낮은 바이트 `0C`가 먼저) |
| 3~4 | `B1 04` | `PacketId` = 0x04B1 = **1201** (`MoveInput`) |
| 5 | `04` | 프로토콜 버전 4 |
| 6~9 | `07 00 00 00` | `Sequence` = 7 (`uint`, 4바이트) |
| 10 | `01` | `DirectionX` = +1 |
| 11 | `FF` | `DirectionY` = −1 (`sbyte`의 0xFF) |

`00` 바이트가 수두룩해 보이는 것은 `uint` 7이 4바이트 중 하나만 쓰기 때문이다. 14장이 말한 12바이트와 정확히 일치한다(`06 00 00 00 00 00 01 00 00 00 01 FF`로 적은 것은 헤더를 쓰기 **전**의 바이트다). 직렬화된 객체를 되읽으면 헤더 자리 값이 객체에도 들어 있다. `TotalSize=12 Id=1201 Type=4`가 그대로 나왔다. 헤더가 "객체 바깥의 별도 포장"이 아니라 객체의 일부라는 증거다.

### 4.3.2 엔디언과 크기 상한

**엔디언.** 2바이트 이상의 숫자를 바이트로 적을 때 낮은 자리를 먼저 적으면 리틀 엔디언, 높은 자리를 먼저 적으면 빅 엔디언이다. 인터넷 표준(네트워크 바이트 순서)은 빅 엔디언이지만 이 저장소의 프로토콜은 **리틀 엔디언으로 고정**했다. x86과 ARM 서버·클라이언트 모두 리틀 엔디언이라 변환 비용이 없다. 코드는 `BinaryPrimitives.ReadUInt16LittleEndian`처럼 **엔디언을 이름에 박아** 플랫폼에 의존하지 않게 했다(위 `ReadTotalSize` 참고). MemoryPack도 숫자를 리틀 엔디언으로 쓰므로 헤더와 본문이 같은 규칙이다.

**크기 상한.** `TotalSize`는 `ushort`라 이론상 65,535까지 쓸 수 있다. 그런데 상한은 8,192(`MaxFrameSize`)다. 코드가 이 값을 고른 이유를 적어 두지는 않았다. 일반적인 이유는 이렇다. 상한이 크면 악의적 클라이언트가 접속 하나로 그만큼의 메모리를 붙잡을 수 있고, 한 통의 크기가 설계 없이 부풀기 때문이다. 8,192는 반대 방향으로도 쓰인다. 시야 패킷 한 통에 담는 항목 수(Enter 20명, Delta 40명)를 이 상한에서 거꾸로 정했고, 16장이 잰 값으로는 Enter 20명이 1,829바이트, Delta 40명이 646바이트라 한참 여유가 있다([16.3.9절](../part4-field/ch16-aoi.md#1639-묶어-보내기-한-통에-몇-명까지)).

그렇다면 **선로 위의 상한**은 8,192일까? 암호화를 켜면 모든 프레임이 겉봉(겉 헤더 6바이트)과 인증 태그(16바이트)를 더해 22바이트 커진다. 수신 필터는 선로를 보므로 상한이 달라야 한다.

```csharp
public static class SecureFrame
{
    /// <summary>봉인이 붙으면 겉 프레임은 안쪽보다 이만큼 길다. 수신 필터의 상한은 이 값을 봐야 한다.</summary>
    public const int MaxSize = PacketHeader.MaxFrameSize + ClientLinkCipher.Overhead;
```
*`SharedProtocol/ClientLinkSecurity.cs:189-192`*
`SecureFrame.MaxSize`는 8,192 + 22 = **8,214**다. 이 값이 수신 필터의 상한이 된다. 겉 헤더도 안쪽과 **똑같은 6바이트 배치**이기 때문에, 프레이밍 코드는 암호화가 있는지도 모른 채 같은 방식으로 길이를 읽는다. 봉인의 내용은 5장에서 다루고, 이 장은 "겉봉도 같은 헤더 모양을 쓴다"는 사실만 기억하면 된다.

### 4.3.3 패킷 ID 대역: 번호만 보고 누구의 것인지 안다

패킷 번호는 `enum PacketId : ushort`에 모여 있다. 파일 머리의 주석이 규칙 두 가지를 적는다.

```csharp
/// <summary>
/// 클라이언트와 서버가 주고받는 패킷의 번호다. 할당 규칙과 폐기 이력은 docs/network-protocol.md에 있다.
///
/// 규칙 두 가지만 지키면 된다.
///   1. 한 번 쓴 번호는 다시 쓰지 않는다. 폐기한 번호는 아래에 주석으로 남긴다.
///   2. 클라이언트는 모르는 번호를 받으면 무시한다. 그래야 서버가 먼저 새 패킷을 보내도 옛 클라이언트가 죽지 않는다.
/// </summary>
public enum PacketId : ushort
{
    /// <summary>
    /// 클라이언트 구간 암호화의 손교환. 이 둘만 평문으로 오간다 —
    /// 손교환이 끝난 뒤의 모든 프레임은 <see cref="SecureFrame"/> 안에 들어간다.
    /// </summary>
    SecureHandshakeRequest = 1000,
    SecureHandshakeResponse = 1001,

    LoginRequest = 1002,
    LoginResponse = 1003,
    ForceClose = 1005,

    /// <summary>끊긴 세션을 이어 붙인다. 로그인부터 다시 하지 않는다.</summary>
    ResumeRequest = 1006,
    ResumeResponse = 1007,

    FieldEnterResponse = 1101,
    LeaveFieldRequest = 1102,
    LeaveFieldResponse = 1103,
```
*`SharedProtocol/PacketId.cs:3-29`*
규칙 1("한 번 쓴 번호는 다시 쓰지 않는다")이 가장 중요하다. 이미 배포된 클라이언트가 그 번호를 옛 의미로 알고 있기 때문이다. 폐기한 번호는 지우지 않고 주석으로 남긴다. 실제로 `1202 WorldSnapshot`이 그렇게 남아 있다(맵 전체를 100ms마다 통째로 보내던 패킷으로, 16장이 말한 AOI 이전의 방식이다).

번호는 백 단위 **대역**으로 나눈다. 아래 그림은 코드에서 번호를 읽어 그린 지도다.

![패킷 ID 대역 지도. 1000~2399의 백 단위 대역에 쓰는 번호를 눈금으로 표시하고, 링크 전용과 Gateway 내부 번호를 구분한다](../images/ch04-id-bands.svg)

대역을 나눈 이유는 한 가지다. **번호만 보고 무슨 기능의 패킷인지** 알 수 있으면 로그를 읽을 때(`Id=1404`면 스킬 사용) 문서를 뒤질 필요가 없고, 새 기능이 늘 때 어디에 붙일지 고민하지 않는다. 전체 번호표와 폐기 이력은 [패킷 규약](../../docs/network-protocol.md) 5절에 있으므로 여기서는 베끼지 않는다.

번호 체계는 사실 **세 개**다. 보낼 수 있는 쪽이 서로 다르다.

| 종류 | enum | 번호 | 누가 보내나 | 선로에 나가나 |
| --- | --- | --- | --- | --- |
| 공개 패킷 | `PacketId` (56개) | 1000~2399 | 클라이언트와 Gateway | 예. 클라이언트 TCP |
| Gateway↔Field 링크 | `InternalFieldPacketId` (8개) | 2001~2030 | Gateway와 Field | 예. 서버 간 TCP 링크 |
| Gateway 내부 | `InternalPacketId` (4개) | 8012~8032 | Gateway 안의 스레드 | 아니오. 프로세스 안의 큐 |

뒤의 두 enum은 다음과 같다.

```csharp
public enum InternalFieldPacketId : ushort
{
    GatewayHello = 2001,
    FieldHello = 2002,
    ForwardMoveInput = 2010,
    ForwardPublicPacket = 2011,
    ForwardClientPacket = 2012,
    LinkPing = 2020,
    LinkPong = 2021,
    FieldTransferRequest = 2030,
}
```
*`SharedProtocol/InternalFieldPacketId.cs:3-13`*
```csharp
public enum InternalPacketId : ushort
{
    ClientDisconnected = 8012,
    TokenLookupResult = 8021,
    FieldAdmissionResult = 8031,
    FieldLeaveResult = 8032,
}

public static class PacketIdRange
{
    public const ushort InternalStart = 8000;
}
```
*`GatewayServer/Protocol/InternalPacketId.cs:3-14`*
`PacketIdRange.InternalStart = 8000`은 "이 번호 이상은 네트워크에서 올 수 없다"는 경계다. 디스패처가 이 경계로 위조를 거른다(4.3.6절). 링크 번호(2001~2030)에는 이런 경계 검사가 없다. 링크에 연결한 쪽은 이미 서버 간 인증(`InternalKey`)과 TLS를 통과했다고 믿기 때문이다(4.3.9절).

서버 사이의 통신이 전부 이 패킷 모양인 것은 아니다. Gateway가 Field에 입장을 요청하는 일은 HTTP JSON이고(10장), 채팅·파티 알림은 Redis Pub/Sub의 JSON이다(서명을 앞에 붙인 문자열이다). 이 장이 다루는 것은 **TCP 위의 6바이트 헤더 패킷** 두 길(클라이언트↔Gateway, Gateway↔Field)이다.

### 4.3.4 MemoryPack 직렬화

#### 왜 MemoryPack인가

이 저장소는 선택의 근거를 [패킷 규약](../../docs/network-protocol.md) 0절에 적었다. 장단점을 한눈에 정리하면 다음과 같다.

| 항목 | MemoryPack(이 저장소) | protobuf | JSON |
| --- | --- | --- | --- |
| 속도·할당 | 매우 빠르고 할당이 적다 | 빠르다 | 느리고 문자열 할당이 많다 |
| 크기 | 작다(헤더 포함 `MoveInput` 12바이트) | 작다(숫자는 가변 길이) | 크다(필드 이름이 매번 실린다) |
| 정의 방식 | C# 클래스에 속성을 붙인다 | `.proto` 스키마 파일 | 스키마 없음(클래스만) |
| 언어 | **C# 전용** | 거의 모든 언어 | 모든 언어 |
| 스키마 진화 | **약하다**(멤버 수가 늘면 옛 수신자가 예외) | **강하다**(번호로 필드를 찾고 모르는 필드는 건너뛴다) | 이름으로 찾아서 유연하다 |
| 사람이 읽기 | 불가능 | 불가능 | 가능 |

서버도 클라이언트도 C#이고 같은 `SharedProtocol` 프로젝트를 참조한다. 그래서 C# 전용이라는 약점이 이 프로젝트에서는 문제가 되지 않고, 객체를 거의 그대로 바이트로 쓰는 속도와 단순함을 얻는다. 대신 **스키마 진화를 사람이 지켜야 한다**. 그 규칙이 4.4절의 내용이다.

#### 속성과 소스 생성기

MemoryPack을 쓰려면 클래스에 `[MemoryPackable]`을 붙이고 `partial`로 선언한다. 컴파일할 때 소스 생성기가 `Serialize`와 `Deserialize` 코드를 **빌드 시점에** 만들어 같은 클래스에 끼워 넣는다. 실행 중에 리플렉션으로 필드를 훑지 않으므로 빠르다. 멤버마다 `[MemoryPackOrder(n)]`으로 번호를 명시하는 것이 이 저장소의 규약이다. 규약의 이유가 `Messages.cs`의 머리 주석에 있다.

```csharp
// MemoryPack은 [MemoryPackOrder]가 없으면 선언 순서로 배치를 정한다. 그러면 필드를 중간에 하나만
// 끼워 넣어도 그 뒤 전부가 밀려, 옛 클라이언트가 쓰레기 값을 조용히 읽는다(무성 파손).
// 그래서 모든 DTO의 모든 멤버에 번호를 명시한다. 상속받은 타입은 PacketBase의 0~2 다음인 3부터 센다.
//
// 규약: 새 필드는 항상 끝 번호로만 추가한다. 번호를 바꾸거나 지운 번호를 재사용하지 않는다.
// 자세한 것은 docs/network-protocol.md.
```
*`SharedProtocol/Messages.cs:6-11`*
번호를 안 붙이면 MemoryPack은 **선언 순서**로 배치를 정한다. 그러면 필드를 중간에 하나 끼워 넣는 순간 그 뒤 전부가 밀리고, 옛 클라이언트는 쓰레기 값을 **오류 없이** 읽는다. 이를 무성 파손(silent corruption)이라 한다. 그래서 모든 멤버에 번호를 박았다. 이 장은 이 규약이 정말 지켜졌는지 스크립트로 확인했다. `[MemoryPackable]` 클래스는 81개(전부 `SharedProtocol` 안), 공개 속성은 335개이고, **빠진 번호도 중복도 건너뜀도 없었다**(파생 클래스는 3부터, 나머지는 0부터 연속). 단 이것은 정규식으로 센 것이고 빌드가 강제하는 검사는 아니다(4.6절).

생성된 코드가 실제로 무엇을 하는지 한 번 보자. 아래는 이 장의 실험 복사본에서 `EmitCompilerGeneratedFiles`로 뽑아낸 `MoveInput`의 생성 코드를 발췌한 것이다(저장소에 있는 파일이 아니라서 줄 번호를 붙이지 않는다).

```csharp
// 생성 코드 발췌 (저장소 밖, 실험 복사본에서 뽑음)
writer.WriteUnmanagedWithObjectHeader(6, value.@TotalSize, value.@Id, value.@Type, value.@Sequence, value.@DirectionX, value.@DirectionY);

// 읽을 때
if (!reader.TryReadObjectHeader(out var count)) { ... }
if (count == 6)      { reader.ReadUnmanaged(out __TotalSize, out __Id, out __Type, out __Sequence, out __DirectionX, out __DirectionY); ... }
else if (count > 6)  { MemoryPackSerializationException.ThrowInvalidPropertyCount(typeof(MoveInput), 6, count); ... }
else                 { /* count가 6보다 작으면 count개만 읽고 나머지는 기본값 */ }
```

두 가지가 보인다. **첫째**, 맨 앞의 숫자 6(멤버 수)이 바이트 첫 칸에 실린다(4.3.1절의 `06`). **둘째**, 읽을 때 그 숫자가 받는 쪽 클래스의 멤버 수와 같으면 정상, **더 크면 예외**, **더 작으면 있는 만큼만 읽고 나머지는 기본값**이다. 이 세 줄이 호환성 규칙(4.4절)의 뿌리다.

#### 값은 어떻게 적히나

실제 바이트를 보면 감이 온다 [직접 실행]. 아래는 이 장이 직렬화해서 잰 크기다(헤더 포함, 4.7절 실습 6).

| 패킷 | 크기 | 비고 |
| --- | ---: | --- |
| `LeaveFieldRequest` | 6 B | 본문 없음. 헤더 6바이트가 전부다 |
| `LoginResponse` | 8 B | 헤더 + `short` 2바이트 |
| `MoveInput` | 12 B | 헤더 + `uint` 4 + `sbyte` 2 |
| `PlayerDeltaData` (위치만 바뀐 한 명) | 15 B | 헤더 없는 항목 하나. 16장의 값과 같다 |
| `LoginRequest` (토큰 "abc") | 25 B | 문자열이 붙으면 가변 길이 |
| `LoginRequest` (토큰 43자) | 65 B | 글자 수만큼 늘어난다 |
| `FieldEnterResponse` | 53 B | 필드 12개, 토큰 "token" |
| `EntityDelta` (엔티티 0개) | 46 B | 16장의 통 틀 값과 같다 |

문자열은 이렇게 적힌다. `LoginRequest { AccountId = 1, EnterFieldToken = "abc" }`의 바이트다.

```text
05 19 00 EA 03 04 | 01 00 00 00 00 00 00 00 | FC FF FF FF | 03 00 00 00 | 61 62 63
헤더 6바이트        AccountId (long, 8바이트)  ?             ?             "abc"(UTF-8)
```

`FC FF FF FF`는 리틀 엔디언 `int` −4이고 `03 00 00 00`은 3이다. 한글 두 글자 "한글"로 바꾸면 `F9 FF FF FF`(−7), `02 00 00 00`(2), 이어서 UTF-8 6바이트가 나왔다. 이 값들로 미루어 앞의 `int`는 **UTF-8 바이트 수를 비트 반전한 값**(~3 = −4, ~6 = −7)이고 뒤의 `int`는 **글자 수**라고 읽힌다. 이 해석은 바이트에서 추정한 것이지 MemoryPack 문서에서 확인한 것이 아니다. 요점은 문자열이 **길이 접두사 + 바이트**라는 것이다. 프레임 전체와 똑같은 원리가 한 겹 안쪽에서도 쓰인다. 그리고 그 길이 값도 클라이언트가 보낸 것이므로 믿을 수 없다(4.5절에서 거짓말을 시험한다).

#### 직렬화에서 조심할 세 가지

**① 정적 타입이 곧 직렬화 대상이다.** MemoryPack은 컴파일 시점의 변수 타입으로 직렬화한다. `PacketBase asBase = new MoveInput{...}`처럼 부모 타입 변수로 직렬화하면 파생 필드가 통째로 빠진다. 이 장이 재 봤더니 같은 객체가 **6바이트**(부모 타입으로)와 **12바이트**(구체 타입으로)로 나왔다. 클라이언트는 이 6바이트짜리 껍데기를 오류 없이 읽고 빈 객체로 취급한다. 그래서 시야 패킷을 받는 인터페이스는 일부러 제네릭이다.

```csharp
/// <summary>
/// AOI 패킷을 받아 세션 큐에 넣어 주는 쪽. Field 루프가 구현한다.
///
/// 반드시 제네릭이어야 한다. MemoryPack은 컴파일 시점의 타입 <typeparamref name="T"/>로 직렬화하므로,
/// 여기를 <c>PacketBase</c>로 받으면 파생 타입의 필드가 통째로 빠진 6바이트짜리 껍데기가 나간다.
/// 클라이언트는 그것을 조용히 "빈 EntityEnter"로 읽는다 — 오류 하나 없이 화면만 비는 종류의 버그다.
/// </summary>
public interface IAoiPacketSink
{
    void QueueAoiPacket<T>(PlayerState viewer, T message, PacketId id) where T : PacketBase;
}
```
*`FieldServer/World/AoiPublisher.cs:5-15`*
**② `Nullable<T>`는 구조체째로 적힌다.** 값 형식 `int?`는 비어 있어도 8바이트를 쓴다. 16장이 이 사실로 "바뀐 필드 비트마스크" 설계를 버리고 중첩 객체의 `null`(1바이트)을 택했다는 이야기를 했다([16.3.8절](../part4-field/ch16-aoi.md#1638-패킷-모양과-15바이트)).

**③ 배열은 통째로 적힌다.** `byte[]`는 길이와 상관없이 배열 전체를 쓴다. Field가 빌려 쓴 풀의 배열은 요청한 길이보다 클 수 있어서, 예전에는 남는 부분까지 링크로 나갔다. 그 문제를 푼 것이 4.3.9절의 손으로 짠 프레임이다.

---

### 4.3.5 수신 필터: 헤더를 읽고, 길이를 믿어 보고, 본문을 모은다

이제 4.2.1절의 그림을 코드로 보자. Gateway는 SuperSocketLite 위에서 돈다. 라이브러리는 `FixedHeaderReceiveFilter<T>`라는 틀을 제공한다. **고정 크기 헤더**를 먼저 모은 뒤 우리가 만든 함수에게 "이 헤더가 말하는 본문 길이가 얼마인가"를 묻고, 그만큼 본문이 모이면 패킷 하나를 만드는 방식이다. 서버가 이 필터를 쓰도록 연결하는 곳은 생성자 한 줄이다.

```csharp
        : base(new DefaultReceiveFilterFactory<PacketReceiveFilter, NetworkPacket>())
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:63`*
필터 본체는 50줄이 안 된다.

```csharp
// 고정 크기 헤더를 먼저 읽어 바디 길이를 파악하는 수신 필터.
public sealed class PacketReceiveFilter : FixedHeaderReceiveFilter<NetworkPacket>
{
    public PacketReceiveFilter()
        : base(PacketHeader.Size)
    {
    }

    protected override int GetBodyLengthFromHeader(ReadOnlySequence<byte> header)
    {
        Span<byte> buffer = stackalloc byte[PacketHeader.Size];
        header.CopyTo(buffer);

        var totalSize = BinaryPrimitives.ReadUInt16LittleEndian(
            buffer.Slice(PacketHeader.MemoryPackStartPos, 2));

        // 헤더 크기보다 작은 TotalSize는 손상된 헤더다. 음수를 돌려주면 SuperSocketLite 의
        // ValidateBodyLength 가 필터를 오류 상태로 만들고 세션을 끊는다 — 프레이밍이 어긋난 채 계속 읽지 않는다.
        //
        // 상한이 봉인된 프레임 기준이다. 봉인은 안쪽 프레임에 헤더 6바이트와 인증 태그 16바이트를
        // 더하므로, 상한을 안쪽 기준으로 두면 가장 큰 시야 패킷이 봉인되는 순간 프레이밍이 무너진다.
        if (totalSize < PacketHeader.Size || totalSize > SecureFrame.MaxSize)
            return -1;

        return totalSize - PacketHeader.Size;
    }
```
*`GatewayServer/Networking/PacketReceiveFilter.cs:12-37`*
- **13~18행**: 헤더 크기로 `PacketHeader.Size`(6)를 넘긴다. 라이브러리는 이 숫자만큼의 바이트가 모일 때까지 우리 함수를 부르지 않는다.
- **22~23행**: 헤더는 `ReadOnlySequence<byte>`로 온다. 이것은 여러 조각의 메모리를 이어 붙인 것일 수 있다. 헤더가 TCP 조각 둘에 걸쳐 도착해도 라이브러리가 이어 붙여 주고, 코드는 스택의 6바이트 배열(`stackalloc`)에 복사해서 읽는다. 할당이 없다.
- **25~26행**: `TotalSize`를 읽는다. 헤더 안의 위치(`MemoryPackStartPos`, 1)에서 2바이트를 리틀 엔디언으로 읽는다.
- **33~34행**: `TotalSize`가 6보다 작거나 `SecureFrame.MaxSize`(8,214)보다 크면 **−1을 돌려준다**. 주석이 이유를 적었다. 음수를 돌려주면 라이브러리가 필터를 오류 상태로 만들고 세션을 끊는다. 프레이밍이 어긋난 채로 계속 읽으면 그 뒤 바이트를 전부 엉뚱한 자리에서 자르게 되므로 **살릴 방법이 없다**.
- **36행**: 정상이면 `totalSize − 6`, 즉 본문 길이를 돌려준다.

본문이 모이면 라이브러리가 다음 함수를 부른다.

```csharp
    protected override NetworkPacket ResolveRequestInfo(ReadOnlySequence<byte> header, ReadOnlySequence<byte> body)
    {
        var data = new byte[header.Length + body.Length];

        header.CopyTo(data);
        if (!body.IsEmpty)
        {
            body.CopyTo(data.AsSpan((int)header.Length));
        }

        return new NetworkPacket(data);
    }
```
*`GatewayServer/Networking/PacketReceiveFilter.cs:39-50`*
헤더와 본문을 **새 배열 하나**에 이어 붙여 `NetworkPacket`을 만든다. 이후 모든 층이 이 `Data` 배열(헤더 + 본문)을 그대로 쓴다. 한 가지 짚고 가자. 패킷마다 `new byte[...]`가 일어난다. 클라이언트 쪽 입구는 초당 패킷 수가 많지 않아 이렇게 두었고, 초당 수천 개가 오가는 서버 간 링크는 버퍼를 되쓰는 `PacketFrameBuffer`를 따로 만들었다(4.3.9절). 같은 프레이밍을 두 곳에서 다르게 구현한 셈이어서, 읽는 사람은 두 구현을 구분해서 읽어야 한다.

필터의 상태를 그림으로 그리면 다음과 같다. 상태는 사실 둘뿐이다.

```mermaid
stateDiagram-v2
  [*] --> 헤더대기
  헤더대기 --> 헤더대기: 6바이트 미만이라 더 기다린다
  헤더대기 --> 오류: TotalSize가 6 미만이거나 8214 초과 (−1)
  헤더대기 --> 본문대기: 6바이트 도착 · 본문 길이 = TotalSize − 6
  본문대기 --> 본문대기: 본문이 덜 왔다
  본문대기 --> 헤더대기: 본문 도착 · NetworkPacket 하나 완성
  오류 --> [*]: 세션 종료 (ProtocolError)
```

**실험으로 확인한다 [직접 실행].** 저장소의 `PacketReceiveFilter`를 복사해 SuperSocketLite 서버에 붙이고 실제 TCP 연결로 바이트를 보냈다(4.7절 실습 2). `TotalSize`로 쓰는 값만 바꿨다.

| 보낸 것 | 서버가 받은 요청 | 서버의 반응 |
| --- | --- | --- |
| 12바이트 패킷 2개를 한 번의 write로 | 2건 | 연결 유지 |
| 12바이트 패킷 하나를 **1바이트씩** 15ms 간격으로 | 1건 | 연결 유지 |
| 12바이트 패킷 + 다음 패킷의 앞 5바이트 | 1건 (뒤 5바이트는 대기) | 연결 유지 |
| 헤더 6바이트 중 3바이트만 | 0건 | 연결 유지(기다린다) |
| `TotalSize`=100이라 쓰고 20바이트만 | 0건 | 연결 유지(본문을 기다린다) |
| `TotalSize`=0 또는 5 | 0건 | **ProtocolError로 끊김** |
| `TotalSize`=6 (본문 0바이트) | 1건 (6바이트) | 연결 유지 |
| `TotalSize`=4000, 8192, 8193, 8200, 8213 (전체 전송) | 각 1건 | 연결 유지 |
| `TotalSize`=**8214** (전체 전송) | 0건 | **ProtocolError로 끊김** |
| `TotalSize`=8215, 65535 | 0건 | ProtocolError로 끊김 |
| 번호 9999 (정의되지 않은 번호, 길이는 정상) | 1건 | 연결 유지(필터는 번호를 모른다) |

앞의 세 줄이 4.2.1절 그림의 증명이다. 패킷이 몇 개든 어떻게 쪼개 보내든 같은 패킷이 나온다. 뒤쪽 줄에서 **두 가지 놀라운 점**이 보인다.

**첫째, 길이를 거짓으로 말하고 멈추면 서버는 기다린다.** 필터에는 시간 제한이 없다. 헤더 3바이트만 보내고 멈추거나 "나는 100바이트를 보낼 거야"라고 쓰고 20바이트에서 멈춰도 연결이 그대로 열려 있다. 로그인 전에는 `AuthTimeoutMonitor`가 10초 뒤에 끊는다(10장). 하지만 **로그인한 뒤에 같은 짓을 하면** 이 장이 조사한 범위에서는 막는 코드를 찾지 못했다. 서버 설정에도 유휴 세션 정리가 없다(`GatewayServer` 소스와 설정에서 `Idle`을 검색했지만 나오지 않았다). 이 부분은 코드를 읽어 도출한 것이고 Gateway에 직접 시험하지는 않았다(4.6절 약점 4).

**둘째, 필터의 상한(8,214)과 라이브러리의 상한이 한 칸 어긋난다.** 필터 코드는 `totalSize > SecureFrame.MaxSize`일 때만 거절하므로 8,214는 통과시킬 의도다. 그런데 **8,214바이트 프레임이 ProtocolError로 끊겼다.** 같은 실험에서 서버 설정의 `MaxRequestLength`를 1 늘렸더니 8,214가 통과했다. 이 설정은 Gateway가 `MaxRequestLength + ClientLinkCipher.Overhead`(8,192 + 22 = 8,214)로 정하는 값이다.

```csharp
    private IServerConfig BuildNetworkConfig() => new ServerConfig
    {
        Name = _options.Name,
        Ip = "Any",
        Port = _options.Port,
        Mode = SocketMode.Tcp,
        MaxConnectionNumber = _options.MaxConnectionNumber,
        // 봉인된 프레임은 안쪽보다 길다. 설정값은 게임 프레임의 상한을 뜻하므로 여기서 겉봉만큼 더한다 —
        // 그러지 않으면 가장 큰 시야 패킷이 봉인되는 순간 SuperSocketLite 가 그 세션을 끊는다.
        MaxRequestLength = _options.MaxRequestLength + ClientLinkCipher.Overhead,
        ReceiveBufferSize = _options.ReceiveBufferSize,
        SendBufferSize = _options.SendBufferSize,
    };
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:130-142`*
SuperSocketLite는 요청 길이가 `MaxRequestLength` **이상**이면 거절하는 것으로 보인다(8,213 통과, 8,214 거절은 실험으로 확인했고, 비교 연산이 `>=`라는 해석은 이 결과에서 추정한 것이다). 그래서 안쪽 프레임이 정확히 8,192바이트인 봉인 프레임(선로에서 8,214바이트)은 클라이언트에서 Gateway로 가는 방향에서 거절된다. 클라이언트가 보내는 패킷은 이동·채팅처럼 작아서 실제로는 영향이 없지만 **주석이 약속한 경계와 실제 경계가 한 칸 다르다**. 경계 값은 이렇게 실험으로 재 봐야 드러난다.

### 4.3.6 서버 이벤트와 디스패처: 번호는 알지만 본문은 열지 않는다

필터가 만든 `NetworkPacket`은 SuperSocketLite의 `NewRequestReceived` 이벤트로 올라온다. 이 이벤트의 처리가 `OnPacketReceived`다. 암호화(5장)에 관한 부분은 5장이 다루고, 여기서는 이 장의 관점으로 읽는다.

```csharp
        // 손교환이 끝난 연결은 봉인된 프레임만 보낸다. 봉인을 여기서 풀어 안쪽 프레임을 그대로 태운다 —
        // 그 아래(처리기·유입 제한·위조 검사)는 암호화가 있는지조차 알 필요가 없다.
        if (session.Cipher is { } cipher)
        {
            byte[] opened = [];
            if (!SecureFrame.IsSealed(packet.Data) || !cipher.TryOpen(packet.Data, out opened))
            {
                // 위조이거나 순서가 어긋났다. 어느 쪽이든 이 연결의 상태는 더 믿을 수 없다.
                _logger.LogWarning("세션 {SessionId} 봉인 해제 실패 — 종료", session.SessionID);
                session.Close();
                return;
            }
            packet = new NetworkPacket(opened) { SessionId = session.SessionID };
            _dispatcher.Enqueue(packet);
            return;
        }

        if (PacketHeader.ReadId(packet.Data) == (ushort)PacketId.SecureHandshakeRequest)
        {
            if (!_addressGuard.AllowHandshake(session.CountedAddress ?? AddressOf(session)))
            {
                _logger.LogWarning("세션 {SessionId} 손교환 횟수 상한 초과 — 종료", session.SessionID);
                session.Close();
                return;
            }
            if (!_clientLink.TryComplete(session, packet.Data)) session.Close();
            return;
        }

        // 암호화를 켠 Gateway 는 손교환 전의 다른 패킷을 받지 않는다. 받아 주면 중간자가 손교환을
        // 지우는 것만으로 평문으로 되돌릴 수 있다.
        if (_clientLink.Enabled)
        {
            _logger.LogWarning("세션 {SessionId} 손교환 없이 패킷 전송 — 종료", session.SessionID);
            session.Close();
            return;
        }

        packet.SessionId = session.SessionID;
        _dispatcher.Enqueue(packet);
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:190-229`*
세 갈래다. (1) **봉인된 연결**이면 받은 프레임이 봉인된 것이어야 하고, 풀리지 않으면 즉시 끊는다. 풀린 안쪽 프레임은 새 `NetworkPacket`으로 만들어 디스패처로 보낸다. 봉인을 푸는 함수는 안쪽 프레임의 `TotalSize`가 실제 길이와 같은지도 검사한다(`ClientLinkSecurity.cs:172-173`). (2) **손교환 요청**이면 손교환을 마친다. (3) **암호화를 켠 Gateway**가 손교환 없이 오는 다른 패킷을 받으면 끊는다. 위 주석대로 받아 주면 중간자가 손교환을 지우는 것만으로 평문으로 되돌릴 수 있기 때문이다. 이 세 검사를 통과한 `NetworkPacket`만 `_dispatcher.Enqueue`로 간다.

디스패처는 세션 ID의 해시로 **샤드**(전용 스레드 + 큐)를 고르고, 한 세션의 패킷은 늘 같은 스레드에서 차례로 처리한다([10.2.3절](../part3-entry/ch10-gateway-field-entry.md#1023-gateway-안의-스레드)). 스레드가 큐에서 패킷을 꺼내 처리하는 루프가 `Run`이다.

```csharp
    private void Run(BlockingCollection<NetworkPacket> queue)
    {
        foreach (var packet in queue.GetConsumingEnumerable())
        {
            try
            {
                var id = PacketHeader.ReadId(packet.Data);

                // 내부 전용 ID를 네트워크로 보낸 위조 패킷.
                if (!packet.IsInternal && id >= PacketIdRange.InternalStart)
                {
                    _logger.LogWarning("내부 전용 패킷 위조 Id={PacketId} Session={SessionId} — 종료", id, packet.SessionId);
                    _connections.Close(packet.SessionId);
                    continue;
                }

                // 유입 제한은 처리기 앞에서 본다. 여기서 버리면 Field 게임 루프와 DB까지 가는 비용이 아예 없다.
                if (!packet.IsInternal && !_rateLimiter.Allow(packet.SessionId, id))
                {
                    if (_rateLimiter.ShouldClose(packet.SessionId)) _connections.Close(packet.SessionId);
                    continue;
                }

                if (_handlers.TryGetValue(id, out var handler))
                {
                    handler(packet);
                    _metrics.PacketProcessed();
                    // 접속이 끊긴 세션의 버킷은 여기서 버린다. 처리기가 먼저 정리를 끝낸 뒤라야 안전하다.
                    if (id == (ushort)InternalPacketId.ClientDisconnected) _rateLimiter.Forget(packet.SessionId);
                }
                else
                {
                    // 게이트웨이가 모르는 ID = 프로토콜 위반. 방치하지 않고 끊는다.
                    _logger.LogWarning("처리기가 없는 패킷 Id={PacketId} Session={SessionId} — 종료", id, packet.SessionId);
                    _connections.Close(packet.SessionId);
                }
            }
            catch (Exception ex)
            {
                // 예외가 난 세션은 처리 상태를 신뢰할 수 없다. 종료가 가장 안전한 복구다.
                _logger.LogError(ex, "패킷 처리 중 예외 — 세션 {SessionId} 종료", packet.SessionId);
                _connections.Close(packet.SessionId);
            }
        }
    }
```
*`GatewayServer/Networking/PacketDispatcher.cs:130-174`*
이 45줄이 "클라이언트가 보낸 번호를 어떻게 다루는가"의 전부다. 순서대로 판단이 갈린다.

```mermaid
flowchart TD
  A["패킷 꺼냄<br/>id = ReadId(Data)"] --> B{"네트워크에서 온 패킷이고<br/>id가 8000 이상인가"}
  B -- 예 --> X1["내부 전용 패킷 위조<br/>세션 종료"]
  B -- 아니오 --> C{"속도 제한을<br/>통과했나"}
  C -- 아니오 --> X2["조용히 버림<br/>누적 위반이 200이면 종료"]
  C -- 예 --> D{"id의 처리기가<br/>등록돼 있나"}
  D -- 아니오 --> X3["처리기 없는 패킷<br/>세션 종료"]
  D -- 예 --> E["handler(packet)<br/>본문은 여기서 처음 열린다"]
  E -- 예외 --> X4["패킷 처리 중 예외<br/>세션 종료"]
  E -- 정상 --> F["다음 패킷"]
```

- **139~144행, 위조 검사.** `!packet.IsInternal`은 "네트워크에서 온 패킷"이라는 뜻이다. 내부 패킷(접속 해제 통지, Redis 결과)은 서버가 직접 만들어 큐에 넣으므로 8,000 이상이 정상이다. 같은 번호가 네트워크에서 오면 위조다. 검사는 **번호가 크다**만 본다.
- **147~151행, 속도 제한.** 처리기를 찾기 **전에** 본다. 여기서 버리면 Field 게임 루프와 DB까지 가는 비용이 아예 없다. 종류별 한도와 버킷은 [14.4.2절](../part4-field/ch14-map-movement.md#1442-gateway-1차-검증과-속도-제한)과 [패킷 규약](../../docs/network-protocol.md) 7절이 다룬다.
- **153~165행, 처리기 찾기.** `_handlers`는 `Dictionary<ushort, Action<NetworkPacket>>`다. 번호가 열쇠이고 처리기가 값이다. 등록은 서버 시작 때 한 번이고 이후 읽기만 하므로 잠금이 없다. **없는 번호는 프로토콜 위반이다.** 클라이언트가 보낼 수 있는 번호는 서버가 전부 알고 있어야 하므로, 모르는 번호는 위조이거나 손상이라고 보고 끊는다.
- **167~172행, 마지막 방어선.** 처리기 안에서 예외(깨진 본문의 `MemoryPackSerializationException` 포함)가 나면 그 세션을 끊는다. 주석이 이유를 적었다. 예외가 난 세션은 처리 상태를 신뢰할 수 없다.

**실험으로 확인한다 [직접 실행].** 저장소의 `PacketReceiveFilter`, `PacketDispatcher`, `ClientConnectionRegistry`, `SessionRateLimiter`를 복사해 **처리기만 `MoveInput` 하나로 만든 미니 Gateway**를 띄우고 실제 TCP 연결로 바이트를 보냈다(4.7절 실습 2). 결과는 4.5절에 표로 모은다.

### 4.3.7 처리기 안의 검증: 프레임이 맞아도 값은 거짓일 수 있다

디스패처가 본문을 열지 않으므로 본문의 값을 믿을 수 있는지는 처리기가 판단한다. 이동 입력 처리기를 보자.

```csharp
    private void Handle(NetworkPacket packet)
    {
        var user = _users.Find(packet.SessionId);
        if (user is null || !_admissions.IsActive(packet.SessionId, out var admissionId)) return;
        var input = MemoryPackSerializer.Deserialize<MoveInput>(packet.Data);
        if (input is null || input.DirectionX is < -1 or > 1 || input.DirectionY is < -1 or > 1) return;
        _field.ForwardMoveAsync(packet.SessionId, admissionId, input, CancellationToken.None)
            .Observe(logger, "move input forwarding");
    }
```
*`GatewayServer/Handlers/MoveInputHandler.cs:17-25`*
20행은 세션이 로그인했고 입장이 활성인지 본다(둘 다 아니면 조용히 무시). 21행이 처음으로 `MoveInput`을 **역직렬화**한다. 22행은 방향이 −1, 0, +1이 아니면 버린다. 클라이언트가 보낸 `sbyte` 두 칸은 −128~127을 마음대로 담을 수 있기 때문이다. 이 검사가 없으면 방향 벡터가 (127, 127)인 입력이 Field로 흘러간다. 프레임이 정상이어도(길이도 번호도 맞아도) **값은 거짓일 수 있다**는 것이 이 줄의 교훈이다. 14장이 이 뒤로 이어지는 검증을 다룬다.

프로토콜 버전을 보는 곳은 이동 처리기가 아니라 로그인 처리기다.

```csharp
    /// <summary>
    /// 헤더에 실린 프로토콜 버전을 본다. 다르면 강제 업데이트를 알리고 끊는다 —
    /// 배치가 다른 패킷을 계속 읽으면 쓰레기 값을 조용히 믿게 된다.
    /// </summary>
    private bool AcceptProtocolVersion(string sessionId, NetworkPacket packet)
    {
        if (PacketHeader.ReadVersion(packet.Data) == PacketHeader.ProtocolVersion) return true;
        _logger.LogWarning("프로토콜 버전 불일치 Session={SessionId} Client={ClientVersion} Server={ServerVersion}",
            sessionId, PacketHeader.ReadVersion(packet.Data), PacketHeader.ProtocolVersion);
        Reply(sessionId, GatewayErrorCode.ProtocolVersionMismatch);
        Notify(sessionId, GatewayErrorCode.ProtocolVersionMismatch);
        _connections.Close(sessionId);
        return false;
    }
```
*`GatewayServer/Handlers/LoginHandler.cs:207-220`*
`ReadVersion`은 5번 바이트를 읽는다. 다르면 `ProtocolVersionMismatch`(1008)로 응답하고 `ForceClose`를 보낸 뒤 연결을 끊는다. **로그인(`LoginRequest`)과 재개(`ResumeRequest`) 두 패킷만** 이 검사를 한다. 이후 패킷은 같은 연결, 같은 클라이언트가 보내므로 매번 볼 이유가 없다는 설계다(4.4절).

### 4.3.8 송신 경로: 직렬화, 헤더 쓰기, 세션 큐

서버가 클라이언트에게 보내는 길은 늘 같은 세 걸음이다. 처리기가 응답 객체를 **직렬화**하고, **헤더를 쓰고**, 연결 레지스트리에 **맡긴다**. 퇴장 응답이 가장 짧은 예다.

```csharp
    private void Send(string sessionId, GatewayErrorCode result)
    {
        var response = new LeaveFieldResponse { Result = (short)result };
        var data = MemoryPackSerializer.Serialize(response);
        PacketHeader.Write(data, PacketId.LeaveFieldResponse);
        connections.Send(sessionId, data);
    }
```
*`GatewayServer/Handlers/LeaveFieldHandler.cs:33-39`*
36행 직렬화, 37행 헤더 쓰기, 38행 송신이다. 클라이언트의 이동 입력 송신(4.3.1절)과 모양이 똑같다. 레지스트리의 `Send`는 세션을 찾아 세션의 `SendFrame`에 넘긴다.

```csharp
    public void Send(string sessionId, byte[] data)
    {
        if (!_sessions.TryGetValue(sessionId, out var entry))
        {
            return;
        }

        try
        {
            // 봉인 순번 발급부터 송신 큐 등록까지 세션별로 직렬화한다.
            entry.Session.SendFrame(data);
        }
        catch (Exception ex)
        {
            // 전송 타임아웃 등이 발생할 수 있다.
            _logger.LogError(ex, "세션 {SessionId} 전송 실패", sessionId);
            entry.Session.SendEndWhenSendingTimeOut();
            entry.Session.Close();
        }
    }
```
*`GatewayServer/Networking/ClientConnectionRegistry.cs:46-65`*
```csharp
    // 암호문 순번과 실제 송신 큐 순서는 같아야 한다. Seal 안의 잠금만으로는 두 호출 사이의 추월을 막지 못한다.
    internal void SendFrame(byte[] data)
    {
        lock (_sendGate)
        {
            if (_closed) return;
            QueueFrame(Cipher is { } cipher ? cipher.Seal(data) : data);
        }
    }

    protected virtual void QueueFrame(byte[] data) => Send(data, 0, data.Length);
```
*`GatewayServer/Networking/ClientSession.cs:32-42`*
`SendFrame`이 세션별 잠금(`_sendGate`) 안에서 **봉인(순번 발급)과 송신 큐 등록을 함께** 한다. 주석이 이유를 적었다. 암호문의 순번과 실제 큐의 순서가 같아야 한다. 봉인 안의 잠금만으로는 두 호출 사이의 추월을 막지 못하므로 한 겹 바깥에서 묶었다. 봉인되지 않은 연결이면 `Cipher`가 null이라 데이터가 그대로 나간다. `QueueFrame`은 SuperSocketLite의 `Send`로 바이트를 넘길 뿐이다. 실패하면(전송 시간 초과 등) `Registry.Send`가 로그를 남기고 세션을 닫는다.

```mermaid
sequenceDiagram
  autonumber
  participant H as 처리기<br/>(LeaveFieldHandler)
  participant R as ClientConnectionRegistry
  participant S as ClientSession
  participant L as SuperSocketLite<br/>송신 큐
  H->>H: MemoryPackSerializer.Serialize
  H->>H: PacketHeader.Write(길이·번호·버전)
  H->>R: Send(sessionId, data)
  R->>S: SendFrame(data)
  Note over S: _sendGate 잠금 안에서<br/>(봉인이면 Seal로 순번 발급)
  S->>L: QueueFrame → Send(data)
  Note over R: 예외가 나면 로그를 남기고<br/>세션을 닫는다
```

클라이언트(TestClient)의 송신은 훨씬 단순하다. 모든 송신에 잠금 하나를 걸고, 봉인이 켜져 있으면 봉인한 뒤 스트림에 쓴다(`GatewayClient.cs:276-288`). 이 저장소의 송신 큐에는 **상한 설정이 없다**(`BuildNetworkConfig`에 송신 큐 관련 값이 없다). 클라이언트가 느리면 큐가 쌓일 수 있는데, 그 이야기는 [26장](../part6-concurrency/ch26-actor-queue-backpressure.md)이 맡는다.

### 4.3.9 공개 패킷과 내부 패킷: Field가 만든 바이트가 클라이언트에 닿기까지

앞의 송신은 Gateway가 **스스로 만든** 응답(로그인 응답, 퇴장 응답 등)의 길이다. 이동·전투·시야처럼 **Field가 만든** 패킷은 다른 길을 탄다. Field는 클라이언트용 패킷을 완성된 바이트로 만들어 Gateway에 넘기고, Gateway는 그것을 해석하지 않고 클라이언트에게 내보낸다. 이 길에는 위험이 하나 있다. **Field가 만든 바이트가 그대로 클라이언트에게 나간다**는 점이다. 그래서 세 겹의 장치가 있다.

**① Field가 직렬화하고 큐에 싣는다.** `FieldRuntime`이 받은 패킷을 큐에 쌓는 곳이다.

```csharp
    private void QueuePublic<T>(PlayerState player, T message, PacketId packetId) where T : PacketBase
    {
        if (_publicPackets.Count >= MaxPendingPublicPackets) { ReportRejected("public packet"); return; }
        // 프레임 상한을 넘는 패킷은 버린다. 예전에는 여기서 예외가 나 그 맵의 링크 전체가 끊겼다.
        // 나눠 보내는 것은 만드는 쪽(AoiPublisher)의 몫이고, 여기는 그것이 실패했을 때의 마지막 방어선이다.
        if (!_publicFrame.TryWrite(message, (ushort)packetId, out var frame))
        {
            _metrics.PacketOversized();
            _logger.LogError("Dropped an oversized packet. Id={PacketId}", packetId);
            return;
        }

        // 직렬화 버퍼는 게임 루프 하나만 쓰므로 계속 되쓰고, 큐에 실을 사본만 풀에서 빌린다.
        // 빌린 배열은 요청한 길이보다 클 수 있어 길이를 함께 들고 다닌다 — 링크로는 그 길이만 나간다.
        var buffer = ArrayPool<byte>.Shared.Rent(frame.Length);
        frame.Span.CopyTo(buffer);
        _metrics.SnapshotSent(frame.Length);
        _pendingBySession[player.Admission.AdmissionId] = _pendingBySession.GetValueOrDefault(player.Admission.AdmissionId) + 1;
        _publicPackets.Enqueue(new RoutedPublicPacket(player.Admission.GatewayInstanceId, player.Admission.SessionId,
            player.Admission.AdmissionId, player.RouteEpoch, buffer, frame.Length, _time.GetTimestamp()));
    }
```
*`FieldServer/World/FieldRuntime.cs:1479-1499`*
세 가지를 볼 수 있다. 큐가 가득 차면 버린다(1481행). 프레임 상한을 넘는 패킷은 **버리고 지표를 올린다**(1484~1489행). 예전에는 여기서 예외가 나서 그 맵의 링크 전체가 끊겼다고 주석이 적는다. 그리고 직렬화 버퍼는 게임 루프 하나만 쓰므로 되쓰고, 큐에 실을 **사본만** 풀에서 빌린다(1493~1494행). 빌린 배열은 요청한 길이보다 클 수 있어 길이를 함께 들고 다닌다(1498행). 직렬화 담당 `PacketFrameBuffer.TryWrite`는 다음과 같다.

```csharp
    public bool TryWrite<T>(T message, ushort packetId, out ReadOnlyMemory<byte> frame) where T : PacketBase
    {
        _written = 0;
        MemoryPackSerializer.Serialize(this, message);
        if (_written is < PacketHeader.Size or > PacketHeader.MaxFrameSize) { frame = default; return false; }
        var span = _buffer.AsSpan(0, _written);
        PacketHeader.Write(span, PacketId.MoveInput);
        PacketHeader.WriteId(span, packetId);
        frame = Frame;
        return true;
    }
```
*`SharedProtocol/PacketFrameBuffer.cs:43-53`*
작은 이상한 점이 하나 있다. 49행은 `PacketHeader.Write(span, PacketId.MoveInput)`으로 번호 자리에 **일단 `MoveInput`을 쓰고**, 50행이 `WriteId`로 진짜 번호를 덮어쓴다. `PacketHeader.Write`가 `PacketId` enum만 받는데, 링크 번호(`InternalFieldPacketId`)는 다른 enum이라서 길이와 버전을 쓰려고 아무 번호나 넣은 것이다. 동작에는 문제가 없지만 읽는 사람을 헷갈리게 하는 자리다(4.6절).

**② 손으로 짠 프레임에 담아 링크로 보낸다.** Field가 만든 클라이언트용 패킷(예: 46바이트 `EntityDelta`)은 Gateway에게 갈 때 **한 겹 더 싸인다.** 이때 MemoryPack을 쓰지 않고 배치를 **손으로** 짠다.

```csharp
/// <code>
/// [0]      MemoryPack 자리 표시(PacketHeader 와 같은 규약)
/// [1..3)   TotalSize (u16)
/// [3..5)   PacketId  (u16) = InternalFieldPacketId.ForwardPublicPacket
/// [5]      ProtocolVersion (u8)
/// [6..22)  AdmissionId (Guid 16바이트)
/// [22..30) RouteEpoch (i64)
/// [30]     SessionId 길이 (u8)
/// [31..]   SessionId (UTF8)
/// [..끝]   클라이언트 패킷 바이트 — 길이는 TotalSize 가 정한다
/// </code>
```
*`SharedProtocol/ForwardPublicFrame.cs:18-28`*
왜 손으로 짜는가. `byte[]`를 MemoryPack 필드로 두면 배열을 **통째로** 쓰기 때문이다. 시야 패킷 버퍼를 `ArrayPool`에서 빌리면 요청한 길이보다 큰 배열이 오고, 남는 부분까지 링크로 나갔다. 길이를 직접 다루면 빌린 배열의 앞 N바이트만 담을 수 있다. 4.3.4절 "조심할 세 가지 ③"의 해결이다. 쓰는 코드는 다음과 같다.

```csharp
    public static void Write(Span<byte> destination, string sessionId, string admissionId, long routeEpoch,
        ReadOnlySpan<byte> publicPacket)
    {
        var sessionIdBytes = SessionIdByteCount(sessionId);
        if (sessionIdBytes > MaxSessionIdBytes) throw new ArgumentOutOfRangeException(nameof(sessionId), "Session id is too long for a link frame.");
        if (destination.Length != FrameSize(sessionIdBytes, publicPacket.Length))
            throw new ArgumentOutOfRangeException(nameof(destination), "Forward frame buffer does not match the frame size.");

        PacketHeader.Write(destination, PacketId.MoveInput);
        PacketHeader.WriteId(destination, (ushort)InternalFieldPacketId.ForwardPublicPacket);
        if (!Guid.ParseExact(admissionId, "N").TryWriteBytes(destination.Slice(AdmissionIdOffset, AdmissionIdSize)))
            throw new ArgumentException("Admission id could not be written.", nameof(admissionId));
        BinaryPrimitives.WriteInt64LittleEndian(destination[RouteEpochOffset..], routeEpoch);
        destination[SessionIdLengthOffset] = (byte)sessionIdBytes;
        Encoding.UTF8.GetBytes(sessionId, destination.Slice(FixedSize, sessionIdBytes));
        publicPacket.CopyTo(destination[(FixedSize + sessionIdBytes)..]);
    }
```
*`SharedProtocol/ForwardPublicFrame.cs:56-72`*
61행이 길이를 검사한다. 대상 버퍼는 계산한 프레임 크기와 **정확히 같아야** 한다. 그 길이가 곧 헤더의 `TotalSize`가 되기 때문이다. 64~65행은 4.3.1절의 헤더 쓰기이고, 번호 자리에는 4.3.9절 ①과 같은 이유로 `MoveInput`을 썼다가 `ForwardPublicPacket`(2011)으로 덮어쓴다. 66행이 `AdmissionId`를 문자열이 아니라 Guid의 **16바이트**로 싣는다. 시야 패킷마다 오가는 값이라 32자를 16바이트로 줄이는 것이 곧 링크 대역폭이기 때문이다. 이 장이 `EntityDelta` 46바이트를 세션 ID 36자와 함께 실었더니 **고정 31 + 세션 ID 36 + 패킷 46 = 113바이트**였고, 헤더 번호는 2011, 길이 113, 버전 4였다(4.7절 실습 6). 읽는 쪽 함수는 배치가 어긋나면 `false`를 돌려준다.

```csharp
    public static bool TryRead(ReadOnlySpan<byte> frame, out ForwardPublicView view)
    {
        view = default;
        if (frame.Length < FixedSize) return false;
        var sessionIdBytes = frame[SessionIdLengthOffset];
        var publicOffset = FixedSize + sessionIdBytes;
        if (frame.Length < publicOffset + PacketHeader.Size) return false;

        view = new ForwardPublicView(
            Encoding.UTF8.GetString(frame.Slice(FixedSize, sessionIdBytes)),
            new Guid(frame.Slice(AdmissionIdOffset, AdmissionIdSize)).ToString("N"),
            BinaryPrimitives.ReadInt64LittleEndian(frame[RouteEpochOffset..]),
            frame[publicOffset..]);
        return true;
    }
```
*`SharedProtocol/ForwardPublicFrame.cs:79-93`*
82행(고정부보다 짧음)과 85행(세션 ID 길이가 가리키는 자리 뒤에 최소한 헤더 크기만큼의 패킷이 없음)에서 거절한다. 이 장이 30바이트로 자르거나 세션 ID 길이를 255로 거짓말하는 프레임을 넣어 보니 둘 다 `false`였다. 한 가지 짚자. `TryRead`는 **들어 있는 클라이언트 패킷의 `TotalSize`가 실제 길이와 같은지**는 보지 않는다. Field가 서버 간 인증과 TLS를 통과한 신뢰된 쪽이라 이렇게 둔 것으로 보이지만, Field의 버그가 클라이언트 구간의 프레이밍을 무너뜨릴 수 있는 자리다(4.6절 약점 6).

**③ Gateway가 허용 목록으로 거른다.** 링크를 받는 쪽의 루프다.

```csharp
            if (packetId != (ushort)InternalFieldPacketId.ForwardPublicPacket) continue;
            // 전달 프레임은 MemoryPack 이 아니라 손으로 짠 배치다. 그래야 Field 가 빌린 버퍼의
            // 남는 부분을 링크로 내보내지 않는다 — 배치는 ForwardPublicFrame 한 곳에만 있다.
            if (!ForwardPublicFrame.TryRead(link.Receive.Frame.Span, out var forwarded)) continue;
            // 입장 절차가 아직 끝나지 않은(pending) 세션의 패킷도 내보낸다.
            //
            // Field는 입장을 받아들인 순간부터 그 세션의 시야를 만들기 시작하는데, Gateway가 자기 쪽
            // 등록을 마치는 것은 그보다 조금 뒤다. 그 짧은 사이의 패킷을 버리면 첫 EntityEnter가 사라지고,
            // Field는 "이미 보냈다"고 기억하므로 그 엔티티는 두 번 다시 오지 않는다 — 화면에 영영 안 보인다.
            // 오류도 로그도 남지 않는 종류의 결함이라 여기서 막는다.
            if (!_admissions.TryGetDeliveryRoute(forwarded.SessionId, forwarded.AdmissionId, out var route)
                || route.RouteEpoch != forwarded.RouteEpoch || !_connections.IsConnected(forwarded.SessionId))
            {
                _metrics.ForwardDropped();
                continue;
            }
            if (!ForwardableToClient.Contains(PacketHeader.ReadId(forwarded.PublicPacket))) continue;
            // 링크 수신 버퍼는 다음 프레임에서 되쓰이고 SuperSocketLite 의 송신은 비동기다.
            // 그래서 내보낼 바이트는 여기서 반드시 복사한다.
            _connections.Send(forwarded.SessionId, forwarded.PublicPacket.ToArray());
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:216-235`*
219행이 프레임을 읽고, 226~231행이 **오래된 패킷을 거른다.** 이 세션과 입장 ID로 등록된 경로가 있는지, 경로의 `RouteEpoch`가 프레임의 것과 같은지, 그 세션이 아직 연결되어 있는지를 본다. 맵 전이로 경로가 바뀐 뒤 옛 Field에서 늦게 도착한 패킷을 버리는 장치다(18장). 버릴 때는 지표(`ForwardDropped`)를 올린다. 232행이 마지막 관문이다. **번호가 허용 목록에 있어야** 내보낸다. 목록은 다음과 같다.

```csharp
    private static readonly HashSet<ushort> ForwardableToClient =
    [
        (ushort)PacketId.EntityEnter, (ushort)PacketId.EntityDelta, (ushort)PacketId.EntityLeave,
        (ushort)PacketId.MapChanged, (ushort)PacketId.EquipmentInventoryResponse, (ushort)PacketId.ChangeEquipmentResponse,
        (ushort)PacketId.AppearanceChanged, (ushort)PacketId.SkillListResponse, (ushort)PacketId.SkillUsed,
        (ushort)PacketId.PlayerDied, (ushort)PacketId.PlayerRevived, (ushort)PacketId.CharacterProgress,
        (ushort)PacketId.NpcKilled, (ushort)PacketId.DiscardItemResponse,
        // 6단계 콘텐츠.
        (ushort)PacketId.ShopCommandResponse, (ushort)PacketId.MailListResponse, (ushort)PacketId.MailClaimResponse,
        (ushort)PacketId.QuestListResponse, (ushort)PacketId.QuestCommandResponse, (ushort)PacketId.TradeStateNotice,
    ];
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:183-193`*
허용 목록인 이유는 주석에 있다. 새 기능을 넣고 여기에 더하는 것을 **잊으면 그 응답은 조용히 사라진다.** 232행의 검사는 **로그도 지표도 없이** 건너뛴다. 실제로 콘텐츠 명령을 추가할 때 한 번 그랬고, 채널 변경 응답 `ChannelChangeResponse`(1105)는 지금도 이 목록에 없다. Field가 `Busy`·`NotAllowedHere` 같은 거절 응답을 큐에 싣지만(`FieldRuntime.cs:236`) Gateway가 버려서 클라이언트에 닿지 않는다. 이 사건은 [18.5.9절](../part4-field/ch18-transition-leave-save.md#1859-실험-목적지-field가-없을-때-그리고-응답-없는-거절)이 실행으로 확인했고, 이 장은 `FieldServer` 코드가 `PacketId.`로 참조하는 번호 33개 중 서버에서 클라이언트로 가는 응답·통지(요청 패킷은 방향이 반대라 제외)를 허용 목록과 스크립트로 대조해, 목록에 없는 것이 `ChannelChangeResponse` 하나뿐임을 확인했다. 허용 목록을 지키는 테스트는 있지만 목록을 **한 번 더 손으로 적은 것**이다.

```csharp
public sealed class ForwardAllowlistTests
{
    [Fact]
    public void FieldToClientPacketBandMatchesForwardAllowlist()
    {
        ushort[] expected =
        [
            (ushort)PacketId.EntityEnter, (ushort)PacketId.EntityDelta, (ushort)PacketId.EntityLeave,
            (ushort)PacketId.MapChanged, (ushort)PacketId.EquipmentInventoryResponse, (ushort)PacketId.ChangeEquipmentResponse,
            (ushort)PacketId.AppearanceChanged, (ushort)PacketId.SkillListResponse, (ushort)PacketId.SkillUsed,
            (ushort)PacketId.PlayerDied, (ushort)PacketId.PlayerRevived, (ushort)PacketId.CharacterProgress,
            (ushort)PacketId.NpcKilled, (ushort)PacketId.DiscardItemResponse, (ushort)PacketId.ShopCommandResponse,
            (ushort)PacketId.MailListResponse, (ushort)PacketId.MailClaimResponse, (ushort)PacketId.QuestListResponse,
            (ushort)PacketId.QuestCommandResponse, (ushort)PacketId.TradeStateNotice,
        ];

        Assert.Equal(expected.Order(), FieldGameConnectionManager.ForwardablePacketIds.Order());
    }
}
```
*`tests/UnitTests/ForwardAllowlistTests.cs:7-25`*
이 테스트는 목록을 고치는 사람에게 "테스트도 같이 고치라"고 알려 줄 뿐, Field가 새 번호를 쓰면서 목록에 더하는 것을 잊는 실수는 못 잡는다. 두 번호 집합(Field가 `QueuePublic`으로 쓰는 번호와 허용 목록)이 일치하는지를 **코드에서 뽑아** 비교하는 검사가 있어야 막을 수 있다(4.7절 도전 과제).

```mermaid
flowchart TD
  F["Field: QueuePublic<br/>(직렬화 + 상한 검사)"] --> P["ForwardPublicFrame<br/>손으로 짠 프레임으로 링크 전송"]
  P --> T{"Gateway: TryRead<br/>배치가 맞나"}
  T -- 아니오 --> D1["프레임을 버림"]
  T -- 예 --> R{"세션·입장 ID·RouteEpoch가<br/>맞고 연결돼 있나"}
  R -- 아니오 --> D2["버림 + ForwardDropped 지표"]
  R -- 예 --> A{"허용 목록에<br/>번호가 있나"}
  A -- 아니오 --> D3["조용히 버림<br/>(로그·지표 없음)"]
  A -- 예 --> S["복사해서 클라이언트로 Send<br/>(봉인이면 봉인)"]
```

**링크 위에서 모르는 번호가 오면?** 방향마다 다르다. Gateway 쪽 `ReceiveLoopAsync`는 모르는 번호를 `continue`로 **그냥 넘긴다**(216행의 `!= ForwardPublicPacket`이면 `continue`). Field 쪽 수신 루프는 반대로 모르는 번호가 오면 **루프를 끝내서 링크를 닫는다.**

```csharp
            if (packetId == (ushort)InternalFieldPacketId.ForwardMoveInput)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardMoveInput>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 큐에 넣고 바로 다음 패킷을 읽는다. 여기서 기다리면 한 맵의 입력 처리량이
                // 게임 루프 주기(초당 20건)에 묶인다(docs/performance-baseline.md 4.1).
                _runtime.QueueMove(session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId, forwarded.RouteEpoch, forwarded.Input);
                continue;
            }
            if (packetId == (ushort)InternalFieldPacketId.ForwardClientPacket)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardClientPacket>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 전투·장비 요청은 DB 왕복이 섞여 있어 더더욱 수신 루프를 붙잡아서는 안 된다.
                HandleClientPacketAsync(session, forwarded, token).Observe(_logger, "field client packet");
                continue;
            }
            return;
        }
```
*`FieldServer/Networking/FieldGameServer.cs:97-115`*
Field는 Gateway가 보낼 수 있는 번호(`LinkPing`, `ForwardMoveInput`, `ForwardClientPacket`)를 알고 있으므로 다른 번호는 이상하다고 본다(114행의 `return`). 이것은 클라이언트와 서버의 규칙(서버가 모르는 번호는 끊고 클라이언트는 무시)과 같은 방향의 규칙이다. 또 `ForwardClientPacket`(2012)은 클라이언트가 보낸 일반 패킷(전투, 장비 등)을 `byte[] PublicPacket` 필드에 **그대로 담아** Field로 보내는 MemoryPack 객체다. 이 길은 Gateway가 받은 바이트를 한 번 더 감싸는 구조다.

---

## 4.4 호환성과 버전: 서버와 클라이언트는 같은 순간에 바뀌지 않는다

### 4.4.1 문제: 옛 클라이언트와 새 서버가 한동안 같이 산다

서버는 하루에도 몇 번 배포할 수 있지만 클라이언트는 그렇지 않다. 앱 스토어 심사에 며칠이 걸리고, 사용자가 갱신을 미루고, 점검 시간을 정해 단계적으로 배포하기도 한다. 그러니 **옛 클라이언트가 새 서버의 바이트를 읽는 순간**과 **새 서버가 옛 클라이언트의 바이트를 읽는 순간**이 반드시 온다. 이 저장소는 이 사정을 [패킷 규약](../../docs/network-protocol.md) 첫머리에 적었다. 이 절의 두 용어를 먼저 정한다.

| 말 | 실제 상황 |
| --- | --- |
| 옛 수신자 ← 새 바이트 | 옛 클라이언트가 새 서버가 보낸 패킷을 읽는다(서버가 먼저 배포된 경우) |
| 새 수신자 ← 옛 바이트 | 새 서버가 옛 클라이언트가 보낸 패킷을 읽는다 |

### 4.4.2 MemoryPack은 호환을 어떻게 다루나

4.3.4절의 생성 코드 발췌가 규칙을 이미 보였다. **멤버 수가 같으면 읽고, 받는 쪽보다 보낸 쪽이 많으면 예외, 보낸 쪽이 적으면 있는 만큼만 읽고 나머지는 기본값**이다. 이 장은 이 규칙을 두 방향으로 직접 시험했다 [직접 실행, 4.7절 실습 3].

`NpcEnterData`는 지금 멤버가 8개다(0~7번). 이것을 6개짜리 옛 모양 `LegacyNpc`로 읽어 보았다. 실제 저장소에도 같은 시험이 있다(4.4.5절).

| 시험 | 결과 |
| --- | --- |
| 새 8멤버 바이트(34B)를 옛 6멤버 클래스로 읽는다 | **예외**: `LegacyNpc property count is 6 but binary's header maked as 8, can't deserialize about versioning.` |
| 옛 6멤버 바이트(22B)를 새 8멤버 클래스로 읽는다 | **성공**. `NpcId=3 Hp=45`는 그대로, 없던 `NpcTypeId=0`, `AttackSequence=0`은 기본값 |
| `FieldEnterResponse`의 `WorldId`(5번)와 `ChannelId`(6번) 번호를 맞바꾼 수신자 | 예외 없이 **성공**, 보낸 값 `WorldId=1, ChannelId=2`가 `WorldId=2, ChannelId=1`로 읽힌다 |
| `MapId`를 `int`에서 `long`으로 바꾼 수신자 | **예외**: `Sequence reached end, reader can not provide more buffer.` (4바이트가 부족해서 끝을 넘겼다) |
| 53바이트 `FieldEnterResponse`를 6, 9, 52바이트로 자른 것 | 셋 다 **예외** |
| 무작위 40바이트 1,000개(시드 1)를 `LoginRequest`로 읽는다 | **27개가 예외 없이 성공**, 973개가 예외 |

여기서 세 가지를 읽어야 한다.

**하나, 끝에 필드를 더하는 일은 "요란한 실패"다.** 옛 수신자는 조용히 틀린 값을 읽는 대신 예외를 던진다. 그 예외가 4.3.6절의 디스패처 `catch`에 걸려 세션이 끊긴다. 그래서 필드를 추가한 새 서버는 옛 클라이언트와 **함께 살 수 없다**. 이 저장소는 그 소란을 로그인 화면에서 막으려고 프로토콜 버전(4.4.4절)을 올려 옛 클라이언트를 처음에 거절한다.

**둘, 번호를 바꾸거나 타입을 바꾸는 일은 "조용한 파손"이 될 수 있다.** 같은 크기의 두 필드(`int` 둘)를 맞바꾸면 예외가 나지 않는다. 월드와 채널이 뒤바뀐 `FieldEnterResponse`를 받은 클라이언트는 **아무 오류 없이** 틀린 채널로 놀게 된다. 타입 변경은 이 예에서는 운 좋게(뒷부분이 짧아져서) 예외가 났지만 항상 그렇지는 않다.

**셋, 길이가 맞고 값이 터무니없어도 "형식상" 정상일 수 있다.** 무작위 바이트 40개 중 2.7%가 `LoginRequest`로 해석되었다. 해석된 값(`AccountId`가 이상한 수, 토큰이 이상한 문자열)이 정상인지는 **처리기가 값을 검사해서** 걸러야 한다. 실제로 `LoginHandler`는 `AccountId <= 0`이거나 토큰이 비어 있으면 거절한다(10장). 4.3.7절의 방향 범위 검사가 같은 이유로 있다.

### 4.4.3 변경 종류별로 무엇이 안전한가

![변경 종류별로 옛 수신자와 새 수신자에게 주는 영향, 그리고 지금 단위 테스트가 그것을 잡는지를 색으로 보여 주는 표](../images/ch04-compat-matrix.svg)

[패킷 규약](../../docs/network-protocol.md) 3절의 표와 같은 이야기를 이 장의 실험으로 확인한 그림이다. 요점은 네 가지다.

- **필드를 끝 번호로 추가**: 번호가 밀리지 않는 유일한 확장이다. 그러나 옛 수신자는 예외를 던지므로 버전을 올리고 함께 배포해야 한다. 규약의 문장은 서로 달라 보인다. `Messages.cs`의 주석은 "새 필드는 항상 끝 번호로만 추가한다"고 하고, 규약 문서의 표는 끝 추가를 ❌로 적는다. 둘은 모순이 아니다. 끝 추가가 **그나마 할 수 있는 유일한 변경**이되 **공짜가 아니라는** 뜻이다.
- **번호·타입 변경, 중간 삽입, 번호 재사용**: 파손이다. 삭제한 필드의 번호도 영구히 죽여야 한다(재사용 금지). 이름 변경만 안전하다. 바이트에 이름이 없기 때문이다.
- **새 `PacketId` 추가**: 안전하다. 클라이언트가 모르는 번호는 무시하기 때문이다(4.5절). 단 Field가 클라이언트로 보내는 번호는 허용 목록에도 더해야 한다(4.3.9절).
- **`PacketId`의 값 변경**: 파손이다. 옛 클라이언트가 같은 번호를 다른 패킷으로 읽는다.

필드를 바꾸려는 사람이 따라 갈 순서를 그림으로 요약하면 다음과 같다.

```mermaid
flowchart TD
  A["패킷 형식을 바꾼다"] --> B{"무엇을 바꾸나"}
  B -- "이름만" --> OK1["안전: 바이트가 같다"]
  B -- "새 PacketId" --> C{"Field → 클라이언트<br/>방향인가"}
  C -- 예 --> C1["허용 목록에도 번호를 더하고<br/>ForwardAllowlistTests의 기대 목록도 고친다"]
  C -- 아니오 --> OK2["안전: 옛 클라이언트는 무시한다"]
  B -- "필드 추가" --> D["끝 번호로만 추가한다<br/>PacketHeader.ProtocolVersion을 올린다<br/>서버와 클라이언트를 함께 배포한다"]
  B -- "번호·타입 변경, 삽입, 번호 재사용, ID 변경" --> X["하지 않는다<br/>새 필드나 새 패킷으로 우회한다"]
```

### 4.4.4 버전 번호가 네 개다

"버전"이라는 말이 이 저장소에는 네 가지 뜻으로 쓰인다. 서로 다른 것을 지키므로 헷갈리지 않아야 한다.

| 이름 | 값 | 실리는 곳 | 확인하는 곳 | 다르면 | 지키는 것 |
| --- | --- | --- | --- | --- | --- |
| `ClientBuild.Version` | 문자열 `"1.3.1"` | 로그인 **HTTP** 요청의 `clientVersion` | LoginServer(`AcceptsClientVersion`) | `ClientUpdateRequired`(35)와 업데이트 주소로 거절 | 콘텐츠 자료(맵·아이템)가 맞는가 |
| `PacketHeader.ProtocolVersion` | 바이트 `4` | **모든 패킷** 헤더 5번 바이트 | Gateway의 로그인·재개 처리기 | `ProtocolVersionMismatch`(1008) + `ForceClose` + 끊김 | 패킷 **배치**가 맞는가 |
| `GatewayHello.ProtocolVersion` | 정수 `1` | Gateway↔Field 링크의 첫 패킷 | Field 링크 수신 | Field가 조용히 링크를 닫음 | 링크 핸드셰이크 형식 |
| `MapDataVersion` | 맵 파일 해시 | 링크 hello, `FieldEnterResponse`, 시야 패킷 | Field 링크 수신, 클라이언트 | 링크 거절 또는 클라이언트가 무시(14장) | 지형 자료가 같은가 |

앞의 둘을 코드로 보자. 첫째는 **빌드 버전**이다. 클라이언트 프로젝트와 서버가 같은 `SharedProtocol`을 참조하므로 상수 하나를 같이 쓴다.

```csharp
public static class ClientBuild
{
    public const string Version = "1.3.1";
}
```
*`SharedProtocol/ClientBuild.cs:12-15`*
확인은 로그인 서비스에서 계정을 확인하기도 **전에** 한다.

```csharp
        // 버전이 낮은 클라이언트는 계정을 확인하기도 전에 돌려보낸다.
        // 자료가 바뀐 뒤의 옛 클라이언트를 들여보내면 화면이 틀린 채로 놀게 되고, 그 사실을 아무도 모른다.
        if (!_access.AcceptsClientVersion(clientVersion))
        {
            _logger.LogInformation("[Login] outdated client rejected. Version={ClientVersion} Minimum={Minimum}",
                clientVersion, _access.MinimumClientVersion);
            return new LoginResult { Result = ErrorCode.ClientUpdateRequired, ClientUpdateUrl = _access.ClientUpdateUrl };
        }
```
*`LoginServer/Application/Services/LoginService.cs:29-36`*
비교 함수는 다음과 같다.

```csharp
    /// <summary>클라이언트가 보낸 버전이 기준을 넘는가. 기준이 없으면 늘 통과다.</summary>
    public bool AcceptsClientVersion(string clientVersion)
    {
        if (string.IsNullOrWhiteSpace(MinimumClientVersion)) return true;
        if (!Version.TryParse(MinimumClientVersion, out var minimum)) return true;
        // 버전을 못 읽으면 거절한다. 보내지 않는 클라이언트는 검사를 켜기 전의 빌드이므로 업데이트 대상이 맞다.
        return Version.TryParse(clientVersion, out var actual) && actual >= minimum;
    }
```
*`LoginServer/Application/ClientAccessOptions.cs:33-40`*
`Version.TryParse`로 `1.3.1`을 `Version` 객체로 바꿔 **같거나 큰가**를 비교한다. 버전을 못 읽는 클라이언트는 거절한다. 이 비교는 `>=`라서 "여러 빌드가 공존하는" 정책을 표현할 수 있다. 그런데 이 저장소의 설정은 최소 버전과 현재 빌드 버전을 **같은 값으로 못 박았다.** 이를 검사하는 테스트가 있다.

```csharp
    [Fact]
    public void ClientsWithoutExpandedTexturesMustUpdate()
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "LoginServer/appsettings.json")));
        var minimum = settings.RootElement.GetProperty("ClientAccess").GetProperty("MinimumClientVersion").GetString()!;
        Assert.Equal(ClientBuild.Version, minimum);
        var options = new LoginServer.Application.ClientAccessOptions { MinimumClientVersion = minimum };
        Assert.False(options.AcceptsClientVersion("1.3.0"));
        Assert.True(options.AcceptsClientVersion(ClientBuild.Version));
    }
```
*`tests/UnitTests/EquipmentAbundanceTests.cs:145-154`*
150행이 `MinimumClientVersion`과 `ClientBuild.Version`이 같은지 확인한다. 테스트 이름(`ClientsWithoutExpandedTexturesMustUpdate`)은 "확장된 텍스처가 없는 클라이언트(1.3.0)는 갱신해야 한다"는 뜻이고(152행이 1.3.0을 거절하는지 본다), 결과적으로 **현재 빌드만 입장할 수 있다**. 두 번째 버전 `PacketHeader.ProtocolVersion`은 4.3.7절에서 읽은 `AcceptProtocolVersion`이 `==`로 비교한다. 같지 않으면 거절이다.

정리하면 이 저장소의 버전 정책은 **정확히 같아야만 통과**다. 규약 문서도 이 한계를 적는다("버전 협상이 '같으면 통과, 다르면 거절'뿐이다", [패킷 규약](../../docs/network-protocol.md) 8절). 여러 빌드를 동시에 지원하려면 ① 프로토콜 버전을 "최소~최대 허용 범위"로 바꾸고 ② 서버가 옛 버전의 클라이언트를 위해 **옛 모양으로도** 직렬화할 수 있어야 한다. 그것은 이 저장소가 하지 않은 일이다.

세 번째와 네 번째는 서버끼리의 버전이다. 숫자 `1`이 두 곳에 박혀 있다.

```csharp
                var hello = new GatewayHello { ProtocolVersion = 1, MapDataVersion = MapCatalog.MapDataVersion, GatewayInstanceId = _admissions.GatewayInstanceId, WorldId = _options.WorldId, InternalKey = _options.FieldInternalKey };
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:149-149`*
```csharp
                if (hello is null || hello.ProtocolVersion != 1 || hello.WorldId != _options.WorldId || hello.MapDataVersion != MapCatalog.MapDataVersion
                    || !_acceptedKeys.Matches("gateway", hello.InternalKey) || !Guid.TryParseExact(hello.GatewayInstanceId, "N", out _)) return;
```
*`FieldServer/Networking/FieldGameServer.cs:56-57`*
Gateway가 링크를 열고 보내는 첫 패킷 `GatewayHello`에 `ProtocolVersion = 1`과 맵 자료 버전을 실으면, Field는 **하나라도 다르면 `return`으로 링크를 닫는다**(로그 없이. 이 침묵이 14.5.2절에서 약점으로 다뤄졌다). 같은 이름 `ProtocolVersion`이 헤더 버전(4)과 링크 버전(1)에 쓰인다는 것이 혼동의 씨앗이다. 둘은 다른 값이고 올리는 이유도 다르다. 링크 버전은 `GatewayHello` 자체의 배치를 바꿀 때만 올린다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant L as LoginServer (HTTP)
  participant G as Gateway
  participant F as Field
  C->>L: 로그인 요청 + clientVersion "1.3.1"
  Note over L: 최소 버전 이상인가<br/>아니면 35 + 업데이트 주소
  L-->>C: 티켓 + Gateway 주소
  C->>G: LoginRequest (헤더 5번 바이트 = 4)
  Note over G: 서버 버전과 같은가<br/>아니면 1008 + ForceClose + 끊김
  G->>F: (링크를 열 때) GatewayHello<br/>ProtocolVersion 1, MapDataVersion
  Note over F: 하나라도 다르면<br/>로그 없이 링크를 닫는다
  G-->>C: FieldEnterResponse (MapDataVersion 포함)
  Note over C: 자기 맵 자료와 비교(14장)
```

한 가지 더. `ClientBuild.Version`은 클라이언트가 **스스로 신고하는** 문자열이라 보안 장치가 아니다. 위조 클라이언트는 아무 값이나 보낼 수 있다. 이 검사는 **정상 사용자가 옛 빌드로 들어오는 사고**를 막는 협조적 검사다. 악의적 입력은 4.3.5~4.3.7절의 검증이 막는다.

### 4.4.5 호환성 검사 테스트가 하는 일, 못 하는 일

이 장의 주제와 직접 관련된 단위 테스트는 네 클래스 14건이다. 이 장이 모두 실행해 통과를 확인했다(복사본, 4.7절 실습 3).

| 클래스 | 건수 | 확인하는 것 |
| --- | ---: | --- |
| `PacketHeaderTests` | 4 | 헤더 쓰기 → 읽기 왕복, 번호 덮어쓰기, 6바이트 미만·8192 초과 프레임 거절 |
| `ProtocolCompatibilityTests` | 7 | 헤더 버전, 입장 응답 왕복, 좌표·방향 표현, 빈 배열·항목 있는 시야 패킷 왕복, delta 크기 상한 |
| `NpcVisualProtocolTests` | 2 | NPC 종류 번호 전달, **필드 추가가 구버전 수신자와 호환되지 않음** |
| `ForwardAllowlistTests` | 1 | 허용 목록의 내용 |

`PacketHeaderTests`의 첫 테스트가 헤더 왕복을 본다.

```csharp
    [Fact]
    public void Write_뒤에_ReadId가_같은_ID를_돌려준다()
    {
        var packet = MemoryPackSerializer.Serialize(new UseSkillRequest { SkillId = 1001, TargetNpcId = 7 });

        PacketHeader.Write(packet, PacketId.UseSkillRequest);

        Assert.Equal((ushort)PacketId.UseSkillRequest, PacketHeader.ReadId(packet));
        Assert.Equal(packet.Length, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(PacketHeader.MemoryPackStartPos)));
        var restored = MemoryPackSerializer.Deserialize<UseSkillRequest>(packet);
        Assert.Equal(1001, restored?.SkillId);
        Assert.Equal(7, restored?.TargetNpcId);
    }
```
*`tests/UnitTests/PacketHeaderTests.cs:11-23`*
`ProtocolCompatibilityTests`에서 가장 의미 있는 것은 위치만 바뀐 delta의 크기 상한이다. **바이트 수 자체를 단언**하기 때문이다(16장의 15바이트와 같은 값이다).

```csharp
    [Fact]
    public void 위치만_바뀐_delta는_전체_상태보다_훨씬_작다()
    {
        // AOI 이전 기준선의 캐릭터 한 명분은 88바이트였다(docs/performance-baseline.md 4.3).
        // 위치를 뺀 상태를 중첩 객체로 빼고 참조를 null로 두는 것이 이 차이의 근거다 —
        // MemoryPack은 null 참조를 1바이트 표식으로만 적는다. 필드별 nullable로는 줄지 않는다.
        var enter = MemoryPackSerializer.Serialize(new PlayerEnterData
        {
            CharacterId = 1, NickName = "Tester", X = 1312, Y = 896, Appearance = new PlayerAppearance(),
            Hp = 100, MaxHp = 100, Level = 3,
        });
        var delta = MemoryPackSerializer.Serialize(new PlayerDeltaData { CharacterId = 1, X = 1312, Y = 896, Facing = 64 });

        Assert.True(delta.Length < enter.Length / 2, $"delta={delta.Length}B enter={enter.Length}B");
        Assert.True(delta.Length <= 24, $"위치만 바뀐 delta가 {delta.Length}바이트다. 24바이트를 넘으면 표현을 다시 봐야 한다.");
    }
```
*`tests/UnitTests/ProtocolCompatibilityTests.cs:96-111`*
`delta.Length <= 24`가 "표현을 바꿔서 커지면 알려 주는" 장치다. 표현을 건드린 사람은 이 테스트에서 바로 막힌다. `NpcVisualProtocolTests`의 두 번째 테스트는 **실제 구버전 DTO**(`LegacyNpcEnterData`, 6멤버)로 새 바이트를 읽는 시도가 예외를 던짐을 보인다(4.4.2절의 첫 줄과 같다).

```csharp
    [Fact]
    public void 일반_MemoryPack_객체의_필드_추가는_구버전_수신자와_호환되지_않는다()
    {
        var packet = MemoryPackSerializer.Serialize(new NpcEnterData { NpcId = 3, NpcTypeId = 2, Hp = 45, MaxHp = 45 });
        Assert.Throws<MemoryPackSerializationException>(() => MemoryPackSerializer.Deserialize<LegacyNpcEnterData>(packet));
        Assert.Equal(4, PacketHeader.ProtocolVersion);
    }
```
*`tests/UnitTests/NpcVisualProtocolTests.cs:25-31`*
그런데 이 14건이 **정말 호환성을 지켜 주는가**를 확인하려고 이 장은 복사본에서 `SharedProtocol`을 일부러 망가뜨려 보았다. 다음 표의 "14건 결과"는 변조 뒤 같은 테스트를 다시 돌린 결과다 [직접 실행].

| 변조 | 기존 14건 결과 | 이유 |
| --- | --- | --- |
| `FieldEnterResponse`의 `WorldId`와 `ChannelId` 번호 맞바꿈 | **통과** | 같은 DTO로 직렬화하고 같은 DTO로 읽어서, 양쪽이 같이 틀리면 맞는다 |
| `FieldEnterResponse.MapId`를 `int`에서 `long`으로 | **통과** | 위와 같다 |
| `PacketId.LoginRequest`를 1002에서 1020으로 | **통과** | 번호가 바뀌어도 헤더를 쓰고 읽는 쪽이 같은 값을 쓴다 |
| `ProtocolVersion`을 4에서 5로 | 1건 **실패** | `NpcVisualProtocolTests`가 `Assert.Equal(4, ...)`로 상수를 고정한다 |
| `PlayerDeltaData`에 `long` 두 개 추가 | 1건 **실패** | delta 15바이트가 31바이트로 커져 24바이트 상한을 넘는다 |
| 허용 목록에서 `NpcKilled` 삭제 | 1건 **실패** | `ForwardAllowlistTests`의 기대 목록과 달라진다 |
| 헤더 시작 위치 `MemoryPackStartPos`를 1에서 2로 | 2건 **실패** | 헤더 쓰기·읽기 시험이 깨진다 |

규약이 가장 강조하는 변경 셋(**번호 바꿈, 타입 변경, 번호 재사용**)이 **모두 통과해 버린다**. 규약 문서는 "`ProtocolCompatibilityTests`가 이 규약 중 확인 가능한 것들(헤더 버전, 끝 필드 추가, …)을 붙잡고 있다"고 적지만, 실제로 붙잡는 것은 헤더 위치와 delta 크기, 허용 목록이다. 같은 타입 왕복 테스트(`입장_패킷의_끝_필드까지_현재_규약으로_왕복한다`)는 테스트 자신의 주석이 이미 인정하듯 "구버전 호환성의 증거가 아니다". 또 `Assert.Equal(4, PacketHeader.ProtocolVersion)`은 **버전을 올리는 사람이 테스트를 열어 보게** 만드는 효과는 있지만 반대 실수, 즉 **필드를 추가하고 버전을 올리지 않는 실수는 못 잡는다**.

그럼 무엇이 잡는가. **고정 바이트 검사**다. 대표 패킷을 만들어 직렬화한 **16진수 문자열을 테스트에 박아** 두는 것이다. 이 장은 `FieldEnterResponse` 한 개와 번호 몇 개에 대해 이 검사를 복사본에 만들어 같은 변조를 다시 가했다 [직접 실행, 4.7절 실습 4].

| 변조 | 고정 바이트 검사를 더한 뒤 |
| --- | --- |
| 번호 맞바꿈 | 1건 **실패** (바이트 순서가 바뀐다) |
| 타입 변경 | 1건 **실패** (바이트 길이가 바뀐다) |
| `PacketId` 변경 | 1건 **실패** (`Assert.Equal(1002, ...)`로 번호를 고정한 검사) |

고정 바이트 검사를 모든 DTO(81개)에 거는 일은 과하다. "이 테스트를 지우면 어떤 실제 버그를 놓치는가"를 물으면 답이 분명한 곳, 즉 **서버와 클라이언트가 모두 읽는 입구 패킷**(`LoginRequest`, `MoveInput`, `FieldEnterResponse`와 시야 패킷)에만 거는 것이 적당하다. 더 가벼운 길은 리플렉션으로 모든 DTO의 (타입 이름, 번호, 멤버 타입) 목록을 뽑아 파일로 고정하고 변경이 생길 때 **사람이 검토하도록** 강제하는 것이다. 어느 쪽도 이 저장소에는 아직 없다(4.6절).

---

## 4.5 실패했을 때 일어나는 일

공개 포트로 들어오는 바이트는 한 글자도 믿을 수 없다. 이 절은 잘못된 입력이 **어느 층에서** 걸리고 **서버가 무엇을 하는지**를 한 장으로 모은다. 표의 "실험"은 4.3절에서 소개한 대로 저장소의 필터·디스패처를 복사한 임시 서버에 실제 TCP 연결로 바이트를 보낸 결과이고(4.7절 실습 2), "코드에서 도출"은 실행하지 않고 코드를 읽어 얻은 기대값이다.

![잘못된 입력이 걸리는 층과 서버의 반응을 열 가지 입력에 대해 보여 주는 표](../images/ch04-failure-matrix.svg)

### 4.5.1 수신 필터 층: 길이가 틀리면

필터가 걸러 내는 것은 **길이**뿐이다.

- **헤더보다 작은 길이(0~5)**: 본문 길이가 음수가 되므로 라이브러리가 **ProtocolError**로 세션을 끊는다.
- **상한을 넘는 길이(8,215 이상, 65,535까지)**: 같다. 헤더만 보내고 멈춰도 **본문을 기다리지 않고** 즉시 끊는다. 거대한 길이를 믿고 메모리를 잡아 두는 일이 없다는 점이 중요하다.
- **길이가 거짓말인 경우(100이라 쓰고 20바이트에서 멈춤)**: 필터 입장에서는 정상 헤더다. 본문이 덜 왔을 뿐이라 **기다린다.** 연결도 유지된다.
- **헤더가 덜 온 경우(6바이트 중 3바이트)**: 마찬가지로 기다린다.

마지막 두 경우가 4.3.5절에서 말한 "시간 제한 없는 기다림"이다. 로그인 전에는 10초 뒤에 끊기지만(10장), 그 뒤에는 막는 장치를 이 장은 찾지 못했다(코드에서 도출). 정상적인 TCP에서는 **느린 연결**과 **고의로 멈춘 연결**을 구분할 수 없으므로, 상용 서버는 "한 프레임이 완성되기까지 N초"라는 시한을 건다. 이 저장소는 하지 않았다(4.6절).

### 4.5.2 디스패처 층: 번호가 틀리면

필터를 통과해 디스패처에 도착한 패킷의 번호가 문제인 경우다. 미니 Gateway의 실험 결과다 [직접 실행].

| 보낸 것 | 처리기 호출 | 서버의 반응 |
| --- | ---: | --- |
| 정상 `MoveInput` 1개 | 1회 | 연결 유지 |
| 처리기 없는 번호 7777 | 0회 | 경고 로그 `처리기가 없는 패킷 Id=7777 ... — 종료`, **끊김** |
| 8000 이상 번호 9999(정의된 적 없는 번호) | 0회 | 경고 로그 `내부 전용 패킷 위조 Id=9999 ... — 종료`, **끊김** |
| 내부 전용 번호 8012 | 0회 | 같은 `위조` 로그, **끊김** |
| 정상 번호 1201, 멤버 수 바이트만 0x63으로 변조 | 0회 | `MemoryPackSerializationException: MoveInput property count is 6 but binary's header maked as 99` 로그, **끊김** |
| 정상 번호 1201인데 헤더 6바이트뿐 | 0회 | `Sequence reached end, reader can not provide more buffer.` 로그, **끊김** |
| 정상 `MoveInput` 200개를 지연 없이 연속 전송 | **40회**(실험 당시 한도 40) | 연결 유지, 나머지 160개는 조용히 버려짐 |
| 정상 `MoveInput` 100개를 50ms 간격(초당 20개) | 100회 | 연결 유지 |
| 본문 없는 합법 패킷 `LeaveFieldRequest` 6바이트 | 1회 | 연결 유지 |

표에서 읽을 것이 몇 가지 있다.

- **처리기가 없는 번호와 위조 번호는 같은 결과(끊김)이지만 이유가 다르다.** 9999는 어디에도 정의되지 않았지만 8000 이상이라 "내부 전용 패킷 위조"로 기록된다. 로그를 읽는 사람이 이 메시지를 믿고 "누가 내부 번호를 훔쳐 썼다"고 해석하면 오해다(4.3.6절).
- **본문 오류의 두 가지 증상**을 구분하자. 멤버 수 바이트가 틀리면 "property count"를, 본문이 모자라면 "Sequence reached end"를 던진다. 로그에서 이 문구를 보면 어느 쪽인지 알 수 있다.
- **속도 제한은 끊지 않고 버린다.** 200개 중 40개만 처리기에 닿았다. 토큰 버킷은 "1초에 rate개를 채우고 최대 rate개까지 모아 두는" 방식이라(`SessionRateLimiter.cs`의 `Bucket`) 이동 한도가 곧 순간 허용량이다. 이 실험은 기본 한도가 40이던 때 한 것이다. 지금 기본값은 Field의 입력 상한과 같은 30으로 낮췄으므로(`GatewayOptions.MoveInputRatePerSecond`, 2.4.2절) 같은 실험은 30회가 닿을 것이다(버킷 크기가 한도와 같다는 코드에서 도출한 값이고, 낮춘 뒤 다시 돌려 보지는 않았다). 실험 당시 버려진 160개는 위반 누적 한도(`RateLimitViolationsBeforeClose`, 기본 200)보다 적어서 연결은 유지됐다. 초당 20개로 보내면 한 개도 안 버려진다. 정상 사용자가 순간 몰려도 끊기지 않고, 위반이 60초 창 안에서 200회를 넘으면 그때 끊는다.

### 4.5.3 본문 층: 길이가 맞고 값이 틀리면

여기까지는 "프레임이 틀린" 입력이다. 더 까다로운 것은 **프레임은 맞는데 본문이 거짓**인 입력이다.

- **문자열 길이 거짓말.** 정상 `LoginRequest`의 문자열 길이 칸을 바꿨다 [직접 실행]. 앞 칸을 1,000,000이나 `int.MaxValue`로 바꾸면 `Length header size is larger than buffer size`로, UTF-8 형식으로 `~1,000,000`을 쓰면 `Sequence reached end`로 예외가 난다. 모두 **남은 바이트보다 큰 길이를 믿지 않고 예외로 끝났다.** 큰 배열을 만들려는 시도는 일어나지 않은 것으로 보이지만 할당량을 직접 재지는 않았다.
- **잘린 바이트.** 53바이트 입장 응답을 6, 9, 52바이트로 자르면 모두 예외다.
- **무작위 바이트.** 40바이트 1,000개 중 **27개는 예외 없이** `LoginRequest`로 해석된다(4.4.2절). 해석 결과가 `AccountId <= 0`이거나 토큰이 비면 처리기가 거절한다.
- **`TotalSize`를 믿지 않는다.** 정상 `MoveInput`의 `TotalSize`를 9,999로 고쳐도 `Deserialize`는 성공했다(`Seq=7`, 읽힌 `TotalSize=9999`). 역직렬화는 헤더의 길이가 아니라 **배열의 실제 길이**를 본다. 길이 일치는 필터(프레이밍)와 봉인 해제가 보장한다. 헤더 안의 `TotalSize` 값은 프레이밍에만 쓰이고 이후 처리기가 다시 쓰지 않는다.

**깨진 본문에 대한 서버의 일관된 답은 "세션을 끊는다"다.** 디스패처 `Run`의 `catch`가 이것을 담당한다(4.3.6절 167~172행). 예외로 끝난 세션의 처리 상태는 믿을 수 없기 때문이다. 대가도 있다. 정상 사용자가 어떤 버그로 깨진 패킷을 한 번만 보내도 연결이 끊긴다. 상용에서는 이런 끊김이 **지표와 로그**로 보여야 조사할 수 있는데, 이 저장소는 로그만 남기고(`패킷 처리 중 예외`) 전용 지표는 따로 두지 않았다(이 장이 확인한 범위).

### 4.5.4 링크 층: 서버끼리의 실패

서버 간 링크는 신뢰된 쪽이라 더 엄격하게 끊는다.

- **헤더 길이가 규약을 벗어남.** `PacketFrameBuffer.ReadFrameAsync`는 `TotalSize`가 6보다 작거나 8,192보다 크면 `InvalidDataException`을 던진다. **프레이밍이 무너진 링크는 살릴 수 없다**고 메서드 주석이 적는다. 링크를 닫고 Gateway는 1초 뒤에 다시 연결한다(`RunLinkAsync`의 재시도 루프).
- **프레임 중간에 끊김.** 길이만큼 읽다가 스트림이 끝나면 `IOException`이다.
- **전달 프레임의 배치가 어긋남.** `ForwardPublicFrame.TryRead`가 `false`를 돌려주고 그 프레임만 버린다(링크는 유지). 4.3.9절의 실험에서 확인했다.
- **Field가 모르는 번호를 받음.** 루프를 끝내서 링크를 닫는다(4.3.9절).
- **Gateway가 허용 목록에 없는 번호를 받음.** 조용히 버린다(로그·지표 없음).

### 4.5.5 클라이언트 쪽: 모르는 번호는 무시하고, 깨진 본문은?

서버와 반대로 클라이언트는 **모르는 번호를 무시**한다.

```csharp
            default:
                // 모르는 패킷은 버린다. 서버가 먼저 새 패킷을 보내기 시작해도 옛 클라이언트가 죽지 않아야
                // 서버와 클라이언트를 따로 배포할 수 있다. 예전에는 여기서 예외를 던져 연결을 끊었다.
                break;
```
*`TestClient/Networking/GatewayClient.cs:464-467`*
서버가 새 패킷을 먼저 배포해도 옛 클라이언트가 죽지 않도록 한 것이다. 예전에는 여기서 예외를 던져 연결을 끊었고, 그러면 새 패킷을 하나 보내는 순간 옛 클라이언트가 전부 튕긴다. 서버가 틀린 클라이언트 입력을 의심하는 것과 달리, 클라이언트는 서버를 신뢰하므로 이 방향 차이가 생긴다([보안](../../docs/security.md) 5절이 같은 설명을 한다).

그런데 **알고 있는 번호의 깨진 본문**은 어떻게 될까. 수신 루프의 예외 처리는 다음과 같다.

```csharp
        catch (Exception exception) when (exception is IOException or SocketException or InvalidDataException
            or OperationCanceledException)
        {
            if (generation == Volatile.Read(ref _generation))
            {
                _events.Enqueue(new GatewayEvent(GatewayEventType.Disconnected, exception.Message));
                FailWaiters(exception);
            }
        }
```
*`TestClient/Networking/GatewayClient.cs:321-329`*
잡는 예외는 `IOException`, `SocketException`, `InvalidDataException`, `OperationCanceledException` 넷뿐이다. `MemoryPackSerializationException`은 여기에 없다. 수신 루프를 시작하는 곳(`GatewayClient.cs:49`)은 `_receiveTask = ReceiveLoopAsync(...)`로 결과를 **변수에 담기만** 하고 어디서도 기다리거나 관찰하지 않는다. 코드를 읽어 도출하면, 서버가 보낸 패킷 하나가 `Deserialize`에서 `MemoryPackSerializationException`을 일으키면 수신 루프가 **조용히 죽고** `Disconnected` 이벤트도 대기자 실패 처리(`FailWaiters`)도 일어나지 않는다. 화면이 서버의 소식을 더 받지 못하고 멈춘다. 이 부분은 TestClient(MonoGame 앱)를 실행해 확인하지 않았고 코드 읽기로만 도출한 것이다. 실제 서버가 깨진 패킷을 보낼 일은 드물지만, 버전 불일치 같은 사고가 이 경로로 증상이 나타날 수 있다(4.6절 약점 7).

---

## 4.6 이 저장소가 단순화한 것과 못 한 것

이 절의 항목은 이 장의 실험과 코드 읽기로 찾은 것이다. **직접 실행해 확인한 것**과 **코드에서 도출한 것**을 구분해 표시했다.

### 4.6.1 약점

| # | 약점 | 확인 | 왜 문제인가 | 방향 |
| ---: | --- | --- | --- | --- |
| 1 | **호환성 단위 테스트가 번호 바꿈·타입 변경·PacketId 변경을 못 잡는다.** 같은 DTO로 왕복하는 테스트라 양쪽이 같이 틀리면 통과한다(4.4.5절) | 직접 실행(복사본 변조 3건) | 규약이 가장 강조하는 변경 셋이 무성 파손인데 검사가 없다 | 입구 패킷의 고정 바이트 검사, 또는 DTO 목록 고정 파일 |
| 2 | **ID 대역 규칙을 강제하는 검사가 없고 주석이 틀렸다.** `PacketId.cs:56`의 "2000번대는 클라이언트 패킷에 쓰지 않는다"는 2201~2203·2301~2302와 모순이다 | 코드에서 확인 | 새 번호를 엉뚱한 대역에 붙여도 빌드가 통과한다 | 리플렉션으로 enum 값을 대역표와 대조하는 테스트 한 개 |
| 3 | **허용 목록을 손으로 관리하고, 버려진 패킷은 로그도 지표도 없다.** `ChannelChangeResponse`가 실제로 빠져 있다(18장). 목록 테스트는 목록을 한 번 더 베낀 것이다 | 직접 실행(스크립트 대조) + 18장 | 서버 로그는 "보냈다"고 하고 클라이언트는 받지 못한다 | 버림에 지표를 달고, Field가 쓰는 번호와 목록을 코드에서 뽑아 비교 |
| 4 | **수신 필터에 시간 제한이 없다.** 불완전한 프레임을 붙잡은 채 연결을 유지할 수 있다. 로그인 전에는 10초 뒤 끊기지만 로그인 후는 이 장이 막는 곳을 못 찾았다 | 직접 실행(필터 단위) + 코드에서 도출(Gateway 전체) | 연결 수 상한(2,000)을 소모시킬 수 있다 | 프레임 완성 시한 또는 유휴 연결 정리 |
| 5 | **봉인 프레임 상한이 한 칸 어긋난다.** 필터는 8,214까지 허용하려 하지만 `MaxRequestLength`가 같은 값이라 8,214는 거절된다 | 직접 실행 | 안쪽 8,192바이트 프레임이 클라이언트→서버 방향에서 끊긴다(실제 패킷은 작아서 영향은 없다) | `MaxRequestLength`에 1을 더하거나 필터 상한을 낮추고 경계 테스트 |
| 6 | **전달 프레임 안의 클라이언트 패킷은 `TotalSize`와 실제 길이의 일치를 검사하지 않는다.** | 코드에서 도출 | Field의 버그가 클라이언트 구간의 프레이밍을 무너뜨릴 수 있다 | 내보내기 전에 일치 검사 |
| 7 | **TestClient 수신 루프가 `MemoryPackSerializationException`을 처리하지 않는다.** 수신 태스크가 관찰되지 않아 조용히 죽는다 | 코드에서 도출(미실행) | 화면이 소식을 잃고 멈춘다 | catch 목록에 추가하고 태스크를 관찰 |
| 8 | **버전 정책이 "정확히 같아야 통과"뿐이고 안내가 빈약하다.** 최소 요구 버전이나 스토어 주소를 프로토콜 거절에 못 싣는다. 클라이언트 빌드 버전은 자기 신고다 | 코드 + 규약 문서 8절 | 단계적 배포가 불가능하고 강제 업데이트 외에 선택지가 없다 | 허용 범위 협상과 이중 직렬화 |
| 9 | **프로토콜 버전 상수 `1`이 두 곳에 박혀 있고(`FieldGameConnectionManager.cs:149`, `FieldGameServer.cs:56`) 이름이 헤더 버전과 같다.** | 코드에서 확인 | 한쪽만 올리면 링크가 조용히 거절된다 | 공유 상수와 이름 구분 |
| 10 | **클라이언트 입구는 패킷마다 `byte[]`를 새로 할당하고(`ResolveRequestInfo`), 서버 간 링크는 버퍼를 되쓴다.** 같은 프레이밍을 두 가지로 구현했다 | 코드에서 확인 | 읽는 사람이 둘을 구분해야 하고 한쪽을 고치면 다른 쪽이 잊힌다 | 현재 부하에서는 문제가 아니므로 YAGNI로 둔 선택 |
| 11 | **`PacketFrameBuffer.TryWrite`와 `ForwardPublicFrame.Write`가 번호 자리에 `PacketId.MoveInput`을 임시로 쓴다.** | 코드에서 확인 | 동작은 맞지만 읽는 사람을 헷갈리게 한다 | 번호를 `ushort`로 받는 `Write` 오버로드 |
| 12 | **패킷 체크섬이 따로 없다.** 암호화를 켠 클라이언트 구간은 AEAD 태그가, 서버 간 링크는 TLS가 무결을 보장하고 그 아래는 TCP다. 암호화를 끄는 설정(인증서 경로가 비어 있음)에서는 TCP 체크섬뿐이다 | 규약 문서 8절 + 코드 | UDP를 쓰게 되면 반드시 다시 봐야 한다 | 해당 없음(TCP 한정) |

### 4.6.2 문서와 코드의 불일치

| 문서 | 문서의 말 | 코드·실험의 사실 |
| --- | --- | --- |
| [패킷 규약](../../docs/network-protocol.md) 3절 | `ProtocolCompatibilityTests`가 "끝 필드 추가" 등을 붙잡고 있다 | 번호·타입·ID 변경은 못 잡고, 끝 필드 추가도 한 타입(`NpcVisualProtocolTests`)만 본다(4.4.5절) |
| 규약 5.1절 표 | `ChannelChangeResponse`는 `G → C` | Field가 만드는 같은 번호의 응답(`F → G → C`)은 허용 목록에 없어 막힌다(4.3.9절, 18장) |
| 규약 5.1절 대역 표, `PacketId.cs:56` | 2000번대는 쓰지 않는다 | 퀘스트(2201~)와 랭킹(2301~)이 2000번대다. 실제 비어 있는 것은 2000~2099(링크용)와 2100번대다 |
| 규약 1절 | 상한을 넘으면 손상된 헤더로 보고 끊는다 | 8,214(문서가 적은 `SecureFrame.MaxSize`)도 끊긴다(약점 5) |

### 4.6.3 상용과의 거리

이 장의 주제에서 상용 게임 서버와 다른 점이다. 이 저장소의 문서(`production-gap.md`)에는 이 항목들의 논의가 거의 없어서, 아래는 이 장의 의견이다. 따라서 근거가 되는 대조는 일반적인 지식이다.

- **UDP와 채널별 신뢰.** 이 저장소는 TCP 하나로 모든 것을 보낸다. 한 세그먼트가 손실되면 뒤의 패킷이 모두 기다리는 head-of-line blocking이 생긴다. 빠른 액션 게임은 UDP 위에 **채널**을 만들어 위치 갱신(오래된 값은 버려도 되는 "신뢰하지 않는" 채널)과 아이템 거래(반드시 도착해야 하는 "신뢰하는" 채널)를 분리한다. 선택의 이유는 [패킷 규약](../../docs/network-protocol.md) 0절이 적었다. MMO의 수십 Hz 갱신에서는 TCP의 단순함이 이득이라는 판단이다.
- **스키마 진화.** protobuf나 FlatBuffers는 **필드 번호로 값을 찾고 모르는 필드는 건너뛴다.** 그래서 필드를 더해도 옛 수신자가 죽지 않는다. 이 저장소는 정확 일치와 동시 배포로 푼다(4.4절). 여러 빌드를 동시에 지원하려는 순간 이 선택이 한계가 된다. 서버가 내려보낼 때 클라이언트 버전별로 다른 모양을 만들어야 하기 때문이다.
- **압축.** 이 저장소는 델타와 양자화(좌표 4바이트 → 2바이트, 16장)로 **줄여서** 보내지만 LZ4 같은 일반 압축은 쓰지 않는다. 시야 패킷 한 통이 수백 바이트 수준이라 압축의 이득이 작고 CPU 비용이 더 크다는 판단은 합리적이지만, 채팅이나 큰 목록 응답이 늘면 다시 따져야 한다.
- **패킷 암호화.** 클라이언트 구간은 ECDHE와 AES-GCM으로 봉인하고 서버 구간은 TLS 지문 고정이다. 5장이 다룬다.
- **개발·운영 도구.** 상용 팀은 패킷을 사람이 읽게 덤프하고 재생하는 도구, 이전 릴리스의 바이트와 현재 바이트를 CI에서 비교해 호환성 파손을 자동으로 잡는 검사를 갖춘다. 이 장은 이 저장소에서 패킷 덤프 도구를 찾지 못했다. 4.4.5절의 고정 바이트 검사가 그 방향의 첫걸음이다.
- **재전송과 중복.** 순번·재전송은 TCP에 맡기고, 재접속 뒤의 중복 실행은 패킷 층이 아니라 **명령 ID와 영수증**(28장)으로 막는다. 패킷 형식 자체에 순번이 없다는 뜻이다.

---

## 4.7 직접 해 보기

이 절의 실습은 모두 **저장소 파일을 고치지 않는다.** 저장소 밖 임시 폴더에 `SharedProtocol`과 필요한 파일을 **복사**해서 실험한다. 다른 서버를 띄울 필요가 없다. 포트가 필요한 실습 2는 비어 있는 아무 포트를 쓴다.

> **이 절의 관찰 결과 표시.** `[직접 실행]`은 이 장을 쓰면서 실제로 실행해 얻은 값이고(.NET 10.0.400, SuperSocketLite 0.22.0, MemoryPack 1.21.4), `[도출]`은 실행하지 않고 코드에서 이끌어 낸 기대값이다. 실습 5는 풀이 연습이다.

### 공통 준비

```powershell
# 저장소 루트에서. 임시 폴더에 복사본을 만든다.
$lab = "$env:TEMP\ch04-lab"
New-Item -ItemType Directory -Force "$lab\sp","$lab\lab" | Out-Null
Copy-Item SharedProtocol\*.cs, SharedProtocol\SharedProtocol.csproj "$lab\sp"
Copy-Item Directory.Packages.props, Directory.Build.props, global.json $lab
Copy-Item GatewayServer\Networking\PacketReceiveFilter.cs, GatewayServer\Networking\NetworkPacket.cs, GatewayServer\Protocol\InternalPacketId.cs "$lab\lab"
```

`$lab\lab\lab.csproj`는 다음과 같이 만든다(저장소에 없는 임시 파일이다). `Directory.Build.props`가 경고를 오류로 바꾸므로 임시 프로젝트에서는 끈다.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
    <NoWarn>$(NoWarn);CS8618;CS8625;CS8600;CS8602;CS8604;CS8603</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\sp\SharedProtocol.csproj" />
    <PackageReference Include="SuperSocketLite2" />
  </ItemGroup>
</Project>
```

### 실습 1. 패킷을 직렬화해 16진수로 읽는다 [직접 실행]

`$lab\lab\Program.cs`에 다음을 넣고 `dotnet run --project $lab\lab\lab.csproj`로 돌린다(임시 코드, 저장소에 없다).

```csharp
using MemoryPack;
using SharedProtocol;

static string Hex(byte[] b) => BitConverter.ToString(b).Replace('-', ' ');
static byte[] Frame<T>(T msg, PacketId id) where T : PacketBase
{
    var bytes = MemoryPackSerializer.Serialize(msg);
    PacketHeader.Write(bytes, id);          // 4.3.1절의 헤더 덮어쓰기
    return bytes;
}

var move = Frame(new MoveInput { Sequence = 7, DirectionX = 1, DirectionY = -1 }, PacketId.MoveInput);
Console.WriteLine($"MoveInput {move.Length}B: {Hex(move)}");
var login = Frame(new LoginRequest { AccountId = 1, EnterFieldToken = "abc" }, PacketId.LoginRequest);
Console.WriteLine($"LoginRequest {login.Length}B: {Hex(login)}");
```

이 장의 실행 결과다.

```text
MoveInput 12B: 06 0C 00 B1 04 04 07 00 00 00 01 FF
LoginRequest 25B: 05 19 00 EA 03 04 01 00 00 00 00 00 00 00 FC FF FF FF 03 00 00 00 61 62 63
```

**확인할 것.** 첫 줄의 값이 4.3.1절의 표와 같은가. `Sequence`를 256으로 바꾸면 6~9번 바이트가 어떻게 바뀌는가(`00 01 00 00`이 되어야 한다, 리틀 엔디언이다). `DirectionY`를 −1에서 +1로 바꾸면 11번 바이트가 `FF`에서 `01`로 바뀌는가. 예상과 다르면 바이트를 한 칸씩 4.3.1절의 표에 대 보자.

### 실습 2. 헤더를 손으로 만들어 수신 필터에 넣는다 [직접 실행]

저장소의 `PacketReceiveFilter`(복사본)를 SuperSocketLite 서버에 붙이고, `TcpClient`로 직접 만든 바이트를 보낸다. 서버 쪽은 다음과 같다(임시 코드).

```csharp
using System.Net.Sockets;
using GatewayServer.Networking;           // 복사한 PacketReceiveFilter, NetworkPacket
using SharedProtocol;
using SuperSocketLite.SocketBase;
using SuperSocketLite.SocketBase.Config;
using SuperSocketLite.SocketBase.Logging;
using SuperSocketLite.SocketBase.Protocol;

public sealed class LabSession : AppSession<LabSession, NetworkPacket> { }

public sealed class LabServer : AppServer<LabSession, NetworkPacket>
{
    public List<string> Received { get; } = new();
    public LabServer() : base(new DefaultReceiveFilterFactory<PacketReceiveFilter, NetworkPacket>())
    {
        NewRequestReceived += (s, p) =>
        { lock (Received) Received.Add($"[id={PacketHeader.ReadId(p.Data)} {p.Data.Length}B]"); };
        SessionClosed += (s, reason) => Console.WriteLine($"    서버가 세션을 닫았다: {reason}");
    }
}
```

서버를 이렇게 연다. `MaxRequestLength`는 Gateway와 똑같이 8,192에 겉봉 22를 더한 값이다. 포트 `6395`는 예시이고 **비어 있는 아무 포트**를 쓴다.

```csharp
var server = new LabServer();
var cfg = new ServerConfig { Name = "lab", Ip = "127.0.0.1", Port = 6395, Mode = SocketMode.Tcp,
    MaxConnectionNumber = 10, MaxRequestLength = 8192 + ClientLinkCipher.Overhead,
    ReceiveBufferSize = 8192, SendBufferSize = 8192 };
server.Setup(new RootConfig(), cfg, logFactory: new ConsoleLogFactory());
if (!server.Start()) return;     // 포트가 이미 쓰이면 시작이 실패한다. 다른 포트로 바꾼다.
```

시험 바이트는 헤더 여섯 칸을 손으로 채워 만든다. 길이(`total`)와 번호(`id`)만 바꿔 가며 보낸다.

```csharp
static byte[] Mk(ushort total, ushort id = 1201, int fill = -1)
{
    var b = new byte[Math.Max(fill >= 0 ? fill : total, 6)];
    b[0] = 0x06;                                                  // MemoryPack 멤버 수 자리
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(1), total);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(3), id);
    b[5] = 4;                                                     // 프로토콜 버전
    return b;
}
// 예: await stream.WriteAsync(Mk(12)) 한 번 = 정상 12바이트 패킷
//     await stream.WriteAsync(Mk(100, fill: 20)) = 길이 거짓말
//     await stream.WriteAsync(Mk(5, fill: 6)) = 헤더보다 작은 길이
```

이 장의 실행 결과는 4.3.5절 표 그대로다. 요약하면 다음과 같다.

| 보낸 것 | 서버가 받은 요청 | 서버의 반응 |
| --- | --- | --- |
| 12바이트 패킷 2개를 한 번에 | 2건 | 유지 |
| 12바이트 패킷을 1바이트씩 | 1건 | 유지 |
| `Mk(100, fill: 20)` | 0건 | 유지(기다림) |
| `Mk(5, fill: 6)`, `Mk(0, fill: 6)` | 0건 | `ProtocolError`로 끊김 |
| `Mk(8213)` | 1건 | 유지 |
| `Mk(8214)` | 0건 | `ProtocolError`로 끊김 |
| `Mk(8215, fill: 6)`, `Mk(65535, fill: 6)` | 0건 | `ProtocolError`로 끊김 |

`MaxRequestLength`를 `+ 1`로 바꾸고 `Mk(8214)`를 다시 보내면 **통과**한다(이 장의 실행에서 확인). 4.3.5절의 한 칸 어긋남이 눈앞에서 재현되는 것이다. **직접 해 볼 것**: 앞 표의 어느 줄이든 `Mk`의 id를 7777로 바꿔 보자. 필터는 번호를 모르므로 결과가 같다. 번호 검사는 디스패처의 몫이기 때문이다. 디스패처까지 시험하고 싶으면 `PacketDispatcher.cs`, `ClientConnectionRegistry.cs`, `SessionRateLimiter.cs`, `ClientSession.cs`, `GatewayOptions.cs`, `GatewayMetrics.cs`, `GatewayErrorCode.cs`를 함께 복사하고 `Microsoft.Extensions.Hosting` 패키지를 더한 뒤, `NewRequestReceived`에서 `dispatcher.Enqueue(packet)`를 부르고 `dispatcher.Map(PacketId.MoveInput, ...)`로 처리기 하나를 등록하면 4.5.2절 표가 그대로 재현된다.

### 실습 3. 필드 순서를 바꿔 기존 호환성 테스트가 잡는지 본다 [직접 실행]

저장소 전체를 임시 폴더에 **복사**하고(저장소 파일은 고치지 않는다) 복사본에서 시험한다.

```powershell
$copy = "$env:TEMP\ch04-repo"
robocopy . $copy /E /XD bin obj .git artifacts TestClient book logs BenchmarkDotNet.Artifacts tools Benchmarks LoadClient EndToEndChecks ImplementationChecks docs .local-data /XF *.log
Set-Location $copy
$filter = "FullyQualifiedName~PacketHeaderTests|FullyQualifiedName~ProtocolCompatibilityTests|FullyQualifiedName~NpcVisualProtocolTests|FullyQualifiedName~ForwardAllowlistTests"
dotnet test tests/UnitTests/UnitTests.csproj --filter $filter
```

원본 그대로의 기대 결과는 **통과 14건**이었다. 이제 **복사본의** `SharedProtocol/Messages.cs`에서 `FieldEnterResponse`의 `WorldId`와 `ChannelId` 번호를 맞바꾼다.

```csharp
[MemoryPackOrder(6)] public int WorldId { get; set; }     // 원래 5
[MemoryPackOrder(5)] public int ChannelId { get; set; }   // 원래 6
```

다시 같은 `dotnet test`를 돌리면 이 장의 결과는 **여전히 통과 14건**이었다. 규약이 가장 위험하다고 한 변경이 아무 테스트도 깨뜨리지 못한다. 같은 방식으로 이 장이 시험한 변조는 다음과 같다(변조마다 원본으로 되돌린 뒤 다음 변조를 가했다).

| 변조(복사본) | 결과 |
| --- | --- |
| `WorldId`·`ChannelId` 번호 맞바꿈 | 통과 14, 실패 0 |
| `FieldEnterResponse.MapId` 를 `int` → `long` | 통과 14, 실패 0 |
| `PacketId.LoginRequest = 1002`를 `1020`으로 | 통과 14, 실패 0 |
| `PacketHeader.ProtocolVersion`을 4에서 5로 | 실패 1(`NpcVisualProtocolTests`의 `Assert.Equal(4, ...)`) |
| `PlayerDeltaData`에 `long` 멤버 2개 추가 | 실패 1(delta 크기 상한 24바이트) |
| 허용 목록에서 `NpcKilled` 삭제 | 실패 1(`ForwardAllowlistTests`) |
| `PacketHeader.MemoryPackStartPos`를 1에서 2로 | 실패 2(`PacketHeaderTests`, `ProtocolCompatibilityTests`) |

**직접 해 볼 것.** 테스트가 못 잡는다고 해서 위험이 없는 것은 아니다. 실습 1의 코드로 `FieldEnterResponse`를 번호 맞바꿈 전후에 직렬화해서 16진수를 비교해 보자. 값(`WorldId=1`, `ChannelId=2`)은 같은데 5~12번 바이트의 순서가 바뀐다. 이 차이를 사람이 아니라 **테스트가** 알아채게 하는 것이 실습 4다.

### 실습 4. 고정 바이트 검사를 더해 같은 변조를 잡는다 [직접 실행]

복사본의 `tests/UnitTests/GoldenBytesLab.cs`로 다음 파일을 새로 만든다(복사본에만 있는 임시 파일이다).

```csharp
using MemoryPack;
using SharedProtocol;
using Xunit;

namespace UnitTests;

public class GoldenBytesLab
{
    [Fact]
    public void FieldEnterResponse의_바이트가_고정돼_있다()
    {
        var bytes = MemoryPackSerializer.Serialize(new FieldEnterResponse
        {
            Result = 0, CharacterId = 42, WorldId = 1, ChannelId = 2, MapId = 3,
            SpawnX = 1312f, SpawnY = 896f, MapDataVersion = 2, ResumeToken = "token",
        });
        PacketHeader.Write(bytes, PacketId.FieldEnterResponse);

        Assert.Equal(
            "0C35004D0404" + "0000" + "2A00000000000000" + "01000000" + "02000000" + "03000000"
            + "0000A444" + "00006044" + "02000000" + "FAFFFFFF0500000074" + "6F6B656E",
            Convert.ToHexString(bytes));
    }

    [Fact]
    public void 패킷_ID는_한번_쓰면_바뀌지_않는다()
    {
        Assert.Equal(1002, (int)PacketId.LoginRequest);
        Assert.Equal(1201, (int)PacketId.MoveInput);
        Assert.Equal(1101, (int)PacketId.FieldEnterResponse);
    }
}
```

문자열의 16진수는 실습 1과 같은 방식으로 `FieldEnterResponse`를 직렬화해 얻은 53바이트(`0C 35 00 4D 04 04 ...`)를 필드 단위로 끊어 적은 것이다. 원본에서는 이 장의 실행에서 **통과 16건**(기존 14 + 새 2)이었다. 실습 3의 세 변조를 다시 가하면 다음과 같다.

| 변조 | 결과 |
| --- | --- |
| 번호 맞바꿈 | 실패 1(`FieldEnterResponse의_바이트가_고정돼_있다`) |
| `MapId` `int` → `long` | 실패 1(같은 테스트) |
| `LoginRequest = 1020` | 실패 1(`패킷_ID는_한번_쓰면_바뀌지_않는다`) |

이 검사에는 비용이 있다. 필드를 정당하게 **추가**할 때도 16진수를 고쳐야 한다. 그것이 바로 목적이다. "이 변경이 옛 클라이언트에 영향을 주는가?"를 사람이 한 번 더 묻게 한다. 다만 81개 DTO 전부에 걸면 유지 비용이 이득을 넘는다(4.4.5절).

### 실습 5. 16진수 덤프를 손으로 읽는다 [풀이 연습]

서버 로그나 네트워크 캡처에서 이런 덤프를 만났다고 하자.

```text
05 19 00 EA 03 04 01 00 00 00 00 00 00 00 FC FF FF FF 03 00 00 00 61 62 63
```

종이에 다음 질문의 답을 적고 아래 풀이와 비교한다.

1. 패킷의 전체 길이는? 덤프의 바이트 수와 같은가.
2. 어느 패킷인가(번호와 이름)? 공개 패킷인가 내부 패킷인가.
3. 프로토콜 버전은?
4. 본문의 첫 8바이트는 무엇인가? 값은?
5. 마지막 부분의 `61 62 63`은?

**풀이.** (1) 1~2번 바이트 `19 00` = 0x0019 = 25이고 덤프도 25바이트다. (2) 3~4번 `EA 03` = 0x03EA = 1002로 `LoginRequest`다. `PacketId` enum의 공개 패킷(1000번대)이다. (3) 5번 `04`로 버전 4다. (4) 6~13번의 `01 00 00 00 00 00 00 00`은 `AccountId`(`long`) = 1이다. (5) `61 62 63`은 "abc"의 UTF-8이고 그 앞의 `FC FF FF FF 03 00 00 00`이 4.3.4절에서 본 문자열 길이 칸이다. 만약 `19 00`이 `1A 00`(26)이었다면 어떻게 될까. 필터가 26바이트를 기다리므로 1바이트가 더 올 때까지 이 패킷이 완성되지 않고, 다음 패킷의 첫 바이트를 삼켜 **그 뒤 프레이밍이 전부 어긋난다.** 길이 접두사 방식의 약점이자, 길이를 틀리게 쓴 패킷을 봤을 때 가장 먼저 의심할 것이다.

### 실습 6. 임시 코드로 직렬화 크기를 잰다 [직접 실행]

실습 1의 `Frame` 함수로 크기를 재 본다. 이 장의 값은 4.3.4절의 표와 같다.

```csharp
void Size(string name, byte[] b) => Console.WriteLine($"{name} {b.Length}B");
Size("LeaveFieldRequest", Frame(new LeaveFieldRequest(), PacketId.LeaveFieldRequest));          // 6B
Size("LoginResponse", Frame(new LoginResponse { Result = 0 }, PacketId.LoginResponse));         // 8B
Size("EntityDelta(빈)", Frame(new EntityDelta { }, PacketId.EntityDelta));                      // 46B
Size("PlayerDeltaData", MemoryPackSerializer.Serialize(
    new PlayerDeltaData { CharacterId = 1, X = 1312, Y = 896, Facing = 64 }));                  // 15B (헤더 없음)
```

여기에 봉인 크기(`ClientLinkCipher.SealedSize(12)` = 34)와 전달 프레임 크기(`ForwardPublicFrame.FrameSize(36, 46)` = 113)도 불러 보자. 이 장의 실행에서 `ForwardMoveInput`(세션 ID 36자, 입장 ID 32자)은 **110바이트**였다. **직접 해 볼 것**: `EnterFieldToken`을 43자로 늘리면 `LoginRequest`가 몇 바이트가 되는가(이 장은 65바이트였다). 세션 ID를 문자열 대신 `Guid` 16바이트로 바꾼다면 `ForwardMoveInput`이 몇 바이트로 줄까. 이 장이 이 계산을 하지는 않았으니 계산해 두었다가 실제로 재 보자.

### 도전 과제

- `ChannelChangeResponse`(1105)를 `ForwardableToClient`에 넣고 `ForwardAllowlistTests`의 기대 목록도 고쳐라(**복사본에서**). 그런 뒤 "Field가 `QueuePublic`으로 쓰는 번호가 허용 목록에 모두 들어 있는가"를 **코드에서 뽑아** 확인하는 테스트의 뼈대를 써 보라. 소스 파일을 정규식으로 읽는 방법과 리플렉션으로 읽는 방법 중 어느 쪽이 덜 깨지기 쉬운가.
- 4.3.5절의 한 칸 어긋남을 고치려면 어디를 바꿔야 하는가. (a) `MaxRequestLength`에 1을 더하기, (b) 필터의 상한을 `SecureFrame.MaxSize - 1`로 낮추기. 두 방법의 의미가 어떻게 다른지 설명하고, 실습 2의 임시 서버로 경계 시험을 더하라.
- `PacketId` enum의 모든 값이 대역 규칙(1000~1999 공개, 2200·2300번대 공개, 2000~2099 링크 전용)을 지키는지 리플렉션으로 검사하는 테스트를 써 보라. 규칙의 예외(1999, 폐기 1202)를 어떻게 표현할 것인가.
- `ForwardPublicFrame.TryRead`가 들어 있는 클라이언트 패킷의 `TotalSize`가 실제 길이와 같은지도 검사하도록 확장해 보라(복사본). 이 장의 30바이트·255 사례에 새 사례를 더하라.
- `LoginRequest`의 끝 번호에 `ClientVersion` 문자열을 추가하고(복사본), 추가 전의 `LoginRequest`를 그대로 복사한 `LegacyLoginRequest`로 새 바이트를 읽어라. 4.4.2절의 표처럼 어떤 예외가 나는가. 반대 방향(옛 바이트를 새 클래스로)은 어떻게 되는가.

---

## 4.8 정리와 다음 장 연결

- **TCP는 바이트 스트림이라 경계를 우리가 만든다.** 이 저장소는 맨 앞 6바이트 헤더에 `TotalSize`(길이 접두사)를 넣고, 수신 필터가 6바이트를 모은 뒤 본문 길이를 구해 패킷을 자른다. 조각이 어떻게 와도 같은 패킷이 나온다.
- **헤더는 MemoryPack 객체의 앞부분이다.** 0번 바이트는 멤버 수, 1~2번 `TotalSize`, 3~4번 `PacketId`, 5번 프로토콜 버전. 직렬화가 끝난 배열을 `PacketHeader.Write`가 덮어쓴다. 숫자는 리틀 엔디언이다.
- **번호는 세 종류다.** 공개 패킷(`PacketId`), 링크 패킷(`InternalFieldPacketId`), Gateway 내부(`InternalPacketId`, 8000 이상). 서버는 모르는 번호를 보내는 클라이언트를 끊고, 클라이언트는 모르는 번호를 무시한다.
- **각 층은 자기 몫만 검사한다.** 필터는 길이, 디스패처는 번호와 속도, 처리기는 값이다. 어느 층에서든 걸리면 세션을 끊는 것이 서버의 일관된 답이다. 단 필터는 시간 제한이 없다.
- **Field가 만든 바이트는 허용 목록을 통과해야 클라이언트에 닿는다.** 빠뜨리면 로그도 지표도 없이 조용히 사라진다.
- **필드 순서가 곧 계약이다.** 끝 번호로만 추가하고 버전을 올려 함께 배포한다. 번호·타입·ID 변경은 파손이다. 이 저장소의 단위 테스트는 이것을 **못 잡는다.** 고정 바이트 검사가 필요하다.
- **버전 번호가 네 개다.** 빌드 버전(HTTP), 프로토콜 버전(헤더), 링크 버전, 맵 자료 버전. 모두 "정확히 같아야 통과"다.

이 장이 찾은 약점(호환성 테스트의 구멍, 대역 주석 불일치, 8,214 한 칸 어긋남, 필터 시간 제한 없음, 허용 목록의 침묵, TestClient 수신 루프)은 4.6절에 적었다. 상용 품질은 약점이 없다는 뜻이 아니라 **약점을 알고, 안전망 위에 두고, 기록해 두는 것**이다.

다음 **5장 연결과 암호화**는 이 장의 6바이트 헤더 **바깥**을 다룬다. 이 장에서 "겉봉"이라고만 불렀던 `SecureFrame`(번호 1999)이 어떻게 만들어지는지, ECDHE 손교환과 AES-GCM 순번이 어떻게 맞물리는지, SuperSocketLite 세션이 연결을 어떻게 다루는지를 본다. 그 다음 **6장 공통 라이브러리 지도**가 이 장에서 계속 나온 `SharedProtocol` 프로젝트를 포함한 공통 라이브러리 다섯 개가 서로 어떻게 의존하는지를 그린다. 그 뒤 7장부터는 이 형식이 실제로 쓰이는 로그인과 입장의 이야기가 이어진다(이미 쓴 3부는 이 장을 전제로 한다).

**함께 읽을 문서**: [패킷 규약과 호환성 규칙](../../docs/network-protocol.md), [보안](../../docs/security.md)(프로토콜 무결성 5절), [AOI 구현](../../docs/aoi-implementation.md)(시야 패킷 모양), [서버 아키텍처](../../docs/architecture.md), [용어집](../../docs/glossary.md), [겪은 실패와 교훈](../../docs/lessons-learned.md).


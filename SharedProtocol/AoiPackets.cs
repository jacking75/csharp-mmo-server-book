using MemoryPack;

namespace SharedProtocol;

// 관심 영역(AOI) 안에서 일어난 변화를 세 가지 사건으로 나눠 보낸다.
//
//   EntityEnter — 시야에 처음 들어온 엔티티. 전체 상태와 외형을 담는다.
//   EntityDelta — 계속 보이는 엔티티 중 상태가 바뀐 것. 바뀐 필드만 담는다.
//   EntityLeave — 시야에서 사라진 엔티티. ID만 담는다.
//
// 한 tick의 사건을 종류별로 한 통씩 묶어 보낸다. 엔티티마다 패킷을 따로 보내면
// 6바이트 헤더와 TCP 프레이밍이 내용보다 커진다. Leave → Enter → Delta 순서로 보내
// 클라이언트의 가시 집합이 항상 서버와 같은 순서로 바뀐다.
//
// Enter/Leave는 가시 집합 자체를 바꾸므로 순서를 지켜야 하고, Delta는 같은 엔티티의
// 오래된 값을 최신 값으로 덮어써도 결과가 같으므로 병합해도 된다. 느린 세션에서
// 위치 Delta를 최신 하나로 합칠 수 있는 근거가 이것이다.

/// <summary>시야에 새로 들어온 엔티티. 클라이언트가 이 정보만으로 엔티티를 만들 수 있어야 한다.</summary>
[MemoryPackable]
public partial class EntityEnter : PacketBase
{
    [MemoryPackOrder(3)] public int MapId { get; set; }
    [MemoryPackOrder(4)] public int MapDataVersion { get; set; }
    [MemoryPackOrder(5)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(6)] public long ServerTick { get; set; }
    [MemoryPackOrder(7)] public PlayerEnterData[] Players { get; set; } = [];
    [MemoryPackOrder(8)] public NpcEnterData[] Npcs { get; set; } = [];
}

[MemoryPackable]
public partial class PlayerEnterData
{
    [MemoryPackOrder(0)] public long CharacterId { get; set; }
    [MemoryPackOrder(1)] public string NickName { get; set; } = string.Empty;
    [MemoryPackOrder(2)] public ushort X { get; set; }
    [MemoryPackOrder(3)] public ushort Y { get; set; }
    [MemoryPackOrder(4)] public byte Facing { get; set; }
    [MemoryPackOrder(5)] public PlayerAppearance Appearance { get; set; } = new();
    [MemoryPackOrder(6)] public int Hp { get; set; }
    [MemoryPackOrder(7)] public int MaxHp { get; set; }
    [MemoryPackOrder(8)] public int Level { get; set; }
    [MemoryPackOrder(9)] public bool Dead { get; set; }
    [MemoryPackOrder(10)] public PlayerBuffData[] Buffs { get; set; } = [];
    [MemoryPackOrder(11)] public long AttackSequence { get; set; }
}

[MemoryPackable]
public partial class NpcEnterData
{
    [MemoryPackOrder(0)] public long NpcId { get; set; }
    [MemoryPackOrder(1)] public ushort X { get; set; }
    [MemoryPackOrder(2)] public ushort Y { get; set; }
    [MemoryPackOrder(3)] public byte Facing { get; set; }
    [MemoryPackOrder(4)] public int Hp { get; set; }
    [MemoryPackOrder(5)] public int MaxHp { get; set; }
    [MemoryPackOrder(6)] public int NpcTypeId { get; set; }
    [MemoryPackOrder(7)] public long AttackSequence { get; set; }
}

/// <summary>
/// 이번 tick에 바뀐 것들. 바뀐 것이 없어도 매 주기 보낸다 —
/// <see cref="LastProcessedInputSequence"/>가 클라이언트 예측 보정의 기준이라 끊기면 안 된다.
/// </summary>
[MemoryPackable]
public partial class EntityDelta : PacketBase
{
    [MemoryPackOrder(3)] public int MapId { get; set; }
    [MemoryPackOrder(4)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(5)] public long ServerTick { get; set; }

    /// <summary>서버가 마지막으로 반영한 내 입력 번호. 이 번호 뒤의 입력만 다시 적용한다.</summary>
    [MemoryPackOrder(6)] public uint LastProcessedInputSequence { get; set; }

    /// <summary>내 권위 위치. 남의 위치와 달리 양자화하지 않는다 — 보정 기준이라 오차가 그대로 떨림이 된다.</summary>
    [MemoryPackOrder(7)] public float SelfX { get; set; }
    [MemoryPackOrder(8)] public float SelfY { get; set; }

    [MemoryPackOrder(9)] public PlayerDeltaData[] Players { get; set; } = [];
    [MemoryPackOrder(10)] public NpcDeltaData[] Npcs { get; set; } = [];

    /// <summary>내 현재 이동 속도(픽셀/초, 직업·버프 반영). 클라이언트 예측이 서버와 같은 걸음 크기로 움직이게 한다.</summary>
    [MemoryPackOrder(11)] public float SelfMoveSpeed { get; set; }
}

/// <summary>
/// 바뀐 것만 싣는다. 위치는 거의 매 주기 바뀌므로 늘 싣고, 나머지(HP·레벨·생사·버프)는
/// 실제로 바뀐 주기에만 <see cref="State"/>를 채워 보낸다.
///
/// 나머지를 따로 뺀 이유는 그래야 바이트가 실제로 줄기 때문이다. 처음에는 필드마다 nullable을 뒀는데,
/// MemoryPack은 <c>Nullable&lt;T&gt;</c>를 구조체 통째로 적어 <c>int?</c> 하나가 비어 있어도 8바이트를 쓴다.
/// 반면 참조가 null이면 1바이트 표식 하나로 끝난다 — 그 1바이트가 곧 "이번엔 안 바뀌었다"는 변경 표시다.
/// </summary>
[MemoryPackable]
public partial class PlayerDeltaData
{
    [MemoryPackOrder(0)] public long CharacterId { get; set; }
    [MemoryPackOrder(1)] public ushort X { get; set; }
    [MemoryPackOrder(2)] public ushort Y { get; set; }
    [MemoryPackOrder(3)] public byte Facing { get; set; }
    [MemoryPackOrder(4)] public PlayerStateDelta? State { get; set; }
}

/// <summary>위치를 뺀 나머지 상태. 바뀐 주기에만 실린다.</summary>
[MemoryPackable]
public partial class PlayerStateDelta
{
    [MemoryPackOrder(0)] public int Hp { get; set; }
    [MemoryPackOrder(1)] public int Level { get; set; }
    [MemoryPackOrder(2)] public bool Dead { get; set; }
    [MemoryPackOrder(3)] public PlayerBuffData[] Buffs { get; set; } = [];
    [MemoryPackOrder(4)] public long AttackSequence { get; set; }
}

[MemoryPackable]
public partial class NpcDeltaData
{
    [MemoryPackOrder(0)] public long NpcId { get; set; }
    [MemoryPackOrder(1)] public ushort X { get; set; }
    [MemoryPackOrder(2)] public ushort Y { get; set; }
    [MemoryPackOrder(3)] public byte Facing { get; set; }
    [MemoryPackOrder(4)] public NpcStateDelta? State { get; set; }
}

[MemoryPackable]
public partial class NpcStateDelta
{
    [MemoryPackOrder(0)] public int Hp { get; set; }
    [MemoryPackOrder(1)] public long AttackSequence { get; set; }
}

/// <summary>시야에서 사라졌다. 클라이언트는 이 ID를 화면에서 지운다.</summary>
[MemoryPackable]
public partial class EntityLeave : PacketBase
{
    [MemoryPackOrder(3)] public int MapId { get; set; }
    [MemoryPackOrder(4)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(5)] public long ServerTick { get; set; }
    [MemoryPackOrder(6)] public long[] Players { get; set; } = [];
    [MemoryPackOrder(7)] public long[] Npcs { get; set; } = [];
}

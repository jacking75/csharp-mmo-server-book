using System.Collections.Generic;
using Microsoft.Xna.Framework;
using SharedProtocol;
using TestClient.Model;
using TestClient.Rendering;

namespace TestClient.Networking;

/// <summary>
/// 서버가 보내 주는 Enter·Delta·Leave를 모아 "지금 화면에 있어야 할 것"을 만든다(N02).
///
/// 예전에는 스냅샷 한 통에 맵 전체가 들어 있어 클라이언트가 매번 통째로 갈아 끼웠다. 지금은
/// 서버가 차이만 보내므로 이 집합을 클라이언트가 직접 들고 있어야 한다. 그 대신 받는 양이
/// 맵 인원이 아니라 시야 안 엔티티 수에 비례한다.
///
/// 맵 전이·재접속으로 route가 바뀌면 <see cref="Clear"/>로 비운다. 서버도 그 세션의 시야 기억을
/// 함께 지우므로 다음 주기에 보이는 것이 전부 Enter로 다시 온다.
/// </summary>
public sealed class OnlineVision
{
    public Dictionary<long, OnlinePlayerView> Players { get; } = [];
    public Dictionary<long, OnlineNpcView> Npcs { get; } = [];

    public int MapId { get; private set; }
    public long RouteEpoch { get; private set; }
    public long ServerTick { get; private set; }

    /// <summary>서버가 마지막으로 반영한 내 입력 번호. 예측 보정의 기준이다(N06).</summary>
    public uint LastProcessedInputSequence { get; private set; }

    /// <summary>서버가 확정한 내 위치. 양자화하지 않은 값이라 보정 기준으로 쓸 수 있다(N06).</summary>
    public Vector2 SelfPosition { get; private set; }

    /// <summary>delta를 한 번이라도 받았는가. 받기 전에는 보정할 기준이 없다.</summary>
    public bool HasServerState { get; private set; }

    public void Clear()
    {
        Players.Clear();
        Npcs.Clear();
        ServerTick = 0;
        HasServerState = false;
    }

    public void Reset(int mapId, long routeEpoch)
    {
        Clear();
        MapId = mapId;
        RouteEpoch = routeEpoch;
    }

    /// <summary>지나간 route의 패킷인가. 맵 전이 직후에 늦게 도착한 것들을 걸러 낸다.</summary>
    public bool IsStale(long routeEpoch, long serverTick)
        => routeEpoch < RouteEpoch || (routeEpoch == RouteEpoch && serverTick < ServerTick);

    public void Apply(EntityEnter enter)
    {
        if (IsStale(enter.RouteEpoch, enter.ServerTick)) return;
        Advance(enter.MapId, enter.RouteEpoch, enter.ServerTick);
        foreach (var player in enter.Players) Players[player.CharacterId] = new OnlinePlayerView(player);
        foreach (var npc in enter.Npcs) Npcs[npc.NpcId] = new OnlineNpcView(npc);
    }

    public void Apply(EntityLeave leave)
    {
        if (IsStale(leave.RouteEpoch, leave.ServerTick)) return;
        Advance(leave.MapId, leave.RouteEpoch, leave.ServerTick);
        foreach (var characterId in leave.Players) Players.Remove(characterId);
        foreach (var npcId in leave.Npcs) Npcs.Remove(npcId);
    }

    public void Apply(EntityDelta delta)
    {
        if (IsStale(delta.RouteEpoch, delta.ServerTick)) return;
        Advance(delta.MapId, delta.RouteEpoch, delta.ServerTick);
        // Enter를 아직 못 받은 엔티티의 delta는 버린다. 만들 수 있는 정보가 없다.
        foreach (var player in delta.Players)
            if (Players.TryGetValue(player.CharacterId, out var view)) view.Apply(player);
        foreach (var npc in delta.Npcs)
            if (Npcs.TryGetValue(npc.NpcId, out var view)) view.Apply(npc);
        LastProcessedInputSequence = delta.LastProcessedInputSequence;
        SelfPosition = new Vector2(delta.SelfX, delta.SelfY);
        HasServerState = true;
    }

    /// <summary>남의 캐릭터는 두 갱신 사이를 메워 그린다. 100ms마다 순간 이동하는 것처럼 보이지 않게(N06).</summary>
    public void Interpolate(float elapsedSeconds)
    {
        foreach (var player in Players.Values) player.Interpolate(elapsedSeconds);
        foreach (var npc in Npcs.Values) npc.Interpolate(elapsedSeconds);
    }

    private void Advance(int mapId, long routeEpoch, long serverTick)
    {
        MapId = mapId;
        RouteEpoch = routeEpoch;
        ServerTick = serverTick;
    }
}

public sealed class OnlinePlayerView
{
    public OnlinePlayerView(PlayerEnterData data)
    {
        CharacterId = data.CharacterId;
        NickName = data.NickName;
        Position = Target = Decode(data.X, data.Y);
        Appearance = data.Appearance;
        Facing = data.Facing;
        AttackSequence = data.AttackSequence;
        Hp = data.Hp;
        MaxHp = data.MaxHp;
        Level = data.Level;
        Dead = data.Dead;
        Buffs = data.Buffs;
        Character = Character.FromOnline(data.NickName, data.Appearance.BodyType, data.Appearance.ClassCode);
        Character.ApplyAppearance(data.Appearance);
    }

    public long CharacterId { get; }
    public string NickName { get; }
    public Character Character { get; }
    public Vector2 Position { get; private set; }
    public Vector2 Target { get; private set; }
    public PlayerAppearance Appearance { get; private set; }
    public int Hp { get; private set; }
    public int MaxHp { get; }
    public int Level { get; private set; }
    public bool Dead { get; private set; }
    public PlayerBuffData[] Buffs { get; private set; }
    public byte Facing { get; private set; }
    public long AttackSequence { get; private set; }
    public float Age { get; private set; }
    public float HitAge { get; private set; } = 10;
    public float AttackAge { get; private set; } = 10;
    public float CastAge { get; private set; } = 10;
    public bool Moving => Vector2.DistanceSquared(Position, Target) > .5f;
    public Pose? ActionPose => Dead ? Pose.Idle : HitAge < .18f ? Pose.Hit(HitAge / .18f)
        : CastAge < .55f ? Pose.Cast(CastAge / .55f) : AttackAge < .4f ? Pose.Attack(AttackAge / .4f) : null;

    public void PlaySkill(int skillId)
    {
        if (skillId is 1001 or 3001) AttackAge = 0;
        else CastAge = 0;
    }

    public void Apply(PlayerDeltaData delta)
    {
        Target = Decode(delta.X, delta.Y);
        Facing = delta.Facing;
        // State가 비어 있으면 위치만 바뀐 주기다. 나머지는 그대로 둔다(N04).
        if (delta.State is not { } state) return;
        if (state.Hp < Hp) HitAge = 0;
        if (state.AttackSequence > AttackSequence) AttackAge = 0;
        AttackSequence = state.AttackSequence;
        Hp = state.Hp;
        Level = state.Level;
        Dead = state.Dead;
        Buffs = state.Buffs;
    }

    public void ApplyAppearance(PlayerAppearance appearance)
    {
        Appearance = appearance;
        Character.ApplyAppearance(appearance);
    }

    public void Interpolate(float elapsedSeconds)
    {
        Age += elapsedSeconds;
        HitAge += elapsedSeconds;
        AttackAge += elapsedSeconds;
        CastAge += elapsedSeconds;
        Position = Vector2.Lerp(Position, Target, MathHelper.Clamp(elapsedSeconds / .1f, 0f, 1f));
    }

    private static Vector2 Decode(ushort x, ushort y) => new(WorldCoordinate.Decode(x), WorldCoordinate.Decode(y));
}

public sealed class OnlineNpcView
{
    public OnlineNpcView(NpcEnterData data)
    {
        NpcId = data.NpcId;
        NpcTypeId = data.NpcTypeId;
        AttackSequence = data.AttackSequence;
        Facing = data.Facing;
        Position = Target = new Vector2(WorldCoordinate.Decode(data.X), WorldCoordinate.Decode(data.Y));
        Hp = data.Hp;
        MaxHp = data.MaxHp;
    }

    public long NpcId { get; }
    public int NpcTypeId { get; }
    public long AttackSequence { get; private set; }
    public float AttackAge { get; private set; } = 10;
    public byte Facing { get; private set; }
    public float Age { get; private set; }
    public float HitAge { get; private set; } = 10;
    public bool Moving => Vector2.DistanceSquared(Position, Target) > .5f;
    public Vector2 Position { get; private set; }
    public Vector2 Target { get; private set; }
    public int Hp { get; private set; }
    public int MaxHp { get; }

    public void Apply(NpcDeltaData delta)
    {
        Target = new Vector2(WorldCoordinate.Decode(delta.X), WorldCoordinate.Decode(delta.Y));
        Facing = delta.Facing;
        if (delta.State is { } changed && changed.Hp < Hp) HitAge = 0;
        if (delta.State is { } state)
        {
            if (state.AttackSequence > AttackSequence) AttackAge = 0;
            AttackSequence = state.AttackSequence;
            Hp = state.Hp;
        }
    }

    public void Interpolate(float elapsedSeconds)
    {
        Age += elapsedSeconds;
        AttackAge += elapsedSeconds;
        HitAge += elapsedSeconds;
        Position = Vector2.Lerp(Position, Target, MathHelper.Clamp(elapsedSeconds / .1f, 0f, 1f));
    }
}

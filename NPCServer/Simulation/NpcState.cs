using SharedProtocol;
namespace NPCServer.Simulation;
public sealed class NpcState(NpcSpawnData data, int maxHp)
{
    private const int RetaliationDamage = 5;
    private const long RespawnDelayMs = 5000;

    public NpcSpawnData Data { get; } = data;
    public bool Dirty { get; private set; }
    public int MaxHp { get; } = maxHp;
    public int Hp { get; private set; } = maxHp;
    public bool Alive => Hp > 0;
    private long _respawnAtUnixMs;

    public void Tick()
    {
        if (!Alive)
        {
            if (Environment.TickCount64 >= _respawnAtUnixMs) Respawn();
            return;
        }
        var tx=Data.PatrolTarget==0?Data.SpawnX:Data.PatrolX;var ty=Data.PatrolTarget==0?Data.SpawnY:Data.PatrolY;var dx=tx-Data.PositionX;var dy=ty-Data.PositionY;var d=MathF.Sqrt(dx*dx+dy*dy);if(d<=.01f){Data.PatrolTarget=(byte)(1-Data.PatrolTarget);Dirty=true;return;}var step=Math.Min(Data.MoveSpeed*.1f,d);var x=Data.PositionX+dx/d*step;var y=Data.PositionY+dy/d*step;if(!SharedWorld.MapCatalog.IsWalkable(Data.MapId,x,y)){Data.PatrolTarget=(byte)(1-Data.PatrolTarget);Dirty=true;return;}Data.PositionX=x;Data.PositionY=y;Dirty=true;
    }

    public int TakeDamage(int damage)
    {
        if (!Alive) return 0;
        Hp = Math.Max(0, Hp - damage);
        if (Hp == 0) { _respawnAtUnixMs = Environment.TickCount64 + RespawnDelayMs; return 0; }
        return RetaliationDamage;
    }

    private void Respawn()
    {
        Hp = MaxHp;
        Data.PositionX = Data.SpawnX;
        Data.PositionY = Data.SpawnY;
        Data.PatrolTarget = 0;
        Dirty = true;
    }

    public NpcStateData Save()=>new(){NpcId=Data.NpcId,PositionX=Data.PositionX,PositionY=Data.PositionY,PatrolTarget=Data.PatrolTarget,ExpectedVersion=Data.StateVersion};
    public void Saved(NpcStateData saved){if(saved.NpcId==Data.NpcId){Data.StateVersion=saved.StateVersion;Dirty=false;}}
    public NpcSnapshot Snapshot()=>new(){NpcId=Data.NpcId,X=Data.PositionX,Y=Data.PositionY,Hp=Hp,MaxHp=MaxHp};
}

using SharedProtocol;
namespace NPCServer.Simulation;
public sealed class NpcState(NpcSpawnData data, int maxHp, TimeProvider time)
{
    private const int RetaliationDamage = 5;
    // 죽은 뒤 얼마나 지났는지를 재므로 단조 증가 눈금을 쓴다.
    private static readonly TimeSpan RespawnDelay = TimeSpan.FromSeconds(5);

    public NpcSpawnData Data { get; } = data;
    public bool Dirty { get; private set; }
    public int MaxHp { get; } = maxHp;
    public int Hp { get; private set; } = maxHp;
    public bool Alive => Hp > 0;
    private readonly TimeProvider _time = time;
    private long _diedAtTimestamp;

    public void Tick()
    {
        if (!Alive)
        {
            if (_time.GetElapsedTime(_diedAtTimestamp) >= RespawnDelay) Respawn();
            return;
        }
        var tx=Data.PatrolTarget==0?Data.SpawnX:Data.PatrolX;var ty=Data.PatrolTarget==0?Data.SpawnY:Data.PatrolY;var dx=tx-Data.PositionX;var dy=ty-Data.PositionY;var d=MathF.Sqrt(dx*dx+dy*dy);if(d<=.01f){Data.PatrolTarget=(byte)(1-Data.PatrolTarget);Dirty=true;return;}var step=Math.Min(Data.MoveSpeed*.1f,d);var x=Data.PositionX+dx/d*step;var y=Data.PositionY+dy/d*step;if(!SharedWorld.MapCatalog.IsWalkable(Data.MapId,x,y)){Data.PatrolTarget=(byte)(1-Data.PatrolTarget);Dirty=true;return;}Data.PositionX=x;Data.PositionY=y;Dirty=true;
    }

    public int TakeDamage(int damage)
    {
        if (!Alive) return 0;
        Hp = Math.Max(0, Hp - damage);
        if (Hp == 0) { _diedAtTimestamp = _time.GetTimestamp(); return 0; }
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

using System.Collections.Concurrent;
using SharedProtocol;

namespace NPCServer.Simulation;

public sealed class NpcCombatQueue
{
    private readonly ConcurrentQueue<(NpcDamageRequest Request, TaskCompletionSource<NpcDamageResult> Completion)> _queue = new();

    public Task<NpcDamageResult> EnqueueAsync(NpcDamageRequest request)
    {
        var completion = new TaskCompletionSource<NpcDamageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue((request, completion));
        return completion.Task;
    }

    public void Drain(List<NpcState> npcs)
    {
        while (_queue.TryDequeue(out var item))
        {
            var npc = npcs.FirstOrDefault(x => x.Data.NpcId == item.Request.NpcId);
            if (npc is null) { item.Completion.SetResult(new NpcDamageResult { Found = false }); continue; }
            var retaliation = npc.TakeDamage(item.Request.Damage);
            item.Completion.SetResult(new NpcDamageResult { Found = true, Hp = npc.Hp, MaxHp = npc.MaxHp, Alive = npc.Alive, RetaliationDamage = retaliation });
        }
    }
}

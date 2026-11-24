using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SharedDiscovery;

namespace LoginServer.Infrastructure.Discovery;

/// <summary>
/// 등록소를 주기적으로 읽어 "채널을 늘릴까 줄일까"를 정한다.
///
/// <b>왜 로그인 서버인가.</b> 판단은 월드마다 하나여야 한다 — Gateway 마다 돌리면 같은 판단이 여러 번
/// 나오고, Field 에서 돌리면 자기 자신을 내리라는 판단을 하게 된다. 로그인 서버는 월드에 속하지 않는
/// 단일 프로세스이고 이미 등록소를 읽고 있어, 이 판단을 둘 자리로 알맞다.
///
/// <b>여기서 프로세스를 띄우거나 내리지는 않는다.</b> 그것은 오케스트레이터의 일이고, 이 저장소에는
/// 오케스트레이터가 없다. 대신 판단을 남기고 <c>/ops/scaling</c> 으로 내보낸다 —
/// <c>tools/ops/Invoke-AutoScale.ps1</c> 이 그것을 읽어 실제로 움직인다. 판단과 실행을 나눈 덕에
/// 실행 쪽이 무엇이든(로컬 스크립트든 쿠버네티스든) 판단은 그대로 쓸 수 있다.
/// </summary>
public sealed class ScalingWatcher(
    ServiceRegistry registry,
    IMasterDataProvider master,
    ScalingPolicy policy,
    TimeProvider time,
    ILogger<ScalingWatcher> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<int, ScalingAdvisor> _advisors = new();
    private readonly ConcurrentDictionary<int, IReadOnlyList<ScalingDecision>> _latest = new();

    /// <summary>월드별 최신 판단. 운영 API 가 이것을 그대로 내보낸다.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<ScalingDecision>> Latest => _latest;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(policy.IntervalSeconds), time);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    Evaluate();
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Scaling evaluation failed.");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Evaluate()
    {
        foreach (var world in master.GetWorlds())
        {
            var fields = registry.Lookup(world.WorldId, "field");
            if (fields.Count == 0)
            {
                continue;
            }

            _latest[world.WorldId] = EvaluateWorld(world.WorldId, fields);
        }
    }

    // Field 하나가 여러 맵을 맡을 수 있으므로 맵마다 따로 센다 — 정원도 부하도 맵 단위의 이야기다.
    private List<ScalingDecision> EvaluateWorld(int worldId, IReadOnlyList<ServiceRegistration> fields)
    {
        var decisions = new List<ScalingDecision>();
        var advisor = _advisors.GetOrAdd(worldId, _ => new ScalingAdvisor(policy, time));

        foreach (var group in fields.SelectMany(field => field.MapIds.Select(mapId => (MapId: mapId, Field: field)))
                                    .GroupBy(entry => entry.MapId))
        {
            var channels = group
                .Select(entry => new ChannelLoad(entry.MapId, entry.Field.ChannelId, entry.Field.ServiceId,
                    entry.Field.Characters, entry.Field.MaxCharacters))
                .ToArray();
            var decision = advisor.Evaluate(group.Key, channels);
            decisions.Add(decision);

            if (decision.Action != ScalingAction.None)
            {
                logger.LogWarning("Scaling decision. World={WorldId} Map={MapId} Action={Action} Channel={ChannelId} Reason={Reason}",
                    worldId, decision.MapId, decision.Action, decision.ChannelId, decision.Reason);
            }
        }

        return decisions;
    }
}

namespace SharedDiscovery;

/// <summary>무엇을 하라고 말하는가.</summary>
public enum ScalingAction
{
    /// <summary>지금은 아무것도 하지 않는다.</summary>
    None,

    /// <summary>채널을 하나 더 띄운다.</summary>
    ScaleOut,

    /// <summary>가장 한산한 채널을 내린다.</summary>
    ScaleIn,
}

/// <summary>한 맵의 채널 하나가 지금 얼마나 차 있는가.</summary>
public sealed record ChannelLoad(int MapId, int ChannelId, string ServiceId, int Characters, int Capacity);

/// <summary>판단 하나. 사람이 읽을 이유가 함께 온다 — 이유 없는 자동 판단은 아무도 믿지 않는다.</summary>
public sealed record ScalingDecision(ScalingAction Action, int MapId, int ChannelId, string ServiceId, string Reason)
{
    public static ScalingDecision Idle(int mapId, string reason) => new(ScalingAction.None, mapId, 0, string.Empty, reason);
}

/// <summary>
/// 언제 채널을 늘리고 줄일지 정한다.
///
/// 서비스 디스커버리가 <b>길</b>을 열었다 — Gateway 를 재시작하지 않고 Field 를 붙였다 뗄 수 있다. 남은 것은
/// "언제 몇 대를 띄울지"를 정하는 쪽이었고, 그것이 여태 사람이었다. 이 클래스가 그 자리를 대신한다.
///
/// 판단 규칙은 셋뿐이다. 더 정교하게 만들 수 있지만, 규칙이 늘수록 왜 그렇게 움직였는지 설명하기
/// 어려워지고 그때부터 아무도 자동 판단을 켜 두지 않는다.
///
///   1. <b>차오르면 늘린다</b> — 전체 점유율이 상한선을 넘고, 그 상태가 연속으로 <c>SamplesToAct</c> 번 이어질 때.
///   2. <b>비면 줄인다</b> — 전체 점유율이 하한선 아래이고, 채널이 둘 이상이고, 가장 한산한 채널이 비어 있을 때.
///   3. <b>방금 움직였으면 쉰다</b> — 새 채널이 실제로 사람을 받기까지 시간이 걸린다. 그 사이의 점유율로
///      다시 판단하면 늘렸다 줄였다를 반복한다(flapping).
///
/// 판단을 시계(<c>TimeProvider</c>)와 입력만으로 결정되게 둔 이유는 그래야 시험할 수 있기 때문이다. 연속 횟수와 쉬는 시간을
/// 위해 맵별 표본 상태를 갖지만, 부수 효과는 없다. 실제로 프로세스를 띄우고 내리는 것은
/// 오케스트레이터의 몫이고, 이 저장소에서는 <c>tools/ops/Invoke-AutoScale.ps1</c> 이 그 자리를 맡는다.
/// </summary>
public sealed class ScalingAdvisor(ScalingPolicy policy, TimeProvider time)
{
    private readonly Dictionary<int, int> _highSamples = [];
    private readonly Dictionary<int, int> _lowSamples = [];
    private readonly Dictionary<int, DateTimeOffset> _actedAt = [];

    /// <summary>
    /// 이 맵의 지금 상태를 보고 무엇을 할지 정한다. 같은 맵을 주기마다 계속 넣어야 뜻이 있다 —
    /// "연속으로 몇 번"이 규칙의 핵심이기 때문이다.
    /// </summary>
    public ScalingDecision Evaluate(int mapId, IReadOnlyList<ChannelLoad> channels)
    {
        if (channels.Count == 0)
        {
            return ScalingDecision.Idle(mapId, "no channel is serving this map");
        }

        var capacity = channels.Sum(channel => channel.Capacity);
        if (capacity <= 0)
        {
            return ScalingDecision.Idle(mapId, "channels reported no capacity");
        }

        var characters = channels.Sum(channel => channel.Characters);
        var occupancy = (double)characters / capacity;

        var now = time.GetUtcNow();
        if (_actedAt.TryGetValue(mapId, out var actedAt) && now - actedAt < policy.Cooldown)
        {
            return ScalingDecision.Idle(mapId, $"cooling down after the last change ({occupancy:P0} full)");
        }

        _highSamples[mapId] = occupancy >= policy.HighWatermark ? _highSamples.GetValueOrDefault(mapId) + 1 : 0;
        _lowSamples[mapId] = occupancy <= policy.LowWatermark ? _lowSamples.GetValueOrDefault(mapId) + 1 : 0;

        if (_highSamples[mapId] >= policy.SamplesToAct)
        {
            Acted(mapId, now);
            var next = channels.Max(channel => channel.ChannelId) + 1;
            return new ScalingDecision(ScalingAction.ScaleOut, mapId, next, string.Empty,
                $"{characters}/{capacity} ({occupancy:P0}) stayed at or above {policy.HighWatermark:P0} " +
                $"for {policy.SamplesToAct} samples");
        }

        if (_lowSamples[mapId] >= policy.SamplesToAct && channels.Count > 1)
        {
            // 가장 한산한 채널을 고른다. 그 채널이 완전히 비어 있을 때만 내린다 —
            // 사람이 남아 있는 채널을 내리면 그 사람들은 재접속을 하게 되고, 그것은 "축소"가 아니라 "장애"다.
            var quietest = channels
                .OrderBy(channel => channel.Characters)
                .ThenByDescending(channel => channel.ChannelId)
                .First();
            if (quietest.Characters == 0)
            {
                Acted(mapId, now);
                return new ScalingDecision(ScalingAction.ScaleIn, mapId, quietest.ChannelId, quietest.ServiceId,
                    $"{characters}/{capacity} ({occupancy:P0}) stayed at or below {policy.LowWatermark:P0} " +
                    $"and channel {quietest.ChannelId} is empty");
            }

            return ScalingDecision.Idle(mapId,
                $"{occupancy:P0} full but the quietest channel still holds {quietest.Characters} characters");
        }

        return ScalingDecision.Idle(mapId, $"{characters}/{capacity} ({occupancy:P0}) is within the watermarks");
    }

    private void Acted(int mapId, DateTimeOffset now)
    {
        _actedAt[mapId] = now;
        _highSamples[mapId] = 0;
        _lowSamples[mapId] = 0;
    }
}

/// <summary>
/// 판단의 기준. 값을 설정으로 뺀 이유는 이것이 <b>운영 판단</b>이기 때문이다 —
/// 출시 첫 주와 반년 뒤의 기준은 다르고, 그때마다 재배포할 일이 아니다.
/// </summary>
public sealed class ScalingPolicy
{
    public const string SectionName = "Scaling";

    /// <summary>이 점유율 이상이면 늘릴 후보다.</summary>
    public double HighWatermark { get; set; } = 0.8;

    /// <summary>이 점유율 이하이면 줄일 후보다.</summary>
    public double LowWatermark { get; set; } = 0.25;

    /// <summary>연속으로 이만큼 같은 판단이 나와야 실제로 움직인다. 순간적인 몰림에 반응하지 않기 위한 것이다.</summary>
    public int SamplesToAct { get; set; } = 3;

    /// <summary>한 번 움직인 뒤 다음 판단까지 쉬는 시간(초).</summary>
    public int CooldownSeconds { get; set; } = 300;

    /// <summary>판단을 다시 하는 주기(초).</summary>
    public int IntervalSeconds { get; set; } = 15;

    public TimeSpan Cooldown => TimeSpan.FromSeconds(Math.Max(1, CooldownSeconds));

    public void Validate()
    {
        if (HighWatermark is <= 0 or > 1 || LowWatermark is < 0 or >= 1 || LowWatermark >= HighWatermark
            || SamplesToAct is < 1 or > 100 || CooldownSeconds is < 1 or > 3600 || IntervalSeconds is < 1 or > 600)
        {
            throw new InvalidOperationException("Scaling policy is invalid.");
        }
    }
}

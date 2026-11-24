using System.Diagnostics;
using System.Text.Json;
using SharedProtocol;

// 헤드리스 봇 부하 클라이언트다. 봇마다 계정 생성부터 퇴장까지를 그대로 밟으면서
// 입장 성공률·이동 입력 왕복 지연·수신 스냅샷 크기와 주기·초당 수신 바이트·연결 끊김 수를 잰다.
// 예) dotnet LoadClient.dll --bots 32 --duration 300 --ramp 30 --output baseline.json
var botCount = int.Parse(GetArgument(args, "--bots", "32"));
var durationSeconds = int.Parse(GetArgument(args, "--duration", "60"));
var rampSeconds = int.Parse(GetArgument(args, "--ramp", "10"));
var loginThumbprint = GetArgument(args, "--login-thumbprint",
    Environment.GetEnvironmentVariable("MMORPG_LOGIN_THUMBPRINT") ?? string.Empty);
var loginUrl = new Uri(GetArgument(args, "--login-url",
    loginThumbprint.Length > 0 ? "https://127.0.0.1:25211/" : "http://127.0.0.1:25211/"));
var gatewayHost = GetArgument(args, "--gateway-host", "127.0.0.1");
var gatewayPort = int.Parse(GetArgument(args, "--gateway-port", "25215"));
var worldId = int.Parse(GetArgument(args, "--world", "1"));
var outputPath = GetArgument(args, "--output", string.Empty);
// AOI가 들어온 뒤로는 봇이 어디에 서 있는지가 곧 측정 조건이다.
// --spread 0이면 전부 스폰에 몰려 AOI 이전 기준선과 같은 상황이 되고, 값을 주면 그만큼 흩어진다.
var spread = float.Parse(GetArgument(args, "--spread", "0"));
var wanderRadius = float.Parse(GetArgument(args, "--wander", "400"));
// 봇을 채널로 나눈다. 1이면 예전처럼 전부 한 채널이다.
// 채널마다 Field 가 한 대씩이므로, 이 값이 곧 "몇 대에 부하를 나눠 싣는가"다.
var channelCount = int.Parse(GetArgument(args, "--channels", "1"));
// Gateway 인증서 지문. 주면 손교환을 하고 봉인된 연결로 붙는다.
var gatewayThumbprint = GetArgument(args, "--gateway-thumbprint", string.Empty);

if (botCount < 1 || botCount > 9999 || durationSeconds < 1 || rampSeconds < 0 || spread < 0f || wanderRadius <= 0f
    || channelCount < 1 || channelCount > 99)
{
    throw new InvalidOperationException(
        "--bots must be 1-9999, --duration at least 1 second, --ramp at least 0 seconds, --spread at least 0,"
        + " --wander above 0, --channels 1-99.");
}

// 램프업이 끝난 뒤부터를 측정 구간으로 삼는다. 그래야 "봇 N개가 동시에 붙어 있는 동안"의 수치가 된다.
var startedAt = Stopwatch.GetTimestamp();
var measureFrom = startedAt + (long)(rampSeconds * (double)Stopwatch.Frequency);
var deadline = measureFrom + (long)(durationSeconds * (double)Stopwatch.Frequency);
// 닉네임은 최대 8자다. `L` + 실행 ID 3자 + 번호 4자로 딱 8자를 채운다 —
// 예전에는 실행 ID 가 4자, 번호가 3자라 봇이 999명을 넘을 수 없었다.
var runSuffix = Guid.NewGuid().ToString("N")[..3];

using var http = PinnedHttpClient.Create(loginUrl, loginThumbprint, TimeSpan.FromSeconds(30));
Console.WriteLine($"Load run {runSuffix}: bots={botCount}, ramp={rampSeconds}s, measured duration={durationSeconds}s, "
    + $"world={worldId}, channels={channelCount}, gateway={gatewayHost}:{gatewayPort}, login={loginUrl}, "
    + $"spread={spread}px, wander={wanderRadius}px, encrypted={gatewayThumbprint.Length > 0}");

var bots = Enumerable.Range(0, botCount)
    .Select(index => new LoadBot(index, $"{runSuffix}{index:D4}", http, gatewayHost, gatewayPort, worldId, measureFrom, deadline,
        spread, wanderRadius, gatewayThumbprint, 1 + index % channelCount))
    .ToArray();

await Task.WhenAll(bots.Select(async bot =>
{
    await Task.Delay(TimeSpan.FromSeconds(rampSeconds * (double)bot.Index / botCount));
    await bot.RunAsync();
}));

var entered = bots.Count(bot => bot.Entered);
var moveRtt = bots.SelectMany(bot => bot.MoveRttMs).Order().ToArray();
var snapshotInterval = bots.SelectMany(bot => bot.SnapshotIntervalMs).Order().ToArray();
var measuredSeconds = bots.Sum(bot => bot.MeasuredSeconds);
var receivedBytes = bots.Sum(bot => bot.ReceivedBytes);
var snapshotCount = bots.Sum(bot => bot.SnapshotCount);
var snapshotBytes = bots.Sum(bot => bot.SnapshotBytes);
var visiblePlayers = bots.SelectMany(bot => bot.VisiblePlayerSamples).Order().ToArray();
var visibleNpcs = bots.SelectMany(bot => bot.VisibleNpcSamples).Order().ToArray();
var failures = bots.Where(bot => bot.Failure is not null).Select(bot => bot.Failure!).ToArray();

var summary = new
{
    runId = runSuffix,
    startedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-Elapsed(startedAt)).ToString("O"),
    bots = botCount,
    rampSeconds,
    durationSeconds,
    spread,
    wanderRadius,
    worldId,
    channels = channelCount,
    channelDistribution = bots.Where(bot => bot.Entered).GroupBy(bot => bot.ChannelId).OrderBy(group => group.Key)
        .ToDictionary(group => group.Key.ToString(), group => group.Count()),
    gateway = $"{gatewayHost}:{gatewayPort}",
    enteredBots = entered,
    entrySuccessRate = Round(entered * 100d / botCount, 2),
    disconnects = bots.Sum(bot => bot.Disconnects),
    mapDistribution = bots.Where(bot => bot.Entered).GroupBy(bot => bot.MapId).OrderBy(group => group.Key)
        .ToDictionary(group => group.Key.ToString(), group => group.Count()),
    movesSent = bots.Sum(bot => bot.MovesSent),
    skillUses = bots.Sum(bot => bot.SkillsUsed),
    deaths = bots.Sum(bot => bot.Deaths),
    moveRttMs = new
    {
        samples = moveRtt.Length,
        p50 = Round(Percentile(moveRtt, 50), 2),
        p95 = Round(Percentile(moveRtt, 95), 2),
        p99 = Round(Percentile(moveRtt, 99), 2),
        max = Round(moveRtt.Length == 0 ? 0d : moveRtt[^1], 2),
    },
    snapshot = new
    {
        received = snapshotCount,
        averageBytes = Round(snapshotCount == 0 ? 0d : (double)snapshotBytes / snapshotCount, 1),
        perSecondPerBot = Round(measuredSeconds == 0d ? 0d : snapshotCount / measuredSeconds, 2),
        intervalP50Ms = Round(Percentile(snapshotInterval, 50), 2),
        intervalP95Ms = Round(Percentile(snapshotInterval, 95), 2),
    },
    // AOI가 실제로 좁히고 있는지는 "몇 명이 보였는가"로 확인한다. 맵 인원과 이 값의 차이가 곧 절약분이다.
    visible = new
    {
        playersP50 = Round(Percentile(visiblePlayers, 50), 2),
        playersP95 = Round(Percentile(visiblePlayers, 95), 2),
        playersMax = Round(visiblePlayers.Length == 0 ? 0d : visiblePlayers[^1], 0),
        npcsP50 = Round(Percentile(visibleNpcs, 50), 2),
        npcsMax = Round(visibleNpcs.Length == 0 ? 0d : visibleNpcs[^1], 0),
    },
    // 봇마다 접속해 있던 시간이 다를 수 있으므로 접속 시간의 합으로 나눈다.
    // 합계는 거기에 입장한 봇 수를 곱해, 모두 붙어 있는 동안의 초당 바이트로 읽는다.
    receivedBytesPerSecondPerBot = Round(measuredSeconds == 0d ? 0d : receivedBytes / measuredSeconds, 1),
    receivedBytesPerSecondTotal = Round(measuredSeconds == 0d ? 0d : receivedBytes / measuredSeconds * entered, 1),
    receivedBytesTotal = receivedBytes,
    connectedSecondsTotal = Round(measuredSeconds, 1),
    failures = failures.GroupBy(failure => failure).OrderByDescending(group => group.Count())
        .ToDictionary(group => group.Key, group => group.Count()),
};

Console.WriteLine();
Console.WriteLine($"Entry            : {entered}/{botCount} bots ({summary.entrySuccessRate}%), disconnects={summary.disconnects}");
Console.WriteLine($"Map distribution : {string.Join(", ", summary.mapDistribution.Select(entry => $"map {entry.Key}={entry.Value}"))}");
Console.WriteLine($"Channel spread   : {string.Join(", ", summary.channelDistribution.Select(entry => $"ch {entry.Key}={entry.Value}"))}");
Console.WriteLine($"Move input RTT   : p50={summary.moveRttMs.p50}ms p95={summary.moveRttMs.p95}ms p99={summary.moveRttMs.p99}ms "
    + $"max={summary.moveRttMs.max}ms ({moveRtt.Length} samples)");
Console.WriteLine($"Vision packets   : {summary.snapshot.averageBytes} bytes per cycle avg, "
    + $"{summary.snapshot.perSecondPerBot} cycles/s per bot, "
    + $"interval p50={summary.snapshot.intervalP50Ms}ms p95={summary.snapshot.intervalP95Ms}ms");
Console.WriteLine($"Visible entities : players p50={summary.visible.playersP50} p95={summary.visible.playersP95} "
    + $"max={summary.visible.playersMax}, "
    + $"npcs p50={summary.visible.npcsP50} max={summary.visible.npcsMax}");
Console.WriteLine($"Received bytes   : {summary.receivedBytesPerSecondPerBot} B/s per bot, "
    + $"{summary.receivedBytesPerSecondTotal} B/s total, "
    + $"{receivedBytes} bytes over {summary.connectedSecondsTotal} connected bot-seconds");
Console.WriteLine($"Client actions   : {summary.movesSent} move inputs, {summary.skillUses} successful skill uses");
foreach (var failure in summary.failures)
{
    Console.WriteLine($"Failure          : {failure.Value}x {failure.Key}");
}

if (!string.IsNullOrWhiteSpace(outputPath))
{
    await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Summary written to {Path.GetFullPath(outputPath)}");
}

// 백분위는 표본 전체를 정렬해 nearest-rank로 고른다. 별도 패키지가 필요 없을 만큼 표본이 적다.
static double Percentile(double[] sorted, double percentile)
    => sorted.Length == 0
        ? 0d
        : sorted[Math.Clamp((int)Math.Ceiling(percentile / 100d * sorted.Length) - 1, 0, sorted.Length - 1)];

static double Round(double value, int digits) => Math.Round(value, digits);
static double Elapsed(long from) => (Stopwatch.GetTimestamp() - from) / (double)Stopwatch.Frequency;

static string GetArgument(string[] arguments, string name, string fallback)
{
    var index = Array.IndexOf(arguments, name);
    return index >= 0 && index < arguments.Length - 1 ? arguments[index + 1] : fallback;
}

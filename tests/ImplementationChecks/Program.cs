// 여기는 외부 의존(DB·Redis·HTTP·자식 프로세스)이 필요한 통합 검증을 둔다.
// 외부 의존 없이 도는 순수 로직은 tests/UnitTests에 있으므로 새 순수 로직 검증은 그쪽에 추가한다.
using static ConfigurationChecks;
using static DbWorkerChecks;
using static FieldChecks;
using static GatewayRedisChecks;
using static ProtocolChecks;

var databasePath = Path.Combine(Path.GetTempPath(), $"shared-persistence-{Guid.NewGuid():N}.db");
var requestedProvider = GetArgument(args, "--provider", "Sqlite");

// 통과한 검사를 센다. 조용히 건너뛴 검사가 있어도 종료 코드는 0이므로, 건수가 기대와 다르면 실패시킨다.
// 검사를 더하거나 빼면 아래 ExpectedSteps 도 함께 고친다.
const int ExpectedSteps = 16;
var passedSteps = new List<string>();

void Step(string name, Action check)
{
    check();
    passedSteps.Add(name);
}

async Task StepAsync(string name, Func<Task> check)
{
    await check();
    passedSteps.Add(name);
}

var databaseOnly = args.Contains("--database-only", StringComparer.Ordinal);
await DatabaseContractVerification.RunAsync(requestedProvider, includeRedis: !databaseOnly);
if (databaseOnly)
{
    return;
}

if (!requestedProvider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine($"SharedPersistence {requestedProvider} contract checks passed.");
    return;
}

try
{
    Step(nameof(VerifySharedProtocol), VerifySharedProtocol);
    Step(nameof(VerifyFieldRuntimeContracts), VerifyFieldRuntimeContracts);
    Step(nameof(VerifyAdmissionRegistry), VerifyAdmissionRegistry);
    Step(nameof(VerifyMapRoutes), VerifyMapRoutes);
    Step(nameof(VerifyMapScopedSnapshot), VerifyMapScopedSnapshot);
    Step(nameof(VerifyInjectedClock), VerifyInjectedClock);
    Step(nameof(VerifyServerConfigurationContracts), VerifyServerConfigurationContracts);
    await StepAsync(nameof(VerifyBoundedQueuesAndTransferCancellationAsync), VerifyBoundedQueuesAndTransferCancellationAsync);
    Step(nameof(VerifyInstanceSlotLifecycle), VerifyInstanceSlotLifecycle);
    Step(nameof(VerifyServiceRegistryRedundancy), VerifyServiceRegistryRedundancy);
    await StepAsync(nameof(VerifyPartyConcurrentJoinAsync), VerifyPartyConcurrentJoinAsync);
    Step(nameof(VerifyRedisValueSigning), VerifyRedisValueSigning);

    SqliteProbeChecks.VerifyUnknownProviderRejected();
    await SqliteProbeChecks.VerifyBasicCrudAsync(databasePath);

    var developmentDirectory = Path.Combine(Path.GetTempPath(), $"database-setup-{Guid.NewGuid():N}");
    try
    {
        await DevelopmentDatabaseChecks.VerifySetupAsync(developmentDirectory);

        await StepAsync(nameof(VerifyDbWorkerReplayAndOwnershipAsync), () => VerifyDbWorkerReplayAndOwnershipAsync(developmentDirectory));
        await StepAsync(nameof(VerifyOperationReceiptRetentionAsync), () => VerifyOperationReceiptRetentionAsync(developmentDirectory));
        await StepAsync(nameof(VerifyCharacterCacheFailureAndRaceAsync), VerifyCharacterCacheFailureAndRaceAsync);
        Step(nameof(VerifyDbWorkerTimeout), VerifyDbWorkerTimeout);
    }
    finally
    {
        if (Directory.Exists(developmentDirectory))
        {
            Directory.Delete(developmentDirectory, true);
        }
    }

    if (passedSteps.Count != ExpectedSteps)
    {
        throw new InvalidOperationException(
            $"통과한 검사가 {passedSteps.Count}건이다(기대 {ExpectedSteps}건). 건너뛴 검사가 있거나 ExpectedSteps 를 고치지 않았다.");
    }

    Console.WriteLine($"SharedPersistence SQLite probe passed. Steps={passedSteps.Count}");
}
finally
{
    if (File.Exists(databasePath))
    {
        File.Delete(databasePath);
    }
}

static string GetArgument(string[] arguments, string name, string fallback)
{
    var index = Array.IndexOf(arguments, name);
    return index >= 0 && index < arguments.Length - 1 ? arguments[index + 1] : fallback;
}

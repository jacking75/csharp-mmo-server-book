using LoginServer.Application.Ports;
using LoginServer.Application.Services;
using LoginServer.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using SharedProtocol;
using Xunit;

namespace UnitTests;

public sealed class OpsRestoreTests
{
    [Fact]
    public async Task SameLossEventAlwaysUsesSameGeneratedReceiptId()
    {
        var gm = new RecordingGmClient();
        var service = new OpsService(new NullOpsStore(), new NullSanctions(), new NullAudit(), gm,
            new NullAnomalies(), new FixedGameEvents(), NullLogger<OpsService>.Instance);

        var first = await service.RestoreItemAsync("tester",
            new OpsItemRestore { WorldId = 1, CharacterId = 7, EventId = 42, RequestId = Guid.NewGuid().ToString("N") }, "test");
        var second = await service.RestoreItemAsync("tester",
            new OpsItemRestore { WorldId = 1, CharacterId = 7, EventId = 42, RequestId = Guid.NewGuid().ToString("N") }, "test");

        Assert.Equal(OpsResult.Ok, first);
        Assert.Equal(OpsResult.Ok, second);
        Assert.Equal(2, gm.Requests.Count);
        Assert.Equal(gm.Requests[0].RequestId, gm.Requests[1].RequestId);
        Assert.Matches("^[0-9a-f]{32}$", gm.Requests[0].RequestId);
    }

    private sealed class RecordingGmClient : IGmClient
    {
        public List<GmItemGrantRequest> Requests { get; } = [];

        public Task<CharacterServiceResponse<GmCharacterData>> CharacterAsync(int worldId, long characterId)
            => throw new NotSupportedException();

        public Task<CharacterServiceResponse<object>> TransferCharacterAsync(GmCharacterTransferRequest request)
            => throw new NotSupportedException();

        public Task<CharacterServiceResponse<object>> GrantItemAsync(GmItemGrantRequest request)
        {
            Requests.Add(request);
            return Task.FromResult(new CharacterServiceResponse<object> { Result = (int)CharacterServiceResult.None });
        }
    }

    private sealed class FixedGameEvents : IGameEventLookup
    {
        public Task<GameEventRecord> FindAsync(long eventId) => Task.FromResult(new GameEventRecord
        {
            EventType = GameEventType.ItemLoss, WorldId = 1, CharacterId = 7, IntA = 3001, IntB = 1,
        });
    }

    private sealed class NullOpsStore : IOpsStore
    {
        public Task<MaintenanceState> GetMaintenanceAsync() => Task.FromResult(new MaintenanceState());
        public Task SetMaintenanceAsync(MaintenanceState state) => Task.CompletedTask;
        public Task<long> PublishAsync(OpsCommand command) => Task.FromResult(0L);
    }

    private sealed class NullSanctions : IAccountSanctionRepository
    {
        public Task<AccountSanction> FindAsync(long accountId) => Task.FromResult<AccountSanction>(null!);
        public Task UpsertAsync(AccountSanction sanction) => Task.CompletedTask;
        public Task RemoveAsync(long accountId) => Task.CompletedTask;
    }

    private sealed class NullAudit : IOpsAuditLog
    {
        public Task<bool> WriteAsync(OpsAuditEntry entry) => Task.FromResult(true);
    }

    private sealed class NullAnomalies : IAnomalyReview
    {
        public Task<IReadOnlyList<AnomalyReportEntry>> ListAsync(string status, int limit) =>
            Task.FromResult<IReadOnlyList<AnomalyReportEntry>>([]);

        public Task<AnomalyReportEntry> FindAsync(long reportId) => Task.FromResult<AnomalyReportEntry>(null!);
        public Task<bool> ReviewAsync(long reportId, string status, string reviewedBy, string note) => Task.FromResult(false);
    }
}

using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Application.Services;
using LoginServer.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using SharedProtocol;
using Xunit;

namespace UnitTests;

public sealed class LoginLockoutTests
{
    [Fact]
    public async Task TenthFailureLocksAndLockedAttemptSkipsPasswordVerification()
    {
        var accounts = new RejectingAccounts();
        var redis = new LockoutRedis();
        var service = Create(accounts, redis);

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var result = await service.LoginAsync("user@example.com", "wrong-pass", ClientBuild.Version);
            Assert.Equal(attempt == 10 ? ErrorCode.LoginFailLocked : ErrorCode.LoginFailPwNotMatch, result.Result);
        }

        Assert.Equal(10, accounts.VerifyCount);

        Assert.Equal(ErrorCode.LoginFailLocked,
            (await service.LoginAsync("user@example.com", "wrong-pass", ClientBuild.Version)).Result);
        Assert.Equal(10, accounts.VerifyCount);

        redis.Unlock();

        Assert.Equal(ErrorCode.LoginFailPwNotMatch,
            (await service.LoginAsync("user@example.com", "wrong-pass", ClientBuild.Version)).Result);
        Assert.Equal(11, accounts.VerifyCount);
    }

    private static LoginService Create(IAccountRepository accounts, IRedisStore redis)
        => new(accounts, redis, new ClientAccessOptions(),
            new ServiceGate(new OpenOpsStore(), new NoSanctions()), NullLogger<LoginService>.Instance);

    private sealed class RejectingAccounts : IAccountRepository
    {
        public int VerifyCount { get; private set; }

        public Task<(ErrorCode ErrorCode, long AccountId)> CreateAccountAsync(string email, string pw)
            => throw new NotSupportedException();

        public Task<(ErrorCode ErrorCode, long AccountId)> VerifyAccount(string email, string pw)
        {
            VerifyCount++;
            return Task.FromResult((ErrorCode.LoginFailPwNotMatch, 0L));
        }
    }

    private sealed class LockoutRedis : IRedisStore
    {
        private int _failures;
        private bool _locked;

        public void Unlock()
        {
            _locked = false;
            _failures = 0;
        }

        public Task<bool> IsLoginLockedAsync(string email) => Task.FromResult(_locked);

        public Task<bool> RecordLoginFailureAsync(string email)
        {
            _locked = ++_failures >= 10;
            return Task.FromResult(_locked);
        }

        public Task ClearLoginFailuresAsync(string email)
        {
            _failures = 0;
            _locked = false;
            return Task.CompletedTask;
        }

        public Task<ErrorCode> SetAccountInfo(long accountId, string token) => Task.FromResult(ErrorCode.None);
        public Task<ErrorCode> RevokeAccountInfo(long accountId) => throw new NotSupportedException();
        public Task<UserInfo> ValidAuthToken(long accountId, string tokenValue) => throw new NotSupportedException();
        public Task<bool> TryAcquireRequestLockAsync(long accountId, string ownerToken) => throw new NotSupportedException();
        public Task ReleaseRequestLockAsync(long accountId, string ownerToken) => throw new NotSupportedException();
        public Task<ErrorCode> IssueFieldTicketAsync(UserInfo userInfo, string ticket) => throw new NotSupportedException();
        public Task<ErrorCode> SetChangeUserInfo(long accountId, UserInfo userInfo) => throw new NotSupportedException();
        public Task<QueueAdmission> TryAdmitAsync(int worldId, long accountId, int capacity) => throw new NotSupportedException();
        public Task<bool> TryAcquireQueueStreamAsync(long accountId, string owner) => throw new NotSupportedException();
        public Task<bool> RenewQueueStreamAsync(long accountId, string owner) => throw new NotSupportedException();
        public Task ReleaseQueueStreamAsync(long accountId, string owner) => throw new NotSupportedException();
    }

    private sealed class OpenOpsStore : IOpsStore
    {
        public Task<MaintenanceState> GetMaintenanceAsync() => Task.FromResult(new MaintenanceState());
        public Task SetMaintenanceAsync(MaintenanceState state) => Task.CompletedTask;
        public Task<long> PublishAsync(OpsCommand command) => Task.FromResult(0L);
    }

    private sealed class NoSanctions : IAccountSanctionRepository
    {
        public Task<AccountSanction> FindAsync(long accountId) => Task.FromResult<AccountSanction>(null!);
        public Task UpsertAsync(AccountSanction sanction) => Task.CompletedTask;
        public Task RemoveAsync(long accountId) => Task.CompletedTask;
    }
}

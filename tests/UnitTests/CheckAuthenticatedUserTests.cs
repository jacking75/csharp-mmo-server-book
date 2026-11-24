using System.Text;
using LoginServer.Api.Middleware;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace UnitTests;

/// <summary>본문을 두 번 읽는 인증 경계가 서로 다른 AccountId를 해석하지 않는지 확인한다.</summary>
public class CheckAuthenticatedUserTests
{
    [Fact]
    public async Task 중복_AccountId는_인증_전에_거절한다()
    {
        var called = false;
        var middleware = new CheckAuthenticatedUser(_ =>
        {
            called = true;
            return Task.CompletedTask;
        }, NullLogger<CheckAuthenticatedUser>.Instance, new FakeRedisStore());
        var context = Request("{\"AccountId\":7,\"AuthToken\":\"token\",\"AccountId\":8}");

        await middleware.Invoke(context);

        Assert.False(called);

        context.Response.Body.Position = 0;
        var response = await new StreamReader(context.Response.Body).ReadToEndAsync();
        Assert.Contains("\"result\":3", response);
    }

    [Fact]
    public async Task 정상_본문은_인증된_계정을_요청_항목에_넣는다()
    {
        var called = false;
        var middleware = new CheckAuthenticatedUser(_ =>
        {
            called = true;
            return Task.CompletedTask;
        }, NullLogger<CheckAuthenticatedUser>.Instance, new FakeRedisStore());
        var context = Request("{\"AccountId\":7,\"AuthToken\":\"token\"}");

        await middleware.Invoke(context);

        Assert.True(called);
        var userInfo = Assert.IsType<UserInfo>(context.Items[nameof(UserInfo)]);
        Assert.Equal(7, userInfo.AccountId);
    }

    private static DefaultHttpContext Request(string body)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/CharacterList";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Response.Body = new MemoryStream();

        return context;
    }

    private sealed class FakeRedisStore : IRedisStore
    {
        public Task<ErrorCode> SetAccountInfo(long accountId, string token) => Task.FromResult(ErrorCode.None);
        public Task<ErrorCode> RevokeAccountInfo(long accountId) => throw new NotSupportedException();

        public Task<UserInfo> ValidAuthToken(long accountId, string tokenValue) => Task.FromResult<UserInfo>(
            accountId == 7 && tokenValue == "token" ? new UserInfo { AccountId = 7, AuthToken = "token" } : null!);

        public Task<bool> TryAcquireRequestLockAsync(long accountId, string ownerToken) => Task.FromResult(true);
        public Task ReleaseRequestLockAsync(long accountId, string ownerToken) => Task.CompletedTask;
        public Task<ErrorCode> IssueFieldTicketAsync(UserInfo userInfo, string ticket) => Task.FromResult(ErrorCode.None);
        public Task<ErrorCode> SetChangeUserInfo(long accountId, UserInfo userInfo) => Task.FromResult(ErrorCode.None);
        public Task<bool> IsLoginLockedAsync(string email) => Task.FromResult(false);
        public Task<bool> RecordLoginFailureAsync(string email) => Task.FromResult(false);
        public Task ClearLoginFailuresAsync(string email) => Task.CompletedTask;
        public Task<QueueAdmission> TryAdmitAsync(int worldId, long accountId, int capacity)
            => Task.FromResult(new QueueAdmission(true, 0));
        public Task<bool> TryAcquireQueueStreamAsync(long accountId, string owner) => Task.FromResult(true);
        public Task<bool> RenewQueueStreamAsync(long accountId, string owner) => Task.FromResult(true);
        public Task ReleaseQueueStreamAsync(long accountId, string owner) => Task.CompletedTask;
    }
}

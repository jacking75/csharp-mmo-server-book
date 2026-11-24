using System.Text;
using LoginServer.Api.Controllers;
using LoginServer.Api.Dto;
using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace UnitTests;

public class EnterFieldQueueControllerTests
{
    [Fact]
    public async Task Existing_queue_stream_is_rejected_before_admission()
    {
        var redis = new QueueStreamRedis { AcquireResult = false };
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.Items[nameof(UserInfo)] = new UserInfo { AccountId = 7 };
        var controller = new EnterFieldQueueController(null!, redis, new ClientAccessOptions())
        {
            ControllerContext = new ControllerContext { HttpContext = context },
        };

        await controller.Post(new PkEnterFieldReq(), CancellationToken.None);

        context.Response.Body.Position = 0;
        var response = await new StreamReader(context.Response.Body, Encoding.UTF8).ReadToEndAsync();

        Assert.Contains($"\"result\":{(int)ErrorCode.QueueStreamBusy}", response);
        Assert.Equal(0, redis.AdmissionCalls);
        Assert.Equal(0, redis.ReleaseCalls);
    }

    private sealed class QueueStreamRedis : IRedisStore
    {
        public bool AcquireResult { get; set; }
        public int AdmissionCalls { get; private set; }
        public int ReleaseCalls { get; private set; }

        public Task<ErrorCode> SetAccountInfo(long accountId, string token) => Task.FromResult(ErrorCode.None);
        public Task<ErrorCode> RevokeAccountInfo(long accountId) => throw new NotSupportedException();
        public Task<UserInfo> ValidAuthToken(long accountId, string tokenValue) => Task.FromResult<UserInfo>(null!);
        public Task<bool> TryAcquireRequestLockAsync(long accountId, string ownerToken) => Task.FromResult(true);
        public Task ReleaseRequestLockAsync(long accountId, string ownerToken) => Task.CompletedTask;
        public Task<ErrorCode> IssueFieldTicketAsync(UserInfo userInfo, string ticket) => Task.FromResult(ErrorCode.None);
        public Task<ErrorCode> SetChangeUserInfo(long accountId, UserInfo userInfo) => Task.FromResult(ErrorCode.None);
        public Task<bool> IsLoginLockedAsync(string email) => Task.FromResult(false);
        public Task<bool> RecordLoginFailureAsync(string email) => Task.FromResult(false);
        public Task ClearLoginFailuresAsync(string email) => Task.CompletedTask;

        public Task<QueueAdmission> TryAdmitAsync(int worldId, long accountId, int capacity)
        {
            AdmissionCalls++;
            return Task.FromResult(new QueueAdmission(false, 1));
        }

        public Task<bool> TryAcquireQueueStreamAsync(long accountId, string owner) => Task.FromResult(AcquireResult);
        public Task<bool> RenewQueueStreamAsync(long accountId, string owner) => Task.FromResult(true);

        public Task ReleaseQueueStreamAsync(long accountId, string owner)
        {
            ReleaseCalls++;
            return Task.CompletedTask;
        }
    }
}

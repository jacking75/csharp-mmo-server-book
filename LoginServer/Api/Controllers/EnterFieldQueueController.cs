using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Application.Services;
using LoginServer.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LoginServer.Api.Controllers;

/// <summary>
/// 줄에 선 사람에게 순번을 <b>서버가 밀어 준다</b>.
///
/// 예전에는 클라이언트가 3초마다 <c>/EnterField</c> 를 다시 물었다. 그 방식의 문제는 둘이다 —
/// 순번이 바뀐 것을 최대 3초 늦게 알고, 차례가 왔는데도 그 3초를 기다린다. 그리고 대기 인원이
/// 많을수록 "기다리는 사람들이 만드는 트래픽"이 정원과 무관하게 늘어난다.
///
/// 여기서는 연결을 열어 둔 채(Server-Sent Events) 바뀔 때만 한 줄씩 내려보낸다.
/// 줄의 진실은 여전히 Redis 에 있고 이 서버가 1초마다 그것을 다시 읽는다 — 달라진 것은
/// <b>클라이언트가 더 이상 되묻지 않는다</b>는 것이고, 그것이 이 태스크의 목표다.
///
/// 이 경로만 계정 단위 요청 자물쇠를 지나지 않는다(<see cref="Api.Middleware.CheckAuthenticatedUser"/>).
/// 응답이 분 단위로 열려 있으므로 그 자물쇠를 쥐고 있으면 같은 계정의 다른 요청이 전부 막힌다.
/// </summary>
[ApiController]
[Route("[controller]")]
[EnableRateLimiting(RateLimitPolicies.QueueStream)]
public class EnterFieldQueueController : ControllerBase
{
    /// <summary>줄을 다시 읽는 주기. 대기열 항목의 생존 신호(30초)로도 쓰인다.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>아무것도 바뀌지 않아도 이 주기마다 한 줄 보낸다. 중간 장비가 조용한 연결을 끊는 것을 막는다.</summary>
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);

    /// <summary>이보다 오래 기다리면 스트림을 닫는다. 클라이언트는 다시 열면 순번을 그대로 이어받는다.</summary>
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(10);

    private readonly EnterFieldService _service;
    private readonly IRedisStore _redis;
    private readonly ClientAccessOptions _access;

    public EnterFieldQueueController(EnterFieldService service, IRedisStore redis, ClientAccessOptions access)
    {
        _service = service;
        _redis = redis;
        _access = access;
    }

    [HttpPost]
    public async Task Post(PkEnterFieldReq request, CancellationToken token)
    {
        var userInfo = (UserInfo)HttpContext.Items[nameof(UserInfo)];
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";

        var owner = Guid.NewGuid().ToString("N");
        if (!await _redis.TryAcquireQueueStreamAsync(userInfo.AccountId, owner))
        {
            await WriteAsync(new PkEnterFieldRes { Result = ErrorCode.QueueStreamBusy }, token);
            return;
        }

        try
        {
            // 없는 월드 번호로 줄을 세우면 그 번호의 대기열 키가 Redis 에 생기고 아무도 치우지 않는다.
            if (!_service.IsKnownWorld(request.WorldId))
            {
                await WriteAsync(new PkEnterFieldRes { Result = ErrorCode.InvalidWorld }, token);
                return;
            }

            if (!await WaitForAdmissionAsync(request.WorldId, userInfo.AccountId, owner, token))
            {
                return;
            }

            // 자리가 났다. 여기서부터는 평소의 입장 경로 그대로다 — 정원 판정은 이미 통과했으므로
            // 아래 호출 안의 대기열 검사는 곧바로 통과한다.
            var result = await _service.EnterAsync(userInfo.AccountId, request.WorldId, request.ChannelId, request.NickName, userInfo);
            await WriteAsync(new PkEnterFieldRes
            {
                Result = result.Result,
                ChannelId = result.ChannelId,
                QueuePosition = result.QueuePosition,
                EnterFieldToken = result.EnterFieldToken,
                WorldAddressIp = result.WorldAddressIp,
                WorldAddressPort = result.WorldAddressPort,
            }, token);
        }
        finally
        {
            await _redis.ReleaseQueueStreamAsync(userInfo.AccountId, owner);
        }
    }

    /// <summary>
    /// 자리가 날 때까지 줄을 다시 읽으며 순번이 바뀔 때만 내려보낸다.
    /// 자리가 났으면 true, 스트림을 빼앗겼거나 시한을 넘겼거나 연결이 끊겼으면 false다.
    /// </summary>
    private async Task<bool> WaitForAdmissionAsync(Int32 worldId, Int64 accountId, String owner, CancellationToken token)
    {
        var deadline = DateTimeOffset.UtcNow + MaxWait;
        var lastPosition = int.MinValue;
        var lastSentAt = DateTimeOffset.MinValue;

        while (!token.IsCancellationRequested)
        {
            if (!await _redis.RenewQueueStreamAsync(accountId, owner))
            {
                return false;
            }

            var admission = await _redis.TryAdmitAsync(worldId, accountId, _access.WorldCapacity);
            if (admission.Admitted)
            {
                break;
            }

            var now = DateTimeOffset.UtcNow;
            if (admission.Position != lastPosition || now - lastSentAt >= KeepAliveInterval)
            {
                lastPosition = admission.Position;
                lastSentAt = now;
                await WriteQueuePositionAsync(admission.Position, token);
            }

            // 시한을 넘겼으면 여기서 접는다. 줄에서 빠지는 것이 아니라 연결만 닫는 것이라,
            // 클라이언트가 다시 열면 Redis 에 남아 있는 순번을 그대로 이어받는다.
            if (now >= deadline)
            {
                return false;
            }

            try
            {
                await Task.Delay(PollInterval, token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return !token.IsCancellationRequested;
    }

    private Task WriteQueuePositionAsync(Int32 position, CancellationToken token)
        => WriteAsync(new PkEnterFieldRes
        {
            Result = ErrorCode.LoginQueued,
            QueuePosition = position,
            EnterFieldToken = string.Empty,
            WorldAddressIp = string.Empty,
            WorldAddressPort = string.Empty,
        }, token);

    private async Task WriteAsync(PkEnterFieldRes payload, CancellationToken token)
    {
        await Response.WriteAsync($"data: {JsonSerializer.Serialize(payload, JsonOptions)}\n\n", token);
        await Response.Body.FlushAsync(token);
    }

    // 본문 JSON 은 다른 응답과 같은 규약(camelCase)을 쓴다. 클라이언트가 형식을 둘로 나눠 다룰 이유가 없다.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

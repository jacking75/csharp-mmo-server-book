using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SharedObservability;

namespace LoginServer.Api.Middleware;

public class CheckAuthenticatedUser
{
    private readonly ILogger<CheckAuthenticatedUser> _logger;
    private readonly RequestDelegate _next;
    private readonly IRedisStore _redis;

    public CheckAuthenticatedUser(RequestDelegate next, ILogger<CheckAuthenticatedUser> logger, IRedisStore redis)
    {
        _next = next;
        _logger = logger;
        _redis = redis;
    }

    public async Task Invoke(HttpContext context)
    {
        var path = context.Request.Path.Value;
        // 메트릭 수집과 헬스체크는 계정 인증과 무관하다.
        // 이 미들웨어는 본문의 AuthToken을 요구하므로 그대로 두면 Prometheus도 오케스트레이터도 긁을 수 없다.
        // 운영 API(O05)는 게임 계정이 아니라 운영 키로 인증한다. 본문에 AuthToken이 없으므로 이 미들웨어를 지난다.
        if (string.Equals(path, "/Login", StringComparison.Ordinal)
            || string.Equals(path, "/CreateAccount", StringComparison.Ordinal)
            || context.Request.Path.StartsWithSegments("/ops", StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, GameServerMetrics.ScrapePath, StringComparison.Ordinal)
            || context.Request.Path.StartsWithSegments(GameServerHealthChecks.PathPrefix))
        {
            await _next(context);
            return;
        }

        context.Request.EnableBuffering();
        string authToken;
        long accountId;
        using (var reader = new StreamReader(context.Request.Body, Encoding.UTF8, true, 4096, true))
        {
            var body = await reader.ReadToEndAsync();
            if (string.IsNullOrEmpty(body))
            {
                await WriteError(context, ErrorCode.AuthTokenNotFound);
                return;
            }

            try
            {
                using var document = JsonDocument.Parse(body);
                if (!TryReadAuthFields(document, out accountId, out authToken))
                {
                    await WriteError(context, ErrorCode.AuthTokenFailWrongKeyword);
                    return;
                }

                var userInfo = await _redis.ValidAuthToken(accountId, authToken);
                context.Items[nameof(UserInfo)] = userInfo;
                if (userInfo is null || userInfo.AuthToken != authToken)
                {
                    await WriteError(context, ErrorCode.AuthTokenMismatch);
                    _logger.LogError("[CheckAuthenticatedUser] ErrorCode: {ErrorCode}", ErrorCode.AuthTokenMismatch);
                    return;
                }
            }
            catch (JsonException exception)
            {
                _logger.LogError(exception, "[CheckAuthenticatedUser] ErrorCode: {ErrorCode}",
                    ErrorCode.AuthTokenFailWrongKeyword);
                await WriteError(context, ErrorCode.AuthTokenFailWrongKeyword);
                return;
            }
        }

        context.Request.Body.Position = 0;

        // 스트리밍 응답은 계정 단위 요청 자물쇠를 지나지 않는다(P16). 응답이 분 단위로 열려 있어
        // 자물쇠를 쥔 채로 두면 그동안 같은 계정의 다른 요청이 전부 막힌다. 인증은 이미 위에서 끝났다.
        if (string.Equals(path, "/EnterFieldQueue", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var lockOwner = Guid.NewGuid().ToString("N");
        if (!await _redis.TryAcquireRequestLockAsync(accountId, lockOwner))
        {
            await WriteError(context, ErrorCode.AuthTokenFailSetNx);
            _logger.LogError("[CheckAuthenticatedUser] ErrorCode: {ErrorCode}", ErrorCode.AuthTokenFailSetNx);
            return;
        }

        try
        {
            await _next(context);
        }
        finally
        {
            await _redis.ReleaseRequestLockAsync(accountId, lockOwner);
        }
    }

    private static bool TryReadAuthFields(JsonDocument document, out Int64 accountId, out String authToken)
    {
        accountId = 0;
        authToken = String.Empty;
        try
        {
            accountId = GetProperty(document.RootElement, "AccountId").GetInt64();
            authToken = GetProperty(document.RootElement, "AuthToken").GetString();
            return accountId > 0 && !string.IsNullOrWhiteSpace(authToken);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static JsonElement GetProperty(JsonElement root, String name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        throw new KeyNotFoundException(name);
    }

    private static async Task WriteError(HttpContext context, ErrorCode errorCode)
    {
        var response = JsonSerializer.Serialize(new ErrorResponse { result = errorCode });
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(response);
    }

    private class ErrorResponse
    {
        public ErrorCode result { get; set; }
    }
}

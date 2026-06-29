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
        if (string.CompareOrdinal(path, "/Login") == 0 ||
            string.CompareOrdinal(path, "/CreateAccount") == 0)
        {
            await _next(context);
            return;
        }

        // https://devblogs.microsoft.com/dotnet/re-reading-asp-net-core-request-bodies-with-enablebuffering/
        // 다중 읽기 허용 -> 본문을 재읽기 가능하게 버퍼링
        context.Request.EnableBuffering();
        var authToken = " ";
        using (var reader = new StreamReader(context.Request.Body, Encoding.UTF8, true, 4096, true))
        {
            var bodyStr = await reader.ReadToEndAsync();

            if (await IsValueExists(context, bodyStr) == false)
            {
                return;
            }

            var document = JsonDocument.Parse(bodyStr);
            if (TryReadAuthFields(context, document, out var accountId, out authToken) == false)
            {
                return;
            }

            var userInfo = await _redis.ValidAuthToken(accountId, authToken);
            context.Items[nameof(UserInfo)] = userInfo;

            if (await IsValidAuthToken(context, userInfo, authToken) == false)
            {
                return;
            }

            // 중복 요청 예방
            if (await DuplicateCheck(context, authToken) == false)
            {
                return;
            }
        }

        context.Request.Body.Position = 0;

        await _next(context);

        // 트랜잭션 해제(Redis 동기화 해제)
        await _redis.DelNxAsync(authToken);
    }

    private static Byte[] ErrorHandler(ErrorCode errorCode)
    {
        var errorJsonResponse = JsonSerializer.Serialize(new ErrorResponse { result = errorCode });
        return Encoding.UTF8.GetBytes(errorJsonResponse);
    }

    private async Task<bool> DuplicateCheck(HttpContext context, String authToken)
    {
        if (!await _redis.SetNxAsync(authToken))
        {
            await WriteError(context, ErrorCode.AuthTokenFailSetNx);
            _logger.LogError("[CheckAuthenticatedUser] ErrorCode: {ErrorCode}", ErrorCode.AuthTokenFailSetNx);
            return false;
        }

        return true;
    }

    private bool TryReadAuthFields(HttpContext context, JsonDocument document, out Int64 accountId,
        out String authToken)
    {
        try
        {
            accountId = GetProperty(document.RootElement, "AccountId").GetInt64();
            authToken = GetProperty(document.RootElement, "AuthToken").GetString();
            return true;
        }
        catch (Exception e)
        {
            accountId = 0;
            authToken = " ";
            WriteError(context, ErrorCode.AuthTokenFailWrongKeyword).GetAwaiter().GetResult();
            _logger.LogError(e, "[CheckAuthenticatedUser] ErrorCode: {ErrorCode}", ErrorCode.AuthTokenFailWrongKeyword);
            return false;
        }
    }

    // 요청 본문의 필드명을 대소문자 구분 없이 조회한다(camelCase/PascalCase 모두 허용).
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

    private async Task<bool> IsValidAuthToken(HttpContext context, UserInfo userInfo, String authToken)
    {
        if (userInfo == null || userInfo.AuthToken != authToken)
        {
            await WriteError(context, ErrorCode.AuthTokenMismatch);
            _logger.LogError("[CheckAuthenticatedUser] ErrorCode: {ErrorCode}", ErrorCode.AuthTokenMismatch);
            return false;
        }

        return true;
    }

    private async Task<bool> IsValueExists(HttpContext context, String bodyStr)
    {
        if (string.IsNullOrEmpty(bodyStr))
        {
            await WriteError(context, ErrorCode.AuthTokenNotFound);
            return false;
        }

        return true;
    }

    private static async Task WriteError(HttpContext context, ErrorCode errorCode)
    {
        var errorResponse = ErrorHandler(errorCode);
        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(errorResponse, 0, errorResponse.Length);
    }

    private class ErrorResponse
    {
        public ErrorCode result { get; set; }
    }
}

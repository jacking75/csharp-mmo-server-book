using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TestClient.Networking;

public sealed class LoginApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;

    public LoginApiClient(HttpClient http, ClientNetworkOptions options)
    {
        _http = http;
        _http.BaseAddress = new Uri(options.LoginServerBaseUrl, UriKind.Absolute);
        _timeout = TimeSpan.FromSeconds(options.HttpTimeoutSeconds);
    }

    public Task<ApiCall<EmptyResponse>> CreateAccountAsync(string email, string password, CancellationToken cancellationToken)
    {
        return PostAsync<EmptyResponse>("CreateAccount", new { email, password }, response => response.Result, cancellationToken);
    }

    public Task<ApiCall<LoginResponse>> LoginAsync(string email, string password, CancellationToken cancellationToken)
    {
        return PostAsync<LoginResponse>("Login", new { email, password, clientVersion = SharedProtocol.ClientBuild.Version }, response => response.Result, cancellationToken);
    }

    public Task<ApiCall<WorldListResponse>> GetWorldListAsync(long accountId, string authToken,
        CancellationToken cancellationToken)
    {
        return PostAsync<WorldListResponse>("WorldList", new { accountId, authToken }, response => response.Result, cancellationToken);
    }

    public Task<ApiCall<CharacterListResponse>> GetCharacterListAsync(long accountId, string authToken, int worldId,
        CancellationToken cancellationToken)
    {
        return PostAsync<CharacterListResponse>("CharacterList", new { accountId, authToken, worldId }, response => response.Result,
            cancellationToken);
    }

    public Task<ApiCall<CharacterCreationDefaultsResponse>> GetCharacterCreationDefaultsAsync(long accountId,
        string authToken, CancellationToken cancellationToken)
    {
        return PostAsync<CharacterCreationDefaultsResponse>("CharacterCreationDefaults", new { accountId, authToken }, response => response.Result,
            cancellationToken);
    }

    public Task<ApiCall<EmptyResponse>> CreateCharacterAsync(long accountId, string authToken, int worldId,
        CharacterCreationInfo info, CancellationToken cancellationToken)
    {
        return PostAsync<EmptyResponse>("CreateCharacter", new { accountId, authToken, worldId, createCharacterInfo = info },
            response => response.Result, cancellationToken);
    }

    public Task<ApiCall<EmptyResponse>> DeleteCharacterAsync(long accountId, string authToken, int worldId,
        string nickName, CancellationToken cancellationToken)
    {
        return PostAsync<EmptyResponse>("DeleteCharacter", new { accountId, authToken, worldId, nickName }, response => response.Result,
            cancellationToken);
    }

    public Task<ApiCall<EnterFieldResponse>> EnterFieldAsync(long accountId, string authToken, int worldId, int channelId,
        string nickName, CancellationToken cancellationToken)
    {
        return PostAsync<EnterFieldResponse>("EnterField", new { accountId, authToken, worldId, channelId, nickName }, response => response.Result,
            cancellationToken);
    }

    /// <summary>
    /// 대기열에 선 채로 서버가 밀어 주는 순번을 받는다(P16). 되묻지 않는다 — 연결 하나를 열어 두고
    /// 서버가 보내는 줄만 읽는다. 순번이 올 때마다 <paramref name="onQueued"/> 가 불리고,
    /// 자리가 나면 그때의 입장 응답을 돌려준다.
    ///
    /// 스트림은 서버가 시한(10분)을 넘기면 끊는다. 그때는 다시 부르면 순번을 그대로 이어받는다.
    /// </summary>
    public async Task<ApiCall<EnterFieldResponse>> WaitInEnterFieldQueueAsync(long accountId, string authToken, int worldId,
        int channelId, string nickName, Action<int> onQueued, CancellationToken cancellationToken)
    {
        try
        {
            var json = JsonSerializer.Serialize(new { accountId, authToken, worldId, channelId, nickName }, JsonOptions);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, "EnterFieldQueue") { Content = content };
            // 스트림은 분 단위로 열려 있다. 본문을 다 받을 때까지 기다리면 첫 줄도 못 읽는다.
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) return ApiCall<EnterFieldResponse>.Fail($"HTTP {(int)response.StatusCode}");

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new System.IO.StreamReader(stream, Encoding.UTF8);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
                var payload = JsonSerializer.Deserialize<EnterFieldResponse>(line["data: ".Length..], JsonOptions);
                if (payload is null) return ApiCall<EnterFieldResponse>.Fail("서버 응답 형식이 올바르지 않다.");
                if (payload.Result == SharedProtocol.LoginApiErrorCode.LoginQueued) { onQueued(payload.QueuePosition); continue; }
                return payload.Result == 0
                    ? ApiCall<EnterFieldResponse>.Success(payload)
                    : ApiCall<EnterFieldResponse>.Fail($"요청이 실패했다. 오류 코드: {payload.Result}", payload.Result, payload);
            }

            // 서버가 시한을 넘겨 스트림을 닫았다. 실패가 아니라 "아직 줄에 서 있다"이므로 순번을 그대로 알린다.
            return ApiCall<EnterFieldResponse>.Fail("대기열 연결이 만료되었다.", SharedProtocol.LoginApiErrorCode.LoginQueued);
        }
        catch (OperationCanceledException) { return ApiCall<EnterFieldResponse>.Fail("요청이 취소되었다."); }
        catch (HttpRequestException) { return ApiCall<EnterFieldResponse>.Fail("서버에 연결할 수 없다."); }
        catch (JsonException) { return ApiCall<EnterFieldResponse>.Fail("서버 응답 형식이 올바르지 않다."); }
    }

    private async Task<ApiCall<T>> PostAsync<T>(string path, object request, Func<T, int> result,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        try
        {
            var json = JsonSerializer.Serialize(request, JsonOptions);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(path, content, timeout.Token);
            var responseJson = await response.Content.ReadAsStringAsync(timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return ApiCall<T>.Fail($"HTTP {(int)response.StatusCode}");
            }

            var payload = JsonSerializer.Deserialize<T>(responseJson, JsonOptions);
            if (payload is null)
            {
                return ApiCall<T>.Fail("서버 응답 형식이 올바르지 않다.");
            }

            var errorCode = result(payload);
            return errorCode == 0
                ? ApiCall<T>.Success(payload)
                : ApiCall<T>.Fail($"요청이 실패했다. 오류 코드: {errorCode}", errorCode, payload);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ApiCall<T>.Fail("요청이 취소되었다.");
        }
        catch (OperationCanceledException)
        {
            return ApiCall<T>.Fail("요청 시간이 초과되었다.");
        }
        catch (HttpRequestException)
        {
            return ApiCall<T>.Fail("서버에 연결할 수 없다.");
        }
        catch (JsonException)
        {
            return ApiCall<T>.Fail("서버 응답 형식이 올바르지 않다.");
        }
    }
}

public sealed class ApiCall<T>
{
    public bool IsSuccess { get; private init; }
    public T Value { get; private init; }
    public int? ErrorCode { get; private init; }
    public string Message { get; private init; } = string.Empty;

    public static ApiCall<T> Success(T value) => new() { IsSuccess = true, Value = value };

    // 실패해도 본문을 그대로 들고 있는다(X05). 대기열 순번과 업데이트 주소는 "실패" 응답에 실려 오기 때문이다.
    public static ApiCall<T> Fail(string message, int? errorCode = null, T value = default) => new()
    {
        IsSuccess = false,
        Message = message,
        ErrorCode = errorCode,
        Value = value,
    };
}

public sealed class EmptyResponse { public int Result { get; set; } }
public sealed class LoginResponse { public int Result { get; set; } public string ClientUpdateUrl { get; set; } = string.Empty; public long AccountId { get; set; } public string AuthToken { get; set; } = string.Empty; }
public sealed class WorldListResponse { public int Result { get; set; } public List<WorldSummaryDto> WorldList { get; set; } = []; }
public sealed class CharacterListResponse { public int Result { get; set; } public List<OnlineCharacter> CharacterInfoList { get; set; } = []; public List<OnlineCharacterLook> CharacterLookList { get; set; } = []; }
public sealed class CharacterCreationDefaultsResponse { public int Result { get; set; } public CharacterCreationDefaultsDto Defaults { get; set; } }
public sealed class EnterFieldResponse { public int Result { get; set; } public int ChannelId { get; set; } public int QueuePosition { get; set; } public string EnterFieldToken { get; set; } = string.Empty; public string WorldAddressIp { get; set; } = string.Empty; public string WorldAddressPort { get; set; } = string.Empty; }

public sealed class CharacterCreationInfo
{
    public string Nickname { get; set; } = string.Empty;
    public byte BodyType { get; set; }
    public byte ClassCode { get; set; }
    public int Eye { get; set; }
    public int HairStyle { get; set; }
    public int Mustache { get; set; }
    public int Cloak { get; set; }
    public int Pants { get; set; }
    public int Dress { get; set; }
    public int Armor { get; set; }
    public int Helmet { get; set; }
}

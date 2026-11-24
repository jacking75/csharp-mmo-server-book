using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

using MemoryPack;

using Microsoft.Extensions.Logging;

using GatewayServer.Networking;
using SharedObservability;
using SharedProtocol;
using StackExchange.Redis;

namespace GatewayServer.Handlers;

/// <summary>
/// 친구·길드와 랭킹을 처리한다.
///
/// 이 둘은 캐릭터가 소유한 상태(골드·인벤토리)를 건드리지 않는다. 그래서 writer lease가 필요 없고,
/// Field를 거칠 이유도 없다 — Gateway가 DBWorker에 바로 묻는다.
/// 반대로 상점·우편·퀘스트·거래는 lease가 필요해서 Field를 지난다.
///
/// 접속 여부는 Redis가 답한다. DB에 두면 프로세스가 죽을 때마다 "접속 중"이 거짓말로 남는다.
/// </summary>
public sealed class SocialHandler(
    HttpClient http,
    IConnectionMultiplexer redis,
    GatewayOptions options,
    UserManager users,
    ClientConnectionRegistry connections,
    ILogger<SocialHandler> logger)
{
    public void RegisterTo(PacketDispatcher dispatcher)
    {
        dispatcher.Map(PacketId.SocialCommandRequest, HandleSocial);
        dispatcher.Map(PacketId.RankingRequest, HandleRanking);
    }

    private void HandleSocial(NetworkPacket packet)
    {
        var user = users.Find(packet.SessionId);
        if (user is null)
        {
            return;
        }

        var request = MemoryPackSerializer.Deserialize<SocialCommandRequest>(packet.Data);
        if (request is null || !Enum.IsDefined((SocialCommand)request.Command))
        {
            Send(packet.SessionId, new SocialStateResponse { Result = (short)SocialResult.InvalidRequest }, PacketId.SocialStateResponse);
            return;
        }

        // 패킷 스레드를 DB 왕복 동안 붙잡지 않는다. 결과는 준비되면 그 세션으로 보낸다.
        SocialAsync(packet.SessionId, user, request).Observe(logger, "social request handling");
    }

    private async Task SocialAsync(string sessionId, ConnectedUser user, SocialCommandRequest request)
    {
        var response = await PostAsync<SocialStateData>("internal/social/command", new SocialCommandRequestData
        {
            WorldId = options.WorldId,
            CharacterId = user.CharacterId,
            Command = request.Command,
            Target = request.Target,
        });

        var state = response.Data ?? new SocialStateData();
        var notice = new SocialStateResponse
        {
            Result = (short)response.Result,
            Friends = [.. state.Friends.Select(friend => new SocialEntry
            {
                CharacterId = friend.CharacterId, Name = friend.Name, Level = friend.Level,
                Online = IsOnline(friend.CharacterId),
            })],
            GuildId = state.GuildId,
            GuildName = state.GuildName,
            GuildLeaderCharacterId = state.GuildLeaderCharacterId,
            GuildMembers = [.. state.GuildMembers.Select(member => new SocialEntry
            {
                CharacterId = member.CharacterId, Name = member.Name, Level = member.Level,
                MemberRank = member.MemberRank, Online = IsOnline(member.CharacterId),
            })],
        };
        Send(sessionId, notice, PacketId.SocialStateResponse);
    }

    private void HandleRanking(NetworkPacket packet)
    {
        var user = users.Find(packet.SessionId);
        if (user is null)
        {
            return;
        }

        var request = MemoryPackSerializer.Deserialize<RankingRequest>(packet.Data);
        if (request is null || !Enum.IsDefined((RankingBoard)request.Board))
        {
            Send(packet.SessionId, new RankingResponse { Result = (short)CharacterServiceResult.InvalidRequest }, PacketId.RankingResponse);
            return;
        }

        RankingAsync(packet.SessionId, user, request).Observe(logger, "ranking request handling");
    }

    private async Task RankingAsync(string sessionId, ConnectedUser user, RankingRequest request)
    {
        var response = await PostAsync<RankingListData>("internal/ranking/query", new RankingQueryRequestData
        {
            WorldId = options.WorldId,
            Board = request.Board,
            Snapshot = request.Snapshot,
            Offset = Math.Max(0, request.Offset),
            Count = request.Count is < 1 or > 50 ? 20 : request.Count,
            CharacterId = user.CharacterId,
        });

        var data = response.Data ?? new RankingListData();
        Send(sessionId, new RankingResponse
        {
            Result = (short)response.Result,
            Board = request.Board,
            SnapshotAtUnixMs = data.SnapshotAtUnixMs,
            MyRank = data.MyRank,
            Entries = [.. data.Entries.Select(entry => new RankingEntry
            {
                Rank = entry.Rank, CharacterId = entry.CharacterId, Name = entry.Name, Score = entry.Score,
            })],
        }, PacketId.RankingResponse);
    }

    private bool IsOnline(long characterId)
    {
        try
        {
            return redis.GetDatabase().KeyExists(OnlineKeys.Character(options.WorldId, characterId));
        }
        catch (RedisException)
        {
            return false;
        }
    }

    private async Task<CharacterServiceResponse<T>> PostAsync<T>(string path, object payload)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
            message.Headers.Add(InternalSecurity.KeyHeader, options.DbWorkerInternalKey);
            message.Headers.Add(InternalSecurity.CallerHeader, "gateway");
            using var response = await http.SendAsync(message);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>() ?? Unavailable<T>()
                : Unavailable<T>();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(exception, "Content request failed. Path={Path}", path);
            return Unavailable<T>();
        }
    }

    private static CharacterServiceResponse<T> Unavailable<T>() => new() { Result = (int)CharacterServiceResult.DatabaseFailure };

    private void Send<T>(string sessionId, T message, PacketId packetId) where T : PacketBase
    {
        var data = MemoryPackSerializer.Serialize(message);
        PacketHeader.Write(data, packetId);
        connections.Send(sessionId, data);
    }
}

/// <summary>랭킹 조회 요청. DBWorker의 RankingQueryRequest와 같은 모양이다.</summary>
public sealed class RankingQueryRequestData
{
    public int WorldId { get; set; }
    public byte Board { get; set; }
    public bool Snapshot { get; set; }
    public int Offset { get; set; }
    public int Count { get; set; }
    public long CharacterId { get; set; }
}

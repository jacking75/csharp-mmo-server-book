using System;
using System.Linq;

using MemoryPack;

using Microsoft.Extensions.Logging;

using GatewayServer.Networking;
using GatewayServer.Redis;
using SharedProtocol;

namespace GatewayServer.Handlers;

/// <summary>
/// 파티 명령을 처리한다.
///
/// 상태의 주인은 Redis(<see cref="PartyStore"/>)이고 여기서는 명령을 그 위에 적용한 뒤
/// "바뀌었다"를 버스에 올린다. 실제 전달은 <see cref="PartySubscriber"/>가 각 Gateway에서 한다.
/// 파티원이 어느 Gateway에 붙어 있는지는 명령을 받은 쪽이 알 수 없기 때문이다.
/// </summary>
public sealed class PartyHandler(
    PartyStore parties,
    RedisTokenStore tokens,
    GatewayOptions options,
    UserManager users,
    FieldAdmissionProcessor admissions,
    ClientConnectionRegistry connections,
    ILogger<PartyHandler> logger)
{
    public void RegisterTo(PacketDispatcher dispatcher) => dispatcher.Map(PacketId.PartyCommandRequest, Handle);

    private void Handle(NetworkPacket packet)
    {
        var user = users.Find(packet.SessionId);
        if (user is null)
        {
            return;
        }

        var request = MemoryPackSerializer.Deserialize<PartyCommandRequest>(packet.Data);
        if (request is null || !Enum.IsDefined((PartyCommand)request.Command))
        {
            Reply(packet.SessionId, PartyResult.InvalidRequest, null);
            return;
        }

        switch ((PartyCommand)request.Command)
        {
            case PartyCommand.Invite: Invite(packet.SessionId, user, request.Target); return;
            case PartyCommand.Accept: Accept(packet.SessionId, user); return;
            case PartyCommand.Decline: parties.ClearInvite(options.WorldId, user.CharacterId); return;
            case PartyCommand.Leave: Leave(packet.SessionId, user); return;
            case PartyCommand.Kick: Kick(packet.SessionId, user, request.Target); return;
            case PartyCommand.Disband: Disband(packet.SessionId, user); return;
        }
    }

    private void Invite(string sessionId, ConnectedUser user, string targetName)
    {
        // 초대 대상은 다른 Gateway 에 붙어 있을 수 있다. 그래서 이 프로세스의 세션 목록이 아니라
        // Redis 의 접속 색인에서 찾는다.
        var targetCharacterId = tokens.FindOnlineCharacter(options.WorldId, targetName);
        if (targetCharacterId == 0 || targetCharacterId == user.CharacterId)
        {
            Reply(sessionId, PartyResult.TargetOffline, parties.Find(options.WorldId, user.CharacterId));
            return;
        }

        // 초대하는 쪽에 파티가 없으면 이 자리에서 만든다. "파티 만들기"를 따로 두지 않는 이유는
        // 혼자만 있는 파티에는 아무 뜻이 없기 때문이다.
        var state = parties.Find(options.WorldId, user.CharacterId) ?? parties.Create(options.WorldId, user.CharacterId, user.NickName);
        if (state is null)
        {
            Reply(sessionId, PartyResult.Unavailable, null);
            return;
        }

        if (state.LeaderCharacterId != user.CharacterId)
        {
            Reply(sessionId, PartyResult.NotLeader, state);
            return;
        }

        if (state.Members.Count >= PartyStore.MaxMembers)
        {
            Reply(sessionId, PartyResult.Full, state);
            return;
        }

        if (parties.Find(options.WorldId, targetCharacterId) is not null)
        {
            Reply(sessionId, PartyResult.AlreadyInParty, state);
            return;
        }

        if (!parties.Invite(options.WorldId, targetCharacterId, state.PartyId))
        {
            Reply(sessionId, PartyResult.Unavailable, state);
            return;
        }

        parties.Publish(new PartyBroadcast
        {
            Kind = "invite",
            WorldId = options.WorldId,
            PartyId = state.PartyId,
            TargetCharacterId = targetCharacterId,
            InviterName = user.NickName,
        });
        Reply(sessionId, PartyResult.None, state);
    }

    private void Accept(string sessionId, ConnectedUser user)
    {
        var partyId = parties.TakeInvite(options.WorldId, user.CharacterId);
        if (partyId is null)
        {
            Reply(sessionId, PartyResult.NotFound, null);
            return;
        }

        if (parties.Find(options.WorldId, user.CharacterId) is not null)
        {
            Reply(sessionId, PartyResult.AlreadyInParty, null);
            return;
        }

        var state = parties.Join(partyId, options.WorldId, user.CharacterId, user.NickName);
        if (state is null)
        {
            Reply(sessionId, PartyResult.Unavailable, null);
            return;
        }

        Announce(state);
    }

    private void Leave(string sessionId, ConnectedUser user)
    {
        var current = parties.Find(options.WorldId, user.CharacterId);
        if (current is null)
        {
            Reply(sessionId, PartyResult.NotFound, null);
            return;
        }

        var remaining = parties.Leave(current.PartyId, options.WorldId, user.CharacterId);

        // 나간 사람에게는 빈 파티를, 남은 사람에게는 새 목록을 보낸다.
        Reply(sessionId, PartyResult.None, null);
        PushMembers(user.CharacterId, []);
        AnnounceOrDissolve(remaining, current);
    }

    private void Kick(string sessionId, ConnectedUser user, string targetName)
    {
        var state = parties.Find(options.WorldId, user.CharacterId);
        if (state is null)
        {
            Reply(sessionId, PartyResult.NotFound, null);
            return;
        }

        if (state.LeaderCharacterId != user.CharacterId)
        {
            Reply(sessionId, PartyResult.NotLeader, state);
            return;
        }

        var target = state.Members.FirstOrDefault(member => member.Name == targetName);
        if (target is null || target.CharacterId == user.CharacterId)
        {
            Reply(sessionId, PartyResult.NotFound, state);
            return;
        }

        var remaining = parties.Leave(state.PartyId, options.WorldId, target.CharacterId);
        PushMembers(target.CharacterId, []);

        // 추방당한 한 명에게만 빈 목록을 보낸다. 대상이 지정된 방송은 그 한 명에게만 간다.
        parties.Publish(new PartyBroadcast
        {
            Kind = "state",
            WorldId = options.WorldId,
            PartyId = state.PartyId,
            TargetCharacterId = target.CharacterId,
            State = new PartyStateData { PartyId = state.PartyId, WorldId = options.WorldId },
        });
        AnnounceOrDissolve(remaining, state);
    }

    private void Disband(string sessionId, ConnectedUser user)
    {
        var state = parties.Find(options.WorldId, user.CharacterId);
        if (state is null)
        {
            Reply(sessionId, PartyResult.NotFound, null);
            return;
        }

        if (state.LeaderCharacterId != user.CharacterId)
        {
            Reply(sessionId, PartyResult.NotLeader, state);
            return;
        }

        parties.Disband(state);
        Dissolve(state);
    }

    /// <summary>누가 빠진 뒤 파티가 남았으면 새 목록을 알리고, 사라졌으면 빠지기 전 명단에 해산을 알린다.</summary>
    private void AnnounceOrDissolve(PartyStateData remaining, PartyStateData before)
    {
        if (remaining is not null)
        {
            Announce(remaining);
        }
        else
        {
            Dissolve(before);
        }
    }

    /// <summary>파티가 사라졌다. 그 순간의 명단 전원에게 알리고 Field의 분배 대상도 비운다.</summary>
    private void Dissolve(PartyStateData state)
    {
        foreach (var member in state.Members)
        {
            PushMembers(member.CharacterId, []);
        }

        parties.Publish(new PartyBroadcast
        {
            Kind = "disband",
            WorldId = options.WorldId,
            PartyId = state.PartyId,
            State = new PartyStateData { PartyId = state.PartyId, WorldId = options.WorldId, Members = state.Members },
        });
    }

    /// <summary>목록이 바뀌었다는 사실을 파티원 전원에게 알리고, 각자의 Field에 경험치 분배 대상을 밀어 넣는다.</summary>
    private void Announce(PartyStateData state)
    {
        parties.Publish(new PartyBroadcast { Kind = "state", WorldId = state.WorldId, PartyId = state.PartyId, State = state });

        var memberIds = PartyStore.MemberIds(state);
        foreach (var member in state.Members)
        {
            PushMembers(member.CharacterId, memberIds);
        }
    }

    // Field 는 Redis 를 보지 않는다. 경험치를 나눌 대상은 이 경로로만 Field 에 닿는다.
    private void PushMembers(long characterId, System.Collections.Generic.IReadOnlyList<long> memberIds)
    {
        var sessionId = users.FindSessionByCharacter(characterId);
        if (sessionId is null)
        {
            return;
        }

        if (!admissions.PushPartyMembers(sessionId, memberIds))
        {
            logger.LogWarning("Party push to field failed. Character={CharacterId}", characterId);
        }
    }

    private void Reply(string sessionId, PartyResult result, PartyStateData state)
    {
        var notice = new PartyStateNotice
        {
            Result = (short)result,
            LeaderCharacterId = state?.LeaderCharacterId ?? 0,
            Members = state is null
                ? []
                : [.. state.Members.Select(member => new PartyMemberEntry { CharacterId = member.CharacterId, Name = member.Name })],
        };
        var data = MemoryPackSerializer.Serialize(notice);
        PacketHeader.Write(data, PacketId.PartyStateNotice);
        connections.Send(sessionId, data);
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using Microsoft.Extensions.Logging;
using GatewayServer.Networking;
using GatewayServer.Protocol;
using GatewayServer.Redis;
using SharedProtocol;

namespace GatewayServer.Handlers;

// 작업 스레드: 큐에 쌓인 입장·재개·퇴장을 Field 에 동기 HTTP 로 전한다.
public sealed partial class FieldAdmissionProcessor
{
    private void Run()
    {
        foreach (var command in _commands.GetConsumingEnumerable())
        {
            // Gateway는 TCP로 들어오므로 여기가 추적의 시작점이다. Field·DBWorker의 span과 로그가 이 TraceId로 이어진다.
            using var activity = GatewayTracing.Source.StartActivity("field admission", ActivityKind.Server);
            try
            {
                Process(command);
            }
            catch (Exception exception)
            {
                ReportFailure(command, exception);
            }
        }
    }

    private void Process(FieldAdmissionCommand command)
    {
        if (command.Kind == FieldAdmissionKind.Leave)
        {
            ProcessLeave(command);
            return;
        }

        if (command.Kind == FieldAdmissionKind.VisionReset)
        {
            ProcessVisionReset(command);
            return;
        }

        if (command.Kind == FieldAdmissionKind.PartySync)
        {
            ProcessPartySync(command);
            return;
        }

        ProcessAdmission(command);
    }

    private void ProcessLeave(FieldAdmissionCommand command)
    {
        try
        {
            Leave(command);
            _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
            _tokens.MarkOffline(_options.WorldId, command.User.AccountId, command.User.CharacterId, command.User.NickName);
            _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldLeaveResult, command.SessionId,
                new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, new FieldJoinResponse(), false, true)));
        }
        finally
        {
            Interlocked.Decrement(ref _pendingLeaves);
        }
    }

    private void ProcessVisionReset(FieldAdmissionCommand command)
    {
        // 클라이언트에 돌려줄 응답은 없다. 다만 조용히 넘기면 화면이 빈 채로 남으므로 로그는 남긴다.
        var reset = Resume(command);
        if (reset.Result != (int)FieldAdmissionResult.None)
        {
            _logger.LogWarning("Field vision reset failed. AdmissionId={AdmissionId} Result={Result}", command.AdmissionId, reset.Result);
        }
    }

    // 파티가 없으면 빈 명단을 넣는다. 끊겨 있던 사이에 파티가 해산됐으면 그대로 남은 옛 명단을 지워야 한다.
    private void ProcessPartySync(FieldAdmissionCommand command)
    {
        var party = _parties.Find(_options.WorldId, command.User.CharacterId);
        if (!PushPartyMembers(command.SessionId, PartyStore.MemberIds(party)))
        {
            _logger.LogWarning("Party sync to field failed. Character={CharacterId}", command.User.CharacterId);
        }
    }

    private void ProcessAdmission(FieldAdmissionCommand command)
    {
        var response = command.Kind != FieldAdmissionKind.Resume ? Join(command)
            : command.HandoverFrom.Length > 0 ? Handover(command) : Resume(command);
        if (command.Kind == FieldAdmissionKind.Resume)
        {
            _metrics.SessionResumed(response.Result == (int)FieldAdmissionResult.None);
        }

        // 이 줄이 상관 추적의 시작점이다. Field·DBWorker의 요청 로그가 같은 상관 ID로 뒤를 잇는다.
        _logger.LogInformation(
            "Field admission requested. AccountId={AccountId} CharacterId={CharacterId} AdmissionId={AdmissionId}"
            + " Kind={Kind} Result={Result}",
            command.User.AccountId, command.User.CharacterId, command.AdmissionId, command.Kind, response.Result);
        _dispatcher.Enqueue(NetworkPacket.Internal(InternalPacketId.FieldAdmissionResult, command.SessionId,
            new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, response, false, false, command.ResumeToken)));
    }

    private void ReportFailure(FieldAdmissionCommand command, Exception exception)
    {
        _logger.LogWarning(exception, "Field admission request failed. Session={SessionId} Kind={Kind}", command.SessionId, command.Kind);
        if (command.Kind is FieldAdmissionKind.VisionReset or FieldAdmissionKind.PartySync)
        {
            return;
        }

        // Leave 분기는 자기 finally에서 이미 세었다. 여기서 또 빼면 음수가 된다.
        var isLeave = command.Kind == FieldAdmissionKind.Leave;
        var packetId = isLeave ? InternalPacketId.FieldLeaveResult : InternalPacketId.FieldAdmissionResult;
        _dispatcher.Enqueue(NetworkPacket.Internal(packetId, command.SessionId,
            new FieldAdmissionWorkResult(command.SessionId, command.AdmissionId, new FieldJoinResponse(), true, isLeave)));
    }

    private FieldJoinResponse Join(FieldAdmissionCommand command)
    {
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route))
        {
            return new FieldJoinResponse { Result = (int)FieldAdmissionResult.WorldOrChannelMismatch };
        }

        var request = CreateFieldPost(FieldUri(route, "internal/field/join"), new FieldJoinRequest
        {
            GatewayInstanceId = _gatewayInstanceId,
            SessionId = command.SessionId,
            AdmissionId = command.AdmissionId,
            AccountId = command.User.AccountId,
            CharacterId = command.User.CharacterId,
            NickName = command.User.NickName,
            WorldId = command.User.WorldId,
            ChannelId = command.User.ChannelId,
            MapId = command.User.MapId,
            AccountAdmissionId = command.AdmissionId,
            RouteEpoch = command.RouteEpoch,
        });
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException("Field join was rejected.");
        }

        return response.Content.ReadFromJsonAsync<FieldJoinResponse>().GetAwaiter().GetResult()
            ?? throw new InvalidDataException("Field join response was invalid.");
    }

    /// <summary>Field에게 이 입장의 세션 ID가 바뀌었다고 알린다. 캐릭터는 그동안 월드에 그대로 있었다.</summary>
    private FieldJoinResponse Resume(FieldAdmissionCommand command)
    {
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route))
        {
            return new FieldJoinResponse { Result = (int)FieldAdmissionResult.WorldOrChannelMismatch };
        }

        var request = CreateFieldPost(FieldUri(route, "internal/field/resume"), new FieldResumeRequest
        {
            GatewayInstanceId = _gatewayInstanceId,
            AdmissionId = command.AdmissionId,
            SessionId = command.SessionId,
        });
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode)
        {
            return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest };
        }

        return response.Content.ReadFromJsonAsync<FieldJoinResponse>().GetAwaiter().GetResult()
            ?? throw new InvalidDataException("Field resume response was invalid.");
    }

    /// <summary>Field 에게 이 입장의 주인이 나로 바뀌었다고 알린다. 캐릭터는 월드에 그대로 있었다.</summary>
    private FieldJoinResponse Handover(FieldAdmissionCommand command)
    {
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route))
        {
            return new FieldJoinResponse { Result = (int)FieldAdmissionResult.WorldOrChannelMismatch };
        }

        var request = CreateFieldPost(FieldUri(route, "internal/field/handover"), new FieldHandoverRequest
        {
            PreviousGatewayInstanceId = command.HandoverFrom,
            GatewayInstanceId = _gatewayInstanceId,
            AdmissionId = command.AdmissionId,
            SessionId = command.SessionId,
        });
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode)
        {
            return new FieldJoinResponse { Result = (int)FieldAdmissionResult.InvalidRequest };
        }

        return response.Content.ReadFromJsonAsync<FieldJoinResponse>().GetAwaiter().GetResult()
            ?? throw new InvalidDataException("Field handover response was invalid.");
    }

    private void Leave(FieldAdmissionCommand command)
    {
        // 자리를 먼저 반납한다. Field 가 대답하지 못해도 이 사람이 나간 것은 사실이라,
        // 반납을 응답에 매달면 Field 가 흔들릴 때마다 자리가 TTL 까지 잠긴다.
        ReleaseInstanceSlot(command.User, command.User.MapId, command.User.ChannelId);
        if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route))
        {
            return;
        }

        var request = CreateFieldPost(FieldUri(route, "internal/field/leave"), new FieldLeaveRequest
        {
            GatewayInstanceId = _gatewayInstanceId,
            AdmissionId = command.AdmissionId,
        });
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException("Field leave was rejected.");
        }
    }
}

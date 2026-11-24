using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http.Json;
using System.Threading;
using Microsoft.Extensions.Logging;
using SharedProtocol;

namespace GatewayServer.Handlers;

// 주기 갱신: 활성·끊긴 입장의 Field lease 와 계정 lease 를 밀어 주고, 잃은 것은 정리한다.
public sealed partial class FieldAdmissionProcessor
{
    /// <summary>
    /// 타이머 콜백은 이전 실행이 끝나기를 기다리지 않는다. Field 응답이 주기(5초)보다 늦으면 갱신이 겹쳐
    /// 같은 입장을 두 번 정리할 수 있으므로, 앞의 실행이 남아 있으면 이번 주기는 건너뛴다.
    /// </summary>
    private void RenewOnce()
    {
        if (Interlocked.Exchange(ref _renewing, 1) == 1)
        {
            return;
        }

        try
        {
            RenewActive();
            MaintainDetached();
        }
        finally
        {
            Volatile.Write(ref _renewing, 0);
        }
    }

    private void RenewActive()
    {
        // 5초 주기라 표본 비용이 문제되지 않는다. 갱신 실패를 로그에서 이어 읽으려면 상관 ID가 있어야 한다.
        using var activity = GatewayTracing.Source.StartActivity("field renew", ActivityKind.Internal);
        var active = _active.ToArray();
        if (active.Length == 0)
        {
            return;
        }

        foreach (var group in active.Chunk(200))
        {
            // 맵·채널마다 담당 Field 가 다르다. 한 Field 의 실패가 다른 Field 접속자에게 번지지 않게 묶음별로 따로 처리한다.
            foreach (var routeGroup in group.GroupBy(item => (item.Value.User.MapId, item.Value.User.ChannelId)))
            {
                try
                {
                    RenewRouteGroup(routeGroup);
                }
                catch (Exception exception)
                {
                    // 일시 장애일 수 있으니 끊지 않는다. 계속 실패하면 Field 쪽 lease 가 만료되고 다음 갱신이 "없음"을 받아 정리된다.
                    _logger.LogWarning(exception, "Field lease renewal failed. MapId={MapId} ChannelId={ChannelId}",
                        routeGroup.Key.MapId, routeGroup.Key.ChannelId);
                }
            }
        }
    }

    private void RenewRouteGroup(IGrouping<(int MapId, int ChannelId), KeyValuePair<string, FieldAdmissionCommand>> routeGroup)
    {
        if (!_routes.TryGet(routeGroup.Key.MapId, routeGroup.Key.ChannelId, out var route))
        {
            Close(routeGroup);
            return;
        }

        using var request = CreateFieldPost(FieldUri(route, "internal/field/renew"), new FieldRenewRequest
        {
            GatewayInstanceId = _gatewayInstanceId,
            AdmissionIds = routeGroup.Select(item => item.Value.AdmissionId).ToList(),
        });
        using var response = _http.Send(request);
        if (!response.IsSuccessStatusCode)
        {
            Close(routeGroup);
            return;
        }

        var result = response.Content.ReadFromJsonAsync<FieldRenewResponse>().GetAwaiter().GetResult();
        if (!IsConsistentRenewal(routeGroup, result))
        {
            Close(routeGroup);
            return;
        }

        CloseMissing(routeGroup, result);
        KeepRenewed(routeGroup, result);
    }

    /// <summary>요청한 입장 하나하나가 "갱신됨"과 "없음" 중 정확히 한쪽에만 들어 있는가.</summary>
    private static bool IsConsistentRenewal(IEnumerable<KeyValuePair<string, FieldAdmissionCommand>> routeGroup, FieldRenewResponse result)
    {
        var requested = routeGroup.Select(item => item.Value.AdmissionId).ToHashSet();
        return result is not null && result.Result == 0
            && requested.SetEquals(result.RenewedAdmissionIds.Concat(result.MissingAdmissionIds))
            && !result.RenewedAdmissionIds.Intersect(result.MissingAdmissionIds).Any();
    }

    private void CloseMissing(IEnumerable<KeyValuePair<string, FieldAdmissionCommand>> routeGroup, FieldRenewResponse result)
    {
        foreach (var item in routeGroup.Where(item => result.MissingAdmissionIds.Contains(item.Value.AdmissionId)))
        {
            // 전이 중이거나 이미 다른 Field 로 옮겨 갔으면 떠나온 Field 에 없는 것이 정상이다. 끊으면 이동하던 사람이 튕긴다.
            if (_transferring.ContainsKey(item.Key) || !_active.TryRemove(item))
            {
                continue;
            }

            _tokens.Release(item.Value.User.AccountId, item.Value.User.AccountOwnerToken);
            _connections.Close(item.Key);
        }
    }

    private void KeepRenewed(IEnumerable<KeyValuePair<string, FieldAdmissionCommand>> routeGroup, FieldRenewResponse result)
    {
        foreach (var item in routeGroup.Where(item => result.RenewedAdmissionIds.Contains(item.Value.AdmissionId)))
        {
            if (!_tokens.Renew(item.Value.User.AccountId, item.Value.User.AccountOwnerToken))
            {
                _active.TryRemove(item.Key, out _);
                _connections.Close(item.Key);
                continue;
            }

            // 접속 표시도 같은 주기로 밀어 넣는다. Gateway가 죽으면 TTL이 지나 저절로 사라진다.
            _tokens.MarkOnline(_options.WorldId, item.Value.User.AccountId, item.Value.User.CharacterId, item.Value.User.NickName);
            RefreshInstanceSlot(item.Value.User);
        }
    }

    /// <summary>
    /// 붙잡아 둔 입장의 수명을 관리한다. 유예 시간이 지났거나 lease 갱신이 실패하면 정식으로 내보낸다.
    /// 갱신을 멈추면 Field가 15초 뒤 캐릭터를 걷어가므로, 돌아올 자리를 지키려면 여기서 계속 갱신해야 한다.
    /// </summary>
    private void MaintainDetached()
    {
        if (_detached.IsEmpty)
        {
            return;
        }

        var grace = TimeSpan.FromSeconds(_options.ResumeGraceSeconds);
        foreach (var (token, entry) in _detached.ToArray())
        {
            var expired = _time.GetElapsedTime(entry.DetachedAtTimestamp) >= grace;
            if (!expired && RenewOne(entry.Command) && _tokens.Renew(entry.Command.User.AccountId, entry.Command.User.AccountOwnerToken))
            {
                // 돌아올 자리를 지키려면 인스턴스 자리도 함께 붙잡아야 한다.
                RefreshInstanceSlot(entry.Command.User);
                continue;
            }

            if (_detached.TryRemove(token, out var dropped))
            {
                ReleaseDetached(dropped.Command);
            }
        }
    }

    private bool RenewOne(FieldAdmissionCommand command)
    {
        try
        {
            if (!_routes.TryGet(command.User.MapId, command.User.ChannelId, out var route))
            {
                return false;
            }

            using var request = CreateFieldPost(FieldUri(route, "internal/field/renew"), new FieldRenewRequest
            {
                GatewayInstanceId = _gatewayInstanceId,
                AdmissionIds = [command.AdmissionId],
            });
            using var response = _http.Send(request);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            var result = response.Content.ReadFromJsonAsync<FieldRenewResponse>().GetAwaiter().GetResult();
            return result is { Result: 0 } && result.RenewedAdmissionIds.Contains(command.AdmissionId);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Detached admission renewal failed. Admission={AdmissionId}", command.AdmissionId);
            return false;
        }
    }

    private void ReleaseDetached(FieldAdmissionCommand command)
    {
        try
        {
            Leave(command);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Detached admission leave failed. Admission={AdmissionId}", command.AdmissionId);
        }

        _tokens.Release(command.User.AccountId, command.User.AccountOwnerToken);
    }

    private void Close(IEnumerable<KeyValuePair<string, FieldAdmissionCommand>> commands)
    {
        foreach (var command in commands)
        {
            _active.TryRemove(command.Key, out _);
            _tokens.Release(command.Value.User.AccountId, command.Value.User.AccountOwnerToken);
            _tokens.MarkOffline(
                _options.WorldId, command.Value.User.AccountId, command.Value.User.CharacterId, command.Value.User.NickName);
            _connections.Close(command.Key);
        }
    }
}

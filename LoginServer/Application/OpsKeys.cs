using System;
using System.Linq;
using Microsoft.Extensions.Configuration;
using SharedProtocol;

namespace LoginServer.Application;

/// <summary>
/// 운영 API가 받아들이는 키. 두 종류다.
///
/// <b>사람별 키</b>(<c>Ops:ActorKeys:{이름}</c>) - 키가 곧 신원이다. 이 키로 들어온 요청의 행위자는 키 주인의 이름으로 고정되고,
///   요청 헤더의 행위자 값은 무시한다. 감사 로그의 "누가"가 자기 신고가 아니게 된다.
/// <b>공용 키</b>(<c>Ops:ApiKey</c>) - 예전 방식. 키를 가진 누구나 행위자 이름을 마음대로 댄다.
///   사람별 키가 없는 배치와 기존 도구를 위해 남아 있고, 사람별 키를 쓰게 되면 비워서 닫는다.
///
/// 둘 다 쉼표로 여러 키를 둘 수 있다(회전 중 겹침). 키가 하나도 설정되지 않았으면 모든 요청을 거절한다.
/// </summary>
public sealed class OpsKeys
{
    public const int MaxActorLength = 64;

    private readonly InternalKeySet _shared;
    private readonly (string Actor, InternalKeySet Keys)[] _byActor;

    public OpsKeys(IConfiguration configuration)
    {
        _shared = InternalKeySet.Parse(configuration["Ops:ApiKey"]);
        _byActor = [.. configuration.GetSection("Ops:ActorKeys").GetChildren()
            .Select(child => (Actor: child.Key, Keys: InternalKeySet.Parse(child.Value)))
            .Where(entry => entry.Keys.Count > 0)];

        var invalid = _byActor.FirstOrDefault(entry => string.IsNullOrWhiteSpace(entry.Actor) || entry.Actor.Length > MaxActorLength);
        if (invalid.Actor is not null)
        {
            throw new InvalidOperationException($"Ops:ActorKeys name is invalid: '{invalid.Actor}'.");
        }
    }

    /// <summary>사람별 키를 하나라도 쓰는가. 쓰면서 공용 키도 열려 있으면 운영자가 알아야 한다.</summary>
    public bool HasActorKeys => _byActor.Length > 0;

    public bool HasSharedKey => _shared.Count > 0;

    /// <summary>
    /// 내민 키가 맞으면 신원을 돌려준다. 사람별 키면 키 주인의 이름, 공용 키면 빈 문자열(행위자는 요청이 댄다),
    /// 맞는 키가 없으면 null이다. 모든 키를 끝까지 비교해 어느 키에서 맞았는지가 시간으로 새지 않게 한다.
    /// </summary>
    public string Authenticate(string presentedKey)
    {
        string owner = null;
        foreach (var (actor, keys) in _byActor)
        {
            if (keys.Matches(presentedKey))
            {
                owner ??= actor;
            }
        }

        var sharedMatched = _shared.Matches(presentedKey);
        return owner ?? (sharedMatched ? string.Empty : null);
    }
}

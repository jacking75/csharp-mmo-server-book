using System;
using System.Collections.Generic;
using System.Linq;

namespace SharedProtocol;

/// <summary>
/// 한 쌍이 쓰는 키들. 회전 중에는 <b>둘</b>이고 평소에는 하나다.
///
/// 설정에는 쉼표로 잇는다 — <c>"새키,옛키"</c>. 앞의 것이 "지금 쓰는 키"이고 나머지는 겹침 기간 동안
/// 아직 받아 주는 옛 키다. 이 순서가 곧 회전 절차의 뼈대다.
/// </summary>
public sealed class InternalKeySet
{
    private readonly string[] _keys;

    private InternalKeySet(string[] keys) => _keys = keys;

    public static readonly InternalKeySet Empty = new([]);

    public static InternalKeySet Parse(string? value)
        => new([.. (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]);

    public int Count => _keys.Length;

    /// <summary>부를 때 내미는 키. 회전 중이면 새 키다.</summary>
    public string Current => _keys.Length > 0 ? _keys[0] : string.Empty;

    /// <summary>
    /// 이 꾸러미의 어느 키와도 맞는가. 하나씩 상수 시간으로 비교한다 —
    /// 먼저 맞는 것이 나와도 끝내지 않아야 "몇 번째에서 맞았는가"가 시간으로 새지 않는다.
    /// </summary>
    public bool Matches(string? presented)
    {
        var matched = false;
        foreach (var key in _keys)
        {
            matched |= InternalSecurity.KeyMatches(presented, key);
        }

        return matched;
    }
}

/// <summary>
/// 받아들이는 쪽이 쥔 키 꾸러미들. <b>부르는 쪽마다 따로</b>다.
///
/// 예전에는 여섯 서버가 같은 문자열 하나를 서로에게 보여 줬다. 그러면 두 가지가 동시에 나빠진다 —
/// 한 곳이 새면 전부 새고, 바꾸려면 전부를 동시에 재시작해야 한다.
///
/// 지금은 쌍마다 키가 다르고, 받아들이는 쪽이 쌍마다 <b>여러 키를 동시에</b> 받아들일 수 있다.
/// 그래서 무중단 회전이 세 걸음으로 끝난다.
///   1. 받는 쪽에 새 키를 <b>더한다</b>(<c>"새키,옛키"</c>). 한 대씩 재시작해도 옛 키가 아직 통한다.
///   2. 부르는 쪽을 새 키로 바꾼다. 한 대씩 재시작한다.
///   3. 받는 쪽에서 옛 키를 <b>뺀다</b>(<c>"새키"</c>). 한 대씩 재시작한다.
/// 어느 걸음에서도 "전부 동시에"가 없다. 절차는 docs/operations-runbook.md 에 있다.
///
/// 부르는 쪽은 자기 역할을 <see cref="InternalSecurity.CallerHeader"/> 로 밝힌다. 그래야 받는 쪽이
/// 어느 꾸러미로 볼지 안다 — 밝히지 않으면 어떤 키로도 통과하지 못한다.
/// </summary>
public sealed class InternalKeyRing
{
    private readonly Dictionary<string, InternalKeySet> _byCaller;

    private InternalKeyRing(Dictionary<string, InternalKeySet> byCaller) => _byCaller = byCaller;

    /// <summary>설정의 <c>{서비스}:InternalKeys</c> 아래 항목들(부르는 쪽 역할 -> 키 문자열)로 만든다.</summary>
    public static InternalKeyRing FromPairs(IEnumerable<KeyValuePair<string, string>> pairs)
        => new(pairs
            .Select(pair => new KeyValuePair<string, InternalKeySet>(pair.Key, InternalKeySet.Parse(pair.Value)))
            .Where(pair => pair.Value.Count > 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase));

    public int CallerCount => _byCaller.Count;

    public IEnumerable<string> Callers => _byCaller.Keys;

    /// <summary>이 역할이 내민 키가 맞는가. 모르는 역할이거나 키가 다르면 false 다.</summary>
    public bool Matches(string? callerRole, string? presentedKey)
        => !string.IsNullOrWhiteSpace(callerRole)
        && _byCaller.TryGetValue(callerRole, out var keys)
        && keys.Matches(presentedKey);

    /// <summary>
    /// 받아들일 키가 하나도 없으면 기동을 멈춘다. 빈 꾸러미로 뜬 서버는 모든 내부 호출을 거절하는데,
    /// 그 증상은 "왜인지 아무도 나에게 오지 않는다"라 원인을 찾는 데 오래 걸린다.
    /// </summary>
    public InternalKeyRing RequireCallers(string configurationPath, params string[] expected)
    {
        var missing = expected.Where(role => !_byCaller.ContainsKey(role)).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException($"{configurationPath} is missing keys for: {string.Join(", ", missing)}.");
        }

        return this;
    }
}

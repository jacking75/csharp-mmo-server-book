using System;
using System.Collections.Generic;

using SharedProtocol;

using Xunit;

namespace UnitTests;

/// <summary>
/// 쌍별 내부 키와 무중단 회전의 계약.
///
/// 여기서 보는 것은 회전 절차 그 자체다 — 받는 쪽이 두 키를 동시에 받아들이는 구간이 있어야
/// "전부 동시에 재시작"이 사라진다. 그 구간이 없으면 쌍을 나눠도 회전은 여전히 정지 작업이다.
/// </summary>
public class InternalKeyRingTests
{
    [Fact]
    public void 부르는_역할마다_다른_키를_요구한다()
    {
        var ring = Ring(("gateway", "key-gateway"), ("field", "key-field"));

        Assert.True(ring.Matches("gateway", "key-gateway"));
        Assert.True(ring.Matches("field", "key-field"));

        // 남의 키로는 통하지 않는다. 한 쌍이 새도 다른 쌍은 그대로라는 뜻이다.
        Assert.False(ring.Matches("gateway", "key-field"));
        Assert.False(ring.Matches("field", "key-gateway"));
    }

    [Fact]
    public void 역할을_밝히지_않으면_거절한다()
    {
        var ring = Ring(("gateway", "key-gateway"));

        Assert.False(ring.Matches(null, "key-gateway"));
        Assert.False(ring.Matches(string.Empty, "key-gateway"));
        Assert.False(ring.Matches("unknown", "key-gateway"));
    }

    [Fact]
    public void 회전_중에는_새_키와_옛_키가_함께_통한다()
    {
        // 1단계 — 받는 쪽에 새 키를 더한다. 부르는 쪽은 아직 옛 키를 쓴다.
        var overlapping = Ring(("gateway", "new-key,old-key"));
        Assert.True(overlapping.Matches("gateway", "old-key"));
        Assert.True(overlapping.Matches("gateway", "new-key"));

        // 3단계 — 부르는 쪽이 모두 넘어간 뒤 옛 키를 뺀다.
        var rotated = Ring(("gateway", "new-key"));
        Assert.True(rotated.Matches("gateway", "new-key"));
        Assert.False(rotated.Matches("gateway", "old-key"));
    }

    [Fact]
    public void 부르는_쪽은_맨_앞_키를_쓴다()
    {
        Assert.Equal("new-key", InternalKeySet.Parse("new-key,old-key").Current);
        Assert.Equal(2, InternalKeySet.Parse(" new-key , old-key ").Count);
        Assert.Equal(0, InternalKeySet.Parse(string.Empty).Count);
    }

    [Fact]
    public void 받아들일_키가_없으면_기동을_멈춘다()
    {
        var ring = Ring(("gateway", "key-gateway"));

        var failure = Assert.Throws<InvalidOperationException>(() => ring.RequireCallers("DBWorker:InternalKeys", "gateway", "field"));
        Assert.Contains("field", failure.Message, StringComparison.Ordinal);
    }

    private static InternalKeyRing Ring(params (string Caller, string Keys)[] entries)
        => InternalKeyRing.FromPairs(
            Array.ConvertAll(entries, entry => new KeyValuePair<string, string>(entry.Caller, entry.Keys)));
}

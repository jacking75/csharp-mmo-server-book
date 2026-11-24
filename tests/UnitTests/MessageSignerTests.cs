using SharedProtocol;
using Xunit;

namespace UnitTests;

public class MessageSignerTests
{
    [Fact]
    public void 키_회전_중에는_옛키와_새키로_서명한_메시지를_모두_받는다()
    {
        var oldPublisher = new MessageSigner("old-key");
        var newPublisher = new MessageSigner("new-key,old-key");
        var receiverDuringOverlap = new MessageSigner("new-key,old-key");

        Assert.True(receiverDuringOverlap.TryUnwrap(oldPublisher.Wrap("a"), out _));
        Assert.True(receiverDuringOverlap.TryUnwrap(newPublisher.Wrap("b"), out _));

        // 겹침이 끝나(옛 키를 뺌) 뒤에는 옛 키 서명을 거절한다.
        Assert.False(new MessageSigner("new-key").TryUnwrap(oldPublisher.Wrap("c"), out _));
    }

    [Fact]
    public void 가로챈_메시지를_다시_발행해도_두_번째는_거절한다()
    {
        var signer = new MessageSigner("key");
        var message = signer.Wrap("{\"Kind\":1}");

        Assert.True(signer.TryUnwrap(message, out var payload));
        Assert.Equal("{\"Kind\":1}", payload);
        Assert.False(signer.TryUnwrap(message, out _));
    }

    [Fact]
    public void 허용_시간을_넘긴_메시지는_서명이_맞아도_거절한다()
    {
        var clock = new ManualClock();
        var signer = new MessageSigner("key", clock);
        var message = signer.Wrap("x");

        clock.Advance(MessageSigner.FreshnessWindow + TimeSpan.FromSeconds(1));

        Assert.False(signer.TryUnwrap(message, out _));
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan span) => _now += span;
    }
}

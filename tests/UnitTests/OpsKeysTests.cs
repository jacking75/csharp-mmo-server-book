using LoginServer.Application;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace UnitTests;

public class OpsKeysTests
{
    [Fact]
    public void 사람별_키는_키_주인을_행위자로_고정하고_공용_키는_자기_신고로_남는다()
    {
        var keys = Create(
            ("Ops:ApiKey", "shared"),
            ("Ops:ActorKeys:alice", "alice-new,alice-old"),
            ("Ops:ActorKeys:bob", "bob-key"));

        Assert.Equal("alice", keys.Authenticate("alice-old"));
        Assert.Equal("bob", keys.Authenticate("bob-key"));
        Assert.Equal(string.Empty, keys.Authenticate("shared"));
        Assert.Null(keys.Authenticate("nope"));
    }

    [Fact]
    public void 키가_하나도_없으면_빈_키도_통과하지_못한다()
    {
        var keys = Create();

        Assert.Null(keys.Authenticate(""));
        Assert.Null(keys.Authenticate(null));
    }

    private static OpsKeys Create(params (string Key, string Value)[] values)
        => new(new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build());
}

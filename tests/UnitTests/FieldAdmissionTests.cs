using FieldServer;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

public sealed class FieldAdmissionTests
{
    [Fact]
    public void CapacityDuplicateAndExpiryBoundariesAreEnforced()
    {
        var time = new FakeTimeProvider();
        var options = new FieldOptions
        {
            WorldId = 1, ChannelId = 1, MapId = 1, ServedMapIds = [1], MaxCharacters = 1,
            LeaseSeconds = 5, SpawnX = 1312, SpawnY = 896,
        };
        var registry = new AdmissionRegistry(options, time);
        var first = Request("first", 1, 11);

        Assert.Equal((int)FieldAdmissionResult.None, registry.Join(first).Result);
        Assert.Equal((int)FieldAdmissionResult.None, registry.Join(first).Result);

        var conflictingDuplicate = Request("first", 2, 22);

        Assert.Equal((int)FieldAdmissionResult.InvalidRequest, registry.Join(conflictingDuplicate).Result);
        Assert.Equal((int)FieldAdmissionResult.Full, registry.Join(Request("second", 2, 22)).Result);

        time.Advance(TimeSpan.FromSeconds(5));

        Assert.Single(registry.TakeExpired());
        Assert.Equal((int)FieldAdmissionResult.None, registry.Join(Request("reentered", 1, 11)).Result);
    }

    private static FieldJoinRequest Request(string admissionId, long accountId, long characterId) => new()
    {
        GatewayInstanceId = "gateway:test", SessionId = admissionId, AdmissionId = admissionId,
        AccountId = accountId, CharacterId = characterId, WorldId = 1, ChannelId = 1, MapId = 1,
        NickName = $"P{characterId}",
    };
}

using FieldServer.World;
using SharedProtocol;
using SharedWorld;
using Xunit;

namespace UnitTests;

public sealed class PartyRewardTests
{
    [Fact]
    public async Task OnlyOnlineNearbySameMapMembersReceiveTheirShare()
    {
        await using var fixture = new FieldRuntimeFixture();
        var leaderRequest = Add(fixture, 1, "leader", 1312, 896);
        var nearRequest = Add(fixture, 2, "near", 1376, 896);
        var far = FindWalkablePointFarFrom(1312, 896);
        var farRequest = Add(fixture, 3, "far", far.X, far.Y);

        Assert.True(fixture.World.TryGet(leaderRequest.AdmissionId, out var leader));
        Assert.True(fixture.World.TryGet(nearRequest.AdmissionId, out var near));
        Assert.True(fixture.World.TryGet(farRequest.AdmissionId, out var distant));
        var distantLevel = distant.Level;
        var distantExp = distant.Exp;

        leader.SetPartyMembers([1, 2, 3, 999]);

        Assert.Equal([2], fixture.Runtime.ExpShareTargets(leader));

        fixture.Runtime.ApplyPartyRewards(
        [
            new PartyRewardData { CharacterId = 2, Level = 2, Exp = 7, NeedExp = 20 },
            new PartyRewardData { CharacterId = 999, Level = 99, Exp = 99 },
        ]);

        Assert.Equal(2, near.Level);
        Assert.Equal(7, near.Exp);
        Assert.Equal(distantLevel, distant.Level);
        Assert.Equal(distantExp, distant.Exp);
    }

    private static FieldJoinRequest Add(FieldRuntimeFixture fixture, long characterId, string admissionId, float x, float y)
    {
        var request = FieldFixtures.Admission();
        request.AdmissionId = admissionId;
        request.SessionId = admissionId;
        request.AccountId = characterId;
        request.CharacterId = characterId;

        Assert.True(fixture.World.TryAdd(request, FieldFixtures.Runtime(x, y)));
        return request;
    }

    private static (float X, float Y) FindWalkablePointFarFrom(float x, float y)
    {
        Assert.True(MapCatalog.TryGet(1, out var map));

        for (var tileY = 0; tileY < map.Height; tileY++)
        {
            for (var tileX = 0; tileX < map.Width; tileX++)
            {
                if (!map.IsTileWalkable(tileX, tileY))
                {
                    continue;
                }

                var candidateX = (tileX + 0.5f) * map.TileSize;
                var candidateY = (tileY + 0.5f) * map.TileSize;
                var dx = candidateX - x;
                var dy = candidateY - y;
                if (dx * dx + dy * dy > 1200f * 1200f)
                {
                    return (candidateX, candidateY);
                }
            }
        }

        throw new InvalidOperationException("No distant walkable tile exists in map 1.");
    }
}

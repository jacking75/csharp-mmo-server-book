using FieldServer;
using Xunit;

namespace UnitTests;

/// <summary>수용 인원·처리량에 관한 값은 머신마다 다르므로 코드가 상한을 두지 않는다.</summary>
public class FieldOptionsTests
{
    [Fact]
    public void 수용_인원과_레인_소비자_수에는_코드_상한이_없다()
    {
        var options = Valid();
        options.MaxCharacters = 5000;
        options.AdmissionWorkers = 16;
        options.SaveWorkers = 32;
        options.ContentWorkers = 16;
        options.ShutdownTimeoutSeconds = 600;
        options.MaxVisiblePlayers = 300;

        options.Validate();
    }

    [Theory]
    [InlineData(nameof(FieldOptions.MaxCharacters))]
    [InlineData(nameof(FieldOptions.AdmissionWorkers))]
    [InlineData(nameof(FieldOptions.SaveWorkers))]
    [InlineData(nameof(FieldOptions.ContentWorkers))]
    [InlineData(nameof(FieldOptions.ShutdownTimeoutSeconds))]
    public void 수용_인원과_레인_소비자_수는_1_이상이어야_한다(string property)
    {
        var options = Valid();
        typeof(FieldOptions).GetProperty(property)!.SetValue(options, 0);

        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    private static FieldOptions Valid() => new()
    {
        WorldId = 1, ChannelId = 1, MapId = 1, ServedMapIds = [1], SpawnX = 1312, SpawnY = 896,
        MaxCharacters = 32, LeaseSeconds = 20, CleanupIntervalSeconds = 1,
        DbWorkerUrl = "http://worker.test/", DbWorkerInternalKey = "test-key", Redis = "127.0.0.1:6379",
    };
}

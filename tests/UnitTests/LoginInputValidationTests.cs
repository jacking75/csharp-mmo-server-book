using System.ComponentModel.DataAnnotations;
using LoginServer.Api.Dto;
using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Application.Services;
using LoginServer.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using SharedProtocol;
using Xunit;

namespace UnitTests;

public sealed class LoginInputValidationTests
{
    [Fact]
    public async Task CreateCharacterRejectsLookThatMasterDataDoesNotRecognize()
    {
        var characters = new CharacterInfoClientThatMustNotBeCalled();
        var service = new CreateCharacterService(characters,
            new RejectingMasterDataProvider(ErrorCode.CharacterArmorTypeMisMatch),
            NullLogger<CreateCharacterService>.Instance);

        var result = await service.CreateAsync(1, 1, new CreateCharacterInfo
        {
            Nickname = "Hero",
            BodyType = (byte)CharacterBodyType.Female,
            ClassCode = (byte)CharacterClassCode.Archer,
            Armor = -1,
        });

        Assert.Equal(ErrorCode.CharacterArmorTypeMisMatch, result);
        Assert.False(characters.WasCalled);
    }

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void PasswordLengthIsEightToSixtyFour(int length, bool valid)
    {
        var request = new PkCreateAccountReq { Email = "valid@example.com", Password = new string('p', length) };

        Assert.Equal(valid, IsValid(request));
        Assert.Equal(valid, IsValid(new PkLoginRequest
        {
            Email = request.Email,
            Password = request.Password,
            ClientVersion = ClientBuild.Version,
        }));
    }

    [Fact]
    public void CharacterNicknameIsLimitedToEightCharacters()
    {
        Assert.False(IsValid(new PkDeleteCharacterReq { AccountId = 1, AuthToken = "t", WorldId = 1, NickName = "123456789" }));
        Assert.False(IsValid(new PkEnterFieldReq { AccountId = 1, AuthToken = "t", WorldId = 1, NickName = "123456789" }));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void OpsItemGrantQuantityIsOneToOneHundred(int quantity, bool valid)
        => Assert.Equal(valid, IsValid(new OpsItemGrantRequest { Quantity = quantity }));

    private static bool IsValid(object value)
        => Validator.TryValidateObject(value, new ValidationContext(value), [], true);

    private sealed class RejectingMasterDataProvider(ErrorCode lookError) : IMasterDataProvider
    {
        public MasterWorldData GetWorldInfo(int worldId) => throw new NotSupportedException();

        public bool TryGetWorldInfo(int worldId, out MasterWorldData world)
        {
            world = null!;
            return true;
        }

        public IReadOnlyCollection<MasterWorldData> GetWorlds() => throw new NotSupportedException();
        public MasterCharacterInfo GetCharacterData(int code) => throw new NotSupportedException();
        public ErrorCode ValidateCharacterLook(CreateCharacterInfo character) => lookError;

        public bool TryGetCharacterCreationDefaults(out CharacterCreationDefaults defaults)
        {
            defaults = null!;
            return false;
        }
    }

    private sealed class CharacterInfoClientThatMustNotBeCalled : ICharacterInfoClient
    {
        public bool WasCalled { get; private set; }

        public Task<CharacterServiceResponse<CharacterListData>> ListAsync(
            int worldId, long accountId, CancellationToken token = default)
            => Unexpected<CharacterListData>();

        public Task<CharacterServiceResponse<CharacterDefaultsData>> DefaultsAsync(
            int worldId, CancellationToken token = default)
            => Unexpected<CharacterDefaultsData>();

        public Task<CharacterServiceResponse<long>> CreateAsync(
            int worldId, long accountId, CreateCharacterInfo info, string requestId, CancellationToken token = default)
            => Unexpected<long>();

        public Task<CharacterServiceResponse<object>> DeleteAsync(
            int worldId, long accountId, long characterId, string nickName, string requestId, CancellationToken token = default)
            => Unexpected<object>();

        public Task<CharacterServiceResponse<CharacterEntryData>> EntryAsync(
            int worldId, long accountId, string nickName, CancellationToken token = default)
            => Unexpected<CharacterEntryData>();

        private Task<CharacterServiceResponse<T>> Unexpected<T>()
        {
            WasCalled = true;
            throw new InvalidOperationException("CharacterInfo must not be called for invalid input.");
        }
    }
}

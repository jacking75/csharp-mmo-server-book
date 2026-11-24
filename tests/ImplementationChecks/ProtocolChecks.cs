using FieldServer;
using MemoryPack;
using SharedProtocol;

/// <summary>공개·내부 패킷이 헤더와 MemoryPack 직렬화를 거쳐 그대로 되돌아오는지 본다.</summary>
internal static class ProtocolChecks
{
    public static void VerifySharedProtocol()
    {
        VerifyLoginRequestContract();
        VerifyFieldEnterResponseContract();
        VerifyChangeEquipmentRequestContract();
        VerifyAppearanceChangedContract();
    }

    public static void VerifyFieldRuntimeContracts()
    {
        var leave = MemoryPackSerializer.Serialize(new LeaveFieldRequest());
        PacketHeader.Write(leave, PacketId.LeaveFieldRequest);
        if (PacketHeader.ReadId(leave) != (ushort)PacketId.LeaveFieldRequest)
        {
            throw new InvalidOperationException("정상 퇴장 패킷 계약 검증에 실패했다.");
        }

        var ping = MemoryPackSerializer.Serialize(new LinkPing { Sequence = 9 });
        PacketHeader.Write(ping, PacketId.MoveInput);
        PacketHeader.WriteId(ping, (ushort)InternalFieldPacketId.LinkPing);
        var restoredPing = MemoryPackSerializer.Deserialize<LinkPing>(ping);
        if (PacketHeader.ReadId(ping) != (ushort)InternalFieldPacketId.LinkPing || restoredPing?.Sequence != 9)
        {
            throw new InvalidOperationException("내부 링크 ping 계약 검증에 실패했다.");
        }
    }

    private static void VerifyLoginRequestContract()
    {
        var request = new LoginRequest
        {
            AccountId = 101,
            EnterFieldToken = "token",
        };
        var data = MemoryPackSerializer.Serialize(request);
        PacketHeader.Write(data, PacketId.LoginRequest);

        if (PacketHeader.ReadId(data) != (ushort)PacketId.LoginRequest)
        {
            throw new InvalidOperationException("공개 패킷 ID 헤더 검증에 실패했다.");
        }

        var restoredRequest = MemoryPackSerializer.Deserialize<LoginRequest>(data);
        if (restoredRequest is null
            || restoredRequest.AccountId != request.AccountId
            || restoredRequest.EnterFieldToken != request.EnterFieldToken)
        {
            throw new InvalidOperationException("로그인 요청 직렬화 계약 검증에 실패했다.");
        }
    }

    private static void VerifyFieldEnterResponseContract()
    {
        var fieldResponse = new FieldEnterResponse
        {
            Result = 0,
            CharacterId = 202,
            WorldId = 1,
            ChannelId = 2,
            MapId = 3,
            SpawnX = 12.5f,
            SpawnY = 24.5f,
        };
        var responseData = MemoryPackSerializer.Serialize(fieldResponse);
        PacketHeader.Write(responseData, PacketId.FieldEnterResponse);

        var restoredResponse = MemoryPackSerializer.Deserialize<FieldEnterResponse>(responseData);
        if (restoredResponse is null
            || restoredResponse.CharacterId != fieldResponse.CharacterId
            || restoredResponse.WorldId != fieldResponse.WorldId
            || restoredResponse.ChannelId != fieldResponse.ChannelId
            || restoredResponse.MapId != fieldResponse.MapId
            || restoredResponse.SpawnX != fieldResponse.SpawnX
            || restoredResponse.SpawnY != fieldResponse.SpawnY)
        {
            throw new InvalidOperationException("필드 입장 응답 직렬화 계약 검증에 실패했다.");
        }
    }

    private static void VerifyChangeEquipmentRequestContract()
    {
        var equipmentRequest = new ChangeEquipmentRequest
        {
            CommandId = Guid.NewGuid().ToString("N"),
            Slot = (byte)EquipmentSlotCode.Weapon,
            CharacterItemId = 301,
            ExpectedVersion = 7,
        };
        var equipmentRequestData = MemoryPackSerializer.Serialize(equipmentRequest);
        PacketHeader.Write(equipmentRequestData, PacketId.ChangeEquipmentRequest);

        var restoredEquipmentRequest = MemoryPackSerializer.Deserialize<ChangeEquipmentRequest>(equipmentRequestData);
        if (PacketHeader.ReadId(equipmentRequestData) != (ushort)PacketId.ChangeEquipmentRequest
            || restoredEquipmentRequest?.CommandId != equipmentRequest.CommandId
            || restoredEquipmentRequest.Slot != equipmentRequest.Slot
            || restoredEquipmentRequest.CharacterItemId != equipmentRequest.CharacterItemId
            || restoredEquipmentRequest.ExpectedVersion != equipmentRequest.ExpectedVersion)
        {
            throw new InvalidOperationException("장비 변경 요청 직렬화 계약 검증에 실패했다.");
        }
    }

    private static void VerifyAppearanceChangedContract()
    {
        var appearanceChanged = new AppearanceChanged
        {
            CharacterId = 202,
            Appearance = new PlayerAppearance
            {
                BodyType = (byte)CharacterBodyType.Female,
                ClassCode = (byte)CharacterClassCode.Archer,
                Hat = 1,
                Top = 2,
                Bottom = 3,
                Shield = 1,
                Weapon = 3,
                Version = 7,
            },
        };
        var appearanceData = MemoryPackSerializer.Serialize(appearanceChanged);
        PacketHeader.Write(appearanceData, PacketId.AppearanceChanged);

        var restoredAppearance = MemoryPackSerializer.Deserialize<AppearanceChanged>(appearanceData);
        if (PacketHeader.ReadId(appearanceData) != (ushort)PacketId.AppearanceChanged
            || restoredAppearance?.CharacterId != appearanceChanged.CharacterId
            || restoredAppearance.Appearance.BodyType != appearanceChanged.Appearance.BodyType
            || restoredAppearance.Appearance.ClassCode != appearanceChanged.Appearance.ClassCode
            || restoredAppearance.Appearance.Weapon != appearanceChanged.Appearance.Weapon
            || restoredAppearance.Appearance.Version != appearanceChanged.Appearance.Version)
        {
            throw new InvalidOperationException("장비 외형 전파 직렬화 계약 검증에 실패했다.");
        }
    }
}

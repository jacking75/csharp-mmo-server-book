namespace SharedProtocol;

public enum PacketId : ushort
{
    LoginRequest = 1002,
    LoginResponse = 1003,
    ForceClose = 1005,
    FieldEnterResponse = 1101,
    LeaveFieldRequest = 1102,
    LeaveFieldResponse = 1103,
    MoveInput = 1201,
    WorldSnapshot = 1202,
    MapChanged = 1203,
    EquipmentInventoryRequest = 1301,
    EquipmentInventoryResponse = 1302,
    ChangeEquipmentRequest = 1303,
    ChangeEquipmentResponse = 1304,
    AppearanceChanged = 1305,
    AttackNpcRequest = 1401,
    SkillListRequest = 1402,
    SkillListResponse = 1403,
    UseSkillRequest = 1404,
    SkillUsed = 1405,
}

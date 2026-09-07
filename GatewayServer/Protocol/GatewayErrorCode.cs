namespace GatewayServer.Protocol;

public enum GatewayErrorCode : short
{
    None = 0,
    InvalidEnterFieldToken = 1001,
    AlreadyLoggedIn = 1002,
    ServerFull = 1003,
    DuplicateSession = 1004,
    TokenLookupFailed = 1005,
    AccountAlreadyConnected = 1006,
    WorldMismatch = 1007,
    FieldUnavailable = 1101,
    FieldEntryRejected = 1102,
    FieldEntryTimeout = 1103,
    FieldLeaseLost = 1104,
}

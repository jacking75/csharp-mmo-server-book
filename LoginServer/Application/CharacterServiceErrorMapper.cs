using LoginServer.Domain;
using SharedProtocol;

namespace LoginServer.Application;

internal static class CharacterServiceErrorMapper
{
    public static ErrorCode ToLoginError(int result, int characterErrorCode = 0) => result switch
    {
        0 => ErrorCode.None,
        (int)CharacterServiceResult.NotFound => ErrorCode.CharacterNotExist,
        (int)CharacterServiceResult.Busy or (int)CharacterServiceResult.VersionConflict => ErrorCode.CharacterBusy,
        (int)CharacterServiceResult.InvalidRequest when characterErrorCode == 29 => ErrorCode.InvalidRequestId,
        (int)CharacterServiceResult.RequestConflict => ErrorCode.InvalidRequestId,
        _ => ErrorCode.CharacterServiceUnavailable,
    };
}

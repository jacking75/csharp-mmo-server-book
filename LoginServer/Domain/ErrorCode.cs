namespace LoginServer.Domain;

// API 응답의 결과 코드. None(0)은 성공, 그 외는 오류.
public enum ErrorCode
{
    None = 0,

    // 인증 / 토큰
    AuthTokenNotFound,
    AuthTokenMismatch,
    AuthTokenFailWrongKeyword,
    AuthTokenFailSetNx,
    DuplicatedLogin,

    // 계정 / 로그인
    CreateAccountFailException,
    LoginFailUserNotExist,
    LoginFailPwNotMatch,
    LoginFailException,
    LoginFailSetAuthToken,

    // 캐릭터
    AccountIdMismatch,
    CharacterNotExist,
    InvalidCharacterInfo,
    GetCharacterInfoFail,
    CreateCharacterFailException,
    CreateCharacterRollbackFail,
    DeleteCharacterFail,

    // 캐릭터 외형 검증
    CharacterArmorTypeMisMatch,
    CharacterHelmetTypeMisMatch,
    CharacterHairCodeMisMatch,
    CharacterCloakCodeMisMatch,
    CharacterDressCodeMisMatch,
    CharacterPantsCodeMisMatch,
    CharacterMustacheCodeMisMatch,

    InvalidWorld = 25,
    CharacterCreationDefaultsUnavailable = 26,
    CharacterServiceUnavailable = 27,
    CharacterBusy = 28,
    InvalidRequestId = 29,
    CreateAccountFailNonAsciiPassword = 30,
}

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
    // 30은 폐기됐다. 비ASCII 비밀번호 거절은 예전 해시(ASCII 인코딩)의 임시 방어였고,
    // S01에서 UTF-8 PBKDF2로 바꾸면서 필요가 없어졌다. 번호는 재사용하지 않는다.
    CreateAccountFailNonAsciiPassword = 30,

    /// <summary>로그인 실패가 반복돼 잠긴 계정이다(S03).</summary>
    LoginFailLocked = 31,

    /// <summary>서버 점검 중이다. 화이트리스트에 없는 계정은 로그인도 입장도 할 수 없다(O05).</summary>
    ServerMaintenance = 32,

    /// <summary>제재(계정 정지) 중인 계정이다(O05).</summary>
    AccountSanctioned = 33,
}

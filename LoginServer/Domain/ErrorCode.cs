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

    /// <summary>로그인 실패가 반복돼 잠긴 계정이다.</summary>
    LoginFailLocked = 31,

    /// <summary>서버 점검 중이다. 화이트리스트에 없는 계정은 로그인도 입장도 할 수 없다.</summary>
    ServerMaintenance = 32,

    /// <summary>제재(계정 정지) 중인 계정이다.</summary>
    AccountSanctioned = 33,

    /// <summary>열려 있지 않은 채널로 들어가려 했다.</summary>
    InvalidChannel = 34,

    // 아래 둘은 클라이언트가 알아보고 다르게 행동해야 하는 코드라 숫자를 SharedProtocol 이 갖는다.
    // 여기서 그 상수를 그대로 쓰므로 두 곳의 값이 갈라질 수 없다.

    /// <summary>클라이언트가 너무 낮은 버전이다. 업데이트해야 들어올 수 있다.</summary>
    ClientUpdateRequired = SharedProtocol.LoginApiErrorCode.ClientUpdateRequired,

    /// <summary>월드가 정원을 넘겨 대기열에 들어갔다. 오류가 아니라 "기다리는 중"이다.</summary>
    LoginQueued = SharedProtocol.LoginApiErrorCode.LoginQueued,

    QueueStreamBusy = SharedProtocol.LoginApiErrorCode.QueueStreamBusy,

    /// <summary>로그아웃 처리(Redis 삭제)에 실패했다. 토큰이 아직 살아 있으니 다시 시도해야 한다.</summary>
    LogoutFailException = 38,
}

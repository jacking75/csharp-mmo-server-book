# LoginServer HTTP API (클라이언트 연동 문서)

로그인 서버와 클라이언트가 주고받는 HTTP 요청/응답 규격. 클라이언트 구현 시 이 문서를 기준으로 한다.

> 이 문서의 요청/응답 형식은 실제 서버를 기동해 응답을 관찰하여 검증한 값이다.
> DB 스키마는 [`db-schema.md`](db-schema.md) 참고.

---

## 1. 공통 규칙

| 항목 | 값 |
| --- | --- |
| Base URL | `http://<host>:25211` (개발 기본값, `appsettings.json`의 `ServerAddress`) |
| 메서드 | 게임 API는 모두 **POST**, 운영자 API(`/ops/*`)는 [7절](#7-운영자-api-ops)에 따로 적는다 |
| 요청 Content-Type | `application/json` |
| 응답 Content-Type | `application/json; charset=utf-8` |
| 필드 케이싱 | **요청·응답 모두 camelCase** (예: `accountId`, `authToken`, `result`) |

- 요청 필드명은 **대소문자를 구분하지 않는다**(서버가 case-insensitive로 처리). 표준 camelCase로 보내면 된다.
- 응답 필드명은 camelCase로 내려온다.

### 성공/실패 판정 — 중요

- **업무 로직의 성공/실패는 HTTP 상태코드가 아니라 응답 본문의 `result`(정수)로 판단한다.**
- `result == 0` 이면 성공, 그 외 값은 오류 코드(→ [5. ErrorCode 표](#5-errorcode-표)).
- 로그인 실패·캐릭터 없음 같은 **업무 오류도 HTTP 200**으로 내려오며, 본문 `result`에 오류 코드가 담긴다.
- 모든 응답에는 `result` 필드가 포함된다.
- 예외: `/ops/*`의 인증 실패는 401 빈 본문이다([7절](#7-운영자-api-ops)).

---

## 2. 응답 형태 3가지

클라이언트는 아래 세 가지 응답을 구분해 처리해야 한다.

**(A) 정상 처리 / 업무 오류 — HTTP 200**
```json
{ "result": 0, "accountId": 1001, "authToken": "abf3...x9" }
```

**(B) 인증 실패 (미들웨어가 컨트롤러 도달 전 차단) — HTTP 200**
```json
{ "result": 1 }
```

**(C) 입력 검증 실패 (필수값 누락, 형식 오류 등) — HTTP 400**
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": { "Email": ["E-mail is not valid"] },
  "traceId": "00-...-00"
}
```
> (C)는 표준 ASP.NET Core ValidationProblemDetails 형식이며 `result` 필드가 없다. **HTTP 400으로 구분**한다.
> `errors`의 키는 서버 모델 속성명(PascalCase)으로 내려오므로, 클라이언트는 키 파싱보다 상태코드(400)로 판단하는 것을 권장.

---

## 3. 인증 흐름

1. `POST /CreateAccount` — 계정 생성 *(인증 불필요)*
2. `POST /Login` — 로그인 → 응답으로 `accountId`, `authToken` 수신 *(인증 불필요)*
3. 이후 모든 API는 요청 본문에 `accountId`, `authToken`을 포함 *(인증 필요)*. `accountId`는 토큰과 짝지어 확인하는 **인증 재료**이고, 서버의 업무 처리는 인증 뒤의 계정 정보만 쓴다.
4. 서버는 Redis에 저장된 토큰과 대조 검증한다. 같은 토큰의 **동시 요청은 1건씩만** 처리하며(중복 요청 락), 처리 후 해제한다. 같은 이름의 JSON 키를 두 번 보내면 `result: 3`으로 거절한다.

| 엔드포인트 | 인증 | 설명 |
| --- | :---: | --- |
| `POST /CreateAccount` | ✗ | 계정 생성 |
| `POST /Login` | ✗ | 로그인 · 토큰 발급 |
| `POST /WorldList` | ✓ | 월드 목록 |
| `POST /CharacterList` | ✓ | 캐릭터 목록 |
| `POST /CharacterCreationDefaults` | ✓ | 캐릭터 생성 기본값 |
| `POST /CreateCharacter` | ✓ | 캐릭터 생성 |
| `POST /DeleteCharacter` | ✓ | 캐릭터 삭제 |
| `POST /EnterField` | ✓ | 필드 입장 토큰 발급 |
| `POST /EnterFieldQueue` | ✓ | SSE 대기 순번 push와 입장 토큰 발급 |
| `POST /Logout` | ✓ | 로그인 토큰 즉시 무효화 |

운영자 API는 `/ops/*`이며 `X-Ops-Key` 헤더(공용 키면 `X-Ops-Actor`도)를 요구한다. 경로 14개의 메서드·필드는 [7절](#7-운영자-api-ops)에 있다. 아이템 복구 요청의 `requestId`는 호환성을 위해 받지만 지급 영수증 ID는 `worldId`와 손실 `eventId`에서 서버가 결정하므로 입력값을 무시한다.

> 같은 `authToken`으로 동시에 두 요청을 보내면 뒤 요청은 `result: 4`(AuthTokenFailSetNx)로 거절될 수 있다. 요청은 순차로 보낼 것.

---

## 4. 엔드포인트

`int64`는 64비트 정수.

### 4.1 `POST /CreateAccount` — 계정 생성 *(인증 ✗)*

**요청**

| 필드 | 타입 | 필수 | 제약 |
| --- | --- | :---: | --- |
| `email` | string | ✓ | 1~50자, 이메일 형식 |
| `password` | string | ✓ | 8~64자 |

```json
{ "email": "user@example.com", "password": "pass1234" }
```

**응답**

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `result` | int | 0=성공 |

```json
{ "result": 0 }
```

---

### 4.2 `POST /Login` — 로그인 *(인증 ✗)*

**요청**

| 필드 | 타입 | 필수 | 제약 |
| --- | --- | :---: | --- |
| `email` | string | ✓ | 1~50자, 이메일 형식 |
| `password` | string | ✓ | 8~64자 |
| `clientVersion` | string | 사실상 ✓ | 최대 20자. `ClientAccess:MinimumClientVersion` 이상이어야 한다. 최소 버전이 설정되어 있으면 보내지 않은 요청은 거절된다 |

```json
{ "email": "user@example.com", "password": "pass1234", "clientVersion": "1.3.1" }
```

**응답**

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `result` | int | 0=성공 |
| `accountId` | int64 | 계정 ID |
| `authToken` | string | 인증 토큰 (이후 요청에 사용) |
| `clientUpdateUrl` | string | `result`가 35(`ClientUpdateRequired`)일 때만 채워지는 업데이트 주소 |

```json
{ "result": 0, "accountId": 1001, "authToken": "abf3kd9...x9", "clientUpdateUrl": "" }
```

주요 오류: `8` 비밀번호 불일치(없는 이메일도 같은 코드와 같은 계산 비용으로 답한다 - `7`은 더는 내려가지 않는다) · `31` 반복 실패로 잠긴 계정 · `32` 서버 점검 · `33` 제재 중 · `35` 클라이언트 업데이트 필요.

---

### 4.3 `POST /WorldList` — 월드 목록 *(인증 ✓)*

**요청**

| 필드 | 타입 | 필수 |
| --- | --- | :---: |
| `accountId` | int64 | ✓ |
| `authToken` | string | ✓ |

```json
{ "accountId": 1001, "authToken": "abf3kd9...x9" }
```

**응답**

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `worldList` | object[] | 월드 배열 |
| `worldList[].id` | int | 월드 ID |
| `worldList[].name` | string | 월드 이름 |
| `worldList[].channels` | int[] | 고를 수 있는 채널 번호. 비어 있으면 그 월드의 Field가 하나도 떠 있지 않다 |
| `result` | int | 0=성공 |

```json
{ "worldList": [ { "name": "World1", "id": 1, "channels": [1, 2] }, { "name": "World2", "id": 2, "channels": [] } ], "result": 0 }
```

---

### 4.4 `POST /CharacterList` — 캐릭터 목록 *(인증 ✓)*

**요청**

| 필드 | 타입 | 필수 |
| --- | --- | :---: |
| `accountId` | int64 | ✓ |
| `authToken` | string | ✓ |
| `worldId` | int | ✓ |

```json
{ "accountId": 1001, "authToken": "abf3kd9...x9", "worldId": 1 }
```

**응답**

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `characterInfoList` | object[] | 캐릭터 기본 정보 |
| `characterInfoList[].characterId` | int64 | 캐릭터 ID |
| `characterInfoList[].level` | int | 레벨 |
| `characterInfoList[].nickName` | string | 닉네임 |
| `characterInfoList[].bodyType` | byte | 체형 코드, 0=남성·1=여성 |
| `characterInfoList[].classCode` | byte | 직업 코드, 0=전사·1=마법사·2=궁수 |
| `characterLookList` | object[] | 캐릭터 외형 |
| `characterLookList[].characterId` | int64 | 캐릭터 ID |
| `characterLookList[].eye` | int | 눈 |
| `characterLookList[].hairStyle` | int | 헤어스타일 |
| `characterLookList[].mustache` | int | 수염 |
| `characterLookList[].cloak` | int | 망토 |
| `characterLookList[].pants` | int | 바지 |
| `characterLookList[].dress` | int | 드레스 |
| `characterLookList[].armor` | int | 갑옷 |
| `characterLookList[].helmet` | int | 투구 |
| `result` | int | 0=성공 |

```json
{
  "characterInfoList": [
    { "characterId": 5001, "level": 1, "nickName": "hero", "bodyType": 1, "classCode": 2 }
  ],
  "characterLookList": [
    { "characterId": 5001, "eye": 1, "hairStyle": 3, "mustache": 7,
      "cloak": 4, "pants": 6, "dress": 5, "armor": 1, "helmet": 2 }
  ],
  "result": 0
}
```

---

### 4.5 `POST /CharacterCreationDefaults` — 캐릭터 생성 기본값 *(인증 ✓)*

**요청**

| 필드 | 타입 | 필수 |
| --- | --- | :---: |
| `accountId` | int64 | ✓ |
| `authToken` | string | ✓ |

**응답**

`defaults`에는 고를 수 있는 헤어스타일 목록 `hairStyles[]`(`code`, `name`, `imageNumber`)와 `bodyType`, `classCode`와 `eye`, `hairStyle`, `mustache`, `cloak`, `pants`, `dress`, `armor`, `helmet` 기본값이 들어간다. 클라이언트는 이 외형 코드를 변경하지 않고 캐릭터 생성 요청에 다시 보내며, 체형과 직업만 허용 코드 안에서 선택한다.

```json
{
  "defaults": {
    "hairStyles": [ { "code": 1003, "name": "...", "imageNumber": 3 } ],
    "bodyType": 0, "classCode": 0, "eye": 0, "hairStyle": 1003,
    "mustache": 1007, "cloak": 1004, "pants": 1006, "dress": 1005,
    "armor": 1001, "helmet": 1002
  },
  "result": 0
}
```

---

### 4.6 `POST /CreateCharacter` — 캐릭터 생성 *(인증 ✓)*

**요청**

| 필드 | 타입 | 필수 | 제약 |
| --- | --- | :---: | --- |
| `accountId` | int64 | ✓ | |
| `authToken` | string | ✓ | |
| `worldId` | int | ✓ | 1 이상. 실제 존재 여부는 서버가 검증한다(`25` InvalidWorld) |
| `createCharacterInfo` | object | ✓ | 아래 |

`createCharacterInfo`

| 필드 | 타입 | 필수 | 제약 |
| --- | --- | :---: | --- |
| `nickname` | string | ✓ | 1~8자 |
| `bodyType` | byte | ✓ | 0=남성, 1=여성 |
| `classCode` | byte | ✓ | 0=전사, 1=마법사, 2=궁수 |
| `eye` | int | | 외형 코드 |
| `hairStyle` | int | | 외형 코드 |
| `mustache` | int | | 외형 코드 |
| `cloak` | int | | 외형 코드 |
| `pants` | int | | 외형 코드 |
| `dress` | int | | 외형 코드 |
| `armor` | int | | 외형 코드 |
| `helmet` | int | | 외형 코드 |

```json
{
  "accountId": 1001,
  "authToken": "abf3kd9...x9",
  "worldId": 1,
  "createCharacterInfo": {
    "nickname": "hero", "bodyType": 1, "classCode": 2,
    "eye": 0, "hairStyle": 1003, "mustache": 1007,
    "cloak": 1004, "pants": 1006, "dress": 1005, "armor": 1001, "helmet": 1002
  }
}
```

**응답** — `{ "result": 0 }`

주요 오류: `18~24` 외형 코드 타입 불일치(부위별).

---

### 4.7 `POST /DeleteCharacter` — 캐릭터 삭제 *(인증 ✓)*

행을 지우지 않고 삭제 상태로 표시(소프트 삭제)한다.

**요청**

| 필드 | 타입 | 필수 |
| --- | --- | :---: |
| `accountId` | int64 | ✓ |
| `authToken` | string | ✓ |
| `nickName` | string | ✓ |
| `worldId` | int | ✓ |

```json
{ "accountId": 1001, "authToken": "abf3kd9...x9", "nickName": "hero", "worldId": 1 }
```

**응답** — `{ "result": 0 }`

주요 오류: `11` 소유 계정 불일치.

---

### 4.8 `POST /EnterField` — 필드 입장 *(인증 ✓)*

필드 서버 입장에 필요한 토큰과 게이트웨이 주소를 발급한다.

**요청**

| 필드 | 타입 | 필수 |
| --- | --- | :---: |
| `accountId` | int64 | ✓ |
| `authToken` | string | ✓ |
| `worldId` | int | ✓ |
| `nickName` | string | ✓ |
| `channelId` | int | | 들어갈 채널. 0이거나 생략하면 서버가 고른다 |

```json
{ "accountId": 1001, "authToken": "abf3kd9...x9", "worldId": 1, "nickName": "hero", "channelId": 0 }
```

**응답**

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `result` | int | 0=성공 |
| `enterFieldToken` | string | 필드 입장용 토큰 |
| `worldAddressIp` | string | 게이트웨이 IP |
| `worldAddressPort` | string | 게이트웨이 포트 |
| `channelId` | int | 실제로 배정된 채널 |
| `queuePosition` | int | `result`가 36(`LoginQueued`)일 때만 의미가 있는 대기 순번 |

```json
{ "result": 0, "enterFieldToken": "9kd2a1...", "worldAddressIp": "10.0.0.5", "worldAddressPort": "25215", "channelId": 1, "queuePosition": 0 }
```

월드가 정원(`ClientAccess:WorldCapacity`, 0이면 제한 없음)을 넘으면 `36`(대기 중)과 순번이 내려오며, 클라이언트는 잠시 뒤 같은 요청을 다시 보낸다(순번은 유지된다). 주요 오류: `5` 이미 입장 상태(중복) · `12` 캐릭터 없음 · `13` 캐릭터 정보 불일치 · `34` 열려 있지 않은 채널.

### 4.9 `POST /EnterFieldQueue` — 필드 입장 대기열 *(인증 ✓)*

요청 본문은 `/EnterField`와 같다. 응답은 `text/event-stream`(SSE)이다. 자리가 날 때까지 순번이 바뀔 때와 15초마다 `result: 36`과 `queuePosition`을 보내고, 자리가 나면 `/EnterField`와 같은 형태의 응답을 한 번 보내고 끝난다. 최대 10분 뒤 연결을 닫으며, 다시 열면 순번을 이어받는다. 계정당 스트림은 하나이고 이미 열려 있으면 `37`(`QueueStreamBusy`)이다.

---

### 4.10 `POST /Logout` - 로그아웃 *(인증 ✓)*

로그인 토큰을 즉시 무효로 만든다(Redis의 `login:{계정}`과 `login-generation:{계정}`을 지운다). 이후 같은 토큰의 요청은 `2`(`AuthTokenMismatch`)다.
이미 입장 티켓으로 접속한 세션은 끊지 않는다. 토큰 수명은 설정 `Login:TokenLifetimeMinutes`(기본 1440, 허용 5~10080)이다.

**요청** - `{ "accountId": 1001, "authToken": "abf3kd9...x9" }`

**응답** - `{ "result": 0 }`

주요 오류: `38` 로그아웃 처리 실패(Redis). 토큰이 아직 살아 있으니 다시 시도한다.

---

## 5. ErrorCode 표

응답 `result` 값. `0`은 성공, 그 외는 오류. (정수 그대로 내려옴)

| 값 | 이름 | 의미 |
| ---: | --- | --- |
| 0 | None | 성공 |
| 1 | AuthTokenNotFound | 요청 본문이 비어 인증 정보 없음 |
| 2 | AuthTokenMismatch | 저장된 토큰과 불일치 |
| 3 | AuthTokenFailWrongKeyword | 본문에 `accountId`/`authToken` 키 없음·형식 오류 |
| 4 | AuthTokenFailSetNx | 같은 토큰의 요청이 이미 처리 중(중복) |
| 5 | DuplicatedLogin | 이미 필드 입장 상태(중복 로그인) |
| 6 | CreateAccountFailException | 계정 생성 실패(서버 예외) |
| 7 | LoginFailUserNotExist | 폐기된 코드. 계정 존재 여부가 드러나지 않도록 없는 이메일도 8을 돌려준다. 번호만 남기고 재사용하지 않는다 |
| 8 | LoginFailPwNotMatch | 로그인: 비밀번호 불일치 |
| 9 | LoginFailException | 로그인: 서버 예외 |
| 10 | LoginFailSetAuthToken | 로그인: 토큰 저장 실패(Redis) |
| 11 | AccountIdMismatch | 캐릭터 소유 계정 불일치 |
| 12 | CharacterNotExist | 캐릭터 없음 |
| 13 | InvalidCharacterInfo | 캐릭터 정보 불일치 |
| 14 | GetCharacterInfoFail | 캐릭터 조회 실패 |
| 15 | CreateCharacterFailException | 캐릭터 생성 실패(예외) |
| 16 | CreateCharacterRollbackFail | 캐릭터 생성 롤백 실패 |
| 17 | DeleteCharacterFail | 캐릭터 삭제 실패 |
| 18 | CharacterArmorTypeMisMatch | 갑옷 코드 타입 불일치 |
| 19 | CharacterHelmetTypeMisMatch | 투구 코드 타입 불일치 |
| 20 | CharacterHairCodeMisMatch | 헤어 코드 불일치 |
| 21 | CharacterCloakCodeMisMatch | 망토 코드 불일치 |
| 22 | CharacterDressCodeMisMatch | 드레스 코드 불일치 |
| 23 | CharacterPantsCodeMisMatch | 바지 코드 불일치 |
| 24 | CharacterMustacheCodeMisMatch | 수염 코드 불일치 |
| 25 | InvalidWorld | 존재하지 않는 월드 |
| 26 | CharacterCreationDefaultsUnavailable | 캐릭터 생성 기본값을 가져오지 못함 |
| 27 | CharacterServiceUnavailable | 캐릭터 서비스(CharacterInfoServer/DBWorker) 사용 불가 |
| 28 | CharacterBusy | 같은 캐릭터에 대한 다른 작업이 진행 중 |
| 29 | InvalidRequestId | 요청 ID 형식 오류 |
| 30 | CreateAccountFailNonAsciiPassword | 폐기된 코드. 번호만 남기고 재사용하지 않는다 |
| 31 | LoginFailLocked | 로그인 실패가 반복되어 잠긴 계정 |
| 32 | ServerMaintenance | 서버 점검 중(화이트리스트 계정 제외) |
| 33 | AccountSanctioned | 제재(정지) 중인 계정 |
| 34 | InvalidChannel | 열려 있지 않은 채널 |
| 35 | ClientUpdateRequired | 클라이언트 버전이 최소 버전보다 낮음 |
| 36 | LoginQueued | 월드 정원 초과로 대기 중. 오류가 아니라 대기 상태 |
| 37 | QueueStreamBusy | 이 계정의 대기열 스트림이 이미 열려 있음 |
| 38 | LogoutFailException | 로그아웃 처리(Redis 삭제) 실패 |

> 값은 서버 `LoginServer.Domain.ErrorCode` enum의 값이다(0~29는 정의 순서, 이후는 명시한 번호, 35~37은 `SharedProtocol/LoginApiErrorCode.cs`와 공유). enum에 항목이 추가/재배치되면 정수값이 바뀔 수 있으니, 서버와 클라이언트가 **동일한 코드 정의를 공유**하도록 관리할 것.

---

## 6. 직렬화 / 타입 주의사항

- **요청·응답 모두 camelCase**로 통일. 요청 필드명은 대소문자를 구분하지 않으므로 camelCase로 보내면 된다.
- **enum(`result`)은 문자열이 아니라 정수**로 직렬화된다.
- `accountId`, `characterId`는 **64비트 정수(int64)**. JavaScript 등 `Number`가 53비트 정밀도인 환경에서는 큰 값이 깨질 수 있으니 필요 시 문자열/BigInt 처리.
- 빈 값은 `null`로 내려온다 (예: 로그인 실패 시 `"authToken": null`).
- 업무 오류는 HTTP 200 + `result`, 입력 검증 오류만 HTTP 400 + ValidationProblemDetails.

---

## 7. 운영자 API (`/ops/*`)

사내 도구용이다. 게임 클라이언트가 쓰는 위 API와 규칙이 다르다.

- 모든 요청에 `X-Ops-Key`(운영 키)가 필요하다. 공용 키(`Ops:ApiKey`)로 부르면 `X-Ops-Actor`(작업자 이름, 64자 이하)도 필요하고 이름은 자기 신고다. 사람별 키(`Ops:ActorKeys:{이름}`)로 부르면 행위자는 키 주인으로 고정되고 `X-Ops-Actor`는 무시된다.
- **인증 실패는 HTTP 200 + `result`가 아니라 401 빈 본문이다.** 키가 틀렸거나, 공용 키인데 `X-Ops-Actor`가 없거나 64자를 넘거나, 서버에 키가 하나도 설정되지 않은 경우가 모두 같다. 인증 실패와 조회, 검증 거절도 `OpsAuditLog`에 줄이 남는다(인증 실패의 행위자는 `(unauthenticated)`).
- POST는 JSON 본문, GET은 쿼리 문자열로 받는다. 응답 `result`는 5절의 `ErrorCode`가 아니라 아래 `OpsResult`다.
- 요청의 `reason`은 256자 이하이고 감사 기록에 남는다.

| 값 | 이름 | 의미 |
| ---: | --- | --- |
| 0 | Ok | 성공 |
| 1 | InvalidRequest | 요청 값 오류 |
| 2 | NotFound | 대상 없음 |
| 3 | Unavailable | 대상 서비스 사용 불가 |
| 4 | Busy | 지금은 할 수 없음(접속 중인 캐릭터의 계정 이관 등) |
| 5 | Unauthorized | 감사 로그에만 쓰는 값(응답은 401) |
| 6 | AuditFailed | 명령은 실행됐으나 감사 기록을 쓰지 못함. 같은 명령을 다시 보내지 말고 서버 로그로 확인한다 |

| 메서드 · 경로 | 요청 | 응답 |
| --- | --- | --- |
| `GET /ops/maintenance` | 없음 | `enabled`, `message`, `allowedAccountIds` |
| `POST /ops/maintenance` | `enabled`, `message`, `allowedAccountIds`(점검 중에도 들어갈 계정), `reason` | `result` |
| `POST /ops/notice` | `worldId`(0이면 전 월드), `message` | `result` |
| `POST /ops/kick` | `accountId`, `reason` | `result` |
| `POST /ops/ban` | `accountId`, `minutes`(**필수**. 0이면 무기한, 빠뜨리면 `InvalidRequest`), `reason` | `result` |
| `POST /ops/unban` | `accountId`, `reason` | `result` |
| `POST /ops/teleport` | `worldId`, `characterId`, `mapId`, `x`, `y`, `reason` | `result` |
| `POST /ops/item` | `worldId`, `characterId`, `itemCode`, `quantity`(1~100), `requestId`(32자리 GUID N 형식, 중복 지급 방지), `reason` | `result` |
| `GET /ops/character?worldId=&characterId=` | 쿼리 | `result`, `characterId`, `accountId`, `nickname`, `level`, `exp`, `gold`, `mapId`, `positionX`, `positionY`, `hp`, `online`, `itemCount` |
| `GET /ops/account?accountId=` | 쿼리 | `result`, `accountId`, `banned`, `reason`, `issuedBy`, `issuedAtUnixMs`, `endsAtUnixMs` |
| `GET /ops/scaling` | 없음 | `result`, `worlds[].worldId`, `worlds[].decisions[]`(`action`, `mapId`, `channelId`, `serviceId`, `reason`). 판단만 내놓고 실행하지 않는다 |
| `POST /ops/item/restore` | `worldId`, `characterId`, `eventId`(복구 근거인 게임 로그 줄), `requestId`, `reason` | `result` |
| `POST /ops/character/transfer` | `worldId`, `characterId`, `targetAccountId`, `requestId`, `reason`. 접속 중이면 `Busy` | `result` |
| `GET /ops/anomaly?status=pending&limit=50` | 쿼리(기본값 `pending`, 50) | `result`, `reports[]`(`reportId`, `worldId`, `accountId`, `characterId`, `kind`, `occurrences`, `firstSeenAtUnixMs`, `lastSeenAtUnixMs`, `status`, `reviewedBy`, `reviewedAtUnixMs`, `reviewNote`) |
| `POST /ops/anomaly/review` | `reportId`, `decision`(`dismiss` 또는 `sanction`), `banMinutes`(제재 시 **필수**인 정지 기간. 0이면 무기한, 빠뜨리면 `InvalidRequest`), `note`(200자 이하) | `result` |

## 8. 운영 경로

게임 API와 별개로 서비스 포트에 다음이 열려 있다.

| 경로 | 용도 |
| --- | --- |
| `GET /health/live`, `GET /health/ready` | 살아 있음·준비됨 확인 |
| `GET /metrics` | Prometheus 수집 |
| `POST /internal/shutdown` | 서버 간 내부 키로 보호되는 정상 종료(drain) 요청 |

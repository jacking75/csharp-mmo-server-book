# 34장 보안과 치팅 대응

> 이 장은 이 서버가 **누구를 믿고 누구를 믿지 않는지**를 선으로 그리는 데서 시작한다. 그 선마다 무엇을 확인하는지 코드로 따라가고, 마지막에는 **무엇을 막았고 무엇을 막지 못했는지**를 한 표에 모은다. 막은 것보다 막지 못한 것이 이 서버의 실제 위험 목록이기 때문이다.

> **범위 안내.** 이 장의 모든 실험은 내 PC의 임시 포트(6391~6393)에 직접 띄운 서버에만 했다. 목적은 "방어가 거절하는지 확인하는 것"이고, 외부 시스템을 공격하는 방법이나 그대로 쓸 수 있는 공격 코드는 싣지 않는다. 실험에 쓴 확인용 프로그램도 책에 싣지 않고 **보낸 것과 받은 것**만 적는다.

**먼저 알고 오면 좋은 것**: 패킷과 연결(4·5장), 로그인·티켓·재개 토큰(7·9·10·11장), 서버 권위(2장). 모르면 해당 장을 먼저 읽어도 된다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 클라이언트가 보낸 바이트 하나가 Gateway 문 앞에서 어떤 순서로 걸러지고, 걸러질 때 연결이 끊기는지 조용히 버려지는지.
2. 비밀번호에서 재개 토큰까지 **네 가지 자격 증명**이 각각 얼마나 오래 살고, 훔치면 무엇을 할 수 있는지.
3. 속도핵·순간이동·복제·재화 조작·리플레이·봇·매크로 가운데 **구조적으로 막힌 것, 탐지만 하는 것, 막지 못하는 것**.
4. 이 저장소의 보안 공백이 어디에 있고(정보 노출·권한 상승·가용성·부정행위), 그중 문서가 말하는 것과 코드가 하는 것이 어긋난 곳이 어디인지.

---

## 34.1 이 장에서 풀 문제

서버를 인터넷에 열면 다음 다섯 질문이 한꺼번에 생긴다.

- **너는 누구냐?** 클라이언트가 보낸 `AccountId`는 믿을 수 없다. 신원은 서버가 발급해 둔 비밀로만 확인한다.
- **중간에서 보거나 고치는 사람이 있는가?** 로그인 비밀번호와 입장 티켓이 평문으로 흐르면 그 순간 계정이 넘어간다.
- **정상처럼 보이지만 규칙을 어기는 입력이 있는가?** 속도를 부풀린 이동, 사거리 밖 공격, 같은 요청의 재전송이다.
- **서버 한 대가 뚫리면 어디까지 번지는가?** 인터넷에 직접 닿는 Gateway가 뚫려도 DB의 아이템을 마음대로 찍어 내서는 안 된다.
- **운영자의 힘은 누가 쓰는가?** 계정 정지, 아이템 지급, 캐릭터 이관은 가장 강한 기능이고 그래서 가장 좋은 표적이다.

**보안**과 **치팅 대응**은 겹치지만 같은 일이 아니다. 보안은 "허락받지 않은 행위자"를 막는 일이고, 방어 수단은 암호·인증·키 관리다. 치팅 대응은 "허락받은 행위자(정상 계정)가 허락받지 않은 방법으로 이득을 보는 것"을 막는 일이고, 방어 수단은 서버 권위·검증·탐지다. 암호화가 완벽해도 클라이언트가 "내 캐릭터 좌표는 (9999, 0)이다"라고 말할 수 있으면 게임은 끝난다. 반대로 서버 권위가 완벽해도 비밀번호가 평문으로 흐르면 계정이 넘어간다. 이 장은 둘을 한 지도 위에 올린다.

> **앞 장 요약 (이 장이 기대는 사실들)**
>
> - **7장**: 로그인은 이메일·비밀번호를 받아 PBKDF2-SHA256(210,000회)으로 확인하고, 25자 무작위 **로그인 토큰**을 만들어 Redis `login:{계정}`에 **1일** 둔다(고친 뒤에는 원문이 아니라 SHA-256 해시를 둔다, 34.3.4). 이후 모든 요청은 본문의 `accountId`+`authToken`을 미들웨어가 확인한다. 같은 이메일로 10번 틀리면 5분 잠긴다. 인증 전 경로(`/Login`, `/CreateAccount`)는 IP당 분당 30회로 제한한다([7장](../part3-entry/ch07-login-account.md)).
> - **9·10장**: 입장하려면 로그인 토큰으로 **입장 티켓**을 받는다. 티켓은 30초 동안 **한 번만** 쓰이고 Redis에는 해시로 저장된다. Gateway는 접속 후 10초 안에 로그인하지 못한 연결을 끊는다([9장](../part3-entry/ch09-redis-ticket.md), [10장](../part3-entry/ch10-gateway-field-entry.md)).
> - **11장**: 입장이 확정되면 **재개 토큰**을 받고, 연결이 끊겨도 60초 동안 이 토큰으로 이어 붙을 수 있다([11장](../part3-entry/ch11-session-lifecycle.md)).
> - **14장**: 이동 입력에는 좌표·시각 필드가 없고, 순번은 엄격히 증가해야 하며, Gateway(초당 30. 고치기 전에는 40)와 Field(1초 30건)가 각각 빈도를 제한한다([14장](../part4-field/ch14-map-movement.md)).
> - **19~22장**: 피해·보상·쿨다운은 서버가 계산하고, 같은 처치·같은 구매는 멱등 영수증으로 한 번만 반영된다. 거래와 채팅의 어뷰징 방어와 그 구멍도 그 장에 있다([19장](../part5-content/ch19-combat-growth.md), [21장](../part5-content/ch21-items-shop.md), [22장](../part5-content/ch22-quest-trade-party-chat.md)).
> - **26장**: Gateway는 세션마다 토큰 버킷으로 패킷 종류별 빈도를 제한한다([26장](../part6-concurrency/ch26-actor-queue-backpressure.md)).
>
> **이 장은 두 번 읽힌 장이다.** 처음에는 `b0c0135`의 코드를 읽고 ★★★ 약점 네 가지(평문 로그인 토큰, 모든 프로세스에 모든 키, Redis 신뢰, 속도 값 상한)를 적었다. 그 뒤 저장소가 네 가지를 모두 고쳤고, 이 장은 **고친 뒤의 코드**를 기준으로 다시 썼다. 각 절은 "고치기 전", "고친 경위", "남은 한계"를 구분한다. 남은 한계는 로그아웃 없음, 키 회전 겹침 없음, 재생 방지 없음, 하루 고정 만료다.
>
> 암호화 연결의 구조(4·5장)는 아직 쓰이지 않았다. 이 장은 **보안 관점에서 필요한 만큼만** 다루고 세부는 [4장](../part2-network/ch04-packets.md)과 [5장](../part2-network/ch05-connection-crypto.md)에 넘긴다. 배포·키 회전 절차는 [33장](ch33-deploy-shutdown-backup.md), 로그·지표는 [32장](ch32-observability.md)이 맡는다.

---

## 34.2 큰 그림

### 34.2.1 신뢰 경계

먼저 그림을 본다. **선 하나가 신뢰 경계**이고, 선 위의 글자는 그 경계에서 서버가 무엇을 확인하는지다.

![신뢰 경계도: 인터넷의 클라이언트, 공개 진입점 Login과 Gateway, 내부 서버, 저장소, 운영 도구 사이의 경계마다 확인하는 것을 적은 그림](../images/ch34-trust-boundary.svg)

바깥에서 안쪽으로 네 겹이다.

1. **클라이언트(신뢰하지 않는다).** 클라이언트는 사용자의 PC나 휴대폰에서 도는 프로그램이다. 사용자는 그 프로그램을 고치거나, 아예 다른 프로그램으로 바꿔 끼울 수 있다. 그래서 클라이언트가 보내는 **모든 값이 위조일 수 있다**고 가정한다. 이 서버의 첫 원칙은 이것이다.
2. **공개 진입점(Login, Gateway).** 인터넷에 직접 닿는 두 서버다. 가장 많이 두드려지고, 그래서 검증·속도 제한·암호화가 몰려 있다.
3. **내부 서버(Field, NPCServer, CharacterInfo, DBWorker).** 사설망 안에 있고 서로를 **쌍별 키**로 알아본다. 클라이언트를 믿지 않는 만큼은 아니어도 "내부니까 믿는다"고 하지는 않는다.
4. **저장소(Redis, MySQL)와 운영 도구.** 저장소는 서버만 접근한다. 운영 도구는 `X-Ops-Key`와 행위자 이름으로 Login의 `/ops/*`를 부른다.

경계마다 확인하는 것을 표로 모으면 이렇다.

| 경계 | 무엇을 믿는가 | 어떻게 확인하는가 | 이 장의 절 |
| --- | --- | --- | --- |
| ① 클라이언트 → Login(HTTP) | 아무것도 | 이메일·비밀번호, 이후 `accountId`+`authToken`. 선택적으로 HTTPS+지문 고정 | 34.3, 34.4 |
| ② 클라이언트 → Gateway(TCP) | 아무것도 | 티켓(일회용)·재개 토큰. 구간은 ECDHE+AES-GCM으로 봉인 | 34.3, 34.4, 34.5 |
| ③ Gateway → Field(TCP 링크) | Gateway가 가진 키 | 지문 고정 TLS + `GatewayHello`의 내부 키 | 34.4.6 |
| ④ 서버 → 서버(HTTP) | 부르는 쪽의 역할+키 | `X-Internal-Caller`+`X-Internal-Key`, 상수 시간 비교 | 34.4.7 |
| ⑤ 서버 → Redis/DB | 연결할 수 있는 모든 것 | 개발 환경은 인증 없음. 상용은 접속 문자열에 인증. 다만 Redis에 올라가는 티켓·운영 명령·채팅·파티 방송은 HMAC 서명이 맞아야 받는다 | 34.4.9, 34.12 |
| ⑥ 운영 도구 → Login `/ops/*` | `X-Ops-Key`를 아는 사람 | 키 + 자기 신고 행위자 이름 | 34.9 |

두 번째 원칙은 **클라이언트가 보낸 수치는 어떤 경로로도 게임 상태가 되지 않는다**는 것이다([보안 문서](../../docs/security.md) 1절). 피해량·위치·경험치는 서버가 계산한다. 클라이언트가 보낼 수 있는 것은 "무엇을 하겠다"는 의사(방향, 대상 NPC, 스킬 ID)뿐이고, 가능한지는 서버가 판정한다. 이 원칙이 코드에서 어떻게 지켜지는지는 14장·19장이 이미 보여 줬다. 이 장은 그것을 **다른 방어와 한 표에 놓고** 비교한다.

### 34.2.2 위협 모델: STRIDE로 이 저장소를 읽기

위협 모델은 "무엇이 어떻게 잘못될 수 있는가"를 미리 나열하는 일이다. 가장 흔한 틀이 **STRIDE**(Spoofing 위장, Tampering 변조, Repudiation 부인, Information disclosure 정보 노출, Denial of service 서비스 거부, Elevation of privilege 권한 상승)다. 이 저장소에 맞게 옮기면 다음과 같다.

| | 이 저장소에서의 모습 | 막는 곳 | 남은 틈 |
| --- | --- | --- | --- |
| **S** 위장 | 남의 계정으로 로그인, 남의 티켓·재개 토큰 사용, 다른 서버인 척 내부 API 호출 | PBKDF2+잠금(34.3.3), 일회용 티켓(34.3.5), 재개 시 계정 대조(34.3.6), 쌍별 키(34.4.7), 서비스별 키 분리(34.4.8), 로그인 토큰 해시 저장(34.3.4) | 로그인 토큰은 베어러이고 만료는 고정(34.3.4). 로그아웃과 설정 수명은 생겼다. 고치기 전에는 평문 저장이었고 배포가 모든 프로세스에 모든 키를 줬다 |
| **T** 변조 | 패킷 바이트 변경, 이동 입력의 값 부풀리기, 데이터 한 줄 수정, Redis 값 변조 | AEAD 태그(34.4.3), 값 범위 검사(34.5), 서버 권위(34.7), Redis 값 서명(34.4.9) | 암호화를 끈 배치는 평문. 스킬 버프는 상한이 있으나 기본 이동 속도 범위 검사는 없음(34.7.1). 서명하지 않는 Redis 값이 남음(34.4.9) |
| **R** 부인 | "내가 안 했다" — 운영자나 플레이어가 행위를 부인 | 운영 감사 로그, 게임 로그(32장) | 운영자 이름이 자기 신고, 인증 실패와 일부 거절이 감사에 안 남음(34.9) |
| **I** 정보 노출 | 도청, Redis 덤프 유출, 로그에 남은 이메일·토큰 | 구간 암호화(34.4), 티켓은 해시 키(34.3.5), 로그인 토큰도 해시 값(34.3.4), 재개 토큰은 해시 키·지문 로그, 이메일은 지문 로그(34.10) | 서버 간 HTTP는 평문(34.4.1) |
| **D** 서비스 거부 | 패킷 폭주, 연결 점유, 비싼 해시를 노린 로그인 폭주 | 계층별 속도 제한(34.6) | 주소별 상한은 프로세스 안(34.6.4), 큐 포화가 정상 세션을 끊을 수 있음(34.6.4) |
| **E** 권한 상승 | 일반 사용자가 운영 기능을 쓴다, 침해된 서버가 더 큰 힘을 얻는다 | 운영 키 분리, DBWorker의 특권 경로 제한(34.4.7), 서비스별 키(34.4.8) | DBWorker는 `ops` 역할에 모든 경로를 여는 코드가 그대로다(그 키가 DBWorker 전용일 뿐, 34.4.8) |

표에서 "남은 틈"이 이 장의 나머지 절반이다. 틈은 34.12에서 심각도별로 다시 모은다.

### 34.2.3 방어는 겹으로 선다

한 곳이 뚫려도 다음 겹이 막도록 방어를 쌓는다. 그리고 **싸게 판단할 수 있는 것이 앞에 선다.** 프레임 길이를 보는 데는 계산이 거의 들지 않고, 사거리를 보려면 월드 상태가 필요하고, 사람이 계정을 검토하는 데는 시간이 든다. 앞에서 버릴수록 뒤의 비싼 자원(Field 게임 루프, DB)이 지켜진다.

![방어 계층도: 전송 암호화, 프레임 형식, 신원, 속도 제한, 서버 권위, 관찰과 조치의 여섯 겹과 각 겹이 거르는 것](../images/ch34-defense-layers.svg)

여섯 겹은 대략의 순서이고 서버마다 실제 순서는 조금 다르다. Gateway는 속도 제한이 신원 확인(처리기) 앞에 서고, Login은 인증 미들웨어가 유입 제한보다 앞에 선다(34.6.4). 여섯 겹은 이 장의 절과 대응한다. ①전송(34.4) ②프레임·형식(34.5) ③신원(34.3, 34.4.7) ④속도(34.6) ⑤서버 권위(34.7) ⑥관찰·조치(34.8)다. 그림의 오른쪽 열은 **각 겹이 걸러 낸 요청의 운명**이다. 앞쪽 겹일수록 연결을 끊거나 조용히 버리고, 뒤쪽 겹일수록 거절 결과를 신호로 쌓는다.

### 34.2.4 새로 나오는 말

| 말 | 뜻 |
| --- | --- |
| **신뢰 경계** | 이쪽은 믿고 저쪽은 믿지 않는 선. 선을 넘는 모든 값을 검증한다 |
| **베어러 토큰** | 가진 사람이 곧 주인으로 취급되는 토큰. 훔치면 쓸 수 있다 |
| **AEAD** | 암호화와 무결성 검사를 한 번에 하는 방식. 이 저장소는 AES-256-GCM이다 |
| **지문 고정(pinning)** | 인증서 사슬 대신 미리 받아 둔 지문 하나와 정확히 같은 인증서만 통과시키는 방식 |
| **쌍별 키** | 부르는 쪽-받는 쪽 한 쌍마다 따로 만든 키. 한 곳이 새도 다른 쌍은 안전하다 |
| **토큰 버킷** | 일정 속도로 채워지는 통에서 요청마다 하나씩 퍼 가는 속도 제한 방식(26장) |
| **서버 권위** | 게임 상태를 정하는 것은 서버뿐이라는 원칙. 클라이언트는 의사만 보낸다(2장) |
| **오탐 / 미탐** | 정상을 치팅으로 잡는 것 / 치팅을 놓치는 것. 둘은 서로 맞바꿔야 한다 |


---

## 34.3 코드 따라가기 1: 인증 흐름 — 비밀번호, 토큰, 티켓, 재개 토큰

### 34.3.1 한눈에 보는 흐름

사용자가 마을에 서기까지 서버는 **네 가지 비밀**을 차례로 바꿔 쥐여 준다. 앞의 것을 내밀어 뒤의 것을 얻고, 뒤로 갈수록 **짧게 살고 쓸 수 있는 범위가 좁아진다.** 파란 점이 지금 쓰이는 자격 증명이고, 아래 띠는 네 자격의 수명이다. 정지해서 봐도 번호 순서로 읽힌다.

![비밀번호에서 로그인 토큰, 입장 티켓, 재개 토큰으로 이어지는 인증 흐름. 단계마다 자격 증명의 수명이 아래 띠에 켜진다](../images/ch34-auth-flow.svg)

1. 클라이언트가 이메일·비밀번호를 Login에 보낸다(HTTP, 설정하면 HTTPS).
2. Login이 비밀번호를 확인하고 **로그인 토큰**의 SHA-256 해시를 Redis에 1일 동안 둔다(원문은 클라이언트만 갖는다).
3. 클라이언트가 토큰으로 `EnterField`를 부르면 Login이 **입장 티켓**을 30초 동안 둔다(키는 해시, 값에는 서명).
4. 클라이언트가 Gateway에 티켓을 내민다(봉인된 연결).
5. Gateway가 Lua 한 번으로 티켓을 **소비**하고 계정 lease를 잡는다.
6. 입장이 끝나면 Gateway가 **재개 토큰**을 돌려주고, 연결이 끊기면 60초 안에 이 토큰으로 이어 붙는다.

로그인 서버가 비밀번호를 받은 뒤 **무엇을 어떤 순서로 보는가**부터 따로 본다. 이 순서에 보안 판단이 들어 있다.

```mermaid
flowchart TD
  A["POST /Login<br/>(IP당 분당 30회 통과)"] --> B{"클라이언트 버전이<br/>기준 이상인가"}
  B -->|아니오| X1["업데이트 안내<br/>계정은 보지 않음"]
  B -->|예| C{"점검 중이고<br/>허용 목록이 비었나"}
  C -->|예| X2["점검 응답<br/>PBKDF2 안 돎"]
  C -->|아니오| D{"이 이메일이<br/>잠겨 있나"}
  D -->|예| X3["잠금 응답<br/>PBKDF2 안 돎"]
  D -->|아니오| E{"비밀번호 확인<br/>PBKDF2 60만 회"}
  E -->|불일치| F["실패 횟수 +1<br/>10회면 5분 잠금"]
  E -->|일치| G{"제재·점검 허용<br/>계정인가"}
  G -->|아니오| X4["정지 33 / 점검"]
  G -->|예| H["토큰 생성 후<br/>해시를 Redis에 1일 저장"]
```

비싼 계산(PBKDF2)이 **맨 마지막 검사**로 밀려 있다는 점을 보자. 값싼 검사(버전, 점검, 잠금)가 먼저 돌려보내면 공격자가 서버의 CPU를 공짜로 태울 수 없다. 반대로 제재 확인(`G`)은 비밀번호를 맞힌 뒤에 있다. 비밀번호를 모르는 사람이 "이 계정이 정지됐는지"를 물어볼 수 없게 하려는 순서다.

### 34.3.2 네 자격 증명의 성질

| | 비밀번호 | 로그인 토큰 | 입장 티켓 | 재개 토큰 |
| --- | --- | --- | --- | --- |
| 만드는 곳 | 사용자 | Login `CreateAuthToken` | Login(같은 생성기) | Gateway `Guid.NewGuid()` |
| 모양 | 8~64자 | 25자 `a-z0-9` (약 2¹²⁹) | 25자 `a-z0-9` | GUID 32자 16진 (난수 122비트) |
| 수명 | 사용자가 바꿀 때까지 | **고정**(기본 1일, 설정), `POST /Logout`으로 즉시 무효 | **30초, 1회** | 끊긴 뒤 **60초**(인계 중 12초) |
| 저장 | DB에 PBKDF2 해시 | Redis `login:{계정}` JSON에 **SHA-256 해시**(고치기 전에는 평문) | Redis 키 이름에 **SHA-256 해시**, 값에 **HMAC 서명** | Gateway 메모리, 인계 시 Redis 키 이름에 **SHA-256 해시**(고치기 전에는 평문) |
| 훔치면 | 계정을 영구히 | 수명(기본 하루) 동안 그 계정의 Login API 전체(Redis만 읽어서는 훔칠 수 없다) | 30초 안에 입장 1회(계정 ID도 알아야) | 끊긴 동안 그 입장을 이어받음(계정 ID도 알아야) |
| 재사용 | 반복 | 요청마다 | 불가 | 이어 붙을 때(같은 값이 응답으로 다시 나감) |

표를 읽는 법은 간단하다. **오른쪽으로 갈수록 수명이 짧고 쓸모가 좁다.** 로그인 토큰이 여전히 가장 약한 고리다. 수명 동안 요청마다 쓰인다. Redis에 평문으로 있던 약점과 로그아웃이 없던 약점은 고쳤다(34.3.4). 남은 것은 의도한 선택이 아니라 7장에서 이미 짚은 학습용 단순화다.

### 34.3.3 비밀번호에서 토큰으로

비밀번호 해시 자체(PBKDF2, 솔트, 점진 이전)는 7장에서 자세히 다뤘다. 여기서는 **보안 성질 두 가지**만 다시 본다. 첫째는 해시 비교다.

```csharp
    public static Boolean HashesEqual(String left, String right)
        => CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(left ?? String.Empty), Encoding.UTF8.GetBytes(right ?? String.Empty));
```
*`LoginServer/Domain/Security.cs:71-73`*

두 값을 `==`로 비교하면 다른 글자를 만나는 즉시 끝난다. 그 시간 차이를 재서 앞글자부터 맞춰 가는 공격이 **타이밍 공격**이다. `FixedTimeEquals`는 내용이 같든 다르든 같은 시간이 걸린다. 비교 대상이 이미 PBKDF2 해시라 실제 위험은 작지만, 해시 비교를 이렇게 하는 습관이 중요하다.

둘째는 토큰을 만드는 난수다.

```csharp
    public static String CreateAuthToken() => RandomString(25);

    /// <summary>
    /// 허용 문자에서 고르게 뽑는다. 예전에는 <c>바이트 % 36</c>이라 256 % 36 = 4만큼 앞쪽 네 글자가
    /// 더 자주 나오는 편향이 있었다. 편향된 구간을 버리고 다시 뽑아 그 치우침을 없앤다.
    /// </summary>
    private static String RandomString(Int32 length)
    {
        var alphabet = AllowableCharacters.Length;
        var limit = Byte.MaxValue - (Byte.MaxValue + 1) % alphabet;
        var result = new Char[length];
        var buffer = new Byte[length];
        var filled = 0;
        while (filled < length)
        {
            RandomNumberGenerator.Fill(buffer);
            foreach (var value in buffer.Where(value => value <= limit))
            {
                result[filled++] = AllowableCharacters[value % alphabet];
                if (filled == length) break;
            }
        }
        return new String(result);
    }
```
*`LoginServer/Domain/Security.cs:77-100`*

토큰은 `RandomNumberGenerator`(운영체제의 암호학적 난수)로 만든다. `Random`을 쓰면 앞의 출력으로 다음 출력을 예측할 수 있어 토큰이 뚫린다. 문자 36개 중에서 고를 때 `바이트 % 36`을 쓰면 앞쪽 네 글자가 더 자주 나오는 **모듈로 편향**이 생기므로(256 = 36×7+4), 252 이상의 바이트는 버리고 다시 뽑는다(69행 `limit`). 25자 × log₂36 ≈ **129비트**이므로 추측으로 맞힐 수 없다.

이제 로그인 서비스가 이 둘을 어떤 순서로 쓰는지 본다.

```csharp
        // 잠긴 계정은 해시 계산조차 하지 않는다. PBKDF2 60만 회는 일부러 비싼 연산이라
        // 그것을 계속 돌리게 두면 잠금이 오히려 자원 소모 통로가 된다.
        if (await _redis.IsLoginLockedAsync(email))
        {
            _logger.LogWarning("[Login] locked account attempted. Email: {Email}", LogMask.Fingerprint(email));
            return new LoginResult { Result = ErrorCode.LoginFailLocked };
        }

        var (errorCode, accountId) = await _accounts.VerifyAccount(email, password);
        if (errorCode != ErrorCode.None)
        {
            var locked = await _redis.RecordLoginFailureAsync(email);
            return new LoginResult { Result = locked ? ErrorCode.LoginFailLocked : errorCode };
        }

        await _redis.ClearLoginFailuresAsync(email);

        // 계정을 알아낸 뒤에야 점검 화이트리스트와 제재를 판정할 수 있다.
        var gate = await _gate.CheckAsync(accountId);
        if (gate != ErrorCode.None)
        {
            _logger.LogInformation("[Login] blocked. AccountId: {AccountId} Reason: {Reason}", accountId, gate);
            return new LoginResult { Result = gate };
        }
```
*`LoginServer/Application/Services/LoginService.cs:42-65`*

44~48행이 잠금 검사다. 잠긴 이메일은 PBKDF2를 돌리지 않는다(`Verify` 앞에서 끝난다). 50~55행에서 비밀번호가 틀리면 실패를 센다. 57행에서 성공하면 실패 횟수를 지우고, 60~65행에서 점검·제재를 본다. 정지된 계정이 비밀번호를 맞혔다면 **토큰을 발급하지 않고** 33번(`AccountSanctioned`)을 돌려준다.

**고쳐짐(일부): 계정 존재 여부.** 고치기 전에는 없는 이메일이 7번, 틀린 비밀번호가 8번을 돌려줬고, 없는 이메일은 PBKDF2를 돌리지 않아 응답도 빨랐다. 아래는 **고치기 전 코드**에서 직접 확인한 값이다(Debug 빌드, 로컬 SQLite, 같은 PC에서 반복한 중앙값).

| 요청 | 응답 | 응답 시간(중앙값) |
| --- | --- | --- |
| 없는 이메일 + 틀린 비밀번호 (5회) | `result: 7` | 약 7ms |
| 있는 이메일 + 틀린 비밀번호 (4회) | `result: 8` | 약 29ms |

코드(7 대 8)만으로도 구분되고 시간으로도 구분됐다. 저장소는 그 뒤 **없는 이메일에도 더미 솔트로 PBKDF2를 한 번 돌리고 8번을 돌려주게** 고쳤다(`AccountRepository.VerifyAccount`, 더미 솔트는 `Security.AbsentAccountSalt`). 이제 로그인 응답의 코드와 계산 비용으로는 가입 여부를 알 수 없다. 7번은 번호만 남기고 더는 내려가지 않는다. **남은 한계**: 계정 생성 API가 중복 이메일을 6번으로 알려 주므로 존재 여부는 그쪽에서 여전히 드러난다(보안 문서 알려진 한계 6번). 응답 시간이 정말 같아졌는지는 이 수정 뒤에 실행해 재지 않았다(코드에서 도출).

### 34.3.4 로그인 토큰: 저장과 검증

토큰이 만들어진 뒤 어디에 어떻게 놓이는지 본다. 이 절은 책이 처음 읽은 코드에서 ★★★ 약점이던 곳이고, 저장소가 그 뒤 고쳤다.

#### 고치기 전: 평문으로 하루

책이 처음 읽은 `SetAccountInfo`는 `UserInfo { AccountId, AuthToken = token }`을 그대로 JSON으로 만들어 `login:{계정}`에 두었다. 직접 Redis에서 읽어 보았다(고치기 전의 출력).

```text
> GET login:1
{"AuthTokenForField":null,"LoginGeneration":"9b7238d5e4d64618a01bea86658250c8","CharacterId":0,"NickName":null,"MapId":0,"AuthToken":"2iqnix3xszk4og4gg4rj4htyz","Status":0,"WorldId":0,"FieldChannelNum":0,"AccountId":1}
> TTL login:1
86370
```

`AuthToken`이 평문으로 보이고 TTL이 하루(86,400초) 가까이였다. **Redis에 읽기 권한이 있는 사람(또는 Redis 덤프를 얻은 사람)은 하루 동안 모든 접속 중 계정의 토큰을 손에 쥐었다.** 티켓은 해시를 키로 쓰는데 로그인 토큰은 그렇지 않은 불일치가 이 저장소의 대표적인 정보 노출 약점이었다. 검증도 미들웨어의 `userInfo.AuthToken != authToken`이라는 일반 문자열 비교였다. 해시는 상수 시간으로 비교하면서 토큰은 아닌 일관성의 틈이었다.

#### 고친 뒤: 해시를 두고 상수 시간으로 비교한다

```csharp
    public async Task<ErrorCode> SetAccountInfo(long accountId, string token)
    {
        try
        {
            // Redis에는 토큰 원문이 아니라 해시만 둔다. Redis를 읽을 수 있는 쪽이 남의 토큰으로 로그인하지 못하게 한다.
            var user = new UserInfo { AccountId = accountId, AuthToken = TokenHash(token) };
            var generation = Guid.NewGuid().ToString("N");
            user.LoginGeneration = generation;
            await _connection.GetDatabase().ScriptEvaluateAsync(SetLoginScript,
                [RedisKeyDefs.LoginKey(accountId), RedisKeyDefs.LoginGeneration(accountId)],
                [JsonSerializer.Serialize(user), generation, (long)_tokenLifetime.TotalSeconds]);
            return ErrorCode.None;
        }
        catch (Exception e) { _logger.LogError(e, "Login session save failed. AccountId={AccountId}", accountId); return ErrorCode.LoginFailSetAuthToken; }
    }

    /// <summary>
    /// 로그아웃. 세션과 세대 키를 함께 지운다. 세대 키가 사라지면 이미 발급된 티켓의 세대도 더는 맞지 않는다.
    /// 지우지 못하면 토큰이 살아 있으므로 실패를 호출자에게 알린다.
    /// </summary>
    public async Task<ErrorCode> RevokeAccountInfo(long accountId)
    {
        try
        {
            await _connection.GetDatabase().KeyDeleteAsync([RedisKeyDefs.LoginKey(accountId), RedisKeyDefs.LoginGeneration(accountId)]);
            return ErrorCode.None;
        }
        catch (Exception e) { _logger.LogError(e, "Login session revoke failed. AccountId={AccountId}", accountId); return ErrorCode.LogoutFailException; }
    }

    public async Task<UserInfo> ValidAuthToken(long accountId, string token)
    {
        try
        {
            var value = await _connection.GetDatabase().StringGetAsync(RedisKeyDefs.LoginKey(accountId));
            if (!value.HasValue) return null;
            var user = JsonSerializer.Deserialize<UserInfo>(value.ToString());
            // 저장된 값은 해시다. 객체에는 해시를 그대로 두어야 이후 SetChangeUserInfo 가 원문을 다시 쓰지 않는다.
            return user is not null && !string.IsNullOrEmpty(token) && HashMatches(user.AuthToken, token) ? user : null;
        }
        catch (Exception e) { _logger.LogError(e, "Login session lookup failed. AccountId={AccountId}", accountId); return null; }
    }
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:46-87`*

- 43행: Redis에 두는 값은 `TokenHash(token)`, 곧 SHA-256 해시의 16진 문자열이다. 원문 토큰은 로그인 응답으로 클라이언트에게만 간다. 토큰은 25자 `a-z0-9` 난수(약 2¹²⁹)라 추측할 수 없으므로 비밀번호와 달리 **솔트나 느린 해시가 필요 없고** SHA-256 한 번이면 충분하다. 해시에서 원문으로 거슬러 갈 수 없으니 Redis를 읽은 사람이 얻는 것은 쓸 수 없는 값이다.
- 54~65행: `ValidAuthToken`은 이제 요청이 낸 토큰을 해시해 저장된 해시와 `HashMatches`로 비교한다. 이 함수는 `CryptographicOperations.FixedTimeEquals`를 쓴다(219행). 맞을 때만 `UserInfo`를 돌려주고 아니면 `null`이다. 61행의 주석이 미묘한 점을 알려 준다. 돌려주는 객체에는 **해시를 그대로 둔다.** 이후 `SetChangeUserInfo`가 이 객체를 다시 저장할 때 원문을 되쓰지 않게 하려는 것이다.

그래서 미들웨어는 비교를 하지 않는다.

```csharp
                var userInfo = await _redis.ValidAuthToken(accountId, authToken);
                context.Items[nameof(UserInfo)] = userInfo;
                // 토큰 대조는 ValidAuthToken 이 한다(Redis에는 해시만 있다). 맞지 않으면 null 이다.
                if (userInfo is null)
                {
                    await WriteError(context, ErrorCode.AuthTokenMismatch);
                    _logger.LogError("[CheckAuthenticatedUser] ErrorCode: {ErrorCode}", ErrorCode.AuthTokenMismatch);
                    return;
                }
```
*`LoginServer/Api/Middleware/CheckAuthenticatedUser.cs:71-79`*

73행의 주석이 역할 분담을 말한다. 토큰 대조는 `ValidAuthToken`이 하고, 맞지 않으면 `null`이므로 미들웨어는 `null` 여부만 본다. 고치기 전의 "일반 문자열 비교" 틈(I8)은 같이 닫혔다.

**고쳐짐(일부): 로그아웃과 만료.** 저장소는 그 뒤 `POST /Logout`을 더했다. 인증 미들웨어를 지난 요청만 도달하고, `RedisStore.RevokeAccountInfo`가 `login:{계정}`과 `login-generation:{계정}`을 함께 지운다. 세대 키가 사라지므로 이미 발급된 티켓의 세대도 더는 맞지 않는다. 만료는 설정 `Login:TokenLifetimeMinutes`(기본 1440, 허용 5~10080, 범위 밖이면 기동 거부)로 정한다. **남은 한계.** 해시로 둔다고 로그인 토큰이 강한 자격 증명이 되지는 않는다. 토큰은 여전히 **베어러**다. 가진 사람이 곧 주인이므로 HTTPS가 아닌 곳에서 한 번 캡처되면 수명 동안 재사용된다. 로그아웃해도 이미 입장 티켓으로 접속한 세션은 끊기지 않는다(그 길은 운영 API의 kick). 만료는 수명 고정이고 요청마다 늘어나지 않는다(슬라이딩 갱신 없음). 그리고 Redis에 **쓸** 수 있는 쪽은 자기가 고른 토큰의 해시로 `login:{계정}`을 바꿔 넣을 수 있다. 이 값은 서명하지 않는다(34.4.9). 해시 저장이 막은 것은 "읽어서 훔치기"이지 "써서 위조하기"가 아니다.

토큰이 어떤 일을 막는지도 정리해 둔다. 직접 확인한 거절은 다음과 같다(서버에 보낸 것과 받은 것. 고치기 전 코드에서 얻은 결과이고, 고친 뒤에도 같은 응답이 나와야 한다).

| 보낸 것 | 받은 것 |
| --- | --- |
| 올바른 `accountId`+`authToken` | 정상 응답 |
| 올바른 계정에 엉뚱한 토큰 | `result: 2` (`AuthTokenMismatch`) |
| 남의 `accountId`에 내 토큰 | `result: 2` |
| `AccountId` 키를 두 번 넣은 본문 | `result: 3` (중복 키 거절) |

### 34.3.5 토큰에서 티켓으로

입장하려면 로그인 토큰으로 티켓을 요청한다. 티켓은 **로그인 토큰보다 좁게** 설계되었다.

```csharp
    public async Task<ErrorCode> IssueFieldTicketAsync(UserInfo user, string ticket)
    {
        try
        {
            var payload = string.Join('|', user.AccountId, user.LoginGeneration, user.CharacterId, user.WorldId, user.FieldChannelNum, user.MapId,
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(user.NickName)));
            var result = await _connection.GetDatabase().ScriptEvaluateAsync(IssueTicketScript,
                [RedisKeyDefs.LoginGeneration(user.AccountId), RedisKeyDefs.FieldTicket(TokenHash(ticket)), RedisKeyDefs.OnlineAccount(user.AccountId)],
                [payload + "|" + _ticketSigner.Sign(payload), ExpiryTimes.FieldTicketSeconds]);
            return (long)result == 1 ? ErrorCode.None : ErrorCode.DuplicatedLogin;
        }
        catch (Exception e) { _logger.LogError(e, "Field ticket issuance failed. AccountId={AccountId}", user.AccountId); return ErrorCode.LoginFailSetAuthToken; }
    }
```
*`LoginServer/Infrastructure/Redis/RedisStore.cs:89-101`*

- 71~72행: 티켓 내용은 `계정|세대|캐릭터|월드|채널|맵|닉네임`이다. **이 입장이 어느 계정·캐릭터·맵을 위한 것인지가 티켓에 묶여 있다.** 클라이언트는 티켓을 가져다 다른 캐릭터로 입장할 수 없다.
- 74행: 키는 `FieldTicket(TokenHash(ticket))`, 곧 **티켓 원문이 아니라 해시**다. Redis가 유출돼도 키만으로는 티켓을 만들 수 없다.
- 75행: 값은 `payload + "|" + _ticketSigner.Sign(payload)`, 곧 **본문 뒤에 HMAC-SHA256 서명**이 붙어 일곱 조각이 여덟 조각이 된다. 서명 키(`Security:TicketSigningKey`)는 Login과 Gateway만 안다. 이것이 Redis에 쓸 수 있는 쪽이 티켓을 만들어 넣지 못하게 막는다(34.4.9).
- 76행: 이미 접속 중인 계정이면 발급을 거절한다(`DuplicatedLogin`).

Login은 티켓을 발급하기 전에 **제재를 한 번 더 본다.** 로그인 때 정지되지 않았어도 토큰을 들고 있는 동안 정지될 수 있기 때문이다. (코드 주석은 점검을 예로 들지만 `CheckAsync`는 점검과 제재를 함께 본다. 34.3.3의 `ServiceGate`다.)

```csharp
    public async Task<EnterFieldResult> EnterAsync(Int64 accountId, Int32 worldId, Int32 channelId, String nickName, UserInfo userInfo)
    {
        // 로그인만 막으면 점검 직전에 로그인해 둔 클라이언트가 그대로 들어온다.
        var gate = await _gate.CheckAsync(accountId);
        if (gate != ErrorCode.None) return new EnterFieldResult { Result = gate };
```
*`LoginServer/Application/Services/EnterFieldService.cs:40-44`*

정지 직후 같은 토큰으로 `EnterField`를 부르면 43~44행에서 막힌다. 이것이 "정지 = 새 입장 차단"의 경로이고, 이미 접속한 사람은 `Kick` 명령이 끊는다(34.8.3).

Gateway 쪽에서는 소비한 티켓의 계정과 클라이언트가 말한 계정을 한 번 더 대조한다.

```csharp
        if (!result.Result.Accepted || result.Result.Ticket is null)
        {
            Reply(sessionId, GatewayErrorCode.InvalidEnterFieldToken);
            return;
        }

        if (result.Result.Ticket.AccountId != result.AccountId)
        {
            Reply(sessionId, GatewayErrorCode.InvalidEnterFieldToken);
            _tokenStore.Release(result.AccountId, result.Result.OwnerToken);
            _connections.Close(sessionId);
            return;
        }
```
*`GatewayServer/Handlers/LoginHandler.cs:119-131`*

125행이 그것이다. 티켓은 맞는데 `LoginRequest`의 `AccountId`가 티켓 안의 계정과 다르면 거절하고 **연결을 끊는다.** (소비 스크립트 안에도 같은 대조가 있다. [9장](../part3-entry/ch09-redis-ticket.md) 9.3.4.) 티켓 소비의 일회성은 Lua로 지켜진다. 열 명이 같은 티켓을 동시에 내밀어도 한 명만 성공한다는 것은 9장에서 직접 확인했다. 소비한 값은 Gateway가 파싱하며 이때 서명을 확인한다(34.4.9의 `TryParseTicket`).

### 34.3.6 티켓에서 재개 토큰으로

입장이 시작될 때 Gateway가 재개 토큰을 정한다.

```csharp
        var command = new FieldAdmissionCommand(sessionId, Guid.NewGuid().ToString("N"), user, FieldAdmissionKind.Join,
            Interlocked.Increment(ref _routeEpoch), Guid.NewGuid().ToString("N"));
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:193-194`*

`AdmissionId`와 재개 토큰이 모두 `Guid.NewGuid().ToString("N")`이다. .NET의 GUID(v4)는 122비트 난수라 추측으로 맞힐 수 없다. 재개 토큰은 **끊긴 동안만** 쓸모 있다. 쓰는 쪽은 이렇게 걸러진다.

```csharp
    public bool TryBeginResume(string sessionId, long accountId, string resumeToken, out ConnectedUser user)
    {
        user = null;
        if (string.IsNullOrEmpty(resumeToken)) return false;
        // 내가 붙잡고 있던 것이 아니면, 내려간 Gateway 가 남긴 기록을 집어 이어받는다.
        if (!_detached.TryRemove(resumeToken, out var detached)) return TryBeginHandover(sessionId, accountId, resumeToken, out user);
        if (detached.Command.User.AccountId != accountId)
        {
            // 남의 토큰이다. 원래 주인의 자리는 그대로 둔다.
            _detached[resumeToken] = detached;
            return false;
        }

        var resumed = detached.Command with { SessionId = sessionId, Kind = FieldAdmissionKind.Resume };
        if (!_pending.TryAdd(sessionId, resumed) || !_commands.TryAdd(resumed))
        {
            _pending.TryRemove(sessionId, out _);
            _detached[resumeToken] = detached;
            return false;
        }
        user = resumed.User;
        return true;
    }
```
*`GatewayServer/Handlers/FieldAdmissionProcessor.cs:229-251`*

234행의 `TryRemove`가 토큰을 원자적으로 소비하고, 235~240행이 **남의 토큰을 맞혀 보는 요청 한 번으로 원래 주인의 자리를 날리지 못하도록** 계정이 다르면 되돌려 놓는다. 이 방어는 11장에서 자세히 읽었다. 두 가지는 정직하게 적어야 한다.

- **재개 토큰은 입장 내내 같은 값이다.** 재개할 때마다 새 값으로 바꾸지 않는다(11장 약점 ③). 한 번 새면 앱이 살아 있는 동안 계속 쓸 수 있고, 유예가 끝나야 소멸한다.
- **고쳐짐: 인계 중 토큰이 Redis 키 이름과 경고 로그에 평문으로 남던 것.** 저장소는 그 뒤 키를 `gateway-handover:{월드}:{토큰의 SHA-256}`으로 바꾸고(`HandoverStore.Key`), 로그에는 `LogMask.Fingerprint`(짧은 지문)만 남기게 했다. 아래 코드는 고친 뒤의 모습이다.

```csharp
    public HandoverRecord Take(int worldId, string resumeToken)
    {
        try
        {
            var value = redis.GetDatabase().StringGetDelete(Key(worldId, resumeToken));
            return value.HasValue ? JsonSerializer.Deserialize<HandoverRecord>(value.ToString(), SerializerOptions) : null;
        }
        catch (Exception exception) when (exception is RedisException or JsonException)
        {
            logger.LogWarning(exception, "Handover take failed. Token={ResumeToken}", LogMask.Fingerprint(resumeToken));
            return null;
        }
    }
```
*`GatewayServer/Redis/HandoverStore.cs:55-67`*

고치기 전에는 `Token={ResumeToken}`에 원문이 그대로 찍혀, 로그를 볼 수 있는 사람이 이 값으로 12초 안에 해당 입장을 가로챌 수 있었다(계정 ID도 필요하다). 지금은 `LogMask.Fingerprint(resumeToken)`가 값을 4바이트 해시 지문(`#3fa91c2b` 모양)으로 바꾼다. 같은 토큰끼리만 맞춰 볼 수 있고 원문으로 돌아갈 수 없다. 이메일도 같은 함수로 마스킹했다(34.10.1).

### 34.3.7 정리: 어느 고리가 약한가

네 자격 증명을 나란히 놓고 보면 **로그인 토큰이 가장 약하고, 티켓이 가장 잘 만들어졌다.** 티켓은 짧고, 일회용이고, 해시로 저장되고, 계정·캐릭터에 묶여 있다. 로그인 토큰도 같은 수준으로 만들려면 해시 저장, 로그아웃(키 삭제), 슬라이딩 갱신이 필요하다. 이 가운데 해시 저장(과 상수 시간 비교), 로그아웃, 설정 수명은 저장소가 고쳤다. 남은 것은 슬라이딩 갱신(과 갱신 토큰)이다. 34.12의 표에 "정보 노출·중간" 항목으로 남겼다.


---

## 34.4 코드 따라가기 2: 전송 구간 암호화와 서버 간 인증

### 34.4.1 구간마다 방식이 다르다

| 구간 | 방식 | 서버를 어떻게 알아보나 | 클라이언트(호출자)는 | 설정하지 않으면 |
| --- | --- | --- | --- | --- |
| 클라이언트 → Login | HTTPS | 인증서 지문 고정 | 로그인 토큰(응용 계층) | 인증서도 평문 명시(`Security:AllowPlaintext=true`)도 없으면 **기동 거부**. 기본 `appsettings.json`의 `http://`는 평문을 명시한 개발 구성용이고 실행 스크립트·배포 매니페스트가 HTTPS를 켠다 |
| 클라이언트 → Gateway | ECDHE(P-256)+AES-256-GCM (응용 계층) | 인증서 지문+손교환 서명 | 입장 티켓 | 인증서가 없으면 **기동 거부**. 앞단 프록시가 종단하는 배치는 `Security:AllowPlaintext=true`로 평문을 명시해야 한다 |
| Gateway → Field (TCP 링크) | TLS 1.2/1.3 | 인증서 지문 고정 | `GatewayHello`의 내부 키 | 인증서가 없으면 **기동 거부**(`Security:AllowPlaintext=true`로 명시한 경우만 평문) |
| 서버 → 서버 (HTTP) | **TLS 없음** | 주소(내부망) | `X-Internal-Caller`+`X-Internal-Key` | 키가 평문 HTTP로 흐른다 |
| 서버 → Redis / DB | 개발은 평문·무인증 | — | 티켓·운영 명령·채팅·파티 방송은 HMAC 서명(34.4.9) | 상용은 접속 문자열에 인증 |

두 가지가 눈에 띈다. 첫째, 클라이언트 구간을 TLS로 하지 않은 이유다. 이 구간을 받는 SuperSocketLite2에는 TLS 종단이 없다([보안 문서](../../docs/security.md) 3.3절). 그래서 전송을 바꾸지 않고 **프레임 위에서** TLS 1.3과 같은 재료(ECDHE+AEAD+암묵적 일련번호)를 썼다. 둘째, **서버 간 HTTP에는 TLS를 씌우는 설정이 없다.** 기본 주소가 모두 `http://127.0.0.1:...`이고, 배포 매니페스트의 준비·종료 URL도 Login만 `https://`이며 나머지는 `http://`다(`tools/deploy/deployment.json`의 `ReadyUrl`). 내부 키가 평문 HTTP 헤더로 흐르므로 내부망에서 도청할 수 있는 사람은 키를 얻는다. 보안 문서는 이 구간을 "상수 시간 비교"로만 설명하고 평문이라는 사실을 적지 않았다. 사설망을 신뢰한다는 설계 가정을 문서에 한 줄 적어야 한다(34.12).

### 34.4.2 손교환: 누구와 말하는지 확인하고 열쇠를 나눈다

인증서를 이미 알고 있는 서버와 새 열쇠를 나누는 절차다. 5장에서 자세히 다룰 내용이므로 여기서는 **보안 성질**만 본다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트<br/>(서버 인증서 지문을 미리 안다)
  participant G as Gateway<br/>(인증서와 개인키)
  C->>G: SecureHandshakeRequest {임시 공개키 Cpub} (평문)
  G->>G: 임시 키쌍을 만들고 공유 비밀 = ECDH(Gpriv, Cpub)
  G-->>C: SecureHandshakeResponse {Gpub, 인증서, 서명(Cpub‖Gpub)} (평문)
  C->>C: 인증서 지문이 고정한 지문과 같은가? 서명이 맞는가?
  C->>C: 공유 비밀 = ECDH(Cpriv, Gpub)
  Note over C,G: 열쇠 둘 = HKDF-SHA256(공유 비밀, salt = Cpub‖Gpub, info = mmorpg-client-link-v1)
  C->>G: SecureFrame {AES-GCM, nonce = 송신 카운터, AAD = 겉 헤더}
  G-->>C: SecureFrame {다른 열쇠, 다른 카운터}
```

세 가지가 맞물린다.

- **임시 키(ephemeral)라서** 연결마다 열쇠가 다르다. 나중에 서버 인증서의 개인키가 유출돼도 이미 지나간 연결의 내용은 풀 수 없다(전방 비밀성).
- **서명이 응답 시점을 증명한다.** 서버는 두 공개키를 이은 전문(transcript)에 서명한다. 이 서명은 이 연결에서만 유효하므로 공격자가 예전 응답을 재생할 수 없다.
- **지문이 서버의 신원이다.** 인증서 사슬이나 이름을 보지 않고, 미리 받아 둔 지문과 **정확히 같은** 인증서만 받아들인다.

열쇠를 뽑는 코드다.

```csharp
    public static (byte[] ClientToServer, byte[] ServerToClient) DeriveKeys(
        ECDiffieHellman ownKey, ReadOnlySpan<byte> otherPublicKey, ReadOnlySpan<byte> clientPublicKey, ReadOnlySpan<byte> serverPublicKey)
    {
        using var other = ECDiffieHellman.Create();
        other.ImportSubjectPublicKeyInfo(otherPublicKey, out _);
        var shared = ownKey.DeriveRawSecretAgreement(other.PublicKey);

        // 소금은 손교환 전문 그대로다. 같은 두 대가 다시 붙어도 임시 키가 바뀌므로 키가 달라진다.
        var salt = new byte[clientPublicKey.Length + serverPublicKey.Length];
        clientPublicKey.CopyTo(salt);
        serverPublicKey.CopyTo(salt.AsSpan(clientPublicKey.Length));

        var material = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, KeySize * 2, salt, KeyDerivationInfo);
        CryptographicOperations.ZeroMemory(shared);
        return (material[..KeySize], material[KeySize..]);
    }
```
*`SharedProtocol/ClientLinkSecurity.cs:42-57`*

49~52행에서 소금(salt)을 두 공개키를 이은 값으로 만든다. 순서는 **항상 클라이언트 공개키가 먼저**여야 양쪽이 같은 열쇠를 얻는다(38~41행 주석). 54행에서 64바이트를 뽑아 둘로 나눈다(`ClientToServer`, `ServerToClient`). **방향마다 다른 열쇠**이므로 한 방향의 열쇠로 반대 방향의 프레임을 위조할 수 없다. 55행은 공유 비밀을 메모리에서 지운다.

클라이언트가 응답을 확인하는 부분이다.

```csharp
        if (response.Result != 0)
            throw new InvalidDataException($"Gateway refused the secure handshake. Result={response.Result}.");

        using var certificate = X509CertificateLoader.LoadCertificate(response.Certificate);
        var transcript = ClientLinkSecurity.Transcript(clientPublicKey, response.PublicKey);
        if (!string.Equals(certificate.Thumbprint, serverThumbprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Gateway certificate thumbprint did not match the pin. Expected={serverThumbprint}, Actual={certificate.Thumbprint}.");
        if (!ClientLinkSecurity.Verify(certificate, serverThumbprint, transcript, response.Signature))
            throw new InvalidDataException("Gateway handshake signature was invalid.");

        return ClientLinkCipher.ForClient(
            ClientLinkSecurity.DeriveKeys(ephemeral, response.PublicKey, clientPublicKey, response.PublicKey));
```
*`SharedProtocol/ClientLinkClient.cs:37-48`*

42~45행에서 지문과 서명 둘 중 하나라도 어긋나면 예외다. 이 예외를 직접 만나 보았다. 다른 지문을 "믿는 지문"으로 설정한 클라이언트가 접속했을 때다.

```text
wrongpin: InvalidDataException: Gateway certificate thumbprint did not match the pin.
Expected=B94CBDA058D34F5FAF768D6DE87B53270761245F, Actual=2A81046E9BCE3383ACF7512E8D93D5E679E8B5A3.
```

서버 쪽은 요청을 받아 같은 일을 거꾸로 한다.

```csharp
        try
        {
            using var ephemeral = ClientLinkSecurity.CreateEphemeralKey();
            var serverPublicKey = ephemeral.PublicKey.ExportSubjectPublicKeyInfo();
            var transcript = ClientLinkSecurity.Transcript(request.PublicKey, serverPublicKey);
            var keys = ClientLinkSecurity.DeriveKeys(ephemeral, request.PublicKey, request.PublicKey, serverPublicKey);

            Reply(session, new SecureHandshakeResponse
            {
                Result = (short)SecureHandshakeResult.None,
                PublicKey = serverPublicKey,
                Certificate = _certificate.RawData,
                Signature = ClientLinkSecurity.Sign(_certificate, transcript),
            });
            // 응답을 보낸 뒤에 건다. 순서를 바꾸면 이 응답 자체가 봉인돼 클라이언트가 읽지 못한다.
            session.Cipher = ClientLinkCipher.ForServer(keys);
            return true;
```
*`GatewayServer/Networking/ClientLinkHandshake.cs:67-83`*

72행의 `DeriveKeys`는 클라이언트 공개키를 두 번(상대 키, 클라이언트 키로) 넘긴다. 서명(79행)을 보낸 **뒤에** 82행에서 `Cipher`를 건다. 순서를 바꾸면 이 응답 자체가 봉인돼 클라이언트가 읽지 못한다(81행 주석).

이 절차의 한계도 있다. **클라이언트는 인증하지 않는다.** 누구나 손교환을 요청할 수 있고, 서버는 요청마다 키쌍을 만들고 서명을 한다(34.6.4에서 비용을 잰다). 또 서명 대상에 프로토콜 이름이나 인증서가 들어 있지 않고, 키 확인(양쪽이 같은 열쇠를 얻었다는 증명) 메시지가 따로 없다. 열쇠가 어긋났다면 첫 봉인 프레임에서 복호가 안 될 때 드러난다.

### 34.4.3 봉인: 변조·재생·순서 어긋남을 한 번에 잡는다

손교환 뒤의 모든 프레임은 `SecureFrame` 안에 들어간다. 봉인과 해제 코드다.

```csharp
    public byte[] Seal(ReadOnlySpan<byte> frame)
    {
        var sealedFrame = new byte[SealedSize(frame.Length)];
        Span<byte> nonce = stackalloc byte[NonceSize];
        lock (_sendLock)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], _sendCounter++);
            SecureFrame.WriteHeader(sealedFrame);
            _send.Encrypt(nonce, frame, sealedFrame.AsSpan(PacketHeader.Size, frame.Length),
                sealedFrame.AsSpan(PacketHeader.Size + frame.Length), sealedFrame.AsSpan(0, PacketHeader.Size));
        }
        return sealedFrame;
    }
```
*`SharedProtocol/ClientLinkSecurity.cs:133-145`*

```csharp
    public bool TryOpen(ReadOnlySpan<byte> sealedFrame, out byte[] frame)
    {
        frame = [];
        if (sealedFrame.Length < Overhead + PacketHeader.Size) return false;
        var length = sealedFrame.Length - Overhead;
        var opened = new byte[length];
        Span<byte> nonce = stackalloc byte[NonceSize];
        lock (_receiveLock)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], _receiveCounter);
            try
            {
                _receive.Decrypt(nonce, sealedFrame.Slice(PacketHeader.Size, length),
                    sealedFrame[(PacketHeader.Size + length)..], opened, sealedFrame[..PacketHeader.Size]);
            }
            catch (CryptographicException)
            {
                return false;
            }
            _receiveCounter++;
        }

        // 안쪽 프레임의 길이가 스스로 말하는 길이와 다르면 그것도 위조다.
        if (PacketHeader.ReadTotalSize(opened) != length) return false;
        frame = opened;
        return true;
    }
```
*`SharedProtocol/ClientLinkSecurity.cs:150-176`*

핵심은 세 줄이다.

- **nonce는 카운터다**(139행, 159행). AES-GCM은 같은 열쇠로 같은 nonce를 두 번 쓰면 안전이 무너진다. 카운터는 한 번에 하나씩만 오르고(송신 잠금 `_sendLock`) 방향마다 열쇠가 다르므로 겹치지 않는다. 카운터는 **프레임에 싣지 않고** 양쪽이 센다. TCP가 순서를 보장하므로 센 값이 같아야 한다.
- **겉 헤더가 AAD다**(142행). 길이·번호·버전 6바이트는 평문으로 나가지만 인증 태그가 이 바이트까지 덮는다. 헤더를 고치면 복호가 실패한다.
- **실패하면 `false`이고 카운터를 올리지 않는다**(165~169행). 위조든 순서 어긋남이든 호출한 쪽이 연결을 끊는다.

재생(replay)이 어떻게 걸리는지는 카운터를 보면 안다. 같은 봉인 프레임을 두 번 보내면, 두 번째는 서버의 `_receiveCounter`가 이미 1이라 nonce가 다르고 태그가 맞지 않는다. 다른 연결의 프레임은 열쇠가 다르다. 한 번 쓰인 프레임은 **어느 연결에서도 다시 열리지 않는다.**

로컬에서 Gateway(암호화 켬)를 임시 포트에 띄우고 확인용 프로그램으로 접속해 아래를 보냈다. 모든 줄은 **직접 실행한 결과**다.

| 보낸 것 | Gateway의 반응 | Gateway 로그 |
| --- | --- | --- |
| 손교환 없이 평문 `LoginRequest` | 연결 종료(EOF) | `손교환 없이 패킷 전송 — 종료` |
| 손교환 후 정상 프레임(없는 티켓) | `LoginResponse Result=1001`(`InvalidEnterFieldToken`), 연결 유지 | — |
| 봉인 프레임의 1바이트를 뒤집음 | 연결 종료 | `봉인 해제 실패 — 종료` |
| 같은 봉인 프레임을 두 번 | 첫째는 응답, **둘째에서 연결 종료** | `봉인 해제 실패 — 종료` |
| 내부 전용 ID(8001) | 연결 종료 | `내부 전용 패킷 위조 Id=8001 … 종료` |
| 모르는 ID(4242) | 연결 종료 | `처리기가 없는 패킷 Id=4242 … 종료` |
| 프로토콜 버전 99 | `LoginResponse 1008`과 `ForceClose 1008` 뒤 종료 | `프로토콜 버전 불일치 Client=99 Server=4` |
| 헤더가 말하는 길이가 60,000 / 3 | 연결 종료 | 접속 해제 사유 `ProtocolError` |
| 지문이 다른 인증서를 믿는 클라이언트 | **클라이언트가** 손교환 예외 | — |

위조는 **연결을 끊는 것으로 끝난다.** 서버는 위조 프레임에 설명을 돌려주지 않는다. 설명은 공격자에게 정보가 된다. 단, `1001`처럼 형식이 정상인 요청이 내용만 틀린 경우에는 정상 응답을 돌려준다.

### 34.4.4 강등을 막는다

암호화는 "켜져 있으면 쓴다"로는 부족하다. **중간자가 손교환을 지워서** 평문으로 되돌릴 수 있으면 암호화는 장식이다. 이 저장소는 양쪽에서 막는다.

```csharp
        if (session.Cipher is { } cipher)
        {
            byte[] opened = [];
            if (!SecureFrame.IsSealed(packet.Data) || !cipher.TryOpen(packet.Data, out opened))
            {
                // 위조이거나 순서가 어긋났다. 어느 쪽이든 이 연결의 상태는 더 믿을 수 없다.
                _logger.LogWarning("세션 {SessionId} 봉인 해제 실패 — 종료", session.SessionID);
                session.Close();
                return;
            }
            packet = new NetworkPacket(opened) { SessionId = session.SessionID };
            _dispatcher.Enqueue(packet);
            return;
        }

        if (PacketHeader.ReadId(packet.Data) == (ushort)PacketId.SecureHandshakeRequest)
        {
            if (!_addressGuard.AllowHandshake(session.CountedAddress ?? AddressOf(session)))
            {
                _logger.LogWarning("세션 {SessionId} 손교환 횟수 상한 초과 — 종료", session.SessionID);
                session.Close();
                return;
            }
            if (!_clientLink.TryComplete(session, packet.Data)) session.Close();
            return;
        }

        // 암호화를 켠 Gateway 는 손교환 전의 다른 패킷을 받지 않는다. 받아 주면 중간자가 손교환을
        // 지우는 것만으로 평문으로 되돌릴 수 있다.
        if (_clientLink.Enabled)
        {
            _logger.LogWarning("세션 {SessionId} 손교환 없이 패킷 전송 — 종료", session.SessionID);
            session.Close();
            return;
        }
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:192-226`*

- 175~188행: 손교환이 끝난 연결(`session.Cipher`가 있음)은 **봉인된 프레임만** 받는다. 평문 프레임이 오면 `IsSealed`가 거짓이라 연결을 닫는다.
- 190~194행: 손교환 요청만 예외로 통과시킨다.
- 198~203행: **암호화를 켠 Gateway는 손교환 전의 다른 모든 패킷을 거절한다.** 평문 `LoginRequest`를 보내 봐야 끊긴다(위 표의 첫 줄).

클라이언트 쪽은 `ClientLinkClient.HandshakeAsync`가 지문이 있으면 **반드시** 봉인된 연결을 얻거나 예외로 끝난다. 서버가 `NotAvailable`을 응답해도 평문으로 내려가지 않는다(37~38행). 남는 구멍은 **클라이언트에 지문이 들어 있지 않은 경우**다. 지문이 없으면 `HandshakeAsync`는 `null`을 돌려주고(23행) 평문으로 진행한다. TestClient는 환경변수 `MMORPG_GATEWAY_THUMBPRINT`에서 지문을 읽는다. 상용 클라이언트는 지문(또는 지문을 갱신하는 경로)을 **빌드에 넣고 서명된 업데이트로만 바꾸게** 해야 한다.

### 34.4.5 지문 고정, 그리고 개발용 인증서

지문 고정은 이렇게 작다.

```csharp
/// <summary>지문으로 인증서를 고정할 때 쓰는 비교 규칙이다.</summary>
public static class CertificatePin
{
    public static bool Matches(X509Certificate? certificate, string thumbprint)
        => certificate is not null
        && !string.IsNullOrWhiteSpace(thumbprint)
        && string.Equals(new X509Certificate2(certificate).Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase);
}
```
*`SharedProtocol/InternalSecurity.cs:122-129`*

`X509Certificate2.Thumbprint`는 **SHA-1** 지문이다. 지문으로 인증서를 고정하는 목적에서는 SHA-1의 충돌 취약이 곧바로 문제가 되지는 않는다(공격자가 *주어진* 지문과 같은 다른 인증서를 만들어야 하므로 제2 원상 공격이 필요하다). 그래도 상용이라면 공개키 해시(SPKI SHA-256)를 고정하는 편이 낫다. 또 이 검증은 사슬도 이름도 **유효 기간도** 보지 않는다. 고정한 인증서는 만료돼도 통과한다. 만료와 유출 대응은 "지문을 새로 배포"하는 수작업이다.

서버 간 링크의 클라이언트 쪽(Gateway)은 이 규칙을 TLS 검증 콜백으로 건다.

```csharp
    public static async Task<Stream> AuthenticateClientAsync(Stream inner, string host, string thumbprint, CancellationToken token)
    {
        var ssl = new SslStream(inner, leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            // 지문이 맞는 인증서 하나만 통과시킨다. 이름도 사슬도 보지 않는 대신 그 하나를 정확히 요구한다.
            RemoteCertificateValidationCallback = (_, certificate, _, _) => CertificatePin.Matches(certificate, thumbprint),
        }, token);
        return ssl;
    }
```
*`SharedProtocol/InternalSecurity.cs:108-119`*

99행의 콜백이 지문만 본다. 그래서 개발 환경에서 **CA를 신뢰 저장소에 넣을 필요가 없다.** 대가는 인증서를 바꿀 때마다 양쪽 설정을 같이 바꿔야 하는 운영 부담이다.

개발용 인증서는 스크립트가 만든다.

```powershell
$certificate = New-SelfSignedCertificate `
    -Subject $Subject `
    -DnsName "127.0.0.1", "localhost" `
    -KeyAlgorithm RSA `
    -KeyLength 2048 `
    -NotAfter (Get-Date).AddYears(2) `
    -CertStoreLocation "Cert:\CurrentUser\My" `
    -KeyExportPolicy Exportable
```
*`tools/local/New-DevCertificate.ps1:40-47`*

RSA 2048비트, 유효 2년, 자체 서명이다. 같은 스크립트의 매개변수 기본값은 PFX 암호 `mmorpg-dev`다(17행). **개발 전용 값**이고 PFX는 `.local-data/certs/`에 생기며 이 폴더는 `.gitignore`에 있다. 저장소를 훑어 보니 커밋된 PFX·PEM·개인키는 없었다. 다만 이 암호를 쓰는 스크립트가 여러 개(`Start-Servers.ps1`, `Invoke-GatewayHandoverCheck.ps1`, `Invoke-AutoScale.ps1` 등)라서, **상용 배포에 이 값이 새어 들어가지 않도록** 배포 매니페스트는 `${MMORPG_CLIENT_LINK_CERT_PASSWORD}`처럼 환경변수 자리표시자만 둔다.

### 34.4.6 Gateway ↔ Field 링크: 단방향 TLS와 응용 계층 키

Gateway와 Field는 상시 TCP 링크를 맺는다. 이 링크는 **TLS 안에서 다시 인증**한다.

```csharp
                if (_certificate is not null) stream = await InternalTls.AuthenticateServerAsync(raw, _certificate, token);
                var session = new LinkSession(stream, string.Empty);
                if (!await session.Receive.ReadFrameAsync(stream, token)) return;
                var hello = PacketHeader.ReadId(session.Receive.Frame.Span) != (ushort)InternalFieldPacketId.GatewayHello
                    ? null : MemoryPackSerializer.Deserialize<GatewayHello>(session.Receive.Frame.Span);
                if (hello is null || hello.ProtocolVersion != 1 || hello.WorldId != _options.WorldId || hello.MapDataVersion != MapCatalog.MapDataVersion
                    || !_acceptedKeys.Matches("gateway", hello.InternalKey) || !Guid.TryParseExact(hello.GatewayInstanceId, "N", out _)) return;
```
*`FieldServer/Networking/FieldGameServer.cs:51-57`*

- 51행: Field가 인증서를 보여 준다. Gateway가 지문으로 알아본다(34.4.5의 콜백). `AuthenticateServerAsync`는 `ClientCertificateRequired = false`라 **Field는 Gateway의 인증서를 요구하지 않는다**(`SharedProtocol/InternalSecurity.cs:86`).
- 53~57행: 그 대신 Gateway의 첫 프레임 `GatewayHello`에 든 **내부 키**를 본다. 키는 `"gateway"` 역할로 고정되어 있고(`_acceptedKeys.Matches("gateway", …)`), 월드 번호·맵 데이터 버전·GUID 형식도 함께 본다. 하나라도 맞지 않으면 응답 없이 연결을 닫는다.

mTLS(양쪽 인증서)로 가지 않은 대신 "TLS로 서버를 확인하고, 안에서 키로 클라이언트를 확인"하는 단순한 구성이다. 키가 TLS 터널 안에서 오가므로 도청되지 않는다. 상용이라면 사내 CA의 인증서로 양방향 인증하고 회전 절차를 둔다([보안 문서](../../docs/security.md) 3.2절).

### 34.4.7 서버 간 HTTP: 쌍별 키와 역할 제한

서버끼리 HTTP로 부르는 내부 API는 **호출자가 누구인지(역할)와 그 역할의 키**를 모두 내밀게 한다.

```csharp
    public static bool KeyMatches(string? presented, string? expected)
    {
        if (string.IsNullOrEmpty(expected)) return false;
        Span<byte> presentedHash = stackalloc byte[32];
        Span<byte> expectedHash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(presented ?? string.Empty), presentedHash);
        SHA256.HashData(Encoding.UTF8.GetBytes(expected), expectedHash);
        return CryptographicOperations.FixedTimeEquals(presentedHash, expectedHash);
    }
```
*`SharedProtocol/InternalSecurity.cs:36-44`*

키를 SHA-256으로 먼저 해시한 뒤 상수 시간으로 비교한다. 해시를 거치면 두 값의 **길이가 같아지므로** 길이 차이가 시간으로 새지 않는다. 받는 쪽 꾸러미는 역할마다 키를 여럿 가질 수 있다(회전 중에는 둘).

```csharp
    public bool Matches(string? presented)
    {
        var matched = false;
        foreach (var key in _keys) matched |= InternalSecurity.KeyMatches(presented, key);
        return matched;
    }
```
*`SharedProtocol/InternalKeyRing.cs:33-38`*

```csharp
    /// <summary>이 역할이 내민 키가 맞는가. 모르는 역할이거나 키가 다르면 false 다.</summary>
    public bool Matches(string? callerRole, string? presentedKey)
        => !string.IsNullOrWhiteSpace(callerRole)
        && _byCaller.TryGetValue(callerRole, out var keys)
        && keys.Matches(presentedKey);

    /// <summary>
    /// 받아들일 키가 하나도 없으면 기동을 멈춘다. 빈 꾸러미로 뜬 서버는 모든 내부 호출을 거절하는데,
    /// 그 증상은 "왜인지 아무도 나에게 오지 않는다"라 원인을 찾는 데 오래 걸린다.
    /// </summary>
    public InternalKeyRing RequireCallers(string configurationPath, params string[] expected)
    {
        var missing = expected.Where(role => !_byCaller.ContainsKey(role)).ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException($"{configurationPath} is missing keys for: {string.Join(", ", missing)}.");
        return this;
    }
```
*`SharedProtocol/InternalKeyRing.cs:74-90`*

- 36행: **일치해도 반복을 멈추지 않는다**(`|=`). 첫째 키에서 맞았다는 사실이 시간으로 새지 않게 하려는 것이다.
- 75~78행: 역할이 비었거나 모르면 거절한다. 역할만 밝히고 아무 키나 내밀면 그 역할의 키 꾸러미와 비교되므로 통과하지 못한다.
- 84~90행: 받아들일 키가 하나도 없으면 **기동을 멈춘다.** 빈 꾸러미로 뜬 서버는 모든 호출을 거절하는데, 그 증상("왜인지 아무도 오지 않는다")은 원인을 찾기 어렵다.

키가 맞더라도 **아무 경로나 부를 수 있는 것은 아니다.** DBWorker는 특권 경로의 호출 역할을 좁힌다.

```csharp
    bool Authorized(HttpRequest request) => options.AcceptedKeys.Matches(
        request.Headers[InternalSecurity.CallerHeader], request.Headers[InternalSecurity.KeyHeader]);
    // 키가 맞아도 아무 경로나 부를 수 있으면 안 된다. 인터넷에 노출된 Gateway 하나가 탈취되었을 때
    // 아이템 지급·캐릭터 이관·캐릭터 생성·삭제·우편 발송까지 번지지 않게, 특권 경로는 부를 수 있는 역할을 좁힌다.
    bool AllowedFor(HttpRequest request)
    {
        string caller = request.Headers[InternalSecurity.CallerHeader].ToString();
        if (caller == InternalSecurity.OperatorRole) return true;
        if (request.Path.StartsWithSegments("/internal/gm") || request.Path.StartsWithSegments("/internal/characters"))
            return caller == "character-info";
        if (request.Path.StartsWithSegments("/internal/mail/send")) return false;
        return true;
    }
    app.Use(async (context, next) =>
    {
        if (!context.Request.Path.StartsWithSegments("/internal")
            || !HttpMethods.IsPost(context.Request.Method))
        {
            await next();
            return;
        }

        if (!Authorized(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!AllowedFor(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
```
*`DBWorkerServer/Program.cs:92-124`*

- 92~93행: `Authorized`가 역할+키를 본다. 실패하면 401이다(114~118행).
- 96~104행: `AllowedFor`가 **키가 맞는 호출자 중에서** 경로를 좁힌다. `ops`는 모든 경로를 부를 수 있고(99행), `/internal/gm`(아이템 지급·캐릭터 이관)과 `/internal/characters`(생성·삭제)는 `character-info`만(100~101행), `/internal/mail/send`는 `ops`만(102행) 부를 수 있다. 통과하지 못하면 **403**이다(120~124행). 401은 "누구인지 모르겠다", 403은 "누구인지는 알지만 이 경로는 안 된다"이다.
- 107~108행: **POST인 `/internal` 요청만 인증 대상이다.** 지금은 `/internal` 아래에 `MapGet`이 하나도 없어서(검색으로 확인) 문제가 없지만, 누군가 GET 내부 경로를 추가하면 **인증 없이 열린다.** 안전한 쪽으로 실패하는 구조(경로 전체를 막고 예외를 허용)가 더 낫다. 34.12에 올렸다.

```mermaid
flowchart TD
  R["내부 요청 도착<br/>POST /internal/..."] --> A{"X-Internal-Caller가<br/>알려진 역할이고<br/>키가 그 역할의 꾸러미와 맞나"}
  A -->|아니오| U["401 Unauthorized"]
  A -->|예| P{"역할이 ops인가"}
  P -->|예| OK["통과"]
  P -->|아니오| Q{"경로가 gm 또는 characters면 character-info만<br/>mail/send는 ops만"}
  Q -->|허용 안 됨| F["403 Forbidden"]
  Q -->|허용| OK
```

키를 바꿀 때는 받는 쪽이 두 키를 동시에 받아들이게 하는 것이 요령이다. 이 구조가 전부 동시에 재시작하지 않는 회전을 가능하게 한다. 운영 절차는 [33장](ch33-deploy-shutdown-backup.md)에 맡기고, 키가 어떻게 겹치는지만 그림으로 둔다.

```mermaid
flowchart LR
  S0["평소<br/>받는 쪽 K1<br/>부르는 쪽 K1"] --> S1["① 더한다<br/>받는 쪽 K2,K1<br/>부르는 쪽 K1"]
  S1 --> S2["② 옮긴다<br/>받는 쪽 K2,K1<br/>부르는 쪽 K2"]
  S2 --> S3["③ 뺀다<br/>받는 쪽 K2<br/>부르는 쪽 K2"]
```

세 걸음 어디에도 "전부 동시에"가 없다. `InternalKeyRingTests`가 이 계약(역할마다 다른 키, 역할 미표시 거절, 회전 중 새 키와 옛 키 동시 통과, 부르는 쪽은 맨 앞 키, 키가 없으면 기동 중단)을 지킨다.

### 34.4.8 키의 실제 범위: 코드와 배포가 같은 모양으로 나뉘었다

쌍별 키의 목적은 **한 곳이 뚫려도 그 한 쌍만 잃는 것**이다. 아래 그림의 왼쪽이 코드가 의도한 범위이고, 오른쪽이 **고치기 전** 배포 매니페스트가 실제로 프로세스에 준 범위다. 책이 처음 읽었을 때 이 둘이 어긋났고(★★★), 저장소가 그 뒤 매니페스트를 고쳤다. 이 절은 어긋남이 어떻게 생겼고 어떻게 고쳐졌고 무엇이 남았는지를 차례로 적는다.

![내부 키의 범위: 코드가 의도한 쌍별 분리와, 고치기 전 배포 매니페스트가 모든 프로세스 환경에 모든 키를 넣던 상태의 비교](../images/ch34-key-scope.svg)

#### 고치기 전: 코드는 나누었는데 배포가 합쳤다

코드는 키를 `Gateway:DbWorkerInternalKey`(부르는 쪽)와 `DBWorker:InternalKeys:gateway`(받는 쪽)처럼 따로 읽는다. 문제는 **누가 그 설정을 환경에 넣는가**였다. 책이 처음 읽은 배포 매니페스트는 모든 키를 공통 `Environment` 블록 하나에 두었다.

```json
    "CharacterInfo__InternalKeys__login": "${MMORPG_KEY_LOGIN_TO_CHARACTER_INFO}",
    "DBWorker__InternalKeys__character-info": "${MMORPG_KEY_CHARACTER_INFO_TO_DB_WORKER}",
    "DBWorker__InternalKeys__gateway": "${MMORPG_KEY_GATEWAY_TO_DB_WORKER}",
    "DBWorker__InternalKeys__field": "${MMORPG_KEY_FIELD_TO_DB_WORKER}",
    "DBWorker__InternalKeys__npc": "${MMORPG_KEY_NPC_TO_DB_WORKER}",
    "DBWorker__InternalKeys__ops": "${MMORPG_INTERNAL_KEY}",
    "CharacterInfo__InternalKeys__ops": "${MMORPG_INTERNAL_KEY}",
    "Field__InternalKeys__gateway": "${MMORPG_KEY_GATEWAY_TO_FIELD}",
    "Field__InternalKeys__ops": "${MMORPG_INTERNAL_KEY}",
    "Gateway__InternalKeys__ops": "${MMORPG_INTERNAL_KEY}",
    "NPC__InternalKeys__ops": "${MMORPG_INTERNAL_KEY}",
    "Login__InternalKeys__ops": "${MMORPG_INTERNAL_KEY}",

    "Ops__ApiKey": "${MMORPG_OPS_KEY}"
```
*고치기 전 `deployment.json`의 공통 `Environment` 블록(`b0c0135`의 48~61행). 지금의 파일에는 없다.*

그리고 배포 스크립트는 이 공통 환경을 **모든 프로세스에 복제해** 입혔다. 공통 `Environment` 블록(`$commonEnvironment`)의 복제본에 프로세스별 값을 덮어쓸 뿐이었다.

```powershell
        $environment = $commonEnvironment.Clone()
        foreach ($entry in (ConvertTo-Hashtable $process.Environment).GetEnumerator()) {
            $environment[$entry.Key] = $entry.Value
        }
```
*고치기 전 `Start-Deployment.ps1`의 103~106행. 지금의 파일에서는 서비스 블록이 한 겹 끼어 있다(아래).*

여섯 서버 어느 프로세스든 **다른 쌍의 키와 `ops` 키와 운영 API 키(`Ops__ApiKey`)를 환경에 모두 갖는 것**이다. 로컬 실행도 같았다. `Get-InternalKeyEnvironment.ps1`이 기본 키 하나에서 쌍별 키를 유도하고, `Start-Servers.ps1`이 한 환경에서 모든 프로세스를 띄운다. 결과는 이랬다. 인터넷에 직접 닿는 Gateway가 탈취돼 **자기 프로세스의 환경변수를 읽을 수 있게 되면**,

- `ops` 키(`Gateway__InternalKeys__ops`와 같은 값)로 `X-Internal-Caller: ops`를 내밀 수 있었다. DBWorker는 `ops`에게 **모든 경로**를 열어 둔다(99행). `/internal/gm/item`으로 아이템을 지급하고 `/internal/mail/send`로 우편을 보낼 수 있다.
- `Ops__ApiKey`로 Login의 `/ops/*`를 부를 수 있었다(행위자 이름은 마음대로 댈 수 있다. 34.9).

보안 문서의 "인터넷에 직접 노출된 Gateway 하나가 탈취되어도 그 키로 아이템을 찍어 낼 수 없게 하기 위해서다"라는 문장은 **`gateway→db-worker` 키 하나에 대해서만** 참이었다. 코드의 분리는 올바른데, 분리가 효력을 가지려면 **프로세스마다 자기에게 필요한 키만** 환경에 넣어야 한다. 이것을 실제 프로세스를 띄워 확인하지는 않았다. 매니페스트와 스크립트를 읽고 도출한 결론이었다.

#### 고친 뒤: 키를 서비스 블록으로 옮겼다

저장소는 고치는 방향을 그대로 따랐다. 키를 **프로세스(서비스)별 `Environment`**로 옮겼다. 지금의 `deployment.json`에서 공통 `Environment` 블록에는 Redis 주소와 데이터 폴더뿐이고 비밀 키가 하나도 없다. 키는 `Services.<이름>.Environment`에 있다. Gateway의 블록이다.

```json
    "gateway": {
      "Assembly": "GatewayServer.dll",
      "Environment": {
        "Gateway__DbWorkerInternalKey": "${MMORPG_KEY_GATEWAY_TO_DB_WORKER}",
        "Gateway__FieldInternalKey": "${MMORPG_KEY_GATEWAY_TO_FIELD}",
        "Gateway__InternalKeys__ops": "${MMORPG_SHUTDOWN_KEY_GATEWAY}",
        "ClientLink__CertificatePath": "${MMORPG_CLIENT_LINK_CERT}",
        "ClientLink__CertificatePassword": "${MMORPG_CLIENT_LINK_CERT_PASSWORD}",
        "Gateway__TicketSigningKey": "${MMORPG_KEY_TICKET_SIGNING}",
        "Gateway__OpsBusKey": "${MMORPG_KEY_OPS_BUS}",
        "Gateway__GatewayBusKey": "${MMORPG_KEY_GATEWAY_BUS}"
      }
    },
```
*`tools/deploy/deployment.json:58-70`*

배포 스크립트는 이제 공통 환경을 복제한 뒤 **서비스 블록, 프로세스 블록 순서로** 덮어쓴다.

```powershell
        $environment = $commonEnvironment.Clone()
        # 키는 그 서비스에 필요한 것만 받는다. 공통 환경에 두면 프로세스 하나가 뚫렸을 때 모든 키가 같이 샌다.
        foreach ($entry in (ConvertTo-Hashtable $service.Environment).GetEnumerator()) {
            $environment[$entry.Key] = $entry.Value
        }
        foreach ($entry in (ConvertTo-Hashtable $process.Environment).GetEnumerator()) {
            $environment[$entry.Key] = $entry.Value
        }
```
*`tools/deploy/Start-Deployment.ps1:106-113`*

108~110행의 주석이 이유를 말한다. 키는 그 서비스에 필요한 것만 받는다. 공통 환경에 두면 프로세스 하나가 뚫렸을 때 모든 키가 같이 샌다. 서비스별로 무엇이 들어가는지를 표로 모으면 이렇다(`deployment.json`의 `Services` 블록).

| 서비스 | 부르는 쪽으로 가진 키 | 받는 쪽으로 가진 키 | 종료 키 | 그 밖의 비밀 |
| --- | --- | --- | --- | --- |
| Login | CharacterInfo를 부르는 키 | — | `MMORPG_SHUTDOWN_KEY_LOGIN` | `Ops__ApiKey`, 서명 키 둘(티켓, 운영 명령) |
| CharacterInfo | DBWorker를 부르는 키 | Login이 부르는 키 | `…_CHARACTER_INFO` | — |
| DBWorker | — | CharacterInfo·Gateway·Field·NPC가 부르는 키 넷 | `…_DB_WORKER` | — |
| Field | DBWorker를 부르는 키 | Gateway가 부르는 키 | `…_FIELD` | — |
| Gateway | DBWorker·Field를 부르는 키 둘 | — | `…_GATEWAY` | 서명 키 셋, 클라이언트 링크 인증서 |
| NPCServer | DBWorker를 부르는 키 | — | `…_NPC` | — |

Gateway가 탈취돼 환경변수를 읽는 상황을 다시 그려 보자. 얻는 것은 `gateway→db-worker`, `gateway→field` 키와 Gateway **자신의** 종료 키, 서명 키 셋, 인증서 비밀번호다. 얻지 못하는 것은 `ops` 역할로 DBWorker 전 경로를 여는 키(DBWorker의 `ops` 키는 DBWorker 환경에만 있다), `character-info→db-worker` 키(아이템 지급·캐릭터 이관), 운영 API 키다. 보안 문서의 문장이 이제 `gateway→db-worker` 키 하나가 아니라 **구조 전체로** 참이 되었다. 종료(ops) 키도 서비스마다 다르다. 한 서비스의 종료 키가 새도 다른 서비스의 `/internal/shutdown`은 열리지 않는다(33장 33.7).

**남은 한계.**

- **DBWorker의 `AllowedFor`는 그대로다.** `ops` 역할은 지금도 DBWorker의 **모든 경로**를 부를 수 있다(`DBWorkerServer/Program.cs`의 99행). 달라진 것은 그 키가 DBWorker 전용이 되어 Gateway 침해로는 얻을 수 없다는 점뿐이다. 운영 키가 새면 DBWorker 전 경로가 열리는 코드는 그대로이므로, `ops`에게 서버 종료 같은 좁은 경로만 주는 것이 다음 걸음이다.
- **운영 도구를 돌리는 머신은 여섯 종료 키를 모두 가진다.** 키를 쪼갠 효과는 서버 쪽에 있고, 운영 머신은 여전히 가장 센 자리다.
- **로컬 개발 스크립트는 하나의 키를 쓴다.** `Get-InternalKeyEnvironment.ps1`이 종료 키 하나를 모든 서버에 준다. 개발 편의이고 배포 경로와 다르다.
- **비밀 저장소 연동이 없다.** 키 값은 배포 머신의 환경변수에서 읽는다. 프로세스마다 다른 값을 주입하는 일은 Vault·KMS 같은 저장소의 몫이다.
- 이 수정을 확인한 방법은 매니페스트와 스크립트를 읽은 것이다. 이 장은 고친 매니페스트로 서버를 띄워 프로세스 환경을 직접 열어 보지는 않았다.

### 34.4.9 Redis에 올라가는 값: 서명으로 위조를 막는다

Redis는 신뢰의 뿌리다(34.11.1). 서버들은 Redis에 있는 티켓과 운영 명령을 "Login이나 Gateway가 만든 것"으로 믿는다. 책이 처음 읽은 코드에서는 Redis에 쓸 수 있는 쪽이 티켓을 만들어 넣거나 운영 명령 채널에 명령을 흘리면 그대로 통했다. 저장소는 **값에 HMAC 서명을 붙이는 것**으로 이를 막았다. 중심은 새 클래스 하나다.

```csharp
public sealed class MessageSigner
{
    private const int SignatureLength = 64;

    /// <summary>발행 시각과 받은 시각의 허용 차이. 서버 시계 오차보다 크고 재생 기억을 오래 쥐지 않을 만큼 짧게 잡았다.</summary>
    public static readonly TimeSpan FreshnessWindow = TimeSpan.FromSeconds(60);

    private readonly byte[][] _keys;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, long> _seenNonces = new();

    public MessageSigner(string key, TimeProvider? time = null)
    {
        _keys = (key ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Encoding.UTF8.GetBytes).ToArray();
        if (_keys.Length == 0) throw new ArgumentException("Signing key is required.", nameof(key));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>서명(소문자 16진수 64자)만 돌려준다. 첫 키로 만든다.</summary>
    public string Sign(string payload) => Sign(_keys[0], payload);

    /// <summary>꾸러미의 어느 키로 만든 서명이든 맞으면 true다. 모든 키를 끝까지 비교해 몇 번째 키인지 시간으로 새지 않게 한다.</summary>
    public bool Verify(string payload, string? signature)
    {
        if (signature is not { Length: SignatureLength }) return false;
        var presented = Encoding.UTF8.GetBytes(signature);
        var matched = false;
        foreach (var key in _keys)
            matched |= CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Sign(key, payload)), presented);
        return matched;
    }

    /// <summary>"서명.시각|번호|본문" 모양으로 만든다. Pub/Sub 메시지에 쓴다. 서명은 "시각|번호|본문" 전체에 건다.</summary>
    public string Wrap(string payload)
    {
        var body = $"{_time.GetUtcNow().ToUnixTimeMilliseconds()}|{Guid.NewGuid():N}|{payload}";
        return Sign(body) + "." + body;
    }

    /// <summary>서명이 맞고, 시각이 신선하고, 처음 보는 메시지일 때만 본문을 꺼낸다.</summary>
    public bool TryUnwrap(string message, out string payload)
    {
        payload = string.Empty;
        if (message.Length <= SignatureLength + 1 || message[SignatureLength] != '.') return false;
        var body = message[(SignatureLength + 1)..];
        if (!Verify(body, message[..SignatureLength])) return false;

        var parts = body.Split('|', 3);
        if (parts.Length != 3 || !long.TryParse(parts[0], out var issuedMs)) return false;
        var nowMs = _time.GetUtcNow().ToUnixTimeMilliseconds();
        if (Math.Abs(nowMs - issuedMs) > FreshnessWindow.TotalMilliseconds) return false;

        ForgetExpiredNonces(nowMs);
        if (!_seenNonces.TryAdd(parts[1], issuedMs)) return false;
        payload = parts[2];
        return true;
    }

    // 창을 벗어난 번호는 어차피 시각 검사에서 거절되므로 기억할 필요가 없다. 받을 때마다 오래된 것을 치운다.
    private void ForgetExpiredNonces(long nowMs)
    {
        foreach (var (nonce, issuedMs) in _seenNonces)
            if (nowMs - issuedMs > FreshnessWindow.TotalMilliseconds) _seenNonces.TryRemove(nonce, out _);
    }

    private static string Sign(byte[] key, string payload)
        => Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
}
```
*`SharedProtocol/MessageSigner.cs:28-96`*

- 서명은 본문의 HMAC-SHA256을 소문자 16진수 64자로 쓴 것이다(`Sign`). 확인은 `FixedTimeEquals`로 상수 시간에 한다(`Verify`).
- Pub/Sub 메시지는 `서명.시각|번호|본문` 모양으로 감싼다(`Wrap`). 서명은 `시각|번호|본문` 전체에 건다. 받는 쪽은 `TryUnwrap`으로 풀고, 서명이 없거나 틀리거나, 시각이 60초 허용 오차 밖이거나, 이미 본 번호면 `false`다. 티켓은 감싸지 않고 본문 뒤에 `|서명`을 붙인다(34.3.5).
- 키가 비어 있으면 생성자가 던진다. 키 없이 서명하는 일은 없다. 키 설정은 쉼표로 이은 꾸러미다(`"서명 키,겹침 동안 더 받는 키"`). 서명은 첫 키로, 확인은 모든 키로 한다.

무엇을 누가 서명하고 누가 확인하는지 표로 모은다.

| 값 | 서명하는 쪽 | 확인하는 쪽 | 설정 키 | 틀리면 |
| --- | --- | --- | --- | --- |
| 입장 티켓(`field-ticket:` 값) | Login `RedisStore.IssueFieldTicketAsync` | Gateway `RedisTokenStore.TryParseTicket` | `TicketSigningKey` | 소비한 티켓이 무효로 처리되어 입장 거절 |
| 운영 Pub/Sub 명령 | Login `OpsRedisStore.PublishAsync` | Gateway `OpsSubscriber` | `OpsBusKey` | 경고 로그 뒤 무시 |
| 채팅 방송 | Gateway `ChatHandler` | Gateway `ChatSubscriber` | `GatewayBusKey` | 경고 로그 뒤 무시 |
| 파티 방송 | Gateway `PartyStore`(발행) | Gateway `PartySubscriber` | `GatewayBusKey` | 경고 로그 뒤 무시 |

설정 키는 Login에서는 `Security:TicketSigningKey`·`Security:OpsBusKey`, Gateway에서는 `Gateway:TicketSigningKey`·`OpsBusKey`·`GatewayBusKey`다. 둘 다 **없으면 기동을 거부한다**. Login은 `Program.cs`의 53~54행, Gateway는 `GatewayOptions.Validate`의 127~128행이다. 로컬에서는 `Get-InternalKeyEnvironment.ps1`이 기본 키에서 세 키를 유도하고(`login->gateway:field-ticket`, `login->gateway:ops-bus`, `gateway->gateway:bus`), 배포에서는 `MMORPG_KEY_TICKET_SIGNING`, `MMORPG_KEY_OPS_BUS`, `MMORPG_KEY_GATEWAY_BUS`가 서비스 블록으로 들어간다(34.4.8). Gateway의 확인 쪽을 보자.

```csharp
    private static bool TryParseTicket(string value, MessageSigner signer, out FieldTicket ticket)
    {
        ticket = null;
        var parts = value.Split('|');
        // 마지막 조각은 Login이 붙인 서명이다. Redis에 쓸 수 있는 쪽이 만든 티켓은 여기서 걸러진다.
        if (parts.Length != 8 || !signer.Verify(string.Join('|', parts[..7]), parts[7])
            || !long.TryParse(parts[0], out var accountId) || !long.TryParse(parts[2], out var characterId) || !int.TryParse(parts[3], out var worldId)
            || !int.TryParse(parts[4], out var channelId) || !int.TryParse(parts[5], out var mapId) || accountId <= 0 || characterId <= 0 || worldId <= 0 || channelId <= 0 || mapId <= 0) return false;
        try { ticket = new(accountId, characterId, Encoding.UTF8.GetString(Convert.FromBase64String(parts[6])), worldId, channelId, mapId); return !string.IsNullOrWhiteSpace(ticket.NickName); }
        catch (FormatException) { return false; }
    }
```
*`GatewayServer/Redis/RedisTokenStore.cs:108-118`*

113행이 핵심이다. 일곱 조각이던 티켓이 이제 **여덟 조각**이어야 하고, 앞 일곱 조각의 서명이 마지막 조각과 맞아야 한다. 주석대로 Redis에 쓸 수 있는 쪽이 만든 티켓은 여기서 걸러진다. 운영 명령은 이렇게 걸러진다.

```csharp
    private void HandleCore(ChannelMessage message)
    {
        OpsCommand command;
        // 서명이 없거나 틀린 명령은 Redis에 쓸 수 있는 누군가가 만든 것이다. 실행하지 않는다.
        if (!_signer.TryUnwrap(message.Message.ToString(), out var payload)) { logger.LogWarning("Ops command had an invalid signature and was ignored."); return; }
        try { command = JsonSerializer.Deserialize<OpsCommand>(payload); }
        catch (JsonException exception) { logger.LogWarning(exception, "Ops command was not valid JSON."); return; }
        if (command is null) return;
        // WorldId 0은 전 월드다. 그 외에는 자기 월드의 명령만 실행한다.
        if (command.WorldId != 0 && command.WorldId != options.WorldId) return;
```
*`GatewayServer/Handlers/OpsSubscriber.cs:61-70`*

64~65행이 새로 들어온 확인이다. 서명이 없거나 틀린 명령은 실행하지 않고 경고만 남긴다. 구현 검사 `VerifyRedisValueSigning`이 이 계약을 지킨다. 서명한 메시지는 풀리고, 서명이 없는 메시지, 다른 키로 서명한 메시지, 끝 글자를 바꾼 메시지는 모두 거절된다. 이 검사는 `MessageSigner`만 시험한다. 각 구독자가 실제로 `TryUnwrap`을 부르는지는 시험하지 않는다.

**남은 한계.** 서명은 위조를 막는 것이지 모든 Redis 값을 지키는 것이 아니다. (아래 두 항목은 고쳐졌고, 대칭 키와 서명하지 않는 값만 남았다.)

- **고쳐짐: 키 회전 겹침.** `MessageSigner`가 서버 간 HTTP의 `InternalKeySet`과 같은 쉼표 꾸러미(`"새키,옛키"`)를 받는다. 서명은 첫 키로, 확인은 모든 키로 한다(키마다 끝까지 비교해 몇 번째 키인지 시간으로 새지 않게 한다). 티켓·운영 명령(Login이 서명하고 Gateway가 확인)은 Gateway에 새 키를 더하고 -> Login을 새 키로 바꾸고 -> Gateway에서 옛 키를 뺀다. 채팅·파티 방송(Gateway끼리 서명하고 확인)은 서명 키가 같은 설정이라 전 Gateway를 `"옛키,새키"` -> `"새키,옛키"` -> `"새키"` 세 걸음으로 바꾼다. 절차는 운영 런북 6절에 있고 `MessageSignerTests`가 겹침과 겹침 종료를 확인한다.
- **고쳐짐: 방송의 재생 방지.** `Wrap`은 서명되는 본문 안에 발행 시각과 한 번만 쓰는 번호(nonce)를 담는다(`서명.시각|번호|본문`). `TryUnwrap`은 시각이 60초 허용 오차를 벗어난 메시지와 이미 본 번호의 메시지를 거절한다. 가로챈 메시지를 다시 발행해도 실행되지 않는다. **남은 한계**: 본 번호의 기억이 프로세스 메모리라 재시작 직후 60초 안에는 재생 한 번이 통할 수 있고, 서버 시계가 60초 넘게 어긋나면 정상 메시지도 거절되므로 시계 동기화가 전제다. 티켓은 서명 뒤에 일회용 소비(Lua)가 따로 막는다.
- **대칭 키라 확인하는 쪽도 서명할 수 있다.** 티켓과 운영 명령의 확인 키를 Gateway가 갖는데, 같은 키로 서명도 만들 수 있다. 침해된 Gateway는 티켓과 운영 명령을 위조할 수 있다. Login만 서명하게 하려면 비대칭 서명(Login만 개인키)이 필요하다.
- **서명하지 않는 값이 남아 있다(의도적으로 남김).** 로그인 토큰 해시를 담은 `login:{계정}`, 계정 lease와 `login-generation`, 파티 상태 키, 점검 상태 키, 인계 기록은 서명 대상이 아니다. Redis에 **쓸** 수 있는 쪽은 여전히 이 값들을 바꿀 수 있다. 서명은 "티켓·운영 명령·방송"이라는 가장 위험한 세 길만 닫았다. 이 값들은 소유자 토큰·TTL·Lua 비교로 서로 경합하는 상태 값이라, 서명(변하지 않는 값에 붙이는 도장)으로 지킬 수 없다. 지키려면 Redis ACL로 쓰기 권한을 서버 계정별로 나누고 네트워크를 격리해야 하고, 그것은 이 저장소의 코드 바깥(배포 환경)이다.

---

## 34.5 코드 따라가기 3: 입력 검증 일람

### 34.5.1 문 앞의 사다리

14장은 이동 입력 하나가 거치는 검사를 따라갔다. 이 절은 그 시야를 **모든 패킷**으로 넓힌다. Gateway에 바이트가 도착하면 아래 순서로 걸러진다. 순서가 곧 설계다. 계산이 싼 검사가 앞에 서고, 한 번 걸리면 뒤의 비싼 일(Field, DB)은 일어나지 않는다.

```mermaid
flowchart TD
  A["프레임 도착"] --> B{"헤더의 길이가<br/>6 이상 8,214 이하인가"}
  B -->|아니오| X["연결 종료"]
  B -->|예| C{"봉인 해제에 성공하나<br/>(손교환 전이면 손교환 요청만)"}
  C -->|아니오| X
  C -->|예| D{"내부 전용 ID<br/>(8000 이상)인가"}
  D -->|예| X
  D -->|아니오| E{"세션 토큰 버킷에<br/>토큰이 있나"}
  E -->|없음| F["조용히 버림<br/>(60초 안 위반 200회면 종료)"]
  E -->|있음| G{"처리기가 있는<br/>패킷 ID인가"}
  G -->|아니오| X
  G -->|예| H["처리기의 검사<br/>버전, 사용자, 활성 입장, 범위<br/>역직렬화 예외면 종료"]
  H --> I["Field로 전달<br/>순번, 빈도, 사거리, 쿨다운을 다시 검사"]
```

첫 관문은 프레임 길이다.

```csharp
    protected override int GetBodyLengthFromHeader(ReadOnlySequence<byte> header)
    {
        Span<byte> buffer = stackalloc byte[PacketHeader.Size];
        header.CopyTo(buffer);

        var totalSize = BinaryPrimitives.ReadUInt16LittleEndian(
            buffer.Slice(PacketHeader.MemoryPackStartPos, 2));

        // 헤더 크기보다 작은 TotalSize는 손상된 헤더다. 음수를 돌려주면 SuperSocketLite 의
        // ValidateBodyLength 가 필터를 오류 상태로 만들고 세션을 끊는다 — 프레이밍이 어긋난 채 계속 읽지 않는다.
        //
        // 상한이 봉인된 프레임 기준이다. 봉인은 안쪽 프레임에 헤더 6바이트와 인증 태그 16바이트를
        // 더하므로, 상한을 안쪽 기준으로 두면 가장 큰 시야 패킷이 봉인되는 순간 프레이밍이 무너진다.
        if (totalSize < PacketHeader.Size || totalSize > SecureFrame.MaxSize)
            return -1;

        return totalSize - PacketHeader.Size;
    }
```
*`GatewayServer/Networking/PacketReceiveFilter.cs:20-37`*

`GetBodyLengthFromHeader`는 헤더가 말하는 전체 길이를 읽는다. 헤더보다 작거나(`totalSize < PacketHeader.Size`) 봉인된 프레임의 최대치(`SecureFrame.MaxSize` = 8,192+22 = 8,214)를 넘으면 `-1`을 돌려주고, 프레임워크가 필터를 오류 상태로 만들며 세션을 끊는다(28~30행 주석). **길이를 믿고 그만큼 메모리를 잡기 전에** 상한을 본다. 길이 필드는 클라이언트가 쓰는 값이기 때문이다. 직접 확인했다. 길이 60,000인 헤더와 길이 3인 헤더를 보내자 모두 접속이 곧바로 끊겼다(접속 해제 사유 `ProtocolError`).

봉인 해제와 손교환 전 패킷 거절은 34.4.4에서 봤다. 그 아래 `PacketDispatcher`의 샤드 스레드가 다음을 본다.

```csharp
            try
            {
                var id = PacketHeader.ReadId(packet.Data);

                // 내부 전용 ID를 네트워크로 보낸 위조 패킷.
                if (!packet.IsInternal && id >= PacketIdRange.InternalStart)
                {
                    _logger.LogWarning("내부 전용 패킷 위조 Id={PacketId} Session={SessionId} — 종료", id, packet.SessionId);
                    _connections.Close(packet.SessionId);
                    continue;
                }

                // 유입 제한은 처리기 앞에서 본다. 여기서 버리면 Field 게임 루프와 DB까지 가는 비용이 아예 없다.
                if (!packet.IsInternal && !_rateLimiter.Allow(packet.SessionId, id))
                {
                    if (_rateLimiter.ShouldClose(packet.SessionId)) _connections.Close(packet.SessionId);
                    continue;
                }

                if (_handlers.TryGetValue(id, out var handler))
                {
                    handler(packet);
                    _metrics.PacketProcessed();
                    // 접속이 끊긴 세션의 버킷은 여기서 버린다. 처리기가 먼저 정리를 끝낸 뒤라야 안전하다.
                    if (id == (ushort)InternalPacketId.ClientDisconnected) _rateLimiter.Forget(packet.SessionId);
                }
                else
                {
                    // 게이트웨이가 모르는 ID = 프로토콜 위반. 방치하지 않고 끊는다.
                    _logger.LogWarning("처리기가 없는 패킷 Id={PacketId} Session={SessionId} — 종료", id, packet.SessionId);
                    _connections.Close(packet.SessionId);
                }
            }
            catch (Exception ex)
            {
                // 예외가 난 세션은 처리 상태를 신뢰할 수 없다. 종료가 가장 안전한 복구다.
                _logger.LogError(ex, "패킷 처리 중 예외 — 세션 {SessionId} 종료", packet.SessionId);
                _connections.Close(packet.SessionId);
            }
```
*`GatewayServer/Networking/PacketDispatcher.cs:134-172`*

- 139~144행: **내부 전용 ID** 위조. 8000번 이상은 Gateway 안에서 스레드 사이에 오가는 내부 패킷에만 쓰는 번호다. 네트워크에서 온 패킷이 이 번호를 달고 있으면 정상 클라이언트일 수 없으므로 끊는다. 이 검사가 없으면 클라이언트가 `TokenLookupResult`(Redis 조회 결과) 같은 내부 패킷을 흉내 내서 **조회 결과를 스스로 만들어 낼 수 있다.**
- 147~151행: **유입 제한.** 처리기가 일하기 전에 본다(34.6).
- 153~165행: 처리기가 있으면 부르고, **없으면 끊는다.** 서버는 클라이언트가 보낼 수 있는 패킷을 전부 알고 있어야 하므로, 모르는 번호는 위조이거나 손상이다. 반대로 *클라이언트*는 모르는 번호를 무시한다. 서버가 먼저 새 패킷을 보내도 옛 클라이언트가 죽지 않게 하려는 것이다. 신뢰 경계가 달라서 방향마다 정책이 다르다.
- 167~172행: 처리기에서 예외가 나면 그 세션을 끊는다. **처리 상태를 더는 믿을 수 없다**는 판단이다.

처리기가 일하는 첫 줄도 검증이다. 로그인 요청은 이렇다.

```csharp
        var request = MemoryPackSerializer.Deserialize<LoginRequest>(packet.Data);
        if (request is null || request.AccountId <= 0 || string.IsNullOrWhiteSpace(request.EnterFieldToken))
        {
            _pendingLogins.TryRemove(sessionId, out _);
            Reply(sessionId, GatewayErrorCode.InvalidEnterFieldToken);
            _connections.Close(sessionId);
            return;
        }
```
*`GatewayServer/Handlers/LoginHandler.cs:80-87`*

`LoginRequest`에는 `AccountId`와 티켓 문자열뿐이다. 값이 비정상이면(계정 ID가 0 이하이거나 티켓이 비었으면) 응답한 뒤 **연결을 끊는다.** 이동 입력의 처리기는 반대로 조용히 버린다.

```csharp
    private void Handle(NetworkPacket packet)
    {
        var user = _users.Find(packet.SessionId);
        if (user is null || !_admissions.IsActive(packet.SessionId, out var admissionId)) return;
        var input = MemoryPackSerializer.Deserialize<MoveInput>(packet.Data);
        if (input is null || input.DirectionX is < -1 or > 1 || input.DirectionY is < -1 or > 1) return;
        _field.ForwardMoveAsync(packet.SessionId, admissionId, input, CancellationToken.None)
            .Observe(logger, "move input forwarding");
    }
```
*`GatewayServer/Handlers/MoveInputHandler.cs:17-25`*

20행의 `IsActive`는 이 세션에 **활성 입장**이 있는지를 Gateway의 기억으로 확인한다. 로그인 전이거나 입장이 확정되기 전의 입력은 버려진다. 22행은 방향 범위를 본다. 같은 검사가 Field의 `SetInput`에도 있다(14장 14.4.4). 두 곳에서 보는 이유는 14장에서 다뤘다. 한 곳이 뚫려도 다른 곳이 막는다.

여기서 일관성의 틈 하나를 짚어 둔다. 로그인 요청이 비정상이면 끊는데, 정상 클라이언트가 만들 수 없는 값인 **방향 범위 밖 이동 입력은 끊지 않고 조용히 버린다.** 이런 입력은 위조 클라이언트에서만 나오는데 서버는 그 사실을 신호로 쓰지 않는다(`AnomalyWatch`에도 안 올라간다). 속도 제한(초당 40)에 걸려 결국 끊기거나 Field에서 차단되지만, 의도한 대응은 아니다. 정책을 "정상 클라이언트가 만들 수 없는 값이면 끊거나 신호로 센다"로 통일하는 것이 낫다.

### 34.5.2 검증 일람

| 무엇을 보나 | 어디서 | 틀리면 | 근거 |
| --- | --- | --- | --- |
| 프레임 길이 | `PacketReceiveFilter` | 연결 종료 | 34.5.1, 직접 실행 |
| 봉인 태그·카운터·안쪽 길이 | `OnPacketReceived`, `TryOpen` | 연결 종료 | 34.4.3, 직접 실행 |
| 손교환 전의 다른 패킷 | `OnPacketReceived` | 연결 종료 | 34.4.4, 직접 실행 |
| 내부 전용 ID(8000 이상) | `PacketDispatcher.Run` | 연결 종료 | 직접 실행 |
| 모르는 패킷 ID | `PacketDispatcher.Run` | 연결 종료 | 직접 실행 |
| 프로토콜 버전 | `LoginHandler` | 강제 업데이트 안내 후 종료 | 직접 실행 |
| 로그인 요청 값(계정·티켓) | `LoginHandler` | 응답 후 종료 | 34.5.1 |
| 접속 후 10초 안에 로그인 | `AuthTimeoutMonitor` | 연결 종료 | 10장, 직접 실행(약 12초에 종료) |
| 역직렬화 실패 | 각 처리기, `Run`의 `catch` | 세션 종료 | 코드 |
| 방향 범위, 활성 입장 | `MoveInputHandler` | 조용히 버림 | 14장 |
| 순번(엄격 증가), 1초 30개 | `PlayerState.SetInput` | 조용히 거절, 위반 3번에 이동 차단 | 14장 |
| 대상 맵·생존·사거리·쿨다운 | `FieldRuntime.AttackNpcAsync` | 거절하고 `AnomalyWatch`에 센다 | 19장, 34.8 |
| 채팅 길이(200자)·제어 문자 | `ChatHandler` | 길이 초과는 버림, 제어 문자는 제거 | 22장 |
| HTTP 본문 크기 | Kestrel 64KB | 요청 거절 | `appsettings.json` |
| JSON 중복 키 | 인증 미들웨어, MVC 바인더 | `result: 3` | 7장, 직접 실행 |
| 이메일 형식·길이, 비밀번호 8~64자 | DTO 속성 | 400 | 7장 |
| Field → 클라이언트 패킷 번호 | `ForwardableToClient` | 조용히 버림 | 34.5.4 |

표의 마지막 열이 "직접 실행"인 줄은 이 장에서 임시 Gateway에 직접 보내 확인한 것이다. 나머지는 앞 장의 확인이나 코드 읽기다.

### 34.5.3 서버가 채우는 값은 클라이언트가 말하지 못한다

검증보다 강한 방어는 **클라이언트가 말할 칸을 없애는 것**이다. 채팅을 예로 든다.

```csharp
        var request = MemoryPackSerializer.Deserialize<ChatRequest>(packet.Data);
        if (request is null || !Enum.IsDefined((ChatChannel)request.Channel)) return;
        var message = Sanitize(request.Message);
        if (message.Length == 0 || message.Length > MaxMessageLength) return;
```
*`GatewayServer/Handlers/ChatHandler.cs:42-45`*

```csharp
        var broadcast = new ChatBroadcast
        {
            Channel = request.Channel,
            WorldId = options.WorldId,
            MapId = admissions.MapOf(packet.SessionId),
            SenderCharacterId = user.CharacterId,
            SenderName = user.NickName,
            TargetName = request.Target,
            Message = Mask(message),
        };
```
*`GatewayServer/Handlers/ChatHandler.cs:61-70`*

41행은 채널 번호가 정의된 값인지(`Enum.IsDefined`), 43행은 길이를 본다. 그리고 방송을 만드는 59~68행에서 보낸 사람의 ID(64행)와 이름(65행)과 월드(62행)와 현재 맵(63행)은 **모두 Gateway가 아는 값**이다. 클라이언트가 채팅 패킷에 "보낸 사람은 운영자"라고 적을 칸이 없다. 이 패턴은 이동 입력의 `AdmissionId`(Gateway가 기억하는 값), 상점 요청의 가격(서버가 아는 표)과 같다. **클라이언트가 말하는 것은 의사이고, 정체성과 수치는 서버가 붙인다.**

같은 코드에서 검증이 비는 곳도 보인다. 66행의 `TargetName = request.Target`은 **귓속말이 아닌 채널에서도 그대로 방송 객체에 실리고, 길이 상한이 없다.** 귓속말 대상이 비었는지(53행)만 보고, 이름 길이는 보지 않는다. 프레임 크기(8,192바이트)가 사실상 상한이다. 이 값은 Redis Pub/Sub JSON에 실려 모든 Gateway에 퍼진다. 속도 제한(초당 2줄)이 있어 위험은 작지만 검증이 빈 곳이다(코드에서 도출). 34.12에 올렸다.

### 34.5.4 서버에서 클라이언트로 나가는 방향도 허용 목록이다

신뢰 경계는 한 방향이 아니다. Field가 만든 바이트는 Gateway를 거쳐 클라이언트에게 **그대로** 나간다. Field가 침해되거나 버그로 엉뚱한 번호의 패킷을 만들면, 클라이언트는 그것을 믿는다. 그래서 Gateway는 나갈 수 있는 번호를 목록으로 제한한다.

```csharp
    private static readonly HashSet<ushort> ForwardableToClient =
    [
        (ushort)PacketId.EntityEnter, (ushort)PacketId.EntityDelta, (ushort)PacketId.EntityLeave,
        (ushort)PacketId.MapChanged, (ushort)PacketId.EquipmentInventoryResponse, (ushort)PacketId.ChangeEquipmentResponse,
        (ushort)PacketId.AppearanceChanged, (ushort)PacketId.SkillListResponse, (ushort)PacketId.SkillUsed,
        (ushort)PacketId.PlayerDied, (ushort)PacketId.PlayerRevived, (ushort)PacketId.CharacterProgress,
        (ushort)PacketId.NpcKilled, (ushort)PacketId.DiscardItemResponse,
        // 6단계 콘텐츠.
        (ushort)PacketId.ShopCommandResponse, (ushort)PacketId.MailListResponse, (ushort)PacketId.MailClaimResponse,
        (ushort)PacketId.QuestListResponse, (ushort)PacketId.QuestCommandResponse, (ushort)PacketId.TradeStateNotice,
    ];
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:183-193`*

```csharp
            if (!ForwardableToClient.Contains(PacketHeader.ReadId(forwarded.PublicPacket))) continue;
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:232-232`*

목록에 없는 번호(예: `LoginResponse`, `ForceClose`, `SecureHandshakeResponse`)는 Field가 만들어 보내도 클라이언트에 닿지 않는다. 침해된 Field도 **Gateway가 직접 하는 말**(로그인 결과, 강제 종료)을 위조할 수는 없다. 대가는 코드 주석이 적은 대로다. 새 기능을 넣고 목록에 더하는 것을 잊으면 그 응답은 **오류 없이 사라진다**(콘텐츠 명령을 추가할 때 한 번 그랬다).

이 목록을 지키는 테스트 `ForwardAllowlistTests`는 허용 번호를 **목록 그대로 베낀 기대값**과 비교한다. 이런 테스트는 "아무도 모르게 목록이 바뀌는 것"만 막는다. 실제로 Gateway가 목록 밖 번호를 버리는지는 확인하지 않는다. 변경 감지용 테스트로서의 가치(허용 번호를 바꾸는 사람이 이 파일을 한 번 더 보게 한다)는 있지만, 방어가 실제로 동작하는지를 보증하지는 못한다는 점을 알고 있어야 한다.

### 34.5.5 검증의 한계

- **형식과 범위 검증은 문 앞에서, 의미 검증은 안쪽에서.** Gateway는 "이 값이 가능한 모양인가"를 보고, "이 행동이 지금 가능한가"는 Field와 DBWorker가 본다. 그래서 Gateway를 지나 Field까지 가야 하는 검증이 많고, 위조한 요청이 Field 명령 큐를 차지하는 비용은 속도 제한이 감당한다(34.6).
- **데이터는 입력이 아닌 척하는 입력이다.** 기획 CSV의 한 줄은 서버의 가정을 바꾼다. `MoveSpeed`나 `BuffValue`에 범위 검사가 없어 한 걸음이 64픽셀을 넘을 수 있다는 것은 14장과 20장이 이미 짚었다. 저장소는 스킬 버프 값(34.7.1)에 이어 클래스 기본 이동 속도와 NPC 속도에도 상한(`MovementLimits`, 640px/s)을 두었다. 신뢰 경계 안쪽의 입력도 **범위를 가진다.**
- **로그인 전 세션은 처리기 대부분에 닿을 수 있다.** 인증 전 세션이 보낸 패킷은 처리기까지 가고(`_users.Find`가 비어 있어 대부분 조용히 return), 그동안 토큰 버킷과 10초 타임아웃이 비용을 한정한다.

---

## 34.6 속도 제한과 DoS 방어: 계층별로

### 34.6.1 한눈에

속도 제한은 한 군데에 두면 안 된다. **보호하려는 자원이 계층마다 다르기** 때문이다. 해시 계산(Login CPU), 연결 슬롯과 메모리(Gateway), 게임 루프(Field), DB 연결이다.

| 계층 | 제한 대상 | 기준(기본값) | 넘으면 | 위치 |
| --- | --- | --- | --- | --- |
| Kestrel | 요청 본문 | 64KB | 요청 거절 | `appsettings.json` |
| Login, IP별 | `/Login`, `/CreateAccount` | 분당 30회 | 429(본문 없음) | `Program.cs` |
| Login, IP별 전역 | 그 밖의 모든 경로 | 분당 600회 | 429 | `Program.cs` |
| Login, IP별 | 대기열 SSE 스트림 | 동시 3개 | 429 | `Program.cs` |
| Login, 계정별 | 로그인 실패 | 5분 창에서 10회 → 5분 잠금 | 잠금 응답, PBKDF2 생략 | `LoginService`, 7장 |
| Gateway | 동시 연결 총수 | 2,000 | 새 연결 거절 | `appsettings.json` |
| Gateway | 로그인 못 한 연결 | 10초 | 연결 종료 | `AuthTimeoutMonitor` |
| Gateway | 샤드 큐 길이 | 10,000 | 큐에 넣으려던 세션 종료 | `PacketDispatcher.Enqueue` |
| Gateway, 세션별 | 패킷 종류별 토큰 버킷 | 이동 30(고치기 전 40)·행동 20·조회 5·채팅 2(초당) | 버림, 60초 안에 위반 200회면 종료 | `SessionRateLimiter` |
| Field, 세션별 | 이동 입력 | 1초 30개(`PlayerState.MaxInputsPerSecond`) | 거절, 위반 3번에 이동 차단 | `PlayerState.SetInput` |
| Field | 명령 큐 | 8,192 | 거절 | 26장 |
| DBWorker | 동시 요청 | 입구 제한기 | 거절 | 26장 |

앞쪽 계층은 **사용자가 누구인지 모를 때** 쓰는 도구(IP, 연결 수)이고, 뒤쪽은 **누구인지 알고 나서** 쓰는 도구(계정, 세션)이다. 인증 전에는 IP밖에 단서가 없으므로 IP로 제한하고, 인증 후에는 계정·세션으로 더 정밀하게 제한한다.

### 34.6.2 Login: 비싼 해시를 지킨다

로그인 한 번에 PBKDF2 60만 회가 돈다. 제한 없이 두면 그 자체가 CPU를 태우는 통로가 된다. 그래서 인증 전 경로만 따로 좁게 제한한다.

```csharp
    var authPermitPerMinute = configuration.GetValue("RateLimit:AuthPermitPerMinute", 30);
    var globalPermitPerMinute = configuration.GetValue("RateLimit:GlobalPermitPerMinute", 600);
    var queueStreamsPerIp = configuration.GetValue("RateLimit:QueueStreamsPerIp", 3);
    if (queueStreamsPerIp is < 1 or > 100) throw new InvalidOperationException("RateLimit:QueueStreamsPerIp must be 1-100.");
    builder.Services.AddRateLimiter(limiter =>
    {
        limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        limiter.AddPolicy(RateLimitPolicies.Auth, context => RateLimitPartition.GetFixedWindowLimiter(
            ClientKey(context), _ => new FixedWindowRateLimiterOptions { PermitLimit = authPermitPerMinute, Window = TimeSpan.FromMinutes(1) }));
        limiter.AddPolicy(RateLimitPolicies.QueueStream, context => RateLimitPartition.GetConcurrencyLimiter(
            ClientKey(context), _ => new ConcurrencyLimiterOptions { PermitLimit = queueStreamsPerIp, QueueLimit = 0 }));
        limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(ClientKey(context),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = globalPermitPerMinute, Window = TimeSpan.FromMinutes(1) }));
    });
```
*`LoginServer/Program.cs:148-162`*

```csharp
// 제한의 단위는 호출한 곳이다. 프록시 뒤에 두면 X-Forwarded-For를 신뢰하도록 바꿔야 한다.
static string ClientKey(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
```
*`LoginServer/Program.cs:194-195`*

한도를 설정으로 뺀 이유는 코드 주석(136~143행)에 있다. 부하 클라이언트가 봇마다 계정을 만들면서 전부 같은 IP에서 들어오므로, 기본값을 부하 시험에 맞추면 상용에서 의미가 없어진다. 190행의 주석이 또 하나의 전제를 말한다. 제한의 단위가 접속한 **IP 주소 그대로**이므로 프록시 뒤에 두면 전 사용자가 한 IP로 보인다. 프록시를 둘 때는 `X-Forwarded-For` 신뢰 설정을 같이 바꿔야 한다.

직접 확인했다. 한 계정으로 유효한 로그인 요청을 연달아 40번 보내자 앞에서 이미 쓴 몇 번을 합쳐 **30번째까지 200, 이후는 429**였다(40번 중 18번 통과·22번 429, 같은 분 안에 앞서 12번 호출했다). 429 본문은 없다. 대가도 있다. **남의 이메일로 10번 틀려서 그 계정을 5분 동안 잠글 수 있다.** 계정 잠금은 무차별 대입을 막는 장치이면서 동시에 **피해자를 겨냥한 서비스 거부 수단**이다. 이 저장소의 잠금은 계정(이메일) 단위라 IP는 보지 않는다. 상용은 잠금 대신(또는 함께) 신뢰하는 기기·IP 점수와 추가 인증을 써서, 비밀번호를 맞힌 정상 사용자는 잠금에 걸리지 않게 한다.

그리고 없는 이메일에도 실패 카운터 키가 생긴다. 직접 확인한 Redis에 `login-failures:nobody34@example.com`이 남아 있었다(5분 TTL). 공격자가 임의의 이메일을 던질 때마다 키가 하나 늘지만, IP 제한(분당 30회)과 TTL이 그 양을 한정한다.

### 34.6.3 Gateway: 세션별 토큰 버킷

버킷의 동작(채움, 위반 창)은 14장과 26장이 자세히 보여 줬다. 여기서는 **패킷을 네 부류로 나눈다**는 정책을 본다.

```csharp
    private static RateKind KindOf(ushort packetId) => (PacketId)packetId switch
    {
        PacketId.MoveInput => RateKind.Move,
        PacketId.AttackNpcRequest or PacketId.UseSkillRequest or PacketId.ReviveRequest
            or PacketId.ChangeEquipmentRequest or PacketId.DiscardItemRequest
            // 6단계 콘텐츠 명령도 행동이다. 목록 조회 버킷에 같이 두면 창을 몇 개 여는 것만으로
            // 파티 수락이나 거래 확정이 조용히 사라진다.
            or PacketId.PartyCommandRequest or PacketId.SocialCommandRequest or PacketId.ShopCommandRequest
            or PacketId.MailClaimRequest or PacketId.QuestCommandRequest or PacketId.TradeCommandRequest
            // 채널 변경은 전이 절차를 통째로 돌린다. 연타로 그것을 돌리게 두면 안 된다.
            or PacketId.ChannelChangeRequest => RateKind.Action,
        // 채팅은 사람이 치는 속도가 상한이다. 조회와 섞으면 둘 중 하나가 반드시 잘못된 한도를 갖는다.
        PacketId.ChatRequest => RateKind.Chat,
        _ => RateKind.Query,
    };

    private enum RateKind { Move, Action, Query, Chat }
```
*`GatewayServer/Networking/SessionRateLimiter.cs:61-77`*

이동, 행동, 조회, 채팅으로만 나눈다. 코드 주석(18~19행)의 이유는 "더 잘게 나누면 표만 늘고 판단은 나아지지 않는다"이다(같은 주석은 "종류를 셋으로만 나눈다"고 적었지만 채팅이 더해져 지금은 넷이다. 주석이 낡았다). 채팅을 따로 둔 것은 사람이 치는 속도가 상한이기 때문이다. 콘텐츠 명령(파티 수락, 거래 확정)을 조회가 아니라 행동에 둔 것은 실제로 사고가 났기 때문이다(코드 주석 66~67행). 조회 버킷(초당 5)에 두었더니 창 몇 개를 여는 것만으로 거래 확정이 사라졌다.

직접 확인했다. 암호화 켠 임시 Gateway에 손교환 후 `LoginRequest`(조회 부류, 한도 초당 5)를 한꺼번에 보냈다.

| 보낸 것 | 결과 |
| --- | --- |
| 형식이 정상인 `LoginRequest`(없는 티켓) 228개를 93ms 안에 | 앞 5개만 처리(버킷이 5개), 이후는 버려짐. 위반이 200에 닿는 순간 종료 표시, 접속이 끊김 |
| Gateway 로그 | `세션 … 유입 제한 초과 — 종료. Kind=Query` 경고가 **23줄** |

23줄이 찍힌 이유는 구조에 있다. `Allow`는 200번째 위반에서 종료를 *요청*(`RequestClose = true`)하지만, 그 시점에 이미 샤드 큐에 들어와 있던 패킷마다 `Allow`가 다시 불리고 위반 수가 200 이상이라 **같은 경고를 또 남긴다.** 공격 트래픽이 곧 로그 폭주가 된다. 처음 한 번만 남기도록 `RequestClose`를 먼저 확인하는 한 줄이 필요하다(34.12). 이것은 작은 결함이다. 그러나 보안 제어가 **자기 로그로 서비스를 느리게 하는** 전형적인 사례다.

### 34.6.4 제한이 닿지 않는 곳

이 저장소의 속도 제한에서 코드를 읽다가, 일부는 직접 확인하며 찾은 틈이다.

**① 연결 수에 IP별 상한이 없었다 - 고쳐짐.** 아래는 고치기 전 관찰이다. 저장소는 그 뒤 `ClientAddressGuard`(`Gateway:MaxConnectionsPerAddress`, 기본 20)를 더해 한 주소의 동시 연결을 접속 즉시 제한한다. 한계: 프로세스 안의 값이라 Gateway 대수만큼 실효 한도가 늘고, NAT·PC방 뒤의 클라이언트는 한 주소로 보인다. 고치기 전에는 `MaxConnectionNumber`(2,000)가 총수일 뿐, 같은 주소에서 몇 개나 붙을 수 있는지를 제한하는 코드가 없었다. 로그인하지 못한 연결은 10초 뒤에 끊기지만, 초당 200개를 열어 두면 슬롯이 꽉 찬 채로 유지된다. 실제로 직접 확인해 보았다. 로그인하지 않고 가만히 있는 연결은 **11.9초 만에** 끊겼다(`미인증 세션 … 타임아웃 종료`). 확인은 한 연결뿐이고 슬롯 고갈 자체를 재현하지는 않았다(코드에서 도출).

**② 손교환이 싸지 않다 - 제한은 고쳐짐.** 같은 `ClientAddressGuard`가 주소당 분당 손교환 수(`Gateway:MaxHandshakesPerAddressPerMinute`, 기본 60)를 제한하고, 넘으면 연결을 끊는다. 아래 측정은 고치기 전 값이다. 인증 전 연결이 요청 하나로 서버에 ECDH 키쌍 생성과 RSA 서명(34.4.2)을 시킨다. 한 스레드로 "접속 → 손교환 → 끊기"를 200번 이어서 돌리자 **2.6초**, 한 번에 평균 약 13ms였다(클라이언트의 계산과 왕복 시간을 포함한다. Gateway는 Debug 빌드이고 서버 CPU만 따로 재지는 않았다). 한 대의 클라이언트가 초당 약 77번의 손교환을 시키는 셈이다. 손교환 요청은 로그인 이전이라 세션 토큰 버킷이 닿지 않는 자리에서 처리된다(`OnPacketReceived`가 디스패처 이전이다). 고친 뒤에는 이 주소 단위 제한이 닿는다. 상용이라면 앞단 장비의 신규 연결 속도 제한도 함께 둔다.

**③ 샤드 큐 포화는 정상 세션을 끊을 수 있다.**

```csharp
        var queue = _queues[ShardOf(sessionId)];

        // 내부 패킷(해제 통지, 조회 결과)은 유실되면 상태 누수가 생기므로 제한하지 않는다.
        if (!packet.IsInternal && queue.Count >= _queueSoftLimit)
        {
            _logger.LogWarning("패킷 큐 포화 — 세션 {SessionId} 종료", sessionId);
            _connections.Close(sessionId);
            return;
        }
```
*`GatewayServer/Networking/PacketDispatcher.cs:88-96`*

큐는 **샤드**(세션 ID 해시로 나눈 스레드)마다 하나다. 한 샤드의 큐가 10,000건에 닿으면 **그 순간 패킷을 넣으려던 세션**을 끊는다. 폭주한 세션이 아니라 우연히 같은 샤드에서 그때 패킷을 보낸 정상 세션이 끊길 수 있다(코드에서 도출, 26장 26.3.2·26.4.6). 이것은 안전망이지 공정한 제한이 아니다. 공정함은 앞에 있는 세션별 토큰 버킷의 몫인데, 토큰 버킷은 **큐 뒤쪽**(소비하는 스레드)에서 돈다. 즉 버킷이 거르기 전에 큐가 먼저 찰 수 있다.

**④ 한도가 프로세스 안에 있다.** Login의 IP별 제한은 프로세스 메모리 안이고, Gateway의 세션 버킷도 그렇다. Login을 두 대로 늘리면 실효 한도가 두 배가 된다(보안 문서 알려진 한계 4번). 상용은 앞단 L7 장비나 Redis 기반 제한으로 옮긴다.

**⑤ 인증 미들웨어가 유입 제한보다 앞이다.** 형식만 맞는 가짜 토큰도 Redis 조회를 한 번 일으킨다(보안 문서 알려진 한계 7번). 순서를 바꾸면 가짜 토큰이 정상 사용자의 SSE 슬롯을 차지하는 부작용이 생겨 지금 순서로 두었다.

**⑥ 세션을 여러 개 만들면 한도가 곱해진다.** 세션 단위 제한이므로 계정 N개를 쓰는 봇은 N배의 패킷을 보낸다. 계정 생성에는 IP 제한(분당 30)만 있고 이메일 소유 확인이 없다. 가입을 자동화하는 봇 농장은 이 제한으로는 막히지 않는다.


---

## 34.7 치팅 유형별 대응: 막힌 것, 탐지만 하는 것, 막지 못하는 것

치팅 대응은 "얼마나 많이 막았나"가 아니라 **무엇을 어디까지 책임지는가**를 구분하는 일이다. 이 저장소는 치팅을 세 부류로 나눠 다룬다.

- **구조적으로 막힌다.** 클라이언트가 그 값을 말할 방법이 없거나(필드가 없다), 서버가 규칙으로 계산한다. 가장 강한 방어다. 검사를 빠뜨릴 수 없기 때문이다.
- **탐지만 한다.** 규칙 안의 입력이라 막을 수 없지만, 사람이 하기 어려운 패턴이라면 신호를 남긴다(34.8).
- **막지 못한다.** 구조에도 탐지에도 걸리지 않는다. 이 부류를 정직하게 적는 것이 이 절의 목적이다.

![치팅 유형 일곱 가지를 구조적 차단, 탐지만, 막지 못함 세 열로 나눈 대응 매트릭스](../images/ch34-cheat-matrix.svg)

위 그림이 이 절의 요약이다. 이하 소절은 유형마다 근거 코드와 구멍을 적는다. 한 가지 읽는 법을 먼저 정한다. **구조적 차단은 서버가 스스로 올바른 데이터를 가진다는 전제 위에서만 참이다.** 데이터가 틀리면 서버가 스스로 치팅을 만든다.

### 34.7.1 속도핵과 순간이동: 말할 칸이 없다

이동 입력 패킷의 전부다.

```csharp
[MemoryPackable]
public partial class MoveInput : PacketBase
{
    [MemoryPackOrder(3)] public uint Sequence { get; set; }
    [MemoryPackOrder(4)] public sbyte DirectionX { get; set; }
    [MemoryPackOrder(5)] public sbyte DirectionY { get; set; }
}
```
*`SharedProtocol/Messages.cs:169-175`*

순번(`Sequence`)과 방향 둘뿐이다. **좌표도 시각도 속도도 없다.** "내 위치는 (9999, 0)이다"라고 말할 칸이 없으므로 위조할 수 없다. 서버가 틱마다 위치를 적분한다(14장). 방향 값이 -1~1을 벗어나면 Gateway와 Field에서 두 번 버린다(34.5.1). 입력을 빨리 많이 보내도 이동은 입력 수가 아니라 **틱 수**에 비례하므로 빨라지지 않는다(14장 14.5절의 표).

맵 전이(순간이동의 정상 경로)도 클라이언트 요청이 아니다. Field의 틱이 플레이어 위치를 보고 포탈 위에 서 있을 때 전이를 시작한다.

```csharp
        foreach (var player in _world.Players)
        {
            if (player.Transferring || player.Dead || !MapCatalog.TryGetPortal(player.MapId, player.X, player.Y, out var portal)) continue;
            // 상한을 넘겼으면 전이를 시작하지 않는다. 시작해 두고 요청을 버리면 플레이어가 전이 상태에 갇힌다.
            if (_transferRequests.Count >= MaxPendingTransferRequests) { ReportRejected("transfer request"); continue; }
            if (!player.BeginTransfer()) continue;
```
*`FieldServer/World/FieldRuntime.cs:1327-1332`*

1329행의 `TryGetPortal(player.MapId, player.X, player.Y, ...)`는 서버가 아는 좌표다. 클라이언트가 "포탈을 밟았다"고 주장하는 패킷은 없다.

**남는 구멍은 데이터였다.** 서버의 이동 식은 속도 표와 버프 값으로 한 틱의 걸음 크기를 계산한다. 책이 처음 읽었을 때 그 값에는 상한이 없었다. 14장은 `MoveSpeed`와 `BuffValue`를 검사하지 않아 걸음이 한 칸(64픽셀)을 넘는 터널링이 데이터 한 줄로 만들어진다고 짚었고, 20장은 이동 속도 버프가 전사 기준 +433% 이상이면 이미 64픽셀을 넘는다고 보였다. 클라이언트가 속이는 것이 아니라 **서버가 틀린 표를 믿는** 경우다. 기획 데이터는 CSV에서 DB로 들어가는 신뢰 경계이고([23장](../part5-content/ch23-data-pipeline.md)), 거기서 범위를 검사해야 한다.

**고친 뒤.** 저장소는 `SharedWorld/SkillBuffLimits.cs`에 버프 값의 상한을 한 곳으로 모았다. 이동 속도 100%, 방어 100%, 공격력 300%다. 이 값을 두 곳이 쓴다. 하나는 기획 데이터 파이프라인의 `GameDataSet.Validate`로, 스킬 표를 import 전에 검사한다(`Kind` 0~2, `Target` 0~1, `BuffKind` 0~3, 음수 금지, 피해 스킬은 적 대상과 사거리, 버프 스킬은 `BuffKind`와 지속 시간, 버프 값은 상한 이내). 다른 하나는 Field의 `PlayerState.ApplyBuff`로, 표가 어떻게 들어오든 같은 상한으로 한 번 더 `Math.Clamp`한다. 표 검증이 막고 막지 못한 값이 와도 서버가 묶는 **겹침 방어**다. 기본 이동 속도 240px/s에서 한 틱 걸음은 12px이고 100% 버프여도 24px이다(`SkillBuffLimits` 주석). 벽 두께 64px의 한참 아래다.

**남은 틈(고침).** 클래스 기본 이동 속도(`class_stat.csv`)와 NPC 순찰 속도(`npc_spawn.csv`)는 `MovementLimits.MaxSpeedPerSecond`(640)를 넘으면 `Validate`가 거절하고, Field와 NPCServer도 `Clamp`한다. 스킬·NPC 종류 검증 오류에도 줄 번호가 붙고, 줄을 특정할 수 없으면 `:0` 대신 파일 이름만 쓴다.

그리고 **탐지가 없다.** 클라이언트가 속도를 부풀릴 수 있는 길이 없으니 "이동 속도 이상" 신호는 만들지 않았다. 서버 데이터가 틀린 경우에는 이것이 곧 맹점이다. 서버가 계산한 이동 거리가 틱당 상한(예: 한 칸)을 넘으면 로그를 남기는 한 줄 방어를 추가할 수 있다.

### 34.7.2 아이템 복제와 재화 조작: 한 번만 반영하는 구조

상점 요청의 전부는 이렇다.

```csharp
public partial class ShopCommandRequest : PacketBase
{
    [MemoryPackOrder(3)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public byte Command { get; set; }
    [MemoryPackOrder(5)] public int ItemCode { get; set; }
    [MemoryPackOrder(6)] public long CharacterItemId { get; set; }
    [MemoryPackOrder(7)] public int Quantity { get; set; }
    [MemoryPackOrder(8)] public int ServiceId { get; set; }
}
```
*`SharedProtocol/ContentMessages.cs:45-53`*

**가격이 없다.** 품목 코드(`ItemCode`)와 수량(`Quantity`)과 서비스 번호(`ServiceId`)뿐이고, 가격은 서버가 마스터 표에서 읽는다. 여기서 `CommandId`는 **멱등 키**다. 21장이 복제가 생기는 여섯 경로를 하나씩 막는 장치를 보였다. 요약하면 이렇다.

| 복제 경로 | 막는 것 | 이 장에서 보는 성격 |
| --- | --- | --- |
| 응답이 사라져 같은 요청을 다시 보낸다 | `CommandId`와 요청 지문으로 영수증 한 번 | 구조 |
| 두 요청이 동시에 같은 골드를 읽는다 | 한 트랜잭션, 잠금(`FOR UPDATE`), Serializable | 구조(격리 수준에 기댄다) |
| 옛 주인이 늦게 쓴다 | `OwnerId`+`OwnerEpoch` 조건부 저장(27장) | 구조 |
| 클라이언트가 값을 속인다 | 가격·골드 필드가 없고 소유 조건이 조회 조건 안에 있다 | 구조 |
| 복사 또는 이중 배치 | 행의 주인·`Status`만 바꾼다. `CharacterEquipment.CharacterItemId` 유일 제약 | 구조+DB 제약 |
| 골드와 아이템이 따로 커밋된다 | 골드·아이템·영수증이 한 트랜잭션 | 구조 |

처치 보상의 멱등 키도 같은 생각이다.

```csharp
    /// <summary>처치 하나를 가리키는 32자리 멱등 키. 같은 writer lease 안의 같은 NPC 죽음이면 재시도해도 같은 값이다.</summary>
    public static string KillRequestId(int worldId, long npcId, long deathSequence)
        => KillRequestId(worldId, npcId, deathSequence, 0, 0);

    public static string KillRequestId(int worldId, long npcId, long deathSequence, long characterId, long ownerEpoch)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"kill:{worldId}:{npcId}:{deathSequence}:{characterId}:{ownerEpoch}")).AsSpan(0, 16)).ToLowerInvariant();
```
*`FieldServer/World/FieldRuntime.cs:411-417`*

키는 `kill:월드:NPC:사망순번:캐릭터:OwnerEpoch`의 해시다. **같은 시체에 대한 두 번째 요청은 같은 키**가 되어 영수증이 재생될 뿐 보상이 두 번 들어가지 않는다(요청 생성은 308~312행).

**구멍도 분명하다.** 21장·28장이 직접 실행해 확인한 것들이다.

- `Character.Gold`에 `CHECK (Gold >= 0)`이 없어 DB가 음수 골드를 그대로 받는다(SQLite, 실행 확인). 골드가 음수가 되지 않는 것은 **코드의 순서**(빼기 전에 비교)에 기댄 약속일 뿐이다. 가산에는 오버플로 검사도 없다.
- 보상·거래·장비·버리기가 **Serializable 격리 하나에** 기댄다. 격리를 READ COMMITTED로 낮추면 처치 보상 16건이 모두 성공으로 응답하고도 경험치가 일부만 반영되는 식으로 조용히 깨진다(28장 실험). 이를 지키는 장치가 없다.
- 영수증 보관(14일)이 지난 뒤 같은 키를 다시 보내면 본체가 다시 실행된다(이중 구매 재현). 새 `CommandId`로 재시도해도 두 번째 구매가 된다.
- (고침) 거래 정산은 주인·epoch·시한을 확인하지 않고, 정산이 실패해도 Field의 골드가 바뀌었다(22장 22.4.9). 지금은 정산이 두 캐릭터의 lease를 오름차순 잠금 읽기로 확인하고, 끝나면 골드를 DB에서 다시 읽는다.
- DBWorker는 Field가 보낸 **보상량**(`Exp`, `Gold`, `ItemCodes`)을 `NpcType` 표와 대조하지 않는다. 음수가 아닌지, 아이템 8개 이하인지 정도만 본다(19장 19.4). Field가 침해되면 임의 보상을 쓸 수 있고, 런타임의 경제 상한이 없다.

이 목록의 공통점은 **서버 쪽 신뢰 경계**다. 클라이언트에서 오는 위조는 구조로 막혔지만, 신뢰하는 서버(Field)가 틀리거나 침해되면 DBWorker는 그대로 쓴다. 34.4.8의 "키 범위" 문제와 이어진다.

### 34.7.3 패킷 리플레이: 한 겹이 아니라 세 겹

리플레이는 **캡처한 정상 패킷을 다시 보내는** 공격이다. 이 서버는 세 층에서 막는다.

| 층 | 막는 방식 | 확인 |
| --- | --- | --- |
| 전송 | 봉인 프레임의 암묵 카운터. 같은 프레임은 다시 열리지 않는다(34.4.3) | 직접 실행: 같은 봉인 프레임을 두 번 보내자 둘째에서 연결 종료 |
| 인증 | 입장 티켓은 Lua로 **한 번만** 소비. 재개 토큰은 `TryRemove`로 한 번만 | 9장 실행 확인, 11장은 코드 읽기 |
| 게임 | 이동 순번(`Sequence`)은 엄격히 증가해야 한다. 상점·장비·버리기 요청은 `CommandId`로 한 번만 반영 | 14장(오래된 순번 100개 전부 거절), 21장 |

전송 층 방어가 **꺼진 배치**(앞단 프록시가 종단하는 경우)에서는 첫째 줄이 사라진다. 그래서 응용 계층 방어(둘째·셋째 줄)가 따로 있어야 한다. 티켓과 순번이 일회성이라 프록시 구간에서 캡처되어도 한 번 쓰이면 끝이다.

약한 곳은 로그인 토큰이다. 토큰은 **베어러**라서 요청에 nonce도 서명도 없다. HTTPS를 끄면(기본 `appsettings.json`) 캡처한 토큰을 하루 동안 그대로 재사용할 수 있다. HTTPS 지문 고정이 이를 막는 전제이고, 토큰을 요청별 서명(HMAC)이나 짧은 수명으로 바꾸는 것은 상용 과제다.

### 34.7.4 봇과 매크로: 규칙 안의 행동은 막을 수 없다

사거리 안에서 쿨다운마다 정확히 공격하는 봇은 **모든 검증을 통과한다.** 입력 하나하나가 정상이기 때문이다. 이것은 구조적으로 막을 수 없는 영역이다. 서버가 할 수 있는 일은 둘이다.

1. **관찰한다.** 사람이 유지하기 어려운 패턴(입력 간격이 너무 고르다, 처치 속도가 너무 높다, 거절될 요청을 너무 많이 보낸다)을 센다. `AnomalyWatch`가 한다(34.8).
2. **규칙 밖에서 막는다.** 계정 생성을 어렵게 하고(이메일 확인, 결제 수단), 클라이언트 무결성을 검사하고(안티치트), 계정 간 연관을 본다(작업장 탐지). 이 저장소는 **이 중 어느 것도 하지 않는다.**

가입은 IP당 분당 30회 제한뿐이고 이메일 소유 확인이 없다. 클라이언트 무결성 검사(메모리 조작·패킷 재생 도구 탐지)도, 여러 계정에 걸친 패턴 분석도 없다. 보안 문서가 "하지 않은 것"으로 직접 적은 목록이다([보안 문서](../../docs/security.md) 7.4절).

### 34.7.5 거래와 채팅의 어뷰징

사람 사이의 상호작용은 별도의 어뷰징 면을 만든다. 22장이 열두 가지 시도를 표로 보였다. 자기 자신과 거래, 멀리 있는 사람과 거래(신청 때 한 번만 거리 확인), 남의 아이템을 내놓기, 음수 골드로 상대의 골드를 훔치기, 장착 중이거나 귀속된 아이템, 제시를 확정 직전에 바꾸기, 정산 중 명령 끼워 넣기, 같은 정산 두 번, 신청 연타가 모두 서버 규칙·DB 조건·영수증·속도 제한으로 막힌다. 낮은 레벨에게 높은 레벨 장비를 넘기는 것은 **의도적으로 막지 않는다**(사용 시점에 레벨을 본다).

채팅은 사정이 다르다. 속도 제한(초당 2줄)은 서버를 지키지 채팅 환경을 지키지 않는다. 한 세션이 초당 2줄로 광고를 계속 올려도 한도 안이다. 금칙어 목록은 **기본값이 빈 목록**이라 그대로 띄우면 아무것도 가리지 않고, 켜도 `s p a m` 같은 우회는 그대로 통과한다. 뮤트·신고·채팅 로그·도배 탐지가 모두 없다. 사고가 났을 때 누가 무엇을 말했는지 남지 않는다. 채팅 어뷰징은 **사실상 구현하지 않은 영역**이라고 정직하게 적어야 한다(22장 22.6.4).

---

## 34.8 `AnomalyWatch`와 신고 → 검토 → 제재 경로

### 34.8.1 세 가지 규칙

`AnomalyWatch`는 플레이어마다 하나 있고 Field 게임 루프에서 부른다. 보는 것은 셋이다.

```csharp
    /// <summary>편차를 재려면 표본이 어느 정도 쌓여야 한다. 몇 번 눌렀다고 판단하지 않는다.</summary>
    private const int IntervalSamples = 64;

    /// <summary>이보다 고른 간격은 손가락으로 만들기 어렵다.</summary>
    private const double SuspiciousIntervalStdDevMs = 2d;

    /// <summary>사람이 이어 가기 어려운 처치 속도(시간당). 실측 자료가 쌓이면 다시 정한다.</summary>
    private const int SuspiciousKillsPerHour = 600;

    /// <summary>1분 안에 이만큼 거절당하면 화면을 보고 있지 않다는 뜻이다.</summary>
    private const int SuspiciousRejectedAttacksPerMinute = 60;

    private static readonly TimeSpan KillWindow = TimeSpan.FromHours(1);
    private static readonly TimeSpan RejectionWindow = TimeSpan.FromMinutes(1);
```
*`FieldServer/World/AnomalyWatch.cs:20-33`*

표로 정리하면 이렇다.

| 신호 | 보는 것 | 기준 | 어디서 부르나 |
| --- | --- | --- | --- |
| `input-cadence` | 이동 입력 **도착 간격**의 표준편차 | 표본 64개가 쌓이고 편차가 2ms 미만 | `PlayerState.SetInput` |
| `kill-rate` | 1시간 이동 창의 처치 수 | 600회 초과 | 처치 보상이 성공한 뒤 |
| `invalid-attack` | 쿨다운·대상·사거리에서 거절된 공격 | 1분에 60회 초과 | `AttackNpcAsync`의 각 거절 지점 |

규칙의 몸통이다.

```csharp
    public void RecordInput(long timestamp)
    {
        if (_lastInputTimestamp != 0)
        {
            _intervals[_intervalCount % IntervalSamples] = _time.GetElapsedTime(_lastInputTimestamp, timestamp).TotalMilliseconds;
            _intervalCount++;
            if (_intervalCount >= IntervalSamples && _intervalCount % IntervalSamples == 0 && StdDev() < SuspiciousIntervalStdDevMs)
                Raise("input-cadence");
        }
        _lastInputTimestamp = timestamp;
    }

    public void RecordKill(long timestamp)
    {
        _kills.Enqueue(timestamp);
        while (_kills.Count > 0 && _time.GetElapsedTime(_kills.Peek(), timestamp) > KillWindow) _kills.Dequeue();
        if (_kills.Count > SuspiciousKillsPerHour) Raise("kill-rate");
    }

    public void RecordRejectedAttack(long timestamp)
    {
        if (_rejectionWindowStart == 0 || _time.GetElapsedTime(_rejectionWindowStart, timestamp) > RejectionWindow)
        {
            _rejectionWindowStart = timestamp;
            _rejectedAttacks = 0;
        }
        if (++_rejectedAttacks > SuspiciousRejectedAttacksPerMinute) Raise("invalid-attack");
    }
```
*`FieldServer/World/AnomalyWatch.cs:45-72`*

```csharp
    private void Raise(string kind)
    {
        if (_raised.Add(kind)) _pending.Enqueue(kind);
    }
```
*`FieldServer/World/AnomalyWatch.cs:82-85`*

- **`RecordInput`(45~55행):** 입력 도착 시각의 간격을 크기 64의 고리 버퍼에 쌓고, **64개마다 한 번** 표준편차를 잰다. 2ms 미만이면 `input-cadence`를 올린다.
- **`RecordKill`(57~62행):** 처치 시각을 큐에 넣고 1시간이 지난 것은 뺀다. 600개를 넘으면 `kill-rate`다.
- **`RecordRejectedAttack`(64~72행):** 1분 창 안에서 거절 수를 세어 60을 넘으면 `invalid-attack`이다.
- **`Raise`(82~85행):** `HashSet.Add`가 참일 때만 큐에 넣는다. 즉 **같은 신호는 세션당 한 번만** 알린다. 이미 올라온 신호가 반복되면 조용하다.

임계값은 코드 주석이 말하듯 "출발점"이다. 실제 플레이 자료를 보기 전에는 틀리는 것이 당연하고, 틀린 규칙으로 계정을 막는 것이 봇을 놓치는 것보다 훨씬 비싸기 때문에 **자동 제재를 하지 않는다.**

**규칙의 한계를 직접 재어 보았다.** `input-cadence`는 입력이 도착한 시각의 간격을 쓴다. 클라이언트가 정확히 50ms마다 타이머로 보내도 네트워크와 스케줄러의 흔들림이 섞인다. 같은 PC의 loopback에서 `PeriodicTimer`(50ms)로 700번 보내고 64개 창 10개의 표준편차를 재자 **모두 약 6ms**였다(Windows, 서버와 Gateway를 거치지 않은 어림값이다). 2ms 기준에 한 번도 닿지 않았다. 즉 이 환경에서는 **"정확히 일정한" 매크로도 잡히지 않는다.** 단위 테스트(`AnomalyWatchTests`)는 가짜 시계로 *정확히* 50ms를 넣어 신호가 오르는 것을 확인할 뿐이다. 반대로 타이머와 네트워크가 훨씬 정밀한 환경에서는 걸릴 수 있다. 그쪽은 측정하지 않았다. 보안 문서가 적은 부하 시험 결과도 같다. 이동 간격을 50~100ms에서 무작위로 보낸 봇 200개에서 이 지표는 **한 번도 오르지 않았다.** 무작위 간격은 사람과 구분되지 않는다는 뜻이고, 그것이 이 규칙의 정확한 한계다.

**규칙의 경계를 직접 재어 보았다.** 신고 규칙이 실제로 어디서 오르는지 `AnomalyWatch`를 가짜 시계로 돌려 확인했다(`FieldFixtures`와 같은 방법, 직접 실행).

| 넣은 입력 | 신호 |
| --- | --- |
| 1분 안에 거절 공격 60번 → 61번째 | 60번까지 없음, **61번째에 `invalid-attack`**. 300번을 더 넣어도 추가 신호 없음(세션당 한 번) |
| 정확히 50ms 간격 입력 128개 | `input-cadence` |
| 50ms에 ±1ms 무작위 지터를 섞은 입력 128개 | `input-cadence` (표준편차가 약 0.8ms) |
| 50ms에 ±3ms 균등 지터를 섞은 입력 128개 | `input-cadence` (이론상 표준편차가 정확히 2.0ms라 경계에 있고 표본에 따라 오른다) |
| 처치 601번을 5초 간격(시간당 720)으로 | `kill-rate`. 600번째까지는 없다(**초과**일 때 오른다) |
| 처치 2,000번을 7초 간격(시간당 514)으로 | 없음 |

가짜 시계의 이상적인 지터에서는 규칙이 작동한다. 이 규칙이 **현실의 네트워크에서는 6ms 정도의 흔들림에 묻힌다**는 것이 위 loopback 측정의 의미다. 규칙은 틀리지 않았지만, 입력이 도착하는 시각에 이미 섞인 잡음이 임계값보다 크다. 입력 간격이 아니라 클라이언트가 **입력을 만든 시각**(클라이언트 틱 번호)을 서버가 받아 편차를 재면 잡음이 줄지만, 그러면 매크로가 일부러 불규칙한 시각을 적어 보낼 수 있다. 상용 탐지가 한 신호가 아니라 여러 신호를 모으는 이유다.

`kill-rate`에는 다른 종류의 문제가 있다. `RecordKill`을 부르는 곳(`FieldRuntime.cs:330`)이 `await _dbWorker.RewardAsync(...)` **뒤**, 곧 게임 루프 밖이다. 이 클래스는 "게임 루프 스레드에서만 만진다"고 적혀 있지만 이 호출은 그 약속을 어기고, 스레드 안전하지 않은 `Queue`를 건드린다. 24장이 이것을 재현했다(스레드 8개가 2만 번씩 호출하면 예외가 난다). 실제 서버에서는 같은 캐릭터의 두 보상 응답이 정확히 겹쳐야 하므로 드물지만, 규칙의 입력이 깨질 수 있다.

`invalid-attack`은 `AttackNpcAsync`에서만 센다. 스킬 요청의 거절은 세지 않는다. 정상 클라이언트도 지연 때문에 쿨다운 경계에서 거절을 쌓을 수 있다(오탐 빈도는 측정하지 않았다, 19장 19.4).

### 34.8.2 신호가 사람 앞에 닿기까지

신호는 지표와 로그에서 끝나지 않고 **검토 대기표**에 올라간다. Field 게임 루프의 한 부분이다.

```csharp
    private void ReportAnomalies()
    {
        foreach (var player in _world.Players)
        {
            while (player.Anomalies.TryTakeRaised(out var kind))
            {
                _metrics.AnomalyDetected(kind);
                _logger.LogWarning("Anomaly observed. Kind={Kind} Character={CharacterId} Account={AccountId}",
                    kind, player.Admission.CharacterId, player.Admission.AccountId);
                // 사람이 볼 수 있는 검토 목록에도 올린다. 게임 루프는 결과를 기다리지 않는다.
                ReportAnomalyToReviewQueue(player.Admission.WorldId, player.Admission.AccountId, player.Admission.CharacterId, kind);
            }
        }
    }
```
*`FieldServer/World/FieldRuntime.cs:1448-1461`*

```csharp
    private void ReportAnomalyToReviewQueue(int worldId, long accountId, long characterId, string kind)
        => Task.Run(async () =>
        {
            var request = new AnomalyReportRequest { WorldId = worldId, AccountId = accountId, CharacterId = characterId, Kind = kind };
            if (!await _dbWorker.ReportAnomalyAsync(request, CancellationToken.None))
                _logger.LogWarning("Anomaly report was not stored. Character={CharacterId} Kind={Kind}", characterId, kind);
        }).Observe(_logger, "anomaly report");
```
*`FieldServer/World/FieldRuntime.cs:1469-1475`*

1452행에서 올라온 신호를 꺼내 지표(`field.anomaly.detected`)와 경고 로그를 남기고(1454~1456행), 검토 대기표 등록을 시작한다(1458행). 등록은 `Task.Run`이므로 **게임 루프는 DB 응답을 기다리지 않는다**(1470행). 실패해도 게임에는 영향이 없고, 조용히 사라지지 않도록 경고를 남긴다(1473~1474행). 이 구조의 대가는 신호가 **전달 보장이 없다**는 것이다. DBWorker 호출이 실패하면 그 신고는 로그에만 남는다.

DBWorker가 받아 Log DB에 쌓는 코드다.

```csharp
    public async Task<bool> ReportAsync(AnomalyReportRequest request, CancellationToken token)
    {
        if (request.WorldId <= 0 || request.CharacterId <= 0 || string.IsNullOrWhiteSpace(request.Kind) || request.Kind.Length > 32)
            return false;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (await ReportAttemptAsync(request, token)) return true;
            if (attempt < 3) await Task.Delay(TimeSpan.FromMilliseconds(20 * attempt), token);
        }
        return false;
    }
```
*`DBWorkerServer/AnomalyRepository.cs:29-40`*

```csharp
            var updated = await ExecuteAsync(connection, transaction, token,
                """
                UPDATE AnomalyReport
                   SET Occurrences = Occurrences + 1, LastSeenAtUnixMs = @now, Status = 'pending'
                 WHERE WorldId = @world AND CharacterId = @character AND Kind = @kind
                """,
                ("@now", now), ("@world", request.WorldId), ("@character", request.CharacterId), ("@kind", request.Kind));
```
*`DBWorkerServer/AnomalyRepository.cs:51-57`*

- 31~32행: 요청의 형식을 본다. 월드·캐릭터가 양수이고 `Kind`가 있고 32자 이내여야 한다. 내부 호출이지만 검증한다.
- 34~38행: 최대 3번 시도하고 20ms, 40ms 간격을 둔다.
- 51~57행: **같은 캐릭터의 같은 신호는 새 줄이 아니라 횟수가 는다.** 이미 있는 줄이면 `Occurrences + 1`, 마지막 시각 갱신, **`Status = 'pending'`으로 되돌린다.** 이미 검토를 마친 줄(`dismissed`, `sanctioned`)에 같은 신호가 다시 오면 다시 대기 상태가 된다. 한 번 넘겼다고 영원히 안 보이면 그 뒤에 정말 나빠진 계정을 놓치기 때문이다.

Log DB에 두는 이유는 감사 로그와 같다. 게임 트랜잭션과 함께 롤백되면 안 되고, 보존 기간이 다르다.

### 34.8.3 검토와 제재

운영자는 목록을 읽고 한 건씩 결정한다. 상태의 흐름은 이렇다.

```mermaid
stateDiagram-v2
  [*] --> pending: Field가 신호를 올림
  pending --> dismissed: dismiss (오탐 또는 자료 부족)
  pending --> sanctioned: sanction (계정 정지로 이어짐)
  dismissed --> pending: 같은 신호가 다시 오면
  sanctioned --> pending: 같은 신호가 다시 오면
```

전체 경로를 시간 순서로 보면 다음과 같다.

```mermaid
sequenceDiagram
  autonumber
  participant F as Field 게임 루프
  participant D as DBWorker
  participant L as Log DB
  participant O as 운영자(도구)
  participant S as Login /ops
  participant A as Account DB
  participant G as Gateway
  F->>D: POST /internal/anomaly/report (Task.Run, 기다리지 않음)
  D->>L: AnomalyReport 줄 갱신(횟수+1, pending)
  O->>S: GET /ops/anomaly?status=pending
  S->>L: 대기 줄 읽기
  O->>S: POST /ops/anomaly/review {decision, banMinutes, note}
  S->>L: 상태를 sanctioned로 기록(검토자, 시각, 메모)
  S->>A: AccountSanction 저장(계정 정지)
  S-->>G: Redis Pub/Sub Kick (접속 중이면 끊김)
  Note over S,A: 이후 로그인과 EnterField는 정지(33)로 거절
```

핵심 코드는 `OpsService`에 있다.

```csharp
    public async Task<OpsResult> AnomalyReviewAsync(String actor, AnomalyReviewRequest request)
    {
        var isSanction = String.Equals(request.Decision, AnomalyReviewDecision.Sanction, StringComparison.Ordinal);
        // 제재는 정지 기간을 명시해야 한다. 기간을 빠뜨린 요청이 무기한 정지가 되지 않게 한다.
        if (request.ReportId <= 0 || (request.Note?.Length ?? 0) > 200
            || (isSanction && request.BanMinutes is null or < 0)
            || (!isSanction && !String.Equals(request.Decision, AnomalyReviewDecision.Dismiss, StringComparison.Ordinal)))
            return await RejectedAsync(actor, "anomaly-review");

        var report = await _anomalies.FindAsync(request.ReportId);
        if (report is null) return OpsResult.NotFound;

        var note = request.Note ?? String.Empty;
        var status = isSanction ? "sanctioned" : "dismissed";
        if (!await _anomalies.ReviewAsync(request.ReportId, status, actor, note)) return OpsResult.NotFound;

        if (isSanction)
        {
            // 제재의 사유에는 어떤 신호를 보고 내린 결정인지를 남긴다. 나중에 임계값을 다시 정할 때의 재료다.
            var reason = String.IsNullOrWhiteSpace(note) ? $"anomaly:{report.Kind}" : $"anomaly:{report.Kind} {note}";
            await BanAsync(actor, report.AccountId, request.BanMinutes!.Value, reason);
        }

        return await AuditAsync(actor, "anomaly-review", note,
            $"report={request.ReportId} kind={report.Kind} occurrences={report.Occurrences} decision={status} banMinutes={request.BanMinutes}",
            OpsResult.Ok, report.AccountId, report.CharacterId);
    }
```
*`LoginServer/Application/Services/OpsService.cs:202-228`*

- 204~207행: 결정은 `dismiss`와 `sanction` 둘뿐이고, 메모는 200자 이내다.
- 209~214행: 기록을 찾아 **먼저 검토 상태를 기록**한다.
- 216~221행: 제재를 골랐으면 `BanAsync`를 부른다. 제재 사유에는 **어떤 신호를 보고 내린 결정인지**(`anomaly:input-cadence …`)가 남는다. 나중에 임계값을 다시 정할 때의 재료다. 제재의 결과가 한 곳(`AccountSanction`)에만 남도록 별도 경로를 만들지 않았다.
- 223~225행: 감사 로그에 한 줄을 남긴다.

`BanAsync`다.

```csharp
    public async Task<OpsResult> BanAsync(String actor, Int64 accountId, Int32 minutes, String reason)
    {
        if (accountId <= 0 || minutes < 0) return await RejectedAsync(actor, "ban", accountId);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await _sanctions.UpsertAsync(new AccountSanction
        {
            AccountId = accountId,
            Kind = AccountSanction.Ban,
            Reason = reason,
            IssuedBy = actor,
            IssuedAtUnixMs = now,
            EndsAtUnixMs = minutes == 0 ? 0 : now + minutes * 60_000L,
        });
        // 정지는 다음 로그인만 막는다. 이미 접속 중이면 끊어야 제재가 지금부터 효력을 갖는다.
        await _ops.PublishAsync(new OpsCommand { Kind = OpsCommandKind.Kick, AccountId = accountId });
        return await AuditAsync(actor, "ban", reason, $"minutes={minutes}", OpsResult.Ok, accountId);
    }
```
*`LoginServer/Application/Services/OpsService.cs:77-93`*

88행의 한 줄이 중요하다. `minutes == 0 ? 0 : now + minutes * 60_000L`, 즉 **0이면 끝나는 시각이 0(무기한)이다.** 91행에서는 정지와 함께 `Kick` 명령을 방송한다. 정지는 *다음* 로그인만 막기 때문에 이미 접속한 사람을 따로 끊어야 한다. `Kick`은 Redis Pub/Sub로 전달되고 **전달 보장이 없다**(그 순간 붙어 있지 않은 Gateway는 놓친다). 놓쳐도 DB에 남은 정지가 다음 로그인·입장에서 다시 판정된다(`ServiceGate.CheckAsync`).

운영 도구가 `banMinutes`를 생략하면 어떻게 될까. 고치기 전에는 요청 DTO의 기본값이 0이었다. 지금은 `int?`이고 비어 있으면 거절한다(아래 코드는 고친 뒤).

```csharp
/// <summary>검토 한 건을 처리한다.</summary>
public sealed class AnomalyReviewRequest
{
    public long ReportId { get; set; }
    public string Decision { get; set; } = string.Empty;

    /// <summary>제재할 때의 정지 기간(분). 0이면 무기한이다. 제재에서는 반드시 적어야 한다 - 빠뜨린 값이 무기한으로 읽히지 않게 null을 거절한다.</summary>
    public int? BanMinutes { get; set; }

    public string Note { get; set; } = string.Empty;
}
```
*`SharedProtocol/OpsDtos.cs:143-153`*

고치기 전의 `BanMinutes`는 `int` 기본 0이었고 주석이 "0이면 무기한이다"라고 말했다. **필드를 빠뜨린 제재 요청이 영구 정지가 됐다.** 직접 확인했다(아래 표 3번, 고치기 전). 위험한 기본값이었다. 저장소는 그 뒤 `BanMinutes`(검토 제재)와 `OpsBanRequest.Minutes`를 `int?`로 바꾸고, 제재에서 값이 없거나 음수면 `InvalidRequest`로 거절하게 했다(`OpsService.AnomalyReviewAsync`, `/ops/ban`은 `request.Minutes ?? -1`을 `BanAsync`가 거절). 무기한은 `0`을 명시했을 때만 된다. 거절된 요청도 감사 로그에 남는다.

**직접 실행: 신고에서 제재까지.** 임시 Login(포트 6393)에 계정을 만들고, Log DB에 신고 한 줄을 넣은 뒤(DBWorker가 하는 일을 대신한 것) 운영 API로 처리했다. 운영 키는 `ch34-ops-key`이고 행위자 이름은 `alice`다.

| 순서 | 호출 | 결과 |
| --- | --- | --- |
| 1 | `GET /ops/anomaly` (신고가 없을 때) | `{"result":0,"reports":[]}` |
| 2 | 신고 한 줄 삽입 후 `GET /ops/anomaly` | `status: pending`, `kind: input-cadence`, `occurrences: 1` |
| 3 | `POST /ops/anomaly/review` `{decision: sanction, note}` (**`banMinutes` 생략**) | (고치기 전) `{"result":0}`. `AccountSanction`에 `EndsAtUnixMs = 0`(무기한), 사유 `anomaly:input-cadence checked logs`, 발급자 `alice`. 신고는 `sanctioned`. **지금은 `{"result":1}`(`InvalidRequest`)이고 정지가 걸리지 않는다** |
| 4 | 제재된 계정이 올바른 비밀번호로 로그인 | `result: 33` (`AccountSanctioned`) |
| 5 | **같은 신고를 `dismiss`로 다시 검토** | `{"result":0}`. 신고는 `dismissed`로 바뀌었는데 **`AccountSanction` 행(무기한 정지)은 그대로 남았다** |
| 6 | `POST /ops/unban` | `{"result":0}` |

3번이 영구 정지였고, 5번은 상태 불일치를 보였다. `AnomalyReviewAsync`는 `ReviewAsync`가 **현재 상태를 보지 않고** 덮어쓰며, 이미 `sanctioned`인 줄을 `dismissed`로 바꾸어도 정지를 풀지 않는다. 신고 화면만 보는 사람은 "무죄로 처리됨"이라고 읽을 수 있지만 계정은 계속 막혀 있다. 또 `ReviewAsync`(Log DB)와 `BanAsync`(Account DB)는 **하나의 트랜잭션이 아니다.** 첫째가 성공하고 둘째가 실패하면 신고는 `sanctioned`인데 정지는 없는 상태가 남는다(코드에서 도출, 재현하지 않음). 둘 다 34.12에 올렸다.

**자동 제재를 하지 않는 이유**는 다시 강조할 가치가 있다. 위 모든 구멍(고정 임계값, 스레드 안전성, 오탐 가능성) 때문에 탐지 신호의 신뢰도는 낮다. 낮은 신뢰도의 신호로 자동 정지를 걸면 정상 사용자가 막히고, 그 비용(고객 지원, 신뢰 하락)이 봇 한 명을 놓치는 비용보다 크다. 그래서 이 저장소는 신호 → 사람의 검토 → 제재의 순서를 지키고, 같은 신호가 다시 오면 다시 대기 상태로 돌린다.

---

## 34.9 운영 API와 비밀 관리

### 34.9.1 운영 API: 키 하나와 자기 신고 행위자

운영 API(`/ops/*`)는 게임 클라이언트가 아니라 사내 도구가 부르는 경로라서 로그인 토큰이 아니라 **운영 키 헤더**로 막는다. 인증 코드는 짧다.

```csharp
    // 키 비교는 상수 시간으로 한다. 어디까지 맞았는지가 응답 시간으로 새어 나가지 않게(S02와 같은 이유).
    // 사람별 키로 들어오면 행위자는 키 주인으로 고정된다. 공용 키로 들어오면 요청 헤더의 이름을 쓴다(자기 신고).
    private bool TryAuthorize(out String actor)
    {
        actor = String.Empty;
        if (!Request.Headers.TryGetValue(KeyHeader, out var key)) return false;
        var identity = _keys.Authenticate(key.ToString());
        if (identity is null) return false;
        if (identity.Length > 0) { actor = identity; return true; }

        var claimed = ClaimedActor();
        if (String.IsNullOrWhiteSpace(claimed) || claimed.Length > OpsKeys.MaxActorLength) return false;
        actor = claimed;
        return true;
    }

    private String ClaimedActor() => Request.Headers.TryGetValue(ActorHeader, out var value) ? value.ToString() : String.Empty;

    /// <summary>인증 실패를 감사 로그에 남기고 401을 돌려준다. 응답 본문에는 이유를 싣지 않는다.</summary>
    private async Task<IActionResult> DenyAsync()
    {
        await _service.AuditDeniedAsync(ClaimedActor(), Request.Method, Request.Path.Value ?? String.Empty,
            HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        return Unauthorized();
    }
```
*`LoginServer/Api/Controllers/OpsController.cs:238-262`*

- 243~245행: **키 헤더가 없거나 맞는 키가 없으면(`OpsKeys.Authenticate`가 `null`) 거절한다.** 키가 하나도 설정되지 않았을 때도 같다. 설정 실수가 "열림"이 아니라 "닫힘"으로 실패한다. `appsettings.json`의 `Ops:ApiKey`가 빈 문자열이라 환경변수를 주지 않으면 `/ops/*`는 전부 401이다.
- 246~251행: 사람별 키(`Ops:ActorKeys:{이름}`)면 행위자는 키 주인이다(246행). 공용 키(`Ops:ApiKey`)면 행위자(`X-Ops-Actor`)가 비었거나 64자를 넘을 때 거절하고, 아니면 헤더의 이름을 쓴다(자기 신고).
- 키 비교는 `OpsKeys`가 `InternalKeySet.Matches`로 한다. 곧 34.4.7의 상수 시간 비교다. 사람별 키와 공용 키 모두 쉼표로 여러 키를 둘 수 있어 같은 방법으로 회전한다. `DenyAsync`(257~262행)는 인증 실패를 감사 로그에 남기고 401을 돌려준다.

행위자를 요구하는 이유는 감사 로그의 첫 칸이 "누가"이기 때문이다. 고치기 전에는 **행위자 이름이 자기 신고**였다. 키를 가진 사람이 어떤 이름이든 댈 수 있고, 이름과 키 사이에 연결이 없었다. 아래 표는 그때 직접 확인한 것이다. 저장소는 그 뒤 **사람별 키**(`Ops:ActorKeys:{이름}`, `OpsKeys`)를 더했다. 사람별 키로 들어오면 행위자는 키 주인으로 고정되고 헤더 값은 무시된다. 공용 키(`Ops:ApiKey`)는 호환용으로 남아 있고 그쪽은 여전히 자기 신고다. 아래 코드는 고친 뒤의 `TryAuthorize`와 `DenyAsync`다.

| 호출 (임시 Login, 운영 키 `ch34-ops-key`) | 응답 | `OpsAuditLog` 행 수 |
| --- | --- | --- |
| 헤더 없이 `GET /ops/anomaly` | 401 | 0 |
| 틀린 키+행위자 `mallory`로 `GET /ops/anomaly` | 401 | 0 |
| 맞는 키, 행위자 없음 | 401 | 0 |
| 틀린 키로 `POST /ops/ban` | 401 | 0 |
| 맞는 키+`alice`로 `GET /ops/anomaly` | 200 | 0 (조회는 기록하지 않는다) |
| 맞는 키로 `POST /ops/ban` `{accountId: 0}` | 200 `{"result":1}` (`InvalidRequest`) | 0 (고치기 전. 지금은 1, 행위 `ban`, 결과 `InvalidRequest`) |
| 맞는 키+`alice`로 `POST /ops/kick` | 200 | 1 (`alice`, `kick`, `Ok`) |
| 같은 키+행위자 **`ceo`**로 `POST /ops/kick` | 200 | 2 (`ceo`, `kick`, `Ok`) |

세 가지가 보인다.

1. **(고치기 전) 인증 실패는 감사 로그에 남지 않았다.** 키 없는 호출, 틀린 키 호출은 컨트롤러가 곧바로 401을 돌려주고 서비스에 닿지 않았다. 지금은 `DenyAsync`가 `auth-denied` 줄(행위자 `(unauthenticated)`, 상세에 주장한 이름·경로·주소)을 남긴다. 보안 문서 6절의 "모든 호출이 성공·실패 모두 `OpsAuditLog`에 남는다. 실패를 남기는 것이 특히 중요하다"는 말은 **서비스까지 간 호출**에만 맞다. "권한 없는 시도가 있었나"라는 질문에 이 표는 답하지 못한다.
2. **(고치기 전) 검증 실패(`InvalidRequest`)와 조회도 남지 않았다.** `OpsService`에서 입력 검사에 걸리면 감사 호출 앞에서 반환했고, `GET` 조회 가운데 `maintenance`, `account`, `anomaly`, `scaling`은 쓰지 않았다. 지금은 `RejectedAsync`가 거절한 요청을, `AuditReadAsync`가 조회(`maintenance-read`·`account-read`·`anomaly-read`·`scaling-read`)를 남긴다.
3. **(공용 키에서는 지금도) 행위자는 마음대로다.** `ceo`가 요청한 강제 종료가 `ceo`의 이름으로 남는다. 사람별 키로 들어오면 이름이 키 주인으로 고정된다. 키 자체의 분실·공유를 막고 진짜 신원을 확인하려면 사내 SSO가 앞에 있어야 한다. 보안 문서는 이것을 알려진 한계 1번으로 직접 적었다.

### 34.9.2 감사 로그는 사후에 쓴다

`OpsService.AuditAsync`는 상태를 바꾼 **뒤에** 감사 한 줄을 쓴다(34.8.3의 `BanAsync`가 그렇다). 쓰는 쪽은 이렇다.

```csharp
        catch (Exception e)
        {
            // 감사 기록에 실패해도 운영 명령 자체는 이미 나갔다. 서버 로그에라도 반드시 남긴다.
            _logger.LogError(e, "[OpsAuditRepository.Write] Actor: {Actor} Action: {Action} Target: {AccountId}/{CharacterId}",
                entry.Actor, entry.Action, entry.TargetAccountId, entry.TargetCharacterId);
            return false;
        }
```
*`LoginServer/Infrastructure/Ops/OpsAuditRepository.cs:52-58`*

감사 기록이 실패하면 예외를 삼키고 서버 로그에 Error로 남기며, 이제 `false`를 돌려준다(주석: "운영 명령 자체는 이미 나갔다"). `OpsService.AuditAsync`는 `false`를 받으면 성공 결과(`Ok`)를 `AuditFailed`(6)로 바꿔 응답한다. 명령은 실행됐는데 감사 로그에는 없는 상태는 여전히 가능하지만, 성공 응답으로 덮이지 않고 운영자가 알게 된다. 감사 기록이 *먼저* 성공해야 명령을 실행하는 방식(write-ahead)이나, 두 쓰기를 한 곳(아웃박스)에 묶는 방식이 상용의 정석이다. 게임 로그처럼 버려도 되는 기록이 아니므로(코드 주석: "남지 않은 GM 행위는 없었던 것과 같다") 동기로 쓰는 것은 맞지만, 순서가 반대다.

### 34.9.3 비밀 관리

이 저장소가 비밀을 다루는 원칙은 세 줄이다.

1. **비밀은 설정 파일이 아니라 환경변수로 들어온다.** `appsettings.json`의 키 값(`Ops:ApiKey`, `CharacterInfo:InternalKey`)은 빈 문자열이다. 배포 매니페스트는 `${MMORPG_KEY_GATEWAY_TO_DB_WORKER}`나 `${MMORPG_SHUTDOWN_KEY_FIELD}` 같은 자리표시자만 갖는다.
2. **비어 있으면 시작하지 않는다.** 배포 스크립트는 자리표시자를 치환하다 값이 없으면 멈춘다.

```powershell
# ${VAR} 를 배포 머신의 환경변수로 바꾼다. 값이 없으면 배포를 멈춘다 — 빈 키로 뜬 서버가 더 위험하다.
function Resolve-Value {
    param([string]$Value)
    [regex]::Replace($Value, '\$\{(\w+)\}', {
        param($match)
        $name = $match.Groups[1].Value
        $resolved = [Environment]::GetEnvironmentVariable($name)
        if ([string]::IsNullOrWhiteSpace($resolved)) { throw "Required environment variable is not set: $name" }
        $resolved
    })
}
```
*`tools/deploy/Start-Deployment.ps1:45-55`*

   Login은 `CharacterInfo:InternalKey`가 비어 있으면 기동을 거부한다.

```csharp
    if (string.IsNullOrWhiteSpace(configuration["CharacterInfo:InternalKey"]))
        throw new InvalidOperationException("CharacterInfo:InternalKey must be supplied by an environment variable.");
```
*`LoginServer/Program.cs:52-53`*

   이유는 같은 문장이다. "빈 키로 뜬 서버가 뜨지 않은 서버보다 위험하다."
3. **로그와 SQL과 백업 매니페스트에 비밀 값을 쓰지 않는다.** `*.env`와 `.local-data/`는 `.gitignore`에 있다. 저장소를 검색해 보니(`git grep`) 커밋된 PFX·PEM·개인키·키 문자열은 없고, 개발용 PFX 암호 `mmorpg-dev`만 스크립트에 있다.

로컬에서는 편의를 위해 **키 하나에서 쌍별 키를 유도한다.**

```powershell
function Get-PairKey {
    param([string]$Pair)

    $hmac = New-Object System.Security.Cryptography.HMACSHA256
    try {
        $hmac.Key = [Text.Encoding]::UTF8.GetBytes($BaseKey)
        return [BitConverter]::ToString($hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes($Pair))).Replace("-", "").ToLowerInvariant()
    }
    finally {
        $hmac.Dispose()
    }
}
```
*`tools/local/Get-InternalKeyEnvironment.ps1:24-35`*

기본 키로 HMAC-SHA256을 돌려 쌍 이름(`"gateway->db-worker"` 등)마다 다른 키를 얻는다. 유도된 키 하나가 새도 기본 키를 되돌릴 수 없으므로 *쌍 분리의 목적*은 지켜지지만, **기본 키가 새면 전부 새므로 상용에서는 하지 않는다.** 상용은 쌍마다 독립적으로 만든 비밀을 Vault·KMS·Secrets Manager 같은 저장소에서 읽는다. 저장소 연동과 자동 회전은 배포 환경의 몫이고 [33장](ch33-deploy-shutdown-backup.md)에서 다룬다.

설정 실수가 어느 쪽으로 실패하는지 모으면 일관성의 빈틈이 보인다.

| 설정 실수 | 결과 | 안전한 쪽인가 |
| --- | --- | --- |
| `Ops:ApiKey` 비어 있음 | 서버는 뜨고 모든 `/ops/*`가 401 | 닫힘 |
| `CharacterInfo:InternalKey` 비어 있음 (Login) | 기동 거부 | 닫힘 |
| 받아들일 내부 키 꾸러미가 비어 있음 | 기동 거부(`RequireCallers`) | 닫힘 |
| 배포 `${VAR}`가 비어 있음 | 배포 중단 | 닫힘 |
| 티켓·운영 명령 서명 키가 비어 있음 (Login) | 기동 거부(`Program.cs` 53~54행) | 닫힘 |
| 티켓·운영 명령·방송 서명 키가 비어 있음 (Gateway) | 기동 거부(`GatewayOptions.Validate`) | 닫힘 |
| `LoginTls` 설정과 `ServerAddress` 스킴이 어긋남 | 기동 거부(`Program.cs` 44~45행) | 닫힘 |
| `ClientLink` 인증서 경로가 비어 있음 (Gateway) | **기동 거부.** `Security:AllowPlaintext=true`를 명시했을 때만 평문(고치기 전에는 조용히 평문) | 닫힘 |
| `InternalTls` 인증서 경로가 비어 있음 (Gateway·Field) | **기동 거부.** 같은 명시가 있을 때만 평문(고치기 전에는 조용히 평문) | 닫힘 |

마지막 두 줄은 고치기 전에는 **열림**이었다. Login은 TLS 설정과 주소가 어긋나면 기동을 거부하는데, Gateway와 서버 간 링크는 인증서를 빠뜨려도 조용히 평문으로 떴다. 저장소는 그 뒤 `TransportSecurity.Require`를 더했다. `LoginTls`·`InternalTls`·`ClientLink` 셋 모두, 인증서가 없으면 `Security:AllowPlaintext=true`를 명시하지 않는 한 기동을 거부한다(프록시가 종단하는 배치와 개발 구성은 이 명시로 평문을 고른다). 설정을 빠뜨린 서버가 아무 말 없이 평문이 되는 길이 없어졌다. **남은 것**: 서버 간 HTTP(내부 키가 흐르는 구간)와 DB·Redis 연결의 TLS는 여전히 강제하지 않는다(사설망 신뢰가 설계 가정이다).

---

## 34.10 로그의 개인정보, 공급망, 취약점 신고

### 34.10.1 로그에 무엇이 남나

로그는 가장 흔한 정보 유출 경로다. 이 저장소가 로그에 남기는 민감 정보는 다음과 같다(코드 검색 결과).

| 로그 | 남는 것 | 레벨 | 위험 |
| --- | --- | --- | --- |
| `[Login] Email: …, AccountId: …` (`LoginService.cs`) | 이메일(고치기 전). 지금은 `LogMask.Fingerprint` 지문 | Information | 고치기 전에는 로그인 성공마다 이메일이 평문으로 쌓였다 |
| `VerifyAccount user not exist / pw not match` (`AccountRepository.cs`) | 이메일(고치기 전). 지금은 지문 | Error -> **Warning** | 고치기 전에는 틀린 비밀번호가 Error로 찍혀 공격 트래픽이 경보를 덮었다. 지금은 Warning이다 |
| `CreateAccount`, 잠금, 해시 갱신 | 이메일(고치기 전). 지금은 지문 | Information~Warning | 같은 이유로 지문으로 바꿨다 |
| 인계 기록 읽기 실패 (`HandoverStore.cs`) | **재개 토큰**(고치기 전). 지금은 지문 | Warning | 고치기 전에는 비밀 값이 로그에 남았다(34.3.6) |
| `[Ops] Actor … Detail: …` | 운영 행위, 공지 원문 | Information | 운영 행위의 근거로 필요하지만 공지 메시지 원문이 그대로 들어간다 |

로그인 토큰과 비밀번호는 로그에 찍히지 않는다(검색으로 확인). 이메일은 개인정보(개인 식별 정보)다. 저장소는 그 뒤 `LogMask.Fingerprint`로 이메일과 재개 토큰을 **짧은 해시 지문**(`#3fa91c2b`)으로 바꿔 남기게 했다. 같은 값끼리만 맞춰 볼 수 있어 사고 추적은 되고, 원문은 로그 수집 시스템에 퍼지지 않는다. 틀린 비밀번호는 Warning으로 낮췄다. **남은 것**: 로그 보존 기간과 접근 권한 정책은 이 저장소에 없다. 운영 로그의 공지 원문(`[Ops] ... Detail`)도 그대로 들어간다.

반대 방향의 빈틈도 있다. 사고를 조사하려면 "누가 어디서 접속했나"가 필요한데, Gateway의 접속 로그(`세션 … 접속`)에는 세션 GUID만 있고 **접속 IP를 남기는 코드를 찾지 못했다.** 개인정보 관점에서는 유리하지만, 침해 조사와 어뷰징 추적에서는 불리하다. 로그에 IP를 남길지, 남긴다면 얼마나 보관할지는 개인정보 보호 정책과 함께 정해야 하는 결정이다.

### 34.10.2 공급망: 어떤 코드를 가져다 쓰는가

보안은 우리가 쓴 코드만의 문제가 아니다. 의존하는 NuGet 패키지도 서버 안에서 우리 권한으로 돈다.

```
  <!--
    중앙 패키지 관리. 각 .csproj 는 <PackageReference Include="..." /> 만 쓰고 버전은 여기서만 정한다.
    같은 패키지가 여러 프로젝트에 흩어져 서로 다른 버전으로 갈리는 것을 막는다.
  -->
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>

  <ItemGroup Label="직렬화·네트워크">
    <PackageVersion Include="MemoryPack" Version="1.21.4" />
    <PackageVersion Include="SuperSocketLite2" Version="0.22.0" />
    <PackageVersion Include="CloudStructures" Version="3.4.2" />
    <PackageVersion Include="StackExchange.Redis" Version="2.9.32" />
  </ItemGroup>
```
*`Directory.Packages.props:3-16`*

모든 버전을 이 파일 한 곳에서 정한다(중앙 패키지 관리). 같은 패키지가 프로젝트마다 다른 버전으로 갈리는 일이 없고, 취약 버전을 올릴 때 한 줄이면 된다. 빌드 설정은 경고를 오류로 다룬다.

```
  <PropertyGroup>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
```
*`Directory.Build.props:7-11`*

실제로 확인했다. `dotnet list <프로젝트> package --vulnerable --include-transitive`를 `UnitTests`와 `GatewayServer`에 돌리자 **"지정된 프로젝트에 취약한 패키지가 없습니다"**였다(실행 당일 기준, nuget.org 취약점 정보). 전이 의존성까지 포함했다.

그러나 **부족한 것**도 분명하다.

- `Version="1.21.4"`는 "정확히 1.21.4"가 아니라 "1.21.4 **이상** 중 가장 낮은 것"이다. 정확히 고정하려면 `[1.21.4]`를 쓰거나 **잠금 파일**(`packages.lock.json`, `RestorePackagesWithLockFile`)을 켜야 한다. 이 저장소에는 잠금 파일이 없다(검색으로 확인). 전이 의존성은 복원할 때마다 같은 버전이 나온다는 보증이 없다.
- 자동 갱신·스캔 설정이 없다. 저장소에 `.github/`(Dependabot, CI 취약점 검사)가 없다. 취약점은 누가 `dotnet list package --vulnerable`을 돌릴 때만 드러난다. 경고가 오류가 되는 설정(`TreatWarningsAsErrors`)이 NuGet 감사 경고(NU1901~NU1904)까지 빌드 실패로 바꾸는지는 직접 확인하지 못했다.
- 패키지 하나는 **베타**다. `OpenTelemetry.Exporter.Prometheus.AspNetCore 1.18.0-beta.1`이다. 이 exporter는 업스트림이 베타 이름으로만 배포하므로 선택의 여지가 크지 않지만, 베타라는 사실을 기록해 두어야 한다.
- 서버의 런타임(.NET 10), Redis, MySQL 같은 **패키지가 아닌 의존**의 보안 갱신은 이 저장소 밖의 일이다. 배포 이미지·OS 갱신 정책이 필요하다.

### 34.10.3 취약점 신고 창구

창구는 저장소 루트의 `SECURITY.md`다.

```markdown
이 저장소에서 보안 문제(인증 우회, 재화·아이템 복제, 비밀값 노출, 원격 서비스 거부 등)를 발견하면 **공개 이슈에 적지 말고** GitHub 저장소의 **Security 탭 → Report a vulnerability**(비공개 취약점 제보)로 알려 주기 바란다. 제보 내용은 저장소 관리자에게만 보인다.

제보에는 다음을 적어 주면 확인이 빠르다.

- 영향을 받는 서버·파일과 커밋
- 재현 절차(로컬 실행 스크립트 기준이면 가장 좋다)
- 예상되는 피해

학습용 저장소라 별도의 지원 기간이나 보상 제도는 없다. 확인한 문제는 `main` 브랜치에서 고치고, 고친 뒤 필요하면 공개 이슈로 경위를 남긴다.
```
*`SECURITY.md:3-11`*

이 문서가 하는 일은 세 가지다. 어디로 알릴지(GitHub의 비공개 취약점 제보), 무엇을 적을지(영향 파일·커밋, 재현 절차, 피해), 그리고 **무엇을 약속하지 않는지**(지원 기간, 보상). 학습용 저장소라서 솔직하게 적었다. 공개 이슈에 적지 말라는 한 줄이 중요하다. 수정 전에 공개된 취약점은 곧 공격 방법이 되기 때문이다. 상용이라면 여기에 전용 이메일·암호화 키, 응답 시한(예: 영업일 기준 며칠 안에 접수 회신), 수정 뒤에 함께 공개하는 절차(coordinated disclosure), CVE 발급 경로가 더해진다.

---

## 34.11 실패했을 때 일어나는 일

### 34.11.1 비밀이 새면 어디까지 잃는가

비밀마다 "새면 무엇을 열어 주는가"를 적어 두면 사고 때 대응이 빨라진다. 아래 표의 마지막 두 열은 **설계 의도**와 **지금 배포 매니페스트가 실제로 주는 범위**를 구분한 것이다(34.4.8). 책이 처음 읽었을 때는 키 다섯 줄이 "모든 프로세스가 가짐"이었고, 고친 뒤의 표는 아래와 같다.

| 비밀 | 새면 열리는 것 | 의도한 범위 | 지금 실제 범위 |
| --- | --- | --- | --- |
| 비밀번호 | 그 계정 영구 | 1계정 | 1계정 |
| 로그인 토큰 | 그 계정의 Login API 수명 동안 | 1계정, 설정 수명 | 1계정, 기본 1일(`Login:TokenLifetimeMinutes`). `POST /Logout`으로 즉시 무효. Redis 덤프에는 해시만 있다 |
| 입장 티켓 | 입장 1회(계정 ID도 필요) | 30초 | 30초. 값에 서명이 붙는다 |
| 재개 토큰 | 끊긴 입장 인수(계정 ID도 필요) | 60초 | 60초 |
| `gateway→db-worker` 키 | DBWorker의 비특권 경로 호출 | Gateway 1 쌍 | Gateway와 DBWorker 프로세스만 |
| `field→db-worker` 키 | 같은 종류 | Field 1 쌍 | Field와 DBWorker 프로세스만 |
| `character-info→db-worker` 키 | **아이템 지급·캐릭터 이관·생성·삭제**(특권 경로) | CharacterInfo 1 쌍 | CharacterInfo와 DBWorker 프로세스만 |
| 서비스별 종료 키(`MMORPG_SHUTDOWN_KEY_<서비스>`) | 그 서비스의 종료. **DBWorker의 것은 DBWorker 전 경로** | 운영 도구 | 그 서비스와 운영 머신 |
| `Ops:ApiKey`(`MMORPG_OPS_KEY`), `Ops:ActorKeys:{이름}` | 계정 정지, 아이템 지급, 캐릭터 이관. 공용 키는 행위자를 마음대로 대고, 사람별 키는 행위자가 키 주인으로 고정된다 | 운영 도구 | Login 프로세스와 운영 도구 |
| Gateway 클라이언트 링크 인증서 개인키 | 이후 접속하는 클라이언트에게 서버 행세 | Gateway | Gateway |
| Redis 값 서명 키 꾸러미 | 티켓·운영 명령·채팅·파티 방송 위조 | 만드는 쪽·읽는 쪽 | Login과 Gateway. Gateway는 확인 키로 서명도 만들 수 있다. 쉼표 꾸러미로 겹침 회전, 방송은 재생 방지(60초 창) |
| Redis에 대한 쓰기 | 서명하지 않는 값(로그인 토큰 해시, 계정 lease, 파티 상태, 점검 키, 인계 기록) 변경 | 서버만 | 서버 전부(개발은 무인증) |

마지막 줄이 따로 설명할 가치가 있다. **Redis는 여전히 신뢰의 뿌리다.** 책이 처음 읽었을 때는 서버들이 Redis에 있는 티켓과 토큰을 "Login이 발급한 것"으로 믿고, 운영 명령 채널(`mmorpg:ops`)과 채팅 채널의 메시지를 **서명 없이** 믿었다. 저장소는 그 뒤 티켓과 세 채널에 서명을 붙였다(34.4.9). 운영 명령 채널의 수신 쪽 코드는 이제 이렇다.

```csharp
    private void HandleCore(ChannelMessage message)
    {
        OpsCommand command;
        // 서명이 없거나 틀린 명령은 Redis에 쓸 수 있는 누군가가 만든 것이다. 실행하지 않는다.
        if (!_signer.TryUnwrap(message.Message.ToString(), out var payload)) { logger.LogWarning("Ops command had an invalid signature and was ignored."); return; }
        try { command = JsonSerializer.Deserialize<OpsCommand>(payload); }
        catch (JsonException exception) { logger.LogWarning(exception, "Ops command was not valid JSON."); return; }
        if (command is null) return;
        // WorldId 0은 전 월드다. 그 외에는 자기 월드의 명령만 실행한다.
        if (command.WorldId != 0 && command.WorldId != options.WorldId) return;
```
*`GatewayServer/Handlers/OpsSubscriber.cs:61-70`*

64~65행의 서명 확인이 고치기 전에는 없었다. 그때는 채널에서 받은 JSON을 그대로 `OpsCommand`로 읽고 월드 번호만 보고 `Kick`·`Teleport`·`Notice`를 실행했다. Redis에 쓸 수 있는 프로세스(또는 사람)가 아무 계정이나 끊고, 캐릭터를 옮기고, 공지를 낼 수 있었다. 티켓 키를 직접 쓰면 Login을 거치지 않고 입장 자격을 만들 수도 있었다. 지금은 서명이 없는 명령과 티켓이 걸러진다. 그래도 상용은 Redis 접근을 서버 계정별로 나누고(ACL), 네트워크를 격리하고, 서명하지 않는 값(lease, 파티 상태, 점검 키)도 보호한다. 이 저장소는 서버 전체를 같은 신뢰 구역으로 두되 가장 위험한 세 길만 서명으로 닫았다.

### 34.11.2 방어가 거절할 때 서버가 하는 일

| 요청 | 거절 방식 | 이유 |
| --- | --- | --- |
| 프레임 위조·재생·내부 ID·모르는 ID | 연결을 끊는다 | 정상 클라이언트는 이런 바이트를 보내지 않는다. 응답은 공격자에게 정보를 준다 |
| 형식은 정상이나 내용이 틀린 로그인 | 오류 코드로 응답 | 정상 사용자의 실수도 같은 모양이다 |
| 한도 초과 | 조용히 버린다. 지속하면 끊는다 | 순간 폭주(화면 전환)와 공격을 구분하기 위해 |
| 규칙 위반(사거리 밖 공격) | 거절하고 횟수를 센다 | 한두 번은 지연일 수 있다. 쌓이면 신호가 된다 |
| 내부 호출의 키 불일치 | 401(누구인지 모름), 403(허용 안 됨) | 호출자는 서버이므로 정확한 코드가 디버깅에 필요하다 |
| 운영 API 인증 실패 | 401 (본문에 이유 없음) | 어느 쪽이 틀렸는지 알려 주지 않는다 |

### 34.11.3 탐지가 틀릴 때

- **오탐(정상을 치팅으로 잡음).** 자동 제재가 없으므로 정상 사용자는 불이익이 없다. 대가는 검토 목록이 오탐으로 가득 차 사람이 진짜 신호를 놓치는 것이다. 같은 신호가 세션당 한 번만 오르고 같은 캐릭터의 같은 종류가 한 줄로 합쳐지는 것이 이 위험을 줄인다(34.8.2).
- **미탐(치팅을 놓침).** 34.8.1의 측정이 보여 주듯 `input-cadence`는 현실의 흔들림에 묻힌다. 부하 시험에서 지표가 한 번도 오르지 않았다는 것은 규칙이 *옳아서 조용한지* *못 봐서 조용한지* 구분할 수 없다는 뜻이다. 이 규칙으로 잡은 봇이 없다는 사실은 봇이 없다는 증거가 아니다.
- **제재가 전달되지 않을 때.** `Kick`은 Pub/Sub라 놓칠 수 있고, 정지는 DB에 남아 다음 로그인·입장에서 막는다. 즉 이미 접속한 사람은 한동안 계속 놀 수 있다. 정지 즉시성이 필요하면 접속 중 세션에 대한 확인된 종료 경로가 필요하다.

---

## 34.12 이 저장소가 단순화한 것과 못 한 것

이 절은 이 장에서 찾은 약점을 한 표에 모은다. 별은 **먼저 고쳐야 하는 정도**다(★★★ 높음, ★★ 중간, ★ 낮음). 표는 책이 처음 읽은 시점(`b0c0135`)의 집계이고, 그 뒤 저장소가 고친 항목에는 **고쳐짐**을 붙여 현재 별과 남은 한계를 적었다. ★★★ 네 가지(I1, P1, P2, C1)는 모두 고쳐졌다. 분류는 영향의 종류다. "근거"의 확인 방법은 **직접 실행**(이 장에서 돌려 확인), **코드**(읽어서 확인), **도출**(코드와 구성에서 추론, 재현하지 않음)으로 구분한다.

### 34.12.1 정보 노출

| # | 약점 | 심각도 | 근거 | 절 |
| --- | --- | --- | --- | --- |
| I1 | **고쳐짐(대부분).** 로그인 토큰이 Redis에 평문이던 것을 SHA-256 해시 저장으로 바꿨고, `POST /Logout`과 설정 수명(`Login:TokenLifetimeMinutes`)을 더했다. 남은 것: 만료가 수명 고정이고 슬라이딩 갱신이 없다 | ★★ (고치기 전 ★★★) | 직접 실행(`GET login:1`, 고치기 전) | 34.3.4 |
| I2 | **고쳐짐.** 재개 토큰이 인계 Redis 키 이름과 경고 로그에 평문으로 남던 것을 키는 SHA-256 해시로, 로그는 지문(`LogMask`)으로 바꿨다 | ★ (고치기 전 ★★) | 코드 | 34.3.6 |
| I3 | 서버 간 HTTP에 TLS가 없어 내부 키가 평문 헤더로 흐른다(열림. 사설망 신뢰가 설계 가정) | ★★ | 코드 | 34.4.1 |
| I4 | **고쳐짐.** 이메일을 로그에 지문(`LogMask`)으로만 남기고, 틀린 비밀번호는 Warning으로 낮췄다. 남은 것: 보존·접근 정책 없음 | ★ (고치기 전 ★★) | 코드 | 34.10.1 |
| I5 | **고쳐짐(일부).** 로그인은 없는 이메일에도 더미 PBKDF2와 코드 8로 답한다. 남은 것: 계정 생성이 중복 이메일을 알려 준다. 수정 뒤 응답 시간은 재지 않았다 | ★ (고치기 전 ★★) | 직접 실행(고치기 전) | 34.3.3 |
| I6 | **고쳐짐.** TLS·구간 암호화가 기본값이 아니라 설정을 빠뜨리면 조용히 평문으로 뜨던 것을, 인증서가 없으면 `Security:AllowPlaintext=true` 명시 없이는 기동 거부로 바꿨다(`LoginTls`·`InternalTls`·`ClientLink`) | ★ (고치기 전 ★★) | 코드 | 34.9.3 |
| I7 | DB·Redis 연결이 개발 기본에서 무인증·평문이다(DB TLS 강제·검증 없음). **열림**: DB 연결 설정은 운영 작업과 겹쳐 이번에 손대지 않았다 | ★★ | 문서·30장 | 34.4.1 |
| I8 | **고쳐짐.** 로그인 토큰 비교가 상수 시간이 아니던 것을 해시의 `FixedTimeEquals` 비교로 고쳤다 | ★ | 코드 | 34.3.4 |
| I9 | 지문 고정이 SHA-1이고 만료를 보지 않는다 | ★ | 코드 | 34.4.5 |

### 34.12.2 권한 상승

| # | 약점 | 심각도 | 근거 | 절 |
| --- | --- | --- | --- | --- |
| P1 | **고쳐짐.** 배포 매니페스트가 모든 프로세스 환경에 모든 키(`ops`, 운영 API 포함)를 넣던 것을 서비스별 `Environment`로 나눴고 종료 키도 서비스마다 다르다. 남은 것: DBWorker의 `ops` 역할이 모든 경로를 여는 코드는 그대로다(그 키가 DBWorker 전용일 뿐) | ★ (고치기 전 ★★★) | 도출(매니페스트·스크립트) | 34.4.8 |
| P2 | **고쳐짐(대부분).** Redis에 쓸 수 있으면 티켓과 서명 없는 운영·채팅 명령을 위조하던 것을 HMAC 서명으로 막았고(티켓·운영 명령·채팅·파티 방송), 키 꾸러미로 겹침 회전을, 방송에는 시각·nonce 재생 방지를 더했다. 남은 것: 서명 키가 대칭이라 Gateway도 서명 가능, 서명하지 않는 Redis 값(로그인 토큰 항목, lease, 파티 상태, 점검 키, 인계 기록), 재시작 직후의 재생 창 | ★★ (고치기 전 ★★★) | 코드 | 34.4.9 |
| P3 | **고쳐짐(일부).** 사람별 운영 키(`Ops:ActorKeys:{이름}`)로 행위자를 키 주인에 묶을 수 있다. 남은 것: 공용 키(`Ops:ApiKey`)가 열려 있으면 여전히 자기 신고이고, 키 공유·분실은 코드 밖이다 | ★ (고치기 전 ★★) | 직접 실행(`ceo`, 고치기 전) | 34.9.1 |
| P4 | **고쳐짐(일부).** 인증 실패(`auth-denied`)·검증 실패·조회가 감사 로그에 남고, 기록 실패는 응답을 `AuditFailed`로 바꾼다. 남은 것: 명령 실행 뒤에 쓰는 구조(write-ahead 아님) | ★ (고치기 전 ★★) | 직접 실행(고치기 전) | 34.9.1~2 |
| P5 | DBWorker가 Field의 보상량을 표와 대조하지 않는다(Field 침해 시 임의 보상) | ★★ | 코드(19장) | 34.7.2 |
| P6 | `/internal` 인증이 POST만 대상이라, GET 내부 경로를 추가하면 인증 없이 열린다 | ★ | 코드 | 34.4.7 |

### 34.12.3 가용성

| # | 약점 | 심각도 | 근거 | 절 |
| --- | --- | --- | --- | --- |
| A1 | **고쳐짐(일부).** 주소별 동시 연결 상한(`ClientAddressGuard`)을 더했다. 남은 것: 프로세스 안의 값이라 대수만큼 늘고 NAT 뒤는 한 주소다 | ★ (고치기 전 ★★) | 도출(10초 타임아웃은 직접 실행) | 34.6.4 |
| A2 | **고쳐짐(일부).** 주소당 분당 손교환 수 상한을 더했다. 남은 것: 같은 한계(프로세스 안, NAT) | ★ (고치기 전 ★★) | 직접 실행(고치기 전, 약 13ms/회) | 34.6.4 |
| A3 | 샤드 큐 포화가 폭주한 세션이 아니라 그때 패킷을 넣던 정상 세션을 끊을 수 있다 | ★★ | 도출 | 34.6.4 |
| A4 | 계정 잠금(10회/5분)을 이용해 남의 계정을 잠글 수 있다 | ★★ | 코드·테스트 | 34.6.2 |
| A5 | `MovementBlocked`는 복구도 통지도 없어 정상 사용자가 영구 차단될 수 있다 | ★★ | 직접 실행(33건째에 차단, 5초 뒤에도 풀리지 않음) | 14장 |
| A6 | 유입 제한 초과 경고가 같은 세션에 대해 반복 기록된다(23줄) | ★ | 직접 실행 | 34.6.3 |
| A7 | 한도가 프로세스 안이라 서버 대수만큼 늘고, 프록시 뒤에서는 IP가 하나로 보인다 | ★ | 코드 | 34.6.4 |
| A8 | 채팅 `Target` 길이를 검증하지 않고 모든 채널에서 방송 객체에 싣는다 | ★ | 코드 | 34.5.3 |

### 34.12.4 부정행위

| # | 약점 | 심각도 | 근거 | 절 |
| --- | --- | --- | --- | --- |
| C1 | **고쳐짐(일부).** 이동 속도·버프 값에 상한이 없던 것에서 스킬 버프는 `SkillBuffLimits`가 표 검증과 `ApplyBuff` clamp로 막는다. 남은 것: 클래스 기본 이동 속도(`class_stat.csv`)와 NPC 속도는 범위를 검사하지 않는다 | ★★ (고치기 전 ★★★) | 코드·20장 실행 | 34.7.1 |
| C2 | `Character.Gold`에 `CHECK (Gold >= 0)`이 없고 가산에 오버플로 검사가 없다 | ★★ | 21장 실행 | 34.7.2 |
| C3 | 보상·거래·장비가 Serializable 격리 하나에 기대고, 낮추면 조용히 깨진다 | ★★ | 28장 실행 | 34.7.2 |
| C4 | (고침) 거래 정산이 lease를 보지 않고, 실패해도 Field 골드가 바뀌던 것 | ★★ | 22장 실행 | 34.7.2 |
| C5 | 봇·매크로: 가입이 무료이고, 클라이언트 무결성·다계정 분석이 없다 | ★★ | 문서·코드 | 34.7.4 |
| C6 | `input-cadence`가 현실 입력에서 잡히지 않고, 임계값에 근거 자료가 없고, 스킬 거절을 세지 않고, `RecordKill`이 루프 밖에서 호출된다 | ★★ | 직접 실행·24장 | 34.8.1 |
| C7 | **고쳐짐.** 제재 요청에서 `banMinutes`(`/ops/ban`은 `minutes`)를 빠뜨리면 영구 정지가 아니라 `InvalidRequest`로 거절한다. 무기한은 `0`을 명시할 때만이다 | - (고치기 전 ★★) | 직접 실행(고치기 전) | 34.8.3 |
| C8 | 이미 제재된 신고를 `dismiss`로 다시 처리해도 정지가 풀리지 않고, 검토와 정지가 한 트랜잭션이 아니다 | ★★ | 직접 실행·도출 | 34.8.3 |
| C9 | 채팅 어뷰징(도배·광고·욕설) 대응이 사실상 없다(금칙어 기본 꺼짐, 뮤트·신고·로그 없음) | ★ | 22장 | 34.7.5 |
| C10 | 영수증 보관(14일) 이후 같은 키 재전송은 본체를 다시 실행한다 | ★ | 28장 실행 | 34.7.2 |

### 34.12.5 문서와 코드가 어긋난 곳

| # | 문서의 말 | 코드(와 배포)의 사실 |
| --- | --- | --- |
| D1 | 보안 문서 6절: 운영 API의 "모든 호출이 성공·실패 모두 `OpsAuditLog`에 남는다" | **고쳐짐.** 고치기 전에는 인증 실패(401)와 검증 실패, 조회가 남지 않았다(직접 실행, 34.9.1). 지금은 모두 줄이 되도록 코드와 문서를 맞췄다 |
| D2 | 보안 문서 4.5절: "인터넷에 직접 노출된 Gateway 하나가 탈취되어도 그 키로 아이템을 찍어 낼 수 없게" | 고치기 전에는 `gateway→db-worker` 키만 그랬다(매니페스트가 모든 프로세스에 `ops` 키 등을 줬다). 지금은 서비스별 블록으로 나뉘어 문서와 맞는다(34.4.8) |
| D3 | 보안 문서 3.1절의 구간 표: 서버 간 HTTP는 "상수 시간 비교" | TLS가 없다는 사실이 적혀 있지 않다(34.4.1) |
| D4 | 보안 문서 3.3절: Login은 "평문 HTTP 리스너는 열지 않는다" | **고쳐짐.** 기본 `appsettings.json`은 여전히 `http://0.0.0.0:25211`이지만 인증서도 `Security:AllowPlaintext=true`도 없으면 기동을 거부하도록 코드를 맞췄고, 문서(3.3절)에 평문 명시를 적었다 |
| D5 | 패킷 규약 7절: "누적 위반이 200을 넘긴 세션은 끊는다" | 60초 창 안의 위반 200회다(보안 문서 4.2절은 맞게 적었다). 규약 문서의 "누적"이 오해를 준다 |
| D6 | `SessionRateLimiter` 주석: "종류를 셋으로만 나눈다" | 채팅이 더해져 넷이다 |
| D7 | 보안 문서 7.1절: 검토에서 `sanction`은 "계정 정지로 이어진다" | **고쳐짐.** 정지 기간을 생략하면 거절한다. 문서(6.1절)에 적었다 |
| D8 | 보안 문서 2.2절·코드 주석: 반복 횟수 210,000이 "OWASP 2023 권고 하한" | **고쳐짐.** OWASP Password Storage Cheat Sheet를 대조해 SHA-256 권고인 600,000회로 올렸고 주석·문서를 맞췄다([7장](../part3-entry/ch07-login-account.md) 7.5절) |

---

## 34.13 상용과의 거리

이 저장소가 "상용 품질"을 목표로 하더라도, 아래는 서버 코드만으로 닫히지 않는 영역이다.

| 영역 | 이 저장소 | 상용이라면 |
| --- | --- | --- |
| **안티치트** | 서버 권위+검증+탐지 신호. 클라이언트 쪽 보호 없음 | 클라이언트 무결성 검사(메모리 변조·주입·디버거 탐지), 전용 안티치트 솔루션과 서버 연동, 탐지 근거를 서버가 교차 검증 |
| **봇 탐지** | 입력 간격 편차 하나, 임계값 무근거 | 행동 모델(이동 경로·시간대·상호작용 패턴), 다계정 연관 분석, 장치 지문, 캡차 등 마찰, 결제·본인 확인 |
| **계정 보안** | PBKDF2+잠금+IP 제한. 이메일 확인 없음, MFA 없음 | 이메일·휴대폰 인증, 2단계 인증, 유출 비밀번호 대조, 로그인 알림, 기기 신뢰, 비밀번호 재설정 흐름 |
| **WAF·DDoS 방어** | 프로세스 안의 단순 제한 | 앞단 L3/L4/L7 보호(대량 트래픽 흡수), 지역·평판 차단, IP별 접속 제한을 앞단에서 |
| **비밀 관리** | 환경변수 주입, 서비스마다 필요한 키만 주입(종료 키도 서비스별), 로컬 키 유도 | Vault/KMS, 프로세스별 최소 주입, 자동 회전, 접근 감사 |
| **서버 간 인증** | 공유 키+지문 고정 TLS, 서버 간 HTTP 평문 | 사내 CA의 mTLS, 서비스 신원(SPIFFE 유형), 네트워크 정책으로 격리 |
| **감사와 책임** | 운영 감사 로그(자기 신고 행위자) | SSO 연동, 역할 분리, 불변 로그, 이상 접근 경보(SIEM) |
| **침투 시험** | 없음(단위·종단 검사만) | 정기적인 외부 침투 시험, 버그바운티 또는 책임 있는 공개 절차, 위협 모델 정기 갱신 |
| **공급망** | 중앙 버전 관리 | 잠금 파일, SBOM, 자동 갱신·스캔, 서명 검증 |
| **인시던트 대응** | 런북(33장) | 24시간 온콜, 키 유출·계정 대량 침해 시나리오 훈련, 사후 분석 |
| **개인정보** | 이메일 평문 로그 | 마스킹, 보존 기간, 삭제·열람 요청 처리, 국가별 규제 대응 |

이 목록의 대부분은 코드를 더 쓴다고 풀리지 않는다. **조직과 절차의 문제**다. 그래서 이 저장소는 "못 하는 것"을 감추지 않고 적는 것을 첫 번째 일로 삼았다.

---

## 34.14 직접 해 보기

> **안전 수칙.** 아래 실험은 **내 PC에서 직접 띄운 서버**에만 한다. 포트는 6390~6399처럼 다른 작업과 겹치지 않는 임시 번호를 쓰고, 끝나면 띄운 프로세스를 끈다. 다른 사람의 서버나 운영 중인 서비스에 같은 요청을 보내지 않는다. 이 절에서 "직접 실행"은 내가 이 장을 쓰며 돌려서 본 것이고, "코드에서 도출"은 읽고 계산한 기대값이다.

### 준비 (임시 포트에 최소 구성)

저장소 루트에서 다음을 한다. 실행 중인 다른 서버와 겹치지 않도록 빌드 산출물을 복사해 쓰고, Redis는 기본 포트가 아닌 번호로 따로 띄운다.

```powershell
dotnet build MMORPG.slnx -c Debug
# Redis: 이 저장소의 로컬 Redis는 WSL 안에 있다. 배포판 기본 인스턴스(6379)는 인증을 요구하므로 다른 포트로 띄운다.
wsl -d Ubuntu-24.04 -- bash -lc "redis-server --port 6391 --bind 0.0.0.0 --save '' --appendonly no --daemonize yes"
# 개발용 인증서(지문을 알려 준다). 끝나면 만든 pfx를 지운다.
./tools/local/New-DevCertificate.ps1 -Path ./scratch/client-link.pfx -Subject "CN=practice-client-link"
# 개발용 SQLite 데이터베이스
dotnet tools/DatabaseSetup/bin/Debug/net10.0/DatabaseSetup.dll --provider Sqlite --initialize-development --data-directory ./scratch/sqlite
```

Gateway(암호화 켬)를 임시 포트에 띄운다. 값은 연습용 문자열이다.

```powershell
$env:Gateway__Port="6392"; $env:Gateway__Redis="127.0.0.1:6391"; $env:Gateway__DbWorkerUrl="http://127.0.0.1:6399/"
$env:Gateway__DbWorkerInternalKey="practice-db"; $env:Gateway__FieldInternalKey="practice-field"; $env:Gateway__InternalKeys__ops="practice-ops"
$env:Gateway__TicketSigningKey="practice-ticket"; $env:Gateway__OpsBusKey="practice-ops-bus"; $env:Gateway__GatewayBusKey="practice-gw-bus"   # 고친 뒤에는 세 서명 키가 없으면 기동하지 않는다
$env:ClientLink__CertificatePath="./scratch/client-link.pfx"; $env:ClientLink__CertificatePassword="mmorpg-dev"
$env:ServiceIdentity__ServiceId="gateway-practice"; $env:ServiceIdentity__InstanceName="gateway-practice-a"
Start-Process dotnet -ArgumentList "GatewayServer/bin/Debug/net10.0/GatewayServer.dll" -WorkingDirectory GatewayServer/bin/Debug/net10.0 -PassThru
```

### 실습 1. 보안 관련 단위 테스트 돌리기 [직접 실행]

```powershell
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~ClientLinkSecurityTests|FullyQualifiedName~InternalKeyRingTests|FullyQualifiedName~InternalSecurityTests|FullyQualifiedName~SessionRateLimiterTests|FullyQualifiedName~ForwardAllowlistTests|FullyQualifiedName~ClientAccessTests|FullyQualifiedName~AnomalyWatchTests|FullyQualifiedName~PlayerInputTests|FullyQualifiedName~PasswordHashTests|FullyQualifiedName~CheckAuthenticatedUserTests|FullyQualifiedName~LoginLockoutTests|FullyQualifiedName~PinnedHttpClientTests|FullyQualifiedName~ProtocolCompatibilityTests"
```

기대 결과(직접 실행): `통과! - 실패: 0, 통과: 52, 건너뜀: 0, 전체: 52`. 나는 다른 빌드와 충돌하지 않게 `UnitTests.dll`을 복사해 `dotnet test <dll>`로 돌렸고, 읽는 분은 위 명령 그대로 돌리면 된다. 각 테스트가 지키는 것은 이렇다.

| 테스트 | 지키는 것 |
| --- | --- |
| `ClientLinkSecurityTests` | 양쪽이 같은 열쇠에 닿는다, 1바이트 변조 거절, 순서 어긋남(재생) 거절, 다른 지문 거절 |
| `InternalKeyRingTests` | 역할마다 다른 키, 역할 미표시 거절, 회전 중 두 키 통과, 키 없으면 기동 중단 |
| `SessionRateLimiterTests` | 창 안에서 계속 넘치면 끊고, 띄엄띄엄 넘친 것은 누적하지 않는다 |
| `PlayerInputTests` | 이동 순번 증가, 1초 30개, 창 초기화, 위반 3번에 차단 |
| `AnomalyWatchTests` | 고른 간격과 사거리 밖 공격이 신호를 올리고, 같은 신호는 한 번만 |
| `CheckAuthenticatedUserTests` | 중복 `AccountId`를 인증 전에 거절 |
| `LoginLockoutTests` | 10번째 실패에서 잠그고 잠긴 뒤에는 비밀번호 검증을 안 한다 |
| `PasswordHashTests` | 비ASCII 비밀번호가 다른 해시를 만든다, 토큰 문자 분포가 치우치지 않는다 |

"이걸 지우면 어떤 버그를 놓치나"를 물으면 대부분의 답이 분명하다(예: `ClientLinkSecurityTests`의 변조·재생 거절을 지우면 AEAD를 잘못 쓴 변경이 통과한다). 다만 `ForwardAllowlistTests`는 34.5.4에서 말한 대로 목록을 베낀 변경 감지용이라 가치가 제한적이다.

### 실습 2. 위조 프레임이 거절되는지 보기 [직접 실행]

내 Gateway(6392)에 접속하는 작은 확인 프로그램을 쓴다. 이 책은 그 프로그램을 싣지 않지만 필요한 부품은 모두 공개 API다. `ClientLinkClient.HandshakeAsync(stream, 지문, 토큰)`으로 `ClientLinkCipher`를 얻고, `cipher.Seal(프레임)`으로 봉인한 바이트를 `NetworkStream`에 쓴다. 아래 기대 결과는 직접 실행한 것이다.

| 시도 | 기대 결과 |
| --- | --- |
| 손교환 없이 평문 `LoginRequest` | 접속이 끊긴다. Gateway 로그에 `손교환 없이 패킷 전송 — 종료` |
| 봉인 프레임의 한 바이트를 `^= 0x01` | 끊긴다. `봉인 해제 실패 — 종료` |
| 같은 봉인 프레임을 두 번 | 첫째는 응답, 둘째에서 끊긴다 |
| 패킷 ID를 8001로 | 끊긴다. `내부 전용 패킷 위조` |
| 헤더 버전 바이트를 99로 | `ProtocolVersionMismatch(1008)` 응답 뒤 끊긴다 |
| 다른 지문을 믿는 클라이언트 | 클라이언트가 `thumbprint did not match the pin` 예외 |
| 로그인하지 않고 가만히 있기 | 약 10~15초에 `미인증 세션 … 타임아웃 종료` (직접 실행에서 11.9초) |

도전: 지문을 비워 두고(평문 클라이언트) 접속해 위 첫 줄과 같은 결과가 나오는지 확인한다. 반대로 Gateway를 `ClientLink__CertificatePath` 없이 띄우면 평문 클라이언트가 통과한다. 그리고 그 사실이 Gateway의 시작 로그 한 줄(`ClientLinkEncryption=False`)에만 나타나는 것을 본다(34.9.3).

### 실습 3. Login: 거절되는 토큰들과 계정 존재 노출 [직접 실행]

Login을 임시 포트(6393)에 띄운다(`ServerAddress=http://127.0.0.1:6393`, `DbConfig__Redis=127.0.0.1:6391`, 데이터 디렉터리는 위에서 만든 SQLite, `Ops__ApiKey=practice-key`, `CharacterInfo__InternalKey=practice`, `Login__InternalKeys__ops=practice`, `Security__TicketSigningKey=practice-ticket`, `Security__OpsBusKey=practice-ops-bus`. 마지막 둘이 없으면 고친 뒤의 Login은 기동하지 않는다). 그런 뒤 `curl`로 다음을 부른다.

```powershell
curl.exe -s -X POST http://127.0.0.1:6393/CreateAccount -H "Content-Type: application/json" -d '{"email":"a@example.com","password":"correct-horse-battery"}'
curl.exe -s -X POST http://127.0.0.1:6393/Login -H "Content-Type: application/json" -d '{"email":"a@example.com","password":"correct-horse-battery","clientVersion":"1.3.1"}'
curl.exe -s -X POST http://127.0.0.1:6393/WorldList -H "Content-Type: application/json" -d '{"accountId":1,"authToken":"틀린토큰"}'
curl.exe -s -X POST http://127.0.0.1:6393/WorldList -H "Content-Type: application/json" -d '{"accountId":1,"authToken":"<받은 토큰>","AccountId":2}'
```

기대 결과(직접 실행): 가입 `{"result":0}`, 로그인 25자 토큰, 틀린 토큰 `{"result":2}`, 중복 `AccountId` 키 `{"result":3}`. (고치기 전 관측) 없는 이메일은 `{"result":7}`, 틀린 비밀번호는 `{"result":8}`이고 응답 시간이 눈에 띄게 달랐다(내 PC의 Debug 빌드에서 약 7ms 대 29ms). 지금은 둘 다 `{"result":8}`이고 둘 다 PBKDF2를 돌린다. 직접 비교해 보라. 같은 분 안에 `/Login`을 30번 넘게 부르면 **429**(본문 없음)가 온다. Redis를 직접 보면 **고치기 전에는 토큰이 평문이었다.** 고친 뒤에는 `AuthToken`이 64자 16진 SHA-256 해시로 보이고 응답으로 받은 25자 토큰은 어디에도 없어야 한다(코드에서 도출, 이 장은 고친 코드로 다시 돌리지 않았다).

```powershell
wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6391 get login:1"
```

### 실습 4. 이동 위조 입력을 재현하기 [직접 실행]

14장이 `PlayerState.SetInput`을 직접 호출하는 방식으로 보였던 것을, 이번에는 신호 쪽(`AnomalyWatch`)까지 이어서 확인했다. 가짜 시계(`FakeTimeProvider`)와 테스트 프로젝트의 `FieldFixtures.Player`로 `PlayerState`를 만들고 호출했다(리플렉션으로 `internal` 도우미를 불렀다).

| 보낸 입력 | 결과 (직접 실행) |
| --- | --- |
| 순번 5, 5, 4 | 5는 수락, 같은 5와 더 작은 4는 거절 |
| 오래된 순번을 100번 | 모두 거절, `MovementBlocked`는 **아님**(순번 검사가 빈도 계수보다 먼저다) |
| 방향 (2,0) / (-1,-1) / (0,127) | 거절 / 수락 / 거절 |
| 한 순간에 40개 | **30개 수락**, **33번째 입력에서 이동 차단** |
| 5초 뒤 정상 입력 하나 | 거절, 차단은 풀리지 않음 |

이어서 규칙의 경계를 본다(34.8.1의 표). 거절된 공격 60번은 신호가 없고 61번째에 `invalid-attack`이 오른다. 정확히 50ms 간격 입력 128개는 `input-cadence`다. 처치 601번을 5초 간격으로 넣으면 `kill-rate`다.

### 실습 5. 운영 API와 감사 로그 [직접 실행]

Login을 `Ops__ApiKey=practice-key`로 띄운 상태에서 다음을 비교한다.

```powershell
curl.exe -s -i http://127.0.0.1:6393/ops/anomaly
curl.exe -s -i http://127.0.0.1:6393/ops/anomaly -H "X-Ops-Key: practice-key" -H "X-Ops-Actor: alice"
curl.exe -s -X POST http://127.0.0.1:6393/ops/kick -H "Content-Type: application/json" -H "X-Ops-Key: practice-key" -H "X-Ops-Actor: ceo" -d '{"accountId":1,"reason":"practice"}'
```

그런 뒤 Log DB의 감사 표를 센다.

```powershell
sqlite3 ./scratch/sqlite/log.db "select Actor,Action,Result from OpsAuditLog"
```

기대 결과(직접 실행): 앞의 둘은 401과 200이고, 감사 표에는 **세 번째 호출만** (`ceo`, `kick`, `Ok`)으로 남는다. 인증 실패(첫 호출)와 조회(둘째 호출)는 남지 않는다.

### 실습 6. 신고에서 제재까지 [직접 실행]

DBWorker 없이 신고를 Log DB에 직접 넣어 흐름을 본다(`AnomalyRepository`가 하는 일을 대신한다).

```powershell
sqlite3 ./scratch/sqlite/log.db "INSERT INTO AnomalyReport (WorldId,AccountId,CharacterId,Kind,Occurrences,FirstSeenAtUnixMs,LastSeenAtUnixMs,Status) VALUES (1,1,101,'input-cadence',1,0,0,'pending')"
curl.exe -s "http://127.0.0.1:6393/ops/anomaly?status=pending" -H "X-Ops-Key: practice-key" -H "X-Ops-Actor: alice"
curl.exe -s -X POST http://127.0.0.1:6393/ops/anomaly/review -H "Content-Type: application/json" -H "X-Ops-Key: practice-key" -H "X-Ops-Actor: alice" -d '{"reportId":1,"decision":"sanction","note":"practice"}'
sqlite3 ./scratch/sqlite/account.db "select AccountId,Reason,IssuedBy,EndsAtUnixMs from AccountSanction"
```

기대 결과(고치기 전의 직접 실행): 정지 행의 `EndsAtUnixMs`가 **0**(무기한)이다. 고친 뒤에는 `banMinutes`를 생략하면 `{"result":1}`이므로 `"banMinutes":1440`처럼 적어야 정지 행이 생긴다. 이어 같은 신고를 `dismiss`로 다시 처리해도 정지 행이 남는다. 마지막에 `POST /ops/unban`으로 정리한다.

### 실습 7. 키가 프로세스에 어떻게 들어가는지 읽기 [코드에서 도출]

`tools/deploy/deployment.json`의 `Services.gateway.Environment` 블록과 `Start-Deployment.ps1`의 106~113행을 읽고, 여섯 서비스 가운데 **Gateway 프로세스 환경에 들어가는 변수 목록**을 손으로 적어 본다. 공통 `Environment` 블록(79~88행)과 합친 목록이다. 그다음 `Gateway__InternalKeys__ops`는 있고 `DBWorker__InternalKeys__ops`와 `Ops__ApiKey`는 **없는지** 확인한다. 이어서 `DBWorkerServer/Program.cs`의 `AllowedFor`(96~104행)를 읽고, 만약 `ops` 키를 가진 호출자가 있다면 `/internal/gm/item`에 닿는지, 그 키가 어느 프로세스 환경에 있는지 설명해 본다. 책이 처음 읽은 매니페스트(`b0c0135`의 `git show b0c0135:tools/deploy/deployment.json`)와 비교하면 같은 질문의 답이 어떻게 달라졌는지 보인다. 이 실습은 서버를 띄우지 않는다.

### 실습 8. 취약 패키지 점검 [직접 실행]

```powershell
dotnet list tests/UnitTests/UnitTests.csproj package --vulnerable --include-transitive
dotnet list GatewayServer/GatewayServer.csproj package --vulnerable --include-transitive
```

기대 결과(내가 돌린 날 기준): 두 프로젝트 모두 "취약한 패키지가 없습니다". 결과는 날짜에 따라 달라진다.

### 정리

실습이 끝나면 띄운 프로세스와 임시 파일을 지운다. Redis는 `wsl -d Ubuntu-24.04 -- bash -lc "redis-cli -p 6391 shutdown nosave"`로 끈다. 내가 띄운 Gateway와 Login은 PID로 정확히 종료한다.

### 도전 과제

- 저장소는 토큰을 해시로 저장하고 `FixedTimeEquals`로 비교하게 고쳤다(`RedisStore.HashMatches`). 어떤 단위 테스트를 추가하겠는가? (그 테스트는 "이걸 지우면 어떤 버그를 놓치나"를 통과하는가? 예를 들어 `SetAccountInfo` 뒤 Redis에 원문이 없다는 것, 틀린 토큰이 `null`을 돌려준다는 것.)
- `SessionRateLimiter.Allow`에서 종료를 이미 요청한 세션에는 경고를 다시 남기지 않게 고쳐 보라. 23줄이 1줄이 되는지 실습 2의 폭주로 확인하라.
- 저장소는 `BanMinutes`를 필수로 만들었다(생략 거절, 0은 명시한 무기한). 이 변경이 깨뜨리는 호출자(운영 도구, 문서의 예시)는 무엇이고, `0` 자체도 거절하는 안과 비교하면 어떤 트레이드오프가 있는가?
- 저장소의 `POST /Logout`은 `login:{계정}`과 `login-generation:{계정}`을 지운다. 이미 발급된 티켓(30초)과 재개 토큰(60초), 이미 접속한 세션은 어떻게 되는가? 고정 만료를 슬라이딩 갱신으로 바꾸면 어떤 위험이 생기는가?
- `MessageSigner`는 쉼표로 이은 키 꾸러미(서명은 첫 키, 확인은 모든 키)와 발행 시각·nonce로 회전과 재생 방지를 지원한다. 재시작 직후 60초 동안의 재생을 막으려면 nonce 기억을 어디에 두어야 하는가? 시계가 60초 넘게 어긋난 서버는 어떻게 되는가?
- 입력 간격 규칙의 임계값을 정하려면 어떤 자료를 모아야 하는가? 정상 사용자 분포를 어떻게 얻겠는가?

---

## 34.15 정리와 다음 장 연결

이 장은 하나의 질문, **"누구를 믿는가"** 로 시작해 여섯 겹의 방어를 코드로 따라갔다.

- **신뢰 경계**는 클라이언트와 서버 사이에 가장 굵게, 서버 사이에는 쌍별 키로 가늘게 그어져 있다. 그러나 가는 선은 **배포가 키를 나누어 주지 않으면 효력이 없다**(34.4.8). 저장소는 배포를 서비스별로 나눠 이를 고쳤다. Redis는 여전히 신뢰의 뿌리지만, 티켓·운영 명령·방송은 서명이 맞아야 받는다(34.4.9).
- **인증 흐름**은 비밀번호에서 재개 토큰까지 갈수록 수명이 짧고 범위가 좁아지도록 설계됐다. 가장 약한 고리는 하루 사는 베어러인 로그인 토큰이다(해시로 저장하게 되었으나 로그아웃은 없다).
- **전송 구간**은 응용 계층의 ECDHE+AES-GCM이 변조·재생·강등을 막는다. 위조는 연결을 끊는 것으로 끝난다. 설정을 빠뜨리면 조용히 평문으로 뜨는 점은 약점이다.
- **입력 검증**은 싼 검사가 앞에 서는 사다리다. 가장 강한 방어는 검사가 아니라 **클라이언트가 말할 칸을 없애는 것**이다.
- **속도 제한**은 보호할 자원마다 계층이 다르다. 제한 자체가 약점이 되는 곳(계정 잠금, 샤드 큐 포화, 경고 로그)이 있다.
- **치팅 대응**은 구조적으로 막힌 것(속도핵·순간이동·가격 조작), 탐지만 하는 것(봇·매크로), 막지 못하는 것(규칙 안의 자동화, 데이터 오류)으로 나뉜다. `AnomalyWatch`는 사람 앞에 신호를 올릴 뿐 제재하지 않고, 그 기준값은 아직 근거가 없다.
- **정직한 목록**: 이 장에서 정보 노출 9건, 권한 상승 6건, 가용성 8건, 부정행위 10건, 문서와 코드가 어긋난 곳 8건을 적었다. 가장 먼저 고칠 것이던 ★★★ 네 가지(평문 토큰, 모든 프로세스에 모든 키, Redis 신뢰, 속도 값 상한)는 저장소가 모두 고쳤다. 다만 한계가 남았다. 로그아웃이 없고, Redis 서명 키는 겹침 회전이 없고 재생 방지가 없으며, 기본 이동 속도는 범위 검사가 없다.

보안은 한 번 끝나는 기능이 아니라 **방어와 공백의 목록을 계속 갱신하는 일**이다. 목록을 닫으려면 고친 것이 실제로 닫혔는지 확인하는 검증이 필요하다. 다음 [35장](ch35-testing.md)은 이 저장소의 검증 계층(단위 테스트, DB 계약 검사, 종단 검사, 부하 클라이언트)이 지금 무엇을 보증하고 무엇을 보증하지 못하는지 같은 방식으로 따라간다. [29장](../part6-concurrency/ch29-concurrency-bugs.md) 29.4.5가 짚은 "고친 결함 다섯 건 중 네 건에 회귀 시험이 없다"는 문제가 그 장의 출발점이다. 이 장에서 찾은 보안 약점은 고쳐진 뒤에도 대부분 회귀 시험이 없다. Redis 값 서명에는 구현 검사 `VerifyRedisValueSigning`이 붙었지만 토큰 해시, 키 분리, 버프 상한에는 새 시험이 붙지 않았다. 그 뒤 [36장](ch36-failures-vs-production.md)에서 겪은 실패와 상용과의 거리를 입문자의 시선으로 다시 모은다.

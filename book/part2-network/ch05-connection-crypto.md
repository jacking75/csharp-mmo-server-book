# 5장 연결과 암호화

> 문서 정리 안내: 본문에 인용된 `docs` 설계·학습 문서는 책으로 통합했다. 옛 파일명·절 번호와 문서-코드 불일치 지적은 집필 당시의 기록이며, 해당 링크는 현재 대응 장·부록으로 연결한다. 과거 검증 결과를 현재 재검증한 결과로 해석하지 않는다.

> 이 장은 클라이언트가 서버 주소를 알고 있는 순간에서 시작해, 두 프로그램이 **서로를 믿을 수 있는 비밀 통로**를 갖게 되는 순간에서 끝난다. 그 사이에 TCP 연결이 어떻게 생기고, 서버가 수천 개의 연결을 어떻게 다루고, 바이트가 오가기 전에 어떤 확인과 열쇠 교환이 일어나는지를 코드로 따라간다. 뒤 장들이 모두 "이미 연결되어 있다"고 전제하는 바닥이 여기 있다.

**먼저 알고 오면 좋은 것**: 패킷 하나가 6바이트 헤더와 본문으로 이루어진다는 것([4장](../part2-network/ch04-packets.md)), 클라이언트-서버 구조와 TCP가 무엇인지(2장), 서버가 여러 종류로 나뉜다는 것(3장). 모르는 말이 나오면 이 장 5.2에서 다시 짚는다.

**이 장을 읽고 나면** 다음을 스스로 설명할 수 있다.

1. 클라이언트가 접속하면 서버 안에서 소켓·세션·이벤트·필터가 어떤 순서로 일하고, 그 코드가 어느 스레드에서 도는가.
2. 왜 게임 패킷을 암호화해야 하고, 이 저장소가 TLS 대신 만든 **ECDHE 손교환 + AES-GCM 봉인 레코드**가 한 바이트 단위로 어떻게 생겼는가.
3. 손교환이 틀어졌을 때, 패킷을 고치거나 다시 보냈을 때, 가만히 있을 때 서버가 각각 무엇을 하는가. 그리고 이 저장소가 아직 하지 못한 것은 무엇인가.

---

## 5.1 이 장에서 풀 문제

"접속한다"는 말을 서버 쪽에서 풀어 쓰면 질문이 줄줄이 따라온다.

- **연결은 어떻게 생기고 어떻게 끝나는가?** 클라이언트가 "연결해 줘"라고 하는 순간부터 양쪽이 연결을 닫는 순간까지 운영체제와 서버 프로그램이 각각 무엇을 하는지 알아야, 나중에 "왜 이 세션이 안 사라지지?" 같은 문제를 풀 수 있다.
- **수천 개의 연결을 어떻게 한꺼번에 받는가?** 연결마다 스레드를 하나씩 붙이면 금방 한계에 닿는다. 서버가 연결을 다루는 *모델*이 필요하다.
- **내가 지금 말하는 상대가 진짜 우리 서버인가?** 누군가 중간에서 서버인 척할 수 있다.
- **오가는 바이트를 남이 보거나 고치면?** 공용 Wi-Fi에서 게임을 하는 사람을 떠올려 보자. 같은 공유기에 붙은 누군가가 패킷을 볼 수 있다면, 로그인 직후 오가는 **일회용 입장 티켓**(9장)도 함께 보인다. 그가 티켓을 먼저 쓰면 그 계정으로 들어가는 것은 그다.
- **같은 패킷을 다시 보내면?** 서버가 새 요청으로 받아들이면 구매·이동 같은 요청이 한 번 더 일어난다.
- **아무것도 안 하는 연결은?** 연결만 열어 두고 말이 없는 클라이언트가 서버의 자리(연결 수 상한)를 차지하면 정상 사용자가 못 들어온다.

앞의 세 질문은 "연결을 다루는 방법"의 문제이고, 뒤의 네 질문은 "연결 위에서 신뢰를 세우는 방법"의 문제다. 이 장은 둘을 모두 다룬다. 풀이는 두 가지 링크로 나뉜다.

- **(1) 공개 클라이언트 링크** (클라이언트 ↔ Gateway): 인터넷에 열려 있다. 이 구간에는 TLS가 없고, **프레임 위에서 같은 일을 하는 우리만의 암호화 계층**이 있다. 이 장의 중심이다.
- **(2) 서버 간 링크** (Gateway ↔ Field): 내부망이다. 여기에는 .NET의 `SslStream`으로 **TLS를 씌우고 인증서 지문을 고정**한다.

> **앞 장 요약 (4장)**: 이 저장소의 패킷은 길이·번호·버전이 든 **6바이트 헤더**와 MemoryPack으로 직렬화한 본문으로 이루어진다. TCP는 바이트의 흐름이라 "패킷의 경계"를 모른다. 그래서 받는 쪽은 헤더의 길이를 읽어 프레임 하나씩 잘라 낸다. 자세한 배치와 호환성 규칙은 [4장](../part2-network/ch04-packets.md)에 있고, 이 장은 그 프레임이 **어떻게 연결 위에 실려 오가고 어떻게 보호되는지**를 다룬다.

이 장에서 말하는 범위를 미리 정해 둔다. 이 책은 **이 저장소를 이해하기 위한 설명서**다. 암호 알고리즘을 직접 만드는 법이나 남의 시스템을 공격하는 법은 다루지 않는다. 실습은 모두 **내 컴퓨터의 로컬 개발 환경**에서 내 코드를 대상으로만 한다.

---

## 5.2 큰 그림

### 5.2.1 소켓과 TCP 연결의 일생 (신입용 짧은 설명)

**소켓(socket)**은 운영체제가 주는 "통신 끝점"이다. 서버는 소켓 하나를 특정 포트에 묶고(`bind`) 연결을 기다린다(`listen`). 이 소켓을 **리스너(listener)**라 부른다. 클라이언트가 리스너에 연결을 걸면 운영체제가 TCP의 **3-way 핸드셰이크**(SYN → SYN-ACK → ACK)를 대신 해 주고, 서버가 `accept`로 그 연결을 집어 올리면 **그 클라이언트 전용 소켓**이 하나 더 생긴다. 이후 읽기와 쓰기는 이 전용 소켓으로 한다.

연결은 둘 중 한쪽이 닫으면 끝난다. 정상적으로 닫으면 **FIN**이 가고, 비정상이면(프로세스가 죽거나, 읽지 않은 데이터가 남은 채 닫거나) **RST**가 간다. 그리고 가장 까다로운 경우가 있다. **케이블이 뽑히거나 공유기가 죽으면 FIN도 RST도 오지 않는다.** 서버는 상대가 사라졌다는 사실을 *아무 신호 없이는* 알 수 없다. 5.6에서 이것이 어떤 문제를 낳는지 본다.

```mermaid
stateDiagram-v2
  [*] --> 대기: 리스너가 포트를 연다
  대기 --> 수락됨: 클라이언트 SYN, accept
  수락됨 --> 손교환중: 세션 생성, 접속 이벤트
  손교환중 --> 봉인연결: 열쇠 교환 성공
  손교환중 --> 닫힘: 실패 (서버가 Close)
  봉인연결 --> 로그인됨: LoginRequest 통과
  봉인연결 --> 닫힘: 10초 안에 로그인 못 함, 위조 프레임
  로그인됨 --> 닫힘: FIN, RST, 서버 Close
  닫힘 --> [*]: 해제 이벤트
```

위 그림이 이 장 내내 쓰는 **한 연결의 일생**이다. 이 저장소의 Gateway 접속은 "수락됨"과 "로그인됨" 사이에 두 칸이 더 있다. 손교환(열쇠 교환)과 인증 타임아웃이다.

### 5.2.2 서버가 연결을 다루는 모델: SuperSocketLite

연결마다 스레드를 하나씩 만들어 `Read`에서 기다리게 하는 모델은 연결이 수백 개를 넘으면 스레드 수와 문맥 전환이 부담이 된다. 서버는 보통 **비동기 I/O**를 쓴다. "읽을 데이터가 오면 운영체제가 알려 줄 테니 그때 처리한다"는 방식이다. Windows에서는 이 알림이 **IOCP(I/O 완료 포트)**의 완료 스레드로 온다.

이 저장소의 Gateway는 이 모델을 직접 만들지 않고 **SuperSocketLite2**(NuGet 0.22.0, `Directory.Packages.props`)를 쓴다. 이 라이브러리가 주는 개념은 다섯 가지다.

| 개념 | 하는 일 | 이 저장소의 대응 |
| --- | --- | --- |
| **서버** (`AppServer`) | 리스너를 열고 연결을 받고 세션을 관리한다. 이벤트를 발생시킨다 | `GatewayNetworkServer` |
| **세션** (`AppSession`) | 클라이언트 연결 하나. 고유한 `SessionID`, 송신(`Send`)과 `Close`를 가진다 | `ClientSession` |
| **수신 필터** (receive filter) | 바이트 흐름에서 "요청 하나"를 잘라 낸다 | `PacketReceiveFilter` |
| **요청 정보** (request info) | 필터가 잘라 낸 결과물. 처리기가 받는 단위 | `NetworkPacket` |
| **이벤트** | 접속(`NewSessionConnected`), 해제(`SessionClosed`), 요청 수신(`NewRequestReceived`) | `OnConnected`, `OnClosed`, `OnPacketReceived` |

바이트가 들어와서 처리기에 닿기까지의 길은 이렇다(패키지 `SuperSocketLite.xml`의 설명을 근거로 한 요약이다. 라이브러리 소스는 이 저장소에 없다).

1. 운영체제가 읽기를 완료하면 **IOCP 완료 스레드**가 `ProcessReceive`를 부른다. 이 스레드는 받은 바이트를 파이프(`PipeWriter`)에 쓰고 다음 읽기를 거는 일만 한다.
2. 세션마다 도는 독립된 **파이프 읽기 태스크**(`ProcessPipeAsync`)가 파이프에서 바이트를 읽어 **수신 필터**에 먹이고, 요청이 완성될 때마다 `NewRequestReceived` 이벤트를 부른다.
3. `NewSessionConnected`는 기본값에서 **풀 스레드에 던져져** 따로 불린다. 그래서 "빠른 클라이언트의 첫 요청이 접속 핸들러보다 먼저 올 수 있다"고 문서가 경고한다.

이 이벤트들이 실제로 어느 스레드에서 불리는지는 [24장 24.3.1절](../part6-concurrency/ch24-thread-model.md#2431-gateway-①-소켓-이벤트는-어느-스레드에서-도는가)에서 Gateway와 같은 구성의 서버로 직접 확인했다. 결론만 가져오면 **우리 핸들러는 전부 풀 스레드에서 불리고, 같은 세션의 수신 이벤트도 매번 다른 풀 스레드에서 불릴 수 있다.** 그래서 이 층에서는 오래 걸리는 일을 하지 않고 곧바로 자기 전용 스레드(샤드)로 넘긴다. 이 장의 코드가 "얇은" 이유다.

### 5.2.3 접속할 때 일어나는 일 한눈에

다음 그림은 TCP 연결에서 봉인된 첫 프레임까지를 한 번에 보여 준다. 점이 지금 움직이는 패킷이고, 정지해서 봐도 번호 순서대로 읽힌다.

![TCP 연결, 평문 손교환 두 통, 봉인된 프레임이 오가는 여섯 단계](../images/ch05-connection-sequence.svg)

1. 클라이언트가 TCP 연결을 건다. 서버는 `accept`로 세션을 만들고 접속 시각을 기록한다.
2. 클라이언트가 `SecureHandshakeRequest`에 **임시 공개키**를 담아 보낸다. 평문이다.
3. 서버가 `SecureHandshakeResponse`로 자기 임시 공개키, **인증서**, **서명**을 돌려준다. 이것도 평문이다. 클라이언트는 지문과 서명을 확인하고 서버는 응답을 보낸 *뒤에* 봉인 상태를 건다.
4. 이제 모든 프레임이 `SecureFrame`에 담겨 간다. 첫 `LoginRequest`는 송신 순번 0으로 봉인된다.
5. 서버의 응답도 봉인된다. 방향마다 열쇠와 순번이 따로다.
6. 이후 모든 패킷이 같은 방식으로 오간다. 순번이 한 번이라도 어긋나면 복호가 실패하고 그 연결은 끝난다.

이 장의 나머지는 이 여섯 단계를 코드로 하나씩 따라가는 일이다.

### 5.2.4 왜 암호화가 필요한가: 도청, 변조, 재전송

공격자가 **네트워크 경로 중간**에 있다고 하자(공용 Wi-Fi, 악성 공유기, 경로상의 장비). 암호화가 없으면 그가 할 수 있는 일은 크게 셋이다. 아래 그림은 같은 패킷 한 통에 세 가지가 어떻게 일어나는지, 그리고 봉인이 있으면 각각 어떻게 막히는지를 한 장에 담은 것이다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant M as 경로 중간의 누군가
  participant G as Gateway
  C->>M: 평문 패킷 (티켓이 보인다)
  Note over M: 도청 (비밀성 침해)
  M->>G: 한 바이트를 고쳐서 전달
  Note over M,G: 변조 (무결성 침해)
  M->>G: 예전에 본 패킷을 그대로 다시 전달
  Note over M,G: 재전송 (새로움 침해)
  C->>M: 봉인된 프레임 (암호문 + 태그)
  Note over M: 도청: 내용을 알 수 없다
  M->>G: 한 바이트 변조
  Note over G: 태그가 맞지 않아 거절하고 연결을 끊는다
  M->>G: 같은 프레임 재전송
  Note over G: 순번이 맞지 않아 거절하고 연결을 끊는다
```

여기에 하나가 더 있다. **서버 사칭**이다. 중간의 누군가가 "내가 Gateway다"라고 하면 클라이언트는 어떻게 아는가? 그래서 암호화는 네 가지 성질을 함께 요구한다.

| 막으려는 일 | 필요한 성질 | 이 저장소의 수단 |
| --- | --- | --- |
| 도청 | 비밀성 | AES-256-GCM 암호화 |
| 변조 | 무결성 | GCM 인증 태그 (겉 헤더까지 덮는다) |
| 재전송, 순서 바꾸기 | 새로움 | 방향별 순번을 nonce에 섞는다 |
| 서버 사칭 | 서버 인증 | 인증서 지문 고정 + 손교환 전문 서명 |
| 손교환 지우기 (강등) | 강등 방지 | 지문을 가진 클라이언트는 평문을 거절하고, 암호화를 켠 서버는 손교환 전 패킷을 거절한다 |

한 가지 구분을 해 두자. 이 장의 암호화는 **전송 구간의 보호**다. 게임 규칙을 어기려는 *정상 연결을 가진 사용자*(속도핵, 아이템 복제 시도)는 암호화로 막히지 않는다. 암호화된 연결 위에서 서버가 모든 요청을 검증하는 이야기는 [34장 34.5.1절](../part7-operations/ch34-security-cheat.md#3451-문-앞의-사다리)과 [34장 34.7.1절](../part7-operations/ch34-security-cheat.md#3471-속도핵과-순간이동-말할-칸이-없다)에서 다룬다.

### 5.2.5 세 가지 도구: 키 합의, 서명, 인증 암호

암호 코드를 읽기 전에 도구 세 가지를 짧게 알아 두자. 수학은 필요 없고 "무엇을 해 주는가"만 알면 된다.

- **키 합의 (ECDH)**: 두 사람이 각자 **비밀 숫자**를 만들고 그에 대응하는 **공개 숫자**만 서로에게 보낸다. 신기하게도 각자 "내 비밀 + 상대의 공개"로 계산하면 **둘이 같은 값**이 나오고, 공개 숫자만 본 도청자는 그 값을 계산할 수 없다. 물감 섞기에 비유하면 쉽다. 서로 비밀 색을 공통 바탕색에 섞어 보내고(공개), 받은 것에 다시 자기 비밀 색을 섞으면 최종 색은 같지만, 중간 색만 본 사람은 비밀 색을 뺄 수 없다. 이 저장소는 **임시(ephemeral) 키**를 쓴다. 연결마다 새로 만들고 버리므로 나중에 서버 인증서의 개인키가 유출돼도 이미 지나간 연결은 풀 수 없다. 이를 **전방 비밀성**이라 한다. (**ECDHE**의 마지막 E가 ephemeral이다. 곡선은 NIST P-256.)
- **서명**: 개인키로 만들고 공개키(인증서 안에 있다)로 검증한다. "이 개인키의 주인이 이 내용을 확인했다"는 증거다.
- **인증 암호 (AEAD, 여기서는 AES-256-GCM)**: 암호화와 **인증 태그** 생성을 한 번에 한다. 태그는 "암호문과 덧붙인 헤더가 한 바이트도 안 바뀌었다"는 도장이다. 입력이 셋이다. **열쇠**, **nonce**(같은 열쇠로 *한 번만* 쓰는 12바이트 수), **AAD**(암호화하진 않지만 태그가 덮는 덧붙인 데이터). 같은 열쇠에 nonce를 두 번 쓰면 안전이 무너진다.

그리고 열쇠를 만드는 도구 하나. **HKDF**는 키 합의에서 나온 32바이트짜리 "비밀"을 용도별 열쇠 여러 개로 늘리고 갈라 주는 함수다.

### 5.2.6 이 저장소의 두 가지 링크

![공개 클라이언트 링크와 서버 간 링크의 비교표](../images/ch05-two-links.svg)

가장 눈에 띄는 차이는 **왜 두 가지인가**다. 서버 간 링크는 우리가 `TcpListener`로 직접 연 소켓이라 `SslStream`을 그대로 씌울 수 있다. 반면 클라이언트 링크는 SuperSocketLite가 받는다. 이 라이브러리에는 TLS 종단이 없다. `docs/security.md`는 "빌드된 어셈블리에 `AsyncSocketSession`과 `UdpSocketSession` 뿐이고 `SslStream`을 쓰는 세션이 없다"고 적었다. 같은 주장을 직접 확인해 보았다. 패키지 어셈블리(`SuperSocketLite.dll`)의 바이트에서 `SslStream`, `SslProtocols`, `X509Certificate`라는 이름을 찾아보니 **한 건도 없었다**(실행 확인, 5.8에 한계를 적는다). 전송을 갈아 끼우면 이미 만든 수신 경로를 통째로 다시 짜야 하므로, 이 저장소는 **프레임 위에서** TLS 1.3과 같은 재료를 써서 같은 일을 하기로 했다. 선택의 배경은 [docs/security.md](../part7-operations/ch34-security-cheat.md)의 3.3절과 [docs/network-protocol.md](ch04-packets.md)의 0절에 있다.

**역할 분담**: 이 장은 두 링크가 **어떻게 동작하는지**(원리와 구현 따라가기)를 설명한다. 같은 구조를 공격자의 눈으로 보는 이야기, 곧 위협 모델, 키 회전, 신뢰 경계, 아직 열려 있는 공백은 [34장 34.4.1절](../part7-operations/ch34-security-cheat.md#3441-구간마다-방식이-다르다)에서 다룬다. 겹치는 코드는 이 장에서 "원리를 익히는 순서"로, 34장에서 "무엇이 비어 있는가"의 순서로 읽는다.

### 5.2.7 새로 나오는 말

| 말 | 뜻 | 어디에 있나 |
| --- | --- | --- |
| **세션(session)** | 서버가 클라이언트 연결 하나에 붙인 객체. `SessionID`로 구분한다 | `ClientSession` |
| **수신 필터** | TCP 바이트 흐름에서 프레임 하나를 잘라 내는 규칙 | `PacketReceiveFilter` |
| **손교환(handshake)** | 본 통신 전에 서로를 확인하고 열쇠를 나누는 절차 | `ClientLinkClient`, `ClientLinkHandshake` |
| **전문(transcript)** | 손교환에서 오간 것 가운데 서명 대상이 되는 부분. 여기서는 두 공개키를 이은 바이트 | `ClientLinkSecurity.Transcript` |
| **봉인 레코드(sealed record)** | 프레임 하나를 암호화해 겉 헤더와 태그를 붙인 것 | `SecureFrame`, `ClientLinkCipher` |
| **AAD / nonce / 태그** | 5.2.5의 AEAD 세 입력과 출력 | `ClientLinkCipher.Seal` |
| **지문(thumbprint)과 고정(pinning)** | 인증서 바이트의 SHA-1 해시를 지문이라 하고, 미리 알아 둔 지문과 정확히 같은 인증서만 믿는 방식을 고정이라 한다 | `CertificatePin`, `ClientLinkSecurity.Verify` |
| **인증 타임아웃** | 접속 뒤 일정 시간 안에 로그인하지 못한 연결을 끊는 규칙 | `AuthTimeoutMonitor` |
| **유령 세션** | 이미 닫혔는데 서버의 목록에 남은 세션 | [24장 24.5.1절](../part6-concurrency/ch24-thread-model.md#2451-접속해제-이벤트의-순서-유령-세션-재현) |

정식 정의는 [용어집](../appendix/a-glossary.md)에 있다.

---

## 5.3 코드 따라가기 1: 연결을 받는 서버

### 5.3.1 서버 클래스: 상속, 설정, 시작

Gateway의 네트워크 계층은 `GatewayNetworkServer` 한 클래스다. 선언에서 이미 5.2.2의 개념이 모두 보인다.

```csharp
public sealed class GatewayNetworkServer : AppServer<ClientSession, NetworkPacket>, IHostedService
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:22`*

`AppServer<ClientSession, NetworkPacket>`를 상속한다. 첫 번째 형식 인자가 **세션 클래스**, 두 번째가 **요청 정보 클래스**다. `IHostedService`도 구현해서 .NET 호스트가 `StartAsync`와 `StopAsync`로 켜고 끄게 한다. 생성자는 수신 필터를 지정하고 이벤트 세 개를 연결한다.

```csharp
        : base(new DefaultReceiveFilterFactory<PacketReceiveFilter, NetworkPacket>())
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:63`*

```csharp
        NewSessionConnected += OnConnected;
        SessionClosed += OnClosed;
        NewRequestReceived += OnPacketReceived;
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:84-86`*

`DefaultReceiveFilterFactory<PacketReceiveFilter, NetworkPacket>`는 "연결이 생길 때마다 `PacketReceiveFilter`를 하나씩 만들어 그 연결에 붙여라"는 공장이다. 필터는 바이트 흐름의 **상태**(어디까지 읽었나)를 들고 있으므로 연결마다 따로여야 한다. 이벤트 연결 세 줄은 5.3.4와 5.3.5에서 본다.

서버를 켜는 순서는 `StartAsync`에 있다.

```csharp
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!Setup(new RootConfig(), BuildNetworkConfig(), logFactory: new SerilogLogFactory()))
        {
            throw new InvalidOperationException("게이트웨이 네트워크 설정 실패");
        }

        _loginHandler.RegisterTo(_dispatcher);
        _fieldAdmissionHandler.RegisterTo(_dispatcher);
        _moveInputHandler.RegisterTo(_dispatcher);
        _equipmentHandler.RegisterTo(_dispatcher);
        _fieldRequestHandler.RegisterTo(_dispatcher);
        _leaveFieldHandler.RegisterTo(_dispatcher);
        _chatHandler.RegisterTo(_dispatcher);
        _partyHandler.RegisterTo(_dispatcher);
        _socialHandler.RegisterTo(_dispatcher);
        _dispatcher.Start();
        _redis.Start();
        _authTimeout.Start();

        if (!Start())
        {
            throw new InvalidOperationException("게이트웨이 네트워크 시작 실패");
        }

        _logger.LogInformation("게이트웨이 시작. Port={Port} ClientLinkEncryption={Encrypted}", _options.Port, _clientLink.Enabled);
        return Task.CompletedTask;
    }
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:89-116`*

읽는 순서가 중요하다.

- **88행** `Setup`으로 설정을 넘긴다. 실패하면 예외를 던져 프로세스를 시작하지 못하게 한다. 로그 팩토리로 Serilog를 연결한다.
- **93~101행** 패킷 처리기들을 디스패처에 등록하고, **102~104행**에서 디스패처 스레드, Redis 스레드, 인증 타임아웃 타이머를 켠다.
- **106행** 마지막에 `Start()`로 **리스너를 연다.** 처리 스레드를 먼저 세우고 문을 맨 나중에 여는 순서다. 반대로 하면 문을 열자마자 들어온 패킷을 처리할 곳이 아직 없다.
- **111행** 로그 한 줄에 `ClientLinkEncryption`이 찍힌다. 암호화가 켜져 있는지 **로그 한 줄로만** 알 수 있다는 점은 5.8에서 다시 본다.

끌 때는 반대 순서다(`StopAsync`, 115~125행). 인증 타임아웃 타이머 → 네트워크 → Redis 스레드 → 입장 처리기 → 패킷 스레드 순으로 멈춰 남은 작업을 흘려보낸다.

설정(`BuildNetworkConfig`)은 연결의 한도를 정한다.

```csharp
    private IServerConfig BuildNetworkConfig() => new ServerConfig
    {
        Name = _options.Name,
        Ip = "Any",
        Port = _options.Port,
        Mode = SocketMode.Tcp,
        MaxConnectionNumber = _options.MaxConnectionNumber,
        // 봉인된 프레임은 안쪽보다 길다. 설정값은 게임 프레임의 상한을 뜻하므로 여기서 겉봉만큼 더한다 —
        // 그러지 않으면 가장 큰 시야 패킷이 봉인되는 순간 SuperSocketLite 가 그 세션을 끊는다.
        MaxRequestLength = _options.MaxRequestLength + ClientLinkCipher.Overhead,
        ReceiveBufferSize = _options.ReceiveBufferSize,
        SendBufferSize = _options.SendBufferSize,
    };
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:130-142`*

| 항목 | 값 | 뜻 |
| --- | --- | --- |
| `Mode` | `SocketMode.Tcp` | TCP로 받는다 (라이브러리는 UDP 모드도 있다) |
| `MaxConnectionNumber` | `appsettings.json`에서 2000 | 동시에 열 수 있는 연결 상한 (5.6.3) |
| `MaxRequestLength` | 8192 + 22 | 요청 하나의 최대 길이. 봉인된 프레임이 안쪽보다 22바이트 길어서 **겉봉만큼 더한다** |
| `ReceiveBufferSize`, `SendBufferSize` | 8192 | 소켓 버퍼 크기 |

이 설정에서 **없는 것**도 중요하다. `ClearIdleSession`(유휴 세션 정리), `KeepAliveTime`, `SyncSessionConnectedEvent` 같은 항목이 없다. 없으면 라이브러리 기본값이 적용된다. 기본값이 무엇인지 `ServerConfig` 기본 인스턴스를 만들어 출력해 보았다(실습 6, 실행 확인).

| `ServerConfig` 기본값 | 값 |
| --- | --- |
| `MaxConnectionNumber` | 100 |
| `ClearIdleSession` | `False` |
| `IdleSessionTimeOut`, `ClearIdleSessionInterval` | 300초, 120초 (정리를 켰을 때만 쓰인다) |
| `KeepAliveTime`, `KeepAliveInterval`, `KeepAliveRetryCount` | 600초, 60초, 5회 |
| `SyncSessionConnectedEvent` | `False` |
| `SendTimeOut` | 5000 (밀리초) |

따라서 **Gateway는 유휴 세션 정리를 켜지 않았고**, 접속 이벤트는 풀 스레드에 던져진다. 접속 한도 2000은 라이브러리 기본값(100)이 아니라 이 저장소가 올린 값이다. KeepAlive 기본값(600초/60초/5회)이 실제 소켓 옵션으로 적용되는지는 라이브러리 소스가 없어서 **확인하지 못했다**.

### 5.3.2 필터: 바이트의 흐름에서 프레임 하나를 잘라 낸다

TCP는 바이트 흐름이라 "패킷이 몇 번 나뉘어 도착할지"를 모른다. 한 번의 읽기에 프레임이 반쪽만 올 수도, 세 개가 한꺼번에 올 수도 있다. 그래서 필터가 헤더를 읽어 길이를 알아내고 그만큼 모일 때까지 기다린다.

```csharp
// 고정 크기 헤더를 먼저 읽어 바디 길이를 파악하는 수신 필터.
public sealed class PacketReceiveFilter : FixedHeaderReceiveFilter<NetworkPacket>
{
    public PacketReceiveFilter()
        : base(PacketHeader.Size)
    {
    }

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

    protected override NetworkPacket ResolveRequestInfo(ReadOnlySequence<byte> header, ReadOnlySequence<byte> body)
    {
        var data = new byte[header.Length + body.Length];

        header.CopyTo(data);
        if (!body.IsEmpty)
        {
            body.CopyTo(data.AsSpan((int)header.Length));
        }

        return new NetworkPacket(data);
    }
}
```
*`GatewayServer/Networking/PacketReceiveFilter.cs:12-51`*

`FixedHeaderReceiveFilter<T>`는 "고정 크기 헤더 + 길이가 헤더에 적힌 본문" 모양의 프로토콜을 위한 기반 클래스다. 우리는 두 메서드만 채운다.

- **`GetBodyLengthFromHeader`** (20~37행): 헤더 6바이트에서 `TotalSize`를 읽어 **본문 길이 = 전체 − 6**을 돌려준다. 헤더보다 작은 값이거나 **봉인 프레임의 상한**(`SecureFrame.MaxSize` = 8192 + 22)을 넘으면 `-1`을 돌려준다. 문서에 따르면 음수는 라이브러리의 `ValidateBodyLength`가 필터를 오류 상태로 만들고 **세션을 끊게** 한다. 길이가 거짓말인 헤더를 믿고 계속 읽으면 프레이밍이 영영 어긋나기 때문이다.
- **`ResolveRequestInfo`** (39~50행): 헤더와 본문 조각을 이어 붙여 `NetworkPacket`(요청 정보)을 만든다. 이 객체가 `NewRequestReceived` 이벤트로 올라간다.

상한이 **봉인 프레임 기준**이라는 점이 5.4와 이어진다. 봉인은 프레임을 22바이트 키우므로, 상한을 안쪽 기준(8192)으로 두면 가장 큰 시야 패킷이 봉인되는 순간 프레임이 상한을 넘어 세션이 끊긴다. 설정의 `MaxRequestLength`와 필터 상한을 **같이** 올린 이유다.

### 5.3.3 세션과 등록소

`ClientSession`이 연결 하나를 대표한다. 5.2.2의 `AppSession`을 상속하고 암호화 상태를 덧붙였다.

```csharp
public class ClientSession : AppSession<ClientSession, NetworkPacket>
{
    private ClientLinkCipher _cipher;
    private readonly object _sendGate = new();
    private bool _closed;
```
*`GatewayServer/Networking/ClientSession.cs:10-14`*

`_cipher`(봉인 상태), `_sendGate`(송신 순서용 자물쇠), `_closed`(이미 닫혔는가)가 필드의 전부다. 암호화 부분은 5.4.8에서 읽는다.

살아 있는 세션의 명부는 `ClientConnectionRegistry`다.

```csharp
public sealed class ClientConnectionRegistry
{
    private sealed record Entry(ClientSession Session, DateTime ConnectedAtUtc);

    private readonly ConcurrentDictionary<string, Entry> _sessions = new();
    private readonly ILogger<ClientConnectionRegistry> _logger;

    public ClientConnectionRegistry(ILogger<ClientConnectionRegistry> logger, GatewayMetrics metrics)
    {
        _logger = logger;
        metrics.ObserveSessions(() => _sessions.Count);
    }

    public void Register(ClientSession session)
        => _sessions[session.SessionID] = new Entry(session, DateTime.UtcNow);

    public void Unregister(string sessionId) => _sessions.TryRemove(sessionId, out _);

    public bool IsConnected(string sessionId) => _sessions.ContainsKey(sessionId);

    // 세션 ID와 접속 시각(UTC)의 현재 스냅샷. 열거 중 변경돼도 안전하다.
    public IReadOnlyList<(string SessionId, DateTime ConnectedAtUtc)> Snapshot()
        => _sessions.Select(kv => (kv.Key, kv.Value.ConnectedAtUtc)).ToList();

    public void Close(string sessionId)
    {
        if (_sessions.TryGetValue(sessionId, out var entry))
        {
            entry.Session.Close();
        }
    }
```
*`GatewayServer/Networking/ClientConnectionRegistry.cs:14-44`*

- `ConcurrentDictionary<string, Entry>`: 접속 이벤트(풀 스레드), 해제 이벤트(풀 스레드), 송신(샤드 스레드), 타이머가 **동시에** 만지므로 스레드 안전한 사전을 쓴다.
- **`Entry`는 세션과 접속 시각**을 함께 든다(16행). 접속 시각은 라이브러리의 시계에 기대지 않고 `DateTime.UtcNow`로 직접 기록한다(28행). 인증 타임아웃이 이 값으로 나이를 잰다(5.6.2).
- `Snapshot()`은 사전을 **복사해서** 돌려준다. 순회 중에 다른 스레드가 항목을 넣고 빼도 안전하다.

송신 쪽은 이렇다.

```csharp
    public void Send(string sessionId, byte[] data)
    {
        if (!_sessions.TryGetValue(sessionId, out var entry))
        {
            return;
        }

        try
        {
            // 봉인 순번 발급부터 송신 큐 등록까지 세션별로 직렬화한다.
            entry.Session.SendFrame(data);
        }
        catch (Exception ex)
        {
            // 전송 타임아웃 등이 발생할 수 있다.
            _logger.LogError(ex, "세션 {SessionId} 전송 실패", sessionId);
            entry.Session.SendEndWhenSendingTimeOut();
            entry.Session.Close();
        }
    }
```
*`GatewayServer/Networking/ClientConnectionRegistry.cs:46-65`*

`Send`는 사전에서 세션을 찾아(없으면 조용히 버린다) `SendFrame`에 맡긴다. 보내다가 예외가 나면(전송 타임아웃 등) 오류를 기록하고 `SendEndWhenSendingTimeOut()`을 부른 뒤 세션을 **닫는다**. 이 메서드의 설명서(패키지 XML)가 이유를 적었다. `Send` 시간 초과 예외가 난 뒤에는 소켓이 "보내는 중" 상태로 남아 있어서 `Close`만 부르면 보내기가 끝나기를 기다리며 끊기지 않는다. 그래서 먼저 보내기 상태를 취소해 **즉시 끊기게** 하는 것이다. **보내려고 해 보기 전에는 상대가 사라졌는지 모른다**는 점이 5.6.4의 주제다.

### 5.3.4 접속·해제 이벤트

세션이 생기고 사라질 때 불리는 두 핸들러다.

```csharp
    private void OnConnected(ClientSession session)
    {
        try
        {
            // 로그인 전이라 이 연결이 누구인지 모른다. 주소 단위 상한을 넘으면 등록하기 전에 끊는다.
            var address = AddressOf(session);
            if (!_addressGuard.TryAcquire(address))
            {
                _logger.LogWarning("세션 {SessionId} 주소 {Address} 동시 연결 상한 초과 — 종료", session.SessionID, address);
                session.Close();
                return;
            }
            session.CountedAddress = address;
            _connections.Register(session);
            _logger.LogInformation("세션 {SessionId} 접속", session.SessionID);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "세션 {SessionId} 접속 처리 실패", session.SessionID);
            session.Close();
        }
    }

    private void OnClosed(ClientSession session, CloseReason reason)
    {
        try
        {
            // 상한 초과로 거절된 연결은 센 적이 없으므로 돌려주지 않는다.
            if (session.CountedAddress is { } address) _addressGuard.Release(address);
            _connections.Unregister(session.SessionID);
            _dispatcher.Enqueue(NetworkPacket.ClientDisconnected(session.SessionID));
            _logger.LogInformation("세션 {SessionId} 접속 해제: {Reason}", session.SessionID, reason);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "세션 {SessionId} 접속 해제 처리 실패", session.SessionID);
        }
    }
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:147-184`*

(`OnConnected`의 `_addressGuard.TryAcquire`는 주소(IP)별 동시 연결 상한이고 `OnClosed`가 자리를 돌려준다. 상한을 넘은 연결은 등록 전에 끊는다. 34장 34.6.4에서 다룬다.)

해야 할 일은 일부러 얇다. 접속하면 **등록소에 넣는다**(`Register`). 해제되면 **등록소에서 빼고**(`Unregister`), 패킷 처리 스레드에 **`ClientDisconnected` 내부 패킷**을 넣는다. 이 통지를 풀 스레드에서 바로 처리하지 않고 큐에 태우는 까닭은 그 세션의 이전 패킷들(예: 막 끝난 로그인)이 **먼저 처리되어야** 하기 때문이다. 두 핸들러 모두 `try/catch`로 감쌌다. 이벤트 핸들러에서 새는 예외는 라이브러리 안쪽으로 올라가기 때문이다.

해제 사유(`CloseReason`)도 로그에 남는다. 이 장의 실험에서 본 값은 세 가지였다. 클라이언트가 정상적으로 닫으면 `ClientClosing`, 연결이 비정상으로 끊기면 `SocketError`, 서버가 `Close()`를 부르면 `ServerClosing`이다. 라이브러리에는 `ProtocolError`(필터가 프레임을 거부했을 때), `TimeOut`, `ApplicationError` 등도 있다(`CloseReason` 열거형 문서).

여기에는 알려진 허점이 있다. **접속 이벤트와 해제 이벤트가 서로 다른 풀 스레드에서 불려 순서가 보장되지 않는다.** 해제가 먼저 오면 `Unregister`가 헛돌고 곧이어 `Register`가 이미 닫힌 세션을 등록해서 **영영 안 지워지는 유령 세션**이 생긴다. 이 장에서 다시 설명하지 않는다. 1,500번 접속 실험으로 재현한 결과와 `SyncSessionConnectedEvent = true`로 바꿨을 때 0이 되는 것까지 [24장 24.5.1절](../part6-concurrency/ch24-thread-model.md#2451-접속해제-이벤트의-순서-유령-세션-재현)에 있다. 이 장은 그 결과를 연결 수명 관점에서 5.6.4에서 한 번 더 쓴다.

### 5.3.5 수신 이벤트: 받은 프레임을 어디로 보내는가

필터가 프레임 하나를 잘라 내면 `OnPacketReceived`가 불린다. 연결의 **상태에 따라 세 갈래**로 나뉜다. 이 메서드가 이 장의 중심 코드다.

```csharp
    private void OnPacketReceived(ClientSession session, NetworkPacket packet)
    {
        try
        {
        // 손교환이 끝난 연결은 봉인된 프레임만 보낸다. 봉인을 여기서 풀어 안쪽 프레임을 그대로 태운다 —
        // 그 아래(처리기·유입 제한·위조 검사)는 암호화가 있는지조차 알 필요가 없다.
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

        packet.SessionId = session.SessionID;
        _dispatcher.Enqueue(packet);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "세션 {SessionId} 패킷 처리 실패", session.SessionID);
            session.Close();
        }
    }
```
*`GatewayServer/Networking/GatewayNetworkServer.cs:186-236`*

(손교환 요청 앞의 `AllowHandshake`는 주소당 분당 손교환 수 상한이다. 손교환 한 번이 키쌍 생성과 RSA 서명을 일으키기 때문이다. 34장 34.6.4.)

세 갈래를 흐름도로 그리면 이렇다.

```mermaid
flowchart TD
  A[프레임 수신] --> B{세션에 Cipher가<br/>있는가}
  B -->|있다 손교환 끝남| C{겉 번호가 SecureFrame이고<br/>TryOpen이 성공하는가}
  C -->|예| D[안쪽 프레임으로 새 NetworkPacket을 만들어<br/>디스패처 큐에 넣는다]
  C -->|아니오| E[경고 로그 후 Close<br/>봉인 해제 실패]
  B -->|없다| F{번호가<br/>SecureHandshakeRequest인가}
  F -->|예| G[TryComplete 호출<br/>실패하면 Close]
  F -->|아니오| H{암호화를 켠 Gateway인가}
  H -->|예| I[경고 로그 후 Close<br/>손교환 없이 패킷 전송]
  H -->|아니오| J[평문 그대로<br/>디스패처 큐에 넣는다]
```

- **175~188행 (봉인된 연결)**: `session.Cipher`가 있으면 이 연결은 손교환을 마친 것이다. 이제부터 오는 프레임은 **전부 봉인되어 있어야 한다.** 겉 번호가 `SecureFrame`(1999)이 아니거나 `TryOpen`이 실패하면 위조 또는 순서 어긋남으로 보고 **연결을 끊는다**. 열린 안쪽 프레임으로 새 `NetworkPacket`을 만들어 디스패처에 넣는다. 그 아래(처리기, 유입 제한, 위조 검사)는 암호화가 있는지조차 알 필요가 없다.
- **190~194행 (손교환 요청)**: 아직 `Cipher`가 없을 때 오는 `SecureHandshakeRequest`만 예외로 통과시켜 5.4.3의 `TryComplete`에 넘긴다.
- **198~203행 (강등 방지)**: **암호화를 켠 Gateway는 손교환 전의 다른 모든 패킷을 거절한다.** 이것이 없으면 중간자가 손교환 요청을 지우고 평문 `LoginRequest`를 그대로 흘려도 서버가 받아 주어 암호화가 무력화된다.
- **205~206행 (평문 연결)**: 암호화를 끈 배치에서는 평문을 그대로 처리 큐에 넣는다.
- **208~212행**: 전체를 `try/catch`로 감싸 이 연결의 어떤 오류도 서버 전체로 번지지 않게 한다. 예외가 나면 **그 연결만** 닫는다.

세 번째 상태가 하나 더 있다. 암호화를 **켠** Gateway와 *지문 없는* 클라이언트의 조합이다. 클라이언트가 평문 `LoginRequest`를 보내면 198행에서 막힌다(실습 3). 반대 조합, 곧 암호화를 **끈** Gateway에 지문을 가진 클라이언트가 붙으면 서버가 `NotAvailable`(Result 2)을 응답하고 연결을 닫으며, 클라이언트는 예외로 끝낸다. 평문으로 내려가지 않는다(5.4.2).

이 코드가 **어느 스레드에서 도는지**도 한 번 짚자. 위 이벤트 핸들러는 풀 스레드에서 불리며, 같은 세션의 수신 이벤트는 한 번에 하나씩만 차례로 불린다(파이프 읽기 태스크가 하나씩 부르기 때문으로 읽힌다. [24장 24.3.1절](../part6-concurrency/ch24-thread-model.md#2431-gateway-①-소켓-이벤트는-어느-스레드에서-도는가)의 관찰). 이 성질 덕분에 **한 세션의 손교환 요청과 그 뒤의 첫 봉인 프레임이 서로 겹치지 않는다.** 손교환 응답을 보낸 뒤 `Cipher`를 설치하는 `TryComplete`가 끝나야 다음 프레임의 `OnPacketReceived`가 시작되기 때문이다.

---

## 5.4 코드 따라가기 2: 공개 클라이언트 링크, 손교환과 봉인

### 5.4.1 한눈에: 누가 어느 함수를 부르는가

5.2.3의 그림을 함수 이름으로 다시 그리면 다음과 같다. 왼쪽은 클라이언트 코드(`SharedProtocol`, 모든 클라이언트가 공유한다), 오른쪽은 Gateway 코드다.

| 순서 | 클라이언트 (`ClientLinkClient.HandshakeAsync`) | Gateway (`OnPacketReceived` → `ClientLinkHandshake.TryComplete`) |
| --- | --- | --- |
| 1 | 임시 키쌍을 만들고 공개키를 내보낸다 | |
| 2 | `SecureHandshakeRequest`를 평문으로 보낸다 | `Cipher`가 없고 번호가 손교환 요청이므로 `TryComplete`로 넘긴다 |
| 3 | | 임시 키쌍, `Transcript`, `DeriveKeys`, `Sign` |
| 4 | | `SecureHandshakeResponse`를 평문으로 보낸 **뒤에** `session.Cipher = ForServer(keys)` |
| 5 | 지문 비교, `Verify`, `DeriveKeys`, `ClientLinkCipher.ForClient(keys)` | |
| 6 | `SecureFrame`(봉인)으로 `LoginRequest`를 보낸다 | `Cipher.TryOpen` 뒤에 디스패처 큐로 넣는다 |

### 5.4.2 클라이언트가 먼저: `HandshakeAsync`

TestClient, 부하 클라이언트(`LoadBot`), 종단 검사(`EndToEndChecks`)가 **같은 함수**를 쓴다. 클래스 주석이 이유를 말한다. "둘이 따로 구현하면 한쪽만 고쳐지고 그 사실을 아무도 모른다."

```csharp
    public static async Task<ClientLinkCipher?> HandshakeAsync(Stream stream, string serverThumbprint, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(serverThumbprint)) return null;

        using var ephemeral = ClientLinkSecurity.CreateEphemeralKey();
        var clientPublicKey = ephemeral.PublicKey.ExportSubjectPublicKeyInfo();
        var request = MemoryPackSerializer.Serialize(new SecureHandshakeRequest { PublicKey = clientPublicKey });
        PacketHeader.Write(request, PacketId.SecureHandshakeRequest);
        await stream.WriteAsync(request, token);

        var frame = await ReadFrameAsync(stream, token);
        if (PacketHeader.ReadId(frame) != (ushort)PacketId.SecureHandshakeResponse)
            throw new InvalidDataException("Gateway did not answer the secure handshake.");

        var response = MemoryPackSerializer.Deserialize<SecureHandshakeResponse>(frame)
            ?? throw new InvalidDataException("Secure handshake response is invalid.");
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
    }
```
*`SharedProtocol/ClientLinkClient.cs:21-49`*

위에서 아래로 읽는다.

- **23행** 지문이 비어 있으면 손교환을 하지 않고 `null`을 돌려준다. 호출한 쪽은 "봉인 상태 없음 = 평문"으로 받아들인다. 앞단 프록시가 TLS를 종단하는 배치를 위한 경로다.
- **25~29행** 이 연결에서만 쓸 **임시 키쌍**을 만들고 공개키를 `SubjectPublicKeyInfo` 형식(DER, P-256이면 91바이트)으로 내보낸다. `SecureHandshakeRequest`에 담아 직렬화하고 `PacketHeader.Write`로 헤더(번호 1000)를 새겨 보낸다. 이 요청 프레임은 **101바이트**였다(실행 확인).
- **31~33행** 응답 프레임 하나를 읽고 번호가 `SecureHandshakeResponse`(1001)인지 본다. 아니면 예외다.
- **37~38행** 서버가 `Result != 0`(`InvalidRequest` 또는 `NotAvailable`)으로 거절하면 예외다. **평문으로 내려가는 길은 없다.**
- **40~45행** 서버 인증서를 읽어 **지문을 기대값과 비교**하고(42행) 다르면 예외, 같으면 **서명을 검증**한다(44행). 서명 검증 함수 안에서도 지문을 한 번 더 비교한다(5.4.5). 같은 확인이 두 곳에 있는 셈인데 해롭지는 않다.
- **47~48행** 열쇠를 유도해 `ForClient`로 봉인 상태를 만든다.

이 함수의 약속은 클래스 주석의 둘째 문단이다. **지문을 준 클라이언트는 반드시 봉인된 연결을 얻거나 예외로 끝난다.** 어느 갈래도 `null`을 돌려주지 않는다. 약속이 깨지면 중간자가 응답을 `NotAvailable`로 바꾸는 것만으로 클라이언트를 평문으로 내릴 수 있기 때문이다.

TCP는 바이트의 흐름이므로 "응답 한 통"을 읽는 일도 신경 써야 한다.

```csharp
    private static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[PacketHeader.Size];
        await ReadExactAsync(stream, header, token);
        var size = PacketHeader.ReadTotalSize(header);
        if (size < PacketHeader.Size || size > SecureFrame.MaxSize)
            throw new InvalidDataException("Secure handshake frame size is invalid.");

        var frame = new byte[size];
        header.CopyTo(frame, 0);
        await ReadExactAsync(stream, frame.AsMemory(PacketHeader.Size), token);
        return frame;
    }

    private static async Task ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], token);
            if (read == 0) throw new IOException("Gateway closed the connection during the secure handshake.");
            offset += read;
        }
    }
```
*`SharedProtocol/ClientLinkClient.cs:52-75`*

`ReadExactAsync`는 **원하는 바이트 수가 찰 때까지 반복해서 읽는다**(69~74행). `ReadAsync`가 요청한 만큼을 한 번에 채워 준다는 보장이 없기 때문이다. 0바이트가 돌아오면 상대가 연결을 닫은 것이다(72행). 길이 검사(57행)가 헤더에 적힌 거짓 길이로 거대한 배열을 만들게 하는 일을 막는다. 상한이 `SecureFrame.MaxSize`인 것도 서버 필터와 같다.

### 5.4.3 서버의 응답: `TryComplete`

서버 쪽은 `OnPacketReceived`가 넘겨 준 요청을 이렇게 처리한다.

```csharp
    public bool TryComplete(ClientSession session, byte[] packet)
    {
        SecureHandshakeRequest request;
        try
        {
            request = MemoryPackSerializer.Deserialize<SecureHandshakeRequest>(packet);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Client link handshake request was invalid. Session={SessionId}", session.SessionID);
            Reply(session, new SecureHandshakeResponse { Result = (short)SecureHandshakeResult.InvalidRequest });
            return false;
        }

        if (request is null || request.PublicKey.Length == 0)
        {
            Reply(session, new SecureHandshakeResponse { Result = (short)SecureHandshakeResult.InvalidRequest });
            return false;
        }

        if (!Enabled)
        {
            // 이 Gateway 는 암호화를 하지 않는다(앞단 프록시에서 종단하는 배치). 클라이언트가 판단하도록 알린다.
            Reply(session, new SecureHandshakeResponse { Result = (short)SecureHandshakeResult.NotAvailable });
            return false;
        }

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
        }
        catch (CryptographicException exception)
        {
            // 상대가 보낸 공개키가 곡선조차 맞지 않는 경우다. 연결 하나의 문제이므로 서버는 계속 돈다.
            _logger.LogWarning(exception, "Client link handshake failed. Session={SessionId}", session.SessionID);
            Reply(session, new SecureHandshakeResponse { Result = (short)SecureHandshakeResult.InvalidRequest });
            return false;
        }
    }
```
*`GatewayServer/Networking/ClientLinkHandshake.cs:40-92`*

- **42~58행** 요청을 역직렬화한다. 형식이 틀려 예외가 나거나, 공개키가 비어 있으면 `InvalidRequest`(1)로 응답하고 `false`를 돌려준다(그러면 호출자가 연결을 닫는다, 5.3.5). 첫 갈래는 **경고 로그**를 남기고 둘째는 남기지 않는다. 실험에서 4바이트짜리 엉터리 키는 경고가 남았고(역직렬화는 통과하지만 공개키로 읽을 수 없어 이 함수 맨 아래의 `CryptographicException` 갈래로 간다), 빈 키는 남지 않았다.
- **60~65행** 이 Gateway가 암호화를 하지 않으면(`Enabled`가 거짓) `NotAvailable`(2)을 응답한다. "클라이언트가 판단하도록 알린다"고 주석이 적었다. 지문을 가진 클라이언트는 이 응답을 받으면 예외로 끝낸다(5.4.2의 37행).
- **67~72행** 서버도 자기 **임시 키쌍**을 만들고, **전문**(`Transcript`)과 **열쇠**(`DeriveKeys`)를 계산한다. 열쇠 유도에 클라이언트 공개키가 두 번 들어간다. 첫 번째는 "상대의 공개키", 두 번째는 "소금을 만들 때 앞에 올 클라이언트 공개키"다.
- **74~81행** 응답을 보낸다. 서명(`Sign`)이 여기서 만들어진다.
- **82행** 응답을 보낸 **뒤에** `session.Cipher`를 설치한다. 순서를 바꾸면 이 응답 자체가 봉인되어 나가 클라이언트가 읽지 못한다. 응답은 평문이어야 한다. 열쇠를 만드는 중이라 봉인할 열쇠가 아직 클라이언트에 없기 때문이다.
- **84~91행** 상대가 보낸 공개키가 곡선 위의 점이 아니면 암호 라이브러리가 `CryptographicException`을 던진다. **연결 하나의 문제**이므로 서버는 경고만 남기고 `InvalidRequest`로 응답한 뒤 계속 돈다(실험: 4바이트 키 → `Result=1`, 이어서 연결 종료).

응답은 `Reply`가 만든다. 세션의 `Send`를 바로 부르므로 **봉인을 거치지 않는다**.

```csharp
    private static void Reply(ClientSession session, SecureHandshakeResponse response)
    {
        var data = MemoryPackSerializer.Serialize(response);
        PacketHeader.Write(data, PacketId.SecureHandshakeResponse);
        session.Send(data, 0, data.Length);
    }
```
*`GatewayServer/Networking/ClientLinkHandshake.cs:94-99`*

결과 코드는 열거형이다.

```csharp
/// <summary>손교환의 결과.</summary>
public enum SecureHandshakeResult
{
    None = 0,

    /// <summary>공개키가 없거나 읽을 수 없다.</summary>
    InvalidRequest = 1,

    /// <summary>이 Gateway 는 구간 암호화를 하지 않는다. 앞단에서 종단하는 배치이거나 설정이 빠졌다.</summary>
    NotAvailable = 2,
}
```
*`GatewayServer/Networking/ClientLinkHandshake.cs:102-112`*

> **코드를 읽다 찾은 약점 ①: 주석과 실제 스레드가 다르다.** 이 클래스의 주석(12~19행)은 "수신 IO 스레드에서 처리한다"고 쓰고, `ClientSession.Cipher`의 주석도 "쓰는 쪽은 수신 IO 스레드 하나뿐"이라고 쓴다. 그러나 [24장 24.3.1절](../part6-concurrency/ch24-thread-model.md#2431-gateway-①-소켓-이벤트는-어느-스레드에서-도는가)에서 확인한 대로 수신 이벤트는 IOCP 완료 스레드가 아니라 **풀 스레드**에서 불린다. 결과는 같다. 이 설계가 지키려던 성질은 "손교환 응답과 그다음 봉인 프레임 사이에 틈이 없다"인데, 그 성질은 스레드 종류가 아니라 **한 세션의 이벤트가 차례로 불린다**는 사실에서 나온다. 주석만 고치면 된다(5.8).

### 5.4.4 열쇠 만들기: `DeriveKeys`

양쪽이 서로의 공개키를 가졌으니 열쇠를 만들 차례다. 5.2.5에서 본 물감 섞기가 코드로는 이렇게 생겼다.

![클라이언트와 Gateway가 임시 키쌍으로 같은 64바이트를 얻어 방향별 열쇠 둘로 나누는 과정](../images/ch05-key-derivation.svg)

```csharp
    /// <summary>키 유도에 섞는 이름. 같은 곡선·같은 해시를 쓰는 다른 용도와 키가 겹치지 않게 한다.</summary>
    private static readonly byte[] KeyDerivationInfo = "mmorpg-client-link-v1"u8.ToArray();

    /// <summary>한 방향의 키 길이(AES-256).</summary>
    private const int KeySize = 32;

    public static ECDiffieHellman CreateEphemeralKey() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>
    /// 두 임시 공개키에서 방향별 키를 뽑는다. 양쪽이 같은 순서로 섞어야 같은 키가 나오므로
    /// <b>언제나 클라이언트 공개키가 먼저다.</b>
    /// </summary>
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
*`SharedProtocol/ClientLinkSecurity.cs:30-57`*

- **31행** `info`는 `"mmorpg-client-link-v1"`이다. 같은 곡선과 같은 해시를 쓰는 **다른 용도와 열쇠가 겹치지 않게** 용도 이름을 섞는다.
- **45~47행** 상대의 공개키를 읽어 `DeriveRawSecretAgreement`로 **공유 비밀**을 계산한다. P-256에서 이 값은 32바이트였다(실행 확인). 양쪽이 같은 값을 얻는다.
- **50~52행** 소금(salt)은 **두 공개키를 이은 바이트**(클라이언트 것이 먼저)다. 주석이 말하듯 "같은 두 대가 다시 붙어도 임시 키가 바뀌므로 키가 달라진다." 순서가 한쪽만 다르면 양쪽이 서로 다른 열쇠를 얻는다. 메서드 주석이 "언제나 클라이언트 공개키가 먼저"라고 못 박은 이유다.
- **54행** `HKDF.DeriveKey`로 **64바이트**를 뽑는다. 입력 비밀은 공유 비밀, 소금은 위 전문, 용도는 `info`다.
- **55행** 공유 비밀 배열은 쓰고 나면 `ZeroMemory`로 지운다. 메모리에 비밀이 오래 남지 않게 하는 습관이다.
- **56행** 64바이트를 반으로 나눠 **앞 32바이트는 클라이언트 → 서버 방향**, **뒤 32바이트는 서버 → 클라이언트 방향** 열쇠로 쓴다.

방향마다 다른 열쇠를 쓰는 이유는 둘이다. 첫째, 한 방향의 프레임을 **거울처럼 되돌려 보내는**(반사) 위조를 막는다. 둘째, 5.4.9에서 볼 것처럼 양방향이 순번 0부터 시작해도 **같은 열쇠로 같은 nonce를 쓰는 일이 없다.**

> **주의: 열쇠 배열은 한 번 쓰면 사라진다.** 아래 5.4.6의 `ClientLinkCipher` 생성자가 넘겨받은 배열을 지운다. 이 저장소의 테스트(`GatewayLifecycleTests`)는 주석으로 "Cipher는 인자로 받은 키 버퍼를 지우므로 양 끝에 별도 버퍼를 준다"고 적었다. 이 장의 실습에서도 열쇠를 꺼내 손으로 복호하려다 이 함정에 걸렸다(복호가 `AuthenticationTagMismatchException`으로 실패, 배열이 0으로 바뀌어 있었다). 열쇠를 따로 쓰려면 **넘기기 전에 복사**해 두어야 한다.

### 5.4.5 서명과 지문: 누구와 말하는지 확인한다

열쇠가 같아졌다고 해서 상대가 진짜 서버라는 뜻은 아니다. 중간자가 **자기 임시 키**로 양쪽과 따로 손교환을 해도 열쇠는 똑같이 만들어진다. 그래서 서버가 자기 정체를 증명해야 한다.

```csharp
    /// <summary>서버가 손교환 전문에 서명한다. 이 서명이 "이 인증서의 주인이 지금 응답했다"를 뜻한다.</summary>
    public static byte[] Sign(X509Certificate2 certificate, ReadOnlySpan<byte> transcript)
    {
        // 이 저장소의 개발 인증서는 RSA 이고(tools/local/New-DevCertificate.ps1), 상용은 보통 ECDSA 다.
        // 둘 다 받아 두지 않으면 인증서 종류를 바꾼 날 "손교환이 조용히 실패한다"로만 나타난다.
        using var ecdsa = certificate.GetECDsaPrivateKey();
        if (ecdsa is not null) return ecdsa.SignData(transcript, HashAlgorithmName.SHA256);
        using var rsa = certificate.GetRSAPrivateKey()
            ?? throw new InvalidOperationException("Client link certificate has no usable private key.");
        return rsa.SignData(transcript, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    /// <summary>클라이언트가 지문을 확인하고 서명을 검증한다. 둘 중 하나라도 어긋나면 false 다.</summary>
    public static bool Verify(X509Certificate2 certificate, string expectedThumbprint, ReadOnlySpan<byte> transcript, ReadOnlySpan<byte> signature)
    {
        if (!string.Equals(certificate.Thumbprint, expectedThumbprint, StringComparison.OrdinalIgnoreCase)) return false;
        using var ecdsa = certificate.GetECDsaPublicKey();
        if (ecdsa is not null) return ecdsa.VerifyData(transcript, signature, HashAlgorithmName.SHA256);
        using var rsa = certificate.GetRSAPublicKey();
        return rsa is not null && rsa.VerifyData(transcript, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    /// <summary>서명 대상. 두 임시 공개키를 이어 붙인 것이다 — 이 손교환에만 유효한 서명이 된다.</summary>
    public static byte[] Transcript(ReadOnlySpan<byte> clientPublicKey, ReadOnlySpan<byte> serverPublicKey)
    {
        var transcript = new byte[clientPublicKey.Length + serverPublicKey.Length];
        clientPublicKey.CopyTo(transcript);
        serverPublicKey.CopyTo(transcript.AsSpan(clientPublicKey.Length));
        return transcript;
    }
```
*`SharedProtocol/ClientLinkSecurity.cs:59-88`*

- **서명 대상은 전문이다** (82~88행). 두 임시 공개키를 이은 바이트이므로 **이 손교환에서만 유효한 서명**이 된다. 클라이언트가 이번에 새로 만든 `Cpub`가 서명 안에 들어 있어서, 예전에 녹음해 둔 서버 응답을 재생해도 `Cpub`가 달라 서명이 맞지 않는다.
- **`Sign`** (60~69행): 서버가 인증서의 개인키로 전문에 서명한다. 인증서의 키가 ECDSA면 ECDSA로, 아니면 RSA(PKCS#1 v1.5)로 한다. 이 저장소의 개발 인증서는 RSA이고(`New-DevCertificate.ps1`) 상용은 보통 ECDSA이므로, **둘 다 받아 두지 않으면 인증서 종류를 바꾼 날 손교환이 조용히 실패한다**고 주석이 적었다.
- **`Verify`** (72~79행): 클라이언트가 **먼저 지문을 비교하고**(74행), 그다음에 서명을 검증한다. 둘 중 하나라도 어긋나면 `false`다.

**지문 고정(pinning)**이 무엇인지 사슬 방식과 비교해 보자.

| | 보통의 TLS (인증서 사슬) | 이 저장소의 지문 고정 |
| --- | --- | --- |
| 무엇을 믿나 | 운영체제가 믿는 **인증 기관(CA)** 목록 | **미리 받아 둔 지문 하나** |
| 확인하는 것 | 서명 사슬이 CA까지 이어지는가, 이름이 맞는가, 기한이 남았는가 | 인증서의 **해시가 정확히 같은가** |
| 장점 | 서버가 인증서를 바꿔도 클라이언트 설정이 필요 없다 | CA를 세우지 않아도 된다. 개발 머신에 파일 하나면 된다 |
| 약점 | CA 하나가 잘못 발급하면 사칭이 가능하다 | **인증서를 바꾸면 모든 클라이언트의 지문을 바꿔야 한다** |

지문은 **인증서 바이트(DER)의 SHA-1 해시를 16진수로 쓴 것**이다. 이 장 실험에서 본 지문은 `9B8F9A78D82059F2D0E492D5AE2AEC437A1829AA`로 40자리였다. 이 지문이 클라이언트에 어떻게 전달되는가는 `ClientNetworkOptions`에 있다. `MMORPG_GATEWAY_THUMBPRINT` 환경 변수나 `clientsettings.json`의 `GatewayCertificateThumbprint`가 그 자리다(`tools/local/Start-Servers.ps1`이 실행 때 채워 준다). 지문을 **어떻게 안전하게 배포하는가**(앱에 박아 넣는다, 업데이트 서버가 알려 준다)는 이 저장소가 풀지 않은 문제이며 5.10에서 다시 본다.

### 5.4.6 봉인: `Seal`

열쇠가 생겼으니 프레임을 암호화하는 차례다. 연결 하나의 봉인 상태가 `ClientLinkCipher`다.

```csharp
public sealed class ClientLinkCipher : IDisposable
{
    /// <summary>봉인이 덧붙이는 바이트 — 겉 프레임 헤더 6 + GCM 태그 16.</summary>
    public const int Overhead = PacketHeader.Size + TagSize;

    private const int TagSize = 16;
    private const int NonceSize = 12;

    private readonly AesGcm _send;
    private readonly AesGcm _receive;
    private readonly Lock _sendLock = new();
    private readonly Lock _receiveLock = new();
    private ulong _sendCounter;
    private ulong _receiveCounter;

    private ClientLinkCipher(byte[] sendKey, byte[] receiveKey)
    {
        _send = new AesGcm(sendKey, TagSize);
        _receive = new AesGcm(receiveKey, TagSize);
        CryptographicOperations.ZeroMemory(sendKey);
        CryptographicOperations.ZeroMemory(receiveKey);
    }

    public static ClientLinkCipher ForServer((byte[] ClientToServer, byte[] ServerToClient) keys)
        => new(keys.ServerToClient, keys.ClientToServer);

    public static ClientLinkCipher ForClient((byte[] ClientToServer, byte[] ServerToClient) keys)
        => new(keys.ClientToServer, keys.ServerToClient);

    public static int SealedSize(int frameLength) => frameLength + Overhead;
```
*`SharedProtocol/ClientLinkSecurity.cs:98-127`*

- **100~101행** `Overhead = PacketHeader.Size + TagSize = 6 + 16 = 22`다. 봉인한 프레임은 안쪽보다 **22바이트** 길다. 실험에서 안쪽 37바이트가 봉인되자 59바이트가 되었다(실행 확인).
- **106~111행** **방향마다** `AesGcm` 인스턴스, 잠금, 순번을 따로 둔다(`_send`/`_receive`, `_sendCounter`/`_receiveCounter`). 보내는 쪽과 받는 쪽은 서로 다른 열쇠와 서로 다른 수를 센다.
- **113~119행** 생성자가 열쇠를 `AesGcm`에 넘기고(`AesGcm`이 내부에 복사한다), **넘겨받은 배열을 0으로 지운다.** 5.4.4의 주의가 여기서 나온다.
- **121~125행** `ForServer`는 `(보낼 키, 받을 키) = (ServerToClient, ClientToServer)`, `ForClient`는 그 반대다. 양쪽이 같은 순서로 `DeriveKeys` 결과를 받아 방향만 뒤집어 쓴다.

`Seal` 본체다.

```csharp
    /// <summary>
    /// 프레임 하나를 봉인해 새 프레임으로 만든다. 겉 프레임의 헤더만 평문이고 —
    /// 길이·번호·버전 — 안쪽 프레임 전체가 암호문이다. 헤더는 AAD 로 묶여 있어 고칠 수 없다.
    /// </summary>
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
*`SharedProtocol/ClientLinkSecurity.cs:129-145`*

한 줄씩 읽어 보자. 가장 중요한 부분이라 천천히 본다.

- **135행** 결과 배열은 `안쪽 길이 + 22`바이트다. 겉 헤더 6바이트 + 암호문(안쪽과 같은 길이) + 태그 16바이트가 이 순서로 들어갈 자리다.
- **136행** nonce는 12바이트다. `stackalloc`으로 **힙을 쓰지 않는 스택 버퍼**를 만든다.
- **137행** `lock (_sendLock)` 안에서 **순번 증가와 암호화를 한 덩어리로** 한다. 두 스레드가 동시에 `Seal`을 불러도 서로 다른 순번을 받는다.
- **139행** `_sendCounter++`를 8바이트 리틀엔디언으로 nonce의 **뒤 8바이트**에 쓴다. 앞 4바이트는 0이다. 같은 열쇠로는 같은 nonce가 다시 나오지 않는다.
- **140행** 겉 헤더를 쓴다(`SecureFrame.WriteHeader`, 아래).
- **141~142행** `Encrypt(nonce, 평문, 암호문 자리, 태그 자리, AAD)`다. **AAD가 겉 헤더 6바이트**다. 헤더는 평문으로 나가지만 태그가 이 바이트까지 덮으므로 **고치면 복호가 실패한다.**

겉 헤더는 안쪽과 **같은 6바이트 모양**이다. 번호만 `SecureFrame`(1999)이다.

```csharp
public static class SecureFrame
{
    /// <summary>봉인이 붙으면 겉 프레임은 안쪽보다 이만큼 길다. 수신 필터의 상한은 이 값을 봐야 한다.</summary>
    public const int MaxSize = PacketHeader.MaxFrameSize + ClientLinkCipher.Overhead;

    public static void WriteHeader(Span<byte> sealedFrame)
    {
        if (sealedFrame.Length is < PacketHeader.Size or > MaxSize)
            throw new ArgumentOutOfRangeException(nameof(sealedFrame), "Sealed frame size is out of range.");
        BinaryPrimitives.WriteUInt16LittleEndian(sealedFrame[PacketHeader.MemoryPackStartPos..], (ushort)sealedFrame.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(sealedFrame[(PacketHeader.MemoryPackStartPos + 2)..], (ushort)PacketId.SecureFrame);
        sealedFrame[PacketHeader.MemoryPackStartPos + 4] = PacketHeader.ProtocolVersion;
    }

    public static bool IsSealed(ReadOnlySpan<byte> frame)
        => frame.Length >= PacketHeader.Size && PacketHeader.ReadId(frame) == (ushort)PacketId.SecureFrame;
}
```
*`SharedProtocol/ClientLinkSecurity.cs:189-205`*

그래서 프레이밍을 다루는 코드(필터, 클라이언트의 수신 루프)는 **암호화가 있는지 몰라도** 길이만 읽어 프레임을 잘라 낼 수 있다. `MaxSize`는 안쪽 상한(8192)에 `Overhead`를 더한 8214다. 5.3.2의 필터 상한이 이 값이다.

바이트 하나하나를 그림으로 보자. 실습 1에서 가짜 티켓이 든 `LoginRequest`(안쪽 37바이트)를 직접 봉인해서 뽑은 값이다.

![봉인 레코드의 바이트 배치와 nonce 구성](../images/ch05-record-layout.svg)

**실습 1의 출력** (열쇠는 연결마다 바뀌므로 암호문과 태그는 매번 다르고, 크기와 헤더는 같다. 실행 확인).

```text
안쪽 프레임(37B): 052500EA03040100000000000000F0FFFFFF0F000000636830352D66616B652D746F6B656E
봉인 프레임(59B, 증가 22B): 003B00CF07043BE03FD7...(이하 암호문 37B + 태그 16B)
  겉 헤더 6B   : 003B00CF0704  (TotalSize=59, Id=1999, Ver=4)
  nonce(카운터 0) = 000000000000000000000000; 손으로 복호한 결과가 평문과 같은가: True
  같은 평문을 한 번 더 봉인: 암호문이 첫 번째와 같은가=False
```

- 안쪽 프레임의 첫 바이트 `05`는 MemoryPack이 객체 앞에 붙이는 **멤버 수**다(`LoginRequest`는 `TotalSize`, `Id`, `Type`, `AccountId`, `EnterFieldToken` 다섯 개). 다음 `2500`이 길이 37, `EA03`이 번호 1002(`LoginRequest`), `04`가 프로토콜 버전이다.
- 겉 헤더의 첫 바이트는 `00`이다. `SecureFrame.WriteHeader`는 길이·번호·버전만 쓰고 첫 바이트는 건드리지 않는다.
- **같은 평문을 두 번 봉인하면 암호문이 다르다.** 순번이 0에서 1로 바뀌어 nonce가 달라졌기 때문이다. 도청자가 "같은 패킷이 또 갔다"는 사실조차 알 수 없다.

### 5.4.7 봉인 풀기: `TryOpen`

받는 쪽은 거울처럼 한다.

```csharp
    /// <summary>
    /// 봉인을 푼다. 실패하면 false — 위조이거나 순서가 어긋난 것이고, 어느 쪽이든 그 연결은 끝이다.
    /// </summary>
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
*`SharedProtocol/ClientLinkSecurity.cs:147-176`*

- **153행** 너무 짧은 프레임(겉 헤더 6 + 태그 16 + 안쪽 최소 헤더 6 = 28바이트 미만)은 열어 보지도 않고 거절한다.
- **157~159행** 같은 자물쇠 안에서 **수신 순번으로 nonce를 직접 만든다.** 프레임에는 순번이 없다. 받는 쪽이 "지금까지 몇 개를 열었나"를 세어 둔 값이 곧 기대하는 순번이다.
- **162~163행** `Decrypt(nonce, 암호문, 태그, 평문 자리, AAD)`다. AAD는 **프레임에 실려 온 겉 헤더**(`sealedFrame[..6]`)다.
- **165~168행** 태그가 맞지 않으면 `CryptographicException`이 나고, 여기서 `false`를 돌려준다. **순번은 올리지 않는다.**
- **169행** 성공했을 때만 `_receiveCounter++`다.
- **173행** 복호한 안쪽 프레임의 **자기 길이 값이 실제 길이와 다르면** 그것도 위조로 본다. 태그를 통과한 바이트라도 안쪽 구조가 어긋나 있으면 쓰지 않는다.

이 함수 하나가 5.2.4의 네 가지를 한꺼번에 잡는다.

| 상황 | 왜 `false`가 되나 |
| --- | --- |
| 본문 한 비트를 고침 | 태그가 암호문을 덮는다 |
| 겉 헤더를 고침 (길이, 번호, 버전) | AAD로 묶여 있어 태그가 어긋난다 |
| 같은 프레임을 다시 보냄 | 수신 순번이 이미 올라가서 nonce가 다르다 |
| 프레임을 건너뜀·순서가 바뀜 | 순번이 맞지 않는다 |
| 열쇠가 다른 상대가 보낸 프레임 | 어떤 nonce로도 태그가 맞지 않는다 |

5.4.2의 "한 번이라도 어긋나면" 연결을 끊는 정책이 여기서 나온다. 어긋난 이유가 변조인지 프레임 누락인지 **구분할 수 없고**, 순번이 어긋난 연결은 **다시 맞출 방법이 없기 때문**이다. TCP가 순서와 무결을 이미 보장하므로 정상적인 연결에서는 어긋나는 일이 없다.

### 5.4.8 순서를 지켜야 하는 곳: 송신

수신은 한 세션의 이벤트가 차례로 불리므로 순번이 자연스럽게 지켜진다. **송신은 아니다.** 같은 세션에 응답을 보내는 스레드가 여럿이기 때문이다(샤드 스레드, Field 링크 수신 태스크, Redis 구독 콜백, 타이머). 암호문의 순번과 **실제로 소켓 큐에 들어가는 순서**가 어긋나면 받는 쪽은 순번이 틀렸다고 보고 연결을 끊는다.

```csharp
    /// <summary>
    /// 이 연결의 봉인 상태. 손교환이 끝나기 전에는 null 이고, 그 뒤로는 모든 프레임이 이것을 지난다.
    ///
    /// 쓰는 쪽은 수신 IO 스레드 하나뿐이고, 읽는 쪽은 여러 패킷 스레드다. 그래서 읽고 쓰는 것을
    /// <see cref="Volatile"/> 로 감싼다 — 손교환 직후의 첫 응답이 다른 스레드에 안 보이면
    /// 그 한 통만 평문으로 나가고 클라이언트는 그것을 읽지 못한다.
    /// </summary>
    public ClientLinkCipher Cipher
    {
        get => Volatile.Read(ref _cipher);
        set => Volatile.Write(ref _cipher, value);
    }

    // 암호문 순번과 실제 송신 큐 순서는 같아야 한다. Seal 안의 잠금만으로는 두 호출 사이의 추월을 막지 못한다.
    internal void SendFrame(byte[] data)
    {
        lock (_sendGate)
        {
            if (_closed) return;
            QueueFrame(Cipher is { } cipher ? cipher.Seal(data) : data);
        }
    }
```
*`GatewayServer/Networking/ClientSession.cs:19-40`*

- **23~27행** `Cipher`를 읽고 쓸 때 `Volatile`을 쓴다. 쓰는 쪽(손교환을 끝내는 스레드)과 읽는 쪽(여러 송신 스레드)이 다르다. 손교환 직후의 첫 응답을 보내는 스레드가 새 `Cipher`를 못 보면 **그 한 통만 평문으로 나가** 클라이언트가 읽지 못한다.
- **29~37행** `SendFrame`은 `Seal`(순번 부여)과 `QueueFrame`(송신 큐 등록)을 **같은 `lock` 안에서** 한다. `Seal` 안의 잠금은 순번의 중복만 막고, **두 호출 사이의 추월**은 막지 못한다. 스레드 A가 순번 5를, 스레드 B가 순번 6을 받았는데 B가 먼저 큐에 들어가면 선로에는 6, 5 순서로 나간다.

이 불변식은 단위 테스트가 지킨다. `GatewayLifecycleTests.ConcurrentResponsesKeepCipherAndQueueOrderIdentical`이 256개 병렬 송신 뒤 받는 쪽 암호기로 모두 열어 보고, 순번이 어긋나면 실패한다(`tests/UnitTests/GatewayLifecycleTests.cs:16`). 이 책 [24장 24.3.1절](../part6-concurrency/ch24-thread-model.md#2431-gateway-①-소켓-이벤트는-어느-스레드에서-도는가)에서도 같은 테스트를 보았다.

세션이 닫힐 때는 같은 잠금 안에서 `_closed`를 올리고 `Cipher`를 `Dispose`한다(`OnSessionClosed`, 41~50행). 닫힌 세션에 대한 `SendFrame`은 조용히 무시된다(34행).

### 5.4.9 왜 "무작위 nonce"가 아니라 "순번 nonce"인가

AES-GCM에서 같은 열쇠로 nonce를 한 번이라도 되풀이하면 안전이 무너진다. nonce를 정하는 방법은 크게 두 가지다.

| | 무작위 nonce | 순번 nonce (이 저장소) |
| --- | --- | --- |
| 방법 | 프레임마다 12바이트를 무작위로 뽑는다 | 방향별 카운터를 하나씩 올린다 |
| 중복 위험 | 확률적이다(열쇠 하나로 2^32개쯤 보내면 위험이 눈에 띄기 시작한다) | 카운터가 한 번 올라가면 다시 안 나오므로 **중복이 없다** |
| 프레임에 싣기 | 받는 쪽이 알아야 하므로 **프레임마다 12바이트를 싣는다** | 양쪽이 각자 세므로 **싣지 않는다** |
| 재전송 방지 | nonce만으로는 못 한다. 별도의 번호가 필요하다 | **순번이 곧 재전송 방지**다 |
| 대가 | 없음 (상태 없음) | 두 쪽이 **같은 수를 세야 한다**. 어긋나면 복구할 수 없다 |

이 저장소는 순번 nonce를 골랐다. TCP가 순서를 보장하므로 "같은 수를 센다"는 가정이 성립하고, 프레임마다 12바이트를 아끼며, 재전송 방지가 공짜로 따라오기 때문이다. TLS 1.3도 **같은 이유로** 레코드 순번에서 nonce를 만든다. 다만 순번이 어긋났을 때 **복구하지 않고 연결을 끊는다**는 선택은 TCP 위에서만 말이 된다. 순서가 바뀌거나 유실되는 UDP 위의 프로토콜(DTLS, QUIC)은 순번을 프레임에 싣는다(5.10).

한 가지 구분해 두자. "임의 nonce 생성"을 기대하고 이 장을 읽었다면 코드는 다르다. 이 저장소에는 **무작위 nonce가 없다.** `docs/security.md`도 "일련번호를 프레임에 싣지 않는다"고만 적었고 코드와 일치한다.

남은 한계가 둘 있다. nonce 카운터(`ulong`)는 넘침을 검사하지 않는다. 그러나 열쇠 하나가 연결 하나에서만 쓰이므로 2의 64제곱 개를 보내야 닿는 한계라 실제로 오지 않는다. 열쇠를 **중간에 바꾸는 기능**(rekey)은 없다. 연결이 길어지면 같은 열쇠를 계속 쓴다.

### 5.4.10 클라이언트 쪽의 송수신

TestClient의 연결 코드는 손교환을 **수신 루프를 시작하기 전에** 끝낸다.

```csharp
    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        Disconnect();
        var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.GatewayConnectTimeoutSeconds));
        try
        {
            await client.ConnectAsync(host, port, timeout.Token);
            _client = client;
            _stream = client.GetStream();
            // 수신 루프를 세우기 전에 손교환을 끝낸다. 그래야 첫 프레임부터 봉인된 상태로 오간다.
            _cipher = await ClientLinkClient.HandshakeAsync(_stream, _options.GatewayCertificateThumbprint, timeout.Token);
            _receiveCancellation = new CancellationTokenSource();
            var generation = Interlocked.Increment(ref _generation);
            _receiveTask = ReceiveLoopAsync(generation, _receiveCancellation.Token);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
```
*`TestClient/Networking/GatewayClient.cs:34-56`*

45~46행이 핵심이다. 손교환 응답을 읽는 것은 `HandshakeAsync`이고, 그것이 끝난 뒤에야 `ReceiveLoopAsync`가 시작된다. 두 곳이 같은 스트림을 읽으면 손교환 응답을 수신 루프가 가로채는 사고가 나기 때문이다(`ReadFrameAsync`의 주석: "이 시점에는 다른 수신 루프가 아직 돌지 않는다"). 송신과 수신은 이렇다.

```csharp
    private async Task SendAsync(byte[] packet, CancellationToken cancellationToken)
    {
        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            if (_cipher is { } cipher) packet = cipher.Seal(packet);
            await _stream.WriteAsync(packet, cancellationToken);
        }
        finally
        {
            _sendLock.Release();
        }
    }
```
*`TestClient/Networking/GatewayClient.cs:276-288`*

```csharp
    private async Task ReceiveLoopAsync(long generation, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var header = new byte[PacketHeader.Size];
                await ReadExactAsync(header, cancellationToken);
                var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos);
                // 봉인된 프레임은 안쪽보다 헤더 6바이트와 인증 태그 16바이트만큼 길다.
                if (size < PacketHeader.Size || size > _options.MaxPacketLength + ClientLinkCipher.Overhead)
                {
                    throw new InvalidDataException("Gateway packet length is invalid.");
                }

                var packet = new byte[size];
                Buffer.BlockCopy(header, 0, packet, 0, PacketHeader.Size);
                await ReadExactAsync(packet.AsMemory(PacketHeader.Size), cancellationToken);
                if (generation != Volatile.Read(ref _generation))
                {
                    return;
                }

                if (_cipher is { } cipher && !cipher.TryOpen(packet, out packet))
                {
                    throw new InvalidDataException("Gateway frame failed authentication.");
                }

                Dispatch(packet);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or InvalidDataException
            or OperationCanceledException)
        {
            if (generation == Volatile.Read(ref _generation))
            {
                _events.Enqueue(new GatewayEvent(GatewayEventType.Disconnected, exception.Message));
                FailWaiters(exception);
            }
        }
    }
```
*`TestClient/Networking/GatewayClient.cs:290-330`*

- 송신(276~288행)은 **송신 자물쇠 안에서** `Seal`한 뒤 쓴다. 서버의 `SendFrame`과 같은 이유다. 봉인과 쓰기가 같은 임계 구역에 있어야 순번과 전송 순서가 같다.
- 수신(290~330행)은 헤더를 읽어 길이를 알고(296~298행), 상한(`MaxPacketLength + Overhead`)을 넘으면 예외, 나머지를 읽고, **봉인을 푼다**(313행). 실패하면 `InvalidDataException`이고 맨 아래 `catch`가 `Disconnected` 이벤트를 큐에 넣는다. 서버가 위조를 보고 연결을 끊는 것과 **대칭**이다. 서버가 보낸 프레임이 변조되어도 클라이언트는 같은 방식으로 끊는다.

---

## 5.5 코드 따라가기 3: 서버 간 링크, TLS 지문 고정과 내부 키

공개 링크와 달리 서버 간 링크는 우리가 소켓을 직접 연다. 그래서 TLS를 쓸 수 있다. 이 절은 Gateway ↔ Field의 TCP 링크와, 서버끼리 HTTP로 부를 때의 호출자 확인을 읽는다. 위협 모델과 키 회전 절차는 [34장 34.4.6절](../part7-operations/ch34-security-cheat.md#3446-gateway--field-링크-단방향-tls와-응용-계층-키)과 [34장 34.4.7절](../part7-operations/ch34-security-cheat.md#3447-서버-간-http-쌍별-키와-역할-제한)에서 이어진다.

### 5.5.1 한눈에: Gateway가 Field에 붙는 순서

Gateway는 맵과 채널마다 Field 서버에 **오래 유지되는 TCP 링크 하나**를 둔다. 입장 이후의 이동 입력, 시야 패킷 같은 게임 트래픽이 이 링크로 오간다(10장, 12~16장). 링크가 맺어지는 순서는 이렇다.

```mermaid
sequenceDiagram
  autonumber
  participant G as Gateway<br/>RunLinkAsync
  participant F as Field<br/>FieldGameServer
  G->>F: TCP 연결
  G->>F: TLS 손교환 (Field의 인증서 지문을 확인)
  F-->>G: TLS 손교환 완료 (Gateway는 인증서를 내지 않는다)
  G->>F: GatewayHello (내부 키, 월드, 지도 버전, 인스턴스 ID)
  F->>F: 버전, 월드, 지도 버전, 키, ID 형식 검사
  F-->>G: FieldHello (월드, 채널, 맡은 맵 목록)
  G->>G: 월드, 채널, 맵을 확인하고 링크 등록
  loop 5초마다
    G->>F: LinkPing (순번)
    F-->>G: LinkPong (같은 순번)
  end
  Note over G: 10초 넘게 pong이 없으면 끊고 1초 뒤 다시 붙는다
```

### 5.5.2 TLS 감싸기: `InternalTls`

링크 양쪽이 쓰는 TLS 코드는 한 파일에 있다.

```csharp
/// <summary>지문을 고정한 TLS로 서버 간 스트림을 감싼다.</summary>
public static class InternalTls
{
    public static X509Certificate2 LoadCertificate(InternalTlsOptions options)
        => X509CertificateLoader.LoadPkcs12FromFile(options.CertificatePath, options.CertificatePassword);

    public static async Task<Stream> AuthenticateServerAsync(Stream inner, X509Certificate2 certificate, CancellationToken token)
    {
        var ssl = new SslStream(inner, leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = certificate,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ClientCertificateRequired = false,
        }, token);
        return ssl;
    }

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
}
```
*`SharedProtocol/InternalSecurity.cs:90-120`*

- **`AuthenticateServerAsync`** (79~89행): Field(서버 쪽)가 호출한다. 원래 스트림을 `SslStream`으로 감싸 **서버 인증서**를 내밀고 TLS 1.2와 1.3만 허용한다. `ClientCertificateRequired = false`이므로 **상대(Gateway)에게 인증서를 요구하지 않는다.** Gateway가 누구인지는 TLS가 아니라 5.5.3의 `GatewayHello` 안의 내부 키로 확인한다. 그래서 이 링크의 TLS는 **단방향**이다.
- **`AuthenticateClientAsync`** (91~102행): Gateway(클라이언트 쪽)가 호출한다. 핵심은 `RemoteCertificateValidationCallback`이다(99행). 이 콜백이 **TLS의 인증서 검증을 통째로 대신한다.** 보통은 사슬과 이름을 검사하는 자리에서 **지문 하나만** 비교한다. 같으면 통과, 다르면 TLS 손교환이 예외로 끝난다.

비교는 작은 정적 클래스가 맡는다.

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

인증서가 없거나 지문이 비어 있으면 거절하고, 아니면 인증서의 `Thumbprint`와 **대소문자 구분 없이** 비교한다. 설정 필드(`InternalTlsOptions.Thumbprint`)의 주석이 "대문자 16진수"라고 적은 것과 코드는 사소하게 다르다(5.8).

Field 쪽은 연결을 받는 루프와 링크 하나를 처리하는 함수가 이렇게 생겼다.

```csharp
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        // 인증서는 한 번만 읽는다. 링크마다 다시 읽으면 파일 IO가 접속 경로에 들어간다.
        _certificate = _tls.Enabled ? InternalTls.LoadCertificate(_tls) : null;
        _logger.LogInformation("Field game link listening. Port={Port} Tls={Tls}", _options.GameTcpPort, _certificate is not null);
        var listener = new TcpListener(IPAddress.Any, _options.GameTcpPort);
        listener.Start();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token);
                ServeAsync(client, token).Observe(_logger, "field game link");
            }
        }
        finally { listener.Stop(); }
    }
```
*`FieldServer/Networking/FieldGameServer.cs:25-41`*

- 인증서는 **한 번만 읽는다**(28행). 링크마다 다시 읽으면 파일 읽기가 접속 경로에 들어가기 때문이다.
- `TcpListener.AcceptTcpClientAsync`로 연결을 받고(36행), 링크 하나의 처리를 **`Task`로 띄운 뒤 바로 다음 연결을 기다린다**(37행). `Observe`는 이 태스크가 던지는 예외를 잃어버리지 않고 기록하게 하는 도우미다(25장). 5.2.2의 SuperSocketLite가 해 주던 일(리스너, 세션)을 여기서는 **직접** 한다.

```csharp
    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        using (var raw = client.GetStream())
        {
            Stream stream = raw;
            try
            {
                if (_certificate is not null) stream = await InternalTls.AuthenticateServerAsync(raw, _certificate, token);
                var session = new LinkSession(stream, string.Empty);
                if (!await session.Receive.ReadFrameAsync(stream, token)) return;
                var hello = PacketHeader.ReadId(session.Receive.Frame.Span) != (ushort)InternalFieldPacketId.GatewayHello
                    ? null : MemoryPackSerializer.Deserialize<GatewayHello>(session.Receive.Frame.Span);
                if (hello is null || hello.ProtocolVersion != 1 || hello.WorldId != _options.WorldId || hello.MapDataVersion != MapCatalog.MapDataVersion
                    || !_acceptedKeys.Matches("gateway", hello.InternalKey) || !Guid.TryParseExact(hello.GatewayInstanceId, "N", out _)) return;
                session.Attach(hello.GatewayInstanceId);
                await session.SendAsync(new FieldHello { Result = 0, FieldInstanceId = _instanceId, WorldId = _options.WorldId, ChannelId = _options.ChannelId, ServedMapIds = ServedMaps() }, InternalFieldPacketId.FieldHello, token);
                using var snapshotCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var snapshotTask = SendOutboundAsync(session, snapshotCancellation);
                // 송신이 실패하면 같은 토큰으로 수신도 멈춰 링크가 닫힌다 — 핑만 받고 침묵하는 링크로 두지 않는다.
                await ReceiveInputsAsync(session, snapshotCancellation.Token);
                snapshotCancellation.Cancel();
                await IgnoreCancellationAsync(snapshotTask);
            }
            catch (Exception exception) when (exception is IOException or SocketException or InvalidDataException
                or OperationCanceledException or System.Security.Authentication.AuthenticationException)
            {
                _logger.LogDebug(exception, "Field game link closed.");
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Field game link failed unexpectedly.");
            }
            finally
            {
                if (!ReferenceEquals(stream, raw)) await stream.DisposeAsync();
            }
        }
    }
```
*`FieldServer/Networking/FieldGameServer.cs:43-81`*

- **51행** 인증서가 있으면 TLS로 감싼다. 없으면 `stream`이 원래 스트림 그대로다(**평문 링크**).
- **53~57행** 다음에 오는 첫 프레임을 읽어 `GatewayHello`로 해석하고 **여섯 가지를 검사**한다. 번호가 `GatewayHello`가 맞는가, 프로토콜 버전이 1인가, 월드 번호가 같은가, 지도 데이터 버전이 같은가, **내부 키가 `"gateway"` 역할의 키 꾸러미에 있는가**, 인스턴스 ID가 형식에 맞는가. 하나라도 틀리면 **응답 없이 조용히 돌아가** 링크를 닫는다.
- **59행** 통과하면 `FieldHello`로 자기 정보를 알린다.
- **60~65행** 송신 루프(`SendOutboundAsync`)를 띄우고, 수신 루프(`ReceiveInputsAsync`)를 `await`한다. 두 루프는 **같은 취소 원본**(`snapshotCancellation`)을 쓴다. 송신 쪽이 예외로 끝나면 경고 로그를 남기고 이 원본을 취소하므로, 수신 쪽도 함께 멈추고 링크가 닫힌다. 예전에는 송신 루프만 조용히 죽고 수신 루프는 Gateway의 핑에 계속 답하는 "침묵하는 링크"가 될 수 있었다. 지금은 링크를 닫아 Gateway가 다시 연결하게 한다(자세한 경위는 [12장](../part4-field/ch12-tick-loop.md)과 [24장](../part6-concurrency/ch24-thread-model.md))
- **67~75행** 예상 가능한 연결 오류(`IOException`, `SocketException`, `AuthenticationException` 등)는 `Debug` 수준으로, 예상 못한 예외는 `Warning`으로 기록한다. 링크 하나가 죽어도 서버는 계속 돈다.

Gateway 쪽의 재접속 루프다.

```csharp
    private async Task RunLinkAsync(FieldRouteOptions route, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(route.TcpHost, route.TcpPort, token);
                // TLS를 켰으면 지문이 맞는 Field 하나만 통과한다. 내부망이라도 평문으로 두면
                // 그 안에 들어온 누구든 이동·전투 패킷을 읽고 끼워 넣을 수 있다.
                var stream = _tls.Enabled
                    ? await InternalTls.AuthenticateClientAsync(client.GetStream(), route.TcpHost, _tls.Thumbprint, token)
                    : client.GetStream();
                var link = new Link(stream, _time);
                var hello = new GatewayHello { ProtocolVersion = 1, MapDataVersion = MapCatalog.MapDataVersion, GatewayInstanceId = _admissions.GatewayInstanceId, WorldId = _options.WorldId, InternalKey = _options.FieldInternalKey };
                if (!await link.SendAsync(hello, InternalFieldPacketId.GatewayHello, token) || !await ReceiveHelloAsync(link, route, token)) throw new IOException("Field hello was rejected.");
                _links[(route.MapId, route.ChannelId)] = link;
                using var linkCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var receive = ReceiveLoopAsync(link, linkCancellation.Token);
                var ping = PingLoopAsync(link, linkCancellation.Token);
                var completed = await Task.WhenAny(receive, ping);
                linkCancellation.Cancel();
                await completed;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception exception) { _logger.LogWarning(exception, "Field game link disconnected. Map={MapId} Channel={ChannelId}", route.MapId, route.ChannelId); }
            finally { _links.TryRemove((route.MapId, route.ChannelId), out _); _admissions.CloseChannel(route.MapId, route.ChannelId); }
            try { await Task.Delay(TimeSpan.FromSeconds(1), token); } catch (OperationCanceledException) { break; }
        }
    }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:135-164`*

- **145~147행** TLS가 켜져 있으면 지문을 고정해 Field에 붙고, 아니면 평문이다. 주석이 이유를 말한다. 내부망이라도 평문이면 **그 안에 들어온 누구든** 이동·전투 패킷을 읽고 끼워 넣을 수 있다.
- **149~150행** `GatewayHello`를 보내고 `FieldHello`를 받는다. 거절당하면 예외를 던져 바깥 `catch`로 간다.
- **153~157행** 수신 루프와 핑 루프를 함께 돌리고 **둘 중 하나라도 끝나면** 다른 쪽도 취소한 뒤 예외를 전달한다.
- **161~162행** 어떤 이유로든 빠져나오면 `finally`에서 링크를 등록부에서 빼고 `CloseChannel`로 그 채널의 입장을 정리한 뒤 **1초 후 다시 붙는다.**

이 링크에는 **하트비트가 있다.** 5초마다 `LinkPing`을 보내고, 10초가 넘게 `pong`이 없으면 끊는다.

```csharp
    private async Task PingLoopAsync(Link link, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(token))
        {
            var sequence = link.NextPing();
            if (!await link.SendAsync(new LinkPing { Sequence = sequence }, InternalFieldPacketId.LinkPing, token)
                || link.PongAge > TimeSpan.FromSeconds(10))
                throw new IOException("Field link ping timed out.");
        }
    }
```
*`GatewayServer/Field/FieldGameConnectionManager.cs:239-249`*

공개 링크의 연결(5.6.4)과 대비된다. **서버 간 링크는 끊김을 응용 계층에서 능동적으로 감지하고, 클라이언트 링크는 소켓 이벤트에만 기댄다.** 한쪽이 죽거나 네트워크가 사라져도 FIN이 안 올 수 있는 구간이라 서버끼리는 핑퐁을 두었다. 이 링크의 송신·수신 루프가 어느 스레드에서 도는지, 그리고 송신 루프가 죽어도 핑은 계속 돌아 링크가 살아 있는 것처럼 보이는 허점은 [24장 24.3.9절](../part6-concurrency/ch24-thread-model.md#2439-field-⑤-링크-수신-루프와-송신-루프)와 24.5.3에 있다.

### 5.5.3 호출자 확인: 쌍별 내부 키

TLS는 **"Field가 진짜 Field인가"**를 Gateway에게 알려 준다. 반대, 곧 **"Gateway가 진짜 Gateway인가"**는 `GatewayHello`가 내민 **내부 키**로 확인한다. 서버끼리 HTTP로 부를 때도 같은 키 방식이다. 호출자는 두 헤더를 단다.

- `X-Internal-Caller`: 자기 역할(`gateway`, `field`, `ops` 등)
- `X-Internal-Key`: 그 역할이 받은 비밀 키

받는 쪽은 **호출자 역할별로 따로 둔 키 꾸러미**를 본다. 비교 함수부터 보자.

```csharp
    /// <summary>
    /// 내부 서비스 키를 상수 시간으로 비교한다.
    ///
    /// <c>string.Equals</c>는 다른 글자가 나오는 즉시 끝난다. 그 시간 차이를 재면 키를 앞에서부터
    /// 한 글자씩 맞춰 갈 수 있다. 먼저 두 값을 해시해 길이까지 같게 만든 뒤 상수 시간으로 비교한다.
    /// </summary>
    public static bool KeyMatches(string? presented, string? expected)
    {
        if (string.IsNullOrEmpty(expected)) return false;
        Span<byte> presentedHash = stackalloc byte[32];
        Span<byte> expectedHash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(presented ?? string.Empty), presentedHash);
        SHA256.HashData(Encoding.UTF8.GetBytes(expected), expectedHash);
        return CryptographicOperations.FixedTimeEquals(presentedHash, expectedHash);
    }
}
```
*`SharedProtocol/InternalSecurity.cs:30-45`*

비교를 `string.Equals`로 하면 **다른 글자가 나오는 즉시 끝난다.** 응답 시간 차이를 재서 키를 **앞에서부터 한 글자씩** 맞춰 갈 수 있다(타이밍 공격). 이 함수는 두 값을 먼저 **SHA-256으로 해시해 길이를 32바이트로 같게** 만든 뒤 `FixedTimeEquals`로 **내용과 상관없이 같은 시간에** 비교한다. 기대값이 비어 있으면 어떤 키도 받지 않는다(38행). 빈 설정이 "누구나 통과"가 되는 사고를 막는다. 두 가지는 `InternalSecurityTests`가 지킨다(정확히 같을 때만 통과, 한 글자 차이·길이 차이·빈 값 거절).

키 꾸러미는 역할별 사전이다.

```csharp
    /// <summary>설정의 <c>{서비스}:InternalKeys</c> 아래 항목들(부르는 쪽 역할 -> 키 문자열)로 만든다.</summary>
    public static InternalKeyRing FromPairs(IEnumerable<KeyValuePair<string, string>> pairs)
        => new(pairs
            .Select(pair => new KeyValuePair<string, InternalKeySet>(pair.Key, InternalKeySet.Parse(pair.Value)))
            .Where(pair => pair.Value.Count > 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase));

    public int CallerCount => _byCaller.Count;

    public IEnumerable<string> Callers => _byCaller.Keys;

    /// <summary>이 역할이 내민 키가 맞는가. 모르는 역할이거나 키가 다르면 false 다.</summary>
    public bool Matches(string? callerRole, string? presentedKey)
        => !string.IsNullOrWhiteSpace(callerRole)
        && _byCaller.TryGetValue(callerRole, out var keys)
        && keys.Matches(presentedKey);
```
*`SharedProtocol/InternalKeyRing.cs:63-78`*

`Matches(callerRole, presentedKey)`는 **역할이 비어 있으면 거절**하고, 모르는 역할이어도 거절하며, 역할의 꾸러미에 있는 키와만 비교한다. 코드는 쌍마다 다른 키를 받아들이도록 짜여 있다. 배포 매니페스트도 키를 필요한 서비스의 `Services.<이름>.Environment`에만 두고, 종료(`ops`) 키마저 서비스마다 다르게 준다(`MMORPG_SHUTDOWN_KEY_<서비스>`). 실제 배포에서 키가 얼마나 나뉘어 있는가는 [34장 34.4.8절](../part7-operations/ch34-security-cheat.md#3448-키의-실제-범위-코드와-배포가-같은-모양으로-나뉘었다)에서 따진다. 키 꾸러미(`InternalKeySet`)는 쉼표로 이은 **여러 키**를 받을 수 있어서 회전 중 옛 키와 새 키가 함께 통한다. 그 절차는 [34장 34.4.7절](../part7-operations/ch34-security-cheat.md#3447-서버-간-http-쌍별-키와-역할-제한)에 있다. 이 장에서는 한 가지만 더 본다. Gateway의 시작 코드가 키 없이 뜨지 못하게 막는 부분이다.

```csharp
    // 이 Gateway 를 부르는 쪽과 그 키. 게임 트래픽은 클라이언트가 들고 오므로, 내부 호출은 종료 명령 하나뿐이다.
    var operatorKeys = InternalKeyRing.FromPairs(builder.Configuration.GetSection("Gateway:InternalKeys").GetChildren()
        .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty)))
        .RequireCallers("Gateway:InternalKeys", InternalSecurity.OperatorRole);
```
*`GatewayServer/Program.cs:35-38`*

`RequireCallers`는 필요한 역할의 키가 없으면 **기동을 멈춘다**(`InternalKeyRing.cs:84-90`). 빈 꾸러미로 뜬 서버는 모든 내부 호출을 거절하는데, 그 증상이 "왜인지 아무도 나에게 오지 않는다"라서 원인을 찾는 데 오래 걸린다는 것이 주석이 든 이유다. Gateway가 받는 내부 호출은 운영 도구의 종료 명령(`ops`) 하나뿐이다(게임 트래픽은 클라이언트가 들고 온다).

한 가지 구분은 짚어 둔다. **내부 키는 비밀이어야 하고, 평문 HTTP로 가면 도청당한다.** 서버 간 HTTP에는 TLS를 씌우는 설정이 없다. 이 사실은 [34장 34.4.1절](../part7-operations/ch34-security-cheat.md#3441-구간마다-방식이-다르다)의 표에서 이어 읽는다.

### 5.5.4 개발용 인증서: `New-DevCertificate.ps1`

지문 고정은 인증서 파일 하나와 그 지문이면 시작할 수 있다. 개발 머신에서는 스크립트가 만들어 준다.

```powershell
$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if ([string]::IsNullOrWhiteSpace($Path)) {
    $Path = Join-Path $repositoryRoot ".local-data\certs\internal-dev.pfx"
}

$directory = Split-Path -Parent $Path
New-Item -ItemType Directory -Force -Path $directory | Out-Null

if ((Test-Path -LiteralPath $Path) -and (-not $Force)) {
    # Windows PowerShell 5.1은 .NET Framework 위에서 돌아 X509CertificateLoader가 없다. 예전 생성자를 쓴다.
    $existing = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $Path, $Password
    Write-Output $existing.Thumbprint
    exit 0
}

# 서버 간 링크 전용이라 이름 검증을 하지 않는다(지문으로만 알아본다). 그래도 SAN을 넣어 두면
# 나중에 이름 검증으로 바꿀 때 인증서를 다시 만들지 않아도 된다.
$certificate = New-SelfSignedCertificate `
    -Subject $Subject `
    -DnsName "127.0.0.1", "localhost" `
    -KeyAlgorithm RSA `
    -KeyLength 2048 `
    -NotAfter (Get-Date).AddYears(2) `
    -CertStoreLocation "Cert:\CurrentUser\My" `
    -KeyExportPolicy Exportable

try {
    $securePassword = ConvertTo-SecureString -String $Password -Force -AsPlainText
    Export-PfxCertificate -Cert $certificate -FilePath $Path -Password $securePassword | Out-Null
}
finally {
    # 파일로 뽑았으므로 개인 저장소에는 남기지 않는다.
    Remove-Item -LiteralPath ("Cert:\CurrentUser\My\" + $certificate.Thumbprint) -Force
}

Write-Output $certificate.Thumbprint
```
*`tools/local/New-DevCertificate.ps1:22-58`*

- **31~36행** 이미 파일이 있으면 **새로 만들지 않고 지문만 출력**한다. 지문이 바뀌면 Gateway가 Field를 알아보지 못하므로, 다시 만들려면 `-Force`를 명시해야 한다. 5.9의 준비 단계에서 두 번 실행해 같은 지문이 나오는 것을 확인했다.
- **40~47행** 자체 서명 인증서를 만든다. **RSA 2048, 유효 기간 2년**, `-DnsName`에 `127.0.0.1`과 `localhost`를 넣는다. 이름 검증을 쓰지 않아도 SAN을 넣어 두면 나중에 이름 검증으로 바꿀 때 인증서를 다시 만들지 않아도 된다.
- **49~56행** 인증서를 PFX 파일로 내보내고(`Export-PfxCertificate`), `finally`에서 **개인 저장소에는 남기지 않는다.** 스크립트가 임시로 사용자 인증서 저장소에 올렸다가 지우는 구조다.
- **58행** 마지막에 **지문을 출력**한다. 호출하는 쪽(`Start-Servers.ps1`)이 이 값을 받아 서버와 클라이언트 설정에 넣는다.

`Start-Servers.ps1`은 이 스크립트를 세 번 부른다. 서버 간 링크용(`internal-dev.pfx`), 공개 클라이언트 링크용(`client-link-dev.pfx`), Login의 HTTPS용(`login-dev.pfx`)이다. 파일을 나누는 이유는 스크립트의 주석이 설명한다. **바깥을 보는 열쇠와 안을 보는 열쇠는 노출 범위가 다르고**, 하나가 새면 다른 하나까지 바꿔야 하는 상황을 만들지 않으려는 것이다. 이 스크립트는 **개발용**이다. 상용에서는 이 방식을 쓰지 않는다(5.10).

---

## 5.6 접속할 때 일어나는 일의 순서, 인증 타임아웃, 연결 수 제한, 끊김 감지

### 5.6.1 순서 총정리: 수락, 손교환, 인증 타임아웃, 로그인

앞 절들의 조각을 시간 순서로 합치면 다음과 같다. 참여자를 **스레드**로 그렸다. 어느 코드가 어느 스레드에서 도는지가 이 장의 코드를 읽는 열쇠이기 때문이다.

```mermaid
sequenceDiagram
  autonumber
  participant C as 클라이언트
  participant A as 풀 스레드<br/>(접속 이벤트)
  participant P as 파이프 읽기 태스크<br/>(수신 이벤트)
  participant S as 샤드 스레드<br/>(패킷 처리)
  participant T as 타이머<br/>(AuthTimeoutMonitor)
  C->>A: TCP 연결 (accept)
  A->>A: OnConnected: Register (접속 시각 기록)
  C->>P: SecureHandshakeRequest
  P->>P: OnPacketReceived: TryComplete
  P-->>C: SecureHandshakeResponse (평문)
  P->>P: session.Cipher 설치
  C->>P: SecureFrame(LoginRequest)
  P->>P: TryOpen
  P->>S: 디스패처 큐에 넣는다
  S->>S: LoginHandler (10장)
  loop 5초마다
    T->>T: Sweep: 접속한 지 10초가 넘고 사용자 등록이 없으면 Close
  end
```

각 단계가 어느 절에서 읽은 코드인지 이어 보면 이렇다.

| 단계 | 일어나는 일 | 코드 | 절 |
| --- | --- | --- | --- |
| 수락 | 세션 생성, 접속 시각 기록 | `OnConnected`, `ClientConnectionRegistry.Register` | 5.3.3, 5.3.4 |
| 손교환 | 임시 키 교환, 서명 검증, `Cipher` 설치 | `HandshakeAsync`, `TryComplete` | 5.4 |
| 인증 타임아웃 | 10초 안에 로그인하지 못하면 끊는다 | `AuthTimeoutMonitor.Sweep` | 5.6.2 |
| 로그인 | `LoginRequest`의 티켓을 소비한다 | `LoginHandler` | [10장 10.3.2절](../part3-entry/ch10-gateway-field-entry.md#1032-loginrequest-받기) |

두 가지를 짚어 둔다. 첫째, 손교환은 **인증이 아니다.** 손교환이 끝나도 연결은 "누구인지 모르는 연결"이다. 서버는 자기가 진짜라는 것을 클라이언트에게 증명했을 뿐이고, 클라이언트가 누구인지는 아직 모른다. 그것은 로그인(티켓)이 하는 일이다. 둘째, 손교환의 결과는 **연결에 묶인다**(`session.Cipher`). 연결이 끊기고 새로 붙으면 손교환부터 다시 한다. 재접속과 세션 이어 붙이기는 [11장 11.3.1절](../part3-entry/ch11-session-lifecycle.md#1131-끊김을-아는-법)에서 다룬다.

### 5.6.2 인증 타임아웃

로그인하지 않는 연결을 계속 둘 수는 없다. 접속 한도(`MaxConnectionNumber`)의 자리만 차지하기 때문이다.

```csharp
    public void Start() => _timer = new Timer(_ => Sweep(), null, ScanInterval, ScanInterval);

    public void Stop() => _timer?.Dispose();

    private void Sweep()
    {
        try
        {
            // 접속 시각은 레지스트리가 UTC로 기록하므로 UTC로 비교한다.
            var deadline = DateTime.UtcNow - _timeout;

            foreach (var (sessionId, connectedAtUtc) in _connections.Snapshot())
            {
                if (connectedAtUtc < deadline && _users.Find(sessionId) == null)
                {
                    _logger.LogInformation("미인증 세션 {SessionId} 타임아웃 종료", sessionId);
                    _connections.Close(sessionId);
                }
            }
        }
        catch (Exception ex)
        {
            // Timer 콜백의 미처리 예외는 프로세스를 죽인다. 반드시 여기서 삼킨다.
            _logger.LogError(ex, "미인증 세션 정리 중 예외");
        }
    }
```
*`GatewayServer/Networking/AuthTimeoutMonitor.cs:42-67`*

- **42행** `Timer`가 **5초 간격**(`ScanInterval`)으로 `Sweep`을 부른다.
- **51~55행** `deadline = 지금 − timeout`을 계산하고, 접속한 지 `timeout`을 넘었으며(`connectedAtUtc < deadline`) **사용자 등록이 없는**(`_users.Find(sessionId) == null`) 세션이면 닫는다. `timeout`은 설정의 `AuthTimeoutSeconds`(기본 10초)다.
- **62~66행** `Timer` 콜백의 처리되지 않은 예외는 **프로세스를 죽이므로** 반드시 `try/catch`로 삼킨다. 이 점은 [10장 10.3.1절](../part3-entry/ch10-gateway-field-entry.md#1031-접속-인증-전-연결은-오래-두지-않는다)에서 설명했다.

이 규칙의 결과는 시간 그림으로 보면 분명하다. **"나이가 10초를 넘은 청소"에서 닫는다.** 청소는 5초마다 도므로, 연결이 **청소 직후**에 들어오면 청소는 나이가 4.7초, 9.7초일 때 모두 통과하고 14.7초일 때에야 닫는다(아래 그림의 연결 A). **청소 직전**에 들어오면 0.1초, 5.1초는 통과하고 10.1초일 때 닫는다(연결 B).

![접속 시점에 따라 10초에서 15초 사이에 닫히는 인증 타임아웃](../images/ch05-auth-timeout-timeline.svg)

실험에서 손교환만 마치고 아무것도 안 보낸 연결과, 손교환조차 안 하고 TCP 연결만 열어 둔 연결을 동시에 하나씩 열어 두었다. 첫 실험에서는 **11.2초**와 **11.1초**에, Gateway를 다시 띄워 반복한 실험에서는 **14.2초**와 **14.3초**에 서버가 닫았다(실행 확인, 서버 로그 `미인증 세션 ... 타임아웃 종료`). 같은 설정(10초)에서 시작 시점이 청소 주기에 어디쯤 걸렸는가에 따라 값이 달라지며, 둘 다 위의 "10초에서 15초 사이"에 든다. 로그인에 성공한 세션은 `UserManager`에 등록되므로(10장) 이 검사에서 빠진다.

### 5.6.3 연결 수 제한

`MaxConnectionNumber`는 서버가 동시에 가질 연결의 상한이다. 한도에 닿으면 어떻게 되는지 값을 3으로 낮춘 Gateway를 로컬 임시 포트에 띄워 5개를 연달아 붙여 보았다(실습 4, 실행 확인).

```text
연결 1: TCP 연결 성공, 손교환 응답 받음
연결 2: TCP 연결 성공, 손교환 응답 받음
연결 3: TCP 연결 성공, 손교환 응답 받음
연결 4: IOException ... 현재 연결은 원격 호스트에 의해 강제로 끊겼습니다.
연결 5: IOException ... 현재 연결은 원격 호스트에 의해 강제로 끊겼습니다.
```

서버 로그에는 `[ERR] Max connection number 3 was reached!`가 거절된 연결마다 한 줄씩 찍혔다. 정리하면 이렇다.

- **TCP 연결 자체는 성공한다.** 운영체제의 대기열이 먼저 받아 주기 때문이다(실험에서 네 번째 클라이언트의 `ConnectAsync`는 오류 없이 끝났다). 서버가 그 연결을 **수락한 뒤에** 한도를 보고 끊는다. 클라이언트는 첫 읽기에서 연결이 강제로 끊겼다는 오류를 만난다.
- **거절은 `ERR` 수준 로그 한 줄**이다. 정상 운영의 한도 도달이라면 경고로 충분하지만, 공격자가 한도를 채우고 계속 접속을 시도하면 **연결 시도마다 오류 로그**가 쌓인다. 그 비용은 5.8에서 다시 짚는다.
- 이 한도에 **IP별 상한은 없다.** 같은 곳에서 연결을 한도까지 채울 수 있고, 채워진 자리는 인증 타임아웃(5.6.2)이 풀어 준다. 그 사이에 정상 사용자가 못 들어올 수 있다. 접속 대기열([11장 11.5.1절](../part3-entry/ch11-session-lifecycle.md#1151-어디서-막는가))은 정상 사용자의 줄 세우기이지 이 문제의 해결책이 아니다.
- 한도는 **게임 연결 수**와 다르다. 라이브러리 기본값은 100이고(5.3.1), 이 저장소는 2000으로 올렸으며, Field가 받는 캐릭터 수에는 따로 상한이 있다(10장).

### 5.6.4 연결 끊김을 어떻게 아는가: 하트비트 없음, 유령 세션

서버가 "이 연결이 끊겼다"를 알아내는 경로는 실제로 이렇게 나뉜다.

```mermaid
flowchart TD
  A[연결이 끊긴다] --> B{끝이 어떻게 오는가}
  B -->|상대가 정상 종료| C[FIN 도착]
  B -->|상대 프로세스 사망, 비정상 종료| D[RST 도착]
  B -->|케이블 뽑힘, 공유기 사망| E[아무 신호도 오지 않는다]
  C --> F[소켓 이벤트가 닫힘을 알린다<br/>해제 사유 ClientClosing]
  D --> G[소켓 이벤트가 닫힘을 알린다<br/>해제 사유 SocketError]
  E --> H{서버가 무언가를 보내 보면}
  H -->|송신이 실패하거나 시한 초과| I[ClientConnectionRegistry.Send가 닫는다]
  H -->|보내지 않으면| J[운영체제의 TCP 시한이 올 때까지<br/>서버는 모른다]
```

- **FIN, RST**는 소켓 이벤트로 즉시 알려진다. 이 장의 실험에서 클라이언트가 닫은 연결은 `ClientClosing`, RST로 끊긴 연결은 `SocketError`로 기록되었다. 서버가 `Close()`를 부르면 `ServerClosing`이다.
- **아무 신호도 없는 끊김**이 문제다. 서버는 **보내 보거나**(송신 실패, 5.3.3의 `Send`) **운영체제가 알려 줄 때까지** 기다리는 수밖에 없다. 이 저장소의 Gateway는 **응용 계층 하트비트가 없다.** 설정(5.3.1)에 유휴 세션 정리도 없고, 라이브러리 기본값은 `ClearIdleSession = False`로 직접 확인했다. `KeepAliveTime` 등의 기본값(600초, 60초, 5회)이 실제 소켓에 적용되는지는 확인하지 못했다. 이 상태에서 반쯤 열린 연결이 서버에 얼마나 남고 무엇을 막는지는 [11장 11.3.1절](../part3-entry/ch11-session-lifecycle.md#1131-끊김을-아는-법)의 "약점 ①"에서 분석했다. 요약하면 그동안 입장은 정상으로 갱신되고, 같은 사용자가 새 연결로 재개를 요청해도 거절된다.
- 서버 간 링크는 대비된다. 5.5.2에서 본 대로 5초마다 핑퐁을 하고 10초를 넘기면 끊는다. **클라이언트 링크에는 없는 것이 서버 링크에는 있다.** 상용이라면 클라이언트 링크에도 응용 계층 하트비트가 필요하다(5.10).

여기에 **유령 세션**이 겹친다. 접속 이벤트와 해제 이벤트가 서로 다른 풀 스레드에서 순서 없이 불리므로, 해제가 먼저 오면 이미 닫힌 세션이 `ClientConnectionRegistry`에 영구히 남는다. 1,500번 접속 실험에서 23~91개의 유령이 남았고 `SyncSessionConnectedEvent = true`로 바꾸면 0이 되었다. 이 장에서 새로 재현하지 않았다. 증거와 영향(로그인이 겹치면 주인 없는 캐릭터가 월드에 남을 수 있다는 도출)은 [24장 24.5.1절](../part6-concurrency/ch24-thread-model.md#2451-접속해제-이벤트의-순서-유령-세션-재현)에 있다. 이 장의 맥락에서 덧붙일 것은 하나다. 인증 타임아웃(5.6.2)은 유령 세션을 **치우지 못한다.** `Sweep`은 `Snapshot()`에 있는 세션에 `Close`를 부르지만 이미 닫힌 세션에는 아무 일도 일어나지 않고 항목도 지워지지 않는다(24장의 코드 도출).

---

## 5.7 실패했을 때 일어나는 일

**상용 서버의 품질은 정상 경로가 아니라 실패 경로에서 갈린다.** 연결과 암호화에서는 특히 그렇다. 정상 경로는 한 가지인데 어긋날 곳은 열 군데가 넘는다. 아래 표의 대부분은 Gateway를 로컬에 띄우고 임시 클라이언트로 직접 시켜 본 결과다(5.9). 확인 방법을 맨 끝 열에 표시했다. **실행 확인**은 이 장을 쓰면서 직접 실행해 본 것, **코드 도출**은 코드를 읽고 결과를 추론했을 뿐 실행하지 않은 것이다.

### 5.7.1 공개 링크의 실패 경로

| # | 보낸 것 | 서버(또는 클라이언트)의 반응 | 로그 | 확인 |
| --- | --- | --- | --- | --- |
| 1 | 암호화를 켠 Gateway에 손교환 없이 평문 `LoginRequest` | 연결 종료 | 서버 `[WRN] ... 손교환 없이 패킷 전송 — 종료` | 실행 확인 (실습 3) |
| 2 | 암호화를 **끈** Gateway에 같은 평문 `LoginRequest` | 정상 처리. 평문 응답 8바이트가 돌아온다 | 서버 시작 로그에 `ClientLinkEncryption=False` | 실행 확인 |
| 3 | 지문을 가진 클라이언트가 암호화를 끈 Gateway에 손교환 요청 | 서버가 `Result=2`(`NotAvailable`)로 응답, 클라이언트는 예외 `Gateway refused the secure handshake. Result=2.` | 클라이언트 예외 | 실행 확인 (서버 쪽 연결 종료는 5.3.5와 5.4.3의 코드에서 도출) |
| 4 | 공개키가 비었거나 곡선에 맞지 않는 손교환 요청 | `Result=1`(`InvalidRequest`)로 응답한 뒤 연결 종료. 맞지 않는 키는 서버 경고 로그가 남고 빈 키는 남지 않는다 | `[WRN] Client link handshake failed` | 실행 확인 (더 긴 임시 코드로 확인했고 5.9의 코드에는 넣지 않았다) |
| 5 | 봉인 프레임의 암호문 한 비트를 고침 | 연결 종료 | `[WRN] ... 봉인 해제 실패 — 종료` | 실행 확인 (실습 3) |
| 6 | 봉인 프레임의 **겉 헤더** 한 비트를 고침 | 연결 종료 | 위와 같음 | 실행 확인 |
| 7 | 같은 봉인 프레임을 두 번 보냄 | 첫 번째는 정상 응답, **두 번째에서 연결 종료** | 위와 같음 | 실행 확인 |
| 8 | 순번 0을 건너뛰고 순번 1 프레임을 먼저 보냄 | 연결 종료 | 위와 같음 | 실행 확인 |
| 9 | 손교환 응답의 서버 공개키를 바꿔치기한 전문으로 서명을 검증 | `Verify`가 `false`. 클라이언트라면 예외 `Gateway handshake signature was invalid.` | — | 검증 `false`는 실행 확인 (실습 2), 예외 메시지는 코드 도출 |
| 10 | 클라이언트가 기대한 지문과 다른 인증서를 받음 | 클라이언트 예외 `Gateway certificate thumbprint did not match the pin. Expected=..., Actual=...` | 클라이언트 예외 | 실행 확인 (실습 2) |
| 11 | 손교환만 하고 가만히 있음 / TCP 연결만 열고 가만히 있음 | 11~14초 뒤 서버가 닫음 | `[INF] 미인증 세션 ... 타임아웃 종료` | 실행 확인 (실습 4) |
| 12 | 연결 수 한도 초과 | TCP 연결은 되지만 서버가 곧 끊음 | `[ERR] Max connection number 3 was reached!` (한도를 3으로 낮춘 Gateway) | 실행 확인 (실습 4) |

몇 가지를 짚어 둔다.

- **서버는 잘못된 프레임에 이유를 말해 주지 않는다.** 5~8번은 모두 같은 경고 한 줄과 연결 종료다. 오류의 종류를 알려 주면 그 정보가 공격자의 도구가 되기 때문이다(복호 실패 이유를 구분해 알려 주는 **오라클**이 되지 않는다). 대신 서버 운영자는 로그의 경고 건수로 이상 징후를 본다.
- **끊는 단위는 연결 하나다.** 어떤 실패도 서버 프로세스를 죽이지 않는다. `OnPacketReceived`가 전체를 `try/catch`로 감싸고(5.3.5), `TryComplete`가 곡선 오류를 연결 하나의 문제로 처리하기 때문이다(5.4.3).
- **3번과 10번은 "평문으로 내려가지 않는다"의 두 얼굴이다.** 클라이언트는 지문을 가졌으면 반드시 봉인된 연결을 얻거나 예외로 끝난다(5.4.2). 서버는 암호화를 켰으면 손교환 전의 다른 패킷을 받지 않는다(1번).
- **2번은 설정 하나로 안전이 사라지는 지점**이다. 평문 폴백은 5.8의 약점 목록에 올린다.
- **지문이 다를 때 서버는 모른다.** 10번에서 클라이언트가 예외를 던지고 소켓을 닫으면 서버는 손교환이 정상이었던 줄 알고 있다가 **연결 해제 이벤트**로 닫힘을 안다(코드 도출).

클라이언트가 손교환 중에 겪을 수 있는 갈래를 한 장으로 모으면 다음과 같다. 모든 가지가 **예외**이거나 **봉인 연결**이다.

```mermaid
flowchart TD
  A[HandshakeAsync 시작] --> B{지문 설정이 비어 있는가}
  B -->|예| Z1[null을 돌려준다<br/>평문 연결]
  B -->|아니오| C[요청 송신, 응답 읽기]
  C --> D{응답 번호가 1001인가}
  D -->|아니오| X1[예외 Gateway did not answer]
  D -->|예| E{Result가 0인가}
  E -->|아니오| X2[예외 Gateway refused<br/>Result 1 또는 2]
  E -->|예| F{인증서 지문이<br/>설정과 같은가}
  F -->|아니오| X3[예외 thumbprint did not match]
  F -->|예| G{서명이 전문과 맞는가}
  G -->|아니오| X4[예외 signature was invalid]
  G -->|예| Z2[열쇠 유도 후 봉인 연결]
```

### 5.7.2 연결이 끊긴 뒤 클라이언트는 무엇을 하나

서버가 연결을 닫으면 클라이언트의 수신 루프가 `IOException`을 만난다. TestClient는 이를 `Disconnected` 이벤트로 바꿔 큐에 넣고, 기다리던 요청이 있으면 실패로 끝낸다(5.4.10의 `catch`). 그다음은 클라이언트의 몫이다. 새 연결로 **손교환부터 다시** 하고 재개 토큰으로 세션을 이어 붙이려 한다. 위조 프레임으로 끊긴 연결은 이어 붙일 수 없다. 열쇠와 순번이 연결에 묶여 있어서다. 이어 붙이기는 [11장 11.3.4절](../part3-entry/ch11-session-lifecycle.md#1134-재개-요청-받기)에서 본다.

### 5.7.3 서버 간 링크의 실패 경로

| # | 상황 | 반응 | 확인 |
| --- | --- | --- | --- |
| 13 | Gateway가 틀린 지문으로 TLS 손교환 | Gateway: `AuthenticationException`(원격 인증서가 콜백에 거절됨). Field: `IOException`(복호 실패). 링크가 맺어지지 않는다 | 실행 확인 (로컬에서 `InternalTls`로 서버와 클라이언트를 한 프로세스에 띄워 확인, 실습 5) |
| 14 | TLS 없이 평문으로 TLS 서버에 접속 | TLS 서버는 응답하지 못하고 클라이언트는 시한을 넘긴다. 서버는 `IOException`(예상치 못한 EOF)으로 끝난다 | 실행 확인 (실습 5) |
| 15 | TLS는 통과했지만 `GatewayHello`의 내부 키가 틀림 | Field가 응답 없이 링크를 닫는다. Gateway는 `Field hello was rejected.`로 끝나고 1초 뒤 다시 붙는다 | 코드 도출 (`FieldGameServer.cs:56~57`, `FieldGameConnectionManager.cs:150`) |
| 16 | 10초가 넘도록 `LinkPong`이 없음 | Gateway가 `Field link ping timed out.`로 링크를 끊고 채널 입장을 정리한 뒤 1초 뒤 재접속 | 코드 도출 (`FieldGameConnectionManager.cs:239~249`, `161~162`) |
| 17 | 한쪽이 TLS 설정을 빠뜨림 | **아무 경고 없이 평문으로 링크가 맺어질 수 있다** (5.8 약점 ②) | 코드 도출 (`FieldGameServer.cs:28`, `FieldGameConnectionManager.cs:145~147`) |

### 5.7.4 방어가 거절할 때의 공통 규칙

표를 가로지르는 규칙이 몇 개 있다. 나중에 새 방어를 더할 때도 같은 규칙을 따르면 일관성이 유지된다.

1. **연결 하나만 닫는다.** 서버 전체의 상태를 건드리지 않는다.
2. **이유를 상대에게 돌려주지 않는다.** 예외는 손교환 단계의 응답 코드(`Result` 1, 2) 정도가 전부다.
3. **로그 수준을 맞춘다.** 위조 의심은 `Warning`, 정상적인 한도 정리는 `Information`이어야 한다. 한도 도달이 `Error`로 찍히는 것은 5.8의 약점 ⑤에 올렸다.
4. **어긋났으면 복구하지 않는다.** 순번이 어긋난 연결은 살릴 방법이 없으므로 끊고 새로 시작한다.

---

## 5.8 이 저장소가 단순화한 것, 못 한 것, 문서와 코드의 불일치

### 5.8.1 학습용으로 단순화했거나 못 한 것

| 항목 | 현재 상태 | 상용이라면 | 근거 |
| --- | --- | --- | --- |
| 지문 배포 | 지문을 환경 변수나 설정 파일에 넣는다. 안전한 배포 경로는 없다 | 앱에 박아 넣고 백업 지문을 두거나, 신뢰할 수 있는 채널로 갱신 | `ClientNetworkOptions.cs` |
| 인증서 회전 | 인증서를 바꾸면 모든 클라이언트의 지문을 바꿔야 한다 | 사내 CA, 짧은 수명 인증서, 자동 회전 | [docs/security.md](../part7-operations/ch34-security-cheat.md) 3.2 |
| 협상 | 없다. 프로토콜 버전 한 줄(헤더의 `4`)과 고정 알고리즘 한 벌 | 알고리즘·버전 협상 (TLS의 암호군 협상) | `ClientLinkSecurity` 주석 |
| 열쇠 갱신(rekey) | 없다. 연결이 길면 같은 열쇠를 계속 쓴다 | 일정량마다 열쇠 갱신 | 코드에 없음 |
| 응용 계층 하트비트 | 클라이언트 링크에는 없다 | 클라이언트 핑과 무응답 시한 | [11장 11.3.1절](../part3-entry/ch11-session-lifecycle.md#1131-끊김을-아는-법) |
| 인증 전 단계의 비용 방어 | IP별 상한 없음, 손교환은 인증 전에 무제한 | IP별 제한, 손교환 비용 제한(작업 증명, 쿠키 등) | `docs/security.md` 4절, `review-notes` |
| TLS 종단 프록시 경로 | 설정으로 암호화를 끄면 평문. 프록시와의 조합은 코드가 아니라 **문서로만** 허용했다 | 앞단 종단과 Gateway의 내부 TLS 또는 사설망 | `ClientLinkSecurityOptions` 주석 |
| 서버 간 HTTP | TLS가 없다. 내부 키가 평문 헤더로 흐른다 | 서버 간 mTLS | [34장 34.4.1절](../part7-operations/ch34-security-cheat.md#3441-구간마다-방식이-다르다) |

### 5.8.2 코드를 읽다 찾은 약점

> **약점 ① 주석과 실제 스레드가 다르다** (코드 확인 + 24장 근거). `ClientLinkHandshake`의 주석(12~19행)과 `ClientSession.Cipher`의 주석(19행)이 "수신 IO 스레드"라고 쓴다. 실제로는 풀 스레드다([24장 24.3.1절](../part6-concurrency/ch24-thread-model.md#2431-gateway-①-소켓-이벤트는-어느-스레드에서-도는가)). 5.4.3에서 설명했듯 동작에는 영향이 없다. 주석이 틀렸다.

> **약점 ② 암호화는 설정 하나로 조용히 꺼진다** (코드 확인 + 실행 확인). `appsettings.json`의 기본값은 `"ClientLink": { "CertificatePath": "" }`이고 `Enabled`는 경로가 비었는지만 본다. 인증서 경로가 빠진 채 뜬 Gateway는 평문으로 돈다. 알려 주는 것은 시작 로그의 `ClientLinkEncryption=False` 한 줄뿐이다(실행 확인: 인증서 없이 띄우자 평문 `LoginRequest`가 그대로 처리되었다, 5.7.1 2번). 서버 간 링크도 같다(`InternalTls`가 비면 평문, 5.7.3 17번). 이 두 가지는 "설정하지 않은 환경이 그대로 돌아가야 한다"는 의도이고 [docs/security.md](../part7-operations/ch34-security-cheat.md)도 이를 적었다. 그러나 **상용 배포에서는 안전한 쪽이 기본값이어야 한다.** 예를 들어 배포 환경 이름이 `Production`이면 인증서가 없을 때 **기동을 거부**하는 식이다. 이 저장소는 그렇게 하지 않았다.

> **약점 ③ 지문이 SHA-1이고 만료를 보지 않는다** (코드 확인). `X509Certificate2.Thumbprint`는 인증서 바이트의 SHA-1 해시다. `Verify`와 `CertificatePin`은 이 값과 서명만 비교하고 인증서의 `NotAfter`(만료 시각)를 확인하지 않는다. 지문 고정에서 SHA-1의 약점은 제한적이다. 공격자가 **같은 지문을 가진 다른 인증서**를 만들려면 충돌이 아니라 두 번째 원상(second preimage) 공격이 필요한데 SHA-1에서도 아직 현실적이지 않다. 그래도 새로 만든다면 SHA-256 지문(`GetCertHash(HashAlgorithmName.SHA256)`)을 쓰는 것이 낫다. 만료를 안 보는 쪽은 실제 문제다. 개발 인증서는 2년짜리인데(`New-DevCertificate.ps1:45`), 만료된 인증서를 고정한 채 계속 도는 서버와 클라이언트는 **아무 경고 없이** 계속 통신한다. 인증서 만료 알림이 따로 없는 한 만료는 "문제없이 도는 것처럼 보이는" 위험이다.

> **약점 ④ 손교환의 비용이 비대칭이고 인증 전에 제한이 없다** (실행 확인 + 코드 확인). 요청 프레임은 **101바이트**인데 응답은 **1,188바이트**(인증서 821 + 서명 256 + 공개키 91 + 헤더 등)로 약 12배다. 서버는 요청마다 임시 키쌍을 만들고 RSA-2048 서명을 한 번 한다. 로컬에서 클라이언트와 서버를 함께 돌려 29번을 재 보니 연결에서 손교환 완료까지 **중앙값 16.6ms**(최소 12.2, 최대 29.9ms)였다. 이 값은 클라이언트 비용도 포함하므로 **서버 비용만은 측정하지 못했다.** 한 클라이언트가 접속 한도까지 연결을 채우고 손교환을 반복해도 인증 전에는 IP별 제한이 없다(5.6.3). 계정 잠금과 속도 제한은 로그인 뒤의 방어다. 34장에서 같은 주제를 위협 관점으로 이어 본다([34장 34.6.4절](../part7-operations/ch34-security-cheat.md#3464-제한이-닿지-않는-곳)).

> **약점 ⑤ 연결 한도 도달이 연결마다 `ERR` 로그를 남긴다** (실행 확인). 한도를 3으로 낮춘 실험에서 거절된 연결마다 `[ERR] Max connection number 3 was reached!`가 한 줄씩 찍혔다. 이 메시지는 라이브러리가 쓰는 것이라 이 저장소의 로그 수준 정책을 따르지 않는다. 한도에 닿은 상태에서 접속 시도가 계속되면 오류 로그가 쌓이고, 오류 수준을 경보 조건으로 걸어 둔 환경에서는 오탐 경보가 된다.

> **약점 ⑥ 반쯤 열린 연결은 오래 남는다** (코드 확인 + 실행 확인 + 11장 근거). 하트비트가 없고, 라이브러리 기본값은 `ClearIdleSession=False`다(5.3.1, 실행 확인). 로그인한 뒤 신호 없이 사라진 연결은 소켓 이벤트가 오지 않는 한 `_active`에 남는다(자세한 영향은 [11장 11.3.1절](../part3-entry/ch11-session-lifecycle.md#1131-끊김을-아는-법)). `KeepAlive*` 기본값이 소켓에 적용되는지는 확인하지 못했다.

> **약점 ⑦ 닫는 순간의 예외 소음 가능성** (코드 도출, 실행으로 확인하지 못함). `OnSessionClosed`는 `Cipher`를 `Dispose`하는데(`ClientSession.cs:41~50`), 풀 스레드가 `OnPacketReceived`에서 이미 꺼낸 `cipher`로 `TryOpen`을 하던 중이면 `AesGcm`이 이미 해제되어 `ObjectDisposedException`이 날 수 있다. `TryOpen`은 `CryptographicException`만 잡으므로 예외는 `OnPacketReceived`의 바깥 `catch`(5.3.5의 208~212행)에서 `LogError`로 기록되고 이미 닫힌 세션에 `Close`를 한 번 더 부른다. 서버를 흔드는 일은 아니고 **오류 로그 소음**이다. 재현은 시도하지 않았다.

> **약점 ⑧ 열쇠 배열을 지우는 API** (코드 확인, 실제 경험). `ClientLinkCipher`의 생성자가 넘겨받은 배열을 0으로 지운다(`ClientLinkSecurity.cs:117~118`). 비밀을 메모리에 오래 두지 않는 좋은 습관이지만, 호출자가 같은 배열을 두 번 쓰면 **조용히 0 열쇠가 된다.** 이 장의 실험에서 열쇠를 꺼내 손으로 복호하려다 걸렸고, 이 저장소의 테스트(`GatewayLifecycleTests`)도 "양 끝에 별도 버퍼를 준다"는 주석으로 같은 함정을 피했다. 인수를 지우는 대신 이름이나 형식으로 알리는 편(예: 소유권을 넘기는 전용 형식)이 안전하다.

### 5.8.3 문서와 코드의 불일치

| # | 문서(또는 주석) | 코드 | 비고 |
| --- | --- | --- | --- |
| 1 | `ClientLinkHandshake` 주석과 `ClientSession.Cipher` 주석: "수신 IO 스레드" | 풀 스레드에서 불린다 ([24장 24.3.1절](../part6-concurrency/ch24-thread-model.md#2431-gateway-①-소켓-이벤트는-어느-스레드에서-도는가)) | 약점 ①. 문서에도 같은 표현이 있다. [docs/network-protocol.md](ch04-packets.md) 1.2절 "수신 IO 지점", `docs/production-gap.md` 1.1절 |
| 2 | `InternalTlsOptions.Thumbprint` 주석: "SHA-1 지문, 대문자 16진수" (`InternalSecurity.cs:61`) | 비교는 `OrdinalIgnoreCase`라 대소문자를 가리지 않는다 (`InternalSecurity.cs:111`, `ClientLinkSecurity.cs:74`) | 동작에는 영향이 없고 주석이 더 엄격하다 |
| 3 | `New-DevCertificate.ps1` 설명: "서버 간 TLS에 쓸 개발용 자체 서명 인증서" | `Start-Servers.ps1`은 같은 스크립트로 **공개 클라이언트 링크용과 Login HTTPS용 인증서**도 만든다 (`Start-Servers.ps1:58~75`) | 용도가 넓어졌는데 스크립트 설명이 따라가지 못했다 |
| 4 | [docs/security.md](../part7-operations/ch34-security-cheat.md) 3.3절: "SuperSocketLite2에는 TLS 종단이 없다 — 빌드된 어셈블리에 `AsyncSocketSession`과 `UdpSocketSession` 뿐" | 실행 확인: `SuperSocketLite.dll` 바이트에 `SslStream`, `X509Certificate`가 없다. **일치한다.** 다만 패키지 XML에는 `ListenerConfig.Security` 속성이 남아 있고 "None/Default/Tls/Ssl/..."라고 적혀 있어 읽는 사람이 TLS가 있다고 오해할 수 있다 | 속성이 있는 것과 구현이 있는 것은 다르다. 디컴파일은 하지 않았고 문자열 검색까지만 확인했다 |
| 5 | 요청: "임의 nonce 생성 방식" | 이 저장소에는 **무작위 nonce가 없다.** 순번 nonce다 | 문서(`security.md` 3.3, `network-protocol.md` 1.2)는 "일련번호를 싣지 않는다"로 정확히 적었다. 어긋난 쪽은 기대였다 |
| 6 | `ClientLinkClient` 주석: "TestClient와 부하 클라이언트가 같은 절차를 쓴다" | `EndToEndChecks`도 같은 함수를 쓴다 (`tests/EndToEndChecks/Program.cs:1682`) | 일치하고 사용처가 하나 더 있다 |

### 5.8.4 테스트가 지키는 것과 비어 있는 것

이 장의 코드를 직접 겨냥한 단위 테스트는 이렇다. 두 가지 질문을 던졌다. "이걸 지우면 어떤 실제 버그를 놓칠까?"

- `ClientLinkSecurityTests` 6개: 양쪽이 같은 키에 닿는가, 봉인이 평문을 감추는가, **한 바이트 변조 거절**, **순서 어긋남 거절**, 지문이 다른 인증서 거절, 전문이 다르면 서명이 안 맞는가. 변조와 순서 테스트가 빠지면 "암호화했다"는 말이 도청만 막고 변조는 그대로 통한다는 뜻이 된다. 이 둘은 지울 이유가 없다.
- `InternalSecurityTests`, `InternalKeyRingTests`: 키 비교(길이·빈 값 포함)와 호출자별 키, **회전 중 두 키가 함께 통함**, 키가 없으면 기동 거부.
- `GatewayLifecycleTests.ConcurrentResponsesKeepCipherAndQueueOrderIdentical`: 병렬 송신에서 순번과 큐 순서가 같은가(5.4.8).

비어 있는 곳도 분명하다. 아래 코드에는 **자동 테스트가 없다**(`tests/UnitTests`에서 이름으로 찾았다).

- `ClientLinkHandshake.TryComplete`: 서버 쪽 손교환 절차(잘못된 키, 암호화 끈 서버 응답, 응답 뒤 `Cipher` 설치 순서)
- `AuthTimeoutMonitor`: 10초 규칙과 5초 청소 간격
- `PacketReceiveFilter`: 봉인 상한 경계
- `InternalTls`(`SslStream` 감싸기), `FieldGameServer`: 링크 TLS와 `GatewayHello` 검사. (`CertificatePin.Matches`의 같은 지문·다른 지문 비교만은 `PinnedHttpClientTests`가 확인한다.)

손교환의 전체 경로는 종단 검사(`tests/EndToEndChecks`)가 서버를 띄운 채 실제 클라이언트로 지나가며 확인한다(`ClientLinkClient.HandshakeAsync` 사용). 그래서 "이 경로가 아예 안 돈다"는 사고는 잡히지만, **경계의 세부**(5.7.1의 4번, 11번)는 사람이 이 장처럼 직접 눌러 보지 않으면 잡히지 않는다. 단위 테스트로 만들 가치가 있는 후보는 `TryComplete`의 응답 코드 분기와 `AuthTimeoutMonitor.Sweep`의 시각 판정(시각을 주입하면 된다)이다.

---

## 5.9 직접 해 보기

> **모두 내 컴퓨터의 로컬 개발 환경에서, 내 코드를 대상으로만 한다.** 아래 포트는 예시이며 비어 있는 임의 포트(여기서는 6391~6394)를 쓰면 된다. 저장소 파일은 고치지 않고 **빌드 산출물을 복사해서** 실험한다.
>
> 각 실습의 결과에 **직접 해 보고 확인한 값**인지 **코드에서 도출한 기대값**인지 구분해 표시했다. 숫자(밀리초, 지문)는 이 책을 쓰던 PC의 값이라 다시 해 보면 다르다.

### 준비

1. **인증서를 만든다.** 개발용 스크립트를 쓴다. 저장소의 인증서 폴더를 건드리지 않도록 임시 경로를 준다.

```powershell
# 저장소 루트에서
.\tools\local\New-DevCertificate.ps1 -Path "$env:TEMP\ch05\client-link.pfx" -Subject "CN=ch05-client-link"
```

   출력되는 40자리 16진수가 **지문**이다(이 장 실험에서는 `9B8F9A78D82059F2D0E492D5AE2AEC437A1829AA`). 같은 명령을 한 번 더 실행하면 인증서를 다시 만들지 않고 **같은 지문**을 출력한다(실행 확인, 5.5.4의 31~36행). 다시 만들고 싶으면 `-Force`를 쓴다.
2. **Redis를 하나 띄운다.** Gateway는 시작할 때 Redis에 연결한다. 로컬에 Redis가 있으면 비어 있는 포트(예: 6391)로 하나 더 띄운다. Windows에 Redis가 없는 환경이면 WSL 안의 Redis를 쓴다. 끝나면 직접 끈다.
3. **Gateway 빌드 산출물을 복사해서 임의 포트로 띄운다.** 저장소의 `GatewayServer/bin/Debug/net10.0`을 임시 폴더에 복사하고 그 폴더에서 실행한다. 설정은 환경 변수로 준다(`__`는 설정의 `:`이다).

```powershell
$env:Gateway__Port = "6392"
$env:Gateway__Redis = "127.0.0.1:6391"
$env:Discovery__Redis = "127.0.0.1:6391"
$env:Gateway__InternalKeys__ops = "ch05-ops-key"
$env:Gateway__FieldInternalKey = "ch05-field-key"
$env:Gateway__DbWorkerInternalKey = "ch05-db-key"
$env:Gateway__TicketSigningKey = "ch05-ticket-key"
$env:Gateway__OpsBusKey = "ch05-opsbus-key"
$env:Gateway__GatewayBusKey = "ch05-gwbus-key"
$env:ClientLink__CertificatePath = "$env:TEMP\ch05\client-link.pfx"
$env:ClientLink__CertificatePassword = "mmorpg-dev"
dotnet GatewayServer.dll
```

   시작 로그에 `Client link encryption is on. Thumbprint=...`와 `게이트웨이 시작. Port=6392 ClientLinkEncryption=True`가 보이면 된다(실행 확인). `Gateway__InternalKeys__ops`는 Gateway가 시작할 때 반드시 필요하다(`RequireCallers`, 5.5.3). 다른 두 키(`FieldInternalKey`, `DbWorkerInternalKey`)가 꼭 필요한지는 따져 보지 않았고 실험에서는 같이 주었다. 위 블록의 세 서명 키(`Gateway__TicketSigningKey`, `Gateway__OpsBusKey`, `Gateway__GatewayBusKey`)는 Redis에 올라가는 값에 서명을 붙이고 확인하는 키로, 나중에 `GatewayOptions.Validate()`가 필수로 요구하게 되어 추가한 줄이다. 비어 있으면 기동이 실패한다(코드 읽기로 확인했고, 이 실험은 서명 키가 생기기 전에 한 것이라 다시 돌려 보지는 않았다).
4. **임시 프로젝트를 만든다.** 저장소 밖(또는 `.local-data/` 아래, 저장소의 `.gitignore`에 들어 있다)에 콘솔 프로젝트를 만든다. 이 장의 실험은 **복사한 Gateway 폴더의 `SharedProtocol.dll`과 `MemoryPack.Core.dll`을 직접 참조**했다. 프로젝트 참조(`SharedProtocol.csproj`)로 바꿔도 되지만 이 방식은 **확인하지 않았다.**

<details>
<summary>임시 프로젝트 파일과 코드 (저장소에 없는 임시 코드, 클릭해서 펼친다)</summary>

`Lab05.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <!-- 이 장의 실험은 Gateway 빌드 폴더의 DLL을 직접 참조했다 -->
    <Reference Include="SharedProtocol"><HintPath>../gw/SharedProtocol.dll</HintPath></Reference>
    <Reference Include="MemoryPack.Core"><HintPath>../gw/MemoryPack.Core.dll</HintPath></Reference>
  </ItemGroup>
</Project>
```

`Program.cs`

```csharp
// 5장 실습용 임시 코드. 저장소에 없다. 사용법: dotnet run -- <포트> <지문> <모드>
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MemoryPack;
using SharedProtocol;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var port = int.Parse(args[0]);
var thumbprint = args[1];
var mode = args[2];

string Hex(ReadOnlySpan<byte> b) => Convert.ToHexString(b);

async Task ReadExact(NetworkStream s, byte[] buf, int off, int n)
{
    while (n > 0)
    {
        var r = await s.ReadAsync(buf.AsMemory(off, n));
        if (r == 0) throw new IOException("closed");
        off += r; n -= r;
    }
}

async Task<byte[]> ReadFrame(NetworkStream s)
{
    var h = new byte[6];
    await ReadExact(s, h, 0, 6);
    var f = new byte[PacketHeader.ReadTotalSize(h)];
    h.CopyTo(f, 0);
    await ReadExact(s, f, 6, f.Length - 6);
    return f;
}

byte[] LoginFrame()
{
    var f = MemoryPackSerializer.Serialize(new LoginRequest { AccountId = 1, EnterFieldToken = "ch05-fake-token" });
    PacketHeader.Write(f, PacketId.LoginRequest);
    return f;
}

// 닫혔는지 본다. 읽기 결과가 0바이트이거나 예외면 서버가 끊은 것이다.
async Task<string> Probe(NetworkStream s, int ms = 1500)
{
    using var cts = new CancellationTokenSource(ms);
    try { var r = await s.ReadAsync(new byte[1024], cts.Token); return r == 0 ? "서버가 연결을 닫음(FIN)" : $"데이터 {r}바이트 수신"; }
    catch (OperationCanceledException) { return $"{ms}ms 동안 닫히지 않음"; }
    catch (IOException e) { return "서버가 연결을 끊음(" + e.GetType().Name + ")"; }
}

// 손교환: ClientLinkClient.HandshakeAsync와 같은 일을 중간값이 보이도록 풀어 쓴 것
async Task<(TcpClient, NetworkStream, ClientLinkCipher, (byte[] c2s, byte[] s2c) keys, SecureHandshakeResponse resp, byte[] cPub)> Connect()
{
    var c = new TcpClient();
    await c.ConnectAsync("127.0.0.1", port);
    var s = c.GetStream();
    using var eph = ClientLinkSecurity.CreateEphemeralKey();
    var cPub = eph.PublicKey.ExportSubjectPublicKeyInfo();
    var req = MemoryPackSerializer.Serialize(new SecureHandshakeRequest { PublicKey = cPub });
    PacketHeader.Write(req, PacketId.SecureHandshakeRequest);
    await s.WriteAsync(req);
    var resp = MemoryPackSerializer.Deserialize<SecureHandshakeResponse>(await ReadFrame(s));
    using var cert = X509CertificateLoader.LoadCertificate(resp.Certificate);
    var transcript = ClientLinkSecurity.Transcript(cPub, resp.PublicKey);
    Console.WriteLine($"지문 일치={string.Equals(cert.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase)} 서명 검증={ClientLinkSecurity.Verify(cert, cert.Thumbprint, transcript, resp.Signature)}");
    var keys = ClientLinkSecurity.DeriveKeys(eph, resp.PublicKey, cPub, resp.PublicKey);
    // ClientLinkCipher 생성자가 넘겨받은 배열을 0으로 지우므로 복사본을 따로 둔다
    var keep = ((byte[])keys.ClientToServer.Clone(), (byte[])keys.ServerToClient.Clone());
    return (c, s, ClientLinkCipher.ForClient(keys), keep, resp, cPub);
}

switch (mode)
{
    case "dissect":
    {
        var (c, s, cipher, keys, resp, cPub) = await Connect();
        Console.WriteLine($"공개키 {cPub.Length}B, 서버 공개키 {resp.PublicKey.Length}B, 인증서 {resp.Certificate.Length}B, 서명 {resp.Signature.Length}B");
        var plain = LoginFrame();
        Console.WriteLine($"안쪽 프레임({plain.Length}B): {Hex(plain)}");
        var sealedFrame = cipher.Seal(plain);
        Console.WriteLine($"봉인 프레임({sealedFrame.Length}B): {Hex(sealedFrame)}");
        Console.WriteLine($"  겉 헤더 6B : {Hex(sealedFrame.AsSpan(0, 6))} (길이={BinaryPrimitives.ReadUInt16LittleEndian(sealedFrame.AsSpan(1))}, 번호={BinaryPrimitives.ReadUInt16LittleEndian(sealedFrame.AsSpan(3))})");
        Console.WriteLine($"  암호문 {plain.Length}B : {Hex(sealedFrame.AsSpan(6, plain.Length))}");
        Console.WriteLine($"  태그 16B   : {Hex(sealedFrame.AsSpan(6 + plain.Length, 16))}");
        // 같은 열쇠와 순번 0의 nonce로 손수 복호해 본다
        var nonce = new byte[12];
        using var aes = new AesGcm(keys.c2s, 16);
        var manual = new byte[plain.Length];
        aes.Decrypt(nonce, sealedFrame.AsSpan(6, plain.Length), sealedFrame.AsSpan(6 + plain.Length, 16), manual, sealedFrame.AsSpan(0, 6));
        Console.WriteLine($"  손으로 복호한 결과가 평문과 같은가: {manual.AsSpan().SequenceEqual(plain)}");
        var second = cipher.Seal(plain);
        Console.WriteLine($"  같은 평문을 다시 봉인했을 때 암호문이 같은가: {second.AsSpan(6, plain.Length).SequenceEqual(sealedFrame.AsSpan(6, plain.Length))}");
        await s.WriteAsync(sealedFrame);
        var reply = await ReadFrame(s);
        Console.WriteLine($"서버 응답: 겉 {reply.Length}B, 겉 번호={PacketHeader.ReadId(reply)}, 열어 본 번호={(cipher.TryOpen(reply, out var op) ? PacketHeader.ReadId(op) : -1)}");
        break;
    }
    case "tamper":
    {
        var (_, s, cipher, _, _, _) = await Connect();
        var f = cipher.Seal(LoginFrame());
        f[6 + 3] ^= 0x01;               // 암호문의 한 비트
        await s.WriteAsync(f);
        Console.WriteLine("본문 1비트 변조 후: " + await Probe(s));
        break;
    }
    case "tamper-header":
    {
        var (_, s, cipher, _, _, _) = await Connect();
        var f = cipher.Seal(LoginFrame());
        f[5] ^= 0x01;                   // 겉 헤더의 버전 바이트
        await s.WriteAsync(f);
        Console.WriteLine("겉 헤더 1비트 변조 후: " + await Probe(s));
        break;
    }
    case "replay":
    {
        var (_, s, cipher, _, _, _) = await Connect();
        var f = cipher.Seal(LoginFrame());
        await s.WriteAsync(f);
        Console.WriteLine($"첫 전송: 응답 {(await ReadFrame(s)).Length}B 수신");
        await s.WriteAsync(f);
        Console.WriteLine("같은 프레임 재전송 후: " + await Probe(s));
        break;
    }
    case "skip":
    {
        var (_, s, cipher, _, _, _) = await Connect();
        cipher.Seal(LoginFrame());      // 순번 0은 버린다
        await s.WriteAsync(cipher.Seal(LoginFrame()));
        Console.WriteLine("순번 0을 건너뛰고 순번 1을 보낸 뒤: " + await Probe(s));
        break;
    }
    case "plain":
    {
        var c = new TcpClient();
        await c.ConnectAsync("127.0.0.1", port);
        await c.GetStream().WriteAsync(LoginFrame());
        Console.WriteLine("손교환 없이 평문 LoginRequest를 보낸 뒤: " + await Probe(c.GetStream()));
        break;
    }
    case "mitm":
    {
        // 서명 대상을 바꿔치기하면 같은 서명이 통과하지 못한다
        var (_, _, _, _, resp, cPub) = await Connect();
        using var cert = X509CertificateLoader.LoadCertificate(resp.Certificate);
        using var other = ClientLinkSecurity.CreateEphemeralKey();
        var forged = other.PublicKey.ExportSubjectPublicKeyInfo();
        Console.WriteLine($"진짜 전문 검증={ClientLinkSecurity.Verify(cert, cert.Thumbprint, ClientLinkSecurity.Transcript(cPub, resp.PublicKey), resp.Signature)}, " +
                          $"바꿔치기한 전문 검증={ClientLinkSecurity.Verify(cert, cert.Thumbprint, ClientLinkSecurity.Transcript(cPub, forged), resp.Signature)}");
        break;
    }
    case "wrongpin":
    {
        var c = new TcpClient();
        await c.ConnectAsync("127.0.0.1", port);
        try { await ClientLinkClient.HandshakeAsync(c.GetStream(), "0000000000000000000000000000000000000000", CancellationToken.None); }
        catch (Exception e) { Console.WriteLine($"{e.GetType().Name}: {e.Message}"); }
        break;
    }
    case "idle":      // 손교환만 하고 가만히 있는다
    case "idle-raw":  // TCP 연결만 열고 가만히 있는다
    {
        NetworkStream s;
        if (mode == "idle") (_, s, _, _, _, _) = await Connect();
        else { var c = new TcpClient(); await c.ConnectAsync("127.0.0.1", port); s = c.GetStream(); }
        var sw = Stopwatch.StartNew();
        Console.WriteLine($"{mode}: {await Probe(s, 25000)}, 경과 {sw.Elapsed.TotalSeconds:F1}초");
        break;
    }
    case "maxconn":
    {
        var open = new List<TcpClient>();
        for (var i = 1; i <= 5; i++)
        {
            var c = new TcpClient();
            try
            {
                await c.ConnectAsync("127.0.0.1", port);
                var s = c.GetStream();
                using var eph = ClientLinkSecurity.CreateEphemeralKey();
                var req = MemoryPackSerializer.Serialize(new SecureHandshakeRequest { PublicKey = eph.PublicKey.ExportSubjectPublicKeyInfo() });
                PacketHeader.Write(req, PacketId.SecureHandshakeRequest);
                await s.WriteAsync(req);
                var n = await s.ReadAsync(new byte[8]);
                Console.WriteLine($"연결 {i}: TCP 연결 성공, 손교환 응답 {(n > 0 ? "받음" : "없음")}");
                open.Add(c);
            }
            catch (Exception e) { Console.WriteLine($"연결 {i}: {e.GetType().Name}"); }
        }
        foreach (var c in open) c.Dispose();
        break;
    }
}
```

</details>

   실행은 `dotnet run -c Release -- 6392 <지문> <모드>`이다.

### 실습 1. 손교환과 봉인 레코드 한 건을 바이트 단위로 해부한다

```powershell
dotnet run -c Release -- 6392 9B8F9A78D82059F2D0E492D5AE2AEC437A1829AA dissect
```

**직접 확인한 결과** (열쇠는 연결마다 달라서 암호문과 태그는 매번 다르다. 크기와 겉 헤더는 같다).

```text
지문 일치=True 서명 검증=True
공개키 91B, 서버 공개키 91B, 인증서 821B, 서명 256B
안쪽 프레임(37B): 052500EA03040100000000000000F0FFFFFF0F000000636830352D66616B652D746F6B656E
봉인 프레임(59B): 003B00CF0704A45AEFBA51E0109B34477D...
  겉 헤더 6B : 003B00CF0704 (길이=59, 번호=1999)
  암호문 37B : A45AEFBA51E0109B34477DE115807DE4AB9285594E8994989D8856BAE5BEE911A7CD479BCA
  태그 16B   : 8ADCAA185DB778914F4A26BE5C10B383
  손으로 복호한 결과가 평문과 같은가: True
  같은 평문을 다시 봉인했을 때 암호문이 같은가: False
서버 응답: 겉 30B, 겉 번호=1999, 열어 본 번호=1003
```

읽는 법은 5.4.6에 있다. 확인할 것은 다섯 가지다. (1) 안쪽 37바이트가 59바이트로 22바이트 늘었다. (2) 겉 헤더가 `00 3B 00 CF 07 04`로 길이 59(`3B 00`), 번호 1999(`CF 07`), 버전 4다. (3) 암호문은 평문과 길이가 같다. (4) **같은 평문을 다시 봉인하면 암호문이 다르다**(순번 nonce). (5) 서버가 돌려준 응답도 겉 번호는 1999이고 열면 1003(`LoginResponse`)이다. 가짜 티켓이라 로그인은 거절되지만 통로가 열려 있다는 것을 보인다.

**한 걸음 더**: 코드에서 `Seal`을 한 번 더 불러 두 번째 프레임을 만들고, nonce의 뒤 8바이트를 `01 00 00 00 00 00 00 00`(순번 1)로 바꿔 같은 방식으로 손수 복호해 보라. 순번이 곧 nonce라는 것이 손으로 확인되어야 한다(이 문장은 코드에서 도출한 기대값이고 실행해 보지 않았다).

### 실습 2. 지문 불일치와 서명 바꿔치기

```powershell
dotnet run -c Release -- 6392 9B8F9A78D82059F2D0E492D5AE2AEC437A1829AA wrongpin
dotnet run -c Release -- 6392 9B8F9A78D82059F2D0E492D5AE2AEC437A1829AA mitm
```

**직접 확인한 결과**.

```text
InvalidDataException: Gateway certificate thumbprint did not match the pin. Expected=0000000000000000000000000000000000000000, Actual=9B8F9A78D82059F2D0E492D5AE2AEC437A1829AA.
...
진짜 전문 검증=True, 바꿔치기한 전문 검증=False
```

첫째는 `ClientLinkClient.HandshakeAsync`가 던지는 실제 예외다. 둘째는 서버 공개키를 다른 임시 키로 바꾼 전문을 만들어 같은 서명을 검증한 것이다. **서명은 이 손교환의 두 공개키에만 맞기 때문에** 중간자가 자기 키를 끼워 넣으면 통과하지 못한다.

### 실습 3. 변조, 재전송, 순번 건너뛰기, 평문 전송

```powershell
foreach ($mode in "tamper","tamper-header","replay","skip","plain") {
    dotnet run -c Release -- 6392 9B8F9A78D82059F2D0E492D5AE2AEC437A1829AA $mode
}
```

**직접 확인한 결과**.

```text
본문 1비트 변조 후: 서버가 연결을 닫음(FIN)
겉 헤더 1비트 변조 후: 서버가 연결을 닫음(FIN)
첫 전송: 응답 30B 수신
같은 프레임 재전송 후: 서버가 연결을 닫음(FIN)
순번 0을 건너뛰고 순번 1을 보낸 뒤: 서버가 연결을 닫음(FIN)
손교환 없이 평문 LoginRequest를 보낸 뒤: 서버가 연결을 닫음(FIN)
```

Gateway 로그에는 앞의 네 경우에 `봉인 해제 실패 — 종료`가, 마지막에 `손교환 없이 패킷 전송 — 종료`가 한 줄씩 `[WRN]`으로 찍혔다(실행 확인). 5.7.1의 5~8번과 1번이다.

**암호화를 끈 Gateway와 비교해 보라.** 같은 환경 변수에서 `ClientLink__CertificatePath`를 빼고 다른 포트(예: 6394)에 하나 더 띄우면 시작 로그가 `ClientLinkEncryption=False`가 된다. 같은 `plain` 모드는 이번엔 연결이 닫히지 않고 **평문 응답 8바이트**를 받았고, `wrongpin` 모드는 `Gateway refused the secure handshake. Result=2.`로 끝났다(실행 확인, 5.7.1의 2번과 3번).

### 실습 4. 가만히 있는 연결과 연결 수 한도

```powershell
# 손교환만 하고 가만히, TCP만 열고 가만히. 둘을 동시에 열어 둔다. 25초까지 기다린다.
Start-Process dotnet "run -c Release --no-build -- 6392 <지문> idle"
dotnet run -c Release --no-build -- 6392 <지문> idle-raw
```

**직접 확인한 결과**: 첫 실험에서 두 연결이 **11.2초, 11.1초**에, Gateway를 다시 띄워 반복한 실험에서 **14.2초, 14.3초**에 서버에게 닫혔다. 서버 로그는 `미인증 세션 ... 타임아웃 종료`였다. 설정이 10초이고 청소가 5초 간격이므로 닫히는 시각은 10~15초 사이에서 시작 시점에 따라 달라진다(5.6.2).

한도 실험은 한도를 낮춘 Gateway를 하나 더 띄워서 한다.

```powershell
$env:Gateway__Port = "6393"; $env:Gateway__MaxConnectionNumber = "3"
$env:ServiceIdentity__ServiceId = "gateway-ch05-b"; $env:ServiceIdentity__InstanceName = "gateway-ch05-b"
dotnet GatewayServer.dll        # 새 창에서
dotnet run -c Release --no-build -- 6393 <지문> maxconn
```

**직접 확인한 결과**: 연결 1~3은 손교환 응답을 받았고 연결 4, 5는 `IOException`(원격 호스트가 연결을 강제로 끊음)이었다. Gateway 로그에는 거절된 연결마다 `[ERR] Max connection number 3 was reached!`가 한 줄씩 나왔다(5.6.3, 5.8의 약점 ⑤).

### 실습 5. 서버 간 링크의 TLS 지문 고정

서버 간 링크를 직접 띄우는 대신, 그 링크가 쓰는 `InternalTls`를 **한 프로세스 안에서 서버와 클라이언트로 나눠** 부른다. Field와 Gateway가 하는 일과 같다.

<details>
<summary>임시 코드 (저장소에 없음)</summary>

`Lab05b.csproj`는 위의 프로젝트 파일에 `SuperSocketLite` 참조를 더한 것이다(실습 6에서 쓴다).

```csharp
// 5장 실습 5, 6용 임시 코드. 저장소에 없다. 사용법: dotnet run -- tls <pfx 경로> <지문>   또는   dotnet run -- defaults
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using SharedProtocol;
using SuperSocketLite.SocketBase.Config;

Console.OutputEncoding = System.Text.Encoding.UTF8;

if (args[0] == "defaults")
{
    var cfg = new ServerConfig();
    Console.WriteLine($"MaxConnectionNumber={cfg.MaxConnectionNumber} ClearIdleSession={cfg.ClearIdleSession} IdleSessionTimeOut={cfg.IdleSessionTimeOut} " +
                      $"KeepAliveTime={cfg.KeepAliveTime} KeepAliveInterval={cfg.KeepAliveInterval} KeepAliveRetryCount={cfg.KeepAliveRetryCount} " +
                      $"SyncSessionConnectedEvent={cfg.SyncSessionConnectedEvent} SendTimeOut={cfg.SendTimeOut}");
    return;
}

var pfx = args[1];
var thumbprint = args[2];
var cert = InternalTls.LoadCertificate(new InternalTlsOptions { CertificatePath = pfx, CertificatePassword = "mmorpg-dev" });
var listener = new TcpListener(IPAddress.Loopback, 6394);
listener.Start();

// 서버 쪽: Field의 FieldGameServer.ServeAsync가 하는 TLS 감싸기와 같다
async Task ServeOne()
{
    using var accepted = await listener.AcceptTcpClientAsync();
    try
    {
        var ssl = (SslStream)await InternalTls.AuthenticateServerAsync(accepted.GetStream(), cert, CancellationToken.None);
        var buffer = new byte[4];
        var n = await ssl.ReadAsync(buffer);
        await ssl.WriteAsync(buffer.AsMemory(0, n));
        Console.WriteLine($"  [서버] TLS 성공. 프로토콜={ssl.SslProtocol}, 암호={ssl.NegotiatedCipherSuite}");
    }
    catch (Exception e) { Console.WriteLine($"  [서버] 실패: {e.GetType().Name} - {e.Message.Split((char)10)[0]}"); }
}

// 클라이언트 쪽: Gateway의 FieldGameConnectionManager.RunLinkAsync가 하는 일과 같다
async Task Client(string pin, bool useTls)
{
    using var tcp = new TcpClient();
    await tcp.ConnectAsync("127.0.0.1", 6394);
    try
    {
        Stream stream = tcp.GetStream();
        if (useTls) stream = await InternalTls.AuthenticateClientAsync(stream, "127.0.0.1", pin, CancellationToken.None);
        await stream.WriteAsync(new byte[] { 1, 2, 3, 4 });
        using var timeout = new CancellationTokenSource(2000);
        var n = await stream.ReadAsync(new byte[4], timeout.Token);
        Console.WriteLine($"  [클라이언트] 응답 {n}바이트");
    }
    catch (Exception e) { Console.WriteLine($"  [클라이언트] 실패: {e.GetType().Name} - {e.Message.Split((char)10)[0]}"); }
}

Console.WriteLine("1) 올바른 지문");
var task = ServeOne(); await Client(thumbprint, true); await task;
Console.WriteLine("2) 틀린 지문");
task = ServeOne(); await Client("0000000000000000000000000000000000000000", true); await task;
Console.WriteLine("3) TLS 없이 평문으로 접속");
task = ServeOne(); await Client("", false); await task;
listener.Stop();
```

</details>

```powershell
dotnet run -c Release -- tls "$env:TEMP\ch05\client-link.pfx" 9B8F9A78D82059F2D0E492D5AE2AEC437A1829AA
```

**직접 확인한 결과**.

```text
1) 올바른 지문
  [클라이언트] 응답 4바이트
  [서버] TLS 성공. 프로토콜=Tls13, 암호=TLS_AES_256_GCM_SHA384
2) 틀린 지문
  [클라이언트] 실패: AuthenticationException - The remote certificate was rejected by the provided RemoteCertificateValidationCallback.
  [서버] 실패: IOException - The decryption operation failed, see inner exception.
3) TLS 없이 평문으로 접속
  [클라이언트] 실패: OperationCanceledException - The operation was canceled.
  [서버] 실패: IOException - Received an unexpected EOF or 0 bytes from the transport stream.
```

1번에서 TLS가 **1.3**과 AES-256-GCM으로 맺어졌다. 5.4.9에서 본 순번 nonce와 같은 계열의 암호다. 2번은 5.5.2의 콜백이 지문 불일치로 손교환을 거절한 것이다. 3번에서는 평문 클라이언트가 TLS 서버로부터 아무 응답도 받지 못해 우리가 둔 2초 시한이 지나서 끝났다.

### 실습 6. 라이브러리 기본값과 TLS 지원 확인

```powershell
dotnet run -c Release -- defaults
```

**직접 확인한 결과**.

```text
MaxConnectionNumber=100 ClearIdleSession=False IdleSessionTimeOut=300 KeepAliveTime=600 KeepAliveInterval=60 KeepAliveRetryCount=5 SyncSessionConnectedEvent=False SendTimeOut=5000
```

그리고 패키지 어셈블리에 TLS 관련 이름이 있는지 바이트에서 찾는다(5.2.6의 주장 확인).

```powershell
$dll = "$env:USERPROFILE\.nuget\packages\supersocketlite2\0.22.0\lib\net10.0\SuperSocketLite.dll"
$text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($dll))
foreach ($name in 'SslStream','X509Certificate','AsyncSocketSession') { "{0}: {1}" -f $name, $text.Contains($name) }
```

**직접 확인한 결과**: `SslStream: False`, `X509Certificate: False`, `AsyncSocketSession: True`. 이름이 없다는 것은 `SslStream`을 쓰는 코드가 이 어셈블리에 없다는 강한 증거이지만, 디컴파일해서 본 것은 아니다.

### 정리: 실험을 끝낸다

Gateway와 Redis 프로세스를 **자신이 띄운 것만** 종료한다(`netstat -ano`로 포트를 쓰는 PID를 확인하고 그 PID만 끈다). 임시 인증서 폴더와 임시 프로젝트는 지워도 된다. 이 실험은 저장소 파일을 하나도 바꾸지 않았다.

### 도전 과제

1. **유령 세션 막기(설계).** `SyncSessionConnectedEvent = true`로 바꾸면 접속 핸들러가 수락 경로를 막는다. 5.3.4의 `OnConnected`가 가벼워서 괜찮은지, 또는 `Register`가 이미 해제된 세션을 알아보게 하는 쪽이 나은지 비교해 보라. 단위 테스트로 어디까지 잡을 수 있는가?
2. **지문을 SHA-256으로(설계).** `Verify`와 `CertificatePin`, `InternalTlsOptions`, `ClientNetworkOptions`, 배포 스크립트 가운데 몇 곳을 바꿔야 하는가? 이미 배포된 클라이언트가 옛 지문으로 접속하는 동안의 **이행 방법**을 생각해 보라.
3. **응용 계층 하트비트(설계).** 클라이언트 링크에 핑퐁을 넣는다면 봉인 레코드 안에 어떤 패킷을 두어야 하는가? 순번이 하나씩 올라가는 구조에서 핑이 순번을 소비해도 괜찮은가?
4. **`TryComplete`의 단위 테스트(구현 후보).** 가짜 `ClientSession`을 만들어 4가지 분기(역직렬화 실패, 빈 키, 암호화 꺼짐, 정상)를 확인하는 테스트를 설계해 보라. 5.8.4의 질문, "이걸 지우면 어떤 실제 버그를 놓칠까?"에 답할 수 있는가?

---

## 5.10 상용과의 거리

이 저장소는 **구조는 TLS 1.3과 같은 재료를 쓰지만 운영은 따라가지 못한다.** 상용에서 달라지는 것을 큰 것부터 적는다. 이 절은 저장소 코드가 아니라 **일반적인 업계 지식**이므로 직접 확인한 사실과 구분해서 읽자.

| 주제 | 이 저장소 | 상용에서 흔한 모습 |
| --- | --- | --- |
| **TLS 자체** | 응용 계층에 TLS 1.3의 얼개를 직접 구현했다 | **검증된 TLS 구현을 쓴다.** 암호 프로토콜은 직접 만들지 않는다. 이 저장소가 직접 만든 이유는 SuperSocketLite에 TLS가 없었기 때문이다. 상용이라면 전송을 바꾸거나 앞단에서 종단한다(아래) |
| **종단 위치** | Gateway가 직접 봉인·해제 | 로드밸런서나 앞단 프록시에서 TLS를 종단하거나, 서버 프로세스가 TLS를 종단한다. 이 경우 이 저장소의 계층은 끈다(설정 주석이 이미 이 배치를 허용한다) |
| **UDP 게임** | TCP만 쓴다 | 빠른 액션 게임은 UDP를 쓴다. 암호화는 **DTLS**나 QUIC 위에서 한다. 순번을 프레임에 싣는 이유가 여기서 나온다(5.4.9). [docs/network-protocol.md](ch04-packets.md) 0절이 이 선택을 설명한다 |
| **QUIC** | 없다 | UDP 위의 암호화 전송이다. 연결 이동(Wi-Fi에서 LTE로 바뀌어도 연결 유지), 스트림별 독립 흐름(head-of-line 차단 없음)이 장점이다. 도입 비용이 크다 |
| **인증서 관리** | 지문 고정, 개발용 자체 서명 2년짜리 | 신뢰된 CA의 인증서, 짧은 수명과 **자동 갱신**(예: ACME), 폐기 확인, 만료 모니터링. 지문 고정은 **공개키 고정**과 **백업 핀**을 함께 쓴다 |
| **서버 간 인증** | 단방향 TLS + 응용 키 | **상호 TLS(mTLS)**, 사내 CA, 서비스 메시. 키를 애플리케이션 헤더에 싣지 않는다 |
| **0-RTT** | 없다. 손교환 왕복 한 번 후에 첫 프레임이 간다 | TLS 1.3과 QUIC은 이전에 만난 서버에 **0-RTT**로 첫 데이터를 같이 보낼 수 있다. 대신 **재전송 공격**에 노출되므로 멱등한 요청에만 써야 한다. 이 저장소의 순번 nonce와 정반대의 선택이다 |
| **세션 재개** | 재접속마다 전체 손교환 (11장의 재개 토큰은 게임 세션의 이어 붙이기이고 암호 세션과 무관) | TLS 세션 티켓으로 손교환 비용을 줄인다 |
| **DDoS 방어** | 연결 한도, 인증 타임아웃, 세션별 제한 | 앞단 DDoS 방어 서비스, SYN 쿠키, 손교환 전 클라이언트 퍼즐, IP 평판 |
| **끊김 감지** | TCP 이벤트와 타임아웃뿐 | 응용 계층 하트비트, TCP keepalive 튜닝, 연결 재개 |
| **암호화를 켠다는 것** | 설정 하나가 기본값 끔 | 안전이 기본값이고 끄려면 명시적으로 허용해야 한다 |

가장 중요한 한 줄은 첫 번째다. **직접 만든 암호 프로토콜은 그것을 잘 아는 팀이 검증해도 위험하다.** 이 저장소의 계층은 TLS 1.3의 재료를 쓰고 표준 알고리즘만 조합했으며 단위 테스트로 변조와 순서 어긋남을 지킨다. 그러나 **형식 검증이나 외부 감사는 받지 않았다.** 학습 프로젝트의 합리적 선택이고 상용이라면 앞단 TLS 종단으로 바꾸는 쪽이 현실적이다.

---

## 5.11 정리와 다음 장 연결

이 장에서 얻은 것을 한 장으로 줄이면 이렇다.

1. **연결의 일생**은 수락, 세션, (손교환, 인증 타임아웃), 로그인, 닫힘이다. SuperSocketLite는 서버·세션·필터·이벤트로 이를 나눠 주고, 우리 핸들러는 전부 **풀 스레드**에서 불려서 얇게 유지한다.
2. **필터**가 TCP 바이트 흐름에서 프레임을 잘라 낸다. 길이가 거짓인 헤더는 상한 검사로 거절하고 세션을 끊는다. 상한은 **봉인된 프레임** 기준이다.
3. **공개 클라이언트 링크**는 ECDHE(P-256) 손교환, HKDF로 방향별 열쇠, AES-256-GCM 봉인으로 구성된다. 겉 헤더 6바이트가 AAD, 순번이 nonce, 태그가 16바이트이고 프레임은 **22바이트** 늘어난다. 서버는 지문 고정과 전문 서명으로 신원을 증명한다.
4. **어긋나면 연결을 끊는다.** 변조, 재전송, 순번 오류, 평문 전송을 모두 같은 방식(경고 한 줄과 연결 종료)으로 처리한다.
5. **서버 간 링크**는 `SslStream`과 지문 고정 TLS, 그리고 `GatewayHello`의 쌍별 내부 키로 호출자를 확인한다. 이 링크에는 핑퐁이 있고 클라이언트 링크에는 없다.
6. **약점**은 평문 폴백이 설정 하나라는 것, 지문이 SHA-1이고 만료를 안 본다는 것, 인증 전 손교환 비용에 제한이 없다는 것, 반쯤 열린 연결과 유령 세션이다.

**다음 장 연결**: 이 장은 연결 하나를 안전하게 열었다. 다음 [6장](../part2-network/ch06-shared-libraries.md)은 이 코드를 담고 있는 **공통 라이브러리 지도**(`SharedProtocol`, `SharedWorld`, `SharedPersistence`, `SharedDiscovery`, `SharedObservability`)를 그려서 어떤 프로젝트가 어느 프로젝트에 기대는지 보여 준다. 그다음 [7장](../part3-entry/ch07-login-account.md)부터는 이 연결 위에서 일어나는 일을 따라간다. 로그인 서버가 계정을 만들고 입장 티켓을 내주는 이야기다. 이 장에서 말한 "연결은 누구인지 모르는 연결"이라는 문장이 그 장에서 풀린다. 연결 위의 위협과 아직 남은 공백은 [34장 34.4.1절](../part7-operations/ch34-security-cheat.md#3441-구간마다-방식이-다르다)에서, 연결이 끊겼다가 돌아오는 이야기는 [11장 11.3.1절](../part3-entry/ch11-session-lifecycle.md#1131-끊김을-아는-법)에서 이어 읽는다.

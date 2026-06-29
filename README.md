# C# MMORPG
MMO RPG 프로젝트
  
## 게임 서버 구조도

```mermaid
graph TB
    %% ─── 클라이언트 ───
    CL1([🖥️ Client 1])
    CL2([🖥️ Client 2])
    CLN([🖥️ Client N])

    %% ─── 로그인 서버 영역 ───
    subgraph LOGIN_ZONE["🔐 Login Zone (Public)"]
        LOGIN["🌐 Login Server\nASP.NET Core Web API"]
        ACCOUNT_DB[("🗄️ Account DB")]
        TOKEN_REDIS[("⚡ Token Redis\n토큰 관리")]
    end

    %% ─── 캐릭터 정보 관리 (내부 전용) ───
    subgraph CHAR_ZONE["👤 Character Info Zone (Internal Only)"]
        CHAR_API["🔒 Character Info\nAPI Server\n내부 전용"]
        CHAR_REDIS[("⚡ Character Redis\n캐릭터 캐시")]
    end

    %% ─── 게임 월드 #1 ───
    subgraph WORLD1["🌍 Game World #1"]
        subgraph GW1["Gateway Layer"]
            GW1_1["🚪 Gateway\nServer 1"]
            GW1_2["🚪 Gateway\nServer 2"]
            GW1_N["🚪 Gateway\nServer N"]
        end
        FIELD1["⚔️ Field Server"]
        NPC1["🤖 NPC Server"]
        DBWORKER1["⚙️ DBWorker Server"]
        GAMEDB1[("🗄️ Game DB")]
    end

    %% ─── 게임 월드 #2 ───
    subgraph WORLD2["🌍 Game World #2"]
        subgraph GW2["Gateway Layer"]
            GW2_1["🚪 Gateway\nServer 1"]
            GW2_N["🚪 Gateway\nServer N"]
        end
        FIELD2["⚔️ Field Server"]
        NPC2["🤖 NPC Server"]
        DBWORKER2["⚙️ DBWorker Server"]
        GAMEDB2[("🗄️ Game DB")]
    end

    %% ─── 게임 월드 #N ───
    subgraph WORLDN["🌍 Game World #N"]
        subgraph GWN["Gateway Layer"]
            GWN_1["🚪 Gateway\nServer 1"]
            GWN_N["🚪 Gateway\nServer N"]
        end
        FIELDN["⚔️ Field Server"]
        NPCN["🤖 NPC Server"]
        DBWORKERN["⚙️ DBWorker Server"]
        GAMEDBN[("🗄️ Game DB")]
    end

    %% ════════════════════════════════
    %%  연결 관계
    %% ════════════════════════════════

    %% 클라이언트 → 로그인
    CL1 -->|"HTTPS 로그인 요청"| LOGIN
    CL2 -->|"HTTPS 로그인 요청"| LOGIN
    CLN -->|"HTTPS 로그인 요청"| LOGIN

    %% 로그인 서버 내부
    LOGIN -->|"계정 검증"| ACCOUNT_DB
    LOGIN -->|"토큰 저장/조회"| TOKEN_REDIS

    %% 로그인 서버 → 캐릭터 정보 API
    LOGIN -->|"캐릭터 정보 요청\nHTTP (Internal)"| CHAR_API

    %% 클라이언트 → 게이트웨이 (로그인 후 TCP)
    CL1 -->|"TCP + Token\n(World #1)"| GW1_1
    CL2 -->|"TCP + Token\n(World #2)"| GW2_1
    CLN -->|"TCP + Token\n(World #N)"| GWN_1

    %% ── World #1 내부 흐름 ──
    GW1_1 -->|"패킷 라우팅"| FIELD1
    GW1_2 -->|"패킷 라우팅"| FIELD1
    GW1_N -->|"패킷 라우팅"| FIELD1
    FIELD1 <-->|"NPC 상태 동기화"| NPC1
    FIELD1 -->|"DB 작업 요청"| DBWORKER1
    NPC1   -->|"DB 작업 요청"| DBWORKER1
    DBWORKER1 -->|"Read/Write"| GAMEDB1

    %% ── World #2 내부 흐름 ──
    GW2_1 -->|"패킷 라우팅"| FIELD2
    GW2_N -->|"패킷 라우팅"| FIELD2
    FIELD2 <-->|"NPC 상태 동기화"| NPC2
    FIELD2 -->|"DB 작업 요청"| DBWORKER2
    NPC2   -->|"DB 작업 요청"| DBWORKER2
    DBWORKER2 -->|"Read/Write"| GAMEDB2

    %% ── World #N 내부 흐름 ──
    GWN_1 -->|"패킷 라우팅"| FIELDN
    GWN_N -->|"패킷 라우팅"| FIELDN
    FIELDN <-->|"NPC 상태 동기화"| NPCN
    FIELDN -->|"DB 작업 요청"| DBWORKERN
    NPCN   -->|"DB 작업 요청"| DBWORKERN
    DBWORKERN -->|"Read/Write"| GAMEDBN

    %% ── 캐릭터 정보 API ↔ 각 월드 DBWorker (양방향 HTTP) ──
    CHAR_API <-->|"HTTP (Internal)"| DBWORKER1
    CHAR_API <-->|"HTTP (Internal)"| DBWORKER2
    CHAR_API <-->|"HTTP (Internal)"| DBWORKERN

    %% 캐릭터 API → Redis (캐시)
    CHAR_API -->|"캐시 갱신/조회"| CHAR_REDIS

    %% ════════════════════════════════
    %%  스타일
    %% ════════════════════════════════
    classDef client     fill:#4A90D9,stroke:#2C5F8A,color:#fff
    classDef apiServer  fill:#27AE60,stroke:#1A7A42,color:#fff
    classDef gateway    fill:#8E44AD,stroke:#6C2D8A,color:#fff
    classDef gameServer fill:#E67E22,stroke:#B85C0A,color:#fff
    classDef dbWorker   fill:#E74C3C,stroke:#B03A2E,color:#fff
    classDef database   fill:#2C3E50,stroke:#1A252F,color:#fff
    classDef redis      fill:#C0392B,stroke:#922B21,color:#fff
    classDef charApi    fill:#16A085,stroke:#0E6B5A,color:#fff

    class CL1,CL2,CLN client
    class LOGIN apiServer
    class GW1_1,GW1_2,GW1_N,GW2_1,GW2_N,GWN_1,GWN_N gateway
    class FIELD1,FIELD2,FIELDN,NPC1,NPC2,NPCN gameServer
    class DBWORKER1,DBWORKER2,DBWORKERN dbWorker
    class ACCOUNT_DB,GAMEDB1,GAMEDB2,GAMEDBN database
    class TOKEN_REDIS,CHAR_REDIS redis
    class CHAR_API charApi
```

## Login Server API

로그인 서버가 제공하는 HTTP API. **전체 요청/응답 규격은 [`LoginServer/docs/http-api.md`](LoginServer/docs/http-api.md)**, DB 스키마는 [`LoginServer/docs/db-schema.md`](LoginServer/docs/db-schema.md) 참고.

- Base URL `http://<host>:11500`, 모든 API **POST + application/json**, 요청·응답 필드는 **camelCase**.
- 성공/실패는 응답 본문의 `result`(정수, `0`=성공)로 판단. 업무 오류도 HTTP 200, 입력 검증 오류만 HTTP 400.
- `/Login`·`/CreateAccount`를 제외한 모든 API는 요청에 `accountId` + `authToken` 필요.

| 엔드포인트 | 인증 | 설명 |
| --- | :---: | --- |
| `POST /CreateAccount` | ✗ | 계정 생성 |
| `POST /Login` | ✗ | 로그인 · 토큰 발급 |
| `POST /WorldList` | ✓ | 월드 목록 |
| `POST /CharacterList` | ✓ | 캐릭터 목록 |
| `POST /CreateCharacter` | ✓ | 캐릭터 생성 |
| `POST /DeleteCharacter` | ✓ | 캐릭터 삭제 |
| `POST /EnterField` | ✓ | 필드 입장 토큰 발급 |

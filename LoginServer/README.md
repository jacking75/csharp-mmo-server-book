# Login Server
MMO RPG 서버의 로그인 서버
  
## 게임 서버 구조도

```mermaid
graph TB
    %% ─── 클라이언트 ───
    CL1([🖥️ Client 1])
    CL2([🖥️ Client 2])
    CLN([🖥️ Client N])

    %% ─── 로그인 서버 영역 ───
    subgraph LOGIN_ZONE["🔐 Login Zone (Public)"]
        LOGIN["🌐 Login Server\nASP.NET Core Web API\n게이트웨이 주소: 정적 설정"]
        ACCOUNT_DB[("🗄️ Account DB\nMySQL")]
        TOKEN_REDIS[("⚡ Token Redis\n인증/입장 토큰 관리")]
    end

    %% ─── 캐릭터 정보 관리 (내부 전용) ───
    subgraph CHAR_ZONE["👤 Character Info Zone (Internal Only)"]
        CHAR_API["🔒 Character Info\nAPI Server\n내부 전용 (캐시 계층)"]
        CHAR_REDIS[("⚡ Character Redis\n캐릭터 캐시")]
    end

    %% ─── 게임 월드 #1 ───
    subgraph WORLD1["🌍 Game World #1"]
        subgraph GW1["Gateway Layer"]
            GW1_1["🚪 Gateway\nServer 1"]
            GW1_N["🚪 Gateway\nServer N"]
        end
        subgraph FD1["Field Layer (맵/존 단위 분할)"]
            FIELD1_1["⚔️ Field\nServer 1"]
            FIELD1_N["⚔️ Field\nServer N"]
        end
        NPC1["🤖 NPC Server"]
        DBWORKER1["⚙️ DBWorker Server"]
        GAMEDB1[("🗄️ Game DB\nMySQL · 캐릭터 원본")]
    end

    %% ─── 게임 월드 #2 ───
    subgraph WORLD2["🌍 Game World #2"]
        subgraph GW2["Gateway Layer"]
            GW2_1["🚪 Gateway\nServer 1"]
            GW2_N["🚪 Gateway\nServer N"]
        end
        subgraph FD2["Field Layer (맵/존 단위 분할)"]
            FIELD2_1["⚔️ Field\nServer 1"]
            FIELD2_N["⚔️ Field\nServer N"]
        end
        NPC2["🤖 NPC Server"]
        DBWORKER2["⚙️ DBWorker Server"]
        GAMEDB2[("🗄️ Game DB\nMySQL · 캐릭터 원본")]
    end

    %% ─── 게임 월드 #N ───
    subgraph WORLDN["🌍 Game World #N"]
        subgraph GWN["Gateway Layer"]
            GWN_1["🚪 Gateway\nServer 1"]
            GWN_N["🚪 Gateway\nServer N"]
        end
        subgraph FDN["Field Layer (맵/존 단위 분할)"]
            FIELDN_1["⚔️ Field\nServer 1"]
            FIELDN_N["⚔️ Field\nServer N"]
        end
        NPCN["🤖 NPC Server"]
        DBWORKERN["⚙️ DBWorker Server"]
        GAMEDBN[("🗄️ Game DB\nMySQL · 캐릭터 원본")]
    end

    %% ════════════════════════════════
    %%  연결 관계
    %% ════════════════════════════════

    %% 클라이언트 → 로그인
    CL1 -->|"HTTP 로그인 요청"| LOGIN
    CL2 -->|"HTTP 로그인 요청"| LOGIN
    CLN -->|"HTTP 로그인 요청"| LOGIN

    %% 로그인 서버 내부
    LOGIN -->|"계정 검증"| ACCOUNT_DB
    LOGIN -->|"토큰 저장/조회"| TOKEN_REDIS

    %% 로그인 서버 → 캐릭터 정보 API
    LOGIN -->|"캐릭터 정보 요청\nHTTP (Internal)"| CHAR_API

    %% 클라이언트 ↔ 게이트웨이 (로그인 후 TCP)
    CL1 <-->|"TCP + EnterFieldToken\n(World #1)"| GW1_1
    CL2 <-->|"TCP + EnterFieldToken\n(World #2)"| GW2_1
    CLN <-->|"TCP + EnterFieldToken\n(World #N)"| GWN_1

    %% 게이트웨이 → Token Redis (입장 토큰 검증)
    GW1 -->|"입장 토큰 검증"| TOKEN_REDIS
    GW2 -->|"입장 토큰 검증"| TOKEN_REDIS
    GWN -->|"입장 토큰 검증"| TOKEN_REDIS

    %% ── World #1 내부 흐름 ──
    GW1 <-->|"위치 기반\n패킷 라우팅"| FD1
    FD1 <-->|"NPC 상태 동기화"| NPC1
    FD1 -->|"DB 작업 요청"| DBWORKER1
    NPC1 -->|"DB 작업 요청"| DBWORKER1
    DBWORKER1 -->|"Read/Write"| GAMEDB1

    %% ── World #2 내부 흐름 ──
    GW2 <-->|"위치 기반\n패킷 라우팅"| FD2
    FD2 <-->|"NPC 상태 동기화"| NPC2
    FD2 -->|"DB 작업 요청"| DBWORKER2
    NPC2 -->|"DB 작업 요청"| DBWORKER2
    DBWORKER2 -->|"Read/Write"| GAMEDB2

    %% ── World #N 내부 흐름 ──
    GWN <-->|"위치 기반\n패킷 라우팅"| FDN
    FDN <-->|"NPC 상태 동기화"| NPCN
    FDN -->|"DB 작업 요청"| DBWORKERN
    NPCN -->|"DB 작업 요청"| DBWORKERN
    DBWORKERN -->|"Read/Write"| GAMEDBN

    %% ── 캐릭터 정보 API → 각 월드 DBWorker (원본 조회/변경) ──
    CHAR_API -->|"캐릭터 원본 조회/변경\nHTTP (Internal)"| DBWORKER1
    CHAR_API -->|"캐릭터 원본 조회/변경\nHTTP (Internal)"| DBWORKER2
    CHAR_API -->|"캐릭터 원본 조회/변경\nHTTP (Internal)"| DBWORKERN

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
    class GW1_1,GW1_N,GW2_1,GW2_N,GWN_1,GWN_N gateway
    class FIELD1_1,FIELD1_N,FIELD2_1,FIELD2_N,FIELDN_1,FIELDN_N,NPC1,NPC2,NPCN gameServer
    class DBWORKER1,DBWORKER2,DBWORKERN dbWorker
    class ACCOUNT_DB,GAMEDB1,GAMEDB2,GAMEDBN database
    class TOKEN_REDIS,CHAR_REDIS redis
    class CHAR_API charApi
```
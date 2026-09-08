# GatewayServer

GatewayServer는 공개 게임 TCP 접속점이다. Token Redis에서 일회용 입장 ticket과 계정 임대를 원자적으로 검증하고, Field 입장 결과를 받은 뒤에만 클라이언트에 성공을 보낸다. 인증된 패킷은 현재 `MapId`와 route epoch에 따라 담당 Field TCP 링크로 전달한다.

## 동작 경계

- 클라이언트 TCP 프레임은 6바이트 헤더와 MemoryPack body를 사용한다.
- 같은 세션의 패킷은 같은 dispatcher shard에서 순서대로 처리한다.
- 두 Gateway가 같은 ticket을 소비해도 하나만 성공한다.
- Field route는 MapId별 HTTP·TCP 주소를 사용하며 prepare·commit·activate로 맵 전이를 처리한다.
- source를 아직 유지할 수 있는 prepare 실패에는 transfer cancel을 보내 이동 동결을 해제한다.
- 인증된 장비 조회·변경 패킷을 현재 Field로 전달하고 장비 응답과 같은 맵 외형 변경 이벤트를 해당 클라이언트로 중계한다.
- 패킷·Redis·Field 작업 큐는 상한을 가지며 초과 입력을 거절하거나 해당 연결을 종료한다.

## 설정

`Gateway`에 TCP 포트, Token Redis, 패킷 워커와 큐 한도, 임대 시간, Field route 목록을 설정한다. `Gateway:FieldInternalKey`는 환경변수로 주입한다. `ServiceIdentity`의 world는 `Gateway:WorldId`와 같아야 한다.

## 단독 빌드·실행

```powershell
dotnet build GatewayServer/GatewayServer.csproj
dotnet run --project GatewayServer/GatewayServer.csproj
```

실행 전에 Redis와 같은 월드의 FieldServer가 준비되어 있어야 한다. 전체 구성은 [로컬 서버 실행 안내](../docs/local-server-runbook.md)를 따른다.

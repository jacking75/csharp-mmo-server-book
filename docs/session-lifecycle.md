# 세션 수명

```mermaid
stateDiagram-v2
  [*] --> LoggedIn: account lease
  LoggedIn --> Ticketed: one-time ticket
  Ticketed --> Gateway: consume ticket
  Gateway --> Field: admission + writer lease
  Field --> Field: renew 5s
  Field --> ResumeGrace: connection lost
  ResumeGrace --> Field: consume resume token
  Field --> Handover: gateway drain
  Handover --> Field: new gateway consumes record
  Field --> Leaving: leave / expiry / drain
  Leaving --> [*]: final save + release
```

| 단계 | 계정 임대(Redis) | 입장 등록소(Field) | writer lease(DB) | 인스턴스 자리(Redis) |
| --- | --- | --- | --- | --- |
| 로그인 | Login이 획득 | 없음 | 없음 | 없음 |
| 티켓/Gateway | Gateway가 소유·갱신 | 예약 전 | 없음 | 필요 시 예약 |
| Field 입장 | Gateway 세션이 갱신 | `AdmissionRegistry`가 소유 | Field owner+epoch | 세션이 사용 |
| 퇴장 | 주인 일치 시 반납 | 제거 | 마지막 저장 뒤 반납 | 정상 반납 |

프로세스가 죽으면 정상 반납을 못 한다. 계정 임대·티켓·파티·인스턴스 자리는 TTL이 회수하고, DB writer는 DB 시각의 lease 만료 뒤 새 epoch로 회수한다. `AdmissionCleanupService`는 확정되지 않은 입장 예약을 정리한다. 원칙은 “정상 경로가 반납하고 TTL은 실패를 받는다”다.

## 중복 로그인과 재개

이 저장소는 선접속을 보호한다. `online-account:{id}`를 이미 다른 owner가 잡았으면 후속 로그인은 거절한다. 후접속이 기존 세션을 끊는 정책은 편하지만 탈취자가 정상 사용자를 밀어낼 수 있다.

재개 토큰은 로그인 토큰과 다르다. 이미 인증·입장된 세션을 60초 안에 한 번만 다시 잇고, 소비 후 삭제한다. 재개 시 이전 vision을 그대로 믿으면 끊긴 동안의 enter/leave를 놓치므로 `VisionReset` 뒤 전체 시야를 다시 보낸다. 상세는 [AOI 재개](aoi-implementation.md)를 본다.

Gateway 인계는 TCP 연결을 옮기지 않는다. drain 중인 Gateway가 12초짜리 기록을 남기고 새 연결이 `GETDEL`로 한 번 소비한다. 캐릭터 writer는 Field이므로 Gateway 교체가 DB 소유권 변경을 요구하지 않는다.

먼저 `LoginServer/Infrastructure/Redis/RedisStore.cs`, `GatewayServer/Redis/RedisTokenStore.cs`, `FieldAdmissionProcessor.cs`, `HandoverStore.cs`, `AdmissionRegistry.cs`, `DBWorkerServer/CharacterRepository.cs`를 연다. `ClientAccessTests`, `FieldAdmissionTests`, `FieldRuntimeLeaveTests`가 경계를 검증한다.

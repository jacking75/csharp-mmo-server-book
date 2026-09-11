# 학습 경로와 코드 지도

이 저장소는 기능을 시연하는 예제가 아니라 실패·재시도·재시작까지 포함한 온라인 게임 서버를 학습한다. 정상 흐름만 있는 코드는 짧지만, 상용 서버의 핵심은 같은 요청이 두 번 오거나 프로세스가 중간에 죽어도 소유권과 재화가 어긋나지 않는 데 있다. 용어가 낯설면 먼저 [용어집](glossary.md)을 본다.

## 읽는 순서

| 단계 | 먼저 읽을 문서 | 먼저 열 코드 | 확인할 테스트 | 직접 해 볼 것 |
| --- | --- | --- | --- | --- |
| 1. 서버 권위와 루프 | [게임 루프](game-loop.md) | `FieldServer/World/FieldWorld.cs`, `FieldRuntime.cs`의 `ExecuteAsync` | `FieldWorldTickTests`, `FieldRuntimeResilienceTests` | 틱 주기를 100ms로 바꿔 지연을 관찰한다 |
| 2. 프로토콜 | [네트워크 프로토콜](network-protocol.md) | `SharedProtocol/PacketHeader.cs`, `Messages.cs` | `PacketHeaderTests`, `ProtocolCompatibilityTests` | DTO 필드 순서를 바꾸고 호환성 검사를 본다 |
| 3. 세션 | [세션 수명](session-lifecycle.md) | `RedisStore.cs`, `RedisTokenStore.cs`, `FieldAdmissionProcessor.cs` | `ClientAccessTests`, `FieldAdmissionTests` | 같은 계정으로 두 번 입장한다 |
| 4. 일관성 | [단일 writer](single-writer-and-consistency.md) | `CharacterRepository.cs`의 acquire/save/release | `DatabaseContractVerification`, `FieldRuntimeLeaveTests` | 두 owner로 같은 캐릭터 lease를 요청한다 |
| 5. 시야 | [AOI](aoi-implementation.md) | `SpatialGrid.cs`, `AoiPublisher.cs`, `SessionVision.cs` | `AoiTests` | 섹터 크기를 바꾸고 송신량을 잰다 |
| 6. 조작감 | [클라이언트 예측](client-prediction.md) | `TestClient/Scenes/FieldScene.cs`, `OnlineVision.cs` | 종단 이동·보정 검사 | 보정 허용치를 0으로 바꿔 떨림을 본다 |
| 7. 운영 | [관측](observability.md), [운영 런북](operations-runbook.md) | `SharedObservability/ServiceDrain.cs` | `Invoke-EndToEndChecks.ps1 -StrictDrain` 경로 | 부하 중 Field 하나를 drain한다 |
| 8. 확장 | [스케일 아웃](scale-out.md), [샤딩 범위](character-sharding-scope.md) | `SharedDiscovery/`, `InstanceStore.cs` | `ImplementationChecks`의 route/slot 검사 | Map 1 채널을 하나 더 띄운다 |

```mermaid
flowchart LR
  Loop[서버 권위·게임 루프] --> Protocol[프로토콜]
  Protocol --> Session[세션 수명]
  Session --> Writer[단일 writer·멱등]
  Loop --> AOI[AOI·동기화]
  AOI --> Prediction[예측·보정]
  Writer --> Operations[관측·drain]
  Session --> Scale[디스커버리·확장]
  Operations --> Scale
```

## 큰 파일을 읽는 법

`FieldRuntime.cs`는 위에서 아래로 입장과 입력, 클라이언트 패킷, 전투, 콘텐츠, 스킬, 맵 전이, 재개·인계, 퇴장·저장, 시야 순서다. 저장 경로는 `FieldRuntime.Persistence.cs`에 모아 루프 상태를 공유하는 `partial`로만 분리한다. 콘텐츠 메서드는 모두 “DB 요청 → 인벤토리 재조회 → 루프에서 적용·응답” 형태다.

`FieldAdmissionProcessor.cs`는 요청 검증, Redis 티켓 소비, Field 후보 선택, 입장 예약, Gateway 라우팅 확정, 실패 보상, 재개·인계 순으로 읽는다. 외부 I/O와 보상 분기가 많으므로 성공 경로를 먼저 따라간 뒤 각 `catch`가 무엇을 반납하는지 본다.

## 문서 지도

- 현행 설계는 `architecture.md`, 이 문서, 게임 루프·세션·일관성 문서에서 시작한다.
- 기능별 상세는 `combat-system.md`, `skill-system.md`, `network-protocol.md`, `aoi-implementation.md`에 있다.
- 운영은 `usage.md`, `operations-runbook.md`, `observability.md`, `security.md`를 함께 본다.
- `implementation-plan.md`, `implementation-verification.md`, `final-verification-status.md`는 당시 판단을 보존한 역사 기록이다.
- 아직 외부 제품 선택이나 대규모 실배치로 검증하지 못한 범위는 [상용과의 차이](production-gap.md)에 남긴다.

# 단일 writer와 일관성

같은 캐릭터를 두 프로세스가 쓰면 마지막 저장이 앞선 거래나 아이템 소비를 되돌려 복제를 만든다. 이 저장소의 첫 규칙은 한 시점에 writer 하나다.

## lease와 epoch

단순 분산 락은 락을 쥔 프로세스가 멈췄다가 TTL 뒤 깨어나는 순간 안전하지 않다. 그래서 DB가 직접 검사하는 펜싱 토큰 `OwnerEpoch`를 쓴다. acquire는 epoch를 늘리고 save는 owner, epoch, DB 시각 기준 만료를 모두 검사한다. 애플리케이션 머신 시계끼리 맞는다고 가정하지 않는다.

```mermaid
sequenceDiagram
  participant A as Field A(epoch 1)
  participant DB
  participant B as Field B
  A->>DB: lease 획득
  Note over A: 긴 정지
  B->>DB: 만료 후 획득(epoch 2)
  A->>DB: epoch 1 저장
  DB-->>A: StaleOwner 거절
```

`StateVersion`은 epoch와 별개다. 같은 writer가 주기 저장과 퇴장 저장을 겹쳐 보내도 예상 버전이 맞는 한 요청만 갱신한다. 충돌을 받은 쪽은 자기 사본으로 덮지 말고 재조회하거나 세션을 종료해야 한다.

## 영수증과 재시도

네트워크는 응답을 잃을 수 있으므로 전달은 at-least-once다. `OperationReceipt`는 `(종류, RequestId)`에 요청 지문과 완료 응답을 저장해 exactly-once 효과를 만든다. 같은 키·같은 내용은 완료 응답을 재생하고, 같은 키·다른 내용은 `RequestConflict`다. 예약 중인 영수증은 경쟁 요청을 막고 완료 영수증은 14일 뒤 정리한다.

일시 오류 재시도는 명령이 조건부 UPDATE나 영수증으로 안전할 때만 한다. 거래의 두 캐릭터는 항상 CharacterId 오름차순으로 잠가 역할이 뒤집혀도 교착 순서를 같게 한다.

## 트랜잭션과 저장 정책

`DatabaseDialect.BeginWriteTransactionAsync`는 Serializable을 쓴다. 골드를 읽고 차감하거나 아이템 소유권을 옮기는 읽기-쓰기 묶음에서 lost update를 막는 선택이다. 비용은 직렬화 실패와 재시도 증가이며 SQLite는 본래 writer 하나라 병렬성이 더 낮다.

| 자료 | 정책 | 비정상 종료 시 최대 유실 |
| --- | --- | --- |
| 골드·아이템·퀘스트 보상 | 명령 트랜잭션 즉시 저장 | 커밋 성공이면 없음 |
| HP·사망·부활 | 사건 뒤 긴급 저장 | 진행 중 저장 직후 재시도까지의 짧은 구간 |
| 위치·경험치 | 5초 write-behind, 캐릭터별 분산 | 마지막 성공 저장 이후 약 5초 |
| 버프·쿨다운 | 메모리 전용 | 전부 |
| 활성 NPC 상태 | Field 권위 메모리 | 재시작 시 스폰 정의로 복구 |

write-through는 유실을 줄이지만 DB 부하가 크고, 이벤트 소싱은 재현성이 좋지만 모든 투영·보존 비용을 낳는다. 이 저장소는 소유물은 즉시, 고빈도 위치는 주기 저장을 택한다. 관련 근거는 [전투 저장](combat-system.md), [AOI](aoi-implementation.md), [성능 기준선](performance-baseline.md)에 있다.

먼저 `DBWorkerServer/CharacterRepository.cs`, `EconomyRepository.cs`, `SharedPersistence/DatabaseDialect.cs`, `DatabaseContractVerification.cs`, `FieldRuntimeLeaveTests.cs`를 연다.

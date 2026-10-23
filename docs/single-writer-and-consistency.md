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

저장 응답이 유실돼 DB가 이미 반영했는지 모를 때(`DatabaseFailure`·`Overloaded`)는 Field가 그 저장을 `PlayerState.UnconfirmedSave`로 기억하고, 다음 저장 앞에 **같은 `RequestId`·같은 내용으로** 먼저 다시 보낸다(`FieldRuntime.SendSaveAsync`). 영수증이 첫 결과(새 `StateVersion`)를 재생하므로 Field가 DB 버전을 따라잡는다. 새 `RequestId`로 새 저장만 보내면 DB 버전이 앞서 있어 영구 `VersionConflict`가 된다.

## 영수증과 재시도

네트워크는 응답을 잃을 수 있으므로 전달은 at-least-once다. `OperationReceipt`는 `RequestId` 하나를 키로(`Operation` 이름은 열로 따로 저장) 요청 지문과 완료 응답을 저장해 exactly-once 효과를 만든다. 같은 키·같은 내용은 완료 응답을 재생하고, 같은 키·다른 내용은 `RequestConflict`다. 응답이 아직 비어 있는(`CompletedAtUnixMs=0`) 미완료 영수증은 경쟁 요청을 막고 완료 영수증은 14일 뒤 정리한다.

일시 오류 재시도는 명령이 조건부 UPDATE나 영수증으로 안전할 때만 한다. 거래 정산은 두 캐릭터를 CharacterId 오름차순으로 **잠금 읽기(`FOR UPDATE`)하면서 각자의 writer lease(주인·epoch·시한)를 확인**한 뒤에야 골드와 아이템을 건드린다. 역할이 뒤집혀도 잠금 순서가 같아 겹친 두 정산은 교착이 아니라 줄을 선다. 정산의 `CommandId`는 거래 세션마다 하나(`TradeId`)라서, Field가 결과를 모를 때(`Unavailable`) 같은 번호로 다시 보내도 영수증이 첫 결과를 재생한다.

처치 보상도 같은 원칙이다. 첫 시도가 `DatabaseFailure`·`Overloaded`로 끝나면 Field가 **같은 `RequestId`로** 1·2·4·8·15·30초 간격으로 다시 보내고(`FieldRuntime.KeepRetryingKillReward`), 끝내 못 넣으면 요청 내용 전체를 오류 로그와 `field.reward.lost` 지표로 남긴다. 퇴장은 lease를 반납하기 전에 재시도가 끝나길 최대 10초 기다린다. 한계: 재시도는 Field 메모리에만 있어 프로세스가 죽으면 사라진다(로그에 내용이 남지 않는다).

## 트랜잭션과 저장 정책

`DatabaseDialect.BeginWriteTransactionAsync`는 Serializable을 쓴다. 골드를 읽고 차감하거나 아이템 소유권을 옮기는 읽기-쓰기 묶음에서 lost update를 막는 선택이다. 비용은 직렬화 실패와 재시도 증가이며 SQLite는 본래 writer 하나라 병렬성이 더 낮다.

이 격리 수준 하나에만 기대지 않도록 읽고-계산하고-쓰는 경로에 잠금 읽기(`FOR UPDATE`)나 조건부 UPDATE를 함께 둔다. 상점·우편·퀘스트·거래 정산·처치 보상(처치자와 파티원)은 잠금 읽기, 장비 변경(`Version=`)·버리기(`Status=0`)·거래의 아이템 이전은 조건부 UPDATE다. 안전망도 유지한다 — DBWorker는 시작할 때 쓰기 트랜잭션이 실제로 Serializable인지 DB에 물어(`IDatabaseDialect.VerifyWriteIsolationAsync`) 아니면 시작을 거부한다(DB에 닿지 못하면 경고만 하고 readiness가 따로 다룬다).

`Character.Gold`에는 `CHECK (Gold >= 0)`이 있다(game 마이그레이션 0011. SQLite는 `ADD CONSTRAINT`가 없어 트리거 둘로 같은 효과를 낸다). 가산은 `GoldMath.TryAdd`로 넘침을 먼저 거절한다(`EconomyResult.GoldLimit`).

| 자료 | 정책 | 비정상 종료 시 최대 유실 |
| --- | --- | --- |
| 골드·아이템·퀘스트 보상, 처치 경험치 | 명령 트랜잭션 즉시 저장 | 커밋 성공이면 없음 |
| HP·사망·부활 | 사건 뒤 긴급 저장 | 진행 중 저장 직후 재시도까지의 짧은 구간 |
| 위치 | 5초 write-behind, 캐릭터별 분산 | 마지막 성공 저장 이후 약 5초 |
| 버프·쿨다운 | 메모리 전용 | 전부 |
| 활성 NPC 상태 | Field 권위 메모리 | 재시작 시 스폰 정의로 복구 |

write-through는 유실을 줄이지만 DB 부하가 크고, 이벤트 소싱은 재현성이 좋지만 모든 투영·보존 비용을 낳는다. 이 저장소는 소유물은 즉시, 고빈도 위치는 주기 저장을 택한다. 관련 근거는 [전투 저장](combat-system.md), [AOI](aoi-implementation.md), [성능 기준선](performance-baseline.md)에 있다.

먼저 `DBWorkerServer/CharacterRepository.cs`, `EconomyRepository.cs`, `SharedPersistence/DatabaseDialect.cs`, `DatabaseContractVerification.cs`, `FieldRuntimeLeaveTests.cs`를 연다.

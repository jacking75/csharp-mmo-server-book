# NPCServer

NPCServer는 월드당 하나만 실행되며 DBWorker에서 NPC 월드 임대를 얻은 뒤 기준 배치와 저장 상태를 로드한다. 100ms 순찰 틱으로 이동하고, 5초마다 상태를 저장하며 200ms마다 담당 Field에 snapshot을 전송한다.

`NPC:WorldId`, `NPC:DbWorkerUrl`, `NPC:InternalKey`, `NPC:FieldRoutes`를 설정한다. 임대를 갱신하거나 저장하지 못하면 순찰과 snapshot 전송을 중단하고 종료한다. 정상 종료 시 마지막 저장 뒤 현재 epoch의 임대를 해제한다.

Field는 DBWorker의 현재 NPC owner/epoch와 일치하는 snapshot만 적용하며 1초 동안 새 snapshot이 없으면 표시 상태를 지운다. NPCServer는 GameDB에 직접 연결하지 않는다.

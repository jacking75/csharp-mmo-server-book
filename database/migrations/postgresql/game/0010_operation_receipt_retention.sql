-- 멱등 영수증에 보관 기간을 두기 위한 색인(P06).
--
-- 정리 질의가 "완료 시각이 기준보다 이른 것"을 지운다. 색인이 없으면 그 질의가 표 전체를 훑고,
-- 표가 클수록 정리가 더 오래 걸린다 — 정리하려고 만든 부하가 정리를 막는 모양이 된다.
-- 쓰기 비용은 영수증 한 줄당 한 번뿐이라 이 표에서는 값이 싸다.
CREATE INDEX "IX_OperationReceipt_CompletedAt" ON "OperationReceipt" ("CompletedAtUnixMs");

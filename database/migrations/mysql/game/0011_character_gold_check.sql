-- Character.Gold 에 음수 방지 제약을 건다(C10). 지금까지는 "코드가 음수를 만들지 않는다"는 약속뿐이었고 DB는 -5도 받아들였다.
--
-- 이미 음수 골드 행이 있으면 이 문장은 실패한다(MySQL 8.0.16+는 CHECK 를 강제한다). 그 행은 사고의 흔적이므로
-- 조용히 고치지 말고 원인을 조사한 뒤 바로잡고 다시 적용한다.
ALTER TABLE `Character` ADD CONSTRAINT CK_Character_Gold CHECK (Gold >= 0);

-- Character.Gold 에 음수 방지 제약을 건다(C10). 지금까지는 "코드가 음수를 만들지 않는다"는 약속뿐이었고 DB는 -5도 받아들였다.
--
-- SQLite 는 기존 표에 CHECK 제약을 더하는 문장(ADD CONSTRAINT)이 없다. 표를 새로 만들어 옮기면 외래키가 걸린 부모 표를
-- 건드려야 하므로, 같은 효과를 내는 트리거 둘로 막는다. 이미 음수 골드 행이 있어도 이 마이그레이션은 성공하지만
-- 그 행을 고치려는 UPDATE 도 (Gold 를 0 이상으로 바꾸는 경우를 빼고) 막힌다.
CREATE TRIGGER CK_Character_Gold_Insert BEFORE INSERT ON Character
WHEN NEW.Gold < 0
BEGIN
    SELECT RAISE(ABORT, 'CHECK constraint failed: Character.Gold >= 0');
END;

CREATE TRIGGER CK_Character_Gold_Update BEFORE UPDATE OF Gold ON Character
WHEN NEW.Gold < 0
BEGIN
    SELECT RAISE(ABORT, 'CHECK constraint failed: Character.Gold >= 0');
END;

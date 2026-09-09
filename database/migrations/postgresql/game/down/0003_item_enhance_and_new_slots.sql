-- 슬롯 5·6에 장착된 아이템은 되돌릴 자리가 없으므로 벗긴 뒤 지운다.
DELETE FROM "CharacterEquipment" WHERE "Slot" IN (5, 6);
ALTER TABLE "CharacterEquipment" DROP CONSTRAINT "CK_CharacterEquipment_Slot";
ALTER TABLE "CharacterEquipment" ADD CONSTRAINT "CK_CharacterEquipment_Slot" CHECK ("Slot" BETWEEN 0 AND 4);
ALTER TABLE "CharacterItem" DROP COLUMN "EnhanceLevel";

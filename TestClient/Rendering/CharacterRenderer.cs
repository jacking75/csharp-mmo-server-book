using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using TestClient.Core;
using TestClient.Model;

namespace TestClient.Rendering;

/// <summary>
/// 캐릭터를 방향(Facing)에 맞춰 2D 페이퍼돌 + 본 기반으로 그린다.
/// 정면/뒷모습: 정면 캔버스를 본 영역으로 잘라 변형(뒷모습은 좌우반전 + 뒤통수 아트).
/// 측면: 프로필 전용 부품 아트를 본에 부착(앞/뒤 팔다리 분리).
/// 어느 방향이든 장비가 본을 따라 함께 움직인다.
/// </summary>
public static class CharacterRenderer
{
    public const int CanvasWidth = CharacterRig.CanvasW;
    public const int CanvasHeight = CharacterRig.CanvasH;

    /// <summary>정면 정지 자세로 그린다(생성/선택/장비 미리보기용).</summary>
    public static void Draw(GameContext ctx, Character ch, Vector2 topLeft, float scale)
        => DrawPaperdoll(ctx, ch, topLeft, scale, Pose.Idle, flip: false, bodySuffix: "");

    /// <summary>지정한 자세/방향으로 그린다(필드 애니메이션용).</summary>
    public static void Draw(GameContext ctx, Character ch, Vector2 topLeft, float scale, in Pose pose, Facing facing)
    {
        switch (facing)
        {
            case Facing.Up:
                // 뒷모습: 좌우 대칭 페이퍼돌을 반전하면 무기/방패가 올바른 쪽으로 간다.
                DrawPaperdoll(ctx, ch, topLeft, scale, pose, flip: true, bodySuffix: "_back");
                break;
            case Facing.Left:
                DrawSide(ctx, ch, topLeft, scale, pose, flip: true);
                break;
            case Facing.Right:
                DrawSide(ctx, ch, topLeft, scale, pose, flip: false);
                break;
            default:
                DrawPaperdoll(ctx, ch, topLeft, scale, pose, flip: false, bodySuffix: "");
                break;
        }
    }

    // ── 정면/뒷모습: 본 영역 슬라이스 + 통짜 장비 부착 ─────────────────────
    private static void DrawPaperdoll(GameContext ctx, Character ch, Vector2 topLeft, float scale,
        in Pose pose, bool flip, string bodySuffix)
    {
        string g = ch.Gender == Gender.Male ? "male" : "female";
        Color tunic = GameInfo.ClassColor(ch.Class);
        Vector2 origin = topLeft + pose.Root * scale;

        foreach (var bone in CharacterRig.DrawOrder)
        {
            Rectangle slice = CharacterRig.Slice(bone);
            Vector2 pivot = CharacterRig.Pivot(bone);
            float rot = pose.Rotation(bone);

            DrawSlice(ctx, (ch.HairStyle > 0 ? "bald_" : "") + $"body_{g}{bodySuffix}", slice, pivot, origin, scale, rot, flip, Color.White);
            DrawSlice(ctx, $"tunic_{g}", slice, pivot, origin, scale, rot, flip, tunic);

            int bottom = ch.Equipment[EquipSlot.Bottom];
            if (bottom > 0)
                DrawSlice(ctx, BackKey(ctx, $"bottom_{bottom}", flip), slice, pivot, origin, scale, rot, flip, Color.White);

            int top = ch.Equipment[EquipSlot.Top];
            if (top > 0)
                DrawSlice(ctx, BackKey(ctx, $"top_{top}", flip), slice, pivot, origin, scale, rot, flip, Color.White);

            if (ch.HairStyle is >= 1 and <= 4)
                DrawSlice(ctx, $"hair_{ch.HairStyle}_{g}{bodySuffix}", slice, pivot, origin, scale, rot, flip, Color.White);

            switch (bone)
            {
                case Bone.ArmL:
                    DrawAttached(ctx, "shield", ch.Equipment[EquipSlot.Shield], pivot, origin, scale, rot, flip);
                    break;
                case Bone.Head:
                    DrawAttached(ctx, "hat", ch.Equipment[EquipSlot.Hat], pivot, origin, scale, rot, flip);
                    break;
                case Bone.ArmR:
                    DrawAttached(ctx, "weapon", ch.Equipment[EquipSlot.Weapon], pivot, origin, scale, rot, flip, pose.AttackWeapon);
                    break;
            }
        }
    }

    // ── 측면: 프로필 부품 아트를 관절에 부착(앞/뒤 분리, 뒤쪽은 어둡게) ──────
    private static void DrawSide(GameContext ctx, Character ch, Vector2 topLeft, float scale, in Pose pose, bool flip)
    {
        string g = ch.Gender == Gender.Male ? "male" : "female";
        Color tunic = GameInfo.ClassColor(ch.Class);
        Vector2 origin = topLeft + pose.Root * scale;

        var shoulder = new Vector2(100, 104);
        var hip = new Vector2(100, 198);
        var neck = new Vector2(100, 90);
        var far = new Color(165, 165, 175); // 뒤쪽 팔다리는 어둡게(깊이감)
        const float off = 5f;               // 앞/뒤 좌우 분리량

        int hat = ch.Equipment[EquipSlot.Hat];
        int top = ch.Equipment[EquipSlot.Top];
        int bottom = ch.Equipment[EquipSlot.Bottom];
        int shield = ch.Equipment[EquipSlot.Shield];
        int weapon = ch.Equipment[EquipSlot.Weapon];

        // 뒤쪽 팔
        DrawPart(ctx, $"side_arm_{g}", shoulder, -off, origin, scale, pose.ArmR, flip, far);
        // 뒤쪽 다리(+하의)
        DrawPart(ctx, $"side_leg_{g}", hip, -off, origin, scale, pose.LegR, flip, far);
        if (bottom > 0)
            DrawPart(ctx, $"side_bottom_{bottom}", hip, -off, origin, scale, pose.LegR, flip, far);

        // 몸통 + 튜닉 + 상의
        DrawPart(ctx, $"side_body_{g}", hip, 0f, origin, scale, pose.Torso, flip, Color.White);
        DrawPart(ctx, $"side_tunic_{g}", hip, 0f, origin, scale, pose.Torso, flip, tunic);
        if (top > 0)
            DrawPart(ctx, $"side_top_{top}", hip, 0f, origin, scale, pose.Torso, flip, Color.White);

        // 머리 + 모자
        DrawPart(ctx, (ch.HairStyle > 0 ? "bald_" : "") + $"side_head_{g}", neck, 0f, origin, scale, pose.Head, flip, Color.White);
        if (ch.HairStyle is >= 1 and <= 4)
            DrawPart(ctx, $"side_hair_{ch.HairStyle}_{g}", neck, 0f, origin, scale, pose.Head, flip, Color.White);
        if (hat > 0)
            DrawPart(ctx, $"side_hat_{hat}", neck, 0f, origin, scale, pose.Head, flip, Color.White);

        // 앞쪽 다리(+하의)
        DrawPart(ctx, $"side_leg_{g}", hip, off, origin, scale, pose.LegL, flip, Color.White);
        if (bottom > 0)
            DrawPart(ctx, $"side_bottom_{bottom}", hip, off, origin, scale, pose.LegL, flip, Color.White);

        // 앞쪽 팔(+방패+무기)
        DrawPart(ctx, $"side_arm_{g}", shoulder, off, origin, scale, pose.ArmL, flip, Color.White);
        if (shield > 0)
            DrawPart(ctx, $"side_shield_{shield}", shoulder, off, origin, scale, pose.ArmL, flip, Color.White);
        if (weapon > 0)
            DrawPart(ctx, $"side_weapon_{weapon}", shoulder, off, origin, scale, pose.ArmL, flip, Color.White);
    }

    private static readonly Rectangle FullCanvas = new(0, 0, CharacterRig.CanvasW, CharacterRig.CanvasH);

    private static string BackKey(GameContext ctx, string key, bool back)
        => back && ctx.Assets.Contains(key + "_back") ? key + "_back" : key;

    // 본 영역(src)만 잘라 피벗을 중심으로 회전시켜 그린다.
    private static void DrawSlice(GameContext ctx, string key, Rectangle src, Vector2 pivot,
        Vector2 origin, float scale, float rot, bool flip, Color color)
    {
        var tex = ctx.Assets.Get(key);
        ctx.SpriteBatch.Draw(tex, MapPivot(pivot, origin, scale, flip), src, color,
            flip ? -rot : rot, OriginIn(src, pivot, flip), scale,
            flip ? SpriteEffects.FlipHorizontally : SpriteEffects.None, 0f);
    }

    // 통짜 스프라이트를 본의 피벗/회전에 부착해 그린다(긴 무기/방패/모자).
    private static void DrawAttached(GameContext ctx, string prefix, int index, Vector2 pivot,
        Vector2 origin, float scale, float rot, bool flip, bool attack = false)
    {
        if (index <= 0)
            return;

        string key = BackKey(ctx, $"{prefix}_{index}", flip);
        if (attack && !flip && ctx.Assets.Contains(key + "_attack")) key += "_attack";
        var tex = ctx.Assets.Get(key);
        ctx.SpriteBatch.Draw(tex, MapPivot(pivot, origin, scale, flip), FullCanvas, Color.White,
            flip ? -rot : rot, OriginIn(FullCanvas, pivot, flip), scale,
            flip ? SpriteEffects.FlipHorizontally : SpriteEffects.None, 0f);
    }

    // 측면 부품(통짜 프로필 아트)을 관절에 부착해 그린다. offsetX로 앞/뒤를 분리한다.
    private static void DrawPart(GameContext ctx, string key, Vector2 pivot, float offsetX,
        Vector2 origin, float scale, float rot, bool flip, Color tint)
    {
        var tex = ctx.Assets.Get(key);
        Vector2 pos = MapPivot(pivot, origin, scale, flip);
        pos.X += (flip ? -offsetX : offsetX) * scale;
        ctx.SpriteBatch.Draw(tex, pos, FullCanvas, tint, flip ? -rot : rot,
            OriginIn(FullCanvas, pivot, flip), scale,
            flip ? SpriteEffects.FlipHorizontally : SpriteEffects.None, 0f);
    }

    // 소스 내 회전 원점. flip 시 FlipHorizontally가 쿼드 내부만 뒤집으므로
    // 원점 X도 소스 폭 기준으로 미러링해야 전역 좌우반전이 정확히 맞는다.
    private static Vector2 OriginIn(Rectangle src, Vector2 pivot, bool flip)
    {
        float ox = pivot.X - src.X;
        if (flip)
            ox = src.Width - ox;
        return new Vector2(ox, pivot.Y - src.Y);
    }

    // 캔버스 좌표의 피벗을 화면 좌표로 변환(좌우반전 반영).
    private static Vector2 MapPivot(Vector2 p, Vector2 origin, float scale, bool flip)
    {
        float x = flip ? (CharacterRig.CanvasW - p.X) : p.X;
        return new Vector2(origin.X + x * scale, origin.Y + p.Y * scale);
    }
}

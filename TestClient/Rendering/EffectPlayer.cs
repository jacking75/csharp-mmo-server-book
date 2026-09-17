using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SharedProtocol;
using TestClient.Core;

namespace TestClient.Rendering;

/// <summary>서버가 승인한 사건의 연출만 재생한다. 전투 판정에는 관여하지 않는다.</summary>
public sealed class EffectPlayer
{
    private sealed record Effect(string Key, Vector2 Position, float Started, float Duration, int Amount = 0, Vector2? From = null);
    private readonly List<Effect> _active = new();

    public void Clear() => _active.Clear();

    public void Play(GameContext ctx, string key, Vector2 feet, float now, float delay = 0, Vector2? from = null)
    {
        if (_active.Count >= 256) _active.RemoveAt(0);
        _active.Add(new(key, feet, now + delay, from.HasValue ? .2f : ctx.Assets.Sheet(key).Duration, From: from));
    }

    public void Number(Vector2 feet, int amount, float now)
    {
        if (amount == 0) return;
        if (_active.Count >= 256) _active.RemoveAt(0);
        _active.Add(new("ui_damage_digits", feet, now, .9f, amount));
    }

    public void Skill(GameContext ctx, int id, Vector2 caster, Vector2 target, float now)
    {
        string key = id switch
        {
            1001 => "fx_smash", 1002 => "fx_war_cry", 1003 => "fx_guard",
            2001 => "fx_fireball_hit", 2002 => "fx_heal", 2003 or 9002 => "fx_haste",
            3001 => "fx_hit_spark", 3002 => "fx_focus", 9001 => "fx_first_aid", _ => null
        };
        if (key is null) return;
        bool projectile = id is 2001 or 3001;
        if (projectile) Play(ctx, id == 2001 ? "fx_fireball_projectile" : "fx_arrow_projectile", target - new Vector2(0, 25), now, from: caster - new Vector2(0, 45));
        Play(ctx, key, id is 1001 or 2001 or 3001 ? target : caster, now, projectile ? .2f : 0);
    }

    public void Draw(GameContext ctx, Vector2 camera, float now)
    {
        _active.RemoveAll(e => now >= e.Started + e.Duration);
        foreach (var effect in _active)
        {
            float age = now - effect.Started;
            if (age < 0) continue;
            Vector2 feet = effect.Position - camera;
            var sheet = ctx.Assets.Sheet(effect.Key);
            if (effect.Amount != 0)
            {
                string digits = (effect.Amount > 0 ? "+" : "-") + Math.Abs((long)effect.Amount);
                var color = (effect.Amount > 0 ? new Color(130, 235, 160) : Color.White) * Math.Clamp((.9f - age) * 3, 0, 1);
                for (int i = 0; i < digits.Length; i++)
                {
                    int glyph = digits[i] == '-' ? 10 : digits[i] == '+' ? 11 : digits[i] - '0';
                    ctx.SpriteBatch.Draw(ctx.Assets.Get(effect.Key), new Rectangle((int)feet.X - digits.Length * 8 + i * 16, (int)(feet.Y - 70 - age * 35), 16, 22),
                        new Rectangle(glyph * 24, 0, 24, 32), color);
                }
            }
            else if (effect.From is { } from)
            {
                Vector2 direction = effect.Position - from;
                Vector2 position = Vector2.Lerp(from, effect.Position, Math.Clamp(age / effect.Duration, 0, 1)) - camera;
                ctx.SpriteBatch.Draw(ctx.Assets.Get(effect.Key), position, sheet.Frame(age), Color.White,
                    MathF.Atan2(direction.Y, direction.X), new Vector2(sheet.FrameWidth / 2f, sheet.FrameHeight / 2f), 1, SpriteEffects.None, 0);
            }
            else ctx.Assets.Draw(ctx.SpriteBatch, effect.Key,
                new Rectangle((int)feet.X - sheet.FrameWidth / 2, (int)feet.Y - sheet.FrameHeight, sheet.FrameWidth, sheet.FrameHeight), age, loop: false);
        }
    }

    public static void DrawBuffs(GameContext ctx, Vector2 feet, PlayerBuffData[] buffs, float time)
    {
        foreach (var buff in buffs)
        {
            string key = (SkillBuffKind)buff.BuffKind switch
            {
                SkillBuffKind.Defense => "fx_guard", SkillBuffKind.MoveSpeed => "fx_haste",
                SkillBuffKind.AttackPower when buff.SkillId == 3002 => "fx_focus", _ => null
            };
            if (key is null || buff.RemainMs <= 0) continue;
            var sheet = ctx.Assets.Sheet(key);
            int y = (int)feet.Y - sheet.FrameHeight - (key == "fx_focus" ? 90 : 0);
            ctx.Assets.Draw(ctx.SpriteBatch, key, new Rectangle((int)feet.X - sheet.FrameWidth / 2, y, sheet.FrameWidth, sheet.FrameHeight),
                key == "fx_guard" ? sheet.Duration : time, loop: key != "fx_guard");
        }
    }
}

using SharedObservability;
using SharedProtocol;

namespace FieldServer.World;

// ---- 스킬 ------------------------------------------------------------------------
public sealed partial class FieldRuntime
{
    /// <summary>
    /// 스킬 사용은 로직 스레드에서 검증하고 쿨다운을 시작한 뒤 효과를 적용한다.
    /// 검증에서 막히면 쿨다운을 쓰지 않고 시전자에게만 실패를 알린다.
    /// </summary>
    private void UseSkill(string admissionId, PlayerState player, UseSkillRequest request)
    {
        var kill = ApplySkill(admissionId, player, request);
        if (kill is not null)
        {
            GrantKillReward(admissionId, player, kill);
        }
    }

    // 로직 스레드에서만 호출한다. 검증·쿨다운·효과 적용·브로드캐스트가 한 틱 안에서 끝난다. 처치했으면 그 정보를 돌려준다.
    private Kill? ApplySkill(string admissionId, PlayerState player, UseSkillRequest request)
    {
        var accepted = AcceptSkill(admissionId, player, request);
        if (accepted.Skill is null)
        {
            QueueSkillUsed(player, player, request.SkillId, request.TargetNpcId, accepted.Result, 0, 0);
            return null;
        }

        var skill = accepted.Skill;
        var now = _time.GetTimestamp();
        var result = SkillUseResult.None;
        var amount = 0;
        Kill? kill = null;

        switch ((SkillKind)skill.Kind)
        {
            case SkillKind.Damage:
                if (!_world.TryGetNpc(request.TargetNpcId, out var npc) || !npc.Alive)
                {
                    result = SkillUseResult.Failed;
                    break;
                }

                // 스킬 위력은 기본 공격력에 더해진다. 방어를 빼는 공식은 기본 공격과 같은 것을 쓴다.
                var hpBefore = npc.Hp;
                kill = Strike(player, npc, accepted.Power, now);
                amount = hpBefore - npc.Hp;
                break;

            case SkillKind.Heal:
                amount = player.Heal(skill.Power);
                break;

            default:
                player.ApplyBuff(skill, now);
                amount = skill.BuffValue;
                break;
        }

        IEnumerable<PlayerState> viewers = result == SkillUseResult.None ? ViewersOf(player) : [player];
        foreach (var viewer in viewers)
        {
            QueueSkillUsed(viewer, player, skill.SkillId, request.TargetNpcId, result, amount, skill.CooldownMs);
        }

        return kill;
    }

    // 로직 스레드에서만 호출한다. 통과하면 쿨다운이 시작되고 적용할 스킬과 최종 위력을 돌려준다.
    private (SkillUseResult Result, SkillData? Skill, int Power) AcceptSkill(string admissionId, PlayerState player,
        UseSkillRequest request)
    {
        if (!_world.TryGet(admissionId, out var current) || current != player || player.Transferring || player.Dead)
        {
            return (SkillUseResult.Failed, null, 0);
        }

        if (!_skills.TryGet(request.SkillId, out var skill))
        {
            return (SkillUseResult.UnknownSkill, null, 0);
        }

        // 직업·레벨 조건에 더해 이 캐릭터가 실제로 배운 스킬인지 본다.
        if (!skill.Allows(player.Appearance.ClassCode, player.Level) || !player.HasLearned(skill.SkillId))
        {
            return (SkillUseResult.NotLearned, null, 0);
        }

        var now = _time.GetTimestamp();
        if (!player.SkillReady(skill.SkillId, now))
        {
            return (SkillUseResult.Cooling, null, 0);
        }

        if ((SkillTarget)skill.Target == SkillTarget.Enemy)
        {
            if (!_world.TryGetNpc(request.TargetNpcId, out var npc) || npc.MapId != player.MapId || !npc.Alive)
            {
                return (SkillUseResult.NoTarget, null, 0);
            }

            var dx = npc.X - player.X;
            var dy = npc.Y - player.Y;
            if (dx * dx + dy * dy > skill.Range * skill.Range)
            {
                return (SkillUseResult.OutOfRange, null, 0);
            }
        }

        player.StartCooldown(skill.SkillId, skill.CooldownMs, now);
        _gameLog?.Enqueue(GameEventType.SkillUse, player.Admission.AccountId, player.Admission.CharacterId, skill.SkillId);

        // 스킬 위력은 캐릭터의 공격력 위에 얹힌다. 공격력 버프는 이미 Attack에 반영되어 있다.
        return (SkillUseResult.None, skill, player.Attack + skill.Power);
    }

    private void QueueSkillList(PlayerState player)
        => QueuePublic(player, new SkillListResponse
        {
            Result = (short)(_skills.Loaded ? 0 : (int)CharacterServiceResult.DatabaseFailure),
            Skills = _skills.Learned(player.LearnedSkills),
        }, PacketId.SkillListResponse);

    private void QueueSkillUsed(
        PlayerState viewer, PlayerState caster, int skillId, long targetNpcId, SkillUseResult result, int amount, int cooldownMs)
        => QueuePublic(viewer, new SkillUsed
        {
            CharacterId = caster.Admission.CharacterId,
            SkillId = skillId,
            TargetNpcId = targetNpcId,
            Result = (short)result,
            Amount = amount,
            CooldownMs = cooldownMs,
        }, PacketId.SkillUsed);
}

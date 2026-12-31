namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>Names of the scalar fields in <see cref="EntityStats.Fields"/>.</summary>
public static class BalanceFields
{
    public const string DamageMin = "damageMin";
    public const string DamageMax = "damageMax";
    public const string HpMin = "hpMin";
    public const string HpMax = "hpMax";
    public const string AttackMin = "attackMin";
    public const string AttackMax = "attackMax";
    public const string DiscCooldownMin = "discCooldownMin";
    public const string DiscCooldownMax = "discCooldownMax";
    public const string SkillCooldown = "skillCooldown";
    public const string Range = "range";
    public const string Speed = "speed";
    public const string TargetArea = "targetAreaType";
    public const string Attribute = "attributeType";

    /// <summary>Prefix of the change field of a sub-table value: <c>effect.{key}.{value}</c>.</summary>
    public const string EffectPrefix = "effect.";

    // Kickers. Columns of kicker_parameter keep their name; kicker skill and special skill columns are prefixed.
    public const string MoveSpeed = "speed";
    public const string MoveCharge = "addMoveSpecialSkillPoint";
    public const string HitCharge = "addWeaponAttackSpecialSkillPoint";
    public const string KickerSkillPrefix = "skill.";
    public const string KickerSkillCooldown = "skill.coolTime";
    public const string KickerSkillPower = "skill.coefficient";
    public const string SpecialPrefix = "special.";
    public const string SpecialDuration = "special.duration";
}

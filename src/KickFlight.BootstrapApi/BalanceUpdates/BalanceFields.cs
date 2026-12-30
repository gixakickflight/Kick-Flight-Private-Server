namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>Names of the scalar fields in <see cref="DiscStats.Fields"/>.</summary>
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

    /// <summary>Prefix of the change field of a sub-table value: <c>effect.{key}.{value}</c>.</summary>
    public const string EffectPrefix = "effect.";
}

using System.Globalization;
using System.Text;

namespace KickFlight.BootstrapApi.BalanceUpdates;

public enum BalancePostKind
{
    /// <summary>Changes since the previous post.</summary>
    Update,

    /// <summary>The first post: everything that differs from the reference disc data.</summary>
    Initial,
}

public sealed record BalancePost(string Language, string Title, string Markdown);

/// <summary>Player-facing Markdown for a list of changes.</summary>
public static class BalanceMarkdown
{
    private sealed record Texts(
        string Title, string Intro, string InitialTitle, string InitialIntro,
        string Buffs, string Nerfs, string Adjustments,
        string Damage, string Hp, string Attack, string Healing, string EffectDuration,
        string Cooldown, string EffectAdjusted,
        string StatusEffect, string Knockback, string Pull, string Trap, string Range, string Speed,
        string CorrectionsTitle, string CorrectionsIntro, KickerTexts Kicker);

    /// <summary><c>{0}</c> in the hit texts is the combo step, from 1.</summary>
    private sealed record KickerTexts(
        string Discs, string Kickers,
        string MoveSpeed, string MoveCharge, string HitCharge, string Hit, string HitDamage,
        string SkillCooldown, string SkillPower, string SkillDamage, string SpecialDuration, string SpecialDamage,
        string Hp, string Attack, string Defense, string Movement, string Targeting, string DashAttack,
        string BoostRecovery, string BodySize, string HpScaling, string AttackScaling,
        string Skill, string Special, string Passive, string BasicAttack, string BasicAttackStep);

    private static readonly Dictionary<string, Texts> Languages = new(StringComparer.Ordinal)
    {
        ["en"] = new(
            "Balance changes",
            "Here is what changed. Damage multipliers are per hit.",
            "Balance changes so far",
            "The balance changes made so far. Damage multipliers are per hit.",
            "Buffs", "Nerfs", "Adjustments",
            "damage", "HP", "attack", "healing", "effect duration",
            "cooldown", "Effect adjusted:",
            "status effect", "knockback", "pull", "trap", "range", "speed",
            "Damage value corrections",
            "These disc values differ from our reference disc data. The value after the arrow is the one in use. Damage multipliers are per hit.",
            new(
                "Discs", "Kickers",
                "Movement speed", "Special charge while moving", "Special charge per basic hit", "Basic attack, hit {0}", "Basic attack, hit {0} damage",
                "Kicker skill cooldown", "Kicker skill power", "Kicker skill damage", "Special skill duration", "Special skill damage",
                "HP", "attack", "defense", "movement", "auto-targeting", "dash attack", "boost recovery", "body size", "HP scaling", "attack scaling",
                "Kicker skill", "special skill", "passive ability", "basic attack", "basic attack, hit {0}")),
        ["es"] = new(
            "Cambios de equilibrio",
            "Esto es lo que cambió. Los multiplicadores de daño son por golpe.",
            "Cambios de equilibrio hasta ahora",
            "Los cambios de equilibrio realizados hasta ahora. Los multiplicadores de daño son por golpe.",
            "Mejoras", "Reducciones", "Ajustes",
            "daño", "PV", "ataque", "curación", "duración del efecto",
            "recarga", "Efecto ajustado:",
            "efecto de estado", "empuje", "atracción", "trampa", "alcance", "velocidad",
            "Correcciones de valores de daño",
            "Estos valores de los discos difieren de nuestros datos de referencia. El valor después de la flecha es el que se usa. Los multiplicadores de daño son por golpe.",
            new(
                "Discos", "Kickers",
                "Velocidad de movimiento", "Carga especial al moverse", "Carga especial por golpe básico", "Ataque básico, golpe {0}", "Daño del ataque básico, golpe {0}",
                "Recarga de la habilidad de kicker", "Potencia de la habilidad de kicker", "Daño de la habilidad de kicker", "Duración de la habilidad especial", "Daño de la habilidad especial",
                "PV", "ataque", "defensa", "movimiento", "apuntado automático", "ataque con impulso", "recuperación de impulso", "tamaño del cuerpo", "escalado de PV", "escalado de ataque",
                "habilidad de kicker", "habilidad especial", "habilidad pasiva", "ataque básico", "ataque básico, golpe {0}")),
        ["ja"] = new(
            "バランス調整",
            "変更内容をお知らせします。ダメージ倍率は1ヒットあたりの値です。",
            "これまでのバランス調整",
            "これまでに行ったバランス調整です。ダメージ倍率は1ヒットあたりの値です。",
            "強化", "弱体化", "調整",
            "ダメージ", "HP", "攻撃力", "回復量", "効果時間",
            "クールタイム", "効果を調整：",
            "状態効果", "ノックバック", "引き寄せ", "トラップ", "射程", "速度",
            "ダメージ数値の訂正",
            "以下のディスクの数値は、当方の参照用データと異なります。矢印の後の値が実際に使われている値です。ダメージ倍率は1ヒットあたりの値です。",
            new(
                "ディスク", "キッカー",
                "移動速度", "移動で溜まる必殺ゲージ", "通常攻撃命中で溜まる必殺ゲージ", "通常攻撃 {0}段目", "通常攻撃 {0}段目のダメージ",
                "キッカースキルのクールタイム", "キッカースキルの威力", "キッカースキルのダメージ", "必殺技の効果時間", "必殺技のダメージ",
                "HP", "攻撃力", "防御力", "移動", "自動ターゲット", "ダッシュ攻撃", "ブースト回復", "体の大きさ", "HP補正", "攻撃力補正",
                "キッカースキル", "必殺技", "パッシブ能力", "通常攻撃", "通常攻撃 {0}段目")),
        ["zh"] = new(
            "平衡性调整",
            "以下是本次的改动内容。伤害倍率为每次命中的数值。",
            "至今为止的平衡性调整",
            "至今为止进行的平衡性调整。伤害倍率为每次命中的数值。",
            "增强", "削弱", "调整",
            "伤害", "HP", "攻击力", "治疗量", "效果持续时间",
            "冷却时间", "效果调整：",
            "状态效果", "击退", "牵引", "陷阱", "射程", "速度",
            "伤害数值更正",
            "以下唱片数值与我们的参考数据不同。箭头后的数值为实际使用的数值。伤害倍率为每次命中的数值。",
            new(
                "唱片", "Kicker",
                "移动速度", "移动时积攒的必杀能量", "普通攻击命中积攒的必杀能量", "普通攻击第{0}段", "普通攻击第{0}段伤害",
                "Kicker技能冷却时间", "Kicker技能威力", "Kicker技能伤害", "必杀技持续时间", "必杀技伤害",
                "HP", "攻击力", "防御力", "移动", "自动瞄准", "冲刺攻击", "冲刺能量回复", "体型", "HP修正", "攻击力修正",
                "Kicker技能", "必杀技", "被动能力", "普通攻击", "普通攻击第{0}段")),
        ["pt"] = new(
            "Mudanças de equilíbrio",
            "Veja o que mudou. Os multiplicadores de dano são por acerto.",
            "Mudanças de equilíbrio até agora",
            "As mudanças de equilíbrio feitas até agora. Os multiplicadores de dano são por acerto.",
            "Melhorias", "Reduções", "Ajustes",
            "dano", "PV", "ataque", "cura", "duração do efeito",
            "recarga", "Efeito ajustado:",
            "efeito de status", "repulsão", "atração", "armadilha", "alcance", "velocidade",
            "Correções de valores de dano",
            "Estes valores dos discos são diferentes dos nossos dados de referência. O valor depois da seta é o que está em uso. Os multiplicadores de dano são por acerto.",
            new(
                "Discos", "Kickers",
                "Velocidade de movimento", "Carga especial ao se mover", "Carga especial por golpe básico", "Ataque básico, golpe {0}", "Dano do ataque básico, golpe {0}",
                "Recarga da habilidade de kicker", "Potência da habilidade de kicker", "Dano da habilidade de kicker", "Duração da habilidade especial", "Dano da habilidade especial",
                "PV", "ataque", "defesa", "movimento", "mira automática", "ataque em investida", "recuperação de impulso", "tamanho do corpo", "ajuste de PV", "ajuste de ataque",
                "habilidade de kicker", "habilidade especial", "habilidade passiva", "ataque básico", "ataque básico, golpe {0}")),
    };

    public static IReadOnlyList<string> SupportedLanguages { get; } = ["en", "es", "ja", "zh", "pt"];

    /// <summary>
    /// <c>buff</c>, <c>nerf</c> or <c>adjust</c> when a heading is one of the generated section headings, in any
    /// language, so the pages can mark those sections.
    /// </summary>
    public static string? SectionOf(string heading)
    {
        foreach (var texts in Languages.Values)
        {
            if (string.Equals(heading, texts.Buffs, StringComparison.OrdinalIgnoreCase)) return "buff";
            if (string.Equals(heading, texts.Nerfs, StringComparison.OrdinalIgnoreCase)) return "nerf";
            if (string.Equals(heading, texts.Adjustments, StringComparison.OrdinalIgnoreCase)) return "adjust";
        }

        return null;
    }

    /// <summary>Whether a generated part is one published without numbers.</summary>
    public static bool IsEffectAdjusted(string part) =>
        Languages.Values.Any(texts => part.StartsWith(texts.EffectAdjusted, StringComparison.Ordinal));

    public static BalancePost Render(
        IReadOnlyList<BalanceChange> changes, NameCatalog catalog, string language,
        BalancePostKind kind = BalancePostKind.Update)
    {
        var texts = TextsFor(language);
        var initial = kind == BalancePostKind.Initial;
        var title = initial ? texts.InitialTitle : texts.Title;
        var markdown = new StringBuilder()
            .Append("# ").Append(title).Append("\n\n")
            .Append(initial ? texts.InitialIntro : texts.Intro).Append('\n');

        foreach (var (entityKind, partHeading) in new[]
                 {
                     (EntityKind.Disc, texts.Kicker.Discs),
                     (EntityKind.Kicker, texts.Kicker.Kickers),
                 })
        {
            var entities = Entities(changes, catalog, entityKind, texts);
            if (entities.Count == 0) continue;

            markdown.Append("\n## ").Append(partHeading).Append('\n');
            foreach (var (group, heading) in new[]
                     {
                         (ChangeGroup.Buff, texts.Buffs),
                         (ChangeGroup.Nerf, texts.Nerfs),
                         (ChangeGroup.Adjustment, texts.Adjustments),
                     })
            {
                var members = entities.Where(entity => entity.Group == group).ToList();
                if (members.Count == 0) continue;

                markdown.Append("\n### ").Append(heading).Append("\n\n");
                foreach (var entity in members) AppendEntity(markdown, entityKind, entity.Name, entity.Parts);
            }
        }

        return new BalancePost(language, title, markdown.ToString());
    }

    /// <summary>One neutral list of before → after disc values, without buff or nerf sections.</summary>
    public static BalancePost RenderCorrections(
        IReadOnlyList<BalanceChange> changes, NameCatalog catalog, string language)
    {
        var texts = TextsFor(language);
        var markdown = new StringBuilder()
            .Append("# ").Append(texts.CorrectionsTitle).Append("\n\n")
            .Append(texts.CorrectionsIntro).Append("\n\n");
        foreach (var disc in Entities(changes, catalog, EntityKind.Disc, texts))
        {
            AppendEntity(markdown, EntityKind.Disc, disc.Name, disc.Parts);
        }

        return new BalancePost(language, texts.CorrectionsTitle, markdown.ToString());
    }

    private static Texts TextsFor(string language) => Languages.TryGetValue(language, out var texts)
        ? texts
        : throw new ArgumentException($"Unsupported language: {language}", nameof(language));

    /// <summary>The entities of one kind that have something to publish, by name.</summary>
    private static List<(string Name, ChangeGroup Group, List<string> Parts)> Entities(
        IReadOnlyList<BalanceChange> changes, NameCatalog catalog, EntityKind kind, Texts texts) => changes
        .Where(change => change.Kind == kind)
        .GroupBy(change => change.EntityId)
        .Select(group => (
            Name: catalog.NameOf(kind, group.Key),
            Group: BalanceDiff.GroupOf(group),
            Parts: kind == EntityKind.Disc ? Parts(group.ToList(), texts) : KickerParts(group.ToList(), texts)))
        .Where(entity => entity.Parts.Count > 0)
        .OrderBy(entity => entity.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    // A kicker has many differently labelled values, so each one gets its own line.
    private static void AppendEntity(StringBuilder markdown, EntityKind kind, string name, List<string> parts)
    {
        markdown.Append("- {{ ").Append(name).Append(" }}");
        if (kind == EntityKind.Disc)
        {
            markdown.Append(": ").Append(string.Join("; ", parts)).Append('\n');
            return;
        }

        markdown.Append('\n');
        foreach (var part in parts) markdown.Append("  - ").Append(part).Append('\n');
    }

    private static List<string> KickerParts(List<BalanceChange> changes, Texts texts)
    {
        var parts = new List<string>();
        foreach (var change in changes.Where(change => change.Visibility != ChangeVisibility.Operator))
        {
            if (change.Visibility == ChangeVisibility.Line)
            {
                parts.Add($"{texts.EffectAdjusted} {KickerName(change.Field, texts)}");
                continue;
            }

            var kicker = texts.Kicker;
            var label = change.Field switch
            {
                BalanceFields.MoveSpeed => kicker.MoveSpeed,
                BalanceFields.MoveCharge => kicker.MoveCharge,
                BalanceFields.HitCharge => kicker.HitCharge,
                BalanceFields.KickerSkillCooldown => kicker.SkillCooldown,
                BalanceFields.KickerSkillPower => kicker.SkillPower,
                BalanceFields.SpecialDuration => kicker.SpecialDuration,
                _ when EffectKey(change.Field) == "attack" => Step(kicker.Hit, change.Field),
                _ when EffectKey(change.Field) == "attackHit" => Step(kicker.HitDamage, change.Field),
                _ when EffectKey(change.Field) == "skillHit" => kicker.SkillDamage,
                _ => kicker.SpecialDamage,
            };
            parts.Add($"{label}: {BalanceDiff.Format(change.Kind, change.Field, change.Before!.Value)} → " +
                      BalanceDiff.Format(change.Kind, change.Field, change.After!.Value));
        }

        return parts.Distinct().ToList();
    }

    /// <summary>The plain name of a value that is published without numbers.</summary>
    private static string KickerName(string field, Texts texts)
    {
        var kicker = texts.Kicker;
        if (field.StartsWith(BalanceFields.KickerSkillPrefix, StringComparison.Ordinal)) return kicker.Skill;
        if (field.StartsWith(BalanceFields.SpecialPrefix, StringComparison.Ordinal)) return kicker.Special;
        if (field.StartsWith(BalanceFields.EffectPrefix, StringComparison.Ordinal))
        {
            var key = EffectKey(field);
            if (key.StartsWith("attack", StringComparison.Ordinal))
            {
                return field.Contains(':') ? Step(kicker.BasicAttackStep, field) : kicker.BasicAttack;
            }

            return key.StartsWith("skill", StringComparison.Ordinal) ? kicker.Skill
                : key.StartsWith("special", StringComparison.Ordinal) ? kicker.Special
                : kicker.Passive;
        }

        return field switch
        {
            "maxHp" => kicker.Hp,
            "attack" => kicker.Attack,
            "defense" => kicker.Defense,
            "hpCorrection" => kicker.HpScaling,
            "attackCorrection" => kicker.AttackScaling,
            "footHeight" or "height" => kicker.BodySize,
            "recoveryBoostPoint" or "recoveryBoostPointGround" => kicker.BoostRecovery,
            _ when field.StartsWith("attackTargetSearch", StringComparison.Ordinal) => kicker.Targeting,
            _ when field.StartsWith("dashAttack", StringComparison.Ordinal) => kicker.DashAttack,
            _ => kicker.Movement,
        };
    }

    private static string EffectKey(string field) =>
        field.StartsWith(BalanceFields.EffectPrefix, StringComparison.Ordinal)
            ? field[BalanceFields.EffectPrefix.Length..].Split(':', '.', '#')[0]
            : "";

    // "effect.attack:1.coefficient" is the second hit of the combo.
    private static string Step(string text, string field) => string.Format(
        CultureInfo.InvariantCulture, text,
        int.Parse(field.Split(':')[1].Split('.', '#')[0], CultureInfo.InvariantCulture) + 1);

    private static List<string> Parts(List<BalanceChange> changes, Texts texts)
    {
        var parts = new List<string>();
        var mergeDamage = SameValues(changes, BalanceFields.DamageMin, BalanceFields.DamageMax);
        // The level 1 cooldown is only worth a line when it does not move the same way as the max level one,
        // or when the cooldown now grows with the level. A level is named unless both levels read the same.
        var cooldownMin = changes.FirstOrDefault(c => c.Field == BalanceFields.DiscCooldownMin);
        var cooldownMax = changes.FirstOrDefault(c => c.Field == BalanceFields.DiscCooldownMax);
        var sameCooldown = SameCooldown(cooldownMin, cooldownMax);
        var nowLonger = NowLonger(cooldownMin, cooldownMax);
        foreach (var change in changes)
        {
            if (change.Visibility == ChangeVisibility.Operator) continue;
            if (change.Field == BalanceFields.DiscCooldownMin &&
                (sameCooldown || (change.Direction == cooldownMax?.Direction && !nowLonger)))
            {
                continue;
            }

            if (change.Visibility == ChangeVisibility.Line)
            {
                parts.Add($"{texts.EffectAdjusted} {EffectName(change.Field, texts)}");
                continue;
            }

            if (mergeDamage && change.Field == BalanceFields.DamageMin) continue;
            var label = change.Field switch
            {
                BalanceFields.DamageMax when mergeDamage => texts.Damage,
                BalanceFields.DamageMin => $"{texts.Damage} (Lv 1)",
                BalanceFields.DamageMax => $"{texts.Damage} (Lv 10)",
                BalanceFields.HpMin => $"{texts.Hp} (Lv 1)",
                BalanceFields.HpMax => $"{texts.Hp} (Lv 10)",
                BalanceFields.AttackMin => $"{texts.Attack} (Lv 1)",
                BalanceFields.AttackMax => $"{texts.Attack} (Lv 10)",
                BalanceFields.DiscCooldownMin => $"{texts.Cooldown} (Lv 1)",
                BalanceFields.DiscCooldownMax when sameCooldown => texts.Cooldown,
                BalanceFields.DiscCooldownMax => $"{texts.Cooldown} (Lv 10)",
                _ when change.Field.EndsWith(".coefficient", StringComparison.Ordinal) => texts.Healing,
                _ => texts.EffectDuration,
            };
            parts.Add($"{label} {BalanceDiff.Format(change.Kind, change.Field, change.Before!.Value)} → " +
                      BalanceDiff.Format(change.Kind, change.Field, change.After!.Value));
        }

        return parts.Distinct().ToList();
    }

    private static string Seconds(BalanceChange change, double? value) =>
        BalanceDiff.Format(change.Kind, change.Field, value!.Value);

    private static bool SameCooldown(BalanceChange? min, BalanceChange? max) =>
        min is not null && max is not null &&
        Seconds(min, min.Before) == Seconds(max, max.Before) && Seconds(min, min.After) == Seconds(max, max.After);

    private static bool NowLonger(BalanceChange? min, BalanceChange? max) =>
        min is not null && max is not null &&
        Math.Floor(min.After!.Value) < Math.Floor(max.After!.Value) &&
        Math.Floor(min.Before!.Value) >= Math.Floor(max.Before!.Value);

    private static bool SameValues(List<BalanceChange> changes, string first, string second)
    {
        var a = changes.FirstOrDefault(c => c.Field == first);
        var b = changes.FirstOrDefault(c => c.Field == second);
        return a is not null && b is not null && a.Before == b.Before && a.After == b.After;
    }

    private static string EffectName(string field, Texts texts)
    {
        if (field == BalanceFields.Range) return texts.Range;
        if (field == BalanceFields.Speed) return texts.Speed;

        var key = field[BalanceFields.EffectPrefix.Length..];
        return key.Split(':', '.', '#')[0] switch
        {
            "heal" => texts.Healing,
            "blowOff" => texts.Knockback,
            "pullIn" => texts.Pull,
            "trap" => texts.Trap,
            _ => texts.StatusEffect,
        };
    }
}

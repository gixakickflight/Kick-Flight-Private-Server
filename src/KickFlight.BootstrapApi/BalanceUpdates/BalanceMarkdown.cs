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
        string Damage, string Hp, string Attack, string Healing, string EffectDuration, string TrapDuration,
        string Cooldown, string EffectAdjusted,
        string StatusEffect, string Knockback, string Pull, string Trap, string Range, string Speed, string Area,
        string CorrectionsTitle, string CorrectionsIntro);

    private static readonly Dictionary<string, Texts> Languages = new(StringComparer.Ordinal)
    {
        ["en"] = new(
            "Disc balance changes",
            "Here is what changed on the discs. Damage multipliers are per hit.",
            "Balance changes so far",
            "Balance changes so far, compared with our reference disc data. Damage multipliers are per hit.",
            "Buffs", "Nerfs", "Adjustments",
            "damage", "HP", "attack", "healing", "effect duration", "trap duration",
            "cooldown", "Effect adjusted:",
            "status effect", "knockback", "pull", "trap", "range", "speed", "area",
            "Damage value corrections",
            "These disc values differ from our reference disc data. The value after the arrow is the one in use. Damage multipliers are per hit."),
        ["es"] = new(
            "Cambios de equilibrio en los discos",
            "Esto es lo que cambió en los discos. Los multiplicadores de daño son por golpe.",
            "Cambios de equilibrio hasta ahora",
            "Cambios de equilibrio hasta ahora, comparados con nuestros datos de referencia de los discos. Los multiplicadores de daño son por golpe.",
            "Mejoras", "Reducciones", "Ajustes",
            "daño", "PV", "ataque", "curación", "duración del efecto", "duración de la trampa",
            "recarga", "Efecto ajustado:",
            "efecto de estado", "empuje", "atracción", "trampa", "alcance", "velocidad", "área",
            "Correcciones de valores de daño",
            "Estos valores de los discos difieren de nuestros datos de referencia. El valor después de la flecha es el que se usa. Los multiplicadores de daño son por golpe."),
        ["ja"] = new(
            "ディスクのバランス調整",
            "ディスクの変更内容をお知らせします。ダメージ倍率は1ヒットあたりの値です。",
            "これまでのバランス調整",
            "当方の参照用ディスクデータと比較した、これまでのバランス調整です。ダメージ倍率は1ヒットあたりの値です。",
            "強化", "弱体化", "調整",
            "ダメージ", "HP", "攻撃力", "回復量", "効果時間", "トラップの持続時間",
            "クールタイム", "効果を調整：",
            "状態効果", "ノックバック", "引き寄せ", "トラップ", "射程", "速度", "範囲",
            "ダメージ数値の訂正",
            "以下のディスクの数値は、当方の参照用データと異なります。矢印の後の値が実際に使われている値です。ダメージ倍率は1ヒットあたりの値です。"),
        ["zh"] = new(
            "唱片平衡性调整",
            "以下是本次唱片的改动内容。伤害倍率为每次命中的数值。",
            "至今为止的平衡性调整",
            "与我们的唱片参考数据相比，至今为止的平衡性调整。伤害倍率为每次命中的数值。",
            "增强", "削弱", "调整",
            "伤害", "HP", "攻击力", "治疗量", "效果持续时间", "陷阱持续时间",
            "冷却时间", "效果调整：",
            "状态效果", "击退", "牵引", "陷阱", "射程", "速度", "范围",
            "伤害数值更正",
            "以下唱片数值与我们的参考数据不同。箭头后的数值为实际使用的数值。伤害倍率为每次命中的数值。"),
        ["pt"] = new(
            "Mudanças de equilíbrio nos discos",
            "Veja o que mudou nos discos. Os multiplicadores de dano são por acerto.",
            "Mudanças de equilíbrio até agora",
            "Mudanças de equilíbrio até agora, em comparação com os nossos dados de referência dos discos. Os multiplicadores de dano são por acerto.",
            "Melhorias", "Reduções", "Ajustes",
            "dano", "PV", "ataque", "cura", "duração do efeito", "duração da armadilha",
            "recarga", "Efeito ajustado:",
            "efeito de status", "repulsão", "atração", "armadilha", "alcance", "velocidade", "área",
            "Correções de valores de dano",
            "Estes valores dos discos são diferentes dos nossos dados de referência. O valor depois da seta é o que está em uso. Os multiplicadores de dano são por acerto."),
    };

    public static IReadOnlyList<string> SupportedLanguages { get; } = ["en", "es", "ja", "zh", "pt"];

    public static BalancePost Render(
        IReadOnlyList<BalanceChange> changes, DiscCatalog catalog, string language,
        BalancePostKind kind = BalancePostKind.Update)
    {
        var texts = TextsFor(language);
        var initial = kind == BalancePostKind.Initial;
        var title = initial ? texts.InitialTitle : texts.Title;
        var markdown = new StringBuilder()
            .Append("# ").Append(title).Append("\n\n")
            .Append(initial ? texts.InitialIntro : texts.Intro).Append('\n');

        var discs = changes.GroupBy(change => change.DiscId)
            .Select(group => (
                Name: catalog.NameOf(group.Key),
                Group: BalanceDiff.GroupOf(group),
                Parts: Parts(group.ToList(), texts)))
            .Where(disc => disc.Parts.Count > 0)
            .OrderBy(disc => disc.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var (group, heading) in new[]
                 {
                     (ChangeGroup.Buff, texts.Buffs),
                     (ChangeGroup.Nerf, texts.Nerfs),
                     (ChangeGroup.Adjustment, texts.Adjustments),
                 })
        {
            var members = discs.Where(disc => disc.Group == group).ToList();
            if (members.Count == 0) continue;

            markdown.Append("\n## ").Append(heading).Append("\n\n");
            foreach (var disc in members)
            {
                markdown.Append("- {{ ").Append(disc.Name).Append(" }}: ")
                    .Append(string.Join("; ", disc.Parts)).Append('\n');
            }
        }

        return new BalancePost(language, title, markdown.ToString());
    }

    /// <summary>One neutral list of before → after values, without buff or nerf sections.</summary>
    public static BalancePost RenderCorrections(
        IReadOnlyList<BalanceChange> changes, DiscCatalog catalog, string language)
    {
        var texts = TextsFor(language);
        var markdown = new StringBuilder()
            .Append("# ").Append(texts.CorrectionsTitle).Append("\n\n")
            .Append(texts.CorrectionsIntro).Append("\n\n");
        foreach (var disc in changes.GroupBy(change => change.DiscId)
                     .Select(group => (Name: catalog.NameOf(group.Key), Parts: Parts(group.ToList(), texts)))
                     .Where(disc => disc.Parts.Count > 0)
                     .OrderBy(disc => disc.Name, StringComparer.OrdinalIgnoreCase))
        {
            markdown.Append("- {{ ").Append(disc.Name).Append(" }}: ")
                .Append(string.Join("; ", disc.Parts)).Append('\n');
        }

        return new BalancePost(language, texts.CorrectionsTitle, markdown.ToString());
    }

    private static Texts TextsFor(string language) => Languages.TryGetValue(language, out var texts)
        ? texts
        : throw new ArgumentException($"Unsupported language: {language}", nameof(language));

    private static List<string> Parts(List<BalanceChange> changes, Texts texts)
    {
        var parts = new List<string>();
        var mergeDamage = SameValues(changes, BalanceFields.DamageMin, BalanceFields.DamageMax);
        // The level 1 cooldown is only worth a line when it does not move the same way as the max level one.
        var cooldownMax = changes.FirstOrDefault(c => c.Field == BalanceFields.DiscCooldownMax);
        foreach (var change in changes)
        {
            if (change.Field == BalanceFields.SkillCooldown) continue;
            if (change.Field == BalanceFields.DiscCooldownMin && change.Direction == cooldownMax?.Direction) continue;
            if (!change.PublicSafe)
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
                BalanceFields.DiscCooldownMax => texts.Cooldown,
                _ when change.Field.EndsWith(".coefficient", StringComparison.Ordinal) => texts.Healing,
                _ when change.Field.StartsWith(BalanceFields.EffectPrefix + "trap", StringComparison.Ordinal) =>
                    texts.TrapDuration,
                _ => texts.EffectDuration,
            };
            parts.Add($"{label} {BalanceDiff.Format(change.Field, change.Before!.Value)} → " +
                      BalanceDiff.Format(change.Field, change.After!.Value));
        }

        return parts.Distinct().ToList();
    }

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
        if (field.EndsWith(".radius", StringComparison.Ordinal)) return texts.Area;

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

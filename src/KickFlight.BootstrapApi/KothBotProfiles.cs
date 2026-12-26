namespace KickFlight.BootstrapApi;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

/// <summary>
/// King of the Hill bot weights read by the native client library. 50 is neutral.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KothBotWeights(
    [property: JsonPropertyName("capture")] int Capture,
    [property: JsonPropertyName("defend")] int Defend,
    [property: JsonPropertyName("block")] int Block,
    [property: JsonPropertyName("fight")] int Fight,
    [property: JsonPropertyName("decisionIntervalMs")] int DecisionIntervalMs);

/// <summary>A kicker's KotH tuning: its own KickerAiParameter row values plus the client weights.</summary>
public sealed record KothBotPolicy(AiRolePolicy Native, KothBotWeights Weights);

/// <summary>
/// The "KingOfTheHill" bot profiles (battle rules 9 and 10), stored in a separate <c>koth_bot_profiles.json</c>
/// file so <c>bot_ai_profiles.json</c> stays 100% compatible with rollbacks to older server builds.
/// When absent, the gap is filled from the configuration's FlagFlight entries (or legacy embedded KotH entries).
/// </summary>
public static class KothBotProfiles
{
    public const string ConfigFileName = "koth_bot_profiles.json";
    public const string ConfigPathEnvVar = "KF_KOTH_BOT_PROFILES_PATH";
    public const string ModeName = "KingOfTheHill";
    public const string TranslationKeyPrefix = "koth.bot.";
    public const int ModeIndex = 3;
    public const int WeightMax = 100;
    public const int MinIntervalMs = 500;
    public const int MaxIntervalMs = 8000;
    public const int IntervalStepMs = 500;

    /// <summary>KickerAiParameter ids 72..85: above the 15..71 role ids, below the gym rows at 100.</summary>
    public static int ParameterId(int kickerId) => 71 + kickerId;

    /// <summary>Starting weights by the kicker's panel role; mirrors the seed in config/bot_ai_profiles.json.</summary>
    public static KothBotWeights DefaultWeights(int kickerId) => kickerId switch
    {
        1 or 8 or 9 => new(60, 45, 45, 40, 1500),   // carriers
        3 or 11 or 12 => new(50, 65, 60, 50, 1500), // anchor tanks
        4 or 6 or 13 => new(45, 45, 50, 65, 1500),  // hunters
        2 => new(50, 60, 45, 40, 1500),             // healer
        5 => new(45, 60, 65, 45, 1500),             // traps
        7 => new(60, 50, 45, 45, 1500),             // speed support
        10 => new(45, 45, 65, 55, 1500),            // disruptor
        14 => new(45, 50, 50, 60, 1500),            // damage support
        _ => new(50, 50, 50, 50, 1500)
    };

    /// <summary>Bits 0-6 capture, 7-13 defend, 14-20 block, 21-27 fight, 28-31 (interval / 500) - 1.</summary>
    public static uint Pack(KothBotWeights w) =>
        (uint)w.Capture
        | ((uint)w.Defend << 7)
        | ((uint)w.Block << 14)
        | ((uint)w.Fight << 21)
        | ((uint)(w.DecisionIntervalMs / IntervalStepMs - 1) << 28);

    public static IEnumerable<(string Key, string Text)> TranslationRows(BotAiProfileSnapshot snapshot) =>
        snapshot.Koth.OrderBy(k => k.Key).Select(k => (
            TranslationKeyPrefix + k.Key.ToString(CultureInfo.InvariantCulture),
            Pack(k.Value.Weights).ToString(CultureInfo.InvariantCulture)));

    /// <summary>Default KotH tuning for a configuration that has none: its FlagFlight values, unchanged.</summary>
    public static IEnumerable<KothBotPolicy> FromFlag(IEnumerable<AiRolePolicy> policies) =>
        policies.Where(p => p.ModeIndex == 1 && p.KickerId is >= 1 and <= 14)
            .Select(p => new KothBotPolicy(
                p with { ModeIndex = ModeIndex, ParameterId = ParameterId(p.KickerId) },
                DefaultWeights(p.KickerId)));
}

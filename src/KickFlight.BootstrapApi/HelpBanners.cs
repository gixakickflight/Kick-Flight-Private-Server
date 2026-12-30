using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KickFlight.BootstrapApi;

// The rule help pages are pictures that already carry their text (scripts/build-help-banners.py). The client draws
// its own title and body over the picture, so a client that has the picture must get those strings empty. There is
// one picture set per language below, Android only; every other client keeps the texts.
internal static class HelpBanners
{
    private static readonly string[] Languages = ["en", "es", "ja", "pt", "zh"];

    private static readonly Regex PageTextKey = new(
        @"^(battleRuleDescription\.(scramble[1-4]|flagBattle[1-5]|ballShoot[1-6])(Title)?|koth\.rule[1-3](Title)?)$",
        RegexOptions.Compiled);

    // Both headers come with every API request of the client (x-app-language is its in-game language).
    public static bool Applies(HttpRequest request) =>
        !DemoSessionApi.IsIosClient(request) &&
        Languages.Contains(request.Headers["x-app-language"].ToString(), StringComparer.Ordinal);

    public static string BlankPageTexts(string translationJson)
    {
        var rows = JsonNode.Parse(translationJson)!.AsArray();
        foreach (var row in rows)
        {
            if (row?["key"]?.GetValue<string>() is { } key && PageTextKey.IsMatch(key)) row["text"] = "";
        }
        return rows.ToJsonString();
    }
}

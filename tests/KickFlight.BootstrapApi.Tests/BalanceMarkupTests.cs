using System.Diagnostics;
using System.Text.RegularExpressions;
using KickFlight.BootstrapApi.BalanceUpdates;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

public sealed class BalanceMarkupTests
{
    private static readonly NameCatalog Catalog = new(
    [
        new CatalogEntity(EntityKind.Disc, 1, new Dictionary<string, string> { ["en"] = "Fairy Lizard", ["ja"] = "妖精トカゲ" }),
        new CatalogEntity(EntityKind.Kicker, 1, new Dictionary<string, string> { ["en"] = "<b>\"Evil\" & co</b>" }),
    ]);

    private static BalanceMarkup Markup(string language = "en") => new(Catalog, language, _ => "/updates/assets/disc_1.png");

    private static readonly Regex Tag = new(@"<[^>]*>");
    private static readonly Regex AllowedTag = new(
        "^</?(p|br|strong|em|u|del|code|ul|ol|li|h3|h4|h5|blockquote|span|b)>$|^</div>$" +
        "|^<h[345] class=\"sec (buff|nerf|adjust)\">$|^<ul class=\"(cards( (buff|nerf|adjust))?|rows)\">$" +
        "|^<li class=\"item (disc|kicker)\">$|^<div class=\"head\">$|^<strong class=\"name\">$|^<span class=\"(art|kv|label|tail)\">$" +
        "|^<ol start=\"\\d+\">$|^<a href=\"https://[^\"<>]*\" rel=\"noopener noreferrer\">$|^</a>$" +
        "|^<span class=\"(chip|chg|old|arr)\">$|^<b class=\"new\">$|^<img class=\"(disc|kicker)\" src=\"/updates/assets/disc_1\\.png\" alt=\"\">$",
        RegexOptions.IgnoreCase);

    private static void AssertOnlyKnownTags(string html) =>
        Assert.All(Tag.Matches(html).Select(match => match.Value), tag => Assert.Matches(AllowedTag, tag));

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("**<svg/onload=alert(1)>**")]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](JaVaScRiPt:alert(1))")]
    [InlineData("[x](data:text/html;base64,PHNjcmlwdD4=)")]
    [InlineData("[x](http://example.com)")]
    [InlineData("[x](https://user:pass@example.com)")]
    [InlineData("[<script>](https://example.com)")]
    [InlineData("[x](https://example.com/\"onmouseover=\"alert(1))")]
    [InlineData("https://example.com/\"><script>alert(1)</script>")]
    [InlineData("<https://example.com/\"onclick=\"x>")]
    [InlineData("![x](https://example.com/a.png)")]
    [InlineData("{{ <script>alert(1)</script> }}")]
    [InlineData("{{ <b>\"Evil\" & co</b> }}")]
    [InlineData("`<script>` \\<script> # <x> \n> <iframe>\n- <object>\n  1. <embed>")]
    [InlineData("a<script> → <script>b")]
    public void Hostile_text_produces_only_known_tags(string text)
    {
        AssertOnlyKnownTags(Markup().Render(text));
        AssertOnlyKnownTags(Markup().Inline(text, links: false));
        Assert.DoesNotContain("<script", Markup().Render(text), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Random_mixes_of_delimiters_always_nest_properly()
    {
        string[] pieces = ["*", "**", "***", "_", "__", "~~", "`", "[", "](", ")", "{{", "}}", "https://a.b", " ", "a", "\n", "- ", "> ", "# ", "→", "<", "\"", "1."];
        var random = new Random(7);
        for (var round = 0; round < 3000; round++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 40)).Select(_ => pieces[random.Next(pieces.Length)]));
            var html = Markup().Render(text);
            AssertOnlyKnownTags(html);
            var open = new Stack<string>();
            foreach (var tag in Tag.Matches(html).Select(match => match.Value))
            {
                var name = tag.Trim('<', '/', '>').Split(' ')[0];
                if (name is "br" or "img") continue;
                if (tag.StartsWith("</", StringComparison.Ordinal))
                {
                    Assert.True(open.Count > 0 && open.Pop() == name, $"{text} => {html}");
                }
                else
                {
                    open.Push(name);
                }
            }

            Assert.True(open.Count == 0, $"{text} => {html}");
        }
    }

    [Theory]
    [InlineData("**a** *b* _c_ __d__ ~~e~~ `*f*`",
        "<p><strong>a</strong> <em>b</em> <em>c</em> <u>d</u> <del>e</del> <code>*f*</code></p>")]
    [InlineData("***both*** and **太字**です", "<p><strong><em>both</em></strong> and <strong>太字</strong>です</p>")]
    [InlineData("snake_case_name 2 * 3 * 4 **open", "<p>snake_case_name 2 * 3 * 4 **open</p>")]
    [InlineData("one\ntwo\n\nthree", "<p>one<br>two</p><p>three</p>")]
    [InlineData("# A\n## B\n### C\n#### D", "<h3>A</h3><h4>B</h4><h5>C</h5><p>#### D</p>")]
    [InlineData("- a\n  - b\n    1. c\n- d", "<ul><li>a<ul><li>b<ol><li>c</li></ol></li></ul></li><li>d</li></ul>")]
    [InlineData("3. a\n4. b\n\ntext", "<ol start=\"3\"><li>a</li><li>b</li></ol><p>text</p>")]
    [InlineData("- a\n  more", "<ul><li>a<br>more</li></ul>")]
    [InlineData("> q\n> - r\nafter", "<blockquote><p>q</p><ul><li>r</li></ul></blockquote><p>after</p>")]
    [InlineData(">>> q\nstill", "<blockquote><p>q<br>still</p></blockquote>")]
    [InlineData("[here](https://example.com/a_(b)) https://example.com/x.",
        "<p><a href=\"https://example.com/a_(b)\" rel=\"noopener noreferrer\">here</a> " +
        "<a href=\"https://example.com/x\" rel=\"noopener noreferrer\">https://example.com/x</a>.</p>")]
    [InlineData("damage x1.2 → x1.5; cooldown 10s → 8s.",
        "<p>damage <span class=\"chg\"><span class=\"old\">x1.2</span> <span class=\"arr\">&#8594;</span> <b class=\"new\">x1.5</b></span>; " +
        "cooldown <span class=\"chg\"><span class=\"old\">10s</span> <span class=\"arr\">&#8594;</span> <b class=\"new\">8s</b></span>.</p>")]
    public void Discord_formatting_renders(string text, string expected) =>
        Assert.Equal(expected.Replace("&#8594;", "→"), Markup().Render(text));

    [Fact]
    public void Names_become_chips_in_the_page_language_and_unknown_ones_stay_plain()
    {
        Assert.Equal(
            "<p><span class=\"chip\"><img class=\"disc\" src=\"/updates/assets/disc_1.png\" alt=\"\"><span>妖精トカゲ</span></span></p>",
            Markup("ja").Render("{{ fairy  lizard }}"));
        Assert.Contains("<span>Fairy Lizard</span>", Markup("es").Render("{{妖精トカゲ}}"));
        Assert.Equal("<p>Nobody</p>", Markup().Render("{{ Nobody }}"));
        Assert.Equal("<p><span class=\"chip\"><span>Fairy Lizard</span></span></p>",
            new BalanceMarkup(Catalog, "en", _ => null).Render("{{Fairy Lizard}}"));
    }

    [Fact]
    public void Bullets_that_start_with_a_name_become_cards_with_one_row_per_change()
    {
        const string card = "<li class=\"item disc\"><div class=\"head\"><span class=\"art\"><img class=\"disc\" " +
                            "src=\"/updates/assets/disc_1.png\" alt=\"\"></span><strong class=\"name\">Fairy Lizard</strong></div>";
        static string Row(string label, string old, string @new) =>
            $"<li><span class=\"kv\"><span class=\"label\">{label}</span> <span class=\"chg\"><span class=\"old\">{old}</span> " +
            $"<span class=\"arr\">→</span> <b class=\"new\">{@new}</b></span></span></li>";

        Assert.Equal(
            "<h5 class=\"sec buff\">Buffs</h5><ul class=\"cards buff\">" + card + "<ul class=\"rows\">" +
            Row("damage", "x1", "x2") + Row("cooldown", "10s", "8s") + "<li>Effect adjusted: range</li></ul></li></ul>",
            Markup().Render("### Buffs\n\n- {{ Fairy Lizard }}: damage x1 → x2; cooldown 10s → 8s; Effect adjusted: range"));
        Assert.Equal(
            "<ul class=\"cards\">" + card + "<ul class=\"rows\">" + Row("HP", "1", "2") + "<li>feels better</li></ul></li></ul>",
            Markup().Render("- **{{ Fairy Lizard }}**\n  - HP: 1 → 2\n  - feels better"));
        // Prose with a semicolon stays one row, and a name in a sentence stays a chip.
        Assert.Contains("<li>faster; and it shows</li>", Markup().Render("- {{ Fairy Lizard }} - faster; and it shows"));
        Assert.DoesNotContain("cards", Markup().Render("- Now {{ Fairy Lizard }} is better\n\nAlso {{ Fairy Lizard }}."));
        Assert.DoesNotContain("cards", Markup().Render("- {{ Nobody }}: 1 → 2"));
        Assert.DoesNotContain("sec ", Markup().Render("### Other things"));
        foreach (var heading in new[] { "Mejoras", "強化", "增强", "Melhorias" })
        {
            Assert.Contains("class=\"sec buff\"", Markup().Render("### " + heading));
        }
    }

    [Theory]
    [InlineData("- {{Fairy Lizard}}: 1 → 2; ")]
    [InlineData("- {{Fairy Lizard}}\n  - a: 1 → 2\n")]
    [InlineData("- {{Fairy Lizard}}:")]
    [InlineData("### Buffs\n")]
    [InlineData("*")]
    [InlineData("**a ")]
    [InlineData("a** ")]
    [InlineData("_a ")]
    [InlineData("~~a")]
    [InlineData("**a*")]
    [InlineData("`")]
    [InlineData("``")]
    [InlineData("[")]
    [InlineData("[a](")]
    [InlineData("[a](https://((((")]
    [InlineData("<https://")]
    [InlineData("https://")]
    [InlineData("https://a@")]
    [InlineData("https://.")]
    [InlineData("{")]
    [InlineData("{{")]
    [InlineData("{{a")]
    [InlineData("{{a}}")]
    [InlineData("→")]
    [InlineData("1→")]
    [InlineData("1 ")]
    [InlineData("> ")]
    [InlineData("- ")]
    [InlineData("- a\n ")]
    [InlineData("          - a\n")]
    [InlineData("# ")]
    [InlineData("\\")]
    public void Hostile_input_renders_quickly(string unit)
    {
        var text = string.Concat(Enumerable.Repeat(unit, BalanceUpdatesService.MaxBodyLength / unit.Length));
        var indented = string.Concat(Enumerable.Range(0, 2000).Select(depth => new string(' ', depth % 30) + "- x\n"));
        var watch = Stopwatch.StartNew();
        var html = Markup().Render(text) + Markup().Render(indented);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{unit}: {watch.Elapsed}");
        Assert.True(html.Length < 40 * (text.Length + indented.Length));
    }
}

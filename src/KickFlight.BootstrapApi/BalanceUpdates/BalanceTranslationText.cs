using System.Text;
using System.Text.RegularExpressions;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>
/// What a translator must not touch is swapped for markers before the text is sent, and the answer is checked
/// block by block: every marker exactly once in the block it came from, and the same blocks in the same order.
/// </summary>
public static partial class BalanceTranslationText
{
    // A number with its sign and unit; "a → b" chains are one marker, so the direction cannot be swapped.
    private const string Number = @"[+\-−±×]?(?:(?<![A-Za-z])x)?\d+(?:[.,]\d+)*(?:[ \u00a0]?[%％]|(?:ms|sec|s|m|x|×|°)(?![A-Za-z]))?";
    private const string Arrow = @"(?:→|⇒|->|=>)";

    // Fenced code, existing marker characters, {{ names }}, inline code, link targets, bare links, numbers, arrows.
    // The "1." of an ordered list is structure, not a number.
    [GeneratedRegex(
        @"(?m)^[ \t]*(?<fence>```|~~~)[^\n]*\n(?:[\s\S]*?\n)??[ \t]*\k<fence>[ \t]*$" +
        @"|[⟦⟧]" +
        @"|\{\{[^{}\n]*\}\}" +
        @"|(?<tick>`+)[^\n]*?\k<tick>" +
        @"|(?<=\]\()[^)\n]+(?=\))" +
        @"|(?:https?://|www\.)[^\s<>()\[\]{}""'`。、，）]*[^\s<>()\[\]{}""'`。、，）.,;:!?]" +
        @"|(?!(?<=^[ \t>]*)\d+[.)][ \t])(?:" + Number + @"(?:[ \t]*(?:" + Arrow + @"|~|〜|–)[ \t]*" + Number + ")*)" +
        "|" + Arrow)]
    private static partial Regex Protected();

    [GeneratedRegex(@"⟦(\d+)⟧")]
    private static partial Regex Marker();

    [GeneratedRegex(@"^(#{1,6})(?:\s|$)")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^([ \t]*)([-*+]|\d+[.)])(?:[ \t]|$)")]
    private static partial Regex ListItem();

    private sealed record Block(string Kind, string Text);

    public static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Replaces the protected parts with markers numbered after those already in <paramref name="values"/>.</summary>
    public static string Protect(string text, List<string> values) => Protected().Replace(Normalize(text), match =>
    {
        values.Add(match.Value);
        return $"⟦{values.Count - 1}⟧";
    });

    public static string Restore(string text, IReadOnlyList<string> values) => Marker().Replace(text, match =>
        int.TryParse(match.Groups[1].Value, out var index) && index < values.Count ? values[index] : match.Value);

    /// <summary>Null when the answer is usable, otherwise a machine code.</summary>
    public static string? Check(string source, string translated)
    {
        var answer = Normalize(translated);
        // Everything of these shapes was taken out, so any that shows up was made up by the model.
        if (answer.Contains("{{", StringComparison.Ordinal) || answer.Contains("}}", StringComparison.Ordinal) ||
            answer.Contains("://", StringComparison.Ordinal))
        {
            return "placeholder_mismatch";
        }

        var rest = Marker().Replace(answer, "");
        if (rest.Contains('⟦') || rest.Contains('⟧') || !Markers(source).SequenceEqual(Markers(answer)))
        {
            return "placeholder_mismatch";
        }

        var expected = Blocks(source);
        var actual = Blocks(answer);
        if (!expected.Select(b => b.Kind).SequenceEqual(actual.Select(b => b.Kind))) return "structure_mismatch";
        return expected.Zip(actual).All(pair => Markers(pair.First.Text).SequenceEqual(Markers(pair.Second.Text)))
            ? null
            : "placeholder_mismatch";
    }

    /// <summary>Pieces of at most about <paramref name="size"/> characters, cut only before a block.</summary>
    public static IReadOnlyList<string> Split(string text, int size)
    {
        var pieces = new List<string>();
        var piece = new StringBuilder();
        var chunk = new StringBuilder();
        var blank = false;

        void EndPiece()
        {
            if (chunk.Length > 0 && chunk.Length + piece.Length > size)
            {
                pieces.Add(chunk.ToString());
                chunk.Clear();
            }

            chunk.Append(piece);
            piece.Clear();
        }

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var empty = string.IsNullOrWhiteSpace(line);
            var item = ListItem().Match(line);
            if (!empty && piece.Length > 0 && (blank || Heading().IsMatch(line) || (item.Success && item.Groups[1].Length == 0)))
            {
                EndPiece();
            }

            blank = empty;
            piece.Append(line);
            if (i < lines.Length - 1) piece.Append('\n');
        }

        EndPiece();
        if (chunk.Length > 0) pieces.Add(chunk.ToString());
        return pieces;
    }

    private static IEnumerable<string> Markers(string text) =>
        Marker().Matches(text).Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal);

    private static List<Block> Blocks(string text)
    {
        var blocks = new List<Block>();
        var open = false;
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                open = false;
                continue;
            }

            var heading = Heading().Match(trimmed);
            var item = ListItem().Match(line);
            var kind = heading.Success ? "h" + heading.Groups[1].Length
                : item.Success ? (char.IsDigit(item.Groups[2].Value[0]) ? "ol" : "ul") + (item.Groups[1].Length + 1) / 2
                : trimmed[0] == '|' ? "row"
                : trimmed[0] == '>' ? "quote"
                : null;

            // A plain line right after a paragraph or list item is its continuation.
            if (kind is null && open)
            {
                blocks[^1] = blocks[^1] with { Text = blocks[^1].Text + "\n" + line };
                continue;
            }

            blocks.Add(new Block(kind ?? "p", line));
            open = !heading.Success && kind != "row";
        }

        return blocks;
    }
}

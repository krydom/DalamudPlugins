using System.Text;
using System.Text.RegularExpressions;

namespace AutoCarrot.Core;

// The structured log callback is primary. This parses the game's own localized
// WideText template when the same skill is delivered only as an on-screen toast.
internal sealed class TreasureSightText(string activeTemplate, string emptyTemplate)
{
    private readonly Regex? active = Pattern(activeTemplate, true);
    private readonly Regex? empty = Pattern(emptyTemplate, false);
    public TreasureCount? Parse(string text)
    {
        text = text.Trim();
        if (empty?.IsMatch(text) == true) return new(0, 0);
        var match = active?.Match(text);
        if (match is not { Success: true } || !int.TryParse(match.Groups["n1"].Value, out var silver) ||
            !int.TryParse(match.Groups["n2"].Value, out var bronze)) return null;
        var result = new TreasureCount(silver, bronze);
        return result.Valid ? result : null;
    }
    private static Regex? Pattern(string raw, bool counts)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = new StringBuilder("^"); var seen = new HashSet<string>();
        foreach (Match piece in Regex.Matches(raw.Trim(), @"<[^>]*>|[^<]+"))
        {
            var part = piece.Value;
            if (!part.StartsWith('<')) { text.Append(Regex.Escape(part)); continue; }
            var number = Regex.Match(part, @"^<num\((?:lnum)?([12])\)>$");
            if (number.Success)
            {
                var name = "n" + number.Groups[1].Value;
                if (!seen.Add(name)) return null;
                text.Append("(?<").Append(name).Append(@">\d+)");
            }
        }
        if (counts && seen.Count != 2 || !counts && seen.Count != 0) return null;
        text.Append('$');
        return new(text.ToString(), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(25));
    }
}

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WhiteboardPro.Core.Board;

/// <summary>Hangman for split view (hangman.tsx). The teacher's app holds the answer; only the masked state is shared.</summary>
public sealed record HmPublic(string Pattern, IReadOnlyList<string> Wrong, IReadOnlyList<string> Guessed, int Misses, int Deaths, bool Done)
{
    public JsonObject ToJson() => new()
    {
        ["pattern"] = Pattern,
        ["wrong"] = new JsonArray(Wrong.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
        ["guessed"] = new JsonArray(Guessed.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
        ["misses"] = Misses,
        ["deaths"] = Deaths,
        ["done"] = Done,
    };

    public static HmPublic? From(JsonNode? n)
    {
        if (n is not JsonObject o || o["pattern"] is not JsonValue) return null;
        static List<string> Strs(JsonNode? a) => a is JsonArray arr ? arr.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() : [];
        return new HmPublic(o["pattern"]!.GetValue<string>(), Strs(o["wrong"]), Strs(o["guessed"]),
            (int)(o["misses"]?.GetValue<double>() ?? 0), (int)(o["deaths"]?.GetValue<double>() ?? 0), o["done"]?.GetValue<bool>() ?? false);
    }
}

public static partial class Hangman
{
    public const int Parts = 10;
    public static readonly string[] KeyboardRows = ["QWERTYUIOP", "ASDFGHJKL", "ZXCVBNM"];

    private static bool IsLetter(char c) => c is >= 'A' and <= 'Z';

    public static string Mask(string word, IReadOnlyCollection<string> guessed, bool reveal = false) =>
        string.Concat(word.Select(ch => IsLetter(ch) ? (reveal || guessed.Contains(ch.ToString()) ? ch : '_') : ch));

    public static HmPublic NewGame(string word) => new(Mask(word, []), [], [], 0, 0, false);

    /// <summary>The answer as typed, cleaned like the website: A–Z, apostrophes, hyphens and single spaces, at most 40; null if it has no letters.</summary>
    public static string? CleanWord(string raw)
    {
        var w = NotAllowed().Replace(raw.ToUpperInvariant(), "");
        w = Spaces().Replace(w, " ").Trim();
        if (w.Length > 40) w = w[..40];
        return w.Any(IsLetter) ? w : null;
    }

    /// <summary>Applies a letter. A fully drawn person starts a fresh one: the game never ends on a death.</summary>
    public static HmPublic Guess(string word, HmPublic s, string letter)
    {
        var l = letter.ToUpperInvariant();
        if (s.Done || l.Length != 1 || !IsLetter(l[0]) || s.Guessed.Contains(l) || s.Wrong.Contains(l)) return s;
        if (word.Contains(l[0]))
        {
            var guessed = s.Guessed.Append(l).ToList();
            var pattern = Mask(word, guessed);
            return s with { Guessed = guessed, Pattern = pattern, Done = !pattern.Contains('_') };
        }
        int misses = s.Misses + 1, deaths = s.Deaths;
        if (misses >= Parts) { deaths++; misses = 0; }
        return s with { Wrong = s.Wrong.Append(l).ToList(), Misses = misses, Deaths = deaths };
    }

    public static HmPublic Reveal(string word, HmPublic s) => s with { Pattern = Mask(word, s.Guessed, reveal: true), Done = true };

    [GeneratedRegex("[^A-Z' -]")] private static partial Regex NotAllowed();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}

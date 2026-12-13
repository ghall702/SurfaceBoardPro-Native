using System.Text.RegularExpressions;

namespace WhiteboardPro.Core.Api;

/// <summary>The <c>ghwb_</c> whiteboard device key: format checks and redaction for logs.</summary>
public static partial class DeviceKey
{
    public const string Prefix = "ghwb_";

    /// <summary>Same rule as the Tauri app: "ghwb_" + at least 20 URL-safe characters (the website issues 43).</summary>
    public static bool LooksValid(string? key)
    {
        if (string.IsNullOrEmpty(key) || !key.StartsWith(Prefix, StringComparison.Ordinal) || key.Length < 25) return false;
        foreach (var c in key.AsSpan(Prefix.Length))
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-')) return false;
        return true;
    }

    /// <summary>Tidies a pasted key (spaces, line breaks, a "Bearer " prefix copied by mistake).</summary>
    public static string Normalize(string? pasted)
    {
        var k = (pasted ?? "").Trim();
        if (k.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) k = k[7..].Trim();
        return string.Concat(k.Where(c => !char.IsWhiteSpace(c)));
    }

    [GeneratedRegex(@"ghwb_[A-Za-z0-9_\-]+")]
    private static partial Regex KeyPattern();

    /// <summary>Replaces anything that looks like a device key. Every log line goes through this.</summary>
    public static string Redact(string? text) => string.IsNullOrEmpty(text) ? text ?? "" : KeyPattern().Replace(text, "ghwb_[redacted]");
}

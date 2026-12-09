// Small text helpers the KiteOS Python took from its standard library.
using System.Text.RegularExpressions;

namespace KitePhone.Agent;

internal static partial class Text
{
    [GeneratedRegex(@"[^\w@%+=:,./-]", RegexOptions.ECMAScript)]
    private static partial Regex Unsafe();

    /// <summary>Python's shlex.quote: a value made safe as one word for the phone's shell (adb shell).</summary>
    public static string ShellQuote(string? s)
    {
        if (string.IsNullOrEmpty(s))
            return "''";
        if (!Unsafe().IsMatch(s))
            return s;
        return "'" + s.Replace("'", "'\"'\"'") + "'";
    }

    [GeneratedRegex(@"[\x00-\x1f\x7f]")]
    private static partial Regex Control();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    /// <summary>KiteOS registry.clean_text: no control characters or newlines, no leading/trailing space, short.</summary>
    public static string CleanText(string? text, int limit = 80)
    {
        var t = Control().Replace(text ?? "", " ");
        t = Space().Replace(t, " ").Trim();
        return t.Length > limit ? t[..limit] : t;
    }

    /// <summary>Python's str.rsplit(sep, maxsplit).</summary>
    public static List<string> RSplit(string s, string sep, int maxSplit)
    {
        var parts = new List<string>();
        var end = s.Length;
        while (maxSplit-- > 0)
        {
            var i = s[..end].LastIndexOf(sep, StringComparison.Ordinal);
            if (i < 0)
                break;
            parts.Insert(0, s[(i + sep.Length)..end]);
            end = i;
        }
        parts.Insert(0, s[..end]);
        return parts;
    }

    /// <summary>ASCII digits only, at least one (Python's isdigit for what phones print).</summary>
    public static bool IsDigits(string s) => s.Length > 0 && s.All(c => c is >= '0' and <= '9');

    public static string Utf8(byte[] data) => Encoding.UTF8.GetString(data);

    public static string Sha1Hex(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(text)));
}

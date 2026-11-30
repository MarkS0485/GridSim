using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GridSim.Core.Presentation.Workbench;

/// <summary>
/// Shared, culture-free text helpers of the workbench (R4-10): the canonical number form, the SHA-256 of a text, and
/// the display rounding of a cell. Presentation only; nothing here touches a computed number.
/// </summary>
public static class WorkbenchText
{
    /// <summary>The canonical text of a double: the round-trip ("R") form in the invariant culture, a negative zero as 0,
    /// and NaN and the infinities by name. The same number always gives the same text, on every machine.</summary>
    public static string Canon(double v)
    {
        if (double.IsNaN(v)) return "NaN";
        if (double.IsPositiveInfinity(v)) return "Infinity";
        if (double.IsNegativeInfinity(v)) return "-Infinity";
        if (v == 0) return "0";
        return v.ToString("R", CultureInfo.InvariantCulture);
    }

    private const char Backslash = (char)92;

    /// <summary>A free text (an id, a label, a note) as one field of a tab- and line-separated canonical form: a backslash, a tab,
    /// a line feed and a carriage return are each written as a backslash followed by a backslash, 't', 'n' or 'r', so the field
    /// boundaries are unambiguous and two different contents never share a canonical text (final-015 #402). A text without
    /// those characters is written as it is.</summary>
    public static string Field(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        bool plain = true;
        foreach (char c in text)
            if (c == Backslash || c == '\t' || c == '\n' || c == '\r') { plain = false; break; }
        if (plain) return text;
        var sb = new StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            if (c == Backslash) sb.Append(Backslash).Append(Backslash);
            else if (c == '\t') sb.Append(Backslash).Append('t');
            else if (c == '\n') sb.Append(Backslash).Append('n');
            else if (c == '\r') sb.Append(Backslash).Append('r');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>The canonical text of an int.</summary>
    public static string Canon(int v) => v.ToString(CultureInfo.InvariantCulture);

    /// <summary>Lower-case hexadecimal SHA-256 of the UTF-8 bytes of <paramref name="text"/>.</summary>
    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Lower-case hexadecimal SHA-256 of <paramref name="bytes"/>.</summary>
    public static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>The visible text of an absent value: a dash, never zero.</summary>
    public const string Gap = "-";

    /// <summary>A number for display with <paramref name="decimals"/> decimals (invariant); a non-finite value is a gap.</summary>
    public static string Show(double v, int decimals)
    {
        if (!double.IsFinite(v)) return Gap;
        if (v == 0) v = 0;   // no "-0.000"
        string s = v.ToString("F" + Math.Clamp(decimals, 0, 15).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return s.StartsWith("-0", StringComparison.Ordinal) && IsAllZero(s) ? s[1..] : s;
    }

    private static bool IsAllZero(string s)
    {
        foreach (char c in s) if (c is >= '1' and <= '9') return false;
        return true;
    }
}

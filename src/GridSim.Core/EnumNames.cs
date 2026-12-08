namespace GridSim.Core;

/// <summary>
/// Strict enum parsing for text that names a member. <see cref="Enum.TryParse{TEnum}(string?, bool, out TEnum)"/> also
/// accepts the underlying number ("7", "-1") and a comma list, which it ORs together ("Delta, WyeGrounded" is
/// WyeGrounded; "Sse128,Avx256" is Avx512), so a value that is not a name can silently become another member. Here
/// only one defined member name is accepted, with surrounding white space ignored as Enum.TryParse ignores it.
/// </summary>
public static class EnumNames
{
    /// <summary>True when <paramref name="text"/> (trimmed) is exactly the name of a member of
    /// <typeparamref name="TEnum"/>, in any letter case when <paramref name="ignoreCase"/> is set; that member is
    /// returned. A number, a comma list, an empty or null text is false.</summary>
    public static bool TryParse<TEnum>(string? text, bool ignoreCase, out TEnum value) where TEnum : struct, Enum
    {
        value = default;
        if (text is null) return false;
        string t = text.Trim();
        StringComparison cmp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (string name in Enum.GetNames<TEnum>())
        {
            if (string.Equals(name, t, cmp))
            {
                value = Enum.Parse<TEnum>(name);
                return true;
            }
        }
        return false;
    }
}

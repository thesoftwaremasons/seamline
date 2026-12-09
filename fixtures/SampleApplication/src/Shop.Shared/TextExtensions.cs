using System.Text.RegularExpressions;

namespace Shop.Shared;

public static partial class TextExtensions
{
    public static string CollapseWhitespace(this string value) => Whitespace().Replace(value.Trim(), " ");

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

using System.Text.RegularExpressions;

namespace Lojinha.Api.Controllers;

internal static class ImageUrlValidator
{
    /// <summary>Aceita vazio, https:// ou caminho do próprio site iniciado por uma única /.</summary>
    public static bool IsAllowed(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var url = value.Trim();
        if (Regex.IsMatch(url, @"[\s\\]"))
        {
            return false;
        }

        return url.StartsWith('/')
            ? !url.StartsWith("//", StringComparison.Ordinal)
            : url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(url, UriKind.Absolute, out _);
    }
}

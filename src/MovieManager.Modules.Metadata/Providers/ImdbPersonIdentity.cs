using System.Text.RegularExpressions;

namespace MovieManager.Modules.Metadata.Providers;

internal static class ImdbPersonIdentity
{
    // Accept an explicit person ID or an IMDb person URL, never a title/media ID.
    internal static string? Parse(string? input)
    {
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (Regex.IsMatch(value, @"^nm[0-9]+$", RegexOptions.IgnoreCase)) return value.ToLowerInvariant();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && uri.Scheme != "http") ||
            !(uri.Host.Equals("imdb.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.Equals("www.imdb.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.Equals("m.imdb.com", StringComparison.OrdinalIgnoreCase))) return null;
        var match = Regex.Match(uri.AbsolutePath, @"^/name/(nm[0-9]+)(?:/|$)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }
}

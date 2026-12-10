using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace MovieManager.Modules.Metadata.Providers;

public static class ImdbPersonPhotoProvider
{
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<string?> GetPhotoAsync(string imdbPersonId, ImdbNextDataBrowser browser,
        CancellationToken cancellationToken, bool forceRefresh = false)
    {
        if (!Regex.IsMatch(imdbPersonId ?? "", @"^nm\d+$", RegexOptions.IgnoreCase)) return null;
        cancellationToken.ThrowIfCancellationRequested();
        if (forceRefresh) Cache.TryRemove(imdbPersonId, out _);
        else if (Cache.TryGetValue(imdbPersonId, out var cached)) return cached;
        var url = await browser.LoadPersonImageFromMetadataAsync(imdbPersonId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(url)) Cache[imdbPersonId] = url;
        return url;
    }
}

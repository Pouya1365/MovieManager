using System.Text.RegularExpressions;

namespace MovieManager.Modules.Metadata.Providers;

/// <summary>Extracts person mini-biography only from explicitly named IMDb biography nodes.</summary>
public static class ImdbPersonBiographyProvider
{
    public static async Task<string?> GetBiographyAsync(string imdbPersonId,
        ImdbNextDataBrowser browser, CancellationToken cancellationToken)
    {
        if (!Regex.IsMatch(imdbPersonId, @"^nm\d+$", RegexOptions.IgnoreCase)) return null;

        // Use the rendered public IMDb pages; this supports current layouts with or without __NEXT_DATA__.
        return await browser.LoadPersonBiographyFromPageAsync(imdbPersonId, cancellationToken)
            .ConfigureAwait(false);
    }

}

namespace MovieManager.Modules.Metadata.Providers;

public static class ImdbUrlBuilder
{
    private const string BaseUrl = "https://www.imdb.com";

    public static string BuildTitleUrl(string imdbId, string? path = null)
    {
        if (string.IsNullOrWhiteSpace(imdbId))
            throw new ArgumentException("IMDb ID cannot be empty.", nameof(imdbId));

        var id = imdbId.Trim().ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"^tt\d{5,12}$"))
            throw new ArgumentException("IMDb ID must look like tt1234567.", nameof(imdbId));

        var baseUrl = $"{BaseUrl}/title/{id}/";
        return string.IsNullOrWhiteSpace(path)
            ? baseUrl
            : baseUrl + path.Trim('/') + "/";
    }
}

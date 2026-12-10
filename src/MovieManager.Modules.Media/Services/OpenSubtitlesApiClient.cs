using MovieManager.Modules.Media.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// OpenSubtitles.com REST API v1 client. API key is supplied by the user at runtime;
/// account credentials are used only to obtain a short-lived download token.
/// </summary>
public sealed class OpenSubtitlesApiClient : IDisposable
{
    private const string DefaultBaseUrl = "https://api.opensubtitles.com/api/v1/";
    private const string UserAgentValue = "MovieManager v1.0";
    private const long MaxSubtitleBytes = 16 * 1024 * 1024;
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".vtt", ".ass", ".ssa", ".sub", ".txt"
    };

    private readonly HttpClient _http;
    private string _baseUrl = DefaultBaseUrl;
    private string? _token;
    private string? _tokenUsername;
    private string? _tokenApiKey;
    private bool _disposed;

    public OpenSubtitlesApiClient()
    {
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(45)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgentValue);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public async Task<IReadOnlyList<OnlineSubtitleResult>> SearchAsync(
        string apiKey, string query, string languageCode, string mediaKind,
        int? seasonNumber = null, int? episodeNumber = null,
        OpenSubtitlesMovieHash? movieHash = null,
        CancellationToken ct = default)
    {
        ValidateApiKey(apiKey);
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("A movie or series title is required.", nameof(query));

        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["languages"] = NormalizeLanguage(languageCode),
            ["query"] = query.Trim().ToLowerInvariant(),
            ["type"] = mediaKind.Equals("Episode", StringComparison.OrdinalIgnoreCase) ? "episode" : "movie"
        };
        if (mediaKind.Equals("Episode", StringComparison.OrdinalIgnoreCase))
        {
            if (seasonNumber is > 0) parameters["season_number"] = seasonNumber.Value.ToString(CultureInfo.InvariantCulture);
            if (episodeNumber is > 0) parameters["episode_number"] = episodeNumber.Value.ToString(CultureInfo.InvariantCulture);
        }
        if (movieHash is not null)
        {
            parameters["moviebytesize"] = movieHash.FileSizeBytes.ToString(CultureInfo.InvariantCulture);
            parameters["moviehash"] = movieHash.Value;
        }

        var queryString = string.Join("&", parameters.Select(x =>
            WebUtility.UrlEncode(x.Key) + "=" + WebUtility.UrlEncode(x.Value)));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(DefaultBaseUrl), "subtitles?" + queryString));
        request.Headers.TryAddWithoutValidation("Api-Key", apiKey.Trim());

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var json = await response.Content.ReadAsStringAsync(ct);
        EnsureSuccess(response.StatusCode, json, "OpenSubtitles search");

        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array)
            return [];

        var results = new List<OnlineSubtitleResult>();
        foreach (var item in data.EnumerateArray())
        {
            if (!item.TryGetProperty("attributes", out var attributes)) continue;
            var files = GetArray(attributes, "files");
            foreach (var file in files)
            {
                var fileId = GetInt64(file, "file_id");
                var fileName = GetString(file, "file_name");
                if (fileId <= 0 || string.IsNullOrWhiteSpace(fileName)) continue;

                var feature = GetObject(attributes, "feature_details");
                var uploader = GetObject(attributes, "uploader");
                results.Add(new OnlineSubtitleResult
                {
                    FileId = fileId,
                    FileName = fileName,
                    LanguageCode = GetString(attributes, "language"),
                    Release = GetString(attributes, "release"),
                    Uploader = GetString(uploader, "name"),
                    UploaderRank = GetString(uploader, "rank"),
                    DownloadCount = GetInt32(attributes, "download_count"),
                    Votes = GetInt32(attributes, "votes"),
                    Rating = GetDouble(attributes, "ratings"),
                    FramesPerSecond = GetDouble(attributes, "fps"),
                    TrustedUploader = GetBoolean(attributes, "from_trusted"),
                    HearingImpaired = GetBoolean(attributes, "hearing_impaired"),
                    AiTranslated = GetBoolean(attributes, "ai_translated"),
                    FeatureTitle = GetString(feature, "title"),
                    Year = GetNullableInt32(feature, "year"),
                    WebUrl = GetString(attributes, "url"),
                    MovieHashMatch = GetBoolean(attributes, "moviehash_match")
                });
            }
        }

        return results
            .GroupBy(x => x.FileId)
            .Select(x => x.First())
            .OrderByDescending(x => x.TrustedUploader)
            .ThenByDescending(x => x.Rating)
            .ThenByDescending(x => x.DownloadCount)
            .Take(100)
            .ToList();
    }

    public async Task<DownloadedSubtitle> DownloadAsync(
        string apiKey, string username, string password, long fileId,
        CancellationToken ct = default)
    {
        ValidateApiKey(apiKey);
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("Enter your OpenSubtitles username and password to download.");
        if (fileId <= 0) throw new ArgumentOutOfRangeException(nameof(fileId));

        await EnsureLoginAsync(apiKey, username.Trim(), password, ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(_baseUrl), "download"));
        request.Headers.TryAddWithoutValidation("Api-Key", apiKey.Trim());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { file_id = fileId }),
            Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        var json = await response.Content.ReadAsStringAsync(ct);
        EnsureSuccess(response.StatusCode, json, "OpenSubtitles download request");

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var link = GetString(root, "link");
        var serverFileName = GetString(root, "file_name");
        var remaining = GetInt32(root, "remaining");
        if (!Uri.TryCreate(link, UriKind.Absolute, out var downloadUri) ||
            downloadUri.Scheme != Uri.UriSchemeHttps ||
            !(downloadUri.Host.Equals("opensubtitles.com", StringComparison.OrdinalIgnoreCase) ||
              downloadUri.Host.EndsWith(".opensubtitles.com", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("OpenSubtitles returned an unexpected download URL.");

        using var downloadResponse = await _http.GetAsync(downloadUri, HttpCompletionOption.ResponseHeadersRead, ct);
        downloadResponse.EnsureSuccessStatusCode();
        if (downloadResponse.Content.Headers.ContentLength is > MaxSubtitleBytes)
            throw new InvalidDataException("Subtitle download exceeds the 16 MB safety limit.");

        await using var input = await downloadResponse.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            if (output.Length + read > MaxSubtitleBytes)
                throw new InvalidDataException("Subtitle download exceeds the 16 MB safety limit.");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        var bytes = output.ToArray();
        if (bytes.Length == 0) throw new InvalidDataException("The downloaded subtitle is empty.");

        var safeName = Path.GetFileName(string.IsNullOrWhiteSpace(serverFileName)
            ? "downloaded-subtitle.srt" : serverFileName);
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "downloaded-subtitle.srt";
        var extension = Path.GetExtension(safeName);
        if (!AllowedExtensions.Contains(extension))
            throw new InvalidDataException($"Unsupported subtitle format '{extension}'. Only SRT, VTT, ASS, SSA, SUB and TXT are accepted.");

        return new DownloadedSubtitle(bytes, safeName, remaining);
    }

    private async Task EnsureLoginAsync(string apiKey, string username, string password, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_token) &&
            string.Equals(_tokenUsername, username, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_tokenApiKey, apiKey, StringComparison.Ordinal))
            return;

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(DefaultBaseUrl), "login"));
        request.Headers.TryAddWithoutValidation("Api-Key", apiKey.Trim());
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { username, password }),
            Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        var json = await response.Content.ReadAsStringAsync(ct);
        EnsureSuccess(response.StatusCode, json, "OpenSubtitles login");

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        _token = GetString(root, "token");
        if (string.IsNullOrWhiteSpace(_token))
            throw new InvalidOperationException("OpenSubtitles login did not return an access token.");

        var host = GetString(root, "base_url");
        _baseUrl = host switch
        {
            "vip-api.opensubtitles.com" => "https://vip-api.opensubtitles.com/api/v1/",
            "api.opensubtitles.com" or "" => DefaultBaseUrl,
            _ => throw new InvalidDataException("OpenSubtitles returned an unrecognized API host.")
        };
        _tokenUsername = username;
        _tokenApiKey = apiKey;
    }

    private static void ValidateApiKey(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Enter your OpenSubtitles API key before searching.");
    }

    private static string NormalizeLanguage(string value)
    {
        var normalized = (value ?? "en").Trim().ToLowerInvariant();
        return normalized switch
        {
            "und" or "" => "en",
            "fa-ir" or "per" or "persian" or "farsi" => "fa",
            "eng" or "english" => "en",
            "ara" or "arabic" => "ar",
            _ => normalized
        };
    }

    private static void EnsureSuccess(HttpStatusCode statusCode, string body, string operation)
    {
        if ((int)statusCode is >= 200 and < 300) return;
        string detail = body;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("message", out var message))
                detail = message.GetString() ?? body;
            else if (document.RootElement.TryGetProperty("errors", out var errors))
                detail = errors.ToString();
        }
        catch (JsonException) { }
        throw new HttpRequestException($"{operation} failed ({(int)statusCode} {statusCode}): {detail}");
    }

    private static JsonElement GetObject(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Object ? value : default;

    private static IEnumerable<JsonElement> GetArray(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [];

    private static string GetString(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static int GetInt32(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.TryGetInt32(out var result) ? result : 0;

    private static long GetInt64(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.TryGetInt64(out var result) ? result : 0;

    private static int? GetNullableInt32(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.TryGetInt32(out var result) ? result : null;

    private static double GetDouble(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.TryGetDouble(out var result) ? result : 0;

    private static bool GetBoolean(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.True;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
        _token = null;
        _tokenApiKey = null;
        _tokenUsername = null;
    }
}

public sealed record DownloadedSubtitle(byte[] Content, string FileName, int RemainingDownloads);

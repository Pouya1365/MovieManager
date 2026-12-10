using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Modules.Movies.Services;

/// <summary>
/// Natural-language query interpretation with Ollama, followed by explainable local ranking.
/// This is feature-based semantic retrieval, not a vector-embedding index.
/// </summary>
public sealed class CinemaSemanticSearchService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<(IReadOnlyList<CinemaSemanticResult> Results, string Explanation, bool UsedAi)> SearchAsync(
        string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("Search description cannot be empty.", nameof(query));
        var settings = await new SettingsService().LoadAsync(ct);
        CinemaSearchIntent intent;
        var usedAi = false;
        string aiStatus;
        if (settings.OllamaEnabled && !string.IsNullOrWhiteSpace(settings.OllamaModel))
        {
            try
            {
                intent = await InterpretQueryAsync(settings.OllamaBaseUrl, settings.OllamaModel, query, ct);
                usedAi = true;
                aiStatus = $"Query interpreted by {settings.OllamaModel}. Results are ranked locally using your saved metadata and Cinema DNA.";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or InvalidOperationException)
            {
                intent = BuildFallbackIntent(query);
                aiStatus = $"Ollama unavailable; using local keyword matching. ({ex.Message})";
            }
        }
        else
        {
            intent = BuildFallbackIntent(query);
            aiStatus = "Ollama is disabled or no model is selected; using local keyword matching.";
        }

        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = await db.Movies.AsNoTracking().ToListAsync(ct);
        var ids = movies.Select(x => x.Id).ToArray();
        var dnaRows = await db.CinemaDnaProfiles.AsNoTracking().Where(x => ids.Contains(x.MovieId)).ToListAsync(ct);
        var dna = dnaRows.ToDictionary(x => x.MovieId);
        var genres = await db.MovieGenreLinks.AsNoTracking().Where(x => ids.Contains(x.MovieId))
            .Select(x => new { x.MovieId, Name = x.Genre!.NameEnglish }).ToListAsync(ct);
        var keywords = await db.MovieKeywordLinks.AsNoTracking().Where(x => ids.Contains(x.MovieId))
            .Select(x => new { x.MovieId, Name = x.Keyword!.NameEnglish }).ToListAsync(ct);

        var results = new List<CinemaSemanticResult>();
        foreach (var movie in movies)
        {
            var movieGenres = genres.Where(x => x.MovieId == movie.Id).Select(x => x.Name).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
            var movieKeywords = keywords.Where(x => x.MovieId == movie.Id).Select(x => x.Name).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
            dna.TryGetValue(movie.Id, out var profile);
            var searchable = string.Join(" ", new[]
            {
                movie.TitleOriginal, movie.TitleLocalized, movie.OverviewOriginal, movie.OverviewLocalized,
                movie.CountryCodes, movie.OriginalLanguage, movie.PersonalNotes,
                string.Join(" ", movieGenres), string.Join(" ", movieKeywords),
                profile?.Tone, profile?.NarrativeStyle, profile?.VisualStyle, profile?.Pacing,
                profile?.EmotionalProfile, profile?.EndingType, profile?.ThemesJson, profile?.SimilarityTagsJson
            }.Where(x => !string.IsNullOrWhiteSpace(x)));

            var excluded = intent.Exclude.Where(x => !string.IsNullOrWhiteSpace(x))
                .Any(x => searchable.Contains(x, StringComparison.OrdinalIgnoreCase));
            if (excluded) continue;

            var matched = new List<string>();
            var score = 0;
            score += AddMatches(intent.Genres, string.Join(" ", movieGenres), 18, "genre", matched);
            score += AddMatches(intent.Themes, profile?.ThemesJson + " " + string.Join(" ", movieKeywords) + " " + movie.OverviewOriginal + " " + movie.OverviewLocalized, 14, "theme", matched);
            score += AddMatches(intent.Tone, profile?.Tone + " " + profile?.EmotionalProfile, 12, "mood", matched);
            score += AddMatches(intent.VisualStyle, profile?.VisualStyle, 10, "visual style", matched);
            score += AddMatches(intent.NarrativeStyle, profile?.NarrativeStyle, 10, "storytelling", matched);
            score += AddMatches(intent.Pacing, profile?.Pacing, 8, "pacing", matched);
            score += AddMatches(intent.Keywords, searchable, 7, "keyword", matched);

            // Keep broad queries useful: lexical overlap in original user text is a low-weight fallback.
            if (score == 0)
            {
                var terms = query.Split([' ', ',', '،', '.', ';', '؛', ':', '؟', '?'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(x => x.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                score += AddMatches(terms, searchable, 3, "text", matched);
            }
            if (score <= 0) continue;
            results.Add(new CinemaSemanticResult
            {
                MovieId = movie.Id,
                Title = movie.TitleLocalized ?? movie.TitleOriginal,
                OriginalTitle = movie.TitleOriginal,
                Year = movie.ReleaseYear,
                Genres = string.Join(", ", movieGenres),
                MatchScore = Math.Min(99, score),
                MatchReason = matched.Count == 0 ? "Text similarity" : string.Join(" · ", matched.Distinct().Take(5)),
                DnaStatus = profile is null ? "Metadata only" : "Cinema DNA available"
            });
        }

        var ordered = results.OrderByDescending(x => x.MatchScore).ThenBy(x => x.Title).Take(100).ToArray();
        var explanation = string.IsNullOrWhiteSpace(intent.Explanation) ? aiStatus : intent.Explanation + " " + aiStatus;
        return (ordered, explanation, usedAi);
    }

    private static async Task<CinemaSearchIntent> InterpretQueryAsync(string baseUrl, string model, string query, CancellationToken ct)
    {
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var root) || root.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Ollama base URL must be a valid HTTP/HTTPS URL.");
        var endpoint = new Uri(root.ToString().TrimEnd('/') + "/api/chat");
        using var response = await Http.PostAsJsonAsync(endpoint, new
        {
            model, stream = false, format = "json",
            options = new { temperature = 0.1, num_predict = 500 },
            messages = new object[]
            {
                new { role = "system", content = "Convert the user's movie discovery request into search facets. Do not recommend or invent movie titles. Return strict JSON only with arrays of concise English concepts: keywords, genres, themes, tone, visualStyle, narrativeStyle, pacing, exclude; plus a short explanation. Preserve concepts from Persian or English. Keep each array to at most 8 items. Do not infer plot facts. Example: request about thoughtful space science fiction with emotional twist => genres [Science Fiction, Drama], themes [space exploration, time dilation, human connection], tone [melancholic, hopeful], narrativeStyle [philosophical], pacing [measured]." },
                new { role = "user", content = query }
            }
        }, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var content = json.RootElement.GetProperty("message").GetProperty("content").GetString();
        if (string.IsNullOrWhiteSpace(content)) throw new InvalidDataException("Ollama returned an empty search interpretation.");
        using var parsed = JsonDocument.Parse(ExtractJson(content));
        var intent = JsonSerializer.Deserialize<CinemaSearchIntent>(parsed.RootElement.GetRawText(), JsonOptions)
            ?? throw new InvalidDataException("Could not read Ollama search facets.");
        intent.Keywords = Clean(intent.Keywords);
        intent.Genres = Clean(intent.Genres);
        intent.Themes = Clean(intent.Themes);
        intent.Tone = Clean(intent.Tone);
        intent.VisualStyle = Clean(intent.VisualStyle);
        intent.NarrativeStyle = Clean(intent.NarrativeStyle);
        intent.Pacing = Clean(intent.Pacing);
        intent.Exclude = Clean(intent.Exclude);
        return intent;
    }

    private static CinemaSearchIntent BuildFallbackIntent(string query) => new()
    {
        Keywords = query.Split([' ', ',', '،', '.', ';', '؛', ':', '؟', '?'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray(),
        Explanation = "Local text-based search was used."
    };

    private static int AddMatches(IEnumerable<string> facets, string? text, int weight, string label, ICollection<string> reasons)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var score = 0;
        foreach (var facet in facets.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!text.Contains(facet, StringComparison.OrdinalIgnoreCase)) continue;
            score += weight;
            reasons.Add(label + ": " + facet);
        }
        return score;
    }

    private static string[] Clean(IEnumerable<string>? values) => (values ?? [])
        .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();

    private static string ExtractJson(string content)
    {
        var value = content.Trim();
        if (value.StartsWith("```", StringComparison.Ordinal))
        {
            var newline = value.IndexOf('\n');
            if (newline >= 0) value = value[(newline + 1)..];
            if (value.EndsWith("```", StringComparison.Ordinal)) value = value[..^3].Trim();
        }
        var start = value.IndexOf('{'); var end = value.LastIndexOf('}');
        if (start < 0 || end <= start) throw new InvalidDataException("Ollama response did not contain a JSON object.");
        return value[start..(end + 1)];
    }
}

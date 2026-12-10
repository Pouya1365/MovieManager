using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;
using MovieManager.Modules.Settings.Services;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.Services;
using Microsoft.EntityFrameworkCore;

namespace MovieManager.Desktop.Services;

/// <summary>
/// Grounded conversational layer over the existing local semantic movie search.
/// It never writes metadata or changes the user's library.
/// </summary>
public sealed class CinemaCopilotService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<CinemaCopilotReply> AskAsync(string question, string languageCode,
        int? profileId = null, CancellationToken cancellationToken = default)
    {
        question = (question ?? string.Empty).Trim();
        if (question.Length is < 2 or > 2000)
            throw new ArgumentException("Question must contain between 2 and 2000 characters.", nameof(question));

        // Reuse the current semantic retrieval pipeline; do not create a parallel recommendation engine.
        var search = await new CinemaSemanticSearchService().SearchAsync(question, cancellationToken);
        var matches = search.Results.Take(8).ToArray();
        var settings = await new SettingsService().LoadAsync(cancellationToken);
        MovieTasteProfile? taste = null;
        if (profileId.HasValue)
        {
            try { taste = await new MovieRecommendationService().GetTasteProfileAsync(profileId.Value, cancellationToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }

        IReadOnlyList<MovieRecommendationItem> personalized = [];
        IReadOnlyList<CompanionMovieContext> companionContext = [];
        IReadOnlyList<CinemaRecommendationCandidate> seriesRecommendations = [];
        if (profileId.HasValue)
        {
            try
            {
                var recommender = new MovieRecommendationService();
                personalized = await recommender.GetRecommendationsAsync(profileId.Value, 80, cancellationToken);
                seriesRecommendations = await recommender.GetSeriesRecommendationsAsync(profileId.Value, 30, cancellationToken);
                companionContext = await BuildCompanionContextAsync(question, personalized, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"Cinema companion personalization unavailable: {ex.Message}");
            }
        }

        if (!settings.OllamaEnabled || string.IsNullOrWhiteSpace(settings.OllamaModel))
        {
            return new CinemaCopilotReply(
                BuildLocalReply(matches, languageCode, taste, companionContext, seriesRecommendations), matches, false,
                "Ollama is disabled. Local catalogue matching is still available.", personalized);
        }

        try
        {
            var endpoint = BuildEndpoint(settings.OllamaBaseUrl);
            var context = matches.Select(x => new
            {
                x.MovieId, x.Title, x.OriginalTitle, x.Year, x.Genres,
                x.MatchScore, x.MatchReason, x.DnaStatus
            }).ToArray();
            var language = languageCode switch
            {
                "fa" => "Persian", "de" => "German", "es" => "Spanish",
                "fr" => "French", "ar" => "Arabic", _ => "English"
            };

            using var response = await Http.PostAsJsonAsync(endpoint, new
            {
                model = settings.OllamaModel,
                stream = false,
                options = new { temperature = 0.25, num_predict = 650 },
                messages = new object[]
                {
                    new
                    {
                        role = "system",
                        content = "You are MovieManager Cinema Copilot. Reply in " + language + ". " +
                            "Use only the supplied local catalogue context for claims about the user's library. " +
                            "You may give general viewing guidance, but clearly distinguish it from library facts. " +
                            "Never invent titles, years, genres, cast, availability, ratings or plot facts. " +
                            "If the context does not contain enough information, say so. " +
                            "Avoid spoilers unless the user explicitly asks for them. Be concise and explain why a suggested title matches. " +
                            "When the user requests a recommendation, prioritize the supplied personalized unwatched candidates. Respect recognized genre, runtime and year constraints exactly; if no candidate satisfies them, say none matched instead of relaxing constraints silently. " +
                            "Never present a match score as a probability. " +
                            "Do not claim that a title is unwatched unless that status is present in the supplied context. " +
                            "Use the taste profile as a soft personalization signal, not as an absolute restriction. " +
                            "You may recommend series only from the supplied series candidates, and identify the supplied next unwatched episode exactly. " +
                            "Never invent episode numbers or claim a series is unwatched unless it appears in that candidate list."
                    },
                    new
                    {
                        role = "user",
                        content = "User question:\n" + question + "\n\nLocal catalogue search context (JSON; may be empty):\n" +
                            JsonSerializer.Serialize(context, JsonOptions) +
                            "\n\nPersonalized unwatched movie candidates (JSON; may be empty):\n" +
                            JsonSerializer.Serialize(companionContext, JsonOptions) +
                            "\n\nPersonalized series candidates with next unwatched episode (JSON; may be empty):\n" +
                            JsonSerializer.Serialize(seriesRecommendations, JsonOptions) +
                            "\n\nProfile taste summary (JSON; may be null):\n" +
                            JsonSerializer.Serialize(taste, JsonOptions)
                    }
                }
            }, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var answer = document.RootElement.GetProperty("message").GetProperty("content").GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(answer)) throw new InvalidDataException("Ollama returned an empty response.");
            return new CinemaCopilotReply(answer, matches, true, search.Explanation, personalized);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or InvalidDataException or KeyNotFoundException))
        {
            return new CinemaCopilotReply(
                BuildLocalReply(matches, languageCode, taste, companionContext, seriesRecommendations), matches, false,
                "AI assistant unavailable. Local catalogue matches are shown instead. " + ex.Message, personalized);
        }
    }

    private static async Task<IReadOnlyList<CompanionMovieContext>> BuildCompanionContextAsync(
        string question, IReadOnlyList<MovieRecommendationItem> recommendations, CancellationToken ct)
    {
        if (recommendations.Count == 0) return [];
        await using var db = DatabaseBootstrapper.CreateContext();
        var ids = recommendations.Select(x => x.MovieId).Distinct().ToArray();
        var movies = await db.Movies.AsNoTracking().Where(x => ids.Contains(x.Id))
            .ToListAsync(ct);

        var requestedGenres = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["action"] = ["action"], ["اکشن"] = ["action"], ["کمدی"] = ["comedy"], ["comedy"] = ["comedy"],
            ["درام"] = ["drama"], ["drama"] = ["drama"], ["ترسناک"] = ["horror"], ["horror"] = ["horror"],
            ["معمایی"] = ["mystery"], ["mystery"] = ["mystery"], ["جنایی"] = ["crime"], ["crime"] = ["crime"],
            ["علمی تخیلی"] = ["science fiction", "sci-fi"], ["science fiction"] = ["science fiction", "sci-fi"],
            ["عاشقانه"] = ["romance"], ["romance"] = ["romance"], ["انیمیشن"] = ["animation"], ["animation"] = ["animation"],
            ["خانوادگی"] = ["family"], ["family"] = ["family"], ["ماجراجویی"] = ["adventure"], ["adventure"] = ["adventure"],
            ["فانتزی"] = ["fantasy"], ["fantasy"] = ["fantasy"], ["هیجان انگیز"] = ["thriller"], ["thriller"] = ["thriller"],
            ["مستند"] = ["documentary"], ["documentary"] = ["documentary"]
        };
        var normalized = question.ToLowerInvariant().Replace('-', ' ').Replace('‌', ' ');
        var genreFilters = requestedGenres.Where(x => normalized.Contains(x.Key, StringComparison.OrdinalIgnoreCase))
            .SelectMany(x => x.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (normalized.Contains("شاد", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("feel good", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("uplifting", StringComparison.OrdinalIgnoreCase))
            genreFilters.AddRange(["comedy", "family", "animation"]);
        if (normalized.Contains("تاریک", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("dark", StringComparison.OrdinalIgnoreCase))
            genreFilters.AddRange(["thriller", "crime", "horror"]);
        if (normalized.Contains("ذهن درگیر", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("mind bending", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("mind-bending", StringComparison.OrdinalIgnoreCase))
            genreFilters.AddRange(["science fiction", "sci-fi", "mystery"]);
        genreFilters = genreFilters.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        int? maxRuntime = null;
        if (Regex.IsMatch(normalized, @"(زیر\s*(یک ساعت و نیم|۱.۵ ساعت|۹۰|90)|under\s*90|less than\s*90)")) maxRuntime = 90;
        else if (Regex.IsMatch(normalized, @"(زیر\s*(دو ساعت|۲ ساعت|۱۲۰|120)|under\s*120|less than\s*120|کمتر از (دو|۲) ساعت)")) maxRuntime = 120;
        else if (Regex.IsMatch(normalized, @"(زیر\s*(۱۰۰|100)\s*دقیقه|under\s*100)")) maxRuntime = 100;

        int? minYear = null;
        var after = Regex.Match(normalized, @"(بعد از|از سال|after)\s*(19\d{2}|20\d{2})");
        if (after.Success && int.TryParse(after.Groups[2].Value, out var parsedYear)) minYear = parsedYear + 1;

        var movieById = movies.ToDictionary(x => x.Id);
        var filtered = recommendations.Where(r =>
        {
            if (!movieById.TryGetValue(r.MovieId, out var movie)) return false;
            if (maxRuntime.HasValue && (!movie.RuntimeMinutes.HasValue || movie.RuntimeMinutes.Value > maxRuntime.Value)) return false;
            if (minYear.HasValue && (!movie.ReleaseYear.HasValue || movie.ReleaseYear.Value < minYear.Value)) return false;
            if (genreFilters.Count > 0)
            {
                var genres = ParseGenreJson(movie.GenresJson);
                if (!genres.Any(g => genreFilters.Any(f => g.Contains(f, StringComparison.OrdinalIgnoreCase) ||
                    f.Contains(g, StringComparison.OrdinalIgnoreCase)))) return false;
            }
            return true;
        }).Take(12).ToList();

        return filtered.Select(x =>
        {
            var movie = movieById[x.MovieId];
            return new CompanionMovieContext(x.MovieId, x.Title, x.Year, movie.RuntimeMinutes,
                x.Genres ?? "", x.Score, x.Reasons, x.Rating);
        }).ToList();
    }

    private static string[] ParseGenreJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                return doc.RootElement.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString() ?? "").Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        }
        catch (JsonException) { }
        return json.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static Uri BuildEndpoint(string baseUrl)
    {
        if (!Uri.TryCreate((baseUrl ?? string.Empty).Trim(), UriKind.Absolute, out var root) ||
            root.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Ollama base URL must be a valid HTTP/HTTPS URL.");
        return new Uri(root.ToString().TrimEnd('/') + "/api/chat");
    }

    private static string BuildLocalReply(IReadOnlyList<CinemaSemanticResult> matches, string languageCode,
        MovieTasteProfile? taste, IReadOnlyList<CompanionMovieContext> personalized,
        IReadOnlyList<CinemaRecommendationCandidate> seriesRecommendations)
    {
        if (matches.Count == 0 && personalized.Count == 0 && seriesRecommendations.Count == 0)
            return languageCode switch
            {
                "fa" => "در آرشیو محلی نتیجه‌ای با تطبیق کافی پیدا نشد. می‌توانید ژانر، حال‌وهوا یا چند واژه دیگر به پرسش اضافه کنید.",
                "de" => "In Ihrer lokalen Bibliothek wurde kein ausreichend passender Titel gefunden. Versuchen Sie andere Genres oder Stichwörter.",
                "es" => "No se encontró una coincidencia suficiente en tu biblioteca local. Prueba con otros géneros o palabras clave.",
                "fr" => "Aucun titre suffisamment pertinent n’a été trouvé dans votre bibliothèque locale. Essayez d’autres genres ou mots-clés.",
                "ar" => "لم يتم العثور على تطابق كافٍ في مكتبتك المحلية. جرّب أنواعاً أو كلمات مفتاحية أخرى.",
                _ => "No sufficiently relevant title was found in your local library. Try different genres or keywords."
            };

        var header = languageCode switch
        {
            "fa" => "این موارد در آرشیو محلی شما بیشترین تطبیق را دارند:",
            "de" => "Diese Titel passen am besten zu Ihrer lokalen Bibliothekssuche:",
            "es" => "Estos títulos son las coincidencias principales de tu biblioteca:",
            "fr" => "Voici les meilleures correspondances dans votre bibliothèque :",
            "ar" => "هذه أبرز النتائج المطابقة في مكتبتك المحلية:",
            _ => "These are the strongest matches in your local library:"
        };
        var tasteLine = taste is null || taste.TopGenres.Count == 0 ? "" :
            (languageCode == "fa" ? "ژانرهای محبوب شما: " : "Your strongest genres: ") +
            string.Join(" · ", taste.TopGenres.Take(3)) + Environment.NewLine + Environment.NewLine;
        var personalizedLine = personalized.Count == 0 ? "" :
            (languageCode == "fa" ? "پیشنهادهای شخصی‌سازی‌شده از آرشیو تماشای‌نشده شما:" : "Personalized picks from your unwatched library:") +
            Environment.NewLine + string.Join(Environment.NewLine, personalized.Take(5).Select((x, i) =>
                $"{i + 1}. {x.Title}{(x.Year.HasValue ? $" ({x.Year})" : "")} — {x.MatchScore:0}% · {x.Reasons}")) +
            Environment.NewLine + Environment.NewLine;
        var seriesLine = seriesRecommendations.Count == 0 ? "" :
            (languageCode == "fa" ? "سریال‌های پیشنهادی و قسمت بعدی:" : "Series picks and next unwatched episode:") +
            Environment.NewLine + string.Join(Environment.NewLine, seriesRecommendations.Take(5).Select((x, i) =>
                $"{i + 1}. {x.Title} — {x.Score:0}% · {x.Reasons}")) + Environment.NewLine + Environment.NewLine;
        var catalogueLine = matches.Count == 0 ? "" : header + Environment.NewLine + Environment.NewLine +
            string.Join(Environment.NewLine, matches.Take(5).Select((x, i) =>
                $"{i + 1}. {x.Title}{(x.Year.HasValue ? $" ({x.Year})" : string.Empty)} — {x.MatchScore}% · {x.MatchReason}"));
        return tasteLine + personalizedLine + seriesLine + catalogueLine;
    }
}

public sealed record CompanionMovieContext(int MovieId, string Title, int? Year, int? RuntimeMinutes,
    string Genres, double MatchScore, string Reasons, double? Rating);

public sealed record CinemaCopilotReply(string Answer, IReadOnlyList<CinemaSemanticResult> Matches,
    bool UsedAi, string Notice, IReadOnlyList<MovieRecommendationItem>? PersonalizedRecommendations = null);

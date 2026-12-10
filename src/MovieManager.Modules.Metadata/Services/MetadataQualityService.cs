using System.IO;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Metadata.Services;

public sealed record MetadataQualityFinding(
    string Severity, string Category, string EntityType, int EntityId,
    string EntityName, string Issue, string Recommendation);

public sealed record MetadataQualityReport(
    DateTime GeneratedUtc, int MovieCount, int SeriesCount, int PeopleCount,
    int ErrorCount, int WarningCount, int InfoCount,
    int QualityScore, IReadOnlyList<MetadataQualityFinding> Findings);

public sealed class MetadataQualityService
{
    public async Task<MetadataQualityReport> RunAuditAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var findings = new List<MetadataQualityFinding>();

        var movies = await db.Movies.AsNoTracking()
            .Include(x => x.MovieCredits).Include(x => x.Files)
            .ToListAsync(ct);
        var series = await db.TvSeries.AsNoTracking()
            .Include(x => x.Seasons).ThenInclude(x => x.Episodes)
            .ToListAsync(ct);
        var people = await db.People.AsNoTracking()
            .Include(x => x.MovieCredits).ToListAsync(ct);
        var movieFiles = await db.MovieFiles.AsNoTracking().ToListAsync(ct);
        var subtitles = await db.SubtitleTracks.AsNoTracking().ToListAsync(ct);
        var audioTracks = await db.AudioTracks.AsNoTracking().ToListAsync(ct);
        var posterAssets = await db.PosterAssets.AsNoTracking().ToListAsync(ct);

        foreach (var movie in movies)
        {
            ct.ThrowIfCancellationRequested();
            var name = movie.TitleLocalized ?? movie.TitleOriginal;
            if (string.IsNullOrWhiteSpace(movie.TitleOriginal))
                Add("Error", "Metadata", "Movie", movie.Id, name, "Original title is missing.", "Add the original title.");
            if (string.IsNullOrWhiteSpace(movie.TitleLocalized))
                Add("Warning", "Bilingual", "Movie", movie.Id, name, "Persian title is missing.", "Add a Persian title or confirm that it is unavailable.");
            if (string.IsNullOrWhiteSpace(movie.OverviewOriginal))
                Add("Warning", "Metadata", "Movie", movie.Id, name, "English/original overview is missing.", "Retrieve or enter the original-language overview.");
            if (string.IsNullOrWhiteSpace(movie.OverviewLocalized))
                Add("Warning", "Bilingual", "Movie", movie.Id, name, "Persian overview is missing.", "Retrieve or enter a Persian overview.");
            if (!movie.ReleaseYear.HasValue)
                Add("Warning", "Metadata", "Movie", movie.Id, name, "Release year is missing.", "Add the release year.");
            if (string.IsNullOrWhiteSpace(movie.GenresJson))
                Add("Warning", "Metadata", "Movie", movie.Id, name, "Genres are missing.", "Assign at least one genre.");
            if (!movie.TmdbId.HasValue && string.IsNullOrWhiteSpace(movie.ImdbId))
                Add("Info", "Identifiers", "Movie", movie.Id, name, "No TMDB or IMDb identifier is linked.", "Link a provider ID to improve future metadata synchronization.");
            if (string.IsNullOrWhiteSpace(movie.PosterPath))
                Add("Warning", "Artwork", "Movie", movie.Id, name, "Primary poster is missing.", "Choose or download a poster.");
            else if (!File.Exists(movie.PosterPath))
                Add("Error", "Artwork", "Movie", movie.Id, name, "Primary poster file does not exist.", "Relink the poster or download it again.");
            if (!string.IsNullOrWhiteSpace(movie.BackdropPath) && !File.Exists(movie.BackdropPath))
                Add("Warning", "Artwork", "Movie", movie.Id, name, "Backdrop file does not exist.", "Relink or download the backdrop.");
            if (movie.MovieCredits.Count == 0)
                Add("Warning", "Credits", "Movie", movie.Id, name, "No cast or crew credits are linked.", "Import or add cast and crew.");
            if (movie.Files.Count == 0)
                Add("Info", "Media", "Movie", movie.Id, name, "No local movie file is linked.", "Import a media file if this title should be available locally.");
            if (movie.RuntimeMinutes is <= 0)
                Add("Warning", "Metadata", "Movie", movie.Id, name, "Runtime is missing or invalid.", "Add a positive runtime in minutes.");
        }

        foreach (var item in movieFiles)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(item.FilePath))
                Add("Error", "Media", "MovieFile", item.Id, Path.GetFileName(item.FilePath),
                    "Movie file path is missing on disk.", "Locate the file and update its path, or remove the stale file record.");
            if (string.IsNullOrWhiteSpace(item.Resolution))
                Add("Info", "Media", "MovieFile", item.Id, Path.GetFileName(item.FilePath),
                    "Video resolution has not been scanned.", "Rescan the media file to read its technical properties.");
        }

        foreach (var track in subtitles)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(track.FilePath) || !File.Exists(track.FilePath))
                Add("Warning", "Subtitles", "SubtitleTrack", track.Id, track.Label ?? track.LanguageCode,
                    "Subtitle file is missing on disk.", "Relink the subtitle or remove the stale track.");
        }

        foreach (var track in audioTracks)
        {
            if (string.IsNullOrWhiteSpace(track.LanguageCode) || track.LanguageCode == "und")
                Add("Info", "Audio", "AudioTrack", track.Id, track.Label ?? "Audio track",
                    "Audio language is unknown.", "Set the correct audio language.");
            if (track.IsDubbed && string.IsNullOrWhiteSpace(track.Label))
                Add("Info", "Audio", "AudioTrack", track.Id, track.LanguageCode,
                    "Dubbed audio has no descriptive label.", "Add a label such as Persian dub or English dub.");
        }

        foreach (var person in people)
        {
            ct.ThrowIfCancellationRequested();
            var name = person.NameLocalized ?? person.Name;
            if (string.IsNullOrWhiteSpace(person.NameLocalized))
                Add("Info", "Bilingual", "Person", person.Id, name, "Persian/localized name is missing.", "Add the localized name when known.");
            if (string.IsNullOrWhiteSpace(person.Biography) && string.IsNullOrWhiteSpace(person.BiographyLocalized))
                Add("Info", "People", "Person", person.Id, name, "Both biography fields are empty.", "Add at least one biography.");
            if (string.IsNullOrWhiteSpace(person.ProfilePath))
                Add("Warning", "People", "Person", person.Id, name, "Profile image is missing.", "Download or assign a profile image.");
            else if (!File.Exists(person.ProfilePath))
                Add("Error", "People", "Person", person.Id, name, "Profile image file does not exist.", "Relink or download the profile image.");
            if (person.MovieCredits.Count == 0)
                Add("Info", "People", "Person", person.Id, name, "Person is not linked to any movie credits.", "Connect this person to a movie or remove the unused record.");
        }

        foreach (var item in posterAssets)
        {
            if (!File.Exists(item.LocalPath))
                Add("Error", "Artwork", item.CatalogType, item.CatalogItemId,
                    Path.GetFileName(item.LocalPath), "Managed artwork file is missing.", "Remove or relink the broken artwork record.");
            if (item.Width is <= 0 || item.Height is <= 0)
                Add("Info", "Artwork", item.CatalogType, item.CatalogItemId,
                    Path.GetFileName(item.LocalPath), "Image dimensions are unknown.", "Re-import or rescan the image to record its dimensions.");
        }

        foreach (var group in posterAssets.Where(x => !string.IsNullOrWhiteSpace(x.Sha256))
                     .GroupBy(x => x.Sha256!, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1))
        {
            var first = group.First();
            Add("Info", "Artwork", first.CatalogType, first.CatalogItemId,
                Path.GetFileName(first.LocalPath), $"{group.Count()} artwork records share the same SHA-256 hash.",
                "Review these assets and remove redundant records if they are not intentionally shared.");
        }

        foreach (var item in series)
        {
            var name = item.TitleLocalized ?? item.TitleOriginal;
            if (string.IsNullOrWhiteSpace(item.TitleLocalized))
                Add("Warning", "Bilingual", "Series", item.Id, name, "Persian series title is missing.", "Add the localized series title.");
            if (string.IsNullOrWhiteSpace(item.OverviewLocalized))
                Add("Info", "Bilingual", "Series", item.Id, name, "Persian series overview is missing.", "Add a Persian overview.");
            if (item.Seasons.Count == 0)
                Add("Warning", "Series", "Series", item.Id, name, "No seasons are linked.", "Synchronize or add seasons.");
            else if (item.Seasons.All(x => x.Episodes.Count == 0))
                Add("Warning", "Series", "Series", item.Id, name, "No episodes are linked to its seasons.", "Synchronize or add episodes.");
            if (string.IsNullOrWhiteSpace(item.PosterPath))
                Add("Warning", "Artwork", "Series", item.Id, name, "Series poster is missing.", "Download or assign a series poster.");
            else if (!File.Exists(item.PosterPath))
                Add("Error", "Artwork", "Series", item.Id, name, "Series poster file does not exist.", "Relink or download the poster.");
        }

        var errors = findings.Count(x => x.Severity == "Error");
        var warnings = findings.Count(x => x.Severity == "Warning");
        var infos = findings.Count(x => x.Severity == "Info");
        var possible = Math.Max(1, findings.Count);
        var penalty = errors * 8 + warnings * 3 + infos;
        var score = Math.Clamp(100 - (int)Math.Round(penalty * 100d / (possible + movies.Count + series.Count + people.Count)), 0, 100);

        return new MetadataQualityReport(DateTime.UtcNow, movies.Count, series.Count, people.Count,
            errors, warnings, infos, score,
            findings.OrderBy(x => x.Severity == "Error" ? 0 : x.Severity == "Warning" ? 1 : 2)
                .ThenBy(x => x.Category).ThenBy(x => x.EntityName).ToList());

        void Add(string severity, string category, string entityType, int entityId,
            string entityName, string issue, string recommendation) =>
            findings.Add(new MetadataQualityFinding(severity, category, entityType, entityId,
                entityName, issue, recommendation));
    }
}

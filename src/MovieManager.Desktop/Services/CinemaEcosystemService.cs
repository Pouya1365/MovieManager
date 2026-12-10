using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Desktop.Services;

public sealed record WatchStatisticsSnapshot(int ProfileId, int MovieSessions, int EpisodeSessions,
    double WatchHours, double AverageRating, IReadOnlyDictionary<string, int> MonthlySessions,
    IReadOnlyDictionary<string, int> GenreCounts, IReadOnlyList<string> MostWatchedDirectors);

public sealed record CommandCenterSnapshot(int Movies, int Series, int MovieFiles, int EpisodeFiles,
    int MissingMovieFiles, int MissingEpisodeFiles, int PendingSyncChanges, int EnabledPlugins,
    int UnresolvedAlerts, DateTime GeneratedUtc);

public sealed record RecommendationResult(int SourceMovieId, int TargetMovieId, string TargetTitle,
    double Score, IReadOnlyList<string> Reasons);

public sealed record MarketplaceMovieRef(string? ImdbId, int? TmdbId, string Title, int? Year, int SortOrder);
public sealed record MarketplaceCollectionPackage(string Schema, string Name, string? Description,
    string? CoverPath, string SourceLanguage, DateTime ExportedUtc, IReadOnlyList<MarketplaceMovieRef> Movies);
public sealed record SyncChangePackage(string Schema, string DeviceId, DateTime ExportedUtc, IReadOnlyList<SyncChangeItem> Changes);
public sealed record SyncChangeItem(string EntityType, string EntityKey, string Operation, string PayloadJson, DateTime ChangedUtc);

/// <summary>Local-first services for valuation, explainable recommendations, statistics, marketplace packages and command center.</summary>
public sealed class CinemaEcosystemService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task SaveValuationAsync(CollectionMarketValuation valuation, CancellationToken ct = default)
    {
        if (valuation.ProfileId <= 0) throw new ArgumentException("A valid profile is required.");
        if (valuation.EstimatedValue < 0 || valuation.PurchaseCost < 0) throw new ArgumentOutOfRangeException(nameof(valuation), "Values cannot be negative.");
        valuation.CurrencyCode = NormalizeCurrency(valuation.CurrencyCode);
        valuation.ValuedUtc = DateTime.UtcNow;
        await using var db = DatabaseBootstrapper.CreateContext();
        if (valuation.CollectionId.HasValue && !await db.MovieCollections.AnyAsync(x => x.Id == valuation.CollectionId.Value && x.OwnerProfileId == valuation.ProfileId, ct))
            throw new InvalidOperationException("Collection was not found or is not owned by the active profile.");
        db.CollectionMarketValuations.Add(valuation);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CollectionMarketValuation>> GetValuationsAsync(int profileId, int? collectionId = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var query = db.CollectionMarketValuations.AsNoTracking().Where(x => x.ProfileId == profileId);
        if (collectionId.HasValue) query = query.Where(x => x.CollectionId == collectionId.Value);
        return await query.OrderByDescending(x => x.ValuedUtc).Take(500).ToListAsync(ct);
    }

    public async Task<WatchStatisticsSnapshot> GetWatchStatisticsAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var history = await db.ProfileWatchHistory.AsNoTracking().Where(x => x.ProfileId == profileId).ToListAsync(ct);
        var states = await db.ProfileCatalogWatchStates.AsNoTracking().Where(x => x.ProfileId == profileId).ToListAsync(ct);
        var profileRatings = await db.WatchHistory.AsNoTracking().Where(x => x.ProfileId == profileId && x.Rating.HasValue).Select(x => x.Rating!.Value).ToListAsync(ct);
        var movies = await db.Movies.AsNoTracking().ToListAsync(ct);
        var credits = await db.MovieCredits.AsNoTracking().ToListAsync(ct);
        var people = await db.People.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.NameLocalized ?? x.Name, ct);
        var movieIds = history.Where(x => x.CatalogType == "Movie").Select(x => x.CatalogItemId).Distinct().ToHashSet();
        var genreCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var movie in movies.Where(x => movieIds.Contains(x.Id)))
        {
            if (string.IsNullOrWhiteSpace(movie.GenresJson)) continue;
            try
            {
                foreach (var genre in JsonSerializer.Deserialize<string[]>(movie.GenresJson) ?? [])
                    genreCounts[genre] = genreCounts.GetValueOrDefault(genre) + 1;
            }
            catch (JsonException) { }
        }
        var monthly = history.GroupBy(x => x.WatchedAtUtc.ToLocalTime().ToString("yyyy-MM"))
            .OrderBy(x => x.Key).ToDictionary(x => x.Key, x => x.Count());
        var directorIds = credits.Where(x => movieIds.Contains(x.MovieId) &&
                (x.CreditType.Contains("Director", StringComparison.OrdinalIgnoreCase) || (x.Job?.Contains("Director", StringComparison.OrdinalIgnoreCase) ?? false)))
            .GroupBy(x => x.PersonId).OrderByDescending(x => x.Count()).Take(8).Select(x => x.Key);
        var directors = directorIds.Where(people.ContainsKey).Select(id => people[id]).ToList();
        var seconds = states.Sum(x => Math.Max(0, x.TotalWatchedSeconds));
        return new WatchStatisticsSnapshot(profileId,
            history.Count(x => x.CatalogType == "Movie"), history.Count(x => x.CatalogType == "Episode"),
            seconds / 3600d, profileRatings.Count == 0 ? 0 : profileRatings.Average(), monthly, genreCounts, directors);
    }

    /// <summary>Builds explainable edges from shared genres, shared credits and explicit movie relationships.</summary>
    public async Task<IReadOnlyList<RecommendationResult>> RebuildRecommendationGraphAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = await db.Movies.AsNoTracking().ToListAsync(ct);
        var history = await db.ProfileWatchHistory.AsNoTracking().Where(x => x.ProfileId == profileId && x.CatalogType == "Movie").ToListAsync(ct);
        var watched = history.Select(x => x.CatalogItemId).ToHashSet();
        var watchedFromState = await db.ProfileCatalogWatchStates.AsNoTracking()
            .Where(x => x.ProfileId == profileId && x.CatalogType == "Movie" && x.IsWatched)
            .Select(x => x.CatalogItemId).ToListAsync(ct);
        watched.UnionWith(watchedFromState);
        var credits = await db.MovieCredits.AsNoTracking().ToListAsync(ct);
        var explicitLinks = await db.MovieRelationships.AsNoTracking().ToListAsync(ct);
        var feedback = await db.RecommendationFeedback.AsNoTracking().Where(x => x.ProfileId == profileId && x.CatalogType == "Movie").ToListAsync(ct);
        var feedbackByMovie = feedback.ToDictionary(x => x.CatalogItemId, x => x.FeedbackType, EqualityComparer<int>.Default);
        var movieById = movies.ToDictionary(x => x.Id);
        var creditsByMovie = credits.GroupBy(x => x.MovieId).ToDictionary(x => x.Key, x => x.ToList());
        var recommendations = new List<CinemaRecommendationEdge>();
        var results = new List<RecommendationResult>();
        var candidates = movies.Where(x => !watched.Contains(x.Id)).ToList();
        foreach (var sourceId in watched.Where(movieById.ContainsKey).Take(100))
        {
            var source = movieById[sourceId];
            var sourceGenres = ParseGenres(source.GenresJson);
            var sourcePeople = creditsByMovie.GetValueOrDefault(sourceId, []).Select(x => x.PersonId).ToHashSet();
            foreach (var candidate in candidates)
            {
                if (feedbackByMovie.TryGetValue(candidate.Id, out var feedbackType) &&
                    (feedbackType.Equals("Dislike", StringComparison.OrdinalIgnoreCase) || feedbackType.Equals("NotInterested", StringComparison.OrdinalIgnoreCase))) continue;
                var reasons = new List<string>();
                var score = 0d;
                var commonGenres = sourceGenres.Intersect(ParseGenres(candidate.GenresJson), StringComparer.OrdinalIgnoreCase).ToList();
                if (commonGenres.Count > 0) { score += Math.Min(0.45, commonGenres.Count * 0.15); reasons.Add("Shared genres: " + string.Join(", ", commonGenres)); }
                var candidatePeople = creditsByMovie.GetValueOrDefault(candidate.Id, []).Select(x => x.PersonId).ToHashSet();
                var commonPeople = sourcePeople.Intersect(candidatePeople).Count();
                if (commonPeople > 0) { score += Math.Min(0.35, commonPeople * 0.12); reasons.Add($"Shared cast/crew: {commonPeople}"); }
                if (explicitLinks.Any(x => (x.SourceMovieId == sourceId && x.TargetMovieId == candidate.Id) || (x.TargetMovieId == sourceId && x.SourceMovieId == candidate.Id)))
                { score += 0.35; reasons.Add("Linked in Cinema Universe"); }
                if (feedbackByMovie.TryGetValue(candidate.Id, out feedbackType) && feedbackType.Equals("Like", StringComparison.OrdinalIgnoreCase))
                { score += 0.15; reasons.Add("Previously liked by this profile"); }
                if (score <= 0) continue;
                score = Math.Min(1, score);
                results.Add(new RecommendationResult(sourceId, candidate.Id, candidate.TitleLocalized ?? candidate.TitleOriginal, score, reasons));
                recommendations.Add(new CinemaRecommendationEdge { ProfileId = profileId, SourceMovieId = sourceId, TargetMovieId = candidate.Id, Score = score, ReasonsJson = JsonSerializer.Serialize(reasons), AlgorithmVersion = "graph-v1" });
            }
        }
        var existing = await db.CinemaRecommendationEdges.Where(x => x.ProfileId == profileId).ToListAsync(ct);
        db.CinemaRecommendationEdges.RemoveRange(existing);
        db.CinemaRecommendationEdges.AddRange(recommendations);
        await db.SaveChangesAsync(ct);
        return results.OrderByDescending(x => x.Score).Take(100).ToList();
    }

    public async Task<string> ExportCollectionPackageAsync(int collectionId, int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var collection = await db.MovieCollections.AsNoTracking().Include(x => x.Movies).ThenInclude(x => x.Movie)
            .FirstOrDefaultAsync(x => x.Id == collectionId && x.OwnerProfileId == profileId, ct)
            ?? throw new InvalidOperationException("Collection not found or not owned by this profile.");
        var package = new MarketplaceCollectionPackage("moviemanager.collection.v1", collection.Name,
            collection.Description, null, "mixed", DateTime.UtcNow,
            collection.Movies.OrderBy(x => x.SortOrder).Select(x => x.Movie).OfType<Movie>()
                .Select((x, i) => new MarketplaceMovieRef(x.ImdbId, x.TmdbId, x.TitleOriginal, x.ReleaseYear, i)).ToList());
        var json = JsonSerializer.Serialize(package, JsonOptions);
        db.CollectionMarketplacePackages.Add(new CollectionMarketplacePackage
        {
            OwnerProfileId = profileId, SourceCollectionId = collectionId, Title = collection.Name,
            Description = collection.Description, Visibility = "PublicExport", PackageJson = json,
            Status = "Exported", PublishedUtc = null
        });
        await db.SaveChangesAsync(ct);
        return json;
    }

    public async Task<int> ImportCollectionPackageAsync(string json, int profileId, CancellationToken ct = default)
    {
        var package = JsonSerializer.Deserialize<MarketplaceCollectionPackage>(json, JsonOptions)
            ?? throw new InvalidDataException("Collection package is invalid.");
        if (package.Schema != "moviemanager.collection.v1") throw new InvalidDataException("Unsupported collection package version.");
        if (string.IsNullOrWhiteSpace(package.Name) || package.Movies is null) throw new InvalidDataException("Collection package is missing its name or movie list.");
        if (package.Movies.Count > 5000) throw new InvalidDataException("Collection package exceeds the 5,000 item safety limit.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var collection = new MovieCollection { Name = package.Name, Description = package.Description, CoverPath = null, FilterType = "Manual", OwnerProfileId = profileId };
        db.MovieCollections.Add(collection);
        await db.SaveChangesAsync(ct);
        var tmdbIds = package.Movies.Where(x => x.TmdbId.HasValue).Select(x => x.TmdbId!.Value).ToHashSet();
        var imdbIds = package.Movies.Where(x => !string.IsNullOrWhiteSpace(x.ImdbId)).Select(x => x.ImdbId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matches = await db.Movies.Where(x => (x.TmdbId.HasValue && tmdbIds.Contains(x.TmdbId.Value)) || (x.ImdbId != null && imdbIds.Contains(x.ImdbId))).ToListAsync(ct);
        var matchByTmdb = matches.Where(x => x.TmdbId.HasValue).ToDictionary(x => x.TmdbId!.Value);
        var matchByImdb = matches.Where(x => !string.IsNullOrWhiteSpace(x.ImdbId)).GroupBy(x => x.ImdbId!, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        var linkedMovieIds = new HashSet<int>();
        foreach (var item in package.Movies.OrderBy(x => x.SortOrder))
        {
            Movie? movie = item.TmdbId.HasValue && matchByTmdb.TryGetValue(item.TmdbId.Value, out var tmdb) ? tmdb :
                (!string.IsNullOrWhiteSpace(item.ImdbId) && matchByImdb.TryGetValue(item.ImdbId, out var imdb) ? imdb : null);
            if (movie is not null && linkedMovieIds.Add(movie.Id)) db.CollectionMovies.Add(new CollectionMovie { MovieCollectionId = collection.Id, MovieId = movie.Id, SortOrder = item.SortOrder });
        }
        await db.SaveChangesAsync(ct);
        return collection.Id;
    }

    public async Task SaveMetadataFieldPreferenceAsync(MetadataFieldPreference preference, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(preference.FieldKey)) throw new ArgumentException("Field key is required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var row = await db.MetadataFieldPreferences.FirstOrDefaultAsync(x => x.CatalogType == preference.CatalogType && x.FieldKey == preference.FieldKey, ct);
        if (row is null) db.MetadataFieldPreferences.Add(preference);
        else { row.PreferredProvider = preference.PreferredProvider; row.AllowOllamaFallback = preference.AllowOllamaFallback; row.RequirePreviewApproval = preference.RequirePreviewApproval; row.UpdatedUtc = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<MetadataFieldPreference>> GetMetadataFieldPreferencesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.MetadataFieldPreferences.AsNoTracking().OrderBy(x => x.CatalogType).ThenBy(x => x.FieldKey).ToListAsync(ct);
    }

    public async Task QueueSyncChangeAsync(string deviceId, string entityType, string entityKey, string payloadJson, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(entityType) || string.IsNullOrWhiteSpace(entityKey))
            throw new ArgumentException("Device and entity identity are required.");
        using var document = JsonDocument.Parse(payloadJson);
        await using var db = DatabaseBootstrapper.CreateContext();
        db.DeviceSyncChanges.Add(new DeviceSyncChange { DeviceId = deviceId.Trim(), EntityType = entityType.Trim(), EntityKey = entityKey.Trim(), PayloadJson = payloadJson, State = "Pending" });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<DeviceSyncChange>> GetPendingSyncChangesAsync(string deviceId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.DeviceSyncChanges.AsNoTracking().Where(x => x.DeviceId == deviceId && x.State == "Pending").OrderBy(x => x.ChangedUtc).Take(1000).ToListAsync(ct);
    }

    public async Task<string> ExportSyncPackageAsync(string deviceId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) throw new ArgumentException("Device ID is required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var changes = await db.DeviceSyncChanges.AsNoTracking().Where(x => x.DeviceId == deviceId && x.State == "Pending")
            .OrderBy(x => x.ChangedUtc).Take(5000).ToListAsync(ct);
        var package = new SyncChangePackage("moviemanager.sync.v1", deviceId, DateTime.UtcNow,
            changes.Select(x => new SyncChangeItem(x.EntityType, x.EntityKey, x.Operation, x.PayloadJson, x.ChangedUtc)).ToList());
        return JsonSerializer.Serialize(package, JsonOptions);
    }

    public async Task<(int Imported, int Conflicts)> ImportSyncPackageAsync(string json, string localDeviceId, CancellationToken ct = default)
    {
        var package = JsonSerializer.Deserialize<SyncChangePackage>(json, JsonOptions)
            ?? throw new InvalidDataException("Sync package is invalid.");
        if (package.Schema != "moviemanager.sync.v1" || package.Changes is null || package.Changes.Count > 5000)
            throw new InvalidDataException("Unsupported or oversized sync package.");
        if (string.IsNullOrWhiteSpace(localDeviceId)) throw new ArgumentException("Local device ID is required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var imported = 0; var conflicts = 0;
        foreach (var item in package.Changes)
        {
            using var payload = JsonDocument.Parse(item.PayloadJson);
            var existing = await db.DeviceSyncChanges.FirstOrDefaultAsync(x => x.DeviceId == localDeviceId && x.EntityType == item.EntityType && x.EntityKey == item.EntityKey && x.State == "Pending", ct);
            if (existing is not null)
            {
                if (existing.PayloadJson != item.PayloadJson)
                {
                    existing.State = "Conflict"; conflicts++;
                    db.CommandCenterEvents.Add(new CommandCenterEvent { Severity = "Warning", Area = "Sync", Message = $"Conflict for {item.EntityType}:{item.EntityKey}; manual resolution required." });
                }
                continue;
            }
            db.DeviceSyncChanges.Add(new DeviceSyncChange { DeviceId = localDeviceId, EntityType = item.EntityType, EntityKey = item.EntityKey, Operation = item.Operation, PayloadJson = item.PayloadJson, State = "Pending", ChangedUtc = item.ChangedUtc });
            imported++;
        }
        await db.SaveChangesAsync(ct);
        return (imported, conflicts);
    }

    public async Task<CommandCenterSnapshot> GetCommandCenterSnapshotAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movieFiles = await db.MovieFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        var episodeFiles = await db.EpisodeFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        return new CommandCenterSnapshot(
            await db.Movies.CountAsync(ct), await db.TvSeries.CountAsync(ct), movieFiles.Count, episodeFiles.Count,
            movieFiles.Count(x => !File.Exists(x)), episodeFiles.Count(x => !File.Exists(x)),
            await db.DeviceSyncChanges.CountAsync(x => x.State == "Pending", ct),
            await db.PluginRegistrations.CountAsync(x => x.IsEnabled, ct),
            await db.CommandCenterEvents.CountAsync(x => !x.IsResolved, ct), DateTime.UtcNow);
    }

    public async Task<(long RunId, string Summary)> RunSafeMaintenanceAsync(CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        await using var db = DatabaseBootstrapper.CreateContext();
        var movieFiles = await db.MovieFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        var episodeFiles = await db.EpisodeFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        var missingMovies = movieFiles.Where(x => !File.Exists(x)).ToList();
        var missingEpisodes = episodeFiles.Where(x => !File.Exists(x)).ToList();
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(ct);
        await using var integrityCommand = connection.CreateCommand();
        integrityCommand.CommandText = "PRAGMA integrity_check;";
        var integrity = new List<string>();
        await using (var reader = await integrityCommand.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) integrity.Add(reader.GetString(0));
        var integrityOk = integrity.Count == 1 && integrity[0].Equals("ok", StringComparison.OrdinalIgnoreCase);
        var summary = $"SQLite integrity: {(integrityOk ? "OK" : "CHECK REQUIRED")}; missing movie files: {missingMovies.Count}; missing episode files: {missingEpisodes.Count}. No files were changed.";
        var details = JsonSerializer.Serialize(new { integrity, missingMovies, missingEpisodes });
        var run = new MaintenanceRun { JobKey = "SafeLibraryAudit", Status = integrityOk ? "Completed" : "Warning", Summary = summary, DetailsJson = details, StartedUtc = started, CompletedUtc = DateTime.UtcNow };
        db.MaintenanceRuns.Add(run);
        if (!integrityOk || missingMovies.Count + missingEpisodes.Count > 0)
            db.CommandCenterEvents.Add(new CommandCenterEvent { Severity = integrityOk ? "Warning" : "Error", Area = "Maintenance", Message = summary });
        await db.SaveChangesAsync(ct);
        return (run.Id, summary);
    }

    public async Task<IReadOnlyList<RecommendationResult>> GetRecommendationGraphAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var edges = await db.CinemaRecommendationEdges.AsNoTracking().Where(x => x.ProfileId == profileId).OrderByDescending(x => x.Score).Take(200).ToListAsync(ct);
        var ids = edges.Select(x => x.TargetMovieId).Distinct().ToList();
        var titles = await db.Movies.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.TitleLocalized ?? x.TitleOriginal, ct);
        return edges.Where(x => titles.ContainsKey(x.TargetMovieId)).Select(x => new RecommendationResult(x.SourceMovieId, x.TargetMovieId, titles[x.TargetMovieId], x.Score,
            JsonSerializer.Deserialize<string[]>(x.ReasonsJson) ?? [])).ToList();
    }

    private static HashSet<string> ParseGenres(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return (JsonSerializer.Deserialize<string[]>(json) ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase); }
        catch (JsonException) { return []; }
    }

    private static string NormalizeCurrency(string? value)
    {
        var code = (value ?? "USD").Trim().ToUpperInvariant();
        if (code.Length != 3 || code.Any(c => !char.IsAsciiLetter(c))) throw new ArgumentException("Currency must be a 3-letter ISO code.");
        return code;
    }
}

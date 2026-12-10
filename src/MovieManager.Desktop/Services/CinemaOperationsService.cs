using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;

namespace MovieManager.Desktop.Services;

public sealed record MovieChoice(int Id, string Title);
public sealed record CollectionChoice(int Id, string Name);
public sealed record CatalogChoice(int Id, string Title, string CatalogType);
public sealed record CatalogRelationshipRow(long Id, string SourceTitle, string SourceCatalogType, string TargetTitle, string TargetCatalogType, string RelationshipType, double Confidence);
public sealed record CollectionComparisonRow(int MovieId, string Title, int? Year, bool InFirst, bool InSecond);
public sealed record AcquisitionQueueRow(long Id, string Title, int? Year, string Status, string Priority,
    string? PreferredEdition, decimal? TargetPrice, string? CurrencyCode, DateTime CreatedUtc, string? Notes);
public sealed record LendingRow(long Id, string MediaTitle, string Borrower, DateTime LentUtc,
    DateTime? DueUtc, string Status, string? Notes);
public sealed record MovieFileChoice(int Id, string Title, string Path);
public sealed record ArchiveMapRow(string DriveCode, string? ContainerType, string? ContainerCode, string InventoryNumber, string ItemTitle, string? SlotLabel);
public sealed record DriveInventoryRow(int Id, string Code, string Name, string DeviceType,
    string? RootPath, long? CapacityBytes, bool IsOnline, long? FreeBytes, DateTime? LastCheckedUtc);
public sealed record ImportPreviewResult(int RecordsRead, int RecordsMatched, int RecordsImported,
    int RecordsSkipped, IReadOnlyList<string> Messages);

/// <summary>Operational workflows for acquisition, offline archive inventory, lending and portable catalogue exchange.</summary>
public sealed class CinemaOperationsService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<IReadOnlyList<MovieChoice>> GetMovieChoicesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.Movies.AsNoTracking().OrderBy(x => x.TitleLocalized ?? x.TitleOriginal)
            .Select(x => new { x.Id, Title = x.TitleLocalized ?? x.TitleOriginal }).ToListAsync(ct);
        return rows.Select(x => new MovieChoice(x.Id, x.Title)).ToList();
    }

    public async Task<IReadOnlyList<CatalogChoice>> GetCatalogChoicesAsync(string catalogType, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return catalogType switch
        {
            "Movie" => await db.Movies.AsNoTracking().OrderBy(x => x.TitleOriginal)
                .Select(x => new CatalogChoice(x.Id, x.TitleLocalized ?? x.TitleOriginal, "Movie")).ToListAsync(ct),
            "Series" => await db.TvSeries.AsNoTracking().OrderBy(x => x.TitleOriginal)
                .Select(x => new CatalogChoice(x.Id, x.TitleLocalized ?? x.TitleOriginal, "Series")).ToListAsync(ct),
            "Episode" => await (from episode in db.Episodes.AsNoTracking()
                                join season in db.Seasons.AsNoTracking() on episode.SeasonId equals season.Id
                                join series in db.TvSeries.AsNoTracking() on season.TvSeriesId equals series.Id
                                orderby series.TitleOriginal, season.SeasonNumber, episode.EpisodeNumber
                                select new CatalogChoice(episode.Id,
                                    (series.TitleLocalized ?? series.TitleOriginal) + " · S" + season.SeasonNumber + "E" + episode.EpisodeNumber,
                                    "Episode")).ToListAsync(ct),
            _ => throw new ArgumentOutOfRangeException(nameof(catalogType), "Supported catalogue types are Movie, Series and Episode.")
        };
    }

    public async Task AddCatalogRelationshipAsync(string sourceType, int sourceId, string targetType, int targetId,
        string relationshipType, string? notes, CancellationToken ct = default)
    {
        var supported = new[] { "Movie", "Series", "Episode" };
        if (!supported.Contains(sourceType, StringComparer.Ordinal) || !supported.Contains(targetType, StringComparer.Ordinal))
            throw new ArgumentException("Unsupported catalogue type.");
        if (sourceType == targetType && sourceId == targetId)
            throw new InvalidOperationException("A catalogue item cannot be related to itself.");
        var allowed = new[] { "Related", "Sequel", "Prequel", "SpinOff", "Remake", "Reboot", "BasedOn", "Adaptation", "SharedUniverse", "MovieAdaptation", "SeriesAdaptation" };
        if (!allowed.Contains(relationshipType, StringComparer.Ordinal))
            throw new ArgumentException("Unsupported relationship type.");
        await using var db = DatabaseBootstrapper.CreateContext();
        async Task<bool> ExistsAsync(string type, int id) => type switch
        {
            "Movie" => await db.Movies.AnyAsync(x => x.Id == id, ct),
            "Series" => await db.TvSeries.AnyAsync(x => x.Id == id, ct),
            "Episode" => await db.Episodes.AnyAsync(x => x.Id == id, ct),
            _ => false
        };
        if (!await ExistsAsync(sourceType, sourceId) || !await ExistsAsync(targetType, targetId))
            throw new InvalidOperationException("Source or target catalogue item was not found.");
        var exists = await db.CatalogRelationships.AnyAsync(x => x.SourceCatalogType == sourceType &&
            x.SourceCatalogId == sourceId && x.TargetCatalogType == targetType &&
            x.TargetCatalogId == targetId && x.RelationshipType == relationshipType, ct);
        if (exists) return;
        db.CatalogRelationships.Add(new CatalogRelationship
        {
            SourceCatalogType = sourceType, SourceCatalogId = sourceId,
            TargetCatalogType = targetType, TargetCatalogId = targetId,
            RelationshipType = relationshipType, Source = "User", Confidence = 1,
            Notes = Clean(notes), CreatedUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CollectionChoice>> GetCollectionChoicesAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.MovieCollections.AsNoTracking().Where(x => x.OwnerProfileId == profileId)
            .OrderBy(x => x.Name).Select(x => new CollectionChoice(x.Id, x.Name)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<CollectionComparisonRow>> CompareCollectionsAsync(int profileId, int firstId, int secondId,
        CancellationToken ct = default)
    {
        if (firstId == secondId) throw new InvalidOperationException("Choose two different collections.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var validIds = await db.MovieCollections.AsNoTracking()
            .Where(x => x.OwnerProfileId == profileId && (x.Id == firstId || x.Id == secondId))
            .Select(x => x.Id).ToListAsync(ct);
        if (validIds.Count != 2) throw new InvalidOperationException("One or both collections are not owned by the active profile.");
        var firstMovies = await db.CollectionMovies.AsNoTracking().Where(x => x.MovieCollectionId == firstId)
            .Select(x => x.MovieId).ToListAsync(ct);
        var secondMovies = await db.CollectionMovies.AsNoTracking().Where(x => x.MovieCollectionId == secondId)
            .Select(x => x.MovieId).ToListAsync(ct);
        var allIds = firstMovies.Concat(secondMovies).Distinct().ToArray();
        var movies = await db.Movies.AsNoTracking().Where(x => allIds.Contains(x.Id))
            .Select(x => new { x.Id, Title = x.TitleLocalized ?? x.TitleOriginal, x.ReleaseYear }).ToListAsync(ct);
        var a = firstMovies.ToHashSet(); var b = secondMovies.ToHashSet();
        return movies.Select(x => new CollectionComparisonRow(x.Id, x.Title, x.ReleaseYear, a.Contains(x.Id), b.Contains(x.Id)))
            .OrderByDescending(x => x.InFirst != x.InSecond).ThenBy(x => x.Title).ToList();
    }

    public async Task<IReadOnlyList<AcquisitionQueueRow>> GetAcquisitionQueueAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await (from request in db.MovieAcquisitionRequests.AsNoTracking()
                      join movie in db.Movies.AsNoTracking() on request.MovieId equals movie.Id
                      where request.ProfileId == profileId
                      orderby request.Status == "Acquired", request.Priority == "High" ? 0 : request.Priority == "Normal" ? 1 : 2, request.CreatedUtc descending
                      select new AcquisitionQueueRow(request.Id, movie.TitleLocalized ?? movie.TitleOriginal,
                          movie.ReleaseYear, request.Status, request.Priority, request.PreferredEdition,
                          request.TargetPrice, request.CurrencyCode, request.CreatedUtc, request.Notes))
            .Take(500).ToListAsync(ct);
    }

    public async Task AddAcquisitionRequestAsync(int profileId, int movieId, string priority,
        string? edition, decimal? targetPrice, string? currency, string? notes, CancellationToken ct = default)
    {
        if (profileId <= 0) throw new ArgumentException("An active profile is required.");
        if (targetPrice < 0) throw new ArgumentOutOfRangeException(nameof(targetPrice));
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.Movies.AnyAsync(x => x.Id == movieId, ct)) throw new InvalidOperationException("Movie not found.");
        var exists = await db.MovieAcquisitionRequests.AnyAsync(x => x.ProfileId == profileId && x.MovieId == movieId && x.Status != "Acquired", ct);
        if (exists) throw new InvalidOperationException("This movie is already in the active acquisition queue.");
        db.MovieAcquisitionRequests.Add(new MovieAcquisitionRequest
        {
            ProfileId = profileId, MovieId = movieId, Priority = NormalizePriority(priority),
            PreferredEdition = Clean(edition), TargetPrice = targetPrice,
            CurrencyCode = string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant(),
            Notes = Clean(notes)
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateAcquisitionStatusAsync(long id, int profileId, string status, CancellationToken ct = default)
    {
        var allowed = new[] { "Wanted", "Researching", "Ordered", "Acquired", "Cancelled" };
        if (!allowed.Contains(status, StringComparer.Ordinal)) throw new ArgumentOutOfRangeException(nameof(status));
        await using var db = DatabaseBootstrapper.CreateContext();
        var row = await db.MovieAcquisitionRequests.FirstOrDefaultAsync(x => x.Id == id && x.ProfileId == profileId, ct)
            ?? throw new InvalidOperationException("Acquisition request not found.");
        row.Status = status;
        row.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<LendingRow>> GetLendingAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movieRows = await (from loan in db.MediaLendingRecords.AsNoTracking()
                               join file in db.MovieFiles.AsNoTracking() on loan.MovieFileId equals (int?)file.Id
                               join movie in db.Movies.AsNoTracking() on file.MovieId equals movie.Id
                               where loan.ProfileId == profileId
                               select new LendingRow(loan.Id, movie.TitleLocalized ?? movie.TitleOriginal,
                                   loan.BorrowerName, loan.LentUtc, loan.DueUtc, loan.Status, loan.Notes)).ToListAsync(ct);
        var episodeRows = await (from loan in db.MediaLendingRecords.AsNoTracking()
                                 join file in db.EpisodeFiles.AsNoTracking() on loan.EpisodeFileId equals (int?)file.Id
                                 join episode in db.Episodes.AsNoTracking() on file.EpisodeId equals episode.Id
                                 join season in db.Seasons.AsNoTracking() on episode.SeasonId equals season.Id
                                 join series in db.TvSeries.AsNoTracking() on season.TvSeriesId equals series.Id
                                 where loan.ProfileId == profileId
                                 select new LendingRow(loan.Id, series.TitleOriginal + " · S" + season.SeasonNumber + "E" + episode.EpisodeNumber,
                                     loan.BorrowerName, loan.LentUtc, loan.DueUtc, loan.Status, loan.Notes)).ToListAsync(ct);
        return movieRows.Concat(episodeRows).OrderByDescending(x => x.LentUtc).Take(500).ToList();
    }

    public async Task AddMovieLendingAsync(int profileId, int movieFileId, string borrower, DateTime? dueUtc,
        string? contactNote, string? notes, CancellationToken ct = default)
    {
        if (profileId <= 0) throw new ArgumentException("An active profile is required.");
        if (string.IsNullOrWhiteSpace(borrower)) throw new ArgumentException("Borrower name is required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.MovieFiles.AnyAsync(x => x.Id == movieFileId, ct)) throw new InvalidOperationException("Movie file not found.");
        db.MediaLendingRecords.Add(new MediaLendingRecord
        {
            ProfileId = profileId, MovieFileId = movieFileId, BorrowerName = borrower.Trim(),
            DueUtc = dueUtc?.ToUniversalTime(), ContactNote = Clean(contactNote), Notes = Clean(notes)
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task ReturnLendingAsync(long id, int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var loan = await db.MediaLendingRecords.FirstOrDefaultAsync(x => x.Id == id && x.ProfileId == profileId, ct)
            ?? throw new InvalidOperationException("Lending record not found.");
        if (loan.Status == "Returned") return;
        loan.Status = "Returned";
        loan.ReturnedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<MovieFileChoice>> GetMovieFilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await (from file in db.MovieFiles.AsNoTracking()
                          join movie in db.Movies.AsNoTracking() on file.MovieId equals movie.Id
                          orderby movie.TitleOriginal
                          select new { file.Id, Title = (movie.TitleLocalized ?? movie.TitleOriginal) + " — " + (file.Resolution ?? "Unknown"), file.FilePath })
            .ToListAsync(ct);
        return rows.Select(x => new MovieFileChoice(x.Id, x.Title, x.FilePath)).ToList();
    }

    public async Task RegisterStorageUnitAsync(string code, string name, string deviceType, string rootPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(rootPath))
            throw new ArgumentException("Drive code, name and root path are required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var normalizedCode = code.Trim().ToUpperInvariant();
        if (await db.ArchiveStorageUnits.AnyAsync(x => x.Code == normalizedCode, ct))
            throw new InvalidOperationException("A storage unit with this code already exists.");
        db.ArchiveStorageUnits.Add(new ArchiveStorageUnit
        {
            Code = normalizedCode, Name = name.Trim(), DeviceType = string.IsNullOrWhiteSpace(deviceType) ? "ExternalHdd" : deviceType.Trim(),
            RootPath = Path.GetFullPath(rootPath.Trim()), IsActive = true
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateStorageRootAsync(int storageUnitId, string rootPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) throw new ArgumentException("Root path is required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var unit = await db.ArchiveStorageUnits.FirstOrDefaultAsync(x => x.Id == storageUnitId, ct)
            ?? throw new InvalidOperationException("Storage unit not found.");
        unit.RootPath = Path.GetFullPath(rootPath.Trim());
        await db.SaveChangesAsync(ct);
    }

    public async Task RefreshDrivePresenceAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var units = await db.ArchiveStorageUnits.ToListAsync(ct);
        foreach (var unit in units)
        {
            var path = unit.RootPath;
            var online = !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);
            long? free = null, total = unit.CapacityBytes;
            if (online)
            {
                try
                {
                    var root = Path.GetPathRoot(Path.GetFullPath(path!));
                    var drive = DriveInfo.GetDrives().FirstOrDefault(x =>
                        string.Equals(x.Name, root, StringComparison.OrdinalIgnoreCase));
                    if (drive?.IsReady == true) { free = drive.AvailableFreeSpace; total = drive.TotalSize; }
                }
                catch (IOException) { online = false; }
                catch (UnauthorizedAccessException) { online = false; }
            }
            var presence = await db.ArchiveDrivePresences.FirstOrDefaultAsync(x => x.StorageUnitId == unit.Id, ct);
            if (presence is null)
            {
                presence = new ArchiveDrivePresence { StorageUnitId = unit.Id };
                db.ArchiveDrivePresences.Add(presence);
            }
            presence.LastKnownRootPath = path ?? presence.LastKnownRootPath;
            presence.IsOnline = online;
            presence.FreeBytes = free;
            presence.TotalBytes = total;
            presence.LastCheckedUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<DriveInventoryRow>> GetDriveInventoryAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await (from unit in db.ArchiveStorageUnits.AsNoTracking()
                      join presence in db.ArchiveDrivePresences.AsNoTracking() on unit.Id equals presence.StorageUnitId into presenceGroup
                      from presence in presenceGroup.DefaultIfEmpty()
                      orderby unit.Code
                      select new DriveInventoryRow(unit.Id, unit.Code, unit.Name, unit.DeviceType,
                          unit.RootPath, unit.CapacityBytes, presence != null && presence.IsOnline,
                          presence == null ? null : presence.FreeBytes,
                          presence == null ? null : presence.LastCheckedUtc))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ArchiveMapRow>> GetArchiveMapAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movieRows = await (from location in db.ArchiveItemLocations.AsNoTracking()
                               where location.MovieFileId != null
                               join unit in db.ArchiveStorageUnits.AsNoTracking() on location.StorageUnitId equals unit.Id
                               join file in db.MovieFiles.AsNoTracking() on location.MovieFileId equals (int?)file.Id
                               join movie in db.Movies.AsNoTracking() on file.MovieId equals movie.Id
                               join container in db.ArchiveContainers.AsNoTracking() on location.ContainerId equals (int?)container.Id into containers
                               from container in containers.DefaultIfEmpty()
                               select new ArchiveMapRow(unit.Code, container == null ? null : container.ContainerType,
                                   container == null ? null : container.Code, location.InventoryNumber,
                                   movie.TitleLocalized ?? movie.TitleOriginal, location.SlotLabel)).ToListAsync(ct);
        var episodeRows = await (from location in db.ArchiveItemLocations.AsNoTracking()
                                 where location.EpisodeFileId != null
                                 join unit in db.ArchiveStorageUnits.AsNoTracking() on location.StorageUnitId equals unit.Id
                                 join file in db.EpisodeFiles.AsNoTracking() on location.EpisodeFileId equals (int?)file.Id
                                 join episode in db.Episodes.AsNoTracking() on file.EpisodeId equals episode.Id
                                 join season in db.Seasons.AsNoTracking() on episode.SeasonId equals season.Id
                                 join series in db.TvSeries.AsNoTracking() on season.TvSeriesId equals series.Id
                                 join container in db.ArchiveContainers.AsNoTracking() on location.ContainerId equals (int?)container.Id into containers
                                 from container in containers.DefaultIfEmpty()
                                 select new ArchiveMapRow(unit.Code, container == null ? null : container.ContainerType,
                                     container == null ? null : container.Code, location.InventoryNumber,
                                     (series.TitleLocalized ?? series.TitleOriginal) + " · S" + season.SeasonNumber + "E" + episode.EpisodeNumber,
                                     location.SlotLabel)).ToListAsync(ct);
        return movieRows.Concat(episodeRows).OrderBy(x => x.DriveCode)
            .ThenBy(x => x.ContainerCode).ThenBy(x => x.InventoryNumber).ToList();
    }

    public async Task ExportArchiveInventoryCsvAsync(string outputPath, CancellationToken ct = default)
    {
        var rows = await GetArchiveMapAsync(ct);
        var sb = new StringBuilder("DriveCode,ContainerType,ContainerCode,InventoryNumber,ItemTitle,SlotLabel\r\n");
        foreach (var r in rows)
            sb.AppendLine(string.Join(",", new[] { r.DriveCode, r.ContainerType ?? "", r.ContainerCode ?? "",
                r.InventoryNumber, r.ItemTitle, r.SlotLabel ?? "" }.Select(Csv)));
        await File.WriteAllTextAsync(outputPath, sb.ToString(), new UTF8Encoding(true), ct);
        await RecordExportAsync("ArchiveInventoryCsv", outputPath, rows.Count, ct);
    }

    public async Task ExportOfflineCatalogAsync(string outputPath, CancellationToken ct = default)
    {
        var drives = await GetDriveInventoryAsync(ct);
        var locations = await GetArchiveMapAsync(ct);
        var sb = new StringBuilder();
        sb.AppendLine("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>MovieManager Offline Archive Catalog</title>");
        sb.AppendLine("<style>body{font:15px Segoe UI,Arial;background:#10131c;color:#eef2ff;margin:32px}table{border-collapse:collapse;width:100%;margin:16px 0}td,th{padding:10px;border:1px solid #343b4d;text-align:left}th{background:#242b3c}input{padding:10px;width:min(500px,90%);border-radius:8px}</style>");
        sb.AppendLine("<h1>MovieManager · Offline Archive Catalog</h1><p>Generated " + DateTime.UtcNow.ToString("u") + " UTC</p><input id=\"q\" placeholder=\"Search title, inventory number or drive\" oninput=\"f()\">");
        sb.AppendLine("<h2>Drives</h2><table><thead><tr><th>Code</th><th>Name</th><th>Status at export</th><th>Capacity</th><th>Root</th></tr></thead><tbody>");
        foreach (var d in drives)
            sb.AppendLine($"<tr><td>{Html(d.Code)}</td><td>{Html(d.Name)}</td><td>{(d.IsOnline ? "Online" : "Offline / not checked")}</td><td>{(d.CapacityBytes.HasValue ? (d.CapacityBytes.Value / 1073741824d).ToString("N1") + " GB" : "—")}</td><td>{Html(d.RootPath ?? "")}</td></tr>");
        sb.AppendLine("</tbody></table><h2>Inventory</h2><table id=\"inventory\"><thead><tr><th>Inventory #</th><th>Title</th><th>Drive</th><th>Container</th><th>Slot</th></tr></thead><tbody>");
        foreach (var row in locations)
            sb.AppendLine($"<tr><td>{Html(row.InventoryNumber)}</td><td>{Html(row.ItemTitle)}</td><td>{Html(row.DriveCode)}</td><td>{Html(row.ContainerCode ?? "")}</td><td>{Html(row.SlotLabel ?? "")}</td></tr>");
        sb.AppendLine("</tbody></table><script>function f(){let q=document.getElementById('q').value.toLowerCase();document.querySelectorAll('#inventory tbody tr').forEach(r=>r.style.display=r.innerText.toLowerCase().includes(q)?'':'none')}</script></html>");
        await File.WriteAllTextAsync(outputPath, sb.ToString(), new UTF8Encoding(true), ct);
        await RecordExportAsync("OfflineHtmlCatalog", outputPath, locations.Count, ct);
    }

    public async Task ExportCinemaDiaryCsvAsync(int profileId, string outputPath, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await (from entry in db.FilmJournalEntries.AsNoTracking()
                          join movie in db.Movies.AsNoTracking() on entry.MovieId equals movie.Id
                          where entry.ProfileId == profileId
                          orderby entry.WatchedAtUtc descending
                          select new
                          {
                              Title = movie.TitleLocalized ?? movie.TitleOriginal,
                              Year = movie.ReleaseYear,
                              entry.WatchedAtUtc,
                              entry.Headline,
                              entry.ReviewText,
                              entry.PersonalRating,
                              entry.Tags,
                              entry.ContainsSpoilers
                          }).ToListAsync(ct);
        var sb = new StringBuilder("Title,Year,WatchedAtUtc,Headline,Review,PersonalRating,Tags,ContainsSpoilers\r\n");
        foreach (var row in rows)
            sb.AppendLine(string.Join(",", new[]
            {
                row.Title, row.Year?.ToString(CultureInfo.InvariantCulture) ?? "",
                row.WatchedAtUtc?.ToString("O") ?? "", row.Headline ?? "", row.ReviewText,
                row.PersonalRating?.ToString(CultureInfo.InvariantCulture) ?? "", row.Tags ?? "",
                row.ContainsSpoilers.ToString()
            }.Select(Csv)));
        await File.WriteAllTextAsync(outputPath, sb.ToString(), new UTF8Encoding(true), ct);
        await RecordExportAsync("CinemaDiaryCsv", outputPath, rows.Count, ct);
    }

    public async Task ExportDriveInventoryCsvAsync(string outputPath, CancellationToken ct = default)
    {
        var rows = await GetDriveInventoryAsync(ct);
        var sb = new StringBuilder("Code,Name,DeviceType,RootPath,CapacityBytes,IsOnline,FreeBytes,LastCheckedUtc");
        foreach (var r in rows)
            sb.AppendLine(string.Join(",", new[] { r.Code, r.Name, r.DeviceType, r.RootPath ?? "",
                r.CapacityBytes?.ToString(CultureInfo.InvariantCulture) ?? "", r.IsOnline.ToString(),
                r.FreeBytes?.ToString(CultureInfo.InvariantCulture) ?? "", r.LastCheckedUtc?.ToString("O") ?? "" }.Select(Csv)));
        await File.WriteAllTextAsync(outputPath, sb.ToString(), new UTF8Encoding(true), ct);
        await RecordExportAsync("DriveInventoryCsv", outputPath, rows.Count, ct);
    }

    public async Task<ImportPreviewResult> ImportWatchHistoryCsvAsync(string path, int profileId, string provider, bool commit,
        CancellationToken ct = default)
    {
        if (profileId <= 0) throw new ArgumentException("An active profile is required.");
        provider = provider is "Trakt" or "Letterboxd" ? provider : "Letterboxd";
        var csvText = await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
        var records = ParseCsv(csvText);
        if (records.Count < 2) throw new InvalidDataException("CSV contains no data rows.");
        var headers = records[0].Select((x, i) => (Name: x.Trim(), Index: i))
            .ToDictionary(x => x.Name, x => x.Index, StringComparer.OrdinalIgnoreCase);
        var nameIndex = headers.TryGetValue("Name", out var ni) ? ni :
            headers.TryGetValue("Title", out var ti) ? ti : -1;
        if (nameIndex < 0)
            throw new InvalidDataException("CSV must contain a 'Name' or 'Title' column.");
        var yearIndex = headers.TryGetValue("Year", out var yi) ? yi : -1;
        var watchedIndex = headers.TryGetValue("Watched Date", out var wi) ? wi :
            headers.TryGetValue("Watched At", out var wa) ? wa :
            headers.TryGetValue("Date", out var di) ? di : -1;
        var ratingIndex = headers.TryGetValue("Rating", out var ri) ? ri :
            headers.TryGetValue("User Rating", out var ur) ? ur : -1;
        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = await db.Movies.AsNoTracking().ToListAsync(ct);
        var messages = new List<string>();
        var imported = 0; var matched = 0; var skipped = 0;
        foreach (var cells in records.Skip(1).Where(row => row.Any(cell => !string.IsNullOrWhiteSpace(cell))))
        {
            ct.ThrowIfCancellationRequested();
            string Cell(int index) => index >= 0 && index < cells.Count ? cells[index].Trim() : "";
            var title = Cell(nameIndex);
            if (string.IsNullOrWhiteSpace(title)) { skipped++; continue; }
            int? year = yearIndex >= 0 && int.TryParse(Cell(yearIndex), out var y) ? y : null;
            var candidates = movies.Where(x => string.Equals(x.TitleOriginal, title, StringComparison.OrdinalIgnoreCase)
                || string.Equals(x.TitleLocalized, title, StringComparison.OrdinalIgnoreCase)).ToList();
            var movie = candidates.FirstOrDefault(x => !year.HasValue || x.ReleaseYear == year) ?? (candidates.Count == 1 ? candidates[0] : null);
            if (movie is null) { skipped++; if (messages.Count < 20) messages.Add($"No unique match: {title} ({year?.ToString() ?? "year unknown"})"); continue; }
            matched++;
            if (!commit) continue;
            if (watchedIndex < 0 || !DateTimeOffset.TryParse(Cell(watchedIndex), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var parsed))
            {
                skipped++;
                if (messages.Count < 20) messages.Add($"No watched date: {title}");
                continue;
            }
            var watched = parsed.UtcDateTime;
            double? rating = ratingIndex >= 0 && double.TryParse(Cell(ratingIndex), NumberStyles.Number, CultureInfo.InvariantCulture, out var r)
                ? Math.Clamp(r, 0, 5) * 2 : null;
            var exists = await db.WatchHistory.AnyAsync(x => x.ProfileId == profileId && x.MovieId == movie.Id && x.WatchedAtUtc == watched, ct);
            if (!exists)
            {
                var history = new WatchHistory { ProfileId = profileId, MovieId = movie.Id, WatchedAtUtc = watched, Rating = rating, Notes = "Imported from " + provider + " CSV" };
                db.WatchHistory.Add(history);
                var payload = await SyncDomainJournal.SnapshotAsync(db, history, ct);
                await SyncDomainJournal.RecordAsync(db, "WatchHistory",
                    SyncDomainJournal.WatchHistoryKey(payload), "Upsert", payload, ct);
                imported++;
            }
        }
        if (commit) await db.SaveChangesAsync(ct);
        db.ExternalImportRuns.Add(new ExternalImportRun
        {
            ProfileId = profileId, Provider = provider, Operation = "Import",
            SourceFile = Path.GetFileName(path), RecordsRead = records.Count - 1, RecordsMatched = matched,
            RecordsImported = imported, RecordsSkipped = skipped,
            Status = commit ? "Completed" : "Previewed",
            DetailsJson = JsonSerializer.Serialize(messages, JsonOptions),
            CompletedUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
        return new ImportPreviewResult(records.Count - 1, matched, imported, skipped, messages);
    }

    private static async Task RecordExportAsync(string provider, string path, int count, CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        db.ExternalImportRuns.Add(new ExternalImportRun
        {
            Provider = provider, Operation = "Export", SourceFile = Path.GetFileName(path),
            RecordsRead = count, RecordsMatched = count, RecordsImported = 0, RecordsSkipped = 0,
            Status = "Completed", CompletedUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    private static string NormalizePriority(string value) => value is "Low" or "High" ? value : "Normal";
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string Html(string value) => System.Net.WebUtility.HtmlEncode(value);
    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

    private static IReadOnlyList<IReadOnlyList<string>> ParseCsv(string text)
    {
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else quoted = !quoted;
            }
            else if (ch == ',' && !quoted)
            {
                row.Add(cell.ToString());
                cell.Clear();
            }
            else if ((ch == '\r' || ch == '\n') && !quoted)
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString());
                cell.Clear();
                if (row.Any(value => !string.IsNullOrWhiteSpace(value))) rows.Add(row);
                row = new List<string>();
            }
            else cell.Append(ch);
        }
        row.Add(cell.ToString());
        if (row.Any(value => !string.IsNullOrWhiteSpace(value))) rows.Add(row);
        if (quoted) throw new InvalidDataException("CSV contains an unterminated quoted field.");
        return rows;
    }
}

using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Desktop.Services;

public sealed record ChoiceItem(int Id, string Label);
public sealed record EditionChoice(int Id, string Label);
public sealed record CharacterRow(int Id, string English, string? Persian, int Appearances);
public sealed record CharacterDetails(int Id, string English, string? Persian, string? BioEnglish, string? BioPersian);
public sealed record AwardRow(string Recipient, string Organization, string Year, string Category, string Result, string Source);
public sealed record LocationRow(int Id, string English, string? Persian, string? City, string? Country, double? Latitude, double? Longitude, int MovieCount, int SeriesCount);
public sealed record BookmarkRow(int Id, string Owner, string FileName, double PositionSeconds, string Category, string? Note, DateTime CreatedUtc, int? MovieId, int? EpisodeId, int MediaFileId, bool IsEpisode);
public sealed record GraphEdge(string SourceType, string Source, string Relationship, string TargetType, string Target, string Provenance);

public sealed class CinemaArchiveSuiteService
{
    public async Task<List<ChoiceItem>> GetMoviesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.Movies.AsNoTracking().OrderBy(x => x.TitleOriginal)
            .Select(x => new ChoiceItem(x.Id, (x.TitleLocalized ?? x.TitleOriginal) + (x.ReleaseYear.HasValue ? $" ({x.ReleaseYear})" : "")))
            .ToListAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetSeriesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.TvSeries.AsNoTracking().OrderBy(x => x.TitleOriginal)
            .Select(x => new ChoiceItem(x.Id, x.TitleLocalized ?? x.TitleOriginal)).ToListAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetMovieFilesForMovieAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.MovieFiles.AsNoTracking().Where(x => x.MovieId == movieId).OrderBy(x => x.FilePath)
            .Select(x => new ChoiceItem(x.Id, x.FilePath)).ToListAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetPeopleAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.People.AsNoTracking().OrderBy(x => x.Name)
            .Select(x => new ChoiceItem(x.Id, x.NameLocalized ?? x.Name)).ToListAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetMovieFilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.MovieFiles.AsNoTracking().OrderBy(x => x.FilePath)
            .Select(x => new ChoiceItem(x.Id, x.Movie!.TitleOriginal + " · " + x.FilePath)).ToListAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetEpisodeChoicesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.Episodes.AsNoTracking().OrderBy(x => x.Season!.TvSeries!.TitleOriginal).ThenBy(x => x.Season!.SeasonNumber).ThenBy(x => x.EpisodeNumber)
            .Select(x => new ChoiceItem(x.Id, x.Season!.TvSeries!.TitleOriginal + " · S" + x.Season.SeasonNumber + "E" + x.EpisodeNumber)).ToListAsync(ct);
    }

    public async Task<List<EditionChoice>> GetMovieVersionsAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.MovieVersions.AsNoTracking().Where(x => x.MovieId == movieId).OrderBy(x => x.Label)
            .Select(x => new EditionChoice(x.Id, x.Label + (x.Edition == null ? "" : " · " + x.Edition))).ToListAsync(ct);
    }

    public async Task AssignMovieFileToVersionAsync(int movieId, int fileId, int versionId, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var file = await db.MovieFiles.FirstOrDefaultAsync(x => x.Id == fileId && x.MovieId == movieId, ct)
            ?? throw new InvalidOperationException("Selected media file does not belong to the selected movie.");
        var versionExists = await db.MovieVersions.AnyAsync(x => x.Id == versionId && x.MovieId == movieId, ct);
        if (!versionExists) throw new InvalidOperationException("Selected edition does not belong to the selected movie.");
        file.MovieVersionId = versionId;
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetEpisodeFilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.EpisodeFiles.AsNoTracking().OrderBy(x => x.FilePath)
            .Select(x => new ChoiceItem(x.Id, x.Episode!.Season!.TvSeries!.TitleOriginal + " · S" + x.Episode.Season.SeasonNumber + "E" + x.Episode.EpisodeNumber + " · " + x.FilePath)).ToListAsync(ct);
    }

    public async Task<List<CharacterRow>> GetCharactersAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.Characters.AsNoTracking().OrderBy(x => x.NameEnglish)
            .Select(x => new CharacterRow(x.Id, x.NameEnglish, x.NamePersian,
                db.CharacterAppearances.Count(a => a.CharacterId == x.Id))).ToListAsync(ct);
    }

    public async Task<CharacterDetails?> GetCharacterDetailsAsync(int id, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.Characters.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new CharacterDetails(x.Id, x.NameEnglish, x.NamePersian, x.BiographyEnglish, x.BiographyPersian)).FirstOrDefaultAsync(ct);
    }

    public async Task DeleteCharacterAsync(int id, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var row = await db.Characters.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is not null) { db.Characters.Remove(row); await db.SaveChangesAsync(ct); }
    }

    public async Task SaveCharacterAsync(int? id, string english, string? persian, string? bioEn, string? bioFa, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        if (string.IsNullOrWhiteSpace(english)) throw new ArgumentException("English character name is required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        Character entity;
        if (id.HasValue) entity = await db.Characters.FirstAsync(x => x.Id == id.Value, ct);
        else { entity = new Character(); db.Characters.Add(entity); }
        entity.NameEnglish = english.Trim(); entity.NamePersian = NullIfEmpty(persian);
        entity.BiographyEnglish = NullIfEmpty(bioEn); entity.BiographyPersian = NullIfEmpty(bioFa);
        entity.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task AddCharacterAppearanceAsync(int characterId, int movieId, int? personId, string appearanceType, string? notes, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var exists = await db.CharacterAppearances.AnyAsync(x => x.CharacterId == characterId && x.MovieId == movieId && x.EpisodeId == null && x.PersonId == personId && x.AppearanceType == appearanceType, ct);
        if (exists) return;
        db.CharacterAppearances.Add(new CharacterAppearance { CharacterId = characterId, MovieId = movieId, PersonId = personId, AppearanceType = appearanceType, Notes = NullIfEmpty(notes) });
        await db.SaveChangesAsync(ct);
    }

    public async Task AddCharacterEpisodeAppearanceAsync(int characterId, int episodeId, int? personId, string appearanceType, string? notes, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var exists = await db.CharacterAppearances.AnyAsync(x => x.CharacterId == characterId && x.EpisodeId == episodeId && x.MovieId == null && x.PersonId == personId && x.AppearanceType == appearanceType, ct);
        if (!exists) db.CharacterAppearances.Add(new CharacterAppearance { CharacterId = characterId, EpisodeId = episodeId, PersonId = personId, AppearanceType = appearanceType, Notes = NullIfEmpty(notes) });
        await db.SaveChangesAsync(ct);
    }

    public async Task AddCharacterRelationshipAsync(int sourceId, int targetId, string type, string? description, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        if (sourceId == targetId) throw new InvalidOperationException("A character cannot be related to itself.");
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.CharacterRelationships.AnyAsync(x => x.SourceCharacterId == sourceId && x.TargetCharacterId == targetId && x.RelationshipType == type, ct))
            db.CharacterRelationships.Add(new CharacterRelationship { SourceCharacterId = sourceId, TargetCharacterId = targetId, RelationshipType = type, Description = NullIfEmpty(description) });
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<AwardRow>> GetAwardsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var awardSources = await (from a in db.MovieAwardRecords.AsNoTracking()
            join m in db.Movies.AsNoTracking() on a.MovieId equals m.Id
            select new { Award = a, MovieTitle = m.TitleLocalized ?? m.TitleOriginal }).ToListAsync(ct);
        var movieAwards = awardSources.Select(x => new AwardRow(x.MovieTitle, x.Award.AwardOrganization ?? x.Award.AwardText,
            x.Award.Year ?? "", x.Award.Category ?? "", x.Award.IsWinner == true ? "Winner" : x.Award.IsWinner == false ? "Nominee" : "Unknown", x.Award.Provider)).ToList();
        var personAwards = await (from a in db.PersonAwardRecords.AsNoTracking()
            join p in db.People.AsNoTracking() on a.PersonId equals p.Id
            join b in db.AwardBodies.AsNoTracking() on a.AwardBodyId equals b.Id
            select new AwardRow(p.NameLocalized ?? p.Name, b.NameEnglish, a.CeremonyYear, a.Category,
                a.IsWinner ? "Winner" : "Nominee", a.SourceProvider)).ToListAsync(ct);
        return movieAwards.Concat(personAwards).OrderByDescending(x => x.Year).ThenBy(x => x.Organization).ToList();
    }

    public async Task AddPersonAwardAsync(int personId, string organization, string? organizationFa, string year, string category, string? work, bool winner, string? sourceUrl, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        if (string.IsNullOrWhiteSpace(organization) || string.IsNullOrWhiteSpace(year) || string.IsNullOrWhiteSpace(category))
            throw new ArgumentException("Award organization, year and category are required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var name = organization.Trim();
        var body = await db.AwardBodies.FirstOrDefaultAsync(x => x.NameEnglish == name, ct);
        if (body is null) { body = new AwardBody { NameEnglish = name, NamePersian = NullIfEmpty(organizationFa) }; db.AwardBodies.Add(body); await db.SaveChangesAsync(ct); }
        else if (string.IsNullOrWhiteSpace(body.NamePersian) && !string.IsNullOrWhiteSpace(organizationFa)) { body.NamePersian = organizationFa.Trim(); await db.SaveChangesAsync(ct); }
        var workTitle = NullIfEmpty(work);
        var exists = await db.PersonAwardRecords.AnyAsync(x => x.PersonId == personId && x.AwardBodyId == body.Id && x.CeremonyYear == year.Trim() && x.Category == category.Trim() && x.WorkTitle == workTitle, ct);
        if (!exists) db.PersonAwardRecords.Add(new PersonAwardRecord { PersonId = personId, AwardBodyId = body.Id, CeremonyYear = year.Trim(), Category = category.Trim(), WorkTitle = workTitle, IsWinner = winner, SourceUrl = NullIfEmpty(sourceUrl) });
        await db.SaveChangesAsync(ct);
    }

    public async Task AddMovieAwardAsync(int movieId, string organization, string? organizationFa, string awardName, string year, string category, string? recipient, bool? winner, string provider, string? sourceUrl, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        if (string.IsNullOrWhiteSpace(organization) || string.IsNullOrWhiteSpace(awardName) || string.IsNullOrWhiteSpace(year) || string.IsNullOrWhiteSpace(category))
            throw new ArgumentException("Organization, award, year and category are required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var normalizedRecipient = NullIfEmpty(recipient);
        var normalizedProvider = string.IsNullOrWhiteSpace(provider) ? "Manual" : provider.Trim();
        var bodyName = organization.Trim();
        var body = await db.AwardBodies.FirstOrDefaultAsync(x => x.NameEnglish == bodyName, ct);
        if (body is null) { body = new AwardBody { NameEnglish = bodyName, NamePersian = NullIfEmpty(organizationFa) }; db.AwardBodies.Add(body); await db.SaveChangesAsync(ct); }
        else if (string.IsNullOrWhiteSpace(body.NamePersian) && !string.IsNullOrWhiteSpace(organizationFa)) { body.NamePersian = organizationFa.Trim(); await db.SaveChangesAsync(ct); }
        var record = await db.MovieAwardRecords.FirstOrDefaultAsync(x => x.MovieId == movieId && x.Provider == normalizedProvider && x.AwardText == awardName && x.Year == year && x.Category == category && x.Recipient == normalizedRecipient && x.SourceNominationId == null && x.NominationDetail == null && x.NominationOrdinal == 0, ct);
        if (record is null)
        {
            record = new MovieAwardRecord { MovieId = movieId, AwardOrganization = organization, AwardText = awardName, Year = year, Category = category, Recipient = normalizedRecipient, IsWinner = winner, Provider = normalizedProvider, SourceUrl = NullIfEmpty(sourceUrl) };
            db.MovieAwardRecords.Add(record);
            await db.SaveChangesAsync(ct);
        }
        if (!await db.MovieAwardBodyLinks.AnyAsync(x => x.MovieAwardRecordId == record.Id && x.AwardBodyId == body.Id, ct))
            db.MovieAwardBodyLinks.Add(new MovieAwardBodyLink { MovieAwardRecordId = record.Id, AwardBodyId = body.Id });
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<LocationRow>> GetLocationsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.FilmingLocations.AsNoTracking().OrderBy(x => x.CountryCode).ThenBy(x => x.City)
            .Select(x => new LocationRow(x.Id, x.NameEnglish, x.NamePersian, x.City, x.CountryCode, x.Latitude, x.Longitude,
                db.MovieFilmingLocationLinks.Count(l => l.FilmingLocationId == x.Id),
                db.SeriesFilmingLocationLinks.Count(l => l.FilmingLocationId == x.Id))).ToListAsync(ct);
    }

    public async Task<int> AddLocationAsync(string name, string? persian, string? city, string? region, string? country, double? latitude, double? longitude, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Location name is required.");
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180) throw new ArgumentOutOfRangeException(nameof(latitude), "Coordinates are outside valid geographic bounds.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var normalizedCity = NullIfEmpty(city);
        var normalizedCountry = NullIfEmpty(country);
        var existing = await db.FilmingLocations.FirstOrDefaultAsync(x => x.ExternalPlaceId == null && x.NameEnglish == name.Trim() && x.City == normalizedCity && x.CountryCode == normalizedCountry, ct);
        if (existing is not null) return existing.Id;
        var item = new FilmingLocation { NameEnglish = name.Trim(), NamePersian = NullIfEmpty(persian), City = NullIfEmpty(city), Region = NullIfEmpty(region), CountryCode = NullIfEmpty(country)?.ToUpperInvariant(), Latitude = latitude, Longitude = longitude };
        db.FilmingLocations.Add(item); await db.SaveChangesAsync(ct); return item.Id;
    }

    public async Task LinkLocationToMovieAsync(int movieId, int locationId, string? scene, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.MovieFilmingLocationLinks.AnyAsync(x => x.MovieId == movieId && x.FilmingLocationId == locationId, ct))
            db.MovieFilmingLocationLinks.Add(new MovieFilmingLocationLink { MovieId = movieId, FilmingLocationId = locationId, SceneDescription = NullIfEmpty(scene) });
        await db.SaveChangesAsync(ct);
    }

    public async Task LinkLocationToSeriesAsync(int seriesId, int locationId, string? scene, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.SeriesFilmingLocationLinks.AnyAsync(x => x.TvSeriesId == seriesId && x.FilmingLocationId == locationId, ct))
            db.SeriesFilmingLocationLinks.Add(new SeriesFilmingLocationLink { TvSeriesId = seriesId, FilmingLocationId = locationId, SceneDescription = NullIfEmpty(scene) });
        await db.SaveChangesAsync(ct);
    }

    public async Task AddEditionAsync(int movieId, string label, string? edition, int? runtime, string? resolution, string? codec, string? dynamicRange, CancellationToken ct = default)
    {
        await EnsureCinemaArchiveEditPermissionAsync(ct);
        if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException("Edition label is required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var normalizedEdition = NullIfEmpty(edition);
        var exists = await db.MovieVersions.AnyAsync(x => x.MovieId == movieId && x.Label == label.Trim() && x.Edition == normalizedEdition, ct);
        if (!exists) db.MovieVersions.Add(new MovieVersion { MovieId = movieId, Label = label.Trim(), Edition = normalizedEdition, RuntimeMinutes = runtime, Resolution = NullIfEmpty(resolution), VideoCodec = NullIfEmpty(codec), DynamicRange = NullIfEmpty(dynamicRange) });
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<BookmarkRow>> GetBookmarksAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var profileId = ActiveProfileContext.Current?.Id ?? await db.UserProfiles.OrderBy(x => x.Id).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        if (profileId is null) return [];
        var movies = await (from b in db.SceneBookmarks.AsNoTracking().Where(x => x.ProfileId == profileId && x.MovieFileId != null)
            join f in db.MovieFiles.AsNoTracking() on b.MovieFileId equals f.Id
            join m in db.Movies.AsNoTracking() on f.MovieId equals m.Id
            select new BookmarkRow(b.Id, m.TitleLocalized ?? m.TitleOriginal, f.FilePath, b.PositionSeconds, b.Category, b.Note, b.CreatedUtc, m.Id, (int?)null, f.Id, false)).ToListAsync(ct);
        var episodes = await (from b in db.SceneBookmarks.AsNoTracking().Where(x => x.ProfileId == profileId && x.EpisodeFileId != null)
            join f in db.EpisodeFiles.AsNoTracking() on b.EpisodeFileId equals f.Id
            join e in db.Episodes.AsNoTracking() on f.EpisodeId equals e.Id
            join s in db.Seasons.AsNoTracking() on e.SeasonId equals s.Id
            join t in db.TvSeries.AsNoTracking() on s.TvSeriesId equals t.Id
            select new BookmarkRow(b.Id, t.TitleLocalized ?? t.TitleOriginal, f.FilePath, b.PositionSeconds, b.Category, b.Note, b.CreatedUtc, (int?)null, e.Id, f.Id, true)).ToListAsync(ct);
        return movies.Concat(episodes).OrderByDescending(x => x.CreatedUtc).ToList();
    }

    public async Task AddMovieBookmarkAsync(int fileId, double position, string category, string? note, CancellationToken ct = default)
    {
        await EnsureSceneBookmarkEditPermissionAsync(ct);
        if (position < 0 || double.IsNaN(position) || double.IsInfinity(position)) throw new ArgumentOutOfRangeException(nameof(position));
        await using var db = DatabaseBootstrapper.CreateContext();
        var profileId = ActiveProfileContext.Current?.Id ?? await db.UserProfiles.OrderBy(x => x.Id).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        if (profileId is null) throw new InvalidOperationException("Create/select a profile before saving scene bookmarks.");
        var movieFile = await db.MovieFiles.AsNoTracking().Where(x => x.Id == fileId).Select(x => new { x.Id, Runtime = x.Movie!.RuntimeMinutes }).FirstOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Movie file not found.");
        if (movieFile.Runtime is int runtime && position > runtime * 60d) throw new ArgumentOutOfRangeException(nameof(position), "Bookmark position exceeds the movie runtime.");
        db.SceneBookmarks.Add(new SceneBookmark { ProfileId = profileId.Value, MovieFileId = fileId, PositionSeconds = position, Category = category, Note = NullIfEmpty(note) });
        await db.SaveChangesAsync(ct);
    }

    public async Task AddEpisodeBookmarkAsync(int fileId, double position, string category, string? note, CancellationToken ct = default)
    {
        await EnsureSceneBookmarkEditPermissionAsync(ct);
        if (position < 0 || double.IsNaN(position) || double.IsInfinity(position)) throw new ArgumentOutOfRangeException(nameof(position));
        await using var db = DatabaseBootstrapper.CreateContext();
        var profileId = ActiveProfileContext.Current?.Id ?? await db.UserProfiles.OrderBy(x => x.Id).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        if (profileId is null) throw new InvalidOperationException("Create/select a profile before saving scene bookmarks.");
        var episodeFile = await db.EpisodeFiles.AsNoTracking().Where(x => x.Id == fileId).Select(x => new { x.Id, x.DurationMinutes }).FirstOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Episode file not found.");
        if (episodeFile.DurationMinutes is int runtime && position > runtime * 60d) throw new ArgumentOutOfRangeException(nameof(position), "Bookmark position exceeds the episode runtime.");
        db.SceneBookmarks.Add(new SceneBookmark { ProfileId = profileId.Value, EpisodeFileId = fileId, PositionSeconds = position, Category = category, Note = NullIfEmpty(note) });
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteBookmarkAsync(int id, CancellationToken ct = default)
    {
        await EnsureSceneBookmarkEditPermissionAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var profileId = ActiveProfileContext.Current?.Id ?? await db.UserProfiles.OrderBy(x => x.Id).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        var row = await db.SceneBookmarks.FirstOrDefaultAsync(x => x.Id == id && x.ProfileId == profileId, ct);
        if (row is not null) { db.SceneBookmarks.Remove(row); await db.SaveChangesAsync(ct); }
    }

    public async Task<List<GraphEdge>> BuildKnowledgeGraphAsync(string? search, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var edges = new List<GraphEdge>();
        var movies = await db.Movies.AsNoTracking().Select(x => new { x.Id, Title = x.TitleLocalized ?? x.TitleOriginal }).ToListAsync(ct);
        var people = await db.People.AsNoTracking().Select(x => new { x.Id, Name = x.NameLocalized ?? x.Name }).ToListAsync(ct);
        var credits = await db.MovieCredits.AsNoTracking().Select(x => new { x.MovieId, x.PersonId, x.CreditType, x.Job }).ToListAsync(ct);
        var movieMap = movies.ToDictionary(x => x.Id, x => x.Title); var personMap = people.ToDictionary(x => x.Id, x => x.Name);
        foreach (var c in credits)
            if (movieMap.TryGetValue(c.MovieId, out var m) && personMap.TryGetValue(c.PersonId, out var p))
                edges.Add(new GraphEdge("Movie", m, c.Job ?? c.CreditType, "Person", p, "MovieCredits"));
        var relationships = await db.MovieRelationships.AsNoTracking().Select(x => new { x.SourceMovieId, x.TargetMovieId, x.RelationshipType }).ToListAsync(ct);
        foreach (var r in relationships)
            if (movieMap.TryGetValue(r.SourceMovieId, out var a) && movieMap.TryGetValue(r.TargetMovieId, out var b))
                edges.Add(new GraphEdge("Movie", a, r.RelationshipType, "Movie", b, "MovieRelationships"));
        var companies = await (from l in db.MovieProductionCompanies.AsNoTracking() join c in db.ProductionCompanies.AsNoTracking() on l.ProductionCompanyId equals c.Id select new { l.MovieId, Company = c.NameEnglish }).ToListAsync(ct);
        foreach (var c in companies) if (movieMap.TryGetValue(c.MovieId, out var m)) edges.Add(new GraphEdge("Movie", m, "Produced by", "Company", c.Company, "MovieProductionCompanies"));
        var locations = await (from l in db.MovieFilmingLocationLinks.AsNoTracking() join p in db.FilmingLocations.AsNoTracking() on l.FilmingLocationId equals p.Id select new { l.MovieId, Location = p.NameEnglish, p.City, p.CountryCode }).ToListAsync(ct);
        foreach (var l in locations) if (movieMap.TryGetValue(l.MovieId, out var m)) edges.Add(new GraphEdge("Movie", m, "Filmed at", "Location", string.Join(", ", new[] { l.Location, l.City, l.CountryCode }.Where(x => !string.IsNullOrWhiteSpace(x))), "MovieFilmingLocationLinks"));
        var characterLinks = await (from a in db.CharacterAppearances.AsNoTracking() join c in db.Characters.AsNoTracking() on a.CharacterId equals c.Id select new { a.MovieId, Character = c.NameEnglish }).Where(x => x.MovieId != null).ToListAsync(ct);
        foreach (var c in characterLinks) if (movieMap.TryGetValue(c.MovieId!.Value, out var m)) edges.Add(new GraphEdge("Movie", m, "Features character", "Character", c.Character, "CharacterAppearances"));
        var episodeCharacterLinks = await (from a in db.CharacterAppearances.AsNoTracking().Where(x => x.EpisodeId != null)
            join c in db.Characters.AsNoTracking() on a.CharacterId equals c.Id
            join e in db.Episodes.AsNoTracking() on a.EpisodeId equals e.Id
            join season in db.Seasons.AsNoTracking() on e.SeasonId equals season.Id
            join series in db.TvSeries.AsNoTracking() on season.TvSeriesId equals series.Id
            select new { Series = series.TitleLocalized ?? series.TitleOriginal, Episode = e.Name ?? ("S" + season.SeasonNumber + "E" + e.EpisodeNumber), Character = c.NameEnglish }).ToListAsync(ct);
        foreach (var c in episodeCharacterLinks) edges.Add(new GraphEdge("Series", c.Series + " · " + c.Episode, "Features character", "Character", c.Character, "CharacterAppearances"));
        var collections = await (from link in db.MovieSagaCollectionItems.AsNoTracking()
            join collection in db.MovieSagaCollections.AsNoTracking() on link.MovieSagaCollectionId equals collection.Id
            select new { link.MovieId, Collection = collection.NameEnglish }).ToListAsync(ct);
        foreach (var c in collections) if (movieMap.TryGetValue(c.MovieId, out var m)) edges.Add(new GraphEdge("Movie", m, "Member of collection", "Collection", c.Collection, "TMDB collection"));
        var personAwards = await (from a in db.PersonAwardRecords.AsNoTracking()
            join p in db.People.AsNoTracking() on a.PersonId equals p.Id
            join b in db.AwardBodies.AsNoTracking() on a.AwardBodyId equals b.Id
            select new { Person = p.NameLocalized ?? p.Name, Award = b.NameEnglish, a.Category, a.IsWinner }).ToListAsync(ct);
        foreach (var a in personAwards) edges.Add(new GraphEdge("Person", a.Person, a.IsWinner ? "Won" : "Nominated for", "Award", a.Award + " · " + a.Category, "PersonAwardRecords"));
        var seriesLocations = await (from l in db.SeriesFilmingLocationLinks.AsNoTracking()
            join s in db.TvSeries.AsNoTracking() on l.TvSeriesId equals s.Id
            join p in db.FilmingLocations.AsNoTracking() on l.FilmingLocationId equals p.Id
            select new { Series = s.TitleLocalized ?? s.TitleOriginal, Location = p.NameEnglish }).ToListAsync(ct);
        foreach (var l in seriesLocations) edges.Add(new GraphEdge("Series", l.Series, "Filmed at", "Location", l.Location, "SeriesFilmingLocationLinks"));
        var characterRels = await (from r in db.CharacterRelationships.AsNoTracking()
            join a in db.Characters.AsNoTracking() on r.SourceCharacterId equals a.Id
            join b in db.Characters.AsNoTracking() on r.TargetCharacterId equals b.Id
            select new { Source = a.NameEnglish, Target = b.NameEnglish, r.RelationshipType, r.SourceProvider }).ToListAsync(ct);
        foreach (var r in characterRels) edges.Add(new GraphEdge("Character", r.Source, r.RelationshipType, "Character", r.Target, r.SourceProvider));
        var awardSources = await (from a in db.MovieAwardRecords.AsNoTracking() join m in db.Movies.AsNoTracking() on a.MovieId equals m.Id
            select new { Movie = m.TitleLocalized ?? m.TitleOriginal, Award = a }).ToListAsync(ct);
        var awards = awardSources.Select(x => new { x.Movie, Organization = x.Award.AwardOrganization ?? x.Award.AwardText, x.Award.Category, x.Award.IsWinner }).ToList();
        foreach (var a in awards) edges.Add(new GraphEdge("Movie", a.Movie, a.IsWinner == true ? "Won" : "Nominated for", "Award", a.Organization + (string.IsNullOrWhiteSpace(a.Category) ? "" : " · " + a.Category), "MovieAwardRecords"));
        if (!string.IsNullOrWhiteSpace(search)) edges = edges.Where(x => x.Source.Contains(search, StringComparison.OrdinalIgnoreCase) || x.Target.Contains(search, StringComparison.OrdinalIgnoreCase) || x.Relationship.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        return edges.OrderBy(x => x.Source).ThenBy(x => x.Relationship).Take(5000).ToList();
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task EnsureCinemaArchiveEditPermissionAsync(CancellationToken ct)
    {
        var profileId = ActiveProfileContext.Current?.Id;
        if (!await new GovernanceService().CanAsync(profileId, "CinemaArchive", "Edit", ct))
            throw new UnauthorizedAccessException("The active profile does not have permission to edit the shared cinema knowledge base.");
    }

    private static async Task EnsureSceneBookmarkEditPermissionAsync(CancellationToken ct)
    {
        var profileId = ActiveProfileContext.Current?.Id;
        if (!await new GovernanceService().CanAsync(profileId, "SceneBookmarks", "Edit", ct))
            throw new UnauthorizedAccessException("The active profile does not have permission to manage scene bookmarks.");
    }
}

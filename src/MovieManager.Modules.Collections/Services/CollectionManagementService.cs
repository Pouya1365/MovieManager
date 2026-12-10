using System.IO;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Collections.Models;

namespace MovieManager.Modules.Collections.Services;

public sealed class CollectionManagementService
{
    public async Task<IReadOnlyList<UserProfile>> GetProfilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.UserProfiles.AsNoTracking().OrderBy(x => x.DisplayName).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<MovieCollection>> GetCollectionsAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.MovieCollections.AsNoTracking().Where(x => x.OwnerProfileId == profileId)
            .OrderBy(x => x.Name).ToListAsync(ct);
    }

    public async Task<MovieCollection> SaveCollectionAsync(MovieCollection input, CancellationToken ct = default)
    {
        var name = input.Name.Trim();
        if (name.Length == 0) throw new InvalidOperationException("Collection name is required.");
        var allowed = new[] { "Manual", "Genre", "Year", "Country", "Unwatched", "Favorites", "Actor", "Director" };
        if (!allowed.Contains(input.FilterType, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unsupported smart collection filter.");
        if (input.FilterType != "Manual" && string.IsNullOrWhiteSpace(input.FilterValue))
            throw new InvalidOperationException("A filter value is required for this smart collection.");

        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.UserProfiles.AnyAsync(x => x.Id == input.OwnerProfileId, ct))
            throw new InvalidOperationException("Profile was not found.");
        var duplicate = await db.MovieCollections.AnyAsync(x => x.OwnerProfileId == input.OwnerProfileId &&
            x.Name.ToLower() == name.ToLower() && x.Id != input.Id, ct);
        if (duplicate) throw new InvalidOperationException("A collection with this name already exists in this profile.");

        MovieCollection entity;
        if (input.Id == 0)
        {
            entity = new MovieCollection { OwnerProfileId = input.OwnerProfileId };
            db.MovieCollections.Add(entity);
        }
        else
        {
            entity = await db.MovieCollections.FirstOrDefaultAsync(x =>
                x.Id == input.Id && x.OwnerProfileId == input.OwnerProfileId, ct)
                ?? throw new InvalidOperationException("Collection was not found.");
        }
        entity.Name = name;
        entity.Description = input.Description;
        entity.CoverPath = input.CoverPath;
        entity.FilterType = input.FilterType;
        entity.FilterValue = input.FilterType == "Manual" ? null : input.FilterValue?.Trim();
        await db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task DeleteCollectionAsync(int profileId, int collectionId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var item = await db.MovieCollections.FirstOrDefaultAsync(x =>
            x.Id == collectionId && x.OwnerProfileId == profileId, ct);
        if (item is null) return;
        db.MovieCollections.Remove(item);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CollectionMovieItem>> GetMoviesAsync(
        int profileId, int collectionId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var collection = await db.MovieCollections.AsNoTracking().FirstOrDefaultAsync(x =>
            x.Id == collectionId && x.OwnerProfileId == profileId, ct)
            ?? throw new InvalidOperationException("Collection was not found.");

        var query = db.Movies.AsNoTracking().AsQueryable();
        var value = collection.FilterValue?.Trim() ?? "";
        switch (collection.FilterType)
        {
            case "Genre":
                query = query.Where(x => x.GenreLinks.Any(link => link.Genre!.NameEnglish.Contains(value)));
                break;
            case "Year":
                if (!int.TryParse(value, out var year)) return [];
                query = query.Where(x => x.ReleaseYear == year);
                break;
            case "Country":
                query = query.Where(x => x.CountryLinks.Any(link => link.CountryCode.Contains(value)));
                break;
            case "Unwatched":
                var watched = db.ProfileCatalogWatchStates.Where(x =>
                    x.ProfileId == profileId && x.CatalogType == "Movie" && x.IsWatched)
                    .Select(x => x.CatalogItemId);
                query = query.Where(x => !watched.Contains(x.Id));
                break;
            case "Favorites":
                var favoriteIds = db.ProfileFavorites.Where(x => x.ProfileId == profileId &&
                    x.FavoriteType == "Movie" && x.TargetId.HasValue).Select(x => x.TargetId!.Value);
                query = query.Where(x => favoriteIds.Contains(x.Id));
                break;
            case "Actor":
            case "Director":
                var personIds = db.People.Where(x =>
                    x.Name.Contains(value) || (x.NameLocalized != null && x.NameLocalized.Contains(value)))
                    .Select(x => x.Id);
                var creditType = collection.FilterType == "Actor" ? "Cast" : "Director";
                var movieIds = db.MovieCredits.Where(x => personIds.Contains(x.PersonId) &&
                    (x.CreditType == creditType || (creditType == "Director" && x.Job == "Director")))
                    .Select(x => x.MovieId);
                query = query.Where(x => movieIds.Contains(x.Id));
                break;
        }

        var movies = (await query.ToListAsync(ct)).Select(x => new CollectionMovieItem
        {
            MovieId = x.Id,
            Title = x.TitleLocalized ?? x.TitleOriginal,
            Year = x.ReleaseYear,
            PosterPath = x.PosterPath,
            Genres = x.GenresJson,
            Rating = x.ImdbRating ?? x.TmdbRating
        }).ToList();

        if (collection.FilterType == "Manual")
        {
            var order = await db.CollectionMovies.AsNoTracking()
                .Where(x => x.MovieCollectionId == collectionId)
                .OrderBy(x => x.SortOrder).Select(x => new { x.MovieId, x.SortOrder }).ToListAsync(ct);
            var orderMap = order.ToDictionary(x => x.MovieId, x => x.SortOrder);
            return movies.Where(x => orderMap.ContainsKey(x.MovieId))
                .Select(x => new CollectionMovieItem
                {
                    MovieId = x.MovieId, Title = x.Title, Year = x.Year, PosterPath = x.PosterPath,
                    Genres = x.Genres, Rating = x.Rating, SortOrder = orderMap[x.MovieId]
                }).OrderBy(x => x.SortOrder).ToList();
        }
        return movies.OrderBy(x => x.Title).ToList();
    }

    public async Task AddMovieAsync(int profileId, int collectionId, int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var collection = await db.MovieCollections.FirstOrDefaultAsync(x =>
            x.Id == collectionId && x.OwnerProfileId == profileId, ct)
            ?? throw new InvalidOperationException("Collection was not found.");
        if (collection.FilterType != "Manual")
            throw new InvalidOperationException("Smart collections are populated automatically; change it to Manual to edit membership.");
        if (!await db.Movies.AnyAsync(x => x.Id == movieId, ct))
            throw new InvalidOperationException($"Movie ID {movieId} was not found.");
        if (await db.CollectionMovies.AnyAsync(x => x.MovieCollectionId == collectionId && x.MovieId == movieId, ct))
            return;
        var next = await db.CollectionMovies.Where(x => x.MovieCollectionId == collectionId)
            .Select(x => (int?)x.SortOrder).MaxAsync(ct) ?? -1;
        db.CollectionMovies.Add(new CollectionMovie { MovieCollectionId = collectionId, MovieId = movieId, SortOrder = next + 1 });
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveMovieAsync(int profileId, int collectionId, int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.MovieCollections.AnyAsync(x => x.Id == collectionId && x.OwnerProfileId == profileId, ct))
            throw new InvalidOperationException("Collection was not found.");
        var link = await db.CollectionMovies.FirstOrDefaultAsync(x =>
            x.MovieCollectionId == collectionId && x.MovieId == movieId, ct);
        if (link is null) return;
        db.CollectionMovies.Remove(link);
        await db.SaveChangesAsync(ct);
    }

    public async Task MoveMovieAsync(int profileId, int collectionId, int movieId, int direction, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.MovieCollections.AnyAsync(x => x.Id == collectionId && x.OwnerProfileId == profileId, ct))
            throw new InvalidOperationException("Collection was not found.");
        var items = await db.CollectionMovies.Where(x => x.MovieCollectionId == collectionId)
            .OrderBy(x => x.SortOrder).ToListAsync(ct);
        var index = items.FindIndex(x => x.MovieId == movieId);
        var target = index + Math.Sign(direction);
        if (index < 0 || target < 0 || target >= items.Count) return;
        (items[index].SortOrder, items[target].SortOrder) = (items[target].SortOrder, items[index].SortOrder);
        await db.SaveChangesAsync(ct);
    }

    public async Task<CollectionExport> ExportAsync(int profileId, int collectionId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var collection = await db.MovieCollections.AsNoTracking().FirstOrDefaultAsync(x =>
            x.Id == collectionId && x.OwnerProfileId == profileId, ct)
            ?? throw new InvalidOperationException("Collection was not found.");
        var links = await db.CollectionMovies.AsNoTracking().Where(x => x.MovieCollectionId == collectionId)
            .OrderBy(x => x.SortOrder).ToListAsync(ct);
        return new CollectionExport
        {
            Name = collection.Name, Description = collection.Description, CoverPath = collection.CoverPath,
            FilterType = collection.FilterType, FilterValue = collection.FilterValue,
            Movies = links.Select(x => new CollectionExportMovie { MovieId = x.MovieId, SortOrder = x.SortOrder }).ToList()
        };
    }

    public async Task<int> ImportAsync(int profileId, CollectionExport data, CancellationToken ct = default)
    {
        if (data.FormatVersion != 1) throw new InvalidOperationException("Unsupported collection file version.");
        var collection = await SaveCollectionAsync(new MovieCollection
        {
            OwnerProfileId = profileId, Name = data.Name, Description = data.Description,
            CoverPath = File.Exists(data.CoverPath) ? data.CoverPath : null,
            FilterType = data.FilterType, FilterValue = data.FilterValue
        }, ct);
        if (collection.FilterType == "Manual")
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            var validIds = await db.Movies.Where(x => data.Movies.Select(m => m.MovieId).Contains(x.Id))
                .Select(x => x.Id).ToListAsync(ct);
            var validSet = validIds.ToHashSet();
            db.CollectionMovies.AddRange(data.Movies.Where(x => validSet.Contains(x.MovieId))
                .Select(x => new CollectionMovie
                {
                    MovieCollectionId = collection.Id, MovieId = x.MovieId, SortOrder = x.SortOrder
                }));
            await db.SaveChangesAsync(ct);
        }
        return collection.Id;
    }
}

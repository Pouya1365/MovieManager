using System.IO;
using System.Net.Http;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Metadata.Services;

namespace MovieManager.Modules.Movies.Services;

/// <summary>Explicit repair/import of an official TMDB collection and its local artwork.</summary>
public sealed class MovieSagaCollectionSyncService
{
    public async Task<string> SyncAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies.AsNoTracking().Where(x => x.Id == movieId)
            .Select(x => new { x.TmdbId }).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("فیلم در کتابخانه وجود ندارد.");
        if (movie.TmdbId is not > 0)
            throw new InvalidOperationException("برای دریافت کالکشن ابتدا TMDB ID صحیح فیلم را ذخیره کنید.");
        var incoming = await new MovieCollectionMetadataPreviewService().FetchForMovieAsync(movie.TmdbId.Value, ct)
            ?? throw new InvalidOperationException("TMDB برای این فیلم کالکشن رسمی ثبت نکرده است.");

        // Network/download work is outside the database transaction.
        var poster = await TryStoreImageAsync(incoming.TmdbId, "poster", incoming.PosterPath, ct);
        var backdrop = await TryStoreImageAsync(incoming.TmdbId, "backdrop", incoming.BackdropPath, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var collection = await db.MovieSagaCollections.FirstOrDefaultAsync(x => x.TmdbId == incoming.TmdbId, ct);
        if (collection is null)
        {
            collection = new MovieSagaCollection { TmdbId = incoming.TmdbId };
            db.MovieSagaCollections.Add(collection);
        }
        if (string.IsNullOrWhiteSpace(collection.NameEnglish)) collection.NameEnglish = incoming.NameEnglish;
        if (!string.IsNullOrWhiteSpace(incoming.NamePersian) && string.IsNullOrWhiteSpace(collection.NamePersian))
            collection.NamePersian = incoming.NamePersian;
        if (!string.IsNullOrWhiteSpace(incoming.OverviewEnglish) && string.IsNullOrWhiteSpace(collection.OverviewEnglish))
            collection.OverviewEnglish = incoming.OverviewEnglish;
        if (!string.IsNullOrWhiteSpace(incoming.OverviewPersian) && string.IsNullOrWhiteSpace(collection.OverviewPersian))
            collection.OverviewPersian = incoming.OverviewPersian;
        collection.PosterPath = PickArtwork(collection.PosterPath, poster, incoming.PosterPath);
        collection.BackdropPath = PickArtwork(collection.BackdropPath, backdrop, incoming.BackdropPath);
        collection.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        var link = await db.MovieSagaCollectionItems.FirstOrDefaultAsync(
            x => x.MovieId == movieId && x.MovieSagaCollectionId == collection.Id, ct);
        if (link is null)
            db.MovieSagaCollectionItems.Add(new MovieSagaCollectionItem
            {
                MovieId = movieId, MovieSagaCollectionId = collection.Id, SortOrder = incoming.SortOrder
            });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return $"کالکشن {collection.NameEnglish} (TMDB: {collection.TmdbId}) ثبت شد. " +
               $"پوستر: {(File.Exists(collection.PosterPath) ? "فایل محلی" : "هنوز دانلود نشده")}، " +
               $"پس‌زمینه: {(File.Exists(collection.BackdropPath) ? "فایل محلی" : "هنوز دانلود نشده")}";
    }

    private static string? PickArtwork(string? existing, string? downloaded, string? remote)
    {
        if (File.Exists(downloaded)) return downloaded;
        if (File.Exists(existing)) return existing;
        return !string.IsNullOrWhiteSpace(remote) ? remote : existing;
    }

    private static async Task<string?> TryStoreImageAsync(int id, string kind, string? source, CancellationToken ct)
    {
        try { return await MovieSagaArtworkStorageService.SaveAsync(id, kind, source, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning($"Collection {id} {kind} artwork unavailable: {ex.Message}");
            return null;
        }
    }
}

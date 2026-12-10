using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Desktop.Services;

/// <summary>Read-only loopback API. It deliberately binds only to 127.0.0.1 and never exposes media file paths.</summary>
public sealed class LocalPublicApiService : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    public bool IsRunning => _listener.IsListening;
    public const int Port = 18765;

    public async Task<string> CreateReadOnlyTokenAsync(string name, int profileId, CancellationToken ct = default)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.UserProfiles.AnyAsync(x => x.Id == profileId, ct)) throw new InvalidOperationException("Profile does not exist.");
        db.ApiClientCredentials.Add(new ApiClientCredential { ProfileId = profileId, Name = string.IsNullOrWhiteSpace(name) ? "Local API client" : name.Trim(), TokenHash = hash, PermissionsJson = "[\"read\"]" });
        await db.SaveChangesAsync(ct);
        return token; // Show only once; only the hash is persisted.
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        if (_listener.IsListening) return Task.CompletedTask;
        _listener.Prefixes.Clear();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _loop = Task.Run(() => ListenLoopAsync(_cts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (!_listener.IsListening) return;
        _cts?.Cancel(); _listener.Stop();
        if (_loop is not null) { try { await _loop; } catch (HttpListenerException) { } catch (OperationCanceledException) { } }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (HttpListenerException) when (ct.IsCancellationRequested) { break; }
            _ = Task.Run(() => HandleAsync(context, ct), CancellationToken.None);
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken ct)
    {
        try
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Cache-Control"] = "no-store";
            if (context.Request.HttpMethod == "OPTIONS") { context.Response.StatusCode = 204; return; }
            if (!string.Equals(context.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
            { context.Response.StatusCode = 405; await WriteAsync(context, new { error = "read_only_api" }); return; }
            var credential = await GetAuthorizedCredentialAsync(context.Request.Headers["Authorization"], ct);
            if (credential is null) { context.Response.StatusCode = 401; await WriteAsync(context, new { error = "unauthorized" }); return; }
            var path = context.Request.Url?.AbsolutePath.TrimEnd('/').ToLowerInvariant() ?? "";
            await using var db = DatabaseBootstrapper.CreateContext();
            switch (path)
            {
                case "/api/v1/health": await WriteAsync(context, new { status = "ok", version = "v1" }); break;
                case "/api/v1/movies":
                    var movies = (await db.Movies.AsNoTracking().OrderBy(x => x.TitleOriginal).Take(1000).ToListAsync(ct)).Select(x => new { x.Id, x.TitleOriginal, x.TitleLocalized, x.ReleaseYear, x.ImdbId, x.TmdbId, x.WatchStatus }).ToList();
                    await WriteAsync(context, movies); break;
                case "/api/v1/collections":
                    var collections = await db.MovieCollections.AsNoTracking().Where(x => x.OwnerProfileId == credential.ProfileId).Select(x => new { x.Id, x.Name, x.Description, MovieCount = x.Movies.Count }).Take(500).ToListAsync(ct);
                    await WriteAsync(context, collections); break;
                case "/api/v1/recommendations":
                    var recs = (await db.CinemaRecommendationEdges.AsNoTracking().Where(x => x.ProfileId == credential.ProfileId)
                        .OrderByDescending(x => x.Score).Take(500).ToListAsync(ct))
                        .Select(x => new { x.ProfileId, x.SourceMovieId, x.TargetMovieId, x.Score, x.ReasonsJson }).ToList();
                    await WriteAsync(context, recs); break;
                case "/api/v1/watch-stats":
                    var profileId = credential.ProfileId;
                    var sessions = await db.ProfileWatchHistory.AsNoTracking().Where(x => x.ProfileId == profileId).ToListAsync(ct);
                    var states = await db.ProfileCatalogWatchStates.AsNoTracking().Where(x => x.ProfileId == profileId).ToListAsync(ct);
                    await WriteAsync(context, new { profileId, movieSessions = sessions.Count(x => x.CatalogType == "Movie"), episodeSessions = sessions.Count(x => x.CatalogType == "Episode"), watchHours = states.Sum(x => Math.Max(0, x.TotalWatchedSeconds)) / 3600d });
                    break;
                default: context.Response.StatusCode = 404; await WriteAsync(context, new { error = "not_found" }); break;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or HttpListenerException) { }
        catch (Exception)
        {
            try { context.Response.StatusCode = 500; await WriteAsync(context, new { error = "internal_error" }); } catch { }
        }
        finally { try { context.Response.Close(); } catch { } }
    }

    private static async Task<ApiClientCredential?> GetAuthorizedCredentialAsync(string? header, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var token = header[7..].Trim();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        await using var db = DatabaseBootstrapper.CreateContext();
        var row = await db.ApiClientCredentials.FirstOrDefaultAsync(x => x.TokenHash == hash && x.RevokedUtc == null, ct);
        if (row is null) return null;
        row.LastUsedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return row;
    }

    private static async Task WriteAsync(HttpListenerContext context, object payload)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
    }

    public async ValueTask DisposeAsync() { await StopAsync(); _cts?.Dispose(); _listener.Close(); }
}

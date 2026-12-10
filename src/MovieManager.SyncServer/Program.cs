using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Sync.Services;
using MovieManager.SyncServer.Contracts;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 16 * 1024 * 1024);
var dataDirectory = builder.Configuration["MovieManager:DataDirectory"]
    ?? Environment.GetEnvironmentVariable("MOVIEMANAGER_DATA_DIRECTORY")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MovieManagerServer");
DatabaseBootstrapper.ConfigureDataDirectory(dataDirectory);
builder.Services.AddDbContextFactory<MovieManagerDbContext>(o =>
    o.UseSqlite($"Data Source={DatabaseBootstrapper.DatabasePath};Cache=Shared;"));
builder.Services.AddSingleton<ApiCredentialService>();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddFixedWindowLimiter("sync", x =>
    {
        x.PermitLimit = 120; x.Window = TimeSpan.FromMinutes(1);
        x.QueueLimit = 0; x.AutoReplenishment = true;
    });
});
var app = builder.Build();
Directory.CreateDirectory(dataDirectory);
await using (var scope = app.Services.CreateAsyncScope())
{
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MovieManagerDbContext>>();
    await using var db = await factory.CreateDbContextAsync();
    await db.Database.EnsureCreatedAsync();
    await DatabaseBootstrapper.EnsureProfileSyncKeysAsync(db);
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS SyncServerDevices (
            DeviceId TEXT NOT NULL, ProfileId INTEGER NOT NULL, DisplayName TEXT NOT NULL,
            FirstSeenUtc TEXT NOT NULL, LastSeenUtc TEXT NOT NULL,
            LastPulledSequence INTEGER NOT NULL DEFAULT 0, IsRevoked INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(ProfileId, DeviceId));
        CREATE TABLE IF NOT EXISTS SyncServerChanges (
            Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ProfileId INTEGER NOT NULL, DeviceId TEXT NOT NULL,
            ClientChangeId INTEGER NOT NULL, EntityType TEXT NOT NULL, EntityKey TEXT NOT NULL,
            Operation TEXT NOT NULL, PayloadJson TEXT NOT NULL, BaseVersion INTEGER NOT NULL,
            Version INTEGER NOT NULL, ChangedUtc TEXT NOT NULL,
            CONSTRAINT UQ_SyncServerChanges_Device_Client UNIQUE(ProfileId, DeviceId, ClientChangeId));
        CREATE UNIQUE INDEX IF NOT EXISTS UX_SyncServerChanges_Profile_Entity_Version
            ON SyncServerChanges(ProfileId, EntityType, EntityKey, Version);
        CREATE TABLE IF NOT EXISTS SyncServerConflicts (
            Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ProfileId INTEGER NOT NULL, DeviceId TEXT NOT NULL,
            ClientChangeId INTEGER NOT NULL, EntityType TEXT NOT NULL, EntityKey TEXT NOT NULL,
            Operation TEXT NOT NULL, CurrentOperation TEXT NOT NULL, ExpectedVersion INTEGER NOT NULL, ActualVersion INTEGER NOT NULL,
            IncomingPayloadJson TEXT NOT NULL, CurrentPayloadJson TEXT NOT NULL,
            DetectedUtc TEXT NOT NULL, Resolution TEXT NOT NULL,
            CONSTRAINT UQ_SyncServerConflicts_Device_Client UNIQUE(ProfileId, DeviceId, ClientChangeId));
        """);
    var syncConnection = db.Database.GetDbConnection();
    var closeSyncConnection = syncConnection.State != System.Data.ConnectionState.Open;
    if (closeSyncConnection) await syncConnection.OpenAsync();
    try
    {
        await using var columnsCommand = syncConnection.CreateCommand();
        columnsCommand.CommandText = "PRAGMA table_info('SyncServerConflicts');";
        var hasCurrentOperation = false;
        await using (var reader = await columnsCommand.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                if (string.Equals(reader.GetString(1), "CurrentOperation", StringComparison.OrdinalIgnoreCase))
                    hasCurrentOperation = true;
        }
        if (!hasCurrentOperation)
        {
            await using var alter = syncConnection.CreateCommand();
            alter.CommandText = "ALTER TABLE SyncServerConflicts ADD COLUMN CurrentOperation TEXT NOT NULL DEFAULT 'Delete';";
            await alter.ExecuteNonQueryAsync();
        }
    }
    finally
    {
        if (closeSyncConnection) await syncConnection.CloseAsync();
    }
    if (!await db.UserProfiles.AnyAsync())
    {
        db.UserProfiles.Add(new MovieManager.Core.Entities.UserProfile { DisplayName = "Sync Owner", PreferredLanguage = "en" });
        await db.SaveChangesAsync();
    }
    var bootstrapToken = Environment.GetEnvironmentVariable("MOVIEMANAGER_SYNC_BOOTSTRAP_TOKEN");
    if (!string.IsNullOrWhiteSpace(bootstrapToken))
    {
        if (bootstrapToken.Length < 32)
            throw new InvalidOperationException("MOVIEMANAGER_SYNC_BOOTSTRAP_TOKEN must contain at least 32 characters.");
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(bootstrapToken)));
        if (!await db.ApiClientCredentials.AnyAsync(x => x.TokenHash == hash))
        {
            var profileId = await db.UserProfiles.Select(x => x.Id).FirstAsync();
            db.ApiClientCredentials.Add(new MovieManager.Core.Entities.ApiClientCredential
            {
                ProfileId = profileId, Name = "Sync server bootstrap credential", TokenHash = hash,
                PermissionsJson = "[\"read\",\"sync:pull\",\"sync:push\",\"sync:admin\"]"
            });
            await db.SaveChangesAsync();
        }
    }
}
app.UseRateLimiter();
app.MapGet("/health", () => Results.Ok(new { status = "ok", protocolVersion = 1 }));

async Task<(bool Ok, string DeviceId, int ProfileId)> Authenticate(HttpContext ctx, string permission, ApiCredentialService service)
{
    if (!ctx.Request.IsHttps && (ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip)))
        return (false, "", 0);
    var header = ctx.Request.Headers.Authorization.ToString();
    if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return (false, "", 0);
    var token = header["Bearer ".Length..].Trim();
    var credential = await service.ValidateAsync(token, permission, ctx.RequestAborted);
    if (credential is null) return (false, "", 0);
    var deviceId = ctx.Request.Headers["X-MovieManager-Device"].ToString();
    return Guid.TryParse(deviceId, out _) ? (true, deviceId, credential.ProfileId) : (false, "", 0);
}

app.MapPost("/v1/devices/register", async (DeviceRegistrationRequest request, HttpContext ctx,
    ApiCredentialService credentials, IDbContextFactory<MovieManagerDbContext> factory) =>
{
    var auth = await Authenticate(ctx, "sync:push", credentials);
    if (!auth.Ok) return Results.Unauthorized();
    if (!Guid.TryParse(request.DeviceId, out _) || request.DeviceId != auth.DeviceId)
        return Results.BadRequest(new { error = "Device ID mismatch." });
    await using var db = await factory.CreateDbContextAsync(ctx.RequestAborted);
    var device = await db.SyncServerDevices.FindAsync([auth.ProfileId, auth.DeviceId], ctx.RequestAborted);
    var cleanName = string.IsNullOrWhiteSpace(request.DisplayName) ? "MovieManager device" : request.DisplayName.Trim();
    if (cleanName.Length > 80) cleanName = cleanName[..80];
    if (device is null)
    {
        device = new MovieManager.Core.Entities.SyncServerDevice { ProfileId = auth.ProfileId, DeviceId = auth.DeviceId, DisplayName = cleanName };
        db.SyncServerDevices.Add(device);
    }
    else if (device.IsRevoked || device.ProfileId != auth.ProfileId) return Results.StatusCode(403);
    else { device.DisplayName = cleanName; device.LastSeenUtc = DateTime.UtcNow; }
    await db.SaveChangesAsync(ctx.RequestAborted);
    return Results.Ok(new DeviceDto(device.DeviceId, device.DisplayName, device.FirstSeenUtc, device.LastSeenUtc, device.LastPulledSequence, device.IsRevoked));
}).RequireRateLimiting("sync");

app.MapPost("/v1/sync/push", async (PushChangesRequest request, HttpContext ctx,
    ApiCredentialService credentials, IDbContextFactory<MovieManagerDbContext> factory) =>
{
    var auth = await Authenticate(ctx, "sync:push", credentials);
    if (!auth.Ok) return Results.Unauthorized();
    if (request.ProtocolVersion != 1) return Results.Conflict(new { error = "Unsupported protocol version." });
    if (request.DeviceId != auth.DeviceId) return Results.BadRequest(new { error = "Device ID mismatch." });
    if (request.Changes is null || request.Changes.Count > 500) return Results.BadRequest(new { error = "Batch limit is 500." });
    await using var db = await factory.CreateDbContextAsync(ctx.RequestAborted);
    var device = await db.SyncServerDevices.FindAsync([auth.ProfileId, auth.DeviceId], ctx.RequestAborted);
    if (device is null || device.IsRevoked || device.ProfileId != auth.ProfileId) return Results.StatusCode(403);
    await using var pushTransaction = await db.Database.BeginTransactionAsync(ctx.RequestAborted);
    var allowed = new HashSet<string>(["Movie", "TvSeries", "WatchHistory", "ProfileFavorite", "ProfileCatalogWatchState", "WatchSchedule"], StringComparer.Ordinal);
    var accepted = 0; var duplicates = 0;
    var acceptedChanges = new List<AcceptedSyncChange>();
    var conflicts = new List<SyncConflictDto>();
    var seenClientIds = new HashSet<long>();
    var batchEntityVersions = new Dictionary<string, (long Version, string Payload, string Operation)>(StringComparer.Ordinal);
    foreach (var item in request.Changes)
    {
        if (item.ClientChangeId <= 0 || !seenClientIds.Add(item.ClientChangeId) || !allowed.Contains(item.EntityType) ||
            string.IsNullOrWhiteSpace(item.EntityKey) || item.EntityKey.Length > 200 ||
            item.Operation is not ("Upsert" or "Delete") || string.IsNullOrWhiteSpace(item.PayloadJson) ||
            item.PayloadJson.Length > 1_000_000 || item.BaseVersion < 0)
            return Results.BadRequest(new { error = "Invalid sync change." });
        try { using var parsed = JsonDocument.Parse(item.PayloadJson); }
        catch (JsonException) { return Results.BadRequest(new { error = "Payload must be valid JSON." }); }
        var alreadyStored = await db.SyncServerChanges.FirstOrDefaultAsync(x => x.ProfileId == auth.ProfileId && x.DeviceId == auth.DeviceId && x.ClientChangeId == item.ClientChangeId, ctx.RequestAborted);
        var entityKey = item.EntityType + "|" + item.EntityKey;
        if (alreadyStored is not null)
        {
            duplicates++;
            acceptedChanges.Add(new AcceptedSyncChange(item.ClientChangeId, alreadyStored.EntityType, alreadyStored.EntityKey, alreadyStored.Version));
            if (!batchEntityVersions.ContainsKey(entityKey))
            {
                var latestDuplicate = await db.SyncServerChanges.Where(x => x.ProfileId == auth.ProfileId &&
                    x.EntityType == item.EntityType && x.EntityKey == item.EntityKey)
                    .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ctx.RequestAborted);
                batchEntityVersions[entityKey] = (latestDuplicate?.Version ?? 0,
                    latestDuplicate?.PayloadJson ?? "{}", latestDuplicate?.Operation ?? "Delete");
            }
            continue;
        }

        MovieManager.Core.Entities.SyncServerChange? latest = null;
        long actualVersion;
        string currentPayload;
        string currentOperation;
        if (batchEntityVersions.TryGetValue(entityKey, out var batchLatest))
        {
            actualVersion = batchLatest.Version;
            currentPayload = batchLatest.Payload;
            currentOperation = batchLatest.Operation;
        }
        else
        {
            latest = await db.SyncServerChanges.Where(x => x.ProfileId == auth.ProfileId &&
                x.EntityType == item.EntityType && x.EntityKey == item.EntityKey)
                .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ctx.RequestAborted);
            actualVersion = latest?.Version ?? 0;
            currentPayload = latest?.PayloadJson ?? "{}";
            currentOperation = latest?.Operation ?? "Delete";
        }
        if (actualVersion != item.BaseVersion)
        {
            var priorConflict = await db.SyncServerConflicts.AnyAsync(x => x.ProfileId == auth.ProfileId && x.DeviceId == auth.DeviceId && x.ClientChangeId == item.ClientChangeId, ctx.RequestAborted);
            if (!priorConflict)
                db.SyncServerConflicts.Add(new MovieManager.Core.Entities.SyncServerConflict
                {
                    ProfileId = auth.ProfileId, DeviceId = auth.DeviceId, ClientChangeId = item.ClientChangeId,
                    EntityType = item.EntityType, EntityKey = item.EntityKey, Operation = item.Operation,
                    CurrentOperation = currentOperation, ExpectedVersion = item.BaseVersion, ActualVersion = actualVersion,
                    IncomingPayloadJson = item.PayloadJson, CurrentPayloadJson = currentPayload
                });
            conflicts.Add(new SyncConflictDto(item.ClientChangeId, item.EntityType, item.EntityKey, item.Operation,
                currentOperation, item.BaseVersion, actualVersion, currentPayload));
            continue;
        }
        db.SyncServerChanges.Add(new MovieManager.Core.Entities.SyncServerChange
        {
            ProfileId = auth.ProfileId, DeviceId = auth.DeviceId, ClientChangeId = item.ClientChangeId,
            EntityType = item.EntityType, EntityKey = item.EntityKey, Operation = item.Operation,
            PayloadJson = item.PayloadJson, BaseVersion = item.BaseVersion,
            Version = actualVersion + 1, ChangedUtc = item.ChangedUtc
        });
        accepted++;
        acceptedChanges.Add(new AcceptedSyncChange(item.ClientChangeId, item.EntityType, item.EntityKey, actualVersion + 1));
        batchEntityVersions[entityKey] = (actualVersion + 1, item.PayloadJson, item.Operation);
    }
    device.LastSeenUtc = DateTime.UtcNow;
    await db.SaveChangesAsync(ctx.RequestAborted);
    await pushTransaction.CommitAsync(ctx.RequestAborted);
    var sequence = await db.SyncServerChanges.MaxAsync(x => (long?)x.Id, ctx.RequestAborted) ?? 0;
    return Results.Ok(new PushChangesResponse(accepted, duplicates, acceptedChanges, conflicts, sequence));
}).RequireRateLimiting("sync");

app.MapGet("/v1/sync/pull", async (long? since, int? take, HttpContext ctx,
    ApiCredentialService credentials, IDbContextFactory<MovieManagerDbContext> factory) =>
{
    var auth = await Authenticate(ctx, "sync:pull", credentials);
    if (!auth.Ok) return Results.Unauthorized();
    var cursor = Math.Max(0, since ?? 0); var pageSize = Math.Clamp(take ?? 250, 1, 500);
    await using var db = await factory.CreateDbContextAsync(ctx.RequestAborted);
    var device = await db.SyncServerDevices.FindAsync([auth.ProfileId, auth.DeviceId], ctx.RequestAborted);
    if (device is null || device.IsRevoked || device.ProfileId != auth.ProfileId) return Results.StatusCode(403);
    var rows = await db.SyncServerChanges.AsNoTracking().Where(x => x.ProfileId == auth.ProfileId && x.Id > cursor && x.DeviceId != auth.DeviceId)
        .OrderBy(x => x.Id).Take(pageSize).ToListAsync(ctx.RequestAborted);
    var to = rows.Count == 0 ? cursor : rows[^1].Id;
    device.LastSeenUtc = DateTime.UtcNow; device.LastPulledSequence = Math.Max(device.LastPulledSequence, to);
    await db.SaveChangesAsync(ctx.RequestAborted);
    return Results.Ok(new PullChangesResponse(1, auth.DeviceId, cursor, to, rows.Select(x =>
        new ServerChangeDto(x.Id, x.DeviceId, x.ClientChangeId, x.EntityType, x.EntityKey,
            x.Operation, x.PayloadJson, x.Version, x.ChangedUtc)).ToList()));
}).RequireRateLimiting("sync");

app.MapGet("/v1/devices", async (HttpContext ctx, ApiCredentialService credentials, IDbContextFactory<MovieManagerDbContext> factory) =>
{
    var auth = await Authenticate(ctx, "sync:pull", credentials);
    if (!auth.Ok) return Results.Unauthorized();
    await using var db = await factory.CreateDbContextAsync(ctx.RequestAborted);
    var devices = await db.SyncServerDevices.AsNoTracking().Where(x => x.ProfileId == auth.ProfileId).OrderByDescending(x => x.LastSeenUtc)
        .Select(x => new DeviceDto(x.DeviceId, x.DisplayName, x.FirstSeenUtc, x.LastSeenUtc, x.LastPulledSequence, x.IsRevoked))
        .ToListAsync(ctx.RequestAborted);
    return Results.Ok(devices);
}).RequireRateLimiting("sync");

app.MapPost("/v1/devices/{deviceId}/revoke", async (string deviceId, HttpContext ctx,
    ApiCredentialService credentials, IDbContextFactory<MovieManagerDbContext> factory) =>
{
    var auth = await Authenticate(ctx, "sync:admin", credentials);
    if (!auth.Ok) return Results.Unauthorized();
    if (!Guid.TryParse(deviceId, out _)) return Results.BadRequest(new { error = "Invalid device ID." });
    await using var db = await factory.CreateDbContextAsync(ctx.RequestAborted);
    var device = await db.SyncServerDevices.FindAsync([deviceId], ctx.RequestAborted);
    if (device is null || device.ProfileId != auth.ProfileId) return Results.NotFound();
    device.IsRevoked = true; await db.SaveChangesAsync(ctx.RequestAborted);
    return Results.NoContent();
}).RequireRateLimiting("sync");

app.MapGet("/v1/credentials", async (HttpContext ctx, ApiCredentialService credentials) =>
{
    var auth = await Authenticate(ctx, "sync:admin", credentials);
    if (!auth.Ok) return Results.Unauthorized();
    var items = await credentials.ListAsync(auth.ProfileId, ctx.RequestAborted);
    return Results.Ok(items.Select(x => new ApiCredentialDto(x.Id, x.ProfileId, x.Name,
        x.Permissions, x.CreatedUtc, x.LastUsedUtc)));
}).RequireRateLimiting("sync");

app.MapPost("/v1/credentials", async (CreateDeviceCredentialRequest request, HttpContext ctx,
    ApiCredentialService credentials) =>
{
    var auth = await Authenticate(ctx, "sync:admin", credentials);
    if (!auth.Ok) return Results.Unauthorized();
    try
    {
        var created = await credentials.CreateAsync(auth.ProfileId, request.Name, request.Permissions, ctx.RequestAborted);
        var item = created.Credential;
        return Results.Ok(new CreatedApiCredentialDto(new ApiCredentialDto(item.Id, item.ProfileId,
            item.Name, item.Permissions, item.CreatedUtc, item.LastUsedUtc), created.PlainTextToken));
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
}).RequireRateLimiting("sync");

app.MapDelete("/v1/credentials/{credentialId:long}", async (long credentialId, HttpContext ctx,
    ApiCredentialService credentials) =>
{
    var auth = await Authenticate(ctx, "sync:admin", credentials);
    if (!auth.Ok) return Results.Unauthorized();
    var existing = await credentials.ListAsync(auth.ProfileId, ctx.RequestAborted);
    if (!existing.Any(x => x.Id == credentialId)) return Results.NotFound();
    await credentials.RevokeAsync(credentialId, ctx.RequestAborted);
    return Results.NoContent();
}).RequireRateLimiting("sync");

app.MapGet("/v1/sync/conflicts", async (HttpContext ctx, ApiCredentialService credentials,
    IDbContextFactory<MovieManagerDbContext> factory) =>
{
    var auth = await Authenticate(ctx, "sync:pull", credentials);
    if (!auth.Ok) return Results.Unauthorized();
    await using var db = await factory.CreateDbContextAsync(ctx.RequestAborted);
    var items = await db.SyncServerConflicts.AsNoTracking()
        .Where(x => x.ProfileId == auth.ProfileId && x.Resolution == "Pending")
        .OrderByDescending(x => x.DetectedUtc).Take(500)
        .Select(x => new SyncConflictRecordDto(x.Id, x.DeviceId, x.ClientChangeId, x.EntityType,
            x.EntityKey, x.Operation, x.CurrentOperation, x.ExpectedVersion, x.ActualVersion, x.IncomingPayloadJson,
            x.CurrentPayloadJson, x.DetectedUtc, x.Resolution))
        .ToListAsync(ctx.RequestAborted);
    return Results.Ok(items);
}).RequireRateLimiting("sync");

app.MapPost("/v1/sync/conflicts/{conflictId:long}/resolve", async (long conflictId,
    ResolveConflictRequest request, HttpContext ctx, ApiCredentialService credentials,
    IDbContextFactory<MovieManagerDbContext> factory) =>
{
    var auth = await Authenticate(ctx, "sync:admin", credentials);
    if (!auth.Ok) return Results.Unauthorized();
    if (request.Strategy is not ("keep-server" or "accept-client"))
        return Results.BadRequest(new { error = "Strategy must be keep-server or accept-client." });
    await using var db = await factory.CreateDbContextAsync(ctx.RequestAborted);
    await using var transaction = await db.Database.BeginTransactionAsync(ctx.RequestAborted);
    var conflict = await db.SyncServerConflicts.FirstOrDefaultAsync(x =>
        x.Id == conflictId && x.ProfileId == auth.ProfileId && x.Resolution == "Pending", ctx.RequestAborted);
    if (conflict is null) return Results.NotFound();

    var latest = await db.SyncServerChanges.Where(x => x.ProfileId == auth.ProfileId &&
        x.EntityType == conflict.EntityType && x.EntityKey == conflict.EntityKey)
        .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ctx.RequestAborted);
    var version = latest?.Version ?? 0;
    var currentOperation = latest?.Operation ?? "Delete";
    var currentPayload = latest?.PayloadJson ?? "{}";
    if (request.Strategy == "accept-client")
    {
        var accepted = new MovieManager.Core.Entities.SyncServerChange
        {
            ProfileId = auth.ProfileId, DeviceId = conflict.DeviceId,
            ClientChangeId = conflict.ClientChangeId, EntityType = conflict.EntityType,
            EntityKey = conflict.EntityKey, Operation = conflict.Operation,
            PayloadJson = conflict.IncomingPayloadJson, BaseVersion = version, Version = version + 1
        };
        db.SyncServerChanges.Add(accepted);
        version = accepted.Version;
        currentOperation = accepted.Operation;
        currentPayload = accepted.PayloadJson;
    }
    conflict.ActualVersion = latest?.Version ?? 0;
    conflict.CurrentOperation = latest?.Operation ?? "Delete";
    conflict.CurrentPayloadJson = latest?.PayloadJson ?? "{}";
    conflict.Resolution = request.Strategy == "accept-client" ? "AcceptedClient" : "KeptServer";
    await db.SaveChangesAsync(ctx.RequestAborted);
    await transaction.CommitAsync(ctx.RequestAborted);
    return Results.Ok(new ResolveConflictResponse(conflict.Id, conflict.Resolution, version,
        currentOperation, currentPayload));
}).RequireRateLimiting("sync");

app.MapGet("/", () => Results.Redirect("/health"));
app.Run();
public partial class Program { }

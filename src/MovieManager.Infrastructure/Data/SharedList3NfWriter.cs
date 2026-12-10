using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
namespace MovieManager.Infrastructure.Data;
/// <summary>Persists normalized security permissions and recommendation explanations transactionally.</summary>
internal static class SharedList3NfWriter
{
    internal sealed record PendingPermission(ApiClientCredential Credential, string Json);
    internal sealed record PendingReason(CinemaRecommendationEdge Edge, string Json);
    internal static IReadOnlyList<PendingPermission> CapturePermissions(MovieManagerDbContext db) =>
        db.ChangeTracker.Entries<ApiClientCredential>()
            .Where(x => x.State is not EntityState.Deleted and not EntityState.Detached &&
                (x.Entity.PermissionsTouched || x.State == EntityState.Added))
            .Select(x => new PendingPermission(x.Entity, x.Entity.PermissionsTouched ? x.Entity.PermissionsJson : "[\"read\"]")).ToArray();
    internal static IReadOnlyList<PendingReason> CaptureReasons(MovieManagerDbContext db) =>
        db.ChangeTracker.Entries<CinemaRecommendationEdge>()
            .Where(x => x.State is not EntityState.Deleted and not EntityState.Detached &&
                (x.Entity.ReasonsTouched || x.State == EntityState.Added))
            .Select(x => new PendingReason(x.Entity, x.Entity.ReasonsJson)).ToArray();
    private static string[] Parse(string json)
    {
        try { return (JsonSerializer.Deserialize<string[]>(json) ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); }
        catch (JsonException) { return []; }
    }
    private static IEnumerable<(string Sql, object[] Args)> PermissionCommands(PendingPermission item)
    {
        yield return ("DELETE FROM ApiClientPermissionLinks WHERE ApiClientCredentialId=@p0;", [item.Credential.Id]);
        foreach (var code in Parse(item.Json))
        {
            yield return ("INSERT OR IGNORE INTO ApiPermissionDefinitions(Code) VALUES(@p0);", [code]);
            yield return ("INSERT OR IGNORE INTO ApiClientPermissionLinks(ApiClientCredentialId,ApiPermissionDefinitionId) " +
                "SELECT @p0,Id FROM ApiPermissionDefinitions WHERE Code=@p1;", [item.Credential.Id, code]);
        }
    }
    private static IEnumerable<(string Sql, object[] Args)> ReasonCommands(PendingReason item)
    {
        yield return ("DELETE FROM CinemaRecommendationReasonLinks WHERE CinemaRecommendationEdgeId=@p0;", [item.Edge.Id]);
        var i = 0;
        foreach (var reason in Parse(item.Json))
        {
            yield return ("INSERT OR IGNORE INTO CinemaRecommendationReasonDefinitions(Text) VALUES(@p0);", [reason]);
            yield return ("INSERT OR IGNORE INTO CinemaRecommendationReasonLinks(CinemaRecommendationEdgeId,CinemaRecommendationReasonDefinitionId,SortOrder) " +
                "SELECT @p0,Id,@p2 FROM CinemaRecommendationReasonDefinitions WHERE Text=@p1;", [item.Edge.Id,reason,i++]);
        }
    }
    internal static void Write(MovieManagerDbContext db, IReadOnlyList<PendingPermission> permissions, IReadOnlyList<PendingReason> reasons)
    {
        foreach (var item in permissions) { foreach (var (sql,args) in PermissionCommands(item)) db.Database.ExecuteSqlRaw(sql,args); item.Credential.ConfirmPermissions(); }
        foreach (var item in reasons) { foreach (var (sql,args) in ReasonCommands(item)) db.Database.ExecuteSqlRaw(sql,args); item.Edge.ConfirmReasons(); }
    }
    internal static async Task WriteAsync(MovieManagerDbContext db, IReadOnlyList<PendingPermission> permissions, IReadOnlyList<PendingReason> reasons, CancellationToken ct)
    {
        foreach (var item in permissions) { foreach (var (sql,args) in PermissionCommands(item)) await db.Database.ExecuteSqlRawAsync(sql,args,ct); item.Credential.ConfirmPermissions(); }
        foreach (var item in reasons) { foreach (var (sql,args) in ReasonCommands(item)) await db.Database.ExecuteSqlRawAsync(sql,args,ct); item.Edge.ConfirmReasons(); }
    }
}

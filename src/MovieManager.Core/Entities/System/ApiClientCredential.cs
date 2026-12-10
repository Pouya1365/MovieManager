using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
namespace MovieManager.Core.Entities;
public sealed class ApiClientCredential
{
    public long Id { get; set; }
    public int ProfileId { get; set; }
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    // Compatibility only: individual permissions are stored through FK links, never as a JSON column.
    private string? _stagedPermissions;
    private string? _cachedPermissions;
    [NotMapped] public bool PermissionsTouched => _stagedPermissions is not null;
    [NotMapped] public string PermissionsJson
    {
        get => _stagedPermissions ?? _cachedPermissions ?? JsonSerializer.Serialize(PermissionLinks
            .Where(x => x.Permission is not null).Select(x => x.Permission!.Code).OrderBy(x => x));
        set => _stagedPermissions = value ?? "[]";
    }
    public ICollection<ApiClientPermissionLink> PermissionLinks { get; set; } = new List<ApiClientPermissionLink>();
    public void ConfirmPermissions() { if (_stagedPermissions is not null) _cachedPermissions = _stagedPermissions; _stagedPermissions = null; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
}

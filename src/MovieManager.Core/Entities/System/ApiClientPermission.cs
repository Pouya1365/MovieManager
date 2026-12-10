namespace MovieManager.Core.Entities;
/// <summary>Canonical API permission code, e.g. read, sync:pull.</summary>
public sealed class ApiPermissionDefinition
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
}
public sealed class ApiClientPermissionLink
{
    public long ApiClientCredentialId { get; set; }
    public ApiClientCredential? Credential { get; set; }
    public int ApiPermissionDefinitionId { get; set; }
    public ApiPermissionDefinition? Permission { get; set; }
}

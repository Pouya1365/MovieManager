namespace MovieManager.Core.Entities;
public sealed class PluginRegistration
{
    public long Id { get; set; }
    public string PluginId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string ManifestPath { get; set; } = "";
    public string AssemblyPath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string ManifestSha256 { get; set; } = "";
    public string PublisherFingerprint { get; set; } = "";
    public bool SignatureVerified { get; set; }
    public bool IsEnabled { get; set; }
    public bool IsTrusted { get; set; }
    public DateTime DiscoveredUtc { get; set; } = DateTime.UtcNow;
}

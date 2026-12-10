namespace MovieManager.Core.Entities;

/// <summary>A publisher public key explicitly trusted by this local MovieManager installation.</summary>
public sealed class TrustedPluginPublisher
{
    public long Id { get; set; }
    public string Fingerprint { get; set; } = "";
    public string PublisherName { get; set; } = "";
    public string PublicKeyPem { get; set; } = "";
    public DateTime TrustedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? RevokedUtc { get; set; }
}

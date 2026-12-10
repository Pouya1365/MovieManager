using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Extension contract for legally accessible subtitle catalogs.
/// Provider implementations must return source attribution and must not bypass access controls.
/// </summary>
public interface ISubtitleProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    Task<IReadOnlyList<SubtitleProviderResult>> SearchAsync(
        SubtitleProviderSearchRequest request, CancellationToken ct = default);
    Task<SubtitleProviderDownload> DownloadAsync(
        string providerFileId, CancellationToken ct = default);
}

public sealed record SubtitleProviderSearchRequest(
    string Query,
    string LanguageCode,
    string? ImdbId = null,
    int? SeasonNumber = null,
    int? EpisodeNumber = null);

public sealed record SubtitleProviderResult(
    string ProviderId,
    string ProviderFileId,
    string FileName,
    string LanguageCode,
    string? ReleaseName,
    string? DownloadUrl,
    string Attribution,
    bool RequiresAuthentication);

public sealed record SubtitleProviderDownload(
    byte[] Content,
    string FileName,
    string LanguageCode,
    string Attribution);

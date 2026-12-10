using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Providers;

public interface IMovieMetadataProvider
{
    string Name { get; }
    Task<IReadOnlyList<MovieSearchCandidate>> SearchAsync(string query, int? year = null,
        CancellationToken cancellationToken = default);
    Task<MovieMetadata?> GetByIdAsync(string providerId, CancellationToken cancellationToken = default);
}

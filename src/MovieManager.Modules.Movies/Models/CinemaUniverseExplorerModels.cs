namespace MovieManager.Modules.Movies.Models;

public sealed record UniverseExplorerNode(
    int MovieId,
    string Title,
    int? ReleaseYear,
    string WatchStatus,
    string CollectionNames,
    int? OfficialCollectionOrder,
    bool IsRoot);

public sealed record UniverseExplorerEdge(
    int SourceMovieId,
    string SourceTitle,
    int TargetMovieId,
    string TargetTitle,
    string RelationshipType,
    string Source,
    string? CollectionName,
    int? CollectionOrder);

public sealed record UniverseExplorerSnapshot(
    IReadOnlyList<UniverseExplorerNode> Nodes,
    IReadOnlyList<UniverseExplorerEdge> Edges);

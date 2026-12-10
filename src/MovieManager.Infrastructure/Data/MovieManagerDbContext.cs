using System.IO;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;

namespace MovieManager.Infrastructure.Data;

public sealed class MovieManagerDbContext(DbContextOptions<MovieManagerDbContext> options) : DbContext(options)
{
    public DbSet<Movie> Movies => Set<Movie>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<PersonDeathCauseDefinition> PersonDeathCauseDefinitions => Set<PersonDeathCauseDefinition>();
    public DbSet<PersonDeathCauseLink> PersonDeathCauseLinks => Set<PersonDeathCauseLink>();
    public DbSet<MovieCredit> MovieCredits => Set<MovieCredit>();
    public DbSet<TvSeries> TvSeries => Set<TvSeries>();
    public DbSet<Season> Seasons => Set<Season>();
    public DbSet<Episode> Episodes => Set<Episode>();
    public DbSet<EpisodeFile> EpisodeFiles => Set<EpisodeFile>();
    public DbSet<EpisodeSubtitleTrack> EpisodeSubtitleTracks => Set<EpisodeSubtitleTrack>();
    public DbSet<EpisodeAudioTrack> EpisodeAudioTracks => Set<EpisodeAudioTrack>();
    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();
    public DbSet<ProfileFavorite> ProfileFavorites => Set<ProfileFavorite>();
    public DbSet<MovieVersion> MovieVersions => Set<MovieVersion>();
    public DbSet<MovieFile> MovieFiles => Set<MovieFile>();
    public DbSet<MovieFileAttributeDefinition> MovieFileAttributeDefinitions => Set<MovieFileAttributeDefinition>();
    public DbSet<MovieFileAttributeLink> MovieFileAttributeLinks => Set<MovieFileAttributeLink>();
    public DbSet<SubtitleTrack> SubtitleTracks => Set<SubtitleTrack>();
    public DbSet<AudioTrack> AudioTracks => Set<AudioTrack>();
    public DbSet<MovieCollection> MovieCollections => Set<MovieCollection>();
    public DbSet<CollectionMovie> CollectionMovies => Set<CollectionMovie>();
    public DbSet<WatchHistory> WatchHistory => Set<WatchHistory>();
    public DbSet<ProfileCatalogWatchState> ProfileCatalogWatchStates => Set<ProfileCatalogWatchState>();
    public DbSet<ProfileWatchHistory> ProfileWatchHistory => Set<ProfileWatchHistory>();
    public DbSet<PosterAsset> PosterAssets => Set<PosterAsset>();
    public DbSet<ExternalRatingSnapshot> ExternalRatingSnapshots => Set<ExternalRatingSnapshot>();
    public DbSet<MetadataRecord> MetadataRecords => Set<MetadataRecord>();
    public DbSet<MetadataFieldOverride> MetadataFieldOverrides => Set<MetadataFieldOverride>();
    public DbSet<MetadataChangeLog> MetadataChangeLogs => Set<MetadataChangeLog>();
    public DbSet<SyncState> SyncStates => Set<SyncState>();
    public DbSet<LibraryRoot> LibraryRoots => Set<LibraryRoot>();
    public DbSet<LibraryScanRun> LibraryScanRuns => Set<LibraryScanRun>();
    public DbSet<LibraryScanItem> LibraryScanItems => Set<LibraryScanItem>();
    public DbSet<ProductionCompany> ProductionCompanies => Set<ProductionCompany>();
    public DbSet<MovieProductionCompany> MovieProductionCompanies => Set<MovieProductionCompany>();
    public DbSet<MovieSagaCollection> MovieSagaCollections => Set<MovieSagaCollection>();
    public DbSet<MovieSagaCollectionItem> MovieSagaCollectionItems => Set<MovieSagaCollectionItem>();
    public DbSet<MovieAgeRatingDefinition> MovieAgeRatingDefinitions => Set<MovieAgeRatingDefinition>();
    public DbSet<MovieAgeRatingLink> MovieAgeRatingLinks => Set<MovieAgeRatingLink>();
    public DbSet<MovieWatchStatusDefinition> MovieWatchStatusDefinitions => Set<MovieWatchStatusDefinition>();
    public DbSet<MovieWatchStatusLink> MovieWatchStatusLinks => Set<MovieWatchStatusLink>();
    public DbSet<SeriesGenreLink> SeriesGenreLinks => Set<SeriesGenreLink>();
    public DbSet<SeriesCountryLink> SeriesCountryLinks => Set<SeriesCountryLink>();
    public DbSet<SeriesLanguageLink> SeriesLanguageLinks => Set<SeriesLanguageLink>();
    public DbSet<SeriesAgeRatingLink> SeriesAgeRatingLinks => Set<SeriesAgeRatingLink>();
    public DbSet<SeriesWatchStatusLink> SeriesWatchStatusLinks => Set<SeriesWatchStatusLink>();
    public DbSet<MovieGenre> MovieGenres => Set<MovieGenre>();
    public DbSet<MovieGenreLink> MovieGenreLinks => Set<MovieGenreLink>();
    public DbSet<KeywordExternalIdentity> KeywordExternalIdentities => Set<KeywordExternalIdentity>();
    public DbSet<LocationExternalIdentity> LocationExternalIdentities => Set<LocationExternalIdentity>();
    public DbSet<MetadataKeyword> MetadataKeywords => Set<MetadataKeyword>();
    public DbSet<MovieKeywordLink> MovieKeywordLinks => Set<MovieKeywordLink>();
    public DbSet<ProductionCountry> ProductionCountries => Set<ProductionCountry>();
    public DbSet<SpokenLanguage> SpokenLanguages => Set<SpokenLanguage>();
    public DbSet<MovieCountryLink> MovieCountryLinks => Set<MovieCountryLink>();
    public DbSet<MovieLanguageLink> MovieLanguageLinks => Set<MovieLanguageLink>();
    public DbSet<MovieCertification> MovieCertifications => Set<MovieCertification>();
    public DbSet<MovieFinancial> MovieFinancials => Set<MovieFinancial>();
    public DbSet<FilmingLocation> FilmingLocations => Set<FilmingLocation>();
    public DbSet<MovieFilmingLocationLink> MovieFilmingLocationLinks => Set<MovieFilmingLocationLink>();
    public DbSet<MetadataFieldSource> MetadataFieldSources => Set<MetadataFieldSource>();
    public DbSet<MetadataImportSession> MetadataImportSessions => Set<MetadataImportSession>();
    public DbSet<TranslationHistory> TranslationHistories => Set<TranslationHistory>();
    public DbSet<ImdbTop250RankSnapshot> ImdbTop250RankSnapshots => Set<ImdbTop250RankSnapshot>();
    public DbSet<RecommendationFeedback> RecommendationFeedback => Set<RecommendationFeedback>();
    public DbSet<WatchSchedule> WatchSchedules => Set<WatchSchedule>();
    public DbSet<MovieAwardRecord> MovieAwardRecords => Set<MovieAwardRecord>();
    public DbSet<CinemaDnaProfile> CinemaDnaProfiles => Set<CinemaDnaProfile>();
    public DbSet<CinemaDnaTagDefinition> CinemaDnaTagDefinitions => Set<CinemaDnaTagDefinition>();
    public DbSet<CinemaDnaTagLink> CinemaDnaTagLinks => Set<CinemaDnaTagLink>();
    public DbSet<CinemaDnaLocalizedResult> CinemaDnaLocalizedResults => Set<CinemaDnaLocalizedResult>();
    public DbSet<MovieRelationship> MovieRelationships => Set<MovieRelationship>();
    public DbSet<AwardBody> AwardBodies => Set<AwardBody>();
    public DbSet<MovieAwardBodyLink> MovieAwardBodyLinks => Set<MovieAwardBodyLink>();
    public DbSet<PersonAwardRecord> PersonAwardRecords => Set<PersonAwardRecord>();
    public DbSet<Character> Characters => Set<Character>();
    public DbSet<CharacterAppearance> CharacterAppearances => Set<CharacterAppearance>();
    public DbSet<CharacterRelationship> CharacterRelationships => Set<CharacterRelationship>();
    public DbSet<SceneBookmark> SceneBookmarks => Set<SceneBookmark>();
    public DbSet<SeriesFilmingLocationLink> SeriesFilmingLocationLinks => Set<SeriesFilmingLocationLink>();
    public DbSet<ArchiveStorageUnit> ArchiveStorageUnits => Set<ArchiveStorageUnit>();
    public DbSet<ArchiveContainer> ArchiveContainers => Set<ArchiveContainer>();
    public DbSet<ArchiveItemLocation> ArchiveItemLocations => Set<ArchiveItemLocation>();
    public DbSet<FilmJournalEntry> FilmJournalEntries => Set<FilmJournalEntry>();
    public DbSet<FilmJournalTagDefinition> FilmJournalTagDefinitions => Set<FilmJournalTagDefinition>();
    public DbSet<FilmJournalTagLink> FilmJournalTagLinks => Set<FilmJournalTagLink>();
    public DbSet<MediaPreservationRecord> MediaPreservationRecords => Set<MediaPreservationRecord>();
    public DbSet<ProfileSecuritySetting> ProfileSecuritySettings => Set<ProfileSecuritySetting>();
    public DbSet<ProfilePermission> ProfilePermissions => Set<ProfilePermission>();
    public DbSet<SecurityEvent> SecurityEvents => Set<SecurityEvent>();
    public DbSet<CollectionMarketValuation> CollectionMarketValuations => Set<CollectionMarketValuation>();
    public DbSet<CollectionMarketplacePackage> CollectionMarketplacePackages => Set<CollectionMarketplacePackage>();
    public DbSet<CinemaRecommendationEdge> CinemaRecommendationEdges => Set<CinemaRecommendationEdge>();
    public DbSet<PluginRegistration> PluginRegistrations => Set<PluginRegistration>();
    public DbSet<TrustedPluginPublisher> TrustedPluginPublishers => Set<TrustedPluginPublisher>();
    public DbSet<ApiClientCredential> ApiClientCredentials => Set<ApiClientCredential>();
    public DbSet<ApiPermissionDefinition> ApiPermissionDefinitions => Set<ApiPermissionDefinition>();
    public DbSet<ApiClientPermissionLink> ApiClientPermissionLinks => Set<ApiClientPermissionLink>();
    public DbSet<CinemaRecommendationReasonDefinition> CinemaRecommendationReasonDefinitions => Set<CinemaRecommendationReasonDefinition>();
    public DbSet<CinemaRecommendationReasonLink> CinemaRecommendationReasonLinks => Set<CinemaRecommendationReasonLink>();
    public DbSet<MaintenanceRun> MaintenanceRuns => Set<MaintenanceRun>();
    public DbSet<MetadataFieldPreference> MetadataFieldPreferences => Set<MetadataFieldPreference>();
    public DbSet<DeviceSyncChange> DeviceSyncChanges => Set<DeviceSyncChange>();
    public DbSet<SyncServerChange> SyncServerChanges => Set<SyncServerChange>();
    public DbSet<SyncServerDevice> SyncServerDevices => Set<SyncServerDevice>();
    public DbSet<SyncServerConflict> SyncServerConflicts => Set<SyncServerConflict>();
    public DbSet<CommandCenterEvent> CommandCenterEvents => Set<CommandCenterEvent>();
    public DbSet<MovieAcquisitionRequest> MovieAcquisitionRequests => Set<MovieAcquisitionRequest>();
    public DbSet<MediaLendingRecord> MediaLendingRecords => Set<MediaLendingRecord>();
    public DbSet<ExternalImportRun> ExternalImportRuns => Set<ExternalImportRun>();
    public DbSet<MediaFileHistoryEntry> MediaFileHistoryEntries => Set<MediaFileHistoryEntry>();
    public DbSet<ArchiveDrivePresence> ArchiveDrivePresences => Set<ArchiveDrivePresence>();
    public DbSet<GeneratedMovieSynopsis> GeneratedMovieSynopses => Set<GeneratedMovieSynopsis>();
    public DbSet<UpcomingMovieRecord> UpcomingMovieRecords => Set<UpcomingMovieRecord>();
    public DbSet<CatalogRelationship> CatalogRelationships => Set<CatalogRelationship>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserProfile>().HasIndex(x => x.SyncKey).IsUnique();
        modelBuilder.Entity<SyncServerDevice>().HasKey(x => new { x.ProfileId, x.DeviceId });
        modelBuilder.Entity<SyncServerChange>().HasIndex(x => new { x.ProfileId, x.DeviceId, x.ClientChangeId }).IsUnique();
        modelBuilder.Entity<SyncServerChange>().HasIndex(x => new { x.ProfileId, x.EntityType, x.EntityKey, x.Version }).IsUnique();
        modelBuilder.Entity<SyncServerConflict>().HasIndex(x => new { x.ProfileId, x.DeviceId, x.ClientChangeId }).IsUnique();
        modelBuilder.Entity<ProfileSecuritySetting>().HasKey(x => x.ProfileId);
        modelBuilder.Entity<ProfileSecuritySetting>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ProfilePermission>().HasIndex(x => new { x.ProfileId, x.ModuleKey }).IsUnique();
        modelBuilder.Entity<ProfilePermission>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MetadataChangeLog>().HasIndex(x => x.ActorProfileId);
        modelBuilder.Entity<SecurityEvent>().HasIndex(x => x.CreatedUtc);
        modelBuilder.Entity<CollectionMarketValuation>().HasIndex(x => new { x.ProfileId, x.CollectionId, x.ValuedUtc });
        modelBuilder.Entity<CollectionMarketplacePackage>().HasIndex(x => x.PackageGuid).IsUnique();
        modelBuilder.Entity<CinemaRecommendationEdge>().HasIndex(x => new { x.ProfileId, x.SourceMovieId, x.TargetMovieId }).IsUnique();
        modelBuilder.Entity<PluginRegistration>().HasIndex(x => x.PluginId).IsUnique();
        modelBuilder.Entity<TrustedPluginPublisher>().HasIndex(x => x.Fingerprint).IsUnique();
        modelBuilder.Entity<ApiClientCredential>().HasIndex(x => x.TokenHash).IsUnique();
        modelBuilder.Entity<ApiPermissionDefinition>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ApiClientPermissionLink>().HasKey(x => new { x.ApiClientCredentialId, x.ApiPermissionDefinitionId });
        modelBuilder.Entity<ApiClientPermissionLink>().HasOne(x => x.Credential).WithMany(x => x.PermissionLinks)
            .HasForeignKey(x => x.ApiClientCredentialId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ApiClientPermissionLink>().HasOne(x => x.Permission).WithMany()
            .HasForeignKey(x => x.ApiPermissionDefinitionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ApiClientCredential>().Navigation(x => x.PermissionLinks).AutoInclude();
        modelBuilder.Entity<ApiClientPermissionLink>().Navigation(x => x.Permission).AutoInclude();
        modelBuilder.Entity<CinemaRecommendationReasonDefinition>().HasIndex(x => x.Text).IsUnique();
        modelBuilder.Entity<CinemaRecommendationReasonLink>().HasKey(x => new { x.CinemaRecommendationEdgeId, x.CinemaRecommendationReasonDefinitionId });
        modelBuilder.Entity<CinemaRecommendationReasonLink>().HasOne(x => x.Edge).WithMany(x => x.ReasonLinks)
            .HasForeignKey(x => x.CinemaRecommendationEdgeId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CinemaRecommendationReasonLink>().HasOne(x => x.Reason).WithMany()
            .HasForeignKey(x => x.CinemaRecommendationReasonDefinitionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CinemaRecommendationEdge>().Navigation(x => x.ReasonLinks).AutoInclude();
        modelBuilder.Entity<CinemaRecommendationReasonLink>().Navigation(x => x.Reason).AutoInclude();

        modelBuilder.Entity<MaintenanceRun>().HasIndex(x => new { x.JobKey, x.StartedUtc });
        modelBuilder.Entity<MetadataFieldPreference>().HasIndex(x => new { x.CatalogType, x.FieldKey }).IsUnique();
        modelBuilder.Entity<DeviceSyncChange>().HasIndex(x => new { x.DeviceId, x.State, x.ChangedUtc });
        modelBuilder.Entity<CommandCenterEvent>().HasIndex(x => new { x.IsResolved, x.CreatedUtc });
        modelBuilder.Entity<MovieAcquisitionRequest>().HasIndex(x => new { x.ProfileId, x.Status, x.Priority });
        modelBuilder.Entity<MovieAcquisitionRequest>().HasOne<UserProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieAcquisitionRequest>().HasOne<Movie>().WithMany().HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MediaLendingRecord>().HasIndex(x => new { x.ProfileId, x.Status, x.DueUtc });
        modelBuilder.Entity<MediaLendingRecord>().HasOne<UserProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MediaLendingRecord>().HasOne<MovieFile>().WithMany().HasForeignKey(x => x.MovieFileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MediaLendingRecord>().HasOne<EpisodeFile>().WithMany().HasForeignKey(x => x.EpisodeFileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ExternalImportRun>().HasIndex(x => new { x.Provider, x.StartedUtc });
        modelBuilder.Entity<MediaFileHistoryEntry>().HasIndex(x => new { x.CatalogType, x.MediaFileId, x.OccurredUtc });
        modelBuilder.Entity<ArchiveDrivePresence>().HasIndex(x => x.StorageUnitId).IsUnique();
        modelBuilder.Entity<ArchiveDrivePresence>().HasOne<ArchiveStorageUnit>().WithMany().HasForeignKey(x => x.StorageUnitId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<GeneratedMovieSynopsis>().HasIndex(x => new { x.MovieId, x.LanguageCode, x.GeneratedUtc });
        modelBuilder.Entity<GeneratedMovieSynopsis>().HasOne<Movie>().WithMany().HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<UpcomingMovieRecord>().HasIndex(x => new { x.TmdbId, x.RegionCode }).IsUnique();
        modelBuilder.Entity<CatalogRelationship>().HasIndex(x => new { x.SourceCatalogType, x.SourceCatalogId, x.TargetCatalogType, x.TargetCatalogId, x.RelationshipType }).IsUnique();
        modelBuilder.Entity<CollectionMarketValuation>().HasOne<UserProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CollectionMarketValuation>().HasOne<MovieCollection>().WithMany().HasForeignKey(x => x.CollectionId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<CollectionMarketplacePackage>().HasOne<UserProfile>().WithMany().HasForeignKey(x => x.OwnerProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CollectionMarketplacePackage>().HasOne<MovieCollection>().WithMany().HasForeignKey(x => x.SourceCollectionId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<CinemaRecommendationEdge>().HasOne<UserProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CinemaRecommendationEdge>().HasOne<Movie>().WithMany().HasForeignKey(x => x.SourceMovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CinemaRecommendationEdge>().HasOne<Movie>().WithMany().HasForeignKey(x => x.TargetMovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ApiClientCredential>().HasOne<UserProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SecurityEvent>().HasOne<UserProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<AwardBody>().HasIndex(x => x.NameEnglish).HasDatabaseName("IX_AwardBodies_NameEnglish").IsUnique();
        modelBuilder.Entity<PersonAwardRecord>().HasIndex(x => new { x.PersonId, x.AwardBodyId, x.CeremonyYear, x.Category, x.WorkTitle }).HasDatabaseName("IX_PersonAwardRecords_Dedup").IsUnique();
        modelBuilder.Entity<MovieAwardBodyLink>().HasKey(x => new { x.MovieAwardRecordId, x.AwardBodyId });
        modelBuilder.Entity<MovieAwardBodyLink>().HasOne(x => x.MovieAwardRecord).WithMany(x => x.AwardBodyLinks).HasForeignKey(x => x.MovieAwardRecordId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieAwardBodyLink>().HasOne(x => x.AwardBody).WithMany().HasForeignKey(x => x.AwardBodyId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<MovieAwardRecord>().Navigation(x => x.AwardBodyLinks).AutoInclude();
        modelBuilder.Entity<MovieAwardBodyLink>().Navigation(x => x.AwardBody).AutoInclude();
        modelBuilder.Entity<PersonAwardRecord>().HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<PersonAwardRecord>().HasOne(x => x.AwardBody).WithMany().HasForeignKey(x => x.AwardBodyId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Character>().HasIndex(x => new { x.ExternalProvider, x.ExternalId }).HasDatabaseName("IX_Characters_ExternalIdentity").IsUnique();
        modelBuilder.Entity<CharacterAppearance>().HasIndex(x => new { x.CharacterId, x.MovieId, x.EpisodeId, x.PersonId, x.AppearanceType }).HasDatabaseName("IX_CharacterAppearances_Dedup").IsUnique();
        modelBuilder.Entity<CharacterAppearance>().HasOne(x => x.Character).WithMany().HasForeignKey(x => x.CharacterId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CharacterAppearance>().HasOne(x => x.Movie).WithMany().HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CharacterAppearance>().HasOne(x => x.Episode).WithMany().HasForeignKey(x => x.EpisodeId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CharacterAppearance>().HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<CharacterRelationship>().HasIndex(x => new { x.SourceCharacterId, x.TargetCharacterId, x.RelationshipType }).HasDatabaseName("IX_CharacterRelationships_Dedup").IsUnique();
        modelBuilder.Entity<CharacterRelationship>().HasOne(x => x.SourceCharacter).WithMany().HasForeignKey(x => x.SourceCharacterId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CharacterRelationship>().HasOne(x => x.TargetCharacter).WithMany().HasForeignKey(x => x.TargetCharacterId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SceneBookmark>().HasIndex(x => new { x.ProfileId, x.MovieFileId, x.EpisodeFileId, x.PositionSeconds }).HasDatabaseName("IX_SceneBookmarks_Profile_MovieFile_EpisodeFile_Position");
        modelBuilder.Entity<SceneBookmark>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SceneBookmark>().HasOne(x => x.MovieFile).WithMany().HasForeignKey(x => x.MovieFileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SceneBookmark>().HasOne(x => x.EpisodeFile).WithMany().HasForeignKey(x => x.EpisodeFileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SeriesFilmingLocationLink>().HasKey(x => new { x.TvSeriesId, x.FilmingLocationId });
        modelBuilder.Entity<SeriesFilmingLocationLink>().HasOne(x => x.TvSeries).WithMany().HasForeignKey(x => x.TvSeriesId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SeriesFilmingLocationLink>().HasOne(x => x.Location).WithMany().HasForeignKey(x => x.FilmingLocationId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ArchiveStorageUnit>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<ArchiveContainer>().HasIndex(x => new { x.StorageUnitId, x.Code }).IsUnique();
        modelBuilder.Entity<ArchiveContainer>().HasOne(x => x.StorageUnit).WithMany().HasForeignKey(x => x.StorageUnitId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ArchiveItemLocation>().HasIndex(x => x.InventoryNumber).IsUnique();
        modelBuilder.Entity<ArchiveItemLocation>().HasIndex(x => new { x.MovieFileId, x.EpisodeFileId });
        modelBuilder.Entity<ArchiveItemLocation>().HasOne(x => x.MovieFile).WithMany().HasForeignKey(x => x.MovieFileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ArchiveItemLocation>().HasOne(x => x.EpisodeFile).WithMany().HasForeignKey(x => x.EpisodeFileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ArchiveItemLocation>().HasOne(x => x.StorageUnit).WithMany().HasForeignKey(x => x.StorageUnitId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ArchiveItemLocation>().HasOne(x => x.Container).WithMany().HasForeignKey(x => x.ContainerId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<FilmJournalTagDefinition>().HasIndex(x => x.Name).IsUnique();
        modelBuilder.Entity<FilmJournalTagLink>().HasKey(x => new { x.FilmJournalEntryId, x.FilmJournalTagDefinitionId });
        modelBuilder.Entity<FilmJournalTagLink>().HasOne(x => x.FilmJournalEntry).WithMany(x => x.TagLinks)
            .HasForeignKey(x => x.FilmJournalEntryId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<FilmJournalTagLink>().HasOne(x => x.Tag).WithMany()
            .HasForeignKey(x => x.FilmJournalTagDefinitionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FilmJournalEntry>().Navigation(x => x.TagLinks).AutoInclude();
        modelBuilder.Entity<FilmJournalTagLink>().Navigation(x => x.Tag).AutoInclude();
        modelBuilder.Entity<FilmJournalEntry>().HasIndex(x => new { x.ProfileId, x.MovieId, x.WatchedAtUtc });
        modelBuilder.Entity<FilmJournalEntry>().HasOne(x => x.Profile).WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<FilmJournalEntry>().HasOne(x => x.Movie).WithMany().HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MediaPreservationRecord>().HasIndex(x => new { x.CatalogType, x.MediaFileId, x.CapturedUtc });

        modelBuilder.Entity<RecommendationFeedback>().HasIndex(x => new { x.ProfileId, x.CatalogType, x.CatalogItemId }).IsUnique();
        modelBuilder.Entity<WatchSchedule>().HasIndex(x => new { x.ProfileId, x.PlannedStartUtc, x.Status });
        modelBuilder.Entity<WatchSchedule>().HasOne<UserProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CinemaDnaLocalizedResult>().HasIndex(x => new { x.MovieId, x.LanguageCode }).IsUnique();
        modelBuilder.Entity<CinemaDnaLocalizedResult>().HasOne(x => x.Movie).WithMany()
            .HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CinemaDnaTagDefinition>().HasIndex(x => new { x.Category, x.Text }).IsUnique();
        modelBuilder.Entity<CinemaDnaTagLink>().HasKey(x => new { x.CinemaDnaProfileId, x.CinemaDnaTagDefinitionId });
        modelBuilder.Entity<CinemaDnaTagLink>().HasOne(x => x.Profile).WithMany(x => x.TagLinks)
            .HasForeignKey(x => x.CinemaDnaProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CinemaDnaTagLink>().HasOne(x => x.Tag).WithMany()
            .HasForeignKey(x => x.CinemaDnaTagDefinitionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<CinemaDnaProfile>().Navigation(x => x.TagLinks).AutoInclude();
        modelBuilder.Entity<CinemaDnaTagLink>().Navigation(x => x.Tag).AutoInclude();
        modelBuilder.Entity<CinemaDnaProfile>().HasIndex(x => x.MovieId).IsUnique();
        modelBuilder.Entity<CinemaDnaProfile>().HasOne(x => x.Movie).WithMany().HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieRelationship>().HasIndex(x => new { x.SourceMovieId, x.TargetMovieId, x.RelationshipType }).IsUnique();
        modelBuilder.Entity<MovieRelationship>().HasOne(x => x.SourceMovie).WithMany().HasForeignKey(x => x.SourceMovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieRelationship>().HasOne(x => x.TargetMovie).WithMany().HasForeignKey(x => x.TargetMovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieAwardRecord>().HasIndex(x => new { x.MovieId, x.Provider, x.SourceNominationId })
            .IsUnique().HasDatabaseName("UX_MovieAwardRecords_SourceIdentity").HasFilter("SourceNominationId IS NOT NULL");
        modelBuilder.Entity<MovieAwardRecord>().Property(x => x.NominationOrdinal).HasDefaultValue(0);
        // The null-safe fallback expression index is managed by the migration runner.
        modelBuilder.Entity<MovieAwardRecord>().HasOne<Movie>().WithMany().HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<RecommendationFeedback>().HasOne<UserProfile>().WithMany()
            .HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ProductionCompany>().HasIndex(x => x.TmdbId).IsUnique();
        modelBuilder.Entity<ProductionCompany>().HasIndex(x => x.ImdbId).IsUnique();
        modelBuilder.Entity<MovieProductionCompany>().HasKey(x => new { x.MovieId, x.ProductionCompanyId });
        modelBuilder.Entity<MovieProductionCompany>().HasOne(x => x.Movie).WithMany().HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieProductionCompany>().HasOne(x => x.ProductionCompany).WithMany(x => x.Movies).HasForeignKey(x => x.ProductionCompanyId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<MovieSagaCollection>().HasIndex(x => x.TmdbId).IsUnique();
        modelBuilder.Entity<MovieSagaCollectionItem>().HasKey(x => new { x.MovieSagaCollectionId, x.MovieId });
        modelBuilder.Entity<MovieSagaCollectionItem>().HasOne(x => x.Collection).WithMany(x => x.Movies).HasForeignKey(x => x.MovieSagaCollectionId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieSagaCollectionItem>().HasOne(x => x.Movie).WithMany().HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<MovieAgeRatingDefinition>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<MovieAgeRatingLink>().HasKey(x => new { x.MovieId, x.MovieAgeRatingDefinitionId });
        modelBuilder.Entity<MovieAgeRatingLink>().HasIndex(x => x.MovieId).IsUnique();
        modelBuilder.Entity<MovieAgeRatingLink>().HasOne(x => x.Movie).WithOne(x => x.AgeRatingLink)
            .HasForeignKey<MovieAgeRatingLink>(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieAgeRatingLink>().HasOne(x => x.Rating).WithMany(x => x.Movies)
            .HasForeignKey(x => x.MovieAgeRatingDefinitionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<MovieWatchStatusDefinition>().HasIndex(x => x.Code).IsUnique();
        modelBuilder.Entity<MovieWatchStatusLink>().HasKey(x => new { x.MovieId, x.MovieWatchStatusDefinitionId });
        modelBuilder.Entity<MovieWatchStatusLink>().HasIndex(x => x.MovieId).IsUnique();
        modelBuilder.Entity<MovieWatchStatusLink>().HasOne(x => x.Movie).WithOne(x => x.WatchStatusLink)
            .HasForeignKey<MovieWatchStatusLink>(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieWatchStatusLink>().HasOne(x => x.Status).WithMany(x => x.Movies)
            .HasForeignKey(x => x.MovieWatchStatusDefinitionId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<MovieGenre>().HasIndex(x => x.TmdbId).IsUnique();
        modelBuilder.Entity<MovieGenre>().HasIndex(x => x.NameEnglish).IsUnique();
        modelBuilder.Entity<MovieGenreLink>().HasKey(x => new { x.MovieId, x.MovieGenreId });
        modelBuilder.Entity<MovieGenreLink>().HasOne(x => x.Movie).WithMany(x => x.GenreLinks).HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieGenreLink>().HasOne(x => x.Genre).WithMany(x => x.Movies).HasForeignKey(x => x.MovieGenreId).OnDelete(DeleteBehavior.Restrict);

        // Series use the same standardized dictionaries as movies, but their own FK links.
        modelBuilder.Entity<SeriesGenreLink>().HasKey(x => new { x.TvSeriesId, x.MovieGenreId });
        modelBuilder.Entity<SeriesGenreLink>().HasOne(x => x.TvSeries).WithMany(x => x.GenreLinks)
            .HasForeignKey(x => x.TvSeriesId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SeriesGenreLink>().HasOne(x => x.Genre).WithMany()
            .HasForeignKey(x => x.MovieGenreId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<SeriesCountryLink>().HasKey(x => new { x.TvSeriesId, x.CountryCode });
        modelBuilder.Entity<SeriesCountryLink>().HasOne(x => x.TvSeries).WithMany(x => x.CountryLinks)
            .HasForeignKey(x => x.TvSeriesId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SeriesCountryLink>().HasOne(x => x.Country).WithMany()
            .HasForeignKey(x => x.CountryCode).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<SeriesLanguageLink>().HasKey(x => new { x.TvSeriesId, x.LanguageCode });
        modelBuilder.Entity<SeriesLanguageLink>().HasOne(x => x.TvSeries).WithMany(x => x.LanguageLinks)
            .HasForeignKey(x => x.TvSeriesId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SeriesLanguageLink>().HasOne(x => x.Language).WithMany()
            .HasForeignKey(x => x.LanguageCode).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<SeriesAgeRatingLink>().HasKey(x => x.TvSeriesId);
        modelBuilder.Entity<SeriesAgeRatingLink>().HasOne(x => x.TvSeries).WithOne(x => x.AgeRatingLink)
            .HasForeignKey<SeriesAgeRatingLink>(x => x.TvSeriesId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SeriesAgeRatingLink>().HasOne(x => x.Rating).WithMany()
            .HasForeignKey(x => x.MovieAgeRatingDefinitionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<SeriesWatchStatusLink>().HasKey(x => x.TvSeriesId);
        modelBuilder.Entity<SeriesWatchStatusLink>().HasOne(x => x.TvSeries).WithOne(x => x.WatchStatusLink)
            .HasForeignKey<SeriesWatchStatusLink>(x => x.TvSeriesId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SeriesWatchStatusLink>().HasOne(x => x.Status).WithMany()
            .HasForeignKey(x => x.MovieWatchStatusDefinitionId).OnDelete(DeleteBehavior.Restrict);
        // AutoInclude makes unmapped compatibility properties readable without any legacy columns.
        modelBuilder.Entity<MovieGenreLink>().Navigation(x => x.Genre).AutoInclude();
        modelBuilder.Entity<MovieAgeRatingLink>().Navigation(x => x.Rating).AutoInclude();
        modelBuilder.Entity<MovieWatchStatusLink>().Navigation(x => x.Status).AutoInclude();
        modelBuilder.Entity<SeriesGenreLink>().Navigation(x => x.Genre).AutoInclude();
        modelBuilder.Entity<SeriesAgeRatingLink>().Navigation(x => x.Rating).AutoInclude();
        modelBuilder.Entity<SeriesWatchStatusLink>().Navigation(x => x.Status).AutoInclude();
        foreach (var name in new[] { nameof(Movie.GenreLinks), nameof(Movie.CountryLinks), nameof(Movie.LanguageLinks), nameof(Movie.AgeRatingLink), nameof(Movie.WatchStatusLink) })
            modelBuilder.Entity<Movie>().Navigation(name).AutoInclude();
        foreach (var name in new[] { nameof(global::MovieManager.Core.Entities.TvSeries.GenreLinks), nameof(global::MovieManager.Core.Entities.TvSeries.CountryLinks), nameof(global::MovieManager.Core.Entities.TvSeries.LanguageLinks), nameof(global::MovieManager.Core.Entities.TvSeries.AgeRatingLink), nameof(global::MovieManager.Core.Entities.TvSeries.WatchStatusLink) })
            modelBuilder.Entity<TvSeries>().Navigation(name).AutoInclude();
        modelBuilder.Entity<MovieFileAttributeDefinition>().HasIndex(x => new { x.Category, x.Code }).IsUnique();
        modelBuilder.Entity<MovieFileAttributeLink>().HasKey(x => new { x.MovieFileId, x.DefinitionId });
        modelBuilder.Entity<MovieFileAttributeLink>().HasOne(x => x.MovieFile).WithMany(x => x.Attributes)
            .HasForeignKey(x => x.MovieFileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieFileAttributeLink>().HasOne(x => x.Definition).WithMany(x => x.MovieFiles)
            .HasForeignKey(x => x.DefinitionId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<MovieFile>().Navigation(x => x.Attributes).AutoInclude();
        modelBuilder.Entity<MovieFileAttributeLink>().Navigation(x => x.Definition).AutoInclude();
        modelBuilder.Entity<MetadataKeyword>().HasIndex(x => x.TmdbId).IsUnique();
        modelBuilder.Entity<KeywordExternalIdentity>().HasKey(x => new { x.Provider, x.ExternalId });
        modelBuilder.Entity<KeywordExternalIdentity>().HasOne(x => x.Keyword).WithMany()
            .HasForeignKey(x => x.MetadataKeywordId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<LocationExternalIdentity>().HasKey(x => new { x.Provider, x.ExternalId });
        modelBuilder.Entity<LocationExternalIdentity>().HasOne(x => x.Location).WithMany()
            .HasForeignKey(x => x.FilmingLocationId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<MovieKeywordLink>().HasKey(x => new { x.MovieId, x.MetadataKeywordId });
        modelBuilder.Entity<MovieKeywordLink>().HasOne(x => x.Movie).WithMany().HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieKeywordLink>().HasOne(x => x.Keyword).WithMany(x => x.Movies).HasForeignKey(x => x.MetadataKeywordId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ProductionCountry>().HasKey(x => x.IsoCode);
        modelBuilder.Entity<SpokenLanguage>().HasKey(x => x.IsoCode);
        modelBuilder.Entity<MovieCountryLink>().HasKey(x => new { x.MovieId, x.CountryCode });
        modelBuilder.Entity<MovieCountryLink>().HasOne(x => x.Movie).WithMany(x => x.CountryLinks).HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieCountryLink>().HasOne(x => x.Country).WithMany().HasForeignKey(x => x.CountryCode).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<MovieLanguageLink>().HasKey(x => new { x.MovieId, x.LanguageCode });
        modelBuilder.Entity<MovieLanguageLink>().HasOne(x => x.Movie).WithMany(x => x.LanguageLinks).HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieLanguageLink>().HasOne(x => x.Language).WithMany().HasForeignKey(x => x.LanguageCode).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<MovieCertification>().HasIndex(x => new { x.MovieId, x.CountryCode, x.SourceProvider }).IsUnique();
        modelBuilder.Entity<MovieFinancial>().HasIndex(x => new { x.MovieId, x.FinancialType, x.CurrencyCode, x.SourceProvider }).IsUnique();
        modelBuilder.Entity<FilmingLocation>().HasIndex(x => x.ExternalPlaceId);
        modelBuilder.Entity<MovieFilmingLocationLink>().HasKey(x => new { x.MovieId, x.FilmingLocationId });
        modelBuilder.Entity<MovieFilmingLocationLink>().HasOne(x => x.Movie).WithMany().HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieFilmingLocationLink>().HasOne(x => x.Location).WithMany().HasForeignKey(x => x.FilmingLocationId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<MetadataFieldSource>().HasIndex(x => new { x.EntityType, x.EntityId, x.FieldName }).IsUnique();
        modelBuilder.Entity<MetadataImportSession>().HasKey(x => x.Id);
        modelBuilder.Entity<MetadataImportSession>().HasIndex(x => new { x.Status, x.ExpiresUtc });
        modelBuilder.Entity<TranslationHistory>().HasIndex(x => new { x.EntityType, x.EntityId, x.FieldName, x.CreatedUtc });
        modelBuilder.Entity<ImdbTop250RankSnapshot>().HasIndex(x => new { x.ImdbId, x.CapturedUtc });
        modelBuilder.Entity<ImdbTop250RankSnapshot>().HasIndex(x => new { x.CapturedUtc, x.ImdbId }).IsUnique();

        modelBuilder.Entity<PersonDeathCauseDefinition>().HasIndex(x => new { x.TitleEnglish, x.TitlePersian }).IsUnique();
        modelBuilder.Entity<PersonDeathCauseLink>().HasKey(x => x.PersonId);
        modelBuilder.Entity<PersonDeathCauseLink>().HasOne(x => x.Person).WithOne(x => x.DeathCauseLink)
            .HasForeignKey<PersonDeathCauseLink>(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<PersonDeathCauseLink>().HasOne(x => x.Definition).WithMany(x => x.People)
            .HasForeignKey(x => x.PersonDeathCauseDefinitionId).OnDelete(DeleteBehavior.Restrict);
        // Existing screens that load a Person continue to see the selected definition.
        modelBuilder.Entity<Person>().Navigation(x => x.DeathCauseLink).AutoInclude();
        modelBuilder.Entity<PersonDeathCauseLink>().Navigation(x => x.Definition).AutoInclude();
        modelBuilder.Entity<Person>().HasIndex(x => x.ImdbId).IsUnique();
        modelBuilder.Entity<Person>().HasIndex(x => x.TmdbId).IsUnique();
        modelBuilder.Entity<MovieCredit>().HasOne(x => x.Movie).WithMany(x => x.MovieCredits)
            .HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieCredit>().HasOne(x => x.Person).WithMany(x => x.MovieCredits)
            .HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieCredit>().HasIndex(x => new { x.MovieId, x.PersonId, x.CreditType, x.CharacterName });

        modelBuilder.Entity<ExternalRatingSnapshot>().HasOne(x => x.Movie).WithMany()
            .HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ExternalRatingSnapshot>().HasIndex(x => new { x.MovieId, x.Provider, x.CapturedUtc });
        modelBuilder.Entity<MetadataRecord>().HasIndex(x => new
            { x.CatalogType, x.CatalogItemId, x.Provider, x.ProviderItemId, x.FieldName });
        modelBuilder.Entity<MetadataFieldOverride>().HasIndex(x => new
            { x.CatalogType, x.CatalogItemId, x.FieldName }).IsUnique();
        modelBuilder.Entity<MetadataChangeLog>().HasIndex(x => new
            { x.CatalogType, x.CatalogItemId, x.ChangedUtc });
        modelBuilder.Entity<Movie>().HasIndex(x => x.ImdbId).IsUnique();
        modelBuilder.Entity<Movie>().HasIndex(x => x.TmdbId).IsUnique();
        modelBuilder.Entity<TvSeries>().HasIndex(x => x.ImdbId).IsUnique();
        modelBuilder.Entity<TvSeries>().HasIndex(x => x.TmdbId).IsUnique();
        modelBuilder.Entity<TvSeries>().HasIndex(x => x.TvmazeId).IsUnique();
        modelBuilder.Entity<Episode>().HasIndex(x => x.TvmazeEpisodeId).IsUnique();
        modelBuilder.Entity<Episode>().HasIndex(x => x.AirStampUtc);

        modelBuilder.Entity<ProfileFavorite>().HasOne(x => x.Profile).WithMany()
            .HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ProfileFavorite>().HasIndex(x => new { x.ProfileId, x.FavoriteType, x.Value }).IsUnique();

        modelBuilder.Entity<Season>().HasIndex(x => new { x.TvSeriesId, x.SeasonNumber }).IsUnique();
        modelBuilder.Entity<Episode>().HasIndex(x => new { x.SeasonId, x.EpisodeNumber }).IsUnique();
        modelBuilder.Entity<Season>().HasOne(x => x.TvSeries).WithMany(x => x.Seasons)
            .HasForeignKey(x => x.TvSeriesId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Episode>().HasOne(x => x.Season).WithMany(x => x.Episodes)
            .HasForeignKey(x => x.SeasonId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<EpisodeFile>().HasOne(x => x.Episode).WithMany()
            .HasForeignKey(x => x.EpisodeId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<EpisodeFile>().HasIndex(x => x.FilePath).IsUnique();
        modelBuilder.Entity<EpisodeFile>().HasIndex(x => x.EpisodeId);
        modelBuilder.Entity<EpisodeFile>().HasIndex(x => new { x.EpisodeId, x.IsPreferred });
        modelBuilder.Entity<EpisodeSubtitleTrack>().HasOne(x => x.EpisodeFile).WithMany()
            .HasForeignKey(x => x.EpisodeFileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<EpisodeSubtitleTrack>().HasIndex(x => x.EpisodeFileId);
        modelBuilder.Entity<EpisodeAudioTrack>().HasOne(x => x.EpisodeFile).WithMany()
            .HasForeignKey(x => x.EpisodeFileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<EpisodeAudioTrack>().HasIndex(x => x.EpisodeFileId);
        modelBuilder.Entity<MovieVersion>().HasOne(x => x.Movie).WithMany(x => x.Versions)
            .HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieFile>().HasOne(x => x.Movie).WithMany(x => x.Files)
            .HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SubtitleTrack>().HasIndex(x => x.MovieFileId);
        modelBuilder.Entity<AudioTrack>().HasIndex(x => x.MovieFileId);
        modelBuilder.Entity<CollectionMovie>().HasKey(x => new { x.MovieCollectionId, x.MovieId });
        modelBuilder.Entity<CollectionMovie>().HasOne(x => x.Collection).WithMany(x => x.Movies)
            .HasForeignKey(x => x.MovieCollectionId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<CollectionMovie>().HasOne(x => x.Movie).WithMany()
            .HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<MovieCollection>().HasIndex(x => new { x.OwnerProfileId, x.Name });
        modelBuilder.Entity<MovieCollection>().HasOne<UserProfile>().WithMany()
            .HasForeignKey(x => x.OwnerProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<LibraryRoot>().HasIndex(x => x.Path).IsUnique();
        modelBuilder.Entity<LibraryScanRun>().HasIndex(x => x.StartedUtc);
        modelBuilder.Entity<LibraryScanItem>().HasIndex(x => new { x.ScanRunId, x.Status });
        modelBuilder.Entity<WatchHistory>().HasOne(x => x.Movie).WithMany(x => x.WatchHistory)
            .HasForeignKey(x => x.MovieId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ProfileCatalogWatchState>().HasOne<UserProfile>()
            .WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ProfileCatalogWatchState>()
            .HasIndex(x => new { x.ProfileId, x.CatalogType, x.CatalogItemId }).IsUnique();
        modelBuilder.Entity<ProfileWatchHistory>().HasOne<UserProfile>()
            .WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ProfileWatchHistory>()
            .HasIndex(x => new { x.ProfileId, x.WatchedAtUtc });
    }

    private static readonly HashSet<string> AuditedEntityTypes = new(StringComparer.Ordinal)
    {
        nameof(Movie), nameof(TvSeries), nameof(Person), nameof(MovieCredit), nameof(MovieVersion),
        nameof(MovieAwardRecord), nameof(PersonAwardRecord), nameof(MetadataFieldOverride),
        nameof(ProductionCompany), nameof(FilmingLocation), nameof(ArchiveStorageUnit),
        nameof(ArchiveContainer), nameof(ArchiveItemLocation), nameof(Character),
        nameof(CharacterAppearance), nameof(CharacterRelationship)
    };

    private void AppendAuditEntries()
    {
        var pending = new List<MetadataChangeLog>();
        foreach (var entry in ChangeTracker.Entries().Where(x => x.State is EntityState.Modified or EntityState.Deleted))
        {
            var type = entry.Metadata.ClrType.Name;
            if (!AuditedEntityTypes.Contains(type) || string.Equals(AuditActorContext.SuppressedEntityType, type, StringComparison.Ordinal)) continue;
            var keyProperties = entry.Metadata.FindPrimaryKey()?.Properties;
            var key = keyProperties is null ? "" : string.Join(",", keyProperties.Select(k => Convert.ToString(entry.Property(k.Name).CurrentValue ?? entry.Property(k.Name).OriginalValue, System.Globalization.CultureInfo.InvariantCulture)));
            foreach (var property in entry.Properties)
            {
                if (entry.State == EntityState.Modified && !property.IsModified) continue;
                if ((keyProperties?.Any(k => k.Name == property.Metadata.Name) ?? false) || property.Metadata.Name.EndsWith("Utc", StringComparison.Ordinal)) continue;
                var oldValue = property.OriginalValue;
                var newValue = entry.State == EntityState.Deleted ? null : property.CurrentValue;
                if (entry.State == EntityState.Modified && Equals(oldValue, newValue)) continue;
                if (!int.TryParse(key, out var catalogItemId)) continue;
                if (MetadataChangeLogs.Local.Any(x => x.CatalogType == type && x.CatalogItemId == catalogItemId && x.FieldName == property.Metadata.Name)) continue;
                pending.Add(new MetadataChangeLog
                {
                    CatalogType = type, CatalogItemId = catalogItemId, FieldName = property.Metadata.Name,
                    OldValue = System.Text.Json.JsonSerializer.Serialize(oldValue, oldValue?.GetType() ?? typeof(object)),
                    NewValue = entry.State == EntityState.Deleted ? null : System.Text.Json.JsonSerializer.Serialize(newValue, newValue?.GetType() ?? typeof(object)),
                    SourceProvider = AuditActorContext.SourceProvider,
                    ChangeType = entry.State == EntityState.Deleted ? "Delete" : "Update",
                    ActorProfileId = AuditActorContext.ProfileId, ChangedUtc = DateTime.UtcNow
                });
            }
        }
        if (pending.Count > 0) MetadataChangeLogs.AddRange(pending);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var changes = MovieDimensionWriter.Capture(this);
        var personChanges = PersonDeathCauseWriter.Capture(this);
        var fileChanges = MovieFileAttributeWriter.Capture(this);
        var tagChanges = FilmJournalTagWriter.Capture(this);
        var dnaChanges = CinemaDnaTagWriter.Capture(this);
        var apiPermissionChanges = SharedList3NfWriter.CapturePermissions(this);
        var recommendationReasonChanges = SharedList3NfWriter.CaptureReasons(this);
        var awardOrganizationChanges = AwardBody3NfWriter.Capture(this);
        AppendAuditEntries();
        if (changes.Count == 0 && personChanges.Count == 0 && fileChanges.Count == 0 && tagChanges.Count == 0 && dnaChanges.Count == 0 && apiPermissionChanges.Count == 0 && recommendationReasonChanges.Count == 0 && awardOrganizationChanges.Count == 0) return base.SaveChanges(acceptAllChangesOnSuccess);
        var owned = Database.CurrentTransaction is null ? Database.BeginTransaction() : null;
        try
        {
            var result = base.SaveChanges(acceptAllChangesOnSuccess);
            MovieDimensionWriter.Write(this, changes);
            PersonDeathCauseWriter.Write(this, personChanges);
            MovieFileAttributeWriter.Write(this, fileChanges);
            FilmJournalTagWriter.Write(this, tagChanges);
            CinemaDnaTagWriter.Write(this, dnaChanges);
            SharedList3NfWriter.Write(this, apiPermissionChanges, recommendationReasonChanges);
            AwardBody3NfWriter.Write(this, awardOrganizationChanges);
            owned?.Commit();
            return result;
        }
        catch { owned?.Rollback(); throw; }
        finally { owned?.Dispose(); }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var changes = MovieDimensionWriter.Capture(this);
        var personChanges = PersonDeathCauseWriter.Capture(this);
        var fileChanges = MovieFileAttributeWriter.Capture(this);
        var tagChanges = FilmJournalTagWriter.Capture(this);
        var dnaChanges = CinemaDnaTagWriter.Capture(this);
        var apiPermissionChanges = SharedList3NfWriter.CapturePermissions(this);
        var recommendationReasonChanges = SharedList3NfWriter.CaptureReasons(this);
        var awardOrganizationChanges = AwardBody3NfWriter.Capture(this);
        AppendAuditEntries();
        if (changes.Count == 0 && personChanges.Count == 0 && fileChanges.Count == 0 && tagChanges.Count == 0 && dnaChanges.Count == 0 && apiPermissionChanges.Count == 0 && recommendationReasonChanges.Count == 0 && awardOrganizationChanges.Count == 0)
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
        var owned = Database.CurrentTransaction is null
            ? await Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false) : null;
        try
        {
            var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
            await MovieDimensionWriter.WriteAsync(this, changes, cancellationToken).ConfigureAwait(false);
            await PersonDeathCauseWriter.WriteAsync(this, personChanges, cancellationToken).ConfigureAwait(false);
            await MovieFileAttributeWriter.WriteAsync(this, fileChanges, cancellationToken).ConfigureAwait(false);
            await FilmJournalTagWriter.WriteAsync(this, tagChanges, cancellationToken).ConfigureAwait(false);
            await CinemaDnaTagWriter.WriteAsync(this, dnaChanges, cancellationToken).ConfigureAwait(false);
            await SharedList3NfWriter.WriteAsync(this, apiPermissionChanges, recommendationReasonChanges, cancellationToken).ConfigureAwait(false);
            await AwardBody3NfWriter.WriteAsync(this, awardOrganizationChanges, cancellationToken).ConfigureAwait(false);
            if (owned is not null) await owned.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            if (owned is not null) await owned.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally { if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false); }
    }
}

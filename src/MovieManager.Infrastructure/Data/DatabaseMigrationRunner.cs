using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace MovieManager.Infrastructure.Data;

/// <summary>
/// Versioned, transactional SQLite schema upgrades for existing MovieManager databases.
/// EnsureCreated remains responsible only for creating a brand-new initial schema;
/// all subsequent schema changes must be added to this registry.
/// </summary>
public static class DatabaseMigrationRunner
{
    private const string BaselineMigrationId = "000000000000_LegacySchemaBaseline";

    private sealed record Migration(string Id, string Description, string Sql);

    private static readonly IReadOnlyList<Migration> Migrations =
    [
        new Migration(
            "202611080001_DatabaseMaintenanceEvents",
            "Add an audit trail for database maintenance and migration operations",
            """
            CREATE TABLE IF NOT EXISTS DatabaseMaintenanceEvents (
                Id INTEGER NOT NULL CONSTRAINT PK_DatabaseMaintenanceEvents PRIMARY KEY AUTOINCREMENT,
                EventType TEXT NOT NULL,
                Description TEXT NOT NULL,
                CreatedUtc TEXT NOT NULL,
                DetailsJson TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_DatabaseMaintenanceEvents_CreatedUtc
                ON DatabaseMaintenanceEvents (CreatedUtc);
            """),
        new Migration(
            "202611080002_CinemaArchiveEntities",
            "Add normalized award, character, scene bookmark and series geography entities",
            """
            CREATE TABLE IF NOT EXISTS AwardBodies (
                Id INTEGER NOT NULL CONSTRAINT PK_AwardBodies PRIMARY KEY AUTOINCREMENT,
                NameEnglish TEXT NOT NULL, NamePersian TEXT NULL, CountryCode TEXT NULL,
                Website TEXT NULL, LogoPath TEXT NULL, CreatedUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_AwardBodies_NameEnglish ON AwardBodies(NameEnglish);

            CREATE TABLE IF NOT EXISTS MovieAwardBodyLinks (
                MovieAwardRecordId INTEGER NOT NULL, AwardBodyId INTEGER NOT NULL,
                CONSTRAINT PK_MovieAwardBodyLinks PRIMARY KEY(MovieAwardRecordId, AwardBodyId),
                CONSTRAINT FK_MovieAwardBodyLinks_MovieAwardRecords_MovieAwardRecordId FOREIGN KEY(MovieAwardRecordId) REFERENCES MovieAwardRecords(Id) ON DELETE CASCADE,
                CONSTRAINT FK_MovieAwardBodyLinks_AwardBodies_AwardBodyId FOREIGN KEY(AwardBodyId) REFERENCES AwardBodies(Id) ON DELETE RESTRICT
            );

            INSERT OR IGNORE INTO AwardBodies (NameEnglish, CreatedUtc)
                SELECT DISTINCT TRIM(AwardOrganization), CURRENT_TIMESTAMP
                FROM MovieAwardRecords
                WHERE AwardOrganization IS NOT NULL AND TRIM(AwardOrganization) <> '';
            INSERT OR IGNORE INTO MovieAwardBodyLinks (MovieAwardRecordId, AwardBodyId)
                SELECT records.Id, bodies.Id
                FROM MovieAwardRecords AS records
                JOIN AwardBodies AS bodies ON bodies.NameEnglish = TRIM(records.AwardOrganization)
                WHERE records.AwardOrganization IS NOT NULL AND TRIM(records.AwardOrganization) <> '';

            CREATE TABLE IF NOT EXISTS PersonAwardRecords (
                Id INTEGER NOT NULL CONSTRAINT PK_PersonAwardRecords PRIMARY KEY AUTOINCREMENT,
                PersonId INTEGER NOT NULL, AwardBodyId INTEGER NOT NULL, CeremonyYear TEXT NOT NULL,
                Category TEXT NOT NULL, WorkTitle TEXT NULL, IsWinner INTEGER NOT NULL,
                SourceProvider TEXT NOT NULL, SourceUrl TEXT NULL, CreatedUtc TEXT NOT NULL,
                CONSTRAINT FK_PersonAwardRecords_People_PersonId FOREIGN KEY(PersonId) REFERENCES People(Id) ON DELETE CASCADE,
                CONSTRAINT FK_PersonAwardRecords_AwardBodies_AwardBodyId FOREIGN KEY(AwardBodyId) REFERENCES AwardBodies(Id) ON DELETE RESTRICT
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_PersonAwardRecords_Dedup
                ON PersonAwardRecords(PersonId, AwardBodyId, CeremonyYear, Category, WorkTitle);

            CREATE TABLE IF NOT EXISTS Characters (
                Id INTEGER NOT NULL CONSTRAINT PK_Characters PRIMARY KEY AUTOINCREMENT,
                NameEnglish TEXT NOT NULL, NamePersian TEXT NULL, BiographyEnglish TEXT NULL,
                BiographyPersian TEXT NULL, ExternalProvider TEXT NULL, ExternalId TEXT NULL,
                ImagePath TEXT NULL, CreatedUtc TEXT NOT NULL, UpdatedUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Characters_ExternalIdentity
                ON Characters(ExternalProvider, ExternalId);
            CREATE INDEX IF NOT EXISTS IX_Characters_NameEnglish ON Characters(NameEnglish);

            CREATE TABLE IF NOT EXISTS CharacterAppearances (
                Id INTEGER NOT NULL CONSTRAINT PK_CharacterAppearances PRIMARY KEY AUTOINCREMENT,
                CharacterId INTEGER NOT NULL, MovieId INTEGER NULL, EpisodeId INTEGER NULL,
                PersonId INTEGER NULL, AppearanceType TEXT NOT NULL, Notes TEXT NULL,
                CONSTRAINT CK_CharacterAppearances_Target CHECK(MovieId IS NOT NULL OR EpisodeId IS NOT NULL),
                CONSTRAINT FK_CharacterAppearances_Characters_CharacterId FOREIGN KEY(CharacterId) REFERENCES Characters(Id) ON DELETE CASCADE,
                CONSTRAINT FK_CharacterAppearances_Movies_MovieId FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE,
                CONSTRAINT FK_CharacterAppearances_Episodes_EpisodeId FOREIGN KEY(EpisodeId) REFERENCES Episodes(Id) ON DELETE CASCADE,
                CONSTRAINT FK_CharacterAppearances_People_PersonId FOREIGN KEY(PersonId) REFERENCES People(Id) ON DELETE SET NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_CharacterAppearances_Dedup
                ON CharacterAppearances(CharacterId, MovieId, EpisodeId, PersonId, AppearanceType);

            CREATE TABLE IF NOT EXISTS CharacterRelationships (
                Id INTEGER NOT NULL CONSTRAINT PK_CharacterRelationships PRIMARY KEY AUTOINCREMENT,
                SourceCharacterId INTEGER NOT NULL, TargetCharacterId INTEGER NOT NULL,
                RelationshipType TEXT NOT NULL, Description TEXT NULL, SourceProvider TEXT NOT NULL,
                Confidence REAL NULL, CreatedUtc TEXT NOT NULL,
                CONSTRAINT CK_CharacterRelationships_NoSelf CHECK(SourceCharacterId <> TargetCharacterId),
                CONSTRAINT FK_CharacterRelationships_Source FOREIGN KEY(SourceCharacterId) REFERENCES Characters(Id) ON DELETE CASCADE,
                CONSTRAINT FK_CharacterRelationships_Target FOREIGN KEY(TargetCharacterId) REFERENCES Characters(Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_CharacterRelationships_Dedup
                ON CharacterRelationships(SourceCharacterId, TargetCharacterId, RelationshipType);

            CREATE TABLE IF NOT EXISTS SceneBookmarks (
                Id INTEGER NOT NULL CONSTRAINT PK_SceneBookmarks PRIMARY KEY AUTOINCREMENT,
                ProfileId INTEGER NOT NULL, MovieFileId INTEGER NULL, EpisodeFileId INTEGER NULL,
                PositionSeconds REAL NOT NULL, Category TEXT NOT NULL, Note TEXT NULL,
                ThumbnailPath TEXT NULL, IsShared INTEGER NOT NULL, CreatedUtc TEXT NOT NULL,
                CONSTRAINT CK_SceneBookmarks_Target CHECK((MovieFileId IS NOT NULL AND EpisodeFileId IS NULL) OR (MovieFileId IS NULL AND EpisodeFileId IS NOT NULL)),
                CONSTRAINT CK_SceneBookmarks_Position CHECK(PositionSeconds >= 0),
                CONSTRAINT FK_SceneBookmarks_UserProfiles_ProfileId FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE CASCADE,
                CONSTRAINT FK_SceneBookmarks_MovieFiles_MovieFileId FOREIGN KEY(MovieFileId) REFERENCES MovieFiles(Id) ON DELETE CASCADE,
                CONSTRAINT FK_SceneBookmarks_EpisodeFiles_EpisodeFileId FOREIGN KEY(EpisodeFileId) REFERENCES EpisodeFiles(Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_SceneBookmarks_Profile_MovieFile_EpisodeFile_Position
                ON SceneBookmarks(ProfileId, MovieFileId, EpisodeFileId, PositionSeconds);

            CREATE TABLE IF NOT EXISTS SeriesFilmingLocationLinks (
                TvSeriesId INTEGER NOT NULL, FilmingLocationId INTEGER NOT NULL, SceneDescription TEXT NULL,
                CONSTRAINT PK_SeriesFilmingLocationLinks PRIMARY KEY(TvSeriesId, FilmingLocationId),
                CONSTRAINT FK_SeriesFilmingLocationLinks_TvSeries_TvSeriesId FOREIGN KEY(TvSeriesId) REFERENCES TvSeries(Id) ON DELETE CASCADE,
                CONSTRAINT FK_SeriesFilmingLocationLinks_FilmingLocations_FilmingLocationId FOREIGN KEY(FilmingLocationId) REFERENCES FilmingLocations(Id) ON DELETE RESTRICT
            );
            """),
        new Migration(
            "202611080003_PersonalArchiveOwnership",
            "Add physical archive catalog, profile film journal and preservation checksum history",
            """
            CREATE TABLE IF NOT EXISTS ArchiveStorageUnits (
                Id INTEGER NOT NULL CONSTRAINT PK_ArchiveStorageUnits PRIMARY KEY AUTOINCREMENT,
                Code TEXT NOT NULL, Name TEXT NOT NULL, DeviceType TEXT NOT NULL,
                VolumeSerial TEXT NULL, VolumeGuid TEXT NULL, CapacityBytes INTEGER NULL,
                PhysicalLocation TEXT NULL, Notes TEXT NULL, IsActive INTEGER NOT NULL,
                CreatedUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ArchiveStorageUnits_Code ON ArchiveStorageUnits(Code);

            CREATE TABLE IF NOT EXISTS ArchiveContainers (
                Id INTEGER NOT NULL CONSTRAINT PK_ArchiveContainers PRIMARY KEY AUTOINCREMENT,
                StorageUnitId INTEGER NOT NULL, ParentContainerId INTEGER NULL,
                ContainerType TEXT NOT NULL, Code TEXT NOT NULL, Label TEXT NULL, Notes TEXT NULL,
                CreatedUtc TEXT NOT NULL,
                CONSTRAINT FK_ArchiveContainers_ArchiveStorageUnits_StorageUnitId FOREIGN KEY(StorageUnitId) REFERENCES ArchiveStorageUnits(Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ArchiveContainers_StorageUnitId_Code ON ArchiveContainers(StorageUnitId, Code);

            CREATE TABLE IF NOT EXISTS ArchiveItemLocations (
                Id INTEGER NOT NULL CONSTRAINT PK_ArchiveItemLocations PRIMARY KEY AUTOINCREMENT,
                InventoryNumber TEXT NOT NULL, MovieFileId INTEGER NULL, EpisodeFileId INTEGER NULL,
                StorageUnitId INTEGER NOT NULL, ContainerId INTEGER NULL, SlotLabel TEXT NULL, Notes TEXT NULL,
                CreatedUtc TEXT NOT NULL,
                CONSTRAINT CK_ArchiveItemLocations_OneMediaTarget CHECK((MovieFileId IS NOT NULL AND EpisodeFileId IS NULL) OR (MovieFileId IS NULL AND EpisodeFileId IS NOT NULL)),
                CONSTRAINT FK_ArchiveItemLocations_MovieFiles_MovieFileId FOREIGN KEY(MovieFileId) REFERENCES MovieFiles(Id) ON DELETE CASCADE,
                CONSTRAINT FK_ArchiveItemLocations_EpisodeFiles_EpisodeFileId FOREIGN KEY(EpisodeFileId) REFERENCES EpisodeFiles(Id) ON DELETE CASCADE,
                CONSTRAINT FK_ArchiveItemLocations_ArchiveStorageUnits_StorageUnitId FOREIGN KEY(StorageUnitId) REFERENCES ArchiveStorageUnits(Id) ON DELETE RESTRICT,
                CONSTRAINT FK_ArchiveItemLocations_ArchiveContainers_ContainerId FOREIGN KEY(ContainerId) REFERENCES ArchiveContainers(Id) ON DELETE SET NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ArchiveItemLocations_InventoryNumber ON ArchiveItemLocations(InventoryNumber);
            CREATE INDEX IF NOT EXISTS IX_ArchiveItemLocations_MovieFile_EpisodeFile ON ArchiveItemLocations(MovieFileId, EpisodeFileId);

            CREATE TABLE IF NOT EXISTS FilmJournalEntries (
                Id INTEGER NOT NULL CONSTRAINT PK_FilmJournalEntries PRIMARY KEY AUTOINCREMENT,
                ProfileId INTEGER NOT NULL, MovieId INTEGER NOT NULL, WatchedAtUtc TEXT NULL,
                Headline TEXT NULL, ReviewText TEXT NOT NULL, PersonalRating REAL NULL,
                Tags TEXT NULL, ContainsSpoilers INTEGER NOT NULL, CreatedUtc TEXT NOT NULL, UpdatedUtc TEXT NOT NULL,
                CONSTRAINT FK_FilmJournalEntries_UserProfiles_ProfileId FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE CASCADE,
                CONSTRAINT FK_FilmJournalEntries_Movies_MovieId FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_FilmJournalEntries_Profile_Movie_Watched ON FilmJournalEntries(ProfileId, MovieId, WatchedAtUtc);

            CREATE TABLE IF NOT EXISTS MediaPreservationRecords (
                Id INTEGER NOT NULL CONSTRAINT PK_MediaPreservationRecords PRIMARY KEY AUTOINCREMENT,
                CatalogType TEXT NOT NULL, MediaFileId INTEGER NOT NULL, FilePathAtCapture TEXT NOT NULL,
                SizeBytes INTEGER NOT NULL, Sha256 TEXT NOT NULL, CapturedUtc TEXT NOT NULL,
                Status TEXT NOT NULL, Notes TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_MediaPreservationRecords_Catalog_MediaFile_Captured
                ON MediaPreservationRecords(CatalogType, MediaFileId, CapturedUtc);
            """),
        new Migration(
            "202611080004_ProfilePermissions_MetadataAudit_SecurityRecovery",
            "Add local profile permissions, field-level metadata audit and security event history",
            """
            CREATE TABLE IF NOT EXISTS ProfileSecuritySettings (
                ProfileId INTEGER NOT NULL PRIMARY KEY,
                Role TEXT NOT NULL DEFAULT 'Standard', IsEnabled INTEGER NOT NULL DEFAULT 1,
                PinSalt TEXT NULL, PinHash TEXT NULL, CreatedUtc TEXT NOT NULL, UpdatedUtc TEXT NOT NULL,
                FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE CASCADE
            );
            INSERT OR IGNORE INTO ProfileSecuritySettings(ProfileId, Role, IsEnabled, CreatedUtc, UpdatedUtc)
                SELECT Id, CASE WHEN Id=(SELECT MIN(Id) FROM UserProfiles) THEN 'Administrator' ELSE 'Standard' END,
                    1, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP FROM UserProfiles;
            CREATE TABLE IF NOT EXISTS ProfilePermissions (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ProfileId INTEGER NOT NULL,
                ModuleKey TEXT NOT NULL, CanView INTEGER NOT NULL, CanEdit INTEGER NOT NULL,
                CanDelete INTEGER NOT NULL, UpdatedUtc TEXT NOT NULL,
                FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ProfilePermissions_Profile_Module ON ProfilePermissions(ProfileId, ModuleKey);
            INSERT OR IGNORE INTO ProfilePermissions(ProfileId, ModuleKey, CanView, CanEdit, CanDelete, UpdatedUtc)
                SELECT ProfileId, '*', 1, 1, 1, CURRENT_TIMESTAMP FROM ProfileSecuritySettings WHERE Role='Administrator';
            INSERT OR IGNORE INTO ProfilePermissions(ProfileId, ModuleKey, CanView, CanEdit, CanDelete, UpdatedUtc)
                SELECT ProfileId, ModuleKey, 1, 0, 0, CURRENT_TIMESTAMP
                FROM ProfileSecuritySettings CROSS JOIN (SELECT 'Movies' AS ModuleKey UNION ALL SELECT 'Series' UNION ALL SELECT 'People' UNION ALL SELECT 'Discover' UNION ALL SELECT 'Statistics' UNION ALL SELECT 'Collections' UNION ALL SELECT 'CinemaArchive' UNION ALL SELECT 'PersonalArchive' UNION ALL SELECT 'Profiles' UNION ALL SELECT 'PersonalJournal' UNION ALL SELECT 'CinemaPlanner' UNION ALL SELECT 'DigitalPreservation' UNION ALL SELECT 'SceneBookmarks')
                WHERE Role IN ('Standard','ReadOnly');
            UPDATE ProfilePermissions SET CanEdit=1
                WHERE ModuleKey IN ('PersonalJournal','CinemaPlanner','SceneBookmarks')
                  AND ProfileId IN (SELECT ProfileId FROM ProfileSecuritySettings WHERE Role='Standard');
            CREATE INDEX IF NOT EXISTS IX_MetadataChangeLogs_ActorProfileId ON MetadataChangeLogs(ActorProfileId);
            CREATE TABLE IF NOT EXISTS SecurityEvents (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ProfileId INTEGER NULL,
                EventType TEXT NOT NULL, Description TEXT NOT NULL, DetailsJson TEXT NULL, CreatedUtc TEXT NOT NULL,
                FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE SET NULL
            );
            CREATE INDEX IF NOT EXISTS IX_SecurityEvents_CreatedUtc ON SecurityEvents(CreatedUtc);
            """),
        new Migration(
            "202611080005_NextGenerationCinemaEcosystem",
            "Add plugin, API, maintenance, metadata preference, sync, valuation, marketplace and recommendation graph data",
            """
            CREATE TABLE IF NOT EXISTS CollectionMarketValuations (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ProfileId INTEGER NOT NULL,
                CollectionId INTEGER NULL, CatalogType TEXT NOT NULL, CatalogItemId INTEGER NULL,
                EstimatedValue TEXT NOT NULL, PurchaseCost TEXT NULL, CurrencyCode TEXT NOT NULL,
                ConditionGrade TEXT NOT NULL, ValuationMethod TEXT NOT NULL, SourceName TEXT NULL,
                SourceUrl TEXT NULL, ValuedUtc TEXT NOT NULL, Notes TEXT NULL,
                FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE CASCADE,
                FOREIGN KEY(CollectionId) REFERENCES MovieCollections(Id) ON DELETE SET NULL
            );
            CREATE INDEX IF NOT EXISTS IX_CollectionMarketValuations_Profile_Collection_Date
                ON CollectionMarketValuations(ProfileId, CollectionId, ValuedUtc);

            CREATE TABLE IF NOT EXISTS CollectionMarketplacePackages (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, PackageGuid TEXT NOT NULL,
                OwnerProfileId INTEGER NOT NULL, SourceCollectionId INTEGER NULL, Title TEXT NOT NULL,
                Description TEXT NULL, Visibility TEXT NOT NULL, PackageJson TEXT NOT NULL,
                PackageVersion TEXT NOT NULL, Status TEXT NOT NULL, CreatedUtc TEXT NOT NULL,
                PublishedUtc TEXT NULL,
                FOREIGN KEY(OwnerProfileId) REFERENCES UserProfiles(Id) ON DELETE CASCADE,
                FOREIGN KEY(SourceCollectionId) REFERENCES MovieCollections(Id) ON DELETE SET NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_CollectionMarketplacePackages_PackageGuid
                ON CollectionMarketplacePackages(PackageGuid);

            CREATE TABLE IF NOT EXISTS CinemaRecommendationEdges (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ProfileId INTEGER NOT NULL,
                SourceMovieId INTEGER NOT NULL, TargetMovieId INTEGER NOT NULL, Score REAL NOT NULL,
                ReasonsJson TEXT NOT NULL, AlgorithmVersion TEXT NOT NULL, GeneratedUtc TEXT NOT NULL,
                FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE CASCADE,
                FOREIGN KEY(SourceMovieId) REFERENCES Movies(Id) ON DELETE CASCADE,
                FOREIGN KEY(TargetMovieId) REFERENCES Movies(Id) ON DELETE CASCADE,
                CHECK(SourceMovieId <> TargetMovieId)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_CinemaRecommendationEdges_Profile_Source_Target
                ON CinemaRecommendationEdges(ProfileId, SourceMovieId, TargetMovieId);

            CREATE TABLE IF NOT EXISTS PluginRegistrations (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, PluginId TEXT NOT NULL,
                DisplayName TEXT NOT NULL, Version TEXT NOT NULL, ManifestPath TEXT NOT NULL,
                AssemblyPath TEXT NOT NULL, Sha256 TEXT NOT NULL, IsEnabled INTEGER NOT NULL,
                IsTrusted INTEGER NOT NULL, DiscoveredUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_PluginRegistrations_PluginId ON PluginRegistrations(PluginId);

            CREATE TABLE IF NOT EXISTS ApiClientCredentials (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ProfileId INTEGER NOT NULL, Name TEXT NOT NULL,
                TokenHash TEXT NOT NULL, PermissionsJson TEXT NOT NULL, CreatedUtc TEXT NOT NULL,
                LastUsedUtc TEXT NULL, RevokedUtc TEXT NULL,
                FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ApiClientCredentials_TokenHash ON ApiClientCredentials(TokenHash);

            CREATE TABLE IF NOT EXISTS MaintenanceRuns (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, JobKey TEXT NOT NULL,
                Status TEXT NOT NULL, Summary TEXT NOT NULL, DetailsJson TEXT NULL,
                StartedUtc TEXT NOT NULL, CompletedUtc TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_MaintenanceRuns_Job_Started ON MaintenanceRuns(JobKey, StartedUtc);

            CREATE TABLE IF NOT EXISTS MetadataFieldPreferences (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, CatalogType TEXT NOT NULL,
                FieldKey TEXT NOT NULL, PreferredProvider TEXT NOT NULL, AllowOllamaFallback INTEGER NOT NULL,
                RequirePreviewApproval INTEGER NOT NULL, UpdatedUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MetadataFieldPreferences_Catalog_Field
                ON MetadataFieldPreferences(CatalogType, FieldKey);

            CREATE TABLE IF NOT EXISTS DeviceSyncChanges (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, DeviceId TEXT NOT NULL,
                EntityType TEXT NOT NULL, EntityKey TEXT NOT NULL, Operation TEXT NOT NULL,
                PayloadJson TEXT NOT NULL, State TEXT NOT NULL, ChangedUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_DeviceSyncChanges_Device_State_Date
                ON DeviceSyncChanges(DeviceId, State, ChangedUtc);

            CREATE TABLE IF NOT EXISTS CommandCenterEvents (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Severity TEXT NOT NULL,
                Area TEXT NOT NULL, Message TEXT NOT NULL, IsResolved INTEGER NOT NULL,
                CreatedUtc TEXT NOT NULL, ResolvedUtc TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_CommandCenterEvents_Resolved_Date
                ON CommandCenterEvents(IsResolved, CreatedUtc);
            INSERT OR IGNORE INTO ProfilePermissions(ProfileId, ModuleKey, CanView, CanEdit, CanDelete, UpdatedUtc)
                SELECT ProfileId, 'CinemaEcosystem', 1,
                    CASE WHEN Role='Administrator' OR Role='Standard' THEN 1 ELSE 0 END,
                    CASE WHEN Role='Administrator' THEN 1 ELSE 0 END, CURRENT_TIMESTAMP
                FROM ProfileSecuritySettings;
            """),
        new Migration(
            "202611090006_CinemaOperationsAndAcquisition",
            "Add acquisition requests, lending, import audit, media history, drive presence and AI synopsis records",
            """
            CREATE TABLE IF NOT EXISTS MovieAcquisitionRequests (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                ProfileId INTEGER NOT NULL, MovieId INTEGER NOT NULL,
                Status TEXT NOT NULL, Priority TEXT NOT NULL, PreferredEdition TEXT NULL,
                TargetPrice TEXT NULL, CurrencyCode TEXT NULL, TargetDateUtc TEXT NULL,
                SourceUrl TEXT NULL, Notes TEXT NULL, CreatedUtc TEXT NOT NULL, UpdatedUtc TEXT NOT NULL,
                FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE CASCADE,
                FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_MovieAcquisitionRequests_Profile_Status_Priority
                ON MovieAcquisitionRequests(ProfileId, Status, Priority);

            CREATE TABLE IF NOT EXISTS MediaLendingRecords (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                ProfileId INTEGER NOT NULL, MovieFileId INTEGER NULL, EpisodeFileId INTEGER NULL,
                BorrowerName TEXT NOT NULL, ContactNote TEXT NULL, LentUtc TEXT NOT NULL,
                DueUtc TEXT NULL, ReturnedUtc TEXT NULL, Status TEXT NOT NULL, Notes TEXT NULL,
                CHECK((MovieFileId IS NOT NULL AND EpisodeFileId IS NULL) OR (MovieFileId IS NULL AND EpisodeFileId IS NOT NULL)),
                FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE CASCADE,
                FOREIGN KEY(MovieFileId) REFERENCES MovieFiles(Id) ON DELETE CASCADE,
                FOREIGN KEY(EpisodeFileId) REFERENCES EpisodeFiles(Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_MediaLendingRecords_Profile_Status_Due
                ON MediaLendingRecords(ProfileId, Status, DueUtc);

            CREATE TABLE IF NOT EXISTS ExternalImportRuns (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ProfileId INTEGER NULL,
                Provider TEXT NOT NULL, Operation TEXT NOT NULL, SourceFile TEXT NOT NULL,
                RecordsRead INTEGER NOT NULL, RecordsMatched INTEGER NOT NULL,
                RecordsImported INTEGER NOT NULL, RecordsSkipped INTEGER NOT NULL,
                Status TEXT NOT NULL, DetailsJson TEXT NULL, StartedUtc TEXT NOT NULL, CompletedUtc TEXT NULL,
                FOREIGN KEY(ProfileId) REFERENCES UserProfiles(Id) ON DELETE SET NULL
            );
            CREATE INDEX IF NOT EXISTS IX_ExternalImportRuns_Provider_Started
                ON ExternalImportRuns(Provider, StartedUtc);

            CREATE TABLE IF NOT EXISTS MediaFileHistoryEntries (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, CatalogType TEXT NOT NULL,
                MediaFileId INTEGER NOT NULL, Operation TEXT NOT NULL, OldPath TEXT NULL,
                NewPath TEXT NULL, Sha256 TEXT NULL, Details TEXT NULL, OccurredUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_MediaFileHistoryEntries_Catalog_File_Date
                ON MediaFileHistoryEntries(CatalogType, MediaFileId, OccurredUtc);

            CREATE TABLE IF NOT EXISTS ArchiveDrivePresences (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, StorageUnitId INTEGER NOT NULL,
                LastKnownRootPath TEXT NOT NULL, IsOnline INTEGER NOT NULL, FreeBytes INTEGER NULL,
                TotalBytes INTEGER NULL, LastCheckedUtc TEXT NOT NULL,
                FOREIGN KEY(StorageUnitId) REFERENCES ArchiveStorageUnits(Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ArchiveDrivePresences_StorageUnitId
                ON ArchiveDrivePresences(StorageUnitId);

            CREATE TABLE IF NOT EXISTS GeneratedMovieSynopses (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, MovieId INTEGER NOT NULL,
                LanguageCode TEXT NOT NULL, Synopsis TEXT NOT NULL, Model TEXT NOT NULL,
                SourceMetadataHash TEXT NOT NULL, IsApproved INTEGER NOT NULL, GeneratedUtc TEXT NOT NULL,
                FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_GeneratedMovieSynopses_Movie_Language_Date
                ON GeneratedMovieSynopses(MovieId, LanguageCode, GeneratedUtc);

            CREATE TABLE IF NOT EXISTS UpcomingMovieRecords (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, TmdbId INTEGER NOT NULL,
                Title TEXT NOT NULL, OriginalTitle TEXT NOT NULL, Overview TEXT NULL,
                ReleaseDate TEXT NULL, PosterPath TEXT NULL, RegionCode TEXT NOT NULL,
                Status TEXT NOT NULL, LastSyncedUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_UpcomingMovieRecords_Tmdb_Region
                ON UpcomingMovieRecords(TmdbId, RegionCode);

            CREATE TABLE IF NOT EXISTS CatalogRelationships (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                SourceCatalogType TEXT NOT NULL, SourceCatalogId INTEGER NOT NULL,
                TargetCatalogType TEXT NOT NULL, TargetCatalogId INTEGER NOT NULL,
                RelationshipType TEXT NOT NULL, Source TEXT NOT NULL,
                Confidence REAL NOT NULL, Notes TEXT NULL, CreatedUtc TEXT NOT NULL,
                CHECK(SourceCatalogType <> TargetCatalogType OR SourceCatalogId <> TargetCatalogId)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogRelationships_Source_Target_Type
                ON CatalogRelationships(SourceCatalogType, SourceCatalogId, TargetCatalogType, TargetCatalogId, RelationshipType);
            """),
        new Migration(
            "202611100001_PluginManifestIntegrity",
            "Pin plugin manifest hashes separately from plugin binary hashes",
            """
            SELECT 1;
            """),
        new Migration(
            "202611120001_UniversalExternalIdentifiers",
            "Add provider-neutral external identifiers for catalog entities, people, companies and locations",
            """
            CREATE TABLE IF NOT EXISTS ExternalIdentifiers (
                Id INTEGER NOT NULL CONSTRAINT PK_ExternalIdentifiers PRIMARY KEY AUTOINCREMENT,
                EntityType TEXT NOT NULL, EntityId INTEGER NOT NULL, Provider TEXT NOT NULL,
                ExternalId TEXT NOT NULL, SourceUrl TEXT NULL, CreatedUtc TEXT NOT NULL, UpdatedUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ExternalIdentifiers_Entity_Provider
                ON ExternalIdentifiers(EntityType, EntityId, Provider);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ExternalIdentifiers_EntityType_Provider_ExternalId
                ON ExternalIdentifiers(EntityType, Provider, ExternalId);
            CREATE INDEX IF NOT EXISTS IX_ExternalIdentifiers_Entity
                ON ExternalIdentifiers(EntityType, EntityId);
            INSERT OR IGNORE INTO ExternalIdentifiers(EntityType,EntityId,Provider,ExternalId,CreatedUtc,UpdatedUtc)
                SELECT 'Movie',Id,'IMDb',ImdbId,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP FROM Movies WHERE ImdbId IS NOT NULL AND TRIM(ImdbId)<>'';
            INSERT OR IGNORE INTO ExternalIdentifiers(EntityType,EntityId,Provider,ExternalId,CreatedUtc,UpdatedUtc)
                SELECT 'Movie',Id,'TMDB',CAST(TmdbId AS TEXT),CURRENT_TIMESTAMP,CURRENT_TIMESTAMP FROM Movies WHERE TmdbId IS NOT NULL;
            INSERT OR IGNORE INTO ExternalIdentifiers(EntityType,EntityId,Provider,ExternalId,CreatedUtc,UpdatedUtc)
                SELECT 'Person',Id,'IMDb',ImdbId,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP FROM People WHERE ImdbId IS NOT NULL AND TRIM(ImdbId)<>'';
            INSERT OR IGNORE INTO ExternalIdentifiers(EntityType,EntityId,Provider,ExternalId,CreatedUtc,UpdatedUtc)
                SELECT 'Person',Id,'TMDB',CAST(TmdbId AS TEXT),CURRENT_TIMESTAMP,CURRENT_TIMESTAMP FROM People WHERE TmdbId IS NOT NULL;
            INSERT OR IGNORE INTO ExternalIdentifiers(EntityType,EntityId,Provider,ExternalId,CreatedUtc,UpdatedUtc)
                SELECT 'ProductionCompany',Id,'IMDb',ImdbId,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP FROM ProductionCompanies WHERE ImdbId IS NOT NULL AND TRIM(ImdbId)<>'';
            INSERT OR IGNORE INTO ExternalIdentifiers(EntityType,EntityId,Provider,ExternalId,CreatedUtc,UpdatedUtc)
                SELECT 'ProductionCompany',Id,'TMDB',CAST(TmdbId AS TEXT),CURRENT_TIMESTAMP,CURRENT_TIMESTAMP FROM ProductionCompanies WHERE TmdbId IS NOT NULL;
            """),
        new Migration(
            "202611130001_MovieTaglineTranslations",
            "Normalize film taglines and individually translated text",
            """
            CREATE TABLE IF NOT EXISTS MovieTaglines (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                MovieId INTEGER NOT NULL,
                SequenceNumber INTEGER NOT NULL,
                TextEnglish TEXT NOT NULL,
                TextPersian TEXT NULL,
                EnglishProvider TEXT NOT NULL,
                PersianProvider TEXT NULL,
                CreatedUtc TEXT NOT NULL,
                UpdatedUtc TEXT NOT NULL,
                FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieTaglines_Movie_Sequence
                ON MovieTaglines(MovieId, SequenceNumber);
            """),
        new Migration(
            "202611130002_MovieCreditTopStars",
            "Mark the three featured cast members independently for each movie",
            """
            SELECT 1;
            """),
        new Migration(
            "202611100002_PluginPublisherSignatures",
            "Add signed publisher identity and locally trusted publisher keys",
            """
            CREATE TABLE IF NOT EXISTS TrustedPluginPublishers (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Fingerprint TEXT NOT NULL,
                PublisherName TEXT NOT NULL,
                PublicKeyPem TEXT NOT NULL,
                TrustedUtc TEXT NOT NULL,
                RevokedUtc TEXT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_TrustedPluginPublishers_Fingerprint
                ON TrustedPluginPublishers(Fingerprint);
            """),
        new Migration(
            "202611130003_PersonHeightAndDeathPlace",
            "Store person height and death place without discarding existing records",
            """
            SELECT 1;
            """),
        new Migration(
            "202611140001_ReferenceExternalIdentities",
            "Preserve provider identities for shared keywords and filming locations",
            """
            CREATE TABLE IF NOT EXISTS KeywordExternalIdentities (
                Provider TEXT NOT NULL, ExternalId TEXT NOT NULL, MetadataKeywordId INTEGER NOT NULL,
                PRIMARY KEY (Provider, ExternalId),
                FOREIGN KEY (MetadataKeywordId) REFERENCES MetadataKeywords(Id) ON DELETE RESTRICT
            );
            CREATE INDEX IF NOT EXISTS IX_KeywordExternalIdentities_MetadataKeywordId
                ON KeywordExternalIdentities(MetadataKeywordId);
            CREATE TABLE IF NOT EXISTS LocationExternalIdentities (
                Provider TEXT NOT NULL, ExternalId TEXT NOT NULL, FilmingLocationId INTEGER NOT NULL,
                PRIMARY KEY (Provider, ExternalId),
                FOREIGN KEY (FilmingLocationId) REFERENCES FilmingLocations(Id) ON DELETE RESTRICT
            );
            CREATE INDEX IF NOT EXISTS IX_LocationExternalIdentities_FilmingLocationId
                ON LocationExternalIdentities(FilmingLocationId);
            INSERT OR IGNORE INTO KeywordExternalIdentities (Provider, ExternalId, MetadataKeywordId)
                SELECT 'TMDB', CAST(TmdbId AS TEXT), Id FROM MetadataKeywords WHERE TmdbId IS NOT NULL;
            """),

        new Migration(
            "202611150001_MovieCreditPersianRole",
            "Store the Persian character name on each movie credit",
            """
            SELECT 1;
            """),

        new Migration(
            "202611170001_MovieFileReleaseDetails",
            "Store release group, source, edition, quality and notes separately for each movie file",
            """
            SELECT 1;
            """),

        new Migration(
            "202611170002_MovieFileMediaInfoTechnicalDetails",
            "Keep MediaInfo technical fields and full reports for every movie file",
            """
            SELECT 1;
            """),

        new Migration(
            "202611170003_PersonDeathCause",
            "Save the cause of death for people without changing existing records",
            """
            SELECT 1;
            """),

        new Migration(
            "202611170004_PersonDeathCauseLocalized",
            "Store the independent Persian title of the cause of death",
            """
            SELECT 1;
            """),

        new Migration(
            "202611170005_ArchiveFolderPath",
            "Record the optional directory within each physical archive location",
            """
            SELECT 1;
            """),
        new Migration(
            "202611180001_NormalizedMovieCatalogAttributes",
            "Normalize movie genre, language, age classification and viewing status into lookup/link tables; retain legacy columns for compatibility",
            """
            -- Compatibility for very old databases that predate shared genre/language tables.
            CREATE TABLE IF NOT EXISTS MovieGenres (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                TmdbId INTEGER NULL, NameEnglish TEXT NOT NULL, NamePersian TEXT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieGenres_NameEnglish ON MovieGenres(NameEnglish);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieGenres_TmdbId ON MovieGenres(TmdbId);
            CREATE TABLE IF NOT EXISTS MovieGenreLinks (
                MovieId INTEGER NOT NULL, MovieGenreId INTEGER NOT NULL,
                PRIMARY KEY(MovieId,MovieGenreId),
                FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE,
                FOREIGN KEY(MovieGenreId) REFERENCES MovieGenres(Id) ON DELETE RESTRICT
            );
            CREATE TABLE IF NOT EXISTS SpokenLanguages (
                IsoCode TEXT NOT NULL PRIMARY KEY, NameEnglish TEXT NOT NULL, NamePersian TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS MovieLanguageLinks (
                MovieId INTEGER NOT NULL, LanguageCode TEXT NOT NULL, IsOriginal INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(MovieId,LanguageCode),
                FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE,
                FOREIGN KEY(LanguageCode) REFERENCES SpokenLanguages(IsoCode) ON DELETE RESTRICT
            );
            CREATE TABLE IF NOT EXISTS MovieCertifications (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                MovieId INTEGER NOT NULL, CountryCode TEXT NOT NULL, RatingCode TEXT NOT NULL,
                RatingLabelPersian TEXT NULL, Meaning TEXT NULL, SourceProvider TEXT NOT NULL DEFAULT 'TMDB',
                FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS MovieAgeRatingDefinitions (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Code TEXT NOT NULL, NamePersian TEXT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieAgeRatingDefinitions_Code ON MovieAgeRatingDefinitions(Code);
            CREATE TABLE IF NOT EXISTS MovieAgeRatingLinks (
                MovieId INTEGER NOT NULL,
                MovieAgeRatingDefinitionId INTEGER NOT NULL,
                PRIMARY KEY(MovieId, MovieAgeRatingDefinitionId),
                FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE,
                FOREIGN KEY(MovieAgeRatingDefinitionId) REFERENCES MovieAgeRatingDefinitions(Id) ON DELETE RESTRICT
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieAgeRatingLinks_MovieId ON MovieAgeRatingLinks(MovieId);

            CREATE TABLE IF NOT EXISTS MovieWatchStatusDefinitions (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Code TEXT NOT NULL, NamePersian TEXT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieWatchStatusDefinitions_Code ON MovieWatchStatusDefinitions(Code);
            CREATE TABLE IF NOT EXISTS MovieWatchStatusLinks (
                MovieId INTEGER NOT NULL,
                MovieWatchStatusDefinitionId INTEGER NOT NULL,
                PRIMARY KEY(MovieId, MovieWatchStatusDefinitionId),
                FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE,
                FOREIGN KEY(MovieWatchStatusDefinitionId) REFERENCES MovieWatchStatusDefinitions(Id) ON DELETE RESTRICT
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieWatchStatusLinks_MovieId ON MovieWatchStatusLinks(MovieId);

            INSERT OR IGNORE INTO MovieWatchStatusDefinitions(Code,NamePersian) VALUES
                ('PlanToWatch','برای تماشا'), ('Watching','در حال تماشا'),
                ('Watched','تماشاشده'), ('OnHold','متوقف‌شده'), ('Dropped','رهاشده');

            -- Backfill existing JSON arrays without deleting any existing genre links.
            INSERT OR IGNORE INTO MovieGenres(NameEnglish)
                SELECT DISTINCT CASE WHEN j.type='text' THEN trim(j.value)
                    WHEN j.type='object' THEN trim(json_extract(j.value,'$.name')) ELSE NULL END
                FROM Movies m, json_each(
                    CASE WHEN json_valid(m.GenresJson) THEN m.GenresJson ELSE '[]' END) j
                WHERE (j.type='text' AND trim(j.value)<>'')
                   OR (j.type='object' AND trim(coalesce(json_extract(j.value,'$.name'),''))<>'');
            INSERT OR IGNORE INTO MovieGenreLinks(MovieId,MovieGenreId)
                SELECT DISTINCT m.Id,g.Id FROM Movies m,
                    json_each(CASE WHEN json_valid(m.GenresJson) THEN m.GenresJson ELSE '[]' END) j
                    JOIN MovieGenres g ON g.NameEnglish = CASE WHEN j.type='text' THEN trim(j.value)
                        WHEN j.type='object' THEN trim(json_extract(j.value,'$.name')) ELSE NULL END
                WHERE (j.type='text' AND trim(j.value)<>'')
                   OR (j.type='object' AND trim(coalesce(json_extract(j.value,'$.name'),''))<>'');

            INSERT OR IGNORE INTO SpokenLanguages(IsoCode,NameEnglish)
                SELECT DISTINCT lower(trim(OriginalLanguage)),lower(trim(OriginalLanguage))
                FROM Movies WHERE OriginalLanguage IS NOT NULL
                  AND length(trim(OriginalLanguage)) BETWEEN 2 AND 3
                  AND trim(OriginalLanguage) NOT GLOB '*[^A-Za-z]*';
            INSERT OR IGNORE INTO MovieLanguageLinks(MovieId,LanguageCode,IsOriginal)
                SELECT m.Id,l.IsoCode,1 FROM Movies m
                JOIN SpokenLanguages l ON l.IsoCode=lower(trim(m.OriginalLanguage))
                WHERE m.OriginalLanguage IS NOT NULL AND trim(m.OriginalLanguage)<>'';
            UPDATE MovieLanguageLinks SET IsOriginal=1
                WHERE EXISTS (SELECT 1 FROM Movies m WHERE m.Id=MovieLanguageLinks.MovieId
                  AND lower(trim(m.OriginalLanguage))=lower(MovieLanguageLinks.LanguageCode));

            -- If a richer country/provider certification was imported, preserve it independently.
            INSERT OR IGNORE INTO MovieAgeRatingDefinitions(Code)
                SELECT DISTINCT trim(AgeRating) FROM Movies
                WHERE AgeRating IS NOT NULL AND trim(AgeRating)<>'';
            INSERT OR IGNORE INTO MovieAgeRatingLinks(MovieId,MovieAgeRatingDefinitionId)
                SELECT m.Id,d.Id FROM Movies m
                JOIN MovieAgeRatingDefinitions d ON d.Code=trim(m.AgeRating)
                WHERE m.AgeRating IS NOT NULL AND trim(m.AgeRating)<>'';
            INSERT OR IGNORE INTO MovieAgeRatingDefinitions(Code)
                SELECT DISTINCT trim(RatingCode) FROM MovieCertifications
                WHERE RatingCode IS NOT NULL AND trim(RatingCode)<>'';
            INSERT OR IGNORE INTO MovieAgeRatingLinks(MovieId,MovieAgeRatingDefinitionId)
                SELECT c.MovieId,d.Id FROM MovieCertifications c
                JOIN MovieAgeRatingDefinitions d ON d.Code=trim(c.RatingCode)
                WHERE c.RatingCode IS NOT NULL AND trim(c.RatingCode)<>''
                  AND NOT EXISTS (SELECT 1 FROM MovieAgeRatingLinks x WHERE x.MovieId=c.MovieId)
                ORDER BY CASE WHEN upper(c.CountryCode)='US' THEN 0 ELSE 1 END, c.Id;
            INSERT OR IGNORE INTO MovieWatchStatusDefinitions(Code)
                SELECT DISTINCT trim(WatchStatus) FROM Movies
                WHERE WatchStatus IS NOT NULL AND trim(WatchStatus)<>'';
            INSERT OR IGNORE INTO MovieWatchStatusLinks(MovieId,MovieWatchStatusDefinitionId)
                SELECT m.Id,d.Id FROM Movies m
                JOIN MovieWatchStatusDefinitions d ON d.Code=trim(m.WatchStatus)
                WHERE m.WatchStatus IS NOT NULL AND trim(m.WatchStatus)<>'';
            """),
        new Migration(
            "202611180002_NormalizedPersonDeathCauses",
            "Move person causes of death to a shared bilingual definition and a per-person FK; remove both old columns",
            """
            CREATE TABLE IF NOT EXISTS PersonDeathCauseDefinitions (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                TitleEnglish TEXT NULL, TitlePersian TEXT NULL,
                CONSTRAINT CK_PersonDeathCauseDefinitions_HasLabel CHECK (
                    NULLIF(trim(COALESCE(TitleEnglish,'')),'') IS NOT NULL
                    OR NULLIF(trim(COALESCE(TitlePersian,'')),'') IS NOT NULL)
            );
            -- One pair is shared, but different manually entered Persian translations
            -- must never be collapsed or overwritten during an upgrade.
            CREATE UNIQUE INDEX IF NOT EXISTS IX_PersonDeathCauseDefinitions_Bilingual
                ON PersonDeathCauseDefinitions(COALESCE(TitleEnglish,''),COALESCE(TitlePersian,''));
            CREATE TABLE IF NOT EXISTS PersonDeathCauseLinks (
                PersonId INTEGER NOT NULL PRIMARY KEY,
                PersonDeathCauseDefinitionId INTEGER NOT NULL,
                FOREIGN KEY(PersonId) REFERENCES People(Id) ON DELETE CASCADE,
                FOREIGN KEY(PersonDeathCauseDefinitionId) REFERENCES PersonDeathCauseDefinitions(Id) ON DELETE RESTRICT
            );
            CREATE INDEX IF NOT EXISTS IX_PersonDeathCauseLinks_DefinitionId
                ON PersonDeathCauseLinks(PersonDeathCauseDefinitionId);
            INSERT OR IGNORE INTO PersonDeathCauseDefinitions(TitleEnglish,TitlePersian)
                SELECT DISTINCT NULLIF(trim(DeathCause),''), NULLIF(trim(DeathCauseLocalized),'')
                FROM People
                WHERE NULLIF(trim(COALESCE(DeathCause,'')),'') IS NOT NULL
                   OR NULLIF(trim(COALESCE(DeathCauseLocalized,'')),'') IS NOT NULL;
            INSERT OR IGNORE INTO PersonDeathCauseLinks(PersonId,PersonDeathCauseDefinitionId)
                SELECT p.Id,d.Id FROM People p JOIN PersonDeathCauseDefinitions d
                  ON d.TitleEnglish IS NULLIF(trim(p.DeathCause),'')
                 AND d.TitlePersian IS NULLIF(trim(p.DeathCauseLocalized),'');
            -- SQLite 3.35+ supports DROP COLUMN and preserves other People IDs/FKs.
            ALTER TABLE People DROP COLUMN DeathCause;
            ALTER TABLE People DROP COLUMN DeathCauseLocalized;
            """),
        new Migration(
            "202611180003_PureCatalog3NF_NoLegacyColumns",
            "Store film and series genre, language, country, rating, status only in FK tables, remove obsolete text columns",
            """
            CREATE TABLE IF NOT EXISTS SeriesGenreLinks (
                TvSeriesId INTEGER NOT NULL, MovieGenreId INTEGER NOT NULL,
                PRIMARY KEY(TvSeriesId,MovieGenreId),
                FOREIGN KEY(TvSeriesId) REFERENCES TvSeries(Id) ON DELETE CASCADE,
                FOREIGN KEY(MovieGenreId) REFERENCES MovieGenres(Id) ON DELETE RESTRICT);
            CREATE TABLE IF NOT EXISTS SeriesCountryLinks (
                TvSeriesId INTEGER NOT NULL, CountryCode TEXT NOT NULL,
                PRIMARY KEY(TvSeriesId,CountryCode),
                FOREIGN KEY(TvSeriesId) REFERENCES TvSeries(Id) ON DELETE CASCADE,
                FOREIGN KEY(CountryCode) REFERENCES ProductionCountries(IsoCode) ON DELETE RESTRICT);
            CREATE TABLE IF NOT EXISTS SeriesLanguageLinks (
                TvSeriesId INTEGER NOT NULL, LanguageCode TEXT NOT NULL, IsOriginal INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(TvSeriesId,LanguageCode),
                FOREIGN KEY(TvSeriesId) REFERENCES TvSeries(Id) ON DELETE CASCADE,
                FOREIGN KEY(LanguageCode) REFERENCES SpokenLanguages(IsoCode) ON DELETE RESTRICT);
            CREATE TABLE IF NOT EXISTS SeriesAgeRatingLinks (
                TvSeriesId INTEGER NOT NULL PRIMARY KEY, MovieAgeRatingDefinitionId INTEGER NOT NULL,
                FOREIGN KEY(TvSeriesId) REFERENCES TvSeries(Id) ON DELETE CASCADE,
                FOREIGN KEY(MovieAgeRatingDefinitionId) REFERENCES MovieAgeRatingDefinitions(Id) ON DELETE RESTRICT);
            CREATE TABLE IF NOT EXISTS SeriesWatchStatusLinks (
                TvSeriesId INTEGER NOT NULL PRIMARY KEY, MovieWatchStatusDefinitionId INTEGER NOT NULL,
                FOREIGN KEY(TvSeriesId) REFERENCES TvSeries(Id) ON DELETE CASCADE,
                FOREIGN KEY(MovieWatchStatusDefinitionId) REFERENCES MovieWatchStatusDefinitions(Id) ON DELETE RESTRICT);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_SeriesLanguageLinks_Original
                ON SeriesLanguageLinks(TvSeriesId) WHERE IsOriginal=1;
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieLanguageLinks_Original
                ON MovieLanguageLinks(MovieId) WHERE IsOriginal=1;
            """),
        new Migration(
            "202611180004_MovieFileControlledVocabularies3NF",
            "Store per-file controlled vocabulary selections using definition IDs instead of repeated text",
            """
            CREATE TABLE IF NOT EXISTS MovieFileAttributeDefinitions (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Category TEXT NOT NULL, Code TEXT NOT NULL, NamePersian TEXT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieFileAttributeDefinitions_Category_Code
                ON MovieFileAttributeDefinitions(Category,Code);
            CREATE TABLE IF NOT EXISTS MovieFileAttributeLinks (
                MovieFileId INTEGER NOT NULL, DefinitionId INTEGER NOT NULL,
                PRIMARY KEY(MovieFileId,DefinitionId),
                FOREIGN KEY(MovieFileId) REFERENCES MovieFiles(Id) ON DELETE CASCADE,
                FOREIGN KEY(DefinitionId) REFERENCES MovieFileAttributeDefinitions(Id) ON DELETE RESTRICT);
            CREATE INDEX IF NOT EXISTS IX_MovieFileAttributeLinks_DefinitionId
                ON MovieFileAttributeLinks(DefinitionId);
            """),
        new Migration(
            "202611180005_FilmJournalTags3NF",
            "Store individual film journal tags as shared reference IDs and FK links",
            """
            CREATE TABLE IF NOT EXISTS FilmJournalTagDefinitions (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL, NamePersian TEXT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_FilmJournalTagDefinitions_Name ON FilmJournalTagDefinitions(Name);
            CREATE TABLE IF NOT EXISTS FilmJournalTagLinks (
                FilmJournalEntryId INTEGER NOT NULL, FilmJournalTagDefinitionId INTEGER NOT NULL,
                PRIMARY KEY(FilmJournalEntryId,FilmJournalTagDefinitionId),
                FOREIGN KEY(FilmJournalEntryId) REFERENCES FilmJournalEntries(Id) ON DELETE CASCADE,
                FOREIGN KEY(FilmJournalTagDefinitionId) REFERENCES FilmJournalTagDefinitions(Id) ON DELETE RESTRICT);
            """),
        new Migration(
            "202611180006_CinemaDnaTagLists3NF",
            "Normalize DNA themes and similarity-tag arrays into shared definitions and links",
            """
            CREATE TABLE IF NOT EXISTS CinemaDnaTagDefinitions (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Category TEXT NOT NULL, Text TEXT NOT NULL, TextPersian TEXT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_CinemaDnaTagDefinitions_Category_Text
                ON CinemaDnaTagDefinitions(Category,Text);
            CREATE TABLE IF NOT EXISTS CinemaDnaTagLinks (
                CinemaDnaProfileId INTEGER NOT NULL, CinemaDnaTagDefinitionId INTEGER NOT NULL,
                PRIMARY KEY(CinemaDnaProfileId,CinemaDnaTagDefinitionId),
                FOREIGN KEY(CinemaDnaProfileId) REFERENCES CinemaDnaProfiles(Id) ON DELETE CASCADE,
                FOREIGN KEY(CinemaDnaTagDefinitionId) REFERENCES CinemaDnaTagDefinitions(Id) ON DELETE RESTRICT);
            """),
        new Migration(
            "202611180007_NormalizedApiPermissionsAndRecommendationReasons",
            "Convert multi-valued API permissions and recommendation explanations to definition/link tables",
            """
            CREATE TABLE IF NOT EXISTS ApiPermissionDefinitions (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Code TEXT NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ApiPermissionDefinitions_Code ON ApiPermissionDefinitions(Code);
            CREATE TABLE IF NOT EXISTS ApiClientPermissionLinks (
                ApiClientCredentialId INTEGER NOT NULL, ApiPermissionDefinitionId INTEGER NOT NULL,
                PRIMARY KEY(ApiClientCredentialId,ApiPermissionDefinitionId),
                FOREIGN KEY(ApiClientCredentialId) REFERENCES ApiClientCredentials(Id) ON DELETE CASCADE,
                FOREIGN KEY(ApiPermissionDefinitionId) REFERENCES ApiPermissionDefinitions(Id) ON DELETE RESTRICT);
            CREATE TABLE IF NOT EXISTS CinemaRecommendationReasonDefinitions (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Text TEXT NOT NULL, TextPersian TEXT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_CinemaRecommendationReasonDefinitions_Text
                ON CinemaRecommendationReasonDefinitions(Text);
            CREATE TABLE IF NOT EXISTS CinemaRecommendationReasonLinks (
                CinemaRecommendationEdgeId INTEGER NOT NULL, CinemaRecommendationReasonDefinitionId INTEGER NOT NULL,
                SortOrder INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(CinemaRecommendationEdgeId,CinemaRecommendationReasonDefinitionId),
                FOREIGN KEY(CinemaRecommendationEdgeId) REFERENCES CinemaRecommendationEdges(Id) ON DELETE CASCADE,
                FOREIGN KEY(CinemaRecommendationReasonDefinitionId) REFERENCES CinemaRecommendationReasonDefinitions(Id) ON DELETE RESTRICT);
            """),
        new Migration(
            "202611180008_MovieAwardBodyCanonical3NF",
            "Use AwardBodies and MovieAwardBodyLinks for organization names and drop legacy text",
            """
            CREATE TABLE IF NOT EXISTS AwardBodies (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                NameEnglish TEXT NOT NULL, NamePersian TEXT NULL,
                CountryCode TEXT NULL, Website TEXT NULL, LogoPath TEXT NULL,
                CreatedUtc TEXT NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_AwardBodies_NameEnglish ON AwardBodies(NameEnglish);
            CREATE TABLE IF NOT EXISTS MovieAwardBodyLinks (
                MovieAwardRecordId INTEGER NOT NULL, AwardBodyId INTEGER NOT NULL,
                PRIMARY KEY(MovieAwardRecordId,AwardBodyId),
                FOREIGN KEY(MovieAwardRecordId) REFERENCES MovieAwardRecords(Id) ON DELETE CASCADE,
                FOREIGN KEY(AwardBodyId) REFERENCES AwardBodies(Id) ON DELETE RESTRICT);
            """),
        new Migration(
            "202611230001_MovieAwardsNullSafeUniqueness",
            "Prevent duplicate movie award records when nullable identity fields are NULL",
            """
            -- quote(NULL) = 'NULL', whereas quote('NULL') = NULL;
            -- NULL and an actual empty string therefore remain distinct.
            -- No records are modified or removed by this migration.
            CREATE UNIQUE INDEX IF NOT EXISTS UX_MovieAwardRecords_NullSafeIdentity
                ON MovieAwardRecords
                    (MovieId, Provider, AwardText, quote(Year), quote(Category), quote(Recipient));
            """),
        new Migration(
            "202612090001_MovieAwardNominationIdentity",
            "Preserve separate movie award nominations",
            """
            DROP INDEX IF EXISTS IX_MovieAwardRecords_MovieId_Provider_AwardText_Year_Category_Recipient;
            DROP INDEX IF EXISTS UX_MovieAwardRecords_NullSafeIdentity;
            CREATE UNIQUE INDEX UX_MovieAwardRecords_NullSafeIdentity
                ON MovieAwardRecords (MovieId, Provider, AwardText, quote(Year), quote(Category), quote(Recipient), quote(NominationDetail), NominationOrdinal);
            """),
        new Migration(
            "202612090002_MovieAwardSourceIdentity",
            "Use stable IMDb nomination identifiers and retain legacy awards",
            """
            DROP INDEX IF EXISTS IX_MovieAwardRecords_MovieId_Provider_AwardText_Year_Category_Recipient;
            DROP INDEX IF EXISTS IX_MovieAwardRecords_MovieId_Provider_AwardText_Year_Category_Recipient_NominationDetail_NominationOrdinal;
            DROP INDEX IF EXISTS UX_MovieAwardRecords_NullSafeIdentity;
            CREATE UNIQUE INDEX IF NOT EXISTS UX_MovieAwardRecords_SourceIdentity
                ON MovieAwardRecords (MovieId, Provider, SourceNominationId)
                WHERE SourceNominationId IS NOT NULL;
            CREATE UNIQUE INDEX UX_MovieAwardRecords_NullSafeIdentity
                ON MovieAwardRecords (MovieId, Provider, AwardText, quote(Year), quote(Category), quote(Recipient), quote(NominationDetail), NominationOrdinal)
                WHERE SourceNominationId IS NULL;
            """),
    ];

    /// <summary>
    /// Protects databases created by releases before the versioned migration history existed.
    /// This runs before EnsureCreated and the legacy idempotent schema bridge.
    /// </summary>
    public static async Task BackupLegacyDatabaseBeforeBootstrapAsync(
        MovieManagerDbContext db,
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(databasePath))
            return;

        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'DatabaseMigrationHistory';";
        var hasMigrationHistory = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) > 0;
        if (!hasMigrationHistory)
            await CreateVerifiedBackupAsync(db, databasePath, "Legacy-Baseline-Before-Upgrade", cancellationToken);
    }

    public static async Task ApplyPendingAsync(
        MovieManagerDbContext db,
        string databasePath,
        CancellationToken cancellationToken = default,
        bool isFreshDatabase = false)
    {
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS DatabaseMigrationHistory (
                MigrationId TEXT NOT NULL CONSTRAINT PK_DatabaseMigrationHistory PRIMARY KEY,
                Description TEXT NOT NULL,
                AppliedUtc TEXT NOT NULL,
                DurationMs INTEGER NOT NULL,
                BackupPath TEXT NULL
            );
            """, cancellationToken);

        var applied = await ReadAppliedMigrationIdsAsync(db, cancellationToken);
        if (applied.Count == 0)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT OR IGNORE INTO DatabaseMigrationHistory
                    (MigrationId, Description, AppliedUtc, DurationMs, BackupPath)
                VALUES ({BaselineMigrationId}, {"Baseline for an existing MovieManager schema"},
                    {DateTime.UtcNow.ToString("O")}, {0}, {(string?)null});
                """, cancellationToken);
            applied.Add(BaselineMigrationId);
        }

        var knownIds = Migrations.Select(x => x.Id).Append(BaselineMigrationId).ToHashSet(StringComparer.Ordinal);
        var unknown = applied.Where(x => !knownIds.Contains(x)).ToArray();
        if (unknown.Length > 0)
        {
            throw new InvalidOperationException(
                "This database contains migrations not recognized by this application version: " +
                string.Join(", ", unknown) + ". Update MovieManager before opening this database.");
        }

        foreach (var migration in Migrations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (applied.Contains(migration.Id))
                continue;

            // A verified SQLite online backup is required before every schema-changing migration.
            // On first launch there is no pre-existing user data to back up.
            // Upgrades of existing databases always retain verified backups.
            string? backupPath = isFreshDatabase ? null
                : await CreateVerifiedBackupAsync(db, databasePath, migration.Id, cancellationToken);
            var stopwatch = Stopwatch.StartNew();

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                // Re-check after acquiring the write transaction so two app instances
                // cannot apply the same migration concurrently.
                if (await IsMigrationAppliedInCurrentTransactionAsync(db, migration.Id, cancellationToken))
                {
                    await transaction.CommitAsync(cancellationToken);
                    applied.Add(migration.Id);
                    continue;
                }

                if (migration.Id == "202611080002_CinemaArchiveEntities")
                    await EnsureSqliteColumnAsync(db, "MovieAwardRecords", "AwardOrganization", "TEXT NULL", cancellationToken);
                if (migration.Id == "202611180001_NormalizedMovieCatalogAttributes")
                {
                    // Fresh EF schemas are 3NF from creation. Temporary columns let the
                    // historic backfill migration run on both new and old installations.
                    await EnsureSqliteColumnAsync(db, "Movies", "GenresJson", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "Movies", "OriginalLanguage", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "Movies", "CountryCodes", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "Movies", "AgeRating", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "Movies", "WatchStatus", "TEXT NULL", cancellationToken);
                }
                if (migration.Id == "202611100001_PluginManifestIntegrity")
                    await EnsureSqliteColumnAsync(db, "PluginRegistrations", "ManifestSha256", "TEXT NOT NULL DEFAULT ''", cancellationToken);
                if (migration.Id == "202611100002_PluginPublisherSignatures")
                {
                    await EnsureSqliteColumnAsync(db, "PluginRegistrations", "PublisherFingerprint", "TEXT NOT NULL DEFAULT ''", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "PluginRegistrations", "SignatureVerified", "INTEGER NOT NULL DEFAULT 0", cancellationToken);
                }
                if (migration.Id == "202611080004_ProfilePermissions_MetadataAudit_SecurityRecovery")
                    await EnsureSqliteColumnAsync(db, "MetadataChangeLogs", "ActorProfileId", "INTEGER NULL", cancellationToken);
                if (migration.Id == "202611090006_CinemaOperationsAndAcquisition")
                    await EnsureSqliteColumnAsync(db, "ArchiveStorageUnits", "RootPath", "TEXT NULL", cancellationToken);
                if (migration.Id == "202611130002_MovieCreditTopStars")
                    await EnsureSqliteColumnAsync(db, "MovieCredits", "IsTopStar", "INTEGER NOT NULL DEFAULT 0", cancellationToken);
                if (migration.Id == "202611130003_PersonHeightAndDeathPlace")
                {
                    await EnsureSqliteColumnAsync(db, "People", "PlaceOfDeath", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "People", "Height", "TEXT NULL", cancellationToken);
                }
                if (migration.Id == "202611150001_MovieCreditPersianRole")
                    await EnsureSqliteColumnAsync(db, "MovieCredits", "CharacterNamePersian", "TEXT NULL", cancellationToken);
                if (migration.Id == "202611170003_PersonDeathCause")
                    await EnsureSqliteColumnAsync(db, "People", "DeathCause", "TEXT NULL", cancellationToken);
                if (migration.Id == "202611170005_ArchiveFolderPath")
                    await EnsureSqliteColumnAsync(db, "ArchiveItemLocations", "FolderPath", "TEXT NULL", cancellationToken);
                if (migration.Id == "202611170004_PersonDeathCauseLocalized")
                    await EnsureSqliteColumnAsync(db, "People", "DeathCauseLocalized", "TEXT NULL", cancellationToken);
                if (migration.Id == "202611170001_MovieFileReleaseDetails")
                {
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "ReleaseGroupName", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "ReleaseSource", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "ReleaseEdition", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "ReleaseQuality", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "ReleaseNotes", "TEXT NULL", cancellationToken);
                }
                if (migration.Id == "202611170002_MovieFileMediaInfoTechnicalDetails")
                {
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "VideoFormat", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "ContainerFormat", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "ColorRange", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "AudioProfile", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "AudioSampleRate", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "SubtitleLanguage", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "HdrFormat", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "DolbyVisionProfile", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "VideoProfile", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "BitDepth", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "ChromaSubsampling", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "ColorPrimaries", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "TransferCharacteristics", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "FrameRate", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "VideoBitrate", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "OverallBitrate", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "AudioFormat", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "AudioChannels", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "AudioBitrate", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "SubtitleFormat", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "ChapterCount", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "MaxCll", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "MaxFall", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "EncoderLibrary", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "MediaInfoReportJson", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieFiles", "MediaInfoScannedUtc", "TEXT NULL", cancellationToken);
                }
                // Older migration scripts import values from denormalized columns.
                // A new database created from the current EF Core 3NF model has no
                // such columns at all; temporarily supply nullable legacy fields
                // so the versioned migrations can run on both old and new schemas.
                // The corresponding 3NF migrations remove them after backfilling.
                if (migration.Id == "202611080002_CinemaArchiveEntities")
                    await EnsureSqliteColumnAsync(db, "MovieAwardRecords", "AwardOrganization", "TEXT NULL", cancellationToken);
                if (migration.Id == "202611180001_NormalizedMovieCatalogAttributes")
                {
                    await EnsureSqliteColumnAsync(db, "MovieWatchStatusDefinitions", "NamePersian", "TEXT NULL", cancellationToken);
                    foreach (var column in new[] { "GenresJson", "OriginalLanguage", "CountryCodes", "AgeRating", "WatchStatus" })
                        await EnsureSqliteColumnAsync(db, "Movies", column, "TEXT NULL", cancellationToken);
                }
                if (migration.Id == "202612090001_MovieAwardNominationIdentity")
                {
                    await EnsureSqliteColumnAsync(db, "MovieAwardRecords", "NominationDetail", "TEXT NULL", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieAwardRecords", "NominationOrdinal", "INTEGER NOT NULL DEFAULT 0", cancellationToken);
                    await EnsureSqliteColumnAsync(db, "MovieAwardRecords", "Rank", "INTEGER NULL", cancellationToken);
                }
                if (migration.Id == "202612090002_MovieAwardSourceIdentity")
                    await EnsureSqliteColumnAsync(db, "MovieAwardRecords", "SourceNominationId", "TEXT NULL", cancellationToken);
                await db.Database.ExecuteSqlRawAsync(migration.Sql, cancellationToken);
                if (migration.Id == "202611180003_PureCatalog3NF_NoLegacyColumns")
                    await NormalizeSeriesLegacyValuesAsync(db, cancellationToken);
                if (migration.Id == "202611180003_PureCatalog3NF_NoLegacyColumns")
                    await NormalizeMovieCountriesLegacyAsync(db, cancellationToken);
                if (migration.Id == "202611180006_CinemaDnaTagLists3NF")
                    await NormalizeDnaListsAsync(db, cancellationToken);
                if (migration.Id == "202611180007_NormalizedApiPermissionsAndRecommendationReasons")
                    await NormalizeApiAndRecommendationListsAsync(db, cancellationToken);
                if (migration.Id == "202611180008_MovieAwardBodyCanonical3NF")
                    await NormalizeAwardOrganizationsAsync(db, cancellationToken);
                if (migration.Id == "202611180005_FilmJournalTags3NF")
                    await NormalizeJournalTagsAsync(db, cancellationToken);
                if (migration.Id == "202611180004_MovieFileControlledVocabularies3NF")
                {
                    await NormalizeFileAttributesAsync(db, cancellationToken);
                }
                if (migration.Id == "202611180003_PureCatalog3NF_NoLegacyColumns")
                {
                    foreach (var table in new[] { "Movies", "TvSeries" })
                        foreach (var column in new[] { "GenresJson", "OriginalLanguage", "CountryCodes", "AgeRating", "WatchStatus" })
                            await DropSqliteColumnIfExistsAsync(db, table, column, cancellationToken);
                }
                stopwatch.Stop();
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO DatabaseMigrationHistory
                        (MigrationId, Description, AppliedUtc, DurationMs, BackupPath)
                    VALUES ({migration.Id}, {migration.Description},
                        {DateTime.UtcNow.ToString("O")}, {(long)stopwatch.Elapsed.TotalMilliseconds}, {backupPath});
                    """, cancellationToken);

                // The event table is introduced by the first migration; write its own audit record
                // only after the table exists and within the same transaction.
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO DatabaseMaintenanceEvents (EventType, Description, CreatedUtc, DetailsJson)
                    VALUES ({"SchemaMigration"}, {migration.Description}, {DateTime.UtcNow.ToString("O")}, {(string?)null});
                    """, cancellationToken);

                await transaction.CommitAsync(cancellationToken);
                applied.Add(migration.Id);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                // Keep the verified backup. Never attempt destructive automatic rollback of user data.
                throw;
            }
        }
    }

    private static async Task<bool> IsMigrationAppliedInCurrentTransactionAsync(
        MovieManagerDbContext db,
        string migrationId,
        CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM DatabaseMigrationHistory WHERE MigrationId = $migrationId;";
        command.Parameters.Add(new SqliteParameter("$migrationId", migrationId));
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        var count = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        return count > 0;
    }

    private static async Task<HashSet<string>> ReadAppliedMigrationIdsAsync(
        MovieManagerDbContext db,
        CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT MigrationId FROM DatabaseMigrationHistory;";
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(cancellationToken);
        var result = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(reader.GetString(0));
        return result;
    }

    private static async Task<string> CreateVerifiedBackupAsync(
        MovieManagerDbContext db,
        string databasePath,
        string migrationId,
        CancellationToken cancellationToken)
    {
        var fullDatabasePath = Path.GetFullPath(databasePath);
        if (!File.Exists(fullDatabasePath))
            throw new FileNotFoundException("The SQLite database file was not found; migration was not started.", fullDatabasePath);

        var backupDirectory = Path.Combine(Path.GetDirectoryName(fullDatabasePath)!, "Backups", "DatabaseMigrations");
        Directory.CreateDirectory(backupDirectory);
        var safeMigrationName = string.Concat(migrationId.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-'));
        var backupPath = Path.Combine(backupDirectory,
            $"movie-manager-{safeMigrationName}-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.db");

        var source = db.Database.GetDbConnection() as SqliteConnection
            ?? throw new InvalidOperationException("Database migration backups require the Microsoft.Data.Sqlite provider.");
        var openedSourceHere = source.State != System.Data.ConnectionState.Open;
        if (openedSourceHere)
            await source.OpenAsync(cancellationToken);

        try
        {
            await using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = backupPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString());
            await destination.OpenAsync(cancellationToken);
            source.BackupDatabase(destination);

            await using var integrity = destination.CreateCommand();
            integrity.CommandText = "PRAGMA integrity_check;";
            var integrityResult = Convert.ToString(await integrity.ExecuteScalarAsync(cancellationToken));
            if (!string.Equals(integrityResult, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The database backup failed SQLite integrity_check: " + integrityResult);
        }
        catch
        {
            if (File.Exists(backupPath))
                File.Delete(backupPath);
            throw;
        }
        finally
        {
            if (openedSourceHere)
                await source.CloseAsync();
        }

        return backupPath;
    }

    // SQLite cannot bind table/column identifiers as SQL parameters. All identifiers are
    // validated before being inserted into schema migration SQL; values use parameters.
    private static string QuoteSqliteIdentifier(string identifier)
    {
        if (string.IsNullOrEmpty(identifier) ||
            !(identifier[0] is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_') ||
            identifier.Skip(1).Any(c => !(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_')))
            throw new ArgumentException("Invalid SQLite identifier.", nameof(identifier));
        return $"\"{identifier}\"";
    }

    private static string ValidateLegacyColumnDefinition(string definition) => definition switch
    {
        "TEXT NULL" or "TEXT NOT NULL DEFAULT ''" or "INTEGER NOT NULL DEFAULT 0" or "INTEGER NULL" => definition,
        _ => throw new ArgumentException("Unsupported SQLite column definition.", nameof(definition))
    };

    private static async Task EnsureSqliteColumnAsync(MovieManagerDbContext db, string table, string column, string definition, CancellationToken ct)
    {
        var quotedTable = QuoteSqliteIdentifier(table);
        var quotedColumn = QuoteSqliteIdentifier(column);
        var checkedDefinition = ValidateLegacyColumnDefinition(definition);
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({quotedTable});";
        await using var reader = await command.ExecuteReaderAsync(ct);
        var exists = false;
        while (await reader.ReadAsync(ct))
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
        await reader.CloseAsync();
        if (!exists)
        {
            // Only whitelisted type definitions and validated identifiers enter this DDL.
            var ddl = $"ALTER TABLE {quotedTable} ADD COLUMN {quotedColumn} {checkedDefinition};";
            await db.Database.ExecuteSqlRawAsync(ddl, ct);
        }
    }
    private static async Task NormalizeAwardOrganizationsAsync(MovieManagerDbContext db, CancellationToken ct)
    {
        if (!await SqliteColumnExistsAsync(db, "MovieAwardRecords", "AwardOrganization", ct)) return;
        await db.Database.ExecuteSqlRawAsync("""
            INSERT OR IGNORE INTO AwardBodies(NameEnglish,CreatedUtc)
                SELECT DISTINCT trim(AwardOrganization),CURRENT_TIMESTAMP FROM MovieAwardRecords
                WHERE AwardOrganization IS NOT NULL AND trim(AwardOrganization)<>'';
            INSERT OR IGNORE INTO MovieAwardBodyLinks(MovieAwardRecordId,AwardBodyId)
                SELECT r.Id,b.Id FROM MovieAwardRecords r
                JOIN AwardBodies b ON b.NameEnglish=trim(r.AwardOrganization)
                WHERE r.AwardOrganization IS NOT NULL AND trim(r.AwardOrganization)<>'';
            """,ct);
        await DropSqliteColumnIfExistsAsync(db, "MovieAwardRecords", "AwardOrganization", ct);
    }
    private static async Task NormalizeApiAndRecommendationListsAsync(MovieManagerDbContext db, CancellationToken ct)
    {
        if (await SqliteColumnExistsAsync(db, "ApiClientCredentials", "PermissionsJson", ct))
        {
            await db.Database.ExecuteSqlRawAsync("""
                INSERT OR IGNORE INTO ApiPermissionDefinitions(Code)
                    SELECT DISTINCT trim(j.value) FROM ApiClientCredentials c,
                        json_each(CASE WHEN json_valid(c.PermissionsJson) THEN c.PermissionsJson ELSE '[]' END) j
                    WHERE j.type='text' AND trim(j.value)<>'';
                INSERT OR IGNORE INTO ApiClientPermissionLinks(ApiClientCredentialId,ApiPermissionDefinitionId)
                    SELECT c.Id,d.Id FROM ApiClientCredentials c,
                        json_each(CASE WHEN json_valid(c.PermissionsJson) THEN c.PermissionsJson ELSE '[]' END) j
                    JOIN ApiPermissionDefinitions d ON d.Code=trim(j.value)
                    WHERE j.type='text' AND trim(j.value)<>'';
                """,ct);
            await DropSqliteColumnIfExistsAsync(db,"ApiClientCredentials","PermissionsJson",ct);
        }
        if (await SqliteColumnExistsAsync(db,"CinemaRecommendationEdges","ReasonsJson",ct))
        {
            await db.Database.ExecuteSqlRawAsync("""
                INSERT OR IGNORE INTO CinemaRecommendationReasonDefinitions(Text)
                    SELECT DISTINCT trim(j.value) FROM CinemaRecommendationEdges e,
                        json_each(CASE WHEN json_valid(e.ReasonsJson) THEN e.ReasonsJson ELSE '[]' END) j
                    WHERE j.type='text' AND trim(j.value)<>'';
                INSERT OR IGNORE INTO CinemaRecommendationReasonLinks(CinemaRecommendationEdgeId,CinemaRecommendationReasonDefinitionId,SortOrder)
                    SELECT e.Id,d.Id,CAST(j.key AS INTEGER) FROM CinemaRecommendationEdges e,
                        json_each(CASE WHEN json_valid(e.ReasonsJson) THEN e.ReasonsJson ELSE '[]' END) j
                    JOIN CinemaRecommendationReasonDefinitions d ON d.Text=trim(j.value)
                    WHERE j.type='text' AND trim(j.value)<>'';
                """,ct);
            await DropSqliteColumnIfExistsAsync(db,"CinemaRecommendationEdges","ReasonsJson",ct);
        }
    }
    private static async Task NormalizeDnaListsAsync(MovieManagerDbContext db, CancellationToken ct)
    {
        foreach (var (column, category) in new[] { ("ThemesJson", "Theme"), ("SimilarityTagsJson", "SimilarityTag") })
        {
            if (!await SqliteColumnExistsAsync(db, "CinemaDnaProfiles", column, ct)) continue;
            // Fixed legacy columns only; identifier must not become a SQL parameter.
            var quotedColumn = QuoteSqliteIdentifier(column);
            var insertDefinitions = $"""
                INSERT OR IGNORE INTO CinemaDnaTagDefinitions(Category,Text)
                    SELECT DISTINCT @p0,trim(j.value) FROM CinemaDnaProfiles d,
                        json_each(CASE WHEN json_valid(d.{quotedColumn}) THEN d.{quotedColumn} ELSE '[]' END) j
                    WHERE j.type='text' AND trim(j.value)<>'';
                """;
            await db.Database.ExecuteSqlRawAsync(insertDefinitions, new object[] { category }, ct);
            // Category is a value parameter; only the validated identifier is composed into SQL.
            var insertLinks = $"""
                INSERT OR IGNORE INTO CinemaDnaTagLinks(CinemaDnaProfileId,CinemaDnaTagDefinitionId)
                    SELECT d.Id,v.Id FROM CinemaDnaProfiles d,
                        json_each(CASE WHEN json_valid(d.{quotedColumn}) THEN d.{quotedColumn} ELSE '[]' END) j
                    JOIN CinemaDnaTagDefinitions v ON v.Category=@p0 AND v.Text=trim(j.value)
                    WHERE j.type='text' AND trim(j.value)<>'';
                """;
            await db.Database.ExecuteSqlRawAsync(insertLinks, new object[] { category }, ct);
            await DropSqliteColumnIfExistsAsync(db, "CinemaDnaProfiles", column, ct);
        }
    }
    private static async Task NormalizeJournalTagsAsync(MovieManagerDbContext db, CancellationToken ct)
    {
        if (!await SqliteColumnExistsAsync(db, "FilmJournalEntries", "Tags", ct)) return;
        var rows = new List<(int Id, string Text)>();
        await using (var query = db.Database.GetDbConnection().CreateCommand())
        {
            query.CommandText = "SELECT Id,Tags FROM FilmJournalEntries WHERE Tags IS NOT NULL AND trim(Tags)<>'';";
            await using var reader = await query.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) rows.Add((reader.GetInt32(0),reader.GetString(1)));
        }
        foreach (var item in rows)
            foreach (var tag in item.Text.Split([',',';','،','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                await db.Database.ExecuteSqlAsync($"INSERT OR IGNORE INTO FilmJournalTagDefinitions(Name) VALUES({tag});",ct);
                await db.Database.ExecuteSqlAsync($"INSERT OR IGNORE INTO FilmJournalTagLinks(FilmJournalEntryId,FilmJournalTagDefinitionId) SELECT {item.Id},Id FROM FilmJournalTagDefinitions WHERE Name={tag} LIMIT 1;",ct);
            }
        await DropSqliteColumnIfExistsAsync(db, "FilmJournalEntries", "Tags", ct);
    }
    private static readonly string[] LegacyFileAttributeColumns =
    ["ReleaseGroupName", "ReleaseSource", "ReleaseEdition", "ReleaseQuality", "VideoFormat", "ContainerFormat", "ColorRange", "AudioProfile", "AudioSampleRate", "SubtitleLanguage", "HdrFormat", "DolbyVisionProfile", "VideoProfile", "BitDepth", "ChromaSubsampling", "ColorPrimaries", "TransferCharacteristics", "FrameRate", "AudioFormat", "AudioChannels", "SubtitleFormat"];
    private static async Task NormalizeFileAttributesAsync(MovieManagerDbContext db, CancellationToken ct)
    {
        foreach (var column in LegacyFileAttributeColumns)
        {
            if (!await SqliteColumnExistsAsync(db, "MovieFiles", column, ct)) continue;
            var quotedColumn = QuoteSqliteIdentifier(column); // LegacyFileAttributeColumns is an internal allowlist.
            var insertAttributes = $"""
                INSERT OR IGNORE INTO MovieFileAttributeDefinitions(Category,Code)
                    SELECT @p0,trim({quotedColumn}) FROM MovieFiles
                    WHERE {quotedColumn} IS NOT NULL AND trim({quotedColumn})<>'';
                INSERT OR IGNORE INTO MovieFileAttributeLinks(MovieFileId,DefinitionId)
                    SELECT f.Id,d.Id FROM MovieFiles f
                    JOIN MovieFileAttributeDefinitions d ON d.Category=@p0 AND d.Code=trim(f.{quotedColumn})
                    WHERE f.{quotedColumn} IS NOT NULL AND trim(f.{quotedColumn})<>'';
                """;
            await db.Database.ExecuteSqlRawAsync(insertAttributes, new object[] { column }, ct);
            await DropSqliteColumnIfExistsAsync(db, "MovieFiles", column, ct);
        }
    }
    // Explicitly whitelisted table and column names; none come from user inputs.
    private static async Task<bool> SqliteColumnExistsAsync(MovieManagerDbContext db,
        string table, string column, CancellationToken ct)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"PRAGMA table_info({QuoteSqliteIdentifier(table)});";
        if (command.Connection!.State != System.Data.ConnectionState.Open)
            await command.Connection.OpenAsync(ct);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static async Task DropSqliteColumnIfExistsAsync(MovieManagerDbContext db,
        string table, string column, CancellationToken ct)
    {
        if (await SqliteColumnExistsAsync(db, table, column, ct))
        {
            var ddl = $"ALTER TABLE {QuoteSqliteIdentifier(table)} DROP COLUMN {QuoteSqliteIdentifier(column)};";
            await db.Database.ExecuteSqlRawAsync(ddl, ct);
        }
    }

    private static async Task NormalizeMovieCountriesLegacyAsync(MovieManagerDbContext db, CancellationToken ct)
    {
        if (!await SqliteColumnExistsAsync(db, "Movies", "CountryCodes", ct)) return;
        var rows = new List<(int Id, string Codes)>();
        await using (var query = db.Database.GetDbConnection().CreateCommand())
        {
            query.CommandText = "SELECT Id,CountryCodes FROM Movies WHERE CountryCodes IS NOT NULL AND trim(CountryCodes)<>'';";
            await using var reader = await query.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) rows.Add((reader.GetInt32(0), reader.GetString(1)));
        }
        foreach (var item in rows)
            foreach (var code in item.Codes.Split([',',';','|',' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Where(x => System.Text.RegularExpressions.Regex.IsMatch(x, "^[A-Z]{2}$")).Distinct())
            {
                await db.Database.ExecuteSqlAsync($"INSERT OR IGNORE INTO ProductionCountries(IsoCode,NameEnglish) VALUES({code},{code});",ct);
                await db.Database.ExecuteSqlAsync($"INSERT OR IGNORE INTO MovieCountryLinks(MovieId,CountryCode) VALUES({item.Id},{code});",ct);
            }
    }
    private static async Task NormalizeSeriesLegacyValuesAsync(MovieManagerDbContext db, CancellationToken ct)
    {
        // A newly created EF schema has no legacy columns; an older one needs all
        // five fields present before the shared migration copies them into FK links.
        foreach (var field in new[] { "GenresJson", "OriginalLanguage", "CountryCodes", "AgeRating", "WatchStatus" })
            await EnsureSqliteColumnAsync(db, "TvSeries", field, "TEXT NULL", ct);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT OR IGNORE INTO MovieGenres(NameEnglish)
                SELECT DISTINCT trim(j.value) FROM TvSeries t, json_each(
                    CASE WHEN json_valid(t.GenresJson) THEN t.GenresJson ELSE '[]' END) j
                WHERE j.type='text' AND trim(j.value)<>'';
            INSERT OR IGNORE INTO SeriesGenreLinks(TvSeriesId,MovieGenreId)
                SELECT t.Id,g.Id FROM TvSeries t,
                    json_each(CASE WHEN json_valid(t.GenresJson) THEN t.GenresJson ELSE '[]' END) j
                    JOIN MovieGenres g ON g.NameEnglish=trim(j.value) COLLATE NOCASE
                WHERE j.type='text' AND trim(j.value)<>'';
            INSERT OR IGNORE INTO SpokenLanguages(IsoCode,NameEnglish)
                SELECT DISTINCT lower(trim(OriginalLanguage)),lower(trim(OriginalLanguage)) FROM TvSeries
                WHERE length(trim(OriginalLanguage)) BETWEEN 2 AND 3;
            INSERT OR IGNORE INTO SeriesLanguageLinks(TvSeriesId,LanguageCode,IsOriginal)
                SELECT t.Id,l.IsoCode,1 FROM TvSeries t
                JOIN SpokenLanguages l ON l.IsoCode=lower(trim(t.OriginalLanguage))
                WHERE trim(COALESCE(t.OriginalLanguage,''))<>'';
            INSERT OR IGNORE INTO MovieAgeRatingDefinitions(Code)
                SELECT DISTINCT trim(AgeRating) FROM TvSeries
                WHERE trim(COALESCE(AgeRating,''))<>'';
            INSERT OR IGNORE INTO SeriesAgeRatingLinks(TvSeriesId,MovieAgeRatingDefinitionId)
                SELECT t.Id,d.Id FROM TvSeries t JOIN MovieAgeRatingDefinitions d ON d.Code=trim(t.AgeRating)
                WHERE trim(COALESCE(t.AgeRating,''))<>'';
            INSERT OR IGNORE INTO MovieWatchStatusDefinitions(Code)
                SELECT DISTINCT trim(WatchStatus) FROM TvSeries
                WHERE trim(COALESCE(WatchStatus,''))<>'';
            INSERT OR IGNORE INTO SeriesWatchStatusLinks(TvSeriesId,MovieWatchStatusDefinitionId)
                SELECT t.Id,d.Id FROM TvSeries t JOIN MovieWatchStatusDefinitions d ON d.Code=trim(t.WatchStatus)
                WHERE trim(COALESCE(t.WatchStatus,''))<>'';
            """, ct);
        // Country codes for series are split in managed code so the migrations also
        // handle legacy comma/semicolon lists without SQLite extension dependencies.
        var countryRows = new List<(int Id, string Codes)>();
        await using (var query = db.Database.GetDbConnection().CreateCommand())
        {
            query.CommandText = "SELECT Id,CountryCodes FROM TvSeries WHERE CountryCodes IS NOT NULL AND trim(CountryCodes)<>'';";
            await using var reader = await query.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) countryRows.Add((reader.GetInt32(0), reader.GetString(1)));
        }
        foreach (var row in countryRows)
            foreach (var code in row.Codes.Split([',',';','|',' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Where(x => System.Text.RegularExpressions.Regex.IsMatch(x, "^[A-Z]{2}$")).Distinct())
            {
                await db.Database.ExecuteSqlAsync($"INSERT OR IGNORE INTO ProductionCountries(IsoCode,NameEnglish) VALUES({code},{code});",ct);
                await db.Database.ExecuteSqlAsync($"INSERT OR IGNORE INTO SeriesCountryLinks(TvSeriesId,CountryCode) VALUES({row.Id},{code});",ct);
            }
    }

}

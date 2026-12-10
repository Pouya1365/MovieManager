using System.IO;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;

namespace MovieManager.Infrastructure.Data;

public static class DatabaseBootstrapper
{
    private static string? _configuredDataDirectory;
    public static string DataDirectory =>
        _configuredDataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MovieManager");

    public static void ConfigureDataDirectory(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            _configuredDataDirectory = Path.GetFullPath(path);
    }
    public static string DatabasePath => Path.Combine(DataDirectory, "movie-manager.db");

    public static async Task EnsureProfileSyncKeysAsync(MovieManagerDbContext db, CancellationToken ct = default)
    {
        var connection = db.Database.GetDbConnection();
        var close = connection.State != System.Data.ConnectionState.Open;
        if (close) await connection.OpenAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA table_info('UserProfiles');";
            var hasColumn = false;
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                    if (string.Equals(reader.GetString(1), "SyncKey", StringComparison.OrdinalIgnoreCase))
                        hasColumn = true;
            }
            if (!hasColumn)
            {
                await using var alter = connection.CreateCommand();
                alter.CommandText = "ALTER TABLE UserProfiles ADD COLUMN SyncKey TEXT NOT NULL DEFAULT '';";
                await alter.ExecuteNonQueryAsync(ct);
            }
            await using var backfill = connection.CreateCommand();
            backfill.CommandText = "UPDATE UserProfiles SET SyncKey = lower(hex(randomblob(16))) WHERE SyncKey IS NULL OR SyncKey = '';";
            await backfill.ExecuteNonQueryAsync(ct);
            await using var index = connection.CreateCommand();
            index.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS IX_UserProfiles_SyncKey ON UserProfiles(SyncKey);";
            await index.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            if (close) await connection.CloseAsync();
        }
    }

    public static MovieManagerDbContext CreateContext()
    {
        Directory.CreateDirectory(DataDirectory);
        var options = new DbContextOptionsBuilder<MovieManagerDbContext>()
            .UseSqlite($"Data Source={DatabasePath};Cache=Shared;").Options;
        return new MovieManagerDbContext(options);
    }

    public static async Task InitializeAsync()
    {
        Directory.CreateDirectory(DataDirectory);
        // A new database has no user data to protect. Avoid generating a backup
        // for each initial schema migration; upgrades still retain verified backups.
        var isFreshDatabase = !File.Exists(DatabasePath);
        foreach (var folder in new[] { "Images/Posters", "Images/Backdrops", "Images/CompanyLogos", "Images/Actors", "Images/People", "Subtitles", "Backups", "Themes" })
            Directory.CreateDirectory(Path.Combine(DataDirectory, folder));

        await using var db = CreateContext();
        // Back up a pre-migration database before EnsureCreated or any legacy schema bridge runs.
        await DatabaseMigrationRunner.BackupLegacyDatabaseBeforeBootstrapAsync(db, DatabasePath);
        await db.Database.EnsureCreatedAsync();
        await EnsureProfileSyncKeysAsync(db);
        // Physical 3NF: the early profile backfill reads the shared status IDs,
        // never removed text columns from Movies or TvSeries.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS MovieWatchStatusDefinitions (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Code TEXT NOT NULL UNIQUE,
                NamePersian TEXT NULL);
            CREATE TABLE IF NOT EXISTS MovieWatchStatusLinks (
                MovieId INTEGER NOT NULL, MovieWatchStatusDefinitionId INTEGER NOT NULL,
                PRIMARY KEY(MovieId,MovieWatchStatusDefinitionId),
                FOREIGN KEY(MovieId) REFERENCES Movies(Id) ON DELETE CASCADE,
                FOREIGN KEY(MovieWatchStatusDefinitionId) REFERENCES MovieWatchStatusDefinitions(Id));
            CREATE TABLE IF NOT EXISTS SeriesWatchStatusLinks (
                TvSeriesId INTEGER NOT NULL PRIMARY KEY, MovieWatchStatusDefinitionId INTEGER NOT NULL,
                FOREIGN KEY(TvSeriesId) REFERENCES TvSeries(Id) ON DELETE CASCADE,
                FOREIGN KEY(MovieWatchStatusDefinitionId) REFERENCES MovieWatchStatusDefinitions(Id));
            """);
        // A 3NF release previously created this table with Id/Code only here, while
        // the catalog migration subsequently inserts (Code, NamePersian). SQLite's
        // CREATE TABLE IF NOT EXISTS does not add missing columns on existing DBs.
        // Repair the incomplete bootstrap schema before any versioned migration runs.
        await EnsureSqliteColumnAsync(db, "MovieWatchStatusDefinitions", "NamePersian", "TEXT NULL");
        // Existing installations were created before official TMDB collections were
        // added to the EF model. EnsureCreated() does not create new tables in an
        // existing SQLite database; the explicit idempotent bridge is essential.
        // These are independent of profile-based MovieCollections.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS MovieSagaCollections (
                Id INTEGER NOT NULL CONSTRAINT PK_MovieSagaCollections PRIMARY KEY AUTOINCREMENT,
                TmdbId INTEGER NOT NULL,
                NameEnglish TEXT NOT NULL,
                NamePersian TEXT NULL,
                OverviewEnglish TEXT NULL,
                OverviewPersian TEXT NULL,
                PosterPath TEXT NULL,
                BackdropPath TEXT NULL,
                UpdatedUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieSagaCollections_TmdbId
                ON MovieSagaCollections (TmdbId);

            CREATE TABLE IF NOT EXISTS MovieSagaCollectionItems (
                MovieSagaCollectionId INTEGER NOT NULL,
                MovieId INTEGER NOT NULL,
                SortOrder INTEGER NOT NULL,
                CONSTRAINT PK_MovieSagaCollectionItems PRIMARY KEY (MovieSagaCollectionId, MovieId),
                CONSTRAINT FK_MovieSagaCollectionItems_MovieSagaCollections_MovieSagaCollectionId
                    FOREIGN KEY (MovieSagaCollectionId) REFERENCES MovieSagaCollections (Id) ON DELETE CASCADE,
                CONSTRAINT FK_MovieSagaCollectionItems_Movies_MovieId
                    FOREIGN KEY (MovieId) REFERENCES Movies (Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_MovieSagaCollectionItems_MovieId
                ON MovieSagaCollectionItems (MovieId);
            """);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS ImdbTop250RankSnapshots (
                Id INTEGER NOT NULL CONSTRAINT PK_ImdbTop250RankSnapshots PRIMARY KEY AUTOINCREMENT,
                ImdbId TEXT NOT NULL,
                Rank INTEGER NOT NULL,
                Title TEXT NOT NULL,
                Year INTEGER NULL,
                Rating REAL NULL,
                VoteCount INTEGER NULL,
                CapturedUtc TEXT NOT NULL,
                SourceUrl TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_ImdbTop250RankSnapshots_ImdbId_CapturedUtc
                ON ImdbTop250RankSnapshots (ImdbId, CapturedUtc);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ImdbTop250RankSnapshots_CapturedUtc_ImdbId
                ON ImdbTop250RankSnapshots (CapturedUtc, ImdbId);
            """);
        // Phase 32/35: profile-scoped watch scheduling and persisted, user-approved awards.
        // Idempotent DDL also upgrades databases created by earlier releases.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS WatchSchedules (
                Id INTEGER NOT NULL CONSTRAINT PK_WatchSchedules PRIMARY KEY AUTOINCREMENT,
                ProfileId INTEGER NOT NULL,
                Title TEXT NOT NULL,
                CatalogType TEXT NOT NULL,
                CatalogItemId INTEGER NULL,
                PlannedStartUtc TEXT NOT NULL,
                DurationMinutes INTEGER NOT NULL,
                Status TEXT NOT NULL,
                Notes TEXT NULL,
                CreatedUtc TEXT NOT NULL,
                UpdatedUtc TEXT NOT NULL,
                CONSTRAINT FK_WatchSchedules_UserProfiles_ProfileId
                    FOREIGN KEY (ProfileId) REFERENCES UserProfiles (Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_WatchSchedules_ProfileId_PlannedStartUtc_Status
                ON WatchSchedules (ProfileId, PlannedStartUtc, Status);

            CREATE TABLE IF NOT EXISTS MovieAwardRecords (
                Id INTEGER NOT NULL CONSTRAINT PK_MovieAwardRecords PRIMARY KEY AUTOINCREMENT,
                MovieId INTEGER NOT NULL,
                AwardText TEXT NOT NULL,
                AwardOrganization TEXT NULL,
                Category TEXT NULL,
                Year TEXT NULL,
                Recipient TEXT NULL,
                SourceNominationId TEXT NULL,
                NominationDetail TEXT NULL,
                NominationOrdinal INTEGER NOT NULL DEFAULT 0,
                Rank INTEGER NULL,
                IsWinner INTEGER NULL,
                Provider TEXT NOT NULL,
                SourceUrl TEXT NULL,
                RetrievedUtc TEXT NOT NULL,
                CONSTRAINT FK_MovieAwardRecords_Movies_MovieId
                    FOREIGN KEY (MovieId) REFERENCES Movies (Id) ON DELETE CASCADE
            );
            -- Award uniqueness is managed by versioned migrations.
            """);

        // Phase 121: Cinema DNA and explicit movie-universe relationships. Idempotent for existing libraries.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS CinemaDnaProfiles (
                Id INTEGER NOT NULL CONSTRAINT PK_CinemaDnaProfiles PRIMARY KEY AUTOINCREMENT,
                MovieId INTEGER NOT NULL,
                Model TEXT NOT NULL,
                Tone TEXT NOT NULL,
                ThemesJson TEXT NOT NULL,
                NarrativeStyle TEXT NOT NULL,
                VisualStyle TEXT NOT NULL,
                Pacing TEXT NOT NULL,
                EmotionalProfile TEXT NOT NULL,
                EndingType TEXT NOT NULL,
                SimilarityTagsJson TEXT NOT NULL,
                SpoilerPolicy TEXT NOT NULL,
                RawJson TEXT NOT NULL,
                GeneratedUtc TEXT NOT NULL,
                CONSTRAINT FK_CinemaDnaProfiles_Movies_MovieId FOREIGN KEY (MovieId) REFERENCES Movies (Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_CinemaDnaProfiles_MovieId ON CinemaDnaProfiles (MovieId);
            -- Independent localized analysis results: added idempotently for existing SQLite libraries.
            CREATE TABLE IF NOT EXISTS CinemaDnaLocalizedResults (
                Id INTEGER NOT NULL CONSTRAINT PK_CinemaDnaLocalizedResults PRIMARY KEY AUTOINCREMENT,
                MovieId INTEGER NOT NULL,
                LanguageCode TEXT NOT NULL,
                Model TEXT NOT NULL,
                RawJson TEXT NOT NULL,
                GeneratedUtc TEXT NOT NULL,
                CONSTRAINT FK_CinemaDnaLocalizedResults_Movies_MovieId
                    FOREIGN KEY (MovieId) REFERENCES Movies (Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_CinemaDnaLocalizedResults_MovieId_LanguageCode
                ON CinemaDnaLocalizedResults (MovieId, LanguageCode);
            CREATE TABLE IF NOT EXISTS MovieRelationships (
                Id INTEGER NOT NULL CONSTRAINT PK_MovieRelationships PRIMARY KEY AUTOINCREMENT,
                SourceMovieId INTEGER NOT NULL,
                TargetMovieId INTEGER NOT NULL,
                RelationshipType TEXT NOT NULL,
                Source TEXT NOT NULL,
                Confidence REAL NOT NULL,
                Notes TEXT NULL,
                CreatedUtc TEXT NOT NULL,
                CONSTRAINT FK_MovieRelationships_SourceMovie FOREIGN KEY (SourceMovieId) REFERENCES Movies (Id) ON DELETE CASCADE,
                CONSTRAINT FK_MovieRelationships_TargetMovie FOREIGN KEY (TargetMovieId) REFERENCES Movies (Id) ON DELETE CASCADE,
                CONSTRAINT CK_MovieRelationships_NoSelfLink CHECK (SourceMovieId <> TargetMovieId)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MovieRelationships_Source_Target_Type ON MovieRelationships (SourceMovieId, TargetMovieId, RelationshipType);
            CREATE INDEX IF NOT EXISTS IX_MovieRelationships_TargetMovieId ON MovieRelationships (TargetMovieId);
            """);

        if (!await db.UserProfiles.AnyAsync())
        {
            db.UserProfiles.Add(new UserProfile { DisplayName = "Default", PreferredLanguage = "fa" });
            await db.SaveChangesAsync();
        }

        // EnsureCreated does not add tables to an existing database. These idempotent
        // statements upgrade databases created by earlier Movie Manager phases.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS RecommendationFeedback (
                Id INTEGER NOT NULL CONSTRAINT PK_RecommendationFeedback PRIMARY KEY AUTOINCREMENT,
                ProfileId INTEGER NOT NULL,
                CatalogType TEXT NOT NULL,
                CatalogItemId INTEGER NOT NULL,
                FeedbackType TEXT NOT NULL,
                CreatedUtc TEXT NOT NULL,
                UpdatedUtc TEXT NOT NULL,
                CONSTRAINT FK_RecommendationFeedback_UserProfiles_ProfileId
                    FOREIGN KEY (ProfileId) REFERENCES UserProfiles (Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_RecommendationFeedback_ProfileId_CatalogType_CatalogItemId
                ON RecommendationFeedback (ProfileId, CatalogType, CatalogItemId);
            """);

        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS ExternalRatingSnapshots (
                Id INTEGER NOT NULL CONSTRAINT PK_ExternalRatingSnapshots PRIMARY KEY AUTOINCREMENT,
                MovieId INTEGER NOT NULL,
                Provider TEXT NOT NULL,
                ScoreType TEXT NOT NULL,
                Score REAL NOT NULL,
                ScaleMaximum REAL NOT NULL,
                SourceUrl TEXT NULL,
                CapturedUtc TEXT NOT NULL,
                CONSTRAINT FK_ExternalRatingSnapshots_Movies_MovieId
                    FOREIGN KEY (MovieId) REFERENCES Movies (Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_ExternalRatingSnapshots_MovieId_Provider_CapturedUtc
                ON ExternalRatingSnapshots (MovieId, Provider, CapturedUtc);

            CREATE TABLE IF NOT EXISTS ProfileFavorites (
                Id INTEGER NOT NULL CONSTRAINT PK_ProfileFavorites PRIMARY KEY AUTOINCREMENT,
                ProfileId INTEGER NOT NULL,
                FavoriteType TEXT NOT NULL,
                Value TEXT NOT NULL,
                TargetId INTEGER NULL,
                CreatedUtc TEXT NOT NULL,
                CONSTRAINT FK_ProfileFavorites_UserProfiles_ProfileId
                    FOREIGN KEY (ProfileId) REFERENCES UserProfiles (Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ProfileFavorites_ProfileId_FavoriteType_Value
                ON ProfileFavorites (ProfileId, FavoriteType, Value);

            CREATE TABLE IF NOT EXISTS People (
                Id INTEGER NOT NULL CONSTRAINT PK_People PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL,
                NameLocalized TEXT NULL,
                Biography TEXT NULL,
                BiographyLocalized TEXT NULL,
                BirthDate TEXT NULL,
                DeathDate TEXT NULL,
                PlaceOfBirth TEXT NULL,
                PlaceOfDeath TEXT NULL,
                DeathCause TEXT NULL,
                DeathCauseLocalized TEXT NULL,
                Height TEXT NULL,
                ProfilePath TEXT NULL,
                ImdbId TEXT NULL,
                TmdbId INTEGER NULL,
                CreatedUtc TEXT NOT NULL,
                UpdatedUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_People_ImdbId ON People (ImdbId);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_People_TmdbId ON People (TmdbId);

            CREATE TABLE IF NOT EXISTS MovieCredits (
                Id INTEGER NOT NULL CONSTRAINT PK_MovieCredits PRIMARY KEY AUTOINCREMENT,
                MovieId INTEGER NOT NULL,
                PersonId INTEGER NOT NULL,
                CreditType TEXT NOT NULL,
                CharacterName TEXT NULL,
                Department TEXT NULL,
                Job TEXT NULL,
                SortOrder INTEGER NOT NULL,
                IsTopStar INTEGER NOT NULL DEFAULT 0,
                CreatedUtc TEXT NOT NULL,
                CONSTRAINT FK_MovieCredits_Movies_MovieId
                    FOREIGN KEY (MovieId) REFERENCES Movies (Id) ON DELETE CASCADE,
                CONSTRAINT FK_MovieCredits_People_PersonId
                    FOREIGN KEY (PersonId) REFERENCES People (Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_MovieCredits_MovieId_PersonId_CreditType_CharacterName
                ON MovieCredits (MovieId, PersonId, CreditType, CharacterName);

            CREATE TABLE IF NOT EXISTS PosterAssets (
                Id INTEGER NOT NULL CONSTRAINT PK_PosterAssets PRIMARY KEY AUTOINCREMENT,
                CatalogType TEXT NOT NULL,
                CatalogItemId INTEGER NOT NULL,
                AssetType TEXT NOT NULL,
                LocalPath TEXT NOT NULL,
                SourceUrl TEXT NULL,
                SourceProvider TEXT NULL,
                LanguageCode TEXT NULL,
                Width INTEGER NULL,
                Height INTEGER NULL,
                Sha256 TEXT NULL,
                DownloadedUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_PosterAssets_CatalogType_CatalogItemId_AssetType
                ON PosterAssets (CatalogType, CatalogItemId, AssetType);

            CREATE TABLE IF NOT EXISTS MetadataRecords (
                Id INTEGER NOT NULL CONSTRAINT PK_MetadataRecords PRIMARY KEY AUTOINCREMENT,
                CatalogType TEXT NOT NULL,
                CatalogItemId INTEGER NOT NULL,
                Provider TEXT NOT NULL,
                ProviderItemId TEXT NOT NULL,
                FieldName TEXT NOT NULL,
                FieldValue TEXT NULL,
                RetrievedUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_MetadataRecords_CatalogType_CatalogItemId_Provider
                ON MetadataRecords (CatalogType, CatalogItemId, Provider);

            CREATE TABLE IF NOT EXISTS MetadataFieldOverrides (
                Id INTEGER NOT NULL CONSTRAINT PK_MetadataFieldOverrides PRIMARY KEY AUTOINCREMENT,
                CatalogType TEXT NOT NULL,
                CatalogItemId INTEGER NOT NULL,
                FieldName TEXT NOT NULL,
                Value TEXT NOT NULL,
                SourceProvider TEXT NOT NULL,
                IsManual INTEGER NOT NULL,
                UpdatedUtc TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MetadataFieldOverrides_CatalogType_CatalogItemId_FieldName
                ON MetadataFieldOverrides (CatalogType, CatalogItemId, FieldName);

            CREATE TABLE IF NOT EXISTS MetadataChangeLogs (
                Id INTEGER NOT NULL CONSTRAINT PK_MetadataChangeLogs PRIMARY KEY AUTOINCREMENT,
                CatalogType TEXT NOT NULL,
                CatalogItemId INTEGER NOT NULL,
                FieldName TEXT NOT NULL,
                OldValue TEXT NULL,
                NewValue TEXT NULL,
                SourceProvider TEXT NOT NULL,
                ChangeType TEXT NOT NULL,
                ChangedUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_MetadataChangeLogs_CatalogType_CatalogItemId_ChangedUtc
                ON MetadataChangeLogs (CatalogType, CatalogItemId, ChangedUtc);

            CREATE TABLE IF NOT EXISTS SubtitleTracks (
                Id INTEGER NOT NULL CONSTRAINT PK_SubtitleTracks PRIMARY KEY AUTOINCREMENT,
                MovieFileId INTEGER NOT NULL,
                LanguageCode TEXT NOT NULL,
                Label TEXT NULL,
                FilePath TEXT NOT NULL,
                IsDefault INTEGER NOT NULL,
                IsForced INTEGER NOT NULL,
                CONSTRAINT FK_SubtitleTracks_MovieFiles_MovieFileId
                    FOREIGN KEY (MovieFileId) REFERENCES MovieFiles (Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_SubtitleTracks_MovieFileId ON SubtitleTracks (MovieFileId);

            CREATE TABLE IF NOT EXISTS AudioTracks (
                Id INTEGER NOT NULL CONSTRAINT PK_AudioTracks PRIMARY KEY AUTOINCREMENT,
                MovieFileId INTEGER NOT NULL,
                LanguageCode TEXT NOT NULL,
                Label TEXT NULL,
                Codec TEXT NULL,
                IsDubbed INTEGER NOT NULL,
                IsDefault INTEGER NOT NULL,
                CONSTRAINT FK_AudioTracks_MovieFiles_MovieFileId
                    FOREIGN KEY (MovieFileId) REFERENCES MovieFiles (Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_AudioTracks_MovieFileId ON AudioTracks (MovieFileId);

            CREATE TABLE IF NOT EXISTS TvSeries (
                Id INTEGER NOT NULL CONSTRAINT PK_TvSeries PRIMARY KEY AUTOINCREMENT,
                TitleOriginal TEXT NOT NULL,
                TitleLocalized TEXT NULL,
                OverviewOriginal TEXT NULL,
                OverviewLocalized TEXT NULL,
                ReleaseYear INTEGER NULL,
                OriginalLanguage TEXT NULL,
                CountryCodes TEXT NULL,
                GenresJson TEXT NULL,
                AgeRating TEXT NULL,
                PosterPath TEXT NULL,
                BackdropPath TEXT NULL,
                CreatedUtc TEXT NOT NULL,
                UpdatedUtc TEXT NOT NULL,
                TmdbId INTEGER NULL,
                ImdbId TEXT NULL,
                WatchStatus TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_TvSeries_TmdbId ON TvSeries (TmdbId);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_TvSeries_ImdbId ON TvSeries (ImdbId);

            CREATE TABLE IF NOT EXISTS Seasons (
                Id INTEGER NOT NULL CONSTRAINT PK_Seasons PRIMARY KEY AUTOINCREMENT,
                TvSeriesId INTEGER NOT NULL,
                SeasonNumber INTEGER NOT NULL,
                Name TEXT NULL,
                CONSTRAINT FK_Seasons_TvSeries_TvSeriesId
                    FOREIGN KEY (TvSeriesId) REFERENCES TvSeries (Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Seasons_TvSeriesId_SeasonNumber
                ON Seasons (TvSeriesId, SeasonNumber);

            CREATE TABLE IF NOT EXISTS Episodes (
                Id INTEGER NOT NULL CONSTRAINT PK_Episodes PRIMARY KEY AUTOINCREMENT,
                SeasonId INTEGER NOT NULL,
                EpisodeNumber INTEGER NOT NULL,
                Name TEXT NULL,
                Overview TEXT NULL,
                RuntimeMinutes INTEGER NULL,
                AirDate TEXT NULL,
                IsWatched INTEGER NOT NULL,
                WatchedAtUtc TEXT NULL,
                CONSTRAINT FK_Episodes_Seasons_SeasonId
                    FOREIGN KEY (SeasonId) REFERENCES Seasons (Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Episodes_SeasonId_EpisodeNumber
                ON Episodes (SeasonId, EpisodeNumber);

            CREATE TABLE IF NOT EXISTS EpisodeFiles (
                Id INTEGER NOT NULL CONSTRAINT PK_EpisodeFiles PRIMARY KEY AUTOINCREMENT,
                EpisodeId INTEGER NOT NULL,
                FilePath TEXT NOT NULL,
                SizeBytes INTEGER NULL,
                Container TEXT NULL,
                Resolution TEXT NULL,
                VideoCodec TEXT NULL,
                AudioCodec TEXT NULL,
                DurationMinutes INTEGER NULL,
                DynamicRange TEXT NULL,
                VersionLabel TEXT NOT NULL DEFAULT 'Original',
                IsPreferred INTEGER NOT NULL DEFAULT 0,
                ImportedUtc TEXT NOT NULL,
                CONSTRAINT FK_EpisodeFiles_Episodes_EpisodeId
                    FOREIGN KEY (EpisodeId) REFERENCES Episodes (Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_EpisodeFiles_FilePath ON EpisodeFiles (FilePath);
            CREATE INDEX IF NOT EXISTS IX_EpisodeFiles_EpisodeId ON EpisodeFiles (EpisodeId);

            CREATE TABLE IF NOT EXISTS EpisodeSubtitleTracks (
                Id INTEGER NOT NULL CONSTRAINT PK_EpisodeSubtitleTracks PRIMARY KEY AUTOINCREMENT,
                EpisodeFileId INTEGER NOT NULL,
                LanguageCode TEXT NOT NULL,
                Label TEXT NULL,
                Codec TEXT NULL,
                FilePath TEXT NULL,
                StreamIndex INTEGER NULL,
                IsDefault INTEGER NOT NULL,
                IsForced INTEGER NOT NULL,
                IsExternal INTEGER NOT NULL,
                CONSTRAINT FK_EpisodeSubtitleTracks_EpisodeFiles_EpisodeFileId
                    FOREIGN KEY (EpisodeFileId) REFERENCES EpisodeFiles (Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_EpisodeSubtitleTracks_EpisodeFileId
                ON EpisodeSubtitleTracks (EpisodeFileId);

            CREATE TABLE IF NOT EXISTS EpisodeAudioTracks (
                Id INTEGER NOT NULL CONSTRAINT PK_EpisodeAudioTracks PRIMARY KEY AUTOINCREMENT,
                EpisodeFileId INTEGER NOT NULL,
                LanguageCode TEXT NOT NULL,
                Label TEXT NULL,
                Codec TEXT NULL,
                StreamIndex INTEGER NULL,
                IsDubbed INTEGER NOT NULL,
                IsDefault INTEGER NOT NULL,
                CONSTRAINT FK_EpisodeAudioTracks_EpisodeFiles_EpisodeFileId
                    FOREIGN KEY (EpisodeFileId) REFERENCES EpisodeFiles (Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_EpisodeAudioTracks_EpisodeFileId
                ON EpisodeAudioTracks (EpisodeFileId);

            CREATE TABLE IF NOT EXISTS LibraryRoots (
                Id INTEGER NOT NULL CONSTRAINT PK_LibraryRoots PRIMARY KEY AUTOINCREMENT,
                Path TEXT NOT NULL,
                DisplayName TEXT NOT NULL,
                IsEnabled INTEGER NOT NULL,
                AddedUtc TEXT NOT NULL,
                LastScannedUtc TEXT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_LibraryRoots_Path ON LibraryRoots (Path);

            CREATE TABLE IF NOT EXISTS LibraryScanRuns (
                Id INTEGER NOT NULL CONSTRAINT PK_LibraryScanRuns PRIMARY KEY AUTOINCREMENT,
                LibraryRootId INTEGER NULL,
                RootPath TEXT NOT NULL,
                StartedUtc TEXT NOT NULL,
                CompletedUtc TEXT NULL,
                FilesFound INTEGER NOT NULL,
                NewFiles INTEGER NOT NULL,
                MissingFiles INTEGER NOT NULL,
                DuplicateGroups INTEGER NOT NULL,
                Status TEXT NOT NULL,
                ErrorMessage TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_LibraryScanRuns_StartedUtc ON LibraryScanRuns (StartedUtc);

            CREATE TABLE IF NOT EXISTS LibraryScanItems (
                Id INTEGER NOT NULL CONSTRAINT PK_LibraryScanItems PRIMARY KEY AUTOINCREMENT,
                ScanRunId INTEGER NOT NULL,
                FilePath TEXT NOT NULL,
                Status TEXT NOT NULL,
                Sha256 TEXT NULL,
                SizeBytes INTEGER NULL,
                DetectedUtc TEXT NOT NULL,
                CONSTRAINT FK_LibraryScanItems_LibraryScanRuns_ScanRunId
                    FOREIGN KEY (ScanRunId) REFERENCES LibraryScanRuns (Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_LibraryScanItems_ScanRunId_Status
                ON LibraryScanItems (ScanRunId, Status);
            """);

        // Profile-scoped watch state and append-only history (safe for existing databases).
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS AppMigrations (
                Key TEXT NOT NULL PRIMARY KEY
            );
            CREATE TABLE IF NOT EXISTS ProfileCatalogWatchStates (
                Id INTEGER NOT NULL CONSTRAINT PK_ProfileCatalogWatchStates PRIMARY KEY AUTOINCREMENT,
                ProfileId INTEGER NOT NULL,
                CatalogType TEXT NOT NULL,
                CatalogItemId INTEGER NOT NULL,
                MediaFileId INTEGER NOT NULL DEFAULT 0,
                Status TEXT NOT NULL DEFAULT 'PlanToWatch',
                IsWatched INTEGER NOT NULL,
                PositionSeconds REAL NOT NULL,
                DurationSeconds REAL NOT NULL,
                TotalWatchedSeconds REAL NOT NULL DEFAULT 0,
                LastPlayedUtc TEXT NOT NULL,
                WatchedAtUtc TEXT NULL,
                CONSTRAINT FK_ProfileCatalogWatchStates_UserProfiles_ProfileId
                    FOREIGN KEY (ProfileId) REFERENCES UserProfiles (Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_ProfileCatalogWatchStates_ProfileId_CatalogType_CatalogItemId
                ON ProfileCatalogWatchStates (ProfileId, CatalogType, CatalogItemId);

            CREATE TABLE IF NOT EXISTS ProfileWatchHistory (
                Id INTEGER NOT NULL CONSTRAINT PK_ProfileWatchHistory PRIMARY KEY AUTOINCREMENT,
                ProfileId INTEGER NOT NULL,
                CatalogType TEXT NOT NULL,
                CatalogItemId INTEGER NOT NULL,
                WatchedAtUtc TEXT NOT NULL,
                DurationSeconds REAL NULL,
                CONSTRAINT FK_ProfileWatchHistory_UserProfiles_ProfileId
                    FOREIGN KEY (ProfileId) REFERENCES UserProfiles (Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_ProfileWatchHistory_ProfileId_WatchedAtUtc
                ON ProfileWatchHistory (ProfileId, WatchedAtUtc);

            INSERT OR IGNORE INTO ProfileCatalogWatchStates
                (ProfileId, CatalogType, CatalogItemId, MediaFileId, Status, IsWatched,
                 PositionSeconds, DurationSeconds, TotalWatchedSeconds, LastPlayedUtc, WatchedAtUtc)
            SELECT wh.ProfileId, 'Movie', wh.MovieId, 0, 'Watched', 1, 0, 0, 0,
                   MAX(wh.WatchedAtUtc), MAX(wh.WatchedAtUtc)
            FROM WatchHistory wh
            WHERE NOT EXISTS (SELECT 1 FROM AppMigrations WHERE Key = 'Phase50LegacyMovieWatchHistory')
            GROUP BY wh.ProfileId, wh.MovieId;

            INSERT INTO ProfileWatchHistory
                (ProfileId, CatalogType, CatalogItemId, WatchedAtUtc, DurationSeconds)
            SELECT wh.ProfileId, 'Movie', wh.MovieId, wh.WatchedAtUtc, NULL
            FROM WatchHistory wh
            WHERE NOT EXISTS (SELECT 1 FROM AppMigrations WHERE Key = 'Phase50LegacyMovieWatchHistory')
              AND NOT EXISTS (
                SELECT 1 FROM ProfileWatchHistory pwh
                WHERE pwh.ProfileId = wh.ProfileId
                  AND pwh.CatalogType = 'Movie'
                  AND pwh.CatalogItemId = wh.MovieId
                  AND pwh.WatchedAtUtc = wh.WatchedAtUtc
            );

            INSERT OR IGNORE INTO AppMigrations (Key) VALUES ('Phase50LegacyMovieWatchHistory');

            INSERT OR IGNORE INTO ProfileCatalogWatchStates
                (ProfileId, CatalogType, CatalogItemId, MediaFileId, Status, IsWatched,
                 PositionSeconds, DurationSeconds, TotalWatchedSeconds, LastPlayedUtc, WatchedAtUtc)
            SELECT (SELECT MIN(Id) FROM UserProfiles), 'Episode', e.Id, 0, 'Watched', 1, 0, 0, 0,
                   COALESCE(e.WatchedAtUtc, CURRENT_TIMESTAMP), e.WatchedAtUtc
            FROM Episodes e
            WHERE e.IsWatched = 1
              AND NOT EXISTS (SELECT 1 FROM AppMigrations WHERE Key = 'Phase50LegacyEpisodeWatchState')
              AND NOT EXISTS (
                SELECT 1 FROM ProfileCatalogWatchStates p
                WHERE p.ProfileId = (SELECT MIN(Id) FROM UserProfiles)
                  AND p.CatalogType = 'Episode' AND p.CatalogItemId = e.Id
              );

            INSERT OR IGNORE INTO ProfileCatalogWatchStates
                (ProfileId, CatalogType, CatalogItemId, MediaFileId, Status, IsWatched,
                 PositionSeconds, DurationSeconds, TotalWatchedSeconds, LastPlayedUtc, WatchedAtUtc)
            SELECT (SELECT MIN(Id) FROM UserProfiles), 'Movie', m.Id, 0, COALESCE((SELECT d.Code FROM MovieWatchStatusDefinitions d JOIN MovieWatchStatusLinks l ON l.MovieWatchStatusDefinitionId=d.Id WHERE l.MovieId=m.Id LIMIT 1), 'PlanToWatch'),
                   CASE WHEN COALESCE((SELECT d.Code FROM MovieWatchStatusDefinitions d JOIN MovieWatchStatusLinks l ON l.MovieWatchStatusDefinitionId=d.Id WHERE l.MovieId=m.Id LIMIT 1), 'PlanToWatch') = 'Watched' THEN 1 ELSE 0 END,
                   0, 0, 0, CURRENT_TIMESTAMP, NULL
            FROM Movies m
            WHERE COALESCE((SELECT d.Code FROM MovieWatchStatusDefinitions d JOIN MovieWatchStatusLinks l ON l.MovieWatchStatusDefinitionId=d.Id WHERE l.MovieId=m.Id LIMIT 1), 'PlanToWatch') = 'Watched'
              AND NOT EXISTS (SELECT 1 FROM AppMigrations WHERE Key = 'Phase50LegacyEpisodeWatchState')
              AND NOT EXISTS (
                SELECT 1 FROM ProfileCatalogWatchStates p
                WHERE p.ProfileId = (SELECT MIN(Id) FROM UserProfiles)
                  AND p.CatalogType = 'Movie' AND p.CatalogItemId = m.Id
              );

            INSERT INTO ProfileWatchHistory
                (ProfileId, CatalogType, CatalogItemId, WatchedAtUtc, DurationSeconds)
            SELECT (SELECT MIN(Id) FROM UserProfiles), 'Episode', e.Id,
                   COALESCE(e.WatchedAtUtc, CURRENT_TIMESTAMP), NULL
            FROM Episodes e
            WHERE e.IsWatched = 1
              AND NOT EXISTS (SELECT 1 FROM AppMigrations WHERE Key = 'Phase50LegacyEpisodeWatchState')
              AND NOT EXISTS (
                SELECT 1 FROM ProfileWatchHistory h
                WHERE h.ProfileId = (SELECT MIN(Id) FROM UserProfiles)
                  AND h.CatalogType = 'Episode' AND h.CatalogItemId = e.Id
              );

            INSERT OR IGNORE INTO ProfileCatalogWatchStates
                (ProfileId, CatalogType, CatalogItemId, MediaFileId, Status, IsWatched, PositionSeconds,
                 DurationSeconds, TotalWatchedSeconds, LastPlayedUtc, WatchedAtUtc)
            SELECT (SELECT MIN(Id) FROM UserProfiles), 'Movie', m.Id, 0, COALESCE((SELECT d.Code FROM MovieWatchStatusDefinitions d JOIN MovieWatchStatusLinks l ON l.MovieWatchStatusDefinitionId=d.Id WHERE l.MovieId=m.Id LIMIT 1), 'PlanToWatch'),
                   CASE WHEN COALESCE((SELECT d.Code FROM MovieWatchStatusDefinitions d JOIN MovieWatchStatusLinks l ON l.MovieWatchStatusDefinitionId=d.Id WHERE l.MovieId=m.Id LIMIT 1), 'PlanToWatch') = 'Watched' THEN 1 ELSE 0 END,
                   0, 0, 0, CURRENT_TIMESTAMP, NULL
            FROM Movies m
            WHERE COALESCE((SELECT d.Code FROM MovieWatchStatusDefinitions d JOIN MovieWatchStatusLinks l ON l.MovieWatchStatusDefinitionId=d.Id WHERE l.MovieId=m.Id LIMIT 1), 'PlanToWatch') <> 'PlanToWatch'
              AND NOT EXISTS (SELECT 1 FROM AppMigrations WHERE Key = 'Phase50LegacyEpisodeWatchState')
              AND NOT EXISTS (
                SELECT 1 FROM ProfileCatalogWatchStates p
                WHERE p.ProfileId = (SELECT MIN(Id) FROM UserProfiles)
                  AND p.CatalogType = 'Movie' AND p.CatalogItemId = m.Id
              );

            INSERT OR IGNORE INTO ProfileCatalogWatchStates
                (ProfileId, CatalogType, CatalogItemId, MediaFileId, Status, IsWatched, PositionSeconds,
                 DurationSeconds, TotalWatchedSeconds, LastPlayedUtc, WatchedAtUtc)
            SELECT (SELECT MIN(Id) FROM UserProfiles), 'Series', t.Id, 0, COALESCE((SELECT d.Code FROM MovieWatchStatusDefinitions d JOIN SeriesWatchStatusLinks l ON l.MovieWatchStatusDefinitionId=d.Id WHERE l.TvSeriesId=t.Id LIMIT 1), 'PlanToWatch'),
                   CASE WHEN COALESCE((SELECT d.Code FROM MovieWatchStatusDefinitions d JOIN SeriesWatchStatusLinks l ON l.MovieWatchStatusDefinitionId=d.Id WHERE l.TvSeriesId=t.Id LIMIT 1), 'PlanToWatch') = 'Completed' THEN 1 ELSE 0 END,
                   0, 0, 0, CURRENT_TIMESTAMP, NULL
            FROM TvSeries t
            WHERE COALESCE((SELECT d.Code FROM MovieWatchStatusDefinitions d JOIN SeriesWatchStatusLinks l ON l.MovieWatchStatusDefinitionId=d.Id WHERE l.TvSeriesId=t.Id LIMIT 1), 'PlanToWatch') <> 'PlanToWatch'
              AND NOT EXISTS (SELECT 1 FROM AppMigrations WHERE Key = 'Phase50LegacyEpisodeWatchState')
              AND NOT EXISTS (
                SELECT 1 FROM ProfileCatalogWatchStates p
                WHERE p.ProfileId = (SELECT MIN(Id) FROM UserProfiles)
                  AND p.CatalogType = 'Series' AND p.CatalogItemId = t.Id
              );

            INSERT OR IGNORE INTO AppMigrations (Key) VALUES ('Phase50LegacyEpisodeWatchState');
            """);

        await EnsureSqliteColumnAsync(db, "ProfileCatalogWatchStates", "MediaFileId", "INTEGER NOT NULL DEFAULT 0");
        await EnsureSqliteColumnAsync(db, "ProfileCatalogWatchStates", "Status", "TEXT NOT NULL DEFAULT 'PlanToWatch'");
        await EnsureSqliteColumnAsync(db, "ProfileCatalogWatchStates", "Priority", "INTEGER NOT NULL DEFAULT 0");
        await EnsureSqliteColumnAsync(db, "ProfileCatalogWatchStates", "TotalWatchedSeconds", "REAL NOT NULL DEFAULT 0");

        // Add columns to EpisodeFiles created by earlier phases.
        await EnsureSqliteColumnAsync(db, "Episodes", "IntroStartSeconds", "REAL NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "IntroEndSeconds", "REAL NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "RecapStartSeconds", "REAL NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "RecapEndSeconds", "REAL NULL");

        // TVmaze schedule metadata is additive: existing TMDB bilingual metadata and artwork remain authoritative.
        await EnsureSqliteColumnAsync(db, "TvSeries", "TvmazeId", "INTEGER NULL");
        await EnsureSqliteColumnAsync(db, "TvSeries", "TvmazeUrl", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "TvSeries", "TvmazeNetworkName", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "TvSeries", "TvmazeWebChannelName", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "TvSeries", "TvmazeCountryCode", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "TvSeries", "TvmazeTimeZone", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "TvSeries", "TvmazeScheduleUpdatedUtc", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "TvmazeEpisodeId", "INTEGER NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "TvmazeEpisodeUrl", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "AirTime", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "AirStampUtc", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "AirTimeZone", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "AiringCountryCode", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "AiringNetworkName", "TEXT NULL");
        await EnsureSqliteColumnAsync(db, "Episodes", "AiringWebChannelName", "TEXT NULL");
        await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_TvSeries_TvmazeId ON TvSeries (TvmazeId);");
        await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS IX_Episodes_TvmazeEpisodeId ON Episodes (TvmazeEpisodeId);");
        await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_Episodes_AirStampUtc ON Episodes (AirStampUtc);");
        await EnsureSqliteColumnAsync(db, "EpisodeFiles", "VersionLabel",
            "TEXT NOT NULL DEFAULT 'Original'");
        await EnsureSqliteColumnAsync(db, "EpisodeFiles", "IsPreferred",
            "INTEGER NOT NULL DEFAULT 0");
        await EnsureSqliteColumnAsync(db, "MovieCollections", "FilterType",
            "TEXT NOT NULL DEFAULT 'Manual'");
        await EnsureSqliteColumnAsync(db, "MovieCollections", "FilterValue", "TEXT NULL");
        await db.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS IX_MovieCollections_OwnerProfileId_Name ON MovieCollections (OwnerProfileId, Name);");

        // Versioned migrations are applied after the legacy, idempotent schema bridge.
        // EnsureCreated is retained only for first-run database creation; future schema
        // changes must be added to DatabaseMigrationRunner instead of ad-hoc startup DDL.
        await DatabaseMigrationRunner.ApplyPendingAsync(db, DatabasePath, isFreshDatabase: isFreshDatabase);
    }

    private static async Task EnsureSqliteColumnAsync(
        MovieManagerDbContext db, string table, string column, string definition)
    {
        var connection = db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info([{table}]);";
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();
        await using var reader = await command.ExecuteReaderAsync();
        var exists = false;
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                exists = true;
                break;
            }
        }
        await reader.CloseAsync();
        if (exists) return;

        await using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE [{table}] ADD COLUMN [{column}] {definition};";
        await alter.ExecuteNonQueryAsync();
    }
}

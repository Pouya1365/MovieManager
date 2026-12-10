using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.Services;

namespace MovieManager.Modules.Media.Views;

public partial class MultiDriveIntelligenceWindow : Window
{
    private readonly ObservableCollection<VolumeRow> _volumes = [];
    private readonly ObservableCollection<LibraryRootRow> _roots = [];
    private readonly ObservableCollection<RelocationRow> _relocations = [];
    private readonly VolumeIdentityRegistry _identityRegistry = new();

    public MultiDriveIntelligenceWindow()
    {
        InitializeComponent();
        VolumesGrid.ItemsSource = _volumes;
        RootsGrid.ItemsSource = _roots;
        RelocationsGrid.ItemsSource = _relocations;
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Inspecting volumes, stable volume identities and registered library roots…");
            _volumes.Clear();
            _roots.Clear();
            _relocations.Clear();

            var mounted = new List<VolumeRow>();
            foreach (var drive in DriveInfo.GetDrives().OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var ready = drive.IsReady;
                    var total = ready ? drive.TotalSize : 0L;
                    var free = ready ? drive.AvailableFreeSpace : 0L;
                    var row = new VolumeRow
                    {
                        Name = drive.Name,
                        Label = ready ? SafeLabel(drive) : "(not ready)",
                        DriveType = drive.DriveType.ToString(),
                        Format = ready ? drive.DriveFormat : "—",
                        TotalBytes = total,
                        FreeBytes = free,
                        VolumeIdentity = ready ? VolumeIdentityRegistry.GetVolumeGuid(drive.Name) ?? "Unavailable" : "Unavailable",
                        Status = ready ? "Ready" : "Not ready"
                    };
                    mounted.Add(row);
                    _volumes.Add(row);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
                {
                    _volumes.Add(new VolumeRow { Name = drive.Name, DriveType = drive.DriveType.ToString(), Status = "Unavailable: " + ex.Message });
                }
            }

            await using var db = DatabaseBootstrapper.CreateContext();
            var identityMap = _identityRegistry.Load();
            var roots = await db.LibraryRoots.AsNoTracking().OrderBy(x => x.Path)
                .Select(x => new { x.Id, x.Path, x.DisplayName, x.IsEnabled, x.LastScannedUtc }).ToListAsync();
            var moviePaths = await db.MovieFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync();
            var episodePaths = await db.EpisodeFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync();
            var mountedByIdentity = mounted.Where(x => x.VolumeIdentity != "Unavailable")
                .GroupBy(x => x.VolumeIdentity, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var root in roots)
            {
                var normalized = Normalize(root.Path);
                var exists = Directory.Exists(root.Path);
                var volumeName = GetVolumeName(root.Path);
                var identity = exists ? VolumeIdentityRegistry.GetVolumeGuid(root.Path) : null;
                if (exists && !string.IsNullOrWhiteSpace(identity)) identityMap[root.Id] = identity;

                var movieCount = moviePaths.Count(p => IsWithin(Normalize(p), normalized));
                var episodeCount = episodePaths.Count(p => IsWithin(Normalize(p), normalized));
                var missing = moviePaths.Concat(episodePaths)
                    .Where(p => IsWithin(Normalize(p), normalized))
                    .Count(p => !File.Exists(p));
                var status = !root.IsEnabled ? "Disabled" : exists ? "Online" : "Offline / disconnected";
                _roots.Add(new LibraryRootRow
                {
                    Id = root.Id,
                    DisplayName = string.IsNullOrWhiteSpace(root.DisplayName) ? root.Path : root.DisplayName,
                    Path = root.Path,
                    VolumeName = volumeName,
                    MovieCount = movieCount,
                    EpisodeCount = episodeCount,
                    MissingCount = missing,
                    Status = status,
                    LastScanned = root.LastScannedUtc?.ToLocalTime().ToString("g") ?? "Never"
                });

                if (!exists && root.IsEnabled && identityMap.TryGetValue(root.Id, out var previousIdentity) &&
                    mountedByIdentity.TryGetValue(previousIdentity, out var replacementVolume))
                {
                    var oldDriveRoot = Path.GetPathRoot(normalized);
                    if (!string.IsNullOrWhiteSpace(oldDriveRoot))
                    {
                        var relative = normalized.Length > oldDriveRoot.Length
                            ? normalized[oldDriveRoot.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            : string.Empty;
                        var candidate = string.IsNullOrEmpty(relative)
                            ? replacementVolume.Name
                            : Path.Combine(replacementVolume.Name, relative);
                        if (Directory.Exists(candidate))
                        {
                            _relocations.Add(new RelocationRow
                            {
                                LibraryRootId = root.Id,
                                DisplayName = string.IsNullOrWhiteSpace(root.DisplayName) ? root.Path : root.DisplayName,
                                OldPath = root.Path,
                                CandidatePath = candidate,
                                VolumeIdentity = previousIdentity,
                                MediaCount = movieCount + episodeCount
                            });
                        }
                    }
                }
            }

            _identityRegistry.Save(identityMap);
            VolumeCountText.Text = _volumes.Count.ToString("N0");
            RootCountText.Text = _roots.Count.ToString("N0");
            UnavailableText.Text = _roots.Count(x => x.Status.Contains("Offline", StringComparison.OrdinalIgnoreCase)).ToString("N0");
            IndexedText.Text = (_roots.Sum(x => x.MovieCount) + _roots.Sum(x => x.EpisodeCount)).ToString("N0");
            StatusText.Text = $"Updated {DateTime.Now:g}. Stable volume GUIDs are stored locally. " +
                $"Relocation candidates: {_relocations.Count}. Candidates require manual approval; no files are moved, copied or deleted.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Multi-drive inventory failed: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Multi-Drive Intelligence", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }

    private async void ApplyRelocation_Click(object sender, RoutedEventArgs e)
    {
        if (RelocationsGrid.SelectedItem is not RelocationRow selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a relocation candidate first.", "Drive relocation", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Update the library root and all indexed media/subtitle paths?\n\nFrom: {selected.OldPath}\nTo: {selected.CandidatePath}\n\nThis updates database paths only. It does not move or modify files.",
            "Confirm drive relocation", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            IsEnabled = false;
            await using var db = DatabaseBootstrapper.CreateContext();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var root = await db.LibraryRoots.FirstOrDefaultAsync(x => x.Id == selected.LibraryRootId)
                       ?? throw new InvalidOperationException("The selected library root no longer exists.");
            var oldPrefix = Normalize(root.Path);
            var newPrefix = Normalize(selected.CandidatePath);
            if (!Directory.Exists(newPrefix)) throw new DirectoryNotFoundException("The detected destination is no longer available.");

            var movieFiles = (await db.MovieFiles.ToListAsync()).Where(x => IsWithin(Normalize(x.FilePath), oldPrefix)).ToList();
            foreach (var file in movieFiles) file.FilePath = ReplacePrefix(file.FilePath, oldPrefix, newPrefix);
            var episodeFiles = (await db.EpisodeFiles.ToListAsync()).Where(x => IsWithin(Normalize(x.FilePath), oldPrefix)).ToList();
            foreach (var file in episodeFiles) file.FilePath = ReplacePrefix(file.FilePath, oldPrefix, newPrefix);
            var movieSubtitles = (await db.SubtitleTracks.ToListAsync()).Where(x => IsWithin(Normalize(x.FilePath), oldPrefix)).ToList();
            foreach (var subtitle in movieSubtitles) subtitle.FilePath = ReplacePrefix(subtitle.FilePath, oldPrefix, newPrefix);
            var episodeSubtitles = (await db.EpisodeSubtitleTracks.ToListAsync())
                .Where(x => !string.IsNullOrWhiteSpace(x.FilePath) && IsWithin(Normalize(x.FilePath), oldPrefix)).ToList();
            foreach (var subtitle in episodeSubtitles) subtitle.FilePath = ReplacePrefix(subtitle.FilePath!, oldPrefix, newPrefix);
            root.Path = newPrefix;
            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            var identities = _identityRegistry.Load();
            identities[root.Id] = selected.VolumeIdentity;
            _identityRegistry.Save(identities);
            MovieManager.Localization.LocalizedMessageBox.Show($"Library root updated.\nMovie files: {movieFiles.Count}\nEpisode files: {episodeFiles.Count}\nSubtitle paths: {movieSubtitles.Count + episodeSubtitles.Count}",
                "Drive relocation complete", MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(MovieManager.Localization.LocalizationService.Current.TranslateText("The relocation could not be applied. Database changes were rolled back where possible.\n\n") + ex.Message,
                "Drive relocation failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }

    private static string ReplacePrefix(string path, string oldPrefix, string newPrefix)
    {
        var normalized = Normalize(path);
        if (string.Equals(normalized, oldPrefix, StringComparison.OrdinalIgnoreCase)) return newPrefix;
        return newPrefix + normalized[oldPrefix.Length..];
    }

    private static string SafeLabel(DriveInfo drive)
    {
        try { return drive.VolumeLabel; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return "(label unavailable)"; }
    }

    private static string GetVolumeName(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(root)) return "Network / unknown";
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.Name : root + " (offline)";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return "Network / unavailable";
        }
    }

    private static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return path.Trim(); }
    }

    private static bool IsWithin(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class VolumeRow
    {
        public string Name { get; init; } = "";
        public string Label { get; init; } = "";
        public string DriveType { get; init; } = "";
        public string Format { get; init; } = "";
        public long TotalBytes { get; init; }
        public long FreeBytes { get; init; }
        public string VolumeIdentity { get; init; } = "";
        public string Status { get; init; } = "";
        public string TotalDisplay => FormatBytes(TotalBytes);
        public string FreeDisplay => FormatBytes(FreeBytes);
        public string FreePercentDisplay => TotalBytes > 0 ? $"{FreeBytes * 100d / TotalBytes:0.0}%" : "—";
    }

    private sealed class LibraryRootRow
    {
        public int Id { get; init; }
        public string DisplayName { get; init; } = "";
        public string Path { get; init; } = "";
        public string VolumeName { get; init; } = "";
        public int MovieCount { get; init; }
        public int EpisodeCount { get; init; }
        public int MissingCount { get; init; }
        public string Status { get; init; } = "";
        public string LastScanned { get; init; } = "";
    }

    private sealed class RelocationRow
    {
        public int LibraryRootId { get; init; }
        public string DisplayName { get; init; } = "";
        public string OldPath { get; init; } = "";
        public string CandidatePath { get; init; } = "";
        public string VolumeIdentity { get; init; } = "";
        public int MediaCount { get; init; }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "—";
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.##} {units[unit]}";
    }
}

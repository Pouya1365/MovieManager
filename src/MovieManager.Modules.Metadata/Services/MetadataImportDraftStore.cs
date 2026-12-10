using System.IO;
using System.Text.Json;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>
/// Keeps metadata import drafts outside the catalog database. Existing drafts created by
/// MetadataImportPreviewWindow (SessionId.json) use this exact directory and JSON format.
/// </summary>
public static class MetadataImportDraftStore
{
    private static readonly SemaphoreSlim SaveGate = new(1, 1);

    public static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MovieManager", "MetadataImportDrafts");

    public static string GetPath(Guid sessionId) => Path.Combine(DirectoryPath, $"{sessionId:N}.json");

    public static async Task SaveAsync(MetadataImportPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        Directory.CreateDirectory(DirectoryPath);
        var destination = GetPath(preview.SessionId);
        var temporary = destination + ".tmp";
        await SaveGate.WaitAsync();
        try
        {
            var json = JsonSerializer.Serialize(preview, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(temporary, json);
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            SaveGate.Release();
        }
    }

    public static IReadOnlyList<MetadataImportDraftInfo> List()
    {
        if (!Directory.Exists(DirectoryPath)) return [];
        var result = new List<MetadataImportDraftInfo>();
        foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.json", SearchOption.TopDirectoryOnly))
        {
            var modified = File.GetLastWriteTime(path);
            try
            {
                using var stream = File.OpenRead(path);
                using var doc = JsonDocument.Parse(stream);
                var root = doc.RootElement;
                var title = GetString(root, "Query") ?? "—";
                var titleField = root.TryGetProperty("Fields", out var fields) && fields.ValueKind == JsonValueKind.Array
                    ? fields.EnumerateArray().FirstOrDefault(x => GetString(x, "FieldKey") == "TitleEnglish")
                    : default;
                var selectedTitle = titleField.ValueKind == JsonValueKind.Object ? GetString(titleField, "SelectedValue") : null;
                var imdb = GetString(root, "ImdbId") ?? "—";
                var tmdb = root.TryGetProperty("TmdbId", out var id) && id.ValueKind == JsonValueKind.Number
                    ? id.ToString() : "—";
                var expired = root.TryGetProperty("ExpiresUtc", out var expires)
                    && expires.ValueKind == JsonValueKind.String
                    && expires.TryGetDateTime(out var expiration) && expiration <= DateTime.UtcNow;
                result.Add(new MetadataImportDraftInfo(path, selectedTitle ?? title, imdb, tmdb, modified, expired, true));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                result.Add(new MetadataImportDraftInfo(path, Path.GetFileName(path), "—", "—", modified, false, false));
            }
        }
        return result.OrderByDescending(x => x.SavedAt).ToArray();
    }

    public static async Task<MetadataImportPreview> LoadAsync(MetadataImportDraftInfo info)
    {
        if (!info.IsReadable) throw new InvalidDataException("این فایل پیش‌نویس قابل خواندن نیست.");
        if (!Path.GetFullPath(info.FilePath).StartsWith(Path.GetFullPath(DirectoryPath) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("مسیر پیش‌نویس خارج از پوشه برنامه است.");
        var json = await File.ReadAllTextAsync(info.FilePath);
        var draft = JsonSerializer.Deserialize<MetadataImportPreview>(json)
            ?? throw new InvalidDataException("پیش‌نویس خالی یا نامعتبر است.");
        if (draft.SessionId == Guid.Empty || !string.Equals(Path.GetFileNameWithoutExtension(info.FilePath),
                draft.SessionId.ToString("N"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("شناسه فایل با شناسه پیش‌نویس هم‌خوانی ندارد.");
        if (draft.TmdbId is not > 0 || draft.Fields.Count == 0)
            throw new InvalidDataException("اطلاعات ضروری این پیش‌نویس ناقص است.");
        return draft;
    }

    public static void Delete(Guid sessionId)
    {
        var path = GetPath(sessionId);
        if (File.Exists(path)) File.Delete(path);
    }

    public static void Delete(MetadataImportDraftInfo info)
    {
        if (!Path.GetFullPath(info.FilePath).StartsWith(Path.GetFullPath(DirectoryPath) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("مسیر پیش‌نویس نامعتبر است.");
        File.Delete(info.FilePath);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

public sealed record MetadataImportDraftInfo(
    string FilePath, string MovieTitle, string ImdbId, string TmdbId, DateTime SavedAt,
    bool IsExpired, bool IsReadable)
{
    public string SavedAtText => SavedAt.ToString("yyyy/MM/dd HH:mm");
    public string Status => !IsReadable ? "فایل آسیب‌دیده" : IsExpired ? "مهلت ۲۴ساعته تمام شده" : "آماده ادامه";
}

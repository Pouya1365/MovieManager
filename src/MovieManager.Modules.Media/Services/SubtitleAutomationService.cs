using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Audits subtitle coverage and file health for every catalogued movie/episode file version.
/// The scan is read-only with respect to media and subtitle files.
/// </summary>
public sealed class SubtitleAutomationService
{
    private static readonly string[] DefaultLanguages = ["fa", "en"];
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".vtt", ".ass", ".ssa", ".sub", ".txt"
    };

    public async Task<SubtitleAutomationReport> RunAuditAsync(
        IReadOnlyCollection<string>? preferredLanguages = null,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        var languages = (preferredLanguages ?? DefaultLanguages)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(NormalizeLanguage)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (languages.Length == 0) languages = DefaultLanguages;

        progress?.Report("Loading movie and episode file versions…");
        var manager = new SubtitleManagerService();
        var targets = await manager.GetTargetsAsync(ct);
        var subtitles = await manager.GetSubtitleRowsAsync(ct);
        var rows = new List<SubtitleAutomationRow>();
        var healthy = 0;
        var missingFiles = 0;
        var invalid = 0;
        var duplicates = 0;
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < subtitles.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var subtitle = subtitles[index];
            progress?.Report($"Checking subtitle files {index + 1:N0}/{subtitles.Count:N0}…");

            if (!subtitle.IsExternal)
            {
                healthy++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(subtitle.FilePath) || !File.Exists(subtitle.FilePath))
            {
                missingFiles++;
                rows.Add(new SubtitleAutomationRow
                {
                    MediaKind = subtitle.MediaKind,
                    MediaFileId = subtitle.MediaFileId,
                    MediaTitle = subtitle.Owner,
                    MediaPath = subtitle.FilePath,
                    LanguageCode = subtitle.LanguageCode,
                    Status = "File missing",
                    Details = "Subtitle record points to a file that does not exist."
                });
                continue;
            }

            var extension = Path.GetExtension(subtitle.FilePath);
            var info = new FileInfo(subtitle.FilePath);
            if (!SupportedExtensions.Contains(extension) || info.Length == 0)
            {
                invalid++;
                rows.Add(new SubtitleAutomationRow
                {
                    MediaKind = subtitle.MediaKind,
                    MediaFileId = subtitle.MediaFileId,
                    MediaTitle = subtitle.Owner,
                    MediaPath = subtitle.FilePath,
                    LanguageCode = subtitle.LanguageCode,
                    Status = "Invalid",
                    Details = info.Length == 0
                        ? "Subtitle file is empty."
                        : $"Unsupported extension: {extension}"
                });
                continue;
            }

            var hash = await ComputeSha256Async(subtitle.FilePath, ct);
            if (hashes.TryGetValue(hash, out var existingPath))
            {
                duplicates++;
                rows.Add(new SubtitleAutomationRow
                {
                    MediaKind = subtitle.MediaKind,
                    MediaFileId = subtitle.MediaFileId,
                    MediaTitle = subtitle.Owner,
                    MediaPath = subtitle.FilePath,
                    LanguageCode = subtitle.LanguageCode,
                    Status = "Duplicate",
                    Details = $"Same content as: {existingPath}"
                });
            }
            else
            {
                hashes[hash] = subtitle.FilePath;
                healthy++;
            }
        }

        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            var registeredLanguages = subtitles
                .Where(x => x.MediaKind == target.MediaKind && x.MediaFileId == target.MediaFileId &&
                            x.Availability != "Missing")
                .Select(x => NormalizeLanguage(x.LanguageCode))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var language in languages.Where(x => !registeredLanguages.Contains(x)))
            {
                rows.Add(new SubtitleAutomationRow
                {
                    MediaKind = target.MediaKind,
                    MediaFileId = target.MediaFileId,
                    MediaTitle = target.DisplayName,
                    MediaPath = target.MediaPath,
                    LanguageCode = language,
                    Status = "Missing",
                    Details = "No subtitle is registered for this preferred language."
                });
            }
        }

        var completed = DateTime.UtcNow;
        var reportDirectory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Reports", "SubtitleAutomation");
        Directory.CreateDirectory(reportDirectory);
        var reportStem = $"subtitle-audit-{completed:yyyyMMdd-HHmmss}";
        var reportPath = Path.Combine(reportDirectory, reportStem + ".json");
        var csvReportPath = Path.Combine(reportDirectory, reportStem + ".csv");
        var report = new SubtitleAutomationReport
        {
            StartedUtc = started,
            CompletedUtc = completed,
            ScannedMediaFiles = targets.Count,
            MissingSubtitleSlots = rows.Count(x => x.Status == "Missing"),
            HealthySubtitleFiles = healthy,
            MissingSubtitleFiles = missingFiles,
            InvalidSubtitleFiles = invalid,
            DuplicateSubtitleFiles = duplicates,
            ReportPath = reportPath,
            CsvReportPath = csvReportPath,
            Rows = rows
        };

        await File.WriteAllTextAsync(reportPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), ct);

        static string Csv(string? value)
        {
            var safe = value ?? "";
            return "\"" + safe.Replace("\"", "\"\"") + "\"";
        }

        var csv = new System.Text.StringBuilder();
        csv.AppendLine("MediaKind,MediaTitle,LanguageCode,Status,Details,MediaPath");
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            csv.Append(Csv(row.MediaKind)).Append(',')
                .Append(Csv(row.MediaTitle)).Append(',')
                .Append(Csv(row.LanguageCode)).Append(',')
                .Append(Csv(row.Status)).Append(',')
                .Append(Csv(row.Details)).Append(',')
                .Append(Csv(row.MediaPath)).AppendLine();
        }

        await File.WriteAllTextAsync(csvReportPath, csv.ToString(),
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct);
        return report;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash);
    }

    private static string NormalizeLanguage(string? value)
    {
        var language = (value ?? "und").Trim().ToLowerInvariant();
        return language switch
        {
            "fa-ir" or "per" or "persian" or "farsi" => "fa",
            "en-us" or "en-gb" or "eng" or "english" => "en",
            "ara" or "arabic" => "ar",
            "" => "und",
            _ => language
        };
    }
}

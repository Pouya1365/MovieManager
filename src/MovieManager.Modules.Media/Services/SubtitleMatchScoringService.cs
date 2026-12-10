using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Ranks subtitle candidates using file hash, release identity, episode numbering,
/// year, resolution and language. Scores are heuristic and never authorize an
/// automatic download or claim that subtitle timing is verified.
/// </summary>
public sealed class SubtitleMatchScoringService
{
    private static readonly Regex TokenPattern = new("[a-z0-9]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex EpisodePattern = new(
        @"(?i)(?:s(?<season>\d{1,2})[ ._-]*e(?<episode>\d{1,3})|(?<season2>\d{1,2})x(?<episode2>\d{1,3}))",
        RegexOptions.Compiled);

    public IReadOnlyList<OnlineSubtitleResult> Rank(
        IEnumerable<OnlineSubtitleResult> candidates,
        SubtitleManagerTargetRow target,
        string? requestedLanguage = null)
    {
        var sourceName = Path.GetFileNameWithoutExtension(target.MediaFileName);
        var sourceTokens = GetTokens($"{sourceName} {target.SearchTitle}")
            .Where(x => x.Length >= 2 && !IsNoise(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sourceEpisode = ParseEpisode(sourceName);
        var resolution = NormalizeResolution(target.Resolution);
        var ranked = candidates.ToList();

        foreach (var candidate in ranked)
        {
            var warnings = new List<string>();
            var candidateText = $"{candidate.FileName} {candidate.Release} {candidate.FeatureTitle}";
            var candidateTokens = GetTokens(candidateText)
                .Where(x => x.Length >= 2 && !IsNoise(x))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var overlap = sourceTokens.Count == 0 ? 0 : sourceTokens.Count(candidateTokens.Contains);
            var jaccard = sourceTokens.Count == 0 || candidateTokens.Count == 0
                ? 0d
                : (double)overlap / sourceTokens.Union(candidateTokens, StringComparer.OrdinalIgnoreCase).Count();

            // Hash is a strong file-level signal. Keep it far above all metadata scores.
            var score = candidate.MovieHashMatch ? 10_000 : 0;
            score += Math.Min(36, overlap * 4);
            score += (int)Math.Round(jaccard * 20);

            if (!string.IsNullOrWhiteSpace(resolution))
            {
                if (candidateText.Contains(resolution, StringComparison.OrdinalIgnoreCase)) score += 12;
                else if (ContainsAnyResolution(candidateText)) warnings.Add("Release resolution differs from the selected file");
            }

            if (target.ReleaseYear.HasValue && candidate.Year.HasValue)
            {
                if (target.ReleaseYear.Value == candidate.Year.Value) score += 18;
                else
                {
                    score -= 80;
                    warnings.Add($"Year mismatch: library {target.ReleaseYear.Value}, result {candidate.Year.Value}");
                }
            }

            if (target.MediaKind.Equals("Episode", StringComparison.OrdinalIgnoreCase))
            {
                var candidateEpisode = ParseEpisode(candidateText);
                if (sourceEpisode.HasValue && candidateEpisode.HasValue)
                {
                    if (sourceEpisode.Value == candidateEpisode.Value) score += 120;
                    else
                    {
                        score -= 2_000;
                        warnings.Add($"Episode mismatch: expected S{sourceEpisode.Value.Season:00}E{sourceEpisode.Value.Episode:00}");
                    }
                }
                else if (sourceEpisode.HasValue)
                {
                    warnings.Add("Candidate release does not identify a season and episode");
                }
            }

            if (!string.IsNullOrWhiteSpace(requestedLanguage) &&
                !requestedLanguage.Equals("und", StringComparison.OrdinalIgnoreCase) &&
                !candidate.LanguageCode.Equals(requestedLanguage, StringComparison.OrdinalIgnoreCase))
            {
                score -= 250;
                warnings.Add($"Language mismatch: requested {requestedLanguage}, result {candidate.LanguageCode}");
            }

            if (candidate.TrustedUploader) score += 5;
            score += (int)Math.Clamp(candidate.Rating, 0, 5);
            score += Math.Min(5, (int)Math.Log10(Math.Max(1, candidate.DownloadCount)));

            candidate.MatchScore = score;
            candidate.MatchWarnings = string.Join("; ", warnings);
            candidate.MatchConfidence = candidate.MovieHashMatch
                ? "Exact hash"
                : warnings.Any(x => x.Contains("mismatch", StringComparison.OrdinalIgnoreCase))
                    ? "Low"
                    : score >= 65 ? "High"
                    : score >= 35 ? "Medium"
                    : "Low";
            candidate.MatchReason = candidate.MovieHashMatch
                ? "Exact video hash match"
                : sourceEpisode.HasValue && ParseEpisode(candidateText) == sourceEpisode
                    ? $"Episode identity match · {overlap} matching tokens"
                    : overlap > 0
                        ? $"Release/name similarity ({overlap} matching tokens)"
                        : "Metadata-only candidate; verify release manually";
        }

        return ranked
            .OrderByDescending(x => x.MovieHashMatch)
            .ThenByDescending(x => x.MatchConfidence == "High")
            .ThenByDescending(x => x.MatchScore)
            .ThenByDescending(x => x.TrustedUploader)
            .ThenByDescending(x => x.Rating)
            .ThenByDescending(x => x.DownloadCount)
            .ToList();
    }

    private static IEnumerable<string> GetTokens(string value) => TokenPattern.Matches(value ?? "").Select(x => x.Value);

    private static (int Season, int Episode)? ParseEpisode(string value)
    {
        var match = EpisodePattern.Match(value ?? "");
        if (!match.Success) return null;
        var seasonText = match.Groups["season"].Success ? match.Groups["season"].Value : match.Groups["season2"].Value;
        var episodeText = match.Groups["episode"].Success ? match.Groups["episode"].Value : match.Groups["episode2"].Value;
        return int.TryParse(seasonText, out var season) && int.TryParse(episodeText, out var episode)
            ? (season, episode)
            : null;
    }

    private static bool ContainsAnyResolution(string text) =>
        Regex.IsMatch(text ?? "", @"(?i)(?:2160|1080|720|480)[pi]");

    private static string NormalizeResolution(string value)
    {
        var normalized = (value ?? "").Trim().ToLowerInvariant().Replace(" ", "");
        return normalized switch
        {
            "uhd" or "4k" => "2160p",
            "fullhd" or "fhd" => "1080p",
            "hd" => "720p",
            _ => normalized
        };
    }

    private static bool IsNoise(string token) => token is
        "bluray" or "brrip" or "bdrip" or "web" or "webrip" or "webdl" or
        "h264" or "h265" or "x264" or "x265" or "hevc" or "aac" or "dts" or "hdr" or
        "proper" or "repack" or "limited" or "extended" or "remastered" or "1080p" or "2160p" or "720p";
}

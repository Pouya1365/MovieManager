using System.IO;
using System.Text.RegularExpressions;

namespace MovieManager.Modules.Movies.Services;

/// <summary>
/// Conservative, read-only hints derived from a release filename. A file name is not proof
/// of source/edition and these hints are never committed without the user's Save action.
/// </summary>
public static class MovieReleaseFileNameAnalyzer
{
    public sealed record Suggestion(string? Group, string? Source, string? Edition,
        string? Quality, string? Notes)
    {
        public bool HasValues => Group is not null || Source is not null || Edition is not null ||
            Quality is not null || Notes is not null;
    }

    private static bool Contains(string name, string expression) =>
        Regex.IsMatch(name, expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static Suggestion Analyze(string filePath)
    {
        var name = Path.GetFileNameWithoutExtension(filePath ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name)) return new Suggestion(null, null, null, null, null);
        // Normalize common release separators while retaining hyphens in WEB-DL and group names.
        var tokens = Regex.Replace(name, @"[._\s]+", " ");
        string? source = null;
        if (Contains(tokens, @"(?<![a-z0-9])REMUX(?![a-z0-9])")) source = "REMUX";
        else if (Contains(tokens, @"(?<![a-z0-9])(?:UHD[ -]?Blu[ -]?Ray|UHD[ -]?BD)(?![a-z0-9])")) source = "UHD BluRay";
        else if (Contains(tokens, @"(?<![a-z0-9])(?:Blu[ -]?Ray|BDRip|BRRip)(?![a-z0-9])")) source = Contains(tokens, @"(?<![a-z0-9])BDRip(?![a-z0-9])") ? "BDRip" : "BluRay";
        else if (Contains(tokens, @"(?<![a-z0-9])WEB[ -]?DL(?![a-z0-9])")) source = "WEB-DL";
        else if (Contains(tokens, @"(?<![a-z0-9])WEB[ -]?Rip(?![a-z0-9])")) source = "WEBRip";
        else if (Contains(tokens, @"(?<![a-z0-9])HDTV(?![a-z0-9])")) source = "HDTV";
        else if (Contains(tokens, @"(?<![a-z0-9])DVDRip(?![a-z0-9])")) source = "DVDRip";
        else if (Contains(tokens, @"(?<![a-z0-9])DVD(?![a-z0-9])")) source = "DVD";

        string? quality = null;
        if (Contains(tokens, @"(?<![a-z0-9])(?:4320p|8k)(?![a-z0-9])")) quality = "4320p";
        else if (Contains(tokens, @"(?<![a-z0-9])(?:2160p|4k)(?![a-z0-9])")) quality = "2160p (4K)";
        else if (Contains(tokens, @"(?<![a-z0-9])1080p(?![a-z0-9])")) quality = "1080p";
        else if (Contains(tokens, @"(?<![a-z0-9])720p(?![a-z0-9])")) quality = "720p";
        else if (Contains(tokens, @"(?<![a-z0-9])576p(?![a-z0-9])")) quality = "576p";
        else if (Contains(tokens, @"(?<![a-z0-9])480p(?![a-z0-9])")) quality = "480p";
        else if (Contains(tokens, @"(?<![a-z0-9])360p(?![a-z0-9])")) quality = "360p";

        string? edition = null;
        if (Contains(tokens, @"(?<![a-z0-9])(?:Directors?[ '-]?Cut|Director'?s[ '-]?Cut)(?![a-z0-9])")) edition = "Director's Cut";
        else if (Contains(tokens, @"(?<![a-z0-9])Extended(?![a-z0-9])")) edition = "Extended";
        else if (Contains(tokens, @"(?<![a-z0-9])Theatrical(?![a-z0-9])")) edition = "Theatrical";
        else if (Contains(tokens, @"(?<![a-z0-9])Unrated(?![a-z0-9])")) edition = "Unrated";
        else if (Contains(tokens, @"(?<![a-z0-9])Remastered(?![a-z0-9])")) edition = "Remastered";
        else if (Contains(tokens, @"(?<![a-z0-9])Uncut(?![a-z0-9])")) edition = "Uncut";

        string? group = null;
        // A scene-style suffix is a hint ONLY if the filename also contains source or quality.
        var match = Regex.Match(name, @"-(?<group>[A-Za-z][A-Za-z0-9]{1,24})$", RegexOptions.CultureInvariant);
        if (match.Success && (source is not null || quality is not null))
        {
            var candidate = match.Groups["group"].Value;
            if (!Contains(candidate, @"^(?:x264|x265|h264|h265|hevc|av1|hdr|hdr10|dovi|dts|aac|web|bluray|remux|mkv|mp4)$"))
                group = candidate;
        }

        var details = new List<string>();
        if (Contains(tokens, @"(?<![a-z0-9])(?:DV|DOVI|Dolby[ ._-]?Vision)(?![a-z0-9])")) details.Add("Dolby Vision");
        if (Contains(tokens, @"(?<![a-z0-9])HDR10\+(?![a-z0-9])")) details.Add("HDR10+");
        else if (Contains(tokens, @"(?<![a-z0-9])HDR10(?![+a-z0-9])")) details.Add("HDR10");
        if (Contains(tokens, @"(?<![a-z0-9])(?:x265|H[ ._-]?265|HEVC)(?![a-z0-9])")) details.Add("HEVC/x265");
        else if (Contains(tokens, @"(?<![a-z0-9])(?:x264|H[ ._-]?264|AVC)(?![a-z0-9])")) details.Add("AVC/x264");
        else if (Contains(tokens, @"(?<![a-z0-9])AV1(?![a-z0-9])")) details.Add("AV1");
        if (Contains(tokens, @"(?<![a-z0-9])Atmos(?![a-z0-9])")) details.Add("Dolby Atmos");
        if (Contains(tokens, @"(?<![a-z0-9])(?:DTS[ ._-]?HD|TrueHD)(?![a-z0-9])")) details.Add(Contains(tokens, "TrueHD") ? "TrueHD" : "DTS-HD");
        if (Contains(tokens, @"(?<![a-z0-9])10[ -]?bit(?![a-z0-9])")) details.Add("10-bit");
        return new Suggestion(group, source, edition, quality, details.Count > 0 ? string.Join("، ", details) : null);
    }
}

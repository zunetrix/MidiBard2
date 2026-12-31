using System.IO;
using System.Text.RegularExpressions;

namespace MidiBard.Playlist;

/// <summary>
/// Extension methods for Song providing display formatting and name extraction utilities.
/// </summary>
public static class SongExtensions
{
    private static readonly Regex TemplateToken =
        new(@"\{(?:(?<name>SongName|Artist|Year|Duration|Comments|Requester)|Tag\[(?<tag>\d+)\])\}", RegexOptions.Compiled);

    private static readonly Regex OptionalSegment =
        new(@"\[\[(?<inner>.*?)\]\]", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>
    /// Format a chat message from a template string using {Token} placeholders
    /// filled from the song's database fields.
    /// Supported tokens: {SongName} {Artist} {Year} {Duration} {Comments} {Tag[0]} {Tag[1]} ... {Requester}
    /// (who requested the song, empty when it was not a song request).
    /// A part in [[ ]] is shown only when every token inside it has a value, e.g.
    /// "[[{Artist} - ]]{SongName}" leaves out " - " for a song without artist.
    /// </summary>
    public static string FormatFromTemplate(this Song song, string template, string? requester = null)
    {
        if (string.IsNullOrEmpty(template))
            return string.Empty;

        string Resolve(Match token)
        {
            if (token.Groups["tag"].Success)
            {
                var i = int.Parse(token.Groups["tag"].Value);
                return song.Tags != null && i < song.Tags.Count ? song.Tags[i]?.Name ?? string.Empty : string.Empty;
            }

            return token.Groups["name"].Value switch
            {
                "SongName" => song.Name ?? string.Empty,
                "Artist" => song.Artist ?? string.Empty,
                "Year" => song.ReleaseYear > 0 ? song.ReleaseYear.ToString() : string.Empty,
                "Duration" => song.Duration != System.TimeSpan.Zero ? song.Duration.ToString(@"m\:ss") : string.Empty,
                "Comments" => song.Comments ?? string.Empty,
                "Requester" => requester ?? string.Empty,
                _ => string.Empty,
            };
        }

        // Optional parts first. Their filled text has "{" masked so the token pass below does not
        // expand a value that happens to contain a token (a nickname such as "{Artist}").
        const char maskedBrace = '\u0001';
        var result = OptionalSegment.Replace(template, segment =>
        {
            var anyEmpty = false;
            var filled = TemplateToken.Replace(segment.Groups["inner"].Value, token =>
            {
                var value = Resolve(token);
                if (string.IsNullOrWhiteSpace(value))
                    anyEmpty = true;
                return value;
            });
            return anyEmpty ? string.Empty : filled.Replace('{', maskedBrace);
        });

        result = TemplateToken.Replace(result, Resolve);
        return result.Replace(maskedBrace, '{');
    }

    /// <summary>The song as it is posted to chat: by the template or by the file name, as the settings say.</summary>
    /// <param name="requester">Who requested the song; null when it was not a song request.</param>
    public static string FormatForPost(this Song song, PostSongConfig config, string? requester = null)
    {
        switch (config.Mode)
        {
            case PostSongMode.DatabaseTemplate:
                var result = song.FormatFromTemplate(config.Template, requester);
                if (!string.IsNullOrEmpty(config.FindRegex))
                {
                    try { result = Regex.Replace(result, config.FindRegex, config.Replacement); }
                    catch { /* invalid regex - leave result as-is */ }
                }
                return result;
            case PostSongMode.FilepathRegex:
                return song.GetFormattedName(config.CaptureRegex, config.OutputFormat, config.FindRegex, config.Replacement);
            default:
                return string.Empty;
        }
    }

    /// <summary>
    /// Get a formatted display name for a song using regex-based extraction and transformation.
    /// </summary>
    /// <param name="song">The song to format.</param>
    /// <param name="capturePattern">Regex pattern to extract parts of the song name.</param>
    /// <param name="capturedOutputFormat">Format template with ${1}, ${2}, etc. for captured groups.</param>
    /// <param name="findPattern">Optional regex pattern for additional find/replace.</param>
    /// <param name="replacement">Replacement pattern for find/replace.</param>
    /// <returns>Formatted song name, or original name if extraction fails.</returns>
    public static string GetFormattedName(
        this Song song,
        string capturePattern,
        string capturedOutputFormat,
        string findPattern,
        string replacement)
    {
        var input = Path.GetFileNameWithoutExtension(song.FilePath);
        return ExtractSongName(input, capturePattern, capturedOutputFormat, findPattern, replacement);
    }

    /// <summary>
    /// Regex-based song name extraction and formatting utility.
    /// Extracts portions of an input string using capture groups and formats them.
    /// </summary>
    public static string ExtractSongName(
        string input,
        string capturePattern,
        string capturedOutputReplacement,
        string findPattern,
        string replacement)
    {
        if (string.IsNullOrEmpty(capturePattern) || string.IsNullOrEmpty(capturedOutputReplacement))
            return input;

        try
        {
            return Regex.Replace(input, capturePattern, match =>
            {
                string result = capturedOutputReplacement;

                for (int i = match.Groups.Count - 1; i >= 1; i--)
                {
                    result = result.Replace($"${i}", match.Groups[i].Value);
                }

                result = Regex.Replace(result, @"\$\d+", "");

                if (!string.IsNullOrEmpty(findPattern))
                {
                    result = Regex.Replace(result, findPattern, replacement);
                }

                return result;
            });
        }
        catch
        {
            return input;
        }
    }
}

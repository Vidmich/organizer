using System.Globalization;
using System.Text;

namespace Organizer.Core;

/// <summary>Produces file-system-safe names for items (slugs) and projects/lists (folder names).</summary>
public static class SlugHelper
{
    public const int MaxSlugLength = 60;
    public const int MaxFolderNameLength = 100;
    public const string FallbackSlug = "item";
    public const string FallbackFolderName = "Untitled";

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly char[] InvalidFolderChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    /// <summary>
    /// Lower-case ASCII slug: letters/digits separated by single dashes, diacritics stripped,
    /// at most <see cref="MaxSlugLength"/> chars, never empty.
    /// </summary>
    public static string ToSlug(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return FallbackSlug;
        }

        string decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        bool pendingDash = false;

        foreach (char c in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (c < 128 && char.IsAsciiLetterOrDigit(c))
            {
                if (pendingDash && sb.Length > 0)
                {
                    sb.Append('-');
                }

                pendingDash = false;
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                pendingDash = true;
            }
        }

        if (sb.Length == 0)
        {
            return FallbackSlug;
        }

        if (sb.Length > MaxSlugLength)
        {
            sb.Length = MaxSlugLength;
            // don't end on a partial word separator
            while (sb.Length > 0 && sb[^1] == '-')
            {
                sb.Length--;
            }
        }

        return sb.Length == 0 ? FallbackSlug : sb.ToString();
    }

    /// <summary>Canonical item file name: <c>0012-crash-on-start.md</c>.</summary>
    public static string ToItemFileName(int id, string? title) =>
        string.Create(CultureInfo.InvariantCulture, $"{id:0000}-{ToSlug(title)}.md");

    /// <summary>
    /// Tries to split an item file name into its numeric prefix and slug.
    /// Accepts <c>0012-crash.md</c> and <c>12-crash.md</c>; rejects metadata files (<c>_list.md</c>).
    /// </summary>
    public static bool TryParseItemFileName(string fileName, out int id, out string slug)
    {
        id = 0;
        slug = "";

        string name = Path.GetFileName(fileName);
        if (!name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || name.StartsWith('_'))
        {
            return false;
        }

        name = name[..^3];
        int dash = name.IndexOf('-');
        string idPart = dash < 0 ? name : name[..dash];
        if (idPart.Length == 0 || !int.TryParse(idPart, NumberStyles.None, CultureInfo.InvariantCulture, out id))
        {
            return false;
        }

        slug = dash < 0 ? "" : name[(dash + 1)..];
        return true;
    }

    /// <summary>Turns a slug or file stem back into a readable title: <c>crash-on-start</c> → <c>Crash on start</c>.</summary>
    public static string SlugToTitle(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return "";
        }

        string words = slug.Replace('-', ' ').Replace('_', ' ').Trim();
        return words.Length == 0 ? "" : char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// <summary>
    /// Sanitizes a display name into a Windows folder name: removes invalid characters and
    /// control characters, trims trailing dots/spaces, avoids reserved device names, caps length.
    /// Unicode and casing are kept so the folder reads like the project/list name.
    /// </summary>
    public static string ToFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return FallbackFolderName;
        }

        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (char.IsControl(c) || Array.IndexOf(InvalidFolderChars, c) >= 0)
            {
                continue;
            }

            sb.Append(c);
        }

        string result = sb.ToString().Trim().TrimEnd('.', ' ');
        if (result.Length > MaxFolderNameLength)
        {
            result = result[..MaxFolderNameLength].TrimEnd('.', ' ');
        }

        if (result.Length == 0 || result is "." or "..")
        {
            return FallbackFolderName;
        }

        // Metadata files start with '_'; keep folder names from colliding with that convention.
        if (result[0] == '_')
        {
            result = result.TrimStart('_');
            if (result.Length == 0)
            {
                return FallbackFolderName;
            }
        }

        string stem = result.Contains('.') ? result[..result.IndexOf('.')] : result;
        if (ReservedNames.Contains(stem))
        {
            result += "_";
        }

        return result;
    }
}

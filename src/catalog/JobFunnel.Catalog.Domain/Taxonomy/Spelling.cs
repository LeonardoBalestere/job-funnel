using System.Text;

namespace JobFunnel.Catalog.Domain.Taxonomy;

/// <summary>
/// When two Spellings, or two Channel names, are the same: equal ignoring case and repeated
/// spaces. Punctuation counts, so "C#", "C++" and "C" stay apart, and so do accents.
/// </summary>
public static class Spelling
{
    public const int MaxLength = 100;

    /// <summary>
    /// The form two equal spellings share; empty for a blank one.
    /// </summary>
    public static string KeyOf(string? spelling)
    {
        var key = new StringBuilder((spelling ?? "").Length);
        var pendingSpace = false;
        foreach (var character in (spelling ?? "").Normalize(NormalizationForm.FormC))
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = key.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                key.Append(' ');
                pendingSpace = false;
            }

            key.Append(char.ToLowerInvariant(character));
        }

        return key.ToString();
    }

    /// <summary>
    /// The spelling as it is kept: trimmed, with its inner runs of spaces made one.
    /// </summary>
    public static string Tidy(string? spelling) =>
        string.Join(' ', (spelling ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

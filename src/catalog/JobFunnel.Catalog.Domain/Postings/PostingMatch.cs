using System.Globalization;
using System.Text;

namespace JobFunnel.Catalog.Domain.Postings;

/// <summary>
/// What makes two Job Postings look like the same posting under different links (Catalog rule 3):
/// the same company and title once normalized.
/// </summary>
/// <remarks>
/// Normalizing ignores case, accents, punctuation and spacing, so "Engenheiro de Software (Sênior)"
/// and "engenheiro de software - senior" match. It does not drop words, such as a company's "Ltd",
/// since a wrong match is cheap (the owner marks it Distinct) and a missed one is not.
/// </remarks>
public static class PostingMatch
{
    /// <summary>
    /// The normalized company and title, as one key.
    /// </summary>
    public static string KeyOf(string company, string title) => $"{Normalize(company)}|{Normalize(title)}";

    private static string Normalize(string text)
    {
        var decomposed = (text ?? "").Normalize(NormalizationForm.FormD);
        var normalized = new StringBuilder(decomposed.Length);
        var pendingSpace = false;
        foreach (var character in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            if (!char.IsLetterOrDigit(character))
            {
                pendingSpace = normalized.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                normalized.Append(' ');
                pendingSpace = false;
            }

            normalized.Append(char.ToLowerInvariant(character));
        }

        return normalized.ToString();
    }
}

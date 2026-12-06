using System.Globalization;
using System.Text;

namespace QuanLyThuVien.Services.Library;

/// <summary>
/// Chuẩn hóa văn bản tiếng Việt không dấu, tách từ khóa và chấm điểm độ liên quan cho tìm kiếm danh mục sách.
/// </summary>
public static class CatalogSearchText
{
    public static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var decomposed = input.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var previousWasSpace = false;

        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            char normalized = ch switch
            {
                'đ' or 'Đ' => 'd',
                _ when char.IsWhiteSpace(ch) => ' ',
                _ => char.ToLowerInvariant(ch)
            };

            if (normalized == ' ')
            {
                if (!previousWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    previousWasSpace = true;
                }
            }
            else
            {
                sb.Append(normalized);
                previousWasSpace = false;
            }
        }

        return sb.ToString().TrimEnd();
    }

    public static string[] Tokenize(string? normalizedQuery)
    {
        if (string.IsNullOrWhiteSpace(normalizedQuery))
        {
            return [];
        }

        return normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static bool MatchesAllTokens(
        string[] queryTokens,
        string normalizedTitle,
        string normalizedAuthors,
        string normalizedCategories,
        string normalizedPublisher,
        string normalizedIsbn,
        string normalizedDescription)
    {
        if (queryTokens.Length == 0)
        {
            return true;
        }

        foreach (var token in queryTokens)
        {
            var matched =
                normalizedTitle.Contains(token, StringComparison.Ordinal) ||
                normalizedAuthors.Contains(token, StringComparison.Ordinal) ||
                normalizedCategories.Contains(token, StringComparison.Ordinal) ||
                normalizedPublisher.Contains(token, StringComparison.Ordinal) ||
                normalizedIsbn.Contains(token, StringComparison.Ordinal) ||
                normalizedDescription.Contains(token, StringComparison.Ordinal);

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    public static int ComputeRelevanceScore(
        string normalizedQuery,
        string[] queryTokens,
        string normalizedTitle,
        string normalizedAuthors,
        string normalizedCategories,
        string normalizedPublisher,
        string normalizedIsbn,
        string normalizedDescription)
    {
        if (string.IsNullOrEmpty(normalizedQuery))
        {
            return 0;
        }

        var score = 0;

        if (string.Equals(normalizedTitle, normalizedQuery, StringComparison.Ordinal))
        {
            score += 1200;
        }
        else if (normalizedTitle.StartsWith(normalizedQuery, StringComparison.Ordinal))
        {
            score += 700;
        }
        else if (normalizedTitle.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            score += 400;
        }

        if (normalizedAuthors.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            score += 220;
        }

        if (normalizedCategories.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            score += 180;
        }

        if (!string.IsNullOrEmpty(normalizedIsbn) && normalizedIsbn.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            score += 300;
        }

        foreach (var token in queryTokens)
        {
            if (normalizedTitle.Contains(token, StringComparison.Ordinal)) score += 120;
            if (normalizedAuthors.Contains(token, StringComparison.Ordinal)) score += 70;
            if (normalizedCategories.Contains(token, StringComparison.Ordinal)) score += 55;
            if (normalizedPublisher.Contains(token, StringComparison.Ordinal)) score += 35;
            if (normalizedIsbn.Contains(token, StringComparison.Ordinal)) score += 90;
            if (normalizedDescription.Contains(token, StringComparison.Ordinal)) score += 15;
        }

        return score;
    }
}

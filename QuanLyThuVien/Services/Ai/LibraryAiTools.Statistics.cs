using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.Services.Ai;

public partial class LibraryAiTools
{
    /// <summary>
    /// Thống kê số lượng sách chính xác từ SQL Server theo bộ lọc đa chiều (thể loại, tác giả, năm xuất bản) hoặc tổng quan thư viện.
    /// DÙNG KHI: Người dùng hỏi các câu hỏi thống kê số lượng (thư viện có mấy cuốn, có bao nhiêu sách, số lượng theo thể loại/tác giả/năm, tác giả nào nhiều sách nhất, thống kê thư viện).
    /// </summary>
    public async Task<LibraryStatisticsResult> GetLibraryStatisticsAsync(
        [Description("Tên thể loại/danh mục để đếm số lượng sách (ví dụ: 'Công nghệ thông tin', 'Khoa học'). Để null nếu muốn tính toàn bộ.")]
        string? categoryName = null,
        [Description("Tên tác giả để đếm số lượng sách (ví dụ: 'Nguyễn Nhật Ánh', 'Nick Arnold'). Để null nếu muốn tính toàn bộ.")]
        string? authorName = null,
        [Description("Năm xuất bản để đếm số lượng sách (ví dụ: 2024, 2023). Để null nếu không lọc theo năm.")]
        int? publicationYear = null,
        [Description("Bật true để lấy thêm cơ cấu phân bổ theo thể loại, tác giả và năm (thích hợp khi hỏi tổng quan hoặc hỏi về cơ cấu).")]
        bool includeBreakdown = false)
    {
        try
        {
            var baseQuery = _db.Books
                .Include(b => b.BookCategories).ThenInclude(bc => bc.Category)
                .AsNoTracking()
                .Where(b => b.Status == BookStatus.Published);
            var query = baseQuery;
            var filterParts = new List<string>();

            if (!string.IsNullOrWhiteSpace(categoryName))
            {
                var catTerm = categoryName.Trim();
                query = query.Where(b => b.BookCategories.Any(bc => bc.Category.Name.Contains(catTerm)));
                filterParts.Add($"Thể loại '{catTerm}'");
            }

            if (!string.IsNullOrWhiteSpace(authorName))
            {
                var authTerm = authorName.Trim();
                query = query.Where(b => b.BookAuthors.Any(ba => ba.Author.Name.Contains(authTerm)));
                filterParts.Add($"Tác giả '{authTerm}'");
            }

            if (publicationYear.HasValue && publicationYear.Value > 0)
            {
                query = query.Where(b => b.PublicationYear == publicationYear.Value);
                filterParts.Add($"Năm xuất bản {publicationYear.Value}");
            }

            var totalMatching = await query.CountAsync();
            var totalPublished = await baseQuery.CountAsync();
            var totalStored = await _db.Books.AsNoTracking().CountAsync();

            List<CategoryStatDto>? categoryBreakdown = null;
            List<AuthorStatDto>? topAuthors = null;
            List<YearStatDto>? yearBreakdown = null;

            // Lấy thêm phân bổ chi tiết nếu được yêu cầu hoặc khi không có bộ lọc cụ thể nào
            var isOverallQuery = string.IsNullOrWhiteSpace(categoryName) &&
                                 string.IsNullOrWhiteSpace(authorName) &&
                                 !publicationYear.HasValue;

            if (includeBreakdown || isOverallQuery)
            {
                var rawCategories = await _db.Categories
                    .AsNoTracking()
                    .Select(c => new
                    {
                        c.Name,
                        Count = c.BookCategories.Count(bc => bc.Book.Status == BookStatus.Published)
                    })
                    .Where(c => c.Count > 0)
                    .OrderByDescending(c => c.Count)
                    .ToListAsync();

                categoryBreakdown = rawCategories.Select(c => new CategoryStatDto(c.Name, c.Count)).ToList();

                var rawAuthors = await _db.Authors
                    .AsNoTracking()
                    .Select(a => new
                    {
                        a.Name,
                        Count = a.BookAuthors.Count(ba => ba.Book.Status == BookStatus.Published)
                    })
                    .Where(a => a.Count > 0)
                    .OrderByDescending(a => a.Count)
                    .Take(5)
                    .ToListAsync();

                topAuthors = rawAuthors.Select(a => new AuthorStatDto(a.Name, a.Count)).ToList();

                var rawYears = await _db.Books
                    .AsNoTracking()
                    .Where(b => b.Status == BookStatus.Published && b.PublicationYear != null)
                    .GroupBy(b => b.PublicationYear!.Value)
                    .Select(g => new { Year = g.Key, Count = g.Count() })
                    .OrderByDescending(y => y.Year)
                    .Take(5)
                    .ToListAsync();

                yearBreakdown = rawYears.Select(y => new YearStatDto(y.Year, y.Count)).ToList();
            }

            // Lấy mẫu vài cuốn sách tiêu biểu khớp bộ lọc để hỗ trợ trả lời
            var rawSampleBooks = await query
                .OrderByDescending(b => b.AverageRating)
                .ThenByDescending(b => b.ReviewCount)
                .Take(5)
                .ToListAsync();

            var sampleBooks = rawSampleBooks.Select(b => new BookCompactDto(
                b.Id,
                b.Title,
                $"/Books/Details/{b.Id}",
                b.BookCategories.Any() ? string.Join(", ", b.BookCategories.Select(bc => bc.Category.Name)) : null,
                b.ReviewCount > 0 ? Math.Round(b.AverageRating, 1) : null))
                .ToList();

            var filterDescription = filterParts.Count > 0
                ? string.Join(", ", filterParts)
                : "Toàn bộ thư viện (Không có bộ lọc)";

            return new LibraryStatisticsResult(
                TotalMatchingBooks: totalMatching,
                TotalPublishedInLibrary: totalPublished,
                TotalStoredInLibrary: totalStored,
                FilterDescription: filterDescription,
                CategoryBreakdown: categoryBreakdown,
                TopAuthors: topAuthors,
                YearBreakdown: yearBreakdown,
                SampleBooks: sampleBooks
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi thực thi Tool GetLibraryStatisticsAsync");
            return new LibraryStatisticsResult(
                TotalMatchingBooks: 0,
                TotalPublishedInLibrary: 0,
                TotalStoredInLibrary: 0,
                FilterDescription: "Hệ thống tạm thời không thể truy xuất số liệu thống kê. Vui lòng thử lại sau.",
                CategoryBreakdown: null,
                TopAuthors: null,
                YearBreakdown: null,
                SampleBooks: null
            );
        }
    }
}

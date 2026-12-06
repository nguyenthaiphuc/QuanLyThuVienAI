using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.Services.Ai;

public partial class LibraryAiTools
{
    /// <summary>
    /// Tra cứu và liệt kê danh sách sách trong thư viện theo từ khóa tiêu đề, thể loại, tác giả hoặc tiêu chí sắp xếp.
    /// </summary>
    public async Task<BookSearchResult> SearchBooksAsync(
        [Description("Từ khóa tìm kiếm trong tiêu đề, mô tả, nhà xuất bản hoặc tác giả cuốn sách")]
        string? keyword = null,
        [Description("Tên thể loại/danh mục để lọc (ví dụ: 'Công nghệ thông tin', 'Khoa học')")]
        string? categoryName = null,
        [Description("Tên tác giả cuốn sách để lọc (ví dụ: 'Nick Arnold')")]
        string? authorName = null,
        [Description("Tiêu chí sắp xếp: Newest (mới nhất, mặc định), HighestRated (đánh giá cao nhất), MostReviewed (nhiều đánh giá nhất), Title (tiêu đề A-Z)")]
        BookSortOrder sortBy = BookSortOrder.Newest,
        [Description("Số lượng sách tối đa trả về (từ 1 đến 10, mặc định 5)")]
        int limit = 5)
    {
        try
        {
            var query = _db.Books
                .AsNoTracking()
                .Include(b => b.BookCategories).ThenInclude(bc => bc.Category)
                .Include(b => b.BookAuthors).ThenInclude(ba => ba.Author)
                .Where(b => b.Status == BookStatus.Published);

            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var kw = keyword.Trim();
                query = query.Where(b =>
                    b.Title.Contains(kw) ||
                    (b.Description != null && b.Description.Contains(kw)) ||
                    (b.Publisher != null && b.Publisher.Contains(kw)) ||
                    b.BookAuthors.Any(ba => ba.Author.Name.Contains(kw)));
            }

            if (!string.IsNullOrWhiteSpace(categoryName))
            {
                var cat = categoryName.Trim();
                query = query.Where(b => b.BookCategories.Any(bc => bc.Category.Name.Contains(cat)));
            }

            if (!string.IsNullOrWhiteSpace(authorName))
            {
                var auth = authorName.Trim();
                query = query.Where(b => b.BookAuthors.Any(ba => ba.Author.Name.Contains(auth)));
            }

            var totalMatching = await query.CountAsync();
            if (totalMatching == 0)
            {
                return new BookSearchResult(
                    TotalMatching: 0,
                    ReturnedCount: 0,
                    SortOrderApplied: sortBy,
                    Books: [],
                    Message: "Không tìm thấy cuốn sách nào phù hợp với yêu cầu tra cứu trong kho sách."
                );
            }

            query = sortBy switch
            {
                BookSortOrder.HighestRated => query.OrderByDescending(b => b.AverageRating).ThenByDescending(b => b.ReviewCount),
                BookSortOrder.MostReviewed => query.OrderByDescending(b => b.ReviewCount),
                BookSortOrder.Title => query.OrderBy(b => b.Title),
                _ => query.OrderByDescending(b => b.CreatedAt)
            };

            var takeCount = Math.Clamp(limit, 1, 10);
            var books = await query.Take(takeCount).ToListAsync();

            var bookDtos = books.Select(b => new BookItemDto(
                Id: b.Id,
                Title: b.Title,
                Authors: string.Join(", ", b.BookAuthors.Select(a => a.Author.Name)),
                Category: string.Join(", ", b.BookCategories.Select(c => c.Category.Name)),
                PublicationYear: b.PublicationYear,
                Publisher: b.Publisher,
                AverageRating: Math.Round(b.AverageRating, 1),
                ReviewCount: b.ReviewCount,
                Description: b.Description,
                DetailUrl: $"/Books/Details/{b.Id}",
                ReadOnlineUrl: $"/Books/Read/{b.Id}",
                AllowDownload: b.AllowDownload,
                DownloadUrl: b.AllowDownload ? $"/Books/Details/{b.Id}" : null
            )).ToList();

            return new BookSearchResult(
                TotalMatching: totalMatching,
                ReturnedCount: bookDtos.Count,
                SortOrderApplied: sortBy,
                Books: bookDtos,
                Message: null
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi thực thi Tool SearchBooksAsync");
            return new BookSearchResult(
                TotalMatching: 0,
                ReturnedCount: 0,
                SortOrderApplied: sortBy,
                Books: [],
                Message: "Đã xảy ra lỗi khi tra cứu dữ liệu sách."
            );
        }
    }

    /// <summary>
    /// Xem thông tin chi tiết một cuốn sách cụ thể bằng ID.
    /// </summary>
    public async Task<BookDetailResult> GetBookDetailsAsync(
        [Description("Mã định danh số (ID) của cuốn sách")] int bookId)
    {
        try
        {
            var book = await _db.Books
                .AsNoTracking()
                .Include(b => b.BookCategories).ThenInclude(bc => bc.Category)
                .Include(b => b.BookAuthors).ThenInclude(ba => ba.Author)
                .FirstOrDefaultAsync(b => b.Id == bookId && b.Status == BookStatus.Published);

            if (book == null)
            {
                return new BookDetailResult(
                    Found: false,
                    Message: $"Không tìm thấy sách có mã #{bookId} hoặc sách chưa được công bố."
                );
            }

            var authors = string.Join(", ", book.BookAuthors.Select(a => a.Author.Name));
            var categories = string.Join(", ", book.BookCategories.Select(c => c.Category.Name));
            return new BookDetailResult(
                Found: true,
                Message: "Tìm thấy thông tin sách thành công.",
                BookId: book.Id,
                Title: book.Title,
                Authors: authors,
                Category: categories,
                PublicationYear: book.PublicationYear,
                Publisher: book.Publisher,
                Description: book.Description,
                AverageRating: Math.Round(book.AverageRating, 1),
                ReviewCount: book.ReviewCount,
                DetailUrl: $"/Books/Details/{book.Id}",
                ReadOnlineUrl: $"/Books/Read/{book.Id}",
                AllowDownload: book.AllowDownload,
                DownloadUrl: book.AllowDownload ? $"/Books/Details/{book.Id}" : null
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi thực thi Tool GetBookDetailsAsync");
            return new BookDetailResult(
                Found: false,
                Message: "Đã xảy ra lỗi khi lấy thông tin sách."
            );
        }
    }

    /// <summary>
    /// Gợi ý sách theo nhu cầu hoặc chủ đề người dùng tìm kiếm (Metadata Semantic RAG có đối soát SQL Published).
    /// </summary>
    public async Task<BookRecommendationResult> RecommendBooksAsync(
        [Description("Chủ đề, sở thích hoặc nhu cầu học tập/đọc sách bằng ngôn ngữ tự nhiên")] string topicOrNeed,
        [Description("Số lượng sách gợi ý (mặc định 4, tối đa 8)")] int limit = 4)
    {
        var targetLimit = Math.Clamp(limit, 1, 8);

        if (_embeddingGen == null || !_vectorStore.IsConfigured)
        {
            return await FallbackKeywordRecommendationsAsync(topicOrNeed, targetLimit, 70.0);
        }

        try
        {
            var embedding = await _embeddingGen.GenerateAsync([topicOrNeed]);
            var hits = await _vectorStore.SearchBooksMetadataAsync(embedding[0].Vector, limit: targetLimit);

            if (hits.Count == 0)
            {
                return await FallbackKeywordRecommendationsAsync(topicOrNeed, targetLimit, 60.0);
            }

            // Defense-in-Depth: chỉ giữ sách còn trạng thái Published trong SQL Server
            var hitIds = hits.Select(h => h.BookId).Distinct().ToList();
            var publishedIds = (await _db.Books
                .AsNoTracking()
                .Where(b => hitIds.Contains(b.Id) && b.Status == BookStatus.Published)
                .Select(b => b.Id)
                .ToListAsync())
                .ToHashSet();

            var recommendedList = hits
                .Where(h => publishedIds.Contains(h.BookId))
                .Select(h => new RecommendedBookDto(
                    Id: h.BookId,
                    Title: h.Title,
                    Authors: h.Authors,
                    Category: h.Category,
                    DescriptionSnippet: h.Description.Length > 120 ? h.Description[..120] + "..." : h.Description,
                    MatchScorePercentage: Math.Round(h.Score * 100, 1),
                    DetailUrl: h.DetailUrl,
                    ReadOnlineUrl: $"/Books/Read/{h.BookId}"
                ))
                .ToList();

            if (recommendedList.Count == 0)
            {
                return await FallbackKeywordRecommendationsAsync(topicOrNeed, targetLimit, 60.0);
            }

            return new BookRecommendationResult(
                Strategy: "VectorSemantic",
                Query: topicOrNeed,
                RecommendedBooks: recommendedList,
                Message: null
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi thực thi Tool RecommendBooksAsync, chuyển sang tìm kiếm SQL fallback.");
            return await FallbackKeywordRecommendationsAsync(topicOrNeed, targetLimit, 50.0);
        }
    }

    private async Task<BookRecommendationResult> FallbackKeywordRecommendationsAsync(string topicOrNeed, int targetLimit, double defaultScore)
    {
        var fallbackSearch = await SearchBooksAsync(keyword: topicOrNeed, limit: targetLimit);
        var fallbackDtos = fallbackSearch.Books.Select(b => new RecommendedBookDto(
            Id: b.Id,
            Title: b.Title,
            Authors: b.Authors,
            Category: b.Category,
            DescriptionSnippet: b.Description != null && b.Description.Length > 120 ? b.Description[..120] + "..." : (b.Description ?? ""),
            MatchScorePercentage: defaultScore,
            DetailUrl: b.DetailUrl,
            ReadOnlineUrl: b.ReadOnlineUrl
        )).ToList();

        return new BookRecommendationResult(
            Strategy: "KeywordCatalogFallback",
            Query: topicOrNeed,
            RecommendedBooks: fallbackDtos,
            Message: fallbackDtos.Count == 0 ? "Không tìm thấy sách phù hợp với chủ đề." : null
        );
    }
}

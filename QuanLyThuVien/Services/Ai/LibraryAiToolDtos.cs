using System.ComponentModel;

namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Tiêu chí sắp xếp danh sách sách khi tìm kiếm.
/// </summary>
public enum BookSortOrder
{
    [Description("Sách mới nhất theo thời gian thêm vào thư viện (mặc định)")]
    Newest = 0,

    [Description("Sách có điểm đánh giá trung bình cao nhất")]
    HighestRated = 1,

    [Description("Sách có nhiều lượt bạn đọc đánh giá nhất")]
    MostReviewed = 2,

    [Description("Sắp xếp theo thứ tự bảng chữ cái tiêu đề (A-Z)")]
    Title = 3
}

// 1. DTO Thống kê số lượng thư viện (Database Grounding)
public record LibraryStatisticsResult(
    int TotalMatchingBooks,
    int TotalPublishedInLibrary,
    int TotalStoredInLibrary,
    string? FilterDescription,
    List<CategoryStatDto>? CategoryBreakdown,
    List<AuthorStatDto>? TopAuthors,
    List<YearStatDto>? YearBreakdown,
    List<BookCompactDto>? SampleBooks
);

public record CategoryStatDto(string CategoryName, int BookCount);
public record AuthorStatDto(string AuthorName, int BookCount);
public record YearStatDto(int Year, int BookCount);
public record BookCompactDto(int Id, string Title, string DetailUrl, string? CategoryName = null, double? Rating = null);

// 2. DTO Tìm kiếm danh mục sách
public record BookSearchResult(
    int TotalMatching,
    int ReturnedCount,
    BookSortOrder SortOrderApplied,
    List<BookItemDto> Books,
    string? Message = null
);

public record BookItemDto(
    int Id,
    string Title,
    string Authors,
    string Category,
    int? PublicationYear,
    string? Publisher,
    double AverageRating,
    int ReviewCount,
    string? Description,
    string DetailUrl,
    string ReadOnlineUrl,
    bool AllowDownload,
    string? DownloadUrl
);

// 3. DTO Chi tiết cuốn sách cụ thể
public record BookDetailResult(
    bool Found,
    string Message,
    int? BookId = null,
    string? Title = null,
    string? Authors = null,
    string? Category = null,
    int? PublicationYear = null,
    string? Publisher = null,
    string? Description = null,
    double? AverageRating = null,
    int? ReviewCount = null,
    string? DetailUrl = null,
    string? ReadOnlineUrl = null,
    bool AllowDownload = false,
    string? DownloadUrl = null
);

// 4. DTO Gợi ý sách thông minh (Semantic RAG)
public record BookRecommendationResult(
    string Strategy,
    string Query,
    List<RecommendedBookDto> RecommendedBooks,
    string? Message = null
);

public record RecommendedBookDto(
    int Id,
    string Title,
    string Authors,
    string Category,
    string DescriptionSnippet,
    double MatchScorePercentage,
    string DetailUrl,
    string ReadOnlineUrl
);

// 5. DTO Tìm kiếm nội dung sâu tài liệu PDF (Full-text RAG có DRM)
public record PdfContentSearchResult(
    bool Success,
    string? ErrorCode,
    string Message,
    int TotalChunksFound,
    List<PdfChunkDto> Chunks
);

public record PdfChunkDto(
    int BookId,
    string BookTitle,
    int PageNumber,
    bool IsOcr,
    string Text,
    double RelevanceScore,
    string ReadPageUrl
);

// 6. DTO Thông tin tài khoản người dùng
public record UserAccountInfoResult(
    bool IsAuthenticated,
    string? UserName,
    int ReadingCount,
    int FavoriteCount,
    string ReadingListUrl,
    string FavoritesUrl,
    string Message
);

// 7. DTO Ngữ cảnh trang sách đang đọc
public record CurrentReadingContextResult(
    bool Success,
    string Message,
    int? BookId = null,
    string? BookTitle = null,
    int? PageNumber = null,
    string? PageTextContent = null,
    string? ReadPageUrl = null,
    string? BookDetailUrl = null,
    string? DownloadUrl = null
);

// 8. DTO Đọc nhận xét & đánh giá của bạn đọc cho 1 cuốn sách
public record BookReviewsResult(
    bool Found,
    int? BookId,
    string? BookTitle,
    double AverageRating,
    int TotalReviews,
    Dictionary<int, int>? RatingBreakdown,
    List<BookReviewItemDto> Reviews,
    string? DetailUrl = null,
    string? Message = null
);

public record BookReviewItemDto(
    string ReviewerName,
    int Rating,
    string? Comment,
    string CreatedAtIso
);

// 9. DTO Tủ sách cá nhân chi tiết (Đang đọc dở & Yêu thích)
public record PersonalBookshelfToolResult(
    bool Success,
    string? ErrorCode,
    string Message,
    List<ReadingShelfItemDto> ReadingItems,
    List<FavoriteShelfItemDto> FavoriteItems,
    string BookshelfUrl = "/Bookshelf"
);

public record ReadingShelfItemDto(
    int BookId,
    string Title,
    int LastPage,
    string LastReadAtIso,
    string ResumeReadUrl,
    string DetailUrl
);

public record FavoriteShelfItemDto(
    int BookId,
    string Title,
    bool AllowDownload,
    string DetailUrl,
    string ReadOnlineUrl
);

// 10. DTO Trạng thái đề xuất đóng góp sách của bạn đọc
public record MyBookRequestsToolResult(
    bool Success,
    string? ErrorCode,
    string Message,
    int TotalCount,
    List<BookRequestItemDto> Requests,
    string RequestsPageUrl = "/BookRequests"
);

public record BookRequestItemDto(
    int RequestId,
    string Title,
    string? AuthorName,
    string Status,
    string? AdminNote,
    string CreatedAtIso,
    string? ReviewedAtIso,
    int? CreatedBookId,
    string? CreatedBookUrl
);

// 11. DTO Danh sách đầy đủ Thể loại & Tác giả hiện có trong thư viện
public record CatalogTaxonomiesResult(
    List<CategoryTaxonomyDto> Categories,
    List<AuthorTaxonomyDto> Authors,
    string CatalogUrl = "/Books"
);

public record CategoryTaxonomyDto(
    int Id,
    string Name,
    string? Description,
    int PublishedBookCount,
    string CatalogFilterUrl
);

public record AuthorTaxonomyDto(
    int Id,
    string Name,
    int PublishedBookCount,
    string CatalogFilterUrl
);

// 12. DTO Đọc liên tiếp một dải trang của tài liệu PDF
public record BookPagesRangeResult(
    bool Success,
    string? ErrorCode,
    string Message,
    int? BookId,
    string? BookTitle,
    int FromPage,
    int ToPage,
    List<BookPageContentDto> Pages
);

public record BookPageContentDto(
    int PageNumber,
    bool IsOcr,
    string Text,
    string ReadPageUrl
);

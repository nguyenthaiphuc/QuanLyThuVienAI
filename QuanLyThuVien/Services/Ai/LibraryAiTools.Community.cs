using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.Services.Ai;

public partial class LibraryAiTools
{
    /// <summary>
    /// Xem đánh giá, phân bổ số sao và nhận xét của bạn đọc cho 1 cuốn sách công khai.
    /// </summary>
    public async Task<BookReviewsResult> GetBookReviewsAsync(
        [Description("Mã định danh số (ID) của cuốn sách")] int bookId,
        [Description("Số lượng nhận xét mới nhất cần lấy (mặc định 5, tối đa 10)")] int limit = 5)
    {
        if (bookId <= 0)
        {
            return new BookReviewsResult(false, null, null, 0, 0, null, [], Message: "Mã sách không hợp lệ.");
        }

        try
        {
            var book = await _db.Books
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == bookId && b.Status == BookStatus.Published);

            if (book == null)
            {
                return new BookReviewsResult(false, bookId, null, 0, 0, null, [], Message: $"Không tìm thấy sách mã #{bookId} hoặc sách chưa được công bố.");
            }

            var takeCount = Math.Clamp(limit, 1, 10);
            var allRatings = await _db.BookReviews
                .AsNoTracking()
                .Where(r => r.BookId == bookId)
                .Select(r => r.Rating)
                .ToListAsync();

            var breakdown = new Dictionary<int, int> { [5] = 0, [4] = 0, [3] = 0, [2] = 0, [1] = 0 };
            foreach (var r in allRatings)
            {
                if (breakdown.ContainsKey(r)) breakdown[r]++;
            }

            var reviews = await _db.BookReviews
                .AsNoTracking()
                .Include(r => r.User)
                .Where(r => r.BookId == bookId)
                .OrderByDescending(r => r.UpdatedAt ?? r.CreatedAt)
                .Take(takeCount)
                .Select(r => new BookReviewItemDto(
                    r.User.FullName ?? r.User.UserName ?? "Bạn đọc",
                    r.Rating,
                    r.Comment,
                    (r.UpdatedAt ?? r.CreatedAt).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")))
                .ToListAsync();

            return new BookReviewsResult(
                Found: true,
                BookId: book.Id,
                BookTitle: book.Title,
                AverageRating: Math.Round(book.AverageRating, 1),
                TotalReviews: allRatings.Count,
                RatingBreakdown: breakdown,
                Reviews: reviews,
                DetailUrl: $"/Books/Details/{book.Id}",
                Message: allRatings.Count == 0
                    ? $"Cuốn '{book.Title}' hiện chưa có đánh giá nào từ bạn đọc."
                    : $"Lấy thành công {reviews.Count}/{allRatings.Count} nhận xét cho '{book.Title}'.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi thực thi Tool GetBookReviewsAsync cho BookId {BookId}.", bookId);
            return new BookReviewsResult(false, bookId, null, 0, 0, null, [], Message: "Không thể truy xuất nhận xét sách lúc này.");
        }
    }

    /// <summary>
    /// Xem chi tiết Tủ sách cá nhân của bạn đọc đang đăng nhập: danh sách đang đọc dở (kèm số trang) và sách đã lưu yêu thích.
    /// </summary>
    public async Task<PersonalBookshelfToolResult> GetMyBookshelfAsync(
        [Description("Phần muốn xem: 'all' (tất cả), 'reading' (đang đọc dở) hoặc 'favorites' (yêu thích)")] string section = "all",
        [Description("Số lượng mục tối đa mỗi danh sách (mặc định 10)")] int limit = 10)
    {
        var (allowed, reader, errorCode, denyMessage) = await AuthorizeActiveReaderAsync("xem danh sách sách đang đọc dở và sách yêu thích trong Tủ sách cá nhân");
        if (!allowed)
        {
            return new PersonalBookshelfToolResult(false, errorCode, denyMessage!, [], []);
        }

        try
        {
            var normalizedSection = (section ?? "all").Trim().ToLowerInvariant();
            var takeCount = Math.Clamp(limit, 1, 20);
            var readingItems = new List<ReadingShelfItemDto>();
            var favoriteItems = new List<FavoriteShelfItemDto>();

            if (normalizedSection is "all" or "reading")
            {
                readingItems = await _db.ReadingHistories
                    .AsNoTracking()
                    .Include(r => r.Book)
                    .Where(r => r.UserId == reader.UserId && r.Book.Status == BookStatus.Published)
                    .OrderByDescending(r => r.LastReadAt)
                    .Take(takeCount)
                    .Select(r => new ReadingShelfItemDto(
                        r.BookId,
                        r.Book.Title,
                        r.LastPage,
                        r.LastReadAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
                        $"/Books/Read/{r.BookId}?page={r.LastPage}",
                        $"/Books/Details/{r.BookId}"))
                    .ToListAsync();
            }

            if (normalizedSection is "all" or "favorites")
            {
                favoriteItems = await _db.Favorites
                    .AsNoTracking()
                    .Include(f => f.Book)
                    .Where(f => f.UserId == reader.UserId && f.Book.Status == BookStatus.Published)
                    .OrderByDescending(f => f.CreatedAt)
                    .Take(takeCount)
                    .Select(f => new FavoriteShelfItemDto(
                        f.BookId,
                        f.Book.Title,
                        f.Book.AllowDownload,
                        $"/Books/Details/{f.BookId}",
                        $"/Books/Read/{f.BookId}?page=1"))
                    .ToListAsync();
            }

            return new PersonalBookshelfToolResult(
                Success: true,
                ErrorCode: null,
                Message: $"Tủ sách cá nhân: {readingItems.Count} sách đang đọc dở, {favoriteItems.Count} sách yêu thích.",
                ReadingItems: readingItems,
                FavoriteItems: favoriteItems);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi thực thi Tool GetMyBookshelfAsync.");
            return new PersonalBookshelfToolResult(false, "INTERNAL_ERROR", "Không thể tải dữ liệu Tủ sách cá nhân lúc này.", [], []);
        }
    }

    /// <summary>
    /// Xem trạng thái các đề xuất đóng góp sách mới do chính bạn đọc hiện tại đã gửi.
    /// </summary>
    public async Task<MyBookRequestsToolResult> GetMyBookRequestsAsync(
        [Description("Lọc trạng thái đề xuất: 'PENDING', 'APPROVED', 'REJECTED' hoặc để null lấy tất cả")] string? statusFilter = null,
        [Description("Số lượng đề xuất tối đa trả về (mặc định 10)")] int limit = 10)
    {
        var (allowed, reader, errorCode, denyMessage) = await AuthorizeActiveReaderAsync("kiểm tra trạng thái các đề xuất đóng góp tài liệu của bạn");
        if (!allowed)
        {
            return new MyBookRequestsToolResult(false, errorCode, denyMessage!, 0, []);
        }

        try
        {
            var query = _db.BookRequests
                .AsNoTracking()
                .Include(r => r.CreatedBook)
                .Where(r => r.UserId == reader.UserId);

            if (!string.IsNullOrWhiteSpace(statusFilter))
            {
                var statusUpper = statusFilter.Trim().ToUpperInvariant();
                if (RequestStatus.All.Contains(statusUpper))
                {
                    query = query.Where(r => r.Status == statusUpper);
                }
            }

            var totalCount = await query.CountAsync();
            var items = await query
                .OrderByDescending(r => r.CreatedAt)
                .Take(Math.Clamp(limit, 1, 20))
                .Select(r => new BookRequestItemDto(
                    r.Id,
                    r.Title,
                    r.AuthorName,
                    r.Status,
                    r.AdminNote,
                    r.CreatedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    r.ReviewedAt != null ? r.ReviewedAt.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ") : null,
                    r.CreatedBookId,
                    r.CreatedBook != null && r.CreatedBook.Status == BookStatus.Published
                        ? $"/Books/Details/{r.CreatedBookId}"
                        : null))
                .ToListAsync();

            return new MyBookRequestsToolResult(
                Success: true,
                ErrorCode: null,
                Message: totalCount == 0
                    ? "Bạn chưa có đề xuất đóng góp tài liệu nào."
                    : $"Bạn có {totalCount} đề xuất tài liệu.",
                TotalCount: totalCount,
                Requests: items);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi thực thi Tool GetMyBookRequestsAsync.");
            return new MyBookRequestsToolResult(false, "INTERNAL_ERROR", "Không thể kiểm tra danh sách đề xuất lúc này.", 0, []);
        }
    }

    /// <summary>
    /// Liệt kê đầy đủ danh mục Thể loại và Tác giả đang có sách công bố kèm link lọc chính xác.
    /// </summary>
    public async Task<CatalogTaxonomiesResult> GetCatalogTaxonomiesAsync(
        [Description("Bật true để trả về danh sách tất cả thể loại có sách công bố")] bool includeCategories = true,
        [Description("Bật true để trả về danh sách tác giả có sách công bố")] bool includeAuthors = true)
    {
        try
        {
            var categories = includeCategories
                ? await _db.Categories
                    .AsNoTracking()
                    .Select(c => new
                    {
                        c.Id,
                        c.Name,
                        c.Description,
                        Count = c.BookCategories.Count(bc => bc.Book.Status == BookStatus.Published)
                    })
                    .Where(c => c.Count > 0)
                    .OrderByDescending(c => c.Count)
                    .ThenBy(c => c.Name)
                    .Select(c => new CategoryTaxonomyDto(c.Id, c.Name, c.Description, c.Count, $"/Books?CategoryId={c.Id}"))
                    .ToListAsync()
                : [];

            var authors = includeAuthors
                ? await _db.Authors
                    .AsNoTracking()
                    .Select(a => new
                    {
                        a.Id,
                        a.Name,
                        Count = a.BookAuthors.Count(ba => ba.Book.Status == BookStatus.Published)
                    })
                    .Where(a => a.Count > 0)
                    .OrderByDescending(a => a.Count)
                    .ThenBy(a => a.Name)
                    .Select(a => new AuthorTaxonomyDto(a.Id, a.Name, a.Count, $"/Books?AuthorIds={a.Id}"))
                    .ToListAsync()
                : [];

            return new CatalogTaxonomiesResult(categories, authors);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi thực thi Tool GetCatalogTaxonomiesAsync.");
            return new CatalogTaxonomiesResult([], []);
        }
    }
}

using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Common;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Infrastructure;

namespace QuanLyThuVien.Services.Library;

public class BookReaderService : IBookReaderService
{
    private readonly ApplicationDbContext _context;
    private readonly FileStorageService _storageService;
    private readonly ILogger<BookReaderService> _logger;

    private sealed record CatalogIndexItem(
        int Id,
        string Title,
        string? Publisher,
        string? Language,
        int? PublicationYear,
        double AverageRating,
        int ReviewCount,
        DateTime CreatedAt,
        List<int> CategoryIds,
        List<int> AuthorIds,
        string NormTitle,
        string NormAuthors,
        string NormCategories,
        string NormPublisher,
        string NormIsbn,
        string NormDescription);

    public BookReaderService(
        ApplicationDbContext context,
        FileStorageService storageService,
        ILogger<BookReaderService> logger)
    {
        _context = context;
        _storageService = storageService;
        _logger = logger;
    }

    public async Task<BookListViewModel> GetCatalogAsync(BookFilterRequest request)
    {
        try
        {
            var pageSize = request.PageSize switch
            {
                6 => 6,
                12 => 12,
                24 => 24,
                _ => 6
            };

            var selectedCategoryIds = new HashSet<int>((request.CategoryIds ?? []).Where(id => id > 0));
            if (request.CategoryId.HasValue && request.CategoryId.Value > 0)
            {
                selectedCategoryIds.Add(request.CategoryId.Value);
            }

            var selectedAuthorIds = new HashSet<int>((request.AuthorIds ?? []).Where(id => id > 0));

            var searchTerm = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim();
            if (searchTerm != null && searchTerm.Length > 200)
            {
                searchTerm = searchTerm[..200];
            }

            var (fromYear, toYear) = NormalizeYearRange(request.FromYear, request.ToYear);

            var publisher = string.IsNullOrWhiteSpace(request.Publisher) ? null : request.Publisher.Trim();
            if (publisher != null && publisher.Length > 150) publisher = publisher[..150];

            var language = string.IsNullOrWhiteSpace(request.Language) ? null : request.Language.Trim();
            if (language != null && language.Length > 50) language = language[..50];

            var sortBy = NormalizeSortBy(request.SortBy);
            var viewMode = string.Equals(request.ViewMode, "list", StringComparison.OrdinalIgnoreCase) ? "list" : "grid";

            var rawDocs = await _context.Books
                .AsNoTracking()
                .Where(b => b.Status == BookStatus.Published)
                .Select(b => new
                {
                    b.Id,
                    b.Title,
                    b.Description,
                    b.Publisher,
                    b.ISBN,
                    b.Language,
                    b.PublicationYear,
                    b.AverageRating,
                    b.ReviewCount,
                    b.CreatedAt,
                    Categories = b.BookCategories.Select(bc => new { bc.CategoryId, bc.Category.Name }).ToList(),
                    Authors = b.BookAuthors.Select(ba => new { ba.AuthorId, ba.Author.Name }).ToList()
                })
                .ToListAsync();

            var indexItems = rawDocs.Select(b => new CatalogIndexItem(
                Id: b.Id,
                Title: b.Title,
                Publisher: b.Publisher,
                Language: b.Language,
                PublicationYear: b.PublicationYear,
                AverageRating: b.AverageRating,
                ReviewCount: b.ReviewCount,
                CreatedAt: b.CreatedAt,
                CategoryIds: b.Categories.Select(c => c.CategoryId).ToList(),
                AuthorIds: b.Authors.Select(a => a.AuthorId).ToList(),
                NormTitle: CatalogSearchText.Normalize(b.Title),
                NormAuthors: CatalogSearchText.Normalize(string.Join(' ', b.Authors.Select(a => a.Name))),
                NormCategories: CatalogSearchText.Normalize(string.Join(' ', b.Categories.Select(c => c.Name))),
                NormPublisher: CatalogSearchText.Normalize(b.Publisher),
                NormIsbn: CatalogSearchText.Normalize(b.ISBN),
                NormDescription: CatalogSearchText.Normalize(b.Description)
            )).ToList();

            var normalizedQuery = CatalogSearchText.Normalize(searchTerm);
            var queryTokens = CatalogSearchText.Tokenize(normalizedQuery);

            bool MatchesBaseFilters(CatalogIndexItem item) =>
                CatalogSearchText.MatchesAllTokens(
                    queryTokens,
                    item.NormTitle,
                    item.NormAuthors,
                    item.NormCategories,
                    item.NormPublisher,
                    item.NormIsbn,
                    item.NormDescription) &&
                (!fromYear.HasValue || (item.PublicationYear.HasValue && item.PublicationYear.Value >= fromYear.Value)) &&
                (!toYear.HasValue || (item.PublicationYear.HasValue && item.PublicationYear.Value <= toYear.Value)) &&
                (publisher == null || string.Equals(item.Publisher?.Trim(), publisher, StringComparison.OrdinalIgnoreCase)) &&
                (language == null || string.Equals(item.Language?.Trim(), language, StringComparison.OrdinalIgnoreCase));

            var baseMatched = indexItems.Where(MatchesBaseFilters).ToList();

            // Contextual facet counts: exclude the facet's own selection so sibling choices remain countable
            var categoryCounts = baseMatched
                .Where(item => !selectedAuthorIds.Any() || item.AuthorIds.Any(selectedAuthorIds.Contains))
                .SelectMany(item => item.CategoryIds.Distinct())
                .GroupBy(id => id)
                .ToDictionary(g => g.Key, g => g.Count());

            var authorCounts = baseMatched
                .Where(item => !selectedCategoryIds.Any() || item.CategoryIds.Any(selectedCategoryIds.Contains))
                .SelectMany(item => item.AuthorIds.Distinct())
                .GroupBy(id => id)
                .ToDictionary(g => g.Key, g => g.Count());

            var matchedItems = baseMatched
                .Where(item => !selectedCategoryIds.Any() || item.CategoryIds.Any(selectedCategoryIds.Contains))
                .Where(item => !selectedAuthorIds.Any() || item.AuthorIds.Any(selectedAuthorIds.Contains))
                .ToList();

            var orderedIds = OrderMatchedIds(matchedItems, sortBy, normalizedQuery, queryTokens);
            var totalItems = orderedIds.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalItems / (double)pageSize));
            var page = Math.Clamp(request.Page, 1, totalPages);

            var pageIds = orderedIds
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToList();

            var hydratedBooks = pageIds.Count == 0
                ? []
                : await _context.Books
                    .AsNoTracking()
                    .Where(b => pageIds.Contains(b.Id))
                    .Include(b => b.BookCategories).ThenInclude(bc => bc.Category)
                    .Include(b => b.BookAuthors).ThenInclude(ba => ba.Author)
                    .ToListAsync();

            var bookLookup = hydratedBooks.ToDictionary(b => b.Id);
            var books = pageIds
                .Where(bookLookup.ContainsKey)
                .Select(id => bookLookup[id])
                .ToList();

            var totalCategoryCounts = indexItems
                .SelectMany(item => item.CategoryIds.Distinct())
                .GroupBy(id => id)
                .ToDictionary(g => g.Key, g => g.Count());

            var totalAuthorCounts = indexItems
                .SelectMany(item => item.AuthorIds.Distinct())
                .GroupBy(id => id)
                .ToDictionary(g => g.Key, g => g.Count());

            var allCategories = (await _context.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync())
                .OrderByDescending(c => selectedCategoryIds.Contains(c.Id))
                .ThenByDescending(c => totalCategoryCounts.GetValueOrDefault(c.Id, 0) > 0)
                .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var allAuthors = (await _context.Authors.AsNoTracking().OrderBy(a => a.Name).ToListAsync())
                .OrderByDescending(a => selectedAuthorIds.Contains(a.Id))
                .ThenByDescending(a => totalAuthorCounts.GetValueOrDefault(a.Id, 0) > 0)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var availablePublishers = indexItems
                .Select(b => b.Publisher?.Trim())
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => p!)
                .ToList();

            var availableLanguages = indexItems
                .Select(b => b.Language?.Trim())
                .Where(l => !string.IsNullOrEmpty(l))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(l => l, StringComparer.CurrentCultureIgnoreCase)
                .Select(l => l!)
                .ToList();

            var trendingCategories = allCategories
                .Select(c => new CategoryFacetViewModel(c.Id, c.Name, totalCategoryCounts.GetValueOrDefault(c.Id, 0)))
                .Where(c => c.BookCount > 0)
                .OrderByDescending(c => c.BookCount)
                .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .Take(5)
                .ToList();

            return new BookListViewModel
            {
                Books = books,
                Categories = allCategories,
                Authors = allAuthors,
                Search = searchTerm,
                CategoryId = request.CategoryId,
                CategoryIds = selectedCategoryIds.ToList(),
                AuthorIds = selectedAuthorIds.ToList(),
                FromYear = fromYear,
                ToYear = toYear,
                Publisher = publisher,
                Language = language,
                SortBy = sortBy,
                CurrentPage = page,
                PageSize = pageSize,
                TotalPages = totalPages,
                TotalItems = totalItems,
                TotalPublishedBooks = indexItems.Count,
                ViewMode = viewMode,
                CategoryCounts = categoryCounts,
                AuthorCounts = authorCounts,
                AvailablePublishers = availablePublishers,
                AvailableLanguages = availableLanguages,
                TrendingCategories = trendingCategories
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra trong GetCatalogAsync.");
            return new BookListViewModel
            {
                Search = request.Search,
                CurrentPage = 1,
                PageSize = 6,
                TotalPages = 1,
                TotalItems = 0
            };
        }
    }

    private static (int? FromYear, int? ToYear) NormalizeYearRange(int? fromYear, int? toYear)
    {
        if (fromYear is < 1000 or > 2100) fromYear = null;
        if (toYear is < 1000 or > 2100) toYear = null;
        if (fromYear.HasValue && toYear.HasValue && fromYear.Value > toYear.Value)
        {
            (fromYear, toYear) = (toYear, fromYear);
        }
        return (fromYear, toYear);
    }

    private static string NormalizeSortBy(string? sortBy)
    {
        return sortBy?.Trim().ToLowerInvariant() switch
        {
            "newest" => "newest",
            "rating" => "rating",
            "year_desc" => "year_desc",
            "title_asc" => "title_asc",
            _ => "relevance"
        };
    }

    private static List<int> OrderMatchedIds(
        List<CatalogIndexItem> items,
        string sortBy,
        string normalizedQuery,
        string[] queryTokens)
    {
        IEnumerable<CatalogIndexItem> ordered = sortBy switch
        {
            "newest" => items.OrderByDescending(b => b.CreatedAt),
            "rating" => items
                .OrderByDescending(b => b.AverageRating)
                .ThenByDescending(b => b.ReviewCount)
                .ThenByDescending(b => b.CreatedAt),
            "year_desc" => items
                .OrderByDescending(b => b.PublicationYear ?? 0)
                .ThenByDescending(b => b.CreatedAt),
            "title_asc" => items.OrderBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => string.IsNullOrEmpty(normalizedQuery)
                ? items.OrderByDescending(b => b.CreatedAt)
                : items
                    .OrderByDescending(b => CatalogSearchText.ComputeRelevanceScore(
                        normalizedQuery,
                        queryTokens,
                        b.NormTitle,
                        b.NormAuthors,
                        b.NormCategories,
                        b.NormPublisher,
                        b.NormIsbn,
                        b.NormDescription))
                    .ThenByDescending(b => b.AverageRating)
                    .ThenByDescending(b => b.CreatedAt)
        };

        return ordered.Select(b => b.Id).ToList();
    }

    private IQueryable<Book> QueryAccessibleBooks(bool isAdmin, string? currentUserId)
    {
        return _context.Books
            .AsNoTracking()
            .Where(b => b.Status == BookStatus.Published || isAdmin || (currentUserId != null && b.Status == BookStatus.Draft && b.UploadedById == currentUserId));
    }

    private async Task<(Book? Book, FileStream? Stream, string? ErrorMessage)> OpenAccessibleBookStreamAsync(int id, bool isAdmin, string? currentUserId)
    {
        var book = await QueryAccessibleBooks(isAdmin, currentUserId)
            .FirstOrDefaultAsync(b => b.Id == id);

        if (book == null)
        {
            return (null, null, "Không tìm thấy cuốn sách yêu cầu.");
        }

        var fullPath = _storageService.GetSafeStorageFullPath(book.PdfPath);
        if (fullPath == null || !File.Exists(fullPath))
        {
            return (book, null, "Không tìm thấy tệp tài liệu PDF trên máy chủ.");
        }

        var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return (book, stream, null);
    }

    public async Task<BookDetailsViewModel?> GetBookDetailsAsync(int id, string? currentUserId, bool isAdmin)
    {
        var book = await QueryAccessibleBooks(isAdmin, currentUserId)
            .Include(b => b.BookCategories).ThenInclude(bc => bc.Category)
            .Include(b => b.BookAuthors).ThenInclude(ba => ba.Author)
            .FirstOrDefaultAsync(b => b.Id == id);

        if (book == null) return null;

        var reviews = await _context.BookReviews
            .AsNoTracking()
            .Include(r => r.User)
            .Where(r => r.BookId == id)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync();

        var viewModel = new BookDetailsViewModel
        {
            Book = book,
            IsFavorite = false,
            LastReadPage = null,
            Reviews = reviews
        };

        if (!string.IsNullOrEmpty(currentUserId))
        {
            viewModel.UserReview = reviews.FirstOrDefault(r => r.UserId == currentUserId);
            viewModel.IsFavorite = await _context.Favorites.AnyAsync(f => f.BookId == id && f.UserId == currentUserId);

            var history = await _context.ReadingHistories
                .FirstOrDefaultAsync(r => r.BookId == id && r.UserId == currentUserId);

            if (history != null)
            {
                viewModel.LastReadPage = history.LastPage;
            }
        }

        return viewModel;
    }

    public async Task<BookReaderViewModel?> GetReaderModelAsync(int id, int? targetPage, string userId, bool isAdmin)
    {
        var book = await QueryAccessibleBooks(isAdmin, userId)
            .FirstOrDefaultAsync(b => b.Id == id);

        if (book == null) return null;

        var history = await _context.ReadingHistories
            .FirstOrDefaultAsync(r => r.BookId == id && r.UserId == userId);

        int initialPage = (targetPage.HasValue && targetPage.Value > 0)
            ? targetPage.Value
            : (history != null && history.LastPage > 0 ? history.LastPage : 1);

        return new BookReaderViewModel
        {
            BookId = book.Id,
            Title = book.Title,
            InitialPage = initialPage,
            AllowDownload = book.AllowDownload
        };
    }

    public async Task<ServiceResult<FileStream>> GetPdfStreamAsync(int id, bool isAdmin, string? currentUserId = null)
    {
        var (_, stream, error) = await OpenAccessibleBookStreamAsync(id, isAdmin, currentUserId);
        return stream != null
            ? ServiceResult<FileStream>.Ok(stream)
            : ServiceResult<FileStream>.Fail(error ?? "Không thể mở tệp tài liệu PDF.");
    }

    public async Task<bool> CanDownloadBookAsync(int id, bool isAdmin, string? currentUserId = null)
    {
        return await QueryAccessibleBooks(isAdmin, currentUserId)
            .AnyAsync(b => b.Id == id && (b.Status == BookStatus.Published || isAdmin) && b.AllowDownload);
    }

    public async Task<ServiceResult<(FileStream Stream, string SafeFileName)>> GetDownloadStreamAsync(int id, bool isAdmin, string? currentUserId = null)
    {
        var (book, stream, error) = await OpenAccessibleBookStreamAsync(id, isAdmin, currentUserId);
        if (book == null || stream == null)
        {
            return ServiceResult<(FileStream, string)>.Fail(error ?? "Không thể mở tệp tài liệu PDF.");
        }

        if ((book.Status != BookStatus.Published && !isAdmin) || !book.AllowDownload)
        {
            await stream.DisposeAsync();
            return ServiceResult<(FileStream, string)>.Fail("Tài liệu này hiện chỉ cho phép đọc trực tuyến, không hỗ trợ tải về.");
        }

        var safeDownloadName = string.Join("_", book.Title.Split(Path.GetInvalidFileNameChars())) + ".pdf";
        return ServiceResult<(FileStream, string)>.Ok((stream, safeDownloadName));
    }

    public async Task<ServiceResult<int>> SaveReadingProgressAsync(int bookId, string userId, int page, bool isExplicit, bool isAdmin)
    {
        if (page < 1)
        {
            return ServiceResult<int>.Fail("Số trang không hợp lệ.");
        }

        var bookExists = await _context.Books.AnyAsync(b => b.Id == bookId && (b.Status == BookStatus.Published || isAdmin));
        if (!bookExists)
        {
            return ServiceResult<int>.Fail("Sách không tồn tại hoặc bạn không có quyền truy cập.");
        }

        try
        {
            var history = await _context.ReadingHistories
                .FirstOrDefaultAsync(r => r.BookId == bookId && r.UserId == userId);

            if (history == null)
            {
                history = new ReadingHistory
                {
                    UserId = userId,
                    BookId = bookId,
                    LastPage = page,
                    LastReadAt = DateTime.UtcNow
                };
                _context.ReadingHistories.Add(history);
            }
            else
            {
                if (page >= history.LastPage || isExplicit)
                {
                    history.LastPage = page;
                }
                history.LastReadAt = DateTime.UtcNow;
            }

            await _context.SaveChangesAsync();
            return ServiceResult<int>.Ok(history.LastPage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi lưu tiến độ đọc sách #{BookId} cho người dùng {UserId}.", bookId, userId);
            return ServiceResult<int>.Fail("Không thể lưu tiến độ đọc lúc này do sự cố hệ thống.");
        }
    }

    public async Task<ServiceResult> AddOrUpdateReviewAsync(int bookId, string userId, int rating, string? comment)
    {
        if (rating < 1 || rating > 5)
        {
            return ServiceResult.Fail("Điểm đánh giá phải từ 1 đến 5 sao.");
        }

        if (!string.IsNullOrWhiteSpace(comment) && comment.Trim().Length > 2000)
        {
            return ServiceResult.Fail("Nhận xét không được vượt quá 2000 ký tự.");
        }

        try
        {
            var book = await _context.Books.FindAsync(bookId);
            if (book == null || book.Status != BookStatus.Published)
            {
                return ServiceResult.Fail("Không tìm thấy cuốn sách yêu cầu.");
            }

            var existingReview = await _context.BookReviews
                .FirstOrDefaultAsync(r => r.BookId == bookId && r.UserId == userId);

            if (existingReview != null)
            {
                existingReview.Rating = rating;
                existingReview.Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
                existingReview.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                var newReview = new BookReview
                {
                    BookId = bookId,
                    UserId = userId,
                    Rating = rating,
                    Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(),
                    CreatedAt = DateTime.UtcNow
                };
                _context.BookReviews.Add(newReview);
            }

            await _context.SaveChangesAsync();
            await UpdateBookRatingStatsAsync(bookId);

            return ServiceResult.Ok(existingReview != null ? "Đã cập nhật đánh giá thành công!" : "Cảm ơn bạn đã gửi đánh giá!");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi lưu đánh giá cho sách #{BookId} từ người dùng {UserId}.", bookId, userId);
            return ServiceResult.Fail("Không thể gửi đánh giá lúc này do lỗi hệ thống. Vui lòng thử lại sau.");
        }
    }

    public async Task<ServiceResult<int>> DeleteReviewAsync(int reviewId, string userId, bool isAdmin)
    {
        try
        {
            var review = await _context.BookReviews.FindAsync(reviewId);
            if (review == null)
            {
                return ServiceResult<int>.Fail("Không tìm thấy đánh giá.");
            }

            if (review.UserId != userId && !isAdmin)
            {
                return ServiceResult<int>.Fail("Bạn không có quyền xóa đánh giá này.");
            }

            var bookId = review.BookId;
            _context.BookReviews.Remove(review);
            await _context.SaveChangesAsync();

            await UpdateBookRatingStatsAsync(bookId);
            return ServiceResult<int>.Ok(bookId, "Đã xóa đánh giá thành công.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi xóa đánh giá ID {ReviewId}.", reviewId);
            return ServiceResult<int>.Fail("Không thể xóa đánh giá lúc này do lỗi hệ thống.");
        }
    }

    private async Task UpdateBookRatingStatsAsync(int bookId)
    {
        var book = await _context.Books.FindAsync(bookId);
        if (book == null) return;

        var ratings = await _context.BookReviews
            .Where(r => r.BookId == bookId)
            .Select(r => r.Rating)
            .ToListAsync();

        book.ReviewCount = ratings.Count;
        book.AverageRating = ratings.Count > 0 ? Math.Round(ratings.Average(), 1) : 0.0;
        await _context.SaveChangesAsync();
    }

    public async Task<PersonalBookshelfViewModel> GetPersonalShelfAsync(string userId, string activeTab = "reading")
    {
        var readingHistories = await _context.ReadingHistories
            .AsNoTracking()
            .Where(r => r.UserId == userId && r.Book.Status == BookStatus.Published)
            .Include(r => r.Book).ThenInclude(b => b.BookCategories).ThenInclude(bc => bc.Category)
            .Include(r => r.Book).ThenInclude(b => b.BookAuthors).ThenInclude(ba => ba.Author)
            .OrderByDescending(r => r.LastReadAt)
            .ToListAsync();

        var favorites = await _context.Favorites
            .AsNoTracking()
            .Where(f => f.UserId == userId && f.Book.Status == BookStatus.Published)
            .Include(f => f.Book).ThenInclude(b => b.BookCategories).ThenInclude(bc => bc.Category)
            .Include(f => f.Book).ThenInclude(b => b.BookAuthors).ThenInclude(ba => ba.Author)
            .OrderByDescending(f => f.CreatedAt)
            .ToListAsync();

        var requests = await _context.BookRequests
            .AsNoTracking()
            .Include(r => r.CreatedBook)
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync();

        var normalizedTab = (activeTab ?? "reading").Trim().ToLowerInvariant();
        if (normalizedTab != "favorites" && normalizedTab != "requests")
        {
            normalizedTab = "reading";
        }

        return new PersonalBookshelfViewModel
        {
            ActiveTab = normalizedTab,
            ReadingHistories = readingHistories,
            Favorites = favorites,
            BookRequests = requests
        };
    }
}

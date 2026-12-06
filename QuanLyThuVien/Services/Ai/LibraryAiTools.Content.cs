using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.Services.Ai;

public partial class LibraryAiTools
{
    /// <summary>
    /// Truy xuất nội dung sâu từ các trang trong tài liệu PDF (Full-text Document RAG có kiểm tra bản quyền).
    /// </summary>
    public async Task<PdfContentSearchResult> SearchPdfContentAsync(
        [Description("Nội dung, thuật ngữ, câu hỏi hoặc định lý cần tra cứu sâu trong tài liệu PDF")] string query,
        [Description("Mã sách cụ thể nếu chỉ muốn tra cứu trong 1 cuốn sách nhất định")] int? specificBookId = null)
    {
        var reader = await ResolveCurrentReaderAsync();
        if (!reader.IsAuthenticated || string.IsNullOrEmpty(reader.UserId))
        {
            return new PdfContentSearchResult(
                Success: false,
                ErrorCode: "AUTH_REQUIRED",
                Message: "QUY ĐỊNH BẢN QUYỀN SỐ: Để bảo vệ tác quyền số, tính năng hỏi đáp chi tiết và đọc hiểu nội dung tài liệu PDF chỉ dành riêng cho bạn đọc đã đăng nhập tài khoản. Bạn đọc vui lòng [Đăng nhập tài khoản tại đây](/Account/Login) hoặc tạo tài khoản mới tại [Đăng ký](/Account/Register).",
                TotalChunksFound: 0,
                Chunks: []
            );
        }

        if (!reader.IsActive)
        {
            return new PdfContentSearchResult(
                Success: false,
                ErrorCode: "ACCOUNT_LOCKED",
                Message: "Tài khoản của bạn hiện đang bị khóa hoặc tạm ngưng hoạt động. Vui lòng liên hệ ban quản trị thư viện để được hỗ trợ.",
                TotalChunksFound: 0,
                Chunks: []
            );
        }

        if (_embeddingGen == null || !_vectorStore.IsConfigured)
        {
            return new PdfContentSearchResult(
                Success: false,
                ErrorCode: "SERVICE_UNAVAILABLE",
                Message: "Hệ thống truy xuất nội dung PDF chuyên sâu đang được bảo trì hoặc chưa hoàn tất đồng bộ vector. Vui lòng tham khảo thông tin tóm tắt của sách.",
                TotalChunksFound: 0,
                Chunks: []
            );
        }

        try
        {
            var queryEmbedding = await _embeddingGen.GenerateAsync([query]);
            var chunks = await _vectorStore.SearchDocumentChunksAsync(queryEmbedding[0].Vector, specificBookId, limit: 5);

            if (chunks.Count == 0)
            {
                return new PdfContentSearchResult(
                    Success: true,
                    ErrorCode: "NO_RESULTS",
                    Message: "Không tìm thấy đoạn trích nội dung nào khớp với câu hỏi của bạn trong các tài liệu PDF đã lập chỉ mục.",
                    TotalChunksFound: 0,
                    Chunks: []
                );
            }

            var bookIds = chunks.Select(c => c.BookId).Distinct().ToList();
            var publishedBookIds = (await _db.Books
                .AsNoTracking()
                .Where(b => bookIds.Contains(b.Id) && b.Status == BookStatus.Published)
                .Select(b => b.Id)
                .ToListAsync())
                .ToHashSet();

            var validChunks = chunks
                .Where(c => publishedBookIds.Contains(c.BookId))
                .Select(c => new PdfChunkDto(
                    BookId: c.BookId,
                    BookTitle: c.BookTitle,
                    PageNumber: c.PageNumber,
                    IsOcr: c.IsOcr,
                    Text: c.Text,
                    RelevanceScore: Math.Round(c.Score * 100, 1),
                    ReadPageUrl: $"/Books/Read/{c.BookId}?page={c.PageNumber}"
                ))
                .ToList();

            if (validChunks.Count == 0)
            {
                return new PdfContentSearchResult(
                    Success: true,
                    ErrorCode: "NO_PUBLISHED_RESULTS",
                    Message: "Không tìm thấy nội dung chi tiết nào trong các tài liệu PDF hiện đang được công bố phát hành.",
                    TotalChunksFound: 0,
                    Chunks: []
                );
            }

            return new PdfContentSearchResult(
                Success: true,
                ErrorCode: null,
                Message: $"Tìm thấy {validChunks.Count} đoạn trích nội dung phù hợp nhất từ tài liệu PDF.",
                TotalChunksFound: validChunks.Count,
                Chunks: validChunks
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi thực thi Tool SearchPdfContentAsync");
            return new PdfContentSearchResult(
                Success: false,
                ErrorCode: "INTERNAL_ERROR",
                Message: "Đã xảy ra lỗi khi tìm kiếm nội dung trong tài liệu PDF.",
                TotalChunksFound: 0,
                Chunks: []
            );
        }
    }

    /// <summary>
    /// Lấy thông tin cuốn sách, số trang và nội dung chi tiết của trang mà người dùng đang đọc (hoặc cuốn sách gần nhất vừa đọc dở).
    /// </summary>
    public async Task<CurrentReadingContextResult> GetCurrentReadingPageContentAsync()
    {
        var reader = await ResolveCurrentReaderAsync();
        if (!reader.IsAuthenticated || string.IsNullOrEmpty(reader.UserId))
        {
            return new CurrentReadingContextResult(
                Success: false,
                Message: "Bạn đọc hiện chưa đăng nhập. Vui lòng [Đăng nhập](/Account/Login) để tra cứu trang sách đang đọc và tiến độ học tập."
            );
        }

        if (!reader.IsActive)
        {
            return new CurrentReadingContextResult(
                Success: false,
                Message: "Tài khoản của bạn hiện đang bị khóa hoặc tạm ngưng hoạt động."
            );
        }

        int targetBookId = 0;
        int targetPage = 1;

        if (ContextBookId.HasValue && ContextBookId.Value > 0)
        {
            targetBookId = ContextBookId.Value;
            targetPage = (ContextPageNumber.HasValue && ContextPageNumber.Value > 0) ? ContextPageNumber.Value : 1;
        }
        else
        {
            var recentHistory = await _db.ReadingHistories
                .AsNoTracking()
                .Include(r => r.Book)
                .Where(r => r.UserId == reader.UserId && r.Book.Status == BookStatus.Published)
                .OrderByDescending(r => r.LastReadAt)
                .FirstOrDefaultAsync();

            if (recentHistory == null)
            {
                return new CurrentReadingContextResult(
                    Success: false,
                    Message: "Bạn hiện chưa có lịch sử đọc cuốn sách nào. Bạn có thể chọn một cuốn sách từ thư viện để bắt đầu đọc trực tuyến!"
                );
            }

            targetBookId = recentHistory.BookId;
            targetPage = recentHistory.LastPage;
        }

        var book = await _db.Books.AsNoTracking().FirstOrDefaultAsync(b => b.Id == targetBookId && b.Status == BookStatus.Published);
        if (book == null)
        {
            return new CurrentReadingContextResult(
                Success: false,
                Message: $"Không tìm thấy cuốn sách mã #{targetBookId} hoặc sách hiện đang ở trạng thái ẩn."
            );
        }

        try
        {
            var chunks = await _vectorStore.GetChunksByPageAsync(targetBookId, targetPage);
            var pageText = chunks.Count > 0
                ? string.Join("\n\n", chunks.Select(c => c.Text))
                : "(Nội dung trang này là trang bìa, hình ảnh minh họa hoặc chưa có lớp văn bản trích xuất)";

            return new CurrentReadingContextResult(
                Success: true,
                Message: "Đã lấy thành công ngữ cảnh trang sách đang đọc.",
                BookId: book.Id,
                BookTitle: book.Title,
                PageNumber: targetPage,
                PageTextContent: pageText,
                ReadPageUrl: $"/Books/Read/{book.Id}?page={targetPage}",
                BookDetailUrl: $"/Books/Details/{book.Id}",
                DownloadUrl: book.AllowDownload ? $"/Books/Details/{book.Id}" : null
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi lấy ngữ cảnh trang {Page} của sách #{BookId} từ Vector Store.", targetPage, targetBookId);
            return new CurrentReadingContextResult(
                Success: false,
                Message: "Tạm thời không thể đọc nội dung chi tiết trang sách do sự cố kết nối Vector DB.",
                BookId: book.Id,
                BookTitle: book.Title,
                PageNumber: targetPage,
                ReadPageUrl: $"/Books/Read/{book.Id}?page={targetPage}",
                BookDetailUrl: $"/Books/Details/{book.Id}",
                DownloadUrl: book.AllowDownload ? $"/Books/Details/{book.Id}" : null
            );
        }
    }

    /// <summary>
    /// Lấy nội dung văn bản của một khoảng trang liên tiếp (tối đa 5 trang/lần) để tóm tắt mạch nội dung hoặc đọc tiếp.
    /// </summary>
    public async Task<BookPagesRangeResult> GetBookPagesRangeAsync(
        [Description("Mã định danh số (ID) của cuốn sách")] int bookId,
        [Description("Số trang bắt đầu (>= 1)")] int fromPage,
        [Description("Số trang kết thúc (để null sẽ tự lấy thêm tối đa 2 trang tiếp theo)")] int? toPage = null)
    {
        var (allowed, _, errorCode, denyMessage) = await AuthorizeActiveReaderAsync("đọc nội dung chi tiết các trang sách PDF");
        if (!allowed)
        {
            return new BookPagesRangeResult(false, errorCode, denyMessage!, null, null, Math.Max(1, fromPage), Math.Max(1, toPage ?? fromPage), []);
        }

        var startPage = Math.Max(1, fromPage);
        var requestedEnd = toPage.HasValue && toPage.Value >= startPage ? toPage.Value : startPage + 2;
        var endPage = Math.Min(requestedEnd, startPage + 4); // Tối đa 5 trang mỗi lượt để kiểm soát ngữ cảnh

        if (bookId <= 0)
        {
            return new BookPagesRangeResult(false, "INVALID_BOOK", "Mã sách không hợp lệ.", null, null, startPage, endPage, []);
        }

        var book = await _db.Books.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bookId && b.Status == BookStatus.Published);
        if (book == null)
        {
            return new BookPagesRangeResult(false, "NOT_FOUND", $"Không tìm thấy cuốn sách mã #{bookId} hoặc sách chưa được công bố.", bookId, null, startPage, endPage, []);
        }

        if (!_vectorStore.IsConfigured)
        {
            return new BookPagesRangeResult(false, "SERVICE_UNAVAILABLE", "Hệ thống Vector DB hiện chưa được cấu hình để đọc nội dung trang.", book.Id, book.Title, startPage, endPage, []);
        }

        try
        {
            var chunks = await _vectorStore.GetChunksByPageRangeAsync(book.Id, startPage, endPage);
            var pages = chunks
                .GroupBy(c => c.PageNumber)
                .OrderBy(g => g.Key)
                .Select(g => new BookPageContentDto(
                    PageNumber: g.Key,
                    IsOcr: g.Any(x => x.IsOcr),
                    Text: string.Join("\n\n", g.OrderBy(x => x.ChunkIndex).Select(x => x.Text)),
                    ReadPageUrl: $"/Books/Read/{book.Id}?page={g.Key}"
                ))
                .ToList();

            var message = pages.Count > 0
                ? $"Đã trích xuất nội dung {pages.Count} trang trong khoảng trang {startPage}–{endPage} của sách '{book.Title}'."
                : $"Không có dữ liệu văn bản đã lập chỉ mục trong khoảng trang {startPage}–{endPage} (có thể là trang bìa/hình ảnh hoặc vượt quá số trang thực tế).";

            return new BookPagesRangeResult(
                Success: true,
                ErrorCode: pages.Count == 0 ? "NO_TEXT_IN_RANGE" : null,
                Message: message,
                BookId: book.Id,
                BookTitle: book.Title,
                FromPage: startPage,
                ToPage: endPage,
                Pages: pages);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi đọc dải trang {Start}-{End} của sách #{BookId}.", startPage, endPage, book.Id);
            return new BookPagesRangeResult(false, "INTERNAL_ERROR", "Tạm thời không thể đọc dải trang sách từ Vector DB.", book.Id, book.Title, startPage, endPage, []);
        }
    }
}
